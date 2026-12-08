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
    ''' heisst "keine" und verdeckt die Sterne der Datei nicht. Das Etikett folgt derselben Reihe ohne
    ''' die Bilddatei, die Markierung kommt aus Beistelldatei oder .pp3. Stichwoerter werden vereinigt
    ''' (<see cref="KeywordImportService"/>).
    '''
    ''' Legt NEBEN DEM FOTO NICHTS AN: alles geht nur in die Katalogspalten (catalogOnly), auch keine
    ''' .fpxmp bei RAW und PSD. Zwei Gruende: der Katalogindex darf nichts anlegen, und eine so
    ''' entstandene .fpxmp sperrte die einmalige Uebernahme eines Rezepts aus einer fremden
    ''' XMP-Beistelldatei aus (RawSidecarService.TryImportFromXmpSidecar legt nur an, wo keine ist).
    ''' Was der Ordnerlauf der Galerie zusaetzlich tut (Rezept, Gesichtsregionen, Angaben aus dem
    ''' Katalog des Referenzprogramms), bleibt dort. Gemeldet wird jede Aenderung trotzdem
    ''' (LibraryService.AttributesChanged), damit Kacheln und Info-Leisten sie zeigen.</summary>
    Public NotInheritable Class FileCatalogImportService

        Private Sub New()
        End Sub

        ''' <summary>Uebernimmt die Angaben fuer <paramref name="filePath"/>. Wirft nie.</summary>
        ''' <param name="embeddedRating">Die Bewertung aus dem XMP der Datei (ExifData.XmpRating).</param>
        ''' <param name="embeddedKeywords">Die Stichwoerter aus der Datei (ExifData.EmbeddedKeywords).</param>
        ''' <param name="forCatalogIndex">Fuer den Katalogindex: keine Meldung uebernommener
        ''' Stichwoerter an die Ansichten, die bei einem Lauf ueber den ganzen Bestand je Bild eine
        ''' waere.</param>
        Public Shared Sub Import(filePath As String, embeddedRating As Integer?, embeddedKeywords As IEnumerable(Of String),
                                 forCatalogIndex As Boolean)
            If String.IsNullOrWhiteSpace(filePath) Then Return
            ' Arbeitskopien eines Servers: ihre Angaben gehoeren dem Server, nicht dem Katalog unter
            ' einem Pfad im Temp-Ordner.
            If ImmichService.IsImmichPseudoPath(filePath) OrElse ImmichService.IsImmichTempPath(filePath) OrElse
               NextcloudService.IsNextcloudTempPath(filePath) Then Return
            Dim library = LibraryService.Instance
            Try
                ' Was in einer .fpxmp neben dem Bild steht, gehoert in den Katalog - die portable
                ' Quelle fuer Bewertung, Etikett und Stichwoerter bei RAW und PSD. Nur lesen.
                Dim fpxmpCatalog = library.ImportFpxmpCatalogData(filePath)

                ' Die XMP-Beistelldatei EINMAL lesen; Markierung, Stichwoerter, Etikett und
                ' Bewertung fragen sie alle.
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                Dim sidecar = If(String.IsNullOrEmpty(sidecarPath), Nothing, XmpSidecarService.ReadSidecar(sidecarPath))
                If sidecar IsNot Nothing AndAlso sidecar.PickState.HasValue AndAlso
                   (fpxmpCatalog Is Nothing OrElse Not fpxmpCatalog.PickState.HasValue) AndAlso
                   library.GetPickState(filePath) = 0 Then
                    library.SetPickStateForMany({filePath}, sidecar.PickState.Value, catalogOnly:=True)
                End If

                ' Die .pp3 eines fremden Entwicklers, nur mit eingeschalteter Einstellung (sonst
                ' Nothing). Ihre Stichwoerter gehen in denselben Import; darin steckt auch, was ein
                ' eingestellter Katalog des Referenzprogramms zum Foto sagt, samt Markierung.
                Dim pp3 = Pp3SidecarService.Read(filePath)
                Dim importedTags = KeywordImportService.Import(filePath, embeddedKeywords, sidecar?.Keywords, pp3)
                If importedTags IsNot Nothing AndAlso Not forCatalogIndex Then
                    library.NotifyTagsImported(filePath, importedTags)
                End If
                If pp3 IsNot Nothing AndAlso pp3.PickState.HasValue AndAlso
                   (fpxmpCatalog Is Nothing OrElse Not fpxmpCatalog.PickState.HasValue) AndAlso
                   library.GetPickState(filePath) = 0 Then
                    library.SetPickStateForMany({filePath}, pp3.PickState.Value, catalogOnly:=True)
                End If

                ' Das Etikett: XMP-Beistelldatei vor den fremden Quellen, die .fpxmp vor allem.
                Dim label = {sidecar?.ColorLabel, pp3?.ColorLabel}.FirstOrDefault(Function(l) Not String.IsNullOrEmpty(l))
                If Not String.IsNullOrEmpty(label) AndAlso
                   (fpxmpCatalog Is Nothing OrElse fpxmpCatalog.ColorLabel Is Nothing) AndAlso
                   String.IsNullOrEmpty(library.GetColorLabel(filePath)) Then
                    library.SetColorLabelForMany({filePath}, label, catalogOnly:=True)
                End If

                ' Die erste Quelle MIT Bewertung. Nennt die .fpxmp eine Bewertung, auch 0, entscheidet sie.
                Dim rating = If(fpxmpCatalog?.Rating.HasValue, CType(Nothing, Integer?),
                                {sidecar?.Rating, pp3?.Rating, embeddedRating}.FirstOrDefault(Function(r) r.HasValue AndAlso r.Value > 0))
                If rating.HasValue AndAlso rating.Value > 0 AndAlso library.GetRating(filePath) = 0 Then
                    library.SetRating(filePath, Math.Min(5, rating.Value), catalogOnly:=True)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("FileCatalogImport", ex)
            End Try
        End Sub

    End Class

End Namespace
