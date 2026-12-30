Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Der Filter "Letzter Import": alle Dateien, die der juengste Import neu angelegt hat, ueber alle
    ' Zielordner hinweg. Steht im Filtermenue, wirkt aber wie Stichwort, Person und Ort: er oeffnet
    ' eine Trefferliste (ApplyButtonFilters), und das Aufheben kehrt an den Ausgangspunkt zurueck.
    ' Was zum Import gehoert, steht im Katalog (LibraryServiceImports.vb); derselbe Bestand liegt
    ' hinter dem Suchbegriff import:last (SearchVocabulary).
    '
    ' Der Umfangsknopf gilt fuer ihn NICHT: eine Karte verteilt sich auf viele Tagesordner, und
    ' gefragt ist der ganze Lauf. Gemerkt wird er nicht, beim naechsten Start ist er aus.
    '
    ' Oeffnet sich die Liste nach einem Import von selbst, legt sie die uebrigen Filter so lange
    ' beiseite (FilterSnapshot); von Hand gewaehlt wirkt sie mit ihnen zusammen.

    Partial Public Class GalleryViewModel

        Private _lastImportFilter As Boolean

        ''' <summary>Der festgehaltene Import, wie ihn das Filtermenue beim Oeffnen vorfand, samt der
        ''' Zahl der Bilder, die es davon noch gibt (-1, solange im Hintergrund gezaehlt wird).</summary>
        Private _lastImportRun As ImportRunRecord
        Private _lastImportCount As Integer = -1
        Private _lastImportCountRun As Integer

        Private _setFilterImportCommand As ICommand

        Public ReadOnly Property SetFilterImportCommand As ICommand
            Get
                If _setFilterImportCommand Is Nothing Then
                    _setFilterImportCommand = ReactiveCommand.Create(Of String)(
                        Sub(v) SetLastImportFilter(String.Equals(v, "Last", StringComparison.Ordinal)))
                End If
                Return _setFilterImportCommand
            End Get
        End Property

        Public ReadOnly Property IsFilterImportAll As Boolean
            Get
                Return Not _lastImportFilter
            End Get
        End Property

        Public ReadOnly Property IsFilterImportLast As Boolean
            Get
                Return _lastImportFilter
            End Get
        End Property

        ''' <summary>Gibt es einen festgehaltenen Import, und steht die Galerie im lokalen Bestand? Auf
        ''' Immich und Nextcloud legt der Import nichts ab.</summary>
        Public ReadOnly Property CanFilterLastImport As Boolean
            Get
                Return _lastImportRun IsNot Nothing AndAlso String.Equals(ActiveFilterSource(), "Local", StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Datum und Zahl der Bilder unter dem Eintrag. Leer ohne Import.</summary>
        Public ReadOnly Property LastImportText As String
            Get
                If _lastImportRun Is Nothing Then Return ""
                Dim moment = LocalizationService.FormatDateTime(_lastImportRun.ImportedAt)
                If _lastImportCount < 0 Then Return moment
                Return String.Format(CultureInfo.CurrentCulture, LocalizationService.T("{0}, {1} Bilder"), moment, _lastImportCount.ToString("N0"))
            End Get
        End Property

        Public ReadOnly Property HasLastImportText As Boolean
            Get
                Return _lastImportRun IsNot Nothing
            End Get
        End Property

        ''' <summary>Liest den Stand fuer das Filtermenue, beim Oeffnen. Die Zahl kommt aus dem
        ''' Hintergrund nach: sie fragt jede Datei auf der Platte.</summary>
        Public Sub RefreshLastImportState()
            _lastImportRun = LibraryService.Instance.GetLastImport()
            _lastImportCount = -1
            _lastImportCountRun += 1
            RaiseLastImportState()
            If _lastImportRun Is Nothing Then Return
            Dim countRun = _lastImportCountRun
            Dim files = _lastImportRun.Files
            Dim ignored = Task.Run(
                Sub()
                    Try
                        Dim count = files.Where(AddressOf IsShownImportFile).Count()
                        Dispatcher.UIThread.Post(Sub()
                                                     If countRun <> _lastImportCountRun Then Return
                                                     _lastImportCount = count
                                                     Me.RaisePropertyChanged(NameOf(LastImportText))
                                                 End Sub)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Gallery.LastImportCount", ex)
                    End Try
                End Sub)
        End Sub

        Private Sub RaiseLastImportState()
            For Each name In {NameOf(IsFilterImportAll), NameOf(IsFilterImportLast), NameOf(CanFilterLastImport),
                              NameOf(LastImportText), NameOf(HasLastImportText),
                              NameOf(HasActiveFilter), NameOf(FilterLabel)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        Public Sub SetLastImportFilter(value As Boolean)
            If _lastImportFilter = value Then Return
            If value Then
                If _lastImportRun Is Nothing Then RefreshLastImportState()
                If Not CanFilterLastImport Then Return
                RememberFilterOrigin()
                LeaveFavoritesForHitList()
            ElseIf _filtersBeforeImport IsNot Nothing Then
                RestoreFiltersBeforeImport()
                Return
            End If
            _lastImportFilter = value
            RaiseLastImportState()
            ApplyButtonFilters()
        End Sub

        ''' <summary>Vom Favoriten-Tab in den Ordner-Tab, ohne eine Auswahl zu verlieren.
        '''
        ''' Stichwort, Person und Ort sieben im Favoriten-Tab nur die Liste, die dort steht. Der letzte
        ''' Import ist aber immer der ganze Lauf und braucht die Trefferliste. Der Setter von SidebarTab
        ''' naehme dabei jede Auswahl samt Sternen und Etiketten mit; Quelle ist hier wie dort der
        ''' lokale Bestand, sie gilt also weiter.</summary>
        Private Sub LeaveFavoritesForHitList()
            If Not IsFavoritesTab Then Return
            SelectedFavoriteNode = Nothing
            _sidebarTab = "Folders"
            _favoriteButtonFilterPaths = Nothing
            RefreshFilterListsForCurrentSource()
            RaiseSidebarTabProperties()
        End Sub

        ''' <summary>Alles, was die gezeigten Bilder einschraenkt: die Filterleiste, Stichwort,
        ''' Person, Ort und das Suchfeld. Neu angelegt schraenkt es nichts ein.</summary>
        Private NotInheritable Class FilterSnapshot
            Public Property Favorite As String = "All"
            Public Property Ratings As New List(Of Integer)()
            Public Property FileType As String = "All"
            Public Property ColorLabels As New List(Of String)()
            Public Property Rejected As String = "Show"
            Public Property Edited As String = "All"
            Public Property Shots As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            Public Property DateFrom As DateTimeOffset?
            Public Property DateTo As DateTimeOffset?
            Public Property SearchText As String = ""
            Public Property Tags As New List(Of String)()
            Public Property NextcloudTagIds As New List(Of String)()
            Public Property People As New List(Of String)()
            Public Property NextcloudPersonIds As New List(Of String)()
            Public Property Places As New List(Of String)()
            Public Property NextcloudPlaceIds As New List(Of String)()
            ''' <summary>Der Reiter, zu dessen Quelle Stichwort, Person und Ort gehoeren.</summary>
            Public Property Tab As String = "Folders"

            Public ReadOnly Property HasLists As Boolean
                Get
                    Return Tags.Count > 0 OrElse People.Count > 0 OrElse Places.Count > 0
                End Get
            End Property
        End Class

        ''' <summary>Die Filter von vor dem Import, solange dessen Liste von selbst offen ist; sonst
        ''' Nothing.</summary>
        Private _filtersBeforeImport As FilterSnapshot

        Private Function CurrentFilters() As FilterSnapshot
            Return New FilterSnapshot With {
                .Favorite = _filterFavorite, .Ratings = _filterRatings.ToList(), .FileType = _filterFileType,
                .ColorLabels = _filterColorLabels.ToList(), .Rejected = _filterRejected, .Edited = _filterEdited,
                .Shots = _shotFilters.ToDictionary(Function(g) g.Key, Function(g) g.Value.ToList(), StringComparer.Ordinal),
                .DateFrom = _filterDateFrom, .DateTo = _filterDateTo, .SearchText = If(_searchText, ""),
                .Tags = _activeTagFilters.ToList(), .NextcloudTagIds = _activeNextcloudTagIds.ToList(),
                .People = _activePersonFilters.ToList(), .NextcloudPersonIds = _activeNextcloudPersonIds.ToList(),
                .Places = _activePlaceFilters.ToList(), .NextcloudPlaceIds = _activeNextcloudPlaceIds.ToList(),
                .Tab = _sidebarTab}
        End Function

        ''' <summary>Die Filter, die nach dem Aufheben der Liste gelten und die gespeichert werden,
        ''' auch wenn die Anwendung bei offener Liste endet. Je Gruppe gewinnt, was in der Liste
        ''' gewaehlt wurde; wo dort nichts gewaehlt ist, gilt der Stand von vor dem Import. Ohne ihn
        ''' sind es die gezeigten.</summary>
        Private Function LastingFilters() As FilterSnapshot
            Dim result = CurrentFilters()
            Dim before = _filtersBeforeImport
            If before Is Nothing Then Return result
            If result.Favorite = "All" Then result.Favorite = before.Favorite
            If result.Ratings.Count = 0 Then result.Ratings = before.Ratings
            If result.FileType = "All" Then result.FileType = before.FileType
            If result.ColorLabels.Count = 0 Then result.ColorLabels = before.ColorLabels
            If result.Rejected = "Show" Then result.Rejected = before.Rejected
            If result.Edited = "All" Then result.Edited = before.Edited
            For Each group In before.Shots
                If result.Shots(group.Key).Count = 0 Then result.Shots(group.Key) = group.Value
            Next
            If Not result.DateFrom.HasValue AndAlso Not result.DateTo.HasValue Then
                result.DateFrom = before.DateFrom
                result.DateTo = before.DateTo
            End If
            If String.IsNullOrWhiteSpace(result.SearchText) Then result.SearchText = before.SearchText
            ' In der Liste gewaehlte Stichwoerter, Personen und Orte gehoeren zum lokalen Bestand; mit
            ' denen eines Servers lassen sie sich nicht schneiden.
            If result.HasLists AndAlso before.Tab <> result.Tab Then Return result
            If result.Tags.Count = 0 Then
                result.Tags = before.Tags
                result.NextcloudTagIds = before.NextcloudTagIds
            End If
            If result.People.Count = 0 Then
                result.People = before.People
                result.NextcloudPersonIds = before.NextcloudPersonIds
            End If
            If result.Places.Count = 0 Then
                result.Places = before.Places
                result.NextcloudPlaceIds = before.NextcloudPlaceIds
            End If
            result.Tab = before.Tab
            Return result
        End Function

        ''' <summary>Setzt nur die Filterleiste, ohne die Liste neu zu sieben und ohne zu speichern.
        ''' Der Aufrufer meldet danach mit <see cref="RaiseFilterBarState"/>.</summary>
        Private Sub SetFilterBar(filters As FilterSnapshot)
            _filterFavorite = filters.Favorite
            _filterRatings.Clear()
            _filterRatings.UnionWith(filters.Ratings)
            _filterFileType = filters.FileType
            _filterColorLabels.Clear()
            _filterColorLabels.UnionWith(filters.ColorLabels)
            _filterRejected = filters.Rejected
            _filterEdited = filters.Edited
            For Each group In _shotFilters
                Dim keys As List(Of String) = Nothing
                group.Value.Clear()
                If filters.Shots.TryGetValue(group.Key, keys) Then group.Value.UnionWith(keys)
            Next
            RefreshShotFilterOptions()
            _filterDateFrom = filters.DateFrom
            _filterDateTo = filters.DateTo
            For Each name In {NameOf(FilterDateFrom), NameOf(FilterDateTo), NameOf(IsFilterDateAll)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        ''' <summary>"Letzter Import" ist aufgehoben, nachdem er sich von selbst geoeffnet hatte: die
        ''' Galerie steht wieder wie vor dem Import, samt Filtern und Suchtext. Was in der Liste
        ''' gewaehlt wurde, gilt weiter (<see cref="LastingFilters"/>).</summary>
        Private Sub RestoreFiltersBeforeImport()
            Dim filters = LastingFilters()
            Dim node = _nodeBeforeTagFilter
            Dim originFolder = If(_folderBeforeTagFilter, "")
            _filtersBeforeImport = Nothing
            _lastImportFilter = False

            Dim favorite = node IsNot Nothing AndAlso node.IsFavoriteNode AndAlso filters.Tab = "Favorites"
            If favorite OrElse Not (filters.HasLists OrElse IsCatalogText(filters, originFolder)) Then
                ' Zuerst an den Ausgangspunkt: das Oeffnen eines Knotens raeumt alle Filter ab.
                _catalogTextQuery = ""
                RaiseLastImportState()
                ReturnToFilterOrigin()
                ShowFilterBar(filters)
                If favorite AndAlso filters.HasLists Then SetFilterLists(filters)
                If filters.SearchText.Length > 0 Then SearchText = filters.SearchText
                If favorite AndAlso filters.HasLists Then ApplyButtonFilters() Else FilterAndSort()
                Return
            End If

            ' Stichwort, Person, Ort oder eine Katalogsuche: wieder deren Trefferliste, der gemerkte
            ' Ausgangspunkt bleibt.
            ShowFilterBar(filters)
            If Not String.Equals(_sidebarTab, filters.Tab, StringComparison.Ordinal) Then
                _sidebarTab = filters.Tab
                RaiseSidebarTabProperties()
            End If
            _searchText = filters.SearchText
            Me.RaisePropertyChanged(NameOf(SearchText))
            _catalogTextQuery = If(IsCatalogText(filters, originFolder), filters.SearchText.Trim(), "")
            SetFilterLists(filters)
            RaiseLastImportState()
            ApplyButtonFilters()
        End Sub

        ''' <summary>Lief oder liefe der Suchtext als Suche im ganzen Katalog statt als Sieb der
        ''' offenen Liste?</summary>
        Private Function IsCatalogText(filters As FilterSnapshot, originFolder As String) As Boolean
            Return _catalogFilterScope AndAlso filters.Tab = "Folders" AndAlso originFolder.Length > 0 AndAlso
                   filters.SearchText.Trim().Length > 0
        End Function

        Private Sub ShowFilterBar(filters As FilterSnapshot)
            SetFilterBar(filters)
            RaiseFilterBarState()
            SaveGalleryFilters()
            SaveFileBrowserSettings()
        End Sub

        Private Sub SetFilterLists(filters As FilterSnapshot)
            _activeTagFilters = filters.Tags.ToList()
            _activeNextcloudTagIds = filters.NextcloudTagIds.ToList()
            _activePersonFilters = filters.People.ToList()
            _activeNextcloudPersonIds = filters.NextcloudPersonIds.ToList()
            _activePlaceFilters = filters.Places.ToList()
            _activeNextcloudPlaceIds = filters.NextcloudPlaceIds.ToList()
            ' Eine Person findet ApplyButtonFilters nur, wenn sie in der Liste des Menues steht.
            RefreshFilterListsForCurrentSource()
        End Sub

        ''' <summary>Nach einem Import: der ganze Lauf als Trefferliste. Was vorher gesucht oder
        ''' gefiltert war, ist so lange aufgehoben, sonst fehlte ein Teil des Imports; aufheben fuehrt
        ''' dorthin zurueck, wo die Galerie vor dem Import stand, samt diesen Filtern
        ''' (<see cref="RestoreFiltersBeforeImport"/>).</summary>
        ''' <param name="fallbackFolder">Wohin das Aufheben fuehrt, wenn vorher kein Ordner offen war;
        ''' sonst bliebe die Liste ohne Rueckweg stehen.</param>
        Private Sub ShowLastImportAfterRun(fallbackFolder As String)
            RememberFilterOrigin()
            Dim originFolder = _folderBeforeTagFilter
            Dim originNode = _nodeBeforeTagFilter
            ' Steht noch die Liste des vorigen Imports, zaehlt der Stand vor diesem weiter.
            Dim before = LastingFilters()
            If before.Tab = "Favorites" Then
                If IsFavoritesTab AndAlso IsShowingFavorite(SelectedFavoriteNode) Then
                    originNode = SelectedFavoriteNode
                    originFolder = ""
                ElseIf IsFavoritesTab Then
                    before.Tab = "Folders"
                End If
            End If
            _filtersBeforeImport = Nothing
            If originNode Is Nothing AndAlso String.IsNullOrEmpty(originFolder) Then originFolder = fallbackFolder
            SelectedFavoriteNode = Nothing
            SidebarTab = "Folders"
            ClearButtonFiltersSilently(scopeChanged:=False)
            SetFilterBar(New FilterSnapshot())
            RaiseFilterBarState()
            _folderBeforeTagFilter = originFolder
            _nodeBeforeTagFilter = originNode
            _lastImportFilter = True
            ' Vor dem naechsten Speichern: gemerkt bleibt der Stand von vor dem Import.
            _filtersBeforeImport = before
            SaveGalleryFilters()
            SaveFileBrowserSettings()
            RefreshLastImportState()
            ApplyButtonFilters()
        End Sub

        ''' <summary>Zeigt die Galerie gerade diesen Favoriten, oder ist sie von ihm aus schon
        ''' weitergegangen?</summary>
        Private Function IsShowingFavorite(node As VirtualNavigationNode) As Boolean
            If node Is Nothing Then Return False
            If _isVirtualFolder Then Return Not node.IsFolderFavorite
            Return node.IsFolderFavorite AndAlso PathIdentity.AreSame(If(node.RootFolder, ""), If(_currentFolder, ""))
        End Function

        ''' <summary>Gehoert diese Datei des Imports in die Trefferliste? Dieselben Fragen wie im
        ''' Katalogdurchlauf (EnumerateCatalogSearchMetasLazy). Nur im Hintergrund rufen.</summary>
        Private Shared Function IsShownImportFile(filePath As String) As Boolean
            If Not MediaFileTypes.Displayable.Contains(Path.GetExtension(filePath).ToLowerInvariant()) Then Return False
            If FileOperationPolicy.IsTrashOrSystemFolder(filePath) OrElse FileOperationPolicy.IsInDataFolder(filePath) Then Return False
            If Not FolderNode.ShowHiddenFolders AndAlso FileOperationPolicy.IsInHiddenFolderOnDisk(filePath) Then Return False
            Return ExistsOrUnreachable(filePath)
        End Function

        ''' <summary>Die Bilder des letzten Imports fuer einen Suchlauf ueber den Katalog, geschnitten
        ''' mit Stichwort, Person und Ort des Knotens.</summary>
        Private Shared Function LastImportSource(node As VirtualNavigationNode, token As CancellationToken) As IEnumerable(Of LibraryImageMeta)
            Dim imported = EnumerateLastImportMetas(False, token)
            If node.TagQueries.Count = 0 AndAlso node.PersonQueries.Count = 0 AndAlso node.PlaceQueries.Count = 0 Then Return imported
            ' Erst den ganzen Lauf durchgehen, dann schneiden: dabei bekommt jede noch nicht
            ' eingelesene Datei ihre Katalogzeile, sonst fehlten ihre Stichwoerter im Schnitt.
            Dim importedPaths As New HashSet(Of String)(imported.Select(Function(m) LibraryService.PathKey(m.FilePath)), StringComparer.Ordinal)
            Dim narrowed = NarrowSearchMetas(node)
            If narrowed Is Nothing Then Return EnumerateLastImportMetas(False, token)
            Return narrowed.Where(Function(m) importedPaths.Contains(LibraryService.PathKey(m.FilePath)))
        End Function

        ''' <summary>Je Datei des letzten Imports ihre Katalogzeile. Eine gerade eingelesene Datei hat
        ''' noch keine; sie wird hier gelesen und bekommt sie, damit Sterne, Datum und Kamera gleich
        ''' nach dem Import stimmen. Liegt sie auf einem fehlenden Laufwerk, bleibt es bei einer leeren
        ''' Zeile.</summary>
        ''' <param name="onlyUncatalogued">Nur die Dateien ohne Katalogzeile, fuer einen Lauf, der die
        ''' uebrigen schon aus dem Katalog hat (<c>import:last</c> im Suchtext).</param>
        Private Shared Iterator Function EnumerateLastImportMetas(onlyUncatalogued As Boolean, token As CancellationToken) As IEnumerable(Of LibraryImageMeta)
            Dim run = LibraryService.Instance.GetLastImport()
            If run Is Nothing OrElse run.Files.Count = 0 Then Return
            Dim known = LibraryService.Instance.GetMetaForPaths(run.Files)
            For Each folderGroup In run.Files.GroupBy(Function(p) If(Path.GetDirectoryName(p), ""), StringComparer.Ordinal)
                Dim spellings As Dictionary(Of String, String) = Nothing
                For Each stored In folderGroup
                    token.ThrowIfCancellationRequested()
                    Dim meta As LibraryImageMeta = Nothing
                    If known.TryGetValue(stored, meta) Then
                        If Not onlyUncatalogued Then Yield meta
                        Continue For
                    End If
                    If Not IsShownImportFile(stored) Then Continue For
                    If OfflineVolumes.IsUnreachable(stored) OrElse Not File.Exists(stored) Then
                        Yield New LibraryImageMeta With {.FilePath = stored, .Tags = New List(Of String)()}
                        Continue For
                    End If
                    If spellings Is Nothing Then spellings = SpellingsIn(folderGroup.Key)
                    Dim onDisk As String = Nothing
                    If Not spellings.TryGetValue(stored, onDisk) Then onDisk = stored
                    Yield ReadIntoCatalog(onDisk)
                Next
            Next
        End Function

        ''' <summary>Katalogform zu Schreibweise auf der Platte, je Datei eines Ordners. Nur unter
        ''' Windows gebraucht: das Einlesen kann eine Begleitdatei neben das Bild legen, und die
        ''' truege sonst den gross geschriebenen Namen des Katalogs.</summary>
        Private Shared Function SpellingsIn(folderPath As String) As Dictionary(Of String, String)
            Dim result As New Dictionary(Of String, String)(StringComparer.Ordinal)
            If Not PathIdentity.IgnoresCase Then Return result
            Try
                For Each file In Directory.EnumerateFiles(folderPath)
                    result(LibraryService.PathKey(file)) = file
                Next
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("Gallery.ImportSpellings", ex)
            End Try
            Return result
        End Function

        ''' <summary>Liest eine Datei in den Katalog ein und gibt ihre Zeile zurueck. Laesst sie sich
        ''' nicht lesen, kommt eine Zeile nur mit den Dateidaten.</summary>
        Private Shared Function ReadIntoCatalog(filePath As String) As LibraryImageMeta
            Dim meta As New LibraryImageMeta With {.FilePath = filePath, .Tags = New List(Of String)()}
            Try
                Dim info As New FileInfo(filePath)
                meta.FileCreatedAt = info.CreationTime.ToString("o")
                meta.ScannedSourceModifiedAt = info.LastWriteTime.ToString("o")
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                ' Dann ohne Datum, wie jeder andere Treffer ohne Katalogzeile.
            End Try
            ResolveMissingMetaFields(meta)
            Dim stored As LibraryImageMeta = Nothing
            If LibraryService.Instance.GetMetaForPaths({filePath}).TryGetValue(filePath, stored) Then Return stored
            Return meta
        End Function

    End Class

End Namespace
