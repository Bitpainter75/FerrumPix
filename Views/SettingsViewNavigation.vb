Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Interactivity
Imports Avalonia.Layout
Imports Avalonia.LogicalTree
Imports FerrumPix.Services

Namespace Views

    ''' <summary>Kategorien, Sprungmarken und die beiden Sammelansichten der Einstellungsseite.
    '''
    ''' <para>KATEGORIEN: die Seite (SettingsView.axaml) gruppiert ihre Abschnitte in Behaelter
    ''' (StackPanel.settings-category), je Kategorie einer, und zeigt immer nur einen. Der Eintrag
    ''' links traegt den Namen seines Behaelters im Tag. Was eine Kategorie enthaelt, steht damit an
    ''' genau einer Stelle, im XAML.</para>
    '''
    ''' <para>UNTERKATEGORIEN sind Ueberschriften in den Abschnitten (TextBlock.settings-subcategory).
    ''' Die Sprungmarken oben entstehen aus ihnen, beim Zeigen einer Kategorie, in der Sprache, in
    ''' der die Abschnitte schon stehen. Eine neue Unterkategorie braucht also nur ihre Ueberschrift.</para>
    '''
    ''' <para>DIE SAMMELANSICHTEN "Geänderte Einstellungen" und "Nach Aufgaben" haben keine eigenen
    ''' Bedienelemente: ein Bedienelement hat in Avalonia nur einen Elternteil, und eine zweite
    ''' Fassung jeder Zeile muesste mit der ersten gleich gehalten werden. Sie zeigen Verweise
    ''' (<see cref="SettingsCatalog"/>), ein Klick fuehrt zur Zeile an ihrem festen Ort und laesst
    ''' sie kurz aufleuchten. Ihr Inhalt entsteht bei jedem Zeigen neu.</para></summary>
    Partial Public Class SettingsView

        ''' <summary>Die Kategorie, mit der die Seite oeffnet.</summary>
        Friend Const DefaultCategory As String = "GeneralCategory"
        Private Const ChangedSettingsCategory As String = "ChangedSettingsCategory"
        Private Const TaskViewsCategory As String = "TaskViewsCategory"
        Private Const JumpTargetClass As String = "settings-jump-target"

        Private _currentCategory As String = DefaultCategory
        Private _searchActive As Boolean = False

        ''' <summary>Die deutschen Titel der Eintraege links, gemerkt beim Aufbau, bevor der
        ''' Sprachdurchlauf sie uebersetzt. Der Kopf uebersetzt daraus selbst (Klasse
        ''' no-translate), damit er auch nach einem Sprachwechsel stimmt.</summary>
        Private _categoryTitleSources As Dictionary(Of String, String)

        ''' <summary>Die gerade gewaehlte Kategorie (Name ihres Behaelters). Fuer die Diagnose.</summary>
        Public ReadOnly Property CurrentCategory As String
            Get
                Return _currentCategory
            End Get
        End Property

        ''' <summary>Die Behaelter der Kategorien und Sammelansichten, in der Reihenfolge der Seite.</summary>
        Private Function CategoryPanels() As IEnumerable(Of StackPanel)
            Dim sectionsPanel = Me.FindControl(Of StackPanel)("SettingsSectionsPanel")
            If sectionsPanel Is Nothing Then Return Enumerable.Empty(Of StackPanel)()
            Return sectionsPanel.Children.OfType(Of StackPanel)().
                Where(Function(p) p.Classes.Contains("settings-category") OrElse p.Classes.Contains("settings-special")).ToList()
        End Function

        Private Shared Function IsSpecialCategory(panel As StackPanel) As Boolean
            Return panel IsNot Nothing AndAlso panel.Classes.Contains("settings-special")
        End Function

        Private Shared Sub SetCategoryTitleVisible(panel As StackPanel, visible As Boolean)
            Dim title = panel?.Children.OfType(Of TextBlock)().FirstOrDefault(Function(t) t.Classes.Contains("settings-category-title"))
            If title IsNot Nothing Then title.IsVisible = visible
        End Sub

        Private Function NavigationButtons() As IEnumerable(Of Button)
            Dim navPanel = Me.FindControl(Of StackPanel)("SettingsNavPanel")
            If navPanel Is Nothing Then Return Enumerable.Empty(Of Button)()
            Return navPanel.Children.OfType(Of Button)()
        End Function

        ''' <summary>Der deutsche Titel einer Kategorie, wie er links steht.</summary>
        Private Function CategoryTitleSource(categoryName As String) As String
            If _categoryTitleSources Is Nothing Then
                _categoryTitleSources = New Dictionary(Of String, String)(StringComparer.Ordinal)
                For Each button In NavigationButtons()
                    Dim tag = TryCast(button.Tag, String)
                    Dim caption = button.GetLogicalDescendants().OfType(Of TextBlock)().FirstOrDefault()?.Text
                    If Not String.IsNullOrEmpty(tag) AndAlso Not String.IsNullOrEmpty(caption) Then _categoryTitleSources(tag) = caption
                Next
            End If
            Dim title As String = Nothing
            Return If(_categoryTitleSources.TryGetValue(categoryName, title), title, "")
        End Function

        ''' <summary>Zeigt eine Kategorie: ihre Abschnitte stehen vollstaendig, bevor sie erscheint,
        ''' der Eintrag links ist markiert, oben stehen Titel und Sprungmarken, gerollt wird an den
        ''' Anfang. Eine Sammelansicht wird dabei neu gebaut.</summary>
        Friend Sub ShowCategory(categoryName As String)
            Dim panels = CategoryPanels().ToList()
            Dim target = panels.FirstOrDefault(Function(p) String.Equals(p.Name, categoryName, StringComparison.Ordinal))
            If target Is Nothing Then target = panels.FirstOrDefault(Function(p) String.Equals(p.Name, DefaultCategory, StringComparison.Ordinal))
            If target Is Nothing Then Return
            _currentCategory = target.Name

            If IsSpecialCategory(target) Then
                ' Die Verweise suchen ihre Zeile in der gebauten Seite.
                EnsureAllSectionsBuilt()
                If String.Equals(target.Name, ChangedSettingsCategory, StringComparison.Ordinal) Then
                    BuildChangedSettingsPage(target)
                Else
                    BuildTaskViewsPage(target)
                End If
            Else
                For Each frame In target.Children.OfType(Of Border)().Where(Function(b) b.Classes.Contains("section"))
                    BuildSection(frame.Name)
                Next
            End If

            For Each panel In panels
                panel.IsVisible = Object.ReferenceEquals(panel, target)
                SetCategoryTitleVisible(panel, False)
            Next
            Dim header = Me.FindControl(Of Border)("SettingsCategoryHeader")
            If header IsNot Nothing Then header.IsVisible = True
            UpdateNavigationSelection()
            UpdateCategoryHeader()
            Dim sv = Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")
            If sv IsNot Nothing Then sv.Offset = New Vector(sv.Offset.X, 0)
        End Sub

        ''' <summary>Zeigt die Kategorie, in der ein Abschnitt steht.</summary>
        Private Sub ShowCategoryOf(sectionName As String)
            Dim frame = Me.FindControl(Of Border)(sectionName)
            Dim category = TryCast(frame?.Parent, StackPanel)
            If category Is Nothing Then Return
            If Not String.Equals(category.Name, _currentCategory, StringComparison.Ordinal) OrElse Not category.IsVisible Then
                ShowCategory(category.Name)
            End If
        End Sub

        Private Sub UpdateNavigationSelection()
            For Each button In NavigationButtons()
                button.Classes.Set("active", String.Equals(TryCast(button.Tag, String), _currentCategory, StringComparison.Ordinal))
            Next
        End Sub

        ''' <summary>Titel und Sprungmarken der gezeigten Kategorie. Die Marken sind die
        ''' Ueberschriften der Unterkategorien in ihren sichtbaren Abschnitten, in der Reihenfolge
        ''' der Seite.</summary>
        Private Sub UpdateCategoryHeader()
            Dim title = Me.FindControl(Of TextBlock)("SettingsCategoryTitle")
            If title IsNot Nothing Then title.Text = LocalizationService.T(CategoryTitleSource(_currentCategory))
            Dim jumpPanel = Me.FindControl(Of WrapPanel)("SettingsJumpPanel")
            If jumpPanel Is Nothing Then Return
            jumpPanel.Children.Clear()
            Dim panel = Me.FindControl(Of StackPanel)(_currentCategory)
            Dim headings = SubcategoryHeadings(panel).ToList()
            For Each heading In headings
                Dim button As New Button With {.Content = heading.Text}
                button.Classes.Add("ghost")
                button.Classes.Add(LocalizationService.KeineUebersetzung)
                Dim target = heading
                AddHandler button.Click, Sub(s As Object, e As RoutedEventArgs)
                                             JumpToHeading(target)
                                             e.Handled = True
                                         End Sub
                jumpPanel.Children.Add(button)
            Next
            jumpPanel.IsVisible = headings.Count > 1
        End Sub

        ''' <summary>Die sichtbaren Ueberschriften der Unterkategorien unterhalb eines Behaelters.</summary>
        Private Shared Function SubcategoryHeadings(root As Control) As IEnumerable(Of TextBlock)
            If root Is Nothing Then Return Enumerable.Empty(Of TextBlock)()
            Return root.GetLogicalDescendants().OfType(Of TextBlock)().
                Where(Function(t) t.Classes.Contains(SettingsSearch.SubcategoryClass) AndAlso IsShownWithin(t, root)).ToList()
        End Function

        ''' <summary>Steht ein Element sichtbar in seinem Behaelter? Geprueft wird es selbst und jeder
        ''' Vorfahr bis dorthin, ohne den Behaelter: der ist beim Aufbau einer Sammelansicht oft noch
        ''' verborgen.</summary>
        Private Shared Function IsShownWithin(control As Control, root As Control) As Boolean
            Dim current As Control = control
            While current IsNot Nothing AndAlso Not Object.ReferenceEquals(current, root)
                If Not current.IsVisible Then Return False
                current = TryCast(current.Parent, Control)
            End While
            Return current IsNot Nothing
        End Function

        ''' <summary>Eine Sprungmarke: die erste Unterkategorie eines Abschnitts rollt dessen Rahmen
        ''' nach oben, die uebrigen ihre Ueberschrift.</summary>
        Private Sub JumpToHeading(heading As TextBlock)
            Dim target As Control = heading
            If heading.Classes.Contains("first") Then
                Dim frame = heading.GetLogicalAncestors().OfType(Of Border)().FirstOrDefault(Function(b) b.Classes.Contains("section"))
                If frame IsNot Nothing Then target = frame
            End If
            ScrollControlToTop(target, If(Object.ReferenceEquals(target, heading), 12.0, 0.0))
        End Sub

        ''' <summary>Rollt ein Element an den oberen Rand der Seite, mit etwas Luft darueber.</summary>
        Private Sub ScrollControlToTop(target As Control, Optional margin As Double = 0)
            Dim sv = Me.FindControl(Of ScrollViewer)("SettingsScrollViewer")
            If sv Is Nothing OrElse target Is Nothing Then Return
            sv.UpdateLayout()
            Dim pt = Avalonia.VisualExtensions.TranslatePoint(target, New Point(0, 0), sv)
            If pt.HasValue Then sv.Offset = New Vector(0, Math.Max(0, sv.Offset.Y + pt.Value.Y - margin))
        End Sub

        ''' <summary>Nach einem Sprachwechsel stehen Titel, Marken und Sammelansichten noch in der
        ''' alten Sprache: sie tragen no-translate, weil sie schon uebersetzten Text bekommen. Neu
        ''' gebaut wird nach dem Durchlauf ueber das Fenster.</summary>
        Private Sub OnLanguageChangedRefreshNavigation(sender As Object, e As EventArgs)
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    If _searchActive Then Return
                    Dim panel = Me.FindControl(Of StackPanel)(_currentCategory)
                    If IsSpecialCategory(panel) Then
                        ShowCategory(_currentCategory)
                    Else
                        UpdateCategoryHeader()
                    End If
                End Sub,
                Avalonia.Threading.DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Nach "Auf Standardeinstellungen zurücksetzen": steht gerade "Geänderte
        ''' Einstellungen" da, zeigte sie sonst weiter, was eben zurueckgesetzt wurde. Waehrend einer
        ''' Suche ist sie verborgen und entsteht beim Leeren des Suchfelds ohnehin neu.</summary>
        Private Sub OnDefaultsRestored(sender As Object, e As EventArgs)
            If _searchActive Then Return
            If String.Equals(_currentCategory, ChangedSettingsCategory, StringComparison.Ordinal) Then ShowCategory(_currentCategory)
        End Sub

        ' Breite der Liste links

        ''' <summary>Untergrenze der Liste links, die Breite von vor der Einteilung in Kategorien.</summary>
        Public Const SidebarMinimumWidth As Double = 250
        ''' <summary>Obergrenze: darueber nimmt die Liste der Seite zu viel Platz; dann brechen die
        ''' Eintraege um, statt abgeschnitten zu werden.</summary>
        Public Const SidebarMaximumWidth As Double = 420
        ''' <summary>Luft fuer den Rahmen, den ein Eintrag beim Ueberfahren bekommt (je Seite 1).</summary>
        Private Const SidebarHoverAllowance As Double = 2

        Private _sidebarWidthPosted As Boolean = False

        ''' <summary>Die Breite der Liste folgt dem breitesten Eintrag, GEMESSEN in Sprache, Schrift
        ''' und Schriftgrad von jetzt. Neu gemessen wird, wenn sich an einem Eintrag Text oder Schrift
        ''' aendert (Sprachwechsel, Schriftgrad), beim Anhaengen, nach FontScaleService.Applied und
        ''' nach einer Suche (ApplySettingsSearch).</summary>
        Private Sub InitializeSidebarWidth()
            For Each button In NavigationButtons()
                For Each block In button.GetLogicalDescendants().OfType(Of TextBlock)()
                    AddHandler block.PropertyChanged,
                        Sub(s As Object, e As AvaloniaPropertyChangedEventArgs)
                            If e.Property Is TextBlock.TextProperty OrElse e.Property Is TextBlock.FontSizeProperty OrElse
                               e.Property Is TextBlock.FontFamilyProperty OrElse e.Property Is TextBlock.FontWeightProperty Then
                                ScheduleSidebarWidth()
                            End If
                        End Sub
                Next
            Next
            AddHandler FontScaleService.Applied, Sub(s, e) ScheduleSidebarWidth()
            AddHandler Me.AttachedToVisualTree, Sub(s, e) ScheduleSidebarWidth()
        End Sub

        Private Sub ScheduleSidebarWidth()
            If _sidebarWidthPosted Then Return
            _sidebarWidthPosted = True
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    _sidebarWidthPosted = False
                    UpdateSidebarWidth()
                End Sub,
                Avalonia.Threading.DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Misst jeden Eintrag links ohne Breitengrenze (Symbol, Abstand, Text, Polsterung)
        ''' und setzt die Spalte auf den breitesten plus Polsterung und Rand der Liste, zwischen
        ''' <see cref="SidebarMinimumWidth"/> und <see cref="SidebarMaximumWidth"/>. Passt der
        ''' breiteste nicht unter die Obergrenze, bekommt jeder Text eine Hoechstbreite und bricht um.
        ''' Waehrend einer Suche wird nicht gemessen: ausgeblendete Eintraege haben keine Breite, und
        ''' die Liste wuerde zu schmal. Public fuer die Pruefung, die alle Sprachen durchgeht.</summary>
        Public Sub UpdateSidebarWidth()
            If _searchActive Then Return
            Dim grid = Me.FindControl(Of Grid)("SettingsRootGrid")
            Dim sidebar = Me.FindControl(Of Border)("SettingsSidebar")
            If grid Is Nothing OrElse sidebar Is Nothing OrElse grid.ColumnDefinitions.Count = 0 Then Return
            Dim entries = NavigationButtons().
                Select(Function(b) (Button:=b, Text:=b.GetLogicalDescendants().OfType(Of TextBlock)().FirstOrDefault())).
                Where(Function(x) x.Text IsNot Nothing).ToList()
            If entries.Count = 0 Then Return

            Dim needed = 0.0
            For Each entry In entries
                entry.Text.MaxWidth = Double.PositiveInfinity
                entry.Button.InvalidateMeasure()
                entry.Button.Measure(Size.Infinity)
                needed = Math.Max(needed, entry.Button.DesiredSize.Width)
            Next
            Dim chrome = sidebar.Padding.Left + sidebar.Padding.Right +
                         sidebar.BorderThickness.Left + sidebar.BorderThickness.Right + SidebarHoverAllowance
            Dim width = Math.Min(SidebarMaximumWidth, Math.Max(SidebarMinimumWidth, Math.Ceiling(needed + chrome)))
            If needed + chrome > SidebarMaximumWidth Then
                For Each entry In entries
                    ' Was der Knopf ausser dem Text braucht: Symbol, Abstand, Polsterung.
                    Dim besides = Math.Max(0, entry.Button.DesiredSize.Width - entry.Text.DesiredSize.Width)
                    entry.Text.MaxWidth = Math.Max(40, width - chrome - besides)
                Next
            End If
            Dim column = grid.ColumnDefinitions(0)
            If column.Width.IsAbsolute AndAlso Math.Abs(column.Width.Value - width) < 0.5 Then Return
            column.Width = New GridLength(width)
        End Sub

        ' Verweise auf eine Einstellung

        ''' <summary>Die Zeile eines Eintrags in der gebauten Seite: die Bezeichnung suchen (die
        ''' wievielte, sagt der Eintrag) und von ihr aus die Zeile, also das naechste Grid darueber,
        ''' oder, wo es keines gibt, das Kind der Spalte des Abschnitts. Nothing, wenn der Abschnitt
        ''' fehlt oder die Bezeichnung nicht (mehr) darin steht.</summary>
        Private Function FindEntryRow(entry As SettingsCatalog.Entry) As Control
            Dim label = FindEntryLabel(entry)
            If label Is Nothing Then Return Nothing
            Dim content = TryCast(Me.FindControl(Of Border)(entry.Section)?.Child, Control)
            Dim column = TryCast(TryCast(content, UserControl)?.Content, Panel)
            Dim current As Control = label
            While current IsNot Nothing AndAlso Not Object.ReferenceEquals(current, column)
                If TypeOf current Is Grid Then Return current
                If Object.ReferenceEquals(current.Parent, column) Then Return current
                current = TryCast(current.Parent, Control)
            End While
            Return label
        End Function

        Private Function FindEntryLabel(entry As SettingsCatalog.Entry) As TextBlock
            Dim content = TryCast(Me.FindControl(Of Border)(entry.Section)?.Child, Control)
            If content Is Nothing Then Return Nothing
            Dim labels = content.GetLogicalDescendants().OfType(Of TextBlock)().
                Where(Function(t) String.Equals(t.Text, entry.Label, StringComparison.Ordinal)).ToList()
            If entry.Occurrence >= labels.Count Then Return Nothing
            Return labels(entry.Occurrence)
        End Function

        ''' <summary>Steht die Zeile eines Eintrags gerade sichtbar in ihrem Abschnitt? Zeilen, die
        ''' nur auf einem anderen System oder ohne Modell-Laufzeit erscheinen, fehlen dann in den
        ''' Sammelansichten, statt ins Leere zu fuehren. Ebenso, was nur im Browser gilt.</summary>
        Private Function IsEntryShown(entry As SettingsCatalog.Entry, row As Control) As Boolean
            If entry.BrowserOnly AndAlso Not BrowserBridge.IsActive Then Return False
            Dim frame = Me.FindControl(Of Border)(entry.Section)
            Return row IsNot Nothing AndAlso frame IsNot Nothing AndAlso frame.IsVisible AndAlso IsShownWithin(row, frame)
        End Function

        ''' <summary>Die Unterkategorie, unter der eine Zeile steht: die letzte Ueberschrift davor im
        ''' Abschnitt.</summary>
        Private Function SubcategoryOf(entry As SettingsCatalog.Entry) As String
            Dim content = TryCast(Me.FindControl(Of Border)(entry.Section)?.Child, Control)
            Dim label = FindEntryLabel(entry)
            If content Is Nothing OrElse label Is Nothing Then Return ""
            Dim last As String = ""
            For Each block In content.GetLogicalDescendants().OfType(Of TextBlock)()
                If Object.ReferenceEquals(block, label) Then Exit For
                If block.Classes.Contains(SettingsSearch.SubcategoryClass) Then last = block.Text
            Next
            Return If(last, "")
        End Function

        ''' <summary>Springt zum festen Ort einer Einstellung: deren Kategorie zeigen, die Zeile nach
        ''' oben rollen und kurz hervorheben. Eine laufende Suche wird vorher geleert. Gerollt wird
        ''' zweimal, sofort und nach dem Vermessen, wie beim Zugang (OnAccessNeedsAttention).</summary>
        Private Sub JumpToEntry(entry As SettingsCatalog.Entry)
            Dim box = Me.FindControl(Of TextBox)("SettingsSearchBox")
            If box IsNot Nothing AndAlso Not String.IsNullOrEmpty(box.Text) Then box.Text = ""
            ShowCategoryOf(entry.Section)
            Dim scrollToRow = Function() As Control
                                  Dim row = FindEntryRow(entry)
                                  ScrollControlToTop(If(row, Me.FindControl(Of Control)(entry.Section)), 12)
                                  Return row
                              End Function
            scrollToRow()
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub() HighlightRow(scrollToRow()),
                Avalonia.Threading.DispatcherPriority.Loaded)
        End Sub

        ''' <summary>Von aussen gewuenscht (Kartensymbol im Editor): zu einer Einstellung springen. Mit
        ''' Hintergrundvorrang, denn das Betreten der Seite rollt danach noch an den Anfang
        ''' (OnModeEntered).</summary>
        Private Sub OnEntryRequested(sender As Object, e As EventArgs)
            Avalonia.Threading.Dispatcher.UIThread.Post(
                Sub()
                    Dim id = _accessVm?.TakeRequestedEntry()
                    If String.IsNullOrEmpty(id) Then Return
                    Dim entry = SettingsCatalog.Entries().FirstOrDefault(Function(item) String.Equals(item.Id, id, StringComparison.Ordinal))
                    If entry IsNot Nothing Then JumpToEntry(entry)
                End Sub,
                Avalonia.Threading.DispatcherPriority.Background)
        End Sub

        ''' <summary>Laesst eine angesprungene Zeile kurz aufleuchten (Stil in SettingsView.axaml).</summary>
        Private Shared Sub HighlightRow(row As Control)
            If row Is Nothing Then Return
            row.Classes.Add(JumpTargetClass)
            Avalonia.Threading.DispatcherTimer.RunOnce(Sub() row.Classes.Remove(JumpTargetClass), TimeSpan.FromMilliseconds(1600))
        End Sub

        ''' <summary>Ein Verweis: die Bezeichnung als Knopf, darunter klein die Unterkategorie.</summary>
        Private Function CreateEntryLink(entry As SettingsCatalog.Entry, Optional showSubcategory As Boolean = True) As Button
            Dim content As New StackPanel With {.Spacing = 1}
            Dim labelText As New TextBlock With {.Text = entry.Label, .TextWrapping = Avalonia.Media.TextWrapping.Wrap}
            labelText.Classes.Add(LocalizationService.KeineUebersetzung)
            content.Children.Add(labelText)
            If showSubcategory Then
                Dim subcategory = SubcategoryOf(entry)
                If Not String.IsNullOrEmpty(subcategory) Then
                    Dim subText As New TextBlock With {.Text = subcategory, .TextWrapping = Avalonia.Media.TextWrapping.Wrap}
                    subText.Classes.Add(LocalizationService.KeineUebersetzung)
                    subText.Bind(TextBlock.ForegroundProperty, Me.GetResourceObservable("FP.Text.Secondary"))
                    subText.Bind(TextBlock.FontSizeProperty, Me.GetResourceObservable("FP.Font.Small"))
                    content.Children.Add(subText)
                End If
            End If
            Dim button As New Button With {
                .Content = content,
                .Padding = New Thickness(10, 6),
                .HorizontalAlignment = HorizontalAlignment.Left,
                .HorizontalContentAlignment = HorizontalAlignment.Left
            }
            button.Classes.Add("ghost")
            Dim target = entry
            AddHandler button.Click, Sub(s As Object, e As RoutedEventArgs)
                                         JumpToEntry(target)
                                         e.Handled = True
                                     End Sub
            Return button
        End Function

        ''' <summary>Ein Rahmen wie die Abschnitte, mit Ueberschrift (Klasse der Unterkategorie, damit
        ''' sie oben als Sprungmarke erscheint) und einer Spalte fuer den Inhalt.</summary>
        Private Shared Function CreatePageCard(title As String, ByRef column As StackPanel) As Border
            column = New StackPanel With {.Spacing = 8}
            If Not String.IsNullOrEmpty(title) Then
                Dim heading As New TextBlock With {.Text = title}
                heading.Classes.Add(SettingsSearch.SubcategoryClass)
                heading.Classes.Add("first")
                heading.Classes.Add(LocalizationService.KeineUebersetzung)
                column.Children.Add(heading)
            End If
            Dim card As New Border With {.Child = column}
            card.Classes.Add("section")
            Return card
        End Function

        Private Function CreatePageText(value As String) As TextBlock
            Dim block As New TextBlock With {.Text = value, .TextWrapping = Avalonia.Media.TextWrapping.Wrap}
            block.Classes.Add(LocalizationService.KeineUebersetzung)
            block.Bind(TextBlock.ForegroundProperty, Me.GetResourceObservable("FP.Text.Secondary"))
            block.Bind(TextBlock.FontSizeProperty, Me.GetResourceObservable("FP.Font.Body"))
            Return block
        End Function

        ''' <summary>"Geänderte Einstellungen": jede Einstellung, die vom Werkswert abweicht, als
        ''' Verweis, gruppiert nach Kategorien.</summary>
        Private Sub BuildChangedSettingsPage(panel As StackPanel)
            panel.Children.Clear()
            Dim current = AppSettingsService.Load()
            Dim defaults As New AppSettings()
            Dim changed As New List(Of SettingsCatalog.Entry)()
            For Each entry In SettingsCatalog.Entries()
                If entry.Keys.Length = 0 Then Continue For
                If Not SettingsCatalog.IsChanged(entry, current, defaults) Then Continue For
                If Not IsEntryShown(entry, FindEntryRow(entry)) Then Continue For
                changed.Add(entry)
            Next

            Dim intro As StackPanel = Nothing
            Dim introCard = CreatePageCard("", intro)
            intro.Children.Add(CreatePageText(If(changed.Count = 0,
                LocalizationService.T("Alle Einstellungen stehen auf der Werksvorgabe."),
                LocalizationService.T("Diese Einstellungen weichen von der Werksvorgabe ab. Ein Klick führt zu ihrem Ort, dort lassen sie sich ändern."))))
            panel.Children.Add(introCard)

            For Each category In CategoryPanels().Where(Function(p) Not IsSpecialCategory(p))
                Dim sections = category.Children.OfType(Of Border)().Select(Function(b) b.Name).ToList()
                Dim inCategory = changed.Where(Function(e) sections.Contains(e.Section)).ToList()
                If inCategory.Count = 0 Then Continue For
                Dim column As StackPanel = Nothing
                Dim card = CreatePageCard(LocalizationService.T(CategoryTitleSource(category.Name)), column)
                column.Spacing = 2
                For Each entry In inCategory
                    column.Children.Add(CreateEntryLink(entry))
                Next
                panel.Children.Add(card)
            Next
        End Sub

        ''' <summary>"Nach Aufgaben": Sammlungen von Verweisen, je Aufgabe ein Rahmen.</summary>
        Private Sub BuildTaskViewsPage(panel As StackPanel)
            panel.Children.Clear()
            Dim entries = SettingsCatalog.Entries().ToDictionary(Function(e) e.Id, StringComparer.Ordinal)

            Dim intro As StackPanel = Nothing
            Dim introCard = CreatePageCard("", intro)
            intro.Children.Add(CreatePageText(LocalizationService.T("Jede Aufgabe sammelt die Einstellungen, die dazu gehören. Sie bleiben an ihrem festen Ort, ein Klick führt dorthin.")))
            panel.Children.Add(introCard)

            For Each task In SettingsCatalog.Tasks()
                Dim column As StackPanel = Nothing
                Dim card = CreatePageCard(task.Title, column)
                column.Children.Add(CreatePageText(task.Description))
                Dim links As New WrapPanel With {.Orientation = Orientation.Horizontal}
                For Each id In task.EntryIds
                    Dim entry As SettingsCatalog.Entry = Nothing
                    If Not entries.TryGetValue(id, entry) Then Continue For
                    If Not IsEntryShown(entry, FindEntryRow(entry)) Then Continue For
                    Dim link = CreateEntryLink(entry, showSubcategory:=False)
                    link.Margin = New Thickness(0, 0, 6, 6)
                    links.Children.Add(link)
                Next
                column.Children.Add(links)
                panel.Children.Add(card)
            Next
        End Sub

    End Class

End Namespace
