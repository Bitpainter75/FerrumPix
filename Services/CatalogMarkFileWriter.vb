Imports System

Namespace Services

    ''' <summary>
    ''' Zieht Bewertung, Farbetikett und Markierung (behalten oder verworfen) eines Bildes in die
    ''' Datei selbst nach, wenn die Einstellung "Bewertung, Etikett und Markierung in die
    ''' Bilddatei schreiben" an ist (AppSettings.WriteMarksToFile, ab Werk aus).
    '''
    ''' WOZU: ohne sie stehen diese Angaben nur im Katalog und in der .fpxmp, und ein anderes
    ''' Programm sieht den neuen Stern erst nach "Katalogdaten in die Dateien schreiben". Wer
    ''' FerrumPix neben einer anderen Bildverwaltung benutzt, will beides gleich haben.
    '''
    ''' WANN: nur aus einer bewussten Aenderung (LibraryService mit syncToXmp, also Galerie,
    ''' Betrachter und Editor), nie aus Kopier- oder Importwegen und nie aus dem Einlesen. Dieselbe
    ''' Grenze wie beim Schreiber der Stichwoerter (KeywordFileWriter).
    '''
    ''' WOHIN: nur in Formate, die XMP in der Datei tragen (JPEG, PNG, WebP), ueber denselben
    ''' Schreibweg wie "Katalogdaten in die Dateien schreiben" (CatalogMetadataService.WriteToFile):
    ''' eine vorhandene Beistelldatei zieht mit, und im JPEG auch die Felder, in denen Windows die
    ''' Bewertung fuehrt. An eine RAW geht nichts; fuer sie gibt es den Abgleich in die
    ''' XMP-Beistelldatei.
    '''
    ''' WIE: auf einem eigenen Faden und je Datei zusammengefasst, gelesen wird der Stand des
    ''' Katalogs erst beim Schreiben. Fuenf Sterne auf fuenfhundert markierten Bildern halten so
    ''' die Oberflaeche nicht an.
    ''' </summary>
    Public NotInheritable Class CatalogMarkFileWriter

        Private Const Fields As CatalogField = CatalogField.Rating Or CatalogField.ColorLabel Or CatalogField.PickState

        Private Shared ReadOnly _queue As New PendingFileQueue("Catalog.MarkFileWriter", AddressOf Write) With {
            .IsKnown = Function(path) LibraryService.Instance.HasCatalogRow(path)}

        Private Sub New()
        End Sub

        ''' <summary>Reiht eine Datei ein, wenn die Einstellung an ist und das Format die Angaben
        ''' aufnehmen kann. Serverbilder fallen weg.</summary>
        Public Shared Sub Queue(filePath As String)
            If String.IsNullOrWhiteSpace(filePath) Then Return
            If Not AppSettingsService.Load().WriteMarksToFile Then Return
            If LibraryService.IsServerPseudoPath(filePath) OrElse Not ImageProcessor.CanWriteKeywordsInto(filePath) Then Return
            _queue.Add(filePath)
        End Sub

        Private Shared Sub Write(path As String)
            If Not AppSettingsService.Load().WriteMarksToFile Then Return
            Dim result = CatalogMetadataService.WriteToFile(path, CatalogMetadataService.ReadCatalog(path), Fields)
            If Not result.Success Then
                DiagnosticLogService.LogAlways("Catalog.MarkFileWriter", "rating, label and pick not written into the file: " & path)
            End If
        End Sub

        ''' <summary>Eine Datei oder ein Ordner ist umgezogen: wartende Eintraege ziehen mit. Gerufen
        ''' von LibraryService.MoveEverythingForPath, nachdem der Katalog am neuen Ort steht.</summary>
        Friend Shared Sub MovePath(oldPath As String, newPath As String)
            _queue.MovePath(oldPath, newPath)
        End Sub

        ''' <summary>Haelt die Schlange an (<see cref="PendingFileQueue.Hold"/>).</summary>
        Friend Shared Function Hold() As IDisposable
            Return _queue.Hold()
        End Function

        ''' <summary>Fuer das Beenden (<see cref="PendingFileWriters"/>) und die Pruefung: wartet, bis
        ''' die Schlange leer und die letzte Datei geschrieben ist (hoechstens
        ''' <paramref name="timeoutMs"/>).</summary>
        Friend Shared Function WaitIdle(timeoutMs As Integer) As Boolean
            Return _queue.WaitIdle(timeoutMs)
        End Function

    End Class

End Namespace
