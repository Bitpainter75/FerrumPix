Imports System.IO

Namespace Services

    ''' <summary>Der Name einer Kopie neben dem Original: "Name Copy.jpg", "Name Copy 2.jpg".
    '''
    ''' Das Wort kommt aus der Sprache der Oberfläche, derselbe Schlüssel wie beim Namen einer
    ''' duplizierten Ebene (GeneratedLayerNames). Vorher stand das deutsche "Kopie" fest an drei
    ''' Stellen (Vorschlag im Konfliktdialog, Duplizieren in der Galerie, gemeinsamer Stamm eines
    ''' Live Photos), und eine englische Oberfläche schlug "DSC_0234 Kopie.jpg" vor (Nutzerbefund).
    '''
    ''' Ein Dateiname wird nicht nachträglich übersetzt: die Kopie heißt in der Sprache, in der
    ''' sie entstanden ist.</summary>
    Public NotInheritable Class CopyFileNames

        Private Sub New()
        End Sub

        ''' <summary>Der Stamm der Kopie Nummer <paramref name="number"/>; die erste trägt keine Zahl.</summary>
        Public Shared Function CopyStem(stem As String, number As Integer) As String
            Dim word = LocalizationService.T("Kopie")
            If number <= 1 Then Return $"{stem} {word}"
            Return $"{stem} {word} {number.ToString(Globalization.CultureInfo.InvariantCulture)}"
        End Function

        ''' <summary>Der erste freie Pfad für eine Kopie von <paramref name="path"/> im selben Ordner,
        ''' für Dateien und Ordner. Ohne Ordner oder Namen kommt der Pfad selbst zurück.</summary>
        Public Shared Function UniqueCopyPath(path As String) As String
            If String.IsNullOrEmpty(path) Then Return path
            Dim folder = IO.Path.GetDirectoryName(path)
            Dim stem = IO.Path.GetFileNameWithoutExtension(path)
            Dim extension = IO.Path.GetExtension(path)
            If Directory.Exists(path) Then
                stem = IO.Path.GetFileName(path)
                extension = ""
            End If
            If String.IsNullOrWhiteSpace(folder) OrElse String.IsNullOrWhiteSpace(stem) Then Return path

            Dim number = 1
            Dim candidate As String
            Do
                candidate = IO.Path.Combine(folder, CopyStem(stem, number) & extension)
                number += 1
            Loop While File.Exists(candidate) OrElse Directory.Exists(candidate)
            Return candidate
        End Function

    End Class

End Namespace
