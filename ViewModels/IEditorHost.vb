Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace ViewModels

    ''' <summary>Alles, was der Editor vom Anwendungsrahmen braucht - und sonst nichts.
    '''
    ''' Dieselbe Begruendung wie bei <see cref="IViewerHost"/>: der Konstruktor verlangte vorher das
    ''' ganze <see cref="MainWindowViewModel"/>. Das ist der Anwendungsrumpf, dessen Konstruktor
    ''' Galerie, Betrachter und Einstellungen aufbaut, die gespeicherten Einstellungen liest und
    ''' gleich den Startordner oeffnet. Ein Pruefstand, der nur eine Rechenstufe des Editors messen
    ''' will, zieht damit die halbe Anwendung samt Ordnerscan hoch - und bekaeme einen Editor, dessen
    ''' Ausgangszustand von den Einstellungen des Nutzers abhaengt.
    '''
    ''' Genau deshalb lagen die geometrischen Umrechnungen des Editors (Anzeigeraum gegen Quellraum,
    ''' Stuetzpunktraster der Gitterverzerrung, Objekt- und Maskenkoordinaten unter Beschnitt und
    ''' Drehung) ohne einen einzigen Waechter in der Luft: sie sind reine Rechnung, aber ohne
    ''' instanziierbares ViewModel nicht messbar.
    '''
    ''' Die Liste hier ist vollstaendig - der Editor fasst nichts anderes am Rahmen an. Wer eine
    ''' weitere Abhaengigkeit einfuehrt, traegt sie hier ein; waechst die Liste, ist das das Zeichen,
    ''' dass die Zustaendigkeit verrutscht.
    '''
    ''' <see cref="Settings"/>, <see cref="Gallery"/> und <see cref="Viewer"/> duerfen Nothing sein:
    ''' der Editor prueft an jeder Lesestelle darauf und faellt auf die Vorgabewerte zurueck. Der
    ''' Rahmen selbst darf ebenfalls Nothing sein - dann sind Dialoge und Moduswechsel wirkungslos,
    ''' was fuer einen Pruefstand ohne Fenster genau richtig ist.</summary>
    Public Interface IEditorHost

        ReadOnly Property Settings As SettingsViewModel
        ReadOnly Property Gallery As GalleryViewModel
        ReadOnly Property Viewer As ViewerViewModel

        Property CurrentMode As AppMode
        Sub ToggleFullscreen()
        Sub RefreshWindowTitle()
        ''' <summary>Zur Galerie wechseln und dort alle Bilder mit diesem Stichwort zeigen.</summary>
        Sub OpenTagSearchInGallery(tag As String)
        Sub ShowNewDocumentDialog()
        Sub ShowWatermarkManager()
        Sub ShowGalleryAtRealFolder()
        ''' <summary>Umbenennen laeuft ueber den Rahmen, weil dort der Dialog sitzt. Der
        ''' Rueckruf bekommt den NEUEN Pfad - der Editor muss sein geoeffnetes Bild nachziehen.</summary>
        Sub RequestRenamePath(itemPath As String, Optional afterRename As Action(Of String) = Nothing,
                              Optional pairPartner As String = Nothing)

        Function ShowMessageAsync(titleText As String, messageText As String,
                                  Optional confirmText As String = "OK") As Task
        Function ShowConfirmAsync(titleText As String, messageText As String,
                                  Optional confirmText As String = "OK",
                                  Optional cancelText As String = "Abbrechen") As Task(Of Boolean)
        Function ShowSaveChangesAsync(titleText As String,
                                      messageText As String) As Task(Of SaveChangesDialogResult)
        ''' <summary>Die Frage nach einer offenen Arbeit beim Verlassen: Anwenden (Save), Verwerfen
        ''' (Discard) oder Abbrechen und bleiben (Cancelled, auch mit ESC).</summary>
        Function ShowApplyOrDiscardAsync(titleText As String,
                                         messageText As String) As Task(Of SaveChangesDialogResult)
        ''' <summary>Der Dialog "Anpassung speichern": Name, Ordner und Auswahl der Regler, die die
        ''' Vorlage enthalten soll; mit dialog.IsPaste derselbe Dialog als "Einfügen mit Auswahl".
        ''' Den Inhalt baut der Aufrufer, der Rahmen zeigt ihn nur. True heisst bestaetigt; was dann
        ''' gilt, steht in <paramref name="dialog"/>.</summary>
        Function ShowAdjustmentPresetSaveAsync(dialog As AdjustmentPresetSaveDialogViewModel) As Task(Of Boolean)
        ''' <summary>Das Fenster "Anpassungen verwalten". Den Inhalt baut der Editor, der Rahmen
        ''' zeigt ihn, bis er geschlossen wird.</summary>
        Function ShowAdjustmentPresetManagerAsync(manager As AdjustmentPresetManagerViewModel) As Task
        ''' <summary>Wechselt in die Einstellungen; vom Hinweis, dass der Ordner der Anpassungen
        ''' nicht erreichbar ist.</summary>
        Sub OpenSettings()
        ''' <summary>Die Frage, wenn "Speichern" ins Rezept neben dem Bild gehen soll, die Bearbeitung
        ''' aber nicht hineinpasst (Pinsel, Retusche, gerasterte Ebenen, Objekte): als Projekt neben
        ''' dem Bild, als neue Datei ueber "Speichern unter", oder abbrechen. Steht an Stelle eines
        ''' grauen Knopfs, der nicht sagt, warum.</summary>
        Function ShowRecipeDoesNotFitAsync(fileName As String) As Task(Of RecipeDoesNotFitChoice)
        ''' <summary>Die Frage beim Oeffnen einer Affinity-Datei, von der nicht alles ankommt: mit
        ''' Ebenen, nur die Vorschau, oder gar nicht. <paramref name="message"/> nennt, was fehlt.</summary>
        Function ShowAffinityOpenAsync(message As String) As Task(Of AffinityOpenChoice)
        ''' <summary>Die Frage, wenn "Speichern" ueber die geoeffnete Datei ginge, die ein anderes
        ''' Programm seit dem Oeffnen geaendert hat: ueberschreiben, als neue Datei ueber "Speichern
        ''' unter", oder abbrechen. <paramref name="recipeBeside"/>: Speichern ginge ins Rezept neben
        ''' der Datei, Ueberschreiben legt es neben die geaenderte Fassung.</summary>
        Function ShowSourceChangedOnDiskAsync(fileName As String,
                                              Optional recipeBeside As Boolean = False) As Task(Of SourceChangedChoice)
        ''' <summary>Die Frage nach einer gleichnamigen Datei. Gehoert hierher und nicht in den
        ''' Editor: den Dialog kennt der Anwendungsrahmen, der Editor kennt nur die Antwort.
        '''
        ''' <paramref name="incomingIsPlanned"/> unterscheidet die beiden Anlaesse: beim Kopieren und
        ''' Verschieben kommt eine VORHANDENE Datei herueber und ihre Angaben stimmen; beim Stapel
        ''' und beim Speichern wird eine neue erst GERECHNET, und dann darf der Dialog nicht die
        ''' Werte der Quelle als die der neuen Datei zeigen.</summary>
        Function ShowFileConflictAsync(existingPath As String,
                                       incomingPath As String,
                                       Optional incomingIsPlanned As Boolean = False) As Task(Of FileConflictDialogResult)
        Function ShowSaveAsAsync(titleText As String,
                                 messageText As String,
                                 initialBaseName As String,
                                 initialFormat As String,
                                 Optional initialJpgQuality As Integer = 0,
                                 Optional confirmText As String = "Speichern",
                                 Optional cancelText As String = "Abbrechen",
                                 Optional deepSourceAvailable As Boolean = False) As Task(Of SaveAsDialogResult)
        ''' <summary>Löst die gemeinsame Platzhaltersprache für einen vorgeschlagenen Dateinamen auf.</summary>
        Function ExpandTargetNamePattern(pattern As String, sourcePath As String, counter As Integer,
                                         Optional appendSourceExtension As Boolean = False,
                                         Optional baseNameOverride As String = Nothing) As String
        ''' <summary>Löst eine Ordnervorlage für ein Bild auf ({folder}, {pictures}, Aufnahmedatum ...;
        ''' siehe TargetFolderTemplate). Ein Ordner ohne Platzhalter kommt unverändert zurück.</summary>
        Function ExpandTargetFolderTemplate(template As String, sourcePath As String,
                                            Optional sourceFolder As String = Nothing) As String

        Sub RequestDeletePaths(paths As IEnumerable(Of String),
                               Optional afterDelete As Action = Nothing,
                               Optional beforeDelete As Action = Nothing,
                               Optional listFileNames As Boolean = False)
        Sub ReloadThumbnailsForFile(path As String)
        Sub ShowPrintDialog(imagePaths As IEnumerable(Of String),
                            Optional title As String = Nothing,
                            Optional tempFile As String = Nothing)

    End Interface

End Namespace
