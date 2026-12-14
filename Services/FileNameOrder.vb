Imports System.Collections.Generic
Imports System.Globalization

Namespace Services

    ''' <summary>Die EINE Reihenfolge fuer Datei- und Ordnernamen: Ziffernfolgen zaehlen nach ihrem
    ''' Wert, also "IMG_2" vor "IMG_10", der Rest nach den Regeln der Sprache, ohne Ruecksicht auf
    ''' Gross und Klein. Galerie, Filmstreifen von Betrachter und Editor, Ordnerbaum und Freigaben
    ''' fragen hier, sonst blaetterte der Betrachter anders, als die Galerie zeigt.
    '''
    ''' ZWEITE UND DRITTE FRAGE: "IMG_2" und "IMG_02" sind nach dem Wert gleich. Ohne sie stuenden
    ''' solche Dateien in der Reihenfolge des Dateisystems, also je Rechner anders. Zuletzt
    ''' entscheidet der Zeichencode, damit nur wirklich gleiche Namen als gleich gelten.</summary>
    Public NotInheritable Class FileNameOrder
        Implements IComparer(Of String)

        Private Const ByValue As CompareOptions = CompareOptions.NumericOrdering Or CompareOptions.IgnoreCase

        Private ReadOnly _culture As CompareInfo
        Private ReadOnly _numeric As Boolean

        Private Sub New(culture As CompareInfo)
            _culture = culture
            Try
                culture.Compare("2", "10", ByValue)
                _numeric = True
            Catch ex As Exception When TypeOf ex Is PlatformNotSupportedException OrElse TypeOf ex Is ArgumentException
                ' Ohne Sprachdaten (ICU) kennt .NET die Ordnung nach Zahlenwert nicht: dann wie frueher.
                _numeric = False
            End Try
        End Sub

        ''' <summary>Fuer die gerade eingestellte Sprache. Einmal je Sortierung holen.</summary>
        Public Shared ReadOnly Property Current As FileNameOrder
            Get
                Dim wanted = CultureInfo.CurrentCulture.CompareInfo
                Dim known = _last
                If known Is Nothing OrElse Not known._culture.Equals(wanted) Then
                    known = New FileNameOrder(wanted)
                    _last = known
                End If
                Return known
            End Get
        End Property

        Private Shared _last As FileNameOrder

        Public Function Compare(x As String, y As String) As Integer Implements IComparer(Of String).Compare
            Dim result = _culture.Compare(x, y, If(_numeric, ByValue, CompareOptions.IgnoreCase))
            If result <> 0 Then Return result
            result = _culture.Compare(x, y, CompareOptions.None)
            If result <> 0 Then Return result
            Return String.CompareOrdinal(x, y)
        End Function

    End Class

End Namespace
