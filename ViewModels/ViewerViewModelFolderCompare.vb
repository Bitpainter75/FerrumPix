Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports ReactiveUI
Imports FerrumPix.Services

Namespace ViewModels

    ' Der Ordnervergleich: ein eigener Modus des Bildvergleichs.
    '
    ' Zwei bis vier Ordner, je Ordner eine feste Flaeche (Ordner 1 in Flaeche 1 und so fort), und
    ' gezeigt werden nur Bilder, deren Name ohne Endung in ALLEN Ordnern vorkommt
    ' (Services.FolderCompareGroups). Gedacht fuer eine Serie, die in mehreren Fassungen
    ' entwickelt wurde, je Fassung ein Ordner: je Gruppe entscheiden, welches Bild bleibt.
    '
    ' Was hier anders ist als im gewoehnlichen Vergleich, gilt NUR, solange IsFolderCompare steht:
    ' - Jeder Bildwechsel (Tasten, Mausrad, Filmstreifen, Knoepfe, im Vollbild) wechselt alle
    '   Flaechen gemeinsam auf die naechste bzw. vorige Gruppe. Keine Flaeche blaettert allein.
    ' - Keine Flaeche nimmt ein fremdes Bild an: kein Tauschen des Bezugs, kein Umschalten der
    '   Feldzahl, kein Setzen einer Flaeche von aussen (SetComparePane).
    ' - "Behalten, uebrige loeschen" auf einer Flaeche loescht die anderen Bilder der Gruppe ueber
    '   den gewoehnlichen Loeschweg (MainWindowViewModel.RequestDeletePaths) mit EINER Rueckfrage,
    '   die die Dateinamen nennt.
    ' - Eine Gruppe, in der eine Datei fehlt (geloescht, auch von aussen), faellt beim naechsten
    '   Wechsel aus der Liste; gibt es keine mehr, endet der Vergleich und die Galerie kommt.
    '
    ' Die Liste des Betrachters (_folderPaths) und damit Filmstreifen und Zaehler fuehren je Gruppe
    ' das Bild aus Ordner 1; die Stelle in der Liste ist die Gruppe.
    Partial Public Class ViewerViewModel

        ''' <summary>Die Ordner des Ordnervergleichs in der Reihenfolge ihrer Flaechen; Nothing,
        ''' solange keiner laeuft.</summary>
        Private _folderCompareFolders As List(Of String)

        ''' <summary>Die Gruppen, je Gruppe ein Eintrag je Ordner an der Stelle des Ordners.</summary>
        Private _folderCompareGroups As New List(Of String())()

        ''' <summary>Laeuft der Ordnervergleich?</summary>
        Public ReadOnly Property IsFolderCompare As Boolean
            Get
                Return _isCompareMode AndAlso _folderCompareFolders IsNot Nothing
            End Get
        End Property

        ''' <summary>Der Umschalter zwischen zwei und vier Feldern gehoert zum gewoehnlichen
        ''' Vergleich; im Ordnervergleich bestimmt die Zahl der Ordner die Felder.</summary>
        Public ReadOnly Property ShowsCompareFieldCountToggle As Boolean
            Get
                Return _isCompareMode AndAlso _folderCompareFolders Is Nothing
            End Get
        End Property

        ''' <summary>Der runde Knopf zum Wechseln des Bezugsbildes; im Ordnervergleich sind die
        ''' Flaechen fest an ihre Ordner gebunden.</summary>
        Public ReadOnly Property ShowsSwapComparePanes As Boolean
            Get
                Return _folderCompareFolders Is Nothing
            End Get
        End Property

        ''' <summary>Wie viele Gruppen der Ordnervergleich noch hat; 0 ausserhalb.</summary>
        Public ReadOnly Property FolderCompareGroupCount As Integer
            Get
                Return If(IsFolderCompare, _folderCompareGroups.Count, 0)
            End Get
        End Property

        Private Sub RaiseFolderCompareState()
            For Each n In {NameOf(IsFolderCompare), NameOf(ShowsCompareFieldCountToggle),
                           NameOf(ShowsSwapComparePanes), NameOf(FolderCompareGroupCount)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        ''' <summary>Den Ordnervergleich oeffnen. <paramref name="groups"/> kommt aus
        ''' <see cref="FolderCompareGroups.Build"/> (der Aufrufer liest die Ordner im Hintergrund);
        ''' Nothing liest sie hier. False, wenn es keine vollstaendige Gruppe gibt; dann bleibt
        ''' der Betrachter, wie er war.</summary>
        Public Function OpenFolderCompare(folders As IReadOnlyList(Of String),
                                          Optional groups As IReadOnlyList(Of String()) = Nothing) As Boolean
            If folders Is Nothing Then Return False
            Dim distinctFolders = folders.Where(Function(f) Not String.IsNullOrWhiteSpace(f)).
                Distinct(PathIdentity.Comparer).ToList()
            If distinctFolders.Count <> folders.Count OrElse
               distinctFolders.Count < FolderCompareGroups.MinFolders OrElse
               distinctFolders.Count > FolderCompareGroups.MaxFolders Then Return False
            If groups Is Nothing Then groups = FolderCompareGroups.Build(distinctFolders)
            Dim usable = groups.Where(Function(g) g IsNot Nothing AndAlso g.Length = distinctFolders.Count AndAlso
                                                  g.All(Function(entry) EntryExists(entry))).ToList()
            If usable.Count = 0 Then Return False

            ' Erst das gewoehnliche Oeffnen (beendet einen laufenden Vergleich, baut Infopanel und
            ' Filmstreifen), dann der Zustand des Ordnervergleichs, dann die Flaechen: SetPaneEntry
            ' fragt schon nach den Ordnern, um sie im Namen zu nennen.
            WithZoomOfCompare(Sub() OpenImage(usable(0)(0), usable.Select(Function(g) g(0)).ToList()))
            ' Die Liste folgt nicht der Galerie und keinem Ordner: sie besteht aus den Gruppen.
            NoteListOrigin("", False)
            _folderCompareFolders = distinctFolders
            _folderCompareGroups = usable
            Dim fields = If(distinctFolders.Count > 2, 4, 2)
            ActivateCompare(usable(0), fields, Nothing)
            RaiseFolderCompareState()
            Return True
        End Function

        ''' <summary>Der Name auf einer Flaeche: im Ordnervergleich mit dem Namen ihres Ordners
        ''' davor, denn die Dateinamen sind dort in allen Flaechen gleich.</summary>
        Private Function ComparePaneDisplayName(paneIndex As Integer, entry As String) As String
            Dim name = EntryName(entry)
            If _folderCompareFolders Is Nothing OrElse name.Length = 0 OrElse
               paneIndex < 0 OrElse paneIndex >= _folderCompareFolders.Count Then Return name
            Dim folder = _folderCompareFolders(paneIndex).TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Dim folderName = IO.Path.GetFileName(folder)
            If String.IsNullOrEmpty(folderName) Then Return name
            Return IO.Path.Combine(folderName, name)
        End Function

        ''' <summary>Nimmt Gruppen heraus, in denen eine Datei fehlt, und zieht Liste und
        ''' Filmstreifen nach. True, wenn sich etwas geaendert hat.</summary>
        Private Function PruneFolderCompareGroups() As Boolean
            Dim complete = _folderCompareGroups.Where(Function(g) g.All(Function(entry) EntryExists(entry))).ToList()
            If complete.Count = _folderCompareGroups.Count Then Return False
            _folderCompareGroups = complete
            _folderPaths = complete.Select(Function(g) g(0)).ToList()
            LoadFilmstrip(reuseItems:=True)
            Me.RaisePropertyChanged(NameOf(FolderCompareGroupCount))
            Return True
        End Function

        ''' <summary>Der Bildwechsel im Ordnervergleich: <paramref name="idx"/> ist die Stelle in
        ''' der Liste, die der Weg des Blaetterns gewaehlt hat. Fehlt in einer Gruppe inzwischen
        ''' eine Datei, faellt sie heraus; stand die gewaehlte darunter, kommt die, die jetzt an
        ''' ihrer Stelle steht (am Ende ringsum).</summary>
        Private Sub ShowFolderCompareGroupAt(idx As Integer)
            Dim wanted = If(idx >= 0 AndAlso idx < _folderPaths.Count, _folderPaths(idx), Nothing)
            PruneFolderCompareGroups()
            If _folderCompareGroups.Count = 0 Then
                EndFolderCompareWithoutGroups()
                Return
            End If
            Dim index = If(wanted Is Nothing, -1,
                           _folderPaths.FindIndex(Function(p) String.Equals(p, wanted, PathIdentity.Comparison)))
            If index < 0 Then index = If(idx >= 0 AndAlso idx < _folderPaths.Count, idx, 0)
            ShowFolderCompareGroup(index)
        End Sub

        ''' <summary>Setzt ALLE Flaechen auf die Gruppe <paramref name="index"/>, jede auf das
        ''' Bild ihres Ordners. Was schon dasteht, bleibt samt geladenem Bild stehen.</summary>
        Private Sub ShowFolderCompareGroup(index As Integer)
            If index < 0 OrElse index >= _folderCompareGroups.Count Then Return
            Dim group = _folderCompareGroups(index)
            _compareLoadCounter += 1
            For i = 0 To _folderCompareFolders.Count - 1
                If Not String.Equals(_comparePanes(i).Path, group(i), PathIdentity.Comparison) Then
                    SetPaneEntry(_comparePanes(i), group(i))
                End If
            Next
            SetPinnedPath(group(0))
            _currentIndex = index
            ' Das aktive Feld bleibt das aktive; nur ein leeres (nach dem Ende einer Gruppe)
            ' nimmt den Fokus nicht.
            If _comparePanes(_focusedComparePane).IsEmpty Then _focusedComparePane = 0
            SyncComparePaneState()
            LoadCompareMarkers()
            For Each n In {NameOf(FocusedComparePane), NameOf(IsCompareLeftFocused), NameOf(IsCompareRightFocused),
                           NameOf(IsImagePinned), NameOf(PinnedFileName),
                           NameOf(PositionText), NameOf(CurrentFilmstripIndex)}
                Me.RaisePropertyChanged(n)
            Next
            MarkCurrentFilmstripItem()
            ShowDataOfFocusedPane()
            RaiseFullscreenImageChanged()
            If _isFitToWindow Then UpdateFitZoom()
            LoadCompareImages()
        End Sub

        ''' <summary>Keine vollstaendige Gruppe mehr: der Vergleich endet, und die Galerie kommt
        ''' zurueck, auf dem ersten Ordner.</summary>
        Private Sub EndFolderCompareWithoutGroups()
            Dim firstFolder = If(_folderCompareFolders IsNot Nothing AndAlso _folderCompareFolders.Count > 0,
                                 _folderCompareFolders(0), Nothing)
            ExitCompare(zurueckZumFokus:=False)
            _folderPaths = New List(Of String)()
            _currentIndex = 0
            LoadFilmstrip()
            InvalidatePendingBitmapLoad()
            CurrentImage = Nothing
            CurrentImagePath = ""
            CurrentFileName = ""
            Me.RaisePropertyChanged(NameOf(PositionText))
            _mainVm?.BackToGallery(firstFolder)
        End Sub

        ''' <summary>Nach dem Loeschen auf einer Flaeche: die Gruppe ist nicht mehr vollstaendig
        ''' und faellt heraus, es geht mit der Gruppe weiter, die jetzt an ihrer Stelle steht.</summary>
        Private Sub AfterDeleteInFolderCompare()
            ShowFolderCompareGroupAt(_currentIndex)
        End Sub

        ''' <summary>Darf auf dieser Flaeche "Behalten, uebrige loeschen" stehen? Nur im
        ''' Ordnervergleich, auf einer belegten Flaeche, und nur, wenn es etwas zu loeschen gibt.</summary>
        Public Function CanKeepComparePaneDeleteOthers(pane As Integer) As Boolean
            If Not IsFolderCompare OrElse pane < 0 OrElse pane >= _folderCompareFolders.Count Then Return False
            If _comparePanes(pane).IsEmpty Then Return False
            ' Das behaltene Bild muss noch auf der Platte liegen: ist es von aussen geloescht und
            ' steht nur noch seine alte Bitmap da, bliebe nach dem Loeschen der anderen keines.
            If Not IO.File.Exists(VariantKey.FileOf(_comparePanes(pane).Path)) Then Return False
            Return OtherFilesOfGroup(pane).Count > 0
        End Function

        ''' <summary>Die Dateien der gezeigten Gruppe ausser der auf <paramref name="pane"/>.</summary>
        Private Function OtherFilesOfGroup(pane As Integer) As List(Of String)
            Dim keep = VariantKey.FileOf(_comparePanes(pane).Path)
            Return VisibleComparePanes().
                Where(Function(p) p.Index <> pane AndAlso p.HasEntry).
                Select(Function(p) VariantKey.FileOf(p.Path)).
                Where(Function(f) Not String.Equals(f, keep, PathIdentity.Comparison) AndAlso IO.File.Exists(f)).
                Distinct(PathIdentity.Comparer).
                ToList()
        End Function

        ''' <summary>Das Bild auf <paramref name="pane"/> behalten und die anderen Bilder der Gruppe
        ''' loeschen: derselbe Weg wie jedes Loeschen der Anwendung (Papierkorb oder endgueltig nach
        ''' der Einstellung, Rechte nach FileOperationPolicy, Beistelldateien und Partner wie dort),
        ''' mit EINER Rueckfrage, die die Dateinamen nennt. Danach steht die naechste Gruppe da.</summary>
        Public Sub KeepComparePaneDeleteOthers(pane As Integer)
            If Not CanKeepComparePaneDeleteOthers(pane) Then Return
            Dim others = OtherFilesOfGroup(pane)
            ' Der Fokus geht auf das behaltene Bild: es ist das, was man gewaehlt hat, und die
            ' Einzelansicht des Betrachters zeigt dabei keines der Bilder, die gleich fehlen.
            FocusedComparePane = pane
            _mainVm.RequestDeletePaths(others, Sub() AfterDeleteInFolderCompare(), listFileNames:=True)
        End Sub

        ''' <summary>ENTER: dasselbe fuer das aktive Feld.</summary>
        Public Sub KeepFocusedComparePaneDeleteOthers()
            KeepComparePaneDeleteOthers(_focusedComparePane)
        End Sub

    End Class

End Namespace
