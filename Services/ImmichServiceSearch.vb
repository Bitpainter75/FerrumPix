Imports System.Globalization
Imports System.Net
Imports System.Net.Http
Imports System.Text
Imports System.Text.Json
Imports System.Threading

Namespace Services

    ''' <summary>
    ''' Listen und Suchen vom Immich-Server: Zeitachse, Alben, Personen, Orte, Papierkorb und die
    ''' beiden Suchen. Es gibt zwei Schreibweisen derselben Anfrage, belegt an den
    ''' Schnittstellenbeschreibungen und am Quelltext der Fassungen:
    '''
    ''' - Flach, bis 3.1 die einzige: Filter als einzelne Felder, geblaettert mit <c>page</c> und
    '''   <c>nextPage</c>. Seit 3.2 abgekuendigt.
    ''' - Gegliedert: ein Feld <c>filter</c>, geblaettert mit <c>cursor</c> und <c>nextCursor</c>.
    '''   <c>search/metadata</c> kennt sie ab 3.2. <c>search/smart</c> nimmt <c>filter</c> ab 3.2 an, gibt aber
    '''   erst ab 4.0 einen <c>nextCursor</c> zurueck; vorher endete jede Suche nach der ersten Seite.
    '''
    ''' Beide Schreibweisen in einer Anfrage lehnt der Server ab. Ein Server vor 3.2 lehnt
    ''' <c>filter</c> dagegen NICHT ab, er uebergeht es und antwortet mit dem ganzen Bestand. Deshalb
    ''' entscheidet die Fassung des Servers, und eine Antwort ohne <c>nextCursor</c> gilt nicht.
    ''' </summary>
    Partial Public NotInheritable Class ImmichService

        Public Const AssetPageSize As Integer = 250

        ''' <summary>Was gesucht wird, unabhaengig davon, wie es der Server geschrieben haben will.</summary>
        Friend NotInheritable Class AssetQuery
            ''' Suchtext der semantischen Suche; gesetzt heisst: search/smart statt search/metadata.
            Public Property SmartText As String = ""
            Public Property Description As String = ""
            Public Property TagIds As New List(Of String)()
            Public Property AlbumId As String = ""
            Public Property PersonId As String = ""
            Public Property City As String = ""
            Public Property FavoriteOnly As Boolean
            ''' 1 bis 5, alles andere filtert nicht.
            Public Property Rating As Integer
            ''' Aufnahmejahr, 0 filtert nicht.
            Public Property TakenYear As Integer
            Public Property Trashed As Boolean

            Public ReadOnly Property IsSmart As Boolean
                Get
                    Return Not String.IsNullOrWhiteSpace(SmartText)
                End Get
            End Property
        End Class

        ''' <summary>Wo eine Liste weitergeht. Die Stelle gehoert zu genau der Anfrage und dem Server,
        ''' aus deren Antwort sie stammt, und traegt sie deshalb mit. Der Aufrufer reicht sie nur durch.</summary>
        Public NotInheritable Class ImmichPagePosition
            Friend Property Query As AssetQuery
            Friend Property ServerKey As String = ""
            ''' Seitennummer der flachen Schreibweise; gilt, wenn <see cref="Cursor"/> fehlt.
            Friend Property Page As Integer = 1
            Friend Property Cursor As String
            ''' Nicht Nothing: der Bestand wird durchgeblaettert und hier gefiltert.
            Friend Property ScanText As String
            Friend Property ScanRating As Integer

            Friend Sub New()
            End Sub
        End Class

        ''' <summary>Eine Seite einer Liste: die Assets plus die Stelle, an der es weitergeht (Nothing =
        ''' keine weitere). Erlaubt dem Aufrufer, seitenweise zu laden und schon geladene Fotos
        ''' sofort anzuzeigen, statt auf die ganze (u.U. riesige) Bibliothek zu warten.</summary>
        Public Class ImmichAssetPage
            Public Property Items As New List(Of ImmichAsset)()
            Public Property NextPosition As ImmichPagePosition
            ''' <summary>Die Seite kam nicht oder nicht verwertbar an. Die Liste ist damit unvollstaendig,
            ''' was in ihr fehlt, gilt NICHT als geloescht. <see cref="LastError"/> taugt dafuer nicht
            ''' allein: jeder gleichzeitige andere Abruf setzt es zurueck.</summary>
            Public Property Failed As Boolean
        End Class

        Private Structure ImmichSearchRequestResult
            Public Property Ok As Boolean
            Public Property StatusCode As Integer
            Public Property ErrorBody As String
            Public Property Page As ImmichAssetPage
            ''' Status 200, aber ohne Liste oder ohne Angabe, ob es weitergeht.
            Public Property Incomplete As Boolean

            Public ReadOnly Property SmartSearchDisabled As Boolean
                Get
                    Return StatusCode = 400 AndAlso If(ErrorBody, "").IndexOf("Smart search is not enabled", StringComparison.OrdinalIgnoreCase) >= 0
                End Get
            End Property
        End Structure

        ''' <summary>Der Grund fuer <see cref="LastError"/> aus einer gescheiterten Suchanfrage.</summary>
        Private Shared Function SearchFailureReason(result As ImmichSearchRequestResult) As String
            If result.Incomplete Then Return LocalizationService.T("Der Immich-Server hat unvollständig geantwortet.")
            Return StatusReason(result.StatusCode)
        End Function

        ''' <summary>Sucht Fotos auf dem Server (für Immich-Suchlisten): bei vorhandenem Suchtext bevorzugt
        ''' über die semantische Suche (<c>/search/smart</c>, CLIP). Ist Smart Search serverseitig
        ''' deaktiviert, fällt die Suche auf Metadaten zurück: passende Tags werden über ihre Tag-IDs
        ''' gesucht, sonst die Beschreibung. Ohne Suchtext wird direkt die Metadaten-Suche genutzt.
        ''' Welcher Weg es ist, entscheidet die erste Seite; die folgenden bleiben dabei.</summary>
        Public Shared Async Function SearchAsync(query As String, favoriteOnly As Boolean, rating As Integer,
                                                 Optional position As ImmichPagePosition = Nothing,
                                                 Optional cancellationToken As CancellationToken = Nothing) As Task(Of ImmichAssetPage)
            If Not IsConfigured Then Return New ImmichAssetPage With {.Failed = True}
            Try
                If position IsNot Nothing Then
                    If position.ScanText IsNot Nothing Then
                        Return Await ScanLibraryAsync(position.Query, position.ScanText, position.ScanRating, position, cancellationToken).ConfigureAwait(False)
                    End If
                    Dim following = Await RequestSearchPageAsync(position.Query, position, cancellationToken).ConfigureAwait(False)
                    If Not following.Ok Then LastError = SearchFailureReason(following)
                    Return following.Page
                End If

                If Not String.IsNullOrWhiteSpace(query) Then
                    Dim smartQuery = New AssetQuery With {.SmartText = query.Trim(), .FavoriteOnly = favoriteOnly, .Rating = rating}
                    Dim smartResult = Await RequestSearchPageAsync(smartQuery, Nothing, cancellationToken).ConfigureAwait(False)
                    If smartResult.Ok Then Return smartResult.Page

                    If Not smartResult.SmartSearchDisabled Then
                        LastError = SearchFailureReason(smartResult)
                        Return smartResult.Page
                    End If

                    DiagnosticLogService.LogAlways("Immich.Search", "Smart Search deaktiviert - fallback auf search/metadata")
                End If

                Return Await SearchMetadataFallbackAsync(query, favoriteOnly, rating, cancellationToken).ConfigureAwait(False)
            Catch ex As OperationCanceledException When cancellationToken.IsCancellationRequested
                Throw
            Catch ex As Exception
                LastError = FailureReason(ex)
                DiagnosticLogService.LogException("Immich.Search", ex)
            End Try
            Return New ImmichAssetPage With {.Failed = True}
        End Function

        Private Shared Async Function SearchMetadataFallbackAsync(query As String, favoriteOnly As Boolean, rating As Integer,
                                                                  cancellationToken As CancellationToken) As Task(Of ImmichAssetPage)
            Dim serverCanFilterRating = Not AppSettingsService.Load().ImmichStoreRatingInDescription
            Dim serverRating = If(serverCanFilterRating, rating, 0)

            Dim year = SearchedYear(query)
            If year > 0 Then
                Dim yearQuery = New AssetQuery With {.TakenYear = year, .FavoriteOnly = favoriteOnly, .Rating = serverRating}
                Dim yearResult = Await RequestSearchPageAsync(yearQuery, Nothing, cancellationToken).ConfigureAwait(False)
                If yearResult.Ok Then Return yearResult.Page
            End If

            Dim tagIds = Await FindTagIdsForSearchAsync(query, cancellationToken).ConfigureAwait(False)
            Dim metadataQuery = New AssetQuery With {
                .Description = If(tagIds.Count > 0, "", If(query, "").Trim()),
                .TagIds = tagIds,
                .FavoriteOnly = favoriteOnly,
                .Rating = serverRating
            }
            Dim metadataResult = Await RequestSearchPageAsync(metadataQuery, Nothing, cancellationToken).ConfigureAwait(False)
            If metadataResult.Ok AndAlso (String.IsNullOrWhiteSpace(query) OrElse metadataResult.Page.Items.Count > 0) AndAlso
               (serverCanFilterRating OrElse rating < 1 OrElse rating > 5) Then Return metadataResult.Page

            Return Await ScanLibraryAsync(New AssetQuery With {.FavoriteOnly = favoriteOnly}, If(query, "").Trim(), rating,
                                          Nothing, cancellationToken).ConfigureAwait(False)
        End Function

        ''' <summary>Das Jahr, wenn der Suchtext nur aus einem besteht, sonst 0.</summary>
        Private Shared Function SearchedYear(query As String) As Integer
            Dim text = If(query, "").Trim()
            Dim year As Integer
            If text.Length <> 4 OrElse Not Integer.TryParse(text, year) OrElse year < 1900 OrElse year > 2200 Then Return 0
            Return year
        End Function

        ''' <summary>Blaettert den Bestand durch und filtert hier: Dateiname, Beschreibung, Stichwoerter und
        ''' die Bewertung, die in der Beschreibung liegt.</summary>
        Private Shared Async Function ScanLibraryAsync(libraryQuery As AssetQuery, text As String, rating As Integer,
                                                       start As ImmichPagePosition,
                                                       cancellationToken As CancellationToken) As Task(Of ImmichAssetPage)
            Dim result As New ImmichAssetPage()
            Dim position = start
            Dim scannedPages = 0
            Const MaxScanPagesPerCall As Integer = 20

            Do
                cancellationToken.ThrowIfCancellationRequested()
                Dim serverPage = Await RequestSearchPageAsync(libraryQuery, position, cancellationToken).ConfigureAwait(False)
                If Not serverPage.Ok Then
                    LastError = SearchFailureReason(serverPage)
                    result.Failed = True
                    Return result
                End If

                ' Immer die ganze Seite auswerten: die naechste Stelle liegt dahinter, ein Treffer aus dem
                ' Rest kaeme nie mehr.
                result.Items.AddRange(serverPage.Page.Items.Where(Function(item) MatchesMetadataFallback(item, text, rating)))
                scannedPages += 1
                position = serverPage.Page.NextPosition
            Loop While position IsNot Nothing AndAlso result.Items.Count < AssetPageSize AndAlso scannedPages < MaxScanPagesPerCall

            If position IsNot Nothing AndAlso result.Items.Count > 0 Then
                position.ScanText = text
                position.ScanRating = rating
                result.NextPosition = position
            End If
            LastError = Nothing
            Return result
        End Function

        ''' <summary>Holt eine Seite von Fotos über die Metadaten-Suche - optional auf ein Album
        ''' gefiltert (v3 liefert Album-Assets NICHT über /api/albums/{id}, sondern nur so). Neueste zuerst.
        ''' Ohne <paramref name="position"/> die erste Seite, danach die Stelle aus der vorigen.</summary>
        Public Shared Async Function GetAssetsPageAsync(Optional position As ImmichPagePosition = Nothing,
                                                        Optional albumId As String = Nothing,
                                                        Optional cancellationToken As CancellationToken = Nothing,
                                                        Optional personId As String = Nothing,
                                                        Optional city As String = Nothing,
                                                        Optional trashed As Boolean = False) As Task(Of ImmichAssetPage)
            If Not IsConfigured Then Return New ImmichAssetPage With {.Failed = True}
            Try
                ' Ein gemeinsamer Fetcher fuer "Alle Fotos", Alben, Personen, Orte und den Papierkorb.
                Dim query = If(position?.Query, New AssetQuery With {
                    .AlbumId = If(albumId, ""), .PersonId = If(personId, ""), .City = If(city, ""), .Trashed = trashed})
                Dim result = Await RequestSearchPageAsync(query, position, cancellationToken).ConfigureAwait(False)
                If Not result.Ok AndAlso Not result.Incomplete Then
                    Throw New HttpRequestException($"HTTP {result.StatusCode} bei Immich-Metadatensuche", Nothing, CType(result.StatusCode, HttpStatusCode))
                End If
                If result.Incomplete Then LastError = SearchFailureReason(result)
                Return result.Page
            Catch ex As OperationCanceledException When cancellationToken.IsCancellationRequested
                Throw
            Catch ex As Exception
                LastError = FailureReason(ex)
                DiagnosticLogService.LogException("Immich.GetAssetsPage", ex)
            End Try
            Return New ImmichAssetPage With {.Failed = True}
        End Function

        ''' <summary>Eine Seite des Papierkorbs, neueste zuerst.</summary>
        Public Shared Function GetTrashedAssetsPageAsync(Optional position As ImmichPagePosition = Nothing,
                                                         Optional cancellationToken As CancellationToken = Nothing) As Task(Of ImmichAssetPage)
            Return GetAssetsPageAsync(position, cancellationToken:=cancellationToken, trashed:=True)
        End Function

        ''' <summary>Holt eine Seite in der Schreibweise, die der Server kennt. Nur auf der ERSTEN Seite wird
        ''' von der gegliederten auf die flache gewechselt; mittendrin gibt es keinen gemeinsamen Punkt,
        ''' von dem aus nichts doppelt kaeme oder fehlte. Dort ist es ein Fehlschlag wie jeder andere.</summary>
        Private Shared Async Function RequestSearchPageAsync(query As AssetQuery, position As ImmichPagePosition,
                                                             cancellationToken As CancellationToken) As Task(Of ImmichSearchRequestResult)
            If position IsNot Nothing AndAlso Not String.Equals(position.ServerKey, ServerKey, StringComparison.Ordinal) Then
                DiagnosticLogService.LogAlways("Immich.Search", "Server mitten in der Liste gewechselt - Liste bleibt unvollständig")
                Return New ImmichSearchRequestResult With {.Page = New ImmichAssetPage With {.Failed = True}, .Incomplete = True, .ErrorBody = ""}
            End If

            Dim cursor = position?.Cursor
            Dim useCursor = cursor IsNot Nothing
            If position Is Nothing Then useCursor = Await SupportsCursorAsync(query.IsSmart, cancellationToken).ConfigureAwait(False)
            If useCursor Then
                Dim result = Await SendSearchRequestAsync(query, BuildCursorSearchBody(query, cursor), 0, cursor, cancellationToken).ConfigureAwait(False)
                Dim refused = result.Incomplete OrElse ((result.StatusCode = 400 OrElse result.StatusCode = 422) AndAlso Not result.SmartSearchDisabled)
                If result.Ok OrElse Not refused Then Return result
                ' Die gemerkte Fassung passt womoeglich nicht mehr, der Server wurde inzwischen getauscht.
                ForgetServerVersion()
                If position IsNot Nothing Then Return result
                DiagnosticLogService.LogAlways("Immich.Search", $"Suche mit cursor nicht angenommen (HTTP {result.StatusCode}) - Wiederholung mit page")
            End If

            Dim page = Math.Max(1, If(position Is Nothing, 1, position.Page))
            Dim pageResult = Await SendSearchRequestAsync(query, BuildPageSearchBody(query, page), page, Nothing, cancellationToken).ConfigureAwait(False)
            ' Aeltere Immich-Server weisen das freiwillige Feld withExif ab, statt es zu
            ' ignorieren. NUR fuer genau diesen Vertragsfehler ein zweites Mal fragen -
            ' Netzausfaelle und ungueltige Filter duerfen keine zweite Anfrage ausloesen und
            ' den urspruenglichen Fehlschlag nicht verdecken.
            If Not query.IsSmart AndAlso IsWithExifRejected(pageResult.StatusCode, pageResult.ErrorBody) Then
                DiagnosticLogService.LogAlways("Immich.Search", $"HTTP {pageResult.StatusCode} für withExif - Wiederholung ohne EXIF")
                pageResult = Await SendSearchRequestAsync(query, BuildPageSearchBody(query, page, includeExif:=False), page, Nothing, cancellationToken).ConfigureAwait(False)
            End If
            If pageResult.Incomplete Then ForgetServerVersion()
            Return pageResult
        End Function

        ''' <summary>Blaettert der Server diese Suche mit <c>cursor</c>? Unbekannte Fassung heisst nein.</summary>
        Private Shared Async Function SupportsCursorAsync(smart As Boolean, cancellationToken As CancellationToken) As Task(Of Boolean)
            Dim version = Await GetServerVersionAsync(cancellationToken).ConfigureAwait(False)
            If version.Major >= 4 Then Return True
            Return Not smart AndAlso version.Major = 3 AndAlso version.Minor >= 2
        End Function

        ''' <summary>Schickt eine Suchanfrage. <paramref name="page"/> ist die Seitennummer der flachen
        ''' Schreibweise, 0 steht fuer die gegliederte mit <paramref name="cursor"/>.</summary>
        Private Shared Async Function SendSearchRequestAsync(query As AssetQuery, requestBody As String, page As Integer, cursor As String,
                                                             cancellationToken As CancellationToken) As Task(Of ImmichSearchRequestResult)
            Dim result As New ImmichSearchRequestResult With {.Page = New ImmichAssetPage(), .ErrorBody = ""}
            Dim endpoint = If(query.IsSmart, "search/smart", "search/metadata")
            Dim key = ServerKey
            Using content = New StringContent(requestBody, Encoding.UTF8, "application/json")
                Using resp = Await GetClient().PostAsync(ApiUrl(endpoint), content, cancellationToken).ConfigureAwait(False)
                    result.StatusCode = CInt(resp.StatusCode)
                    Dim body = Await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(False)
                    If Not resp.IsSuccessStatusCode Then
                        result.ErrorBody = body
                        result.Page.Failed = True
                        DiagnosticLogService.LogAlways("Immich.Search", $"{endpoint} → HTTP {result.StatusCode} {body.Substring(0, Math.Min(300, body.Length))}")
                        Return result
                    End If

                    Dim assets = JsonSerializer.Deserialize(Of ImmichSearchResponseDto)(body, JsonOptions)?.Assets
                    Dim nextPosition As ImmichPagePosition = Nothing
                    If assets?.Items Is Nothing OrElse Not TryReadNextPosition(assets, page, cursor, nextPosition) Then
                        ' Ohne Liste oder ohne Angabe, ob es weitergeht, saehe der Rest des Bestands wie
                        ' geloescht aus.
                        result.Incomplete = True
                        result.Page.Failed = True
                        DiagnosticLogService.LogAlways("Immich.Search", $"{endpoint} → HTTP {result.StatusCode}, Antwort ohne vollständige Seitenangabe")
                        Return result
                    End If

                    For Each a In assets.Items
                        If a Is Nothing OrElse String.IsNullOrEmpty(a.Id) Then Continue For
                        If Not IsBrowsableAsset(a.Visibility) Then Continue For
                        result.Page.Items.Add(MapAsset(a))
                    Next
                    If nextPosition IsNot Nothing Then
                        nextPosition.Query = query
                        nextPosition.ServerKey = key
                        result.Page.NextPosition = nextPosition
                    End If
                    result.Ok = True
                    LastError = Nothing
                    Return result
                End Using
            End Using
        End Function

        ''' <summary>Liest, wo es weitergeht. False, wenn die Antwort es nicht sagt: beide Angaben stehen in
        ''' jeder Fassung, die sie kennt, immer da, am Ende als null. Eine Stelle, die nicht vorwaerts
        ''' fuehrt, zaehlt ebenso als keine Angabe, sonst liefe die Liste im Kreis.</summary>
        Private Shared Function TryReadNextPosition(assets As ImmichSearchAssetsDto, page As Integer, cursor As String,
                                                    ByRef nextPosition As ImmichPagePosition) As Boolean
            nextPosition = Nothing
            Dim element = If(page > 0, assets.NextPage, assets.NextCursor)
            If element.ValueKind = JsonValueKind.Null Then Return True

            If page > 0 Then
                Dim number As Integer
                If element.ValueKind <> JsonValueKind.String AndAlso element.ValueKind <> JsonValueKind.Number Then Return False
                If Not Integer.TryParse(element.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, number) OrElse number <= page Then Return False
                nextPosition = New ImmichPagePosition With {.Page = number}
                Return True
            End If

            If element.ValueKind <> JsonValueKind.String Then Return False
            Dim following = element.GetString()
            If String.IsNullOrEmpty(following) OrElse String.Equals(following, cursor, StringComparison.Ordinal) Then Return False
            nextPosition = New ImmichPagePosition With {.Cursor = following}
            Return True
        End Function

        ''' <summary>Der Rumpf in der flachen Schreibweise. Rein funktional, damit sich der Vertrag ohne
        ''' einen laufenden Server pruefen laesst.</summary>
        Private Shared Function BuildPageSearchBody(query As AssetQuery, page As Integer, Optional includeExif As Boolean = True) As String
            Dim fields As New List(Of String) From {$"""page"":{Math.Max(1, page)}", $"""size"":{AssetPageSize}"}
            If query.IsSmart Then fields.Add("""query"":" & JsonSerializer.Serialize(query.SmartText))
            If Not String.IsNullOrWhiteSpace(query.Description) Then fields.Add("""description"":" & JsonSerializer.Serialize(query.Description))
            If query.TagIds.Count > 0 Then fields.Add("""tagIds"":" & JsonSerializer.Serialize(query.TagIds))
            If Not String.IsNullOrWhiteSpace(query.AlbumId) Then fields.Add($"""albumIds"":[{JsonSerializer.Serialize(query.AlbumId)}]")
            If Not String.IsNullOrWhiteSpace(query.PersonId) Then fields.Add($"""personIds"":[{JsonSerializer.Serialize(query.PersonId)}]")
            If Not String.IsNullOrWhiteSpace(query.City) Then fields.Add("""city"":" & JsonSerializer.Serialize(query.City))
            If query.FavoriteOnly Then fields.Add("""isFavorite"":true")
            If query.Rating >= 1 AndAlso query.Rating <= 5 Then fields.Add($"""rating"":{query.Rating}")
            If query.TakenYear > 0 Then
                fields.Add("""takenAfter"":" & JsonSerializer.Serialize(YearStart(query.TakenYear)))
                fields.Add("""takenBefore"":" & JsonSerializer.Serialize(YearStart(query.TakenYear + 1)))
            End If
            ' NICHT isTrashed: das Feld wird stillschweigend ignoriert und die Antwort enthaelt dann
            ' den ganzen normalen Bestand. Ausgewertet wird der Zeitpunkt, und er liegt bewusst einen
            ' Tag voraus, damit eine abweichende Serveruhr nichts verschluckt.
            If query.Trashed Then
                fields.Add("""trashedBefore"":" & JsonSerializer.Serialize(DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)))
            End If
            If includeExif AndAlso Not query.IsSmart Then fields.Add("""withExif"":true")
            Return "{" & String.Join(",", fields) & "}"
        End Function

        ''' <summary>Der Rumpf in der gegliederten Schreibweise. Sie blendet den Papierkorb NICHT von selbst
        ''' aus wie die flache: ohne <c>trashedAt</c> kaemen geloeschte Bilder in jede Liste. Weil der Filter
        ''' damit nie leer ist, erkennt der Server auch die erste Seite ohne cursor als neue Schreibweise.
        ''' Mehrere Kennungen muessen wie bisher alle zutreffen (<c>all</c>).</summary>
        Private Shared Function BuildCursorSearchBody(query As AssetQuery, cursor As String) As String
            Dim filters As New List(Of String) From {$"""trashedAt"":{{""{If(query.Trashed, "ne", "eq")}"":null}}"}
            If Not String.IsNullOrWhiteSpace(query.Description) Then filters.Add($"""description"":{{""like"":{JsonSerializer.Serialize(query.Description)}}}")
            If query.TagIds.Count > 0 Then filters.Add($"""tagIds"":{{""all"":{JsonSerializer.Serialize(query.TagIds)}}}")
            If Not String.IsNullOrWhiteSpace(query.AlbumId) Then filters.Add($"""albumIds"":{{""all"":[{JsonSerializer.Serialize(query.AlbumId)}]}}")
            If Not String.IsNullOrWhiteSpace(query.PersonId) Then filters.Add($"""personIds"":{{""all"":[{JsonSerializer.Serialize(query.PersonId)}]}}")
            If Not String.IsNullOrWhiteSpace(query.City) Then filters.Add($"""city"":{{""eq"":{JsonSerializer.Serialize(query.City)}}}")
            If query.FavoriteOnly Then filters.Add("""isFavorite"":{""eq"":true}")
            If query.Rating >= 1 AndAlso query.Rating <= 5 Then filters.Add($"""rating"":{{""eq"":{query.Rating}}}")
            If query.TakenYear > 0 Then
                filters.Add($"""takenAt"":{{""gte"":{JsonSerializer.Serialize(YearStart(query.TakenYear))},""lte"":{JsonSerializer.Serialize(YearStart(query.TakenYear + 1))}}}")
            End If

            Dim fields As New List(Of String) From {"""filter"":{" & String.Join(",", filters) & "}", $"""size"":{AssetPageSize}"}
            If query.IsSmart Then fields.Add("""query"":" & JsonSerializer.Serialize(query.SmartText)) Else fields.Add("""withExif"":true")
            If cursor IsNot Nothing Then fields.Add("""cursor"":" & JsonSerializer.Serialize(cursor))
            Return "{" & String.Join(",", fields) & "}"
        End Function

        Private Shared Function YearStart(year As Integer) As String
            Return $"{year:0000}-01-01T00:00:00.000Z"
        End Function

        Private Shared Function MatchesMetadataFallback(item As ImmichAsset, query As String, rating As Integer) As Boolean
            If item Is Nothing Then Return False
            If rating >= 1 AndAlso rating <= 5 AndAlso item.Rating <> rating Then Return False
            If String.IsNullOrWhiteSpace(query) Then Return True
            If If(item.FileName, "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 Then Return True
            If If(item.Description, "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 Then Return True
            If item.Tags IsNot Nothing AndAlso item.Tags.Any(Function(t) If(t, "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) Then Return True
            Return False
        End Function

        Private Shared Async Function FindTagIdsForSearchAsync(query As String, cancellationToken As CancellationToken) As Task(Of List(Of String))
            Dim trimmed = If(query, "").Trim()
            If String.IsNullOrWhiteSpace(trimmed) Then Return New List(Of String)()
            Try
                Dim client = GetClient()
                Using resp = Await client.GetAsync(ApiUrl("tags"), cancellationToken).ConfigureAwait(False)
                    If Not resp.IsSuccessStatusCode Then Return New List(Of String)()
                    Dim json = Await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(False)
                    Dim tags = JsonSerializer.Deserialize(Of List(Of ImmichTagDto))(json, JsonOptions)
                    If tags Is Nothing Then Return New List(Of String)()
                    Return tags.
                        Where(Function(t) t IsNot Nothing AndAlso Not String.IsNullOrEmpty(t.Id) AndAlso
                                           ((If(t.Value, "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0) OrElse
                                            (If(t.Name, "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0))).
                        Select(Function(t) t.Id).
                        Distinct(StringComparer.OrdinalIgnoreCase).
                        ToList()
                End Using
            Catch ex As OperationCanceledException When cancellationToken.IsCancellationRequested
                Throw
            Catch ex As Exception
                DiagnosticLogService.LogException("Immich.SearchTags", ex)
                Return New List(Of String)()
            End Try
        End Function

        Private Shared Function IsWithExifRejected(statusCode As Integer, body As String) As Boolean
            If statusCode <> 400 AndAlso statusCode <> 422 Then Return False
            Dim text = If(body, "")
            Return text.IndexOf("withExif", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   text.IndexOf("unknown property", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   text.IndexOf("not allowed", StringComparison.OrdinalIgnoreCase) >= 0
        End Function
    End Class

End Namespace
