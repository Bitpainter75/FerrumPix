Imports System
Imports System.Collections.Generic
Imports Avalonia
Imports Avalonia.Input

Namespace Views

    ''' <summary>Ein Zeigerpunkt eines Zuges in den Punkten seiner Flaeche, mit seinem Druck. Gelesen an
    ''' einer Stelle fuer alle Ansichten, in denen gemalt wird (EditorView, MergeView).</summary>
    Friend Structure StrokeSample
        Public Position As Avalonia.Point
        Public Pressure As Single

        ''' <summary>ALLE Zeigerpunkte einer Bewegung in ihrer Reihenfolge, der juengste zuletzt. Ist der
        ''' Oberflaechenfaden beschaeftigt, fasst Avalonia wartende Bewegungen zu einer zusammen, und
        ''' GetPosition nennt nur die letzte; ein schneller Bogen wuerde damit eckig. Fuer alles, was aus
        ''' seinen Punkten einen WEG baut. Ein Griff oder Rahmen braucht nur die letzte Lage.
        '''
        ''' Von mehreren Punkten an derselben Stelle bleibt der juengste. Ohne Zwischenpunkte ist es
        ''' genau der eine, den GetPosition liefert. Ohne <paramref name="readsPressure"/> ist der Druck
        ''' ueberall 1.</summary>
        Friend Shared Function Read(e As PointerEventArgs, relativeTo As Visual,
                                    Optional readsPressure As Boolean = False) As List(Of StrokeSample)
            Dim points = e.GetIntermediatePoints(relativeTo)
            Dim samples As New List(Of StrokeSample)(points.Count)
            For Each point In points
                Dim sample = New StrokeSample With {
                    .Position = point.Position,
                    .Pressure = If(readsPressure, ClampedPressure(point), 1.0F)
                }
                If samples.Count > 0 AndAlso samples(samples.Count - 1).Position = sample.Position Then
                    samples(samples.Count - 1) = sample
                Else
                    samples.Add(sample)
                End If
            Next
            Return samples
        End Function

        ''' <summary>Der Druck eines Zeigerpunkts, begrenzt auf 0 bis 1.</summary>
        Friend Shared Function ClampedPressure(point As PointerPoint) As Single
            Return Math.Max(0.0F, Math.Min(1.0F, point.Properties.Pressure))
        End Function
    End Structure

End Namespace
