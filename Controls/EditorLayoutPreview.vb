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
    ''' Bildflaeche und Anpassungspanel, so angeordnet wie die gewaehlten Seiten es im Editor tun.
    ''' Bei jeder Wahl gleiten die Teile an ihren neuen Platz.
    '''
    ''' DIE REGEL IST DIE DES EDITORS (EditorView.ApplyToolSelectorLayout): eine feste Seite der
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

        ' Masse der Skizze; die Breite folgt dem Platz, die Teile behalten ihre Breite.
        Private Const ToolbarWidth As Double = 16
        Private Const PanelWidth As Double = 78
        Private Const Gap As Double = 3

        Private ReadOnly _stage As New Border()
        Private ReadOnly _toolbar As New Border()
        Private ReadOnly _panel As New Border()
        Private _placed As Boolean

        Public Sub New()
            Height = 120
            ClipToBounds = True
            Children.Add(_stage)
            Children.Add(_panel)
            Children.Add(_toolbar)

            _stage.CornerRadius = New CornerRadius(4)
            _stage.Bind(Border.BackgroundProperty, _stage.GetResourceObservable("FP.Bg.Root"))
            ' Ein angedeutetes Bild in der Buehne: Himmel und Hang in der Akzentfarbe.
            Dim picture As New Border With {.CornerRadius = New CornerRadius(3), .Margin = New Thickness(14, 12), .ClipToBounds = True}
            picture.Bind(Border.BackgroundProperty, picture.GetResourceObservable("FP.Bg.Panel"))
            Dim hill As New Border With {.CornerRadius = New CornerRadius(40, 60, 0, 0), .Height = 34,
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

            _toolbar.CornerRadius = New CornerRadius(4)
            _toolbar.Bind(Border.BackgroundProperty, _toolbar.GetResourceObservable("FP.Bg.Elevated"))
            _toolbar.Bind(Border.BorderBrushProperty, _toolbar.GetResourceObservable("FP.Border.Normal"))
            _toolbar.BorderThickness = New Thickness(1)
            Dim icons As New StackPanel With {.Spacing = 6, .Margin = New Thickness(0, 8, 0, 0), .HorizontalAlignment = HorizontalAlignment.Center}
            For i = 0 To 5
                Dim dot As New Border With {.Width = 7, .Height = 7, .CornerRadius = New CornerRadius(2)}
                dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable(If(i = 1, "FP.Accent", "FP.Text.Muted")))
                icons.Children.Add(dot)
            Next
            _toolbar.Child = icons

            _panel.CornerRadius = New CornerRadius(4)
            _panel.Bind(Border.BackgroundProperty, _panel.GetResourceObservable("FP.Bg.Elevated"))
            _panel.Bind(Border.BorderBrushProperty, _panel.GetResourceObservable("FP.Border.Normal"))
            _panel.BorderThickness = New Thickness(1)
            Dim sliders As New StackPanel With {.Spacing = 9, .Margin = New Thickness(8, 10, 8, 0)}
            For i = 0 To 6
                Dim track As New Grid With {.Height = 4}
                Dim line As New Border With {.CornerRadius = New CornerRadius(2)}
                line.Bind(Border.BackgroundProperty, line.GetResourceObservable("FP.Border.Strong"))
                Dim fill As New Border With {.CornerRadius = New CornerRadius(2), .HorizontalAlignment = HorizontalAlignment.Left,
                                             .Width = 14 + ((i * 17) Mod 40)}
                fill.Bind(Border.BackgroundProperty, fill.GetResourceObservable("FP.Accent"))
                track.Children.Add(line)
                track.Children.Add(fill)
                sliders.Children.Add(track)
            Next
            _panel.Child = sliders

            ' Gleiten statt Springen; die erste Anordnung steht ohne Bewegung (_placed).
            For Each part As Control In {_stage, _toolbar, _panel}
                part.Transitions = New Transitions From {
                    New DoubleTransition With {.Property = Canvas.LeftProperty, .Duration = TimeSpan.FromMilliseconds(320), .Easing = New CubicEaseInOut()},
                    New DoubleTransition With {.Property = Layoutable.WidthProperty, .Duration = TimeSpan.FromMilliseconds(320), .Easing = New CubicEaseInOut()}
                }
            Next
        End Sub

        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is ToolSelectorSideProperty OrElse change.Property Is PanelOnLeftProperty OrElse
               change.Property Is BoundsProperty Then
                Place()
            End If
        End Sub

        ''' <summary>Die Lage der drei Teile bei der Breite <paramref name="width"/>: linke Kante der
        ''' Bildflaeche und ihre rechte, linke Kante von Panel und Leiste, und ob die Leiste aussen am
        ''' Panel steht. Rein gerechnet, damit der Pruefstand die Regel ohne Animation pruefen kann.</summary>
        Public Shared Function ComputeLayout(width As Double, toolSelectorSide As String, panelLeft As Boolean) _
            As (StageX As Double, StageRight As Double, PanelX As Double, ToolX As Double, Outside As Boolean)
            Dim side = AppSettingsService.NormalizeToolSelectorSide(toolSelectorSide)
            Dim withPanel = String.Equals(side, AppSettingsService.ToolSelectorSideWithAdjustments, StringComparison.Ordinal)
            Dim toolLeft = If(withPanel, panelLeft, String.Equals(side, AppSettingsService.ToolSelectorSideLeft, StringComparison.Ordinal))
            Dim outside = Not withPanel AndAlso toolLeft = panelLeft

            Dim panelX = If(panelLeft, If(outside, ToolbarWidth + Gap, 0.0), width - PanelWidth - If(outside, ToolbarWidth + Gap, 0.0))
            Dim stageX = If(panelLeft, panelX + PanelWidth + Gap, 0.0)
            Dim stageRight = If(panelLeft, width, panelX - Gap)
            Dim toolX As Double
            If outside Then
                toolX = If(toolLeft, 0.0, width - ToolbarWidth)
            ElseIf withPanel Then
                toolX = If(panelLeft, stageX, stageRight - ToolbarWidth)
            Else
                toolX = If(toolLeft, stageX, stageRight - ToolbarWidth)
            End If
            Return (stageX, stageRight, panelX, toolX, outside)
        End Function

        ''' <summary>Rechnet die Lage der drei Teile aus Seite der Leiste, Seite des Panels und Breite.</summary>
        Private Sub Place()
            Dim w = Bounds.Width
            Dim h = Bounds.Height
            If w <= 0 OrElse h <= 0 Then Return
            Dim l = ComputeLayout(w, ToolSelectorSide, PanelOnLeft)
            Dim stageX = l.StageX, stageRight = l.StageRight, panelX = l.PanelX, toolX = l.ToolX, outside = l.Outside

            ' Ohne Bewegung beim ersten Mal: die Uebergaenge kurz abhaengen.
            Dim saved As Transitions() = Nothing
            If Not _placed Then
                saved = {_stage.Transitions, _toolbar.Transitions, _panel.Transitions}
                _stage.Transitions = Nothing : _toolbar.Transitions = Nothing : _panel.Transitions = Nothing
            End If
            Canvas.SetLeft(_stage, stageX) : _stage.Width = Math.Max(0, stageRight - stageX) : Canvas.SetTop(_stage, 0) : _stage.Height = h
            Canvas.SetLeft(_panel, panelX) : _panel.Width = PanelWidth : Canvas.SetTop(_panel, 0) : _panel.Height = h
            Canvas.SetLeft(_toolbar, toolX) : _toolbar.Width = ToolbarWidth : Canvas.SetTop(_toolbar, If(outside, 0.0, 6.0)) : _toolbar.Height = If(outside, h, h - 12)
            If saved IsNot Nothing Then
                _stage.Transitions = saved(0) : _toolbar.Transitions = saved(1) : _panel.Transitions = saved(2)
                _placed = True
            End If
        End Sub
    End Class
End Namespace
