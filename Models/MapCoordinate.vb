Namespace Models

    ''' <summary>Eine Stelle auf der Karte. Breite und Laenge stehen immer als Paar darin; einzeln
    ''' gebunden gaebe es dazwischen einen Augenblick mit alter Breite und neuer Laenge.</summary>
    Public NotInheritable Class MapCoordinate

        ''' <summary>Eine halbe Einheit der sechsten Nachkommastelle, also rund fuenf Zentimeter. So
        ''' genau steht eine Koordinate im Feld des Dialogs.</summary>
        Private Const Tolerance As Double = 0.0000006

        Public Sub New(latitude As Double, longitude As Double)
            Me.Latitude = latitude
            Me.Longitude = longitude
        End Sub

        Public ReadOnly Property Latitude As Double
        Public ReadOnly Property Longitude As Double

        Public Function Matches(other As MapCoordinate) As Boolean
            Return other IsNot Nothing AndAlso
                   Math.Abs(Latitude - other.Latitude) <= Tolerance AndAlso
                   Math.Abs(Longitude - other.Longitude) <= Tolerance
        End Function

    End Class

End Namespace
