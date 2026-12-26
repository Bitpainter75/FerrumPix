Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>
    ''' Was die Arbeitsflaeche des Panoramas von einem Lauf zum naechsten behaelt: je Aufnahme die kleine Fassung
    ''' fuer Lage, Helligkeit und Naht (<see cref="PanoramaFrame"/>), gerechnet aus dem VOLLEN Bild, dazu eine
    ''' verkleinerte Kopie, aus der die Vorschau mischt, und die zuletzt gefundene Lage. Der volle Lauf nach der
    ''' Vorschau liest jede Aufnahme so nur noch einmal, zum Mischen, und seine Datei ist bitgleich zu einem Lauf ohne
    ''' Vorschau: es sind dieselben Zahlen, nur frueher gerechnet.
    '''
    ''' <para>NIE VERALTET: eine Aufnahme gilt, solange ihre Datei Groesse und Zeit behaelt und die Einstellungen, die
    ''' ihr Entwickeln aendern, dieselben sind (<see cref="IsCurrent"/>); geprueft zu Beginn jedes Laufs. Die Lage
    ''' haengt an genau diesen Fassungen in genau dieser Reihenfolge und an den Vorgaben der Ausrichtung
    ''' (<see cref="SolutionFor"/>), faellt also mit jeder anderen Auswahl, Reihenfolge oder neu gelesenen Aufnahme.
    ''' Das Rezept einer Aufnahme geht in beides nicht ein und wird in jedem Lauf frisch gelesen.</para>
    '''
    ''' <para>SPEICHER: ein Lauf haelt die kleinen Fassungen ohnehin bis zum Ende, die Kopien ebenso. Zwischen den
    ''' Laeufen bleiben sie nur, wenn danach noch reichlich Platz ist (<see cref="HasRoomToKeep"/>). Sonst bleiben nur
    ''' die Kopien, und die naechste Vorschau bestimmt ihre Lage selbst aus ihnen (<see cref="CanPrepare"/>).</para>
    '''
    ''' Gehoert einer Reihe der Arbeitsflaeche und einem Lauf zugleich; die Sperre schuetzt nur gegen das Verwerfen
    ''' vom Faden der Oberflaeche aus.
    ''' </summary>
    Public NotInheritable Class PanoramaPreparedSeries

        ''' <summary>So viele Aufnahmen muessen sich nach dem Behalten noch lesen lassen.</summary>
        Private Const RoomInReads As Double = 2.0

        Private NotInheritable Class Shot
            Public Stamp As FileStamp
            Public Settings As String
            Public Frame As PanoramaFrame
            Public Metadata As PanoramaFrameMetadata
            Public Small As LinearDngImage
            Public Reduction As Integer
            ''' <summary>Masse der vollen Aufnahme; sie bleiben auch, wenn nur die Kopie behalten wird.</summary>
            Public FullWidth As Integer
            Public FullHeight As Integer
        End Class

        Private ReadOnly _read As Func(Of String, LinearDngImage)
        Private ReadOnly _lock As New Object()
        Private ReadOnly _shots As New Dictionary(Of String, Shot)(StringComparer.Ordinal)
        Private _solution As PanoramaSolution

        ''' <param name="read">Ersetzt <see cref="PanoramaFrame.LoadImage"/>.</param>
        Public Sub New(Optional read As Func(Of String, LinearDngImage) = Nothing)
            _read = If(read, AddressOf PanoramaFrame.LoadImage)
        End Sub

        ''' <summary>Verwirft alles.</summary>
        Public Sub Clear()
            SyncLock _lock
                _shots.Clear()
                _solution = Nothing
            End SyncLock
        End Sub

        ''' <summary>Der Beginn eines Laufs: Aufnahmen, die nicht mehr so sind wie beim Lesen, fallen weg.</summary>
        Friend Sub DropOutdated()
            Dim known As List(Of KeyValuePair(Of String, Shot))
            SyncLock _lock
                known = _shots.ToList()
            End SyncLock
            Dim settings = ReadSettings()
            Dim outdated = known.Where(Function(entry) Not IsCurrent(entry.Key, entry.Value, settings)).ToList()
            SyncLock _lock
                For Each entry In outdated
                    _shots.Remove(entry.Key)
                Next
                If outdated.Count > 0 Then _solution = Nothing
            End SyncLock
        End Sub

        Private Shared Function IsCurrent(path As String, shot As Shot, settings As String) As Boolean
            Return shot.Stamp IsNot Nothing AndAlso shot.Settings = settings AndAlso shot.Stamp.SameAs(StampOf(path))
        End Function

        ''' <summary>Groesse und Zeit der Datei; bei einem Verweis die seines Ziels, denn der Verweis selbst behaelt
        ''' seine Zeit, wenn das Ziel sich aendert.</summary>
        Private Shared Function StampOf(path As String) As FileStamp
            Try
                Dim target = File.ResolveLinkTarget(path, returnFinalTarget:=True)
                Return FileStamp.Read(If(target Is Nothing, path, target.FullName))
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Einstellungen, von denen die Bildpunkte einer RAW im Kameraraum abhaengen: das Verfahren
        ''' beim Entwickeln des Farbmusters.</summary>
        Private Shared Function ReadSettings() As String
            Dim settings = AppSettingsService.Load()
            Return settings.RawDemosaicAlgorithm & "|" & settings.RawXTransPasses
        End Function

        ''' <summary>Laesst sich die Lage aus dem vollen Bild bestimmen, ohne fuer die Vorschau etwas noch einmal zu
        ''' lesen? False, wenn von einer Aufnahme nur die Kopie blieb.</summary>
        Friend Function CanPrepare(paths As IReadOnlyList(Of String)) As Boolean
            SyncLock _lock
                Return Not paths.Any(Function(p) _shots.ContainsKey(p) AndAlso _shots(p).Frame Is Nothing)
            End SyncLock
        End Function

        ''' <summary>Haben die behaltenen Aufnahmen gleiche Masse, hoch und quer gemischt erlaubt? Den Kopien sieht man
        ''' einen Unterschied von wenigen Punkten nicht mehr an, der volle Lauf lehnt ihn aber ab.</summary>
        Friend Function HaveSameFullSize(paths As IReadOnlyList(Of String)) As Boolean
            SyncLock _lock
                Return paths.Where(Function(p) _shots.ContainsKey(p)).Select(Function(p) _shots(p)).
                    Select(Function(s) (Math.Max(s.FullWidth, s.FullHeight), Math.Min(s.FullWidth, s.FullHeight))).Distinct().Count() <= 1
            End SyncLock
        End Function

        ''' <summary>Die behaltene kleine Fassung einer Aufnahme mit ihren Angaben zur Brennweite; Nothing ohne.</summary>
        Friend Function Find(path As String) As (Frame As PanoramaFrame, Metadata As PanoramaFrameMetadata)
            SyncLock _lock
                Dim shot As Shot = Nothing
                If Not _shots.TryGetValue(path, shot) Then Return Nothing
                Return (shot.Frame, shot.Metadata)
            End SyncLock
        End Function

        ''' <summary>Liest eine Aufnahme voll, rechnet ihre kleine Fassung und die Kopie und behaelt sie. Frame ist
        ''' Nothing, wenn sie sich nicht lesen laesst.</summary>
        Friend Function Read(path As String, parallel As ParallelOptions) As (Frame As PanoramaFrame, Metadata As PanoramaFrameMetadata)
            ' Der Stand vor dem Lesen: aendert sich die Datei dabei, gilt das Gelesene beim naechsten Lauf nicht.
            Dim result As New Shot With {.Stamp = StampOf(path), .Settings = ReadSettings()}
            Dim image = _read(path)
            result.Frame = PanoramaFrame.FromImage(image, parallel)
            If result.Frame Is Nothing Then Return Nothing
            result.Frame.Path = path
            result.Reduction = result.Frame.Factor
            result.FullWidth = result.Frame.Width
            result.FullHeight = result.Frame.Height
            result.Small = MergePreviewFrames.Downscale(image, result.Reduction)
            result.Metadata = PanoramaFrameMetadata.Read(path)
            Dim answer = (result.Frame, result.Metadata)
            If Not HasRoomToKeep(result.Frame) Then
                result.Frame = Nothing
                result.Metadata = Nothing
            End If
            SyncLock _lock
                _shots(path) = result
            End SyncLock
            Return answer
        End Function

        ''' <summary>False auch, wenn der freie Speicher unbekannt ist.</summary>
        Private Shared Function HasRoomToKeep(frame As PanoramaFrame) As Boolean
            Return AvailableMemoryService.AvailableBytes() >= RoomInReads * PanoramaMemory.ReadBytes * frame.Width * frame.Height
        End Function

        ''' <summary>Die verkleinerte Aufnahme fuer die Vorschau, eine eigene Kopie, denn der Rechenkern verbraucht die
        ''' Punkte; liest sie, wenn sie fehlt. Nothing, wenn das nicht geht.</summary>
        Friend Function SmallCopy(path As String) As LinearDngImage
            Dim small = SmallOf(path)
            If small Is Nothing AndAlso Read(path, Nothing).Frame IsNot Nothing Then small = SmallOf(path)
            Return MergePreviewFrames.Copy(small)
        End Function

        Private Function SmallOf(path As String) As LinearDngImage
            SyncLock _lock
                Dim shot As Shot = Nothing
                Return If(_shots.TryGetValue(path, shot), shot.Small, Nothing)
            End SyncLock
        End Function

        ''' <summary>So viele volle Punkte ist einer der verkleinerten Kopie breit; 1 ohne sie.</summary>
        Friend Function ReductionOf(path As String) As Integer
            SyncLock _lock
                Dim shot As Shot = Nothing
                Return If(_shots.TryGetValue(path, shot), shot.Reduction, 1)
            End SyncLock
        End Function

        ''' <summary>Die behaltene Lage, wenn sie aus genau diesen kleinen Fassungen in dieser Reihenfolge und mit
        ''' denselben Vorgaben stammt; sonst Nothing. Projektion und Hoechstgroesse wirken erst danach
        ''' (<see cref="PanoramaSolution.ToAlignment"/>).</summary>
        Friend Function SolutionFor(frames As IReadOnlyList(Of PanoramaFrame), options As PanoramaOptions) As PanoramaSolution
            Dim kept As PanoramaSolution
            SyncLock _lock
                kept = _solution
            End SyncLock
            If kept Is Nothing OrElse kept.EstimatedDistortion <> options.EstimateDistortion OrElse kept.Frames.Count <> frames.Count Then Return Nothing
            For i = 0 To frames.Count - 1
                If kept.Frames(i) IsNot frames(i) Then Return Nothing
            Next
            Return kept
        End Function

        ''' <summary>Behaelt eine gefundene Lage, wenn auch alle ihre Aufnahmen behalten sind; eine gescheiterte nie.</summary>
        Friend Sub Keep(solution As PanoramaSolution)
            SyncLock _lock
                Dim isKept = Function(frame As PanoramaFrame) As Boolean
                                 Dim shot As Shot = Nothing
                                 Return _shots.TryGetValue(frame.Path, shot) AndAlso shot.Frame Is frame
                             End Function
                _solution = If(solution.Success AndAlso solution.Frames.All(isKept), solution, Nothing)
            End SyncLock
        End Sub
    End Class

End Namespace
