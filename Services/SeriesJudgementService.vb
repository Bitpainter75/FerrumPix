Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>Was an einer Aufnahme gegen die beste ihrer Serie spricht. Die Reihenfolge ist die
    ''' der Pruefung: der erste zutreffende Grund gilt.</summary>
    Public Enum ShotWeakness
        None = 0
        EyesClosed = 1
        Softer = 2
    End Enum

    ''' <summary>Vergleicht die Aufnahmen einer Serie miteinander und nennt den Grund, aus dem eine
    ''' hinter der besten zurueckbleibt. Rechnet nur mit schon gemessenen Werten.
    '''
    ''' Ein Grund steht nur da, wo man ihn auch sieht. Lieber keiner als ein falscher: danach wird
    ''' verworfen.</summary>
    Public NotInheritable Class SeriesJudgementService

        ''' <summary>Ab hier gelten die Augen als geschlossen. Unter 0,5 mischen sich halb gesenkte
        ''' Lider darunter.</summary>
        Public Const ClosedBlink As Double = 0.55

        ''' <summary>Bis hier gelten sie als offen. Dazwischen liegt, was keine Aussage traegt.</summary>
        Public Const OpenBlink As Double = 0.35

        ''' <summary>Unter diesem Anteil der Schaerfe der besten Aufnahme ist eine andere sichtbar
        ''' weicher. Das Mass faellt mit dem Quadrat: ein halber Bildpunkt Unschaerfe (bei 1280
        ''' Punkten Kante) laesst rund ein Viertel uebrig. Ueber 0,3 entscheidet bei bewegten Serien
        ''' schon der andere Bildinhalt.</summary>
        Public Const SofterShare As Double = 0.3

        ''' <summary>So weit darf ein Gesicht zwischen zwei Aufnahmen wandern, in
        ''' Gesichtsgroessen, um noch als dasselbe zu gelten.</summary>
        Private Const SameFaceDistance As Double = 1.25
        Private Const SameFaceSizeRatio As Double = 1.67

        Private Sub New()
        End Sub

        ''' <summary>Je Aufnahme: hat ein Hauptgesicht die Augen geschlossen, das in einer anderen
        ''' Aufnahme der Serie offene Augen zeigt?
        '''
        ''' Der Vergleich traegt die Aussage. Wer in der ganzen Serie nach unten schaut oder gegen
        ''' die Sonne blinzelt, ergibt im Einzelbild denselben Wert wie ein Lidschluss; ohne offenes
        ''' Gegenstueck wird deshalb nichts behauptet.</summary>
        Public Shared Function ClosedEyes(readings As IReadOnlyList(Of EyeReading)) As Boolean()
            Dim result(readings.Count - 1) As Boolean
            For i = 0 To readings.Count - 1
                If readings(i) Is Nothing Then Continue For
                Dim own = i
                result(i) = readings(i).Faces.Any(
                    Function(face) face.Blink >= ClosedBlink AndAlso
                                   Enumerable.Range(0, readings.Count).Any(
                                       Function(other) other <> own AndAlso IsOpenIn(readings(other), face)))
            Next
            Return result
        End Function

        ''' <summary>Das naechstliegende Gesicht zaehlt, auch wenn ueber seine Augen nichts bekannt
        ''' ist: sonst sprange der Nachbar fuer den ein, der sich weggedreht hat.</summary>
        Private Shared Function IsOpenIn(reading As EyeReading, face As FaceEyes) As Boolean
            If reading Is Nothing Then Return False
            Dim nearest As FaceEyes = Nothing
            Dim nearestDistance = Double.MaxValue
            For Each candidate In reading.Faces
                Dim ratio = candidate.Size / face.Size
                If ratio > SameFaceSizeRatio OrElse ratio < 1 / SameFaceSizeRatio Then Continue For
                Dim dx = candidate.X - face.X, dy = candidate.Y - face.Y
                Dim distance = Math.Sqrt(dx * dx + dy * dy) / face.Size
                If distance < nearestDistance Then
                    nearestDistance = distance
                    nearest = candidate
                End If
            Next
            Return nearestDistance <= SameFaceDistance AndAlso nearest.IsKnown AndAlso nearest.Blink <= OpenBlink
        End Function

        ''' <summary>Der Grund je Aufnahme, gegen die beste gehalten. Die beste selbst hat
        ''' keinen.</summary>
        Public Shared Function Weaknesses(sharpness As IReadOnlyList(Of Double), eyesClosed As IReadOnlyList(Of Boolean),
                                          best As Integer) As ShotWeakness()
            Dim result(sharpness.Count - 1) As ShotWeakness
            For i = 0 To sharpness.Count - 1
                If i = best Then Continue For
                If eyesClosed(i) AndAlso Not eyesClosed(best) Then
                    result(i) = ShotWeakness.EyesClosed
                ElseIf sharpness(i) < sharpness(best) * SofterShare Then
                    result(i) = ShotWeakness.Softer
                End If
            Next
            Return result
        End Function
    End Class

End Namespace
