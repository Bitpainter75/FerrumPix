Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Xml.Linq

Namespace Services

    ''' <summary>
    ''' DIE EINE LISTE DER XMP-FELDER, IN DENEN STICHWOERTER STEHEN. FerrumPix selbst schreibt
    ''' dc:subject und mit <see cref="WritePaths"/> lr:hierarchicalSubject; andere Programme legen
    ''' dieselben Woerter daneben noch in weiteren Feldern ab, meist als Pfad ("Tiere/Hund"). Wer Stichwoerter entfernt, muss alle Felder kennen: sonst traegt eine Datei
    ''' "ohne Stichwoerter" sie weiter, und ein geloeschtes Wort kommt beim naechsten Einlesen aus
    ''' einem der anderen Felder zurueck.
    '''
    ''' Entfernen auf zwei Arten: <see cref="RemoveAll"/> raeumt die Felder ganz (Metadaten entfernen, Ausgabe
    ''' ohne Stichwoerter), <see cref="RemoveWords"/> nimmt einzelne Woerter heraus und laesst alles
    ''' andere stehen, auch fremde Pfade. Ein neues Feld gehoert nur hierher. Kein eigener Zustand.
    ''' </summary>
    Friend NotInheritable Class KeywordXmpFields

        Private Sub New()
        End Sub

        Private Shared ReadOnly RdfNs As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
        Private Shared ReadOnly DcNs As XNamespace = "http://purl.org/dc/elements/1.1/"
        Private Shared ReadOnly LrNs As XNamespace = "http://ns.adobe.com/lightroom/1.0/"
        Private Shared ReadOnly DigikamNs As XNamespace = "http://www.digikam.org/ns/1.0/"
        Private Shared ReadOnly MicrosoftPhotoNs As XNamespace = "http://ns.microsoft.com/photo/1.0/"
        Private Shared ReadOnly MediaProNs As XNamespace = "http://ns.iview-multimedia.com/mediapro/1.0/"
        Private Shared ReadOnly AcdseeNs As XNamespace = "http://ns.acdsee.com/iptc/1.0/"

        Private Shared ReadOnly PathField As XName = LrNs + "hierarchicalSubject"

        ''' <summary>Je Feld das Zeichen zwischen den Stufen eines Pfades; Nothing: flache Woerter.</summary>
        Private Shared ReadOnly WordFields As New Dictionary(Of XName, Char?) From {
            {DcNs + "subject", Nothing},
            {LrNs + "hierarchicalSubject", "|"c},
            {LrNs + "weightedFlatSubject", Nothing},
            {DigikamNs + "TagsList", "/"c},
            {MicrosoftPhotoNs + "LastKeywordXMP", "/"c},
            {MicrosoftPhotoNs + "LastKeywordIPTC", "/"c},
            {MediaProNs + "CatalogSets", "|"c},
            {AcdseeNs + "keywords", Nothing}}

        ''' <summary>Ein ganzes eigenes XML-Dokument als Text: laesst sich nur im Ganzen raeumen.</summary>
        Private Shared ReadOnly OpaqueFields As XName() = {AcdseeNs + "categories"}

        ''' <summary>Entfernt alle Stichwortfelder aus den Description-Knoten.</summary>
        Public Shared Function RemoveAll(descriptions As IEnumerable(Of XElement)) As Boolean
            Dim all = descriptions.ToList()
            Dim changed = False
            For Each name In WordFields.Keys.Concat(OpaqueFields)
                changed = CatalogMetadataService.RemoveEverywhere(all, name) Or changed
            Next
            Return changed
        End Function

        ''' <summary>Entfernt genau die genannten Woerter aus allen Feldern. Ein Pfad faellt nur, wenn
        ''' seine LETZTE Stufe das Wort ist: "Tiere/Hund/Dackel" bleibt, wenn "Hund" geht.</summary>
        Public Shared Function RemoveWords(descriptions As IEnumerable(Of XElement), words As IEnumerable(Of String)) As Boolean
            Dim unwanted = WordSet(words)
            If unwanted.Count = 0 Then Return False
            Dim changed = False
            For Each description In descriptions.ToList()
                For Each field In WordFields
                    Dim attribute = description.Attribute(field.Key)
                    If attribute IsNot Nothing AndAlso unwanted.Contains(Leaf(attribute.Value, field.Value)) Then
                        attribute.Remove()
                        changed = True
                    End If
                    For Each container In description.Elements(field.Key).ToList()
                        Dim items = container.Descendants(RdfNs + "li").ToList()
                        If items.Count = 0 Then items.Add(container)
                        Dim stale = items.Where(Function(i) unwanted.Contains(Leaf(i.Value, field.Value))).ToList()
                        If stale.Count = 0 Then Continue For
                        changed = True
                        If stale.Count = items.Count Then container.Remove() Else stale.ForEach(Sub(i) i.Remove())
                    Next
                Next
            Next
            Return changed
        End Function

        ''' <summary>Nach dem Ersetzen der Stichwortliste: nimmt aus allen Feldern die Woerter, die in
        ''' <paramref name="readFields"/> standen (also bekannt waren) und nicht mehr gewuenscht sind.
        ''' Ein Wort, das nur in einem ungelesenen Feld steht, hat niemand abgewaehlt; es bleibt.</summary>
        Public Shared Function RemoveDropped(descriptions As IEnumerable(Of XElement), wanted As IEnumerable(Of String),
                                             readFields As IEnumerable(Of XName)) As Boolean
            Dim all = descriptions.ToList()
            Dim dropped As New List(Of String)()
            For Each name In readFields
                Dim separator = WordFields(name)
                For Each description In all
                    Dim attribute = description.Attribute(name)
                    If attribute IsNot Nothing Then dropped.Add(Leaf(attribute.Value, separator))
                    For Each container In description.Elements(name)
                        Dim items = container.Descendants(RdfNs + "li").ToList()
                        If items.Count = 0 Then items.Add(container)
                        dropped.AddRange(items.Select(Function(i) Leaf(i.Value, separator)))
                    Next
                Next
            Next
            Dim keep = WordSet(wanted)
            Return RemoveWords(all, dropped.Where(Function(w) Not keep.Contains(w)))
        End Function

        ''' <summary>Fuehrt das Dokument lr:hierarchicalSubject, auch leer? Zu fragen, BEVOR Woerter
        ''' entfernt werden: mit dem letzten Eintrag faellt das Feld weg.</summary>
        Public Shared Function HasPathField(descriptions As IEnumerable(Of XElement)) As Boolean
            Return descriptions.Any(Function(d) d.Element(PathField) IsNot Nothing OrElse d.Attribute(PathField) IsNot Nothing)
        End Function

        ''' <summary>Schreibt die eigenen Stichwoerter mit ihrem Weg aus der Stichwortordnung nach
        ''' lr:hierarchicalSubject. Es gibt Programme, die dc:subject nur lesen, wenn dieses Feld fehlt;
        ''' ein Wort, das nur dort stuende, saehen sie nicht.
        '''
        ''' Geschrieben wird, wenn das Dokument das Feld schon fuehrte (<paramref name="hadField"/>) oder
        ''' eines der Woerter unter einem anderen haengt; sonst entsteht es nicht. Vorhandene Eintraege
        ''' bleiben, wie sie sind, und ein Wort, das schon letzte Stufe eines Pfads ist, bekommt keinen
        ''' zweiten, auch wenn die Ordnung es inzwischen anders einreiht.</summary>
        ''' <param name="ownKeywords">Ohne KI-Woerter: die stehen nur in dc:subject.</param>
        Public Shared Function WritePaths(descriptions As IEnumerable(Of XElement), target As XElement,
                                          ownKeywords As IEnumerable(Of String), hadField As Boolean) As Boolean
            Dim paths = PathsFor(ownKeywords)
            If Not hadField AndAlso Not paths.Any(Function(p) p.Count > 1) Then Return False
            Dim all = descriptions.ToList()
            Dim containers = all.Elements(PathField).ToList()
            Dim attributes = all.Attributes(PathField).ToList()
            Dim present As New HashSet(Of String)(containers.SelectMany(AddressOf ItemsOf).Select(Function(i) i.Value).
                                                  Concat(attributes.Select(Function(a) a.Value)).Select(Function(v) Leaf(v, "|"c)),
                                                  StringComparer.OrdinalIgnoreCase)
            Dim missing = paths.Where(Function(p) Not present.Contains(p.Last())).ToList()
            If missing.Count = 0 Then Return False

            Dim container = containers.FirstOrDefault()
            If container Is Nothing Then
                CatalogMetadataService.EnsurePrefix(target, "lr", LrNs)
                container = New XElement(PathField)
                target.Add(container)
            End If
            Dim list = container.Elements().FirstOrDefault()
            If list Is Nothing Then
                Dim text = container.Value.Trim()
                container.RemoveNodes()
                list = New XElement(RdfNs + "Bag")
                If text.Length > 0 Then list.Add(New XElement(RdfNs + "li", text))
                container.Add(list)
            End If
            ' Die Kurzform als Attribut zieht in die Liste um: beides nebeneinander waeren zwei Werte.
            For Each attribute In attributes
                list.Add(New XElement(RdfNs + "li", attribute.Value))
                attribute.Remove()
            Next
            For Each path In missing
                list.Add(New XElement(RdfNs + "li", String.Join("|", path)))
            Next
            Return True
        End Function

        ''' <summary>Dieselben Eintraege als Text fuer ein neues Paket; leer, wenn keines der Woerter unter
        ''' einem anderen haengt.</summary>
        Public Shared Function NewPathTexts(ownKeywords As IEnumerable(Of String)) As List(Of String)
            Dim paths = PathsFor(ownKeywords)
            If Not paths.Any(Function(p) p.Count > 1) Then Return New List(Of String)()
            Return paths.Select(Function(p) String.Join("|", p)).ToList()
        End Function

        ''' <summary>Nimmt die Eintraege zurueck, die <see cref="WritePaths"/> fuer diese Woerter schreibt:
        ''' nur der gleichlautende Weg faellt. Fuer Serverbilder, bei denen nur bekannt ist, was zuletzt
        ''' geschrieben wurde, nicht, was der Anwender entfernt hat; ein anderer Pfad mit demselben Wort
        ''' kann von einem anderen Programm stammen und bleibt.</summary>
        Public Shared Function RemoveWrittenPaths(descriptions As IEnumerable(Of XElement), words As IEnumerable(Of String)) As Boolean
            Dim written As New HashSet(Of String)(PathsFor(words).Select(Function(p) String.Join("|", p)), StringComparer.OrdinalIgnoreCase)
            If written.Count = 0 Then Return False
            Dim changed = False
            For Each container In descriptions.Elements(PathField).ToList()
                Dim items = ItemsOf(container)
                Dim stale = items.Where(Function(i) written.Contains(i.Value.Trim())).ToList()
                If stale.Count = 0 Then Continue For
                changed = True
                If stale.Count = items.Count Then container.Remove() Else stale.ForEach(Sub(i) i.Remove())
            Next
            Return changed
        End Function

        ''' <summary>Je Wort seine Stufen von oben nach unten, das Wort als letzte.</summary>
        Private Shared Function PathsFor(keywords As IEnumerable(Of String)) As List(Of List(Of String))
            Dim words = CatalogMetadataService.MergeKeywords(keywords)
            Dim result As New List(Of List(Of String))()
            If words.Count = 0 Then Return result
            Dim tree = LibraryService.Instance.GetKeywordTree()
            For Each word In words
                Dim path = tree.PathOf(word)
                ' Das Wort in der Schreibweise des Bildes, wie in dc:subject.
                path(path.Count - 1) = word
                result.Add(path)
            Next
            Return result
        End Function

        Private Shared Function ItemsOf(container As XElement) As List(Of XElement)
            Dim items = container.Descendants(RdfNs + "li").ToList()
            If items.Count = 0 AndAlso container.Value.Trim().Length > 0 Then items.Add(container)
            Return items
        End Function

        ''' <summary>Was der Leser der eingebetteten Metadaten als Stichwort nimmt.</summary>
        Public Shared ReadOnly EmbeddedReadFields As XName() = {DcNs + "subject", LrNs + "hierarchicalSubject"}
        ''' <summary>Was der Leser der Beistelldatei als Stichwort nimmt.</summary>
        Public Shared ReadOnly SidecarReadFields As XName() = {DcNs + "subject", LrNs + "hierarchicalSubject", DigikamNs + "TagsList"}

        Private Shared Function WordSet(words As IEnumerable(Of String)) As HashSet(Of String)
            Return New HashSet(Of String)(If(words, Enumerable.Empty(Of String)()).
                Select(AddressOf LibraryService.NormalizeKeyword).Where(Function(w) w.Length > 0), StringComparer.OrdinalIgnoreCase)
        End Function

        Private Shared Function Leaf(value As String, separator As Char?) As String
            Dim text = If(value, "")
            If separator.HasValue Then text = text.Split(separator.Value).Last()
            Return LibraryService.NormalizeKeyword(text)
        End Function

    End Class

End Namespace
