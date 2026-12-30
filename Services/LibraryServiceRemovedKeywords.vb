Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Wo ein Stichwort neben dem Katalog stehen kann, getrennt nach den Quellen des
    ''' Einlesens (<see cref="KeywordImportService"/>).</summary>
    Friend Enum KeywordSource
        ''' <summary>In der Bilddatei selbst (XMP, IPTC, EXIF).</summary>
        ImageFile
        ''' <summary>In der XMP-Beistelldatei.</summary>
        Sidecar
        ''' <summary>In den Dateien und Katalogen anderer Entwickler (<see cref="Pp3SidecarService"/>).</summary>
        Foreign
    End Enum

    ''' <summary>Die Stichwoerter, die der Anwender einem Bild genommen hat und die in einer Quelle
    ''' noch stehen. Verglichen wird wie in der Tags-Spalte, von einem Pfad also das Blatt.</summary>
    Friend NotInheritable Class RemovedKeywords

        Private Const Separator As Char = ChrW(31)
        Private Shared ReadOnly Prefixes As New Dictionary(Of KeywordSource, Char) From {
            {KeywordSource.ImageFile, "F"c}, {KeywordSource.Sidecar, "X"c}, {KeywordSource.Foreign, "P"c}}

        Private ReadOnly _words As New Dictionary(Of KeywordSource, List(Of String))()

        ''' <summary>Hat sich seit dem Lesen etwas geaendert, das zurueckgeschrieben gehoert?</summary>
        Public Property Changed As Boolean

        Private Sub New()
            For Each source In Prefixes.Keys
                _words(source) = New List(Of String)()
            Next
        End Sub

        Public Shared Function Parse(stored As String) As RemovedKeywords
            Dim result As New RemovedKeywords()
            For Each entry In If(stored, "").Split(Separator, StringSplitOptions.RemoveEmptyEntries)
                For Each source In Prefixes
                    If entry.Length > 1 AndAlso entry(0) = source.Value Then result._words(source.Key).Add(entry.Substring(1))
                Next
            Next
            Return result
        End Function

        ''' <summary>Die Form fuer die Spalte: je Eintrag ein Buchstabe fuer die Quelle, dahinter das Wort.</summary>
        Public Overrides Function ToString() As String
            Return String.Join(Separator, Prefixes.SelectMany(Function(source) _words(source.Key).Select(Function(word) source.Value & word)))
        End Function

        Public ReadOnly Property IsEmpty As Boolean
            Get
                Return _words.Values.All(Function(list) list.Count = 0)
            End Get
        End Property

        Public Function Has(source As KeywordSource) As Boolean
            Return _words(source).Count > 0
        End Function

        ''' <summary>Die Woerter, die in der Quelle noch stehen, obwohl sie entfernt sind.</summary>
        Public Function Words(source As KeywordSource) As List(Of String)
            Return _words(source).ToList()
        End Function

        ''' <summary>Der Anwender hat <paramref name="removed"/> entfernt und fuehrt jetzt
        ''' <paramref name="wanted"/>. Wo ein entferntes Wort wirklich steht, ist hier noch offen; das
        ''' klaert <see cref="Without"/>, sobald die Quelle gelesen ist.</summary>
        Public Sub Note(removed As IEnumerable(Of String), wanted As IEnumerable(Of String))
            Dim keep = wanted.ToList()
            For Each source In Prefixes.Keys
                Assign(source, LibraryService.WithoutWords(CatalogMetadataService.MergeKeywords(_words(source), removed), keep))
            Next
        End Sub

        ''' <summary>Die Woerter einer eben gelesenen Quelle ohne die entfernten. Gemerkt bleibt nur,
        ''' was noch darin steht: vergibt ein anderes Programm ein Wort spaeter neu, gilt es wieder.</summary>
        Public Function Without(source As KeywordSource, words As List(Of String)) As List(Of String)
            Dim removed = _words(source)
            If removed.Count = 0 Then Return words
            Dim missing = LibraryService.WithoutWords(removed, words)
            Dim result = LibraryService.WithoutWords(words, removed)
            If missing.Count > 0 Then Assign(source, LibraryService.WithoutWords(removed, missing))
            Return result
        End Function

        ''' <summary>Die Quelle gibt es nicht mehr.</summary>
        Public Sub Clear(source As KeywordSource)
            Assign(source, New List(Of String)())
        End Sub

        Private Sub Assign(source As KeywordSource, words As List(Of String))
            If words.SequenceEqual(_words(source), StringComparer.Ordinal) Then Return
            _words(source) = words
            Changed = True
        End Sub

    End Class

    ''' <summary>Der Vermerk der entfernten Stichwoerter (Spalte ImageMeta.RemovedKeywords).
    '''
    ''' WOZU: Das Einlesen vereinigt, was in Datei und Beistelldateien steht, mit dem Katalog. Nimmt der
    ''' Anwender ein Wort weg, ohne dass die Datei mitgeschrieben wird, steht es dort weiter, und das
    ''' naechste Einlesen braechte es zurueck, gleich weshalb sich die Datei geaendert hat. Der
    ''' Vermerk ueberlebt das Beenden und zieht mit der Zeile um.
    '''
    ''' Lesen, Aendern und Schreiben des Vermerks laufen unter <see cref="KeywordGate"/>.</summary>
    Partial Public Class LibraryService

        Friend Function GetRemovedKeywords(filePath As String) As RemovedKeywords
            If String.IsNullOrWhiteSpace(filePath) Then Return RemovedKeywords.Parse("")
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT RemovedKeywords FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Return RemovedKeywords.Parse(TryCast(cmd.ExecuteScalar(), String))
                End Using
            End Using
        End Function

        ''' <summary>Schreibt den Vermerk zurueck, wenn er sich geaendert hat. Eine Zeile entsteht dabei nicht.</summary>
        Friend Sub SaveRemovedKeywords(filePath As String, removed As RemovedKeywords)
            If Not removed.Changed Then Return
            StoreRemovedKeywords(filePath, removed.ToString())
        End Sub

        ''' <summary>Unter dem Pfad liegt jetzt eine andere Datei: der Vermerk galt der alten.</summary>
        Friend Sub ForgetRemovedKeywords(filePath As String)
            SyncLock KeywordGate
                StoreRemovedKeywords(filePath, "")
            End SyncLock
        End Sub

        Private Sub StoreRemovedKeywords(filePath As String, stored As String)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "UPDATE ImageMeta SET RemovedKeywords=$w WHERE FilePath=$p AND IFNULL(RemovedKeywords,'')<>$w"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    cmd.Parameters.AddWithValue("$w", stored)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        End Sub

    End Class

End Namespace
