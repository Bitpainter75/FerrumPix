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
    ''' legen manche Programme "verworfen" ab) uebernimmt nur die Markierung, nie 0 Sterne.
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
        End Sub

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

            Public Shared Function From(data As XmpSidecarService.XmpSidecarData) As XmpMarkValues
                Dim result As New XmpMarkValues()
                If data Is Nothing Then Return result
                If data.Rating.HasValue Then result.Rating = Math.Max(0, Math.Min(5, data.Rating.Value))
                If Not String.IsNullOrEmpty(data.ColorLabel) Then result.ColorLabel = data.ColorLabel
                If data.PickState.HasValue AndAlso data.PickState.Value <> 0 Then result.PickState = NormalizePickState(data.PickState.Value)
                result.RatingIsReject = result.Rating.HasValue AndAlso result.Rating.Value = 0 AndAlso
                                        result.PickState.HasValue AndAlso result.PickState.Value = -1
                Return result
            End Function
        End Structure

        Private NotInheritable Class XmpMarkSyncRow
            Public Rating As Integer?
            Public ColorLabel As String
            Public PickState As Integer?
            Public PendingAt As String = ""
        End Class

        Private Function ReadXmpMarkSync(conn As SqliteConnection, sidecarKey As String) As XmpMarkSyncRow
            Using cmd = conn.CreateCommand()
                cmd.CommandText = "SELECT Rating, ColorLabel, PickState, PendingAt FROM XmpMarkSync WHERE SidecarPath=$k"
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
                    Return row
                End Using
            End Using
        End Function

        Private Shared Sub WriteXmpMarkSync(conn As SqliteConnection, sidecarKey As String, values As XmpMarkValues)
            Using cmd = conn.CreateCommand()
                cmd.CommandText =
                    "INSERT INTO XmpMarkSync(SidecarPath,Rating,ColorLabel,PickState,PendingAt) VALUES($k,$r,$c,$s,'') " &
                    "ON CONFLICT(SidecarPath) DO UPDATE SET Rating=$r,ColorLabel=$c,PickState=$s,PendingAt=''"
                cmd.Parameters.AddWithValue("$k", sidecarKey)
                cmd.Parameters.AddWithValue("$r", If(values.Rating.HasValue, CObj(values.Rating.Value), DBNull.Value))
                cmd.Parameters.AddWithValue("$c", If(values.ColorLabel IsNot Nothing, CObj(values.ColorLabel), DBNull.Value))
                cmd.Parameters.AddWithValue("$s", If(values.PickState.HasValue, CObj(values.PickState.Value), DBNull.Value))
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

        ''' <summary>Ist die fremde Aenderung (<paramref name="foreignAtUtc"/>) juenger als die
        ''' eigene (<paramref name="localStamp"/>)? Keine eigene: ja. Eine eigene, die sich nicht
        ''' lesen laesst: nein, im Zweifel bleibt der Katalog.</summary>
        Private Shared Function ForeignIsNewer(foreignAtUtc As DateTime, localStamp As String) As Boolean
            If String.IsNullOrWhiteSpace(localStamp) Then Return True
            Dim local As DateTimeOffset
            If Not DateTimeOffset.TryParse(localStamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, local) Then Return False
            Return foreignAtUtc.Ticks > local.UtcTicks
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
                    If Not ratingChanged AndAlso Not labelChanged AndAlso Not pickChanged Then
                        If row.PendingAt.Length > 0 Then WriteXmpMarkSync(conn, sidecarKey, current)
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

                    If ratingChanged AndAlso ForeignIsNewer(foreignAt, ratingAt) AndAlso current.Rating.Value <> catalogRating Then
                        taken.Rating = current.Rating.Value
                    End If
                    If labelChanged AndAlso ForeignIsNewer(foreignAt, labelAt) AndAlso
                       Not String.Equals(current.ColorLabel, catalogLabel, StringComparison.OrdinalIgnoreCase) Then
                        taken.ColorLabel = current.ColorLabel
                    End If
                    If pickChanged AndAlso ForeignIsNewer(foreignAt, pickAt) AndAlso current.PickState.Value <> catalogPick Then
                        taken.PickState = current.PickState.Value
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
                    If Not staysOpen Then WriteXmpMarkSync(conn, sidecarKey, current)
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
                    If row Is Nothing OrElse
                       (Not RatingDiffers(previous, row) AndAlso Not LabelDiffers(previous, row) AndAlso Not PickDiffers(previous, row)) Then
                        ' Ohne Vermerk ist das derselbe Stand, den der erste Abgleich vermerkt haette.
                        WriteXmpMarkSync(conn, sidecarKey, XmpMarkValues.From(XmpSidecarService.ReadSidecarBytes(after)))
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

    End Class

End Namespace
