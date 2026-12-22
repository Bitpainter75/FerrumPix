Imports System
Imports Avalonia
Imports Avalonia.Controls

Namespace Controls
    ''' <summary>Legt die Ebenen eines Pfads nebeneinander und laesst vorn weg, was nicht passt. Das
    ''' letzte Kind (der aktuelle Ordner) und das davor (der Ordner darueber) stehen immer da; sind
    ''' beide zusammen zu breit, kuerzen sie, der letzte auf mindestens drei Fuenftel.</summary>
    Public Class BreadcrumbPanel
        Inherits Panel

        ''' <summary>Anteil der Breite, der dem aktuellen Ordner neben dem darueber bleibt.</summary>
        Private Const CurrentShare As Double = 0.6

        Private _firstVisible As Integer = 0

        Public Sub New()
            ' Weggelassene Ebenen liegen ausserhalb und duerfen weder gezeichnet noch getroffen werden.
            ClipToBounds = True
        End Sub

        Protected Overrides Function MeasureOverride(availableSize As Size) As Size
            _firstVisible = 0
            If Children.Count = 0 Then Return New Size(0, 0)
            Dim unlimited = New Size(Double.PositiveInfinity, availableSize.Height)
            For Each child In Children
                child.Measure(unlimited)
            Next

            Dim last = Children.Count - 1
            Dim room = availableSize.Width
            Dim used = Children(last).DesiredSize.Width
            If last = 0 Then
                If used > room Then Children(last).Measure(New Size(room, availableSize.Height))
            Else
                Dim parentWidth = Children(last - 1).DesiredSize.Width
                If used + parentWidth > room Then
                    Dim currentRoom = Math.Max(room * CurrentShare, room - parentWidth)
                    Children(last).Measure(New Size(currentRoom, availableSize.Height))
                    Dim parentRoom = Math.Max(0.0, room - Children(last).DesiredSize.Width)
                    Children(last - 1).Measure(New Size(parentRoom, availableSize.Height))
                End If
                used = Children(last).DesiredSize.Width + Children(last - 1).DesiredSize.Width
                _firstVisible = last - 1
                While _firstVisible > 0 AndAlso used + Children(_firstVisible - 1).DesiredSize.Width <= room
                    _firstVisible -= 1
                    used += Children(_firstVisible).DesiredSize.Width
                End While
            End If

            Dim total = 0.0
            Dim height = 0.0
            For index = _firstVisible To last
                total += Children(index).DesiredSize.Width
                height = Math.Max(height, Children(index).DesiredSize.Height)
            Next
            Return New Size(Math.Min(total, room), height)
        End Function

        Protected Overrides Function ArrangeOverride(finalSize As Size) As Size
            Dim x = 0.0
            For index = 0 To Children.Count - 1
                Dim child = Children(index)
                If index < _firstVisible Then
                    child.Arrange(New Rect(-child.DesiredSize.Width - 10000.0, 0, child.DesiredSize.Width, finalSize.Height))
                Else
                    child.Arrange(New Rect(x, 0, child.DesiredSize.Width, finalSize.Height))
                    x += child.DesiredSize.Width
                End If
            Next
            Return finalSize
        End Function
    End Class
End Namespace
