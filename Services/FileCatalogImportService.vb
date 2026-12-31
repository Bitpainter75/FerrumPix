Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>Bewertung, Etikett, Markierung und Stichwoerter einer Datei aus ihren Begleitdateien
    ''' und aus der Datei selbst in den Katalog. EIN Weg fuer den Katalogindex und fuer jeden, der den
    ''' Frische-Stempel einer Zeile schreibt (<see cref="LibraryService.SyncExifData"/>).
    '''
    ''' WARUM AM STEMPEL: Die Galerie liest eine Datei nur neu, wenn ihr Stempel veraltet ist, und nur
    ''' dabei uebernahm sie die Bewertung der Datei. Betrachter, Editor, Umbenennen, das Setzen der
    ''' Aufnahmezeit und andere Wege schrieben den Stempel aber selbst, ohne diese Uebernahme; die Datei
    ''' galt danach als frisch, und ihre Sterne kamen nie im Katalog an.
    '''
    ''' REGEL wie im Ordnerlauf der Galerie (GalleryViewModel.ImportSidecarCatalogData): gefuellt wird
    ''' nur, was im Katalog leer ist. Die .fpxmp geht allem vor und entscheidet bei der Bewertung auch
    ''' mit 0. Danach die erste Quelle MIT Bewertung: XMP-Beistelldatei, .pp3 (samt .arp, Katalog des
    ''' Referenzprogramms und .rrdata, nur mit eingeschalteter Einstellung), Bilddatei; eine 0 dort
    ''' heisst "keine" und verdeckt die Sterne der Datei nicht. Etikett und Markierung folgen derselben
    ''' Reihe, die Bilddatei zuletzt. Stichwoerter werden vereinigt (<see cref="KeywordImportService"/>).
    ''' AUSNAHME XMP-Beistelldatei: hat ein anderes Programm dort Bewertung, Etikett oder Markierung
    ''' seit dem letzten Abgleich geaendert, und ist das juenger als die eigene Aenderung, gilt sein
    ''' Wert auch ueber einem vorhandenen (<see cref="LibraryService.ReconcileXmpMarks"/>).
    '''
    ''' Legt NEBEN DEM FOTO NICHTS AN: alles geht nur in die Katalogspalten (catalogOnly), auch keine
    ''' .fpxmp bei RAW und PSD. Zwei Gruende: der Katalogindex darf nichts anlegen, und eine so
    ''' entstandene .fpxmp sperrte die einmalige Uebernahme eines Rezepts aus einer fremden
    ''' XMP-Beistelldatei aus (RawSidecarService.TryImportFromXmpSidecar legt nur an, wo keine ist).
    ''' Was der Ordnerlauf der Galerie und der Betrachter zusaetzlich tun (Rezept, Gesichtsregionen,
    ''' Angaben aus dem Katalog des Referenzprogramms), steht getrennt in
    ''' <see cref="ImportForeignSidecarData"/>: das legt eine .fpxmp an. Gemeldet wird jede Aenderung trotzdem
    ''' (LibraryService.AttributesChanged), damit Kacheln und Info-Leisten sie zeigen.</summary>
    Public NotInheritable Class FileCatalogImportService

        Private Sub New()
        End Sub

        ''' <summary>Uebernimmt die Angaben fuer <paramref name="filePath"/>. Wirft nie.</summary>
        ''' <param name="embeddedRating">Die Bewertung aus dem XMP der Datei (ExifData.XmpRating).</param>
        ''' <param name="embeddedColorLabel">Das Etikett aus dem XMP der Datei (ExifData.XmpColorLabel).</param>
        ''' <param name="embeddedPickState">Die Markierung aus dem XMP der Datei (ExifData.XmpPickState).</param>
        ''' <param name="embeddedKeywords">Die Stichwoerter aus der Datei (ExifData.EmbeddedKeywords).</param>
        ''' <param name="forCatalogIndex">Fuer den Katalogindex: keine Meldung uebernommener
        ''' Stichwoerter an die Ansichten, die bei einem Lauf ueber den ganzen Bestand je Bild eine
        ''' waere.</param>
        ''' <returns>False, wenn die Uebernahme abbrach: dann darf der Katalog die Datei nicht als gelesen
        ''' fuehren.</returns>
        Public Shared Function Import(filePath As String, embeddedRating As Integer?, embeddedColorLabel As String,
                                      embeddedPickState As Integer?, embeddedKeywords As IEnumerable(Of String),
                                      forCatalogIndex As Boolean) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return True
            ' Arbeitskopien eines Servers: ihre Angaben gehoeren dem Server, nicht dem Katalog unter
            ' einem Pfad im Temp-Ordner.
            If ImmichService.IsImmichPseudoPath(filePath) OrElse ImmichService.IsImmichTempPath(filePath) OrElse
               NextcloudService.IsNextcloudTempPath(filePath) Then Return True
            Dim library = LibraryService.Instance
            CatalogFileBatch.Settle(filePath)
            Try
                ' Was in einer .fpxmp neben dem Bild steht, gehoert in den Katalog - die portable
                ' Quelle fuer Bewertung, Etikett und Stichwoerter bei RAW und PSD. Nur lesen.
                Dim fpxmpCatalog = library.ImportFpxmpCatalogData(filePath)

                ' Die XMP-Beistelldatei EINMAL lesen; Markierung, Stichwoerter, Etikett und
                ' Bewertung fragen sie alle.
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                Dim sidecar = If(String.IsNullOrEmpty(sidecarPath), Nothing, XmpSidecarService.ReadSidecar(sidecarPath))
                ' Hat ein anderes Programm Bewertung, Etikett oder Markierung in der Beistelldatei
                ' geaendert, und ist das juenger als die eigene Aenderung, gilt sein Wert auch ueber
                ' einem vorhandenen (LibraryService.ReconcileXmpMarks). Nur in den Katalog; was
                ' uebernommen ist, fuellt unten keine andere Quelle mehr.
                Dim taken = If(String.IsNullOrEmpty(sidecarPath), New XmpMarksTaken(),
                               library.ReconcileXmpMarks(filePath, sidecarPath, sidecar, writeOwnSidecar:=False,
                                                         ownSidecarCatalog:=fpxmpCatalog))

                ' Die .pp3 eines fremden Entwicklers, nur mit eingeschalteter Einstellung (sonst
                ' Nothing). Ihre Stichwoerter gehen in denselben Import; darin steckt auch, was ein
                ' eingestellter Katalog des Referenzprogramms zum Foto sagt, samt Markierung.
                Dim pp3 = Pp3SidecarService.Read(filePath)

                ' Was der Anwender weggenommen hat und eine Quelle unveraendert noch traegt, fuellt den
                ' leeren Katalog nicht wieder (RemovedMarks).
                Dim offer = library.OfferFileMarks(filePath, New FileMarks(embeddedRating, embeddedColorLabel, embeddedPickState), sidecar, pp3)

                If offer.Sidecar.PickState <> 0 AndAlso Not taken.PickState.HasValue AndAlso
                   (fpxmpCatalog Is Nothing OrElse Not fpxmpCatalog.PickState.HasValue) AndAlso
                   library.GetPickState(filePath) = 0 Then
                    library.SetPickStateForMany({filePath}, offer.Sidecar.PickState, catalogOnly:=True, onlyIfEmpty:=True)
                End If
                Dim importedTags = KeywordImportService.Import(filePath, embeddedKeywords, sidecar?.Keywords, pp3)
                If importedTags IsNot Nothing AndAlso Not forCatalogIndex Then
                    library.NotifyTagsImported(filePath, importedTags)
                End If
                If offer.Foreign.PickState <> 0 AndAlso Not taken.PickState.HasValue AndAlso
                   (fpxmpCatalog Is Nothing OrElse Not fpxmpCatalog.PickState.HasValue) AndAlso
                   library.GetPickState(filePath) = 0 Then
                    library.SetPickStateForMany({filePath}, offer.Foreign.PickState, catalogOnly:=True, onlyIfEmpty:=True)
                End If
                ' Zuletzt die Markierung aus der Bilddatei; hat eine der Quellen oben gefuellt, ist der
                ' Katalog nicht mehr leer.
                If offer.Embedded.PickState <> 0 AndAlso Not taken.PickState.HasValue AndAlso
                   (fpxmpCatalog Is Nothing OrElse Not fpxmpCatalog.PickState.HasValue) AndAlso
                   library.GetPickState(filePath) = 0 Then
                    library.SetPickStateForMany({filePath}, offer.Embedded.PickState, catalogOnly:=True, onlyIfEmpty:=True)
                End If

                ' Das Etikett: XMP-Beistelldatei vor den fremden Quellen, die .fpxmp vor allem, die
                ' Bilddatei zuletzt.
                Dim label = {offer.Sidecar.ColorLabel, offer.Foreign.ColorLabel, offer.Embedded.ColorLabel}.FirstOrDefault(Function(l) Not String.IsNullOrEmpty(l))
                If Not String.IsNullOrEmpty(label) AndAlso taken.ColorLabel Is Nothing AndAlso
                   (fpxmpCatalog Is Nothing OrElse fpxmpCatalog.ColorLabel Is Nothing) AndAlso
                   String.IsNullOrEmpty(library.GetColorLabel(filePath)) Then
                    library.SetColorLabelForMany({filePath}, label, catalogOnly:=True, onlyIfEmpty:=True)
                End If

                ' Die erste Quelle MIT Bewertung. Nennt die .fpxmp eine Bewertung, auch 0, entscheidet sie.
                Dim rating = If(fpxmpCatalog?.Rating.HasValue, 0,
                                {offer.Sidecar.Rating, offer.Foreign.Rating, offer.Embedded.Rating}.FirstOrDefault(Function(r) r > 0))
                If rating > 0 AndAlso Not taken.Rating.HasValue AndAlso library.GetRating(filePath) = 0 Then
                    library.SetRating(filePath, rating, catalogOnly:=True, onlyIfUnrated:=True)
                End If
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("FileCatalogImport", ex)
                Return False
            End Try
        End Function

        ''' <summary>Uebernimmt die Entwicklung aus einer fremden XMP-Beistelldatei oder, wenn
        ''' eingestellt, aus dem Katalog des Referenzprogramms EINMALIG in eine neue .fpxmp. Nur RAW
        ''' und PSD ohne eigenes Rezept; ein vorhandenes wird nie ersetzt, deshalb darf das vor
        ''' jedem Anzeigen laufen. Der Betrachter ruft es vor dem Entwickeln, damit schon das erste
        ''' Oeffnen die fremde Entwicklung zeigt. Wirft nie.</summary>
        Public Shared Sub ImportForeignDevelopment(filePath As String)
            If IsServerCopy(filePath) Then Return
            Try
                ' Die Beistelldatei wird vorher gefragt: steht beides da, gewinnt sie.
                RawSidecarService.TryImportFromXmpSidecar(filePath)
                RawSidecarService.TryImportFromForeignCatalog(filePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("FileCatalogImport.Development", ex)
            End Try
        End Sub

        ''' <summary>Was neben Bewertung, Etikett, Markierung und Stichwoertern aus fremden Quellen
        ''' kommt und neben dem Foto etwas anlegen kann: die Entwicklung
        ''' (<see cref="ImportForeignDevelopment"/>), Titel und Co., Copyright, Ort und eine dort
        ''' geaenderte Aufnahmezeit aus dem Katalog des Referenzprogramms (nur RAW und PSD, nur in
        ''' leere Felder der .fpxmp), danach Titel und Co. aus einer .rrdata (dieselbe Regel) und die benannten Gesichtsregionen der XMP-Beistelldatei. EIN Weg
        ''' fuer den Ordnerlauf der Galerie und den Betrachter.
        '''
        ''' Die Entwicklung kommt ZUERST: Titel und Ort legen fuer RAW und PSD eine .fpxmp an, und
        ''' danach gaebe es keinen freien Platz mehr fuer das Rezept.
        '''
        ''' Gerufen wird es nur, wenn die Katalogzeile ohnehin neu geschrieben wird (veralteter oder
        ''' fehlender Frische-Stempel). Titel und Gesichter fuellen nur Leeres: bei jedem Oeffnen
        ''' kaeme ein selbst geleerter Titel oder ein selbst geloeschtes Gesicht sonst wieder.</summary>
        ''' <returns>True, wenn Titel und Co. dazukamen; der Aufrufer liest sie dann neu, bevor er
        ''' die Zeile schreibt.</returns>
        Public Shared Function ImportForeignSidecarData(filePath As String) As Boolean
            If IsServerCopy(filePath) Then Return False
            ImportForeignDevelopment(filePath)
            Dim descriptionChanged = False
            Try
                descriptionChanged = RawSidecarService.TryImportDescriptionFromForeignCatalog(filePath)
                ' Danach die .rrdata eines anderen Entwicklers, in das, was der Katalog leer liess.
                ' Ihr Copyright und ihr Ort brauchen keine Abschrift: die Datei wandert mit dem Foto
                ' (ExifService.ApplyImportedMetadata liest sie beim Lesen dazu).
                If RawSidecarService.TryImportDescriptionFromRrdata(filePath) Then descriptionChanged = True
                ' Copyright, Ort und Aufnahmezeit als Abschrift in die .fpxmp, damit sie auch ohne
                ' den Katalog erhalten bleiben. Nachzuziehen ist nichts: die Felder kamen schon mit
                ' denselben Werten, nur noch aus dem Katalog selbst.
                RawSidecarService.TryImportMetadataFromForeignCatalog(filePath)
                ' Die Gesichtsregionen tragen WER und WO. Ohne diesen Weg kaeme eine Zuordnung aus
                ' einem anderen Programm nie an, und wer FerrumPix neu aufsetzt, finge bei null an,
                ' obwohl die Namen neben den Fotos liegen.
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                If Not String.IsNullOrEmpty(sidecarPath) Then
                    LibraryService.Instance.ImportFaceRegionsFromXmp(filePath, sidecarPath)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("FileCatalogImport.Foreign", ex)
            End Try
            Return descriptionChanged
        End Function

        ''' <summary>Arbeitskopien eines Servers: ihre Angaben gehoeren dem Server.</summary>
        Private Shared Function IsServerCopy(filePath As String) As Boolean
            Return String.IsNullOrWhiteSpace(filePath) OrElse ImmichService.IsImmichPseudoPath(filePath) OrElse
                   ImmichService.IsImmichTempPath(filePath) OrElse NextcloudService.IsNextcloudTempPath(filePath)
        End Function

    End Class

End Namespace
