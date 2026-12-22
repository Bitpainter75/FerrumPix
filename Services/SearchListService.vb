Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text.Json

Namespace Services

    ''' Eine einzelne erweiterte Suchbedingung (Bilddaten/EXIF), z.B. "Breite > 1920". Mehrere
    ''' Bedingungen in SearchListEntry.Conditions werden per ConditionCombinator (AND/OR) verknüpft -
    ''' zusätzlich zu (nicht anstelle von) den bestehenden Basisfiltern Text/Favorit/Bewertung,
    ''' die weiterhin immer per AND angewendet werden.
    Public Class SearchCondition
        Implements System.ComponentModel.INotifyPropertyChanged

        Public Event PropertyChanged As System.ComponentModel.PropertyChangedEventHandler Implements System.ComponentModel.INotifyPropertyChanged.PropertyChanged

        Public Property Field As String = "Width"

        Private _operator As String = ">"
        ''' <summary>Meldet sich, damit der Dialog das Wertfeld bei "leer" und "nicht leer"
        ''' ausblenden kann (<see cref="NeedsValue"/>).</summary>
        Public Property [Operator] As String
            Get
                Return _operator
            End Get
            Set(value As String)
                If String.Equals(_operator, value, StringComparison.Ordinal) Then Return
                _operator = value
                RaiseEvent PropertyChanged(Me, New System.ComponentModel.PropertyChangedEventArgs(NameOf([Operator])))
                RaiseEvent PropertyChanged(Me, New System.ComponentModel.PropertyChangedEventArgs(NameOf(NeedsValue)))
            End Set
        End Property

        Public Property Value As String = ""

        ''' <summary>"leer" und "nicht leer" fragen nur, OB ein Wert da ist; sie brauchen keinen.</summary>
        Public Const IsEmptyOperator As String = "IsEmpty"
        Public Const IsNotEmptyOperator As String = "IsNotEmpty"

        <System.Text.Json.Serialization.JsonIgnore>
        Public ReadOnly Property NeedsValue As Boolean
            Get
                Return Not IsPresenceOperator(_operator)
            End Get
        End Property

        Public Shared Function IsPresenceOperator(op As String) As Boolean
            Return String.Equals(op, IsEmptyOperator, StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(op, IsNotEmptyOperator, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>"Person" und "Place" stehen bewusst in derselben Liste wie Kamera und ISO, statt
        ''' einen eigenen Filterzustand daneben zu bekommen. Nur so lassen sie sich mit allem anderen
        ''' VERUNDEN - "diese Person, an diesem Ort, mit diesem Stichwort, fuenf Sterne" ist genau
        ''' eine Suchliste mit vier Bedingungen und kein Sonderweg.
        '''
        ''' UNTERSCHIED ZU DEN UEBRIGEN: Ort steht als Text in ImageMeta und wird wie Kamera
        ''' verglichen. Person NICHT - die Zuordnung liegt in eigenen Tabellen, weil ein Bild mehrere
        ''' Personen traegt. Der Vergleich laeuft deshalb ueber eine vorab geholte Zuordnung
        ''' (siehe GalleryViewModel.MatchesCondition), nicht ueber ein Feld in der Zeile.
        '''
        ''' Titel bis Quellenangabe sind die beschreibenden Felder der Datei (IPTC/XMP), Copyright
        ''' der Urheberrechtshinweis; alle als Text im Katalog wie der Ort.</summary>
        Public Shared ReadOnly ValidFields As String() = {"Width", "Height", "Camera", "Iso", "Aperture", "FocalLength", "DateTaken", "Person", "Place",
                                                           "Title", "Headline", "Description", "Creator", "Credit", "Copyright"}
        Public Shared ReadOnly ValidOperators As String() = {">", "<", ">=", "<=", "=", "Contains", IsEmptyOperator, IsNotEmptyOperator}

        ''' <summary>Der Anzeigetext zu einem Feldnamen.
        '''
        ''' Der NAME bleibt, wie er ist: er steht in jeder gespeicherten Suche auf der Platte und in
        ''' jedem Select Case. Uebersetzt wird allein, was im Auswahlfeld steht - sonst passte der
        ''' Vergleich nach dem ersten Sprachwechsel nicht mehr. Unbekanntes kommt unveraendert
        ''' zurueck, damit eine aeltere Suche mit einem Feld, das es nicht mehr gibt, wenigstens
        ''' lesbar bleibt.</summary>
        Public Shared Function FieldLabel(field As String) As String
            Select Case If(field, "").Trim()
                Case "Width" : Return LocalizationService.T("Bildbreite")
                Case "Height" : Return LocalizationService.T("Bildhöhe")
                Case "Camera" : Return LocalizationService.T("Kamera")
                Case "Iso" : Return "ISO"
                Case "Aperture" : Return LocalizationService.T("Blende")
                Case "FocalLength" : Return LocalizationService.T("Brennweite")
                Case "DateTaken" : Return LocalizationService.T("Aufnahmedatum")
                Case "Person" : Return LocalizationService.T("Person")
                Case "Place" : Return LocalizationService.T("Ort")
                Case "Title" : Return LocalizationService.T("Titel")
                Case "Headline" : Return LocalizationService.T("Überschrift")
                Case "Description" : Return LocalizationService.T("Beschreibung")
                Case "Creator" : Return LocalizationService.T("Urheber")
                Case "Credit" : Return LocalizationService.T("Quellenangabe")
                Case "Copyright" : Return LocalizationService.T("Copyright")
                Case Else : Return If(field, "")
            End Select
        End Function

        ''' <summary>Der Anzeigetext zu einem Vergleich. Die Worte ("enthält", "ist leer", "ist
        ''' nicht leer") gehoeren uebersetzt; die Zeichen sprechen fuer sich.</summary>
        Public Shared Function OperatorLabel(op As String) As String
            Select Case If(op, "").Trim()
                Case "Contains" : Return LocalizationService.T("enthält")
                Case IsEmptyOperator : Return LocalizationService.T("ist leer")
                Case IsNotEmptyOperator : Return LocalizationService.T("ist nicht leer")
            End Select
            Return If(op, "")
        End Function
    End Class

    Public Class SearchListEntry
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        ''' "Local" (Dateisystem-Scan), "Immich" oder "Nextcloud" (jeweils Server-Suche). Die Quelle
        ''' wird NICHT im Dialog gewaehlt, sondern ergibt sich aus dem Bereich, in dem "Neue Suche"
        ''' angeklickt wurde - siehe NormalizeSource.
        Public Property Source As String = "Local"
        Public Property TextQuery As String = ""
        Public Property RootFolder As String = ""
        Public Property IncludeSubfolders As Boolean = True
        Public Property FavoriteMode As String = "Any"
        Public Property RatingMin As Integer = -1
        Public Property Ratings As New List(Of Integer)()
        ''' <summary>Markierungen (1 behalten, -1 verworfen); leer heisst egal.</summary>
        Public Property PickStates As New List(Of Integer)()
        ''' <summary>Etiketten als Hex-Wert der Palette; leer heisst egal.</summary>
        Public Property ColorLabels As New List(Of String)()
        Public Property Results As New List(Of String)()
        Public Property Conditions As New List(Of SearchCondition)()
        Public Property ConditionCombinator As String = "AND"
    End Class

    Public NotInheritable Class SearchListService
        Private Sub New()
        End Sub

        ''' <summary>Bringt eine Quellenangabe auf einen der drei bekannten Werte. Alles Unbekannte
        ''' wird zu "Local": eine Suche, deren Quelle keiner kennt, waere sonst nicht ausfuehrbar.</summary>
        Public Shared Function NormalizeSource(value As String) As String
            If String.Equals(value, "Immich", StringComparison.OrdinalIgnoreCase) Then Return "Immich"
            If String.Equals(value, "Nextcloud", StringComparison.OrdinalIgnoreCase) Then Return "Nextcloud"
            Return "Local"
        End Function

        ''' <summary>Im Datenordner (AppFolders.SearchListsPath); bis zum Umzug beim Start von
        ''' 0.9.92 lag die Datei bei den Einstellungen.</summary>
        Private Shared ReadOnly Property SearchListsPath As String
            Get
                Return AppFolders.SearchListsPath
            End Get
        End Property

        Private Shared ReadOnly JsonOptions As New JsonSerializerOptions With {.WriteIndented = True}

        Public Shared Function Load() As List(Of SearchListEntry)
            JsonStoreService.RemoveStaleTemps(SearchListsPath, "SearchLists")
            SyncLock _saveLock
                ' Der Stempel VOR dem Lesen: schreibt ein anderer Prozess dazwischen, faellt es auf.
                Dim stamp = CurrentFileStamp()
                Dim entries As List(Of SearchListEntry) = Nothing
                Dim text As String = Nothing
                Dim wasRead = TryLoad(entries, text)
                _baseText = If(wasRead, text, Nothing)
                _baseStamp = stamp
                ' Nicht gelesen heisst: die Ansicht kennt den Bestand nicht. Das naechste Speichern
                ' muss die Datei dann erst lesen, sonst ersetzt die fast leere Liste alle Suchlisten.
                _diskDiffers = Not wasRead
                Return entries
            End SyncLock
        End Function

        ' ZWEI FENSTER, EINE DATEI. Die Galerie haelt die ganze Liste im Speicher und schreibt sie
        ' ganz. Hat inzwischen ein anderer Prozess geschrieben, werden deshalb nur die eigenen
        ' Aenderungen seit dem letzten eigenen Stand (_baseText) in die Datei eingetragen, je Suchliste
        ' nach ihrer Kennung. Solange niemand sonst geschrieben hat, wird die Datei nicht gelesen:
        ' waehrend einer Suche kommt ein Schreibvorgang nach dem anderen.
        Private Shared ReadOnly _saveLock As New Object()
        ''' <summary>Der letzte eigene Stand (gelesen oder geschrieben) als JSON; Nothing, wenn es
        ''' keinen gibt.</summary>
        Private Shared _baseText As String
        Private Shared _baseStamp As String
        ''' <summary>Die Datei traegt seit dem letzten Zusammenfuehren etwas, das dieser Prozess nicht
        ''' im Speicher hat. Dann wird immer zusammengefuehrt.</summary>
        Private Shared _diskDiffers As Boolean

        Private Shared Function CurrentFileStamp() As String
            Try
                Dim info As New FileInfo(SearchListsPath)
                If Not info.Exists Then Return ""
                Return info.LastWriteTimeUtc.Ticks.ToString(Globalization.CultureInfo.InvariantCulture) & "@" &
                       info.Length.ToString(Globalization.CultureInfo.InvariantCulture)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Stand der Datei mit den eigenen Aenderungen seit <paramref name="base"/>. Was
        ''' dieser Prozess nicht angefasst hat, gilt wie in der Datei, auch wenn es dort fehlt oder
        ''' hinzugekommen ist.</summary>
        Friend Shared Function MergeWithDisk(own As List(Of SearchListEntry), base As List(Of SearchListEntry),
                                             disk As List(Of SearchListEntry)) As List(Of SearchListEntry)
            Dim find = Function(list As List(Of SearchListEntry), id As String) list.FirstOrDefault(
                Function(e) String.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
            Dim result As New List(Of SearchListEntry)()
            For Each entry In own
                Dim before = find(base, entry.Id)
                Dim untouched = before IsNot Nothing AndAlso
                                String.Equals(JsonSerializer.Serialize(before), JsonSerializer.Serialize(entry), StringComparison.Ordinal)
                Dim current = If(untouched, find(disk, entry.Id), entry)
                If current IsNot Nothing Then result.Add(current)
            Next
            For Each entry In disk
                If find(own, entry.Id) Is Nothing AndAlso find(base, entry.Id) Is Nothing Then result.Add(entry)
            Next
            Return result
        End Function

        ''' <summary>
        ''' Liest die Suchlisten und sagt, OB das gelungen ist. Siehe FavoritesService.TryLoad:
        ''' nach einem misslungenen Lesen darf nicht zurueckgeschrieben werden, sonst ersetzt die
        ''' naechste Aenderung den gesamten Bestand.
        '''
        ''' Liefert immer eine benutzbare Liste, aber False, wenn die Datei da war und nicht
        ''' gelesen werden konnte. Eine fehlende Datei ist KEIN Fehler.
        ''' </summary>
        Private Shared Function TryLoad(ByRef entries As List(Of SearchListEntry), ByRef text As String) As Boolean
            entries = New List(Of SearchListEntry)()
            text = Nothing
            Try
                If Not File.Exists(SearchListsPath) Then Return True
                text = File.ReadAllText(SearchListsPath)
                entries = Normalize(JsonSerializer.Deserialize(Of List(Of SearchListEntry))(text))
                Return True
            Catch ex As JsonException
                SetAsideFileNotices.Record(SetAsideFileKind.SearchLists, JsonStoreService.BackupUnreadable(SearchListsPath, "SearchLists"))
                entries = New List(Of SearchListEntry)()
                Return False
            Catch ex As Exception
                DiagnosticLogService.LogException("SearchLists.Load", ex)
                entries = New List(Of SearchListEntry)()
                Return False
            End Try
        End Function

        ''' <summary>Schreibt die Liste. False, wenn nichts geschrieben wurde; die alte Datei steht
        ''' dann unveraendert (JsonStoreService.WriteAtomic). Hat ein anderer Prozess die Datei
        ''' geaendert, kommen nur die eigenen Aenderungen hinein (<see cref="MergeWithDisk"/>).</summary>
        Public Shared Function Save(searchLists As IEnumerable(Of SearchListEntry)) As Boolean
            Dim own = Normalize(searchLists?.ToList())
            Dim ownText = JsonSerializer.Serialize(own, JsonOptions)
            SyncLock _saveLock
                Using JsonStoreService.LockAcrossProcesses(SearchListsPath, "SearchLists")
                    Dim text = ownText
                    If File.Exists(SearchListsPath) AndAlso (_diskDiffers OrElse CurrentFileStamp() <> _baseStamp) Then
                        Dim disk As List(Of SearchListEntry) = Nothing
                        Dim diskText As String = Nothing
                        If TryLoad(disk, diskText) Then
                            Dim base = If(_baseText Is Nothing, New List(Of SearchListEntry)(),
                                          Normalize(JsonSerializer.Deserialize(Of List(Of SearchListEntry))(_baseText)))
                            text = JsonSerializer.Serialize(MergeWithDisk(own, base, disk), JsonOptions)
                        ElseIf File.Exists(SearchListsPath) Then
                            ' Gerade nicht lesbar und nicht beiseitegelegt: stehen lassen. Was ein
                            ' anderer Prozess hineingeschrieben hat, waere sonst weg.
                            Return False
                        End If
                    End If
                    If Not JsonStoreService.WriteAtomic(SearchListsPath, text, "SearchLists") Then Return False
                    _diskDiffers = Not String.Equals(text, ownText, StringComparison.Ordinal)
                    _baseText = ownText
                    _baseStamp = CurrentFileStamp()
                    Return True
                End Using
            End SyncLock
        End Function

        Public Shared Function Normalize(value As List(Of SearchListEntry)) As List(Of SearchListEntry)
            Dim result As New List(Of SearchListEntry)()
            For Each item In If(value, New List(Of SearchListEntry)())
                If item Is Nothing Then Continue For
                Dim name = If(item.Name, "").Trim()
                If String.IsNullOrWhiteSpace(name) Then name = If(item.TextQuery, "").Trim()
                If String.IsNullOrWhiteSpace(name) Then name = "Suchliste"

                result.Add(New SearchListEntry With {
                    .Id = If(String.IsNullOrWhiteSpace(item.Id), Guid.NewGuid().ToString("N"), item.Id),
                    .Name = name,
                    .Source = NormalizeSource(item.Source),
                    .TextQuery = If(item.TextQuery, "").Trim(),
                    .RootFolder = If(item.RootFolder, "").Trim(),
                    .IncludeSubfolders = item.IncludeSubfolders,
                    .FavoriteMode = AppSettingsService.NormalizeSearchFavoriteMode(item.FavoriteMode),
                    .RatingMin = Math.Max(-1, Math.Min(5, item.RatingMin)),
                    .Ratings = If(item.Ratings, New List(Of Integer)()).
                        Select(Function(r) Math.Max(0, Math.Min(5, r))).
                        Distinct().
                        OrderBy(Function(r) r).
                        ToList(),
                    .PickStates = If(item.PickStates, New List(Of Integer)()).
                        Where(Function(p) p = 1 OrElse p = -1).Distinct().OrderBy(Function(p) p).ToList(),
                    .ColorLabels = If(item.ColorLabels, New List(Of String)()).
                        Where(Function(c) Not String.IsNullOrWhiteSpace(c)).
                        Select(Function(c) c.Trim().ToUpperInvariant()).Distinct().ToList(),
                    .Results = NormalizeResults(item.Results),
                    .Conditions = NormalizeConditions(item.Conditions),
                    .ConditionCombinator = If(String.Equals(item.ConditionCombinator, "OR", StringComparison.OrdinalIgnoreCase), "OR", "AND")
                })
            Next
            Return result
        End Function

        ''' <summary>Die gemerkten Treffer einer Suchliste.
        '''
        ''' WAS IM PAPIERKORB LIEGT, BLEIBT AUCH NICHT GEMERKT. Die Trefferliste steht auf der
        ''' Platte, und was dort einmal steht, kommt bei jedem Oeffnen wieder - der Suchlauf selbst
        ''' findet es laengst nicht mehr, und die Datei EXISTIERT ja, faellt also durch keine
        ''' Pruefung auf verwaiste Eintraege. Hier und nicht erst beim Anzeigen: Normalize ist der
        ''' Weg, den Laden UND Speichern nehmen, also raeumt ein einziges Speichern die Altlast
        ''' dauerhaft weg. Dasselbe fuer die Systemordner von NAS und Betriebssystem ("@eaDir",
        ''' "#snapshot", siehe FileOperationPolicy.IsSystemFolderName).</summary>
        Private Shared Function NormalizeResults(value As List(Of String)) As List(Of String)
            Return If(value, New List(Of String)()).
                Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                Where(Function(p) Not FileOperationPolicy.IsTrashOrSystemFolder(p)).
                Distinct(StringComparer.OrdinalIgnoreCase).
                ToList()
        End Function

        Private Shared Function NormalizeConditions(value As List(Of SearchCondition)) As List(Of SearchCondition)
            Dim result As New List(Of SearchCondition)()
            For Each item In If(value, New List(Of SearchCondition)())
                If item Is Nothing Then Continue For
                If Not SearchCondition.ValidFields.Contains(item.Field, StringComparer.OrdinalIgnoreCase) Then Continue For
                If Not SearchCondition.ValidOperators.Contains(item.Operator, StringComparer.OrdinalIgnoreCase) Then Continue For
                ' "leer" und "nicht leer" brauchen keinen Wert; alle anderen ohne Wert sind
                ' unvollstaendig und fallen weg.
                If String.IsNullOrWhiteSpace(item.Value) AndAlso Not SearchCondition.IsPresenceOperator(item.Operator) Then Continue For
                result.Add(New SearchCondition With {
                    .Field = item.Field,
                    .Operator = item.Operator,
                    .Value = If(SearchCondition.IsPresenceOperator(item.Operator), "", If(item.Value, "").Trim())
                })
            Next
            Return result
        End Function
    End Class

End Namespace
