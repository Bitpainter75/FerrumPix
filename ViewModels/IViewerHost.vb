Imports System
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace ViewModels

    ''' <summary>Alles, was der Betrachter vom Anwendungsrahmen braucht — und sonst nichts.
    '''
    ''' Vorher verlangte sein Konstruktor das ganze <see cref="MainWindowViewModel"/>. Das ist der
    ''' Anwendungsrumpf: sein Konstruktor baut Galerie, Editor und Einstellungen auf, liest die
    ''' gespeicherten Einstellungen und öffnet gleich den Startordner. Ein Prüfstand, der nur den
    ''' Bildvergleich messen will, zieht damit die halbe Anwendung samt Ordnerscan hoch — und
    ''' bekommt einen Betrachter, dessen Ausgangszustand von den Einstellungen des Nutzers abhängt.
    ''' Deshalb hing der Vergleich (geteilter Zoom, Fokus, Anheften, Weiterblättern der rechten
    ''' Fläche) ohne einen einzigen Wächter in der Luft.
    '''
    ''' Die Liste hier ist vollständig — der Betrachter fasst nichts anderes am Rahmen an. Wer eine
    ''' weitere Abhängigkeit einführt, trägt sie hier ein; wächst die Liste, ist das das Zeichen,
    ''' dass die Zuständigkeit verrutscht.
    '''
    ''' <see cref="Gallery"/>, <see cref="Editor"/> und <see cref="Settings"/> dürfen Nothing sein:
    ''' der Betrachter prüft an jeder Lesestelle darauf und fällt auf die Vorgabewerte zurück.</summary>
    Public Interface IViewerHost

        ''' <summary>Fragt vor dem Zuschneiden einer Datei, deren Bildpunkte sich dabei aendern:
        ''' in die Datei, als Kopie daneben oder gar nicht.</summary>
        Function AskCropSaveTargetAsync(fileName As String) As Task(Of CropSaveTarget)

        ReadOnly Property Settings As SettingsViewModel
        ReadOnly Property Gallery As GalleryViewModel
        ReadOnly Property Editor As EditorViewModel

        Property CurrentMode As AppMode
        Sub ToggleFullscreen()
        Sub RefreshWindowTitle()
        Sub ShowNewDocumentDialog()
        Sub ShowWatermarkManager()
        ReadOnly Property IsFullscreen As Boolean
        ''' <summary>Ein Vollbild, das aus einem noch nicht gespeicherten Editorbild geöffnet wurde,
        ''' zeigt bewusst nur dieses Bild: Weiterblättern würde die offene Bearbeitung verdecken.
        ''' Der Betrachter fragt diese Regel an seiner einzigen Navigationsschleuse ab.</summary>
        ReadOnly Property IsFullscreenNavigationLocked As Boolean
        Sub EnterFullscreen()

        Function OpenImageInEditor(path As String,
                                   Optional allPaths As List(Of String) = Nothing,
                                   Optional cacheScopeId As String = Nothing,
                                   Optional cacheScopeName As String = Nothing,
                                   Optional forceSaveAsOnly As Boolean = False,
                                   Optional immichAlbumId As String = Nothing,
                                   Optional nextcloudSource As Models.NextcloudOrigin = Nothing,
                                   Optional displayFileName As String = Nothing) As Task
        Sub BackToGallery(Optional sourcePath As String = Nothing)
        ''' <summary>Zur Galerie wechseln und dort alle Bilder mit diesem Stichwort zeigen.</summary>
        Sub OpenTagSearchInGallery(tag As String)

        Function ShowMessageAsync(titleText As String, messageText As String,
                                  Optional confirmText As String = "OK") As Task
        Function ShowConfirmAsync(titleText As String, messageText As String,
                                  Optional confirmText As String = "OK",
                                  Optional cancelText As String = "Abbrechen") As Task(Of Boolean)
        Function ShowDeleteConfirmAsync(titleText As String, messageText As String, permanent As Boolean,
                                        Optional confirmText As String = "OK",
                                        Optional cancelText As String = "Abbrechen") As Task(Of Boolean)

        ''' <summary>Der gemeinsame Loeschweg. <paramref name="listFileNames"/> nennt in der
        ''' Rueckfrage bei mehreren Dateien ihre Namen (Ordnervergleich, "Behalten, uebrige
        ''' loeschen").</summary>
        Sub RequestDeletePaths(paths As IEnumerable(Of String),
                               Optional afterDelete As Action = Nothing,
                               Optional beforeDelete As Action = Nothing,
                               Optional listFileNames As Boolean = False)
        ''' <summary>Fragt den neuen Namen ab und benennt um. <paramref name="pairPartner"/> ist die
        ''' verborgene Datei eines zugeklappten RAW+JPEG-Paares; sie bekommt denselben Namen, oder es
        ''' wird keine der beiden umbenannt.</summary>
        Sub RequestRenamePath(itemPath As String, Optional afterRename As Action(Of String) = Nothing,
                              Optional pairPartner As String = Nothing)

        Sub ReloadThumbnailsForFile(path As String)
        Sub ShowPrintDialog(imagePaths As IEnumerable(Of String),
                            Optional title As String = Nothing,
                            Optional tempFile As String = Nothing)

    End Interface

    ''' <summary>Wohin ein Zuschnitt aus dem Betrachter bei einer Datei geht, deren Bildpunkte sich
    ''' dabei aendern (JPG, PNG, WebP ohne Rezept daneben).</summary>
    Public Enum CropSaveTarget
        Cancelled
        Original
        Copy
    End Enum

End Namespace
