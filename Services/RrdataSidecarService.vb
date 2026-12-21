Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text.Json

Namespace Services

    ''' <summary>Liest die JSON-Beistelldatei eines anderen RAW-Entwicklers (".rrdata" neben dem Bild,
    ''' "foto.cr3.rrdata") fuer den Katalog: Bewertung, Markierung, Farbetikett und Stichwoerter.
    '''
    ''' WARUM: Dieser Entwickler fuehrt keinen Katalog. Was dort bewertet, markiert und
    ''' verschlagwortet wird, steht nur in dieser Datei; in eine .xmp schreibt er es erst mit einem
    ''' eigens eingeschalteten Abgleich. Ein Sichtungsprogramm, das dieselbe Datei beschreibt, legt
    ''' seine Angaben ebenfalls dort ab.
    '''
    ''' NUR LESEN, und nur mit eingeschalteter Einstellung (<see cref="AppSettings.ReadPp3Sidecars"/>,
    ''' derselbe Schalter wie fuer die .pp3, ab Werk aus). FerrumPix schreibt nie hinein und legt nie
    ''' eine an. Die Bearbeitung darin ("adjustments": Regler, Kurven, Masken) wird nicht ausgewertet,
    ''' und virtuelle Kopien ("foto.cr3.a1b2c3.rrdata", sechs Hexziffern vor der Endung) bleiben beim
    ''' Lesen aussen vor: gelesen wird nur die Datei des Originals.
    '''
    ''' MITWANDERN unabhaengig vom Schalter: Umbenennen, Verschieben, Kopieren und Loeschen eines
    ''' Bildes nehmen die Datei des Originals UND die virtuellen Kopien mit
    ''' (RawSidecarService.AccompanyMove und Geschwister, <see cref="BelongsTo"/>). Bewegt wird nur
    ''' die Datei, ihr Inhalt bleibt bytegleich.
    '''
    ''' DAS FORMAT, soweit es hier gebraucht wird (ein JSON-Objekt, unbekannte Felder werden
    ''' uebergangen):
    ''' - "rating": ganze Zahl, 0 heisst unbewertet; gezaehlt werden 1 bis 5.
    ''' - "flag": "pick" oder "reject", sonst fehlt das Feld oder steht auf null. Das
    '''   Sichtungsprogramm nimmt auch 1 und -1 an. Aeltere Dateien tragen die Markierung als
    '''   Stichwort "rr:pick" bzw. "rr:reject"; das gilt nur, wenn das Feld "flag" ganz fehlt.
    ''' - "tags": Liste von Texten mit Vorsilbe. "color:red" ist das Farbetikett (rot, gelb, gruen,
    '''   blau, lila; steht mehr als eines da, gilt das letzte), "user:Wort" ist ein von Hand
    '''   vergebenes Stichwort. Ohne Vorsilbe stehen dort die Schlagwoerter der automatischen
    '''   Bilderkennung des Entwicklers, "ai:" sind dieselben aus dem Sichtungsprogramm; beides
    '''   wird NICHT uebernommen, wie die eigenen KI-Stichwoerter von Handarbeit getrennt bleiben.
    ''' - "color": das Farbetikett als Wort im Wurzelobjekt, so schreibt es das Sichtungsprogramm.
    '''   Es gilt nur, wenn kein "color:"-Stichwort dasteht.
    ''' - "user:color:red" in "tags" ist ebenfalls ein Etikett und nie ein Stichwort: aeltere Fassungen
    '''   des Sichtungsprogramms haben das "color:red" des Entwicklers beim Speichern so umbenannt. Es
    '''   gilt erst, wenn weder "color:" noch das Feld "color" ein Etikett nennt.
    '''
    ''' DIE BESCHREIBENDEN FELDER (seit der Fassung, die eine Bibliothek mitbringt; aeltere Dateien
    ''' haben sie nicht, und leer fehlen sie auch in neuen): "title", "caption", "creator" und
    ''' "copyright" als Text, "location" als Objekt mit "sublocation", "city", "state", "country"
    ''' und "country_code", "gps" als Objekt mit "lat", "lon" und wahlweise "alt" (Zahlen, Grad).
    ''' Uebernommen werden sie wie die Angaben aus dem Katalog des Referenzprogramms
    ''' (ForeignCatalogService), als letzte Quelle und nur in Leeres:
    ''' - Titel, Beschreibung (aus "caption") und Urheber ueber <see cref="ReadDescription"/> und
    '''   RawSidecarService.TryImportDescriptionFromRrdata in die .fpxmp, nur bei RAW und PSD.
    ''' - Copyright, Koordinate, Ort ("city") und Land ("country") ueber <see cref="ReadImported"/>
    '''   beim Lesen der Aufnahmedaten (ExifService.ApplyImportedMetadata), fuer jedes Format.
    ''' "sublocation", "state", "country_code" und "alt" haben bei uns kein Feld und bleiben aussen
    ''' vor. Ein Feld mit falschem Typ oder eine Koordinate ausserhalb des Erdballs zaehlt wie ein
    ''' fehlendes; die uebrigen Felder gelten trotzdem.</summary>
    Public NotInheritable Class RrdataSidecarService

        Public Const Extension As String = ".rrdata"

        ''' <summary>Der gespeicherte Verlauf, den ein Ableger des Entwicklers daneben legt, je Original
        ''' und je virtueller Kopie ("foto.cr3.rrhistory"). Er wandert mit und wird nie gelesen.</summary>
        Private Const HistoryExtension As String = ".rrhistory"

        ''' <summary>Trifft beide Endungen bei einer Aufzaehlung; genau prueft <see cref="BelongsTo"/>.</summary>
        Public Const CompanionPattern As String = "*.rr*"

        ''' <summary>Groesser wird eine solche Datei nur durch eingebettete Bildflicken der Retusche;
        ''' was darueber liegt, ist keine Beistelldatei und wird nicht gelesen.</summary>
        Private Const MaxFileBytes As Long = 64L * 1024L * 1024L

        Private Const ColorPrefix As String = "color:"
        Private Const UserPrefix As String = "user:"
        Private Const LegacyPickTag As String = "rr:pick"
        Private Const LegacyRejectTag As String = "rr:reject"

        Private Shared ReadOnly ParseOptions As New JsonDocumentOptions With {
            .AllowTrailingCommas = True,
            .CommentHandling = JsonCommentHandling.Skip,
            .MaxDepth = 512
        }

        Private Sub New()
        End Sub

        ''' <summary>Der Pfad, unter dem die Datei des Originals laege: der volle Bildname mit
        ''' ".rrdata" dahinter.</summary>
        Public Shared Function PathFor(imagePath As String) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return ""
            Return imagePath & Extension
        End Function

        ''' <summary>Gehoert diese Datei zum Bild? Das ist die Datei des Originals ("foto.cr3.rrdata")
        ''' und jede virtuelle Kopie ("foto.cr3.a1b2c3.rrdata": ein Punkt und sechs Hexziffern
        ''' zwischen Bildname und Endung). Die Endung zaehlt klein geschrieben, wie der Entwickler sie
        ''' anlegt und wie die Ordnerauflistung sie sucht. Fuer die .rrhistory gilt dasselbe.</summary>
        Public Shared Function BelongsTo(filePath As String, imagePath As String) As Boolean
            If String.IsNullOrEmpty(filePath) OrElse String.IsNullOrWhiteSpace(imagePath) Then Return False
            Dim suffix = If(filePath.EndsWith(HistoryExtension, StringComparison.Ordinal), HistoryExtension, Extension)
            If Not filePath.EndsWith(suffix, StringComparison.Ordinal) Then Return False
            If filePath.Length < imagePath.Length + suffix.Length Then Return False
            If Not filePath.StartsWith(imagePath, PathIdentity.Comparison) Then Return False
            Dim middle = filePath.Substring(imagePath.Length, filePath.Length - imagePath.Length - suffix.Length)
            If middle.Length = 0 Then Return True
            Return middle.Length = 7 AndAlso middle(0) = "."c AndAlso middle.Skip(1).All(AddressOf Uri.IsHexDigit)
        End Function

        ''' <summary>Die Dateien aus <paramref name="folderFiles"/>, die zum Bild gehoeren
        ''' (<see cref="BelongsTo"/>), die des Originals zuerst.</summary>
        Public Shared Function ExistingFor(imagePath As String, folderFiles As IEnumerable(Of String)) As List(Of String)
            If folderFiles Is Nothing Then Return New List(Of String)()
            Return folderFiles.Where(Function(f) BelongsTo(f, imagePath)).
                OrderBy(Function(f) f.Length).ThenBy(Function(f) f, StringComparer.Ordinal).ToList()
        End Function

        ''' <summary>Die Bildnamen, zu denen eine Datei dieses Namens nach <see cref="BelongsTo"/>
        ''' gehoeren kann, als Schluessel fuer eine Ordnerliste: leer fuer alles ohne ".rrdata" oder
        ''' ".rrhistory" am Ende. Aus "foto.cr3.a1b2c3.rrdata" werden "foto.cr3.a1b2c3" und "foto.cr3".
        ''' Lieber ein Schluessel zu viel als einer zu wenig: entschieden wird danach mit BelongsTo.</summary>
        Public Shared Function ImageNamesFor(fileName As String) As List(Of String)
            Dim names As New List(Of String)(2)
            If String.IsNullOrEmpty(fileName) Then Return names
            Dim suffix = If(fileName.EndsWith(HistoryExtension, StringComparison.Ordinal), HistoryExtension, Extension)
            If Not fileName.EndsWith(suffix, StringComparison.Ordinal) OrElse fileName.Length <= suffix.Length Then Return names
            Dim body = fileName.Substring(0, fileName.Length - suffix.Length)
            names.Add(body)
            If body.Length > 7 AndAlso body(body.Length - 7) = "."c AndAlso
               body.Skip(body.Length - 6).All(AddressOf Uri.IsHexDigit) Then
                names.Add(body.Substring(0, body.Length - 7))
            End If
            Return names
        End Function

        ''' <summary>Der Name, den die Datei neben dem Bild unter seinem neuen Pfad traegt: der Teil
        ''' hinter dem alten Bildnamen (".rrdata" oder ".a1b2c3.rrdata") bleibt, wie er war.</summary>
        Public Shared Function RenamedFor(companionPath As String, imagePath As String, newImagePath As String) As String
            Return newImagePath & companionPath.Substring(imagePath.Length)
        End Function

        ''' <summary>Die Daten zur Datei, oder Nothing: Einstellung aus, keine Datei, nicht lesbar,
        ''' kein JSON-Objekt. Die Stufen eines Stichwortpfads ("Orte|Berlin") werden wie beim XMP-Weg
        ''' zur Ordnung der Stichwoerter, am Bild steht das Blatt.</summary>
        Public Shared Function Read(imagePath As String) As Pp3SidecarService.Pp3Data
            If Not Pp3SidecarService.IsEnabled Then Return Nothing
            Dim path = PathFor(imagePath)
            If String.IsNullOrEmpty(path) Then Return Nothing
            Try
                Dim info As New FileInfo(path)
                If Not info.Exists OrElse info.Length > MaxFileBytes Then Return Nothing
                Dim keywordPaths As New List(Of String)()
                Dim result = ParseCore(File.ReadAllText(path, System.Text.Encoding.UTF8), keywordPaths)
                If result Is Nothing Then Return Nothing
                For Each keywordPath In keywordPaths
                    LibraryService.Instance.LearnKeywordPath(keywordPath)
                Next
                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("Rrdata.Read", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Anteil fuer den Frische-Stempel der Beistelldateien, oder leer; leer auch bei
        ''' ausgeschalteter Einstellung, wie bei der .pp3. So aendert ein Umschalten den Stempel, und
        ''' Galerie und Katalogindex lesen die Datei neu ein. <see cref="FolderSidecarStamps"/> bildet
        ''' denselben Text aus seiner Auflistung.</summary>
        Public Shared Function StampFor(imagePath As String) As String
            If Not Pp3SidecarService.IsEnabled Then Return ""
            Dim path = PathFor(imagePath)
            Try
                If String.IsNullOrEmpty(path) OrElse Not File.Exists(path) Then Return ""
                Return File.GetLastWriteTime(path).ToString("o")
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Zerlegt den Text einer .rrdata. Nothing, wenn er kein JSON-Objekt ist.</summary>
        Public Shared Function Parse(text As String) As Pp3SidecarService.Pp3Data
            Return ParseCore(text, Nothing)
        End Function

        Private Shared Function ParseCore(text As String, keywordPaths As List(Of String)) As Pp3SidecarService.Pp3Data
            If String.IsNullOrWhiteSpace(text) Then Return Nothing
            Dim document As JsonDocument
            Try
                document = JsonDocument.Parse(text, ParseOptions)
            Catch ex As JsonException
                DiagnosticLogService.LogException("Rrdata.Parse", ex)
                Return Nothing
            End Try
            Using document
                Dim root = document.RootElement
                If root.ValueKind <> JsonValueKind.Object Then Return Nothing
                Dim result As New Pp3SidecarService.Pp3Data()

                Dim ratingElement As JsonElement
                If root.TryGetProperty("rating", ratingElement) AndAlso ratingElement.ValueKind = JsonValueKind.Number Then
                    Dim rating As Integer
                    ' 0 heisst unbewertet; das fuellt nichts.
                    If ratingElement.TryGetInt32(rating) AndAlso rating >= 1 AndAlso rating <= 5 Then result.Rating = rating
                End If

                Dim flagElement As JsonElement
                Dim hasFlagKey = root.TryGetProperty("flag", flagElement)
                If hasFlagKey Then result.PickState = PickFromFlag(flagElement)

                Dim tagLabel = ""
                Dim renamedLabel = ""
                Dim tagsElement As JsonElement
                If root.TryGetProperty("tags", tagsElement) AndAlso tagsElement.ValueKind = JsonValueKind.Array Then
                    For Each item In tagsElement.EnumerateArray()
                        If item.ValueKind <> JsonValueKind.String Then Continue For
                        Dim tag = If(item.GetString(), "").Trim()
                        If tag.Length = 0 Then Continue For
                        If tag.StartsWith(ColorPrefix, StringComparison.OrdinalIgnoreCase) Then
                            ' Das letzte Etikett gilt, wie beim Abgleich des Entwicklers nach XMP.
                            Dim mapped = XmpSidecarService.MapLabel(tag.Substring(ColorPrefix.Length))
                            If mapped.Length > 0 Then tagLabel = mapped
                        ElseIf tag.StartsWith(UserPrefix, StringComparison.OrdinalIgnoreCase) Then
                            Dim value = tag.Substring(UserPrefix.Length).Trim()
                            If value.StartsWith(ColorPrefix, StringComparison.OrdinalIgnoreCase) Then
                                Dim mapped = XmpSidecarService.MapLabel(value.Substring(ColorPrefix.Length))
                                If mapped.Length > 0 Then renamedLabel = mapped
                                Continue For
                            End If
                            Dim leaf = LibraryService.NormalizeKeyword(value)
                            If leaf.Length = 0 Then Continue For
                            If keywordPaths IsNot Nothing AndAlso value.IndexOf("|"c) >= 0 Then keywordPaths.Add(value)
                            If Not result.Keywords.Contains(leaf, StringComparer.OrdinalIgnoreCase) Then result.Keywords.Add(leaf)
                        ElseIf Not hasFlagKey AndAlso String.Equals(tag, LegacyPickTag, StringComparison.OrdinalIgnoreCase) Then
                            result.PickState = 1
                        ElseIf Not hasFlagKey AndAlso String.Equals(tag, LegacyRejectTag, StringComparison.OrdinalIgnoreCase) Then
                            result.PickState = -1
                        End If
                        ' Alles andere sind Schlagwoerter einer automatischen Bilderkennung.
                    Next
                End If

                If tagLabel.Length > 0 Then
                    result.ColorLabel = tagLabel
                Else
                    Dim colorElement As JsonElement
                    If root.TryGetProperty("color", colorElement) AndAlso colorElement.ValueKind = JsonValueKind.String Then
                        result.ColorLabel = XmpSidecarService.MapLabel(colorElement.GetString())
                    End If
                    If String.IsNullOrEmpty(result.ColorLabel) Then result.ColorLabel = renamedLabel
                End If
                Return result
            End Using
        End Function

        ''' <summary>Die beschreibenden Felder einer .rrdata (Titel und Co. sowie Copyright und Ort).</summary>
        Public NotInheritable Class DescriptiveFields
            ''' <summary>Titel, Beschreibung und Urheber; die uebrigen Felder bleiben leer.</summary>
            Public Property Description As New ImageDescription()
            ''' <summary>Copyright, Koordinate, Ort und Land, in derselben Form wie aus dem Katalog des
            ''' Referenzprogramms; ohne Aufnahmezeit.</summary>
            Public Property Imported As New ForeignCatalogService.ImportedMetadata()
        End Class

        ''' <summary>Zuletzt gelesene Felder je Datei, mit Aenderungszeit und Groesse der .rrdata. Der
        ''' Weg laeuft bei jedem Lesen der Aufnahmedaten mit, und eine .rrdata traegt die ganze
        ''' Bearbeitung samt Flicken; sie wird nur nach einer Aenderung neu zerlegt.</summary>
        Private Shared ReadOnly _descriptiveCache As New System.Collections.Concurrent.ConcurrentDictionary(Of String, (Stamp As String, Fields As DescriptiveFields))(PathIdentity.Comparer)
        Private Const DescriptiveCacheLimit As Integer = 4096

        ''' <summary>Titel, Beschreibung und Urheber aus der Datei des Originals, oder Nothing:
        ''' Einstellung aus, keine Datei, nicht lesbar oder keines der Felder belegt.</summary>
        Public Shared Function ReadDescription(imagePath As String) As ImageDescription
            Dim fields = ReadDescriptive(imagePath)
            If fields Is Nothing OrElse fields.Description.IsEmpty Then Return Nothing
            Return fields.Description
        End Function

        ''' <summary>Copyright, Koordinate, Ort und Land aus der Datei des Originals, oder Nothing wie
        ''' bei <see cref="ReadDescription"/>. Der Aufrufer veraendert das Ergebnis nicht: es ist der
        ''' gemerkte Stand.</summary>
        Public Shared Function ReadImported(imagePath As String) As ForeignCatalogService.ImportedMetadata
            Dim fields = ReadDescriptive(imagePath)
            If fields Is Nothing OrElse fields.Imported.IsEmpty Then Return Nothing
            Return fields.Imported
        End Function

        Private Shared Function ReadDescriptive(imagePath As String) As DescriptiveFields
            If Not Pp3SidecarService.IsEnabled Then Return Nothing
            Dim path = PathFor(imagePath)
            If String.IsNullOrEmpty(path) Then Return Nothing
            Try
                Dim info As New FileInfo(path)
                If Not info.Exists OrElse info.Length > MaxFileBytes Then Return Nothing
                Dim stamp = info.LastWriteTimeUtc.Ticks.ToString(Globalization.CultureInfo.InvariantCulture) & ":" &
                            info.Length.ToString(Globalization.CultureInfo.InvariantCulture)
                Dim cached As (Stamp As String, Fields As DescriptiveFields) = Nothing
                If _descriptiveCache.TryGetValue(path, cached) AndAlso cached.Stamp = stamp Then Return cached.Fields
                Dim fields = ParseDescriptive(File.ReadAllText(path, System.Text.Encoding.UTF8))
                If _descriptiveCache.Count >= DescriptiveCacheLimit Then _descriptiveCache.Clear()
                _descriptiveCache(path) = (stamp, fields)
                Return fields
            Catch ex As Exception
                DiagnosticLogService.LogException("Rrdata.ReadDescriptive", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Zerlegt die beschreibenden Felder aus dem Text einer .rrdata. Nothing, wenn er kein
        ''' JSON-Objekt ist; ohne belegte Felder ein leeres Ergebnis.</summary>
        Public Shared Function ParseDescriptive(text As String) As DescriptiveFields
            If String.IsNullOrWhiteSpace(text) Then Return Nothing
            Dim document As JsonDocument
            Try
                document = JsonDocument.Parse(text, ParseOptions)
            Catch ex As JsonException
                DiagnosticLogService.LogException("Rrdata.Parse", ex)
                Return Nothing
            End Try
            Using document
                Dim root = document.RootElement
                If root.ValueKind <> JsonValueKind.Object Then Return Nothing
                Dim result As New DescriptiveFields()
                Dim description = result.Description
                description.Title = ImageDescriptionService.NormalizeValue(ImageDescriptionField.Title, TextOf(root, "title"))
                description.Description = ImageDescriptionService.NormalizeValue(ImageDescriptionField.Description, TextOf(root, "caption"))
                description.Creator = ImageDescriptionService.NormalizeValue(ImageDescriptionField.Creator, TextOf(root, "creator"))

                Dim imported = result.Imported
                imported.Copyright = CopyrightService.NormalizeText(TextOf(root, "copyright"))
                Dim location As JsonElement
                If root.TryGetProperty("location", location) AndAlso location.ValueKind = JsonValueKind.Object Then
                    imported.City = TextOf(location, "city")
                    imported.Country = TextOf(location, "country")
                End If
                Dim gps As JsonElement
                If root.TryGetProperty("gps", gps) AndAlso gps.ValueKind = JsonValueKind.Object Then
                    Dim latitude = NumberOf(gps, "lat")
                    Dim longitude = NumberOf(gps, "lon")
                    If latitude.HasValue AndAlso longitude.HasValue AndAlso
                       Math.Abs(latitude.Value) <= 90 AndAlso Math.Abs(longitude.Value) <= 180 Then
                        imported.Latitude = latitude
                        imported.Longitude = longitude
                    End If
                End If
                Return result
            End Using
        End Function

        ''' <summary>Ein Textfeld, getrimmt; leer, wenn es fehlt oder kein Text ist.</summary>
        Private Shared Function TextOf(element As JsonElement, name As String) As String
            Dim value As JsonElement
            If Not element.TryGetProperty(name, value) OrElse value.ValueKind <> JsonValueKind.String Then Return ""
            Return If(value.GetString(), "").Trim()
        End Function

        ''' <summary>Ein Zahlenfeld, oder Nothing, wenn es fehlt, keine Zahl oder nicht endlich ist.</summary>
        Private Shared Function NumberOf(element As JsonElement, name As String) As Double?
            Dim value As JsonElement
            If Not element.TryGetProperty(name, value) OrElse value.ValueKind <> JsonValueKind.Number Then Return Nothing
            Dim number As Double
            If Not value.TryGetDouble(number) OrElse Double.IsNaN(number) OrElse Double.IsInfinity(number) Then Return Nothing
            Return number
        End Function

        ''' <summary>1 behalten, -1 verworfen, sonst Nothing.</summary>
        Private Shared Function PickFromFlag(element As JsonElement) As Integer?
            Select Case element.ValueKind
                Case JsonValueKind.String
                    Select Case If(element.GetString(), "").Trim().ToLowerInvariant()
                        Case "pick", "picked" : Return 1
                        Case "reject", "rejected" : Return -1
                        Case Else : Return Nothing
                    End Select
                Case JsonValueKind.Number
                    Dim number As Integer
                    If element.TryGetInt32(number) AndAlso (number = 1 OrElse number = -1) Then Return number
                    Return Nothing
                Case Else
                    Return Nothing
            End Select
        End Function

    End Class

End Namespace
