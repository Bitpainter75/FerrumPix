Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Der Hinweis "Der Filter blendet alle Bilder aus" mit dem Knopf zum Zuruecksetzen.
    '
    ' Er steht da, wenn die Ansicht Bilder hat, der Filterknopf aber keines davon uebrig laesst.
    ' Kein Hinweis in einem wirklich leeren Ordner und keiner, wenn schon der Suchtext nichts
    ' findet: "Alle Filter zuruecksetzen" braechte dann kein Bild zurueck.
    '
    ' KEIN AUFBLITZEN. Solange die Ansicht noch gefuellt wird (Katalog, Platte, Unterordner,
    ' Metadaten, Server), erscheint er nicht: das naechste Bild kann durch den Filter kommen, und
    ' Sterne aus der Datei stehen erst nach dem Einlesen fest. Steht er schon da, nimmt ihn ein
    ' Nachlauf nicht weg; das tut nur ein Bild, das wieder zu sehen ist, oder ein Wechsel der
    ' Ansicht (BeginNewFolderThumbnailScope).

    Partial Public Class GalleryViewModel

        ''' <summary>Das Ergebnis des letzten Filterlaufs: Bilder da, alle weggefiltert.</summary>
        Private _filterHidesAllImages As Boolean

        Private _filteredEmptyShown As Boolean

        ''' <summary>Die laufenden Fuellungen der offenen Ansicht. Die Nummer der Ansicht gehoert
        ''' dazu: das Ende eines Laufs aus der verlassenen Ansicht zaehlt nicht mehr.</summary>
        Private _viewFills As Integer
        Private _viewFillGeneration As Integer

        Public ReadOnly Property IsFilteredEmptyHintVisible As Boolean
            Get
                Return _filteredEmptyShown AndAlso Not IsMapView
            End Get
        End Property

        ''' <summary>Stehen Unterordner in der Ansicht, rueckt der Hinweis an den unteren Rand und
        ''' verdeckt ihre Kacheln nicht. ".." allein zaehlt nicht.</summary>
        Public ReadOnly Property IsFilteredEmptyHintLow As Boolean
            Get
                Return Items.Any(Function(i) i IsNot Nothing AndAlso i.IsFolder AndAlso Not i.IsParentFolderEntry)
            End Get
        End Property

        ''' <summary>Laesst der Filterknopf von den Bildern in <paramref name="source"/> keines
        ''' uebrig, obwohl Suchtext und geoeffnete Serie welche durchlassen? Liest nur; laeuft bei
        ''' grossem Bestand im Hintergrund. Durchsucht wird allein im seltenen Fall ohne Bild, und
        ''' nur bis zum ersten Treffer.</summary>
        Private Function FilterHidesAllImages(source As IEnumerable(Of ImageItem), filteredList As List(Of ImageItem)) As Boolean
            If Not HasActiveFilter OrElse filteredList.Any(Function(i) i.IsImage) Then Return False
            Dim candidates = source.Where(Function(i) i IsNot Nothing AndAlso i.IsImage)
            Dim focused = _focusedStackPaths
            If focused IsNot Nothing Then candidates = candidates.Where(Function(i) focused.Contains(If(i.FilePath, "")))
            Dim favoriteButtonPaths = _favoriteButtonFilterPaths
            If favoriteButtonPaths IsNot Nothing Then candidates = candidates.Where(Function(i) PassesFavoriteButtonFilter(i, favoriteButtonPaths))
            Return PassingSearchText(candidates).Any()
        End Function

        ''' <summary>Uebernimmt das Ergebnis eines Filterlaufs. Auf dem Anzeigefaden, nach dem
        ''' Austausch der Liste.</summary>
        Private Sub NoteFilterResult(hidesAllImages As Boolean)
            _filterHidesAllImages = hidesAllImages
            UpdateFilteredEmptyHint()
            If _filteredEmptyShown Then Me.RaisePropertyChanged(NameOf(IsFilteredEmptyHintLow))
        End Sub

        Private Sub UpdateFilteredEmptyHint()
            Dim shown = _filterHidesAllImages AndAlso (_filteredEmptyShown OrElse (_viewFills = 0 AndAlso Not _isLoading))
            If shown = _filteredEmptyShown Then Return
            _filteredEmptyShown = shown
            Me.RaisePropertyChanged(NameOf(IsFilteredEmptyHintLow))
            Me.RaisePropertyChanged(NameOf(IsFilteredEmptyHintVisible))
        End Sub

        ''' <summary>Eine neue Ansicht beginnt: nichts gefuellt, kein Hinweis, und was fuer die
        ''' verlassene noch laeuft, zaehlt nicht mehr.</summary>
        Private Sub ResetFilteredEmptyHint()
            _viewFillGeneration += 1
            _viewFills = 0
            _filterHidesAllImages = False
            IsLoading = False
            UpdateFilteredEmptyHint()
        End Sub

        ''' <summary>Haelt den Hinweis zurueck, bis <paramref name="run"/> zu Ende ist. Auf dem
        ''' Anzeigefaden rufen. Was der Lauf selbst noch an die Ansicht gibt, ist dann eingefuellt,
        ''' und was er anstoesst, hat sich schon selbst gemeldet.</summary>
        Private Sub HoldFilterHintDuring(run As Task)
            If run.IsCompleted Then Return
            Dim generation = _viewFillGeneration
            _viewFills += 1
            run.ContinueWith(
                Sub(finished)
                    Dispatcher.UIThread.Post(Sub()
                                                 If generation <> _viewFillGeneration Then Return
                                                 _viewFills -= 1
                                                 UpdateFilteredEmptyHint()
                                             End Sub)
                End Sub, TaskScheduler.Default)
        End Sub

    End Class

End Namespace
