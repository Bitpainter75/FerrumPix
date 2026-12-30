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

        ''' <summary>Nach einem Import in mehrere Ordner: der ganze Lauf als Trefferliste. Was vorher
        ''' gesucht oder gewaehlt war, faellt weg, sonst fehlte ein Teil des Imports; aufheben fuehrt
        ''' dorthin zurueck, wo die Galerie vor dem Import stand.</summary>
        Private Sub ShowLastImportAfterRun()
            RememberFilterOrigin()
            Dim originFolder = _folderBeforeTagFilter
            Dim originNode = _nodeBeforeTagFilter
            SelectedFavoriteNode = Nothing
            SidebarTab = "Folders"
            ClearButtonFiltersSilently(scopeChanged:=False)
            _folderBeforeTagFilter = originFolder
            _nodeBeforeTagFilter = originNode
            _lastImportFilter = True
            RefreshLastImportState()
            ApplyButtonFilters()
        End Sub

        ''' <summary>Hat der Lauf NEUE Dateien in mehr als einen Ordner gelegt? Eine RAW und ihr JPEG
        ''' im selben Ordner zaehlen einmal, schon Vorhandenes gar nicht.</summary>
        Friend Shared Function SpansSeveralFolders(newFiles As IEnumerable(Of String)) As Boolean
            Return If(newFiles, Enumerable.Empty(Of String)()).
                Select(Function(p) If(Path.GetDirectoryName(p), "")).
                Distinct(PathIdentity.Comparer).Skip(1).Any()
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
