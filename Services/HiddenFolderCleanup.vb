Imports System
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Raeumt beim Start weg, was FerrumPix ueber versteckte Ordner weiss, solange
    ''' "Versteckte Ordner anzeigen" aus ist.
    '''
    ''' <para>WOHER ES KOMMT: frueher erkannte FerrumPix einen versteckten Ordner nur am Punkt im
    ''' Namen. Unter Windows standen AppData und die alten Verknuepfungen im Benutzerordner deshalb
    ''' im Ordnerbaum, und "Bilder aus Unterordnern zeigen" auf dem persoenlichen Ordner lief durch
    ''' sie hindurch. Jeder Ordner mit einem Bild darin (Programmsymbole, der Bildspeicher anderer
    ''' Programme) bekam Vorschaubilder und Katalogzeilen und stand danach unter "Weitere Ordner".</para>
    '''
    ''' <para>WAS WEG KOMMT: die Vorschaubilder versteckter Ordner und ihre Katalogzeilen ohne eigene
    ''' Angaben (LibraryService.RemoveHiddenFolderRecords). Bewertung, Stichwoerter, Farbetikett,
    ''' Favorit, Markierung und benannte Gesichter bleiben. Die Dateien selbst bleiben immer.</para>
    '''
    ''' <para>Ohne Ansage, wie bei den Systemordnern im Katalogindex: niemand hat diese Daten
    ''' angelegt, um sie zu behalten. Laeuft gerade ein Hintergrundlauf (auch in einem anderen
    ''' Fenster), wartet das Aufraeumen auf den naechsten Start.</para></summary>
    Public NotInheritable Class HiddenFolderCleanup

        Private Sub New()
        End Sub

        ''' <summary>Startet das Aufraeumen im Hintergrund, wenn der Schalter aus ist. Wartet nicht:
        ''' der Start soll weiterlaufen, Fehler stehen im Protokoll.</summary>
        Public Shared Sub StartAfterStartupIfNeeded()
            If AppSettingsService.Load().ShowHiddenFolders Then Return
            Dim ignored = Task.Run(Sub()
                                       Try
                                           Run()
                                       Catch ex As Exception
                                           DiagnosticLogService.LogException("HiddenFolderCleanup", ex)
                                       End Try
                                   End Sub)
        End Sub

        ''' <summary>Das Aufraeumen selbst, synchron. Oeffentlich fuer den Pruefstand.</summary>
        ''' <returns>Entfernte Katalogpfade und Vorschaubilder; beide null, wenn die Sperre belegt
        ''' war.</returns>
        Public Shared Function Run() As (CatalogRemoved As Integer, ThumbnailsRemoved As Integer)
            Dim klammer = BackgroundRunLock.TryEnterCleanup()
            If klammer Is Nothing Then
                DiagnosticLogService.LogAlways("HiddenFolderCleanup", "Uebersprungen: ein Hintergrundlauf haelt die Sperre")
                Return (0, 0)
            End If
            Using klammer
                FileOperationPolicy.ClearHiddenFolderCache()
                Dim catalogRemoved = LibraryService.Instance.RemoveHiddenFolderRecords(AddressOf FileOperationPolicy.IsInHiddenFolderOnDisk)
                Dim thumbnailsRemoved = ThumbnailCacheService.DeleteFolderCachesWhere(AddressOf FileOperationPolicy.IsHiddenFolderChain)
                If catalogRemoved > 0 OrElse thumbnailsRemoved > 0 Then
                    DiagnosticLogService.LogAlways("HiddenFolderCleanup",
                                                   $"{catalogRemoved} catalogue paths and {thumbnailsRemoved} thumbnails from hidden folders removed")
                End If
                Return (catalogRemoved, thumbnailsRemoved)
            End Using
        End Function

    End Class

End Namespace
