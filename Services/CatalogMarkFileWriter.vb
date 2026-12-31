Imports System
Imports System.Collections.Generic
Imports System.Linq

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

        ''' <summary>Was der Anwender an einer wartenden Datei selbst gesetzt oder entfernt hat. Je Aenderung ein eigenes Objekt.</summary>
        Private NotInheritable Class MarkChange
            Public ReadOnly Fields As CatalogField
            ''' <summary>Die unlesbare Beistelldatei ist gemeldet; weitere Versuche melden sie nicht noch einmal.</summary>
            Public Reported As Boolean
            Public Sub New(fields As CatalogField)
                Me.Fields = fields
            End Sub
        End Class

        ''' <summary>Die wartenden Dateien mit einer eigenen Aenderung. Nur dort ersetzt das Schreiben einen
        ''' ungelesenen Wert der Datei und einen Text ohne bekannte Farbe; am Katalog ist das nicht zu sehen,
        ''' wenn er schon vorher keine Angabe fuehrte.</summary>
        Private Shared ReadOnly _changed As New Dictionary(Of String, MarkChange)(StringComparer.Ordinal)

        Private Sub New()
        End Sub

        ''' <summary>Reiht eine Datei ein, wenn die Einstellung an ist und das Format die Angaben
        ''' aufnehmen kann. Serverbilder fallen weg.</summary>
        ''' <param name="changed">Was der Anwender eben gesetzt oder entfernt hat.</param>
        Public Shared Sub Queue(filePath As String, Optional changed As CatalogField = CatalogField.None)
            If String.IsNullOrWhiteSpace(filePath) Then Return
            If Not AppSettingsService.Load().WriteMarksToFile Then Return
            If LibraryService.IsServerPseudoPath(filePath) OrElse Not ImageProcessor.CanWriteKeywordsInto(filePath) Then Return
            If changed <> CatalogField.None Then
                SyncLock _changed
                    Dim waiting As MarkChange = Nothing
                    _changed.TryGetValue(filePath, waiting)
                    _changed(filePath) = New MarkChange(changed Or If(waiting Is Nothing, CatalogField.None, waiting.Fields))
                End SyncLock
            End If
            _queue.Add(filePath)
        End Sub

        Private Shared Sub Write(path As String)
            If Not AppSettingsService.Load().WriteMarksToFile Then Return
            Dim change As MarkChange = Nothing
            SyncLock _changed
                _changed.TryGetValue(path, change)
            End SyncLock
            Dim changed = If(change Is Nothing, CatalogField.None, change.Fields)
            Dim left = LibraryService.Instance.AdoptBeforeOwnFileWrite(path, changed)
            Dim result = CatalogMetadataService.WriteToFile(path, CatalogMetadataService.ReadCatalog(path), Fields And Not left,
                Function(target) LibraryService.Instance.XmpLabelScopeOf(path, target, labelChanged:=(changed And CatalogField.ColorLabel) <> 0), changed)
            If Not result.Success Then
                DiagnosticLogService.LogAlways("Catalog.MarkFileWriter", "rating, label and pick not written into the file: " & path)
                If change IsNot Nothing AndAlso Not change.Reported AndAlso Not KeywordImportService.SidecarNamesNothing(path) Then
                    change.Reported = True
                    LibraryService.Instance.ReportXmpSidecarNotWritten(path)
                End If
                Return
            End If
            ' Eine Aenderung, die waehrend des Schreibens dazukam, wartet auf das naechste.
            SyncLock _changed
                Dim current As MarkChange = Nothing
                If change IsNot Nothing AndAlso _changed.TryGetValue(path, current) AndAlso current Is change Then _changed.Remove(path)
            End SyncLock
        End Sub

        ''' <summary>Eine Datei oder ein Ordner ist umgezogen: wartende Eintraege ziehen mit. Gerufen
        ''' von LibraryService.MoveEverythingForPath, nachdem der Katalog am neuen Ort steht.</summary>
        Friend Shared Sub MovePath(oldPath As String, newPath As String)
            SyncLock _changed
                For Each waiting In _changed.ToList()
                    Dim moved = ShareStore.MovedPath(waiting.Key, oldPath, newPath)
                    If moved Is Nothing Then Continue For
                    _changed.Remove(waiting.Key)
                    _changed(moved) = waiting.Value
                Next
            End SyncLock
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
