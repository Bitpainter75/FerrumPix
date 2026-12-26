Imports System
Imports System.Collections.Generic

' Der Weg eines gezogenen Strichs, wenn EIN Ereignis mehrere Zeigerpunkte traegt: Avalonia fasst
' wartende Bewegungen zusammen, solange der Oberflaechenfaden beschaeftigt ist, und reicht die
' uebersprungenen Punkte nur auf Nachfrage heraus. Hier steht allein die Rechnung; wer die Punkte
' holt und was er mit ihnen tut, steht in EditorView und in den Zuegen von Retusche und Verfluessigen.
Namespace Services

    Friend NotInheritable Class StrokeSampling

        Private Sub New()
        End Sub

        ''' <summary>Glaettet die Punkte eines Ereignisses. Die Glaettung folgt je EREIGNIS um den Anteil
        ''' <paramref name="follow"/>; auf jeden Punkt angewandt zoege sie mit jedem Zwischenpunkt
        ''' weniger nach, und dieselbe Einstellung fuehlte sich je nach Rechner und Maus anders an.
        ''' Jeder Punkt bekommt deshalb nur seinen Teil davon, und der letzte liegt genau dort, wo er
        ''' ohne Zwischenpunkte laege; der kleine Rest verteilt sich gleichmaessig auf den Weg.
        ''' Mit einem einzigen Punkt ist es die einfache Rechnung.</summary>
        Friend Shared Function Smooth(previous As Avalonia.Point, raw As IReadOnlyList(Of Avalonia.Point),
                                      follow As Double) As List(Of Avalonia.Point)
            Dim result As New List(Of Avalonia.Point)(raw.Count)
            If raw.Count = 0 Then Return result
            Dim last = raw(raw.Count - 1)
            Dim target = New Avalonia.Point(previous.X + (last.X - previous.X) * follow,
                                            previous.Y + (last.Y - previous.Y) * follow)
            If raw.Count > 1 Then
                Dim share = 1.0 - Math.Pow(Math.Max(0.0, 1.0 - follow), 1.0 / raw.Count)
                Dim current = previous
                For Each point In raw
                    current = New Avalonia.Point(current.X + (point.X - current.X) * share,
                                                 current.Y + (point.Y - current.Y) * share)
                    result.Add(current)
                Next
                Dim restX = target.X - current.X, restY = target.Y - current.Y
                For i As Integer = 0 To raw.Count - 2
                    Dim t = (i + 1) / CDbl(raw.Count)
                    result(i) = New Avalonia.Point(result(i).X + restX * t, result(i).Y + restY * t)
                Next
                result(raw.Count - 1) = target
            Else
                result.Add(target)
            End If
            Return result
        End Function

        ''' <summary>Laenge des Wegs von <paramref name="start"/> durch alle Punkte. Die Faktoren rechnen
        ''' die Einheit der Punkte (Prozent) in Bildpunkte um.</summary>
        Friend Shared Function PathLength(start As Avalonia.Point, points As IReadOnlyList(Of Avalonia.Point),
                                          scaleX As Double, scaleY As Double) As Double
            Dim total = 0.0
            Dim previous = start
            For Each point In points
                total += SegmentLength(previous, point, scaleX, scaleY)
                previous = point
            Next
            Return total
        End Function

        ''' <summary><paramref name="steps"/> Punkte in gleichen Abstaenden entlang des Wegs, ohne den
        ''' Anfang, der letzte genau auf dem Ende. Fuer Werkzeuge, die Tupfer setzen: je Zwischenpunkt
        ''' einen zu setzen hiesse, dass die Dichte und damit die Staerke davon abhaengt, wie viele
        ''' Punkte die Maus liefert.</summary>
        Friend Shared Function Resample(start As Avalonia.Point, points As IReadOnlyList(Of Avalonia.Point),
                                        scaleX As Double, scaleY As Double, steps As Integer) As List(Of Avalonia.Point)
            Dim result As New List(Of Avalonia.Point)()
            If points.Count = 0 OrElse steps < 1 Then Return result
            Dim total = PathLength(start, points, scaleX, scaleY)
            Dim index = 0
            Dim from = start
            Dim walked = 0.0
            Dim segment = SegmentLength(from, points(0), scaleX, scaleY)
            For s As Integer = 1 To steps - 1
                Dim wanted = total * s / steps
                While index < points.Count - 1 AndAlso walked + segment < wanted
                    walked += segment
                    from = points(index)
                    index += 1
                    segment = SegmentLength(from, points(index), scaleX, scaleY)
                End While
                Dim t = If(segment <= 0.0, 1.0, Math.Max(0.0, Math.Min(1.0, (wanted - walked) / segment)))
                result.Add(New Avalonia.Point(from.X + (points(index).X - from.X) * t,
                                              from.Y + (points(index).Y - from.Y) * t))
            Next
            result.Add(points(points.Count - 1))
            Return result
        End Function

        Private Shared Function SegmentLength(a As Avalonia.Point, b As Avalonia.Point,
                                              scaleX As Double, scaleY As Double) As Double
            Dim dx = (b.X - a.X) * scaleX, dy = (b.Y - a.Y) * scaleY
            Return Math.Sqrt(dx * dx + dy * dy)
        End Function

    End Class

End Namespace
