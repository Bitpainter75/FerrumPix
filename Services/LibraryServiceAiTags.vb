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
        End Sub

        ''' <summary>Ersetzt den Modellstand eines Bildes atomar. Treffer, die beim neuen Lauf nicht
        ''' mehr vorkommen, bleiben damit nicht als Geisterstichwörter zurück.</summary>
        Public Sub ReplaceAiTags(filePath As String, tags As IEnumerable(Of AiImageTag),
                                 sourceModifiedAt As String, modelKey As String, modelVersion As String)
            If Not IsCatalogWritable(filePath) Then Return
            Dim clean = If(tags, Enumerable.Empty(Of AiImageTag)()).
                Where(Function(t) t IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(t.Canonical)).
                GroupBy(Function(t) t.Canonical.Trim(), StringComparer.OrdinalIgnoreCase).
                Select(Function(g) g.OrderByDescending(Function(t) t.Score).First()).ToList()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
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
                SyncAiTagsToXmp(path)
            Next
            Return changed.Count
        End Function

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
            If File.Exists(filePath) Then SyncAiTagsToXmp(filePath)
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

        ''' <summary>Nimmt die Stichwoerter heraus, die auf diesem Bild von uns selbst stammen.
        '''
        ''' Ein von uns nach XMP geschriebener KI-Begriff kommt beim naechsten Metadatenimport
        ''' zurueck; ohne diesen Filter kippte er in die manuelle Tags-Spalte, und der abgegrenzte
        ''' Bereich im Infopanel waere nach einem Neustart nur noch Schein.
        '''
        ''' EINE Abfrage je Datei, nicht je Stichwort: der Import ist ein heisser Pfad des
        ''' Katalogindex. Bei leerer Tabelle gar keine - dann kann es nichts herauszunehmen geben.
        '''
        ''' Erkannt wird jede Form, in der wir den Begriff geschrieben haben koennen: englisch, in
        ''' jeder Sprache mit Woerterbuch und in einer frueheren Anzeige
        ''' (<see cref="AiTagLocalizationService.XmpForms"/>). Sonst kaeme nach einem Wechsel der
        ''' XMP-Sprache oder einer geaenderten Uebersetzung das alte Wort als Handarbeit zurueck. Es
        ''' zaehlen aber nur Begriffe, die DIESES Bild als KI-Begriff traegt; ein gleichlautendes
        ''' Stichwort auf einem anderen Bild bleibt Handarbeit.
        '''
        ''' Wer ein Wort von Hand vergibt, das die Erkennung auf demselben Bild ebenfalls gefunden
        ''' hat (auch in einer Uebersetzung), findet es danach im KI-Bereich statt bei seinen
        ''' eigenen. In XMP sind die beiden nicht auseinanderzuhalten; auffindbar bleibt das Bild
        ''' ueber dasselbe Wort so oder so.</summary>
        Public Function WithoutOwnAiTags(filePath As String, keywords As List(Of String)) As List(Of String)
            If keywords Is Nothing OrElse keywords.Count = 0 Then Return keywords
            If String.IsNullOrWhiteSpace(filePath) OrElse Not HasAnyAiTags() Then Return keywords
            Dim known As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Canonical FROM AiImageTag WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                For Each form In AiTagLocalizationService.XmpForms(reader.GetString(0))
                                    known.Add(form)
                                Next
                            End While
                        End Using
                    End Using
                End Using
            Catch
                Return keywords
            End Try
            If known.Count = 0 Then Return keywords
            Return keywords.Where(Function(k) Not known.Contains(If(k, "").Trim()) AndAlso
                                              Not known.Contains(AiTagLocalizationService.NormalizeXmpKeyword(k))).ToList()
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
            Dim own = If(ownKeywords, Enumerable.Empty(Of String)())
            If Not withAiTags Then Return own.ToList()
            Return own.Concat(GetAiTagXmpWords(filePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Schreibt die KI-Begriffe nur auf ausdrücklichen Wunsch in XMP, kanonisch oder
        ''' in der gewählten Sprache (<see cref="GetAiTagXmpWords"/>). Sie bleiben intern dennoch in
        ''' AiImageTag getrennt und englisch, damit Infopanel und Filter ihre Herkunft nicht
        ''' verlieren. dc:subject wird ganz neu aufgebaut; Wörter einer früheren Sprache fallen dabei
        ''' weg, weil sie beim Einlesen nie in die eigenen Stichwörter gelangt sind. Eine fehlende
        ''' .xmp wird nur angelegt, wenn die bereits vorhandene Katalog-XMP-Option dies ebenfalls
        ''' erlaubt.</summary>
        Public Function SyncAiTagsToXmp(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Try
                Dim settings = AppSettingsService.Load()
                If Not settings.WriteAiTagsToXmp Then Return False
                ' Bewertung und Etikett gehen mit hinein: eine fremde, juengere Aenderung vorher
                ' uebernehmen, sonst schriebe dieser Weg sie mit dem Stand des Katalogs zu.
                ReconcileBeforeOwnXmpWrite(filePath)
                Dim tags = GetXmpSubjectKeywords(filePath, GetTags(filePath), withAiTags:=True)
                Dim labelWord = XmpSidecarService.LabelToXmpWord(GetColorLabel(filePath))
                Return ExifService.WriteXmpCatalogSidecar(filePath, GetRating(filePath), labelWord, tags,
                                                          settings.CreateXmpSidecarIfMissing)
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.KIStichwörterXmp", ex)
                Return False
            End Try
        End Function

        ''' <summary>Holt das optionale XMP-Schreiben für bereits analysierte lokale Bilder nach.
        ''' Die Analyse bleibt dabei unangetastet: es werden nur die bereits gespeicherten
        ''' Begriffe in vorhandene bzw. ausdrücklich erlaubte Sidecars übertragen, in der Sprache aus
        ''' den Einstellungen. Nach einem Wechsel dieser Sprache ist das der Weg, die vorhandenen
        ''' Beistelldateien neu zu schreiben.</summary>
        ''' <param name="progress">Erledigte und alle Bilder, nach jedem Bild.</param>
        Public Function SyncAllAiTagsToXmp(Optional cancel As Threading.CancellationToken = Nothing,
                                           Optional progress As IProgress(Of ServerIndexProgress) = Nothing) As Integer
            If Not AppSettingsService.Load().WriteAiTagsToXmp Then Return 0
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
                If SyncAiTagsToXmp(filePath) Then synced += 1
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
