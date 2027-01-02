Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Chrome
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Platform
Imports Avalonia.Threading
Imports Avalonia.VisualTree
Imports FerrumPix.Controls
Imports FerrumPix.Services
Imports FerrumPix.ViewModels
Imports System.Linq

Namespace Views

    Public Class MainWindow
        Inherits Window

        Private Shared ReadOnly HiddenCursor As New Cursor(StandardCursorType.None)
        Private _isRestoringPlacement As Boolean = False
        Private _hasRestoredPlacement As Boolean = False
        ''' Fensterzustand vor dem Wechsel ins Viewer-Vollbild - dorthin geht es beim Verlassen zurueck,
        ''' statt immer auf Normalgroesse zu fallen.
        Private _stateBeforeFullscreen As WindowState = WindowState.Normal
        Private _allowWindowClose As Boolean = False
        Private _closeRequestActive As Boolean = False
        ''' Wann ENTER zuletzt an den Zuschneiderahmen des Betrachters ging, siehe SwallowsCropEnter.
        Private _cropEnterTick As Long
        Private Const CropEnterRepeatMs As Integer = 800
        Private ReadOnly _usesNativeMacWindowChrome As Boolean = OperatingSystem.IsMacOS()
        ' Rundung des Rahmens im normalen Fenster, gemerkt aus MainWindow.axaml beim ersten Wechsel.
        Private _normalFrameCorners As CornerRadius? = Nothing

        ''' <summary>Wer den Tastaturfokus hatte, bevor ein Overlay-Dialog ihn an sich gezogen hat.</summary>
        Private _focusBeforeDialog As Control = Nothing
        Private _dialogOverlay As DialogOverlayView
        Private _printDialogOverlay As PrintDialogOverlayView

        ''' <summary>Fensterweite Dialoge entstehen erst bei ihrem ersten Gebrauch und bleiben
        ''' danach erhalten. So zahlen Start und reine Bildverwaltung weder Standard-, Druck- noch
        ''' Tastaturhilfe-Dialog im XAML-Baum.</summary>
        Private Sub EnsureDialogOverlays(vm As MainWindowViewModel)
            If vm Is Nothing Then Return
            If vm.IsDialogOpen AndAlso _dialogOverlay Is Nothing Then
                _dialogOverlay = New DialogOverlayView With {.DataContext = vm}
                Me.FindControl(Of ContentControl)("DialogOverlayHost").Content = _dialogOverlay
                LocalizationService.ApplyTo(_dialogOverlay)
            End If
            If vm.IsPrintDialogOpen AndAlso _printDialogOverlay Is Nothing Then
                _printDialogOverlay = New PrintDialogOverlayView With {.DataContext = vm}
                Me.FindControl(Of ContentControl)("PrintDialogOverlayHost").Content = _printDialogOverlay
                LocalizationService.ApplyTo(_printDialogOverlay)
            End If
        End Sub

        ''' <summary>Die gebauten Ansichten, eine je ViewModel. Sie bleiben im Baum und werden nur
        ''' noch ein- und ausgeblendet - siehe <see cref="ShowCurrentContent"/>.
        '''
        ''' Der Schluessel ist das ViewModel SELBST und nicht sein Typ: die fuenf ViewModels leben
        ''' die ganze Sitzung und sind je genau einmal da. Waere das eines Tages anders, bekaeme ein
        ''' neues ViewModel so von selbst eine eigene Ansicht, statt still die fremde zu erben.</summary>
        Private ReadOnly _modeViews As New Dictionary(Of Object, Control)

        ''' Baut die Ansicht zu einem ViewModel - dieselbe Zuordnung, die auch das Datentemplate nimmt.
        Private ReadOnly _viewLocator As New ViewLocator()

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            ' Die eigenen Schriften aus dem Ordner Fonts des Datenordners, im Hintergrund; wer
            ' vorher Text zeichnet, wartet den Lauf ab (FontLibraryService.EnsureLoaded).
            Services.FontLibraryService.StartLoading()
            ' Die Kopfdaten der Kameraprofile ebenso im Hintergrund (CameraProfileLibrary).
            Services.CameraProfileLibrary.StartLoading()
            ConfigurePlatformWindowChrome()
            ApplyInitialWindowSize()
            Icon = App.AppIcon
            AddHandler DataContextChanged, AddressOf HandleDataContextChanged
            AddHandler Loaded, Sub(s, e) ApplyLocalization()
            ' Der Waechter ueber dem Anzeigefaden laeuft nur bei eingeschaltetem Diagnoselog und
            ' meldet, wenn der Faden laenger als eine Fuenftelsekunde stillstand - genau das, was
            ' sich beim Rollen als hakende Bildlaufleiste zeigt.
            AddHandler Loaded, Sub(s, e) Services.PerformanceTraceService.StartUiThreadWatchdog()
            AddHandler Opened, Sub(s, e) RestoreWindowPlacement()
            AddHandler Opened, Sub(s, e) EditorViewModel.ReadScreenForPreviewSize()
            AddHandler Opened, Sub(s, e) ShowSetupAssistantOnFirstStart()
            AddHandler Opened, Sub(s, e) ReportFolderStartupNotices()
            ' Erst wenn das Fenster offen ist, gibt es eine Zeichenflaeche, an der ein Farbraum
            ' haengen koennte. Der Aufruf prueft die Einstellung selbst und tut ausserhalb von
            ' macOS nichts.
            AddHandler Opened, Sub(s, e) ApplyWindowColorSpace()
            ' Windows und Linux: das Profil des Bildschirms, auf dem das Fenster steht, fuer die
            ' Fotos in Betrachter und Editor. Folgt dem Fenster ueber Bildschirmgrenzen.
            AddHandler Opened, Sub(s, e) Services.DisplayProfileService.Attach(Me)
            ' Wer in den Einstellungen ein anderes Verfahren waehlt, soll es sofort sehen und nicht
            ' fuer jeden Versuch neu starten muessen.
            AddHandler Services.MacWindowColorSpaceService.MethodChanged, Sub(s, e) ApplyWindowColorSpace()
            AddHandler Closing, AddressOf HandleWindowClosing
            ' Liegt eine geladene Fassung (macOS, Windows-Setup oder -ZIP) bereit, beginnt ihr
            ' Austausch, sobald das Fenster WIRKLICH zu ist: Closed kommt nur, wenn kein Closing
            ' abgebrochen hat, und auf jedem Weg (eigenes X, CMD+Q, ALT+F4, Systemknopf, Beenden aus
            ' Menue, Dock oder Taskleiste). Das Skript wartet danach auf das Ende dieses Prozesses.
            AddHandler Closed, Sub(s, e) SelfUpdateService.LaunchPendingSwap()
            ' Der Zwischenordner der Arbeitsflaeche zum Zusammenfuegen geht mit
            ' (MergeViewModel.ReleaseWorkFolder). Nach ungespeicherten Ergebnissen haben
            ' HandleWindowClosing und OnCloseClick da schon gefragt.
            AddHandler Closed, Sub(s, e) TryCast(DataContext, MainWindowViewModel)?.Merge?.ReleaseWorkFolder()
            AddHandler Closed, Sub(s, e) TryCast(DataContext, MainWindowViewModel)?.Panorama?.ReleaseWorkFolder()
            AddHandler PositionChanged, Sub(s, e) OnWindowPlacementChanged()
            AddHandler SizeChanged, Sub(s, e) OnWindowPlacementChanged()
            ' Eigener Handler statt Anhängen an OnWindowPlacementChanged: das dort steigt bei
            ' maximiert/Vollbild sofort aus (es speichert nur die Normalgröße) - die Leisten
            ' müssten dann ausgerechnet im breitesten Zustand ohne Meldung auskommen.
            AddHandler SizeChanged, Sub(s, e) UpdateToolbarWidth(e.NewSize.Width)
            AddHandler LocalizationService.LanguageChanged, Sub(s, e) ApplyLocalization()
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf OnWindowKeyDown, RoutingStrategies.Tunnel)
            AddHandler PointerPressed, AddressOf OnWindowPointerPressed
            ' Das Anmeldefenster: Zeit ohne Eingabe (MainWindowLock.vb).
            InstallAppLockHooks()
            InstallDeleteKeyHooks()
            InstallEnterKeyHooks()
            InstallEscapeKeyHooks()
            InstallMarkKeyHooks()
            WireWindowChrome()
        End Sub

        ''' <summary>macOS erhaelt den nativen NSWindow-Rahmen mit den roten, gelben und
        ''' gruenen Fensterknoepfen. Der Clientbereich reicht dabei in die vorhandene
        ''' Kopfleiste hinein. Auf Windows und Linux bleiben die in XAML
        ''' gesetzten rahmenlosen, selbst gezeichneten Fensterdekorationen unveraendert.</summary>
        Private Sub ConfigurePlatformWindowChrome()
            If Not _usesNativeMacWindowChrome Then Return

            WindowDecorations = WindowDecorations.Full
            ExtendClientAreaToDecorationsHint = True
            ' Muss zur Hoehe von TopWindowDragArea in MainWindow.axaml passen: der Hinweis
            ' bestimmt, wieviel Platz macOS fuer die Titelleiste freihaelt, und eine Zahl daneben
            ' schiebt entweder den Inhalt unter die Fensterknoepfe oder laesst einen Streifen frei.
            ExtendClientAreaTitleBarHeightHint = 32

            ' Rundung, Rand, Schatten UND das Abschneiden der Fensterecken gehoeren
            ' auf macOS ausschliesslich NSWindow. Der Avalonia-Rahmen darf weder eine
            ' zweite Schnittkante noch eine transparente Compositing-Kante erzeugen.
            Dim frame = Me.FindControl(Of Border)("WindowFrame")
            If frame IsNot Nothing Then
                frame.CornerRadius = New CornerRadius(0)
                frame.ClipToBounds = False
                Background = frame.Background
            End If

            ' Die drei nativen Knoepfe bleiben links frei; auf macOS sitzt das Logo
            ' stattdessen rechts in der vorhandenen Kopfleiste.
            Dim logo = Me.FindControl(Of StackPanel)("WindowLogoPanel")
            If logo IsNot Nothing Then
                Grid.SetColumn(logo, 2)
                logo.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
                logo.Margin = New Thickness(0, 0, 18, 0)
                PlaceUpdateNotice(logo, onRight:=True)
            End If

            ' Der Host hat absichtlich keine IsVisible-Bindung. Die Bindung des inneren
            ' Panels wird erst mit dem DataContext aktiv und wuerde einen fruehen
            ' Plattformwert sonst wieder ueberschreiben.
            Dim customControlsHost = Me.FindControl(Of Border)("CustomWindowControlsHost")
            If customControlsHost IsNot Nothing Then customControlsHost.IsVisible = False

            For Each resizeName As String In {"ResizeTop", "ResizeBottom", "ResizeLeft", "ResizeRight",
                                              "ResizeTopLeft", "ResizeTopRight", "ResizeBottomLeft", "ResizeBottomRight"}
                Dim resizeArea = Me.FindControl(Of Border)(resizeName)
                If resizeArea IsNot Nothing Then resizeArea.IsVisible = False
            Next

            ' Uebergibt Ziehen und Doppelklick der oberen Leiste an macOS. Die
            ' ausdruecklich markierten Fussleisten bleiben beim bestehenden
            ' Avalonia-BeginMoveDrag-Verhalten.
            Dim nativeTitleBar = Me.FindControl(Of Border)("TopWindowDragArea")
            If nativeTitleBar IsNot Nothing Then
                WindowDecorationProperties.SetElementRole(
                    nativeTitleBar, WindowDecorationsElementRole.TitleBar)
            End If
        End Sub

        Private Sub ApplyInitialWindowSize()
            Dim settings = AppSettingsService.Load()
            Width = AppSettingsService.NormalizeWindowDimension(settings.MainWindowWidth, 1536)
            Height = AppSettingsService.NormalizeWindowDimension(settings.MainWindowHeight, 1024)
        End Sub

        ''' <summary>Zeigt die Ansicht zum aktuellen Modus - und BAUT sie nur beim ersten Mal.
        '''
        ''' Vorher hing ein `ContentControl` an `CurrentContent`, und jeder Moduswechsel warf die
        ''' alte Ansicht weg und baute die neue. Gemessen kostete das 300 ms (Galerie) und 630 ms
        ''' (Editor) je Wechsel - und zwar zu etwa zwei Dritteln nicht das Erzeugen, sondern das
        ''' Anwenden der Stile beim Einhaengen in den Baum (345 globale Regeln auf jedes Element).
        ''' Dieselben Ansichten behalten und nur die Sichtbarkeit umzuschalten kostet rund 10 ms.
        '''
        ''' ERST BEIM BETRETEN GEBAUT, nicht auf Vorrat: wer nur Bilder ansieht, soll den Editor
        ''' nicht bezahlen. Das ist dieselbe Entscheidung wie beim Galeriestart, nur eine Ebene
        ''' hoeher.
        '''
        ''' Was dadurch WEGFAELLT, ist das Abhaengen: eine Ansicht bleibt bis zum Programmende im
        ''' Baum. Die Abmeldungen in den Ansichten waren gegen genau das gebaut, was es jetzt nicht
        ''' mehr gibt (eine langlebige VM, die tote Ansichten am PropertyChanged festhaelt); sie
        ''' bleiben stehen und laufen nur nicht mehr. Was bei JEDEM Betreten noetig ist, sagen die
        ''' Ansichten ueber <see cref="IModeView"/>.</summary>
        Private Sub ShowCurrentContent()
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            Dim host = Me.FindControl(Of Panel)("MainContentHost")
            If vm Is Nothing OrElse host Is Nothing Then Return

            Dim content = vm.CurrentContent
            If content Is Nothing Then Return

            Dim view As Control = Nothing
            Dim freshlyBuilt = False
            ' Eine vorbereitete Ansicht (PrepareEditorView) ist eingehaengt, uebersetzt und vermessen;
            ' sie wird nur noch sichtbar geschaltet und betreten wie eine behaltene.
            If _modeViews.TryGetValue(content, view) AndAlso _preparedViews.Remove(view) Then
                view.Opacity = 1
                view.IsHitTestVisible = True
            End If
            If Not _modeViews.TryGetValue(content, view) Then
                view = _viewLocator.Build(content)
                If view Is Nothing Then Return
                view.DataContext = content
                _modeViews(content) = view
                freshlyBuilt = True
            End If

            ' Sichtbarkeit VOR dem Einhaengen setzen, damit eine frisch gebaute Ansicht nicht einen
            ' Wimpernschlag lang neben der alten steht.
            For Each existing In _modeViews.Values
                existing.IsVisible = existing Is view
            Next
            If freshlyBuilt Then host.Children.Add(view)
            ' Das erste Vermessen, Anordnen und Zeichnen der eingeblendeten Ansicht: keine Zeile
            ' unseres Codes, deshalb meldete der Waechter die Stockung beim Wechsel in den Editor
            ' "ohne Messpunkt". Gemessen bis zum ersten Durchlauf nach dem Zeichnen.
            If PerformanceTraceService.IsActive Then
                Dim layoutClock = System.Diagnostics.Stopwatch.StartNew()
                Dim viewName = view.GetType().Name
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    Sub() PerformanceTraceService.Record("Moduswechsel: erstes Bild " & viewName, layoutClock.ElapsedMilliseconds),
                    Avalonia.Threading.DispatcherPriority.Background)
            End If

            If freshlyBuilt Then
                ' Der Uebersetzungsdurchlauf des Fensters lief, bevor es diese Ansicht gab.
                ApplyLocalization()
            Else
                ' Beim ERSTEN Mal erledigt das Anhaengen an den Baum dieselbe Arbeit.
                TryCast(view, IModeView)?.OnModeEntered()
            End If
        End Sub

        ''' <summary>Ansichten, die eingehaengt, aber noch nicht betreten sind (Deckkraft 0, ohne
        ''' Eingaben).</summary>
        Private ReadOnly _preparedViews As New HashSet(Of Control)()

        ''' <summary>Haengt die Editor-Ansicht beim ERSTEN Oeffnen schon ein, waehrend das Bild noch
        ''' dekodiert wird. Das erste Einhaengen kostete gemessen rund 0,7 s auf dem Anzeigefaden
        ''' (Stile, Bindungen ueber Reflexion, erstes Vermessen) und kam bisher NACH dem Decode, also
        ''' obendrauf. Der Decode ist beim Aufruf schon angestossen und laeuft daneben weiter. Eingehaengt wird sie sichtbar, aber mit Deckkraft 0 und ohne Eingaben: so
        ''' vermisst sie sich in echter Groesse, und ihr Loaded rechnet mit den richtigen Massen.
        ''' Unsichtbar (IsVisible False) waere Loaded mit Groesse 0 gelaufen. Der Moduswechsel
        ''' danach schaltet sie nur noch sichtbar (ShowCurrentContent).</summary>
        Private Sub PrepareEditorView(sender As Object, e As EventArgs)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            Dim host = Me.FindControl(Of Panel)("MainContentHost")
            If vm Is Nothing OrElse host Is Nothing OrElse vm.Editor Is Nothing Then Return
            If _modeViews.ContainsKey(vm.Editor) Then Return
            ' Das Ereignis kommt, nachdem der Editor den Decode angestossen hat
            ' (MainWindowViewModel.OpenImageInEditor); ob er schon laeuft, steht im Protokoll.
            DiagnosticLogService.LogAlways("Editor.OpenView", $"Ansicht wird vorbereitet; Arbeitsbild entsteht schon={EditorViewModel.IsDecodingSource}")
            ' MESSPUNKTE: beim ersten Oeffnen stand der Anzeigefaden bis 1,9 s, ohne dass ein
            ' Messpunkt offen war. Hier entsteht die Ansicht des Editors.
            Dim view = PerformanceTraceService.Measure("Editor oeffnen: Ansicht bauen", Function() _viewLocator.Build(vm.Editor))
            If view Is Nothing Then Return
            PerformanceTraceService.Measure("Editor oeffnen: Ansicht einhaengen",
                Sub()
                    view.DataContext = vm.Editor
                    view.Opacity = 0
                    view.IsHitTestVisible = False
                    _modeViews(vm.Editor) = view
                    _preparedViews.Add(view)
                    host.Children.Add(view)
                End Sub)
            ApplyLocalization()
        End Sub

        ''' <summary>Das Oeffnen endete ohne Wechsel in den Editor: die vorbereitete Ansicht wird
        ''' ausgeblendet und ist danach eine behaltene wie nach einem Besuch im Editor.</summary>
        Private Sub ReleasePreparedEditorView(sender As Object, e As EventArgs)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm?.Editor Is Nothing Then Return
            Dim view As Control = Nothing
            If Not _modeViews.TryGetValue(vm.Editor, view) OrElse Not _preparedViews.Remove(view) Then Return
            view.IsVisible = False
            view.Opacity = 1
            view.IsHitTestVisible = True
        End Sub

        ''' <summary>Baut die Ansicht des Einrichtungsassistenten, sobald er erscheint, und nimmt sie
        ''' wieder heraus, wenn er geschlossen wird; sie wird nur einmal je Installation gebraucht und
        ''' soll danach nichts mehr kosten. Uebersetzt wird beim Einhaengen, wie bei den Dialogen.</summary>
        Private Sub UpdateSetupAssistantView(vm As MainWindowViewModel)
            Dim host = Me.FindControl(Of ContentControl)("SetupAssistantHost")
            If host Is Nothing Then Return
            If vm Is Nothing OrElse vm.SetupAssistant Is Nothing Then
                host.Content = Nothing
                Return
            End If
            Dim view As New SetupAssistantView With {.DataContext = vm.SetupAssistant}
            host.Content = view
            LocalizationService.ApplyTo(view)
            ' Den Fokus in den Assistenten holen, auf den letzten Knopf der Fusszeile (Loslegen):
            ' sonst behielt ihn die Ansicht dahinter, und ihre eigenen Tasten wirkten weiter.
            Dispatcher.UIThread.Post(
                Sub()
                    Dim target = view.GetVisualDescendants().OfType(Of Button)().
                        LastOrDefault(Function(b) b.IsEffectivelyVisible AndAlso b.IsEffectivelyEnabled)
                    target?.Focus()
                End Sub, DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Nach dem Oeffnen des Fensters: der Einrichtungsassistent, einmal je Installation
        ''' (AppSettings.SetupAssistantDone). Erst wenn alles steht, damit er nicht vor einem leeren
        ''' Fenster erscheint.</summary>
        Private Sub ShowSetupAssistantOnFirstStart()
            If Not MainWindowViewModel.ShouldShowSetupAssistant() Then Return
            Dispatcher.UIThread.Post(Sub() TryCast(DataContext, MainWindowViewModel)?.ShowSetupAssistant(),
                                     DispatcherPriority.Background)
        End Sub

        ''' <summary>Was beim Start mit den Orten schiefging (AppFolders.PrepareAtStartup), einmal
        ''' nach dem Oeffnen des Fensters. Den Umzug selbst zeigt vorher ein eigenes Fenster
        ''' (DataFolderMoveWindow), das auch seine Fehler meldet. Danach die Frage zum Katalog, wenn ein anderer Rechner ihn hat (CatalogLock).</summary>
        Private Async Sub ReportFolderStartupNotices()
            Try
                Dim vm = TryCast(DataContext, MainWindowViewModel)
                If vm Is Nothing Then Return
                ' Hat das Fenster des Umzugs eine Meldung schon gezeigt, ist sie hier nicht mehr
                ' dabei (AppFolders.TakeMoveNotices).
                For Each notice In Services.AppFolders.TakeStartupNotices()
                    Await vm.ShowMessageAsync(Services.AppFolders.NoticeTitle(notice), Services.AppFolders.NoticeMessage(notice))
                Next
                If Services.CatalogLock.State <> Services.CatalogLockState.HeldElsewhere Then Return
                Dim holder = Services.CatalogLock.Holder
                Dim machine = If(holder?.Machine, "")
                Dim since = If(holder Is Nothing, "", holder.StartedUtc.ToLocalTime().ToString("g", Globalization.CultureInfo.CurrentCulture))
                Dim takeOver = Await vm.ShowConfirmAsync(
                    String.Format(Services.LocalizationService.T("Katalog wird von {0} benutzt"), machine),
                    String.Format(Services.LocalizationService.T("FerrumPix läuft auf {0} mit demselben Katalog, seit {1}. Zwei Rechner dürfen ihn nicht gleichzeitig öffnen. Bis {0} ihn freigibt, arbeitet FerrumPix hier ohne Katalog, und was in dieser Sitzung in den Katalog käme, wird nicht gespeichert. Läuft FerrumPix auf {0} nicht mehr, etwa nach einem Absturz, lässt sich die Sperre übernehmen."), machine, since),
                    Services.LocalizationService.T("Sperre übernehmen"),
                    Services.LocalizationService.T("Ohne Katalog weiter"))
                If takeOver AndAlso Services.CatalogLock.TakeOver() Then
                    Await vm.ShowMessageAsync(Services.LocalizationService.T("Sperre übernommen"),
                                              Services.LocalizationService.T("Der Katalog gehört jetzt diesem Rechner. Bitte FerrumPix neu starten, damit er geöffnet wird."))
                End If
            Catch ex As Exception
                Services.DiagnosticLogService.LogException("MainWindow.FolderStartupNotices", ex)
            End Try
        End Sub

        Private Sub HandleDataContextChanged(sender As Object, e As EventArgs)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm IsNot Nothing Then
                AddHandler vm.PropertyChanged, AddressOf OnVmPropertyChanged
                AddHandler vm.EditorViewWanted, AddressOf PrepareEditorView
                AddHandler vm.EditorViewNotNeeded, AddressOf ReleasePreparedEditorView
                EnsureDialogOverlays(vm)
                ' Im Browser: wohin abgelegte Dateien gehen (MainWindowBrowserFiles.vb).
                InstallBrowserFileHooks()
                ' Gesperrt beim Start: das Anmeldefenster steht, bevor die Ansicht zu sehen ist.
                UpdateLockScreenView(vm)
                ShowCurrentContent()
                ApplyFullscreenState()
                ' Der erste SizeChanged kann vor dem DataContext liegen - dann bliebe die Breite
                ' bis zur ersten Größenänderung unbekannt.
                If Bounds.Width > 0 Then vm.UpdateWindowWidth(Bounds.Width)
            End If
        End Sub

        Private Sub OnVmPropertyChanged(sender As Object, e As System.ComponentModel.PropertyChangedEventArgs)
            If e.PropertyName = NameOf(MainWindowViewModel.Title) Then
                Return
            End If
            If e.PropertyName = NameOf(MainWindowViewModel.WindowButtonLayout) Then
                ApplyWindowButtonsSide()
            ElseIf e.PropertyName = NameOf(MainWindowViewModel.IsFullscreen) Then
                ApplyFullscreenState()
                ' Gesperrt haengt die Fensterleiste daran, ob es sie gibt (MainWindowLock.vb).
                Dim vm = TryCast(sender, MainWindowViewModel)
                If vm IsNot Nothing AndAlso vm.IsAppLocked Then ApplyLockChrome(True)
            ElseIf e.PropertyName = NameOf(MainWindowViewModel.IsDialogOpen) Then
                Dim vm = TryCast(sender, MainWindowViewModel)
                If vm IsNot Nothing AndAlso vm.IsDialogOpen Then
                    EnsureDialogOverlays(vm)
                    _focusBeforeDialog = TryCast(TopLevel.GetTopLevel(Me)?.FocusManager?.GetFocusedElement(), Control)
                    FocusDialog()
                Else
                    RestoreFocusAfterDialog()
                End If
                ApplyLocalization()
            ElseIf e.PropertyName = NameOf(MainWindowViewModel.IsPrintDialogOpen) Then
                EnsureDialogOverlays(TryCast(sender, MainWindowViewModel))
            ElseIf e.PropertyName = NameOf(MainWindowViewModel.SetupAssistant) Then
                UpdateSetupAssistantView(TryCast(sender, MainWindowViewModel))
            ElseIf e.PropertyName = NameOf(MainWindowViewModel.LockScreen) Then
                UpdateLockScreenView(TryCast(sender, MainWindowViewModel))
            ElseIf e.PropertyName = NameOf(MainWindowViewModel.CurrentContent) OrElse
                   e.PropertyName = NameOf(MainWindowViewModel.CurrentMode) Then
                ' OHNE Uebersetzungsdurchlauf: den braucht nur eine FRISCH gebaute Ansicht, und den
                ' ruft ShowCurrentContent dann selbst. Eine behaltene Ansicht traegt ihre Texte
                ' bereits, und der Durchlauf laeuft ueber das ganze Fenster - seit alle Ansichten
                ' darin liegen, waere er bei jedem Wechsel dreimal die Arbeit von vorher.
                ShowCurrentContent()
            End If
        End Sub

        ''' <summary>Setzt den Farbraum der Zeichenflaeche, wenn die Einstellung es verlangt.
        '''
        ''' Nur macOS und nur auf ausdruecklichen Wunsch: der Weg ist experimentell, weil er davon
        ''' abhaengt, welche Art Ebene das Toolkit anlegt (siehe MacWindowColorSpaceService). Ohne
        ''' Geraet mit weitem Farbumfang laesst er sich hier nicht pruefen, deshalb entscheidet der
        ''' Nutzer und nicht wir.
        '''
        ''' WIEDERHOLT, NICHT EINMAL BEIM OEFFNEN. Das Toolkit legt seine Ebene fuer den Zeichenweg
        ''' erst an, wenn wirklich gezeichnet wird (in libAvaloniaNative nachgesehen). Ein Farbraum,
        ''' den wir vorher auf eine leere Ebene legen, geht dabei verloren - der Versuch beim
        ''' Oeffnen kam also moeglicherweise immer zu frueh. Deshalb wird er wiederholt, bis das
        ''' Nachlesen ihn bestaetigt, hoechstens aber fuer wenige Sekunden.</summary>
        Private _colorSpaceTimer As DispatcherTimer
        Private _colorSpaceTries As Integer

        Private Sub ApplyWindowColorSpace()
            If Not OperatingSystem.IsMacOS() Then Return
            Try
                ' Ein laufender Wiederholer gehoert dem alten Verfahren; beim Wechsel faengt die
                ' Zaehlung neu an, sonst laufen zwei Versuche gegeneinander.
                StopColorSpaceTimer()
                If TryApplyWindowColorSpace() Then Return
                _colorSpaceTries = 0
                _colorSpaceTimer = New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(250)}
                AddHandler _colorSpaceTimer.Tick,
                    Sub()
                        _colorSpaceTries += 1
                        ' Zwanzig Versuche in einem Viertelsekundentakt, also fuenf Sekunden. Wer
                        ' bis dahin nicht gezeichnet hat, zeichnet auch spaeter nicht mehr auf einer
                        ' Ebene, die wir vorbereiten koennten.
                        If TryApplyWindowColorSpace() OrElse _colorSpaceTries >= 20 Then StopColorSpaceTimer()
                    End Sub
                _colorSpaceTimer.Start()
            Catch ex As Exception
                Services.DiagnosticLogService.LogException("Farbraum.Fenster", ex)
            End Try
        End Sub

        Private Sub StopColorSpaceTimer()
            If _colorSpaceTimer Is Nothing Then Return
            _colorSpaceTimer.Stop()
            _colorSpaceTimer = Nothing
        End Sub

        Private Function TryApplyWindowColorSpace() As Boolean
            Dim platformHandle = TryGetPlatformHandle()
            If platformHandle Is Nothing Then Return False
            Return Services.MacWindowColorSpaceService.Apply(platformHandle.Handle, platformHandle.HandleDescriptor,
                                                             Services.AppSettingsService.Load().MacWindowColorSpaceMethod)
        End Function

        Private Sub RestoreWindowPlacement()
            If _isRestoringPlacement OrElse _hasRestoredPlacement Then Return
            _isRestoringPlacement = True
            Try
                Dim settings = AppSettingsService.Load()
                Dim width = AppSettingsService.NormalizeWindowDimension(settings.MainWindowWidth, 1536)
                Dim height = AppSettingsService.NormalizeWindowDimension(settings.MainWindowHeight, 1024)
                Dim placement = ResolveWindowPlacement(settings.MainWindowLeft, settings.MainWindowTop, width, height)
                Width = placement.Width
                Height = placement.Height
                Position = placement.Position
                ' Erst Groesse/Position, dann der Zustand: beim spaeteren Wiederherstellen
                ' faellt das Fenster damit auf die zuletzt genutzte Normalgroesse zurueck.
                If settings.MainWindowMaximized Then WindowState = WindowState.Maximized
                UpdateMaximizeGlyph()
            Finally
                _isRestoringPlacement = False
                _hasRestoredPlacement = True
            End Try
            WindowsSnapService.Enable(Me)
        End Sub

        Private Function ResolveWindowPlacement(left As Integer, top As Integer, width As Double, height As Double) As (Width As Double, Height As Double, Position As PixelPoint)
            Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
            If topLevel Is Nothing OrElse topLevel.Screens Is Nothing OrElse topLevel.Screens.All Is Nothing Then
                Return (width, height, Position)
            End If

            Dim screen = FindBestScreenForPlacement(left, top, width, height)
            If screen IsNot Nothing AndAlso IsWindowSizeUsableOnScreen(width, height, screen) Then
                Return (width, height, ClampPositionToScreen(left, top, width, height, screen))
            End If

            screen = topLevel.Screens.Primary
            If screen Is Nothing AndAlso topLevel.Screens.All IsNot Nothing Then
                screen = topLevel.Screens.All.FirstOrDefault()
            End If
            If screen Is Nothing Then Return (width, height, Position)

            Dim fallbackSize = ClampSizeToScreen(width, height, screen)
            Return (fallbackSize.Width, fallbackSize.Height, CenterPositionOnScreen(fallbackSize.Width, fallbackSize.Height, screen))
        End Function

        Private Function FindBestScreenForPlacement(left As Integer, top As Integer, width As Double, height As Double) As Screen
            Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
            If topLevel Is Nothing OrElse topLevel.Screens Is Nothing OrElse topLevel.Screens.All Is Nothing Then Return Nothing
            If left = -1 AndAlso top = -1 Then Return Nothing
            If left < -32000 OrElse top < -32000 OrElse width < 200 OrElse height < 200 Then Return Nothing

            Dim bestScreen As Screen = Nothing
            Dim bestArea = 0
            For Each screen In topLevel.Screens.All
                If screen Is Nothing Then Continue For
                ' Breite und Hoehe sind logische Einheiten, Lage und Arbeitsflaeche echte Pixel:
                ' umgerechnet mit der Skalierung des jeweiligen Bildschirms.
                Dim rect As New PixelRect(left, top, CInt(Math.Max(1, Math.Round(width * ScalingOf(screen)))),
                                          CInt(Math.Max(1, Math.Round(height * ScalingOf(screen)))))
                Dim visibleArea = GetIntersectionArea(rect, screen.WorkingArea)
                If visibleArea > bestArea Then
                    bestArea = visibleArea
                    bestScreen = screen
                End If
            Next
            Return If(bestArea > 0, bestScreen, Nothing)
        End Function

        ' EINHEITEN: Width und Height des Fensters sind logische Einheiten, Position und
        ' Screen.WorkingArea echte Pixel. Ohne Umrechnung war das Fenster bei 200 % Skalierung
        ' doppelt so gross wie gedacht und stand zur Haelfte neben dem Bildschirm; der
        ' Einrichtungsassistent darin liess sich nicht zu Ende bedienen (Nutzerbefund, Windows 11).

        ''' <summary>Pixel je logischer Einheit auf diesem Bildschirm, nie unter 1/4.</summary>
        Private Shared Function ScalingOf(screen As Screen) As Double
            If screen Is Nothing OrElse Double.IsNaN(screen.Scaling) OrElse screen.Scaling < 0.25 Then Return 1.0
            Return screen.Scaling
        End Function

        Private Function IsWindowSizeUsableOnScreen(width As Double, height As Double, screen As Screen) As Boolean
            Return IsWindowSizeUsableInArea(width, height, screen.WorkingArea, ScalingOf(screen))
        End Function

        Private Function ClampSizeToScreen(width As Double, height As Double, screen As Screen) As (Width As Double, Height As Double)
            Return ClampSizeToArea(width, height, screen.WorkingArea, ScalingOf(screen))
        End Function

        Private Function ClampPositionToScreen(left As Integer, top As Integer, width As Double, height As Double, screen As Screen) As PixelPoint
            Return ClampPositionToArea(left, top, width, height, screen.WorkingArea, ScalingOf(screen))
        End Function

        Private Function CenterPositionOnScreen(width As Double, height As Double, screen As Screen) As PixelPoint
            Return CenterPositionInArea(width, height, screen.WorkingArea, ScalingOf(screen))
        End Function

        ' Die Rechnung selbst, ohne Bildschirmobjekt: Avalonias Screen laesst sich ausserhalb des
        ' Toolkits nicht anlegen, und der Pruefstand soll die Umrechnung bei 200 % nachrechnen.
        ' width und height in logischen Einheiten, area und Rueckgabe-Lage in Pixeln.

        Friend Shared Function IsWindowSizeUsableInArea(width As Double, height As Double, area As PixelRect, scaling As Double) As Boolean
            Return width * scaling <= area.Width AndAlso height * scaling <= area.Height
        End Function

        ''' <summary>Die Groesse in logischen Einheiten, begrenzt auf die Arbeitsflaeche.</summary>
        Friend Shared Function ClampSizeToArea(width As Double, height As Double, area As PixelRect, scaling As Double) As (Width As Double, Height As Double)
            Return (Math.Max(200, Math.Min(width, area.Width / scaling)),
                    Math.Max(200, Math.Min(height, area.Height / scaling)))
        End Function

        Friend Shared Function ClampPositionToArea(left As Integer, top As Integer, width As Double, height As Double, area As PixelRect, scaling As Double) As PixelPoint
            Dim maxLeft = area.X + area.Width - CInt(Math.Round(width * scaling))
            Dim maxTop = area.Y + area.Height - CInt(Math.Round(height * scaling))
            Return New PixelPoint(CInt(Math.Max(area.X, Math.Min(left, maxLeft))),
                                  CInt(Math.Max(area.Y, Math.Min(top, maxTop))))
        End Function

        Friend Shared Function CenterPositionInArea(width As Double, height As Double, area As PixelRect, scaling As Double) As PixelPoint
            Dim left = CInt(area.X + Math.Max(0, (area.Width - width * scaling) / 2.0))
            Dim top = CInt(area.Y + Math.Max(0, (area.Height - height * scaling) / 2.0))
            Return New PixelPoint(left, top)
        End Function

        Private Function GetIntersectionArea(a As PixelRect, b As PixelRect) As Integer
            Dim x1 = Math.Max(a.X, b.X)
            Dim y1 = Math.Max(a.Y, b.Y)
            Dim x2 = Math.Min(a.X + a.Width, b.X + b.Width)
            Dim y2 = Math.Min(a.Y + a.Height, b.Y + b.Height)
            If x2 <= x1 OrElse y2 <= y1 Then Return 0
            Return (x2 - x1) * (y2 - y1)
        End Function

        ''' <summary>Meldet die Fensterbreite an die ViewModels, damit die Leisten ihre
        ''' Beschriftungen ausblenden, bevor sie sich gegenseitig überlaufen.</summary>
        Private Sub UpdateToolbarWidth(width As Double)
            TryCast(DataContext, MainWindowViewModel)?.UpdateWindowWidth(width)
        End Sub

        Private Sub OnWindowPlacementChanged()
            If Not _hasRestoredPlacement OrElse _isRestoringPlacement OrElse WindowState <> WindowState.Normal Then Return
            AppSettingsService.SaveMainWindowPlacement(Position.X, Position.Y, Width, Height)
        End Sub

        ''' <summary>Fragt vor dem Schliessen nach dem, was die Ansichten zum Zusammenfuegen (HDR und
        ''' Fokusstapel, Panorama) noch halten: Lauf, Ebenenausgabe, Speichern, ungespeicherte Ergebnisse, Masken. True ohne solches
        ''' oder wenn der Nutzer zustimmt.</summary>
        Private Shared Async Function ConfirmMergeBeforeClosingAsync(vm As MainWindowViewModel) As Task(Of Boolean)
            If vm?.Merge IsNot Nothing AndAlso vm.Merge.NeedsLeaveConfirmation AndAlso Not Await vm.Merge.ConfirmLeaveAsync() Then Return False
            If vm?.Panorama IsNot Nothing AndAlso vm.Panorama.NeedsLeaveConfirmation AndAlso Not Await vm.Panorama.ConfirmLeaveAsync() Then Return False
            Return True
        End Function

        ''' <summary>Alle Rueckfragen vor dem Schliessen, der Reihe nach. Stapel, Import und Verschieben zuerst: ein Nein darf
        ''' nichts gekostet haben, die spaeteren Fragen speichern oder verwerfen schon. True, wenn das
        ''' Fenster zugehen darf.</summary>
        Private Shared Async Function ConfirmClosingAsync(vm As MainWindowViewModel) As Task(Of Boolean)
            If Not Await vm.ConfirmAbandonRunAsync() Then Return False
            If vm.CurrentMode = AppMode.Editor AndAlso
               vm.Editor IsNot Nothing AndAlso vm.Editor.HasUnsavedChanges Then
                If Not Await vm.Editor.ConfirmSaveBeforeLeavingAsync("die Anwendung schließt") Then Return False
            ElseIf vm.CurrentMode = AppMode.Viewer AndAlso vm.Viewer IsNot Nothing Then
                If Not Await vm.Viewer.ConfirmPendingRotationAsync("die Anwendung schließt") Then Return False
            End If
            Return Await ConfirmMergeBeforeClosingAsync(vm)
        End Function

        ''' <summary>Muss vor dem Schliessen etwas gefragt werden (<see cref="ConfirmClosingAsync"/>)? Die Ansichten
        ''' zum Zusammenfuegen zaehlen auch, wenn gerade eine andere davor steht.</summary>
        Private Shared Function NeedsCloseQuestions(vm As MainWindowViewModel) As Boolean
            If vm Is Nothing Then Return False
            Return vm.RunNeedsCloseQuestion OrElse
                (vm.CurrentMode = AppMode.Editor AndAlso vm.Editor IsNot Nothing AndAlso vm.Editor.HasUnsavedChanges) OrElse
                (vm.CurrentMode = AppMode.Viewer AndAlso vm.Viewer IsNot Nothing) OrElse
                (vm.Merge IsNot Nothing AndAlso vm.Merge.NeedsLeaveConfirmation) OrElse
                (vm.Panorama IsNot Nothing AndAlso vm.Panorama.NeedsLeaveConfirmation)
        End Function

        ''' <summary>Laeuft schon ein Schliessen, das auf das Schreiben der Angaben wartet?</summary>
        Private _isFinishingWrites As Boolean

        ''' <summary>Haelt das Schliessen auf, solange Angaben an Bildern noch nicht in ihren Dateien stehen,
        ''' zeigt den Fortschritt und schliesst danach selbst. False: es steht nichts aus, oder das Schliessen
        ''' laesst sich nicht aufhalten (Abmelden); dann ist hier alles geschrieben.
        '''
        ''' BIS ZUM ERSTEN AWAIT OHNE UMWEG: der Rufer liest e.Cancel, sobald sein Ereignis zurueckkehrt.</summary>
        Private Async Function FinishWritesBeforeClosingAsync(vm As MainWindowViewModel, e As WindowClosingEventArgs) As Task(Of Boolean)
            ' Nicht jede Plattform nennt beim eigenen Fensterknopf WindowClosing (OnCloseClick).
            Dim closeReason = CloseReasonOf(e)
            Dim canWait = closeReason = WindowCloseReason.WindowClosing OrElse closeReason = WindowCloseReason.Undefined
            If _isFinishingWrites AndAlso canWait Then
                e.Cancel = True
                Return True
            End If
            If Not CatalogInputQueue.IsBusy AndAlso PendingFileWriters.IsIdle Then Return False
            If Not canWait Then
                CatalogInputQueue.FinishNow()
                Return False
            End If

            e.Cancel = True
            _isFinishingWrites = True
            Dim finished = False
            Dim showProgress As Action(Of Integer, Integer) =
                Sub(done, total)
                    If total > 0 Then Dispatcher.UIThread.Post(Sub() If _isFinishingWrites Then vm?.UpdateBusyOverlay(GalleryViewModel.MarkProgressText(done, total)))
                End Sub
            Dim busyText = Function()
                               Dim progress = CatalogFileBatch.Progress
                               Return If(progress.Total > 0, GalleryViewModel.MarkProgressText(progress.Done, progress.Total),
                                         LocalizationService.T("Wird gespeichert…"))
                           End Function
            AddHandler CatalogFileBatch.ProgressChanged, showProgress
            Try
                Dim writing = FinishWritesAsync()
                If vm Is Nothing Then
                    Await writing
                    finished = True
                Else
                    finished = Await vm.WaitOrQuitAnywayAsync(writing, busyText)
                End If
            Catch
                ' Das Fenster bleibt offen: das naechste Schliessen fragt wieder.
                _allowWindowClose = False
                vm?.NoteCloseFailed()
                Throw
            Finally
                RemoveHandler CatalogFileBatch.ProgressChanged, showProgress
                _isFinishingWrites = False
            End Try
            If finished Then Close() Else QuitAnyway()
            Return True
        End Function

        Private Shared Async Function FinishWritesAsync() As Task
            Await CatalogInputQueue.WhenIdleAsync()
            Await Task.Run(Sub() PendingFileWriters.WaitUntilWritten())
        End Function

        ''' <summary>Der Nutzer beendet, obwohl ein Laufwerk nicht antwortet: nichts wartet mehr auf Dateien.</summary>
        Private _quitsAnyway As Boolean

        Private Sub QuitAnyway()
            DiagnosticLogService.LogAlways("App.Exit", "trotz ausstehender Dateien beendet")
            _quitsAnyway = True
            _allowWindowClose = True
            TerminationSignalService.GuardExit()()
            Close()
        End Sub

        ''' <summary>Das Schliessen, das jetzt folgt, kommt vom Beenden im Programmmenue oder im Dock des Mac.</summary>
        Private _quitRequested As Boolean

        ''' <summary>Der Nutzer beendet die Anwendung ueber das Programmmenue oder das Dock (App.AskBeforeQuitting).
        ''' Avalonia schliesst gleich danach das Fenster und nennt denselben Grund wie bei SIGTERM; nur diese
        ''' Ankuendigung unterscheidet beides.</summary>
        Friend Sub ExpectQuit()
            _quitRequested = True
            Dispatcher.UIThread.Post(
                Sub()
                    _quitRequested = False
                    ' Aus dem Dock laesst sich auch beenden, wenn das Fenster unten liegt: die Frage muss man sehen.
                    If Not IsVisible Then Return
                    If WindowState = WindowState.Minimized Then WindowState = WindowState.Normal
                    Activate()
                End Sub, DispatcherPriority.Send)
        End Sub

        ''' <summary>Der Grund des Schliessens. Beenden von Hand gilt wie das Schliessen des Fensters, das
        ''' Abmelden und SIGTERM bleiben, was sie sind, und fragen nicht.</summary>
        Private Function CloseReasonOf(e As WindowClosingEventArgs) As WindowCloseReason
            If _quitRequested AndAlso e.CloseReason = WindowCloseReason.ApplicationShutdown Then Return WindowCloseReason.WindowClosing
            Return e.CloseReason
        End Function

        Private Async Sub HandleWindowClosing(sender As Object, e As WindowClosingEventArgs)
            Try
                Dim vm = TryCast(DataContext, MainWindowViewModel)
                Dim closeReason = CloseReasonOf(e)

                If _allowWindowClose Then
                    If Not _quitsAnyway AndAlso Await FinishWritesBeforeClosingAsync(vm, e) Then Return
                    vm?.Viewer?.ShutdownVideo()
                    ' Szene-/Zoom-Worker stilllegen: eine ausstehende Fortsetzung griff sonst waehrend
                    ' des Fenster-Teardowns auf die bereits disposte Anzeige zu (Absturz beim Beenden).
                    vm?.Editor?.ShutdownSceneWork()
                    ' Der regelmaessige Index startet nach dem Schliessen keinen Lauf mehr.
                    vm?.CatalogIndex?.StopRepeat()
                    ' Das schliessende Fenster nimmt keine Hinweise mehr an: legt das Schreiben
                    ' unten eine Sicherung an, bliebe ihr Vermerk sonst nicht fuer den naechsten Start.
                    SetAsideFileNotices.SetListener(Nothing)
                    If WindowState = WindowState.Normal Then
                        AppSettingsService.SaveMainWindowPlacement(Position.X, Position.Y, Width, Height)
                    End If
                    SaveWindowStateOnExit()
                    ' Einstellungen werden entprellt geschrieben; beim Schließen darf nichts ausstehen.
                    AppSettingsService.Flush()
                    ' Ebenso die Suchlisten: sie gehen im Hintergrund hinaus (GalleryViewModel.SaveSearches).
                    vm?.Gallery?.FlushSearchListSaves()
                    ' Und fuer Stichwoerter und Bewertungen, die noch in die Bilddateien sollen.
                    If Not _quitsAnyway Then PendingFileWriters.FlushOnExit()
                    ' Dasselbe fuer die gesammelten Messungen des Diagnoseprotokolls: sie gehen nur
                    ' alle zwei Sekunden hinaus, der letzte Schritt vor dem Beenden fehlte sonst.
                    PerformanceTraceService.Flush()
                    Return
                End If

                ' Gesperrt keine Rueckfrage: sie nennt das Bild. Das Schliessen unterbleibt, das
                ' Anmeldefenster sagt warum (MainWindowLock.RefuseCloseWhileLocked).
                If closeReason = WindowCloseReason.WindowClosing AndAlso RefuseCloseWhileLocked(vm) Then
                    e.Cancel = True
                    Return
                End If

                ' Gefragt wird nur beim Schliessen von Hand. Wartet ein Lauf selbst auf eine Antwort, steht
                ' sein Dialog danach wieder da. Ein zweites Schliessen unter den offenen Fragen tut nichts.
                '
                ' Das Video erst abräumen, wenn feststeht, dass wirklich geschlossen wird: bricht der Nutzer
                ' die Nachfrage nach ungespeicherten Änderungen ab, bleibt die App offen - dann darf der Player
                ' nicht schon tot sein.
                If closeReason = WindowCloseReason.WindowClosing AndAlso (_closeRequestActive OrElse NeedsCloseQuestions(vm)) Then
                    e.Cancel = True
                    If _closeRequestActive Then Return
                    _closeRequestActive = True
                    Try
                        If Await vm.AskOverOpenDialogAsync(Function() ConfirmClosingAsync(vm), setAsideOpenDialog:=vm.RunNeedsCloseQuestion) Then
                            If Await vm.FinishMovesBeforeClosingAsync() Then
                                _allowWindowClose = True
                                Close()
                            Else
                                QuitAnyway()
                            End If
                        End If
                    Finally
                        _closeRequestActive = False
                    End Try
                    Return
                End If

                If Await FinishWritesBeforeClosingAsync(vm, e) Then Return
                vm?.Viewer?.ShutdownVideo()
                vm?.Editor?.ShutdownSceneWork()
                vm?.CatalogIndex?.StopRepeat()
                SetAsideFileNotices.SetListener(Nothing)
                If WindowState = WindowState.Normal Then
                    AppSettingsService.SaveMainWindowPlacement(Position.X, Position.Y, Width, Height)
                End If
                SaveWindowStateOnExit()
                AppSettingsService.Flush()
                vm?.Gallery?.FlushSearchListSaves()
                PendingFileWriters.FlushOnExit()
                PerformanceTraceService.Flush()
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindow.HandleWindowClosing", ex)
            End Try
        End Sub

        ''' <summary>Beide Baeume, und zwar in dieser Reihenfolge.
        '''
        ''' Der LOGISCHE Baum erreicht, was im XAML steht. Alles, was aus einem DataTemplate kommt -
        ''' die Koepfe und Hilfstexte der Anpassungspanels, Listenzeilen, Menue- und Flyout-Inhalte -
        ''' haengt dort NICHT drin und blieb deshalb in der Ausgangssprache stehen, obwohl die
        ''' Uebersetzung langst vorhanden war. Der SICHTbaum erreicht genau diese Stellen, sobald sie
        ''' materialisiert sind.
        '''
        ''' Zweimal zu laufen ist unschaedlich: jeder Knoten merkt sich seinen Ursprungstext, die
        ''' zweite Uebersetzung geht also wieder von der Quelle aus und nicht vom Ergebnis.</summary>
        Private Sub ApplyLocalization()
            Dispatcher.UIThread.Post(
                Sub()
                    ' Messpunkt: das Uebersetzen laeuft ueber das GANZE Fenster samt Galerie, auch wenn
                    ' nur eine neue Ansicht dazukam (Verdacht beim ersten Oeffnen des Editors).
                    PerformanceTraceService.Measure("Fenster: Uebersetzung anwenden",
                        Sub()
                            PlatformShortcutService.RestoreMacPresentation(Me)
                            LocalizationService.ApplyTo(Me)
                            LocalizationService.ApplyToVisualTree(Me)
                            PlatformShortcutService.ApplyMacPresentation(Me)
                        End Sub)
                End Sub,
                DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Gibt den Tastaturfokus nach dem Schließen eines Overlay-Dialogs an die Ansicht
        ''' zurück. Ohne das bleibt er beim verschwundenen Dialog hängen: Galerie/Viewer/Editor sehen
        ''' danach KEINE Tastendrücke mehr (ihre Kürzel hängen am KeyDown der jeweiligen View), und erst
        ''' ein Klick auf ein Bild belebt sie wieder — genau das Muster „zweiter Shortcut tot"
        '''. Die Fensterkürzel (Strg+C/V, Strg+1–5) liefen weiter, weil die
        ''' im Tunnel des Fensters hängen — deshalb wirkte es so willkürlich.</summary>
        Private Sub RestoreFocusAfterDialog()
            Dim restore = Sub()
                Dim vm = TryCast(DataContext, MainWindowViewModel)
                If vm Is Nothing OrElse vm.IsDialogOpen Then Return

                ' Bevorzugt das Element von vorher (z. B. die angeklickte Kachel) - aber nur, wenn es
                ' noch im Baum hängt: Stapelaktionen bauen die Galerie-Liste komplett neu auf.
                If _focusBeforeDialog IsNot Nothing AndAlso
                   _focusBeforeDialog.IsAttachedToVisualTree AndAlso
                   _focusBeforeDialog.IsEffectivelyVisible AndAlso
                   _focusBeforeDialog.Focus() Then
                    _focusBeforeDialog = Nothing
                    Return
                End If

                _focusBeforeDialog = Nothing
                ' Fallback: die aktive View selbst - GalleryView/ViewerView/EditorView sind Focusable
                ' und tragen die Tastenkürzel an ihrem Wurzelelement. Seit die Ansichten behalten
                ' werden, liegen MEHRERE im Halter; gemeint ist die sichtbare.
                Dim host = Me.FindControl(Of Panel)("MainContentHost")
                Dim view = host?.Children.OfType(Of Control)().FirstOrDefault(Function(c) c.IsVisible)
                If view IsNot Nothing AndAlso view.Focusable Then view.Focus()
            End Sub

            ' Wie beim Öffnen doppelt geplant: der schließende Dialog (und ein evtl. beteiligtes Popup)
            ' schiebt den Fokus selbst noch einmal, nachdem IsDialogOpen gemeldet wurde.
            Dispatcher.UIThread.Post(restore, DispatcherPriority.Loaded)
            Dispatcher.UIThread.Post(restore, DispatcherPriority.Background)
        End Sub

        Private Sub FocusDialog()
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm Is Nothing OrElse Not vm.IsDialogOpen Then Return

            Dim applyFocus = Sub()
                Dim overlay = _dialogOverlay
                Dim input = overlay?.FindControl(Of TextBox)("DialogInputBox")
                ' "BatchResizeWidthTextBox" liegt in der eigenen NameScope von BatchResizeDialogView -
                ' FindControl auf dem Overlay findet es nicht, deshalb über die UserControl selbst fokussieren.
                Dim batchResizeView = overlay?.FindControl(Of BatchResizeDialogView)("BatchResizeDialog")
                ' Der Ortsdialog hat genau EIN Feld, und wer ihn oeffnet, will tippen oder einfuegen.
                Dim setPlaceView = overlay?.FindControl(Of SetPlaceDialogView)("SetPlaceDialog")
                Dim gpxTrackView = overlay?.FindControl(Of GpxTrackDialogView)("GpxTrackDialog")
                Dim descriptionTitle = overlay?.FindControl(Of TextBox)("DescriptionTitleBox")
                ' Speichern unter fuehrt den Namen im Block Dateiname (wie beim Exportieren); wer den
                ' Dialog oeffnet, will meist gleich den Namen tippen.
                Dim namePattern = overlay?.FindControl(Of TextBox)("TargetNamePatternTextBox")
                If input IsNot Nothing AndAlso vm.DialogShowsInput Then
                    input.Focus()
                    input.SelectAll()
                ElseIf namePattern IsNot Nothing AndAlso vm.DialogFocusesNamePattern Then
                    namePattern.Focus()
                    namePattern.SelectAll()
                ElseIf batchResizeView IsNot Nothing AndAlso vm.DialogShowsBatchResize Then
                    batchResizeView.FocusWidthField()
                ElseIf setPlaceView IsNot Nothing AndAlso vm.DialogShowsSetPlace Then
                    setPlaceView.FocusQueryField()
                ElseIf gpxTrackView IsNot Nothing AndAlso vm.DialogShowsGpxTrack Then
                    gpxTrackView.FocusOffsetField()
                ElseIf descriptionTitle IsNot Nothing AndAlso vm.DialogShowsImageDescription Then
                    descriptionTitle.Focus()
                    descriptionTitle.SelectAll()
                Else
                    ReleaseFocusForDialog()
                End If
            End Sub

            ' Doppelt geplant (Loaded + Background), da ein aus dem Kontextmenü geöffneter Dialog
            ' sonst gegen den Fokus-Rückgabe-Mechanismus des schließenden Popups verlieren kann.
            Avalonia.Threading.Dispatcher.UIThread.Post(applyFocus, Avalonia.Threading.DispatcherPriority.Loaded)
            Avalonia.Threading.Dispatcher.UIThread.Post(applyFocus, Avalonia.Threading.DispatcherPriority.Background)
        End Sub

        ''' <summary>Ein Dialog ohne eigenes Feld geht nicht mit dem Fokus auf einem Knopf auf. Er laege
        ''' sonst noch auf dem Knopf der Ansicht dahinter oder, wenn ein Dialog den anderen verdraengt,
        ''' auf dessen Abbrechen: beide benutzen denselben Knopf, und RETURN braeche dann ab. Auch ein Textfeld
        ''' dahinter behaelt ihn nicht, sonst tippte man unter dem Dialog weiter. Das Fenster
        ''' selbst nimmt keinen Fokus an, deshalb hat ihn danach niemand. Was der Dialog inzwischen
        ''' selbst angewaehlt hat, bleibt.</summary>
        Private Sub ReleaseFocusForDialog()
            Dim manager = TopLevel.GetTopLevel(Me)?.FocusManager
            Dim focused = manager?.GetFocusedElement()
            If TypeOf focused Is TextBox Then
                If Not IsInDialog(focused) Then manager.Focus(Nothing)
                Return
            End If
            If TypeOf focused IsNot Button Then Return
            If focused IsNot _focusBeforeDialog AndAlso IsDialogButton(focused) Then Return
            manager.Focus(Nothing)
        End Sub

        Private Sub WireWindowChrome()
            If Not _usesNativeMacWindowChrome Then
                WireBtn("MinimizeButton", AddressOf OnMinimizeClick)
                WireBtn("MaximizeButton", AddressOf OnMaximizeClick)
                WireBtn("CloseButton", AddressOf OnCloseClick)

                WireResizeBorder("ResizeTop", WindowEdge.North)
                WireResizeBorder("ResizeBottom", WindowEdge.South)
                WireResizeBorder("ResizeLeft", WindowEdge.West)
                WireResizeBorder("ResizeRight", WindowEdge.East)
                WireResizeBorder("ResizeTopLeft", WindowEdge.NorthWest)
                WireResizeBorder("ResizeTopRight", WindowEdge.NorthEast)
                WireResizeBorder("ResizeBottomLeft", WindowEdge.SouthWest)
                WireResizeBorder("ResizeBottomRight", WindowEdge.SouthEast)
            End If

            Dim titleBar = Me.FindControl(Of Grid)("TitleBar")
            If titleBar IsNot Nothing Then
                AddHandler titleBar.PointerPressed, AddressOf TitleBarPointerPressed
                ' Der Fensterzug beginnt erst nach ein paar Punkten Weg (siehe PendingMoveDrag).
                ' Bewegung und Loslassen auch dann, wenn ein Steuerelement sie schon behandelt hat.
                titleBar.AddHandler(InputElement.PointerMovedEvent, AddressOf TitleBarPointerMoved,
                                    Avalonia.Interactivity.RoutingStrategies.Tunnel Or Avalonia.Interactivity.RoutingStrategies.Bubble,
                                    handledEventsToo:=True)
                titleBar.AddHandler(InputElement.PointerReleasedEvent, AddressOf TitleBarPointerReleased,
                                    Avalonia.Interactivity.RoutingStrategies.Tunnel Or Avalonia.Interactivity.RoutingStrategies.Bubble,
                                    handledEventsToo:=True)
            End If

            ' DER EINRICHTUNGSASSISTENT liegt neben der Leiste, nicht in ihr, und deckt das ganze
            ' Fenster ab. Damit das Fenster auch dann mit der Maus zu greifen ist, gilt dort derselbe
            ' Zug: am abgedunkelten Rand und an freien Stellen der Karte (Klasse window-drag in
            ' SetupAssistantView). Stand das Fenster halb neben dem Bildschirm, liess es sich sonst
            ' weder verschieben noch der Assistent beenden (Nutzerbefund, Windows 11).
            Dim setupHost = Me.FindControl(Of ContentControl)("SetupAssistantHost")
            If setupHost IsNot Nothing Then
                AddHandler setupHost.PointerPressed, AddressOf TitleBarPointerPressed
                setupHost.AddHandler(InputElement.PointerMovedEvent, AddressOf TitleBarPointerMoved,
                                     Avalonia.Interactivity.RoutingStrategies.Tunnel Or Avalonia.Interactivity.RoutingStrategies.Bubble,
                                     handledEventsToo:=True)
                setupHost.AddHandler(InputElement.PointerReleasedEvent, AddressOf TitleBarPointerReleased,
                                     Avalonia.Interactivity.RoutingStrategies.Tunnel Or Avalonia.Interactivity.RoutingStrategies.Bubble,
                                     handledEventsToo:=True)
            End If

            ApplyWindowButtonsSide()
        End Sub

        ''' <summary>Setzt die Fensterknoepfe auf die eingestellte Seite - rechts wie ausgeliefert
        ''' oder links, wenn die Einstellung oder der Arbeitsplatz es so will (siehe
        ''' WindowButtonSideService).
        '''
        ''' Drei Dinge wechseln gemeinsam, sonst stimmt das Bild nicht:
        ''' die AUSRICHTUNG des Knopfblocks samt seinem Rand zur Fensterkante, die REIHENFOLGE der
        ''' Knoepfe (auch sie kommt vom Arbeitsplatz) und das LOGO, das auf die frei gewordene Seite
        ''' rueckt. Genau derselbe Handgriff wie fuer den nativen Rahmen auf macOS.
        '''
        ''' Nichts zu tun auf macOS: dort zeichnet das Betriebssystem die Knoepfe, unsere sind
        ''' ausgeblendet.</summary>
        Private Sub ApplyWindowButtonsSide()
            If _usesNativeMacWindowChrome Then Return

            Dim host = Me.FindControl(Of Border)("CustomWindowControlsHost")
            Dim panel = Me.FindControl(Of StackPanel)("CustomWindowControls")
            Dim logo = Me.FindControl(Of StackPanel)("WindowLogoPanel")
            If host Is Nothing OrElse panel Is Nothing Then Return

            ' Im Browser gibt es nichts zu minimieren, zu maximieren oder zu schliessen: das Fenster
            ' fuellt den Tab, und der gehoert dem Browser.
            If BrowserBridge.IsActive Then
                host.IsVisible = False
                Return
            End If

            ' Beim Bauen des Fensters gibt es noch kein ViewModel - dann direkt ueber die
            ' Einstellung, es ist dieselbe Quelle.
            Dim layout = TryCast(DataContext, MainWindowViewModel)?.WindowButtonLayout
            If layout Is Nothing Then layout = WindowButtonSideService.Resolve(AppSettingsService.Load().WindowButtonsSide)
            Dim left = layout.OnLeft

            host.HorizontalAlignment = If(left, Avalonia.Layout.HorizontalAlignment.Left,
                                                Avalonia.Layout.HorizontalAlignment.Right)
            ' Derselbe Abstand zur Fensterkante, nur gespiegelt. Die 4 oben halten die 24 hohen
            ' Knoepfe in der Mitte der 32 hohen Leiste - siehe TopWindowDragArea.
            host.Margin = If(left, New Thickness(8, 4, 0, 0), New Thickness(0, 4, 8, 0))

            ' Die Knoepfe neu einhaengen statt sie zu tauschen: der Block ist drei Kinder gross,
            ' und eine Reihenfolge zu beschreiben ist weniger fehleranfaellig, als sie zu sortieren.
            ' Die Rollennamen sind so gewaehlt, dass Name plus "Button" der Name im Markup ist.
            Dim buttons = layout.Order.
                Select(Function(role) Me.FindControl(Of Button)(role & "Button")).
                Where(Function(b) b IsNot Nothing).ToList()
            If buttons.Count = panel.Children.Count Then
                panel.Children.Clear()
                For Each b In buttons
                    panel.Children.Add(b)
                Next
            End If

            ' Das Logo weicht den Knoepfen aus. Links stehende Knoepfe schoeben es sonst vor sich her.
            If logo IsNot Nothing Then
                Grid.SetColumn(logo, If(left, 2, 0))
                logo.HorizontalAlignment = If(left, Avalonia.Layout.HorizontalAlignment.Right,
                                                    Avalonia.Layout.HorizontalAlignment.Left)
                logo.Margin = If(left, New Thickness(0, 0, 16, 0), New Thickness(16, 0, 0, 0))
                PlaceUpdateNotice(logo, onRight:=left)
            End If
        End Sub

        ''' <summary>Der Aktualisierungshinweis steht immer auf der Seite des Logos, die zur
        ''' Fenstermitte zeigt: links vom Logo, wenn es rechts sitzt, sonst rechts davon. Ohne das
        ''' Umhaengen stuende er rechts aussen an der Fensterkante und das Logo daneben.</summary>
        Private Sub PlaceUpdateNotice(logo As StackPanel, onRight As Boolean)
            Dim notice = Me.FindControl(Of Button)("UpdateNoticeButton")
            If notice Is Nothing OrElse Not logo.Children.Contains(notice) Then Return
            logo.Children.Remove(notice)
            If onRight Then
                logo.Children.Insert(0, notice)
            Else
                logo.Children.Add(notice)
            End If
        End Sub

        Private Sub WireBtn(name As String, handler As EventHandler(Of RoutedEventArgs))
            Dim btn = Me.FindControl(Of Button)(name)
            If btn IsNot Nothing Then AddHandler btn.Click, handler
        End Sub

        Private Sub WireResizeBorder(name As String, edge As WindowEdge)
            Dim border = Me.FindControl(Of Border)(name)
            If border Is Nothing Then Return
            AddHandler border.PointerPressed, Sub(s, e)
                If BrowserBridge.IsActive Then Return
                If WindowState = WindowState.Maximized Then Return
                If e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                    BeginResizeDrag(edge, e)
                    e.Handled = True
                End If
            End Sub
        End Sub

        ''' <summary>Fenster verschieben: NUR aus Kopf- und Fusszeile heraus. Der Handler haengt am
        ''' Wurzel-Grid "TitleBar", das die GANZE Fensterflaeche umfasst - ohne die Pruefung unten
        ''' liesse sich das Fenster an beliebiger Stelle im Inhalt greifen.
        ''' Ziehbereiche werden deshalb ausdruecklich mit der Style-Klasse "window-drag" markiert
        ''' (Kopfleiste in dieser Datei, die Fusszeilen in Galerie/Betrachter/Editor). Bedienelemente
        ''' darin bleiben bedienbar: die Suche nach oben bricht an Knoepfen, Eingabefeldern,
        ''' Schiebereglern und Listen ab, bevor sie den Ziehbereich erreicht.</summary>
        Private Sub TitleBarPointerPressed(sender As Object, e As PointerPressedEventArgs)
            ' Im Browser weder verschieben noch per Doppelklick umschalten: das Fenster fuellt den Tab.
            If BrowserBridge.IsActive Then Return
            If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then Return
            Dim source = TryCast(e.Source, Control)
            Dim inTopBar = IsInTopWindowDragArea(source)
            If _usesNativeMacWindowChrome AndAlso inTopBar Then Return
            If Not IsInWindowDragArea(source) Then Return

            ' DOPPELKLICK AUF DIE OBERE FENSTERLEISTE schaltet zwischen maximiert und
            ' Normalgroesse - dieselbe Geste wie bei den Fenstern des Systems, mit derselben
            ' Wirkung wie der Maximieren-Knopf rechts in der Leiste. Nur dort und nicht in den
            ' Fusszeilen: die sind zwar ebenfalls Ziehbereiche, tragen aber Bedienelemente, und
            ' ein danebengegangener Doppelklick soll nicht das Fenster umschalten.
            ' Die Pruefung steht VOR BeginMoveDrag, sonst begaenne der zweite Klick nur eine
            ' weitere Fensterbewegung. Der Klickzaehler kommt aus Avalonias Zeigergeraet und
            ' zaehlt allein nach Zeit und Abstand - der Zug des ersten Klicks setzt ihn nicht
            ' zurueck. Wie bei Avalonias eigener Doppelklick-Erkennung zaehlt jeder zweite Klick,
            ' damit vier Klicks zweimal umschalten statt gar nicht.
            ' Ebenso im Einrichtungsassistenten: maximiert passt das Fenster sicher auf den
            ' Bildschirm, auch wenn es zuvor halb daneben stand.
            If (inTopBar OrElse IsInSetupAssistant(source)) AndAlso e.ClickCount > 0 AndAlso e.ClickCount Mod 2 = 0 Then
                ToggleMaximized()
                e.Handled = True
                Return
            End If

            ' ERST NACH EIN PAAR PUNKTEN WEG, nicht beim Druecken. Unter X11 uebernimmt der
            ' Fenstermanager mit BeginMoveDrag den Zeiger, auch bei einem blossen Klick ohne
            ' Bewegung - und gibt ihn so spaet zurueck, dass auch der naechste Klick verloren geht.
            ' In der Fusszeile der Galerie liegt das dicht neben kleinen Knoepfen: wer knapp daneben
            ' oder auf einen gerade GESPERRTEN Knopf druckte (ein gesperrter Knopf ist nicht
            ' treffbar, der Druck landet auf der Leiste), verlor damit den Klick und oft den
            ' naechsten dazu (Nutzerbefund: Sterne, Herz, Exportieren, Alle an/abwaehlen).
            ' BeginMoveDrag nimmt unter X11 die AKTUELLE Zeigerposition und braucht den Druck nur, um
            ' den eigenen Griff zu loesen (Avalonia.X11 12.1.3, X11Window.BeginMoveResize); unter
            ' Windows und macOS laeuft der Zug ebenso aus der gedrueckten Taste heraus.
            _pendingMoveDrag = e
            _pendingMoveDragStart = e.GetPosition(Me)
        End Sub

        ''' <summary>Der Druck in einem Ziehbereich, der noch zum Fensterzug werden kann. Nothing,
        ''' solange keiner ansteht.</summary>
        Private _pendingMoveDrag As PointerPressedEventArgs
        Private _pendingMoveDragStart As Point

        ''' <summary>So weit muss der Zeiger wandern, bis aus dem Druck ein Fensterzug wird.</summary>
        Private Const MoveDragThreshold As Double = 4.0

        Private Sub TitleBarPointerMoved(sender As Object, e As PointerEventArgs)
            Dim pending = _pendingMoveDrag
            If pending Is Nothing Then Return
            If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                _pendingMoveDrag = Nothing
                Return
            End If
            Dim delta = e.GetPosition(Me) - _pendingMoveDragStart
            If Math.Abs(delta.X) < MoveDragThreshold AndAlso Math.Abs(delta.Y) < MoveDragThreshold Then Return
            _pendingMoveDrag = Nothing
            BeginMoveDrag(pending)
        End Sub

        Private Sub TitleBarPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            _pendingMoveDrag = Nothing
        End Sub

        Private Function IsInSetupAssistant(source As Control) As Boolean
            Dim host = Me.FindControl(Of ContentControl)("SetupAssistantHost")
            If host Is Nothing Then Return False
            Dim ctrl = source
            While ctrl IsNot Nothing
                If ctrl Is host Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        Private Function IsInTopWindowDragArea(source As Control) As Boolean
            Dim topArea = Me.FindControl(Of Border)("TopWindowDragArea")
            Dim ctrl = source
            While ctrl IsNot Nothing
                If ctrl Is topArea Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        Private Shared Function IsInWindowDragArea(source As Control) As Boolean
            Dim ctrl = source
            While ctrl IsNot Nothing
                ' Alles Bedienbare gewinnt gegen den Ziehbereich - sonst waere ein Knopf in der
                ' Fusszeile nicht mehr klickbar, weil der Zug schon beim Druecken beginnt.
                If TypeOf ctrl Is Button OrElse TypeOf ctrl Is TextBox OrElse
                   TypeOf ctrl Is Slider OrElse TypeOf ctrl Is ComboBox OrElse
                   TypeOf ctrl Is ListBox OrElse TypeOf ctrl Is CheckBox OrElse
                   TypeOf ctrl Is Avalonia.Controls.Primitives.ToggleButton OrElse
                   TypeOf ctrl Is Avalonia.Controls.Primitives.ScrollBar Then Return False
                If ctrl.Classes.Contains("window-drag") Then Return True
                ctrl = TryCast(ctrl.Parent, Control)
            End While
            Return False
        End Function

        ''' <summary>Der Hinweis neben dem Logo führt wie der in den Einstellungen zur zuletzt
        ''' veröffentlichten Fassung; die Adresse steht im Dienst.</summary>
        Public Sub OnUpdateNoticeClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            If SelfUpdateService.IsSupported Then
                RunSelfUpdate()
                Return
            End If
            ShellOpenService.Open(UpdateCheckService.ReleasesAddress, "MainWindow.OpenReleasePage")
        End Sub

        ''' <summary>Unter macOS und für die Windows-Pakete aus dem Release lädt der Hinweis die
        ''' neue Fassung selbst (SelfUpdateService). Soll gleich neu gestartet werden, schließt das
        ''' Fenster über den normalen Weg, mit allen Rückfragen zu Ungespeichertem; der Austausch
        ''' beginnt im Ereignis Closed. Async Sub mit eigenem Try: eine Ausnahme ginge sonst an den
        ''' Dispatcher.</summary>
        Friend Async Sub RunSelfUpdate()
            Try
                Dim vm = TryCast(DataContext, MainWindowViewModel)
                If vm Is Nothing Then Return
                If Await vm.RunSelfUpdateAsync() Then Close()
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindow.SelfUpdate", ex)
            End Try
        End Sub

        Private Sub OnMinimizeClick(sender As Object, e As RoutedEventArgs)
            If BrowserBridge.IsActive Then Return
            WindowState = WindowState.Minimized
        End Sub

        Private Sub OnMaximizeClick(sender As Object, e As RoutedEventArgs)
            ToggleMaximized()
        End Sub

        ''' <summary>Zwischen maximiert und Normalgroesse wechseln - vom Maximieren-Knopf und vom
        ''' Doppelklick auf die obere Fensterleiste. Im Viewer-Vollbild bleibt der Zustand
        ''' unangetastet: dort gehoert er dem Vollbildmodus, und ein Wechsel von hier aus liesse
        ''' Fenster und Ansichtsmodus auseinanderlaufen.</summary>
        Private Sub ToggleMaximized()
            If BrowserBridge.IsActive Then Return
            If WindowState = WindowState.FullScreen Then Return
            WindowState = If(WindowState = WindowState.Maximized, WindowState.Normal, WindowState.Maximized)
            UpdateMaximizeGlyph()
        End Sub

        Private Sub UpdateMaximizeGlyph()
            Dim glyph = Me.FindControl(Of TextBlock)("MaximizeGlyph")
            If glyph IsNot Nothing Then glyph.Text = If(WindowState = WindowState.Maximized, "❐", "□")
        End Sub

        ''' <summary>Der Fensterzustand wechselt auch ohne unsere Knoepfe (Tastenkuerzel oder Regel des
        ''' Fensterverwalters), deshalb haengen die Ecken an der Eigenschaft selbst.</summary>
        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is WindowStateProperty Then UpdateFrameCorners()
        End Sub

        ''' <summary>Fuellt das Fenster den Bildschirm, sind seine Ecken eckig: in den Rundungen schiene
        ''' sonst der Schreibtisch durch. Minimiert bleibt der Rahmen, wie er war. Auf macOS gehoeren die
        ''' Ecken dem System (siehe ConfigurePlatformWindowChrome).</summary>
        Private Sub UpdateFrameCorners()
            If _usesNativeMacWindowChrome OrElse WindowState = WindowState.Minimized Then Return
            Dim frame = Me.FindControl(Of Border)("WindowFrame")
            If frame Is Nothing Then Return
            If Not _normalFrameCorners.HasValue Then _normalFrameCorners = frame.CornerRadius
            frame.CornerRadius = If(WindowState = WindowState.Normal, _normalFrameCorners.Value, New CornerRadius(0))
        End Sub

        ''' <summary>Merkt sich beim Beenden, ob das Fenster gross war. Der Viewer-Vollbildmodus zaehlt
        ''' mit: er ist zwar ein Ansichts-Modus (der beim Start nicht wiederkehren soll), aber wer darin
        ''' beendet, erwartet auch kein kleines Fenster zurueck - deshalb kommt er maximiert wieder.</summary>
        Private Sub SaveWindowStateOnExit()
            AppSettingsService.SaveMainWindowMaximized(
                WindowState = WindowState.Maximized OrElse WindowState = WindowState.FullScreen)
        End Sub

        Private Async Sub OnCloseClick(sender As Object, e As RoutedEventArgs)
            If _closeRequestActive Then Return
            _closeRequestActive = True
            Try
                Dim vm = TryCast(DataContext, MainWindowViewModel)

                ' Das eigene Fenster-X ruft Close programmgesteuert auf. Avalonia meldet dafür
                ' je nach Plattform nicht zwingend WindowCloseReason.WindowClosing; der allgemeine
                ' Closing-Handler konnte die Rückfrage deshalb komplett überspringen. Beim X die
                ' Freigabe ausdrücklich VOR Close einholen. Abbrechen lässt _allowWindowClose
                ' unverändert und beendet nur diesen Klick.
                If Not _allowWindowClose AndAlso vm IsNot Nothing Then
                    ' Gesperrt keine Rueckfrage, siehe RefuseCloseWhileLocked.
                    If RefuseCloseWhileLocked(vm) Then Return
                    If vm.RunNeedsCloseQuestion Then
                        If Not Await vm.AskOverOpenDialogAsync(Function() ConfirmClosingAsync(vm)) Then Return
                    ElseIf Not Await ConfirmClosingAsync(vm) Then
                        Return
                    End If
                    Await vm.FinishMovesBeforeClosingAsync()
                End If

                _allowWindowClose = True
                Close()
            Catch ex As Exception
                ' Wie in HandleWindowClosing: sonst beendet der Fehler den Prozess.
                DiagnosticLogService.LogException("MainWindow.OnCloseClick", ex)
            Finally
                _closeRequestActive = False
            End Try
        End Sub

        Private Sub ApplyFullscreenState()
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm Is Nothing Then Return
            If vm.IsFullscreen Then
                ' Zustand vor dem Vollbild merken, damit das Verlassen dorthin zurueckfuehrt.
                If WindowState <> WindowState.FullScreen Then _stateBeforeFullscreen = WindowState
                WindowState = WindowState.FullScreen
                Cursor = HiddenCursor
            Else
                Cursor = Nothing
                ' Die Groessenaenderung des Fensters um einen Bilddurchlauf verzoegern, damit die
                ' Vollbildflaeche vorher ausgeblendet werden kann. Sonst ist das Bild fuer einen
                ' Augenblick auf die normale Fenstergroesse beschnitten zu sehen.
                '
                ' Nur zurueckschalten, wenn wir wirklich im Vollbild SIND. Vorher lief das
                ' bedingungslos - und weil HandleDataContextChanged diese Methode beim Start
                ' aufruft, kam das maximiert wiederhergestellte Fenster kurz gross und fiel dann
                ' auf Normalgroesse zurueck.
                Dispatcher.UIThread.Post(
                    Sub()
                        If WindowState <> WindowState.FullScreen Then Return
                        WindowState = _stateBeforeFullscreen
                        UpdateMaximizeGlyph()
                    End Sub, DispatcherPriority.Background)
            End If
        End Sub

        ''' App-weite Kürzel für Bewertung, Favorit und Farbetikett - in Galerie, Viewer (auch
        ''' Vollbild) und Editor, jeweils auf dem aktuellen Bild bzw. der Galerie-Auswahl:
        ''' 0 bis 5 und Control+0 bis Control+5 setzen die Bewertung (dieselbe Zahl erneut entfernt
        ''' sie), Shift+1 bis Shift+9 setzen das Farbetikett, Shift+0 nimmt es weg, Punkt und Control+Q
        ''' schalten den Favoriten.
        ''' Die BLANKEN Ziffern und der Punkt gelten nur außerhalb von Eingabefeldern: wo man eine
        ''' Zahl eintippen kann, ist eine Zahl eine Zahl und kein Kürzel.
        ''' Diese Anwendungsbelegungen bleiben auf macOS bewusst bei Control: Command+Q
        ''' gehört dort dem systemweiten Beenden der Anwendung.
        Private Function TryHandleRatingShortcut(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If PlatformShortcutService.IsInputFieldSource(e.Source) Then Return False

            ' Der Punkt schaltet den Favoriten - auf allen Plattformen, nicht nur dort, wo Apple
            ' Fotos ihn vormacht. Das KOMMA zählt mit: auf dem deutschen Zahlenblock trägt die
            ' Trennzeichentaste ein Komma, und je nach Belegung meldet sie sich als Decimal oder
            ' als OemComma. Wer die Sterne auf dem Zahlenblock vergibt, hat den Favoriten damit
            ' unter demselben Daumen.
            ' Control+Q bleibt auf allen Plattformen als FerrumPix-Kompatibilitätskürzel bestehen;
            ' Command+Q wird ausdrücklich nicht abgefangen.
            If e.KeyModifiers = KeyModifiers.None AndAlso
               (e.Key = Key.OemPeriod OrElse e.Key = Key.Decimal OrElse e.Key = Key.OemComma) Then
                Return TryToggleFavorite(vm)
            End If

            Dim digit = DigitFromKey(e.Key)

            ' Umschalt+Ziffer: Farbetikett. Ausdrücklich NUR Umschalt und sonst nichts - mit Strg
            ' dazu ist es kein Etikett-Kürzel mehr, und Alt Gr (also Strg+Alt) schreibt auf vielen
            ' Belegungen Zeichen.
            If digit >= 0 AndAlso e.KeyModifiers = KeyModifiers.Shift Then
                Dim palette = MenuWidgets.LabelColorValues
                Dim hex = If(digit = 0, "", If(digit <= palette.Count, palette(digit - 1), Nothing))
                If hex Is Nothing Then Return False
                Return TrySetColorLabel(vm, hex)
            End If

            ' Blanke Ziffer: Bewertung. 6 bis 9 haben keine Bedeutung und fallen bewusst durch,
            ' statt still verschluckt zu werden.
            If digit >= 0 AndAlso digit <= 5 AndAlso e.KeyModifiers = KeyModifiers.None Then
                Return TrySetRating(vm, digit)
            End If

            If Not PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) Then Return False

            If e.Key = Key.Q Then Return TryToggleFavorite(vm)
            If digit < 0 OrElse digit > 5 Then Return False
            Return TrySetRating(vm, digit)
        End Function

        ''' <summary>Die Ziffer hinter einer Taste, aus Zahlenreihe wie Ziffernblock; -1 für alles
        ''' andere.</summary>
        Private Shared Function DigitFromKey(key As Key) As Integer
            Select Case key
                Case Key.D0, Key.NumPad0 : Return 0
                Case Key.D1, Key.NumPad1 : Return 1
                Case Key.D2, Key.NumPad2 : Return 2
                Case Key.D3, Key.NumPad3 : Return 3
                Case Key.D4, Key.NumPad4 : Return 4
                Case Key.D5, Key.NumPad5 : Return 5
                Case Key.D6, Key.NumPad6 : Return 6
                Case Key.D7, Key.NumPad7 : Return 7
                Case Key.D8, Key.NumPad8 : Return 8
                Case Key.D9, Key.NumPad9 : Return 9
                Case Else : Return -1
            End Select
        End Function

        ''' <summary>Eine Taste im Vollbild einer Ansicht, hinter der der Betrachter verdeckt liegt: HDR,
        ''' Fokusstapel, Panorama, Einstellungen und was sich von dort oeffnet. Hier endet nur das Vollbild,
        ''' die Ansicht bleibt offen; jede andere Taste geht den Weg wie im Fenster. True heisst: hier ist
        ''' Schluss.</summary>
        Private Function HandleFullscreenKeyOfOtherView(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If Not vm.IsFullscreen OrElse vm.IsFullscreenViewer Then Return False
            If e.Key = Key.Escape Then
                ' Eine aufgeklappte Auswahlliste schliesst ihr ESC selbst.
                If IsInOpenDropDown(e.Source) Then Return True
                ' Die Wiederholungen dieses Drucks schloessen sonst gleich die Ansicht.
                _escapePressUsed = True
            ElseIf e.Key <> Key.Back OrElse vm.CurrentMode = AppMode.Editor OrElse
                   PlatformShortcutService.IsInputFieldSource(e.Source) Then
                Return False
            End If
            vm.ExitFullscreen()
            e.Handled = True
            Return True
        End Function

        Private Shared Function IsInOpenDropDown(source As Object) As Boolean
            Dim control = TryCast(source, Control)
            While control IsNot Nothing
                Dim box = TryCast(control, ComboBox)
                If box IsNot Nothing Then Return box.IsDropDownOpen
                Dim suggestions = TryCast(control, AutoCompleteBox)
                If suggestions IsNot Nothing Then Return suggestions.IsDropDownOpen
                control = TryCast(control.Parent, Control)
            End While
            Return False
        End Function

        Private Shared Function TrySetRating(vm As MainWindowViewModel, rating As Integer) As Boolean
            Dim value = rating.ToString(System.Globalization.CultureInfo.InvariantCulture)
            If vm.CurrentMode = AppMode.Viewer Then
                vm.Viewer?.SetRatingCommand.Execute(value)
            ElseIf vm.CurrentMode = AppMode.Gallery Then
                vm.Gallery?.SetSelectedRatingCommand.Execute(value)
            ElseIf vm.CurrentMode = AppMode.Editor Then
                vm.Editor?.SetRatingCommand.Execute(value)
            Else
                Return False
            End If
            Return True
        End Function

        ''' <summary>Ein leerer Wert nimmt das Etikett weg (Shift+0). In der Galerie gilt das Kürzel
        ''' der ganzen Auswahl, nicht nur dem zuletzt angeklickten Bild.</summary>
        Private Shared Function TrySetColorLabel(vm As MainWindowViewModel, colorLabel As String) As Boolean
            If vm.CurrentMode = AppMode.Viewer Then
                vm.Viewer?.SetColorLabelCommand.Execute(colorLabel)
            ElseIf vm.CurrentMode = AppMode.Gallery Then
                vm.Gallery?.SetSelectedColorLabelCommand.Execute(colorLabel)
            ElseIf vm.CurrentMode = AppMode.Editor Then
                vm.Editor?.SetColorLabelCommand.Execute(colorLabel)
            Else
                Return False
            End If
            Return True
        End Function

        Private Shared Function TryToggleFavorite(vm As MainWindowViewModel) As Boolean
            If vm.CurrentMode = AppMode.Viewer Then
                vm.Viewer?.ToggleFavoriteCommand.Execute(Nothing)
            ElseIf vm.CurrentMode = AppMode.Gallery Then
                ' ToggleFavoriteCommand erwartet ein ImageItem (Kachel-Herz); mit Nothing lief es
                ' als stiller No-Op. Für die Auswahl gibt es ToggleSelectedFavoriteCommand.
                vm.Gallery?.ToggleSelectedFavoriteCommand.Execute(Nothing)
            ElseIf vm.CurrentMode = AppMode.Editor Then
                vm.Editor?.ToggleFavoriteCommand.Execute(Nothing)
            Else
                Return False
            End If
            Return True
        End Function

        ''' <summary>Fuer RETURN bei gesperrtem Bestaetigen: Knoepfe und offene Auswahllisten. Haken
        ''' und Schalter nicht, obwohl sie von Button erben: RETURN legte sie sonst um.</summary>
        Private Shared Function ActsOnReturnItself(source As Object) As Boolean
            If TypeOf source Is Avalonia.Controls.Primitives.ToggleButton Then Return False
            If TypeOf source Is Button OrElse TypeOf source Is ComboBoxItem Then Return True
            Dim box = TryCast(source, ComboBox)
            Return box IsNot Nothing AndAlso box.IsDropDownOpen
        End Function

        ''' <summary>Ist das ein Knopf des offenen Dialogs und keiner der Ansicht dahinter?</summary>
        Private Function IsDialogButton(source As Object) As Boolean
            Dim button = TryCast(source, Button)
            Return button IsNot Nothing AndAlso IsInDialog(button)
        End Function

        ''' <summary>Liegt das Element im offenen Dialog und nicht in der Ansicht dahinter?</summary>
        Private Function IsInDialog(source As Object) As Boolean
            Dim element = TryCast(source, Visual)
            Return element IsNot Nothing AndAlso _dialogOverlay IsNot Nothing AndAlso _dialogOverlay.IsVisualAncestorOf(element)
        End Function

        ''' <summary>Loest RETURN diesen Knopf selbst aus? Ja fuer jeden Knopf der Dialogflaeche, auch in
        ''' ihren Aufklappmenues (die haengen nur logisch darunter). Haken und Schalter erben von Button,
        ''' zaehlen hier aber nicht: auf ihnen bestaetigt RETURN den Dialog.</summary>
        Friend Shared Function ReturnBelongsToButton(overlay As Control, source As Object) As Boolean
            Dim button = TryCast(source, Button)
            If overlay Is Nothing OrElse button Is Nothing OrElse
               TypeOf button Is Avalonia.Controls.Primitives.ToggleButton Then Return False
            Return overlay.IsVisualAncestorOf(button) OrElse
                   Avalonia.LogicalTree.LogicalExtensions.IsLogicalAncestorOf(overlay, button)
        End Function

        Private Async Sub OnWindowKeyDown(sender As Object, e As KeyEventArgs)
            Try
                Dim vm = TryCast(DataContext, MainWindowViewModel)
                If vm Is Nothing Then Return

                ' Noch vor der Sperre: das ENTER, das entsperrt, bestaetigt nicht den Dialog darunter
                ' (MainWindowHeldEnter.vb).
                If SwallowsHeldEnter(vm, e) Then Return
                ' Ebenso beantwortet ein gehaltenes ESC keine Rueckfrage (MainWindowHeldEscape.vb).
                If SwallowsHeldEscape(vm, e) Then Return

                ' GESPERRT: Tasten nur fuer das Anmeldefenster, kein Kuerzel, kein Dialog
                ' (MainWindowLock.vb). Vor jedem anderen Zweig.
                If HandleLockedKey(vm, e) Then Return
                ' STRG+L sperrt in jedem Modus, auch wenn ein Dialog offen ist; er wartet darunter.
                If HandleLockShortcut(vm, e) Then Return
                ' Vor jedem anderen Zweig: eine gehaltene ENTF-Taste loescht nur einmal.
                If SwallowsHeldDelete(vm, e) Then Return
                ' Ebenso eine gehaltene Taste fuer Verwerfen, Sterne, Etikett und Favorit: sie gilt
                ' einmal (MainWindowMarkKey.vb).
                If SwallowsHeldMark(e) Then Return

                ' Waehrend ein Modell geladen oder ein Download abgebrochen wird, erreicht KEINE Taste
                ' die Ansichten: hinter der Anzeige startete sonst STRG+R einen zweiten Ablauf, und X
                ' verwuerfe Bilder. Steht dabei der Dialog "Modell herunterladen", bekommt er ESC und
                ' RETURN wie jeder Dialog (Zweig darunter); sonst bricht ESC die Busy-Anzeige ab.
                If vm.IsModalModelDownloadRunning AndAlso Not vm.IsDialogOpen Then
                    If e.Key = Key.Escape Then vm.RequestBusyOverlayCancel()
                    e.Handled = True
                    Return
                End If

                ' Ebenso hinter jeder anderen sichtbaren Ladeanzeige.
                If SwallowsKeyWhileBusy(vm, e) Then Return

                If vm.IsDialogOpen Then
                    ' Anpassungen verwalten: ESC schliesst erst eine offene Bearbeitung oder
                    ' Rueckfrage in einer Zeile, EINGABE uebernimmt den Namen im Feld, F2 und ENTF
                    ' gelten der gewaehlten Zeile. Dieser Handler laeuft im Tunnel und kaeme den
                    ' Zeilen sonst zuvor: ESC schloesse das ganze Fenster, EINGABE ebenso.
                    Dim presetManager = If(vm.DialogShowsAdjustmentPresetManager, vm.DialogAdjustmentPresetManager, Nothing)
                    If presetManager IsNot Nothing Then
                        Select Case presetManager.HandleKey(e.Key, TypeOf e.Source Is TextBox, TypeOf e.Source Is Button)
                            Case AdjustmentPresetKeyResult.Handled
                                e.Handled = True
                                Return
                            Case AdjustmentPresetKeyResult.PassThrough
                                e.Handled = Not IsWithinOverlay(_dialogOverlay, e.Source)
                                Return
                        End Select
                    End If
                    ' Wasserzeichen verwalten: ebenso Zug, Namensfeld und Rueckfrage zuerst; die
                    ' Textfelder der Bedienelemente behalten ihr EINGABE.
                    Dim watermarkManager = If(vm.DialogShowsWatermarkManager, vm.DialogWatermarkManager, Nothing)
                    If watermarkManager IsNot Nothing Then
                        Dim field = If(IsInDialog(e.Source), TryCast(e.Source, TextBox), Nothing)
                        Select Case watermarkManager.HandleKey(e.Key, field IsNot Nothing, field IsNot Nothing AndAlso TypeOf field.DataContext Is WatermarkPresetItem)
                            Case AdjustmentPresetKeyResult.Handled
                                If e.Key = Key.Escape Then _escapePressUsed = True
                                e.Handled = True
                                Return
                            Case AdjustmentPresetKeyResult.PassThrough
                                e.Handled = Not IsWithinOverlay(_dialogOverlay, e.Source)
                                Return
                        End Select
                    End If
                    Select Case e.Key
                        Case Key.Escape
                            vm.CancelDialog()
                            e.Handled = True
                        Case Key.Return, Key.Enter
                            If SwallowsCropEnter() Then
                                e.Handled = True
                                Return
                            End If
                            ' Ein mehrzeiliges Feld (die Beschreibung) braucht RETURN fuer den
                            ' Zeilenumbruch. Dort bestaetigt erst STRG+RETURN; der Handler hier
                            ' laeuft im Tunnel und kaeme dem Feld sonst immer zuvor.
                            Dim multiline = If(IsInDialog(e.Source), TryCast(e.Source, TextBox), Nothing)
                            If multiline IsNot Nothing AndAlso multiline.AcceptsReturn AndAlso
                               Not e.KeyModifiers.HasFlag(KeyModifiers.Control) Then
                                e.Handled = False
                            ElseIf vm.DialogConfirmNeedsFocus Then
                                ' RETURN loest nur einen Knopf dieses Dialogs aus. Steht der Fokus noch
                                ' anderswo, etwa in der Ansicht dahinter, geht die Taste nirgendwohin.
                                e.Handled = Not IsDialogButton(e.Source)
                            ElseIf ReturnBelongsToButton(_dialogOverlay, e.Source) Then
                                ' Der angewaehlte Knopf gilt, nicht die Standardaktion: Ueberspringen
                                ' ueberschreibt nicht, Nicht speichern speichert nicht.
                                e.Handled = False
                            ElseIf Not vm.IsDialogPrimaryEnabled AndAlso ActsOnReturnItself(e.Source) Then
                                ' Zu bestaetigen gibt es nichts, RETURN gehoert dann dem Element mit dem
                                ' Fokus: auf Abbrechen schliesst es den Dialog, in einer offenen
                                ' Auswahlliste nimmt es den Eintrag.
                                e.Handled = False
                            ElseIf vm.DialogShowsFileConflict AndAlso TypeOf e.Source Is TextBox AndAlso IsInDialog(e.Source) Then
                                ' Wer im Namensfeld ENTER drueckt, will diesen Namen und nicht
                                ' ueberschreiben: derselbe Weg wie der Knopf "Umbenennen".
                                vm.RenameConflictDialog()
                                e.Handled = True
                            Else
                                vm.ConfirmDialog()
                                e.Handled = True
                            End If
                        Case Key.Tab
                            CycleFocusWithin(_dialogOverlay, e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                            e.Handled = True
                        Case Else
                            ' Was nicht aus dem Dialog kommt, kaeme bei der Ansicht dahinter an.
                            e.Handled = Not IsWithinOverlay(_dialogOverlay, e.Source)
                    End Select
                    Return
                End If

                ' Der Einrichtungsassistent: ESC ueberspringt ihn, alles andere bleibt bei seinen
                ' Bedienelementen und erreicht keine Ansicht dahinter (sonst blaetterten die Pfeile
                ' in der Galerie, waehrend vorne die Darstellung gewaehlt wird). Ein Dialog aus ihm
                ' heraus liegt davor und hat seinen Zweig oben schon genommen.
                If vm.IsSetupAssistantOpen Then
                    If e.Key = Key.Escape Then
                        vm.CloseSetupAssistant(openSettings:=False)
                        e.Handled = True
                    End If
                    Return
                End If

                ' Solange der Druckdialog offen ist, darf KEINE Taste an die Ansicht dahinter
                ' durchfallen - sonst blättert Links/Rechts im Betrachter weiter, während vorne der
                ' Dialog steht.
                If vm.IsPrintDialogOpen Then
                    Dim inside = IsWithinOverlay(_printDialogOverlay, e.Source)
                    Select Case e.Key
                        Case Key.Escape
                            If inside AndAlso IsInOpenDropDown(e.Source) Then Return
                            vm.ClosePrintDialog()
                        Case Key.Return, Key.Enter
                            If ReturnBelongsToButton(_printDialogOverlay, e.Source) Then Return
                            ' In einer aufgeklappten Liste nimmt RETURN den Eintrag.
                            If inside AndAlso IsInOpenDropDown(e.Source) Then Return
                            vm.ConfirmPrint()
                        Case Key.Tab
                            CycleFocusWithin(_printDialogOverlay, e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                        Case Else
                            ' Zahlenfelder und Listen des Dialogs brauchen ihre Tasten.
                            If inside Then Return
                    End Select
                    e.Handled = True
                    Return
                End If

                If HandleViewDialogKey(vm, e) Then Return

                ' NIEMAND HAT DEN FOKUS: dann faengt die sichtbare Ansicht ihn auf, und die Taste
                ' geht an sie. Avalonia setzt den Fokus auf niemanden, sobald das fokussierte
                ' Element ausgeblendet, gesperrt oder entfernt wird (InputElement, IsVisible und
                ' IsEffectivelyEnabled; FocusManager.ClearFocusOnElementRemoved). Im Editor
                ' geschieht das staendig: der Reglerbereich sperrt sich, solange gerechnet wird,
                ' Panels wechseln mit dem Werkzeug, Aufklappmenues schliessen nach dem Klick. Ab
                ' dann ging jede Taste nur noch an das Fenster, und die Kuerzel der Ansicht - J,
                ' ESC, Z, F - waren tot, bis man irgendwo hinklickte (Nutzerbefund).
                ' Weitergereicht wird ueber RaiseEvent an der Ansicht: der Weg fuehrt wieder
                ' durch diesen Tunnel, jetzt mit Fokus, und alles Weitere hier gilt wie sonst.
                If FocusManager?.GetFocusedElement() Is Nothing AndAlso e.Source Is Me Then
                    Dim host = Me.FindControl(Of Panel)("MainContentHost")
                    Dim view = host?.Children.OfType(Of Control)().FirstOrDefault(Function(c) c.IsVisible)
                    If view IsNot Nothing AndAlso view.Focusable AndAlso view.Focus() Then
                        Dim forwarded = New KeyEventArgs With {
                            .RoutedEvent = InputElement.KeyDownEvent,
                            .Source = view,
                            .Key = e.Key,
                            .KeyModifiers = e.KeyModifiers,
                            .PhysicalKey = e.PhysicalKey,
                            .KeySymbol = e.KeySymbol,
                            .KeyDeviceType = e.KeyDeviceType}
                        view.RaiseEvent(forwarded)
                        e.Handled = True
                        Return
                    End If
                End If

                If HandleKeyWhileCropping(vm, e) Then Return

                ' macOS-Standardbefehle, die bei einem handgeschriebenen KeyDown
                ' nicht automatisch aus einem nativen Menü entstehen. Close() läuft
                ' weiterhin vollständig durch HandleWindowClosing.
                If PlatformShortcutService.IsMacOS AndAlso
                   e.KeyModifiers.HasFlag(KeyModifiers.Meta) AndAlso
                   Not e.KeyModifiers.HasFlag(KeyModifiers.Control) AndAlso
                   Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) AndAlso
                   Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                    Select Case e.Key
                        Case Key.Q, Key.W
                            Close()
                            e.Handled = True
                            Return
                        Case Key.OemComma
                            vm.OpenSettings()
                            e.Handled = True
                            Return
                    End Select
                End If

                ' DIE STAPELKÜRZEL GIBT ES DOPPELT: mit Strg und als BLANKER Buchstabe. Der blanke
                ' Weg gilt aber NUR in Galerie und Betrachter, ausdrücklich nicht im Editor - dort
                ' gehören die blanken Buchstaben den Werkzeugen (R ist die Bildgröße, T der Text).
                ' Und er gilt nur außerhalb von Eingabefeldern: wo man tippt, ist ein Buchstabe ein
                ' Buchstabe. Das Vollbild zählt zum Betrachter, es ist derselbe Modus.
                Dim isBareLetter = e.KeyModifiers = KeyModifiers.None AndAlso
                                   Not PlatformShortcutService.IsInputFieldSource(e.Source) AndAlso
                                   (vm.CurrentMode = AppMode.Gallery OrElse vm.CurrentMode = AppMode.Viewer)

                ' Strg+P zentral im Fenster-Tunnel statt in den einzelnen Ansichten: so greift es in
                ' jedem Modus, im Vollbild und - weil der Tunnel vor den View-Kürzeln feuert - auch
                ' noch, nachdem ein Overlay-Dialog den Fokus hatte.
                ' Ohne den Umschalt-Ausschluss würde dieser Zweig auch Strg+Umschalt+P schlucken -
                ' das ist im Editor „Vorschau anwenden".
                If e.Key = Key.P AndAlso
                   (isBareLetter OrElse
                    (PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) AndAlso
                     Not e.KeyModifiers.HasFlag(KeyModifiers.Shift))) Then
                    Select Case vm.CurrentMode
                        Case AppMode.Editor
                            vm.Editor.PrintCommand.Execute(Nothing)
                            e.Handled = True
                            Return
                        Case AppMode.Viewer
                            vm.Viewer.PrintCommand.Execute(Nothing)
                            e.Handled = True
                            Return
                        Case AppMode.Gallery
                            vm.Gallery.PrintSelectedCommand.Execute(Nothing)
                            e.Handled = True
                            Return
                    End Select
                End If

                ' Strg+R öffnet „Bildgröße ändern" - in der Galerie für die Auswahl, im Betrachter für das
                ' angezeigte Bild. Aus demselben Grund wie Strg+P im Tunnel und nicht in den Ansichten: so
                ' greift es unabhängig davon, wo der Fokus gerade steht (Ordnerbaum, Filmstreifen), auch im
                ' Vollbild und auch noch, nachdem ein Overlay-Dialog den Fokus hatte. Im Editor bleibt
                ' Strg+R das Drehen-Werkzeug - dort fällt dieser Zweig bewusst durch.
                If e.Key = Key.R AndAlso
                   (isBareLetter OrElse
                    (PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) AndAlso
                     Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                     Not PlatformShortcutService.IsInputFieldSource(e.Source))) Then
                    Select Case vm.CurrentMode
                        Case AppMode.Gallery
                            If vm.Gallery IsNot Nothing AndAlso vm.Gallery.HasSelectedImage Then
                                vm.Gallery.ResizeSelectedCommand.Execute(Nothing)
                            End If
                            e.Handled = True
                            Return
                        Case AppMode.Viewer
                            vm.Viewer.ResizeCurrentCommand.Execute(Nothing)
                            e.Handled = True
                            Return
                    End Select
                End If

                ' X VERWIRFT in der Galerie die Auswahl, ein zweites X nimmt es zurueck; SHIFT+X
                ' verwirft in einer Serie alles ausser der gewaehlten Aufnahme. Nur blank oder mit
                ' SHIFT: mit Strg ist X das Ausschneiden (Zweig weiter unten).
                ' Im BETRACHTER und im Vollbild gilt X wie die Sterne dem gezeigten Bild, im Vergleich
                ' dem aktiven Feld, auf demselben Weg wie der Daumen der Leiste; SHIFT+X gibt es dort
                ' nicht. Das Vollbild eines Bildes ist derselbe Modus, auch aus Galerie und Editor; HDR und
                ' Panorama belegen X selbst.
                If e.Key = Key.X AndAlso vm.CurrentMode = AppMode.Viewer AndAlso e.KeyModifiers = KeyModifiers.None AndAlso
                   Not PlatformShortcutService.IsInputFieldSource(e.Source) Then
                    RememberMarkKey(e.Key)
                    vm.Viewer?.ToggleRejectedCommand.Execute(Nothing)
                    e.Handled = True
                    Return
                End If
                If e.Key = Key.X AndAlso vm.CurrentMode = AppMode.Gallery AndAlso
                   Not PlatformShortcutService.IsInputFieldSource(e.Source) AndAlso
                   (e.KeyModifiers = KeyModifiers.None OrElse e.KeyModifiers = KeyModifiers.Shift) Then
                    RememberMarkKey(e.Key)
                    If e.KeyModifiers = KeyModifiers.Shift Then
                        vm.Gallery?.RejectRestOfStackCommand.Execute(Nothing)
                    Else
                        vm.Gallery?.ToggleRejectSelectedCommand.Execute(Nothing)
                    End If
                    e.Handled = True
                    Return
                End If

                ' Strg+Z nimmt in der Galerie die letzte Markierung zurueck (Verwerfen, Behalten,
                ' Sterne, Herz, Etikett), Strg+Y oder Strg+SHIFT+Z setzt sie wieder. Im Editor gehoeren
                ' die Tasten der Bearbeitung.
                If (e.Key = Key.Z OrElse e.Key = Key.Y) AndAlso vm.CurrentMode = AppMode.Gallery AndAlso
                   PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) AndAlso
                   Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) AndAlso
                   Not PlatformShortcutService.IsInputFieldSource(e.Source) Then
                    If e.Key = Key.Y OrElse e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                        vm.Gallery?.RedoMarksCommand.Execute(Nothing)
                    Else
                        vm.Gallery?.UndoMarksCommand.Execute(Nothing)
                    End If
                    e.Handled = True
                    Return
                End If

                ' Dieselbe Bauart wie Strg+R darueber, fuer die drei Stapel-Ablaeufe: in der Galerie
                ' fuer die Auswahl, im Betrachter fuer das angezeigte Bild. Im Editor fallen sie
                ' bewusst durch - dort ist Strg+D „Objekt duplizieren" und Strg+T das Textwerkzeug.
                If (e.Key = Key.D OrElse e.Key = Key.T OrElse e.Key = Key.W) AndAlso
                   (isBareLetter OrElse
                    (PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) AndAlso
                     Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                     Not PlatformShortcutService.IsInputFieldSource(e.Source))) Then
                    Dim inGalerie = vm.CurrentMode = AppMode.Gallery
                    Dim imBetrachter = vm.CurrentMode = AppMode.Viewer
                    If inGalerie OrElse imBetrachter Then
                        Select Case e.Key
                            Case Key.D
                                If inGalerie Then
                                    If vm.Gallery IsNot Nothing AndAlso vm.Gallery.HasSelectedImage Then vm.Gallery.BatchConvertSelectedCommand.Execute(Nothing)
                                Else
                                    vm.Viewer?.ConvertCurrentCommand.Execute(Nothing)
                                End If
                            Case Key.T
                                If inGalerie Then
                                    If vm.Gallery IsNot Nothing AndAlso vm.Gallery.HasSelectedImage Then vm.Gallery.ExportSelectedCommand.Execute(Nothing)
                                Else
                                    vm.Viewer?.ExportCurrentCommand.Execute(Nothing)
                                End If
                            Case Key.W
                                If inGalerie Then
                                    If vm.Gallery IsNot Nothing AndAlso vm.Gallery.HasSelectedImage Then vm.Gallery.ApplyFilterSelectedCommand.Execute(Nothing)
                                Else
                                    vm.Viewer?.ApplyFilterCurrentCommand.Execute(Nothing)
                                End If
                        End Select
                        e.Handled = True
                        Return
                    End If
                End If

                ' ENTF IM EDITOR AUS DEMSELBEN GRUND WIE STRG+P: unabhaengig davon, wo der Fokus
                ' gerade steht. Die Ansicht hoert die Taste nur, wenn das fokussierte Element unter
                ' ihr haengt - und genau das ist nach einem Klick auf einen Knopf im rechten
                ' Bedienfeld nicht mehr der Fall, sobald dieses Bedienfeld daraufhin verschwindet.
                ' So verhielt es sich bei "Auswahl aus dem Pfad": der Knopf wird mit dem Pfad-
                ' Bedienfeld ausgeblendet, der Fokus faellt weg, die Taste ging ans Fenster, und die
                ' frisch entstandene Auswahl liess sich nicht leeren (Nutzerbefund, zweimal
                ' gemeldet - die Regel selbst war da laengst richtig, sie wurde nur nie gefragt).
                '
                ' WAS die Taste bedeutet, steht weiterhin an einer einzigen Stelle im ViewModel.
                If HandleEditorDelete(vm, e) Then Return
                NoteDeleteKey(vm, e)

                ' F1 zeigt die Tastenkuerzel, in jedem Modus und auch im Vollbild - aus demselben
                ' Grund wie F11 darunter hier oben im Tunnel.
                If e.Key = Key.F1 AndAlso e.KeyModifiers = KeyModifiers.None Then
                    vm.ShowShortcutsDialog()
                    e.Handled = True
                    Return
                End If

                ' F11 schaltet in jedem Modus um - hier oben im Tunnel, damit es auch im Vollbild greift,
                ' wo die darunterliegenden Ansichten keine Tasten mehr sehen.
                If e.Key = Key.F11 OrElse
                   PlatformShortcutService.IsMacFullscreenShortcut(e.Key, e.KeyModifiers) Then
                    If vm.IsFullscreen Then vm.ExitFullscreen() Else vm.EnterFullscreen()
                    e.Handled = True
                    Return
                End If

                If TryHandleRatingShortcut(vm, e) Then
                    RememberMarkKey(e.Key)
                    e.Handled = True
                    Return
                End If

                If LeavesViewerTextField(vm, e) Then Return
                If EndsFaceMarking(vm, e) Then Return

                If HandleFullscreenKeyOfOtherView(vm, e) Then Return

                ' Ab hier die Tasten des Betrachters im Vollbild, nur wenn er auch zu sehen ist: ENTF und
                ' F2 traefen sonst die Datei eines verdeckten Bildes.
                ' SHIFT+PFEIL verschiebt im Betrachter den Ausschnitt, auch im Vollbild. Der Zweig
                ' darunter prueft keine Zusatztasten und machte daraus sonst ein Blaettern.
                Dim isViewerPanKey = e.KeyModifiers = KeyModifiers.Shift AndAlso
                                     (e.Key = Key.Left OrElse e.Key = Key.Right OrElse e.Key = Key.Up OrElse e.Key = Key.Down)
                ' Ein Eingabefeld im Vollbild (das Stichwort- oder Namensfeld des Infopanels) behaelt
                ' seine Tasten: sonst hielte die Leertaste beim Tippen die Diashow an, die Pfeile
                ' blaetterten und ENTF loeschte das Bild statt eines Zeichens.
                If vm.IsFullscreenViewer AndAlso Not isViewerPanKey AndAlso PlatformShortcutService.IsInputFieldSource(e.Source) Then
                    Return
                End If
                If vm.IsFullscreenViewer AndAlso Not isViewerPanKey Then
                    ' Die Zoomtasten des Vollbilds hat die Ansicht des Betrachters; sie sieht sie
                    ' hier nicht selbst, also geht die Taste ausdruecklich an sie.
                    Dim viewerControl As Control = Nothing
                    If vm.Viewer IsNot Nothing AndAlso _modeViews.TryGetValue(vm.Viewer, viewerControl) Then
                        Dim viewerView = TryCast(viewerControl, ViewerView)
                        If viewerView IsNot Nothing AndAlso viewerView.HandleFullscreenZoomKey(e.Key, e.KeyModifiers) Then
                            e.Handled = True
                            Return
                        End If
                    End If
                    Select Case e.Key
                        Case Key.Space
                            ' Die Leertaste haelt die Diashow an und setzt sie fort, das Vollbild
                            ' bleibt. Sie beendete es frueher wie ESC, und damit kam das Anhalten
                            ' beim Betrachter nie an.
                            vm.Viewer?.ToggleSlideshowCommand.Execute(Nothing)
                            e.Handled = True
                        Case Key.Escape, Key.Back
                            vm.ExitFullscreen()
                            e.Handled = True
                        Case Key.Left, Key.Up, Key.PageUp
                            vm.Viewer.PreviousCommand.Execute(Nothing)
                            e.Handled = True
                        Case Key.Right, Key.Down, Key.PageDown
                            vm.Viewer.NextCommand.Execute(Nothing)
                            e.Handled = True
                        Case Key.Home, Key.End
                            If e.KeyModifiers = KeyModifiers.None Then
                                vm.Viewer.NavigateToEdge(e.Key = Key.End)
                                e.Handled = True
                            End If
                        Case Key.Delete
                            vm.Viewer.DeleteCurrentCommand.Execute(Nothing)
                            e.Handled = True
                        Case Key.F2
                            vm.Viewer.RenameCurrentCommand.Execute(Nothing)
                            e.Handled = True
                        Case Key.Return, Key.Enter
                            ' Im Ordnervergleich auch im Vollbild: das Bild des aktiven Felds
                            ' behalten, die uebrigen der Gruppe loeschen (wie in ViewerView).
                            If vm.Viewer IsNot Nothing AndAlso vm.Viewer.IsFolderCompare AndAlso
                               e.KeyModifiers = KeyModifiers.None Then
                                vm.Viewer.KeepFocusedComparePaneDeleteOthers()
                                e.Handled = True
                            End If
                        Case Key.I
                            ' I und STRG+I schalten das Infopanel im Vollbild (der Befehl des
                            ' Betrachters leitet dort auf den eigenen Schalter um). Die Ansicht sieht
                            ' im Vollbild keine Tasten, deshalb steht es hier.
                            ' Mit Zusatztaste: STRG, auf macOS auch die Befehlstaste (das primaere
                            ' Kuerzel dort); HasApplicationModifier allein kennt nur STRG.
                            Dim withShortcutModifier = (PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) OrElse
                                                        PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers)) AndAlso
                                                       Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                                                       Not e.KeyModifiers.HasFlag(KeyModifiers.Alt)
                            If e.KeyModifiers = KeyModifiers.None OrElse withShortcutModifier Then
                                vm.Viewer?.ToggleInfoSidebarCommand.Execute(Nothing)
                                e.Handled = True
                            End If
                    End Select
                    Return
                End If

                ' STRG+SHIFT+C und STRG+SHIFT+V im Betrachter: die Anpassungen des gezeigten Bildes
                ' kopieren und die kopierten darauf einfügen, wie in Galerie und Editor.
                If vm.CurrentMode = AppMode.Viewer AndAlso vm.Viewer IsNot Nothing AndAlso
                   PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) AndAlso e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                   Not PlatformShortcutService.IsInputFieldSource(e.Source) Then
                    If e.Key = Key.C Then
                        e.Handled = True
                        vm.Viewer.CopyAdjustmentsCurrentCommand.Execute(Nothing)
                        Return
                    ElseIf e.Key = Key.V Then
                        e.Handled = True
                        vm.Viewer.PasteAdjustmentsCurrentCommand.Execute(Nothing)
                        Return
                    End If
                End If

                ' In einem Textfeld (Stichwort, Name einer Person) gelten beide dem Text.
                If vm.CurrentMode = AppMode.Viewer AndAlso Not PlatformShortcutService.IsTextFieldSource(e.Source) Then
                    Select Case e.Key
                        Case Key.Delete
                            vm.Viewer.DeleteCurrentCommand.Execute(Nothing)
                            e.Handled = True
                            Return
                        Case Key.F2
                            vm.Viewer.RenameCurrentCommand.Execute(Nothing)
                            e.Handled = True
                            Return
                    End Select
                End If

                If vm.CurrentMode = AppMode.Gallery AndAlso PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) AndAlso Not PlatformShortcutService.IsInputFieldSource(e.Source) Then
                    Select Case e.Key
                        Case Key.A
                            vm.Gallery?.SelectAllVisible()
                            e.Handled = True
                            Return
                        ' e.Handled MUSS vor dem Await stehen. Dieser Handler läuft in der Tunnel-Phase, also
                        ' VOR der Galerie - aber ein Await gibt die Kontrolle an die Ereignisweiterleitung zurück,
                        ' und die sieht dann ein noch UNbehandeltes Ereignis. Die Galerie hat einen eigenen
                        ' Ctrl+V-Handler: das Einfügen lief dadurch zweimal, und jedes markierte Bild landete als
                        ' "Kopie" UND "Kopie 2" im Ordner.
                        Case Key.C
                            e.Handled = True
                            ' MIT SHIFT: die Anpassungen des markierten Bildes in die Ablage, derselbe
                            ' Befehl wie "Anpassungen kopieren" im Kontextmenü. Ohne SHIFT bleiben es
                            ' die Dateien selbst.
                            If e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                                vm.Gallery?.CopyAdjustmentsCommand.Execute(Nothing)
                                Return
                            End If
                            Await CopyGallerySelectionToClipboard(vm, False)
                            Return
                        Case Key.X
                            e.Handled = True
                            Await CopyGallerySelectionToClipboard(vm, True)
                            Return
                        Case Key.V
                            e.Handled = True
                            ' MIT SHIFT: die kopierten Anpassungen auf die ganze Auswahl.
                            If e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                                vm.Gallery?.PasteAdjustmentsCommand.Execute(Nothing)
                                Return
                            End If
                            Await PasteClipboardIntoGallery(vm)
                            Return
                    End Select
                End If

                If vm.CurrentMode = AppMode.Editor AndAlso PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) AndAlso e.Key = Key.S Then
                    If PlatformShortcutService.IsMacOS AndAlso
                       e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                        vm.Editor.SaveAsCommand.Execute(Nothing)
                    ElseIf vm.Editor.CanSaveInPlace Then
                        vm.Editor.SaveCommand.Execute(Nothing)
                    Else
                        vm.Editor.SaveAsCommand.Execute(Nothing)
                    End If
                    e.Handled = True
                    Return
                End If

                If e.Key = Key.Escape Then
                    ' ZUERST das, was gerade LÄUFT - und zwar hier im Fenster-Tunnel, nicht in der
                    ' Ansicht. Der Tunnel feuert vor jedem Handler der Ansicht; stünde die Abfrage
                    ' nur im Editor, käme Esc dort nie an, und die Zeile darunter verließe stattdessen
                    ' den Editor. Genau so war es: die Pipette liess sich nicht abbrechen, und der
                    ' Abbruch eines Modelllaufs waere ebenso ins Leere gelaufen.
                    '
                    ' Die Reihenfolge ist die der Dringlichkeit: ein Modelllauf rechnet Minuten,
                    ' eine Pipette wartet auf einen Klick. ALLES Weitere im Editor (Pfad, offene
                    ' Verzerrung, laufender Zug, Abwählen, Auswahl aufheben) gehört danach dem
                    ' Editor selbst. Der Fenster-Tunnel darf es nicht mit einem voreiligen
                    ' BackToViewer verschlucken.
                    If vm.CurrentMode = AppMode.Editor AndAlso vm.Editor IsNot Nothing Then
                        If vm.Editor.CanCancelBusy Then
                            vm.Editor.RequestBusyCancel()
                            e.Handled = True
                            Return
                        End If
                        ' Gilt fuer JEDE Pipette - die im Farbmischer, die an den Farbraedern und die
                        ' der Farbfelder: sie alle laufen ueber denselben Zustand im ViewModel.
                        If vm.Editor.IsPickingColorFromImage Then
                            vm.Editor.CancelColorPick()
                            e.Handled = True
                            Return
                        End If
                    End If
                    If vm.CurrentMode = AppMode.Editor Then
                        ' Nicht als behandelt markieren: der Eventweg läuft weiter durch EditorView.
                        ' Dort wird Schritt für Schritt abgebrochen bzw. abgewählt; erst wenn nichts
                        ' mehr offen ist, ruft der Editor selbst BackToViewer (mit Speicherabfrage).
                        Return
                    ElseIf vm.CurrentMode = AppMode.Viewer Then
                        vm.Viewer.BackToGalleryCommand.Execute(Nothing)
                        e.Handled = True
                    ElseIf vm.CurrentMode = AppMode.Settings Then
                        Dim settingsView As Control = Nothing
                        If _modeViews.TryGetValue(vm.Settings, settingsView) AndAlso
                           TryCast(settingsView, SettingsView)?.ClearSearch() Then
                            ' Erst der naechste Druck schliesst die Einstellungen.
                            _escapePressUsed = True
                        Else
                            vm.Settings.CancelCommand.Execute(Nothing)
                        End If
                        e.Handled = True
                    End If
                End If
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("MainWindow.OnWindowKeyDown", ex)
            End Try
        End Sub

        ''' <summary>Steht im Betrachter der Zuschneiderahmen oder wird er gerade gespeichert, gilt kein
        ''' Kuerzel des Fensters: sie loeschen, benennen um, drehen, bewerten oder wechseln die Ansicht.
        ''' Mit dem Rahmen bekommt die Ansicht die Taste (Zoom, Verschieben, ENTER); ESC verwirft nur ihn.
        ''' Waehrend des Speicherns bleibt jede Taste ohne Wirkung. True, wenn hier Schluss ist.</summary>
        Private Function HandleKeyWhileCropping(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            Dim viewer = vm.Viewer
            If vm.CurrentMode <> AppMode.Viewer OrElse vm.IsFullscreen OrElse viewer Is Nothing Then Return False
            If Not viewer.IsCropping AndAlso Not viewer.IsSavingCrop Then Return False
            ' Das Schliessen wartet selbst auf das Speichern, und die Hilfe aendert nichts.
            If PlatformShortcutService.IsMacOS AndAlso e.KeyModifiers = KeyModifiers.Meta AndAlso
               (e.Key = Key.Q OrElse e.Key = Key.W) Then Return False
            If e.Key = Key.F1 AndAlso e.KeyModifiers = KeyModifiers.None AndAlso Not viewer.IsSavingCrop Then Return False

            If e.Key = Key.Escape Then
                viewer.CancelCrop()
                e.Handled = True
                Return True
            End If
            If PlatformShortcutService.IsInputFieldSource(e.Source) Then Return True
            If e.Key = Key.Return OrElse e.Key = Key.Enter Then _cropEnterTick = Environment.TickCount64
            If viewer.IsSavingCrop Then
                e.Handled = True
            ElseIf e.Key = Key.Delete OrElse e.Key = Key.F2 OrElse e.Key = Key.F11 Then
                viewer.HintFinishCropFirst()
                e.Handled = True
            End If
            Return True
        End Function

        ''' <summary>Ist dieses ENTER noch das gehaltene oder doppelte vom Uebernehmen des Zuschnitts? Dann
        ''' bestaetigt es die Rueckfrage nicht. Jede Wiederholung verlaengert die Frist; das Loslassen
        ''' zaehlt nicht, weil X11 bei gehaltener Taste auch das meldet.</summary>
        Private Function SwallowsCropEnter() As Boolean
            Dim now = Environment.TickCount64
            If _cropEnterTick = 0 OrElse now - _cropEnterTick > CropEnterRepeatMs Then
                _cropEnterTick = 0
                Return False
            End If
            _cropEnterTick = now
            Return True
        End Function

        Private Async Function CopyGallerySelectionToClipboard(vm As MainWindowViewModel, cut As Boolean) As Task
            Dim gallery = vm.Gallery
            If gallery Is Nothing Then Return

            ' Tastatur-Kopieren/-Ausschneiden folgt derselben Serienregel wie Toolbar,
            ' Kontextmenü und Ziehen: die sichtbare Serienkachel vertritt alle Aufnahmen.
            Dim paths = gallery.GetPathsForTransfer()
            gallery.StoreClipboardPaths(paths, cut)
            Await ClipboardPathService.CopyPathsAsync(Clipboard, StorageProvider, paths, cut)
        End Function

        Private Async Function PasteClipboardIntoGallery(vm As MainWindowViewModel) As Task
            Dim gallery = vm.Gallery
            If gallery Is Nothing OrElse String.IsNullOrEmpty(gallery.CurrentFolder) Then Return

            Dim clipboardData = Await ClipboardPathService.ReadPathDataAsync(Clipboard)
            If clipboardData.Paths.Count > 0 Then
                Await gallery.PastePathsIntoFolderAsync(clipboardData.Paths, gallery.CurrentFolder, clipboardData.IsCut)
            ElseIf clipboardData.ClipboardWasReadable Then
                Return
            Else
                Await gallery.PasteIntoFolderAsync(gallery.CurrentFolder)
            End If
        End Function

        Private Sub OnWindowPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm Is Nothing OrElse Not vm.IsFullscreen Then Return

            If e.GetCurrentPoint(Me).Properties.IsRightButtonPressed Then
                vm.ExitFullscreen()
                e.Handled = True
            End If
        End Sub
    End Class

End Namespace
