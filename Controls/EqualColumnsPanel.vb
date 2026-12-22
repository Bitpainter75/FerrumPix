Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Layout

Namespace Controls

    ''' <summary>Eine Zeile gleich breiter Zellen mit festem Abstand, ueber die ganze Breite. Nur
    ''' sichtbare Kinder zaehlen: fehlt eines, teilen sich die uebrigen die Breite, es bleibt keine
    ''' Luecke.
    '''
    ''' WARUM NICHT UniformGrid. Dessen Zellen sind Bruchteile der Breite; mit Pixelrundung wird
    ''' jede fuer sich gerundet, und bei ungerader Innenbreite endete die letzte Zelle einen Punkt
    ''' hinter der Kante. Hier werden die KANTEN der Zellen auf Geraetepixel gerundet, nicht ihre
    ''' Breiten: die erste beginnt genau bei 0, die letzte endet genau an der Kante, und die
    ''' Breiten weichen hoechstens um ein Geraetepixel voneinander ab.</summary>
    Public Class EqualColumnsPanel
        Inherits Panel

        Public Shared ReadOnly SpacingProperty As StyledProperty(Of Double) =
            AvaloniaProperty.Register(Of EqualColumnsPanel, Double)(NameOf(Spacing), 0.0)

        Shared Sub New()
            AffectsMeasure(Of EqualColumnsPanel)(SpacingProperty)
        End Sub

        ''' <summary>Abstand zwischen zwei Zellen.</summary>
        Public Property Spacing As Double
            Get
                Return GetValue(SpacingProperty)
            End Get
            Set(value As Double)
                SetValue(SpacingProperty, value)
            End Set
        End Property

        Private Function VisibleChildren() As List(Of Control)
            Return Children.Where(Function(c) c.IsVisible).ToList()
        End Function

        Protected Overrides Function MeasureOverride(availableSize As Size) As Size
            Dim shown = VisibleChildren()
            If shown.Count = 0 Then Return New Size(0, 0)
            Dim gaps = Spacing * (shown.Count - 1)
            Dim cell = If(Double.IsInfinity(availableSize.Width), Double.PositiveInfinity,
                          Math.Max(0, (availableSize.Width - gaps) / shown.Count))
            Dim widest = 0.0
            Dim tallest = 0.0
            For Each child In shown
                child.Measure(New Size(cell, availableSize.Height))
                widest = Math.Max(widest, child.DesiredSize.Width)
                tallest = Math.Max(tallest, child.DesiredSize.Height)
            Next
            Dim width = If(Double.IsInfinity(availableSize.Width), widest * shown.Count + gaps, availableSize.Width)
            Return New Size(width, tallest)
        End Function

        Protected Overrides Function ArrangeOverride(finalSize As Size) As Size
            Dim shown = VisibleChildren()
            If shown.Count = 0 Then Return finalSize
            Dim scale = LayoutHelper.GetLayoutScale(Me)
            If scale <= 0 OrElse Double.IsNaN(scale) Then scale = 1.0
            Dim snap = Function(v As Double) Math.Round(v * scale, MidpointRounding.AwayFromZero) / scale
            Dim cell = Math.Max(0, (finalSize.Width - Spacing * (shown.Count - 1)) / shown.Count)
            For i = 0 To shown.Count - 1
                Dim left = snap(i * (cell + Spacing))
                Dim right = If(i = shown.Count - 1, finalSize.Width, snap(i * (cell + Spacing) + cell))
                shown(i).Arrange(New Rect(left, 0, Math.Max(0, right - left), finalSize.Height))
            Next
            Return finalSize
        End Function

    End Class

End Namespace
