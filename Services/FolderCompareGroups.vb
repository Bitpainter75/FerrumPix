Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Die Gruppen des Ordnervergleichs: aus zwei bis vier Ordnern je ein Bild gleichen
    ''' Namens, verglichen ohne Endung (IMG_0001.CR3 im einen Ordner gehoert zu IMG_0001.jpg im
    ''' anderen). Reines Lesen ohne Zustand.
    '''
    ''' Die Regeln:
    ''' - Eine Gruppe entsteht nur, wenn der Name in JEDEM Ordner vorkommt. Alles andere faellt
    '''   still weg.
    ''' - Der Name zaehlt ohne Ruecksicht auf Gross- und Kleinschreibung, auf jeder Plattform. So
    '''   paart die Anwendung auch RAW und JPEG derselben Aufnahme (ImageStackService.BuildShots);
    '''   ein Export, der den Namen klein schreibt, bleibt so bei seinem Original.
    ''' - Liegen in einem Ordner mehrere Dateien desselben Namens, steht die, die auch im Stapel
    '''   der Galerie vorn stuende: das RAW vor dem JPEG, das JPEG vor dem HEIF (dieselbe Rangfolge
    '''   wie ImageStackService.CompanionRank), danach jedes andere Bildformat. Bei Gleichstand
    '''   entscheidet der Dateiname, damit jeder Lauf dieselbe Datei nimmt.
    ''' - Videos gehoeren nicht dazu, wie im Bildvergleich ueberhaupt; zusaetzliche Varianten einer
    '''   RAW auch nicht: verglichen wird die Datei selbst, so wie die Galerie sie als erste Kachel
    '''   zeigt.
    ''' - Geordnet sind die Gruppen nach dem Namen, in der Ordnung, in der der Betrachter die
    '''   Dateien eines Ordners zeigt (FileNameOrder).</summary>
    Public NotInheritable Class FolderCompareGroups

        Public Const MinFolders As Integer = 2
        Public Const MaxFolders As Integer = 4

        Private Sub New()
        End Sub

        ''' <summary>Die Gruppen der Ordner in ihrer Reihenfolge: je Gruppe ein Eintrag je Ordner,
        ''' an derselben Stelle wie der Ordner. Liest die Ordner von der Platte; ein Ordner, den es
        ''' nicht gibt, ergibt keine Gruppe.</summary>
        Public Shared Function Build(folders As IReadOnlyList(Of String)) As List(Of String())
            If folders Is Nothing OrElse folders.Count < MinFolders OrElse folders.Count > MaxFolders Then Return New List(Of String())()
            Dim listings As New List(Of IReadOnlyList(Of String))()
            For Each folder In folders
                If String.IsNullOrWhiteSpace(folder) OrElse Not Directory.Exists(folder) Then Return New List(Of String())()
                listings.Add(ListFolder(folder))
            Next
            Return FromListings(listings)
        End Function

        ''' <summary>Die Bilder eines Ordners, die in den Vergleich duerfen: was der Betrachter
        ''' zeigen kann, ohne Videos.</summary>
        Public Shared Function ListFolder(folder As String) As List(Of String)
            Return Directory.GetFiles(folder).
                Where(Function(f) MediaFileTypes.IsDisplayable(f) AndAlso Not VideoPreviewService.IsSupportedVideo(f)).
                ToList()
        End Function

        ''' <summary>Die Gruppen aus schon gelesenen Dateilisten, je Ordner eine. Die Regeln stehen
        ''' am Kopf der Klasse.</summary>
        Public Shared Function FromListings(listings As IReadOnlyList(Of IReadOnlyList(Of String))) As List(Of String())
            Dim result As New List(Of String())()
            If listings Is Nothing OrElse listings.Count < MinFolders OrElse listings.Count > MaxFolders Then Return result
            ' Je Ordner: Name ohne Endung, dazu die Datei, die fuer diesen Namen steht.
            Dim chosen As New List(Of Dictionary(Of String, String))()
            For Each listing In listings
                Dim byName As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
                For Each file In If(listing, Array.Empty(Of String)()).
                        Where(Function(f) Not String.IsNullOrWhiteSpace(f)).
                        OrderBy(Function(f) Rank(f)).
                        ThenBy(Function(f) Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).
                        ThenBy(Function(f) Path.GetFileName(f), StringComparer.Ordinal)
                    byName.TryAdd(NameKey(file), file)
                Next
                chosen.Add(byName)
            Next
            Dim order = FileNameOrder.Current
            For Each name In chosen(0).Keys.OrderBy(Function(n) n, order).ThenBy(Function(n) n, StringComparer.Ordinal)
                Dim group(chosen.Count - 1) As String
                Dim complete = True
                For i = 0 To chosen.Count - 1
                    If Not chosen(i).TryGetValue(name, group(i)) Then
                        complete = False
                        Exit For
                    End If
                Next
                If complete Then result.Add(group)
            Next
            Return result
        End Function

        ''' <summary>Der Name, ueber den gepaart wird: der Dateiname ohne Endung.</summary>
        Public Shared Function NameKey(filePath As String) As String
            Return Path.GetFileNameWithoutExtension(If(filePath, ""))
        End Function

        ''' <summary>Welche von mehreren Dateien gleichen Namens in einem Ordner fuer ihn steht:
        ''' kleiner ist vorn. RAW, dann JPEG, dann HEIF, dann alles andere.</summary>
        Friend Shared Function Rank(filePath As String) As Integer
            If RawPreviewService.IsSupportedRaw(filePath) Then Return 0
            Select Case Path.GetExtension(filePath).ToLowerInvariant()
                Case ".jpg", ".jpeg", ".jpe", ".jfif", ".jps" : Return 1
                Case ".heic", ".heif", ".hif" : Return 2
                Case Else : Return 3
            End Select
        End Function

    End Class

End Namespace
