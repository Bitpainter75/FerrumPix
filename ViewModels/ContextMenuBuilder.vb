Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>
    ''' Der EINE Bauplan aller Kontextmenues. Er bekommt den Aufrufort, die betroffenen Elemente und
    ''' den Zustand des Bereichs und liefert die erlaubten Aktionen.
    '''
    ''' Vorher gab es fuenf ausgeschriebene Menues und 112 Zeilen Sichtbarkeitslogik, die auf
    ''' benannte Eintraege zugriffen. Beschriftungen liefen auseinander, Symbole fehlten mal hier
    ''' mal dort, und eine Aktion aus dem Filmstreifen traf das falsche Bild. Die Regeln stehen
    ''' jetzt einmal, nachlesbar in KONTEXTMENUE.md.
    '''
    ''' Fuehrende Vorlage ist die GALERIE: ihre Regeln sind erprobt, alles andere leitet sich ab.
    ''' </summary>
    Public NotInheritable Class ContextMenuBuilder

        ''' <summary>So lange wartet das Oeffnen hoechstens auf die Angaben der Kamera zur Reihe.</summary>
        Private Const MaxBracketWaitMs As Integer = 250

        Private Sub New()
        End Sub

        ''' <param name="place">Wo geklickt wurde.</param>
        ''' <param name="items">Die betroffenen Elemente. In der Galerie die Auswahl, sonst das
        ''' eine gemeinte Bild. Leer heisst: nur die bildunabhaengigen Eintraege.</param>
        ''' <param name="isVirtual">Suchliste oder Immich - es gibt keinen echten Ordner.</param>
        ''' <param name="canPaste">Darf in den aktuellen Ordner eingefuegt werden.</param>
        ''' <param name="offlineView">Die Galerie zeigt einen Ordner auf einem nicht erreichbaren
        ''' Laufwerk aus dem Katalog. Dann gilt das Menue offline auch ohne Auswahl.</param>
        Public Shared Function Build(site As MenuSite,
                                     items As IList(Of ImageItem),
                                     isVirtual As Boolean,
                                     canPaste As Boolean,
                                     commands As MenuCommands,
                                     Optional offlineView As Boolean = False,
                                     Optional offlineViewMissing As Boolean = False) As IReadOnlyList(Of Object)

            Dim list As New List(Of Object)()
            If commands Is Nothing Then Return list

            Dim entries = If(items, New List(Of ImageItem)()).Where(Function(i) i IsNot Nothing).ToList()
            Dim first = entries.FirstOrDefault()
            Dim images = entries.Where(Function(i) i.IsImage).ToList()

            ' Die Zustandsgroessen aus KONTEXTMENUE.md, eins zu eins.
            Dim isParentEntry = first IsNot Nothing AndAlso first.IsParentFolderEntry
            Dim isSingle = entries.Count = 1
            Dim singleItemActions = isSingle AndAlso Not isParentEntry
            Dim imageBatch = Not isParentEntry AndAlso images.Count > 0

            Dim showResize = OffersResize(entries)
            Dim showExport = OffersExport(entries)
            ' Immich ist hier erlaubt: die Collage holt sich die Originale vorher in den
            ' Temp-Ordner, genau wie das Drucken. Vorher war der Eintrag sichtbar und tat nichts.
            Dim showCollage = entries.Count >= 2 AndAlso images.Count >= 2
            ' Zu HDR zusammenfuegen: ab zwei markierten RAWs oder, ohne RAW, zwei fertigen Bildern
            ' (Belichtungsverschmelzung; Serverbilder holt der Dialog vorher wie die Collage), oder EINE
            ' Kachel einer Serie mit erkannter Belichtungsreihe mit mindestens zwei solchen Aufnahmen;
            ' dann sind diese vorbelegt (GalleryViewModel.HdrMergeSources).
            ' Zu Fokusstapel zusammenfuegen: ab zwei markierten RAWs oder fertigen Bildern (TIFF, JPEG,
            ' PNG; GalleryViewModel.IsFocusStackCandidate), oder EINE Kachel einer Serie, deren Aufnahme die
            ' Kamera als Fokusreihe markiert hat (MakerNote, CameraBracketService; einmal je Datei gelesen).
            Dim seriesBracket = If(isSingle AndAlso Not isParentEntry, GalleryViewModel.SeriesBracketKind(first, MaxBracketWaitMs), CameraBracketKind.None)
            Dim showMergeFocus = Not isParentEntry AndAlso
                                 (images.Where(AddressOf GalleryViewModel.IsFocusStackCandidate).Take(2).Count() = 2 OrElse
                                  seriesBracket = CameraBracketKind.Focus)
            ' Zu Panorama zusammenfuegen: ab zwei markierten RAWs oder fertigen Bildern.
            Dim showMergePanorama = Not isParentEntry AndAlso
                                    images.Where(AddressOf GalleryViewModel.IsFocusStackCandidate).Take(2).Count() = 2
            ' Mehrere Reihen zusammenfuegen: ab vier lokalen Aufnahmen, die als Fokusstapel taugen (also
            ' mindestens zwei Reihen zu zwei); RAWs fuer HDR sind darunter. Serverbilder nicht: das
            ' Ergebnis entsteht neben jeder Reihe, und dort liegt bei ihnen nichts.
            Dim showMergeSeries = Not isParentEntry AndAlso
                                  images.Where(Function(i) Not i.IsRemoteAsset AndAlso GalleryViewModel.IsFocusStackCandidate(i)).Take(4).Count() = 4
            Dim showMergeHdr = Not isParentEntry AndAlso
                               (GalleryViewModel.HdrMergeSources(images).Take(2).Count() = 2 OrElse
                                (isSingle AndAlso first?.Stack IsNot Nothing AndAlso first.Stack.HasExposureBracket AndAlso
                                 GalleryViewModel.HdrMergeSources({first}).Count >= 2) OrElse
                                seriesBracket = CameraBracketKind.Exposure)
            ' Vergleichen geht ueber den lokalen Weg des Betrachters, und der bekommt DATEIPFADE.
            ' Ein Pseudo-Pfad scheitert dort - geprueft wird deshalb auf JEDE Serverquelle und
            ' nicht nur auf Immich. Vorher boten zwei markierte Nextcloud-Bilder den Eintrag an,
            ' und der Klick lief ins Leere.
            ' Ab ZWEI Bildern: zwei stehen nebeneinander, ab drei sind es vier Felder, bei mehr als
            ' vier wird durch die Auswahl geblaettert. Videos in der Auswahl stoeren nicht, der
            ' Vergleich nimmt nur die Bilder; ein Ordner oder ein Serverelement nimmt den Eintrag weg.
            Dim showCompare = entries.Count >= 2 AndAlso
                                 entries.All(Function(i) i.IsImage AndAlso Not i.IsRemoteAsset AndAlso
                                                        Not String.IsNullOrEmpty(i.FilePath)) AndAlso
                                 entries.Where(Function(i) Not i.IsVideoFile).Take(2).Count() = 2
            ' Zwei bis vier Ordnerkacheln und sonst nichts: derselbe Eintrag oeffnet den
            ' Ordnervergleich (GalleryViewModel.FolderCompareSelection, dort die Regel).
            If Not showCompare AndAlso GalleryViewModel.FolderCompareSelection(entries) IsNot Nothing Then showCompare = True
            ' Umbenennen: bei Mehrfachauswahl muessen ALLE koennen, bei Einzelauswahl nur das eine.
            Dim showRename = Not isVirtual AndAlso Not isParentEntry AndAlso entries.Count > 0 AndAlso
                                  If(entries.Count > 1,
                                     entries.All(Function(i) Not i.IsParentFolderEntry AndAlso i.CanFileOperationRename),
                                     first.CanFileOperationRename)
            ' Ein Video kann fast nichts davon: alles, was auf Bildpunkten arbeitet, faellt weg.
            Dim videoOnly = entries.Count > 0 AndAlso entries.All(Function(i) i.IsVideoFile)
            ' Nur Ordner angeklickt: "Neues Bild" und "Vollbild" gehoeren nicht in dieses Menue. Sie
            ' haben mit dem Ordner nichts zu tun, und wer einen Ordner anklickt, meint den Ordner.
            ' Bei LEERER Auswahl bleiben sie: dort ist das Menue das der Ansicht.
            Dim folderOnly = entries.Count > 0 AndAlso entries.All(Function(i) i.IsFolder OrElse i.IsParentFolderEntry)

            ' --- Papierkorb: eine Ansicht, eine Geste -------------------------------------------
            ' Was im Papierkorb einer Serverquelle liegt, ist keine gewoehnliche Aufnahme mehr:
            ' bearbeiten, umbenennen, exportieren und erst recht loeschen ergeben dort nichts.
            ' Angeboten wird deshalb genau das Zurueckholen - und das Ansehen, damit man vorher
            ' erkennt, was man zurueckholt.
            ' --- Filmstreifen des Editors, nicht geoeffnete Kachel ------------------------------
            ' Alle uebrigen Befehle des Editors arbeiten am geoeffneten Bild und wuerden hier das
            ' falsche treffen. Angeboten wird deshalb nur, was diese Kachel selbst meint. Einsetzen
            ' jedes Bildformat (RAW, PSD und FPX als ihr Gesamtbild), nur kein Video und kein Serverbild.
            If site = MenuSite.EditorFilmstripOther Then
                If singleItemActions Then
                    AddIfOffered(list, commands.OpenInEditor, FooterMenuCatalog.OpenInEditor(commands.OpenInEditor))
                    If first IsNot Nothing AndAlso Not first.IsRemoteAsset AndAlso
                       EditorViewModel.CanInsertAsLayer(first.FilePath) Then
                        AddIfOffered(list, commands.InsertAsLayer, FooterMenuCatalog.InsertAsLayer(commands.InsertAsLayer))
                    End If
                End If
                TidySeparators(list)
                Return list
            End If

            ' --- Laufwerk nicht erreichbar: das Menue sagt, warum nichts geht ---------------------
            ' Die Galerie offline zeigt den Stand aus dem Katalog. Jede Aktion dieses Menues liest
            ' oder schreibt die Datei, keine davon kann laufen. Statt eines leeren Menues steht der
            ' Grund als nicht waehlbare Zeile da. Ein Ordner der Ansicht oeffnet sich weiter per
            ' Doppelklick; durch den Katalog zu blaettern ist ja gerade erlaubt.
            ' Der Grund ist das Laufwerk, sobald eines der Elemente auf einem nicht erreichbaren
            ' liegt; sonst ein Ordner, den es nicht mehr gibt (FolderListing).
            Dim offlineEntries = entries.Where(Function(i) i.IsOffline).ToList()
            Dim offline = offlineEntries.Count > 0 OrElse (offlineView AndAlso entries.Count = 0)
            If offline Then
                Dim missing = If(offlineEntries.Count > 0, offlineEntries.All(Function(i) i.IsFolderMissing), offlineViewMissing)
                ' Ordnerkacheln aus dem Katalog (eine oder mehrere, alle Ordner, kein ".."): das
                ' Entfernen aus dem Katalog wie im Ordnerbaum, fuer alle mit einer Rueckfrage. Gibt es
                ' sie alle nicht mehr, steht NUR dieser Eintrag da; liegt einer auf einem nicht
                ' erreichbaren Laufwerk, steht der Grund darueber, denn das Laufwerk kann wiederkommen.
                Dim folderTiles = entries.Count > 0 AndAlso
                                  entries.All(Function(i) i.IsFolder AndAlso i.IsOffline AndAlso Not i.IsParentFolderEntry)
                If folderTiles AndAlso commands.RemoveFolderFromCatalog IsNot Nothing Then
                    If Not missing Then list.Add(FooterMenuCatalog.DriveUnreachable())
                    list.Add(FooterMenuCatalog.RemoveFolderFromCatalog(commands.RemoveFolderFromCatalog))
                    Return list
                End If
                list.Add(If(missing, FooterMenuCatalog.FolderMissing(), FooterMenuCatalog.DriveUnreachable()))
                Return list
            End If

            Dim trashed = entries.Count > 0 AndAlso entries.All(Function(i) i.IsTrashed)
            If trashed Then
                If singleItemActions Then AddIfOffered(list, commands.ShowImage, FooterMenuCatalog.ShowImage(commands.ShowImage))
                AddIfOffered(list, commands.RestoreFromTrash, FooterMenuCatalog.RestoreFromTrash(commands.RestoreFromTrash))
                TidySeparators(list)
                Return list
            End If

            ' --- ohne Bild ---------------------------------------------------------------------
            ' "Neues Bild" braucht keins - es legt ja erst eines an. "Vollbild" dagegen zeigt ein
            ' Bild gross; ohne eines ist der Eintrag sinnlos.
            If Not folderOnly Then
                AddIfOffered(list, commands.NewImage, FooterMenuCatalog.NewImage(commands.NewImage))
                If imageBatch Then
                    AddIfOffered(list, commands.Fullscreen, FooterMenuCatalog.Fullscreen(commands.Fullscreen))
                End If
                Divider(list)
            End If

            ' --- oeffnen -----------------------------------------------------------------------
            If singleItemActions Then AddIfOffered(list, commands.ShowImage, FooterMenuCatalog.ShowImage(commands.ShowImage))
            If site.ShowsAdjust() AndAlso singleItemActions AndAlso Not videoOnly AndAlso
               first IsNot Nothing AndAlso first.CanEditFile AndAlso first.IsImage Then
                AddIfOffered(list, commands.Adjust, FooterMenuCatalog.Adjust(commands.Adjust))
            End If
            If showCompare Then AddIfOffered(list, commands.Compare, FooterMenuCatalog.Compare(commands.Compare))
            If Not videoOnly Then AddIfOffered(list, commands.PinImage, FooterMenuCatalog.PinImage(commands.PinImage))
            AddIfOffered(list, commands.Save, FooterMenuCatalog.Save(commands.Save))
            AddIfOffered(list, commands.SaveAs, FooterMenuCatalog.SaveAs(commands.SaveAs))
            ' G'MIC arbeitet am geoeffneten Dokument. Im Filmstreifen meint ein Rechtsklick dagegen
            ' eine andere Kachel, dort gehoert der Eintrag nicht hin.
            If site = MenuSite.EditorFooter OrElse site = MenuSite.EditorStage Then
                AddIfOffered(list, commands.EditWithGmic, FooterMenuCatalog.EditWithGmic(commands.EditWithGmic))
                AddIfOffered(list, commands.RemovePhotoBackground,
                             FooterMenuCatalog.RemovePhotoBackground(commands.RemovePhotoBackground))
            End If
            Divider(list)

            ' --- Dateiarbeit -------------------------------------------------------------------
            If Not isParentEntry AndAlso Not isVirtual AndAlso canPaste Then
                AddIfOffered(list, commands.NewFolder, FooterMenuCatalog.NewFolder(commands.NewFolder))
            End If
            If showRename Then AddIfOffered(list, commands.Rename, FooterMenuCatalog.Rename(commands.Rename))
            If Not isParentEntry AndAlso first IsNot Nothing AndAlso first.CanFileOperationCopy Then
                AddIfOffered(list, commands.Copy, FooterMenuCatalog.Copy(commands.Copy))
            End If
            If Not isParentEntry AndAlso first IsNot Nothing AndAlso first.CanFileOperationRename Then
                AddIfOffered(list, commands.Cut, FooterMenuCatalog.Cut(commands.Cut))
            End If
            If Not isVirtual AndAlso first IsNot Nothing AndAlso first.CanFileOperationPasteInto Then
                AddIfOffered(list, commands.Paste, FooterMenuCatalog.Paste(commands.Paste))
            End If
            If Not isVirtual AndAlso Not isParentEntry AndAlso first IsNot Nothing AndAlso first.CanFileOperationCopy Then
                AddIfOffered(list, commands.Duplicate, FooterMenuCatalog.Duplicate(commands.Duplicate))
            End If
            ' Herunterladen gibt es nur im Browser (sonst ist das Kommando nicht gesetzt), und nur
            ' fuer lokale Dateien, die sich kopieren liessen: es ist eine Kopie auf den Rechner des
            ' Browsers. Ein Serverbild hat hier keine Datei. Ein Ordner geht nur allein, dann als
            ' ZIP mit seinem ganzen Inhalt (GalleryViewModel.DownloadContextFolder).
            If Not isParentEntry AndAlso (entries.Any(AddressOf IsDownloadable) OrElse
                                          (entries.Count = 1 AndAlso entries(0) IsNot Nothing AndAlso entries(0).IsFolderDownloadable)) Then
                AddIfOffered(list, commands.Download, FooterMenuCatalog.Download(commands.Download))
            End If
            ' Link zum Teilen: dieselben Bedingungen wie Herunterladen (lokale Dateien bzw. EIN
            ' Ordner); das Kommando gibt es nur im Browser (GalleryViewModel.CreateShareLinkAsync).
            If Not isParentEntry AndAlso (entries.Any(AddressOf IsDownloadable) OrElse
                                          (entries.Count = 1 AndAlso entries(0) IsNot Nothing AndAlso entries(0).IsFolderDownloadable)) Then
                AddIfOffered(list, commands.ShareLink, FooterMenuCatalog.ShareLink(commands.ShareLink))
            End If
            Divider(list)

            ' --- Stapelarbeit am Bild ----------------------------------------------------------
            ' "Anpassungen" (Untermenue) sammelt, was eine Bearbeitung auf die Bilder LEGT: ein Preset,
            ' die Anpassungen einer anderen Kachel, ein Wasserzeichen. Groesse, Ausgabe und Drehung
            ' bleiben im Hauptmenue.
            ' "Wasserzeichen verwalten" arbeitet an den Vorlagen und an keinem Bild: es steht auch
            ' ohne bearbeitbares Bild da, dann als einziger Eintrag direkt im Hauptmenue (AddGroup).
            ' Nur auf Ordnern nicht, wie "Neues Bild": wer einen Ordner anklickt, meint den Ordner.
            Dim adjustmentChildren As New List(Of Object)()
            If showResize Then
                AddIfOffered(adjustmentChildren, commands.ApplyFilter, FooterMenuCatalog.ApplyFilter(commands.ApplyFilter))
                ' KOPIEREN nur von EINER Kachel mit Rezept (RAW oder PSD mit .fpxmp), EINFÜGEN, sobald
                ' etwas in der Ablage liegt und mindestens ein Bild es annehmen kann. Dieselben
                ' Fragen, die auch beim Ausführen entscheiden.
                ' Im Editor gilt der geöffnete Stand statt der Datei (AdjustmentsFromOpenDocument).
                If commands.AdjustmentsFromOpenDocument OrElse
                   (singleItemActions AndAlso GalleryViewModel.HasCopyableAdjustments(first)) Then
                    AddIfOffered(adjustmentChildren, commands.CopyAdjustments, FooterMenuCatalog.CopyAdjustments(commands.CopyAdjustments))
                End If
                If commands.PasteAdjustments IsNot Nothing AndAlso GalleryViewModel.HasCopiedAdjustments AndAlso
                   (commands.AdjustmentsFromOpenDocument OrElse images.Any(AddressOf GalleryViewModel.CanPasteAdjustments)) Then
                    AddIfOffered(adjustmentChildren, commands.PasteAdjustments, FooterMenuCatalog.PasteAdjustments(commands.PasteAdjustments))
                    ' Unter denselben Bedingungen: dieselbe Ablage, nur mit der Frage davor.
                    AddIfOffered(adjustmentChildren, commands.PasteAdjustmentsWithChoice, FooterMenuCatalog.PasteAdjustmentsWithChoice(commands.PasteAdjustmentsWithChoice))
                End If
                AddIfOffered(adjustmentChildren, commands.ApplyWatermark, FooterMenuCatalog.ApplyWatermark(commands.ApplyWatermark))
            End If
            If Not folderOnly Then
                AddIfOffered(adjustmentChildren, commands.ManageWatermarks, FooterMenuCatalog.ManageWatermarks(commands.ManageWatermarks))
            End If
            AddGroup(list, adjustmentChildren, AddressOf FooterMenuCatalog.Adjustments)
            If showResize Then
                AddVariants(list, first, singleItemActions, commands)
                AddIfOffered(list, commands.ResizeImage, FooterMenuCatalog.ResizeImage(commands.ResizeImage))
            End If
            If showExport Then
                AddIfOffered(list, commands.ConvertTo, FooterMenuCatalog.ConvertTo(commands.ConvertTo))
                AddIfOffered(list, commands.ExportTo, FooterMenuCatalog.ExportTo(commands.ExportTo))
            End If
            If imageBatch Then
                AddIfOffered(list, commands.Print, FooterMenuCatalog.Print(commands.Print))
            End If
            If showCollage Then AddIfOffered(list, commands.CreateCollage, FooterMenuCatalog.CreateCollage(commands.CreateCollage))
            ' "Zusammenfuegen" (Untermenue): HDR, Fokusstapel, Panorama, mehrere Reihen und das Weiterarbeiten an einem
            ' Ergebnis. Einzeln waeren es bei einer Auswahl von Aufnahmen drei weitere Zeilen im Hauptmenue.
            Dim mergeChildren As New List(Of Object)()
            ' Im Zusammenfuegen oeffnen: eine einzelne lokale DNG oder ein TIFF mit Arbeitsstand
            ' (MergeSessionFile.HasSession liest nur den Kopf und den Anfang des XMP).
            If isSingle AndAlso first IsNot Nothing AndAlso Not first.IsRemoteAsset AndAlso Not isParentEntry AndAlso
               MergeSessionFile.HasSession(first.FilePath) Then
                AddIfOffered(mergeChildren, commands.OpenInMerge, FooterMenuCatalog.OpenInMerge(commands.OpenInMerge))
            End If
            If showMergeHdr Then AddIfOffered(mergeChildren, commands.MergeToHdr, FooterMenuCatalog.MergeToHdr(commands.MergeToHdr))
            If showMergeFocus Then AddIfOffered(mergeChildren, commands.MergeToFocusStack, FooterMenuCatalog.MergeToFocusStack(commands.MergeToFocusStack))
            If showMergePanorama Then AddIfOffered(mergeChildren, commands.MergeToPanorama, FooterMenuCatalog.MergeToPanorama(commands.MergeToPanorama))
            If showMergeSeries Then AddIfOffered(mergeChildren, commands.MergeSeries, FooterMenuCatalog.MergeSeries(commands.MergeSeries))
            AddGroup(list, mergeChildren, AddressOf FooterMenuCatalog.Merging)
            If imageBatch AndAlso Not videoOnly Then
                AddIfOffered(list, commands.RotateLeft, FooterMenuCatalog.RotateLeft(commands.RotateLeft))
                AddIfOffered(list, commands.RotateRight, FooterMenuCatalog.RotateRight(commands.RotateRight))
            End If
            Divider(list)

            ' --- Bewertung, Favorit, Etikett ---------------------------------------------------
            ' Keine Untermenues: Sterne, Herz und Farbkreise kommen als eigene Zeilen ins Menue.
            ' Der Zustand wird aus den betroffenen Bildern abgelesen und nur angezeigt, wenn ALLE
            ' denselben haben - bei gemischter Auswahl waere jede Anzeige gelogen.
            If imageBatch Then
                ' Nur die BILDER ablesen, nicht die ganze Markierung: ein mitmarkierter Ordner
                ' traegt weder Sterne noch Etikett und drueckte die Zeile sonst auf leer.
                ' Behalten und Verwerfen stehen neben dem Herz, nur fuer lokale Bilder: die Markierung
                ' lebt im lokalen Katalog.
                Dim pickCommand = If(Not videoOnly AndAlso images.All(Function(i) Not i.IsRemoteAsset), commands.PickState, Nothing)
                Dim ratingRow = Controls.MenuWidgets.RatingRow(CommonRating(images),
                                                              CommonFavorite(images),
                                                              commands.Rating, commands.Favorite,
                                                              CommonPickState(images), pickCommand, commands.ShownPickState)
                If ratingRow IsNot Nothing Then list.Add(ratingRow)
                Dim labelRow = Controls.MenuWidgets.ColorLabelRow(CommonColorLabel(images), commands.ColorLabel)
                If labelRow IsNot Nothing Then list.Add(labelRow)
                Divider(list)
            End If

            ' --- Aussortieren (Untermenue) -----------------------------------------------------
            ' Verwerfen selbst ist kein Eintrag mehr, sondern ein Knopf neben dem Herz. Hier bleiben
            ' Serie und Stapel, und die nur fuer EIN angeklicktes Bild - bei einer Auswahl waere
            ' offen, welche Serie gemeint ist. Im Untermenue, weil die Serieneintraege nur an einer
            ' Serie erscheinen und das Hauptmenue sonst von Bild zu Bild seine Laenge wechselte.
            If imageBatch AndAlso Not videoOnly AndAlso images.All(Function(i) Not i.IsRemoteAsset) Then
                Dim cullChildren As New List(Of Object)()
                Dim stack = If(isSingle, first?.Stack, Nothing)
                If stack IsNot Nothing AndAlso stack.IsBurst AndAlso Not stack.HasExposureBracket Then
                    AddIfOffered(cullChildren, commands.RejectRestOfStack, FooterMenuCatalog.RejectRestOfStack(commands.RejectRestOfStack))
                End If
                If stack IsNot Nothing AndAlso stack.IsBurst Then
                    ' Eine Serie oeffnet sich als eigene Ansicht, siehe GalleryViewModel.OpenOrCloseStack.
                    If first.IsInStackFocus Then
                        AddIfOffered(cullChildren, commands.ToggleStack, FooterMenuCatalog.CloseSeries(commands.ToggleStack))
                    Else
                        AddIfOffered(cullChildren, commands.ToggleStack, FooterMenuCatalog.OpenSeries(commands.ToggleStack))
                    End If
                ElseIf stack IsNot Nothing Then
                    If stack.LeadShot.Primary.IsStackExpanded Then
                        AddIfOffered(cullChildren, commands.ToggleStack, FooterMenuCatalog.CollapseStack(commands.ToggleStack))
                    Else
                        AddIfOffered(cullChildren, commands.ToggleStack, FooterMenuCatalog.ExpandStack(commands.ToggleStack))
                    End If
                End If
                AddIfOffered(cullChildren, commands.UndoMarks, FooterMenuCatalog.UndoMarks(commands.UndoMarks))
                AddGroup(list, cullChildren, AddressOf FooterMenuCatalog.Culling)
                Divider(list)
            End If

            ' --- Metadaten (Untermenue) --------------------------------------------------------
            ' Aufnahmeort und "Metadaten entfernen" arbeiten beide an den Angaben ZUR Aufnahme und
            ' gehoeren zusammen. Einzeln im Hauptmenue waeren es vier weitere Zeilen in einer
            ' Liste, die ohnehin lang ist.
            Dim metadataChildren = BuildMetadataChildren(images, isSingle, isParentEntry, imageBatch, commands)
            If metadataChildren.Count > 0 Then
                list.Add(FooterMenuCatalog.Metadata(metadataChildren))
                Divider(list)
            End If

            ' --- Öffnen mit (Untermenue) -------------------------------------------------------
            ' Gibt die ORIGINALDATEI an ein eingetragenes Programm, ohne Bearbeitungen und ohne
            ' Rueckweg. Nur lokale Dateien: ein Serverbild traegt einen Pseudo-Pfad, den kein
            ' fremdes Programm oeffnen kann. Ohne eingetragenes Programm faellt das Untermenue weg,
            ' wie "Metadaten" ohne erlaubten Eintrag.
            If commands.OpenWith IsNot Nothing AndAlso commands.OpenWithPrograms IsNot Nothing AndAlso
               entries.Any(AddressOf OpenWithService.IsOpenable) Then
                Dim openWithChildren As New List(Of Object)()
                For Each program In commands.OpenWithPrograms
                    If program Is Nothing OrElse String.IsNullOrWhiteSpace(program.ProgramPath) Then Continue For
                    openWithChildren.Add(FooterMenuCatalog.OpenWithProgram(commands.OpenWith, program))
                Next
                If openWithChildren.Count > 0 Then
                    list.Add(FooterMenuCatalog.OpenWith(openWithChildren))
                    Divider(list)
                End If
            End If

            ' --- Wege nach draussen ------------------------------------------------------------
            ' Beides zeigt auf einen Ort im Dateisystem. Ein SERVERELEMENT hat keinen - gleich von
            ' welchem Server -, und in einer Suchliste stehen die Treffer quer ueber den Bestand
            ' verstreut; der Sprung dorthin fuehrt aus der Trefferliste heraus und ist nicht das,
            ' was man beim Klick erwartet.
            '
            ' OHNE Auswahl bleiben beide: dann meinen sie den offenen Ordner. Ein Menue, in dem
            ' nichts steht, weil gerade nichts markiert ist, hilft niemandem - es gibt genug, was
            ' auch ohne Bild geht.
            '
            ' Bei MEHREREN Elementen nimmt "Pfad kopieren" alle; der Dateimanager zeigt nur eines.
            If Not isParentEntry AndAlso Not isVirtual AndAlso Not entries.Any(Function(i) i.IsRemoteAsset) Then
                AddIfOffered(list, commands.CopyPath, FooterMenuCatalog.CopyPath(commands.CopyPath))
                If entries.Count <= 1 Then
                    AddIfOffered(list, commands.ShowInFileManager, FooterMenuCatalog.ShowInFileManager(commands.ShowInFileManager))
                End If
                Divider(list)
            End If

            ' Eine zugeklappte Serie loescht man nicht als Ganzes, siehe GalleryViewModel.DeleteSelected.
            If Not isParentEntry AndAlso first IsNot Nothing AndAlso first.CanFileOperationDelete AndAlso
               Not entries.Any(Function(i) i.IsCollapsedBurst) Then
                If first.IsRemoteAsset AndAlso Not String.IsNullOrEmpty(first.ServerAlbumId) Then
                    AddIfOffered(list, commands.Delete, FooterMenuCatalog.RemoveFromAlbum(commands.Delete))
                Else
                    AddIfOffered(list, commands.Delete, FooterMenuCatalog.Delete(commands.Delete))
                End If
            End If

            TidySeparators(list)
            Return list
        End Function

        ''' <summary>Die Eintraege des Untermenues "Metadaten". Leer heisst: das Untermenue faellt
        ''' ganz weg - ein Menuepunkt, der aufklappt und nichts zeigt, ist schlechter als keiner.
        '''
        ''' Der Aufnahmeort geht in Datei, Beistelldatei und Katalog (siehe GeotagService). Ein
        ''' SERVERBILD hat keine Datei, die ihn tragen koennte, und sein Katalogeintrag haengt an
        ''' einem Pseudo-Pfad - der Ort bliebe dort haengen und erreichte nie das Bild. Deshalb
        ''' zaehlen hier nur lokale Bilder.</summary>
        Private Shared Function BuildMetadataChildren(images As IList(Of ImageItem),
                                                      isSingle As Boolean,
                                                      isParentEntry As Boolean,
                                                      imageBatch As Boolean,
                                                      commands As MenuCommands) As IReadOnlyList(Of Object)
            Dim children As New List(Of Object)()
            If isParentEntry Then Return children

            Dim localImages = images.Where(Function(i) Not i.IsRemoteAsset AndAlso
                                                       Not String.IsNullOrEmpty(i.FilePath)).ToList()
            If localImages.Count > 0 Then
                ' KOPIEREN nur, wo es etwas zu kopieren gibt: genau ein Bild, und das mit
                ' Koordinate. Der Blick in den Katalog kostet eine Abfrage beim Rechtsklick - ein
                ' sichtbarer Eintrag, der nichts tut, kostet mehr.
                If isSingle AndAlso localImages.Count = 1 Then
                    Dim stored = LibraryService.Instance.GetGpsCoordinates(localImages(0).FilePath)
                    If stored.Latitude.HasValue AndAlso stored.Longitude.HasValue Then
                        AddIfOffered(children, commands.CopyPlace, FooterMenuCatalog.CopyPlace(commands.CopyPlace))
                        ' Die Karte lohnt nur fuer EIN Bild mit Ort - bei einer Auswahl waere
                        ' unklar, wessen Ort sie zeigt. Dieselbe Bedingung wie beim Kopieren.
                        AddIfOffered(children, commands.OpenPlaceInOsm,
                                     FooterMenuCatalog.OpenPlaceInOsm(commands.OpenPlaceInOsm))
                    End If
                End If
                ' EINFUEGEN und SETZEN gelten fuer die ganze Auswahl - der Regelfall ist eine Reihe
                ' Aufnahmen vom selben Ort.
                If GeotagClipboard.HasCoordinate Then
                    AddIfOffered(children, commands.PastePlace,
                                 FooterMenuCatalog.PastePlace(commands.PastePlace, GeotagClipboard.Label))
                End If
                AddIfOffered(children, commands.SetPlace, FooterMenuCatalog.SetPlace(commands.SetPlace))
                ' Der Weg ueber eine Aufzeichnung steht direkt daneben: dieselbe Frage, nur
                ' beantwortet die Aufnahmezeit sie hier selbst.
                AddIfOffered(children, commands.SetPlaceFromTrack,
                             FooterMenuCatalog.SetPlaceFromTrack(commands.SetPlaceFromTrack))
                ' LOESCHEN nur, wo einer steht - bei einer Auswahl reicht EIN Bild mit Ort. EINE
                ' Abfrage fuer die ganze Auswahl, nicht eine je Bild: bei einem grossen Stapel
                ' waere der Rechtsklick sonst spuerbar traege.
                If LibraryService.Instance.AnyGpsCoordinates(localImages.Select(Function(i) i.FilePath)) Then
                    AddIfOffered(children, commands.RemovePlace, FooterMenuCatalog.RemovePlace(commands.RemovePlace))
                End If

                ' Der Urheberrechtshinweis gilt IMMER fuer die ganze Auswahl und braucht keinen
                ' Blick in den Katalog: er steht in der Datei, nicht bei uns. Ein Trenner davor,
                ' weil er eine andere Angabe meint als der Aufnahmeort darueber.
                children.Add(FooterMenuCatalog.Divider())
                AddIfOffered(children, commands.SetDescription, FooterMenuCatalog.SetDescription(commands.SetDescription))
                AddIfOffered(children, commands.SetCopyright, FooterMenuCatalog.SetCopyright(commands.SetCopyright))
                AddIfOffered(children, commands.SetCaptureDate, FooterMenuCatalog.SetCaptureDate(commands.SetCaptureDate))

                ' Datei und Katalog abgleichen. Der Vergleich gilt EINEM Bild: zwei Spalten fuer
                ' eine ganze Auswahl liessen sich nicht lesen. Die beiden Uebertragungen gelten der
                ' ganzen Auswahl.
                children.Add(FooterMenuCatalog.Divider())
                If localImages.Count = 1 Then
                    AddIfOffered(children, commands.CompareMetadata, FooterMenuCatalog.CompareMetadata(commands.CompareMetadata))
                End If
                AddIfOffered(children, commands.ImportMetadataToCatalog,
                             FooterMenuCatalog.ImportMetadataToCatalog(commands.ImportMetadataToCatalog))
                AddIfOffered(children, commands.WriteCatalogToFiles,
                             FooterMenuCatalog.WriteCatalogToFiles(commands.WriteCatalogToFiles))
                ' Nur die Stichwoerter und nur in die Bilddatei, je fuer die eigenen und die der
                ' Bilderkennung; angeboten, wo ein beschreibbares Bild welche hat.
                Dim keywordPaths = localImages.Select(Function(i) i.FilePath).Where(AddressOf ImageProcessor.CanWriteKeywordsInto).ToList()
                If commands.WriteKeywordsToFiles IsNot Nothing AndAlso LibraryService.Instance.AnyTags(keywordPaths) Then
                    children.Add(FooterMenuCatalog.WriteKeywordsToFiles(commands.WriteKeywordsToFiles))
                End If
                If commands.WriteAiTagsToFiles IsNot Nothing AndAlso LibraryService.Instance.AnyAiTags(keywordPaths) Then
                    children.Add(FooterMenuCatalog.WriteAiTagsToFiles(commands.WriteAiTagsToFiles))
                End If

                ' Eine bewusste Neu-Analyse ersetzt nur unsere Katalogtags; sie braucht weder die
                ' aktivierte Katalog-Automatik noch Schreibzugriff auf XMP. Der Eintrag steht bei
                ' den übrigen Aufnahmeangaben, weil das Ergebnis optional als XMP-Metadatum
                ' zurückgeschrieben wird.
                ' Auch ohne geladenes Modell: der Eintrag fragt dann nach dem Download.
                If ImageTaggingService.Available OrElse AiModelService.RuntimeAvailable Then
                    children.Add(FooterMenuCatalog.Divider())
                    AddIfOffered(children, commands.ReanalyzeAiTags,
                                 FooterMenuCatalog.ReanalyzeAiTags(commands.ReanalyzeAiTags))
                End If
                ' ENTFERNEN steht als eigene Aktion daneben, aber nur, wo es etwas zu entfernen gibt
                ' - EINE Abfrage fuer die ganze Auswahl, wie beim Aufnahmeort. Es haengt nicht am
                ' Modell: wer es deinstalliert hat, will die Begriffe vielleicht gerade loswerden.
                Dim localPaths = localImages.Select(Function(i) i.FilePath).ToList()
                If commands.RemoveAiTags IsNot Nothing AndAlso LibraryService.Instance.AnyAiTags(localPaths) Then
                    If Not (ImageTaggingService.Available OrElse AiModelService.RuntimeAvailable) Then children.Add(FooterMenuCatalog.Divider())
                    children.Add(FooterMenuCatalog.RemoveAiTags(commands.RemoveAiTags))
                End If

                ' Personen: suchen, wo die Gesichtserkennung eingeschaltet ist, entfernen, wo
                ' Gesichter stehen. Ein eigener Block, weil es um Personen geht, nicht um Stichwoerter.
                children.Add(FooterMenuCatalog.Divider())
                If FaceDetectionService.Enabled Then
                    AddIfOffered(children, commands.ScanFaces, FooterMenuCatalog.ScanFaces(commands.ScanFaces))
                End If
                If commands.RemoveFaces IsNot Nothing AndAlso LibraryService.Instance.AnyFaces(localPaths) Then
                    children.Add(FooterMenuCatalog.RemoveFaces(commands.RemoveFaces))
                End If
            End If

            ' Auch reine Serverauswahlen haben eine bewusste Neu-Analyse. Sie schreibt nur in den
            ' lokalen Serverindex; XMP ist dafür weder Voraussetzung noch Nebenwirkung.
            If imageBatch AndAlso localImages.Count = 0 AndAlso (ImageTaggingService.Available OrElse AiModelService.RuntimeAvailable) Then
                If children.Count > 0 Then children.Add(FooterMenuCatalog.Divider())
                AddIfOffered(children, commands.ReanalyzeAiTags,
                             FooterMenuCatalog.ReanalyzeAiTags(commands.ReanalyzeAiTags))
            End If

            ' Metadaten entfernen schreibt die DATEI neu. Ein Serverbild hat keine, die wir
            ' anfassen koennten - dort taete der Eintrag nichts. Genau das fragt CanRemoveMetadata,
            ' und genau daran hing der Eintrag frueher schon: als Bindung im Menue-XAML. Beim
            ' Umbau ging sie verloren, weil die Regeln aus der Sichtbarkeits-LOGIK gezogen wurden.
            If imageBatch AndAlso images.All(Function(i) i.CanRemoveMetadata) Then
                If children.Count > 0 Then children.Add(FooterMenuCatalog.Divider())
                AddIfOffered(children, commands.RemoveMetadata, FooterMenuCatalog.RemoveMetadata(commands.RemoveMetadata))
            End If

            TidySeparators(children)
            Return children
        End Function

        ''' <summary>Das Untermenue "Varianten" fuer EINE lokale RAW oder PSD: Anlegen einer weiteren
        ''' Variante neben dem Bild, und fuer eine zusaetzliche Variante Umbenennen und Loeschen. Die
        ''' Standardvariante ist die Datei selbst: sie hat keinen eigenen Namen, und geloescht wird
        ''' sie mit der Datei.
        '''
        ''' In der Galerie ist jede Variante eine eigene Kachel, dort steht keine Liste. Betrachter
        ''' und Editor zeigen EIN Bild und reichen SwitchVariant herein: oben stehen dann
        ''' "Standard" und die zusaetzlichen Varianten, die gezeigte mit Haken, und ein Klick
        ''' wechselt, welche zu sehen ist.
        '''
        ''' Gelesen wird die Begleitdatei beim Oeffnen des Menues, eine kleine Datei fuer ein Bild.</summary>
        Private Shared Sub AddVariants(list As List(Of Object), first As ImageItem, singleItemActions As Boolean,
                                       commands As MenuCommands)
            If Not singleItemActions OrElse commands.NewVariant Is Nothing Then Return
            If Not GalleryViewModel.CanHaveVariants(first) Then Return
            Dim children As New List(Of Object)()
            If commands.SwitchVariant IsNot Nothing Then
                children.Add(FooterMenuCatalog.VariantEntry(GalleryViewModel.DefaultVariantName(), Not first.IsVariant,
                                                       commands.SwitchVariant, ""))
                For Each sidecarVariant In RawSidecarService.ReadVariants(first.FilePath)
                    children.Add(FooterMenuCatalog.VariantEntry(sidecarVariant.Name,
                                                           String.Equals(sidecarVariant.Id, first.VariantId, StringComparison.OrdinalIgnoreCase),
                                                           commands.SwitchVariant, sidecarVariant.Id))
                Next
            End If
            Divider(children)
            AddIfOffered(children, commands.NewVariant, FooterMenuCatalog.NewVariant(commands.NewVariant))
            AddIfOffered(children, commands.NewVariantFromStartValues,
                         FooterMenuCatalog.NewVariantFromStartValues(commands.NewVariantFromStartValues))
            If first.IsVariant Then
                AddIfOffered(children, commands.RenameVariant, FooterMenuCatalog.RenameVariant(commands.RenameVariant))
            End If
            ' Loeschen laesst sich auch die Standardvariante, solange es eine zusaetzliche gibt:
            ' dann rueckt die erste auf, und die Datei bleibt.
            If first.IsVariant OrElse RawSidecarService.ReadVariants(first.FilePath).Count > 0 Then
                AddIfOffered(children, commands.DeleteVariant, FooterMenuCatalog.DeleteVariant(commands.DeleteVariant))
            End If
            TidySeparators(children)
            list.Add(FooterMenuCatalog.Variants(children))
        End Sub

        ''' <summary>Laesst sich das Element herunterladen? Die Regel steht am Element
        ''' (<see cref="ImageItem.IsDownloadable"/>), weil das Abzeichen auf der Kachel dieselbe
        ''' braucht.</summary>
        Friend Shared Function IsDownloadable(item As ImageItem) As Boolean
            Return item IsNot Nothing AndAlso item.IsDownloadable
        End Function

        ''' <summary>Gibt es fuer diese Elemente "Bildgröße ändern"? Das Menue und die Knoepfe in der Leiste
        ''' des Betrachters fragen hier. Bildgroesse, Wasserzeichen und Filter fragen genau die Funktion,
        ''' die auch beim Ausfuehren entscheidet.</summary>
        Friend Shared Function OffersResize(items As IEnumerable(Of ImageItem)) As Boolean
            Dim images = BatchImages(items)
            Return images.Count > 0 AndAlso images.All(Function(i) GalleryViewModel.IsBatchImageEditReadable(i.FilePath))
        End Function

        ''' <summary>Gibt es fuer diese Elemente "Konvertieren nach" und "Exportieren nach"?</summary>
        Friend Shared Function OffersExport(items As IEnumerable(Of ImageItem)) As Boolean
            Return BatchImages(items).Any(Function(i) GalleryViewModel.IsBatchExportable(i.FilePath))
        End Function

        ''' <summary>Die Bilder, an denen eine Stapelarbeit moeglich ist. Leer beim Eintrag "..", auf einem
        ''' nicht erreichbaren Laufwerk und im Papierkorb; dort endet das Menue vor diesen Eintraegen.</summary>
        Private Shared Function BatchImages(items As IEnumerable(Of ImageItem)) As List(Of ImageItem)
            Dim entries = If(items, Enumerable.Empty(Of ImageItem)()).Where(Function(i) i IsNot Nothing).ToList()
            If entries.Count = 0 OrElse entries(0).IsParentFolderEntry OrElse entries.Any(Function(i) i.IsOffline) OrElse
               entries.All(Function(i) i.IsTrashed) Then Return New List(Of ImageItem)()
            Return entries.Where(Function(i) i.IsImage).ToList()
        End Function

        ''' Nimmt den Eintrag nur auf, wenn der Bereich das Kommando ueberhaupt anbietet.
        Private Shared Sub AddIfOffered(list As List(Of Object), command As Object, entry As AppAction)
            If command IsNot Nothing Then list.Add(entry)
        End Sub

        ''' <summary>Haengt eine Gruppe als Untermenue an. Steht nur EIN Eintrag darin, kommt er
        ''' direkt ins Hauptmenue: ein Untermenue fuer eine einzige Zeile kostet einen Schritt und
        ''' spart nichts. Ohne Eintrag faellt die Gruppe ganz weg, wie "Metadaten".</summary>
        Private Shared Sub AddGroup(list As List(Of Object), children As List(Of Object),
                                    makeGroup As Func(Of IReadOnlyList(Of Object), AppAction))
            TidySeparators(children)
            Dim entries = children.Where(Function(o) Not TypeOf o Is Avalonia.Controls.Separator).ToList()
            If entries.Count = 0 Then Return
            If entries.Count = 1 Then
                list.Add(entries(0))
            Else
                list.Add(makeGroup(children))
            End If
        End Sub

        Private Shared Sub Divider(list As List(Of Object))
            list.Add(FooterMenuCatalog.Divider())
        End Sub

        ''' <summary>Die Bewertung, wenn ALLE betroffenen Bilder dieselbe haben, sonst keine.
        ''' Bei gemischter Auswahl waere jede angezeigte Zahl gelogen.</summary>
        Private Shared Function CommonRating(items As IList(Of ImageItem)) As Integer
            If items Is Nothing OrElse items.Count = 0 Then Return 0
            Dim first = items(0).Rating
            For Each item In items
                If item Is Nothing OrElse item.Rating <> first Then Return 0
            Next
            Return first
        End Function

        ''' <summary>Das Etikett, wenn ALLE betroffenen Bilder dasselbe tragen, sonst keines.</summary>
        Private Shared Function CommonColorLabel(items As IList(Of ImageItem)) As String
            If items Is Nothing OrElse items.Count = 0 Then Return ""
            Dim first = If(items(0)?.ColorLabel, "")
            For Each item In items
                If item Is Nothing OrElse Not String.Equals(If(item.ColorLabel, ""), first, StringComparison.OrdinalIgnoreCase) Then Return ""
            Next
            Return first
        End Function

        ''' <summary>Behalten oder Verwerfen, wenn ALLE betroffenen Bilder es tragen, sonst keines.</summary>
        Private Shared Function CommonPickState(items As IList(Of ImageItem)) As Integer
            If items Is Nothing OrElse items.Count = 0 Then Return 0
            Dim first = items(0).PickState
            For Each item In items
                If item Is Nothing OrElse item.PickState <> first Then Return 0
            Next
            Return first
        End Function

        ''' <summary>Favorit nur, wenn ALLE betroffenen Bilder einer sind.</summary>
        Private Shared Function CommonFavorite(items As IList(Of ImageItem)) As Boolean
            If items Is Nothing OrElse items.Count = 0 Then Return False
            For Each item In items
                If item Is Nothing OrElse Not item.IsFavorite Then Return False
            Next
            Return True
        End Function

        ''' <summary>Trenner am Anfang, am Ende und doppelte entfernen. Ohne das haengen sie
        ''' herum, sobald eine ganze Gruppe wegfaellt - und das passiert staendig, weil fast jede
        ''' Gruppe an einer Bedingung haengt.</summary>
        Private Shared Sub TidySeparators(list As List(Of Object))
            Dim isDivider = Function(o As Object) TypeOf o Is Avalonia.Controls.Separator

            While list.Count > 0 AndAlso isDivider(list(0))
                list.RemoveAt(0)
            End While
            While list.Count > 0 AndAlso isDivider(list(list.Count - 1))
                list.RemoveAt(list.Count - 1)
            End While
            Dim i = list.Count - 1
            While i > 0
                If isDivider(list(i)) AndAlso isDivider(list(i - 1)) Then list.RemoveAt(i)
                i -= 1
            End While
        End Sub

    End Class

End Namespace
