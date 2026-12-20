Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text.Json
Imports System.Text.Json.Serialization

Namespace Services

    ''' <summary>
    ''' Ein Favorit in der Galerie-Seitenleiste. Alles Navigierbare kann Favorit werden: ein
    ''' Ordner, ein Knoten einer Serverquelle (Alle Fotos, Album, Person, Ort, Stichwort) oder eine
    ''' gespeicherte Suche.
    ''' Der Eintrag traegt nur die IDENTITAET des Ziels - der Favoriten-Tab baut daraus beim
    ''' Anzeigen wieder einen echten Navigationsknoten, damit ein Klick genau dasselbe tut wie im
    ''' Herkunfts-Tab (und eine inzwischen geloeschte Suche/ein fehlender Ordner auffaellt).
    ''' </summary>
    Public Class FavoriteEntry
        ''' "Folder", "Immich", "Nextcloud" oder "Search".
        Public Property Kind As String = "Folder"
        ''' Anzeigename in der Liste (frei umbenennbar, Standard = Name des Ziels).
        Public Property Name As String = ""
        ''' Nur bei Kind="Folder": absoluter Ordnerpfad.
        Public Property Path As String = ""
        ''' Nur bei Kind="Search": Id des SearchListEntry.
        Public Property SearchId As String = ""
        ''' Nur bei einer SERVERQUELLE: Knotenart (ImmichAlbum, NextcloudPerson, …) und die Ziel-Id
        ''' des Servers (Album-/Personen-Id, Ortsname, Cluster). Beides zusammen macht den Knoten
        ''' eindeutig - eine Album-Id kann dieselbe Zeichenfolge sein wie ein Ortsname.
        '''
        ''' Der NAME IN DER DATEI heisst weiter ImmichKind/ImmichId: er stammt aus der Zeit, als es
        ''' nur eine Serverquelle gab, und ein Wechsel wuerde die Favoriten aller bestehenden
        ''' Installationen verlieren. Im Code steht der richtige Name.
        <JsonPropertyName("ImmichKind")>
        Public Property NodeKind As String = ""
        <JsonPropertyName("ImmichId")>
        Public Property NodeId As String = ""

        ''' <summary>Stabiler Schluessel eines Favoriten - damit derselbe Ordner/Knoten nicht
        ''' doppelt in der Liste landet und "Zu Favoriten hinzufuegen" beim zweiten Mal nichts tut
        ''' verhaelt.</summary>
        Public ReadOnly Property Key As String
            Get
                Select Case NormalizeKind(Kind)
                    Case "Search" : Return "search|" & If(SearchId, "").ToLowerInvariant()
                    Case "Immich" : Return "immich|" & If(NodeKind, "").ToLowerInvariant() & "|" & If(NodeId, "").ToLowerInvariant()
                    Case "Nextcloud" : Return "nextcloud|" & If(NodeKind, "").ToLowerInvariant() & "|" & If(NodeId, "").ToLowerInvariant()
                    Case Else : Return "folder|" & NormalizePath(Path)
                End Select
            End Get
        End Property

        ''' <summary>Ordnerpfad für den Schluessel normalisieren - die Gross-/Kleinschreibung wird nur
        ''' unter Windows eingeebnet. Auf Linux und macOS-Dateisystemen mit Beachtung der
        ''' Gross-/Kleinschreibung sind /Bilder/RAW und /Bilder/raw ZWEI Ordner; ein gemeinsames
        ''' ToLowerInvariant hatte sie zu einem Favoriten verschmolzen, sodass der zweite sich nicht
        ''' anlegen liess und das Entfernen den falschen Eintrag treffen konnte.
        ''' Beide Trennzeichen werden abgeschnitten: unter Windows ist AltDirectorySeparatorChar der
        ''' Schraegstrich, und ein von Hand eingetragener Pfad kann auf jedem von beiden enden.</summary>
        Friend Shared Function NormalizePath(value As String) As String
            Dim p = If(value, "").TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Return If(OperatingSystem.IsWindows(), p.ToLowerInvariant(), p)
        End Function

        Friend Shared Function NormalizeKind(value As String) As String
            Select Case If(value, "").Trim().ToLowerInvariant()
                Case "search" : Return "Search"
                Case "immich" : Return "Immich"
                Case "nextcloud" : Return "Nextcloud"
                Case Else : Return "Folder"
            End Select
        End Function
    End Class

    ''' <summary>Speichert die Favoriten der Galerie-Seitenleiste - eigene Datei neben den
    ''' Suchlisten (gleiches Muster wie SearchListService), damit sie unabhaengig von den
    ''' Anwendungseinstellungen gesichert/uebertragen werden koennen.</summary>
    Public NotInheritable Class FavoritesService

        Private Sub New()
        End Sub

        ''' <summary>Im Datenordner (AppFolders.FavoritesPath); bis zum Umzug beim Start von 0.9.92
        ''' lag die Datei bei den Einstellungen.</summary>
        Private Shared ReadOnly Property FavoritesPath As String
            Get
                Return AppFolders.FavoritesPath
            End Get
        End Property

        Private Shared ReadOnly JsonOptions As New JsonSerializerOptions With {.WriteIndented = True}

        Public Shared Function Load() As List(Of FavoriteEntry)
            JsonStoreService.RemoveStaleTemps(FavoritesPath, "Favorites")
            Dim entries As List(Of FavoriteEntry) = Nothing
            TryLoad(entries)
            Return entries
        End Function

        ''' <summary>
        ''' Liest die Favoriten und sagt, OB das gelungen ist. Der Unterschied ist der Kern:
        ''' Aendern besteht aus Lesen und Zurueckschreiben, und nach einem misslungenen Lesen
        ''' darf gar nicht geschrieben werden - sonst ersetzt der naechste gesetzte Favorit den
        ''' gesamten Bestand durch eine Datei mit genau diesem einen Eintrag.
        '''
        ''' Liefert immer eine benutzbare Liste (fuer die Anzeige), aber False, wenn die Datei
        ''' da war und nicht gelesen werden konnte. Eine fehlende Datei ist KEIN Fehler.
        ''' </summary>
        Private Shared Function TryLoad(ByRef entries As List(Of FavoriteEntry)) As Boolean
            entries = New List(Of FavoriteEntry)()
            Try
                If Not File.Exists(FavoritesPath) Then Return True
                entries = Normalize(JsonSerializer.Deserialize(Of List(Of FavoriteEntry))(File.ReadAllText(FavoritesPath)))
                Return True
            Catch ex As JsonException
                ' Angebrochene Datei zur Seite legen, bevor irgendetwas sie ueberschreibt.
                SetAsideFileNotices.Record(SetAsideFileKind.Favorites, JsonStoreService.BackupUnreadable(FavoritesPath, "Favorites"))
                entries = New List(Of FavoriteEntry)()
                Return False
            Catch ex As Exception
                DiagnosticLogService.LogException("Favorites.Load", ex)
                entries = New List(Of FavoriteEntry)()
                Return False
            End Try
        End Function

        ''' <summary>Schreibt die Liste. False, wenn nichts geschrieben wurde; die alte Datei steht
        ''' dann unveraendert (JsonStoreService.WriteAtomic).</summary>
        Public Shared Function Save(entries As IEnumerable(Of FavoriteEntry)) As Boolean
            Return JsonStoreService.WriteAtomic(FavoritesPath,
                                                JsonSerializer.Serialize(Normalize(entries?.ToList()), JsonOptions),
                                                "Favorites")
        End Function

        ''' <summary>Was eine Aenderung an den Favoriten ergeben hat. Fehlgeschlagen und "nichts zu
        ''' tun" MUESSEN getrennt bleiben: frueher hiessen beide False, und ein gescheitertes Lesen
        ''' oder Schreiben erschien in der Statuszeile als "ist bereits ein Favorit".</summary>
        Public Enum FavoriteChangeResult
            Changed
            Unchanged
            Failed
        End Enum

        ' Lesen, Aendern und Zurueckschreiben gehoeren zusammen: zwei Aenderungen kurz
        ' hintereinander duerfen sich nicht gegenseitig den Stand wegschreiben.
        Private Shared ReadOnly _changeLock As New Object()

        ''' <summary>Legt den Favoriten an, wenn er noch nicht da ist. True, wenn sich die Liste
        ''' geaendert hat. Wer einen Fehlschlag melden will, nimmt <see cref="TryAdd"/>.</summary>
        Public Shared Function Add(entry As FavoriteEntry) As Boolean
            Return TryAdd(entry) = FavoriteChangeResult.Changed
        End Function

        Public Shared Function TryAdd(entry As FavoriteEntry) As FavoriteChangeResult
            If entry Is Nothing Then Return FavoriteChangeResult.Unchanged
            SyncLock _changeLock
                Dim entries As List(Of FavoriteEntry) = Nothing
                ' Nicht schreiben, wenn das Lesen misslungen ist: die Liste waere dann leer und
                ' wuerde den ganzen Bestand ersetzen.
                If Not TryLoad(entries) Then Return FavoriteChangeResult.Failed
                If entries.Any(Function(f) String.Equals(f.Key, entry.Key, StringComparison.Ordinal)) Then Return FavoriteChangeResult.Unchanged
                entries.Add(entry)
                Return If(Save(entries), FavoriteChangeResult.Changed, FavoriteChangeResult.Failed)
            End SyncLock
        End Function

        Public Shared Function Remove(key As String) As Boolean
            Return TryRemove(key) = FavoriteChangeResult.Changed
        End Function

        Public Shared Function TryRemove(key As String) As FavoriteChangeResult
            If String.IsNullOrWhiteSpace(key) Then Return FavoriteChangeResult.Unchanged
            SyncLock _changeLock
                Dim entries As List(Of FavoriteEntry) = Nothing
                If Not TryLoad(entries) Then Return FavoriteChangeResult.Failed
                Dim removed = entries.RemoveAll(Function(f) String.Equals(f.Key, key, StringComparison.Ordinal))
                If removed <= 0 Then Return FavoriteChangeResult.Unchanged
                Return If(Save(entries), FavoriteChangeResult.Changed, FavoriteChangeResult.Failed)
            End SyncLock
        End Function

        ''' <summary>Aendert den Anzeigenamen eines Favoriten. Nur den Eintrag in der Liste - das Ziel
        ''' dahinter (Ordner, Album, Suche) bleibt unberuehrt.</summary>
        Public Shared Function Rename(key As String, name As String) As Boolean
            Return TryRename(key, name) = FavoriteChangeResult.Changed
        End Function

        Public Shared Function TryRename(key As String, name As String) As FavoriteChangeResult
            If String.IsNullOrWhiteSpace(key) OrElse String.IsNullOrWhiteSpace(name) Then Return FavoriteChangeResult.Unchanged
            SyncLock _changeLock
                Dim entries As List(Of FavoriteEntry) = Nothing
                If Not TryLoad(entries) Then Return FavoriteChangeResult.Failed
                Dim target = entries.FirstOrDefault(Function(f) String.Equals(f.Key, key, StringComparison.Ordinal))
                If target Is Nothing Then Return FavoriteChangeResult.Unchanged
                Dim trimmed = name.Trim()
                If String.Equals(target.Name, trimmed, StringComparison.Ordinal) Then Return FavoriteChangeResult.Unchanged
                target.Name = trimmed
                Return If(Save(entries), FavoriteChangeResult.Changed, FavoriteChangeResult.Failed)
            End SyncLock
        End Function

        Public Shared Function Contains(key As String) As Boolean
            If String.IsNullOrWhiteSpace(key) Then Return False
            Return Load().Any(Function(f) String.Equals(f.Key, key, StringComparison.Ordinal))
        End Function

        Public Shared Function Normalize(value As List(Of FavoriteEntry)) As List(Of FavoriteEntry)
            Dim result As New List(Of FavoriteEntry)()
            Dim seen As New HashSet(Of String)(StringComparer.Ordinal)
            For Each item In If(value, New List(Of FavoriteEntry)())
                If item Is Nothing Then Continue For
                item.Kind = FavoriteEntry.NormalizeKind(item.Kind)
                item.Name = If(item.Name, "").Trim()
                item.Path = If(item.Path, "").Trim()
                item.SearchId = If(item.SearchId, "").Trim()
                item.NodeKind = If(item.NodeKind, "").Trim()
                item.NodeId = If(item.NodeId, "").Trim()

                ' Ein Favorit ohne Ziel waere eine tote Zeile - er faellt beim Laden still weg.
                Select Case item.Kind
                    Case "Folder" : If String.IsNullOrWhiteSpace(item.Path) Then Continue For
                    Case "Search" : If String.IsNullOrWhiteSpace(item.SearchId) Then Continue For
                    Case "Immich", "Nextcloud" : If String.IsNullOrWhiteSpace(item.NodeKind) Then Continue For
                End Select
                If String.IsNullOrWhiteSpace(item.Name) Then
                    item.Name = If(item.Kind = "Folder", Path.GetFileName(item.Path.TrimEnd(IO.Path.DirectorySeparatorChar)), item.Kind)
                End If
                If seen.Add(item.Key) Then result.Add(item)
            Next
            Return result
        End Function

    End Class

End Namespace
