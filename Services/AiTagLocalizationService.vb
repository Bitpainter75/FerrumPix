Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text

Namespace Services

    ''' <summary>Übersetzt die stabilen englischen Modellbegriffe für die Oberfläche und bildet die
    ''' Gegenrichtung für Suche/Filter. Die Modell- und Datenbanksprache bleibt immer Englisch;
    ''' deshalb bleibt ein Bild beim Sprachwechsel ohne neue Analyse auffindbar.
    '''
    ''' In XMP geht der kanonische Begriff oder, nach Wahl in den Einstellungen, seine Anzeige in
    ''' EINER festen Sprache (<see cref="XmpWord"/>), unabhängig von der Oberfläche. Beim Einlesen
    ''' zählt jede Form in jeder Sprache samt früheren Anzeigen als derselbe Begriff
    ''' (<see cref="XmpForms"/>).
    '''
    ''' Das Wörterbuch ist absichtlich ein eigener Dienst statt UI-Textressourcen: ein Begriff wie
    ''' "dog" ist Dateninhalt, nicht der Text eines Knopfs. Je Sprache liegt eine Tabelle
    ''' <c>Resources/AiTagNames-&lt;Sprachkuerzel&gt;.tsv</c> in der Anwendung, eine Zeile je Begriff
    ''' des Modellvokabulars (Index, kanonischer Begriff, Anzeige, freiwillig frühere Anzeigen durch
    ''' | getrennt). Eine neue Sprache ist eine neue Datei, kein Eingriff in Modellresultate oder
    ''' Katalog.</summary>
    Public NotInheritable Class AiTagLocalizationService

        Private Sub New()
        End Sub

        Private Const ResourcePrefix As String = "AiTagNames-"
        Private Const ResourceSuffix As String = ".tsv"

        ''' <summary>Eine geladene Sprachtabelle: die Anzeige je kanonischem Begriff und die
        ''' Gegenrichtung. Die Gegenrichtung führt ALLE kanonischen Begriffe einer Anzeige, weil
        ''' zwei Modellbegriffe dieselbe Übersetzung haben können (traffic light und stop light sind
        ''' beide "Ampel") und die Suche dann beide finden muss.</summary>
        Private NotInheritable Class LanguageTable
            Public ReadOnly DisplayByCanonical As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            Public ReadOnly CanonicalsByDisplay As New Dictionary(Of String, List(Of String))(StringComparer.OrdinalIgnoreCase)
            ''' <summary>Frühere Anzeigen je Begriff aus der vierten Spalte. Nur für das Erkennen
            ''' alter XMP-Wörter; Anzeige und Suche sehen sie nicht.</summary>
            Public ReadOnly FormerDisplaysByCanonical As New Dictionary(Of String, List(Of String))(StringComparer.OrdinalIgnoreCase)
        End Class

        ''' <summary>Je Sprachkürzel einmal geladen, auch wenn es keine Tabelle gibt (dann leer).
        ''' Anzeige und Suche laufen je Bild und je Tastendruck; beide Richtungen sind deshalb
        ''' Nachschlagen in einem Wörterbuch, kein Durchlauf über das Vokabular.</summary>
        Private Shared ReadOnly Tables As New ConcurrentDictionary(Of String, Lazy(Of LanguageTable))(StringComparer.OrdinalIgnoreCase)

        Private Shared Function TableFor(culture As CultureInfo) As LanguageTable
            Return TableForCode(If(culture Is Nothing, "", culture.TwoLetterISOLanguageName))
        End Function

        Private Shared Function TableForCode(code As String) As LanguageTable
            Return Tables.GetOrAdd(If(code, ""), Function(key) New Lazy(Of LanguageTable)(Function() LoadTable(key))).Value
        End Function

        ''' <summary>Die Sprachkürzel, für die ein Wörterbuch in der Anwendung steckt, abgeleitet aus
        ''' den eingebetteten Dateien und nicht aus einer zweiten Liste: eine neue Datei erscheint
        ''' damit von selbst in der Auswahl für XMP und beim Erkennen.</summary>
        Public Shared ReadOnly Property LanguageCodes As IReadOnlyList(Of String)
            Get
                Return _languageCodes.Value
            End Get
        End Property

        Private Shared ReadOnly _languageCodes As New Lazy(Of IReadOnlyList(Of String))(AddressOf FindLanguageCodes)

        Private Shared Function FindLanguageCodes() As IReadOnlyList(Of String)
            Dim result As New List(Of String)()
            Try
                For Each resourceName In GetType(AiTagLocalizationService).Assembly.GetManifestResourceNames()
                    If Not resourceName.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim start = resourceName.LastIndexOf(ResourcePrefix, StringComparison.OrdinalIgnoreCase)
                    If start < 0 Then Continue For
                    start += ResourcePrefix.Length
                    Dim code = resourceName.Substring(start, resourceName.Length - ResourceSuffix.Length - start).ToLowerInvariant()
                    If code.Length > 0 AndAlso Not result.Contains(code) Then result.Add(code)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("AiTagLocalizationService.LanguageCodes", ex)
            End Try
            result.Sort(StringComparer.Ordinal)
            Return result
        End Function

        ''' <summary>Das gespeicherte Sprachkürzel für XMP in die Form, mit der gerechnet wird: ""
        ''' für Englisch, sonst ein Kürzel mit Wörterbuch. Ein unbekanntes Kürzel (etwa aus einer
        ''' neueren Fassung mit mehr Sprachen) ergibt Englisch.</summary>
        Public Shared Function NormalizeXmpLanguage(code As String) As String
            Dim wanted = If(code, "").Trim().ToLowerInvariant()
            If wanted.Length = 0 OrElse Not LanguageCodes.Contains(wanted) Then Return ""
            Return wanted
        End Function

        ''' <summary>Das Wort, das für einen kanonischen Begriff in XMP geschrieben wird. Leeres
        ''' Kürzel: der Begriff selbst, unverändert (so wie vor der Wahl der Sprache). Sonst die
        ''' Anzeige im Wörterbuch dieser Sprache, unabhängig von der Oberfläche; fehlt sie, der
        ''' englische Begriff.</summary>
        Public Shared Function XmpWord(canonical As String, languageCode As String) As String
            Dim code = NormalizeXmpLanguage(languageCode)
            If code.Length = 0 OrElse canonical Is Nothing Then Return canonical
            Dim translated As String = Nothing
            If TableForCode(code).DisplayByCanonical.TryGetValue(canonical.Trim(), translated) Then Return translated
            Return canonical
        End Function

        ''' <summary>Jede Form, unter der ein kanonischer Begriff in einer XMP stehen kann: der
        ''' Begriff selbst, seine Anzeige in jeder Sprache mit Wörterbuch und die früheren Anzeigen.
        ''' Normalisiert wie <see cref="NormalizeXmpKeyword"/>; verglichen wird ohne Rücksicht auf
        ''' Groß- und Kleinschreibung.</summary>
        Public Shared Function XmpForms(canonical As String) As IReadOnlyList(Of String)
            Dim key = If(canonical, "").Trim()
            If key.Length = 0 Then Return Array.Empty(Of String)()
            Dim result As New List(Of String) From {key}
            Dim normalized = NormalizeText(key)
            If Not result.Contains(normalized, StringComparer.OrdinalIgnoreCase) Then result.Add(normalized)
            For Each code In LanguageCodes
                Dim table = TableForCode(code)
                Dim shown As String = Nothing
                If table.DisplayByCanonical.TryGetValue(key, shown) AndAlso Not result.Contains(shown, StringComparer.OrdinalIgnoreCase) Then result.Add(shown)
                Dim former As List(Of String) = Nothing
                If table.FormerDisplaysByCanonical.TryGetValue(key, former) Then
                    For Each word In former
                        If Not result.Contains(word, StringComparer.OrdinalIgnoreCase) Then result.Add(word)
                    Next
                End If
            Next
            Return result
        End Function

        ''' <summary>Ein Stichwort aus einer XMP in die Form, in der es gegen <see cref="XmpForms"/>
        ''' verglichen wird: außen ohne Leerraum, Umlaute zusammengesetzt.</summary>
        Public Shared Function NormalizeXmpKeyword(keyword As String) As String
            Return NormalizeText(keyword)
        End Function

        ''' <summary>Die Tabelle der Anfrage oder der Anwendung (wie die Texte von T()): der Browser
        ''' bekommt die Begriffe in seiner Sprache, die volle Oberfläche in der ihren.</summary>
        Private Shared Function CurrentTable() As LanguageTable
            Return TableFor(LocalizationService.TextCulture)
        End Function

        ''' <summary>Liest <c>AiTagNames-&lt;code&gt;.tsv</c> aus der Anwendung. Zeilen mit # sind
        ''' Kopf; jede andere trägt Index, kanonischen Begriff und Anzeige, durch Tabs getrennt, und
        ''' freiwillig als vierte Spalte frühere Anzeigen.
        ''' Fehlt die Tabelle oder ist eine Zeile unbrauchbar, bleibt es für diese Begriffe beim
        ''' englischen Rückfall.</summary>
        Private Shared Function LoadTable(code As String) As LanguageTable
            Dim table As New LanguageTable()
            If String.IsNullOrEmpty(code) Then Return table
            Try
                Dim assembly = GetType(AiTagLocalizationService).Assembly
                Dim wantedName = ResourcePrefix & code & ResourceSuffix
                Dim resourceName = assembly.GetManifestResourceNames().
                    FirstOrDefault(Function(name) name.EndsWith(wantedName, StringComparison.OrdinalIgnoreCase))
                If resourceName Is Nothing Then Return table
                Using stream = assembly.GetManifestResourceStream(resourceName)
                    If stream Is Nothing Then Return table
                    Using reader As New StreamReader(stream, Encoding.UTF8)
                        Dim line = reader.ReadLine()
                        While line IsNot Nothing
                            If line.Length > 0 AndAlso Not line.StartsWith("#"c) Then
                                Dim parts = line.Split(ControlChars.Tab)
                                If parts.Length >= 3 Then
                                    Dim canonical = parts(1).Trim()
                                    Dim shown = NormalizeText(parts(2))
                                    If canonical.Length > 0 AndAlso shown.Length > 0 Then
                                        table.DisplayByCanonical(canonical) = shown
                                        Dim canonicals As List(Of String) = Nothing
                                        If Not table.CanonicalsByDisplay.TryGetValue(shown, canonicals) Then
                                            canonicals = New List(Of String)()
                                            table.CanonicalsByDisplay(shown) = canonicals
                                        End If
                                        If Not canonicals.Contains(canonical, StringComparer.OrdinalIgnoreCase) Then canonicals.Add(canonical)
                                        ' Die freiwillige vierte Spalte: frühere Anzeigen, durch |
                                        ' getrennt. Eine Datei mit drei Spalten bleibt so gültig.
                                        If parts.Length >= 4 Then
                                            Dim former As New List(Of String)()
                                            For Each word In parts(3).Split("|"c)
                                                Dim cleaned = NormalizeText(word)
                                                If cleaned.Length > 0 AndAlso Not former.Contains(cleaned, StringComparer.OrdinalIgnoreCase) Then former.Add(cleaned)
                                            Next
                                            If former.Count > 0 Then table.FormerDisplaysByCanonical(canonical) = former
                                        End If
                                    End If
                                End If
                            End If
                            line = reader.ReadLine()
                        End While
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("AiTagLocalizationService.LoadTable", ex)
            End Try
            Return table
        End Function

        ''' <summary>Leerraum außen weg und Umlaute in der zusammengesetzten Form: ein "ü" aus zwei
        ''' Zeichen soll dasselbe Wort treffen wie das aus einem.</summary>
        Private Shared Function NormalizeText(text As String) As String
            Dim trimmed = If(text, "").Trim()
            If trimmed.Length = 0 Then Return ""
            Return trimmed.Normalize(NormalizationForm.FormC)
        End Function

        ''' <summary>Meldet, dass sich die Anzeige der Begriffe geändert hat (Schalter
        ''' <see cref="AppSettings.TranslateAiTags"/>); Listen bauen sich daraufhin neu, wie nach
        ''' einem Sprachwechsel.</summary>
        Public Shared Event DisplayChanged As EventHandler

        Public Shared Sub RaiseDisplayChanged()
            RaiseEvent DisplayChanged(Nothing, EventArgs.Empty)
        End Sub

        ''' <summary>Der Begriff, wie er angezeigt wird: übersetzt, wenn der Schalter „KI-Stichwörter
        ''' in der Sprache der Oberfläche anzeigen“ an ist (Vorgabe), sonst englisch.</summary>
        Public Shared Function Display(canonical As String) As String
            If Not AppSettingsService.Load().TranslateAiTags Then
                Return If(canonical, "").Trim()
            End If
            Return Translated(canonical)
        End Function

        ''' <summary>Die Übersetzung in der aktuellen Sprache, unabhängig vom Schalter. Für den
        ''' Wortvorrat der Suche: ein übersetztes Wort findet sein Bild auch dann, wenn die Anzeige
        ''' englisch bleibt.</summary>
        Public Shared Function Translated(canonical As String) As String
            Dim key = If(canonical, "").Trim()
            If key.Length = 0 Then Return ""
            Dim shown As String = Nothing
            If CurrentTable().DisplayByCanonical.TryGetValue(key, shown) Then Return shown
            ' Englisch ist der kanonische, portable Rückfall. Er zeigt einen echten Modellbegriff
            ' statt einer leeren Fläche, solange ein Sprachpaket einen Ausdruck nicht enthält oder
            ' es für die Sprache noch keines gibt.
            Return key
        End Function

        ''' <summary>Alle kanonischen Begriffe, die ein Suchtext meinen kann: der Text selbst (das
        ''' trifft englische Modellbegriffe ohne Sonderweg) und jeder Begriff, dessen Anzeige in der
        ''' aktuellen Sprache genau so heißt.</summary>
        Public Shared Function CanonicalsForQuery(text As String) As IReadOnlyList(Of String)
            Dim query = NormalizeText(text)
            If query.Length = 0 Then Return Array.Empty(Of String)()
            Dim result As New List(Of String) From {query}
            Dim canonicals As List(Of String) = Nothing
            If CurrentTable().CanonicalsByDisplay.TryGetValue(query, canonicals) Then
                For Each canonical In canonicals
                    If Not result.Contains(canonical, StringComparer.OrdinalIgnoreCase) Then result.Add(canonical)
                Next
            End If
            Return result
        End Function

    End Class

End Namespace
