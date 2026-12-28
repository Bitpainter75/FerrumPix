Namespace Models

    ''' <summary>Ein Kurzhinweis, der gezeigt wird, wie er ist: ein Pfad, ein Name.
    '''
    ''' KEIN STRING, und das ist der Zweck. Einen String uebersetzt LocalizationService.ApplyToTip vor
    ''' jedem Anzeigen und schreibt ihn dabei fest an das Steuerelement; ein gebundener Hinweis bliebe
    ''' danach auf seinem ersten Wert stehen. An einer Kopfzeile, die beim Rollen fuer die naechste
    ''' Gruppe wiederverwendet wird, stuende dort der Pfad eines anderen Ordners.</summary>
    Public NotInheritable Class PlainToolTip

        Private ReadOnly _text As String

        Public Sub New(text As String)
            _text = If(text, "")
        End Sub

        ''' <summary>Mit dem Leerzeichen am Ende, das auch LocalizationService an Kurzhinweise haengt:
        ''' es faengt bei krummer Skalierung den Bruchteil ab, der sonst das letzte Zeichen kostete.</summary>
        Public Overrides Function ToString() As String
            Return _text & " "
        End Function

    End Class

End Namespace
