Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Vor jedem Schreiben von Katalogangaben neben oder in ein Bild: was darin steht und der
    ''' Katalog noch nicht gelesen hat, kommt zuerst herein.
    '''
    ''' WOZU: Geschrieben werden immer alle Angaben aus dem Katalog. Ein Bild, das der Hintergrundlauf noch
    ''' nicht eingelesen hat, fuehrt dort nichts, und die erste Angabe naehme der Datei alle uebrigen.
    '''
    ''' REGEL: Was der Anwender gerade aendert, bleibt aussen vor. Kennt der Katalog den heutigen Stand der
    ''' Datei, gilt er allein, ein leerer Wert heisst dann "entfernt". Sonst fuellt die Datei, was nie
    ''' angefasst wurde. Eine Angabe des Anwenders weicht nur einer juengeren .fpxmp
    ''' (<see cref="ForeignIsNewer"/>). Laesst sich bei den anderen Dateien nicht sagen, welcher Wert gilt,
    ''' bleiben beide, wie sie sind: der Schreiber laesst die Angabe in der Datei stehen.</summary>
    Partial Public Class LibraryService

        ''' <summary>Bewertung, Etikett und Markierung der Katalogzeile samt den Zeiten der eigenen
        ''' Aenderung ("" ohne).</summary>
        Private Structure StoredMarks
            Public Marks As FileMarks
            Public IsFavorite As Boolean
            Public RatingAt As String
            Public LabelAt As String
            Public PickAt As String

            ''' <summary>Die Angaben, fuer die <paramref name="test"/> gilt; gefragt mit "leer im Katalog"
            ''' und der Zeit der eigenen Aenderung.</summary>
            Public Function Where(test As Func(Of Boolean, String, Boolean)) As CatalogField
                Return If(test(Marks.Rating = 0, RatingAt), CatalogField.Rating, CatalogField.None) Or
                       If(test(Marks.ColorLabel.Length = 0, LabelAt), CatalogField.ColorLabel, CatalogField.None) Or
                       If(test(Marks.PickState = 0, PickAt), CatalogField.PickState, CatalogField.None)
            End Function
        End Structure

        Private Function ReadStoredMarks(filePath As String) As StoredMarks
            Dim result As New StoredMarks With {.Marks = New FileMarks(0, "", 0), .RatingAt = "", .LabelAt = "", .PickAt = ""}
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT IFNULL(Rating,0), IFNULL(ColorLabel,''), IFNULL(PickState,0), IFNULL(IsFavorite,0)," &
                                      " IFNULL(RatingChangedAt,''), IFNULL(ColorLabelChangedAt,''), IFNULL(PickStateChangedAt,'')" &
                                      " FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        If reader.Read() Then
                            result.Marks = New FileMarks(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2))
                            result.IsFavorite = reader.GetInt32(3) <> 0
                            result.RatingAt = reader.GetString(4)
                            result.LabelAt = reader.GetString(5)
                            result.PickAt = reader.GetString(6)
                        End If
                    End Using
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Uebernimmt <paramref name="fields"/> aus <paramref name="marks"/> (und den Favoriten) in
        ''' die Zeile und meldet es. Hat der Anwender dort seit dem Lesen von <paramref name="stored"/>
        ''' selbst etwas geaendert, geschieht nichts.</summary>
        ''' <param name="changedAt">Die Zeit der Aenderung, wenn die Quelle sie kennt (.fpxmp); Nothing laesst
        ''' die Zeiten stehen.</param>
        Private Sub AdoptMarks(filePath As String, stored As StoredMarks, fields As CatalogField, marks As FileMarks,
                               favorite As Boolean, changedAt As String)
            If (fields = CatalogField.None AndAlso Not favorite) OrElse FileOrigin.IsStale(filePath) Then Return
            Dim values As New List(Of (Column As String, Value As Object))()
            Dim add = Sub(field As CatalogField, column As String, value As Object)
                          If (fields And field) = 0 Then Return
                          values.Add((column, value))
                          If changedAt IsNot Nothing Then values.Add((column & "ChangedAt", changedAt))
                      End Sub
            add(CatalogField.Rating, "Rating", marks.Rating)
            add(CatalogField.ColorLabel, "ColorLabel", marks.ColorLabel)
            add(CatalogField.PickState, "PickState", marks.PickState)
            If favorite Then values.Add(("IsFavorite", 1))
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using tx = conn.BeginTransaction(), cmd = conn.CreateCommand()
                    If FileOrigin.Blocks(filePath) Then Return
                    cmd.Transaction = tx
                    cmd.CommandText =
                        "INSERT INTO ImageMeta(FilePath," & String.Join(",", values.Select(Function(v) v.Column)) & ") VALUES($p," &
                        String.Join(",", values.Select(Function(v, i) "$v" & i.ToString(CultureInfo.InvariantCulture))) & ") " &
                        "ON CONFLICT(FilePath) DO UPDATE SET " &
                        String.Join(",", values.Select(Function(v) v.Column & "=excluded." & v.Column)) &
                        " WHERE IFNULL(ImageMeta.RatingChangedAt,'')=$ra AND IFNULL(ImageMeta.ColorLabelChangedAt,'')=$la" &
                        " AND IFNULL(ImageMeta.PickStateChangedAt,'')=$pa"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    For i = 0 To values.Count - 1
                        cmd.Parameters.AddWithValue("$v" & i.ToString(CultureInfo.InvariantCulture), values(i).Value)
                    Next
                    cmd.Parameters.AddWithValue("$ra", stored.RatingAt)
                    cmd.Parameters.AddWithValue("$la", stored.LabelAt)
                    cmd.Parameters.AddWithValue("$pa", stored.PickAt)
                    If cmd.ExecuteNonQuery() = 0 Then Return
                    tx.Commit()
                End Using
            End Using
            Dim change As New CatalogAttributeChange({filePath})
            If (fields And CatalogField.Rating) <> 0 Then change.Rating = marks.Rating
            If (fields And CatalogField.ColorLabel) <> 0 Then change.ColorLabel = marks.ColorLabel
            If (fields And CatalogField.PickState) <> 0 Then change.PickState = marks.PickState
            If favorite Then change.IsFavorite = True
            RaiseEvent AttributesChanged(Me, change)
        End Sub

        ''' <summary>Der Katalogblock fuer das Schreiben der .fpxmp, nachdem hereingekommen ist, was der
        ''' Katalog von der vorhandenen noch nicht gelesen hat. Unter der Schreibsperre zu rufen
        ''' (<see cref="RawSidecarService"/>).</summary>
        ''' <param name="changed">Was der Anwender eben gesetzt oder geleert hat. Keywords heisst: er hat die
        ''' ganze Liste bestimmt.</param>
        ''' <param name="favoriteChanged">Dasselbe fuer den Favoriten.</param>
        ''' <param name="removedKeywords">Eben entfernte Stichwoerter.</param>
        Friend Function GetSidecarCatalogDataForWrite(filePath As String, Optional changed As CatalogField = CatalogField.None,
                                                      Optional favoriteChanged As Boolean = False,
                                                      Optional removedKeywords As IEnumerable(Of String) = Nothing) As RawSidecarService.RawSidecarCatalogData
            AdoptFpxmpMarks(filePath, changed, favoriteChanged, removedKeywords)
            Return GetSidecarCatalogData(filePath)
        End Function

        Private Sub AdoptFpxmpMarks(filePath As String, changed As CatalogField, favoriteChanged As Boolean,
                                    removedKeywords As IEnumerable(Of String))
            If Not RawSidecarService.IsReadOnlyFormat(filePath) OrElse Not IsCatalogWritable(filePath) Then Return
            Dim sidecarPath = RawSidecarService.SidecarPathFor(filePath)
            If Not File.Exists(sidecarPath) OrElse HasReadCurrentFpxmp(filePath, sidecarPath) Then Return
            Dim present = RawSidecarService.TryReadCatalog(filePath)
            If present Is Nothing Then Return

            Dim writtenAt = File.GetLastWriteTimeUtc(sidecarPath)
            Dim stored = ReadStoredMarks(filePath)
            Dim marks As New FileMarks(present.Rating, present.ColorLabel, present.PickState)
            Dim named = If(present.Rating.HasValue, CatalogField.Rating, CatalogField.None) Or
                        If(present.ColorLabel IsNot Nothing, CatalogField.ColorLabel, CatalogField.None) Or
                        If(present.PickState.HasValue, CatalogField.PickState, CatalogField.None)
            ' Ohne Zeit einer eigenen Aenderung geht ein Wert der .fpxmp vor, wie beim Einlesen; ein
            ' leerer nimmt dem Katalog nichts.
            Dim fields = named And Not changed And
                         (stored.Where(Function(isEmpty, changedAt) changedAt.Length = 0) And NamedMarks(marks) Or
                          stored.Where(Function(isEmpty, changedAt) changedAt.Length > 0 AndAlso ForeignIsNewer(writtenAt, changedAt, False)))
            AdoptMarks(filePath, stored, fields And Not SameMarks(stored.Marks, marks), marks,
                       favorite:=present.IsFavorite.GetValueOrDefault() AndAlso Not stored.IsFavorite AndAlso Not favoriteChanged,
                       changedAt:=writtenAt.ToString("o", CultureInfo.InvariantCulture))
            If (changed And CatalogField.Keywords) <> 0 OrElse present.Keywords.Count = 0 Then Return
            Dim merged = ImportFileKeywords(filePath, WithoutWords(present.Keywords, If(removedKeywords, Enumerable.Empty(Of String)()).ToList()))
            If merged IsNot Nothing Then NotifyTagsImported(filePath, merged)
        End Sub

        ''' <summary>Hat der Katalog den heutigen Stand der .fpxmp gelesen? Verglichen wird nur ihr Teil des
        ''' Stempels (<see cref="ComposeSidecarStamp"/>).</summary>
        Private Function HasReadCurrentFpxmp(filePath As String, sidecarPath As String) As Boolean
            Const prefix = "fpxmp:"
            Dim part = If(GetMetaForPaths({filePath}).Values.FirstOrDefault()?.ScannedSidecarModifiedAt, "").Split("|"c).
                FirstOrDefault(Function(entry) entry.StartsWith(prefix, StringComparison.Ordinal))
            Return part IsNot Nothing AndAlso FileTimeStamp.Matches(part.Substring(prefix.Length), File.GetLastWriteTime(sidecarPath))
        End Function

        ''' <summary>Die Angaben, die in <paramref name="marks"/> einen Wert haben.</summary>
        Private Shared Function NamedMarks(marks As FileMarks) As CatalogField
            Return marks.SameIn(marks)
        End Function

        ''' <summary>Die Angaben, die auf beiden Seiten gleich sind, auch leer.</summary>
        Private Shared Function SameMarks(a As FileMarks, b As FileMarks) As CatalogField
            Return a.SameIn(b) Or (CatalogField.All And Not NamedMarks(a) And Not NamedMarks(b))
        End Function

        ''' <summary>Vor dem Schreiben der XMP-Beistelldatei: eine juengere Aenderung eines anderen Programms
        ''' (<see cref="ReconcileXmpMarks"/>) und alles, was der Katalog von .fpxmp und Beistelldatei noch
        ''' nicht gelesen hat. Wirft nie.</summary>
        ''' <param name="changed">Wie bei <see cref="GetSidecarCatalogDataForWrite"/>.</param>
        ''' <returns>Die Angaben, die der Schreiber in der Beistelldatei stehen laesst.</returns>
        Friend Function AdoptBeforeOwnXmpWrite(filePath As String, Optional changed As CatalogField = CatalogField.None,
                                               Optional removedKeywords As IEnumerable(Of String) = Nothing) As CatalogField
            If String.IsNullOrWhiteSpace(filePath) OrElse VariantKey.IsVariant(filePath) OrElse IsServerPseudoPath(filePath) Then Return CatalogField.None
            CatalogFileBatch.Settle(filePath)
            Try
                Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
                If String.IsNullOrEmpty(sidecarPath) Then Return CatalogField.None
                ' Die .fpxmp geht der XMP vor.
                AdoptFpxmpMarks(filePath, changed, False, removedKeywords)
                Dim sidecar = XmpSidecarService.ReadSidecar(sidecarPath)
                Dim taken = ReconcileXmpMarks(filePath, sidecarPath, sidecar, writeOwnSidecar:=True, ownSidecarCatalog:=Nothing,
                                              changed:=changed, removedKeywords:=removedKeywords)
                If sidecar Is Nothing OrElse Not IsCatalogWritable(filePath) OrElse HasReadCurrentXmpSidecar(filePath) Then Return CatalogField.None

                Dim marks As New FileMarks(sidecar.Rating, sidecar.ColorLabel, sidecar.PickState)
                Dim stored = ReadStoredMarks(filePath)
                Dim open = NamedMarks(marks) And Not changed And Not SameMarks(stored.Marks, marks) And
                           Not GetRemovedMarks(filePath).Marks(KeywordSource.Sidecar).SameIn(marks)
                Dim left = CatalogField.None
                If open <> CatalogField.None Then
                    Dim writtenAt = File.GetLastWriteTimeUtc(sidecarPath)
                    ' Beim ersten Blick hat der Abgleich nur vermerkt, und gefuellt wird nur Leeres. Danach
                    ' hat er schon entschieden, und offen ist nur noch, was der Anwender nie selbst gesetzt hat.
                    Dim isUndecided = Function(changedAt As String) changedAt.Length = 0 OrElse
                                                                    (taken.FirstSight AndAlso ForeignIsNewer(writtenAt, changedAt, False))
                    Dim fields = open And stored.Where(Function(isEmpty, changedAt) isEmpty AndAlso isUndecided(changedAt))
                    If fields <> CatalogField.None Then fields = fields And Not MarksNamedByFpxmp(filePath)
                    AdoptMarks(filePath, stored, fields, marks, favorite:=False, changedAt:=Nothing)
                    ' Auch nach dem ersten Blick: der Katalog hat die Beistelldatei immer noch nicht gelesen, und
                    ' die Angabe davor hat den anderen Wert darin stehen lassen.
                    left = open And stored.Where(Function(isEmpty, changedAt) Not isEmpty AndAlso isUndecided(changedAt))
                End If
                If (changed And CatalogField.Keywords) = 0 Then KeywordFileWriter.AdoptUnreadSidecarWords(filePath, sidecar.Keywords)
                Return left
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.AdoptBeforeOwnXmpWrite", ex)
                ' Ungeklaert, was in der Datei steht: dann nur schreiben, was eben gesetzt wurde.
                Return CatalogField.All And Not changed
            End Try
        End Function

        ''' <summary>Die Angaben, die die .fpxmp ausdruecklich leer nennt: sie fuellt keine andere Quelle.</summary>
        Private Shared Function MarksNamedByFpxmp(filePath As String) As CatalogField
            Dim present = If(RawSidecarService.IsReadOnlyFormat(filePath), RawSidecarService.TryReadCatalog(filePath), Nothing)
            If present Is Nothing Then Return CatalogField.None
            Return If(present.Rating.GetValueOrDefault(1) = 0, CatalogField.Rating, CatalogField.None) Or
                   If(present.ColorLabel IsNot Nothing AndAlso present.ColorLabel.Length = 0, CatalogField.ColorLabel, CatalogField.None) Or
                   If(present.PickState.GetValueOrDefault(1) = 0, CatalogField.PickState, CatalogField.None)
        End Function

        ''' <summary>Dasselbe vor dem Schreiben in die Bilddatei, samt der Beistelldatei, die dabei mitgeht.
        ''' Liest die Aufnahmedaten, gehoert also auf einen Hintergrundfaden.
        '''
        ''' Die Zeit einer Bilddatei sagt weniger als die einer Begleitdatei: auch Stichwoerter und Titel
        ''' aendern sie. Ein juengerer Wert darin ersetzt deshalb keinen des Anwenders, er bleibt nur
        ''' stehen.</summary>
        ''' <returns>Die Angaben, die der Schreiber stehen laesst.</returns>
        Friend Function AdoptBeforeOwnFileWrite(filePath As String, changed As CatalogField) As CatalogField
            Dim left = AdoptBeforeOwnXmpWrite(filePath, changed)
            If IsServerTempPath(filePath) OrElse Not IsCatalogWritable(filePath) OrElse HasReadCurrentFile(filePath) Then Return left
            Dim data = ExifService.ReadExif(filePath)
            If data Is Nothing Then Return left
            Dim marks As New FileMarks(ExifService.GetXmpRating(data), data.XmpColorLabel, data.XmpPickState)
            Dim stored = ReadStoredMarks(filePath)
            Dim open = NamedMarks(marks) And Not changed And Not SameMarks(stored.Marks, marks) And
                       Not GetRemovedMarks(filePath).Marks(KeywordSource.ImageFile).SameIn(marks)
            If open = CatalogField.None Then Return left
            Dim modifiedAt = File.GetLastWriteTimeUtc(filePath)
            Using FileOrigin.Recording(data.Origin)
                AdoptMarks(filePath, stored, open And stored.Where(Function(isEmpty, changedAt) isEmpty AndAlso changedAt.Length = 0),
                           marks, favorite:=False, changedAt:=Nothing)
            End Using
            Return left Or (open And stored.Where(
                Function(isEmpty, changedAt) If(changedAt.Length = 0, Not isEmpty, ForeignIsNewer(modifiedAt, changedAt, False))))
        End Function

    End Class

End Namespace
