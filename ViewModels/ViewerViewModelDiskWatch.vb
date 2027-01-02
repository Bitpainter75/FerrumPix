Option Strict On
Option Explicit On

Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports ReactiveUI

' Der Betrachter folgt der Platte. Seine Liste entsteht beim Oeffnen (aus der Galerie oder aus dem
' Ordner des Bildes); vorher blieb sie danach stehen, und ein Bild, das ein anderes Programm in den
' Ordner legte oder ueberschrieb, erschien erst nach dem Umweg ueber die Galerie.
'
' DREI WEGE, nach der Herkunft der Liste:
'  - Selbst gelesen (Start mit einer Datei, Oeffnen ohne Liste): der Beobachter unten meldet jede
'    Namensaenderung im Ordner, und die Liste wird neu gelesen (_listFolder).
'  - Aus der Galerie, und zwar genau die Liste ihrer Ansicht eines Ordners: die Galerie gleicht nach
'    einer Meldung ihres eigenen Beobachters ab und reicht danach ihre neue Liste herueber
'    (FollowGalleryList). So gelten ihre Reihenfolge und ihre Filter auch fuer neue Dateien.
'  - Jede andere Liste (Suche, Sammlung, Karte, Auswahl): nur Loeschen und Umbenennen werden
'    nachgezogen, eine neue Datei kommt nicht hinein, denn es gibt keine Regel, wo sie hingehoerte.
'    Server-Sitzungen bleiben ganz aussen vor.
' Ein Verwerfen wirkt auf eine Liste der zweiten Art sofort, wenn die Galerie Verworfene ausblendet
' (FollowRejectedMark).
' Loeschen und Umbenennen zieht der Betrachter in jedem Fall sofort selbst nach; der neu gelesene
' oder herueberreichte Stand findet das gezeigte Bild dann schon unter seinem neuen Namen.
'
' DAS GEZEIGTE BILD wird neu geladen, wenn seine Datei ueberschrieben wird: erst wenn Groesse und
' Aenderungszeit eine Weile stehen (ein Export schreibt in mehreren Schritten), und das alte Bild
' bleibt dabei stehen, bis das neue fertig ist. Scheitert der Decode trotzdem (die Datei war doch
' noch nicht ganz geschrieben), bleibt das alte Bild und es wird spaeter noch einmal versucht.
'
' Beobachtet wird nur der Ordner des gezeigten Bildes, ohne Unterordner, und nur solange der
' Betrachter zu sehen ist. Scharfgestellt wird im Hintergrund wie in der Galerie (SetupWatcher):
' auf einer Netzfreigabe stand der Anzeigefaden sonst im Plattenzugriff. Geschrieben wird nichts.
Namespace ViewModels

    Partial Public Class ViewerViewModel

        ''' <summary>Wie lange Groesse und Aenderungszeit einer ueberschriebenen Datei stehen muessen,
        ''' bevor sie neu geladen wird.</summary>
        Friend Shared DiskSettleMs As Integer = 400
        ''' <summary>Wie lange nach der letzten Namensaenderung im Ordner gewartet wird, bevor er neu
        ''' gelesen wird: ein Kopiervorgang meldet viele Dateien kurz hintereinander.</summary>
        Friend Shared DiskListDelayMs As Integer = 250
        ''' <summary>So lange wartet das Neuladen hoechstens darauf, dass eine Datei fertig geschrieben ist.</summary>
        Private Const DiskSettleLimitMs As Integer = 15000
        ''' <summary>So oft wird ein gescheitertes Neuladen nach einer Aenderung wiederholt.</summary>
        Private Const DiskReloadRetryLimit As Integer = 3

        ''' <summary>Der Ordner, den der Betrachter selbst gelesen hat, sonst leer.</summary>
        Private _listFolder As String = ""
        ''' <summary>Stammt die Liste aus der Ansicht eines Ordners in der Galerie?</summary>
        Private _listFollowsGallery As Boolean

        Private _diskWatcher As DiskWatcher
        Private _diskWatchFolder As String = ""
        Private _diskWatchGeneration As Integer
        ''' <summary>Ab Werk an: ohne Anwendungsrahmen (Pruefstand) ist der Betrachter immer zu sehen.
        ''' Der Rahmen meldet den Wechsel ueber <see cref="SetViewActive"/>.</summary>
        Private _diskWatchViewActive As Boolean = True

        Private _diskListToken As Integer
        Private _diskReloadToken As Integer
        Private _diskReloadRetries As Integer
        ''' <summary>Der Lade-Token eines Neuladens nach einer Aenderung auf der Platte; nur bei ihm
        ''' bleibt das alte Bild stehen. -1: keins.</summary>
        Private _keepShownLoadToken As Integer = -1

        ''' <summary>Stand der Datei, aus dem das gezeigte Bild dekodiert wurde.</summary>
        Private _shownStampPath As String = ""
        Private _shownStampWriteUtc As DateTime = DateTime.MinValue
        Private _shownStampLength As Long = -1

        ''' <summary>Ein Beobachter mit der Nummer des Auftrags, fuer den er entstand: Meldungen eines
        ''' abgeloesten Beobachters werden verworfen, auch wenn sie noch unterwegs sind.</summary>
        Private NotInheritable Class DiskWatcher
            Inherits FileSystemWatcher
            Public ReadOnly Generation As Integer
            Public Sub New(folder As String, generation As Integer)
                MyBase.New(folder)
                Me.Generation = generation
            End Sub
        End Class

        ''' <summary>Steht der Beobachter fuer den Ordner des gezeigten Bildes? Fuer den Pruefstand.</summary>
        Friend ReadOnly Property IsDiskWatchReady As Boolean
            Get
                Return _diskWatcher IsNot Nothing AndAlso
                       String.Equals(_diskWatcher.Path, _diskWatchFolder, PathIdentity.Comparison)
            End Get
        End Property

        ''' <summary>Sichtbar oder nicht (aus <see cref="SetViewActive"/>). Unsichtbar geht der
        ''' Beobachter; beim Wiederkommen wird nachgeholt, was in der Zwischenzeit geschah.</summary>
        Private Sub SetDiskWatchViewActive(active As Boolean)
            Dim wasActive = _diskWatchViewActive
            _diskWatchViewActive = active
            If Not active Then
                StopDiskWatch()
                ' Wartende Auftraege verfallen; beim Wiederkommen wird ohnehin nachgeholt.
                Interlocked.Increment(_diskListToken)
                Interlocked.Increment(_diskReloadToken)
                ' Wer zurueckkommt, kommt ueber OpenImage mit einer neuen Liste; bis dahin kann die
                ' Galerie in einem anderen Ordner stehen, und ihr Abgleich gehoert nicht hierher.
                _listFollowsGallery = False
                Return
            End If
            If wasActive Then Return
            EnsureDiskWatch()
            If _listFolder.Length > 0 Then ScheduleDiskListRescan()
            If _currentImage IsNot Nothing AndAlso Not _isBitmapLoading Then ScheduleDiskReload()
        End Sub

        ''' <summary>Merkt sich, woher die Liste kommt. Aus OpenImage, LoadFolderContext und der
        ''' Server-Sitzung; <paramref name="folder"/> nur fuer eine selbst gelesene Liste.</summary>
        Private Sub NoteListOrigin(folder As String, followsGallery As Boolean)
            _listFolder = If(folder, "")
            _listFollowsGallery = followsGallery
            Interlocked.Increment(_diskListToken)
        End Sub

        ''' <summary>Ist diese Liste genau die der Galerie, und folgt die Galerie dabei einem Ordner?</summary>
        Private Function MatchesGalleryList(paths As List(Of String)) As Boolean
            Dim galleryPaths = _mainVm?.Gallery?.ViewerListFollowingDisk()
            If galleryPaths Is Nothing OrElse paths Is Nothing Then Return False
            If galleryPaths.SequenceEqual(paths, PathIdentity.Comparer) Then Return True
            ' Im Betrachter Verworfenes steht hier schon nicht mehr in der Liste, in der Galerie aber
            ' bis zu ihrem naechsten Filterlauf (Rueckweg aus dem Editor).
            Dim hidden = _mainVm.Gallery.RejectedEntriesToHide()
            Return hidden.Count > 0 AndAlso
                   galleryPaths.Where(Function(p) Not hidden.Contains(p)).
                       SequenceEqual(paths.Where(Function(p) Not hidden.Contains(p)), PathIdentity.Comparer)
        End Function

        ' --- Der Beobachter ---------------------------------------------------------------------

        ''' <summary>Der Ordner, der beobachtet werden soll, oder leer.</summary>
        Private Function DiskWatchTarget() As String
            If Not _diskWatchViewActive OrElse _isImmichSession Then Return ""
            Dim path = _currentImagePath
            If String.IsNullOrEmpty(path) OrElse path.Contains("://", StringComparison.Ordinal) OrElse
               Not IO.Path.IsPathRooted(path) Then Return ""
            Return If(IO.Path.GetDirectoryName(path), "")
        End Function

        ''' <summary>Haengt den Beobachter auf den Ordner des gezeigten Bildes, wenn er dort nicht
        ''' schon steht. Gerufen bei jedem Laden eines Bildes; kostet nichts, wenn der Ordner bleibt.</summary>
        Private Sub EnsureDiskWatch()
            Dim folder = DiskWatchTarget()
            If String.Equals(folder, _diskWatchFolder, PathIdentity.Comparison) Then Return
            StopDiskWatch()
            _diskWatchFolder = folder
            If folder.Length = 0 Then Return
            Dim generation = _diskWatchGeneration
            Task.Run(
                Sub()
                    Dim created As DiskWatcher = Nothing
                    Try
                        If Not Directory.Exists(folder) Then Return
                        created = New DiskWatcher(folder, generation) With {
                            .NotifyFilter = NotifyFilters.FileName Or NotifyFilters.LastWrite Or NotifyFilters.Size,
                            .IncludeSubdirectories = False
                        }
                        AddHandler created.Created, AddressOf OnDiskEntryChanged
                        AddHandler created.Deleted, AddressOf OnDiskEntryChanged
                        AddHandler created.Changed, AddressOf OnDiskEntryChanged
                        AddHandler created.Renamed, AddressOf OnDiskEntryRenamed
                        AddHandler created.Error, AddressOf OnDiskWatchError
                        created.EnableRaisingEvents = True
                    Catch ex As Exception
                        ' Scheitert typischerweise am inotify-Limit unter Linux. Der Betrachter
                        ' funktioniert dann wie vorher, ohne der Platte zu folgen.
                        DiagnosticLogService.LogException("Viewer.DiskWatch", ex)
                        If created IsNot Nothing Then DisposeDiskWatcher(created)
                        Return
                    End Try
                    Dim ready = created
                    Dispatcher.UIThread.Post(
                        Sub()
                            If ready.Generation <> _diskWatchGeneration Then
                                DisposeDiskWatcher(ready)
                                Return
                            End If
                            _diskWatcher = ready
                        End Sub)
                End Sub)
        End Sub

        ''' <summary>Stellt den Beobachter ab; ein noch entstehender wird beim Eintreffen verworfen.</summary>
        Private Sub StopDiskWatch()
            Interlocked.Increment(_diskWatchGeneration)
            _diskWatchFolder = ""
            Dim old = _diskWatcher
            _diskWatcher = Nothing
            If old IsNot Nothing Then DisposeDiskWatcher(old)
        End Sub

        Private Sub DisposeDiskWatcher(watcher As DiskWatcher)
            Try
                watcher.EnableRaisingEvents = False
                RemoveHandler watcher.Created, AddressOf OnDiskEntryChanged
                RemoveHandler watcher.Deleted, AddressOf OnDiskEntryChanged
                RemoveHandler watcher.Changed, AddressOf OnDiskEntryChanged
                RemoveHandler watcher.Renamed, AddressOf OnDiskEntryRenamed
                RemoveHandler watcher.Error, AddressOf OnDiskWatchError
                watcher.Dispose()
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.DiskWatchDispose", ex)
            End Try
        End Sub

        ''' <summary>Gilt die Meldung noch? Laeuft auf dem Faden des Beobachters.</summary>
        Private Function IsCurrentDiskWatcher(sender As Object) As Boolean
            Dim watcher = TryCast(sender, DiskWatcher)
            Return watcher IsNot Nothing AndAlso watcher.Generation = Volatile.Read(_diskWatchGeneration)
        End Function

        Private Sub OnDiskEntryChanged(sender As Object, e As FileSystemEventArgs)
            ' Faden des Beobachters: nur weiterreichen.
            If e Is Nothing OrElse Not IsCurrentDiskWatcher(sender) Then Return
            Dim kind = e.ChangeType
            Dim fullPath = e.FullPath
            Dispatcher.UIThread.Post(
                Sub()
                    If Not IsCurrentDiskWatcher(sender) Then Return
                    Select Case kind
                        Case WatcherChangeTypes.Changed
                            NoteDiskFileChanged(fullPath)
                            NoteDiskSidecarChanged(fullPath)
                        Case WatcherChangeTypes.Created
                            NoteDiskFileChanged(fullPath)
                            NoteDiskSidecarChanged(fullPath)
                            NoteDiskListChanged()
                        Case WatcherChangeTypes.Deleted
                            RemoveEntriesOfFile(fullPath)
                            NoteDiskSidecarChanged(fullPath)
                            NoteDiskListChanged()
                    End Select
                End Sub)
        End Sub

        Private Sub OnDiskEntryRenamed(sender As Object, e As RenamedEventArgs)
            If e Is Nothing OrElse Not IsCurrentDiskWatcher(sender) Then Return
            Dim oldPath = e.OldFullPath
            Dim newPath = e.FullPath
            Dispatcher.UIThread.Post(
                Sub()
                    If Not IsCurrentDiskWatcher(sender) Then Return
                    ' Das eigene Umbenennen geht ueber versteckte Zwischennamen. Folgte die Liste ihnen,
                    ' fiele das Bild heraus; danach zieht RenameCurrentAsync sie selbst nach.
                    If _mainVm?.Gallery IsNot Nothing AndAlso _mainVm.Gallery.IsRenamingFiles Then Return
                    RenameEntriesOfFile(oldPath, newPath)
                    ' Ein Programm, das eine Zwischendatei auf den Namen des gezeigten Bildes umbenennt,
                    ' hat es damit ueberschrieben.
                    NoteDiskFileChanged(newPath)
                    NoteDiskSidecarChanged(oldPath)
                    NoteDiskSidecarChanged(newPath)
                    NoteDiskListChanged()
                End Sub)
        End Sub

        ''' <summary>Der Beobachter hat Meldungen verloren: den Ordner neu lesen und das gezeigte Bild
        ''' pruefen, wie nach einer gewoehnlichen Meldung.</summary>
        Private Sub OnDiskWatchError(sender As Object, e As ErrorEventArgs)
            If Not IsCurrentDiskWatcher(sender) Then Return
            DiagnosticLogService.LogException("Viewer.DiskWatch", e?.GetException())
            Dispatcher.UIThread.Post(
                Sub()
                    If Not IsCurrentDiskWatcher(sender) Then Return
                    NoteDiskListChanged()
                    If _currentImage IsNot Nothing Then ScheduleDiskReload()
                End Sub)
        End Sub

        ' --- Die Liste --------------------------------------------------------------------------

        ''' <summary>Eine Namensaenderung im beobachteten Ordner: eine selbst gelesene Liste wird
        ''' neu gelesen. Die uebrigen folgen der Galerie oder nur Loeschen und Umbenennen.</summary>
        Private Sub NoteDiskListChanged()
            If _listFolder.Length = 0 OrElse _isImmichSession Then Return
            ScheduleDiskListRescan()
        End Sub

        ''' <summary>Liest den eigenen Ordner neu, entprellt und im Hintergrund.</summary>
        Private Sub ScheduleDiskListRescan()
            Dim folder = _listFolder
            If folder.Length = 0 Then Return
            Dim token = Interlocked.Increment(_diskListToken)
            Dim delay = DiskListDelayMs
            Task.Run(
                Async Function() As Task
                    Await Task.Delay(delay).ConfigureAwait(False)
                    If token <> Volatile.Read(_diskListToken) Then Return
                    Dim paths As List(Of String)
                    Try
                        If Not Directory.Exists(folder) Then Return
                        paths = WithVariantEntries(ScanFolderImagePaths(folder))
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Viewer.DiskListRescan", ex)
                        Return
                    End Try
                    Dispatcher.UIThread.Post(
                        Sub()
                            If token <> _diskListToken OrElse
                               Not String.Equals(folder, _listFolder, PathIdentity.Comparison) Then Return
                            ReplaceFolderPathsKeepingPosition(paths)
                        End Sub)
                End Function)
        End Sub

        ''' <summary>Die Galerie hat ihre Ansicht nach einer Aenderung auf der Platte abgeglichen. Stammt
        ''' die Liste des Betrachters aus genau dieser Ansicht, uebernimmt er die neue, in ihrer
        ''' Reihenfolge und mit ihren Filtern.</summary>
        Friend Sub FollowGalleryList(paths As List(Of String))
            If Not _listFollowsGallery OrElse paths Is Nothing OrElse _isImmichSession Then Return
            ReplaceFolderPathsKeepingPosition(paths.Where(Function(p) Not String.IsNullOrEmpty(p)).
                                                    Distinct(PathIdentity.Comparer).ToList())
        End Sub

        ' --- Verworfene ausblenden --------------------------------------------------------------
        '
        ' Blendet die Galerie Verworfene aus, faellt ein im Betrachter verworfenes Bild sofort aus
        ' seiner Liste, ohne auf einen Abgleich der Galerie zu warten (ohne XMP-Abgleich kommt gar
        ' keiner). Das gezeigte Bild bleibt stehen; die Liste hat an seiner Stelle eine Luecke, und
        ' der naechste Schritt geht auf deren Nachbarn. Nur fuer Listen, die der Galerie folgen, und
        ' nur fuer diesen einen Filter.

        ''' <summary>Verworfene Eintraege, die noch gezeigt werden, je mit der Liste von davor: daraus
        ''' ergibt sich ihre Stelle, auch wenn sich die Liste inzwischen geaendert hat.</summary>
        Private ReadOnly _rejectedPlaces As New Dictionary(Of String, List(Of String))(PathIdentity.Comparer)

        ''' <summary>Der Eintrag, von dem aus geblaettert wird: das gezeigte Bild, im Vergleich das
        ''' der Flaeche, die blaettert.</summary>
        Private Function BrowseEntry() As String
            If Not _isCompareMode Then Return If(CurrentItemPath, "")
            Dim browse = BrowsePaneIndex()
            Return If(browse < 0, "", If(_comparePanes(browse).Path, ""))
        End Function

        ''' <summary>Die Stelle, an der das gezeigte, gerade verworfene Bild in der Liste fehlt (0 bis
        ''' Anzahl); -1, wenn es darin steht oder aus einem anderen Grund fehlt.</summary>
        Private Function RejectedGapIndex() As Integer
            If _rejectedPlaces.Count = 0 OrElse _isImmichSession OrElse IsFolderCompare Then Return -1
            Dim entry = BrowseEntry()
            If Not _rejectedPlaces.ContainsKey(entry) OrElse _folderPaths.Contains(entry, PathIdentity.Comparer) Then Return -1
            Return RejectedPlaceOf(entry)
        End Function

        ''' <summary>Wohin ein verworfener Eintrag in der jetzigen Liste gehoert: hinter den naechsten
        ''' Vorgaenger von damals, den es noch gibt.</summary>
        Private Function RejectedPlaceOf(entry As String) As Integer
            Dim before = _rejectedPlaces(entry)
            For k = before.FindIndex(Function(p) String.Equals(p, entry, PathIdentity.Comparison)) - 1 To 0 Step -1
                Dim candidate = before(k)
                Dim index = _folderPaths.FindIndex(Function(p) String.Equals(p, candidate, PathIdentity.Comparison))
                If index >= 0 Then Return index + 1
            Next
            Return 0
        End Function

        ''' <summary>Die Markierung von Bildern hat sich geaendert: Verworfenes faellt aus der Liste, und
        ''' ein noch gezeigtes Bild kommt an seine Stelle zurueck, wenn die Markierung wieder weg ist.</summary>
        Friend Sub FollowRejectedMark(changedEntries As IEnumerable(Of String), pickState As Integer)
            If Not _listFollowsGallery OrElse _isImmichSession OrElse IsFolderCompare OrElse
               _mainVm?.Gallery Is Nothing OrElse Not _mainVm.Gallery.IsFilterRejectedHide Then Return
            Dim changed As New HashSet(Of String)(changedEntries, PathIdentity.Comparer)
            Dim shown = If(_isCompareMode, _comparePanes.Select(Function(p) If(p.Path, "")), {If(CurrentItemPath, "")}).
                            Where(Function(p) p.Length > 0).ToHashSet(PathIdentity.Comparer)
            Dim baseEntry = If(_currentIndex >= 0 AndAlso _currentIndex < _folderPaths.Count, _folderPaths(_currentIndex), "")
            If pickState < 0 Then
                If Not _folderPaths.Any(Function(p) changed.Contains(p)) Then Return
                For Each gone In _rejectedPlaces.Keys.Where(Function(p) Not shown.Contains(p)).ToList()
                    _rejectedPlaces.Remove(gone)
                Next
                For Each entry In _folderPaths.Where(Function(p) changed.Contains(p) AndAlso shown.Contains(p))
                    _rejectedPlaces(entry) = _folderPaths
                Next
                _folderPaths = _folderPaths.Where(Function(p) Not changed.Contains(p)).ToList()
            Else
                Dim returning = _rejectedPlaces.Keys.Where(Function(p) changed.Contains(p) AndAlso shown.Contains(p) AndAlso
                                                                       Not _folderPaths.Contains(p, PathIdentity.Comparer)).ToList()
                If returning.Count = 0 Then Return
                _folderPaths = _folderPaths.ToList()
                For Each entry In returning
                    _folderPaths.Insert(RejectedPlaceOf(entry), entry)
                    _rejectedPlaces.Remove(entry)
                Next
            End If
            Dim browsed = BrowseEntry()
            Dim index = _folderPaths.FindIndex(Function(p) String.Equals(p, browsed, PathIdentity.Comparison))
            If index < 0 Then index = RejectedGapIndex()
            If index < 0 Then index = _folderPaths.FindIndex(Function(p) String.Equals(p, baseEntry, PathIdentity.Comparison))
            If index < 0 Then index = _currentIndex
            _currentIndex = Math.Max(0, Math.Min(index, _folderPaths.Count - 1))
            LoadFilmstrip(reuseItems:=True)
            RaiseListPosition()
        End Sub

        ''' <summary>Nimmt alle Eintraege einer geloeschten Datei aus der Liste, samt ihren Varianten.
        ''' Fuer das gezeigte Bild erst nach einer Weile: manche Programme ersetzen eine Datei, indem
        ''' sie sie loeschen und neu anlegen, und das Bild soll dabei nicht wegspringen.</summary>
        Private Sub RemoveEntriesOfFile(deletedFile As String, Optional confirmed As Boolean = False)
            If _isImmichSession OrElse String.IsNullOrEmpty(deletedFile) Then Return
            If Not _folderPaths.Any(Function(p) PathIdentity.AreSame(VariantKey.FileOf(p), deletedFile)) Then Return
            If Not confirmed AndAlso PathIdentity.AreSame(deletedFile, _currentImagePath) Then
                Dim delay = DiskSettleMs * 2
                Task.Delay(delay).ContinueWith(
                    Sub(t) Dispatcher.UIThread.Post(Sub() RemoveEntriesOfFile(deletedFile, confirmed:=True)),
                    TaskScheduler.Default)
                Return
            End If
            ' Meldet der Beobachter eine Datei als geloescht, die es wieder gibt, bleibt sie stehen.
            If File.Exists(deletedFile) Then Return
            ReplaceFolderPathsKeepingPosition(_folderPaths.Where(Function(p) Not PathIdentity.AreSame(VariantKey.FileOf(p), deletedFile)).ToList())
        End Sub

        ''' <summary>Zieht eine umbenannte Datei in der Liste nach, an derselben Stelle. Ist es das
        ''' gezeigte Bild, bleibt es stehen und traegt nur den neuen Namen.</summary>
        Private Sub RenameEntriesOfFile(oldFile As String, newFile As String)
            If _isImmichSession OrElse String.IsNullOrEmpty(oldFile) OrElse String.IsNullOrEmpty(newFile) Then Return
            If Not _folderPaths.Any(Function(p) PathIdentity.AreSame(VariantKey.FileOf(p), oldFile)) Then Return
            ' Eine verspaetete Meldung: die Datei traegt laengst wieder ihren alten Namen.
            If Not File.Exists(newFile) AndAlso File.Exists(oldFile) Then Return
            Dim keep = MediaFileTypes.IsDisplayable(newFile)
            Dim renamed As New List(Of String)(_folderPaths.Count)
            Dim currentEntry = CurrentEntryKey()
            Dim newCurrent As String = Nothing
            For Each entry In _folderPaths
                Dim variantId As String = Nothing
                Dim entryFile = VariantKey.Split(entry, variantId)
                If Not PathIdentity.AreSame(entryFile, oldFile) Then
                    renamed.Add(entry)
                    Continue For
                End If
                If Not keep Then Continue For
                Dim moved = If(String.IsNullOrEmpty(variantId), newFile, VariantKey.Make(newFile, variantId))
                If String.Equals(entry, currentEntry, PathIdentity.Comparison) Then newCurrent = moved
                renamed.Add(moved)
            Next
            If newCurrent IsNot Nothing Then
                SetCurrentEntry(newCurrent)
                ' Dieselben Pixel unter neuem Namen: kein neuer Decode, nur Name, Angaben und Titel.
                _shownStampPath = newFile
                UpdateStatus()
                LoadInfoPanelData(_currentImagePath)
                ApplyCatalogAttributes(_currentImagePath)
                _mainVm?.RefreshWindowTitle()
            End If
            ReplaceFolderPathsKeepingPosition(renamed)
        End Sub

        ''' <summary>Der Eintrag des gezeigten Bildes: Datei oder Variante.</summary>
        Private Function CurrentEntryKey() As String
            If _currentIndex >= 0 AndAlso _currentIndex < _folderPaths.Count AndAlso
               String.Equals(VariantKey.FileOf(_folderPaths(_currentIndex)), _currentImagePath, PathIdentity.Comparison) Then
                Return _folderPaths(_currentIndex)
            End If
            Return If(String.IsNullOrEmpty(_variantId), _currentImagePath, VariantKey.Make(_currentImagePath, _variantId))
        End Function

        ''' <summary>Setzt eine neue Liste und bleibt auf dem gezeigten Bild. Ist es nicht mehr
        ''' darin und auch auf der Platte weg, kommt das naechstliegende: das erste der bisher
        ''' folgenden, das es noch gibt, sonst das letzte davor.</summary>
        Private Sub ReplaceFolderPathsKeepingPosition(newPaths As List(Of String))
            If newPaths Is Nothing OrElse newPaths.SequenceEqual(_folderPaths, PathIdentity.Comparer) Then Return
            ' Im Ordnervergleich besteht die Liste aus den Gruppen; was auf der Platte fehlt, nimmt
            ' der naechste Gruppenwechsel heraus (ViewerViewModelFolderCompare.vb).
            If _folderCompareFolders IsNot Nothing Then Return
            Dim oldPaths = _folderPaths
            Dim oldIndex = _currentIndex
            Dim currentEntry = CurrentEntryKey()
            Dim index = newPaths.FindIndex(Function(p) String.Equals(p, currentEntry, PathIdentity.Comparison))
            Dim stillListed = index >= 0
            If Not stillListed Then
                For k = oldIndex + 1 To oldPaths.Count - 1
                    Dim candidate = oldPaths(k)
                    index = newPaths.FindIndex(Function(p) String.Equals(p, candidate, PathIdentity.Comparison))
                    If index >= 0 Then Exit For
                Next
                If index < 0 Then
                    For k = Math.Min(oldIndex, oldPaths.Count) - 1 To 0 Step -1
                        Dim candidate = oldPaths(k)
                        index = newPaths.FindIndex(Function(p) String.Equals(p, candidate, PathIdentity.Comparison))
                        If index >= 0 Then Exit For
                    Next
                End If
                If index < 0 AndAlso newPaths.Count > 0 Then index = Math.Max(0, Math.Min(oldIndex, newPaths.Count - 1))
            End If

            _folderPaths = newPaths
            If _folderPaths.Count = 0 Then
                _currentIndex = 0
                LoadFilmstrip(reuseItems:=True)
                If Not EntryExists(currentEntry) Then
                    InvalidatePendingBitmapLoad()
                    CurrentImage = Nothing
                    CurrentImagePath = ""
                    CurrentFileName = ""
                End If
                RaiseListPosition()
                Return
            End If

            ' Ein verworfenes, noch gezeigtes Bild behaelt seine Luecke.
            Dim gapIndex = RejectedGapIndex()
            _currentIndex = If(gapIndex >= 0, Math.Min(gapIndex, _folderPaths.Count - 1), index)
            LoadFilmstrip(reuseItems:=True)
            If stillListed OrElse EntryExists(currentEntry) Then
                ' Das gezeigte Bild bleibt; steht es nicht mehr in der Liste (ein Filter der Galerie),
                ' geht der naechste Schritt von der naechstliegenden Stelle aus.
                RaiseListPosition()
                Return
            End If
            ' Das gezeigte Bild ist weg. Erst nach einer Weile das naechstliegende zeigen: ein
            ' Programm, das die Datei durch Loeschen und neu Anlegen ersetzt, legt sie gleich wieder hin.
            RaiseListPosition()
            ScheduleCurrentGoneCheck(currentEntry)
        End Sub

        ''' <summary>Fehlt das gezeigte Bild nach einer Weile immer noch, kommt das Bild an der
        ''' Stelle, auf der die Liste jetzt steht.</summary>
        Private Sub ScheduleCurrentGoneCheck(goneEntry As String)
            Dim delay = DiskSettleMs * 2
            Task.Delay(delay).ContinueWith(
                Sub(t) Dispatcher.UIThread.Post(
                    Sub()
                        If Not String.Equals(CurrentEntryKey(), goneEntry, PathIdentity.Comparison) Then Return
                        If EntryExists(goneEntry) OrElse _folderPaths.Count = 0 Then Return
                        LoadPathAt(Math.Max(0, Math.Min(_currentIndex, _folderPaths.Count - 1)))
                    End Sub),
                TaskScheduler.Default)
        End Sub

        Private Sub RaiseListPosition()
            Me.RaisePropertyChanged(NameOf(CurrentIndex))
            Me.RaisePropertyChanged(NameOf(PositionText))
            Me.RaisePropertyChanged(NameOf(CurrentFilmstripIndex))
            MarkCurrentFilmstripItem()
        End Sub

        ' --- Das gezeigte Bild ------------------------------------------------------------------

        ''' <summary>Merkt sich den Stand der Datei, aus dem das gezeigte Bild dekodiert wurde.</summary>
        Private Sub NoteShownFileStamp(path As String, writeUtc As DateTime, length As Long)
            _shownStampPath = If(path, "")
            _shownStampWriteUtc = writeUtc
            _shownStampLength = length
        End Sub

        ''' <summary>Eine Datei im Ordner hat sich geaendert. Ist es das gezeigte Bild, wird es neu
        ''' geladen, sobald die Datei fertig geschrieben ist.</summary>
        Private Sub NoteDiskFileChanged(path As String)
            If String.IsNullOrEmpty(path) OrElse Not PathIdentity.AreSame(path, _currentImagePath) Then Return
            ScheduleDiskReload()
        End Sub

        ''' <summary>Wartet, bis die gezeigte Datei fertig geschrieben ist, und laedt sie dann neu,
        ''' wenn sie sich gegenueber dem gezeigten Stand geaendert hat. Videos, Vergleich und
        ''' Server-Sitzungen bleiben aussen vor.</summary>
        Private Sub ScheduleDiskReload()
            If _isCompareMode OrElse _isImmichSession Then Return
            Dim path = _currentImagePath
            If String.IsNullOrEmpty(path) OrElse VideoPreviewService.IsSupportedVideo(path) Then Return
            Dim token = Interlocked.Increment(_diskReloadToken)
            Dim settle = DiskSettleMs
            Task.Run(
                Async Function() As Task
                    Dim stamp = Await WaitUntilWrittenAsync(path, token, settle).ConfigureAwait(False)
                    If Not stamp.HasValue Then Return
                    Dispatcher.UIThread.Post(
                        Sub()
                            If token <> _diskReloadToken OrElse Not PathIdentity.AreSame(path, _currentImagePath) Then Return
                            ReloadChangedFile(path, stamp.Value.WriteUtc, stamp.Value.Length)
                        End Sub)
                End Function)
        End Sub

        ''' <summary>Der Stand der Datei, sobald Groesse und Aenderungszeit <paramref name="settleMs"/>
        ''' lang stehen; Nothing, wenn die Datei weg ist, ein neuer Auftrag kam oder sie nicht zur Ruhe kommt.</summary>
        Private Async Function WaitUntilWrittenAsync(path As String, token As Integer, settleMs As Integer) As Task(Of (WriteUtc As DateTime, Length As Long)?)
            Dim waited = 0
            Dim last As (WriteUtc As DateTime, Length As Long)? = ReadFileStamp(path)
            Do
                Await Task.Delay(settleMs).ConfigureAwait(False)
                waited += settleMs
                If token <> Volatile.Read(_diskReloadToken) Then Return Nothing
                Dim now = ReadFileStamp(path)
                If now.HasValue AndAlso last.HasValue AndAlso now.Value.Length > 0 AndAlso
                   now.Value.WriteUtc = last.Value.WriteUtc AndAlso now.Value.Length = last.Value.Length Then Return now
                last = now
            Loop While waited < DiskSettleLimitMs
            Return Nothing
        End Function

        Private Shared Function ReadFileStamp(path As String) As (WriteUtc As DateTime, Length As Long)?
            Try
                Dim info As New FileInfo(path)
                If Not info.Exists Then Return Nothing
                Return (info.LastWriteTimeUtc, info.Length)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Laedt das gezeigte Bild neu, wenn der Stand auf der Platte ein anderer ist als
        ''' der gezeigte. Ein eigenes Speichern, nach dem schon neu geladen wurde, zaehlt so nicht doppelt.</summary>
        Private Sub ReloadChangedFile(path As String, writeUtc As DateTime, length As Long)
            If PathIdentity.AreSame(path, _shownStampPath) AndAlso writeUtc = _shownStampWriteUtc AndAlso length = _shownStampLength Then Return
            DiagnosticLogService.LogAlways("Viewer.DiskReload", $"file={IO.Path.GetFileName(path)}")
            Dim hadCrop = _isCropping
            LoadBitmap(keepShownUntilReady:=True)
            UpdateStatus()
            ' Der Rahmen faellt mit dem alten Stand weg, das soll nicht wortlos geschehen.
            If hadCrop AndAlso Not _isCropping Then StatusInfo = LocalizationService.T("Datei wurde inzwischen geändert")
            LoadInfoPanelData(_currentImagePath)
            ' Die Kacheln in Galerie und Filmstreifen zeigen sonst den alten Stand: der Beobachter der
            ' Galerie meldet keine geaenderten Dateien, nur neue, geloeschte und umbenannte.
            _mainVm?.ReloadThumbnailsForFile(path)
        End Sub

        ''' <summary>Das Neuladen nach einer Aenderung ist gescheitert, das alte Bild steht noch:
        ''' etwas spaeter noch einmal versuchen.</summary>
        Private Sub OnKeptDiskReloadFailed()
            _diskReloadRetries += 1
            If _diskReloadRetries > DiskReloadRetryLimit Then
                _diskReloadRetries = 0
                Return
            End If
            ScheduleDiskReload()
        End Sub

    End Class

End Namespace
