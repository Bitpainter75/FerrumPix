Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors

Namespace Services

    ' Entrauschen auf dem Bayer-Mosaik (RawDenoiseMethod.Mosaic), mit einem eigenen, selbst trainierten
    ' Netz von 5 MB.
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
    ' Die Rechnung ist die des Messprogramms fuer Netze auf dem Mosaik im Build-Repo (Fassung
    ' "eigen+ct"), bis auf den Lichterschutz (MosaicProcessing); die Pruefung "Mosaik-Entrauschen" haelt
    ' beide zusammen. Was je Netzfassung anders sein kann, steht in MosaicProcessing. Wer hier eine Zahl aendert,
    ' aendert das Aussehen gespeicherter Bearbeitungen: das braucht eine neue Netzfassung.

    Partial Public NotInheritable Class DenoiseModelService

        ''' <summary>Der Schluessel des Netzes auf dem Mosaik im Register (AiModelService.KnownEntries).</summary>
        Public Const MosaicModelFile As String = "raw-denoise-bayer"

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

        ''' <summary>Welche Dateien ein Stapel ueber diese Bilder braucht, nach Einstellung und Datei. Liest
        ''' je RAW einmal den Kopf, gehoert also in den Hintergrund. Ein Bild vom Server liegt noch nicht
        ''' auf der Platte; bei einer RAW zaehlt dann beides, was sie brauchen koennte.</summary>
        Public Shared Function RequiredModelsForFiles(paths As IEnumerable(Of String)) As String()
            Dim keys As New HashSet(Of String)(StringComparer.Ordinal)
            For Each path In paths
                If String.IsNullOrWhiteSpace(path) Then Continue For
                If UsesRawStage(path) Then
                    keys.UnionWith(RequiredModelsFor(ImageAdjustments.ModelDenoiseMethodForNewRecipe(path)))
                Else
                    keys.UnionWith(RequiredModelsFor(RawDenoiseMethod.TreeNet))
                    If RawPreviewService.IsCameraRaw(path) AndAlso Not IO.File.Exists(path) AndAlso
                       String.Equals(AppSettingsService.Load().PreferredRawDenoise, RawDenoiseMethod.MosaicName, StringComparison.OrdinalIgnoreCase) Then
                        keys.UnionWith(RequiredModelsFor(RawDenoiseMethod.Mosaic))
                    End If
                End If
            Next
            Return keys.ToArray()
        End Function

        Private Shared ReadOnly _mosaicSupportLock As New Object()
        Private Shared _mosaicSupportPath As String = ""
        Private Shared _mosaicSupportWriteTime As DateTime
        Private Shared _mosaicSupportResult As Boolean

        ''' <summary>Kann das Netz auf dem Mosaik diese Datei entrauschen? Nur gewoehnliche
        ''' Bayer-Sensoren (RawDecodeService.HasPlainBayerMosaic). X-Trans, Sensoren ohne oder mit
        ''' anderem Muster und fertige Bilder bleiben bei ihrem bisherigen Weg. Die Antwort der
        ''' letzten Datei wird gemerkt, weil die Oberflaeche oft fragt.</summary>
        Public Shared Function SupportsMosaic(path As String) As Boolean
            If Not SupportsFile(path) Then Return False
            Dim writeTime As DateTime
            Try
                writeTime = IO.File.GetLastWriteTimeUtc(path)
            Catch
                Return False
            End Try
            SyncLock _mosaicSupportLock
                If String.Equals(_mosaicSupportPath, path, StringComparison.Ordinal) AndAlso _mosaicSupportWriteTime = writeTime Then
                    Return _mosaicSupportResult
                End If
            End SyncLock
            Dim result = RawDecodeService.HasPlainBayerMosaic(path)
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

        ''' <summary>So viele unbrauchbare Kacheln der Karte, dann rechnet der Prozessor den Rest des
        ''' Bildes. WebGPU meldet fehlenden Grafikspeicher nicht immer als Fehler, sondern liefert
        ''' stumm Unsinn; bleibt der Speicher knapp, waere jede Kachel doppelt gerechnet.</summary>
        Private Const MosaicCardRejectLimit As Integer = 2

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
            Dim loaded = AiModelService.SessionAndDeviceFor(MosaicModelFile)
            If loaded Is Nothing OrElse loaded.Session Is Nothing Then
                DiagnosticLogService.LogAlways("Entrauschen",
                    $"Modell {MosaicModelFile} steht nicht bereit - keine Sitzung. Fehlt die Datei, oder hat die Karte sie abgelehnt?")
                Return Nothing
            End If
            Dim inputName = loaded.Session.InputMetadata.Keys.First()
            Dim inputShape = loaded.Session.InputMetadata(inputName).Dimensions
            If loaded.Session.InputMetadata.Count <> 1 OrElse inputShape.Length <> 4 OrElse inputShape(1) <> 4 Then
                DiagnosticLogService.LogAlways("Entrauschen", "Netz auf dem Mosaik mit unerwartetem Eingang - nicht das erwartete Modell")
                Return Nothing
            End If

            Dim result As New MosaicDenoiseResult With {
                .DeviceLabel = GpuAccelerationService.DeviceLabelFor(loaded.Accelerator),
                .Noise = processing.EstimateNoise(mosaic)}
            Dim run As New MosaicRun With {
                .Mosaic = mosaic,
                .Core = If(TileEdgeForRun(loaded.Accelerator) < LargeTileEdge, SmallMosaicCore, MosaicCore),
                .InputName = inputName,
                .Session = loaded.Session,
                .OnCard = loaded.OnGpu,
                .Stabilizers = Enumerable.Range(0, 3).Select(Function(c) New NoiseStabilizer(result.Noise.A(c), result.Noise.B(c))).ToArray(),
                .Guard = processing.HighlightGuard,
                .ClipDistance = If(processing.HighlightGuard = MosaicHighlightGuard.Surroundings, HighlightDistance(mosaic), Nothing),
                .Output = New UShort(mosaic.Samples.Length - 1) {}}
            DiagnosticLogService.LogAlways("Entrauschen",
                $"Start: {MosaicModelFile}, Mosaik {mosaic.Width}x{mosaic.Height}, Kachel {run.Side}, {result.Noise}, auf {result.DeviceLabel}")

            ' Die erste Kachel beginnt auf Rot; liegt Rot nicht in der ersten Zeile oder Spalte, eine
            ' Periode davor, damit der Rand des Bildes nicht fehlt.
            Dim tops = TileOrigins(mosaic.RedRow, mosaic.Height, run.Core)
            Dim lefts = TileOrigins(mosaic.RedColumn, mosaic.Width, run.Core)
            result.Tiles = tops.Count * lefts.Count
            Dim done = 0
            Dim rejectedOnCard = 0
            Dim processor As InferenceSession = Nothing
            Try
                For Each tileTop In tops
                    For Each tileLeft In lefts
                        If cancel.IsCancellationRequested Then
                            DiagnosticLogService.LogAlways("Entrauschen", $"abgebrochen nach {done} von {result.Tiles} Kacheln")
                            Return Nothing
                        End If
                        run.Fill(tileTop, tileLeft)
                        Dim problem As String = Nothing
                        If Not run.OnCard OrElse rejectedOnCard < MosaicCardRejectLimit Then
                            problem = run.Compute(run.Session, If(run.OnCard, MosaicCardOutputForTest, Nothing))
                            If problem IsNot Nothing Then
                                DiagnosticLogService.LogAlways("Entrauschen",
                                    $"Kachel {tileLeft},{tileTop} auf {result.DeviceLabel} unbrauchbar: {problem}")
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
                            If processor Is Nothing Then processor = AiModelService.NewProcessorSession(AiModelService.BestFile(MosaicModelFile))
                            problem = run.Compute(processor, Nothing)
                            If problem Is Nothing Then
                                result.RecomputedTiles += 1
                            Else
                                DiagnosticLogService.LogAlways("Entrauschen", $"Kachel {tileLeft},{tileTop} auf dem Prozessor unbrauchbar: {problem}")
                            End If
                        End If
                        run.Store(tileTop, tileLeft, keepOriginal:=problem IsNot Nothing)
                        If problem IsNot Nothing Then result.KeptTiles += 1
                        done += 1
                        Progress?.Invoke(done, result.Tiles)
                    Next
                Next
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Entrauschen", ex.Message)
                ' Auf der Karte gescheitert oder nicht zurueckgekommen: von vorn auf dem Prozessor.
                If Not AiModelService.NoteRunFailureForRetry(MosaicModelFile, loaded.Accelerator, ex, cancel) Then Return Nothing
                Return DenoiseMosaic(mosaic, processing, cancel)
            Finally
                processor?.Dispose()
            End Try
            If result.KeptTiles = result.Tiles Then
                DiagnosticLogService.LogAlways("Entrauschen", "keine Kachel brauchbar - Lauf faellt aus")
                Return Nothing
            End If
            result.Samples = run.Output
            Return result
        End Function

        ''' <summary>Die Anfaenge der Kerne in einer Achse, alle auf der Phase von
        ''' <paramref name="phase"/>.</summary>
        Private Shared Function TileOrigins(phase As Integer, length As Integer, core As Integer) As List(Of Integer)
            Dim origins As New List(Of Integer)
            Dim position = If(phase = 0, 0, phase - 2)
            While position < length
                origins.Add(position)
                position += core
            End While
            Return origins
        End Function

        ''' <summary>Was alle Kacheln eines Laufs teilen, und die Puffer der laufenden.</summary>
        Private NotInheritable Class MosaicRun
            Public Mosaic As SensorMosaic
            Public Core As Integer
            Public InputName As String
            Public Session As InferenceSession
            Public OnCard As Boolean
            Public Stabilizers As NoiseStabilizer()
            Public Guard As MosaicHighlightGuard
            Public ClipDistance As Byte()
            Public Output As UShort()
            ''' Die stabilisierte Kachel je Stelle (fuer die Pruefung) und in vier Ebenen (fuers Netz).
            Private _tile As Single()
            Private _planes As Single()
            Private _values As Single()

            Public ReadOnly Property Side As Integer
                Get
                    Return Core + 2 * MosaicMargin
                End Get
            End Property

            ''' <summary>Farbe einer Stelle IN der Kachel: jede beginnt auf Rot.</summary>
            Private Shared Function TileColor(y As Integer, x As Integer) As Integer
                Return (y And 1) + (x And 1)
            End Function

            ''' <summary>Die Kachel mit Kernanfang (top, left) einlesen. Ueber den Bildrand hinaus wird
            ''' an der aeussersten Stelle gespiegelt: der Abstand bleibt gerade oder ungerade, die
            ''' Farbe der Stelle also dieselbe.</summary>
            Public Sub Fill(top As Integer, left As Integer)
                Dim edge = Side, half = edge \ 2, plane = half * half
                If _tile Is Nothing Then
                    _tile = New Single(edge * edge - 1) {}
                    _planes = New Single(4 * plane - 1) {}
                End If
                Parallel.For(0, edge,
                    Sub(y)
                        Dim sourceY = Mirror(top - MosaicMargin + y, Mosaic.Height)
                        For x = 0 To edge - 1
                            Dim sourceX = Mirror(left - MosaicMargin + x, Mosaic.Width)
                            Dim v = Stabilizers(TileColor(y, x)).Forward(MathF.Max(0.0F, Mosaic.ValueAt(sourceY, sourceX)))
                            _tile(y * edge + x) = v
                            _planes((((y And 1) << 1) Or (x And 1)) * plane + (y >> 1) * half + (x >> 1)) = v
                        Next
                    End Sub)
            End Sub

            ''' <summary>Das Netz ueber die eingelesene Kachel. Nothing, wenn das Ergebnis brauchbar
            ''' ist, sonst der Grund.</summary>
            Public Function Compute(session As InferenceSession, tamper As Action(Of Single())) As String
                Dim half = Side \ 2
                Dim tensor As New DenseTensor(Of Single)(New Memory(Of Single)(_planes), New Integer() {1, 4, half, half})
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
                Dim low = Single.MaxValue, high = Single.MinValue
                For y = MosaicMargin To edge - MosaicMargin - 1
                    For x = MosaicMargin To edge - MosaicMargin - 1
                        Dim v = _tile(y * edge + x)
                        low = MathF.Min(low, v)
                        high = MathF.Max(high, v)
                    Next
                Next
                Dim span = Math.Max(0.0, CDbl(high - low))
                Dim farLimit = 10.0 + 0.05 * span
                Dim sum = 0.0, count = 0, far = 0
                For y = MosaicMargin To edge - MosaicMargin - 1
                    For x = MosaicMargin To edge - MosaicMargin - 1
                        Dim p = y * edge + x
                        Dim v = _values(TileColor(y, x) * plane + p)
                        If Not Single.IsFinite(v) Then Return $"Wert {v}"
                        Dim distance = Math.Abs(CDbl(v - _tile(p)))
                        sum += distance
                        count += 1
                        If distance > farLimit Then far += 1
                    Next
                Next
                Dim mean = sum / Math.Max(1, count)
                If mean > 3.0 + 0.05 * span Then Return $"im Mittel {mean:F1} vom Eingang, Grenze {3.0 + 0.05 * span:F1}"
                If far > 0.01 * count Then Return $"{100.0 * far / count:F2} % der Stellen weit vom Eingang"
                Return Nothing
            End Function

            ''' <summary>Den Kern in den Ausgang: je Stelle ihr Kanal, zurueck in Rohwerte, zu den
            ''' Lichtern hin in das Original uebergeblendet (MosaicHighlightGuard).</summary>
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
                            Dim color = TileColor(y, x)
                            Dim cleaned = Stabilizers(color).Back(_values(color * plane + (y + MosaicMargin) * edge + x + MosaicMargin))
                            Dim original = MathF.Max(0.0F, Mosaic.ValueAt(targetY, targetX))
                            Dim keep = SmoothStep(0.72F, 0.98F, original)
                            If Guard = MosaicHighlightGuard.Surroundings Then
                                Dim distance = CInt(ClipDistance(site))
                                keep = MathF.Max(If(distance <= 4, 1.0F, 1.0F - SmoothStep(4.0F, 32.0F, distance)), keep)
                            End If
                            Output(site) = Mosaic.ToSample(targetY, targetX, keep * original + (1.0F - keep) * cleaned)
                        Next
                    End Sub)
            End Sub
        End Class

        Private Shared Function SmoothStep(low As Single, high As Single, value As Single) As Single
            Dim t = Math.Clamp((value - low) / (high - low), 0.0F, 1.0F)
            Return t * t * (3.0F - 2.0F * t)
        End Function

        ''' <summary>Abstand jeder Stelle zur naechsten ab 0,98, in Schritten waagerecht und
        ''' senkrecht, bei 40 gedeckelt (gebraucht wird er bis 32).</summary>
        Private Shared Function HighlightDistance(mosaic As SensorMosaic) As Byte()
            Const limit = 40
            Dim width = mosaic.Width, height = mosaic.Height
            Dim distance(width * height - 1) As Byte
            Dim anyClipped = False
            Parallel.For(0, height,
                Sub(y)
                    For x = 0 To width - 1
                        If mosaic.ValueAt(y, x) >= 0.98F Then
                            distance(y * width + x) = 0
                            anyClipped = True
                        Else
                            distance(y * width + x) = limit
                        End If
                    Next
                End Sub)
            If Not anyClipped Then Return distance
            For y = 0 To height - 1
                For x = 0 To width - 1
                    Dim i = y * width + x
                    Dim d = CInt(distance(i))
                    If y > 0 Then d = Math.Min(d, distance(i - width) + 1)
                    If x > 0 Then d = Math.Min(d, distance(i - 1) + 1)
                    distance(i) = CByte(d)
                Next
            Next
            For y = height - 1 To 0 Step -1
                For x = width - 1 To 0 Step -1
                    Dim i = y * width + x
                    Dim d = CInt(distance(i))
                    If y < height - 1 Then d = Math.Min(d, distance(i + width) + 1)
                    If x < width - 1 Then d = Math.Min(d, distance(i + 1) + 1)
                    distance(i) = CByte(d)
                Next
            Next
            Return distance
        End Function

    End Class

End Namespace
