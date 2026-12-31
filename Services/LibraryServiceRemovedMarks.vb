Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports Microsoft.Data.Sqlite

Namespace Services

    ''' <summary>Bewertung, Etikett und Markierung, wie EINE Quelle sie traegt; 0 und leer heissen
    ''' "keine Angabe".</summary>
    Friend Structure FileMarks

        Public ReadOnly Rating As Integer
        Public ReadOnly ColorLabel As String
        Public ReadOnly PickState As Integer

        Public Sub New(rating As Integer?, colorLabel As String, pickState As Integer?)
            Me.Rating = Math.Max(0, Math.Min(5, If(rating, 0)))
            Me.ColorLabel = If(colorLabel, "")
            Me.PickState = LibraryService.NormalizePickState(If(pickState, 0))
        End Sub

        Public Shared Function Pick(fields As CatalogField, yes As FileMarks, no As FileMarks) As FileMarks
            Return New FileMarks(If((fields And CatalogField.Rating) <> 0, yes, no).Rating,
                                 If((fields And CatalogField.ColorLabel) <> 0, yes, no).ColorLabel,
                                 If((fields And CatalogField.PickState) <> 0, yes, no).PickState)
        End Function

        ''' <summary>Die Angaben, die hier einen Wert haben und in <paramref name="other"/> denselben.</summary>
        Public Function SameIn(other As FileMarks) As CatalogField
            Dim same = CatalogField.None
            If Rating > 0 AndAlso Rating = other.Rating Then same = same Or CatalogField.Rating
            If If(ColorLabel, "").Length > 0 AndAlso String.Equals(ColorLabel, other.ColorLabel, StringComparison.OrdinalIgnoreCase) Then same = same Or CatalogField.ColorLabel
            If PickState <> 0 AndAlso PickState = other.PickState Then same = same Or CatalogField.PickState
            Return same
        End Function

        Public ReadOnly Property IsEmpty As Boolean
            Get
                Return Rating = 0 AndAlso PickState = 0 AndAlso String.IsNullOrEmpty(ColorLabel)
            End Get
        End Property

    End Structure

    ''' <summary>Welches vorhandene xmp:Label ein Schreiben ersetzen oder entfernen darf
    ''' (<see cref="CatalogMetadataService.ApplyLabel"/>). Ein Text ohne bekannte Farbe ("Kunde Nord") kommt
    ''' von einem anderen Programm, und der Katalog zeigt ihn nie: er faellt nur, wenn der Anwender selbst
    ''' ein Etikett setzt oder entfernt.</summary>
    Public Enum XmpLabelScope
        ''' <summary>Der Anwender hat das Etikett nie angefasst: ohne Farbe im Katalog bleibt jedes, eine
        ''' eingelesene Farbe ersetzt nur eine bekannte.</summary>
        None
        ''' <summary>Eine Farbe, die FerrumPix kennt.</summary>
        KnownColor
        ''' <summary>Jedes, auch einen Text ohne bekannte Farbe.</summary>
        Any
    End Enum

    ''' <summary>Die Werte, die der Anwender einem Bild genommen hat und die in einer Quelle noch
    ''' stehen, je Quelle einzeln.</summary>
    Friend NotInheritable Class RemovedMarks

        Private Const Separator As Char = ChrW(31)
        Private Shared ReadOnly Prefixes As New Dictionary(Of KeywordSource, Char) From {
            {KeywordSource.ImageFile, "F"c}, {KeywordSource.Sidecar, "X"c}, {KeywordSource.Foreign, "P"c}}

        Private ReadOnly _marks As New Dictionary(Of KeywordSource, FileMarks)()

        ''' <summary>Hat sich seit dem Lesen etwas geaendert, das zurueckgeschrieben gehoert?</summary>
        Public Property Changed As Boolean

        Private Sub New()
        End Sub

        Public Shared Function Parse(stored As String) As RemovedMarks
            Dim result As New RemovedMarks()
            For Each entry In If(stored, "").Split(Separator, StringSplitOptions.RemoveEmptyEntries)
                Dim parts = entry.Substring(1).Split(";"c, 3)
                Dim rating As Integer
                Dim pick As Integer
                If parts.Length < 3 OrElse Not Integer.TryParse(parts(0), NumberStyles.Integer, CultureInfo.InvariantCulture, rating) OrElse
                   Not Integer.TryParse(parts(1), NumberStyles.Integer, CultureInfo.InvariantCulture, pick) Then Continue For
                For Each source In Prefixes
                    If entry(0) = source.Value Then result._marks(source.Key) = New FileMarks(rating, parts(2), pick)
                Next
            Next
            Return result
        End Function

        ''' <summary>Die Form fuer die Spalte: je Quelle ein Buchstabe, dahinter Sterne, Markierung und
        ''' Etikett, etwa "F4;1;#E74C3C".</summary>
        Public Overrides Function ToString() As String
            Return String.Join(Separator, Prefixes.Where(Function(source) Not Marks(source.Key).IsEmpty).Select(
                Function(source)
                    Dim m = Marks(source.Key)
                    Return source.Value & m.Rating.ToString(CultureInfo.InvariantCulture) & ";" &
                           m.PickState.ToString(CultureInfo.InvariantCulture) & ";" & m.ColorLabel
                End Function))
        End Function

        Public Function Marks(source As KeywordSource) As FileMarks
            Dim result As FileMarks = Nothing
            _marks.TryGetValue(source, result)
            Return result
        End Function

        ''' <summary>Haelt <paramref name="fields"/> aus <paramref name="current"/> als weggenommen fest,
        ''' oder als nicht weggenommen, wo dort nichts steht.</summary>
        Public Sub Note(source As KeywordSource, fields As CatalogField, current As FileMarks)
            Dim before = Marks(source)
            Dim after = FileMarks.Pick(fields, current, before)
            If after.Rating = before.Rating AndAlso after.PickState = before.PickState AndAlso
               String.Equals(after.ColorLabel, If(before.ColorLabel, ""), StringComparison.Ordinal) Then Return
            _marks(source) = after
            Changed = True
        End Sub

        ''' <summary>Die Angaben einer eben gelesenen Quelle ohne die weggenommenen. Gemerkt bleibt nur,
        ''' was noch unveraendert darin steht: ein anderer oder spaeter neu vergebener Wert gilt.</summary>
        Public Function Without(source As KeywordSource, current As FileMarks) As FileMarks
            Dim removed = Marks(source).SameIn(current)
            Note(source, CatalogField.All And Not removed, Nothing)
            Return FileMarks.Pick(removed, Nothing, current)
        End Function

    End Class

    ''' <summary>Der Vermerk der weggenommenen Sterne, Etiketten und Markierungen (Spalte
    ''' ImageMeta.RemovedMarks), das Gegenstueck zu <see cref="RemovedKeywords"/>.
    '''
    ''' WOZU: Das Einlesen fuellt, was im Katalog leer ist. Nimmt der Anwender eine Angabe weg, ohne dass
    ''' die Datei mitgeschrieben wird, steht sie dort weiter, und das naechste Einlesen braechte sie
    ''' zurueck, gleich weshalb sich die Datei geaendert hat.
    '''
    ''' VERMERKT WIRD NUR, WAS DER KATALOG SCHON GELESEN HATTE. Ein leerer Wert neben einer Datei, deren
    ''' heutigen Stand er nicht kennt, kann auch "noch nicht eingelesen" heissen; dann gilt die Datei.
    ''' Bei RAW und PSD entscheidet ohnehin die .fpxmp, in der das Wegnehmen selbst steht.</summary>
    Partial Public Class LibraryService

        ''' <summary>Lesen, Aendern und Schreiben des Vermerks gehoeren zusammen.</summary>
        Private ReadOnly _removedMarksGate As New Object()

        Friend Function GetRemovedMarks(filePath As String) As RemovedMarks
            If String.IsNullOrWhiteSpace(filePath) Then Return RemovedMarks.Parse("")
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT RemovedMarks FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Return RemovedMarks.Parse(TryCast(cmd.ExecuteScalar(), String))
                End Using
            End Using
        End Function

        ''' <summary>Aendert den Vermerk; eine Zeile entsteht dabei nicht.</summary>
        Private Sub ChangeRemovedMarks(filePath As String, change As Action(Of RemovedMarks))
            SyncLock _removedMarksGate
                Dim removed = GetRemovedMarks(filePath)
                change(removed)
                If Not removed.Changed Then Return
                Using conn = New SqliteConnection(_connectionString)
                    conn.Open()
                    Using cmd = conn.CreateCommand()
                        cmd.CommandText = "UPDATE ImageMeta SET RemovedMarks=$m WHERE FilePath=$p"
                        cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                        cmd.Parameters.AddWithValue("$m", removed.ToString())
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
            End SyncLock
        End Sub

        ''' <summary>Was die Quellen beim Einlesen fuer einen leeren Katalog anbieten: ihre Angaben ohne
        ''' die weggenommenen. Fuer beide Wege des Einlesens (<see cref="FileCatalogImportService"/> und
        ''' den Ordnerlauf der Galerie).</summary>
        Friend Function OfferFileMarks(filePath As String, embedded As FileMarks, sidecar As XmpSidecarService.XmpSidecarData,
                                       foreign As Pp3SidecarService.Pp3Data) As (Embedded As FileMarks, Sidecar As FileMarks, Foreign As FileMarks)
            Dim fromSidecar = New FileMarks(sidecar?.Rating, sidecar?.ColorLabel, sidecar?.PickState)
            Dim fromForeign = New FileMarks(foreign?.Rating, foreign?.ColorLabel, foreign?.PickState)
            ' Der Vermerk gehoert zu dem Bild, das jetzt hier liegt, die Angaben zu einem anderen.
            If FileOrigin.Blocks(filePath) Then Return (New FileMarks(Nothing, Nothing, Nothing), New FileMarks(Nothing, Nothing, Nothing), New FileMarks(Nothing, Nothing, Nothing))
            ChangeRemovedMarks(filePath,
                Sub(removed)
                    embedded = removed.Without(KeywordSource.ImageFile, embedded)
                    ' Nothing kann auch heissen, dass sich die Datei gerade nicht lesen liess: dann bleibt
                    ' der Vermerk.
                    If sidecar IsNot Nothing OrElse (Not removed.Marks(KeywordSource.Sidecar).IsEmpty AndAlso
                                                     KeywordImportService.SidecarNamesNothing(filePath)) Then
                        fromSidecar = removed.Without(KeywordSource.Sidecar, fromSidecar)
                    End If
                    If foreign IsNot Nothing OrElse Pp3SidecarService.IsEnabled Then fromForeign = removed.Without(KeywordSource.Foreign, fromForeign)
                End Sub)
            Return (embedded, fromSidecar, fromForeign)
        End Function

        ''' <summary>Nach dem Wegnehmen: vermerkt, welche Quelle den weggenommenen Wert noch traegt.</summary>
        Friend Sub NoteRemovedMarks(filePath As String)
            Dim emptied = EmptiedMarks(filePath)
            If emptied = CatalogField.None OrElse Not File.Exists(filePath) Then Return
            Dim before = File.GetLastWriteTimeUtc(filePath)
            Dim sidecarBefore = SidecarStamp(filePath)

            Dim embedded As FileMarks = Nothing
            Dim readFile = HasReadCurrentFile(filePath)
            If readFile Then
                Dim data = ExifService.ReadExif(filePath)
                readFile = data IsNot Nothing
                If readFile Then embedded = New FileMarks(ExifService.GetXmpRating(data), data.XmpColorLabel, data.XmpPickState)
            End If
            Dim sidecarPath = XmpSidecarService.FindSidecar(filePath)
            Dim sidecar = If(String.IsNullOrEmpty(sidecarPath) OrElse Not HasReadCurrentXmpSidecar(filePath), Nothing,
                             XmpSidecarService.ReadSidecar(sidecarPath))
            Dim foreign = If(HasReadCurrentForeignFiles(filePath, sidecarBefore), Pp3SidecarService.Read(filePath), Nothing)

            ' Hat inzwischen jemand eine der Dateien geschrieben, gilt das Gelesene nicht mehr.
            If File.GetLastWriteTimeUtc(filePath) <> before OrElse SidecarStamp(filePath) <> sidecarBefore Then Return
            ChangeRemovedMarks(filePath,
                Sub(removed)
                    ' Auch der Katalog kann sich geaendert haben, etwa durch ein Einlesen.
                    Dim fields = emptied And EmptiedMarks(filePath)
                    If readFile Then removed.Note(KeywordSource.ImageFile, fields, embedded)
                    If sidecar IsNot Nothing Then removed.Note(KeywordSource.Sidecar, fields, New FileMarks(sidecar.Rating, sidecar.ColorLabel, sidecar.PickState))
                    If foreign IsNot Nothing Then removed.Note(KeywordSource.Foreign, fields, New FileMarks(foreign.Rating, foreign.ColorLabel, foreign.PickState))
                End Sub)
            If File.GetLastWriteTimeUtc(filePath) <> before Then ForgetRemovedMarks(filePath, KeywordSource.ImageFile)
            ' Ein entferntes Etikett und eine entfernte Markierung koennen dort in einem fremden Feld
            ' weiterstehen, auch nach eigenem Schreiben. Ihr Vermerk bleibt; passt er nicht mehr, faellt er
            ' beim Einlesen.
            If SidecarStamp(filePath) <> sidecarBefore Then
                ForgetRemovedMarks(filePath, KeywordSource.Sidecar, CatalogField.All And Not (EmptiedMarks(filePath) And ForeignFieldMarks))
            End If
        End Sub

        ''' <summary>FerrumPix hat diese Angaben selbst in die Quelle geschrieben, oder unter dem Pfad liegt
        ''' eine andere Datei: was der Vermerk von ihr sagt, gilt nicht mehr.</summary>
        Friend Sub ForgetRemovedMarks(filePath As String, source As KeywordSource, Optional fields As CatalogField = CatalogField.All)
            Try
                ChangeRemovedMarks(filePath, Sub(removed) removed.Note(source, fields, Nothing))
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.ForgetRemovedMarks", ex)
            End Try
        End Sub

        ''' <summary>Die Angaben, die andere Programme in der Beistelldatei auch in eigenen Feldern
        ''' fuehren. Wir lesen diese ersatzweise und schreiben sie nie.</summary>
        Friend Const ForeignFieldMarks As CatalogField = CatalogField.ColorLabel Or CatalogField.PickState

        ''' <summary>Vor dem Schreiben der Beistelldatei gefragt: welche der <see cref="ForeignFieldMarks"/>,
        ''' die sie nennt, hat der Anwender entfernt? Eben (<paramref name="changed"/>), oder frueher, und
        ''' der Katalog hat ihren heutigen Stand gelesen oder der Vermerk nennt genau diesen Wert. Ein leerer
        ''' Wert neben einem nie gelesenen heisst das nicht.</summary>
        Friend Function RemovedFromSidecar(filePath As String, changed As CatalogField) As CatalogField
            Dim empty = If(String.IsNullOrEmpty(GetColorLabel(filePath)), CatalogField.ColorLabel, CatalogField.None) Or
                        If(GetPickState(filePath) = 0, CatalogField.PickState, CatalogField.None)
            Dim removed = empty And changed
            Dim earlier = empty And EmptiedMarks(filePath) And Not removed
            If earlier = CatalogField.None Then Return removed
            If HasReadCurrentXmpSidecar(filePath) Then Return removed Or earlier
            Dim sidecar = XmpSidecarService.ReadSidecar(XmpSidecarService.FindSidecar(filePath))
            If sidecar Is Nothing Then Return removed
            Dim named = New FileMarks(sidecar.Rating, sidecar.ColorLabel, sidecar.PickState)
            Return removed Or (earlier And GetRemovedMarks(filePath).Marks(KeywordSource.Sidecar).SameIn(named))
        End Function

        ''' <summary>FerrumPix hat diese Angaben in die Beistelldatei geschrieben: ihr Vermerk gilt nicht
        ''' mehr. AUSNAHME ein entferntes Etikett und eine entfernte Markierung: die eigenen Felder anderer
        ''' Programme fassen wir nicht an, und der Leser nimmt sie ersatzweise. Der Wert, der dort noch
        ''' steht, wird vermerkt, sonst kaeme er beim naechsten Einlesen zurueck. Ein anderer, spaeter
        ''' vergebener gilt wieder.</summary>
        ''' <param name="removedFields"><see cref="RemovedFromSidecar"/>, gefragt vor dem Schreiben.</param>
        Friend Sub NoteSidecarWritten(filePath As String, fields As CatalogField, removedFields As CatalogField)
            Try
                Dim remaining As FileMarks = Nothing
                If (removedFields And ForeignFieldMarks) <> 0 Then
                    Dim sidecar = XmpSidecarService.ReadSidecar(XmpSidecarService.FindSidecar(filePath))
                    remaining = FileMarks.Pick(removedFields And ForeignFieldMarks,
                                               New FileMarks(0, sidecar?.ColorLabel, sidecar?.PickState), Nothing)
                End If
                ChangeRemovedMarks(filePath, Sub(removed) removed.Note(KeywordSource.Sidecar, fields, remaining))
            Catch ex As Exception
                DiagnosticLogService.LogException("Library.NoteSidecarWritten", ex)
            End Try
        End Sub

        ''' <summary>Hat der Katalog den heutigen Stand der Dateien anderer Entwickler gelesen? Verglichen
        ''' wird nur ihr Teil des Stempels (<see cref="ComposeSidecarStamp"/>).</summary>
        Private Function HasReadCurrentForeignFiles(filePath As String, currentStamp As String) As Boolean
            If Not Pp3SidecarService.IsEnabled Then Return False
            Dim foreignPart = Function(stamp As String) String.Join("|", If(stamp, "").Split("|"c).Skip(2))
            Return FileTimeStamp.SameText(foreignPart(GetMetaForPaths({filePath}).Values.FirstOrDefault()?.ScannedSidecarModifiedAt),
                                          foreignPart(currentStamp))
        End Function

        ''' <summary>Die Angaben, die im Katalog leer sind und deren letzte Aenderung der Anwender selbst
        ''' vorgenommen hat (RatingChangedAt und die beiden anderen, nie von einer Uebernahme
        ''' gesetzt).</summary>
        Private Function EmptiedMarks(filePath As String) As CatalogField
            Dim emptied = CatalogField.None
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT IFNULL(Rating,0)=0 AND IFNULL(RatingChangedAt,'')<>''," &
                                      " IFNULL(ColorLabel,'')='' AND IFNULL(ColorLabelChangedAt,'')<>''," &
                                      " IFNULL(PickState,0)=0 AND IFNULL(PickStateChangedAt,'')<>''" &
                                      " FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        If Not reader.Read() Then Return emptied
                        If reader.GetInt32(0) <> 0 Then emptied = emptied Or CatalogField.Rating
                        If reader.GetInt32(1) <> 0 Then emptied = emptied Or CatalogField.ColorLabel
                        If reader.GetInt32(2) <> 0 Then emptied = emptied Or CatalogField.PickState
                    End Using
                End Using
            End Using
            Return emptied
        End Function

        ''' <summary>Welches Etikett in <paramref name="targetPath"/> (Bild- oder Beistelldatei) dem des
        ''' Katalogs weicht. Eben gesetzt oder entfernt (<paramref name="labelChanged"/>): jedes, gleich
        ''' welcher Text. Sonst bleibt ein Text ohne bekannte Farbe: er kann inzwischen von einem anderen
        ''' Programm stammen. Nur eine Farbe, die der Anwender selbst gesetzt hat, waehrend nichts
        ''' geschrieben wurde, ersetzt auch ihn, ausser die Datei ist juenger (<see cref="ForeignIsNewer"/>).</summary>
        ''' <param name="targetPath">Nothing: ihr Alter ist nicht bekannt, die eigene Farbe gilt.</param>
        Friend Function XmpLabelScopeOf(filePath As String, targetPath As String, labelChanged As Boolean) As XmpLabelScope
            If labelChanged Then Return XmpLabelScope.Any
            Dim label = ""
            Dim changedAt = ""
            Using conn = New SqliteConnection(_connectionString)
                conn.Open()
                Using cmd = conn.CreateCommand()
                    cmd.CommandText = "SELECT IFNULL(ColorLabel,''), IFNULL(ColorLabelChangedAt,'') FROM ImageMeta WHERE FilePath=$p"
                    cmd.Parameters.AddWithValue("$p", PathKey(filePath))
                    Using reader = cmd.ExecuteReader()
                        If reader.Read() Then
                            label = reader.GetString(0)
                            changedAt = reader.GetString(1)
                        End If
                    End Using
                End Using
            End Using
            If changedAt.Length = 0 Then Return XmpLabelScope.None
            If label.Length = 0 Then Return XmpLabelScope.KnownColor
            If Not String.IsNullOrEmpty(targetPath) AndAlso File.Exists(targetPath) AndAlso
               ForeignIsNewer(File.GetLastWriteTimeUtc(targetPath), changedAt, False) Then Return XmpLabelScope.KnownColor
            Return XmpLabelScope.Any
        End Function

        ''' <summary>Welche der drei Angaben hat der Anwender bewusst weggenommen, waehrend die Bilddatei
        ''' sie noch traegt (<paramref name="embedded"/>)? Fuer die Ausgabe in eine neue Datei.
        '''
        ''' EIN LEERER WERT ALLEIN SAGT DAS NICHT: er heisst oft nur "noch nicht eingelesen". Es zaehlt,
        ''' was vermerkt ist, und alles, wenn der Katalog den heutigen Stand der Datei gelesen hat:
        ''' ein Wert darin, den er noch nicht kennt, haette den leeren beim Einlesen gefuellt.
        ''' Im Zweifel None, und der Wert der Datei gilt.</summary>
        Friend Function GetDeliberatelyRemovedMarks(filePath As String, embedded As FileMarks) As CatalogField
            If String.IsNullOrWhiteSpace(filePath) OrElse IsServerPseudoPath(filePath) Then Return CatalogField.None
            Dim removed = EmptiedMarks(filePath)
            If removed = CatalogField.None Then Return removed
            Return removed And embedded.SameIn(If(HasReadCurrentFile(filePath), embedded, GetRemovedMarks(filePath).Marks(KeywordSource.ImageFile)))
        End Function

    End Class

End Namespace
