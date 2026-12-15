Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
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

    Partial Public Class GalleryViewModel

        Private Enum MarkKind
            Rating
            Favorite
            ColorLabel
            PickState
        End Enum

        Private NotInheritable Class MarkChange
            Public Property Item As ImageItem
            Public Property Kind As MarkKind
            Public Property Before As Object
            Public Property After As Object
        End Class

        Private Const MaximumMarkSteps As Integer = 100

        Private ReadOnly _markUndo As New List(Of List(Of MarkChange))()
        Private ReadOnly _markRedo As New List(Of List(Of MarkChange))()
        ''' <summary>Der offene Schritt, solange eine Handlung mehrmals schreibt.</summary>
        Private _openMarkStep As List(Of MarkChange)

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
            For Each item In items
                If item Is Nothing Then Continue For
                Dim before = If(beforeOf Is Nothing, MarkValueOf(item, kind), beforeOf(item))
                If Object.Equals(before, after) Then Continue For
                changes.Add(New MarkChange With {.Item = item, .Kind = kind, .Before = before, .After = after})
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

        ''' <summary>Der Stand im Katalog, fuer ein Bild, das die Galerie gerade nicht zeigt.</summary>
        Private Shared Function StoredMarkValue(path As String, kind As MarkKind) As Object
            Select Case kind
                Case MarkKind.Rating : Return LibraryService.Instance.GetRating(path)
                Case MarkKind.Favorite : Return LibraryService.Instance.GetFavorite(path)
                Case MarkKind.ColorLabel : Return If(LibraryService.Instance.GetColorLabel(path), "")
                Case Else : Return LibraryService.Instance.GetPickState(path)
            End Select
        End Function

        ''' <summary>STRG+Z in der Galerie.</summary>
        Public Sub UndoMarks()
            MoveMarkStep(_markUndo, _markRedo,
                         LocalizationService.T("Nichts zum Zurücknehmen"),
                         LocalizationService.T("Markierung zurückgenommen, Bilder: {0}"))
        End Sub

        ''' <summary>STRG+Y in der Galerie.</summary>
        Public Sub RedoMarks()
            MoveMarkStep(_markRedo, _markUndo,
                         LocalizationService.T("Nichts zum Wiederherstellen"),
                         LocalizationService.T("Markierung wiederhergestellt, Bilder: {0}"))
        End Sub

        Private Sub MoveMarkStep(source As List(Of List(Of MarkChange)), target As List(Of List(Of MarkChange)),
                                 nothingText As String, doneText As String)
            If source.Count = 0 Then
                StatusText = nothingText
                Return
            End If
            Dim changes = source(source.Count - 1)

            ' Nach einem Ordnerwechsel stehen fuer dieselben Dateien neue Elemente da.
            Dim live As New Dictionary(Of String, ImageItem)(PathIdentity.Comparer)
            For Each item In _allItems
                If item IsNot Nothing AndAlso Not String.IsNullOrEmpty(item.ItemPath) Then live(item.ItemPath) = item
            Next
            Dim resolved As New List(Of MarkChange)()
            For Each change In changes
                Dim item As ImageItem = Nothing
                Dim current As Object
                If live.TryGetValue(change.Item.ItemPath, item) Then
                    current = MarkValueOf(item, change.Kind)
                ElseIf change.Item.IsRemoteAsset Then
                    item = change.Item
                    current = MarkValueOf(item, change.Kind)
                Else
                    item = change.Item
                    ' Geloescht oder anderswo umbenannt: keine Katalogzeile fuer eine Datei anlegen,
                    ' die es nicht gibt. Auf einem getrennten Laufwerk entscheidet RefuseOffline.
                    If Not item.IsOffline AndAlso Not File.Exists(item.FilePath) Then Continue For
                    current = StoredMarkValue(item.ItemPath, change.Kind)
                End If
                If Not Object.Equals(current, change.After) Then Continue For
                resolved.Add(New MarkChange With {.Item = item, .Kind = change.Kind, .Before = change.After, .After = change.Before})
            Next
            ' Auf einem getrennten Laufwerk bleibt der Schritt stehen, bis es wieder da ist.
            If RefuseOffline(resolved.Select(Function(c) c.Item)) Then Return

            source.RemoveAt(source.Count - 1)
            If resolved.Count = 0 Then
                StatusText = LocalizationService.T("Inzwischen anders markiert, nichts geändert")
                Return
            End If
            For Each group In resolved.GroupBy(Function(c) (c.Kind, c.After))
                WriteMarks(group.Key.Kind, group.Key.After, group.ToList())
            Next
            target.Add(resolved)

            Me.RaisePropertyChanged(NameOf(SelectedRating))
            Me.RaisePropertyChanged(NameOf(SelectedIsFavorite))
            If resolved.Any(Function(c) ListDependsOn(c.Kind)) Then FilterAndSort()
            StatusText = String.Format(Globalization.CultureInfo.CurrentCulture, doneText,
                                       resolved.Select(Function(c) c.Item).Distinct().Count())
        End Sub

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
        ''' Setzen nimmt: lokal gesammelt in Katalog und Beistelldateien, am Server einzeln.</summary>
        Private Sub WriteMarks(kind As MarkKind, value As Object, changes As List(Of MarkChange))
            Dim paths = changes.Select(Function(c) c.Item.ItemPath).ToList()
            Select Case kind
                Case MarkKind.Rating
                    Dim rating = CInt(value)
                    For Each change In changes
                        change.Item.Rating = rating
                    Next
                    Dim localPaths = changes.Where(Function(c) Not c.Item.IsImmichAsset).Select(Function(c) c.Item.ItemPath).ToList()
                    If localPaths.Count > 0 Then LibraryService.Instance.SetRatingForMany(localPaths, rating, syncToXmp:=True)
                    For Each change In changes.Where(Function(c) c.Item.IsImmichAsset)
                        PersistRating(change.Item, rating, CInt(change.Before))
                    Next
                Case MarkKind.Favorite
                    Dim favorite = CBool(value)
                    For Each change In changes
                        change.Item.IsFavorite = favorite
                        PersistFavorite(change.Item, favorite, CBool(change.Before))
                    Next
                Case MarkKind.ColorLabel
                    Dim label = CStr(value)
                    For Each change In changes
                        change.Item.ColorLabel = label
                    Next
                    LibraryService.Instance.SetColorLabelForMany(paths, label, syncToXmp:=True)
                Case MarkKind.PickState
                    Dim state = CInt(value)
                    For Each change In changes
                        change.Item.PickState = state
                    Next
                    LibraryService.Instance.SetPickStateForMany(paths, state, syncToXmp:=True)
            End Select
        End Sub
    End Class

End Namespace
