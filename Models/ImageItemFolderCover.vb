Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Services

Namespace Models

    ' Das Titelbild einer Ordnerkachel (Einstellung, ab Werk aus).
    '
    ' ZWEI STUFEN. Zuerst wird das Bild GESUCHT (FolderCoverService), auf einem eigenen Faden, ein
    ' Ordner nach dem anderen: haengt dabei ein Netzlaufwerk, steht nur die Suche und kein Lader. Erst
    ' mit dem gefundenen Bild geht die Kachel in dieselbe sichtbare Warteschlange wie die Bilder. Dort
    ' kommen Bilder zuerst dran, und es laedt hoechstens ein Ordner zugleich (TakeViewportItemLocked).
    '
    ' Das Bitmap liegt im selben Feld wie bei einem Bild und zaehlt zur selben Speichergrenze. Gesucht
    ' und geladen wird nur fuer aufgebaute Kacheln, nie auf Vorrat.
    Partial Public Class ImageItem

        ''' Laenger darf eine Suche dauern, bevor daneben eine zweite anfaengt.
        Private Const HungCoverSearchMilliseconds As Long = 3000
        Private Const MaxHungCoverSearches As Integer = 2

        Private Shared _folderCoversEnabled As Boolean = False

        ' Alles Folgende unter _thumbnailQueueLock.
        Private Shared ReadOnly _coverSearchQueue As New List(Of ImageItem)()
        Private Shared _coverSearchRun As Integer = 0
        ''' Beginn der laufenden Suche, 0 ohne.
        Private Shared _coverSearchStartedAt As Long = 0
        Private Shared _hungCoverSearches As Integer = 0
        Private Shared _isLoadingFolderCover As Boolean = False
        Private _folderCover As FolderCover = Nothing
        Private _folderCoverSearched As Boolean = False

        ''' <summary>Zeigen Ordnerkacheln ein Titelbild? Gesetzt von der Galerie, die danach die
        ''' gezeigten Ordner anfragt oder ihre Bilder freigibt.</summary>
        Public Shared Property FolderCoversEnabled As Boolean
            Get
                Return Volatile.Read(_folderCoversEnabled)
            End Get
            Set(value As Boolean)
                Volatile.Write(_folderCoversEnabled, value)
            End Set
        End Property

        ''' <summary>Der Weg nach oben, Ordner vom Server und nicht erreichbare behalten ihr Symbol.</summary>
        Private ReadOnly Property CanShowFolderCover As Boolean
            Get
                Return FolderCoversEnabled AndAlso IsFolder AndAlso Not IsParentFolderEntry AndAlso Not IsOffline AndAlso
                       Not String.IsNullOrEmpty(_filePath) AndAlso Not _filePath.Contains("://", StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Der Pfad des gefundenen Titelbildes oder Nothing.</summary>
        Public ReadOnly Property FolderCoverPath As String
            Get
                SyncLock _thumbnailQueueLock
                    Return _folderCover?.Path
                End SyncLock
            End Get
        End Property

        ''' <summary>Fragt das Titelbild an, wenn eine Kachel diesen Ordner gerade zeigt.</summary>
        Public Sub RequestFolderCover()
            If Not CanShowFolderCover Then Return
            SyncLock _thumbnailQueueLock
                If _realizedTileCount = 0 Then Return
                If _folderCover IsNot Nothing Then QueueThumbnail(ViewportThumbnailPriority)
                If Not _folderCoverSearched Then EnqueueCoverSearchLocked()
            End SyncLock
        End Sub

        ''' <summary>Der Inhalt des Ordners kann sich geaendert haben: neu suchen, das gezeigte Bild
        ''' bleibt stehen, solange dasselbe herauskommt.</summary>
        Public Sub RecheckFolderCover()
            If Not CanShowFolderCover Then Return
            SyncLock _thumbnailQueueLock
                _folderCoverSearched = False
            End SyncLock
            RequestFolderCover()
        End Sub

        Private Sub EnqueueCoverSearchLocked()
            _coverSearchQueue.Remove(Me)
            _coverSearchQueue.Add(Me)
            If _coverSearchStartedAt <> 0 Then
                If Environment.TickCount64 - _coverSearchStartedAt < HungCoverSearchMilliseconds OrElse
                   _hungCoverSearches >= MaxHungCoverSearches Then Return
                _hungCoverSearches += 1
            End If
            _coverSearchRun += 1
            _coverSearchStartedAt = Math.Max(1, Environment.TickCount64)
            Dim run = _coverSearchRun
            Task.Run(Sub() RunCoverSearch(run))
        End Sub

        Private Shared Sub RunCoverSearch(run As Integer)
            While True
                Dim item As ImageItem = Nothing
                Dim generation As Integer = 0
                SyncLock _thumbnailQueueLock
                    If run <> _coverSearchRun Then
                        ' Hing zu lange, eine andere Suche hat uebernommen.
                        _hungCoverSearches -= 1
                        Return
                    End If
                    ' Das zuletzt Gezeigte zuerst; was nicht mehr gezeigt wird, faellt weg.
                    While _coverSearchQueue.Count > 0 AndAlso item Is Nothing
                        Dim candidate = _coverSearchQueue(_coverSearchQueue.Count - 1)
                        _coverSearchQueue.RemoveAt(_coverSearchQueue.Count - 1)
                        If candidate._realizedTileCount > 0 AndAlso candidate.CanShowFolderCover Then item = candidate
                    End While
                    If item Is Nothing Then
                        _coverSearchStartedAt = 0
                        Return
                    End If
                    _coverSearchStartedAt = Math.Max(1, Environment.TickCount64)
                    generation = item._thumbnailGeneration
                End SyncLock
                item.SearchFolderCover(generation)
            End While
        End Sub

        Private Sub SearchFolderCover(generation As Integer)
            Dim wanted As Func(Of Boolean) = Function() IsFolderCoverWanted(generation)
            Dim found As FolderCover = Nothing
            Try
                found = FolderCoverService.Find(_filePath, FolderNode.ShowHiddenFolders, wanted)
            Catch ex As Exception
                DiagnosticLogService.LogException("FolderCover.Search", ex)
            End Try
            If wanted() Then ApplyFolderCover(found, generation)
        End Sub

        Private Function IsFolderCoverWanted(generation As Integer) As Boolean
            Return FolderCoversEnabled AndAlso Volatile.Read(_realizedTileCount) > 0 AndAlso
                   Volatile.Read(_thumbnailGeneration) = generation
        End Function

        Private Sub ApplyFolderCover(found As FolderCover, generation As Integer)
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return
                _folderCoverSearched = True
                If found IsNot Nothing Then
                    If Not found.IsSameAs(_folderCover) Then
                        _folderCover = found
                        If Not _inViewportQueue Then
                            ' Einen laufenden Ladevorgang abmelden. Das alte Bild bleibt stehen, bis das
                            ' neue da ist.
                            _thumbnailGeneration += 1
                            _isThumbnailLoading = False
                            _thumbState = 0
                        End If
                    End If
                    QueueThumbnail(ViewportThumbnailPriority)
                    Return
                End If
            End SyncLock
            ShowFolderIconOnly(Nothing, generation)
        End Sub

        ''' <summary>Der Ordner zeigt wieder sein Symbol: nichts gefunden, oder das Titelbild laesst
        ''' sich nicht lesen. <paramref name="unreadable"/> bleibt vermerkt, damit es erst wieder
        ''' versucht wird, wenn sich etwas aendert.</summary>
        Private Sub ShowFolderIconOnly(unreadable As FolderCover, generation As Integer)
            Dim bmp As Bitmap = Nothing
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return
                bmp = DetachThumbnailLocked()
                _folderCover = unreadable
                _folderCoverSearched = True
                If unreadable IsNot Nothing Then _thumbState = 2
            End SyncLock
            DisposeAfterNotify(bmp)
        End Sub

        ''' Erst melden, dann freigeben (siehe DisposeEvictedThumbnails).
        Private Sub DisposeAfterNotify(bmp As Bitmap)
            If bmp Is Nothing Then Return
            Dispatcher.UIThread.Post(Sub()
                                         RaisePropertyChanged(NameOf(Thumbnail))
                                         bmp.Dispose()
                                     End Sub, ThumbnailReadyPriority)
        End Sub

        ''' <summary>Vergisst, was gesucht und gefunden wurde. Aus DetachThumbnailLocked.</summary>
        Private Sub ForgetFolderCoverLocked()
            _coverSearchQueue.Remove(Me)
            _folderCover = Nothing
            _folderCoverSearched = False
        End Sub

        ''' <summary>Eine Kachel zeigt den Ordner nicht mehr: noch nicht Begonnenes faellt aus beiden
        ''' Schlangen. Ein fertiges Bild bleibt bis zur gewoehnlichen Verdraengung.</summary>
        Private Sub CancelFolderCoverLocked()
            _coverSearchQueue.Remove(Me)
            If Not _inViewportQueue Then Return
            _viewportQueue.Remove(Me)
            _inViewportQueue = False
            _thumbState = 0
        End Sub

        ''' <summary>Nimmt das naechste Element aus der sichtbaren Schlange: das zuletzt angefragte
        ''' Bild, erst ohne Bilder einen Ordner und davon nur einen zugleich. Nothing, wenn nichts
        ''' ansteht. Unter _thumbnailQueueLock.</summary>
        Private Shared Function TakeViewportItemLocked() As ImageItem
            Dim index = _viewportQueue.FindLastIndex(Function(i) Not i.IsFolder)
            If index < 0 Then
                If _viewportQueue.Count = 0 OrElse _isLoadingFolderCover Then Return Nothing
                index = _viewportQueue.Count - 1
                _isLoadingFolderCover = True
            End If
            Dim item = _viewportQueue(index)
            _viewportQueue.RemoveAt(index)
            Return item
        End Function

        Private Async Function LoadFolderCoverAsync(generation As Integer) As Task
            Dim cover As FolderCover
            SyncLock _thumbnailQueueLock
                If _thumbnailGeneration <> generation Then Return
                cover = _folderCover
            End SyncLock
            If cover Is Nothing OrElse Not FolderCoversEnabled OrElse OfflineVolumes.IsUnreachable(cover.Path) Then
                SetThumbStateAfterLoad(0, generation)
                Return
            End If

            Dim bmp As Bitmap = Nothing
            Dim isGone = False
            Dim isAborted = False
            Dim wanted As Func(Of Boolean) = Function()
                                                 If IsFolderCoverWanted(generation) Then Return True
                                                 isAborted = True
                                                 Return False
                                             End Function
            Try
                Dim info As New FileInfo(cover.Path)
                If info.Exists Then
                    bmp = LoadFolderCoverBitmap(info, wanted)
                Else
                    isGone = True
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("FolderCover.Load", ex)
            End Try

            If bmp Is Nothing Then
                If isGone OrElse isAborted Then
                    ' Das Bild ist weg, oder die Kachel ist weggerollt. Zeigt sie den Ordner noch oder
                    ' schon wieder, geht es von vorn los.
                    SyncLock _thumbnailQueueLock
                        If _thumbnailGeneration <> generation Then Return
                        _thumbState = 0
                        If isGone Then
                            _folderCover = Nothing
                            _folderCoverSearched = False
                        End If
                    End SyncLock
                    RequestFolderCover()
                Else
                    ShowFolderIconOnly(cover, generation)
                End If
                Return
            End If

            Dim replaced As Bitmap = Nothing
            If Not CommitThumbnail(bmp, generation, replaced) Then
                bmp.Dispose()
                Return
            End If
            Await NotifyThumbnailReadyAsync()
            If Not Object.ReferenceEquals(replaced, bmp) Then replaced?.Dispose()
        End Function

        ''' <summary>Dieselbe Kachel wie die des Bildes selbst: aus dem Kachelspeicher, sonst das
        ''' eingebettete Vorschaubild der Datei, sonst neu gerechnet und abgelegt.</summary>
        Private Shared Function LoadFolderCoverBitmap(info As FileInfo, isStillWanted As Func(Of Boolean)) As Bitmap
            Dim isExact = False
            Dim bmp = ThumbnailCacheService.LoadCached(info.FullName, info.LastWriteTime, info.Length, False, isExact)
            If bmp Is Nothing Then bmp = ThumbnailCacheService.TryLoadEmbeddedPreview(info.FullName)
            If bmp Is Nothing AndAlso isStillWanted() Then
                bmp = ThumbnailCacheService.CreateOrUpdate(info.FullName, info.LastWriteTime, info.Length, isStillWanted:=isStillWanted)
            End If
            Return bmp
        End Function

    End Class

End Namespace
