Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Zieht die Stichwoerter eines Bildes in die Datei selbst nach: die eigenen, wenn "Stichwoerter
    ''' in die Bilddatei schreiben" (XMP, IPTC oder beides) an ist, und die KI-Stichwoerter nach
    ''' ihren beiden eigenen Schaltern.
    '''
    ''' WANN: die eigenen nur aus einer bewussten Aenderung (LibraryService.SetTags mit syncToXmp,
    ''' also Galerie, Betrachter und Editor), nie aus Kopier- oder Importwegen. Die KI-Stichwoerter
    ''' nach dem Erkennen und dem Entfernen; mit eingeschaltetem Schalter aendert also auch der
    ''' Kataloglauf die Dateien, das sagt der Text am Schalter. Dazu die beiden Menuebefehle, die
    ''' unabhaengig von den Schaltern schreiben, und das Speichern in eine neue Datei.
    '''
    ''' WIE: auf einem eigenen Faden und je Datei zusammengefasst. Ein JPEG wird dabei ganz neu
    ''' geschrieben; ein Stichwort auf fuenfhundert markierten Bildern haelt so die Oberflaeche nicht
    ''' an, und drei schnelle Aenderungen am selben Bild ergeben einen Schreibvorgang. Gelesen wird
    ''' der Stand des Katalogs erst beim Schreiben, nicht beim Einreihen.
    '''
    ''' DIE HERKUNFT BLEIBT GETRENNT. In der Datei steht nur EINE Liste. Welche Woerter darin von der
    ''' Bilderkennung stammen, haelt der Katalog fest (LibraryService.NoteAiFileWords); das Einlesen
    ''' zieht genau diese ab, sonst kaemen sie als eigene Stichwoerter zurueck.
    ''' </summary>
    Public NotInheritable Class KeywordFileWriter

        ''' <summary>Eigene Stichwoerter geaendert: sie ersetzen, was in den Feldern steht.</summary>
        Private Shared ReadOnly _queue As New PendingFileQueue("Keywords.FileWriter", AddressOf WriteConfiguredOwn) With {
            .IsKnown = Function(path) LibraryService.Instance.HasCatalogRow(path)}

        ''' <summary>KI-Stichwoerter geaendert: alles Uebrige in der Datei bleibt.</summary>
        Private Shared ReadOnly _aiQueue As New PendingFileQueue("Keywords.AiFileWriter", Sub(path) WriteConfiguredAi(path)) With {
            .IsKnown = Function(path) LibraryService.Instance.HasCatalogRow(path)}

        ''' <summary>Beide Schlangen und die Menuebefehle koennen dieselbe Datei meinen; Lesen,
        ''' Schreiben und Vermerken gehoeren zusammen.</summary>
        Private Shared ReadOnly _fileGate As New Object()

        ''' <summary>Ein Stichwort, Sterne, Etikett oder Markierung wurden weggenommen, ohne dass die Datei
        ''' geschrieben wird: nur nachsehen, wo sie noch stehen (<see cref="PruneRemovedWords"/>,
        ''' LibraryService.NoteRemovedMarks).</summary>
        Private Shared ReadOnly _removedCheckQueue As New PendingFileQueue("Keywords.RemovedCheck", AddressOf CheckRemoved)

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

        ''' <summary>Die Felder fuer KI-Stichwoerter laut Einstellung.</summary>
        Public Shared Function ConfiguredAiFields() As KeywordFileFields
            Dim settings = AppSettingsService.Load()
            Dim fields = KeywordFileFields.None
            If settings.WriteAiTagsToFileXmp Then fields = fields Or KeywordFileFields.Xmp
            If settings.WriteAiTagsToFileIptc Then fields = fields Or KeywordFileFields.Iptc
            Return fields
        End Function

        ''' <summary>Reiht eine Datei ein, wenn die Einstellung an ist und das Format Stichwoerter
        ''' aufnehmen kann. Serverbilder und Dateien, die es nicht gibt, fallen weg.</summary>
        Public Shared Sub Queue(filePath As String)
            If WritesOwnInto(filePath) Then _queue.Add(filePath)
        End Sub

        Private Shared Function WritesOwnInto(filePath As String) As Boolean
            Return Not String.IsNullOrWhiteSpace(filePath) AndAlso ConfiguredFields() <> KeywordFileFields.None AndAlso
                   Not LibraryService.IsServerPseudoPath(filePath) AndAlso ImageProcessor.CanWriteKeywordsInto(filePath)
        End Function

        ''' <summary>Nach dem Entfernen eines Stichworts: laesst den Vermerk auf das zusammenschrumpfen,
        ''' was in den Quellen noch steht. Wird die Datei ohnehin geschrieben, geschieht das danach.</summary>
        Friend Shared Sub QueueRemovedCheck(filePath As String)
            If LibraryService.IsServerPseudoPath(filePath) OrElse WritesOwnInto(filePath) Then Return
            _removedCheckQueue.Add(filePath)
        End Sub

        ''' <summary>Dasselbe nach dem Wegnehmen von Sternen, Etikett oder Markierung, gleich ob die Datei
        ''' danach geschrieben wird: das Schreiben raeumt den Vermerk wieder
        ''' (CatalogMetadataService.WriteToFile).</summary>
        Friend Shared Sub QueueRemovedMarksCheck(filePaths As IEnumerable(Of String))
            For Each filePath In filePaths
                If Not LibraryService.IsServerPseudoPath(filePath) AndAlso Not VariantKey.IsVariant(filePath) Then _removedCheckQueue.Add(filePath)
            Next
        End Sub

        Private Shared Sub CheckRemoved(filePath As String)
            PruneRemovedWords(filePath)
            LibraryService.Instance.NoteRemovedMarks(filePath)
        End Sub

        ''' <summary>Vermerkt als entfernt (<see cref="RemovedKeywords"/>) bleibt nur, was in der
        ''' jeweiligen Quelle noch steht. Vergibt ein anderes Programm ein entferntes Wort spaeter neu,
        ''' gilt es wieder. Eine Quelle, die sich gerade nicht lesen laesst, behaelt ihren Vermerk.</summary>
        Private Shared Sub PruneRemovedWords(filePath As String)
            Dim library = LibraryService.Instance
            If library.GetRemovedKeywords(filePath).IsEmpty OrElse Not IO.File.Exists(filePath) Then Return
            Dim embedded = ReadEmbedded(filePath)
            Dim sidecar = KeywordImportService.ReadSidecarKeywords(filePath)
            Dim foreign = Pp3SidecarService.Read(filePath)?.Keywords
            SyncLock library.KeywordGate
                Dim removed = library.GetRemovedKeywords(filePath)
                removed.Without(KeywordSource.ImageFile, embedded)
                KeywordImportService.WithoutRemoved(filePath, removed, KeywordSource.Sidecar, sidecar)
                KeywordImportService.WithoutRemoved(filePath, removed, KeywordSource.Foreign, foreign)
                library.SaveRemovedKeywords(filePath, removed)
            End SyncLock
        End Sub

        ''' <summary>Vor dem Ersetzen: Woerter, die in der Datei stehen und die der Katalog noch nicht
        ''' gelesen hat, kommen in den Katalog, sonst gingen sie ungesehen verloren.
        '''
        ''' Nur wenn der Katalog den heutigen Stand der Datei nicht kennt. Kennt er ihn, hat der Anwender
        ''' ein fehlendes Wort entfernt, und es bleibt weg. Uebernommen wird nach der Regel des Einlesens
        ''' (<see cref="KeywordImportService"/>): KI-Woerter von uns nicht.</summary>
        ''' <param name="fromSidecar">Auch die der XMP-Beistelldatei, wenn sie ebenfalls ersetzt wird.</param>
        Private Shared Sub AdoptUnreadWords(filePath As String, Optional fromSidecar As Boolean = False)
            Dim library = LibraryService.Instance
            Dim sidecarWords As New List(Of String)()
            Dim fileWords As New List(Of String)()
            If fromSidecar AndAlso Not library.HasReadCurrentXmpSidecar(filePath) Then
                sidecarWords = library.WithoutOwnAiTags(filePath, If(KeywordImportService.ReadSidecarKeywords(filePath), New List(Of String)()))
            End If
            ' Von einer Arbeitskopie vom Server uebernimmt das Einlesen keine Stichwoerter, auch wenn sie
            ' als gelesen gilt (FileCatalogImportService).
            If LibraryService.IsServerTempPath(filePath) OrElse Not library.HasReadCurrentFile(filePath) Then
                fileWords = library.WithoutOwnAiFileWords(filePath, ReadEmbedded(filePath))
            End If
            ImportWithoutRemoved(filePath, sidecarWords, fileWords)
        End Sub

        ''' <summary>Dasselbe fuer die Woerter einer eben gelesenen XMP-Beistelldatei allein, deren heutigen
        ''' Stand der Katalog nicht kennt.</summary>
        Friend Shared Sub AdoptUnreadSidecarWords(filePath As String, words As List(Of String))
            If words Is Nothing Then Return
            ImportWithoutRemoved(filePath, LibraryService.Instance.WithoutOwnAiTags(filePath, words), New List(Of String)())
        End Sub

        Private Shared Sub ImportWithoutRemoved(filePath As String, sidecarWords As List(Of String), fileWords As List(Of String))
            If sidecarWords.Count = 0 AndAlso fileWords.Count = 0 Then Return
            Dim library = LibraryService.Instance
            Dim merged As List(Of String)
            SyncLock library.KeywordGate
                ' Der Vermerk wird hier nur befragt; nach dem Schreiben raeumt PruneRemovedWords ihn auf.
                Dim removed = library.GetRemovedKeywords(filePath)
                merged = library.ImportFileKeywords(filePath, removed.Without(KeywordSource.Sidecar, sidecarWords).
                                                                      Concat(removed.Without(KeywordSource.ImageFile, fileWords)))
            End SyncLock
            ' Offene Info-Leisten und Kacheln zeigen sonst weiter die alte Liste.
            If merged IsNot Nothing Then library.NotifyTagsImported(filePath, merged)
        End Sub

        ''' <summary>Vor dem Speichern eines Bildes, solange die Quelle noch unveraendert ist: ihre
        ''' ungelesenen Stichwoerter in den Katalog, denn <see cref="ApplyOnSave"/> ersetzt mit dessen
        ''' Liste, was aus der Quelle mitkam. Wirft nie.</summary>
        Friend Shared Sub AdoptBeforeSave(sourcePath As String, targetPath As String)
            Try
                If String.IsNullOrWhiteSpace(sourcePath) OrElse ConfiguredFields() = KeywordFileFields.None OrElse
                   Not IO.File.Exists(sourcePath) OrElse LibraryService.IsServerPseudoPath(sourcePath) Then Return
                ' In eine neue Datei schreibt eine leere Liste nichts, dort geht also auch nichts verloren.
                ' Leer ist sie nur ohne KI-Woerter: die ersetzten die mitgekommenen sonst allein.
                If Not PathIdentity.AreSame(sourcePath, targetPath) AndAlso LibraryService.Instance.GetTags(sourcePath).Count = 0 AndAlso
                   LibraryService.Instance.GetAiTags(sourcePath).Count = 0 Then Return
                AdoptUnreadWords(sourcePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Keywords.AdoptBeforeSave", ex)
            End Try
        End Sub

        ''' <summary>Ein Bild wurde neu erkannt: eingereiht wird nur mit eingeschaltetem Schalter. Ohne
        ''' ihn aendert der Kataloglauf keine Bilddatei, auch keine, die schon KI-Woerter traegt.</summary>
        Friend Shared Sub QueueRecognized(filePath As String)
            If ConfiguredAiFields() <> KeywordFileFields.None Then QueueAi(filePath)
        End Sub

        ''' <summary>Die KI-Stichwoerter eines Bildes haben sich geaendert. Eingereiht wird, wenn ihr
        ''' Schalter an ist oder die Datei schon welche von uns traegt: ein entfernter Begriff faellt
        ''' dann auch dort weg.</summary>
        Friend Shared Sub QueueAi(filePath As String)
            If String.IsNullOrWhiteSpace(filePath) Then Return
            If LibraryService.IsServerPseudoPath(filePath) OrElse Not ImageProcessor.CanWriteKeywordsInto(filePath) Then Return
            If ConfiguredAiFields() = KeywordFileFields.None AndAlso
               LibraryService.Instance.GetAiFileRecord(filePath).Words.Count = 0 Then Return
            _aiQueue.Add(filePath)
        End Sub

        Private Shared Sub WriteConfiguredOwn(path As String)
            Dim fields = ConfiguredFields()
            If fields <> KeywordFileFields.None Then ReplaceOwn(path, fields)
        End Sub

        ''' <summary>Die eigenen Stichwoerter ersetzen, was in den Feldern der Datei steht; was der
        ''' Katalog davon noch nicht gelesen hat, uebernimmt er vorher.</summary>
        ''' <returns>True, wenn sie danach in der Datei stehen.</returns>
        Private Shared Function ReplaceOwn(path As String, fields As KeywordFileFields) As Boolean
            SyncLock _fileGate
                AdoptUnreadWords(path)
                Dim written = Apply(path, path, fields, KeywordFileFields.None)
                PruneRemovedWords(path)
                Return written
            End SyncLock
        End Function

        ''' <summary>Schreibt die KI-Stichwoerter nach den Schaltern und in die Felder, die schon
        ''' welche tragen. True, wenn sie danach in der Datei stehen.</summary>
        Friend Shared Function WriteConfiguredAi(path As String) As Boolean
            Dim fields = ConfiguredAiFields() Or LibraryService.Instance.GetAiFileRecord(path).Fields
            Return Apply(path, path, KeywordFileFields.None, fields)
        End Function

        ''' <summary>Der Menuebefehl "Stichwoerter in die Bilddatei schreiben": XMP und im JPEG auch
        ''' IPTC, unabhaengig von den Schaltern. True, wenn die Woerter danach in der Datei stehen.</summary>
        Public Shared Function WriteOwnNow(path As String) As Boolean
            Return ReplaceOwn(path, KeywordFileFields.Xmp Or KeywordFileFields.Iptc)
        End Function

        ''' <summary>Fuer "Katalogdaten in die Dateien schreiben": <paramref name="write"/> ersetzt die
        ''' Stichwoerter in Datei und Beistelldatei durch die des Katalogs. Was der davon noch nicht
        ''' gelesen hat, uebernimmt er vorher.</summary>
        Friend Shared Function ReplaceFromCatalog(path As String, write As Func(Of MetadataWriteResult)) As MetadataWriteResult
            SyncLock _fileGate
                AdoptUnreadWords(path, fromSidecar:=True)
                Dim result = write()
                PruneRemovedWords(path)
                Return result
            End SyncLock
        End Function

        ''' <summary>Der Menuebefehl "KI-Stichwoerter in die Bilddatei schreiben", sonst wie
        ''' <see cref="WriteOwnNow"/>.</summary>
        Public Shared Function WriteAiNow(path As String) As Boolean
            Return Apply(path, path, KeywordFileFields.None, KeywordFileFields.Xmp Or KeywordFileFields.Iptc, aiRequested:=True)
        End Function

        ''' <summary>Nach dem Speichern: die Stichwoerter der Quelle nach den Einstellungen in die
        ''' Zieldatei. KI-Woerter, die mit den Aufnahmedaten der Quelle hinuebergewandert sind,
        ''' bekommen dort denselben Vermerk, sonst laese der Katalog sie als eigene ein; das gilt auch
        ''' fuer Formate, in die hier nichts geschrieben wird (TIFF, JPEG XL).</summary>
        ''' <param name="noteTarget">False fuer eine Kopie im temporaeren Ordner.</param>
        Friend Shared Sub ApplyOnSave(sourcePath As String, targetPath As String, Optional noteTarget As Boolean = True)
            If LibraryService.IsServerPseudoPath(sourcePath) Then Return
            If IsTransient(targetPath) Then noteTarget = False
            If noteTarget AndAlso Not PathIdentity.AreSame(sourcePath, targetPath) Then
                LibraryService.Instance.ForgetRemovedKeywords(targetPath)
                LibraryService.Instance.ForgetRemovedMarks(targetPath, KeywordSource.ImageFile)
            End If
            If Not ImageProcessor.CanWriteKeywordsInto(targetPath) Then
                If noteTarget Then CarryRecord(sourcePath, targetPath)
                Return
            End If
            ' Eine ueberschriebene fremde Datei kann noch den Vermerk ihres alten Inhalts haben.
            If noteTarget AndAlso Not PathIdentity.AreSame(sourcePath, targetPath) Then
                LibraryService.Instance.NoteAiFileWords(targetPath, KeywordFileFields.None, Nothing)
            End If
            Dim own = ConfiguredFields()
            Dim ai = ConfiguredAiFields() Or LibraryService.Instance.GetAiFileRecord(sourcePath).Fields
            If own = KeywordFileFields.None AndAlso ai = KeywordFileFields.None Then Return
            Apply(sourcePath, targetPath, own, ai, noteTarget)
        End Sub

        ''' <summary>Uebertraegt den Vermerk der Quelle auf eine Datei, die ihre Stichwoerter geerbt
        ''' hat: nur Woerter, die wirklich darin stehen.</summary>
        ''' <param name="written">True, wenn die Datei aus einer Kopie entstand, in die die KI-Woerter
        ''' nach den Schaltern schon geschrieben sind (Umpacken nach JPEG XL): dann zaehlen auch sie,
        ''' ausser sie standen ohne uns in der Quelle oder sind eigene Stichwoerter.</param>
        Friend Shared Sub CarryRecord(sourcePath As String, targetPath As String, Optional written As Boolean = False)
            If PathIdentity.AreSame(sourcePath, targetPath) OrElse LibraryService.IsServerPseudoPath(sourcePath) Then Return
            If IsTransient(targetPath) Then Return
            Dim library = LibraryService.Instance
            Dim record = library.GetAiFileRecord(sourcePath)
            Dim words = record.Words
            Dim fields = record.Fields
            If written AndAlso ConfiguredAiFields() <> KeywordFileFields.None Then
                Dim foreign = LibraryService.WithoutWords(ReadPresent(sourcePath), record.Words)
                Dim added = LibraryService.WithoutWords(library.GetAiTagXmpWords(sourcePath), foreign)
                words = CatalogMetadataService.MergeKeywords(words, LibraryService.WithoutWords(added, library.GetTags(sourcePath)))
                fields = fields Or ConfiguredAiFields()
            End If
            If words.Count > 0 Then words = Common(words, ReadPresent(targetPath))
            library.NoteAiFileWords(targetPath, fields, words)
        End Sub

        ''' <summary>Setzt eine fertig geschriebene Zwischendatei an ihren Platz und zieht ihren
        ''' Vermerk mit. Geschrieben wurde unter einem versteckten Namen, also steht der Vermerk dort;
        ''' ohne den Umzug laese der Katalog die KI-Woerter am Zielort als eigene ein. Ohne Vermerk an
        ''' der Zwischendatei (etwa ohne Metadaten gespeichert) faellt auch der des Ziels weg.</summary>
        Friend Shared Sub MoveWithRecord(writtenPath As String, finalPath As String, move As Action)
            Dim library = LibraryService.Instance
            Dim record = library.GetAiFileRecord(writtenPath)
            Dim former = library.GetAiFileRecord(finalPath)
            If record.Words.Count = 0 AndAlso former.Words.Count = 0 Then
                move()
                Return
            End If
            ' Schon vorher: ein Indexlauf koennte die Datei unmittelbar danach lesen.
            library.NoteAiFileWords(finalPath, record.Fields Or former.Fields, CatalogMetadataService.MergeKeywords(record.Words, former.Words))
            Try
                move()
            Catch
                library.NoteAiFileWords(finalPath, former.Fields, former.Words)
                Throw
            End Try
            library.NoteAiFileWords(finalPath, record.Fields, record.Words)
            library.ForgetAiFileRecord(writtenPath)
        End Sub

        ''' <summary>Eine Datei in unserem Ordner fuer Zwischendateien (Hochladen, Drucken): sie ist
        ''' gleich wieder weg und bekommt keinen Vermerk.</summary>
        Private Shared Function IsTransient(path As String) As Boolean
            Dim root = IO.Path.Combine(IO.Path.GetTempPath(), "FerrumPix") & IO.Path.DirectorySeparatorChar
            Return IO.Path.GetFullPath(path).StartsWith(root, StringComparison.Ordinal)
        End Function

        ''' <summary>Stichwoerter wurden auf anderem Weg aus der Datei genommen (Metadaten entfernen):
        ''' der Vermerk behaelt nur, was noch darin steht.</summary>
        Friend Shared Sub RefreshRecord(path As String)
            Dim record = LibraryService.Instance.GetAiFileRecord(path)
            If record.Words.Count = 0 Then Return
            LibraryService.Instance.NoteAiFileWords(path, record.Fields, Common(record.Words, ReadPresent(path)))
        End Sub

        ''' <summary>Was in die Felder einer Datei gehoert, und was davon KI-Woerter sind.</summary>
        Friend NotInheritable Class Plan
            ''' <summary>Die ganze Liste fuer XMP, wenn dorthin die eigenen gehen; sonst Nothing.</summary>
            Public Property Xmp As List(Of String)
            ''' <summary>Die ganze Liste fuer IPTC, wenn dorthin die eigenen gehen; sonst Nothing.</summary>
            Public Property Iptc As List(Of String)
            ''' <summary>Felder, in denen nur die KI-Woerter wechseln und alles andere bleibt.</summary>
            Public Property MergeFields As KeywordFileFields
            ''' <summary>Vermerkte KI-Woerter, die noch in der Datei stehen.</summary>
            Public Property Recorded As New List(Of String)()
            Public Property AiWords As New List(Of String)()
            ''' <summary>Die eigenen Stichwoerter des Bildes, auch wenn nur KI-Woerter geschrieben werden:
            ''' ein gleichlautendes wird nie als KI-Wort vermerkt und nie mit einem solchen entfernt.</summary>
            Public Property Own As New List(Of String)()
            ''' <summary>Der vorlaeufige Vermerk: der alte und die neuen KI-Woerter.</summary>
            Public Property Noted As New List(Of String)()
            Public Property NotedFields As KeywordFileFields
        End Class

        ''' <summary>Stellt zusammen, was zu schreiben ist.
        '''
        ''' Felder in <paramref name="ownFields"/> bekommen die eigenen Stichwoerter
        ''' (<paramref name="own"/>) und ersetzen, was darin steht. In Feldern, die nur in
        ''' <paramref name="aiFields"/> stehen, wechseln allein unsere KI-Woerter. KI-Woerter gehen
        ''' ueberall mit, wo ihr Schalter an ist, der Aufrufer es verlangt oder die Datei schon welche
        ''' von uns traegt. NEUE KI-Woerter kommen nur mit Schalter oder auf Verlangen
        ''' (<paramref name="aiRequested"/>) hinein; sonst bleiben allein die vermerkten, deren Begriff
        ''' das Bild noch traegt.</summary>
        Friend Shared Function BuildPlan(catalogPath As String, filePath As String, own As List(Of String),
                                         ownFields As KeywordFileFields, aiFields As KeywordFileFields,
                                         Optional aiRequested As Boolean = False) As Plan
            Dim plan As New Plan()
            Dim possible = ImageProcessor.KeywordFieldsOf(filePath)
            ownFields = ownFields And possible
            aiFields = aiFields And possible
            Dim touched = ownFields Or aiFields
            Dim library = LibraryService.Instance
            plan.MergeFields = aiFields And Not ownFields

            ' Ein Vermerk zaehlt nur, solange die Woerter noch in der Datei stehen: wer die Metadaten
            ' entfernt hat, will sie nicht beim naechsten Schreiben wieder darin finden.
            Dim record = library.GetAiFileRecord(catalogPath)
            Dim embedded As New List(Of String)()
            If record.Words.Count > 0 OrElse plan.MergeFields <> KeywordFileFields.None Then embedded = ReadPresent(filePath)
            plan.Recorded = Common(record.Words, embedded)
            Dim recordFields = If(plan.Recorded.Count = 0, KeywordFileFields.None, record.Fields And possible)

            Dim carriesAi = (ConfiguredAiFields() And possible) Or aiFields Or recordFields
            If (carriesAi And touched) <> KeywordFileFields.None Then
                plan.AiWords = If(aiRequested OrElse ConfiguredAiFields() <> KeywordFileFields.None,
                                  CatalogMetadataService.MergeKeywords(library.GetAiTagXmpWords(catalogPath)),
                                  StillRecognized(catalogPath, plan.Recorded))
            End If
            ' Nichts erkannt und nichts von uns in der Datei: diese Felder gehen uns nichts an.
            If plan.AiWords.Count = 0 AndAlso plan.Recorded.Count = 0 Then plan.MergeFields = KeywordFileFields.None

            plan.Own = CatalogMetadataService.MergeKeywords(own)
            Dim none As New List(Of String)()
            If (ownFields And KeywordFileFields.Xmp) <> 0 Then
                plan.Xmp = CatalogMetadataService.MergeKeywords(plan.Own, If((carriesAi And KeywordFileFields.Xmp) <> 0, plan.AiWords, none))
            End If
            If (ownFields And KeywordFileFields.Iptc) <> 0 Then
                plan.Iptc = CatalogMetadataService.MergeKeywords(plan.Own, If((carriesAi And KeywordFileFields.Iptc) <> 0, plan.AiWords, none))
            End If

            ' Ein Wort, das ohne uns schon in der Datei steht oder zugleich eigenes ist, bleibt das.
            Dim aiOnly = LibraryService.WithoutWords(plan.AiWords, plan.Own)
            If plan.MergeFields <> KeywordFileFields.None Then
                aiOnly = LibraryService.WithoutWords(aiOnly, LibraryService.WithoutWords(embedded, plan.Recorded))
            End If
            plan.Noted = CatalogMetadataService.MergeKeywords(plan.Recorded, aiOnly)
            plan.NotedFields = recordFields Or (carriesAi And touched)
            ' Die Datei traegt genau das schon: nicht neu schreiben.
            If (plan.MergeFields And Not recordFields) = KeywordFileFields.None AndAlso SameWords(plan.Recorded, aiOnly) Then
                plan.MergeFields = KeywordFileFields.None
            End If
            Return plan
        End Function

        ''' <summary>Die vermerkten Woerter, deren Begriff das Bild noch traegt. Verglichen wird in allen
        ''' Sprachen: geschrieben wurden sie vielleicht vor einem Wechsel der Sprache.</summary>
        Private Shared Function StillRecognized(catalogPath As String, recorded As List(Of String)) As List(Of String)
            If recorded.Count = 0 Then Return New List(Of String)()
            Dim known As New List(Of String)()
            For Each tag In LibraryService.Instance.GetAiTags(catalogPath)
                known.Add(tag.Canonical)
                For Each code In AiTagLocalizationService.LanguageCodes
                    known.Add(AiTagLocalizationService.XmpWord(tag.Canonical, code))
                Next
            Next
            Return Common(recorded, known)
        End Function

        ''' <summary>Vor dem Schreiben: der vorlaeufige Vermerk. Ein Indexlauf, der die Datei
        ''' unmittelbar danach liest, faende die KI-Woerter sonst ohne ihn vor.</summary>
        Friend Shared Sub NoteBefore(filePath As String, plan As Plan)
            If plan.Noted.Count > 0 Then LibraryService.Instance.NoteAiFileWords(filePath, plan.NotedFields, plan.Noted)
        End Sub

        ''' <summary>Nach dem Schreiben: vermerkt bleibt, was wirklich in der Datei steht. Damit
        ''' stimmt der Vermerk auch, wenn das Schreiben scheiterte.</summary>
        Friend Shared Sub NoteAfter(filePath As String, plan As Plan)
            If plan.Noted.Count = 0 Then Return
            Dim present = LibraryService.WithoutWords(Common(plan.Noted, ReadPresent(filePath)), plan.Own)
            LibraryService.Instance.NoteAiFileWords(filePath, plan.NotedFields, present)
        End Sub

        ''' <returns>True, wenn die verlangten Woerter danach in der Datei stehen.</returns>
        Private Shared Function Apply(catalogPath As String, filePath As String, ownFields As KeywordFileFields,
                                      aiFields As KeywordFileFields, Optional note As Boolean = True,
                                      Optional aiRequested As Boolean = False) As Boolean
            If Not ImageProcessor.CanWriteKeywordsInto(filePath) OrElse Not IO.File.Exists(filePath) Then Return False
            SyncLock _fileGate
                Dim sameFile = PathIdentity.AreSame(catalogPath, filePath)
                Dim plan = BuildPlan(catalogPath, filePath, LibraryService.Instance.GetTags(catalogPath), ownFields, aiFields, aiRequested)
                ' Eine neue Datei: ohne Stichwoerter gibt es nichts zu tun. Ueber das Original
                ' gespeichert, kann eine leere Liste ein entferntes Stichwort meinen.
                If Not sameFile Then
                    If plan.Xmp IsNot Nothing AndAlso plan.Xmp.Count = 0 Then plan.Xmp = Nothing
                    If plan.Iptc IsNot Nothing AndAlso plan.Iptc.Count = 0 Then plan.Iptc = Nothing
                End If
                Dim writes = plan.Xmp IsNot Nothing OrElse plan.Iptc IsNot Nothing OrElse plan.MergeFields <> KeywordFileFields.None

                Dim modifiedBefore = IO.File.GetLastWriteTime(filePath)
                If note AndAlso (writes OrElse Not sameFile) Then NoteBefore(filePath, plan)
                If plan.Xmp IsNot Nothing AndAlso plan.Iptc IsNot Nothing AndAlso SameWords(plan.Xmp, plan.Iptc) Then
                    ImageProcessor.WriteKeywordsIntoFile(filePath, plan.Xmp, KeywordFileFields.Xmp Or KeywordFileFields.Iptc, plan.Own)
                Else
                    If plan.Xmp IsNot Nothing Then ImageProcessor.WriteKeywordsIntoFile(filePath, plan.Xmp, KeywordFileFields.Xmp, plan.Own)
                    If plan.Iptc IsNot Nothing Then ImageProcessor.WriteKeywordsIntoFile(filePath, plan.Iptc, KeywordFileFields.Iptc)
                End If
                If plan.MergeFields <> KeywordFileFields.None Then
                    ImageProcessor.MergeKeywordsIntoFile(filePath, LibraryService.WithoutWords(plan.Recorded, plan.Own), plan.AiWords, plan.MergeFields)
                End If
                If writes Then ExifService.Invalidate(filePath)
                If note AndAlso (writes OrElse Not sameFile) Then NoteAfter(filePath, plan)
                If writes AndAlso sameFile Then LibraryService.Instance.CarryScanStamps(filePath, modifiedBefore)
                Dim none As New List(Of String)()
                Dim wanted = CatalogMetadataService.MergeKeywords(If(ownFields = KeywordFileFields.None, none, plan.Own),
                                                                  If(aiFields = KeywordFileFields.None, none, plan.AiWords))
                Return wanted.Count > 0 AndAlso LibraryService.WithoutWords(wanted, ReadPresent(filePath)).Count = 0
            End SyncLock
        End Function

        ''' <summary>Die Stichwoerter der Bilddatei, wie das Einlesen sie nimmt.</summary>
        Private Shared Function ReadEmbedded(path As String) As List(Of String)
            Dim data = ExifService.ReadExif(path)
            Return If(data?.EmbeddedKeywords, New List(Of String)()).ToList()
        End Function

        ''' <summary>Alles, was darin steht, auch die internen Woerter, die das Einlesen uebergeht. Fuer die
        ''' Frage, ob ein geschriebenes Wort angekommen ist und welches schon ohne uns da war.</summary>
        Private Shared Function ReadPresent(path As String) As List(Of String)
            Dim data = ExifService.ReadExif(path)
            If data Is Nothing Then Return New List(Of String)()
            Return data.EmbeddedKeywords.Concat(data.InternalKeywords).ToList()
        End Function

        ''' <summary>Die Woerter aus <paramref name="words"/>, die auch in
        ''' <paramref name="others"/> stehen.</summary>
        Private Shared Function Common(words As List(Of String), others As List(Of String)) As List(Of String)
            Return LibraryService.WithoutWords(words, LibraryService.WithoutWords(words, others))
        End Function

        Private Shared Function SameWords(a As List(Of String), b As List(Of String)) As Boolean
            Return LibraryService.WithoutWords(a, b).Count = 0 AndAlso LibraryService.WithoutWords(b, a).Count = 0
        End Function

        ''' <summary>Eine Datei oder ein Ordner ist umgezogen: wartende Eintraege ziehen mit. Gerufen
        ''' von LibraryService.MoveEverythingForPath, nachdem der Katalog am neuen Ort steht.</summary>
        Friend Shared Sub MovePath(oldPath As String, newPath As String)
            _queue.MovePath(oldPath, newPath)
            _aiQueue.MovePath(oldPath, newPath)
            _removedCheckQueue.MovePath(oldPath, newPath)
        End Sub

        ''' <summary>Haelt alle drei Schlangen an (<see cref="PendingFileQueue.Hold"/>).</summary>
        Friend Shared Function Hold() As IDisposable()
            Return {_queue.Hold(), _aiQueue.Hold(), _removedCheckQueue.Hold()}
        End Function

        ''' <summary>Fuer das Beenden (<see cref="PendingFileWriters"/>) und die Pruefung: wartet, bis
        ''' alle drei Schlangen leer sind und die letzte Datei geschrieben ist (hoechstens
        ''' <paramref name="timeoutMs"/>).</summary>
        Friend Shared Function WaitIdle(timeoutMs As Integer) As Boolean
            Dim deadline = Environment.TickCount64 + timeoutMs
            Dim ownDone = _queue.WaitIdle(timeoutMs)
            Dim aiDone = _aiQueue.WaitIdle(CInt(Math.Max(0, deadline - Environment.TickCount64)))
            Return _removedCheckQueue.WaitIdle(CInt(Math.Max(0, deadline - Environment.TickCount64))) AndAlso ownDone AndAlso aiDone
        End Function

    End Class

End Namespace
