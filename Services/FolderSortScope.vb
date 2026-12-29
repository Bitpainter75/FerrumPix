Imports System

Namespace Services

    ''' <summary>Die Sortierung nach Ordner bezieht die Unterordner von selbst ein und nimmt das
    ''' zurueck, sobald anders sortiert wird. Hier stehen die Staende, die dafuer gemerkt werden
    ''' (AppSettings.GalleryFolderSortScope).</summary>
    Public NotInheritable Class FolderSortScope

        ''' <summary>Nichts zurueckzunehmen: die Unterordner stehen, wie der Nutzer sie will.</summary>
        Public Const None As String = ""

        ''' <summary>Von der Sortierung eingeschaltet, vorher aus.</summary>
        Public Const Switched As String = "Switched"

        ''' <summary>Nach Ordner sortiert, wo es keine Unterordner gibt (Trefferliste, Server): beim
        ''' naechsten Ordner, der welche haben kann, werden sie einbezogen.</summary>
        Public Const Pending As String = "Pending"

        Private Sub New()
        End Sub

        ''' <summary>Bringt den Merker mit Sortierung und Schalter in Einklang. Ein Stand, den nur
        ''' die Sortierung nach Ordner eingeschaltet hat, gilt ohne sie nicht weiter: eine aeltere
        ''' Fassung kennt den Merker nicht und kann die Sortierung allein umgestellt haben.</summary>
        Public Shared Sub Normalize(settings As AppSettings)
            Dim sortsByFolder = settings.GallerySortMode = "Folder"
            Select Case settings.GalleryFolderSortScope
                Case Switched
                    If sortsByFolder AndAlso settings.GalleryIncludeSubfolders Then Return
                    settings.GalleryIncludeSubfolders = False
                Case Pending
                    If sortsByFolder AndAlso Not settings.GalleryIncludeSubfolders Then Return
            End Select
            settings.GalleryFolderSortScope = None
        End Sub

    End Class

End Namespace
