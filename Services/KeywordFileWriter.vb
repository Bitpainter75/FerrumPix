Imports System

Namespace Services

    ''' <summary>
    ''' Zieht die manuellen Stichwoerter eines Bildes in die Datei selbst nach, wenn die Einstellung
    ''' "Stichwoerter in die Bilddatei schreiben" (XMP, IPTC oder beides) an ist.
    '''
    ''' WANN: nur aus einer bewussten Aenderung (LibraryService.SetTags mit syncToXmp, also Galerie,
    ''' Betrachter und Editor), nie aus Kopier- oder Importwegen. Das ist dieselbe Grenze wie beim
    ''' XMP-Katalogabgleich: die Datei aendert sich, weil der Nutzer ein Stichwort vergeben hat, und
    ''' nur dann.
    '''
    ''' WIE: auf einem eigenen Faden und je Datei zusammengefasst. Ein JPEG wird dabei ganz neu
    ''' geschrieben; ein Stichwort auf fuenfhundert markierten Bildern haelt so die Oberflaeche nicht
    ''' an, und drei schnelle Aenderungen am selben Bild ergeben einen Schreibvorgang. Gelesen wird
    ''' der Stand des Katalogs erst beim Schreiben, nicht beim Einreihen.
    '''
    ''' WAS NIE: KI-Stichwoerter. Sie stehen in einer eigenen Tabelle, und kaemen sie in die Datei,
    ''' laese sie der naechste Import als manuelle zurueck (siehe KeywordImportService).
    ''' </summary>
    Public NotInheritable Class KeywordFileWriter

        Private Shared ReadOnly _queue As New PendingFileQueue("Keywords.FileWriter", AddressOf Write)

        Private Sub New()
        End Sub

        ''' <summary>Die Felder laut Einstellung. None, wenn beide Schalter aus sind.</summary>
        Public Shared Function ConfiguredFields() As KeywordFileFields
            Dim settings = AppSettingsService.Load()
            Dim fields = KeywordFileFields.None
            If settings.WriteKeywordsToFileXmp Then fields = fields Or KeywordFileFields.Xmp
            If settings.WriteKeywordsToFileIptc Then fields = fields Or KeywordFileFields.Iptc
            Return fields
        End Function

        ''' <summary>Reiht eine Datei ein, wenn die Einstellung an ist und das Format Stichwoerter
        ''' aufnehmen kann. Serverbilder und Dateien, die es nicht gibt, fallen weg.</summary>
        Public Shared Sub Queue(filePath As String)
            If String.IsNullOrWhiteSpace(filePath) Then Return
            If ConfiguredFields() = KeywordFileFields.None Then Return
            If LibraryService.IsServerPseudoPath(filePath) OrElse Not ImageProcessor.CanWriteKeywordsInto(filePath) Then Return
            _queue.Add(filePath)
        End Sub

        Private Shared Sub Write(path As String)
            Dim fields = ConfiguredFields()
            If fields = KeywordFileFields.None Then Return
            Dim modifiedBefore = IO.File.GetLastWriteTime(path)
            If ImageProcessor.WriteKeywordsIntoFile(path, LibraryService.Instance.GetTags(path), fields) Then
                LibraryService.Instance.CarryAiTagStamp(path, modifiedBefore)
            End If
        End Sub

        ''' <summary>Eine Datei oder ein Ordner ist umgezogen: wartende Eintraege ziehen mit. Gerufen
        ''' von LibraryService.MoveEverythingForPath, nachdem der Katalog am neuen Ort steht.</summary>
        Friend Shared Sub MovePath(oldPath As String, newPath As String)
            _queue.MovePath(oldPath, newPath)
        End Sub

        ''' <summary>Fuer das Beenden (<see cref="PendingFileWriters"/>) und die Pruefung: wartet, bis
        ''' die Schlange leer und die letzte Datei geschrieben ist (hoechstens
        ''' <paramref name="timeoutMs"/>).</summary>
        Friend Shared Function WaitIdle(timeoutMs As Integer) As Boolean
            Return _queue.WaitIdle(timeoutMs)
        End Function

    End Class

End Namespace
