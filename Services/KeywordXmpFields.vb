Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Xml.Linq

Namespace Services

    ''' <summary>
    ''' DIE EINE LISTE DER XMP-FELDER, IN DENEN STICHWOERTER STEHEN. FerrumPix selbst schreibt nur
    ''' dc:subject, andere Programme legen dieselben Woerter daneben noch einmal ab, meist als Pfad
    ''' ("Tiere/Hund"). Wer Stichwoerter entfernt, muss alle Felder kennen: sonst traegt eine Datei
    ''' "ohne Stichwoerter" sie weiter, und ein geloeschtes Wort kommt beim naechsten Einlesen aus
    ''' einem der anderen Felder zurueck.
    '''
    ''' Zwei Auftraege: <see cref="RemoveAll"/> raeumt die Felder ganz (Metadaten entfernen, Ausgabe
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
