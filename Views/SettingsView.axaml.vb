Imports Avalonia.Controls
Imports Avalonia.Controls.Primitives
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Platform.Storage
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports System.Diagnostics
Imports System.Linq
Imports FerrumPix.ViewModels

Namespace Views

    Public Class SettingsView
        Inherits UserControl
        Implements IModeView

        ''' <summary>Beim Erscheinen den Fokus holen, sonst ist Escape tot - dieselbe Falle wie in
        ''' der Personenverwaltung: ein KeyDown an einer Ansicht laeuft nur, wenn der Fokus in ihrem
        ''' Teilbaum sitzt. Geoeffnet wird von einem Knopf ausserhalb, und dort blieb er auch.
        ''' Ueber den Dispatcher, weil beim Anhaengen das Layout noch nicht steht.
        '''
        ''' Nur wenn die Einstellungen wirklich offen sind: eine Seite, die gebaut wird, waehrend ein
        ''' anderer Modus vorn ist, darf ihm nicht die Tastatur wegnehmen.</summary>
        Private Sub OnAttachedFocus(sender As Object, e As EventArgs)
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    Dim host = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
                    If host Is Nothing OrElse host.CurrentMode = AppMode.Settings Then Me.Focus()
                End Sub)
        End Sub

        ''' <summary>Jedes weitere Betreten, auch das erste nach dem Vorabbau.</summary>
        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            ResetSettingsScrollPosition()
            Avalonia.Threading.Dispatcher.UIThread.Post(Sub()
                                                            ResetSettingsScrollPosition()
                                                            Me.Focus()
                                                        End Sub,
                                                        Avalonia.Threading.DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Die Ansicht bleibt beim Moduswechsel im Baum. Ohne ausdrueckliches Zuruecksetzen
        ''' oeffnet sie sich daher an der Stelle der letzten Sitzung statt bei „Allgemein“.</summary>
        Private Sub ResetSettingsScrollPosition()
            Dim scroll = Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")
            If scroll IsNot Nothing Then scroll.Offset = New Avalonia.Vector(scroll.Offset.X, 0)
        End Sub

        ''' <summary>Ein Flyout entsteht erst beim Oeffnen aus seinem Template und ist beim
        ''' einmaligen Durchlauf ueber das Fenster noch nicht da. Ohne diesen Einstieg bleibt sein
        ''' Inhalt in der Ausgangssprache stehen, waehrend die uebrige Oberflaeche umgeschaltet
        ''' hat.</summary>
        Private Sub OnLocalizedFlyoutOpened(sender As Object, e As EventArgs)
            LocalizeFlyoutContent(sender)
        End Sub

        ''' <summary>Dasselbe fuer ein MenuFlyout, das seine Eintraege NICHT als Content traegt,
        ''' sondern als Items - der Weg oben findet dort nichts und liess beide Aktionsmenues des
        ''' Katalogbereichs in der Ausgangssprache stehen (Nutzerbefund). Die Mechanik steht in
        ''' <see cref="LocalizationService.ApplyToMenuFlyout"/>, damit die Diagnose sie messen
        ''' kann.</summary>
        Friend Sub OnLocalizedMenuFlyoutOpened(sender As Object, e As EventArgs)
            LocalizationService.ApplyToMenuFlyout(TryCast(sender, MenuFlyout))
        End Sub

        ''' <summary>Eine Listenzeile entsteht erst aus dem DataTemplate und meist erst NACH dem
        ''' Sprachdurchlauf ueber das Fenster. Jede neu materialisierte Zeile uebersetzt deshalb
        ''' ihren eigenen Teilbaum - ueber BEIDE Baeume, siehe
        ''' <see cref="LocalizationService.ApplyToMaterialized"/>.</summary>
        Friend Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As Avalonia.VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Avalonia.Visual)
            If itemRoot IsNot Nothing Then LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

        ' Die Abschnitte entstehen zur Laufzeit
        '
        ' Die Seite traegt nur die Rahmen der Abschnitte, gruppiert nach Kategorien (siehe
        ' SettingsView.axaml). Ihr Inhalt ist je Abschnitt ein eigenes UserControl unter
        ' Views/Settings. Die Abschnitte der gezeigten Kategorie entstehen sofort, die uebrigen
        ' danach im Leerlauf, je Abschnitt ein Schritt mit Hintergrundvorrang: Eingabe und Zeichnen
        ' gehen vor, die Seite bleibt bedienbar. Vorher war es eine XAML von ueber viertausend
        ' Zeilen, die beim ersten Oeffnen auf einmal entstand, rund eine Sekunde.
        '
        ' Sichtbar ist immer nur eine Kategorie; deren Abschnitte stehen vollstaendig, bevor sie
        ' erscheint, es waechst also nichts unter dem Blick nach. Die Suche, ein Sprung zu einer
        ' Einstellung und die beiden Sammelansichten bauen den Rest sofort.

        ''' <summary>Name des Rahmens in SettingsView.axaml und wie sein Inhalt entsteht, in der
        ''' Reihenfolge der Seite (und damit des Aufbaus im Leerlauf).</summary>
        Private Shared ReadOnly SectionFactories As (Name As String, Create As Func(Of Control))() = {
            ("AboutSection", Function() New Settings.AboutSectionView()),
            ("GeneralSection", Function() New Settings.GeneralSectionView()),
            ("AppearanceSection", Function() New Settings.AppearanceSectionView()),
            ("InputSection", Function() New Settings.InputSectionView()),
            ("EditorSection", Function() New Settings.EditorSectionView()),
            ("FilmstripSection", Function() New Settings.FilmstripSectionView()),
            ("TitleBarSection", Function() New Settings.TitleBarSectionView()),
            ("InfoPanelSection", Function() New Settings.InfoPanelSectionView()),
            ("GallerySection", Function() New Settings.GallerySectionView()),
            ("ViewerSection", Function() New Settings.ViewerSectionView()),
            ("RawSection", Function() New Settings.RawSectionView()),
            ("DisplayColorSection", Function() New Settings.DisplayColorSectionView()),
            ("OutputSection", Function() New Settings.OutputSectionView()),
            ("CatalogSection", Function() New Settings.CatalogSectionView()),
            ("ModelsSection", Function() New Settings.ModelsSectionView()),
            ("ExtensionsSection", Function() New Settings.ExtensionsSectionView()),
            ("MapSection", Function() New Settings.MapSectionView()),
            ("PeopleSection", Function() New Settings.PeopleSectionView()),
            ("AutoKeywordsSection", Function() New Settings.AutoKeywordsSectionView()),
            ("ResourcesSection", Function() New Settings.ResourcesSectionView()),
            ("ExternalProgramsSection", Function() New Settings.ExternalProgramsSectionView()),
            ("ImmichSection", Function() New Settings.ImmichSectionView()),
            ("NextcloudSection", Function() New Settings.NextcloudSectionView()),
            ("PerformanceSection", Function() New Settings.PerformanceSectionView()),
            ("UsersSection", Function() New Settings.UsersSectionView()),
            ("ShortcutsSection", Function() New Settings.ShortcutsSectionView()),
            ("TechnologySection", Function() New Settings.TechnologySectionView())
        }

        ''' <summary>Die Abschnitte, deren Inhalt schon steht.</summary>
        Private ReadOnly _builtSections As New HashSet(Of String)(StringComparer.Ordinal)
        Private _sectionStepPosted As Boolean = False

        ''' <summary>Sind alle Abschnitte da? Fuer die Diagnose und die Suche.</summary>
        Public ReadOnly Property AllSectionsBuilt As Boolean
            Get
                Return _builtSections.Count >= SectionFactories.Length
            End Get
        End Property

        ''' <summary>Baut einen Abschnitt, falls er noch fehlt: Inhalt erzeugen, in seinen Rahmen
        ''' setzen, uebersetzen.</summary>
        Private Sub BuildSection(sectionName As String)
            If _builtSections.Contains(sectionName) Then Return
            Dim index = Array.FindIndex(SectionFactories, Function(f) String.Equals(f.Name, sectionName, StringComparison.Ordinal))
            If index < 0 Then Return
            _builtSections.Add(sectionName)
            Dim frame = Me.FindControl(Of Border)(sectionName)
            If frame Is Nothing Then
                DiagnosticLogService.LogAlways("Settings.Section", $"Rahmen fehlt: {sectionName}")
                Return
            End If
            Dim content As Control = Nothing
            PerformanceTraceService.Measure("Einstellungen: Abschnitt bauen",
                Sub()
                    content = SectionFactories(index).Create()
                    frame.Child = content
                    LocalizationService.ApplyTo(content)
                End Sub)
            ' Was erst beim Layout aus Vorlagen entsteht, kennt der Durchlauf oben noch nicht. Danach
            ' die Mac-Schreibweise der Tastennamen, in derselben Reihenfolge wie im Fenster
            ' (MainWindow.ApplyLocalization): der dortige Durchlauf lief, bevor es diesen Abschnitt gab.
            Dim built = content
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    LocalizationService.ApplyToVisualTree(built)
                    PlatformShortcutService.ApplyMacPresentation(built)
                End Sub,
                Avalonia.Threading.DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Baut alle noch fehlenden Abschnitte, sofort. Fuer die Suche, die ueber alle
        ''' Kategorien filtert, fuer die Sammelansichten und fuer die Diagnose.</summary>
        Public Sub EnsureAllSectionsBuilt()
            For Each entry In SectionFactories
                BuildSection(entry.Name)
            Next
        End Sub

        ''' <summary>Stellt den naechsten Schritt des Aufbaus an, mit Hintergrundvorrang. Gebaut
        ''' wird der erste noch fehlende Abschnitt in der Reihenfolge der Seite.</summary>
        Private Sub ScheduleNextSectionStep()
            If AllSectionsBuilt OrElse _sectionStepPosted Then Return
            _sectionStepPosted = True
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    _sectionStepPosted = False
                    For Each entry In SectionFactories
                        If _builtSections.Contains(entry.Name) Then Continue For
                        BuildSection(entry.Name)
                        Exit For
                    Next
                    ScheduleNextSectionStep()
                End Sub,
                Avalonia.Threading.DispatcherPriority.Background)
        End Sub

        Private Sub InitializeSections()
            ' Die erste Kategorie gehoert zum ersten Bild der Seite.
            ShowCategory(DefaultCategory)
            ' Der Rest beginnt, sobald die Seite im Fenster haengt.
            AddHandler Me.AttachedToVisualTree, Sub(s, e) ScheduleNextSectionStep()
            AddHandler LocalizationService.LanguageChanged, AddressOf OnLanguageChangedRefreshNavigation
            InitializeSidebarWidth()
        End Sub

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            InitializeSections()
            AddHandler Me.AttachedToVisualTree, AddressOf OnAttachedFocus
            AddHandler Loaded, AddressOf HandleLoaded
            ' Die Bildschirme kennt erst das offene Fenster, und sie koennen wechseln, waehrend die
            ' Seite verborgen ist. Deshalb beim Zeigen neu, und wenn ein Bildschirm kommt oder geht.
            AddHandler Me.PropertyChanged,
                Sub(s, e)
                    If e.Property Is IsVisibleProperty AndAlso IsVisible Then TryCast(DataContext, SettingsViewModel)?.RefreshDisplayProfiles()
                End Sub
            AddHandler DisplayProfileService.Changed,
                Sub(s, e) TryCast(DataContext, SettingsViewModel)?.RefreshDisplayProfiles()
            AddHandler DataContextChanged, AddressOf OnDataContextChangedAccess
        End Sub

        Private _accessVm As SettingsViewModel

        ''' <summary>Haengt sich an "Speichern ist am Zugang gescheitert", "auf Vorgaben
        ''' zurueckgesetzt" und "diese Einstellung zeigen" des jeweiligen ViewModels.</summary>
        Private Sub OnDataContextChangedAccess(sender As Object, e As EventArgs)
            If _accessVm IsNot Nothing Then
                RemoveHandler _accessVm.AccessNeedsAttention, AddressOf OnAccessNeedsAttention
                RemoveHandler _accessVm.DefaultsRestored, AddressOf OnDefaultsRestored
                RemoveHandler _accessVm.EntryRequested, AddressOf OnEntryRequested
            End If
            _accessVm = TryCast(DataContext, SettingsViewModel)
            If _accessVm IsNot Nothing Then
                AddHandler _accessVm.AccessNeedsAttention, AddressOf OnAccessNeedsAttention
                AddHandler _accessVm.DefaultsRestored, AddressOf OnDefaultsRestored
                AddHandler _accessVm.EntryRequested, AddressOf OnEntryRequested
                OnEntryRequested(_accessVm, EventArgs.Empty)
            End If
        End Sub

        ''' <summary>"Speichern" konnte den Zugang nicht uebernehmen: zur Benutzerverwaltung rollen,
        ''' wo die Meldung steht. Wie ein Klick links, also erst deren Kategorie zeigen. Eine
        ''' laufende Suche koennte den Abschnitt verbergen; sie wird geleert, und weil die Suche
        ''' ueber den Dispatcher filtert, rollt der zweite Schritt erst danach.</summary>
        Private Sub OnAccessNeedsAttention(sender As Object, e As EventArgs)
            Dim box = Me.FindControl(Of TextBox)("SettingsSearchBox")
            If box IsNot Nothing AndAlso Not String.IsNullOrEmpty(box.Text) Then box.Text = ""
            Dim scrollToUsers As Action =
                Sub()
                    ShowCategoryOf("UsersSection")
                    Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")?.UpdateLayout()
                    ScrollSectionToTop("UsersSection")
                End Sub
            scrollToUsers()
            Avalonia.Threading.Dispatcher.UIThread.Post(scrollToUsers, Avalonia.Threading.DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Eine Erweiterungsdatei waehlen und aufnehmen. Der Auswahldialog haengt am
        ''' TopLevel, deshalb hier und nicht im ViewModel.</summary>
        Friend Async Sub OnInstallExtensionClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(topLevel,New FilePickerOpenOptions With {
                    .Title = LocalizationService.T("Erweiterung laden"),
                    .AllowMultiple = True,
                    .FileTypeFilter = {New FilePickerFileType(LocalizationService.T("Erweiterungen")) With {.Patterns = {"*.json", "*.JSON"}}}
                })
                If files Is Nothing Then Return
                For Each file In files
                    Dim path = file?.Path?.LocalPath
                    If Not String.IsNullOrEmpty(path) Then vm.InstallExtension(path)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.InstallExtension", ex)
            End Try
            e.Handled = True
        End Sub

        ''' <summary>Ein ICC-Profil fuer einen Bildschirm waehlen. Der Auswahldialog haengt am
        ''' TopLevel, deshalb hier und nicht im ViewModel.</summary>
        Friend Async Sub OnChooseDisplayProfileClick(sender As Object, e As RoutedEventArgs)
            Dim row = TryCast(TryCast(sender, Control)?.DataContext, DisplayProfileRow)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If row Is Nothing OrElse vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(topLevel,New FilePickerOpenOptions With {
                    .Title = LocalizationService.T("ICC-Profil des Bildschirms wählen"),
                    .AllowMultiple = False,
                    .FileTypeFilter = {New FilePickerFileType("ICC") With {.Patterns = {"*.icc", "*.icm", "*.ICC", "*.ICM"}}}
                })
                Dim path = files?.FirstOrDefault()?.Path?.LocalPath
                If String.IsNullOrEmpty(path) Then Return
                vm.SetDisplayProfile(row.ScreenKey, path)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.DisplayProfile", ex)
            End Try
        End Sub

        Private ReadOnly _search As New SettingsSearch()

        ''' <summary>Die Ansicht wird nur ein- und ausgeblendet, nicht neu gebaut. Eine Suche vom
        ''' letzten Mal stuende sonst beim naechsten Oeffnen noch da, und die Seite saehe halb leer
        ''' aus, ohne dass man wuesste, warum. Geoeffnet wird immer bei der ersten Kategorie.</summary>
        Protected Overrides Sub OnPropertyChanged(change As Avalonia.AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is IsVisibleProperty AndAlso IsVisible Then
                Dim box = Me.FindControl(Of TextBox)("SettingsSearchBox")
                If box IsNot Nothing AndAlso Not String.IsNullOrEmpty(box.Text) Then box.Text = ""
                ShowCategory(DefaultCategory)
                ResetSettingsScrollPosition()
            End If
        End Sub

        ''' <summary>Das X im Suchfeld: leert es und gibt den Fokus zurueck, damit gleich neu
        ''' getippt werden kann.</summary>
        Public Sub OnSettingsSearchClearClick(sender As Object, e As RoutedEventArgs)
            Dim box = Me.FindControl(Of TextBox)("SettingsSearchBox")
            If box Is Nothing Then Return
            box.Text = ""
            box.Focus()
            e.Handled = True
        End Sub

        Public Sub OnSettingsSearchChanged(sender As Object, e As TextChangedEventArgs)
            ApplySettingsSearch(TryCast(sender, TextBox)?.Text)
        End Sub

        ''' <summary>Filtert die Seite (siehe <see cref="SettingsSearch"/>) und rollt nach oben,
        ''' damit der erste Treffer zu sehen ist. Gesucht wird in ALLEN Kategorien: mit dem ersten
        ''' Zeichen stehen alle untereinander, jede mit ihrem Titel, und was nicht trifft, klappt weg.
        ''' Mit leerem Feld kommt die zuletzt gewaehlte Kategorie zurueck.</summary>
        Private Sub ApplySettingsSearch(query As String)
            Dim sectionsPanel = Me.FindControl(Of StackPanel)("SettingsSectionsPanel")
            Dim navPanel = Me.FindControl(Of StackPanel)("SettingsNavPanel")
            If sectionsPanel Is Nothing Then Return
            Dim searching = Not String.IsNullOrWhiteSpace(query)
            ' Gefiltert wird Zeile fuer Zeile im gebauten Baum; ein noch leerer Rahmen fiele als
            ' "kein Treffer" weg. Mit dem ersten Zeichen deshalb den Rest bauen.
            If searching Then EnsureAllSectionsBuilt()
            _searchActive = searching

            Dim categories = CategoryPanels().ToList()
            If searching Then
                For Each panel In categories
                    panel.IsVisible = Not IsSpecialCategory(panel)
                Next
                Dim header = Me.FindControl(Of Border)("SettingsCategoryHeader")
                If header IsNot Nothing Then header.IsVisible = False
            End If

            Dim sections = categories.Where(Function(p) Not IsSpecialCategory(p)).
                SelectMany(Function(p) p.Children.OfType(Of Border)()).
                Where(Function(b) b.Classes.Contains("section")).ToList()
            ' Ein Eintrag links steht fuer eine ganze Kategorie: trifft sein Name, bleibt sie ganz
            ' stehen, und er verschwindet erst, wenn keiner ihrer Abschnitte etwas zeigt.
            Dim navigation = Function(section As Border) As Control
                                 Dim category = TryCast(section.Parent, StackPanel)
                                 If navPanel Is Nothing OrElse category Is Nothing Then Return Nothing
                                 Return navPanel.Children.OfType(Of Button)().FirstOrDefault(
                                     Function(b) String.Equals(TryCast(b.Tag, String), category.Name, StringComparison.Ordinal))
                             End Function
            Dim shown = _search.Apply(sections, navigation, query)

            If searching Then
                ' Kategorien ohne Treffer ganz weg, sonst haelt ihr leerer Behaelter den Abstand der
                ' Liste; ueber denen mit Treffern steht ihr Titel.
                For Each panel In categories
                    If IsSpecialCategory(panel) Then Continue For
                    Dim anyShown = panel.Children.OfType(Of Border)().Any(Function(b) b.Classes.Contains("section") AndAlso b.IsVisible)
                    panel.IsVisible = anyShown
                    SetCategoryTitleVisible(panel, anyShown)
                Next
                ' Die Sammelansichten tragen nur Verweise und keine Treffer.
                For Each button In If(navPanel?.Children.OfType(Of Button)(), Enumerable.Empty(Of Button)())
                    Dim panel = categories.FirstOrDefault(Function(p) String.Equals(p.Name, TryCast(button.Tag, String), StringComparison.Ordinal))
                    If panel IsNot Nothing AndAlso IsSpecialCategory(panel) Then button.IsVisible = False
                Next
            Else
                For Each panel In categories
                    SetCategoryTitleVisible(panel, False)
                Next
                For Each button In If(navPanel?.Children.OfType(Of Button)(), Enumerable.Empty(Of Button)())
                    button.IsVisible = True
                Next
                ShowCategory(_currentCategory)
                ' Sprache oder Schriftgrad koennen sich waehrend der Suche geaendert haben; gemessen
                ' wird dann erst jetzt, wo wieder jeder Eintrag links zu sehen ist.
                ScheduleSidebarWidth()
            End If

            Dim empty = Me.FindControl(Of TextBlock)("SettingsSearchEmpty")
            If empty IsNot Nothing Then empty.IsVisible = (shown = 0)
            Dim sv = Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")
            If sv IsNot Nothing Then sv.Offset = New Avalonia.Vector(sv.Offset.X, 0)
        End Sub

        Private Sub HandleLoaded(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
            Dim screens As New List(Of String)()
            If topLevel IsNot Nothing AndAlso topLevel.Screens IsNot Nothing AndAlso topLevel.Screens.All IsNot Nothing Then
                For Each screen As Avalonia.Platform.Screen In topLevel.Screens.All
                    Dim name = If(screen Is Nothing, "", screen.DisplayName)
                    If String.IsNullOrWhiteSpace(name) Then Continue For
                    If screens.Contains(name) Then Continue For
                    screens.Add(name)
                Next
            End If
            vm?.RefreshApplicationScaleScreens(screens)
            ' Auch die Bildschirmprofile: die Seite entsteht beim ersten Betreten bereits sichtbar,
            ' der Wechsel von IsVisible oben kommt dann nie. Ohne diesen Aufruf stand dort "Keine
            ' Bildschirme erkannt", bis das Fenster einmal verschoben wurde.
            vm?.RefreshDisplayProfiles()

        End Sub


        Friend Async Sub OnBrowseGalleryStartupFolderClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel,New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Startordner der Galerie wählen"),
                    .AllowMultiple = False,
                    .SuggestedStartLocation = Await FolderPickerStart.ForPathAsync(topLevel, vm.GalleryStartupCustomFolder)
                })
                Dim folder = folders?.FirstOrDefault()
                If folder IsNot Nothing Then
                    Dim path = folder.Path.LocalPath
                    If Not String.IsNullOrWhiteSpace(path) Then
                        vm.GalleryStartupCustomFolder = path
                        vm.GalleryStartupFolderMode = "Custom"
                    End If
                End If
            Catch
            End Try
            e.Handled = True
        End Sub

        ''' <summary>Das Programm einer Zeile von "Öffnen mit" auswählen. Ein leerer Name wird aus dem
        ''' Dateinamen gefuellt, damit im Menue gleich etwas Lesbares steht.</summary>
        Friend Async Sub OnBrowseOpenWithProgramClick(sender As Object, e As RoutedEventArgs)
            Dim row = TryCast(TryCast(sender, Control)?.DataContext, OpenWithProgramRow)
            If row Is Nothing Then Return
            e.Handled = True
            Try
                Dim path = Await PickProgramFileAsync(LocalizationService.T("Programm wählen"))
                If String.IsNullOrWhiteSpace(path) Then Return
                row.ProgramPath = path
                If String.IsNullOrWhiteSpace(row.Name) Then
                    row.Name = OpenWithService.DisplayName(New OpenWithProgramSettings With {.ProgramPath = path})
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.BrowseOpenWithProgram", ex)
            End Try
        End Sub

        ''' <summary>Setzt den gewaehlten Ordner als Vorlage; Platzhalter haengt man danach selbst an.</summary>
        Friend Async Sub OnBrowseImportTargetClick(sender As Object, e As RoutedEventArgs)
            Dim row = TryCast(TryCast(sender, Control)?.DataContext, ImportTargetRow)
            If row Is Nothing Then Return
            e.Handled = True
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel,New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Zielordner wählen"),
                    .AllowMultiple = False,
                    .SuggestedStartLocation = Await FolderPickerStart.ForPathAsync(topLevel, CardImportService.FixedRootOf(row.Template))
                })
                Dim folder = folders?.FirstOrDefault()
                If folder Is Nothing Then Return
                Dim path = folder.Path.LocalPath
                If Not String.IsNullOrWhiteSpace(path) Then row.Template = path
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.BrowseImportTarget", ex)
            End Try
        End Sub

        Friend Async Sub OnBrowseGmicClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            e.Handled = True
            Try
                Dim path = Await PickProgramFileAsync(LocalizationService.T("gmic_qt wählen"))
                If Not String.IsNullOrWhiteSpace(path) Then vm.GmicQtPath = path
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.BrowseGmic", ex)
            End Try
        End Sub

        ''' <summary>Den Katalog des Referenzprogramms waehlen, der mit den .pp3 und .arp mitgelesen wird.</summary>
        Friend Async Sub OnBrowseForeignCatalogClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(topLevel,New FilePickerOpenOptions With {
                    .Title = LocalizationService.T("Lightroom-Katalog wählen"),
                    .AllowMultiple = False,
                    .FileTypeFilter = {New FilePickerFileType(LocalizationService.T("Lightroom-Katalog")) With {.Patterns = {"*.lrcat"}}}
                })
                Dim path = files?.FirstOrDefault()?.Path?.LocalPath
                If Not String.IsNullOrWhiteSpace(path) Then vm.ForeignCatalogPath = path
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.BrowseForeignCatalog", ex)
            End Try
            e.Handled = True
        End Sub

        ''' <summary>Der Dateiwaehler haengt am TopLevel und ist nur von der View aus erreichbar.</summary>
        Private Async Function PickProgramFileAsync(title As String) As Task(Of String)
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return Nothing
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(topLevel,New FilePickerOpenOptions With {
                    .Title = title,
                    .AllowMultiple = False
                })
                Return files?.FirstOrDefault()?.Path?.LocalPath
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.PickProgram", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Einen Ordner in die Liste des Katalogindex aufnehmen. Der Auswahldialog haengt
        ''' am TopLevel und ist nur von der View aus erreichbar - deshalb hier und nicht im
        ''' ViewModel, genau wie beim Startordner der Galerie darueber.</summary>
        Friend Async Sub OnAddCatalogWatchFolderClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel,New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Ordner zum Indizieren wählen"),
                    .AllowMultiple = True
                })
                If folders Is Nothing Then Return
                For Each folder In folders
                    Dim path = folder?.Path?.LocalPath
                    If Not String.IsNullOrWhiteSpace(path) Then vm.AddCatalogWatchFolder(path)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.AddCatalogWatchFolder", ex)
            End Try
            e.Handled = True
        End Sub

        ''' <summary>Eine Regel fuer den gewaehlten Benutzer (Abschnitt "Benutzer"): ein Ordner aus
        ''' dem Ordnerwaehler, der mit FERRUMPIX_FOLDER_ROOTS nur die Fotoordner zeigt.</summary>
        Friend Async Sub OnAddUserRuleClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel, New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Ordner für die Regel wählen"),
                    .AllowMultiple = True
                })
                If folders Is Nothing Then Return
                For Each folder In folders
                    Dim path = folder?.Path?.LocalPath
                    If Not String.IsNullOrWhiteSpace(path) Then vm.AddUserRule(path)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.AddUserRule", ex)
            End Try
        End Sub

        ''' <summary>Ein anderer Datenordner. Der Ordnerwaehler haengt am TopLevel; Pruefen,
        ''' Rueckfrage und Vormerken macht das ViewModel.</summary>
        Friend Async Sub OnChooseDataFolderClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel,New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Ordner für die Daten von FerrumPix wählen"),
                    .AllowMultiple = False
                })
                Dim path = folders?.FirstOrDefault()?.Path?.LocalPath
                If String.IsNullOrWhiteSpace(path) Then Return
                Await vm.ChangeDataFolderAsync(path)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.ChooseDataFolder", ex)
            End Try
        End Sub

        ''' <summary>Waehlt den weiteren Ordner mit Kameraprofilen (CameraProfileLibrary). Der
        ''' Ordnerwaehler haengt am TopLevel, deshalb hier.</summary>
        Friend Async Sub OnChooseCameraProfileFolderClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim vm = TryCast(DataContext, SettingsViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel, New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Weiteren Ordner mit Kameraprofilen wählen"),
                    .AllowMultiple = False
                })
                Dim path = folders?.FirstOrDefault()?.Path?.LocalPath
                If String.IsNullOrWhiteSpace(path) Then Return
                Await vm.SetCameraProfileExtraFolderAsync(path)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.ChooseCameraProfileFolder", ex)
            End Try
        End Sub

        ''' <summary>Trägt einen Ordner samt allem, was FerrumPix über ihn weiß, auf einen neuen Ort
        ''' um - für den Fall, dass er AUSSERHALB der Anwendung umbenannt oder verschoben wurde.
        ''' Der Ordnerwähler hängt am TopLevel, deshalb hier und nicht im ViewModel.</summary>
        Friend Async Sub OnRelocateCatalogFolderClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            Dim vm = TryCast(DataContext, SettingsViewModel)
            Dim oldPath = TryCast(TryCast(sender, MenuItem)?.Tag, String)
            If vm Is Nothing OrElse String.IsNullOrWhiteSpace(oldPath) Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel,New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Neuer Ort dieses Ordners"),
                    .AllowMultiple = False,
                    .SuggestedStartLocation = Await FolderPickerStart.ForPathAsync(topLevel, oldPath)
                })
                Dim newPath = folders?.FirstOrDefault()?.Path?.LocalPath
                If String.IsNullOrWhiteSpace(newPath) Then Return
                Dim moved = vm.RelocateCatalogFolder(oldPath, newPath)
                ' Gesagt wird, WAS umgezogen ist. "Fertig" allein liesse offen, ob der gewaehlte
                ' Ordner ueberhaupt der richtige war - bei null Zeilen war er es meistens nicht.
                vm.CleanupResultMessage = String.Format(
                    LocalizationService.T("{0} Katalogeinträge und {1} Vorschaubilder umgezogen"),
                    moved.CatalogRows, moved.Thumbnails)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.RelocateCatalogFolder", ex)
            End Try
        End Sub

        ''' <summary>Ein Eintrag links: zeigt seine Kategorie. Waehrend einer Suche stehen alle
        ''' Kategorien mit Treffern untereinander; dann rollt der Eintrag zu den Treffern seiner
        ''' Kategorie, wie frueher zu einem Abschnitt. Eine Sammelansicht beendet die Suche.</summary>
        Public Sub OnSectionNavClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim targetName = TryCast(button?.Tag, String)
            If String.IsNullOrWhiteSpace(targetName) Then Return
            e.Handled = True
            Dim target = Me.FindControl(Of StackPanel)(targetName)
            If _searchActive AndAlso target IsNot Nothing AndAlso Not IsSpecialCategory(target) Then
                Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")?.UpdateLayout()
                ScrollSectionToTop(targetName)
                Return
            End If
            If _searchActive Then
                _currentCategory = targetName
                Dim box = Me.FindControl(Of TextBox)("SettingsSearchBox")
                If box IsNot Nothing Then box.Text = ""
                Return
            End If
            ShowCategory(targetName)
        End Sub

        ''' <summary>Rollt einen Abschnitt oder eine Kategorie an den oberen Rand.
        '''
        ''' Nicht nur fuer die Navigation links: wer in der Personenwand weit unten eine Kachel
        ''' anklickt, bekommt danach eine viel KUERZERE Ansicht - die Rollposition bliebe stehen, und
        ''' auf einmal steht dort der naechste Abschnitt. Deshalb rollt jeder Wechsel innerhalb der
        ''' Personenverwaltung ebenfalls hierher.</summary>
        Private Sub ScrollSectionToTop(sectionName As String)
            ScrollControlToTop(Me.FindControl(Of Control)(sectionName))
        End Sub

        ''' <summary>Fuehrt in die Personenverwaltung. Die liegt nicht mehr hier: in den
        ''' Einstellungen legt man fest, WIE das Programm arbeitet, dort arbeitet man am Bestand.
        ''' Der Knopf steht trotzdem hier, damit niemand suchen muss.</summary>
        Friend Sub OnManagePeopleClick(sender As Object, e As RoutedEventArgs)
            TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)?.OpenPeople()
            e.Handled = True
        End Sub

        Public Sub OnHomepageClick(sender As Object, e As RoutedEventArgs)
            OpenExternalUrl("https://ferrumpix.app")
            e.Handled = True
        End Sub

        Public Sub OnGitHubClick(sender As Object, e As RoutedEventArgs)
            OpenExternalUrl("https://github.com/Bitpainter75/FerrumPix")
            e.Handled = True
        End Sub

        ''' <summary>Der Hinweis neben der Versionsangabe führt zur zuletzt veröffentlichten Fassung.
        ''' Die Adresse steht im Dienst, der auch die Nummer holt - eine zweite Stelle mit derselben
        ''' Adresse liefe irgendwann auseinander.</summary>
        Public Sub OnReleasePageClick(sender As Object, e As RoutedEventArgs)
            e.Handled = True
            ' Unter macOS und fuer die Windows-Pakete aus dem Release laedt der Hinweis die neue
            ' Fassung selbst, wie der in der Fensterleiste.
            Dim main = TryCast(TopLevel.GetTopLevel(Me), MainWindow)
            If SelfUpdateService.IsSupported AndAlso main IsNot Nothing Then
                main.RunSelfUpdate()
                Return
            End If
            OpenExternalUrl(UpdateCheckService.ReleasesAddress)
        End Sub

        ''' <summary>Öffnet den Lizenztext des angeklickten Bestandteils. Die Adresse steht im
        ''' Tag der Schaltfläche, damit die Liste im XAML gepflegt werden kann, ohne hier für
        ''' jeden Eintrag eine eigene Behandlung anzulegen.</summary>
        Public Sub OnLicenseLinkClick(sender As Object, e As RoutedEventArgs)
            Dim url = TryCast(TryCast(sender, Control)?.Tag, String)
            If Not String.IsNullOrWhiteSpace(url) Then OpenExternalUrl(url)
            e.Handled = True
        End Sub

        Private Shared Sub OpenExternalUrl(url As String)
            ShellOpenService.Open(url, "Settings.OpenExternalUrl")
        End Sub

        ''' <summary>Leert die Suche. False, wenn nichts darin stand.</summary>
        Friend Function ClearSearch() As Boolean
            Dim box = Me.FindControl(Of TextBox)("SettingsSearchBox")
            If box Is Nothing OrElse String.IsNullOrEmpty(box.Text) Then Return False
            box.Text = ""
            Return True
        End Function

        Public Shadows Sub OnKeyDown(sender As Object, e As KeyEventArgs)
            If e.Key = Key.Escape Then
                ' Erst die Suche leeren, erst der zweite ESC schliesst die Einstellungen.
                If Not ClearSearch() Then TryCast(DataContext, SettingsViewModel)?.CancelCommand.Execute(Nothing)
                e.Handled = True
                Return
            End If

            ' STRG+F holt die Suche, wie in der Galerie.
            If e.Key = Key.F AndAlso e.KeyModifiers = KeyModifiers.Control Then
                Dim search = Me.FindControl(Of TextBox)("SettingsSearchBox")
                If search IsNot Nothing Then
                    search.Focus()
                    search.SelectAll()
                    e.Handled = True
                End If
                Return
            End If

            If e.KeyModifiers <> KeyModifiers.None Then Return
            Dim sv = Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")
            If sv Is Nothing OrElse sv.Viewport.Height <= 0 Then Return

            ' Bild auf/ab und Pos1/Ende blättern durch die Einstellungsliste. Bedienelemente, die diese
            ' Tasten selbst brauchen (Textfeld, Regler, Auswahlliste), markieren sie als behandelt - das
            ' XAML-Ereignis kommt dann gar nicht erst hier an, der Cursor im Textfeld bleibt also heil.
            ' Eine Bildschirmhöhe minus einer Zeile Überlappung, damit beim Blättern nichts überspringt.
            Dim page = Math.Max(40.0, sv.Viewport.Height - 40.0)
            Select Case e.Key
                ' Die Pfeiltasten schieben zeilenweise. Der Fokus sitzt auf der Ansicht OBERHALB des
                ' ScrollViewers, dessen eigene Tastenbehandlung erreicht ein Tastendruck also nie.
                ' Ein Textfeld bleibt aussen vor: es markiert Hoch/Runter nur als behandelt, wenn
                ' sich der Cursor bewegt, in einer einzeiligen Eingabe also nie - ohne die Ausnahme
                ' liefe die Seite beim Tippen in der Suche davon.
                Case Key.Down, Key.Up
                    If TypeOf e.Source Is TextBox Then Return
                    ScrollSettingsBy(sv, If(e.Key = Key.Down, 50.0, -50.0))
                Case Key.PageDown
                    ScrollSettingsBy(sv, page)
                Case Key.PageUp
                    ScrollSettingsBy(sv, -page)
                Case Key.Home
                    sv.Offset = New Avalonia.Vector(sv.Offset.X, 0)
                Case Key.End
                    ' Die gezeigte Kategorie steht vollstaendig; nur das Vermessen kann noch fehlen.
                    sv.UpdateLayout()
                    sv.Offset = New Avalonia.Vector(sv.Offset.X, Math.Max(0, sv.Extent.Height - sv.Viewport.Height))
                Case Else
                    Return
            End Select
            e.Handled = True
        End Sub

        Private Shared Sub ScrollSettingsBy(sv As ScrollViewer, delta As Double)
            Dim maxOffset = Math.Max(0, sv.Extent.Height - sv.Viewport.Height)
            Dim target = Math.Max(0, Math.Min(maxOffset, sv.Offset.Y + delta))
            sv.Offset = New Avalonia.Vector(sv.Offset.X, target)
        End Sub
    End Class

End Namespace
