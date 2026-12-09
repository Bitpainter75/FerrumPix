Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading

Namespace Services

    ''' <summary>Wie ein lokaler Ordner fuer Ordnerbaum und Galerie dasteht.</summary>
    Public Enum FolderState
        ''' <summary>Auf der Platte vorhanden.</summary>
        Present
        ''' <summary>Liegt auf einem Laufwerk, das gerade nicht erreichbar ist (OfflineVolumes).
        ''' Geht immer vor <see cref="Missing"/>.</summary>
        Unreachable
        ''' <summary>Auf einem erreichbaren Laufwerk nicht mehr vorhanden und nicht im Papierkorb,
        ''' im Katalog aber noch mit Zeilen: ausserhalb der Anwendung geloescht.</summary>
        Missing
        ''' <summary>Weder auf der Platte noch im Katalog, oder im Papierkorb.</summary>
        Absent
    End Enum

    ''' <summary>Ein Unterordner mit seinem Zustand.</summary>
    Public Structure FolderEntry
        Public ReadOnly Path As String
        Public ReadOnly State As FolderState

        Public Sub New(folderPath As String, folderState As FolderState)
            Path = folderPath
            State = folderState
        End Sub
    End Structure

    ''' <summary>
    ''' Die EINE Regel, welche Unterordner ein Ordner hat und wie jeder davon dasteht. Ordnerbaum
    ''' (FolderNode) und Galerie (Ordnerkacheln, Sofortbestand, Abgleich, Ansicht offline) bauen
    ''' ihre Liste hier; vorher las jede Stelle die Platte selbst, und die Kacheln kannten den
    ''' Zustand nicht, den der Baum schon zeigte.
    '''
    ''' Ein erreichbarer Ordner liefert seine Unterordner von der Platte, dazu die, die nur noch
    ''' der Katalog kennt: liegt so einer auf einem nicht erreichbaren Laufwerk (ein Einhaengeort,
    ''' der beim Aushaengen verschwindet, etwa unter /run/media oder /Volumes), ist er
    ''' <see cref="FolderState.Unreachable"/>; sonst wurde er geloescht, und wenn er nicht im
    ''' Papierkorb liegt (TrashedFolders), ist er <see cref="FolderState.Missing"/>. EINE
    ''' Katalogabfrage je Ordner, nicht je Kind (LibraryService.GetCatalogSubfolders).
    '''
    ''' Ein Ordner, der selbst nicht erreichbar oder nicht mehr vorhanden ist, hat nur die
    ''' Unterordner aus dem Katalog, alle im selben Zustand. Die Platte wird dann nicht gefragt.
    ''' </summary>
    Public NotInheritable Class FolderListing

        Private Sub New()
        End Sub

        Private Shared _showCatalogOnlyFolders As Boolean = True

        ''' <summary>Die Einstellung "Ordner aus dem Katalog anzeigen" (AppSettings.
        ''' GalleryShowCatalogOnlyFolders), ab Werk an. Aus gibt es keine Ordner, die nur der
        ''' Katalog kennt: ein Ordner auf einem nicht erreichbaren Laufwerk und ein ausserhalb
        ''' geloeschter sind dann <see cref="FolderState.Absent"/>, und die Liste der Unterordner
        ''' fuehrt nur, was auf einem erreichbaren Laufwerk auf der Platte liegt.
        '''
        ''' NUR die Anzeige haengt daran. Die Frage nach dem Laufwerk steht auch ausgeschaltet VOR
        ''' jedem Blick auf die Platte, und die Riegel (FileOperationPolicy, Betrachter, Editor),
        ''' der Papierkorb und das Aufraeumen beim endgueltigen Loeschen gelten immer.</summary>
        Public Shared Property ShowCatalogOnlyFolders As Boolean
            Get
                Return Volatile.Read(_showCatalogOnlyFolders)
            End Get
            Set(value As Boolean)
                Volatile.Write(_showCatalogOnlyFolders, value)
            End Set
        End Property

        ''' <summary>Der Zustand eines Ordners. Zuerst das Laufwerk, dann die Platte, zuletzt der
        ''' Katalog und der Papierkorb; die beiden letzten nur fuer einen Ordner, den es nicht
        ''' gibt. Mit <see cref="ShowCatalogOnlyFolders"/> aus ist ein Ordner auf einem nicht
        ''' erreichbaren Laufwerk <see cref="FolderState.Absent"/>, ohne dass die Platte gefragt
        ''' wird, und der Katalog wird gar nicht gefragt.</summary>
        Public Shared Function StateOf(folderPath As String) As FolderState
            If String.IsNullOrWhiteSpace(folderPath) OrElse folderPath.Contains("://", StringComparison.Ordinal) Then Return FolderState.Absent
            Dim showCatalog = ShowCatalogOnlyFolders
            If OfflineVolumes.IsFolderUnreachable(folderPath) Then Return If(showCatalog, FolderState.Unreachable, FolderState.Absent)
            If Directory.Exists(folderPath) Then Return FolderState.Present
            If Not showCatalog Then Return FolderState.Absent
            Return If(IsMissingCatalogFolder(folderPath), FolderState.Missing, FolderState.Absent)
        End Function

        ''' <summary>Die Unterordner eines Ordners im Zustand <paramref name="state"/>, nach Namen
        ''' sortiert, versteckte nur mit <paramref name="showHidden"/>. Fehler beim Lesen der
        ''' Platte gehen an den Aufrufer, wie bei Directory.GetDirectories: ein Ordner, der sich
        ''' nicht lesen laesst, darf seine Katalogordner nicht als geloescht zeigen.</summary>
        Public Shared Function ListSubfolders(folderPath As String, state As FolderState, showHidden As Boolean) As List(Of FolderEntry)
            Dim result As New List(Of FolderEntry)()
            If String.IsNullOrEmpty(folderPath) OrElse state = FolderState.Absent Then Return result
            If state <> FolderState.Present Then
                If Not ShowCatalogOnlyFolders Then Return result
                For Each child In CatalogSubfolders(folderPath)
                    If IsShown(child, showHidden) Then result.Add(New FolderEntry(child, state))
                Next
                Return result
            End If

            ' Ueber DirectoryInfo statt Directory.GetDirectories: die Merkmale kommen mit dem Eintrag,
            ' und "versteckt" (AppData unter Windows) kostet so keinen zweiten Zugriff je Ordner.
            Dim onDiskInfos = New DirectoryInfo(folderPath).GetDirectories()
            Dim onDisk = onDiskInfos.Select(Function(d) Path.Combine(folderPath, d.Name)).ToArray()
            Dim diskSet As New HashSet(Of String)(onDisk, PathIdentity.Comparer)
            Dim showCatalog = ShowCatalogOnlyFolders
            For i = 0 To onDiskInfos.Length - 1
                Dim child = onDisk(i)
                If Not IsShown(child, onDiskInfos(i).Attributes, showHidden) Then Continue For
                If OfflineVolumes.IsFolderUnreachable(child) Then
                    ' Ein leerer Einhaengeort ohne Laufwerk. Ausgeschaltet faellt er weg: dahinter
                    ' laege nur die Ansicht aus dem Katalog, und die gibt es dann nicht.
                    If showCatalog Then result.Add(New FolderEntry(child, FolderState.Unreachable))
                Else
                    result.Add(New FolderEntry(child, FolderState.Present))
                End If
            Next
            If Not showCatalog Then
                result.Sort(Function(a, b) StringComparer.CurrentCultureIgnoreCase.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path)))
                Return result
            End If
            For Each child In CatalogSubfolders(folderPath)
                If diskSet.Contains(child) OrElse Not IsShown(child, showHidden) Then Continue For
                If OfflineVolumes.IsFolderUnreachable(child) Then
                    result.Add(New FolderEntry(child, FolderState.Unreachable))
                ElseIf Not TrashedFolders.IsTrashed(child) Then
                    result.Add(New FolderEntry(child, FolderState.Missing))
                End If
            Next
            result.Sort(Function(a, b) StringComparer.CurrentCultureIgnoreCase.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path)))
            Return result
        End Function

        ''' <summary>Liegt eine DATEI in einem Ordner, den es nicht mehr gibt? Fuer die letzten
        ''' Riegel vor Betrachter und Editor; der Katalog wird dafuer nicht gefragt.</summary>
        Public Shared Function IsInMissingFolder(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) OrElse filePath.Contains("://", StringComparison.Ordinal) Then Return False
            If OfflineVolumes.IsUnreachable(filePath) Then Return False
            Dim folder = Path.GetDirectoryName(filePath)
            Return Not String.IsNullOrEmpty(folder) AndAlso Not Directory.Exists(folder)
        End Function

        ''' <summary>Der kurze Grund, warum ein Element nur zum Ansehen da ist. EIN Text je Grund
        ''' fuer Statuszeile, Hinweise und Menues.</summary>
        Public Shared Function ReasonText(folderMissing As Boolean) As String
            Return If(folderMissing,
                      LocalizationService.T("Ordner nicht mehr vorhanden"),
                      LocalizationService.T("Laufwerk nicht erreichbar"))
        End Function

        ''' <summary>Der Satz ueber einer Ansicht aus dem Katalog.</summary>
        Public Shared Function ViewText(folderMissing As Boolean) As String
            Return If(folderMissing,
                      LocalizationService.T("Ordner nicht mehr vorhanden. Angezeigt wird der Stand aus dem Katalog, nur zum Ansehen."),
                      LocalizationService.T("Laufwerk nicht erreichbar. Angezeigt wird der Stand aus dem Katalog, nur zum Ansehen."))
        End Function

        Private Shared Function IsMissingCatalogFolder(folderPath As String) As Boolean
            Try
                Return LibraryService.Instance.HasCatalogRowsUnder(folderPath) AndAlso Not TrashedFolders.IsTrashed(folderPath)
            Catch ex As Exception
                DiagnosticLogService.LogException("FolderListing.MissingFolder", ex)
                Return False
            End Try
        End Function

        Private Shared Function CatalogSubfolders(folderPath As String) As List(Of String)
            Try
                Return LibraryService.Instance.GetCatalogSubfolders(folderPath)
            Catch ex As Exception
                DiagnosticLogService.LogException("FolderListing.CatalogSubfolders", ex)
                Return New List(Of String)()
            End Try
        End Function

        ''' <summary>Versteckte nur mit <paramref name="showHidden"/>, Systemordner von NAS und
        ''' Betriebssystem ("@eaDir", "#snapshot", "lost+found", siehe
        ''' FileOperationPolicy.IsSystemFolderName) nie, auch nicht mit eingeschalteten versteckten.</summary>
        Private Shared Function IsShown(folderPath As String, showHidden As Boolean) As Boolean
            Dim name = Path.GetFileName(folderPath)
            If FileOperationPolicy.IsSystemFolderName(name) Then Return False
            ' Der Datenordner nie, auch nicht mit eingeschalteten versteckten (IsInDataFolder).
            If FileOperationPolicy.IsInDataFolder(folderPath) Then Return False
            Return showHidden OrElse Not FileOperationPolicy.IsHiddenFolder(folderPath)
        End Function

        ''' <summary>Dasselbe fuer einen Ordner aus dem Lauf ueber die Platte, dessen Merkmale schon
        ''' vorliegen. Versteckt heisst auch das Merkmal des Dateisystems, nicht nur der Punkt
        ''' (FileOperationPolicy.IsHiddenFolderEntry).</summary>
        Private Shared Function IsShown(folderPath As String, attributes As FileAttributes, showHidden As Boolean) As Boolean
            Dim name = Path.GetFileName(folderPath)
            If FileOperationPolicy.IsSystemFolderName(name) Then Return False
            If FileOperationPolicy.IsInDataFolder(folderPath) Then Return False
            Return showHidden OrElse Not FileOperationPolicy.IsHiddenFolderEntry(name, attributes)
        End Function

    End Class

End Namespace
