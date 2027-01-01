Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Globalization
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>
    ''' Der Zustand des Infopanels fuer EIN Bild oder fuer eine Auswahl.
    '''
    ''' Galerie, Betrachter und Editor haengen ALLE DREI hier: was die Leiste anzeigt, ist ueberall
    ''' dasselbe. Verschieden bleiben nur die LADEWEGE - der Betrachter wechselt dreistufig und holt
    ''' fuer Immich erst die Datei, der Editor rechnet sein Histogramm aus dem bearbeiteten Bild.
    ''' Wer seinen eigenen Weg mitbringt, stellt <see cref="OwnerLoadsDetails"/> und fuettert das
    ''' Panel ueber <see cref="SetOwnedPath"/>, <see cref="ApplyOwnedState"/> und
    ''' <see cref="ApplyOwnedTags"/>; die Galerie laedt selbst.
    '''
    ''' Geschrieben wird ueber den Katalog, genau wie im Betrachter. Das markierte Element bekommt
    ''' die Aenderung zusaetzlich direkt, sonst zeigte die Kachel daneben weiter den alten Stand.
    ''' </summary>
    Public Class InfoPanelViewModel
        Inherits ViewModelBase
        Implements IInfoSidebarPanel

        Private _item As ImageItem
        Private _path As String = ""
        Private _loadToken As Integer
        ' Bei Mehrfachauswahl stehen hier ALLE betroffenen Bilder. Bewertung, Herz, Etikett und
        ' Stichwoerter wirken dann auf jedes davon.
        Private _items As New List(Of ImageItem)()
        Private _isSummary As Boolean

        Private _exifInfo As ExifData = New ExifData()
        Private _histogramImage As Bitmap
        Private _rating As Integer
        Private _isFavorite As Boolean
        Private _colorLabel As String = ""
        Private _pickState As Integer
        Private _newTagText As String = ""
        Private _selectedTab As InfoSidebarTab = InfoSidebarTab.General
        Private _isVisible As Boolean
        Private _isOwnerViewActive As Boolean = True
        Private _placeholderText As String = ""
        Private _isAiTagging As Boolean
        Private _aiTaggingStatus As String = ""

        ''' <summary>Wartezeit vor dem Histogramm. Lang genug, dass Durchblaettern und das Aufbauen
        ''' einer Mehrfachauswahl keinen einzigen Decode ausloesen, kurz genug, dass es beim
        ''' Stehenbleiben sofort da ist.</summary>
        Private Const HistogramDelayMs As Integer = 300

        Public Sub New()
            Tags = New ObservableCollection(Of String)()
            AiTags = New ObservableCollection(Of AiImageTag)()
            TagSuggestions = New ObservableCollection(Of String)()

            SetInfoTabCommand = ReactiveCommand.Create(Of String)(AddressOf SetInfoTab)
            ' Offline (IsReadOnly) aendert keiner dieser Wege etwas: die Anzeige bleibt beim Stand
            ' des Katalogs, statt einen Wert zu zeigen, der nirgends ankommt.
            SetRatingCommand = ReactiveCommand.Create(Of String)(
                Sub(value)
                    If IsReadOnly Then Return
                    Dim number As Integer
                    If Integer.TryParse(value, number) Then Rating = If(_rating = number, 0, number)
                End Sub)
            ToggleFavoriteCommand = ReactiveCommand.Create(Sub() If Not IsReadOnly Then IsFavorite = Not IsFavorite)
            TogglePickedCommand = ReactiveCommand.Create(Sub() If Not IsReadOnly Then TogglePickState(1))
            ToggleRejectedCommand = ReactiveCommand.Create(Sub() If Not IsReadOnly Then TogglePickState(-1))
            ' Dieselbe Farbe noch einmal nimmt das Etikett weg - wie im Kontextmenue der Galerie.
            SetColorLabelCommand = ReactiveCommand.Create(Of String)(
                Sub(hex)
                    If IsReadOnly Then Return
                    ColorLabel = If(String.Equals(_colorLabel, If(hex, ""), StringComparison.OrdinalIgnoreCase), "", If(hex, ""))
                End Sub)
            AddTagCommand = ReactiveCommand.Create(AddressOf AddTag)
            RemoveTagCommand = ReactiveCommand.Create(Of String)(AddressOf RemoveTag)
            OpenTagSearchCommand = ReactiveCommand.Create(Of String)(Sub(tag) OpenTagSearch?.Invoke(tag))
            OpenAiTagSearchCommand = ReactiveCommand.Create(Of AiImageTag)(
                Sub(tag) OpenTagSearch?.Invoke(If(tag?.Canonical, "")))
            RemoveAiTagCommand = ReactiveCommand.Create(Of AiImageTag)(AddressOf RemoveAiTag)
            AnalyzeAiTagsCommand = ReactiveCommand.CreateFromTask(AddressOf AnalyzeAiTagsAsync)
            ScanFacesCommand = ReactiveCommand.CreateFromTask(AddressOf ScanFacesForImageAsync)
            MarkFaceCommand = ReactiveCommand.Create(
                Sub()
                    If CanMarkFace Then BeginMarkFace?.Invoke()
                End Sub)
            NavigatorPanCommand = ReactiveCommand.Create(Of Object)(
                Sub(p)
                    If TypeOf p Is Avalonia.Point Then RaiseEvent NavigatorPanRequested(Me, CType(p, Avalonia.Point))
                End Sub)

            ' Die Zeilenauswahl gilt anwendungsweit, und es gibt drei Leisten. Ohne dieses Abo
            ' zeigte nur die Ansicht, die beim Umschalten auf dem Schirm stand, den neuen Stand -
            ' die anderen beiden erst beim naechsten Bildwechsel. Kein Abmelden: es gibt genau
            ' drei Instanzen, alle so langlebig wie das Fenster (siehe InfoPanelRowSettings).
            AddHandler InfoPanelRowSettings.Changed, AddressOf RaiseRowVisibility
            AddHandler LocalizationService.LanguageChanged, AddressOf OnLanguageChanged
            ' Ebenso der Schalter, ob KI-Stichwörter übersetzt angezeigt werden.
            AddHandler AiTagLocalizationService.DisplayChanged, AddressOf OnLanguageChanged
        End Sub

        Private Sub OnLanguageChanged(sender As Object, e As EventArgs)
            ' DisplayText der Modelltreffer hängt an der UI-Sprache, die gespeicherten kanonischen
            ' Begriffe aber nicht. Die Liste neu zu bauen aktualisiert beides ohne neue Analyse.
            LoadAiTags()
        End Sub

        ''' <summary>Was beim Klick auf ein Stichwort geschehen soll. Die Galerie haengt sich hier
        ''' ein - das Panel selbst weiss nichts von Suchen.</summary>
        Public Property OpenTagSearch As Action(Of String)

        ''' <summary>Das Bild, dessen Daten das Panel zeigt. Nothing leert es.</summary>
        Public Sub ShowItem(item As ImageItem)
            Dim path = If(item Is Nothing, "", If(item.FilePath, ""))
            If Not _isSummary AndAlso String.Equals(path, _path, PathIdentity.Comparison) AndAlso _item Is item Then Return

            ' Jeder Wechsel macht laufende Hintergrundarbeit ungueltig. Ohne diese Marke setzte ein
            ' spaet zurueckkommender Lauf die Daten des VORHERIGEN Bildes ins Panel - genau der
            ' Fehler, den der Betrachter beim schnellen Blaettern im Filmstreifen hatte.
            Dim token = ResetPanel()

            _isSummary = False
            _items.Clear()
            If item IsNot Nothing Then _items.Add(item)
            WatchItems()
            _item = item
            _path = path

            ' Erst MELDEN, wenn der Pfad steht: IsSingleImage liest ihn. Wurde vorher gemeldet,
            ' rechnete die Anzeige noch mit dem leeren Pfad und blieb ausgeblendet - nach einer
            ' Mehrfachauswahl war der ganze Bereich weg.
            RaiseStateChanged()

            ' Personen gehoeren HIERHER, in den Einzelbild-Pfad. Sie zuerst in ShowItems einzuhaengen
            ' war falsch: bei genau EINEM Bild leitet ShowItems sofort auf ShowItem um und der
            ' Sammelpfad laeuft nie - der Abschnitt blieb leer, obwohl die Bibliothek die Personen
            ' kannte. Und genau ein Bild ist der einzige Fall, in dem er ueberhaupt etwas zeigt.
            LoadPeople()
            LoadPlace()

            If String.IsNullOrEmpty(_path) Then Return

            ' Betrachter und Editor holen die Aufnahmedaten selbst (siehe OwnerLoadsDetails).
            If OwnerLoadsDetails Then Return

            ' Sofort ein Stand des RICHTIGEN Bildes, damit nie die Angaben des vorherigen stehen
            ' bleiben. Ein Immich-Asset steht in keinem lokalen Katalog - dort kommt das, was das
            ' Element selbst weiss, und der Rest nach dem Holen der Datei.
            ' Gilt fuer JEDE Serverquelle, nicht nur fuer Immich: ein Serverbild steht in keinem
            ' lokalen Katalog, ein Katalogblick liefert dort nichts.
            ' Offline ist der Katalog der ganze Stand: ohne Blick auf die Datei, und
            ' LoadInBackground laesst sie ebenfalls in Ruhe.
            ExifInfo = If(item IsNot Nothing AndAlso item.IsRemoteAsset,
                          BuildFromItem(item),
                          ImageInfoService.BuildProvisionalFromCatalog(_path, readFileFacts:=Not IsReadOnly))
            Me.RaisePropertyChanged(NameOf(Name))
            LoadBaseData()
            LoadInBackground(token, _path, item)
        End Sub

        ''' <summary>Der Besitzer liefert Aufnahmedaten, Histogramm, Bewertung, Herz, Etikett und
        ''' Stichwoerter selbst; das Panel laedt dann nichts nach.
        '''
        ''' Betrachter und Editor stellen das ein, weil ihre LADEWEGE andere sind als der der
        ''' Galerie und es bleiben sollen: der Betrachter wechselt dreistufig (sofort ein
        ''' provisorischer Stand, dann die Aufnahmedaten, dann das Histogramm), holt fuer ein
        ''' Immich-Asset das Original in den Temp-Ordner und schreibt das Gelesene in den Katalog
        ''' zurueck; der Editor rechnet sein Histogramm aus dem BEARBEITETEN Bild und nicht aus der
        ''' Datei - sonst zeigte die Leiste die Tonwerte vor allen Reglern.
        '''
        ''' Gemeinsam bleibt alles, was die Leiste ANZEIGT: Reiter, Farbetikett, Personen, Ort und
        ''' der Zustand von Bewertung, Herz und Stichwoertern.</summary>
        Public Property OwnerLoadsDetails As Boolean

        ''' <summary>Die Wahl zwischen Histogramm, Waveform und RGB-Parade. Liegt hier, weil die
        ''' Leiste EIN Steuerelement fuer drei Ansichten ist - so lautet die Bindung ueberall
        ''' gleich (siehe <see cref="ScopeSelectionViewModel"/>).</summary>
        Public ReadOnly Property Scope As ScopeSelectionViewModel =
            New ScopeSelectionViewModel(Sub() OnScopeModeChanged())

        ''' <summary>Wie der BESITZER sein Analysebild neu rechnet. Betrachter und Editor tragen
        ''' das ein, weil ihre Quellen andere sind: der Editor nimmt das bearbeitete Bild, der
        ''' Betrachter seine Temp-Kopie. Nicht gesetzt heisst: die Galerie, und die laedt selbst
        ''' nach.</summary>
        Public Property ScopeRefresh As Action

        Private Sub OnScopeModeChanged()
            ' Das alte Bild sofort weg: es zeigt die vorherige Darstellung und waere bis zum
            ' Eintreffen des neuen eine Falschaussage. Das gilt auch fuer die Ansichten, die gerade
            ' nicht auf dem Schirm stehen - dort bleibt es dann leer, bis sie wieder dran sind.
            ScopeImage = Nothing
            ' Die Wahl gilt anwendungsweit, das Ereignis erreicht also alle drei Ansichten. Rechnen
            ' darf nur die, die jemand vor sich hat; die anderen holen es beim Wechsel nach.
            If Not IsPanelLive Then Return
            If OwnerLoadsDetails Then
                ScopeRefresh?.Invoke()
            Else
                Refresh()
            End If
        End Sub

        ''' <summary>Sagt dem Panel, welches Bild gerade gilt, ohne seine Ladewege anzustossen.
        '''
        ''' Der Betrachter wechselt den Pfad frueher, als er das Panel fuettert (erst kommt das Bild
        ''' auf die Buehne, dann laufen die Aufnahmedaten nach). Ohne diesen Weg haetten der
        ''' Histogramm-Block und die Reiterleiste in der Zwischenzeit noch am vorherigen Bild
        ''' gehangen - beim Wechsel von einem Bild auf ein VIDEO waere der Block sichtbar
        ''' geblieben.</summary>
        Public Sub SetOwnedPath(path As String)
            Dim wanted = If(path, "")
            If String.Equals(_path, wanted, PathIdentity.Comparison) Then Return
            _path = wanted
            ClearAiTaggingStatus()
            RaiseStateChanged()
        End Sub

        ''' <summary>Bewertung, Herz und Etikett setzen, OHNE sie zurueckzuschreiben. Fuer den
        ''' Besitzer beim Bildwechsel: er hat die Werte gerade erst gelesen, und der Weg ueber die
        ''' Eigenschaften loeste sofort ein Speichern desselben Wertes aus - beim Blaettern also je
        ''' Bild ein Schreibvorgang in Katalog oder Server. Ohne Markierung bleibt die bisherige stehen.</summary>
        Public Sub ApplyOwnedState(rating As Integer, favorite As Boolean, colorLabel As String,
                                   Optional pickState As Integer? = Nothing)
            ApplyRatingState(rating, favorite, colorLabel, If(pickState, _pickState))
        End Sub

        ''' <summary>Die Stichwoerter anzeigen, ohne sie zu schreiben. Gegenstueck zu
        ''' <see cref="ApplyOwnedState"/> fuer den Besitzer-Betrieb.</summary>
        ''' NICHT "tags" als Parametername: VB unterscheidet keine Gross- und Kleinschreibung, der
        ''' Parameter verdeckte die Eigenschaft Tags und Tags.Clear() leerte die Eingabe.
        Public Sub ApplyOwnedTags(loadedTags As IEnumerable(Of String))
            Dim wanted = If(loadedTags, Enumerable.Empty(Of String)()).ToList()
            Tags.Clear()
            For Each tag In wanted
                Tags.Add(tag)
            Next
            ' Viewer und Editor liefern ihre normalen Stichwörter selbst. Die KI-Tags liegen aber
            ' bewusst nur in der lokalen Bibliothek; daher hier nachziehen, damit der getrennte
            ' Bereich in allen drei Info-Leisten gleich erscheint.
            LoadAiTags()
            RefreshTagSuggestions()
        End Sub

        ''' <summary>Was das Element selbst ueber sich weiss - Name, Masse, Groesse. Fuer ein
        ''' Immich-Asset ist das alles, was ohne Herunterladen zu haben ist.</summary>
        Private Shared Function BuildFromItem(item As ImageItem) As ExifData
            Dim name = item.DisplayFileName
            ' Der Ordner NUR bei einem echten Dateipfad. Ein Immich-Asset traegt einen
            ' Pseudo-Pfad (immich://...), der auf keinem Datentraeger liegt - die Zeile bleibt
            ' dort leer und blendet sich aus.
            Dim ordner = ""
            If Not item.IsRemoteAsset AndAlso Not String.IsNullOrEmpty(item.FilePath) Then
                ordner = If(IO.Path.GetDirectoryName(item.FilePath), "")
            End If
            Dim data As New ExifData With {
                .FileName = name,
                .FolderPath = ordner,
                .FileType = IO.Path.GetExtension(name).TrimStart("."c).ToUpperInvariant()
            }
            If item.ImageWidth > 0 AndAlso item.ImageHeight > 0 Then
                data.ImageWidth = item.ImageWidth.ToString(CultureInfo.InvariantCulture)
                data.ImageHeight = item.ImageHeight.ToString(CultureInfo.InvariantCulture)
                data.AspectRatio = ImageInfoService.FormatAspectRatio(item.ImageWidth, item.ImageHeight)
                data.Megapixels = (item.ImageWidth * item.ImageHeight / 1000000.0).ToString("0.0", CultureInfo.InvariantCulture) & " MP"
            End If
            If item.FileSize > 0 Then data.FileSize = FormatSize(item.FileSize)
            Return data
        End Function

        ''' <summary>Mehrere Bilder auf einmal.
        '''
        ''' Gezeigt wird, was fuer ALLE gilt: eine kurze Uebersicht, dazu Bewertung, Herz und
        ''' Etikett nur dann gesetzt, wenn alle denselben Wert tragen, und von den Stichwoertern die
        ''' Schnittmenge. Eine Aenderung wirkt auf jedes markierte Bild.
        '''
        ''' Aufnahmedaten und Histogramm entfallen: sie beschreiben genau ein Bild, und eines von
        ''' zwoelf zu zeigen waere schlicht falsch.</summary>
        Public Sub ShowItems(items As IList(Of ImageItem))
            Dim images = If(items, New List(Of ImageItem)()).
                         Where(Function(i) i IsNot Nothing AndAlso Not i.IsFolder AndAlso Not i.IsParentFolderEntry).
                         ToList()
            If images.Count <= 1 Then
                ShowItem(images.FirstOrDefault())
                Return
            End If

            ResetPanel()
            _isSummary = True
            _items = images
            WatchItems()
            RaiseStateChanged()

            LoadSummaryBaseData()
            ' Der teure Teil - Stichwoerter und Uebersicht - nur bei offener Leiste. Zugeklappt
            ' sieht das niemand, und ShowItems laeuft bei JEDEM Auswahlwechsel der Galerie.
            ' Beim Aufklappen holt Refresh es nach.
            If IsPanelLive Then
                LoadSummaryTags()
                BuildSummary()
            End If
        End Sub

        ''' <summary>Alles zurueck auf Anfang und die laufende Hintergrundarbeit ungueltig machen.
        '''
        ''' Bei JEDEM Wechsel der Auswahl, nicht nur bei manchen: einzelne Reste stehen zu lassen
        ''' hat schon zweimal Angaben des vorherigen Standes gezeigt - erst das Histogramm, dann
        ''' eine allein stehende Reiter-Ueberschrift. Ein Zustand, der immer gleich beginnt, kann
        ''' das nicht.</summary>
        Private Function ResetPanel() As Integer
            Dim token = Interlocked.Increment(_loadToken)
            _isSummary = False
            _items = New List(Of ImageItem)()
            WatchItems()
            _item = Nothing
            _path = ""
            ' DER REITER BLEIBT STEHEN. Wer sich die EXIF-Daten ansieht und weiterblaettert, will
            ' die EXIF-Daten des naechsten Bildes sehen - und nicht bei jedem Klick wieder auf
            ' "Allgemein" landen. Zurueck faellt die Auswahl nur, wenn es den Reiter fuer das neue
            ' Bild gar nicht gibt (siehe RaisePeopleTabState).
            ScopeImage = Nothing
            ExifInfo = New ExifData()
            ' Auch der Ort - sonst steht bei einer Mehrfachauswahl der des zuletzt einzeln
            ' markierten Bildes weiter da, und der gilt dann fuer keines der markierten.
            _placeText = ""
            Tags.Clear()
            AiTags.Clear()
            ClearAiTaggingStatus()
            SummaryFacts.Clear()
            ApplyRatingState(0, False, "", 0)
            Return token
        End Function

        ''' <summary>Alles melden, was von Auswahl und Betriebsart abhaengt.</summary>
        Private Sub RaiseStateChanged()
            For Each propertyName In {NameOf(IsSummary), NameOf(IsSingleImage), NameOf(HasScope), NameOf(HasInfoContent),
                                      NameOf(Name), NameOf(IsInfoTabGeneral), NameOf(IsInfoTabExif),
                                      NameOf(IsInfoTabIptc), NameOf(IsInfoTabXmp), NameOf(IsInfoTabIcc),
                                      NameOf(IsInfoTabPeople), NameOf(HasPeopleTab), NameOf(ShowNoPeopleHint),
                                      NameOf(PlaceText), NameOf(HasPlace),
                                      NameOf(ShowPlaceRow), NameOf(IsReadOnly), NameOf(IsScopeFromThumbnail), NameOf(CanEditData), NameOf(ReadOnlyTip),
                                      NameOf(IsReadOnlyMissing), NameOf(IsReadOnlyDrive), NameOf(ReadOnlyHint),
                                      NameOf(CanAnalyzeAiTags)}
                Me.RaisePropertyChanged(propertyName)
            Next
        End Sub

        ''' <summary>Zeigt das Panel mehrere Bilder auf einmal?</summary>
        Public ReadOnly Property IsSummary As Boolean
            Get
                Return _isSummary
            End Get
        End Property

        ''' <summary>Genau ein Bild - dann gibt es Aufnahmedaten und Histogramm.</summary>
        Public ReadOnly Property IsSingleImage As Boolean
            Get
                Return Not _isSummary AndAlso Not String.IsNullOrEmpty(_path)
            End Get
        End Property

        ''' <summary>Ein Histogramm gibt es nur zu einem BILD. Ein Video hat keines: es wuerde einen
        ''' Standbild-Decode kosten, und ein leerer Kasten mit Ueberschrift sieht aus wie ein Fehler.
        ''' Deshalb entfaellt fuer Videos beides - das Rechnen und das Anzeigen.</summary>
        Public ReadOnly Property HasScope As Boolean
            Get
                Return ScopeSelectionViewModel.ShowInInfoSidebar AndAlso
                       IsSingleImage AndAlso Not VideoPreviewService.IsSupportedVideo(_path)
            End Get
        End Property

        ''' <summary>Ein paar Zahlen zur Auswahl, im selben Namen/Wert-Format wie die EXIF-Zeilen.</summary>
        Public ReadOnly Property SummaryFacts As New ObservableCollection(Of ExifTag)()

        ''' <summary>Bewertung, Herz und Etikett der Auswahl. Kostet nichts - die Werte stehen an den
        ''' Elementen selbst, es wird keine Datenbank gefragt.</summary>
        Private Sub LoadSummaryBaseData()
            Dim ratings = _items.Select(Function(i) i.Rating).Distinct().ToList()
            Dim favorites = _items.Select(Function(i) i.IsFavorite).Distinct().ToList()
            Dim labels = _items.Select(Function(i) If(i.ColorLabel, "")).Distinct().ToList()
            Dim picks = _items.Select(Function(i) i.PickState).Distinct().ToList()
            ApplyRatingState(If(ratings.Count = 1, ratings(0), 0),
                                favorites.Count = 1 AndAlso favorites(0),
                                If(labels.Count = 1, labels(0), ""),
                                If(picks.Count = 1, picks(0), 0))
        End Sub

        ''' <summary>Bewertung, Herz und Etikett aus den angezeigten Elementen NEU einlesen.
        '''
        ''' Es wird NICHTS geschrieben: die Werte kommen von den Elementen selbst.</summary>
        Public Sub ReloadRatingStateFromItems()
            If _items Is Nothing OrElse _items.Count = 0 Then Return
            LoadSummaryBaseData()
        End Sub

        ''' <summary>Die Elemente, an deren Meldungen das Panel gerade haengt.</summary>
        Private ReadOnly _watchedItems As New List(Of ImageItem)()

        ''' <summary>Laeuft gerade ein Schreibvorgang des Panels auf seine eigenen Elemente?
        ''' Dann ist die Auswahl waehrenddessen halb geschrieben, und ein Neueinlesen daraus
        ''' ergaebe einen Zustand, den niemand gewaehlt hat.</summary>
        Private _isWritingItems As Boolean

        ''' <summary>Das Panel hoert seinen Elementen ZU, statt auf Anstoesse von aussen zu warten.
        '''
        ''' Bewertung, Herz und Etikett lassen sich an vielen Stellen aendern: Sternemenue der
        ''' Fusszeile, Kontextmenue, Klick auf die Kachel, Ruecknahme nach einem abgelehnten
        ''' Immich-Schreibvorgang. Jeden dieser Wege daran zu erinnern, das Panel anzustossen, ist
        ''' eine Liste, die jemand vergisst - genau das ist beim Herz auf der Kachel passiert
        ''' (Nutzerbefund, nachdem die uebrigen Wege schon versorgt waren).
        '''
        ''' Die Elemente melden ihre Aenderung ohnehin, sonst zeigte die Kachel sie nicht. Wer
        ''' kuenftig einen neuen Weg baut, ist damit bauartbedingt versorgt.</summary>
        Private Sub WatchItems()
            For Each previous In _watchedItems
                RemoveHandler previous.PropertyChanged, AddressOf OnWatchedItemChanged
            Next
            _watchedItems.Clear()
            For Each current In _items
                If current Is Nothing Then Continue For
                AddHandler current.PropertyChanged, AddressOf OnWatchedItemChanged
                _watchedItems.Add(current)
            Next
        End Sub

        Private Sub OnWatchedItemChanged(sender As Object, e As ComponentModel.PropertyChangedEventArgs)
            ' Der eigene Schreibvorgang zaehlt nicht als Aenderung "von aussen": das Panel kennt
            ' den Wert bereits und meldet ihn selbst, sobald alle Elemente ihn tragen.
            If _isWritingItems Then Return
            Select Case e.PropertyName
                Case NameOf(ImageItem.Rating), NameOf(ImageItem.IsFavorite), NameOf(ImageItem.ColorLabel),
                     NameOf(ImageItem.PickState)
                    ReloadRatingStateFromItems()
                Case NameOf(ImageItem.PlaceCity), NameOf(ImageItem.PlaceCountry)
                    ' Bei einem Serverbild kommen die Aufnahmedaten erst mit dem Detail-Abruf, und
                    ' der haengt am Sichtbereich - der Ort trifft also womoeglich erst ein, wenn die
                    ' Leiste das Bild schon zeigt.
                    LoadPlace()
            End Select
        End Sub

        ''' <summary>Die Personen auf dem markierten Bild. Nur bei GENAU EINEM Bild - bei mehreren
        ''' waere jede Angabe eine Behauptung ueber alle, und anders als bei Stichwoertern ist die
        ''' Schnittmenge hier fast immer leer (selten stehen dieselben Menschen auf allen Bildern
        ''' einer Auswahl).
        '''
        ''' Auch UNBENANNTE Gruppen kommen mit: sie sind der Normalfall direkt nach einem Durchlauf,
        ''' und genau hier soll man ihnen einen Namen geben koennen.</summary>
        Public ReadOnly Property People As New ObservableCollection(Of PersonFaceEntry)() Implements IInfoSidebarPanel.People

        ''' <summary>Die schon vergebenen Namen fuer die Vorschlagsliste am Namensfeld. Denselben
        ''' Namen ein zweites Mal zu tippen macht aus einer Person zwei.</summary>
        Public ReadOnly Property PersonNameSuggestions As New ObservableCollection(Of String)() Implements IInfoSidebarPanel.PersonNameSuggestions

        ''' <summary>Steht auf dem Bild ueberhaupt jemand? Entscheidet zwischen der Gesichterliste
        ''' und dem Hinweis, dass niemand erkannt wurde - NICHT ueber den Reiter, siehe
        ''' <see cref="HasPeopleTab"/>.</summary>
        Public ReadOnly Property HasPeople As Boolean Implements IInfoSidebarPanel.HasPeople
            Get
                Return People.Count > 0
            End Get
        End Property

        Private _faceRecognitionOn As Boolean

        ''' <summary>Gibt es den Personen-Reiter? Bei eingeschalteter Erkennung und genau einem Bild
        ''' IMMER, auch wenn auf dem Bild niemand erkannt wurde.
        '''
        ''' Wer Bild fuer Bild Namen vergibt, blaettert mit offenem Reiter weiter. Hing der Reiter
        ''' an den Gesichtern, verschwand er bei jedem Bild ohne Gesicht, die Leiste sprang auf
        ''' "Allgemein", und beim naechsten Bild mit Gesichtern musste man ihn von Hand wieder
        ''' waehlen. Ohne Erkennung bleibt er weg: dort stuende nie etwas darin.</summary>
        Public ReadOnly Property HasPeopleTab As Boolean Implements IInfoSidebarPanel.HasPeopleTab
            Get
                Return _faceRecognitionOn AndAlso Not _isSummary AndAlso _items.Count = 1
            End Get
        End Property

        ''' <summary>Der Hinweis im offenen Reiter, wenn auf dem Bild keine Gesichter stehen. Was er
        ''' sagt, entscheiden die Schalter darunter: noch nicht gesucht, wird gerade gesucht,
        ''' niemand erkannt oder nicht lesbar.</summary>
        Public ReadOnly Property ShowNoPeopleHint As Boolean
            Get
                Return HasPeopleTab AndAlso People.Count = 0
            End Get
        End Property

        ' DIE SUCHE AM EINZELNEN BILD. "Niemand erkannt" ist nur wahr, wenn auch jemand gesucht hat;
        ' ein Bild aus einem Ordner, ueber den nie ein Durchlauf lief, sah sonst genauso aus wie
        ' eine Landschaft. Ob gesucht wurde, sagt der Scan-Vermerk (FaceScanRunner.NeedsScan).
        Private _needsFaceScan As Boolean
        Private _isFaceScanning As Boolean
        Private _faceScanUnreadable As Boolean
        Private _faceScanStatus As String = ""

        ''' <summary>Auf diesem Bild wurde noch nicht nach Personen gesucht: Hinweis und Knopf.</summary>
        Public ReadOnly Property ShowFaceScanOffer As Boolean
            Get
                Return ShowNoPeopleHint AndAlso _needsFaceScan AndAlso Not _isFaceScanning
            End Get
        End Property

        Public ReadOnly Property IsFaceScanning As Boolean
            Get
                Return ShowNoPeopleHint AndAlso _isFaceScanning
            End Get
        End Property

        ''' <summary>Gesucht, und niemand gefunden.</summary>
        Public ReadOnly Property ShowNobodyFound As Boolean
            Get
                Return ShowNoPeopleHint AndAlso Not _needsFaceScan AndAlso Not _isFaceScanning AndAlso Not _faceScanUnreadable
            End Get
        End Property

        ''' <summary>Die Suche konnte das Bild nicht lesen. Getrennt von "niemand erkannt": das
        ''' waere eine Aussage ueber das Bild, die keiner geprueft hat.</summary>
        Public ReadOnly Property ShowFaceScanUnreadable As Boolean
            Get
                Return ShowNoPeopleHint AndAlso _faceScanUnreadable AndAlso Not _isFaceScanning
            End Get
        End Property

        ''' <summary>Warum die Suche nicht begonnen hat (eine andere laeuft schon).</summary>
        Public ReadOnly Property FaceScanStatus As String
            Get
                Return _faceScanStatus
            End Get
        End Property

        Public ReadOnly Property HasFaceScanStatus As Boolean
            Get
                Return ShowNoPeopleHint AndAlso Not String.IsNullOrEmpty(_faceScanStatus)
            End Get
        End Property

        ''' <summary>Durchsucht genau dieses eine Bild. Derselbe Durchlauf wie der Knopf der Galerie,
        ''' nur mit einem Bild und ohne Zwang: ist es inzwischen durchsucht (ein Ordnerlauf kam
        ''' zuvor), zeigt die Leiste einfach dessen Ergebnis.</summary>
        Private Async Function ScanFacesForImageAsync() As Task
            If _isFaceScanning OrElse _items.Count <> 1 Then Return
            Dim target = _items(0)?.FilePath
            If String.IsNullOrWhiteSpace(target) Then Return

            _isFaceScanning = True
            _faceScanStatus = ""
            RaiseFaceScanState()
            Dim result As FaceScanResult = Nothing
            Try
                result = Await FaceScanRunner.RunAsync({target}).ConfigureAwait(True)
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.ScanFaces", ex)
            Finally
                _isFaceScanning = False
            End Try

            ' Inzwischen ein anderes Bild: dessen Zustand hat LoadPeople schon gesetzt.
            If _items.Count <> 1 OrElse Not String.Equals(_items(0)?.FilePath, target, PathIdentity.Comparison) Then
                RaiseFaceScanState()
                Return
            End If
            LoadPeople()
            If result Is Nothing Then
                _faceScanStatus = LocalizationService.T("Die Suche nach Personen ist fehlgeschlagen.")
            ElseIf result.BlockedByOtherWindow Then
                _faceScanStatus = LocalizationService.T("Ein anderes Fenster arbeitet gerade am Katalog")
            ElseIf result.NotStarted Then
                _faceScanStatus = LocalizationService.T("Es läuft bereits eine Suche")
            ElseIf result.Failed > 0 Then
                _faceScanUnreadable = True
            End If
            RaiseFaceScanState()
        End Function

        ' ── Gesicht von Hand markieren ───────────────────────────────────────────
        '
        ' Findet die Erkennung ein Gesicht nicht (Halbprofil, halb verdeckt, zu klein fuer den
        ' Werkswert der Mindestgroesse), zieht der Benutzer selbst ein Rechteck darum. Aufgezogen
        ' wird im BILD, nicht in der Leiste: deshalb startet die Leiste nur, und der Besitzer
        ' (Betrachter) uebernimmt Zeichnen, Abbruch und Eintragen. Galerie und Editor setzen
        ' BeginMarkFace nicht; dort steht der Knopf nicht.

        ''' <summary>Vom Besitzer gesetzt: startet das Aufziehen im Bild.</summary>
        Public Property BeginMarkFace As Action

        ''' <summary>Steht der Knopf "Gesicht markieren"? Bei eingeschalteter Erkennung, einem
        ''' lokalen, erreichbaren Bild und einem Besitzer, der aufziehen laesst. Fehlt das Modell,
        ''' ist die Erkennung aus und mit ihr der ganze Reiter, also auch dieser Knopf.</summary>
        Public ReadOnly Property CanMarkFace As Boolean
            Get
                If BeginMarkFace Is Nothing OrElse Not HasPeopleTab OrElse IsReadOnly Then Return False
                Dim path = _items(0)?.FilePath
                Return Not String.IsNullOrWhiteSpace(path) AndAlso Not LibraryService.IsServerPseudoPath(path)
            End Get
        End Property

        Private _faceMarkStatus As String = ""

        ''' <summary>Was beim Markieren zu sagen ist: wie es geht, warum nichts eingetragen wurde.
        ''' Leer bei jedem Bildwechsel.</summary>
        Public Property FaceMarkStatus As String
            Get
                Return _faceMarkStatus
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_faceMarkStatus, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasFaceMarkStatus))
            End Set
        End Property

        Public ReadOnly Property HasFaceMarkStatus As Boolean
            Get
                Return Not String.IsNullOrEmpty(_faceMarkStatus)
            End Get
        End Property

        ''' <summary>Das eben markierte Gesicht steht in der Bibliothek: die Zeilen neu holen und
        ''' sein Namensfeld fokussieren, damit es sofort benannt werden kann.</summary>
        Public Sub ShowMarkedFace(faceId As String)
            LoadPeople()
            If String.IsNullOrWhiteSpace(faceId) Then Return
            RaiseEvent FocusFaceRequested(Me, New FaceFocusRequest(False, faceId))
        End Sub

        Private Sub RaiseFaceScanState()
            Me.RaisePropertyChanged(NameOf(CanMarkFace))
            Me.RaisePropertyChanged(NameOf(ShowFaceScanOffer))
            Me.RaisePropertyChanged(NameOf(IsFaceScanning))
            Me.RaisePropertyChanged(NameOf(ShowNobodyFound))
            Me.RaisePropertyChanged(NameOf(ShowFaceScanUnreadable))
            Me.RaisePropertyChanged(NameOf(FaceScanStatus))
            Me.RaisePropertyChanged(NameOf(HasFaceScanStatus))
        End Sub

        ''' <summary>Die Gesichter des Bildes, JE MIT AUSSCHNITT.
        '''
        ''' Der Ausschnitt ist der ganze Punkt: fuenf leere Namensfelder untereinander sagen
        ''' niemandem, welches zu welchem Gesicht gehoert. Mit dem Gesicht daneben ist es
        ''' offensichtlich - so machen es alle, die das anbieten.
        '''
        ''' Gebaut wird im FacePanelService, damit Betrachter und Editor dieselben Zeilen bekommen
        ''' und nicht jeder seinen eigenen Zuschnitt nachbaut.</summary>
        Private Sub LoadPeople()
            People.Clear()
            ' Einmal je Bild gefragt und gemerkt: der Reiter liest es bei jeder Meldung, und hinter
            ' Enabled steht die Suche nach den Modelldateien.
            _faceRecognitionOn = FaceDetectionService.Enabled
            _needsFaceScan = False
            _faceScanUnreadable = False
            _faceScanStatus = ""
            FaceMarkStatus = ""
            If _items.Count <> 1 Then
                RaisePeopleTabState()
                Return
            End If
            Dim path = _items(0)?.FilePath
            Dim entries = FacePanelService.BuildEntries(path)
            ' Offline stehen die Personen aus dem Katalog da, ohne Ausschnitte: die schneidet
            ' FacePanelService aus der Datei, und die liegt auf dem fehlenden Laufwerk. Gesucht
            ' wird dort ebenfalls nicht.
            Dim offline = IsReadOnly
            ' Nur gefragt, wo es zaehlt: mit Gesichtern ist die Frage beantwortet.
            If _faceRecognitionOn AndAlso entries.Count = 0 AndAlso Not offline Then _needsFaceScan = FaceScanRunner.NeedsScan(path)
            FacePanelService.FillNameSuggestions(PersonNameSuggestions)
            For Each entry In entries
                People.Add(entry)
            Next
            RaisePeopleTabState()
            RaisePendingFaceFocus()

            ' Die Ausschnitte kommen nach. Der Vergleich gegen die Marke haelt den Nachschub am
            ' richtigen Bild fest - beim schnellen Blaettern faellt er sonst ins naechste.
            Dim token = _loadToken
            If Not offline Then FacePanelService.LoadThumbnails(entries, path, Function() token = _loadToken)
        End Sub

        ''' <summary>Meldet den Personen-Abschnitt UND seinen Reiter.
        '''
        ''' Gibt es den Reiter fuer das neue Bild nicht, weil die Erkennung aus ist, waere sein
        ''' Inhalt weg und die Leiste bliebe leer zurueck. Deshalb faellt die Auswahl dann auf
        ''' "Allgemein". Ein Bild ohne Gesichter laesst den Reiter dagegen stehen.</summary>
        Private Sub RaisePeopleTabState()
            ' Nur bei genau EINEM Bild entscheiden. Im Sammelmodus ist die Reiterleiste ohnehin weg,
            ' und der gemerkte Reiter soll die Rueckkehr zu einem Einzelbild ueberleben.
            If Not _isSummary AndAlso _items.Count = 1 AndAlso Not HasPeopleTab AndAlso
               _selectedTab = InfoSidebarTab.People Then
                SelectedInfoTab = InfoSidebarTab.General
            End If
            Me.RaisePropertyChanged(NameOf(HasPeople))
            Me.RaisePropertyChanged(NameOf(HasPeopleTab))
            Me.RaisePropertyChanged(NameOf(ShowNoPeopleHint))
            Me.RaisePropertyChanged(NameOf(IsInfoTabPeople))
            RaiseFaceScanState()
        End Sub

        ''' <summary>Gibt einer Gruppe ihren Namen. Traegt schon jemand denselben, verschmelzen beide
        ''' - das entscheidet die Bibliothek, nicht das Panel (LibraryService.NamePerson).
        '''
        ''' Der Name gilt fuer die GANZE Gruppe, also fuer jedes Bild darin. Das ist gewollt: genau
        ''' dafuer wird gruppiert. Wer nur DIESES Gesicht meint, weil es falsch zugeordnet ist,
        ''' nimmt <see cref="DetachFace"/>.</summary>
        Public Sub RenamePerson(personId As String, newName As String, faceId As String) Implements IInfoSidebarPanel.RenamePerson
            If String.IsNullOrWhiteSpace(personId) OrElse IsReadOnly Then Return
            Try
                ' NUR bei einer echten Aenderung nachziehen, und dann an Ort und Stelle. Ein Neuaufbau
                ' wirft die Zeilen weg: stand eine Vorschlagsliste offen, verschwand sie mitsamt
                ' ihrem Feld, bevor der Klick ankam, und der Fokus, den TAB gerade ans naechste Feld
                ' gegeben hat, hing an einem Element, das es nicht mehr gab.
                If LibraryService.Instance.ApplyPersonName(personId, newName, faceId) <>
                   LibraryService.PersonNameOutcome.Unchanged Then RefreshPeopleInPlace()
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.RenamePerson", ex)
            End Try
        End Sub

        ''' <summary>Zieht Namen, Gruppen und Handarbeit aus der Bibliothek in die BESTEHENDEN Zeilen.
        '''
        ''' Eine Benennung aendert nie, WELCHE Gesichter auf dem Bild liegen, wohl aber mehr als die
        ''' eine Zeile: eine Gruppe heisst auf jedem ihrer Gesichter anders, und eine Verschmelzung
        ''' gibt ihnen eine neue Person. Stimmt die Menge der Gesichter ausnahmsweise nicht mehr,
        ''' wird doch neu gebaut - lieber ohne Fokus als mit falschen Zeilen.</summary>
        Private Sub RefreshPeopleInPlace()
            If _items.Count <> 1 Then
                LoadPeople()
                Return
            End If
            Dim fresh = FacePanelService.BuildEntries(_items(0)?.FilePath)
            Dim byFace = People.ToDictionary(Function(p) p.FaceId, StringComparer.Ordinal)
            If fresh.Count <> People.Count OrElse fresh.Any(Function(f) Not byFace.ContainsKey(f.FaceId)) Then
                LoadPeople()
                Return
            End If
            For Each f In fresh
                byFace(f.FaceId).ApplyAssignment(f.Id, f.Name, f.IsManual)
            Next
            FacePanelService.FillNameSuggestions(PersonNameSuggestions)
        End Sub

        ''' <summary>Wechselt zum Nachbarbild. Der Besitzer haengt sich hier ein, weil nur er weiss,
        ''' was "das naechste Bild" ist: die Galerie waehlt die naechste Kachel, Betrachter und
        ''' Editor blaettern im Filmstreifen. Ohne Besitzer (Nothing) gibt es kein Weiter.</summary>
        Public Property NavigateImage As Action(Of Integer)

        Private _focusAfterNavigate As (FromPath As String, ToLast As Boolean, Requested As Date)?

        ''' <summary>Bittet die Leiste, ein Namensfeld zu fokussieren: das erste oder, beim Weg
        ''' zurueck, das letzte. Ohne Gesichter auf dem Bild den Hinweis an ihrer Stelle.</summary>
        Public Event FocusFaceRequested As EventHandler(Of FaceFocusRequest) Implements IInfoSidebarPanel.FocusFaceRequested

        ''' <summary>TAB im letzten Namensfeld: weiter zum naechsten Bild, und dort wieder ins erste
        ''' Feld. SHIFT+TAB im ersten Feld entsprechend zurueck ins letzte Feld des vorigen Bildes.
        '''
        ''' Der Fokus kann erst gesetzt werden, wenn das NEUE Bild in der Leiste steht, und das
        ''' geschieht spaeter: Betrachter und Editor sammeln schnelle Schritte erst, bevor sie laden.
        ''' Deshalb wird nur vorgemerkt, und <see cref="LoadPeople"/> loest es ein, sobald ein
        ''' anderes Bild ankommt. Die Frist haelt eine Vormerkung am Listenende, wo nichts mehr
        ''' kommt, davon ab, Minuten spaeter beim naechsten Klick den Fokus an sich zu reissen.</summary>
        Public Function RequestAdjacentImage(delta As Integer) As Boolean Implements IInfoSidebarPanel.RequestAdjacentImage
            If NavigateImage Is Nothing OrElse delta = 0 OrElse _items.Count <> 1 Then Return False
            _focusAfterNavigate = (If(_items(0)?.FilePath, ""), delta < 0, Date.UtcNow)
            NavigateImage.Invoke(delta)
            Return True
        End Function

        ''' <summary>Loest eine vorgemerkte Fokusbitte ein, wenn inzwischen ein ANDERES Bild steht.</summary>
        Private Sub RaisePendingFaceFocus()
            If Not _focusAfterNavigate.HasValue OrElse _items.Count <> 1 Then Return
            Dim pending = _focusAfterNavigate.Value
            If (Date.UtcNow - pending.Requested).TotalSeconds > 10 Then
                _focusAfterNavigate = Nothing
                Return
            End If
            If String.Equals(If(_items(0)?.FilePath, ""), pending.FromPath, PathIdentity.Comparison) Then Return
            _focusAfterNavigate = Nothing
            RaiseEvent FocusFaceRequested(Me, New FaceFocusRequest(pending.ToLast))
        End Sub

        Private _placeText As String = ""

        ''' <summary>Der Aufnahmeort, etwa "Norden, Deutschland".
        '''
        ''' Bei einem lokalen Bild kommt er aus dem Katalog und nicht aus der Datei: die Koordinaten
        ''' stehen zwar im Bild, der NAME dazu aber nirgends - den schlaegt die Ortstabelle nach, und
        ''' das Ergebnis liegt im Katalog. Bei einem Immich-Asset hat der Server ihn schon benannt
        ''' und schickt ihn mit; dort haengt er am Element (siehe PlacePanelService).</summary>
        Public ReadOnly Property PlaceText As String Implements IInfoSidebarPanel.PlaceText
            Get
                Return _placeText
            End Get
        End Property

        Public ReadOnly Property HasPlace As Boolean Implements IInfoSidebarPanel.HasPlace
            Get
                Return Not String.IsNullOrEmpty(_placeText)
            End Get
        End Property

        ''' <summary>Den Ort noch einmal lesen, waehrend dasselbe Bild angezeigt bleibt.
        '''
        ''' Gebraucht, sobald der Aufnahmeort geaendert wurde: ShowItem steigt bei unveraendertem
        ''' Pfad sofort wieder aus, die Ortszeile stuende sonst weiter auf dem alten Stand - in der
        ''' Galerie genauso wie in Betrachter und Editor.</summary>
        Public Sub RefreshPlace()
            LoadPlace()
        End Sub

        Private Sub LoadPlace()
            ' Ueber das ELEMENT, nicht ueber den Pfad: ein Immich-Asset traegt seinen Ort selbst,
            ' ein lokales Bild holt ihn aus dem Katalog. Der Pfad allein reichte nur fuer das eine
            ' von beiden, und bei einem Serverbild blieb die Zeile deshalb leer.
            _placeText = PlacePanelService.TextFor(If(_items.Count = 1, _items(0), Nothing))
            Me.RaisePropertyChanged(NameOf(PlaceText))
            Me.RaisePropertyChanged(NameOf(HasPlace))
            ' Die Zeile haengt an BEIDEM, am Ort und am Haken - der Ort allein meldet sie nicht.
            Me.RaisePropertyChanged(NameOf(ShowPlaceRow))
        End Sub

        ''' <summary>Bestaetigt, dass die Erkennung dieses Gesicht richtig zugeordnet hat.
        '''
        ''' Der Name bleibt, wie er ist; nur das Gesicht gilt danach als von Hand gesetzt. Damit
        ''' sieht man am Bild, ob es schon durchgesehen ist oder nur Vorschlaege der Erkennung
        ''' traegt, und ein erneuter Durchlauf laesst das Gesicht stehen.</summary>
        Public Sub ConfirmFace(faceId As String) Implements IInfoSidebarPanel.ConfirmFace
            If String.IsNullOrWhiteSpace(faceId) OrElse IsReadOnly Then Return
            Try
                If Not LibraryService.Instance.ConfirmFace(faceId) Then Return
                ' Die Zeile wird AN ORT UND STELLE umgestellt, nicht neu gebaut: der Neuaufbau nimmt
                ' dem Namensfeld den Fokus, und bestaetigt wird gerade beim Durchgehen mit der Tastatur.
                For Each entry In People
                    If String.Equals(entry.FaceId, faceId, StringComparison.Ordinal) Then entry.IsManual = True
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.ConfirmFace", ex)
            End Try
        End Sub

        ''' <summary>Hebt die Zuordnung EINES Gesichts auf: es bekommt eine eigene, namenlose Gruppe.
        '''
        ''' Fuer den Fall, dass die Erkennung jemanden verwechselt hat. Andere Bilder derselben
        ''' Person bleiben unberuehrt - geaendert wird nur dieses eine Gesicht. Danach steht das Feld
        ''' wieder leer, und der richtige Name traegt es in die richtige Gruppe (heisst schon jemand
        ''' so, verschmilzt die Bibliothek beides).</summary>
        Public Sub DetachFace(faceId As String) Implements IInfoSidebarPanel.DetachFace
            If String.IsNullOrWhiteSpace(faceId) OrElse IsReadOnly Then Return
            Try
                LibraryService.Instance.DetachFace(faceId)
                LoadPeople()
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.DetachFace", ex)
            End Try
        End Sub

        ''' <summary>Die gemeinsamen Stichwoerter der Auswahl - der TEURE Teil der Uebersicht.
        '''
        ''' Gefragt wird in EINER Abfrage ueber alle Pfade, nicht je Bild einzeln. Vorher oeffnete
        ''' jedes markierte Bild seine eigene Verbindung; bei Strg+A auf einem grossen Ordner stand
        ''' die Oberflaeche. Aus demselben Grund laeuft das hier nur bei OFFENER Leiste - genau die
        ''' Zusage, die fuer den Hintergrundteil schon galt.</summary>
        Private Sub LoadSummaryTags()
            Tags.Clear()
            If _items.Count = 0 Then Return

            Dim byPath As Dictionary(Of String, LibraryImageMeta) = Nothing
            Try
                byPath = LibraryService.Instance.GetMetaForPaths(
                    _items.Where(Function(i) i IsNot Nothing AndAlso Not String.IsNullOrEmpty(i.FilePath)).
                           Select(Function(i) i.ItemPath))
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.LoadSummaryTags", ex)
            End Try

            ' Nur die Stichwoerter, die JEDES Bild traegt. Eines, das nur auf der Haelfte steht,
            ' waere hier eine Behauptung ueber die ganze Auswahl.
            Dim common As List(Of String) = Nothing
            For Each entry In _items
                Dim own As List(Of String) = Nothing
                Dim meta As LibraryImageMeta = Nothing
                If byPath IsNot Nothing AndAlso Not String.IsNullOrEmpty(entry?.FilePath) AndAlso
                   byPath.TryGetValue(entry.ItemPath, meta) Then own = meta.Tags
                If own Is Nothing OrElse own.Count = 0 Then own = If(entry?.Tags?.ToList(), New List(Of String)())
                If common Is Nothing Then
                    common = own.ToList()
                Else
                    common = common.Where(Function(t) own.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList()
                End If
                If common.Count = 0 Then Exit For
            Next

            For Each tag In If(common, New List(Of String)())
                Tags.Add(tag)
            Next
            RefreshTagSuggestions()
        End Sub

        ''' <summary>Die Stichwoerter eines Bildes.
        '''
        ''' Ueber GetTags, nicht ueber die Metadaten-Zeile: die traegt Kamera, Bewertung und Masse,
        ''' die Stichwoerter stehen in einer eigenen Tabelle. Genau daran blieb das Feld in der
        ''' Galerie leer, waehrend es im Betrachter gefuellt war - der fragt schon immer GetTags.</summary>
        Private Function TagsOf(entry As ImageItem) As List(Of String)
            If entry Is Nothing OrElse String.IsNullOrEmpty(entry.FilePath) Then Return New List(Of String)()
            Try
                Dim fromCatalog = LibraryService.Instance.GetTags(entry.ItemPath)
                If fromCatalog IsNot Nothing AndAlso fromCatalog.Count > 0 Then Return fromCatalog.ToList()
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.LoadTags", ex)
            End Try
            If entry.Tags IsNot Nothing Then Return entry.Tags.ToList()
            Return New List(Of String)()
        End Function

        Private Sub BuildSummary()
            SummaryFacts.Clear()
            SummaryFacts.Add(New ExifTag(LocalizationService.T("Bilder"),
                                         _items.Count.ToString(CultureInfo.InvariantCulture)))

            Dim totalBytes As Long = 0
            For Each entry In _items
                If entry.FileSize > 0 Then totalBytes += entry.FileSize
            Next
            If totalBytes > 0 Then
                SummaryFacts.Add(New ExifTag(LocalizationService.T("Gesamtgröße"), FormatSize(totalBytes)))
            End If

            ' Die Kamera steht im Katalog, nicht auf der Kachel - ein Lookup fuer alle Pfade.
            Dim cameras As New List(Of String)()
            Try
                Dim metaByPath = LibraryService.Instance.GetMetaForPaths(Targets().Select(Function(i) i.FilePath).ToList())
                cameras = metaByPath.Values.Select(Function(m) If(m?.Camera, "")).
                                            Where(Function(c) Not String.IsNullOrEmpty(c)).
                                            Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.BuildSummary", ex)
            End Try
            If cameras.Count = 1 Then
                SummaryFacts.Add(New ExifTag(LocalizationService.T("Kamera"), cameras(0)))
            ElseIf cameras.Count > 1 Then
                SummaryFacts.Add(New ExifTag(LocalizationService.T("Kameras"),
                                             cameras.Count.ToString(CultureInfo.InvariantCulture)))
            End If

            Dim folders = Targets().Select(Function(i) i.FilePath).ToList().Select(Function(p) IO.Path.GetDirectoryName(p)).
                                  Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If folders.Count > 1 Then
                SummaryFacts.Add(New ExifTag(LocalizationService.T("Ordner"),
                                             folders.Count.ToString(CultureInfo.InvariantCulture)))
            End If
        End Sub

        Private Shared Function FormatSize(bytes As Long) As String
            Dim units = {"B", "KB", "MB", "GB", "TB"}
            Dim size As Double = bytes
            Dim step_ = 0
            While size >= 1024 AndAlso step_ < units.Length - 1
                size /= 1024
                step_ += 1
            End While
            Return size.ToString(If(step_ = 0, "0", "0.#"), CultureInfo.InvariantCulture) & " " & units(step_)
        End Function

        ''' <summary>Nach dem Einblenden nachladen: solange das Panel aus war oder seine Ansicht im
        ''' Hintergrund stand, ist kein Analysebild berechnet worden.</summary>
        Public Sub Refresh()
            If Not IsPanelLive Then Return
            If _isSummary Then
                LoadSummaryTags()
                BuildSummary()
                Return
            End If
            If String.IsNullOrEmpty(_path) Then Return
            ' Personen und, wo das Panel sie selbst laedt, Sterne, Herz, Etikett und Stichwoerter
            ' kommen hier ebenfalls neu. ShowItem kehrt fuer dasselbe Bild sofort zurueck; wer im
            ' Editor eine Person benannte und in die Galerie zurueckging, sah dort sonst den Stand
            ' von vorher. Beides liest nur den Katalog.
            LoadPeople()
            If OwnerLoadsDetails Then Return
            LoadBaseData()
            LoadInBackground(Interlocked.Increment(_loadToken), _path, _item)
        End Sub

        Private Sub LoadBaseData()
            Dim rating = 0
            Dim favorite = False
            Dim label = ""
            Dim pick = 0
            ' NICHT "tags" als Name: VB unterscheidet keine Gross-/Kleinschreibung, die lokale
            ' Variable verdeckte die Eigenschaft Tags. Tags.Clear() leerte dann die eben gefuellte
            ' LISTE statt der Anzeige, und im Panel stand nie ein Stichwort.
            Dim loadedTags = TagsOf(_item)

            If _item IsNot Nothing Then
                rating = _item.Rating
                favorite = _item.IsFavorite
                label = If(_item.ColorLabel, "")
                pick = _item.PickState
            End If

            ApplyRatingState(rating, favorite, label, pick)
            Tags.Clear()
            For Each tag In loadedTags
                Tags.Add(tag)
            Next
            LoadAiTags()
            RefreshTagSuggestions()
        End Sub

        Private Sub LoadAiTags()
            AiTags.Clear()
            If String.IsNullOrWhiteSpace(_path) Then
                Me.RaisePropertyChanged(NameOf(HasAiTags))
                Me.RaisePropertyChanged(NameOf(ShowAiTagsSection))
                Return
            End If
            Try
                For Each tag In LibraryService.Instance.GetAiTags(_path)
                    AiTags.Add(tag)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.KIStichwörter", ex)
            End Try
            Me.RaisePropertyChanged(NameOf(HasAiTags))
            Me.RaisePropertyChanged(NameOf(ShowAiTagsSection))
        End Sub

        ''' <summary>Ein falsch erkannter Begriff fällt einzeln weg. Er bleibt weg, bis jemand das Bild
        ''' ausdrücklich neu analysiert.</summary>
        Private Sub RemoveAiTag(tag As AiImageTag)
            If tag Is Nothing OrElse IsReadOnly OrElse IsAiTagging Then Return
            LibraryService.Instance.RemoveAiTag(_path, tag.Canonical)
            ClearAiTaggingStatus()
            LoadAiTags()
        End Sub

        ''' <summary>Die Abschlussmeldung gehört zu genau dem Bild, das analysiert wurde. Beim
        ''' Wechsel darf sie nicht am neuen, eventuell noch unanalysierten Bild stehen bleiben.</summary>
        Private Sub ClearAiTaggingStatus()
            If String.IsNullOrEmpty(_aiTaggingStatus) Then Return
            _aiTaggingStatus = ""
            Me.RaisePropertyChanged(NameOf(AiTaggingStatus))
            Me.RaisePropertyChanged(NameOf(HasAiTaggingStatus))
        End Sub

        ''' <summary>Startet eine bewusste Einzelanalyse. Sie ist absichtlich nicht an die
        ''' Katalog-Automatik gebunden: jene Einstellung steuert nur Hintergrundläufe beim
        ''' Indexieren, der Benutzer darf ein einzelnes Bild jederzeit neu prüfen.</summary>
        Private Async Function AnalyzeAiTagsAsync() As Task
            Dim target = _path
            Dim targetItem = _item
            If _isSummary OrElse String.IsNullOrWhiteSpace(target) Then Return
            ' Der Download ist modal: danach zeigt das Panel noch dasselbe Bild.
            If Not Await ModelRequestService.RequestAsync(LocalizationService.T("Automatische Stichwörter"),
                    {ImageTaggingService.ModelKey, ImageTaggingService.TagsKey, ImageTaggingService.ThresholdsKey}) Then Return
            Me.RaisePropertyChanged(NameOf(AiTaggingAvailable))

            _isAiTagging = True
            _aiTaggingStatus = LocalizationService.T("Bild wird lokal analysiert…")
            Me.RaisePropertyChanged(NameOf(IsAiTagging))
            Me.RaisePropertyChanged(NameOf(AiTaggingStatus))
            Me.RaisePropertyChanged(NameOf(CanAnalyzeAiTags))
            Try
                Dim found As List(Of AiImageTag)
                If targetItem IsNot Nothing AndAlso targetItem.IsRemoteAsset Then
                    found = Await ServerAiTagRunner.AnalyzeItemAsync(targetItem, CancellationToken.None)
                Else
                    found = Await Task.Run(Function() ImageTaggingService.TagFile(target))
                End If
                If String.Equals(_path, target, PathIdentity.Comparison) Then
                    LoadAiTags()
                    ' NOTHING heisst, dass die Analyse gar nicht gelaufen ist - eine leere Liste
                    ' heisst, dass sie lief und nichts erkannt hat (siehe ImageTaggingService).
                    If found Is Nothing Then
                        _aiTaggingStatus = LocalizationService.T("KI-Analyse konnte nicht abgeschlossen werden.")
                    ElseIf found.Count = 0 Then
                        _aiTaggingStatus = LocalizationService.T("Keine KI-Stichwörter erkannt.")
                    Else
                        _aiTaggingStatus = String.Format(LocalizationService.T("{0} KI-Stichwörter aktualisiert."), found.Count)
                    End If
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("InfoPanel.KIStichwörterNeuAnalysieren", ex)
                _aiTaggingStatus = LocalizationService.T("KI-Analyse konnte nicht abgeschlossen werden.")
            Finally
                _isAiTagging = False
                Me.RaisePropertyChanged(NameOf(IsAiTagging))
                Me.RaisePropertyChanged(NameOf(AiTaggingStatus))
                Me.RaisePropertyChanged(NameOf(CanAnalyzeAiTags))
            End Try
        End Function

        ''' Der letzte Lauf von LoadInBackground.
        Private _backgroundLoad As Task

        ''' <summary>Holt die Leiste gerade noch Aufnahmedaten oder das Analysebild zum gezeigten
        ''' Element? Das Vorentwickeln fuer den Editor laesst ihr den Vortritt
        ''' (GalleryViewModelEditorWarm). Auf dem Anzeigefaden gefragt.</summary>
        Friend ReadOnly Property IsLoadingInBackground As Boolean
            Get
                Return _backgroundLoad IsNot Nothing AndAlso Not _backgroundLoad.IsCompleted
            End Get
        End Property

        ''' <summary>Alles, was Arbeit kostet, laeuft NUR bei offener Info-Leiste in der Ansicht, die
        ''' gerade auf dem Schirm steht.
        '''
        ''' Sonst sieht niemand das Ergebnis: kein Lesen der Aufnahmedaten, kein Herunterladen
        ''' eines Immich-Originals in den Temp-Ordner, kein Analysebild. Beim Aufklappen und beim
        ''' Wechsel in die Ansicht holt <see cref="Refresh"/> alles nach.</summary>
        Private Sub LoadInBackground(token As Integer, path As String, item As ImageItem)
            If Not IsPanelLive Then Return
            ' Offline gibt es keine Datei zu lesen: Aufnahmedaten kamen schon aus dem Katalog,
            ' das Analysebild kommt aus dem Vorschaubild im Zwischenspeicher.
            If item IsNot Nothing AndAlso item.IsOffline Then
                LoadOfflineScope(token, path)
                Return
            End If

            Dim istServerbild = item IsNot Nothing AndAlso item.IsRemoteAsset
            _backgroundLoad = Task.Run(Async Function()
                         ' Ein Serverbild hat keine lokale Datei. Aufnahmedaten und Histogramm
                         ' brauchen eine - der Betrachter holt sie sich deshalb in den Temp-Ordner,
                         ' und hier geschieht dasselbe. ABER erst nach der Wartezeit und nur bei
                         ' offenem Panel: sonst laedt jeder Klick im Filmstreifen ein Original vom
                         ' Server, und das Blaettern durch ein Album zieht die halbe Mediathek.
                         ' Welcher Server, entscheidet das Element selbst (EnsureLocalOriginalAsync);
                         ' hier steht bewusst kein Zweig je Quelle mehr.
                         If istServerbild Then
                             If Not IsPanelLive Then Return
                             ' Warten, ohne einen Faden des Vorrats festzuhalten. Thread.Sleep tat
                             ' genau das: bei jedem Auswahlwechsel startet hier ein Lauf, und beim
                             ' Blaettern durch einen Ordner lagen sofort dutzende davon schlafend im
                             ' Vorrat. Der Vorrat legt neue Faeden nur zoegernd nach - Kacheln,
                             ' Katalog und Gesichter warteten dann auf einen freien.
                             Await Task.Delay(HistogramDelayMs)
                             If token <> _loadToken OrElse _isSummary OrElse Not IsPanelLive Then Return

                             path = Await item.EnsureLocalOriginalAsync()
                             If token <> _loadToken OrElse String.IsNullOrEmpty(path) OrElse Not IO.File.Exists(path) Then Return
                         End If

                         Dim size = ImageProcessor.GetOrientedImageSize(path)
                         Dim info = ImageInfoService.BuildImageInfo(path, size.Width, size.Height)
                         ' Bei einem Bild vom Server steht hier der TEMP-Pfad der heruntergeladenen
                         ' Kopie - eine Auskunft ueber einen Ordner, den es morgen nicht mehr gibt
                         ' und der mit dem Bild nichts zu tun hat. Lieber keine Zeile als diese.
                         ' Und der NAME dieser Kopie ist die Asset-Kennung, nicht der des Fotos:
                         ' er kommt deshalb vom Element (siehe ImageItem.DisplayFileName).
                         If item IsNot Nothing AndAlso item.IsRemoteAsset Then
                             info.FolderPath = ""
                             info.FileName = item.DisplayFileName
                         End If
                         Dispatcher.UIThread.Post(Sub()
                                                      If token <> _loadToken Then Return
                                                      ExifInfo = info
                                                      Me.RaisePropertyChanged(NameOf(Name))
                                                  End Sub)

                         If Not IsPanelLive Then Return

                         ' Erst warten, dann pruefen, DANN rechnen - in genau dieser Reihenfolge.
                         '
                         ' Das Histogramm kostet einen Decode; bei einem RAW eine Entwicklung, je
                         ' nach Einstellung halb oder voll. Wer mit den Pfeiltasten durch einen Ordner geht oder eine
                         ' Mehrfachauswahl aufbaut, loeste vorher fuer JEDES beruehrte Bild einen
                         ' Lauf aus, und alle liefen gleichzeitig weiter - der Rechner stand auf
                         ' Anschlag. Die Pruefung des Merkmals stand damals erst NACH dem Decode
                         ' und verwarf nur noch das Ergebnis.
                         ' Ein Video bekommt gar kein Histogramm - weder gerechnet noch gezeigt.
                         If VideoPreviewService.IsSupportedVideo(path) Then Return
                         ' Und wer das Analysebild aus der Leiste genommen hat, soll den Decode
                         ' auch nicht bezahlen. Galerie und Betrachter zeigen es nur dort.
                         If Not ScopeSelectionViewModel.ShowInInfoSidebar Then Return

                         Await Task.Delay(HistogramDelayMs)
                         If token <> _loadToken OrElse _isSummary OrElse Not IsPanelLive Then Return

                         ' Darstellung UND Platzierung koennen sich waehrend des Laufs aendern; der
                         ' Bildwechsel-Merker allein faengt beides nicht (siehe
                         ' ScopeSelectionViewModel.Generation). Wer die Leiste inzwischen
                         ' abgeschaltet hat, bekaeme sonst doch noch ein Bild - und mit ihm den
                         ' Speicher dafuer.
                         Dim scopeGeneration = ScopeSelectionViewModel.Generation
                         ' Bei einer RAW kostet das eine Entwicklung am Decode-Tor; im Protokoll
                         ' steht deshalb, dass sie von hier kommt und nicht vom Editor oder einer
                         ' Kachel.
                         If RawPreviewService.IsSupportedRaw(path) Then
                             DiagnosticLogService.LogAlways("InfoPanel.ScopeImage", $"Analysebild der Info-Leiste file={IO.Path.GetFileName(path)}")
                         End If
                         ' Das Bild, das der Betrachter zeigen wuerde - bei RAW mit Rezept, wie in
                         ' Lightroom (siehe ViewerViewModel.BuildScopeImageAsShown).
                         ' IN DER KLAMMER RunWhileWanted: oeffnet der Nutzer jetzt den Editor (der
                         ' Doppelklick hat das Bild eben erst ausgewaehlt), meldet sich die Galerie
                         ' ab, und ein schon laufender LibRaw-Lauf bricht ab, statt am Decode-Tor vor
                         ' dem Editor fertig zu rechnen. Im Protokoll wartete der Editor so bis 335 ms
                         ' (RawDecodeService.Zeiten warten=), obwohl die Pruefung oben schon galt.
                         Dim scopeClock = Diagnostics.Stopwatch.StartNew()
                         Dim histogram = RawDecodeService.RunWhileWanted(
                             Function() token = _loadToken AndAlso IsPanelLive,
                             Function() ViewerViewModel.BuildScopeImageAsShown(path, 600, 300))
                         ' Ob der Abbruch gegriffen hat, steht sonst nirgends: im Protokoll sah ein
                         ' zu Ende gerechneter Lauf genauso aus wie einer, der zu spaet kam.
                         If RawPreviewService.IsSupportedRaw(path) Then
                             Dim stillWanted = token = _loadToken AndAlso IsPanelLive
                             DiagnosticLogService.LogAlways("InfoPanel.ScopeImage",
                                 $"{If(histogram Is Nothing AndAlso Not stillWanted, "abgebrochen", If(stillWanted, "fertig", "fertig, aber nicht mehr gebraucht"))} " &
                                 $"nach {scopeClock.ElapsedMilliseconds} ms file={IO.Path.GetFileName(path)}")
                         End If
                         Dispatcher.UIThread.Post(Sub()
                                                      If token <> _loadToken OrElse
                                                         scopeGeneration <> ScopeSelectionViewModel.Generation Then
                                                          histogram?.Dispose()
                                                          Return
                                                      End If
                                                      ScopeImage = histogram
                                                  End Sub)
                     End Function)
        End Sub

        ''' <summary>Das Analysebild eines Elements aus dem Katalog (Laufwerk nicht erreichbar,
        ''' Ordner nicht mehr vorhanden): gerechnet aus dem Vorschaubild im Zwischenspeicher
        ''' (ThumbnailCacheService.LoadCachedOffline), nie aus der Datei. Die Zahlen gelten damit
        ''' fuer das verkleinerte Bild; die Leiste sagt das (<see cref="IsScopeFromThumbnail"/>).
        ''' Gibt es keine Kachel, bleibt der Kasten leer. Dieselbe Wartezeit und dieselben Merker
        ''' wie der Weg mit Datei.</summary>
        Private Sub LoadOfflineScope(token As Integer, path As String)
            If String.IsNullOrEmpty(path) OrElse Not ScopeSelectionViewModel.ShowInInfoSidebar Then Return
            If VideoPreviewService.IsSupportedVideo(path) Then Return
            Task.Run(Async Function()
                         Await Task.Delay(HistogramDelayMs)
                         If token <> _loadToken OrElse _isSummary OrElse Not IsPanelLive Then Return
                         Dim scopeGeneration = ScopeSelectionViewModel.Generation
                         Dim scope = ImageProcessor.BuildScopeImage("offlinetile:" & path,
                             Function() As SkiaSharp.SKBitmap
                                 Using tile = ThumbnailCacheService.LoadCachedOffline(path)
                                     Return If(tile Is Nothing, Nothing, ImageOrientationService.ToSkBitmap(tile))
                                 End Using
                             End Function, 600, 300)
                         Dispatcher.UIThread.Post(Sub()
                                                      If token <> _loadToken OrElse
                                                         scopeGeneration <> ScopeSelectionViewModel.Generation Then
                                                          scope?.Dispose()
                                                          Return
                                                      End If
                                                      ScopeImage = scope
                                                  End Sub)
                     End Function)
        End Sub

        ''' <summary>Das Analysebild ist aus dem Vorschaubild gerechnet, weil die Datei gerade nicht
        ''' erreichbar ist. Fuer den leisen Hinweis unter dem Kasten.</summary>
        Public ReadOnly Property IsScopeFromThumbnail As Boolean
            Get
                Return _histogramImage IsNot Nothing AndAlso IsReadOnly
            End Get
        End Property

        Private Sub ApplyRatingState(rating As Integer, favorite As Boolean, label As String, pick As Integer)
            _rating = rating
            _isFavorite = favorite
            _colorLabel = If(label, "")
            _pickState = pick
            Me.RaisePropertyChanged(NameOf(Rating))
            Me.RaisePropertyChanged(NameOf(IsFavorite))
            RaiseColorLabelChanged()
            RaisePickStateChanged()
        End Sub

        ''' <summary>Ob die Leiste ausgeklappt ist. Das Analysebild entsteht nur dann - es kostet
        ''' einen vollen Decode und niemand sieht es, solange die Leiste eingeklappt ist.</summary>
        Public Property IsInfoSidebarVisible As Boolean
            Get
                Return _isVisible
            End Get
            Set(value As Boolean)
                If _isVisible = value Then Return
                Me.RaiseAndSetIfChanged(_isVisible, value)
                If value Then Refresh()
            End Set
        End Property

        ''' <summary>Ob die Ansicht, zu der dieses Panel gehoert, gerade auf dem Schirm ist.
        '''
        ''' Die Leiste kann ausgeklappt sein, ohne dass jemand sie sieht: Galerie, Betrachter und
        ''' Editor bestehen alle drei die ganze Sitzung ueber, und jeder merkt sich seinen eigenen
        ''' Ausklappzustand. Wer in der Galerie die Darstellung umschaltet, loeste damit auch im
        ''' Betrachter und im Editor einen Lauf aus - fuer eine Leiste, die niemand vor sich hat.
        ''' Der Ansichtswechsel holt nach, was in der Zwischenzeit ausgefallen ist.</summary>
        Public Property IsOwnerViewActive As Boolean
            Get
                Return _isOwnerViewActive
            End Get
            Set(value As Boolean)
                If _isOwnerViewActive = value Then Return
                _isOwnerViewActive = value
                If value Then Refresh()
            End Set
        End Property

        ''' <summary>Ob teure Arbeit ueberhaupt jemand zu sehen bekommt: die Leiste ist ausgeklappt
        ''' UND ihre Ansicht steht auf dem Schirm.</summary>
        Private ReadOnly Property IsPanelLive As Boolean
            Get
                Return _isVisible AndAlso _isOwnerViewActive
            End Get
        End Property

        Public ReadOnly Property Name As String
            Get
                If _isSummary Then Return String.Format(LocalizationService.T("{0} Bilder ausgewählt"), _items.Count)
                Return If(_exifInfo?.FileName, "")
            End Get
        End Property

        ''' <summary>Ob es etwas zu zeigen gibt. Ist nichts gesetzt, steht statt der Reiter und
        ''' Felder nur <see cref="InfoPlaceholderText"/> in der Mitte.</summary>
        Public ReadOnly Property HasInfoContent As Boolean
            Get
                Return _isSummary OrElse Not String.IsNullOrEmpty(_path)
            End Get
        End Property

        ''' <summary>Warum gerade nichts zu sehen ist. Der Besitzer setzt den Text, denn nur er
        ''' kennt den Grund - kein Bild, mehrere oder ein Ordner.</summary>
        Public Property InfoPlaceholderText As String
            Get
                Return _placeholderText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_placeholderText, If(value, ""))
            End Set
        End Property

        Public Property ExifInfo As ExifData
            Get
                Return _exifInfo
            End Get
            Set(value As ExifData)
                Me.RaiseAndSetIfChanged(_exifInfo, If(value, New ExifData()))
                ' Der angezeigte Name kommt aus den Aufnahmedaten. Im Besitzer-Betrieb setzt sie
                ' der Betrachter oder der Editor, und dann meldet ihn sonst niemand.
                Me.RaisePropertyChanged(NameOf(Name))
                ' Und mit den Daten aendert sich, welche Zeilen ueberhaupt etwas zu sagen haben:
                ' ein Bild ohne Aufnahmedaten soll keine Reihe leerer Beschriftungen zeigen.
                RaiseRowVisibility()
            End Set
        End Property

        ' ── Welche Zeilen der Reiter "Allgemein" zeigt ───────────────────────────
        '
        ' Zwei Bedingungen je Zeile, und beide muessen stimmen: der Benutzer hat sie in den
        ' Einstellungen ausgewaehlt (siehe InfoPanelRowSettings), UND das Bild hat den Wert. Die
        ' zweite ist der Grund, warum das hier steht und nicht im XAML: eine angehakte Zeile ohne
        ' Wert waere eine Beschriftung mit Leere dahinter, und bei einem Scan ohne Aufnahmedaten
        ' waeren das sechs davon untereinander.

        Private Shared Function HasText(value As String) As Boolean
            Return Not String.IsNullOrWhiteSpace(value)
        End Function

        Public ReadOnly Property ShowDateTakenRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.DateTaken) AndAlso HasText(_exifInfo.DateTaken)
            End Get
        End Property

        Public ReadOnly Property ShowCameraRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Camera) AndAlso HasText(_exifInfo.Camera)
            End Get
        End Property

        Public ReadOnly Property ShowLensRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Lens) AndAlso HasText(_exifInfo.Lens)
            End Get
        End Property

        Public ReadOnly Property ShowApertureRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Aperture) AndAlso HasText(_exifInfo.Aperture)
            End Get
        End Property

        Public ReadOnly Property ShowShutterSpeedRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.ShutterSpeed) AndAlso HasText(_exifInfo.ShutterSpeed)
            End Get
        End Property

        Public ReadOnly Property ShowIsoRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Iso) AndAlso HasText(_exifInfo.ISO)
            End Get
        End Property

        Public ReadOnly Property ShowExposureCompensationRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.ExposureCompensation) AndAlso
                       HasText(_exifInfo.ExposureCompensation)
            End Get
        End Property

        Public ReadOnly Property ShowFocalLengthRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.FocalLength) AndAlso HasText(_exifInfo.FocalLength)
            End Get
        End Property

        Public ReadOnly Property ShowDimensionsRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Dimensions) AndAlso
                       HasText(_exifInfo.DimensionsText)
            End Get
        End Property

        Public ReadOnly Property ShowMegapixelsRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Megapixels) AndAlso HasText(_exifInfo.Megapixels)
            End Get
        End Property

        Public ReadOnly Property ShowAspectRatioRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.AspectRatio) AndAlso HasText(_exifInfo.AspectRatio)
            End Get
        End Property

        Public ReadOnly Property ShowColorSpaceRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.ColorSpace) AndAlso HasText(_exifInfo.ColorSpace)
            End Get
        End Property

        Public ReadOnly Property ShowFileSizeRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.FileSize) AndAlso HasText(_exifInfo.FileSize)
            End Get
        End Property

        Public ReadOnly Property ShowFileCreatedRow As Boolean
            Get
                If Not InfoPanelRowSettings.IsVisible(InfoPanelRow.FileCreated) OrElse Not HasText(_exifInfo.FileCreated) Then Return False
                ' Zeigt das Dateidatum auf die angezeigte Minute dasselbe wie das Aufnahmedatum
                ' darueber, steht es nur einmal da: zwei gleiche Zeilen sehen nach einem Fehler aus.
                ' Das passiert oft, wenn die Datei beim Kopieren von der Karte ihre Zeit behielt.
                ' Blendet jemand das Aufnahmedatum aus, bleibt das Dateidatum natuerlich stehen.
                Return Not (ShowDateTakenRow AndAlso
                            String.Equals(ExifService.FormatExifDate(_exifInfo.FileCreated),
                                          ExifService.FormatExifDate(_exifInfo.DateTakenDisplay), StringComparison.Ordinal))
            End Get
        End Property

        Public ReadOnly Property ShowFileModifiedRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.FileModified) AndAlso HasText(_exifInfo.FileModified)
            End Get
        End Property

        Public ReadOnly Property ShowFolderPathRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.FolderPath) AndAlso HasText(_exifInfo.FolderPath)
            End Get
        End Property

        Public ReadOnly Property ShowPlaceRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Place) AndAlso HasPlace
            End Get
        End Property

        Public ReadOnly Property ShowCopyrightRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Copyright) AndAlso HasText(_exifInfo.Copyright)
            End Get
        End Property

        ''' <summary>Die Zeile "Bewegtbild": nur bei einem Motion Photo und bei Bild oder Film eines
        ''' Live Photos. Ohne eigenen Haken in den Einstellungen: sie steht nur da, wo die Datei
        ''' mehr ist als ein Bild, und sagt dann, was ihr Abzeichen an der Kachel bedeutet.</summary>
        Public ReadOnly Property ShowMotionRow As Boolean
            Get
                Return _exifInfo.MotionKind <> MotionKind.None
            End Get
        End Property

        ''' <summary>Der Wert der Zeile "Bewegtbild", in der Sprache der Oberflaeche.</summary>
        Public ReadOnly Property MotionKindText As String
            Get
                Select Case _exifInfo.MotionKind
                    Case MotionKind.MotionPhoto : Return LocalizationService.T("Motion Photo, Film in der Datei")
                    Case MotionKind.LivePhotoImage : Return LocalizationService.T("Live Photo, Bild")
                    Case MotionKind.LivePhotoVideo : Return LocalizationService.T("Live Photo, Film")
                    Case Else : Return ""
                End Select
            End Get
        End Property

        ' Die beschreibenden Felder. Wie Ort und Urheberrecht nur mit Wert und nur, wenn der Haken
        ' gesetzt ist (ab Werk aus, siehe AppSettings). Der Wert kommt aus ExifInfo.Description,
        ' also aus derselben Rangfolge wie Dialog und Katalog.

        Private ReadOnly Property DescriptionInfo As ImageDescription
            Get
                Return If(_exifInfo?.Description, New ImageDescription())
            End Get
        End Property

        Public ReadOnly Property ShowTitleRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Title) AndAlso HasText(DescriptionInfo.Title)
            End Get
        End Property

        Public ReadOnly Property ShowHeadlineRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Headline) AndAlso HasText(DescriptionInfo.Headline)
            End Get
        End Property

        Public ReadOnly Property ShowDescriptionRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Description) AndAlso HasText(DescriptionInfo.Description)
            End Get
        End Property

        Public ReadOnly Property ShowCreatorRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Creator) AndAlso HasText(DescriptionInfo.Creator)
            End Get
        End Property

        Public ReadOnly Property ShowCreditRow As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Credit) AndAlso HasText(DescriptionInfo.Credit)
            End Get
        End Property

        ' ── Die drei BEREICHE unter dem Reiter ──────────────────────────────────
        '
        ' Anders als die Zeilen haengen sie NICHT am Bild: Sterne, Etikett und Stichwoerter sind
        ' immer bedienbar, auch an einem Bild, das noch keines von beidem traegt - das ist ja gerade
        ' der Sinn. Hier entscheidet deshalb allein der Haken.

        Public ReadOnly Property ShowRatingSection As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Rating)
            End Get
        End Property

        Public ReadOnly Property ShowColorLabelSection As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.ColorLabel)
            End Get
        End Property

        Public ReadOnly Property ShowTagsSection As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.Tags)
            End Get
        End Property

        Public ReadOnly Property ShowAiTagsSection As Boolean
            Get
                Return InfoPanelRowSettings.IsVisible(InfoPanelRow.AiTags) AndAlso
                       Not _isSummary AndAlso Not String.IsNullOrWhiteSpace(_path)
            End Get
        End Property

        Public ReadOnly Property AiTaggingAvailable As Boolean
            Get
                Return ImageTaggingService.Available
            End Get
        End Property

        Public ReadOnly Property CanAnalyzeAiTags As Boolean
            Get
                ' Auch ohne geladenes Modell: das Analysieren fragt dann nach dem Download.
                Return (AiTaggingAvailable OrElse AiModelService.RuntimeAvailable) AndAlso Not IsAiTagging AndAlso Not _isSummary AndAlso
                       Not String.IsNullOrWhiteSpace(_path) AndAlso Not IsReadOnly
            End Get
        End Property

        Public ReadOnly Property IsAiTagging As Boolean
            Get
                Return _isAiTagging
            End Get
        End Property

        Public ReadOnly Property AiTaggingStatus As String
            Get
                Return _aiTaggingStatus
            End Get
        End Property

        Public ReadOnly Property HasAiTaggingStatus As Boolean
            Get
                Return Not String.IsNullOrWhiteSpace(_aiTaggingStatus)
            End Get
        End Property

        ''' <summary>Der Block um Sterne und Farben. Er faellt erst weg, wenn BEIDE aus sind.</summary>
        Public ReadOnly Property ShowRatingOrColorLabelSection As Boolean
            Get
                Return ShowRatingSection OrElse ShowColorLabelSection
            End Get
        End Property

        ''' <summary>Drei Ueberschriften, von denen hoechstens eine steht: der Block heisst
        ''' "Bewertung &amp; Etikett", solange beides da ist, und sonst nach dem, was uebrig
        ''' bleibt. Als EIN Text mit wechselndem Inhalt waere er nicht uebersetzbar - der
        ''' Baumdurchlauf sieht nur Literale (siehe LocalizationService.ApplyTo).</summary>
        Public ReadOnly Property ShowRatingAndColorLabelHeading As Boolean
            Get
                Return ShowRatingSection AndAlso ShowColorLabelSection
            End Get
        End Property

        Public ReadOnly Property ShowRatingOnlyHeading As Boolean
            Get
                Return ShowRatingSection AndAlso Not ShowColorLabelSection
            End Get
        End Property

        Public ReadOnly Property ShowColorLabelOnlyHeading As Boolean
            Get
                Return ShowColorLabelSection AndAlso Not ShowRatingSection
            End Get
        End Property

        ''' <summary>Die Trennlinie ueber den Stichwoertern gehoert zu dem, was sie TRENNT: steht
        ''' ueber ihr nichts mehr, waere sie ein Strich unter dem Analysebild - und genau darunter
        ''' steht bewusst keiner (der dunkle Kasten grenzt sich selbst ab).</summary>
        Public ReadOnly Property ShowTagsSeparator As Boolean
            Get
                Return ShowTagsSection AndAlso ShowRatingOrColorLabelSection
            End Get
        End Property

        ''' <summary>Alle Zeilen auf einmal melden. Einzeln zu pruefen, welche sich geaendert hat,
        ''' braucht es nicht: das geschieht beim Bildwechsel und beim Umschalten im
        ''' Einstellungsdialog, also selten, und vergessen waere eine Zeile, die stehen bleibt.</summary>
        Private Sub RaiseRowVisibility()
            Me.RaisePropertyChanged(NameOf(ShowDateTakenRow))
            Me.RaisePropertyChanged(NameOf(ShowCameraRow))
            Me.RaisePropertyChanged(NameOf(ShowLensRow))
            Me.RaisePropertyChanged(NameOf(ShowApertureRow))
            Me.RaisePropertyChanged(NameOf(ShowShutterSpeedRow))
            Me.RaisePropertyChanged(NameOf(ShowIsoRow))
            Me.RaisePropertyChanged(NameOf(ShowExposureCompensationRow))
            Me.RaisePropertyChanged(NameOf(ShowFocalLengthRow))
            Me.RaisePropertyChanged(NameOf(ShowDimensionsRow))
            Me.RaisePropertyChanged(NameOf(ShowMegapixelsRow))
            Me.RaisePropertyChanged(NameOf(ShowAspectRatioRow))
            Me.RaisePropertyChanged(NameOf(ShowColorSpaceRow))
            Me.RaisePropertyChanged(NameOf(ShowFileSizeRow))
            Me.RaisePropertyChanged(NameOf(ShowFileCreatedRow))
            Me.RaisePropertyChanged(NameOf(ShowFileModifiedRow))
            Me.RaisePropertyChanged(NameOf(ShowFolderPathRow))
            Me.RaisePropertyChanged(NameOf(ShowPlaceRow))
            Me.RaisePropertyChanged(NameOf(ShowCopyrightRow))
            Me.RaisePropertyChanged(NameOf(ShowMotionRow))
            Me.RaisePropertyChanged(NameOf(MotionKindText))
            Me.RaisePropertyChanged(NameOf(ShowTitleRow))
            Me.RaisePropertyChanged(NameOf(ShowHeadlineRow))
            Me.RaisePropertyChanged(NameOf(ShowDescriptionRow))
            Me.RaisePropertyChanged(NameOf(ShowCreatorRow))
            Me.RaisePropertyChanged(NameOf(ShowCreditRow))
            Me.RaisePropertyChanged(NameOf(ShowRatingSection))
            Me.RaisePropertyChanged(NameOf(ShowColorLabelSection))
            Me.RaisePropertyChanged(NameOf(ShowTagsSection))
            Me.RaisePropertyChanged(NameOf(ShowAiTagsSection))
            Me.RaisePropertyChanged(NameOf(AiTaggingAvailable))
            Me.RaisePropertyChanged(NameOf(CanAnalyzeAiTags))
            Me.RaisePropertyChanged(NameOf(HasAiTaggingStatus))
            Me.RaisePropertyChanged(NameOf(ShowRatingOrColorLabelSection))
            Me.RaisePropertyChanged(NameOf(ShowRatingAndColorLabelHeading))
            Me.RaisePropertyChanged(NameOf(ShowRatingOnlyHeading))
            Me.RaisePropertyChanged(NameOf(ShowColorLabelOnlyHeading))
            Me.RaisePropertyChanged(NameOf(ShowTagsSeparator))
        End Sub

        Public Property ScopeImage As Bitmap
            Get
                Return _histogramImage
            End Get
            Set(value As Bitmap)
                Dim previous = _histogramImage
                Me.RaiseAndSetIfChanged(_histogramImage, value)
                Me.RaisePropertyChanged(NameOf(IsScopeFromThumbnail))
                ' Erst melden, dann freigeben: sonst zeichnet die Anzeige noch auf eine Bitmap,
                ' die es nicht mehr gibt.
                If previous IsNot Nothing AndAlso Not ReferenceEquals(previous, value) Then previous.Dispose()
            End Set
        End Property

        Public Property Rating As Integer
            Get
                Return _rating
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_rating, value)
                ' Den Wert am Element setzt der BESITZER, nicht das Panel: nur so kennt er den
                ' alten Stand und kann ihn zuruecknehmen, wenn der Immich-Server ablehnt.
                Dim affected = Targets()
                If affected.Count > 0 AndAlso PersistRating IsNot Nothing Then PersistRating.Invoke(affected, value)
            End Set
        End Property

        ''' <summary>Die betroffenen Bilder - eines oder alle markierten.</summary>
        Private Function Targets() As List(Of ImageItem)
            Return _items.Where(Function(i) i IsNot Nothing AndAlso Not String.IsNullOrEmpty(i.FilePath)).ToList()
        End Function

        ''' <summary>Wie eine Aenderung dauerhaft wird. Der BESITZER stellt diese Wege, denn nur er
        ''' weiss, ob ein Bild lokal liegt oder auf einem Immich-Server; das Panel kennt nur
        ''' <see cref="ImageItem"/>. Die Galerie teilt darin auf wie in ihrem eigenen Sternemenue:
        ''' lokale Pfade gebuendelt in den Katalog, Immich-Elemente einzeln an den Server, mit
        ''' Ruecknahme, falls der ablehnt.</summary>
        Public Property PersistRating As Action(Of IList(Of ImageItem), Integer)
        Public Property PersistFavorite As Action(Of IList(Of ImageItem), Boolean)
        Public Property PersistColorLabel As Action(Of IList(Of ImageItem), String)

        ''' <summary>Behalten oder Verwerfen dauerhaft machen. Ohne eigenen Weg des Besitzers schreibt
        ''' das Panel selbst in den Katalog; die Galerie stellt ihren, weil sie nach einem Verwerfen
        ''' ihren Filter neu anwenden muss, der Betrachter, weil er ein RAW+JPEG-Paar zusammen
        ''' markiert.</summary>
        Public Property PersistPickState As Action(Of IList(Of ImageItem), Integer)

        ''' <summary>Ein einzelnes Stichwort setzen (True) oder entfernen (False).</summary>
        Public Property PersistTag As Action(Of IList(Of ImageItem), String, Boolean)

        Public Property IsFavorite As Boolean
            Get
                Return _isFavorite
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isFavorite, value)
                Dim affected = Targets()
                If affected.Count > 0 AndAlso PersistFavorite IsNot Nothing Then PersistFavorite.Invoke(affected, value)
            End Set
        End Property

        Public Property ColorLabel As String
            Get
                Return _colorLabel
            End Get
            Set(value As String)
                Dim newLabel = If(value, "")
                _colorLabel = newLabel
                ' Aus der ORTSVARIABLEN schreiben und den Lauscher dabei stumm stellen. Beides
                ' zusammen, weil hier zwei Fallen liegen: das gesetzte Element meldet SOFORT, und
                ' das Neueinlesen sah die Auswahl dann halb geschrieben - ein Element rot, die
                ' uebrigen noch leer, also "gemischt", also leer. Der Rest der Schleife trug
                ' anschliessend genau dieses Leer weiter, und der Katalog bekam es auch (gemessen:
                ' von drei markierten Bildern behielt nur das erste die Farbe).
                _isWritingItems = True
                Try
                    For Each entry In _items
                        entry.ColorLabel = newLabel
                    Next
                Finally
                    _isWritingItems = False
                End Try
                Dim affected = Targets()
                If affected.Count > 0 AndAlso PersistColorLabel IsNot Nothing Then PersistColorLabel.Invoke(affected, newLabel)
                RaiseColorLabelChanged()
            End Set
        End Property

        ''' <summary>Markierung beim Aussortieren der Auswahl: -1 verworfen, 0 keine oder gemischt,
        ''' 1 behalten.</summary>
        Public ReadOnly Property IsPicked As Boolean
            Get
                Return _pickState > 0
            End Get
        End Property

        Public ReadOnly Property IsRejected As Boolean
            Get
                Return _pickState < 0
            End Get
        End Property

        ''' <summary>Liegt eines der gezeigten Bilder auf einem nicht erreichbaren Laufwerk
        ''' (ImageItem.IsOffline)? Dann zeigt die Leiste nur, was der Katalog weiss: Bewertung,
        ''' Etikett, Stichwoerter, Personen und Aufnahmedaten stehen da, aendern laesst sich nichts
        ''' davon, und die Datei wird nicht gelesen. Serverbilder sind davon nie betroffen.</summary>
        Public ReadOnly Property IsReadOnly As Boolean
            Get
                Return _items IsNot Nothing AndAlso _items.Any(Function(i) i IsNot Nothing AndAlso i.IsOffline)
            End Get
        End Property

        ''' <summary>Das Gegenstueck zu <see cref="IsReadOnly"/> fuer die Bindungen der
        ''' Bedienelemente.</summary>
        Public ReadOnly Property CanEditData As Boolean
            Get
                Return Not IsReadOnly
            End Get
        End Property

        ''' <summary>Der Grund als Hinweis an den gesperrten Bedienelementen, solange
        ''' <see cref="IsReadOnly"/> gilt; sonst Nothing, und es erscheint kein Hinweis.</summary>
        Public ReadOnly Property ReadOnlyTip As String
            Get
                Return If(IsReadOnly, GalleryViewModel.OfflineReasonText(_items), Nothing)
            End Get
        End Property

        ''' <summary>Gilt <see cref="IsReadOnly"/>, weil es den Ordner der Bilder nicht mehr gibt,
        ''' und nicht wegen des Laufwerks? Entscheidet ueber Symbol und Satz.</summary>
        Public ReadOnly Property IsReadOnlyMissing As Boolean
            Get
                Return IsReadOnly AndAlso _items.Where(Function(i) i IsNot Nothing AndAlso i.IsOffline).All(Function(i) i.IsFolderMissing)
            End Get
        End Property

        ''' <summary>Gilt <see cref="IsReadOnly"/> wegen des Laufwerks?</summary>
        Public ReadOnly Property IsReadOnlyDrive As Boolean
            Get
                Return IsReadOnly AndAlso Not IsReadOnlyMissing
            End Get
        End Property

        ''' <summary>Der Hinweis ueber den Angaben, solange <see cref="IsReadOnly"/> gilt.</summary>
        Public ReadOnly Property ReadOnlyHint As String
            Get
                Return FolderListing.ViewText(IsReadOnlyMissing)
            End Get
        End Property

        ''' <summary>Die Markierung lebt nur im lokalen Katalog; ein Serverbild hat keine.</summary>
        Public ReadOnly Property CanSetPickState As Boolean
            Get
                ' Offline bleiben die Knoepfe stehen; gesperrt sind sie ueber den Block, in dem sie
                ' stehen (CanEditData), und zeigen so weiter den Stand aus dem Katalog.
                Return PickTargets().Count > 0
            End Get
        End Property

        Private Function PickTargets() As List(Of ImageItem)
            Return Targets().Where(Function(i) Not i.IsRemoteAsset).ToList()
        End Function

        ''' <summary>Derselbe Zustand noch einmal nimmt die Markierung zurueck, wie beim Etikett.</summary>
        Private Sub TogglePickState(state As Integer)
            Dim affected = PickTargets()
            If affected.Count = 0 Then Return
            Dim target = If(_pickState = state, 0, state)
            _pickState = target
            If PersistPickState IsNot Nothing Then
                PersistPickState.Invoke(affected, target)
            Else
                ' Wie beim Etikett: der Lauscher bleibt waehrenddessen stumm, sonst laese er die
                ' halb geschriebene Auswahl als gemischt.
                _isWritingItems = True
                Try
                    For Each entry In affected
                        entry.PickState = target
                    Next
                Finally
                    _isWritingItems = False
                End Try
                LibraryService.Instance.SetPickStateForMany(affected.Select(Function(i) i.ItemPath), target, syncToXmp:=True)
            End If
            RaisePickStateChanged()
        End Sub

        Private Sub RaisePickStateChanged()
            Me.RaisePropertyChanged(NameOf(IsPicked))
            Me.RaisePropertyChanged(NameOf(IsRejected))
            Me.RaisePropertyChanged(NameOf(CanSetPickState))
        End Sub

        ' Die Anzeige fragt je Farbe einzeln - eine Meldung fuer alle waere hier kuerzer, aber die
        ' Bindungen heissen nun einmal so, und sie sind dieselben wie im Betrachter.
        Private Sub RaiseColorLabelChanged()
            Me.RaisePropertyChanged(NameOf(ColorLabel))
            ' NICHT "name" als Schleifenvariable: VB loest das auf die Eigenschaft Name auf.
            For Each propertyName In {NameOf(IsColorLabelOrange), NameOf(IsColorLabelRed), NameOf(IsColorLabelPink),
                                   NameOf(IsColorLabelPurple), NameOf(IsColorLabelBlue), NameOf(IsColorLabelCyan),
                                   NameOf(IsColorLabelTeal), NameOf(IsColorLabelGreen), NameOf(IsColorLabelYellow)}
                Me.RaisePropertyChanged(propertyName)
            Next
        End Sub

        Private Function HasColorLabel(hex As String) As Boolean
            Return String.Equals(_colorLabel, hex, StringComparison.OrdinalIgnoreCase)
        End Function

        Public ReadOnly Property IsColorLabelOrange As Boolean
            Get
                Return HasColorLabel("#F08A1A")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelRed As Boolean
            Get
                Return HasColorLabel("#E74C3C")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelPink As Boolean
            Get
                Return HasColorLabel("#F03B88")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelPurple As Boolean
            Get
                Return HasColorLabel("#8B5CF6")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelBlue As Boolean
            Get
                Return HasColorLabel("#3B82F6")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelCyan As Boolean
            Get
                Return HasColorLabel("#0891B2")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelTeal As Boolean
            Get
                Return HasColorLabel("#0F766E")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelGreen As Boolean
            Get
                Return HasColorLabel("#22C55E")
            End Get
        End Property

        Public ReadOnly Property IsColorLabelYellow As Boolean
            Get
                Return HasColorLabel("#FACC15")
            End Get
        End Property

        Public ReadOnly Property Tags As ObservableCollection(Of String)
        ''' <summary>Vom lokalen Modell erkannte Bildinhalte. Sie sind nicht bearbeitbar und bleiben
        ''' getrennt von manuellen bzw. importierten Stichwörtern.</summary>
        Public ReadOnly Property AiTags As ObservableCollection(Of AiImageTag)
        Public ReadOnly Property HasAiTags As Boolean
            Get
                Return AiTags IsNot Nothing AndAlso AiTags.Count > 0
            End Get
        End Property
        Public ReadOnly Property TagSuggestions As ObservableCollection(Of String)

        Public Property NewTagText As String
            Get
                Return _newTagText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_newTagText, If(value, ""))
            End Set
        End Property

        Private Sub AddTag()
            If IsReadOnly Then Return
            ' Ein Komma trennt mehrere Stichwoerter. Als EIN Wort kaeme "Urlaub, Strand" beim
            ' naechsten Lesen des Katalogs als zwei zurueck, auf einem Server bliebe es eines.
            Dim handled = False
            Dim assigned As New List(Of String)()
            For Each entry In KeywordTree.SplitInput(NewTagText)
                If AddSingleTag(entry, assigned) Then handled = True
            Next
            If Not handled Then Return
            AppSettingsService.RememberRecentKeywords(assigned)
            NewTagText = ""
            RefreshTagSuggestions()
        End Sub

        ''' <summary>Vergibt eine einzelne Eingabe. False, wenn damit nichts geschah: leer, oder das
        ''' Bild traegt das Wort schon.</summary>
        ''' <param name="assigned">Nimmt das Wort auf, wenn es wirklich vergeben wurde.</param>
        Private Function AddSingleTag(tag As String, assigned As List(Of String)) As Boolean
            ' Die Schreibweise bleibt, wie sie getippt wurde: aus einer Beistelldatei kommen
            ' Stichwoerter ebenfalls mit Grossbuchstaben, und Immich behaelt sie auch. Verglichen
            ' wird dafuer ohne Ruecksicht darauf - sonst stuende "Berlin" zweimal da.
            ' Ein getippter Weg ("Tiere > Hunde") vergibt das letzte Wort und merkt sich die
            ' Ordnung darueber. Am Bild steht weiter nur "Hunde". Die Ordnung wird auch dann
            ' gemerkt, wenn das Bild das Wort schon traegt: der Weg ist dann die ganze Absicht.
            Dim steps = KeywordTree.SplitPath(tag)
            If steps.Count > 1 Then
                LibraryService.Instance.SetKeywordPath(steps)
                tag = steps.Last()
                If Tags.Any(Function(existing) String.Equals(existing, tag, StringComparison.OrdinalIgnoreCase)) Then Return True
            End If
            If String.IsNullOrEmpty(tag) OrElse
               Tags.Any(Function(existing) String.Equals(existing, tag, StringComparison.OrdinalIgnoreCase)) Then Return False
            Tags.Add(tag)
            WriteTag(tag, add:=True)
            assigned.Add(tag)
            Return True
        End Function

        Private Sub RemoveTag(tag As String)
            If IsReadOnly OrElse Not Tags.Remove(tag) Then Return
            WriteTag(tag, add:=False)
            RefreshTagSuggestions()
        End Sub

        ''' <summary>Ein Stichwort hinzufuegen oder entfernen wirkt auf JEDES betroffene Bild.
        '''
        ''' Bei Mehrfachauswahl zeigt die Liste nur die gemeinsamen Stichwoerter. Deshalb wird hier
        ''' nicht die angezeigte Liste zurueckgeschrieben - das loeschte die eigenen Stichwoerter
        ''' jedes Bildes. Stattdessen wird das eine Wort gezielt hinzugefuegt oder entfernt.</summary>
        Private Sub WriteTag(tag As String, add As Boolean)
            If String.IsNullOrEmpty(tag) Then Return
            ' Nur die Bilder sammeln, bei denen sich wirklich etwas aendert - wer das Wort schon
            ' traegt (oder nicht traegt), braucht keinen Schreibvorgang und keinen Serveraufruf.
            Dim changed As New List(Of ImageItem)()
            For Each entry In _items
                If entry Is Nothing OrElse String.IsNullOrEmpty(entry.FilePath) Then Continue For
                Dim own = TagsOf(entry)
                Dim has = own.Contains(tag, StringComparer.OrdinalIgnoreCase)
                If add = has Then Continue For
                If add Then
                    own.Add(tag)
                Else
                    own.RemoveAll(Function(t) String.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
                End If
                entry.Tags = own
                changed.Add(entry)
            Next
            If changed.Count > 0 AndAlso PersistTag IsNot Nothing Then PersistTag.Invoke(changed, tag, add)
        End Sub

        ''' <summary>So viele zuletzt vergebene Stichwoerter stehen hoechstens oben.</summary>
        Friend Const RecentSuggestionLimit As Integer = 8

        Private Sub RefreshTagSuggestions()
            TagSuggestions.Clear()
            For Each tag In ArrangeTagSuggestions(LibraryService.Instance.GetAllTags(), AppSettingsService.Load().RecentKeywords)
                TagSuggestions.Add(tag)
            Next
        End Sub

        ''' <summary>Die Reihenfolge der Vorschlagsliste: oben die zuletzt vergebenen Stichwoerter, das
        ''' juengste zuerst, darunter die uebrigen, wie sie kommen. Jedes Wort steht einmal da, in der
        ''' Schreibweise des Katalogs. Was der Katalog nicht mehr kennt, steht auch oben nicht.</summary>
        Friend Shared Function ArrangeTagSuggestions(known As List(Of String), recent As IEnumerable(Of String)) As List(Of String)
            Dim top As New List(Of String)()
            For Each word In If(recent, Enumerable.Empty(Of String)())
                If top.Count >= RecentSuggestionLimit Then Exit For
                Dim index = known.FindIndex(Function(tag) String.Equals(tag, word, StringComparison.OrdinalIgnoreCase))
                If index >= 0 AndAlso Not top.Contains(known(index)) Then top.Add(known(index))
            Next
            If top.Count = 0 Then Return known
            Dim raised As New HashSet(Of String)(top, StringComparer.Ordinal)
            Return top.Concat(known.Where(Function(tag) Not raised.Contains(tag))).ToList()
        End Function

        Public Property SelectedInfoTab As InfoSidebarTab
            Get
                Return _selectedTab
            End Get
            Set(value As InfoSidebarTab)
                Me.RaiseAndSetIfChanged(_selectedTab, value)
                For Each propertyName In {NameOf(IsInfoTabGeneral), NameOf(IsInfoTabPeople), NameOf(IsInfoTabExif),
                                       NameOf(IsInfoTabIptc), NameOf(IsInfoTabXmp), NameOf(IsInfoTabIcc)}
                    Me.RaisePropertyChanged(propertyName)
                Next
            End Set
        End Property

        Private Sub SetInfoTab(tabName As String)
            Select Case If(tabName, "").Trim().ToLowerInvariant()
                Case "people"
                    SelectedInfoTab = InfoSidebarTab.People
                Case "exif"
                    SelectedInfoTab = InfoSidebarTab.Exif
                Case "iptc"
                    SelectedInfoTab = InfoSidebarTab.Iptc
                Case "xmp"
                    SelectedInfoTab = InfoSidebarTab.Xmp
                Case "icc"
                    SelectedInfoTab = InfoSidebarTab.Icc
                Case Else
                    SelectedInfoTab = InfoSidebarTab.General
            End Select
        End Sub

        Public ReadOnly Property IsInfoTabGeneral As Boolean
            Get
                Return _selectedTab = InfoSidebarTab.General
            End Get
        End Property

        ''' <summary>Der Personen-Reiter gilt nur, solange es ihn gibt (siehe
        ''' <see cref="HasPeopleTab"/>) - ein Inhalt ohne Reiter waere nicht mehr zu verlassen.</summary>
        Public ReadOnly Property IsInfoTabPeople As Boolean
            Get
                Return _selectedTab = InfoSidebarTab.People AndAlso HasPeopleTab
            End Get
        End Property

        ' Die vier Metadaten-Reiter gibt es im Sammelmodus nicht: sie beschreiben genau eine Datei.
        ' Ohne diese Sperre blieb bei mehreren Bildern die Ueberschrift des zuletzt gewaehlten
        ' Reiters allein stehen - und die Reiterleiste zum Zuruecksschalten ist dort ausgeblendet.
        Public ReadOnly Property IsInfoTabExif As Boolean
            Get
                Return Not _isSummary AndAlso _selectedTab = InfoSidebarTab.Exif
            End Get
        End Property

        Public ReadOnly Property IsInfoTabIptc As Boolean
            Get
                Return Not _isSummary AndAlso _selectedTab = InfoSidebarTab.Iptc
            End Get
        End Property

        Public ReadOnly Property IsInfoTabXmp As Boolean
            Get
                Return Not _isSummary AndAlso _selectedTab = InfoSidebarTab.Xmp
            End Get
        End Property

        Public ReadOnly Property IsInfoTabIcc As Boolean
            Get
                Return Not _isSummary AndAlso _selectedTab = InfoSidebarTab.Icc
            End Get
        End Property

        Public ReadOnly Property SetInfoTabCommand As ICommand
        Public ReadOnly Property SetRatingCommand As ICommand
        Public ReadOnly Property ToggleFavoriteCommand As ICommand
        Public ReadOnly Property TogglePickedCommand As ICommand
        Public ReadOnly Property ToggleRejectedCommand As ICommand
        Public ReadOnly Property SetColorLabelCommand As ICommand
        Public ReadOnly Property AddTagCommand As ICommand
        Public ReadOnly Property RemoveTagCommand As ICommand
        Public ReadOnly Property RemoveAiTagCommand As ICommand
        Public ReadOnly Property OpenTagSearchCommand As ICommand
        Public ReadOnly Property OpenAiTagSearchCommand As ICommand
        Public ReadOnly Property AnalyzeAiTagsCommand As ICommand
        Public ReadOnly Property ScanFacesCommand As ICommand

        ''' <summary>"Gesicht markieren": der Besitzer laesst ein Rechteck aufziehen. Nur, wo er
        ''' <see cref="BeginMarkFace"/> gesetzt hat.</summary>
        Public ReadOnly Property MarkFaceCommand As ICommand

        ' ---------------------------------------------------------------- Navigator

        ' Der Navigator unten in der Leiste: das Bild klein, darauf der gerade gross gezeigte
        ' Ausschnitt als Rechteck, das sich ziehen laesst (Controls.ViewportNavigator). Betrachter
        ' und Editor halten Zoom und Schwenk in ihren Ansichten; die melden hier, was zu sehen ist
        ' (UpdateNavigator), und hoeren auf NavigatorPanRequested. Die Galerie setzt nichts, dort
        ' bleibt er aus.
        Private _navigatorImage As Avalonia.Media.IImage
        Private _navigatorRect As Avalonia.Rect
        Private _navigatorAspect As Double = 1.5

        ''' <summary>Gezogen: die gewuenschte Mitte des Ausschnitts, auf das Bild bezogen (0 bis 1).</summary>
        Public Event NavigatorPanRequested As EventHandler(Of Avalonia.Point)

        Public ReadOnly Property NavigatorPanCommand As ICommand

        Public ReadOnly Property NavigatorImage As Avalonia.Media.IImage
            Get
                Return _navigatorImage
            End Get
        End Property

        ''' <summary>Der sichtbare Ausschnitt, auf das Bild bezogen (0 bis 1).</summary>
        Public ReadOnly Property NavigatorRect As Avalonia.Rect
            Get
                Return _navigatorRect
            End Get
        End Property

        Public ReadOnly Property NavigatorAspect As Double
            Get
                Return _navigatorAspect
            End Get
        End Property

        ''' <summary>Nur, wenn ein Bild da ist und nicht das ganze zu sehen ist.</summary>
        Public ReadOnly Property HasNavigator As Boolean
            Get
                Return _navigatorImage IsNot Nothing AndAlso Controls.ViewportNavigator.HasViewport(_navigatorRect)
            End Get
        End Property

        ''' <summary>Was die Ansicht gerade zeigt. Nothing oder ein leerer Ausschnitt blenden den
        ''' Navigator aus. Meldet nur, was sich geaendert hat: die Ansichten rufen das bei jedem
        ''' Schritt eines Schwenks.</summary>
        Public Sub UpdateNavigator(image As Avalonia.Media.IImage, rect As Avalonia.Rect, aspect As Double)
            Dim hadNavigator = HasNavigator
            If Not Object.ReferenceEquals(_navigatorImage, image) Then
                _navigatorImage = image
                Me.RaisePropertyChanged(NameOf(NavigatorImage))
            End If
            If _navigatorRect <> rect Then
                _navigatorRect = rect
                Me.RaisePropertyChanged(NameOf(NavigatorRect))
            End If
            If aspect > 0 AndAlso Not Double.IsNaN(aspect) AndAlso Math.Abs(_navigatorAspect - aspect) > 0.0001 Then
                _navigatorAspect = aspect
                Me.RaisePropertyChanged(NameOf(NavigatorAspect))
            End If
            If HasNavigator <> hadNavigator Then Me.RaisePropertyChanged(NameOf(HasNavigator))
        End Sub

    End Class

End Namespace
