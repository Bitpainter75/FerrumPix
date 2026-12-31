Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Rueckgaengig fuer Markierungen: Verwerfen und Behalten, Sterne, Herz und Farbetikett, so weit
    ' sie in der Galerie gesetzt wurden (Taste, Kachel, Menue, Infopanel).
    '
    ' EIN SCHRITT JE HANDLUNG. SHIFT+X schreibt zweimal (die behaltene Aufnahme und den Rest) und
    ' wird trotzdem auf einmal zurueckgenommen (RunAsMarkStep).
    '
    ' ZURUECKGENOMMEN WIRD NUR, WAS DIE HANDLUNG GEAENDERT HAT UND WAS NOCH SO STEHT. Hat jemand ein
    ' Bild danach anders markiert, auch im Betrachter, bleibt diese spaetere Entscheidung stehen.
    '
    ' Geschrieben wird ueber dieselben Wege wie beim Setzen, Beistelldateien und Server ziehen also
    ' mit. Der Verlauf lebt nur in der Sitzung.
    '
    ' GEMERKT WIRD DER PFAD, nicht die Kachel: nach einem Ordnerwechsel oder Umbenennen stehen fuer
    ' dieselben Dateien neue Kacheln da. Was seitdem umgezogen ist, meldet
    ' LibraryService.PathMoved; beim Zuruecknehmen wird der gemerkte Pfad nachgefuehrt. Was die
    ' Galerie gerade nicht zeigt, wird im Hintergrund nachgesehen (Platte und Katalog).

    Partial Public Class GalleryViewModel

        Private Enum MarkKind
            Rating
            Favorite
            ColorLabel
            PickState
        End Enum

        Private NotInheritable Class MarkChange
            ''' <summary>Die Kachel, an der markiert wurde. Fuer ein lokales Bild zaehlt der Pfad.</summary>
            Public Property Item As ImageItem
            Public Property FilePath As String
            Public Property VariantId As String = ""
            ''' <summary>So viele Umzuege waren beim Markieren schon bekannt.</summary>
            Public Property MoveCount As Integer

            Public ReadOnly Property ItemPath As String
                Get
                    Return VariantKey.Make(FilePath, VariantId)
                End Get
            End Property

            Public Property Kind As MarkKind
            Public Property Before As Object
            Public Property After As Object
        End Class

        Private Const MaximumMarkSteps As Integer = 100

        Private ReadOnly _markUndo As New List(Of List(Of MarkChange))()
        Private ReadOnly _markRedo As New List(Of List(Of MarkChange))()
        ''' <summary>Der offene Schritt, solange eine Handlung mehrmals schreibt.</summary>
        Private _openMarkStep As List(Of MarkChange)

        ''' <summary>Laeuft gerade ein Zuruecknehmen? Ein zweites wartet nicht, es entfaellt.</summary>
        Private _isMovingMarks As Boolean

        ''' <summary>Alle Umzuege der Sitzung seit dem ersten gemerkten Schritt, in ihrer Reihenfolge;
        ''' nur unter der Sperre der Liste.</summary>
        Private ReadOnly _movedPaths As New List(Of (OldPath As String, NewPath As String))()

        Private Sub OnPathMoved(sender As Object, move As (OldPath As String, NewPath As String))
            SyncLock _movedPaths
                _movedPaths.Add(move)
            End SyncLock
        End Sub

        Public ReadOnly Property CanUndoMarks As Boolean
            Get
                Return _markUndo.Count > 0
            End Get
        End Property

        ''' <summary>Fasst alles, was <paramref name="action"/> markiert, zu einem Schritt zusammen.</summary>
        Private Sub RunAsMarkStep(action As Action)
            If _openMarkStep IsNot Nothing Then
                action()
                Return
            End If
            _openMarkStep = New List(Of MarkChange)()
            Try
                action()
            Finally
                Dim finished = _openMarkStep
                _openMarkStep = Nothing
                PushMarkStep(finished)
            End Try
        End Sub

        ''' <summary>Merkt sich den alten Stand. VOR dem Setzen rufen: der alte Wert kommt vom
        ''' Element, ausser der Aufrufer reicht ihn herein.</summary>
        Private Sub RecordMarks(kind As MarkKind, items As IEnumerable(Of ImageItem), after As Object,
                                Optional beforeOf As Func(Of ImageItem, Object) = Nothing)
            Dim changes As New List(Of MarkChange)()
            Dim moveCount As Integer
            SyncLock _movedPaths
                If _markUndo.Count = 0 AndAlso _markRedo.Count = 0 AndAlso _openMarkStep Is Nothing Then _movedPaths.Clear()
                moveCount = _movedPaths.Count
            End SyncLock
            For Each item In items
                If item Is Nothing Then Continue For
                item.MarkEdits += 1
                Dim before = If(beforeOf Is Nothing, MarkValueOf(item, kind), beforeOf(item))
                If Object.Equals(before, after) Then Continue For
                changes.Add(New MarkChange With {.Item = item, .FilePath = item.FilePath, .VariantId = item.VariantId, .MoveCount = moveCount,
                                                 .Kind = kind, .Before = before, .After = after})
            Next
            If _openMarkStep IsNot Nothing Then
                _openMarkStep.AddRange(changes)
            Else
                PushMarkStep(changes)
            End If
        End Sub

        Private Sub PushMarkStep(changes As List(Of MarkChange))
            If changes.Count = 0 Then Return
            _markRedo.Clear()
            _markUndo.Add(changes)
            If _markUndo.Count > MaximumMarkSteps Then _markUndo.RemoveAt(0)
        End Sub

        Private Shared Function MarkValueOf(item As ImageItem, kind As MarkKind) As Object
            Select Case kind
                Case MarkKind.Rating : Return item.Rating
                Case MarkKind.Favorite : Return item.IsFavorite
                Case MarkKind.ColorLabel : Return If(item.ColorLabel, "")
                Case Else : Return item.PickState
            End Select
        End Function

        ''' <summary>STRG+Z in der Galerie.</summary>
        Public Function UndoMarks() As Task
            Return MoveMarkStepAsync(_markUndo, _markRedo,
                                     LocalizationService.T("Nichts zum Zurücknehmen"),
                                     LocalizationService.T("Markierung zurückgenommen, Bilder: {0}"))
        End Function

        ''' <summary>STRG+Y in der Galerie.</summary>
        Public Function RedoMarks() As Task
            Return MoveMarkStepAsync(_markRedo, _markUndo,
                                     LocalizationService.T("Nichts zum Wiederherstellen"),
                                     LocalizationService.T("Markierung wiederhergestellt, Bilder: {0}"))
        End Function

        Private Function MovesSoFar() As List(Of (OldPath As String, NewPath As String))
            SyncLock _movedPaths
                Return _movedPaths.ToList()
            End SyncLock
        End Function

        ''' <summary>Die Kacheln der Galerie nach ihrem Schluessel.</summary>
        Private Function LiveItemsByPath() As Dictionary(Of String, ImageItem)
            Dim live As New Dictionary(Of String, ImageItem)(PathIdentity.Comparer)
            For Each item In _allItems
                If item IsNot Nothing AndAlso Not String.IsNullOrEmpty(item.ItemPath) Then live(item.ItemPath) = item
            Next
            Return live
        End Function

        Private Async Function MoveMarkStepAsync(source As List(Of List(Of MarkChange)), target As List(Of List(Of MarkChange)),
                                                 nothingText As String, doneText As String) As Task
            If CatalogInputQueue.Defer(Function() MoveMarkStepAsync(source, target, nothingText, doneText)) Then Return
            If _isMovingMarks Then Return
            If source.Count = 0 Then
                StatusText = nothingText
                Return
            End If
            Dim changes = source(source.Count - 1)
            _isMovingMarks = True
            Try
                Dim live = LiveItemsByPath()
                Dim stored As Dictionary(Of String, LibraryImageMeta) = Nothing
                Dim unreachable As String = Nothing
                Dim moves = MovesSoFar()
                Dim lookedUp As New HashSet(Of String)(PathIdentity.Comparer)
                ' Zieht waehrend des Nachsehens noch etwas um oder wechselt der Ordner, gilt das
                ' Gelesene nicht mehr oder reicht nicht: noch einmal.
                While changes.Any(Function(c) c.MoveCount < moves.Count OrElse
                                              Not (c.Item.IsRemoteAsset OrElse live.ContainsKey(c.ItemPath) OrElse lookedUp.Contains(c.ItemPath)))
                    Dim shown = New HashSet(Of String)(live.Keys, PathIdentity.Comparer)
                    Dim known = moves
                    stored = Nothing
                    unreachable = Nothing
                    Await Task.Run(Sub()
                                       FollowMoves(changes, known)
                                       stored = ReadStoredMarks(changes.Where(Function(c) Not c.Item.IsRemoteAsset AndAlso Not shown.Contains(c.ItemPath)), unreachable)
                                   End Sub)
                    ' Inzwischen neu markiert: dann ist dieser Schritt nicht mehr der letzte.
                    If source.Count = 0 OrElse source(source.Count - 1) IsNot changes Then Return
                    lookedUp.Clear()
                    lookedUp.UnionWith(changes.Where(Function(c) Not shown.Contains(c.ItemPath)).Select(Function(c) c.ItemPath))
                    live = LiveItemsByPath()
                    moves = MovesSoFar()
                End While
                ' Auf einem getrennten Laufwerk bleibt der Schritt stehen, bis es wieder da ist.
                If unreachable IsNot Nothing Then
                    StatusText = DriveUnreachableText
                    Return
                End If

                Dim resolved As New List(Of MarkChange)()
                For Each change In changes
                    Dim item As ImageItem = Nothing
                    Dim meta As LibraryImageMeta = Nothing
                    Dim current As Object
                    If live.TryGetValue(change.ItemPath, item) Then
                        current = MarkValueOf(item, change.Kind)
                    ElseIf change.Item.IsRemoteAsset Then
                        item = change.Item
                        current = MarkValueOf(item, change.Kind)
                    ElseIf stored IsNot Nothing AndAlso stored.TryGetValue(change.ItemPath, meta) Then
                        current = MarkValueOf(meta, change.Kind)
                    Else
                        Continue For
                    End If
                    If Not Object.Equals(current, change.After) Then Continue For
                    resolved.Add(New MarkChange With {.Item = If(item, change.Item), .FilePath = change.FilePath, .VariantId = change.VariantId,
                                                      .MoveCount = change.MoveCount, .Kind = change.Kind,
                                                      .Before = change.After, .After = change.Before})
                Next
                If RefuseOffline(resolved.Where(Function(c) live.ContainsKey(c.ItemPath)).Select(Function(c) c.Item)) Then Return

                source.RemoveAt(source.Count - 1)
                If resolved.Count = 0 Then
                    StatusText = LocalizationService.T("Inzwischen anders markiert, nichts geändert")
                    Return
                End If
                Using CatalogFileBatch.Collect(resolved.Where(Function(c) Not c.Item.IsRemoteAsset).Select(Function(c) c.ItemPath))
                    For Each group In resolved.GroupBy(Function(c) (c.Kind, c.After))
                        WriteMarks(group.Key.Kind, group.Key.After, group.ToList())
                    Next
                End Using
                target.Add(resolved)

                Me.RaisePropertyChanged(NameOf(SelectedRating))
                Me.RaisePropertyChanged(NameOf(SelectedIsFavorite))
                If resolved.Any(Function(c) ListDependsOn(c.Kind)) Then
                    FilterAndSort()
                Else
                    RefreshStackLeads(resolved.Where(Function(c) c.Kind = MarkKind.PickState).Select(Function(c) c.Item))
                End If
                StatusText = String.Format(Globalization.CultureInfo.CurrentCulture, doneText,
                                           resolved.Select(Function(c) c.ItemPath).Distinct(PathIdentity.Comparer).Count())
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.MoveMarkStep", ex)
            Finally
                _isMovingMarks = False
            End Try
        End Function

        ''' <summary>Fuehrt die gemerkten Pfade nach: was seit dem Markieren umbenannt oder verschoben
        ''' wurde, einzeln oder mit seinem Ordner, in der Reihenfolge der Umzuege.</summary>
        Private Shared Sub FollowMoves(changes As List(Of MarkChange), moves As List(Of (OldPath As String, NewPath As String)))
            For Each change In changes
                If Not change.Item.IsRemoteAsset Then
                    For i = change.MoveCount To moves.Count - 1
                        Dim oldPath = moves(i).OldPath
                        If String.Equals(change.FilePath, oldPath, PathIdentity.Comparison) Then
                            change.FilePath = moves(i).NewPath
                        ElseIf change.FilePath.Length > oldPath.Length AndAlso
                               change.FilePath(oldPath.Length) = Path.DirectorySeparatorChar AndAlso
                               change.FilePath.StartsWith(oldPath, PathIdentity.Comparison) Then
                            change.FilePath = moves(i).NewPath & change.FilePath.Substring(oldPath.Length)
                        End If
                    Next
                End If
                change.MoveCount = moves.Count
            Next
        End Sub

        ''' <summary>Der Stand im Katalog fuer Bilder, die die Galerie gerade nicht zeigt. Eine
        ''' Datei, die es nicht mehr gibt, fehlt im Ergebnis: fuer sie entsteht keine Katalogzeile.
        ''' Liegt eine auf einem nicht erreichbaren Laufwerk, steht ihr Pfad in
        ''' <paramref name="unreachable"/>. Gehoert auf einen Hintergrundfaden.</summary>
        Private Shared Function ReadStoredMarks(changes As IEnumerable(Of MarkChange), ByRef unreachable As String) As Dictionary(Of String, LibraryImageMeta)
            Dim paths As New List(Of String)()
            For Each change In changes
                If OfflineVolumes.IsUnreachable(change.FilePath) Then
                    unreachable = change.FilePath
                    Return Nothing
                End If
                If File.Exists(change.FilePath) Then paths.Add(change.ItemPath)
            Next
            Dim result = LibraryService.Instance.GetMetaForPaths(paths)
            For Each path In paths
                If Not result.ContainsKey(path) Then result(path) = New LibraryImageMeta With {.FilePath = path}
            Next
            Return result
        End Function

        Private Shared Function MarkValueOf(meta As LibraryImageMeta, kind As MarkKind) As Object
            Select Case kind
                Case MarkKind.Rating : Return meta.Rating
                Case MarkKind.Favorite : Return meta.IsFavorite
                Case MarkKind.ColorLabel : Return If(meta.ColorLabel, "")
                Case Else : Return meta.PickState
            End Select
        End Function

        ''' <summary>Haengt Auswahl oder Reihenfolge der Kacheln gerade an dieser Markierung? Anders
        ''' als beim Setzen zaehlen hier auch die Filter nach Sternen und Herz: wer eine Markierung
        ''' zuruecknimmt, will das Bild wiedersehen, das sie aus der Liste genommen hat.</summary>
        Private Function ListDependsOn(kind As MarkKind) As Boolean
            Select Case kind
                Case MarkKind.Rating : Return _filterRatings.Count > 0 OrElse _sortMode = "Rating"
                Case MarkKind.Favorite : Return _filterFavorite <> "All" OrElse _sortMode = "Favorite"
                Case MarkKind.ColorLabel : Return _filterColorLabels.Count > 0
                Case Else : Return _filterRejected <> "Show"
            End Select
        End Function

        ''' <summary>Setzt einen Wert an allen Elementen und schreibt ihn auf dem Weg, den auch das
        ''' Setzen nimmt: lokal in Katalog und Beistelldateien, am Server einzeln. Lokal zaehlt der
        ''' gemerkte Pfad, die Kachel kann noch den alten tragen.</summary>
        Private Sub WriteMarks(kind As MarkKind, value As Object, changes As List(Of MarkChange))
            Dim library = LibraryService.Instance
            For Each change In changes
                change.Item.MarkEdits += 1
            Next
            Select Case kind
                Case MarkKind.Rating
                    Dim rating = CInt(value)
                    For Each change In changes
                        change.Item.Rating = rating
                    Next
                    Dim localPaths = changes.Where(Function(c) Not c.Item.IsImmichAsset).Select(Function(c) c.ItemPath).ToList()
                    If localPaths.Count > 0 Then library.SetRatingForMany(localPaths, rating, syncToXmp:=True)
                    For Each change In changes.Where(Function(c) c.Item.IsImmichAsset)
                        PersistRating(change.Item, rating, CInt(change.Before))
                    Next
                Case MarkKind.Favorite
                    Dim favorite = CBool(value)
                    For Each change In changes
                        change.Item.IsFavorite = favorite
                        If change.Item.IsRemoteAsset Then
                            PersistFavorite(change.Item, favorite, CBool(change.Before))
                        Else
                            library.SetFavorite(change.ItemPath, favorite)
                        End If
                    Next
                Case MarkKind.ColorLabel
                    Dim label = CStr(value)
                    For Each change In changes
                        change.Item.ColorLabel = label
                    Next
                    library.SetColorLabelForMany(changes.Select(Function(c) c.ItemPath), label, syncToXmp:=True)
                Case MarkKind.PickState
                    Dim state = CInt(value)
                    For Each change In changes
                        change.Item.PickState = state
                    Next
                    library.SetPickStateForMany(changes.Select(Function(c) c.ItemPath), state, syncToXmp:=True)
                    RefreshFolderCoversFor(changes.Select(Function(c) c.ItemPath))
            End Select
        End Sub
    End Class

End Namespace
