Imports System.Text

Namespace Services

    ''' <summary>
    ''' Meldet die Zeichentabellen ausserhalb von Unicode an (windows-1252 und Verwandte), die .NET
    ''' von sich aus nicht kennt.
    '''
    ''' Der XMP-Leser von MetadataExtractor weicht bei ungueltigem UTF-8 auf windows-1252 aus. Fehlt die
    ''' Tabelle, wirft er, und mit dem einen XMP-Block gehen alle Angaben der Datei verloren: Objektiv,
    ''' Zeitzone, Aufnahmedaten.
    ''' </summary>
    Public NotInheritable Class LegacyEncodings

        Private Sub New()
        End Sub

        ''' <summary>Vor dem ersten Lesen einer Datei zu rufen; mehrfach schadet nicht.</summary>
        Public Shared Sub Register()
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)
        End Sub

    End Class

End Namespace
