Imports System
Imports System.Collections.Generic
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Ein Ort mit der Anzahl Bilder, die dort aufgenommen wurden.</summary>
    Public Class PlaceEntry
        Public Property City As String = ""
        Public Property Country As String = ""

        ''' <summary>Das Laenderkuerzel - damit steht der Landesname in der Sprache der Oberflaeche
        ''' zur Verfuegung, ohne eine eigene Uebersetzungstabelle fuer 246 Laender.</summary>
        Public Property CountryCode As String = ""
        Public Property Count As Integer

        ''' <summary>"Norden, Deutschland (42)". Fehlt eines von beiden, faellt es samt Komma weg -
        ''' eine Zeile, die mit einem Komma beginnt, sieht nach einem Fehler aus.</summary>
        Public ReadOnly Property Label As String
            Get
                Return $"{PlaceText} ({Count})"
            End Get
        End Property

        Public ReadOnly Property PlaceText As String
            Get
                Dim land = PlaceLookupService.LocalizedCountry(CountryCode, Country)
                Dim town = PlaceLookupService.DisplayCity(City, CountryCode)
                If town.Length > 0 AndAlso land.Length > 0 Then Return $"{town}, {land}"
                Return If(town.Length > 0, town, land)
            End Get
        End Property
    End Class

    ''' <summary>Der Aufnahmeort als fertige Zeile fuer die Infoleiste.
    '''
    ''' Eigene Stelle aus demselben Grund wie beim FacePanelService: Galerie, Betrachter und Editor
    ''' zeigen dieselbe Leiste, haben aber je ein eigenes ViewModel.</summary>
    Public NotInheritable Class PlacePanelService

        Private Sub New()
        End Sub

        ''' <summary>Der Ort eines ELEMENTS. Ueber diesen Weg gehen Galerie, Betrachter und Editor,
        ''' denn nur das Element weiss, ob es lokal liegt oder auf einem Immich-Server.
        '''
        ''' Was das ELEMENT selbst weiss, gilt. Gefuellt ist das nur bei einem Immich-Asset: der
        ''' Server hat den Ort benannt und liefert ihn mit den Aufnahmedaten, waehrend der Weg ueber
        ''' den Katalog dafuer nichts faende - ein Pseudo-Pfad steht dort nicht, und Koordinaten zum
        ''' Nachschlagen gibt es auch keine. Bei einem lokalen Bild ist das Feld leer, und es geht
        ''' den gewohnten Weg ueber den Katalog.</summary>
        Public Shared Function TextFor(item As Models.ImageItem) As String
            If item Is Nothing Then Return ""
            Dim city = If(item.PlaceCity, "").Trim()
            Dim countryName = If(item.PlaceCountry, "").Trim()
            If city.Length = 0 AndAlso countryName.Length = 0 Then Return TextFor(item.FilePath)
            ' Der Server schickt den Landesnamen englisch und ohne Kuerzel; erst ueber den Namen
            ' steht er in der Sprache der Oberflaeche - wie bei einem lokalen Bild auch.
            Dim code = PlaceLookupService.CountryCodeForName(countryName)
            Return Compose(PlaceLookupService.DisplayCity(city, code),
                           PlaceLookupService.LocalizedCountry(code, countryName))
        End Function

        Public Shared Function TextFor(filePath As String) As String
            If String.IsNullOrWhiteSpace(filePath) Then Return ""
            ' Ein Immich-Element liegt nicht im Dateisystem und steht in keinem lokalen Katalog -
            ' fuer den fuehrt der Weg ueber das Element (Ueberladung oben).
            If ImmichService.IsImmichPseudoPath(filePath) Then Return ""
            Dim place = LibraryService.Instance.GetPlace(filePath)
            Return Compose(PlaceLookupService.DisplayCity(place.City, place.CountryCode),
                           PlaceLookupService.LocalizedCountry(place.CountryCode, place.Country))
        End Function

        ''' <summary>"Norden, Deutschland". Fehlt eines von beiden, faellt es samt Komma weg - eine
        ''' Zeile, die mit einem Komma beginnt, sieht nach einem Fehler aus.</summary>
        Public Shared Function Compose(city As String, country As String) As String
            Dim town = If(city, "").Trim()
            Dim state = If(country, "").Trim()
            If town.Length > 0 AndAlso state.Length > 0 Then Return $"{town}, {state}"
            Return If(town.Length > 0, town, state)
        End Function

    End Class

    Partial Public Class LibraryService

        ''' <summary>Ort und Land zu einem Bild, aus dem Katalog.
        '''
        ''' Steht dort nichts, es liegen aber Koordinaten vor, wird EINMAL nachgeschlagen und das
        ''' Ergebnis zurueckgeschrieben. Der Grund ist der Bestand: Ort und Land sind erst spaeter
        ''' dazugekommen, und alles, was vorher eingelesen wurde, traegt sie nicht. Ohne dieses
        ''' Nachziehen bliebe der Ort bei jedem aelteren Bild leer, bis jemand den Ordner erneut
        ''' einliest - und niemand liest 13000 Bilder neu ein, um einen Ortsnamen zu sehen.</summary>
        Public Function GetPlace(filePath As String) As (City As String, Country As String, CountryCode As String)
            If String.IsNullOrWhiteSpace(filePath) Then Return ("", "", "")
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Dim city = ""
                    Dim country = ""
                    Dim code = ""
                    Dim latitude As Double? = Nothing
                    Dim longitude As Double? = Nothing
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT City, Country, GpsLatitude, GpsLongitude, CountryCode FROM ImageMeta WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            If Not reader.Read() Then Return ("", "", "")
                            city = If(reader.IsDBNull(0), "", reader.GetString(0))
                            country = If(reader.IsDBNull(1), "", reader.GetString(1))
                            If Not reader.IsDBNull(2) Then latitude = reader.GetDouble(2)
                            If Not reader.IsDBNull(3) Then longitude = reader.GetDouble(3)
                            code = If(reader.IsDBNull(4), "", reader.GetString(4))
                        End Using
                    End Using

                    ' Steht der Ort schon da, fehlt bei einem alten Eintrag nur das Kuerzel - und
                    ' damit die Uebersetzung des Landesnamens. Das Nachschlagen kostet eine Abfrage
                    ' und laesst den gespeicherten Ortsnamen unangetastet.
                    If city.Length > 0 AndAlso code.Length > 0 Then Return (city, country, code)
                    If Not latitude.HasValue OrElse Not longitude.HasValue Then Return (city, country, code)
                    If Not PlaceLookupService.Enabled Then Return (city, country, code)

                    Dim hit = PlaceLookupService.Nearest(latitude.Value, longitude.Value)
                    If hit Is Nothing Then Return (city, country, code)
                    Dim ort = If(city.Length > 0, city, hit.Name)
                    If country.Length = 0 Then country = hit.Country
                    WritePlace(conn, Nothing, filePath, ort, country, hit.CountryCode)
                    Return (ort, country, hit.CountryCode)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetPlace", ex)
                Return ("", "", "")
            End Try
        End Function

        ''' <summary>Jeder benutzte Ort mit der Anzahl Bilder. Fuer das Auswahlmenue der Galerie.</summary>
        Public Function GetPlaceCounts() As List(Of PlaceEntry)
            Dim result As New List(Of PlaceEntry)()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "SELECT City, COALESCE(Country,''), COUNT(*), COALESCE(CountryCode,'') FROM ImageMeta " &
                            "WHERE City IS NOT NULL AND City <> '' " &
                            "GROUP BY City, COALESCE(Country,''), COALESCE(CountryCode,'') ORDER BY City COLLATE NOCASE"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result.Add(New PlaceEntry With {
                                    .City = reader.GetString(0),
                                    .Country = reader.GetString(1),
                                    .Count = reader.GetInt32(2),
                                    .CountryCode = reader.GetString(3)})
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetPlaceCounts", ex)
            End Try
            Return result
        End Function

        ''' <summary>Alle Bildpfade zu diesen Orten. Ort ODER Land, genau wie die Suchbedingung sie
        ''' vergleicht - wer "Germany" waehlt, meint das Land.
        '''
        ''' Fuer die VORAUSWAHL des Suchdurchlaufs: ohne sie geht er ueber JEDEN Katalogeintrag und
        ''' fragt fuer jeden die Datei ab. Bei 13000 Eintraegen und einem Ort mit dreissig Bildern
        ''' hiess das minutenlang eine leere Galerie, weil die Treffer irgendwo weit hinten lagen.
        ''' Die Bedingung wird danach trotzdem ausgewertet - das hier waehlt nur vor.</summary>
        Public Function GetPathsForPlaces(cities As IReadOnlyList(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            If cities Is Nothing OrElse cities.Count = 0 Then Return result
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        Dim names As New List(Of String)()
                        For i = 0 To cities.Count - 1
                            names.Add("$c" & i)
                            cmd.Parameters.AddWithValue("$c" & i, cities(i))
                        Next
                        Dim list = String.Join(",", names)
                        cmd.CommandText =
                            $"SELECT FilePath FROM ImageMeta WHERE City COLLATE NOCASE IN ({list}) " &
                            $"OR Country COLLATE NOCASE IN ({list})"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetPathsForPlaces", ex)
            End Try
            Return result
        End Function

        ''' <summary>Traegt Ort und Land fuer alle Eintraege nach, die Koordinaten haben und noch
        ''' keinen Namen.
        '''
        ''' Gemessen an einem gewachsenen Bestand: 13333 Eintraege, davon 4471 mit Koordinaten und NULL mit
        ''' Ortsnamen - die Spalten kamen erst spaeter dazu und werden nur beim Einlesen gefuellt.
        ''' Ohne diesen Lauf ist der Ortsfilter auf einem gewachsenen Bestand dauerhaft leer, und
        ''' genau so sah es auch aus.
        '''
        ''' EIN Schreibvorgang am Ende, nicht einer je Bild: 4471 einzelne Transaktionen waeren
        ''' 4471 Plattenzugriffe. Gelesen wird vorher in einem Rutsch, damit die Verbindung waehrend
        ''' des Nachschlagens nicht offen auf der Tabelle liegt.</summary>
        ''' <returns>Wie viele Eintraege einen Namen bekommen haben.</returns>
        Public Function FillMissingPlaces() As Integer
            If Not PlaceLookupService.Enabled Then Return 0
            Try
                Dim pending As New List(Of (Path As String, Latitude As Double, Longitude As Double,
                                            Country As String, City As String))()
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        ' Auch Eintraege, die einen Ort haben, aber noch kein Kuerzel: ihnen fehlt
                        ' nur die Uebersetzung des Landesnamens.
                        cmd.CommandText =
                            "SELECT FilePath, GpsLatitude, GpsLongitude, COALESCE(Country,''), COALESCE(City,'') FROM ImageMeta " &
                            "WHERE (City IS NULL OR City='' OR CountryCode IS NULL OR CountryCode='') " &
                            "AND GpsLatitude IS NOT NULL AND GpsLongitude IS NOT NULL"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                pending.Add((reader.GetString(0), reader.GetDouble(1), reader.GetDouble(2),
                                             reader.GetString(3), reader.GetString(4)))
                            End While
                        End Using
                    End Using
                End Using
                If pending.Count = 0 Then Return 0

                Dim found As New List(Of (Path As String, City As String, Country As String, Code As String))()
                For Each row In pending
                    Dim hit = PlaceLookupService.Nearest(row.Latitude, row.Longitude)
                    ' Kein Treffer heisst: kein Ort innerhalb der Grenze. Das Feld bleibt leer -
                    ' ein falscher Ortsname waere schlechter als keiner.
                    If hit Is Nothing Then Continue For
                    ' Ein VORHANDENER Ortsname bleibt stehen - er kann aus der Datei selbst stammen.
                    found.Add((row.Path,
                               If(row.City.Length > 0, row.City, hit.Name),
                               If(row.Country.Length > 0, row.Country, hit.Country),
                               hit.CountryCode))
                Next
                If found.Count = 0 Then Return 0

                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each row In found
                            WritePlace(conn, tx, row.Path, row.City, row.Country, row.Code)
                        Next
                        tx.Commit()
                    End Using
                End Using
                Return found.Count
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.FillMissingPlaces", ex)
                Return 0
            End Try
        End Function

        ''' <summary>Die Koordinate eines Bildes aus dem Katalog, oder zweimal Nothing.
        '''
        ''' Fuer das Kontextmenue: "Aufnahmeort kopieren" darf nur dastehen, wo es auch etwas zu
        ''' kopieren gibt. Ein Eintrag, der sichtbar ist und nichts tut, ist schlechter als keiner.</summary>
        Public Function GetGpsCoordinates(filePath As String) As (Latitude As Double?, Longitude As Double?)
            If String.IsNullOrWhiteSpace(filePath) Then Return (Nothing, Nothing)
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT GpsLatitude, GpsLongitude FROM ImageMeta WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            If Not reader.Read() Then Return (Nothing, Nothing)
                            If reader.IsDBNull(0) OrElse reader.IsDBNull(1) Then Return (Nothing, Nothing)
                            Return (reader.GetDouble(0), reader.GetDouble(1))
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetGpsCoordinates", ex)
                Return (Nothing, Nothing)
            End Try
        End Function

        ''' <summary>True, wenn MINDESTENS EINES dieser Bilder eine Koordinate im Katalog hat.
        ''' Fuer das Kontextmenue: "Aufnahmeort löschen" darf nur dastehen, wo es etwas zu loeschen
        ''' gibt, siehe <see cref="AnyPathIn"/>.</summary>
        Public Function AnyGpsCoordinates(filePaths As IEnumerable(Of String)) As Boolean
            Return AnyPathIn("ImageMeta", "AND GpsLatitude IS NOT NULL AND GpsLongitude IS NOT NULL",
                             filePaths, "Library.AnyGpsCoordinates")
        End Function

        ''' <summary>True, wenn MINDESTENS EINES dieser Bilder eigene Stichwoerter traegt.</summary>
        Public Function AnyTags(filePaths As IEnumerable(Of String)) As Boolean
            Return AnyPathIn("ImageMeta", "AND Tags IS NOT NULL AND Tags<>''", filePaths, "Library.AnyTags")
        End Function

        ''' <summary>Wie viele Pfade eine Abfrage von <see cref="AnyPathIn"/> hoechstens traegt. Weit
        ''' unter SQLites Grenze fuer Parameter einer Anweisung (32766 ab 3.32, in aelteren
        ''' Fassungen 999).</summary>
        Private Const AnyPathInChunk As Integer = 500

        ''' <summary>Gibt es in <paramref name="table"/> eine Zeile zu einem dieser Pfade, die
        ''' <paramref name="extraCondition"/> erfuellt? Fuer das Kontextmenue, das das bei jedem
        ''' Rechtsklick fragt: ein Rechtsklick auf hundert Bilder darf nicht hundert Abfragen kosten,
        ''' deshalb ein IN mit vielen Pfaden. In BLOECKEN, nicht in einer Anweisung: eine sehr grosse
        ''' Auswahl ueberschritte sonst die Zahl der Parameter, die Ausnahme fiele in den Fang, und
        ''' der Eintrag fehlte still. Bricht beim ersten Treffer ab.</summary>
        Private Function AnyPathIn(table As String, extraCondition As String,
                                   filePaths As IEnumerable(Of String), logArea As String) As Boolean
            If filePaths Is Nothing Then Return False
            Dim paths = filePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                                  Distinct(PathIdentity.Comparer).ToList()
            If paths.Count = 0 Then Return False
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    For start = 0 To paths.Count - 1 Step AnyPathInChunk
                        Dim count = Math.Min(AnyPathInChunk, paths.Count - start)
                        Using cmd = conn.CreateCommand()
                            Dim names As New List(Of String)(count)
                            For i = 0 To count - 1
                                names.Add("$p" & i)
                                cmd.Parameters.AddWithValue("$p" & i, PathKey(paths(start + i)))
                            Next
                            cmd.CommandText = $"SELECT 1 FROM {table} WHERE FilePath IN ({String.Join(",", names)}) " &
                                              $"{extraCondition} LIMIT 1"
                            If cmd.ExecuteScalar() IsNot Nothing Then Return True
                        End Using
                    Next
                End Using
                Return False
            Catch ex As Exception
                DiagnosticLogService.LogException(logArea, ex)
                Return False
            End Try
        End Function

        ''' <summary>Setzt die Koordinate eines Bildes - der EINE Weg dafuer.
        '''
        ''' Der Katalog wird immer bedient, denn dort steht die Koordinate sofort und unabhaengig
        ''' davon, ob die Datei selbst beschreibbar ist. Danach geht sie an die Datei: in ein JPEG
        ''' hinein, sonst in die XMP-Beistelldatei (siehe <see cref="GeotagService"/>).
        '''
        ''' Ort, Land und Kuerzel werden neu bestimmt statt stehen gelassen. Sie gehoerten zur ALTEN
        ''' Koordinate; wer eine neue setzt, sagt damit, dass die alte falsch war. Ein Ortsname, der
        ''' aus der Datei selbst stammt (IPTC), kommt beim naechsten Einlesen nur zurueck, wenn die neue
        ''' Koordinate dicht an der des Bilds liegt (ExifData.PlaceNamesOutdated, PlaceChange.RemoveNames).</summary>
        Public Function SetGpsCoordinates(filePath As String, latitude As Double, longitude As Double,
                                          Optional altitudeMeters As Double? = Nothing,
                                          Optional writeToFile As Boolean = True,
                                          Optional createSidecarIfMissing As Boolean = True) As GeotagService.GeotagWriteResult
            Dim result As New GeotagService.GeotagWriteResult()
            If String.IsNullOrWhiteSpace(filePath) Then
                result.FailureReason = "Kein Pfad"
                Return result
            End If
            If Not GeotagService.IsValidCoordinate(latitude, longitude) Then
                result.FailureReason = "Koordinate ausserhalb des gueltigen Bereichs"
                Return result
            End If

            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    WriteGpsCoordinates(conn, Nothing, filePath, latitude, longitude)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.SetGpsCoordinates", ex)
                result.FailureReason = ex.Message
                Return result
            End Try

            If Not writeToFile Then
                ' Nur der Katalog war gewuenscht - das ist kein Fehlschlag.
                result.Success = True
                Return result
            End If

            Dim written = GeotagService.WriteCoordinates(filePath, latitude, longitude, altitudeMeters, createSidecarIfMissing)
            If written.PlaceStaysInFile Then RestorePlaceOfFile(filePath)
            Return written
        End Function

        ''' <summary>Der Katalog hat die neue Koordinate schon, die Datei traegt noch die alte und liess sich nicht
        ''' aendern: die Zeile bekommt wieder, was die Datei sagt. Sonst zeigte sie bis zum naechsten Einlesen
        ''' einen Ort, der nicht gesetzt ist.</summary>
        Private Sub RestorePlaceOfFile(filePath As String)
            Try
                ExifService.Invalidate(filePath)
                Dim fields = ExifService.ExtractSearchFields(ExifService.ReadExif(filePath), filePath)
                If Not fields.GpsLatitude.HasValue OrElse Not fields.GpsLongitude.HasValue Then Return
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    WriteGpsCoordinates(conn, Nothing, filePath, fields.GpsLatitude.Value, fields.GpsLongitude.Value)
                    If fields.City.Length > 0 OrElse fields.Country.Length > 0 Then WritePlace(conn, Nothing, filePath, fields.City, fields.Country, fields.CountryCode)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.RestorePlaceOfFile", ex)
            End Try
        End Sub

        ''' <summary>Dieselbe Koordinate fuer eine ganze Auswahl - fuer den Fall, dass ein Stapel
        ''' Aufnahmen am selben Ort entstanden ist.
        '''
        ''' Der Katalogteil laeuft in EINER Transaktion; die Dateien danach einzeln, weil jede fuer
        ''' sich gelingen oder scheitern kann. Was scheitert, steht am Ende namentlich im Ergebnis -
        ''' eine Zahl allein liesse den Nutzer raten, welches Bild ohne Koordinate blieb.</summary>
        Public Function SetGpsCoordinatesForMany(filePaths As IEnumerable(Of String),
                                                 latitude As Double, longitude As Double,
                                                 Optional altitudeMeters As Double? = Nothing,
                                                 Optional writeToFile As Boolean = True,
                                                 Optional createSidecarIfMissing As Boolean = True) As GeotagBatchResult
            Dim batch As New GeotagBatchResult()
            If filePaths Is Nothing Then Return batch
            Dim paths = filePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                                  Distinct(PathIdentity.Comparer).ToList()
            If paths.Count = 0 Then Return batch
            batch.Total = paths.Count

            If Not GeotagService.IsValidCoordinate(latitude, longitude) Then
                batch.Failed.AddRange(paths)
                Return batch
            End If

            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each path In paths
                            WriteGpsCoordinates(conn, tx, path, latitude, longitude)
                        Next
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.SetGpsCoordinatesForMany", ex)
                batch.Failed.AddRange(paths)
                Return batch
            End Try

            If Not writeToFile Then
                batch.CatalogOnly = paths.Count
                Return batch
            End If

            For Each path In paths
                Dim written = GeotagService.WriteCoordinates(path, latitude, longitude, altitudeMeters, createSidecarIfMissing)
                If Not written.Success Then
                    batch.Failed.Add(path)
                    If written.PlaceStaysInFile Then RestorePlaceOfFile(path)
                ElseIf written.Target = GeotagService.GeotagTarget.EmbeddedExif Then
                    batch.WrittenToFile += 1
                Else
                    batch.WrittenToSidecar += 1
                End If
            Next
            Return batch
        End Function

        ''' <summary>Jedem Bild SEINE Koordinate - fuer den Abgleich mit einer Aufzeichnung, wo
        ''' jedes Bild dort steht, wo der Weg zu seiner Aufnahmezeit war.
        '''
        ''' Derselbe Aufbau wie <see cref="SetGpsCoordinatesForMany"/>: Katalog in EINER
        ''' Transaktion, Dateien danach einzeln. Der Unterschied ist nur, dass die Koordinate nicht
        ''' fuer alle dieselbe ist.</summary>
        Public Function SetGpsCoordinatesForEach(assignments As IEnumerable(Of GeotagAssignment),
                                                 Optional writeToFile As Boolean = True,
                                                 Optional createSidecarIfMissing As Boolean = True) As GeotagBatchResult
            Dim batch As New GeotagBatchResult()
            If assignments Is Nothing Then Return batch

            ' Ein Pfad darf nur EINMAL vorkommen: zweimal dieselbe Datei hiesse, sie zweimal neu zu
            ' schreiben, und die zweite Koordinate gewaenne ohne Grund.
            Dim entries As New List(Of GeotagAssignment)()
            Dim seen As New HashSet(Of String)(PathIdentity.Comparer)
            For Each entry In assignments
                If entry Is Nothing OrElse String.IsNullOrWhiteSpace(entry.FilePath) Then Continue For
                If Not seen.Add(entry.FilePath) Then Continue For
                entries.Add(entry)
            Next
            If entries.Count = 0 Then Return batch
            batch.Total = entries.Count

            ' Eine unbrauchbare Koordinate kommt gar nicht erst in die Transaktion - sie zaehlt als
            ' Fehlschlag und nennt ihre Datei, wie ueberall sonst auch.
            Dim invalid = entries.Where(Function(e) Not GeotagService.IsValidCoordinate(e.Latitude, e.Longitude)).ToList()
            For Each entry In invalid
                batch.Failed.Add(entry.FilePath)
            Next
            entries = entries.Except(invalid).ToList()
            If entries.Count = 0 Then Return batch

            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each entry In entries
                            WriteGpsCoordinates(conn, tx, entry.FilePath, entry.Latitude, entry.Longitude)
                        Next
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.SetGpsCoordinatesForEach", ex)
                batch.Failed.AddRange(entries.Select(Function(e) e.FilePath))
                Return batch
            End Try

            If Not writeToFile Then
                batch.CatalogOnly = entries.Count
                Return batch
            End If

            For Each entry In entries
                Dim written = GeotagService.WriteCoordinates(entry.FilePath, entry.Latitude, entry.Longitude,
                                                             entry.AltitudeMeters, createSidecarIfMissing)
                If Not written.Success Then
                    batch.Failed.Add(entry.FilePath)
                    If written.PlaceStaysInFile Then RestorePlaceOfFile(entry.FilePath)
                ElseIf written.Target = GeotagService.GeotagTarget.EmbeddedExif Then
                    batch.WrittenToFile += 1
                Else
                    batch.WrittenToSidecar += 1
                End If
            Next
            Return batch
        End Function

        ''' <summary>Nimmt den Aufnahmeort wieder weg: aus Datei und Beistelldatei (siehe
        ''' <see cref="GeotagService.RemoveCoordinates"/>) und aus dem Katalog, samt Ort, Land und
        ''' Kuerzel - die gehoerten zur geloeschten Koordinate.</summary>
        Public Function ClearGpsCoordinatesForMany(filePaths As IEnumerable(Of String)) As GeotagBatchResult
            Dim batch As New GeotagBatchResult()
            If filePaths Is Nothing Then Return batch
            Dim paths = filePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                                  Distinct(PathIdentity.Comparer).ToList()
            If paths.Count = 0 Then Return batch
            batch.Total = paths.Count

            ' Erst die Dateien: wo der Ort nicht herausging, bleibt er auch im Katalog stehen. Sonst
            ' saehe es nach entfernt aus, und beim naechsten Einlesen kaeme er zurueck.
            Dim cleared As New List(Of String)()
            For Each path In paths
                Dim removed = GeotagService.RemoveCoordinates(path)
                If Not removed.Success AndAlso Not removed.NothingToRemove Then
                    batch.Failed.Add(path)
                    Continue For
                End If
                cleared.Add(path)
                If removed.Target = GeotagService.GeotagTarget.EmbeddedExif Then
                    batch.WrittenToFile += 1
                ElseIf removed.Target = GeotagService.GeotagTarget.XmpSidecar Then
                    batch.WrittenToSidecar += 1
                Else
                    ' In der Datei stand gar keiner - der Katalogeintrag wird trotzdem leer. Das ist
                    ' kein Fehlschlag, sondern der haeufige Fall bei einem RAW ohne Beistelldatei.
                    batch.CatalogOnly += 1
                End If
            Next
            If cleared.Count = 0 Then Return batch

            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each path In cleared
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText =
                                    "UPDATE ImageMeta SET GpsLatitude=NULL, GpsLongitude=NULL, " &
                                    "City='', Country='', CountryCode='' WHERE FilePath=$p"
                                cmd.Parameters.AddWithValue("$p", PathKey(path))
                                cmd.ExecuteNonQuery()
                            End Using
                        Next
                        tx.Commit()
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ClearGpsCoordinatesForMany", ex)
                Return New GeotagBatchResult() With {.Total = paths.Count, .Failed = paths}
            End Try

            Return batch
        End Function

        ''' <summary>Koordinate in die Katalogspalten, danach Ort und Land dazu bestimmen.</summary>
        Private Shared Sub WriteGpsCoordinates(conn As SqliteConnection, tx As SqliteTransaction,
                                               filePath As String, latitude As Double, longitude As Double)
            ' Der Papierkorb bleibt draussen, hier wie in jedem anderen Schreibweg (siehe
            ' IsCatalogWritable). Diese eine Stelle deckt alle drei Wege ab, die Koordinaten setzen.
            If Not IsCatalogWritable(filePath) Then Return
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText =
                    "INSERT INTO ImageMeta(FilePath,GpsLatitude,GpsLongitude,City,Country,CountryCode) " &
                    "VALUES($p,$lat,$lon,'','','') " &
                    "ON CONFLICT(FilePath) DO UPDATE SET GpsLatitude=$lat, GpsLongitude=$lon, " &
                    "City='', Country='', CountryCode='', " &
                    "ClearedCopies=TRIM(REPLACE(',' || IFNULL(ClearedCopies,'') || ',', ',Place,', ','), ',')"
                ' Ein ausdruecklich gesetzter Ort hebt das Leeren im Katalog (ClearCatalogCopies) auf.
                cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                cmd.Parameters.AddWithValue("$lat", latitude)
                cmd.Parameters.AddWithValue("$lon", longitude)
                cmd.ExecuteNonQuery()
            End Using

            If Not PlaceLookupService.Enabled Then Return
            Dim hit = PlaceLookupService.Nearest(latitude, longitude)
            ' Kein Ort innerhalb der Grenze: die Felder bleiben leer, statt einen weit entfernten
            ' Namen anzuheften.
            If hit Is Nothing Then Return
            WritePlace(conn, tx, filePath, hit.Name, hit.Country, hit.CountryCode)
        End Sub

        Private Shared Sub WritePlace(conn As SqliteConnection, tx As SqliteTransaction,
                                      filePath As String, city As String, country As String,
                                      countryCode As String)
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText = "UPDATE ImageMeta SET City=$c, Country=$l, CountryCode=$k WHERE FilePath=$p"
                cmd.Parameters.AddWithValue("$c", If(city, ""))
                cmd.Parameters.AddWithValue("$l", If(country, ""))
                cmd.Parameters.AddWithValue("$k", If(countryCode, ""))
                cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                cmd.ExecuteNonQuery()
            End Using
        End Sub

    End Class

End Namespace
