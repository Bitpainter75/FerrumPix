Imports System
Imports Avalonia
Imports Avalonia.Animation
Imports Avalonia.Animation.Easings
Imports Avalonia.Controls
Imports Avalonia.Layout
Imports Avalonia.Media
Imports FerrumPix.Services

Namespace Controls

    ''' <summary>Eine kleine Skizze des Editors fuer den Einrichtungsassistenten: Werkzeugleiste,
    ''' Bildflaeche und Anpassungspanel, so angeordnet und bestueckt, wie die Wahl auf der Seite
    ''' Editor es im Editor tut. Bei jeder Wahl gleiten Leiste, Panel und Bild an ihren Platz.
    '''
    ''' WAS SIE ZEIGT:
    ''' - Die Leiste schmal mit Symbolen oder breit mit Symbol und Namen (ToolbarWithText; der
    '''   automatische Modus zeigt sie schmal, so steht sie, bis der Zeiger auf ihr ruht).
    ''' - Die Regler mit Farbverlauf fuer Temperatur, Toenung und Saettigung oder einfarbig in der
    '''   Akzentfarbe (ColoredSliders).
    ''' - Unten im Panel die Leiste zum Werkzeugwechsel (ToolSwitcher), nicht im Kompaktmodus: dort
    '''   gibt es nichts zu wechseln (EditorViewModel.ShowToolSwitcher).
    ''' - Im Kompaktmodus die Gruppen untereinander als Koepfe, mit Zuklappen eine offen, ohne
    '''   Zuklappen zwei (CompactAdjustments, AutoCollapse).
    '''
    ''' DIE ANORDNUNG IST DIE DES EDITORS (EditorView.ApplyToolSelectorLayout): eine feste Seite der
    ''' Leiste, auf der zugleich das Panel steht, meint den Fensterrand, die Leiste steht aussen und
    ''' das Panel rueckt nach innen. "Mit Anpassungen" stellt die Leiste innen an das Panel, an die
    ''' Kante der Bildflaeche. Die andere feste Seite legt sie an den gegenueberliegenden Rand der
    ''' Bildflaeche.</summary>
    Public Class EditorLayoutPreview
        Inherits Canvas

        Public Shared ReadOnly ToolSelectorSideProperty As StyledProperty(Of String) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, String)(NameOf(ToolSelectorSide), AppSettingsService.ToolSelectorSideDefault)
        Public Shared ReadOnly PanelOnLeftProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, Boolean)(NameOf(PanelOnLeft), False)
        Public Shared ReadOnly ToolbarWithTextProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, Boolean)(NameOf(ToolbarWithText), False)
        Public Shared ReadOnly ColoredSlidersProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, Boolean)(NameOf(ColoredSliders), False)
        Public Shared ReadOnly ToolSwitcherProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, Boolean)(NameOf(ToolSwitcher), False)
        Public Shared ReadOnly CompactAdjustmentsProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, Boolean)(NameOf(CompactAdjustments), False)
        Public Shared ReadOnly AutoCollapseProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of EditorLayoutPreview, Boolean)(NameOf(AutoCollapse), True)

        Public Property ToolSelectorSide As String
            Get
                Return GetValue(ToolSelectorSideProperty)
            End Get
            Set(value As String)
                SetValue(ToolSelectorSideProperty, value)
            End Set
        End Property

        Public Property PanelOnLeft As Boolean
            Get
                Return GetValue(PanelOnLeftProperty)
            End Get
            Set(value As Boolean)
                SetValue(PanelOnLeftProperty, value)
            End Set
        End Property

        Public Property ToolbarWithText As Boolean
            Get
                Return GetValue(ToolbarWithTextProperty)
            End Get
            Set(value As Boolean)
                SetValue(ToolbarWithTextProperty, value)
            End Set
        End Property

        Public Property ColoredSliders As Boolean
            Get
                Return GetValue(ColoredSlidersProperty)
            End Get
            Set(value As Boolean)
                SetValue(ColoredSlidersProperty, value)
            End Set
        End Property

        Public Property ToolSwitcher As Boolean
            Get
                Return GetValue(ToolSwitcherProperty)
            End Get
            Set(value As Boolean)
                SetValue(ToolSwitcherProperty, value)
            End Set
        End Property

        Public Property CompactAdjustments As Boolean
            Get
                Return GetValue(CompactAdjustmentsProperty)
            End Get
            Set(value As Boolean)
                SetValue(CompactAdjustmentsProperty, value)
            End Set
        End Property

        Public Property AutoCollapse As Boolean
            Get
                Return GetValue(AutoCollapseProperty)
            End Get
            Set(value As Boolean)
                SetValue(AutoCollapseProperty, value)
            End Set
        End Property

        ' Masse der Skizze; die Breite folgt dem Platz, Leiste und Panel behalten ihre Breite.
        Public Const ToolbarIconWidth As Double = 18
        Public Const ToolbarTextWidth As Double = 58
        Private Const PanelWidth As Double = 104
        Private Const Gap As Double = 3

        ' Kopf- und Fussleiste wie im Editor: die Skizze liest sich so als Fenster.
        Private Const HeaderHeight As Double = 12
        Private Const FooterHeight As Double = 9

        Private ReadOnly _header As New Border()
        Private ReadOnly _footer As New Border()
        Private ReadOnly _stage As New Border()
        Private ReadOnly _toolbar As New Border()
        Private ReadOnly _panel As New Border()
        Private _placed As Boolean

        Public Sub New()
            Height = 130
            ClipToBounds = True
            Children.Add(_header)
            Children.Add(_footer)
            Children.Add(_stage)
            Children.Add(_panel)
            Children.Add(_toolbar)

            _stage.CornerRadius = New CornerRadius(4)
            _stage.Bind(Border.BackgroundProperty, _stage.GetResourceObservable("FP.Bg.Root"))
            ' Ein angedeutetes Bild in der Buehne: Hang und Sonne in der Akzentfarbe.
            Dim picture As New Border With {.CornerRadius = New CornerRadius(3), .Margin = New Thickness(14, 12), .ClipToBounds = True}
            picture.Bind(Border.BackgroundProperty, picture.GetResourceObservable("FP.Bg.Panel"))
            Dim hill As New Border With {.CornerRadius = New CornerRadius(40, 60, 0, 0), .Height = 38,
                                         .VerticalAlignment = VerticalAlignment.Bottom, .Margin = New Thickness(-10, 0, 20, -6), .Opacity = 0.55}
            hill.Bind(Border.BackgroundProperty, hill.GetResourceObservable("FP.Accent"))
            Dim sun As New Border With {.Width = 14, .Height = 14, .CornerRadius = New CornerRadius(7),
                                        .HorizontalAlignment = HorizontalAlignment.Right, .VerticalAlignment = VerticalAlignment.Top,
                                        .Margin = New Thickness(0, 10, 16, 0), .Opacity = 0.8}
            sun.Bind(Border.BackgroundProperty, sun.GetResourceObservable("FP.Accent"))
            Dim scene As New Panel()
            scene.Children.Add(hill)
            scene.Children.Add(sun)
            picture.Child = scene
            _stage.Child = picture

            ' Kopfleiste mit angedeutetem Titel und Knoepfen, Fussleiste schlicht.
            For Each bar In {_header, _footer}
                bar.CornerRadius = New CornerRadius(3)
                bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("FP.Bg.Panel"))
            Next
            Dim headerRow As New Grid With {.ColumnDefinitions = New ColumnDefinitions("Auto,*,Auto"), .Margin = New Thickness(6, 0)}
            headerRow.Children.Add(Fill(New Border With {.Width = 26, .Height = 3, .CornerRadius = New CornerRadius(1.5),
                                                         .VerticalAlignment = VerticalAlignment.Center}, "FP.Text.Muted"))
            Dim buttons As New StackPanel With {.Orientation = Orientation.Horizontal, .Spacing = 3, .VerticalAlignment = VerticalAlignment.Center}
            For i = 0 To 2
                buttons.Children.Add(Fill(New Border With {.Width = 5, .Height = 5, .CornerRadius = New CornerRadius(2.5)}, "FP.Text.Muted"))
            Next
            Grid.SetColumn(buttons, 2)
            headerRow.Children.Add(buttons)
            _header.Child = headerRow

            For Each part In {_toolbar, _panel}
                part.CornerRadius = New CornerRadius(4)
                part.BorderThickness = New Thickness(1)
                part.ClipToBounds = True
                part.Bind(Border.BackgroundProperty, part.GetResourceObservable("FP.Bg.Elevated"))
                part.Bind(Border.BorderBrushProperty, part.GetResourceObservable("FP.Border.Normal"))
            Next

            ' Gleiten statt Springen; die erste Anordnung steht ohne Bewegung (_placed).
            For Each part As Control In {_stage, _toolbar, _panel}
                part.Transitions = New Transitions From {
                    New DoubleTransition With {.Property = Canvas.LeftProperty, .Duration = TimeSpan.FromMilliseconds(320), .Easing = New CubicEaseInOut()},
                    New DoubleTransition With {.Property = Layoutable.WidthProperty, .Duration = TimeSpan.FromMilliseconds(320), .Easing = New CubicEaseInOut()}
                }
            Next
            BuildToolbar()
            BuildPanel()
        End Sub

        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            Dim p = change.Property
            If p Is ToolbarWithTextProperty Then BuildToolbar()
            If p Is ColoredSlidersProperty OrElse p Is ToolSwitcherProperty OrElse p Is CompactAdjustmentsProperty OrElse
               p Is AutoCollapseProperty Then BuildPanel()
            If p Is ToolSelectorSideProperty OrElse p Is PanelOnLeftProperty OrElse p Is ToolbarWithTextProperty OrElse
               p Is BoundsProperty Then
                Place()
            End If
        End Sub

        ' ---------------------------------------------------------------- Inhalt

        Private Shared Function Fill(target As Border, key As String) As Border
            target.Bind(Border.BackgroundProperty, target.GetResourceObservable(key))
            Return target
        End Function

        ''' <summary>Die Leiste: Symbole untereinander, mit Text daneben ein Strich als Name. Das
        ''' gewaehlte Werkzeug steht in der Akzentfarbe.</summary>
        Private Sub BuildToolbar()
            Dim rows As New StackPanel With {.Spacing = 6, .Margin = New Thickness(5, 8, 5, 0)}
            For i = 0 To 6
                Dim row As New StackPanel With {.Orientation = Orientation.Horizontal, .Spacing = 5,
                                                .HorizontalAlignment = If(ToolbarWithText, HorizontalAlignment.Left, HorizontalAlignment.Center)}
                row.Children.Add(Fill(New Border With {.Width = 7, .Height = 7, .CornerRadius = New CornerRadius(2)},
                                      If(i = 1, "FP.Accent", "FP.Text.Muted")))
                If ToolbarWithText Then
                    row.Children.Add(Fill(New Border With {.Width = 22 + ((i * 11) Mod 14), .Height = 3, .CornerRadius = New CornerRadius(1.5),
                                                           .VerticalAlignment = VerticalAlignment.Center, .Opacity = 0.7},
                                          If(i = 1, "FP.Accent", "FP.Text.Muted")))
                End If
                rows.Children.Add(row)
            Next
            _toolbar.Child = rows
        End Sub

        ''' <summary>Ein Regler: Spur und Griff. Farbig zeigt die Spur ihren Verlauf (Temperatur blau
        ''' nach gelb, Toenung gruen nach magenta, Saettigung grau nach rot), sonst die Akzentfarbe bis
        ''' zum Griff.</summary>
        Private Function Slider(index As Integer, colored As Boolean) As Control
            Dim track As New Grid With {.Height = 4}
            Dim pos = 0.25 + ((index * 0.17) Mod 0.5)
            Dim stops As GradientStops = Nothing
            If colored Then
                Select Case index
                    Case 0 : stops = New GradientStops From {New GradientStop(Color.Parse("#3B82F6"), 0), New GradientStop(Color.Parse("#FACC15"), 1)}
                    Case 1 : stops = New GradientStops From {New GradientStop(Color.Parse("#22C55E"), 0), New GradientStop(Color.Parse("#D946EF"), 1)}
                    Case 2 : stops = New GradientStops From {New GradientStop(Color.Parse("#808080"), 0), New GradientStop(Color.Parse("#E74C3C"), 1)}
                End Select
            End If
            If stops IsNot Nothing Then
                track.Children.Add(New Border With {.CornerRadius = New CornerRadius(2),
                                   .Background = New LinearGradientBrush With {.StartPoint = New RelativePoint(0, 0.5, RelativeUnit.Relative),
                                                                               .EndPoint = New RelativePoint(1, 0.5, RelativeUnit.Relative),
                                                                               .GradientStops = stops}})
            Else
                track.Children.Add(Fill(New Border With {.CornerRadius = New CornerRadius(2)}, "FP.Border.Strong"))
                Dim filled As New Grid With {.ColumnDefinitions = New ColumnDefinitions($"{pos.ToString(Globalization.CultureInfo.InvariantCulture)}*,{(1 - pos).ToString(Globalization.CultureInfo.InvariantCulture)}*")}
                filled.Children.Add(Fill(New Border With {.CornerRadius = New CornerRadius(2)}, "FP.Accent"))
                track.Children.Add(filled)
            End If
            ' Der Griff sitzt an derselben Stelle wie das Ende der Fuellung.
            Dim knobRow As New Grid With {.ColumnDefinitions = New ColumnDefinitions($"{pos.ToString(Globalization.CultureInfo.InvariantCulture)}*,Auto,{(1 - pos).ToString(Globalization.CultureInfo.InvariantCulture)}*")}
            Dim knob = Fill(New Border With {.Width = 7, .Height = 7, .CornerRadius = New CornerRadius(3.5), .Margin = New Thickness(-3.5, 0)}, "FP.Text.Primary")
            Grid.SetColumn(knob, 1)
            knobRow.Children.Add(knob)
            Dim cell As New Grid With {.Height = 8}
            cell.Children.Add(New Border With {.Child = track, .VerticalAlignment = VerticalAlignment.Center})
            cell.Children.Add(knobRow)
            Return cell
        End Function

        ''' <summary>Ein Gruppenkopf: Name als Strich, rechts das Klappzeichen.</summary>
        Private Shared Function GroupHeader(width As Double, open As Boolean) As Control
            Dim row As New Grid With {.ColumnDefinitions = New ColumnDefinitions("*,Auto"), .Height = 8}
            row.Children.Add(Fill(New Border With {.Width = width, .Height = 3, .CornerRadius = New CornerRadius(1.5),
                                                   .HorizontalAlignment = HorizontalAlignment.Left, .VerticalAlignment = VerticalAlignment.Center},
                                  "FP.Text.Secondary"))
            Dim chevron = Fill(New Border With {.Width = If(open, 6, 4), .Height = If(open, 4, 6), .CornerRadius = New CornerRadius(1),
                                                .VerticalAlignment = VerticalAlignment.Center}, "FP.Text.Muted")
            Grid.SetColumn(chevron, 1)
            row.Children.Add(chevron)
            Return row
        End Function

        ''' <summary>Das Panel: im Einzelwerkzeug ein Kopf und die Regler, im Kompaktmodus die Gruppen
        ''' untereinander. Unten, ausser im Kompaktmodus, die Leiste zum Werkzeugwechsel.</summary>
        Private Sub BuildPanel()
            Dim content As New StackPanel With {.Spacing = 7, .Margin = New Thickness(8, 9, 8, 0)}
            If CompactAdjustments Then
                ' Mit Zuklappen eine offene Gruppe, ohne zwei.
                Dim openGroups = If(AutoCollapse, {0}, {0, 2})
                Dim sliderIndex = 0
                For g = 0 To 4
                    Dim isOpen = Array.IndexOf(openGroups, g) >= 0
                    content.Children.Add(GroupHeader(30 + ((g * 13) Mod 24), isOpen))
                    If isOpen Then
                        For i = 0 To 1
                            content.Children.Add(Slider(sliderIndex, ColoredSliders))
                            sliderIndex += 1
                        Next
                    End If
                Next
            Else
                content.Children.Add(GroupHeader(40, True))
                For i = 0 To 5
                    content.Children.Add(Slider(i, ColoredSliders))
                Next
            End If

            Dim layout As New DockPanel()
            If ToolSwitcher AndAlso Not CompactAdjustments Then
                ' Wie im Editor zwei Knoepfe ueber die ganze Breite, je mit Pfeil und Werkzeugnamen;
                ' Pfeile in der Akzentfarbe, damit die Leiste in der kleinen Skizze auffaellt.
                Dim bar As New Grid With {.ColumnDefinitions = New ColumnDefinitions("*,*"), .ColumnSpacing = 4, .Height = 16, .Margin = New Thickness(5, 0, 5, 5)}
                For side = 0 To 1
                    Dim button = Fill(New Border With {.CornerRadius = New CornerRadius(3), .BorderThickness = New Thickness(1)}, "FP.Bg.Hover")
                    button.Bind(Border.BorderBrushProperty, button.GetResourceObservable("FP.Accent"))
                    Dim arrow = Fill(New Border With {.Width = 5, .Height = 5, .CornerRadius = New CornerRadius(1),
                                                      .RenderTransform = New RotateTransform(45)}, "FP.Accent")
                    Dim name = Fill(New Border With {.Width = 14, .Height = 3, .CornerRadius = New CornerRadius(1.5), .Opacity = 0.7}, "FP.Text.Secondary")
                    Dim row As New StackPanel With {.Orientation = Orientation.Horizontal, .Spacing = 3,
                                                    .HorizontalAlignment = HorizontalAlignment.Center, .VerticalAlignment = VerticalAlignment.Center}
                    If side = 0 Then
                        row.Children.Add(arrow) : row.Children.Add(name)
                    Else
                        row.Children.Add(name) : row.Children.Add(arrow)
                    End If
                    button.Child = row
                    Grid.SetColumn(button, side)
                    bar.Children.Add(button)
                Next
                DockPanel.SetDock(bar, Dock.Bottom)
                layout.Children.Add(bar)
            End If
            layout.Children.Add(content)
            _panel.Child = layout
        End Sub

        ' ---------------------------------------------------------------- Anordnung

        ''' <summary>Die Lage der drei Teile bei der Breite <paramref name="width"/>: linke Kante der
        ''' Bildflaeche und ihre rechte, linke Kante von Panel und Leiste, und ob die Leiste aussen am
        ''' Panel steht. Rein gerechnet, damit der Pruefstand die Regel ohne Animation pruefen kann.</summary>
        Public Shared Function ComputeLayout(width As Double, toolSelectorSide As String, panelLeft As Boolean,
                                             Optional toolbarWidth As Double = 16) _
            As (StageX As Double, StageRight As Double, PanelX As Double, ToolX As Double, Outside As Boolean)
            Dim side = AppSettingsService.NormalizeToolSelectorSide(toolSelectorSide)
            Dim withPanel = String.Equals(side, AppSettingsService.ToolSelectorSideWithAdjustments, StringComparison.Ordinal)
            Dim toolLeft = If(withPanel, panelLeft, String.Equals(side, AppSettingsService.ToolSelectorSideLeft, StringComparison.Ordinal))
            Dim outside = Not withPanel AndAlso toolLeft = panelLeft

            Dim panelX = If(panelLeft, If(outside, toolbarWidth + Gap, 0.0), width - PanelWidth - If(outside, toolbarWidth + Gap, 0.0))
            Dim stageX = If(panelLeft, panelX + PanelWidth + Gap, 0.0)
            Dim stageRight = If(panelLeft, width, panelX - Gap)
            Dim toolX As Double
            If outside Then
                toolX = If(toolLeft, 0.0, width - toolbarWidth)
            ElseIf withPanel Then
                toolX = If(panelLeft, stageX, stageRight - toolbarWidth)
            Else
                toolX = If(toolLeft, stageX, stageRight - toolbarWidth)
            End If
            Return (stageX, stageRight, panelX, toolX, outside)
        End Function

        ''' <summary>Setzt die drei Teile an ihren Platz.</summary>
        Private Sub Place()
            Dim w = Bounds.Width
            Dim h = Bounds.Height
            If w <= 0 OrElse h <= 0 Then Return
            Dim toolbarWidth = If(ToolbarWithText, ToolbarTextWidth, ToolbarIconWidth)
            Dim l = ComputeLayout(w, ToolSelectorSide, PanelOnLeft, toolbarWidth)

            ' Ohne Bewegung beim ersten Mal: die Uebergaenge kurz abhaengen.
            Dim saved As Transitions() = Nothing
            If Not _placed Then
                saved = {_stage.Transitions, _toolbar.Transitions, _panel.Transitions}
                _stage.Transitions = Nothing : _toolbar.Transitions = Nothing : _panel.Transitions = Nothing
            End If
            Canvas.SetLeft(_header, 0) : Canvas.SetTop(_header, 0) : _header.Width = w : _header.Height = HeaderHeight
            Canvas.SetLeft(_footer, 0) : Canvas.SetTop(_footer, h - FooterHeight) : _footer.Width = w : _footer.Height = FooterHeight
            Dim top = HeaderHeight + Gap
            Dim body = Math.Max(0, h - top - FooterHeight - Gap)
            Canvas.SetLeft(_stage, l.StageX) : _stage.Width = Math.Max(0, l.StageRight - l.StageX) : Canvas.SetTop(_stage, top) : _stage.Height = body
            Canvas.SetLeft(_panel, l.PanelX) : _panel.Width = PanelWidth : Canvas.SetTop(_panel, top) : _panel.Height = body
            Canvas.SetLeft(_toolbar, l.ToolX) : _toolbar.Width = toolbarWidth
            Canvas.SetTop(_toolbar, If(l.Outside, top, top + 6)) : _toolbar.Height = If(l.Outside, body, Math.Max(0, body - 12))
            If saved IsNot Nothing Then
                _stage.Transitions = saved(0) : _toolbar.Transitions = saved(1) : _panel.Transitions = saved(2)
                _placed = True
            End If
        End Sub
    End Class
End Namespace
