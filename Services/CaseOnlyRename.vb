Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Umbenennen einer Datei oder eines Ordners im selben Ordner, auch wenn sich NUR die
    ''' Schreibweise aendert ("band.jpg" zu "Band.jpg").
    '''
    ''' Unterscheidet das Laufwerk Gross und Klein nicht (Windows-Freigabe, NTFS, FAT, exFAT, APFS;
    ''' auch unter Linux), "gibt" es den neuen Namen schon: er fuehrt zur Datei selbst. Das ist kein
    ''' belegter Name. Unterscheidet das Laufwerk, kann dort dagegen wirklich eine andere Datei liegen,
    ''' und die wird nie ersetzt.
    '''
    ''' DIE KENNUNG IM DATEISYSTEM GENUEGT NICHT: zwei harte Links "Band.jpg" und "BAND.jpg" tragen
    ''' dieselbe und sind trotzdem zwei Eintraege. Den Ausschlag gibt die Liste des Ordners: dort muss
    ''' genau EIN Eintrag stehen, der ohne Ruecksicht auf die Schreibweise so heisst. Verschiedene
    ''' Kennungen oder ein Ordner, der sich nicht lesen laesst, heissen "belegt".
    '''
    ''' UEBER EINEN ZWISCHENNAMEN: File.Move und Directory.Move rufen unter Unix fuer denselben Inode
    ''' rename() auf, und das tut nichts und meldet Erfolg, wenn beide Namen zum selben Eintrag fuehren
    ''' (so gemessen an tmpfs ohne Unterscheidung). Der alte Name bliebe stehen.
    ''' </summary>
    Friend NotInheritable Class CaseOnlyRename

        Private Sub New()
        End Sub

        ''' <summary>Die Namen der Ordner, je Ordner einmal gelesen, fuer einen Lauf ueber viele Dateien:
        ''' sonst liefe fuer jede der ganze Ordner durch. Eine veraltete Liste kann nichts zerstoeren,
        ''' <see cref="ChangeSpelling"/> ersetzt nie eine andere Datei.</summary>
        Friend NotInheritable Class FolderNames
            Private ReadOnly _byFolder As New Dictionary(Of String, Dictionary(Of String, List(Of String)))(StringComparer.Ordinal)

            ''' <summary>Die Eintraege im Ordner von <paramref name="path"/>, die bis auf die
            ''' Schreibweise so heissen. Wirft, wenn sich der Ordner nicht lesen laesst.</summary>
            Friend Function SpellingsOf(path As String) As List(Of String)
                Dim folder = If(IO.Path.GetDirectoryName(path), "")
                Dim name = IO.Path.GetFileName(path)
                Dim names As Dictionary(Of String, List(Of String)) = Nothing
                Dim found As List(Of String) = Nothing
                If _byFolder.TryGetValue(folder, names) AndAlso names.TryGetValue(name, found) AndAlso found.Count > 0 Then Return found
                ' Noch nicht gelesen, oder der Eintrag kam erst danach dazu.
                names = New Dictionary(Of String, List(Of String))(StringComparer.OrdinalIgnoreCase)
                For Each entry In Directory.EnumerateFileSystemEntries(folder)
                    AddName(names, IO.Path.GetFileName(entry))
                Next
                _byFolder(folder) = names
                Return If(names.TryGetValue(name, found), found, New List(Of String)())
            End Function

            ''' <summary>Traegt ein eigenes Umbenennen im selben Ordner nach.</summary>
            Friend Sub NoteRenamed(source As String, target As String)
                Dim names As Dictionary(Of String, List(Of String)) = Nothing
                If Not _byFolder.TryGetValue(If(IO.Path.GetDirectoryName(source), ""), names) Then Return
                Dim oldName = IO.Path.GetFileName(source)
                Dim found As List(Of String) = Nothing
                If names.TryGetValue(oldName, found) Then found.Remove(oldName)
                AddName(names, IO.Path.GetFileName(target))
            End Sub

            Private Shared Sub AddName(names As Dictionary(Of String, List(Of String)), name As String)
                Dim found As List(Of String) = Nothing
                If Not names.TryGetValue(name, found) Then
                    found = New List(Of String)()
                    names(name) = found
                End If
                If Not found.Contains(name) Then found.Add(name)
            End Sub
        End Class

        ''' <summary>Gleicher Ordner, und die Namen unterscheiden sich nur in Gross und Klein? Reiner
        ''' Textvergleich; derselbe Name zaehlt nicht.</summary>
        Friend Shared Function DiffersOnlyInCase(source As String, target As String) As Boolean
            If String.IsNullOrEmpty(source) OrElse String.IsNullOrEmpty(target) Then Return False
            Dim a = Trimmed(source), b = Trimmed(target)
            Return String.Equals(Path.GetDirectoryName(a), Path.GetDirectoryName(b), StringComparison.Ordinal) AndAlso
                   Not String.Equals(a, b, StringComparison.Ordinal) AndAlso
                   String.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Fuehrt <paramref name="target"/> zu <paramref name="source"/> selbst, nur in anderer
        ''' Schreibweise? Dann ist der Name frei fuer sie. Im Zweifel False.</summary>
        Friend Shared Function IsSameEntry(source As String, target As String, Optional names As FolderNames = Nothing) As Boolean
            If Not DiffersOnlyInCase(source, target) Then Return False
            If Not Exists(source) OrElse Not Exists(target) Then Return False
            Dim sourceId = FileSystemIdentity.TryGet(source)
            Dim targetId = FileSystemIdentity.TryGet(target)
            ' Nur Kennungen derselben Herkunft vergleichen; ohne Kennung entscheidet die Ordnerliste.
            If sourceId.HasValue AndAlso targetId.HasValue AndAlso sourceId.Value.Wide = targetId.Value.Wide AndAlso
               Not sourceId.Value.Equals(targetId.Value) Then Return False
            Try
                Return If(names, New FolderNames()).SpellingsOf(Trimmed(source)).Count = 1
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                DiagnosticLogService.LogException("CaseOnlyRename.IsSameEntry", ex)
                Return False
            End Try
        End Function

        ''' <summary>Ist der neue Name von etwas anderem als der Quelle belegt?</summary>
        Friend Shared Function IsTaken(source As String, target As String, Optional names As FolderNames = Nothing) As Boolean
            If String.Equals(Trimmed(source), Trimmed(target), StringComparison.Ordinal) Then Return False
            Return Exists(target) AndAlso Not IsSameEntry(source, target, names)
        End Function

        ''' <summary>Benennt eine Datei oder einen Ordner im selben Ordner um. Ist der Name von etwas
        ''' anderem belegt, fliegt eine IOException, und nichts ist geschehen.</summary>
        Friend Shared Sub Rename(source As String, target As String, Optional names As FolderNames = Nothing)
            Dim origin = Trimmed(source), dest = Trimmed(target)
            If String.Equals(origin, dest, StringComparison.Ordinal) Then Return
            CatalogFileBatch.SettleUnder(origin)
            If Exists(dest) Then
                If Not IsSameEntry(origin, dest, names) Then
                    Throw New IOException(LocalizationService.T("Ein Element mit diesem Namen existiert bereits."))
                End If
                ChangeSpelling(origin, dest)
            ElseIf File.Exists(origin) Then
                File.Move(origin, dest)
            Else
                Directory.Move(origin, dest)
            End If
            names?.NoteRenamed(origin, dest)
        End Sub

        ''' <summary>Der Weg ueber den Zwischennamen. Beide Schritte sind reines Umbenennen
        ''' (Directory.Move, auch fuer Dateien): File.Move kopierte auf einem Laufwerk ohne harte Links
        ''' (FAT, viele Freigaben) die ganze Datei. Directory.Move lehnt ein vorhandenes Ziel ab.
        ''' Scheitert der zweite Schritt, bekommt die Datei ihren alten Namen zurueck.</summary>
        Private Shared Sub ChangeSpelling(source As String, target As String)
            Dim between = FileTransferJournal.NoteSpelling(source, target)
            Directory.Move(source, between)
            Try
                Directory.Move(between, target)
                ' Lag am Ziel inzwischen ein harter Link derselben Datei, hat rename() nichts getan.
                If Exists(between) Then Throw New IOException(LocalizationService.T("Ein Element mit diesem Namen existiert bereits."))
            Catch
                Try
                    Directory.Move(between, source)
                Catch backEx As Exception
                    DiagnosticLogService.LogException("CaseOnlyRename.Back", backEx)
                    ' Die Datei ist vollstaendig da, nur unter dem Zwischennamen: der gehoert in die Meldung.
                    Throw New IOException(LocalizationService.T("Umbenennen fehlgeschlagen") & ": " & between, backEx)
                End Try
                Throw
            End Try
        End Sub

        ''' <summary>Steht im Ordner ein Eintrag mit genau diesem Namen, in dieser Schreibweise?</summary>
        Friend Shared Function IsListedAs(path As String) As Boolean
            Try
                Return New FolderNames().SpellingsOf(Trimmed(path)).Contains(IO.Path.GetFileName(Trimmed(path)))
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return False
            End Try
        End Function

        ''' <summary>Liegt die Quelle noch unter ihrem alten Namen? Unterscheidet das Laufwerk Gross und Klein
        ''' nicht, fuehrt der alte Name auch nach dem Umbenennen zu ihr; dann sagt es die Liste des
        ''' Ordners.</summary>
        Friend Shared Function HasOldName(source As String, target As String) As Boolean
            If Not Exists(source) Then Return False
            Return Not DiffersOnlyInCase(source, target) OrElse IsListedAs(source) OrElse Not IsListedAs(target)
        End Function

        Private Shared Function Exists(path As String) As Boolean
            Return File.Exists(path) OrElse Directory.Exists(path)
        End Function

        Private Shared Function Trimmed(path As String) As String
            Return If(path, "").TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
        End Function

    End Class

End Namespace
