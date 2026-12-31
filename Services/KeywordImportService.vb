Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>Die Stichwoerter einer Datei aus ALLEN Quellen in den Katalog - EIN Weg fuer den
    ''' Ordnerlauf der Galerie und den Katalogindex.
    '''
    ''' Vorher hatte jeder der beiden seine eigene Auswahl: die Galerie las die XMP-Beistelldatei, der
    ''' Index nur die .fpxmp. Ein Archiv mit Beistelldateien war deshalb nach einem vollstaendigen
    ''' Indexlauf trotzdem nicht durchsuchbar, bis jemand den Ordner einmal geoeffnet hatte - bei
    ''' einem Netzarchiv also nie. Dass die Beistelldatei im Frische-Stempel steht
    ''' (<see cref="LibraryService.SidecarStamp"/>), machte es nur schlimmer: eine geaenderte .xmp
    ''' loeste einen neuen Durchlauf aus, und der sah ihre Stichwoerter dann nicht an.
    '''
    ''' DREI QUELLEN, EINE MENGE. Vereinigt wird ueber alle: die Beistelldatei (dc:subject,
    ''' lr:hierarchicalSubject) und die Bilddatei selbst (IPTC 2:25 sowie dasselbe XMP-Paar
    ''' eingebettet). Die .fpxmp bleibt aussen vor, weil sie ihren eigenen Weg hat
    ''' (<see cref="LibraryService.ImportFpxmpCatalogData"/>) und dort ERSETZT statt vereinigt.
    '''
    ''' Ihr Stichwortblock sperrt die anderen beiden aber NICHT mehr aus. Er galt einmal als bewusste
    ''' Liste und schlug alles andere; da jede lokale Aenderung ohnehin in die .fpxmp gespiegelt wird,
    ''' entstand daraus eine Falle: der erste Import schrieb die Stichwoerter hinein, und von da an
    ''' kam aus der Beistelldatei nichts Neues mehr durch. Wer in Lightroom oder Bridge nachtraeglich
    ''' ein Stichwort ergaenzte, sah es in FerrumPix nie wieder.</summary>
    Public NotInheritable Class KeywordImportService

        Private Sub New()
        End Sub

        ''' <summary>Beistelldatei selbst lesen und zusammen mit den eingebetteten Stichwoertern
        ''' uebernehmen. Der Einstieg fuer den Katalogindex, der die Datei sonst nicht anfasst.</summary>
        Public Shared Function Import(filePath As String, embeddedKeywords As IEnumerable(Of String)) As List(Of String)
            Return Import(filePath, embeddedKeywords, ReadSidecarKeywords(filePath))
        End Function

        ''' <summary>Dieselbe Uebernahme fuer einen Aufrufer, der die Beistelldatei SCHON gelesen hat.
        ''' Ein zweites Lesen je Bild waere ein zweiter Plattenzugriff fuer nichts.</summary>
        Public Shared Function Import(filePath As String,
                                      embeddedKeywords As IEnumerable(Of String),
                                      sidecarKeywords As IEnumerable(Of String),
                                      Optional pp3 As Pp3SidecarService.Pp3Data = Nothing) As List(Of String)
            Dim library = LibraryService.Instance
            CatalogFileBatch.Settle(filePath)
            Dim all As New List(Of String)()
            ' Die .pp3 des fremden Entwicklers und die .rrdata eines anderen, beide nur mit
            ' eingeschalteter Einstellung (Pp3SidecarService.Read). Wer sie schon gelesen hat,
            ' reicht sie herein.
            If pp3 Is Nothing Then pp3 = Pp3SidecarService.Read(filePath)
            ' Ein entferntes Wort steht in seiner Quelle, bis jemand sie schreibt: es zaehlt nicht
            ' (RemovedKeywords). Gemerkt bleibt danach nur, was noch darin steht.
            SyncLock library.KeywordGate
                Dim removed = library.GetRemovedKeywords(filePath)
                ' Die Beistelldatei zuerst: sie ist die speziellere Angabe, und bei gleicher Schreibweise
                ' behaelt die Vereinigung den ERSTEN Eintrag. Eigene, optional nach XMP geschriebene
                ' KI-Woerter bleiben getrennt von Handarbeit (siehe LibraryService.WithoutOwnAiTags).
                ' Die Bilddatei hat ihre eigene Merkliste (WithoutOwnAiFileWords). In die .pp3 schreibt
                ' FerrumPix nie KI-Woerter, ein gleichlautendes Wort dort ist ein Stichwort der Datei.
                all.AddRange(library.WithoutOwnAiTags(filePath, WithoutRemoved(filePath, removed, KeywordSource.Sidecar, sidecarKeywords)))
                all.AddRange(WithoutRemoved(filePath, removed, KeywordSource.Foreign, pp3?.Keywords))
                If embeddedKeywords IsNot Nothing Then
                    all.AddRange(library.WithoutOwnAiFileWords(filePath, removed.Without(KeywordSource.ImageFile, embeddedKeywords.ToList())))
                End If
                library.SaveRemovedKeywords(filePath, removed)
                If all.Count = 0 Then Return Nothing
                Return library.ImportFileKeywords(filePath, all)
            End SyncLock
        End Function

        ''' <summary>Die Woerter einer Beistelldatei (<paramref name="words"/>, Nothing ohne) ohne die
        ''' entfernten. Nothing kann auch heissen, dass sie sich gerade nicht lesen liess: der Vermerk
        ''' faellt nur weg, wenn sie wirklich keine Stichwoerter fuehrt.</summary>
        Friend Shared Function WithoutRemoved(filePath As String, removed As RemovedKeywords, source As KeywordSource,
                                              words As IEnumerable(Of String)) As List(Of String)
            If words IsNot Nothing Then Return removed.Without(source, words.ToList())
            If removed.Has(source) AndAlso
               If(source = KeywordSource.Sidecar, SidecarNamesNothing(filePath), Pp3SidecarService.IsEnabled) Then removed.Clear(source)
            Return New List(Of String)()
        End Function

        ''' <summary>Fehlt die XMP-Beistelldatei oder ist sie lesbar? Gefragt nur, wenn
        ''' <see cref="ReadSidecarKeywords"/> oder der Leser der drei Marken nichts lieferte.</summary>
        Friend Shared Function SidecarNamesNothing(filePath As String) As Boolean
            Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
            If String.IsNullOrEmpty(sidecarPath) Then Return True
            Try
                Using stream = IO.File.OpenRead(sidecarPath)
                    Return Xml.Linq.XDocument.Load(stream).Root IsNot Nothing
                End Using
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Die Stichwoerter der XMP-Beistelldatei, falls eine danebenliegt.</summary>
        Public Shared Function ReadSidecarKeywords(filePath As String) As List(Of String)
            Try
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                If String.IsNullOrEmpty(sidecarPath) Then Return Nothing
                Return XmpSidecarService.ReadSidecar(sidecarPath)?.Keywords
            Catch ex As Exception
                DiagnosticLogService.LogException("Stichworte.Beistelldatei", ex)
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
