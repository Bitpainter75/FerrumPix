Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Input.Platform
Imports Avalonia.Markup.Xaml
Imports Avalonia.Interactivity
Imports Avalonia.LogicalTree
Imports Avalonia.Threading
Imports Avalonia.Media.Imaging
Imports Avalonia.VisualTree
Imports FerrumPix.Controls
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports FerrumPix.ViewModels
Imports System.Collections
Imports System.Collections.Generic
Imports System.Collections.Specialized
Imports System.ComponentModel
Imports System.Linq
Imports System.Threading.Tasks

Namespace Views

    Public Class GalleryView
        Inherits UserControl
        Implements IModeView

        Private Shared ReadOnly FerrumPixPathsFormat As DataFormat(Of String) =
            DataFormat.CreateStringApplicationFormat("FerrumPixPaths")

        Private _initialSelectionDone As Boolean = False
        Private _dragStartPoint As Avalonia.Point
        Private _dragStartItem As ImageItem
        ' Der Druck, der den Zug begonnen hat. DoDragDropAsync verlangt ein Druck-Ereignis, und
        ' der Wechsel an den nativen Zug beim Verlassen des Fensters kommt erst mitten in der Geste.
        Private _dragStartArgs As PointerPressedEventArgs
        Private _customInternalDragActive As Boolean
        Private _customDragPressArgs As PointerPressedEventArgs
        Private _customDragHasServerAssets As Boolean
        ' Der Zeiger steht gerade ausserhalb des Fensters; die Uebergabe an den nativen Zug laeuft.
        Private _customDragOutside As Boolean
        Private _externalHandoverPending As Boolean
        Private _customDragPaths As List(Of String)
        Private _customDropFolder As String
        Private _customDropNode As VirtualNavigationNode
        Private _selectionAnchor As ImageItem
        Private _observedVm As GalleryViewModel
        Private _spaceOverviewActive As Boolean = False
        Private _isDragging As Boolean = False
        Private _contextMenuItem As ImageItem
        Private _folderTreeContextNode As FolderNode
        Private _suppressFolderTreeSelectionChange As Boolean = False
        ''' <summary>Der Ordner, auf dem die linke Taste im Baum gedrueckt wurde; siehe
        ''' <see cref="OnFolderTreePointerReleased"/>.</summary>
        Private _folderTreeClickNode As FolderNode
        ''' <summary>War er da schon ausgewaehlt? Dann meldet der Baum keine neue Auswahl, und das
        ''' Loslassen liest seine Unterordner neu.</summary>
        Private _folderTreeClickedSelected As Boolean = False
        Private _restoringFolderTreeSelection As Boolean = False
        Private _clearingNavigationSelection As Boolean = False
        Private _viewportThumbnailRefreshQueued As Boolean = False
        Private _scrollHandlersAttached As Boolean = False
        Private _isAttached As Boolean = False
        Private _suppressNextGalleryContextMenu As Boolean = False
        ' Der Ordnerwechsel leert DisplayItems, bevor sein asynchroner Ladevorgang die neuen Zeilen
        ' liefert. Der Versatz muss deshalb ein zweites Mal gesetzt werden, sobald dieses erste
        ' Anzeigefenster wirklich besteht (siehe OnDisplayItemsCollectionChanged).
        Private _pendingFolderScrollReset As String
        Private ReadOnly _thumbnailTracker As New ViewportThumbnailTracker()
        ''' <summary>Was die Repeater der drei Kachelansichten wirklich aufgebaut haben: das wird
        ''' angefragt und vor der Verdraengung geschuetzt, unabhaengig vom gerechneten Bereich des
        ''' Trackers (siehe RealizedTileThumbnails).</summary>
        Private ReadOnly _realizedTiles As New RealizedTileThumbnails()

        ''' <summary>Aussenmass EINER Zeile der Listenansicht: Grid-Hoehe 72, dazu BorderThickness 2
        ''' oben und unten und Margin="5,3" mit 3 oben und unten (Border.thumb-card.list-row).
        '''
        ''' EINE Zahl fuer alle vier Rechnungen - Sichtfenster, Sprung zu einem Eintrag,
        ''' Fenstergroesse und Zeilenzahl fuer BILD AUF/BILD AB. Als sie an einer Stelle stehenblieb,
        ''' rollte die Ansicht mit 82 und blaetterte mit 78; das faellt nicht als Fehler auf, sondern
        ''' nur als Sprung, der ein paar Zeilen zu weit geht. Und die virtuelle Hoehe muss dem
        ''' GERENDERTEN Aussenmass entsprechen: mit der blossen Grid-Hoehe endet der Rollbereich vor
        ''' dem unteren Rand des letzten Eintrags.</summary>
        Private Const ListItemSlotHeight As Double = 82

        ' Die gemessene Zeilenhoehe wird festgehalten, statt sie bei jedem Scroll-Tick neu zu
        ' uebernehmen. Sie ist eine Eigenschaft der Kachelvorlage und aendert sich nur mit der
        ' Kachelgroesse oder der Schrift, nicht mit der Scrollposition.
        Private _latchedSlotHeight As Double = 0
        Private _latchedSlotThumbnailSize As Double = -1
        Private _latchedSlotTileGap As Double = -1
        ' Die Zahl der Angabenzeilen unter der Kachel ist waehlbar und aendert ihre Hoehe; eine
        ' gemerkte Hoehe gilt nur fuer dieselbe Zahl.
        Private _latchedSlotCaptionRows As Integer = -1
        ' Die Metriken werden im heissen Scrollpfad gebraucht. Das Durchlaufen des visuellen
        ' Baums ist nur nach einer Breiten-, Ansichts- oder Kachelgrössenänderung nötig.
        '
        ' DIE SCHRIFTGROESSE GEHOERT IN DEN SCHLUESSEL. Die Zeilenhoehe ist eine Eigenschaft der
        ' Kachelvorlage, und deren Beschriftungszeile misst sich selbst - sie haengt also an der
        ' Schrift, nicht nur an der Kachelgroesse (siehe LatchSlotHeight). Ohne den Schriftversatz
        ' im Schluessel kehrt der Cache vor der Neumessung zurueck, der gehaltene Wert kann sich
        ' nach einer Schriftaenderung nie mehr korrigieren, und aus einer falschen Zeilenhoehe
        ' folgt ein falscher Rollbereich.
        Private _cachedMetricsThumbnailSize As Double = -1
        Private _cachedMetricsTileGap As Double = -1
        Private _cachedMetricsCaptionRows As Integer = -1
        Private _cachedMetricsViewportWidth As Double = -1
        Private _cachedMetricsFontOffset As Integer = Integer.MinValue
        Private _cachedMetricsColumns As Integer
        Private _cachedMetricsSlotHeight As Double
        Private _collageDialogOverlay As CollageDialogOverlayView

        ''' <summary>Die Collage ist ein seltenes Werkzeug. Ihr großer Overlay-Baum wird deshalb
        ''' erst beim ersten Öffnen gebaut und anschließend wie alle Modusansichten behalten.</summary>
        Private Sub EnsureCollageDialogOverlay()
            If _collageDialogOverlay IsNot Nothing Then Return
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCollageDialogOpen Then Return
            _collageDialogOverlay = New CollageDialogOverlayView With {.DataContext = vm}
            Me.FindControl(Of ContentControl)("CollageDialogHost").Content = _collageDialogOverlay
            LocalizationService.ApplyTo(_collageDialogOverlay)
        End Sub

        Private _keywordManagerOverlay As KeywordManagerOverlayView

        ''' <summary>Der Dialog zum Ordnen der Stichwoerter entsteht wie die Collage erst beim
        ''' ersten Oeffnen und bleibt danach dieselbe Instanz.</summary>
        Private Sub EnsureKeywordManagerOverlay()
            If _keywordManagerOverlay IsNot Nothing Then Return
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsKeywordManagerOpen Then Return
            _keywordManagerOverlay = New KeywordManagerOverlayView With {.DataContext = vm.KeywordManager}
            Me.FindControl(Of ContentControl)("KeywordManagerHost").Content = _keywordManagerOverlay
            LocalizationService.ApplyTo(_keywordManagerOverlay)
        End Sub

        ''' <summary>Die Flaeche des Dialogs, der gerade in der Galerie offen ist, sonst Nothing.</summary>
        Friend ReadOnly Property OpenDialogOverlay As Control
            Get
                Dim vm = GetVm()
                If vm Is Nothing Then Return Nothing
                If vm.IsCollageDialogOpen Then Return _collageDialogOverlay
                If vm.IsKeywordManagerOpen Then Return _keywordManagerOverlay
                Return Nothing
            End Get
        End Property

        Private Sub OnManageKeywordsClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.OpenKeywordManager()
        End Sub

        ''' <summary>Gibt dem Repeater der Gruppenansicht seine Fabrik mit getrennten Vorraeten fuer
        ''' Kopfzeile und Kachel (siehe GalleryGroupElementFactory). Im Code und nicht im XAML: die
        ''' Kachelvorlage steht dort weiter unten, und StaticResource loest zur Konstruktionszeit
        ''' auf. FindResource vom Repeater aus findet beide, die Kachel im Grid darueber und die
        ''' Kopfzeile in den Ressourcen der Ansicht.</summary>
        Private Sub AttachGroupElementFactory()
            Dim groupRepeater = Me.FindControl(Of ItemsRepeater)("GalleryGroupRepeater")
            If groupRepeater Is Nothing Then Return
            Dim headerTemplate = TryCast(groupRepeater.FindResource("GalleryGroupHeaderTemplate"), Avalonia.Controls.Templates.IDataTemplate)
            Dim tileTemplate = TryCast(groupRepeater.FindResource("GalleryTileTemplate"), Avalonia.Controls.Templates.IDataTemplate)
            If headerTemplate Is Nothing OrElse tileTemplate Is Nothing Then Return
            groupRepeater.ItemTemplate = New GalleryGroupElementFactory(headerTemplate, tileTemplate)
        End Sub

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            AttachGroupElementFactory()
            For Each repeaterName In {"GalleryGridRepeater", "GalleryGroupRepeater", "GalleryWallRepeater"}
                _realizedTiles.Attach(Me.FindControl(Of ItemsRepeater)(repeaterName))
            Next
            AddHandler DataContextChanged, AddressOf OnViewDataContextChanged
            ContextMenuAttachment.Attach(Me.FindControl(Of Grid)("GalleryRootGrid"), AddressOf OnContextRequested)
            HookFooterZoomFit()
            HookSidebarTabLabelsFit()
            AddHandler AttachedToVisualTree, AddressOf OnGalleryAttachedToVisualTree
            AddHandler DetachedFromVisualTree, AddressOf OnGalleryDetachedFromVisualTree
            Me.AddHandler(InputElement.GotFocusEvent, AddressOf OnDescendantGotFocus, RoutingStrategies.Bubble)
            ' Tunnel: ESC bricht einen laufenden Galeriezug ab, bevor ein Kind die Taste verbraucht
            ' oder OnKeyDown daraus "Auswahl aufheben" macht.
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf OnCustomInternalDragKeyDown, RoutingStrategies.Tunnel)
            AddHandler PointerCaptureLost, AddressOf OnCustomInternalPointerCaptureLost
            Dim folderSplitter = Me.FindControl(Of GridSplitter)("FolderSidebarSplitter")
            If folderSplitter IsNot Nothing Then AddHandler folderSplitter.DragCompleted, AddressOf OnFolderSidebarSplitterDragCompleted
            Dim infoSplitter = Me.FindControl(Of GridSplitter)("InfoSidebarSplitter")
            If infoSplitter IsNot Nothing Then AddHandler infoSplitter.DragCompleted, AddressOf OnInfoSidebarSplitterDragCompleted
            ApplySidebarColumns()
            Dim tree = Me.FindControl(Of TreeView)("FolderTreeView")
            If tree IsNot Nothing Then
                tree.AddHandler(InputElement.PointerPressedEvent, AddressOf OnFolderTreePointerPressedTunnel, RoutingStrategies.Tunnel)
                ' Bubble und auch fuer behandelte: laeuft NACH dem Fokus, den Avalonia beim
                ' Loslassen auf den Eintrag setzt, siehe OnFolderTreePointerReleased.
                tree.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnFolderTreePointerReleased,
                                RoutingStrategies.Bubble, handledEventsToo:=True)
                tree.AddHandler(InputElement.KeyDownEvent, AddressOf OnFolderTreeKeyDown,
                                RoutingStrategies.Bubble, handledEventsToo:=True)
            End If
            Me.AddHandler(InputElement.PointerPressedEvent, AddressOf ForgetFolderTreeTargetOnPointer, RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf ForgetFolderTreeTargetOnKey, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Jeder Klick in den Bildbereich holt den Fokus zur Galerie, mit jeder Taste, siehe
            ' OnGalleryContentPointerPressedTunnel. Tunnel und auch fuer behandelte Klicks, weil
            ' Kacheln den Mittelklick selbst verbrauchen.
            For Each contentName In {"GalleryGroupScrollViewer", "GalleryWallScrollViewer",
                                     "GalleryGridScrollViewer", "GalleryListScrollViewer", "GalleryMap"}
                Me.FindControl(Of Control)(contentName)?.AddHandler(InputElement.PointerPressedEvent,
                    AddressOf OnGalleryContentPointerPressedTunnel, RoutingStrategies.Tunnel, handledEventsToo:=True)
            Next
            ' Das Control gehört dieser View-Instanz - kein Abmelden nötig, sie sterben gemeinsam.
            Dim scrubber = Me.FindControl(Of GalleryTimelineScrubber)("GalleryTimelineScrubber")
            If scrubber IsNot Nothing Then AddHandler scrubber.ScrubRequested, AddressOf OnTimelineScrubRequested

            ' Der Streifen unter der Karte ist der Filmstreifen von Betrachter und Editor: dasselbe
            ' Nachladen der Vorschaubilder fuer sein Sichtfenster, dasselbe Blaettern mit dem Rad.
            _mapStripController = New FilmstripInteractionController(Me, New ViewportThumbnailTracker(),
                Function() GetVm()?.MapSelection,
                Function() If(GetVm() Is Nothing, -1, GetVm().MapStripIndex),
                listBoxName:="MapFilmstripListBox")
            Dim mapStrip = Me.FindControl(Of ListBox)("MapFilmstripListBox")
            If mapStrip IsNot Nothing Then
                _mapStripController.AttachTo(mapStrip)
                ' Tunnel wie im Editor: sonst verbraucht der ScrollViewer der Liste das Rad, bevor
                ' es hier ankommt.
                mapStrip.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf OnMapStripWheelChanged, RoutingStrategies.Tunnel)
            End If
        End Sub

        Private ReadOnly _mapStripController As FilmstripInteractionController

        Private Sub OnMapStripWheelChanged(sender As Object, e As PointerWheelEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.MapSelection.Count = 0 Then Return
            vm.NavigateMapStripByWheel(e.Delta.Y)
            e.Handled = True
        End Sub

        ''' <summary>Liegt das Element im Streifen unter der Karte? Dort meint ein Doppelklick das
        ''' Haeufchen und nicht die ganze Galerie.</summary>
        Private Function IsInMapStrip(control As Object) As Boolean
            Dim visual = TryCast(control, Avalonia.Visual)
            Dim strip = Me.FindControl(Of ListBox)("MapFilmstripListBox")
            If visual Is Nothing OrElse strip Is Nothing Then Return False
            Return visual.GetVisualAncestors().Contains(strip)
        End Function

        ''' <summary>Die Stichwortliste vor dem Aufklappen neu einlesen. Sie kommt aus dem Katalog
        ''' und aendert sich, sobald irgendwo ein Stichwort vergeben oder entfernt wird - eine
        ''' einmal gebaute Liste waere schon beim naechsten Bild veraltet.</summary>
        Private Sub OnTagFilterButtonClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.RefreshTagFilterOptions()
        End Sub

        ''' <summary>Die Personenliste entsteht beim Oeffnen neu - nach einem Durchlauf sind neue
        ''' Gruppen dabei, nach einer Benennung neue Namen.</summary>
        Private Sub OnPersonFilterButtonClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.RefreshPersonFilterOptions()
        End Sub

        ''' <summary>Im Personen-Menue: auf den ganzen Katalog schalten, weil gesuchte Personen
        ''' in diesem Ordner nicht vorkommen. Derselbe Schalter wie neben dem Suchfeld.</summary>
        Private Sub OnShowPersonsOfWholeCatalogClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.ShowPersonsOfWholeCatalog()
            e.Handled = True
        End Sub

        ''' <summary>Eine Person dazunehmen oder abwaehlen. Ueber den Datenkontext der Schaltflaeche,
        ''' nicht ueber eine Bindung: der Inhalt eines Aufklappfensters haengt nicht im Baum der
        ''' Ansicht (gleicher Grund wie bei den Stichwoertern).</summary>
        Private Sub OnPersonFilterItemClick(sender As Object, e As RoutedEventArgs)
            Dim entry = TryCast(TryCast(sender, Button)?.DataContext, PersonFilterOption)
            If entry Is Nothing Then Return
            GetVm()?.TogglePersonFilter(entry.Id)
            ScrollFilterListToTop(sender)
        End Sub

        ''' <summary>Die Ortsliste entsteht beim Oeffnen neu - nach einem Einlesen sind neue Orte
        ''' dabei, und das Nachziehen aelterer Eintraege laeuft im Hintergrund.</summary>
        Private Sub OnPlaceFilterButtonClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.RefreshPlaceFilterOptions()
        End Sub

        ''' <summary>Im Orte-Menue: auf den ganzen Katalog schalten, weil Orte des Katalogs in
        ''' diesem Ordner nicht vorkommen. Derselbe Schalter wie neben dem Suchfeld.</summary>
        Private Sub OnShowPlacesOfWholeCatalogClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.ShowPlacesOfWholeCatalog()
            e.Handled = True
        End Sub

        ''' <summary>Einen Ort dazunehmen oder abwaehlen. Ueber den Datenkontext der Schaltflaeche,
        ''' gleicher Grund wie bei Personen und Stichwoertern. Es geht der GANZE Eintrag hinueber,
        ''' nicht nur der Name: dieselbe Stadt kann lokal und auf dem Server stehen, und nur der
        ''' Eintrag weiss, welcher von beiden gemeint war.</summary>
        Private Sub OnPlaceFilterItemClick(sender As Object, e As RoutedEventArgs)
            Dim entry = TryCast(TryCast(sender, Button)?.DataContext, PlaceFilterOption)
            If entry Is Nothing Then Return
            GetVm()?.TogglePlaceFilter(entry)
            ScrollFilterListToTop(sender)
        End Sub

        ''' <summary>Mausradklick auf einen Filter- oder Sortierknopf setzt ihn auf den Standard
        ''' zurueck, ohne das Menue zu oeffnen.
        '''
        ''' Am Druck und nicht am Klick: ein Klick entsteht nur mit der LINKEN Taste, und genau die
        ''' oeffnet das Aufklappfenster. Aus demselben Grund kommt sich hier nichts in die Quere -
        ''' die mittlere Taste laesst der Knopf von sich aus liegen.
        '''
        ''' Welcher Knopf gemeint ist, sagt sein Tag. Ein eigener Handler je Knopf waere viermal
        ''' derselbe Rumpf mit einer anderen Zeile in der Mitte.</summary>
        Private Sub OnFilterButtonPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim button = TryCast(sender, Button)
            If button Is Nothing Then Return
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Der Flyout misst seine Wunschbreite BEIM Öffnen. Click käme dafür zu spät,
            ' weil der Button das Flyout im selben Ereignis öffnet. Die Quellenliste wird
            ' deshalb schon beim linken Druck aktualisiert.
            If e.GetCurrentPoint(button).Properties.IsLeftButtonPressed Then
                Select Case TryCast(button.Tag, String)
                    Case "Person" : vm.RefreshPersonFilterOptions()
                    Case "Place" : vm.RefreshPlaceFilterOptions()
                    Case "Tag" : vm.RefreshTagFilterOptions()
                End Select
                Return
            End If
            If Not e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed Then Return
            Select Case TryCast(button.Tag, String)
                Case "Person" : vm.ClearPersonFilter()
                Case "Place" : vm.ClearPlaceFilter()
                Case "Tag" : vm.ClearTagFilter()
                Case "Filter" : vm.ClearFilters()
                Case "Sort" : vm.ResetSort()
            End Select
            e.Handled = True
        End Sub

        ''' <summary>Ein Stichwort dazunehmen oder abwaehlen. Ueber den Datenkontext der
        ''' Schaltflaeche, nicht ueber eine Bindung: der Inhalt eines Aufklappfensters haengt nicht
        ''' im Baum der Ansicht, und eine Bindung ueber den Vorfahren findet dort nichts.</summary>
        Private Sub OnTagFilterItemClick(sender As Object, e As RoutedEventArgs)
            Dim entry = TryCast(TryCast(sender, Button)?.DataContext, TagFilterOption)
            If entry Is Nothing Then Return
            ' Den EINTRAG durchreichen, nicht nur seinen Namen: nur er weiss, ob das Stichwort vom
            ' Server kommt und welche Kennung es dort hat.
            GetVm()?.ToggleTagFilter(entry)
            ' Im Baum bleibt die Zeile, wo sie ist; nach oben rollen hiesse sie aus dem Blick nehmen.
            If Not entry.ShowsTree Then ScrollFilterListToTop(sender)
        End Sub

        ''' <summary>Der Pfeil vor einem Stichwort mit Familie klappt sie auf oder zu.</summary>
        Private Sub OnTagFilterExpandClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.ToggleTagExpanded(TryCast(TryCast(sender, Button)?.DataContext, TagFilterOption))
        End Sub

        ''' <summary>Nach oben rollen, nachdem eine Zeile an- oder abgewaehlt wurde.
        '''
        ''' Das Angewaehlte wandert in der Liste nach oben. Wer weit unten geklickt hat, sieht danach
        ''' nur, dass seine Zeile verschwunden ist - dass sie an den Anfang gesprungen ist, steht
        ''' ausserhalb des sichtbaren Ausschnitts.
        '''
        ''' Der Bildlauf wird NACHGESTELLT: das Umsortieren laeuft im Klick selbst, und der
        ''' ScrollViewer kennt seinen neuen Inhalt erst danach. Und er wird ueber den Vorfahrenpfad
        ''' des Angeklickten gesucht, weil der Inhalt eines Aufklappfensters nicht im Baum der
        ''' Ansicht haengt und ueber den Namen nicht zu finden ist.</summary>
        Private Shared Sub ScrollFilterListToTop(sender As Object)
            Dim scrollViewer = FindFilterListScrollViewer(TryCast(sender, Control))
            If scrollViewer Is Nothing Then Return
            Dispatcher.UIThread.Post(Sub()
                                         Try
                                             scrollViewer.Offset = New Avalonia.Vector(scrollViewer.Offset.X, 0)
                                         Catch ex As Exception
                                             DiagnosticLogService.LogException("Galerie.FilterlisteNachOben", ex)
                                         End Try
                                     End Sub, DispatcherPriority.Background)
        End Sub

        ''' <summary>Der ScrollViewer, in dem die angeklickte Zeile liegt - oder NICHTS.
        '''
        ''' DER WEG ENDET AM AUFKLAPPFENSTER. Der logische Elternpfad eines Flyout-Inhalts fuehrt
        ''' weiter zu dem Knopf, der es geoeffnet hat, und damit mitten in die Galerie hinein. Ohne
        ''' diese Grenze faende die Dateityp-Liste - die gar keinen eigenen ScrollViewer hat - den
        ''' der KACHELFLAECHE und rollte beim Klick die ganze Galerie nach oben.</summary>
        Private Shared Function FindFilterListScrollViewer(start As Control) As ScrollViewer
            Dim current = start
            Dim depth = 0
            While current IsNot Nothing
                Dim found = TryCast(current, ScrollViewer)
                If found IsNot Nothing Then Return found
                If TypeOf current Is Avalonia.Controls.FlyoutPresenter OrElse
                   TypeOf current Is Avalonia.Controls.Primitives.Popup OrElse
                   TypeOf current Is Avalonia.Controls.Primitives.PopupRoot Then Return Nothing
                ' Harte Grenze wie beim Ziel-Elternpfad: ein Ring im Baum liesse den Anzeigefaden
                ' sonst nicht mehr zurueckkehren, und weil auch die Zeitgeber auf ihm laufen, meldet
                ' sich nicht einmal ein Zeitablauf.
                depth += 1
                If depth > 64 Then Return Nothing
                Dim nextParent = If(TryCast(current.Parent, Control), current.GetVisualParent(Of Control)())
                If Object.ReferenceEquals(nextParent, current) Then Return Nothing
                current = nextParent
            End While
            Return Nothing
        End Function

        ''' <summary>"Alle" beim Aufnahmedatum: nimmt den Zeitraum zurueck.</summary>
        Private Sub OnDateFilterAllClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.ClearDateFilter()
        End Sub

        ''' <summary>Ein Wert im Filter nach Aufnahmedaten (Kamera, Objektiv, Brennweite, ISO): an-
        ''' oder abwaehlen.</summary>
        Private Sub OnShotFilterItemClick(sender As Object, e As RoutedEventArgs)
            Dim entry = TryCast(TryCast(sender, Button)?.DataContext, ShotFilterOption)
            If entry Is Nothing Then Return
            GetVm()?.ToggleShotFilter(entry.Kind, entry.Key)
        End Sub

        ''' <summary>Dateityp-Zeilen liegen im Flyout außerhalb des normalen Vorfahrenbaums.
        ''' Der direkte Klickweg ist deshalb zuverlässiger als eine Command-Bindung zum ViewModel.</summary>
        Private Sub OnFileTypeFilterItemClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim extension = TryCast(button?.Tag, String)
            If String.IsNullOrWhiteSpace(extension) Then
                extension = TryCast(button?.DataContext, FileTypeFilterOption)?.Extension
            End If
            If String.IsNullOrWhiteSpace(extension) Then Return
            GetVm()?.SetFileTypeExtensionFilter(extension)
            ScrollFilterListToTop(sender)
        End Sub

        Private Sub OnLocalizedFlyoutOpened(sender As Object, e As EventArgs)
            Dim flyout = TryCast(sender, Flyout)
            Dim content = TryCast(flyout?.Content, ILogical)
            If content IsNot Nothing Then LocalizationService.ApplyTo(content)
        End Sub

        ''' <summary>Das Filtermenue liest beim Oeffnen, welcher Import der letzte war. Hier und nicht
        ''' am Druck der Maus: der Knopf laesst sich auch mit der Tastatur oeffnen.</summary>
        Private Sub OnFilterFlyoutOpened(sender As Object, e As EventArgs)
            GetVm()?.RefreshLastImportState()
            OnLocalizedFlyoutOpened(sender, e)
        End Sub

        ''' <summary>Ein Kontextmenue entsteht erst aus dem Template, wenn es geoeffnet wird - beim
        ''' einmaligen Durchlauf ueber das Fenster gibt es es noch nicht. Ohne diesen Einstieg bleiben
        ''' seine Eintraege in der Ausgangssprache stehen, obwohl die uebrige Oberflaeche umgeschaltet
        ''' hat. Der LOGISCHE Baum genuegt hier: die Menueeintraege sind Kinder des Menues.</summary>
        Private Sub OnLocalizedMenuOpened(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            Dim menu = TryCast(sender, ILogical)
            If menu IsNot Nothing Then LocalizationService.ApplyTo(menu)
        End Sub

        ''' <summary>Die Galerie erzeugt Karten und Listenzeilen erst aus dem DataTemplate, nachdem
        ''' die einmalige Fenster-Lokalisierung bereits gelaufen sein kann. Jedes neu materialisierte
        ''' Element lokalisiert deshalb nur seinen eigenen Unterbaum - auch nach Scrollen oder einem
        ''' Wechsel des DisplayItems-Fensters.</summary>
        Private Sub OnGalleryItemAttachedToVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Visual)
            If itemRoot IsNot Nothing Then LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

        Private Sub OnDescendantGotFocus(sender As Object, e As FocusChangedEventArgs)
            Dim focused = TryCast(e.Source, Control)
            If focused Is Nothing OrElse Object.ReferenceEquals(focused, Me) Then Return
            If PlatformShortcutService.IsInputFieldSource(focused) Then Return
            If IsWithinNamedControl(focused, "FolderTreeView") Then Return
            If MainWindow.IsWithinOverlay(OpenDialogOverlay, focused) Then Return
            If _spaceOverviewActive Then Return
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            If mainVm IsNot Nothing AndAlso mainVm.IsDialogOpen Then Return
            Me.Focus()
        End Sub

        Private Shared Function IsWithinNamedControl(control As Control, name As String) As Boolean
            Dim ctrl = control
            While ctrl IsNot Nothing
                If String.Equals(ctrl.Name, name, StringComparison.Ordinal) Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        ''' <summary>Die Galerie ist wieder der sichtbare Modus. Dieselbe Arbeit wie beim Anhaengen,
        ''' nur ohne das einmalige Anmelden der Ereignisse - seit die Ansichten behalten werden,
        ''' haengt diese hier nur beim ersten Mal an den Baum (siehe IModeView).</summary>
        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            _folderTreeTarget = Nothing
            Dispatcher.UIThread.Post(Sub() Me.Focus(), DispatcherPriority.Background)
            UpdateLockAppButton()
            ' Den Stand der Info-Leiste aus den Einstellungen holen: er kann in den Einstellungen
            ' umgestellt worden sein, waehrend die Galerie unsichtbar war.
            GetVm()?.RefreshInfoSidebarState()
            ' BackToGallery setzt die Auswahl noch im Betrachter und loest dort auch den ersten
            ' Scroll-Wunsch aus. Solange die Galerie verborgen ist, hat ihr ScrollViewer aber oft
            ' noch Höhe 0 und verwirft ihn. Erst nach dem Einblenden zum ausgewaehlten Bild rollen;
            ' danach gehoert genau dessen Sichtfenster in die Thumbnail-Warteschlange.
            Dim restoreSelection = Sub()
                                       If Not IsVisible Then Return
                                       ScrollToSelectedItem()
                                       QueueViewportThumbnailRefresh()
                                   End Sub
            ' Loaded reicht normalerweise. Der zweite Durchgang faengt die Faelle auf, in denen
            ' virtuelle Kacheln oder eine noch laufende Thumbnail-Meldung erst denselben Layoutzug
            ' vergroessern.
            Dispatcher.UIThread.Post(restoreSelection, DispatcherPriority.Loaded)
            Dispatcher.UIThread.Post(restoreSelection, DispatcherPriority.Background)
        End Sub

        ''' <summary>"Sperren" in der Seitenleiste gibt es nur mit Kennwort. Nachgesehen wird beim
        ''' Anhaengen, beim Betreten der Galerie und bei jeder Aenderung des Schutzes
        ''' (AppLockService.ProtectionChanged, aus den Einstellungen wie aus der Einrichtung im
        ''' Browser). "Hochladen" gibt es nur im Browser; das steht beim Start fest.</summary>
        Private Sub UpdateLockAppButton()
            Dim button = Me.FindControl(Of Button)("LockAppButton")
            If button IsNot Nothing Then button.IsVisible = AppLockService.IsProtected
            Dim upload = Me.FindControl(Of Button)("BrowserUploadButton")
            If upload IsNot Nothing Then upload.IsVisible = BrowserBridge.IsActive
            Dim mobile = Me.FindControl(Of Button)("BrowserMobileButton")
            If mobile IsNot Nothing Then mobile.IsVisible = BrowserBridge.IsActive
        End Sub

        Private Sub OnAppLockProtectionChanged(sender As Object, e As EventArgs)
            Dispatcher.UIThread.Post(AddressOf UpdateLockAppButton)
        End Sub

        ''' <summary>"Mobile Ansicht": der Browser wechselt auf die vereinfachte Seite.</summary>
        Private Sub OnBrowserMobileClick(sender As Object, e As RoutedEventArgs)
            BrowserBridge.SwitchPageVariant(mobile:=True)
        End Sub

        Private Sub OnGalleryAttachedToVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            _isAttached = True
            UpdateLockAppButton()
            ' Die Ersteinrichtung im Browser setzt das Kennwort, waehrend die Galerie zu sehen ist.
            RemoveHandler AppLockService.ProtectionChanged, AddressOf OnAppLockProtectionChanged
            AddHandler AppLockService.ProtectionChanged, AddressOf OnAppLockProtectionChanged
            RebindViewModel()
            Dispatcher.UIThread.Post(Sub() Me.Focus(), DispatcherPriority.Background)
            RestoreFolderTreeSelectionAfterRecreation()
            ' Den Stand der Info-Leiste aus den Einstellungen holen. Erst hier steht alles bereit:
            ' im Konstruktor des ViewModels gibt es die Einstellungen unter Umstaenden noch nicht.
            GetVm()?.RefreshInfoSidebarState()

            If _scrollHandlersAttached Then
                QueueViewportThumbnailRefresh()
                Return
            End If

            AddHandler Me.PropertyChanged, AddressOf OnGalleryScrollPropertyChanged

            For Each scrollViewer In AllGalleryScrollViewers()
                AddHandler scrollViewer.PropertyChanged, AddressOf OnGalleryScrollPropertyChanged
                AddHandler scrollViewer.ScrollChanged, AddressOf OnGalleryScrollChanged
                scrollViewer.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf OnGalleryScrollWheelChanged, RoutingStrategies.Tunnel)
            Next

            AddHandler FontScaleService.Applied, AddressOf OnFontScaleApplied

            _scrollHandlersAttached = True
            QueueViewportThumbnailRefresh()
        End Sub

        ' Avalonias Standard-ScrollViewer bietet keine Geschwindigkeits-Einstellung - hier wird das
        ' Wheel-Event abgefangen und der Offset direkt mit einem festen, höheren Pixelbetrag pro
        ' Notch gesetzt (statt das eingebaute Scrollen zusätzlich laufen zu lassen, was zu doppelter
        ' Geschwindigkeit führen würde). ~90px/Notch liegt spürbar über dem Avalonia-Standardgefühl.
        Private Const GalleryWheelScrollStepPx As Double = 90

        Private Sub OnGalleryScrollWheelChanged(sender As Object, e As PointerWheelEventArgs)
            Dim scrollViewer = TryCast(sender, ScrollViewer)
            If scrollViewer Is Nothing Then Return
            Dim rightButtonZoom = e.GetCurrentPoint(scrollViewer).Properties.IsRightButtonPressed
            If rightButtonZoom OrElse e.KeyModifiers.HasFlag(KeyModifiers.Control) Then
                If rightButtonZoom Then _suppressNextGalleryContextMenu = True
                ZoomGalleryAtViewportPoint(scrollViewer, e.GetPosition(scrollViewer), If(e.Delta.Y > 0, 24.0, -24.0))
                e.Handled = True
                Return
            End If

            Dim maxOffsetY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height)
            Dim newOffsetY = Math.Max(0, Math.Min(scrollViewer.Offset.Y - e.Delta.Y * GalleryWheelScrollStepPx, maxOffsetY))
            scrollViewer.Offset = New Vector(scrollViewer.Offset.X, newOffsetY)
            e.Handled = True
        End Sub

        Private Sub ZoomGalleryAtViewportPoint(scrollViewer As ScrollViewer, viewportPoint As Avalonia.Point, deltaSize As Double)
            Dim vm = TryCast(DataContext, GalleryViewModel)
            If vm Is Nothing OrElse Math.Abs(deltaSize) < 0.01 Then Return

            Dim oldSize = Math.Max(1.0, vm.ThumbnailSize)
            Dim contentY = scrollViewer.Offset.Y + viewportPoint.Y
            vm.ThumbnailSize = oldSize + deltaSize
            Dim scale = vm.ThumbnailSize / oldSize

            Dim applyOffset =
                Sub()
                    Dim maxOffsetY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height)
                    Dim targetY = contentY * scale - viewportPoint.Y
                    Dim newOffsetY = Math.Max(0, Math.Min(targetY, maxOffsetY))
                    scrollViewer.Offset = New Vector(scrollViewer.Offset.X, newOffsetY)
                End Sub
            applyOffset()
            Dispatcher.UIThread.Post(applyOffset, DispatcherPriority.Background)
        End Sub

        Private Sub OnGalleryDetachedFromVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            ' Das GalleryViewModel lebt über die ganze Sitzung, diese View wird bei jedem Moduswechsel
            ' neu gebaut. Ohne Abmelden bliebe sie samt Item-Baum an den drei Abos hängen - DataContextChanged,
            ' wo sie sonst gelöst werden, feuert beim Verwerfen der View nicht.
            _isAttached = False
            If _customInternalDragActive Then
                CancelCustomInternalDrag(Nothing)
            End If
            UnsubscribeViewModel()

            If Not _scrollHandlersAttached Then Return

            RemoveHandler Me.PropertyChanged, AddressOf OnGalleryScrollPropertyChanged

            For Each scrollViewer In AllGalleryScrollViewers()
                RemoveHandler scrollViewer.PropertyChanged, AddressOf OnGalleryScrollPropertyChanged
                RemoveHandler scrollViewer.ScrollChanged, AddressOf OnGalleryScrollChanged
                scrollViewer.RemoveHandler(InputElement.PointerWheelChangedEvent, AddressOf OnGalleryScrollWheelChanged)
            Next

            ' Abmelden ist hier Pflicht und nicht Kosmetik: das Ereignis liegt an einer GETEILTEN
            ' Klasse, und diese Ansicht wird bei jedem Moduswechsel neu gebaut. Ohne Abmelden haengt
            ' jede alte Ansicht samt Kachelbaum am Dienst.
            RemoveHandler FontScaleService.Applied, AddressOf OnFontScaleApplied

            _scrollHandlersAttached = False
        End Sub

        ''' <summary>Eine groessere Schrift macht die Kachel hoeher, ohne dass sich sonst etwas
        ''' aendert - und das gemerkte Kachelmass des UniformGridLayout bliebe stehen. Siehe den
        ''' gleichen Fall beim Zoomen in OnViewModelPropertyChanged.</summary>
        Private Sub OnFontScaleApplied(sender As Object, e As EventArgs)
            Dispatcher.UIThread.Post(
                Sub()
                    InvalidateGalleryItemsLayout()
                    QueueViewportThumbnailRefresh()
                End Sub, DispatcherPriority.Background)
        End Sub

        ''' <summary>Die drei Flaechen der Galerie. Raster und Gruppenansicht liefen frueher ueber
        ''' dieselbe: seit das Raster ueber einen ItemsRepeater mit UniformGridLayout laeuft und die
        ''' Gruppenansicht bei ihrem WrapPanel bleibt (siehe GalleryView.axaml), sind es drei.</summary>
        Private Iterator Function AllGalleryScrollViewers() As IEnumerable(Of ScrollViewer)
            ' NICHT "name" als Laufvariable: das verdeckt Control.Name, und VB lehnt eine
            ' Eigenschaft als Schleifensteuervariable ab (BC30039).
            For Each scrollViewerName In {"GalleryGridScrollViewer", "GalleryGroupScrollViewer",
                                          "GalleryWallScrollViewer", "GalleryListScrollViewer"}
                Dim scrollViewer = Me.FindControl(Of ScrollViewer)(scrollViewerName)
                If scrollViewer IsNot Nothing Then Yield scrollViewer
            Next
        End Function

        ''' <summary>Die Flaeche der gerade sichtbaren KACHEL-Ansicht - Raster oder Gruppenansicht.
        ''' Wer die Scrollrechnung einer Kachelansicht anfasst, will immer diese.</summary>
        Private Function TileScrollViewer() As ScrollViewer
            Dim vm = GetVm()
            Dim name = "GalleryGridScrollViewer"
            If vm IsNot Nothing AndAlso vm.IsGroupView Then name = "GalleryGroupScrollViewer"
            If vm IsNot Nothing AndAlso vm.IsWallView Then name = "GalleryWallScrollViewer"
            Return Me.FindControl(Of ScrollViewer)(name)
        End Function

        ''' <summary>Die Flaeche der gerade sichtbaren Ansicht, Liste eingeschlossen.</summary>
        Private Function ActiveGalleryScrollViewer() As ScrollViewer
            Dim vm = GetVm()
            If vm IsNot Nothing AndAlso vm.IsListView Then Return Me.FindControl(Of ScrollViewer)("GalleryListScrollViewer")
            Return TileScrollViewer()
        End Function

        Private Sub RebindViewModel()
            UnsubscribeViewModel()
            If Not _isAttached Then Return
            _observedVm = GetVm()
            If _observedVm Is Nothing Then Return
            AddHandler _observedVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
            ApplySidebarColumns()
            AddHandler _observedVm.RequestScrollToItem, AddressOf OnRequestScrollToItem
            If _observedVm.Items IsNot Nothing Then AddHandler _observedVm.Items.CollectionChanged, AddressOf OnGalleryItemsCollectionChanged
            If _observedVm.DisplayItems IsNot Nothing Then AddHandler _observedVm.DisplayItems.CollectionChanged, AddressOf OnDisplayItemsCollectionChanged
            If _observedVm.GroupEntries IsNot Nothing Then AddHandler _observedVm.GroupEntries.CollectionChanged, AddressOf OnDisplayItemsCollectionChanged
            ' Die Anordnung der Gruppenansicht holt sich ihre Zeilentabelle beim ViewModel. Sie kann sie
            ' nicht selbst binden - eine Layout-Instanz haengt an keinem Datenkontext.
            Dim groupRepeater = Me.FindControl(Of ItemsRepeater)("GalleryGroupRepeater")
            Dim groupLayout = TryCast(groupRepeater?.Layout, GalleryGroupLayout)
            If groupLayout IsNot Nothing Then groupLayout.RowSource = _observedVm
            ' Dasselbe fuer die Fotowand, aus demselben Grund.
            Dim wallRepeater = Me.FindControl(Of ItemsRepeater)("GalleryWallRepeater")
            Dim wallLayout = TryCast(wallRepeater?.Layout, GalleryWallLayout)
            If wallLayout IsNot Nothing Then wallLayout.TileSource = _observedVm
            ' Die neue View-Instanz startet ohne Zeitleisten-Daten - vom (langlebigen) VM-Stand aufbauen.
            RebuildTimelineSegments()
        End Sub

        Private Sub UnsubscribeViewModel()
            If _observedVm Is Nothing Then Return
            RemoveHandler _observedVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
            RemoveHandler _observedVm.RequestScrollToItem, AddressOf OnRequestScrollToItem
            If _observedVm.Items IsNot Nothing Then RemoveHandler _observedVm.Items.CollectionChanged, AddressOf OnGalleryItemsCollectionChanged
            If _observedVm.DisplayItems IsNot Nothing Then RemoveHandler _observedVm.DisplayItems.CollectionChanged, AddressOf OnDisplayItemsCollectionChanged
            If _observedVm.GroupEntries IsNot Nothing Then RemoveHandler _observedVm.GroupEntries.CollectionChanged, AddressOf OnDisplayItemsCollectionChanged
            _observedVm = Nothing
        End Sub

        Private _tracedLayoutQueued As Boolean

        ''' <summary>NUR BEI EINGESCHALTETEM PROTOKOLL: nach geaenderten Kacheln das Anordnen der
        ''' Ansicht sofort und unter einem Messpunkt ausfuehren. Avalonia ordnet sonst kurz darauf von
        ''' selbst an, ausserhalb jedes Messpunkts, und eine Stockung dort hiess im Protokoll nur
        ''' "kein Messpunkt offen". Es ist dieselbe Arbeit, nur frueher und mit Namen; mehrere
        ''' Aenderungen kurz nacheinander ergeben einen Durchgang.</summary>
        Private Sub QueueTracedLayout()
            If Not PerformanceTraceService.IsActive OrElse _tracedLayoutQueued Then Return
            _tracedLayoutQueued = True
            Dispatcher.UIThread.Post(
                Sub()
                    _tracedLayoutQueued = False
                    PerformanceTraceService.Measure("Galerie: Anordnen nach geaenderten Kacheln", Sub() UpdateLayout())
                End Sub, DispatcherPriority.Normal)
        End Sub

        ''' Der Ordner wird asynchron geladen: DisplayItems füllt sich, nachdem das Anzeigesteuerelement bereits
        ''' (leer) vermessen und angeordnet wurde. Sein Reset-Ereignis erneuert zwar seine eigene
        ''' Wunschgröße, der umgebende StackPanel wird davon aber nicht neu vermessen - das Steuerelement
        ''' bleibt mit Höhe 0 angeordnet, die Galerie sieht leer aus, bis ein Ordnerwechsel sie neu baut.
        ''' Bei vielen Bildern fiel das nie auf, weil dort die Platzhalter-Höhen des Sichtfensters von 0
        ''' abweichen und damit ohnehin eine neue Messung auslösen.
        Private Sub OnDisplayItemsCollectionChanged(sender As Object, e As NotifyCollectionChangedEventArgs)
            QueueTracedLayout()
            If e.Action <> NotifyCollectionChangedAction.Reset Then Return
            Dim vm = GetVm()
            ' Die Liste meldet ueber DisplayItems, die Gruppenansicht ueber GroupEntries - massgeblich
            ' ist die Sammlung, die gerade gemeldet hat.
            Dim reported = TryCast(sender, ICollection)
            Dim resetAfterItemsArrive = vm IsNot Nothing AndAlso
                                         reported IsNot Nothing AndAlso
                                         reported.Count > 0 AndAlso
                                         Not String.IsNullOrEmpty(_pendingFolderScrollReset) AndAlso
                                         String.Equals(_pendingFolderScrollReset, vm.CurrentFolder, PathIdentity.Comparison)
            Dispatcher.UIThread.Post(
                Sub()
                    ' Beim Umschalten von einem weit unten stehenden Ordner ist der erste Reset
                    ' gegen die noch leere Liste moeglicherweise wirkungslos. Jetzt hat der
                    ' ScrollViewer einen echten Inhalt und kann den Versatz verlaesslich auf null
                    ' setzen, bevor das virtuelle Sichtfenster berechnet wird.
                    If resetAfterItemsArrive Then
                        ResetGalleryScroll()
                        _pendingFolderScrollReset = Nothing
                    End If
                    InvalidateGalleryItemsLayout()
                    QueueTracedLayout()
                    ' Erst nach dem Layout steht die tatsächliche Zahl sichtbarer Kacheln fest.
                    ' Das ist der erste Bild-Ladeimpuls beim Ordnerwechsel und richtet sich damit
                    ' nach Fenstergröße und Zoom statt nach einer starren Anzahl.
                    '
                    ' AUF Background, NICHT AUF Render. Render ist die HOEHERE Prioritaet (in
                    ' Avalonia ist der groessere Wert der Vorrang: Render > Loaded > Default >
                    ' Input > Background), und der Layoutlauf, den die Zeile darueber anstoesst,
                    ' haengt selbst an Render. Gleiche Prioritaet heisst Warteschlange, und diese
                    ' Aufgabe stand darin vorn - sie fragte das Sichtfenster also womoeglich ab,
                    ' bevor es eine Hoehe hatte, und forderte dann kein einziges Vorschaubild an.
                    ' Beim Ordnerwechsel blieben die Kacheln dadurch leer, bis der Dateisystemlauf
                    ' mit seinem eigenen Reset einen zweiten Versuch ausloeste (Nutzerbefund).
                    ' Background liegt unter beidem und kommt sicher danach.
                    Dispatcher.UIThread.Post(AddressOf RequestViewportThumbnails, DispatcherPriority.Background)
                End Sub, DispatcherPriority.Loaded)
        End Sub

        Private Sub InvalidateGalleryItemsLayout()
            For Each scrollViewer In AllGalleryScrollViewers()
                Dim itemsHost = scrollViewer?.GetVisualDescendants().
                    OfType(Of Control)().
                    FirstOrDefault(Function(c) TypeOf c Is ItemsControl OrElse TypeOf c Is ItemsRepeater)
                If itemsHost Is Nothing Then Continue For
                itemsHost.InvalidateMeasure()
                TryCast(itemsHost.GetVisualParent(), Control)?.InvalidateMeasure()
            Next
        End Sub

        Private Sub OnViewDataContextChanged(sender As Object, e As EventArgs)
            Dim vm = GetVm()
            RebindViewModel()
            EnsureCollageDialogOverlay()
            QueueViewportThumbnailRefresh()
            ' Mit einer Ansicht am Baum hielte ein langsamer Ordner die Anzeige auf: ab jetzt liest er
            ' im Hintergrund.
            vm?.UseBackgroundTreeLoading()

            If _initialSelectionDone Then Return
            If vm Is Nothing Then Return

            ' Kommen wir aus Viewer/Editor in eine aktive Suchliste zurück, hat der ContentControl die
            ' GalleryView neu instanziiert (_initialSelectionDone ist am neuen Objekt wieder False). Dann
            ' darf NICHT der letzte Ordner im Baum selektiert werden - das würde OnFolderTreeSelectionChanged
            ' auslösen und aus der Suchliste heraus in den Ordner navigieren. Stattdessen die Suchlisten-
            ' Auswahl im Suchbaum wiederherstellen (mit _clearingNavigationSelection, damit die Suche nicht
            ' neu gestartet wird).
            ' Gilt für JEDEN virtuellen Ordner (Suchliste ODER Immich): nach Neuinstanziierung nicht in
            ' den Startordner navigieren, sondern die Auswahl im passenden Baum wiederherstellen.
            ' Nicht an IsVirtualFolder haengen: ein ORDNER-Favorit oeffnet einen echten Ordner,
            ' waere damit durchgefallen und der Favoriten-Eintrag verlor beim Zurueckkommen seinen
            ' Rahmen. Massgeblich ist allein, ob das ViewModel ein
            ' wiederherzustellendes Navigationsziel kennt.
            If vm.NavigationRestoreNode IsNot Nothing Then
                _initialSelectionDone = True
                ' Baum UND Tab kommen aus dem ViewModel (das den Moduswechsel ueberlebt) - seit dem
                ' Tab-Umbau gibt es je Tab eine eigene Suchliste, "SearchTreeView" waere zu wenig.
                Dim treeName = vm.NavigationRestoreTreeName
                Dim targetNode = vm.NavigationRestoreNode
                Dispatcher.UIThread.Post(Sub()
                    Dim tree = If(String.IsNullOrEmpty(treeName), Nothing, Me.FindControl(Of TreeView)(treeName))
                    If tree IsNot Nothing AndAlso targetNode IsNot Nothing Then
                        _clearingNavigationSelection = True
                        Try
                            tree.SelectedItem = targetNode
                            BringTreeItemIntoView(tree, targetNode)
                        Finally
                            _clearingNavigationSelection = False
                        End Try
                    End If
                    If vm.SelectedItem IsNot Nothing Then ScrollToSelectedItem()
                End Sub, DispatcherPriority.Loaded)
                Return
            End If

            Dim folderNode = If(vm.SelectedFolderNode, vm.InitialFolderNode)
            If folderNode Is Nothing Then Return
            _initialSelectionDone = True
            Dispatcher.UIThread.Post(Sub()
                Dim tree = Me.FindControl(Of TreeView)("FolderTreeView")
                If tree IsNot Nothing Then
                    RestoreFolderTreeSelection(tree, folderNode)
                    BringTreeItemIntoView(tree, folderNode)
                End If
                If vm.SelectedItem IsNot Nothing Then ScrollToSelectedItem()
            End Sub, DispatcherPriority.Loaded)
        End Sub

        ' Spalten des Wurzelrasters: 0 linke Leiste, 1 ihr Griff, 2 Kacheln, 3 Griff der
        ' Info-Leiste, 4 Info-Leiste.
        Private Const FolderSidebarColumn As Integer = 0
        Private Const FolderSplitterColumn As Integer = 1
        Private Const InfoSplitterColumn As Integer = 3
        Private Const InfoSidebarColumn As Integer = 4
        Private Const SplitterWidth As Double = 6

        ' ── Fusszeile: die Zoom-Gruppe weicht, wenn der Platz nicht reicht ──────────
        '
        ' Die drei Gruppen der Fusszeile liegen in EINER Zelle: links Knoepfe und Status, mittig
        ' die Groesse der Kacheln (oder die Zoomstufe der Karte), rechts Status und Sterne. Wird
        ' es eng, laege die mittlere auf ihren Nachbarn. Dann wird sie ausgeblendet.

        ''' <summary>So viel Luft bleibt zwischen der Zoom-Gruppe und ihren Nachbarn mindestens.</summary>
        Public Const FooterZoomGap As Double = 16

        ''' <summary>Die Breite der Zoom-Gruppe, wie sie zuletzt gezeigt wurde. Ausgeblendet misst
        ''' sie null; ohne den gemerkten Wert kaeme sie beim naechsten Durchgang sofort zurueck und
        ''' schaltete hin und her.</summary>
        Private _footerZoomWidth As Double

        Private _footerZoomFitQueued As Boolean

        ''' <summary>Hat die mittig stehende Zoom-Gruppe neben der linken und der rechten Gruppe
        ''' Platz? Sie steht in der Mitte der Leiste; auf jeder Seite muss deshalb die Haelfte des
        ''' Rests fuer die Gruppe dort und den Abstand reichen. Die breitere Seite entscheidet.</summary>
        Public Shared Function FooterZoomFits(footerWidth As Double, leftWidth As Double,
                                              rightWidth As Double, zoomWidth As Double) As Boolean
            If footerWidth <= 0 OrElse zoomWidth <= 0 Then Return True
            Dim sideSpace = (footerWidth - zoomWidth) / 2.0
            Return Math.Max(leftWidth, rightWidth) + FooterZoomGap <= sideSpace
        End Function

        ''' <summary>Sammelt die Anstoesse eines Durchgangs: Breite der Leiste und der beiden
        ''' Gruppen aendern sich oft gemeinsam.</summary>
        Private Sub QueueFooterZoomFit()
            If _footerZoomFitQueued Then Return
            _footerZoomFitQueued = True
            Dispatcher.UIThread.Post(Sub()
                                         _footerZoomFitQueued = False
                                         UpdateFooterZoomFit()
                                     End Sub, DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Blendet die Zoom-Gruppe aus oder ein. Das Ausblenden aendert die Breite der
        ''' beiden anderen Gruppen nicht (sie liegen in derselben Zelle, nicht nebeneinander), die
        ''' Entscheidung kann sich also nicht selbst umstossen.</summary>
        Private Sub UpdateFooterZoomFit()
            Dim footer = Me.FindControl(Of Grid)("GalleryFooterGrid")
            Dim left = Me.FindControl(Of Control)("GalleryFooterLeft")
            Dim right = Me.FindControl(Of Control)("GalleryFooterRight")
            Dim zoom = Me.FindControl(Of Control)("GalleryFooterZoom")
            If footer Is Nothing OrElse left Is Nothing OrElse right Is Nothing OrElse zoom Is Nothing Then Return
            If zoom.IsVisible AndAlso zoom.Bounds.Width > 0 Then _footerZoomWidth = zoom.Bounds.Width
            Dim fits = FooterZoomFits(footer.Bounds.Width, left.Bounds.Width, right.Bounds.Width, _footerZoomWidth)
            If zoom.IsVisible <> fits Then zoom.IsVisible = fits
        End Sub

        Private Sub HookFooterZoomFit()
            For Each controlName In {"GalleryFooterGrid", "GalleryFooterLeft", "GalleryFooterRight", "GalleryFooterZoom"}
                Dim control = Me.FindControl(Of Control)(controlName)
                If control IsNot Nothing Then AddHandler control.SizeChanged, Sub(sender, e) QueueFooterZoomFit()
            Next
        End Sub

        ' Die Reiter der Seitenleiste teilen sich die Breite zu gleichen Teilen. Passt ein Name
        ' nicht in seine Zelle, verlieren ALLE Reiter ihre Namen und zeigen nur Symbol und Tooltip:
        ' ein Name allein ohne die anderen saehe nach einem Fehler aus, und abgeschnitten wird nie.

        Private _sidebarTabLabelsFitQueued As Boolean

        ''' <summary>Passen die Reiter mit Namen in die Zeile? Jeder Reiter bekommt dieselbe Zelle,
        ''' die Breite der Zeile abzueglich der Abstaende geteilt durch die Zahl der sichtbaren
        ''' Reiter; der breiteste entscheidet. <paramref name="requiredWidths"/> sind die Breiten
        ''' der sichtbaren Reiter MIT Namen.</summary>
        Public Shared Function SidebarTabLabelsFit(rowWidth As Double, columnSpacing As Double,
                                                   requiredWidths As IList(Of Double)) As Boolean
            If rowWidth <= 0 OrElse requiredWidths Is Nothing OrElse requiredWidths.Count = 0 Then Return True
            Dim cell = (rowWidth - columnSpacing * (requiredWidths.Count - 1)) / requiredWidths.Count
            Return requiredWidths.All(Function(required) required <= cell)
        End Function

        ''' <summary>Breite eines Reiters mit Namen: Rahmen, Polsterung, Symbol, Abstand und der Name.
        ''' Der Name wird an seinem Text gemessen, nicht an seinem Platz: ausgeblendet misst er null,
        ''' und daraus allein schaltete es hin und her. Gemessen wird halbfett, wie der aktive Reiter
        ''' ihn zeigt, damit das Umschalten des Reiters die Entscheidung nicht kippt.</summary>
        Public Shared Function SidebarTabRequiredWidth(tabButton As Button) As Double
            Dim content = TryCast(tabButton?.Content, StackPanel)
            If content Is Nothing Then Return 0
            Dim width = tabButton.Padding.Left + tabButton.Padding.Right +
                        tabButton.BorderThickness.Left + tabButton.BorderThickness.Right
            Dim parts = 0
            For Each child In content.Children
                Dim label = TryCast(child, TextBlock)
                Dim childWidth As Double
                If label IsNot Nothing Then
                    Dim typeface As New Avalonia.Media.Typeface(label.FontFamily, label.FontStyle, Avalonia.Media.FontWeight.SemiBold)
                    Dim layout As New Avalonia.Media.FormattedText(If(label.Text, ""), System.Globalization.CultureInfo.CurrentUICulture,
                                                                   Avalonia.Media.FlowDirection.LeftToRight, typeface, label.FontSize, Nothing)
                    childWidth = Math.Ceiling(layout.WidthIncludingTrailingWhitespace)
                ElseIf Not Double.IsNaN(child.Width) Then
                    childWidth = child.Width
                Else
                    childWidth = child.DesiredSize.Width
                End If
                width += childWidth + child.Margin.Left + child.Margin.Right
                parts += 1
            Next
            Return width + content.Spacing * Math.Max(0, parts - 1)
        End Function

        ''' <summary>Anstoesse: Breite der Zeile (Leiste gezogen), ein Reiter kommt oder geht (Immich
        ''' oder Nextcloud eingerichtet oder entfernt) und ein neuer Name (Sprachwechsel).</summary>
        Private Sub HookSidebarTabLabelsFit()
            Dim tabs = Me.FindControl(Of FerrumPix.Controls.EqualColumnsPanel)("GallerySidebarTabs")
            If tabs Is Nothing Then Return
            AddHandler tabs.SizeChanged, Sub(sender, e) QueueSidebarTabLabelsFit()
            For Each tabButton In tabs.Children.OfType(Of Button)()
                AddHandler tabButton.PropertyChanged,
                    Sub(sender, e)
                        If e.Property Is Visual.IsVisibleProperty Then QueueSidebarTabLabelsFit()
                    End Sub
                Dim label = SidebarTabLabel(tabButton)
                If label IsNot Nothing Then
                    AddHandler label.PropertyChanged,
                        Sub(sender, e)
                            If e.Property Is TextBlock.TextProperty Then QueueSidebarTabLabelsFit()
                        End Sub
                End If
            Next
        End Sub

        Private Shared Function SidebarTabLabel(tabButton As Button) As TextBlock
            Return TryCast(tabButton?.Content, StackPanel)?.Children.OfType(Of TextBlock)().
                FirstOrDefault(Function(t) t.Classes.Contains("sidebar-tab-label"))
        End Function

        ''' <summary>Gesammelt nach dem Layoutdurchgang: die Groessenmeldung kommt mitten aus ihm.</summary>
        Private Sub QueueSidebarTabLabelsFit()
            If _sidebarTabLabelsFitQueued Then Return
            _sidebarTabLabelsFitQueued = True
            Dispatcher.UIThread.Post(Sub()
                                         _sidebarTabLabelsFitQueued = False
                                         UpdateSidebarTabLabelsFit()
                                     End Sub, DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Blendet die Namen aller Reiter ein oder aus. Die Entscheidung haengt nur an der
        ''' Breite der Zeile und an den gemessenen Namen, nicht an dem, was gerade gezeigt wird; das
        ''' Ausblenden aendert die Breite der Zeile nicht und kann sich deshalb nicht umstossen.</summary>
        Private Sub UpdateSidebarTabLabelsFit()
            Dim tabs = Me.FindControl(Of FerrumPix.Controls.EqualColumnsPanel)("GallerySidebarTabs")
            If tabs Is Nothing OrElse tabs.Bounds.Width <= 0 Then Return
            Dim buttons = tabs.Children.OfType(Of Button)().ToList()
            Dim required = buttons.Where(Function(b) b.IsVisible).Select(Function(b) SidebarTabRequiredWidth(b)).ToList()
            Dim fits = SidebarTabLabelsFit(tabs.Bounds.Width, tabs.Spacing, required)
            For Each tabButton In buttons
                Dim label = SidebarTabLabel(tabButton)
                If label IsNot Nothing AndAlso label.IsVisible <> fits Then label.IsVisible = fits
            Next
        End Sub

        ''' <summary>Die beiden Leisten auf ihre gemerkten Breiten setzen, eingeklappt samt Griff auf
        ''' null. Laeuft beim Aufbau und bei jedem Umschalten; das Ziehen am Griff aendert die
        ''' Spalte selbst und wird erst an seinem Ende gemerkt.</summary>
        Private Sub ApplySidebarColumns()
            Dim root = Me.FindControl(Of Grid)("GalleryRootGrid")
            If root Is Nothing OrElse root.ColumnDefinitions.Count < 5 Then Return
            Dim vm = GetVm()
            Dim folderVisible = vm Is Nothing OrElse vm.IsFolderSidebarVisible
            Dim infoVisible = vm IsNot Nothing AndAlso vm.IsInfoSidebarVisible
            Dim folderPanel = Me.FindControl(Of Border)("FolderSidebarBorder")
            If folderPanel IsNot Nothing Then folderPanel.IsVisible = folderVisible
            Dim infoPanel = Me.FindControl(Of Control)("GalleryInfoSidebar")
            If infoPanel IsNot Nothing Then infoPanel.IsVisible = infoVisible
            Dim folder = root.ColumnDefinitions(FolderSidebarColumn)
            If folderVisible Then
                folder.MinWidth = GalleryViewModel.FolderSidebarMinWidth
                folder.MaxWidth = GalleryViewModel.FolderSidebarMaxWidth
                folder.Width = New GridLength(GalleryViewModel.StoredFolderSidebarWidth())
            Else
                folder.MinWidth = 0
                folder.Width = New GridLength(0)
            End If
            root.ColumnDefinitions(FolderSplitterColumn).Width = New GridLength(If(folderVisible, SplitterWidth, 0))
            Dim info = root.ColumnDefinitions(InfoSidebarColumn)
            If infoVisible Then
                info.MinWidth = GalleryViewModel.InfoSidebarMinWidth
                info.MaxWidth = GalleryViewModel.InfoSidebarMaxWidth
                info.Width = New GridLength(GalleryViewModel.StoredInfoSidebarWidth())
            Else
                info.MinWidth = 0
                info.Width = New GridLength(0)
            End If
            root.ColumnDefinitions(InfoSplitterColumn).Width = New GridLength(If(infoVisible, SplitterWidth, 0))
            Dim folderSplitter = Me.FindControl(Of GridSplitter)("FolderSidebarSplitter")
            If folderSplitter IsNot Nothing Then folderSplitter.IsVisible = folderVisible
            Dim infoSplitter = Me.FindControl(Of GridSplitter)("InfoSidebarSplitter")
            If infoSplitter IsNot Nothing Then infoSplitter.IsVisible = infoVisible
        End Sub

        Private Sub OnFolderSidebarSplitterDragCompleted(sender As Object, e As Avalonia.Input.VectorEventArgs)
            Dim root = Me.FindControl(Of Grid)("GalleryRootGrid")
            If root Is Nothing OrElse root.ColumnDefinitions.Count < 5 Then Return
            GalleryViewModel.StoreFolderSidebarWidth(root.ColumnDefinitions(FolderSidebarColumn).ActualWidth)
        End Sub

        Private Sub OnInfoSidebarSplitterDragCompleted(sender As Object, e As Avalonia.Input.VectorEventArgs)
            Dim root = Me.FindControl(Of Grid)("GalleryRootGrid")
            If root Is Nothing OrElse root.ColumnDefinitions.Count < 5 Then Return
            GalleryViewModel.StoreInfoSidebarWidth(root.ColumnDefinitions(InfoSidebarColumn).ActualWidth)
        End Sub

        Private Sub OnViewModelPropertyChanged(sender As Object, e As PropertyChangedEventArgs)
            If e.PropertyName = NameOf(GalleryViewModel.IsFolderSidebarVisible) OrElse
               e.PropertyName = NameOf(GalleryViewModel.IsInfoSidebarVisible) Then
                ApplySidebarColumns()
            End If
            If e.PropertyName = NameOf(GalleryViewModel.IsCollageDialogOpen) Then EnsureCollageDialogOverlay()
            If e.PropertyName = NameOf(GalleryViewModel.IsKeywordManagerOpen) Then EnsureKeywordManagerOverlay()
            ' Der Streifen unter der Karte folgt der Auswahl wie der Filmstreifen dem aktuellen
            ' Bild. Ein neues Haeufchen beginnt mit neuem Sichtfenster.
            If e.PropertyName = NameOf(GalleryViewModel.HasMapSelection) Then
                _mapStripController.Reset()
                _mapStripController.QueueThumbnailRefresh()
                Dispatcher.UIThread.Post(Sub() _mapStripController.RefreshThumbnails(), DispatcherPriority.Background)
            End If
            If e.PropertyName = NameOf(GalleryViewModel.MapStripIndex) Then
                _mapStripController.ScrollToCurrent()
                _mapStripController.QueueThumbnailRefresh()
                Return
            End If
            If e.PropertyName = NameOf(GalleryViewModel.CurrentFolder) Then
                ' Das Laden ist asynchron. Den Ordner merken, damit OnDisplayItemsCollectionChanged
                ' den Scrollversatz nochmals setzt, sobald die neue virtuelle Liste Inhalt hat.
                _pendingFolderScrollReset = GetVm()?.CurrentFolder
                Dispatcher.UIThread.Post(Sub()
                                             Dim vm = GetVm()
                                             If vm IsNot Nothing AndAlso Not vm.IsVirtualFolder Then SelectFolderInTree(vm.CurrentFolder)
                                             ResetGalleryScroll()
                                             ScrollToSelectedItem()
                                             QueueViewportThumbnailRefresh()
                                         End Sub, DispatcherPriority.Loaded)
                Return
            End If

            ' Die Kacheltabelle der Fotowand ist neu gebaut worden (ein Seitenverhaeltnis war beim
            ' ersten Bau noch nicht bekannt). Die Anordnung merkt davon nichts von selbst - eine
            ' geaenderte Tabelle ist keine geaenderte Sammlung.
            If e.PropertyName = NameOf(GalleryViewModel.WallRevision) Then
                Dim wallRepeater = Me.FindControl(Of ItemsRepeater)("GalleryWallRepeater")
                TryCast(wallRepeater?.Layout, GalleryWallLayout)?.RequestRelayout()
                Return
            End If

            If e.PropertyName = NameOf(GalleryViewModel.ViewMode) Then
                ' Das Raster zeigt Items und meldet sich nicht ueber DisplayItems. Steht der Ordner
                ' schon da, ist sein Zuruecksetzen erledigt; nachgeholt wuerfe es den Bildlauf des
                ' Rasters beim ersten Wechsel auf Karte oder Liste an den Anfang.
                Dim shown = GetVm()
                If shown IsNot Nothing AndAlso Not shown.IsLoading AndAlso shown.Items.Count > 0 Then _pendingFolderScrollReset = Nothing
                ' Raster und Gruppenansicht haben seit ihrer Trennung je einen eigenen
                ' ScrollViewer - der Stand muss jetzt bewusst mitgenommen werden.
                RestoreTileScrollOffset()
                QueueViewportThumbnailRefresh()
                ' Über der Karte hat die Zeitleiste nichts zu suchen, beim Zurückwechseln muss sie
                ' wiederkommen.
                RebuildTimelineSegments()
                Return
            End If

            If e.PropertyName = NameOf(GalleryViewModel.ThumbnailSize) Then
                ' DAS RASTER MUSS BEIM ZOOMEN NEU VERMESSEN WERDEN. UniformGridLayout merkt sich die
                ' Kachelmasse (EffectiveItemWidth/Height im UniformGridLayoutState) und liest sie nur
                ' in seinem MeasureOverride neu. Solange das Raster noch im StackPanel mit
                ' ContentHeight sass, kam dieser Durchlauf von selbst - SetDisplayWindow aenderte
                ' beim Zoomen die Gesamthoehe. Seit der Repeater direkt am ScrollViewer haengt,
                ' aendert sich von aussen nichts mehr, und die Kacheln wurden zwar groesser, standen
                ' aber weiter im alten Raster - sie liefen ineinander (Nutzerbefund).
                InvalidateGalleryItemsLayout()
                QueueViewportThumbnailRefresh()
                Return
            End If

            If e.PropertyName = NameOf(GalleryViewModel.SortMode) OrElse
               e.PropertyName = NameOf(GalleryViewModel.SortAscending) OrElse
               e.PropertyName = NameOf(GalleryViewModel.SectionsRevision) Then
                ' Sortierung bestimmt die Achse der Zeitleiste (Jahre/Buchstaben/keine). Laeuft sie
                ' noch, kommt der Neuaufbau mit SectionsRevision.
                RebuildTimelineSegments()
                Return
            End If

            If e.PropertyName = NameOf(GalleryViewModel.SelectedFolderNode) Then
                Dispatcher.UIThread.Post(Sub()
                                             Dim vm = GetVm()
                                             Dim tree = Me.FindControl(Of TreeView)("FolderTreeView")
                                             If vm IsNot Nothing AndAlso tree IsNot Nothing AndAlso vm.SelectedFolderNode IsNot Nothing Then
                                                 RestoreFolderTreeSelection(tree, vm.SelectedFolderNode)
                                                 BringTreeItemIntoView(tree, vm.SelectedFolderNode)
                                             End If
                                         End Sub, DispatcherPriority.Loaded)
                Return
            End If

            If e.PropertyName = NameOf(GalleryViewModel.SelectedSearchNode) Then
                Dispatcher.UIThread.Post(Sub()
                                             Dim vm = GetVm()
                                             Dim tree = Me.FindControl(Of TreeView)("SearchTreeView")
                                             If vm IsNot Nothing AndAlso tree IsNot Nothing AndAlso vm.SelectedSearchNode IsNot Nothing Then
                                                 _clearingNavigationSelection = True
                                                 Try
                                                     tree.SelectedItem = vm.SelectedSearchNode
                                                     BringTreeItemIntoView(tree, vm.SelectedSearchNode)
                                                 Finally
                                                     _clearingNavigationSelection = False
                                                 End Try
                                             End If
                                         End Sub, DispatcherPriority.Loaded)
                Return
            End If

            If e.PropertyName = NameOf(GalleryViewModel.SelectedImmichNode) Then
                Dispatcher.UIThread.Post(Sub()
                                             Dim vm = GetVm()
                                             Dim tree = Me.FindControl(Of TreeView)("ImmichTreeView")
                                             If vm IsNot Nothing AndAlso tree IsNot Nothing AndAlso vm.SelectedImmichNode IsNot Nothing Then
                                                 _clearingNavigationSelection = True
                                                 Try
                                                     tree.SelectedItem = vm.SelectedImmichNode
                                                     BringTreeItemIntoView(tree, vm.SelectedImmichNode)
                                                 Finally
                                                     _clearingNavigationSelection = False
                                                 End Try
                                             End If
                                         End Sub, DispatcherPriority.Loaded)
                Return
            End If

        End Sub

        Private Sub OnGalleryItemsCollectionChanged(sender As Object, e As NotifyCollectionChangedEventArgs)
            If e.Action = NotifyCollectionChangedAction.Reset Then
                _thumbnailTracker.Reset()
            End If
            RebuildTimelineSegments()
            QueueViewportThumbnailRefresh()
        End Sub

        ''' Zeitleisten-Segmente neu aufbauen: bei Listen-Reset (Ordnerwechsel, Nachladen) und bei
        ''' Sortierwechsel. Ein O(n)-Durchlauf, auch bei 30k Immich-Assets unkritisch - aber nicht
        ''' pro Scroll-Tick, deshalb getrennt vom Viewport-Refresh.
        Private Sub RebuildTimelineSegments()
            If Not PerformanceTraceService.IsActive Then
                RebuildTimelineSegmentsCore()
                Return
            End If
            PerformanceTraceService.Measure("Zeitleiste neu bauen", AddressOf RebuildTimelineSegmentsCore)
        End Sub

        Private Sub RebuildTimelineSegmentsCore()
            Dim scrubber = Me.FindControl(Of GalleryTimelineScrubber)("GalleryTimelineScrubber")
            Dim vm = GetVm()
            If scrubber Is Nothing Then Return
            If vm Is Nothing OrElse vm.Items Is Nothing OrElse Not TimelineAllowedForCurrentView(vm) Then
                scrubber.SetData(Nothing, 0)
                scrubber.IsVisible = False
                Return
            End If
            If vm.SectionsAwaitSort Then Return
            Dim segments = vm.BuildTimelineSegments()
            scrubber.SetData(segments, vm.Items.Count)
            ' Sichtbar, sobald die Sortierung eine Achse hergibt - die fruehere 60-Bilder-Schwelle
            ' ist raus (Nutzer-Feedback: "kann auch immer da sein, stoert nicht").
            scrubber.IsVisible = segments IsNot Nothing
        End Sub

        ''' Einstellung "Zeitleiste am rechten Rand": nur noch an oder aus. Die frueheren Werte nach
        ''' Bildherkunft sind entfallen (siehe AppSettingsService.NormalizeGalleryTimelineMode).
        Private Function TimelineAllowedForCurrentView(vm As GalleryViewModel) As Boolean
            If vm.IsMapView Then Return False
            Return Not String.Equals(
                AppSettingsService.NormalizeGalleryTimelineMode(AppSettingsService.Load().GalleryTimelineMode),
                "Off", StringComparison.Ordinal)
        End Function

        Private Sub OnTimelineScrubRequested(sender As Object, offsetFraction As Double)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim scrollViewer = ActiveGalleryScrollViewer()
            If scrollViewer Is Nothing Then Return
            Dim range = Math.Max(0.0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height)
            scrollViewer.Offset = New Avalonia.Vector(scrollViewer.Offset.X, offsetFraction * range)
        End Sub

        ''' Positions-Band der Zeitleiste nachführen - läuft im (gedrosselten) Viewport-Refresh mit.
        Private Sub UpdateTimelineScrollState(scrollViewer As ScrollViewer)
            Dim scrubber = Me.FindControl(Of GalleryTimelineScrubber)("GalleryTimelineScrubber")
            If scrubber Is Nothing OrElse scrollViewer Is Nothing Then Return
            Dim extent = scrollViewer.Extent.Height
            Dim viewport = scrollViewer.Viewport.Height
            If extent <= 0 OrElse viewport <= 0 Then Return
            Dim range = Math.Max(1.0, extent - viewport)
            scrubber.SetScrollState(scrollViewer.Offset.Y / range, Math.Min(1.0, viewport / extent))
        End Sub

        Private Sub OnGalleryScrollPropertyChanged(sender As Object, e As Avalonia.AvaloniaPropertyChangedEventArgs)
            If e.Property <> ScrollViewer.OffsetProperty AndAlso
               e.Property <> ScrollViewer.ExtentProperty AndAlso
               e.Property <> Visual.BoundsProperty Then Return
            QueueViewportThumbnailRefresh()
        End Sub

        Private Sub OnGalleryScrollChanged(sender As Object, e As ScrollChangedEventArgs)
            RememberTileScrollOffset(TryCast(sender, ScrollViewer))
            QueueViewportThumbnailRefresh()
        End Sub

        ' Der Bildlaufstand der KACHEL-Ansichten, geteilt zwischen Raster und Gruppenansicht.
        ' Solange beide ueber denselben ScrollViewer liefen, behielt ein Wechsel die Position von
        ' selbst. Seit sie getrennt sind, hat jede ihren eigenen Stand - und die Gruppenansicht
        ' sprang beim ersten Wechsel an ihren alten, meist ganz nach oben (Nutzerbefund).
        ' Die Liste bleibt bewusst aussen vor: sie hatte schon immer einen eigenen
        ' ScrollViewer, und ihr Stand soll ein Wechsel ins Raster nicht mitnehmen.
        Private _tileScrollOffsetY As Double = 0

        ''' <summary>Nur die GERADE SICHTBARE Kachelflaeche darf den Stand setzen.
        '''
        ''' <para>Ein Namensvergleich reicht dafuer nicht: auch die unsichtbare Flaeche haengt an
        ''' denselben DisplayItems und meldet ein ScrollChanged, sobald sich ihr Umfang aendert -
        ''' und ihr Versatz ist dann meist 0. Sie haette den gemerkten Stand also genau in dem
        ''' Augenblick auf null gezogen, in dem er gebraucht wird.</para></summary>
        Private Sub RememberTileScrollOffset(scrollViewer As ScrollViewer)
            If scrollViewer Is Nothing Then Return
            ' Ueber Karte und Liste ist keine Kachelflaeche zu sehen, das Raster meldet sich trotzdem.
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsTileView Then Return
            If Not Object.ReferenceEquals(scrollViewer, TileScrollViewer()) Then Return
            _tileScrollOffsetY = scrollViewer.Offset.Y
        End Sub

        ''' <summary>Traegt den gemerkten Stand auf die Flaeche, die nach einem Wechsel zwischen
        ''' Raster und Gruppenansicht sichtbar ist.
        '''
        ''' <para>Auf Background, damit die neue Flaeche vorher vermessen ist: ihre Gesamthoehe
        ''' unterscheidet sich (die Gruppenansicht traegt Kopfzeilen), und ohne fertigen Umfang
        ''' klemmte die Begrenzung unten den Wert auf null.</para></summary>
        Private Sub RestoreTileScrollOffset()
            Dim gemerkt = _tileScrollOffsetY
            If gemerkt <= 0 Then Return
            Dispatcher.UIThread.Post(
                Sub()
                    Dim vm = GetVm()
                    If vm Is Nothing OrElse Not vm.IsTileView Then Return
                    Dim scrollViewer = TileScrollViewer()
                    If scrollViewer Is Nothing Then Return
                    Dim maxOffset = Math.Max(0.0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height)
                    scrollViewer.Offset = New Avalonia.Vector(scrollViewer.Offset.X, Math.Min(gemerkt, maxOffset))
                    QueueViewportThumbnailRefresh()
                End Sub, DispatcherPriority.Background)
        End Sub

        Private _lastViewportRefreshUtc As DateTime = DateTime.MinValue
        Private _viewportRefreshTrailingTimer As DispatcherTimer

        ''' <summary>Drossel (Immich "Alle Fotos" mit 30k Bildern): Scroll-Ereignisse feuern im
        ''' Millisekundentakt, und jedes Fenster-Update ohne Ueberlappung (schnelles Ziehen des
        ''' Balkens) baut dutzende Kacheln inkl. eager erzeugter Kontextmenues neu - ungedrosselt
        ''' wird die UI dabei zaeh. Hoechstens alle ~90 ms aktualisieren; waehrend schnellen
        ''' Scrollens laeuft EIN nachlaufender Aufruf, damit die Endposition immer frisch ist.</summary>
        Private Sub QueueViewportThumbnailRefresh()
            Dim elapsed = (DateTime.UtcNow - _lastViewportRefreshUtc).TotalMilliseconds
            If elapsed >= 90.0 Then
                _viewportRefreshTrailingTimer?.Stop()
                If _viewportThumbnailRefreshQueued Then Return
                _viewportThumbnailRefreshQueued = True
                _lastViewportRefreshUtc = DateTime.UtcNow
                Dispatcher.UIThread.Post(Sub()
                                             _viewportThumbnailRefreshQueued = False
                                             RequestViewportThumbnails()
                                         End Sub, DispatcherPriority.Input)
                Return
            End If

            If _viewportRefreshTrailingTimer Is Nothing Then
                _viewportRefreshTrailingTimer = New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(90)}
                AddHandler _viewportRefreshTrailingTimer.Tick, Sub()
                                                                   _viewportRefreshTrailingTimer.Stop()
                                                                   _lastViewportRefreshUtc = DateTime.UtcNow
                                                                   RequestViewportThumbnails()
                                                               End Sub
            End If
            _viewportRefreshTrailingTimer.Stop()
            _viewportRefreshTrailingTimer.Start()
        End Sub

        ''' <summary>Messpunkt: dieser Weg laeuft bei JEDER Rollbewegung (gedrosselt auf 90 ms) und
        ''' stellt das Anzeigefenster neu. Er ist damit der Kandidat Nummer eins fuer eine hakende
        ''' Bildlaufleiste - gemessen wird deshalb der GANZE Weg, nicht nur ein Teil davon.</summary>
        Private Sub RequestViewportThumbnails()
            If Not PerformanceTraceService.IsActive Then
                RequestViewportThumbnailsCore()
                Return
            End If
            PerformanceTraceService.Measure("Galerie Rollschritt", AddressOf RequestViewportThumbnailsCore)
        End Sub

        Private Sub RequestViewportThumbnailsCore()
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.Items Is Nothing OrElse vm.Items.Count = 0 Then Return

            If vm.IsGroupView Then
                ' Die Gruppenansicht rechnet anders als das Raster: ihre Zeilen sind unterschiedlich
                ' hoch, deshalb bekommt das ViewModel den Scrollversatz und schlaegt in seiner
                ' Zeilentabelle nach, was dort steht. Ein Anzeigefenster gibt es hier nicht mehr - der
                ' Repeater baut selbst, was er braucht; zu klaeren bleibt nur, fuer welche Bilder ein
                ' Vorschaubild geholt werden soll.
                Dim scrollViewer = TileScrollViewer()
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return
                ' Noch keine Eintraege, solange eine Sortierung laeuft (SectionsAwaitSort): in der
                ' leeren Ansicht waeren oberer und unterer Rand zugleich erreicht, und angefordert
                ' wuerde der ganze Bestand. Mit den Eintraegen kommt der naechste Durchgang.
                If vm.GroupEntries.Count = 0 Then Return

                Dim contentOffset = Math.Max(0.0, scrollViewer.Offset.Y - 12.0)
                Dim viewHeight = scrollViewer.Bounds.Height

                Dim firstIndex = -1
                Dim lastIndex = -1
                vm.GetGroupVisibleItemRange(contentOffset, viewHeight, firstIndex, lastIndex)
                ' An den Raendern die exakte Grenze nehmen - dieselbe Begruendung wie im Raster: sonst
                ' bleiben die letzten Kacheln im Vorhaltepuffer stehen und fragen nie ein Vorschaubild an.
                If scrollViewer.Offset.Y + viewHeight >= scrollViewer.Extent.Height - 1.0 Then lastIndex = vm.Items.Count - 1
                If scrollViewer.Offset.Y <= 1.0 Then firstIndex = 0
                If firstIndex >= 0 AndAlso lastIndex >= firstIndex Then RequestThumbnailRange(vm, firstIndex, lastIndex)
                UpdateTimelineScrollState(scrollViewer)
                Return
            End If

            If vm.IsWallView Then
                ' Wie in der Gruppenansicht, nur ueber die Kacheltabelle: hier hat jedes Bild seine
                ' eigene Hoehe, eine Zeilenrechnung gibt es nicht.
                Dim wallScrollViewer = TileScrollViewer()
                If wallScrollViewer Is Nothing OrElse wallScrollViewer.Bounds.Height <= 0 Then Return

                Dim wallOffset = Math.Max(0.0, wallScrollViewer.Offset.Y - 12.0)
                Dim wallHeight = wallScrollViewer.Bounds.Height
                Dim wallFirst = -1
                Dim wallLast = -1
                vm.GetWallVisibleItemRange(wallOffset, wallHeight, wallFirst, wallLast)
                If wallScrollViewer.Offset.Y + wallHeight >= wallScrollViewer.Extent.Height - 1.0 Then wallLast = vm.Items.Count - 1
                If wallScrollViewer.Offset.Y <= 1.0 Then wallFirst = 0
                If wallFirst >= 0 AndAlso wallLast >= wallFirst Then RequestThumbnailRange(vm, wallFirst, wallLast)
                UpdateTimelineScrollState(wallScrollViewer)
                Return
            End If

            If vm.IsGridView Then
                Dim scrollViewer = TileScrollViewer()
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Dim cols = 1
                Dim itemSlotHeight = 0.0
                GetGridLayoutMetrics(scrollViewer, vm, cols, itemSlotHeight)
                Dim firstRow = Math.Max(0, CInt(Math.Floor(Math.Max(0.0, scrollViewer.Offset.Y - 12.0) / itemSlotHeight)) - 1)
                Dim lastRow = CInt(Math.Ceiling((scrollViewer.Offset.Y + scrollViewer.Bounds.Height - 12.0) / itemSlotHeight)) + 1
                Dim firstIndex = Math.Max(0, firstRow * cols)
                Dim lastIndex = Math.Min(vm.Items.Count - 1, ((lastRow + 1) * cols) - 1)
                ' Am oberen/unteren Rand des Scrollbereichs die exakte Grenze verwenden statt der
                ' zeilenhöhenbasierten Schätzung - kleine Abweichungen zwischen GridItemSlotHeight und
                ' der tatsächlich gerenderten Zeilenhöhe können sonst dazu führen, dass die letzten
                ' Elemente zwar im breiteren Display-Fenster angezeigt, aber nie für ein Thumbnail
                ' angefragt werden (sie landen nur im Keep-Alive-Puffer, der nicht selbst anfragt).
                If scrollViewer.Offset.Y + scrollViewer.Bounds.Height >= scrollViewer.Extent.Height - 1.0 Then
                    lastIndex = vm.Items.Count - 1
                End If
                If scrollViewer.Offset.Y <= 1.0 Then
                    firstIndex = 0
                End If
                ' DIE GROESSE DIESES FENSTERS IST DER PREIS JEDES ROLLSCHRITTS. Vorgehalten wurden
                ' oben und unten je ZWEI Bildschirmhoehen - das Fenster war damit fuenfmal so gross
                ' wie der sichtbare Bereich, und jeder Rollschritt baute entsprechend viele Kacheln
                ' auf. Am echten Fenster gemessen waren das bis zu 160 gewechselte Plaetze und
                ' 100 bis 400 ms je Schritt (gemessen).
                '
                ' EINE Hoehe nach oben und unten, am echten Fenster verglichen: eine halbe war beim Ziehen
                ' am Regler zu knapp, zwei sind zu teuer. Damit
                ' ist das Fenster dreimal so gross wie der sichtbare Bereich statt fuenfmal - und
                ' jeder Sprung kostet entsprechend weniger.
                ' KEIN SetDisplayWindow MEHR. Der Repeater des Rasters haengt direkt an Items und
                ' entscheidet selbst, welche Kacheln er baut; ein Handfenster darueber waere die
                ' zweite Schicht, die nichts mehr beitraegt (siehe GalleryView.axaml). Was hier
                ' bleibt, ist die Frage, fuer welche Bilder ein Vorschaubild geholt werden soll -
                ' und die haengt am sichtbaren Bereich, nicht am Fenster.
                RequestThumbnailRange(vm, firstIndex, lastIndex)
                UpdateTimelineScrollState(scrollViewer)
            Else
                Dim scrollViewer = Me.FindControl(Of ScrollViewer)("GalleryListScrollViewer")
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Const itemSlotHeight As Double = ListItemSlotHeight
                Dim firstIndex = Math.Max(0, CInt(Math.Floor(Math.Max(0.0, scrollViewer.Offset.Y - 12.0) / itemSlotHeight)) - 4)
                Dim lastIndex = CInt(Math.Ceiling((scrollViewer.Offset.Y + scrollViewer.Bounds.Height - 12.0) / itemSlotHeight)) + 4
                If scrollViewer.Offset.Y + scrollViewer.Bounds.Height >= scrollViewer.Extent.Height - 1.0 Then
                    lastIndex = vm.Items.Count - 1
                End If
                If scrollViewer.Offset.Y <= 1.0 Then
                    firstIndex = 0
                End If
                Dim itemCount = Math.Max(1, lastIndex - firstIndex + 1)
                Dim displayFirst = Math.Max(0, firstIndex - itemCount * 2)
                Dim displayLast = Math.Min(vm.Items.Count - 1, lastIndex + itemCount * 2)
                vm.SetDisplayWindow(displayFirst, displayLast, itemSlotHeight, 1)
                RequestThumbnailRange(vm, firstIndex, lastIndex)
                UpdateTimelineScrollState(scrollViewer)
            End If
        End Sub

        Private Sub RequestThumbnailRange(vm As GalleryViewModel, firstIndex As Integer, lastIndex As Integer)
            If vm Is Nothing OrElse vm.Items Is Nothing Then Return
            _thumbnailTracker.RequestRange(vm.Items, firstIndex, lastIndex)
        End Sub

        Private Sub ResetGalleryScroll()
            ' Alle drei, nicht nur die sichtbare: ein Ansichtswechsel soll nicht mitten in einem
            ' alten Bildlaufstand landen.
            For Each scrollViewer In AllGalleryScrollViewers()
                scrollViewer.Offset = New Avalonia.Vector(0, 0)
            Next
            ' Und der gemerkte Stand der Kachelansichten mit: sonst zoege ihn der naechste Wechsel
            ' zwischen Raster und Gruppenansicht in den frisch geoeffneten Ordner hinein.
            _tileScrollOffsetY = 0
        End Sub

        Private Sub OnRequestScrollToItem(sender As Object, e As EventArgs)
            Dispatcher.UIThread.Post(Sub() ScrollToSelectedItem(), DispatcherPriority.Loaded)
        End Sub

        Private Sub ScrollToSelectedItem()
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.SelectedItem Is Nothing Then Return

            Dim idx = vm.Items.IndexOf(vm.SelectedItem)
            If idx < 0 Then Return

            If vm.IsGroupView Then
                Dim scrollViewer = TileScrollViewer()
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Dim rowTop = 0.0
                Dim rowHeight = 0.0
                If Not vm.TryGetGroupItemPosition(idx, rowTop, rowHeight) Then Return

                Dim itemTop = 12.0 + rowTop
                Dim itemBottom = itemTop + rowHeight
                Dim viewHeight = scrollViewer.Bounds.Height
                If itemTop >= scrollViewer.Offset.Y AndAlso itemBottom <= scrollViewer.Offset.Y + viewHeight Then Return

                ' Kein Aufziehen eines Fensters mehr noetig: die Anordnung meldet von Anfang an die
                ' ENDGUELTIGE Gesamthoehe (sie kommt aus der Zeilentabelle, nicht aus dem Sichtbaren),
                ' der ScrollViewer klemmt den Versatz also gegen den richtigen Hoechstwert. Nur ein
                ' noch offener Messdurchgang gehoert abgewartet.
                Dim targetOffset = Math.Max(0.0, itemTop + rowHeight / 2 - viewHeight / 2)
                scrollViewer.UpdateLayout()
                Dim maxOffset = Math.Max(0.0, scrollViewer.Extent.Height - viewHeight)
                scrollViewer.Offset = New Avalonia.Vector(0, Math.Min(targetOffset, maxOffset))
                Return
            End If

            If vm.IsWallView Then
                ' Wie in der Gruppenansicht: die Lage steht in der Tabelle, und die Gesamthoehe ist
                ' von Anfang an die endgueltige - ein Fenster aufzuziehen ist hier nicht noetig.
                Dim wallScrollViewer = TileScrollViewer()
                If wallScrollViewer Is Nothing OrElse wallScrollViewer.Bounds.Height <= 0 Then Return

                Dim tileTop = 0.0
                Dim tileHeight = 0.0
                If Not vm.TryGetWallItemPosition(idx, tileTop, tileHeight) Then Return

                Dim wallItemTop = 12.0 + tileTop
                Dim wallItemBottom = wallItemTop + tileHeight
                Dim wallViewHeight = wallScrollViewer.Bounds.Height
                If wallItemTop >= wallScrollViewer.Offset.Y AndAlso
                   wallItemBottom <= wallScrollViewer.Offset.Y + wallViewHeight Then Return

                Dim wallTarget = Math.Max(0.0, wallItemTop + tileHeight / 2 - wallViewHeight / 2)
                wallScrollViewer.UpdateLayout()
                Dim wallMax = Math.Max(0.0, wallScrollViewer.Extent.Height - wallViewHeight)
                wallScrollViewer.Offset = New Avalonia.Vector(0, Math.Min(wallTarget, wallMax))
                Return
            End If

            If vm.IsGridView Then
                Dim scrollViewer = TileScrollViewer()
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Dim cols = 1
                Dim itemSlotHeight = 0.0
                GetGridLayoutMetrics(scrollViewer, vm, cols, itemSlotHeight)
                Dim row = idx \ cols
                Dim itemTop = 12.0 + row * itemSlotHeight
                Dim itemBottom = itemTop + itemSlotHeight

                Dim viewHeight = scrollViewer.Bounds.Height
                If itemTop >= scrollViewer.Offset.Y AndAlso itemBottom <= scrollViewer.Offset.Y + viewHeight Then Return

                Dim targetOffset = Math.Max(0.0, itemTop + itemSlotHeight / 2 - viewHeight / 2)
                Dim totalRows = CInt(Math.Ceiling(vm.Items.Count / CDbl(cols)))
                ' Erst das Virtualisierungsfenster um die Zielzeile aufziehen, damit die Hoehen der
                ' Platzhalter - und damit die Gesamthoehe, mit der der ScrollViewer rechnet - schon
                ' stimmen, BEVOR der Versatz gesetzt wird. Sonst klemmt Avalonia ihn gegen seine
                ' eigene veraltete Gesamthoehe, ganz gleich was oben als Hoechstwert steht.
                Dim windowRowRadius = CInt(Math.Ceiling(viewHeight / itemSlotHeight)) + 4
                Dim windowFirstRow = Math.Max(0, row - windowRowRadius)
                Dim windowLastRow = Math.Min(totalRows - 1, row + windowRowRadius)
                vm.SetDisplayWindow(windowFirstRow * cols, Math.Min(vm.Items.Count - 1, ((windowLastRow + 1) * cols) - 1), itemSlotHeight, cols)
                scrollViewer.UpdateLayout()
                ' Original position calculation, now against the freshly-updated Extent.
                Dim maxOffset = Math.Max(0.0, scrollViewer.Extent.Height - viewHeight)
                scrollViewer.Offset = New Avalonia.Vector(0, Math.Min(targetOffset, maxOffset))
            Else
                Dim scrollViewer = Me.FindControl(Of ScrollViewer)("GalleryListScrollViewer")
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Const itemSlotHeight As Double = ListItemSlotHeight
                Dim itemTop = 12.0 + idx * itemSlotHeight
                Dim itemBottom = itemTop + itemSlotHeight

                Dim viewHeight = scrollViewer.Bounds.Height
                If itemTop >= scrollViewer.Offset.Y AndAlso itemBottom <= scrollViewer.Offset.Y + viewHeight Then Return

                Dim targetOffset = Math.Max(0.0, itemTop + itemSlotHeight / 2 - viewHeight / 2)
                ' Erst das Virtualisierungsfenster um das Zielelement aufziehen, damit die Hoehen der
                ' Platzhalter - und damit die Gesamthoehe, mit der der ScrollViewer rechnet - schon
                ' stimmen, BEVOR der Versatz gesetzt wird. Sonst klemmt Avalonia ihn gegen seine
                ' eigene veraltete Gesamthoehe, ganz gleich was oben als Hoechstwert steht.
                Dim windowRadius = CInt(Math.Ceiling(viewHeight / itemSlotHeight)) + 8
                Dim windowFirst = Math.Max(0, idx - windowRadius)
                Dim windowLast = Math.Min(vm.Items.Count - 1, idx + windowRadius)
                vm.SetDisplayWindow(windowFirst, windowLast, itemSlotHeight, 1)
                scrollViewer.UpdateLayout()
                ' Original position calculation, now against the freshly-updated Extent.
                Dim maxOffset = Math.Max(0.0, scrollViewer.Extent.Height - viewHeight)
                scrollViewer.Offset = New Avalonia.Vector(0, Math.Min(targetOffset, maxOffset))
            End If
        End Sub

        Private Function GetVm() As GalleryViewModel
            Return TryCast(DataContext, GalleryViewModel)
        End Function

        Private Function GetItemFromSender(sender As Object) As ImageItem
            Dim border = TryCast(sender, Border)
            If border IsNot Nothing Then Return TryCast(border.DataContext, ImageItem)
            Dim menuItem = TryCast(sender, MenuItem)
            If menuItem IsNot Nothing Then
                Dim menu = TryCast(menuItem.Parent, ContextMenu)
                If menu IsNot Nothing Then
                    Dim placementTarget = TryCast(menu.PlacementTarget, Control)
                    Dim targetItem = GetImageItemFromControl(placementTarget)
                    If targetItem IsNot Nothing Then Return targetItem
                End If
                Return _contextMenuItem
            End If
            Return Nothing
        End Function

        Private Function GetImageItemFromControl(control As Control) As ImageItem
            Dim current = control
            While current IsNot Nothing
                Dim item = TryCast(current.DataContext, ImageItem)
                If item IsNot Nothing Then Return item
                current = TryCast(current.Parent, Control)
            End While
            Return Nothing
        End Function

        Private Function GetFolderNodeFromSource(source As Object) As FolderNode
            Dim current = TryCast(source, Control)
            While current IsNot Nothing
                Dim node = TryCast(current.DataContext, FolderNode)
                ' Die Zeile "..." steht da, solange die Unterordner gelesen werden, und ist kein Ordner.
                If node IsNot Nothing Then Return If(String.IsNullOrEmpty(node.FullPath), Nothing, node)
                current = TryCast(current.Parent, Control)
            End While
            Return Nothing
        End Function

        Public Sub OnFolderTreeSelectionChanged(sender As Object, e As SelectionChangedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If _clearingNavigationSelection Then Return
            If _restoringFolderTreeSelection Then Return
            If _suppressFolderTreeSelectionChange Then
                _suppressFolderTreeSelectionChange = False
                ' Rechtsklick: nur die Markierung zurueckholen, NICHT scrollen. In einem grossen Baum
                ' liegt der markierte Ordner oft weit weg vom angeklickten - das Zentrieren riss die
                ' Ansicht dorthin, waehrend das Kontextmenue ueber einer nun unsichtbaren Zeile stand.
                RestoreFolderTreeSelection(sender, vm, bringIntoView:=False)
                Return
            End If
            If e.AddedItems Is Nothing OrElse e.AddedItems.Count = 0 Then Return
            Dim node = TryCast(e.AddedItems.Item(0), FolderNode)
            If node IsNot Nothing AndAlso String.IsNullOrEmpty(node.FullPath) Then
                ' Klick auf die Zeile "...", waehrend die Unterordner noch gelesen werden.
                RestoreFolderTreeSelection(sender, vm, bringIntoView:=False)
                Return
            End If
            If node IsNot Nothing Then
                ClearVirtualTreeSelections()
                ' Tab auf "Ordner" ziehen: die Rueckkehr aus Viewer/Editor soll denselben Tab
                ' zeigen, in dem zuletzt navigiert wurde.
                vm.NoteFolderNavigation()
                vm.SelectedFolderNode = node
                Dim ignored = node.RefreshChildrenAsync()
                If _isDragging Then Return
                If String.Equals(NormalizePath(vm.CurrentFolder), NormalizePath(node.FullPath), PathIdentity.Comparison) Then Return
                vm.NavigateToFolder(node.FullPath)
            End If
        End Sub

        Public Async Sub OnVirtualTreeSelectionChanged(sender As Object, e As SelectionChangedEventArgs)
            Try
                Dim vm = GetVm()
                If vm Is Nothing OrElse e.AddedItems Is Nothing OrElse e.AddedItems.Count = 0 Then Return
                If _clearingNavigationSelection Then Return
                ' EIN UNSICHTBARER BAUM KANN NICHT ANGEKLICKT WORDEN SEIN. Die Baeume der nicht
                ' offenen Tabs stehen weiter im Visual Tree; werden ihre Knoten nachtraeglich
                ' gefuellt (die Alben kommen aus dem Netz), meldet Avalonia dafuer ein
                ' SelectionChanged. Ohne diese Sperre navigierte die Galerie beim Start von selbst
                ' in das zuletzt eingehaengte Album - beobachtet am Nextcloud-Baum, der seine Alben
                ' im Hintergrund nachlaedt, und es haette jede weitere Quelle genauso getroffen.
                Dim sourceTree = TryCast(sender, TreeView)
                If sourceTree IsNot Nothing AndAlso Not sourceTree.IsEffectivelyVisible Then Return
                Dim node = TryCast(e.AddedItems.Item(0), VirtualNavigationNode)
                If node Is Nothing Then Return
                ClearOtherNavigationSelections(TryCast(sender, TreeView))
                Dim opened = Await vm.OpenVirtualNavigationNode(node)
                ' Personen/Orte sind reine Auf-/Zuklapp-Knoten (öffnen keine Ansicht): Auswahl sofort
                ' wieder lösen, damit der NÄCHSTE Klick erneut ein SelectionChanged auslöst - sonst
                ' ließe sich der Knoten nach dem Aufklappen nie wieder zuklappen (der Chevron ist im
                ' Immich-Baum ausgeblendet, siehe Style im XAML) - und die Ordner-Markierung des
                ' weiterhin aktiven Ordners zurückholen.
                If String.Equals(node.Kind, "ImmichPeopleRoot", StringComparison.Ordinal) OrElse
                   String.Equals(node.Kind, "ImmichPlacesRoot", StringComparison.Ordinal) Then
                    ClearVirtualTreeSelections()
                    Dim activeFolderTree = Me.FindControl(Of TreeView)("FolderTreeView")
                    RestoreFolderTreeSelection(activeFolderTree, vm)
                    Return
                End If
                ' "Neue Suche" per Dialog abgebrochen: der Ordner-/Suchbaum blieb oben bereits ohne
                ' Auswahl (ClearOtherNavigationSelections) - sichtbare Baumauswahl wieder auf den
                ' tatsächlich aktiven Ordner zurücksetzen, statt sie auf "Neue Suche" hängen zu lassen.
                If String.Equals(node.Kind, "NewSearch", StringComparison.Ordinal) Then
                    If Not opened Then
                        ClearVirtualTreeSelections()
                        Dim folderTree = Me.FindControl(Of TreeView)("FolderTreeView")
                        RestoreFolderTreeSelection(folderTree, vm)
                    Else
                        ' Angelegt: die Markierung gehoert auf die NEUE Suche, nicht auf den Eintrag
                        ' "Neue Suche" - sonst sieht es aus, als sei nichts entstanden.
                        SelectNavigationNode(vm.NavigationRestoreTreeName, vm.NavigationRestoreNode)
                    End If
                End If
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnVirtualTreeSelectionChanged", ex)
            End Try
        End Sub

        Public Async Sub OnImmichNodePointerPressed(sender As Object, e As PointerPressedEventArgs)
            Try
                Dim point = e.GetCurrentPoint(TryCast(sender, Control))
                If Not point.Properties.IsLeftButtonPressed Then Return
                Dim node = TryCast(TryCast(sender, Control)?.DataContext, VirtualNavigationNode)
                If node Is Nothing Then Return
                If Not (String.Equals(node.Kind, "ImmichPeopleRoot", StringComparison.Ordinal) OrElse
                        String.Equals(node.Kind, "ImmichPlacesRoot", StringComparison.Ordinal)) Then Return

                e.Handled = True
                Dim vm = GetVm()
                If vm Is Nothing Then Return
                Await vm.OpenVirtualNavigationNode(node)
                ClearVirtualTreeSelections()
                RestoreFolderTreeSelection(Me.FindControl(Of TreeView)("FolderTreeView"), vm)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnImmichNodePointerPressed", ex)
            End Try
        End Sub

        ''' Namen aller virtuellen Baeume - je Tab eigene Suchliste plus Immich-, Nextcloud- und
        ''' Favoritenbaum. Wer hier einen vergisst, bekommt zwei gleichzeitig markierte Baeume.
        Private Shared ReadOnly VirtualTreeNames As String() =
            {"SearchTreeView", "ImmichSearchTreeView", "NextcloudSearchTreeView",
             "ImmichTreeView", "NextcloudTreeView", "FavoritesTreeView"}

        ''' <summary>Setzt die sichtbare Baumauswahl auf einen bestimmten Knoten. Nachgelagert, weil
        ''' ein gerade erst eingehaengter Knoten seinen TreeViewItem noch nicht hat.</summary>
        Private Sub SelectNavigationNode(treeName As String, targetNode As VirtualNavigationNode)
            If String.IsNullOrEmpty(treeName) OrElse targetNode Is Nothing Then Return
            Dispatcher.UIThread.Post(Sub()
                                         Dim tree = Me.FindControl(Of TreeView)(treeName)
                                         If tree Is Nothing Then Return
                                         _clearingNavigationSelection = True
                                         Try
                                             tree.SelectedItem = targetNode
                                             BringTreeItemIntoView(tree, targetNode)
                                         Finally
                                             _clearingNavigationSelection = False
                                         End Try
                                     End Sub, DispatcherPriority.Loaded)
        End Sub

        Private Sub ClearVirtualTreeSelections()
            _clearingNavigationSelection = True
            Try
                For Each treeName As String In VirtualTreeNames
                    Dim tree = Me.FindControl(Of TreeView)(treeName)
                    If tree IsNot Nothing Then tree.SelectedItem = Nothing
                Next
            Finally
                _clearingNavigationSelection = False
            End Try
        End Sub

        Private Sub ClearOtherNavigationSelections(activeTree As TreeView)
            _clearingNavigationSelection = True
            Try
                For Each treeName As String In VirtualTreeNames
                    Dim tree = Me.FindControl(Of TreeView)(treeName)
                    If tree IsNot Nothing AndAlso Not Object.ReferenceEquals(tree, activeTree) Then tree.SelectedItem = Nothing
                Next
                Dim folderTree = Me.FindControl(Of TreeView)("FolderTreeView")
                If folderTree IsNot Nothing Then folderTree.SelectedItem = Nothing
            Finally
                _clearingNavigationSelection = False
            End Try
        End Sub

        Public Sub OnRemoveVirtualSearchClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.RemoveVirtualSearchNode(GetVirtualNodeFromSender(sender))
            e.Handled = True
        End Sub

        Public Sub OnEditVirtualSearchClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.EditVirtualSearchNode(GetVirtualNodeFromSender(sender))
            e.Handled = True
        End Sub

        Public Sub OnImmichNewAlbumClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.CreateImmichAlbum()
            e.Handled = True
        End Sub

        Public Sub OnImmichRenameAlbumClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.RenameImmichAlbum(GetVirtualNodeFromSender(sender))
            e.Handled = True
        End Sub

        Public Sub OnImmichDeleteAlbumClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.DeleteImmichAlbum(GetVirtualNodeFromSender(sender))
            e.Handled = True
        End Sub

        ''' <summary>Papierkorb leeren - fuer beide Serverquellen derselbe Eintrag, die Quelle sagt
        ''' der Knoten. Die Rueckfrage stellt das ViewModel, damit sie an EINER Stelle steht.</summary>
        Public Sub OnEmptyTrashClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim node = GetVirtualNodeFromSender(sender)
            If node Is Nothing Then Return
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim ignored = vm.EmptyTrashAsync(node)
        End Sub

        Public Sub OnNextcloudNewAlbumClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.CreateNextcloudAlbum()
            e.Handled = True
        End Sub

        Public Sub OnNextcloudRenameAlbumClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.RenameNextcloudAlbum(GetVirtualNodeFromSender(sender))
            e.Handled = True
        End Sub

        Public Sub OnNextcloudDeleteAlbumClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.DeleteNextcloudAlbum(GetVirtualNodeFromSender(sender))
            e.Handled = True
        End Sub

        ''' <summary>Rechtsklick auf einen Nextcloud-Knoten: dasselbe wie im Immich-Baum - die Zeile
        ''' unter dem Zeiger wird markiert, damit das Menue sich auf SIE bezieht und nicht auf die
        ''' zuletzt geoeffnete.</summary>
        Public Sub OnNextcloudNodePointerPressed(sender As Object, e As PointerPressedEventArgs)
            Try
                OnImmichNodePointerPressed(sender, e)
            Catch ex As Exception
                DiagnosticLogService.LogException("GalleryView.OnNextcloudNodePointerPressed", ex)
            End Try
        End Sub

        ' --- Drag&Drop lokal → Immich (Datei-Payload auf einen Immich-Knoten ablegen = Upload) ---

        ''' <summary>Das Ergebnis der letzten Elternsuche, samt Element, für das es galt.
        '''
        ''' WARUM GEMERKT: Ein Zug erzeugt hunderte Zeigerberichte je Sekunde, und der Zeiger steht
        ''' dabei fast immer über DEMSELBEN Element. Die Suche selbst ist teuer - sie liest je Stufe
        ''' <c>DataContext</c>, und der wird VERERBT, geht also seinerseits die Kette hoch. Gemessen
        ''' an einer hängenden Anwendung (2026-08-10, dotnet-trace): GetImmichDropNode war mit
        ''' Abstand die teuerste aktive Arbeit im Prozess, alles andere waren Wartezustände. Bei
        ''' zwei Suchen je Bericht (Knoten und Zeile) kam der UI-Faden nicht mehr hinterher.</summary>
        Private _lastDropSource As Control = Nothing
        Private _lastDropNode As VirtualNavigationNode = Nothing
        Private _lastDropRow As Control = Nothing
        Private _internalDropFeedbackCanvas As Canvas
        Private _internalDropFeedbackBadge As Border

        Private Sub ResolveDropSource(e As DragEventArgs)
            Dim source = TryCast(e.Source, Control)
            If Object.ReferenceEquals(source, _lastDropSource) Then Return

            _lastDropSource = source
            _lastDropNode = Nothing
            _lastDropRow = Nothing
            ' EIN Durchlauf für beides: der Knoten (wohin abgelegt wird) und die Zeile (was
            ' hervorgehoben wird) liegen auf demselben Elternpfad. Zwei Durchläufe waren doppelte
            ' Arbeit an derselben Kette.
            Dim current = source
            Dim depth = 0
            Dim visited As New HashSet(Of Control)()
            While current IsNot Nothing
                If Not visited.Add(current) Then Exit While
                If _lastDropNode Is Nothing Then
                    Dim node = TryCast(current.DataContext, VirtualNavigationNode)
                    If node IsNot Nothing Then _lastDropNode = node
                End If
                If _lastDropRow Is Nothing AndAlso TypeOf current Is TreeViewItem Then _lastDropRow = current
                If _lastDropNode IsNot Nothing AndAlso _lastDropRow IsNot Nothing Then Exit While
                ' DIE HARTE GRENZE, und sie ist der eigentliche Fix (gemessen 2026-08-10 an einer
                ' hängenden Anwendung, dotnet-trace: der UI-Faden stand die ganze Messung in dieser
                ' Schleife). Ein Elternpfad wird ueber die LOGISCHE Kette gegangen und faellt auf
                ' die VISUELLE zurueck - und diese Mischung kann einen RING bilden: A zeigt logisch
                ' auf B, B visuell wieder auf A. Ein Schutz gegen den direkten Selbstbezug faengt
                ' das nicht, die Schleife laeuft ewig, der Faden kommt nie zurueck, und weil auch
                ' die Zeitgeber auf ihm laufen, meldet sich nicht einmal ein Zeitablauf.
                ' Ein echter Elternpfad ist nie so tief; tiefer heisst: hier stimmt etwas nicht.
                depth += 1
                If depth > 64 Then
                    DiagnosticLogService.LogAlways("Drag", "Elternpfad tiefer als 64 Stufen - abgebrochen (Ring?)")
                    Exit While
                End If
                Dim nextParent = NextDropParent(current, visited)
                If nextParent Is Nothing Then Exit While
                current = nextParent
            End While
        End Sub

        ''' <summary>Knoten unter dem Zeiger. Laeuft erst den LOGISCHEN, dann den VISUELLEN Elternpfad
        ''' hoch: bei Inhalten aus einem ItemTemplate reisst die logische Kette ab, der Knoten waere sonst
        ''' je nach getroffenem Element mal auffindbar und mal nicht - genau daraus entstand die
        ''' Abweichung zwischen Mauszeiger und tatsaechlichem Ablegen.</summary>
        Private Function GetImmichDropNode(e As DragEventArgs) As VirtualNavigationNode
            ResolveDropSource(e)
            Return _lastDropNode
        End Function

        ''' <summary>Ziel und Nutzlast eines Immich-Drops - EINE Quelle fuer Mauszeiger und Ablegen, damit
        ''' die beiden nicht auseinanderlaufen koennen.
        ''' <paramref name="requireExistingFiles"/>: beim Ablegen muessen die Dateien wirklich da sein;
        ''' beim Ueberfliegen nicht - unter X11 reicht ein fremder Ziehvorgang die Dateiliste erst BEIM
        ''' Ablegen heraus, waehrend DragOver liest sie sich leer. Der Zeiger zeigte deshalb "geht nicht",
        ''' obwohl der Upload danach lief.
        '''
        ''' Was auf einem Serverknoten abgelegt wird, zerfaellt in ZWEI Sorten: lokale
        ''' Dateien werden hochgeladen, Bilder DERSELBEN Serverquelle nur zugeordnet. Frueher fielen
        ''' die Serverpfade hier ganz heraus, und ein Ziehen aus "Alle Fotos" in ein Album tat
        ''' schlicht nichts.</summary>
        Private Function ResolveImmichDrop(e As DragEventArgs, requireExistingFiles As Boolean) _
            As (Node As VirtualNavigationNode, LocalPaths As List(Of String), RemotePaths As List(Of String), PayloadUnreadable As Boolean)
            Dim node = GetImmichDropNode(e)
            Dim leer = New List(Of String)()
            If node Is Nothing OrElse Not (node.IsImmichNode OrElse node.IsNextcloudNode) Then Return (Nothing, leer, leer, False)
            Dim payload = GetDragPayload(e)
            Dim localPaths = payload.Paths.
                Where(Function(p) Not ImmichService.IsImmichPseudoPath(p) AndAlso
                                  Not NextcloudService.IsNextcloudPseudoPath(p) AndAlso
                                  (Not requireExistingFiles OrElse IO.File.Exists(p))).ToList()
            ' Nur Pfade der EIGENEN Quelle: ein Immich-Bild in ein Nextcloud-Album zu ziehen waere
            ' ein Umzug ueber die Leitung, keine Zuordnung.
            Dim remotePaths = payload.Paths.
                Where(Function(p) If(node.IsImmichAlbumNode,
                                     ImmichService.IsImmichPseudoPath(p),
                                     node.IsNextcloudAlbumNode AndAlso NextcloudService.IsNextcloudPseudoPath(p))).ToList()
            Return (node, localPaths, remotePaths, payload.Paths.Count = 0)
        End Function

        ''' <summary>Waehrend des Ziehens entscheidet der ZIELKNOTEN, nicht die Nutzlast.
        '''
        ''' Unter X11 laeuft auch ein anwendungsinterner Zug ueber das Fenstersystem, und die Daten
        ''' kommen dort erst beim Ablegen heraus - waehrend der Bewegung liest sich die Last leer.
        ''' Wer daran den Mauszeiger festmacht, zeigt "geht nicht" ueber einem Ziel, auf dem der Drop
        ''' anschliessend laeuft (Nutzerbefund: Verbotszeichen an allen Baumzielen).
        ''' Angeboten wird deshalb, sobald der Knoten ueberhaupt etwas annehmen KANN; was wirklich
        ''' ankommt, entscheidet der Drop.</summary>
        Public Sub OnImmichTreeDragOver(sender As Object, e As DragEventArgs)
            Dim node = GetImmichDropNode(e)
            Dim nimmtAn = node IsNot Nothing AndAlso Not node.IsTrashNode AndAlso
                          (node.IsImmichNode OrElse node.IsNextcloudNode)
            e.DragEffects = If(nimmtAn, DragDropEffects.Copy, DragDropEffects.None)
            DragTrace.Over($"{If(node?.Kind, "kein Knoten")} effekt={e.DragEffects}")
            HighlightDropRow(e, nimmtAn)
            UpdateInternalDropFeedback(e, nimmtAn)
            e.Handled = True
        End Sub

        Public Sub OnImmichTreeDrop(sender As Object, e As DragEventArgs)
            ClearDropHighlight()
            UpdateInternalDropFeedback(e, False)
            Dim drop = ResolveImmichDrop(e, requireExistingFiles:=True)
            DiagnosticLogService.LogAlways("Drag", $"drop ziel={If(drop.Node?.Kind, "-")} lokal={drop.LocalPaths.Count} server={drop.RemotePaths.Count}")
            If drop.Node Is Nothing Then Return
            e.Handled = True
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Bilder derselben Quelle werden ZUGEORDNET, lokale Dateien hochgeladen. Beides kann in
            ' einer Ablage stecken, wenn jemand gemischt ausgewaehlt hat.
            '
            ' ERST NACH DEM EREIGNIS, nicht darin: die Ziehgeste laeuft noch, solange dieser Handler
            ' arbeitet, und alles, was hier beginnt, haengt an ihr. Serverarbeit gehoert dahinter.
            If drop.RemotePaths.Count > 0 Then
                Dim targetNode = drop.Node
                Dim remotePaths = drop.RemotePaths
                Dispatcher.UIThread.Post(Sub()
                                             Dim ignored = vm.AddRemotePathsToAlbumAsync(targetNode, remotePaths)
                                         End Sub, DispatcherPriority.Background)
            End If
            If drop.LocalPaths.Count > 0 Then
                ' Jede Quelle bekommt ihre eigenen Dateien: der Knoten sagt, wohin hochgeladen wird.
                If drop.Node.IsImmichNode Then
                    vm.UploadToImmich(drop.Node, drop.LocalPaths)
                ElseIf drop.Node.IsNextcloudNode Then
                    vm.UploadToNextcloud(drop.Node, drop.LocalPaths)
                End If
            End If
        End Sub

        Public Sub OnNextcloudTreeDragOver(sender As Object, e As DragEventArgs)
            OnImmichTreeDragOver(sender, e)
        End Sub

        Public Sub OnNextcloudTreeDrop(sender As Object, e As DragEventArgs)
            OnImmichTreeDrop(sender, e)
        End Sub

        ''' <summary>Einfuegen auf einem Nextcloud-Knoten: Bilder DERSELBEN Quelle werden dem Album
        ''' zugeordnet, lokale Dateien in den Dateibaum hochgeladen.
        '''
        ''' Ein Immich-Bild bleibt draussen - es einzufuegen hiesse, es erst herunter- und wieder
        ''' hochzuladen. Das ist ein Umzug und keine Zuordnung.</summary>
        Public Async Sub OnNextcloudPasteClick(sender As Object, e As RoutedEventArgs)
            Try
                e.Handled = True
                Dim vm = GetVm()
                If vm Is Nothing Then Return
                Dim node = GetVirtualNodeFromSender(sender)
                If node Is Nothing OrElse Not node.IsNextcloudNode Then Return
                Dim clipboardData = Await ClipboardPathService.ReadPathDataAsync(TopLevel.GetTopLevel(Me)?.Clipboard)
                Dim remotePaths = clipboardData.Paths.Where(AddressOf NextcloudService.IsNextcloudPseudoPath).ToList()
                If remotePaths.Count > 0 AndAlso node.IsNextcloudAlbumNode Then
                    Await vm.AddRemotePathsToAlbumAsync(node, remotePaths)
                End If
                Dim localPaths = clipboardData.Paths.Where(Function(p) Not ImmichService.IsImmichPseudoPath(p) AndAlso
                                                                       Not NextcloudService.IsNextcloudPseudoPath(p) AndAlso
                                                                       IO.File.Exists(p)).ToList()
                If localPaths.Count = 0 Then Return
                vm.UploadToNextcloud(node, localPaths)
            Catch ex As Exception
                DiagnosticLogService.LogException("GalleryView.OnNextcloudPasteClick", ex)
            End Try
        End Sub

        ''' <summary>Bilder ueber den Dateiwaehler nach Nextcloud hochladen (Kontextmenue im
        ''' Nextcloud-Baum). Gegenstueck zu <see cref="OnImmichUploadClick"/>.</summary>
        Public Async Sub OnNextcloudUploadClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim vm = GetVm()
                If vm Is Nothing Then Return
                Dim node = GetVirtualNodeFromSender(sender)
                Dim storageProvider = TopLevel.GetTopLevel(Me)?.StorageProvider
                If storageProvider Is Nothing Then Return
                e.Handled = True
                Dim mediaType = New Avalonia.Platform.Storage.FilePickerFileType(LocalizationService.T("Bilder & Videos")) With {
                    .Patterns = New List(Of String) From {
                        "*.jpg", "*.jpeg", "*.jpe", "*.jfif", "*.png", "*.gif", "*.bmp", "*.tif", "*.tiff", "*.webp",
                        "*.heic", "*.heif", "*.hif", "*.avif", "*.jxl", "*.mp4", "*.mov", "*.mkv", "*.avi", "*.webm"}
                }
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(TopLevel.GetTopLevel(Me), New Avalonia.Platform.Storage.FilePickerOpenOptions With {
                    .Title = LocalizationService.T("Bilder/Videos zum Hochladen wählen"),
                    .AllowMultiple = True,
                    .FileTypeFilter = New List(Of Avalonia.Platform.Storage.FilePickerFileType) From {mediaType}
                })
                If files Is Nothing Then Return
                Dim paths = files.Select(Function(f) f.Path.LocalPath).Where(Function(p) Not String.IsNullOrEmpty(p)).ToList()
                If paths.Count = 0 Then Return
                vm.UploadToNextcloud(node, paths)
            Catch ex As Exception
                DiagnosticLogService.LogException("GalleryView.OnNextcloudUploadClick", ex)
            End Try
        End Sub

        Public Async Sub OnImmichPasteClick(sender As Object, e As RoutedEventArgs)
            Try
                e.Handled = True
                Dim vm = GetVm()
                If vm Is Nothing Then Return
                Dim node = GetVirtualNodeFromSender(sender)
                If node Is Nothing OrElse Not node.IsImmichNode Then Return
                Dim clipboardData = Await ClipboardPathService.ReadPathDataAsync(TopLevel.GetTopLevel(Me)?.Clipboard)
                ' Immich-Bilder in der Zwischenablage gehoeren dem Album ZUGEORDNET, nicht erneut
                ' hochgeladen - sonst entstuende von jedem eine zweite Fassung.
                Dim immichPaths = clipboardData.Paths.Where(AddressOf ImmichService.IsImmichPseudoPath).ToList()
                If immichPaths.Count > 0 AndAlso node.IsImmichAlbumNode Then
                    Await vm.AddRemotePathsToAlbumAsync(node, immichPaths)
                End If
                Dim localPaths = clipboardData.Paths.Where(Function(p) Not ImmichService.IsImmichPseudoPath(p) AndAlso
                                                                       Not NextcloudService.IsNextcloudPseudoPath(p) AndAlso
                                                                       IO.File.Exists(p)).ToList()
                If localPaths.Count = 0 Then Return
                vm.UploadToImmich(node, localPaths)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnImmichPasteClick", ex)
            End Try
        End Sub

        Public Async Sub OnImmichUploadClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim vm = GetVm()
                If vm Is Nothing Then Return
                Dim node = GetVirtualNodeFromSender(sender)
                Dim storageProvider = TopLevel.GetTopLevel(Me)?.StorageProvider
                If storageProvider Is Nothing Then Return
                e.Handled = True
                Dim mediaType = New Avalonia.Platform.Storage.FilePickerFileType(LocalizationService.T("Bilder & Videos")) With {
                    .Patterns = New List(Of String) From {
                        "*.jpg", "*.jpeg", "*.jpe", "*.jfif", "*.png", "*.gif", "*.bmp", "*.tif", "*.tiff", "*.webp",
                        "*.heic", "*.heif", "*.hif", "*.avif", "*.jxl", "*.mp4", "*.mov", "*.mkv", "*.avi", "*.webm"}
                }
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(TopLevel.GetTopLevel(Me), New Avalonia.Platform.Storage.FilePickerOpenOptions With {
                    .Title = LocalizationService.T("Bilder/Videos zum Hochladen wählen"),
                    .AllowMultiple = True,
                    .FileTypeFilter = New List(Of Avalonia.Platform.Storage.FilePickerFileType) From {mediaType}
                })
                If files Is Nothing Then Return
                Dim paths = files.Select(Function(f) f.Path.LocalPath).Where(Function(p) Not String.IsNullOrEmpty(p)).ToList()
                If paths.Count = 0 Then Return
                vm.UploadToImmich(node, paths)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnImmichUploadClick", ex)
            End Try
        End Sub

        ' Kein Kontextmenü für den festen "Neue Suche"-Knoten (nicht bearbeit-/entfernbar) - würde
        ' sonst als leeres Popup erscheinen, da beide Einträge auf IsRemovable ausgeblendet sind.
        Private Sub OnSearchNodeContextRequested(sender As Object, e As ContextRequestedEventArgs)
            Dim node = TryCast(TryCast(sender, Control)?.DataContext, VirtualNavigationNode)
            If node Is Nothing OrElse Not node.IsRemovable Then e.Handled = True
        End Sub

        ' sender ist je nach Auslöser ein Button (X-Symbol, im Visual Tree - DataContext erbt normal) oder
        ' ein MenuItem (im ContextMenu-Popup, eigener Visual Tree). Für das MenuItem den Knoten über das
        ' PlacementTarget des Menüs auflösen (analog GetItemFromSender), da MenuItem.DataContext hier nicht
        ' zuverlässig vom Item-Template erbt.
        Private Function GetVirtualNodeFromSender(sender As Object) As VirtualNavigationNode
            Dim direct = TryCast(TryCast(sender, Control)?.DataContext, VirtualNavigationNode)
            If direct IsNot Nothing Then Return direct
            Dim menuItem = TryCast(sender, MenuItem)
            If menuItem IsNot Nothing Then
                Dim menu = TryCast(menuItem.Parent, ContextMenu)
                Dim target = TryCast(menu?.PlacementTarget, Control)
                Return TryCast(target?.DataContext, VirtualNavigationNode)
            End If
            Return Nothing
        End Function

        ''' <summary>Ein Klick in den Bildbereich (Gruppen, Fotowand, Raster, Liste, Karte) holt den
        ''' Fokus zur Galerie, mit jeder Taste.
        '''
        ''' DER ORDNERBAUM BEHAELT SEINEN FOKUS ABSICHTLICH (<see cref="OnDescendantGotFocus"/>
        ''' laesst ihn aus): wer dort klickt, soll mit den Pfeilen durch die Ordner gehen. Einen
        ''' LINKSklick in den Bildbereich faengt Avalonia selbst ab und fokussiert das naechste
        ''' fokussierbare Element darueber, also die Galerie, auch wenn der Klick schon behandelt ist
        ''' (FocusManager.OnPreviewPointerEventHandler, im Tunnel). Fuer die RECHTE und die MITTLERE
        ''' Taste tut es das nicht: nach dem Kontextmenue einer Kachel oder der Schnellvorschau per
        ''' Mittelklick lag der Fokus wieder beim Baum, und Pfeile, Bild auf und ab, Pos1 und Ende
        ''' wechselten den Ordner, statt durch die Bilder zu gehen (Nutzerbefund).
        '''
        ''' Ausgenommen ist ein Eingabefeld im Bildbereich, etwa beim Umbenennen in der Kachel: dem
        ''' darf ein Klick den Fokus nicht wegnehmen.</summary>
        Private Sub OnGalleryContentPointerPressedTunnel(sender As Object, e As PointerPressedEventArgs)
            If PlatformShortcutService.IsInputFieldSource(e.Source) Then Return
            If Not Me.IsFocused Then Me.Focus()
        End Sub

        Private Sub OnFolderTreePointerPressedTunnel(sender As Object, e As PointerPressedEventArgs)
            Dim properties = e.GetCurrentPoint(Nothing).Properties
            _folderTreeClickNode = Nothing
            _folderTreeClickedSelected = False
            If properties.IsRightButtonPressed Then
                _folderTreeContextNode = GetFolderNodeFromSource(e.Source)
                _suppressFolderTreeSelectionChange = _folderTreeContextNode IsNot Nothing
            ElseIf properties.IsLeftButtonPressed Then
                _folderTreeContextNode = Nothing
                ' Der Pfeil zum Auf- und Zuklappen waehlt nichts aus; wer ihn klickt, arbeitet im Baum.
                If Not IsWithinToggleButton(e.Source) Then _folderTreeClickNode = GetFolderNodeFromSource(e.Source)
                _folderTreeClickedSelected = _folderTreeClickNode IsNot Nothing AndAlso
                    Object.ReferenceEquals(TryCast(sender, TreeView)?.SelectedItem, _folderTreeClickNode)
            End If
        End Sub

        ''' <summary>Ein Ordner, mit der Maus im Baum ausgewaehlt, gibt die Tasten an die Galerie.
        '''
        ''' Der Baum behaelt seinen Fokus sonst (<see cref="OnDescendantGotFocus"/>), damit er sich
        ''' mit den Pfeilen bedienen laesst. Nach einem MAUSklick auf einen Ordner will man aber in
        ''' dessen Bildern weiter: Pfeile, Bild auf und ab, Pos1 und Ende wechselten stattdessen den
        ''' Ordner (Nutzerbefund). Wer den Baum mit der Tastatur bedient, bleibt dort, denn dort
        ''' waehlt jede Pfeiltaste einen Ordner aus, und ein Sprung nach jedem Schritt machte den
        ''' Baum unbedienbar.
        '''
        ''' BEIM LOSLASSEN und nicht bei der Auswahl: Avalonia setzt den Fokus auch beim Loslassen
        ''' der linken Taste noch einmal auf den getroffenen Eintrag (FocusManager, im Tunnel).
        ''' Dieser Handler haengt im Bubble-Weg und laeuft danach. Nur wenn Druecken und Loslassen
        ''' denselben Ordner treffen: ein Ziehen auf einen anderen Ordner ist kein Auswaehlen.</summary>
        Private Sub OnFolderTreePointerReleased(sender As Object, e As PointerReleasedEventArgs)
            Dim pressed = _folderTreeClickNode
            _folderTreeClickNode = Nothing
            If pressed Is Nothing OrElse e.InitialPressMouseButton <> MouseButton.Left Then Return
            If Not Object.ReferenceEquals(GetFolderNodeFromSource(e.Source), pressed) Then Return
            If _folderTreeClickedSelected Then
                Dim ignored = pressed.RefreshChildrenAsync()
            End If
            Me.Focus()
            _folderTreeTarget = pressed
        End Sub

        ''' <summary>Der Ordner, den ENTF und F2 meinen: zuletzt im Baum angeklickt oder dort mit den
        ''' Pfeiltasten gewaehlt. Ein Mausklick gibt die Tasten an die Galerie
        ''' (<see cref="OnFolderTreePointerReleased"/>), am Fokus allein ist er deshalb nicht zu
        ''' erkennen. Jeder andere Klick und jede andere Taste beendet das.</summary>
        Private _folderTreeTarget As FolderNode

        ''' <summary>Gibt den gemeinten Ordner heraus und vergisst ihn: ein zweiter Druck traefe nach dem
        ''' Loeschen sonst den naechsten oder den uebergeordneten. Nur der offene Ordner zaehlt.</summary>
        Private Function TakeFolderTreeTarget(vm As GalleryViewModel) As String
            Dim path = _folderTreeTarget?.FullPath
            _folderTreeTarget = Nothing
            If String.IsNullOrEmpty(path) OrElse vm.IsVirtualFolder Then Return Nothing
            If Not String.Equals(NormalizePath(path), NormalizePath(vm.CurrentFolder), PathIdentity.Comparison) Then Return Nothing
            Return path
        End Function

        Private Sub ForgetFolderTreeTargetOnPointer(sender As Object, e As PointerPressedEventArgs)
            _folderTreeTarget = Nothing
        End Sub

        Private Sub ForgetFolderTreeTargetOnKey(sender As Object, e As KeyEventArgs)
            Select Case e.Key
                Case Key.Delete, Key.F2, Key.LeftShift, Key.RightShift, Key.LeftCtrl, Key.RightCtrl,
                     Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin
                Case Else
                    _folderTreeTarget = Nothing
            End Select
        End Sub

        ''' <summary>Nach einer Pfeiltaste im Baum: gemeint ist der Ordner, der Fokus und Markierung
        ''' traegt. Laeuft nach dem Baum, der dabei weitergeht.</summary>
        Private Sub OnFolderTreeKeyDown(sender As Object, e As KeyEventArgs)
            If e.KeyModifiers <> KeyModifiers.None Then Return
            Select Case e.Key
                Case Key.Up, Key.Down, Key.Left, Key.Right, Key.Home, Key.End, Key.PageUp, Key.PageDown
                    Dim focused = TryCast(TopLevel.GetTopLevel(Me)?.FocusManager?.GetFocusedElement(), TreeViewItem)
                    Dim node = TryCast(focused?.DataContext, FolderNode)
                    If node IsNot Nothing AndAlso Object.ReferenceEquals(TryCast(sender, TreeView)?.SelectedItem, node) Then _folderTreeTarget = node
            End Select
        End Sub

        Private Shared Function IsWithinToggleButton(source As Object) As Boolean
            Dim visual = TryCast(source, Visual)
            While visual IsNot Nothing
                If TypeOf visual Is Primitives.ToggleButton Then Return True
                If TypeOf visual Is TreeViewItem Then Return False
                visual = visual.GetVisualParent()
            End While
            Return False
        End Function

        ' Der ContentControl in MainWindow baut die GalleryView bei jedem Moduswechsel neu auf (z.B.
        ' Galerie -> Einstellungen -> Galerie). Das ViewModel überlebt und kennt den Ordner weiterhin,
        ' die frisch erzeugte TreeView startet aber ohne SelectedItem - ohne dieses Nachziehen bliebe
        ' der aktive Ordner im Baum unmarkiert. Bei aktiver Suchliste (virtueller Ordner) hat die
        ' Auswahl im Ordnerbaum nichts zu suchen.
        Private Sub RestoreFolderTreeSelectionAfterRecreation()
            Dispatcher.UIThread.Post(
                Sub()
                    Dim vm = GetVm()
                    If vm Is Nothing OrElse vm.IsVirtualFolder OrElse vm.SelectedFolderNode Is Nothing Then Return
                    RestoreFolderTreeSelection(Me.FindControl(Of TreeView)("FolderTreeView"), vm)
                End Sub, DispatcherPriority.Background)
        End Sub

        Private Sub RestoreFolderTreeSelection(sender As Object, vm As GalleryViewModel, Optional bringIntoView As Boolean = True)
            Dim tree = TryCast(sender, TreeView)
            If tree Is Nothing OrElse vm.SelectedFolderNode Is Nothing Then Return
            RestoreFolderTreeSelection(tree, vm.SelectedFolderNode, bringIntoView)
        End Sub

        Private Sub RestoreFolderTreeSelection(tree As TreeView, node As FolderNode, Optional bringIntoView As Boolean = True)
            If tree Is Nothing OrElse node Is Nothing Then Return
            _restoringFolderTreeSelection = True
            Try
                tree.SelectedItem = node
            Finally
                _restoringFolderTreeSelection = False
            End Try
            ' NUR beim initialen Anzeigen der (neu aufgebauten) TreeView den aktuellen Ordner in den
            ' sichtbaren Bereich holen - Auto-Scrollen bei normaler Navigation stoerte den Nutzer
            ' (der Baum "zog" jeden angeklickten Ordner in die Mitte). Der Baum selbst scrollt nicht
            ' von sich aus: AutoScrollToSelectedItem ist im XAML abgeschaltet, sonst riss das
            ' Zurueckholen der Markierung nach einem Rechtsklick die Ansicht weg (und ein
            ' nachtraegliches Zurueckstellen des Scroll-Stands flackerte sichtbar).
            If bringIntoView Then BringTreeItemIntoView(tree, node)
        End Sub

        Public Sub OnThumbnailPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim item = GetItemFromSender(sender)
            If item IsNot Nothing Then
                Dim properties = e.GetCurrentPoint(Nothing).Properties
                If properties.IsMiddleButtonPressed Then
                    If item.IsImage Then ShowQuickPreview(item)
                    e.Handled = True
                    Return
                End If
                If Not properties.IsLeftButtonPressed Then Return
                If item.IsParentFolderEntry Then
                    vm.SelectOnly(item)
                    _selectionAnchor = item
                    e.Handled = True
                    Return
                End If
                If Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                   Not PlatformShortcutService.HasSelectionModifier(e.KeyModifiers) AndAlso
                   vm.SelectedItems IsNot Nothing AndAlso
                   vm.SelectedItems.Count > 1 AndAlso
                   vm.SelectedItems.Contains(item) Then
                    _dragStartItem = item
                    _dragStartPoint = e.GetPosition(Me)
                    _dragStartArgs = e
                    Me.Focus()
                    e.Handled = True
                    Return
                End If
                ApplyPointerSelection(vm, item, e.KeyModifiers)
                _dragStartItem = item
                _dragStartPoint = e.GetPosition(Me)
                _dragStartArgs = e
                Me.Focus()
                e.Handled = True
            End If
        End Sub

        ''' <summary>Klick in den LEEREN Bereich der Galerie hebt die Auswahl auf.
        '''
        ''' Läuft in der Blasenphase am ScrollViewer: ein Klick auf eine Kachel wird in
        ''' <see cref="OnThumbnailPointerPressed"/> als behandelt markiert und kommt hier gar nicht
        ''' erst an. Die zweite Prüfung über <see cref="HasImageItemContext"/> ist trotzdem kein
        ''' Zierrat - Teile einer Kachel (Bewertungssterne, Abzeichen) können den Klick zwar
        ''' verarbeiten, ohne ihn als behandelt zu melden, und dann läge die Kachel unter dem Zeiger,
        ''' obwohl das Ereignis durchkommt.
        '''
        ''' Nur die linke Taste: ein Rechtsklick ins Leere öffnet das Kontextmenü des Bereichs und
        ''' darf die Auswahl nicht wegnehmen - sonst zielte "Einfügen" plötzlich ins Nichts.</summary>
        Public Sub OnGalleryAreaPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If e.Handled Then Return
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            If HasImageItemContext(e.Source) Then Return
            If vm.SelectedItems Is Nothing OrElse vm.SelectedItems.Count = 0 Then Return
            vm.ClearSelection()
            _selectionAnchor = Nothing
        End Sub

        ''' <summary>Sichtbarkeit eines benannten Menueeintrags. Wird noch von den Menues des
        ''' LEEREN Bereichs und der Ordner gebraucht - die BILD-Kontextmenues bauen sich dagegen
        ''' als Daten ueber <see cref="ContextMenuBuilder"/> auf und brauchen so etwas nicht mehr.</summary>
        Private Sub SetMenuItemVisible(name As String, visible As Boolean)
            Dim entry = Me.FindControl(Of MenuItem)(name)
            If entry IsNot Nothing Then entry.IsVisible = visible
        End Sub

        Private Function ConsumeSuppressedGalleryContextMenu(e As ContextRequestedEventArgs) As Boolean
            If Not _suppressNextGalleryContextMenu Then Return False
            _suppressNextGalleryContextMenu = False
            If e IsNot Nothing Then e.Handled = True
            Return True
        End Function

        Public Sub OnSelectionBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return
            vm.ToggleSelection(item)
            _selectionAnchor = item
            Me.Focus()
            e.Handled = True
        End Sub

        ''' <summary>Das Abzeichen "Herunterladen" auf der Kachel, nur im Browser gebaut. Es laedt
        ''' wie "Herunterladen" im Kontextmenue (GalleryViewModel.DownloadFromTile): in einer
        ''' Auswahl mehrerer Bilder die ganze Auswahl als ZIP, sonst diese Datei, an einer
        ''' Ordnerkachel immer nur diesen Ordner als ZIP. Die Auswahl bleibt,
        ''' wie sie ist: als Knopf faengt es den Druck selbst ab, die Kachel sieht ihn nicht, auch
        ''' nicht im Zeichentablett-Modus, wo der Klick schon beim Druecken kommt. Der Download
        ''' laeuft ueber einen Verweis der Seite und oeffnet keinen Dialog, das Loslassen kommt also
        ''' wieder an.</summary>
        Public Sub OnBrowserDownloadBadgeClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim item = TryCast(TryCast(sender, Control)?.DataContext, ImageItem)
            GetVm()?.DownloadFromTile(item)
        End Sub

        ''' <summary>Der Hinweis sagt, was der Klick holt: bei einer Auswahl mehrerer Bilder
        ''' "Auswahl herunterladen". Gesetzt beim Betreten, die Auswahl kann sich seit dem Bauen
        ''' der Kachel geaendert haben.</summary>
        Public Sub OnBrowserDownloadBadgePointerEntered(sender As Object, e As PointerEventArgs)
            Dim button = TryCast(sender, Control)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If button Is Nothing OrElse item Is Nothing OrElse vm Is Nothing Then Return
            ToolTip.SetTip(button, If(vm.TileDownloadsSelection(item),
                                      LocalizationService.T("Auswahl herunterladen"),
                                      LocalizationService.T("Herunterladen")))
        End Sub

        ''' <summary>Ein Doppelklick auf das Abzeichen oeffnet das Bild nicht: das Doppeltippen
        ''' kaeme sonst bei der Kachel an (OnThumbnailDoubleTapped).</summary>
        Public Sub OnBrowserDownloadBadgeDoubleTapped(sender As Object, e As TappedEventArgs)
            e.Handled = True
        End Sub

        ''' <summary>Das Abzeichen ist eben gebaut worden (beim ersten Ueberfahren der Kachel). Die
        ''' Masse der Nachbarn stehen erst nach dem naechsten Layout fest.</summary>
        Public Sub OnBrowserDownloadBadgeAttached(sender As Object, e As VisualTreeAttachmentEventArgs)
            Dim badge = TryCast(sender, Button)
            If badge Is Nothing Then Return
            UpdateBrowserDownloadBadge(badge)
            Dispatcher.UIThread.Post(Sub() UpdateBrowserDownloadBadge(badge), DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Die Kachel zeigt ein anderes Element (der Repeater verwendet sie wieder).</summary>
        Public Sub OnBrowserDownloadBadgeDataContextChanged(sender As Object, e As EventArgs)
            Dim badge = TryCast(sender, Button)
            If badge Is Nothing Then Return
            UpdateBrowserDownloadBadge(badge)
            Dispatcher.UIThread.Post(Sub() UpdateBrowserDownloadBadge(badge), DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Hat das Abzeichen "Herunterladen" rechts neben den Knoepfen der Reihe noch Platz,
        ''' bevor rechts oben Stapel oder Auswahlkreis beginnen? Alles in Punkten der Bildflaeche:
        ''' <paramref name="rowLeft"/> ist der linke Rand der Reihe, <paramref name="othersWidth"/> die
        ''' Breite der sichtbaren Knoepfe davor samt ihrer Abstaende, <paramref name="freeRight"/> die
        ''' linke Kante des ersten Aufsatzes rechts oben. Gemessen wird an den TREFFERFLAECHEN: sie
        ''' duerfen sich beruehren, nicht ueberlappen. Sichtbar bleibt dann noch ein Spalt, weil der
        ''' Auswahlkreis 3 Punkte innerhalb seiner Flaeche sitzt. Im kleinsten Kachelmass (180) passt
        ''' die volle Reihe (8 + 4 mal 30 + 3 mal 5 = 143) mit 3 Punkten Luft.</summary>
        Friend Shared Function BrowserDownloadBadgeFits(rowLeft As Double, othersWidth As Double, badgeWidth As Double,
                                                        freeRight As Double) As Boolean
            Return rowLeft + othersWidth + badgeWidth <= freeRight
        End Function

        ''' <summary>Zeigt das Abzeichen "Herunterladen", wenn das Element sich herunterladen laesst
        ''' (ImageItem.IsDownloadable an einer Datei, ImageItem.IsFolderDownloadable an einem Ordner,
        ''' der dann als ZIP geht; nie an einem Serverbild) und die Reihe dann nicht in Stapel oder
        ''' Auswahlkreis hineinlaeuft (<see cref="BrowserDownloadBadgeFits"/>). Bei kleinen Kacheln
        ''' mit allen drei Knoepfen davor faellt es weg; das Kontextmenue bleibt.</summary>
        Private Shared Sub UpdateBrowserDownloadBadge(badge As Button)
            Dim item = TryCast(badge.DataContext, ImageItem)
            If item Is Nothing OrElse Not (item.IsDownloadable OrElse item.IsFolderDownloadable) Then
                badge.IsVisible = False
                Return
            End If
            Dim part = TryCast(badge.Parent, Control)
            Dim row = TryCast(part?.Parent, StackPanel)
            Dim rowHost = TryCast(row?.Parent, Control)
            Dim area = TryCast(rowHost?.Parent, Panel)
            If row Is Nothing OrElse area Is Nothing OrElse area.Bounds.Width <= 0 Then
                badge.IsVisible = True
                Return
            End If
            Dim others As Double = 0
            For Each child In row.Children
                If child Is part OrElse Not child.IsVisible Then Continue For
                others += If(Double.IsNaN(child.Width), child.Bounds.Width, child.Width) + row.Spacing
            Next
            Dim freeRight = area.Bounds.Width
            For Each child In area.Children
                If Not child.IsVisible Then Continue For
                Dim corner As Control = Nothing
                If child.Classes.Contains("selection-badge-hit") Then
                    corner = child
                Else
                    Dim deferred = TryCast(child, DeferredPart)
                    Dim inner = TryCast(deferred?.Child, Button)
                    If inner IsNot Nothing AndAlso inner.IsVisible AndAlso inner.Classes.Contains("stack-badge") Then corner = inner
                End If
                If corner Is Nothing Then Continue For
                Dim origin = corner.TranslatePoint(New Point(0, 0), area)
                If origin.HasValue AndAlso corner.Bounds.Width > 0 Then freeRight = Math.Min(freeRight, origin.Value.X)
            Next
            badge.IsVisible = BrowserDownloadBadgeFits(row.Margin.Left, others, badge.Width, freeRight)
        End Sub

        ''' Der Kreis an der Kopfzeile einer Gruppe. Er wirkt wie der auf der Kachel, nur auf alle
        ''' Bilder der Gruppe zugleich, und laesst eine Auswahl ausserhalb der Gruppe stehen.
        Public Sub OnGroupSelectionBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim header = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse header Is Nothing Then Return
            vm.ToggleGroupSelection(header)
            _selectionAnchor = vm.SelectedItem
            Me.Focus()
            e.Handled = True
        End Sub

        ''' Ein einzelner Klick auf das Play-Badge öffnet das Video direkt im Viewer, statt wie
        ''' bei normalen Kacheln einen Doppelklick zu verlangen - Videos will man in der Regel
        ''' sofort ansehen, nicht erst auswählen.
        Public Sub OnVideoPlayBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return
            vm.SelectOnly(item)
            _selectionAnchor = item
            OpenGalleryItem(item)
            e.Handled = True
        End Sub

        ''' <summary>Der Abspielknopf auf der Kachel eines Bewegtbilds: das Bild geht in den
        ''' Betrachter (nicht in den Editor, auch wenn das die Einstellung fuer Doppelklick ist) und
        ''' spielt dort gleich seinen Film.</summary>
        Public Sub OnMotionPlayBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return
            vm.SelectOnly(item)
            _selectionAnchor = item
            vm.RequestMotionOnOpen(item.FilePath)
            OpenGalleryItemInViewer(item)
            e.Handled = True
        End Sub

        Public Sub OnHoverOpenViewerClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            If item Is Nothing Then Return

            Dim vm = GetVm()
            If vm Is Nothing Then Return
            vm.SelectOnly(item)
            _selectionAnchor = item
            ' Das Auge auf der Kachel heisst „anzeigen" - daneben sitzt der Stift zum Bearbeiten.
            OpenGalleryItemInViewer(item)
            e.Handled = True
        End Sub

        Public Sub OnHoverOpenEditorClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing OrElse Not item.CanEditFile Then Return

            vm.SelectOnly(item)
            _selectionAnchor = item
            vm.OpenSelectedInEditor()
            e.Handled = True
        End Sub

        ''' <summary>Verworfen-Zeichen einer Kachel: hebt das Verwerfen fuer genau dieses Bild auf.
        ''' Die Auswahl bleibt, wie sie ist; das Zeichen steht nur an verworfenen Bildern, der
        ''' Umschalter nimmt also immer zurueck.</summary>
        Public Sub OnRejectBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim item = TryCast(TryCast(sender, Control)?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing OrElse Not item.IsRejected Then Return
            vm.ToggleRejectFor({item})
            e.Handled = True
        End Sub

        ''' <summary>Das Behalten-Zeichen auf der Kachel: ein Klick hebt das Behalten fuer genau
        ''' dieses Bild auf, wie das Verwerfen-Zeichen daneben.</summary>
        Public Sub OnKeepBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim item = TryCast(TryCast(sender, Control)?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing OrElse Not item.IsPicked Then Return
            vm.SetPickStateFor({item}, 0)
            e.Handled = True
        End Sub

        Public Sub OnStackBadgeClick(sender As Object, e As RoutedEventArgs)
            Dim item = TryCast(TryCast(sender, Control)?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return
            vm.OpenOrCloseStack(item)
            e.Handled = True
        End Sub

        Public Sub OnHoverDeleteClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return

            vm.SelectOnly(item)
            _selectionAnchor = item
            vm.DeleteSelectedCommand.Execute(Nothing)
            e.Handled = True
        End Sub

        ''' Farbetikett-Punktreihe unten im Kontextmenü: Tag = Hex-Farbe der Akzentpalette bzw. ""
        ''' (Etikett entfernen). Trifft der Rechtsklick ein markiertes Bild, wendet das ViewModel das
        ''' Etikett auf die ganze Auswahl an. Buttons schließen das Menü nicht automatisch (nur
        ''' MenuItems tun das) - deshalb explizit schließen.</summary>
        Public Sub OnContextSetColorLabel(sender As Object, e As RoutedEventArgs)
            Dim control = TryCast(sender, Control)
            Dim item = TryCast(control?.DataContext, ImageItem)
            Dim vm = GetVm()
            If control Is Nothing OrElse item Is Nothing OrElse vm Is Nothing Then Return
            vm.SetItemColorLabel(item, If(control.Tag, "").ToString())
            control.FindAncestorOfType(Of ContextMenu)()?.Close()
            e.Handled = True
        End Sub

        Public Sub OnHoverSetRatingClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim item = TryCast(button?.DataContext, ImageItem)
            Dim vm = GetVm()
            Dim rating As Integer
            If button Is Nothing OrElse item Is Nothing OrElse vm Is Nothing Then Return
            If Not Integer.TryParse(If(button.Tag, "").ToString(), rating) Then Return

            vm.SetItemRating(item, rating)
            e.Handled = True
        End Sub

        Public Sub OnMetadataBadgePointerEntered(sender As Object, e As PointerEventArgs)
            Dim control = TryCast(sender, Control)
            Dim item = TryCast(control?.DataContext, ImageItem)
            Dim vm = GetVm()
            If item Is Nothing OrElse vm Is Nothing Then Return

            Dim kind = If(control?.Tag, "").ToString()
            item.HoveredMetadataKind = kind
            Select Case kind
                Case "Exif"
                    vm.HoveredMetadataTitle = "EXIF"
                    vm.HoveredMetadataText = item.ExifMetadataSummary
                Case "Iptc"
                    vm.HoveredMetadataTitle = "IPTC"
                    vm.HoveredMetadataText = item.IptcMetadataSummary
                Case "Xmp"
                    vm.HoveredMetadataTitle = "XMP"
                    vm.HoveredMetadataText = item.XmpMetadataSummary
                Case "Icc"
                    vm.HoveredMetadataTitle = "ICC"
                    vm.HoveredMetadataText = item.IccMetadataSummary
                Case Else
                    vm.HoveredMetadataTitle = ""
                    vm.HoveredMetadataText = ""
            End Select
        End Sub

        Public Sub OnMetadataBadgePointerExited(sender As Object, e As PointerEventArgs)
            Dim control = TryCast(sender, Control)
            Dim item = TryCast(control?.DataContext, ImageItem)
            Dim vm = GetVm()
            If item IsNot Nothing Then item.HoveredMetadataKind = ""
            ' In der Fotowand kommt die Angabe der Kachel zurueck, sonst wird die Box geleert.
            vm?.EndMetadataBadgeHover()
        End Sub

        ''' <summary>Die Fotowand hat keinen Beschriftungsstreifen; beim Ueberfahren einer Kachel
        ''' zeigt die Infobox der Badges, was sonst darunter stuende (GalleryViewModel.BeginTileHover).
        ''' In den anderen Ansichten tut das ViewModel hier nichts.</summary>
        Public Sub OnThumbnailPointerEntered(sender As Object, e As PointerEventArgs)
            GetVm()?.BeginTileHover(TryCast(TryCast(sender, Control)?.DataContext, ImageItem))
            ' Die Reihe links oben erscheint erst jetzt; ob "Herunterladen" darin Platz hat, haengt
            ' an der Kachelgroesse, die sich seit dem letzten Mal geaendert haben kann.
            If BrowserBridge.IsActive Then
                Dim card = TryCast(sender, Visual)
                Dim badge = card?.GetVisualDescendants().OfType(Of Button)().
                    FirstOrDefault(Function(b) b.Classes.Contains("browser-download-badge"))
                If badge IsNot Nothing Then UpdateBrowserDownloadBadge(badge)
            End If
        End Sub

        Public Sub OnThumbnailPointerExited(sender As Object, e As PointerEventArgs)
            GetVm()?.EndTileHover(TryCast(TryCast(sender, Control)?.DataContext, ImageItem))
        End Sub

        ''' <summary>Klick auf eine Kachel: SHIFT ersetzt durch den Bereich, STRG (auf macOS CMD)
        ''' schaltet um, beide zusammen legen den Bereich zur Auswahl dazu. Die Regel samt Anker
        ''' steht in <see cref="GalleryViewModel.ApplyClickSelection"/>.</summary>
        Private Sub ApplyPointerSelection(vm As GalleryViewModel, item As ImageItem, modifiers As KeyModifiers)
            If item Is Nothing OrElse item.IsParentFolderEntry Then Return
            _selectionAnchor = vm.ApplyClickSelection(_selectionAnchor, item,
                                                      rangeModifier:=modifiers.HasFlag(KeyModifiers.Shift),
                                                      selectionModifier:=PlatformShortcutService.HasSelectionModifier(modifiers))
        End Sub

        Public Sub OnThumbnailPointerMoved(sender As Object, e As PointerEventArgs)
            ' Kein zweiter Zug, solange die anwendungsinterne Pointer-Geste laeuft.
            If _isDragging Then Return
            If _dragStartItem Is Nothing OrElse Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            Dim delta = e.GetPosition(Me) - _dragStartPoint
            If Math.Abs(delta.X) < 6 AndAlso Math.Abs(delta.Y) < 6 Then Return

            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim dragItem = _dragStartItem
            If dragItem Is Nothing Then Return
            Dim useSelection = vm.SelectedItems IsNot Nothing AndAlso vm.SelectedItems.Contains(dragItem)
            Dim dragItems = If(useSelection,
                               vm.SelectedItems.ToList(),
                               New List(Of ImageItem) From {dragItem})
            _dragStartItem = Nothing

            ' SERVERBILDER ZIEHEN IHREN PSEUDO-PFAD, keine Datei.
            '
            ' Vorher holte diese Stelle für jedes Immich-Asset das ORIGINAL in eine Temp-Datei und
            ' legte deren Pfad in die Ziehlast. Zwei Schäden auf einmal (Nutzerbefund:
            ' "CPU geht hoch, App nicht mehr bedienbar"):
            '
            ' 1. Der Zug begann erst NACH dem Herunterladen. Bei mehreren markierten Bildern zieht
            '    man damit den ganzen Bestand über die Leitung, bevor sich überhaupt etwas bewegt -
            '    und weiß beim Loslassen noch gar nicht, ob das Ziel eine Datei braucht.
            ' 2. Beim Ablegen auf einem Album kam ein DATEIPFAD an, kein Pseudo-Pfad. Der Drop hielt
            '    das für "lokale Datei" und LUD SIE ERNEUT HOCH, statt das vorhandene Asset dem
            '    Album zuzuordnen: aus einem Zuordnen wurde ein Download samt Upload samt Warten auf
            '    das Vorschaubild, je Bild.
            '
            ' Was für ein fremdes Ziel wie Dolphin fehlt, ist die Datei. Dafür gibt es "Exportieren
            ' nach" und Kopieren; ein Zug aus der Galerie meint innerhalb der Anwendung fast immer
            ' die Zuordnung, und dafür ist der Pseudo-Pfad genau das Richtige.
            ' Galerie offline: es gibt keine Datei, die ein Ziel bekommen koennte.
            If dragItems.Any(Function(i) i IsNot Nothing AndAlso i.IsOffline) Then
                vm.StatusText = GalleryViewModel.OfflineReasonText(dragItems)
                Return
            End If
            Dim paths = vm.GetPathsForTransfer(dragItems)
            Dim hatServerbilder = False
            For Each it In dragItems
                If it IsNot Nothing AndAlso it.IsRemoteAsset Then hatServerbilder = True
            Next
            If paths.Count = 0 Then Return

            ' Interne Zuege bleiben im Avalonia-Eingabebaum: das native DnD uebergibt X11 die
            ' Kontrolle ueber den Mauszeiger und zeigt bei internen Zielen trotz erlaubtem Move
            ' gelegentlich den Verbotszeiger. Ein eigener Pointer-Zug behaelt den normalen Cursor;
            ' externe Zuege IN die App laufen weiterhin ueber die nativen Drop-Handler.
            _dragStartItem = Nothing
            _customDragPaths = paths
            _customDropFolder = Nothing
            _customDropNode = Nothing
            _customDragPressArgs = _dragStartArgs
            _dragStartArgs = Nothing
            _customDragHasServerAssets = hatServerbilder
            _customDragOutside = False
            _customInternalDragActive = True
            _isDragging = True
            DragPayloadCache.BeginDrag(paths)
            DragTrace.Begin(If(hatServerbilder, "Server", "lokal"), paths.Count, False)
            e.Pointer.Capture(Me)
            UpdateCustomInternalDropFeedback(e.GetPosition(Me))
            e.Handled = True
            Return

        End Sub

        Public Sub OnItemsSelectionChanged(sender As Object, e As SelectionChangedEventArgs)
            ' Absichtlich leer: die Auswahl entsteht ueber Klicks auf die Kacheln und ueber die
            ' Auswahl-Abzeichen, nicht ueber dieses Ereignis der Liste.
        End Sub

        ''' <summary>Die Schnellvorschau liegt in <see cref="QuickPreviewController"/> - derselbe Weg
        ''' wie am Filmstreifen, samt Serverbild, ueberholtem Decode und Freigabe der Bitmap.</summary>
        Private ReadOnly _quickPreview As New QuickPreviewController()

        Private Sub ShowQuickPreview(item As ImageItem)
            Dim overlay = Me.FindControl(Of Panel)("PreviewOverlay")
            Dim img = Me.FindControl(Of Avalonia.Controls.Image)("PreviewImage")
            If overlay Is Nothing OrElse img Is Nothing Then Return
            _quickPreview.Show(overlay, img, item)
            Me.Focus()
        End Sub

        Private Sub HideQuickPreview()
            _quickPreview.Hide(Me.FindControl(Of Panel)("PreviewOverlay"),
                               Me.FindControl(Of Avalonia.Controls.Image)("PreviewImage"))
        End Sub

        Public Sub OnCustomInternalPointerMoved(sender As Object, e As PointerEventArgs)
            If Not _customInternalDragActive Then Return
            ' Ohne gedrückte Taste gibt es keinen Zug mehr: das Loslassen ist woanders
            ' angekommen (Fensterwechsel, Dialog). Bliebe der Zug stehen, legte der nächste
            ' gewöhnliche Klick auf eine Ordnerkachel die alte Auswahl dort ab.
            If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                CancelCustomInternalDrag(e.Pointer)
                Return
            End If
            ' Ausserhalb des Fensters gibt es keine eigenen Ziele mehr. Dort uebernimmt ein
            ' nativer Zug mit der Dateiliste, damit ein Dateimanager oder ein anderes Programm die
            ' Bilder annehmen kann. Innerhalb des Fensters bleibt alles beim eigenen Zug.
            _customDragOutside = IsOutsideWindow(e)
            If _customDragOutside AndAlso Not _customDragHasServerAssets Then
                UpdateCustomInternalDropFeedback(e.GetPosition(Me))
                HandOverToNativeDrag()
                e.Handled = True
                Return
            End If
            UpdateCustomInternalDropFeedback(e.GetPosition(Me))
            e.Handled = True
        End Sub

        Private Function IsOutsideWindow(e As PointerEventArgs) As Boolean
            Dim top = TopLevel.GetTopLevel(Me)
            If top Is Nothing Then Return False
            Dim p = e.GetPosition(top)
            Return p.X < 0 OrElse p.Y < 0 OrElse p.X >= top.Bounds.Width OrElse p.Y >= top.Bounds.Height
        End Function

        ''' <summary>Übergibt den eigenen Zug an einen nativen, sobald der Zeiger das Fenster verlässt.
        ''' Die Ziehlast ist dieselbe wie früher beim nativen Zug aus der Galerie: die Dateien für
        ''' fremde Ziele und das eigene Pfadformat für den Fall, dass der Zug zurückkommt; dann laufen
        ''' die nativen Ablegewege der Galerie. Serverbilder werden nicht übergeben, es gibt keine
        ''' Datei, die ein fremdes Programm bekommen könnte.
        ''' Unter X11 braucht der native Zug nur das Fenster aus dem Druck-Ereignis und übernimmt den
        ''' Zeigergriff, der seit dem Druck besteht; er lässt sich deshalb mitten in der Geste
        ''' beginnen, solange die Taste noch unten ist.</summary>
        Private Async Sub HandOverToNativeDrag()
            If _externalHandoverPending Then Return
            Dim pressedArgs = _customDragPressArgs
            Dim paths = If(_customDragPaths, New List(Of String)()).ToList()
            Dim storageProvider = TopLevel.GetTopLevel(Me)?.StorageProvider
            If pressedArgs Is Nothing OrElse paths.Count = 0 OrElse storageProvider Is Nothing Then Return
            _externalHandoverPending = True
            Try
                Dim data = Await ClipboardPathService.BuildFileTransferAsync(storageProvider, paths,
                    Sub(firstItem) firstItem.Set(FerrumPixPathsFormat, String.Join(ControlChars.Lf, paths)))
                If data Is Nothing OrElse data.Items.Count = 0 Then Return
                ' Während die Dateiliste entstand, kann der Zug geendet haben oder der Zeiger ins
                ' Fenster zurückgekehrt sein. Dann bleibt es beim eigenen Zug; das nächste Verlassen
                ' versucht es erneut.
                If Not _customInternalDragActive OrElse Not _customDragOutside OrElse
                   Not _isAttached OrElse TopLevel.GetTopLevel(Me) Is Nothing Then
                    DirectCast(data, IDisposable).Dispose()
                    Return
                End If

                Await FinishCustomInternalDragAsync(pressedArgs.Pointer, drop:=False)
                ' Wie früher beim nativen Zug: die Quelle ist die Galerie selbst, denn das
                ' angeklickte Vorschaubild kann inzwischen virtualisiert sein.
                pressedArgs.Source = Me
                _isDragging = True
                DragPayloadCache.BeginDrag(paths)
                DragTrace.Begin("lokal, aus dem Fenster", paths.Count, True)
                Try
                    Await DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Move Or DragDropEffects.Copy)
                Catch ex As ArgumentOutOfRangeException When String.Equals(ex.ParamName, "triggerEvent", StringComparison.Ordinal)
                    DiagnosticLogService.LogException("Gallery.DragDrop.InvalidSource", ex)
                Finally
                    DragTrace.Finish("Geste beendet")
                    DragPayloadCache.EndDrag()
                    _isDragging = False
                End Try
            Catch ex As Exception
                ' Async Sub: eine Ausnahme beendete sonst die Anwendung.
                DiagnosticLogService.LogException("Gallery.DragDrop.Handover", ex)
            Finally
                _externalHandoverPending = False
            End Try
        End Sub

        Private Sub OnCustomInternalDragKeyDown(sender As Object, e As KeyEventArgs)
            If Not _customInternalDragActive OrElse e.Key <> Key.Escape Then Return
            CancelCustomInternalDrag(Nothing)
            e.Handled = True
        End Sub

        ''' <summary>Verliert die Galerie den Zeigergriff, ist der Zug vorbei, ohne abzulegen.
        ''' Das eigene Freigeben in FinishCustomInternalDragAsync landet ebenfalls hier, dann ist
        ''' der Zug aber schon beendet.</summary>
        Private Sub OnCustomInternalPointerCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            If Not _customInternalDragActive Then Return
            CancelCustomInternalDrag(Nothing)
        End Sub

        Private Sub CancelCustomInternalDrag(pointer As IPointer)
            ' Ohne Ablegen wartet FinishCustomInternalDragAsync auf nichts und endet synchron.
            Dim ignored = FinishCustomInternalDragAsync(pointer, drop:=False)
        End Sub

        Private Sub UpdateCustomInternalDropFeedback(point As Avalonia.Point)
            Dim canvas = Me.FindControl(Of Canvas)("InternalDropFeedbackCanvas")
            Dim badge = Me.FindControl(Of Border)("InternalDropFeedbackBadge")
            If canvas Is Nothing OrElse badge Is Nothing Then Return
            If Not Object.ReferenceEquals(_internalDropFeedbackCanvas, canvas) Then
                _internalDropFeedbackCanvas = canvas
                _internalDropFeedbackBadge = badge
            End If

            _customDropFolder = Nothing
            _customDropNode = Nothing
            Dim hit = TryCast(Me.InputHitTest(point), Control)
            Dim current = hit
            Dim visited As New HashSet(Of Control)()
            Dim folder As String = Nothing
            Dim node As VirtualNavigationNode = Nothing
            Dim row As Control = Nothing
            Dim card As Border = Nothing
            Dim depth = 0
            While current IsNot Nothing AndAlso visited.Add(current)
                depth += 1
                If depth > 64 Then Exit While
                If row Is Nothing AndAlso TypeOf current Is TreeViewItem Then row = current
                Dim folderNode = TryCast(current.DataContext, FolderNode)
                If folder Is Nothing AndAlso Not String.IsNullOrEmpty(folderNode?.FullPath) Then folder = folderNode.FullPath

                Dim imageItem = TryCast(current.DataContext, ImageItem)
                If imageItem IsNot Nothing AndAlso imageItem.IsFolder Then
                    If folder Is Nothing Then folder = imageItem.FilePath
                    If card Is Nothing AndAlso TypeOf current Is Border AndAlso current.Classes.Contains("thumb-card") Then
                        card = TryCast(current, Border)
                    End If
                End If

                Dim virtualNode = TryCast(current.DataContext, VirtualNavigationNode)
                If node Is Nothing AndAlso virtualNode IsNot Nothing AndAlso Not virtualNode.IsTrashNode AndAlso
                   (virtualNode.IsImmichNode OrElse virtualNode.IsNextcloudNode) Then
                    node = virtualNode
                End If
                current = NextDropParent(current, visited)
            End While

            Dim paths = If(_customDragPaths, New List(Of String)())
            If folder IsNot Nothing AndAlso paths.Count > 0 Then
                If PayloadHasServerAsset((paths, True)) Then
                    If GetVm()?.CanPasteIntoFolder(folder) Then
                        _customDropFolder = folder
                    End If
                ElseIf GetVm()?.CanMovePathsToFolder(paths, folder) Then
                    _customDropFolder = folder
                End If
            End If
            If _customDropFolder Is Nothing AndAlso node IsNot Nothing Then _customDropNode = node

            Dim allowed = _customDropFolder IsNot Nothing OrElse _customDropNode IsNot Nothing
            Dim targetRow = If(allowed AndAlso _customDropNode IsNot Nothing, row,
                               If(allowed AndAlso _customDropFolder IsNot Nothing AndAlso row IsNot Nothing, row, Nothing))
            If Not Object.ReferenceEquals(_dropHighlightRow, targetRow) Then
                _dropHighlightRow?.Classes.Remove("drop-target")
                _dropHighlightRow = targetRow
                _dropHighlightRow?.Classes.Add("drop-target")
            End If
            SetDropHighlightCard(If(allowed AndAlso _customDropFolder IsNot Nothing, card, Nothing), allowed)

            If Not allowed Then
                canvas.IsVisible = False
                Return
            End If
            Dim maxLeft = Math.Max(4, canvas.Bounds.Width - badge.Width - 4)
            Dim maxTop = Math.Max(4, canvas.Bounds.Height - badge.Height - 4)
            Canvas.SetLeft(badge, Math.Min(Math.Max(4, point.X + 18), maxLeft))
            Canvas.SetTop(badge, Math.Min(Math.Max(4, point.Y + 18), maxTop))
            canvas.IsVisible = True
        End Sub

        Private Async Function FinishCustomInternalDragAsync(pointer As IPointer,
                                                              Optional drop As Boolean = True) As Task
            If Not _customInternalDragActive Then Return
            Dim targetFolder = _customDropFolder
            Dim targetNode = _customDropNode
            Dim paths = If(_customDragPaths, New List(Of String)()).ToList()
            _customInternalDragActive = False
            _customDragPaths = Nothing
            _customDropFolder = Nothing
            _customDropNode = Nothing
            _isDragging = False
            pointer?.Capture(Nothing)
            DragTrace.Finish(If(drop, "interner Drop", "Geste abgebrochen"))
            DragPayloadCache.EndDrag()
            ClearDropHighlight()
            If Not drop OrElse paths.Count = 0 Then Return

            If targetFolder IsNot Nothing Then
                Await ApplyDropAsync((paths, True), targetFolder)
            ElseIf targetNode IsNot Nothing Then
                Await ApplyInternalVirtualDropAsync(targetNode, paths)
            End If
        End Function

        Private Async Function ApplyInternalVirtualDropAsync(node As VirtualNavigationNode,
                                                              paths As List(Of String)) As Task
            Dim vm = GetVm()
            If vm Is Nothing OrElse node Is Nothing OrElse node.IsTrashNode Then Return
            Dim remotePaths = paths.Where(Function(path) If(node.IsImmichNode,
                ImmichService.IsImmichPseudoPath(path),
                node.IsNextcloudNode AndAlso NextcloudService.IsNextcloudPseudoPath(path))).ToList()
            If remotePaths.Count > 0 Then Await vm.AddRemotePathsToAlbumAsync(node, remotePaths)

            Dim localPaths = paths.Where(Function(path) Not ImmichService.IsImmichPseudoPath(path) AndAlso
                                                               Not NextcloudService.IsNextcloudPseudoPath(path) AndAlso
                                                               IO.File.Exists(path)).ToList()
            If localPaths.Count = 0 Then Return
            If node.IsImmichNode Then
                vm.UploadToImmich(node, localPaths)
            ElseIf node.IsNextcloudNode Then
                vm.UploadToNextcloud(node, localPaths)
            End If
        End Function

        Public Async Sub OnGlobalPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If _customInternalDragActive AndAlso e.InitialPressMouseButton = MouseButton.Left Then
                e.Handled = True
                ' Async Sub: eine Ausnahme aus Verschieben, Zuordnen oder Hochladen beendete
                ' sonst die Anwendung. Derselbe Fang wie beim nativen Ablegen in OnItemDrop.
                Try
                    Await FinishCustomInternalDragAsync(e.Pointer)
                Catch ex As Exception
                    DiagnosticLogService.LogException("GalleryView.InternalDrop", ex)
                End Try
                Return
            End If
            If e.InitialPressMouseButton = MouseButton.Middle Then HideQuickPreview()
        End Sub

        Public Sub OnThumbnailDoubleTapped(sender As Object, e As TappedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim item = GetItemFromSender(sender)
            If item IsNot Nothing Then
                vm.SelectedItem = item
                _selectionAnchor = item
                ' Im Streifen unter der Karte blaettert der Betrachter durch das Haeufchen.
                If IsInMapStrip(sender) Then
                    vm.OpenMapItem(item)
                Else
                    OpenGalleryItem(item)
                End If
            End If
        End Sub

        Public Sub OnContextOpen(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not IsSingleGallerySelection(vm) Then Return
            Dim item = GetItemFromSender(sender)
            ' „Anzeigen" im Kontext- und Fussmenue, daneben steht „Bearbeiten".
            OpenGalleryItemInViewer(If(item, vm.SelectedItem))
        End Sub

        ''' <summary>Zwei markierte Bilder nebeneinander im Betrachter oeffnen. Genau ZWEI - bei einem
        ''' gibt es nichts zu vergleichen, bei mehr waere die Buehne nicht mehr lesbar.</summary>
        Public Sub OnContextCompare(sender As Object, e As RoutedEventArgs)
            GetVm()?.CompareSelectedInViewer()
        End Sub

        Public Sub OnContextEdit(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not IsSingleGallerySelection(vm) Then Return
            vm.OpenSelectedInEditor()
        End Sub

        ''' <summary>Ohne Auswahl meint beides den OFFENEN ORDNER - so bietet der Bauplan die
        ''' Eintraege auch an. Mit Auswahl geht es beim Pfad um alle markierten Elemente
        ''' (GalleryViewModel.SelectedPathsText), beim Dateimanager um das eine.</summary>
        Public Async Sub OnContextCopyPath(sender As Object, e As RoutedEventArgs)
            ' Eine Ausnahme in einem Async Sub landet sonst beim Dispatcher und beendet den Prozess.
            ' Der Kopierhelfer faengt zwar selbst, alles davor lief aber ungeschuetzt.
            Try
                Dim vm = GetVm()
                If vm Is Nothing Then Return
                If vm.SelectedItems IsNot Nothing AndAlso vm.SelectedItems.Count > 0 Then
                    Await CopyTextToClipboardAsync(vm.SelectedPathsText(), "GalleryView.OnContextCopyPath")
                    Return
                End If
                If String.IsNullOrEmpty(vm.CurrentFolder) Then Return
                Await CopyTextToClipboardAsync(vm.CurrentFolder, "GalleryView.OnContextCopyPath")
            Catch ex As Exception
                DiagnosticLogService.LogException("GalleryView.OnContextCopyPath", ex)
            End Try
        End Sub

        Public Sub OnContextReveal(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Der Befehl faellt selbst auf den offenen Ordner zurueck, wenn nichts markiert ist.
            If vm.SelectedItems IsNot Nothing AndAlso vm.SelectedItems.Count > 1 Then Return
            vm.OpenFileManagerCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextDelete(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            vm?.DeleteSelectedCommand.Execute(Nothing)
        End Sub

        ''' Ein einziger Menüpunkt für Einzel- UND Mehrfachauswahl - RenameSelectedCommand
        ''' entscheidet selbst anhand von SelectedItems.Count, ob Einzel- oder Stapel-Umbenennen
        ''' greift. Ist das rechtsgeklickte Item bereits Teil der aktuellen Mehrfachauswahl, bleibt
        ''' diese erhalten, statt sie auf das einzelne Item zurückzusetzen.
        Public Sub OnContextRename(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim item = GetItemFromSender(sender)
            If item IsNot Nothing AndAlso (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm.RenameSelectedCommand.Execute(Nothing)
        End Sub

        Public Async Sub OnContextCopy(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            If vm Is Nothing Then Return

            ' Das dynamische Menü merkt beim Öffnen bereits präzise, welche Kachel bzw. Zeile es
            ' meint. Der Aufruf aus seinem Command hat keinen Sender; die globale Auswahl hier
            ' nochmals auszulesen konnte deshalb leer oder inzwischen eine andere sein.
            Dim paths = vm.GetPathsForTransfer(vm.ContextItems).
                Where(Function(p) vm.CanCopyPath(p)).
                Distinct(PathIdentity.Comparer).
                ToList()
            If paths.Count = 0 Then Return

            vm.StoreClipboardPaths(paths, cut:=False)
            Try
                Dim owner = TopLevel.GetTopLevel(Me)
                Await ClipboardPathService.CopyPathsAsync(owner?.Clipboard, owner?.StorageProvider, paths, cut:=False)
            Catch ex As Exception
                DiagnosticLogService.LogException("GalleryView.OnContextCopy", ex)
            End Try
        End Sub

        Public Sub OnContextCut(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            CopySelectionToClipboard(True)
        End Sub

        Public Async Sub OnContextPaste(sender As Object, e As RoutedEventArgs)
            Try
                Dim item = GetItemFromSender(sender)
                Dim targetFolder = If(item IsNot Nothing AndAlso item.IsFolder, item.FilePath, GetVm()?.CurrentFolder)
                Await PasteClipboardIntoFolder(targetFolder)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnContextPaste", ex)
            End Try
        End Sub

        Public Sub OnContextDuplicate(sender As Object, e As RoutedEventArgs)
            GetVm()?.DuplicateSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextApplyFilter(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.ApplyFilterSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextBatchConvert(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.BatchConvertSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextExportTo(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.ExportSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextResize(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.ResizeSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextApplyWatermark(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.ApplyWatermarkSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextRemoveMetadata(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.RemoveMetadataSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextPrint(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.PrintSelectedCommand.Execute(Nothing)
        End Sub

        Public Sub OnContextCreateCollage(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.OpenCollageDialog()
        End Sub

        Public Sub OnContextMergeToHdr(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.OpenHdrMergeView()
        End Sub

        Public Sub OnContextMergeToFocusStack(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.OpenFocusStackView()
        End Sub

        Public Sub OnContextMergeToPanorama(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.OpenPanoramaView()
        End Sub

        Public Sub OnContextOpenInMerge(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.OpenInMergeView()
        End Sub

        Public Sub OnContextMergeSeries(sender As Object, e As RoutedEventArgs)
            Dim item = GetItemFromSender(sender)
            Dim vm = GetVm()
            If item IsNot Nothing AndAlso vm IsNot Nothing AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(item)) Then
                vm.SelectOnly(item)
                _selectionAnchor = item
            End If
            vm?.OpenMergeSeriesDialog()
        End Sub

        Public Sub OnGalleryAreaCreateFolder(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            vm.CreateFolderIn(vm.CurrentFolder)
        End Sub

        Public Async Sub OnGalleryAreaPaste(sender As Object, e As RoutedEventArgs)
            Try
                Await PasteClipboardIntoFolder(GetVm()?.CurrentFolder)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnGalleryAreaPaste", ex)
            End Try
        End Sub

        Public Sub OnFolderTreeContextRequested(sender As Object, e As ContextRequestedEventArgs)
            Dim vm = GetVm()
            Dim tree = TryCast(sender, TreeView)
            If vm Is Nothing OrElse tree Is Nothing Then Return
            Dim contextNode = If(_folderTreeContextNode, TryCast(tree.SelectedItem, FolderNode))
            _folderTreeContextNode = contextNode
            _suppressFolderTreeSelectionChange = False
            Dim path = contextNode?.FullPath
            ' Nur im Katalog (Laufwerk nicht erreichbar, Ordner nicht mehr vorhanden): der Grund
            ' oben, darunter das Entfernen aus dem Katalog. Die Dateiarbeit darunter faellt weg; bei
            ' einem fehlenden Laufwerk blickt FileOperationPolicy gar nicht erst auf die Platte, und
            ' einen Ordner, den es nicht mehr gibt, kann niemand kopieren.
            ' Einen Ordner, den es nicht mehr gibt, kann man nur noch aus dem Katalog nehmen: dort
            ' steht allein dieser Eintrag, ohne Grundzeile und ohne Favorit, Pfad oder Aktualisieren.
            ' Ein nicht erreichbares Laufwerk kann wiederkommen; dort bleiben Grund, Favorit, Pfad
            ' und Aktualisieren.
            Dim state = FolderListing.StateOf(path)
            Dim catalogOnly = state = FolderState.Unreachable OrElse state = FolderState.Missing
            Dim missing = state = FolderState.Missing
            SetMenuItemVisible("FolderTreeOfflineInfoMenuItem", state = FolderState.Unreachable)
            SetMenuItemVisible("FolderTreeRemoveFromCatalogMenuItem", catalogOnly)
            SetMenuItemVisible("FolderTreeAddFavoriteMenuItem", Not missing)
            SetMenuItemVisible("FolderTreeCopyPathMenuItem", Not missing)
            SetMenuItemVisible("FolderTreeRefreshMenuItem", Not missing)
            SetMenuItemVisible("FolderTreeCreateFolderMenuItem", Not catalogOnly AndAlso vm.CanPasteIntoFolder(path))
            SetMenuItemVisible("FolderTreeRenameMenuItem", Not catalogOnly AndAlso vm.CanRenamePath(path))
            SetMenuItemVisible("FolderTreeCopyMenuItem", Not catalogOnly AndAlso vm.CanCopyPath(path))
            SetMenuItemVisible("FolderTreeDownloadMenuItem", Not catalogOnly AndAlso BrowserBridge.IsActive AndAlso BrowserBridge.CanDownloadFolder(path))
            SetMenuItemVisible("FolderTreeCutMenuItem", Not catalogOnly AndAlso vm.CanCutPath(path))
            SetMenuItemVisible("FolderTreePasteMenuItem", Not catalogOnly AndAlso vm.CanPasteIntoFolder(path))
            SetMenuItemVisible("FolderTreeDeleteMenuItem", Not catalogOnly AndAlso vm.CanDeletePath(path))
            TidyMenuSeparators(tree.ContextMenu)
        End Sub

        ''' <summary>Trenner am Anfang, am Ende und doppelte ausblenden, nachdem Eintraege
        ''' ausgeblendet wurden. Bei "Root" fallen fast alle Eintraege weg, und uebrig blieben
        ''' zwei Trenner hintereinander und einer am Ende (Nutzerbefund). Dieselbe Regel wie
        ''' ContextMenuBuilder.TidySeparators fuer die aus Daten gebauten Menues, nur hier ueber
        ''' die Sichtbarkeit, weil die Eintraege fest im XAML stehen.</summary>
        Private Shared Sub TidyMenuSeparators(menu As ContextMenu)
            If menu Is Nothing Then Return
            Dim entries = menu.Items.OfType(Of Control)().ToList()
            Dim seenEntry = False
            Dim pending As Separator = Nothing
            For Each entry In entries
                Dim divider = TryCast(entry, Separator)
                If divider IsNot Nothing Then
                    divider.IsVisible = False
                    ' Ein Trenner zaehlt nur zwischen zwei sichtbaren Eintraegen; welcher von
                    ' mehreren aufeinanderfolgenden es wird, ist gleich.
                    If seenEntry AndAlso pending Is Nothing Then pending = divider
                ElseIf TypeOf entry Is MenuItem AndAlso entry.IsVisible Then
                    If pending IsNot Nothing Then pending.IsVisible = True
                    pending = Nothing
                    seenEntry = True
                End If
            Next
        End Sub

        ' ── Favoriten ────────────────────────────────────────────────────────────

        ''' <summary>"Als Favorit" im Ordnerbaum - nimmt den Knoten unter dem Rechtsklick
        ''' (GetFolderTreeContextNode faellt auf den markierten Ordner zurueck).</summary>
        Public Sub OnAddFolderFavoriteClick(sender As Object, e As RoutedEventArgs)
            Dim node = GetFolderTreeContextNode()
            If node Is Nothing Then Return
            GetVm()?.AddFolderFavorite(node.FullPath)
        End Sub

        ''' <summary>Ordnerpfad eines Ordner-Favoriten aus dem angeklickten Menuepunkt.</summary>
        Private Function GetFavoriteFolderPath(sender As Object) As String
            Dim node = GetVirtualNodeFromSender(sender)
            If node Is Nothing OrElse Not node.IsFolderFavorite Then Return Nothing
            Dim path = node.RootFolder
            Return If(String.IsNullOrWhiteSpace(path), Nothing, path)
        End Function

        ''' <summary>Aendert NUR den Namen, unter dem der Favorit in der Liste steht. Der Ordner, das
        ''' Album oder die Suche dahinter bleiben, wie sie sind.</summary>
        Public Sub OnRenameFavoriteClick(sender As Object, e As RoutedEventArgs)
            Dim node = GetVirtualNodeFromSender(sender)
            If node Is Nothing Then Return
            GetVm()?.RenameFavorite(node)
        End Sub

        ''' <summary>Einfuegen in den Ordner eines Favoriten. Bleibt im Menue, weil es nur hinzufuegt;
        ''' was den Ordner selbst veraendert, steht dort nicht mehr (siehe GalleryView.axaml).</summary>
        Public Async Sub OnFavoritePasteFolderClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim path = GetFavoriteFolderPath(sender)
                If path Is Nothing Then Return
                Await PasteClipboardIntoFolder(path)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnFavoritePasteFolderClick", ex)
            End Try
        End Sub

        Public Async Sub OnFavoriteCopyFolderPathClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim path = GetFavoriteFolderPath(sender)
                If path Is Nothing Then Return
                Await CopyTextToClipboardAsync(path, "GalleryView.OnFavoriteCopyFolderPathClick")
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnFavoriteCopyFolderPathClick", ex)
            End Try
        End Sub

        ''' <summary>"Als Favorit" im Immich- oder Suchbaum.</summary>
        Public Sub OnAddNodeFavoriteClick(sender As Object, e As RoutedEventArgs)
            Dim node = GetVirtualNodeFromSender(sender)
            If node Is Nothing Then Return
            GetVm()?.AddNodeFavorite(node)
        End Sub

        Public Sub OnRemoveFavoriteClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim node = GetVirtualNodeFromSender(sender)
            If node Is Nothing Then Return
            GetVm()?.RemoveFavorite(node)
        End Sub


        Private Function GetFolderTreeContextNode() As FolderNode
            Return If(_folderTreeContextNode, GetVm()?.SelectedFolderNode)
        End Function



        ''' <summary>Neues Bild und Vollbild. Bewusst ueber Click und nicht ueber eine Bindung:
        ''' alle uebrigen Eintraege dieses Menues arbeiten so, und im Popup ist nicht garantiert,
        ''' dass der DataContext ankommt - ein leeres Kommando faerbt den Eintrag stumm grau.</summary>
        Private Sub OnContextNewDocument(sender As Object, e As RoutedEventArgs)
            GetVm()?.NewDocumentCommand.Execute(Nothing)
        End Sub

        Private Sub OnContextToggleFullscreen(sender As Object, e As RoutedEventArgs)
            GetVm()?.ToggleFullscreenCommand.Execute(Nothing)
        End Sub

        ''' <summary>Das Kommando-Buendel fuer das Kontextmenue. Es entsteht HIER und nicht im
        ''' ViewModel, weil ein grosser Teil der Galerie-Aktionen an der View haengt: Zwischenablage,
        ''' Ordner anlegen, Vergleichen und das Farbetikett arbeiten mit dem Fensterrahmen.
        '''
        ''' Die vorhandenen Behandler werden dabei WIEDERVERWENDET statt nachgebaut - sie sind
        ''' erprobt, und zwei Umsetzungen derselben Aktion liefen hier schon einmal auseinander.</summary>
        Private Function BuildContextCommands() As MenuCommands
            Dim vm = GetVm()
            If vm Is Nothing Then Return Nothing
            Return New MenuCommands With {
                .NewImage = vm.NewDocumentCommand,
                .Fullscreen = vm.ToggleFullscreenCommand,
                .ShowImage = New DelegateCommand(Sub() OnContextOpen(Nothing, Nothing)),
                .Adjust = New DelegateCommand(Sub() OnContextEdit(Nothing, Nothing)),
                .Compare = New DelegateCommand(Sub() OnContextCompare(Nothing, Nothing)),
                .NewFolder = New DelegateCommand(Sub() OnGalleryAreaCreateFolder(Nothing, Nothing)),
                .Rename = vm.RenameSelectedCommand,
                .Copy = New DelegateCommand(Sub() OnContextCopy(Nothing, Nothing)),
                .Cut = New DelegateCommand(Sub() OnContextCut(Nothing, Nothing)),
                .Paste = New DelegateCommand(Sub() OnContextPaste(Nothing, Nothing)),
                .Duplicate = vm.DuplicateSelectedCommand,
                .ResizeImage = vm.ResizeSelectedCommand,
                .ApplyWatermark = vm.ApplyWatermarkSelectedCommand,
                .ManageWatermarks = vm.ManageWatermarksCommand,
                .ApplyFilter = vm.ApplyFilterSelectedCommand,
                .CopyAdjustments = vm.CopyAdjustmentsCommand,
                .PasteAdjustments = vm.PasteAdjustmentsCommand,
                .PasteAdjustmentsWithChoice = vm.PasteAdjustmentsWithChoiceCommand,
                .NewVariant = vm.NewVariantCommand,
                .NewVariantFromStartValues = vm.NewVariantFromStartValuesCommand,
                .RenameVariant = vm.RenameVariantCommand,
                .DeleteVariant = vm.DeleteVariantCommand,
                .ConvertTo = vm.BatchConvertSelectedCommand,
                .ExportTo = vm.ExportSelectedCommand,
                .RemoveMetadata = vm.RemoveMetadataSelectedCommand,
                .CreateCollage = New DelegateCommand(Sub() OnContextCreateCollage(Nothing, Nothing)),
                .MergeToHdr = New DelegateCommand(Sub() OnContextMergeToHdr(Nothing, Nothing)),
                .MergeToFocusStack = New DelegateCommand(Sub() OnContextMergeToFocusStack(Nothing, Nothing)),
                .MergeToPanorama = New DelegateCommand(Sub() OnContextMergeToPanorama(Nothing, Nothing)),
                .MergeSeries = New DelegateCommand(Sub() OnContextMergeSeries(Nothing, Nothing)),
                .OpenInMerge = New DelegateCommand(Sub() OnContextOpenInMerge(Nothing, Nothing)),
                .Print = vm.PrintSelectedCommand,
                .ReanalyzeAiTags = vm.ReanalyzeAiTagsCommand,
                .RemoveAiTags = vm.RemoveAiTagsCommand,
                .ScanFaces = vm.ScanFacesCommand,
                .RemoveFaces = vm.RemoveFacesCommand,
                .Favorite = vm.ToggleSelectedFavoriteCommand,
                .Rating = vm.SetSelectedRatingCommand,
                .ColorLabel = New DelegateCommand(Sub(color) ApplyColorLabel(vm, color)),
                .CopyPlace = vm.CopyPlaceCommand,
                .OpenPlaceInOsm = vm.OpenPlaceInOsmCommand,
                .PastePlace = vm.PastePlaceCommand,
                .SetPlace = vm.SetPlaceCommand,
                .SetPlaceFromTrack = vm.SetPlaceFromTrackCommand,
                .RemovePlace = vm.RemovePlaceCommand,
                .SetCopyright = vm.SetCopyrightCommand,
                .SetCaptureDate = vm.SetCaptureDateCommand,
                .SetDescription = vm.SetDescriptionCommand,
                .ImportMetadataToCatalog = vm.ImportMetadataToCatalogCommand,
                .WriteCatalogToFiles = vm.WriteCatalogToFilesCommand,
                .WriteKeywordsToFiles = vm.WriteKeywordsToFilesCommand,
                .WriteAiTagsToFiles = vm.WriteAiTagsToFilesCommand,
                .CompareMetadata = vm.CompareMetadataCommand,
                .CopyPath = New DelegateCommand(Sub() OnContextCopyPath(Nothing, Nothing)),
                .ShowInFileManager = vm.OpenFileManagerCommand,
                .Download = MenuCommands.BrowserDownload(Function() vm.GetPathsForTransfer(vm.ContextItems), AddressOf vm.DownloadContextFolder),
                .ShareLink = vm.BrowserShareLinkCommand(),
                .OpenWith = vm.OpenWithCommand,
                .OpenWithPrograms = Services.OpenWithService.ConfiguredPrograms(),
                .Delete = vm.DeleteSelectedCommand,
                .RestoreFromTrash = New DelegateCommand(Sub()
                                                            Dim ignored = vm.RestoreSelectedFromTrashAsync()
                                                        End Sub),
                .RemoveFolderFromCatalog = New DelegateCommand(Sub()
                                                                   Dim folders = If(vm.ContextItems, New List(Of ImageItem)()).
                                                                       Where(Function(i) i IsNot Nothing AndAlso i.IsFolder AndAlso i.IsOffline AndAlso Not i.IsParentFolderEntry).
                                                                       Select(Function(i) i.FilePath).ToList()
                                                                   Dim ignored = vm.ConfirmRemoveFoldersFromCatalogAsync(folders)
                                                               End Sub),
                .PickState = New DelegateCommand(Sub(p) vm.SetPickStateFor(vm.ContextItems, MenuCommands.PickStateFrom(p))),
                .RejectRestOfStack = New DelegateCommand(Sub() vm.RejectRestOfStack(vm.ContextItems?.FirstOrDefault())),
                .UndoMarks = If(vm.CanUndoMarks, vm.UndoMarksCommand, Nothing),
                .ToggleStack = New DelegateCommand(Sub() vm.OpenOrCloseStack(vm.ContextItems?.FirstOrDefault()))}
        End Function

        ''' <summary>Farbetikett aus dem Kontextmenue setzen.
        '''
        ''' NUR EIN Aufruf, auch bei Mehrfachauswahl: SetItemColorLabel nimmt sich die ganze Auswahl
        ''' selbst vor und SCHALTET dabei um - dieselbe Farbe noch einmal nimmt sie weg. Eine
        ''' Schleife darueber setzte und entfernte das Etikett abwechselnd, bei gerader Anzahl
        ''' markierter Bilder blieb am Ende alles beim Alten.</summary>
        Private Shared Sub ApplyColorLabel(vm As GalleryViewModel, color As Object)
            If vm Is Nothing Then Return
            Dim first = vm.ContextItems?.FirstOrDefault(Function(i) i IsNot Nothing AndAlso i.IsImage)
            If first Is Nothing Then Return
            vm.SetItemColorLabel(first, If(color, "").ToString())
        End Sub

        ''' <summary>Rechtsklick irgendwo in der Galerie. EIN Handler fuer Kachel, Zeile und
        ''' Fusszeile. Welche Elemente gemeint sind, beantwortet <see cref="ContextTarget"/>.</summary>
        Private Sub OnContextRequested(sender As Object, e As Avalonia.Input.ContextRequestedEventArgs)
            If ConsumeSuppressedGalleryContextMenu(e) Then Return

            Dim vm = GetVm()
            Dim menu = Me.FindControl(Of ContextMenu)("GalleryContextMenu")
            If vm Is Nothing OrElse menu Is Nothing Then Return

            ' Die Kachelflaeche ist je nach Ansicht das Raster oder die Gruppenansicht; die
            ' Unterscheidung unten (Kachel oder Zeile) bleibt davon unberuehrt.
            Dim grid = TileScrollViewer()
            Dim rows = Me.FindControl(Of ScrollViewer)("GalleryListScrollViewer")
            ' Der Streifen unter der Karte traegt Kacheln derselben Galerie: dasselbe Menue wie auf
            ' einer Kachel des Rasters. In der Kartenansicht NUR er; das Raster liegt dann
            ' unsichtbar darunter und darf keinen Treffer liefern.
            Dim hit = If(vm.IsMapView,
                         ContextTarget.UnderPointer(e, Me.FindControl(Of ListBox)("MapFilmstripListBox")),
                         ContextTarget.UnderPointer(e, grid))
            Dim fromGrid = hit IsNot Nothing
            If hit Is Nothing Then hit = ContextTarget.UnderPointer(e, rows)

            ' Bisheriges Verhalten beibehalten: ein Rechtsklick auf ein Element AUSSERHALB der
            ' Auswahl macht es zur Auswahl. Das sieht der Nutzer, und es entscheidet danach, worauf
            ' die Stapelaktionen wirken.
            If hit IsNot Nothing AndAlso Not hit.IsParentFolderEntry AndAlso
               (vm.SelectedItems Is Nothing OrElse Not vm.SelectedItems.Contains(hit)) Then
                vm.SelectOnly(hit)
                _selectionAnchor = hit
            End If

            ' Rechtsklick in den LEEREN Bereich: die Auswahl bleibt bestehen, das Menue meint aber
            ' nicht sie, sondern den Ordner. Sonst zeigte ein Klick ins Nichts alle Stapelaktionen
            ' fuer Bilder, die man gar nicht angeklickt hat. Uebrig bleiben die Eintraege, die ohne
            ' Bild auskommen - Neuer Ordner, Einfuegen, Neues Bild, Vollbild.
            Dim inEmptyArea = hit Is Nothing AndAlso
                              (PointerIsWithin(e, grid) OrElse PointerIsWithin(e, rows))

            _contextMenuItem = hit
            vm.ContextSite = If(hit Is Nothing AndAlso Not inEmptyArea, MenuSite.GalleryFooter,
                                If(fromGrid OrElse Not vm.IsListView, MenuSite.GalleryTile, MenuSite.GalleryRow))
            vm.ContextItems = If(inEmptyArea, New List(Of ImageItem)(),
                                 ContextTarget.Affected(hit, vm.SelectedItems, Nothing))
            vm.ContextCommands = BuildContextCommands()
            vm.RefreshContextActions()

            ' NICHT selbst oeffnen und NICHT als behandelt melden: das Menue haengt am selben
            ' Element und oeffnet sich gleich nach diesem Handler von allein - siehe
            ' ContextMenuAttachment. Die Lage muss zurueckgesetzt werden, weil die Schaltflaeche
            ' in der Fusszeile sie vorher auf eine feste Kante gestellt haben kann.
            menu.PlacementTarget = Nothing
            menu.Placement = PlacementMode.Pointer
        End Sub

        ''' <summary>Die Schaltflaeche in der Fusszeile oeffnet DAS Menue der Ansicht, nicht ein
        ''' zweites daneben. Sie meldet nur den Aufrufort; gebaut wird wie beim Rechtsklick.</summary>
        Private Sub OnGalleryMenuButtonClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = GetVm()
            Dim menu = Me.FindControl(Of ContextMenu)("GalleryContextMenu")
            If button Is Nothing OrElse vm Is Nothing OrElse menu Is Nothing Then Return

            _contextMenuItem = If(vm.SelectedItem, vm.SelectedItems?.FirstOrDefault())
            vm.ContextSite = MenuSite.GalleryFooter
            vm.ContextItems = ContextTarget.Affected(Nothing, vm.SelectedItems, Nothing)
            vm.ContextCommands = BuildContextCommands()
            vm.RefreshContextActions()

            ' Open(control) besteht darauf, dass control genau das Element ist, an dem das Menue
            ' haengt - das ist die Wurzel, nicht die Schaltflaeche. Der parameterlose Aufruf oeffnet
            ' dort; wo es erscheint, steuert PlacementTarget.
            menu.PlacementTarget = button
            menu.Placement = PlacementMode.TopEdgeAlignedLeft
            menu.Open()
            e.Handled = True
        End Sub

        ''' <summary>Liegt der Zeiger ueber diesem Bereich? Rein geometrisch geprueft, weil die
        ''' Quelle des Ereignisses bei geschachtelten Elementen nichts darueber sagt.</summary>
        Private Shared Function PointerIsWithin(e As Avalonia.Input.ContextRequestedEventArgs, area As Control) As Boolean
            If area Is Nothing OrElse Not area.IsVisible Then Return False
            Dim pos As Avalonia.Point
            If Not e.TryGetPosition(area, pos) Then Return False
            Return pos.X >= 0 AndAlso pos.Y >= 0 AndAlso
                   pos.X <= area.Bounds.Width AndAlso pos.Y <= area.Bounds.Height
        End Function




        Private Function FindMenuControl(items As IEnumerable, name As String) As Control
            If items Is Nothing Then Return Nothing
            For Each entry In items
                Dim control = TryCast(entry, Control)
                If control IsNot Nothing AndAlso String.Equals(control.Name, name, StringComparison.Ordinal) Then Return control

                Dim menuItem = TryCast(entry, MenuItem)
                If menuItem IsNot Nothing Then
                    Dim child = FindMenuControl(menuItem.Items, name)
                    If child IsNot Nothing Then Return child
                End If
            Next
            Return Nothing
        End Function

        Private Function IsSingleGallerySelection(vm As GalleryViewModel) As Boolean
            Return vm IsNot Nothing AndAlso vm.SelectedItems IsNot Nothing AndAlso vm.SelectedItems.Count = 1
        End Function

        Private Function HasImageItemContext(source As Object) As Boolean
            Dim ctrl = TryCast(source, Control)
            While ctrl IsNot Nothing
                If TypeOf ctrl.DataContext Is ImageItem Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        Public Sub OnContextRenameFolder(sender As Object, e As RoutedEventArgs)
            Dim node = GetFolderTreeContextNode()
            If node Is Nothing Then Return
            GetVm()?.RenamePath(node.FullPath)
        End Sub

        Public Sub OnContextCreateFolder(sender As Object, e As RoutedEventArgs)
            Dim node = GetFolderTreeContextNode()
            If node Is Nothing Then Return
            GetVm()?.CreateFolderIn(node.FullPath)
        End Sub

        ''' <summary>"Aus dem Katalog entfernen" an einem Ordner auf einem nicht erreichbaren
        ''' Laufwerk. Fragt nach und nimmt ihn samt Unterordnern und Kacheln aus dem Katalog; die
        ''' Dateien selbst bleiben unberuehrt.</summary>
        Public Async Sub OnContextRemoveFolderFromCatalog(sender As Object, e As RoutedEventArgs)
            Try
                Dim node = GetFolderTreeContextNode()
                Dim vm = GetVm()
                If node Is Nothing OrElse vm Is Nothing Then Return
                Await vm.ConfirmRemoveFolderFromCatalogAsync(node.FullPath)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnContextRemoveFolderFromCatalog", ex)
            End Try
        End Sub

        Public Sub OnContextRefreshFolder(sender As Object, e As RoutedEventArgs)
            Dim node = GetFolderTreeContextNode()
            If node Is Nothing Then Return
            GetVm()?.RefreshFolder(node.FullPath)
        End Sub

        Public Sub OnContextDeleteFolder(sender As Object, e As RoutedEventArgs)
            Dim node = GetFolderTreeContextNode()
            If node Is Nothing Then Return
            GetVm()?.DeletePaths({node.FullPath})
        End Sub

        Public Async Sub OnContextCopyFolderPath(sender As Object, e As RoutedEventArgs)
            Try
                Dim node = GetFolderTreeContextNode()
                If node Is Nothing Then Return
                Await CopyTextToClipboardAsync(node.FullPath, "GalleryView.OnContextCopyFolderPath")
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnContextCopyFolderPath", ex)
            End Try
        End Sub

        Public Sub OnContextCopyFolder(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            Dim node = GetFolderTreeContextNode()
            If vm Is Nothing OrElse node Is Nothing Then Return
            vm.StoreClipboardPaths({node.FullPath}, False)
            CopyPathsToClipboard(New List(Of String) From {node.FullPath}, False)
        End Sub

        ''' <summary>"Herunterladen" im Ordnerbaum, nur im Browser: der Ordner samt Unterordnern
        ''' als ZIP (GalleryViewModel.DownloadFolderAsync), wie das Abzeichen der Ordnerkachel.</summary>
        Public Sub OnContextDownloadFolder(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            Dim node = GetFolderTreeContextNode()
            If vm Is Nothing OrElse node Is Nothing Then Return
            Dim ignored = vm.DownloadFolderAsync(node.FullPath)
        End Sub

        Public Sub OnContextCutFolder(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            Dim node = GetFolderTreeContextNode()
            If vm Is Nothing OrElse node Is Nothing Then Return
            vm.StoreClipboardPaths({node.FullPath}, True)
            CopyPathsToClipboard(New List(Of String) From {node.FullPath}, True)
        End Sub

        Public Async Sub OnContextPasteFolder(sender As Object, e As RoutedEventArgs)
            Try
                Dim node = GetFolderTreeContextNode()
                If node Is Nothing Then Return
                Await PasteClipboardIntoFolder(node.FullPath)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnContextPasteFolder", ex)
            End Try
        End Sub

        ''' <summary>Stammt die Ziehlast von einem Server? Der Pseudo-Pfad allein reicht NICHT: eine
        ''' Ziehgeste aus der Galerie laedt Serverelemente vorher in TEMPORAERE Dateien (siehe
        ''' OnItemsDragStart) und traegt danach nur noch deren echte Pfade. Ohne die Temp-Pruefung
        ''' fiel so ein Drop in den "intern = verschieben"-Zweig, und Verschieben ist auf Temp-Dateien
        ''' nicht erlaubt (FileOperationPolicy.CanMove verlangt einen Pfad im persoenlichen Ordner).
        ''' Ergebnis: Mauszeiger "geht nicht", und Server→Ordner ging gar nicht.
        '''
        ''' Die Frage gilt BEIDEN Servern. Sie stand einmal nur fuer Immich hier, und ein
        ''' Nextcloud-Bild liess sich deshalb nicht in einen Ordner ziehen - obwohl der Weg dahinter
        ''' (PastePathsIntoFolderAsync) ihn laengst haette bedienen koennen.</summary>
        Private Shared Function PayloadHasServerAsset(payload As (Paths As List(Of String), IsInternal As Boolean)) As Boolean
            Return payload.Paths.Any(Function(p) LibraryService.IsServerPseudoPath(p) OrElse
                                                 LibraryService.IsServerTempPath(p))
        End Function

        Private Function GetDropEffects(payload As (Paths As List(Of String), IsInternal As Boolean), targetFolder As String) As DragDropEffects
            Dim vm = GetVm()
            If vm Is Nothing OrElse String.IsNullOrEmpty(targetFolder) OrElse payload.Paths.Count = 0 Then Return DragDropEffects.None
            ' Serverelemente in einen lokalen Ordner ziehen = herunterladen (Kopie), nie "verschieben".
            If PayloadHasServerAsset(payload) Then
                Return If(vm.CanPasteIntoFolder(targetFolder), DragDropEffects.Copy, DragDropEffects.None)
            End If
            If payload.IsInternal Then
                Return If(vm.CanMovePathsToFolder(payload.Paths, targetFolder), DragDropEffects.Move, DragDropEffects.None)
            End If
            Return If(vm.CanPasteIntoFolder(targetFolder), DragDropEffects.Copy, DragDropEffects.None)
        End Function

        Private Async Function ApplyDropAsync(payload As (Paths As List(Of String), IsInternal As Boolean), targetFolder As String) As Task
            Dim vm = GetVm()
            If vm Is Nothing OrElse String.IsNullOrEmpty(targetFolder) OrElse payload.Paths.Count = 0 Then Return
            If PayloadHasServerAsset(payload) Then
                Await vm.PastePathsIntoFolderAsync(payload.Paths, targetFolder, cut:=False)
            ElseIf payload.IsInternal Then
                Await vm.MovePathsToFolderAsync(payload.Paths, targetFolder)
            Else
                Await vm.PastePathsIntoFolderAsync(payload.Paths, targetFolder, cut:=False)
            End If
        End Function

        Public Sub OnFolderTreeDragOver(sender As Object, e As DragEventArgs)
            Dim target = GetDropFolder(e)
            Dim payload = GetDragPayload(e)
            ' Wie im Serverbaum: liest sich die Last waehrend der Bewegung leer (X11 reicht sie erst
            ' beim Ablegen heraus), entscheidet der ZIELORDNER. Sonst stuende ueber jedem Ordner das
            ' Verbotszeichen, obwohl der Drop danach laeuft.
            If payload.Paths.Count = 0 AndAlso target IsNot Nothing Then
                e.DragEffects = If(GetVm()?.CanPasteIntoFolder(target.FullPath), DragDropEffects.Copy, DragDropEffects.None)
            Else
                e.DragEffects = GetDropEffects(payload, target?.FullPath)
            End If
            DragTrace.Over($"{If(target?.Name, "kein Ordner")} effekt={e.DragEffects}")
            HighlightDropRow(e, e.DragEffects <> DragDropEffects.None)
            UpdateInternalDropFeedback(e, e.DragEffects <> DragDropEffects.None)
            e.Handled = True
        End Sub

        ''' <summary>Hebt die Zeile unter dem Zeiger hervor, solange dort abgelegt werden darf.
        ''' Avalonia stellt unter X11 bei anwendungsinternem Ziehen KEINE effektabhaengigen Mauszeiger dar -
        ''' gemessen: Ziel, Nutzlast und Effekt stimmen (Move bzw. Copy, beides im erlaubten
        ''' Satz), der Zeiger zeigte trotzdem durchgehend "verboten", auch mit AllowDrop direkt am
        ''' getroffenen Element. Diese Rueckmeldung liegt dafuer vollstaendig in unserer Hand.</summary>
        Private _dropHighlightRow As Control
        Private _dropHighlightCard As Border

        Private Sub HighlightDropRow(e As DragEventArgs, erlaubt As Boolean)
            ' Die Zeile kommt aus DERSELBEN Suche wie der Knoten (siehe ResolveDropSource) und wird
            ' für dasselbe Quellelement wiederverwendet. Vorher lief hier eine zweite Elternsuche je
            ' Zeigerbericht - bei hunderten Berichten je Sekunde die halbe Last umsonst.
            ResolveDropSource(e)
            Dim row As Control = If(erlaubt, _lastDropRow, Nothing)
            If Object.ReferenceEquals(row, _dropHighlightRow) Then Return
            _dropHighlightRow?.Classes.Remove("drop-target")
            _dropHighlightRow = row
            _dropHighlightRow?.Classes.Add("drop-target")
        End Sub

        Private Sub ClearDropHighlight()
            _dropHighlightRow?.Classes.Remove("drop-target")
            _dropHighlightRow = Nothing
            _dropHighlightCard?.Classes.Remove("drop-target")
            _dropHighlightCard = Nothing
            If _internalDropFeedbackCanvas IsNot Nothing Then _internalDropFeedbackCanvas.IsVisible = False
        End Sub

        Private Sub UpdateInternalDropFeedback(e As DragEventArgs, allowed As Boolean)
            If Not allowed OrElse Not DragPayloadCache.IsDragging Then
                If _internalDropFeedbackCanvas IsNot Nothing Then _internalDropFeedbackCanvas.IsVisible = False
                Return
            End If
            If _internalDropFeedbackCanvas Is Nothing Then
                _internalDropFeedbackCanvas = Me.FindControl(Of Canvas)("InternalDropFeedbackCanvas")
                _internalDropFeedbackBadge = Me.FindControl(Of Border)("InternalDropFeedbackBadge")
            End If
            If _internalDropFeedbackCanvas Is Nothing OrElse _internalDropFeedbackBadge Is Nothing Then Return

            Dim point = e.GetPosition(_internalDropFeedbackCanvas)
            Dim maxLeft = Math.Max(4, _internalDropFeedbackCanvas.Bounds.Width - _internalDropFeedbackBadge.Width - 4)
            Dim maxTop = Math.Max(4, _internalDropFeedbackCanvas.Bounds.Height - _internalDropFeedbackBadge.Height - 4)
            Canvas.SetLeft(_internalDropFeedbackBadge, Math.Min(Math.Max(4, point.X + 18), maxLeft))
            Canvas.SetTop(_internalDropFeedbackBadge, Math.Min(Math.Max(4, point.Y + 18), maxTop))
            _internalDropFeedbackCanvas.IsVisible = True
        End Sub

        Public Sub OnTreeDragLeave(sender As Object, e As RoutedEventArgs)
            ClearDropHighlight()
        End Sub

        Public Async Sub OnFolderTreeDrop(sender As Object, e As DragEventArgs)
            Try
                ClearDropHighlight()
                Dim target = GetDropFolder(e)
                If target Is Nothing Then Return
                Await ApplyDropAsync(GetDragPayload(e), target.FullPath)
                e.Handled = True
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnFolderTreeDrop", ex)
            End Try
        End Sub

        Public Sub OnItemDragOver(sender As Object, e As DragEventArgs)
            Dim card = TryCast(sender, Border)
            Dim item = TryCast(card?.DataContext, ImageItem)
            Dim targetFolder = If(item IsNot Nothing AndAlso item.IsFolder, item.FilePath, Nothing)
            Dim payload = GetDragPayload(e)
            e.DragEffects = GetDropEffects(payload, targetFolder)
            DragTrace.Over($"Kachel ordner={item IsNot Nothing AndAlso item.IsFolder} effekt={e.DragEffects}")
            SetDropHighlightCard(card, e.DragEffects <> DragDropEffects.None AndAlso Not String.IsNullOrEmpty(targetFolder))
            UpdateInternalDropFeedback(e, e.DragEffects <> DragDropEffects.None)
            e.Handled = True
        End Sub

        Public Sub OnItemDragLeave(sender As Object, e As RoutedEventArgs)
            SetDropHighlightCard(Nothing, False)
            UpdateInternalDropFeedback(Nothing, False)
        End Sub

        Public Async Sub OnItemDrop(sender As Object, e As DragEventArgs)
            Try
                SetDropHighlightCard(Nothing, False)
                UpdateInternalDropFeedback(e, False)
                Dim item = TryCast(TryCast(sender, Border)?.DataContext, ImageItem)
                If item Is Nothing OrElse Not item.IsFolder Then Return
                Await ApplyDropAsync(GetDragPayload(e), item.FilePath)
                e.Handled = True
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnItemDrop", ex)
            End Try
        End Sub

        Private Sub SetDropHighlightCard(card As Border, allowed As Boolean)
            Dim target = If(allowed, card, Nothing)
            If Object.ReferenceEquals(target, _dropHighlightCard) Then Return
            _dropHighlightCard?.Classes.Remove("drop-target")
            _dropHighlightCard = target
            _dropHighlightCard?.Classes.Add("drop-target")
        End Sub

        ''' Ablegen auf der freien Fläche der Galerie: fremde Dateien landen im gerade angezeigten Ordner.
        ''' Für eine Ziehgeste aus der Galerie selbst ergibt das nichts - die Dateien liegen schon dort.
        Public Sub OnGalleryAreaDragOver(sender As Object, e As DragEventArgs)
            Dim payload = GetDragPayload(e)
            Dim vm = GetVm()
            ' Steht gerade eine Immich-Ansicht (Album oder „Alle Fotos") offen, landen fremde Dateien
            ' als Upload dort - genau wie beim Ablegen auf dem Baumknoten. Keine Immich-Pseudo-Pfade.
            If Not payload.IsInternal AndAlso IsImmichAlbumView(vm) AndAlso
               payload.Paths.Any(Function(p) Not ImmichService.IsImmichPseudoPath(p)) Then
                e.DragEffects = DragDropEffects.Copy
            ElseIf payload.IsInternal Then
                e.DragEffects = DragDropEffects.None
            Else
                e.DragEffects = GetDropEffects(payload, vm?.CurrentFolder)
            End If
            DragTrace.Over($"Galeriefläche effekt={e.DragEffects}")
            UpdateInternalDropFeedback(e, e.DragEffects <> DragDropEffects.None)
            e.Handled = True
        End Sub

        Public Async Sub OnGalleryAreaDrop(sender As Object, e As DragEventArgs)
            Try
                Dim payload = GetDragPayload(e)
                If payload.IsInternal Then Return
                Dim vm = GetVm()
                If IsImmichAlbumView(vm) Then
                    Dim immichPaths = payload.Paths.Where(Function(p) Not ImmichService.IsImmichPseudoPath(p) AndAlso IO.File.Exists(p)).ToList()
                    e.Handled = True
                    If immichPaths.Count > 0 Then vm.UploadToImmich(vm.SelectedImmichNode, immichPaths)
                    Return
                End If
                Await ApplyDropAsync(payload, vm?.CurrentFolder)
                e.Handled = True
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.OnGalleryAreaDrop", ex)
            End Try
        End Sub

        ''' <summary>True, wenn die Galerie gerade eine Immich-Ansicht (Album oder „Alle Fotos") zeigt -
        ''' dann sind Drops fremder Dateien Uploads nach Immich statt Kopien in einen lokalen Ordner.</summary>
        Private Shared Function IsImmichAlbumView(vm As GalleryViewModel) As Boolean
            Return vm IsNot Nothing AndAlso vm.IsVirtualFolder AndAlso
                   vm.SelectedImmichNode IsNot Nothing AndAlso vm.SelectedImmichNode.IsImmichNode
        End Function

        ''' <summary>Ordnerknoten unter dem Zeiger. Wie GetImmichDropNode erst der LOGISCHE, dann der
        ''' VISUELLE Elternpfad: bei Inhalten aus einem ItemTemplate reisst die logische Kette ab, und der
        ''' Rueckfall unten liefert dann den MARKIERTEN statt des ueberflogenen Ordners - der Mauszeiger
        ''' beschriebe also einen anderen Ordner als den, auf dem man steht.</summary>
        Private Function GetDropFolder(e As DragEventArgs) As FolderNode
            Dim current = TryCast(e.Source, Control)
            Dim depth = 0
            Dim visited As New HashSet(Of Control)()
            While current IsNot Nothing
                If Not visited.Add(current) Then Exit While
                Dim node = TryCast(current.DataContext, FolderNode)
                If Not String.IsNullOrEmpty(node?.FullPath) Then Return node
                ' Dieselbe harte Grenze wie in ResolveDropSource: die Mischung aus logischer und
                ' visueller Kette kann einen Ring bilden, und der haelt den UI-Faden fuer immer.
                depth += 1
                If depth > 64 Then
                    DiagnosticLogService.LogAlways("Drag", "Ordner-Elternpfad tiefer als 64 Stufen - abgebrochen (Ring?)")
                    Exit While
                End If
                Dim nextParent = NextDropParent(current, visited)
                If nextParent Is Nothing Then Exit While
                current = nextParent
            End While
            Return GetVm()?.SelectedFolderNode
        End Function

        ''' <summary>Logical and visual parents can point back to one another for realized tree
        ''' template content. Follow whichever edge has not been visited so the walk still reaches
        ''' the TreeViewItem instead of exhausting its depth limit in a loop.</summary>
        Private Shared Function NextDropParent(current As Control, visited As HashSet(Of Control)) As Control
            Dim logicalParent = TryCast(current.Parent, Control)
            If logicalParent IsNot Nothing AndAlso Not visited.Contains(logicalParent) Then Return logicalParent
            Dim visualParent = current.GetVisualParent(Of Control)()
            If visualParent IsNot Nothing AndAlso Not visited.Contains(visualParent) Then Return visualParent
            Return Nothing
        End Function

        ''' Die Ziehlast kommt entweder aus der Galerie selbst (dann verschieben wir) oder aus einem fremden
        ''' Dateimanager (dann kopieren wir - dessen Dateien liegen woanders und sollen dort bleiben).
        Private Function GetDragPayload(e As DragEventArgs) As (Paths As List(Of String), IsInternal As Boolean)
            ' ZIEHT DIE ANWENDUNG SELBST, kommt die Antwort aus dem eigenen Gedaechtnis. Das Lesen
            ' ueber das Fenstersystem blockiert unter X11 den Faden, auf dem die QUELLE antworten
            ' muesste - bei jedem Zeigerbericht neu (siehe DragPayloadCache).
            If DragPayloadCache.IsDragging Then
                Dim eigene = DragPayloadCache.Paths()
                If eigene.Count > 0 Then Return (eigene, True)
            End If

            ' Ab hier geht es über das FENSTERSYSTEM, und genau das ist der Schritt, der stehen
            ' bleiben kann. Beide Aufrufe stehen deshalb zwischen zwei Protokollzeilen: fehlt die
            ' zweite, war hier Schluss (siehe DragTrace).
            Try
                Dim internal = DragTrace.Measure("eigenes Format", Function() e.DataTransfer.TryGetValue(FerrumPixPathsFormat),
                                                 Function(wert) If(String.IsNullOrEmpty(wert), 0, 1))
                If Not String.IsNullOrWhiteSpace(internal) Then
                    Dim internalPaths = internal.
                        Split({ControlChars.Cr, ControlChars.Lf}, StringSplitOptions.RemoveEmptyEntries).
                        Where(Function(p) Not String.IsNullOrEmpty(p)).
                        Distinct(PathIdentity.Comparer).
                        ToList()
                    If internalPaths.Count > 0 Then Return (internalPaths, True)
                End If
            Catch
            End Try

            Try
                Dim files = DragTrace.Measure("Dateiliste", Function() e.DataTransfer.TryGetFiles(),
                                              Function(liste) If(liste Is Nothing, 0, liste.Count))
                If files IsNot Nothing Then
                    Dim externalPaths = ClipboardPathService.ToLocalPaths(files)
                    If externalPaths.Count > 0 Then Return (externalPaths, False)
                End If
            Catch
            End Try

            Return (New List(Of String)(), False)
        End Function

        Public Sub OnManagePeopleClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.OpenPeople()
            e.Handled = True
        End Sub

        ''' <summary>Ein Eintrag im Menue "Mehr" der schmalen Knopfleiste: das Menue geht zu, der
        ''' Befehl des Eintrags laeuft ueber seine Bindung.</summary>
        Public Sub OnToolbarMoreItemClick(sender As Object, e As RoutedEventArgs)
            Me.FindControl(Of Button)("GalleryToolbarMoreButton")?.Flyout?.Hide()
        End Sub

        ''' <summary>Einstellungen aus dem Menue "Mehr".</summary>
        Public Sub OnToolbarMoreSettingsClick(sender As Object, e As RoutedEventArgs)
            OnToolbarMoreItemClick(sender, e)
            OnSettingsClick(sender, e)
        End Sub

        ''' <summary>Vollbild aus dem Menue "Mehr".</summary>
        Public Sub OnToolbarMoreFullscreenClick(sender As Object, e As RoutedEventArgs)
            OnToolbarMoreItemClick(sender, e)
            OnFullscreenClick(sender, e)
        End Sub

        Public Sub OnSettingsClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.OpenSettings()
            e.Handled = True
        End Sub

        ''' <summary>Sperren aus der Seitenleiste: zeigt das Anmeldefenster.</summary>
        Public Sub OnLockAppClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.LockApp()
            e.Handled = True
        End Sub

        ''' <summary>Hochladen aus der Seitenleiste, nur im Browser: die Seite oeffnet den
        ''' Dateiwaehler (BrowserBridge.RequestFilePicker, dort die Begruendung).</summary>
        Public Sub OnBrowserUploadClick(sender As Object, e As RoutedEventArgs)
            If BrowserBridge.IsActive Then BrowserBridge.RequestFilePicker()
            e.Handled = True
        End Sub

        Public Sub OnFullscreenClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.EnterFullscreen()
            e.Handled = True
        End Sub

        Public Shadows Async Sub OnKeyDown(sender As Object, e As KeyEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If PlatformShortcutService.IsInputFieldSource(e.Source) Then Return
            ' Ein offener Dialog liegt in dieser Ansicht: was seine Elemente nicht brauchen, steigt bis
            ' hierher auf und gehoert nicht den Bildern dahinter.
            If OpenDialogOverlay IsNot Nothing Then Return

            ' IN DER KARTENANSICHT gehoeren Plus, Minus, F, Z und die Pfeile der Karte, auch wenn
            ' der Fokus gerade woanders steht (etwa auf dem Knopf, mit dem sie geoeffnet wurde).
            ' Die Pfeile liefen sonst durch eine Auswahl, die man gar nicht sieht.
            If vm.IsMapView Then
                Dim map = Me.FindControl(Of PhotoMapControl)("GalleryMap")
                If map IsNot Nothing AndAlso map.HandleKey(e.Key, e.KeyModifiers) Then
                    e.Handled = True
                    Return
                End If
                Select Case e.Key
                    Case Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown
                        ' Auch was die Karte nicht braucht, liefe durch die verdeckte Galerie.
                        e.Handled = True
                        Return
                End Select
            End If

            If PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) Then
                Select Case e.Key
                Case Key.A
                    vm.SelectAllVisible()
                    e.Handled = True
                    Return
                    Case Key.C
                        CopySelectionToClipboard(False)
                        e.Handled = True
                        Return
                    Case Key.X
                        CopySelectionToClipboard(True)
                        e.Handled = True
                        Return
                    ' e.Handled vor dem Await - sonst läuft die Weiterleitung mit einem scheinbar
                    ' unbehandelten Ereignis weiter (siehe MainWindow.OnWindowKeyDown).
                    Case Key.V
                        e.Handled = True
                        ' Der einzige Await in diesem Ereignis. Ohne diese Grenze waere eine
                        ' Ausnahme daraus eine unbeobachtete Aufgabe: sie kaeme nirgends an und
                        ' koennte je nach Einstellung den Prozess beenden. Async Sub hat keinen
                        ' Aufrufer, der sie auffangen koennte - die Grenze muss hier stehen.
                        Try
                            Await PasteClipboardIntoFolder(vm.CurrentFolder)
                        Catch ex As Exception
                            DiagnosticLogService.LogException("Gallery.Paste", ex)
                            vm.StatusText = LocalizationService.T("Einfügen aus der Zwischenablage ist fehlgeschlagen")
                        End Try
                        Return
                    Case Key.F
                        ' Strg+F bleibt die Suche; „Anpassungen anwenden" liegt auf Strg+W
                        ' (Strg+F war schon belegt).
                        FocusSearchBox()
                        e.Handled = True
                        Return
                End Select
            End If

            ' Strg+W (Filter), Strg+D (Konvertieren) und Strg+T (Exportieren) liegen im
            ' Fenster-Tunnel, nicht mehr hier: sie gelten in Galerie UND Betrachter, und im Tunnel
            ' greifen sie unabhaengig vom Fokus, im Vollbild und nach einem Overlay-Dialog. Zwei
            ' Stellen fuer dasselbe Kuerzel waeren eine doppelte Ausfuehrung.

            Select Case e.Key
                Case Key.Return, Key.Enter
                    If vm.SelectedItem IsNot Nothing Then
                        OpenGalleryItem(vm.SelectedItem)
                        e.Handled = True
                    End If
                Case Key.Space
                    If _spaceOverviewActive Then
                        e.Handled = True
                        Return
                    End If
                    ' Die Schnellansicht laedt die Datei; offline gibt es keine.
                    If vm.SelectedItem IsNot Nothing AndAlso vm.SelectedItem.IsImage AndAlso Not vm.SelectedItem.IsOffline Then
                        _spaceOverviewActive = True
                        ShowQuickPreview(vm.SelectedItem)
                        e.Handled = True
                    End If
                Case Key.Right, Key.Down
                    HandleKeyboardNavigation(vm, GetNavigationOffset(e.Key), e.KeyModifiers)
                    e.Handled = True
                Case Key.Left, Key.Up
                    HandleKeyboardNavigation(vm, GetNavigationOffset(e.Key), e.KeyModifiers)
                    e.Handled = True
                Case Key.PageDown
                    HandleKeyboardNavigation(vm, ClampNavigationOffset(vm, GetPageOffset(1)), e.KeyModifiers)
                    e.Handled = True
                Case Key.PageUp
                    HandleKeyboardNavigation(vm, ClampNavigationOffset(vm, GetPageOffset(-1)), e.KeyModifiers)
                    e.Handled = True
                Case Key.Home
                    HandleHomeEndNavigation(vm, toLast:=False, modifiers:=e.KeyModifiers)
                    e.Handled = True
                Case Key.End
                    HandleHomeEndNavigation(vm, toLast:=True, modifiers:=e.KeyModifiers)
                    e.Handled = True
                Case Key.Delete
                    Dim folder = TakeFolderTreeTarget(vm)
                    If folder IsNot Nothing Then vm.DeletePaths({folder}) Else vm.DeleteSelectedCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.F2
                    Dim folder = TakeFolderTreeTarget(vm)
                    If folder IsNot Nothing Then vm.RenamePath(folder) Else vm.RenameSelectedCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.F5
                    vm.RefreshCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.Escape
                    ' Erst die Serien- oder Aehnlichkeitsansicht verlassen, erst beim naechsten ESC
                    ' die Auswahl.
                    If vm.IsStackFocused Then
                        vm.CloseStackFocus()
                        e.Handled = True
                        Return
                    End If
                    If vm.IsSimilarView Then
                        vm.CloseSimilarView()
                        e.Handled = True
                        Return
                    End If
                    vm.SelectedItem = Nothing
                    vm.ReplaceSelection(Enumerable.Empty(Of ImageItem)())
                    _selectionAnchor = Nothing
                    e.Handled = True
                Case Key.F3, Key.F7
                    FocusSearchBox()
                    e.Handled = True
            End Select
        End Sub

        Private Sub FocusSearchBox()
            Dim searchBox = Me.FindControl(Of TextBox)("GallerySearchBox")
            If searchBox Is Nothing Then Return
            searchBox.Focus()
            searchBox.SelectAll()
        End Sub

        Public Sub OnSearchBoxKeyDown(sender As Object, e As KeyEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return

            Select Case e.Key
                Case Key.Escape
                    vm.SearchText = ""
                    Me.Focus()
                    e.Handled = True
                Case Key.Tab
                    Me.Focus()
                    e.Handled = True
            End Select
        End Sub

        Public Sub HandleKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key <> Key.Space OrElse Not _spaceOverviewActive Then Return
            HideQuickPreview()
            _spaceOverviewActive = False
            e.Handled = True
        End Sub

        Private Sub CopySelectionToClipboard(cut As Boolean)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            vm.StoreClipboard(cut)

            Dim paths = vm.GetPathsForTransfer()
            paths = paths.Where(Function(p) If(cut, vm.CanCutPath(p), vm.CanCopyPath(p))).ToList()
            If paths.Count = 0 Then Return
            CopyPathsToClipboard(paths, cut)
        End Sub

        ''' <summary>Legt einen Text in die Zwischenablage - auf dem UI-Faden, wie es sich fuer
        ''' Avalonia gehoert.
        '''
        ''' Die beiden "Ordnerpfad kopieren" liefen einmal in einem Task.Run: darin holten sie sich
        ''' das TopLevel aus dem Sichtbaum und riefen die Zwischenablage auf - beides gehoert dem
        ''' UI-Faden. Je nach Unterbau ging das gut oder gar nicht, und weil niemand den Task
        ''' abwartete, blieb ein Fehlschlag unsichtbar: der Nutzer klickte, und die Ablage blieb
        ''' leer. Die Ablage ist ohnehin nichts, worauf man wartet - sie ist in Sekundenbruchteilen
        ''' beschrieben.</summary>
        Private Async Function CopyTextToClipboardAsync(text As String, quelle As String) As Task
            Try
                If String.IsNullOrEmpty(text) Then Return
                Dim clip = TopLevel.GetTopLevel(Me)?.Clipboard
                If clip Is Nothing Then Return
                Await clip.SetTextAsync(text)
            Catch ex As Exception
                DiagnosticLogService.LogException(quelle, ex)
            End Try
        End Function

        Private Async Sub CopyPathsToClipboard(paths As List(Of String), cut As Boolean)
            Try
                Dim owner = TopLevel.GetTopLevel(Me)
                Await ClipboardPathService.CopyPathsAsync(owner?.Clipboard, owner?.StorageProvider, paths, cut)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.CopyPathsToClipboard", ex)
            End Try
        End Sub

        Private Async Function PasteClipboardIntoFolder(targetFolder As String) As Task
            Dim vm = GetVm()
            If vm Is Nothing OrElse String.IsNullOrEmpty(targetFolder) Then Return
            If Not vm.CanPasteIntoFolder(targetFolder) Then Return

            Dim clipboardData = Await ClipboardPathService.ReadPathDataAsync(TopLevel.GetTopLevel(Me)?.Clipboard)
            If clipboardData.Paths.Count > 0 Then
                Await vm.PastePathsIntoFolderAsync(clipboardData.Paths, targetFolder, clipboardData.IsCut)
            ElseIf clipboardData.ClipboardWasReadable Then
                Return
            Else
                Await vm.PasteIntoFolderAsync(targetFolder)
            End If
        End Function

        ''' <summary>Pfeile, BILD AUF und BILD AB. SHIFT erweitert vom Anker aus und ersetzt die
        ''' Auswahl, STRG+SHIFT legt den Bereich dazu, STRG allein bewegt nur den Fokus und setzt den
        ''' Anker dorthin. Die Tastatur fragt hier wie bisher die echte STRG-Taste ab, auch auf
        ''' macOS; nur der Klick nimmt dort CMD (PlatformShortcutService.HasSelectionModifier).</summary>
        Private Sub HandleKeyboardNavigation(vm As GalleryViewModel, offset As Integer, modifiers As KeyModifiers)
            If modifiers.HasFlag(KeyModifiers.Shift) AndAlso modifiers.HasFlag(KeyModifiers.Control) Then
                If _selectionAnchor Is Nothing Then _selectionAnchor = vm.SelectedItem
                _selectionAnchor = vm.AddRangeByOffset(_selectionAnchor, offset)
            ElseIf modifiers.HasFlag(KeyModifiers.Shift) Then
                If _selectionAnchor Is Nothing Then _selectionAnchor = vm.SelectedItem
                vm.ExtendSelectionByOffset(_selectionAnchor, offset)
            ElseIf modifiers.HasFlag(KeyModifiers.Control) Then
                Dim focused = vm.MoveCurrentByOffset(offset)
                _selectionAnchor = focused
            Else
                vm.SelectByOffset(offset)
                _selectionAnchor = vm.SelectedItem
            End If

            ' Bild auf und Bild ab landen auf dem ersten oder letzten Element, sobald sie ueber das
            ' Listenende hinausschiessen. In dem Fall direkt an den echten Rand springen statt ueber
            ' die Faustregel "schon sichtbar" weiter unten.
            Dim landedIdx = If(vm.SelectedItem IsNot Nothing, vm.Items.IndexOf(vm.SelectedItem), -1)
            If landedIdx = 0 Then
                Dispatcher.UIThread.Post(Sub() ScrollToExtreme(toEnd:=False), DispatcherPriority.Loaded)
            ElseIf landedIdx >= 0 AndAlso landedIdx = vm.Items.Count - 1 Then
                Dispatcher.UIThread.Post(Sub() ScrollToExtreme(toEnd:=True), DispatcherPriority.Loaded)
            Else
                Dispatcher.UIThread.Post(Sub() ScrollToSelectedItem(), DispatcherPriority.Loaded)
            End If
        End Sub

        Private Function GetNavigationOffset(key As Key) As Integer
            Select Case key
                Case Key.Right
                    Return 1
                Case Key.Left
                    Return -1
                Case Key.Down
                    If GetVm()?.IsWallView Then Return GetWallRowOffset(1)
                    Return If(GetVm()?.IsGroupView, GetGroupRowOffset(1), If(GetVm()?.IsGridView, GetGridColumnCount(), 1))
                Case Key.Up
                    If GetVm()?.IsWallView Then Return GetWallRowOffset(-1)
                    Return If(GetVm()?.IsGroupView, GetGroupRowOffset(-1), If(GetVm()?.IsGridView, -GetGridColumnCount(), -1))
                Case Else
                    Return 0
            End Select
        End Function

        ''' <summary>Eine Zeile auf oder ab in der Gruppenansicht. Die Spaltenzahl taugt dort nicht als
        ''' Versatz: die letzte Zeile einer Gruppe ist meist nur teilweise gefuellt, und die naechste
        ''' Zeile gehoert schon zur naechsten Gruppe.</summary>
        Private Function GetGroupRowOffset(rowDelta As Integer) As Integer
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.SelectedItem Is Nothing Then Return rowDelta
            Dim idx = vm.Items.IndexOf(vm.SelectedItem)
            If idx < 0 Then Return rowDelta
            Return vm.GroupRowNavigationOffset(idx, rowDelta)
        End Function

        ''' <summary>Dasselbe fuer die Fotowand: dort gibt es keinen festen Versatz je Zeile, weil
        ''' die Nachbarkachel oben je nach Spalte einen ganz anderen Abstand im Index hat. Das
        ''' ViewModel sucht sie deshalb ueber ihre Lage.</summary>
        Private Function GetWallRowOffset(rowDelta As Integer) As Integer
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.SelectedItem Is Nothing Then Return rowDelta
            Dim idx = vm.Items.IndexOf(vm.SelectedItem)
            If idx < 0 Then Return rowDelta
            Return vm.WallRowNavigationOffset(idx, rowDelta)
        End Function

        Private Function GetGridColumnCount() As Integer
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsTileView Then Return 1
            ' In der Gruppenansicht kommt die Spaltenzahl aus der Anordnung selbst - sie hat sie an
            ' einer wirklich gebauten Kachel gemessen. Eine zweite Rechnung liefe an ihr vorbei.
            If vm.IsGroupView Then Return vm.GroupColumns
            Dim scrollViewer = TileScrollViewer()
            Dim cols = 1
            Dim itemSlotHeight = 0.0
            GetGridLayoutMetrics(scrollViewer, vm, cols, itemSlotHeight)
            Return cols
        End Function

        Private Sub GetGridLayoutMetrics(scrollViewer As ScrollViewer, vm As GalleryViewModel, ByRef columns As Integer, ByRef itemSlotHeight As Double)
            columns = 1
            itemSlotHeight = If(vm IsNot Nothing, Math.Max(1, vm.GridItemSlotHeight), 1)
            If vm Is Nothing Then Return

            Dim viewportWidth = If(scrollViewer IsNot Nothing AndAlso scrollViewer.Viewport.Width > 0,
                                   scrollViewer.Viewport.Width, Bounds.Width)
            ' Der Kachelabstand gehoert in den Schluessel: er geht in Spaltenzahl und Zeilenhoehe ein,
            ' und ohne ihn bliebe der gemerkte Stand nach einer Aenderung der Einstellung stehen.
            If _cachedMetricsColumns > 0 AndAlso
               _cachedMetricsThumbnailSize = vm.ThumbnailSize AndAlso
               _cachedMetricsTileGap = vm.TileGap AndAlso
               _cachedMetricsCaptionRows = vm.TileCaptionRowCount AndAlso
               _cachedMetricsFontOffset = FontScaleService.CurrentOffset AndAlso
               Math.Abs(_cachedMetricsViewportWidth - viewportWidth) < 1.0 Then
                columns = _cachedMetricsColumns
                itemSlotHeight = _cachedMetricsSlotHeight
                Return
            End If

            Dim measuredColumns = 0
            Dim measuredSlotHeight = 0.0
            Dim measured = TryGetRenderedGridMetrics(scrollViewer, measuredColumns, measuredSlotHeight)
            itemSlotHeight = LatchSlotHeight(vm, If(measured, measuredSlotHeight, 0.0))
            If measured Then
                columns = Math.Max(1, measuredColumns)
                CacheGridLayoutMetrics(vm, viewportWidth, columns, itemSlotHeight)
                Return
            End If

            Dim itemsHost = scrollViewer?.GetVisualDescendants().
                OfType(Of Control)().
                FirstOrDefault(Function(c) TypeOf c Is ItemsControl OrElse TypeOf c Is ItemsRepeater)
            Dim availableWidth = If(itemsHost IsNot Nothing AndAlso itemsHost.Bounds.Width > 0,
                                    itemsHost.Bounds.Width,
                                    If(scrollViewer IsNot Nothing AndAlso scrollViewer.Viewport.Width > 0,
                                       scrollViewer.Viewport.Width - 30,
                                       Bounds.Width - 30))
            availableWidth = Math.Max(1, availableWidth)
            Dim itemWidth = Math.Max(1, vm.GridColumnPitch)
            columns = Math.Max(1, CInt(Math.Floor(availableWidth / itemWidth)))
            CacheGridLayoutMetrics(vm, viewportWidth, columns, itemSlotHeight)
        End Sub

        Private Sub CacheGridLayoutMetrics(vm As GalleryViewModel, viewportWidth As Double,
                                           columns As Integer, itemSlotHeight As Double)
            _cachedMetricsThumbnailSize = vm.ThumbnailSize
            _cachedMetricsTileGap = vm.TileGap
            _cachedMetricsCaptionRows = vm.TileCaptionRowCount
            _cachedMetricsViewportWidth = viewportWidth
            _cachedMetricsFontOffset = FontScaleService.CurrentOffset
            _cachedMetricsColumns = columns
            _cachedMetricsSlotHeight = itemSlotHeight
        End Sub

        ''' <summary>Die gemessene Zeilenhoehe halten und nur bei einer echten Aenderung uebernehmen.
        ''' Aus der Zeilenhoehe folgt die Gesamthoehe des Inhalts und damit der Scrollbereich. Wechselt
        ''' sie zwischen zwei Werten, springt am UNTEREN Ende der Scrollversatz mit: dort klemmt ihn der
        ''' ScrollViewer gegen die Gesamthoehe. Der veraenderte Versatz fuehrt zu einem anderen
        ''' Anzeigefenster, dessen Neuaufbau die naechste Messung wieder ins Leere laufen laesst (noch
        ''' keine Kachel vermessen, Rueckfall auf den Schaetzwert des ViewModels) - die Ansicht flackert
        ''' dann dauerhaft zwischen zwei Staenden. Deshalb gilt: einmal gemessen, bleibt der Wert stehen,
        ''' bis sich die Kachelgroesse aendert oder wirklich anders gemessen wird (Schriftgroesse). Ein
        ''' fehlgeschlagener Messversuch meldet 0 und aendert nichts.</summary>
        Private Function LatchSlotHeight(vm As GalleryViewModel, measuredSlotHeight As Double) As Double
            Dim estimate = Math.Max(1, vm.GridItemSlotHeight)
            If _latchedSlotThumbnailSize <> vm.ThumbnailSize OrElse _latchedSlotTileGap <> vm.TileGap OrElse
               _latchedSlotCaptionRows <> vm.TileCaptionRowCount Then
                _latchedSlotThumbnailSize = vm.ThumbnailSize
                _latchedSlotTileGap = vm.TileGap
                _latchedSlotCaptionRows = vm.TileCaptionRowCount
                _latchedSlotHeight = 0
            End If

            ' Ein Messwert weit ab vom Schaetzwert stammt aus einem halb fertigen Layout und wird
            ' verworfen; ein kleiner Unterschied zum gehaltenen Wert ist Rundung im Layout.
            If measuredSlotHeight > 0 AndAlso
               measuredSlotHeight >= estimate * 0.5 AndAlso measuredSlotHeight <= estimate * 2.0 Then
                If _latchedSlotHeight <= 0 OrElse Math.Abs(_latchedSlotHeight - measuredSlotHeight) >= 4.0 Then
                    _latchedSlotHeight = measuredSlotHeight
                End If
            End If

            Return If(_latchedSlotHeight > 0, Math.Max(1, _latchedSlotHeight), estimate)
        End Function

        ''' <summary>Spaltenzahl und Zeilenhoehe des RASTERS aus dem, was wirklich gezeichnet ist.
        ''' Die Gruppenansicht kommt hier nicht mehr vor: dort misst ihre eigene Anordnung, und dieser
        ''' Weg fuehrte sie in die Irre, sobald eine Kopfzeile zwischen zwei Kachelzeilen stand.</summary>
        Private Function TryGetRenderedGridMetrics(scrollViewer As ScrollViewer, ByRef columns As Integer, ByRef itemSlotHeight As Double) As Boolean
            columns = 0
            itemSlotHeight = 0
            If scrollViewer Is Nothing Then Return False

            Dim thumbBorders = scrollViewer.GetVisualDescendants().
                OfType(Of Border)().
                Where(Function(b) String.Equals(b.Name, "ThumbBorder", StringComparison.Ordinal) AndAlso b.Bounds.Width > 0 AndAlso b.Bounds.Height > 0).
                Select(Function(b)
                           Dim origin = b.TranslatePoint(New Avalonia.Point(0, 0), scrollViewer)
                           If Not origin.HasValue Then Return Nothing
                           Return New With {
                               .Border = b,
                               .X = origin.Value.X,
                               .Y = origin.Value.Y
                           }
                       End Function).
                Where(Function(x) x IsNot Nothing).
                OrderBy(Function(x) x.Y).
                ThenBy(Function(x) x.X).
                ToList()
            If thumbBorders.Count = 0 Then Return False

            Const tolerance As Double = 2.0
            Dim firstRowY = thumbBorders(0).Y

            Dim firstRow = thumbBorders.Where(Function(x) Math.Abs(x.Y - firstRowY) <= tolerance).ToList()
            columns = Math.Max(1, firstRow.Count)

            Dim nextRow = thumbBorders.FirstOrDefault(Function(x) x.Y > firstRowY + tolerance)
            If nextRow IsNot Nothing Then
                itemSlotHeight = nextRow.Y - firstRowY
            Else
                itemSlotHeight = thumbBorders(0).Border.Bounds.Height + 10.0
            End If

            Return itemSlotHeight > 0
        End Function

        Private Function GetVisibleRowCount() As Integer
            Dim vm = GetVm()
            If vm Is Nothing Then Return 1
            Dim scrollViewer = ActiveGalleryScrollViewer()
            Dim viewportHeight = If(scrollViewer IsNot Nothing AndAlso scrollViewer.Viewport.Height > 0,
                                    scrollViewer.Viewport.Height,
                                    Bounds.Height)
            ' Die Zeilenhoehe der LISTE, dieselbe Zahl wie in RefreshViewport und beim Sprung zu
            ' einem Eintrag. Weicht sie ab, rollt die Ansicht mit der einen und blaettert mit der
            ' anderen - sichtbar wird das erst als zu weiter Sprung bei BILD AUF und BILD AB.
            Dim itemHeight = ListItemSlotHeight
            If vm.IsGroupView Then
                ' Die Zeilenhoehe der Gruppenansicht steht in ihrer Zeilentabelle - gemessen von der
                ' eigenen Anordnung, nicht hier ausgerechnet.
                itemHeight = vm.GroupRowSlotHeight
            ElseIf vm.IsTileView Then
                Dim cols = 1
                GetGridLayoutMetrics(scrollViewer, vm, cols, itemHeight)
            End If
            Return Math.Max(1, CInt(Math.Floor(viewportHeight / itemHeight)))
        End Function

        ''' <summary>Versatz fuer eine ganze Seite. Die Richtung geht mit hinein, weil sie in der
        ''' Gruppenansicht nicht einfach umgedreht werden kann: nach oben liegen andere Gruppengrenzen
        ''' als nach unten.</summary>
        Private Function GetPageOffset(direction As Integer) As Integer
            Dim vm = GetVm()
            If vm Is Nothing Then Return direction
            Dim rows = GetVisibleRowCount()
            If vm.IsGroupView Then Return GetGroupRowOffset(rows * Math.Sign(direction))
            If vm.IsWallView Then Return GetWallRowOffset(rows * Math.Sign(direction))
            Return If(vm.IsGridView, rows * GetGridColumnCount(), rows) * Math.Sign(direction)
        End Function

        Private Function ClampNavigationOffset(vm As GalleryViewModel, offset As Integer) As Integer
            If vm Is Nothing OrElse vm.Items.Count = 0 OrElse offset = 0 Then Return offset
            Dim currentIndex = If(vm.SelectedItem IsNot Nothing, vm.Items.IndexOf(vm.SelectedItem), -1)
            If currentIndex < 0 Then Return offset
            If offset > 0 Then Return Math.Min(offset, vm.Items.Count - 1 - currentIndex)
            Return Math.Max(offset, -currentIndex)
        End Function

        ''' <summary>POS1 und ENDE, mit denselben Zusatztasten wie die Pfeile
        ''' (<see cref="HandleKeyboardNavigation"/>).</summary>
        Private Sub HandleHomeEndNavigation(vm As GalleryViewModel, toLast As Boolean, modifiers As KeyModifiers)
            If modifiers.HasFlag(KeyModifiers.Shift) AndAlso modifiers.HasFlag(KeyModifiers.Control) Then
                If _selectionAnchor Is Nothing Then _selectionAnchor = vm.SelectedItem
                _selectionAnchor = vm.AddRangeToEdge(_selectionAnchor, toLast)
            ElseIf modifiers.HasFlag(KeyModifiers.Shift) Then
                If _selectionAnchor Is Nothing Then _selectionAnchor = vm.SelectedItem
                If toLast Then
                    vm.ExtendSelectionToLast(_selectionAnchor)
                Else
                    vm.ExtendSelectionToFirst(_selectionAnchor)
                End If
            ElseIf modifiers.HasFlag(KeyModifiers.Control) Then
                Dim focused = If(toLast, vm.MoveCurrentToLast(), vm.MoveCurrentToFirst())
                _selectionAnchor = focused
            Else
                If toLast Then vm.SelectLast() Else vm.SelectFirst()
                _selectionAnchor = vm.SelectedItem
            End If
            Dispatcher.UIThread.Post(Sub() ScrollToExtreme(toLast), DispatcherPriority.Loaded)
        End Sub

        ' Pos1 und Ende muessen IMMER den echten ersten bzw. letzten Bildpunkt der Liste erreichen.
        ' Deshalb umgeht das hier die Faustregel "schon sichtbar" und springt direkt auf Versatz 0
        ' oder auf den Hoechstwert.
        Private Sub ScrollToExtreme(toEnd As Boolean)
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.Items Is Nothing OrElse vm.Items.Count = 0 Then Return
            ' Die Karte hat keinen Rollbereich.
            If vm.IsMapView Then Return

            ' GRUPPEN UND FOTOWAND gehen denselben Weg: beide rechnen ihre Gesamthoehe aus einer
            ' Tabelle und melden sie von Anfang an endgueltig. Die Fotowand fiel hier frueher in den
            ' Listenzweig und rollte den unsichtbaren Listen-ScrollViewer - POS1 und ENDE taten
            ' nichts (Nutzerbefund).
            If vm.IsGroupView OrElse vm.IsWallView Then
                Dim scrollViewer = TileScrollViewer()
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Dim viewHeight = scrollViewer.Bounds.Height
                ' Die Gesamthoehe steht in der Zeilentabelle und ist von Anfang an die endgueltige;
                ' es reicht, einen noch offenen Messdurchgang abzuwarten.
                scrollViewer.UpdateLayout()
                Dim targetY = If(toEnd, Math.Max(0.0, scrollViewer.Extent.Height - viewHeight), 0.0)
                scrollViewer.Offset = New Avalonia.Vector(0, targetY)
                Return
            End If

            If vm.IsGridView Then
                Dim scrollViewer = TileScrollViewer()
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Dim cols = 1
                Dim itemSlotHeight = 0.0
                GetGridLayoutMetrics(scrollViewer, vm, cols, itemSlotHeight)
                Dim totalRows = CInt(Math.Ceiling(vm.Items.Count / CDbl(cols)))
                Dim viewHeight = scrollViewer.Bounds.Height
                Dim windowRows = CInt(Math.Ceiling(viewHeight / itemSlotHeight)) + 4

                If toEnd Then
                    Dim windowFirstRow = Math.Max(0, totalRows - windowRows)
                    vm.SetDisplayWindow(windowFirstRow * cols, vm.Items.Count - 1, itemSlotHeight, cols)
                Else
                    vm.SetDisplayWindow(0, Math.Min(vm.Items.Count - 1, (windowRows * cols) - 1), itemSlotHeight, cols)
                End If
                scrollViewer.UpdateLayout()
                Dim targetY = If(toEnd, Math.Max(0.0, scrollViewer.Extent.Height - viewHeight), 0.0)
                scrollViewer.Offset = New Avalonia.Vector(0, targetY)
            Else
                Dim scrollViewer = Me.FindControl(Of ScrollViewer)("GalleryListScrollViewer")
                If scrollViewer Is Nothing OrElse scrollViewer.Bounds.Height <= 0 Then Return

                Const itemSlotHeight As Double = ListItemSlotHeight
                Dim viewHeight = scrollViewer.Bounds.Height
                Dim windowItems = CInt(Math.Ceiling(viewHeight / itemSlotHeight)) + 8

                If toEnd Then
                    Dim windowFirst = Math.Max(0, vm.Items.Count - windowItems)
                    vm.SetDisplayWindow(windowFirst, vm.Items.Count - 1, itemSlotHeight, 1)
                Else
                    vm.SetDisplayWindow(0, Math.Min(vm.Items.Count - 1, windowItems), itemSlotHeight, 1)
                End If
                scrollViewer.UpdateLayout()
                Dim targetY = If(toEnd, Math.Max(0.0, scrollViewer.Extent.Height - viewHeight), 0.0)
                scrollViewer.Offset = New Avalonia.Vector(0, targetY)
            End If
        End Sub

        ''' <summary>Der unbenannte Weg hinein: Doppelklick auf die Kachel, Eingabetaste, Play-Badge.
        ''' NUR hier gilt die Einstellung „Bild aus der Galerie öffnet mit".</summary>
        Private Sub OpenGalleryItem(item As ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return

            If item.IsFolder Then
                vm.NavigateToFolder(item.FilePath)
                SelectFolderInTree(item.FilePath)
            ElseIf ShouldOpenInEditor(item) Then
                vm.OpenSelectedInEditor()
            Else
                vm.OpenSelectedInViewer()
            End If
        End Sub

        ''' <summary>Der benannte Weg: „Anzeigen" im Kontext- und Fußmenü und das Auge auf der
        ''' Kachel. Der Eintrag sagt, wohin es geht, also geht es dorthin - die Einstellung hat hier
        ''' nichts zu entscheiden (Nutzerbefund: beide landeten im Editor, sobald die
        ''' Einstellung auf Editor stand). Wer bearbeiten will, hat daneben „Bearbeiten".</summary>
        Private Sub OpenGalleryItemInViewer(item As ImageItem)
            Dim vm = GetVm()
            If vm Is Nothing OrElse item Is Nothing Then Return

            If item.IsFolder Then
                vm.NavigateToFolder(item.FilePath)
                SelectFolderInTree(item.FilePath)
            Else
                vm.OpenSelectedInViewer()
            End If
        End Sub

        ''' <summary>Womit ein Bild geoeffnet wird, wenn der Weg hinein nichts anderes sagt -
        ''' Doppelklick, Eingabetaste, Play-Badge. Videos gehen immer in den Betrachter: der Editor
        ''' kann sie nicht, und ein leerer Editor waere schlechter als eine Einstellung, die einmal
        ''' nicht greift.</summary>
        Private Shared Function ShouldOpenInEditor(item As ImageItem) As Boolean
            If item Is Nothing OrElse item.IsVideoFile Then Return False
            Return AppSettingsService.Load().GalleryOpenTarget = "Editor"
        End Function

        ''' <summary>Selektiert und expandiert den Ordner im Baum. Bewusst OHNE Auto-Scrollen: das
        ''' Nachziehen in die Mitte bei jeder Navigation stoerte (Nutzer-Feedback) - nur das initiale
        ''' Anzeigen der TreeView stellt Sichtbarkeit her (RestoreFolderTreeSelection).
        '''
        ''' Gleicht die Baummarkierung an den bereits gewechselten Ordner an (laeuft ueber
        ''' CurrentFolder-PropertyChanged, also NACH der Navigation). Das ist ein Wiederherstellen,
        ''' keine Nutzer-Navigation - deshalb unter _restoringFolderTreeSelection, damit
        ''' OnFolderTreeSelectionChanged nicht erneut navigiert UND den Seitenleisten-Tab nicht auf
        ''' "Ordner" umreisst. Genau das passierte beim Klick auf einen Ordner-Favoriten: die Ansicht
        ''' wechselte korrekt, aber der Tab sprang von Favoriten weg.</summary>
        Private Async Sub SelectFolderInTree(folderPath As String)
            Try
                Dim vm = GetVm()
                If vm Is Nothing OrElse String.IsNullOrEmpty(folderPath) Then Return

                ' Der Weg dorthin wird im Hintergrund gelesen. Nothing heisst auch: inzwischen ist
                ' etwas anderes ausgewaehlt, dann bleibt dessen Markierung stehen.
                Dim node = Await vm.RevealFolderAsync(folderPath)
                If node Is Nothing OrElse GetVm() IsNot vm Then Return
                RestoreFolderTreeSelection(Me.FindControl(Of TreeView)("FolderTreeView"), node, bringIntoView:=False)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("GalleryView.SelectFolderInTree", ex)
            End Try
        End Sub

        ''' Avalonias TreeView scrollt eine per Code gesetzte SelectedItem nur dann automatisch ins
        ''' Sichtfeld, wenn der zugehörige TreeViewItem-Container zum Zeitpunkt der Zuweisung bereits
        ''' realisiert ist. Direkt nach dem Aufklappen der Vorfahren ist das noch nicht der Fall (Layout
        ''' läuft erst beim nächsten Layout-Pass) - daher hier per Post (niedrige Priorität, nach Layout)
        ''' im Visual Tree nach dem passenden Container suchen. Statt des Standard-BringIntoView (das nur
        ''' minimal an den Rand scrollt) wird der Eintrag vertikal MITTIG im sichtbaren Bereich platziert.
        Private Sub BringTreeItemIntoView(tree As TreeView, item As Object)
            If tree Is Nothing OrElse item Is Nothing Then Return
            Dispatcher.UIThread.Post(Sub()
                                          Dim container = FindTreeViewItemForData(tree, item)
                                          If container IsNot Nothing Then CenterTreeItemInScrollViewer(tree, container)
                                      End Sub, DispatcherPriority.Background)
        End Sub

        Private Function FindTreeViewItemForData(root As Visual, item As Object) As TreeViewItem
            For Each child In root.GetVisualChildren()
                Dim tvi = TryCast(child, TreeViewItem)
                If tvi IsNot Nothing AndAlso tvi.DataContext Is item Then Return tvi
                Dim found = FindTreeViewItemForData(child, item)
                If found IsNot Nothing Then Return found
            Next
            Return Nothing
        End Function

        ''' Position wird relativ zu "tree" (nicht zum ScrollViewer) berechnet: der ScrollViewer
        ''' clippt/verschiebt nur die Anzeige, sein Kind (TreeView) selbst wird weiterhin in voller,
        ''' ungescrollter Höhe angeordnet - TranslatePoint dorthin liefert also die absolute Position
        ''' innerhalb des Gesamtinhalts, unabhängig vom aktuellen Scroll-Offset (kein Doppel-Zählen).
        Private Sub CenterTreeItemInScrollViewer(tree As TreeView, container As Control)
            Dim scrollViewer = tree.GetVisualAncestors().OfType(Of ScrollViewer)().FirstOrDefault()
            If scrollViewer Is Nothing OrElse scrollViewer.Viewport.Height <= 0 Then
                container.BringIntoView()
                Return
            End If

            Dim topLeft = container.TranslatePoint(New Avalonia.Point(0, 0), tree)
            If Not topLeft.HasValue Then
                container.BringIntoView()
                Return
            End If

            Dim viewportHeight = scrollViewer.Viewport.Height
            Dim itemHeight = container.Bounds.Height
            ' Bereits komplett sichtbar? Dann NICHT scrollen - es soll nur Sichtbarkeit
            ' sichergestellt werden, kein Zwangs-Zentrieren (Nutzer-Feedback).
            Dim currentOffset = scrollViewer.Offset.Y
            If topLeft.Value.Y >= currentOffset AndAlso
               topLeft.Value.Y + itemHeight <= currentOffset + viewportHeight Then
                Return
            End If
            Dim desiredY = topLeft.Value.Y - (viewportHeight / 2) + (itemHeight / 2)
            Dim maxY = Math.Max(0.0, scrollViewer.Extent.Height - viewportHeight)
            desiredY = Math.Max(0.0, Math.Min(maxY, desiredY))
            scrollViewer.Offset = New Avalonia.Vector(scrollViewer.Offset.X, desiredY)
        End Sub

        Private Shared Function NormalizePath(path As String) As String
            If String.IsNullOrEmpty(path) Then Return ""
            Try
                Dim fullPath = IO.Path.GetFullPath(path)
                Dim trimmed = fullPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                Return If(String.IsNullOrEmpty(trimmed), fullPath, trimmed)
            Catch
                Dim trimmed = path.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                Return If(String.IsNullOrEmpty(trimmed), path, trimmed)
            End Try
        End Function
    End Class

End Namespace
