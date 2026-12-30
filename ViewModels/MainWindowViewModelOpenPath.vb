Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Eine Datei oder einen Ordner von aussen in der laufenden Anwendung oeffnen. Eine Datei
    ''' steht danach im Betrachter und die Galerie in ihrem Ordner, ein Ordner steht in der Galerie. Der
    ''' EINE Weg dafuer; heute ruft ihn das Ablegen auf dem Betrachter (Views/ViewerViewFileDrop.vb).
    ''' Gelesen wird am Ort, kopiert, verschoben oder geschrieben wird nichts.</summary>
    Partial Public Class MainWindowViewModel

        ''' <summary>Der erste Eintrag der Liste, der sich oeffnen laesst, oder Nothing: eine Datei, die der
        ''' Betrachter zeigt, oder ein Ordner, auch ein leerer. Fremde Dateien fallen heraus, mit festen
        ''' Fotoordnern auch alles ausserhalb davon.</summary>
        Public Shared Function FirstOpenablePath(paths As IEnumerable(Of String)) As String
            If paths Is Nothing Then Return Nothing
            Return paths.FirstOrDefault(Function(p) (Directory.Exists(p) OrElse (MediaFileTypes.IsDisplayable(p) AndAlso File.Exists(p))) AndAlso
                                                    FolderRoots.Allows(p))
        End Function

        ''' <summary>Nimmt die Anwendung jetzt etwas von aussen an? Nicht gesperrt, nicht ueber einem
        ''' Dialog, nicht waehrend eines laufenden Vorgangs, und im Betrachter nur, wenn er auch sonst
        ''' das Bild wechseln wuerde; sonst nennt er den Grund in seiner Fusszeile. Im Browser nie: dort
        ''' wird eine abgelegte Datei hochgeladen (MainWindowBrowserFiles).</summary>
        Public Function AcceptsPathFromOutside() As Boolean
            If BrowserBridge.IsActive OrElse IsAppLocked OrElse IsDialogOpen OrElse IsPrintDialogOpen OrElse IsSetupAssistantOpen OrElse
               _documentOpenInFlight Then Return False
            Return CurrentMode <> AppMode.Viewer OrElse Viewer Is Nothing OrElse Not Viewer.RefusesOtherImage()
        End Function

        ''' <summary>Oeffnet die Datei im Betrachter und stellt die Galerie auf ihren Ordner, oder oeffnet
        ''' den Ordner in der Galerie. Es fragt nach, was auch sonst nachfragt: eine nicht gespeicherte
        ''' Drehung, offene Aenderungen im Editor. False, wenn nichts geoeffnet wurde.</summary>
        Public Async Function OpenPathFromOutsideAsync(sourcePath As String) As Task(Of Boolean)
            Try
                If FirstOpenablePath({sourcePath}) Is Nothing OrElse Not AcceptsPathFromOutside() Then Return False
                Dim fullPath = Path.GetFullPath(sourcePath)
                If Directory.Exists(fullPath) Then Return Await OpenFolderFromOutsideAsync(Path.TrimEndingDirectorySeparator(fullPath))
                If Not Await OpenImageInViewerAsync(fullPath, deferFolderContext:=True) Then Return False
                ' Steht die Galerie schon in diesem Ordner, bleiben ihre Liste und ihre Filter, solange
                ' die Datei darin vorkommt (wie beim Rueckweg, BackToGallery).
                If Not Gallery.IsVirtualFolder AndAlso
                   PathIdentity.AreSame(Gallery.CurrentFolder, Path.GetDirectoryName(fullPath)) AndAlso
                   Gallery.SelectImageInCurrentView(fullPath) Then Return True
                Await Gallery.OpenFolderForImage(fullPath)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.OpenPathFromOutside", ex)
                Return False
            End Try
        End Function

        ''' <summary>Zur Galerie und dort in den Ordner, mit den Rueckfragen des Rueckwegs
        ''' (<see cref="BackToGallery"/>). Ein Vollbild samt Diashow endet dabei: es gehoert dem
        ''' Betrachter.</summary>
        Private Async Function OpenFolderFromOutsideAsync(folderPath As String) As Task(Of Boolean)
            If CurrentMode = AppMode.Editor Then
                If Not Await ConfirmEditorLeaveAsync("zur Galerie wechselst") Then Return False
            End If
            If Not Await ConfirmViewerLeaveAsync("zur Galerie wechselst") Then Return False
            If IsFullscreen Then
                IsFullscreen = False
                Viewer?.StopSlideshow()
            End If
            ShowFolderInGallery(folderPath)
            Return True
        End Function

    End Class

End Namespace
