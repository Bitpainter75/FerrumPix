Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Das Bild, das eine Ordnerkachel zeigt, mit dem Stand der Datei beim Suchen.</summary>
    Public NotInheritable Class FolderCover
        Public ReadOnly Property Path As String
        Public ReadOnly Property LastWriteTime As DateTime
        Public ReadOnly Property FileSize As Long
        ''' <summary>Der Name, den die Kachel des Bildes jetzt haette. Er aendert sich auch mit der
        ''' Beistelldatei (Drehung, Bearbeitung), die das Bild selbst nicht anfasst.</summary>
        Public ReadOnly Property TileName As String

        Public Sub New(coverPath As String, lastWriteTime As DateTime, fileSize As Long, tileName As String)
            Path = coverPath
            Me.LastWriteTime = lastWriteTime
            Me.FileSize = fileSize
            Me.TileName = If(tileName, "")
        End Sub

        Public Function IsSameAs(other As FolderCover) As Boolean
            Return other IsNot Nothing AndAlso String.Equals(Path, other.Path, StringComparison.Ordinal) AndAlso
                   LastWriteTime = other.LastWriteTime AndAlso FileSize = other.FileSize AndAlso
                   String.Equals(TileName, other.TileName, StringComparison.Ordinal)
        End Function
    End Class

    ''' <summary>
    ''' Sucht das Titelbild eines Ordners: das erste Bild nach Namen, sonst das erste Video, sonst
    ''' dasselbe in den ersten Unterordnern. Versteckte und verworfene Bilder zaehlen nicht,
    ''' Systemordner laesst <see cref="FolderListing"/> weg.
    '''
    ''' NIE AUF DEM ANZEIGEFADEN: ein Netzlaufwerk kann hier beliebig lange haengen.
    ''' </summary>
    Public NotInheritable Class FolderCoverService

        ''' <summary>Wie viele Unterordner gefragt werden, wenn der Ordner selbst nichts zeigt.</summary>
        Public Const MaxSubfolders As Integer = 12

        ''' So viele Dateien je Katalogfrage. Meist ist schon die erste nicht verworfen.
        Private Const CatalogBlock As Integer = 50

        Private Shared ReadOnly Extensions As New HashSet(Of String)(MediaFileTypes.Displayable, StringComparer.OrdinalIgnoreCase)

        Private Sub New()
        End Sub

        ''' <summary>Das Titelbild oder Nothing.</summary>
        ''' <param name="showHidden">Auch in versteckten Unterordnern suchen (Einstellung).</param>
        ''' <param name="isStillWanted">Bricht die Suche ab, sobald die Kachel nicht mehr gezeigt wird.</param>
        Public Shared Function Find(folderPath As String, showHidden As Boolean,
                                    Optional isStillWanted As Func(Of Boolean) = Nothing) As FolderCover
            If String.IsNullOrEmpty(folderPath) OrElse folderPath.Contains("://", StringComparison.Ordinal) Then Return Nothing
            If OfflineVolumes.IsFolderUnreachable(folderPath) Then Return Nothing
            Dim found = FindIn(folderPath, isStillWanted)
            If found IsNot Nothing Then Return found
            If IsAborted(isStillWanted) Then Return Nothing

            Dim subfolders As List(Of FolderEntry)
            Try
                subfolders = FolderListing.ListSubfolders(folderPath, FolderState.Present, showHidden)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return Nothing
            End Try
            For Each subfolder In subfolders.Where(Function(f) f.State = FolderState.Present).Take(MaxSubfolders)
                If IsAborted(isStillWanted) Then Return Nothing
                found = FindIn(subfolder.Path, isStillWanted)
                If found IsNot Nothing Then Return found
            Next
            Return Nothing
        End Function

        Private Shared Function IsAborted(isStillWanted As Func(Of Boolean)) As Boolean
            Return isStillWanted IsNot Nothing AndAlso Not isStillWanted()
        End Function

        Private Shared Function FindIn(folderPath As String, isStillWanted As Func(Of Boolean)) As FolderCover
            Dim images As New List(Of FileInfo)()
            Dim videos As New List(Of FileInfo)()
            Try
                For Each file In New DirectoryInfo(folderPath).EnumerateFiles()
                    If IsAborted(isStillWanted) Then Return Nothing
                    If Not Extensions.Contains(file.Extension) OrElse TemporaryNames.IsOwn(file.Name) OrElse IsHidden(file) Then Continue For
                    If MediaFileTypes.IsVideo(file.Name) Then videos.Add(file) Else images.Add(file)
                Next
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return Nothing
            End Try
            Return If(FirstNotRejected(images), FirstNotRejected(videos))
        End Function

        ''' Das Merkmal nur unter Windows: dort kommt es mit dem Verzeichniseintrag, sonst kostete es
        ''' je Datei einen eigenen Zugriff.
        Private Shared Function IsHidden(file As FileInfo) As Boolean
            If file.Name.StartsWith("."c) Then Return True
            Return OperatingSystem.IsWindows() AndAlso (file.Attributes And FileAttributes.Hidden) = FileAttributes.Hidden
        End Function

        Private Shared Function FirstNotRejected(files As List(Of FileInfo)) As FolderCover
            If files.Count = 0 Then Return Nothing
            Dim order = FileNameOrder.Current
            files.Sort(Function(a, b) order.Compare(a.Name, b.Name))
            For start = 0 To files.Count - 1 Step CatalogBlock
                Dim block = files.Skip(start).Take(CatalogBlock).ToList()
                Dim known = CatalogRows(block)
                For Each file In block
                    Dim meta As LibraryImageMeta = Nothing
                    If known.TryGetValue(file.FullName, meta) AndAlso meta.PickState < 0 Then Continue For
                    Dim cover = Describe(file)
                    If cover IsNot Nothing Then Return cover
                Next
            Next
            Return Nothing
        End Function

        ''' Ohne lesbaren Katalog gilt nichts als verworfen.
        Private Shared Function CatalogRows(files As List(Of FileInfo)) As Dictionary(Of String, LibraryImageMeta)
            Try
                Return LibraryService.Instance.GetMetaForPaths(files.Select(Function(f) f.FullName))
            Catch ex As Exception
                DiagnosticLogService.LogException("FolderCover.Catalog", ex)
                Return New Dictionary(Of String, LibraryImageMeta)()
            End Try
        End Function

        ''' Nothing, wenn die Datei inzwischen weg ist.
        Private Shared Function Describe(file As FileInfo) As FolderCover
            Try
                Dim size = file.Length
                Dim modified = file.LastWriteTime
                Return New FolderCover(file.FullName, modified, size,
                                       ThumbnailCacheService.CurrentTileName(file.FullName, modified, size, False))
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
