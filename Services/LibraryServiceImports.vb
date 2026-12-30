Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Der letzte Import, wie ihn der Katalog kennt: wann er lief und welche Dateien er neu
    ''' angelegt hat, in Katalogform (<see cref="LibraryService.PathKey"/>).</summary>
    Public NotInheritable Class ImportRunRecord
        Public Sub New(importedAt As DateTime, files As IReadOnlyList(Of String))
            Me.ImportedAt = importedAt
            Me.Files = files
        End Sub

        ''' <summary>Das Ende des Laufs in Ortszeit.</summary>
        Public ReadOnly Property ImportedAt As DateTime
        Public ReadOnly Property Files As IReadOnlyList(Of String)
    End Class

    ' Welche Datei durch welchen Import dazukam. Zwei eigene Tabellen und keine Spalte in ImageMeta:
    ' eine eingelesene Datei hat dort noch keine Zeile, und eine leere anzulegen gaebe sie als
    ' eingelesen aus. ALLE Laeufe bleiben stehen; der Filter "Letzter Import" fragt nur nach dem
    ' juengsten.
    Partial Public Class LibraryService

        Private Shared Sub EnsureImportTables(conn As SqliteConnection)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "CREATE TABLE IF NOT EXISTS ImportRun (" &
                    "  Id INTEGER PRIMARY KEY AUTOINCREMENT," &
                    "  ImportedAt TEXT NOT NULL" &
                    ");" &
                    "CREATE TABLE IF NOT EXISTS ImportFile (" &
                    "  FilePath TEXT PRIMARY KEY," &
                    "  RunId INTEGER NOT NULL" &
                    ");" &
                    "CREATE INDEX IF NOT EXISTS IX_ImportFile_RunId ON ImportFile(RunId)"
                cmd.ExecuteNonQuery()
            End Using
        End Sub

        ''' <summary>Haelt einen Import fest: die Dateien, die er NEU angelegt hat. Ein Lauf ohne neue
        ''' Datei hinterlaesst nichts und loest den vorigen nicht ab.
        '''
        ''' Ein Fehler steht im Protokoll und bricht nichts ab: die Bilder liegen laengst im Ziel, der
        ''' Import gilt.</summary>
        ''' <returns>True, wenn der Lauf im Katalog steht.</returns>
        Public Function RecordImport(newFiles As IEnumerable(Of String)) As Boolean
            Dim keys = If(newFiles, Enumerable.Empty(Of String)()).
                Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                Select(Function(p) PathKey(p)).Distinct(StringComparer.Ordinal).ToList()
            If keys.Count = 0 Then Return False
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        Dim runId As Long
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "INSERT INTO ImportRun(ImportedAt) VALUES($t); SELECT last_insert_rowid()"
                            cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
                            runId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                        End Using
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            ' Steht der Pfad noch von einem frueheren Lauf da, lag dort eine Datei, die
                            ' es nicht mehr gibt: sonst haette der Import einen anderen Namen genommen.
                            cmd.CommandText = "INSERT INTO ImportFile(FilePath, RunId) VALUES($p, $r) " &
                                              "ON CONFLICT(FilePath) DO UPDATE SET RunId = excluded.RunId"
                            Dim pathParameter = cmd.Parameters.Add("$p", SqliteType.Text)
                            cmd.Parameters.AddWithValue("$r", runId)
                            For Each key In keys
                                pathParameter.Value = key
                                cmd.ExecuteNonQuery()
                            Next
                        End Using
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.RecordImport", ex)
                Return False
            End Try
            SearchVocabulary.Invalidate()
            Return True
        End Function

        ''' <summary>Der juengste Import samt seinen Dateien, oder Nothing, wenn noch keiner
        ''' festgehalten ist. Die Nummer entscheidet und nicht die Uhrzeit: die Uhr eines Rechners kann
        ''' zurueckgestellt werden. Ob es die Dateien noch gibt, prueft der Aufrufer.</summary>
        Public Function GetLastImport() As ImportRunRecord
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Dim runId As Long
                    Dim stored As String
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Id, ImportedAt FROM ImportRun ORDER BY Id DESC LIMIT 1"
                        Using reader = cmd.ExecuteReader()
                            If Not reader.Read() Then Return Nothing
                            runId = reader.GetInt64(0)
                            stored = reader.GetString(1)
                        End Using
                    End Using
                    Dim files As New List(Of String)()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FilePath FROM ImportFile WHERE RunId = $r ORDER BY FilePath"
                        cmd.Parameters.AddWithValue("$r", runId)
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                files.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                    Dim moment As DateTime
                    If Not DateTime.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, moment) Then moment = DateTime.UtcNow
                    Return New ImportRunRecord(moment.ToLocalTime(), files)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetLastImport", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Eine Datei oder ein Ordner ist geloescht: ihre Vermerke gehen mit. Bliebe einer
        ''' stehen, zaehlte eine andere Datei, die spaeter unter demselben Namen dort liegt, zum
        ''' Import.</summary>
        Public Sub ForgetImportPath(deletedPath As String)
            If String.IsNullOrWhiteSpace(deletedPath) OrElse IsServerPseudoPath(deletedPath) OrElse
               PathIdentity.IsFilesystemRoot(deletedPath) Then Return
            Dim target = deletedPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            If target.Length = 0 Then Return
            Try
                Dim key = PathKey(target)
                Const Matching As String = "FROM ImportFile WHERE FilePath = $exact OR (FilePath >= $prefix AND FilePath < $upper)"
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    ' Erst fragen: das meiste Geloeschte kam nie durch einen Import (auch jede
                    ' Begleitdatei geht hier durch), und ein DELETE wartete auf den Schreiber eines
                    ' laufenden Durchgangs.
                    For Each statement In {"SELECT 1 " & Matching & " LIMIT 1", "DELETE " & Matching}
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText = statement
                            cmd.Parameters.AddWithValue("$exact", key)
                            cmd.Parameters.AddWithValue("$prefix", key & IO.Path.DirectorySeparatorChar)
                            cmd.Parameters.AddWithValue("$upper", key & ChrW(AscW(IO.Path.DirectorySeparatorChar) + 1))
                            If statement.StartsWith("SELECT", StringComparison.Ordinal) Then
                                If cmd.ExecuteScalar() Is Nothing Then Return
                            Else
                                cmd.ExecuteNonQuery()
                            End If
                        End Using
                    Next
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ForgetImportPath", ex)
                Return
            End Try
            SearchVocabulary.Invalidate()
        End Sub

        ''' <summary>Der Teil von <see cref="NormalizeStoredPaths"/> fuer die Importe, gebraucht nach
        ''' dem Zurueckspielen einer Sicherung von einem anderen System.</summary>
        Private Shared Sub NormalizeImportPaths(conn As SqliteConnection, tx As SqliteTransaction)
            For Each entry In ReadPathGroups(conn, tx, {"ImportFile"})
                Dim runId As Long
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = $"SELECT MAX(RunId) FROM ImportFile WHERE FilePath IN ({InList(cmd, entry.Value)})"
                    runId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                End Using
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = $"DELETE FROM ImportFile WHERE FilePath IN ({InList(cmd, entry.Value)}); " &
                                      "INSERT INTO ImportFile(FilePath, RunId) VALUES($key, $run)"
                    cmd.Parameters.AddWithValue("$key", entry.Key)
                    cmd.Parameters.AddWithValue("$run", runId)
                    cmd.ExecuteNonQuery()
                End Using
            Next
        End Sub

        ''' <summary>Die Vermerke zu Pfaden, die "Datenbank bereinigen" als verwaist entfernt.</summary>
        Private Shared Sub DeleteImportRows(conn As SqliteConnection, paths As IReadOnlyCollection(Of String))
            If paths Is Nothing OrElse paths.Count = 0 Then Return
            Using tx = conn.BeginTransaction()
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = "DELETE FROM ImportFile WHERE FilePath = $p"
                    Dim pathParameter = cmd.Parameters.Add("$p", SqliteType.Text)
                    For Each orphan In paths
                        pathParameter.Value = orphan
                        cmd.ExecuteNonQuery()
                    Next
                End Using
                tx.Commit()
            End Using
        End Sub

    End Class

End Namespace
