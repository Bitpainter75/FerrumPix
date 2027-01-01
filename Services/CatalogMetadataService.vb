Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Xml.Linq

Namespace Services

    ''' <summary>Die Angaben, die der Katalog als EIGENE fuehrt und die es zugleich in Datei und
    ''' Beistelldatei gibt. Nur bei ihnen koennen zwei echte Staende auseinanderlaufen; Kamera, Zeit,
    ''' Ort und die beschreibenden Felder sind im Katalog nur eine Abschrift der Datei.</summary>
    <Flags>
    Public Enum CatalogField
        None = 0
        Rating = 1
        ColorLabel = 2
        PickState = 4
        Keywords = 8
        All = 15
    End Enum

    ''' <summary>Welche Angaben "Metadaten entfernen" nimmt. Everything heisst in der Datei:
    ''' ohne EXIF, IPTC, XMP und Farbprofil neu schreiben; in der Beistelldatei: alle bekannten
    ''' Felder; im Katalog: Bewertung, Etikett, Markierung und Stichwoerter.</summary>
    <Flags>
    Public Enum MetadataRemovalFields
        None = 0
        Rating = 1
        ColorLabel = 2
        PickState = 4
        Keywords = 8
        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber, Quellenangabe.</summary>
        Description = 16
        Copyright = 32
        ''' <summary>Koordinate und Ortsnamen.</summary>
        Place = 64
        Everything = 128
    End Enum

    ''' <summary>Ein Stand dieser vier Angaben, in der Schreibweise des Katalogs: Bewertung 0 bis 5,
    ''' Etikett als Hex-Wert der Palette ("" keins), Markierung -1/0/1, Stichwoerter flach.</summary>
    Public Class CatalogValues
        Public Property Rating As Integer
        Public Property ColorLabel As String = ""
        Public Property PickState As Integer
        Public Property Keywords As New List(Of String)()

        Public Function Clone() As CatalogValues
            Return New CatalogValues With {.Rating = Rating, .ColorLabel = If(ColorLabel, ""), .PickState = PickState,
                                           .Keywords = New List(Of String)(If(Keywords, New List(Of String)()))}
        End Function

        ''' <summary>Gleich in der genannten Angabe? Stichwoerter ohne Ruecksicht auf Reihenfolge
        ''' und Gross- und Kleinschreibung, wie ueberall im Katalog.</summary>
        Public Function SameAs(other As CatalogValues, field As CatalogField) As Boolean
            If other Is Nothing Then Return False
            Select Case field
                Case CatalogField.Rating : Return Rating = other.Rating
                Case CatalogField.ColorLabel : Return String.Equals(If(ColorLabel, ""), If(other.ColorLabel, ""), StringComparison.OrdinalIgnoreCase)
                Case CatalogField.PickState : Return PickState = other.PickState
                Case CatalogField.Keywords
                    Dim mine As New HashSet(Of String)(If(Keywords, New List(Of String)()), StringComparer.OrdinalIgnoreCase)
                    Return mine.SetEquals(If(other.Keywords, New List(Of String)()))
                Case Else : Return True
            End Select
        End Function
    End Class

    ''' <summary>Was an der Datei steht, nach Herkunft getrennt.</summary>
    Public Class FileCatalogSources
        ''' <summary>Was IN der Datei steht (eingebettetes XMP, IPTC).</summary>
        Public Property Embedded As New CatalogValues()
        ''' <summary>Was in der Beistelldatei steht; Nothing, wenn es keine gibt.</summary>
        Public Property Sidecar As CatalogValues
        ''' <summary>Was andere Programme sehen: je Angabe die Beistelldatei, wo sie etwas sagt,
        ''' sonst die Datei. Stichwoerter aus beiden zusammen, wie beim Einlesen in den Katalog.</summary>
        Public Property Effective As New CatalogValues()
        ''' <summary>Je Angabe: sagen Datei und Beistelldatei verschiedenes?</summary>
        Public Property Conflicts As CatalogField
    End Class

    ''' <summary>
    ''' Bewertung, Etikett, Markierung und Stichwoerter zwischen Datei, Beistelldatei und Katalog:
    ''' lesen, in den Katalog uebernehmen, in die Dateien schreiben, aus der Beistelldatei entfernen.
    '''
    ''' Geschrieben wird ueber <see cref="MetadataFileWriter"/>: JPEG, PNG und WebP in die Datei (XMP,
    ''' im JPEG die Stichwoerter auch als IPTC 2:25), alles andere in die Beistelldatei; Beistelldatei
    ''' zuerst, Zuruecksetzen beim Scheitern der Bilddatei.
    '''
    ''' Der Katalog wird ueber die gewohnten Wege von LibraryService gesetzt, also mit Spiegel in die
    ''' .fpxmp und OHNE den Abgleich in die XMP-Beistelldatei: der waere hier ein zweiter, ungefragter
    ''' Schreibweg in eine Datei, die der Aufrufer bewusst getrennt behandelt.
    ''' </summary>
    Public NotInheritable Class CatalogMetadataService

        Private Sub New()
        End Sub

        Private Shared ReadOnly XmpNs As XNamespace = "http://ns.adobe.com/xap/1.0/"
        Private Shared ReadOnly XmpDmNs As XNamespace = "http://ns.adobe.com/xmp/1.0/DynamicMedia/"
        ''' Der Namensraum, in dem die Bildverwaltung von Windows die Bewertung in Prozent fuehrt.
        Private Shared ReadOnly MicrosoftPhotoNs As XNamespace = "http://ns.microsoft.com/photo/1.0/"
        Private Shared ReadOnly DcNs As XNamespace = "http://purl.org/dc/elements/1.1/"
        Private Shared ReadOnly RdfNs As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
        Private Shared ReadOnly PhotoshopNs As XNamespace = "http://ns.adobe.com/photoshop/1.0/"
        Private Shared ReadOnly ExifNs As XNamespace = "http://ns.adobe.com/exif/1.0/"
        Private Shared ReadOnly IptcCoreNs As XNamespace = "http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/"
        Private Shared ReadOnly IptcExtNs As XNamespace = "http://iptc.org/std/Iptc4xmpExt/2008-02-29/"
        ''' Drohnen schreiben Koordinate und Hoehe unter eigenen Namen noch einmal ins XMP.
        Private Shared ReadOnly DroneNs As XNamespace = "http://www.dji.com/drone-dji/1.0/"

        Public Shared ReadOnly AllFields As CatalogField() = {
            CatalogField.Rating, CatalogField.ColorLabel, CatalogField.PickState, CatalogField.Keywords}

        ' ---------------------------------------------------------------- Lesen

        ''' <summary>Was an der Datei steht: eingebettet, in der Beistelldatei und beides zusammen
        ''' so, wie andere Programme es sehen.</summary>
        Public Shared Function ReadFile(imagePath As String) As FileCatalogSources
            Dim result As New FileCatalogSources()
            If String.IsNullOrWhiteSpace(imagePath) OrElse Not File.Exists(imagePath) Then Return result
            CatalogFileBatch.Settle(imagePath)
            Dim internalWords As New List(Of String)()
            Try
                Dim data = ExifService.ReadExif(imagePath)
                result.Embedded = FromExifData(data)
                If data IsNot Nothing Then internalWords = data.InternalKeywords
            Catch ex As Exception
                DiagnosticLogService.LogException("CatalogMetadata.ReadEmbedded", ex)
            End Try

            Dim sidecar As XmpSidecarService.XmpSidecarData = Nothing
            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If Not String.IsNullOrEmpty(sidecarPath) Then
                sidecar = XmpSidecarService.ReadSidecar(sidecarPath)
                result.Sidecar = If(sidecar Is Nothing, New CatalogValues(), FromSidecar(sidecar))
            End If

            ' Die eigenen KI-Wörter stehen mit "KI-Stichwörter in XMP schreiben" in dc:subject der
            ' Beistelldatei, sind aber keine Stichwörter der Datei: wie beim Einlesen
            ' (KeywordImportService) fallen sie hier heraus. Sonst zeigte der Vergleich sie als
            ' Abweichung, und "in den Katalog übernehmen" machte sie zu eigenen Stichwörtern. Für die
            ' Bilddatei gilt dasselbe mit ihrer eigenen Merkliste.
            result.Embedded.Keywords = LibraryService.Instance.WithoutOwnAiFileWords(imagePath, result.Embedded.Keywords)
            If result.Sidecar IsNot Nothing Then
                result.Sidecar.Keywords = LibraryService.Instance.WithoutOwnAiTags(imagePath, result.Sidecar.Keywords)
            End If

            ' Interne Stichwoerter von darktable uebergeht der Leser. Fuehrt der Katalog eines davon als
            ' eigenes, steht es an der Datei; sonst meldete der Vergleich eine Abweichung, die kein
            ' Schreiben behebt.
            If internalWords.Count > 0 OrElse If(sidecar?.InternalKeywords.Count, 0) > 0 Then
                Dim own As New HashSet(Of String)(ReadCatalog(imagePath).Keywords, StringComparer.OrdinalIgnoreCase)
                result.Embedded.Keywords = MergeKeywords(result.Embedded.Keywords, internalWords.Where(AddressOf own.Contains))
                If result.Sidecar IsNot Nothing Then
                    result.Sidecar.Keywords = MergeKeywords(result.Sidecar.Keywords, sidecar?.InternalKeywords.Where(AddressOf own.Contains))
                End If
            End If

            Dim effective = result.Embedded.Clone()
            If sidecar IsNot Nothing Then
                If sidecar.Rating.HasValue Then effective.Rating = sidecar.Rating.Value
                If Not String.IsNullOrEmpty(sidecar.ColorLabel) Then effective.ColorLabel = sidecar.ColorLabel
                If sidecar.PickState.HasValue Then effective.PickState = LibraryService.NormalizePickState(sidecar.PickState.Value)
                effective.Keywords = MergeKeywords(result.Sidecar.Keywords, effective.Keywords)
            End If
            result.Effective = effective

            If result.Sidecar IsNot Nothing Then
                For Each field In AllFields
                    If Not result.Embedded.SameAs(result.Sidecar, field) AndAlso HasAny(result.Embedded, field) AndAlso HasAny(result.Sidecar, field) Then
                        result.Conflicts = result.Conflicts Or field
                    End If
                Next
            End If
            Return result
        End Function

        ''' <summary>Was der Katalog fuehrt.</summary>
        Public Shared Function ReadCatalog(imagePath As String) As CatalogValues
            Dim result As New CatalogValues()
            If String.IsNullOrWhiteSpace(imagePath) Then Return result
            Dim meta As LibraryImageMeta = Nothing
            If Not LibraryService.Instance.GetMetaForPaths({imagePath}).TryGetValue(imagePath, meta) OrElse meta Is Nothing Then Return result
            result.Rating = Math.Max(0, Math.Min(5, meta.Rating))
            result.ColorLabel = If(meta.ColorLabel, "")
            result.PickState = LibraryService.NormalizePickState(meta.PickState)
            result.Keywords = If(meta.Tags, New List(Of String)()).ToList()
            Return result
        End Function

        Private Shared Function HasAny(values As CatalogValues, field As CatalogField) As Boolean
            Select Case field
                Case CatalogField.Rating : Return values.Rating <> 0
                Case CatalogField.ColorLabel : Return Not String.IsNullOrEmpty(values.ColorLabel)
                Case CatalogField.PickState : Return values.PickState <> 0
                Case CatalogField.Keywords : Return values.Keywords.Count > 0
                Case Else : Return False
            End Select
        End Function

        Private Shared Function FromExifData(data As ExifData) As CatalogValues
            Dim result As New CatalogValues()
            If data Is Nothing Then Return result
            result.Rating = Math.Max(0, Math.Min(5, If(data.XmpRating, 0)))
            ' Etikett und Markierung liest ExifService ueber den Namensraum, fuer den Abgleich hier
            ' und das Einlesen in den Katalog dieselben Werte.
            result.ColorLabel = If(data.XmpColorLabel, "")
            result.PickState = LibraryService.NormalizePickState(If(data.XmpPickState, 0))
            result.Keywords = MergeKeywords(If(data.EmbeddedKeywords, New List(Of String)()))
            Return result
        End Function

        Private Shared Function FromSidecar(sidecar As XmpSidecarService.XmpSidecarData) As CatalogValues
            Return New CatalogValues With {
                .Rating = If(sidecar.Rating, 0),
                .ColorLabel = If(sidecar.ColorLabel, ""),
                .PickState = LibraryService.NormalizePickState(If(sidecar.PickState, 0)),
                .Keywords = MergeKeywords(If(sidecar.Keywords, New List(Of String)()))}
        End Function

        ''' <summary>Flach, entdoppelt und in der Schreibweise der Tags-Spalte
        ''' (LibraryService.NormalizeKeyword), in der Reihenfolge des ersten Auftretens.</summary>
        Public Shared Function MergeKeywords(ParamArray lists As IEnumerable(Of String)()) As List(Of String)
            Dim result As New List(Of String)()
            Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            For Each list In If(lists, Array.Empty(Of IEnumerable(Of String))())
                For Each raw In If(list, Enumerable.Empty(Of String)())
                    Dim keyword = LibraryService.NormalizeKeyword(raw)
                    If keyword.Length > 0 AndAlso seen.Add(keyword) Then result.Add(keyword)
                Next
            Next
            Return result
        End Function

        ' ---------------------------------------------------------------- In den Katalog

        ''' <summary>Setzt die genannten Angaben im Katalog. Die Bewertung ist dort eine Zahl je
        ''' Bild; deshalb Bild fuer Bild, und mit den gewohnten Wegen, damit die .fpxmp und die
        ''' Anzeige in Galerie und Infopanel mitziehen.</summary>
        Public Shared Sub ApplyToCatalog(imagePath As String, values As CatalogValues, fields As CatalogField)
            If String.IsNullOrWhiteSpace(imagePath) OrElse values Is Nothing OrElse fields = CatalogField.None Then Return
            Dim library = LibraryService.Instance
            If (fields And CatalogField.Rating) <> 0 Then library.SetRating(imagePath, Math.Max(0, Math.Min(5, values.Rating)))
            If (fields And CatalogField.ColorLabel) <> 0 Then library.SetColorLabelForMany({imagePath}, If(values.ColorLabel, ""))
            If (fields And CatalogField.PickState) <> 0 Then library.SetPickStateForMany({imagePath}, values.PickState)
            If (fields And CatalogField.Keywords) <> 0 Then library.SetTags(imagePath, MergeKeywords(values.Keywords), deliberate:=True)
        End Sub

        ' ---------------------------------------------------------------- In die Dateien

        ''' <summary>"Katalogdaten in die Dateien schreiben": <see cref="WriteToFile"/> mit den Werten des
        ''' Katalogs. Stichwoerter, die er noch nicht gelesen hat, kommen vorher hinein, statt ungesehen
        ''' verloren zu gehen (<see cref="KeywordFileWriter.ReplaceFromCatalog"/>). Eine im Vergleich
        ''' gewaehlte Liste geht dagegen direkt an WriteToFile: der Anwender hat beide Seiten gesehen.</summary>
        Public Shared Function WriteCatalogToFile(imagePath As String, fields As CatalogField) As MetadataWriteResult
            ' Der Anwender verlangt das Ersetzen: eine bekannte Farbe faellt auch, wenn der Katalog keine
            ' fuehrt. Einen Text ohne bekannte Farbe hat er nirgends gesehen, der bleibt.
            Dim scope As Func(Of String, XmpLabelScope) =
                Function(target) If(LibraryService.Instance.XmpLabelScopeOf(imagePath, target, labelChanged:=False) = XmpLabelScope.Any,
                                    XmpLabelScope.Any, XmpLabelScope.KnownColor)
            If (fields And CatalogField.Keywords) = 0 Then Return WriteToFile(imagePath, ReadCatalog(imagePath), fields, scope)
            Return KeywordFileWriter.ReplaceFromCatalog(imagePath, Function() WriteToFile(imagePath, ReadCatalog(imagePath), fields, scope))
        End Function

        ''' <summary>Schreibt die genannten Angaben an die Datei und ERSETZT dort die vorhandenen:
        ''' eine Bewertung 0, kein Etikett, keine Markierung und eine leere Stichwortliste entfernen
        ''' das jeweilige Feld.</summary>
        ''' <param name="labelScope">Fuer Werte aus dem Katalog: welches Etikett in der genannten Bild- oder
        ''' Beistelldatei wegfallen darf. Ohne Angabe hat der Anwender den Wert fuer diese Datei bestimmt,
        ''' und jedes faellt.</param>
        ''' <param name="changed">Nur mit <paramref name="labelScope"/>: Etikett oder Markierung, wenn der
        ''' Anwender sie eben gesetzt oder entfernt hat.</param>
        Public Shared Function WriteToFile(imagePath As String, values As CatalogValues, fields As CatalogField,
                                           Optional labelScope As Func(Of String, XmpLabelScope) = Nothing,
                                           Optional changed As CatalogField = CatalogField.None) As MetadataWriteResult
            If values Is Nothing OrElse fields = CatalogField.None Then Return New MetadataWriteResult With {.Success = True}
            Dim keywords = MergeKeywords(values.Keywords)
            Dim createsValues = ((fields And CatalogField.Rating) <> 0 AndAlso values.Rating <> 0) OrElse
                                ((fields And CatalogField.ColorLabel) <> 0 AndAlso XmpSidecarService.LabelToXmpWord(values.ColorLabel).Length > 0) OrElse
                                ((fields And CatalogField.PickState) <> 0 AndAlso values.PickState <> 0) OrElse
                                ((fields And CatalogField.Keywords) <> 0 AndAlso keywords.Count > 0)
            ' Eingeschaltete oder schon in der Datei vermerkte KI-Wörter bleiben neben den eigenen.
            Dim plan As KeywordFileWriter.Plan = Nothing
            Dim fileValues = values
            If (fields And CatalogField.Keywords) <> 0 AndAlso ImageProcessor.CanWriteKeywordsInto(imagePath) Then
                plan = KeywordFileWriter.BuildPlan(imagePath, imagePath, keywords,
                                                   KeywordFileFields.Xmp Or KeywordFileFields.Iptc, KeywordFileFields.None)
                If plan.Xmp IsNot Nothing Then
                    fileValues = values.Clone()
                    fileValues.Keywords = plan.Xmp
                    If plan.Xmp.Count > 0 Then createsValues = True
                End If
            End If
            Dim iptc As Dictionary(Of Integer, List(Of String)) = Nothing
            If (fields And CatalogField.Keywords) <> 0 Then
                iptc = New Dictionary(Of Integer, List(Of String)) From {{25, If(plan?.Iptc, keywords)}}
            End If
            ' Beide Dateien vor dem Schreiben gefragt, danach stimmen ihre Zeiten nicht mehr.
            Dim writesLabel = (fields And CatalogField.ColorLabel) <> 0
            Dim fileScope = XmpLabelScope.Any
            Dim sidecarScope = XmpLabelScope.Any
            If writesLabel AndAlso labelScope IsNot Nothing Then
                fileScope = labelScope(imagePath)
                sidecarScope = labelScope(XmpSidecarService.FindSidecar(imagePath))
            End If
            Dim emptyValues = If(String.IsNullOrEmpty(values.ColorLabel), CatalogField.ColorLabel, CatalogField.None) Or
                              If(values.PickState = 0, CatalogField.PickState, CatalogField.None)
            Dim sidecarRemoved = fields And emptyValues
            If sidecarRemoved <> CatalogField.None AndAlso labelScope IsNot Nothing Then
                sidecarRemoved = sidecarRemoved And LibraryService.Instance.RemovedFromSidecar(imagePath, changed)
            End If
            Dim fileEdit As Func(Of IEnumerable(Of XElement), XElement, Boolean) =
                Function(descriptions, target) ApplyToXmp(descriptions, target, fileValues, fields, labelScope:=fileScope, ownKeywords:=keywords)
            Dim edit As Func(Of IEnumerable(Of XElement), XElement, Boolean) =
                Function(descriptions, target) ApplyToXmp(descriptions, target, values, fields, KeywordXmpFields.SidecarReadFields, sidecarScope)
            ' Die Beistelldatei bekommt mit "KI-Stichwörter in XMP schreiben" dieselbe Liste wie der
            ' Katalog-Sync, also samt KI-Wörtern.
            Dim sidecarEdit = edit
            Dim aiOnly As New List(Of String)()
            If (fields And CatalogField.Keywords) <> 0 AndAlso AppSettingsService.Load().WriteAiTagsToXmp Then
                Dim sidecarValues = values.Clone()
                sidecarValues.Keywords = LibraryService.Instance.GetXmpSubjectKeywords(imagePath, keywords, withAiTags:=True, aiOnlyWords:=aiOnly)
                sidecarEdit = Function(descriptions, target) ApplyToXmp(descriptions, target, sidecarValues, fields, KeywordXmpFields.SidecarReadFields, sidecarScope, keywords)
            End If
            Dim exifRating As Integer? = If((fields And CatalogField.Rating) <> 0, CType(values.Rating, Integer?), Nothing)
            Dim modifiedBefore = IO.File.GetLastWriteTime(imagePath)
            If plan IsNot Nothing Then KeywordFileWriter.NoteBefore(imagePath, plan)
            Dim result = MetadataFileWriter.Write(imagePath,
                                                  Function() ImageProcessor.EditXmpInFile(imagePath, createsValues, fileEdit, iptc, exifRating),
                                                  sidecarEdit, createsValues, "CatalogMetadata")
            If plan IsNot Nothing Then KeywordFileWriter.NoteAfter(imagePath, plan)
            If result.Success Then
                LibraryService.Instance.CarryScanStamps(imagePath, modifiedBefore)
                If ImageProcessor.CanWriteKeywordsInto(imagePath) Then LibraryService.Instance.ForgetRemovedMarks(imagePath, KeywordSource.ImageFile, fields)
                LibraryService.Instance.NoteSidecarWritten(imagePath, fields, sidecarRemoved)
            End If
            ' dc:subject der Beistelldatei ist ersetzt: die Merkliste der eigenen KI-Wörter zieht
            ' nach (leer, wenn keine mitgingen).
            If result.Success AndAlso (fields And CatalogField.Keywords) <> 0 AndAlso
               Not String.IsNullOrEmpty(XmpSidecarService.FindSidecar(imagePath)) Then
                LibraryService.Instance.NoteAiXmpWords(imagePath, aiOnly)
            End If
            Return result
        End Function

        ''' <summary>Die Angaben in einem XMP-Dokument setzen: der alte Wert verschwindet aus ALLEN
        ''' Description-Knoten, als Attribut wie als Element, der neue kommt als Attribut bzw.
        ''' Bag in <paramref name="target"/>. Ein Stichwort, das nicht mehr in der Liste steht, geht
        ''' auch aus den Pfaden anderer Programme (<see cref="KeywordXmpFields.RemoveDropped"/>);
        ''' sonst kaeme es beim naechsten Einlesen ueber die Hierarchie zurueck.</summary>
        ''' <param name="readFields">Die Stichwortfelder, die der Leser dieses Dokuments kennt; ohne
        ''' Angabe die der Bilddatei.</param>
        ''' <param name="labelScope">Welches vorhandene Etikett wegfallen darf (<see cref="ApplyLabel"/>).</param>
        ''' <param name="ownKeywords">Die eigenen unter den Stichwoertern, wenn KI-Woerter dabei sind; Nothing:
        ''' alle. Nur sie gehen auch in die Stufen (<see cref="KeywordXmpFields.WritePaths"/>).</param>
        Friend Shared Function ApplyToXmp(descriptions As IEnumerable(Of XElement), target As XElement,
                                          values As CatalogValues, fields As CatalogField,
                                          Optional readFields As IEnumerable(Of XName) = Nothing,
                                          Optional labelScope As XmpLabelScope = XmpLabelScope.Any,
                                          Optional ownKeywords As IEnumerable(Of String) = Nothing) As Boolean
            Dim all = descriptions.ToList()
            Dim changed = False
            ' Eine Bewertung -1 ist die Ablehnung eines anderen Programms. Ohne Sterne bleibt sie
            ' stehen, solange die Markierung verworfen bleibt oder gar nicht mitgeschrieben wird;
            ' sonst verloere jenes Programm die Ablehnung, sobald hier etwas anderes geschrieben wird.
            Dim keepsReject = (fields And CatalogField.Rating) <> 0 AndAlso values.Rating = 0 AndAlso
                              ((fields And CatalogField.PickState) = 0 OrElse values.PickState < 0) AndAlso
                              XmpSidecarService.CarriesRejectRating(all.SelectMany(Function(d) d.DescendantsAndSelf()))
            If keepsReject Then changed = KeepOnlyRejectRating(all)
            If (fields And CatalogField.Rating) <> 0 AndAlso Not keepsReject Then
                changed = RemoveEverywhere(all, XmpNs + "Rating") Or changed
                ' Die Bildverwaltung von Windows fuehrt die Bewertung zusaetzlich in Prozent. Stand
                ' das Feld da, zieht es mit; bliebe es stehen, truege die Datei zwei Bewertungen,
                ' und Windows zeigte weiter die alte. Angelegt wird es nicht: ohne dieses Feld liest
                ' auch Windows xmp:Rating.
                Dim hadPercent = RemoveEverywhere(all, MicrosoftPhotoNs + "Rating")
                changed = hadPercent Or changed
                If values.Rating <> 0 Then
                    Dim stars = Math.Max(0, Math.Min(5, values.Rating))
                    EnsurePrefix(target, "xmp", XmpNs)
                    target.SetAttributeValue(XmpNs + "Rating", stars.ToString(CultureInfo.InvariantCulture))
                    If hadPercent Then
                        EnsurePrefix(target, "MicrosoftPhoto", MicrosoftPhotoNs)
                        target.SetAttributeValue(MicrosoftPhotoNs + "Rating",
                                                 ImageProcessor.RatingToPercent(stars).ToString(CultureInfo.InvariantCulture))
                    End If
                    changed = True
                End If
            End If
            If (fields And CatalogField.ColorLabel) <> 0 Then
                changed = ApplyLabel(all, target, XmpSidecarService.LabelToXmpWord(values.ColorLabel), labelScope) Or changed
            End If
            If (fields And CatalogField.PickState) <> 0 Then
                changed = RemoveEverywhere(all, XmpDmNs + "good") Or changed
                changed = RemoveEverywhere(all, XmpDmNs + "pick") Or changed
                If values.PickState <> 0 Then
                    ' Beide Felder: xmpDM:good und xmpDM:pick (1, -1), das zweite liest und schreibt
                    ' das Referenzprogramm.
                    EnsurePrefix(target, "xmpDM", XmpDmNs)
                    target.SetAttributeValue(XmpDmNs + "good", If(values.PickState > 0, "True", "False"))
                    target.SetAttributeValue(XmpDmNs + "pick", If(values.PickState > 0, "1", "-1"))
                    changed = True
                End If
            End If
            If (fields And CatalogField.Keywords) <> 0 Then
                Dim keywords = MergeKeywords(values.Keywords)
                Dim hadPathField = KeywordXmpFields.HasPathField(all)
                Dim fieldsRead = If(readFields, KeywordXmpFields.EmbeddedReadFields)
                Dim subjects = KeywordXmpFields.WithInternalWords(keywords, all, fieldsRead)
                changed = KeywordXmpFields.RemoveDropped(all, keywords, fieldsRead) Or changed
                changed = RemoveEverywhere(all, DcNs + "subject") Or changed
                If subjects.Count > 0 Then
                    EnsurePrefix(target, "dc", DcNs)
                    Dim bag = New XElement(RdfNs + "Bag")
                    For Each keyword In subjects
                        bag.Add(New XElement(RdfNs + "li", keyword))
                    Next
                    target.Add(New XElement(DcNs + "subject", bag))
                    changed = True
                End If
                changed = KeywordXmpFields.WritePaths(all, target, If(ownKeywords, keywords), hadPathField) Or changed
            End If
            Return changed
        End Function

        ''' <summary>Setzt xmp:Label auf <paramref name="word"/> oder nimmt es ohne Wort weg, Attribut und
        ''' Element gleich, in jedem Knoten. Was <paramref name="scope"/> nicht erfasst, bleibt stehen; neben
        ''' einem Text ohne bekannte Farbe, der bleibt, wird auch nichts gesetzt, sonst laese ein anderes
        ''' Programm zwei Etiketten.</summary>
        Friend Shared Function ApplyLabel(descriptions As IEnumerable(Of XElement), target As XElement,
                                          word As String, scope As XmpLabelScope) As Boolean
            Dim name = XmpNs + "Label"
            Dim attributes = descriptions.SelectMany(Function(d) d.Attributes(name)).ToList()
            Dim elements = descriptions.SelectMany(Function(d) d.Elements(name)).ToList()
            Dim texts = attributes.Select(Function(a) a.Value).Concat(elements.Select(Function(e) e.Value)).ToList()
            Dim isForeign = Function(text As String) Not String.IsNullOrWhiteSpace(text) AndAlso XmpSidecarService.MapLabel(text).Length = 0
            Dim sets = Not String.IsNullOrEmpty(word)
            If sets AndAlso scope <> XmpLabelScope.Any AndAlso texts.Any(isForeign) Then Return False
            If Not sets AndAlso scope = XmpLabelScope.None Then Return False
            Dim goes = Function(text As String) scope = XmpLabelScope.Any OrElse Not isForeign(text)
            Dim changed = sets OrElse texts.Any(goes)
            attributes.Where(Function(a) goes(a.Value)).ToList().ForEach(Sub(a) a.Remove())
            elements.Where(Function(e) goes(e.Value)).ToList().ForEach(Sub(e) e.Remove())
            If sets Then
                EnsurePrefix(target, "xmp", XmpNs)
                target.SetAttributeValue(name, word)
            End If
            Return changed
        End Function

        ' ---------------------------------------------------------------- Entfernen

        ''' <summary>Die XMP-Felder je Angabe, wie FerrumPix sie selbst liest oder schreibt; die der
        ''' Stichwoerter stehen in <see cref="KeywordXmpFields"/>. Fremde
        ''' Knoten, etwa das Entwicklungsrezept eines anderen Programms, stehen in keiner Liste und
        ''' bleiben deshalb immer stehen: es wird bereinigt, nicht geloescht.</summary>
        Private Shared Function XmpNamesFor(what As MetadataRemovalFields) As List(Of XName)
            Dim names As New List(Of XName)()
            Dim everything = (what And MetadataRemovalFields.Everything) <> 0
            If everything OrElse (what And MetadataRemovalFields.Rating) <> 0 Then
                names.Add(XmpNs + "Rating")
                names.Add(MicrosoftPhotoNs + "Rating")
            End If
            If everything OrElse (what And MetadataRemovalFields.ColorLabel) <> 0 Then names.Add(XmpNs + "Label")
            If everything OrElse (what And MetadataRemovalFields.PickState) <> 0 Then names.AddRange({XmpDmNs + "good", XmpDmNs + "pick"})
            If everything OrElse (what And MetadataRemovalFields.Description) <> 0 Then
                names.AddRange({DcNs + "title", DcNs + "description", DcNs + "creator", PhotoshopNs + "Headline", PhotoshopNs + "Credit"})
            End If
            If everything OrElse (what And MetadataRemovalFields.Copyright) <> 0 Then names.Add(DcNs + "rights")
            If everything OrElse (what And MetadataRemovalFields.Place) <> 0 Then
                names.AddRange({PhotoshopNs + "City", PhotoshopNs + "State", PhotoshopNs + "Country",
                                IptcCoreNs + "Location", IptcCoreNs + "CountryCode",
                                IptcExtNs + "LocationShown", IptcExtNs + "LocationCreated"})
            End If
            If everything Then
                names.AddRange({XmpNs + "CreateDate", XmpNs + "ModifyDate", PhotoshopNs + "DateCreated",
                                ExifNs + "DateTimeOriginal", ExifNs + "DateTimeDigitized"})
            End If
            Return names
        End Function

        ''' <summary>Die IPTC-Datensaetze (Record 2) je Angabe, fuer JPEG und "Raw profile" im PNG.</summary>
        Friend Shared Function IptcDataSetsFor(what As MetadataRemovalFields) As Dictionary(Of Integer, List(Of String))
            Dim result As New Dictionary(Of Integer, List(Of String))()
            Dim add = Sub(numbers As Integer())
                          For Each number In numbers
                              result(number) = New List(Of String)()
                          Next
                      End Sub
            ' 255: die Stichwortpfade ("CatalogSets") einer Bildverwaltung.
            If (what And MetadataRemovalFields.Keywords) <> 0 Then add({25, 255})
            If (what And MetadataRemovalFields.Description) <> 0 Then add({5, 80, 105, 110, 120})
            If (what And MetadataRemovalFields.Copyright) <> 0 Then add({116})
            ' Kuerzel und Name des gezeigten Orts, Stadt, Ortsteil, Bundesland, Laenderkuerzel, Land.
            If (what And MetadataRemovalFields.Place) <> 0 Then add({26, 27, 90, 92, 95, 100, 101})
            Return result
        End Function

        ''' <summary>Entfernt die XMP-Felder aus den Description-Knoten; bei Ort oder "alles" auch
        ''' die Koordinaten (exif:GPS...).</summary>
        Friend Shared Function RemoveFromXmp(descriptions As IEnumerable(Of XElement), what As MetadataRemovalFields) As Boolean
            Dim all = descriptions.ToList()
            Dim changed = False
            For Each name In XmpNamesFor(what)
                changed = RemoveEverywhere(all, name) Or changed
            Next
            If (what And (MetadataRemovalFields.Keywords Or MetadataRemovalFields.Everything)) <> 0 Then
                changed = KeywordXmpFields.RemoveAll(all) Or changed
            End If
            ' Eine Bewertung unter 0 ist keine Bewertung, sondern "abgelehnt": ohne diesen Schritt
            ' kaeme die entfernte Markierung beim naechsten Einlesen aus ihr zurueck.
            If (what And MetadataRemovalFields.PickState) <> 0 AndAlso
               XmpSidecarService.CarriesRejectRating(all.SelectMany(Function(d) d.DescendantsAndSelf())) Then
                changed = RemoveEverywhere(all, XmpNs + "Rating") Or changed
            End If
            If (what And (MetadataRemovalFields.Place Or MetadataRemovalFields.Everything)) <> 0 Then
                changed = RemoveCoordinatesFromXmp(all) Or changed
            End If
            Return changed
        End Function

        ''' <summary>Entfernt nur die Koordinate samt Hoehe und GPS-Zeit aus den Description-Knoten: exif:GPS...,
        ''' die Gegenstuecke der Drohnen und die Koordinaten in den Ortsangaben von IPTC; deren Namen bleiben.</summary>
        Friend Shared Function RemoveCoordinatesFromXmp(descriptions As IEnumerable(Of XElement)) As Boolean
            Dim changed = False
            For Each description In descriptions.ToList()
                Dim holders = {description}.Concat(description.Elements(IptcExtNs + "LocationShown").
                    Concat(description.Elements(IptcExtNs + "LocationCreated")).SelectMany(Function(e) e.DescendantsAndSelf())).ToList()
                For Each holder In holders
                    For Each attribute In holder.Attributes().Where(Function(a) IsCoordinateName(a.Name)).ToList()
                        attribute.Remove()
                        changed = True
                    Next
                    For Each element In holder.Elements().Where(Function(e) IsCoordinateName(e.Name)).ToList()
                        element.Remove()
                        changed = True
                    Next
                Next
            Next
            Return changed
        End Function

        Private Shared Function IsCoordinateName(name As XName) As Boolean
            If name.Namespace = ExifNs Then Return name.LocalName.StartsWith("GPS", StringComparison.Ordinal)
            Return name.Namespace = DroneNs AndAlso (name.LocalName.StartsWith("Gps", StringComparison.OrdinalIgnoreCase) OrElse
                                                     name.LocalName = "AbsoluteAltitude")
        End Function

        ''' <summary>Entfernt die genannten Angaben aus der Beistelldatei. Keine Beistelldatei heisst:
        ''' nichts zu tun, und das ist Erfolg.
        '''
        ''' Titel und Co. stehen bei RAW und PSD auch in der .fpxmp und werden dort zuerst gelesen
        ''' (ImageDescriptionService.FromExifData); sie gehen deshalb dort mit weg. Sterne, Etikett und
        ''' Stichwoerter der .fpxmp sind Katalog und gehen ueber RemoveFromCatalog.
        '''
        ''' Steht der Ort im Bild selbst und schreibt FerrumPix in das Format nicht, kommt der Vermerk des
        ''' geloeschten Orts dazu (ExifService.NotePlaceRemoved). Fuer den ausdruecklich genannten Ort
        ''' entsteht dafuer auch eine Beistelldatei.</summary>
        Public Shared Function RemoveFromSidecar(imagePath As String, what As MetadataRemovalFields) As Boolean
            If what = MetadataRemovalFields.None Then Return True
            If (what And (MetadataRemovalFields.Description Or MetadataRemovalFields.Everything)) <> 0 AndAlso
               RawSidecarService.TryReadDescription(imagePath) IsNot Nothing Then
                Dim clear = ImageDescription.AllFields.ToDictionary(Function(f) f, Function(f) "")
                If Not RawSidecarService.TryWriteDescription(imagePath, clear) Then Return False
                ExifService.Invalidate(imagePath)
            End If
            Dim notePlace = (what And (MetadataRemovalFields.Place Or MetadataRemovalFields.Everything)) <> 0 AndAlso
                            Not ImageDescriptionService.CanWriteIntoFile(imagePath) AndAlso ExifService.HasPlaceWithoutSidecar(imagePath)
            Dim createForPlace = notePlace AndAlso (what And MetadataRemovalFields.Place) <> 0
            If Not createForPlace AndAlso String.IsNullOrEmpty(XmpSidecarService.FindSidecar(imagePath)) Then Return True
            If String.IsNullOrEmpty(ExifService.EditXmpSidecar(imagePath, createIfMissing:=createForPlace,
                edit:=Function(descriptions, target)
                          Dim changed = RemoveFromXmp(descriptions, what)
                          If notePlace Then changed = ExifService.NotePlaceRemoved(descriptions, target) OrElse changed
                          Return changed
                      End Function)) Then Return False
            Dim marks = MarksOf(what)
            LibraryService.Instance.NoteSidecarWritten(imagePath, marks, marks)
            Return True
        End Function

        ''' <summary>Bewertung, Etikett und Markierung aus <paramref name="what"/> als Katalogfelder.</summary>
        Private Shared Function MarksOf(what As MetadataRemovalFields) As CatalogField
            If (what And MetadataRemovalFields.Everything) <> 0 Then Return CatalogField.All
            Return If((what And MetadataRemovalFields.Rating) <> 0, CatalogField.Rating, CatalogField.None) Or
                   If((what And MetadataRemovalFields.ColorLabel) <> 0, CatalogField.ColorLabel, CatalogField.None) Or
                   If((what And MetadataRemovalFields.PickState) <> 0, CatalogField.PickState, CatalogField.None)
        End Function

        ''' <summary>Entfernt die genannten Angaben GEZIELT aus der Bilddatei (JPEG, PNG, WebP): aus
        ''' dem XMP und aus IPTC, bei Stichwoertern und Copyright aus dem EXIF-Feld und beim Ort die Koordinate aus
        ''' dem EXIF; im PNG auch aus Textbloecken und "Raw profile". In PNG und WebP geschieht das in
        ''' EINEM Schreibvorgang (ImageProcessor.RemoveFieldsFromBlocks): laesst sich ein betroffener
        ''' Block nicht lesen, bleibt die Datei ganz, wie sie ist. Die Beistelldatei bleibt unberuehrt. Fuer "alles" gibt es den
        ''' Weg ueber das Neuschreiben ohne Metadaten, nicht diesen.</summary>
        ''' <returns>True, wenn alles geklappt hat (auch, wenn nichts zu entfernen war).</returns>
        Public Shared Function RemoveFromFile(imagePath As String, what As MetadataRemovalFields) As Boolean
            If what = MetadataRemovalFields.None OrElse Not ImageProcessor.CanWriteKeywordsInto(imagePath) Then Return True
            Dim placeRemoved = False
            Try
                If (what And MetadataRemovalFields.Place) <> 0 AndAlso GeotagService.IsJpegPath(imagePath) Then
                    ImageProcessor.ChangePlaceInFile(imagePath, New PlaceChange With {.RemoveNames = True})
                    what = what And Not MetadataRemovalFields.Place
                    placeRemoved = True
                End If
                If what = MetadataRemovalFields.None Then
                    ' Nur der Ort war gemeint.
                ElseIf GeotagService.IsJpegPath(imagePath) Then
                    ' Die Sterne stehen im JPEG oft auch in den Aufnahmedaten, wo Windows sie liest.
                    Dim exifRating As Integer? = If((what And MetadataRemovalFields.Rating) <> 0, CType(0, Integer?), Nothing)
                    If ImageProcessor.EditXmpInFile(imagePath, createPacket:=False,
                                                    edit:=Function(descriptions, target) RemoveFromXmp(descriptions, what),
                                                    iptcReplacements:=IptcDataSetsFor(what), exifRating:=exifRating) Then
                        ExifService.Invalidate(imagePath)
                    End If
                    If (what And MetadataRemovalFields.Copyright) <> 0 Then CopyrightService.RemoveCopyrightFromJpeg(imagePath)
                    If (what And MetadataRemovalFields.Keywords) <> 0 Then CopyrightService.RemoveKeywordsFromJpeg(imagePath)
                Else
                    ImageProcessor.RemoveFieldsFromBlocks(imagePath, what,
                                                          editXmp:=Function(descriptions) RemoveFromXmp(descriptions, what),
                                                          iptcReplacements:=IptcDataSetsFor(what))
                End If
                If placeRemoved Then what = what Or MetadataRemovalFields.Place
                ExifService.Invalidate(imagePath)
                KeywordFileWriter.RefreshRecord(imagePath)
                LibraryService.Instance.ForgetRemovedMarks(imagePath, KeywordSource.ImageFile, MarksOf(what))

                ' Die EXIF-Wege des JPEG melden False sowohl fuer "stand nichts drin" als auch fuer
                ' "EXIF-Block nicht lesbar"; am Rueckgabewert laesst sich der Erfolg nicht ablesen.
                ' Deshalb wird die Datei selbst gefragt: steht noch ein Hinweis oder eine Koordinate
                ' im eingebetteten EXIF, ist das Bild NICHT bereinigt, und Beistelldatei und Katalog
                ' bleiben (beim Aufrufer) unangetastet.
                If (what And MetadataRemovalFields.Copyright) <> 0 AndAlso EmbeddedExifHasCopyright(imagePath) Then
                    DiagnosticLogService.LogAlways("CatalogMetadata.RemoveFromFile", "Copyright steht noch im EXIF: " & imagePath)
                    Return False
                End If
                If (what And MetadataRemovalFields.Keywords) <> 0 AndAlso
                   CopyrightService.HasKeywords(MetadataExtractor.ImageMetadataReader.ReadMetadata(imagePath)) Then
                    DiagnosticLogService.LogAlways("CatalogMetadata.RemoveFromFile", "Stichwoerter stehen noch im EXIF: " & imagePath)
                    Return False
                End If
                If (what And MetadataRemovalFields.Place) <> 0 AndAlso EmbeddedExifHasCoordinates(imagePath) Then
                    DiagnosticLogService.LogAlways("CatalogMetadata.RemoveFromFile", "Koordinate steht noch im EXIF: " & imagePath)
                    Return False
                End If
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("CatalogMetadata.RemoveFromFile", ex)
                Return False
            End Try
        End Function

        ''' <summary>Steht im EINGEBETTETEN EXIF (IFD0) noch ein Urheberrechtshinweis? Bewusst nicht
        ''' ueber ExifService.ReadExif: das legt die Beistelldatei darueber, und gefragt ist hier
        ''' allein die Datei. JPEG, PNG und WebP, die Formate mit einem Weg zum Entfernen.</summary>
        Private Shared Function EmbeddedExifHasCopyright(imagePath As String) As Boolean
            If Not ImageProcessor.CanWriteKeywordsInto(imagePath) Then Return False
            Dim directories = MetadataExtractor.ImageMetadataReader.ReadMetadata(imagePath)
            Return directories.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)().
                Any(Function(d) Not String.IsNullOrWhiteSpace(d.GetDescription(MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagCopyright)))
        End Function

        ''' <summary>Steht im eingebetteten EXIF noch eine lesbare Koordinate? JPEG, PNG und WebP.</summary>
        Private Shared Function EmbeddedExifHasCoordinates(imagePath As String) As Boolean
            If Not ImageProcessor.CanWriteKeywordsInto(imagePath) Then Return False
            Dim directories = MetadataExtractor.ImageMetadataReader.ReadMetadata(imagePath)
            Return directories.OfType(Of MetadataExtractor.Formats.Exif.GpsDirectory)().
                Any(Function(d) d.GetGeoLocation() IsNot Nothing)
        End Function

        ''' <summary>Leert die genannten EIGENEN Angaben des Katalogs (Bewertung, Etikett,
        ''' Markierung, Stichwoerter). Beschreibung, Copyright und Ort sind im Katalog eine Abschrift
        ''' der Datei und folgen ihr beim naechsten Einlesen; Personen, Favorit und KI-Stichwoerter
        ''' bleiben in jedem Fall.</summary>
        Public Shared Sub RemoveFromCatalog(imagePaths As IEnumerable(Of String), what As MetadataRemovalFields)
            Dim list = If(imagePaths, Enumerable.Empty(Of String)()).Where(Function(p) Not String.IsNullOrWhiteSpace(p)).ToList()
            If list.Count = 0 Then Return
            Dim everything = (what And MetadataRemovalFields.Everything) <> 0
            Dim library = LibraryService.Instance
            If everything OrElse (what And MetadataRemovalFields.Rating) <> 0 Then library.SetRatingForMany(list, 0)
            If everything OrElse (what And MetadataRemovalFields.ColorLabel) <> 0 Then library.SetColorLabelForMany(list, "")
            If everything OrElse (what And MetadataRemovalFields.PickState) <> 0 Then library.SetPickStateForMany(list, 0)
            If everything OrElse (what And MetadataRemovalFields.Keywords) <> 0 Then
                For Each path In list
                    library.SetTags(path, New List(Of String)(), deliberate:=True)
                Next
            End If
        End Sub

        ''' <summary>Alle bekannten Felder aus der Beistelldatei.</summary>
        Public Shared Function ClearSidecarFields(imagePath As String) As Boolean
            Return RemoveFromSidecar(imagePath, MetadataRemovalFields.Everything)
        End Function

        ''' <summary>Bewertung, Etikett, Markierung und Stichwoerter im Katalog leeren.</summary>
        Public Shared Sub ClearCatalog(imagePaths As IEnumerable(Of String))
            RemoveFromCatalog(imagePaths, MetadataRemovalFields.Everything)
        End Sub

        ' ---------------------------------------------------------------- Hilfen

        Friend Shared Function RemoveEverywhere(descriptions As IEnumerable(Of XElement), name As XName) As Boolean
            Dim removed = False
            For Each description In descriptions
                If description.Attribute(name) IsNot Nothing Then
                    description.SetAttributeValue(name, Nothing)
                    removed = True
                End If
                For Each stale In description.Elements(name).ToList()
                    stale.Remove()
                    removed = True
                Next
            Next
            Return removed
        End Function

        ''' <summary>Die Sterne sind weg, die Ablehnung eines anderen Programms (Bewertung -1) bleibt: nimmt
        ''' Sterne aus den Knoten, in denen sie neben ihr stehen, und laesst sie selbst einmal stehen.</summary>
        Friend Shared Function KeepOnlyRejectRating(descriptions As IEnumerable(Of XElement)) As Boolean
            Dim kept = False
            Dim removed = False
            For Each description In descriptions
                Dim attribute = description.Attribute(XmpNs + "Rating")
                If attribute IsNot Nothing Then
                    If Not kept AndAlso XmpSidecarService.IsRejectRating(attribute.Value) Then
                        kept = True
                    Else
                        attribute.Remove()
                        removed = True
                    End If
                End If
                For Each element In description.Elements(XmpNs + "Rating").ToList()
                    If Not kept AndAlso XmpSidecarService.IsRejectRating(element.Value) Then
                        kept = True
                    Else
                        element.Remove()
                        removed = True
                    End If
                Next
            Next
            Return removed
        End Function

        Friend Shared Sub EnsurePrefix(target As XElement, prefix As String, ns As XNamespace)
            If target.GetPrefixOfNamespace(ns) IsNot Nothing Then Return
            target.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName)
        End Sub

    End Class

End Namespace
