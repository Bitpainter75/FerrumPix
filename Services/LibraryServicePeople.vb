Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Eine Person mit der Anzahl Bilder, in denen sie vorkommt.</summary>
    Public Class PersonEntry
        Public Property Id As String = ""
        Public Property Name As String = ""
        Public Property ImageCount As Integer

        ''' <summary>Die Sammelgruppe fuer herausgeloeste Gesichter. Sie ist KEINE Person, und das
        ''' hat Folgen: sie zieht nichts an (siehe LoadPersonCentroidsLocked) und nimmt keinen Namen
        ''' an (siehe ApplyPersonName).</summary>
        Public Property IsUnknownBin As Boolean
        ''' <summary>Eine Person ohne Namen ist der Normalfall direkt nach der Erkennung: die
        ''' Gruppe steht, der Name kommt vom Benutzer und oft erst viel spaeter.</summary>
        Public ReadOnly Property IsNamed As Boolean
            Get
                Return Not String.IsNullOrWhiteSpace(Name)
            End Get
        End Property
    End Class

    Partial Public Class LibraryService

        ''' <summary>Ab wann zwei Gesichter als dieselbe Person gelten. Liegt im Erkennungsdienst,
        ''' damit Schwelle und Messung an einer Stelle stehen.
        '''
        ''' BEI JEDEM ZUGRIFF gelesen und nicht einmal gemerkt: sie haengt am Vergleichsmodell, und
        ''' das kann zur Laufzeit dazukommen - wer die grosse Datei erst waehrend der Sitzung holt,
        ''' rechnete sonst mit der Schwelle des kleinen weiter.</summary>
        Private Shared ReadOnly Property SameThreshold As Double
            Get
                Return FaceDetectionService.SamePersonThreshold
            End Get
        End Property

        ' VERWORFEN: ein Mindestabstand zur zweitbesten Gruppe. Der Gedanke war, einen Muenzwurf
        ' zwischen zwei fast gleich guten Gruppen zu vermeiden. Gemessen hat er das Gegenteil
        ' bewirkt: zwei Gruppen mit fast gleicher Mitte - und genau die entstehen, wenn dieselbe
        ' Person einmal geteilt wurde - machen JEDE weitere Aufnahme zum Grenzfall, und es entsteht
        ' eine dritte, vierte, fuenfte Gruppe. Fuer den Nutzen gibt es keine Messung, fuer den
        ' Schaden eine.

        ' ── Was muss ueberhaupt gescannt werden ──────────────────────────────────

        ''' <summary>Braucht dieses Bild einen Durchlauf? Nur, wenn es noch nie gescannt wurde oder
        ''' sich seither geaendert hat.
        '''
        ''' Auch ein Bild OHNE Gesichter wird als gescannt vermerkt. Ohne das wuerde jeder weitere
        ''' Lauf ueber einen Landschaftsordner alles erneut durchsuchen - und das sind gerade die
        ''' Ordner, in denen nie etwas gefunden wird.</summary>
        Public Function NeedsFaceScan(filePath As String, sourceModifiedAt As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT SourceModifiedAt FROM ScannedImage WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Dim r = cmd.ExecuteScalar()
                    If r Is Nothing OrElse TypeOf r Is DBNull Then Return True
                    ' Die Zeit darin als Zeitpunkt, auf der groberen Genauigkeit (FileTimeStamp).
                    Return Not FileTimeStamp.SameText(CStr(r), sourceModifiedAt)
                End Using
            End Using
        End Function

        ''' <summary>Vermerkt ein Bild als durchsucht, das sich nicht lesen liess. Anders als
        ''' <see cref="SaveFaces"/> mit leerer Liste bleiben die schon bekannten Gesichter stehen.</summary>
        Public Sub MarkFaceScanUnreadable(filePath As String, sourceModifiedAt As String)
            If String.IsNullOrWhiteSpace(filePath) OrElse FileOrigin.IsStale(filePath) Then Return
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction(), cmd = conn.CreateCommand()
                    If FileOrigin.Blocks(filePath) Then Return
                    cmd.Transaction = tx
                    cmd.CommandText =
                        "INSERT INTO ScannedImage(FilePath,SourceModifiedAt,FaceCount,ScannedAt) " &
                        "VALUES($p,$m,(SELECT COUNT(*) FROM Face WHERE FilePath=$p),$t) " &
                        "ON CONFLICT(FilePath) DO UPDATE SET SourceModifiedAt=excluded.SourceModifiedAt, " &
                        "FaceCount=excluded.FaceCount, ScannedAt=excluded.ScannedAt"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    cmd.Parameters.AddWithValue("$m", If(sourceModifiedAt, ""))
                    cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
                    cmd.ExecuteNonQuery()
                    tx.Commit()
                End Using
            End Using
        End Sub

        ''' <summary>Traegt das Ergebnis eines Durchlaufs ein: alte Gesichter dieses Bildes weg, neue
        ''' hin, und jedes neue Gesicht einer Person zuordnen.
        '''
        ''' Die alten Gesichter werden GELOESCHT und nicht ergaenzt - ein zweiter Lauf ueber ein
        ''' geaendertes Bild soll nicht dieselbe Person doppelt eintragen. Personen bleiben dabei
        ''' bestehen, auch wenn sie dadurch vorruebergehend ohne Gesicht dastehen; ihr Name ist
        ''' Handarbeit des Benutzers und darf nicht an einem Neu-Scan haengen.</summary>
        Public Sub SaveFaces(filePath As String, sourceModifiedAt As String,
                             faces As IReadOnlyList(Of DetectedFace))
            If String.IsNullOrWhiteSpace(filePath) OrElse FileOrigin.IsStale(filePath) Then Return

            ' Die Mitten werden waehrend der Transaktion FORTGESCHRIEBEN, damit jedes weitere
            ' Gesicht dieses Bildes gegen den aktuellen Stand vergleicht. Kommt die Transaktion nicht
            ' durch, ist die Datenbank unveraendert und der Speicher waere die einzige Stelle, an der
            ' die Aenderung noch stuende - deshalb fliegt er dann weg und wird neu gelesen.
            Dim committed = False
            Try
                SaveFacesCore(filePath, sourceModifiedAt, faces, committed)
            Finally
                If Not committed Then InvalidateCentroids()
                ' Ein erkanntes Gesicht einer benannten Person bringt ihren Namen ins Bild.
                SearchVocabulary.Invalidate()
            End Try
        End Sub

        ''' <summary>Der Rumpf von <see cref="SaveFaces"/>. Eigene Methode, damit das Absichern der
        ''' Gruppenmitten oben in zwei Zeilen steht, statt die ganze Transaktion eine Ebene tiefer zu
        ''' schieben.</summary>
        ''' <param name="committed">Wird auf True gesetzt, sobald die Transaktion durch ist.</param>
        Private Sub SaveFacesCore(filePath As String, sourceModifiedAt As String,
                                  faces As IReadOnlyList(Of DetectedFace), ByRef committed As Boolean)
            Dim stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)

            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    If FileOrigin.Blocks(filePath) Then Return
                    ' HANDARBEIT BLEIBT STEHEN. Wer einen Namen eingetragen oder eine
                    ' Fehlzuordnung geloest hat, hat damit entschieden - ein erneuter Durchlauf
                    ' darf das nicht ueberschreiben. Diese Gesichter werden weder geloescht noch
                    ' neu angelegt; ein neuer Fund, der auf demselben Fleck liegt, faellt weg.
                    ' Dasselbe gilt fuer ein von Hand AUFGEZOGENES Gesicht (IsDrawn), auch wenn
                    ' seine Zuordnung nur ein Vorschlag ist: die Erkennung hat es nicht gefunden
                    ' und faende es beim Neulauf auch nicht wieder.
                    Dim manual As New List(Of (X As Double, Y As Double, W As Double, H As Double))()
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "SELECT X, Y, Width, Height FROM Face WHERE FilePath=$p AND (IsManual=1 OR IsDrawn=1)"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                manual.Add((reader.GetDouble(0), reader.GetDouble(1),
                                            reader.GetDouble(2), reader.GetDouble(3)))
                            End While
                        End Using
                    End Using

                    ' Was gleich geloescht wird, faellt aus den Gruppenmitten heraus - sonst zoege
                    ' ein erneuter Durchlauf gegen Mitten, in denen die eigenen alten Gesichter
                    ' noch stecken. Gelesen VOR dem Loeschen, angewandt NACH dem Commit.
                    Dim removedFromCentroids As New List(Of (PersonId As String, Vector As Single()))()
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "SELECT f.PersonId, f.Embedding FROM Face f " &
                                          "JOIN Person p ON p.Id = f.PersonId " &
                                          "WHERE f.FilePath=$p AND f.IsManual=0 AND f.IsDrawn=0 " &
                                          "AND f.Embedding IS NOT NULL AND p.IsUnknownBin=0"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                removedFromCentroids.Add((reader.GetString(0),
                                                          FromBlob(CType(reader.GetValue(1), Byte()))))
                            End While
                        End Using
                    End Using

                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Face WHERE FilePath=$p AND IsManual=0 AND IsDrawn=0"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.ExecuteNonQuery()
                    End Using
                    ' Der Speicher muss die Loeschung schon KENNEN, bevor das erste neue Gesicht
                    ' zugeordnet wird - sonst verglichen die neuen Gesichter gegen die alten
                    ' Mitten desselben Bildes.
                    RemoveFromCentroids(removedFromCentroids)

                    Dim written = 0
                    ' EINE PERSON STEHT EINMAL AUF EINEM BILD. Wer hier schon zugeordnet wurde,
                    ' kommt fuer die uebrigen Gesichter DESSELBEN Bildes nicht mehr in Frage.
                    '
                    ' Der Grund ist gemessen: auf einem Gruppenfoto lieferte die Verfeinerung fuer
                    ' zwei benachbarte Gesichter zweimal dasselbe, beide bekamen dieselbe
                    ' Merkmalsreihe und landeten in einer Gruppe - 158 von 240 Bildern trugen
                    ' dieselbe Person mehrfach. Die Ursache ist behoben, aber die Regel bleibt: sie
                    ' kostet nichts und faengt jede weitere Verwechslung dieser Art ab. Der Preis
                    ' waere ein Bild, auf dem jemand zweimal zu sehen ist (Spiegel, Foto im Foto) -
                    ' dort entsteht eine zweite Gruppe, und die verschmilzt beim Benennen.
                    Dim usedOnThisImage As New HashSet(Of String)(StringComparer.Ordinal)
                    ' Die von Hand gesetzten Gesichter sind schon vergeben - ihre Personen kommen
                    ' fuer die uebrigen Gesichter dieses Bildes nicht mehr in Frage.
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        ' OHNE die Sammelgruppe: auf einem Bild koennen mehrere herausgeloeste
                        ' Gesichter liegen, und sie alle gehoeren in denselben Ablagekorb.
                        cmd.CommandText = "SELECT f.PersonId FROM Face f " &
                                          "JOIN Person p ON p.Id = f.PersonId " &
                                          "WHERE f.FilePath=$p AND (f.IsManual=1 OR f.IsDrawn=1) AND p.IsUnknownBin=0"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                usedOnThisImage.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using

                    If faces IsNot Nothing Then
                        For Each face In faces
                            ' Liegt hier schon ein von Hand gesetztes Gesicht, gilt dieses.
                            If OverlapsManual(manual, face) Then Continue For
                            Dim personId As String = Nothing
                            ' Ohne Merkmale keine Person: das Gesicht ist zu klein aufgeloest
                            ' (siehe FaceDetectionService.MinimumRasterSize). Es wird trotzdem
                            ' eingetragen - gefunden wurde es ja.
                            ' Unbrauchbare Merkmale (NaN, lauter Nullen) zaehlen wie keine.
                            Dim hasEmbedding = FaceDetectionService.IsUsableEmbedding(face.Embedding)
                            If hasEmbedding Then
                                personId = MatchOrCreatePersonLocked(conn, tx, face.Embedding, stamp, usedOnThisImage)
                                If personId IsNot Nothing Then usedOnThisImage.Add(personId)
                            End If

                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText =
                                    "INSERT INTO Face(Id,FilePath,PersonId,X,Y,Width,Height,Score,Embedding,ScannedAt) " &
                                    "VALUES($id,$p,$person,$x,$y,$w,$h,$s,$e,$t)"
                                cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"))
                                cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                                cmd.Parameters.AddWithValue("$person", If(personId, CObj(DBNull.Value)))
                                cmd.Parameters.AddWithValue("$x", CDbl(face.X))
                                cmd.Parameters.AddWithValue("$y", CDbl(face.Y))
                                cmd.Parameters.AddWithValue("$w", CDbl(face.Width))
                                cmd.Parameters.AddWithValue("$h", CDbl(face.Height))
                                cmd.Parameters.AddWithValue("$s", CDbl(face.Score))
                                cmd.Parameters.AddWithValue("$e", If(hasEmbedding, CObj(ToBlob(face.Embedding)),
                                                                     CObj(DBNull.Value)))
                                cmd.Parameters.AddWithValue("$t", stamp)
                                cmd.ExecuteNonQuery()
                            End Using
                            ' Erst NACH dem Eintrag in die Mitten: das naechste Gesicht dieses
                            ' Bildes soll bereits dagegen vergleichen koennen.
                            If personId IsNot Nothing Then AddToCentroids(personId, face.Embedding)
                            written += 1
                        Next
                    End If
                    written += manual.Count

                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText =
                            "INSERT INTO ScannedImage(FilePath,SourceModifiedAt,FaceCount,ScannedAt) " &
                            "VALUES($p,$m,$c,$t) " &
                            "ON CONFLICT(FilePath) DO UPDATE SET SourceModifiedAt=excluded.SourceModifiedAt, " &
                            "FaceCount=excluded.FaceCount, ScannedAt=excluded.ScannedAt"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.Parameters.AddWithValue("$m", If(sourceModifiedAt, ""))
                        cmd.Parameters.AddWithValue("$c", written)
                        cmd.Parameters.AddWithValue("$t", stamp)
                        cmd.ExecuteNonQuery()
                    End Using

                    tx.Commit()
                    committed = True
                End Using
            End Using
        End Sub

        ''' <summary>Liegt an dieser Stelle schon ein von Hand gesetztes Gesicht?
        '''
        ''' Verglichen wird die Ueberdeckung, nicht die Gleichheit: der Erkenner findet dasselbe
        ''' Gesicht beim naechsten Lauf ein paar Bildpunkte versetzt, und ein exakter Vergleich
        ''' liesse dann zwei Eintraege fuer dasselbe Gesicht entstehen.</summary>
        Private Shared Function OverlapsManual(manual As List(Of (X As Double, Y As Double, W As Double, H As Double)),
                                               face As DetectedFace) As Boolean
            If manual Is Nothing OrElse manual.Count = 0 Then Return False
            Dim faceCenterX = CDbl(face.X) + face.Width / 2
            Dim faceCenterY = CDbl(face.Y) + face.Height / 2

            For Each m In manual
                Dim x1 = Math.Max(m.X, CDbl(face.X))
                Dim y1 = Math.Max(m.Y, CDbl(face.Y))
                Dim x2 = Math.Min(m.X + m.W, CDbl(face.X) + face.Width)
                Dim y2 = Math.Min(m.Y + m.H, CDbl(face.Y) + face.Height)
                Dim intersection = Math.Max(0.0, x2 - x1) * Math.Max(0.0, y2 - y1)
                Dim union = m.W * m.H + CDbl(face.Width) * face.Height - intersection
                If union > 0 AndAlso intersection / union >= 0.4 Then Return True

                ' ZWEITES KRITERIUM: liegt eine Mitte im anderen Kasten, ist es derselbe Kopf.
                ' Die Ueberdeckung allein reicht nicht - ein erneuter Lauf setzt den Kasten
                ' gelegentlich etwas versetzt oder deutlich groesser, und dann faellt derselbe Kopf
                ' unter die Grenze. Er bekaeme eine neue Zeile, wuerde normal gruppiert, und ein
                ' Gesicht, das der Benutzer als "Unbekannt" abgelegt hat, staende wieder als Person
                ' in der Wand. Genau das darf nicht passieren.
                If faceCenterX >= m.X AndAlso faceCenterX <= m.X + m.W AndAlso
                   faceCenterY >= m.Y AndAlso faceCenterY <= m.Y + m.H Then Return True
                Dim mCenterX = m.X + m.W / 2
                Dim mCenterY = m.Y + m.H / 2
                If mCenterX >= face.X AndAlso mCenterX <= face.X + face.Width AndAlso
                   mCenterY >= face.Y AndAlso mCenterY <= face.Y + face.Height Then Return True
            Next
            Return False
        End Function

        ' ── Die Sammelgruppe ─────────────────────────────────────────────────────

        ''' <summary>Die eine Gruppe, in die herausgeloeste Gesichter wandern - angelegt, sobald sie
        ''' zum ersten Mal gebraucht wird.
        '''
        ''' WARUM ueberhaupt eine Sammelgruppe: ohne sie bekaeme jedes herausgeloeste Gesicht eine
        ''' eigene Gruppe, und nach zwanzig Korrekturen staende die Wand voller Einzelkacheln. Mit
        ''' ihr gibt es EINEN Ort fuer alles, was nicht dazugehoert.
        '''
        ''' UND WARUM SIE KEINE PERSON IST: eine Gruppe aus lauter verschiedenen Menschen haette eine
        ''' Mitte, die nichts bedeutet - und zugeordnet wird gegen die Mitte. Sie waere ein Magnet
        ''' fuer jedes unsichere Gesicht und wuerde beim naechsten Durchlauf alles einsammeln.
        ''' Deshalb steht sie in KEINEM Vergleich (<see cref="LoadPersonCentroidsLocked"/>) und nimmt
        ''' keinen Namen an (<see cref="ApplyPersonName"/>). Sie ist ein Ablagekorb, keine Person.</summary>
        Public Function GetOrCreateUnknownBin() As String
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Return GetOrCreateUnknownBinLocked(conn, Nothing)
            End Using
        End Function

        Private Shared Function GetOrCreateUnknownBinLocked(conn As SqliteConnection, tx As SqliteTransaction) As String
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText = "SELECT Id FROM Person WHERE IsUnknownBin=1 LIMIT 1"
                Dim r = cmd.ExecuteScalar()
                If r IsNot Nothing AndAlso Not TypeOf r Is DBNull Then Return CStr(r)
            End Using

            Dim newId = Guid.NewGuid().ToString("N")
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText = "INSERT INTO Person(Id,Name,CreatedAt,IsUnknownBin) VALUES($id,'',$t,1)"
                cmd.Parameters.AddWithValue("$id", newId)
                cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
                cmd.ExecuteNonQuery()
            End Using
            Return newId
        End Function

        Public Function IsUnknownBin(personId As String) As Boolean
            If String.IsNullOrWhiteSpace(personId) Then Return False
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT IsUnknownBin FROM Person WHERE Id=$id"
                    cmd.Parameters.AddWithValue("$id", personId)
                    Dim r = cmd.ExecuteScalar()
                    Return r IsNot Nothing AndAlso Not TypeOf r Is DBNull AndAlso CInt(r) <> 0
                End Using
            End Using
        End Function

        ' ── Zuordnung ────────────────────────────────────────────────────────────

        ''' <summary>Sucht die Person, zu der dieses Gesicht am besten passt, und legt sonst eine neue
        ''' an.
        '''
        ''' VERGLICHEN WIRD GEGEN DEN MITTELWERT aller Gesichter einer Person, nicht gegen ein
        ''' einzelnes. Der Grund ist gemessen: die hoechste Aehnlichkeit zwischen zwei FREMDEN lag
        ''' bei 0,35, die Schwelle liegt bei 0,363 - ein Hundertstel Abstand. Gegen ein einzelnes
        ''' unguenstiges Vorkommen (Gegenlicht, Halbprofil) waere eine Fehlzuordnung damit eine Frage
        ''' der Tagesform. Der Mittelwert ueber mehrere Aufnahmen mittelt genau diese Ausreisser weg.
        '''
        ''' Der Vergleich laeuft GLOBAL ueber den ganzen Bestand, nicht ueber den gerade laufenden
        ''' Ordner. Sonst waere dieselbe Person je Ordner eine andere - und weil die Erkennung
        ''' bewusst ordnerweise ausgeloest wird, waere das der Regelfall statt der Ausnahme.</summary>
        ''' <param name="excluded">Personen, die auf DIESEM Bild schon vergeben sind.</param>
        Private Function MatchOrCreatePersonLocked(conn As SqliteConnection, tx As SqliteTransaction,
                                                   embedding As Single(), stamp As String,
                                                   excluded As HashSet(Of String)) As String
            Dim bestId As String = Nothing
            Dim bestScore As Double = 0

            For Each kv In LoadPersonCentroidsLocked(conn, tx)
                If excluded IsNot Nothing AndAlso excluded.Contains(kv.Key) Then Continue For
                Dim score = FaceDetectionService.Similarity(embedding, kv.Value)
                If score > bestScore Then
                    bestScore = score
                    bestId = kv.Key
                End If
            Next

            If bestId IsNot Nothing AndAlso bestScore >= SameThreshold Then Return bestId

            Dim newId = Guid.NewGuid().ToString("N")
            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                cmd.CommandText = "INSERT INTO Person(Id,Name,CreatedAt) VALUES($id,'',$t)"
                cmd.Parameters.AddWithValue("$id", newId)
                cmd.Parameters.AddWithValue("$t", stamp)
                cmd.ExecuteNonQuery()
            End Using
            Return newId
        End Function

        ' ── Die Gruppenmitten ────────────────────────────────────────────────────
        '
        ' GEHALTEN WIRD DIE SUMME, NICHT DER MITTELWERT. Aus Summe und Anzahl laesst sich die Mitte
        ' jederzeit ausrechnen, und beide lassen sich fortschreiben: ein Gesicht kommt dazu, eines
        ' faellt weg. Aus einem Mittelwert allein ginge das nicht zurueck.
        '
        ' WARUM UEBERHAUPT: die Mitten wurden bei JEDEM einzelnen Gesicht neu ueber den GANZEN
        ' Bestand gelesen. Der Aufwand wuchs damit im Quadrat der Gesichterzahl. Gemessen am Bestand
        ' sind 571 Reihen zu 2048 Byte rund 1,17 MB je Durchgang - bei 664 Gesichtern faellt das
        ' nicht auf. Bei den 25000 Bildern, von denen die Planung ausgeht, sind es gut 37000
        ' Gesichter: 76 MB je Durchgang, 37000 mal gelesen, zusammen ueber zwei Terabyte allein fuer
        ' die Mitten. Das ist mehr, als die Erkennung selbst kostet.
        '
        ' Der alte Kommentar nannte die PERSONENzahl als Maßstab. Das war die falsche Groesse: die
        ' Personenzahl bestimmt nur, wie viele Mitten herauskommen - gelesen wurde ueber alle
        ' GESICHTER.

        Private _centroidSums As Dictionary(Of String, Double())
        Private _centroidCounts As Dictionary(Of String, Integer)

        ''' <summary>Die gemerkten Mitten wegwerfen. Ruft JEDE Aenderung, die Gesichter zwischen
        ''' Personen bewegt oder Personen entfernt - dort ist das Fortschreiben nicht die Muehe wert,
        ''' weil es Handgriffe einzeln und selten sind, waehrend der Durchlauf zehntausende Gesichter
        ''' hintereinander eintraegt.</summary>
        Private Sub InvalidateCentroids()
            SyncLock _centroidLock
                _centroidSums = Nothing
                _centroidCounts = Nothing
            End SyncLock
            ' Dieselben Handgriffe (Benennen, Verschieben, Entfernen) aendern die Personennamen
            ' je Bild im Wortvorrat der Suche.
            SearchVocabulary.Invalidate()
        End Sub

        Private ReadOnly _centroidLock As New Object()

        ''' <summary>Je Person der Mittelwert ihrer Merkmalsreihen.
        '''
        ''' Gelesen wird die Datenbank nur beim ERSTEN Mal und nach jeder Aenderung, die die Mitten
        ''' verschiebt. Danach steht die Summe im Speicher und wird fortgeschrieben.</summary>
        Private Function LoadPersonCentroidsLocked(conn As SqliteConnection,
                                                   tx As SqliteTransaction) As Dictionary(Of String, Single())
            SyncLock _centroidLock
                EnsureCentroidsLocked(conn, tx)

                Dim result As New Dictionary(Of String, Single())(StringComparer.Ordinal)
                For Each kv In _centroidSums
                    Dim n = Math.Max(1, _centroidCounts(kv.Key))
                    Dim mean(kv.Value.Length - 1) As Single
                    For i = 0 To kv.Value.Length - 1
                        mean(i) = CSng(kv.Value(i) / n)
                    Next
                    result(kv.Key) = mean
                Next
                Return result
            End SyncLock
        End Function

        ''' <summary>Baut Summe und Anzahl je Person aus der Datenbank auf, falls sie fehlen.</summary>
        Private Sub EnsureCentroidsLocked(conn As SqliteConnection, tx As SqliteTransaction)
            If _centroidSums IsNot Nothing Then Return

            Dim sums As New Dictionary(Of String, Double())(StringComparer.Ordinal)
            Dim counts As New Dictionary(Of String, Integer)(StringComparer.Ordinal)

            Using cmd = conn.CreateCommand()
                cmd.Transaction = tx
                ' Die Sammelgruppe bleibt AUSSEN VOR. Ihre Mitte waere der Durchschnitt lauter
                ' verschiedener Menschen - ein Magnet, der beim naechsten Durchlauf alles
                ' Unsichere einsammelt.
                cmd.CommandText = "SELECT f.PersonId, f.Embedding FROM Face f " &
                                  "JOIN Person p ON p.Id = f.PersonId " &
                                  "WHERE f.Embedding IS NOT NULL AND p.IsUnknownBin=0"
                Using reader = cmd.ExecuteReader()
                    While reader.Read()
                        Dim id = reader.GetString(0)
                        Dim vec = FromBlob(CType(reader.GetValue(1), Byte()))
                        AddToCentroidLocked(sums, counts, id, vec)
                    End While
                End Using
            End Using

            _centroidSums = sums
            _centroidCounts = counts
        End Sub

        ''' <summary>Eine Merkmalsreihe zur Summe einer Person schlagen.
        '''
        ''' Die ERSTE Reihe legt die Laenge fest, jede abweichende faellt weg - nach einem
        ''' Modellwechsel liegen alte 128er-Reihen neben neuen 512ern, und die beschreiben etwas
        ''' voellig anderes. Dieselbe Sperre wie in <see cref="FaceDetectionService.Similarity"/>.
        '''
        ''' Eine gespeicherte Reihe mit ungueltigen Werten wird uebergangen, hier und beim Abziehen
        ''' gleich, sonst stimmte die Anzahl nicht. In der Datenbank bleibt sie stehen.</summary>
        Private Shared Sub AddToCentroidLocked(sums As Dictionary(Of String, Double()),
                                               counts As Dictionary(Of String, Integer),
                                               personId As String, vec As Single())
            If String.IsNullOrEmpty(personId) OrElse Not FaceDetectionService.IsUsableEmbedding(vec) Then Return
            Dim acc As Double() = Nothing
            If Not sums.TryGetValue(personId, acc) Then
                acc = New Double(vec.Length - 1) {}
                sums(personId) = acc
                counts(personId) = 0
            End If
            If acc.Length <> vec.Length Then Return
            For i = 0 To vec.Length - 1
                acc(i) += vec(i)
            Next
            counts(personId) += 1
        End Sub

        ''' <summary>Eine Merkmalsreihe wieder abziehen. Faellt die Anzahl auf null, verschwindet die
        ''' Person aus den Mitten - eine Gruppe ohne Gesicht zieht nichts an.</summary>
        Private Shared Sub RemoveFromCentroidLocked(sums As Dictionary(Of String, Double()),
                                                    counts As Dictionary(Of String, Integer),
                                                    personId As String, vec As Single())
            If String.IsNullOrEmpty(personId) OrElse Not FaceDetectionService.IsUsableEmbedding(vec) Then Return
            Dim acc As Double() = Nothing
            If Not sums.TryGetValue(personId, acc) Then Return
            If acc.Length <> vec.Length Then Return
            For i = 0 To vec.Length - 1
                acc(i) -= vec(i)
            Next
            counts(personId) -= 1
            If counts(personId) <= 0 Then
                sums.Remove(personId)
                counts.Remove(personId)
            End If
        End Sub

        ''' <summary>Gesichter aus den gemerkten Mitten nehmen, weil sie gerade geloescht wurden.
        '''
        ''' SOFORT und nicht erst nach dem Commit: die neuen Gesichter DESSELBEN Bildes werden noch
        ''' in derselben Transaktion zugeordnet und muessen gegen Mitten vergleichen, in denen die
        ''' eigenen alten Funde nicht mehr stecken. Genau so verhielt sich die alte Fassung, die bei
        ''' jedem Gesicht frisch aus der Datenbank las. Bricht die Transaktion ab, wirft
        ''' <see cref="SaveFaces"/> den Speicher weg.
        '''
        ''' Sind die Mitten gar nicht aufgebaut, ist nichts zu tun - der naechste Zugriff liest sie
        ''' ohnehin frisch.</summary>
        Private Sub RemoveFromCentroids(removed As List(Of (PersonId As String, Vector As Single())))
            SyncLock _centroidLock
                If _centroidSums Is Nothing Then Return
                For Each row In removed
                    RemoveFromCentroidLocked(_centroidSums, _centroidCounts, row.PersonId, row.Vector)
                Next
            End SyncLock
        End Sub

        ''' <summary>Ein frisch eingetragenes Gesicht in die Mitten aufnehmen. Damit steht es schon
        ''' fuer das NAECHSTE Gesicht desselben Durchlaufs zur Verfuegung - auch das machte die alte
        ''' Fassung so, weil sie nach jedem Eintrag neu las.</summary>
        Private Sub AddToCentroids(personId As String, vec As Single())
            SyncLock _centroidLock
                If _centroidSums Is Nothing Then Return
                AddToCentroidLocked(_centroidSums, _centroidCounts, personId, vec)
            End SyncLock
        End Sub

        ' ── Lesen ────────────────────────────────────────────────────────────────

        ''' <summary>Die vergebenen Namen, alphabetisch. Fuer die Vorschlagsliste beim Eintippen.
        '''
        ''' WARUM ES DIE BRAUCHT: einen Namen von Hand ein zweites Mal zu tippen ist die haeufigste
        ''' Stelle, an der aus einer Person zwei werden - "Anna" und "anna" sind fuer die Bibliothek
        ''' zwei Menschen. Wer den vorhandenen Namen aus der Liste nimmt, trifft ihn zeichengenau,
        ''' und genau daran haengt, ob zwei Gruppen verschmelzen oder nebeneinander stehenbleiben.
        '''
        ''' Ohne Sammelkorb: der traegt keinen Namen und ist keine Person.</summary>
        Public Function GetPersonNames() As List(Of String)
            Dim result As New List(Of String)()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText =
                            "SELECT DISTINCT Name FROM Person " &
                            "WHERE Name <> '' AND IsUnknownBin=0 ORDER BY Name COLLATE NOCASE"
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetPersonNames", ex)
            End Try
            Return result
        End Function

        ''' <summary>Alle Personen mit der Zahl der Fotos, auf denen sie vorkommen. Gezaehlt werden
        ''' FOTOS, nicht Gesichter und nicht Dateien - steht jemand zweimal auf demselben Foto, ist
        ''' das ein Foto, und ein RAW-JPEG-Paar ebenso (siehe <see cref="CountPhotos"/>).</summary>
        Public Function GetPeople() As List(Of PersonEntry)
            Dim result As New List(Of PersonEntry)()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Dim filesByPerson As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT DISTINCT PersonId, FilePath FROM Face WHERE PersonId IS NOT NULL"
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
                Using cmd = conn.CreateCommand()
                    ' Die Sammelgruppe ganz nach hinten: sie ist keine Person, und oben stehen
                    ' die, mit denen man arbeitet.
                    cmd.CommandText =
                        "SELECT Id, Name, IsUnknownBin FROM Person " &
                        "ORDER BY IsUnknownBin, Name = '' , Name COLLATE NOCASE"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            Dim personId = reader.GetString(0)
                            Dim files As List(Of String) = Nothing
                            filesByPerson.TryGetValue(personId, files)
                            result.Add(New PersonEntry With {
                                .Id = personId,
                                .Name = reader.GetString(1),
                                .ImageCount = CountPhotos(files),
                                .IsUnknownBin = reader.GetInt32(2) <> 0})
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Wie viele FOTOS diese Dateien sind: ein RAW-JPEG-Paar zaehlt einmal.
        '''
        ''' Seit die Gesichtssuche RAWs ueber ihre eingebettete Vorschau liest, findet sie dieselben
        ''' Gesichter in der RAW und im JPEG daneben, und eine Person stand mit zwei Bildern da, wo
        ''' es eines ist. Durchsucht werden weiter beide: so findet die Personensuche jede der
        ''' beiden Dateien, auch mit ausgeschalteten Stapeln, und das Infopanel zeigt an beiden die
        ''' Gesichter. Zusammengefasst wird allein beim Zaehlen.
        '''
        ''' Ein Paar sind hier Dateien im selben Ordner mit gleichem Namen ohne Endung, eine RAW und
        ''' ein JPEG oder HEIF, wie in der Galerie (ImageStackService); liegen RAW, JPEG und HEIF
        ''' nebeneinander, sind es wie dort zwei Fotos. ANDERS als in der Galerie zaehlen Aufnahmezeit
        ''' und Kamera nicht: dort soll ein von Hand exportiertes JPEG nicht hinter der RAW
        ''' verschwinden, hier zeigt es dieselbe Person auf demselben Foto und ist zu Recht eines.
        ''' Gefragt wird ohnehin nur nach Dateien, auf denen dieselbe Person erkannt wurde.</summary>
        Public Shared Function CountPhotos(filePaths As IEnumerable(Of String)) As Integer
            If filePaths Is Nothing Then Return 0
            Dim standalone = 0
            ' Je Ordner und Name: wie viele RAWs, wie viele Begleitdateien.
            Dim groups As New Dictionary(Of String, (Raws As Integer, Companions As Integer))(StringComparer.OrdinalIgnoreCase)
            For Each filePath In filePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal)
                Dim isRaw = RawPreviewService.IsCameraRaw(filePath)
                Dim isCompanion = Not isRaw AndAlso ImageStackService.IsCompanionFormat(filePath)
                If IsServerPseudoPath(filePath) OrElse (Not isRaw AndAlso Not isCompanion) Then
                    standalone += 1
                    Continue For
                End If
                Dim key = IO.Path.Combine(If(IO.Path.GetDirectoryName(filePath), ""), IO.Path.GetFileNameWithoutExtension(filePath))
                Dim counts As (Raws As Integer, Companions As Integer) = Nothing
                groups.TryGetValue(key, counts)
                groups(key) = If(isRaw, (counts.Raws + 1, counts.Companions), (counts.Raws, counts.Companions + 1))
            Next
            ' Jede RAW nimmt hoechstens EINE Begleitdatei zu sich; was uebrig bleibt, zaehlt allein.
            Return standalone + groups.Values.Sum(Function(g) Math.Max(g.Raws, g.Companions))
        End Function

        ''' <summary>Das GROESSTE Gesicht einer Person - ihr Aushaengeschild in der Liste.
        '''
        ''' Das groesste und nicht das erste: es ist am ehesten scharf, und man erkennt darauf, wen
        ''' man vor sich hat. Genau darum geht es in einer Liste von hundert Gruppen.</summary>
        Public Function GetPersonCover(personId As String) As (FilePath As String, X As Double, Y As Double,
                                                              Width As Double, Height As Double)
            If String.IsNullOrWhiteSpace(personId) Then Return ("", 0, 0, 0, 0)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "SELECT FilePath, X, Y, Width, Height FROM Face WHERE PersonId=$p " &
                        "ORDER BY MAX(Width, Height) DESC LIMIT 1"
                    cmd.Parameters.AddWithValue("$p", personId)
                    Using reader = cmd.ExecuteReader()
                        If Not reader.Read() Then Return ("", 0, 0, 0, 0)
                        Return (reader.GetString(0), reader.GetDouble(1), reader.GetDouble(2),
                                reader.GetDouble(3), reader.GetDouble(4))
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Wie viele FOTOS eine Person hat - gezaehlt wie in <see cref="GetPeople"/>, ein
        ''' RAW-JPEG-Paar einmal. Fuer die Kachel nach einer Aenderung: eine Zahl, die nicht mehr
        ''' stimmt, ist schlimmer als keine.</summary>
        Public Function GetPersonImageCount(personId As String) As Integer
            If String.IsNullOrWhiteSpace(personId) Then Return 0
            Dim files As New List(Of String)()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT DISTINCT FilePath FROM Face WHERE PersonId=$p"
                    cmd.Parameters.AddWithValue("$p", personId)
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            files.Add(reader.GetString(0))
                        End While
                    End Using
                End Using
            End Using
            Return CountPhotos(files)
        End Function

        ''' <summary>Alle Gesichter EINER Person, das groesste zuerst. Fuer die Personenverwaltung:
        ''' dort raeumt man eine Gruppe auf, und dazu muss man sehen, wer alles darin steckt.</summary>
        Public Function GetFacesForPerson(personId As String, Optional limit As Integer = 400) As List(Of (FaceId As String,
                                                                                                          FilePath As String,
                                                                                                          X As Double, Y As Double,
                                                                                                          Width As Double, Height As Double,
                                                                                                          IsManual As Boolean))
            Dim result As New List(Of (FaceId As String, FilePath As String, X As Double, Y As Double, Width As Double, Height As Double, IsManual As Boolean))()
            If String.IsNullOrWhiteSpace(personId) Then Return result
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "SELECT Id, FilePath, X, Y, Width, Height, IsManual FROM Face WHERE PersonId=$p " &
                        "ORDER BY MAX(Width, Height) DESC LIMIT $n"
                    cmd.Parameters.AddWithValue("$p", personId)
                    cmd.Parameters.AddWithValue("$n", Math.Max(1, limit))
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            result.Add((reader.GetString(0), reader.GetString(1),
                                        reader.GetDouble(2), reader.GetDouble(3),
                                        reader.GetDouble(4), reader.GetDouble(5),
                                        reader.GetInt32(6) <> 0))
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Wirft eine Gruppe weg. Die GESICHTER bleiben - sie wurden ja gefunden -, sie
        ''' gehoeren danach nur zu niemandem mehr und tauchen in keiner Personenliste auf.
        '''
        ''' Fuer Gruppen, die gar keine Person sind: ein Muster in einer Hecke, ein Gesicht auf einem
        ''' Plakat im Hintergrund. Ein erneuter Durchlauf legt sie neu an, wenn er sie wieder
        ''' findet - deshalb ist das kein Ausschluss auf Dauer, sondern Aufraeumen.</summary>
        Public Sub DeletePerson(personId As String)
            If String.IsNullOrWhiteSpace(personId) Then Return
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    ' Ein von Hand aufgezogenes Gesicht geht ganz: ohne Gruppe waere es unsichtbar,
                    ' und weil ein Neulauf es stehen laesst, blockierte es die Stelle fuer immer.
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Face WHERE PersonId=$p AND IsDrawn=1"
                        cmd.Parameters.AddWithValue("$p", personId)
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "UPDATE Face SET PersonId=NULL, IsManual=0 WHERE PersonId=$p"
                        cmd.Parameters.AddWithValue("$p", personId)
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Person WHERE Id=$p"
                        cmd.Parameters.AddWithValue("$p", personId)
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                    ' Gesichter haben die Gruppe gewechselt: die gemerkten Mitten stimmen nicht mehr.
                    InvalidateCentroids()
                End Using
            End Using
        End Sub

        ''' <summary>Die Personen auf einem Bild. Fuer den Abschnitt im Infopanel.</summary>
        Public Function GetPeopleForImage(filePath As String) As List(Of PersonEntry)
            Dim result As New List(Of PersonEntry)()
            If String.IsNullOrWhiteSpace(filePath) Then Return result
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "SELECT DISTINCT p.Id, p.Name FROM Face f " &
                        "JOIN Person p ON p.Id = f.PersonId WHERE f.FilePath=$p " &
                        "ORDER BY p.Name = '', p.Name COLLATE NOCASE"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            result.Add(New PersonEntry With {.Id = reader.GetString(0), .Name = reader.GetString(1)})
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Alle Bildpfade, auf denen diese Personen zu sehen sind. Mehrere Personen wirken
        ''' als UND: gesucht wird, wer gemeinsam auf einem Bild steht - so ist die Frage gemeint,
        ''' wenn jemand zwei Namen anklickt.</summary>
        Public Function GetPathsForPeople(personIds As IReadOnlyList(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            If personIds Is Nothing OrElse personIds.Count = 0 Then Return result
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    Dim names = personIds.Select(Function(unused, i) "$p" & i).ToList()
                    cmd.CommandText =
                        $"SELECT FilePath FROM Face WHERE PersonId IN ({String.Join(",", names)}) " &
                        "GROUP BY FilePath HAVING COUNT(DISTINCT PersonId) = $n"
                    For i = 0 To personIds.Count - 1
                        cmd.Parameters.AddWithValue("$p" & i, personIds(i))
                    Next
                    cmd.Parameters.AddWithValue("$n", personIds.Count)
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            result.Add(reader.GetString(0))
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Alle Bildpfade, auf denen diese Personen NAMENTLICH zu sehen sind. Mehrere Namen
        ''' wirken als UND, genau wie bei <see cref="GetPathsForPeople"/>.
        '''
        ''' Fuer die Vorauswahl des Suchdurchlaufs, der sonst ueber jeden Katalogeintrag geht. Ueber
        ''' den NAMEN und nicht ueber die Id, weil die Suchbedingung so gebaut ist - sie muss auch in
        ''' einer gespeicherten Suche lesbar bleiben.</summary>
        Public Function GetPathsForPersonNames(names As IReadOnlyList(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            If names Is Nothing OrElse names.Count = 0 Then Return result
            ' Ohne Ruecksicht auf die Schreibweise vereinzelt, denn genau so wird gleich verglichen.
            ' Stuende "Anna" und "anna" in der Liste, waeren zwei verschiedene Gruppen auf demselben
            ' Bild verlangt - und das Bild fiele aus der Vorauswahl, obwohl es passt.
            Dim wanted = names.Where(Function(n) Not String.IsNullOrWhiteSpace(n)).
                               Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If wanted.Count = 0 Then Return result
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        Dim parameters As New List(Of String)()
                        For i = 0 To wanted.Count - 1
                            parameters.Add("$n" & i)
                            cmd.Parameters.AddWithValue("$n" & i, wanted(i))
                        Next
                        ' DIE VORAUSWAHL MUSS EINE OBERMENGE DER AUSWERTUNG SEIN. Verglichen wird
                        ' oben ohne Ruecksicht auf Gross- und Kleinschreibung, gezaehlt wurde
                        ' frueher mit - zwei Gruppen "Anna" und "anna" auf einem Bild zaehlten damit
                        ' als zwei Personen und warfen das Bild heraus, das die eigentliche
                        ' Auswertung danach getroffen haette. Deshalb LOWER beim Zaehlen.
                        ' Und ">=" statt "=": das Vereinzeln hier oben und das von SQLite muessen
                        ' nicht bis auf den letzten Buchstaben dasselbe tun (Umlaute etwa fasst
                        ' SQLite nicht zusammen). Ein Vorfilter darf zu viel liefern, nur nie zu
                        ' wenig - mehr als die verlangten Namen kann ohnehin nicht zusammenkommen,
                        ' weil die Bedingung oben nur diese durchlaesst.
                        cmd.CommandText =
                            "SELECT f.FilePath FROM Face f JOIN Person p ON p.Id = f.PersonId " &
                            $"WHERE p.Name COLLATE NOCASE IN ({String.Join(",", parameters)}) " &
                            "GROUP BY f.FilePath HAVING COUNT(DISTINCT LOWER(p.Name)) >= $n"
                        cmd.Parameters.AddWithValue("$n", wanted.Count)
                        Using reader = cmd.ExecuteReader()
                            While reader.Read()
                                result.Add(reader.GetString(0))
                            End While
                        End Using
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetPathsForPersonNames", ex)
            End Try
            Return result
        End Function

        ''' <summary>Die Gesichter EINES Bildes samt Lage und zugeordneter Person.
        '''
        ''' Gebraucht fuer die Zuordnung im Infopanel: fuenf leere Namensfelder untereinander sagen
        ''' niemandem, welches zu welchem Gesicht gehoert. Mit der Box laesst sich der Ausschnitt
        ''' danebenstellen, und dann ist es offensichtlich.
        '''
        ''' Die FaceId kommt mit, weil sich eine Fehlzuordnung nur an EINEM Gesicht loesen laesst
        ''' (siehe <see cref="DetachFace"/>) - ueber die PersonId waere immer die ganze Gruppe
        ''' gemeint, also auch jedes andere Bild.
        '''
        ''' IsManual sagt, ob der Benutzer dieses Gesicht angefasst hat (benannt, verschoben,
        ''' herausgeloest oder bestaetigt) oder ob die Zuordnung allein von der Erkennung stammt.</summary>
        Public Function GetFacesForImage(filePath As String) As List(Of (FaceId As String, PersonId As String, Name As String,
                                                                        X As Double, Y As Double,
                                                                        Width As Double, Height As Double,
                                                                        IsManual As Boolean))
            Dim result As New List(Of (FaceId As String, PersonId As String, Name As String, X As Double, Y As Double, Width As Double, Height As Double, IsManual As Boolean))()
            If String.IsNullOrWhiteSpace(filePath) Then Return result
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    ' Nach Lage sortiert, links vor rechts: die Reihenfolge im Panel entspricht damit
                    ' der im Bild, und das Zuordnen faellt noch leichter.
                    cmd.CommandText =
                        "SELECT f.Id, f.PersonId, COALESCE(p.Name,''), f.X, f.Y, f.Width, f.Height, f.IsManual " &
                        "FROM Face f LEFT JOIN Person p ON p.Id = f.PersonId " &
                        "WHERE f.FilePath=$p ORDER BY f.X"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            If reader.IsDBNull(1) Then Continue While
                            result.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2),
                                        reader.GetDouble(3), reader.GetDouble(4),
                                        reader.GetDouble(5), reader.GetDouble(6),
                                        Not reader.IsDBNull(7) AndAlso reader.GetInt64(7) <> 0))
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Bestaetigt die Zuordnung EINES Gesichts, ohne Person oder Name zu aendern.
        '''
        ''' Fuer den Fall, dass die Erkennung ein Gesicht richtig einer benannten Person zugeordnet
        ''' hat: der Name stimmt schon, es gibt nichts einzutippen, und trotzdem soll das Bild als
        ''' durchgesehen gelten. Danach ist das Gesicht Handarbeit wie nach einer Benennung und
        ''' bleibt bei jedem weiteren Durchlauf stehen.
        '''
        ''' Nur fuer Gesichter einer BENANNTEN Person. Ein namenloses zu bestaetigen hiesse nichts,
        ''' und die Sammelgruppe ist ein Ablagekorb aus lauter verschiedenen Menschen. In die
        ''' Beistelldatei wird nichts geschrieben: dort stehen Name und Lage, und beides bleibt.</summary>
        ''' <returns>True, wenn sich etwas geaendert hat.</returns>
        Public Function ConfirmFace(faceId As String) As Boolean
            If String.IsNullOrWhiteSpace(faceId) Then Return False
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "UPDATE Face SET IsManual=1 WHERE Id=$f AND IsManual=0 AND PersonId IN " &
                        "(SELECT Id FROM Person WHERE COALESCE(Name,'')<>'' AND IsUnknownBin=0)"
                    cmd.Parameters.AddWithValue("$f", faceId)
                    Return cmd.ExecuteNonQuery() > 0
                End Using
            End Using
        End Function

        ''' <summary>Loest EIN Gesicht aus seiner Person heraus - der Weg fuer eine Fehlzuordnung.
        '''
        ''' Das Gesicht bekommt eine EIGENE, namenlose Gruppe statt gar keiner. Der Grund ist die
        ''' Bedienung: mit leerer Zuordnung waere das Gesicht danach an nichts mehr zu fassen, mit
        ''' eigener Gruppe traegt man einfach den richtigen Namen ein - und heisst schon jemand so,
        ''' verschmilzt <see cref="NamePerson"/> beides. "Aufheben" und "neu setzen" sind damit
        ''' derselbe Handgriff wie ueberall sonst.
        '''
        ''' Geaendert wird GENAU EINE Zeile in Face. Jede andere Aufnahme derselben Person bleibt,
        ''' wo sie ist - das ist der ganze Sinn der Sache.
        '''
        ''' Bleibt die alte Gruppe leer zurueck, wird sie nur dann geloescht, wenn sie NAMENLOS war.
        ''' Ein vergebener Name ist Handarbeit des Benutzers und verschwindet nicht, weil gerade das
        ''' letzte Gesicht woanders hin gehoerte.</summary>
        ''' <returns>Die Id der neuen Gruppe, oder Nothing, wenn es das Gesicht nicht gibt.</returns>
        Public Function DetachFace(faceId As String) As String
            If String.IsNullOrWhiteSpace(faceId) Then Return Nothing
            Dim stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Dim oldPersonId As String = Nothing
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "SELECT PersonId FROM Face WHERE Id=$id"
                        cmd.Parameters.AddWithValue("$id", faceId)
                        Dim r = cmd.ExecuteScalar()
                        If r Is Nothing Then Return Nothing
                        If Not TypeOf r Is DBNull Then oldPersonId = CStr(r)
                    End Using

                    ' In die SAMMELGRUPPE, nicht in eine eigene neue: sonst staende die
                    ' Personenwand nach zwanzig Korrekturen voller Einzelkacheln.
                    Dim newId = GetOrCreateUnknownBinLocked(conn, tx)

                    ' Von Hand geloest heisst von Hand entschieden: ein erneuter Durchlauf faellt
                    ' sonst in dieselbe Fehlzuordnung zurueck, und die Berichtigung waere weg.
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "UPDATE Face SET PersonId=$new, IsManual=1 WHERE Id=$id"
                        cmd.Parameters.AddWithValue("$new", newId)
                        cmd.Parameters.AddWithValue("$id", faceId)
                        cmd.ExecuteNonQuery()
                    End Using

                    If oldPersonId IsNot Nothing Then
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText =
                                "DELETE FROM Person WHERE Id=$old AND Name='' " &
                                "AND NOT EXISTS(SELECT 1 FROM Face WHERE PersonId=$old)"
                            cmd.Parameters.AddWithValue("$old", oldPersonId)
                            cmd.ExecuteNonQuery()
                        End Using
                    End If

                    tx.Commit()
                    ' Gesichter haben die Gruppe gewechselt: die gemerkten Mitten stimmen nicht mehr.
                    InvalidateCentroids()
                    Return newId
                End Using
            End Using
        End Function

        ''' <summary>Wie viele Gesichter in diesen Gruppen liegen. Fuer die Rueckfrage vor dem
        ''' Entfernen mehrerer Gruppen: sie nennt, was davon betroffen ist.</summary>
        Public Function CountFacesOfPeople(personIds As IEnumerable(Of String)) As Integer
            Dim ids = If(personIds, Enumerable.Empty(Of String)()).
                      Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                      Distinct(StringComparer.Ordinal).ToList()
            If ids.Count = 0 Then Return 0
            Dim total = 0
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                For Each id In ids
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT COUNT(*) FROM Face WHERE PersonId=$p"
                        cmd.Parameters.AddWithValue("$p", id)
                        total += Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                    End Using
                Next
            End Using
            Return total
        End Function

        ''' <summary>Entfernt ganze Gruppen auf einmal: JEDES ihrer Gesichter geht in den
        ''' Ablagekorb, danach verschwindet die Gruppe selbst, auch eine benannte.
        '''
        ''' DAS IST DERSELBE HANDGRIFF WIE IN DER GEOEFFNETEN GRUPPE, nur fuer viele zugleich. Dort
        ''' loest "Nicht diese Person" ein Gesicht nach dem anderen heraus (<see cref="DetachFace"/>:
        ''' in den Korb, als Handarbeit), und mit dem letzten Gesicht verschwindet die Gruppe
        ''' (PeopleViewModel.DeleteSelectedPerson). Einen zweiten Weg mit anderer Bedeutung gibt es
        ''' damit nicht: weder werden Gesichter geloescht, noch fallen sie ohne Gruppe in die
        ''' Erkennung zurueck. Als Handarbeit bleiben sie bei jedem Neulauf im Korb, statt wieder
        ''' eine Gruppe zu bilden, und aus dem Korb laesst sich jeder Kopf einzeln wieder zuordnen.
        '''
        ''' Der Ablagekorb selbst ist kein Ziel: er wuerde in sich selbst verschoben.</summary>
        ''' <returns>Wie viele Gesichter in den Korb gegangen sind.</returns>
        Public Function MovePeopleToUnknownBin(personIds As IEnumerable(Of String)) As Integer
            Dim ids = If(personIds, Enumerable.Empty(Of String)()).
                      Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                      Distinct(StringComparer.Ordinal).ToList()
            If ids.Count = 0 Then Return 0
            Dim moved = 0
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Dim binId = GetOrCreateUnknownBinLocked(conn, tx)
                    For Each id In ids
                        If String.Equals(id, binId, StringComparison.Ordinal) Then Continue For
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "UPDATE Face SET PersonId=$bin, IsManual=1 WHERE PersonId=$p"
                            cmd.Parameters.AddWithValue("$bin", binId)
                            cmd.Parameters.AddWithValue("$p", id)
                            moved += cmd.ExecuteNonQuery()
                        End Using
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "DELETE FROM Person WHERE Id=$p AND IsUnknownBin=0"
                            cmd.Parameters.AddWithValue("$p", id)
                            cmd.ExecuteNonQuery()
                        End Using
                    Next
                    tx.Commit()
                    ' Gesichter haben die Gruppe gewechselt: die gemerkten Mitten stimmen nicht mehr.
                    InvalidateCentroids()
                End Using
            End Using
            Return moved
        End Function

        ''' <summary>Zu jedem Bildpfad die Namen der Personen darauf, in EINER Abfrage.
        '''
        ''' Fuer den Suchdurchlauf: dort wird je Bild gefragt, ob eine Person darauf steht, und eine
        ''' eigene Abfrage je Bild liesse bei zehntausenden Fotos die Oberflaeche stehen. Unbenannte
        ''' Gruppen bleiben draussen - nach ihnen laesst sich nicht suchen, sie haben ja keinen
        ''' Namen.</summary>
        Public Function GetPersonNamesByPath() As Dictionary(Of String, List(Of String))
            Dim result As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText =
                        "SELECT DISTINCT f.FilePath, p.Name FROM Face f " &
                        "JOIN Person p ON p.Id = f.PersonId WHERE p.Name <> ''"
                    Using reader = cmd.ExecuteReader()
                        While reader.Read()
                            Dim path = reader.GetString(0)
                            Dim names As List(Of String) = Nothing
                            If Not result.TryGetValue(path, names) Then
                                names = New List(Of String)()
                                result(path) = names
                            End If
                            names.Add(reader.GetString(1))
                        End While
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Gibt einer Gruppe einen Namen. Traegt schon jemand anderes denselben Namen,
        ''' werden beide Gruppen VERSCHMOLZEN - zwei Gruppen mit demselben Namen waeren fuer den
        ''' Benutzer eine Person, und er hat mit der Benennung genau das gesagt.
        '''
        ''' DIE SAMMELGRUPPE BLEIBT AUSSEN VOR, und die Sperre sitzt HIER und nicht nur in
        ''' <see cref="ApplyPersonName"/>. Sie stand dort einmal allein, und die Personenverwaltung
        ''' ging an ihr vorbei: ein vorhandener Name am geoeffneten Korb liess den Verschmelzungszweig
        ''' greifen, schob SAEMTLICHE herausgeloesten Gesichter zu dieser Person und loeschte die
        ''' Korbzeile - jede Berichtigung des Benutzers auf einen Schlag zurueckgenommen. Ein neuer
        ''' Name machte den Korb such- und filterbar, weil GetPersonNamesByPath nur nach einem
        ''' nichtleeren Namen fragt. Eine Regel, die nur ein Aufrufer einhaelt, ist keine.</summary>
        ''' <param name="faceId">Das Gesicht, an dem der Name eingetragen wurde, sofern bekannt.
        ''' Es gilt danach als von Hand gesetzt und ueberlebt jeden weiteren Durchlauf.
        '''
        ''' NUR DIESES EINE, nicht die ganze Gruppe: sonst waere nach dem Benennen einer Person mit
        ''' hundert Bildern jedes davon festgeschrieben, und eine falsche Zuordnung darin liesse
        ''' sich durch keinen Neulauf mehr berichtigen. Fest ist, was der Benutzer angefasst
        ''' hat.</param>
        Public Sub NamePerson(personId As String, name As String, Optional faceId As String = Nothing)
            If String.IsNullOrWhiteSpace(personId) Then Return
            Dim clean = If(name, "").Trim()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    ' In DERSELBEN Transaktion gefragt wie alles Weitere - eine Abfrage davor waere
                    ' eine Aussage ueber einen Zustand, der beim Schreiben schon ein anderer sein
                    ' kann.
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "SELECT IsUnknownBin FROM Person WHERE Id=$id"
                        cmd.Parameters.AddWithValue("$id", personId)
                        Dim bin = cmd.ExecuteScalar()
                        If bin IsNot Nothing AndAlso Not TypeOf bin Is DBNull AndAlso CInt(bin) <> 0 Then Return
                    End Using

                    Dim mergeInto As String = Nothing
                    If clean.Length > 0 Then
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "SELECT Id FROM Person WHERE Name=$n COLLATE NOCASE AND Id<>$id LIMIT 1"
                            cmd.Parameters.AddWithValue("$n", clean)
                            cmd.Parameters.AddWithValue("$id", personId)
                            Dim r = cmd.ExecuteScalar()
                            If r IsNot Nothing AndAlso Not TypeOf r Is DBNull Then mergeInto = CStr(r)
                        End Using
                    End If

                    If mergeInto IsNot Nothing Then
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "UPDATE Face SET PersonId=$into WHERE PersonId=$from; " &
                                              "DELETE FROM Person WHERE Id=$from"
                            cmd.Parameters.AddWithValue("$into", mergeInto)
                            cmd.Parameters.AddWithValue("$from", personId)
                            cmd.ExecuteNonQuery()
                        End Using
                    Else
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "UPDATE Person SET Name=$n WHERE Id=$id"
                            cmd.Parameters.AddWithValue("$n", clean)
                            cmd.Parameters.AddWithValue("$id", personId)
                            cmd.ExecuteNonQuery()
                        End Using
                    End If

                    ' Das angefasste Gesicht ist ab jetzt Handarbeit und bleibt bei jedem weiteren
                    ' Durchlauf, wo es ist.
                    If Not String.IsNullOrWhiteSpace(faceId) Then
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "UPDATE Face SET IsManual=1 WHERE Id=$f"
                            cmd.Parameters.AddWithValue("$f", faceId)
                            cmd.ExecuteNonQuery()
                        End Using
                    End If
                    tx.Commit()
                    ' Gesichter haben die Gruppe gewechselt: die gemerkten Mitten stimmen nicht mehr.
                    InvalidateCentroids()
                End Using
            End Using
        End Sub

        ''' <summary>Was ein eingetragener Name bewirkt hat.</summary>
        Public Enum PersonNameOutcome
            Unchanged
            GroupNamed
            FaceMoved
        End Enum

        ''' <summary>Der Name, den jemand an EINEM Gesicht eintraegt - und was er bedeutet.
        '''
        ''' Drei Faelle, und der Unterschied ist der ganze Punkt:
        '''
        ''' 1. DIE GRUPPE HAT NOCH KEINEN NAMEN. Dann benennt der Eintrag die Gruppe, und heisst
        '''    schon jemand so, verschmelzen beide. Das ist der Normalfall nach einem Durchlauf: die
        '''    Gruppierung steht, der Mensch sagt, wer das ist.
        '''
        ''' 2. DIE GRUPPE HAT EINEN NAMEN, und der neue kommt sonst nirgends vor. Dann ist es eine
        '''    Umbenennung der Gruppe - typischerweise ein Tippfehler, der geradegezogen wird.
        '''
        ''' 3. DIE GRUPPE HAT EINEN NAMEN, und der neue gehoert einer ANDEREN Person. Dann ist es
        '''    eine Berichtigung DIESES Gesichts: es ist nicht Steffen, sondern Christina. Verschoben
        '''    wird genau diese eine Zeile, und sie gilt danach als Handarbeit. Die uebrigen Bilder
        '''    der Gruppe bleiben, wo sie sind - waere es anders, zoege ein einziger falsch
        '''    einsortierter Kopf die ganze Gruppe mit sich, und das ist genau der Schaden, den man
        '''    gerade beheben wollte.</summary>
        ''' <returns>Was geschehen ist - fuer eine Rueckmeldung an den Benutzer.</returns>
        Public Function ApplyPersonName(personId As String, name As String, faceId As String) As PersonNameOutcome
            If String.IsNullOrWhiteSpace(personId) Then Return PersonNameOutcome.Unchanged
            Dim clean = If(name, "").Trim()

            Dim currentName = ""
            Dim targetId As String = Nothing
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Name FROM Person WHERE Id=$id"
                    cmd.Parameters.AddWithValue("$id", personId)
                    Dim r = cmd.ExecuteScalar()
                    If r Is Nothing OrElse TypeOf r Is DBNull Then Return PersonNameOutcome.Unchanged
                    currentName = CStr(r)
                End Using

                If clean.Length > 0 Then
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT Id FROM Person WHERE Name=$n COLLATE NOCASE AND Id<>$id LIMIT 1"
                        cmd.Parameters.AddWithValue("$n", clean)
                        cmd.Parameters.AddWithValue("$id", personId)
                        Dim r = cmd.ExecuteScalar()
                        If r IsNot Nothing AndAlso Not TypeOf r Is DBNull Then targetId = CStr(r)
                    End Using
                End If
            End Using

            If String.Equals(currentName, clean, StringComparison.OrdinalIgnoreCase) Then Return PersonNameOutcome.Unchanged

            ' Fall 3: benannte Gruppe, und der neue Name gehoert schon jemandem.
            If currentName.Length > 0 AndAlso targetId IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(faceId) Then
                Dim affectedPath = GetPathForFace(faceId)
                MoveFaceToPerson(faceId, targetId)
                SyncFaceRegionsToXmp({affectedPath})
                Return PersonNameOutcome.FaceMoved
            End If

            ' DIE SAMMELGRUPPE NIMMT KEINEN NAMEN AN. Sie ist ein Ablagekorb aus lauter
            ' verschiedenen Menschen; sie zu benennen hiesse, sie alle zu einer Person zu erklaeren.
            ' Ein Name an einem Gesicht IN ihr meint deshalb immer nur dieses eine: es verlaesst den
            ' Korb und geht zu der genannten Person, oder zu einer neuen mit diesem Namen.
            If IsUnknownBin(personId) Then
                If String.IsNullOrWhiteSpace(faceId) OrElse clean.Length = 0 Then Return PersonNameOutcome.Unchanged
                Dim ziel = If(targetId, CreateNamedPerson(clean))
                Dim affectedPath = GetPathForFace(faceId)
                MoveFaceToPerson(faceId, ziel)
                SyncFaceRegionsToXmp({affectedPath})
                Return PersonNameOutcome.FaceMoved
            End If

            ' Fall 1 und 2.
            NamePerson(personId, clean, faceId)
            SyncFaceRegionsToXmp(GetFacesForPerson(personId, 10000).Select(Function(f) f.FilePath))
            Return PersonNameOutcome.GroupNamed
        End Function

        ''' <summary>Wie viele Gesichter ein Name an EINEM Gesicht mit umbenennen wuerde, weil er
        ''' nach den Regeln von <see cref="ApplyPersonName"/> die ganze BENANNTE Gruppe trifft
        ''' (Fall 2, oder ein geleertes Feld). Null, wenn nur dieses Gesicht betroffen ist oder gar
        ''' nichts geschieht: die Gruppe hat noch keinen Namen, der Name bleibt gleich, er gehoert
        ''' einer anderen Person (dann wandert nur das Gesicht), oder es ist der Ablagekorb.
        '''
        ''' Fuer die Rueckfrage in der Infoleiste (GitHub #143): dort steht das Feld an einem
        ''' einzelnen Gesicht, und ein abgeschnittener Text benannte sonst still die ganze Person
        ''' um.</summary>
        Public Function CountFacesRenamedBy(personId As String, name As String) As Integer
            If String.IsNullOrWhiteSpace(personId) Then Return 0
            Dim clean = If(name, "").Trim()
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Name, IsUnknownBin FROM Person WHERE Id=$id"
                    cmd.Parameters.AddWithValue("$id", personId)
                    Using reader = cmd.ExecuteReader()
                        If Not reader.Read() Then Return 0
                        Dim currentName = If(reader.IsDBNull(0), "", reader.GetString(0))
                        If currentName.Length = 0 Then Return 0
                        If Not reader.IsDBNull(1) AndAlso reader.GetInt32(1) <> 0 Then Return 0
                        If String.Equals(currentName, clean, StringComparison.OrdinalIgnoreCase) Then Return 0
                    End Using
                End Using
                If clean.Length > 0 Then
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT COUNT(*) FROM Person WHERE Name=$n COLLATE NOCASE AND Id<>$id"
                        cmd.Parameters.AddWithValue("$n", clean)
                        cmd.Parameters.AddWithValue("$id", personId)
                        If Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0 Then Return 0
                    End Using
                End If
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT COUNT(*) FROM Face WHERE PersonId=$id"
                    cmd.Parameters.AddWithValue("$id", personId)
                    Return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                End Using
            End Using
        End Function

        ''' <summary>Ordnet GENAU DIESES Gesicht der Person mit diesem Namen zu; heisst noch niemand
        ''' so, entsteht sie. Die Gruppe, in der es lag, behaelt Namen und uebrige Gesichter. Das
        ''' Gesicht gilt danach als von Hand gesetzt.
        '''
        ''' Anders als <see cref="ApplyPersonName"/> benennt das nie eine Gruppe: gedacht fuer
        ''' Stellen, an denen ausdruecklich ein einzelner Kopf gemeint ist, etwa die Vorschau im
        ''' Personenbereich.</summary>
        ''' <returns>False, wenn Gesicht oder Name fehlen.</returns>
        Public Function AssignFaceToName(faceId As String, name As String) As Boolean
            Dim clean = If(name, "").Trim()
            If String.IsNullOrWhiteSpace(faceId) OrElse clean.Length = 0 Then Return False
            Dim affectedPath = GetPathForFace(faceId)
            If String.IsNullOrEmpty(affectedPath) Then Return False
            Dim targetId As String = Nothing
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Id FROM Person WHERE Name=$n COLLATE NOCASE LIMIT 1"
                    cmd.Parameters.AddWithValue("$n", clean)
                    Dim r = cmd.ExecuteScalar()
                    If r IsNot Nothing AndAlso Not TypeOf r Is DBNull Then targetId = CStr(r)
                End Using
            End Using
            MoveFaceToPerson(faceId, If(targetId, CreateNamedPerson(clean)))
            SyncFaceRegionsToXmp({affectedPath})
            Return True
        End Function

        ''' <summary>Schreibt die benannten Gesichter dieser Bilder in ihre XMP-Beistelldatei.
        '''
        ''' WARUM ÜBERHAUPT: ohne das bleiben die Personen in FerrumPix eingesperrt. Ein Stichwort
        ''' trägt zwar den Namen, aber nicht, WO im Bild jemand ist; beim Wechsel zu einem anderen
        ''' Programm oder beim Neuaufsetzen wäre die Zuordnung weg.
        '''
        ''' WANN: nur aus einer BEWUSSTEN Benennung heraus, und nur, wenn der Nutzer den Abgleich
        ''' mit XMP eingeschaltet hat - dieselbe Regel und dieselben zwei Schalter wie beim Katalog
        ''' (<c>SyncCatalogToXmp</c>, <c>CreateXmpSidecarIfMissing</c>). Im Fotobestand entsteht
        ''' nichts als Nebenwirkung.
        '''
        ''' IM HINTERGRUND: eine Person kann auf hunderten Bildern liegen, und jedes davon ist eine
        ''' eigene Datei. Auf dem Bedienfaden stünde die Oberfläche.
        '''
        ''' Geschrieben werden IMMER ALLE benannten Gesichter des Bildes, nicht nur das eben
        ''' benannte: <c>WriteRegions</c> ersetzt alle benannten Gesichter der Datei, ein
        ''' Einzelschreiben löschte also die übrigen Personen aus ihr. Andere Regionen (Haustier,
        ''' Fokus, Gesichter ohne Namen) bleiben dabei stehen.</summary>
        Public Sub SyncFaceRegionsToXmp(paths As IEnumerable(Of String))
            If paths Is Nothing Then Return
            Dim settings = AppSettingsService.Load()
            If Not settings.SyncCatalogToXmp Then Return
            Dim createIfMissing = settings.CreateXmpSidecarIfMissing
            Dim targets = paths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                               Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If targets.Count = 0 Then Return

            Threading.Tasks.Task.Run(Sub()
                                         For Each path In targets
                                             Try
                                                 WriteFaceRegionsForImage(path, createIfMissing)
                                             Catch ex As Exception
                                                 DiagnosticLogService.LogException("Library.SyncFaceRegionsToXmp", ex)
                                             End Try
                                         Next
                                     End Sub)
        End Sub

        ''' <summary>Übernimmt die benannten Gesichtsregionen aus einer XMP-Beistelldatei in die
        ''' Bibliothek. Das Gegenstück zu <see cref="SyncFaceRegionsToXmp"/>.
        '''
        ''' WARUM: wer nur schreibt, verliert bei jedem Zyklus etwas. Eine Zuordnung, die in
        ''' Lightroom, digiKam oder Picasa entstanden ist, käme nie an, und wer FerrumPix neu
        ''' aufsetzt, finge bei null an, obwohl die Namen neben den Fotos liegen.
        '''
        ''' ZWEI SPERREN, damit das nicht bei jedem Ordnerscan Zeilen anhäuft:
        ''' 1. Trägt das Bild schon ein BENANNTES Gesicht, passiert gar nichts - dann hat entweder
        '''    der eigene Lauf oder ein früherer Import es versorgt, und die Datei wird nicht einmal
        '''    aufgemacht. Diese Prüfung steht ZUERST, weil sie eine Abfrage kostet und das Lesen der
        '''    Beistelldatei einen XML-Durchlauf je Bild.
        ''' 2. Zu einer Region, an deren Stelle schon ein Gesicht liegt, kommt keine zweite Zeile.
        '''
        ''' Die übernommenen Gesichter gelten als HANDARBEIT: sie tragen keine Merkmale (in der Datei
        ''' steht nur ein Rechteck), ein späterer Durchlauf darf sie also nicht umgruppieren.</summary>
        Public Sub ImportFaceRegionsFromXmp(imagePath As String, sidecarPath As String)
            If String.IsNullOrWhiteSpace(imagePath) OrElse String.IsNullOrWhiteSpace(sidecarPath) Then Return
            ' Pruefen und Anlegen unter einer Sperre: Betrachter und Ordnerlauf der Galerie koennen
            ' dasselbe Bild zugleich uebernehmen, und ohne sie entstuenden doppelte Gesichtszeilen.
            SyncLock _faceRegionImportLock
                ImportFaceRegionsFromXmpCore(imagePath, sidecarPath)
            End SyncLock
        End Sub

        Private ReadOnly _faceRegionImportLock As New Object()

        Private Sub ImportFaceRegionsFromXmpCore(imagePath As String, sidecarPath As String)
            Try
                Dim existing = GetFacesForImage(imagePath)
                If existing.Any(Function(f) Not String.IsNullOrWhiteSpace(f.Name)) Then Return

                Dim regions = XmpFaceRegionService.ReadRegions(sidecarPath).
                              Where(Function(r) r IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(r.Name) AndAlso
                                                r.Width > 0 AndAlso r.Height > 0).ToList()
                If regions.Count = 0 Then Return

                Dim size = XmpFaceRegionService.ReadOrientedPixelSize(imagePath)
                If size.Width <= 0 OrElse size.Height <= 0 Then Return

                ' Andere Programme meinen oft das gespeicherte, noch nicht aufgerichtete Bild.
                Dim origin = FaceScanRunner.ReadStoredOrigin(imagePath)
                ImportRegionsAsFaces(imagePath,
                                     regions.Select(Function(r) ImageProcessor.RegionOnUprightImage(r, origin, size.Width, size.Height)),
                                     size.Width, size.Height)
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ImportFaceRegionsFromXmp", ex)
            End Try
        End Sub

        ''' <summary>Uebernimmt die benannten Gesichter mehrerer Aufnahmen derselben Szene auf ein neues
        ''' Bild (Zusammenfuegen, HdrMergeService): die Lage relativ zur Groesse jeder Quelle, so wie der
        ''' Sidecar-Import sie liest (<see cref="XmpFaceRegionService.ReadOrientedPixelSize"/>), auf die
        ''' Groesse des Ziels gebracht. Dasselbe Gesicht in mehreren Aufnahmen ergibt eine Zeile
        ''' (<see cref="ImportRegionsAsFaces"/>), die Personen aller Quellen kommen vereinigt an. Liefert
        ''' die Zahl der neuen Gesichter.</summary>
        ''' <param name="fallbackWidth">Masse des Ziels, wenn sich dort keine Groesse lesen laesst: eine
        ''' lineare DNG traegt keine eingebettete Vorschau, nach der die Gesichtssuche sonst misst.</param>
        Public Function CopyNamedFaces(sourcePaths As IEnumerable(Of String), targetPath As String,
                                       Optional fallbackWidth As Integer = 0, Optional fallbackHeight As Integer = 0) As Integer
            If sourcePaths Is Nothing OrElse String.IsNullOrWhiteSpace(targetPath) Then Return 0
            SyncLock _faceRegionImportLock
                Try
                    Dim size = XmpFaceRegionService.ReadOrientedPixelSize(targetPath)
                    If size.Width <= 0 OrElse size.Height <= 0 Then size = (fallbackWidth, fallbackHeight)
                    If size.Width <= 0 OrElse size.Height <= 0 Then Return 0
                    Dim regions As New List(Of FaceRegion)()
                    For Each source In sourcePaths
                        Dim sourceSize = XmpFaceRegionService.ReadOrientedPixelSize(source)
                        If sourceSize.Width <= 0 OrElse sourceSize.Height <= 0 Then Continue For
                        For Each face In GetFacesForImage(source)
                            If String.IsNullOrWhiteSpace(face.Name) OrElse face.Width <= 0 OrElse face.Height <= 0 Then Continue For
                            regions.Add(New FaceRegion With {
                                .Name = face.Name,
                                .CenterX = (face.X + face.Width / 2) / sourceSize.Width,
                                .CenterY = (face.Y + face.Height / 2) / sourceSize.Height,
                                .Width = face.Width / sourceSize.Width,
                                .Height = face.Height / sourceSize.Height})
                        Next
                    Next
                    If regions.Count = 0 Then Return 0
                    Return ImportRegionsAsFaces(targetPath, regions, size.Width, size.Height)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Library.CopyNamedFaces", ex)
                    Return 0
                End Try
            End SyncLock
        End Function

        ''' <summary>Legt die Regionen als Gesichter des Bildes an, wie der Sidecar-Import: Person
        ''' ueber den Namen (<see cref="FindOrCreatePersonByName"/>), als Handarbeit, und nicht dort,
        ''' wo schon ein Gesicht liegt, gleich welcher Person (<see cref="RectsMeanSameFace"/>). Zwei
        ''' Eintraege an derselben Stelle ergeben ebenso nur eine Zeile. Liefert die Zahl der neuen.</summary>
        Private Function ImportRegionsAsFaces(imagePath As String, regions As IEnumerable(Of FaceRegion),
                                              imageWidth As Integer, imageHeight As Integer) As Integer
            Dim taken = GetFacesForImage(imagePath).Select(Function(f) (f.X, f.Y, f.Width, f.Height)).ToList()
            Dim stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            Dim added = 0
            For Each region In regions
                If region Is Nothing OrElse String.IsNullOrWhiteSpace(region.Name) Then Continue For
                Dim width = region.Width * imageWidth
                Dim height = region.Height * imageHeight
                Dim x = region.CenterX * imageWidth - width / 2
                Dim y = region.CenterY * imageHeight - height / 2
                If width < 1 OrElse height < 1 Then Continue For
                If taken.Any(Function(f) RectsMeanSameFace(f.X, f.Y, f.Width, f.Height, x, y, width, height)) Then Continue For
                Dim personId = FindOrCreatePersonByName(region.Name)
                If String.IsNullOrWhiteSpace(personId) Then Continue For
                InsertImportedFace(imagePath, personId, x, y, width, height, stamp)
                taken.Add((x, y, width, height))
                added += 1
            Next
            Return added
        End Function

        ''' Meinen zwei Rechtecke denselben Kopf? Dieselbe Frage wie in <c>OverlapsManual</c>, nur
        ''' auf zwei rohen Rechtecken statt auf einem gefundenen Gesicht.
        Private Shared Function RectsMeanSameFace(ax As Double, ay As Double, aw As Double, ah As Double,
                                                  bx As Double, by As Double, bw As Double, bh As Double) As Boolean
            Dim x1 = Math.Max(ax, bx), y1 = Math.Max(ay, by)
            Dim x2 = Math.Min(ax + aw, bx + bw), y2 = Math.Min(ay + ah, by + bh)
            Dim intersection = Math.Max(0.0, x2 - x1) * Math.Max(0.0, y2 - y1)
            Dim union = aw * ah + bw * bh - intersection
            If union > 0 AndAlso intersection / union >= 0.4 Then Return True
            Dim bCenterX = bx + bw / 2, bCenterY = by + bh / 2
            Return bCenterX >= ax AndAlso bCenterX <= ax + aw AndAlso bCenterY >= ay AndAlso bCenterY <= ay + ah
        End Function

        ''' Die Person zu diesem Namen, oder eine neue. Ohne die Suche entstünde je Bild eine eigene
        ''' Gruppe mit demselben Namen.
        Private Function FindOrCreatePersonByName(name As String) As String
            Dim clean = If(name, "").Trim()
            If clean.Length = 0 Then Return Nothing
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT Id FROM Person WHERE Name=$n COLLATE NOCASE LIMIT 1"
                    cmd.Parameters.AddWithValue("$n", clean)
                    Dim r = cmd.ExecuteScalar()
                    If r IsNot Nothing AndAlso Not TypeOf r Is DBNull Then Return CStr(r)
                End Using
            End Using
            Return CreateNamedPerson(clean)
        End Function

        Private Sub InsertImportedFace(imagePath As String, personId As String,
                                       x As Double, y As Double, width As Double, height As Double,
                                       stamp As String)
            If String.IsNullOrWhiteSpace(personId) Then Return
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "INSERT INTO Face(Id,FilePath,PersonId,X,Y,Width,Height,Score,IsManual,ScannedAt) " &
                                      "VALUES($id,$p,$person,$x,$y,$w,$h,1.0,1,$t)"
                    cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"))
                    cmd.Parameters.AddWithValue("$p", PathKey(imagePath))
                    cmd.Parameters.AddWithValue("$person", personId)
                    cmd.Parameters.AddWithValue("$x", x)
                    cmd.Parameters.AddWithValue("$y", y)
                    cmd.Parameters.AddWithValue("$w", width)
                    cmd.Parameters.AddWithValue("$h", height)
                    cmd.Parameters.AddWithValue("$t", stamp)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
            SearchVocabulary.Invalidate()
        End Sub

        ''' Zu welchem Bild gehoert dieses Gesicht? Vor einem Verschieben zu fragen, nicht danach -
        ''' die Zeile bleibt zwar stehen, aber der Weg dahin ist nach dem Umhaengen ein anderer.
        Private Function GetPathForFace(faceId As String) As String
            If String.IsNullOrWhiteSpace(faceId) Then Return ""
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "SELECT FilePath FROM Face WHERE Id=$id"
                        cmd.Parameters.AddWithValue("$id", faceId)
                        Dim r = cmd.ExecuteScalar()
                        Return If(r Is Nothing OrElse TypeOf r Is DBNull, "", CStr(r))
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.GetPathForFace", ex)
                Return ""
            End Try
        End Function

        Private Sub WriteFaceRegionsForImage(imagePath As String, createIfMissing As Boolean)
            ' Ein Serverbild hat keine Datei, neben die etwas gelegt werden könnte.
            If LibraryService.IsServerPseudoPath(imagePath) OrElse Not IO.File.Exists(imagePath) Then Return

            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                If Not createIfMissing Then Return
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
                If String.IsNullOrWhiteSpace(sidecarPath) Then Return
            End If

            Dim size = XmpFaceRegionService.ReadOrientedPixelSize(imagePath)
            If size.Width <= 0 OrElse size.Height <= 0 Then Return

            ' Erst die benannten Gesichter ANDERER Programme in den Katalog: das Schreiben ersetzt alle
            ' benannten Gesichter der Datei durch die des Katalogs und naehme sie sonst mit.
            ' Uebernommen wird nur, was FerrumPix nicht selbst geschrieben hat (ohne den Vermerk
            ' XmpFaceRegionService.WrittenMarker): ein eigenes Gesicht, das im Katalog inzwischen
            ' geloescht oder umbenannt ist, soll verschwinden und nicht wiederkehren. Ein fremdes
            ' an einer Stelle, an der der Katalog schon ein Gesicht fuehrt, kommt ebenfalls nicht
            ' herein: dort entscheidet der Katalog. Das deckt auch eigene Eintraege ohne Vermerk ab
            ' (aus aelteren Fassungen, oder ein anderes Programm hat ihn beim Umschreiben verloren),
            ' solange das Gesicht im Katalog noch liegt, auch herausgeloest in den Ablagekorb.
            Dim origin = SkiaSharp.SKEncodedOrigin.TopLeft
            Try
                Dim foreign = XmpFaceRegionService.ReadRegions(sidecarPath).
                              Where(Function(r) Not r.WrittenByUs AndAlso r.Width > 0 AndAlso r.Height > 0).ToList()
                If foreign.Count > 0 Then
                    origin = FaceScanRunner.ReadStoredOrigin(imagePath)
                    ' Steht dieselbe Person im Katalog schon dort, wo die Datei sie UNGEDREHT nennt, ist
                    ' es dieses Gesicht: ein eigener Eintrag aus der Zeit vor dem Vermerk oder eine
                    ' Uebernahme aus der Zeit, als die Ausrichtung nicht zaehlte. Ohne den Riegel
                    ' staende sie ein zweites Mal im Bild.
                    Dim present = GetFacesForImage(imagePath).Where(Function(f) Not String.IsNullOrWhiteSpace(f.Name)).ToList()
                    Dim fresh = foreign.
                        Where(Function(r) Not present.Any(
                            Function(f) String.Equals(f.Name.Trim(), r.Name, StringComparison.OrdinalIgnoreCase) AndAlso
                                        RectsMeanSameFace(f.X, f.Y, f.Width, f.Height,
                                                          (r.CenterX - r.Width / 2) * size.Width, (r.CenterY - r.Height / 2) * size.Height,
                                                          r.Width * size.Width, r.Height * size.Height))).
                        Select(Function(r) ImageProcessor.RegionOnUprightImage(r, origin, size.Width, size.Height)).ToList()
                    ImportRegionsAsFaces(imagePath, fresh, size.Width, size.Height)
                End If
            Catch ex As Exception
                ' Scheitert die Uebernahme, wird nicht geschrieben: sonst ginge der fremde Name verloren.
                DiagnosticLogService.LogException("Library.ImportForeignFaceRegions", ex)
                ReportXmpSidecarNotWritten(imagePath)
                Return
            End Try

            Dim faces = GetFacesForImage(imagePath)
            Dim regions = faces.
                Where(Function(f) Not String.IsNullOrWhiteSpace(f.Name)).
                Select(Function(f) XmpFaceRegionService.ToRegion(f.Name, f.X, f.Y, f.Width, f.Height,
                                                                 size.Width, size.Height)).
                Where(Function(r) r IsNot Nothing).
                ToList()
            ' Ein fremdes Gesicht an einer Stelle, an der der Katalog ein Gesicht OHNE Namen fuehrt
            ' (eine noch unbenannte Gruppe oder der Ablagekorb), kam oben nicht herein und bekaeme
            ' beim Schreiben keinen Ersatz: es bleibt in der Datei stehen.
            Dim unnamed = faces.Where(Function(f) String.IsNullOrWhiteSpace(f.Name)).ToList()
            Dim keepForeign = Function(foreignRegion As FaceRegion) As Boolean
                                  Dim region = ImageProcessor.RegionOnUprightImage(foreignRegion, origin, size.Width, size.Height)
                                  ' Ohne Platz im aufrechten Bild kam sie nicht in den Katalog: stehen lassen.
                                  If region Is Nothing Then Return True
                                  Dim width = region.Width * size.Width
                                  Dim height = region.Height * size.Height
                                  Dim x = region.CenterX * size.Width - width / 2
                                  Dim y = region.CenterY * size.Height - height / 2
                                  Return unnamed.Any(Function(f) RectsMeanSameFace(f.X, f.Y, f.Width, f.Height, x, y, width, height))
                              End Function
            If Not XmpFaceRegionService.WriteRegions(sidecarPath, size.Width, size.Height, regions, keepForeign) Then
                ReportXmpSidecarNotWritten(imagePath)
            End If
        End Sub

        ''' <summary>Was aus einem von Hand aufgezogenen Gesicht geworden ist.</summary>
        Public Enum MarkedFaceOutcome
            ''' <summary>Eingetragen.</summary>
            Added
            ''' <summary>An dieser Stelle steht schon ein Gesicht mit Gruppe; nichts eingetragen.</summary>
            Occupied
            ''' <summary>Kein Bild oder kein brauchbarer Kasten; nichts eingetragen.</summary>
            Invalid
        End Enum

        ''' <summary>Traegt ein Gesicht ein, das der Benutzer selbst aufgezogen hat, weil die
        ''' Erkennung es nicht gefunden hat.
        '''
        ''' ES WIRD WIE EIN ERKANNTES GESPEICHERT, mit einem Unterschied: IsDrawn=1, damit jeder
        ''' Neulauf es stehen laesst (<see cref="SaveFaces"/>). Die Zuordnung folgt denselben
        ''' Regeln wie beim Durchlauf:
        ''' - mit Namen gehoert es dieser Person (heisst noch niemand so, entsteht sie) und gilt als
        '''   Handarbeit, wie jeder bewusst vergebene Name;
        ''' - ohne Namen, aber mit Merkmalen, wird es gegen die Gruppenmitten verglichen wie jedes
        '''   gefundene Gesicht (dieselbe Schwelle, eine Person einmal je Bild) und steht dann als
        '''   VORSCHLAG da, der sich bestaetigen oder berichtigen laesst;
        ''' - ohne beides bekommt es eine eigene namenlose Gruppe, damit es in der Leiste steht und
        '''   sich benennen laesst.
        '''
        ''' EINE STELLE, EIN GESICHT: liegt dort schon ein Gesicht mit Gruppe, wird nichts
        ''' eingetragen. Ein Fund OHNE Gruppe an derselben Stelle (zu klein fuer Merkmale, deshalb
        ''' unsichtbar) wird dagegen ersetzt - genau das ist oft das Gesicht, das "nicht erkannt"
        ''' wurde.</summary>
        ''' <param name="x">Kasten in den Bildpunkten der Suchquelle (siehe
        ''' FaceScanRunner.DecodeUprightForFaces), wie bei jedem gefundenen Gesicht.</param>
        ''' <param name="embedding">Die Merkmalsreihe zu diesem Ausschnitt, oder Nothing, wenn das
        ''' Modell dort kein Gesicht ausrichten konnte.</param>
        Public Function AddMarkedFace(filePath As String, x As Double, y As Double, width As Double, height As Double,
                                      embedding As Single(), name As String) As (Outcome As MarkedFaceOutcome, FaceId As String)
            If String.IsNullOrWhiteSpace(filePath) OrElse width < 1 OrElse height < 1 Then Return (MarkedFaceOutcome.Invalid, Nothing)
            Dim clean = If(name, "").Trim()
            Dim stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            Dim newFaceId = Guid.NewGuid().ToString("N")
            Dim committed = False
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        Dim stale As New List(Of String)()
                        Dim onImage As New HashSet(Of String)(StringComparer.Ordinal)
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "SELECT f.Id, f.PersonId, f.X, f.Y, f.Width, f.Height, COALESCE(p.IsUnknownBin,0) " &
                                              "FROM Face f LEFT JOIN Person p ON p.Id = f.PersonId WHERE f.FilePath=$p"
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            Using reader = cmd.ExecuteReader()
                                While reader.Read()
                                    Dim fx = reader.GetDouble(2), fy = reader.GetDouble(3)
                                    Dim fw = reader.GetDouble(4), fh = reader.GetDouble(5)
                                    Dim same = RectsMeanSameFace(fx, fy, fw, fh, x, y, width, height) OrElse
                                               RectsMeanSameFace(x, y, width, height, fx, fy, fw, fh)
                                    If reader.IsDBNull(1) Then
                                        If same Then stale.Add(reader.GetString(0))
                                        Continue While
                                    End If
                                    If same Then Return (MarkedFaceOutcome.Occupied, Nothing)
                                    If reader.GetInt64(6) = 0 Then onImage.Add(reader.GetString(1))
                                End While
                            End Using
                        End Using

                        For Each staleId In stale
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = "DELETE FROM Face WHERE Id=$id"
                                cmd.Parameters.AddWithValue("$id", staleId)
                                cmd.ExecuteNonQuery()
                            End Using
                        Next

                        Dim hasEmbedding = FaceDetectionService.IsUsableEmbedding(embedding)
                        Dim personId As String = Nothing
                        Dim isManual = False
                        If clean.Length > 0 Then
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = "SELECT Id FROM Person WHERE Name=$n COLLATE NOCASE AND IsUnknownBin=0 LIMIT 1"
                                cmd.Parameters.AddWithValue("$n", clean)
                                Dim r = cmd.ExecuteScalar()
                                If r IsNot Nothing AndAlso Not TypeOf r Is DBNull Then personId = CStr(r)
                            End Using
                            isManual = True
                        ElseIf hasEmbedding Then
                            personId = MatchOrCreatePersonLocked(conn, tx, embedding, stamp, onImage)
                        End If
                        If personId Is Nothing Then
                            personId = Guid.NewGuid().ToString("N")
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = "INSERT INTO Person(Id,Name,CreatedAt) VALUES($id,$n,$t)"
                                cmd.Parameters.AddWithValue("$id", personId)
                                cmd.Parameters.AddWithValue("$n", clean)
                                cmd.Parameters.AddWithValue("$t", stamp)
                                cmd.ExecuteNonQuery()
                            End Using
                        End If

                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText =
                                "INSERT INTO Face(Id,FilePath,PersonId,X,Y,Width,Height,Score,Embedding,ScannedAt,IsManual,IsDrawn) " &
                                "VALUES($id,$p,$person,$x,$y,$w,$h,1.0,$e,$t,$m,1)"
                            cmd.Parameters.AddWithValue("$id", newFaceId)
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            cmd.Parameters.AddWithValue("$person", personId)
                            cmd.Parameters.AddWithValue("$x", x)
                            cmd.Parameters.AddWithValue("$y", y)
                            cmd.Parameters.AddWithValue("$w", width)
                            cmd.Parameters.AddWithValue("$h", height)
                            cmd.Parameters.AddWithValue("$e", If(hasEmbedding, CObj(ToBlob(embedding)), CObj(DBNull.Value)))
                            cmd.Parameters.AddWithValue("$t", stamp)
                            cmd.Parameters.AddWithValue("$m", If(isManual, 1, 0))
                            cmd.ExecuteNonQuery()
                        End Using
                        ' Die Zahl im Scan-Vermerk zieht mit, sofern das Bild schon durchsucht war.
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText = "UPDATE ScannedImage SET FaceCount=FaceCount+$d WHERE FilePath=$p"
                            cmd.Parameters.AddWithValue("$d", 1 - stale.Count)
                            cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                            cmd.ExecuteNonQuery()
                        End Using
                        tx.Commit()
                        committed = True
                    End Using
                End Using
            Finally
                ' Auch nach einem Abbruch: MatchOrCreatePersonLocked kann die Mitten schon gelesen
                ' haben, und die Gruppen haben sich geaendert.
                InvalidateCentroids()
            End Try
            ' Ein Name ist eine bewusste Benennung und geht wie jede andere in die Beistelldatei.
            If committed AndAlso clean.Length > 0 Then SyncFaceRegionsToXmp({filePath})
            Return (MarkedFaceOutcome.Added, newFaceId)
        End Function

        ''' <summary>Legt eine Person mit diesem Namen an. Fuer ein Gesicht, das aus dem Ablagekorb
        ''' zu jemandem geht, den es noch nicht gibt.</summary>
        Private Function CreateNamedPerson(name As String) As String
            Dim newId = Guid.NewGuid().ToString("N")
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "INSERT INTO Person(Id,Name,CreatedAt) VALUES($id,$n,$t)"
                    cmd.Parameters.AddWithValue("$id", newId)
                    cmd.Parameters.AddWithValue("$n", If(name, "").Trim())
                    cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
                    cmd.ExecuteNonQuery()
                End Using
            End Using
            Return newId
        End Function

        ''' <summary>Haengt EIN Gesicht an eine andere Person und schreibt es als Handarbeit fest.
        ''' Bleibt die alte Gruppe leer und NAMENLOS zurueck, verschwindet sie - ein vergebener Name
        ''' dagegen bleibt, er ist Handarbeit des Benutzers.</summary>
        Public Sub MoveFaceToPerson(faceId As String, personId As String)
            If String.IsNullOrWhiteSpace(faceId) OrElse String.IsNullOrWhiteSpace(personId) Then Return
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Dim oldPersonId As String = Nothing
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "SELECT PersonId FROM Face WHERE Id=$id"
                        cmd.Parameters.AddWithValue("$id", faceId)
                        Dim r = cmd.ExecuteScalar()
                        If r Is Nothing Then Return
                        If Not TypeOf r Is DBNull Then oldPersonId = CStr(r)
                    End Using

                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "UPDATE Face SET PersonId=$new, IsManual=1 WHERE Id=$id"
                        cmd.Parameters.AddWithValue("$new", personId)
                        cmd.Parameters.AddWithValue("$id", faceId)
                        cmd.ExecuteNonQuery()
                    End Using

                    If oldPersonId IsNot Nothing AndAlso Not String.Equals(oldPersonId, personId, StringComparison.Ordinal) Then
                        Using cmd = conn.CreateCommand()
                            cmd.Transaction = tx
                            cmd.CommandText =
                                "DELETE FROM Person WHERE Id=$old AND Name='' " &
                                "AND NOT EXISTS(SELECT 1 FROM Face WHERE PersonId=$old)"
                            cmd.Parameters.AddWithValue("$old", oldPersonId)
                            cmd.ExecuteNonQuery()
                        End Using
                    End If
                    tx.Commit()
                    ' Gesichter haben die Gruppe gewechselt: die gemerkten Mitten stimmen nicht mehr.
                    InvalidateCentroids()
                End Using
            End Using
        End Sub

        ''' <summary>Steht auf einem der Bilder mindestens ein Gesicht? Das Kontextmenue fragt das bei
        ''' jedem Rechtsklick, siehe <see cref="AnyPathIn"/>.</summary>
        Public Function AnyFaces(filePaths As IEnumerable(Of String)) As Boolean
            Return AnyPathIn("Face", "", filePaths, "Library.AnyFaces")
        End Function

        ''' <summary>Entfernt alle Gesichter dieser Bilder aus dem Katalog, auch die von Hand
        ''' zugeordneten: wer "Personen entfernen" waehlt, meint das Bild, nicht nur die Funde des
        ''' Modells. Der Vermerk, dass das Bild durchsucht wurde (ScannedImage), BLEIBT mit null
        ''' Gesichtern stehen, sonst fuehrte die naechste Gesichtssuche des Katalogs sie still wieder
        ''' ein; zurueck kommen sie nur ueber "Gesichter suchen". Die Gruppenmitten werden
        ''' nachgezogen, namenlose Gruppen ohne Gesicht verschwinden, benannte bleiben (wie beim
        ''' Aufraeumen). Ist der Abgleich mit XMP an, verlieren vorhandene Beistelldateien ihre
        ''' benannten Gesichtsregionen, sonst kaemen die Namen beim naechsten Einlesen zurueck.
        ''' Liefert die Zahl der entfernten Gesichter.</summary>
        Public Function RemoveFacesForImages(filePaths As IEnumerable(Of String)) As Integer
            If filePaths Is Nothing Then Return 0
            Dim paths = filePaths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).Distinct(PathIdentity.Comparer).ToList()
            If paths.Count = 0 Then Return 0
            Dim removed = 0
            Dim changed As New List(Of String)()
            Dim removedFromCentroids As New List(Of (PersonId As String, Vector As Single()))()
            Try
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using tx = conn.BeginTransaction()
                        For Each path In paths
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = "SELECT f.PersonId, f.Embedding FROM Face f " &
                                                  "JOIN Person p ON p.Id = f.PersonId " &
                                                  "WHERE f.FilePath=$p AND f.Embedding IS NOT NULL AND p.IsUnknownBin=0"
                                cmd.Parameters.AddWithValue("$p", PathKey(path))
                                Using reader = cmd.ExecuteReader()
                                    While reader.Read()
                                        removedFromCentroids.Add((reader.GetString(0), FromBlob(CType(reader.GetValue(1), Byte()))))
                                    End While
                                End Using
                            End Using
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = "DELETE FROM Face WHERE FilePath=$p"
                                cmd.Parameters.AddWithValue("$p", PathKey(path))
                                Dim count = cmd.ExecuteNonQuery()
                                If count > 0 Then
                                    removed += count
                                    changed.Add(path)
                                End If
                            End Using
                            Using cmd = conn.CreateCommand()
                                cmd.Transaction = tx
                                cmd.CommandText = "UPDATE ScannedImage SET FaceCount=0 WHERE FilePath=$p"
                                cmd.Parameters.AddWithValue("$p", PathKey(path))
                                cmd.ExecuteNonQuery()
                            End Using
                        Next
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
                RemoveFromCentroids(removedFromCentroids)
                If removed > 0 Then SearchVocabulary.Invalidate()
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.RemoveFacesForImages", ex)
                Return 0
            End Try

            If changed.Count > 0 AndAlso AppSettingsService.Load().SyncCatalogToXmp Then
                For Each path In changed
                    Try
                        If LibraryService.IsServerPseudoPath(path) OrElse Not IO.File.Exists(path) Then Continue For
                        Dim sidecarPath = XmpSidecarService.FindSidecar(path)
                        If String.IsNullOrEmpty(sidecarPath) Then Continue For
                        Dim size = XmpFaceRegionService.ReadOrientedPixelSize(path)
                        If size.Width <= 0 OrElse size.Height <= 0 Then Continue For
                        If Not XmpFaceRegionService.WriteRegions(sidecarPath, size.Width, size.Height, New List(Of FaceRegion)()) Then
                            ReportXmpSidecarNotWritten(path)
                        End If
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Library.RemoveFaceRegionsFromXmp", ex)
                    End Try
                Next
            End If
            Return removed
        End Function

        ''' <summary>Alles zu Personen wegwerfen. Fuer den Fall, dass jemand die Funktion wieder
        ''' abschaltet - biometrische Merkmale sollen dann nicht liegenbleiben.
        '''
        ''' HAELT ZUERST EINEN LAUFENDEN SUCHLAUF AN. Sonst faellt das Leeren mitten hinein, und der
        ''' Lauf schreibt danach weiter: die Tabellen waeren hinterher nicht leer, sondern halb
        ''' gefuellt, und der Benutzer haette genau das nicht erreicht, wofuer er den Schalter
        ''' umgelegt hat. Laesst der Lauf sich nicht anhalten, wird NICHTS geloescht - lieber gar
        ''' nicht als halb: ein fehlender Scan-Vermerk zu vorhandenen Gesichtern taeuscht beim
        ''' Wiedereinschalten einen erledigten Durchlauf vor.
        '''
        ''' EINE TRANSAKTION fuer alle drei Tabellen. Kaeme die zweite Loeschung nicht durch, waeren
        ''' die Gesichter weg und die Vermerke da - dann gilt jedes Bild als bereits durchsucht, und
        ''' ein Neu-Scan liefe nie wieder an.</summary>
        ''' <returns>False, wenn nichts geleert wurde, weil der Suchlauf nicht anzuhalten war.</returns>
        Public Function ClearAllFaces() As Boolean
            ' DIESELBE Klammer wie die Katalog-Loeschwege: der Halt allein sieht nur das EIGENE
            ' Fenster. Lief die Gesichtssuche in einem zweiten Prozess, legte sie ihre Zeilen nach
            ' dem Loeschen wieder an - und in der Personenwand standen die eben entfernten Gruppen
            ' wieder da.
            Dim klammer = TryBeginCleanup("Library.ClearAllFaces")
            If klammer Is Nothing Then Return False
            Using klammer
                Return ClearAllFacesLocked()
            End Using
        End Function

        Private Function ClearAllFacesLocked() As Boolean
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Face"
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM Person"
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd = conn.CreateCommand()
                        cmd.Transaction = tx
                        cmd.CommandText = "DELETE FROM ScannedImage"
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                End Using
            End Using
            ' Es gibt keine Mitten mehr, weil es keine Gesichter mehr gibt.
            InvalidateCentroids()
            Return True
        End Function

        ' ── Merkmalsreihe als BLOB ───────────────────────────────────────────────

        Private Shared Function ToBlob(values As Single()) As Byte()
            Dim bytes(values.Length * 4 - 1) As Byte
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length)
            Return bytes
        End Function

        Private Shared Function FromBlob(bytes As Byte()) As Single()
            If bytes Is Nothing OrElse bytes.Length < 4 Then Return Nothing
            Dim values(bytes.Length \ 4 - 1) As Single
            Buffer.BlockCopy(bytes, 0, values, 0, values.Length * 4)
            Return values
        End Function

    End Class

End Namespace
