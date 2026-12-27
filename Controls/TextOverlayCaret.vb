Imports System
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Media
Imports Avalonia.Threading
Imports FerrumPix.Services

Namespace Controls
    ''' <summary>Schreibmarke für den unsichtbaren Editor über einem gerenderten Textobjekt.
    '''
    ''' Lage und Größe kommen NICHT aus dem Layout der Textbox, sondern aus denselben Werten, mit
    ''' denen der Bildrenderer den Text zeichnet (<see cref="SetLayout"/>). Die Textbox liefert nur
    ''' Text und Schreibstelle. Ihr Layout taugt nicht als Maß: das Thema gibt ihr eine
    ''' Mindestbreite (bei schmalem Text stimmte die Mitte nicht mehr), die Layout-Rundung
    ''' verschiebt sie um Bruchteile eines Punktes, und während eines Griffzugs steht sie noch auf
    ''' dem Stand vor dem Zug.</summary>
    Public Class TextOverlayCaret
        Inherits Control

        Private ReadOnly _timer As New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(500)}
        Private _editor As TextBox
        Private _visible As Boolean = True
        Private _boxOrigin As Point
        Private _lineWidth As Double
        Private _fontFamily As String = ""
        Private _fontSize As Double
        Private _spacing As Double
        Private _bold As Boolean
        Private _italic As Boolean
        Private _allCaps As Boolean
        Private _alignment As String = "Left"
        Private _lineSpacingPercent As Double
        Private _drawsSelection As Boolean

        ''' Dieselbe Farbe wie die Auswahl der Textbox (Stil overlay-editor in FerrumPixTheme).
        Private Shared ReadOnly SelectionFill As IBrush = New SolidColorBrush(Color.FromArgb(&H55, &HF0, &H8A, &H1A))

        Public Sub New()
            AddHandler _timer.Tick, Sub()
                                        _visible = Not _visible
                                        InvalidateVisual()
                                    End Sub
        End Sub

        Public Property Editor As TextBox
            Get
                Return _editor
            End Get
            Set(value As TextBox)
                If _editor Is value Then Return
                If _editor IsNot Nothing Then RemoveHandler _editor.PropertyChanged, AddressOf EditorChanged
                _editor = value
                If _editor IsNot Nothing Then AddHandler _editor.PropertyChanged, AddressOf EditorChanged
                InvalidateVisual()
            End Set
        End Property

        ''' <summary>Der Satz, wie ihn der Renderer sieht, in Punkten dieses Steuerelements.</summary>
        ''' <param name="boxOrigin">Zeichnungsursprung des Textkastens; die erste Grundlinie liegt
        ''' eine Schriftgröße darunter.</param>
        ''' <param name="lineWidth">Breite des Kastens, an ihr hängt die Ausrichtung.</param>
        ''' <param name="spacing">Zeichenabstand in Punkten.</param>
        ''' <param name="allCaps">Der Renderer zeichnet den Text in Großbuchstaben. Gemessen wird
        ''' dann an dieser Fassung, und die Auswahl zeichnet dieses Steuerelement selbst: die der
        ''' Textbox läge an der kleingeschriebenen, schmaleren Fassung.</param>
        ''' <param name="lineSpacingPercent">Zeilenabstand in Prozent des Grads, 0 automatisch
        ''' (<see cref="ImageAnnotation.LineSpacingPercent"/>).</param>
        ''' <param name="drawsSelection">Die Auswahl zeichnet dieses Steuerelement statt der Textbox:
        ''' bei „Alle Großbuchstaben" und bei eingestelltem Zeilenabstand, den die Textbox nicht
        ''' mitmacht.</param>
        Public Sub SetLayout(boxOrigin As Point, lineWidth As Double, fontFamily As String, fontSize As Double,
                             spacing As Double, bold As Boolean, italic As Boolean, alignment As String,
                             allCaps As Boolean, lineSpacingPercent As Double, drawsSelection As Boolean)
            _boxOrigin = boxOrigin
            _lineWidth = lineWidth
            _fontFamily = If(fontFamily, "")
            _fontSize = fontSize
            _spacing = spacing
            _bold = bold
            _italic = italic
            _allCaps = allCaps
            _alignment = If(alignment, "Left")
            _lineSpacingPercent = lineSpacingPercent
            _drawsSelection = drawsSelection
            _visible = True
            InvalidateVisual()
        End Sub

        Private _isAttached As Boolean
        Private _hostWindow As Window

        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            _isAttached = True
            AttachHostWindow(TryCast(TopLevel.GetTopLevel(Me), Window))
            UpdateTimerState()
        End Sub

        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            _isAttached = False
            AttachHostWindow(Nothing)
            _timer.Stop()
            MyBase.OnDetachedFromVisualTree(e)
        End Sub

        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is IsVisibleProperty Then UpdateTimerState()
        End Sub

        Private Sub AttachHostWindow(window As Window)
            If _hostWindow Is window Then Return
            If _hostWindow IsNot Nothing Then
                RemoveHandler _hostWindow.Activated, AddressOf OnHostWindowStateChanged
                RemoveHandler _hostWindow.Deactivated, AddressOf OnHostWindowStateChanged
                RemoveHandler _hostWindow.PropertyChanged, AddressOf OnHostWindowPropertyChanged
            End If
            _hostWindow = window
            If _hostWindow IsNot Nothing Then
                AddHandler _hostWindow.Activated, AddressOf OnHostWindowStateChanged
                AddHandler _hostWindow.Deactivated, AddressOf OnHostWindowStateChanged
                AddHandler _hostWindow.PropertyChanged, AddressOf OnHostWindowPropertyChanged
            End If
        End Sub

        Private Sub OnHostWindowStateChanged(sender As Object, e As EventArgs)
            UpdateTimerState()
        End Sub

        Private Sub OnHostWindowPropertyChanged(sender As Object, e As AvaloniaPropertyChangedEventArgs)
            If e.Property Is Window.WindowStateProperty Then UpdateTimerState()
        End Sub

        Private Sub UpdateTimerState()
            Dim hostActive = _hostWindow Is Nothing OrElse
                             (_hostWindow.IsActive AndAlso _hostWindow.WindowState <> WindowState.Minimized)
            If _isAttached AndAlso IsVisible AndAlso hostActive Then
                If Not _timer.IsEnabled Then _timer.Start()
            ElseIf _timer.IsEnabled Then
                _timer.Stop()
                _visible = True
                InvalidateVisual()
            End If
        End Sub

        Private Sub EditorChanged(sender As Object, e As AvaloniaPropertyChangedEventArgs)
            _visible = True
            InvalidateVisual()
        End Sub

        ''' <summary>Oberkante und Höhe der Marke: die Großbuchstabenhöhe statt der ganzen
        ''' Zeilenhöhe mit Ober- und Unterlängen, gemessen ab dem Zeichnungsursprung.</summary>
        Private Function CapInk() As SkiaSharp.SKRect
            Return ImageProcessor.MeasureAnnotationTextInk("H", _fontFamily, CSng(_fontSize), 0, _bold, _italic, 0)
        End Function

        Private Function CaretAt(text As String, index As Integer) As SkiaSharp.SKPoint
            ' Die Großschreibung behält die Länge, die Zeichenstelle gilt also für beide Fassungen.
            text = ImageAnnotation.ApplyCaps(text, _allCaps)
            Return ImageProcessor.MeasureAnnotationCaret(text, index, _fontFamily, CSng(_fontSize), CSng(_spacing),
                                                         _bold, _italic, _alignment, CSng(_lineWidth),
                                                         CSng(_lineSpacingPercent))
        End Function

        ''' <summary>Die Zeichenstelle, die einem Punkt dieses Steuerelements am nächsten liegt.</summary>
        Public Function IndexAt(point As Point) As Integer
            If _editor Is Nothing OrElse _fontSize <= 0 Then Return -1
            Dim text = If(_editor.Text, "")
            Dim ink = CapInk()
            Dim lineCenter = If(ink.IsEmpty, _fontSize / 2.0, ink.MidY)
            Dim best = 0
            Dim bestDistance = Double.PositiveInfinity
            For index = 0 To text.Length
                Dim hit = CaretAt(text, index)
                Dim dx = point.X - (_boxOrigin.X + hit.X)
                Dim dy = point.Y - (_boxOrigin.Y + hit.Y + lineCenter)
                Dim distance = dx * dx + dy * dy * 4.0
                If distance < bestDistance Then
                    best = index
                    bestDistance = distance
                End If
            Next
            Return best
        End Function

        Public Overrides Sub Render(context As DrawingContext)
            MyBase.Render(context)
            If Not _visible OrElse _editor Is Nothing OrElse Not _editor.IsVisible OrElse Not _editor.IsFocused Then Return
            If _fontSize <= 0 Then Return
            Dim ink = CapInk()
            If ink.IsEmpty Then Return
            If _allCaps OrElse _drawsSelection Then DrawSelection(context, ink)
            Dim hit = CaretAt(_editor.Text, _editor.CaretIndex)
            Dim x = _boxOrigin.X + hit.X
            Dim top = _boxOrigin.Y + hit.Y + ink.Top
            Dim start = New Point(x, top)
            Dim finish = New Point(x, top + ink.Height)
            ' Heller Kern mit dunkler Kontur bleibt auf Bild und Text jeder Farbe sichtbar.
            context.DrawLine(New Pen(Brushes.Black, 4.0), start, finish)
            context.DrawLine(New Pen(Brushes.White, 2.0), start, finish)
        End Sub

        ''' <summary>Die Auswahl an den Zeichenstellen des Renderers, Zeichen für Zeichen; ein
        ''' Zeilenwechsel liegt zwischen zwei Stellen verschiedener Höhe und bekommt kein Feld.
        ''' Höhe wie die Schreibmarke, oben und unten um ein Viertel des Grads erweitert. Die Stellen
        ''' fallen bei Text von rechts nach links (Arabisch, Hebräisch); das Feld reicht deshalb von
        ''' der kleineren zur größeren, nicht vom vorigen zum nächsten Zeichen.</summary>
        Private Sub DrawSelection(context As DrawingContext, ink As SkiaSharp.SKRect)
            Dim text = If(_editor.Text, "")
            Dim first = Math.Max(0, Math.Min(_editor.SelectionStart, _editor.SelectionEnd))
            Dim last = Math.Min(text.Length, Math.Max(_editor.SelectionStart, _editor.SelectionEnd))
            If last <= first Then Return
            Dim pad = _fontSize * 0.25
            Dim previous = CaretAt(text, first)
            For index = first To last - 1
                Dim [next] = CaretAt(text, index + 1)
                Dim width = Math.Abs([next].X - previous.X)
                If Math.Abs([next].Y - previous.Y) < 0.5 AndAlso width > 0 Then
                    Dim top = _boxOrigin.Y + previous.Y + ink.Top - pad
                    context.FillRectangle(SelectionFill,
                                          New Rect(_boxOrigin.X + Math.Min(previous.X, [next].X), top, width, ink.Height + 2 * pad))
                End If
                previous = [next]
            Next
        End Sub
    End Class
End Namespace
