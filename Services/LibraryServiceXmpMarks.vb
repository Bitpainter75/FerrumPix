Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Was der Abgleich mit einer XMP-Beistelldatei in den Katalog uebernommen hat.
    ''' Nothing heisst je Angabe "nicht angefasst".</summary>
    Public NotInheritable Class XmpMarksTaken
        Public Property Rating As Integer?
        ''' <summary>Das Etikett als Farbwert; Nothing heisst "nicht angefasst".</summary>
        Public Property ColorLabel As String
        Public Property PickState As Integer?

        Public ReadOnly Property Any As Boolean
            Get
                Return Rating.HasValue OrElse ColorLabel IsNot Nothing OrElse PickState.HasValue
            End Get
        End Property
    End Class

    ''' <summary>Bewertung, Etikett und Markierung aus einer XMP-Beistelldatei, die ein anderes
    ''' Programm geaendert hat, auch dann uebernehmen, wenn der Katalog schon einen Wert traegt.
    '''
    ''' DIE REGEL: Je Beistelldatei merkt sich die Tabelle XmpMarkSync, welche drei Angaben die
    ''' Datei beim letzten Abgleich nannte. Nennt sie heute fuer eine Angabe einen ANDEREN Wert,
    ''' hat sie jemand draussen geaendert. Uebernommen wird er, wenn diese Aenderung juenger ist
    ''' als die letzte eigene Aenderung derselben Angabe (ImageMeta.RatingChangedAt,
    ''' ColorLabelChangedAt, PickStateChangedAt, gesetzt nur von Aenderungen des Nutzers, nie von
    ''' einer Uebernahme). Ist die eigene juenger, bleibt der Katalog. Verglichen wird der INHALT und
    ''' nicht nur die Aenderungszeit: ein Programm, das die Datei nur neu schreibt, und jeder
    ''' eigene Schreibvorgang mit den Werten des Katalogs aendern damit nichts.
    '''
    ''' IM ZWEIFEL NICHTS UEBERSCHREIBEN: Kennt die Tabelle eine Beistelldatei noch nicht (erster
    ''' Blick nach dem Update, neu dazugekommen, verschoben), wird nur ihr Stand vermerkt und wie
    ''' bisher nur Leeres gefuellt. Eine Angabe, die in der Datei fehlt, nimmt nichts weg (ein
    ''' fehlendes Etikett kann "entfernt" oder "nie geschrieben" heissen). Eine Bewertung -1 (so
    ''' legen manche Programme "verworfen" ab) uebernimmt nur die Markierung, nie 0 Sterne; vergibt
    ''' dasselbe Programm danach eine Bewertung von 0 oder mehr, ist die Ablehnung wieder
    ''' aufgehoben (RejectLifted, vermerkt in XmpMarkSync.RejectFromRating). Eine Zeit der eigenen
    ''' Aenderung muss mindestens <see cref="ForeignChangeTolerance"/> aelter sein als die fremde;
    ''' fehlt sie, gilt die fremde nur ueber einem leeren Katalogwert oder einem, der dem letzten
    ''' Stand der Datei entspricht (ForeignIsNewer). Die .fpxmp eines anderen Katalogs bringt ihre
    ''' Schreibzeit als Zeit mit (ImportFpxmpCatalogData).
    '''
    ''' EIGENE SCHREIBVORGAENGE: Schreibt FerrumPix in die Beistelldatei, waehrend darin noch eine
    ''' fremde Aenderung steht, die kein Abgleich gesehen hat, haelt
    ''' <see cref="NoteOwnXmpSidecarWrite"/> die Zeit VOR dem eigenen Schreiben fest (PendingAt).
    ''' Sonst gaelte die fremde Angabe mit der Zeit des eigenen Schreibens und schluege eine
    ''' dazwischen gemachte eigene Aenderung.</summary>
    Partial Public Class LibraryService

        Private Shared Sub EnsureXmpMarkSyncTable(conn As SqliteConnection)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "CREATE TABLE IF NOT EXISTS XmpMarkSync (" &
                    "  SidecarPath TEXT PRIMARY KEY," &
                    "  Rating      INTEGER," &
                    "  ColorLabel  TEXT," &
                    "  PickState   INTEGER," &
                    "  PendingAt   TEXT NOT NULL DEFAULT ''" &
                    ")"
                cmd.ExecuteNonQuery()
            End Using
            AddMissingColumns(conn, "XmpMarkSync", XmpMarkSyncColumns)
        End Sub

        ''' <summary>Spalten, die nach der ersten Fassung der Tabelle dazukamen.
        ''' RejectFromRating: die vermerkte Markierung -1 kam allein aus einer Bewertung von -1
        ''' (XmpSidecarData.RejectFromRating).</summary>
        Private Shared ReadOnly XmpMarkSyncColumns As (Name As String, Sql As String)() = {
            ("RejectFromRating", "INTEGER NOT NULL DEFAULT 0")
        }

        ''' <summary>Um so viel muss eine fremde Aenderung juenger sein als die eigene, damit sie
        ''' gilt. Die Zeit der fremden Aenderung ist die Schreibzeit der Beistelldatei, die eigene
        ''' kommt von der Uhr dieses Rechners: auf einer Freigabe (NAS, SMB) geht die Uhr des Servers
        ''' anders, und FAT und exFAT speichern die Schreibzeit nur auf zwei Sekunden genau. Liegen
        ''' beide Zeiten naeher beieinander, ist nicht zu sagen, welche juenger ist, und es bleibt
        ''' beim Katalog.</summary>
        Friend Shared ReadOnly ForeignChangeTolerance As TimeSpan = TimeSpan.FromSeconds(2)

        ''' <summary>Die Zeit einer eigenen Aenderung, wie sie in den *ChangedAt-Spalten steht.</summary>
        Private Shared Function LocalChangeStamp() As String
            Return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Die drei Angaben einer Beistelldatei in der Form, in der sie verglichen und
        ''' vermerkt werden: Nothing heisst "nennt keine".</summary>
        Private Structure XmpMarkValues
            Public Rating As Integer?
            Public ColorLabel As String
            Public PickState As Integer?
            ''' <summary>Die Bewertung ist nur die Ablehnung (-1), keine Sternzahl.</summary>
            Public RatingIsReject As Boolean
            ''' <summary>Die Markierung -1 kommt allein aus der Bewertung -1
            ''' (XmpSidecarData.RejectFromRating).</summary>
            Public RejectFromRating As Boolean

            Public Shared Function From(data As XmpSidecarService.XmpSidecarData) As XmpMarkValues
                Dim result As New XmpMarkValues()
                If data Is Nothing Then Return result
                If data.Rating.HasValue Then result.Rating = Math.Max(0, Math.Min(5, data.Rating.Value))
                If Not String.IsNullOrEmpty(data.ColorLabel) Then result.ColorLabel = data.ColorLabel
                If data.PickState.HasValue AndAlso data.PickState.Value <> 0 Then result.PickState = NormalizePickState(data.PickState.Value)
                result.RatingIsReject = result.Rating.HasValue AndAlso result.Rating.Value = 0 AndAlso
                                        result.PickState.HasValue AndAlso result.PickState.Value = -1
                result.RejectFromRating = data.RejectFromRating AndAlso result.PickState.HasValue AndAlso result.PickState.Value = -1
                Return result
            End Function

            ''' <summary>Der Stand zum Vermerken: ist die Bewertung nur die Ablehnung, bleibt die
            ''' Sternzahl des letzten Abgleichs vermerkt. Die Ablehnung sagt nichts ueber Sterne
            ''' (RatingDiffers sieht sie nicht), und ohne das stuende nach ihr 0, ein vom letzten
            ''' Stand uebernommener Katalogwert gaelte nicht mehr als "folgt der Datei"
            ''' (ForeignIsNewer).</summary>
            Public Function ToRecord(row As XmpMarkSyncRow) As XmpMarkValues
                Dim result = Me
                If RatingIsReject AndAlso row IsNot Nothing Then result.Rating = row.Rating
                Return result
            End Function
        End Structure

        Private NotInheritable Class XmpMarkSyncRow
            Public Rating As Integer?
            Public ColorLabel As String
            Public PickState As Integer?
            Public PendingAt As String = ""
            Public RejectFromRating As Boolean
        End Class

        Private Function ReadXmpMarkSync(conn As SqliteConnection, sidecarKey As String) As XmpMarkSyncRow
            Using cmd = conn.CreateCommand()
                cmd.CommandText = "SELECT Rating, ColorLabel, PickState, PendingAt, RejectFromRating FROM XmpMarkSync WHERE SidecarPath=$k"
                cmd.Parameters.AddWithValue("$k", sidecarKey)
                Using reader = cmd.ExecuteReader()
                    If Not reader.Read() Then Return Nothing
                    Dim row As New XmpMarkSyncRow()
                    If Not reader.IsDBNull(0) Then row.Rating = reader.GetInt32(0)
                    If Not reader.IsDBNull(1) Then
                        Dim label = reader.GetString(1)
                        If label.Length > 0 Then row.ColorLabel = label
                    End If
                    If Not reader.IsDBNull(2) Then row.PickState = reader.GetInt32(2)
                    If Not reader.IsDBNull(3) Then row.PendingAt = reader.GetString(3)
                    If Not reader.IsDBNull(4) Then row.RejectFromRating = reader.GetInt32(4) <> 0
                    Return row
                End Using
            End Using
        End Function

        Private Shared Sub WriteXmpMarkSync(conn As SqliteConnection, sidecarKey As String, values As XmpMarkValues)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "INSERT INTO XmpMarkSync(SidecarPath,Rating,ColorLabel,PickState,PendingAt,RejectFromRating) VALUES($k,$r,$c,$s,'',$x) " &
                    "ON CONFLICT(SidecarPath) DO UPDATE SET Rating=$r,ColorLabel=$c,PickState=$s,PendingAt='',RejectFromRating=$x"
                cmd.Parameters.AddWithValue("$k", sidecarKey)
                cmd.Parameters.AddWithValue("$r", If(values.Rating.HasValue, CObj(values.Rating.Value), DBNull.Value))
                cmd.Parameters.AddWithValue("$c", If(values.ColorLabel IsNot Nothing, CObj(values.ColorLabel), DBNull.Value))
                cmd.Parameters.AddWithValue("$s", If(values.PickState.HasValue, CObj(values.PickState.Value), DBNull.Value))
                cmd.Parameters.AddWithValue("$x", If(values.RejectFromRating, 1, 0))
                cmd.ExecuteNonQuery()
            End Using
        End Sub

        Private Shared Function RatingDiffers(current As XmpMarkValues, row As XmpMarkSyncRow) As Boolean
            Return current.Rating.HasValue AndAlso Not current.RatingIsReject AndAlso Not Nullable.Equals(current.Rating, row.Rating)
        End Function

        Private Shared Function LabelDiffers(current As XmpMarkValues, row As XmpMarkSyncRow) As Boolean
            Return current.ColorLabel IsNot Nothing AndAlso
                   Not String.Equals(current.ColorLabel, If(row.ColorLabel, ""), StringComparison.OrdinalIgnoreCase)
        End Function

        Private Shared Function PickDiffers(current As XmpMarkValues, row As XmpMarkSyncRow) As Boolean
            Return current.PickState.HasValue AndAlso Not Nullable.Equals(current.PickState, row.PickState)
        End Function

        ''' <summary>Hat das andere Programm eine Ablehnung, die es als Bewertung -1 abgelegt hatte,
        ''' durch eine Bewertung von 0 oder mehr ersetzt? Dann ist die Ablehnung aufgehoben, auch
        ''' wenn keine Markierung mehr in der Datei steht. Nur fuer eine Ablehnung, die beim letzten
        ''' Abgleich allein aus der Bewertung kam; eine ausdrueckliche Markierung (xmpDM:good) hebt
        ''' nur eine ausdrueckliche auf (<see cref="PickDiffers"/>).</summary>
        Private Shared Function RejectLifted(current As XmpMarkValues, row As XmpMarkSyncRow) As Boolean
            Return row.RejectFromRating AndAlso row.PickState.HasValue AndAlso row.PickState.Value = -1 AndAlso
                   current.Rating.HasValue AndAlso Not current.PickState.HasValue
        End Function

        ''' <summary>Nennt die Datei etwas anderes als beim letzten Abgleich?</summary>
        Private Shared Function MarksDiffer(current As XmpMarkValues, row As XmpMarkSyncRow) As Boolean
            Return RatingDiffers(current, row) OrElse LabelDiffers(current, row) OrElse PickDiffers(current, row) OrElse
                   RejectLifted(current, row)
        End Function

        ''' <summary>Ist die fremde Aenderung (<paramref name="foreignAtUtc"/>) juenger als die
        ''' eigene (<paramref name="localStamp"/>)?
        '''
        ''' Mit Zeit der eigenen: nur, wenn die fremde mehr als <see cref="ForeignChangeTolerance"/>
        ''' juenger ist. Eine eigene, die sich nicht lesen laesst: nein.
        '''
        ''' OHNE Zeit der eigenen ist nicht bekannt, woher der Katalogwert kommt (Uebernahme aus
        ''' einer Datei, eigene Aenderung von vor dem Vermerk der Zeiten). Dann nur, wenn der Katalog
        ''' leer ist oder genau das traegt, was die Beistelldatei beim letzten Abgleich nannte
        ''' (<paramref name="catalogFollowsSidecar"/>): dann hat sich seitdem nur draussen etwas
        ''' geaendert. Sonst bleibt der Katalog, im Zweifel wird nichts ueberschrieben.</summary>
        Private Shared Function ForeignIsNewer(foreignAtUtc As DateTime, localStamp As String, catalogFollowsSidecar As Boolean) As Boolean
            If String.IsNullOrWhiteSpace(localStamp) Then Return catalogFollowsSidecar
            Dim local As DateTimeOffset
            If Not DateTimeOffset.TryParse(localStamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, local) Then Return False
            Return foreignAtUtc.Ticks > local.UtcTicks + ForeignChangeTolerance.Ticks
        End Function

        ''' <summary>Gleicht Bewertung, Etikett und Markierung der Datei <paramref name="filePath"/>
        ''' mit ihrer XMP-Beistelldatei ab (Regel siehe Kopf der Klasse). Wirft nie.</summary>
        ''' <param name="sidecar">Der gelesene Inhalt von <paramref name="sidecarPath"/>; Nothing,
        ''' wenn er nichts nennt.</param>
        ''' <param name="writeOwnSidecar">True im Ordnerlauf der Galerie und vor einem eigenen
        ''' Schreiben: das Uebernommene geht wie jede Katalogaenderung auch in die .fpxmp. False im
        ''' Katalogindex, im Betrachter und im Editor, die neben dem Foto nichts schreiben.</param>
        ''' <param name="ownSidecarCatalog">Der Katalogblock der .fpxmp, wie ihn
        ''' <see cref="ImportFpxmpCatalogData"/> gerade uebernommen hat. Nennt er eine uebernommene
        ''' Angabe und darf die .fpxmp nicht geschrieben werden, bleibt der Abgleich offen: der
        ''' naechste Import der .fpxmp setzte den Katalog sonst still auf ihren alten Wert zurueck,
        ''' und die Beistelldatei gaelte schon als abgeglichen.</param>
        Friend Function ReconcileXmpMarks(filePath As String, sidecarPath As String,
                                          sidecar As XmpSidecarService.XmpSidecarData,
                                          writeOwnSidecar As Boolean,
                                          ownSidecarCatalog As RawSidecarService.RawSidecarCatalogData) As XmpMarksTaken
            Dim taken As New XmpMarksTaken()
            If String.IsNullOrWhiteSpace(filePath) OrElse String.IsNullOrWhiteSpace(sidecarPath) Then Return taken
            If Not IsCatalogWritable(filePath) OrElse VariantKey.IsVariant(filePath) Then Return taken
            Try
                Dim current = XmpMarkValues.From(sidecar)
                Dim sidecarKey = PathKey(sidecarPath)
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Dim row = ReadXmpMarkSync(conn, sidecarKey)
                    If row Is Nothing Then
                        ' Zum ersten Mal gesehen: nur vermerken, der Aufrufer fuellt wie bisher Leeres.
                        WriteXmpMarkSync(conn, sidecarKey, current)
                        Return taken
                    End If

                    Dim ratingChanged = RatingDiffers(current, row)
                    Dim labelChanged = LabelDiffers(current, row)
                    Dim pickChanged = PickDiffers(current, row)
                    Dim rejectLiftedOutside = RejectLifted(current, row)
                    If Not ratingChanged AndAlso Not labelChanged AndAlso Not pickChanged AndAlso Not rejectLiftedOutside Then
                        If row.PendingAt.Length > 0 Then WriteXmpMarkSync(conn, sidecarKey, current.ToRecord(row))
                        Return taken
                    End If

                    ' Wann draussen geaendert wurde: die Zeit vor einem eigenen Schreiben, das darueber
                    ' kam, sonst die Zeit der Datei.
                    Dim foreignAt As DateTime
                    Dim pending As DateTimeOffset
                    If row.PendingAt.Length > 0 AndAlso
                       DateTimeOffset.TryParse(row.PendingAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, pending) Then
                        foreignAt = pending.UtcDateTime
                    Else
                        foreignAt = File.GetLastWriteTimeUtc(sidecarPath)
                    End If

                    ' Der Stand der Katalogzeile samt den Zeiten der eigenen Aenderungen.
                    Dim catalogRating = 0
                    Dim catalogLabel = ""
                    Dim catalogPick = 0
                    Dim ratingAt = ""
                    Dim labelAt = ""
                    Dim pickAt = ""
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Rating, ColorLabel, PickState, RatingChangedAt, ColorLabelChangedAt, PickStateChangedAt " &
                                          "FROM ImageMeta WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            If reader.Read() Then
                                If Not reader.IsDBNull(0) Then catalogRating = reader.GetInt32(0)
                                If Not reader.IsDBNull(1) Then catalogLabel = reader.GetString(1)
                                If Not reader.IsDBNull(2) Then catalogPick = NormalizePickState(reader.GetInt32(2))
                                If Not reader.IsDBNull(3) Then ratingAt = reader.GetString(3)
                                If Not reader.IsDBNull(4) Then labelAt = reader.GetString(4)
                                If Not reader.IsDBNull(5) Then pickAt = reader.GetString(5)
                            End If
                        End Using
                    End Using

                    ' Traegt der Katalog nichts oder genau das, was die Datei beim letzten Abgleich
                    ' nannte? Nur dann zaehlt eine fremde Aenderung auch ohne Zeit der eigenen
                    ' (ForeignIsNewer).
                    Dim ratingFollows = catalogRating = 0 OrElse (row.Rating.HasValue AndAlso catalogRating = row.Rating.Value)
                    Dim labelFollows = catalogLabel.Length = 0 OrElse String.Equals(catalogLabel, If(row.ColorLabel, ""), StringComparison.OrdinalIgnoreCase)
                    Dim pickFollows = catalogPick = 0 OrElse (row.PickState.HasValue AndAlso catalogPick = row.PickState.Value)

                    If ratingChanged AndAlso ForeignIsNewer(foreignAt, ratingAt, ratingFollows) AndAlso current.Rating.Value <> catalogRating Then
                        taken.Rating = current.Rating.Value
                    End If
                    If labelChanged AndAlso ForeignIsNewer(foreignAt, labelAt, labelFollows) AndAlso
                       Not String.Equals(current.ColorLabel, catalogLabel, StringComparison.OrdinalIgnoreCase) Then
                        taken.ColorLabel = current.ColorLabel
                    End If
                    If pickChanged AndAlso ForeignIsNewer(foreignAt, pickAt, pickFollows) AndAlso current.PickState.Value <> catalogPick Then
                        taken.PickState = current.PickState.Value
                    End If
                    ' Die Ablehnung, die aus der Bewertung -1 dieser Datei kam, hebt eine spaetere
                    ' Bewertung von 0 oder mehr dort wieder auf (RejectLifted). Nur wenn der Katalog
                    ' noch verworfen traegt und die eigene Markierung nicht juenger ist: eine eigene
                    ' Ablehnung danach bleibt.
                    If rejectLiftedOutside AndAlso catalogPick = -1 AndAlso ForeignIsNewer(foreignAt, pickAt, pickFollows) Then
                        taken.PickState = 0
                    End If

                    If taken.Any Then
                        ' Pruefen und Schreiben in EINER Anweisung: vergibt der Nutzer genau jetzt
                        ' selbst einen Wert, aendert sich dessen Zeit, und nichts wird geschrieben. Der
                        ' Abgleich bleibt dann offen und wird beim naechsten Mal neu entschieden.
                        Dim sets As New List(Of String)()
                        If taken.Rating.HasValue Then sets.Add("Rating=$r")
                        If taken.ColorLabel IsNot Nothing Then sets.Add("ColorLabel=$c")
                        If taken.PickState.HasValue Then sets.Add("PickState=$s")
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText =
                                "INSERT INTO ImageMeta(FilePath" & If(taken.Rating.HasValue, ",Rating", "") &
                                If(taken.ColorLabel IsNot Nothing, ",ColorLabel", "") & If(taken.PickState.HasValue, ",PickState", "") &
                                ") VALUES($p" & If(taken.Rating.HasValue, ",$r", "") &
                                If(taken.ColorLabel IsNot Nothing, ",$c", "") & If(taken.PickState.HasValue, ",$s", "") & ") " &
                                "ON CONFLICT(FilePath) DO UPDATE SET " & String.Join(",", sets) &
                                " WHERE IFNULL(ImageMeta.RatingChangedAt,'')=$ra AND IFNULL(ImageMeta.ColorLabelChangedAt,'')=$la" &
                                " AND IFNULL(ImageMeta.PickStateChangedAt,'')=$pa"
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            If taken.Rating.HasValue Then cmd.Parameters.AddWithValue("$r", taken.Rating.Value)
                            If taken.ColorLabel IsNot Nothing Then cmd.Parameters.AddWithValue("$c", taken.ColorLabel)
                            If taken.PickState.HasValue Then cmd.Parameters.AddWithValue("$s", taken.PickState.Value)
                            cmd.Parameters.AddWithValue("$ra", ratingAt)
                            cmd.Parameters.AddWithValue("$la", labelAt)
                            cmd.Parameters.AddWithValue("$pa", pickAt)
                            If cmd.ExecuteNonQuery() = 0 Then Return New XmpMarksTaken()
                        End Using
                    End If

                    ' Offen lassen, solange die .fpxmp den alten Wert traegt und nicht geschrieben
                    ' werden darf (siehe Parameter).
                    Dim staysOpen = taken.Any AndAlso Not writeOwnSidecar AndAlso ownSidecarCatalog IsNot Nothing AndAlso
                                    ((taken.Rating.HasValue AndAlso ownSidecarCatalog.Rating.HasValue) OrElse
                                     (taken.ColorLabel IsNot Nothing AndAlso ownSidecarCatalog.ColorLabel IsNot Nothing) OrElse
                                     (taken.PickState.HasValue AndAlso ownSidecarCatalog.PickState.HasValue))
                    If Not staysOpen Then WriteXmpMarkSync(conn, sidecarKey, current.ToRecord(row))
                End Using

                ' Die .fpxmp auch dann nachziehen, wenn nichts mehr zu uebernehmen war: ein frueherer
                ' Abgleich ohne Schreibrecht kann den Wert schon in den Katalog gelegt haben, und
                ' der Vermerk oben gilt jetzt als abgeglichen.
                If writeOwnSidecar Then SyncCatalogToFpxmp(filePath)
                If taken.Any Then
                    DiagnosticLogService.LogAlways("Library.XmpMarks",
                        "Aenderung aus der Beistelldatei uebernommen: " & Path.GetFileName(sidecarPath))
                    RaiseEvent AttributesChanged(Me, New CatalogAttributeChange({filePath}) With {
                        .Rating = taken.Rating, .ColorLabel = taken.ColorLabel, .PickState = taken.PickState})
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ReconcileXmpMarks", ex)
                Return New XmpMarksTaken()
            End Try
            Return taken
        End Function

        ' ---------------------------------------------------------------- Umzug und Aufraeumen

        ''' <summary>Die Schluessel, unter denen die XMP-Beistelldateien des Bildes
        ''' <paramref name="imageKey"/> (Katalogform) in XmpMarkSync stehen koennen, je mit ihrer
        ''' Endung: angehaengt ("foto.cr2.xmp") und ersetzt ("foto.xmp", IsReplaced), die Endung klein
        ''' und gross (XmpSidecarService.FindSidecar). Ohne Doppel.</summary>
        Private Shared Function XmpMarkSyncKeysFor(imageKey As String) As List(Of (Key As String, Ext As String, IsReplaced As Boolean))
            Dim result As New List(Of (Key As String, Ext As String, IsReplaced As Boolean))()
            If String.IsNullOrEmpty(imageKey) Then Return result
            Dim seen As New HashSet(Of String)(StringComparer.Ordinal)
            Dim stem = imageKey
            Try
                stem = Path.ChangeExtension(imageKey, Nothing)
            Catch
            End Try
            For Each form In {(imageKey, False), (stem, True)}
                If String.IsNullOrEmpty(form.Item1) Then Continue For
                For Each ext In {".xmp", ".XMP"}
                    Dim key = PathKey(form.Item1 & ext)
                    If seen.Add(key) Then result.Add((key, ext, form.Item2))
                Next
            Next
            Return result
        End Function

        ''' <summary>Der Vermerk des Abgleichs zieht mit, wenn eine Datei oder ein Ordner umzieht
        ''' (MoveCatalogEntries, in dessen Transaktion). Ohne ihn saehe der naechste Abgleich die
        ''' Beistelldatei am neuen Ort zum ersten Mal und vermerkte nur ihren Stand: eine fremde
        ''' Aenderung, die vor dem Umzug noch nicht abgeglichen war, ginge verloren, und der alte
        ''' Vermerk bliebe als Leiche stehen. <paramref name="source"/> und
        ''' <paramref name="target"/> in Katalogform, ohne Trennzeichen am Ende.
        '''
        ''' Ein Ordner: alles darunter, ueber den Bereich des Primaerschluessels. Eine Datei: die
        ''' Beistelldateien des Bildes selbst (<see cref="XmpMarkSyncKeysFor"/>), mit dem Namen des
        ''' Ziels und derselben Schreibweise der Endung. Was am Ziel steht, weicht wie in den
        ''' uebrigen Tabellen.</summary>
        Private Shared Function MoveXmpMarkSync(conn As SqliteConnection, tx As SqliteTransaction,
                                                source As String, target As String, targetIsFolder As Boolean) As Integer
            Dim moved = 0
            Dim separator = Path.DirectorySeparatorChar
            Dim upperChar = ChrW(AscW(separator) + 1)
            Using del = conn.CreateCommand()
                del.Transaction = tx
                del.CommandText = "DELETE FROM XmpMarkSync WHERE SidecarPath >= $from AND SidecarPath < $to"
                del.Parameters.AddWithValue("$from", target & separator)
                del.Parameters.AddWithValue("$to", target & upperChar)
                del.ExecuteNonQuery()
            End Using
            Using upd = conn.CreateCommand()
                upd.Transaction = tx
                upd.CommandText = "UPDATE XmpMarkSync SET SidecarPath = $target || substr(SidecarPath, length($source) + 1) " &
                                  "WHERE SidecarPath >= $from AND SidecarPath < $to"
                upd.Parameters.AddWithValue("$target", target)
                upd.Parameters.AddWithValue("$source", source)
                upd.Parameters.AddWithValue("$from", source & separator)
                upd.Parameters.AddWithValue("$to", source & upperChar)
                moved += upd.ExecuteNonQuery()
            End Using
            If targetIsFolder Then Return moved
            Dim targetStem = target
            Try
                targetStem = Path.ChangeExtension(target, Nothing)
            Catch
            End Try
            For Each entry In XmpMarkSyncKeysFor(source)
                Dim newBase = If(entry.IsReplaced, targetStem, target)
                Dim newKey = PathKey(newBase & entry.Ext)
                If String.Equals(newKey, entry.Key, StringComparison.Ordinal) Then Continue For
                Using exists = conn.CreateCommand()
                    exists.Transaction = tx
                    exists.CommandText = "SELECT 1 FROM XmpMarkSync WHERE SidecarPath=$old"
                    exists.Parameters.AddWithValue("$old", entry.Key)
                    If exists.ExecuteScalar() Is Nothing Then Continue For
                End Using
                Using cmd = conn.CreateCommand()
                    cmd.Transaction = tx
                    cmd.CommandText = "DELETE FROM XmpMarkSync WHERE SidecarPath=$new; " &
                                      "UPDATE XmpMarkSync SET SidecarPath=$new WHERE SidecarPath=$old"
                    cmd.Parameters.AddWithValue("$new", newKey)
                    cmd.Parameters.AddWithValue("$old", entry.Key)
                    cmd.ExecuteNonQuery()
                    moved += 1
                End Using
            Next
            Return moved
        End Function

        ''' <summary>Raeumt die Vermerke des Abgleichs zu Bildern weg, deren Katalogzeilen gerade
        ''' entfernt werden (DeleteRowsForPaths). Die angehaengte Form gehoert dem Bild allein; die
        ''' ersetzte ("foto.xmp") kann einem anderen Bild desselben Stamms gehoeren und geht nur, wenn
        ''' es die Datei nicht mehr gibt.</summary>
        Private Shared Sub DeleteXmpMarkSyncForImages(conn As SqliteConnection, tx As SqliteTransaction,
                                                      imageKeys As IEnumerable(Of String))
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText = "DELETE FROM XmpMarkSync WHERE SidecarPath=$k"
                Dim keyParam = cmd.Parameters.Add("$k", SqliteType.Text)
                For Each imageKey In imageKeys
                    For Each entry In XmpMarkSyncKeysFor(imageKey)
                        If entry.IsReplaced Then
                            Dim stillThere = False
                            Try
                                stillThere = File.Exists(entry.Key)
                            Catch
                            End Try
                            If stillThere Then Continue For
                        End If
                        keyParam.Value = entry.Key
                        cmd.ExecuteNonQuery()
                    Next
                Next
            End Using
        End Sub

        ''' <summary>Fuer den Pruefstand: der Vermerk einer Beistelldatei als Text
        ''' ("Rating|ColorLabel|PickState|RejectFromRating"), Nothing ohne Vermerk.</summary>
        Friend Function XmpMarkSyncSnapshot(sidecarPath As String) As String
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Dim row = ReadXmpMarkSync(conn, PathKey(sidecarPath))
                If row Is Nothing Then Return Nothing
                Return String.Join("|", If(row.Rating.HasValue, row.Rating.Value.ToString(CultureInfo.InvariantCulture), ""),
                                   If(row.ColorLabel, ""),
                                   If(row.PickState.HasValue, row.PickState.Value.ToString(CultureInfo.InvariantCulture), ""),
                                   If(row.RejectFromRating, "1", "0"))
            End Using
        End Function

        ''' <summary>Fuer Betrachter und Editor beim Oeffnen eines Bildes: die .fpxmp in den Katalog
        ''' (<see cref="ImportFpxmpCatalogData"/>) und gleich danach der Abgleich mit der
        ''' XMP-Beistelldatei, in derselben Reihenfolge und mit denselben Regeln wie der Katalogindex
        ''' (FileCatalogImportService): nur die Katalogspalte, neben dem Foto wird nichts
        ''' geschrieben. Ohne den Abgleich hier zeigte das Panel zuerst den alten Wert und erst nach
        ''' dem Einlesen der Aufnahmedaten im Hintergrund den uebernommenen. Wirft nie.</summary>
        Public Function ImportFpxmpAndReconcileXmpMarks(filePath As String) As RawSidecarService.RawSidecarCatalogData
            Dim fpxmpCatalog = ImportFpxmpCatalogData(filePath)
            If String.IsNullOrWhiteSpace(filePath) OrElse VariantKey.IsVariant(filePath) OrElse IsServerPseudoPath(filePath) Then Return fpxmpCatalog
            Try
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                If Not String.IsNullOrEmpty(sidecarPath) Then
                    ReconcileXmpMarks(filePath, sidecarPath, XmpSidecarService.ReadSidecar(sidecarPath),
                                      writeOwnSidecar:=False, ownSidecarCatalog:=fpxmpCatalog)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ImportFpxmpAndReconcileXmpMarks", ex)
            End Try
            Return fpxmpCatalog
        End Function

        ''' <summary>Vor einem eigenen Schreiben, das Bewertung und Etikett aus dem Katalog in die
        ''' Beistelldatei legt: eine juengere fremde Aenderung zuerst hereinholen.</summary>
        Private Sub ReconcileBeforeOwnXmpWrite(filePath As String)
            If String.IsNullOrWhiteSpace(filePath) OrElse VariantKey.IsVariant(filePath) Then Return
            Try
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                If String.IsNullOrEmpty(sidecarPath) Then Return
                ReconcileXmpMarks(filePath, sidecarPath, XmpSidecarService.ReadSidecar(sidecarPath),
                                  writeOwnSidecar:=True, ownSidecarCatalog:=Nothing)
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ReconcileBeforeOwnXmpWrite", ex)
            End Try
        End Sub

        ''' <summary>FerrumPix hat <paramref name="sidecarPath"/> gerade geschrieben
        ''' (ExifService.WriteXmpSidecarAtomic). Stand im gelesenen Inhalt
        ''' (<paramref name="before"/>) nichts Fremdes, gilt der geschriebene Stand als abgeglichen:
        ''' ein eigenes Schreiben spielt sich so nie als fremde Aenderung zurueck. Stand darin eine
        ''' fremde Aenderung, die noch kein Abgleich gesehen hat, bleibt der vermerkte Stand, und die
        ''' Zeit davor wird festgehalten; sonst gaelte die fremde Angabe mit der Zeit dieses
        ''' Schreibens. Wirft nie.</summary>
        ''' <param name="before">Der Inhalt vor dem Schreiben; Nothing, wenn die Datei neu ist.</param>
        ''' <param name="after">Der geschriebene Inhalt.</param>
        ''' <param name="beforeWriteUtc">Die Aenderungszeit der Datei vor dem Schreiben.</param>
        Friend Shared Sub NoteOwnXmpSidecarWrite(sidecarPath As String, before As Byte(), after As Byte(), beforeWriteUtc As DateTime)
            If String.IsNullOrWhiteSpace(sidecarPath) Then Return
            Try
                Dim library = Instance
                Dim sidecarKey = PathKey(sidecarPath)
                Using conn = New SqliteConnection(library._connectionString)
                    conn.Open()
                    Dim row = library.ReadXmpMarkSync(conn, sidecarKey)
                    If row IsNot Nothing AndAlso row.PendingAt.Length > 0 Then Return
                    Dim previous = XmpMarkValues.From(XmpSidecarService.ReadSidecarBytes(before))
                    If row Is Nothing OrElse Not MarksDiffer(previous, row) Then
                        ' Ohne Vermerk ist das derselbe Stand, den der erste Abgleich vermerkt haette.
                        WriteXmpMarkSync(conn, sidecarKey, XmpMarkValues.From(XmpSidecarService.ReadSidecarBytes(after)).ToRecord(row))
                        Return
                    End If
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "UPDATE XmpMarkSync SET PendingAt=$t WHERE SidecarPath=$k AND PendingAt=''"
                        cmd.Parameters.AddWithValue("$t", beforeWriteUtc.ToString("o", CultureInfo.InvariantCulture))
                        cmd.Parameters.AddWithValue("$k", sidecarKey)
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.NoteOwnXmpSidecarWrite", ex)
            End Try
        End Sub

        ' ---------------------------------------------------------------- Bewusst weggenommen

        ''' <summary>Welche der drei Angaben Bewertung, Etikett und Markierung hat der Anwender bewusst
        ''' weggenommen, waehrend die Datei sie noch tragen kann?
        '''
        ''' EIN LEERER WERT ALLEIN SAGT DAS NICHT: er heisst oft nur "noch nicht eingelesen". Bewusst
        ''' weggenommen ist eine Angabe, wenn die Zeit der eigenen Aenderung daneben steht
        ''' (RatingChangedAt und die beiden anderen, nie von einer Uebernahme gesetzt) UND der Katalog den
        ''' heutigen Stand der Datei gelesen hat: ein Wert darin, den er noch nicht kennt, haette
        ''' den leeren beim Einlesen gefuellt. Im Zweifel None, und der Wert der Datei gilt.</summary>
        Friend Function GetDeliberatelyRemovedMarks(filePath As String) As CatalogField
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) OrElse
               Not HasReadCurrentFile(filePath) Then Return CatalogField.None
            Dim removed = CatalogField.None
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT IFNULL(Rating,0)=0 AND IFNULL(RatingChangedAt,'')<>''," &
                                      " IFNULL(ColorLabel,'')='' AND IFNULL(ColorLabelChangedAt,'')<>''," &
                                      " IFNULL(PickState,0)=0 AND IFNULL(PickStateChangedAt,'')<>''" &
                                      " FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        If Not reader.Read() Then Return removed
                        If reader.GetInt32(0) <> 0 Then removed = removed Or CatalogField.Rating
                        If reader.GetInt32(1) <> 0 Then removed = removed Or CatalogField.ColorLabel
                        If reader.GetInt32(2) <> 0 Then removed = removed Or CatalogField.PickState
                    End Using
                End Using
            End Using
            Return removed
        End Function

    End Class

End Namespace
