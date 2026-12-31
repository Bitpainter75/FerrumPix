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
    '''
    ''' INTERNE STICHWOERTER VON DARKTABLE ("darktable|format|cr2") sind keine des Anwenders: der Leser
    ''' uebergeht sie samt ihren Stufen in dc:subject (<see cref="KeywordReading"/>), und kein Schreiber
    ''' nimmt sie aus der Datei. Nur RemoveAll raeumt auch sie, wie jedes andere Feld.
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

        Private Shared ReadOnly SubjectField As XName = DcNs + "subject"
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

        Private Const InternalRoot As String = "darktable"

        ''' <summary>Ein Pfad, den darktable selbst vergibt ("darktable|format|cr2"). Genau in dieser
        ''' Schreibweise: "Darktable|Kurs" ist ein Stichwort des Anwenders.</summary>
        Public Shared Function IsInternalPath(value As String, separator As Char) As Boolean
            Return If(value, "").TrimStart().StartsWith(InternalRoot & separator, StringComparison.Ordinal)
        End Function

        ''' <summary>Entfernt genau die genannten Woerter aus allen Feldern. Ein Pfad faellt nur, wenn
        ''' seine LETZTE Stufe das Wort ist: "Tiere/Hund/Dackel" bleibt, wenn "Hund" geht. Interne Pfade
        ''' bleiben immer.</summary>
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
                        Dim stale = items.Where(Function(i) unwanted.Contains(Leaf(i.Value, field.Value)) AndAlso
                                                            Not (field.Value.HasValue AndAlso IsInternalPath(i.Value, field.Value.Value))).ToList()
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
        ''' Ein Wort, das nur in einem ungelesenen Feld steht, hat niemand abgewaehlt; es bleibt. Dasselbe
        ''' gilt fuer interne, die der Leser uebergeht.</summary>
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
            keep.UnionWith(ReadWords(all, readFields).InternalWords)
            Return RemoveWords(all, dropped.Where(Function(w) Not keep.Contains(w)))
        End Function

        ''' <summary>Liest die Stichwoerter der genannten Felder aus allen Description-Knoten. Auch ein
        ''' einzelnes Wort als Attribut oder ohne Liste: die Schreiber ersetzen beides, ungelesen ginge es
        ''' dabei verloren.</summary>
        Public Shared Function ReadWords(descriptions As IEnumerable(Of XElement), readFields As IEnumerable(Of XName)) As KeywordReading
            Dim reading As New KeywordReading()
            For Each description In descriptions
                For Each name In readFields
                    Dim values = description.Attributes(name).Select(Function(a) a.Value).
                        Concat(description.Elements(name).SelectMany(AddressOf ItemsOf).Select(Function(i) i.Value))
                    For Each value In values
                        reading.Add(value, isSubject:=name = SubjectField, separator:=If(WordFields(name), "|"c))
                    Next
                Next
            Next
            reading.Finish()
            Return reading
        End Function

        ''' <summary>Vor dem Ersetzen von dc:subject: <paramref name="keywords"/> und dahinter die internen
        ''' Woerter, die dort stehen. Der Leser zeigt sie niemandem, also hat sie auch niemand abgewaehlt.</summary>
        Public Shared Function WithInternalWords(keywords As IEnumerable(Of String), descriptions As IEnumerable(Of XElement),
                                                 readFields As IEnumerable(Of XName)) As List(Of String)
            Return keywords.Concat(ReadWords(descriptions, readFields).InternalSubjects).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Trennt beim Lesen die Stichwoerter des Anwenders von den internen.
        '''
        ''' darktable schreibt seine Pfade nach lr:hierarchicalSubject und jede ihrer Stufen noch einmal als
        ''' einzelnes Wort nach dc:subject. Ein Wort von dort faellt deshalb weg, wenn es Stufe eines
        ''' internen Pfads ist und in keinem anderen Pfad (und nicht im IPTC) vorkommt. Entscheiden laesst
        ''' sich das erst, wenn alle Felder gelesen sind.</summary>
        Friend NotInheritable Class KeywordReading

            Private ReadOnly _entries As New List(Of (Value As String, IsSubject As Boolean, Separator As Char))()

            ''' <summary>Die Stichwoerter des Anwenders, zum Blatt gekuerzt und entdoppelt, in der
            ''' Reihenfolge der Datei.</summary>
            Public ReadOnly Property Keywords As New List(Of String)()
            ''' <summary>Die uebergangenen Woerter in derselben Form.</summary>
            Public ReadOnly Property InternalWords As New List(Of String)()
            ''' <summary>Die Eintraege aus dc:subject darunter, wie sie dort stehen.</summary>
            Public ReadOnly Property InternalSubjects As New List(Of String)()

            Public Sub Add(value As String, isSubject As Boolean, Optional separator As Char = "|"c)
                If Not String.IsNullOrWhiteSpace(value) Then _entries.Add((value, isSubject, separator))
            End Sub

            ''' <summary>Wertet aus und lernt die Ordnung aus den Pfaden des Anwenders. Einmal, nach dem
            ''' letzten Eintrag.</summary>
            Public Sub Finish()
                Dim internalSteps As New HashSet(Of String)(StringComparer.Ordinal)
                Dim otherSteps As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                For Each entry In _entries
                    If IsInternalPath(entry.Value, entry.Separator) Then
                        internalSteps.UnionWith(StepsOf(entry.Value, entry.Separator))
                    ElseIf Not entry.IsSubject OrElse entry.Value.Contains(entry.Separator) Then
                        otherSteps.UnionWith(StepsOf(entry.Value, entry.Separator))
                    End If
                Next
                Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                For Each entry In _entries
                    Dim word = Leaf(entry.Value, entry.Separator)
                    If word.Length = 0 Then Continue For
                    If IsInternalPath(entry.Value, entry.Separator) OrElse
                       (entry.IsSubject AndAlso internalSteps.Contains(word) AndAlso Not otherSteps.Contains(word)) Then
                        If Not InternalWords.Contains(word) Then InternalWords.Add(word)
                        If entry.IsSubject Then InternalSubjects.Add(entry.Value.Trim())
                        Continue For
                    End If
                    ' Die Stufen darueber werden zur Ordnung der Stichwoerter, am Bild steht das Blatt.
                    LibraryService.Instance.LearnKeywordPath(entry.Value)
                    If seen.Add(word) Then Keywords.Add(word)
                Next
                InternalWords.RemoveAll(Function(w) seen.Contains(w))
            End Sub
        End Class

        Private Shared Function StepsOf(value As String, separator As Char) As IEnumerable(Of String)
            Return If(value, "").Split(separator).Select(AddressOf LibraryService.NormalizeKeyword).Where(Function(s) s.Length > 0)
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
        ''' zweiten. Nur der Weg, an dem ein Wort in unserer Ordnung frueher stand, weicht dem heutigen
        ''' (<see cref="ReplaceFormerPaths"/>).
        '''
        ''' Interne Stufen von darktable, die als Stichwoerter im Katalog stehen, kommen nicht als eigene
        ''' hinein. Zu erkennen sind sie nur, solange die Ordnung den Zweig "darktable" kennt; ohne ihn ist
        ''' ein gleichlautendes Wort eines des Anwenders.</summary>
        ''' <param name="ownKeywords">Ohne KI-Woerter: die stehen nur in dc:subject.</param>
        Public Shared Function WritePaths(descriptions As IEnumerable(Of XElement), target As XElement,
                                          ownKeywords As IEnumerable(Of String), hadField As Boolean) As Boolean
            Dim tree = LibraryService.Instance.GetKeywordTree()
            Dim paths = PathsFor(ownKeywords, tree)
            If Not hadField AndAlso Not paths.Any(Function(p) p.Count > 1) Then Return False
            Dim all = descriptions.ToList()
            Dim containers = all.Elements(PathField).ToList()
            Dim attributes = all.Attributes(PathField).ToList()
            Dim entries = containers.SelectMany(AddressOf ItemsOf).Select(Function(i) i.Value).Concat(attributes.Select(Function(a) a.Value)).ToList()
            Dim others = entries.Where(Function(v) Not IsInternalPath(v, "|"c)).ToList()
            Dim present As New HashSet(Of String)(others.Select(Function(v) Leaf(v, "|"c)), StringComparer.OrdinalIgnoreCase)
            If tree.HasChildren(InternalRoot) Then
                Dim internalSteps As New HashSet(Of String)(entries.Except(others).SelectMany(Function(v) StepsOf(v, "|"c)), StringComparer.Ordinal)
                internalSteps.ExceptWith(others.SelectMany(Function(v) StepsOf(v, "|"c)))
                paths.RemoveAll(Function(p) internalSteps.Contains(p.Last()))
            End If
            Dim changed = ReplaceFormerPaths(all, paths)
            If changed Then
                containers = all.Elements(PathField).ToList()
                attributes = all.Attributes(PathField).ToList()
            End If
            Dim missing = paths.Where(Function(p) Not present.Contains(p.Last())).ToList()
            If missing.Count = 0 Then Return changed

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

        ''' <summary>Zieht umgehaengte Woerter nach: ein Eintrag, der genau einem frueheren Weg aus unserer
        ''' Ordnung gleicht, wird zum heutigen, oder faellt weg, wenn der schon dasteht. Jeder andere Pfad
        ''' kann von einem anderen Programm stammen und bleibt.</summary>
        Private Shared Function ReplaceFormerPaths(descriptions As List(Of XElement), paths As List(Of List(Of String))) As Boolean
            Dim former = LibraryService.Instance.GetFormerKeywordPaths()
            If former.Count = 0 Then Return False
            Dim current As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            For Each path In paths
                current(LibraryService.NormalizeKeyword(path.Last())) = String.Join("|", path)
            Next
            Dim items = descriptions.Elements(PathField).SelectMany(AddressOf ItemsOf).ToList()
            Dim attributes = descriptions.Attributes(PathField).ToList()
            Dim placed As New HashSet(Of String)(items.Select(Function(i) NormalizedPath(i.Value)).Concat(attributes.Select(Function(a) NormalizedPath(a.Value))), StringComparer.OrdinalIgnoreCase)
            ' Der Ersatz fuer einen Eintrag: Nothing laesst ihn stehen, leer nimmt ihn heraus.
            Dim replacement =
                Function(value As String) As String
                    Dim path = NormalizedPath(value)
                    Dim today As String = Nothing
                    If IsInternalPath(value, "|"c) OrElse Not former.Contains(path) OrElse
                       Not current.TryGetValue(Leaf(value, "|"c), today) OrElse
                       String.Equals(path, NormalizedPath(today), StringComparison.OrdinalIgnoreCase) Then Return Nothing
                    Return If(placed.Add(NormalizedPath(today)), today, "")
                End Function
            Dim changed = False
            For Each item In items
                Dim value = replacement(item.Value)
                If value Is Nothing Then Continue For
                If value.Length > 0 Then item.Value = value Else item.Remove()
                changed = True
            Next
            For Each attribute In attributes
                Dim value = replacement(attribute.Value)
                If value Is Nothing Then Continue For
                If value.Length > 0 Then attribute.Value = value Else attribute.Remove()
                changed = True
            Next
            Return changed
        End Function

        Private Shared Function NormalizedPath(value As String) As String
            Return String.Join("|", StepsOf(value, "|"c))
        End Function

        ''' <summary>Dieselben Eintraege als Text fuer ein neues Paket; leer, wenn keines der Woerter unter
        ''' einem anderen haengt.</summary>
        Public Shared Function NewPathTexts(ownKeywords As IEnumerable(Of String)) As List(Of String)
            Dim paths = PathsFor(ownKeywords, LibraryService.Instance.GetKeywordTree())
            If Not paths.Any(Function(p) p.Count > 1) Then Return New List(Of String)()
            Return paths.Select(Function(p) String.Join("|", p)).ToList()
        End Function

        ''' <summary>Nimmt die Eintraege zurueck, die <see cref="WritePaths"/> fuer diese Woerter schreibt:
        ''' nur der gleichlautende Weg faellt, der heutige oder ein frueherer. Fuer Serverbilder, bei denen nur bekannt ist, was zuletzt
        ''' geschrieben wurde, nicht, was der Anwender entfernt hat; ein anderer Pfad mit demselben Wort
        ''' kann von einem anderen Programm stammen und bleibt.</summary>
        Public Shared Function RemoveWrittenPaths(descriptions As IEnumerable(Of XElement), words As IEnumerable(Of String)) As Boolean
            Dim written As New HashSet(Of String)(PathsFor(words, LibraryService.Instance.GetKeywordTree()).Select(Function(p) String.Join("|", p)), StringComparer.OrdinalIgnoreCase)
            Dim unwanted = WordSet(words)
            written.UnionWith(LibraryService.Instance.GetFormerKeywordPaths().Where(Function(p) unwanted.Contains(Leaf(p, "|"c))))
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

        ''' <summary>Je Wort seine Stufen von oben nach unten, das Wort als letzte. Ohne den Zweig
        ''' "darktable": ein solcher Pfad gaelte dort als interner.</summary>
        Private Shared Function PathsFor(keywords As IEnumerable(Of String), tree As KeywordTree) As List(Of List(Of String))
            Dim result As New List(Of List(Of String))()
            For Each word In CatalogMetadataService.MergeKeywords(keywords)
                Dim path = tree.PathOf(word)
                If path(0) = InternalRoot AndAlso (path.Count > 1 OrElse tree.HasChildren(InternalRoot)) Then Continue For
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
