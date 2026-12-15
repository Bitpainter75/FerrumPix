Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>Teilt Aufnahmezeiten in Szenen: zusammen bleibt, was ohne laengere Pause
    ''' hintereinander entstand. Rechnet nur mit Zeiten, ohne Modell und ohne Dateizugriff.</summary>
    Public NotInheritable Class SceneGroupingService

        ''' <summary>So lange darf eine Pause in jedem Fall sein, ohne eine neue Szene zu beginnen.</summary>
        Public Shared ReadOnly MinimumGap As TimeSpan = TimeSpan.FromMinutes(20)

        ''' <summary>Laenger darf keine Pause in einer Szene sein, auch wenn selten fotografiert
        ''' wurde: eine Nacht trennt immer. Die Grenze haelt zugleich Suchlisten ueber Jahre
        ''' zusammen, deren uebliche Pause Tage betraegt. Gesetzt, nicht gemessen.</summary>
        Public Shared ReadOnly MaximumGap As TimeSpan = TimeSpan.FromHours(6)

        ''' <summary>Das Vielfache der ueblichen Pause (Median), ab dem eine neue Szene beginnt. Ein
        ''' Urlaubstag mit wenigen Bildern zerfaellt so nicht bei jedem Kaffee.</summary>
        Public Const MedianFactor As Double = 6.0

        Private Sub New()
        End Sub

        ''' <summary>Die Szenen einer Zeitenliste als Anfang und Ende, zeitlich aufsteigend. Die
        ''' Reihenfolge der Eingabe ist gleichgueltig.</summary>
        Public Shared Function Split(times As IEnumerable(Of DateTime)) As List(Of (Start As DateTime, [End] As DateTime))
            Dim result As New List(Of (Start As DateTime, [End] As DateTime))()
            Dim sorted = If(times, Enumerable.Empty(Of DateTime)()).ToArray()
            If sorted.Length = 0 Then Return result
            ' Der Aufruf kommt beim Neubau der Gruppen vom Anzeigefaden, und die Liste ist dort schon
            ' nach dem Datum sortiert: auf- oder absteigend. Absteigend reicht Umdrehen.
            If sorted(0) > sorted(sorted.Length - 1) Then Array.Reverse(sorted)
            If Not IsAscending(sorted) Then Array.Sort(sorted)
            Dim limit = GapLimit(sorted)
            Dim first = sorted(0)
            For i = 1 To sorted.Length - 1
                If sorted(i) - sorted(i - 1) <= limit Then Continue For
                result.Add((first, sorted(i - 1)))
                first = sorted(i)
            Next
            result.Add((first, sorted(sorted.Length - 1)))
            Return result
        End Function

        Private Shared Function IsAscending(times As DateTime()) As Boolean
            For i = 1 To times.Length - 1
                If times(i) < times(i - 1) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Die laengste Pause, die noch keine neue Szene beginnt.</summary>
        Friend Shared Function GapLimit(sorted As IReadOnlyList(Of DateTime)) As TimeSpan
            If sorted.Count < 2 Then Return MinimumGap
            Dim gaps(sorted.Count - 2) As Long
            For i = 1 To sorted.Count - 1
                gaps(i - 1) = (sorted(i) - sorted(i - 1)).Ticks
            Next
            Array.Sort(gaps)
            Dim scaled = gaps(gaps.Length \ 2) * MedianFactor
            Return TimeSpan.FromTicks(CLng(Math.Min(MaximumGap.Ticks, Math.Max(MinimumGap.Ticks, scaled))))
        End Function

        ''' <summary>Die Nummer der Szene, in die eine Zeit faellt, oder -1.</summary>
        Public Shared Function IndexOf(scenes As IReadOnlyList(Of (Start As DateTime, [End] As DateTime)), time As DateTime) As Integer
            Dim low = 0
            Dim high = If(scenes Is Nothing, -1, scenes.Count - 1)
            While low <= high
                Dim middle = (low + high) \ 2
                If time < scenes(middle).Start Then
                    high = middle - 1
                ElseIf time > scenes(middle).[End] Then
                    low = middle + 1
                Else
                    Return middle
                End If
            End While
            Return -1
        End Function
    End Class

End Namespace
