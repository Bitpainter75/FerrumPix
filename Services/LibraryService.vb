Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Text.RegularExpressions
Imports System.Threading
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Woran der Katalogindex erkennt, ob eine Datei seit dem letzten Lauf gelesen werden
    ''' muss. Genau die drei Angaben, die auch <see cref="LibraryService.SyncExifData"/> vergleicht -
    ''' nur eben VOR dem teuren Lesen der Aufnahmedaten.</summary>
    Public Structure CatalogIndexStamp
        ''' <summary>Aenderungszeit der Bilddatei beim letzten Lauf.</summary>
        Public Property SourceModifiedAt As String
        ''' <summary>Zustand der Beistelldateien beim letzten Lauf (siehe LibraryService.SidecarStamp).</summary>
        Public Property SidecarModifiedAt As String
        ''' <summary>Format und Sprache der gespeicherten Zusammenfassungen. Weicht es ab, stammt der
        ''' Eintrag aus einer aelteren Fassung oder einer anderen Anzeigesprache.</summary>
        Public Property SummaryFormat As String
    End Structure

    Public Class LibraryImageMeta
        Public Property FilePath As String
        Public Property IsFavorite As Boolean
        Public Property Rating As Integer
        ''' Farbetikett fürs Culling ("Red","Yellow","Green","Blue","Purple", "" = keins) -
        ''' rein lokale FerrumPix-Zuordnung, wird in keine Datei geschrieben.
        Public Property ColorLabel As String = ""
        ''' Markierung beim Aussortieren: -1 verworfen, 0 keine, 1 behalten (siehe LibraryService.SetPickStateForMany).
        Public Property PickState As Integer
        Public Property Tags As New List(Of String)()
        Public Property DateTaken As String = ""
        ''' <summary>Die Zone der Aufnahmezeit ("+02:00"), leer ohne; DateTaken ist die Uhrzeit vor Ort
        ''' (siehe ExifData.DateTakenOffset).</summary>
        Public Property DateTakenOffset As String = ""
        Public Property DateModifiedExif As String = ""
        Public Property Camera As String = ""
        Public Property Lens As String = ""
        ''' Einzelbild oder Serie laut Kamera (siehe ExifService.GetCaptureMode).
        Public Property CaptureMode As CaptureMode
        ''' Motion Photo, Bild oder Film eines Live Photos (siehe LivePhotoService.Identify).
        Public Property MotionKind As MotionKind
        ''' Die Kennung eines Live Photos, an der Bild und Film zusammengehoeren; sonst leer.
        Public Property MotionId As String = ""
        Public Property Aperture As Double?
        Public Property FocalLengthMm As Double?
        Public Property Iso As Integer?
        Public Property ShutterSpeed As String = ""
        Public Property GpsLatitude As Double?
        Public Property GpsLongitude As Double?
        ''' <summary>Ortsname und Land. Sie stammen ENTWEDER aus den Metadaten der Datei
        ''' (IPTC/XMP, dort hat jemand sie bewusst gesetzt) ODER aus der Ortstabelle. Das erste
        ''' hat Vorrang: wer seine Fotos von Hand mit Orten versehen hat, will die sehen und
        ''' nicht den naechstgelegenen Ort ab 1000 Einwohnern.</summary>
        Public Property City As String = ""
        Public Property Country As String = ""

        ''' <summary>Laenderkuerzel nach ISO 3166 - der Schluessel zur Uebersetzung des Landesnamens
        ''' (siehe PlaceLookupService.LocalizedCountry). Leer bei Eintraegen, deren Ort aus der Datei
        ''' selbst stammt oder die vor dieser Spalte eingelesen wurden.</summary>
        Public Property CountryCode As String = ""
        Public Property ImageWidth As Integer?
        Public Property ImageHeight As Integer?
        Public Property FileCreatedAt As String = ""
        Public Property HasExifMetadata As Boolean
        Public Property HasIptcMetadata As Boolean
        Public Property HasXmpMetadata As Boolean
        Public Property HasIccProfile As Boolean
        ''' Vorformatierte "Name: Wert"-Zeilen (siehe ExifService.BuildCatalogSummary) für das
        ''' Metadaten-Hover-Overlay - werden separat von den Has*Metadata-Flags gecacht, da diese sonst
        ''' bei jedem warmen Cache-Treffer leer blieben (Overlay zeigte "vorhanden", aber keinen Inhalt).
        Public Property ExifSummary As String = ""
        Public Property IptcSummary As String = ""
        Public Property XmpSummary As String = ""
        Public Property IccSummary As String = ""
        ''' <summary>Format+Sprache der obigen Summary-Texte (ExifService.CurrentSummaryFormat). Weicht der
        ''' Stempel vom aktuellen ab, stammt der Eintrag aus einer älteren App-Version oder einer anderen
        ''' Anzeigesprache und wird beim nächsten Ordner-Scan einmalig neu erzeugt.</summary>
        Public Property SummaryFormat As String = ""
        ''' <summary>Dateisystem-LastWriteTime (ISO-8601), das zum Zeitpunkt der letzten erfolgreichen
        ''' EXIF-Extraktion galt. Dient als Invalidierungs-Schlüssel: stimmt dieser Wert noch mit dem
        ''' aktuellen Dateisystem-Änderungsdatum überein, müssen EXIF-Daten nicht erneut gelesen werden.</summary>
        Public Property ScannedSourceModifiedAt As String = ""
        ''' <summary>Dasselbe für die XMP-Beistelldatei, falls es eine gibt (leer sonst). Sie braucht einen
        ''' EIGENEN Stempel: ein Fremdprogramm ändert Bewertung oder Stichworte in "foto.cr2.xmp", ohne die
        ''' Bilddatei anzufassen. Ohne diesen Wert bliebe der Schnappschuss "frisch", der Hintergrundscan
        ''' überspränge die Datei, und der Sidecar-Import wäre bei bereits eingelesenen Ordnern wirkungslos.</summary>
        Public Property ScannedSidecarModifiedAt As String = ""

        ''' <summary>Die beschreibenden Felder der Datei (siehe ImageDescriptionService): Titel,
        ''' Überschrift, Beschreibung, Urheber, Quellenangabe. Sie stehen hier, damit Suchtext und
        ''' Suchlisten sie finden, ohne die Datei zu öffnen. Quelle ist immer die Datei samt
        ''' Beistelldatei; der Katalog hält nur eine Abschrift.</summary>
        Public Property Title As String = ""
        Public Property Headline As String = ""
        Public Property Description As String = ""
        Public Property Creator As String = ""
        Public Property Credit As String = ""

        ''' <summary>Der Urheberrechtshinweis, wie er an der Datei gilt. Nur fuer die Suche; der
        ''' Dialog und die Info-Leiste lesen ihn weiter aus der Datei.</summary>
        Public Property Copyright As String = ""

        ''' <summary>Abschriften, die im Katalog bewusst geleert wurden (durch Komma getrennt, siehe
        ''' LibraryService.ClearCatalogCopies). Sie bleiben leer, auch wenn die Datei sie fuehrt.</summary>
        Public Property ClearedCopies As String = ""

        ''' <summary>Beschreibende Felder und Urheberrechtshinweis als EIN Suchtext, gleich gebaut
        ''' wie ExifSearchFields.CatalogSearchText.</summary>
        Public ReadOnly Property CatalogSearchText As String
            Get
                Return ImageDescriptionService.JoinForSearch(Title, Headline, Description, Creator, Credit, Copyright)
            End Get
        End Property
    End Class

    ''' Der Personen-Teil liegt in LibraryServicePeople.vb - eigene Datei, weil er eine
    ''' zusammenhaengende eigene Feldgruppe hat (Face, Person, ScannedImage) und mit dem Rest der
    ''' Bibliothek nur die Verbindungszeichenfolge teilt.
    Partial Public Class LibraryService

        ' Threadsicher angelegt: greifen zwei Faeden beim ersten Mal gleichzeitig zu, liefen sonst
        ' zwei Konstruktoren und damit zwei InitDb, und das zweite ALTER TABLE scheiterte mit
        ' "duplicate column name" (neue Datenbank oder erste Oeffnung nach neuen Spalten).
        Private Shared ReadOnly _instance As New Lazy(Of LibraryService)(
            Function() New LibraryService(), Threading.LazyThreadSafetyMode.ExecutionAndPublication)
        Private ReadOnly _connectionString As String

        Public Shared ReadOnly Property Instance As LibraryService
            Get
                Return _instance.Value
            End Get
        End Property

        Private Sub New()
            ' Der Katalog im Datenordner, wenn dieser Rechner ihn hat; sonst ein leerer fuer diese
            ' Sitzung (CatalogLock: ein anderer Rechner benutzt ihn, oder der Datenordner ist nicht
            ' erreichbar).
            Dim dbPath = CatalogLock.DatabasePath
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath))
            _connectionString = $"Data Source={dbPath}"
            InitDb()
            ' Nur unter Windows: dort kann dieselbe Datei in zwei Schreibweisen im Katalog stehen
            ' (siehe FindCaseOnlyDuplicatePaths). Im Hintergrund, der Start wartet nicht darauf.
            If PathIdentity.IgnoresCase Then
                Threading.Tasks.Task.Run(Sub() LogCaseOnlyDuplicatePaths())
            End If
        End Sub

        ''' <summary>Die Tabellen, deren Zeilen an einem Dateipfad haengen.</summary>
        Friend Shared ReadOnly PathKeyedTables As String() = {"ImageMeta", "Face", "ScannedImage", "AiImageTag", "AiTagScan"}

        ''' <summary>Die Form, in der ein Dateipfad im Katalog steht und nach der gefragt wird.
        '''
        ''' Unter Windows <see cref="PathIdentity.Normalize"/>, also einheitlich gross geschrieben:
        ''' `FilePath` vergleicht byteweise, und ohne das stand dieselbe Datei in zwei Schreibweisen
        ''' in zwei Zeilen, wurde doppelt eingelesen und trug zwei Bewertungen. Unter Linux der Pfad
        ''' unveraendert, dort ist die Schreibweise Teil der Identitaet.
        '''
        ''' NUR fuer SQL-Parameter, nie fuer die Variable selbst: der Pfad wird in denselben Methoden
        ''' auch zum Schreiben von Beistelldateien benutzt, und eine neu angelegte Datei truege sonst
        ''' einen gross geschriebenen Namen. Pseudo-Pfade der Server bleiben, wie sie sind: ihre
        ''' Kennungen unterscheiden Gross- und Kleinschreibung, und GetFullPath machte unter Windows
        ''' aus "immich://" etwas anderes.</summary>
        Friend Shared Function PathKey(path As String) As String
            If String.IsNullOrEmpty(path) OrElse Not PathIdentity.IgnoresCase Then Return path
            If path.Contains("://", StringComparison.Ordinal) Then Return path
            ' Der Schluessel einer Variante (VariantKey): die Datei in Katalogform, die Kennung
            ' dahinter unveraendert. Sie ist kein Teil des Pfades und ginge durch GetFullPath nicht.
            Dim variantId As String = Nothing
            Dim file = VariantKey.Split(path, variantId)
            Return VariantKey.Make(PathIdentity.Normalize(file), variantId)
        End Function

        ''' <summary>Schreibt einen bestehenden Katalog einmalig auf <see cref="PathKey"/> um. Laeuft
        ''' nur, wo PathKey etwas aendert (Windows), und merkt sich den Abschluss in
        ''' `PRAGMA user_version`.
        '''
        ''' Stehen fuer dieselbe Datei mehrere Schreibweisen im Katalog, werden sie zu EINER Zeile:
        ''' - ImageMeta: Bewertung und Favorit nehmen den hoeheren Wert, Stichwoerter werden
        '''   vereinigt, ein leeres Feld kommt aus der anderen Zeile.
        ''' - Face und ScannedImage: es bleibt der Stand EINER Schreibweise, und zwar der mit von Hand
        '''   angefassten Gesichtern, sonst der mit den meisten, sonst der juengste Lauf. Beide
        '''   zusammen behalten hiesse, dieselben Gesichter doppelt zu fuehren.
        ''' - AiImageTag und AiTagScan: ebenso der Stand einer Schreibweise, der juengste Lauf.
        ''' - ImportFile: der juengste Import.</summary>
        Friend Sub NormalizeStoredPaths()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Dim metaRows = NormalizeImageMetaPaths(conn, tx)
                    Dim faceRows = NormalizeGroupedPaths(conn, tx, {"Face", "ScannedImage"},
                        "SELECT FilePath, SUM(IsManual), COUNT(*), '' FROM Face WHERE FilePath IN ({0}) GROUP BY FilePath " &
                        "UNION ALL SELECT FilePath, 0, 0, ScannedAt FROM ScannedImage WHERE FilePath IN ({0})")
                    Dim aiRows = NormalizeGroupedPaths(conn, tx, {"AiImageTag", "AiTagScan"},
                        "SELECT FilePath, 0, COUNT(*), '' FROM AiImageTag WHERE FilePath IN ({0}) GROUP BY FilePath " &
                        "UNION ALL SELECT FilePath, 0, 0, GeneratedAt FROM AiTagScan WHERE FilePath IN ({0})")
                    NormalizeImportPaths(conn, tx)
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "PRAGMA user_version = 1"
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                    DiagnosticLogService.LogAlways("Library.NormalizeStoredPaths",
                        $"Pfade vereinheitlicht: ImageMeta {metaRows}, Gesichter {faceRows}, KI-Stichwoerter {aiRows} Dateien")
                End Using
            End Using
        End Sub

        ''' <summary>Alle Pfade der Tabellen, deren Katalogform von der gespeicherten abweicht, nach
        ''' dieser Form gruppiert. Eine Gruppe mit nur EINER Schreibweise, die schon die Katalogform
        ''' ist, gibt es nicht: da ist nichts zu tun.</summary>
        Private Shared Function ReadPathGroups(conn As SqliteConnection, tx As SqliteTransaction,
                                               tables As IEnumerable(Of String)) As Dictionary(Of String, List(Of String))
            Dim groups As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            For Each table In tables
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = $"SELECT DISTINCT FilePath FROM {table}"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If reader.IsDBNull(0) Then Continue While
                            Dim path = reader.GetString(0)
                            Dim key = PathKey(path)
                            Dim spellings As List(Of String) = Nothing
                            If Not groups.TryGetValue(key, spellings) Then
                                spellings = New List(Of String)()
                                groups(key) = spellings
                            End If
                            If Not spellings.Contains(path, StringComparer.Ordinal) Then spellings.Add(path)
                        End While
                    End Using
                End Using
            Next
            For Each key In groups.Keys.ToList()
                Dim spellings = groups(key)
                If spellings.Count = 1 AndAlso String.Equals(spellings(0), key, StringComparison.Ordinal) Then groups.Remove(key)
            Next
            Return groups
        End Function

        Private Shared Function InList(cmd As SqliteCommand, spellings As List(Of String)) As String
            Dim names As New List(Of String)()
            For i = 0 To spellings.Count - 1
                names.Add("$s" & i)
                cmd.Parameters.AddWithValue("$s" & i, spellings(i))
            Next
            Return String.Join(",", names)
        End Function

        Private Shared Function NormalizeImageMetaPaths(conn As SqliteConnection, tx As SqliteTransaction) As Integer
            Dim groups = ReadPathGroups(conn, tx, {"ImageMeta"})
            For Each entry In groups
                Dim key = entry.Key
                Dim rows As New List(Of Dictionary(Of String, Object))()
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = $"SELECT * FROM ImageMeta WHERE FilePath IN ({InList(cmd, entry.Value)})"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            Dim row As New Dictionary(Of String, Object)(StringComparer.Ordinal)
                            For c = 0 To reader.FieldCount - 1
                                row(reader.GetName(c)) = reader.GetValue(c)
                            Next
                            rows.Add(row)
                        End While
                    End Using
                End Using
                If rows.Count = 0 Then Continue For

                ' Die Zeile, die schon die Katalogform traegt, ist der Ausgangspunkt; sonst die erste.
                Dim merged = If(rows.FirstOrDefault(Function(r) String.Equals(TryCast(r("FilePath"), String), key, StringComparison.Ordinal)), rows(0))
                merged = New Dictionary(Of String, Object)(merged, StringComparer.Ordinal)
                For Each other In rows
                    For Each column In other.Keys
                        Dim mine = merged(column)
                        Dim theirs = other(column)
                        Select Case column
                            Case "FilePath"
                            Case "Rating", "IsFavorite"
                                merged(column) = Math.Max(Convert.ToInt64(If(TypeOf mine Is DBNull, 0L, mine), CultureInfo.InvariantCulture),
                                                          Convert.ToInt64(If(TypeOf theirs Is DBNull, 0L, theirs), CultureInfo.InvariantCulture))
                            Case "Tags"
                                merged(column) = String.Join(",", ParseTags(TryCast(mine, String)).
                                    Concat(ParseTags(TryCast(theirs, String))).Distinct(StringComparer.OrdinalIgnoreCase))
                            Case Else
                                If TypeOf mine Is DBNull OrElse (TypeOf mine Is String AndAlso CStr(mine).Length = 0) Then merged(column) = theirs
                        End Select
                    Next
                Next
                merged("FilePath") = key

                Using del = conn.CreateCommand()
                    del.Transaction = tx
                    del.CommandText = $"DELETE FROM ImageMeta WHERE FilePath IN ({InList(del, entry.Value)})"
                    del.ExecuteNonQuery()
                End Using
                Using ins = conn.CreateCommand()
                    ins.Transaction = tx
                    Dim columns = merged.Keys.ToList()
                    ins.CommandText = $"INSERT INTO ImageMeta({String.Join(",", columns)}) VALUES({String.Join(",", columns.Select(Function(c, i) "$v" & i))})"
                    For i = 0 To columns.Count - 1
                        ins.Parameters.AddWithValue("$v" & i, merged(columns(i)))
                    Next
                    ins.ExecuteNonQuery()
                End Using
            Next
            Return groups.Count
        End Function

        ''' <summary>Fuer zwei zusammengehoerige Tabellen (Gesichter mit ihrem Lauf, KI-Stichwoerter
        ''' mit ihrem Lauf): je Datei bleibt der Stand EINER Schreibweise. Die Abfrage liefert je
        ''' Schreibweise von Hand angefasste Zeilen, Zeilenzahl und Zeitpunkt des Laufs; gewonnen
        ''' wird in dieser Reihenfolge.</summary>
        Private Shared Function NormalizeGroupedPaths(conn As SqliteConnection, tx As SqliteTransaction,
                                                      tables As String(), scoreQuery As String) As Integer
            Dim groups = ReadPathGroups(conn, tx, tables)
            For Each entry In groups
                Dim key = entry.Key
                Dim scores As New Dictionary(Of String, (Manual As Long, Count As Long, Stamp As String))(StringComparer.Ordinal)
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = String.Format(CultureInfo.InvariantCulture, scoreQuery, InList(cmd, entry.Value))
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            Dim path = reader.GetString(0)
                            Dim current As (Manual As Long, Count As Long, Stamp As String) = (0L, 0L, "")
                            scores.TryGetValue(path, current)
                            Dim stamp = If(reader.IsDBNull(3), "", reader.GetString(3))
                            scores(path) = (current.Manual + If(reader.IsDBNull(1), 0L, reader.GetInt64(1)),
                                            current.Count + If(reader.IsDBNull(2), 0L, reader.GetInt64(2)),
                                            If(String.CompareOrdinal(stamp, current.Stamp) > 0, stamp, current.Stamp))
                        End While
                    End Using
                End Using
                If scores.Count = 0 Then Continue For
                Dim chosen = scores.OrderByDescending(Function(s) s.Value.Manual).
                    ThenByDescending(Function(s) s.Value.Count).
                    ThenByDescending(Function(s) s.Value.Stamp, StringComparer.Ordinal).First().Key
                Dim others = entry.Value.Where(Function(p) Not String.Equals(p, chosen, StringComparison.Ordinal)).ToList()
                For Each table In tables
                    If others.Count > 0 Then
                        Using del = conn.CreateCommand()
                            del.Transaction = tx
                            del.CommandText = $"DELETE FROM {table} WHERE FilePath IN ({InList(del, others)})"
                            del.ExecuteNonQuery()
                        End Using
                    End If
                    Using upd = conn.CreateCommand()
                        upd.Transaction = tx
                        upd.CommandText = $"UPDATE {table} SET FilePath = $k WHERE FilePath = $c"
                        upd.Parameters.AddWithValue("$k", key)
                        upd.Parameters.AddWithValue("$c", chosen)
                        upd.ExecuteNonQuery()
                    End Using
                Next
            Next
            Return groups.Count
        End Function

        ''' <summary>Pfade einer Tabelle, die sich NUR in der Gross- und Kleinschreibung
        ''' unterscheiden, je Gruppe alle Schreibweisen.
        '''
        ''' WOFUER: `FilePath` vergleicht byteweise, geschrieben wird der Pfad aber in der Schreibweise
        ''' des Aufrufers. Unter Windows meinen zwei solche Zeilen dieselbe Datei: sie wird doppelt
        ''' eingelesen, der Ordner bleibt beim Sofortbestand leer, und jede Schreibweise traegt ihre
        ''' eigene Bewertung. Ob das bei Nutzern vorkommt, ist nicht belegt; diese Zaehlung soll es
        ''' zeigen, bevor der Katalog umgebaut wird. Unter Linux sind solche Pfade zwei Dateien und
        ''' kein Befund, deshalb fragt nur der Windows-Start danach.</summary>
        Friend Function FindCaseOnlyDuplicatePaths(table As String) As List(Of List(Of String))
            Dim result As New List(Of List(Of String))()
            If Not PathKeyedTables.Contains(table) Then Return result
            Dim paths As New List(Of String)()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = $"SELECT DISTINCT FilePath FROM {table}"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If Not reader.IsDBNull(0) Then paths.Add(reader.GetString(0))
                        End While
                    End Using
                End Using
            End Using
            For Each group In paths.GroupBy(Function(p) p, StringComparer.OrdinalIgnoreCase)
                Dim spellings = group.Distinct(StringComparer.Ordinal).ToList()
                If spellings.Count > 1 Then result.Add(spellings)
            Next
            Return result
        End Function

        Private Sub LogCaseOnlyDuplicatePaths()
            Try
                Dim parts As New List(Of String)()
                Dim example As String = Nothing
                For Each table In PathKeyedTables
                    Dim groups = FindCaseOnlyDuplicatePaths(table)
                    parts.Add($"{table} {groups.Count}")
                    If example Is Nothing AndAlso groups.Count > 0 Then example = String.Join(" | ", groups(0))
                Next
                DiagnosticLogService.LogAlways("Library.CaseOnlyDuplicates",
                    "Pfade nur in anderer Schreibweise: " & String.Join(", ", parts) &
                    If(example Is Nothing, "", $"; Beispiel: {example}"))
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.CaseOnlyDuplicates", ex)
            End Try
        End Sub

        Private Sub InitDb()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                ' WAL statt des Standard-Rollback-Journals: Schreibvorgänge müssen nicht mehr bei
                ' jedem Commit auf die Haupt-DB-Datei fsyncen, sondern nur auf die WAL-Datei -
                ' spürbar schneller bei den vielen kleinen Writes (Rating/Favorit/Tags pro Bild).
                Using pragmaCmd = conn.CreateCommand()
                    pragmaCmd.CommandText = "PRAGMA journal_mode=WAL"
                    pragmaCmd.ExecuteNonQuery()
                End Using
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "CREATE TABLE IF NOT EXISTS ImageMeta (" &
                        "  FilePath TEXT PRIMARY KEY," &
                        "  IsFavorite INTEGER NOT NULL DEFAULT 0," &
                        "  Rating    INTEGER NOT NULL DEFAULT 0," &
                        "  Tags      TEXT    NOT NULL DEFAULT ''" &
                        ")"
                    cmd.ExecuteNonQuery()
                End Using
                EnsureExifColumns(conn)
                EnsurePeopleTables(conn)
                EnsureFaceColumns(conn)
                EnsureAiTagTables(conn)
                EnsureKeywordTreeTable(conn)
                EnsureXmpMarkSyncTable(conn)
                EnsureSeenMountTable(conn)
                EnsureImportTables(conn)
                If Not PathIdentity.IgnoresCase Then Return
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "PRAGMA user_version"
                    If Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) >= 1 Then Return
                End Using
            End Using
            Try
                NormalizeStoredPaths()
            Catch ex As Exception
                ' Kein Abbruch des Starts: der Katalog arbeitet weiter, nur die Altzeilen in fremder
                ' Schreibweise bleiben stehen, und beim naechsten Start wird es erneut versucht.
                DiagnosticLogService.LogException("Library.NormalizeStoredPaths", ex)
            End Try
        End Sub

        ''' <summary>Die Ordnung der Stichwörter: je Wort eine Zeile mit dem übergeordneten Wort.
        ''' Ein LEERES übergeordnetes Wort ist eine Aussage und kein Fehlen: das Wort wurde bewusst
        ''' auf die oberste Ebene gestellt, und ein Pfad aus einer fremden Datei hängt es danach
        ''' nicht wieder um (siehe <see cref="LearnKeywordPath"/>).
        ''' Dazu die Wege, an denen ein Wort stand, bevor der Benutzer es umgehängt hat.</summary>
        Private Shared Sub EnsureKeywordTreeTable(conn As SqliteConnection)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "CREATE TABLE IF NOT EXISTS KeywordParent (" &
                    "  Name   TEXT PRIMARY KEY," &
                    "  Parent TEXT NOT NULL DEFAULT ''" &
                    ");" &
                    "CREATE TABLE IF NOT EXISTS KeywordFormerPath (Path TEXT PRIMARY KEY)"
                cmd.ExecuteNonQuery()
            End Using
        End Sub

        ''' <summary>Die Orte, an denen schon einmal ein Datentraeger eingehaengt war (nur Linux). Ein
        ''' Laufwerk unter <c>~/nas</c> oder <c>/srv/fotos</c>, das nicht in fstab steht, ist
        ''' ausgehaengt sonst nicht von geloeschten Dateien zu unterscheiden.</summary>
        Private Shared Sub EnsureSeenMountTable(conn As SqliteConnection)
            Using cmd = conn.CreateCommand()
                cmd.CommandText = "CREATE TABLE IF NOT EXISTS SeenMount (Root TEXT PRIMARY KEY)"
                cmd.ExecuteNonQuery()
            End Using
        End Sub

        ''' <summary>Merkt sich die gerade eingehaengten Datentraeger.</summary>
        Friend Sub RememberMounts(volumes As VolumePresence)
            If volumes Is Nothing OrElse volumes.StorageMounts.Count = 0 Then Return
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Dim known = New HashSet(Of String)(ReadSeenMounts(conn), StringComparer.Ordinal)
                    For Each mountPoint In volumes.StorageMounts
                        If Not known.Add(mountPoint) Then Continue For
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText = "INSERT OR IGNORE INTO SeenMount(Root) VALUES($r)"
                            cmd.Parameters.AddWithValue("$r", mountPoint)
                            cmd.ExecuteNonQuery()
                        End Using
                    Next
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.RememberMounts", ex)
            End Try
        End Sub

        Private Shared Function ReadSeenMounts(conn As SqliteConnection) As List(Of String)
            Dim result As New List(Of String)()
            Using cmd = conn.CreateCommand()
                cmd.CommandText = "SELECT Root FROM SeenMount"
                Using reader = cmd.ExecuteReader()
                    While reader.Read()
                        result.Add(reader.GetString(0))
                    End While
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Die beiden Tabellen fuer Personen. Eigene Tabellen statt Spalten in ImageMeta:
        ''' ein Bild kann mehrere Gesichter tragen, und eine Person steht in vielen Bildern - das
        ''' passt in keine Spalte.
        '''
        ''' Face haelt den Merkmalsvektor als BLOB (128 Single, 512 Byte). Als Text waere er dreimal
        ''' so gross und muesste bei jedem Vergleich geparst werden; verglichen wird bei jedem neuen
        ''' Gesicht gegen den ganzen Bestand.
        '''
        ''' ScannedAt und SourceModifiedAt tragen den Wiederholungslauf: ein zweiter Durchgang ueber
        ''' denselben Ordner soll nur anfassen, was neu oder geaendert ist. Deshalb wird auch ein
        ''' Bild OHNE Gesichter vermerkt (Zeile in ScannedImage) - sonst wuerde es bei jedem Lauf
        ''' erneut durchsucht, und gerade Landschaftsordner bestehen fast nur daraus.
        '''
        ''' PersonId ist NULL, solange ein Gesicht keiner Gruppe zugeordnet ist. Eine Person ohne
        ''' Namen ist ausdruecklich erlaubt: die Gruppierung entsteht automatisch, der Name kommt
        ''' vom Benutzer und oft erst viel spaeter.
        '''
        ''' IsManual heisst: der Benutzer hat dieses Gesicht angefasst - einen Namen eingetragen oder
        ''' eine Fehlzuordnung geloest. Ein erneuter Durchlauf laesst es dann stehen, statt es zu
        ''' loeschen und neu zu erkennen. Fest ist genau das ANGEFASSTE Gesicht und nicht die ganze
        ''' Gruppe: sonst waere nach dem Benennen einer Person mit hundert Bildern keine einzige
        ''' Fehlzuordnung darin je wieder zu berichtigen.</summary>
        Private Shared Sub EnsurePeopleTables(conn As SqliteConnection)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "CREATE TABLE IF NOT EXISTS Person (" &
                    "  Id        TEXT PRIMARY KEY," &
                    "  Name      TEXT NOT NULL DEFAULT ''," &
                    "  CreatedAt TEXT NOT NULL DEFAULT ''" &
                    ");" &
                    "CREATE TABLE IF NOT EXISTS Face (" &
                    "  Id          TEXT PRIMARY KEY," &
                    "  FilePath    TEXT NOT NULL," &
                    "  PersonId    TEXT," &
                    "  X           REAL NOT NULL," &
                    "  Y           REAL NOT NULL," &
                    "  Width       REAL NOT NULL," &
                    "  Height      REAL NOT NULL," &
                    "  Score       REAL NOT NULL DEFAULT 0," &
                    "  Embedding   BLOB," &
                    "  ScannedAt   TEXT NOT NULL DEFAULT ''," &
                    "  IsManual    INTEGER NOT NULL DEFAULT 0" &
                    ");" &
                    "CREATE TABLE IF NOT EXISTS ScannedImage (" &
                    "  FilePath         TEXT PRIMARY KEY," &
                    "  SourceModifiedAt TEXT NOT NULL DEFAULT ''," &
                    "  FaceCount        INTEGER NOT NULL DEFAULT 0," &
                    "  ScannedAt        TEXT NOT NULL DEFAULT ''" &
                    ");" &
                    "CREATE INDEX IF NOT EXISTS IX_Face_FilePath ON Face(FilePath);" &
                    "CREATE INDEX IF NOT EXISTS IX_Face_PersonId ON Face(PersonId);"
                cmd.ExecuteNonQuery()
            End Using
        End Sub

        ' SQLite kennt kein "ADD COLUMN IF NOT EXISTS" - deshalb erst per PRAGMA table_info
        ' prüfen, welche Spalten schon existieren, damit bestehende library.db-Dateien (aus
        ' Versionen ohne EXIF-Unterstützung) sicher migriert werden, ohne die Tabelle neu anzulegen.
        Private Shared ReadOnly ExifColumns As (Name As String, Sql As String)() = {
            ("DateTaken", "TEXT"),
            ("Camera", "TEXT"),
            ("Lens", "TEXT"),
            ("Aperture", "REAL"),
            ("FocalLengthMm", "REAL"),
            ("Iso", "INTEGER"),
            ("ShutterSpeed", "TEXT"),
            ("GpsLatitude", "REAL"),
            ("GpsLongitude", "REAL"),
            ("ImageWidth", "INTEGER"),
            ("ImageHeight", "INTEGER"),
            ("DateModifiedExif", "TEXT"),
            ("FileCreatedAt", "TEXT"),
            ("HasExifMetadata", "INTEGER NOT NULL DEFAULT 0"),
            ("HasIptcMetadata", "INTEGER NOT NULL DEFAULT 0"),
            ("HasXmpMetadata", "INTEGER NOT NULL DEFAULT 0"),
            ("ScannedSourceModifiedAt", "TEXT"),
            ("ExifSummary", "TEXT"),
            ("IptcSummary", "TEXT"),
            ("XmpSummary", "TEXT"),
            ("HasIccProfile", "INTEGER NOT NULL DEFAULT 0"),
            ("IccSummary", "TEXT"),
            ("SummaryFormat", "TEXT"),
            ("ColorLabel", "TEXT"),
            ("ScannedSidecarModifiedAt", "TEXT"),
            ("City", "TEXT"),
            ("Country", "TEXT"),
            ("CountryCode", "TEXT"),
            ("PickState", "INTEGER NOT NULL DEFAULT 0"),
            ("CaptureMode", "INTEGER NOT NULL DEFAULT 0"),
            ("Title", "TEXT"),
            ("Headline", "TEXT"),
            ("Description", "TEXT"),
            ("Creator", "TEXT"),
            ("Credit", "TEXT"),
            ("Copyright", "TEXT"),
            ("ClearedCopies", "TEXT"),
            ("DateTakenOffset", "TEXT"),
            ("MotionKind", "INTEGER NOT NULL DEFAULT 0"),
            ("MotionId", "TEXT"),
            ("RatingChangedAt", "TEXT"),
            ("ColorLabelChangedAt", "TEXT"),
            ("PickStateChangedAt", "TEXT"),
            ("RemovedKeywords", "TEXT"),
            ("RemovedMarks", "TEXT")
        }

        ''' <summary>Spalten, die spaeter zur Gesichtstabelle dazugekommen sind. Bestehende
        ''' Bibliotheken tragen sie nicht - ohne dieses Nachziehen faende jede Abfrage darauf
        ''' nichts.
        '''
        ''' IsDrawn heisst: den KASTEN hat der Benutzer selbst aufgezogen, die Erkennung hatte das
        ''' Gesicht nicht gefunden. Getrennt von IsManual, weil beides Verschiedenes meint: ein
        ''' gezeichnetes Gesicht kann einer Gruppe als Vorschlag zugeordnet sein (IsManual=0) und
        ''' muss trotzdem jeden Neulauf ueberleben - die Erkennung fande es ja nicht wieder.</summary>
        Private Shared ReadOnly FaceColumns As (Name As String, Sql As String)() = {
            ("IsManual", "INTEGER NOT NULL DEFAULT 0"),
            ("IsDrawn", "INTEGER NOT NULL DEFAULT 0")
        }

        ''' <summary>Dasselbe fuer die Personentabelle. IsUnknownBin kennzeichnet die EINE Gruppe,
        ''' in die herausgeloeste Gesichter wandern.</summary>
        Private Shared ReadOnly PersonColumns As (Name As String, Sql As String)() = {
            ("IsUnknownBin", "INTEGER NOT NULL DEFAULT 0")
        }

        Private Shared Sub EnsureFaceColumns(conn As SqliteConnection)
            AddMissingColumns(conn, "Face", FaceColumns)
            AddMissingColumns(conn, "Person", PersonColumns)
        End Sub

        Private Shared Sub AddMissingColumns(conn As SqliteConnection, table As String,
                                             columns As (Name As String, Sql As String)())
            Dim existing As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Using cmd = conn.CreateCommand()
                cmd.CommandText = $"PRAGMA table_info({table})"
                Using reader = cmd.ExecuteReader()
                    Dim nameOrdinal = reader.GetOrdinal("name")
                    While reader.Read()
                        existing.Add(reader.GetString(nameOrdinal))
                    End While
                End Using
            End Using

            For Each column In columns
                If existing.Contains(column.Name) Then Continue For
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column.Name} {column.Sql}"
                    cmd.ExecuteNonQuery()
                End Using
            Next
        End Sub

        Private Shared Sub EnsureExifColumns(conn As SqliteConnection)
            Dim existing As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Using cmd = conn.CreateCommand()
                cmd.CommandText = "PRAGMA table_info(ImageMeta)"
                Using reader = cmd.ExecuteReader()
                    Dim nameOrdinal = reader.GetOrdinal("name")
                    While reader.Read()
                        existing.Add(reader.GetString(nameOrdinal))
                    End While
                End Using
            End Using

            For Each column In ExifColumns
                If existing.Contains(column.Name) Then Continue For
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = $"ALTER TABLE ImageMeta ADD COLUMN {column.Name} {column.Sql}"
                    cmd.ExecuteNonQuery()
                End Using
            Next
        End Sub

        Public Function GetFavorite(filePath As String) As Boolean
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT IsFavorite FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    Return r IsNot Nothing AndAlso Not TypeOf r Is DBNull AndAlso CInt(r) <> 0
                End Using
            End Using
        End Function

        ''' <summary>Darf zu diesem Pfad ueberhaupt eine Katalogzeile entstehen?
        '''
        ''' WAS IM PAPIERKORB LIEGT, KOMMT NICHT IN DEN KATALOG. Der Riegel stand zuerst nur in
        ''' SetExifData, weil das der Schreibweg des Katalogindex ist. Er ist aber nicht der
        ''' einzige: Bewertung, Favorit, Farbetikett, Stichwoerter, der Import einer .fpxmp und die
        ''' Ortsangaben legen genauso eine Zeile an ("INSERT INTO ImageMeta ... ON CONFLICT"). Ein
        ''' weggeworfenes Bild, das ueber eine Suchliste noch einmal in der Galerie stand, kam auf
        ''' diesem Weg in den Katalog zurueck - und von dort in Trefferliste, Ortsfilter und
        ''' Personengruppe (Nutzerbefund).
        '''
        ''' Eine Stelle fuer die Regel, nicht acht: die naechste Spalte bekommt ihren eigenen
        ''' Schreibweg, und der soll nicht daran haengen, dass jemand an den Riegel denkt.
        '''
        ''' Dasselbe fuer die Systemordner von NAS und Betriebssystem ("@eaDir", "#snapshot", siehe
        ''' FileOperationPolicy.IsSystemFolderName): wer einen davon von Hand oeffnet, sieht seinen
        ''' Inhalt, aber der Blick hinein legt keine Zeilen an, die danach in Suche, Ortsfilter und
        ''' Personen auftauchten.</summary>
        Private Shared Function IsCatalogWritable(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            If FileOperationPolicy.IsTrashOrSystemFolder(filePath) Then Return False
            ' Versteckte Ordner (Punkt oder Merkmal des Dateisystems, etwa AppData unter Windows)
            ' nur mit "Versteckte Ordner anzeigen". Ein Bild von dort, das ueber Oeffnen mit oder
            ' eine Suche in die Ansicht kam, legt sonst keine Zeile an.
            Return Models.FolderNode.ShowHiddenFolders OrElse Not FileOperationPolicy.IsInHiddenFolderOnDisk(filePath)
        End Function

        Public Sub SetFavorite(filePath As String, isFavorite As Boolean)
            filePath = MovedPaths.Current(filePath)
            If Not IsCatalogWritable(filePath) Then Return
            Using CatalogFileBatch.Reserve(filePath)
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "INSERT INTO ImageMeta(FilePath,IsFavorite) VALUES($p,$f) " &
                            "ON CONFLICT(FilePath) DO UPDATE SET IsFavorite=$f"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.Parameters.AddWithValue("$f", If(isFavorite, 1, 0))
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
                CatalogFileBatch.Write(filePath, Sub(path) SyncCatalogToFpxmp(path, favoriteChanged:=True))
                RaiseEvent AttributesChanged(Me, New CatalogAttributeChange({filePath}) With {.IsFavorite = isFavorite})
            End Using
        End Sub

        ''' <summary>Bewertung, Favorit, Farbetikett oder Auswahlmarke haben sich fuer diese Pfade
        ''' geaendert; die Meldung traegt den neuen Wert mit (<see cref="CatalogAttributeChange"/>).
        ''' Wer Bilder als <see cref="Models.ImageItem"/> im Speicher haelt (Galerie, Filmstreifen von
        ''' Betrachter und Editor, ihre Info-Leisten), uebernimmt ihn. Vorher setzte nur die Galerie
        ''' ihre eigenen Elemente; was Betrachter oder Editor vergaben, stand im Katalog, aber nicht
        ''' an den Kacheln, bis sie neu geladen wurden. Kann auf jedem Faden kommen.</summary>
        Public Event AttributesChanged As EventHandler(Of CatalogAttributeChange)

        ''' <summary>Eine Datei oder ein Ordner liegt jetzt an einem anderen Ort
        ''' (<see cref="MoveEverythingForPath"/>). Fuer alle, die sich Pfade ueber einen
        ''' Ordnerwechsel hinweg merken. Kann auf jedem Faden kommen.</summary>
        Public Event PathMoved As EventHandler(Of (OldPath As String, NewPath As String))

        ''' <summary>Meldet Stichwoerter, die eine Uebernahme aus Datei oder Begleitdatei in die Zeile
        ''' geschrieben hat (<see cref="ImportFileKeywords"/> selbst meldet nichts, es laeuft auch im
        ''' Katalogindex). <paramref name="tags"/> ist die ganze neue Liste.</summary>
        Friend Sub NotifyTagsImported(filePath As String, tags As IEnumerable(Of String))
            If String.IsNullOrWhiteSpace(filePath) OrElse tags Is Nothing Then Return
            RaiseEvent AttributesChanged(Me, New CatalogAttributeChange({filePath}) With {.Tags = tags.ToList()})
        End Sub

        Public Function GetRating(filePath As String) As Integer
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Rating FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    If r Is Nothing OrElse TypeOf r Is DBNull Then Return 0
                    Return CInt(r)
                End Using
            End Using
        End Function

        ''' <summary>Die Katalogfelder einer Begleitdatei aus einem gemeinsamen Datenbankstand. Sterne,
        ''' Etikett und Markierung sind Nothing, wenn sie leer sind und der Anwender sie nie geaendert hat:
        ''' leer kann dann auch "noch nicht eingelesen" heissen.</summary>
        Friend Function GetSidecarCatalogData(filePath As String) As RawSidecarService.RawSidecarCatalogData
            Dim result As New RawSidecarService.RawSidecarCatalogData With {
                .IsFavorite = False, .HasKeywords = True
            }
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Rating, IsFavorite, ColorLabel, Tags, PickState," &
                                      " IFNULL(RatingChangedAt,''), IFNULL(ColorLabelChangedAt,''), IFNULL(PickStateChangedAt,'')" &
                                      " FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        If reader.Read() Then
                            If Not reader.IsDBNull(0) Then result.Rating = Math.Max(0, Math.Min(5, reader.GetInt32(0)))
                            If Not reader.IsDBNull(1) Then result.IsFavorite = reader.GetInt32(1) <> 0
                            ' Getrimmt wie in RawSidecarService.TryWriteCatalog: beide Wege schreiben
                            ' dieselbe Datei und muessen denselben Wert hineinlegen.
                            If Not reader.IsDBNull(2) Then result.ColorLabel = reader.GetString(2).Trim()
                            If Not reader.IsDBNull(3) Then result.Keywords = ParseTags(reader.GetString(3))
                            If Not reader.IsDBNull(4) Then result.PickState = NormalizePickState(reader.GetInt32(4))
                            Dim changedBefore = {reader.GetString(5).Length > 0, reader.GetString(6).Length > 0, reader.GetString(7).Length > 0}
                            If result.Rating.GetValueOrDefault() = 0 Then result.Rating = If(changedBefore(0), CType(0, Integer?), Nothing)
                            If String.IsNullOrEmpty(result.ColorLabel) Then result.ColorLabel = If(changedBefore(1), "", Nothing)
                            If result.PickState.GetValueOrDefault() = 0 Then result.PickState = If(changedBefore(2), CType(0, Integer?), Nothing)
                        End If
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Hat der Katalog eine Zeile fuer diese Datei?</summary>
        Friend Function HasCatalogRow(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT 1 FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Return cmd.ExecuteScalar() IsNot Nothing
                End Using
            End Using
        End Function

        Public Function HasXmpMetadata(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT HasXmpMetadata FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    Return r IsNot Nothing AndAlso Not TypeOf r Is DBNull AndAlso CInt(r) <> 0
                End Using
            End Using
        End Function

        ''' <param name="catalogOnly">Nur die Katalogspalte, keine .fpxmp und keine XMP - fuer die
        ''' Uebernahme aus Datei und Begleitdateien (FileCatalogImportService). Gemeldet wird trotzdem.</param>
        ''' <param name="onlyIfUnrated">Fuer die Uebernahme aus Dateien: geschrieben wird nur, solange
        ''' die Zeile keine Bewertung traegt, und zwar in DERSELBEN Anweisung. Eine Pruefung vorher
        ''' und ein Schreiben danach liessen ein Fenster, in dem eine gerade vergebene Bewertung des
        ''' Nutzers vom Import ueberschrieben wuerde.</param>
        ''' <param name="imported">Der Wert kommt aus einer Datei, nicht vom Nutzer: die Zeit der
        ''' eigenen Aenderung (RatingChangedAt) bleibt stehen. Mit <paramref name="catalogOnly"/> oder
        ''' <paramref name="onlyIfUnrated"/> gilt das ohnehin.</param>
        ''' <returns>False, wenn nichts geschrieben wurde (Zeile nicht beschreibbar, oder mit
        ''' <paramref name="onlyIfUnrated"/> schon bewertet).</returns>
        Public Function SetRating(filePath As String, rating As Integer, Optional syncToXmp As Boolean = False,
                                  Optional catalogOnly As Boolean = False, Optional onlyIfUnrated As Boolean = False,
                                  Optional imported As Boolean = False) As Boolean
            filePath = MovedPaths.Current(filePath)
            If Not IsCatalogWritable(filePath) Then Return False
            Dim localChange = Not catalogOnly AndAlso Not onlyIfUnrated AndAlso Not imported
            Dim changed As Integer
            Using CatalogFileBatch.Reserve(filePath)
                If (onlyIfUnrated OrElse imported) AndAlso FileOrigin.IsStale(filePath) Then Return False
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction(), cmd = conn.CreateCommand()
                        If (onlyIfUnrated OrElse imported) AndAlso FileOrigin.Blocks(filePath) Then Return False
                        cmd.Transaction = tx
                        cmd.CommandText = If(localChange,
                            "INSERT INTO ImageMeta(FilePath,Rating,RatingChangedAt) VALUES($p,$r,$at) " &
                            "ON CONFLICT(FilePath) DO UPDATE SET Rating=$r," &
                            "RatingChangedAt=CASE WHEN IFNULL(ImageMeta.Rating,0)=$r THEN ImageMeta.RatingChangedAt ELSE $at END",
                            "INSERT INTO ImageMeta(FilePath,Rating) VALUES($p,$r) " &
                            "ON CONFLICT(FilePath) DO UPDATE SET Rating=$r" &
                            If(onlyIfUnrated, " WHERE IFNULL(ImageMeta.Rating,0)=0", ""))
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.Parameters.AddWithValue("$r", rating)
                        If localChange Then cmd.Parameters.AddWithValue("$at", LocalChangeStamp())
                        changed = cmd.ExecuteNonQuery()
                        tx.Commit()
                    End Using
                End Using
                If onlyIfUnrated AndAlso changed = 0 Then Return False

                ' Katalog (Rating/Label/Stichworte) optional zusätzlich ins XMP-Sidecar - gegated über die
                ' Einstellung SyncCatalogToXmp (siehe SyncCatalogToXmpSidecar). .fpxmp bleibt primär.
                If Not catalogOnly Then WriteMarkFiles({filePath}, syncToXmp, CatalogField.Rating, isCleared:=localChange AndAlso rating = 0)
                RaiseEvent AttributesChanged(Me, New CatalogAttributeChange({filePath}) With {.Rating = rating})
                Return True
            End Using
        End Function

        Public Function GetColorLabel(filePath As String) As String
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT ColorLabel FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    If r Is Nothing OrElse TypeOf r Is DBNull Then Return ""
                    Return CStr(r)
                End Using
            End Using
        End Function

        ''' <summary>Übernimmt Bewertung, Favorit, Farbetikett, Markierung und Stichworte eines Eintrags auf
        ''' eine NEUE Datei - für „Speichern unter" und „Konvertieren nach":
        ''' das Katalog-Wissen wandert zur Kopie mit, das Original behält seins.
        ''' Die Flags kommen aus den Einzeloptionen des Speichern-unter-/Konvertieren-Dialogs.</summary>
        Public Sub CopyEntryMeta(sourcePath As String, targetPath As String,
                                 Optional copyRating As Boolean = True,
                                 Optional copyFavorite As Boolean = True,
                                 Optional copyColorLabel As Boolean = True,
                                 Optional copyKeywords As Boolean = True,
                                 Optional copyPickState As Boolean = True)
            If String.IsNullOrWhiteSpace(sourcePath) OrElse String.IsNullOrWhiteSpace(targetPath) Then Return
            If String.Equals(sourcePath, targetPath, PathIdentity.Comparison) Then Return
            Try
                If copyRating Then
                    Dim rating = GetRating(sourcePath)
                    If rating > 0 Then SetRating(targetPath, rating)
                End If
                If copyFavorite AndAlso GetFavorite(sourcePath) Then SetFavorite(targetPath, True)
                If copyColorLabel Then
                    Dim label = GetColorLabel(sourcePath)
                    If Not String.IsNullOrEmpty(label) Then SetColorLabelForMany({targetPath}, label)
                End If
                If copyPickState Then
                    Dim pick = GetPickState(sourcePath)
                    If pick <> 0 Then SetPickStateForMany({targetPath}, pick)
                End If
                If copyKeywords Then
                    Dim tags = GetTags(sourcePath)
                    If tags.Count > 0 Then SetTags(targetPath, tags)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.CopyEntryMeta", ex)
            End Try
        End Sub

        ''' <summary>Entfernt die Katalogzeile einer geloeschten zusaetzlichen Variante. Nur fuer den
        ''' Schluessel einer Variante: die Zeilen einer Datei raeumt das Aufraeumen des Katalogs.</summary>
        Public Sub DeleteVariantEntry(variantKey As String)
            If Not Services.VariantKey.IsVariant(variantKey) Then Return
            CatalogFileBatch.Settle(variantKey)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "DELETE FROM ImageMeta WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(variantKey))
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.DeleteVariantEntry", ex)
            End Try
        End Sub

        ''' <summary>Alle vergebenen Farbetiketten auf einmal (Pfad → Hex). Für die Galerie-Kacheln von
        ''' Immich-Items: statt zehntausende Pseudo-Pfade einzeln abzufragen, wird die kleine Menge
        ''' tatsächlich etikettierter Einträge geladen und darüber zugeordnet.</summary>
        Public Function GetAllColorLabels() As Dictionary(Of String, String)
            Dim result As New Dictionary(Of String, String)(PathIdentity.Comparer)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT FilePath, ColorLabel FROM ImageMeta WHERE ColorLabel IS NOT NULL AND ColorLabel <> ''"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            result(reader.GetString(0)) = reader.GetString(1)
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Setzt das Farbetikett für mehrere Dateien in einer Transaktion (Mehrfachauswahl).
        ''' Leerstring = Etikett entfernen.</summary>
        ''' <param name="catalogOnly">Nur die Katalogspalte, keine .fpxmp und keine XMP - fuer die
        ''' Uebernahme aus Datei und Begleitdateien (FileCatalogImportService). Gemeldet wird trotzdem.</param>
        ''' <param name="imported">Der Wert kommt aus einer Datei, nicht vom Nutzer: die Zeit der
        ''' eigenen Aenderung (ColorLabelChangedAt) bleibt stehen.</param>
        ''' <param name="onlyIfEmpty">Fuer die Uebernahme aus Dateien: nur, solange die Zeile kein Etikett
        ''' traegt, geprueft in derselben Anweisung (wie onlyIfUnrated in <see cref="SetRating"/>).</param>
        ''' <returns>False, wenn nichts geschrieben wurde.</returns>
        Public Function SetColorLabelForMany(filePaths As IEnumerable(Of String), colorLabel As String, Optional syncToXmp As Boolean = False,
                                             Optional catalogOnly As Boolean = False, Optional imported As Boolean = False,
                                             Optional onlyIfEmpty As Boolean = False) As Boolean
            Dim list = If(filePaths, Enumerable.Empty(Of String)()).Select(AddressOf MovedPaths.Current).Where(AddressOf IsCatalogWritable).ToList()
            If list.Count = 0 Then Return False
            Dim value = If(colorLabel, "")
            If onlyIfEmpty OrElse imported Then list.RemoveAll(AddressOf FileOrigin.IsStale)
            If list.Count = 0 Then Return False
            Dim localChange = Not catalogOnly AndAlso Not imported AndAlso Not onlyIfEmpty
            Dim written As New List(Of String)()
            Using CatalogFileBatch.Reserve(list)
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using transaction = conn.BeginTransaction()
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = transaction
                            cmd.CommandText = If(localChange,
                                "INSERT INTO ImageMeta(FilePath,ColorLabel,ColorLabelChangedAt) VALUES($p,$c,$at) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET ColorLabel=$c," &
                                "ColorLabelChangedAt=CASE WHEN IFNULL(ImageMeta.ColorLabel,'')=$c THEN ImageMeta.ColorLabelChangedAt ELSE $at END",
                                "INSERT INTO ImageMeta(FilePath,ColorLabel) VALUES($p,$c) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET ColorLabel=$c" &
                                If(onlyIfEmpty, " WHERE IFNULL(ImageMeta.ColorLabel,'')=''", ""))
                            If localChange Then cmd.Parameters.AddWithValue("$at", LocalChangeStamp())
                            Dim pParam = cmd.Parameters.Add("$p", SqliteType.Text)
                            Dim cParam = cmd.Parameters.Add("$c", SqliteType.Text)
                            For Each path In list
                                If (onlyIfEmpty OrElse imported) AndAlso FileOrigin.Blocks(path) Then Continue For
                                pParam.Value = PathKey(path)
                                cParam.Value = value
                                If cmd.ExecuteNonQuery() > 0 Then written.Add(path)
                            Next
                        End Using
                        transaction.Commit()
                    End Using
                End Using
                If written.Count = 0 Then Return False

                If Not catalogOnly Then
                    WriteMarkFiles(written, syncToXmp, CatalogField.ColorLabel, isCleared:=localChange AndAlso value.Length = 0)
                End If
                RaiseEvent AttributesChanged(Me, New CatalogAttributeChange(written) With {.ColorLabel = value})
                Return True
            End Using
        End Function

        Friend Shared Function NormalizePickState(value As Integer) As Integer
            Return Math.Max(-1, Math.Min(1, value))
        End Function

        Public Function GetPickState(filePath As String) As Integer
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT PickState FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    If r Is Nothing OrElse TypeOf r Is DBNull Then Return 0
                    Return NormalizePickState(CInt(r))
                End Using
            End Using
        End Function

        ''' <summary>Setzt die Markierung beim Aussortieren fuer mehrere Dateien in einer Transaktion:
        ''' -1 verworfen, 0 keine, 1 behalten. Wandert wie Bewertung und Etikett in die .fpxmp und, bei
        ''' eingeschaltetem Abgleich, als xmpDM:good in die XMP-Beistelldatei.</summary>
        ''' <param name="catalogOnly">Nur die Katalogspalte, keine .fpxmp und keine XMP - fuer die
        ''' Uebernahme aus Datei und Begleitdateien (FileCatalogImportService, auch im Katalogindex,
        ''' der nichts neben den Fotos anlegen darf: KATALOGINDEX.md, „Die drei Zusagen"). Gemeldet
        ''' wird trotzdem, damit Kacheln und Info-Leisten die Markierung zeigen.</param>
        ''' <param name="imported">Der Wert kommt aus einer Datei, nicht vom Nutzer: die Zeit der
        ''' eigenen Aenderung (PickStateChangedAt) bleibt stehen.</param>
        ''' <param name="onlyIfEmpty">Wie in <see cref="SetColorLabelForMany"/>.</param>
        ''' <returns>False, wenn nichts geschrieben wurde.</returns>
        Public Function SetPickStateForMany(filePaths As IEnumerable(Of String), pickState As Integer, Optional syncToXmp As Boolean = False,
                                            Optional catalogOnly As Boolean = False, Optional imported As Boolean = False,
                                            Optional onlyIfEmpty As Boolean = False) As Boolean
            Dim list = If(filePaths, Enumerable.Empty(Of String)()).Select(AddressOf MovedPaths.Current).Where(AddressOf IsCatalogWritable).ToList()
            If list.Count = 0 Then Return False
            Dim value = NormalizePickState(pickState)
            If onlyIfEmpty OrElse imported Then list.RemoveAll(AddressOf FileOrigin.IsStale)
            If list.Count = 0 Then Return False
            Dim localChange = Not catalogOnly AndAlso Not imported AndAlso Not onlyIfEmpty
            Dim written As New List(Of String)()
            Using CatalogFileBatch.Reserve(list)
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using transaction = conn.BeginTransaction()
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = transaction
                            cmd.CommandText = If(localChange,
                                "INSERT INTO ImageMeta(FilePath,PickState,PickStateChangedAt) VALUES($p,$s,$at) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET PickState=$s," &
                                "PickStateChangedAt=CASE WHEN IFNULL(ImageMeta.PickState,0)=$s THEN ImageMeta.PickStateChangedAt ELSE $at END",
                                "INSERT INTO ImageMeta(FilePath,PickState) VALUES($p,$s) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET PickState=$s" &
                                If(onlyIfEmpty, " WHERE IFNULL(ImageMeta.PickState,0)=0", ""))
                            If localChange Then cmd.Parameters.AddWithValue("$at", LocalChangeStamp())
                            Dim pParam = cmd.Parameters.Add("$p", SqliteType.Text)
                            Dim sParam = cmd.Parameters.Add("$s", SqliteType.Integer)
                            sParam.Value = value
                            For Each path In list
                                If (onlyIfEmpty OrElse imported) AndAlso FileOrigin.Blocks(path) Then Continue For
                                pParam.Value = PathKey(path)
                                If cmd.ExecuteNonQuery() > 0 Then written.Add(path)
                            Next
                        End Using
                        transaction.Commit()
                    End Using
                End Using
                If written.Count = 0 Then Return False

                If Not catalogOnly Then
                    WriteMarkFiles(written, syncToXmp, CatalogField.PickState, isCleared:=localChange AndAlso value = 0)
                End If
                RaiseEvent AttributesChanged(Me, New CatalogAttributeChange(written) With {.PickState = value})
                Return True
            End Using
        End Function

        ''' <summary>Setzt die Bewertung für mehrere Dateien in einer einzigen Transaktion/Verbindung
        ''' (statt einer eigenen Verbindung + eigenem Commit pro Datei) - wichtig bei Mehrfachauswahl.</summary>
        Public Sub SetRatingForMany(filePaths As IEnumerable(Of String), rating As Integer, Optional syncToXmp As Boolean = False)
            Dim list = If(filePaths, Enumerable.Empty(Of String)()).Select(AddressOf MovedPaths.Current).Where(AddressOf IsCatalogWritable).ToList()
            If list.Count = 0 Then Return
            Using CatalogFileBatch.Reserve(list)
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using transaction = conn.BeginTransaction()
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = transaction
                            cmd.CommandText =
                                "INSERT INTO ImageMeta(FilePath,Rating,RatingChangedAt) VALUES($p,$r,$at) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET Rating=$r," &
                                "RatingChangedAt=CASE WHEN IFNULL(ImageMeta.Rating,0)=$r THEN ImageMeta.RatingChangedAt ELSE $at END"
                            cmd.Parameters.AddWithValue("$at", LocalChangeStamp())
                            Dim pParam = cmd.Parameters.Add("$p", SqliteType.Text)
                            Dim rParam = cmd.Parameters.Add("$r", SqliteType.Integer)
                            rParam.Value = rating
                            For Each path In list
                                pParam.Value = PathKey(path)
                                cmd.ExecuteNonQuery()
                            Next
                        End Using
                        transaction.Commit()
                    End Using
                End Using

                WriteMarkFiles(list, syncToXmp, CatalogField.Rating, isCleared:=rating = 0)
                RaiseEvent AttributesChanged(Me, New CatalogAttributeChange(list) With {.Rating = rating})
            End Using
        End Sub

        ' ---------------------------------------------------------------- Ordnung der Stichwörter

        Private ReadOnly _keywordParentsLock As New Object()
        ''' <summary>Die Tabelle KeywordParent im Speicher, auch die Zeilen mit leerem
        ''' übergeordnetem Wort. Nothing heißt: noch nicht gelesen. Im Speicher, weil
        ''' <see cref="LearnKeywordPath"/> bei jedem gelesenen Stichwortpfad fragt und die Antwort
        ''' fast immer "kenne ich schon" lautet.</summary>
        Private _keywordParents As Dictionary(Of String, String)

        Private Function KeywordParents() As Dictionary(Of String, String)
            SyncLock _keywordParentsLock
                If _keywordParents IsNot Nothing Then Return _keywordParents
                Dim loaded As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
                Try
                    Using conn = New SqliteConnection(_connectionString)
                        conn.Open()
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText = "SELECT Name, Parent FROM KeywordParent"
                            Using reader = cmd.ExecuteReader()
                                While reader.Read()
                                    If reader.IsDBNull(0) Then Continue While
                                    loaded(reader.GetString(0)) = If(reader.IsDBNull(1), "", reader.GetString(1))
                                End While
                            End Using
                        End Using
                    End Using
                Catch ex As Exception
                    DiagnosticLogService.LogException("Library.KeywordParents", ex)
                End Try
                _keywordParents = loaded
                Return _keywordParents
            End SyncLock
        End Function

        ''' <summary>Die Ordnung der Stichwörter als Momentaufnahme.</summary>
        Public Function GetKeywordTree() As KeywordTree
            SyncLock _keywordParentsLock
                Return New KeywordTree(KeywordParents().ToList())
            End SyncLock
        End Function

        ''' <summary>Hängt ein Stichwort unter ein anderes; ein leeres übergeordnetes Wort stellt es
        ''' auf die oberste Ebene. Falsch, wenn sich damit ein Kreis schlösse oder nichts zu
        ''' schreiben ist. An den Bildern ändert sich dabei nichts; ihre Dateien ziehen den Weg nach,
        ''' wenn ihre Stichwörter das nächste Mal geschrieben werden (<see cref="GetFormerKeywordPaths"/>).</summary>
        Public Function SetKeywordParent(name As String, parent As String) As Boolean
            Return StoreKeywordParent(name, parent, remember:=True)
        End Function

        ''' <param name="remember">Der Benutzer hängt um: die bisherigen Wege vermerken. Falsch beim Lernen
        ''' aus einer Datei, das nur einreiht, was noch keinen Platz hatte.</param>
        Private Function StoreKeywordParent(name As String, parent As String, remember As Boolean) As Boolean
            Dim child = NormalizeKeyword(name)
            Dim above = NormalizeKeyword(parent)
            If child.Length = 0 Then Return False
            SyncLock _keywordParentsLock
                Dim known = KeywordParents()
                Dim tree As New KeywordTree(known.ToList())
                If tree.WouldCycle(child, above) Then Return False
                ' Die Schreibweise der ersten Zeile bleibt: die Tabelle unterscheidet bei Umlauten
                ' Groß und Klein, der Speicher nicht, und zwei Zeilen für dasselbe Wort wären zwei
                ' widersprüchliche Antworten.
                Dim stored = known.Keys.FirstOrDefault(Function(k) String.Equals(k, child, StringComparison.OrdinalIgnoreCase))
                If stored IsNot Nothing Then child = stored
                Dim former As New List(Of String)()
                Try
                    Using conn = New SqliteConnection(_connectionString)
                        conn.Open()
                        Using tx = conn.BeginTransaction()
                            If remember AndAlso Not String.Equals(tree.ParentOf(child), above, StringComparison.OrdinalIgnoreCase) Then
                                former = StoreFormerPaths(conn, tx, tree, child)
                            End If
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText =
                                    "INSERT INTO KeywordParent(Name,Parent) VALUES($n,$p) " &
                                    "ON CONFLICT(Name) DO UPDATE SET Parent=$p"
                                cmd.Parameters.AddWithValue("$n", child)
                                cmd.Parameters.AddWithValue("$p", above)
                                cmd.ExecuteNonQuery()
                            End Using
                            tx.Commit()
                        End Using
                    End Using
                Catch ex As Exception
                    DiagnosticLogService.LogException("Library.SetKeywordParent", ex)
                    Return False
                End Try
                known(child) = above
                FormerKeywordPaths().UnionWith(former)
                Return True
            End SyncLock
        End Function

        ''' <summary>Die Tabelle KeywordFormerPath im Speicher. Nothing heißt: noch nicht gelesen.
        ''' Unter <see cref="_keywordParentsLock"/>.</summary>
        Private _formerKeywordPaths As HashSet(Of String)

        Private Function FormerKeywordPaths() As HashSet(Of String)
            If _formerKeywordPaths IsNot Nothing Then Return _formerKeywordPaths
            Dim loaded As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Path FROM KeywordFormerPath"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                loaded.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.FormerKeywordPaths", ex)
            End Try
            _formerKeywordPaths = loaded
            Return loaded
        End Function

        ''' <summary>Die Wege ("Tiere|Hunde"), an denen Wörter in dieser Ordnung standen, bevor der
        ''' Benutzer sie umhängte. Nur daran ist in einer Datei zu erkennen, dass ein Pfad der alte
        ''' eigene ist und nicht der eines anderen Programms. Auch der heutige Weg kann darunter sein,
        ''' wenn das Wort zurückgehängt wurde. Eine Kopie.</summary>
        Friend Function GetFormerKeywordPaths() As HashSet(Of String)
            SyncLock _keywordParentsLock
                Return New HashSet(Of String)(FormerKeywordPaths(), StringComparer.OrdinalIgnoreCase)
            End SyncLock
        End Function

        ''' <summary>Vermerkt die Wege, die ein Wort und alles darunter gerade haben. Die oberste Ebene
        ''' zählt nur, wenn das Wort dort wirklich stand: in der Ordnung oder ohne sie an einem Bild. Ein
        ''' ganz neues stand nirgends, und ein gleichlautender Eintrag einer Datei ist dann nicht unserer.</summary>
        Private Shared Function StoreFormerPaths(conn As SqliteConnection, tx As SqliteTransaction, tree As KeywordTree, word As String) As List(Of String)
            Dim paths = tree.DescendantsOf(word).Append(word).Select(Function(w) tree.PathOf(w)).
                Where(Function(p) p.Count > 1 OrElse tree.AllNames().Contains(word, StringComparer.OrdinalIgnoreCase) OrElse IsKeywordInUse(conn, tx, word)).
                Select(Function(p) String.Join("|", p)).
                Where(Function(p) Not KeywordXmpFields.IsInternalPath(p, "|"c)).ToList()
            For Each path In paths
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = "INSERT OR IGNORE INTO KeywordFormerPath(Path) VALUES($p)"
                    cmd.Parameters.AddWithValue("$p", path)
                    cmd.ExecuteNonQuery()
                End Using
            Next
            Return paths
        End Function

        ''' <summary>Steht das Wort an einem Bild des Katalogs? LIKE grenzt nur ein; Platzhalter im Wort
        ''' bringen höchstens Zeilen zu viel.</summary>
        Private Shared Function IsKeywordInUse(conn As SqliteConnection, tx As SqliteTransaction, word As String) As Boolean
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText = "SELECT Tags FROM ImageMeta WHERE Tags LIKE '%'||$n||'%'"
                cmd.Parameters.AddWithValue("$n", word)
                Using reader = cmd.ExecuteReader()
                    While reader.Read()
                        If ParseTags(reader.GetString(0)).Contains(word, StringComparer.OrdinalIgnoreCase) Then Return True
                    End While
                End Using
            End Using
            Return False
        End Function

        ''' <summary>Jedes Wort, das die Ordnung kennt: eingeordnete, übergeordnete und solche, die
        ''' bewusst auf der obersten Ebene stehen. Darunter können Wörter sein, die an keinem Bild
        ''' stehen, etwa eine frisch angelegte Kategorie.</summary>
        Public Function GetKeywordTreeNames() As List(Of String)
            SyncLock _keywordParentsLock
                Dim names As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                For Each pair In KeywordParents()
                    names.Add(pair.Key)
                    If pair.Value.Length > 0 Then names.Add(pair.Value)
                Next
                Return names.ToList()
            End SyncLock
        End Function

        ''' <summary>Nimmt ein Wort aus der Ordnung. Was unter ihm hing, rückt eine Stufe hinauf,
        ''' an die Stelle des entfernten Worts. An den Bildern ändert sich nichts: ein Wort, das
        ''' noch an Bildern steht, bleibt als Stichwort bestehen und steht danach auf der obersten
        ''' Ebene.</summary>
        Public Function RemoveKeywordFromTree(name As String) As Boolean
            Dim word = NormalizeKeyword(name)
            If word.Length = 0 Then Return False
            SyncLock _keywordParentsLock
                Dim known = KeywordParents()
                Dim above = ""
                known.TryGetValue(word, above)
                Dim children = known.Where(Function(pair) String.Equals(pair.Value, word, StringComparison.OrdinalIgnoreCase)).
                                     Select(Function(pair) pair.Key).ToList()
                Dim former As List(Of String)
                Try
                    Using conn = New SqliteConnection(_connectionString)
                        conn.Open()
                        Using tx = conn.BeginTransaction()
                            former = StoreFormerPaths(conn, tx, New KeywordTree(known.ToList()), word)
                            For Each child In children
                                Using cmd = conn.CreateCommand()
                                    cmd.Transaction = tx
                                    cmd.CommandText = "UPDATE KeywordParent SET Parent=$p WHERE Name=$n"
                                    cmd.Parameters.AddWithValue("$p", If(above, ""))
                                    cmd.Parameters.AddWithValue("$n", child)
                                    cmd.ExecuteNonQuery()
                                End Using
                            Next
                            Dim stored = known.Keys.FirstOrDefault(Function(k) String.Equals(k, word, StringComparison.OrdinalIgnoreCase))
                            If stored IsNot Nothing Then
                                Using cmd = conn.CreateCommand()
                                    cmd.Transaction = tx
                                    cmd.CommandText = "DELETE FROM KeywordParent WHERE Name=$n"
                                    cmd.Parameters.AddWithValue("$n", stored)
                                    cmd.ExecuteNonQuery()
                                End Using
                            End If
                            tx.Commit()
                        End Using
                    End Using
                Catch ex As Exception
                    DiagnosticLogService.LogException("Library.RemoveKeywordFromTree", ex)
                    Return False
                End Try
                For Each child In children
                    known(child) = If(above, "")
                Next
                known.Remove(word)
                FormerKeywordPaths().UnionWith(former)
                Return True
            End SyncLock
        End Function

        ''' <summary>Legt einen ganzen Weg fest, von oben nach unten: jede Stufe hängt unter der
        ''' davor. Für den getippten Weg ("Tiere > Hunde"); er gilt als bewusste Angabe und hängt
        ''' ein schon eingeordnetes Wort um. Die oberste Stufe bleibt, wo sie ist.</summary>
        Public Function SetKeywordPath(steps As IEnumerable(Of String)) As Boolean
            Dim path = If(steps, Enumerable.Empty(Of String)()).
                       Select(AddressOf NormalizeKeyword).Where(Function(s) s.Length > 0).ToList()
            Dim changed = False
            For index = 1 To path.Count - 1
                If SetKeywordParent(path(index), path(index - 1)) Then changed = True
            Next
            Return changed
        End Function

        ''' <summary>Lernt die Ordnung aus einem Stichwortpfad einer fremden Datei
        ''' ("Tiere|Hunde"). NUR FÜR WÖRTER, DIE NOCH KEINE ZEILE HABEN: was der Benutzer selbst
        ''' eingeordnet oder auf die oberste Ebene gestellt hat, hängt keine Datei wieder um, und
        ''' nach dem ersten Lesen eines Pfades wird für ihn nichts mehr geschrieben. Auch ein früherer
        ''' Weg aus dieser Ordnung lehrt nichts: der Benutzer hat das Wort dort weggenommen. Ein Text ohne
        ''' Pfad kostet nur die Suche nach dem Trennzeichen. Interne Pfade von darktable zaehlen nicht
        ''' (<see cref="KeywordXmpFields.IsInternalPath"/>).</summary>
        Public Sub LearnKeywordPath(value As String)
            If value Is Nothing OrElse value.IndexOf("|"c) < 0 OrElse KeywordXmpFields.IsInternalPath(value, "|"c) Then Return
            Dim path = value.Split("|"c).Select(AddressOf NormalizeKeyword).Where(Function(s) s.Length > 0).ToList()
            If path.Count < 2 Then Return
            SyncLock _keywordParentsLock
                Dim known = KeywordParents()
                For index = 1 To path.Count - 1
                    If known.ContainsKey(path(index)) Then Continue For
                    If FormerKeywordPaths().Contains(String.Join("|", path.Take(index + 1))) Then Continue For
                    StoreKeywordParent(path(index), path(index - 1), remember:=False)
                Next
            End SyncLock
        End Sub

        ''' <summary>Wie viele Bilder tragen mindestens EINES der Wörter einer Familie? Je Familie
        ''' eine Zahl, in einem Durchgang für alle. Für die Zeile eines übergeordneten Stichworts:
        ''' sie zählt, was unter ihm hängt, mit, und ein Bild mit zwei Wörtern derselben Familie
        ''' zählt einmal. Mit <paramref name="scopePaths"/> nur über diese Dateien, sonst über den
        ''' ganzen Katalog.</summary>
        Public Function GetKeywordFamilyCounts(families As IDictionary(Of String, List(Of String)),
                                               scopePaths As IEnumerable(Of String)) As Dictionary(Of String, Integer)
            Dim result As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
            If families Is Nothing OrElse families.Count = 0 Then Return result
            Dim familiesOfTag As New Dictionary(Of String, List(Of String))(StringComparer.OrdinalIgnoreCase)
            For Each family In families
                result(family.Key) = 0
                For Each tag In If(family.Value, New List(Of String)())
                    Dim list As List(Of String) = Nothing
                    If Not familiesOfTag.TryGetValue(tag, list) Then
                        list = New List(Of String)()
                        familiesOfTag(tag) = list
                    End If
                    list.Add(family.Key)
                Next
            Next
            Dim countRow =
                Sub(tags As IEnumerable(Of String))
                    Dim hit As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                    For Each tag In tags
                        Dim list As List(Of String) = Nothing
                        If familiesOfTag.TryGetValue(tag, list) Then hit.UnionWith(list)
                    Next
                    For Each family In hit
                        result(family) += 1
                    Next
                End Sub
            Try
                If scopePaths IsNot Nothing Then
                    Dim list = scopePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                               Distinct(PathIdentity.Comparer).ToList()
                    For Each meta In GetMetaForPaths(list).Values
                        countRow(If(meta.Tags, New List(Of String)()))
                    Next
                    Return result
                End If
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Tags FROM ImageMeta WHERE Tags<>''"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If Not reader.IsDBNull(0) Then countRow(ParseTags(reader.GetString(0)))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.KeywordFamilyCounts", ex)
            End Try
            Return result
        End Function

        Public Function GetTags(filePath As String) As List(Of String)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Tags FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    If r Is Nothing OrElse TypeOf r Is DBNull OrElse String.IsNullOrWhiteSpace(r.ToString()) Then
                        Return New List(Of String)()
                    End If
                    Return ParseTags(r.ToString())
                End Using
            End Using
        End Function

        Public Function GetAllTags() As List(Of String)
            Dim result As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Tags FROM ImageMeta WHERE Tags<>''"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If reader.IsDBNull(0) Then Continue While
                            For Each tag In ParseTags(reader.GetString(0))
                                result.Add(tag)
                            Next
                        End While
                    End Using
                End Using
            End Using
            Return result.OrderBy(Function(t) t, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Jedes benutzte Stichwort mit der Anzahl Bilder, die es tragen.
        '''
        ''' Gezaehlt wird in der Anwendung und nicht in SQL: die Stichwoerter stehen als eine
        ''' Zeichenkette je Zeile, eine Aufteilung in SQLite waere eine rekursive Abfrage fuer
        ''' dasselbe Ergebnis. Eine Datei zaehlt je Stichwort einmal, auch wenn sie es doppelt
        ''' traegt.</summary>
        Public Function GetTagCounts() As List(Of (Tag As String, Count As Integer))
            Dim counts As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Tags FROM ImageMeta WHERE Tags<>''"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If reader.IsDBNull(0) Then Continue While
                            For Each tag In ParseTags(reader.GetString(0)).Distinct(StringComparer.OrdinalIgnoreCase)
                                Dim before = 0
                                counts.TryGetValue(tag, before)
                                counts(tag) = before + 1
                            Next
                        End While
                    End Using
                End Using
            End Using
            Return counts.OrderBy(Function(p) p.Key, StringComparer.OrdinalIgnoreCase).
                          Select(Function(p) (p.Key, p.Value)).ToList()
        End Function

        ''' <summary>Die Zahlen der drei Filterlisten der Galerie, beschraenkt auf diese Dateien.</summary>
        Public Class FilterCounts
            Public ReadOnly Property Tags As New List(Of (Tag As String, Count As Integer))()
            Public ReadOnly Property AiTags As New List(Of (Canonical As String, Count As Integer))()
            Public ReadOnly Property Places As New List(Of PlaceEntry)()
            ''' <summary>Je Person die Zahl der FOTOS, gezaehlt wie in <see cref="GetPeople"/>.</summary>
            Public ReadOnly Property PersonPhotoCounts As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
        End Class

        ''' <summary>Stichwoerter, KI-Begriffe, Orte und Personen mit ihrer Anzahl, gezaehlt NUR
        ''' ueber diese Dateien.
        '''
        ''' Fuer die Filterlisten der Galerie im Umfang "dieser Ordner". Der Aufrufer kennt die
        ''' Dateien des Ordners, deshalb wird ueber sie gefragt und nicht ueber den Ordnerpfad: das
        ''' geht ueber den Primaerschluessel statt ueber ein LIKE (siehe <see cref="GetMetaForPaths"/>),
        ''' und eine Katalogzeile, deren Datei nicht mehr da ist, zaehlt gar nicht erst mit. Im
        ''' Umfang "ganzer Katalog" zaehlen die Listen weiter jede Zeile.</summary>
        Public Function GetFilterCountsForPaths(paths As IEnumerable(Of String)) As FilterCounts
            Dim result As New FilterCounts()
            Dim list = If(paths, Enumerable.Empty(Of String)()).
                Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                Distinct(PathIdentity.Comparer).
                ToList()
            If list.Count = 0 Then Return result
            Try
                ' Stichwoerter und Orte stehen in der Bildzeile.
                Dim tagCounts As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
                Dim placeCounts As New Dictionary(Of (City As String, Country As String, Code As String), Integer)()
                For Each meta In GetMetaForPaths(list).Values
                    For Each tag In If(meta.Tags, New List(Of String)()).
                                    Where(Function(t) Not String.IsNullOrWhiteSpace(t)).
                                    Distinct(StringComparer.OrdinalIgnoreCase)
                        Dim before = 0
                        tagCounts.TryGetValue(tag, before)
                        tagCounts(tag) = before + 1
                    Next
                    If Not String.IsNullOrEmpty(meta.City) Then
                        Dim key = (meta.City, If(meta.Country, ""), If(meta.CountryCode, ""))
                        Dim before = 0
                        placeCounts.TryGetValue(key, before)
                        placeCounts(key) = before + 1
                    End If
                Next
                For Each pair In tagCounts.OrderBy(Function(p) p.Key, StringComparer.OrdinalIgnoreCase)
                    result.Tags.Add((pair.Key, pair.Value))
                Next
                For Each pair In placeCounts.OrderBy(Function(p) p.Key.City, StringComparer.OrdinalIgnoreCase)
                    result.Places.Add(New PlaceEntry With {
                        .City = pair.Key.City,
                        .Country = pair.Key.Country,
                        .CountryCode = pair.Key.Code,
                        .Count = pair.Value})
                Next

                ' KI-Begriffe und Gesichter haben eigene Tabellen, gefragt in Bloecken ueber den
                ' Primaerschluessel wie in GetMetaForPaths. Die Bloecke sind disjunkt, die Zahlen je
                ' Block lassen sich also einfach addieren.
                Dim aiCounts As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
                Dim filesByPerson As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    For i = 0 To list.Count - 1 Step 500
                        Dim chunk = list.Skip(i).Take(500).ToList()
                        Dim parameterNames As New List(Of String)()
                        For index = 0 To chunk.Count - 1
                            parameterNames.Add("$p" & index)
                        Next
                        Dim inList = String.Join(",", parameterNames)
                        Using cmd = conn.CreateCommand()
                            For index = 0 To chunk.Count - 1
                                cmd.Parameters.AddWithValue(parameterNames(index), PathKey(chunk(index)))
                            Next
                            cmd.CommandText = "SELECT Canonical,COUNT(DISTINCT FilePath) FROM AiImageTag " &
                                              "WHERE FilePath IN (" & inList & ") GROUP BY Canonical"
                            Using reader = cmd.ExecuteReader()
                                While reader.Read()
                                    If reader.IsDBNull(0) Then Continue While
                                    Dim canonical = reader.GetString(0)
                                    Dim before = 0
                                    aiCounts.TryGetValue(canonical, before)
                                    aiCounts(canonical) = before + reader.GetInt32(1)
                                End While
                            End Using
                        End Using
                        Using cmd = conn.CreateCommand()
                            For index = 0 To chunk.Count - 1
                                cmd.Parameters.AddWithValue(parameterNames(index), PathKey(chunk(index)))
                            Next
                            cmd.CommandText = "SELECT DISTINCT PersonId,FilePath FROM Face " &
                                              "WHERE PersonId IS NOT NULL AND FilePath IN (" & inList & ")"
                            Using reader = cmd.ExecuteReader()
                                While reader.Read()
                                    Dim personId = reader.GetString(0)
                                    Dim files As List(Of String) = Nothing
                                    If Not filesByPerson.TryGetValue(personId, files) Then
                                        files = New List(Of String)()
                                        filesByPerson(personId) = files
                                    End If
                                    files.Add(reader.GetString(1))
                                End While
                            End Using
                        End Using
                    Next
                End Using
                For Each pair In aiCounts.OrderBy(Function(p) p.Key, StringComparer.OrdinalIgnoreCase)
                    result.AiTags.Add((pair.Key, pair.Value))
                Next
                For Each pair In filesByPerson
                    result.PersonPhotoCounts(pair.Key) = CountPhotos(pair.Value)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetFilterCountsForPaths", ex)
            End Try
            Return result
        End Function

        ''' <summary>Zu jedem gewünschten Stichwort die Pfade, die es tragen - in EINER Abfrage.
        '''
        ''' Gebraucht dort, wo mehrere Stichwörter EINZELN auseinandergehalten werden müssen und
        ''' <see cref="GetPathsForTags"/> mit seiner Vereinigungsmenge nicht genügt: die Zahl an
        ''' einer zusammengefassten Zeile der Filterliste. Ein Aufruf je Stichwort wäre ein
        ''' Tabellendurchlauf je Stichwort, und die Liste entsteht bei jedem Wechsel der Quelle oder
        ''' des Ordners neu.</summary>
        Public Function GetPathsByTag(tags As IEnumerable(Of String)) As Dictionary(Of String, HashSet(Of String))
            Dim result As New Dictionary(Of String, HashSet(Of String))(StringComparer.OrdinalIgnoreCase)
            For Each tag In If(tags, Enumerable.Empty(Of String)()).
                            Where(Function(t) Not String.IsNullOrWhiteSpace(t)).Select(Function(t) t.Trim())
                If Not result.ContainsKey(tag) Then result(tag) = New HashSet(Of String)(StringComparer.Ordinal)
            Next
            If result.Count = 0 Then Return result
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FilePath,Tags FROM ImageMeta WHERE Tags<>''"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If reader.IsDBNull(0) OrElse reader.IsDBNull(1) Then Continue While
                                Dim path = reader.GetString(0)
                                For Each tag In ParseTags(reader.GetString(1))
                                    Dim paths As HashSet(Of String) = Nothing
                                    If result.TryGetValue(tag, paths) Then paths.Add(path)
                                Next
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Bibliothek.StichwortPfade", ex)
            End Try
            Return result
        End Function

        ''' <summary>Gibt die Katalogpfade mit mindestens einem der gewünschten manuellen
        ''' Stichwörter zurück. Tags liegen bewusst als Liste in einer Spalte; daher wird exakt
        ''' nach dem Einlesen verglichen, statt ein unsicheres SQL-LIKE zu verwenden.</summary>
        Public Function GetPathsForTags(tags As IEnumerable(Of String)) As List(Of String)
            Dim wanted As New HashSet(Of String)(If(tags, Enumerable.Empty(Of String)()).
                                                 Where(Function(t) Not String.IsNullOrWhiteSpace(t)).
                                                 Select(Function(t) t.Trim()), StringComparer.OrdinalIgnoreCase)
            Dim result As New List(Of String)()
            If wanted.Count = 0 Then Return result
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT FilePath,Tags FROM ImageMeta WHERE Tags<>''"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If reader.IsDBNull(0) OrElse reader.IsDBNull(1) Then Continue While
                            If ParseTags(reader.GetString(1)).Any(Function(tag) wanted.Contains(tag)) Then
                                result.Add(reader.GetString(0))
                            End If
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Die Abschriften, die sich im Katalog einzeln leeren lassen.</summary>
        Public Shared ReadOnly ClearableCopyKeys As String() =
            {"Title", "Headline", "Description", "Creator", "Credit", "Copyright", "Place"}

        ''' <summary>Leert Abschriften der Datei im Katalog: "Title", "Headline", "Description",
        ''' "Creator", "Credit", "Copyright" und "Place" (Ort, Land, Kuerzel und Koordinate). Nur der
        ''' Katalog; die Datei bleibt, wie sie ist ("Metadaten vergleichen", Loeschen rechts).
        '''
        ''' Die geleerten Felder merkt sich die Spalte ClearedCopies. Ohne sie holte der naechste
        ''' Abgleich mit der Datei (Betrachter, Katalogindex) den Wert sofort zurueck; SetExifData
        ''' und ExifDataMatches behandeln ein gemerktes Feld deshalb als leer. Aufgehoben wird das
        ''' nur ausdruecklich, mit <see cref="ReleaseClearedCopies"/>.</summary>
        Public Sub ClearCatalogCopies(filePath As String, keys As IEnumerable(Of String))
            If Not IsCatalogWritable(filePath) OrElse keys Is Nothing Then Return
            Dim wanted = keys.Where(Function(k) ClearableCopyKeys.Contains(k, StringComparer.Ordinal)).ToList()
            If wanted.Count = 0 Then Return
            Dim existing As LibraryImageMeta = Nothing
            GetMetaForPaths({filePath}).TryGetValue(filePath, existing)
            Dim cleared = ParseClearedCopies(If(existing?.ClearedCopies, ""))
            cleared.UnionWith(wanted)

            Dim assignments As New List(Of String)()
            For Each key In wanted.Distinct(StringComparer.Ordinal)
                If key = "Place" Then
                    assignments.Add("City='', Country='', CountryCode='', GpsLatitude=NULL, GpsLongitude=NULL")
                Else
                    assignments.Add(key & "=''")
                End If
            Next
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    ' Die Spaltennamen kommen aus der festen Liste oben, nie vom Aufrufer.
                    cmd.CommandText = "UPDATE ImageMeta SET " & String.Join(", ", assignments) & ", ClearedCopies=$c WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    cmd.Parameters.AddWithValue("$c", JoinClearedCopies(cleared))
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        End Sub

        ''' <summary>Hebt das Leeren wieder auf: die genannten Abschriften (Nothing = alle) kommen
        ''' beim naechsten Abgleich wieder aus der Datei. Den Abgleich selbst stoesst der Aufrufer an,
        ''' und zwar mit einem Stempel, der nicht mehr passt; deshalb wird hier der Lesestempel der
        ''' Datei zurueckgesetzt.</summary>
        Public Sub ReleaseClearedCopies(filePath As String, Optional keys As IEnumerable(Of String) = Nothing)
            If Not IsCatalogWritable(filePath) Then Return
            Dim existing As LibraryImageMeta = Nothing
            GetMetaForPaths({filePath}).TryGetValue(filePath, existing)
            If existing Is Nothing OrElse String.IsNullOrEmpty(existing.ClearedCopies) Then Return
            Dim cleared = ParseClearedCopies(existing.ClearedCopies)
            If keys Is Nothing Then cleared.Clear() Else cleared.ExceptWith(keys)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "UPDATE ImageMeta SET ClearedCopies=$c, ScannedSourceModifiedAt='' WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    cmd.Parameters.AddWithValue("$c", JoinClearedCopies(cleared))
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        End Sub

        Friend Shared Function ParseClearedCopies(text As String) As HashSet(Of String)
            Return New HashSet(Of String)(If(text, "").Split(","c, StringSplitOptions.RemoveEmptyEntries Or StringSplitOptions.TrimEntries),
                                          StringComparer.Ordinal)
        End Function

        Private Shared Function JoinClearedCopies(keys As IEnumerable(Of String)) As String
            Return String.Join(",", ClearableCopyKeys.Where(Function(k) keys.Contains(k)))
        End Function

        ''' <summary>Haelt Lesen und Schreiben der Stichwortliste zusammen: vergibt der Anwender ein
        ''' Wort, waehrend ein Hintergrundfaden Woerter aus der Datei uebernimmt, nimmt keiner dem
        ''' anderen etwas weg.</summary>
        Friend ReadOnly KeywordGate As New Object()

        ''' <summary>Vergibt oder entfernt EIN Stichwort als bewusste Aenderung, ausgehend von der Liste im
        ''' Katalog und nicht von einer angezeigten, der inzwischen aus der Datei uebernommene Woerter
        ''' fehlen koennen. Gibt die neue Liste zurueck.</summary>
        ''' <param name="shown">Die angezeigte Liste, fuer ein Bild ohne Stichwoerter im Katalog.</param>
        Friend Function ChangeTag(filePath As String, tag As String, add As Boolean, shown As IEnumerable(Of String)) As List(Of String)
            Return UpdateTags(filePath, True, True,
                Function(former)
                    Dim tags = If(former.Count > 0, former, If(shown, New List(Of String)())).ToList()
                    Dim has = tags.Contains(tag, StringComparer.OrdinalIgnoreCase)
                    If add AndAlso Not has Then tags.Add(tag)
                    If Not add AndAlso has Then tags.RemoveAll(Function(t) String.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
                    Return tags
                End Function, If(add, Nothing, tag))
        End Function

        ''' <param name="deliberate">Der Anwender hat diese Liste bestimmt, auch wenn sie nicht in die
        ''' XMP-Beistelldatei geht: was darin fehlt, holt das Einlesen nicht zurueck. Mit
        ''' <paramref name="syncToXmp"/> gilt das ohnehin.</param>
        Public Sub SetTags(filePath As String, tags As IEnumerable(Of String), Optional syncToXmp As Boolean = False,
                           Optional deliberate As Boolean = False)
            UpdateTags(filePath, syncToXmp, syncToXmp OrElse deliberate, Function(former) tags.ToList(), wholeList:=True)
        End Sub

        ''' <summary>Der gemeinsame Weg jeder Aenderung: <paramref name="change"/> bekommt die Liste im
        ''' Katalog (leer ohne <paramref name="deliberate"/>) und gibt die neue zurueck.</summary>
        ''' <param name="removedTag">Ein Wort, das der Anwender entfernt, auch wenn es im Katalog noch
        ''' nicht stand.</param>
        ''' <param name="wholeList">Die neue Liste gilt ganz: auch was die Begleitdateien daneben noch
        ''' fuehren, faellt weg. Sonst kommen Woerter, die der Katalog dort noch nicht gelesen hat,
        ''' dazu.</param>
        Private Function UpdateTags(filePath As String, syncToXmp As Boolean, deliberate As Boolean,
                                    change As Func(Of List(Of String), List(Of String)),
                                    Optional removedTag As String = Nothing,
                                    Optional wholeList As Boolean = False) As List(Of String)
            Dim former As New List(Of String)()
            filePath = MovedPaths.Current(filePath)
            If Not IsCatalogWritable(filePath) Then Return change(former)
            Using CatalogFileBatch.Reserve(filePath)
                Dim tags As List(Of String)
                Dim anyRemoved = False
                SyncLock KeywordGate
                    ' Welche Woerter der Anwender hier wegnimmt, ist nur vor dem Schreiben noch zu sehen.
                    If deliberate Then former = GetTags(filePath)
                    tags = change(former)
                    StoreTags(filePath, tags)
                    If deliberate Then
                        Dim candidates = former.ToList()
                        If Not String.IsNullOrWhiteSpace(removedTag) Then candidates.Add(removedTag)
                        Dim removed = GetRemovedKeywords(filePath)
                        removed.Note(candidates, tags)
                        SaveRemovedKeywords(filePath, removed)
                        RememberRemovedThisSession(filePath, candidates.Except(tags, StringComparer.OrdinalIgnoreCase))
                        anyRemoved = Not removed.IsEmpty
                    End If
                End SyncLock

                ' Ausserhalb der Sperre: die Begleitdateien koennen auf einer langsamen Freigabe liegen.
                Dim dropped = former.Except(tags, StringComparer.OrdinalIgnoreCase).ToList()
                If Not String.IsNullOrWhiteSpace(removedTag) Then dropped.Add(removedTag)
                CatalogFileBatch.Write(filePath,
                    Sub(path)
                        SyncCatalogToFiles(path, syncToXmp, If(wholeList, CatalogField.Keywords, CatalogField.None), dropped)
                        If syncToXmp Then KeywordFileWriter.Queue(path)
                        If anyRemoved Then KeywordFileWriter.QueueRemovedCheck(path)
                    End Sub)
                Return If(wholeList, tags, GetTags(filePath))
            End Using
        End Function

        Private Sub StoreTags(filePath As String, tags As IEnumerable(Of String))
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "INSERT INTO ImageMeta(FilePath,Tags) VALUES($p,$t) " &
                        "ON CONFLICT(FilePath) DO UPDATE SET Tags=$t"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    cmd.Parameters.AddWithValue("$t", String.Join(",", tags))
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        End Sub

        ''' <summary>Ein Stichwort aus einer fremden Quelle so, wie es in der Tags-Spalte stehen darf.
        ''' Leer heisst: nicht uebernehmen.
        '''
        ''' Zwei Regeln, beide zwingend. HIERARCHIE WIRD ZUM BLATT: Lightroom schreibt
        ''' "Produkt|Projektion", unsere Stichworte sind flach, und der ganze Pfad als ein Wort waere
        ''' unbrauchbar. KOMMA IST UNSER TRENNZEICHEN: SetTags fuegt mit Komma zusammen und ParseTags
        ''' trennt daran, ein Stichwort mit Komma zerfiele beim naechsten Lesen in zwei.
        '''
        ''' EINE Stelle fuer beide Regeln, weil es inzwischen drei Quellen gibt: die XMP-Beistelldatei,
        ''' die eingebetteten IPTC-Stichwoerter und das eingebettete XMP. Je Quelle eine eigene Fassung
        ''' hiesse, dass dasselbe Stichwort je nach Herkunft anders in der Spalte landet - und damit
        ''' beim genauen Vergleich (MatchesTagQuery) einmal trifft und einmal nicht.</summary>
        Public Shared Function NormalizeKeyword(value As String) As String
            Dim text = If(value, "").Trim()
            If text.Length = 0 Then Return ""
            Dim leaf = text.Split("|"c).Last().Trim()
            If leaf.Length = 0 Then Return ""
            ' Das Komma wird zum Leerzeichen, und aus "Studio, Berlin" wuerde damit "Studio  Berlin"
            ' mit zwei davon - deshalb gleich zusammenziehen.
            Return Regex.Replace(leaf.Replace(","c, " "c), "\s{2,}", " ").Trim()
        End Function

        ''' <summary>Vereinigt Stichwoerter AUS DER DATEI UND IHRER BEISTELLDATEI mit denen im Katalog.
        ''' Gibt die neue Liste zurueck, wenn etwas dazugekommen ist, sonst Nothing.
        '''
        ''' VEREINIGEN, NICHT ERSETZEN: beide Seiten koennen unabhaengig voneinander sinnvolle
        ''' Eintraege tragen, und was jemand in FerrumPix selbst vergeben hat, darf ein Scan nie
        ''' wegnehmen. Woerter, die der Anwender entfernt hat und die in der Quelle noch stehen, nimmt
        ''' der Aufrufer vorher heraus (<see cref="RemovedKeywords.Without"/>).
        '''
        ''' SCHREIBARM: ohne Zuwachs wird gar nicht geschrieben. Der Weg laeuft ueber jedes Bild jedes
        ''' Ordnerwechsels und jedes Indexlaufs.
        '''
        ''' NICHT ueber SetTags, sondern direkt in die Datenbank - genau wie ImportFpxmpCatalogData.
        ''' SetTags spiegelt jede Aenderung ueber SyncCatalogToFpxmp in eine .fpxmp und LEGT SIE BEI
        ''' RAW UND PSD AN. Zwei Gruende sprechen dagegen: der Katalogindex geht durch diesen Weg und
        ''' darf neben den Fotos nichts anlegen, und eine so entstandene .fpxmp sperrte anschliessend
        ''' den Nachschub aus der Beistelldatei aus (ihr HasKeywords gilt als bewusste Liste) - in
        ''' Lightroom oder Bridge spaeter ergaenzte Stichwoerter kamen damit nie mehr an.</summary>
        Public Function ImportFileKeywords(filePath As String, keywords As IEnumerable(Of String)) As List(Of String)
            If Not IsCatalogWritable(filePath) Then Return Nothing
            Dim incoming = If(keywords, Enumerable.Empty(Of String)()).
                Select(AddressOf NormalizeKeyword).
                Where(Function(t) t.Length > 0).
                ToList()
            If incoming.Count = 0 Then Return Nothing

            Try
                SyncLock KeywordGate
                    Dim merged = GetTags(filePath)
                    Dim added = False
                    For Each keyword In incoming
                        If merged.Any(Function(t) String.Equals(t, keyword, StringComparison.OrdinalIgnoreCase)) Then Continue For
                        merged.Add(keyword)
                        added = True
                    Next
                    If Not added OrElse FileOrigin.IsStale(filePath) Then Return Nothing

                    Using conn = New SqliteConnection(_connectionString)
                        conn.Open()
                        Using tx = conn.BeginTransaction(), cmd = conn.CreateCommand()
                            If FileOrigin.Blocks(filePath) Then Return Nothing
                            cmd.Transaction = tx
                            cmd.CommandText =
                                "INSERT INTO ImageMeta(FilePath,Tags) VALUES($p,$t) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET Tags=$t"
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            cmd.Parameters.AddWithValue("$t", String.Join(",", merged))
                            cmd.ExecuteNonQuery()
                            tx.Commit()
                        End Using
                    End Using
                    Return merged
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ImportFileKeywords", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Importiert den Katalogblock einer vorhandenen .fpxmp exakt in SQLite. Die
        ''' Sidecar ist fuer RAW/PSD die portable Quelle; fehlende Felder alter Zwischenversionen
        ''' lassen den jeweiligen Katalogwert unangetastet. Es wird absichtlich direkt geschrieben,
        ''' damit der Import nicht dieselbe Sidecar erneut speichert und ihren Frische-Stempel bewegt.</summary>
        Public Function ImportFpxmpCatalogData(filePath As String) As RawSidecarService.RawSidecarCatalogData
            Using recording = FileOrigin.RecordingFromNow(filePath), reserved = CatalogFileBatch.Reserve(filePath)
                If Not IsCatalogWritable(filePath) OrElse Not RawSidecarService.IsReadOnlyFormat(filePath) Then Return Nothing
                Dim data = RawSidecarService.TryReadCatalog(filePath)
                If data Is Nothing Then Return Nothing

                Try
                    Dim currentRating = GetRating(filePath)
                    Dim currentFavorite = GetFavorite(filePath)
                    Dim currentColorLabel = GetColorLabel(filePath)
                    Dim currentTags = GetTags(filePath)
                    Dim currentPick = GetPickState(filePath)
                    Dim rating = If(data.Rating, currentRating)
                    Dim favorite = If(data.IsFavorite, currentFavorite)
                    Dim colorLabel = If(data.ColorLabel Is Nothing, currentColorLabel, data.ColorLabel)
                    Dim tags = If(data.HasKeywords, data.Keywords, currentTags)
                    Dim pick = If(data.PickState, currentPick)
                    Dim tagsMatch = currentTags.Count = tags.Count AndAlso
                                    currentTags.All(Function(value) tags.Any(Function(other) String.Equals(value, other, StringComparison.OrdinalIgnoreCase)))
                    If currentRating = rating AndAlso currentFavorite = favorite AndAlso currentPick = pick AndAlso
                       String.Equals(currentColorLabel, colorLabel, StringComparison.OrdinalIgnoreCase) AndAlso tagsMatch Then
                        Return data
                    End If
                    ' DIE ZEIT DER AENDERUNG kommt mit: was sich durch die .fpxmp aendert, hat ein anderer
                    ' Katalog (oder ein anderer Rechner) zur Schreibzeit der Datei gesetzt. Sie steht in
                    ' den *ChangedAt-Spalten wie eine eigene Aenderung, damit eine aeltere fremde Aenderung
                    ' in der XMP-Beistelldatei den Wert nicht ueberschreibt (LibraryServiceXmpMarks.vb,
                    ' ForeignIsNewer). Ein unveraenderter Wert behaelt seine Zeit.
                    Dim changedAt = File.GetLastWriteTimeUtc(RawSidecarService.SidecarPathFor(filePath)).ToString("o", CultureInfo.InvariantCulture)
                    If FileOrigin.IsStale(filePath) Then Return Nothing
                    Dim newRating = Math.Max(0, Math.Min(5, rating))
                    Dim newLabel = If(colorLabel, "")
                    Dim newPick = NormalizePickState(pick)
                    Using conn = New SqliteConnection(_connectionString)
                        conn.Open()
                        Using tx = conn.BeginTransaction(), cmd = conn.CreateCommand()
                            If FileOrigin.Blocks(filePath) Then Return Nothing
                            cmd.Transaction = tx
                            cmd.CommandText =
                                "INSERT INTO ImageMeta(FilePath,Rating,IsFavorite,ColorLabel,Tags,PickState,RatingChangedAt,ColorLabelChangedAt,PickStateChangedAt) " &
                                "VALUES($p,$r,$f,$c,$t,$s,$ra,$la,$pa) " &
                                "ON CONFLICT(FilePath) DO UPDATE SET Rating=$r,IsFavorite=$f,ColorLabel=$c,Tags=$t,PickState=$s," &
                                "RatingChangedAt=CASE WHEN IFNULL(ImageMeta.Rating,0)=$r THEN ImageMeta.RatingChangedAt ELSE $at END," &
                                "ColorLabelChangedAt=CASE WHEN lower(IFNULL(ImageMeta.ColorLabel,''))=lower($c) THEN ImageMeta.ColorLabelChangedAt ELSE $at END," &
                                "PickStateChangedAt=CASE WHEN IFNULL(ImageMeta.PickState,0)=$s THEN ImageMeta.PickStateChangedAt ELSE $at END"
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            cmd.Parameters.AddWithValue("$r", newRating)
                            cmd.Parameters.AddWithValue("$f", If(favorite, 1, 0))
                            cmd.Parameters.AddWithValue("$c", newLabel)
                            cmd.Parameters.AddWithValue("$t", String.Join(",", If(tags, New List(Of String)())))
                            cmd.Parameters.AddWithValue("$s", newPick)
                            cmd.Parameters.AddWithValue("$at", changedAt)
                            ' Eine neue Zeile: die Zeit nur bei einem Wert, leer bleibt ohne Zeit.
                            cmd.Parameters.AddWithValue("$ra", If(newRating <> 0, CObj(changedAt), DBNull.Value))
                            cmd.Parameters.AddWithValue("$la", If(newLabel.Length > 0, CObj(changedAt), DBNull.Value))
                            cmd.Parameters.AddWithValue("$pa", If(newPick <> 0, CObj(changedAt), DBNull.Value))
                            cmd.ExecuteNonQuery()
                            tx.Commit()
                        End Using
                    End Using
                    Return data
                Catch ex As Exception
                    DiagnosticLogService.LogException("Library.ImportFpxmpCatalogData", ex)
                    Return Nothing
                End Try
            End Using
        End Function

        ''' <summary>Eine Katalogaenderung liess sich nicht in die Begleitdatei schreiben (.fpxmp einer
        ''' RAW oder PSD, XMP-Beistelldatei), weil die vorhandene Datei nicht lesbar war oder das Schreiben
        ''' scheiterte. Der Wert steht dann dort nicht. Kann von einem Hintergrundfaden kommen.</summary>
        Public Shared Event CatalogSidecarNotWritten As EventHandler(Of String)

        ''' <summary>Meldet eine XMP-Beistelldatei, die eine Angabe des Anwenders nicht aufgenommen hat.</summary>
        Friend Sub ReportXmpSidecarNotWritten(filePath As String)
            DiagnosticLogService.LogAlways("Library.SyncCatalogToXmpSidecar", "XMP-Beistelldatei nicht geschrieben (unlesbar oder Schreibfehler): " & filePath)
            RaiseEvent CatalogSidecarNotWritten(Me, filePath)
        End Sub

        ''' <summary>Meldet ein gescheitertes Schreiben der XMP-Beistelldatei, sofern es ueberhaupt etwas zu
        ''' schreiben gab: ein Serverbild hat keine, und ohne Datei und ohne Erlaubnis zum Anlegen ist
        ''' nichts misslungen.</summary>
        Private Sub ReportXmpSidecarRefused(filePath As String, createIfMissing As Boolean)
            If IsServerPseudoPath(filePath) Then Return
            If Not createIfMissing AndAlso String.IsNullOrEmpty(XmpSidecarService.FindSidecar(filePath)) Then Return
            ReportXmpSidecarNotWritten(filePath)
        End Sub

        ''' <summary>Jede bewusste lokale Katalogaenderung an RAW/PSD wird ohne Einstellungs-Gate in
        ''' die primaere .fpxmp gespiegelt. Ein vorhandenes Entwicklungsrezept bleibt dabei erhalten;
        ''' eine vorhandene, aber nicht lesbare Datei wird nicht angefasst (siehe
        ''' RawSidecarService.TryWriteCatalog), und das wird gemeldet statt verschluckt.</summary>
        ''' <param name="changed">Was der Anwender eben gesetzt oder geleert hat, wie bei
        ''' <see cref="GetSidecarCatalogDataForWrite"/>.</param>
        Private Sub SyncCatalogToFpxmp(filePath As String, Optional changed As CatalogField = CatalogField.None,
                                       Optional favoriteChanged As Boolean = False,
                                       Optional removedKeywords As IEnumerable(Of String) = Nothing)
            If String.IsNullOrWhiteSpace(filePath) OrElse Not RawSidecarService.IsReadOnlyFormat(filePath) Then Return
            Dim written = False
            Try
                written = RawSidecarService.TryWriteCatalogFromLibrary(filePath, Me, changed, favoriteChanged, removedKeywords)
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.SyncCatalogToFpxmp", ex)
            End Try
            If written Then Return
            DiagnosticLogService.LogException("Library.SyncCatalogToFpxmp",
                New IOException("Katalogaenderung nicht in die Begleitdatei geschrieben (unlesbar oder Schreibfehler): " &
                                RawSidecarService.SidecarPathFor(filePath)))
            RaiseEvent CatalogSidecarNotWritten(Me, filePath)
        End Sub

        ''' <summary>Schreibt eine Angabe neben ihre Bilder (<see cref="CatalogFileBatch"/>) und reiht die
        ''' Bilddateien ein.</summary>
        ''' <param name="isCleared">Der Anwender hat die Angabe weggenommen
        ''' (<see cref="KeywordFileWriter.QueueRemovedMarksCheck"/>).</param>
        Private Sub WriteMarkFiles(filePaths As IEnumerable(Of String), syncToXmp As Boolean, field As CatalogField, isCleared As Boolean)
            For Each filePath In filePaths
                CatalogFileBatch.Write(filePath,
                    Sub(path)
                        SyncCatalogToFiles(path, syncToXmp, field)
                        If syncToXmp Then CatalogMarkFileWriter.Queue(path, field)
                        If isCleared Then KeywordFileWriter.QueueRemovedMarksCheck({path})
                    End Sub)
            Next
        End Sub

        ''' <summary>Eine bewusste Aenderung in die Begleitdateien: die .fpxmp und, mit
        ''' <paramref name="syncToXmp"/> und eingeschaltetem Abgleich, die XMP-Beistelldatei. Was der Katalog
        ''' darin noch nicht gelesen hat, kommt vor dem ersten Schreiben herein (LibraryServiceUnreadMarks.vb).</summary>
        Private Sub SyncCatalogToFiles(filePath As String, syncToXmp As Boolean, changed As CatalogField,
                                       Optional removedKeywords As IEnumerable(Of String) = Nothing)
            Dim writesXmp = syncToXmp AndAlso AppSettingsService.Load().SyncCatalogToXmp
            Dim left = If(writesXmp, AdoptBeforeOwnXmpWrite(filePath, changed, removedKeywords), CatalogField.None)
            SyncCatalogToFpxmp(filePath, changed, removedKeywords:=removedKeywords)
            If writesXmp Then SyncCatalogToXmpSidecar(filePath, removedKeywords, changed, left)
        End Sub

        ''' <summary>Schreibt den aktuellen Katalog (Rating/Farb-Label/Stichworte) dieser Datei zusätzlich
        ''' in ein Adobe-XMP-Sidecar - nur wenn die Einstellung <c>SyncCatalogToXmp</c> an ist. Legt nur
        ''' bei <c>CreateXmpSidecarIfMissing</c> eine neue Datei an. .fpxmp bleibt die primäre Quelle.
        ''' Wird ausschließlich aus BEWUSSTEN Katalog-Änderungen aufgerufen (nicht aus Kopier-/Importwegen),
        ''' damit XMP nicht als Nebenwirkung entsteht.</summary>
        ''' <param name="removedKeywords">Eben entfernte Stichwoerter: sie gehen auch aus den Feldern
        ''' anderer Programme, sonst laese der naechste Lauf sie von dort wieder ein.</param>
        ''' <param name="changed">Etikett oder Markierung, wenn der Anwender sie eben gesetzt oder entfernt
        ''' hat.</param>
        ''' <param name="left">Die Angaben, die in der Beistelldatei stehen bleiben
        ''' (<see cref="AdoptBeforeOwnXmpWrite"/>, das vorher laeuft).</param>
        Private Sub SyncCatalogToXmpSidecar(filePath As String, removedKeywords As IEnumerable(Of String),
                                            changed As CatalogField, left As CatalogField)
            If String.IsNullOrWhiteSpace(filePath) Then Return
            ' Die XMP-Beistelldatei gehoert der Datei und traegt die Angaben der Standardvariante.
            ' Die einer zusaetzlichen Variante stehen allein in der .fpxmp.
            If VariantKey.IsVariant(filePath) Then Return
            Try
                Dim settings = AppSettingsService.Load()
                If Not settings.SyncCatalogToXmp Then Return
                Dim leaves = Function(field As CatalogField) (left And field) <> 0
                Dim labelWord = If(leaves(CatalogField.ColorLabel), "", XmpSidecarService.LabelToXmpWord(GetColorLabel(filePath)))
                ' dc:subject wird ganz neu aufgebaut; mit "KI-Stichwörter in XMP schreiben" gehören
                ' die KI-Wörter dazu, sonst nähme jede Bewertung sie aus der Datei. Welche davon nur
                ' KI-Wörter sind, kommt nach dem Schreiben in die Merkliste (NoteAiXmpWords); ohne
                ' den Schalter ist sie leer, weil dc:subject dann keine KI-Wörter mehr trägt.
                Dim aiOnly As New List(Of String)()
                Dim own = GetTags(filePath)
                Dim keywords = GetXmpSubjectKeywords(filePath, own, settings.WriteAiTagsToXmp, aiOnly)
                Dim removed = RemovedFromSidecar(filePath, changed)
                If ExifService.WriteXmpCatalogSidecar(filePath, If(leaves(CatalogField.Rating), CType(Nothing, Integer?), GetRating(filePath)), labelWord, keywords,
                                                      settings.CreateXmpSidecarIfMissing,
                                                      If(leaves(CatalogField.PickState), CType(Nothing, Integer?), GetPickState(filePath)), removedKeywords,
                                                      If(leaves(CatalogField.ColorLabel), XmpLabelScope.None,
                                                         XmpLabelScopeOf(filePath, XmpSidecarService.FindSidecar(filePath),
                                                                         labelChanged:=(changed And CatalogField.ColorLabel) <> 0)),
                                                      ownKeywords:=own) Then
                    NoteAiXmpWords(filePath, aiOnly)
                    NoteSidecarWritten(filePath, CatalogField.All And Not left, removed)
                Else
                    ReportXmpSidecarRefused(filePath, settings.CreateXmpSidecarIfMissing)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.SyncCatalogToXmpSidecar", ex)
            End Try
        End Sub

        ''' <summary>Wird nach JEDEM frischen Auslesen von Metadaten aus einer Datei aufgerufen (Viewer/
        ''' Editor-Bildwechsel, Gallery-Scan, Suchauswertung) - vergleicht das Ergebnis mit dem aktuell
        ''' gecachten Katalog-Eintrag und schreibt nur bei tatsächlicher Abweichung (oder fehlendem
        ''' Eintrag). Verhindert zwei Probleme: unnötige SQLite-Writes bei jedem Bildwechsel auf ein
        ''' bereits bekanntes, unverändertes Bild, und - wichtiger - dass ein Aufrufer versehentlich
        ''' bereits korrekte Has*Metadata-Flags/Zusammenfassungen mit Default-Werten überschreibt, weil
        ''' er SetExifData ohne diese optionalen Parameter aufruft.
        '''
        ''' WER DEN STEMPEL SCHREIBT, UEBERNIMMT AUCH DIE ANGABEN DER DATEI: vor dem Schreiben laufen
        ''' Bewertung, Etikett, Markierung und Stichwoerter aus Begleitdateien und Datei nach der Regel
        ''' des Katalogs in die Zeile (<see cref="FileCatalogImportService"/>). Ohne das galt eine
        ''' Datei, die zuerst im Betrachter oder Editor lag, als frisch, und die Galerie, die nur eine
        ''' veraltete Zeile neu liest, uebernahm ihre Sterne nie. Vor SetExifData, weil die Uebernahme
        ''' bei RAW und PSD eine .fpxmp anlegen kann und deren Vorhandensein im Stempel steht.</summary>
        ''' <param name="importFileCatalogData">False nur fuer Aufrufer, die dieselbe Uebernahme selbst
        ''' gerade erledigt haben (Ordnerlauf der Galerie, Katalogindex).</param>
        ''' <param name="importForeignSidecarData">Nur der Betrachter: dazu Rezept, Titel, Ort und
        ''' Gesichtsregionen aus fremden Quellen wie im Ordnerlauf der Galerie
        ''' (<see cref="FileCatalogImportService.ImportForeignSidecarData"/>). Das legt eine .fpxmp an
        ''' und laeuft nur, wenn die Zeile ohnehin neu geschrieben wird. Der Editor bleibt aussen vor:
        ''' er haelt sein Rezept schon offen, und sein naechstes Speichern ersetzte die Uebernahme.</param>
        Public Sub SyncExifData(filePath As String, exif As ExifSearchFields, summary As ExifCatalogSummary,
                                Optional importFileCatalogData As Boolean = True,
                                Optional importForeignSidecarData As Boolean = False)
            If String.IsNullOrWhiteSpace(filePath) OrElse exif Is Nothing OrElse summary Is Nothing Then Return
            ' Der Stempel traegt die Lesefassung des Formats dieser Datei (ExifService.ReaderVersions);
            ' die Zusammenfassung kennt nur den allgemeinen Teil.
            If String.Equals(summary.SummaryFormat, ExifService.CurrentSummaryFormat, StringComparison.Ordinal) Then
                summary.SummaryFormat = ExifService.CurrentSummaryFormatFor(filePath)
            End If

            Dim currentModifiedAt = ""
            Try
                Dim fi = New FileInfo(filePath)
                If fi.Exists Then currentModifiedAt = fi.LastWriteTime.ToString("o")
                If exif.Origin IsNot Nothing AndAlso exif.Origin.HasChanged(fi) Then Return
            Catch
            End Try

            Dim currentSidecarAt = SidecarStamp(filePath)

            ' Die Zeiten als Zeitpunkte (FileTimeStamp): unter einer anderen Zeitzone geschrieben,
            ' ist die Zeile trotzdem frisch und wird nicht neu geschrieben.
            Dim existing = GetMetaForPaths({filePath}).Values.FirstOrDefault()
            If existing IsNot Nothing AndAlso
               FileTimeStamp.SameText(existing.ScannedSourceModifiedAt, currentModifiedAt) AndAlso
               FileTimeStamp.SameText(existing.ScannedSidecarModifiedAt, currentSidecarAt) AndAlso
               ExifDataMatches(existing, exif, summary) Then
                Return
            End If

            ' Die fremde Entwicklung zuerst: die Uebernahme unten legt zwar keine .fpxmp an, Titel und
            ' Ort aus dem Katalog des Referenzprogramms aber schon, und danach waere kein Platz mehr
            ' fuer das Rezept. Kamen Titel und Co. dazu, gehen sie gleich mit in die Zeile.
            If importForeignSidecarData AndAlso FileCatalogImportService.ImportForeignSidecarData(filePath) Then
                exif.Description = ImageDescriptionService.Read(filePath)
            End If
            If importFileCatalogData Then
                Using FileOrigin.Recording(exif.Origin)
                    FileCatalogImportService.Import(filePath, exif.EmbeddedRating, exif.EmbeddedColorLabel,
                                                    exif.EmbeddedPickState, exif.EmbeddedKeywords, forCatalogIndex:=False)
                End Using
            End If
            SetExifData(filePath, exif, summary)
        End Sub

        Private Shared Function ExifDataMatches(existing As LibraryImageMeta, exif As ExifSearchFields, summary As ExifCatalogSummary) As Boolean
            Return existing.HasExifMetadata = summary.HasExifMetadata AndAlso
                   existing.HasIptcMetadata = summary.HasIptcMetadata AndAlso
                   existing.HasXmpMetadata = summary.HasXmpMetadata AndAlso
                   existing.HasIccProfile = summary.HasIccProfile AndAlso
                   String.Equals(existing.ExifSummary, If(summary.ExifSummary, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.IptcSummary, If(summary.IptcSummary, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.XmpSummary, If(summary.XmpSummary, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.IccSummary, If(summary.IccSummary, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.SummaryFormat, If(summary.SummaryFormat, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.DateTaken, If(exif.DateTaken, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.DateTakenOffset, If(exif.DateTakenOffset, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.DateModifiedExif, If(exif.DateModifiedExif, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.Camera, If(exif.Camera, ""), StringComparison.Ordinal) AndAlso
                   String.Equals(existing.Lens, If(exif.Lens, ""), StringComparison.Ordinal) AndAlso
                   existing.CaptureMode = exif.CaptureMode AndAlso
                   existing.MotionKind = exif.MotionKind AndAlso
                   String.Equals(existing.MotionId, If(exif.MotionId, ""), StringComparison.Ordinal) AndAlso
                   NullableEquals(existing.Aperture, exif.Aperture) AndAlso
                   NullableEquals(existing.FocalLengthMm, exif.FocalLengthMm) AndAlso
                   NullableEquals(existing.Iso, exif.Iso) AndAlso
                   String.Equals(existing.ShutterSpeed, If(exif.ShutterSpeed, ""), StringComparison.Ordinal) AndAlso
                   PlaceMatches(existing, exif) AndAlso
                   NullableEquals(existing.ImageWidth, exif.ImageWidth) AndAlso
                   NullableEquals(existing.ImageHeight, exif.ImageHeight) AndAlso
                   DescriptionMatches(existing, exif.Description) AndAlso
                   CopyrightMatches(existing, exif)
        End Function

        Private Shared Function DescriptionMatches(existing As LibraryImageMeta, description As ImageDescription) As Boolean
            Dim value = If(description, New ImageDescription())
            Dim cleared = ParseClearedCopies(existing.ClearedCopies)
            Return CopyMatches(existing.Title, value.Title, cleared, "Title") AndAlso
                   CopyMatches(existing.Headline, value.Headline, cleared, "Headline") AndAlso
                   CopyMatches(existing.Description, value.Description, cleared, "Description") AndAlso
                   CopyMatches(existing.Creator, value.Creator, cleared, "Creator") AndAlso
                   CopyMatches(existing.Credit, value.Credit, cleared, "Credit")
        End Function

        Private Shared Function PlaceMatches(existing As LibraryImageMeta, exif As ExifSearchFields) As Boolean
            If ParseClearedCopies(existing.ClearedCopies).Contains("Place") Then
                Return Not existing.GpsLatitude.HasValue AndAlso Not existing.GpsLongitude.HasValue
            End If
            Return NullableEquals(existing.GpsLatitude, exif.GpsLatitude) AndAlso
                   NullableEquals(existing.GpsLongitude, exif.GpsLongitude)
        End Function

        Private Shared Function CopyrightMatches(existing As LibraryImageMeta, exif As ExifSearchFields) As Boolean
            Return CopyMatches(existing.Copyright, exif.Copyright, ParseClearedCopies(existing.ClearedCopies), "Copyright")
        End Function

        ''' <summary>Eine im Katalog geleerte Abschrift stimmt, solange sie leer ist - gleich, was
        ''' die Datei fuehrt.</summary>
        Private Shared Function CopyMatches(catalogValue As String, fileValue As String, cleared As HashSet(Of String), key As String) As Boolean
            Dim expected = If(cleared.Contains(key), "", If(fileValue, ""))
            Return String.Equals(If(catalogValue, ""), expected, StringComparison.Ordinal)
        End Function

        ''' <summary>Zuweisung im Upsert von SetExifData, die eine geleerte Abschrift (ClearedCopies)
        ''' stehen laesst. Spalte und Schluessel kommen nur aus festen Texten im Aufrufer.</summary>
        Private Shared Function MaskedAssignment(column As String, key As String, emptyValue As String) As String
            Return $"{column}=CASE WHEN instr(',' || IFNULL(ImageMeta.ClearedCopies,'') || ',', ',{key},') > 0 " &
                   $"THEN {emptyValue} ELSE excluded.{column} END"
        End Function

        ''' <summary>Zustand der Begleitdateien als eine Zeichenkette: Änderungsdatum der XMP-Beistelldatei
        ''' plus ein Merker, ob daneben schon ein eigenes Rezept (.fpxmp) liegt.
        '''
        ''' Änderungszeit und Vorhandensein der .fpxmp gehören dazu, damit sowohl externe Änderungen
        ''' an Rezept/Katalogblock als auch das LÖSCHEN bemerkt werden. Ohne diesen Teil ändert sich
        ''' weder die Bilddatei noch eine XMP; der Hintergrundscan würde die Datei überspringen.
        '''
        ''' EINE Quelle für Schreiben (SetExifData) und Prüfen (SyncExifData, GalleryViewModel) - zwei
        ''' Fassungen davon liefen garantiert auseinander und der Schnappschuss wäre nie mehr frisch.</summary>
        Public Shared Function SidecarStamp(filePath As String) As String
            Try
                Dim sidecar = XmpSidecarService.FindSidecar(filePath)
                Dim xmpStamp = If(String.IsNullOrEmpty(sidecar), "", File.GetLastWriteTime(sidecar).ToString("o"))
                Dim fpxmpPath = RawSidecarService.SidecarPathFor(filePath)
                Dim fpxmpStamp = If(File.Exists(fpxmpPath), File.GetLastWriteTime(fpxmpPath).ToString("o"), "")
                ' Die .pp3 nur mit eingeschalteter Einstellung, und nur als Anhang: ohne sie bleibt der
                ' Stempel Zeichen fuer Zeichen derselbe wie vorher, kein Bestand wird neu eingelesen.
                Dim pp3Stamp = Pp3SidecarService.StampFor(filePath)
                ' Die .rrdata ebenso nur mit eingeschalteter Einstellung, nur als Anhang, und nur,
                ' wenn eine daliegt.
                Dim rrdataStamp = RrdataSidecarService.StampFor(filePath)
                Return ComposeSidecarStamp(xmpStamp, fpxmpStamp, pp3Stamp, rrdataStamp)
            Catch
                Return ""
            End Try
        End Function

        ''' <summary>Setzt die Anteile des Frische-Stempels zusammen. EINE Stelle fuer
        ''' <see cref="SidecarStamp"/> und <see cref="FolderSidecarStamps.StampFor"/>, die
        ''' zeichengleich sein muessen.</summary>
        Public Shared Function ComposeSidecarStamp(xmpStamp As String, fpxmpStamp As String, pp3Stamp As String, rrdataStamp As String) As String
            If String.IsNullOrEmpty(xmpStamp) AndAlso String.IsNullOrEmpty(fpxmpStamp) AndAlso
               String.IsNullOrEmpty(pp3Stamp) AndAlso String.IsNullOrEmpty(rrdataStamp) Then Return ""
            Return If(xmpStamp, "") & If(String.IsNullOrEmpty(fpxmpStamp), "|-", "|fpxmp:" & fpxmpStamp) &
                   If(String.IsNullOrEmpty(pp3Stamp), "", "|pp3:" & pp3Stamp) &
                   If(String.IsNullOrEmpty(rrdataStamp), "", "|rr:" & rrdataStamp)
        End Function

        Private Shared Function NullableEquals(Of T As Structure)(a As T?, b As T?) As Boolean
            If Not a.HasValue AndAlso Not b.HasValue Then Return True
            If a.HasValue <> b.HasValue Then Return False
            Return a.Value.Equals(b.Value)
        End Function

        ''' <summary>Speichert die durchsuchbaren EXIF-Felder für eine Datei, ohne Favorit/Bewertung/
        ''' Stichworte anzutasten (partielles Upsert wie bei SetFavorite/SetRating/SetTags). Liest
        ''' zusätzlich Dateisystem-Erstellungsdatum und -Änderungsdatum der Datei und schreibt Letzteres
        ''' als ScannedSourceModifiedAt-Snapshot mit - das ist der Invalidierungs-Schlüssel, der beim
        ''' nächsten Ordner-Scan entscheidet, ob diese EXIF-Daten noch aktuell sind.</summary>
        Public Sub SetExifData(filePath As String, exif As ExifSearchFields, summary As ExifCatalogSummary)
            If exif Is Nothing OrElse summary Is Nothing Then Return
            ' Der Papierkorb bleibt draussen - dieselbe Regel wie in jedem anderen Schreibweg,
            ' siehe IsCatalogWritable.
            If Not IsCatalogWritable(filePath) Then Return

            Dim fileCreatedAt = ""
            Dim scannedSourceModifiedAt = ""
            Try
                Dim fi = New FileInfo(filePath)
                If fi.Exists Then
                    fileCreatedAt = fi.CreationTime.ToString("o")
                    scannedSourceModifiedAt = fi.LastWriteTime.ToString("o")
                End If
                ' Die Zeile traegt die Zeit von JETZT: liegt hier inzwischen eine andere Datei, gaelte sie mit den
                ' Angaben der alten als frisch.
                If exif.Origin IsNot Nothing AndAlso exif.Origin.HasChanged(fi) Then Return
            Catch
            End Try

            Dim scannedSidecarModifiedAt = SidecarStamp(filePath)

            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                ' Die Schreibsperre holt erst das Einfuegen: mehrere Leser zugleich warten sonst auch auf das
                ' Vorbereiten der anderen. Es muss die ERSTE Anweisung bleiben, nach einem Lesen waere das
                ' Hochstufen der Sperre nicht mehr sicher.
                Using tx = conn.BeginTransaction(deferred:=True), cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText =
                        "INSERT INTO ImageMeta(FilePath,DateTaken,DateModifiedExif,Camera,Lens,Aperture,FocalLengthMm,Iso,ShutterSpeed,GpsLatitude,GpsLongitude,ImageWidth,ImageHeight,FileCreatedAt,HasExifMetadata,HasIptcMetadata,HasXmpMetadata,ScannedSourceModifiedAt,ScannedSidecarModifiedAt,ExifSummary,IptcSummary,XmpSummary,IccSummary,SummaryFormat,HasIccProfile,City,Country,CountryCode,CaptureMode,Title,Headline,Description,Creator,Credit,Copyright,DateTakenOffset,MotionKind,MotionId) " &
                        "VALUES($p,$dateTaken,$dateModifiedExif,$camera,$lens,$aperture,$focalLength,$iso,$shutterSpeed,$gpsLat,$gpsLon,$width,$height,$fileCreatedAt,$hasExifMetadata,$hasIptcMetadata,$hasXmpMetadata,$scannedSourceModifiedAt,$scannedSidecarModifiedAt,$exifSummary,$iptcSummary,$xmpSummary,$iccSummary,$summaryFormat,$hasIccProfile,$city,$country,$countryCode,$captureMode,$title,$headline,$description,$creator,$credit,$copyright,$dateTakenOffset,$motionKind,$motionId) " &
                        "ON CONFLICT(FilePath) DO UPDATE SET " &
                        "DateTaken=excluded.DateTaken, DateTakenOffset=excluded.DateTakenOffset, DateModifiedExif=excluded.DateModifiedExif, Camera=excluded.Camera, Lens=excluded.Lens, " &
                        "Aperture=excluded.Aperture, FocalLengthMm=excluded.FocalLengthMm, Iso=excluded.Iso, " &
                        "ShutterSpeed=excluded.ShutterSpeed, " &
                        MaskedAssignment("GpsLatitude", "Place", "NULL") & ", " & MaskedAssignment("GpsLongitude", "Place", "NULL") & ", " &
                        "ImageWidth=excluded.ImageWidth, ImageHeight=excluded.ImageHeight, " &
                        "FileCreatedAt=excluded.FileCreatedAt, HasExifMetadata=excluded.HasExifMetadata, " &
                        "HasIptcMetadata=excluded.HasIptcMetadata, HasXmpMetadata=excluded.HasXmpMetadata, " &
                        "ScannedSourceModifiedAt=excluded.ScannedSourceModifiedAt, " &
                        "ScannedSidecarModifiedAt=excluded.ScannedSidecarModifiedAt, " &
                        "ExifSummary=excluded.ExifSummary, IptcSummary=excluded.IptcSummary, XmpSummary=excluded.XmpSummary, " &
                        "IccSummary=excluded.IccSummary, SummaryFormat=excluded.SummaryFormat, " &
                        "HasIccProfile=excluded.HasIccProfile, CaptureMode=excluded.CaptureMode, " &
                        "MotionKind=excluded.MotionKind, MotionId=excluded.MotionId, " &
                        MaskedAssignment("City", "Place", "''") & ", " & MaskedAssignment("Country", "Place", "''") & ", " &
                        MaskedAssignment("CountryCode", "Place", "''") & ", " &
                        MaskedAssignment("Title", "Title", "''") & ", " & MaskedAssignment("Headline", "Headline", "''") & ", " &
                        MaskedAssignment("Description", "Description", "''") & ", " & MaskedAssignment("Creator", "Creator", "''") & ", " &
                        MaskedAssignment("Credit", "Credit", "''") & ", " & MaskedAssignment("Copyright", "Copyright", "''")
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim description = If(exif.Description, New ImageDescription())
                    cmd.Parameters.AddWithValue("$title", description.Title)
                    cmd.Parameters.AddWithValue("$headline", description.Headline)
                    cmd.Parameters.AddWithValue("$description", description.Description)
                    cmd.Parameters.AddWithValue("$creator", description.Creator)
                    cmd.Parameters.AddWithValue("$credit", description.Credit)
                    cmd.Parameters.AddWithValue("$copyright", If(exif.Copyright, ""))
                    cmd.Parameters.AddWithValue("$captureMode", CInt(exif.CaptureMode))
                    cmd.Parameters.AddWithValue("$motionKind", CInt(exif.MotionKind))
                    cmd.Parameters.AddWithValue("$motionId", If(exif.MotionId, ""))
                    cmd.Parameters.AddWithValue("$dateTaken", If(exif.DateTaken, ""))
                    cmd.Parameters.AddWithValue("$dateTakenOffset", If(exif.DateTakenOffset, ""))
                    cmd.Parameters.AddWithValue("$dateModifiedExif", If(exif.DateModifiedExif, ""))
                    cmd.Parameters.AddWithValue("$camera", If(exif.Camera, ""))
                    cmd.Parameters.AddWithValue("$lens", If(exif.Lens, ""))
                    cmd.Parameters.AddWithValue("$aperture", NullableToDbValue(exif.Aperture))
                    cmd.Parameters.AddWithValue("$focalLength", NullableToDbValue(exif.FocalLengthMm))
                    cmd.Parameters.AddWithValue("$iso", NullableToDbValue(exif.Iso))
                    cmd.Parameters.AddWithValue("$shutterSpeed", If(exif.ShutterSpeed, ""))
                    cmd.Parameters.AddWithValue("$gpsLat", NullableToDbValue(exif.GpsLatitude))
                    cmd.Parameters.AddWithValue("$gpsLon", NullableToDbValue(exif.GpsLongitude))
                    cmd.Parameters.AddWithValue("$city", If(exif.City, ""))
                    cmd.Parameters.AddWithValue("$country", If(exif.Country, ""))
                    cmd.Parameters.AddWithValue("$countryCode", If(exif.CountryCode, ""))
                    cmd.Parameters.AddWithValue("$width", NullableToDbValue(exif.ImageWidth))
                    cmd.Parameters.AddWithValue("$height", NullableToDbValue(exif.ImageHeight))
                    cmd.Parameters.AddWithValue("$fileCreatedAt", fileCreatedAt)
                    cmd.Parameters.AddWithValue("$scannedSidecarModifiedAt", scannedSidecarModifiedAt)
                    cmd.Parameters.AddWithValue("$hasExifMetadata", If(summary.HasExifMetadata, 1, 0))
                    cmd.Parameters.AddWithValue("$hasIptcMetadata", If(summary.HasIptcMetadata, 1, 0))
                    cmd.Parameters.AddWithValue("$hasXmpMetadata", If(summary.HasXmpMetadata, 1, 0))
                    cmd.Parameters.AddWithValue("$scannedSourceModifiedAt", scannedSourceModifiedAt)
                    cmd.Parameters.AddWithValue("$exifSummary", If(summary.ExifSummary, ""))
                    cmd.Parameters.AddWithValue("$iptcSummary", If(summary.IptcSummary, ""))
                    cmd.Parameters.AddWithValue("$xmpSummary", If(summary.XmpSummary, ""))
                    cmd.Parameters.AddWithValue("$iccSummary", If(summary.IccSummary, ""))
                    cmd.Parameters.AddWithValue("$summaryFormat", If(summary.SummaryFormat, ""))
                    cmd.Parameters.AddWithValue("$hasIccProfile", If(summary.HasIccProfile, 1, 0))
                    cmd.ExecuteNonQuery()
                    ' Unter der Sperre gefragt; ohne Commit bleibt von der Zeile nichts.
                    If FileOrigin.Blocks(filePath, exif.Origin) Then Return
                    tx.Commit()
                End Using
            End Using
        End Sub

        ''' ACHTUNG: ReadMetaRow greift über SPALTENNUMMERN zu - neue Spalten gehören ans Ende, sonst
        ''' verschieben sich alle folgenden Indizes stillschweigend auf die falschen Werte.
        Private Const MetaColumnList As String =
            "FilePath, IsFavorite, Rating, Tags, DateTaken, Camera, Lens, Aperture, FocalLengthMm, Iso, ShutterSpeed, GpsLatitude, GpsLongitude, ImageWidth, ImageHeight, DateModifiedExif, FileCreatedAt, HasExifMetadata, HasIptcMetadata, HasXmpMetadata, ScannedSourceModifiedAt, ExifSummary, IptcSummary, XmpSummary, HasIccProfile, IccSummary, SummaryFormat, ColorLabel, ScannedSidecarModifiedAt, City, Country, CountryCode, PickState, CaptureMode, Title, Headline, Description, Creator, Credit, Copyright, ClearedCopies, DateTakenOffset, MotionKind, MotionId"

        Private Shared Function ReadMetaRow(reader As SqliteDataReader) As LibraryImageMeta
            Return New LibraryImageMeta With {
                .FilePath = reader.GetString(0),
                .IsFavorite = reader.GetInt32(1) <> 0,
                .Rating = reader.GetInt32(2),
                .Tags = If(reader.IsDBNull(3), New List(Of String)(), ParseTags(reader.GetString(3))),
                .DateTaken = If(reader.IsDBNull(4), "", reader.GetString(4)),
                .Camera = If(reader.IsDBNull(5), "", reader.GetString(5)),
                .Lens = If(reader.IsDBNull(6), "", reader.GetString(6)),
                .Aperture = If(reader.IsDBNull(7), CType(Nothing, Double?), reader.GetDouble(7)),
                .FocalLengthMm = If(reader.IsDBNull(8), CType(Nothing, Double?), reader.GetDouble(8)),
                .Iso = If(reader.IsDBNull(9), CType(Nothing, Integer?), reader.GetInt32(9)),
                .ShutterSpeed = If(reader.IsDBNull(10), "", reader.GetString(10)),
                .GpsLatitude = If(reader.IsDBNull(11), CType(Nothing, Double?), reader.GetDouble(11)),
                .GpsLongitude = If(reader.IsDBNull(12), CType(Nothing, Double?), reader.GetDouble(12)),
                .ImageWidth = If(reader.IsDBNull(13), CType(Nothing, Integer?), reader.GetInt32(13)),
                .ImageHeight = If(reader.IsDBNull(14), CType(Nothing, Integer?), reader.GetInt32(14)),
                .DateModifiedExif = If(reader.IsDBNull(15), "", reader.GetString(15)),
                .FileCreatedAt = If(reader.IsDBNull(16), "", reader.GetString(16)),
                .HasExifMetadata = Not reader.IsDBNull(17) AndAlso reader.GetInt32(17) <> 0,
                .HasIptcMetadata = Not reader.IsDBNull(18) AndAlso reader.GetInt32(18) <> 0,
                .HasXmpMetadata = Not reader.IsDBNull(19) AndAlso reader.GetInt32(19) <> 0,
                .ScannedSourceModifiedAt = If(reader.IsDBNull(20), "", reader.GetString(20)),
                .ExifSummary = If(reader.IsDBNull(21), "", reader.GetString(21)),
                .IptcSummary = If(reader.IsDBNull(22), "", reader.GetString(22)),
                .XmpSummary = If(reader.IsDBNull(23), "", reader.GetString(23)),
                .HasIccProfile = Not reader.IsDBNull(24) AndAlso reader.GetInt32(24) <> 0,
                .IccSummary = If(reader.IsDBNull(25), "", reader.GetString(25)),
                .SummaryFormat = If(reader.IsDBNull(26), "", reader.GetString(26)),
                .ColorLabel = If(reader.IsDBNull(27), "", reader.GetString(27)),
                .ScannedSidecarModifiedAt = If(reader.IsDBNull(28), "", reader.GetString(28)),
                .City = If(reader.IsDBNull(29), "", reader.GetString(29)),
                .Country = If(reader.IsDBNull(30), "", reader.GetString(30)),
                .CountryCode = If(reader.IsDBNull(31), "", reader.GetString(31)),
                .PickState = If(reader.IsDBNull(32), 0, NormalizePickState(reader.GetInt32(32))),
                .CaptureMode = If(reader.IsDBNull(33), CaptureMode.Unknown, CType(reader.GetInt32(33), CaptureMode)),
                .Title = If(reader.IsDBNull(34), "", reader.GetString(34)),
                .Headline = If(reader.IsDBNull(35), "", reader.GetString(35)),
                .Description = If(reader.IsDBNull(36), "", reader.GetString(36)),
                .Creator = If(reader.IsDBNull(37), "", reader.GetString(37)),
                .Credit = If(reader.IsDBNull(38), "", reader.GetString(38)),
                .Copyright = If(reader.IsDBNull(39), "", reader.GetString(39)),
                .ClearedCopies = If(reader.IsDBNull(40), "", reader.GetString(40)),
                .DateTakenOffset = If(reader.IsDBNull(41), "", reader.GetString(41)),
                .MotionKind = If(reader.IsDBNull(42), MotionKind.None, NormalizeMotionKind(reader.GetInt32(42))),
                .MotionId = If(reader.IsDBNull(43), "", reader.GetString(43))
            }
        End Function

        ''' <summary>Ein Wert der Spalte MotionKind als Art. Was keine der vier ist (eine Zeile aus
        ''' einer spaeteren Fassung, ein von Hand veraenderter Katalog), zaehlt als keins.</summary>
        Private Shared Function NormalizeMotionKind(value As Integer) As MotionKind
            If value < CInt(MotionKind.None) OrElse value > CInt(MotionKind.LivePhotoVideo) Then Return MotionKind.None
            Return CType(value, MotionKind)
        End Function

        ''' <summary>Art und Kennung des Bewegtbilds aus dem Katalog, aber nur, wenn die Zeile zur
        ''' Datei auf der Platte passt: gelesen mit der heutigen Lesefassung, und die Datei seither
        ''' nicht geaendert. Sonst False, und der Aufrufer fragt die Datei selbst. Damit muss die
        ''' Frage nach einem angehaengten Film die Datei nicht oeffnen, wo der EXIF-Lauf sie schon
        ''' beantwortet hat (MotionPhotoService.HasVideo, LivePhotoService.IdentityOf).</summary>
        Public Function TryGetCurrentMotion(filePath As String, ByRef kind As MotionKind, ByRef motionId As String) As Boolean
            kind = MotionKind.None
            motionId = ""
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Dim modifiedAt As String
            Try
                Dim info = New FileInfo(filePath)
                If Not info.Exists Then Return False
                modifiedAt = info.LastWriteTime.ToString("o")
            Catch
                Return False
            End Try
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT ScannedSourceModifiedAt, SummaryFormat, MotionKind, MotionId FROM ImageMeta WHERE FilePath = $p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        If Not reader.Read() Then Return False
                        If reader.IsDBNull(0) OrElse Not FileTimeStamp.SameText(reader.GetString(0), modifiedAt) Then Return False
                        If reader.IsDBNull(1) OrElse
                           Not String.Equals(reader.GetString(1), ExifService.CurrentSummaryFormatFor(filePath), StringComparison.Ordinal) Then Return False
                        kind = If(reader.IsDBNull(2), MotionKind.None, NormalizeMotionKind(reader.GetInt32(2)))
                        motionId = If(reader.IsDBNull(3), "", reader.GetString(3))
                        Return True
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Hat der Katalog den heutigen Stand der Datei gelesen? Dann kennt er auch jedes
        ''' Stichwort darin.</summary>
        Friend Function HasReadCurrentFile(filePath As String) As Boolean
            Dim kind As MotionKind
            Dim motionId As String = Nothing
            Return TryGetCurrentMotion(filePath, kind, motionId)
        End Function

        ''' <summary>Hat der Katalog den heutigen Stand der XMP-Beistelldatei gelesen? Verglichen wird nur
        ''' ihr Teil des Stempels (<see cref="SidecarStamp"/>): die .fpxmp schreiben wir selbst.</summary>
        Friend Function HasReadCurrentXmpSidecar(filePath As String) As Boolean
            Dim sidecar = XmpSidecarService.FindSidecar(filePath)
            If String.IsNullOrEmpty(sidecar) Then Return True
            Dim stored = If(GetMetaForPaths({filePath}).Values.FirstOrDefault()?.ScannedSidecarModifiedAt, "")
            Try
                Return FileTimeStamp.Matches(stored.Split("|"c)(0), File.GetLastWriteTime(sidecar))
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Nur die drei Stempel, an denen der Katalogindex erkennt, ob eine Datei erneut
        ''' gelesen werden muss - fuer den Ordner UND alles darunter, in EINER Abfrage.
        '''
        ''' Warum nicht <see cref="GetMetaForPaths"/>: das holt dreiunddreissig Spalten je Zeile, samt
        ''' der vorformatierten Zusammenfassungen. Ueber einen Fotobestand mit sechsstelliger
        ''' Bilderzahl ist das ein Vielfaches an Speicher fuer eine Frage, die drei Zeichenketten
        ''' beantworten. Der Index vergleicht nur und zeigt nichts an.</summary>
        Public Function GetIndexStamps(folderPath As String) As Dictionary(Of String, CatalogIndexStamp)
            Dim result As New Dictionary(Of String, CatalogIndexStamp)(PathIdentity.Comparer)
            If String.IsNullOrWhiteSpace(folderPath) Then Return result
            Dim prefix = PathKey(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) & Path.DirectorySeparatorChar
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    ' Maskiert wie ueberall sonst: ein Unterstrich im Ordnernamen holte sonst auch
                    ' die Nachbarordner herein - siehe EscapeLikeValue.
                    cmd.CommandText = "SELECT FilePath, ScannedSourceModifiedAt, ScannedSidecarModifiedAt, SummaryFormat " &
                                      "FROM ImageMeta WHERE FilePath LIKE $prefix" & LikeEscapeClause
                    cmd.Parameters.AddWithValue("$prefix", EscapeLikeValue(prefix) & "%")
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            result(reader.GetString(0)) = New CatalogIndexStamp With {
                                .SourceModifiedAt = If(reader.IsDBNull(1), "", reader.GetString(1)),
                                .SidecarModifiedAt = If(reader.IsDBNull(2), "", reader.GetString(2)),
                                .SummaryFormat = If(reader.IsDBNull(3), "", reader.GetString(3))
                            }
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Die Katalogzeilen zu einer Dateiliste, in Bloecken zu 500 ueber den
        ''' Primaerschluessel.
        '''
        ''' <para>ES GIBT KEINE ORDNER-ABFRAGE MEHR. Hier stand einmal ein GetFolderMeta ueber
        ''' "FilePath LIKE 'ordner/%'", und das war an zwei Stellen teuer. Erstens holte das Muster
        ''' auch ALLE UNTERORDNER: wer einen Elternordner oeffnete, der selbst kein Bild enthaelt,
        ''' zog dessen ganzen Unterbau herein - an einem gewachsenen Bestand gemessen 17178 Zeilen zu
        ''' zweiunddreissig Spalten (rund 5,5 MB Text, davon 4,4 MB vorformatierte
        ''' Zusammenfassungen) fuer null angezeigte Bilder. Zweitens laesst SQLite die
        ''' LIKE-Optimierung fallen, sobald eine ESCAPE-Klausel danebensteht - die Abfrage lief
        ''' also als voller Tabellendurchlauf, obwohl FilePath der Primaerschluessel ist.
        ''' Der Anrufer kennt seine Dateien ohnehin; ueber sie zu fragen ist genauer UND
        ''' billiger (gemessen 4,9 ms gegen 1,9 ms fuer denselben Ordner mit 1659 Bildern).</para></summary>
        Public Function GetMetaForPaths(paths As IEnumerable(Of String)) As Dictionary(Of String, LibraryImageMeta)
            Dim result As New Dictionary(Of String, LibraryImageMeta)(PathIdentity.Comparer)
            Dim list = If(paths, Enumerable.Empty(Of String)()).
                Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                Distinct(PathIdentity.Comparer).
                ToList()
            If list.Count = 0 Then Return result

            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                For i = 0 To list.Count - 1 Step 500
                    Dim chunk = list.Skip(i).Take(500).ToList()
                    ' Unter Windows steht der Pfad in Katalogform (PathKey) in der Zeile. Der Aufrufer
                    ' bekommt ihn in SEINER Schreibweise zurueck: er zeigt ihn an und legt daneben
                    ' Beistelldateien an.
                    Dim callerSpelling As New Dictionary(Of String, String)(StringComparer.Ordinal)
                    Using cmd = conn.CreateCommand()
                        Dim parameterNames As New List(Of String)()
                        For index = 0 To chunk.Count - 1
                            Dim parameterName = "$p" & index
                            parameterNames.Add(parameterName)
                            Dim key = PathKey(chunk(index))
                            callerSpelling(key) = chunk(index)
                            cmd.Parameters.AddWithValue(parameterName, key)
                        Next
                        cmd.CommandText =
                            $"SELECT {MetaColumnList} FROM ImageMeta WHERE FilePath IN (" &
                            String.Join(",", parameterNames) & ")"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                Dim meta = ReadMetaRow(reader)
                                Dim original As String = Nothing
                                If callerSpelling.TryGetValue(meta.FilePath, original) Then meta.FilePath = original
                                result(meta.FilePath) = meta
                            End While
                        End Using
                    End Using
                Next
            End Using
            Return result
        End Function

        Public Function GetFavoriteImages() As List(Of LibraryImageMeta)
            Return QueryImageMeta("WHERE IsFavorite<>0")
        End Function

        Public Function GetAllImages() As List(Of LibraryImageMeta)
            Return QueryImageMeta("")
        End Function

        ''' <summary>Schreibt alle Katalogzeilen von einem Pfad auf einen anderen um - eine EINZELNE
        ''' Datei oder einen ganzen Ordnerbaum. Gibt die Zahl der umgeschriebenen Zeilen zurück.
        '''
        ''' WOFÜR: Der Pfad ist der Schlüssel des Katalogs. Ohne diesen Weg verlor jedes Umbenennen
        ''' und jedes Verschieben alles, was Handarbeit war - Bewertung, Favorit, Farbetikett,
        ''' Stichwörter und die Personenzuordnungen. Die Aufnahmedaten kamen beim nächsten Scan aus
        ''' der Datei zurück, der Rest war weg, und die alten Zeilen blieben als Karteileichen stehen.
        ''' Gerettet hatte sich nur, was neben dem Bild liegt (.fpxmp bei RAW und PSD, eine
        ''' XMP-Beistelldatei) - bei einem JPEG ohne Beistelldatei gar nichts.
        '''
        ''' DREI TABELLEN, nicht eine: <c>ImageMeta</c> trägt die Katalogdaten, <c>Face</c> die
        ''' Gesichter samt Personenzuordnung und <c>ScannedImage</c> den Vermerk, dass die
        ''' Gesichtssuche über dieses Bild gelaufen ist. Bliebe eine davon zurück, wäre das Ergebnis
        ''' schlimmer als gar nichts umzuschreiben: die Bewertung zöge um und die Gesichter nicht.
        '''
        ''' DER BEREICH GEHT ÜBER DEN PRIMÄRSCHLÜSSEL, wie bei GetMetaForFolder: Trennzeichen bis
        ''' Trennzeichen plus eins fasst genau die Kinder des Ordners. Der exakte Treffer daneben
        ''' deckt den Fall ab, dass eine einzelne DATEI umbenannt wurde. Kein LIKE - damit verlöre
        ''' SQLite den Index und ginge über den ganzen Katalog.
        '''
        ''' WAS AM ZIEL LIEGT, WEICHT. Nach einem Verschieben ist der Zielpfad von unseren Bildern
        ''' belegt; eine Zeile, die dort noch steht, beschreibt etwas, das es nicht mehr gibt. Ohne
        ''' das Wegräumen bräche der Umzug am Primärschlüssel ab und ließe die Hälfte umgeschrieben
        ''' zurück.</summary>
        Public Function MoveCatalogEntries(oldPath As String, newPath As String) As Integer
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) Then Return 0
            ' DIE WURZEL WIRD ABGEWIESEN, und zwar VOR allem anderen. Aus "/" wird beim Abschneiden
            ' des Trennzeichens eine LEERE Zeichenkette; der Bereich unten hiesse dann "ab / bis 0"
            ' und faesse jeden absoluten Unix-Pfad im Katalog - substr ab 1 haengte den ganzen alten
            ' Pfad an das Ziel, und der gesamte Katalog waere unter den neuen Ordner gewandert. Eine
            ' blosse Leerpruefung reichte nicht: der ROHE Wert "/" ist nicht leer.
            If PathIdentity.IsFilesystemRoot(oldPath) OrElse PathIdentity.IsFilesystemRoot(newPath) Then
                DiagnosticLogService.LogAlways("Library.MoveCatalogEntries",
                                               $"Wurzel abgewiesen: '{oldPath}' -> '{newPath}'")
                Return 0
            End If

            Dim source = oldPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            Dim target = newPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            If source.Length = 0 OrElse target.Length = 0 Then Return 0
            ' Ein Serverbild hat keinen Ort auf der Platte - sein Pseudo-Pfad wird nie verschoben.
            If IsServerPseudoPath(source) OrElse IsServerPseudoPath(target) Then Return 0
            ' In Katalogform, damit Bereich, substr und das neue Ziel dieselbe Schreibweise tragen
            ' wie die Zeilen. Unter Windows ist ein Umbenennen nur der Schreibweise damit kein
            ' Umzug: der Katalogschluessel bleibt derselbe.
            source = PathKey(source)
            target = PathKey(target)
            If String.Equals(source, target, StringComparison.Ordinal) Then Return 0

            Dim moved = 0
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        MovedPaths.NoteLeaving(oldPath, newPath)
                        moved += MoveRows(conn, tx, source, target)
                        ' Der Vermerk des Abgleichs mit den XMP-Beistelldateien zieht mit
                        ' (LibraryServiceXmpMarks.vb); er zaehlt nicht zu den Katalogzeilen.
                        MoveXmpMarkSync(conn, tx, source, target, Directory.Exists(newPath))
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.MoveCatalogEntries", ex)
                Return 0
            End Try
            InvalidateAiTagPresence()
            Return moved
        End Function

        ''' <summary>Die Tabellen, deren Zeilen am Pfad einer Datei haengen und mit ihr umziehen.
        ''' ImportFile gehoert dazu: eine umbenannte oder verschobene Datei bleibt Teil ihres
        ''' Imports (LibraryServiceImports.vb).</summary>
        Private Shared ReadOnly MovedTables As String() = {"ImageMeta", "Face", "ScannedImage", "AiImageTag", "AiTagScan", "ImportFile"}

        ''' <summary>Schreibt die Zeilen eines Pfads und alles darunter um, in der Transaktion des
        ''' Aufrufers. Beide Pfade in Katalogform, ohne Trennzeichen am Ende. Was am Ziel steht,
        ''' weicht.</summary>
        Private Shared Function MoveRows(conn As SqliteConnection, tx As SqliteTransaction, source As String, target As String) As Integer
            Dim prefix = source & Path.DirectorySeparatorChar
            Dim upperBound = source & ChrW(AscW(Path.DirectorySeparatorChar) + 1)
            Dim moved = 0
            ' AI-Stichwörter und ihr Analyse-Stempel hängen ebenso am Dateipfad wie
            ' Katalog- und Gesichtsdaten. Fehlen sie hier, verliert ein umbenanntes
            ' Bild seine Treffer und die alten Pfade bleiben in den Filtern zurück.
            For Each table In MovedTables
                ' Erst das Ziel freiräumen, dann umschreiben. Beides in DERSELBEN
                ' Transaktion: ein Abbruch dazwischen ließe gelöschte Zielzeilen ohne
                ' die Quellzeilen zurück, die sie ersetzen sollten.
                ClearRows(conn, tx, table, target)
                Using upd = conn.CreateCommand()
                    upd.Transaction = tx
                    ' substr ab der Länge des alten Pfades plus eins hängt den Rest an
                    ' den neuen an - so wandert der ganze Baum mit, nicht nur die
                    ' oberste Ebene. Die Länge zählt SQLite selbst: ein Emoji im
                    ' Ordnernamen ist dort EIN Zeichen, in .NET zwei.
                    upd.CommandText =
                        $"UPDATE {table} SET FilePath = $target || substr(FilePath, length($source) + 1) " &
                        "WHERE (FilePath >= $prefix AND FilePath < $upper) " &
                        "OR (FilePath >= $variants AND FilePath < $variantsUpper)"
                    upd.Parameters.AddWithValue("$variants", source & VariantRowsFrom)
                    upd.Parameters.AddWithValue("$variantsUpper", source & VariantRowsTo)
                    upd.Parameters.AddWithValue("$target", target)
                    upd.Parameters.AddWithValue("$source", source)
                    upd.Parameters.AddWithValue("$prefix", prefix)
                    upd.Parameters.AddWithValue("$upper", upperBound)
                    moved += upd.ExecuteNonQuery()
                End Using
                Using exact = conn.CreateCommand()
                    exact.Transaction = tx
                    exact.CommandText = $"UPDATE {table} SET FilePath = $target WHERE FilePath = $source"
                    exact.Parameters.AddWithValue("$target", target)
                    exact.Parameters.AddWithValue("$source", source)
                    moved += exact.ExecuteNonQuery()
                End Using
            Next
            Return moved
        End Function

        ''' <summary>Raeumt die Zeilen eines Pfads und alles darunter aus einer Tabelle.</summary>
        Private Shared Sub ClearRows(conn As SqliteConnection, tx As SqliteTransaction, table As String, target As String)
            Using del = conn.CreateCommand()
                del.Transaction = tx
                del.CommandText =
                    $"DELETE FROM {table} WHERE FilePath = $newExact " &
                    "OR (FilePath >= $newPrefix AND FilePath < $newUpper) " &
                    "OR (FilePath >= $newVariants AND FilePath < $newVariantsUpper)"
                del.Parameters.AddWithValue("$newVariants", target & VariantRowsFrom)
                del.Parameters.AddWithValue("$newVariantsUpper", target & VariantRowsTo)
                del.Parameters.AddWithValue("$newExact", target)
                del.Parameters.AddWithValue("$newPrefix", target & Path.DirectorySeparatorChar)
                del.Parameters.AddWithValue("$newUpper", target & ChrW(AscW(Path.DirectorySeparatorChar) + 1))
                del.ExecuteNonQuery()
            End Using
        End Sub

        Private Shared Function HasRows(conn As SqliteConnection, tx As SqliteTransaction, source As String) As Boolean
            For Each table In MovedTables
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = $"SELECT 1 FROM {table} WHERE FilePath = $exact " &
                                      "OR (FilePath >= $prefix AND FilePath < $upper) " &
                                      "OR (FilePath >= $variants AND FilePath < $variantsUpper) LIMIT 1"
                    cmd.Parameters.AddWithValue("$exact", source)
                    cmd.Parameters.AddWithValue("$prefix", source & Path.DirectorySeparatorChar)
                    cmd.Parameters.AddWithValue("$upper", source & ChrW(AscW(Path.DirectorySeparatorChar) + 1))
                    cmd.Parameters.AddWithValue("$variants", source & VariantRowsFrom)
                    cmd.Parameters.AddWithValue("$variantsUpper", source & VariantRowsTo)
                    If cmd.ExecuteScalar() IsNot Nothing Then Return True
                End Using
            Next
            Return False
        End Function

        ''' <summary>Der Umzug der Katalogzeilen eines ganzen Stapels in EINER Transaktion, fuer
        ''' <see cref="BatchRenameTransaction"/>. Anders als <see cref="MoveCatalogEntries"/> fliegt ein
        ''' Fehler weiter: das Journal bleibt dann liegen, und der Umzug wird nachgeholt.
        '''
        ''' Eine Quelle ohne Zeilen laesst das Ziel stehen. So darf der Umzug nach einem Abbruch noch
        ''' einmal laufen, ohne zu loeschen, was beim ersten Mal ankam. Was an einem neuen Pfad noch
        ''' von einer laengst verschwundenen Datei steht, raeumt <paramref name="clearAfterwards"/>.</summary>
        ''' <param name="skipIfTargetHasRows">Steht am Ziel schon etwas, war dieser Umzug fertig.</param>
        Friend Sub MoveCatalogEntriesOfBatch(moves As IEnumerable(Of (OldPath As String, NewPath As String, IsFolder As Boolean)),
                                             skipIfTargetHasRows As Boolean, clearAfterwards As IEnumerable(Of String))
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    For Each move In moves
                        Dim source = PathKey(move.OldPath), target = PathKey(move.NewPath)
                        If String.Equals(source, target, StringComparison.Ordinal) Then Continue For
                        MovedPaths.NoteLeaving(move.OldPath, move.NewPath)
                        If skipIfTargetHasRows AndAlso HasRows(conn, tx, target) Then Continue For
                        If HasRows(conn, tx, source) Then MoveRows(conn, tx, source, target)
                        MoveXmpMarkSync(conn, tx, source, target, move.IsFolder)
                    Next
                    For Each cleared In clearAfterwards
                        For Each table In MovedTables
                            ClearRows(conn, tx, table, PathKey(cleared))
                        Next
                    Next
                    tx.Commit()
                End Using
            End Using
            InvalidateAiTagPresence()
        End Sub

        ''' <summary>Der Bereich des Primaerschluessels, in dem die Zeilen der zusaetzlichen Varianten
        ''' EINER Datei stehen: ihr Pfad, dahinter die Marke des Schluessels (siehe VariantKey). Sie
        ''' wandern, weichen und werden kopiert wie die Zeile der Datei selbst.</summary>
        Private Const VariantRowsFrom As String = "?variant="
        Private Const VariantRowsTo As String = "?variant>"

        ''' <summary>Die Katalogzeilen einer Quelle auf ein Ziel KOPIEREN, nachdem eine Kopie ein
        ''' vorhandenes Ziel überschrieben hat: Bewertung, Favorit, Etikett, Stichwörter, Personen
        ''' und KI-Stichwörter des Ziels werden die der Quelle. Für eine Datei oder einen ganzen
        ''' Ordner, in denselben Tabellen wie <see cref="MoveCatalogEntries"/>, bis auf den Vermerk
        ''' eines Imports: eine Kopie ist keiner.
        '''
        ''' WARUM: beim Überschreiben gilt für das Ziel alles, was zur Quelle gehört, auch Katalog und
        ''' Beistelldateien. Ohne diesen Schritt blieben die Zeilen des
        ''' überschriebenen Bildes am Pfad stehen, und die neue Datei erbte dessen Sterne und
        ''' Personen. Das Verschieben macht es über MoveCatalogEntries schon so.
        '''
        ''' Erst das Ziel freiräumen, dann kopieren, in EINER Transaktion. Gesichter bekommen eine
        ''' neue Kennung, die der Quelle bleiben an der Quelle. Die Spalten kommen aus der Tabelle
        ''' selbst (PRAGMA table_info): ImageMeta wächst mit jeder Version um Spalten.</summary>
        ''' <returns>Kopierte Zeilen über alle Tabellen.</returns>
        Public Function CopyCatalogEntries(sourcePath As String, targetPath As String) As Integer
            If String.IsNullOrWhiteSpace(sourcePath) OrElse String.IsNullOrWhiteSpace(targetPath) Then Return 0
            If PathIdentity.IsFilesystemRoot(sourcePath) OrElse PathIdentity.IsFilesystemRoot(targetPath) Then Return 0
            Dim source = sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            Dim target = targetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            If source.Length = 0 OrElse target.Length = 0 Then Return 0
            If IsServerPseudoPath(source) OrElse IsServerPseudoPath(target) Then Return 0
            source = PathKey(source)
            target = PathKey(target)
            If String.Equals(source, target, StringComparison.Ordinal) Then Return 0
            Dim separator = Path.DirectorySeparatorChar
            Dim upperChar = ChrW(AscW(separator) + 1)
            Dim copied = 0
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each table In {"ImageMeta", "Face", "ScannedImage", "AiImageTag", "AiTagScan"}
                            Using del = conn.CreateCommand()
                                del.Transaction = tx
                                del.CommandText =
                                    $"DELETE FROM {table} WHERE FilePath = $exact " &
                                    "OR (FilePath >= $prefix AND FilePath < $upper) " &
                                    "OR (FilePath >= $variants AND FilePath < $variantsUpper)"
                                del.Parameters.AddWithValue("$variants", target & VariantRowsFrom)
                                del.Parameters.AddWithValue("$variantsUpper", target & VariantRowsTo)
                                del.Parameters.AddWithValue("$exact", target)
                                del.Parameters.AddWithValue("$prefix", target & separator)
                                del.Parameters.AddWithValue("$upper", target & upperChar)
                                del.ExecuteNonQuery()
                            End Using
                            Dim columns As New List(Of String)()
                            Using info = conn.CreateCommand()
                                info.Transaction = tx
                                info.CommandText = $"PRAGMA table_info({table})"
                                Using reader = info.ExecuteReader()
                                    While reader.Read()
                                        columns.Add(reader.GetString(1))
                                    End While
                                End Using
                            End Using
                            If columns.Count = 0 OrElse Not columns.Contains("FilePath") Then Continue For
                            Dim selected = columns.Select(Function(c)
                                                              If c = "FilePath" Then
                                                                  Return "CASE WHEN FilePath = $source THEN $target ELSE $target || substr(FilePath, length($source) + 1) END"
                                                              End If
                                                              If table = "Face" AndAlso c = "Id" Then Return "lower(hex(randomblob(16)))"
                                                              Return """" & c & """"
                                                          End Function)
                            Using ins = conn.CreateCommand()
                                ins.Transaction = tx
                                ins.CommandText =
                                    $"INSERT INTO {table} ({String.Join(", ", columns.Select(Function(c) """" & c & """"))}) " &
                                    $"SELECT {String.Join(", ", selected)} FROM {table} " &
                                    "WHERE FilePath = $source OR (FilePath >= $sprefix AND FilePath < $supper) " &
                                    "OR (FilePath >= $svariants AND FilePath < $svariantsUpper)"
                                ins.Parameters.AddWithValue("$svariants", source & VariantRowsFrom)
                                ins.Parameters.AddWithValue("$svariantsUpper", source & VariantRowsTo)
                                ins.Parameters.AddWithValue("$source", source)
                                ins.Parameters.AddWithValue("$target", target)
                                ins.Parameters.AddWithValue("$sprefix", source & separator)
                                ins.Parameters.AddWithValue("$supper", source & upperChar)
                                copied += ins.ExecuteNonQuery()
                            End Using
                        Next
                        ' Der Vermerk eines Imports weicht am Ziel und wird NICHT mitkopiert: eine
                        ' Kopie ist kein Import, und die ersetzte Datei gibt es nicht mehr.
                        ClearRows(conn, tx, "ImportFile", target)
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.CopyCatalogEntries", ex)
                Return 0
            End Try
            InvalidateAiTagPresence()
            Return copied
        End Function

        ''' <summary>Entfernt die Katalogzeilen ALLER Bilder EINES Servers - Bewertung, Favorit,
        ''' Farbetikett und Stichwörter, die lokal unter dem Pseudo-Pfad liegen. Gibt die Zahl der
        ''' entfernten Zeilen zurück.
        '''
        ''' NUR AUF ANSAGE, nie als Nebenwirkung eines Laufs. Was hier steht, ist Handarbeit: ein
        ''' Serverbild trägt sein Farbetikett und seine Sterne ausschließlich hier, der Server kennt
        ''' beides nicht. Ein Durchlauf, der einen schweigenden Server für einen leeren Bestand hält,
        ''' hätte damit alles davon weggeräumt - deshalb räumt kein Durchlauf, sondern nur dieser
        ''' Weg, und den ruft ein Knopf.
        '''
        ''' Der Bereich geht wie überall über den Primärschlüssel: das Schema bis zum Schema plus
        ''' eins fasst genau die Zeilen dieses Servers.</summary>
        Public Function DeleteServerCatalogData(pseudoScheme As String) As Integer
            If String.IsNullOrWhiteSpace(pseudoScheme) Then Return 0
            Dim scheme = pseudoScheme.Trim()
            Dim upper = scheme.Substring(0, scheme.Length - 1) & ChrW(AscW(scheme(scheme.Length - 1)) + 1)
            Dim removed = 0
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each table In {"ImageMeta", "Face", "ScannedImage"}
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = $"DELETE FROM {table} WHERE FilePath >= $from AND FilePath < $to"
                                cmd.Parameters.AddWithValue("$from", scheme)
                                cmd.Parameters.AddWithValue("$to", upper)
                                removed += cmd.ExecuteNonQuery()
                            End Using
                        Next
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.DeleteServerCatalogData", ex)
                Return 0
            End Try
            Return removed
        End Function

        ''' <summary>Alles, was an einem Pfad hängt, an den neuen Ort mitnehmen: die Katalogzeilen und
        ''' die abgelegten Kacheln. EIN Aufruf für jeden Weg, der etwas verschiebt oder umbenennt -
        ''' eine Datei, einen ganzen Ordner, von innen oder von außen angestoßen.
        '''
        ''' Zusammengefasst, weil die beiden nie einzeln richtig sind: ohne die Katalogzeilen ist die
        ''' Handarbeit weg, ohne die Kacheln rechnet der nächste Blick den ganzen Ordner neu und die
        ''' alten Bilder bleiben als Müll liegen. Wer einen neuen Verschiebeweg baut, ruft diese eine
        ''' Stelle und muss an keine zwei denken.
        '''
        ''' Zuerst ziehen die Rechte der Browser-Benutzer um: die Katalogzeilen am neuen Ort dürfen
        ''' erst erscheinen, wenn dort dieselben Regeln gelten wie vorher am alten.</summary>
        ''' <returns>Umgeschriebene Katalogzeilen und umbenannte Kacheln.</returns>
        Public Function MoveEverythingForPath(oldPath As String, newPath As String) As (CatalogRows As Integer, Thumbnails As Integer)
            UserAccountService.MoveFolderRules(oldPath, newPath)
            Dim rows = MoveCatalogEntries(oldPath, newPath)
            MovedPaths.Note(oldPath, newPath)
            Dim thumbs = ThumbnailCacheService.MoveCachedThumbnails(oldPath, newPath)
            ' Freigaben per Link zeigen weiter auf die Datei bzw. den Ordner (ShareStore).
            ShareStore.MovePath(oldPath, newPath)
            ' Stichwoerter und Bewertungen, die noch nicht in der Datei stehen. Nach den
            ' Katalogzeilen: die Schreiber lesen den Katalog unter dem neuen Pfad.
            KeywordFileWriter.MovePath(oldPath, newPath)
            CatalogMarkFileWriter.MovePath(oldPath, newPath)
            CatalogFileBatch.MovePath(oldPath, newPath)
            RaiseEvent PathMoved(Me, (oldPath, newPath))
            Return (rows, thumbs)
        End Function

        ''' <summary>Was neben den Katalogzeilen an einem Pfad haengt, fuer einen Umzug des
        ''' Stapel-Umbenennens (<see cref="BatchRenameTransaction"/>). Die Datei liegt schon unter
        ''' <paramref name="actualPath"/>, auch wenn hier erst auf einen Zwischennamen umgezogen wird.
        ''' Ein zweiter Lauf desselben Umzugs findet am alten Pfad nichts mehr und tut nichts.</summary>
        Friend Sub MoveAttachmentsOfBatch(oldPath As String, newPath As String, actualPath As String, isFolder As Boolean)
            MovedPaths.Note(oldPath, newPath)
            ThumbnailCacheService.MoveCachedThumbnailsForBatch(oldPath, newPath, actualPath, isFolder)
            ShareStore.MovePath(oldPath, newPath)
            KeywordFileWriter.MovePath(oldPath, newPath)
            CatalogMarkFileWriter.MovePath(oldPath, newPath)
            CatalogFileBatch.MovePath(oldPath, newPath)
            RaiseEvent PathMoved(Me, (oldPath, newPath))
        End Sub

        ''' <summary>True fuer den Pseudo-Pfad eines Serverbildes ("nextcloud://…", "immich://…").
        ''' Solche Eintraege haben keine Datei auf der Platte; jede Pruefung mit File.Exists muss sie
        ''' ausnehmen.</summary>
        Public Shared Function IsServerPseudoPath(filePath As String) As Boolean
            Return NextcloudService.IsNextcloudPseudoPath(filePath) OrElse ImmichService.IsImmichPseudoPath(filePath)
        End Function

        ''' <summary>True fuer die TEMP-KOPIE eines Serverbildes, gleich von welchem Server.
        '''
        ''' Das Gegenstueck zu IsServerPseudoPath, und aus demselben Grund an EINER Stelle: ein
        ''' Element, das aus einem Betrachter- oder Editor-Pfad gebaut wurde, traegt nicht mehr den
        ''' Pseudo-Pfad, sondern den der Kopie - IsRemoteAsset ist daran False. Wer nur den einen
        ''' Server fragt, laesst den anderen durch, und der Temp-Ordner sieht dann aus wie ein
        ''' gewoehnlicher Ordner des Nutzers: als Exportziel vorgeschlagen, als Ordner geoeffnet,
        ''' beim naechsten Aufraeumen geleert.</summary>
        Public Shared Function IsServerTempPath(filePath As String) As Boolean
            Return NextcloudService.IsNextcloudTempPath(filePath) OrElse ImmichService.IsImmichTempPath(filePath)
        End Function

        ''' <summary>Alle Katalogeintraege, deren Pfad mit diesem Anfang beginnt.
        '''
        ''' Gedacht fuer die Pseudo-Pfade der beiden Server ("nextcloud://", "immich://"): sie sind
        ''' der einzige Weg, ein Serverbild im Katalog zu finden, ohne den ganzen Bestand zu lesen.
        ''' Der Anfang wird als LIKE-Muster benutzt, deshalb werden seine Platzhalter entschaerft -
        ''' ein Unterstrich im Praefix wuerde sonst auf jedes Zeichen passen.</summary>
        Public Function GetImagesWithPathPrefix(pathPrefix As String) As List(Of LibraryImageMeta)
            If String.IsNullOrWhiteSpace(pathPrefix) Then Return New List(Of LibraryImageMeta)()
            Dim likePattern = pathPrefix.Replace("\", "\\").Replace("%", "\%").Replace("_", "\_") & "%"
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = $"SELECT {MetaColumnList} FROM ImageMeta WHERE FilePath LIKE @p ESCAPE '\'"
                    cmd.Parameters.AddWithValue("@p", likePattern)
                    Return ReadImageMeta(cmd)
                End Using
            End Using
        End Function

        ''' <summary>Gibt die bereits katalogisierten Bilder der DIREKTEN Ordner-Ebene zurück.
        ''' Die Galerie verwendet dies als Sofortbestand, während das Dateisystem im Hintergrund
        ''' den Katalog abgleicht. Unterordner werden dabei ausdrücklich nicht mitgeliefert.
        '''
        ''' <para>Der Katalog ist eine Erinnerung, keine Wahrheit: eine ausserhalb von FerrumPix
        ''' geloeschte Datei steht hier noch drin und erscheint fuer den Augenblick bis zum
        ''' Dateisystemlauf als Kachel. Das ist der bewusste Preis fuer den Sofortbestand - der
        ''' Abgleich raeumt sie wieder weg.</para>
        '''
        ''' <para><paramref name="restoreSpelling"/> False laesst den Blick auf die Platte weg, mit
        ''' dem unter Windows die Schreibweise der Dateinamen zurueckgeholt wird. Das braucht die
        ''' Galerie offline: dort ist der Ordner nicht erreichbar, und schon der Versuch kann auf
        ''' einer Freigabe haengen.</para></summary>
        Public Function GetImagesInFolder(folderPath As String, Optional restoreSpelling As Boolean = True) As List(Of LibraryImageMeta)
            If String.IsNullOrWhiteSpace(folderPath) Then Return New List(Of LibraryImageMeta)()
            Dim normalizedFolder = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            ' Kein LIKE ... ESCAPE: damit verliert SQLite die Indexoptimierung und prüft den
            ' gesamten Katalog. Der halboffene Textbereich nutzt hingegen FilePath (PRIMARY KEY)
            ' direkt als Index; der anschließende Vergleich entfernt weiterhin Unterordner.
            '
            ' Die Obergrenze ist das TRENNZEICHEN PLUS EINS, nicht das hoechste Zeichen der
            ' Grundebene: SQLite vergleicht Text mit BINARY byteweise ueber UTF-8, und dort liegt
            ' ein Emoji (F0 ...) UEBER U+FFFF (EF BF BF). Mit "prefix & ChrW(&HFFFF)" fiel jede
            ' Datei mit einem Emoji im Namen aus dem Sofortbestand heraus. "/ordner/" bis
            ' "/ordner0" fasst dagegen genau die Kinder des Ordners und nichts sonst.
            '
            ' Der Bereich laeuft in Katalogform (PathKey): unter Windows stehen die Pfade dort
            ' einheitlich gross, und ein Bereich in der Schreibweise des Aufrufers faende nichts.
            Dim keyFolder = PathKey(normalizedFolder)
            Dim upperBound = keyFolder & ChrW(AscW(Path.DirectorySeparatorChar) + 1)
            Dim rows As List(Of LibraryImageMeta)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = $"SELECT {MetaColumnList} FROM ImageMeta WHERE FilePath >= $prefix AND FilePath < $upper"
                    cmd.Parameters.AddWithValue("$prefix", keyFolder & Path.DirectorySeparatorChar)
                    cmd.Parameters.AddWithValue("$upper", upperBound)
                    ' Der Nachvergleich entfernt die Unterordner. Er nimmt die Vergleichsart der
                    ' PLATTFORM, nicht fest OrdinalIgnoreCase: auf Linux sind "/a/Foto" und
                    ' "/a/foto" zwei verschiedene Ordner, und was der Bereich oben schon nicht
                    ' hereinlaesst, soll hier auch nicht durchrutschen.
                    rows = ReadImageMeta(cmd).
                        Where(Function(meta) meta IsNot Nothing AndAlso
                                             String.Equals(Path.GetDirectoryName(meta.FilePath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                                           keyFolder, PathIdentity.Comparison)).
                        ToList()
                End Using
            End Using
            If restoreSpelling Then RestoreFileSpelling(rows, normalizedFolder)
            Return rows
        End Function

        ''' <summary>Die Unterordner einer Ebene, wie sie der KATALOG kennt: jeder Ordner direkt
        ''' unter <paramref name="folderPath"/>, unter dem mindestens ein Bild eingetragen ist,
        ''' gleich wie tief. Fuer den Ordnerbaum und die Galerie offline, wenn das Laufwerk nicht
        ''' erreichbar ist und die Platte deshalb nicht gefragt werden kann.
        '''
        ''' Derselbe halboffene Bereich wie in <see cref="GetImagesInFolder"/>, er nutzt also den
        ''' Primaerschluessel. SPRINGEND gelesen: ist ein Unterordner gefunden, setzt die naechste
        ''' Abfrage hinter seinem ganzen Bereich wieder an (Name plus das Zeichen nach dem Trenner).
        ''' Die Kosten wachsen so mit der Zahl der Unterordner und der Bilder direkt in diesem
        ''' Ordner, nicht mit allem darunter. Das zaehlt, seit auch jeder ERREICHBARE Ordner hier
        ''' fragt (FolderListing): der persoenliche Ordner oder die Wurzel liegen ueber dem ganzen
        ''' Katalog.</summary>
        Public Function GetCatalogSubfolders(folderPath As String) As List(Of String)
            Dim result As New List(Of String)()
            If String.IsNullOrWhiteSpace(folderPath) Then Return result
            Dim normalizedFolder = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            If normalizedFolder.Length = 0 Then normalizedFolder = folderPath
            Dim keyFolder = PathKey(normalizedFolder)
            Dim prefix = keyFolder.TrimEnd(Path.DirectorySeparatorChar) & Path.DirectorySeparatorChar
            Dim upperBound = keyFolder.TrimEnd(Path.DirectorySeparatorChar) & ChrW(AscW(Path.DirectorySeparatorChar) + 1)
            Dim afterSeparator = ChrW(AscW(Path.DirectorySeparatorChar) + 1)
            Dim seen As New HashSet(Of String)(PathIdentity.Comparer)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT FilePath FROM ImageMeta WHERE FilePath >= $from AND FilePath < $upper ORDER BY FilePath"
                    Dim fromParameter = cmd.Parameters.AddWithValue("$from", prefix)
                    cmd.Parameters.AddWithValue("$upper", upperBound)
                    Dim resumeAt As String = prefix
                    Do While resumeAt IsNot Nothing
                        fromParameter.Value = resumeAt
                        resumeAt = Nothing
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If reader.IsDBNull(0) Then Continue While
                                Dim filePath = reader.GetString(0)
                                If filePath.Length <= prefix.Length Then Continue While
                                Dim rest = filePath.Substring(prefix.Length)
                                Dim separator = rest.IndexOf(Path.DirectorySeparatorChar)
                                ' Ohne Trenner liegt die Datei direkt in diesem Ordner, ist also kein
                                ' Unterordner.
                                If separator <= 0 Then Continue While
                                Dim child = rest.Substring(0, separator)
                                If seen.Add(child) Then result.Add(normalizedFolder.TrimEnd(Path.DirectorySeparatorChar) & Path.DirectorySeparatorChar & child)
                                ' Alles unter "child/" liegt vor "child" plus dem Zeichen nach dem
                                ' Trenner; dort geht es weiter.
                                resumeAt = prefix & child & afterSeparator
                                Exit While
                            End While
                        End Using
                    Loop
                End Using
            End Using
            result.Sort(Function(a, b) FileNameOrder.Current.Compare(Path.GetFileName(a), Path.GetFileName(b)))
            Return result
        End Function

        ''' <summary>Steht unter einem Ordner, samt aller Unterordner, wenigstens eine Katalogzeile?
        ''' Die billige Frage, ob ein Ordner, den es auf der Platte nicht mehr gibt, im Katalog noch
        ''' etwas hinterlassen hat (FolderListing.StateOf).</summary>
        Public Function HasCatalogRowsUnder(folderPath As String) As Boolean
            If String.IsNullOrWhiteSpace(folderPath) Then Return False
            Dim keyFolder = PathKey(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT 1 FROM ImageMeta WHERE FilePath >= $prefix AND FilePath < $upper LIMIT 1"
                    cmd.Parameters.AddWithValue("$prefix", keyFolder & Path.DirectorySeparatorChar)
                    cmd.Parameters.AddWithValue("$upper", keyFolder & ChrW(AscW(Path.DirectorySeparatorChar) + 1))
                    Return cmd.ExecuteScalar() IsNot Nothing
                End Using
            End Using
        End Function

        ''' <summary>Wie viele Katalogzeilen unter einem Ordner stehen, samt aller Unterordner.
        ''' Fuer die Rueckfrage, bevor ein Ordner aus dem Katalog genommen wird; sie nennt die
        ''' Zahl, damit man weiss, ob es zehn Bilder sind oder zehntausend.</summary>
        Public Function CountCatalogRowsUnder(folderPath As String) As Integer
            If String.IsNullOrWhiteSpace(folderPath) Then Return 0
            Dim keyFolder = PathKey(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT COUNT(*) FROM ImageMeta WHERE FilePath >= $prefix AND FilePath < $upper"
                    cmd.Parameters.AddWithValue("$prefix", keyFolder & Path.DirectorySeparatorChar)
                    cmd.Parameters.AddWithValue("$upper", keyFolder & ChrW(AscW(Path.DirectorySeparatorChar) + 1))
                    Return Convert.ToInt32(cmd.ExecuteScalar(), Globalization.CultureInfo.InvariantCulture)
                End Using
            End Using
        End Function

        ''' <summary>Gibt Katalogzeilen eines Ordners die Schreibweise der Dateien auf der Platte
        ''' zurueck. Nur dort, wo PathKey die Schreibweise aendert (Windows): die Kacheln des
        ''' Sofortbestands zeigten sonst grosse Namen, und der Dateisystemlauf danach behaelt sie,
        ''' weil er schreibweisenunabhaengig vergleicht. Eine reine Namensliste, ohne Dateidaten; ist
        ''' der Ordner nicht lesbar, bleibt die gespeicherte Form stehen.</summary>
        Private Shared Sub RestoreFileSpelling(rows As List(Of LibraryImageMeta), folderPath As String)
            If rows.Count = 0 OrElse Not PathIdentity.IgnoresCase Then Return
            Dim onDisk As New Dictionary(Of String, String)(StringComparer.Ordinal)
            Try
                For Each file In Directory.EnumerateFiles(folderPath)
                    onDisk(PathKey(file)) = file
                Next
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return
            End Try
            For Each meta In rows
                Dim real As String = Nothing
                If onDisk.TryGetValue(meta.FilePath, real) Then meta.FilePath = real
            Next
        End Sub

        Public Function SearchImages(query As String) As List(Of LibraryImageMeta)
            query = If(query, "").Trim()
            If String.IsNullOrWhiteSpace(query) Then Return New List(Of LibraryImageMeta)()
            Dim criteria = ParseSearchCriteria(query)

            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    Dim whereParts As New List(Of String)()
                    If Not String.IsNullOrWhiteSpace(criteria.TextQuery) Then
                        Dim aiParts As New List(Of String)()
                        Dim index = 0
                        For Each canonical In AiTagLocalizationService.CanonicalsForQuery(criteria.TextQuery)
                            Dim parameter = "$ai" & index.ToString(CultureInfo.InvariantCulture)
                            aiParts.Add("Canonical LIKE " & parameter)
                            cmd.Parameters.AddWithValue(parameter, "%" & canonical & "%")
                            index += 1
                        Next
                        Dim aiMatch = If(aiParts.Count = 0, "", " OR EXISTS (SELECT 1 FROM AiImageTag WHERE AiImageTag.FilePath=ImageMeta.FilePath AND (" & String.Join(" OR ", aiParts) & "))")
                        whereParts.Add("(FilePath LIKE $q OR Tags LIKE $q OR Camera LIKE $q OR Lens LIKE $q" & aiMatch & ")")
                        cmd.Parameters.AddWithValue("$q", "%" & criteria.TextQuery & "%")
                    End If
                    If criteria.Rating.HasValue Then
                        whereParts.Add("Rating " & criteria.RatingOperator & " $rating")
                        cmd.Parameters.AddWithValue("$rating", criteria.Rating.Value)
                    End If
                    If criteria.IsFavorite.HasValue Then
                        whereParts.Add("IsFavorite=$favorite")
                        cmd.Parameters.AddWithValue("$favorite", If(criteria.IsFavorite.Value, 1, 0))
                    End If
                    If whereParts.Count = 0 Then Return New List(Of LibraryImageMeta)()

                    cmd.CommandText =
                        $"SELECT {MetaColumnList} FROM ImageMeta WHERE " &
                        String.Join(" AND ", whereParts)
                    Return ReadImageMeta(cmd)
                End Using
            End Using
        End Function

        Private Class ImageSearchCriteria
            Public Property TextQuery As String = ""
            Public Property Rating As Integer?
            Public Property RatingOperator As String = "="
            Public Property IsFavorite As Boolean?
        End Class

        Private Shared Function ParseSearchCriteria(query As String) As ImageSearchCriteria
            Dim result = New ImageSearchCriteria With {.TextQuery = If(query, "").Trim()}
            If String.IsNullOrWhiteSpace(result.TextQuery) Then Return result

            Dim favoriteMatch = Regex.Match(result.TextQuery, "(?i)\b(?:is:)?(?:fav(?:orit(?:e|en)?)?|favorite)\s*[:=]?\s*(true|ja|yes|1)?\b")
            Dim notFavoriteMatch = Regex.Match(result.TextQuery, "(?i)\b(?:kein(?:e|en)?|not|ohne)\s+(?:fav(?:orit(?:e|en)?)?|favorite)\b|\b(?:fav(?:orit(?:e|en)?)?|favorite)\s*[:=]\s*(false|nein|no|0)\b")
            If notFavoriteMatch.Success Then
                result.IsFavorite = False
                result.TextQuery = RemoveMatch(result.TextQuery, notFavoriteMatch)
            ElseIf favoriteMatch.Success Then
                result.IsFavorite = True
                result.TextQuery = RemoveMatch(result.TextQuery, favoriteMatch)
            End If

            Dim starMatch = Regex.Match(result.TextQuery, "([★☆]{1,5})")
            If starMatch.Success Then
                Dim filled = starMatch.Groups(1).Value.Count(Function(c) c = "★"c)
                If filled > 0 Then
                    result.Rating = Math.Min(5, filled)
                    result.RatingOperator = "="
                    result.TextQuery = RemoveMatch(result.TextQuery, starMatch)
                    Return result
                End If
            End If

            Dim ratingPattern = "(?i)\b(?:rating|bewertung|stars?|sterne?)\s*[:=]?\s*(>=|<=|>|<|=)?\s*([0-5])\b"
            Dim ratingMatch = Regex.Match(result.TextQuery, ratingPattern)
            If Not ratingMatch.Success Then
                ratingPattern = "(?i)\b(>=|<=|>|<|=)?\s*([0-5])\s*(?:sterne?|stars?)\b"
                ratingMatch = Regex.Match(result.TextQuery, ratingPattern)
            End If
            If Not ratingMatch.Success Then
                ratingPattern = "(?i)\b(?:ab|mindestens|min)\s*([0-5])\s*(?:sterne?|stars?)?\b"
                ratingMatch = Regex.Match(result.TextQuery, ratingPattern)
                If ratingMatch.Success Then
                    result.RatingOperator = ">="
                    result.Rating = Math.Max(0, Math.Min(5, Integer.Parse(ratingMatch.Groups(1).Value)))
                    result.TextQuery = RemoveMatch(result.TextQuery, ratingMatch)
                    Return result
                End If
            End If

            If ratingMatch.Success Then
                Dim op = ratingMatch.Groups(1).Value
                If String.IsNullOrWhiteSpace(op) Then op = "="
                result.RatingOperator = op
                result.Rating = Math.Max(0, Math.Min(5, Integer.Parse(ratingMatch.Groups(2).Value)))
                result.TextQuery = RemoveMatch(result.TextQuery, ratingMatch)
            End If

            Return result
        End Function

        Private Shared Function RemoveMatch(value As String, match As Match) As String
            Dim text = value.Remove(match.Index, match.Length)
            Return Regex.Replace(text, "\s{2,}", " ").Trim()
        End Function

        Private Function QueryImageMeta(whereClause As String) As List(Of LibraryImageMeta)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = $"SELECT {MetaColumnList} FROM ImageMeta " & whereClause
                    Return ReadImageMeta(cmd)
                End Using
            End Using
        End Function

        Private Shared Function ReadImageMeta(cmd As SqliteCommand) As List(Of LibraryImageMeta)
            Dim result As New List(Of LibraryImageMeta)()
            Using reader = cmd.ExecuteReader()
                While reader.Read()
                    result.Add(ReadMetaRow(reader))
                End While
            End Using
            Return result
        End Function

        Private Shared Function NullableToDbValue(Of T As Structure)(value As T?) As Object
            If value.HasValue Then Return value.Value
            Return DBNull.Value
        End Function

        Private Shared Function ParseTags(value As String) As List(Of String)
            If String.IsNullOrWhiteSpace(value) Then Return New List(Of String)()
            Return value.Split(","c, StringSplitOptions.RemoveEmptyEntries).
                Select(Function(t) t.Trim()).
                Where(Function(t) Not String.IsNullOrWhiteSpace(t)).
                Distinct(StringComparer.OrdinalIgnoreCase).
                ToList()
        End Function

        ''' <summary>Je Ordner die Zahl der Katalogzeilen - fuer die Aufraeumliste in den
        ''' Einstellungen.
        '''
        ''' Gruppiert wird HIER und nicht in SQL: SQLite hat keine Funktion, die aus einem Pfad das
        ''' Verzeichnis macht, und ein Ausdruck aus instr und substr waere unlesbar und nicht
        ''' schneller. 13000 Zeilen einmal durchzugehen kostet nichts, und der Aufruf laeuft ohnehin
        ''' im Hintergrund.</summary>
        Public Function GetCatalogFolderCounts() As Dictionary(Of String, Integer)
            Dim result As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FilePath FROM ImageMeta"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                Dim pfad = reader.GetString(0)
                                ' SERVERBILDER HABEN KEINEN ORDNER. Sie stehen unter einem
                                ' Pseudo-Pfad ("immich://...", "nextcloud://..."), und
                                ' Path.GetDirectoryName macht daraus etwas, das wie ein Ordner
                                ' AUSSIEHT - in der Ordnerliste der Einstellungen standen dadurch
                                ' Zeilen fuer Immich und Nextcloud (Nutzerbefund). Ueberwachen
                                ' laesst sich so ein Ordner nicht, und "Aufraeumen" haette die
                                ' Bewertungen und Stichwoerter der Serverbilder mitgenommen.
                                If IsServerPseudoPath(pfad) Then Continue While
                                ' Und was im Papierkorb oder einem Systemordner liegt, ebenso
                                ' wenig - dieselbe Regel wie beim Schreiben (IsCatalogWritable).
                                If FileOperationPolicy.IsTrashOrSystemFolder(pfad) Then Continue While
                                Dim ordner = Path.GetDirectoryName(pfad)
                                If String.IsNullOrEmpty(ordner) Then Continue While
                                Dim anzahl = 0
                                result.TryGetValue(ordner, anzahl)
                                result(ordner) = anzahl + 1
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetCatalogFolderCounts", ex)
            End Try
            Return result
        End Function

        ' ORDNERPFADE ALS LIKE-MUSTER.
        ' In SQLite steht "%" fuer beliebig viele Zeichen und "_" fuer genau eines. In einem
        ' Ordnernamen sind beide voellig normal, und unmaskiert wirken sie als Platzhalter: der
        ' Ordner "100_Fotos" traf damit auch "100aFotos". Beim Lesen ist das eine zu grosse
        ' Ergebnismenge, beim Aufraeumen loescht es die Zeilen fremder Ordner mit.
        ' SQLite kennt von sich aus KEIN Fluchtzeichen - es muss dem Befehl mit ESCAPE genannt
        ' werden, sonst bleibt der Rueckstrich ein gewoehnliches Zeichen und nichts ist gewonnen.

        Private Const LikeEscapeClause As String = " ESCAPE '\'"

        ''' <summary>Maskiert die LIKE-Platzhalter in einem Pfad. Der Rueckstrich zuerst: sonst
        ''' verdoppelt der naechste Schritt die gerade gesetzten Fluchtzeichen mit.</summary>
        Private Shared Function EscapeLikeValue(value As String) As String
            Return If(value, "").
                Replace("\", "\\").
                Replace("%", "\%").
                Replace("_", "\_")
        End Function

        ''' <summary>Haelt JEDEN schreibenden Hintergrundlauf an, bevor am Katalog geloescht wird.
        '''
        ''' ZWEI Laeufe schreiben hinein, und beide muessen stehen: der Katalogindex fuellt
        ''' ImageMeta, die Gesichtssuche Face und ScannedImage. Angehalten wurde bisher nur der
        ''' erste - ein nebenher laufender Gesichtsdurchlauf legte nach dem Loeschen seine Zeilen
        ''' wieder an, und der Katalog war hinterher nicht leer, sondern halb gefuellt.
        '''
        ''' BEIDE werden angehalten, auch wenn der erste schon scheitert: ein Lauf, der weiterlaeuft,
        ''' weil ein anderer nicht anhielt, ist genau der Zustand, den diese Funktion verhindern
        ''' soll. Deshalb kein AndAlso ueber die beiden Aufrufe.
        '''
        ''' Steht einer danach immer noch, wird NICHT geloescht - dieselbe Entscheidung wie bei
        ''' <c>ClearAllFaces</c>. Ein halb geleerter Katalog sieht aus wie ein voller, und was die
        ''' Gesichtssuche wieder hineinschreibt, kostete Stunden; lieber gar nicht als halb.</summary>
        ''' <param name="quelle">Woher der Aufruf kommt - steht so im Protokoll.</param>
        ''' <returns>True, wenn nichts mehr laeuft und geloescht werden darf.</returns>
        Friend Shared Function StopBackgroundWriters(quelle As String) As Boolean
            Dim indexSteht = CatalogIndexRunner.RequestStopAndWait()
            Dim gesichterStehen = FaceScanRunner.RequestStopAndWait()
            If indexSteht AndAlso gesichterStehen Then Return True
            DiagnosticLogService.LogAlways(quelle,
                "Nicht geleert: " &
                If(indexSteht, "", "der Katalogindex steht noch") &
                If(Not indexSteht AndAlso Not gesichterStehen, " und ", "") &
                If(gesichterStehen, "", "der Gesichtsdurchlauf steht noch"))
            Return False
        End Function

        ''' <summary>Die volle Klammer fuer einen loeschenden Weg: erst die Sperre gegen das ANDERE
        ''' Fenster, dann der Halt der Laeufe im EIGENEN. Beides ist noetig - der Halt sieht einen
        ''' fremden Prozess nicht, und die Sperre haelt einen Lauf im eigenen Fenster nicht an.
        '''
        ''' Nothing heisst: nicht loeschen. Der Aufrufer gibt die Klammer frei, sobald er fertig ist;
        ''' geschachtelte Aufrufe zaehlen nur mit (siehe BackgroundRunLock.TryEnterCleanup).</summary>
        Friend Shared Function TryBeginCleanup(quelle As String) As BackgroundRunLock
            Dim klammer = BackgroundRunLock.TryEnterCleanup()
            If klammer Is Nothing Then
                DiagnosticLogService.LogAlways(quelle, "Nicht geleert: ein Hintergrundlauf haelt die Sperre")
                Return Nothing
            End If
            If StopBackgroundWriters(quelle) Then Return klammer
            klammer.Dispose()
            Return Nothing
        End Function

        ''' <summary>Vergisst alles, was der Katalog ueber einen Ordner weiss: Aufnahmedaten,
        ''' Ortsnamen, gefundene Gesichter und den Vermerk, dass er durchsucht wurde.
        '''
        ''' NICHT die Bilder - die Dateien bleiben unangetastet. Und nicht Bewertung, Favorit,
        ''' Etikett oder Stichworte... doch, auch die: sie stehen in derselben Zeile. Deshalb ist das
        ''' eine ausdrueckliche Handlung mit eigenem Knopf und keine Nebenwirkung von irgendetwas.
        ''' Was in einer Beistelldatei liegt, kommt beim naechsten Einlesen zurueck.
        '''
        ''' Die GESICHTER muessen mit: sie zeigen ueber den Pfad auf Bilder, die der Katalog nicht
        ''' mehr kennt. Bleiben sie stehen, zaehlen Personen weiter Bilder mit, die verschwunden
        ''' sind. Gruppen, die dadurch leer und namenlos zurueckbleiben, verschwinden ebenfalls.</summary>
        ''' <returns>Wie viele Katalogzeilen entfernt wurden.</returns>
        Public Function DeleteFolderCatalogData(folderPath As String) As Integer
            If String.IsNullOrWhiteSpace(folderPath) Then Return 0
            ' Wie beim Leeren des ganzen Katalogs: ein laufender Schreiblauf schriebe sonst weiter,
            ' und gerade der Ordner, den jemand aufraeumt, kann der sein, in dem er gerade steckt.
            ' Eine Angabe, die noch in die Begleitdateien soll, liest dabei den Katalog: ohne Zeile stuende
            ' dort danach nichts mehr.
            CatalogFileBatch.WaitIdle()
            Dim klammer = TryBeginCleanup("Library.DeleteFolderCatalogData")
            If klammer Is Nothing Then Return 0
            Using klammer
                Return DeleteFolderCatalogDataLocked(folderPath)
            End Using
        End Function

        ''' <summary>Die Loeschungen selbst. Getrennt, damit die Klammer EINE Zeile bleibt und der
        ''' Rumpf nicht um eine Ebene einrueckt - dieselbe Bauform wie bei PsdImportService.</summary>
        Private Function DeleteFolderCatalogDataLocked(folderPath As String) As Integer
            ' Maskiert, sonst raeumt "100_Fotos" auch bei "100aFotos" auf - siehe EscapeLikeValue.
            Dim prefix = EscapeLikeValue(PathKey(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) &
                                         Path.DirectorySeparatorChar) & "%"
            Dim removed = 0
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Face WHERE FilePath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM ScannedImage WHERE FilePath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM AiImageTag WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          "; DELETE FROM AiTagScan WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          "; DELETE FROM ImportFile WHERE FilePath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM ImageMeta WHERE FilePath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        removed = cmd.ExecuteNonQuery()
                    End Using
                    ' Der Vermerk des Abgleichs mit den XMP-Beistelldateien (LibraryServiceXmpMarks.vb):
                    ' ohne Katalogzeile beginnt der Abgleich wieder mit dem ersten Blick.
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM XmpMarkSync WHERE SidecarPath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText =
                            "DELETE FROM Person WHERE Name='' AND IsUnknownBin=0 " &
                            "AND NOT EXISTS(SELECT 1 FROM Face WHERE Face.PersonId = Person.Id)"
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                End Using
            End Using
            InvalidateAiTagPresence()
            Return removed
        End Function

        ''' <summary>Denselben Schnitt fuer den GANZEN Katalog. Nicht als Schleife ueber die
        ''' Ordnerliste gebaut, sondern als ein Satz Loeschungen: die Liste zeigt nur, was gerade
        ''' bekannt ist, und ein Ordner, dessen Bilder nicht mehr am Platz liegen, faellt aus ihr
        ''' heraus - seine Zeilen blieben sonst zurueck. "Alles" soll auch alles heissen.
        '''
        ''' Personen fallen hier vollstaendig weg, auch benannte: ohne Gesichter zaehlt jede Gruppe
        ''' null Bilder, und leere Gruppen sollen nirgends auftauchen.
        '''
        ''' HAELT ZUERST JEDEN SCHREIBENDEN LAUF AN - Katalogindex UND Gesichtssuche, siehe
        ''' <see cref="StopBackgroundWriters"/>. Faellt das Leeren mitten in einen Lauf, schreibt der
        ''' danach weiter, und der Katalog waere hinterher nicht leer, sondern halb gefuellt.</summary>
        ''' <returns>Wie viele Katalogzeilen entfernt wurden. Null auch dann, wenn nicht geloescht
        ''' wurde, weil ein Lauf nicht anzuhalten war - der Grund steht im Protokoll.</returns>
        Public Function DeleteAllCatalogData() As Integer
            CatalogFileBatch.WaitIdle()
            Dim klammer = TryBeginCleanup("Library.DeleteAllCatalogData")
            If klammer Is Nothing Then Return 0
            Using klammer
                Return DeleteAllCatalogDataLocked()
            End Using
        End Function

        Private Function DeleteAllCatalogDataLocked() As Integer
            Dim removed = 0
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Face; DELETE FROM Person; DELETE FROM ScannedImage;" &
                                          "DELETE FROM AiImageTag; DELETE FROM AiTagScan; DELETE FROM XmpMarkSync;" &
                                          "DELETE FROM ImportFile; DELETE FROM ImportRun;"
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM ImageMeta"
                        removed = cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                End Using
            End Using
            InvalidateAiTagPresence()
            Return removed
        End Function

        ''' <summary>Raeumt die Katalogzeilen weg, deren Datei es nicht mehr gibt, und gibt die Anzahl
        ''' geloeschter Eintraege zurueck.
        '''
        ''' <param name="progress">Wird waehrend des Pruefens gerufen, mit erledigten und gesamten
        ''' Zeilen. Die teure Stelle ist das <c>File.Exists</c> je Zeile: bei einem Bestand auf einem
        ''' Netzlaufwerk dauert das Minuten, und ohne Meldung sieht die Anwendung dabei aus, als tue
        ''' sie nichts (Nutzerbefund).</param>
        ''' <param name="token">Abbruch. Er wirkt NUR waehrend des Pruefens - ab dem Loeschen laeuft
        ''' der Durchgang zu Ende, denn ein halb geraeumter Katalog waere schlimmer als ein voller.
        ''' Wer waehrend des Pruefens abbricht, hat nichts geloescht.</param>
        ''' <param name="confirmUnreachable">Fuer Eintraege auf einem Datentraeger, der gerade nicht
        ''' erreichbar ist (<see cref="VolumePresence"/>): wird JE DATENTRAEGER gerufen, mit seinem
        ''' Einhaengeort und der Zahl der Eintraege, und entscheidet, ob sie trotzdem entfernt
        ''' werden. Ohne Rueckfrage bleiben sie stehen - eine nicht eingehaengte Platte sieht fuer
        ''' File.Exists aus wie lauter geloeschte Fotos.</param>
        ''' <param name="keptUnreachable">Nimmt auf, wie viele Eintraege auf diese Weise stehen
        ''' geblieben sind. Eine Box und kein ByRef, damit der Aufruf ohne sie auch aus C# geht.</param></summary>
        Public Function PurgeOrphanedRecords(Optional progress As Action(Of Integer, Integer) = Nothing,
                                             Optional token As CancellationToken = Nothing,
                                             Optional confirmUnreachable As Func(Of String, Integer, Boolean) = Nothing,
                                             Optional keptUnreachable As StrongBox(Of Integer) = Nothing) As Integer
            ' Auch hier gilt: erst die Schreiblaeufe anhalten. Er sammelt die verwaisten Pfade in
            ' einem Durchgang und loescht sie danach - was ein Lauf dazwischen anlegt, faellt sonst
            ' entweder mit weg oder erscheint gleich wieder.
            Dim kept = 0
            CatalogFileBatch.WaitIdle()
            Dim klammer = TryBeginCleanup("Library.PurgeOrphanedRecords")
            If klammer Is Nothing Then Return 0
            Using klammer
                Dim removed = PurgeOrphanedRecordsLocked(progress, token, confirmUnreachable, kept)
                If keptUnreachable IsNot Nothing Then keptUnreachable.Value = kept
                Return removed
            End Using
        End Function

        ''' <summary>ZAEHLT die Katalogeintraege unter den angegebenen Ordnern, deren Datei es nicht
        ''' mehr gibt. Sie loescht NICHTS.
        '''
        ''' Gedacht fuer den Indexlauf: der weiss hinterher, wie viele Zeilen ins Leere zeigen, und
        ''' sagt es. Geloescht wird weiter nur auf Ansage, ueber "Datenbank bereinigen" - eine
        ''' Bewertung und ein Stichwort sind Handarbeit, und ein Ordner kann auch nur voruebergehend
        ''' fehlen, etwa wenn eine Platte nicht eingehaengt ist.
        '''
        ''' Auf die Ordner eingegrenzt und nicht ueber den ganzen Katalog: der Lauf hat nur diese
        ''' Ordner angesehen, und ueber alles andere kann er nichts sagen.
        '''
        ''' Eintraege auf einem Datentraeger, der gerade nicht erreichbar ist, zaehlen NICHT mit
        ''' (<see cref="VolumePresence"/>): sie fehlen nicht, sie sind nur nicht da.</summary>
        ''' <param name="orphanPaths">Nimmt, wenn gesetzt, die Pfade der gezaehlten Eintraege auf.
        ''' Fuer das Diagnoseprotokoll des Katalogindex: die Zahl allein sagt nicht, wo man suchen
        ''' soll.</param>
        Public Function CountOrphanedRecordsUnder(folders As IReadOnlyList(Of String),
                                                  Optional filesSeenByIndex As ISet(Of String) = Nothing,
                                                  Optional orphanPaths As List(Of String) = Nothing) As Integer
            If folders Is Nothing OrElse folders.Count = 0 Then Return 0
            Dim orphans = 0
            Dim volumes = VolumePresence.Snapshot()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Dim seenMounts = ReadSeenMounts(conn)
                Dim seen As New HashSet(Of String)(PathIdentity.Comparer)
                For Each folder In folders
                    If String.IsNullOrWhiteSpace(folder) Then Continue For
                    ' Maskiert und mit Trennzeichen, genau wie beim ordnerweisen Loeschen: sonst
                    ' zaehlte "100_Fotos" auch die Zeilen von "100aFotos" mit.
                    Dim prefix = EscapeLikeValue(PathKey(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) &
                                                 Path.DirectorySeparatorChar) & "%"
                    Using cmd = conn.CreateCommand()
                        ' Dieselben Tabellen wie beim Aufraeumen: ein Bild kann nur einen
                        ' Gesichtsscan ODER nur eine KI-Analyse haben und dann keine Zeile in
                        ' ImageMeta besitzen.
                        cmd.CommandText = "SELECT FilePath FROM ImageMeta WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM Face WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM ScannedImage WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM AiImageTag WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM AiTagScan WHERE FilePath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                Dim p = reader.GetString(0)
                                ' Zwei eingetragene Ordner koennen ueber Verweise auf denselben
                                ' Bestand zeigen - ohne diese Liste zaehlte dieselbe Zeile zweimal.
                                If Not seen.Add(p) Then Continue While
                                If IsServerPseudoPath(p) Then Continue While
                                ' A completed enumeration already proved that this image exists.
                                ' Avoid a second network metadata roundtrip for every unchanged row.
                                If filesSeenByIndex IsNot Nothing AndAlso filesSeenByIndex.Contains(p) Then Continue While
                                If IsOrphaned(p, volumes, seenMounts, False, Nothing) Then
                                    orphans += 1
                                    orphanPaths?.Add(p)
                                End If
                            End While
                        End Using
                    End Using
                Next
            End Using
            Return orphans
        End Function

        ''' <summary>In welchen Tabellen die uebergebenen Pfade Zeilen haben, als Anzahl je Tabelle.
        ''' Dieselben Tabellen wie beim Zaehlen und Aufraeumen der Eintraege ohne Datei. Nur fuer das
        ''' Diagnoseprotokoll: ein Eintrag nur aus der Gesichtssuche oder nur aus der Bilderkennung
        ''' hat eine andere Herkunft als eine Zeile des Katalogs.</summary>
        Public Function CountRowsPerTable(paths As IReadOnlyList(Of String)) As List(Of KeyValuePair(Of String, Integer))
            Dim result As New List(Of KeyValuePair(Of String, Integer))()
            If paths Is Nothing OrElse paths.Count = 0 Then Return result
            Const BlockSize As Integer = 500
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                For Each table In {"ImageMeta", "Face", "ScannedImage", "AiImageTag", "AiTagScan"}
                    Dim count = 0
                    For start = 0 To paths.Count - 1 Step BlockSize
                        Dim block = paths.Skip(start).Take(BlockSize).ToList()
                        Using cmd = conn.CreateCommand()
                            Dim names = block.Select(Function(p, i) "$p" & i.ToString(CultureInfo.InvariantCulture)).ToList()
                            ' Der Tabellenname kommt nur aus der festen Liste oben.
                            cmd.CommandText = $"SELECT COUNT(DISTINCT FilePath) FROM {table} WHERE FilePath IN ({String.Join(",", names)})"
                            For i = 0 To block.Count - 1
                                cmd.Parameters.AddWithValue(names(i), block(i))
                            Next
                            count += Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                        End Using
                    Next
                    If count > 0 Then result.Add(New KeyValuePair(Of String, Integer)(table, count))
                Next
            End Using
            Return result
        End Function

        ''' <summary>Verwaist ist nur, was NACHWEISLICH fehlt. File.Exists sagt auch Nein, wenn der Ordner
        ''' kein Leserecht gibt oder das Laufwerk ausgehaengt ist; dann nennt <paramref name="unprovenRoot"/>
        ''' den Ort fuer die Rueckfrage (<see cref="VolumePresence.UnprovenRootOf"/>).</summary>
        Private Shared Function IsOrphaned(key As String, volumes As VolumePresence, seenMounts As IReadOnlyCollection(Of String),
                                           askForEmptyFolder As Boolean, ByRef unprovenRoot As String) As Boolean
            unprovenRoot = ""
            If RawSidecarService.VariantExists(key) Then Return False
            Dim file = VariantKey.FileOf(key)
            If IO.File.Exists(file) Then Return RawSidecarService.VariantProvablyMissing(key)
            unprovenRoot = volumes.UnprovenRootOf(file, seenMounts, askForEmptyFolder)
            Return unprovenRoot.Length = 0
        End Function

        Private Function PurgeOrphanedRecordsLocked(progress As Action(Of Integer, Integer),
                                                    token As CancellationToken,
                                                    confirmUnreachable As Func(Of String, Integer, Boolean),
                                                    ByRef keptUnreachable As Integer) As Integer
            Dim orphans As New List(Of String)()
            ' Fehlende Dateien auf nicht erreichbaren Datentraegern, je Einhaengeort. Sie gehen erst
            ' nach der Rueckfrage zu den verwaisten, Laufwerk fuer Laufwerk.
            Dim unreachable As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            Dim volumes = VolumePresence.Snapshot()
            RememberMounts(volumes)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Dim seenMounts = ReadSeenMounts(conn)

                ' ERST DIE PFADE HOLEN, DANN PRUEFEN. Die Abfrage ist schnell, das File.Exists je
                ' Zeile ist es nicht - und nur mit der vorher bekannten Gesamtzahl laesst sich ein
                ' Anteil melden. Ueber den offenen Leser zu pruefen hiesse ausserdem, ihn ueber
                ' Minuten offen zu halten, waehrend das Netzlaufwerk antwortet.
                Dim allPaths As New List(Of String)()
                Using cmd = conn.CreateCommand()
                    ' AUS ALLEN Tabellen, die auf einen Pfad zeigen. Ein Bild, ueber das nur die
                    ' Gesichtssuche oder nur die KI-Analyse gelaufen ist, steht nicht zwingend in
                    ' ImageMeta. Ueber diese Tabelle allein blieben seine Nebendaten für immer.
                    cmd.CommandText = "SELECT FilePath FROM ImageMeta " &
                                      "UNION SELECT FilePath FROM Face " &
                                      "UNION SELECT FilePath FROM ScannedImage " &
                                      "UNION SELECT FilePath FROM AiImageTag " &
                                      "UNION SELECT FilePath FROM AiTagScan"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            allPaths.Add(reader.GetString(0))
                        End While
                    End Using
                End Using

                Dim checkedCount = 0
                progress?.Invoke(0, allPaths.Count)
                For Each p In allPaths
                    If token.IsCancellationRequested Then Return 0
                    checkedCount += 1
                    ' Serverbilder stehen unter einem Pseudo-Pfad und liegen auf KEINER
                    ' Platte - File.Exists ist fuer sie immer False. Ohne diese Ausnahme
                    ' raeumt "Verwaiste Eintraege entfernen" jede Bewertung, jedes Stichwort
                    ' und jede Personenzuordnung zu einem Nextcloud- oder Immich-Bild weg.
                    If IsServerPseudoPath(p) Then
                        progress?.Invoke(checkedCount, allPaths.Count)
                        Continue For
                    End If
                    ' Was im Papierkorb liegt, kommt seit dem Riegel in SetExifData nicht
                    ' mehr herein - aus der Zeit davor stehen aber noch Zeilen da, und die
                    ' Datei EXISTIERT ja, faellt also nicht unter "verwaist". Hier ist der
                    ' benannte Ort zum Aufraeumen: der Nutzer hat ihn angeklickt, es
                    ' geschieht nichts still nebenbei. Dasselbe fuer Zeilen aus einem
                    ' Systemordner ("@eaDir", "#snapshot"), die ein Lauf vor dem Riegel dort
                    ' aufgenommen hat, und fuer die Hilfsdateien von macOS ("._IMG_0001.JPG").
                    If FileOperationPolicy.IsTrashOrSystemFolder(p) OrElse MediaFileTypes.IsMacCompanion(p) Then
                        orphans.Add(p)
                        progress?.Invoke(checkedCount, allPaths.Count)
                        Continue For
                    End If
                    ' Die Zeile einer zusaetzlichen Variante ist verwaist, wenn die Datei fehlt ODER
                    ' die Variante in ihrer Begleitdatei nicht mehr steht.
                    Dim root = ""
                    If IsOrphaned(p, volumes, seenMounts, True, root) Then
                        orphans.Add(p)
                    ElseIf root.Length > 0 Then
                        Dim list As List(Of String) = Nothing
                        If Not unreachable.TryGetValue(root, list) Then
                            list = New List(Of String)()
                            unreachable(root) = list
                        End If
                        list.Add(p)
                    End If
                    progress?.Invoke(checkedCount, allPaths.Count)
                Next

                ' JE LAUFWERK EINE FRAGE: das eine kann bewusst abgeschafft sein, das andere liegt nur
                ' gerade in der Schublade. Wer abbricht, waehrend die Fragen stehen, hat nichts geloescht.
                For Each entry In unreachable.OrderBy(Function(e) e.Key, StringComparer.Ordinal)
                    If token.IsCancellationRequested Then Return 0
                    Dim remove = confirmUnreachable IsNot Nothing AndAlso confirmUnreachable(entry.Key, entry.Value.Count)
                    If remove Then
                        orphans.AddRange(entry.Value)
                        ' Bewusst aufgegeben: nach diesem Ort wird nicht noch einmal gefragt.
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText = "DELETE FROM SeenMount WHERE Root=$r"
                            cmd.Parameters.AddWithValue("$r", entry.Key)
                            cmd.ExecuteNonQuery()
                        End Using
                    Else
                        keptUnreachable += entry.Value.Count
                    End If
                Next
                If token.IsCancellationRequested Then Return 0

                DeleteImportRows(conn, orphans)
                DeleteRowsForPaths(conn, orphans)
                orphans.AddRange(Enumerable.Repeat("", DeleteEmptyUnnamedPeople(conn)))
            End Using
            Return orphans.Count
        End Function

        ''' <summary>Entfernt die Zeilen der uebergebenen Pfade aus ALLEN Tabellen, die auf einen
        ''' Pfad zeigen. Der eine Loeschweg fuer "Datenbank bereinigen" und fuer die Zeilen aus
        ''' Systemordnern, die der Katalogindex selbst wegraeumt
        ''' (<see cref="RemoveSystemFolderRecordsUnder"/>).
        '''
        ''' Dieselbe Reihenfolge wie in DeleteFolderCatalogDataLocked. Frueher stand hier nur
        ''' ImageMeta: die Gesichter eines geloeschten Bildes blieben stehen, und weil
        ''' GetPersonImageCount ueber die Face-Tabelle zaehlt, zeigte die Personenwand weiter Bilder
        ''' mit, die es nicht mehr gab. Das Aufraeumen namenloser Personen
        ''' (<see cref="DeleteEmptyUnnamedPeople"/>) griff aus demselben Grund nicht: ihre Gesichter
        ''' existierten ja noch.</summary>
        Private Sub DeleteRowsForPaths(conn As SqliteConnection, paths As IReadOnlyCollection(Of String))
            If paths Is Nothing OrElse paths.Count = 0 Then Return
            Using transaction = conn.BeginTransaction()
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = transaction
                    cmd.CommandText = "DELETE FROM Face WHERE FilePath=$p;" &
                                      "DELETE FROM ScannedImage WHERE FilePath=$p;" &
                                      "DELETE FROM AiImageTag WHERE FilePath=$p;" &
                                      "DELETE FROM AiTagScan WHERE FilePath=$p;" &
                                      "DELETE FROM ImageMeta WHERE FilePath=$p"
                    Dim pParam = cmd.Parameters.Add("$p", SqliteType.Text)
                    For Each p In paths
                        pParam.Value = p
                        cmd.ExecuteNonQuery()
                    Next
                End Using
                ' Der Vermerk des Abgleichs mit den XMP-Beistelldateien (LibraryServiceXmpMarks.vb).
                DeleteXmpMarkSyncForImages(conn, transaction, paths)
                transaction.Commit()
            End Using
            InvalidateAiTagPresence()
        End Sub

        ''' <summary>Gruppen ohne ein einziges Gesicht. Sie entstehen im Betrieb: beim Verschmelzen
        ''' zweier Namen, beim Verschieben eines Gesichts, bei einem erneuten Durchlauf ueber ein
        ''' geaendertes Bild, beim Wegraeumen von Zeilen. Zurueck bleibt eine Person, die auf nichts
        ''' mehr zeigt - in der Personenwand eine Kachel ohne Bild und mit "0 Bilder".
        '''
        ''' Ein NAME bleibt trotzdem verschont: er ist Handarbeit, und wer gerade alle Bilder einer
        ''' benannten Person geloescht hat, will den Namen vielleicht behalten. Dieser Fall wird in
        ''' der Wand ausgeblendet, nicht geloescht.</summary>
        ''' <returns>Wie viele Personen entfernt wurden.</returns>
        Private Shared Function DeleteEmptyUnnamedPeople(conn As SqliteConnection) As Integer
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "DELETE FROM Person WHERE Name='' AND IsUnknownBin=0 " &
                    "AND NOT EXISTS(SELECT 1 FROM Face WHERE Face.PersonId = Person.Id)"
                Return cmd.ExecuteNonQuery()
            End Using
        End Function

        ''' <summary>Entfernt die Katalogzeilen unter den angegebenen Ordnern, deren Pfad durch einen
        ''' Systemordner von NAS oder Betriebssystem fuehrt (FileOperationPolicy.IsInSystemFolder:
        ''' "@eaDir", "#snapshot", "#recycle" ...), samt Gesichtern, Bilderkennung und namenlos leer
        ''' gewordenen Personen. Ueber denselben Loeschweg wie "Datenbank bereinigen"
        ''' (<see cref="DeleteRowsForPaths"/>). Die Dateien bleiben unberuehrt.
        '''
        ''' Gerufen vom Katalogindex nach einem vollstaendigen Lauf, OHNE Rueckfrage und ohne die
        ''' Klammer von TryBeginCleanup: der Lauf ist selbst der Schreiber, die Klammer hielte ihn
        ''' an. BEWUSSTE AUSNAHME von der Regel "geloescht wird nur auf Ansage", die fuer Eintraege
        ''' ohne Datei und fuer den Papierkorb weiter gilt: in einem Systemordner liegen nie echte
        ''' Fotos, sondern Vorschauen und Schnappschuesse des Systems, und eine nicht eingehaengte
        ''' Platte sieht nicht wie ein Systemordner aus. Papierkoerbe (FileOperationPolicy.
        ''' IsTrashFolder, auch "#recycle" und "@Recycle" der NAS) und Mediatheken von macOS
        ''' (IsInPhotoLibrary) bleiben davon ausgenommen: dort liegen echte Fotos.
        '''
        ''' Dasselbe fuer die Hilfsdateien von macOS (MediaFileTypes.IsMacCompanion): auch sie sind nie
        ''' Fotos, und ihre Zeilen stammen aus Laeufen, die sie noch fuer Bilder hielten.
        '''
        ''' Auf die Ordner eingegrenzt wie <see cref="CountOrphanedRecordsUnder"/>: der Lauf hat nur
        ''' sie angesehen.</summary>
        ''' <returns>Wie viele Bildpfade entfernt wurden.</returns>
        Public Function RemoveSystemFolderRecordsUnder(folders As IReadOnlyList(Of String)) As Integer
            If folders Is Nothing OrElse folders.Count = 0 Then Return 0
            Dim doomed As New List(Of String)()
            Dim seen As New HashSet(Of String)(StringComparer.Ordinal)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                For Each folder In folders
                    If String.IsNullOrWhiteSpace(folder) Then Continue For
                    ' Maskiert und mit Trennzeichen, wie beim Zaehlen der Eintraege ohne Datei.
                    Dim prefix = EscapeLikeValue(PathKey(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) &
                                                 Path.DirectorySeparatorChar) & "%"
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FilePath FROM ImageMeta WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM Face WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM ScannedImage WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM AiImageTag WHERE FilePath LIKE $p" & LikeEscapeClause &
                                          " UNION SELECT FilePath FROM AiTagScan WHERE FilePath LIKE $p" & LikeEscapeClause
                        cmd.Parameters.AddWithValue("$p", prefix)
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                Dim p = reader.GetString(0)
                                If IsServerPseudoPath(p) Then Continue While
                                ' Ein Papierkorb ("#recycle", ".Trash-1000") ist auch ein Systemordner,
                                ' bleibt aber bei der Ansage-Regel: dort liegen echte, weggeworfene Fotos.
                                If FileOperationPolicy.IsTrashFolder(p) OrElse FileOperationPolicy.IsInPhotoLibrary(p) Then Continue While
                                If (FileOperationPolicy.IsInSystemFolder(p) OrElse MediaFileTypes.IsMacCompanion(p)) AndAlso seen.Add(p) Then doomed.Add(p)
                            End While
                        End Using
                    End Using
                Next
                If doomed.Count = 0 Then Return 0
                DeleteRowsForPaths(conn, doomed)
                DeleteEmptyUnnamedPeople(conn)
            End Using
            Return doomed.Count
        End Function

        ''' <summary>Schreibt gespeicherte Kameranamen auf die Form von
        ''' <see cref="ExifService.ComposeCameraName"/> um (Leerzeichen zusammengefasst, keine doppelte
        ''' Marke). Ohne das stuende die alte Schreibweise neben der neuen in Filtern und Suche, bis
        ''' jede Datei neu gelesen ist. Liest nur die verschiedenen Namen, das sind wenige; ist alles
        ''' umgeschrieben, aendert ein weiterer Lauf nichts.</summary>
        ''' <returns>Wie viele Zeilen umgeschrieben wurden.</returns>
        Public Function NormalizeCameraNames() As Integer
            Dim changes As New Dictionary(Of String, String)(StringComparer.Ordinal)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT DISTINCT Camera FROM ImageMeta WHERE Camera IS NOT NULL AND Camera <> ''"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            Dim stored = reader.GetString(0)
                            Dim normalized = ExifService.NormalizeStoredCameraName(stored)
                            If Not String.Equals(stored, normalized, StringComparison.Ordinal) Then changes(stored) = normalized
                        End While
                    End Using
                End Using
                If changes.Count = 0 Then Return 0
                Dim rows = 0
                Using tx = conn.BeginTransaction()
                    For Each change In changes
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "UPDATE ImageMeta SET Camera = $new WHERE Camera = $old"
                            cmd.Parameters.AddWithValue("$new", change.Value)
                            cmd.Parameters.AddWithValue("$old", change.Key)
                            rows += cmd.ExecuteNonQuery()
                        End Using
                    Next
                    tx.Commit()
                End Using
                Return rows
            End Using
        End Function

        ''' <summary>Entfernt die Katalogzeilen aus versteckten Ordnern (<paramref name="isHidden"/>,
        ''' in der Anwendung FileOperationPolicy.IsInHiddenFolderOnDisk) samt Gesichtern,
        ''' Bilderkennung und namenlos leer gewordenen Personen. Gerufen beim Start, solange
        ''' "Versteckte Ordner anzeigen" aus ist (HiddenFolderCleanup).
        '''
        ''' EIGENE ANGABEN BLEIBEN: eine Zeile mit Favorit, Bewertung, Stichwoertern, Farbetikett
        ''' oder Markierung und ein Bild mit einem benannten, von Hand zugeordneten oder
        ''' gezeichneten Gesicht werden nicht angefasst. Das ist Handarbeit, und nach dem Einschalten
        ''' des Schalters steht sie wieder da. Weg kommt, was ein Blick in den Ordner angelegt hat.
        '''
        ''' Ohne die Klammer von TryBeginCleanup: der Aufrufer haelt BackgroundRunLock selbst, und
        ''' anhalten soll das Aufraeumen niemanden.</summary>
        ''' <returns>Wie viele Bildpfade entfernt wurden.</returns>
        ''' <param name="keepOwnData">False fuer den Datenordner von FerrumPix: dort liegen nie Fotos,
        ''' jede Zeile kam aus einem irrtuemlichen Durchlauf und geht ganz.</param>
        Public Function RemoveHiddenFolderRecords(isHidden As Func(Of String, Boolean),
                                                  Optional keepOwnData As Boolean = True) As Integer
            If isHidden Is Nothing Then Return 0
            Dim doomed As New List(Of String)()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Dim candidates As New List(Of String)()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT FilePath FROM ImageMeta UNION SELECT FilePath FROM Face" &
                                      " UNION SELECT FilePath FROM ScannedImage UNION SELECT FilePath FROM AiImageTag" &
                                      " UNION SELECT FilePath FROM AiTagScan"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If reader.IsDBNull(0) Then Continue While
                            Dim p = reader.GetString(0)
                            If IsServerPseudoPath(p) Then Continue While
                            If isHidden(p) Then candidates.Add(p)
                        End While
                    End Using
                End Using
                If candidates.Count = 0 Then Return 0

                Dim kept As New HashSet(Of String)(StringComparer.Ordinal)
                If keepOwnData Then
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "SELECT FilePath FROM ImageMeta WHERE IsFavorite<>0 OR Rating<>0 OR IFNULL(Tags,'')<>''" &
                            " OR IFNULL(ColorLabel,'')<>'' OR PickState<>0" &
                            " UNION SELECT f.FilePath FROM Face f LEFT JOIN Person p ON p.Id = f.PersonId" &
                            " WHERE f.IsManual<>0 OR f.IsDrawn<>0 OR IFNULL(p.Name,'')<>''"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                If Not reader.IsDBNull(0) Then kept.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End If

                For Each p In candidates
                    If Not kept.Contains(p) Then doomed.Add(p)
                Next
                If doomed.Count = 0 Then Return 0
                DeleteRowsForPaths(conn, doomed)
                DeleteEmptyUnnamedPeople(conn)
            End Using
            Return doomed.Count
        End Function

    End Class

    ''' <summary>Was <see cref="LibraryService.AttributesChanged"/> meldet: die Pfade und der neue
    ''' Wert der EINEN geaenderten Angabe; die anderen bleiben Nothing. Der Wert reist mit, damit
    ''' wer die Elemente im Speicher nachzieht, nicht je Bild den Katalog fragen muss: bei einer
    ''' Sammelbewertung ueber tausende Bilder stuende sonst der UI-Faden.</summary>
    Public NotInheritable Class CatalogAttributeChange
        Public Sub New(paths As IEnumerable(Of String))
            Me.Paths = If(paths, Enumerable.Empty(Of String)()).ToList()
        End Sub

        Public ReadOnly Property Paths As IReadOnlyList(Of String)
        Public Property Rating As Integer?
        Public Property IsFavorite As Boolean?
        ''' <summary>Leer heisst "kein Etikett", Nothing heisst "nicht geaendert".</summary>
        Public Property ColorLabel As String
        Public Property PickState As Integer?
        ''' <summary>Die ganze neue Stichwortliste, Nothing heisst "nicht geaendert".</summary>
        Public Property Tags As IReadOnlyList(Of String)
    End Class

End Namespace
