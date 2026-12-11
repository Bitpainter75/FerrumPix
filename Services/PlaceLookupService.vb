Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Ein gefundener Ort MIT seiner Koordinate - fuer die Suche nach dem Namen, also die
    ''' Gegenrichtung zu <see cref="PlaceHit"/>. Wer einen Aufnahmeort von Hand setzt, tippt einen
    ''' Namen und meint den Punkt.</summary>
    Public Class PlaceMatch
        Public Property Name As String = ""
        Public Property Country As String = ""
        Public Property CountryCode As String = ""
        Public Property Latitude As Double
        Public Property Longitude As Double
        Public Property Population As Long

        ''' <summary>"Rothenburg ob der Tauber, Deutschland" - der Landesname in der Sprache der
        ''' Oberflaeche, damit die Trefferliste liest wie der Rest der Anwendung.</summary>
        Public ReadOnly Property DisplayText As String
            Get
                Dim land = PlaceLookupService.LocalizedCountry(CountryCode, Country)
                Return If(land.Length > 0, Name & ", " & land, Name)
            End Get
        End Property
    End Class

    ''' <summary>Ein Ort mit Land und der Entfernung zum gesuchten Punkt.</summary>
    Public Class PlaceHit
        Public Property Name As String = ""
        Public Property Country As String = ""

        ''' <summary>Das Laenderkuerzel nach ISO 3166 ("DE", "FR"). Es steht in der Ortstabelle und
        ''' ist der Schluessel zur UEBERSETZUNG: .NET kennt zu jedem Kuerzel den Landesnamen in jeder
        ''' Sprache, eine eigene Uebersetzungstabelle fuer 246 Laender braucht es damit nicht.</summary>
        Public Property CountryCode As String = ""

        Public Property DistanceKm As Double
    End Class

    ''' <summary>Ortsnamen zu Koordinaten, ausschliesslich vom eigenen Geraet.
    '''
    ''' WARUM NICHT UEBER EINEN DIENST IM NETZ: Der naheliegende Weg waere eine Abfrage bei einem
    ''' Geokodierer. Er scheidet aus zwei Gruenden aus. Erstens verbieten die Nutzungsbedingungen des
    ''' offenen Dienstes systematische Abfragen ausdruecklich - genau das waere ein Durchlauf ueber
    ''' einen Fotobestand - und lassen hoechstens eine Anfrage je Sekunde zu; fuer 25000 Bilder waeren
    ''' das sieben Stunden. Zweitens, und wichtiger: jede Abfrage traegt einen Aufnahmeort nach
    ''' draussen. Bei einer Anwendung, die sonst nichts sendet, waere das ein stiller Bruch mit dem,
    ''' was sie zusagt.
    '''
    ''' Stattdessen eine Tabelle aller Orte ab tausend Einwohnern neben der Anwendung (ueber denselben
    ''' Knopf wie die Modelle). Fuer die Frage "wie heisst es hier" reicht das: gebraucht wird ein
    ''' Ortsname, keine Adresse. orte-v2 traegt dazu die Region jedes Orts und die anderen Namen von
    ''' Orten, Regionen und Laendern in den Sprachen der Oberflaeche; orte-v1 bleibt lesbar.
    '''
    ''' Die Suche geht ueber ein KAESTCHEN um den Punkt und rechnet den echten Abstand nur darin.
    ''' Ohne das waere jede Abfrage ein Durchlauf durch die ganze Tabelle. Das Kaestchen waechst in
    ''' Stufen, bis etwas darin liegt - in bewohnten Gegenden reicht die erste, auf dem Meer greift
    ''' keine.</summary>
    Public NotInheritable Class PlaceLookupService

        Private Sub New()
        End Sub

        Public Const PlaceFileKey As String = "orte"

        ''' <summary>Weiter entfernte Orte gelten NICHT mehr als Aufnahmeort.
        '''
        ''' Ohne diese Grenze bekaeme jedes Foto einen Namen, auch eines mitten auf dem Atlantik -
        ''' gemessen war der naechste Ort dort 1343 km entfernt. Ein falscher Ortsname ist schlechter
        ''' als gar keiner: er landet im Filter, in der Suche und spaeter womoeglich in den
        ''' Metadaten. 50 km decken auch abgelegene Aufnahmestellen ab, ohne ins Beliebige zu
        ''' geraten.</summary>
        Public Const MaxDistanceKm As Double = 50.0

        ''' <summary>Steht die Funktion zur Verfuegung? Nur mit der Ortstabelle.</summary>
        Public Shared ReadOnly Property Available As Boolean
            Get
                Return Not String.IsNullOrEmpty(AiModelService.BestFile(PlaceFileKey))
            End Get
        End Property

        ''' <summary>Darf sie auch benutzt werden? Zusaetzlich zur vorhandenen Tabelle muss der
        ''' Benutzer sie eingeschaltet haben - dieselbe Regel wie bei der Personenerkennung. Ohne
        ''' diese Abfrage waere der Schalter in den Einstellungen ohne Wirkung, und die Tabelle
        ''' fuellte Ortsnamen, sobald sie irgendwann einmal geladen wurde.</summary>
        Public Shared ReadOnly Property Enabled As Boolean
            Get
                Return Available AndAlso AppSettingsService.Load().PhotoMapEnabled
            End Get
        End Property

        Private Shared _connectionString As String = Nothing
        Private Shared _connectionFile As String = Nothing
        Private Shared _hasNameTables As Boolean
        Private Shared ReadOnly _lock As New Object()

        ''' <summary>Die Verbindung zur Tabelle, die gerade gilt. Wird waehrend der Sitzung eine
        ''' neuere Fassung geholt (orte-v2 statt orte-v1), gilt ab dem naechsten Aufruf die neue,
        ''' und was aus der alten gemerkt war, verfaellt.</summary>
        Private Shared Function ConnectionString() As String
            SyncLock _lock
                Dim file = AiModelService.BestFile(PlaceFileKey)
                If String.IsNullOrEmpty(file) Then Return Nothing
                If _connectionString IsNot Nothing AndAlso String.Equals(file, _connectionFile, StringComparison.Ordinal) Then
                    Return _connectionString
                End If
                Dim path = AiModelService.ModelPath(file)
                If String.IsNullOrEmpty(path) Then Return Nothing
                ' Nur lesen: die Tabelle ist Beigabe, keine Ablage. Ein versehentliches Schreiben
                ' wuerde ihre Pruefsumme ungueltig machen.
                Dim cs = $"Data Source={path};Mode=ReadOnly"
                _hasNameTables = CountTables(cs, "'PlaceName','Region','RegionName','CountryName'") = 4
                _hasLabels = _hasNameTables AndAlso CountTables(cs, "'PlaceLabel'") = 1
                _searchWords.Clear()
                _displayNames.Clear()
                _connectionFile = file
                _connectionString = cs
                Return _connectionString
            End SyncLock
        End Function

        ''' <summary>Wie viele der genannten Tabellen die Datei traegt. Die Tabelle Place ist in
        ''' allen Fassungen dieselbe; orte-v2 bringt PlaceName, Region, RegionName, CountryName und
        ''' PlaceLabel dazu. Fehlen sie, bleibt alles beim Stand von v1.</summary>
        Private Shared Function CountTables(cs As String, quotedNames As String) As Integer
            Try
                Using conn = New SqliteConnection(cs)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN (" & quotedNames & ")"
                        Return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Orte.Fassung", ex)
                Return 0
            End Try
        End Function

        Private Shared _hasLabels As Boolean

        ''' <summary>Was je Ort und Sprache schon nachgeschlagen ist, nach "Sprache|Kuerzel|Name".</summary>
        Private Shared ReadOnly _displayNames As New System.Collections.Concurrent.ConcurrentDictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

        ''' <summary>Der Ortsname in der Sprache der Oberflaeche: "München" statt "Munich" auf
        ''' Deutsch, "Monaco di Baviera" auf Italienisch, "Cologne" statt "Köln" auf Englisch.
        '''
        ''' NUR FUER DIE ANZEIGE. Im Katalog bleibt der gespeicherte Name stehen; Filter, Suche und
        ''' gespeicherte Suchen vergleichen weiter mit ihm. Ein Sprachwechsel nimmt die Anzeige mit.
        '''
        ''' Uebersetzt wird nur ein Name, den die Tabelle als HAUPTNAMEN fuehrt, also einer, der aus
        ''' ihr stammt. Ein Ortsname aus der Datei ("München" in IPTC) bleibt, wie er dort steht.
        ''' Fuehren mehrere Orte des Landes denselben Hauptnamen und heissen sie in der Sprache
        ''' verschieden, bleibt es beim gespeicherten Namen; gewaehlt wird nicht.
        '''
        ''' Ohne orte-v2 mit Anzeigenamen und bei ausgeschalteter Funktion: der Name, wie er ist.</summary>
        Public Shared Function DisplayCity(city As String, countryCode As String) As String
            Dim name = If(city, "").Trim()
            If name.Length = 0 Then Return If(city, "")
            If Not Enabled Then Return name
            Dim cs = ConnectionString()
            If cs Is Nothing Then Return name
            Dim labels As Boolean
            SyncLock _lock
                labels = _hasLabels
            End SyncLock
            If Not labels Then Return name
            Dim language = DisplayLanguage()
            Dim code = If(countryCode, "").Trim().ToUpperInvariant()
            Dim key = language & "|" & code & "|" & name
            Dim known As String = Nothing
            If _displayNames.TryGetValue(key, known) Then Return known
            Dim shown = LookUpDisplayName(cs, name, code, language)
            _displayNames(key) = shown
            Return shown
        End Function

        ''' <summary>Das Sprachkuerzel, unter dem die Tabelle die Anzeigenamen fuehrt, aus der
        ''' Sprache des laufenden Ablaufs (auf der mobilen Seite die der Anfrage). Ohne Sprache gilt
        ''' Englisch, die Sprache der Oberflaeche ohne Uebersetzung.</summary>
        Private Shared Function DisplayLanguage() As String
            Dim two = LocalizationService.TextCulture.TwoLetterISOLanguageName.ToLowerInvariant()
            Select Case two
                Case "iv", "" : Return "en"
                Case "nn", "no" : Return "nb"
                Case Else : Return two
            End Select
        End Function

        Private Shared Function LookUpDisplayName(cs As String, name As String, code As String, language As String) As String
            Try
                Using conn = New SqliteConnection(cs)
                    conn.Open()
                    ' Erst wie gespeichert, dann in der ueblichen Schreibweise (CommonCasing): NOCASE
                    ' gleicht "KÖLN" und "Köln" am Ö nicht aus. Ohne Anzeigenamen bleibt der
                    ' gespeicherte Name stehen, so wie er geschrieben ist.
                    For Each candidate In {name, CommonCasing(name)}.Distinct(StringComparer.Ordinal)
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText =
                                "SELECT p.Name, (SELECT l.Name FROM PlaceLabel l WHERE l.PlaceId = p.Id AND l.Lang = $l) " &
                                "FROM Place p WHERE p.Name = $n COLLATE NOCASE AND ($c = '' OR p.CountryCode = $c)"
                            cmd.Parameters.AddWithValue("$n", candidate)
                            cmd.Parameters.AddWithValue("$c", code)
                            cmd.Parameters.AddWithValue("$l", language)
                            Dim shown As New HashSet(Of String)(StringComparer.Ordinal)
                            Dim rows = 0
                            Using reader = cmd.ExecuteReader()
                                While reader.Read()
                                    rows += 1
                                    shown.Add(If(reader.IsDBNull(1), name, reader.GetString(1)))
                                End While
                            End Using
                            If rows = 0 Then Continue For
                            If shown.Count = 1 Then Return shown.First()
                            Return name
                        End Using
                    Next
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Orte.Anzeigename", ex)
            End Try
            Return name
        End Function

        ''' <summary>Kennt die Tabelle andere Namen und Regionen (orte-v2)?</summary>
        Public Shared ReadOnly Property HasOtherNames As Boolean
            Get
                If ConnectionString() Is Nothing Then Return False
                SyncLock _lock
                    Return _hasNameTables
                End SyncLock
            End Get
        End Property

        ''' <summary>Was je Ort schon nachgeschlagen ist, nach "Kuerzel|Name". Eine Galerie mit
        ''' zehntausend Bildern hat selten mehr als ein paar hundert verschiedene Orte; ohne diesen
        ''' Speicher kostete jeder Aufbau eines Suchtexts eine Abfrage.</summary>
        Private Shared ReadOnly _searchWords As New System.Collections.Concurrent.ConcurrentDictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

        ''' <summary>Die Woerter, unter denen ein Ort AUSSER seinem gespeicherten Namen gefunden
        ''' werden soll: seine anderen Namen ("München", "Monaco di Baviera" zu "Munich", und
        ''' umgekehrt "Munich" zu einem "München" aus der Datei), seine Region mit deren Namen
        ''' ("Bavaria", "Bayern") und die Namen des Landes in den Sprachen der Oberflaeche.
        '''
        ''' Die REGION nur, wenn sie eindeutig ist: "Neustadt" gibt es in Deutschland in mehreren
        ''' Laendern, und welches gemeint war, sagt der Name allein nicht. Ein falsches Bundesland
        ''' im Suchtext waere schlechter als keins.
        '''
        ''' Leer mit orte-v1 und wenn die Funktion ausgeschaltet ist.</summary>
        Public Shared Function SearchWordsFor(city As String, countryCode As String) As String
            Dim name = If(city, "").Trim()
            Dim code = If(countryCode, "").Trim().ToUpperInvariant()
            If name.Length = 0 AndAlso code.Length = 0 Then Return ""
            If Not Enabled Then Return ""
            Dim cs = ConnectionString()
            If cs Is Nothing OrElse Not HasOtherNames Then Return ""
            Dim key = code & "|" & name
            Dim known As String = Nothing
            If _searchWords.TryGetValue(key, known) Then Return known
            Dim words = LookUpSearchWords(cs, name, code)
            _searchWords(key) = words
            Return words
        End Function

        ''' <summary>Ein Ortsname in der Schreibweise, in der die Tabelle ihn fuehrt: jedes Wort gross
        ''' begonnen, der Rest klein ("MÜNCHEN" und "münchen" zu "München").
        '''
        ''' WARUM: SQLite gleicht Gross- und Kleinschreibung (NOCASE, LIKE) nur fuer die 26
        ''' ASCII-Buchstaben aus. "MÜNCHEN" und "München" unterscheiden sich am Ü und waeren fuer die
        ''' Tabelle zwei Namen. Eine eigene Vergleichsfunktion koennte keinen Index nutzen; diese
        ''' zweite Schreibweise schon. Was ausser dem Anfangsbuchstaben gross geschrieben wird
        ''' ("McAllen"), gleicht NOCASE ohnehin aus, solange es ASCII ist.</summary>
        Private Shared Function CommonCasing(value As String) As String
            Return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.ToLowerInvariant())
        End Function

        Private Shared Function LookUpSearchWords(cs As String, name As String, code As String) As String
            Dim words As New List(Of String)()
            Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {name}
            Dim add = Sub(word As String)
                          If Not String.IsNullOrWhiteSpace(word) AndAlso seen.Add(word) Then words.Add(word)
                      End Sub
            Try
                Using conn = New SqliteConnection(cs)
                    conn.Open()
                    If name.Length > 0 Then
                        ' Der Ort unter seinem Namen ODER einem seiner anderen Namen: ein Ortsname aus
                        ' der Datei kann "München" lauten, waehrend die Tabelle "Munich" fuehrt.
                        ' Traegt ein Ort den Namen als HAUPTNAMEN, zaehlen nur solche: "Neustadt" ist
                        ' auch ein anderer Name von "Neustadt in Holstein", gemeint war aber der Ort,
                        ' den die Tabelle selbst so nennt.
                        Dim found As New List(Of (Id As Long, Name As String, Region As String, ByOtherName As Boolean))()
                        ' Erst wie geschrieben, dann in der ueblichen Schreibweise (CommonCasing):
                        ' "MÜNCHEN" aus der Datei findet sonst "München" nicht.
                        For Each candidate In {name, CommonCasing(name)}.Distinct(StringComparer.Ordinal)
                            Using cmd = conn.CreateCommand()
                                ' Zwei Abfragen statt eines OR: mit dem OR geht SQLite durch die ganze
                                ' Tabelle (gemessen 8 ms), so nimmt jede Haelfte ihren Index (0,3 ms).
                                cmd.CommandText =
                                    "SELECT Id, Name, Region, 0 FROM Place " &
                                    "WHERE Name = $n COLLATE NOCASE AND ($c = '' OR CountryCode = $c) " &
                                    "UNION SELECT Id, Name, Region, 1 FROM Place " &
                                    "WHERE Id IN (SELECT PlaceId FROM PlaceName WHERE Name = $n) AND ($c = '' OR CountryCode = $c)"
                                cmd.Parameters.AddWithValue("$n", candidate)
                                cmd.Parameters.AddWithValue("$c", code)
                                Using reader = cmd.ExecuteReader()
                                    While reader.Read()
                                        found.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3) = 1))
                                    End While
                                End Using
                            End Using
                            If found.Count > 0 Then Exit For
                        Next
                        If found.Any(Function(f) Not f.ByOtherName) Then found = found.Where(Function(f) Not f.ByOtherName).ToList()
                        Dim ids As New List(Of Long)()
                        Dim regions As New HashSet(Of String)(StringComparer.Ordinal)
                        For Each f In found
                            If ids.Contains(f.Id) Then Continue For
                            ids.Add(f.Id)
                            add(f.Name)
                            regions.Add(f.Region)
                        Next
                        For Each id In ids
                            Using cmd = conn.CreateCommand()
                                cmd.CommandText = "SELECT Name FROM PlaceName WHERE PlaceId = $id"
                                cmd.Parameters.AddWithValue("$id", id)
                                Using reader = cmd.ExecuteReader()
                                    While reader.Read()
                                        add(reader.GetString(0))
                                    End While
                                End Using
                            End Using
                        Next
                        If regions.Count = 1 Then
                            Dim region = regions.First()
                            If region.Length > 0 Then
                                Using cmd = conn.CreateCommand()
                                    cmd.CommandText = "SELECT Name FROM Region WHERE Code = $r " &
                                                      "UNION ALL SELECT Name FROM RegionName WHERE Code = $r"
                                    cmd.Parameters.AddWithValue("$r", region)
                                    Using reader = cmd.ExecuteReader()
                                        While reader.Read()
                                            add(reader.GetString(0))
                                        End While
                                    End Using
                                End Using
                            End If
                        End If
                    End If
                    If code.Length = 2 Then
                        Using cmd = conn.CreateCommand()
                            cmd.CommandText = "SELECT Name FROM CountryName WHERE Code = $c"
                            cmd.Parameters.AddWithValue("$c", code)
                            Using reader = cmd.ExecuteReader()
                                While reader.Read()
                                    add(reader.GetString(0))
                                End While
                            End Using
                        End Using
                    End If
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Orte.Suchwoerter", ex)
            End Try
            Return String.Join(" ", words)
        End Function

        ''' <summary>Der Landesname in der Sprache der Oberflaeche.
        '''
        ''' .NET kennt zu jedem ISO-Kuerzel den Landesnamen in jeder Sprache - eine eigene
        ''' Uebersetzungstabelle fuer 246 Laender waere Pflegearbeit ohne Gegenwert und in sieben
        ''' Sprachen ein Fehlerherd. Der englische Name aus der Ortstabelle bleibt der Rueckfall:
        ''' ohne Kuerzel, bei einem unbekannten Kuerzel und dort, wo das System keinen Namen kennt.
        '''
        ''' Gefragt wird die Sprache der ANWENDUNG, nicht die des Systems: wer FerrumPix auf Deutsch
        ''' stellt, will "Deutschland" lesen, auch wenn das Betriebssystem englisch laeuft.</summary>
        Public Shared Function LocalizedCountry(countryCode As String, fallback As String) As String
            Dim code = If(countryCode, "").Trim()
            If code.Length <> 2 Then Return If(fallback, "")
            Try
                Dim region As New Globalization.RegionInfo(code.ToUpperInvariant())
                Dim name = region.DisplayName
                Return If(String.IsNullOrWhiteSpace(name), If(fallback, ""), name)
            Catch
                ' Ein Kuerzel, das dieses System nicht kennt - dann der Name aus der Tabelle.
                Return If(fallback, "")
            End Try
        End Function

        Private Shared _codeByCountryName As Dictionary(Of String, String)

        ''' <summary>Das ISO-Kuerzel zu einem ENGLISCHEN Landesnamen ("Germany" -> "DE").
        '''
        ''' Fuer Ortsnamen, die von aussen kommen: ein Immich-Server benennt den Aufnahmeort selbst,
        ''' schickt aber nur den englischen Landesnamen und kein Kuerzel. Ueber den Umweg steht auch
        ''' dort der Landesname in der Sprache der Oberflaeche, statt als einziger Eintrag der Leiste
        ''' englisch dazustehen.
        '''
        ''' Gebaut wird die Zuordnung EINMAL aus den Regionen, die .NET kennt - die Ortstabelle
        ''' taugt dafuer nicht: sie ist Beigabe und fehlt womoeglich, waehrend der Serverbestand
        ''' trotzdem Orte hat. Ein unbekannter Name gibt einen leeren Text, und der Aufrufer bleibt
        ''' beim Namen, den er hat.</summary>
        Public Shared Function CountryCodeForName(countryName As String) As String
            Dim wanted = If(countryName, "").Trim()
            If wanted.Length = 0 Then Return ""
            SyncLock _lock
                If _codeByCountryName Is Nothing Then
                    Dim map As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
                    Try
                        For Each culture In CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                            Try
                                Dim region As New RegionInfo(culture.Name)
                                Dim code = region.TwoLetterISORegionName
                                If code.Length <> 2 Then Continue For
                                map(region.EnglishName) = code
                                map(region.NativeName) = code
                            Catch
                                ' Eine Kultur ohne Region (z.B. "eo") - die naechste.
                            End Try
                        Next
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Orte.Laendernamen", ex)
                    End Try
                    _codeByCountryName = map
                End If
                Dim found As String = Nothing
                If _codeByCountryName.TryGetValue(wanted, found) Then Return found
            End SyncLock
            Return ""
        End Function

        ''' <summary>Orte, deren Name so anfaengt - die GEGENRICHTUNG zu <see cref="Nearest"/>.
        '''
        ''' Dieselbe Tabelle, dieselben Zeilen, nur die andere Frage: nicht "wie heisst es
        ''' hier", sondern "wo ist das". Damit braucht das Setzen eines Aufnahmeorts von Hand keine
        ''' Karte und keine einzige Anfrage nach draussen.
        '''
        ''' NACH EINWOHNERZAHL, absteigend. "Berlin" gibt es 30 Mal, und gemeint ist fast immer das
        ''' mit den dreieinhalb Millionen und nicht das mit den 2019 in Pennsylvania. Ohne diese
        ''' Sortierung waere die Liste eine Zufallsauswahl.
        '''
        ''' Gesucht wird am ANFANG des Namens. Wer "burg" tippt, meint kaum "Rothenburg" - eine
        ''' Suche mitten im Wort kann den Index nicht nutzen und liefert dazu Treffer, die niemand
        ''' erwartet hat.
        '''
        ''' Mit orte-v2 auch unter den ANDEREN Namen: "München" findet den Ort, den die Tabelle als
        ''' "Munich" fuehrt, und er steht dann so in der Liste, wie er getippt wurde.</summary>
        Public Shared Function Search(namePrefix As String, Optional maxResults As Integer = 25) As List(Of PlaceMatch)
            Dim result As New List(Of PlaceMatch)()
            Dim prefix = If(namePrefix, "").Trim()
            If prefix.Length < 2 Then Return result
            Dim cs = ConnectionString()
            If cs Is Nothing Then Return result
            Dim otherNames = HasOtherNames

            Try
                Using conn = New SqliteConnection(cs)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        ' ESCAPE, sonst wuerde ein Prozentzeichen im Suchtext zum Platzhalter und
                        ' ein Unterstrich zu "irgendein Zeichen" - beides kommt in Ortsnamen vor.
                        ' $q ist das Getippte in der ueblichen Schreibweise (CommonCasing): "MÜN"
                        ' findet sonst "München" nicht, LIKE gleicht nur ASCII aus.
                        If otherNames Then
                            cmd.CommandText =
                                "SELECT p.Name, p.Country, p.CountryCode, p.Lat, p.Lon, p.Population, " &
                                "(SELECT n.Name FROM PlaceName n WHERE n.PlaceId = p.Id AND (n.Name LIKE $p ESCAPE '\' OR n.Name LIKE $q ESCAPE '\') ORDER BY n.Name LIMIT 1) " &
                                "FROM Place p " &
                                "WHERE p.Name LIKE $p ESCAPE '\' OR p.Name LIKE $q ESCAPE '\' " &
                                "OR p.Id IN (SELECT PlaceId FROM PlaceName WHERE Name LIKE $p ESCAPE '\' OR Name LIKE $q ESCAPE '\') " &
                                "ORDER BY p.Population DESC, p.Name LIMIT $n"
                        Else
                            cmd.CommandText =
                                "SELECT Name, Country, CountryCode, Lat, Lon, Population, NULL FROM Place " &
                                "WHERE Name LIKE $p ESCAPE '\' OR Name LIKE $q ESCAPE '\' " &
                                "ORDER BY Population DESC, Name LIMIT $n"
                        End If
                        cmd.Parameters.AddWithValue("$p", EscapeLike(prefix) & "%")
                        cmd.Parameters.AddWithValue("$q", EscapeLike(CommonCasing(prefix)) & "%")
                        cmd.Parameters.AddWithValue("$n", Math.Max(1, maxResults))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                Dim name = reader.GetString(0)
                                ' Passt der Hauptname nicht zum Getippten, kam der Treffer ueber
                                ' einen anderen Namen, und der steht dann in der Liste.
                                If Not reader.IsDBNull(6) AndAlso
                                   Not name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase) Then
                                    name = reader.GetString(6)
                                End If
                                result.Add(New PlaceMatch With {
                                    .Name = name,
                                    .Country = reader.GetString(1),
                                    .CountryCode = If(reader.IsDBNull(2), "", reader.GetString(2)),
                                    .Latitude = reader.GetDouble(3),
                                    .Longitude = reader.GetDouble(4),
                                    .Population = reader.GetInt64(5)})
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Orte.Suchen", ex)
            End Try
            Return result
        End Function

        Private Shared Function EscapeLike(value As String) As String
            Return value.Replace("\", "\\").Replace("%", "\%").Replace("_", "\_")
        End Function

        ''' <summary>Der naechstgelegene Ort, oder Nothing, wenn keiner nah genug liegt.</summary>
        Public Shared Function Nearest(latitude As Double, longitude As Double) As PlaceHit
            If Double.IsNaN(latitude) OrElse Double.IsNaN(longitude) Then Return Nothing
            If latitude < -90 OrElse latitude > 90 OrElse longitude < -180 OrElse longitude > 180 Then Return Nothing
            Dim cs = ConnectionString()
            If cs Is Nothing Then Return Nothing

            Try
                Using conn = New SqliteConnection(cs)
                    conn.Open()
                    ' In Stufen weiten. Die erste deckt bewohnte Gegenden ab; die letzte reicht
                    ' knapp ueber die Hoechstentfernung hinaus, damit ein Ort am Rand nicht durch
                    ' das Kaestchen faellt.
                    For Each boxDegrees In New Double() {0.15, 0.5, 1.0}
                        Dim hit = NearestInBox(conn, latitude, longitude, boxDegrees)
                        If hit IsNot Nothing Then
                            If hit.DistanceKm > MaxDistanceKm Then Return Nothing
                            Return hit
                        End If
                    Next
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Orte.Nachschlagen", ex)
            End Try
            Return Nothing
        End Function

        Private Shared Function NearestInBox(conn As SqliteConnection, lat As Double, lon As Double,
                                             boxDegrees As Double) As PlaceHit
            ' Ein Grad Laenge ist am Aequator so lang wie ein Grad Breite und schrumpft zu den Polen
            ' hin auf null. Ohne diese Korrektur waere das Kaestchen in Nordeuropa viel zu schmal.
            Dim cosLat = Math.Max(0.05, Math.Cos(lat * Math.PI / 180.0))
            Dim lonSpan = boxDegrees / cosLat

            Using cmd = conn.CreateCommand()
                ' DIE DATUMSGRENZE. Die Laenge laeuft bei 180 Grad auf minus 180 um. Ein Foto bei
                ' 179,9 Grad bekam mit einem einzigen Bereich ein Kaestchen von 179,7 bis 180,1 - das
                ' liegt zur Haelfte ausserhalb jedes gespeicherten Wertes, und der Ort bei minus
                ' 179,9 Grad, keine 20 km entfernt, fiel heraus. Ueberschreitet das Kaestchen die
                ' Grenze, wird es deshalb in ZWEI Bereiche zerlegt, einen an jedem Ende.
                ' Die Entfernungsrechnung selbst kommt damit zurecht: sie geht ueber den Sinus der
                ' halben Differenz, und der ist ueber die Grenze hinweg richtig.
                Dim lonMin = lon - lonSpan
                Dim lonMax = lon + lonSpan
                Dim lonCondition As String
                If lonSpan >= 180.0 Then
                    ' Das Kaestchen umspannt die ganze Erde - dann gibt es in der Laenge nichts mehr
                    ' einzugrenzen.
                    lonCondition = "Lon BETWEEN -180 AND 180"
                ElseIf lonMax > 180.0 Then
                    lonCondition = "(Lon BETWEEN $lonMin AND 180 OR Lon BETWEEN -180 AND $lonMax)"
                    cmd.Parameters.AddWithValue("$lonMin", lonMin)
                    cmd.Parameters.AddWithValue("$lonMax", lonMax - 360.0)
                ElseIf lonMin < -180.0 Then
                    lonCondition = "(Lon BETWEEN $lonMin AND 180 OR Lon BETWEEN -180 AND $lonMax)"
                    cmd.Parameters.AddWithValue("$lonMin", lonMin + 360.0)
                    cmd.Parameters.AddWithValue("$lonMax", lonMax)
                Else
                    lonCondition = "Lon BETWEEN $lonMin AND $lonMax"
                    cmd.Parameters.AddWithValue("$lonMin", lonMin)
                    cmd.Parameters.AddWithValue("$lonMax", lonMax)
                End If

                cmd.CommandText =
                    "SELECT Name, Country, Lat, Lon, CountryCode FROM Place " &
                    "WHERE Lat BETWEEN $latMin AND $latMax AND " & lonCondition
                cmd.Parameters.AddWithValue("$latMin", lat - boxDegrees)
                cmd.Parameters.AddWithValue("$latMax", lat + boxDegrees)

                Dim best As PlaceHit = Nothing
                Dim bestKm As Double = Double.MaxValue
                Using reader = cmd.ExecuteReader()
                    While reader.Read()
                        Dim pLat = reader.GetDouble(2)
                        Dim pLon = reader.GetDouble(3)
                        Dim km = DistanceKm(lat, lon, pLat, pLon)
                        If km < bestKm Then
                            bestKm = km
                            best = New PlaceHit With {
                                .Name = reader.GetString(0),
                                .Country = reader.GetString(1),
                                .CountryCode = If(reader.IsDBNull(4), "", reader.GetString(4)),
                                .DistanceKm = km}
                        End If
                    End While
                End Using
                Return best
            End Using
        End Function

        ''' <summary>Abstand zweier Punkte auf der Kugel. Die einfache ebene Naeherung reicht hier
        ''' nicht: sie liegt in Nordeuropa deutlich daneben, und der Abstand entscheidet ueber die
        ''' Hoechstentfernung.</summary>
        Private Shared Function DistanceKm(lat1 As Double, lon1 As Double,
                                           lat2 As Double, lon2 As Double) As Double
            Const EarthRadiusKm As Double = 6371.0
            Dim dLat = (lat2 - lat1) * Math.PI / 180.0
            Dim dLon = (lon2 - lon1) * Math.PI / 180.0
            Dim a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                    Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                    Math.Sin(dLon / 2) * Math.Sin(dLon / 2)
            Return EarthRadiusKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a))
        End Function

    End Class

End Namespace
