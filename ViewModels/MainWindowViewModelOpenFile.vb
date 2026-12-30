Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Eine Datei von aussen in der laufenden Anwendung oeffnen: sie steht danach im
    ''' Betrachter, und die Galerie im Ordner der Datei. Der EINE Weg dafuer; heute ruft ihn das
    ''' Ablegen auf dem Betrachter (Views/ViewerViewFileDrop.vb). Gelesen wird die Datei an ihrem Ort,
    ''' kopiert, verschoben oder geschrieben wird nichts.</summary>
    Partial Public Class MainWindowViewModel

        ''' <summary>Die erste Datei der Liste, die der Betrachter zeigt, oder Nothing. Ordner und fremde
        ''' Dateien fallen heraus, mit festen Fotoordnern auch alles ausserhalb davon.</summary>
        Public Shared Function FirstOpenableFile(paths As IEnumerable(Of String)) As String
            If paths Is Nothing Then Return Nothing
            Return paths.FirstOrDefault(Function(p) MediaFileTypes.IsDisplayable(p) AndAlso File.Exists(p) AndAlso FolderRoots.Allows(p))
        End Function

        ''' <summary>Nimmt die Anwendung jetzt eine Datei von aussen an? Nicht gesperrt, nicht ueber einem
        ''' Dialog, nicht waehrend eines laufenden Vorgangs, und im Betrachter nur, wenn er auch sonst
        ''' das Bild wechseln wuerde; sonst nennt er den Grund in seiner Fusszeile. Im Browser nie: dort
        ''' wird eine abgelegte Datei hochgeladen (MainWindowBrowserFiles).</summary>
        Public Function AcceptsFileFromOutside() As Boolean
            If BrowserBridge.IsActive OrElse IsAppLocked OrElse IsDialogOpen OrElse IsPrintDialogOpen OrElse IsSetupAssistantOpen OrElse
               _documentOpenInFlight Then Return False
            Return CurrentMode <> AppMode.Viewer OrElse Viewer Is Nothing OrElse Not Viewer.RefusesOtherImage()
        End Function

        ''' <summary>Oeffnet die Datei im Betrachter und stellt die Galerie auf ihren Ordner. Es fragt
        ''' nach, was auch sonst nachfragt: eine nicht gespeicherte Drehung, offene Aenderungen im
        ''' Editor. False, wenn nichts geoeffnet wurde.</summary>
        Public Async Function OpenFileFromOutsideAsync(filePath As String) As Task(Of Boolean)
            Try
                If FirstOpenableFile({filePath}) Is Nothing OrElse Not AcceptsFileFromOutside() Then Return False
                Dim fullPath = Path.GetFullPath(filePath)
                If Not Await OpenImageInViewerAsync(fullPath, deferFolderContext:=True) Then Return False
                ' Steht die Galerie schon in diesem Ordner, bleiben ihre Liste und ihre Filter, solange
                ' die Datei darin vorkommt (wie beim Rueckweg, BackToGallery).
                If Not Gallery.IsVirtualFolder AndAlso
                   PathIdentity.AreSame(Gallery.CurrentFolder, Path.GetDirectoryName(fullPath)) AndAlso
                   Gallery.SelectImageInCurrentView(fullPath) Then Return True
                Await Gallery.OpenFolderForImage(fullPath)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindowViewModel.OpenFileFromOutside", ex)
                Return False
            End Try
        End Function

    End Class

End Namespace
