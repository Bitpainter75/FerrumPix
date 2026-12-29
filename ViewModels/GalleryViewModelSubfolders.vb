Imports System
Imports System.Collections.Generic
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

    ' Unterordner einbeziehen: die Galerie zeigt zu einem Ordner auch die Bilder aus allem, was
    ' darunter liegt.
    '
    ' ES BLEIBT DER ORDNER. Die Ansicht wird nicht zu einer Trefferliste: Baum, Verlauf,
    ' Brotkrumen, Einfuegen und Aktualisieren gelten weiter dem gewaehlten Ordner, und die Kacheln
    ' seiner direkten Unterordner stehen weiter da. Dazu kommen nur die Bilder von weiter unten.
    ' Eine gespeicherte Suche ohne Bedingung konnte das schon, aber je Ordner eine, und wer viele
    ' verschachtelte Ordner hat, braucht viele davon.
    '
    ' DREI STELLEN muessen dieselben Ordner sehen, sonst faellt ein Bild beim naechsten Abgleich
    ' wieder heraus: das Laden (hier), der Abgleich nach Aenderungen (BuildFolderSyncResult) und
    ' der Beobachter (SetupWatcher). Alle drei fragen ListDescendantFolders.
    '
    ' Nur im lokalen Ordner. Trefferlisten, Immich, Nextcloud und Favoriten haben keine
    ' Unterordner. Ein Unterordner, den es gerade nur im Katalog gibt (Laufwerk nicht erreichbar,
    ' ausserhalb geloescht), gehoert dazu: seine Bilder kommen aus dem Katalog, nur zum Ansehen
    ' (ListDescendantEntries, BuildCatalogOnlyFolderItems).

    Partial Public Class GalleryViewModel

        ''' <summary>So lange sammelt der Lauf, bevor er einen Schub in die Ansicht gibt. Jeder
        ''' Schub sortiert die ganze Liste neu; je Unterordner einer waere bei hunderten davon
        ''' die eigentliche Last.</summary>
        Private Const SubfolderBatchMilliseconds As Long = 400

        Private _includeSubfolders As Boolean

        Public Property IncludeSubfolders As Boolean
            Get
                Return _includeSubfolders
            End Get
            Set(value As Boolean)
                If _includeSubfolders = value Then Return
                ' Von Hand umgestellt: das bleibt, auch wenn die Sortierung wieder wechselt.
                _folderSortScope = FolderSortScope.None
                SwitchSubfolders(value)
                SaveFileBrowserSettings()
                ' Neu laden und nicht nur anhaengen oder wegnehmen: der Beobachter muss mit
                ' umgestellt werden, und der Weg ist derselbe wie beim Betreten des Ordners.
                If CanIncludeSubfolders Then LoadCurrentFolder()
            End Set
        End Property

        ''' <summary>Stellt den Schalter um und zieht nach, was ihn anzeigt. Weder gespeichert noch
        ''' neu geladen: das entscheidet der Aufrufer.</summary>
        Private Sub SwitchSubfolders(value As Boolean)
            Me.RaiseAndSetIfChanged(_includeSubfolders, value, NameOf(IncludeSubfolders))
            Me.RaisePropertyChanged(NameOf(IncludeSubfoldersToolTip))
            ' Der Merkposten der Filterlisten gehoert zum alten Umfang.
            _scopePaths = Nothing
            _scopePathsFolder = ""
            ' Der Einstellungsdialog soll danach denselben Stand zeigen.
            _mainVm?.Settings?.SyncGalleryIncludeSubfolders(value)
        End Sub

        ' ── Sortierung nach Ordner ──────────────────────────────────────────────
        '
        ' Nach Ordner zu sortieren lohnt erst, wenn mehr als ein Ordner dasteht. Wer diese
        ' Sortierung waehlt, bekommt die Unterordner deshalb dazu, und mit der naechsten anderen
        ' Sortierung gehen sie wieder weg. Was der Nutzer selbst umstellt, gilt vor beidem.

        ''' <summary>Einer der Staende aus <see cref="FolderSortScope"/>.</summary>
        Private _folderSortScope As String = FolderSortScope.None

        ''' <summary>Der Merker zum Schalter, fuer den Schnappschuss des Einstellungsdialogs.</summary>
        Friend ReadOnly Property SubfolderSortScope As String
            Get
                Return _folderSortScope
            End Get
        End Property

        ''' <summary>"Abbrechen" im Einstellungsdialog: Schalter und Merker zusammen auf den Stand beim
        ''' Oeffnen. Ueber <see cref="IncludeSubfolders"/> gaelte das Zuruecksetzen als eigene Wahl des
        ''' Nutzers, und die Sortierung naehme die Unterordner danach nicht mehr zurueck.</summary>
        Friend Sub RestoreSubfolders(value As Boolean, scope As String)
            If _sortMode <> "Folder" Then
                If scope = FolderSortScope.Switched Then value = False
                scope = FolderSortScope.None
            End If
            Dim changed = _includeSubfolders <> value
            If Not changed AndAlso _folderSortScope = scope Then Return
            _folderSortScope = scope
            If changed Then SwitchSubfolders(value)
            SaveFileBrowserSettings()
            If changed AndAlso CanIncludeSubfolders Then LoadCurrentFolder()
        End Sub

        ''' <summary>Zieht die Unterordner nach einem Wechsel der Sortierung nach. True, wenn der
        ''' offene Ordner dadurch neu geladen gehoert.</summary>
        Private Function FollowFolderSort() As Boolean
            If _sortMode = "Folder" Then
                If _includeSubfolders Then Return False
                If Not CanIncludeSubfolders Then
                    _folderSortScope = FolderSortScope.Pending
                    Return False
                End If
                _folderSortScope = FolderSortScope.Switched
                SwitchSubfolders(True)
                Return True
            End If
            Dim switched = _folderSortScope = FolderSortScope.Switched
            _folderSortScope = FolderSortScope.None
            If Not switched OrElse Not _includeSubfolders Then Return False
            SwitchSubfolders(False)
            Return CanIncludeSubfolders
        End Function

        ''' <summary>Loest beim Oeffnen eines Ordners ein, was dort vorgemerkt wurde, wo es keine
        ''' Unterordner gab. Danach ist ein Ordnerwechsel wieder nur ein Ordnerwechsel.</summary>
        Private Sub ApplyPendingFolderSortScope()
            If _folderSortScope <> FolderSortScope.Pending OrElse Not CanIncludeSubfolders Then Return
            _folderSortScope = FolderSortScope.Switched
            SwitchSubfolders(True)
            SaveFileBrowserSettings()
        End Sub

        ''' <summary>Die Kacheln, die nach dem Neuladen desselben Ordners wieder markiert sein sollen,
        ''' nach <see cref="ImageItem.ItemPath"/>: eine Variante teilt sich den Pfad der Datei.</summary>
        Private _selectionAcrossReload As HashSet(Of String)

        Private Sub ReloadFolderKeepingSelection()
            Dim selected = SelectedItems.Append(_selectedItem).
                Where(Function(i) i IsNot Nothing AndAlso Not String.IsNullOrEmpty(i.ItemPath)).
                Select(Function(i) i.ItemPath).ToHashSet(PathIdentity.Comparer)
            Dim active = _selectedItem?.ItemPath
            ' Ein zweiter Wechsel, bevor der erste wieder Bilder zeigte: dann gilt noch, was der
            ' erste sich gemerkt hat. Nicht, wenn der Nutzer inzwischen etwas anderes gewaehlt hat.
            If _selectionAcrossReload IsNot Nothing AndAlso selected.All(Function(p) _selectionAcrossReload.Contains(p)) Then
                selected = _selectionAcrossReload
                active = _activeAcrossReload
            End If
            LoadCurrentFolder()
            If selected.Count = 0 Then Return
            _selectionAcrossReload = selected
            _activeAcrossReload = active
        End Sub

        Private _activeAcrossReload As String

        ''' <summary>Stellt die Auswahl nach einer Fuellung wieder her. Der Katalog kennt noch nicht
        ''' jede Datei, deshalb ein zweites Mal nach dem Lesen der Platte; hat der Nutzer inzwischen
        ''' selbst etwas markiert, bleibt es dabei.</summary>
        Private Sub RestoreSelectionAcrossReload(isFinal As Boolean)
            Dim wanted = _selectionAcrossReload
            If wanted Is Nothing Then Return
            If isFinal Then _selectionAcrossReload = Nothing
            If SelectedItems.Any(Function(i) Not wanted.Contains(If(i.ItemPath, ""))) Then
                _selectionAcrossReload = Nothing
                Return
            End If
            Dim found = Items.Where(Function(i) i IsNot Nothing AndAlso Not i.IsGroupHeader AndAlso
                                                wanted.Contains(If(i.ItemPath, ""))).
                OrderBy(Function(i) String.Equals(i.ItemPath, _activeAcrossReload, PathIdentity.Comparison)).ToList()
            If found.Count = wanted.Count Then _selectionAcrossReload = Nothing
            If found.Count = 0 OrElse found.Count = SelectedItems.Count Then Return
            ' Eine einzelne ueber SelectOnly: ".." wird dort nur angesteuert und nie ausgewaehlt.
            If found.Count = 1 Then
                SelectOnly(found(0))
                Return
            End If
            ' Die zuletzt angewaehlte Kachel steht hinten: ReplaceSelection macht die letzte zur
            ' aktiven.
            ReplaceSelection(found.Where(Function(i) i.IsSelectableEntry))
        End Sub

        ''' <summary>Steht die Galerie in einem Ordner auf der Platte? Nur dort gibt es
        ''' Unterordner, die sich einbeziehen lassen. Nicht in der Wurzel eines Laufwerks und nicht
        ''' im persoenlichen Ordner selbst (<see cref="IsSubfolderBarrier"/>).</summary>
        Public ReadOnly Property CanIncludeSubfolders As Boolean
            Get
                If _isVirtualFolder Then Return False
                Dim folder = If(_currentFolder, "")
                Return folder.Length > 0 AndAlso Not IsVirtualFolderPath(folder) AndAlso Not IsSubfolderBarrier(folder)
            End Get
        End Property

        ''' <summary>Gilt "Bilder aus Unterordnern zeigen" fuer diesen Ordner? Der Schalter, aber nie
        ''' an einer Sperre. JEDE Stelle, die den Schalter fuer einen Ordner liest (Laden, Abgleich,
        ''' Beobachter, Filterlisten, Suche, Stapel), fragt hier.</summary>
        Private Function IncludesSubfoldersOf(folder As String) As Boolean
            Return _includeSubfolders AndAlso Not IsSubfolderBarrier(folder)
        End Function

        ''' <summary>Ein Ordner, unter dem "Bilder aus Unterordnern zeigen" NICHT gilt, auch wenn es
        ''' eingeschaltet ist: die Wurzel eines Laufwerks (unter Linux auch ein Einhaengeort, unter
        ''' macOS ein Laufwerk unter /Volumes) und der persoenliche Ordner selbst.
        '''
        ''' WARUM: ein Klick dorthin lief sonst durch den ganzen Rechner. Die Galerie sammelte jedes
        ''' Bild darunter ein und las im Hintergrund fuer jedes die Aufnahmedaten in den Katalog;
        ''' danach standen Programmordner, die der Nutzer nie geoeffnet hatte, unter "Weitere
        ''' Ordner" (Nutzerbefund, Windows). Ein Unterordner davon, etwa D:\Fotos, schliesst
        ''' weiter alles darunter ein.</summary>
        Friend Shared Function IsSubfolderBarrier(folder As String) As Boolean
            If String.IsNullOrWhiteSpace(folder) OrElse folder.Contains("://", StringComparison.Ordinal) Then Return False
            Try
                Dim trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                ' EIN UEBERWACHTER ORDNER IST NIE GESPERRT, auch wenn er die Wurzel eines Laufwerks
                ' oder der persoenliche Ordner ist: wer ihn eingetragen hat, will alles darunter, und
                ' der Katalogindex liest es ohnehin.
                Dim watched = AppSettingsService.Load().CatalogWatchFolders
                If watched IsNot Nothing AndAlso watched.Any(Function(w) Not String.IsNullOrWhiteSpace(w) AndAlso
                                                                         PathIdentity.AreSame(w.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), trimmed)) Then Return False
                If PathIdentity.IsFilesystemRoot(folder) Then Return True
                Dim home = FileOperationPolicy.PersonalFolder
                If Not String.IsNullOrEmpty(home) AndAlso PathIdentity.AreSame(trimmed, home.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) Then Return True
                If OperatingSystem.IsLinux() Then
                    Dim mount = OfflineVolumes.MountPointOf(trimmed)
                    If mount.Length > 0 AndAlso PathIdentity.AreSame(mount.TrimEnd(Path.DirectorySeparatorChar), trimmed) Then Return True
                End If
                If OperatingSystem.IsMacOS() AndAlso PathIdentity.AreSame(If(Path.GetDirectoryName(trimmed), ""), "/Volumes") Then Return True
            Catch
            End Try
            Return False
        End Function

        Public ReadOnly Property IncludeSubfoldersToolTip As String
            Get
                If Not _isVirtualFolder AndAlso IsSubfolderBarrier(If(_currentFolder, "")) Then
                    Return LocalizationService.T("Im persönlichen Ordner und in der Wurzel eines Laufwerks zeigt die Galerie nur die Bilder dieses Ordners, damit nicht der ganze Rechner eingelesen wird")
                End If
                If Not CanIncludeSubfolders Then
                    Return LocalizationService.T("Unterordner lassen sich nur in einem Ordner einbeziehen")
                End If
                If _includeSubfolders Then
                    Return LocalizationService.T("Die Galerie zeigt auch die Bilder aus allen Unterordnern. Klicken, um nur die Bilder dieses Ordners zu zeigen")
                End If
                Return LocalizationService.T("Die Galerie zeigt nur die Bilder dieses Ordners. Klicken, um auch die Bilder aus allen Unterordnern zu zeigen")
            End Get
        End Property

        ''' <summary>Alle Ordner unterhalb von <paramref name="root"/>, ohne ihn selbst.
        '''
        ''' Gelistet wird wie fuer die Ordnerkacheln (<see cref="FolderListing.ListSubfolders"/>):
        ''' versteckte Ordner nur, wenn sie angezeigt werden. Ordner, die es nur im Katalog gibt,
        ''' und der Papierkorb bleiben draussen. Ein nicht lesbarer Ordner fehlt, der Lauf geht
        ''' weiter.
        '''
        ''' <para>EIN ORDNER NUR EINMAL, gemessen an seinem wirklichen Ort. Eine Verknuepfung, die
        ''' auf einen Ordner weiter oben zeigt, liesse den Lauf sonst im Kreis laufen.</para></summary>
        Friend Shared Function ListDescendantFolders(root As String, token As CancellationToken) As List(Of String)
            Return ListDescendantEntries(root, FolderState.Present, token).
                Where(Function(entry) entry.State = FolderState.Present).
                Select(Function(entry) entry.Path).ToList()
        End Function

        ''' <summary>Wie <see cref="ListDescendantFolders"/>, aber MIT den Ordnern, die nur noch der
        ''' Katalog kennt, jeder mit seinem Zustand: ein Unterordner auf einem nicht erreichbaren
        ''' Laufwerk und einer, den es nicht mehr gibt, stehen als Ordnerkachel da, also gehoeren
        ''' auch ihre Bilder in die Ansicht. Unter einem solchen Ordner geht es im Katalog weiter;
        ''' die Platte wird fuer ihn nicht gefragt, auch nicht nach einer Verknuepfung.
        '''
        ''' <paramref name="rootState"/> ist der Zustand des Ordners selbst: steht die Galerie in
        ''' einem Ordner aus dem Katalog, kommen alle Unterordner von dort. Mit
        ''' FolderListing.ShowCatalogOnlyFolders aus liefert FolderListing keine solchen Ordner,
        ''' und die Liste ist die der vorhandenen.</summary>
        Friend Shared Function ListDescendantEntries(root As String, rootState As FolderState,
                                                     token As CancellationToken) As List(Of FolderEntry)
            Dim result As New List(Of FolderEntry)()
            If String.IsNullOrEmpty(root) OrElse rootState = FolderState.Absent Then Return result
            Dim visited As New HashSet(Of String)(PathIdentity.Comparer) From {
                If(rootState = FolderState.Present, ResolveFolder(root), root)}
            Dim pending As New Stack(Of FolderEntry)()
            pending.Push(New FolderEntry(root, rootState))

            While pending.Count > 0
                token.ThrowIfCancellationRequested()
                Dim folder = pending.Pop()
                Dim children As List(Of FolderEntry)
                Try
                    children = FolderListing.ListSubfolders(folder.Path, folder.State, FolderNode.ShowHiddenFolders)
                Catch ex As UnauthorizedAccessException
                    Continue While
                Catch ex As IOException
                    Continue While
                End Try

                For Each child In children
                    If child.State = FolderState.Absent Then Continue For
                    If FileOperationPolicy.IsTrashFolder(child.Path) Then Continue For
                    If Not visited.Add(If(child.State = FolderState.Present, ResolveFolder(child.Path), child.Path)) Then Continue For
                    result.Add(child)
                    pending.Push(child)
                Next
            End While
            Return result
        End Function

        ''' <summary>Die Bilder eines Ordners, den nur noch der Katalog kennt, als Elemente aus dem
        ''' Katalog: jedes mit <see cref="ImageItem.IsOffline"/> (und bei einem Ordner, den es nicht
        ''' mehr gibt, mit <see cref="ImageItem.IsFolderMissing"/>), BEVOR etwas daran bindet.
        ''' <paramref name="known"/>: Pfade, die schon als Kachel dastehen und nicht noch einmal
        ''' gebaut werden. Laeuft im Hintergrund, die Platte wird nicht gefragt.</summary>
        Private Function BuildCatalogOnlyFolderItems(folder As String, missing As Boolean, thumbnailToken As CancellationToken,
                                                     Optional known As Func(Of String, Boolean) = Nothing) As List(Of ImageItem)
            Dim rows = LibraryService.Instance.GetImagesInFolder(folder, restoreSpelling:=False).
                Where(Function(meta) meta IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(meta.FilePath) AndAlso
                                     _imageExtensions.Contains(IO.Path.GetExtension(meta.FilePath).ToLowerInvariant()) AndAlso
                                     (known Is Nothing OrElse Not known(meta.FilePath)))
            Dim items = BuildCatalogItems(rows, thumbnailToken)
            For Each item In items
                item.IsOffline = True
                item.IsFolderMissing = missing
            Next
            Return items
        End Function

        ''' <summary>Der wirkliche Ort eines Ordners: bei einer Verknuepfung ihr Ziel, sonst er selbst.</summary>
        Private Shared Function ResolveFolder(folderPath As String) As String
            Try
                Dim info As New DirectoryInfo(folderPath)
                If info.LinkTarget Is Nothing Then Return info.FullName
                Dim target = info.ResolveLinkTarget(returnFinalTarget:=True)
                Return If(target?.FullName, info.FullName)
            Catch ex As IOException
                Return folderPath
            Catch ex As UnauthorizedAccessException
                Return folderPath
            End Try
        End Function

        ''' <summary>Startet das Nachladen der Unterordner und kehrt zurueck. Der Ordnerwechsel
        ''' selbst wartet nicht darauf: wer navigiert, soll den Ordner sofort bedienen koennen.</summary>
        Private Sub StartSubfolderLoad(folderPath As String, thumbnailToken As CancellationToken,
                                       Optional folderState As FolderState = FolderState.Present)
            Dim run = AppendSubfolderImagesAsync(folderPath, thumbnailToken, folderState)
            HoldFilterHintDuring(run)
            run.ContinueWith(
                Sub(failed) DiagnosticLogService.LogException("Gallery.Subfolders", failed.Exception),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default)
        End Sub

        ''' <summary>Liest die Bilder aller Unterordner und haengt sie in Schueben an die Ansicht.
        '''
        ''' Aufzaehlen, Katalogabfrage und der Aufbau der Kacheln laufen im Hintergrund, je Ordner
        ''' ueber denselben Weg wie der Ordner selbst (<see cref="BuildFileItems"/>). Auf dem
        ''' Anzeigefaden liegt nur das Uebernehmen eines fertigen Schubs.
        '''
        ''' <para>Der Abbruch-Token ist der des Ordnerwechsels. Ein neuer Ordner, eine Trefferliste
        ''' oder das Ausschalten beenden den Lauf, und ein Schub, der danach noch ankommt, wird
        ''' verworfen.</para></summary>
        Private Async Function AppendSubfolderImagesAsync(folderPath As String, thumbnailToken As CancellationToken,
                                                          Optional folderState As FolderState = FolderState.Present) As Task
            ' <folderState>: wie der Ordner selbst dasteht. Kommt er aus dem Katalog (Laufwerk nicht
            ' erreichbar, nicht mehr vorhanden), kommen auch alle Unterordner von dort.
            Dim adopted As New HashSet(Of ImageItem)()
            Dim needsMetaRefresh As New List(Of ImageItem)()
            Try
                Await Task.Run(
                    Async Function()
                        Dim batch As New List(Of ImageItem)()
                        Dim lastFlush = Environment.TickCount64
                        For Each entry In ListDescendantEntries(folderPath, folderState, thumbnailToken)
                            thumbnailToken.ThrowIfCancellationRequested()
                            Dim folder = entry.Path
                            If entry.State = FolderState.Present Then
                                Dim files As FileInfo()
                                Try
                                    files = EnumerateImageFiles(folder)
                                Catch ex As UnauthorizedAccessException
                                    Continue For
                                Catch ex As IOException
                                    Continue For
                                End Try
                                If files.Length = 0 Then Continue For
                                batch.AddRange(WithVariantItems(BuildFileItems(files, folder, thumbnailToken, needsMetaRefresh),
                                                                folder, Nothing, thumbnailToken))
                            Else
                                ' Ein Unterordner, den nur noch der Katalog kennt: seine Bilder
                                ' kommen von dort, wie in der Ansicht des Ordners selbst.
                                Dim fromCatalog = BuildCatalogOnlyFolderItems(folder, entry.State = FolderState.Missing, thumbnailToken)
                                If fromCatalog.Count = 0 Then Continue For
                                batch.AddRange(fromCatalog)
                            End If

                            If Environment.TickCount64 - lastFlush < SubfolderBatchMilliseconds Then Continue For
                            Dim ready = batch
                            batch = New List(Of ImageItem)()
                            Await Dispatcher.UIThread.InvokeAsync(
                                Sub() PerformanceTraceService.Measure("Unterordner: Schub uebernehmen",
                                                                      Sub() AdoptSubfolderItems(folderPath, thumbnailToken, ready, adopted)))
                            lastFlush = Environment.TickCount64
                        Next
                        If batch.Count > 0 Then
                            Await Dispatcher.UIThread.InvokeAsync(
                                Sub() PerformanceTraceService.Measure("Unterordner: Schub uebernehmen",
                                                                      Sub() AdoptSubfolderItems(folderPath, thumbnailToken, batch, adopted)))
                        End If
                    End Function, thumbnailToken)
            Catch ex As OperationCanceledException
                Return
            End Try

            If Not IsCurrentSubfolderLoad(folderPath, thumbnailToken) OrElse adopted.Count = 0 Then Return
            ' Nachlesen und Vorschaubilder einmal am Ende und nur fuer das, was wirklich in der
            ' Ansicht steht. Je Schub gestartet, liefen mehrere Metadatenlaeufe nebeneinander, und
            ' jeder sortierte am Ende die ganze Liste.
            Dim stale = needsMetaRefresh.Where(Function(i) i IsNot Nothing AndAlso adopted.Contains(i)).ToList()
            If stale.Count > 0 Then QueueBackgroundMetaRefresh(stale, thumbnailToken)
            ' Steht der Ordner selbst aus dem Katalog da, nennt die Statuszeile die Zahl seiner
            ' Bilder; mit den Unterordnern sind es mehr geworden.
            If _isOfflineView Then
                Dim template = If(_isOfflineViewMissing,
                                  LocalizationService.T("Ordner nicht mehr vorhanden: {0} Bilder aus dem Katalog"),
                                  LocalizationService.T("Laufwerk nicht erreichbar: {0} Bilder aus dem Katalog"))
                StatusText = String.Format(Globalization.CultureInfo.CurrentCulture, template,
                                           _allItems.LongCount(Function(i) i IsNot Nothing AndAlso Not i.IsFolder))
            End If
            ' Vorschaubilder im Hintergrund nur fuer Dateien, die es gibt: ein Bild aus dem Katalog
            ' zeigt seine Kachel aus dem Zwischenspeicher, die Datei wird nie angefasst.
            Dim thumbnails = adopted.Where(Function(i) Not i.IsOffline).ToList()
            If thumbnails.Count = 0 Then Return
            Dispatcher.UIThread.Post(
                Sub() PerformanceTraceService.Measure("Unterordner: Kacheln einreihen",
                                                      Sub() ImageItem.QueueBackgroundThumbnails(thumbnails)),
                DispatcherPriority.Background)
        End Function

        ''' <summary>Gehoert ein Ergebnis des Nachladens noch zur Ansicht? Derselbe Ordner, derselbe
        ''' Ladevorgang, und die Unterordner sind weiter einbezogen.</summary>
        Private Function IsCurrentSubfolderLoad(folderPath As String, thumbnailToken As CancellationToken) As Boolean
            Return IncludesSubfoldersOf(folderPath) AndAlso IsCurrentFolderLoad(folderPath, thumbnailToken)
        End Function

        ''' <summary>Uebernimmt einen Schub in die Ansicht. Laeuft auf dem Anzeigefaden.
        '''
        ''' WAS SCHON DA IST, BLEIBT. Zwischen zwei Schueben kann ein Abgleich gelaufen sein (der
        ''' Beobachter meldet eine Aenderung, eine Dateiaktion endet), und der hat die Unterordner
        ''' dann selbst schon gelesen. Ohne die Pruefung staende jedes dieser Bilder doppelt in der
        ''' Liste.</summary>
        Private Sub AdoptSubfolderItems(folderPath As String, thumbnailToken As CancellationToken,
                                        ready As List(Of ImageItem), adopted As HashSet(Of ImageItem))
            If Not IsCurrentSubfolderLoad(folderPath, thumbnailToken) Then Return
            Dim known As New HashSet(Of String)(PathIdentity.Comparer)
            For Each item In _allItems
                If item IsNot Nothing AndAlso Not String.IsNullOrEmpty(item.FilePath) Then known.Add(item.FilePath)
            Next
            Dim fresh = ready.Where(Function(i) i IsNot Nothing AndAlso Not String.IsNullOrEmpty(i.FilePath) AndAlso
                                                known.Add(i.FilePath)).ToList()
            If fresh.Count = 0 Then Return
            _allItems.AddRange(fresh)
            For Each item In fresh
                adopted.Add(item)
            Next
            FilterAndSort()
        End Sub

    End Class

End Namespace
