Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Primitives
Imports Avalonia.Input
Imports Avalonia.Input.Platform
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Controls
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports FerrumPix.ViewModels
Imports System.ComponentModel
Imports System.Threading.Tasks

Namespace Views

    Public Class ViewerView
        Inherits UserControl
        Implements IModeView

        Private _subscribedVm As ViewerViewModel
        Private _isAttached As Boolean = False
        Private _isPanningImage As Boolean
        Private _panStartPoint As Point
        Private _panStartOffset As Vector
        Private _isCropDragging As Boolean
        Private _cropDragMoved As Boolean
        Private _cropDragStartNorm As Point
        Private _cropDragCurrentNorm As Point
        Private _suppressNextImageContextMenu As Boolean = False
        Private Const CropDragMinPixels As Double = 12
        Private Const FullscreenVideoControlsIdleMs As Integer = 2200
        Private Const FullscreenVideoCursorPollMs As Integer = 120
        Private ReadOnly _fullscreenVideoControlsHideTimer As DispatcherTimer
        Private ReadOnly _fullscreenVideoCursorPollTimer As DispatcherTimer
        Private _fullscreenVideoControlsVisible As Boolean = True
        Private _lastFullscreenCursorPosition As PixelPoint?
        Private ReadOnly _filmstripController As FilmstripInteractionController

        ' Das macOS-Trackpad liefert pro Geste mehrere Wheel-Events. 20 % bleibt dort noch gut
        ' steuerbar, ohne die Eingabe künstlich zu verzögern; die anderen Plattformen behalten
        ' ihren bisherigen 25-%-Schritt.
        Private Shared ReadOnly Property WheelZoomFactor As Double
            Get
                Return If(OperatingSystem.IsMacOS(), 1.2, 1.25)
            End Get
        End Property
        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            _fullscreenVideoControlsHideTimer = New DispatcherTimer With {
                .Interval = TimeSpan.FromMilliseconds(FullscreenVideoControlsIdleMs)
            }
            _fullscreenVideoCursorPollTimer = New DispatcherTimer With {
                .Interval = TimeSpan.FromMilliseconds(FullscreenVideoCursorPollMs)
            }
            AddHandler _fullscreenVideoControlsHideTimer.Tick, AddressOf OnFullscreenVideoControlsIdle
            AddHandler _fullscreenVideoCursorPollTimer.Tick, AddressOf OnFullscreenVideoCursorPoll
            _filmstripController = New FilmstripInteractionController(Me, New ViewportThumbnailTracker(),
                Function() GetVm()?.FilmstripItems,
                Function() If(GetVm() Is Nothing, -1, GetVm().CurrentFilmstripIndex))
            _filmstripController.KeepSelectionCentered = Function() GetVm() IsNot Nothing AndAlso GetVm().FilmstripKeepSelectionCentered
            AddHandler DataContextChanged, AddressOf HandleDataContextChanged
            ' Im Tunnel: ein Knopf der Leiste mit Fokus naehme ENTER sonst als Klick auf sich.
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf OnCropKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel)
            ContextMenuAttachment.Attach(Me.FindControl(Of Grid)("ViewerRootGrid"), AddressOf OnContextRequested)
            EnableFileDrop()
            AddHandler Loaded, Sub(s, e)
                                   Me.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf OnPointerWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel)
                                   Me.AddHandler(InputElement.PointerMovedEvent, AddressOf OnGlobalPointerActivity, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo:=True)
                                   Me.AddHandler(InputElement.PointerPressedEvent, AddressOf OnGlobalPointerActivity, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo:=True)
                                   UpdateInfoSidebarLayoutState()
                                   _filmstripController.AttachTo(Me.FindControl(Of ListBox)("FilmstripListBox"))
                                   _filmstripController.QueueThumbnailRefresh()
                                   Dispatcher.UIThread.Post(Sub() _filmstripController.RefreshThumbnails(), DispatcherPriority.Background)

                                   ' RoundSlider markt PointerReleased in seiner eigenen Klassen-Behandlung bereits
                                   ' als "Handled" (siehe Controls/RoundSlider.vb) - ein normal per XAML angehängter
                                   ' Instanz-Handler würde dadurch riskieren, nie aufgerufen zu werden. handledEventsToo:=True
                                   ' erzwingt den Aufruf unabhängig davon.
                                   Dim seekSlider = Me.FindControl(Of Control)("VideoSeekSlider")
                                   If seekSlider IsNot Nothing Then
                                       seekSlider.AddHandler(InputElement.PointerPressedEvent, AddressOf OnVideoSeekSliderPointerPressed,
                                                              Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo:=True)
                                       seekSlider.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnVideoSeekSliderPointerReleased,
                                                              Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo:=True)
                                       seekSlider.AddHandler(InputElement.PointerCaptureLostEvent, AddressOf OnVideoSeekSliderCaptureLost,
                                                              Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo:=True)
                                       seekSlider.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf OnVideoSeekSliderWheel,
                                                              Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo:=True)
                                   End If
                                   UpdateVideoPlaybackBarVisibility()
                               End Sub
            AddHandler Unloaded, Sub(s, e) StopFullscreenVideoControlTimers()
        End Sub

        Private Function GetVm() As ViewerViewModel
            Return TryCast(DataContext, ViewerViewModel)
        End Function

        ''' <summary>Der Tooltip eines Filmstreifen-Bildes geht auf: jetzt, und nur fuer dieses
        ''' Bild, die Katalogwerte fuer seine Angaben holen.</summary>
        Public Sub OnFilmstripItemToolTipOpening(sender As Object, e As CancelRoutedEventArgs)
            TryCast(TryCast(sender, Control)?.DataContext, ImageItem)?.EnsureCatalogCaptionLoaded()
        End Sub

        ''' <summary>Verlaesst die Maus das Bild, geht sein Tooltip sofort zu. Die Bilder liegen
        ''' dicht an dicht; blieb er offen, bekam das Nachbarbild keinen eigenen.</summary>
        Public Sub OnFilmstripItemPointerExited(sender As Object, e As PointerEventArgs)
            Dim control = TryCast(sender, Control)
            If control IsNot Nothing Then ToolTip.SetIsOpen(control, False)
        End Sub

        Public Sub OnFilmstripItemPressed(sender As Object, e As PointerPressedEventArgs)
            Dim border = TryCast(sender, Border)
            If border Is Nothing Then Return
            Dim item = TryCast(border.DataContext, ImageItem)
            If item Is Nothing Then Return
            If e.GetCurrentPoint(Nothing).Properties.IsMiddleButtonPressed Then
                _filmstripController.ShowPreview(item)
                e.Handled = True
                Return
            End If
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Auch im Vergleich der normale Weg: LoadPathAt entscheidet dort, dass die RECHTE
            ' Flaeche weiterblaettert. Ein zweiter Sonderfall hier waere eine Gabelung, die beim
            ' naechsten Umbau auseinanderlaeuft.
            vm.NavigateToItem(item)
            Me.Focus()
        End Sub

        ''' <summary>Ausschnitt koppeln oder entkoppeln. Beim EINKOPPELN wird der Versatz jeder
        ''' Flaeche gegen die fokussierte gemerkt und bleibt beim Ziehen und Zoomen erhalten
        ''' (<see cref="RememberCompareShifts"/>): so liegen zwei Aufnahmen aus der Hand, die man
        ''' entkoppelt zurechtgeschoben hat, danach deckungsgleich. Ohne Versatz zieht die
        ''' fokussierte Flaeche die anderen wie beim Verschieben auf ihren Ausschnitt.</summary>
        Public Sub OnToggleCompareViewportLinkClick(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            vm.IsCompareViewportLinked = Not vm.IsCompareViewportLinked
            ForgetCompareShifts()
            If Not vm.IsCompareViewportLinked Then Return
            If RememberCompareShifts(vm) Then Return
            Dim fuehrend = CompareScrollAt(vm.FocusedComparePane)
            If fuehrend IsNot Nothing Then OnCompareScrollChanged(fuehrend, Nothing)
        End Sub

        ' ── Die Flaechen des Vergleichs ──────────────────────────────────────────
        '
        ' Vier ComparePaneView auf der Buehne (ComparePane0 bis ComparePane3), sichtbar zwei oder
        ' vier. Was allen gemeinsam ist (Fokus, Ziehen, Zoom am Zeiger, Spiegeln des Ausschnitts,
        ' Masse zum Zoom), steht hier und greift ueber diese Helfer auf ihre Rollbereiche zu.

        ''' <summary>Alle vier Flaechen in ihrer Reihenfolge; leer, solange die Buehne nicht steht.</summary>
        Private Function ComparePaneViews() As List(Of ComparePaneView)
            Dim result As New List(Of ComparePaneView)()
            For index = 0 To 3
                Dim view = Me.FindControl(Of ComparePaneView)("ComparePane" & index.ToString(Globalization.CultureInfo.InvariantCulture))
                If view IsNot Nothing Then result.Add(view)
            Next
            Return result
        End Function

        ''' <summary>Die Rollbereiche der Flaechen, die gerade zur Buehne gehoeren.</summary>
        Private Function VisibleCompareScrolls() As List(Of ScrollViewer)
            Dim result As New List(Of ScrollViewer)()
            For Each view In ComparePaneViews()
                Dim pane = view.Pane
                Dim scroll = view.Scroll
                If pane IsNot Nothing AndAlso pane.IsVisible AndAlso scroll IsNot Nothing Then result.Add(scroll)
            Next
            Return result
        End Function

        Private Function CompareScrollAt(index As Integer) As ScrollViewer
            Dim views = ComparePaneViews()
            If index < 0 OrElse index >= views.Count Then Return Nothing
            Return views(index).Scroll
        End Function

        ''' <summary>Zu welcher Flaeche ein Rollbereich gehoert; -1, wenn zu keiner.</summary>
        Private Function ComparePaneIndexOf(scroll As ScrollViewer) As Integer
            If scroll Is Nothing Then Return -1
            Dim views = ComparePaneViews()
            For index = 0 To views.Count - 1
                If Object.ReferenceEquals(views(index).Scroll, scroll) Then Return index
            Next
            Return -1
        End Function

        ''' <summary>Das Fussmenue zeigen. Wie in der Galerie ueber die Schaltflaeche statt ueber
        ''' einen Rechtsklick: ein Rechtsklick ist nicht auf jedem Geraet bequem.</summary>
        Private Sub OnFooterMenuButtonClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            ' Es gibt nur EIN Menue je Ansicht, und es haengt an der Wurzel. Die Schaltflaeche
            ' oeffnet dasselbe wie ein Rechtsklick und meldet nur den Aufrufort.
            Dim vm = GetVm()
            Dim menu = Me.FindControl(Of ContextMenu)("ViewerKontextMenu")
            If menu Is Nothing OrElse button Is Nothing OrElse vm Is Nothing Then Return

            vm.ContextSite = MenuSite.ViewerFooter
            vm.ContextItems = ContextTarget.Affected(Nothing, Nothing, StageItem(vm))
            PrepareContextActions(vm)

            ' Open(control) besteht darauf, dass control GENAU das Element ist, an dem das Menue
            ' haengt - das ist hier die Fussleiste, nicht die Schaltflaeche. Der parameterlose
            ' Aufruf oeffnet am angehaengten Element; die Lage steuert PlacementTarget.
            menu.PlacementTarget = button
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft
            menu.Open()
            e.Handled = True
        End Sub

        ''' <summary>Menues entstehen erst beim Oeffnen und verpassen den einmaligen
        ''' Fenster-Durchlauf der Lokalisierung - deshalb hier ihren eigenen Unterbaum. Die Eintraege
        ''' kommen als Daten und tragen ihre Beschriftung bereits uebersetzt; beim Oeffnen einmal neu
        ''' lesen lassen, damit ein Sprachwechsel ankommt.</summary>
        Private Sub OnLocalizedMenuOpened(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            Dim menu = TryCast(sender, Avalonia.LogicalTree.ILogical)
            If menu IsNot Nothing Then LocalizationService.ApplyTo(menu)
        End Sub

        ''' <summary>Den Zwischenablage-Haken des ViewModels fuellen. Muss hier passieren: die
        ''' Zwischenablage haengt am TopLevel, das ViewModel kommt nicht daran. Ohne das waere
        ''' "Pfad kopieren" ein Eintrag, den es gibt und der nichts tut.</summary>
        Private Sub SetClipboardHook()
            Dim vm = TryCast(DataContext, ViewerViewModel)
            If vm Is Nothing Then Return
            vm.CopyPathToClipboard = Async Sub(path)
                                          Try
                                              If String.IsNullOrEmpty(path) Then Return
                                              Dim owner = TopLevel.GetTopLevel(Me)
                                              If owner?.Clipboard IsNot Nothing Then Await owner.Clipboard.SetTextAsync(path)
                                          Catch ex As Exception
                                              DiagnosticLogService.LogException("Viewer.CopyPath", ex)
                                          End Try
                                      End Sub
        End Sub


        ''' <summary>Die Eintraege fuer den eben gesetzten Aufrufort bauen, BEVOR das Menue aufgeht.
        ''' In Opened war es zu spaet: das Menue ist dann schon bemessen, und die neue Liste kam in
        ''' ein Fenster der alten Groesse (siehe App.ResizeContextMenusToTheirContent).</summary>
        Private Sub PrepareContextActions(vm As ViewerViewModel)
            SetClipboardHook()
            vm.RefreshContextActions()
        End Sub

        ''' <summary>Rechtsklick irgendwo im Betrachter. EIN Handler fuer alle drei Aufruforte:
        ''' Buehne, Filmstreifen und Fusszeile. Wo geklickt wurde, entscheidet sich hier, und die
        ''' betroffenen Elemente kommen aus <see cref="ContextTarget"/> - der einen Stelle, die das
        ''' fuer die ganze Anwendung beantwortet.</summary>
        Private Sub OnContextRequested(sender As Object, e As Avalonia.Input.ContextRequestedEventArgs)
            ' Nach einem Zoom mit gehaltener rechter Taste ist KEIN Menue gemeint. Das Merkmal war
            ' laengst gesetzt und wurde bisher nie ausgewertet.
            If _suppressNextImageContextMenu Then
                _suppressNextImageContextMenu = False
                e.Handled = True
                Return
            End If

            Dim vm = GetVm()
            Dim menu = Me.FindControl(Of ContextMenu)("ViewerKontextMenu")
            If vm Is Nothing OrElse menu Is Nothing Then Return
            ' Beim Zuschneiden verschiebt die rechte Taste nur den Ausschnitt.
            If vm.IsCropping Then
                e.Handled = True
                Return
            End If

            Dim filmstrip = Me.FindControl(Of ListBox)("FilmstripListBox")
            Dim hit = ContextTarget.UnderPointer(e, filmstrip)

            ' Ein Rechtsklick im Filmstreifen meint DIESES Bild. Die Kommandos des Betrachters
            ' arbeiten aber alle auf dem Bild der Buehne - es reicht also nicht, das getroffene
            ' Element zu kennen, es muss auch das aktuelle werden. Genauso verhaelt sich die
            ' Galerie, wo ein Rechtsklick daneben die Auswahl umsetzt.
            If hit IsNot Nothing AndAlso Not Object.ReferenceEquals(hit, StageItem(vm)) Then
                vm.NavigateToItem(hit)
            End If

            Dim stage = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
            Dim onStage = hit Is Nothing AndAlso PointerIsWithin(e, stage)

            vm.ContextSite = If(hit IsNot Nothing, MenuSite.ViewerFilmstrip,
                                If(onStage, MenuSite.ViewerStage, MenuSite.ViewerFooter))
            vm.ContextItems = ContextTarget.Affected(hit, Nothing, StageItem(vm))
            PrepareContextActions(vm)

            ' NICHT selbst oeffnen und NICHT als behandelt melden: das Menue haengt am selben
            ' Element und oeffnet sich gleich nach diesem Handler von allein - siehe
            ' ContextMenuAttachment. Die Lage muss zurueckgesetzt werden, weil die Schaltflaeche
            ' in der Fusszeile sie vorher auf eine feste Kante gestellt haben kann.
            menu.PlacementTarget = Nothing
            menu.Placement = PlacementMode.Pointer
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

        ''' <summary>Das Bild auf der Buehne als Element - der Rueckfall, wenn der Klick keine
        ''' Kachel getroffen hat.</summary>
        Private Function StageItem(vm As ViewerViewModel) As ImageItem
            Return vm?.StageItem()
        End Function

        Public Sub OnSwapComparePanesClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.SwapComparePanes()
        End Sub

        Public Sub OnTogglePinClick(sender As Object, e As RoutedEventArgs)
            GetVm()?.TogglePin()
        End Sub

        Public Sub OnToggleFilmstripClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            If mainVm Is Nothing OrElse mainVm.Settings Is Nothing Then Return
            mainVm.Settings.ViewerShowFilmstrip = Not mainVm.Settings.ViewerShowFilmstrip
        End Sub

        Public Sub OnGlobalPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If e.InitialPressMouseButton = MouseButton.Middle Then
                _filmstripController.HidePreview()
            End If
        End Sub

        Public Sub OnGlobalPointerActivity(sender As Object, e As PointerEventArgs)
            NoteFullscreenVideoControlsActivity()
            UpdateFullscreenFilmstripEdge(e)
        End Sub

        Public Sub OnVideoInputPointerPressed(sender As Object, e As PointerPressedEventArgs)
            NoteFullscreenVideoControlsActivity()
        End Sub

        Public Shadows Sub OnKeyDown(sender As Object, e As KeyEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If PlatformShortcutService.IsInputFieldSource(e.Source) Then Return
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)

            ' Beim Zuschneiden gehoeren die Tasten dem Rahmen (ENTER und ESC: OnCropKeyDown). Uebrig
            ' bleiben Zoom, Verschieben des Ausschnitts und die Info-Leiste.
            If vm.IsCropping Then
                If Not HandleCropViewKey(vm, e) AndAlso e.Key = Key.Tab Then Return
                e.Handled = True
                Return
            End If

            If mainVm IsNot Nothing AndAlso mainVm.IsFullscreen AndAlso (e.Key = Key.Escape OrElse e.Key = Key.Back) Then
                mainVm.ExitFullscreen()
                e.Handled = True
                Return
            End If

            If e.Key <> Key.Escape Then
                NoteFullscreenVideoControlsActivity()
            End If

            If mainVm IsNot Nothing AndAlso mainVm.IsFullscreen AndAlso HandleFullscreenZoomKey(e.Key, e.KeyModifiers) Then
                e.Handled = True
                Return
            End If

            If PlatformShortcutService.IsMacOS AndAlso
               PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) Then
                Select Case e.Key
                    Case Key.R
                        If e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                            vm.RotateRightCommand.Execute(Nothing)
                        Else
                            vm.RotateLeftCommand.Execute(Nothing)
                        End If
                        e.Handled = True
                        Return
                    Case Key.I
                        vm.ToggleInfoSidebarCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                End Select
            End If

            If PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) Then
                Select Case e.Key
                    Case Key.Left
                        ' Drehen liegt auf Strg+Pfeil (in Betrachter und Editor gleich),
                        ' damit Strg+R wie in der Galerie „Bildgröße ändern" öffnet.
                        vm.RotateLeftCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                    Case Key.Right
                        vm.RotateRightCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                    Case Key.I
                        vm.ToggleInfoSidebarCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                    Case Key.E
                        vm.EditCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                End Select
            End If

            ' I und E gibt es auch als BLANKEN Buchstaben, nicht nur mit Strg. Im Betrachter liegt
            ' eine Hand ohnehin auf der Tastatur, und beide sind sofort wieder umkehrbar: die
            ' Info-Leiste schaltet zurück, aus dem Editor führt Esc heraus. Ein Eingabefeld hat den
            ' Handler ganz oben schon verlassen; der ausdrückliche Vergleich auf KeinModifikator
            ' hält zusätzlich Alt- und Umschalt-Kombinationen heraus.
            If e.KeyModifiers = KeyModifiers.None Then
                Select Case e.Key
                    Case Key.I
                        vm.ToggleInfoSidebarCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                    Case Key.E
                        vm.EditCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                    Case Key.Z
                        ' Zwischen 100 Prozent und Einpassen. Nicht auf der 1: die blanken Ziffern
                        ' setzen in allen drei Ansichten die Bewertung.
                        vm.ToggleActualZoom()
                        ApplyImageFitMode()
                        e.Handled = True
                        Return
                    Case Key.K
                        ' Fokus-Peaking. K, weil P druckt, F einpasst und X verwirft.
                        vm.ToggleFocusPeakingCommand.Execute(Nothing)
                        e.Handled = True
                        Return
                End Select
            End If

            ' SHIFT+PFEIL verschiebt den Ausschnitt eines vergroesserten Bildes. Die blanken Pfeile
            ' blaettern und STRG+PFEIL dreht - deshalb SHIFT, und deshalb steht diese Weiche VOR dem
            ' Blaettern darunter, das die Zusatztasten nicht prueft.
            Dim panDirectionValue = PanDirection(e.Key, e.KeyModifiers)
            If panDirectionValue.HasValue Then
                PanBy(panDirectionValue.Value)
                e.Handled = True
                Return
            End If

            ' TAB wechselt im Vergleich das aktive Feld, mit SHIFT rueckwaerts. Sonst bleibt die
            ' Taste, was sie ist.
            If e.Key = Key.Tab AndAlso vm.IsCompareMode AndAlso
               (e.KeyModifiers = KeyModifiers.None OrElse e.KeyModifiers = KeyModifiers.Shift) Then
                vm.FocusNextComparePane(backward:=e.KeyModifiers = KeyModifiers.Shift)
                e.Handled = True
                Return
            End If

            ' ALT+1 bis ALT+4 machen im Vergleich ein Feld direkt aktiv. Mit ALT, weil die blanken
            ' Ziffern bewerten und SHIFT+Ziffer das Farbetikett setzt. Ein Feld, das es bei zwei
            ' Feldern nicht gibt oder das leer ist, nimmt den Fokus nicht an (das entscheidet das
            ' ViewModel); die Taste gilt dann trotzdem als verbraucht.
            If vm.IsCompareMode AndAlso e.KeyModifiers = KeyModifiers.Alt Then
                Dim paneIndex = -1
                Select Case e.Key
                    Case Key.D1, Key.NumPad1 : paneIndex = 0
                    Case Key.D2, Key.NumPad2 : paneIndex = 1
                    Case Key.D3, Key.NumPad3 : paneIndex = 2
                    Case Key.D4, Key.NumPad4 : paneIndex = 3
                End Select
                If paneIndex >= 0 Then
                    vm.FocusedComparePane = paneIndex
                    e.Handled = True
                    Return
                End If
            End If

            ' HOCH und RUNTER blaettern wie LINKS und RECHTS: im Betrachter steht nur ein Bild, die
            ' Pfeile haben keine zweite Richtung, nach der man sich bewegen koennte.
            Select Case e.Key
                Case Key.Left, Key.Up, Key.PageUp
                    vm.PreviousCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.Right, Key.Down, Key.PageDown
                    vm.NextCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.Home, Key.End
                    If e.KeyModifiers = KeyModifiers.None Then
                        vm.NavigateToEdge(e.Key = Key.End)
                        e.Handled = True
                    End If
                Case Key.Add, Key.OemPlus
                    vm.ZoomIn()
                    e.Handled = True
                Case Key.Subtract, Key.OemMinus
                    vm.ZoomOut()
                    e.Handled = True
                ' Einpassen liegt auf F und NICHT mehr auf der 0: die blanken Ziffern setzen in
                ' allen drei Ansichten die Bewertung, und die 0 nimmt sie weg.
                Case Key.F
                    vm.ZoomFitCommand.Execute(Nothing)
                    ApplyImageFitMode()
                    e.Handled = True
                Case Key.Delete
                    ' Im Vergleich stehen zwei Bilder nebeneinander - welches die Taste traefe,
                    ' waere nicht ablesbar. Loeschen ist nicht umkehrbar, also lieber nichts tun.
                    If vm.CanDeleteCurrent Then
                        vm.DeleteCurrentCommand.Execute(Nothing)
                        e.Handled = True
                    End If
                Case Key.F2
                    vm.RenameCurrentCommand.Execute(Nothing)
                    e.Handled = True
                Case Key.Return, Key.Enter
                    ' Nur im Ordnervergleich: das Bild des aktiven Felds behalten, die uebrigen der
                    ' Gruppe loeschen (mit Rueckfrage). ENTER, weil es "dieses nehmen" heisst und im
                    ' Betrachter sonst frei ist; ENTF bleibt im Vergleich gesperrt, und SHIFT+ENTF
                    ' liest sich anderswo als endgueltiges Loeschen.
                    If vm.IsFolderCompare AndAlso e.KeyModifiers = KeyModifiers.None Then
                        vm.KeepFocusedComparePaneDeleteOthers()
                        e.Handled = True
                    End If
                Case Key.Space
                    ' Im Vergleich wechselt die Leertaste das Bezugsbild (bei zwei Feldern tauschen
                    ' die Seiten, bei vier wird das aktive Feld der neue Bezug) - eine Diashow
                    ' waere dort sinnlos, und das ist die Aktion, die man beim Durchsehen einer
                    ' Serie am haeufigsten braucht.
                    If vm.IsCompareMode Then
                        vm.SwapComparePanes()
                    Else
                        vm.ToggleSlideshowCommand.Execute(Nothing)
                    End If
                    e.Handled = True
                ' F11 behandelt MainWindow.OnWindowKeyDown im Tunnel, für alle Modi gemeinsam.
                Case Key.Escape, Key.Back
                    If mainVm IsNot Nothing AndAlso mainVm.IsFullscreen Then
                        mainVm.ExitFullscreen()
                    ElseIf vm.IsCompareMode Then
                        ' Erst den Vergleich verlassen, dann erst die Galerie - sonst springt man
                        ' aus zwei Zustaenden auf einmal heraus.
                        vm.ExitCompare()
                    Else
                        vm.BackToGalleryCommand.Execute(Nothing)
                    End If
                    e.Handled = True
            End Select
        End Sub

        ' „Pfad kopieren“ meint den unveränderten Dateisystempfad als Text, nicht eine Datei zum
        ' Einfügen in einen Dateimanager.
        Public Async Sub OnCopyPathClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim vm = GetVm()
                If vm Is Nothing OrElse String.IsNullOrEmpty(vm.CurrentImagePath) Then Return
                Dim owner = TopLevel.GetTopLevel(Me)
                If owner?.Clipboard IsNot Nothing Then Await owner.Clipboard.SetTextAsync(vm.CurrentImagePath)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerView.OnCopyPathClick", ex)
            End Try
        End Sub

        Public Sub OnToggleFullscreenClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            If mainVm Is Nothing Then Return
            If mainVm.IsFullscreen Then
                mainVm.ExitFullscreen()
            Else
                mainVm.EnterFullscreen()
            End If
            If e IsNot Nothing Then e.Handled = True
        End Sub

        Public Sub OnSettingsClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.OpenSettings()
            e.Handled = True
        End Sub

        Public Sub OnPointerWheel(sender As Object, e As PointerWheelEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If IsWithinInfoSidebar(e.Source) Then Return
            ' Ueber der Suchleiste eines Videos gehoert das Rad der Suchleiste (fuenf Sekunden je
            ' Raste, OnVideoSeekSliderWheel). Dieser Handler laeuft im Tunnel, also vor ihr; ohne
            ' diese Zeile blaetterte das Rad dort zum naechsten Bild.
            If IsWithinVideoSeekSlider(e.Source) Then Return
            ' Der Knopf in der Fusszeile: ueber dem Bild tut das Rad nichts. Der Filmstreifen rollt
            ' weiter, er ist nicht das Bild.
            If ImageWheelLock.IsViewerDisabled AndAlso Not IsWithinFilmstrip(e.Source) Then
                e.Handled = True
                Return
            End If

            ' Im Vollbild entscheidet die Einstellung, was das blanke Rad tut (FullscreenWheelAction,
            ' ab Werk Blaettern); STRG tut das andere, die rechte Taste zoomt immer, verankert am
            ' Zeiger. Ueber dem Filmstreifen im Vollbild zoomt es nicht: der Zeiger ist dann beim
            ' Streifen, nicht beim Bild.
            ' Ein waagrechtes Wischen im Trackpad-Modus geht wie bisher unten zum Blaettern.
            Dim trackpadSwipe = IsTrackpadMode() AndAlso Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y)
            ' Auch aus dem Vergleich heraus: im Vollbild steht EIN Bild (das des aktiven Felds), und
            ' das Rad gilt ihm; die Flaechen des Vergleichs liegen verdeckt darunter.
            If vm.IsFullscreenMode AndAlso Not vm.ShowsVideoStage AndAlso
               Not IsOverFullscreenFilmstrip(e) AndAlso Not trackpadSwipe Then
                Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
                If viewport IsNot Nothing Then
                    Dim rightButton = e.GetCurrentPoint(viewport).Properties.IsRightButtonPressed
                    If rightButton OrElse WheelZooms(fullscreen:=True, e) Then
                        If rightButton Then _suppressNextImageContextMenu = True
                        ZoomFullscreen(If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor), e.GetPosition(viewport))
                    Else
                        vm.NavigateByWheel(e.Delta.Y)
                    End If
                    e.Handled = True
                    Return
                End If
            End If

            ' Beim Zuschneiden blaettert das Rad nicht, es zoomt immer.
            If vm.IsCropping Then
                Dim cropScroll = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
                If cropScroll IsNot Nothing AndAlso e.Delta.Y <> 0 AndAlso Not IsWithinFilmstrip(e.Source) Then
                    If e.GetCurrentPoint(cropScroll).Properties.IsRightButtonPressed Then _suppressNextImageContextMenu = True
                    ZoomImageAtViewportPoint(e.GetPosition(cropScroll), If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor))
                End If
                e.Handled = True
                Return
            End If

            ' Der Modus ist absichtlich opt-in: Avalonia liefert Trackpad-Scrollen und Mausrad
            ' beide als PointerWheel. Nur wer ihn einschaltet, tauscht im Viewer vertikales Rad-
            ' Blättern gegen Zoom und bekommt horizontales Zwei-Finger-Wischen zum Blättern.
            If IsTrackpadMode() AndAlso Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) AndAlso e.Delta.X <> 0 Then
                vm.NavigateByWheel(e.Delta.X)
                e.Handled = True
                Return
            End If

            ' Im Vergleich zoomt das Rad BEIDE Flaechen: sie teilen sich ZoomLevel, es genuegt also,
            ' den Wert zu aendern. Ohne diesen Zweig griffe der Handler auf die versteckte
            ' Einzelbildflaeche zu und das Rad wuerde die Vergleichsflaeche nur scrollen.
            If vm.IsCompareMode Then
                If IsTrackpadMode() OrElse e.GetCurrentPoint(Me).Properties.IsRightButtonPressed OrElse
                   WheelZooms(fullscreen:=False, e) Then
                    _suppressNextImageContextMenu = True
                    Dim underMouse = ComparePaneUnder(e)
                    If underMouse IsNot Nothing Then
                        ZoomCompareAtPoint(underMouse, e.GetPosition(underMouse), If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor))
                    Else
                        vm.ActiveZoomPreset = ZoomPresetMode.Manual
                        vm.ZoomLevel = Math.Max(0.05, vm.ZoomLevel) * If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor)
                    End If
                Else
                    ' Wie in der Einzelansicht blaettert das Rad weiter - im Vergleich trifft
                    ' das die RECHTE Flaeche (die Weiche sitzt in LoadPathAt), die linke bleibt als
                    ' Bezug stehen.
                    vm.NavigateByWheel(e.Delta.Y)
                End If
                e.Handled = True
                Return
            End If

            Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
            Dim rightButtonZoom = scrollViewer IsNot Nothing AndAlso e.GetCurrentPoint(scrollViewer).Properties.IsRightButtonPressed

            If IsTrackpadMode() Then
                If scrollViewer IsNot Nothing Then
                    ZoomImageAtViewportPoint(e.GetPosition(scrollViewer), If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor))
                ElseIf e.Delta.Y < 0 Then
                    vm.ZoomOut()
                    ApplyImageFitMode()
                ElseIf e.Delta.Y > 0 Then
                    vm.ZoomIn()
                    ApplyImageFitMode()
                End If
            ElseIf rightButtonZoom Then
                _suppressNextImageContextMenu = True
                ZoomImageAtViewportPoint(e.GetPosition(scrollViewer), If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor))
            ElseIf WheelZooms(fullscreen:=False, e) Then
                If scrollViewer IsNot Nothing Then
                    ZoomImageAtViewportPoint(e.GetPosition(scrollViewer), If(e.Delta.Y > 0, WheelZoomFactor, 1.0 / WheelZoomFactor))
                ElseIf e.Delta.Y < 0 Then
                    vm.ZoomOut()
                    ApplyImageFitMode()
                ElseIf e.Delta.Y > 0 Then
                    vm.ZoomIn()
                    ApplyImageFitMode()
                End If
            Else
                vm.NavigateByWheel(e.Delta.Y)
            End If
            e.Handled = True
        End Sub

        ''' <summary>Zoomen im Vergleich, verankert am Punkt unter der Maus - wie in der Einzelansicht.
        ''' Ohne das springt die Ansicht beim Zoomen weg, weil nur der Zoomwert steigt und der
        ''' Ausschnitt stehen bleibt. Verankert wird an der Flaeche, ueber der die Maus steht; die
        ''' andere folgt ueber die Ausschnitt-Spiegelung.
        ''' Der Offset wird ZWEIMAL gesetzt: einmal sofort und einmal nach dem Layout-Durchlauf - vor
        ''' dem Neu-Vermessen der Bilder kennt der ScrollViewer seinen neuen Umfang noch nicht.</summary>
        Private Sub ZoomCompareAtPoint(source As ScrollViewer, pt As Point, factor As Double)
            Dim vm = GetVm()
            If vm Is Nothing OrElse source Is Nothing OrElse factor <= 0 Then Return

            Dim alterZoom = Math.Max(0.05, vm.ZoomLevel)
            Dim imageX = (source.Offset.X + pt.X) / alterZoom
            Dim imageY = (source.Offset.Y + pt.Y) / alterZoom

            vm.ActiveZoomPreset = ZoomPresetMode.Manual
            vm.ZoomLevel = alterZoom * factor
            ApplyCompareFitMode()

            Dim setzeOffset =
                Sub()
                    Dim neuerZoom = Math.Max(0.05, vm.ZoomLevel)
                    Dim target = New Vector(imageX * neuerZoom - pt.X, imageY * neuerZoom - pt.Y)
                    source.Offset = New Vector(
                        Math.Min(Math.Max(target.X, 0), Math.Max(0, source.Extent.Width - source.Viewport.Width)),
                        Math.Min(Math.Max(target.Y, 0), Math.Max(0, source.Extent.Height - source.Viewport.Height)))
                    ' Beim Ziehen mit gedrueckter Taste ist die gemerkte Basis nach dem Zoomen
                    ' veraltet - ohne Neu-Verankern springt die Ansicht beim Weiterziehen zurueck.
                    If _compareZiehtScroll IsNot Nothing Then
                        _compareZiehtVon = pt
                        _compareZiehtOffset = source.Offset
                    End If
                End Sub
            setzeOffset()
            Dispatcher.UIThread.Post(setzeOffset, DispatcherPriority.Background)
        End Sub

        ''' <summary>Die Vergleichsflaeche unter dem Mauszeiger. Verankert wird dort, wo die Maus
        ''' steht - nicht an der fokussierten Flaeche: man zoomt auf das, worauf man zeigt.</summary>
        Private Function ComparePaneUnder(e As PointerEventArgs) As ScrollViewer
            For Each sv In VisibleCompareScrolls()
                Dim p = e.GetPosition(sv)
                If p.X >= 0 AndAlso p.Y >= 0 AndAlso p.X <= sv.Bounds.Width AndAlso p.Y <= sv.Bounds.Height Then Return sv
            Next
            Return Nothing
        End Function

        Private Sub ZoomImageAtViewportPoint(viewportPoint As Point, factor As Double)
            Dim vm = GetVm()
            Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
            If vm Is Nothing OrElse scrollViewer Is Nothing OrElse vm.CurrentImage Is Nothing OrElse factor <= 0 Then Return

            Dim oldZoom = Math.Max(0.05, vm.ZoomLevel)
            Dim imageX = (scrollViewer.Offset.X + viewportPoint.X) / oldZoom
            Dim imageY = (scrollViewer.Offset.Y + viewportPoint.Y) / oldZoom

            vm.ActiveZoomPreset = ZoomPresetMode.Manual
            vm.ZoomLevel = oldZoom * factor
            ApplyImageFitMode()

            Dim applyOffset =
                Sub()
                    Dim newZoom = Math.Max(0.05, vm.ZoomLevel)
                    Dim target = New Vector(imageX * newZoom - viewportPoint.X,
                                            imageY * newZoom - viewportPoint.Y)
                    scrollViewer.Offset = ClampOffset(scrollViewer, target)
                    ' Rad-Zoom bei GEDRUECKTER rechter Maustaste: das Zoomen hat den Offset veraendert,
                    ' die beim Pointer-Down gemerkte Pan-Basis ist veraltet. Ohne Neu-Verankern springt
                    ' die Ansicht beim anschliessenden Ziehen auf den Stand VOR dem Zoomen zurueck
                    ' (gleicher Bug wie im Editor). Drag-Basis deshalb auf JETZT setzen - auch im
                    ' verzoegerten zweiten Aufruf (Dispatcher-Post nach dem Layout-Durchlauf).
                    If _isPanningImage Then
                        _panStartPoint = viewportPoint
                        _panStartOffset = scrollViewer.Offset
                    End If
                End Sub
            applyOffset()
            Dispatcher.UIThread.Post(applyOffset, DispatcherPriority.Background)
        End Sub

        ''' <summary>Liegt die Quelle in einem Filmstreifen (einer Liste von Kacheln)?</summary>
        Private Shared Function IsWithinFilmstrip(source As Object) As Boolean
            Dim ctrl = TryCast(source, Control)
            While ctrl IsNot Nothing
                If TypeOf ctrl Is ListBox Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        Private Shared Function IsWithinVideoSeekSlider(source As Object) As Boolean
            Dim ctrl = TryCast(source, Control)
            While ctrl IsNot Nothing
                If String.Equals(ctrl.Name, "VideoSeekSlider", StringComparison.Ordinal) Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        Private Function IsWithinInfoSidebar(source As Object) As Boolean
            Dim ctrl = TryCast(source, Control)
            While ctrl IsNot Nothing
                If TypeOf ctrl Is InfoSidebarView Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        ' ── Gesicht markieren: das Rechteck im Bild ───────────────────────────────
        '
        ' Gemessen wird ueber e.GetPosition(MainImage), also im Raum des gezeigten Bildes VOR der
        ' Drehung und Spiegelung des Betrachters - derselbe Raum, in dem die Gesichtsrahmen liegen.
        ' Gezeichnet wird das Rechteck neben der Huelle wie die Rahmen, ueber alle vier Ecken.

        Private _isFaceMarkDragging As Boolean
        Private _faceMarkStartNorm As Point
        Private _faceMarkCurrentNorm As Point

        Private Sub UpdateFaceMarkVisual()
            Dim image = Me.FindControl(Of Image)("MainImage")
            Dim canvas = Me.FindControl(Of Canvas)("FaceMarkCanvas")
            Dim rect = Me.FindControl(Of Border)("FaceMarkRect")
            If image Is Nothing OrElse canvas Is Nothing OrElse rect Is Nothing Then Return
            Dim size = image.Bounds.Size
            If size.Width <= 0 OrElse size.Height <= 0 Then Return
            Dim left = Math.Min(_faceMarkStartNorm.X, _faceMarkCurrentNorm.X), right = Math.Max(_faceMarkStartNorm.X, _faceMarkCurrentNorm.X)
            Dim top = Math.Min(_faceMarkStartNorm.Y, _faceMarkCurrentNorm.Y), bottom = Math.Max(_faceMarkStartNorm.Y, _faceMarkCurrentNorm.Y)
            Dim x1 = Double.MaxValue, y1 = Double.MaxValue, x2 = Double.MinValue, y2 = Double.MinValue
            For Each corner In {New Point(left, top), New Point(right, top), New Point(left, bottom), New Point(right, bottom)}
                Dim mapped = image.TranslatePoint(New Point(corner.X * size.Width, corner.Y * size.Height), canvas)
                If Not mapped.HasValue Then Return
                x1 = Math.Min(x1, mapped.Value.X) : x2 = Math.Max(x2, mapped.Value.X)
                y1 = Math.Min(y1, mapped.Value.Y) : y2 = Math.Max(y2, mapped.Value.Y)
            Next
            Canvas.SetLeft(rect, x1)
            Canvas.SetTop(rect, y1)
            rect.Width = Math.Max(0, x2 - x1)
            rect.Height = Math.Max(0, y2 - y1)
            rect.IsVisible = True
        End Sub

        ''' <summary>ESC: das Markieren endet, auch mitten im Zug. False, wenn keines laeuft. Das Fenster
        ''' ruft es (MainWindowHeldEscape.vb), die Ansicht selbst bekommt ESC nie.</summary>
        Friend Function CancelFaceMark() As Boolean
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsMarkingFace Then Return False
            EndFaceMarkDrag()
            vm.CancelFaceMarking()
            Return True
        End Function

        Private Sub EndFaceMarkDrag()
            _isFaceMarkDragging = False
            Dim rect = Me.FindControl(Of Border)("FaceMarkRect")
            If rect IsNot Nothing Then rect.IsVisible = False
        End Sub

        ''' <summary>Gibt das Rechteck an das ViewModel. Async Sub mit eigenem Fang: eine Ausnahme
        ''' landete sonst beim Dispatcher und beendete den Prozess.</summary>
        Private Async Sub CommitFaceMark(vm As ViewerViewModel, startNorm As Point, endNorm As Point)
            Try
                Await vm.CommitFaceMarkingAsync(Math.Min(startNorm.X, endNorm.X), Math.Min(startNorm.Y, endNorm.Y),
                                                Math.Max(startNorm.X, endNorm.X), Math.Max(startNorm.Y, endNorm.Y))
            Catch ex As Exception
                DiagnosticLogService.LogException("ViewerView.CommitFaceMark", ex)
            End Try
        End Sub

        Private Sub OnImagePointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim properties = e.GetCurrentPoint(Nothing).Properties
            Dim isLeftButton = properties.IsLeftButtonPressed
            Dim isRightButton = properties.IsRightButtonPressed
            If Not isLeftButton AndAlso Not isRightButton Then Return
            Dim vm = GetVm()
            Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
            If vm Is Nothing OrElse scrollViewer Is Nothing Then Return

            ' Beim Markieren eines Gesichts gehoert der linke Zug dem Rechteck. Verschieben geht
            ' weiter mit der rechten Taste.
            If vm.IsMarkingFace AndAlso isLeftButton Then
                Dim markImage = Me.FindControl(Of Image)("MainImage")
                If markImage Is Nothing OrElse markImage.Bounds.Width <= 0 OrElse markImage.Bounds.Height <= 0 Then Return
                _faceMarkStartNorm = NormalizeImagePoint(e.GetPosition(markImage), markImage.Bounds.Size)
                _faceMarkCurrentNorm = _faceMarkStartNorm
                _isFaceMarkDragging = True
                If TypeOf sender Is Control Then
                    e.Pointer.Capture(DirectCast(sender, Control))
                Else
                    e.Pointer.Capture(Me)
                End If
                e.Handled = True
                Return
            End If

            ' Steht der Zuschneiderahmen, gehoert der linke Zug ihm: Griffe, Kanten, Verschieben oder
            ' daneben ein neuer Rahmen. Die rechte Taste verschiebt weiter den Ausschnitt.
            If vm.IsCropping AndAlso isLeftButton Then
                BeginCropFrameDrag(vm, TryCast(sender, Control), e)
                e.Handled = True
                Return
            End If

            ' Ab Werk verschiebt ein Zug mit jeder der beiden Tasten ein Bild, das groesser ist als die
            ' Ansicht, wie man es von einem Bildbetrachter erwartet. Den Zuschnittrahmen gibt es nur,
            ' wenn er in den Einstellungen eingeschaltet ist; dann bleibt links (im Trackpad-Modus
            ' SHIFT und links) fuer ihn reserviert.
            Dim cropEnabled = IsViewerCropDragEnabled()
            If (isRightButton OrElse Not cropEnabled OrElse
                (IsTrackpadMode() AndAlso Not e.KeyModifiers.HasFlag(KeyModifiers.Shift))) AndAlso
               CanPanImage(vm, scrollViewer) Then
                _isPanningImage = True
                _panStartPoint = e.GetPosition(scrollViewer)
                _panStartOffset = scrollViewer.Offset
                If TypeOf sender Is Control Then
                    e.Pointer.Capture(DirectCast(sender, Control))
                Else
                    e.Pointer.Capture(Me)
                End If
                e.Handled = True
                Return
            End If

            If isRightButton Then
                e.Handled = True
                Return
            End If

            If cropEnabled AndAlso CanCropDrag(vm) AndAlso (Not IsTrackpadMode() OrElse e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Then
                Dim image = Me.FindControl(Of Image)("MainImage")
                If image Is Nothing OrElse image.Bounds.Width <= 0 OrElse image.Bounds.Height <= 0 Then Return
                _cropDragStartNorm = NormalizeImagePoint(e.GetPosition(image), image.Bounds.Size)
                _cropDragCurrentNorm = _cropDragStartNorm
                _isCropDragging = True
                _cropDragMoved = False
                If TypeOf sender Is Control Then
                    e.Pointer.Capture(DirectCast(sender, Control))
                Else
                    e.Pointer.Capture(Me)
                End If
                e.Handled = True
            End If
        End Sub

        Private Sub OnImageDoubleTapped(sender As Object, e As TappedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.IsCropping Then Return
            Dim zooms = IsDoubleClickZoom()
            ' Zoomen geht auch bei Bildern, die der Editor nicht oeffnet. Beim Markieren eines Gesichts
            ' gehoert der Druck dem Rechteck, und solange das Bild laedt, gibt es keine Stelle darin.
            If If(zooms, vm.IsMarkingFace OrElse vm.CurrentImage Is Nothing, Not vm.CanEdit) Then Return
            ' Der Handler haengt am Panel der Buehne (der Zuschneide-Zug faengt dort den Zeiger,
            ' am Bild kam der Doppelklick nicht mehr an). Ob das BILD gemeint war, entscheidet
            ' deshalb die Geometrie - ein Doppelklick ins Leere oeffnet weiterhin nichts.
            Dim image = Me.FindControl(Of Image)("MainImage")
            If image Is Nothing Then Return
            Dim position = e.GetPosition(image)
            If position.X < 0 OrElse position.Y < 0 OrElse
               position.X > image.Bounds.Width OrElse position.Y > image.Bounds.Height Then Return
            EndPanning()
            If zooms Then
                ' Auch der angefangene Zuschneidezug des zweiten Drucks endet: das Bild wechselt unter
                ' ihm die Groesse.
                If _isCropDragging Then
                    _isCropDragging = False
                    _cropDragMoved = False
                    HideCropSelectionVisual()
                End If
                Dim pane = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
                If pane IsNot Nothing AndAlso image.Bounds.Width > 0 AndAlso image.Bounds.Height > 0 Then
                    vm.ToggleActualZoomAt(position.X / image.Bounds.Width, position.Y / image.Bounds.Height, e.GetPosition(pane))
                End If
                e.Handled = True
                Return
            End If
            ' Die Vorgabe bleibt der Editor. "Galerie" geht absichtlich über denselben Befehl wie
            ' die Zurück-Schaltfläche: so bleibt das aktuelle Bild ausgewählt, aktive Filter bleiben
            ' erhalten und eventuelle ungespeicherte Viewer-Änderungen werden nicht still verworfen.
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            If String.Equals(mainVm?.Settings?.ViewerDoubleClickTarget, "Gallery", StringComparison.OrdinalIgnoreCase) Then
                vm.BackToGalleryCommand.Execute(Nothing)
            Else
                vm.EditCommand.Execute(Nothing)
            End If
            e.Handled = True
        End Sub

        ''' <summary>Schaltet der Doppelklick auf das Bild zwischen 100 Prozent und Einpassen um
        ''' (Einstellung ViewerDoubleClickTarget)?</summary>
        Private Function IsDoubleClickZoom() As Boolean
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Return String.Equals(mainVm?.Settings?.ViewerDoubleClickTarget, "Zoom", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Der Doppelklick im Vollbild: er schaltet den Zoom des Vollbilds um, an der Stelle
        ''' unter dem Zeiger. Editor und Galerie oeffnet er dort nicht. Leisten, Filmstreifen und
        ''' Knoepfe liegen in derselben Flaeche, ihre Klicks zaehlen nicht.</summary>
        Public Sub OnFullscreenViewportDoubleTapped(sender As Object, e As TappedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.ShowsVideoStage OrElse
               vm.FullscreenImage Is Nothing OrElse Not IsDoubleClickZoom() Then Return
            Dim viewport = TryCast(sender, Control)
            Dim background = Me.FindControl(Of Border)("FullscreenImageBackgroundBorder")
            Dim image = Me.FindControl(Of Image)("FullscreenImage")
            Dim source = TryCast(e.Source, Visual)
            If viewport Is Nothing OrElse background Is Nothing OrElse image Is Nothing OrElse source Is Nothing Then Return
            ' Gezoomt faengt die Flaeche selbst den Zeiger (OnFullscreenViewportPointerPressed).
            If source IsNot viewport AndAlso source IsNot background AndAlso Not Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(background, source) Then Return
            Dim position = e.GetPosition(image)
            If position.X < 0 OrElse position.Y < 0 OrElse
               position.X > image.Bounds.Width OrElse position.Y > image.Bounds.Height Then Return
            ToggleFullscreenActualZoom(e.GetPosition(viewport))
            _fullscreenPanning = False
            e.Handled = True
        End Sub

        Private Sub OnImagePointerMoved(sender As Object, e As PointerEventArgs)
            UpdateMousePositionText(e)

            If _isFaceMarkDragging Then
                ' Wie beim Zuschnitt: ohne gedrueckte Taste ist der Zug vorbei, und verworfen.
                If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                    EndFaceMarkDrag()
                    Return
                End If
                Dim markImage = Me.FindControl(Of Image)("MainImage")
                If markImage Is Nothing Then Return
                _faceMarkCurrentNorm = NormalizeImagePoint(e.GetPosition(markImage), markImage.Bounds.Size)
                UpdateFaceMarkVisual()
                e.Handled = True
                Return
            End If

            If _cropFrameDragMode <> CropDragMode.None Then
                ' Ohne gedrueckte Taste ist der Zug vorbei; der Rahmen bleibt, wo er ist.
                If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                    _cropFrameDragMode = CropDragMode.None
                    Return
                End If
                ContinueCropFrameDrag(e)
                e.Handled = True
                Return
            End If
            UpdateCropCursor(e)

            ' Beim Zeichenstift bleibt das Loslassen aus, wenn der Stift das Tablett verlaesst; der
            ' Fang bleibt dabei bestehen, der Weg ueber den Fangverlust greift also nicht. Ohne
            ' gedrueckte Taste ist der Zug vorbei: das Bild soll dem Zeiger nicht weiter folgen, und
            ' das Zuschnittrechteck nicht weiterwachsen. Abgewickelt wird wie bei einem Fangverlust,
            ' der Zuschnitt also verworfen statt uebernommen - ein Wechsel in den Editor waere eine
            ' zu grosse Wirkung fuer eine blosse Zeigerbewegung.
            If _isPanningImage OrElse _isCropDragging Then
                Dim buttons = e.GetCurrentPoint(Me).Properties
                If Not buttons.IsLeftButtonPressed AndAlso Not buttons.IsRightButtonPressed AndAlso
                   Not buttons.IsMiddleButtonPressed Then
                    EndPanning()
                    If _isCropDragging Then
                        _isCropDragging = False
                        _cropDragMoved = False
                        HideCropSelectionVisual()
                    End If
                    Return
                End If
            End If

            If _isPanningImage Then
                Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
                If scrollViewer Is Nothing Then Return

                Dim currentPoint = e.GetPosition(scrollViewer)
                Dim delta = currentPoint - _panStartPoint
                Dim targetOffset = New Vector(_panStartOffset.X - delta.X, _panStartOffset.Y - delta.Y)
                scrollViewer.Offset = ClampOffset(scrollViewer, targetOffset)
                e.Handled = True
                Return
            End If

            If _isCropDragging Then
                Dim image = Me.FindControl(Of Image)("MainImage")
                If image Is Nothing Then Return
                Dim rawPoint = e.GetPosition(image)
                _cropDragCurrentNorm = NormalizeImagePoint(rawPoint, image.Bounds.Size)
                If Not _cropDragMoved Then
                    Dim startPixel = New Point(_cropDragStartNorm.X * image.Bounds.Width, _cropDragStartNorm.Y * image.Bounds.Height)
                    Dim delta = rawPoint - startPixel
                    If Math.Abs(delta.X) > CropDragMinPixels OrElse Math.Abs(delta.Y) > CropDragMinPixels Then
                        _cropDragMoved = True
                    End If
                End If
                UpdateCropSelectionVisual()
                e.Handled = True
            End If
        End Sub

        Private Sub OnImagePointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If _isFaceMarkDragging Then
                Dim startNorm = _faceMarkStartNorm
                Dim endNorm = _faceMarkCurrentNorm
                EndFaceMarkDrag()
                e.Pointer.Capture(Nothing)
                e.Handled = True
                Dim markVm = GetVm()
                ' Ein blosser Klick ist kein Rechteck: das Markieren bleibt offen. Was zu klein
                ' ausfaellt, meldet das ViewModel.
                If markVm Is Nothing OrElse (Math.Abs(endNorm.X - startNorm.X) < 0.002 AndAlso Math.Abs(endNorm.Y - startNorm.Y) < 0.002) Then Return
                CommitFaceMark(markVm, startNorm, endNorm)
                Return
            End If
            If _cropFrameDragMode <> CropDragMode.None Then
                _cropFrameDragMode = CropDragMode.None
                e.Pointer.Capture(Nothing)
                e.Handled = True
                Return
            End If
            If _isCropDragging Then
                Dim wasMoved = _cropDragMoved
                Dim startNorm = _cropDragStartNorm
                Dim endNorm = _cropDragCurrentNorm
                _isCropDragging = False
                _cropDragMoved = False
                HideCropSelectionVisual()
                e.Pointer.Capture(Nothing)

                If wasMoved Then
                    Dim vm = GetVm()
                    If vm IsNot Nothing Then
                        CommitCropDrag(vm, startNorm, endNorm)
                    End If
                End If
                Return
            End If

            EndPanning()
            e.Pointer.Capture(Nothing)
        End Sub

        Private Sub OnImagePointerCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            EndPanning()
            _cropFrameDragMode = CropDragMode.None
            If _isFaceMarkDragging Then EndFaceMarkDrag()
            If _isCropDragging Then
                _isCropDragging = False
                _cropDragMoved = False
                HideCropSelectionVisual()
            End If
        End Sub

        ''' <summary>Darf ein Zug im Bild ein Rechteck aufziehen? Wo der Betrachter selbst zuschneidet, auch
        ''' bei gedrehter Ansicht; sonst geht es in den Editor, und der kennt die Drehung nicht.</summary>
        Private Function CanCropDrag(vm As ViewerViewModel) As Boolean
            Return vm IsNot Nothing AndAlso vm.CurrentImage IsNot Nothing AndAlso vm.CanEdit AndAlso
                   vm.ScaleX = 1.0 AndAlso (vm.CanCrop OrElse vm.RotationAngle = 0)
        End Function

        Private Function IsViewerCropDragEnabled() As Boolean
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Return mainVm IsNot Nothing AndAlso mainVm.Settings IsNot Nothing AndAlso mainVm.Settings.ViewerCropDrag
        End Function

        ''' <summary>Zoomt das Rad (statt zu blaettern)? Die Einstellung legt fest, was das BLANKE Rad
        ''' tut, getrennt fuer Viewer und Vollbild; STRG dazu kehrt es um. Ohne Einstellungen
        ''' (Pruefstand) gilt der Werkswert Blaettern.</summary>
        Private Function WheelZooms(fullscreen As Boolean, e As PointerWheelEventArgs) As Boolean
            Dim settings = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)?.Settings
            Dim action = If(settings Is Nothing, AppSettings.WheelActionNavigate,
                            If(fullscreen, settings.FullscreenWheelAction, settings.ViewerWheelAction))
            Dim zoomByDefault = String.Equals(action, AppSettings.WheelActionZoom, StringComparison.Ordinal)
            Return zoomByDefault Xor e.KeyModifiers.HasFlag(KeyModifiers.Control)
        End Function

        Private Function IsTrackpadMode() As Boolean
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Return mainVm IsNot Nothing AndAlso mainVm.Settings IsNot Nothing AndAlso mainVm.Settings.TrackpadMode
        End Function

        ''' <summary>Läuft unabhängig von Pan/Crop-Dragging bei jeder Mausbewegung über der Bühne, damit
        ''' die Bildpixel-Koordinate in der Fußleiste immer aktuell ist. Die Zieh-Ereignisse hängen am
        ''' Panel um das Bild - AUSSERHALB des Bildes gibt es keine Bildkoordinate, dort bleibt die
        ''' Fußleiste leer statt geklemmte Randwerte zu zeigen.</summary>
        Private Sub UpdateMousePositionText(e As PointerEventArgs)
            Dim vm = GetVm()
            Dim image = Me.FindControl(Of Image)("MainImage")
            If vm Is Nothing OrElse image Is Nothing OrElse vm.CurrentImage Is Nothing Then Return
            Dim position = e.GetPosition(image)
            If position.X < 0 OrElse position.Y < 0 OrElse
               position.X > image.Bounds.Width OrElse position.Y > image.Bounds.Height Then
                vm.MousePositionText = ""
                Return
            End If
            Dim norm = NormalizeImagePoint(position, image.Bounds.Size)
            Dim px = CInt(norm.X * vm.CurrentImage.PixelSize.Width)
            Dim py = CInt(norm.Y * vm.CurrentImage.PixelSize.Height)
            vm.MousePositionText = $"{px}, {py}"
        End Sub

        Private Sub OnImagePointerExited(sender As Object, e As PointerEventArgs)
            Dim vm = GetVm()
            If vm IsNot Nothing Then vm.MousePositionText = ""
        End Sub

        Private Function NormalizeImagePoint(p As Point, size As Size) As Point
            If size.Width <= 0 OrElse size.Height <= 0 Then Return New Point(0, 0)
            Dim nx = Math.Max(0, Math.Min(1, p.X / size.Width))
            Dim ny = Math.Max(0, Math.Min(1, p.Y / size.Height))
            Return New Point(nx, ny)
        End Function

        Private Sub UpdateCropSelectionVisual()
            Dim image = Me.FindControl(Of Image)("MainImage")
            Dim canvas = Me.FindControl(Of Canvas)("CropSelectionCanvas")
            Dim rect = Me.FindControl(Of Border)("CropSelectionRect")
            If image Is Nothing OrElse canvas Is Nothing OrElse rect Is Nothing Then Return

            ' Durch die Huelle des Bildes gerechnet, damit es auch bei gedrehter Ansicht stimmt.
            Dim size = image.Bounds.Size
            Dim startPoint = image.TranslatePoint(New Point(_cropDragStartNorm.X * size.Width, _cropDragStartNorm.Y * size.Height), canvas)
            Dim endPoint = image.TranslatePoint(New Point(_cropDragCurrentNorm.X * size.Width, _cropDragCurrentNorm.Y * size.Height), canvas)
            If Not startPoint.HasValue OrElse Not endPoint.HasValue Then Return
            Dim area = SpanningRect(startPoint.Value, endPoint.Value)

            Canvas.SetLeft(rect, area.Left)
            Canvas.SetTop(rect, area.Top)
            rect.Width = area.Width
            rect.Height = area.Height
            rect.IsVisible = True

            Dim badge = Me.FindControl(Of TextBlock)("CropSelectionSizeBadgeText")
            Dim vm = GetVm()
            If badge IsNot Nothing AndAlso vm IsNot Nothing AndAlso vm.CurrentImage IsNot Nothing Then
                Dim pixelWidth = CInt(Math.Round(Math.Max(1, Math.Abs(_cropDragCurrentNorm.X - _cropDragStartNorm.X) * vm.CurrentImage.PixelSize.Width)))
                Dim pixelHeight = CInt(Math.Round(Math.Max(1, Math.Abs(_cropDragCurrentNorm.Y - _cropDragStartNorm.Y) * vm.CurrentImage.PixelSize.Height)))
                badge.Text = $"{pixelWidth} × {pixelHeight} px"
            End If
        End Sub

        ' ── Zuschneiden im Betrachter ─────────────────────────────────────────────
        '
        ' Der Zustand liegt im ViewModel (ViewerViewModelCrop.vb), in Anteilen des gezeigten Bildes;
        ' hier steht die Lage auf der Flaeche und der Zug. Rahmen, Griffe und Rechnung sind die des
        ' Editors (CropFrame, CropFrameDrag).

        Private _cropFrameDragMode As CropDragMode = CropDragMode.None
        Private _cropFrameDragStart As Point
        Private _cropFrameDragInitial As Rect
        Private _cropFrameNewSelection As Boolean
        Private _cropLayoutHooked As Boolean

        Private Shared Function SpanningRect(a As Point, b As Point) As Rect
            Return New Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y))
        End Function

        ''' <summary>Das gezeigte Bild auf der Ebene des Rahmens, nach Zoom und Drehung.</summary>
        Private Function CropImageRect() As Rect?
            Dim image = Me.FindControl(Of Image)("MainImage")
            Dim layer = Me.FindControl(Of Canvas)("CropFrameCanvas")
            If image Is Nothing OrElse layer Is Nothing OrElse image.Bounds.Width <= 0 OrElse image.Bounds.Height <= 0 Then Return Nothing
            Dim first = image.TranslatePoint(New Point(0, 0), layer)
            Dim second = image.TranslatePoint(New Point(image.Bounds.Width, image.Bounds.Height), layer)
            If Not first.HasValue OrElse Not second.HasValue Then Return Nothing
            Return SpanningRect(first.Value, second.Value)
        End Function

        Private Sub UpdateCropFrame()
            Dim vm = GetVm()
            Dim frame = Me.FindControl(Of CropFrame)("ViewerCropFrame")
            If vm Is Nothing OrElse frame Is Nothing Then Return
            Dim area = If(vm.IsCropping, CropImageRect(), Nothing)
            Dim shades = {Me.FindControl(Of Border)("CropShadeTop"), Me.FindControl(Of Border)("CropShadeBottom"),
                          Me.FindControl(Of Border)("CropShadeLeft"), Me.FindControl(Of Border)("CropShadeRight")}
            MergeStageGeometry.PlaceCrop(frame, shades, MergeStageGeometry.ToScreen(vm.CropShare, area), area, True, vm.CropSizeText)
        End Sub

        ''' <summary>Rahmen auf- oder abbauen, wenn das Zuschneiden beginnt oder endet.</summary>
        Private Sub ApplyCropMode()
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Platz fuer die Griffe am Bildrand, auch vergroessert am Ende des Rollbereichs; das Einpassen
            ' rechnet ihn mit (ViewerViewModel.CalculateFitZoom).
            Dim background = Me.FindControl(Of Border)("MainImageBackgroundBorder")
            If background IsNot Nothing Then background.Margin = New Thickness(If(vm.IsCropping, ViewerViewModel.CropHandleRoom, 0.0))
            If vm.IsCropping Then
                If Not _cropLayoutHooked Then
                    Dim image = Me.FindControl(Of Image)("MainImage")
                    If image IsNot Nothing Then
                        AddHandler image.LayoutUpdated, Sub(s, e)
                                                            If GetVm()?.IsCropping = True Then UpdateCropFrame()
                                                        End Sub
                        _cropLayoutHooked = True
                    End If
                End If
                Me.Focus()
            Else
                _cropFrameDragMode = CropDragMode.None
                Dim stage = Me.FindControl(Of Panel)("ImageStagePanel")
                If stage IsNot Nothing Then stage.Cursor = Nothing
            End If
            UpdateCropFrame()
        End Sub

        Private Sub BeginCropFrameDrag(vm As ViewerViewModel, stage As Control, e As PointerPressedEventArgs)
            Dim layer = Me.FindControl(Of Canvas)("CropFrameCanvas")
            Dim area = CropImageRect()
            Dim frame = MergeStageGeometry.ToScreen(vm.CropShare, area)
            If Not vm.IsCropEditable OrElse layer Is Nothing OrElse Not frame.HasValue Then Return
            _cropFrameDragStart = e.GetPosition(layer)
            _cropFrameDragInitial = frame.Value
            _cropFrameDragMode = CropFrameDrag.HitTest(frame.Value, _cropFrameDragStart)
            _cropFrameNewSelection = False
            If _cropFrameDragMode = CropDragMode.None Then
                ' Neben dem Rahmen: ein neuer, der an dieser Stelle beginnt.
                _cropFrameDragStart = New Point(Math.Clamp(_cropFrameDragStart.X, area.Value.Left, area.Value.Right),
                                                Math.Clamp(_cropFrameDragStart.Y, area.Value.Top, area.Value.Bottom))
                _cropFrameDragMode = CropDragMode.NewSelection
                _cropFrameNewSelection = True
            End If
            e.Pointer.Capture(If(stage, Me))
        End Sub

        Private Sub ContinueCropFrameDrag(e As PointerEventArgs)
            Dim vm = GetVm()
            Dim layer = Me.FindControl(Of Canvas)("CropFrameCanvas")
            Dim area = CropImageRect()
            If vm Is Nothing OrElse Not vm.IsCropEditable OrElse layer Is Nothing OrElse Not area.HasValue Then Return
            Dim offset = e.GetPosition(layer) - _cropFrameDragStart
            Dim mode = _cropFrameDragMode
            Dim initial = _cropFrameDragInitial
            Dim keepAspect = e.KeyModifiers.HasFlag(KeyModifiers.Shift) OrElse e.KeyModifiers.HasFlag(KeyModifiers.Control)
            If _cropFrameNewSelection Then
                ' Ein Klick daneben laesst den Rahmen stehen, erst ein Zug ersetzt ihn.
                If mode = CropDragMode.NewSelection Then
                    If Math.Abs(offset.X) <= CropDragMinPixels AndAlso Math.Abs(offset.Y) <= CropDragMinPixels Then Return
                    _cropFrameDragMode = CropDragMode.BottomRight
                End If
                ' Welche Ecke gezogen wird, sagt die Richtung; ein Ausgangsrechteck gibt es nicht.
                mode = If(offset.X >= 0,
                          If(offset.Y >= 0, CropDragMode.BottomRight, CropDragMode.TopRight),
                          If(offset.Y >= 0, CropDragMode.BottomLeft, CropDragMode.TopLeft))
                initial = New Rect(_cropFrameDragStart, New Size(0, 0))
                keepAspect = False
            End If
            Dim onePixel = CropFrameDrag.OnePixelOnScreen(area.Value, vm.CropPixelWidth, vm.CropPixelHeight)
            Dim dragged = CropFrameDrag.DragRect(mode, initial, offset.X, offset.Y, area.Value, onePixel, keepAspect, vm.CropAspectRatio)
            vm.SetCropShare(MergeStageGeometry.ToShare(dragged, area.Value))
        End Sub

        ''' <summary>Der Mauszeiger zeigt, was ein Zug an dieser Stelle fasst.</summary>
        Private Sub UpdateCropCursor(e As PointerEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCropping Then Return
            Dim stage = Me.FindControl(Of Panel)("ImageStagePanel")
            Dim layer = Me.FindControl(Of Canvas)("CropFrameCanvas")
            Dim frame = MergeStageGeometry.ToScreen(vm.CropShare, CropImageRect())
            If stage Is Nothing OrElse layer Is Nothing OrElse Not frame.HasValue Then Return
            Dim cursorType = StandardCursorType.Cross
            Select Case CropFrameDrag.HitTest(frame.Value, e.GetPosition(layer))
                Case CropDragMode.TopLeft : cursorType = StandardCursorType.TopLeftCorner
                Case CropDragMode.TopRight : cursorType = StandardCursorType.TopRightCorner
                Case CropDragMode.BottomLeft : cursorType = StandardCursorType.BottomLeftCorner
                Case CropDragMode.BottomRight : cursorType = StandardCursorType.BottomRightCorner
                Case CropDragMode.Left : cursorType = StandardCursorType.LeftSide
                Case CropDragMode.Right : cursorType = StandardCursorType.RightSide
                Case CropDragMode.Top : cursorType = StandardCursorType.TopSide
                Case CropDragMode.Bottom : cursorType = StandardCursorType.BottomSide
                Case CropDragMode.Move : cursorType = StandardCursorType.SizeAll
            End Select
            If stage.Cursor Is Nothing OrElse _cropCursorType <> cursorType Then
                _cropCursorType = cursorType
                stage.Cursor = New Cursor(cursorType)
            End If
        End Sub

        Private _cropCursorType As StandardCursorType

        ''' <summary>Das aufgezogene Rechteck wird zum Rahmen. Wo der Betrachter nicht speichern kann
        ''' (Bilder vom Server, Projektbuendel), oeffnet es sich wie eh und je im Editor.</summary>
        Private Shared Async Sub CommitCropDrag(vm As ViewerViewModel, startNorm As Point, endNorm As Point)
            Try
                Dim share = SpanningRect(startNorm, endNorm)
                If vm.CanCrop Then
                    Await vm.BeginCropAsync(RotateShare(share, vm.RotationAngle))
                ElseIf vm.RotationAngle = 0 Then
                    vm.OpenCropInEditor(share.Left * 100.0, share.Top * 100.0, (1.0 - share.Right) * 100.0, (1.0 - share.Bottom) * 100.0)
                End If
            Catch ex As Exception
                ' Async Sub: eine Ausnahme landete sonst beim Dispatcher.
                DiagnosticLogService.LogException("ViewerView.CommitCropDrag", ex)
            End Try
        End Sub

        ''' <summary>Ein Rechteck in Anteilen des ungedrehten Bildes, wie es nach einer Vierteldrehung im
        ''' Uhrzeigersinn liegt.</summary>
        Friend Shared Function RotateShare(share As Rect, degrees As Double) As Rect
            Select Case ((CInt(Math.Round(degrees / 90.0)) Mod 4) + 4) Mod 4
                Case 1 : Return New Rect(1.0 - share.Bottom, share.Left, share.Height, share.Width)
                Case 2 : Return New Rect(1.0 - share.Right, 1.0 - share.Bottom, share.Width, share.Height)
                Case 3 : Return New Rect(share.Top, 1.0 - share.Right, share.Height, share.Width)
                Case Else : Return share
            End Select
        End Function

        ''' <summary>ENTER uebernimmt, ESC verwirft nur den Zuschnitt. Ein Eingabefeld der Info-Leiste
        ''' behaelt seine Tasten.</summary>
        Private Sub OnCropKeyDown(sender As Object, e As KeyEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCropping OrElse e.Handled OrElse PlatformShortcutService.IsInputFieldSource(e.Source) Then Return
            If e.Key = Key.Escape Then
                vm.CancelCropCommand.Execute(Nothing)
                e.Handled = True
            ElseIf (e.Key = Key.Return OrElse e.Key = Key.Enter) AndAlso e.KeyModifiers = KeyModifiers.None Then
                vm.ApplyCropCommand.Execute(Nothing)
                e.Handled = True
            End If
        End Sub

        ''' <summary>Die Tasten der Ansicht, die beim Zuschneiden weiter gelten. False, wenn es keine davon
        ''' war.</summary>
        Private Function HandleCropViewKey(vm As ViewerViewModel, e As KeyEventArgs) As Boolean
            Dim panDirectionValue = PanDirection(e.Key, e.KeyModifiers)
            If panDirectionValue.HasValue Then
                PanBy(panDirectionValue.Value)
                Return True
            End If
            If e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then Return False
            Select Case e.Key
                Case Key.Add, Key.OemPlus : vm.ZoomIn()
                Case Key.Subtract, Key.OemMinus : vm.ZoomOut()
                Case Key.F
                    vm.ZoomFitCommand.Execute(Nothing)
                    ApplyImageFitMode()
                Case Key.Z
                    vm.ToggleActualZoom()
                    ApplyImageFitMode()
                Case Key.I : vm.ToggleInfoSidebarCommand.Execute(Nothing)
                Case Else : Return False
            End Select
            Return True
        End Function

        Private Sub HideCropSelectionVisual()
            Dim rect = Me.FindControl(Of Border)("CropSelectionRect")
            If rect IsNot Nothing Then rect.IsVisible = False
        End Sub

        Private Sub EndPanning()
            _isPanningImage = False
        End Sub

        ''' <summary>Schiebt die mittlere Gruppe der oberen Leiste nach rechts, sobald sie die linke
        ''' ueberdecken wuerde. Als RenderTransform: sie aendert das Layout nicht und kann keinen
        ''' weiteren Durchgang ausloesen.</summary>
        Public Sub OnViewerToolbarSizeChanged(sender As Object, e As SizeChangedEventArgs)
            Dim bar = Me.FindControl(Of Grid)("ViewerToolbarGrid")
            Dim left = Me.FindControl(Of StackPanel)("ViewerToolbarLeft")
            Dim center = Me.FindControl(Of StackPanel)("ViewerToolbarCenter")
            If bar Is Nothing OrElse left Is Nothing OrElse center Is Nothing Then Return
            ' Unter 820 Fensterbreite (16 Rand je Seite) reicht der Platz im Vergleich nicht fuer 8 Punkt
            ' Abstand. Nur nach der Breite der Leiste entschieden, damit nichts hin und her springt.
            Dim gap = If(bar.Bounds.Width < 788, 7.0, 8.0)
            left.Spacing = gap
            Dim batch = Me.FindControl(Of StackPanel)("ViewerBatchButtons")
            If batch IsNot Nothing Then batch.Spacing = gap
            Dim centered = (bar.Bounds.Width - center.Bounds.Width) / 2.0
            Dim shift = Math.Max(0.0, left.Bounds.Width + left.Spacing - centered)
            center.RenderTransform = If(shift > 0, New Avalonia.Media.TranslateTransform(shift, 0), Nothing)
        End Sub

        Public Sub OnImageViewportSizeChanged(sender As Object, e As SizeChangedEventArgs)
            Dim vm = GetVm()
            If vm IsNot Nothing Then
                vm.SetImageViewportSize(e.NewSize.Width, e.NewSize.Height)
            End If
            ApplyImageFitMode()
        End Sub

        Public Sub OnFullscreenViewportSizeChanged(sender As Object, e As SizeChangedEventArgs)
            ApplyFullscreenImageMode()
        End Sub

        ''' Das ViewerViewModel lebt über die ganze Sitzung, diese View wird bei jedem Moduswechsel neu
        ''' gebaut. Beim Verwerfen feuert kein DataContextChanged, deshalb hängt das Abo am Entfernen aus
        ''' dem visuellen Baum - sonst bliebe je Betrachter-Besuch eine tote View am ViewModel.
        ' ── Vergleichsmodus: Fokus, gemeinsamer Zoom, gespiegelter Ausschnitt ────

        ''' <summary>Sperre gegen Rueckkopplung beim Spiegeln des Ausschnitts: das Setzen der einen
        ''' Flaeche loest deren ScrollChanged aus, das sonst sofort wieder zurueckschriebe.</summary>
        Private _mirrorsRegion As Boolean

        ''' <summary>Der Versatz einer Flaeche gegen die, die beim Koppeln den Fokus hatte, als Anteil
        ''' ihres Inhalts: so waechst er beim Zoomen mit. Er gilt nur fuer die beiden Bilder, an
        ''' denen er eingestellt wurde.</summary>
        Private NotInheritable Class ComparePaneShift
            Public Amount As Vector
            Public PanePath As String
            Public ReferenceIndex As Integer
            Public ReferencePath As String
        End Class

        Private ReadOnly _compareShifts(3) As ComparePaneShift

        ''' <summary>Der Versatz, auf den eine Flaeche zuletzt gespiegelt wurde. Avalonia meldet
        ''' ScrollChanged erst im Layoutlauf, _mirrorsRegion ist dann schon wieder aus. Solange ein
        ''' Versatz gilt, darf diese Meldung nicht fuehren: eine am Rand geklemmte Flaeche zoege
        ''' sonst die mit, die gerade gezogen wird.</summary>
        Private ReadOnly _mirroredOffsets(3) As Vector?

        ''' Die Flaeche, deren Ausschnitt die anderen zuletzt uebernommen haben.
        Private _compareLeader As Integer

        ''' <summary>Das Feld unter dem Zeiger wird aktiv, ohne Klick: Fusszeile, Info-Leiste und
        ''' das Blaettern folgen dem Bild, auf das man gerade schaut. Waehrend eines Zugs nicht:
        ''' wer den Ausschnitt eines Felds verschiebt und dabei ueber das naechste geraet, meint
        ''' weiter das erste. Eine leere Flaeche nimmt den Fokus nicht an (das entscheidet das
        ''' ViewModel).</summary>
        Private Sub OnComparePaneEntered(sender As Object, e As PointerEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCompareMode OrElse _compareZiehtScroll IsNot Nothing Then Return
            Dim sv = TryCast(sender, ScrollViewer)
            If sv Is Nothing Then Return
            vm.FocusedComparePane = ComparePaneIndexOf(sv)
        End Sub

        Private Sub OnComparePanePressed(sender As Object, e As PointerPressedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCompareMode Then Return
            Dim sv = TryCast(sender, ScrollViewer)
            If sv Is Nothing Then Return
            ' Eine leere Flaeche nimmt den Fokus nicht an (das entscheidet das ViewModel).
            vm.FocusedComparePane = ComparePaneIndexOf(sv)
            ' Verschoben wird mit LINKER oder RECHTER Taste - im Einzelbild zieht die rechte, und
            ' der Vergleich soll sich nicht anders anfuehlen. Rechts+Mausrad bleibt Zoomen, das
            ' laeuft ueber den Rad-Handler und beisst sich damit nicht.
            Dim eigenschaften = e.GetCurrentPoint(sv).Properties
            If Not eigenschaften.IsLeftButtonPressed AndAlso Not eigenschaften.IsRightButtonPressed Then Return
            _compareZiehtScroll = sv
            _compareZiehtVon = e.GetPosition(sv)
            _compareZiehtOffset = sv.Offset
            e.Pointer.Capture(sv)
        End Sub

        ''' <summary>Die Groesse EINER Vergleichsflaeche an das ViewModel melden. Die einzelne
        ''' Bildflaeche ist waehrend des Vergleichs ausgeblendet und meldet Groesse null - ohne diese
        ''' Meldung rechnete das Einpassen mit einer Flaeche von null und lieferte stumpf 100 %.</summary>
        Private Sub OnCompareViewportSizeChanged(sender As Object, e As SizeChangedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Alle sichtbaren Flaechen sind gleich gross (gleiche Spalten und Zeilen), es zaehlt
            ' deshalb die erste: sie gehoert immer zur Buehne. Eine Flaeche, die beim Umschalten
            ' auf zwei Felder verschwindet, meldet Groesse null und wuerfe das Einpassen sonst
            ' auf 100 Prozent.
            If ComparePaneIndexOf(TryCast(sender, ScrollViewer)) <> 0 Then Return
            If e.NewSize.Width <= 0 OrElse e.NewSize.Height <= 0 Then Return
            vm.SetCompareViewportSize(e.NewSize.Width, e.NewSize.Height)
            ApplyCompareFitMode()
        End Sub

        ''' <summary>Doppelklick auf eine Vergleichsflaeche oeffnet DEREN Bild im Editor. Ist in den
        ''' Einstellungen das Zoomen gewaehlt, schaltet er wie Z den Zoom aller Flaechen um, an der
        ''' Stelle unter dem Zeiger; neben dem Bild tut er dann nichts.</summary>
        Private Sub OnComparePaneDoubleTapped(sender As Object, e As TappedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCompareMode Then Return
            Dim sv = TryCast(sender, ScrollViewer)
            If sv Is Nothing Then Return
            ' Ein laufendes Ziehen beenden, sonst haengt der Zeiger-Fang am ScrollViewer, waehrend
            ' der Editor nach vorn kommt.
            _compareZiehtScroll = Nothing
            If IsDoubleClickZoom() Then
                ToggleCompareZoomAt(vm, sv, e)
                e.Handled = True
                Return
            End If
            vm.OpenComparePaneInEditor(ComparePaneIndexOf(sv))
            e.Handled = True
        End Sub

        Private Sub ToggleCompareZoomAt(vm As ViewerViewModel, pane As ScrollViewer, e As TappedEventArgs)
            Dim index = ComparePaneIndexOf(pane)
            vm.FocusedComparePane = index
            ' Eine leere Flaeche nimmt den Fokus nicht an, eine ladende hat noch kein Bild.
            If index < 0 OrElse vm.FocusedComparePane <> index OrElse vm.ComparePanes(index).Image Is Nothing Then Return
            Dim image = ComparePaneViews()(index).PaneImage
            If image Is Nothing OrElse image.Bounds.Width <= 0 OrElse image.Bounds.Height <= 0 Then Return
            Dim position = e.GetPosition(image)
            If position.X < 0 OrElse position.Y < 0 OrElse
               position.X > image.Bounds.Width OrElse position.Y > image.Bounds.Height Then Return
            vm.ToggleActualZoomAt(position.X / image.Bounds.Width, position.Y / image.Bounds.Height, e.GetPosition(pane))
        End Sub

        ''' <summary>Ziehen mit der Maus im Vergleich. Ein ScrollViewer kann das von sich aus nicht -
        ''' die einzelne Bildflaeche hat dafuer eigene Zeiger-Handler, und der Vergleich braucht sie
        ''' genauso. Der gespiegelte Ausschnitt folgt von selbst ueber ScrollChanged.</summary>
        Private _compareZiehtVon As Point
        Private _compareZiehtOffset As Vector
        Private _compareZiehtScroll As ScrollViewer

        Private Sub OnComparePaneMoved(sender As Object, e As PointerEventArgs)
            If _compareZiehtScroll Is Nothing Then Return
            Dim jetzt = e.GetPosition(_compareZiehtScroll)
            Dim dx = jetzt.X - _compareZiehtVon.X
            Dim dy = jetzt.Y - _compareZiehtVon.Y
            Dim maxX = Math.Max(0, _compareZiehtScroll.Extent.Width - _compareZiehtScroll.Viewport.Width)
            Dim maxY = Math.Max(0, _compareZiehtScroll.Extent.Height - _compareZiehtScroll.Viewport.Height)
            _compareZiehtScroll.Offset = New Vector(
                Math.Min(Math.Max(_compareZiehtOffset.X - dx, 0), maxX),
                Math.Min(Math.Max(_compareZiehtOffset.Y - dy, 0), maxY))
            e.Handled = True
        End Sub

        Private Sub OnComparePaneReleased(sender As Object, e As RoutedEventArgs)
            _compareZiehtScroll = Nothing
        End Sub


        ''' <summary>Haengt an den Rollbereich JEDER Flaeche dasselbe: Fokus und Ziehen, Doppelklick,
        ''' das Spiegeln des Ausschnitts und die Meldung der Groesse.</summary>
        Private Sub LinkComparePanes()
            For Each view In ComparePaneViews()
                Dim scroll = view.Scroll
                If scroll Is Nothing Then Continue For
                RemoveHandler scroll.ScrollChanged, AddressOf OnCompareScrollChanged
                RemoveHandler scroll.SizeChanged, AddressOf OnCompareViewportSizeChanged
                RemoveHandler scroll.PointerPressed, AddressOf OnComparePanePressed
                RemoveHandler scroll.PointerEntered, AddressOf OnComparePaneEntered
                RemoveHandler scroll.DoubleTapped, AddressOf OnComparePaneDoubleTapped
                RemoveHandler scroll.PointerMoved, AddressOf OnComparePaneMoved
                RemoveHandler scroll.PointerReleased, AddressOf OnComparePaneReleased
                RemoveHandler scroll.PointerCaptureLost, AddressOf OnComparePaneReleased
                AddHandler scroll.ScrollChanged, AddressOf OnCompareScrollChanged
                AddHandler scroll.SizeChanged, AddressOf OnCompareViewportSizeChanged
                AddHandler scroll.PointerPressed, AddressOf OnComparePanePressed
                AddHandler scroll.PointerEntered, AddressOf OnComparePaneEntered
                AddHandler scroll.DoubleTapped, AddressOf OnComparePaneDoubleTapped
                AddHandler scroll.PointerMoved, AddressOf OnComparePaneMoved
                AddHandler scroll.PointerReleased, AddressOf OnComparePaneReleased
                AddHandler scroll.PointerCaptureLost, AddressOf OnComparePaneReleased
            Next
        End Sub

        ''' <summary>Die Flaechen des Betrachters melden ein neues Bild oder ein neues Peaking-Bild:
        ''' beide brauchen dann die Masse zum Zoom.</summary>
        Private Sub OnComparePaneChanged(sender As Object, e As PropertyChangedEventArgs)
            If e.PropertyName = NameOf(ComparePaneViewModel.Image) OrElse
               e.PropertyName = NameOf(ComparePaneViewModel.FocusPeakingImage) Then
                ApplyCompareFitMode()
            ElseIf e.PropertyName = NameOf(ComparePaneViewModel.Path) Then
                DropShiftsOfChangedPane(TryCast(sender, ComparePaneViewModel))
            ElseIf e.PropertyName = NameOf(ComparePaneViewModel.IsVisible) Then
                ApplyCompareStageLayout()
            End If
        End Sub

        ''' <summary>Zwei oder vier Felder: bei zwei bekommen die zweite Zeile der Buehne und ihr
        ''' Steg die Hoehe null, die obere Zeile nimmt alles.</summary>
        Private Sub ApplyCompareStageLayout()
            Dim stage = Me.FindControl(Of Grid)("CompareStage")
            Dim vm = GetVm()
            If stage Is Nothing OrElse vm Is Nothing OrElse stage.RowDefinitions.Count < 3 Then Return
            Dim four = vm.IsCompareFourFields
            stage.RowDefinitions(1).Height = New GridLength(If(four, 6, 0))
            stage.RowDefinitions(2).Height = If(four, New GridLength(1, GridUnitType.Star), New GridLength(0))
        End Sub

        ''' <summary>Der Ausschnitt wird als PIXEL-Offset gespiegelt, nicht als Anteil: zwei Aufnahmen
        ''' derselben Szene liegen damit exakt uebereinander, und genau dafuer ist der Vergleich da.
        ''' Bei sehr verschiedenen Bildgroessen laeuft es auseinander - das ist der bewusste Preis.
        '''
        ''' Haben die Flaechen beim Koppeln einen Versatz behalten, kommt er dazu
        ''' (<see cref="MirrorFrom"/>).</summary>
        Private Sub OnCompareScrollChanged(sender As Object, e As ScrollChangedEventArgs)
            If _mirrorsRegion Then Return
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCompareMode Then Return
            ' Entkoppelt scrollt jede Flaeche fuer sich - fuer Aufnahmen, die nicht deckungsgleich
            ' sind (anderer Ausschnitt, anderes Objektiv), wo das Spiegeln die zweite Flaeche vom
            ' interessanten Bildteil wegzieht.
            If Not vm.IsCompareViewportLinked Then Return
            Dim source = TryCast(sender, ScrollViewer)
            If source Is Nothing Then Return
            Dim leader = ComparePaneIndexOf(source)
            If HasCompareShift(vm) Then
                If e IsNot Nothing AndAlso (e.ExtentDelta <> New Vector() OrElse e.ViewportDelta <> New Vector()) Then
                    ' Zoom oder Fenstergroesse: jede Flaeche meldet ihre neuen Masse, keine hat sich
                    ' bewegt. Weiter fuehrt, wer zuletzt gefuehrt hat; sonst gaebe eine am
                    ' geschrumpften Rand geklemmte Flaeche den Ausschnitt vor.
                    Dim last = CompareScrollAt(_compareLeader)
                    If last IsNot Nothing AndAlso VisibleCompareScrolls().Contains(last) Then leader = _compareLeader
                ElseIf leader >= 0 AndAlso _mirroredOffsets(leader).HasValue AndAlso _mirroredOffsets(leader).Value = source.Offset Then
                    Return
                End If
            End If
            MirrorFrom(vm, leader)
        End Sub

        ''' <summary>Die Flaeche <paramref name="leader"/> fuehrt; ALLE anderen sichtbaren folgen ihr,
        ''' jede mit ihrem Versatz und am Rand geklemmt.</summary>
        Private Sub MirrorFrom(vm As ViewerViewModel, leader As Integer)
            Dim source = CompareScrollAt(leader)
            If source Is Nothing Then Return
            _compareLeader = leader
            _mirroredOffsets(leader) = Nothing
            Dim sourceShift = ShiftInPixels(vm, leader, source)
            _mirrorsRegion = True
            Try
                For Each target In VisibleCompareScrolls()
                    If Object.ReferenceEquals(target, source) Then Continue For
                    Dim index = ComparePaneIndexOf(target)
                    Dim wanted = source.Offset - sourceShift + ShiftInPixels(vm, index, target)
                    Dim neu = New Vector(
                        Math.Min(Math.Max(wanted.X, 0), Math.Max(0, target.Extent.Width - target.Viewport.Width)),
                        Math.Min(Math.Max(wanted.Y, 0), Math.Max(0, target.Extent.Height - target.Viewport.Height)))
                    If Math.Abs(target.Offset.X - neu.X) >= 0.5 OrElse Math.Abs(target.Offset.Y - neu.Y) >= 0.5 Then target.Offset = neu
                    _mirroredOffsets(index) = target.Offset
                Next
            Finally
                _mirrorsRegion = False
            End Try
        End Sub

        ''' <summary>Merkt beim Koppeln den Versatz jeder sichtbaren Flaeche gegen die fokussierte.
        ''' False, wenn es keinen gibt (eingepasst stehen alle auf null): dann bleibt es beim
        ''' gewoehnlichen Spiegeln, und so wird man einen Versatz auch wieder los.</summary>
        Private Function RememberCompareShifts(vm As ViewerViewModel) As Boolean
            Dim reference = vm.FocusedComparePane
            Dim source = CompareScrollAt(reference)
            If source Is Nothing Then Return False
            Dim found = False
            For Each target In VisibleCompareScrolls()
                If Object.ReferenceEquals(target, source) Then Continue For
                Dim index = ComparePaneIndexOf(target)
                Dim difference = target.Offset - source.Offset
                If vm.ComparePanes(index).IsEmpty OrElse target.Extent.Width <= 0 OrElse target.Extent.Height <= 0 Then Continue For
                If Math.Abs(difference.X) < 0.5 AndAlso Math.Abs(difference.Y) < 0.5 Then Continue For
                _compareShifts(index) = New ComparePaneShift With {
                    .Amount = New Vector(difference.X / target.Extent.Width, difference.Y / target.Extent.Height),
                    .PanePath = vm.ComparePanes(index).Path,
                    .ReferenceIndex = reference,
                    .ReferencePath = vm.ComparePanes(reference).Path}
                found = True
            Next
            If found Then MirrorFrom(vm, reference)
            Return found
        End Function

        Private Sub ForgetCompareShifts()
            Array.Clear(_compareShifts)
            Array.Clear(_mirroredOffsets)
        End Sub

        ''' <summary>Der gueltige Versatz einer sichtbaren Flaeche, sonst Nothing.</summary>
        Private Function ValidCompareShift(vm As ViewerViewModel, index As Integer) As ComparePaneShift
            If index < 0 OrElse index >= _compareShifts.Length Then Return Nothing
            Dim shift = _compareShifts(index)
            If shift Is Nothing OrElse Not vm.ComparePanes(index).IsVisible Then Return Nothing
            If Not String.Equals(vm.ComparePanes(index).Path, shift.PanePath, StringComparison.Ordinal) OrElse
               Not String.Equals(vm.ComparePanes(shift.ReferenceIndex).Path, shift.ReferencePath, StringComparison.Ordinal) Then Return Nothing
            Return shift
        End Function

        Private Function HasCompareShift(vm As ViewerViewModel) As Boolean
            For index = 0 To _compareShifts.Length - 1
                If ValidCompareShift(vm, index) IsNot Nothing Then Return True
            Next
            Return False
        End Function

        Private Function ShiftInPixels(vm As ViewerViewModel, index As Integer, scroll As ScrollViewer) As Vector
            Dim shift = ValidCompareShift(vm, index)
            If shift Is Nothing Then Return New Vector()
            Return New Vector(shift.Amount.X * scroll.Extent.Width, shift.Amount.Y * scroll.Extent.Height)
        End Function

        ''' <summary>Eine Flaeche hat ein anderes Bild bekommen: ihr Versatz faellt weg, und war sie
        ''' der Bezug, fallen alle. Danach stehen die Flaechen ohne Versatz wieder auf demselben
        ''' Ausschnitt, gefuehrt von einer, deren Bild geblieben ist.</summary>
        Private Sub DropShiftsOfChangedPane(pane As ComparePaneViewModel)
            Dim vm = GetVm()
            If vm Is Nothing OrElse pane Is Nothing Then Return
            Dim reference = -1
            For index = 0 To _compareShifts.Length - 1
                If _compareShifts(index) Is Nothing OrElse ValidCompareShift(vm, index) IsNot Nothing Then Continue For
                reference = _compareShifts(index).ReferenceIndex
                _compareShifts(index) = Nothing
            Next
            If reference < 0 OrElse Not vm.IsCompareMode OrElse Not vm.IsCompareViewportLinked Then Return
            If reference = pane.Index OrElse Not vm.ComparePanes(reference).IsVisible Then
                reference = vm.ComparePanes.ToList().FindIndex(
                    Function(p) p.Index <> pane.Index AndAlso p.IsVisible AndAlso p.HasEntry)
                If reference < 0 Then Return
            End If
            MirrorFrom(vm, reference)
        End Sub

        ''' <summary>Alle Vergleichsbilder auf denselben Zoom bringen - dieselbe Rechnung wie fuer
        ''' die einzelne Flaeche (Bildgroesse mal ZoomLevel), damit ein Wert fuer alle gilt. Die
        ''' Peaking-Ebene jeder Flaeche bekommt die Masse ihres Bildes und liegt so deckungsgleich.</summary>
        Private Sub ApplyCompareFitMode()
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsCompareMode Then Return
            Dim zoom = Math.Max(0.05, vm.ZoomLevel)

            For Each view In ComparePaneViews()
                Dim source = view.Pane?.Image
                For Each imageControl In {view.PaneImage, view.PeakingImage}
                    If imageControl Is Nothing Then Continue For
                    If source Is Nothing Then
                        imageControl.Width = Double.NaN
                        imageControl.Height = Double.NaN
                        Continue For
                    End If
                    imageControl.Width = Math.Round(source.Size.Width * zoom, MidpointRounding.AwayFromZero)
                    imageControl.Height = Math.Round(source.Size.Height * zoom, MidpointRounding.AwayFromZero)
                    imageControl.MaxWidth = Double.PositiveInfinity
                    imageControl.MaxHeight = Double.PositiveInfinity
                Next
            Next
        End Sub

        ''' <summary>Der Betrachter ist wieder der sichtbare Modus. Alles, was am Bild haengt und
        ''' sich geaendert haben kann, waehrend er verborgen war: Fokus, Einpassen, den Filmstreifen
        ''' zum aktuellen Bild rollen und die Videoflaeche nachfuehren. Das Bild selbst kann
        ''' inzwischen ein anderes sein - aus der Galerie kommt man mit einer neuen Auswahl
        ''' zurueck.</summary>
        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            ApplyVideoLayout()
            Dispatcher.UIThread.Post(Sub() Me.Focus(), DispatcherPriority.Background)
            Dispatcher.UIThread.Post(Sub()
                                         ApplyImageFitMode()
                                         _filmstripController.ScrollToCurrent()
                                         UpdateActiveVideoView()
                                     End Sub, DispatcherPriority.Loaded)
        End Sub

        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            LinkComparePanes()
            _isAttached = True
            RebindViewModel()
            ApplyVideoLayout()
            ' Wie die Galerie: ohne Fokus im eigenen Teilbaum sieht diese View KEINE Taste - beim
            ' Wechsel aus der Galerie waren Strg+L/R, Strg+I/E und die Pfeiltasten deshalb tot, bis
            ' man ins Bild oder in den Filmstreifen geklickt hat.
            Dispatcher.UIThread.Post(Sub() Me.Focus(), DispatcherPriority.Background)
            Dispatcher.UIThread.Post(Sub()
                                         ApplyImageFitMode()
                                         _filmstripController.ScrollToCurrent()
                                         UpdateActiveVideoView()
                                     End Sub, DispatcherPriority.Loaded)
        End Sub

        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnDetachedFromVisualTree(e)
            _isAttached = False
            ' Eine andere Ansicht: der Rahmen soll bei der Rueckkehr nicht noch stehen.
            GetVm()?.EndCrop()
            UnsubscribeViewModel()
        End Sub

        Private Sub RebindViewModel()
            UnsubscribeViewModel()
            If Not _isAttached Then Return
            _subscribedVm = GetVm()
            If _subscribedVm IsNot Nothing Then
                AddHandler _subscribedVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
                AddHandler _subscribedVm.CenteredZoomRequested, AddressOf OnCenteredZoomRequested
                AddHandler _subscribedVm.InfoPanel.NavigatorPanRequested, AddressOf OnNavigatorPanRequested
                AddHandler _subscribedVm.FaceFrames.CollectionChanged, AddressOf OnImageMarksChanged
                AddHandler _subscribedVm.FocusFrames.CollectionChanged, AddressOf OnImageMarksChanged
                For Each pane In _subscribedVm.ComparePanes
                    AddHandler pane.PropertyChanged, AddressOf OnComparePaneChanged
                Next
                ApplyCompareStageLayout()
                ' Eine Aenderung der Seite, solange die Ansicht nicht im Baum hing, kam hier nicht an.
                ApplyFilmstripPlacement()
                RebuildImageMarkVisuals()
            End If
        End Sub

        Private Sub UnsubscribeViewModel()
            If _subscribedVm Is Nothing Then Return
            RemoveHandler _subscribedVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
            RemoveHandler _subscribedVm.CenteredZoomRequested, AddressOf OnCenteredZoomRequested
            RemoveHandler _subscribedVm.InfoPanel.NavigatorPanRequested, AddressOf OnNavigatorPanRequested
            RemoveHandler _subscribedVm.FaceFrames.CollectionChanged, AddressOf OnImageMarksChanged
            RemoveHandler _subscribedVm.FocusFrames.CollectionChanged, AddressOf OnImageMarksChanged
            For Each pane In _subscribedVm.ComparePanes
                RemoveHandler pane.PropertyChanged, AddressOf OnComparePaneChanged
            Next
            _subscribedVm = Nothing
        End Sub

        ' ── Markierungen ueber dem Bild: Gesichtsrahmen und Fokusfelder ───────────
        '
        ' Beide liegen in Anteilen des gezeigten Bildes vor (ViewerViewModel.FaceFrames und
        ' FocusFrames) und werden hier zu Formen auf ImageMarkCanvas: Gesichter als Rechteck mit
        ' Namensschild, Fokusfelder als vier Ecken, oder als Kreuz, wo die Kamera keine Groesse
        ' nennt. Die Ebene liegt NEBEN der Huelle des Bildes, nicht darin: Drehen und Spiegeln des
        ' Betrachters laufen als RenderTransform der Huelle, und in ihr stuende der Name dann quer
        ' oder spiegelverkehrt, und jeder Strich wuerde mit dem Zoom dicker. Die Ecken gehen
        ' deshalb ueber TranslatePoint durch die Huelle, so wie beim Zuschnitt-Rahmen.
        '
        ' Aufbauen und Verschieben sind getrennt: aufgebaut wird nur, wenn sich eine der beiden
        ' Listen aendert, verschoben nach jedem Layoutlauf. Jede Markierung bringt dafuer nur ihre
        ' Lage in Anteilen und eine Routine mit, die sie auf ein Rechteck der Ebene legt
        ' (ImageMark.Place); das Verschieben selbst kennt die Arten nicht. Bleibt das Rechteck
        ' gleich, wird nichts gesetzt, und es entsteht kein neuer Layoutlauf.

        ''' <summary>Eine Markierung ueber dem Bild: ihre Lage in Anteilen des gezeigten Bildes und
        ''' die Routine, die ihre Formen auf ein Rechteck der Ebene legt.</summary>
        Private NotInheritable Class ImageMark
            Public Left As Double
            Public Top As Double
            Public Right As Double
            Public Bottom As Double
            Public Place As Action(Of Rect)
            ' Das zuletzt gesetzte Rechteck; NaN erzwingt das erste Setzen.
            Public Placed As New Rect(Double.NaN, Double.NaN, 0, 0)
        End Class

        Private ReadOnly _imageMarks As New List(Of ImageMark)()
        Private _imageMarkLayoutHooked As Boolean
        Private _imageMarkRebuildQueued As Boolean

        ''' <summary>Eine der beiden Listen hat sich geaendert. Gesammelt ueber einen Takt: die
        ''' Listen werden Stueck fuer Stueck gefuellt, und eine Aufnahme mit Dutzenden scharf
        ''' gemeldeter Felder baute sonst fuer jedes einzelne alles neu auf.</summary>
        Private Sub OnImageMarksChanged(sender As Object, e As Specialized.NotifyCollectionChangedEventArgs)
            If _imageMarkRebuildQueued Then Return
            _imageMarkRebuildQueued = True
            Dispatcher.UIThread.Post(
                Sub()
                    _imageMarkRebuildQueued = False
                    RebuildImageMarkVisuals()
                End Sub, DispatcherPriority.Render)
        End Sub

        Private Sub RebuildImageMarkVisuals()
            Dim canvas = Me.FindControl(Of Canvas)("ImageMarkCanvas")
            If canvas Is Nothing Then Return
            canvas.Children.Clear()
            _imageMarks.Clear()
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If Not _imageMarkLayoutHooked Then
                Dim image = Me.FindControl(Of Image)("MainImage")
                If image IsNot Nothing Then
                    AddHandler image.LayoutUpdated, Sub(s, e) UpdateImageMarkPositions()
                    _imageMarkLayoutHooked = True
                End If
            End If
            ' Fokusfelder zuerst, also UNTER den Gesichtsrahmen: der Name eines Gesichts soll
            ' lesbar bleiben, wenn ein Feld auf ihm liegt.
            For Each focusFrame In vm.FocusFrames
                _imageMarks.Add(BuildFocusMark(canvas, focusFrame))
            Next
            For Each frame In vm.FaceFrames
                Dim box As New Avalonia.Controls.Shapes.Rectangle With {.StrokeThickness = 2, .IsHitTestVisible = False}
                ' Vorschlag und Handarbeit sehen verschieden aus, wie in der Leiste: bestaetigt
                ' durchgezogen, vorgeschlagen und unbenannt gestrichelt; unbenannt ohne Schild.
                If frame.Kind <> FaceFrameKind.Confirmed Then
                    box.StrokeDashArray = New Avalonia.Collections.AvaloniaList(Of Double) From {4.0, 3.0}
                End If
                If frame.Kind = FaceFrameKind.Unnamed Then
                    box.Stroke = New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(&HE6, &HFF, &HFF, &HFF))
                Else
                    box.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, Me.GetResourceObservable("FP.Accent"))
                End If
                canvas.Children.Add(box)
                Dim label As Border = Nothing
                If frame.Kind <> FaceFrameKind.Unnamed Then
                    Dim text As New TextBlock With {
                        .Text = frame.Label,
                        .Foreground = Avalonia.Media.Brushes.White,
                        .FontWeight = If(frame.Kind = FaceFrameKind.Confirmed, Avalonia.Media.FontWeight.SemiBold, Avalonia.Media.FontWeight.Normal),
                        .FontStyle = If(frame.Kind = FaceFrameKind.Suggested, Avalonia.Media.FontStyle.Italic, Avalonia.Media.FontStyle.Normal)
                    }
                    text.Bind(TextBlock.FontSizeProperty, Me.GetResourceObservable("FP.Font.Small"))
                    label = New Border With {
                        .Background = New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(&HCC, &H1A, &H1D, &H24)),
                        .CornerRadius = New CornerRadius(4),
                        .Padding = New Thickness(6, 2),
                        .IsHitTestVisible = False,
                        .Child = text
                    }
                    canvas.Children.Add(label)
                End If
                ' Das Schild steht unter dem Rahmen, am linken Rand.
                Dim faceBox = box, faceLabel = label
                _imageMarks.Add(New ImageMark With {
                    .Left = frame.Left, .Top = frame.Top, .Right = frame.Right, .Bottom = frame.Bottom,
                    .Place = Sub(area)
                                 Canvas.SetLeft(faceBox, area.X)
                                 Canvas.SetTop(faceBox, area.Y)
                                 faceBox.Width = Math.Max(1, area.Width)
                                 faceBox.Height = Math.Max(1, area.Height)
                                 If faceLabel IsNot Nothing Then
                                     Canvas.SetLeft(faceLabel, area.X)
                                     Canvas.SetTop(faceLabel, area.Bottom + 3)
                                 End If
                             End Sub})
            Next
            UpdateImageMarkPositions()
        End Sub

        ' Die Fokusfelder sind gruen wie in den Suchern der Kameras: die Akzentfarbe gehoert den
        ' bestaetigten Gesichtern, gestricheltes Weiss den unbenannten. Darunter liegt derselbe
        ' Zug dunkel und breiter, damit er auch auf hellem Laub oder Himmel zu sehen ist.
        Friend Shared ReadOnly FocusMarkBrush As New Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.FromArgb(&HFF, &H5B, &HE3, &H7A))
        Friend Shared ReadOnly FocusMarkShadowBrush As New Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.FromArgb(&HA0, 0, 0, 0))
        ' Halbe Armlaenge des Kreuzes und die Luecke in seiner Mitte, in Bildschirmpunkten: es
        ' zeigt eine Stelle, keine Flaeche, und waechst deshalb nicht mit dem Zoom.
        Private Const FocusCrossArm As Double = 13
        Private Const FocusCrossGap As Double = 4

        ''' <summary>Die Formen eines Fokusfelds: zwei Linienzuege (dunkel unten, gruen oben), deren
        ''' Verlauf beim Verschieben neu gesetzt wird. Kein Schild.</summary>
        Private Shared Function BuildFocusMark(canvas As Canvas, focus As FocusFrame) As ImageMark
            Dim shadow As New Avalonia.Controls.Shapes.Path With {.Stroke = FocusMarkShadowBrush, .StrokeThickness = 4, .IsHitTestVisible = False}
            Dim line As New Avalonia.Controls.Shapes.Path With {.Stroke = FocusMarkBrush, .StrokeThickness = 2, .IsHitTestVisible = False}
            canvas.Children.Add(shadow)
            canvas.Children.Add(line)
            Dim hasSize = focus.HasSize
            Return New ImageMark With {
                .Left = focus.Left, .Top = focus.Top, .Right = focus.Right, .Bottom = focus.Bottom,
                .Place = Sub(area)
                             Dim geometry = FocusMarkGeometry(area, hasSize)
                             shadow.Data = geometry
                             line.Data = geometry
                         End Sub}
        End Function

        ''' <summary>Der Linienzug eines Fokusfelds in Koordinaten der Ebene: die vier Ecken des
        ''' Rechtecks (je ein Viertel der kuerzeren Kante lang), oder ein Kreuz mit offener Mitte
        ''' um den Mittelpunkt, wenn das Feld keine Groesse hat.</summary>
        Friend Shared Function FocusMarkGeometry(area As Rect, hasSize As Boolean) As Avalonia.Media.Geometry
            Dim geometry As New Avalonia.Media.StreamGeometry()
            Using context = geometry.Open()
                Dim addLine = Sub(x1 As Double, y1 As Double, x2 As Double, y2 As Double)
                                  context.BeginFigure(New Point(x1, y1), False)
                                  context.LineTo(New Point(x2, y2))
                                  context.EndFigure(False)
                              End Sub
                Dim addCorner = Sub(x As Double, y As Double, dx As Double, dy As Double)
                                    context.BeginFigure(New Point(x + dx, y), False)
                                    context.LineTo(New Point(x, y))
                                    context.LineTo(New Point(x, y + dy))
                                    context.EndFigure(False)
                                End Sub
                If hasSize Then
                    Dim arm = Math.Max(3.0, Math.Min(area.Width, area.Height) / 4)
                    arm = Math.Min(arm, Math.Min(area.Width, area.Height) / 2)
                    addCorner(area.Left, area.Top, arm, arm)
                    addCorner(area.Right, area.Top, -arm, arm)
                    addCorner(area.Left, area.Bottom, arm, -arm)
                    addCorner(area.Right, area.Bottom, -arm, -arm)
                Else
                    Dim cx = area.Center.X, cy = area.Center.Y
                    addLine(cx - FocusCrossArm, cy, cx - FocusCrossGap, cy)
                    addLine(cx + FocusCrossGap, cy, cx + FocusCrossArm, cy)
                    addLine(cx, cy - FocusCrossArm, cx, cy - FocusCrossGap)
                    addLine(cx, cy + FocusCrossGap, cx, cy + FocusCrossArm)
                End If
            End Using
            Return geometry
        End Function

        ''' <summary>Legt die Markierungen auf das Bild, wie es gerade gezoomt, verschoben, gedreht
        ''' und gespiegelt ist.</summary>
        Private Sub UpdateImageMarkPositions()
            If _imageMarks.Count = 0 Then Return
            Dim image = Me.FindControl(Of Image)("MainImage")
            Dim layer = Me.FindControl(Of Canvas)("ImageMarkCanvas")
            If image Is Nothing OrElse layer Is Nothing OrElse Not layer.IsVisible Then Return
            Dim size = image.Bounds.Size
            If size.Width <= 0 OrElse size.Height <= 0 Then Return
            For Each mark In _imageMarks
                ' Alle vier Ecken: bei einem Winkel, der kein Vielfaches von 90 Grad ist, liegen zwei
                ' gegenueberliegende allein nicht mehr auf dem umschliessenden Rechteck.
                Dim x1 = Double.MaxValue, y1 = Double.MaxValue, x2 = Double.MinValue, y2 = Double.MinValue
                Dim complete = True
                For Each corner In {New Point(mark.Left, mark.Top), New Point(mark.Right, mark.Top),
                                    New Point(mark.Left, mark.Bottom), New Point(mark.Right, mark.Bottom)}
                    Dim mapped = image.TranslatePoint(New Point(corner.X * size.Width, corner.Y * size.Height), layer)
                    If Not mapped.HasValue Then
                        complete = False
                        Exit For
                    End If
                    x1 = Math.Min(x1, mapped.Value.X) : x2 = Math.Max(x2, mapped.Value.X)
                    y1 = Math.Min(y1, mapped.Value.Y) : y2 = Math.Max(y2, mapped.Value.Y)
                Next
                If Not complete Then Continue For
                Dim area As New Rect(x1, y1, x2 - x1, y2 - y1)
                If area = mark.Placed Then Continue For
                mark.Placed = area
                mark.Place(area)
            Next
        End Sub

        ' ── Navigator im Infopanel ───────────────────────────────────────────────
        '
        ' Das Infopanel zeigt das Bild klein mit dem gerade gezeigten Ausschnitt
        ' (InfoPanelViewModel.UpdateNavigator); gezogen meldet es die neue Mitte zurueck. Im Fenster
        ' kommt der Ausschnitt aus dem Rollbereich, im Vollbild aus Zoom und Versatz der Ansicht.

        Public Sub OnImageScrollChanged(sender As Object, e As ScrollChangedEventArgs)
            PublishNavigator()
        End Sub

        ''' <summary>Meldet dem Infopanel, welcher Teil des Bildes zu sehen ist. Nichts im Vergleich,
        ''' ohne Bild und bei gedrehtem oder gespiegeltem Bild: Drehen und Spiegeln laufen als
        ''' RenderTransform und aendern den Rollbereich nicht, der Navigator zeigte das ungedrehte Bild
        ''' mit einem Rechteck an der falschen Stelle.</summary>
        Private Sub PublishNavigator()
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim image = vm.CurrentImage
            Dim rect As New Rect()
            If image IsNot Nothing AndAlso Not vm.IsCompareMode AndAlso image.Size.Width > 0 AndAlso image.Size.Height > 0 Then
                If vm.IsFullscreenMode Then
                    Dim fullscreenImage = Me.FindControl(Of Image)("FullscreenImage")
                    Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
                    If _fullscreenZoom > 0 AndAlso fullscreenImage IsNot Nothing AndAlso viewport IsNot Nothing Then
                        Dim w = fullscreenImage.Width, h = fullscreenImage.Height
                        Dim vw = viewport.Bounds.Width, vh = viewport.Bounds.Height
                        rect = ViewportNavigator.VisibleRectOnStage((vw - w) / 2 + _fullscreenPan.X, (vh - h) / 2 + _fullscreenPan.Y,
                                                                    w, h, vw, vh)
                    End If
                ElseIf Math.Abs(vm.RotationAngle Mod 360) < 0.01 AndAlso Math.Abs(vm.ScaleX - 1) < 0.0001 Then
                    Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
                    If scrollViewer IsNot Nothing Then
                        rect = ViewportNavigator.VisibleRect(scrollViewer.Offset.X, scrollViewer.Offset.Y,
                                                             scrollViewer.Viewport.Width, scrollViewer.Viewport.Height,
                                                             scrollViewer.Extent.Width, scrollViewer.Extent.Height)
                    End If
                End If
            End If
            Dim aspect = If(image IsNot Nothing AndAlso image.Size.Height > 0, image.Size.Width / image.Size.Height, 1.5)
            vm.InfoPanel.UpdateNavigator(If(ViewportNavigator.HasViewport(rect), NavigatorSource(vm, aspect), Nothing), rect, aspect)
        End Sub

        ''' <summary>Was der Navigator klein zeigt: das Vorschaubild der Kachel, wenn es da ist und
        ''' dasselbe Seitenverhaeltnis hat. Das gezeigte Bild selbst kann ein volles RAW sein, und es
        ''' bei jedem Schritt eines Schwenks auf die Breite des Panels herunterzurechnen kostet
        ''' unnoetig. Bei anderem Verhaeltnis (die eingebettete Vorschau einer RAW ist mitunter
        ''' anders beschnitten) bleibt es beim Bild, sonst saesse das Rechteck daneben.</summary>
        Private Shared Function NavigatorSource(vm As ViewerViewModel, aspect As Double) As Avalonia.Media.IImage
            Dim index = vm.CurrentFilmstripIndex
            Dim items = vm.FilmstripItems
            If items IsNot Nothing AndAlso index >= 0 AndAlso index < items.Count Then
                Dim thumbnail = items(index)?.Thumbnail
                If thumbnail IsNot Nothing AndAlso thumbnail.Size.Height > 0 AndAlso
                   Math.Abs(thumbnail.Size.Width / thumbnail.Size.Height - aspect) < aspect * 0.01 Then Return thumbnail
            End If
            Return vm.CurrentImage
        End Function

        ''' <summary>Im Navigator gezogen: die Mitte des Ausschnitts dorthin, am Rand geklemmt.</summary>
        Private Sub OnNavigatorPanRequested(sender As Object, center As Point)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            If vm.IsFullscreenMode Then
                Dim fullscreenImage = Me.FindControl(Of Image)("FullscreenImage")
                If _fullscreenZoom <= 0 OrElse fullscreenImage Is Nothing Then Return
                _fullscreenPan = New Vector(fullscreenImage.Width * (0.5 - center.X), fullscreenImage.Height * (0.5 - center.Y))
                ApplyFullscreenImageMode()
                Return
            End If
            Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
            If scrollViewer Is Nothing Then Return
            scrollViewer.Offset = New Vector(OffsetForAnchor(center.X, scrollViewer.Viewport.Width, scrollViewer.Extent.Width),
                                             OffsetForAnchor(center.Y, scrollViewer.Viewport.Height, scrollViewer.Extent.Height))
        End Sub

        ''' Ein Druck auf SHIFT+PFEIL verschiebt um ein Achtel des Sichtfensters.
        Private Const PanStepFraction As Double = 0.125

        ''' <summary>Zoom um die Mitte des Sichtfensters (Plus, Minus, 100 Prozent, Z). Die Stelle, die
        ''' gerade in der Mitte steht, wird VOR dem Neu-Vermessen abgelesen - danach stuenden Umfang
        ''' und Versatz schon fuer den neuen Zoom - und nach dem Layout-Durchlauf wieder in die Mitte
        ''' gerueckt. Im Vergleich gekoppelt nur die fokussierte Flaeche, die andere folgt ueber die
        ''' Spiegelung; entkoppelt behaelt jede ihre eigene Mitte.</summary>
        Private Sub OnCenteredZoomRequested(sender As Object, e As EventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Z bei sichtbaren Fokusfeldern: nicht die Mitte des Sichtfensters halten, sondern das
            ' Feld in die Mitte ruecken; beim Doppelklick die Stelle unter dem Zeiger dort lassen. Im
            ' Vergleich gilt das der AKTIVEN Flaeche; gekoppelt folgen die anderen ueber die Spiegelung.
            Dim target = TryCast(e, ZoomAnchorEventArgs)
            If target IsNot Nothing Then
                If vm.IsCompareMode Then
                    Dim focusedPane = vm.FocusedComparePane
                    Dispatcher.UIThread.Post(Sub() PlaceComparePanePoint(focusedPane, target), DispatcherPriority.Background)
                Else
                    Dispatcher.UIThread.Post(Sub() PlaceImagePoint(target), DispatcherPriority.Background)
                End If
                ' Doppelklick bei entkoppelten Flaechen: die uebrigen behalten unten jede ihre Mitte.
                If Not target.ViewportPoint.HasValue OrElse Not vm.IsCompareMode OrElse vm.IsCompareViewportLinked Then Return
            End If
            Dim panes As New List(Of ScrollViewer)()
            If Not vm.IsCompareMode Then
                panes.Add(Me.FindControl(Of ScrollViewer)("ImageScrollViewer"))
            ElseIf vm.IsCompareViewportLinked Then
                panes.Add(CompareScrollAt(vm.FocusedComparePane))
            Else
                panes.AddRange(VisibleCompareScrolls())
                If target IsNot Nothing Then panes.Remove(CompareScrollAt(vm.FocusedComparePane))
            End If

            Dim anchors As New List(Of (Pane As ScrollViewer, X As Double, Y As Double))()
            For Each pane In panes
                If pane Is Nothing Then Continue For
                anchors.Add((pane,
                             CenterAnchor(pane.Offset.X, pane.Viewport.Width, pane.Extent.Width),
                             CenterAnchor(pane.Offset.Y, pane.Viewport.Height, pane.Extent.Height)))
            Next
            If anchors.Count = 0 Then Return

            Dispatcher.UIThread.Post(
                Sub()
                    For Each anchor In anchors
                        Dim pane = anchor.Pane
                        pane.Offset = New Vector(OffsetForAnchor(anchor.X, pane.Viewport.Width, pane.Extent.Width),
                                                 OffsetForAnchor(anchor.Y, pane.Viewport.Height, pane.Extent.Height))
                    Next
                End Sub, DispatcherPriority.Background)
        End Sub

        ''' <summary>Rueckt die gewuenschte Stelle des Bildes an ihren Platz im Sichtfenster der
        ''' Einzelansicht.</summary>
        Private Sub PlaceImagePoint(target As ZoomAnchorEventArgs)
            PlacePointInPane(Me.FindControl(Of Image)("MainImage"), Me.FindControl(Of ScrollViewer)("ImageScrollViewer"), target)
        End Sub

        ''' <summary>Dasselbe fuer eine Flaeche des Vergleichs. Dort wird nicht gedreht und nicht
        ''' gespiegelt.</summary>
        Private Sub PlaceComparePanePoint(paneIndex As Integer, target As ZoomAnchorEventArgs)
            Dim views = ComparePaneViews()
            If paneIndex < 0 OrElse paneIndex >= views.Count Then Return
            PlacePointInPane(views(paneIndex).PaneImage, views(paneIndex).Scroll, target)
        End Sub

        ''' <summary>Schiebt den Ausschnitt so, dass eine Stelle des Bildes (Anteile des gezeigten
        ''' Bildes) in der Mitte des Sichtfensters steht oder an dem mitgegebenen Punkt, am Rand
        ''' geklemmt. NACH dem Layoutlauf zu rufen, der den neuen Zoom vermessen hat. Die Stelle geht
        ''' ueber TranslatePoint durch die Huelle des Bildes: Drehen und Spiegeln des Betrachters und
        ''' die Lage in der Mitte der Flaeche sind damit eingerechnet.</summary>
        Private Shared Sub PlacePointInPane(image As Image, pane As ScrollViewer, target As ZoomAnchorEventArgs)
            Dim content = TryCast(pane?.Content, Visual)
            If image Is Nothing OrElse pane Is Nothing OrElse content Is Nothing Then Return
            Dim size = image.Bounds.Size
            Dim extent = pane.Extent
            If size.Width <= 0 OrElse size.Height <= 0 OrElse extent.Width <= 0 OrElse extent.Height <= 0 Then Return
            Dim mapped = image.TranslatePoint(New Point(target.X * size.Width, target.Y * size.Height), content)
            If Not mapped.HasValue Then Return
            If target.ViewportPoint.HasValue Then
                Dim wanted = mapped.Value - target.ViewportPoint.Value
                pane.Offset = New Vector(Math.Max(0, Math.Min(wanted.X, extent.Width - pane.Viewport.Width)),
                                         Math.Max(0, Math.Min(wanted.Y, extent.Height - pane.Viewport.Height)))
                Return
            End If
            pane.Offset = New Vector(OffsetForAnchor(mapped.Value.X / extent.Width, pane.Viewport.Width, extent.Width),
                                     OffsetForAnchor(mapped.Value.Y / extent.Height, pane.Viewport.Height, extent.Height))
        End Sub

        ''' <summary>Welche Stelle des Inhalts (0 bis 1) in der Mitte des Sichtfensters steht. Passt der
        ''' Inhalt ganz hinein - eingepasst -, ist es seine Mitte; der Sprung auf 100 Prozent zeigt dann
        ''' die Bildmitte statt der oberen Ecke.</summary>
        Friend Shared Function CenterAnchor(offset As Double, viewport As Double, extent As Double) As Double
            If extent <= 0 OrElse extent <= viewport + 0.5 Then Return 0.5
            Return Math.Max(0, Math.Min(1, (offset + viewport / 2) / extent))
        End Function

        ''' <summary>Der Versatz, der die Stelle <paramref name="anchor"/> in die Mitte bringt, am Rand
        ''' geklemmt: ueber das Bild hinaus wird nicht geschoben.</summary>
        Friend Shared Function OffsetForAnchor(anchor As Double, viewport As Double, extent As Double) As Double
            Dim maxOffset = Math.Max(0, extent - viewport)
            Return Math.Max(0, Math.Min(maxOffset, anchor * extent - viewport / 2))
        End Function

        ''' <summary>Die Richtung fuer SHIFT+PFEIL, sonst Nothing. Nur SHIFT allein: der blanke Pfeil
        ''' blaettert, STRG+PFEIL dreht. Der Parameter heisst nicht "key" - der Name verdeckte in VB
        ''' den Typ Key, und die Faelle darunter vergliechen mit sich selbst.</summary>
        Friend Shared Function PanDirection(pressedKey As Key, modifiers As KeyModifiers) As Vector?
            If modifiers <> KeyModifiers.Shift Then Return Nothing
            Select Case pressedKey
                Case Key.Left : Return New Vector(-1, 0)
                Case Key.Right : Return New Vector(1, 0)
                Case Key.Up : Return New Vector(0, -1)
                Case Key.Down : Return New Vector(0, 1)
            End Select
            Return Nothing
        End Function

        ''' <summary>Verschiebt den Ausschnitt; im Vergleich den der fokussierten Flaeche, gekoppelt
        ''' folgt die andere. Eingepasst gibt es nichts zu verschieben, der Druck bleibt folgenlos.</summary>
        Private Sub PanBy(direction As Vector)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim pane = If(vm.IsCompareMode, CompareScrollAt(vm.FocusedComparePane),
                          Me.FindControl(Of ScrollViewer)("ImageScrollViewer"))
            If pane Is Nothing Then Return
            Dim targetX = pane.Offset.X + direction.X * pane.Viewport.Width * PanStepFraction
            Dim targetY = pane.Offset.Y + direction.Y * pane.Viewport.Height * PanStepFraction
            pane.Offset = New Vector(Math.Max(0, Math.Min(targetX, pane.Extent.Width - pane.Viewport.Width)),
                                     Math.Max(0, Math.Min(targetY, pane.Extent.Height - pane.Viewport.Height)))
        End Sub

        Private Sub HandleDataContextChanged(sender As Object, e As EventArgs)
            RebindViewModel()

            _filmstripController.Reset()
            ApplyFilmstripPlacement()
            ApplyImageFitMode()
            _filmstripController.ScrollToCurrent()
            ApplyVideoLayout()
            UpdateActiveVideoView()
            UpdateVideoPlaybackBarVisibility()
        End Sub

        Private Sub OnViewModelPropertyChanged(sender As Object, e As PropertyChangedEventArgs)
            If e.PropertyName = NameOf(ViewerViewModel.IsFitToWindow) OrElse
               e.PropertyName = NameOf(ViewerViewModel.CurrentImage) OrElse
               e.PropertyName = NameOf(ViewerViewModel.ZoomLevel) OrElse
               e.PropertyName = NameOf(ViewerViewModel.RotationAngle) Then
                ApplyImageFitMode()
                ApplyFullscreenImageMode()
            End If

            ' Das Bild der Vollbildflaeche ist im Vergleich das des aktiven Felds, nicht
            ' CurrentImage; die Flaeche wird fuer jedes neue Bild neu bemessen.
            If e.PropertyName = NameOf(ViewerViewModel.FullscreenImage) Then ApplyFullscreenImageMode()

            ' Die Bildleiste im Vollbild verlangt ein geladenes Bild. Wird das Vollbild geoeffnet,
            ' waehrend es noch laedt, entscheidet erst dieses Eintreffen, ob sie zu sehen ist.
            If e.PropertyName = NameOf(ViewerViewModel.FullscreenImage) Then UpdateFullscreenImageBar()

            ' Der Vergleich teilt sich denselben ZoomLevel - alle Flaechen muessen also bei jeder
            ' Zoomaenderung neu bemessen werden. Ein neu geladenes Vergleichsbild meldet seine
            ' Flaeche selbst (OnComparePaneChanged).
            If e.PropertyName = NameOf(ViewerViewModel.ZoomLevel) OrElse
               e.PropertyName = NameOf(ViewerViewModel.IsCompareMode) OrElse
               e.PropertyName = NameOf(ViewerViewModel.CompareFieldCount) Then
                If Not GetVm()?.IsCompareMode Then ForgetCompareShifts()
                ApplyCompareStageLayout()
                ApplyCompareFitMode()
            End If

            ' Vergleich, Drehen und Spiegeln blenden den Navigator aus bzw. wieder ein (PublishNavigator).
            If e.PropertyName = NameOf(ViewerViewModel.IsCompareMode) OrElse
               e.PropertyName = NameOf(ViewerViewModel.RotationAngle) OrElse
               e.PropertyName = NameOf(ViewerViewModel.ScaleX) Then PublishNavigator()

            ' Drehen und Spiegeln aendern nur die RenderTransform, keinen Layoutlauf: die Rahmen
            ' werden danach von Hand nachgezogen, sobald die Bindung die Transformation gesetzt hat.
            If e.PropertyName = NameOf(ViewerViewModel.RotationAngle) OrElse
               e.PropertyName = NameOf(ViewerViewModel.ScaleX) OrElse
               e.PropertyName = NameOf(ViewerViewModel.ShowImageMarks) Then
                Dispatcher.UIThread.Post(AddressOf UpdateImageMarkPositions, DispatcherPriority.Render)
            End If

            If e.PropertyName = NameOf(ViewerViewModel.IsCropping) Then ApplyCropMode()
            If e.PropertyName = NameOf(ViewerViewModel.CropShare) Then UpdateCropFrame()

            If e.PropertyName = NameOf(ViewerViewModel.IsFullscreenMode) Then
                ' Das Vollbild hat seine eigene Bildflaeche, der Rahmen laege dort nicht.
                GetVm()?.EndCrop()
                ' Rein und raus beginnt eingepasst, und ein Filmstreifen im Vollbild geht an seinen
                ' Platz im Fenster zurueck.
                _fullscreenZoom = 0
                _fullscreenPan = New Vector(0, 0)
                _fullscreenPanning = False
                If _fullscreenFilmstripEdge IsNot Nothing Then HideFullscreenFilmstrip()
                ApplyFullscreenImageMode()
                ApplyVideoLayout()
                UpdateFullscreenInfoLayout()
                ' Ein angehefteter Filmstreifen steht gleich wieder da, sobald das Vollbild steht.
                Avalonia.Threading.Dispatcher.UIThread.Post(AddressOf ApplyFullscreenFilmstripPinned, Avalonia.Threading.DispatcherPriority.Loaded)
                ' Beim Betreten kurz zeigen, dass es die Leiste gibt; die Ruhezeit nimmt sie wieder.
                _fullscreenVideoControlsVisible = True
                ResetFullscreenVideoControlsVisibility()
            End If

            ' Ein anderes Bild im Vollbild steht wieder eingepasst. Geprueft wird am Bild, nicht an
            ' einer Meldung von CurrentImagePath: LoadPathAt setzt erst das Feld und dann die
            ' Eigenschaft mit demselben Wert, und RaiseAndSetIfChanged meldet dann nichts.
            If e.PropertyName = NameOf(ViewerViewModel.FullscreenImage) AndAlso _fullscreenZoom > 0 Then
                Dim path = GetVm()?.CurrentImagePath
                If Not String.Equals(path, _fullscreenZoomPath, StringComparison.Ordinal) Then ResetFullscreenZoom()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.IsSlideshowPaused) OrElse
               e.PropertyName = NameOf(ViewerViewModel.IsSlideshowPlaying) Then
                ' Laeuft die Diashow weiter, steht das Bild wieder eingepasst.
                Dim playing = GetVm()?.IsSlideshowPlaying
                If playing.GetValueOrDefault() AndAlso _fullscreenZoom > 0 Then ResetFullscreenZoom()
                ' Anhalten zeigt die Leiste kurz, damit "Angehalten" zu sehen ist; die Ruhezeit nimmt
                ' sie wieder, wie bei laufender Diashow.
                If e.PropertyName = NameOf(ViewerViewModel.IsSlideshowPaused) AndAlso
                   GetVm()?.IsSlideshowPaused = True AndAlso GetVm()?.IsFullscreenMode = True Then
                    NoteFullscreenVideoControlsActivity()
                End If
                UpdateFullscreenImageBar()
            End If

            ' ShowVideoSurface kippt beim Videoende (Fläche verschwindet) und beim erneuten Abspielen
            ' (Fläche kommt zurück) - im zweiten Fall muss der Player an das neu erzeugte native Fenster.
            ' ShowsVideoStage kippt, wenn der Film eines Bewegtbilds beginnt oder endet: die Datei
            ' bleibt ein Bild, aber die Videoflaeche liegt solange darueber. Alles Folgende in dieser
            ' Ansicht fragt deshalb ShowsVideoStage, nicht IsVideoFile. Gemeldet wird es bei jedem
            ' Bildwechsel mit (das ViewModel reicht die Meldung von IsVideoFile weiter).
            If e.PropertyName = NameOf(ViewerViewModel.ShowsVideoStage) OrElse
               e.PropertyName = NameOf(ViewerViewModel.ShowVideoSurface) Then
                UpdateActiveVideoView()
                ResetFullscreenVideoControlsVisibility()
                UpdateVideoPosterCover()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.ShowVideoPoster) OrElse
               e.PropertyName = NameOf(ViewerViewModel.IsVideoOutputConfigured) Then UpdateVideoPosterCover()

            If e.PropertyName = NameOf(ViewerViewModel.CurrentFilmstripIndex) Then
                _filmstripController.ScrollToCurrent()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.FilmstripPosition) OrElse
               e.PropertyName = NameOf(ViewerViewModel.ShowFilmstrip) OrElse
               e.PropertyName = NameOf(ViewerViewModel.FilmstripKeepSelectionCentered) Then
                ApplyFilmstripPlacement()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.IsInfoSidebarVisible) Then
                UpdateInfoSidebarLayoutState()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.ShowsFullscreenInfo) Then
                UpdateFullscreenInfoLayout()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.FullscreenFilmstripPinned) Then
                ApplyFullscreenFilmstripPinned()
            End If

            If e.PropertyName = NameOf(ViewerViewModel.FullscreenRatingBarVisible) Then
                UpdateFullscreenImageBar()
            End If
        End Sub

        ''' <summary>Stellt den Filmstreifen an die eingestellte Seite und rueckt Bildflaeche und
        ''' Videofenster um ihn ein (FilmstripPlacement).</summary>
        Private Sub ApplyFilmstripPlacement()
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            ' Steht der Streifen gerade im Vollbild, bleibt er dort; zurueck an seinen Platz bringt
            ' ihn HideFullscreenFilmstrip, das diesen Aufruf danach selbst macht.
            If _fullscreenFilmstripEdge IsNot Nothing Then Return
            Dim position = vm.FilmstripPosition
            FilmstripPlacement.Apply(Me.FindControl(Of ListBox)("FilmstripListBox"),
                                     Me.FindControl(Of Grid)("FilmstripBottomSlot"),
                                     Me.FindControl(Of Border)("FilmstripSideSlot"),
                                     position, vm.ShowFilmstrip)
            _filmstripController.IsVertical = FilmstripPlacement.IsVertical(position)
            Dim area = Me.FindControl(Of Grid)("ViewerImageArea")
            If area IsNot Nothing Then area.Margin = FilmstripPlacement.ContentInset(position, vm.ShowFilmstrip)
            ApplyVideoLayout()
            _filmstripController.ScrollToCurrent()
        End Sub

        Private Sub NoteFullscreenVideoControlsActivity()
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsFullscreenMode Then
                StopFullscreenVideoControlTimers()
                _fullscreenVideoControlsVisible = True
                UpdateVideoPlaybackBarVisibility()
                Return
            End If

            _fullscreenVideoControlsVisible = True
            UpdateVideoPlaybackBarVisibility()
            _fullscreenVideoControlsHideTimer.Stop()
            If vm.ShowsVideoStage AndAlso vm.IsVideoPlaybackAvailable Then
                _fullscreenVideoControlsHideTimer.Start()
                EnsureFullscreenVideoCursorPolling()
            ElseIf Not vm.ShowsVideoStage Then
                ' Die Bedienleiste fuer Bilder geht nach derselben Ruhezeit wie die des Videos.
                ' Bilder brauchen das Abfragen der Zeigerlage nicht: anders als das native
                ' Videofenster lassen sie die Mausereignisse bei Avalonia ankommen.
                _fullscreenVideoControlsHideTimer.Start()
            End If
        End Sub

        Private Sub ResetFullscreenVideoControlsVisibility()
            StopFullscreenVideoControlTimers()
            Dim vm = GetVm()
            ' Bilder im Vollbild: die Leiste behaelt ihren Zustand, nur die Ruhezeit laeuft neu an.
            ' Hier kommt JEDER Bildwechsel vorbei (ShowsVideoStage wird je Bild gemeldet); stand hier die
            ' Leiste stets wieder auf sichtbar und ohne Ruhezeit, ging sie in der Diashow nie weg.
            If vm IsNot Nothing AndAlso vm.IsFullscreenMode AndAlso Not vm.ShowsVideoStage Then
                If _fullscreenVideoControlsVisible Then _fullscreenVideoControlsHideTimer.Start()
                UpdateVideoPlaybackBarVisibility()
                Return
            End If

            _fullscreenVideoControlsVisible = True
            UpdateVideoPlaybackBarVisibility()

            If vm IsNot Nothing AndAlso vm.IsFullscreenMode AndAlso vm.ShowsVideoStage AndAlso vm.IsVideoPlaybackAvailable Then
                _fullscreenVideoControlsHideTimer.Start()
                EnsureFullscreenVideoCursorPolling()
            End If
        End Sub

        Private Sub OnFullscreenVideoControlsIdle(sender As Object, e As EventArgs)
            _fullscreenVideoControlsHideTimer.Stop()
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsFullscreenMode Then Return
            ' Steht die Maus still auf der Bildleiste, bleibt sie: sonst verschwaende sie unter dem
            ' Zeiger, der gerade einen Knopf treffen will.
            Dim imageBar = Me.FindControl(Of Border)("FullscreenImageBar")
            Dim ratingBar = Me.FindControl(Of Border)("FullscreenRatingBar")
            Dim pointerOnBar = (imageBar IsNot Nothing AndAlso imageBar.IsVisible AndAlso imageBar.IsPointerOver) OrElse
                               (ratingBar IsNot Nothing AndAlso ratingBar.IsVisible AndAlso ratingBar.IsPointerOver)
            If Not vm.ShowsVideoStage AndAlso pointerOnBar Then
                _fullscreenVideoControlsHideTimer.Start()
                Return
            End If

            _fullscreenVideoControlsVisible = False
            UpdateVideoPlaybackBarVisibility()
        End Sub

        Private Sub OnFullscreenVideoCursorPoll(sender As Object, e As EventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsFullscreenMode OrElse Not vm.ShowsVideoStage OrElse Not vm.IsVideoPlaybackAvailable Then
                StopFullscreenVideoControlTimers()
                Return
            End If

            Dim current As PixelPoint
            If Not NativePointerService.TryGetCursorPosition(current) Then Return
            If Not _lastFullscreenCursorPosition.HasValue Then
                _lastFullscreenCursorPosition = current
                Return
            End If

            Dim previous = _lastFullscreenCursorPosition.Value
            If Math.Abs(current.X - previous.X) <= 1 AndAlso Math.Abs(current.Y - previous.Y) <= 1 Then Return
            _lastFullscreenCursorPosition = current
            NoteFullscreenVideoControlsActivity()
        End Sub

        Private Sub EnsureFullscreenVideoCursorPolling()
            If Not _lastFullscreenCursorPosition.HasValue Then
                Dim current As PixelPoint
                If NativePointerService.TryGetCursorPosition(current) Then
                    _lastFullscreenCursorPosition = current
                End If
            End If

            If Not _fullscreenVideoCursorPollTimer.IsEnabled Then
                _fullscreenVideoCursorPollTimer.Start()
            End If
        End Sub

        Private Sub StopFullscreenVideoControlTimers()
            _fullscreenVideoControlsHideTimer.Stop()
            _fullscreenVideoCursorPollTimer.Stop()
            _lastFullscreenCursorPosition = Nothing
        End Sub

        Private Sub UpdateVideoPlaybackBarVisibility()
            Dim vm = GetVm()
            Dim bar = Me.FindControl(Of Border)("VideoPlaybackBar")
            If bar Is Nothing Then Return

            Dim available = vm IsNot Nothing AndAlso vm.ShowsVideoStage AndAlso vm.IsVideoPlaybackAvailable
            Dim visibleInMode = vm Is Nothing OrElse Not vm.IsFullscreenMode OrElse _fullscreenVideoControlsVisible
            bar.IsVisible = available AndAlso visibleInMode
            UpdateFullscreenImageBar()
        End Sub

        ''' Positioniert das einzige VideoOverlay-Grid je nach Vollbild-Status: im Fenstermodus
        ''' auf die Content-Zelle (Grid.Row=1/Column=0) mit demselben 88/0/88/0-Rand wie das
        ''' Bild, im Vollbildmodus über das gesamte Fenster (RowSpan=3/ColumnSpan=2, randlos) -
        ''' rein per Layout, ohne das VideoView selbst je ab- und wieder anzuhängen. Dadurch
        ''' bleibt sein natives Fenster-Handle über Vollbild-Wechsel hinweg unangetastet.
        Private Sub ApplyVideoLayout()
            Dim vm = GetVm()
            Dim overlay = Me.FindControl(Of Grid)("VideoOverlay")
            If overlay Is Nothing Then Return

            If vm IsNot Nothing AndAlso vm.IsFullscreenMode Then
                Grid.SetRow(overlay, 0)
                Grid.SetColumn(overlay, 0)
                Grid.SetRowSpan(overlay, 3)
                ' Mit dem Infopanel im Vollbild nur die erste Spalte, wie die Bildflaeche.
                Grid.SetColumnSpan(overlay, If(vm.ShowsFullscreenInfo, 1, 2))
                overlay.Margin = New Thickness(0)
            Else
                Grid.SetRow(overlay, 1)
                Grid.SetColumn(overlay, 0)
                Grid.SetRowSpan(overlay, 1)
                Grid.SetColumnSpan(overlay, 1)
                ' Derselbe Rand wie die Bildflaeche, dazu der Platz eines Filmstreifens oben oder
                ' an der Seite.
                Dim inset = If(vm Is Nothing, New Thickness(0), FilmstripPlacement.ContentInset(vm.FilmstripPosition, vm.ShowFilmstrip))
                overlay.Margin = New Thickness(88 + inset.Left, inset.Top, 88 + inset.Right, 0)
            End If
        End Sub

        ''' Weist den von ViewerViewModel gehaltenen MediaPlayer dem einzigen VideoOverlay zu
        ''' (bzw. leert es), wenn sich ShowsVideoStage ändert - der Vollbild-Wechsel selbst löst dies
        ''' NICHT mehr aus (siehe ApplyVideoLayout), wodurch das native Fenster-Handle über
        ''' Vollbild-Wechsel und Video-zu-Video-Navigation hinweg bestehen bleibt.
        Private _pendingVideoAttachHandler As EventHandler

        Private Sub UpdateActiveVideoView()
            Dim vm = GetVm()
            Dim videoView = Me.FindControl(Of MpvVideoView)("TheVideoView")
            Dim videoSurface = Me.FindControl(Of MpvVideoSurface)("TheVideoSurface")

            ' Welche der beiden Flächen zeigt, hängt am Ausgabeweg von libmpv: unter macOS holt
            ' die Anwendung das Bild ab, sonst hängt mpv es in eine native Fläche.
            Dim useRenderSurface = MpvPlayer.UsesRenderSurfaceOnThisPlatform
            Dim active As Control = If(useRenderSurface, CType(videoSurface, Control), CType(videoView, Control))
            Dim target = TryCast(active, IMpvVideoTarget)
            If active Is Nothing OrElse target Is Nothing Then Return

            If videoView IsNot Nothing AndAlso useRenderSurface Then videoView.IsVisible = False
            If videoSurface IsNot Nothing AndAlso Not useRenderSurface Then videoSurface.IsVisible = False

            If _pendingVideoAttachHandler IsNot Nothing Then
                RemoveHandler active.LayoutUpdated, _pendingVideoAttachHandler
                _pendingVideoAttachHandler = Nothing
            End If

            Dim isVideoActive = vm IsNot Nothing AndAlso vm.ShowsVideoStage AndAlso vm.IsVideoPlaybackAvailable
            active.IsVisible = isVideoActive AndAlso vm.ShowVideoSurface
            If Not isVideoActive Then
                target.Player = Nothing
                Return
            End If

            AttachVideoPlayer(active, target, vm.VideoMediaPlayer, vm)
        End Sub

        ''' Beide Videoflächen brauchen erst eine reale Größe, bevor der Spieler an sie darf: die
        ''' abholende, weil sie sonst nichts anzufordern hat, und die native aus diesem Grund:
        ''' Das native Fenster-Handle eines MpvVideoView-Controls entsteht erst, sobald für es
        ''' tatsächlich ein Layout-Durchlauf stattgefunden hat (insbesondere direkt nachdem sein
        ''' Container durch einen Sichtbarkeits-Wechsel gerade erst sichtbar wurde). MediaPlayer
        ''' vorher zuzuweisen kann "ins Leere" binden (Ton läuft weiter, kein Bild) oder mpv
        ''' dazu bringen, mangels Ausgabeziel kurz ein eigenes Fenster zu erzeugen. Statt einer
        ''' geschätzten Dispatcher-Verzögerung wird hier direkt auf LayoutUpdated gewartet, bis
        ''' das Control tatsächlich eine reale Größe hat.
        Private Sub AttachVideoPlayer(control As Control, target As IMpvVideoTarget, mediaPlayer As MpvPlayer, vm As ViewerViewModel)
            If control.Bounds.Width > 0 AndAlso control.Bounds.Height > 0 Then
                target.Player = mediaPlayer
                StartPendingVideoAutoplayAfterHostReady(target, mediaPlayer, vm)
                Return
            End If

            Dim handler As EventHandler = Nothing
            handler = Sub(s As Object, e As EventArgs)
                          If control.Bounds.Width <= 0 OrElse control.Bounds.Height <= 0 Then Return
                          RemoveHandler control.LayoutUpdated, handler
                          If Object.ReferenceEquals(_pendingVideoAttachHandler, handler) Then _pendingVideoAttachHandler = Nothing
                          target.Player = mediaPlayer
                          StartPendingVideoAutoplayAfterHostReady(target, mediaPlayer, vm)
                      End Sub
            _pendingVideoAttachHandler = handler
            AddHandler control.LayoutUpdated, handler
        End Sub

        Private _videoPosterCoverWired As Boolean = False

        ''' <summary>Solange das Standbild eines Films steht (ViewerViewModel.ShowVideoPoster),
        ''' muss die native Videoflaeche aus dem Weg: ihr Fenster liegt ueber allem, was Avalonia
        ''' zeichnet, und verdeckte das Standbild.
        '''
        ''' Sie wird VERSCHOBEN, nicht ausgeblendet. Ausgeblendet bekaeme sie keine Groesse mehr, und
        ''' der Spieler wird erst an eine Flaeche mit Groesse gehaengt (AttachVideoPlayer): der Film
        ''' kaeme dann nie ins Laufen, und das Standbild ginge nie weg. Verschoben behaelt sie Groesse
        ''' und Fenster, mpv zeichnet weiter hinein, nur liegt das Fenster links ausserhalb des
        ''' Hauptfensters, und das Fenstersystem schneidet es weg. Um die Breite des Hauptfensters und
        ''' etwas mehr, damit auch eine Flaeche am rechten Rand ganz verschwindet; so bleibt der Wert
        ''' auch bei doppelter Punktdichte weit in dem Bereich, den X11 fuer eine Lage zulaesst.
        '''
        ''' ERST NACH DEM AUFBAU DER BILDAUSGABE (ViewerViewModel.IsVideoOutputConfigured): eine
        ''' Vorsicht, damit mpv seine Ausgabe auf einem Fenster an seinem Platz aufbaut. Bis die
        ''' Ausgabe steht, zeigt die Flaeche einen Augenblick lang das erste Bild des Films; danach
        ''' geht sie fuer das Standbild aus dem Weg. (Das schwarze Bild mit Ton seit dem 2026-11-25
        ''' kam nicht von hier, sondern vom EGL-Kontext, siehe MpvPlayer, gpu-context.)
        '''
        ''' Avalonia setzt das native Fenster nur bei einer Aenderung von Groesse oder Sichtbarkeit
        ''' neu, nicht bei einer Verschiebung; deshalb wird hier ausdruecklich nachgezogen, und bei
        ''' jeder Groessenaenderung der Flaeche noch einmal (das Hauptfenster kann gewachsen sein).
        ''' Der abholende Weg (macOS) braucht nichts davon: dort liegt das Standbild ohnehin darueber.</summary>
        Private Sub UpdateVideoPosterCover()
            Dim videoView = Me.FindControl(Of MpvVideoView)("TheVideoView")
            If videoView Is Nothing Then Return
            If Not _videoPosterCoverWired Then
                _videoPosterCoverWired = True
                AddHandler videoView.SizeChanged, Sub(s, args) UpdateVideoPosterCover()
            End If

            Dim vm = GetVm()
            Dim cover = vm IsNot Nothing AndAlso vm.ShowVideoPoster AndAlso vm.IsVideoOutputConfigured AndAlso
                        Not MpvPlayer.UsesRenderSurfaceOnThisPlatform
            If cover Then
                Dim root = TopLevel.GetTopLevel(videoView)
                Dim rootWidth = If(root IsNot Nothing, root.Bounds.Width, videoView.Bounds.Width)
                videoView.RenderTransform = New Avalonia.Media.TranslateTransform(-(rootWidth + 64), 0)
            ElseIf videoView.RenderTransform Is Nothing Then
                Return
            Else
                videoView.RenderTransform = Nothing
            End If
            videoView.TryUpdateNativeControlPosition()
        End Sub

        Private Async Sub StartPendingVideoAutoplayAfterHostReady(target As IMpvVideoTarget, mediaPlayer As MpvPlayer, vm As ViewerViewModel)
            Try
                Await Task.Delay(180)
                If target Is Nothing OrElse vm Is Nothing Then Return
                If Not Object.ReferenceEquals(target.Player, mediaPlayer) Then Return
                If Not Object.ReferenceEquals(vm.VideoMediaPlayer, mediaPlayer) Then Return
                If Not vm.ShowsVideoStage Then Return
                vm.StartPendingVideoAutoplay()
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("ViewerView.StartPendingVideoAutoplayAfterHostReady", ex)
            End Try
        End Sub

        Public Sub OnVideoViewTapped(sender As Object, e As TappedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse vm.PlayPauseVideoCommand Is Nothing Then Return
            If vm.PlayPauseVideoCommand.CanExecute(Nothing) Then vm.PlayPauseVideoCommand.Execute(Nothing)
        End Sub

        Public Sub OnVideoSeekSliderPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            CommitVideoSeek(sender)
            GetVm()?.EndVideoScrub()
        End Sub

        Public Sub OnVideoSeekSliderPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not e.GetCurrentPoint(TryCast(sender, Control)).Properties.IsLeftButtonPressed Then Return
            ' Ab hier gehoert die Stelle dem Zug: die laufende Wiedergabe schreibt sie nicht mehr,
            ' bis losgelassen wird (ViewerViewModel.BeginVideoScrub).
            GetVm()?.BeginVideoScrub()
            Dispatcher.UIThread.Post(Sub() CommitVideoSeek(sender), DispatcherPriority.Input)
        End Sub

        ''' <summary>Der Fang ging ohne Loslassen verloren (Aufklappfenster, anderes Geraet): der Zug
        ''' ist trotzdem zu Ende, sonst bliebe die Stelle fuer immer stehen. Die zuletzt gezogene
        ''' Stelle geht noch an den Spieler, wie beim Loslassen; sonst zeigte der Regler sie kurz
        ''' und spraenge mit der naechsten Zeitmeldung zurueck.</summary>
        Public Sub OnVideoSeekSliderCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsVideoScrubbing Then Return
            CommitVideoSeek(sender)
            vm.EndVideoScrub()
        End Sub

        ''' <summary>Das Rad verstellt den Regler selbst (RoundSlider); hier geht der neue Wert als
        ''' Sprung an den Spieler. Ohne das aenderte das Rad nur die Anzeige, und die naechste
        ''' Zeitmeldung setzte den Griff zurueck.</summary>
        Public Sub OnVideoSeekSliderWheel(sender As Object, e As PointerWheelEventArgs)
            CommitVideoSeek(sender)
        End Sub

        Private Sub CommitVideoSeek(sender As Object)
            Dim slider = TryCast(sender, RoundSlider)
            Dim vm = GetVm()
            If slider Is Nothing OrElse vm Is Nothing OrElse vm.SeekVideoCommand Is Nothing Then Return
            If vm.SeekVideoCommand.CanExecute(slider.Value) Then vm.SeekVideoCommand.Execute(slider.Value)
        End Sub

        Private Sub UpdateInfoSidebarLayoutState()
            Dim vm = GetVm()
            Dim root = Me.FindControl(Of Grid)("ViewerRootGrid")
            Dim sidebar = Me.FindControl(Of Border)("ViewerInfoSidebarBorder")
            If root Is Nothing Then Return
            ' Im Vollbild gilt der eigene Schalter, nicht der des Fensters.
            If vm IsNot Nothing AndAlso vm.IsFullscreenMode Then
                UpdateFullscreenInfoLayout()
                Return
            End If

            If root.ColumnDefinitions.Count >= 2 Then
                ' 320 wie die InfoSidebarView im XAML; eine schmalere Spalte liesse das Panel je
                ' 10 Pixel ueberstehen, aus dem Fenster und ueber das Bild.
                root.ColumnDefinitions(1).Width = If(vm IsNot Nothing AndAlso vm.IsInfoSidebarVisible, New GridLength(320), New GridLength(0))
            End If

            If sidebar IsNot Nothing Then
                sidebar.IsVisible = vm IsNot Nothing AndAlso vm.IsInfoSidebarVisible
            End If
        End Sub

        ''' <summary>Das Infopanel im Vollbild. Die Bildflaeche (FullscreenViewport) und eine
        ''' Videoflaeche ruecken auf die erste Spalte, das Panel steht in der zweiten ueber die volle
        ''' Hoehe und liegt ueber Kopf- und Fussleiste des Fensters. So misst alles, was an der
        ''' Bildflaeche haengt (Einpassen, Zoom, Verschieben, die Leisten in ihrer Mitte), an der
        ''' kleineren Flaeche und stimmt ohne eigene Rechnung. Ausserhalb des Vollbilds steht alles
        ''' wieder an seinem Platz im Fenster, die Spaltenbreite setzt UpdateInfoSidebarLayoutState.</summary>
        Private Sub UpdateFullscreenInfoLayout()
            Dim vm = GetVm()
            Dim root = Me.FindControl(Of Grid)("ViewerRootGrid")
            Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
            Dim panel = Me.FindControl(Of Control)("ViewerInfoPanel")
            Dim overlay = Me.FindControl(Of Grid)("VideoOverlay")
            If vm Is Nothing OrElse root Is Nothing OrElse viewport Is Nothing OrElse panel Is Nothing Then Return

            If vm.IsFullscreenMode Then
                Dim show = vm.ShowsFullscreenInfo
                Grid.SetColumnSpan(viewport, If(show, 1, 2))
                If overlay IsNot Nothing Then Grid.SetColumnSpan(overlay, If(show, 1, 2))
                If root.ColumnDefinitions.Count >= 2 Then
                    root.ColumnDefinitions(1).Width = If(show, New GridLength(320), New GridLength(0))
                End If
                Grid.SetRow(panel, 0)
                Grid.SetRowSpan(panel, 3)
                panel.ZIndex = 20
                panel.IsVisible = show
            Else
                Grid.SetColumnSpan(viewport, 2)
                Grid.SetRow(panel, 1)
                Grid.SetRowSpan(panel, 1)
                panel.ZIndex = 0
                panel.IsVisible = True
                UpdateInfoSidebarLayoutState()
            End If
        End Sub

        Private Sub ApplyImageFitMode()
            Dim vm = GetVm()
            Dim image = Me.FindControl(Of Image)("MainImage")
            Dim background = Me.FindControl(Of Border)("MainImageBackgroundBorder")
            Dim scrollViewer = Me.FindControl(Of ScrollViewer)("ImageScrollViewer")
            If vm Is Nothing OrElse image Is Nothing OrElse scrollViewer Is Nothing Then Return

            If vm.CurrentImage Is Nothing Then Return

            Dim displayZoom = Math.Max(0.05, vm.ZoomLevel)
            ' Auf ganze Geräte-Pixel runden: Border (Schachbrettmuster) und Image werden sonst mit
            ' fraktionalen Werten unabhängig voneinander gerundet/gesnappt, was am rechten/unteren
            ' Rand einen ~1-2px durchscheinenden Schachbrett-Rand verursachen kann, auch bei
            ' komplett opaken Bildern.
            Dim imageWidth = Math.Round(vm.CurrentImage.Size.Width * displayZoom, MidpointRounding.AwayFromZero)
            Dim imageHeight = Math.Round(vm.CurrentImage.Size.Height * displayZoom, MidpointRounding.AwayFromZero)

            image.Width = imageWidth
            image.Height = imageHeight
            image.MaxWidth = Double.PositiveInfinity
            image.MaxHeight = Double.PositiveInfinity
            ' Die Fokus-Peaking-Ebene genau so gross wie das Bild: sie liegt in derselben Huelle und
            ' muss sich mit ihm decken, auch wenn ihre eigene Aufloesung kleiner ist.
            Dim peaking = Me.FindControl(Of Image)("FocusPeakingImage")
            If peaking IsNot Nothing Then
                peaking.Width = imageWidth
                peaking.Height = imageHeight
                peaking.MaxWidth = Double.PositiveInfinity
                peaking.MaxHeight = Double.PositiveInfinity
            End If
            If background IsNot Nothing Then
                background.Width = Math.Max(0, imageWidth - 2.0)
                background.Height = Math.Max(0, imageHeight - 2.0)
                background.MaxWidth = Double.PositiveInfinity
                background.MaxHeight = Double.PositiveInfinity
            End If
            If vm.IsZoomFitActive Then
                scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                scrollViewer.Offset = New Vector(0, 0)
            Else
                scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
                scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            End If

            If Not CanPanImage(vm, scrollViewer) Then
                _isPanningImage = False
            End If
            PublishNavigator()
        End Sub

        Private Function CanPanImage(vm As ViewerViewModel, scrollViewer As ScrollViewer) As Boolean
            If vm Is Nothing OrElse vm.CurrentImage Is Nothing OrElse scrollViewer Is Nothing Then Return False
            Dim displayZoom = Math.Max(0.05, vm.ZoomLevel)
            Dim imageWidth = vm.CurrentImage.Size.Width * displayZoom
            Dim imageHeight = vm.CurrentImage.Size.Height * displayZoom
            Return imageWidth > scrollViewer.Bounds.Width OrElse imageHeight > scrollViewer.Bounds.Height
        End Function

        Private Function ClampOffset(scrollViewer As ScrollViewer, offset As Vector) As Vector
            Dim maxX = Math.Max(0, scrollViewer.Extent.Width - scrollViewer.Bounds.Width)
            Dim maxY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Bounds.Height)
            Dim clampedX = Math.Max(0, Math.Min(offset.X, maxX))
            Dim clampedY = Math.Max(0, Math.Min(offset.Y, maxY))
            Return New Vector(clampedX, clampedY)
        End Function

        Private Sub ApplyFullscreenImageMode()
            Dim vm = GetVm()
            Dim image = Me.FindControl(Of Image)("FullscreenImage")
            Dim background = Me.FindControl(Of Border)("FullscreenImageBackgroundBorder")
            Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
            ' Das Bild der Vollbildflaeche: im Vergleich das des aktiven Felds (FullscreenImage).
            Dim shown = vm?.FullscreenImage
            If vm Is Nothing OrElse image Is Nothing OrElse viewport Is Nothing OrElse shown Is Nothing Then Return

            Dim vw = viewport.Bounds.Width
            Dim vh = viewport.Bounds.Height
            If vw <= 0 OrElse vh <= 0 Then Return

            Dim iw = shown.Size.Width
            Dim ih = shown.Size.Height

            If _fullscreenZoom > 0 Then
                ' Gezoomt: das Bild steht in seiner gezoomten Groesse in der Mitte, verschoben um
                ' den Versatz; was ueber die Flaeche hinausragt, schneidet ClipToBounds ab.
                image.Stretch = Avalonia.Media.Stretch.Uniform
                image.Width = Math.Round(iw * _fullscreenZoom, MidpointRounding.AwayFromZero)
                image.Height = Math.Round(ih * _fullscreenZoom, MidpointRounding.AwayFromZero)
                image.MaxWidth = Double.PositiveInfinity
                image.MaxHeight = Double.PositiveInfinity
                _fullscreenPan = ClampFullscreenPan(_fullscreenPan, image.Width, image.Height, vw, vh)
            ElseIf iw <= vw AndAlso ih <= vh Then
                image.Stretch = Avalonia.Media.Stretch.None
                image.Width = iw
                image.Height = ih
                image.MaxWidth = Double.PositiveInfinity
                image.MaxHeight = Double.PositiveInfinity
            Else
                ' Auf die tatsächliche Uniform-skalierte Größe setzen statt auf die volle
                ' Viewport-Größe - sonst sizt sich der umgebende Border (Transparenz-Hintergrund/
                ' Schachbrettmuster) auf den vollen Viewport, während das Bild darin per Stretch
                ' kleiner (letterboxed) gerendert wird. Das ließ das Schachbrettmuster auch bei
                ' völlig undurchsichtigen Bildern in den Letterbox-/Pillarbox-Rändern durchscheinen.
                Dim scale = Math.Min(vw / iw, vh / ih)
                image.Stretch = Avalonia.Media.Stretch.Uniform
                image.Width = Math.Round(iw * scale, MidpointRounding.AwayFromZero)
                image.Height = Math.Round(ih * scale, MidpointRounding.AwayFromZero)
                image.MaxWidth = vw
                image.MaxHeight = vh
            End If
            If background IsNot Nothing Then
                background.Width = Math.Max(0, image.Width - 2.0)
                background.Height = Math.Max(0, image.Height - 2.0)
                background.MaxWidth = image.MaxWidth
                background.MaxHeight = image.MaxHeight
                If _fullscreenZoom <= 0 Then _fullscreenPan = New Vector(0, 0)
                background.RenderTransform = New Avalonia.Media.TranslateTransform(_fullscreenPan.X, _fullscreenPan.Y)
            End If
            PublishNavigator()
        End Sub

        ' ── Zoom und Bedienleiste im Vollbild ─────────────────────────────────────
        '
        ' Der Zoom im Vollbild gehoert der Ansicht, nicht dem ViewModel: dessen ZoomLevel bemisst
        ' sich an der Bildflaeche des Fensters, und ein Zoomschritt im Vollbild sprang sonst vom
        ' kleineren Einpassen des Fensters aus. 0 heisst eingepasst. Ein anderes Bild und das
        ' Verlassen des Vollbilds passen wieder ein.

        Private _fullscreenZoom As Double
        ''' <summary>Das Bild, zu dem der Zoom gehoert. Kommt ein anderes, steht es eingepasst.</summary>
        Private _fullscreenZoomPath As String
        Private _fullscreenPan As Vector
        Private _fullscreenPanning As Boolean
        Private _fullscreenPanStart As Point
        Private _fullscreenPanOrigin As Vector
        ''' <summary>Wo der Filmstreifen im Vollbild gerade steht: Nothing (nicht da), "Top" oder
        ''' "Bottom".</summary>
        Private _fullscreenFilmstripEdge As String
        ''' <summary>Der Filmstreifen im Vollbild ist eingeschaltet (Knopf der Bedienleiste oder
        ''' Einstellung FullscreenFilmstripPinned, gemerkt) und bleibt stehen, bis er wieder
        ''' ausgeschaltet wird; ueber den Rand geholt geht er dagegen, sobald die Maus seinen
        ''' Bereich verlaesst.</summary>
        Private ReadOnly Property IsFullscreenFilmstripPinned As Boolean
            Get
                Return If(GetVm()?.FullscreenFilmstripPinned, False)
            End Get
        End Property

        ''' <summary>Zeigt den angehefteten Filmstreifen im Vollbild oder nimmt ihn weg, nach dem
        ''' Betreten des Vollbilds und nach dem Umlegen der Einstellung. Ist der Filmstreifen im
        ''' Fenster ganz aus, bleibt er auch hier weg; erst der Knopf schaltet ihn dort ein.</summary>
        Private Sub ApplyFullscreenFilmstripPinned()
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsFullscreenMode Then Return
            If IsFullscreenFilmstripPinned AndAlso vm.ShowFilmstrip Then
                If _fullscreenFilmstripEdge Is Nothing Then ShowFullscreenFilmstrip(vm.FullscreenFilmstripPosition)
            ElseIf _fullscreenFilmstripEdge IsNot Nothing Then
                HideFullscreenFilmstrip()
            End If
        End Sub
        ''' <summary>Pfeil statt des Zeigers, den das Fenster im Vollbild ausblendet
        ''' (MainWindow.ApplyFullscreenState): gesetzt an der Vollbildflaeche, solange Bedienleiste
        ''' oder Filmstreifen zu sehen sind.</summary>
        Private Shared ReadOnly FullscreenPointerCursor As New Cursor(StandardCursorType.Arrow)
        Private Const FullscreenZoomStep As Double = 1.25
        Private Const FullscreenZoomMax As Double = 8.0
        ''' <summary>So nah am Rand (in Punkten) holt die Maus den Filmstreifen ins Vollbild.</summary>
        Private Const FullscreenEdgeTrigger As Double = 3.0

        Private Shared Function FullscreenFitScale(iw As Double, ih As Double, vw As Double, vh As Double) As Double
            If iw <= 0 OrElse ih <= 0 OrElse vw <= 0 OrElse vh <= 0 Then Return 1.0
            If iw <= vw AndAlso ih <= vh Then Return 1.0
            Return Math.Min(vw / iw, vh / ih)
        End Function

        ''' <summary>Der Versatz darf das Bild nur so weit schieben, dass keine leere Flaeche
        ''' entsteht, wo es groesser als der Bildschirm ist; wo es kleiner ist, bleibt es mittig.</summary>
        Private Shared Function ClampFullscreenPan(pan As Vector, w As Double, h As Double, vw As Double, vh As Double) As Vector
            Dim maxX = Math.Max(0, (w - vw) / 2.0)
            Dim maxY = Math.Max(0, (h - vh) / 2.0)
            Return New Vector(Math.Max(-maxX, Math.Min(maxX, pan.X)), Math.Max(-maxY, Math.Min(maxY, pan.Y)))
        End Function

        ''' <summary>Zoomt das Bild im Vollbild um <paramref name="factor"/>, verankert am Punkt
        ''' <paramref name="anchor"/> der Flaeche (Nothing: die Mitte). Haelt eine laufende Diashow
        ''' an: wer hineinzoomt, will das Bild ansehen und nicht, dass es weiterlaeuft.</summary>
        Private Sub ZoomFullscreen(factor As Double, anchor As Point?)
            Dim vm = GetVm()
            Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
            Dim shown = vm?.FullscreenImage
            If vm Is Nothing OrElse viewport Is Nothing OrElse shown Is Nothing OrElse vm.ShowsVideoStage Then Return
            Dim vw = viewport.Bounds.Width
            Dim vh = viewport.Bounds.Height
            Dim iw = shown.Size.Width
            Dim ih = shown.Size.Height
            Dim fit = FullscreenFitScale(iw, ih, vw, vh)
            Dim current = If(_fullscreenZoom > 0, _fullscreenZoom, fit)
            Dim target = Math.Min(FullscreenZoomMax, current * factor)
            vm.PauseSlideshow()
            If target <= fit * 1.0001 Then
                ResetFullscreenZoom()
                Return
            End If
            ' Der Punkt unter dem Anker bleibt stehen: sein Abstand zur Bildmitte waechst mit dem
            ' Zoom, der Versatz gleicht genau das aus.
            Dim center = New Point(vw / 2.0, vh / 2.0)
            Dim a = If(anchor, center)
            Dim fromCenter = New Vector(a.X - center.X - _fullscreenPan.X, a.Y - center.Y - _fullscreenPan.Y)
            Dim ratio = target / current
            _fullscreenPan = New Vector(a.X - center.X - fromCenter.X * ratio, a.Y - center.Y - fromCenter.Y * ratio)
            _fullscreenZoom = target
            _fullscreenZoomPath = vm.CurrentImagePath
            ApplyFullscreenImageMode()
        End Sub

        Private Sub ResetFullscreenZoom()
            _fullscreenZoom = 0
            _fullscreenPan = New Vector(0, 0)
            _fullscreenPanning = False
            ApplyFullscreenImageMode()
        End Sub

        ''' <summary>Z und der Doppelklick im Vollbild: zwischen 100 Prozent und Einpassen, verankert am
        ''' Punkt <paramref name="anchor"/> der Flaeche (Nothing: die Mitte).</summary>
        Private Sub ToggleFullscreenActualZoom(anchor As Point?)
            If _fullscreenZoom > 0 AndAlso Math.Abs(_fullscreenZoom - 1.0) < 0.0001 Then
                ResetFullscreenZoom()
                Return
            End If
            Dim vm = GetVm()
            Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
            Dim shown = vm?.FullscreenImage
            If vm Is Nothing OrElse viewport Is Nothing OrElse shown Is Nothing Then Return
            Dim fit = FullscreenFitScale(shown.Size.Width, shown.Size.Height,
                                         viewport.Bounds.Width, viewport.Bounds.Height)
            Dim current = If(_fullscreenZoom > 0, _fullscreenZoom, fit)
            If current <= 0 Then Return
            ZoomFullscreen(1.0 / current, anchor)
        End Sub

        ''' <summary>Im Vollbild zoomen dieselben Tasten wie im Fenster, aber den Zoom des Vollbilds;
        ''' das haelt eine laufende Diashow an. Oeffentlich, weil das Fenster die Tasten im Vollbild
        ''' im Tunnel abfaengt (MainWindow.OnWindowKeyDown) und die Ansicht sie dort nie sieht.
        ''' True, wenn die Taste hier eine Bedeutung hatte.</summary>
        Public Function HandleFullscreenZoomKey(key As Key, modifiers As KeyModifiers) As Boolean
            Dim vm = GetVm()
            If vm Is Nothing OrElse Not vm.IsFullscreenMode OrElse vm.ShowsVideoStage Then Return False
            If modifiers <> KeyModifiers.None Then Return False
            Select Case key
                Case Key.Add, Key.OemPlus
                    ZoomFullscreen(FullscreenZoomStep, Nothing)
                Case Key.Subtract, Key.OemMinus
                    ZoomFullscreen(1.0 / FullscreenZoomStep, Nothing)
                Case Key.F
                    ResetFullscreenZoom()
                Case Key.Z
                    ToggleFullscreenActualZoom(Nothing)
                Case Else
                    Return False
            End Select
            Return True
        End Function

        Public Sub OnFullscreenZoomInClick(sender As Object, e As RoutedEventArgs)
            ZoomFullscreen(FullscreenZoomStep, Nothing)
        End Sub

        Public Sub OnFullscreenZoomOutClick(sender As Object, e As RoutedEventArgs)
            ZoomFullscreen(1.0 / FullscreenZoomStep, Nothing)
        End Sub

        Public Sub OnFullscreenZoomFitClick(sender As Object, e As RoutedEventArgs)
            ResetFullscreenZoom()
        End Sub

        Public Sub OnFullscreenExitClick(sender As Object, e As RoutedEventArgs)
            TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)?.ExitFullscreen()
        End Sub

        ''' <summary>Verschieben eines gezoomten Bildes mit gedrueckter linker Taste. Ungezoomt tut
        ''' der Druck nichts; die Bedienleiste und der Filmstreifen liegen darueber und nehmen ihre
        ''' eigenen Klicks.</summary>
        Public Sub OnFullscreenViewportPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If _fullscreenZoom <= 0 Then Return
            Dim viewport = TryCast(sender, Control)
            If viewport Is Nothing OrElse Not e.GetCurrentPoint(viewport).Properties.IsLeftButtonPressed Then Return
            _fullscreenPanning = True
            _fullscreenPanStart = e.GetPosition(viewport)
            _fullscreenPanOrigin = _fullscreenPan
            e.Pointer.Capture(viewport)
            e.Handled = True
        End Sub

        Public Sub OnFullscreenViewportPointerMoved(sender As Object, e As PointerEventArgs)
            If Not _fullscreenPanning Then Return
            Dim viewport = TryCast(sender, Control)
            If viewport Is Nothing Then Return
            Dim p = e.GetPosition(viewport)
            _fullscreenPan = _fullscreenPanOrigin + (p - _fullscreenPanStart)
            ApplyFullscreenImageMode()
        End Sub

        Public Sub OnFullscreenViewportPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If Not _fullscreenPanning Then Return
            _fullscreenPanning = False
            e.Pointer.Capture(Nothing)
        End Sub

        ''' <summary>Die Bedienleiste fuer Bilder im Vollbild: sichtbar nach einer Mausbewegung bis
        ''' zum Leerlauf, auch bei angehaltener Diashow; Leisten und Zeiger gehen dann nach derselben
        ''' Ruhezeit. Steht der Filmstreifen unten, rueckt sie ueber ihn.</summary>
        Private Sub UpdateFullscreenImageBar()
            Dim vm = GetVm()
            Dim bar = Me.FindControl(Of Border)("FullscreenImageBar")
            If bar Is Nothing Then Return
            Dim forImage = vm IsNot Nothing AndAlso vm.IsFullscreenMode AndAlso Not vm.ShowsVideoStage AndAlso vm.FullscreenImage IsNot Nothing
            bar.IsVisible = forImage AndAlso _fullscreenVideoControlsVisible
            bar.Margin = New Thickness(0, 0, 0, If(_fullscreenFilmstripEdge = FilmstripPlacement.PositionBottom, 24 + FilmstripPlacement.TopExtent, 24))
            ' Die Bewertungsleiste oben geht mit der Bedienleiste unten und rueckt unter einen oben
            ' stehenden Filmstreifen.
            Dim ratingBar = Me.FindControl(Of Border)("FullscreenRatingBar")
            If ratingBar IsNot Nothing Then
                ' Nur, wenn sie in den Einstellungen nicht abgeschaltet ist (FullscreenRatingBarVisible).
                ratingBar.IsVisible = bar.IsVisible AndAlso If(GetVm()?.FullscreenRatingBarVisible, True)
                ratingBar.Margin = New Thickness(0, If(_fullscreenFilmstripEdge = FilmstripPlacement.PositionTop, 24 + FilmstripPlacement.TopExtent, 24), 0, 0)
            End If
            Dim toggle = Me.FindControl(Of Button)("FullscreenFilmstripButton")
            If toggle IsNot Nothing Then toggle.Classes.Set("active", _fullscreenFilmstripEdge IsNot Nothing)
            ' Der Zeiger: das Fenster blendet ihn im Vollbild aus. Wo eine Leiste zu bedienen ist,
            ' muss er zu sehen sein; nach der Ruhezeit geht er mit der Leiste.
            ' ZURUECK GEHT ES MIT ClearValue, NICHT MIT Nothing: Cursor wird vererbt, und ein lokal
            ' gesetztes Nothing ueberdeckt den versteckten Zeiger des Fensters, statt ihn wieder
            ' durchzulassen. Mit Nothing blieb der Zeiger in der Diashow sichtbar.
            Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
            If viewport IsNot Nothing Then
                If bar.IsVisible OrElse _fullscreenFilmstripEdge IsNot Nothing Then
                    viewport.Cursor = FullscreenPointerCursor
                Else
                    viewport.ClearValue(InputElement.CursorProperty)
                End If
            End If
        End Sub

        ''' <summary>Der Knopf der Bedienleiste: blendet den Filmstreifen an seiner Seite fuer das
        ''' Vollbild ein, bis er wieder gedrueckt wird. Ist der Filmstreifen in den Einstellungen
        ''' aus, schaltet der Knopf ihn dort ein, sonst bliebe die Liste unsichtbar.</summary>
        Public Sub OnFullscreenFilmstripToggleClick(sender As Object, e As RoutedEventArgs)
            Dim vm = GetVm()
            If vm Is Nothing Then Return
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Dim settings = mainVm?.Settings
            If _fullscreenFilmstripEdge IsNot Nothing Then
                ' Ein nur ueber den Rand geholter Filmstreifen geht einfach; ein angehefteter
                ' nimmt die Einstellung mit zurueck.
                If settings IsNot Nothing AndAlso settings.FullscreenFilmstripPinned Then settings.FullscreenFilmstripPinned = False
                If _fullscreenFilmstripEdge IsNot Nothing Then HideFullscreenFilmstrip()
                Return
            End If
            If Not vm.ShowFilmstrip AndAlso settings IsNot Nothing Then settings.ViewerShowFilmstrip = True
            If settings IsNot Nothing Then settings.FullscreenFilmstripPinned = True
            ' Das Umlegen der Einstellung zeigt ihn meist schon (ApplyFullscreenFilmstripPinned);
            ' zweimal in die Ueberlagerung verschoben werden darf die Liste nicht.
            If _fullscreenFilmstripEdge Is Nothing Then ShowFullscreenFilmstrip(vm.FullscreenFilmstripPosition)
        End Sub

        ''' <summary>Holt den Filmstreifen ins Vollbild, wenn die Maus den oberen oder unteren Rand
        ''' beruehrt, und gibt ihn zurueck, sobald sie seinen Bereich verlaesst.</summary>
        Private Sub UpdateFullscreenFilmstripEdge(e As PointerEventArgs)
            Dim vm = GetVm()
            Dim viewport = Me.FindControl(Of Grid)("FullscreenViewport")
            If vm Is Nothing OrElse viewport Is Nothing Then Return
            If Not vm.IsFullscreenMode OrElse Not vm.ShowFilmstrip OrElse vm.ShowsVideoStage Then
                If _fullscreenFilmstripEdge IsNot Nothing Then HideFullscreenFilmstrip()
                Return
            End If
            ' Ueber den Knopf eingeschaltet bleibt er, bis der Knopf ihn wieder ausschaltet.
            If IsFullscreenFilmstripPinned Then Return
            ' Solange etwas die Maus haelt, ist das ein Zug und kein Griff zum Rand: wer im
            ' Navigator des Infopanels nach unten zieht oder das gezoomte Bild verschiebt, stiess
            ' sonst an den Rand und holte den Filmstreifen herein (Nutzerbefund). Dieses Ereignis
            ' sieht jede Bewegung, auch die schon behandelten eines Zugs.
            If e.Pointer.Captured IsNot Nothing Then Return
            Dim vw = viewport.Bounds.Width
            Dim vh = viewport.Bounds.Height
            If vw <= 0 OrElse vh <= 0 Then Return
            Dim p = e.GetPosition(viewport)
            ' Der Rand, an dem er steht: die eigene Einstellung fuer Vollbild und Diashow.
            Dim side = vm.FullscreenFilmstripPosition
            ' Abstand des Zeigers von diesem Rand.
            Dim distance As Double
            Select Case side
                Case FilmstripPlacement.PositionTop : distance = p.Y
                Case FilmstripPlacement.PositionLeft : distance = p.X
                Case FilmstripPlacement.PositionRight : distance = vw - p.X
                Case Else : distance = vh - p.Y
            End Select
            If _fullscreenFilmstripEdge Is Nothing Then
                If distance <= FullscreenEdgeTrigger Then ShowFullscreenFilmstrip(side)
                Return
            End If
            ' Etwas Spielraum ueber dem Streifen, damit er beim Hinueberfahren nicht flackert.
            If distance > FilmstripPlacement.Extent(_fullscreenFilmstripEdge) + 24 Then HideFullscreenFilmstrip()
        End Sub

        Private Function IsOverFullscreenFilmstrip(e As PointerEventArgs) As Boolean
            If _fullscreenFilmstripEdge Is Nothing Then Return False
            Dim slot = Me.FindControl(Of Border)("FullscreenFilmstripSlot")
            If slot Is Nothing OrElse Not slot.IsVisible Then Return False
            Dim p = e.GetPosition(slot)
            Return p.X >= 0 AndAlso p.Y >= 0 AndAlso p.X <= slot.Bounds.Width AndAlso p.Y <= slot.Bounds.Height
        End Function

        Private Sub ShowFullscreenFilmstrip(edge As String)
            Dim slot = Me.FindControl(Of Border)("FullscreenFilmstripSlot")
            Dim listBox = Me.FindControl(Of ListBox)("FilmstripListBox")
            If slot Is Nothing OrElse listBox Is Nothing Then Return
            FilmstripPlacement.MoveIntoOverlay(listBox, slot, edge)
            slot.IsVisible = True
            _fullscreenFilmstripEdge = edge
            ' Kachelbreite und Abstand folgen jetzt der Seite des Vollbilds.
            Dim vm = GetVm()
            If vm IsNot Nothing Then vm.IsFullscreenFilmstripShown = True
            _filmstripController.IsVertical = FilmstripPlacement.IsVertical(edge)
            _filmstripController.ScrollToCurrent()
            UpdateFullscreenImageBar()
        End Sub

        Private Sub HideFullscreenFilmstrip()
            Dim slot = Me.FindControl(Of Border)("FullscreenFilmstripSlot")
            If slot IsNot Nothing Then slot.IsVisible = False
            _fullscreenFilmstripEdge = Nothing
            Dim vm = GetVm()
            If vm IsNot Nothing Then vm.IsFullscreenFilmstripShown = False
            ' Zurueck an den eingestellten Platz im Fenster.
            ApplyFilmstripPlacement()
            UpdateFullscreenImageBar()
        End Sub

    End Class

End Namespace
