Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports FerrumPix.Models

Namespace Services

    ''' <summary>Erkennt Belichtungsreihen in einer Serie an Blende, Belichtungszeit und ISO. Die
    ''' Werte stehen schon am Element; gelesen wird keine Datei.
    '''
    ''' Die Aufnahmeart der Kamera hilft dabei nicht: sie zaehlt Reihen als Serie
    ''' (ExifService.GetCaptureMode).</summary>
    Public NotInheritable Class ExposureBracketService

        ''' <summary>So viele Stufen braucht eine Reihe. Zwei reichen bewusst nicht: das ist auch
        ''' jemand, der die Belichtung korrigiert und noch einmal ausloest.</summary>
        Public Const MinimumShots As Integer = 3

        ''' <summary>Kleinster Schritt zwischen zwei Stufen, in Blenden. Knapp unter einer halben,
        ''' weil die Kamera ihre Zeiten rundet (1/13, 1/15). Fuer kleinere Schritte siehe
        ''' <see cref="FineMinimumShots"/>.</summary>
        Private Const MinimumStep As Double = 0.45

        ''' <summary>So verschieden duerfen die Schritte einer Reihe sein, in Blenden.</summary>
        Private Const StepTolerance As Double = 0.4

        ''' <summary>Eine Reihe in Drittelschritten braucht so viele Stufen, und sie darf nicht
        ''' einfach heller oder dunkler werden: drei Aufnahmen mit je einem Drittel Unterschied
        ''' liefert auch die Belichtungsautomatik bei wechselndem Licht.</summary>
        Private Const FineMinimumShots As Integer = 5

        ''' <summary>So verschieden duerfen die Schritte einer feinen Reihe sein, in Blenden.</summary>
        Private Const FineStepTolerance As Double = 0.2

        ''' <summary>Naeher beieinander gelten zwei Aufnahmen als gleich belichtet.</summary>
        Friend Const SameExposure As Double = 0.25

        Private Sub New()
        End Sub

        ''' <summary>Die Belichtungsreihen einer Serie, jede mit ihren Aufnahmen in der Reihenfolge
        ''' der Belichtung. Eine Reihe endet, sobald sich eine Belichtung wiederholt: so bleiben
        ''' zwei Reihen direkt hintereinander zwei, und Aufnahmen gleicher Belichtung sind keine.</summary>
        Public Shared Function FindBrackets(shots As IReadOnlyList(Of StackShot)) As List(Of List(Of StackShot))
            Dim result As New List(Of List(Of StackShot))()
            If shots Is Nothing OrElse shots.Count < MinimumShots Then Return result
            ' Ein Objektiv ohne Kontakte meldet keine Blende, manche Datei keine ISO. Dann zaehlt der
            ' Rest, aber fuer alle Aufnahmen gleich - sonst stuende hier eine Stufe, die es nicht gab.
            Dim useAperture = shots.All(Function(s) s.Primary.ExifAperture.GetValueOrDefault() > 0)
            Dim useIso = shots.All(Function(s) s.Primary.ExifIso.GetValueOrDefault() > 0)

            Dim current As New List(Of (Shot As StackShot, Value As Double))()
            For Each shot In shots
                Dim value = ExposureValue(shot.Primary, useAperture, useIso)
                If Not value.HasValue Then
                    AddIfBracket(result, current)
                    current.Clear()
                    Continue For
                End If
                Dim measured = value.Value
                If current.Any(Function(c) Math.Abs(c.Value - measured) < SameExposure) Then
                    AddIfBracket(result, current)
                    current.Clear()
                End If
                current.Add((shot, measured))
            Next
            AddIfBracket(result, current)
            Return result
        End Function

        Private Shared Sub AddIfBracket(result As List(Of List(Of StackShot)), run As List(Of (Shot As StackShot, Value As Double)))
            If run.Count < MinimumShots Then Return
            ' Nach der Belichtung geordnet, nicht nach der Zeit: viele Kameras loesen in der Folge
            ' richtig, dunkler, heller aus.
            Dim sorted = run.OrderBy(Function(r) r.Value).ToList()
            Dim smallest = Double.MaxValue
            Dim largest = 0.0
            For i = 1 To sorted.Count - 1
                Dim distance = sorted(i).Value - sorted(i - 1).Value
                smallest = Math.Min(smallest, distance)
                largest = Math.Max(largest, distance)
            Next
            If smallest < MinimumStep Then
                If run.Count < FineMinimumShots OrElse largest - smallest > FineStepTolerance OrElse IsMonotonic(run) Then Return
            ElseIf largest - smallest > StepTolerance Then
                Return
            End If
            result.Add(sorted.Select(Function(r) r.Shot).ToList())
        End Sub

        ''' <summary>Wird die Folge durchgehend heller oder durchgehend dunkler?</summary>
        Private Shared Function IsMonotonic(run As List(Of (Shot As StackShot, Value As Double))) As Boolean
            Dim rising = 0
            For i = 1 To run.Count - 1
                If run(i).Value > run(i - 1).Value Then rising += 1
            Next
            Return rising = 0 OrElse rising = run.Count - 1
        End Function

        ''' <summary>Der Lichtwert einer Aufnahme auf ISO 100 bezogen, oder Nothing ohne
        ''' Belichtungszeit.</summary>
        Private Shared Function ExposureValue(item As ImageItem, useAperture As Boolean, useIso As Boolean) As Double?
            Return ExposureValue(ParseShutter(item.ExifShutterSpeed), If(item.ExifAperture, 0.0), If(item.ExifIso, 0), useAperture, useIso)
        End Function

        ''' <summary>Der Lichtwert aus Zeit, Blende und ISO (auf ISO 100 bezogen), oder Nothing ohne
        ''' Belichtungszeit. Auch fuer das Teilen nach dem Belichtungsmuster (MergeSeriesSplitter).</summary>
        Friend Shared Function ExposureValue(seconds As Double, aperture As Double, iso As Double,
                                             useAperture As Boolean, useIso As Boolean) As Double?
            If seconds <= 0 Then Return Nothing
            Dim value = -Math.Log2(seconds)
            If useAperture Then value += 2 * Math.Log2(aperture)
            If useIso Then value -= Math.Log2(iso / 100.0)
            Return value
        End Function

        ''' <summary>Sekunden aus dem Katalogtext der Belichtungszeit ("1/250 sec", "0.5 sec",
        ''' "2 sec"; siehe ExifService.FormatShutter), 0 wenn nicht lesbar.</summary>
        Friend Shared Function ParseShutter(text As String) As Double
            Dim cleaned = If(text, "").Trim()
            Dim length = 0
            While length < cleaned.Length AndAlso (Char.IsDigit(cleaned(length)) OrElse "./,".Contains(cleaned(length)))
                length += 1
            End While
            Dim parts = cleaned.Substring(0, length).Replace(","c, "."c).Split("/"c)
            Dim numerator, denominator As Double
            If parts.Length > 2 OrElse
               Not Double.TryParse(parts(0), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, numerator) Then Return 0
            If parts.Length = 1 Then Return numerator
            If Not Double.TryParse(parts(1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, denominator) OrElse
               denominator <= 0 Then Return 0
            Return numerator / denominator
        End Function
    End Class

End Namespace
