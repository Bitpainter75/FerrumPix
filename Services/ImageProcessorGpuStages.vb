Imports System
Imports SkiaSharp

Namespace Services

    ' Die raeumlichen Stufen der Pixelkette (Schaerfe, Rauschen, Klarheit ...) auf der Grafikkarte.
    '
    ' DAS BILD BLEIBT AUF DER KARTE: ApplyDetailAdjustmentStagesCore haelt eine GpuDetailSession.
    ' Die erste Stufe, die die Karte kann, laedt das Bild hoch; jede weitere rechnet auf der Textur
    ' der vorigen. Zurueckgelesen wird erst vor einer Stufe, die nur der Prozessor kann, und am Ende.
    ' Hin und zurueck kosten bei 20 MP zusammen 50 bis 100 ms; je Stufe einzeln waere der Gewinn weg.
    '
    ' JEDE STUFE RECHNET WIE IHR PROZESSOR-GEGENSTUECK, auf Bytes: Lesen wie ReadUnpremultiplied
    ' (ganzzahlig geteilt), Runden wie ClampToByte (Math.Round, zur geraden Zahl), Schreiben wie
    ' WritePremultiplied. Zwischen den Stufen liegt wie auf dem Prozessor ein 8-Bit-Bild. Was die
    ' Karte noch nicht kann, liefert Nothing statt eines Shaders, und die Stufe laeuft wie bisher.
    Partial Public Class ImageProcessor

        ''' <summary>Ein Bild auf der Grafikkarte, das durch mehrere Stufen geht. Alle GPU-Objekte
        ''' werden nur auf dem GPU-Faden angefasst (GpuImageService.TryRun) und dort freigegeben.</summary>
        Private NotInheritable Class GpuDetailSession
            Implements IDisposable

            Private _surface As SKSurface
            Private _info As SKImageInfo
            ''' <summary>Der Name des Ausgangsbilds (_detailSourceKey beim Anlegen) und das Bitmap, fuer
            ''' das er gilt. Nur das erste Hochladen GENAU dieses Bitmaps darf die gemerkte Textur
            ''' nehmen; nach einer Stufe auf dem Prozessor ist das Bild ein anderes.</summary>
            Private _key As String
            Private _keySource As SKBitmap
            ''' <summary>Die Uebergabe der Punktkette unter dem Namen merken (Tonspeicher auf der Karte)?
            ''' Nur fuer die Szene (_toneTextureWanted): ein Zoom-Detail verdraengte sonst die Textur der
            ''' Vorschau, und der naechste Zug an einem Detailregler rechnete die Kette neu.</summary>
            Private _keepHandoverAsTone As Boolean
            ''' <summary>Die Sitzung der Korrekturebenen: ihr benanntes Ausgangsbild liegt im eigenen
            ''' Platz (_residentLayerSource), nicht in dem der Detailstufen, damit beide liegen bleiben.</summary>
            Private _forLayers As Boolean
            Private _uploadSample As GpuResultSample
            Private _keptImage As SKImage
            Private ReadOnly _raster As Boolean

            ''' <summary>Die Stufen, die seit dem Hochladen auf der Karte liefen, mit ihrem
            ''' Prozessor-Gegenstueck. Das Prozessorbild steht solange auf dem Stand VOR ihnen;
            ''' scheitert das Zurueckholen, werden sie damit nachgerechnet, statt still zu fehlen.</summary>
            Public ReadOnly Property PendingOnGpu As New List(Of (Name As String, Cpu As Func(Of SKBitmap, SKBitmap)))()

            Private Sub New(raster As Boolean)
                _raster = raster
            End Sub

            ''' <summary>Liegt das Bild gerade auf der Karte?</summary>
            Public ReadOnly Property OnGpu As Boolean
                Get
                    Return _surface IsNot Nothing
                End Get
            End Property

            ''' <summary>Eine Sitzung, wenn die Einstellung an ist, die Selbstpruefung bestanden ist und
            ''' das Bild ein Format hat, das die Stufen kennen. Sonst Nothing.</summary>
            ''' <param name="forLayers">Die Sitzung der Korrekturebenen: ihr Ausgangsbild heisst nach
            ''' _layerSourceKey (das Ergebnis der Detailstufen, ImageProcessorGpuGeometry.vb).</param>
            Public Shared Function TryCreate(source As SKBitmap, Optional forLayers As Boolean = False) As GpuDetailSession
                If source Is Nothing Then Return Nothing
                If source.ColorType <> SKColorType.Bgra8888 AndAlso source.ColorType <> SKColorType.Rgba8888 Then Return Nothing
                If source.AlphaType = SKAlphaType.Unpremul Then Return Nothing
                ' Die Selbstpruefung rechnet ihre kleine Flaeche auf der Karte, bevor deren Ergebnis feststeht.
                If _stageCheckOnThisThread IsNot Nothing Then Return New GpuDetailSession(raster:=False)
                If DetailStageShadersOnRaster Then Return New GpuDetailSession(raster:=True)
                If Not GpuImageService.Enabled OrElse _gpuForcedOffOnThisThread Then Return Nothing
                If Not WorthGpu(source) Then Return Nothing
                If Not GpuImageService.IsAvailable Then Return Nothing
                EnsureGpuChecked()
                If LastGpuCheck.State <> GpuCheckState.Works Then Return Nothing
                If forLayers Then
                    Return New GpuDetailSession(raster:=False) With {._key = LayerSourceName(_layerSourceKey, source),
                                                                     ._keySource = source, ._forLayers = True}
                End If
                Return New GpuDetailSession(raster:=False) With {._key = _detailSourceKey, ._keySource = source,
                                                                 ._keepHandoverAsTone = _toneTextureWanted}
            End Function

            ''' <summary>Auf dem GPU-Faden, oder im Pruefmodus direkt hier mit Skia auf dem Prozessor
            ''' (GRContext dann Nothing, die Flaechen liegen im Speicher).</summary>
            Private Function Run(Of T)(work As Func(Of GRContext, T), ByRef result As T,
                                       Optional owned As IDisposable = Nothing) As Boolean
                If Not _raster Then Return GpuImageService.TryRun(work, result, owned)
                Try
                    result = work(Nothing)
                    Return True
                Catch ex As Exception
                    DiagnosticLogService.LogException("GpuImage", ex)
                    result = Nothing
                    Return False
                Finally
                    owned?.Dispose()
                End Try
            End Function

            ''' <summary>Rechnet eine Stufe auf der Karte. <paramref name="current"/> ist der Stand
            ''' auf dem Prozessor, falls das Bild noch nicht oben liegt. False, wenn die Karte
            ''' scheitert; das Bild liegt dann unveraendert da, wo es vorher lag.</summary>
            Public Function TryApply(current As SKBitmap, stage As Func(Of GRContext, SKImage, SKSurface)) As Boolean
                Dim stageCheck = _stageCheckOnThisThread
                If stageCheck Is Nothing Then Return TryApplyCore(current, stage)
                If stageCheck.StageFails Then stage = Function(gr, image) Nothing
                Dim ran = TryApplyCore(current, stage)
                If ran Then stageCheck.StagesRun += 1 Else stageCheck.Failed = True
                Return ran
            End Function

            Private Function TryApplyCore(current As SKBitmap, stage As Func(Of GRContext, SKImage, SKSurface)) As Boolean
                ' Liegt das Ergebnis der Punktkette noch auf der Karte und ist es genau dieses Bild,
                ' wird es uebernommen statt hochgeladen (auf dem rufenden Faden geholt, die Ablage
                ' gilt je Faden).
                Dim handover = If(_surface Is Nothing AndAlso Not _raster, TakePointOpHandover(current), Nothing)
                ' Ein ausstehendes Bild (ImageProcessorGpuChain.vb) hat keine gelesenen Bildpunkte:
                ' seine Stichproben stammen vom Eingang der Punktkette, hochladen laesst es sich nicht.
                Dim pending = IsGpuPending(current)
                ' Die Stichproben fuer die Pruefung beim Zurueckholen, vom Bild, das hinaufgeht.
                If _surface Is Nothing AndAlso Not _raster Then
                    _uploadSample = If(pending, GpuPendingSampleFor(current), SampleForGpuResult(current))
                End If
                Dim sample = _uploadSample
                ' Hinauf geht eine eigene Kopie, nicht current: kehrt TryRun nach Ablauf der Frist
                ' zurueck, gibt der Aufrufer current frei, waehrend der Auftrag noch liest.
                Dim info = current.Info
                ' DAS AUSGANGSBILD BLEIBT AUF DER KARTE (wie bei der Punktkette): beim Ziehen an einem
                ' Detailregler kommt es aus dem Tonspeicher und ist bei jedem Schritt dasselbe. Gemessen
                ' kosteten Kopie und Hochladen je Schritt 18 ms. Nur fuer das erste Hochladen des
                ' benannten Bitmaps; die Uebergabe der Punktkette geht vor (sie liegt schon oben) und
                ' wird unter demselben Namen gemerkt: sie ist der Tonspeicher auf der Karte.
                Dim named = _surface Is Nothing AndAlso Not _raster AndAlso
                            _key IsNot Nothing AndAlso Object.ReferenceEquals(current, _keySource)
                Dim keyed = named AndAlso handover Is Nothing
                Dim key = If(named, _key, Nothing)
                Dim forLayers = _forLayers
                Dim tryResident = keyed AndAlso If(forLayers, ResidentLayerSourceMatches(key), ResidentDetailSourceMatches(key))
                If _surface Is Nothing AndAlso pending AndAlso handover Is Nothing AndAlso Not tryResident Then
                    Throw New GpuStateLostException("Das ausstehende Bild liegt nicht mehr auf der Grafikkarte")
                End If
                Dim uploadImage = If(_surface Is Nothing AndAlso handover Is Nothing AndAlso Not tryResident,
                    PerformanceTraceService.Measure("Pixel: Detailstufen, Kopie fuer die Karte", Function() SnapshotForGpu(current)), Nothing)
                Dim residentMissing = False
                Dim keepAsTone = _keepHandoverAsTone
                ' Der Auftrag schreibt nicht in _surface, sondern gibt die neue Flaeche zurueck:
                ' kommt er erst nach Ablauf der Frist zurueck, gibt der Dienst sie auf dem GPU-Faden
                ' frei, und die Sitzung bleibt bei ihrem alten Stand.
                Dim before = _surface
                Dim nextSurface As SKSurface = Nothing
                Dim done = Run(
                    Function(gr)
                        Dim surface = before
                        If surface Is Nothing AndAlso tryResident Then
                            ' Die gemerkte Textur gehoert der Ablage: sie geht nur lesend in die Stufe.
                            Dim resident = If(forLayers, TakeResidentLayerSource(gr, key), TakeResidentDetailSource(gr, key))
                            If resident Is Nothing Then
                                residentMissing = True
                                Return Nothing
                            End If
                            Dim fromResident = stage(gr, resident)
                            If fromResident Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                            Return fromResident
                        End If
                        If surface Is Nothing AndAlso handover Is Nothing AndAlso key IsNot Nothing Then
                            ' Hochladen und merken. EIN Schnappschuss fuer beides: SkiaSharp liefert fuer
                            ' denselben nativen Schnappschuss dasselbe verwaltete Bild, ein Using um die
                            ' Stufe gaebe also genau die gemerkte Textur frei (Absturz im naechsten Lauf).
                            Dim uploaded = PerformanceTraceService.Measure("Pixel: Detailstufen, Hochladen", Function() Upload(gr, uploadImage))
                            Try
                                Dim kept = uploaded.Snapshot()
                                If forLayers Then
                                    StoreResidentLayerSource(gr, key, kept)
                                Else
                                    StoreResidentDetailSource(gr, key, kept, info, sample)
                                End If
                                Dim fromUpload = stage(gr, kept)
                                If fromUpload Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                                Return fromUpload
                            Finally
                                uploaded.Dispose()
                            End Try
                        End If
                        If surface Is Nothing AndAlso handover IsNot Nothing AndAlso key IsNot Nothing AndAlso keepAsTone Then
                            ' Die Uebergabe der Punktkette unter dem Namen merken, wie ein Hochladen:
                            ' der naechste Zug an einem Detailregler beginnt dann auf ihr (TakeGpuToneState).
                            Dim fromHandover = handover
                            handover = Nothing
                            Try
                                Dim kept = fromHandover.Snapshot()
                                StoreResidentDetailSource(gr, key, kept, info, sample)
                                Dim fromKept = stage(gr, kept)
                                If fromKept Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                                Return fromKept
                            Finally
                                fromHandover.Dispose()
                            End Try
                        End If
                        If surface Is Nothing Then
                            surface = If(handover, PerformanceTraceService.Measure("Pixel: Detailstufen, Hochladen", Function() Upload(gr, uploadImage)))
                            handover = Nothing
                        End If
                        Try
                            Using snapshot = surface.Snapshot()
                                Dim staged = stage(gr, snapshot)
                                If staged Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                                surface.Dispose()
                                Return staged
                            End Using
                        Catch
                            ' Eine eben hochgeladene Flaeche gehoert noch niemandem.
                            If surface IsNot before Then surface.Dispose()
                            Throw
                        End Try
                    End Function, nextSurface, uploadImage)
                ' Kam der Lauf gar nicht erst an (Karte verloren), liegt die Uebergabe noch hier.
                If handover IsNot Nothing Then DisposeOnGpu(handover)
                If done AndAlso residentMissing Then
                    ' Die gemerkte Textur war inzwischen eine andere: noch einmal mit Kopie.
                    _key = Nothing
                    Return TryApply(current, stage)
                End If
                If Not done OrElse nextSurface Is Nothing Then Return False
                If before Is Nothing Then _info = info
                _surface = nextSurface
                Return True
            End Function

            ''' <summary>Eine Stufe hat die Masse des Bilds auf der Karte geaendert (die Geometrie,
            ''' ImageProcessorGpuGeometry.vb): das Zuruecklesen legt das Bitmap danach an. Die
            ''' Stichproben des Eingangs passen dann nicht mehr und pruefen nichts.</summary>
            Public Sub NoteSize(width As Integer, height As Integer)
                _info = _info.WithSize(width, height)
            End Sub

            ''' <summary>Rechnet eine Messung auf dem Bild, das gerade auf der Karte liegt, ohne es zu
            ''' veraendern; zurueck kommt nur ihr Ergebnis. Liegt noch nichts oben, uebernimmt die
            ''' Sitzung ein ausstehendes Bild (Kopie auf der Karte); ein Prozessorbild misst der
            ''' Aufrufer selbst. False, wenn die Karte scheitert.</summary>
            Public Function TryMeasure(Of T)(current As SKBitmap, measure As Func(Of GRContext, SKImage, T), ByRef value As T) As Boolean
                value = Nothing
                If _surface Is Nothing Then
                    If Not IsGpuPending(current) Then Return False
                    If Not TryApply(current, AddressOf CopyStageOnGpu) Then Return False
                End If
                Dim surface = _surface
                Return Run(
                    Function(gr)
                        Using snapshot = surface.Snapshot()
                            Return measure(gr, snapshot)
                        End Using
                    End Function, value)
            End Function

            ''' <summary>Holt das Bild zurueck auf den Prozessor und gibt die Textur frei. Nothing,
            ''' wenn das Zuruecklesen scheitert.</summary>
            Public Function Download(Optional keepImage As Boolean = False) As SKBitmap
                ' <keepImage>: die Flaeche bleibt als Bild auf der Karte (KeptImage), fuer eine Stufe
                ' danach, die genau mit diesem Ergebnis beginnt (TakeColorNoiseHandover).
                _keptImage = Nothing
                If _surface Is Nothing Then Return Nothing
                If FailNextDetailDownloadForCheck Then
                    FailNextDetailDownloadForCheck = False
                    Dispose()
                    Return Nothing
                End If
                ' Der Auftrag uebernimmt die Flaeche vorab und gibt sie selbst frei, unabhaengig vom
                ' Feld: kehrt Run nach Ablauf der Frist zurueck, laeuft er vielleicht noch, waehrend
                ' die Sitzung schon ohne Flaeche dasteht. Sein spaetes Bitmap gibt der Dienst frei.
                Dim surface = _surface
                Dim info = _info
                _surface = Nothing
                Dim result As SKBitmap = Nothing
                Dim kept As SKImage = Nothing
                Dim wantKept = keepImage AndAlso Not _raster
                Run(
                    Function(gr)
                        Try
                            If gr IsNot Nothing Then
                                gr.Flush()
                                gr.Submit(True)
                            End If
                            Dim bmp = New SKBitmap(info)
                            If Not surface.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0) Then
                                bmp.Dispose()
                                Throw New InvalidOperationException("Zuruecklesen von der Grafikkarte gescheitert.")
                            End If
                            If wantKept Then kept = surface.Snapshot()
                            If gr IsNot Nothing Then CountGpuReadback()
                            Return bmp
                        Finally
                            surface.Dispose()
                        End Try
                    End Function, result)
                ' Ist der GPU-Faden schon tot, laesst sich die Textur nicht mehr freigeben; dann
                ' gilt sie als verloren, die Sitzung fasst sie nicht noch einmal an.
                ' Ein leeres oder schwarzes Ergebnis gilt als verloren: der Aufrufer rechnet die
                ' Stufen dann auf dem Prozessor nach (BringDetailSessionHome).
                ' In der Selbstpruefung urteilt ihr Vergleich: ein schwarzes Bild soll dort als Abweichung zaehlen.
                If _stageCheckOnThisThread IsNot Nothing Then
                    If result Is Nothing Then _stageCheckOnThisThread.Failed = True
                ElseIf result IsNot Nothing AndAlso Not AcceptGpuResult(JudgeGpuResult(_uploadSample, result), "Umgebungsstufen") Then
                    result.Dispose()
                    result = Nothing
                End If
                _uploadSample = Nothing
                If result IsNot Nothing Then
                    _keptImage = kept
                ElseIf kept IsNot Nothing Then
                    DisposeImageOnGpu(kept)
                End If
                Return result
            End Function

            ''' <summary>Das Bild, das <see cref="Download"/> mit keepImage auf der Karte liess; der
            ''' Aufrufer uebernimmt es und gibt es auf dem GPU-Faden frei.</summary>
            Public Function TakeKeptImage() As SKImage
                Dim image = _keptImage
                _keptImage = Nothing
                Return image
            End Function

            Public Sub Dispose() Implements IDisposable.Dispose
                Dim unclaimed = TakeKeptImage()
                If unclaimed IsNot Nothing Then DisposeImageOnGpu(unclaimed)
                If _surface Is Nothing Then Return
                ' Wie beim Zurueckholen: der Auftrag haelt seine Flaeche selbst, nicht ueber das Feld.
                Dim surface = _surface
                _surface = Nothing
                Dim ignored As Boolean
                Run(
                    Function(gr)
                        surface.Dispose()
                        Return True
                    End Function, ignored)
            End Sub

            ''' <summary><paramref name="source"/> ist die Kopie aus SnapshotForGpu; freigegeben wird
            ''' sie mit dem Auftrag.</summary>
            Private Shared Function Upload(gr As GRContext, source As SKImage) As SKSurface
                If gr IsNot Nothing Then CountGpuUpload()
                Dim surface = NewStageSurface(gr, source.Width, source.Height)
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                    surface.Canvas.DrawImage(source, 0, 0, paint)
                End Using
                Return surface
            End Function
        End Class

        ''' <summary>Der Name des Bilds, mit dem die Detailstufen beginnen, wenn er sich angeben laesst:
        ''' Quelle, Zeitstempel und Rezept bis einschliesslich der Tonstufe. Gesetzt fuer die Dauer
        ''' EINES Durchlaufs auf dem rechnenden Faden (ProcessBitmapBaseBeforeMaskedLayers).</summary>
        <ThreadStatic> Friend Shared _detailSourceKey As String

        ''' <summary>Will dieser Durchlauf den Tonspeicher fuehren (die Szene, GetOrComputeBaseLocked)?
        ''' Dann merkt die Sitzung der Detailstufen die Uebergabe der Punktkette als Textur
        ''' (ImageProcessorGpuChain.vb). Gesetzt wie _detailSourceKey.</summary>
        <ThreadStatic> Friend Shared _toneTextureWanted As Boolean

        ''' <summary>Die zuletzt hochgeladene Textur der Detailstufen, ihr Name und ihr Kontext. Es liegt
        ''' hoechstens EINE; angefasst wird sie nur auf dem GPU-Faden.</summary>
        Private Shared _residentDetailSource As SKImage
        Private Shared _residentDetailKey As String
        Private Shared _residentDetailContext As GRContext
        ''' <summary>Format des Prozessorbilds, das die Textur traegt, und die Stichproben des Eingangs,
        ''' aus dem sie entstand: der Tonspeicher auf der Karte (TakeGpuToneState) legt damit ein
        ''' ausstehendes Bild an.</summary>
        Private Shared _residentDetailInfo As SKImageInfo
        Private Shared _residentDetailSample As GpuResultSample
        Private Shared ReadOnly _residentDetailLock As New Object()

        Private Shared Function ResidentDetailSourceMatches(key As String) As Boolean
            SyncLock _residentDetailLock
                Return _residentDetailSource IsNot Nothing AndAlso String.Equals(_residentDetailKey, key, StringComparison.Ordinal)
            End SyncLock
        End Function

        ''' <summary>Die gemerkte Textur, wenn sie zu Name und Kontext passt; sonst Nothing.</summary>
        Private Shared Function TakeResidentDetailSource(gr As GRContext, key As String) As SKImage
            SyncLock _residentDetailLock
                If _residentDetailSource IsNot Nothing AndAlso Object.ReferenceEquals(_residentDetailContext, gr) AndAlso
                   String.Equals(_residentDetailKey, key, StringComparison.Ordinal) Then Return _residentDetailSource
            End SyncLock
            Return Nothing
        End Function

        ''' <summary>Merkt die Textur; die vorige geht weg, wenn sie im selben Kontext entstand.</summary>
        Private Shared Sub StoreResidentDetailSource(gr As GRContext, key As String, texture As SKImage,
                                                     info As SKImageInfo, sample As GpuResultSample)
            If texture Is Nothing Then Return
            Dim previous As SKImage = Nothing
            SyncLock _residentDetailLock
                If _residentDetailSource IsNot Nothing AndAlso Object.ReferenceEquals(_residentDetailContext, gr) Then previous = _residentDetailSource
                _residentDetailSource = texture
                _residentDetailKey = key
                _residentDetailContext = gr
                _residentDetailInfo = info
                _residentDetailSample = sample
            End SyncLock
            previous?.Dispose()
        End Sub

        ''' <summary>Pruefmodus fuer den Pruefstand: die Stufen-Shader laufen ueber Skia auf dem
        ''' Prozessor statt auf der Karte, damit ihr Vergleich mit den Prozessor-Stufen ohne
        ''' Grafikkarte laeuft. Dort viel langsamer und deshalb nie im Betrieb.</summary>
        Friend Shared DetailStageShadersOnRaster As Boolean = False

        ''' <summary>Pruefschalter: das naechste Zurueckholen einer Sitzung scheitert, als waere die
        ''' Karte verloren. Damit prueft der Pruefstand, dass die Stufen dann auf dem Prozessor
        ''' nachgerechnet werden (BringDetailSessionHome). Setzt sich nach einem Gebrauch zurueck.</summary>
        Friend Shared FailNextDetailDownloadForCheck As Boolean = False

        ''' <summary>Eine Zielflaeche fuer eine Stufe: 8 Bit, vormultipliziert, wie das Zwischenbild
        ''' auf dem Prozessor. Ohne GRContext (Pruefmodus) im Speicher.</summary>
        Private Shared Function NewStageSurface(gr As GRContext, width As Integer, height As Integer) As SKSurface
            Dim info = New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)
            Return If(gr Is Nothing, SKSurface.Create(info), SKSurface.Create(gr, False, info))
        End Function

        ''' <summary>Fuehrt eine raeumliche Stufe aus: auf der Karte, wenn es eine Sitzung gibt und
        ''' die Stufe einen Shader hat (<paramref name="gpu"/> nicht Nothing), sonst auf dem
        ''' Prozessor. Liegt das Bild oben und die Stufe kann nur der Prozessor, wird es vorher
        ''' zurueckgeholt.</summary>
        Private Shared Function RunDetailStage(session As GpuDetailSession, processed As SKBitmap, ByRef owned As Boolean,
                                               measureName As String,
                                               gpu As Func(Of GRContext, SKImage, SKSurface),
                                               cpu As Func(Of SKBitmap, SKBitmap),
                                               Optional deepStage As Func(Of SKBitmap, SKBitmap) = Nothing) As SKBitmap
            ' <deepStage>: dieselbe Stufe fuer das tiefe Bild der 16-Bit-Ausgabe
            ' (ImageProcessorDeepStages.vb). Haengt eines an der Quelle und liefert die Stufe ein
            ' Ergebnis, entsteht das 8-Bit-Bild daraus mit Dither statt aus einem zweiten Lauf.
            ' Ohne tiefes Ergebnis laeuft die Stufe wie gewohnt, und das tiefe Bild endet hier.
            Dim fromDeep = RunDeepStage(processed, measureName, deepStage)
            If fromDeep IsNot Nothing Then Return ReplaceBitmapOwned(processed, fromDeep, owned)
            If DeepOf(processed) IsNot Nothing Then NoteDeepLost(measureName)
            If session IsNot Nothing AndAlso gpu IsNot Nothing Then
                Dim done = PerformanceTraceService.Measure(measureName & " (Grafikkarte)",
                                                           Function() session.TryApply(processed, gpu))
                If done Then
                    session.PendingOnGpu.Add((measureName, cpu))
                    Return processed
                End If
                NoteGpuFallback(measureName & ": Lauf auf der Grafikkarte gescheitert (Fehlerdatei)")
            End If
            processed = BringDetailSessionHome(session, processed, owned)
            Dim input = processed
            Return ReplaceBitmapOwned(processed, PerformanceTraceService.Measure(measureName, Function() cpu(input)), owned)
        End Function

        ''' <summary>Liegt das Bild auf der Karte, holt es zurueck; sonst bleibt alles, wie es ist.</summary>
        ''' <param name="keepAsLayerSource">Nicht Nothing: das Ergebnis bleibt zusaetzlich unter
        ''' diesem Namen als Ausgangsbild der Korrekturebenen auf der Karte (ImageProcessorGpuGeometry.vb).</param>
        Private Shared Function BringDetailSessionHome(session As GpuDetailSession, processed As SKBitmap,
                                                       ByRef owned As Boolean,
                                                       Optional keepAsLayerSource As String = Nothing) As SKBitmap
            ' Ohne Bild auf der Karte: ein ausstehendes Ergebnis der Punktkette jetzt lesen, denn wer
            ' hierher kommt, liest danach die Bildpunkte (ImageProcessorGpuChain.vb).
            If session Is Nothing OrElse Not session.OnGpu Then Return MaterializeGpuPending(processed, owned)
            Dim keep = keepAsLayerSource IsNot Nothing
            Dim back = PerformanceTraceService.Measure("Pixel: Zuruecklesen (Grafikkarte)", Function() session.Download(keep))
            If keep AndAlso back IsNot Nothing Then KeepLayerSource(session.TakeKeptImage(), LayerSourceName(keepAsLayerSource, back))
            Dim pending = session.PendingOnGpu.ToList()
            session.PendingOnGpu.Clear()
            Dim wasPending = IsGpuPending(processed)
            If wasPending Then ClearGpuPending()
            If back IsNot Nothing Then Return ReplaceBitmapOwned(processed, back, owned)
            ' Ein ausstehendes Bild hat keine Bildpunkte, auf denen sich die Stufen nachrechnen
            ' liessen: der Durchlauf beginnt auf dem Prozessor neu.
            If wasPending Then Throw New GpuStateLostException("Zuruecklesen gescheitert, das Bild vor den Stufen lag nur auf der Grafikkarte")

            ' Das Ergebnis der Karte ist verloren (Geraet weg, Zuruecklesen gescheitert). Das
            ' Prozessorbild steht noch auf dem Stand vor den Stufen, die dort liefen; ohne sie
            ' weiterzumachen hiesse, ein Bild ohne Schaerfe oder Rauschminderung zu speichern, und
            ' niemand saehe es. Deshalb werden genau diese Stufen hier auf dem Prozessor
            ' nachgerechnet, in derselben Reihenfolge.
            NoteGpuFallback($"Zuruecklesen gescheitert, {pending.Count} Stufe(n) werden auf dem Prozessor nachgerechnet")
            For Each stage In pending
                Dim input = processed
                processed = ReplaceBitmapOwned(processed, PerformanceTraceService.Measure(stage.Name, Function() stage.Cpu(input)), owned)
            Next
            Return processed
        End Function

        ' ── Gemeinsame Bausteine der Stufen-Shader ───────────────────────────────

        ''' <summary>Byte-Lesen und -Schreiben wie im Prozessor. Eine Konstante, die jeder Stufen-
        ''' Shader vor seinen eigenen Text setzt.</summary>
        Private Const StageShaderCommon As String = "
float4 toBytes(half4 c) {
    return floor(float4(c) * 255.0 + 0.5);
}
// ReadUnpremultiplied: ganzzahlig geteilt. Der wahre Quotient hat Nachkommastellen in Schritten
// von 1/Alpha, also mindestens 1/255; ein Tausendstel faengt die Gleitkomma-Ungenauigkeit ab.
float3 unpremulBytes(float4 b) {
    if (b.a >= 255.0) return b.rgb;
    if (b.a <= 0.0) return float3(0.0);
    return min(float3(255.0), floor(b.rgb * 255.0 / b.a + 0.001));
}
float roundHalfEven(float x) {
    float r = floor(x + 0.5);
    if (r - x == 0.5 && mod(r, 2.0) == 1.0) r -= 1.0;
    return r;
}
// ClampToByte: Math.Round, dann auf 0 bis 255.
float clampByte(float v) {
    return clamp(roundHalfEven(v), 0.0, 255.0);
}
// WritePremultiplied: ganzzahlig, nie ueber Alpha.
half4 writePremul(float3 rgb, float a) {
    if (a <= 0.0) return half4(0.0);
    if (a < 255.0) rgb = min(float3(a), floor(rgb * a / 255.0 + 0.001));
    return half4(half3(rgb / 255.0), half(a / 255.0));
}
"

        Private Shared ReadOnly _stageEffects As New Dictionary(Of String, SKRuntimeEffect)()

        ''' <summary>Uebersetzt einen Stufen-Shader einmal und haelt ihn.</summary>
        Private Shared Function StageEffect(name As String, body As String) As SKRuntimeEffect
            SyncLock _stageEffects
                Dim effect As SKRuntimeEffect = Nothing
                If _stageEffects.TryGetValue(name, effect) Then Return effect
                Dim errors As String = Nothing
                effect = SKRuntimeEffect.CreateShader(StageShaderCommon & body, errors)
                If effect Is Nothing Then Throw New InvalidOperationException($"Shader {name} uebersetzt nicht: {errors}")
                _stageEffects(name) = effect
                Return effect
            End SyncLock
        End Function

        ''' <summary>Zeichnet einen Stufen-Shader ueber die ganze Flaeche einer neuen Zielflaeche.
        ''' Die Kinder werden sofort wieder freigegeben (siehe PointOpShader: sonst gibt sie der
        ''' Speicherbereiniger ohne OpenGL-Kontext frei).</summary>
        Private Shared Function DrawStage(gr As GRContext, width As Integer, height As Integer, effect As SKRuntimeEffect,
                                          uniforms As SKRuntimeEffectUniforms,
                                          ParamArray children As (Name As String, Image As SKImage)()) As SKSurface
            Dim surface = NewStageSurface(gr, width, height)
            If surface Is Nothing Then Return Nothing
            Dim parts = New List(Of SKShader)()
            Try
                Dim childSet = New SKRuntimeEffectChildren(effect)
                For Each child In children
                    Dim part = child.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                                                    New SKSamplingOptions(SKFilterMode.Nearest))
                    parts.Add(part)
                    childSet(child.Name) = part
                Next
                Using shader = effect.ToShader(uniforms, childSet),
                      paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                    surface.Canvas.DrawRect(0, 0, width, height, paint)
                End Using
            Finally
                For Each part In parts
                    part.Dispose()
                Next
            End Try
            Return surface
        End Function

        ' ── Weichzeichnen wie Skia auf dem Prozessor ─────────────────────────────
        '
        ' Viele Stufen weichzeichnen mit SKImageFilter.CreateBlur. Auf dem Prozessor rechnet Skia
        ' das NICHT als Gaussglocke, sondern mit drei Kastenfiltern je Richtung (GaussPass in
        ' SkBlurImageFilter.cpp, Skia m119): Fensterbreite w = floor(sigma * 3 * sqrt(2 pi) / 4
        ' + 0,5), ganzzahlig summiert, geteilt durch w^3 (gerades w: w^2 * (w + 1)) mit einer
        ' genaeherten Division (Multiplikation mit round(2^32 / Teiler), dann 32 Bit nach rechts),
        ' erst waagerecht mit Ergebnis in 8 Bit, dann senkrecht; ausserhalb des Bildes zaehlt 0.
        ' Skias eigener Weichzeichner auf der Karte ist eine echte Gaussglocke und wich gemessen
        ' bis 7 Stufen ab, sobald die Schaerfe den Unterschied verstaerkte. Dieser Nachbau liefert
        ' dieselben Bytes wie der Prozessor.

        ''' <summary>Laengster Kern, den der Shader kann: 3w - 1 Punkte, also w bis 85 (sigma bis
        ''' etwa 45). Darueber bleibt die Stufe auf dem Prozessor. Ab w 41 uebersteigen die Summen die
        ''' 24 Bit einer Gleitkommazahl; dann kann ein Bildpunkt um eine Stufe abweichen.</summary>
        Private Const RasterBlurMaxTaps As Integer = 256

        ''' <summary>Skias Fensterbreite zu einem Sigma (calculate_window).</summary>
        Private Shared Function RasterBlurWindow(sigma As Single) As Integer
            Return Math.Max(1, CInt(Math.Floor(CDbl(sigma) * 3.0 * Math.Sqrt(2.0 * Math.PI) / 4.0 + 0.5)))
        End Function

        ''' <summary>Kann der Nachbau dieses Sigma? Bis zur Grenze von Skias GaussPass (Fenster unter
        ''' 255, Sigma bis etwa 135); darueber nimmt Skia ein anderes Verfahren.</summary>
        Private Shared Function RasterBlurSupported(sigma As Single) As Boolean
            Return RasterBlurWindow(sigma) < 255
        End Function

        ''' <summary>Der Weichzeichner fuer grosse Fenster: die drei Kaesten einzeln, je Richtung.
        ''' Ein einziger Kern haette 3w - 1 Punkte und spraengte den Shader. Die Zwischensummen
        ''' stehen in halber Gleitkomma (je Kanal zwei Werte, also zwei Flaechen fuer vier Kanaele)
        ''' auf einem Feld, das um den Kernradius ueber das Bild hinausreicht: dort laufen auch bei
        ''' Skia die Summen weiter. Ab etwa 4 Millionen sind die Summen nicht mehr exakt; dann kann
        ''' ein Bildpunkt um eine Stufe abweichen.</summary>
        Private Shared Function RasterBlurLargeOnGpu(gr As GRContext, image As SKImage, window As Integer, divisor As Integer,
                                                     factor As Double, clampEdges As Boolean) As SKSurface
            Dim odd = (window And 1) = 1
            ' Lage der drei Kaesten relativ zum Bildpunkt (erster Index) und ihre Breite.
            Dim boxes As (Start As Integer, Width As Integer)()
            If odd Then
                Dim r = (window - 1) \ 2
                boxes = {(-r, window), (-r, window), (-r, window)}
            Else
                boxes = {(-(window \ 2), window), (-(window \ 2 - 1), window), (-(window \ 2), window + 1)}
            End If
            Dim border = If(odd, 3 * ((window - 1) \ 2), 3 * (window \ 2) - 1)
            Dim partialBytes = StageEffect("Kasten Teilsumme Bytes", FloatShaderCommon & BoxPartialBytesShader)
            Dim partialPairs = StageEffect("Kasten Teilsumme Paare", FloatShaderCommon & BoxPartialPairsShader)
            Dim first = StageEffect("Kasten erster", FloatShaderCommon & BoxFirstShader)
            Dim middle = StageEffect("Kasten mittel", FloatShaderCommon & BoxMiddleShader)
            Dim last = StageEffect("Kasten letzter", FloatShaderCommon & BoxLastShader)

            ' JEDER KASTEN IN ZWEI DURCHGAENGEN. Ein Kasten der Breite w las je Bildpunkt w Werte,
            ' bei w um 140 also gut 800 je Richtung. Zerlegt in Teilsummen ueber m (etwa Wurzel w)
            ' Punkte und dann w \ m Teilsummen im Abstand m plus die restlichen w Mod m Punkte sind es
            ' rund 3 Wurzel w. Die Teilsumme an t steht fuer die Punkte ab t + offset; die Flaeche
            ' reicht um (w \ m - 1) m ueber die Ausgabe hinaus, so weit greift die Summe.
            Dim direction = Function(input As SKImage, horizontal As Boolean) As SKSurface
                                Dim w = input.Width, h = input.Height
                                Dim extW = If(horizontal, w + 2 * border, w)
                                Dim extH = If(horizontal, h, h + 2 * border)
                                Dim dirValue = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
                                ' Lage der Eingabe gegenueber der Ausgabe: der erste Kasten liest das Bild
                                ' und schreibt das erweiterte Feld, der letzte umgekehrt.
                                Dim shifts = {-border, 0, border}
                                Dim boxUniforms = Function(effect As SKRuntimeEffect, box As Integer, half As Single) As SKRuntimeEffectUniforms
                                                      Dim u = New SKRuntimeEffectUniforms(effect)
                                                      Dim boxWidth = boxes(box).Width
                                                      Dim stride = Math.Max(1, CInt(Math.Round(Math.Sqrt(boxWidth))))
                                                      Dim count = boxWidth \ stride
                                                      u("direction") = dirValue
                                                      u("offset") = CSng(shifts(box) + boxes(box).Start)
                                                      u("stride") = CSng(stride)
                                                      u("count") = CSng(count)
                                                      u("boxWidth") = CSng(boxWidth)
                                                      ' Mittel statt Summe: die Summe des zweiten Kastens
                                                      ' laege bis 255 w^2 und damit ueber dem Hoechstwert
                                                      ' der halben Gleitkomma (65504).
                                                      u("scale") = If(box < 2, 1.0F / boxWidth, CSng(boxes(0).Width) * boxes(1).Width)
                                                      u("imageSize") = New Single() {w, h}
                                                      u("extSize") = New Single() {extW, extH}
                                                      u("part") = half
                                                      Return u
                                                  End Function
                                ' Groesse der Teilsummenflaeche zu einem Kasten mit Ausgabe outW x outH.
                                Dim partialSize = Function(box As Integer, outW As Integer, outH As Integer) As (W As Integer, H As Integer)
                                                      Dim boxWidth = boxes(box).Width
                                                      Dim stride = Math.Max(1, CInt(Math.Round(Math.Sqrt(boxWidth))))
                                                      Dim reach = (boxWidth \ stride - 1) * stride
                                                      Return If(horizontal, (outW + reach, outH), (outW, outH + reach))
                                                  End Function
                                Dim partialOf = Function(effect As SKRuntimeEffect, box As Integer, half As Single, outW As Integer, outH As Integer,
                                                         children As (Name As String, Image As SKImage)()) As SKSurface
                                                    Dim size = partialSize(box, outW, outH)
                                                    Dim u = boxUniforms(effect, box, half)
                                                    If effect Is partialBytes Then u("clampEdges") = If(clampEdges, 1.0F, 0.0F)
                                                    Return DrawInto(NewFloatSurface(gr, size.W, size.H), size.W, size.H, effect, u, children)
                                                End Function
                                Dim a1 As SKSurface = Nothing, a2 As SKSurface = Nothing, b1 As SKSurface = Nothing, b2 As SKSurface = Nothing
                                Dim p1 As SKSurface = Nothing, p2 As SKSurface = Nothing
                                Dim freePartials = Sub()
                                                       p1?.Dispose() : p2?.Dispose()
                                                       p1 = Nothing : p2 = Nothing
                                                   End Sub
                                Try
                                    ' Erster Kasten: aus den Bytes, je Haelfte der Kanaele eine Flaeche.
                                    p1 = partialOf(partialBytes, 0, 0.0F, extW, extH, {("src", input)})
                                    p2 = partialOf(partialBytes, 0, 1.0F, extW, extH, {("src", input)})
                                    If p1 Is Nothing OrElse p2 Is Nothing Then Return Nothing
                                    Using pi1 = p1.Snapshot(), pi2 = p2.Snapshot()
                                        Dim fu1 = boxUniforms(first, 0, 0.0F) : fu1("clampEdges") = If(clampEdges, 1.0F, 0.0F)
                                        Dim fu2 = boxUniforms(first, 0, 1.0F) : fu2("clampEdges") = If(clampEdges, 1.0F, 0.0F)
                                        a1 = DrawInto(NewFloatSurface(gr, extW, extH), extW, extH, first, fu1, ("src", input), ("partial", pi1))
                                        a2 = DrawInto(NewFloatSurface(gr, extW, extH), extW, extH, first, fu2, ("src", input), ("partial", pi2))
                                    End Using
                                    freePartials()
                                    If a1 Is Nothing OrElse a2 Is Nothing Then Return Nothing
                                    Using ai1 = a1.Snapshot(), ai2 = a2.Snapshot()
                                        p1 = partialOf(partialPairs, 1, 0.0F, extW, extH, {("lowPair", ai1), ("highPair", ai2)})
                                        p2 = partialOf(partialPairs, 1, 1.0F, extW, extH, {("lowPair", ai1), ("highPair", ai2)})
                                        If p1 Is Nothing OrElse p2 Is Nothing Then Return Nothing
                                        Using pi1 = p1.Snapshot(), pi2 = p2.Snapshot()
                                            b1 = DrawInto(NewFloatSurface(gr, extW, extH), extW, extH, middle, boxUniforms(middle, 1, 0.0F),
                                                          ("lowPair", ai1), ("highPair", ai2), ("partial", pi1))
                                            b2 = DrawInto(NewFloatSurface(gr, extW, extH), extW, extH, middle, boxUniforms(middle, 1, 1.0F),
                                                          ("lowPair", ai1), ("highPair", ai2), ("partial", pi2))
                                        End Using
                                    End Using
                                    freePartials()
                                    a1.Dispose() : a2.Dispose() : a1 = Nothing : a2 = Nothing
                                    If b1 Is Nothing OrElse b2 Is Nothing Then Return Nothing
                                    Using bi1 = b1.Snapshot(), bi2 = b2.Snapshot()
                                        p1 = partialOf(partialPairs, 2, 0.0F, w, h, {("lowPair", bi1), ("highPair", bi2)})
                                        p2 = partialOf(partialPairs, 2, 1.0F, w, h, {("lowPair", bi1), ("highPair", bi2)})
                                        If p1 Is Nothing OrElse p2 Is Nothing Then Return Nothing
                                        Using pi1 = p1.Snapshot(), pi2 = p2.Snapshot()
                                            Dim lu = boxUniforms(last, 2, 0.0F)
                                            lu("divisor") = CSng(divisor)
                                            lu("halfDivisor") = CSng((divisor + 1) >> 1)
                                            lu("factorError") = CSng((factor - 4294967296.0 / divisor) / 4294967296.0)
                                            Return DrawStage(gr, w, h, last, lu, ("lowPair", bi1), ("highPair", bi2),
                                                             ("partialLow", pi1), ("partialHigh", pi2))
                                        End Using
                                    End Using
                                Finally
                                    a1?.Dispose() : a2?.Dispose() : b1?.Dispose() : b2?.Dispose()
                                    freePartials()
                                End Try
                            End Function
            Using across = direction(image, True)
                If across Is Nothing Then Return Nothing
                Using acrossImage = across.Snapshot()
                    Return direction(acrossImage, False)
                End Using
            End Using
        End Function

        ' Gemeinsam: der Punkt p der Ausgabe liest die Eingabe ab p + offset, Kastenbreite boxWidth.
        ' Der erste Kasten liest die Bytes des Bildes (ausserhalb 0 oder der Rand fortgesetzt), die
        ' anderen die Wertepaare des erweiterten Feldes (ausserhalb 0). Die Teilsumme an t ist die
        ' Summe ueber stride Punkte ab t + offset; die Summe nimmt count Teilsummen im Abstand
        ' stride und dazu die restlichen Punkte einzeln.
        Private Const BoxBytesInput As String = "
uniform shader src;
uniform float clampEdges;
float2 inputAt(float2 q) {
    float4 b = float4(0.0);
    if (clampEdges > 0.5) {
        b = toBytes(src.eval(clamp(q, float2(0.5), imageSize - 0.5)));
    } else if (q.x > 0.0 && q.y > 0.0 && q.x < imageSize.x && q.y < imageSize.y) {
        b = toBytes(src.eval(q));
    }
    return part < 0.5 ? b.rg : b.ba;
}
"

        Private Const BoxPairsInput As String = "
uniform shader lowPair;
uniform shader highPair;
float2 inputAt(float2 q) {
    if (q.x > 0.0 && q.y > 0.0 && q.x < extSize.x && q.y < extSize.y) {
        half4 t = part < 0.5 ? lowPair.eval(q) : highPair.eval(q);
        return float2(joinValue(t.xy), joinValue(t.zw));
    }
    return float2(0.0);
}
"

        Private Const BoxCommonUniforms As String = "
uniform float2 direction;
uniform float offset;
uniform float stride;
uniform float count;
uniform float boxWidth;
uniform float scale;
uniform float2 imageSize;
uniform float2 extSize;
uniform float part;
half4 writePair(float2 v) {
    float2 v1 = splitValue(v.x);
    float2 v2 = splitValue(v.y);
    return half4(half(v1.x), half(v1.y), half(v2.x), half(v2.y));
}
"

        Private Const BoxPartialMain As String = "
half4 main(float2 p) {
    float2 base = p + direction * offset;
    float2 sum = float2(0.0);
    for (int k = 0; k < 32; k++) {
        if (float(k) >= stride) break;
        sum += inputAt(base + direction * float(k));
    }
    return writePair(sum);
}
"

        ' Summe ueber die Teilsummen und den Rest, fuer EINE Haelfte der Kanaele.
        Private Const BoxSumMain As String = "
uniform shader partial;
float2 boxSum(float2 p) {
    float2 sum = float2(0.0);
    for (int j = 0; j < 256; j++) {
        if (float(j) >= count) break;
        half4 t = partial.eval(p + direction * (float(j) * stride));
        sum += float2(joinValue(t.xy), joinValue(t.zw));
    }
    float2 base = p + direction * offset;
    for (int k = 0; k < 32; k++) {
        float i = count * stride + float(k);
        if (i >= boxWidth) break;
        sum += inputAt(base + direction * i);
    }
    return sum;
}
half4 main(float2 p) {
    return writePair(boxSum(p) * scale);
}
"

        Private Const BoxPartialBytesShader As String = BoxCommonUniforms & BoxBytesInput & BoxPartialMain
        Private Const BoxPartialPairsShader As String = BoxCommonUniforms & BoxPairsInput & BoxPartialMain
        Private Const BoxFirstShader As String = BoxCommonUniforms & BoxBytesInput & BoxSumMain
        Private Const BoxMiddleShader As String = BoxCommonUniforms & BoxPairsInput & BoxSumMain

        ' Der letzte Kasten liest im erweiterten Feld und schreibt das Bild, mit Skias Division.
        Private Const BoxLastShader As String = "
uniform shader lowPair;
uniform shader highPair;
uniform shader partialLow;
uniform shader partialHigh;
uniform float divisor;
uniform float halfDivisor;
uniform float factorError;
" & BoxCommonUniforms & "
float4 pairsAt(float2 q) {
    if (q.x > 0.0 && q.y > 0.0 && q.x < extSize.x && q.y < extSize.y) {
        half4 a = lowPair.eval(q);
        half4 b = highPair.eval(q);
        return float4(joinValue(a.xy), joinValue(a.zw), joinValue(b.xy), joinValue(b.zw));
    }
    return float4(0.0);
}
half4 main(float2 p) {
    float4 sum = float4(0.0);
    for (int j = 0; j < 256; j++) {
        if (float(j) >= count) break;
        float2 q = p + direction * (float(j) * stride);
        half4 a = partialLow.eval(q);
        half4 b = partialHigh.eval(q);
        sum += float4(joinValue(a.xy), joinValue(a.zw), joinValue(b.xy), joinValue(b.zw));
    }
    float2 base = p + direction * offset;
    for (int k = 0; k < 32; k++) {
        float i = count * stride + float(k);
        if (i >= boxWidth) break;
        sum += pairsAt(base + direction * i);
    }
    // Zurueck auf die ganzzahlige Summe; bei grossen Fenstern nur noch auf Bruchteile genau.
    float4 n = floor(sum * scale + 0.5) + halfDivisor;
    float4 q0 = floor(n / divisor);
    float4 r = n - q0 * divisor;
    q0 += float4(greaterThanEqual(r, float4(divisor))) - float4(lessThan(r, float4(0.0)));
    r = n - q0 * divisor;
    float4 frac = r / divisor + n * factorError;
    q0 += float4(greaterThanEqual(frac, float4(1.0))) - float4(lessThan(frac, float4(0.0)));
    return half4(clamp(q0, 0.0, 255.0) / 255.0);
}
"

        ''' <summary>Der Kern als Faltung der drei Kaesten, ganzzahlige Gewichte, symmetrisch um die
        ''' Mitte. Gerades w: zwei Kaesten der Breite w, gegeneinander um einen Punkt versetzt, und
        ''' einer der Breite w + 1.</summary>
        Private Shared Function RasterBlurKernel(window As Integer) As Integer()
            Dim boxes As Integer()
            If (window And 1) = 1 Then
                boxes = {window, window, window}
            Else
                boxes = {window, window, window + 1}
            End If
            Dim kernel = New Integer() {1}
            For Each width In boxes
                Dim nextKernel = New Integer(kernel.Length + width - 2) {}
                For i = 0 To kernel.Length - 1
                    For j = 0 To width - 1
                        nextKernel(i + j) += kernel(i)
                    Next
                Next
                kernel = nextKernel
            Next
            Return kernel
        End Function

        ''' <summary>Weichzeichnet ein Bild auf der Karte so, wie Skia es auf dem Prozessor tut.
        ''' Nothing, wenn das Sigma zu gross ist.</summary>
        Private Shared Function RasterBlurOnGpu(gr As GRContext, image As SKImage, sigma As Single,
                                                Optional clampEdges As Boolean = False) As SKSurface
            Dim window = RasterBlurWindow(sigma)
            If window <= 1 Then
                Dim copy = NewStageSurface(gr, image.Width, image.Height)
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                    copy.Canvas.DrawImage(image, 0, 0, paint)
                End Using
                Return copy
            End If
            If Not RasterBlurSupported(sigma) Then Return Nothing
            Dim divisor = If((window And 1) = 1, window * window * window, window * window * window + window * window)
            Dim factor = Math.Round(4294967296.0 / divisor, MidpointRounding.AwayFromZero)
            If 3 * window - 1 > RasterBlurMaxTaps Then
                Return RasterBlurLargeOnGpu(gr, image, window, divisor, factor, clampEdges)
            End If
            Dim kernel = RasterBlurKernel(window)
            Dim weights = New Single(RasterBlurMaxTaps - 1) {}
            For i = 0 To kernel.Length - 1
                weights(i) = kernel(i)
            Next
            Dim effect = StageEffect("Weichzeichnen wie Skia", RasterBlurShader)
            Dim pass = Function(input As SKImage, horizontal As Boolean) As SKSurface
                           Dim u = New SKRuntimeEffectUniforms(effect)
                           u("weights") = weights
                           u("radius") = CSng((kernel.Length - 1) \ 2)
                           u("divisor") = CSng(divisor)
                           u("halfDivisor") = CSng((divisor + 1) >> 1)
                           u("factorError") = CSng((factor - 4294967296.0 / divisor) / 4294967296.0)
                           u("direction") = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
                           u("size") = New Single() {input.Width, input.Height}
                           u("clampEdges") = If(clampEdges, 1.0F, 0.0F)
                           Return DrawStage(gr, input.Width, input.Height, effect, u, ("src", input))
                       End Function
            Using across = pass(image, True)
                If across Is Nothing Then Return Nothing
                Using acrossImage = across.Snapshot()
                    Return pass(acrossImage, False)
                End Using
            End Using
        End Function

        Private Const RasterBlurShader As String = "
uniform shader src;
uniform float weights[256];
uniform float clampEdges;
uniform float radius;
uniform float divisor;
uniform float halfDivisor;
uniform float factorError;
uniform float2 direction;
uniform float2 size;
half4 main(float2 p) {
    float4 sum = float4(0.0);
    for (int i = 0; i < 256; i++) {
        float k = float(i) - radius;
        if (k > radius) break;
        float2 q = p + direction * k;
        if (clampEdges > 0.5) {
            // SKShaderTileMode.Clamp: Skia setzt den Rand vor dem Weichzeichnen fort.
            sum += weights[i] * toBytes(src.eval(clamp(q, float2(0.5), size - 0.5)));
        } else if (q.x > 0.0 && q.y > 0.0 && q.x < size.x && q.y < size.y) {
            sum += weights[i] * toBytes(src.eval(q));
        }
    }
    // Skias Division: ((sum + half) * round(2^32 / d)) >> 32. Das ist floor((sum + half) / d),
    // ausser der Quotient liegt so nah an einer ganzen Zahl, dass der Rundungsfehler des Faktors
    // ihn ueber oder unter die Grenze schiebt. Rest und Fehler werden deshalb genau gerechnet.
    float4 n = sum + halfDivisor;
    float4 q0 = floor(n / divisor);
    float4 r = n - q0 * divisor;
    q0 += float4(greaterThanEqual(r, float4(divisor))) - float4(lessThan(r, float4(0.0)));
    r = n - q0 * divisor;
    float4 frac = r / divisor + n * factorError;
    q0 += float4(greaterThanEqual(frac, float4(1.0))) - float4(lessThan(frac, float4(0.0)));
    float4 b = clamp(q0, 0.0, 255.0);
    return half4(b / 255.0);
}
"

        ' ── Rauschminderung (Gauss), Weichzeichner, Farbrauschen ─────────────────

        ''' <summary>ApplyNoiseReduction: weichzeichnen, mit Detail das Original an Kanten anteilig
        ''' zurueckmischen. Auch die negative Haelfte von "Rauschen hinzufuegen" rechnet so.</summary>
        Private Shared Function NoiseReductionOnGpu(amount As Single, Optional detail As Single = 0) As Func(Of GRContext, SKImage, SKSurface)
            Dim sigma = 0.25F + Clamp(amount, 0, 1) * 2.2F
            Dim d = Clamp(detail, 0, 1)
            Return Function(gr, image)
                       Dim blurred = RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
                       If blurred Is Nothing OrElse d <= 0 Then Return blurred
                       Try
                           Using blurImage = blurred.Snapshot()
                               Dim effect = StageEffect("Rauschen Kantenerhalt", NoiseDetailShader)
                               Dim u = New SKRuntimeEffectUniforms(effect)
                               u("detail") = d
                               Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("blur", blurImage))
                           End Using
                       Finally
                           blurred.Dispose()
                       End Try
                   End Function
        End Function

        Private Const NoiseDetailShader As String = "
uniform shader src;
uniform shader blur;
uniform float detail;
half4 main(float2 p) {
    float4 c = toBytes(src.eval(p));
    float3 cc = unpremulBytes(c);
    float3 lb = unpremulBytes(toBytes(blur.eval(p)));
    float diff = abs(cc.r - lb.r) + abs(cc.g - lb.g) + abs(cc.b - lb.b);
    float m = clamp(diff / 48.0, 0.0, 1.0) * detail;
    float3 o = float3(clampByte(lb.r + (cc.r - lb.r) * m),
                      clampByte(lb.g + (cc.g - lb.g) * m),
                      clampByte(lb.b + (cc.b - lb.b) * m));
    return writePremul(o, c.a);
}
"

        ''' <summary>ApplyImageBlur: der Weichzeichner des Panels, Rand fortgesetzt.</summary>
        Private Shared Function ImageBlurOnGpu(source As SKBitmap, amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim a = Clamp(amount, 0, 1)
            Dim sigma = Math.Min(source.Width, source.Height) * ImageBlurSigmaShare * a * a
            ' Unter einem halben Punkt laesst der Prozessor das Bild stehen; die Kopie tut dasselbe.
            If sigma < 0.5F Then sigma = 0
            If Not RasterBlurSupported(sigma) Then Return Nothing
            Return Function(gr, image) RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
        End Function

        ' ── Fuehrungsfilter gegen Rauschen (fest und angepasst, ueber mehrere Groessen) ──
        '
        ' ZWISCHENWERTE IN HALBER GLEITKOMMA, JE WERT ZWEI KANAELE. Skia legt auf der Karte keine
        ' Zielflaeche mit 32 Bit je Kanal an (gemessen), wohl aber mit 16; die reichen alle vier
        ' Kanaele unveraendert durch, auch negative Werte. Jeder Wert steht deshalb als grober Teil
        ' (11 Bit, in halber Gleitkomma exakt) plus Rest, zusammen rund 22 Bit. Die Quadrate werden
        ' um 128 zentriert, damit sie unter dem Hoechstwert der halben Gleitkomma bleiben.

        Private Const FloatShaderCommon As String = "
float2 splitValue(float v) {
    if (v == 0.0) return float2(0.0);
    float e = floor(log2(abs(v))) + 1.0;
    float st = exp2(e - 11.0);
    float hi = floor(v / st + 0.5) * st;
    return float2(hi, v - hi);
}
float joinValue(half2 t) {
    return float(t.x) + float(t.y);
}
float lumaOf(float3 c) {
    return 0.299 * c.r + 0.587 * c.g + 0.114 * c.b;
}
"

        ''' <summary>Eine Zielflaeche fuer Zwischenwerte: halbe Gleitkomma, vier Kanaele frei.</summary>
        Private Shared Function NewFloatSurface(gr As GRContext, width As Integer, height As Integer) As SKSurface
            Dim info = New SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul)
            Return If(gr Is Nothing, SKSurface.Create(info), SKSurface.Create(gr, False, info))
        End Function

        ''' <summary>Zeichnet einen Shader in eine Zielflaeche beliebiger Groesse und Art.</summary>
        Private Shared Function DrawInto(surface As SKSurface, width As Integer, height As Integer, effect As SKRuntimeEffect,
                                         uniforms As SKRuntimeEffectUniforms,
                                         ParamArray children As (Name As String, Image As SKImage)()) As SKSurface
            If surface Is Nothing Then Return Nothing
            Dim parts = New List(Of SKShader)()
            Try
                Dim childSet = New SKRuntimeEffectChildren(effect)
                For Each child In children
                    Dim part = child.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                                                    New SKSamplingOptions(SKFilterMode.Nearest))
                    parts.Add(part)
                    childSet(child.Name) = part
                Next
                Using shader = effect.ToShader(uniforms, childSet),
                      paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                    surface.Canvas.DrawRect(0, 0, width, height, paint)
                End Using
            Finally
                For Each part In parts
                    part.Dispose()
                Next
            End Try
            Return surface
        End Function

        ''' <summary>Der Fuehrungsfilter auf der Karte: ApplyGuidedNoiseReduction, mit
        ''' <paramref name="multiScale"/> ApplyMultiScaleGuidedNoiseReduction.</summary>
        Private Shared Function GuidedNoiseReductionOnGpu(amount As Single, detail As Single, adaptive As Boolean,
                                                          multiScale As Boolean) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageNoiseReduction) Then Return Nothing
            If Not multiScale Then
                Return Function(gr, image) GuidedLevelOnGpu(gr, image, amount, detail, adaptive)
            End If
            Return Function(gr, image) MultiScaleGuidedOnGpu(gr, image, Nothing, amount, detail, adaptive)
        End Function

        ''' <summary>Das angepasste Verfahren auf dem aufgefuellten Bild (ImageProcessorTransparentEdge.vb):
        ''' das Rauschprofil misst nur, wo das Original deckt.</summary>
        Private Shared Function AdaptiveGuidedOnFilledGpu(amount As Single, detail As Single, area As SKRectI) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageNoiseReduction) Then Return Nothing
            Return OnFilledGpuCovered(Function(gr, filled, original) MultiScaleGuidedOnGpu(gr, filled, original, amount, detail, True), area)
        End Function

        ''' <summary>ApplyMultiScaleGuidedNoiseReduction. <paramref name="coverage"/>: das Bild, dessen
        ''' Deckkraft sagt, wo das Rauschprofil misst, oder Nothing.</summary>
        Private Shared Function MultiScaleGuidedOnGpu(gr As GRContext, image As SKImage, coverage As SKImage,
                                                      amount As Single, detail As Single, adaptive As Boolean) As SKSurface
            Dim pyramid = New List(Of SKImage) From {image}
            Dim covers = New List(Of SKImage) From {coverage}
            Try
                For level = 1 To MultiScaleGuidedLevels
                    Dim previous = pyramid(level - 1)
                    If Math.Min(previous.Width, previous.Height) < 2 * MultiScaleGuidedMinEdge Then Exit For
                    Using half = DownsampleHalfOnGpu(gr, previous)
                        If half Is Nothing Then Exit For
                        pyramid.Add(half.Snapshot())
                    End Using
                    If coverage Is Nothing Then
                        covers.Add(Nothing)
                    Else
                        Using half = DownsampleHalfOnGpu(gr, covers(level - 1))
                            If half Is Nothing Then Return Nothing
                            covers.Add(half.Snapshot())
                        End Using
                    End If
                Next
                Dim denoised As SKSurface = Nothing
                For level = pyramid.Count - 1 To 0 Step -1
                    Dim input = pyramid(level)
                    Dim corrected As SKImage = Nothing
                    If denoised IsNot Nothing Then
                        Using denoisedImage = denoised.Snapshot()
                            Using correction = CoarseCorrectionOnGpu(gr, input, denoisedImage, pyramid(level + 1))
                                If correction Is Nothing Then Return Nothing
                                corrected = correction.Snapshot()
                            End Using
                        End Using
                        denoised.Dispose()
                        denoised = Nothing
                        input = corrected
                    End If
                    Try
                        denoised = GuidedLevelOnGpu(gr, input, If(level = 0, amount, amount * MultiScaleCoarseWeight),
                                                    detail, adaptive, covers(level))
                        If denoised Is Nothing Then Return Nothing
                    Finally
                        corrected?.Dispose()
                    End Try
                Next
                Return denoised
            Finally
                For i = 1 To pyramid.Count - 1
                    pyramid(i).Dispose()
                    If i < covers.Count Then covers(i)?.Dispose()
                Next
            End Try
        End Function

        ''' <summary>Eine Groesse des Fuehrungsfilters, wie ApplyGuidedNoiseReduction samt GuidedTile.
        ''' Die Kacheln dort haben einen Rand von zwei Radien; fuer jeden inneren Bildpunkt sind die
        ''' Fenstermittel damit dieselben wie ueber das ganze Bild, und so rechnet es die Karte.</summary>
        Private Shared Function GuidedLevelOnGpu(gr As GRContext, image As SKImage, amount As Single, detail As Single,
                                                 adaptive As Boolean, Optional coverage As SKImage = Nothing) As SKSurface
            Dim w = image.Width, h = image.Height
            Dim epsTable As Single() = Nothing
            If adaptive Then
                Dim profile = NoiseProfileOnGpu(gr, image, coverage)
                If profile IsNot Nothing Then epsTable = AdaptiveNoiseEpsilonTable(profile, amount)
            End If
            If epsTable Is Nothing Then
                epsTable = New Single(255) {}
                Array.Fill(epsTable, GuidedNoiseEpsilon(amount))
            End If

            Dim prep = StageEffect("Fuehrung vorbereiten", FloatShaderCommon & GuidedPrepShader)
            Dim box = StageEffect("Fuehrung Kastenmittel", FloatShaderCommon & GuidedBoxShader)
            Dim coef = StageEffect("Fuehrung Gerade", FloatShaderCommon & GuidedCoefShader)
            Dim apply = StageEffect("Fuehrung anwenden", FloatShaderCommon & GuidedApplyShader)

            Dim boxMean = Function(input As SKImage) As SKSurface
                              Dim pass = Function(source As SKImage, horizontal As Boolean) As SKSurface
                                             Dim u = New SKRuntimeEffectUniforms(box)
                                             u("direction") = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
                                             u("size") = New Single() {w, h}
                                             Return DrawInto(NewFloatSurface(gr, w, h), w, h, box, u, ("data", source))
                                         End Function
                              Using across = pass(input, True)
                                  If across Is Nothing Then Return Nothing
                                  Using acrossImage = across.Snapshot()
                                      Return pass(acrossImage, False)
                                  End Using
                              End Using
                          End Function

            Dim prepare = Function(mode As Single) As SKImage
                              Dim u = New SKRuntimeEffectUniforms(prep)
                              u("mode") = mode
                              Using s = DrawInto(NewFloatSurface(gr, w, h), w, h, prep, u, ("src", image))
                                  If s Is Nothing Then Return Nothing
                                  Using values = s.Snapshot()
                                      Using meanSurface = boxMean(values)
                                          Return meanSurface?.Snapshot()
                                      End Using
                                  End Using
                              End Using
                          End Function

            Using meanLuma = prepare(0.0F), meanChroma = prepare(1.0F), epsImage = EpsilonTableImage(epsTable)
                If meanLuma Is Nothing OrElse meanChroma Is Nothing Then Return Nothing
                Dim cu = New SKRuntimeEffectUniforms(coef)
                cu("texture") = GuidedDetailTexture(amount, detail)
                Using lines = DrawInto(NewFloatSurface(gr, w, h), w, h, coef, cu, ("means", meanLuma), ("eps", epsImage))
                    If lines Is Nothing Then Return Nothing
                    Using lineImage = lines.Snapshot(), meanLines = boxMean(lineImage)
                        If meanLines Is Nothing Then Return Nothing
                        Using meanLineImage = meanLines.Snapshot()
                            Dim au = New SKRuntimeEffectUniforms(apply)
                            Return DrawStage(gr, w, h, apply, au, ("src", image), ("chroma", meanChroma), ("lines", meanLineImage))
                        End Using
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Die Schwellen je Helligkeitswert als Bild 256 x 1, je Wert zwei Kanaele.</summary>
        Private Shared Function EpsilonTableImage(table As Single()) As SKImage
            Dim data(256 * 4 - 1) As Short
            Dim one = BitConverter.HalfToInt16Bits(CType(1.0F, Half))
            For i = 0 To 255
                Dim hi = CType(table(i), Half)
                data(i * 4) = BitConverter.HalfToInt16Bits(hi)
                data(i * 4 + 1) = BitConverter.HalfToInt16Bits(CType(table(i) - CSng(hi), Half))
                data(i * 4 + 3) = one
            Next
            Using bitmap = New SKBitmap(New SKImageInfo(256, 1, SKColorType.RgbaF16, SKAlphaType.Premul))
                Runtime.InteropServices.Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ''' <summary>Das Rauschprofil wie EstimateNoiseProfile: Streuung und Helligkeit je
        ''' Stichprobenblock auf der Karte, zurueckgelesen als kleines Feld, ausgewertet mit
        ''' NoiseProfileFromBlocks.</summary>
        Private Shared Function NoiseProfileOnGpu(gr As GRContext, image As SKImage, Optional coverage As SKImage = Nothing) As Single()
            Dim blocksX = image.Width \ NoiseProfileBlock
            Dim blocksY = image.Height \ NoiseProfileBlock
            If blocksX < 1 OrElse blocksY < 1 Then Return Nothing
            Dim stepSize = Math.Max(1, CInt(Math.Ceiling(Math.Sqrt(CDbl(blocksX) * blocksY / NoiseProfileMaxBlocks))))
            Dim usedX = (blocksX + stepSize - 1) \ stepSize
            Dim usedY = (blocksY + stepSize - 1) \ stepSize
            Dim effect = StageEffect("Rauschprofil Bloecke", FloatShaderCommon & NoiseBlockShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("stepPixels") = CSng(stepSize * NoiseProfileBlock)
            u("useCoverage") = If(coverage Is Nothing, 0.0F, 1.0F)
            Using stats = DrawInto(NewFloatSurface(gr, usedX, usedY), usedX, usedY, effect, u, ("src", image), ("coverage", If(coverage, image)))
                If stats Is Nothing Then Return Nothing
                Dim values = New Single(usedX * usedY * 4 - 1) {}
                Dim handle = Runtime.InteropServices.GCHandle.Alloc(values, Runtime.InteropServices.GCHandleType.Pinned)
                Try
                    If Not stats.ReadPixels(New SKImageInfo(usedX, usedY, SKColorType.RgbaF32, SKAlphaType.Premul),
                                            handle.AddrOfPinnedObject(), usedX * 16, 0, 0) Then Return Nothing
                Finally
                    handle.Free()
                End Try
                Dim sigmas = New Single(usedX * usedY - 1) {}
                Dim levels = New Byte(usedX * usedY - 1) {}
                For i = 0 To sigmas.Length - 1
                    sigmas(i) = values(i * 4) + values(i * 4 + 1)
                    levels(i) = CByte(Math.Min(255, Math.Max(0, CInt(values(i * 4 + 2)))))
                Next
                Return NoiseProfileFromBlocks(sigmas, levels)
            End Using
        End Function

        ''' <summary>DownsampleHalf auf der Karte: je vier Bildpunkte gemittelt, ganzzahlig gerundet.</summary>
        Private Shared Function DownsampleHalfOnGpu(gr As GRContext, image As SKImage) As SKSurface
            Dim hw = (image.Width + 1) \ 2, hh = (image.Height + 1) \ 2
            Dim effect = StageEffect("Halbe Groesse", DownsampleHalfShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("size") = New Single() {image.Width, image.Height}
            Return DrawStage(gr, hw, hh, effect, u, ("src", image))
        End Function

        ''' <summary>AddCoarseCorrection auf der Karte.</summary>
        Private Shared Function CoarseCorrectionOnGpu(gr As GRContext, fine As SKImage, coarseDenoised As SKImage,
                                                      coarseOriginal As SKImage) As SKSurface
            Dim effect = StageEffect("Grobe Korrektur", CoarseCorrectionShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("coarseSize") = New Single() {coarseOriginal.Width, coarseOriginal.Height}
            Return DrawStage(gr, fine.Width, fine.Height, effect, u, ("src", fine), ("den", coarseDenoised), ("orig", coarseOriginal))
        End Function

        ' Je Stichprobenblock: Streuung nach Abzug der schiefen Ebene und Helligkeit, wie in
        ' EstimateNoiseProfile. Die Werte sind um 128 verschoben summiert; Streuung und Neigung
        ' haengen davon nicht ab, die Rundungsfehler der Summen werden aber kleiner.
        ' Mit useCoverage zaehlt ein Block nur, wenn er im Bild coverage ganz deckt (NoiseBlockSkipped).
        Private Const NoiseBlockShader As String = "
uniform shader src;
uniform shader coverage;
uniform float useCoverage;
uniform float stepPixels;
half4 main(float2 p) {
    float2 origin = floor(p) * stepPixels;
    if (useCoverage > 0.5) {
        float open = 0.0;
        for (int y = 0; y < 8; y++) {
            for (int x = 0; x < 8; x++) {
                if (toBytes(coverage.eval(origin + float2(float(x) + 0.5, float(y) + 0.5))).a < 255.0) open = 1.0;
            }
        }
        if (open > 0.5) return half4(-1.0, 0.0, 0.0, 1.0);
    }
    float sum = 0.0; float sumSquares = 0.0; float sumX = 0.0; float sumY = 0.0;
    for (int y = 0; y < 8; y++) {
        for (int x = 0; x < 8; x++) {
            float v = lumaOf(unpremulBytes(toBytes(src.eval(origin + float2(float(x) + 0.5, float(y) + 0.5))))) - 128.0;
            sum += v;
            sumSquares += v * v;
            sumX += (float(x) - 3.5) * v;
            sumY += (float(y) - 3.5) * v;
        }
    }
    float variance = (sumSquares - sum * sum / 64.0 - (sumX * sumX + sumY * sumY) / 336.0) / 64.0;
    float mean = sum / 64.0 + 128.0;
    float2 s = splitValue(sqrt(max(0.0, variance)));
    return half4(half(s.x), half(s.y), half(clamp(floor(mean), 0.0, 255.0)), 1.0);
}
"

        ' mode 0: Helligkeit und ihr Quadrat (um 128 zentriert); mode 1: die beiden Farbabstaende.
        Private Const GuidedPrepShader As String = "
uniform shader src;
uniform float mode;
half4 main(float2 p) {
    float3 c = unpremulBytes(toBytes(src.eval(p)));
    float y601 = lumaOf(c);
    float2 first; float2 second;
    if (mode < 0.5) {
        first = splitValue(y601);
        second = splitValue((y601 - 128.0) * (y601 - 128.0));
    } else {
        first = splitValue(c.r - y601);
        second = splitValue(c.b - y601);
    }
    return half4(half(first.x), half(first.y), half(second.x), half(second.y));
}
"

        ' Fenstermittel mit Radius 4 in einer Richtung; am Bildrand zaehlt nur, was da ist (BoxMean).
        Private Const GuidedBoxShader As String = "
uniform shader data;
uniform float2 direction;
uniform float2 size;
half4 main(float2 p) {
    float first = 0.0; float second = 0.0; float count = 0.0;
    for (int i = -4; i <= 4; i++) {
        float2 q = p + direction * float(i);
        if (q.x > 0.0 && q.y > 0.0 && q.x < size.x && q.y < size.y) {
            half4 t = data.eval(q);
            first += joinValue(t.xy);
            second += joinValue(t.zw);
            count += 1.0;
        }
    }
    float2 a = splitValue(first / count);
    float2 b = splitValue(second / count);
    return half4(half(a.x), half(a.y), half(b.x), half(b.y));
}
"

        ' Die Gerade je Bildpunkt: a = Varianz / (Varianz + Schwelle), b = (1 - a) * Mittel. Die
        ' Schwelle nach dem Mittel, gerundet wie CInt (zur geraden Zahl), und gesenkt nach dem
        ' Detail-Regler wie in GuidedTile.
        Private Const GuidedCoefShader As String = "
uniform shader means;
uniform shader eps;
uniform float texture;
half4 main(float2 p) {
    half4 t = means.eval(p);
    float meanI = joinValue(t.xy);
    float centered = meanI - 128.0;
    float variance = max(0.0, joinValue(t.zw) - centered * centered);
    float index = clamp(roundHalfEven(meanI), 0.0, 255.0);
    float e = joinValue(eps.eval(float2(index + 0.5, 0.5)).xy);
    if (texture > 0.0 && e > 0.0) {
        float ratio = variance / e;
        e /= 1.0 + texture * ratio * ratio;
    }
    float a = variance / (variance + e);
    float2 sa = splitValue(a);
    float2 sb = splitValue((1.0 - a) * meanI);
    return half4(half(sa.x), half(sa.y), half(sb.x), half(sb.y));
}
"

        ' Die Anwendung wie im inneren Teil von GuidedTile.
        Private Const GuidedApplyShader As String = "
uniform shader src;
uniform shader chroma;
uniform shader lines;
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    float before = lumaOf(c);
    half4 l = lines.eval(p);
    float a = joinValue(l.xy);
    float after = a * before + joinValue(l.zw);
    float shift = after - before;
    half4 m = chroma.eval(p);
    float chromaR = c.r - before;
    float chromaB = c.b - before;
    float mixv = 1.0 - a;
    float newChromaR = chromaR + (joinValue(m.xy) - chromaR) * mixv;
    float newChromaB = chromaB + (joinValue(m.zw) - chromaB) * mixv;
    float newLuma = before + shift;
    float newR = newLuma + newChromaR;
    float newB = newLuma + newChromaB;
    float newG = (newLuma - 0.299 * newR - 0.114 * newB) / 0.587;
    return writePremul(float3(clampByte(newR), clampByte(newG), clampByte(newB)), b.a);
}
"

        Private Const DownsampleHalfShader As String = "
uniform shader src;
uniform float2 size;
half4 main(float2 p) {
    float2 o = floor(p) * 2.0;
    float4 s = float4(0.0);
    float n = 0.0;
    for (int dy = 0; dy < 2; dy++) {
        for (int dx = 0; dx < 2; dx++) {
            float2 q = o + float2(float(dx), float(dy));
            if (q.x < size.x && q.y < size.y) {
                float4 b = toBytes(src.eval(q + 0.5));
                s += float4(unpremulBytes(b), b.a);
                n += 1.0;
            }
        }
    }
    // (Summe + n \ 2) \ n, ganzzahlig.
    float4 r = floor((s + floor(n / 2.0)) / n + 0.0001);
    return writePremul(r.rgb, r.a);
}
"

        Private Const CoarseCorrectionShader As String = "
uniform shader src;
uniform shader den;
uniform shader orig;
uniform float2 coarseSize;
float3 diffAt(float2 c) {
    float2 q = c + 0.5;
    return unpremulBytes(toBytes(den.eval(q))) - unpremulBytes(toBytes(orig.eval(q)));
}
half4 main(float2 p) {
    float2 v = floor(p) + 0.5;
    v = v / 2.0 - 0.5;
    float2 c0 = floor(v);
    float2 t = v - c0;
    float2 a = clamp(c0, float2(0.0), coarseSize - 1.0);
    float2 b = clamp(c0 + 1.0, float2(0.0), coarseSize - 1.0);
    float3 add = diffAt(a) * (1.0 - t.x) * (1.0 - t.y) + diffAt(float2(b.x, a.y)) * t.x * (1.0 - t.y) +
                 diffAt(float2(a.x, b.y)) * (1.0 - t.x) * t.y + diffAt(b) * t.x * t.y;
    float4 f = toBytes(src.eval(p));
    float3 c = unpremulBytes(f);
    return writePremul(float3(clampByte(c.r + add.r), clampByte(c.g + add.g), clampByte(c.b + add.b)), f.a);
}
"

        ' ── Struktur und Klarheit ────────────────────────────────────────────────

        ''' <summary>ApplyStructure ueber ApplyLocalContrast: Weichzeichnung wie die
        ''' Rauschminderung mit 0,45, dann die Differenz verstaerkt zurueck.</summary>
        Private Shared Function StructureOnGpu(amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageStructure) Then Return Nothing
            Dim factor = Clamp(amount, -1, 1) * 2.4F
            Dim sigma = 0.25F + Clamp(3.6F / 8.0F, 0, 1) * 2.2F
            Return Function(gr, image)
                       Using blurred = RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
                           If blurred Is Nothing Then Return Nothing
                           Using blurImage = blurred.Snapshot()
                               Dim effect = StageEffect("Lokalkontrast", LocalContrastShader)
                               Dim u = New SKRuntimeEffectUniforms(effect)
                               u("factor") = factor
                               Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("blur", blurImage))
                           End Using
                       End Using
                   End Function
        End Function

        ' ApplyLocalContrast. Bei deckendem Bildpunkt liest der Prozessor die Weichzeichnung roh,
        ' auch wo sie am Rand teiltransparent ist; das bleibt hier so.
        Private Const LocalContrastShader As String = "
uniform shader src;
uniform shader blur;
uniform float factor;
half4 main(float2 p) {
    float4 c = toBytes(src.eval(p));
    if (c.a <= 0.0) return half4(0.0);
    float4 bl = toBytes(blur.eval(p));
    float3 cc; float3 bb;
    if (c.a >= 255.0) {
        cc = c.rgb; bb = bl.rgb;
    } else {
        cc = unpremulBytes(c);
        bb = unpremulBytes(bl);
    }
    float3 o = float3(clampByte(cc.r + (cc.r - bb.r) * factor),
                      clampByte(cc.g + (cc.g - bb.g) * factor),
                      clampByte(cc.b + (cc.b - bb.b) * factor));
    return writePremul(o, c.a);
}
"

        ''' <summary>ApplyClarity: das verkleinerte Helligkeitsraster entsteht auf der Karte, die
        ''' Geraden darauf rechnet ClarityCoefficients wie fuer den Prozessor, angewandt wird wieder
        ''' auf der Karte.</summary>
        Private Shared Function ClarityOnGpu(amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageClarity) Then Return Nothing
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return Nothing
            Dim gain = If(strength > 0, strength * ClarityPositiveGain, strength)
            Return Function(gr, image)
                       Dim width = image.Width, height = image.Height
                       Dim radius = Math.Max(1.0, Math.Min(width, height) * ClarityRadiusShare)
                       Dim factor = Math.Max(1, CInt(Math.Floor(radius / 4.0)))
                       Dim smallWidth = (width + factor - 1) \ factor
                       Dim smallHeight = (height + factor - 1) \ factor
                       Dim small = CellLumaMeansOnGpu(gr, image, factor, smallWidth, smallHeight)
                       If small Is Nothing Then Return Nothing
                       Dim coefA As Single() = Nothing, coefB As Single() = Nothing
                       ClarityCoefficients(small, smallWidth, smallHeight, Math.Max(1, CInt(Math.Round(radius / factor))), coefA, coefB)
                       Using coefImage = PairImage(coefA, coefB, smallWidth, smallHeight)
                           Dim effect = StageEffect("Klarheit", FloatShaderCommon & ClarityShader)
                           Dim u = New SKRuntimeEffectUniforms(effect)
                           u("factor") = CSng(factor)
                           u("smallSize") = New Single() {smallWidth, smallHeight}
                           u("gain") = gain
                           Return DrawStage(gr, width, height, effect, u, ("src", image), ("coef", coefImage))
                       End Using
                   End Function
        End Function

        ''' <summary>Je Feld von factor x factor Bildpunkten der Mittelwert der Helligkeit, 0 bis 1,
        ''' wie in ApplyClarity. Zurueckgelesen als kleines Feld.</summary>
        Private Shared Function CellLumaMeansOnGpu(gr As GRContext, image As SKImage, factor As Integer,
                                                   smallWidth As Integer, smallHeight As Integer) As Single()
            Using cells = CellLumaSurfaceOnGpu(gr, image, factor, smallWidth, smallHeight)
                If cells Is Nothing Then Return Nothing
                Dim values = New Single(smallWidth * smallHeight * 4 - 1) {}
                Dim handle = Runtime.InteropServices.GCHandle.Alloc(values, Runtime.InteropServices.GCHandleType.Pinned)
                Try
                    If Not cells.ReadPixels(New SKImageInfo(smallWidth, smallHeight, SKColorType.RgbaF32, SKAlphaType.Premul),
                                            handle.AddrOfPinnedObject(), smallWidth * 16, 0, 0) Then Return Nothing
                Finally
                    handle.Free()
                End Try
                Dim small = New Single(smallWidth * smallHeight - 1) {}
                For i = 0 To small.Length - 1
                    small(i) = values(i * 4) + values(i * 4 + 1)
                Next
                Return small
            End Using
        End Function

        ''' <summary>Die Feldmittel der Helligkeit als Flaeche auf der Karte (je Feld grob und Rest in
        ''' Rot und Gruen), ohne Zuruecklesen. Nothing, wenn das Feld zu gross ist oder eine Flaeche
        ''' nicht anlegbar ist.</summary>
        Private Shared Function CellLumaSurfaceOnGpu(gr As GRContext, image As SKImage, factor As Integer,
                                                     smallWidth As Integer, smallHeight As Integer) As SKSurface
            ' Zwei Durchgaenge statt einer Doppelschleife: SkSL rollt Schleifen aus, und factor mal
            ' factor Schritte waren gemessen "program is too large".
            If factor > CellLumaMaxFactor Then Return Nothing
            Dim rowsEffect = StageEffect("Feldmittel Zeilen", FloatShaderCommon & CellLumaRowsShader)
            Dim ru = New SKRuntimeEffectUniforms(rowsEffect)
            ru("factor") = CSng(factor)
            ru("size") = New Single() {image.Width, image.Height}
            Dim effect = StageEffect("Feldmittel Helligkeit", FloatShaderCommon & CellLumaShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("factor") = CSng(factor)
            u("height") = CSng(image.Height)
            Using rows = DrawInto(NewFloatSurface(gr, smallWidth, image.Height), smallWidth, image.Height, rowsEffect, ru, ("src", image)),
                  rowImage = rows?.Snapshot()
                If rowImage Is Nothing Then Return Nothing
                Return DrawInto(NewFloatSurface(gr, smallWidth, smallHeight), smallWidth, smallHeight, effect, u, ("rows", rowImage))
            End Using
        End Function

        ''' <summary>Groesster Radius der Kastenmittel der Klarheit auf der Karte, in Feldern. Aus
        ''' ClarityRadiusShare und dem Faktor des Rasters folgen hoechstens 8.</summary>
        Private Const ClarityBoxMaxRadius As Integer = 16

        ''' <summary>Die Klarheit ganz auf der Karte, auch die Geraden (ClarityCoefficients als
        ''' Shader): fuer die Anzeige im Reglerzug, die nichts zuruecklesen darf. Die Kastenmittel
        ''' summieren direkt statt laufend und in Gleitkomma; die Geraden weichen deshalb in den
        ''' letzten Stellen ab, das Bild um hoechstens eine Stufe. Der Bilddienst nimmt weiter
        ''' ClarityOnGpu (Geraden auf dem Prozessor, bytegleich zu ihm). Nothing, wenn die Groesse
        ''' des Bilds den Rahmen der Shader sprengt.</summary>
        Friend Shared Function ClarityOnGpuWithoutReadback(width As Integer, height As Integer, amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageClarity) Then Return Nothing
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return Nothing
            Dim gain = If(strength > 0, strength * ClarityPositiveGain, strength)
            Dim radius = Math.Max(1.0, Math.Min(width, height) * ClarityRadiusShare)
            Dim factor = Math.Max(1, CInt(Math.Floor(radius / 4.0)))
            Dim boxRadius = Math.Max(1, CInt(Math.Round(radius / factor)))
            If factor > CellLumaMaxFactor OrElse boxRadius > ClarityBoxMaxRadius Then Return Nothing
            Return Function(gr, image)
                       If image.Width <> width OrElse image.Height <> height Then Return Nothing
                       Dim smallWidth = (width + factor - 1) \ factor
                       Dim smallHeight = (height + factor - 1) \ factor
                       Dim box = StageEffect("Klarheit Kastenmittel", FloatShaderCommon & ClarityBoxShader)
                       Dim coef = StageEffect("Klarheit Geraden", FloatShaderCommon & ClarityCoefShader)
                       Dim pass = Function(source As SKImage, horizontal As Boolean, squareIn As Boolean) As SKSurface
                                      Dim u = New SKRuntimeEffectUniforms(box)
                                      u("direction") = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
                                      u("size") = New Single() {smallWidth, smallHeight}
                                      u("radius") = CSng(boxRadius)
                                      u("squareIn") = If(squareIn, 1.0F, 0.0F)
                                      Return DrawInto(NewFloatSurface(gr, smallWidth, smallHeight), smallWidth, smallHeight, box, u, ("data", source))
                                  End Function
                       Dim cu = New SKRuntimeEffectUniforms(coef)
                       cu("epsilon") = ClarityEdgeEpsilon
                       Using cells = CellLumaSurfaceOnGpu(gr, image, factor, smallWidth, smallHeight),
                             cellImage = cells?.Snapshot(),
                             across = If(cellImage Is Nothing, Nothing, pass(cellImage, True, True)),
                             acrossImage = across?.Snapshot(),
                             stats = If(acrossImage Is Nothing, Nothing, pass(acrossImage, False, False)),
                             statsImage = stats?.Snapshot(),
                             lines = If(statsImage Is Nothing, Nothing,
                                        DrawInto(NewFloatSurface(gr, smallWidth, smallHeight), smallWidth, smallHeight, coef, cu, ("means", statsImage))),
                             linesImage = lines?.Snapshot(),
                             linesAcross = If(linesImage Is Nothing, Nothing, pass(linesImage, True, False)),
                             linesAcrossImage = linesAcross?.Snapshot(),
                             coefSurface = If(linesAcrossImage Is Nothing, Nothing, pass(linesAcrossImage, False, False)),
                             coefImage = coefSurface?.Snapshot()
                           If coefImage Is Nothing Then Return Nothing
                           Dim effect = StageEffect("Klarheit", FloatShaderCommon & ClarityShader)
                           Dim u = New SKRuntimeEffectUniforms(effect)
                           u("factor") = CSng(factor)
                           u("smallSize") = New Single() {smallWidth, smallHeight}
                           u("gain") = gain
                           Return DrawStage(gr, width, height, effect, u, ("src", image), ("coef", coefImage))
                       End Using
                   End Function
        End Function

        ' Fenstermittel der Klarheit in einer Richtung, am Rand gekuerzt wie BoxMean. Je Feld zwei
        ' Werte (grob und Rest); mit squareIn aus dem Feldmittel I die beiden Werte I und I^2.
        Private Const ClarityBoxShader As String = "
uniform shader data;
uniform float2 direction;
uniform float2 size;
uniform float radius;
uniform float squareIn;
half4 main(float2 p) {
    float first = 0.0; float second = 0.0; float count = 0.0;
    for (int i = -16; i <= 16; i++) {
        float2 q = p + direction * float(i);
        if (abs(float(i)) <= radius && q.x > 0.0 && q.y > 0.0 && q.x < size.x && q.y < size.y) {
            half4 t = data.eval(q);
            float v1 = joinValue(t.xy);
            float v2 = squareIn > 0.5 ? v1 * v1 : joinValue(t.zw);
            first += v1;
            second += v2;
            count += 1.0;
        }
    }
    float2 a = splitValue(first / count);
    float2 b = splitValue(second / count);
    return half4(half(a.x), half(a.y), half(b.x), half(b.y));
}
"

        ' Die Geraden wie in ClarityCoefficients: a = Varianz / (Varianz + eps), b = Mittel - a Mittel.
        Private Const ClarityCoefShader As String = "
uniform shader means;
uniform float epsilon;
half4 main(float2 p) {
    half4 t = means.eval(p);
    float m = joinValue(t.xy);
    float variance = max(0.0, joinValue(t.zw) - m * m);
    float a = variance / (variance + epsilon);
    float2 sa = splitValue(a);
    float2 sb = splitValue(m - a * m);
    return half4(half(sa.x), half(sa.y), half(sb.x), half(sb.y));
}
"

        ''' <summary>Zwei Felder gleicher Groesse als ein Bild in halber Gleitkomma, je Wert zwei
        ''' Kanaele (grob und Rest).</summary>
        Private Shared Function PairImage(first As Single(), second As Single(), width As Integer, height As Integer) As SKImage
            Dim data(width * height * 4 - 1) As Short
            For i = 0 To width * height - 1
                Dim hi1 = CType(first(i), Half)
                Dim hi2 = CType(second(i), Half)
                data(i * 4) = BitConverter.HalfToInt16Bits(hi1)
                data(i * 4 + 1) = BitConverter.HalfToInt16Bits(CType(first(i) - CSng(hi1), Half))
                data(i * 4 + 2) = BitConverter.HalfToInt16Bits(hi2)
                data(i * 4 + 3) = BitConverter.HalfToInt16Bits(CType(second(i) - CSng(hi2), Half))
            Next
            Using bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul))
                Runtime.InteropServices.Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ''' <summary>Groesste Feldkante, die die beiden Durchgaenge koennen.</summary>
        Private Const CellLumaMaxFactor As Integer = 64

        ' Erster Durchgang: je Zeile die Summe der Helligkeit ueber factor Spalten, dazu die Anzahl.
        Private Const CellLumaRowsShader As String = "
uniform shader src;
uniform float factor;
uniform float2 size;
half4 main(float2 p) {
    float left = floor(p.x) * factor;
    float sum = 0.0;
    float count = 0.0;
    for (int x = 0; x < 64; x++) {
        if (float(x) >= factor) break;
        float qx = left + float(x);
        if (qx < size.x) {
            sum += lumaOf(unpremulBytes(toBytes(src.eval(float2(qx + 0.5, p.y)))));
            count += 1.0;
        }
    }
    float2 v = splitValue(sum);
    return half4(half(v.x), half(v.y), half(count), 1.0);
}
"

        ' Zweiter Durchgang: ueber factor Zeilen, dann das Mittel auf 0 bis 1.
        Private Const CellLumaShader As String = "
uniform shader rows;
uniform float factor;
uniform float height;
half4 main(float2 p) {
    float top = floor(p.y) * factor;
    float sum = 0.0;
    float count = 0.0;
    for (int y = 0; y < 64; y++) {
        if (float(y) >= factor) break;
        float qy = top + float(y);
        if (qy < height) {
            half4 t = rows.eval(float2(p.x, qy + 0.5));
            sum += joinValue(t.xy);
            count += float(t.z);
        }
    }
    float2 v = splitValue(sum / (count * 255.0));
    return half4(half(v.x), half(v.y), 0.0, 1.0);
}
"

        Private Const ClarityShader As String = "
uniform shader src;
uniform shader coef;
uniform float factor;
uniform float2 smallSize;
uniform float gain;
float2 coefAt(float2 c) {
    half4 t = coef.eval(c + 0.5);
    return float2(joinValue(t.xy), joinValue(t.zw));
}
half4 main(float2 p) {
    float2 f = clamp(floor(p) + 0.5, float2(0.0), float2(1.0e9));
    f = clamp(f / factor - 0.5, float2(0.0), smallSize - 1.0);
    float2 c0 = floor(f);
    float2 c1 = min(smallSize - 1.0, c0 + 1.0);
    float2 t = f - c0;
    float2 v00 = coefAt(c0);
    float2 v01 = coefAt(float2(c1.x, c0.y));
    float2 v10 = coefAt(float2(c0.x, c1.y));
    float2 v11 = coefAt(c1);
    float2 v = (v00 * (1.0 - t.x) + v01 * t.x) * (1.0 - t.y) + (v10 * (1.0 - t.x) + v11 * t.x) * t.y;
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    float luma = lumaOf(c) / 255.0;
    float baseLuma = v.x * luma + v.y;
    float tt = 2.0 * baseLuma - 1.0;
    float weight = max(0.0, 1.0 - tt * tt);
    float delta = (luma - baseLuma) * gain * weight * 255.0;
    return writePremul(float3(clampByte(c.r + delta), clampByte(c.g + delta), clampByte(c.b + delta)), b.a);
}
"

        ' ── Median ───────────────────────────────────────────────────────────────

        ''' <summary>ApplyMedianBlur: je Kanal der Median im Fenster (Radius 1 bis 3, am Rand
        ''' gekuerzt), auf den vormultiplizierten Bytes, Alpha bleibt. Nur Bgra8888; andere Formate
        ''' nehmen dort einen Weg ueber GetPixel.</summary>
        Private Shared Function MedianOnGpu(source As SKBitmap, amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            If source.ColorType <> SKColorType.Bgra8888 Then Return Nothing
            Dim radius = Math.Max(1, CInt(Math.Round(1 + Clamp(amount, 0, 1) * 2)))
            Return Function(gr, image)
                       Dim effect = StageEffect("Median", MedianShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("radius") = CSng(radius)
                       u("size") = New Single() {image.Width, image.Height}
                       Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image))
                   End Function
        End Function

        ' Der Wert an Stelle count \ 2 der sortierten Fensterwerte, gefunden durch Halbieren ueber
        ' die 256 Tonwerte: der kleinste Wert, bis zu dem mehr als count \ 2 Werte liegen. Das ist
        ' genau HistogramMedian, ohne Histogramm.
        Private Const MedianShader As String = "
uniform shader src;
uniform float radius;
uniform float2 size;
half4 main(float2 p) {
    float count = 0.0;
    for (int dy = -3; dy <= 3; dy++) {
        for (int dx = -3; dx <= 3; dx++) {
            float2 q = p + float2(float(dx), float(dy));
            if (abs(float(dx)) <= radius && abs(float(dy)) <= radius && q.x > 0.0 && q.y > 0.0 && q.x < size.x && q.y < size.y) count += 1.0;
        }
    }
    float mid = floor(count / 2.0);
    float3 lo = float3(0.0);
    float3 hi = float3(255.0);
    for (int step = 0; step < 8; step++) {
        float3 m = floor((lo + hi) / 2.0);
        float3 below = float3(0.0);
        for (int dy = -3; dy <= 3; dy++) {
            for (int dx = -3; dx <= 3; dx++) {
                float2 q = p + float2(float(dx), float(dy));
                if (abs(float(dx)) <= radius && abs(float(dy)) <= radius && q.x > 0.0 && q.y > 0.0 && q.x < size.x && q.y < size.y) {
                    float3 v = toBytes(src.eval(q)).rgb;
                    below += float3(lessThanEqual(v, m));
                }
            }
        }
        float3 enough = float3(greaterThan(below, float3(mid)));
        hi = mix(hi, m, enough);
        lo = mix(m + 1.0, lo, enough);
    }
    half4 c = src.eval(p);
    return half4(half3(lo / 255.0), c.a);
}
"

        ' ── Dunst entfernen ──────────────────────────────────────────────────────

        ''' <summary>ApplyDehaze: die verkleinerte Kopie (Flaechenmittel) entsteht auf der Karte, die
        ''' Schaetzung von Dunstlicht und Durchlaessigkeit rechnet DehazeTransmission wie fuer den
        ''' Prozessor, zurueckgerechnet wird auf der Karte.</summary>
        Private Shared Function DehazeOnGpu(amount As Single, Optional inputKey As String = Nothing) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Math.Max(0.0, Math.Min(1.0, CDbl(Clamp(-amount, 0, 1))))
            If strength <= 0.001 Then Return Nothing
            Dim stateKey = HazeStateKey(inputKey, "-", 0, onGpu:=True)
            Return Function(gr, image)
                       Dim cells = HazeCellGrid(image.Width, image.Height)
                       Dim lw = cells.Width, lh = cells.Height
                       If lw = 0 Then Return Nothing
                       ' Liegt der Zwischenstand fuer dieses Eingangsbild vor, liest die Stufe nichts zurueck.
                       Dim state = TakeHazeState(Of DehazeState)(stateKey)
                       If state Is Nothing Then
                           Dim lowR = New Double(lw * lh - 1) {}, lowG = New Double(lw * lh - 1) {}, lowB = New Double(lw * lh - 1) {}
                           If Not DehazeCellMeansOnGpu(gr, image, lw, lh, lowR, lowG, lowB) Then Return Nothing
                           state = BuildDehazeState(lowR, lowG, lowB, lw, lh)
                           RememberHazeState(stateKey, state)
                       End If
                       Using tImage = SingleMapImage(DehazeTransmission(state, strength), lw, lh)
                           Return DrawDehaze(gr, image, state, tImage, strength)
                       End Using
                   End Function
        End Function

        ''' <summary>Ein Feld als Bild fuer den Shader (joinValue ueber die ersten zwei Kanaele).</summary>
        Private Shared Function SingleMapImage(values As Double(), width As Integer, height As Integer) As SKImage
            Dim converted = New Single(values.Length - 1) {}
            For i = 0 To converted.Length - 1
                converted(i) = CSng(values(i))
            Next
            Return PairImage(converted, converted, width, height)
        End Function

        ''' <summary>Das Zurueckrechnen auf voller Aufloesung mit fertiger Durchlaessigkeit; auch fuer
        ''' die Kartenanzeige, die nichts zuruecklesen darf.</summary>
        Private Shared Function DrawDehaze(gr As GRContext, image As SKImage, state As DehazeState, transmission As SKImage,
                                           strength As Double) As SKSurface
            Dim effect = StageEffect("Dunst entfernen", FloatShaderCommon & DehazeShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("lowSize") = New Single() {state.Width, state.Height}
            u("size") = New Single() {image.Width, image.Height}
            u("atmosphere") = New Single() {CSng(state.AtmR), CSng(state.AtmG), CSng(state.AtmB)}
            u("floorFactor") = CSng(1.0 - (1.0 - DehazeDarkeningFloor) * strength)
            u("minTransmission") = CSng(DehazeMinTransmission)
            u("toe") = CSng(DehazeToe)
            u("shadowProtection") = CSng(DehazeShadowProtection)
            u("blackPoint") = CSng(DehazeBlackPoint * strength)
            Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("transmission", transmission))
        End Function

        Private Const DehazeCellMax As Integer = 24

        ''' <summary>Die Flaechenmittel der verkleinerten Kopie, wie Schritt 1 von ApplyDehaze:
        ''' Zellgrenzen ganzzahlig aus lx * Breite \ lw, Mittel der entmultiplizierten Bytes. Mit
        ''' <paramref name="lowOwn"/> dazu das Mittel des kleinsten Kanals je Zelle (HazeCellMeans).</summary>
        Private Shared Function DehazeCellMeansOnGpu(gr As GRContext, image As SKImage, lw As Integer, lh As Integer,
                                                     lowR As Double(), lowG As Double(), lowB As Double(),
                                                     Optional lowOwn As Double() = Nothing) As Boolean
            Dim effect = StageEffect("Dunst Zellmittel", FloatShaderCommon & DehazeCellShader)
            Dim read = Function(mode As Single) As Single()
                           Dim u = New SKRuntimeEffectUniforms(effect)
                           u("mode") = mode
                           u("size") = New Single() {image.Width, image.Height}
                           u("lowSize") = New Single() {lw, lh}
                           Using cells = DrawInto(NewFloatSurface(gr, lw, lh), lw, lh, effect, u, ("src", image))
                               If cells Is Nothing Then Return Nothing
                               Dim values = New Single(lw * lh * 4 - 1) {}
                               Dim handle = Runtime.InteropServices.GCHandle.Alloc(values, Runtime.InteropServices.GCHandleType.Pinned)
                               Try
                                   If Not cells.ReadPixels(New SKImageInfo(lw, lh, SKColorType.RgbaF32, SKAlphaType.Premul),
                                                           handle.AddrOfPinnedObject(), lw * 16, 0, 0) Then Return Nothing
                               Finally
                                   handle.Free()
                               End Try
                               Return values
                           End Using
                       End Function
            Dim first = read(0.0F)
            Dim second = read(1.0F)
            If first Is Nothing OrElse second Is Nothing Then Return False
            For i = 0 To lw * lh - 1
                lowR(i) = CDbl(first(i * 4)) + first(i * 4 + 1)
                lowG(i) = CDbl(first(i * 4 + 2)) + first(i * 4 + 3)
                lowB(i) = CDbl(second(i * 4)) + second(i * 4 + 1)
            Next
            If lowOwn IsNot Nothing Then
                Dim third = read(2.0F)
                If third Is Nothing Then Return False
                For i = 0 To lw * lh - 1
                    lowOwn(i) = CDbl(third(i * 4)) + third(i * 4 + 1)
                Next
            End If
            Return True
        End Function

        ' mode 0: Rot und Gruen, mode 1: Blau, mode 2: der kleinste Kanal; je als Mittel 0 bis 1,
        ' zwei Kanaele je Wert. Die Summen sind ganzzahlig und bleiben unter 2^24, also exakt.
        Private Const DehazeCellShader As String = "
uniform shader src;
uniform float mode;
uniform float2 size;
uniform float2 lowSize;
half4 main(float2 p) {
    float2 c = floor(p);
    float2 a = floor(c * size / lowSize + 0.0001);
    float2 b = max(a + 1.0, floor((c + 1.0) * size / lowSize + 0.0001));
    float3 sum = float3(0.0);
    float own = 0.0;
    float n = 0.0;
    for (int y = 0; y < 24; y++) {
        float qy = a.y + float(y);
        if (qy >= b.y) break;
        for (int x = 0; x < 24; x++) {
            float qx = a.x + float(x);
            if (qx >= b.x) break;
            float3 c = unpremulBytes(toBytes(src.eval(float2(qx + 0.5, qy + 0.5))));
            sum += c;
            own += min(c.r, min(c.g, c.b));
            n += 1.0;
        }
    }
    float3 m = sum / (255.0 * n);
    float2 first = splitValue(mode > 1.5 ? own / (255.0 * n) : (mode < 0.5 ? m.r : m.b));
    float2 second = splitValue(mode < 0.5 ? m.g : 0.0);
    return half4(half(first.x), half(first.y), half(second.x), half(second.y));
}
"

        Private Const DehazeShader As String = "
uniform shader src;
uniform shader transmission;
uniform float2 lowSize;
uniform float2 size;
uniform float3 atmosphere;
uniform float floorFactor;
uniform float minTransmission;
uniform float toe;
uniform float shadowProtection;
uniform float blackPoint;
float tAt(float2 c) {
    return joinValue(transmission.eval(c + 0.5).xy);
}
float channel(float value, float atm, float t, float weight) {
    float c = value / 255.0;
    float j = (c - atm) / t + atm;
    if (j < toe) j = toe * exp((j - toe) / toe);
    j = c + (j - c) * weight;
    j = max(j, c * floorFactor * (1.0 - weight));
    if (blackPoint > 0.0) {
        float k = (j - blackPoint) / (1.0 - blackPoint);
        j = k < toe ? toe * exp((k - toe) / toe) * min(1.0, j / toe) : k;
    }
    return clampByte(j * 255.0);
}
half4 main(float2 p) {
    float2 f = clamp((floor(p) + 0.5) * lowSize / size - 0.5, float2(0.0), lowSize - 1.0);
    float2 c0 = floor(f);
    float2 c1 = min(lowSize - 1.0, c0 + 1.0);
    float2 w = f - c0;
    float t = (tAt(c0) * (1.0 - w.x) + tAt(float2(c1.x, c0.y)) * w.x) * (1.0 - w.y) +
              (tAt(float2(c0.x, c1.y)) * (1.0 - w.x) + tAt(c1) * w.x) * w.y;
    t = max(minTransmission, min(1.0, t));
    float4 b = toBytes(src.eval(p));
    float3 cc = unpremulBytes(b);
    float luminance = (0.2126 * cc.r + 0.7152 * cc.g + 0.0722 * cc.b) / 255.0;
    float u = min(1.0, luminance / shadowProtection);
    float weight = u * u * (3.0 - 2.0 * u);
    float3 o = float3(channel(cc.r, atmosphere.r, t, weight), channel(cc.g, atmosphere.g, t, weight), channel(cc.b, atmosphere.b, t, weight));
    return writePremul(o, b.a);
}
"

        ' ── Gluehen, Filter "weich", Tilt-Shift, Staub und Kratzer ────────────────

        ''' <summary>ApplyImageGlow: Weichzeichnung wie die Rauschminderung mit 0,8, aufaddiert oder
        ''' abgezogen.</summary>
        Private Shared Function GlowOnGpu(amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return Nothing
            Dim sigma = 0.25F + 0.8F * 2.2F
            Dim sv = strength * 0.55F
            Return Function(gr, image)
                       Using blurred = RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
                           If blurred Is Nothing Then Return Nothing
                           Using blurImage = blurred.Snapshot()
                               Dim effect = StageEffect("Gluehen", GlowShader)
                               Dim u = New SKRuntimeEffectUniforms(effect)
                               u("sv") = sv
                               Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("blur", blurImage))
                           End Using
                       End Using
                   End Function
        End Function

        ' sv positiv: c + b * sv; negativ: c - b * |sv|. Beides ist c + b * sv.
        Private Const GlowShader As String = "
uniform shader src;
uniform shader blur;
uniform float sv;
half4 main(float2 p) {
    float4 c = toBytes(src.eval(p));
    float3 cc = unpremulBytes(c);
    float3 bb = unpremulBytes(toBytes(blur.eval(p)));
    float3 o = float3(clampByte(cc.r + bb.r * sv), clampByte(cc.g + bb.g * sv), clampByte(cc.b + bb.b * sv));
    return writePremul(o, c.a);
}
"

        ''' <summary>ApplySoftFocusBlur: die Weichzeichnung (Rauschminderung 0,3) mit der Staerke als
        ''' Deckkraft ueber das Bild gelegt. Die Mischung macht der Zeichenweg der Karte; gegen
        ''' Skias Prozessor-Mischung kann ein Kanal um eine Stufe anders runden.</summary>
        Private Shared Function SoftFocusOnGpu(strength As Single) As Func(Of GRContext, SKImage, SKSurface)
            strength = Clamp(strength, 0, 1)
            If strength <= 0 Then Return Nothing
            Dim sigma = 0.25F + 0.3F * 2.2F
            Return Function(gr, image)
                       Using blurred = RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
                           If blurred Is Nothing Then Return Nothing
                           Using blurImage = blurred.Snapshot()
                               Return OverlayOnGpu(gr, image, blurImage, ClampToByte(255 * strength))
                           End Using
                       End Using
                   End Function
        End Function

        ''' <summary>Bild, darueber ein zweites mit Deckkraft, wie canvas.DrawBitmap mit Paint-Alpha
        ''' auf dem Prozessor. Skia nimmt dafuer dort nicht die Pipeline, sondern seinen Zeilen-
        ''' Blitter fuer 32-Bit-Bilder (SkBlendARGB32 in SkBlitRow_D32.cpp, m119):
        ''' A = Deckkraft + 1, Zielgewicht aus 0xFFFF - Quellalpha * A, alles ganzzahlig und um 8 Bit
        ''' verschoben. Gemessen an 4000 Zufallsfaellen trifft der Nachbau jeden ausser Deckkraft 0,
        ''' wo Skia gar nicht zeichnet. Die Mischung in Gleitkomma lag im Mittel 0,3 Stufen daneben.</summary>
        Private Shared Function OverlayOnGpu(gr As GRContext, image As SKImage, overlay As SKImage, alpha As Byte) As SKSurface
            Dim effect = StageEffect("Ueberblenden", OverlayShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("alpha") = CSng(alpha)
            Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("overlay", overlay))
        End Function

        Private Const OverlayShader As String = "
uniform shader src;
uniform shader overlay;
uniform float alpha;
half4 main(float2 p) {
    half4 dst = src.eval(p);
    if (alpha <= 0.0) return dst;
    float4 d = toBytes(dst);
    float4 s = toBytes(overlay.eval(p));
    float scaleA = alpha + 1.0;
    float inv = 65535.0 - s.a * scaleA;
    float dstScale = floor((inv + floor(inv / 256.0)) / 256.0);
    float4 o = floor((s * scaleA + d * dstScale) / 256.0);
    return half4(min(o, float4(255.0)) / 255.0);
}
"

        ''' <summary>ApplyTiltShift: zwei Weichzeichnungen mit fortgesetztem Rand, je Bildpunkt nach
        ''' dem Abstand zum Band gemischt, auf allen vier Bytes.</summary>
        Private Shared Function TiltShiftOnGpu(source As SKBitmap, amount As Single, centerXPercent As Single, centerYPercent As Single,
                                               angleDegrees As Single, focus As Single, transition As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim a = Clamp(amount, 0, 1)
            Dim w = source.Width, h = source.Height
            Dim sigma = Math.Min(w, h) * TiltShiftSigmaShare * a
            If a <= 0 OrElse sigma < 0.5F Then Return Nothing
            If Not RasterBlurSupported(sigma) Then Return Nothing
            Dim theta = Clamp(angleDegrees, -90, 90) * CSng(Math.PI) / 180.0F
            Dim nx = CSng(Math.Sin(theta)), ny = CSng(Math.Cos(theta))
            Dim extent = Math.Max(1.0F, Math.Abs(w * nx) + Math.Abs(h * ny))
            Dim cx = w * Clamp(centerXPercent, 0, 100) / 100.0F
            Dim cy = h * Clamp(centerYPercent, 0, 100) / 100.0F
            Dim halfBand = Clamp(focus, 0, 100) / 100.0F * 0.5F
            Dim ramp = Math.Max(0.01F, Clamp(transition, 0, 100) / 100.0F * 0.5F)
            Dim midSigma = sigma * TiltShiftMidShare
            Return Function(gr, image)
                       Using full = RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
                           If full Is Nothing Then Return Nothing
                           Using mid = If(midSigma >= 0.5F, RasterBlurOnGpu(gr, image, midSigma, clampEdges:=True), Nothing)
                               Using fullImage = full.Snapshot(), midImage = If(mid IsNot Nothing, mid.Snapshot(), Nothing)
                                   Dim effect = StageEffect("Tilt-Shift", TiltShiftShader)
                                   Dim u = New SKRuntimeEffectUniforms(effect)
                                   u("normal") = New Single() {nx, ny}
                                   u("center") = New Single() {cx, cy}
                                   u("extent") = extent
                                   u("halfBand") = halfBand
                                   u("ramp") = ramp
                                   Return DrawStage(gr, w, h, effect, u, ("src", image), ("low", If(midImage, image)), ("full", fullImage))
                               End Using
                           End Using
                       End Using
                   End Function
        End Function

        Private Const TiltShiftShader As String = "
uniform shader src;
uniform shader low;
uniform shader full;
uniform float2 normal;
uniform float2 center;
uniform float extent;
uniform float halfBand;
uniform float ramp;
half4 main(float2 p) {
    float2 c = floor(p) + 0.5;
    float u = abs((c.x - center.x) * normal.x + (c.y - center.y) * normal.y) / extent;
    float t = clamp((u - halfBand) / ramp, 0.0, 1.0);
    half4 s = src.eval(p);
    if (t <= 0.0) return s;
    t = t * t * (3.0 - 2.0 * t);
    float4 f; float4 g; float k;
    if (t < 0.5) {
        f = toBytes(s); g = toBytes(low.eval(p)); k = t * 2.0;
    } else {
        f = toBytes(low.eval(p)); g = toBytes(full.eval(p)); k = (t - 0.5) * 2.0;
    }
    float4 o = float4(clampByte(f.r + (g.r - f.r) * k), clampByte(f.g + (g.g - f.g) * k),
                      clampByte(f.b + (g.b - f.b) * k), clampByte(f.a + (g.a - f.a) * k));
    return half4(o / 255.0);
}
"

        ''' <summary>ApplyDustScratches. Entfernen (nur noch aus alten Rezepten): Median, mit der
        ''' Staerke als Deckkraft darueber. Hinzufuegen: dieselben Staubkoerner und Kratzer aus
        ''' demselben Zufallsstrom, gezeichnet auf der Karte. Ihre Kanten glaettet die Karte etwas
        ''' anders als Skia auf dem Prozessor; die Koerner sind einen bis vier Punkte gross, dort
        ''' kann ein Wert sichtbar anders ausfallen.</summary>
        Private Shared Function DustScratchesOnGpu(source As SKBitmap, amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Clamp(amount, -1, 1)
            If Math.Abs(strength) <= 0.001F Then Return Nothing
            If strength < 0 Then
                Dim median = MedianOnGpu(source, -strength)
                If median Is Nothing Then Return Nothing
                Return Function(gr, image)
                           Using medianSurface = median(gr, image)
                               If medianSurface Is Nothing Then Return Nothing
                               Using medianImage = medianSurface.Snapshot()
                                   Return OverlayOnGpu(gr, image, medianImage, ClampToByte(255.0F * -strength))
                               End Using
                           End Using
                       End Function
            End If
            Dim width = source.Width, height = source.Height
            Return Function(gr, image)
                       Dim surface = NewStageSurface(gr, width, height)
                       If surface Is Nothing Then Return Nothing
                       Using copyPaint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                           surface.Canvas.DrawImage(image, 0, 0, copyPaint)
                       End Using
                       DrawDustAndScratches(surface.Canvas, width, height, strength)
                       Return surface
                   End Function
        End Function

        ' ── Farbrauschen (ApplyColorNoiseReduction) ──────────────────────────────
        '
        ' Dieselbe Laplace-Pyramide wie auf dem Prozessor: Rot und Blau gegen Gruen aus den Wurzeln
        ' des Linearlichts, je Ebene halbiert (Binomial 1-4-6-4-1, Rand gespiegelt) und wieder
        ' aufgeweitet. Was nur der Prozessor auswerten kann, kommt klein zurueck: je Ebene die
        ' 8x8-Bloecke (mittleres Quadrat, Anteil an Schwarz), ausgewertet mit derselben
        ' ChromaNoiseFromBlocks; daraus rechnen ChromaNoiseOfLevel und ChromaThresholdPow die
        ' Schwellen wie dort. Zusammengesetzt wird von grob nach fein, die feinste Ebene gleich
        ' in Bytes, mit denselben Tabellen fuer Wurzel und Rueckweg.
        '
        ' Die Stufe liegt vor der Punktkette, also ausserhalb der Sitzung der Umgebungsstufen: sie
        ' hat ihre eigene, laedt hoch und gleich wieder zurueck. Nicht bytegleich: die Ebenen liegen
        ' in halber Gleitkomma mit zwei Kanaelen je Wert (rund 22 Bit), und die Karte rundet anders.
        '
        ' Bloecke und Maske stehen skaliert auf der Karte (Quadrate mal 16, Schwarz mal 16384, beides
        ' Zweierpotenzen): sonst laegen kleine Werte der groben Ebenen im Unternormalbereich der
        ' halben Gleitkomma, und ein Block mit einem einzigen schwarzen Punkt saehe aus wie keiner.

        Private Const ChromaEnergyScale As Double = 16.0
        Private Const ChromaBlackScale As Double = 16384.0

        ''' <summary>Das Farbrauschen auf der Grafikkarte, in einer eigenen Sitzung. Nothing, wenn die
        ''' Karte nicht genommen wird (Einstellung, Groesse, Format) oder scheitert; dann rechnet
        ''' der Prozessor, wie bisher.</summary>
        ''' <param name="geometry">Nicht Nothing: die Geometrie dieses Rezepts rechnet in derselben
        ''' Sitzung vor dem Farbrauschen (ImageProcessorGpuGeometry.vb); scheitert sie, kommt Nothing.</param>
        Private Shared Function TryColorNoiseReductionOnGpu(source As SKBitmap, amount As Single,
                                                            Optional keepLuminance As Boolean = False,
                                                            Optional geometry As ImageAdjustments = Nothing,
                                                            Optional smoothSaturated As Boolean = False) As SKBitmap
            If source Is Nothing OrElse source.Width < 4 OrElse source.Height < 4 Then Return Nothing
            Dim session = GpuDetailSession.TryCreate(source)
            If session Is Nothing Then Return Nothing
            Using session
                ' Erst nach TryCreate: dort laeuft eine ausstehende Selbstpruefung, die festlegt,
                ' ob das Farbrauschen auf dieser Karte rechnet.
                Dim colorNoiseStage = ColorNoiseReductionOnGpu(amount, keepLuminance, smoothSaturated)
                If colorNoiseStage Is Nothing Then Return Nothing
                If geometry IsNot Nothing Then
                    Dim outW As Integer, outH As Integer
                    If Not GeometryFitsGpu(geometry, source.Width, source.Height, outW, outH) OrElse outW < 4 OrElse outH < 4 Then Return Nothing
                    Dim mapped = PerformanceTraceService.Measure("Pixel: Geometrie (Grafikkarte)",
                                                                 Function() session.TryApply(source, GeometryOnGpu(geometry, withBackground:=True)))
                    If Not mapped Then
                        NoteGpuFallback("Pixel: Geometrie: Lauf auf der Grafikkarte gescheitert (Fehlerdatei)")
                        Return Nothing
                    End If
                    session.NoteSize(outW, outH)
                End If
                Dim done = PerformanceTraceService.Measure("Pixel: Farbrauschen (Grafikkarte)",
                                                           Function() session.TryApply(source, colorNoiseStage))
                If Not done Then
                    NoteGpuFallback("Pixel: Farbrauschen: Lauf auf der Grafikkarte gescheitert (Fehlerdatei)")
                    Return Nothing
                End If
                ' Das Ergebnis bleibt zusaetzlich auf der Karte, wenn die Punktkette gleich darauf
                ' rechnet (TakeColorNoiseHandover): sie laedt es dann nicht noch einmal hoch.
                Dim keep = _keepColorNoiseHandover
                Dim back = PerformanceTraceService.Measure("Pixel: Zuruecklesen (Grafikkarte)", Function() session.Download(keep))
                If back Is Nothing Then
                    NoteGpuFallback("Pixel: Farbrauschen: Zuruecklesen gescheitert, rechnet auf dem Prozessor")
                ElseIf keep Then
                    Dim kept = session.TakeKeptImage()
                    If kept IsNot Nothing Then SetColorNoiseHandover(back, kept)
                End If
                Return back
            End Using
        End Function

        ''' <summary>ApplyColorNoiseReduction als Folge von Shadern; siehe Kopf des Abschnitts.
        ''' <paramref name="keepLuminance"/>: Fassung 1 (ChromaKeepLuminance) im letzten Shader;
        ''' <paramref name="smoothSaturated"/> dazu Fassung 2: vor dem letzten Shader die
        ''' Leuchtdichten je Bildpunkt (ChromaLuminancePairShader) und ihre Fenstersummen
        ''' (ChromaWindowSumShader, waagerecht und senkrecht), die der letzte Shader liest.</summary>
        Private Shared Function ColorNoiseReductionOnGpu(amount As Single,
                                                         Optional keepLuminance As Boolean = False,
                                                         Optional smoothSaturated As Boolean = False) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(GpuStageColorNoise) Then Return Nothing
            amount = Clamp(amount, 0, 1)
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       If w < 4 OrElse h < 4 Then Return Nothing
                       Dim rootSplit = StageEffect("Farbrauschen zerlegen", FloatShaderCommon & ChromaPyramidCommon & ChromaRootSplitShader)
                       Dim maskStart = StageEffect("Farbrauschen Maske", FloatShaderCommon & ChromaPyramidCommon & ChromaMaskStartShader)
                       Dim down = StageEffect("Farbrauschen halbieren", FloatShaderCommon & ChromaPyramidCommon & ChromaDownShader)
                       Dim upWide = StageEffect("Farbrauschen aufweiten", FloatShaderCommon & ChromaPyramidCommon & ChromaUpWideShader)
                       Dim detailEffect = StageEffect("Farbrauschen Unterschied", FloatShaderCommon & ChromaPyramidCommon & ChromaUpRowsCommon & ChromaDetailShader)
                       Dim maskDown = StageEffect("Farbrauschen Maske halbieren", FloatShaderCommon & ChromaPyramidCommon & ChromaMaskDownShader)
                       Dim combine = StageEffect("Farbrauschen zusammensetzen", FloatShaderCommon & ChromaPyramidCommon & ChromaUpRowsCommon & ChromaCombineShader)
                       Dim final = StageEffect("Farbrauschen Bytes", FloatShaderCommon & ChromaPyramidCommon & ChromaUpRowsCommon & ChromaKeepLuminanceShader & ChromaFinalShader)

                       Dim planes As New List(Of SKImage)()
                       Dim details As New List(Of SKImage)()
                       Dim measured As New List(Of Double)()
                       Dim mask As SKImage = Nothing
                       Dim result As SKImage = Nothing
                       Using roots = EpsilonTableImage(ChromaToRoot.Value), bytes = ChromaByteTableImage()
                           Try
                               Dim ru = New SKRuntimeEffectUniforms(rootSplit)
                               planes.Add(DrawFloatImage(gr, w, h, rootSplit, ru, ("src", image), ("roots", roots)))
                               Dim mu = New SKRuntimeEffectUniforms(maskStart)
                               mu("blackScale") = CSng(ChromaBlackScale)
                               mask = DrawFloatImage(gr, w, h, maskStart, mu, ("src", image))
                               If planes(0) Is Nothing OrElse mask Is Nothing Then Return Nothing

                               ' Abwaerts: je Ebene die groebere, ihr Unterschied zur Ebene und die Messung.
                               Dim level = 0
                               Do While level <= ChromaLevels AndAlso planes(level).Width >= 4 AndAlso planes(level).Height >= 4
                                   Dim p = planes(level)
                                   Dim pw = p.Width, ph = p.Height
                                   Dim cw = (pw + 1) \ 2, ch = (ph + 1) \ 2
                                   Dim coarse As SKImage
                                   Using across = DrawFloatImage(gr, cw, ph, down, ChromaAxisUniforms(down, True, pw), ("plane", p))
                                       If across Is Nothing Then Return Nothing
                                       coarse = DrawFloatImage(gr, cw, ch, down, ChromaAxisUniforms(down, False, ph), ("plane", across))
                                   End Using
                                   If coarse Is Nothing Then Return Nothing
                                   planes.Add(coarse)
                                   Using upper = DrawFloatImage(gr, pw, ch, upWide, ChromaAxisUniforms(upWide, True, cw), ("plane", coarse))
                                       If upper Is Nothing Then Return Nothing
                                       Dim du = New SKRuntimeEffectUniforms(detailEffect)
                                       du("wideHeight") = CSng(ch)
                                       Dim d = DrawFloatImage(gr, pw, ph, detailEffect, du, ("plane", p), ("wide", upper))
                                       If d Is Nothing Then Return Nothing
                                       details.Add(d)
                                   End Using
                                   measured.Add(ChromaLevelNoiseOnGpu(gr, details(level), mask))
                                   If level + 1 <= ChromaLevels AndAlso cw >= 4 AndAlso ch >= 4 Then
                                       Dim mdu = New SKRuntimeEffectUniforms(maskDown)
                                       mdu("inSize") = New Single() {pw, ph}
                                       Dim nextMask = DrawFloatImage(gr, cw, ch, maskDown, mdu, ("mask", mask))
                                       mask.Dispose()
                                       mask = nextMask
                                       If mask Is Nothing Then Return Nothing
                                   End If
                                   ' Die Ebene selbst braucht niemand mehr: aufwaerts zaehlen nur ihr
                                   ' Unterschied und die groebere.
                                   p.Dispose()
                                   planes(level) = Nothing
                                   level += 1
                               Loop
                               Dim levels = details.Count
                               If levels = 0 Then Return Nothing

                               ' Die Schwellen wie auf dem Prozessor, Ebene fuer Ebene.
                               Dim thresholdPow = New Double(levels - 1) {}
                               Dim finer = 0.0, finest = 0.0
                               For l = 0 To levels - 1
                                   Dim noise = ChromaNoiseOfLevel(measured(l), finer, l)
                                   If l = 0 Then finest = noise
                                   thresholdPow(l) = ChromaThresholdPow(l, amount, noise, finest)
                                   finer = noise
                               Next

                               ' Aufwaerts: die gefilterte groebere aufweiten, den Unterschied nach der
                               ' Schwelle dazu. Die feinste Ebene geht gleich in Bytes.
                               result = planes(levels)
                               planes(levels) = Nothing
                               For l = levels - 1 To 0 Step -1
                                   Dim dw = details(l).Width, dh = details(l).Height
                                   Using coarseUp = DrawFloatImage(gr, dw, result.Height, upWide,
                                                                   ChromaAxisUniforms(upWide, True, result.Width), ("plane", result))
                                       If coarseUp Is Nothing Then Return Nothing
                                       If l = 0 Then
                                           ' Fassung 2: die Fenstersummen der Leuchtdichten; ohne
                                           ' sie liest der letzte Shader sein Kind smooth nicht.
                                           Dim sums As SKImage = Nothing
                                           Try
                                               If keepLuminance AndAlso smoothSaturated Then
                                                   Dim pairEffect = StageEffect("Farbrauschen Leuchtdichte", FloatShaderCommon & ChromaPyramidCommon & ChromaUpRowsCommon & ChromaLuminancePairShader)
                                                   Dim sumEffect = StageEffect("Farbrauschen Fenster", FloatShaderCommon & ChromaPyramidCommon & ChromaWindowSumShader)
                                                   Dim pu = New SKRuntimeEffectUniforms(pairEffect)
                                                   pu("wideHeight") = CSng(coarseUp.Height)
                                                   pu("tPow") = CSng(thresholdPow(0))
                                                   ' Die Paare braucht nach der waagrechten Summe
                                                   ' niemand mehr: sie gehen vor der senkrechten,
                                                   ' sonst lebten drei volle Bilder zugleich.
                                                   Dim across As SKImage = Nothing
                                                   Try
                                                       Using pairs = DrawFloatImage(gr, w, h, pairEffect, pu, ("src", image), ("roots", roots),
                                                                                    ("wide", coarseUp), ("detail", details(0)))
                                                           If pairs Is Nothing Then Return Nothing
                                                           across = DrawFloatImage(gr, w, h, sumEffect, ChromaAxisUniforms(sumEffect, True, w), ("pairs", pairs))
                                                       End Using
                                                       If across Is Nothing Then Return Nothing
                                                       sums = DrawFloatImage(gr, w, h, sumEffect, ChromaAxisUniforms(sumEffect, False, h), ("pairs", across))
                                                   Finally
                                                       across?.Dispose()
                                                   End Try
                                                   If sums Is Nothing Then Return Nothing
                                               End If
                                               Dim fu = New SKRuntimeEffectUniforms(final)
                                               fu("wideHeight") = CSng(coarseUp.Height)
                                               fu("tPow") = CSng(thresholdPow(0))
                                               fu("keepLuminance") = If(keepLuminance, 1.0F, 0.0F)
                                               fu("smoothSaturated") = If(sums IsNot Nothing, 1.0F, 0.0F)
                                               Return DrawStage(gr, w, h, final, fu, ("src", image), ("roots", roots), ("bytes", bytes),
                                                                ("wide", coarseUp), ("detail", details(0)), ("smoothSums", If(sums, details(0))))
                                           Finally
                                               sums?.Dispose()
                                           End Try
                                       End If
                                       Dim cu = New SKRuntimeEffectUniforms(combine)
                                       cu("wideHeight") = CSng(coarseUp.Height)
                                       cu("tPow") = CSng(thresholdPow(l))
                                       Dim combined = DrawFloatImage(gr, dw, dh, combine, cu, ("wide", coarseUp), ("detail", details(l)))
                                       result.Dispose()
                                       result = combined
                                       If result Is Nothing Then Return Nothing
                                   End Using
                               Next
                               Return Nothing
                           Finally
                               For Each item In planes
                                   item?.Dispose()
                               Next
                               For Each item In details
                                   item?.Dispose()
                               Next
                               mask?.Dispose()
                               result?.Dispose()
                           End Try
                       End Using
                   End Function
        End Function

        ''' <summary>Zeichnet einen Shader in eine neue Flaeche fuer Zwischenwerte und liefert ihr Bild.</summary>
        Private Shared Function DrawFloatImage(gr As GRContext, width As Integer, height As Integer, effect As SKRuntimeEffect,
                                               uniforms As SKRuntimeEffectUniforms,
                                               ParamArray children As (Name As String, Image As SKImage)()) As SKImage
            Using surface = DrawInto(NewFloatSurface(gr, width, height), width, height, effect, uniforms, children)
                If surface Is Nothing Then Return Nothing
                Return surface.Snapshot()
            End Using
        End Function

        ''' <summary>Richtung und Laenge der Eingabe entlang dieser Richtung fuer die Shader, die
        ''' entlang einer Achse halbieren oder aufweiten.</summary>
        Private Shared Function ChromaAxisUniforms(effect As SKRuntimeEffect, horizontal As Boolean, inLength As Integer) As SKRuntimeEffectUniforms
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("direction") = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
            u("inLength") = CSng(inLength)
            Return u
        End Function

        ''' <summary>Die Messung einer Ebene: Bloecke auf der Karte, zurueckgelesen als kleines Feld
        ''' und ausgewertet wie ChromaLevelNoise.</summary>
        Private Shared Function ChromaLevelNoiseOnGpu(gr As GRContext, detail As SKImage, mask As SKImage) As Double
            Dim bw = detail.Width \ ChromaBlock, bh = detail.Height \ ChromaBlock
            If bw <= 0 OrElse bh <= 0 Then Return -1
            Dim effect = StageEffect("Farbrauschen Bloecke", FloatShaderCommon & ChromaPyramidCommon & ChromaBlockShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("energyScale") = CSng(ChromaEnergyScale)
            Using stats = DrawInto(NewFloatSurface(gr, bw, bh), bw, bh, effect, u, ("detail", detail), ("mask", mask))
                If stats Is Nothing Then Throw New InvalidOperationException("Zielflaeche auf der Grafikkarte nicht anlegbar.")
                Dim values = New Single(bw * bh * 4 - 1) {}
                Dim handle = Runtime.InteropServices.GCHandle.Alloc(values, Runtime.InteropServices.GCHandleType.Pinned)
                Try
                    If Not stats.ReadPixels(New SKImageInfo(bw, bh, SKColorType.RgbaF32, SKAlphaType.Premul),
                                            handle.AddrOfPinnedObject(), bw * 16, 0, 0) Then
                        Throw New InvalidOperationException("Zuruecklesen der Bloecke von der Grafikkarte gescheitert.")
                    End If
                Finally
                    handle.Free()
                End Try
                Dim energy = New Double(bw * bh - 1) {}
                Dim black = New Double(bw * bh - 1) {}
                For i = 0 To energy.Length - 1
                    Dim e = CDbl(values(i * 4)) + values(i * 4 + 1)
                    energy(i) = If(e < 0, -1.0, e / (ChromaEnergyScale * ChromaBlock * ChromaBlock))
                    black(i) = values(i * 4 + 2) / ChromaBlackScale
                Next
                Return ChromaNoiseFromBlocks(energy, black)
            End Using
        End Function

        ''' <summary>Der Rueckweg aus der Wurzel (ChromaToByte) als Bild ChromaBackSize + 1 x 1,
        ''' der Wert im Rotkanal.</summary>
        Private Shared Function ChromaByteTableImage() As SKImage
            Dim table = ChromaToByte.Value
            Dim data = New Byte(table.Length * 4 - 1) {}
            For i = 0 To table.Length - 1
                data(i * 4) = table(i)
                data(i * 4 + 3) = 255
            Next
            Using bitmap = New SKBitmap(New SKImageInfo(table.Length, 1, SKColorType.Rgba8888, SKAlphaType.Premul))
                Runtime.InteropServices.Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ' Gemeinsam: Spiegeln am Rand wie MirrorIndex, ein Wertepaar (Rot, Blau) in vier Kanaelen.
        Private Const ChromaPyramidCommon As String = "
float mirrorIndex(float v, float n) {
    v = abs(v);
    if (v >= n) v = 2.0 * n - 2.0 - v;
    return clamp(v, 0.0, n - 1.0);
}
half4 packPair(float2 v) {
    float2 a = splitValue(v.x);
    float2 b = splitValue(v.y);
    return half4(half(a.x), half(a.y), half(b.x), half(b.y));
}
float2 unpackPair(half4 t) {
    return float2(joinValue(t.xy), joinValue(t.zw));
}
"

        ' Der senkrechte Teil des Aufweitens (ChromaUpRow), aus dem waagerecht aufgeweiteten Bild
        ' wide mit der Hoehe wideHeight der groeberen Ebene.
        Private Const ChromaUpRowsCommon As String = "
uniform shader wide;
uniform float wideHeight;
float2 upVertical(float2 p) {
    float y = floor(p.y);
    float c = floor(y / 2.0);
    float x = floor(p.x) + 0.5;
    if (y - 2.0 * c < 0.5) {
        half4 t0 = wide.eval(float2(x, mirrorIndex(c - 1.0, wideHeight) + 0.5));
        half4 t1 = wide.eval(float2(x, mirrorIndex(c, wideHeight) + 0.5));
        half4 t2 = wide.eval(float2(x, mirrorIndex(c + 1.0, wideHeight) + 0.5));
        return 0.125 * unpackPair(t0) + 0.75 * unpackPair(t1) + 0.125 * unpackPair(t2);
    }
    half4 u0 = wide.eval(float2(x, mirrorIndex(c, wideHeight) + 0.5));
    half4 u1 = wide.eval(float2(x, mirrorIndex(c + 1.0, wideHeight) + 0.5));
    return 0.5 * (unpackPair(u0) + unpackPair(u1));
}
"

        ' Die feinste Ebene aus den Bytes: Wurzel des Linearlichts je Kanal (Tabelle), Rot und Blau
        ' gegen Gruen.
        Private Const ChromaRootSplitShader As String = "
uniform shader src;
uniform shader roots;
float rootOf(float v) {
    half4 t = roots.eval(float2(v + 0.5, 0.5));
    return joinValue(t.xy);
}
half4 main(float2 p) {
    float3 c = unpremulBytes(toBytes(src.eval(p)));
    float sr = rootOf(c.r);
    float sg = rootOf(c.g);
    float sb = rootOf(c.b);
    return packPair(float2(sr - sg, sb - sg));
}
"

        ' Die Maske der feinsten Ebene: messbar (kein Kanal ab 249) im Rotkanal, Schwarz
        ' (ein Kanal 0) skaliert im Gruenkanal.
        Private Const ChromaMaskStartShader As String = "
uniform shader src;
uniform float blackScale;
half4 main(float2 p) {
    float3 c = unpremulBytes(toBytes(src.eval(p)));
    float unclipped = (c.r < 249.0 && c.g < 249.0 && c.b < 249.0) ? 1.0 : 0.0;
    float black = (c.r == 0.0 || c.g == 0.0 || c.b == 0.0) ? blackScale : 0.0;
    return half4(half(unclipped), half(black), 0.0, 1.0);
}
"

        ' Binomial 1-4-6-4-1 entlang direction, jeder zweite Punkt (ChromaDown).
        Private Const ChromaDownShader As String = "
uniform shader plane;
uniform float2 direction;
uniform float inLength;
half4 main(float2 p) {
    float2 base = floor(p);
    float coord = dot(base, direction);
    float2 other = base * (float2(1.0) - direction);
    float2 s = float2(0.0);
    for (int k = 0; k < 5; k++) {
        float weight = (k == 2) ? 0.375 : ((k == 1 || k == 3) ? 0.25 : 0.0625);
        float index = mirrorIndex(2.0 * coord + float(k) - 2.0, inLength);
        half4 t = plane.eval(other + direction * index + 0.5);
        s += weight * unpackPair(t);
    }
    return packPair(s);
}
"

        ' Verdoppeln entlang direction (ChromaUpWide; hier nur waagerecht gebraucht).
        Private Const ChromaUpWideShader As String = "
uniform shader plane;
uniform float2 direction;
uniform float inLength;
float2 tap(float2 other, float index) {
    half4 t = plane.eval(other + direction * mirrorIndex(index, inLength) + 0.5);
    return unpackPair(t);
}
half4 main(float2 p) {
    float2 base = floor(p);
    float coord = dot(base, direction);
    float2 other = base * (float2(1.0) - direction);
    float c = floor(coord / 2.0);
    if (coord - 2.0 * c < 0.5) {
        float2 a = tap(other, c - 1.0);
        float2 b = tap(other, c);
        float2 d = tap(other, c + 1.0);
        return packPair(0.125 * a + 0.75 * b + 0.125 * d);
    }
    float2 e = tap(other, c);
    float2 f = tap(other, c + 1.0);
    return packPair(0.5 * (e + f));
}
"

        ' Der Unterschied einer Ebene zur aufgeweiteten groeberen.
        Private Const ChromaDetailShader As String = "
uniform shader plane;
half4 main(float2 p) {
    half4 t = plane.eval(p);
    float2 up = upVertical(p);
    return packPair(unpackPair(t) - up);
}
"

        ' ChromaMaskDown: 5 x 5 gespiegelt, messbar nur wenn alle es sind, Schwarz gemittelt.
        Private Const ChromaMaskDownShader As String = "
uniform shader mask;
uniform float2 inSize;
half4 main(float2 p) {
    float2 base = floor(p);
    float ok = 1.0;
    float black = 0.0;
    for (int dy = -2; dy <= 2; dy++) {
        float yy = mirrorIndex(2.0 * base.y + float(dy), inSize.y) + 0.5;
        for (int dx = -2; dx <= 2; dx++) {
            float xx = mirrorIndex(2.0 * base.x + float(dx), inSize.x) + 0.5;
            half4 t = mask.eval(float2(xx, yy));
            if (t.r < 0.5) ok = 0.0;
            black += joinValue(t.gb) / 25.0;
        }
    }
    float2 b = splitValue(black);
    return half4(half(ok), half(b.x), half(b.y), 1.0);
}
"

        ' Je 8x8-Block: Summe der Quadrate (skaliert, negativ wenn ein Punkt nicht messbar ist) und
        ' der mittlere Anteil an Schwarz (skaliert wie die Maske).
        Private Const ChromaBlockShader As String = "
uniform shader detail;
uniform shader mask;
uniform float energyScale;
half4 main(float2 p) {
    float2 origin = floor(p) * 8.0;
    float sum = 0.0;
    float dark = 0.0;
    float valid = 1.0;
    for (int y = 0; y < 8; y++) {
        for (int x = 0; x < 8; x++) {
            float2 q = origin + float2(float(x) + 0.5, float(y) + 0.5);
            half4 m = mask.eval(q);
            if (m.r < 0.5) valid = 0.0;
            dark += joinValue(m.gb);
            half4 t = detail.eval(q);
            float2 d = unpackPair(t);
            sum += d.x * d.x + d.y * d.y;
        }
    }
    float2 e = splitValue(valid > 0.5 ? sum * energyScale : -1.0);
    return half4(half(e.x), half(e.y), half(dark / 64.0), 1.0);
}
"

        ' Eine gefilterte Ebene: die aufgeweitete groebere plus der Unterschied nach der weichen
        ' Schwelle (ChromaCombineRow).
        Private Const ChromaKeepCommon As String = "
uniform float tPow;
float keepOf(float2 d) {
    float size = sqrt(d.x * d.x + d.y * d.y);
    float sizePow = size * size * size;
    return (sizePow + tPow > 0.0) ? sizePow / (sizePow + tPow) : 1.0;
}
"

        Private Const ChromaCombineShader As String = ChromaKeepCommon & "
uniform shader detail;
half4 main(float2 p) {
    half4 t = detail.eval(p);
    float2 d = unpackPair(t);
    float2 up = upVertical(p);
    return packPair(up + d * keepOf(d));
}
"

        ' Die feinste Ebene gleich in Bytes, wie der letzte Durchgang von ApplyColorNoiseReduction:
        ' Helligkeit aus der Quelle, Gruen daraus und aus den gefilterten Farbanteilen, zurueck
        ' ueber die Tabelle der Wurzel (Index gerundet wie CInt; 4096 ist ChromaBackSize).
        Private Const ChromaFinalShader As String = ChromaKeepCommon & "
uniform shader src;
uniform shader roots;
uniform shader bytes;
uniform shader detail;
float rootOf(float v) {
    half4 t = roots.eval(float2(v + 0.5, 0.5));
    return joinValue(t.xy);
}
float byteOf(float v) {
    float index = min(4096.0, roundHalfEven(v * 4096.0));
    half4 t = bytes.eval(float2(index + 0.5, 0.5));
    return floor(float(t.r) * 255.0 + 0.5);
}
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    float sr = rootOf(c.r);
    float sg = rootOf(c.g);
    float sb = rootOf(c.b);
    float luma = (sr + 2.0 * sg + sb) * 0.25;
    half4 t = detail.eval(p);
    float2 d = unpackPair(t);
    float2 f = upVertical(p) + d * keepOf(d);
    float g = luma - (f.x + f.y) * 0.25;
    float r = max(0.0, g + f.x);
    float bl = max(0.0, g + f.y);
    g = max(0.0, g);
    if (keepLuminance > 0.5) {
        float smoothed = -1.0;
        if (smoothSaturated > 0.5) {
            float2 s = unpackPair(smoothSums.eval(p));
            smoothed = s.y > 0.000000001 * 1024.0 ? s.x / s.y : 1.0;
        }
        float3 res = keepLuminanceOf(float3(sr, sg, sb), float3(r, g, bl), smoothed);
        r = res.r; g = res.g; bl = res.b;
    }
    return writePremul(float3(byteOf(r), byteOf(g), byteOf(bl)), b.a);
}
"
        ''' <summary>Fassung 2: Eingangs- und Ergebnisleuchtdichte je Bildpunkt (ChromaLuminancePair),
        ''' mit 1024 malgenommen, damit dunkle Werte in halber Gleitkomma nicht unter den
        ''' Normalbereich fallen; die Summe von 25 Werten bleibt so unter dem Hoechstwert der halben
        ''' Gleitkomma (25 * 1024 gegen 65504). Der letzte Shader braucht nur ihr Verhaeltnis. Die Zeilen bis zum
        ''' Ergebnis wie in ChromaFinalShader.</summary>
        Private Const ChromaLuminancePairShader As String = ChromaKeepCommon & "
uniform shader src;
uniform shader roots;
uniform shader detail;
float rootOf(float v) {
    half4 t = roots.eval(float2(v + 0.5, 0.5));
    return joinValue(t.xy);
}
half4 main(float2 p) {
    float3 c = unpremulBytes(toBytes(src.eval(p)));
    float sr = rootOf(c.r);
    float sg = rootOf(c.g);
    float sb = rootOf(c.b);
    float luma = (sr + 2.0 * sg + sb) * 0.25;
    half4 t = detail.eval(p);
    float2 d = unpackPair(t);
    float2 f = upVertical(p) + d * keepOf(d);
    float g = luma - (f.x + f.y) * 0.25;
    float r = max(0.0, g + f.x);
    float bl = max(0.0, g + f.y);
    g = max(0.0, g);
    float3 w = float3(0.2126, 0.7152, 0.0722);
    float3 s = float3(sr, sg, sb);
    float3 o = float3(r, g, bl);
    return packPair(float2(dot(w, s * s), dot(w, o * o)) * 1024.0);
}
"
        ''' <summary>Fassung 2: Summe eines Wertepaars ueber 2r+1 Punkte entlang einer Achse, am Rand
        ''' ueber die vorhandenen (ChromaWindowSum); r ist ChromaSmoothRadius.</summary>
        Private Shared ReadOnly ChromaWindowSumShader As String = "
uniform shader pairs;
uniform float2 direction;
uniform float inLength;
half4 main(float2 p) {
    float2 at = floor(p);
    float pos = dot(at, direction);
    float2 sum = float2(0.0);
    for (int k = -" & ChromaSmoothRadius & "; k <= " & ChromaSmoothRadius & "; k++) {
        float q = pos + float(k);
        if (q >= 0.0 && q < inLength) {
            sum += unpackPair(pairs.eval(at + 0.5 + direction * float(k)));
        }
    }
    return packPair(sum);
}
"
        ''' <summary>Eine Zahl als Gleitkomma-Literal fuer einen Shader (immer mit Punkt und Nachkommastelle).</summary>
        Private Shared Function ShaderFloat(value As Single) As String
            Return value.ToString("0.0#######", Globalization.CultureInfo.InvariantCulture)
        End Function

        ' ChromaKeepLuminance als Shader: dieselbe Rechnung auf den Wurzeln des Linearlichts, mit
        ' smoothed ab 0 auch die der satten Farben (Fassung 2, ChromaForeignShare).
        Private Shared ReadOnly ChromaKeepLuminanceShader As String = "
uniform float keepLuminance;
uniform float smoothSaturated;
uniform shader smoothSums;
float3 keepLuminanceOf(float3 src, float3 roots, float smoothed) {
    float3 w = float3(0.2126, 0.7152, 0.0722);
    float target = dot(w, src * src);
    float3 lin = roots * roots;
    float current = dot(w, lin);
    if (current > 0.000000001) {
        float factor = target / current;
        if (smoothed >= 0.0) {
            float weighted = dot(w, roots);
            float3 each = roots * (float3(weighted) - w * roots);
            float share = max(each.r, max(each.g, each.b)) / current;
            if (share > " & ShaderFloat(ChromaForeignShareFull) & ") {
                float own = max(0.0, (" & ShaderFloat(ChromaForeignShareNone) & " - share) / (" &
                ShaderFloat(ChromaForeignShareNone) & " - " & ShaderFloat(ChromaForeignShareFull) & "));
                factor = own * factor + (1.0 - own) * smoothed;
            }
        }
        lin *= factor;
    } else {
        lin = float3(target);
    }
    float highest = max(lin.r, max(lin.g, lin.b));
    if (highest > 1.0) {
        lin /= highest;
    }
    return sqrt(max(lin, float3(0.0)));
}
"

        ' ── Grobes Farbrauschen (ApplyMultiScaleDenoise) ─────────────────────────

        ''' <summary>ApplyMultiScaleDenoise: die beiden Farbdifferenzen ueber bis zu sieben Stufen
        ''' (Kastenmittel mit Radius 1 bis 64, Rand fortgesetzt) zerlegt und je Stufe geschrumpft.
        ''' Entmultipliziert wird mit derselben gemessenen Tabelle wie dort.</summary>
        Private Shared Function MultiScaleDenoiseOnGpu(strength As Single, coarse As Single) As Func(Of GRContext, SKImage, SKSurface)
            If strength <= 0.001F OrElse Not GpuStageAllowed(GpuStageColorBlotches) Then Return Nothing
            Dim steps = Math.Max(3, Math.Min(7, CInt(Math.Round(3.0 + coarse * 4.0))))
            Dim threshold = 1.0F + 19.0F * CSng(Math.Pow(strength, 1.5))
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       If w < 8 OrElse h < 8 Then Return Nothing
                       Dim prep = StageEffect("Farbstufen zerlegen", FloatShaderCommon & ChromaSplitShader)
                       Dim box = StageEffect("Farbstufen Kasten", FloatShaderCommon & ChromaBoxShader)
                       Dim shrink = StageEffect("Farbstufen schrumpfen", FloatShaderCommon & ChromaShrinkShader)
                       Dim join = StageEffect("Farbstufen zusammensetzen", FloatShaderCommon & ChromaJoinShader)
                       Using table = UnpremultiplyTableImage()
                           Dim baseline = DrawInto(NewFloatSurface(gr, w, h), w, h, prep, New SKRuntimeEffectUniforms(prep), ("src", image), ("unpremulTable", table))
                           If baseline Is Nothing Then Return Nothing
                           ' Das Ergebnis der Stufen beginnt bei null.
                           Dim result = NewFloatSurface(gr, w, h)
                           Try
                               If result Is Nothing Then Return Nothing
                               result.Canvas.Clear(SKColors.Transparent)
                               For level = 1 To steps
                                   Dim radius = CInt(Math.Pow(2, level - 1))
                                   Dim boxPass = Function(input As SKImage, horizontal As Boolean) As SKSurface
                                                     Dim u = New SKRuntimeEffectUniforms(box)
                                                     u("direction") = If(horizontal, New Single() {1, 0}, New Single() {0, 1})
                                                     u("radius") = CSng(radius)
                                                     u("size") = New Single() {w, h}
                                                     Return DrawInto(NewFloatSurface(gr, w, h), w, h, box, u, ("data", input))
                                                 End Function
                                   Dim smoothed As SKSurface
                                   Using baseImage = baseline.Snapshot()
                                       Using across = boxPass(baseImage, True)
                                           If across Is Nothing Then Return Nothing
                                           Using acrossImage = across.Snapshot()
                                               smoothed = boxPass(acrossImage, False)
                                           End Using
                                       End Using
                                       If smoothed Is Nothing Then Return Nothing
                                       Using smoothImage = smoothed.Snapshot(), resultImage = result.Snapshot()
                                           Dim su = New SKRuntimeEffectUniforms(shrink)
                                           su("threshold") = threshold
                                           Dim nextResult = DrawInto(NewFloatSurface(gr, w, h), w, h, shrink, su,
                                                                     ("baseline", baseImage), ("smoothed", smoothImage), ("result", resultImage))
                                           If nextResult Is Nothing Then smoothed.Dispose() : Return Nothing
                                           result.Dispose()
                                           result = nextResult
                                       End Using
                                   End Using
                                   baseline.Dispose()
                                   baseline = smoothed
                               Next
                               Using baseImage = baseline.Snapshot(), resultImage = result.Snapshot()
                                   Return DrawStage(gr, w, h, join, New SKRuntimeEffectUniforms(join),
                                                    ("src", image), ("unpremulTable", table), ("baseline", baseImage), ("result", resultImage))
                               End Using
                           Finally
                               baseline?.Dispose()
                               result?.Dispose()
                           End Try
                       End Using
                   End Function
        End Function

        ''' <summary>Skias gemessene Entmultiplikation (UnpremultiplyByte) als Bild 256 x 256:
        ''' Zeile Alpha, Spalte Wert, Ergebnis im Rotkanal.</summary>
        Private Shared Function UnpremultiplyTableImage() As SKImage
            Dim table = _unpremultiplyTable.Value
            Dim data = New Byte(256 * 256 * 4 - 1) {}
            For i = 0 To 256 * 256 - 1
                data(i * 4) = table(i)
                data(i * 4 + 3) = 255
            Next
            Using bitmap = New SKBitmap(New SKImageInfo(256, 256, SKColorType.Rgba8888, SKAlphaType.Premul))
                Runtime.InteropServices.Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        Private Const ChromaTableCommon As String = "
float unpremulByTable(float v, float a) {
    return floor(float(unpremulTable.eval(float2(v + 0.5, a + 0.5)).r) * 255.0 + 0.5);
}
float3 unpremulPixel(float4 b) {
    return float3(unpremulByTable(b.r, b.a), unpremulByTable(b.g, b.a), unpremulByTable(b.b, b.a));
}
"

        ' Ausgang: Cb und Cr, je zwei Kanaele.
        Private Const ChromaSplitShader As String = "
uniform shader src;
uniform shader unpremulTable;
" & ChromaTableCommon & "
half4 main(float2 p) {
    float3 c = unpremulPixel(toBytes(src.eval(p)));
    float y = 0.299 * c.r + 0.587 * c.g + 0.114 * c.b;
    float2 cb = splitValue(c.b - y);
    float2 cr = splitValue(c.r - y);
    return half4(half(cb.x), half(cb.y), half(cr.x), half(cr.y));
}
"

        ' BoxBlur: festes Fenster 2r + 1, am Rand auf den letzten Punkt geklemmt.
        Private Const ChromaBoxShader As String = "
uniform shader data;
uniform float2 direction;
uniform float radius;
uniform float2 size;
half4 main(float2 p) {
    float2 sum = float2(0.0);
    for (int i = -64; i <= 64; i++) {
        if (abs(float(i)) > radius) continue;
        half4 t = data.eval(clamp(p + direction * float(i), float2(0.5), size - 0.5));
        sum += float2(joinValue(t.xy), joinValue(t.zw));
    }
    sum /= (2.0 * radius + 1.0);
    float2 a = splitValue(sum.x);
    float2 b = splitValue(sum.y);
    return half4(half(a.x), half(a.y), half(b.x), half(b.y));
}
"

        Private Const ChromaShrinkShader As String = "
uniform shader baseline;
uniform shader smoothed;
uniform shader result;
uniform float threshold;
float shrinkValue(float x) {
    float a = abs(x);
    if (a <= threshold) return 0.0;
    if (a >= threshold * 1.5) return x;
    float soft = x - threshold * threshold / x;
    float t = (a - threshold) / (threshold * 0.5);
    return soft * (1.0 - t) + x * t;
}
half4 main(float2 p) {
    half4 b = baseline.eval(p);
    half4 s = smoothed.eval(p);
    half4 r = result.eval(p);
    float cb = joinValue(r.xy) + shrinkValue(joinValue(b.xy) - joinValue(s.xy));
    float cr = joinValue(r.zw) + shrinkValue(joinValue(b.zw) - joinValue(s.zw));
    float2 a = splitValue(cb);
    float2 c = splitValue(cr);
    return half4(half(a.x), half(a.y), half(c.x), half(c.y));
}
"

        ' Zusammensetzen wie dort: Helligkeit vom Original, Farbe aus Stufen und Rest, KlemmeByte
        ' (Math.Round, zur geraden Zahl), Premultiplizieren wie SetPixel (SkMulDiv255Round).
        Private Const ChromaJoinShader As String = "
uniform shader src;
uniform shader unpremulTable;
uniform shader baseline;
uniform shader result;
" & ChromaTableCommon & "
float premulByte(float v, float a) {
    float product = v * a + 128.0;
    return floor((product + floor(product / 256.0)) / 256.0);
}
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulPixel(b);
    float y = 0.299 * c.r + 0.587 * c.g + 0.114 * c.b;
    half4 bl = baseline.eval(p);
    half4 rs = result.eval(p);
    float cb = joinValue(rs.xy) + joinValue(bl.xy);
    float cr = joinValue(rs.zw) + joinValue(bl.zw);
    float r = y + cr;
    float bb = y + cb;
    float g = (y - 0.299 * r - 0.114 * bb) / 0.587;
    float3 o = clamp(float3(roundHalfEven(r), roundHalfEven(g), roundHalfEven(bb)), 0.0, 255.0);
    return half4(half3(float3(premulByte(o.r, b.a), premulByte(o.g, b.a), premulByte(o.b, b.a)) / 255.0), half(b.a / 255.0));
}
"

        ' ── Koernung, Rauschen hinzufuegen, Farbflecken ──────────────────────────
        '
        ' Alle drei ziehen ihren Zufall nur aus der Bildgroesse: die Koernung aus einem Ortshash
        ' (GrainNoiseAt), die beiden anderen aus System.Random mit festem Startwert. Skias
        ' Laufzeit-Shader erlauben weder Bitoperationen noch vorzeichenlose Ganzzahlen (gemessen),
        ' der Hash laesst sich dort also nicht rechnen, der Zufallsstrom ohnehin nicht. Die Felder
        ' entstehen deshalb einmal auf dem Prozessor, genau wie dort, und bleiben als Textur auf der
        ' Karte, solange die Groesse gleich bleibt. Je Wert 16 Bit Festkomma: Fehler hoechstens
        ' 1/65535 des Einheitswerts, bei der staerksten Stufe ein Tausendstel Tonstufe.

        ''' <summary>Rauschfelder eines Kontexts, je Art eines. Der Bilddienst hat seine Ablage fuer die
        ''' Sitzung, die Kartenanzeige eine je Kontext des Fensters (DisplayResidency.NoiseFields).
        ''' Nur auf dem Faden des Kontexts angefasst, im Pruefmodus auf dem rufenden.</summary>
        Friend NotInheritable Class NoiseFieldStore
            Private ReadOnly _fields As New Dictionary(Of String, SKImage)()
            Private ReadOnly _used As New HashSet(Of String)()
            Private ReadOnly _retire As Action(Of IDisposable)

            ''' <param name="retire">Wer ein Feld freigibt, das hier herausfaellt; Nothing: sofort.</param>
            Public Sub New(Optional retire As Action(Of IDisposable) = Nothing)
                _retire = retire
            End Sub

            ''' <summary>Ein Rauschfeld aus der Ablage oder frisch gebaut.</summary>
            Public Function TextureFor(gr As GRContext, kind As String, key As String, build As Func(Of SKImage)) As SKImage
                Dim slot = kind & If(gr Is Nothing, ":raster", ":gpu")
                SyncLock _fields
                    Dim existing As SKImage = Nothing
                    _used.Add(slot & "|" & key)
                    If _fields.TryGetValue(slot & "|" & key, existing) Then Return existing
                    ' Ein Feld anderer Groesse derselben Art faellt heraus.
                    For Each stale In _fields.Keys.Where(Function(k) k.StartsWith(slot & "|", StringComparison.Ordinal)).ToList()
                        Drop(stale)
                    Next
                    Dim raster = build()
                    If raster Is Nothing Then Return Nothing
                    Dim image = raster
                    If gr IsNot Nothing Then
                        image = raster.ToTextureImage(gr)
                        raster.Dispose()
                        If image Is Nothing Then Return Nothing
                    End If
                    _fields(slot & "|" & key) = image
                    Return image
                End SyncLock
            End Function

            Private Sub Drop(name As String)
                Dim image = _fields(name)
                _fields.Remove(name)
                _used.Remove(name)
                If _retire Is Nothing Then image.Dispose() Else _retire(image)
            End Sub

            ''' <summary>Gibt frei, was seit dem letzten Aufruf niemand gebraucht hat.</summary>
            Public Sub DropUnused()
                SyncLock _fields
                    For Each name In _fields.Keys.Where(Function(k) Not _used.Contains(k)).ToList()
                        Drop(name)
                    Next
                    _used.Clear()
                End SyncLock
            End Sub

            ''' <summary>Vergisst alles, ohne es freizugeben: der Kontext ist verloren.</summary>
            Public Sub Forget()
                SyncLock _fields
                    _fields.Clear()
                    _used.Clear()
                End SyncLock
            End Sub
        End Class

        Private Shared ReadOnly _noiseFields As New NoiseFieldStore()

        ''' <summary>Ein Rauschfeld aus der Ablage des Bilddiensts.</summary>
        Private Shared Function NoiseFieldTexture(gr As GRContext, kind As String, key As String,
                                                  build As Func(Of SKImage)) As SKImage
            Return _noiseFields.TextureFor(gr, kind, key, build)
        End Function

        ''' <summary>Werte -1 bis 1 als 16 Bit Festkomma, zwei Werte je Bildpunkt (Rot/Gruen und
        ''' Blau/Alpha je hohes und niedriges Byte).</summary>
        Private Shared Function NoisePairImage(width As Integer, height As Integer,
                                               fill As Action(Of Integer, Double(), Double())) As SKImage
            Dim data = New Byte(width * height * 4 - 1) {}
            ForEachRow(width, height,
                Sub(y)
                    Dim first = New Double(width - 1) {}
                    Dim second = New Double(width - 1) {}
                    fill(y, first, second)
                    For x = 0 To width - 1
                        Dim o = (y * width + x) * 4
                        Dim q1 = CInt(Math.Round((Math.Max(-1.0, Math.Min(1.0, first(x))) + 1.0) * 32767.5))
                        Dim q2 = CInt(Math.Round((Math.Max(-1.0, Math.Min(1.0, second(x))) + 1.0) * 32767.5))
                        data(o) = CByte(q1 >> 8) : data(o + 1) = CByte(q1 And 255)
                        data(o + 2) = CByte(q2 >> 8) : data(o + 3) = CByte(q2 And 255)
                    Next
                End Sub)
            Using bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                Runtime.InteropServices.Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ''' <summary>Rauschfelder aus einem System.Random-Strom, in der Reihenfolge des
        ''' Prozessorwegs: zeilenweise, je Punkt <paramref name="perPixel"/> Zuege (NextDouble mal 2
        ''' minus 1). Der Strom laesst sich nicht vorspulen, gezogen wird deshalb der Reihe nach, direkt in
        ''' die Bytes; je Bild zwei Werte, also ein Bild je zwei Zuege.</summary>
        Private Shared Function RandomStreamImages(seed As Integer, width As Integer, height As Integer,
                                                   perPixel As Integer) As SKImage()
            Dim imageCount = (perPixel + 1) \ 2
            Dim data = New Byte(imageCount - 1)() {}
            For k = 0 To imageCount - 1
                data(k) = New Byte(width * height * 4 - 1) {}
            Next
            ' Gezogen wird der Reihe nach, die Zeilen entstehen nebeneinander
            ' (ForEachRowWithRandomStream): dieselben Bytes wie die eine Schleife.
            ForEachRowWithRandomStream(seed, width, height, perPixel,
                Sub(y, values, start)
                    For x = 0 To width - 1
                        Dim o = (y * width + x) * 4
                        For d = 0 To perPixel - 1
                            Dim v = values(start + x * perPixel + d) * 2.0 - 1.0
                            Dim q = CInt(Math.Round((v + 1.0) * 32767.5))
                            Dim target = data(d \ 2)
                            Dim at = o + (d And 1) * 2
                            target(at) = CByte(q >> 8) : target(at + 1) = CByte(q And 255)
                        Next
                    Next
                End Sub)
            Dim images = New SKImage(imageCount - 1) {}
            For k = 0 To imageCount - 1
                Using bitmap = New SKBitmap(New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                    Runtime.InteropServices.Marshal.Copy(data(k), 0, bitmap.GetPixels(), data(k).Length)
                    images(k) = SKImage.FromBitmap(bitmap)
                End Using
            Next
            Return images
        End Function

        Private Const NoiseFieldCommon As String = "
float noiseValue(half2 t) {
    float q = floor(float(t.x) * 255.0 + 0.5) * 256.0 + floor(float(t.y) * 255.0 + 0.5);
    return q / 32767.5 - 1.0;
}
"

        ''' <summary>ApplyGrain, fein und strukturiert. Das Zellfeld traegt je Zelle den Kornwert und,
        ''' mit Farbe, die drei Kanalabweichungen; die Rauheit hat ein eigenes Feld je 16er-Zelle.</summary>
        Private Shared Function GrainOnGpu(source As SKBitmap, amount As Single, sizeAmount As Single,
                                           freqAmount As Single, colorAmount As Single,
                                           Optional fields As Func(Of NoiseFieldStore) = Nothing) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Clamp(amount, 0, 1)
            If strength <= 0 Then Return Nothing
            Dim textured = Not (sizeAmount <= 0 AndAlso freqAmount <= 0 AndAlso colorAmount <= 0)
            Dim cell = If(textured, 1 + CInt(Math.Round(Clamp(sizeAmount, 0, 1) * 5)), 1)
            Dim freq = If(textured, Clamp(freqAmount, 0, 1), 0.0F)
            Dim colorMix = If(textured, CDbl(Clamp(colorAmount, 0, 1)), 0.0)
            Dim colorNorm = If(colorMix <= 0, 1.0,
                               1.0 / Math.Sqrt((1.0 - colorMix) * (1.0 - colorMix) + colorMix * colorMix))
            Dim amplitude = 8.0 + strength * 34.0
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       Dim store = If(fields Is Nothing, _noiseFields, fields())
                       Dim seed = w * 397 Xor h * 151
                       Dim gridW = (w + cell - 1) \ cell, gridH = (h + cell - 1) \ cell
                       Const ModCell As Integer = 16
                       Dim modW = (w + ModCell - 1) \ ModCell, modH = (h + ModCell - 1) \ ModCell
                       Dim cells = store.TextureFor(gr, "Koernung Zellen", $"{w}x{h}:{cell}",
                           Function() NoisePairImage(gridW, gridH,
                               Sub(gy, first, second)
                                   For gx = 0 To gridW - 1
                                       Dim index = gy * gridW + gx
                                       first(gx) = GrainNoiseAt(index, seed)
                                       second(gx) = CellChannelNoise(index, 1)
                                   Next
                               End Sub))
                       Dim colors = If(colorMix <= 0, cells, store.TextureFor(gr, "Koernung Farbe", $"{w}x{h}:{cell}",
                           Function() NoisePairImage(gridW, gridH,
                               Sub(gy, first, second)
                                   For gx = 0 To gridW - 1
                                       Dim index = gy * gridW + gx
                                       first(gx) = CellChannelNoise(index, 2)
                                       second(gx) = CellChannelNoise(index, 3)
                                   Next
                               End Sub)))
                       Dim modulation = If(freq <= 0, cells, store.TextureFor(gr, "Koernung Rauheit", $"{w}x{h}",
                           Function() NoisePairImage(modW, modH,
                               Sub(my, first, second)
                                   For mx = 0 To modW - 1
                                       first(mx) = GrainNoiseAt(my * modW + mx, seed Xor &H5BF03635)
                                   Next
                               End Sub)))
                       If cells Is Nothing OrElse colors Is Nothing OrElse modulation Is Nothing Then Return Nothing
                       Dim effect = StageEffect("Koernung", NoiseFieldCommon & GrainShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("cell") = CSng(cell)
                       u("amplitude") = CSng(amplitude)
                       u("freq") = freq
                       u("colorMix") = CSng(colorMix)
                       u("colorScale") = CSng(amplitude * colorNorm)
                       Return DrawStage(gr, w, h, effect, u, ("src", image), ("cells", cells), ("colors", colors), ("modulation", modulation))
                   End Function
        End Function

        Private Const GrainShader As String = "
uniform shader src;
uniform shader cells;
uniform shader colors;
uniform shader modulation;
uniform float cell;
uniform float amplitude;
uniform float freq;
uniform float colorMix;
uniform float colorScale;
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    float2 pix = floor(p);
    float2 cellPos = floor(pix / cell + 0.0001) + 0.5;
    half4 ct = cells.eval(cellPos);
    float n = noiseValue(ct.xy);
    float amp = amplitude;
    if (freq > 0.0) {
        float m = noiseValue(modulation.eval(floor(pix / 16.0 + 0.0001) + 0.5).xy);
        amp = amplitude * (1.0 + freq * m * 0.9);
    }
    float3 o;
    if (colorMix <= 0.0) {
        float noise = n * amp;
        o = float3(clampByte(c.r + noise), clampByte(c.g + noise), clampByte(c.b + noise));
    } else {
        half4 cc = colors.eval(cellPos);
        float3 dev = float3(noiseValue(ct.zw), noiseValue(cc.xy), noiseValue(cc.zw));
        float mono = (1.0 - colorMix) * n;
        float scale = amp / amplitude * colorScale;
        o = float3(clampByte(c.r + (mono + colorMix * dev.r) * scale),
                   clampByte(c.g + (mono + colorMix * dev.g) * scale),
                   clampByte(c.b + (mono + colorMix * dev.b) * scale));
    }
    return writePremul(o, b.a);
}
"

        ''' <summary>ApplyGrainFilm (Koernung in Fassung 1): die Gitterwerte entstehen auf dem
        ''' Prozessor (GrainFilmNode, Bitoperationen kann der Shader nicht) und liegen als Textur
        ''' auf der Karte, je zwei Felder in einer; geglaettet, gewichtet und aufgetragen wird auf der
        ''' Karte. Textur A traegt die erste Lage und Rot, B Gruen und Blau, C die zweite Lage.</summary>
        Private Shared Function GrainFilmOnGpu(amount As Single, sizeAmount As Single, freqAmount As Single,
                                               colorAmount As Single,
                                               Optional fields As Func(Of NoiseFieldStore) = Nothing) As Func(Of GRContext, SKImage, SKSurface)
            If Clamp(amount, 0, 1) <= 0 OrElse Not GpuStageAllowed(GpuStageGrain) Then Return Nothing
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       Dim store = If(fields Is Nothing, _noiseFields, fields())
                       Dim plan = GrainFilmPlanFor(w, h, amount, sizeAmount, freqAmount, colorAmount)
                       Dim spacing = plan.Spacing
                       Dim lattice = Function(fieldSpacing As Double, firstSeed As UInteger, secondSeed As UInteger, kind As String) As SKImage
                                         Dim starts As Integer() = Nothing, weights As Single() = Nothing
                                         Dim nx As Integer, ny As Integer
                                         GrainFilmAxis(w, fieldSpacing, starts, weights, nx)
                                         GrainFilmAxis(h, fieldSpacing, starts, weights, ny)
                                         Dim key = $"{nx}x{ny}:{firstSeed}:{secondSeed}"
                                         ' Werte bis 3: geviertelt, damit sie in die Festkommatextur passen.
                                         Return store.TextureFor(gr, kind, key,
                                             Function() NoisePairImage(nx, ny,
                                                 Sub(j, first, second)
                                                     For i = 0 To nx - 1
                                                         first(i) = GrainFilmNode(i, j, firstSeed) / 4.0
                                                         second(i) = If(secondSeed = 0UI, 0.0, GrainFilmNode(i, j, secondSeed) / 4.0)
                                                     Next
                                                 End Sub))
                                     End Function
                       Dim latticeA = lattice(spacing, GrainFilmSeeds(0), If(plan.HasColor, GrainFilmSeeds(2), 0UI), "Koernung Fassung 1 A")
                       Dim latticeB = If(plan.HasColor, lattice(spacing, GrainFilmSeeds(3), GrainFilmSeeds(4), "Koernung Fassung 1 B"), latticeA)
                       Dim latticeC = If(plan.HasSecond, lattice(spacing * 2.0, GrainFilmSeeds(1), 0UI, "Koernung Fassung 1 C"), latticeA)
                       If latticeA Is Nothing OrElse latticeB Is Nothing OrElse latticeC Is Nothing Then Return Nothing
                       Dim effect = StageEffect("Koernung Fassung 1", NoiseFieldCommon & GrainFilmShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("spacing1") = CSng(spacing)
                       u("spacing2") = CSng(spacing * 2.0)
                       u("amplitude") = CSng(plan.Amplitude)
                       u("firstWeight") = CSng(plan.FirstWeight)
                       u("secondWeight") = CSng(plan.SecondWeight)
                       u("colorMix") = CSng(plan.ColorMix)
                       u("colorNorm") = CSng(plan.ColorNorm)
                       u("colorWeight") = CSng(plan.ColorWeight)
                       u("bellGamma") = CSng(GrainFilmBellGamma)
                       u("bellPower") = CSng(GrainFilmBellPower)
                       Return DrawStage(gr, w, h, effect, u, ("src", image), ("latA", latticeA), ("latB", latticeB), ("latC", latticeC))
                   End Function
        End Function

        ' GrainFilmAxis im Shader: die vier Gewichte einer Achse, schon auf eine Streuung von 1
        ' gebracht, und der erste Gitterpunkt. p ist die Mitte des Bildpunkts (x + 0,5).
        Private Const GrainFilmShader As String = "
uniform shader src;
uniform shader latA;
uniform shader latB;
uniform shader latC;
uniform float spacing1;
uniform float spacing2;
uniform float amplitude;
uniform float firstWeight;
uniform float secondWeight;
uniform float colorMix;
uniform float colorNorm;
uniform float colorWeight;
uniform float bellGamma;
uniform float bellPower;
float axisStart(float p, float spacing) {
    float u = spacing < 1.0 ? p - 0.5 : p / spacing;
    return floor(u + 0.0001);
}
float4 axisWeights(float p, float spacing) {
    float fine = spacing < 1.0 ? 1.0 : 0.0;
    float u = fine > 0.5 ? p - 0.5 : p / spacing;
    float t = u - floor(u + 0.0001);
    if (t < 0.0) t = 0.0;
    float t2 = t * t;
    float t3 = t2 * t;
    float4 w = float4((1.0 - t) * (1.0 - t) * (1.0 - t), 3.0 * t3 - 6.0 * t2 + 4.0,
                      -3.0 * t3 + 3.0 * t2 + 3.0 * t + 1.0, t3) / 6.0;
    float beta = fine > 0.5 ? 1.0 - spacing : 0.0;
    w = w * (1.0 - beta) + float4(0.0, beta, 0.0, 0.0);
    return w / sqrt(dot(w, w));
}
half4 latticeAt(int which, float2 q) {
    if (which == 0) return latA.eval(q);
    if (which == 1) return latB.eval(q);
    return latC.eval(q);
}
// Die beiden Felder einer Textur an der Stelle p: Summe ueber vier mal vier Gitterpunkte.
float2 fieldPair(int which, float2 p, float spacing) {
    float2 start = float2(axisStart(p.x, spacing), axisStart(p.y, spacing));
    float4 wx = axisWeights(p.x, spacing);
    float4 wy = axisWeights(p.y, spacing);
    float2 sum = float2(0.0);
    for (int b = 0; b < 4; b++) {
        float2 rowSum = float2(0.0);
        for (int a = 0; a < 4; a++) {
            half4 t = latticeAt(which, start + float2(float(a), float(b)) + 0.5);
            rowSum += wx[a] * float2(noiseValue(t.xy), noiseValue(t.zw));
        }
        sum += wy[b] * rowSum;
    }
    return sum * 4.0;
}
float grainChannel(float v, float noise, float amp) {
    float room = max(0.0, min(v, 255.0 - v));
    if (room < 0.001) return v;
    float x = clamp(noise * amp / room, -20.0, 20.0);
    return v + room * (1.0 - 2.0 / (exp(2.0 * x) + 1.0));
}
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    float2 a = fieldPair(0, p, spacing1);
    float mono = firstWeight * a.x;
    if (secondWeight != 0.0) mono += secondWeight * fieldPair(2, p, spacing2).x;
    float3 n = float3(mono);
    if (colorMix > 0.0) {
        float2 gb = fieldPair(1, p, spacing1);
        float keep = (1.0 - colorMix) * mono;
        float scale = colorMix * colorWeight;
        n = (float3(keep) + scale * float3(a.y, gb.x, gb.y)) * colorNorm;
    }
    float y = clamp((0.299 * c.r + 0.587 * c.g + 0.114 * c.b) / 255.0, 0.0, 1.0);
    float yg = pow(y, bellGamma);
    float amp = amplitude * pow(max(0.0, 4.0 * yg * (1.0 - yg)), bellPower);
    float3 o = float3(clampByte(grainChannel(c.r, n.r, amp)), clampByte(grainChannel(c.g, n.g, amp)),
                      clampByte(grainChannel(c.b, n.b, amp)));
    return writePremul(o, b.a);
}
"

        ''' <summary>ApplyAddNoise: je Kanal ein Zufallswert aus dem Strom, Zeile fuer Zeile.</summary>
        Private Shared Function AddNoiseOnGpu(amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Clamp(amount, 0, 1)
            If strength <= 0 Then Return Nothing
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       ' Beide Felder kommen aus EINEM Strom; gebaut werden sie zusammen, gehalten
                       ' einzeln.
                       Dim built As SKImage() = Nothing
                       Dim part = Function(index As Integer) As SKImage
                                      If built Is Nothing Then built = RandomStreamImages(w * 541 Xor h * 877, w, h, 3)
                                      Dim image0 = built(index)
                                      built(index) = Nothing
                                      Return image0
                                  End Function
                       Dim first = NoiseFieldTexture(gr, "Rauschen Rot Gruen", $"{w}x{h}", Function() part(0))
                       Dim second = NoiseFieldTexture(gr, "Rauschen Blau", $"{w}x{h}", Function() part(1))
                       If built IsNot Nothing Then
                           For Each leftover In built
                               leftover?.Dispose()
                           Next
                       End If
                       If first Is Nothing OrElse second Is Nothing Then Return Nothing
                       Dim effect = StageEffect("Rauschen hinzufuegen", NoiseFieldCommon & AddNoiseShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("amplitude") = CSng(strength * 72.0)
                       Return DrawStage(gr, w, h, effect, u, ("src", image), ("first", first), ("second", second))
                   End Function
        End Function

        Private Const AddNoiseShader As String = "
uniform shader src;
uniform shader first;
uniform shader second;
uniform float amplitude;
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    half4 f = first.eval(p);
    float3 noise = float3(noiseValue(f.xy), noiseValue(f.zw), noiseValue(second.eval(p).xy)) * amplitude;
    return writePremul(float3(clampByte(c.r + noise.r), clampByte(c.g + noise.g), clampByte(c.b + noise.b)), b.a);
}
"

        ''' <summary>ApplyColorNoiseAdd: Rot und Blau aus dem Strom, Gruen haelt die Helligkeit.</summary>
        Private Shared Function ColorNoiseAddOnGpu(amount As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Clamp(amount, 0, 1)
            If strength <= 0 Then Return Nothing
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       Dim field = NoiseFieldTexture(gr, "Farbflecken", $"{w}x{h}",
                                                     Function() RandomStreamImages(w * 733 Xor h * 397, w, h, 2)(0))
                       If field Is Nothing Then Return Nothing
                       Dim effect = StageEffect("Farbflecken", NoiseFieldCommon & ColorNoiseAddShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("amplitude") = CSng(strength * 48.0)
                       Return DrawStage(gr, w, h, effect, u, ("src", image), ("field", field))
                   End Function
        End Function

        Private Const ColorNoiseAddShader As String = "
uniform shader src;
uniform shader field;
uniform float amplitude;
half4 main(float2 p) {
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    half4 f = field.eval(p);
    float dr = noiseValue(f.xy) * amplitude;
    float db = noiseValue(f.zw) * amplitude;
    float dg = -(0.299 * dr + 0.114 * db) / 0.587;
    return writePremul(float3(clampByte(c.r + dr), clampByte(c.g + dg), clampByte(c.b + db)), b.a);
}
"

        ' ── Schaerfe durch Zurueckrechnen (Richardson-Lucy) ──────────────────────
        '
        ' Der Prozessor rechnet in Kacheln von DeconvolutionTileEdge Punkten mit
        ' DeconvolutionMargin Rand, und jede Kachel klemmt die Faltung an IHREM Rand. Bei bis zu 30
        ' Durchlaeufen reicht der Einfluss weiter als der Rand; das Ergebnis haengt deshalb an der
        ' Kachelung. Die Karte bildet sie nach: alle Kacheln samt Rand liegen nebeneinander in einem
        ' Feld (je Kachel ein Platz von Kante plus zweimal Rand), jeder Bildpunkt kennt aus seiner
        ' Lage Kachel und Grenzen, und ein Durchgang rechnet alle Kacheln zugleich.

        Private Shared Function DeconvolutionOnGpu(amount As Single, radiusAmount As Single, detailAmount As Single,
                                                   maskingAmount As Single,
                                                   Optional noiseLimit As Single = 0,
                                                   Optional noiseMask As Func(Of GRContext, SKImage) = Nothing) As Func(Of GRContext, SKImage, SKSurface)
            Dim gain = Math.Max(0.0F, amount) * DeconvolutionGainScale
            Dim sigma = DeconvolutionSigmaBase + Clamp(radiusAmount, 0, 1) * DeconvolutionSigmaRange
            Dim iterations = DeconvolutionMinIterations +
                             CInt(Math.Round(Clamp(detailAmount, 0, 1) * (DeconvolutionMaxIterations - DeconvolutionMinIterations)))
            Dim masking = Clamp(maskingAmount, 0, 1)
            Dim kernel = GaussianKernel(sigma)
            If kernel.Length > 16 Then Return Nothing
            Return Function(gr, image)
                       Dim w = image.Width, h = image.Height
                       If gain <= 0.0F Then
                           Dim copy = NewStageSurface(gr, w, h)
                           Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                               copy.Canvas.DrawImage(image, 0, 0, paint)
                           End Using
                           Return copy
                       End If
                       Dim slot = DeconvolutionTileEdge + 2 * DeconvolutionMargin
                       Dim tilesX = (w + DeconvolutionTileEdge - 1) \ DeconvolutionTileEdge
                       Dim tilesY = (h + DeconvolutionTileEdge - 1) \ DeconvolutionTileEdge
                       Dim atlasW = tilesX * slot, atlasH = tilesY * slot
                       Dim weights = New Single(15) {}
                       Array.Copy(kernel, weights, kernel.Length)
                       Dim tileUniforms = Sub(u As SKRuntimeEffectUniforms)
                                              u("imageSize") = New Single() {w, h}
                                              u("tileEdge") = CSng(DeconvolutionTileEdge)
                                              u("margin") = CSng(DeconvolutionMargin)
                                          End Sub
                       Dim init = StageEffect("Zurueckrechnen Anfang", FloatShaderCommon & DeconvTileCommon & DeconvInitShader)
                       Dim conv = StageEffect("Zurueckrechnen Falten", FloatShaderCommon & DeconvTileCommon & DeconvConvShader)
                       Dim final = StageEffect("Zurueckrechnen Ende", FloatShaderCommon & DeconvFinalShader)
                       Dim iu = New SKRuntimeEffectUniforms(init) : tileUniforms(iu)
                       Dim state = DrawInto(NewFloatSurface(gr, atlasW, atlasH), atlasW, atlasH, init, iu, ("src", image))
                       Try
                           If state Is Nothing Then Return Nothing
                           ' mode 0: Schaetzung waagerecht falten; 1: senkrecht falten, Verhaeltnis
                           ' bilden; 2: Verhaeltnis waagerecht falten; 3: senkrecht falten, Schaetzung
                           ' damit malnehmen.
                           Dim passOver = Function(input As SKImage, stateImage As SKImage, mode As Single) As SKSurface
                                              Dim u = New SKRuntimeEffectUniforms(conv)
                                              tileUniforms(u)
                                              u("weights") = weights
                                              u("radius") = CSng(kernel.Length \ 2)
                                              u("mode") = mode
                                              u("stepLimit") = DeconvolutionStepLimit
                                              Return DrawInto(NewFloatSurface(gr, atlasW, atlasH), atlasW, atlasH, conv, u, ("data", input), ("state", stateImage))
                                          End Function
                           For iteration = 1 To iterations
                               Using stateImage = state.Snapshot()
                                   Dim current = stateImage
                                   Dim owned As SKSurface = Nothing
                                   Try
                                       For mode = 0 To 2
                                           Dim nextSurface = passOver(current, stateImage, mode)
                                           If nextSurface Is Nothing Then Return Nothing
                                           If owned IsNot Nothing Then current.Dispose() : owned.Dispose()
                                           owned = nextSurface
                                           current = nextSurface.Snapshot()
                                       Next
                                       Dim updated = passOver(current, stateImage, 3)
                                       If updated Is Nothing Then Return Nothing
                                       state.Dispose()
                                       state = updated
                                   Finally
                                       If owned IsNot Nothing Then current.Dispose() : owned.Dispose()
                                   End Try
                               End Using
                           Next
                           Dim setFinal = Sub(fu As SKRuntimeEffectUniforms)
                                              fu("tileEdge") = CSng(DeconvolutionTileEdge)
                                              fu("margin") = CSng(DeconvolutionMargin)
                                              fu("imageSize") = New Single() {w, h}
                                              fu("gain") = gain
                                              fu("masking") = masking
                                          End Sub
                           Using stateImage = state.Snapshot()
                               If noiseLimit <= 0 Then
                                   Dim fu = New SKRuntimeEffectUniforms(final)
                                   setFinal(fu)
                                   Return DrawStage(gr, w, h, final, fu, ("src", image), ("state", stateImage))
                               End If
                               ' Mit Rauschschwelle: dieselbe Maske wie bei der Unschaerfemaske, als
                               ' Faktor auf das Gewicht nach der Maskierung, wie DeconvolutionTile.
                               Dim finalNoise = StageEffect("Zurueckrechnen Ende mit Rauschschwelle", FloatShaderCommon & DeconvFinalNoiseShader)
                               Dim nu = New SKRuntimeEffectUniforms(finalNoise)
                               setFinal(nu)
                               If noiseMask IsNot Nothing Then
                                   ' Fassung 1: die Maske vor der Punktkette, sie gehoert dem Aufrufer.
                                   Dim prepared = noiseMask(gr)
                                   If prepared Is Nothing Then Return Nothing
                                   Return DrawStage(gr, w, h, finalNoise, nu, ("src", image), ("state", stateImage), ("noise", prepared))
                               End If
                               Using maskSurface = SharpenNoiseMaskOnGpu(gr, image, noiseLimit)
                                   If maskSurface Is Nothing Then Return Nothing
                                   Using mask = maskSurface.Snapshot()
                                       Return DrawStage(gr, w, h, finalNoise, nu, ("src", image), ("state", stateImage), ("noise", mask))
                                   End Using
                               End Using
                           End Using
                       Finally
                           state?.Dispose()
                       End Try
                   End Function
        End Function

        ' Lage im Feld: Platz (Kachel), Ort darin, Grenzen der Kachel samt Rand, wie in
        ' DeconvolutionTile.
        Private Const DeconvTileCommon As String = "
uniform float2 imageSize;
uniform float tileEdge;
uniform float margin;
float2 slotOf(float2 a) {
    return floor(a / (tileEdge + 2.0 * margin));
}
float2 regionStart(float2 tile) {
    return max(float2(0.0), tile * tileEdge - margin);
}
float2 regionSize(float2 tile) {
    float2 innerEnd = min(tile * tileEdge + tileEdge, imageSize);
    return min(imageSize, innerEnd + margin) - regionStart(tile);
}
"

        ' Zustand: Schaetzung und Beobachtung (Helligkeit), je zwei Kanaele.
        Private Const DeconvInitShader As String = "
uniform shader src;
half4 main(float2 p) {
    float2 a = floor(p);
    float2 tile = slotOf(a);
    float2 local = a - tile * (tileEdge + 2.0 * margin);
    float2 size = regionSize(tile);
    if (local.x >= size.x || local.y >= size.y) return half4(0.0);
    float3 c = unpremulBytes(toBytes(src.eval(regionStart(tile) + local + 0.5)));
    float2 v = splitValue(lumaOf(c));
    return half4(half(v.x), half(v.y), half(v.x), half(v.y));
}
"

        Private Const DeconvConvShader As String = "
uniform shader data;
uniform shader state;
uniform float weights[16];
uniform float radius;
uniform float mode;
uniform float stepLimit;
half4 main(float2 p) {
    float2 a = floor(p);
    float2 tile = slotOf(a);
    float2 origin = tile * (tileEdge + 2.0 * margin);
    float2 local = a - origin;
    float2 size = regionSize(tile);
    if (local.x >= size.x || local.y >= size.y) return half4(0.0);
    float2 direction = (mode == 0.0 || mode == 2.0) ? float2(1.0, 0.0) : float2(0.0, 1.0);
    float sum = 0.0;
    for (int i = 0; i < 16; i++) {
        float k = float(i) - radius;
        if (k > radius) break;
        float2 q = clamp(local + direction * k, float2(0.0), size - 1.0);
        half4 t = data.eval(origin + q + 0.5);
        sum += weights[i] * joinValue(t.xy);
    }
    half4 s = state.eval(p);
    float estimate = joinValue(s.xy);
    float observed = joinValue(s.zw);
    float2 o;
    if (mode == 1.0) {
        o = splitValue(observed / max(0.5, sum));
    } else if (mode == 3.0) {
        float factor = min(stepLimit, max(1.0 / stepLimit, sum));
        float2 e = splitValue(min(255.0, estimate * factor));
        return half4(half(e.x), half(e.y), s.z, s.w);
    } else {
        o = splitValue(sum);
    }
    return half4(half(o.x), half(o.y), 0.0, 0.0);
}
"

        Private Const DeconvFinalShader As String = "
uniform shader src;
uniform shader state;
uniform float tileEdge;
uniform float margin;
uniform float2 imageSize;
uniform float gain;
uniform float masking;
float lumaAt(float2 q) {
    float3 v = unpremulBytes(toBytes(src.eval(clamp(q, float2(0.5), imageSize - 0.5))));
    return 0.299 * v.r + 0.587 * v.g + 0.114 * v.b;
}
half4 main(float2 p) {
    float2 a = floor(p);
    float2 tile = floor(a / tileEdge);
    float2 start = max(float2(0.0), tile * tileEdge - margin);
    float2 atlas = tile * (tileEdge + 2.0 * margin) + (a - start) + 0.5;
    half4 s = state.eval(atlas);
    float estimate = joinValue(s.xy);
    float observed = joinValue(s.zw);
    float weight = gain;
    if (masking > 0.0) {
        float edge = clamp((abs(lumaAt(p + float2(-1.0, 0.0)) - lumaAt(p + float2(1.0, 0.0))) +
                            abs(lumaAt(p + float2(0.0, -1.0)) - lumaAt(p + float2(0.0, 1.0)))) / 48.0, 0.0, 1.0);
        edge = edge * edge * (3.0 - 2.0 * edge);
        weight = gain * ((1.0 - masking) + masking * edge);
    }
    float shift = (estimate - observed) * weight;
    float4 b = toBytes(src.eval(p));
    float3 c = unpremulBytes(b);
    return writePremul(float3(clampByte(c.r + shift), clampByte(c.g + shift), clampByte(c.b + shift)), b.a);
}
"

        ''' <summary>Das Ende des Zurueckrechnens mit der Rauschmaske als drittem Kind: das Gewicht
        ''' nach der Maskierung mal dem Faktor der Maske, wie DeconvolutionTile.</summary>
        Private Shared ReadOnly DeconvFinalNoiseShader As String = BuildDeconvFinalNoiseShader()

        Private Shared Function BuildDeconvFinalNoiseShader() As String
            Const uniformAnchor As String = "uniform float masking;"
            Const shiftAnchor As String = "    float shift = (estimate - observed) * weight;"
            If Not DeconvFinalShader.Contains(uniformAnchor) OrElse Not DeconvFinalShader.Contains(shiftAnchor) Then
                Throw New InvalidOperationException("Zurueckrechnen: Ansatzstellen der Rauschmaske fehlen.")
            End If
            Return SharpenNoiseMaskCoding &
                   DeconvFinalShader.Replace(uniformAnchor, uniformAnchor & vbLf & "uniform shader noise;").
                                     Replace(shiftAnchor, "    weight = weight * decodeMask(noise.eval(p));" & vbLf & shiftAnchor)
        End Function

        ' ── Dunst hinzufuegen ────────────────────────────────────────────────────

        ''' <summary>ApplyAddedHaze: die Zellmittel entstehen auf der Karte, die Karte des
        ''' hinzugefuegten Dunstes rechnet AddedHazeMap wie fuer den Prozessor, gemischt wird auf der
        ''' Karte. Die Farbe des Schleiers je nach Fassung (<paramref name="hazeModel"/>) kommt aus
        ''' AddedHazeMap und geht als Uniform "veil" an den Shader.</summary>
        Private Shared Function HazeOnGpu(amount As Single, hazeModel As Integer,
                                          Optional inputKey As String = Nothing) As Func(Of GRContext, SKImage, SKSurface)
            Dim strength = Math.Max(0.0, Math.Min(1.0, CDbl(Clamp(amount, -1, 1))))
            If strength <= 0.001 OrElse Not GpuStageAllowed(GpuStageHaze) Then Return Nothing
            Dim stateKey = HazeStateKey(inputKey, "+", hazeModel, onGpu:=True)
            Return Function(gr, image)
                       Dim cells = HazeCellGrid(image.Width, image.Height)
                       Dim lw = cells.Width, lh = cells.Height
                       If lw = 0 Then Return Nothing
                       Dim count = lw * lh
                       ' Liegt der Zwischenstand fuer dieses Eingangsbild vor, liest die Stufe nichts zurueck.
                       Dim state = TakeHazeState(Of AddedHazeState)(stateKey)
                       If state Is Nothing Then
                           Dim lowR = New Double(count - 1) {}, lowG = New Double(count - 1) {}, lowB = New Double(count - 1) {}
                           Dim lowOwn = New Double(count - 1) {}
                           If Not DehazeCellMeansOnGpu(gr, image, lw, lh, lowR, lowG, lowB, lowOwn) Then Return Nothing
                           state = BuildAddedHazeState(lowR, lowG, lowB, lowOwn, lw, lh, hazeModel)
                           RememberHazeState(stateKey, state)
                       End If
                       Using mapImage = SingleMapImage(state.Map, state.Width, state.Height)
                           Return DrawAddedHaze(gr, image, state, mapImage, strength)
                       End Using
                   End Function
        End Function

        ''' <summary>Das Mischen auf voller Aufloesung mit fertiger Karte; auch fuer die Kartenanzeige,
        ''' die nichts zuruecklesen darf.</summary>
        Private Shared Function DrawAddedHaze(gr As GRContext, image As SKImage, state As AddedHazeState, map As SKImage,
                                              strength As Double) As SKSurface
            Dim effect = StageEffect("Dunst", FloatShaderCommon & HazeShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("lowSize") = New Single() {state.Width, state.Height}
            u("size") = New Single() {image.Width, image.Height}
            u("veil") = New Single() {CSng(state.Veil(0)), CSng(state.Veil(1)), CSng(state.Veil(2))}
            u("lightFactor") = CSng(state.LightFactor)
            u("amountPow") = CSng(Math.Pow(strength, AddedHazeExponent))
            u("strength") = CSng(strength)
            u("hazeFloor") = CSng(AddedHazeFloor)
            u("hazeScale") = CSng(AddedHazeScale)
            u("ceiling") = CSng(AddedHazeCeiling)
            u("greying") = CSng(AddedHazeGreying)
            u("power") = CSng(AddedHazePower)
            Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("hazeMap", map))
        End Function

        Private Const HazeShader As String = "
uniform shader src;
uniform shader hazeMap;
uniform float2 lowSize;
uniform float2 size;
uniform float3 veil;
uniform float lightFactor;
uniform float amountPow;
uniform float strength;
uniform float hazeFloor;
uniform float hazeScale;
uniform float ceiling;
uniform float greying;
uniform float power;
float mapAt(float2 c) {
    return joinValue(hazeMap.eval(c + 0.5).xy);
}
float back(float u) {
    return clampByte(pow(clamp(u, 0.0, 1.0), 1.0 / power) * 255.0);
}
half4 main(float2 p) {
    float2 f = clamp((floor(p) + 0.5) * lowSize / size - 0.5, float2(0.0), lowSize - 1.0);
    float2 c0 = floor(f);
    float2 c1 = min(lowSize - 1.0, c0 + 1.0);
    float2 w = f - c0;
    float haze = (mapAt(c0) * (1.0 - w.x) + mapAt(float2(c1.x, c0.y)) * w.x) * (1.0 - w.y) +
                 (mapAt(float2(c0.x, c1.y)) * (1.0 - w.x) + mapAt(c1) * w.x) * w.y;
    haze = max(0.0, haze) * lightFactor;
    float added = min(1.0 - exp(-amountPow * (hazeFloor + hazeScale * haze)), ceiling);
    float keep = 1.0 - greying * added * strength;
    float4 b = toBytes(src.eval(p));
    float3 cc = unpremulBytes(b);
    float3 u = pow(cc / 255.0, float3(power)) * (1.0 - added) + veil * added;
    float mean = 0.25 * u.r + 0.5 * u.g + 0.25 * u.b;
    u = mean + (u - mean) * keep;
    return writePremul(float3(back(u.r), back(u.g), back(u.b)), b.a);
}
"

        ' ── Vignette ─────────────────────────────────────────────────────────────

        ''' <summary>Die Vignette (ApplyVignette). Sie rechnet auf den vormultiplizierten Bytes,
        ''' aber nur fuer Bgra8888; andere Formate nehmen dort einen anderen Weg ueber GetPixel, und
        ''' den bildet der Shader nicht nach.</summary>
        Private Shared Function VignetteOnGpu(source As SKBitmap, amount As Single, transition As Single, roundness As Single,
                                              feather As Single, centerXPercent As Single, centerYPercent As Single,
                                              style As VignetteStyle) As Func(Of GRContext, SKImage, SKSurface)
            If source.ColorType <> SKColorType.Bgra8888 Then Return Nothing
            Dim strength = Clamp(Math.Abs(amount), 0, 1.5)
            If strength <= 0 Then Return Nothing
            Dim cx = source.Width * Clamp(centerXPercent, 0, 100) / 100.0F
            Dim cy = source.Height * Clamp(centerYPercent, 0, 100) / 100.0F
            Dim roundedness = Clamp(roundness, -100, 100) / 100.0F
            Dim radiusX = source.Width * (0.52F - Math.Min(0, roundedness) * 0.18F)
            Dim radiusY = source.Height * (0.52F + Math.Max(0, roundedness) * 0.18F)
            Dim inner = 0.2F + Clamp(transition, 0, 100) / 100.0F * 0.55F
            Dim softness = 0.04F + Clamp(feather, 0, 100) / 100.0F * 0.42F
            Dim edgeAlpha = If(amount > 0, 255.0F, 220.0F) * strength
            Dim mode = If(amount <= 0, 0.0F,
                          If(style = VignetteStyle.HighlightPriority, 2.0F,
                             If(style = VignetteStyle.PaintOverlay, 3.0F, 1.0F)))
            Return Function(gr, image)
                       Dim effect = StageEffect("Vignette", VignetteShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("center") = New Single() {cx, cy}
                       u("radius") = New Single() {Math.Max(1.0F, radiusX), Math.Max(1.0F, radiusY)}
                       u("inner") = inner
                       u("softness") = softness
                       u("edgeAlpha") = edgeAlpha
                       u("mode") = mode
                       Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image))
                   End Function
        End Function

        Private Const VignetteShader As String = "
uniform shader src;
uniform float2 center;
uniform float2 radius;
uniform float inner;
uniform float softness;
uniform float edgeAlpha;
uniform float mode;
half4 main(float2 p) {
    half4 pix = src.eval(p);
    float2 d = (floor(p) - center) / radius;
    float t = clamp((sqrt(d.x * d.x + d.y * d.y) - inner) / softness, 0.0, 1.0);
    if (t <= 0.0) return pix;
    t = t * t * (3.0 - 2.0 * t);
    float4 c = toBytes(pix);
    float mixv = t * edgeAlpha / 255.0;
    float3 o;
    if (mode == 0.0) {
        // Aufhellen auf den vormultiplizierten Werten: Ziel ist das Alpha selbst.
        o = float3(clampByte(c.r + (c.a - c.r) * mixv), clampByte(c.g + (c.a - c.g) * mixv), clampByte(c.b + (c.a - c.b) * mixv));
    } else if (mode == 2.0) {
        float luma = (0.299 * c.r + 0.587 * c.g + 0.114 * c.b) / 255.0;
        float factor = 1.0 - mixv * (1.0 - luma * luma * 0.7);
        o = float3(clampByte(c.r * factor), clampByte(c.g * factor), clampByte(c.b * factor));
    } else if (mode == 3.0) {
        float luma = 0.299 * c.r + 0.587 * c.g + 0.114 * c.b;
        float desat = mixv * 0.5;
        float dark = 1.0 - mixv;
        o = float3(clampByte((c.r + (luma - c.r) * desat) * dark),
                   clampByte((c.g + (luma - c.g) * desat) * dark),
                   clampByte((c.b + (luma - c.b) * desat) * dark));
    } else {
        o = float3(clampByte(c.r * (1.0 - mixv)), clampByte(c.g * (1.0 - mixv)), clampByte(c.b * (1.0 - mixv)));
    }
    return half4(half3(o / 255.0), pix.a);
}
"

        ' ── Schaerfe ─────────────────────────────────────────────────────────────

        ''' <summary>Die Schaerfe auf der Karte. Die Unschaerfemaske rechnet wie ApplyUnsharpMask,
        ''' die kleine Unschaerfe des Bandpasses im Shader (25 Punkte je Bildpunkt, in derselben
        ''' Summenfolge wie der Prozessor); das Zurueckrechnen siehe DeconvolutionOnGpu.
        ''' <paramref name="noiseLimit"/> groesser 0: mit der Rauschmaske (SharpenNoiseMaskOnGpu),
        ''' fuer Unschaerfemaske und Zurueckrechnen; die Schwelle hat der Aufrufer auf dem Prozessor
        ''' gemessen. <paramref name="noiseMask"/> (Fassung 1): liefert die schon gebaute Maske zu
        ''' dieser Schwelle (aus dem Bild vor der Punktkette, kodiert wie SharpenNoiseMaskOnGpu); sie
        ''' gehoert dem Aufrufer. Liefert sie Nothing, scheitert die Stufe auf der Karte.</summary>
        Private Shared Function SharpnessOnGpu(amount As Single, radiusAmount As Single, detailAmount As Single,
                                               maskingAmount As Single, method As SharpenMethod,
                                               Optional noiseLimit As Single = 0,
                                               Optional noiseMask As Func(Of GRContext, SKImage) = Nothing) As Func(Of GRContext, SKImage, SKSurface)
            If Not GpuStageAllowed(If(method = SharpenMethod.Deconvolution, GpuStageDeconvolution, GpuStageSharpness)) Then Return Nothing
            If method = SharpenMethod.Deconvolution Then Return DeconvolutionOnGpu(amount, radiusAmount, detailAmount, maskingAmount, noiseLimit, noiseMask)
            If method = SharpenMethod.HighPass Then Return HighPassOnGpu(amount, radiusAmount, maskingAmount)
            Dim p = SharpenParameters(amount, radiusAmount, detailAmount)
            Dim sigma = p.Sigma
            Dim inner = SharpenInnerWeights(p.InnerSigma)
            Dim masking = Clamp(maskingAmount, 0, 1)
            If Not RasterBlurSupported(sigma) Then Return Nothing
            Return Function(gr, image)
                       ' Die grosse Unschaerfe wie Skia auf dem Prozessor (SKImageFilter.CreateBlur),
                       ' die kleine rechnet der Shader selbst.
                       Using blurSurface = RasterBlurOnGpu(gr, image, sigma, clampEdges:=True)
                           If blurSurface Is Nothing Then Return Nothing
                           Using blurred = blurSurface.Snapshot()
                               If noiseLimit <= 0 Then
                                   Dim effect = StageEffect("Unschaerfemaske", UnsharpMaskShader)
                                   Dim u = New SKRuntimeEffectUniforms(effect)
                                   u("inner") = New Single() {inner.W0, inner.W1, inner.W2}
                                   u("gain") = p.Gain
                                   u("halo") = p.Halo
                                   u("dark") = p.Dark
                                   u("masking") = masking
                                   Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("blur", blurred))
                               End If
                               Return SharpenWithNoiseMaskOnGpu(gr, image, blurred, noiseLimit,
                                   Sub(u)
                                       u("inner") = New Single() {inner.W0, inner.W1, inner.W2}
                                       u("gain") = p.Gain
                                       u("halo") = p.Halo
                                       u("dark") = p.Dark
                                       u("masking") = masking
                                   End Sub, noiseMask)
                           End Using
                       End Using
                   End Function
        End Function

        ''' <summary>Die Unschaerfemaske mit Rauschmaske: erst die Maske (SharpenNoiseMaskOnGpu),
        ''' dann die Stufe mit der Maske als drittem Kind. Die Maske liegt dazwischen in 16 Bit (zwei
        ''' Bytes einer Flaeche), weit unter einer Tonstufe der Wirkung. Mit
        ''' <paramref name="noiseMask"/> die schon gebaute Maske der Fassung 1.</summary>
        Private Shared Function SharpenWithNoiseMaskOnGpu(gr As GRContext, image As SKImage, blurred As SKImage,
                                                          noiseLimit As Single,
                                                          setUniforms As Action(Of SKRuntimeEffectUniforms),
                                                          Optional noiseMask As Func(Of GRContext, SKImage) = Nothing) As SKSurface
            If noiseMask IsNot Nothing Then
                Dim prepared = noiseMask(gr)
                If prepared Is Nothing Then Return Nothing
                Dim preparedEffect = StageEffect("Unschaerfemaske mit Rauschschwelle", UnsharpMaskNoiseShader)
                Dim pu = New SKRuntimeEffectUniforms(preparedEffect)
                setUniforms(pu)
                Return DrawStage(gr, image.Width, image.Height, preparedEffect, pu, ("src", image), ("blur", blurred), ("noise", prepared))
            End If
            Using maskSurface = SharpenNoiseMaskOnGpu(gr, image, noiseLimit)
                If maskSurface Is Nothing Then Return Nothing
                Using mask = maskSurface.Snapshot()
                    Dim effect = StageEffect("Unschaerfemaske mit Rauschschwelle", UnsharpMaskNoiseShader)
                    Dim u = New SKRuntimeEffectUniforms(effect)
                    setUniforms(u)
                    Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image), ("blur", blurred), ("noise", mask))
                End Using
            End Using
        End Function

        ''' <summary>Die Maske der Rauschschwelle auf der Karte, fuer Unschaerfemaske und
        ''' Zurueckrechnen: Kontrast und Sigmoid, dann waagerecht und senkrecht weichgezeichnet, in
        ''' 16 Bit kodiert (SharpenNoiseMaskCoding). Rechnet wie BuildSharpenNoiseMask.</summary>
        Private Shared Function SharpenNoiseMaskOnGpu(gr As GRContext, image As SKImage, noiseLimit As Single) As SKSurface
            Dim w = image.Width, h = image.Height
            Dim maskEffect = StageEffect("Rauschmaske der Schaerfe", SharpenNoiseMaskShader)
            Dim mu = New SKRuntimeEffectUniforms(maskEffect)
            mu("limit") = noiseLimit
            mu("size") = New Single() {w, h}
            Using rawSurface = DrawStage(gr, w, h, maskEffect, mu, ("src", image))
                If rawSurface Is Nothing Then Return Nothing
                Using raw = rawSurface.Snapshot()
                    Dim weights = SharpenNoiseMaskWeights()
                    Dim blurEffect = StageEffect("Rauschmaske der Schaerfe, weich", SharpenNoiseBlurShader)
                    Dim bu = New SKRuntimeEffectUniforms(blurEffect)
                    Dim center = weights(SharpenNoiseMaskReach)
                    Dim near = New Single() {weights(SharpenNoiseMaskReach + 1), weights(SharpenNoiseMaskReach + 2),
                                             weights(SharpenNoiseMaskReach + 3)}
                    Dim far = New Single() {weights(SharpenNoiseMaskReach + 4), weights(SharpenNoiseMaskReach + 5),
                                            weights(SharpenNoiseMaskReach + 6)}
                    bu("center") = center
                    bu("near") = near
                    bu("far") = far
                    bu("dir") = New Single() {1.0F, 0.0F}
                    Using rowSurface = DrawStage(gr, w, h, blurEffect, bu, ("mask", raw))
                        If rowSurface Is Nothing Then Return Nothing
                        Using rows = rowSurface.Snapshot()
                            Dim bv = New SKRuntimeEffectUniforms(blurEffect)
                            bv("center") = center
                            bv("near") = near
                            bv("far") = far
                            bv("dir") = New Single() {0.0F, 1.0F}
                            Return DrawStage(gr, w, h, blurEffect, bv, ("mask", rows))
                        End Using
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Die Maske in 16 Bit auf einer 8-Bit-Flaeche: oberes Byte in Rot, unteres in
        ''' Gruen, deckend.</summary>
        Private Const SharpenNoiseMaskCoding As String = "
half4 encodeMask(float m) {
    float q = floor(clamp(m, 0.0, 1.0) * 65535.0 + 0.5);
    float hi = floor(q / 256.0);
    float lo = q - hi * 256.0;
    return half4(half(hi / 255.0), half(lo / 255.0), 0.0, 1.0);
}
float decodeMask(half4 c) {
    float4 b = toBytes(c);
    return (b.r * 256.0 + b.g) / 65535.0;
}
"

        ''' <summary>Kontrast und Sigmoid wie BuildSharpenNoiseMask: L* aus linearem Licht
        ''' (Rec. 709), Differenzen im Abstand 1 und 2, Punkte am Rand vom naechsten inneren.</summary>
        Private Const SharpenNoiseMaskShader As String = SharpenNoiseMaskCoding & "
uniform shader src;
uniform float limit;
uniform float2 size;
float linearByte(float v) {
    float c = v / 255.0;
    return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
}
float lightnessAt(float2 q) {
    float3 v = unpremulBytes(toBytes(src.eval(q)));
    float y = 0.2126 * linearByte(v.r) + 0.7152 * linearByte(v.g) + 0.0722 * linearByte(v.b);
    float f = y > 0.008856 ? pow(max(y, 0.0), 1.0 / 3.0) : 7.787 * y + 16.0 / 116.0;
    return 116.0 * f - 16.0;
}
half4 main(float2 p) {
    float2 c = clamp(p, float2(2.5), size - float2(2.5));
    float dx1 = lightnessAt(c + float2(1.0, 0.0)) - lightnessAt(c - float2(1.0, 0.0));
    float dy1 = lightnessAt(c + float2(0.0, 1.0)) - lightnessAt(c - float2(0.0, 1.0));
    float dx2 = lightnessAt(c + float2(2.0, 0.0)) - lightnessAt(c - float2(2.0, 0.0));
    float dy2 = lightnessAt(c + float2(0.0, 2.0)) - lightnessAt(c - float2(0.0, 2.0));
    float contrast = sqrt(dx1 * dx1 + dy1 * dy1 + dx2 * dx2 + dy2 * dy2) * 0.0625;
    float x = -16.0 + (16.0 / limit) * contrast;
    return encodeMask(0.5 * (1.0 + x / sqrt(1.0 + x * x)));
}
"

        ''' <summary>Ein Durchgang der Weichzeichnung der Maske in Richtung <c>dir</c>: dreizehn
        ''' Punkte mit den Gewichten aus SharpenNoiseMaskWeights, Rand fortgesetzt (das Klemmen der
        ''' Kinder).</summary>
        Private Const SharpenNoiseBlurShader As String = SharpenNoiseMaskCoding & "
uniform shader mask;
uniform float center;
uniform float3 near;
uniform float3 far;
uniform float2 dir;
float tap(float2 p, float d) {
    return decodeMask(mask.eval(p + dir * d)) + decodeMask(mask.eval(p - dir * d));
}
half4 main(float2 p) {
    float sum = center * decodeMask(mask.eval(p));
    sum += near.x * tap(p, 1.0) + near.y * tap(p, 2.0) + near.z * tap(p, 3.0);
    sum += far.x * tap(p, 4.0) + far.y * tap(p, 5.0) + far.z * tap(p, 6.0);
    return encodeMask(sum);
}
"

        ''' <summary>Die Unschaerfemaske mit der Rauschmaske als drittem Kind: die Verstaerkung nach
        ''' der Maskierung mal dem Faktor der Maske, wie im Prozessor.</summary>
        Private Shared ReadOnly UnsharpMaskNoiseShader As String = BuildUnsharpMaskNoiseShader()

        Private Shared Function BuildUnsharpMaskNoiseShader() As String
            Const uniformAnchor As String = "uniform float masking;"
            Const deltaAnchor As String = "    // SharpenDelta:"
            If Not UnsharpMaskShader.Contains(uniformAnchor) OrElse Not UnsharpMaskShader.Contains(deltaAnchor) Then
                Throw New InvalidOperationException("Unschaerfemaske: Ansatzstellen der Rauschmaske fehlen.")
            End If
            Return SharpenNoiseMaskCoding &
                   UnsharpMaskShader.Replace(uniformAnchor, uniformAnchor & vbLf & "uniform shader noise;").
                                     Replace(deltaAnchor, "    pixelGain = pixelGain * decodeMask(noise.eval(p));" & vbLf & deltaAnchor)
        End Function

        ''' <summary>Der Hochpass auf der Karte, in EINEM Durchgang: der Shader weichzeichnet die
        ''' Luma selbst ueber neun mal neun Punkte, mit den Gewichten des Prozessors
        ''' (<see cref="HighPassWeights"/>) und in derselben Summenfolge, erst je Zeile, dann ueber
        ''' die Zeilen. Rechnet wie ApplyHighPassSharpening.</summary>
        Private Shared Function HighPassOnGpu(amount As Single, radiusAmount As Single,
                                              maskingAmount As Single) As Func(Of GRContext, SKImage, SKSurface)
            Dim p = HighPassParameters(amount, radiusAmount)
            Dim weights = HighPassWeights(p.Sigma)
            Dim masking = Clamp(maskingAmount, 0, 1)
            Return Function(gr, image)
                       Dim effect = StageEffect("Hochpass", HighPassShader)
                       Dim u = New SKRuntimeEffectUniforms(effect)
                       u("center") = weights(0)
                       u("side") = New Single() {weights(1), weights(2), weights(3), weights(4)}
                       u("gain") = p.Gain
                       u("masking") = masking
                       Return DrawStage(gr, image.Width, image.Height, effect, u, ("src", image))
                   End Function
        End Function

        Private Const HighPassShader As String = "
uniform shader src;
uniform float center;
uniform float4 side;
uniform float gain;
uniform float masking;
float lumaAt(float2 q) {
    float3 v = unpremulBytes(toBytes(src.eval(q)));
    return 0.299 * v.r + 0.587 * v.g + 0.114 * v.b;
}
float luma709At(float2 q) {
    float3 v = unpremulBytes(toBytes(src.eval(q)));
    return 0.2126 * v.r + 0.7152 * v.g + 0.0722 * v.b;
}
// Die Weichzeichnung einer Zeile wie im Prozessor: Mitte, dann die Paare je Abstand. Den Rand
// setzt das Klemmen des Kindes fort.
float blurRow(float2 q) {
    return center * luma709At(q) +
           side.x * (luma709At(q + float2(-1.0, 0.0)) + luma709At(q + float2(1.0, 0.0))) +
           side.y * (luma709At(q + float2(-2.0, 0.0)) + luma709At(q + float2(2.0, 0.0))) +
           side.z * (luma709At(q + float2(-3.0, 0.0)) + luma709At(q + float2(3.0, 0.0))) +
           side.w * (luma709At(q + float2(-4.0, 0.0)) + luma709At(q + float2(4.0, 0.0)));
}
half4 main(float2 p) {
    float4 c = toBytes(src.eval(p));
    float3 cc = unpremulBytes(c);
    float pixelGain = gain;
    if (masking > 0.0) {
        // SharpenEdgeFactor
        float edge = clamp((abs(lumaAt(p + float2(-1.0, 0.0)) - lumaAt(p + float2(1.0, 0.0))) +
                            abs(lumaAt(p + float2(0.0, -1.0)) - lumaAt(p + float2(0.0, 1.0)))) / 48.0, 0.0, 1.0);
        edge = edge * edge * (3.0 - 2.0 * edge);
        pixelGain = gain * ((1.0 - masking) + masking * edge);
    }
    float blurred = center * blurRow(p) +
                    side.x * (blurRow(p + float2(0.0, -1.0)) + blurRow(p + float2(0.0, 1.0))) +
                    side.y * (blurRow(p + float2(0.0, -2.0)) + blurRow(p + float2(0.0, 2.0))) +
                    side.z * (blurRow(p + float2(0.0, -3.0)) + blurRow(p + float2(0.0, 3.0))) +
                    side.w * (blurRow(p + float2(0.0, -4.0)) + blurRow(p + float2(0.0, 4.0)));
    float delta = pixelGain * (luma709At(p) - blurred);
    float3 o = float3(clampByte(cc.r + delta), clampByte(cc.g + delta), clampByte(cc.b + delta));
    return writePremul(o, c.a);
}
"

        Private Const UnsharpMaskShader As String = "
uniform shader src;
uniform shader blur;
uniform float3 inner;
uniform float gain;
uniform float halo;
uniform float dark;
uniform float masking;
float lumaAt(float2 q) {
    float3 v = unpremulBytes(toBytes(src.eval(q)));
    return 0.299 * v.r + 0.587 * v.g + 0.114 * v.b;
}
float luma709At(float2 q) {
    float3 v = unpremulBytes(toBytes(src.eval(q)));
    return 0.2126 * v.r + 0.7152 * v.g + 0.0722 * v.b;
}
// Die kleine Unschaerfe einer Zeile wie im Prozessor: Mitte, dann die Paare je Abstand. Den Rand
// setzt das Klemmen der Kinder fort.
float innerRow(float2 q) {
    return inner.x * luma709At(q) + inner.y * (luma709At(q + float2(-1.0, 0.0)) + luma709At(q + float2(1.0, 0.0))) +
           inner.z * (luma709At(q + float2(-2.0, 0.0)) + luma709At(q + float2(2.0, 0.0)));
}
half4 main(float2 p) {
    float4 c = toBytes(src.eval(p));
    float3 cc = unpremulBytes(c);
    float3 lb = unpremulBytes(toBytes(blur.eval(p)));
    float pixelGain = gain;
    if (masking > 0.0) {
        // SharpenEdgeFactor
        float edge = clamp((abs(lumaAt(p + float2(-1.0, 0.0)) - lumaAt(p + float2(1.0, 0.0))) +
                            abs(lumaAt(p + float2(0.0, -1.0)) - lumaAt(p + float2(0.0, 1.0)))) / 48.0, 0.0, 1.0);
        edge = edge * edge * (3.0 - 2.0 * edge);
        pixelGain = gain * ((1.0 - masking) + masking * edge);
    }
    // SharpenDelta: Bandpass der Rec.-709-Luma, geformt, gleich auf alle Kanaele.
    float small = inner.x * innerRow(p) + inner.y * (innerRow(p + float2(0.0, -1.0)) + innerRow(p + float2(0.0, 1.0))) +
                  inner.z * (innerRow(p + float2(0.0, -2.0)) + innerRow(p + float2(0.0, 2.0)));
    float d = (small - (0.2126 * lb.r + 0.7152 * lb.g + 0.0722 * lb.b)) / 255.0;
    float r = abs(d) / halo;
    float shaped = d / (1.0 + r * r * r);
    if (shaped < 0.0) { shaped = shaped * dark; }
    float delta = pixelGain * shaped * 255.0;
    float3 o = float3(clampByte(cc.r + delta), clampByte(cc.g + delta), clampByte(cc.b + delta));
    return writePremul(o, c.a);
}
"

        ' ── Korrekturebene auf der Karte ──────────────────────────────────────────

        ''' <summary>Eine Korrekturebene als EIN Durchgang auf der Karte: die Punktkette der Ebene
        ''' ueber dem Bild der Sitzung, dann gemischt durch die Maske mit derselben ganzzahligen
        ''' Formel wie auf dem Prozessor (CompositeSelectionScoped). Laeuft in der Sitzung der
        ''' Umgebungsstufen, also ohne eigenes Hoch- und Zurueckladen je Ebene; vorher brauchte jede
        ''' Ebene beides und mischte danach auf dem Prozessor. Nur fuer Ebenen, die aus der
        ''' Punktkette allein bestehen (LayerRunsAsGpuStage); die Kette ist schon gebaut und braucht
        ''' keine Fuehrung des Farbmischers. Braucht sie eine oertliche Basis (oertliche Lichter und
        ''' Tiefen, Restore der Tonstufe in Fassung 1), entsteht sie nach <paramref name="localPlan"/>
        ''' auf der Karte aus dem Bild unter der Ebene (ImageProcessorGpuLayerBase.vb).
        ''' <paramref name="mask"/> ist eine eigene Kopie der Maske (Alpha8) und gehoert ab hier dem Auftrag.</summary>
        Private Shared Function LayerOnGpu(chain As PointOpChain, mask As SKImage, localPlan As LayerLocalBasePlan) As Func(Of GRContext, SKImage, SKSurface)
            Return Function(gr, image) LayerStageOnGpu(gr, image, chain, Nothing, Nothing, Nothing, mask, ownsMask:=True, localPlan:=localPlan)
        End Function

        ''' <summary>Dieselbe Ebene fuer die Anzeige im Reglerzug: Tabellen und Maske gehoeren dem
        ''' Rahmen (ImageProcessorGpuDisplay.vb), der sie mehrmals rechnen kann; hier wird nur
        ''' hochgeladen und gemischt.</summary>
        Friend Shared Function DisplayLayerOnGpu(chain As PointOpChain, table As SKImage, cubeA As SKImage, cubeB As SKImage,
                                                 mask As SKImage, localPlan As LayerLocalBasePlan) As Func(Of GRContext, SKImage, SKSurface)
            Return Function(gr, image) LayerStageOnGpu(gr, image, chain, table, cubeA, cubeB, mask, ownsMask:=False, localPlan:=localPlan)
        End Function

        ''' <summary>Rechnet eine Ebene: Tabellen, die nicht mitkommen (Nothing), entstehen hier und
        ''' gehen hier frei; mitgegebene bleiben dem Aufrufer, ebenso die Maske ohne <paramref name="ownsMask"/>.</summary>
        Private Shared Function LayerStageOnGpu(gr As GRContext, image As SKImage, chain As PointOpChain,
                                                tableRaster As SKImage, cubeARaster As SKImage, cubeBRaster As SKImage,
                                                mask As SKImage, ownsMask As Boolean,
                                                Optional localPlan As LayerLocalBasePlan = Nothing) As SKSurface
            Dim made As New List(Of IDisposable)()
            Try
                Dim effect = PointOpEffect()
                Dim mix = StageEffect("LayerMix", LayerMixShader)
                ' Auf der Karte als Textur, im Pruefmodus (gr Nothing) das Bild im Speicher.
                ' Ein hier gebautes Bild geht hier frei, ein mitgegebenes nicht.
                Dim onCard = Function(raster As SKImage, ownsRaster As Boolean) As SKImage
                                 If ownsRaster Then made.Add(raster)
                                 If gr Is Nothing Then Return raster
                                 Dim texture = raster.ToTextureImage(gr)
                                 If texture Is Nothing Then Throw New InvalidOperationException("Textur auf der Grafikkarte nicht anlegbar.")
                                 made.Add(texture)
                                 Return texture
                             End Function
                Dim table = onCard(If(tableRaster, BuildShaderTables(chain)), tableRaster Is Nothing)
                Dim dither = onCard(BuildDitherImage(), True)
                Dim baseImage = onCard(BuildLocalBaseImage(Nothing), True)
                Dim cubeA = onCard(If(cubeARaster, BuildCubeImage(chain, 0)), cubeARaster Is Nothing)
                Dim cubeB = onCard(If(cubeBRaster, BuildCubeImage(chain, 1)), cubeBRaster Is Nothing)
                Dim guide = onCard(BuildGuideImage(image, chain), True)
                ' Die oertliche Basis der Ebene aus dem Bild unter ihr, auf der Karte gemittelt und
                ' geglaettet; ohne Plan der Platzhalter.
                Dim localBase As LocalToneBase = Nothing
                If localPlan IsNot Nothing Then
                    Dim built = PerformanceTraceService.Measure("Layers: local base of the layer on the GPU",
                        Function() BuildLayerLocalBaseOnGpu(gr, image, chain, localPlan, table, dither, baseImage, cubeA, cubeB, guide))
                    made.Add(built.Image)
                    baseImage = built.Image
                    localBase = built.Base
                End If
                If ownsMask Then made.Add(mask)
                Dim maskImage = If(gr Is Nothing, mask, mask.ToTextureImage(gr))
                If maskImage Is Nothing Then Throw New InvalidOperationException("Maske auf der Grafikkarte nicht anlegbar.")
                If maskImage IsNot mask Then made.Add(maskImage)

                Dim surface = NewStageSurface(gr, image.Width, image.Height)
                If surface Is Nothing Then Return Nothing
                Dim sampling = New SKSamplingOptions(SKFilterMode.Nearest)
                Using adjusted = PointOpShader(effect, chain, image, table, dither, baseImage, cubeA, cubeB, guide, localBase, True),
                      baseShader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling),
                      maskShader = maskImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling)
                    Dim children = New SKRuntimeEffectChildren(mix)
                    children("src") = baseShader
                    children("adjusted") = adjusted
                    children("mask") = maskShader
                    Using shader = mix.ToShader(New SKRuntimeEffectUniforms(mix), children),
                          paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                        surface.Canvas.DrawRect(0, 0, image.Width, image.Height, paint)
                    End Using
                End Using
                Return surface
            Finally
                For Each item In made
                    item.Dispose()
                Next
            End Try
        End Function

        ''' <summary>Das Mischen wie CompositeSelectionScoped: je Byte (angepasst * m + vorher *
        ''' (255 - m)) ganzzahlig durch 255, bei m = 0 das Vorher, bei m = 255 das Angepasste. Der
        ''' Zaehler ist hoechstens 65025 und in Gleitkomma exakt; der Quotient wird danach ganzzahlig
        ''' nachgezogen, weil eine Karte die Division nicht exakt runden muss.</summary>
        Private Const LayerMixShader As String = "
uniform shader src;
uniform shader adjusted;
uniform shader mask;
half4 main(float2 p) {
    half4 before = src.eval(p);
    float m = floor(float(mask.eval(p).a) * 255.0 + 0.5);
    if (m <= 0.0) return before;
    half4 after = adjusted.eval(p);
    if (m >= 255.0) return after;
    float4 a = toBytes(after);
    float4 b = toBytes(before);
    float4 num = a * m + b * (255.0 - m);
    float4 q = floor(num / 255.0);
    q += step(q * 255.0 + 255.0, num + 0.25);
    q -= step(num + 0.25, q * 255.0);
    return half4(q / 255.0);
}
"

        ' ── Verzeichnung beim Decode ──────────────────────────────────────────────
        '
        ' Dieselbe Rechnung wie RawDecodeService.RemoveDistortionFromPixels, je Zielpunkt: von der
        ' Mitte rueckwaerts in die Quelle (Kennlinie der Datei, mit Staerke und Vergroesserung),
        ' dort Lanczos-3 ueber sechs mal sechs Punkte mit den Gewichten auf 1024stel gerundet und auf
        ' die Summe 1 gebracht, geklemmt wie im Prozessor. Auf dem Prozessor kostete das trotz
        ' paralleler Zeilen 0,15 bis 0,35 s je Oeffnen einer RAW mit Objektivdaten.
        '
        ' NICHT bytegleich: der Prozessor rechnet Lage und Gewichte in doppelter Genauigkeit, der
        ' Shader in einfacher. Die Lage weicht damit um wenige Zehntausendstel Punkt ab; wo das die
        ' gerundete Tabellenstufe oder die Rundung des Ergebnisses kippt, liegt ein Kanal eine Stufe
        ' daneben. Gemessen in der Kettenmessung (verzeichnung) und geprueft im Pruefstand.

        ''' <summary>Laengste Kennlinie aus Stuetzwerten, die der Shader kann. Die Kameradaten
        ''' liefern bis 65 Werte; laengere bleiben auf dem Prozessor.</summary>
        Private Const DistortionMaxKnots As Integer = 128

        ''' <summary>Was der Shader zur Verzeichnung braucht, aus Kennlinie, Bildmassen, Normierung,
        ''' Vergroesserung und Einzug. Nothing, wenn der Shader die Kennlinie nicht kann.</summary>
        Friend NotInheritable Class DistortionShaderValues
            Public Width As Integer
            Public Height As Integer
            Public AlphaType As SKAlphaType
            Public Model As Single
            Public Coefficients As Single()
            Public Knots As Single()
            Public KnotCount As Single
            Public CornerScale As Single
            Public Strength As Single
            Public NormScale As Single
            Public Zoom As Single
            Public Center As Single()
            Public SampleBox As Single()
            Public TapBox As Single()
        End Class

        Friend Shared Function BuildDistortionShaderValues(k As LensDataService.Korrektur, width As Integer, height As Integer,
                                                           alphaType As SKAlphaType, norm As Double, zoom As Double,
                                                           inset As Integer) As DistortionShaderValues
            If k Is Nothing OrElse width < 2 OrElse height < 2 Then Return Nothing
            If alphaType <> SKAlphaType.Premul AndAlso alphaType <> SKAlphaType.Opaque Then Return Nothing
            Dim model As Single
            Select Case k.DistortionModel
                Case "poly3" : model = 1
                Case "poly5" : model = 2
                Case "ptlens" : model = 3
                Case "knots" : model = If(k.DistortionKnots Is Nothing, 0, 4)
                Case Else : model = 0
            End Select
            Dim knots(DistortionMaxKnots - 1) As Single
            Dim knotCount = 0
            If model = 4 Then
                If k.DistortionKnots.Length > DistortionMaxKnots Then Return Nothing
                knotCount = k.DistortionKnots.Length
                For i = 0 To knotCount - 1
                    knots(i) = CSng(k.DistortionKnots(i))
                Next
            End If
            Dim ring = If(inset > 0, 1, 0)
            Return New DistortionShaderValues With {
                .Width = width, .Height = height, .AlphaType = alphaType,
                .Model = model,
                .Coefficients = {CSng(k.Va), CSng(k.Vb), CSng(k.Vc)},
                .Knots = knots, .KnotCount = knotCount,
                .CornerScale = CSng(k.CornerScale),
                .Strength = CSng(k.DistortionStrength),
                .NormScale = CSng(norm), .Zoom = CSng(zoom),
                .Center = {CSng((width - 1) / 2.0), CSng((height - 1) / 2.0)},
                .SampleBox = {CSng(inset), CSng(width - 1.001 - inset), CSng(height - 1.001 - inset)},
                .TapBox = {CSng(ring), CSng(width - 1 - ring), CSng(height - 1 - ring)}}
        End Function

        ''' <summary>Die Verzeichnung auf der Karte, aus dem Puffer der Quelle (Bgra8888, Zeilen mit
        ''' <paramref name="stride"/> Bytes). Nothing, wenn der Weg nicht taugt oder scheitert; der
        ''' Aufrufer rechnet dann auf dem Prozessor.</summary>
        Friend Shared Function TryRemoveDistortionOnGpu(pixels As Byte(), stride As Integer,
                                                        values As DistortionShaderValues) As SKBitmap
            If values Is Nothing OrElse pixels Is Nothing Then Return Nothing
            If Not GpuImageService.Enabled OrElse _gpuForcedOffOnThisThread Then Return Nothing
            If CLng(values.Width) * values.Height < GpuMinimumPixels Then Return Nothing
            If Not GpuImageService.IsAvailable Then
                NoteGpuFallback("Verzeichnung, Grafikkarte nicht bereit: " & GpuImageService.FailureReason)
                Return Nothing
            End If
            EnsureGpuChecked()
            If LastGpuCheck.State <> GpuCheckState.Works Then
                NoteGpuFallback(GpuCheckFallbackReason("Verzeichnung"))
                Return Nothing
            End If
            Dim info = New SKImageInfo(values.Width, values.Height, SKColorType.Bgra8888, values.AlphaType)
            Dim snapshot As SKImage = Nothing
            Dim sample As GpuResultSample = Nothing
            ' Das Bild liegt direkt ueber dem Puffer, ohne Kopie (80 MB bei 20 MP). Der Puffer bleibt
            ' dafuer angeheftet, bis Skia das Bild freigibt; das tut der Dienst, wenn der Auftrag
            ' endet, auch nach Ablauf seiner Frist.
            Dim handle = Runtime.InteropServices.GCHandle.Alloc(pixels, Runtime.InteropServices.GCHandleType.Pinned)
            Try
                Using view = New SKBitmap()
                    If view.InstallPixels(info, handle.AddrOfPinnedObject(), stride) Then sample = SampleForGpuResult(view)
                End Using
                Dim pinned = handle
                Using pixmap = New SKPixmap(info, handle.AddrOfPinnedObject(), stride)
                    snapshot = SKImage.FromPixels(pixmap, Sub(address, context) pinned.Free())
                End Using
            Finally
                If snapshot Is Nothing Then handle.Free()
            End Try
            If snapshot Is Nothing Then Return Nothing
            Dim result As SKBitmap = Nothing
            If Not PerformanceTraceService.Measure("Decode: Verzeichnung (Grafikkarte)",
                    Function() GpuImageService.TryRun(Function(gr) RenderDistortionStage(gr, snapshot, values), result, snapshot)) Then
                NoteGpuFallback("Verzeichnung, Lauf auf der Grafikkarte gescheitert (Fehlerdatei)")
                Return Nothing
            End If
            If Not AcceptGpuResult(JudgeGpuResult(sample, result), "Verzeichnung") Then
                result?.Dispose()
                Return Nothing
            End If
            Return result
        End Function

        ''' <summary>Der Shader ueber das ganze Bild. Mit <paramref name="gr"/> Nothing rechnet Skia
        ''' ihn auf dem Prozessor (nur fuer die Pruefung, die keine Karte braucht).</summary>
        Friend Shared Function RenderDistortionStage(gr As GRContext, image As SKImage, values As DistortionShaderValues) As SKBitmap
            Dim effect = StageEffect("Distortion", DistortionShader)
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("center") = values.Center
            u("zoom") = values.Zoom
            u("normScale") = values.NormScale
            u("strength") = values.Strength
            u("model") = values.Model
            u("coef") = values.Coefficients
            u("cornerScale") = values.CornerScale
            u("knotCount") = values.KnotCount
            u("knots") = values.Knots
            u("sampleBox") = values.SampleBox
            u("tapBox") = values.TapBox
            Dim source = If(gr Is Nothing, image, image.ToTextureImage(gr))
            If source Is Nothing Then Throw New InvalidOperationException("Textur auf der Grafikkarte nicht anlegbar.")
            Try
                Using surface = DrawStage(gr, values.Width, values.Height, effect, u, ("src", source))
                    If surface Is Nothing Then Throw New InvalidOperationException("Zielflaeche nicht anlegbar.")
                    If gr IsNot Nothing Then
                        gr.Flush()
                        gr.Submit(True)
                    End If
                    Dim result = New SKBitmap(New SKImageInfo(values.Width, values.Height, SKColorType.Bgra8888, values.AlphaType))
                    If Not surface.ReadPixels(result.Info, result.GetPixels(), result.RowBytes, 0, 0) Then
                        result.Dispose()
                        Throw New InvalidOperationException("Zuruecklesen gescheitert.")
                    End If
                    Return result
                End Using
            Finally
                If Not Object.ReferenceEquals(source, image) Then source.Dispose()
            End Try
        End Function

        Private Const DistortionShader As String = "
uniform shader src;
uniform float2 center;
uniform float zoom;
uniform float normScale;
uniform float strength;
uniform float model;
uniform float3 coef;
uniform float cornerScale;
uniform float knotCount;
uniform float knots[128];
uniform float3 sampleBox;
uniform float3 tapBox;
// LensDataService.InterpolateKnots: linear, ausserhalb der Randwert.
float knotValue(float position) {
    if (knotCount < 0.5) return 1.0;
    if (knotCount < 1.5) return knots[0];
    float p = clamp(position, 0.0, 1.0) * (knotCount - 1.0);
    float i = min(floor(p), knotCount - 2.0);
    float t = p - i;
    float a = knots[0];
    float b = knots[1];
    for (int k = 0; k < 127; k++) {
        if (float(k) == i) { a = knots[k]; b = knots[k + 1]; break; }
    }
    return a + t * (b - a);
}
// LensDataService.DistortionRadiusFull
float radiusFull(float ru) {
    if (model == 1.0) return ru * (1.0 - coef.x + coef.x * ru * ru);
    if (model == 2.0) { float r2 = ru * ru; return ru * (1.0 + coef.x * r2 + coef.y * r2 * r2); }
    if (model == 3.0) return ru * (coef.x * ru * ru * ru + coef.y * ru * ru + coef.z * ru + 1.0 - coef.x - coef.y - coef.z);
    if (model == 4.0) return ru * knotValue(ru * cornerScale);
    return ru;
}
// RawDecodeService.BuildLanczosWeights, vor dem Teilen durch die Summe.
float lanczos(float d) {
    d = abs(d);
    if (d < 0.000001) return 1.0;
    if (d >= 3.0) return 0.0;
    float px = 3.14159265358979 * d;
    return 3.0 * sin(px) * sin(px / 3.0) / (px * px);
}
half4 main(float2 p) {
    float x = floor(p.x);
    float y = floor(p.y);
    float dx = (x - center.x) / zoom;
    float dy = (y - center.y) / zoom;
    float rPix = sqrt(dx * dx + dy * dy);
    float sx = center.x;
    float sy = center.y;
    if (rPix > 0.0) {
        float ru = rPix * normScale;
        float rd = radiusFull(ru);
        float f = (ru + (rd - ru) * strength) / ru;
        sx = center.x + dx * f;
        sy = center.y + dy * f;
    }
    // RawDecodeService.SampleLanczos3
    sx = clamp(sx, sampleBox.x, sampleBox.y);
    sy = clamp(sy, sampleBox.x, sampleBox.z);
    float x0 = floor(sx);
    float y0 = floor(sy);
    float tx = roundHalfEven((sx - x0) * 1024.0) / 1024.0;
    float ty = roundHalfEven((sy - y0) * 1024.0) / 1024.0;
    float wx[6];
    float wy[6];
    float sumX = 0.0;
    float sumY = 0.0;
    for (int i = 0; i < 6; i++) {
        wx[i] = lanczos(tx - float(i - 2));
        wy[i] = lanczos(ty - float(i - 2));
        sumX += wx[i];
        sumY += wy[i];
    }
    float4 acc = float4(0.0);
    for (int j = 0; j < 6; j++) {
        float yy = clamp(y0 - 2.0 + float(j), tapBox.x, tapBox.z);
        float wyj = wy[j] / sumY;
        for (int i = 0; i < 6; i++) {
            float xx = clamp(x0 - 2.0 + float(i), tapBox.x, tapBox.y);
            acc += toBytes(src.eval(float2(xx + 0.5, yy + 0.5))) * (wyj * (wx[i] / sumX));
        }
    }
    float a = clamp(acc.a, 0.0, 255.0);
    float3 rgb = min(float3(a), max(float3(0.0), acc.rgb));
    rgb = float3(roundHalfEven(rgb.r), roundHalfEven(rgb.g), roundHalfEven(rgb.b));
    return half4(half3(rgb / 255.0), half(roundHalfEven(a) / 255.0));
}
"

    End Class

End Namespace
