Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors

Namespace Services

    ' Entrauschen auf dem Mosaik (RawDenoiseMethod.Mosaic und .MosaicXTrans), mit eigenen, selbst
    ' trainierten Netzen von je 5 MB: eines fuer Bayer-Sensoren, eines fuer Fujis X-Trans-Sensoren.
    '
    ' WO ES RECHNET: zwischen LibRaws Auspacken und Entwickeln, also VOR dem Demosaic. Dort ist das
    ' Rauschen noch unabhaengig von Stelle zu Stelle; das Demosaic verteilt es danach auf die Nachbarn.
    ' Zurueck kommt je Sensorstelle ihr entrauschter Rohwert, und LibRaw entwickelt ihn wie immer
    ' (RawDecodeServiceMosaicDenoise.vb).
    '
    ' VERTRAG DES NETZES: Eingang [1, 4, h, w] (Rot, Gruen neben Rot, Gruen unter Rot, Blau), jede Kachel
    ' beginnt auf einer roten Stelle; Werte normiert, unten bei 0 geklemmt und je Farbe stabilisiert
    ' (MosaicNoiseModel). Ausgang [1, 3, 2h, 2w] in derselben Skala; genommen wird je Stelle ihr Kanal.
    '
    ' VERTRAG DES X-TRANS-NETZES: Eingang [1, 1, h, w], das Mosaik selbst, h und w Vielfache von 48; jede
    ' Kachel beginnt auf der Lage, in der das Muster SensorMosaic.CanonicalXTrans ist, das Netz sieht
    ' also immer dasselbe Muster. Ueber den Bildrand hinaus wird an Zeilen und Spalten gespiegelt, an
    ' denen das Muster selbst spiegelgleich ist (MirrorXTrans). Normierung, Stabilisierung, Kacheln,
    ' Pruefung und Lichterschutz wie beim Bayer-Netz; Ausgang [1, 3, h, w].
    '
    ' Die Rechnung ist die des Messprogramms fuer Netze auf dem Mosaik im Build-Repo (Fassung
    ' "eigen+ct" und "eigenx"), bis auf den Lichterschutz (MosaicProcessing); die Pruefungen
    ' "Mosaik-Entrauschen" und "FerrumDenoise X-Trans" halten beide zusammen. Was je Netzfassung anders
    ' sein kann, steht in MosaicProcessing. Wer hier eine Zahl aendert, aendert das Aussehen gespeicherter
    ' Bearbeitungen: das braucht eine neue Netzfassung.

    Partial Public NotInheritable Class DenoiseModelService

        ''' <summary>Der Schluessel des Netzes auf dem Bayer-Mosaik im Register (AiModelService.KnownEntries).</summary>
        Public Const MosaicModelFile As String = "raw-denoise-bayer"
        ''' <summary>Der Schluessel des Netzes auf dem X-Trans-Mosaik im Register.</summary>
        Public Const MosaicXTransModelFile As String = "raw-denoise-xtrans"

        ''' <summary>Liegt das Modell dieses Verfahrens vor? Auf das andere wird nie ausgewichen: das Bild
        ''' saehe anders aus als gespeichert, ohne dass es jemand sagt.</summary>
        Public Shared Function AvailableFor(method As RawDenoiseMethod) As Boolean
            Return AiModelService.RuntimeAvailable AndAlso
                   Not String.IsNullOrEmpty(AiModelService.BestFile(method.ModelKey))
        End Function

        ''' <summary>Welche Dateien dieses Verfahren braucht. Das Netz auf dem Mosaik steht fuer sich; die
        ''' beiden der Gruppe "Entrauschen" (TreeNet und das Modell fuer fertige Bilder) kommen wie bisher
        ''' zusammen.</summary>
        Public Shared Function RequiredModelsFor(method As RawDenoiseMethod) As String()
            If method.IsTreeNet Then Return New String() {ModelFile, ImageModelFile}
            Return New String() {method.ModelKey}
        End Function

        ''' <summary>Welche Dateien ein Stapel ueber diese Bilder braucht, nach Einstellung, Datei und der
        ''' Fassung ihres gespeicherten Rezepts (StoredDevelopmentVersion, zaehlt nur bei CHDK-DNGs). Liest
        ''' je RAW einmal den Kopf, gehoert also in den Hintergrund. Ein Bild vom Server liegt noch nicht
        ''' auf der Platte; bei einer RAW zaehlt dann beides, was sie brauchen koennte, bei einer RAF
        ''' auch das Netz fuer X-Trans.</summary>
        Public Shared Function RequiredModelsForFiles(paths As IEnumerable(Of String)) As String()
            Dim keys As New HashSet(Of String)(StringComparer.Ordinal)
            For Each path In paths
                If String.IsNullOrWhiteSpace(path) Then Continue For
                Dim version = StoredDevelopmentVersion(path)
                If UsesRawStageForDevelopment(path, version) Then
                    keys.UnionWith(RequiredModelsFor(ImageAdjustments.ModelDenoiseMethodForDevelopment(path, version)))
                Else
                    keys.UnionWith(RequiredModelsFor(RawDenoiseMethod.TreeNet))
                    If RawPreviewService.IsCameraRaw(path) AndAlso Not IO.File.Exists(path) AndAlso
                       String.Equals(AppSettingsService.Load().PreferredRawDenoise, RawDenoiseMethod.MosaicName, StringComparison.OrdinalIgnoreCase) Then
                        keys.UnionWith(RequiredModelsFor(RawDenoiseMethod.Mosaic))
                        If String.Equals(IO.Path.GetExtension(path), ".raf", StringComparison.OrdinalIgnoreCase) Then
                            keys.UnionWith(RequiredModelsFor(RawDenoiseMethod.MosaicXTrans))
                        End If
                    End If
                End If
            Next
            Return keys.ToArray()
        End Function

        Private Shared ReadOnly _mosaicSupportLock As New Object()
        Private Shared _mosaicSupportPath As String = ""
        Private Shared _mosaicSupportWriteTime As DateTime
        Private Shared _mosaicSupportResult As RawDenoiseMethod

        ''' <summary>Kann das Netz auf dem Bayer-Mosaik diese Datei entrauschen? Nur gewoehnliche
        ''' Bayer-Sensoren (RawDecodeService.HasPlainBayerMosaic).</summary>
        Public Shared Function SupportsMosaic(path As String) As Boolean
            Return MosaicMethodFor(path) = RawDenoiseMethod.Mosaic
        End Function

        ''' <summary>Rechnet das Netz dieses Verfahrens auf dieser Datei? Fuer TreeNet jede Datei der
        ''' RAW-Stufe, fuer die Netze auf dem Mosaik nur der Sensor, fuer den sie gelernt haben.</summary>
        Public Shared Function MosaicNetworkFits(path As String, method As RawDenoiseMethod) As Boolean
            If Not method.IsMosaic Then Return SupportsFile(path)
            Return String.Equals(MosaicMethodFor(path).Name, method.Name, StringComparison.Ordinal)
        End Function

        ''' <summary>Welches Netz auf dem Mosaik diese Datei ohne Rezept entrauschen kann (aktuelle Fassung
        ''' der Entwicklung); siehe <see cref="MosaicMethodForDevelopment"/>. Der Name bleibt fuer Pruefstand
        ''' und Messprogramme.</summary>
        Public Shared Function MosaicMethodFor(path As String) As RawDenoiseMethod
            Return MosaicMethodForDevelopment(path, ImageAdjustments.CurrentChdkDevelopmentVersion)
        End Function

        ''' <summary>Welches Netz auf dem Mosaik diese Datei in dieser Fassung der Entwicklung
        ''' (ImageAdjustments.ChdkDevelopmentVersion des Rezepts) entrauschen kann, oder TreeNet, wenn
        ''' keines: gewoehnliche Bayer-Sensoren (RawDecodeService.HasPlainBayerMosaic) und Fujis
        ''' X-Trans-Sensoren mit dem bekannten Muster (RawDecodeService.HasXTransMosaic). Sensoren ohne
        ''' oder mit anderem Muster und fertige Bilder bleiben bei ihrem bisherigen Weg; eine CHDK-DNG
        ''' in der Fassung 0 ist ein fertiges Bild (SupportsFileForDevelopment). Gemerkt wird die
        ''' Antwort der letzten Datei, die die RAW-Stufe nimmt; sie haengt dann nicht mehr an der
        ''' Fassung.</summary>
        Public Shared Function MosaicMethodForDevelopment(path As String, chdkVersion As Integer) As RawDenoiseMethod
            If Not SupportsFileForDevelopment(path, chdkVersion) Then Return RawDenoiseMethod.TreeNet
            Dim writeTime As DateTime
            Try
                writeTime = IO.File.GetLastWriteTimeUtc(path)
            Catch
                Return RawDenoiseMethod.TreeNet
            End Try
            SyncLock _mosaicSupportLock
                If String.Equals(_mosaicSupportPath, path, StringComparison.Ordinal) AndAlso _mosaicSupportWriteTime = writeTime Then
                    Return _mosaicSupportResult
                End If
            End SyncLock
            Dim result = RawDenoiseMethod.TreeNet
            If RawDecodeService.HasPlainBayerMosaic(path) Then
                result = RawDenoiseMethod.Mosaic
            ElseIf RawDecodeService.HasXTransMosaic(path) Then
                result = RawDenoiseMethod.MosaicXTrans
            End If
            SyncLock _mosaicSupportLock
                _mosaicSupportPath = path
                _mosaicSupportWriteTime = writeTime
                _mosaicSupportResult = result
            End SyncLock
            Return result
        End Function

        ' ── Die Kacheln ──────────────────────────────────────────────────────────────────────

        ''' <summary>Rand jeder Kachel in Sensorstellen: wird gerechnet und verworfen. Das Netz sieht
        ''' weiter als 32 Punkte, deshalb kein weicher Uebergang wie bei TreeNet, sondern genug Rand;
        ''' so zeigen harte Kerne keine Naht.</summary>
        Private Const MosaicMargin As Integer = 96
        ''' <summary>Der behaltene Kern einer Kachel; mit Rand 672 Stellen.</summary>
        Private Const MosaicCore As Integer = 480
        ''' <summary>Der Kern fuer Karten mit wenig eigenem Speicher; mit Rand 448 Stellen.</summary>
        Private Const SmallMosaicCore As Integer = 256
        ''' <summary>Dasselbe fuer X-Trans: die Kachel muss ein Vielfaches von 48 sein und der Kern eines
        ''' von sechs, mit Rand also 432 Stellen.</summary>
        Private Const SmallXTransCore As Integer = 240

        ''' <summary>Der Lichterschutz (MosaicRun.Store): darunter gilt ganz das Netz, darueber ganz das
        ''' Original, in Teilen des Weisspunkts.</summary>
        Private Const ShoulderStart As Single = 0.72F
        Private Const ShoulderEnd As Single = 0.98F

        ''' <summary>So viele unbrauchbare Kacheln der Karte, dann rechnet der Prozessor den Rest des
        ''' Bildes. WebGPU meldet fehlenden Grafikspeicher nicht immer als Fehler, sondern liefert
        ''' stumm Unsinn; bleibt der Speicher knapp, waere jede Kachel doppelt gerechnet.</summary>
        Private Const MosaicCardRejectLimit As Integer = 2

        ''' <summary>So viele Kacheln sind auf der Karte zugleich in Arbeit: eine rechnet, eine wird eingesetzt oder
        ''' eingelesen, eine liegt bereit.</summary>
        Private Const MosaicTilesInWork As Integer = 3

        ''' <summary>Fuer den Pruefstand: verfaelscht das Ergebnis einer Kachel der KARTE, bevor es
        ''' geprueft wird.</summary>
        Friend Shared MosaicCardOutputForTest As Action(Of Single())

        ''' <summary>Was das Netz aus einem Mosaik gemacht hat.</summary>
        Friend NotInheritable Class MosaicDenoiseResult
            ''' <summary>Die entrauschten Rohwerte im Aufbau von SensorMosaic.Samples.</summary>
            Public Samples As UShort()
            Public Noise As MosaicNoiseModel
            Public Tiles As Integer
            ''' <summary>Kacheln, die der Prozessor nachgerechnet hat, weil die Karte Unsinn lieferte.</summary>
            Public RecomputedTiles As Integer
            ''' <summary>Kacheln, die auch der Prozessor nicht brauchbar lieferte; dort steht das
            ''' Original.</summary>
            Public KeptTiles As Integer
            Public DeviceLabel As String = ""
        End Class

        ''' <summary>Das Mosaik durch das Netz. Nothing bei Abbruch oder Fehlschlag. Fortschritt und
        ''' Abbruch je Kachel.</summary>
        Friend Shared Function DenoiseMosaic(mosaic As SensorMosaic, processing As MosaicProcessing,
                                             cancel As Threading.CancellationToken) As MosaicDenoiseResult
            If mosaic Is Nothing Then Return Nothing
            Dim modelKey = If(mosaic.IsXTrans, MosaicXTransModelFile, MosaicModelFile)
            Dim sessionFound = False
            Dim result = AiModelService.RunInCardMemory(modelKey, Function(deviceKey) MosaicEdgesForCard(deviceKey, mosaic.IsXTrans),
                Function(loaded)
                    sessionFound = True
                    Return DenoiseMosaicOn(loaded, modelKey, mosaic, processing, cancel)
                End Function)
            If Not sessionFound Then
                DiagnosticLogService.LogAlways("Entrauschen",
                    $"Modell {modelKey} steht nicht bereit - keine Sitzung. Fehlt die Datei, oder hat die Karte sie abgelehnt?")
            End If
            Return result
        End Function

        ''' <summary>Die Kante des Eingangs zu einem Kern: beim Bayer-Netz sind es vier Ebenen in halber
        ''' Aufloesung.</summary>
        Private Shared Function MosaicInputEdge(core As Integer, isXTrans As Boolean) As Integer
            Dim side = core + 2 * MosaicMargin
            Return If(isXTrans, side, side \ 2)
        End Function

        ''' <summary>Die Kacheln, unter denen der freie Speicher der Karte entscheidet
        ''' (<see cref="AiModelService.RunInCardMemory"/>), als Kante des Eingangs, die groesste zuerst.</summary>
        Private Shared Function MosaicEdgesForCard(deviceKey As String, isXTrans As Boolean) As Integer()
            Dim small = MosaicInputEdge(If(isXTrans, SmallXTransCore, SmallMosaicCore), isXTrans)
            Dim memory = 0
            If IsSmallCardForMosaic(deviceKey, memory) Then Return New Integer() {small}
            Return New Integer() {MosaicInputEdge(MosaicCore, isXTrans), small}
        End Function

        ''' <summary>Derselbe Auftrag auf einer bestimmten Sitzung.</summary>
        Private Shared Function DenoiseMosaicOn(loaded As AiModelService.SessionHandle, modelKey As String,
                                                mosaic As SensorMosaic, processing As MosaicProcessing,
                                                cancel As Threading.CancellationToken) As MosaicDenoiseResult
            Dim inputName = loaded.Session.InputMetadata.Keys.First()
            Dim inputShape = loaded.Session.InputMetadata(inputName).Dimensions
            If loaded.Session.InputMetadata.Count <> 1 OrElse inputShape.Length <> 4 OrElse inputShape(1) <> If(mosaic.IsXTrans, 1, 4) Then
                DiagnosticLogService.LogAlways("Entrauschen", "Netz auf dem Mosaik mit unerwartetem Eingang - nicht das erwartete Modell")
                Return Nothing
            End If

            Dim memory = 0
            Dim small = IsSmallCardForMosaic(loaded.Accelerator, memory)
            Dim shortOfMemory = Not small AndAlso loaded.TileEdge > 0 AndAlso
                                loaded.TileEdge < MosaicInputEdge(MosaicCore, mosaic.IsXTrans)
            Dim result As New MosaicDenoiseResult With {
                .DeviceLabel = GpuAccelerationService.DeviceLabelFor(loaded.Accelerator),
                .Noise = processing.EstimateNoise(mosaic)}
            Dim run As New MosaicRun With {
                .Mosaic = mosaic,
                .Core = If(small OrElse shortOfMemory, If(mosaic.IsXTrans, SmallXTransCore, SmallMosaicCore), MosaicCore),
                .InputName = inputName,
                .Session = loaded.Session,
                .OnCard = loaded.OnGpu,
                .Stabilizers = Enumerable.Range(0, 3).Select(Function(c) New NoiseStabilizer(result.Noise.A(c), result.Noise.B(c))).ToArray(),
                .Output = New UShort(mosaic.Samples.Length - 1) {}}
            If small Then DiagnosticLogService.LogAlways("Entrauschen", $"Karte hat {memory} MiB, Kachel auf {run.Side} verkleinert")
            DiagnosticLogService.LogAlways("Entrauschen",
                $"Start: {modelKey}, Mosaik {mosaic.Width}x{mosaic.Height}, Kachel {run.Side}, {result.Noise}, auf {result.DeviceLabel}")

            ' Die erste Kachel beginnt auf Rot (X-Trans: auf der Lage des kanonischen Musters); liegt das
            ' nicht in der ersten Zeile oder Spalte, eine Periode davor, damit der Rand des Bildes nicht fehlt.
            Dim period = If(mosaic.IsXTrans, 6, 2)
            Dim tops = TileOrigins(If(mosaic.IsXTrans, mosaic.PatternRow, mosaic.RedRow), period, mosaic.Height, run.Core)
            Dim lefts = TileOrigins(If(mosaic.IsXTrans, mosaic.PatternColumn, mosaic.RedColumn), period, mosaic.Width, run.Core)
            Dim origins = tops.SelectMany(Function(t) lefts.Select(Function(l) (Top:=t, Left:=l))).ToList()
            result.Tiles = origins.Count
            Dim rejectedOnCard = 0
            Dim processor As InferenceSession = Nothing
            ' Rechnet die Karte, liest der Prozessor nebenher die naechsten Kacheln ein und setzt die fertige ein; das
            ' Netz selbst nimmt sie einzeln und der Reihe nach, und geprueft wird jede, bevor die naechste beginnt.
            ' Rechnet der Prozessor, gehoert er dem Netz: dann eine Kachel nach der anderen.
            Dim tiles = Enumerable.Range(0, If(run.OnCard, Math.Min(MosaicTilesInWork, origins.Count), 1)).Select(Function(i) New MosaicTile(run)).ToArray()
            Dim filled(origins.Count + tiles.Length - 1) As Task
            Try
                For i = 0 To tiles.Length - 1
                    Dim index = i
                    filled(index) = Task.Run(Sub() tiles(index).Fill(origins(index).Top, origins(index).Left))
                Next
                For i = 0 To origins.Count - 1
                    Dim index = i, tile = tiles(index Mod tiles.Length), origin = origins(index)
                    If cancel.IsCancellationRequested Then
                        DiagnosticLogService.LogAlways("Entrauschen", $"abgebrochen nach {index} von {result.Tiles} Kacheln")
                        Return Nothing
                    End If
                    filled(index).GetAwaiter().GetResult()
                    Dim problem As String = Nothing
                    If Not run.OnCard OrElse rejectedOnCard < MosaicCardRejectLimit Then
                        problem = tile.Compute(run.Session, If(run.OnCard, MosaicCardOutputForTest, Nothing))
                        If problem IsNot Nothing Then
                            DiagnosticLogService.LogAlways("Entrauschen",
                                $"Kachel {origin.Left},{origin.Top} auf {result.DeviceLabel} unbrauchbar: {problem}")
                        End If
                    End If
                    If run.OnCard AndAlso (problem IsNot Nothing OrElse rejectedOnCard >= MosaicCardRejectLimit) Then
                        If problem IsNot Nothing Then
                            rejectedOnCard += 1
                            If rejectedOnCard = MosaicCardRejectLimit Then
                                DiagnosticLogService.LogAlways("Entrauschen",
                                    "die Karte liefert Unsinn, vermutlich fehlt Grafikspeicher - der Prozessor rechnet weiter")
                            End If
                        End If
                        If processor Is Nothing Then processor = AiModelService.NewProcessorSession(AiModelService.BestFile(modelKey))
                        problem = tile.Compute(processor, Nothing)
                        If problem Is Nothing Then
                            result.RecomputedTiles += 1
                        Else
                            DiagnosticLogService.LogAlways("Entrauschen", $"Kachel {origin.Left},{origin.Top} auf dem Prozessor unbrauchbar: {problem}")
                        End If
                    End If
                    Dim keepOriginal = problem IsNot Nothing
                    If keepOriginal Then result.KeptTiles += 1
                    ' Dieselben Puffer nehmen danach die uebernaechste Kachel auf.
                    Dim following = index + tiles.Length
                    filled(following) = Task.Run(
                        Sub()
                            tile.Store(origin.Top, origin.Left, keepOriginal)
                            If following < origins.Count Then tile.Fill(origins(following).Top, origins(following).Left)
                        End Sub)
                    Progress?.Invoke(index + 1, result.Tiles)
                Next
                For i = origins.Count To filled.Length - 1
                    filled(i).GetAwaiter().GetResult()
                Next
            Catch ex As GpuMemoryShortException
                ' Der Karte fehlte Speicher: derselbe Auftrag noch einmal, von dort aus, wo er begann
                ' (AiModelService.RunInCardMemory).
                Throw
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Entrauschen", ex.Message)
                WaitForTiles(filled)
                ' Auf der Karte gescheitert oder nicht zurueckgekommen: von vorn auf dem Prozessor.
                If Not AiModelService.NoteRunFailureForRetry(modelKey, loaded.Accelerator, ex, cancel) Then Return Nothing
                Return DenoiseMosaic(mosaic, processing, cancel)
            Finally
                WaitForTiles(filled)
                processor?.Dispose()
            End Try
            If result.KeptTiles = result.Tiles Then
                DiagnosticLogService.LogAlways("Entrauschen", "keine Kachel brauchbar - Lauf faellt aus")
                Return Nothing
            End If
            result.Samples = run.Output
            Return result
        End Function

        ''' <summary>Wartet nach Abbruch oder Fehler ab, was an Kacheln noch laeuft: nichts rechnet weiter, wenn der
        ''' Auftrag kleiner oder auf dem Prozessor neu beginnt. Ihre Fehler sind dann schon gemeldet oder ohne Belang.</summary>
        Private Shared Sub WaitForTiles(running As IEnumerable(Of Task))
            For Each task In running
                If task IsNot Nothing Then Threading.Tasks.Task.WaitAny(task)
            Next
        End Sub

        ''' <summary>Die Anfaenge der Kerne in einer Achse, alle auf der Phase von
        ''' <paramref name="phase"/> im Muster der Kante <paramref name="period"/>.</summary>
        Private Shared Function TileOrigins(phase As Integer, period As Integer, length As Integer, core As Integer) As List(Of Integer)
            Dim origins As New List(Of Integer)
            Dim position = If(phase = 0, 0, phase - period)
            While position < length
                origins.Add(position)
                position += core
            End While
            Return origins
        End Function

        ''' <summary>Was alle Kacheln eines Laufs teilen.</summary>
        Private NotInheritable Class MosaicRun
            Public Mosaic As SensorMosaic
            Public Core As Integer
            Public InputName As String
            Public Session As InferenceSession
            Public OnCard As Boolean
            Public Stabilizers As NoiseStabilizer()
            Public Output As UShort()

            Public ReadOnly Property Side As Integer
                Get
                    Return Core + 2 * MosaicMargin
                End Get
            End Property
        End Class

        ''' <summary>Die Puffer einer Kachel in Arbeit. Zwei Kacheln duerfen auf zwei Faeden zugleich stehen: sie lesen
        ''' dasselbe Mosaik und schreiben verschiedene Stellen des Ausgangs.</summary>
        Private NotInheritable Class MosaicTile
            Private ReadOnly Mosaic As SensorMosaic
            Private ReadOnly Core As Integer
            Private ReadOnly Side As Integer
            Private ReadOnly InputName As String
            Private ReadOnly Stabilizers As NoiseStabilizer()
            Private ReadOnly Output As UShort()
            ''' Die stabilisierte Kachel je Stelle (fuer die Pruefung) und in vier Ebenen (fuers Netz).
            Private _tile As Single()
            Private _planes As Single()
            Private _values As Single()

            Public Sub New(run As MosaicRun)
                Mosaic = run.Mosaic
                Core = run.Core
                Side = run.Side
                InputName = run.InputName
                Stabilizers = run.Stabilizers
                Output = run.Output
            End Sub

            ''' <summary>Farbe einer Stelle IN der Kachel: jede beginnt auf Rot, bei X-Trans auf dem
            ''' kanonischen Muster.</summary>
            Private Function TileColor(y As Integer, x As Integer) As Integer
                If Mosaic.IsXTrans Then Return SensorMosaic.CanonicalXTrans((y Mod 6) * 6 + x Mod 6)
                Return (y And 1) + (x And 1)
            End Function

            ''' <summary>Die Kachel mit Kernanfang (top, left) einlesen. Ueber den Bildrand hinaus wird
            ''' gespiegelt, ohne dass sich die Farbe einer Stelle aendert: bei Bayer an der aeussersten
            ''' Stelle (der Abstand bleibt gerade oder ungerade), bei X-Trans an einer Zeile oder Spalte,
            ''' an der das Muster spiegelgleich ist (<see cref="MirrorXTrans"/>). Einen heissen Pixel an
            ''' der Weissgrenze bekommt das Netz nicht zu sehen, sondern das Mittel seiner Farbe ringsum:
            ''' es haelt ihn sonst fuer ein Licht und laesst die Haelfte bis fast alles davon stehen.</summary>
            Public Sub Fill(top As Integer, left As Integer)
                Dim edge = Side, half = edge \ 2, plane = half * half
                Dim xtrans = Mosaic.IsXTrans
                If _tile Is Nothing Then
                    _tile = New Single(edge * edge - 1) {}
                    If Not xtrans Then _planes = New Single(4 * plane - 1) {}
                End If
                Parallel.For(0, edge,
                    Sub(y)
                        Dim sourceY = If(xtrans, MirrorXTrans(top - MosaicMargin + y, Mosaic.Height, Mosaic.PatternRow),
                                         Mirror(top - MosaicMargin + y, Mosaic.Height))
                        For x = 0 To edge - 1
                            Dim sourceX = If(xtrans, MirrorXTrans(left - MosaicMargin + x, Mosaic.Width, Mosaic.PatternColumn),
                                             Mirror(left - MosaicMargin + x, Mosaic.Width))
                            Dim value = Mosaic.ValueAt(sourceY, sourceX)
                            If value > ShoulderStart AndAlso Mosaic.IsSingleBrightSite(sourceY, sourceX) Then value = Mosaic.SameColorMean(sourceY, sourceX)
                            Dim v = Stabilizers(TileColor(y, x)).Forward(MathF.Max(0.0F, value))
                            _tile(y * edge + x) = v
                            If Not xtrans Then _planes((((y And 1) << 1) Or (x And 1)) * plane + (y >> 1) * half + (x >> 1)) = v
                        Next
                    End Sub)
            End Sub

            ''' <summary>Das Netz ueber die eingelesene Kachel. Nothing, wenn das Ergebnis brauchbar
            ''' ist, sonst der Grund. Das Bayer-Netz bekommt die vier Farbebenen, das X-Trans-Netz das
            ''' Mosaik selbst.</summary>
            Public Function Compute(session As InferenceSession, tamper As Action(Of Single())) As String
                Dim half = Side \ 2
                Dim tensor = If(Mosaic.IsXTrans,
                                New DenseTensor(Of Single)(New Memory(Of Single)(_tile), New Integer() {1, 1, Side, Side}),
                                New DenseTensor(Of Single)(New Memory(Of Single)(_planes), New Integer() {1, 4, half, half}))
                Using run = GpuModelRunService.Run(session, New List(Of NamedOnnxValue) From {
                        NamedOnnxValue.CreateFromTensor(InputName, tensor)})
                    Dim output = TryCast(run.First().Value, DenseTensor(Of Single))
                    If output Is Nothing Then Return "kein Ausgang"
                    If output.Buffer.Length <> 3 * Side * Side Then Return $"Ausgang mit {output.Buffer.Length} Werten"
                    If _values Is Nothing Then _values = New Single(3 * Side * Side - 1) {}
                    output.Buffer.CopyTo(_values)
                End Using
                tamper?.Invoke(_values)
                Return ImplausibleReason()
            End Function

            ''' <summary>Ist der Kern endlich und so nah am Eingang, wie ein Entrauscher ihn laesst? Im
            ''' stabilisierten Raum, wo das Rauschen ueberall gleich streut: im Mittel hoechstens 3,
            ''' hoechstens 1 % der Stellen weiter als 10, dazu je 5 % der Spanne der Kachel.</summary>
            Private Function ImplausibleReason() As String
                Dim edge = Side, plane = edge * edge
                ' Je Zeile auf eigenen Faeden, zusammengezaehlt der Reihe nach: das Netz wartet auf diese Antwort.
                Dim lows(Core - 1) As Single, highs(Core - 1) As Single, sums(Core - 1) As Double, fars(Core - 1) As Integer
                Dim broken(Core - 1) As Single?
                Parallel.For(0, Core,
                    Sub(row)
                        Dim low = Single.MaxValue, high = Single.MinValue
                        Dim start = (row + MosaicMargin) * edge + MosaicMargin
                        For p = start To start + Core - 1
                            low = MathF.Min(low, _tile(p))
                            high = MathF.Max(high, _tile(p))
                        Next
                        lows(row) = low
                        highs(row) = high
                    End Sub)
                Dim span = Math.Max(0.0, CDbl(highs.Max() - lows.Min()))
                Dim farLimit = 10.0 + 0.05 * span
                Parallel.For(0, Core,
                    Sub(row)
                        Dim y = row + MosaicMargin
                        Dim rowSum = 0.0, rowFar = 0
                        For x = MosaicMargin To edge - MosaicMargin - 1
                            Dim p = y * edge + x
                            Dim v = _values(TileColor(y, x) * plane + p)
                            If Not Single.IsFinite(v) Then
                                broken(row) = v
                                Return
                            End If
                            Dim distance = Math.Abs(CDbl(v - _tile(p)))
                            rowSum += distance
                            If distance > farLimit Then rowFar += 1
                        Next
                        sums(row) = rowSum
                        fars(row) = rowFar
                    End Sub)
                For Each value In broken
                    If value.HasValue Then Return $"Wert {value.Value}"
                Next
                Dim count = Core * Core
                Dim far = fars.Sum()
                Dim mean = sums.Sum() / count
                If mean > 3.0 + 0.05 * span Then Return $"im Mittel {mean:F1} vom Eingang, Grenze {3.0 + 0.05 * span:F1}"
                If far > 0.01 * count Then Return $"{100.0 * far / count:F2} % der Stellen weit vom Eingang"
                Return Nothing
            End Function

            ''' <summary>Den Kern in den Ausgang: je Stelle ihr Kanal, zurueck in Rohwerte, zu den
            ''' Lichtern hin in das Original uebergeblendet: ausgefressene Stellen kennt das Netz nur als 1
            ''' und zieht sie zu ihren Nachbarn hin, LibRaws Lichterrettung braucht sie aber genau. Es zaehlt
            ''' der Pegel der Stelle selbst, nicht ihre Umgebung: dort bliebe sonst das volle Rauschen
            ''' stehen, neben Lichtern als schwarze Punkte zu sehen (Pruefstand "dunkle Punkte um
            ''' Lichter"). Ein heisser Pixel ist kein Licht und wird ganz ersetzt.</summary>
            Public Sub Store(top As Integer, left As Integer, keepOriginal As Boolean)
                Dim edge = Side, plane = edge * edge
                Parallel.For(0, Core,
                    Sub(y)
                        Dim targetY = top + y
                        If targetY < 0 OrElse targetY >= Mosaic.Height Then Return
                        For x = 0 To Core - 1
                            Dim targetX = left + x
                            If targetX < 0 OrElse targetX >= Mosaic.Width Then Continue For
                            Dim site = targetY * Mosaic.Width + targetX
                            If keepOriginal Then
                                Output(site) = Mosaic.Samples(site)
                                Continue For
                            End If
                            Dim color = TileColor(y + MosaicMargin, x + MosaicMargin)
                            Dim cleaned = Stabilizers(color).Back(_values(color * plane + (y + MosaicMargin) * edge + x + MosaicMargin))
                            Dim original = MathF.Max(0.0F, Mosaic.ValueAt(targetY, targetX))
                            Dim keep = SmoothStep(ShoulderStart, ShoulderEnd, original)
                            If keep > 0.0F AndAlso Mosaic.IsSingleBrightSite(targetY, targetX) Then keep = 0.0F
                            Output(site) = Mosaic.ToSample(targetY, targetX, keep * original + (1.0F - keep) * cleaned)
                        Next
                    End Sub)
            End Sub
        End Class

        ''' <summary>Eine Stelle ausserhalb von 0 bis <paramref name="length"/> - 1 in das Bild gespiegelt,
        ''' ohne die Farbe im X-Trans-Muster zu aendern. Das Muster ist an jeder dritten Zeile (Spalte)
        ''' spiegelgleich, an der zweiten und fuenften seiner kanonischen Lage
        ''' (<paramref name="phase"/> ist deren Anfang); gespiegelt wird an der ersten und letzten solchen
        ''' Zeile im Bild, also hoechstens zwei Stellen innerhalb des Randes.</summary>
        Private Shared Function MirrorXTrans(i As Integer, length As Integer, phase As Integer) As Integer
            If i >= 0 AndAlso i < length Then Return i
            Dim low = (phase + 1) Mod 3
            Dim high = length - 1 - ((length - 1 - low) Mod 3)
            Dim span = high - low
            Dim j = (((i - low) Mod (2 * span)) + 2 * span) Mod (2 * span)
            If j > span Then j = 2 * span - j
            Return low + j
        End Function

        Private Shared Function SmoothStep(low As Single, high As Single, value As Single) As Single
            Dim t = Math.Clamp((value - low) / (high - low), 0.0F, 1.0F)
            Return t * t * (3.0F - 2.0F * t)
        End Function

    End Class

End Namespace
