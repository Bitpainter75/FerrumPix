Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Ein von einem lokalen Modell erkannter Bildinhalt. Er ist bewusst KEIN Eintrag in
    ''' ImageMeta.Tags: manuelle/importierte Stichwörter und Modelltreffer haben eine andere Herkunft,
    ''' andere Bearbeitungsregeln und werden im Infopanel getrennt gezeigt.</summary>
    Public Class AiImageTag
        Public Property Canonical As String = ""
        Public Property Score As Single
        Public Property ModelKey As String = ""
        Public Property ModelVersion As String = ""

        Public ReadOnly Property DisplayText As String
            Get
                Return AiTagLocalizationService.Display(Canonical)
            End Get
        End Property

        Public ReadOnly Property ScoreText As String
            Get
                Return Score.ToString("P0", CultureInfo.CurrentCulture)
            End Get
        End Property
    End Class

    ''' <summary>Woran die Bildverschlagwortung erkennt, ob ein Bild erneut durch das Modell muss:
    ''' Aenderungszeit der Datei, Modell und Fassung der Auswahlregeln beim letzten Lauf.</summary>
    Public Structure AiTagScanStamp
        Public Property SourceModifiedAt As String
        Public Property ModelKey As String
        Public Property ModelVersion As String

        ''' <summary>Weicht der gemerkte Stand vom heutigen ab? Die Zeit als Zeitpunkt
        ''' (<see cref="FileTimeStamp"/>): eine andere Zeitzone schickt den Bestand nicht noch einmal
        ''' durch das Modell.</summary>
        Public Function Differs(sourceModifiedAt As String, modelKey As String, modelVersion As String) As Boolean
            Return Not FileTimeStamp.SameText(Me.SourceModifiedAt, sourceModifiedAt) OrElse
                   Not String.Equals(If(Me.ModelKey, ""), If(modelKey, ""), StringComparison.Ordinal) OrElse
                   Not String.Equals(If(Me.ModelVersion, ""), If(modelVersion, ""), StringComparison.Ordinal)
        End Function
    End Structure

    Partial Public Class LibraryService

        ''' <summary>Gibt es ueberhaupt erkannte Stichwoerter? Gemerkt, weil zwei heisse Pfade sonst
        ''' je Datei - beim Stichwortimport sogar je Stichwort - eine Abfrage stellten, und zwar
        ''' auch dann, wenn das Modell nie installiert und die Funktion nie eingeschaltet war. Bei
        ''' leerer Tabelle ist die Antwort immer dieselbe, und dann kostet der Weg gar nichts.</summary>
        Private Shared _anyAiTags As Boolean?
        Private Shared ReadOnly _anyAiTagsLock As New Object()

        Friend Function HasAnyAiTags() As Boolean
            SyncLock _anyAiTagsLock
                If _anyAiTags.HasValue Then Return _anyAiTags.Value
            End SyncLock
            Dim found As Boolean
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT 1 FROM AiImageTag LIMIT 1"
                        found = cmd.ExecuteScalar() IsNot Nothing
                    End Using
                End Using
            Catch
                ' Im Zweifel den teuren Weg gehen: lieber eine Abfrage zu viel als ein Stichwort,
                ' das faelschlich als Handarbeit im Katalog landet.
                Return True
            End Try
            SyncLock _anyAiTagsLock
                _anyAiTags = found
            End SyncLock
            Return found
        End Function

        ''' <summary>Nach jedem Schreiben: der gemerkte Stand kann nicht mehr stimmen.</summary>
        Private Shared Sub InvalidateAiTagPresence()
            SyncLock _anyAiTagsLock
                _anyAiTags = Nothing
            End SyncLock
            ' Gerufen nach jedem Schreiben der KI-Begriffe und beim Verschieben, Kopieren und
            ' Loeschen von Katalogzeilen: auch der Wortvorrat der Suche stimmt dann nicht mehr.
            SearchVocabulary.Invalidate()
        End Sub

        ''' <summary>Eine eigene Tabelle statt einer JSON-Spalte: die Suche braucht kanonische
        ''' Begriffe, die Anzeige Sprache und Score. Beides waere in ImageMeta.Tags nicht mehr
        ''' unterscheidbar und würde beim XMP-Import als Handarbeit zurückkehren.</summary>
        Private Shared Sub EnsureAiTagTables(conn As SqliteConnection)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "CREATE TABLE IF NOT EXISTS AiImageTag (" &
                    "  FilePath TEXT NOT NULL," &
                    "  Canonical TEXT NOT NULL COLLATE NOCASE," &
                    "  Score REAL NOT NULL," &
                    "  ModelKey TEXT NOT NULL DEFAULT ''," &
                    "  ModelVersion TEXT NOT NULL DEFAULT ''," &
                    "  SourceModifiedAt TEXT NOT NULL DEFAULT ''," &
                    "  GeneratedAt TEXT NOT NULL DEFAULT ''," &
                    "  PRIMARY KEY(FilePath, Canonical)" &
                    ");" &
                    "CREATE INDEX IF NOT EXISTS IX_AiImageTag_Canonical ON AiImageTag(Canonical);" &
                    "CREATE TABLE IF NOT EXISTS AiTagScan (" &
                    "  FilePath TEXT PRIMARY KEY," &
                    "  ModelKey TEXT NOT NULL DEFAULT ''," &
                    "  ModelVersion TEXT NOT NULL DEFAULT ''," &
                    "  SourceModifiedAt TEXT NOT NULL DEFAULT ''," &
                    "  GeneratedAt TEXT NOT NULL DEFAULT ''" &
                    ");"
                cmd.ExecuteNonQuery()
            End Using
            ' Die Merkliste der KI-Wörter, die FerrumPix zuletzt in die Beistelldatei dieses Bildes
            ' geschrieben hat (siehe NoteAiXmpWords). NULL heißt: kein Schreiben seit es die
            ' Spalte gibt. Eine Spalte in AiTagScan statt einer eigenen Tabelle, damit Umbenennen,
            ' Kopieren, Aufräumen und Pfadvereinheitlichung sie ohne eigenen Weg mitnehmen.
            AddMissingColumns(conn, "AiTagScan", {("XmpWords", "TEXT")})
            ' Dasselbe für die Bilddatei selbst, samt den Feldern (siehe NoteAiFileWords).
            AddMissingColumns(conn, "AiTagScan", {("FileWords", "TEXT")})
        End Sub

        ''' <summary>Ersetzt den Modellstand eines Bildes atomar. Treffer, die beim neuen Lauf nicht
        ''' mehr vorkommen, bleiben damit nicht als Geisterstichwörter zurück.</summary>
        Public Sub ReplaceAiTags(filePath As String, tags As IEnumerable(Of AiImageTag),
                                 sourceModifiedAt As String, modelKey As String, modelVersion As String)
            If Not IsCatalogWritable(filePath) OrElse FileOrigin.IsStale(filePath) Then Return
            Dim clean = If(tags, Enumerable.Empty(Of AiImageTag)()).
                Where(Function(t) t IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(t.Canonical)).
                GroupBy(Function(t) t.Canonical.Trim(), StringComparer.OrdinalIgnoreCase).
                Select(Function(g) g.OrderByDescending(Function(t) t.Score).First()).ToList()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        If FileOrigin.Blocks(filePath) Then Return
                        Using remove = conn.CreateCommand()
                            remove.Transaction = tx
                            remove.CommandText = "DELETE FROM AiImageTag WHERE FilePath=$p"
                            remove.Parameters.AddWithValue("$p", PathKey(filePath))
                            remove.ExecuteNonQuery()
                        End Using
                        For Each tag In clean
                            Using insert = conn.CreateCommand()
                                insert.Transaction = tx
                                insert.CommandText =
                                    "INSERT INTO AiImageTag(FilePath,Canonical,Score,ModelKey,ModelVersion,SourceModifiedAt,GeneratedAt) " &
                                    "VALUES($p,$c,$s,$k,$v,$m,$g)"
                                insert.Parameters.AddWithValue("$p", PathKey(filePath))
                                insert.Parameters.AddWithValue("$c", tag.Canonical.Trim())
                                insert.Parameters.AddWithValue("$s", tag.Score)
                                insert.Parameters.AddWithValue("$k", If(modelKey, ""))
                                insert.Parameters.AddWithValue("$v", If(modelVersion, ""))
                                insert.Parameters.AddWithValue("$m", If(sourceModifiedAt, ""))
                                insert.Parameters.AddWithValue("$g", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
                                insert.ExecuteNonQuery()
                            End Using
                        Next
                        Using scan = conn.CreateCommand()
                            scan.Transaction = tx
                            scan.CommandText =
                                "INSERT INTO AiTagScan(FilePath,ModelKey,ModelVersion,SourceModifiedAt,GeneratedAt) " &
                                "VALUES($p,$k,$v,$m,$g) ON CONFLICT(FilePath) DO UPDATE SET " &
                                "ModelKey=$k,ModelVersion=$v,SourceModifiedAt=$m,GeneratedAt=$g"
                            scan.Parameters.AddWithValue("$p", PathKey(filePath))
                            scan.Parameters.AddWithValue("$k", If(modelKey, ""))
                            scan.Parameters.AddWithValue("$v", If(modelVersion, ""))
                            scan.Parameters.AddWithValue("$m", If(sourceModifiedAt, ""))
                            scan.Parameters.AddWithValue("$g", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
                            scan.ExecuteNonQuery()
                        End Using
                        tx.Commit()
                    End Using
                End Using
                InvalidateAiTagPresence()
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörter", ex)
            End Try
        End Sub

        ''' <summary>Steht bei einem der Bilder mindestens ein KI-Stichwort? Das Kontextmenue fragt
        ''' das bei jedem Rechtsklick, siehe <see cref="AnyPathIn"/>.</summary>
        Public Function AnyAiTags(filePaths As IEnumerable(Of String)) As Boolean
            If Not HasAnyAiTags() Then Return False
            Return AnyPathIn("AiImageTag", "", filePaths, "Bibliothek.AnyAiTags")
        End Function

        ''' <summary>Entfernt die KI-Stichwoerter der Bilder aus dem Katalog. Der Vermerk, dass das
        ''' Bild analysiert wurde (AiTagScan), BLEIBT: sonst brachte der naechste Kataloglauf die eben
        ''' entfernten Begriffe still zurueck. Wieder her kommen sie nur ueber "KI-Stichwoerter neu
        ''' analysieren". Ist das Schreiben nach XMP an, wird die Beistelldatei neu geschrieben, dann
        ''' ohne die KI-Begriffe; sonst kaemen sie beim naechsten Metadatenimport als gewoehnliche
        ''' Stichwoerter zurueck. Liefert die Zahl der Bilder, die welche hatten.</summary>
        Public Function RemoveAiTags(filePaths As IEnumerable(Of String)) As Integer
            If filePaths Is Nothing Then Return 0
            Dim paths = filePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).Distinct(PathIdentity.Comparer).ToList()
            If paths.Count = 0 Then Return 0
            Dim changed As New List(Of String)()
            ' Vor dem Löschen: ohne Merkliste sind die eigenen Wörter der Beistelldatei die
            ' englischen Begriffe, und die stehen danach nicht mehr im Katalog.
            Dim formerOwn As New Dictionary(Of String, HashSet(Of String))(StringComparer.Ordinal)
            If AppSettingsService.Load().WriteAiTagsToXmp Then
                For Each path In paths
                    Dim ours = GetOwnAiXmpWords(path)
                    If ours IsNot Nothing Then formerOwn(path) = ours
                Next
            End If
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "DELETE FROM AiImageTag WHERE FilePath=$p"
                            Dim pParam = cmd.Parameters.Add("$p", SqliteType.Text)
                            For Each path In paths
                                pParam.Value = PathKey(path)
                                If cmd.ExecuteNonQuery() > 0 Then changed.Add(path)
                            Next
                        End Using
                        tx.Commit()
                    End Using
                End Using
                InvalidateAiTagPresence()
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterEntfernen", ex)
                Return 0
            End Try
            For Each path In changed
                If IsServerPseudoPath(path) OrElse Not File.Exists(path) Then Continue For
                Dim ours As HashSet(Of String) = Nothing
                formerOwn.TryGetValue(path, ours)
                SyncAiTagsToXmp(path, ours)
                KeywordFileWriter.QueueAi(path)
            Next
            Return changed.Count
        End Function

        ''' <summary>FerrumPix hat nur Angaben in die Bilddatei geschrieben, das Bild ist dasselbe:
        ''' die Vermerke der Bildanalyse und der Gesichtssuche ziehen auf die neue Änderungszeit
        ''' nach. Sonst liefe beides beim nächsten Indexlauf erneut und brächte entfernte Begriffe
        ''' zurück. War ein Vermerk schon vorher veraltet, bleibt er es.</summary>
        ''' <param name="modifiedBefore">Änderungszeit der Datei vor dem Schreiben.</param>
        Friend Sub CarryScanStamps(filePath As String, modifiedBefore As DateTime)
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) Then Return
            Try
                Dim modifiedAfter = File.GetLastWriteTime(filePath)
                If modifiedAfter = modifiedBefore Then Return
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    For Each table In {"AiTagScan", "ScannedImage"}
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText = $"SELECT SourceModifiedAt FROM {table} WHERE FilePath=$p"
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            If Not FileTimeStamp.Matches(TryCast(cmd.ExecuteScalar(), String), modifiedBefore) Then Continue For
                            cmd.CommandText = $"UPDATE {table} SET SourceModifiedAt=$m WHERE FilePath=$p"
                            cmd.Parameters.AddWithValue("$m", modifiedAfter.ToString("o", CultureInfo.InvariantCulture))
                            cmd.ExecuteNonQuery()
                        End Using
                    Next
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwortVermerk", ex)
            End Try
        End Sub

        ''' <summary>Entfernt EINEN erkannten Begriff von einem Bild, nach den Regeln von
        ''' <see cref="RemoveAiTags"/>: der Analysevermerk bleibt, und die Beistelldatei zieht nach.
        ''' Serverbilder liegen im Index ihrer Quelle; auf dem Server selbst steht der Begriff nicht.
        ''' False, wenn das Bild ihn nicht trug oder das Entfernen scheiterte.</summary>
        Public Function RemoveAiTag(filePath As String, canonical As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) OrElse String.IsNullOrWhiteSpace(canonical) Then Return False
            Dim remoteId As String = Nothing, remoteName As String = Nothing
            Dim removed = False
            If ImmichService.TryParsePseudoPath(filePath, remoteId, remoteName) Then
                removed = ImmichIndexService.Instance.RemoveAiTag(ImmichService.ServerKey, remoteId, canonical)
                If removed Then InvalidateAiTagPresence()
                Return removed
            End If
            If NextcloudService.TryParsePseudoPath(filePath, remoteId, remoteName) Then
                removed = NextcloudIndexService.Instance.RemoveAiTag(NextcloudService.ServerKey, remoteId, canonical)
                If removed Then InvalidateAiTagPresence()
                Return removed
            End If
            ' Wie bei RemoveAiTags: die eigenen Wörter vor dem Löschen feststellen.
            Dim formerOwn = GetOwnAiXmpWords(filePath)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "DELETE FROM AiImageTag WHERE FilePath=$p AND Canonical=$c"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.Parameters.AddWithValue("$c", canonical)
                        removed = cmd.ExecuteNonQuery() > 0
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwortEntfernen", ex)
                Return False
            End Try
            If Not removed Then Return False
            InvalidateAiTagPresence()
            If File.Exists(filePath) Then
                SyncAiTagsToXmp(filePath, formerOwn)
                KeywordFileWriter.QueueAi(filePath)
            End If
            Return True
        End Function

        ''' <summary>Zu jedem gewünschten kanonischen Begriff die Pfade, die ihn tragen - in EINER
        ''' Abfrage. Das Gegenstück zu <see cref="GetPathsByTag"/> für die erkannten Stichwörter;
        ''' gebraucht für die Zahl an einer zusammengefassten Zeile der Filterliste.</summary>
        Public Function GetPathsByCanonical(canonicals As IEnumerable(Of String)) As Dictionary(Of String, HashSet(Of String))
            Dim result As New Dictionary(Of String, HashSet(Of String))(StringComparer.OrdinalIgnoreCase)
            Dim wanted = If(canonicals, Enumerable.Empty(Of String)()).
                         Where(Function(c) Not String.IsNullOrWhiteSpace(c)).
                         Select(Function(c) c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            For Each canonical In wanted
                result(canonical) = New HashSet(Of String)(StringComparer.Ordinal)
            Next
            If wanted.Count = 0 Then Return result
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        Dim slots As New List(Of String)()
                        For index = 0 To wanted.Count - 1
                            Dim parameter = "$c" & index.ToString(CultureInfo.InvariantCulture)
                            slots.Add(parameter)
                            cmd.Parameters.AddWithValue(parameter, wanted(index))
                        Next
                        cmd.CommandText = "SELECT Canonical,FilePath FROM AiImageTag WHERE Canonical IN (" & String.Join(",", slots) & ")"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If reader.IsDBNull(0) OrElse reader.IsDBNull(1) Then Continue While
                                Dim paths As HashSet(Of String) = Nothing
                                If result.TryGetValue(reader.GetString(0), paths) Then paths.Add(reader.GetString(1))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KiStichwortPfadeJeBegriff", ex)
            End Try
            Return result
        End Function

        ''' <summary>Zu jedem Bildpfad seine kanonischen KI-Begriffe, in EINER Abfrage.
        '''
        ''' Fuer den Suchdurchlauf, aus demselben Grund wie <see cref="GetPersonNamesByPath"/>: der
        ''' freie Suchtext vergleicht gegen Dateiname, manuelle UND erkannte Stichwoerter, und eine
        ''' eigene Abfrage je Bild liesse bei zehntausenden Fotos die Oberflaeche stehen. Bei leerer
        ''' Tabelle kostet der Weg gar nichts - dann gibt es auch nichts zu vergleichen.</summary>
        Public Function GetAiTagsByPath() As Dictionary(Of String, List(Of String))
            Dim result As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            If Not HasAnyAiTags() Then Return result
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FilePath,Canonical FROM AiImageTag"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If reader.IsDBNull(0) OrElse reader.IsDBNull(1) Then Continue While
                                Dim path = reader.GetString(0)
                                Dim canonicals As List(Of String) = Nothing
                                If Not result.TryGetValue(path, canonicals) Then
                                    canonicals = New List(Of String)()
                                    result(path) = canonicals
                                End If
                                canonicals.Add(reader.GetString(1))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterJePfad", ex)
            End Try
            Return result
        End Function

        Public Function GetAiTags(filePath As String) As List(Of AiImageTag)
            Dim result As New List(Of AiImageTag)()
            If String.IsNullOrWhiteSpace(filePath) Then Return result
            Dim assetId As String = Nothing, fileName As String = Nothing
            If ImmichService.TryParsePseudoPath(filePath, assetId, fileName) Then
                Return ImmichIndexService.Instance.GetAiTags(ImmichService.ServerKey, assetId)
            End If
            If NextcloudService.TryParsePseudoPath(filePath, assetId, fileName) Then
                Return NextcloudIndexService.Instance.GetAiTags(NextcloudService.ServerKey, assetId)
            End If
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "SELECT Canonical,Score,ModelKey,ModelVersion FROM AiImageTag WHERE FilePath=$p " &
                            "ORDER BY Score DESC, Canonical COLLATE NOCASE"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result.Add(New AiImageTag With {
                                    .Canonical = reader.GetString(0), .Score = CSng(reader.GetDouble(1)),
                                    .ModelKey = reader.GetString(2), .ModelVersion = reader.GetString(3)})
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterLesen", ex)
            End Try
            Return result
        End Function

        ''' <summary>Nur KI-Stichwörter lokaler Dateien, ohne die getrennten Server-Indizes.</summary>
        Public Function GetLocalAiTagCounts() As List(Of (Canonical As String, Count As Integer))
            Dim result As New List(Of (Canonical As String, Count As Integer))()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Canonical,COUNT(DISTINCT FilePath) FROM AiImageTag GROUP BY Canonical ORDER BY Canonical COLLATE NOCASE"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result.Add((reader.GetString(0), reader.GetInt32(1)))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwortZahlen", ex)
            End Try
            Return result.OrderBy(Function(x) x.Canonical, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Alle KI-Stichwörter, für bestehende globale Auswertungen inklusive Server.</summary>
        Public Function GetAiTagCounts() As List(Of (Canonical As String, Count As Integer))
            Dim result = GetLocalAiTagCounts()
            For Each serverCount In ImmichIndexService.Instance.GetAiTagCounts().Concat(NextcloudIndexService.Instance.GetAiTagCounts())
                Dim existing = result.FindIndex(Function(x) String.Equals(x.Canonical, serverCount.Canonical, StringComparison.OrdinalIgnoreCase))
                If existing >= 0 Then result(existing) = (result(existing).Canonical, result(existing).Count + serverCount.Count) Else result.Add(serverCount)
            Next
            Return result.OrderBy(Function(x) x.Canonical, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Traegt dieses Bild einen erkannten Begriff, den der Filter meint? Laeuft je Bild
        ''' des durchsuchten Bestands, deshalb EINE indizierte Abfrage mit LIMIT 1 statt aller
        ''' Treffer der Datei - und bei leerer Tabelle gar keine.</summary>
        Public Function MatchesAiTagQuery(filePath As String, queries As IEnumerable(Of String)) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Dim wanted = If(queries, Enumerable.Empty(Of String)()).
                SelectMany(Function(query) AiTagLocalizationService.CanonicalsForQuery(query)).
                Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If wanted.Count = 0 Then Return False
            ' Serverpfade liegen in getrennten SQLite-Indizes. Der zentrale Leser verteilt nach
            ' Pseudo-Schema und vermeidet damit eine Datenbankabfrage gegen den falschen Katalog.
            Dim remoteId As String = Nothing, remoteName As String = Nothing
            If ImmichService.TryParsePseudoPath(filePath, remoteId, remoteName) OrElse NextcloudService.TryParsePseudoPath(filePath, remoteId, remoteName) Then
                Return GetAiTags(filePath).Any(Function(tag) wanted.Contains(tag.Canonical, StringComparer.OrdinalIgnoreCase))
            End If
            If Not HasAnyAiTags() Then Return False
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        Dim slots As New List(Of String)()
                        For index = 0 To wanted.Count - 1
                            Dim parameter = "$c" & index.ToString(CultureInfo.InvariantCulture)
                            slots.Add(parameter)
                            cmd.Parameters.AddWithValue(parameter, wanted(index))
                        Next
                        cmd.CommandText = "SELECT 1 FROM AiImageTag WHERE FilePath=$p AND Canonical IN (" &
                                          String.Join(",", slots) & ") LIMIT 1"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Return cmd.ExecuteScalar() IsNot Nothing
                    End Using
                End Using
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Die Pfade lokaler Bilder mit mindestens einem KI-Stichwort. Dieser Weg wird
        ''' für die Filterleiste genutzt, damit ein Klick nicht erst jede Katalogdatei prüfen muss.</summary>
        Public Function GetPathsForAiTags(queries As IEnumerable(Of String)) As List(Of String)
            Dim wanted = If(queries, Enumerable.Empty(Of String)()).
                         SelectMany(Function(query) AiTagLocalizationService.CanonicalsForQuery(query)).
                         Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            Dim result As New List(Of String)()
            If wanted.Count = 0 Then Return result
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        Dim slots As New List(Of String)()
                        For index = 0 To wanted.Count - 1
                            Dim parameter = "$c" & index.ToString(CultureInfo.InvariantCulture)
                            slots.Add(parameter)
                            cmd.Parameters.AddWithValue(parameter, wanted(index))
                        Next
                        cmd.CommandText = "SELECT DISTINCT FilePath FROM AiImageTag WHERE Canonical IN (" & String.Join(",", slots) & ")"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If Not reader.IsDBNull(0) Then result.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KiStichwortPfade", ex)
            End Try
            Return result
        End Function

        ''' <summary>Gibt es überhaupt eine Merkliste geschriebener KI-Wörter (AiTagScan.XmpWords)?
        ''' Gemerkt wie <see cref="HasAnyAiTags"/>: ohne beides kostet der Filter beim Einlesen
        ''' keine Abfrage. Nach dem ersten eigenen Schreiben gilt es bis zum Neustart als True; ein
        ''' veraltetes True kostet nur eine Abfrage, nie ein Stichwort.</summary>
        Private Shared _anyAiXmpRecord As Boolean?

        Private Function HasAnyAiXmpRecord() As Boolean
            SyncLock _anyAiTagsLock
                If _anyAiXmpRecord.HasValue Then Return _anyAiXmpRecord.Value
            End SyncLock
            Dim found As Boolean
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT 1 FROM AiTagScan WHERE XmpWords IS NOT NULL LIMIT 1"
                        found = cmd.ExecuteScalar() IsNot Nothing
                    End Using
                End Using
            Catch
                Return True
            End Try
            SyncLock _anyAiTagsLock
                _anyAiXmpRecord = found
            End SyncLock
            Return found
        End Function

        ''' <summary>Die Form, in der ein Wort aus dc:subject mit der Merkliste verglichen wird:
        ''' außen ohne Leerraum, Umlaute zusammengesetzt; dazu ohne Rücksicht auf Groß- und
        ''' Kleinschreibung (der Vergleicher der Menge).</summary>
        Private Shared Function NormalizeAiXmpWord(word As String) As String
            Dim trimmed = If(word, "").Trim()
            If trimmed.Length = 0 Then Return ""
            Return trimmed.Normalize(Text.NormalizationForm.FormC)
        End Function

        ''' <summary>Die Wörter in der Beistelldatei dieses Bildes, die nachweislich von FerrumPix als
        ''' KI-Wörter stammen.
        '''
        ''' Mit Merkliste (<see cref="NoteAiXmpWords"/>) genau die Wörter, die das letzte eigene
        ''' Schreiben als KI-Wörter in diese Beistelldatei gesetzt hat, in der Form wie geschrieben.
        ''' Ohne Merkliste (Beistelldatei vor der Merkliste geschrieben) nur die englischen
        ''' kanonischen Begriffe, die das Bild selbst als KI-Begriff trägt: so wurden sie bis dahin
        ''' geschrieben. Übersetzungen oder Wörter anderer Sprachen zählen dann NICHT, auch wenn sie
        ''' zu einem Begriff des Bildes passen; ein Doppel im KI-Bereich ist harmlos, ein verlorenes
        ''' eigenes Stichwort nicht.
        '''
        ''' EINE Abfrage je Datei: der Import ist ein heißer Pfad des Katalogindex. Nothing, wenn es
        ''' nichts abzuziehen gibt oder die Abfrage scheitert (dann bleibt alles stehen).</summary>
        Friend Function GetOwnAiXmpWords(filePath As String) As HashSet(Of String)
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) Then Return Nothing
            If Not HasAnyAiTags() AndAlso Not HasAnyAiXmpRecord() Then Return Nothing
            Dim recorded As String = Nothing
            Dim hasRecord = False
            Dim canonicals As New List(Of String)()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT 0, XmpWords FROM AiTagScan WHERE FilePath=$p AND XmpWords IS NOT NULL " &
                                          "UNION ALL SELECT 1, Canonical FROM AiImageTag WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If reader.IsDBNull(1) Then Continue While
                                If reader.GetInt32(0) = 0 Then
                                    hasRecord = True
                                    recorded = reader.GetString(1)
                                Else
                                    canonicals.Add(reader.GetString(1))
                                End If
                            End While
                        End Using
                    End Using
                End Using
            Catch
                Return Nothing
            End Try
            Dim result As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            If hasRecord Then
                For Each word In ParseAiXmpWords(recorded)
                    Dim key = NormalizeAiXmpWord(word)
                    If key.Length > 0 Then result.Add(key)
                Next
            Else
                For Each canonical In canonicals
                    Dim key = NormalizeAiXmpWord(canonical)
                    If key.Length > 0 Then result.Add(key)
                Next
            End If
            Return If(result.Count = 0, Nothing, result)
        End Function

        ''' <summary>Trennt die Wörter der Merkliste. U+001F darf in XML 1.0 nicht vorkommen, also
        ''' in keinem Wort aus dc:subject; ein Komma oder Semikolon dagegen schon. Ein Zerlegen statt
        ''' JSON: die Liste wird beim Katalogindex je Bild gelesen.</summary>
        Private Const AiXmpWordSeparator As Char = ChrW(31)

        ''' <summary>Die Wörter einer gespeicherten Merkliste; leer für "" (das Schreiben setzte
        ''' keine KI-Wörter).</summary>
        Private Shared Function ParseAiXmpWords(stored As String) As String()
            If String.IsNullOrEmpty(stored) Then Return Array.Empty(Of String)()
            Return stored.Split(AiXmpWordSeparator, StringSplitOptions.RemoveEmptyEntries)
        End Function

        ''' <summary>Hält fest, welche Wörter FerrumPix gerade als KI-Wörter in die Beistelldatei
        ''' dieses Bildes geschrieben hat; gerufen von jedem Weg, der dc:subject der Beistelldatei
        ''' neu aufbaut, NACH erfolgreichem Schreiben. Eine leere Liste ist ein gültiger Stand (das
        ''' Schreiben setzte keine KI-Wörter) und schaltet den Rückfall auf die englischen Begriffe
        ''' ab. Wörter, die zugleich eigene Stichwörter waren, gehören nicht hinein
        ''' (<see cref="GetXmpSubjectKeywords(String, IEnumerable(Of String), Boolean, List(Of String))"/>).
        '''
        ''' Steht das Bild nicht in AiTagScan, wird nur dann eine Zeile angelegt, wenn es Wörter
        ''' gibt: sonst bekäme jedes Bild mit Katalog-Sync eine Analysezeile. Ohne Zeile und ohne
        ''' KI-Begriffe gibt es ohnehin nichts abzuziehen. Serverbilder und Varianten nicht: deren
        ''' Beistelldatei liest kein Import über diesen Pfad.</summary>
        Friend Sub NoteAiXmpWords(filePath As String, aiWords As IEnumerable(Of String))
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) OrElse VariantKey.IsVariant(filePath) Then Return
            Dim words = If(aiWords, Enumerable.Empty(Of String)()).
                Select(Function(w) If(w, "").Replace(AiXmpWordSeparator, " "c).Trim()).Where(Function(w) w.Length > 0).
                Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            Dim stored = String.Join(AiXmpWordSeparator, words)
            RememberDroppedAiWords(filePath, GetOwnAiXmpWords(filePath), words)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "UPDATE AiTagScan SET XmpWords=$w WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$w", stored)
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        If cmd.ExecuteNonQuery() = 0 AndAlso words.Count > 0 Then
                            cmd.CommandText = "INSERT OR IGNORE INTO AiTagScan(FilePath,XmpWords) VALUES($p,$w)"
                            cmd.ExecuteNonQuery()
                        End If
                    End Using
                End Using
                SyncLock _anyAiTagsLock
                    _anyAiXmpRecord = Nothing
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterXmpMerkliste", ex)
            End Try
        End Sub

        ''' <summary>Nimmt aus den Stichwörtern der XMP-Beistelldatei die heraus, die FerrumPix
        ''' selbst als KI-Wörter hineingeschrieben hat (<see cref="GetOwnAiXmpWords"/>).
        '''
        ''' Ein von uns nach XMP geschriebener KI-Begriff kommt beim nächsten Metadatenimport
        ''' zurück; ohne diesen Filter kippte er in die manuelle Tags-Spalte, und der abgegrenzte
        ''' Bereich im Infopanel wäre nach einem Neustart nur noch Schein.
        '''
        ''' NUR für die Beistelldatei: die Bilddatei hat ihre eigene Merkliste
        ''' (<see cref="WithoutOwnAiFileWords"/>), und in eine .pp3 oder andere Quellen schreibt
        ''' FerrumPix nie KI-Wörter, ein gleichlautendes Wort dort ist immer ein Stichwort der Datei.
        ''' Und nur Wörter, die nachweislich von uns stammen: ein gleichlautendes eigenes Stichwort
        ''' (etwa "Hund" auf einem Bild mit dem KI-Begriff dog bei englischer XMP-Sprache) bleibt.
        ''' Stand ein Wort beim Schreiben zugleich als eigenes Stichwort da, ist es nicht vermerkt
        ''' und bleibt ebenfalls.</summary>
        Public Function WithoutOwnAiTags(filePath As String, sidecarKeywords As List(Of String)) As List(Of String)
            If sidecarKeywords Is Nothing OrElse sidecarKeywords.Count = 0 Then Return sidecarKeywords
            Dim ours = GetOwnAiXmpWords(filePath)
            If ours Is Nothing Then Return sidecarKeywords
            Return sidecarKeywords.Where(Function(k) Not ours.Contains(NormalizeAiXmpWord(k))).ToList()
        End Function

        ''' <summary>Trägt überhaupt eine Bilddatei vermerkte KI-Wörter? Gemerkt wie
        ''' <see cref="HasAnyAiXmpRecord"/>: der Import ist ein heißer Pfad.</summary>
        Private Shared _anyAiFileRecord As Boolean?

        Private Function HasAnyAiFileRecord() As Boolean
            SyncLock _anyAiTagsLock
                If _anyAiFileRecord.HasValue Then Return _anyAiFileRecord.Value
            End SyncLock
            Dim found As Boolean
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT 1 FROM AiTagScan WHERE FileWords IS NOT NULL LIMIT 1"
                        found = cmd.ExecuteScalar() IsNot Nothing
                    End Using
                End Using
            Catch
                Return True
            End Try
            SyncLock _anyAiTagsLock
                _anyAiFileRecord = found
            End SyncLock
            Return found
        End Function

        ''' <summary>Die Merkliste der Bilddatei: welche KI-Wörter FerrumPix selbst hineingeschrieben
        ''' hat und in welche Felder. Ohne Vermerk None und eine leere Liste. Ob die Wörter noch in
        ''' der Datei stehen, weiß die Liste nicht; das prüft <see cref="KeywordFileWriter"/>.</summary>
        Friend Function GetAiFileRecord(filePath As String) As (Fields As KeywordFileFields, Words As List(Of String))
            Dim none = (Fields:=KeywordFileFields.None, Words:=New List(Of String)())
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) OrElse Not HasAnyAiFileRecord() Then Return none
            Dim stored As String = Nothing
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FileWords FROM AiTagScan WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        stored = TryCast(cmd.ExecuteScalar(), String)
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterDateiMerkliste", ex)
                Return none
            End Try
            ' Vorn die Felder als Zahl, danach die Wörter.
            Dim parts = ParseAiXmpWords(stored)
            Dim fields = 0
            If parts.Length < 2 OrElse Not Integer.TryParse(parts(0), NumberStyles.None, CultureInfo.InvariantCulture, fields) Then Return none
            Return (CType(fields, KeywordFileFields), parts.Skip(1).ToList())
        End Function

        ''' <summary>Eigene KI-Wörter, die eben aus der Datei gefallen sind. Sobald die Merkliste sie nicht
        ''' mehr nennt, hielte ein Einlesen mit dem Stand davor sie für Stichwörter des Anwenders. Gerufen,
        ''' BEVOR sich die Merkliste ändert.</summary>
        Private Sub RememberDroppedAiWords(filePath As String, former As IEnumerable(Of String), kept As IEnumerable(Of String))
            If former Is Nothing Then Return
            Dim dropped = WithoutWords(former, kept)
            If dropped.Count = 0 Then Return
            SyncLock KeywordGate
                RememberRemovedThisSession(filePath, dropped)
            End SyncLock
        End Sub

        ''' <summary>Hält fest, welche KI-Wörter in welchen Feldern der Bilddatei stehen. Eine leere
        ''' Liste löscht den Vermerk. Wörter, die zugleich eigene Stichwörter sind, gehören nicht
        ''' hinein. Eine Zeile wird nur für Wörter angelegt, wie bei <see cref="NoteAiXmpWords"/>.</summary>
        Friend Sub NoteAiFileWords(filePath As String, fields As KeywordFileFields, words As IEnumerable(Of String))
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) OrElse VariantKey.IsVariant(filePath) Then Return
            Dim list = If(words, Enumerable.Empty(Of String)()).
                Select(Function(w) If(w, "").Replace(AiXmpWordSeparator, " "c).Trim()).Where(Function(w) w.Length > 0).
                Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If list.Count = 0 AndAlso Not HasAnyAiFileRecord() Then Return
            RememberDroppedAiWords(filePath, GetAiFileRecord(filePath).Words, list)
            Dim stored As Object = DBNull.Value
            If list.Count > 0 AndAlso fields <> KeywordFileFields.None Then
                stored = CInt(fields).ToString(CultureInfo.InvariantCulture) & AiXmpWordSeparator & String.Join(AiXmpWordSeparator, list)
            End If
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "UPDATE AiTagScan SET FileWords=$w WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$w", stored)
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        If cmd.ExecuteNonQuery() = 0 AndAlso TypeOf stored Is String AndAlso IsCatalogWritable(filePath) Then
                            cmd.CommandText = "INSERT OR IGNORE INTO AiTagScan(FilePath,FileWords) VALUES($p,$w)"
                            cmd.ExecuteNonQuery()
                        End If
                    End Using
                End Using
                SyncLock _anyAiTagsLock
                    _anyAiFileRecord = Nothing
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterDateiMerkliste", ex)
            End Try
        End Sub

        ''' <summary>Nimmt die Zeile einer Zwischendatei wieder heraus, die es nur wegen ihres
        ''' Vermerks gab. Eine Zeile mit Analysestand bleibt.</summary>
        Friend Sub ForgetAiFileRecord(filePath As String)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "DELETE FROM AiTagScan WHERE FilePath=$p AND SourceModifiedAt=''"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterDateiMerkliste", ex)
            End Try
        End Sub

        ''' <summary>Eine Kopie ist ein neues Bild ohne die Angaben des Originals, ihre Datei und ihre
        ''' Beistelldatei tragen aber dieselben KI-Wörter. Beide Merklisten gehen deshalb mit, sonst
        ''' läse der Katalog die Wörter dort als eigene Stichwörter ein. Für eine Datei oder einen
        ''' ganzen Ordner; der Analysestand bleibt zurück, die Kopie wird wie jedes neue Bild
        ''' erkannt.</summary>
        Friend Sub CopyAiWordRecords(sourcePath As String, targetPath As String)
            If String.IsNullOrWhiteSpace(sourcePath) OrElse String.IsNullOrWhiteSpace(targetPath) Then Return
            If IsServerPseudoPath(sourcePath) OrElse IsServerPseudoPath(targetPath) OrElse Not IsCatalogWritable(targetPath) Then Return
            If PathIdentity.IsFilesystemRoot(sourcePath) OrElse PathIdentity.IsFilesystemRoot(targetPath) Then Return
            If Not HasAnyAiFileRecord() AndAlso Not HasAnyAiXmpRecord() Then Return
            Dim source = PathKey(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            Dim target = PathKey(targetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            If String.Equals(source, target, StringComparison.Ordinal) Then Return
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "INSERT INTO AiTagScan(FilePath,XmpWords,FileWords) " &
                            "SELECT $target || substr(FilePath, length($source) + 1), XmpWords, FileWords FROM AiTagScan " &
                            "WHERE (XmpWords IS NOT NULL OR FileWords IS NOT NULL) " &
                            "AND (FilePath = $source OR (FilePath >= $prefix AND FilePath < $upper)) " &
                            "ON CONFLICT(FilePath) DO UPDATE SET XmpWords=excluded.XmpWords, FileWords=excluded.FileWords"
                        cmd.Parameters.AddWithValue("$source", source)
                        cmd.Parameters.AddWithValue("$target", target)
                        cmd.Parameters.AddWithValue("$prefix", source & Path.DirectorySeparatorChar)
                        cmd.Parameters.AddWithValue("$upper", source & ChrW(AscW(Path.DirectorySeparatorChar) + 1))
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterKopie", ex)
            End Try
        End Sub

        ''' <summary>Das Gegenstück zu <see cref="WithoutOwnAiTags"/> für die Stichwörter, die IN der
        ''' Bilddatei stehen: nimmt genau die heraus, die FerrumPix als KI-Wörter hineingeschrieben
        ''' hat. Ohne Vermerk bleibt alles stehen.</summary>
        Public Function WithoutOwnAiFileWords(filePath As String, embeddedKeywords As List(Of String)) As List(Of String)
            If embeddedKeywords Is Nothing OrElse embeddedKeywords.Count = 0 Then Return embeddedKeywords
            Return WithoutWords(embeddedKeywords, GetAiFileRecord(filePath).Words)
        End Function

        ''' <summary>Die Liste ohne die genannten Wörter, verglichen in der Form der Tags-Spalte und
        ''' ohne Rücksicht auf Groß- und Kleinschreibung.</summary>
        Friend Shared Function WithoutWords(keywords As IEnumerable(Of String), words As IEnumerable(Of String)) As List(Of String)
            Dim unwanted As New HashSet(Of String)(words.Select(Function(w) NormalizeAiXmpWord(NormalizeKeyword(w))), StringComparer.OrdinalIgnoreCase)
            If unwanted.Count = 0 Then Return keywords.ToList()
            Return keywords.Where(Function(k) Not unwanted.Contains(NormalizeAiXmpWord(NormalizeKeyword(k)))).ToList()
        End Function

        ''' <summary>Die Woerter, unter denen die KI-Begriffe dieses Bildes in XMP gehen, in der
        ''' Sprache aus den Einstellungen (leer: die kanonischen Begriffe wie bisher). Derselbe Weg
        ''' fuer die lokale Beistelldatei und fuer die XMP auf Nextcloud.</summary>
        Public Function GetAiTagXmpWords(filePath As String) As List(Of String)
            Dim language = AppSettingsService.Load().AiTagsXmpLanguage
            Return GetAiTags(filePath).Select(Function(t) AiTagLocalizationService.XmpWord(t.Canonical, language)).ToList()
        End Function

        ''' <summary>Die Liste für dc:subject der XMP-Beistelldatei: die eigenen Stichwörter und, mit
        ''' <paramref name="withAiTags"/>, dahinter die KI-Begriffe in der gewählten Sprache
        ''' (<see cref="GetAiTagXmpWords"/>), ohne Doppel. EINE Stelle für jeden Weg, der dc:subject
        ''' der Beistelldatei neu aufbaut (Katalog-Sync, KI-Sync, "Katalogdaten in die Dateien
        ''' schreiben", Nextcloud); schriebe einer nur die eigenen, fielen die KI-Wörter bei jeder
        ''' Bewertung aus der Datei. Ohne <paramref name="withAiTags"/> die eigenen unverändert.</summary>
        Public Function GetXmpSubjectKeywords(filePath As String, ownKeywords As IEnumerable(Of String),
                                              withAiTags As Boolean) As List(Of String)
            Return GetXmpSubjectKeywords(filePath, ownKeywords, withAiTags, Nothing)
        End Function

        ''' <summary>Wie oben; füllt dazu <paramref name="aiOnlyWords"/> mit den KI-Wörtern, die
        ''' NICHT zugleich eigene Stichwörter sind. Genau die gehören nach dem Schreiben in die
        ''' Merkliste (<see cref="NoteAiXmpWords"/>); ein Wort, das auch der Nutzer vergeben hat,
        ''' bleibt beim Einlesen sein eigenes.</summary>
        Public Function GetXmpSubjectKeywords(filePath As String, ownKeywords As IEnumerable(Of String),
                                              withAiTags As Boolean, aiOnlyWords As List(Of String)) As List(Of String)
            Dim own = If(ownKeywords, Enumerable.Empty(Of String)()).ToList()
            aiOnlyWords?.Clear()
            If Not withAiTags Then Return own
            Dim ownSet As New HashSet(Of String)(own.Select(AddressOf NormalizeAiXmpWord), StringComparer.OrdinalIgnoreCase)
            Dim aiWords = GetAiTagXmpWords(filePath)
            If aiOnlyWords IsNot Nothing Then
                For Each word In aiWords
                    Dim key = NormalizeAiXmpWord(word)
                    If key.Length > 0 AndAlso Not ownSet.Contains(key) Then aiOnlyWords.Add(word.Trim())
                Next
            End If
            Return own.Concat(aiWords).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Die Stichwörter für die XMP neben einem Serverbild: die gewünschten und dahinter die,
        ''' die dort stehen und nicht von uns sind. Der Katalog liest diese Datei nie ein, ein fremdes Wort
        ''' darin kennt er also nicht.</summary>
        ''' <param name="wanted">Stichwörter des Katalogs und KI-Wörter.</param>
        ''' <param name="present">Was in der Datei steht; Nothing ohne Datei.</param>
        ''' <param name="written">Was der letzte Lauf hineingeschrieben hat: es weicht dem heutigen Stand.</param>
        ''' <returns>Die ganze Liste, davon unsere (für den nächsten Lauf), die Wörter, die der Anwender
        ''' entfernt hat (sie gehen aus allen Feldern der Datei), und die zuletzt geschriebenen, die es bei uns
        ''' nicht mehr gibt (ein fremder Pfad mit demselben Wort bleibt).</returns>
        Friend Function MergeServerXmpKeywords(pseudoPath As String, wanted As List(Of String), present As List(Of String),
                                               written As List(Of String)) As (All As List(Of String), Ours As List(Of String), Removed As List(Of String), Former As List(Of String))
            Dim removed = GetRemovedKeywords(pseudoPath).Words(KeywordSource.Sidecar).ToList()
            Dim foreign = WithoutWords(If(present, New List(Of String)()), written.Concat(removed))
            Return (wanted.Concat(WithoutWords(foreign, wanted)).ToList(), WithoutWords(wanted, foreign),
                    WithoutWords(removed, wanted), WithoutWords(written, wanted))
        End Function

        ''' <summary>Die XMP neben einem Serverbild ist geschrieben: vergibt ein anderes Programm ein
        ''' entferntes Wort dort später neu, gilt es wieder.</summary>
        Friend Sub ForgetRemovedServerXmpKeywords(pseudoPath As String)
            SyncLock KeywordGate
                Dim removed = GetRemovedKeywords(pseudoPath)
                removed.Clear(KeywordSource.Sidecar)
                SaveRemovedKeywords(pseudoPath, removed)
            End SyncLock
        End Sub

        ''' <summary>Schreibt die KI-Begriffe nur auf ausdrücklichen Wunsch in XMP, kanonisch oder
        ''' in der gewählten Sprache (<see cref="GetAiTagXmpWords"/>). Sie bleiben intern dennoch in
        ''' AiImageTag getrennt und englisch, damit Infopanel und Filter ihre Herkunft nicht
        ''' verlieren. Eine fehlende .xmp wird nur angelegt, wenn die bereits vorhandene
        ''' Katalog-XMP-Option dies ebenfalls erlaubt.
        '''
        ''' Ersetzt werden NUR die eigenen KI-Wörter (<see cref="GetOwnAiXmpWords"/>): dc:subject
        ''' bekommt die Stichwörter des Katalogs, alles andere, was schon darin stand und nicht von
        ''' uns als KI-Wort stammt, und die KI-Wörter in der heutigen Sprache. Nach einem Wechsel
        ''' der XMP-Sprache fallen so die zuletzt geschriebenen Wörter weg, ein noch nicht
        ''' eingelesenes Stichwort eines anderen Programms aber nicht.</summary>
        Public Function SyncAiTagsToXmp(filePath As String) As Boolean
            Return SyncAiTagsToXmp(filePath, Nothing)
        End Function

        ''' <param name="formerOwnWords">Eigene KI-Wörter, die vor dem Aufruf feststanden: beim
        ''' Entfernen von KI-Begriffen sind sie aus dem Katalog schon weg, stehen in einer
        ''' Beistelldatei ohne Merkliste aber noch englisch darin.</param>
        Private Function SyncAiTagsToXmp(filePath As String, formerOwnWords As HashSet(Of String)) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Try
                Dim settings = AppSettingsService.Load()
                If Not settings.WriteAiTagsToXmp Then Return False
                ' Bewertung und Etikett gehen mit hinein: was der Katalog davon noch nicht gelesen hat, kommt
                ' vorher herein, sonst schriebe dieser Weg es mit dessen Stand zu.
                Dim left = AdoptBeforeOwnXmpWrite(filePath)
                Dim own = GetTags(filePath)
                Dim present = KeywordImportService.ReadSidecarKeywords(filePath)
                If present IsNot Nothing AndAlso present.Count > 0 Then
                    Dim ours = If(GetOwnAiXmpWords(filePath), New HashSet(Of String)(StringComparer.OrdinalIgnoreCase))
                    If formerOwnWords IsNot Nothing Then ours.UnionWith(formerOwnWords)
                    For Each word In present
                        If ours.Contains(NormalizeAiXmpWord(word)) Then Continue For
                        If own.Any(Function(t) String.Equals(t, word, StringComparison.OrdinalIgnoreCase)) Then Continue For
                        own.Add(word)
                    Next
                End If
                Dim aiOnly As New List(Of String)()
                Dim tags = GetXmpSubjectKeywords(filePath, own, withAiTags:=True, aiOnlyWords:=aiOnly)
                Dim leavesLabel = (left And CatalogField.ColorLabel) <> 0
                Dim labelWord = If(leavesLabel, "", XmpSidecarService.LabelToXmpWord(GetColorLabel(filePath)))
                Dim labelRemoved = RemovedFromSidecar(filePath, CatalogField.None) And CatalogField.ColorLabel
                If Not ExifService.WriteXmpCatalogSidecar(filePath, If((left And CatalogField.Rating) <> 0, CType(Nothing, Integer?), GetRating(filePath)),
                                                          labelWord, tags, settings.CreateXmpSidecarIfMissing,
                                                          labelScope:=If(leavesLabel, XmpLabelScope.None,
                                                                         XmpLabelScopeOf(filePath, XmpSidecarService.FindSidecar(filePath), labelChanged:=False)),
                                                          ownKeywords:=own) Then
                    ReportXmpSidecarRefused(filePath, settings.CreateXmpSidecarIfMissing)
                    Return False
                End If
                If labelRemoved <> CatalogField.None Then NoteSidecarWritten(filePath, CatalogField.ColorLabel, labelRemoved)
                NoteAiXmpWords(filePath, aiOnly)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterXmp", ex)
                Return False
            End Try
        End Function

        ''' <summary>Holt das optionale Schreiben für bereits analysierte lokale Bilder nach.
        ''' Die Analyse bleibt dabei unangetastet: es werden nur die bereits gespeicherten
        ''' Begriffe in vorhandene bzw. ausdrücklich erlaubte Sidecars und, je nach Schalter, in die
        ''' Bilddateien übertragen, in der Sprache aus den Einstellungen. Nach einem Wechsel dieser
        ''' Sprache ist das der Weg, die vorhandenen Dateien neu zu schreiben.</summary>
        ''' <param name="progress">Erledigte und alle Bilder, nach jedem Bild.</param>
        Public Function SyncAllAiTagsToXmp(Optional cancel As Threading.CancellationToken = Nothing,
                                           Optional progress As IProgress(Of ServerIndexProgress) = Nothing) As Integer
            Dim intoFiles = KeywordFileWriter.ConfiguredAiFields() <> KeywordFileFields.None
            If Not AppSettingsService.Load().WriteAiTagsToXmp AndAlso Not intoFiles Then Return 0
            Dim paths As New List(Of String)()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT DISTINCT FilePath FROM AiImageTag"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                paths.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterXmpAlleLesen", ex)
                Return 0
            End Try

            Dim synced = 0
            Dim done = 0
            For Each filePath In paths
                cancel.ThrowIfCancellationRequested()
                done += 1
                progress?.Report(New ServerIndexProgress With {.Done = done, .Total = paths.Count})
                If IsServerPseudoPath(filePath) OrElse Not File.Exists(filePath) Then Continue For
                Dim written = SyncAiTagsToXmp(filePath)
                If intoFiles AndAlso KeywordFileWriter.WriteConfiguredAi(filePath) Then written = True
                If written Then synced += 1
            Next
            Return synced
        End Function

        Public Function AiTagsNeedRefresh(filePath As String, sourceModifiedAt As String,
                                          modelKey As String, modelVersion As String) As Boolean
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "SELECT SourceModifiedAt,ModelKey,ModelVersion FROM AiTagScan WHERE FilePath=$p LIMIT 1"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            If Not reader.Read() Then Return True
                            Dim stamp As New AiTagScanStamp With {
                                .SourceModifiedAt = reader.GetString(0),
                                .ModelKey = reader.GetString(1),
                                .ModelVersion = reader.GetString(2)
                            }
                            Return stamp.Differs(sourceModifiedAt, modelKey, modelVersion)
                        End Using
                    End Using
                End Using
            Catch
                Return True
            End Try
        End Function

        ''' <summary>Die Stempel der Bildverschlagwortung fuer den Ordner UND alles darunter, in EINER
        ''' Abfrage - das Gegenstueck zu <see cref="GetIndexStamps"/>. Der Katalogindex fragte sonst
        ''' je Datei einzeln nach, bei eingeschalteter Verschlagwortung also eine Verbindung und eine
        ''' Abfrage fuer jedes Foto eines laengst analysierten Bestands, bei jedem Start.</summary>
        ''' <returns>Nothing, wenn die Abfrage scheitert. Eine LEERE Liste hiesse "nichts analysiert"
        ''' und liesse den ganzen Bestand erneut durch das Modell laufen.</returns>
        Public Function GetAiTagScanStamps(folderPath As String) As Dictionary(Of String, AiTagScanStamp)
            Dim result As New Dictionary(Of String, AiTagScanStamp)(PathIdentity.Comparer)
            If String.IsNullOrWhiteSpace(folderPath) Then Return result
            Dim prefix = PathKey(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) & Path.DirectorySeparatorChar
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        ' Maskiert wie ueberall sonst: ein Unterstrich im Ordnernamen holte sonst auch
                        ' die Nachbarordner herein - siehe EscapeLikeValue.
                        cmd.CommandText = "SELECT FilePath,SourceModifiedAt,ModelKey,ModelVersion " &
                                          "FROM AiTagScan WHERE FilePath LIKE $prefix" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$prefix", EscapeLikeValue(prefix) & "%")
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result(reader.GetString(0)) = New AiTagScanStamp With {
                                    .SourceModifiedAt = reader.GetString(1),
                                    .ModelKey = reader.GetString(2),
                                    .ModelVersion = reader.GetString(3)
                                }
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStempel", ex)
                Return Nothing
            End Try
            Return result
        End Function

    End Class

End Namespace
