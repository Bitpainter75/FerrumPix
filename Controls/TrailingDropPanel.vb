Imports System
Imports Avalonia
Imports Avalonia.Controls

Namespace Controls
    ''' <summary>Legt seine Kinder nebeneinander und laesst HINTEN weg, was nicht mehr ganz passt. Kein
    ''' Kind wird gekuerzt; nach dem ersten, das nicht passt, kommt auch kein schmaleres mehr. Das
    ''' Gegenstueck zu <see cref="BreadcrumbPanel"/>, das vorn weglaesst.</summary>
    Public Class TrailingDropPanel
        Inherits Panel

        Private _shownCount As Integer = 0

        Public Sub New()
            ' Weggelassene Kinder liegen ausserhalb und duerfen nicht gezeichnet werden.
            ClipToBounds = True
        End Sub

        Protected Overrides Function MeasureOverride(availableSize As Size) As Size
            Dim unlimited = New Size(Double.PositiveInfinity, availableSize.Height)
            Dim used = 0.0
            Dim height = 0.0
            Dim fits = True
            _shownCount = 0
            For Each child In Children
                child.Measure(unlimited)
                If fits AndAlso used + child.DesiredSize.Width <= availableSize.Width Then
                    used += child.DesiredSize.Width
                    height = Math.Max(height, child.DesiredSize.Height)
                    _shownCount += 1
                Else
                    fits = False
                End If
            Next
            Return New Size(used, height)
        End Function

        Protected Overrides Function ArrangeOverride(finalSize As Size) As Size
            Dim x = 0.0
            For index = 0 To Children.Count - 1
                Dim child = Children(index)
                If index < _shownCount Then
                    child.Arrange(New Rect(x, 0, child.DesiredSize.Width, finalSize.Height))
                    x += child.DesiredSize.Width
                Else
                    child.Arrange(New Rect(-child.DesiredSize.Width - 10000.0, 0, child.DesiredSize.Width, finalSize.Height))
                End If
            Next
            Return finalSize
        End Function
    End Class
End Namespace
