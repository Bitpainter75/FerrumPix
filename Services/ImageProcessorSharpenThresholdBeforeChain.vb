Imports System
Imports System.Collections.Generic
Imports System.Runtime.InteropServices
Imports System.Threading
Imports SkiaSharp

Namespace Services

    ' FASSUNG 1 DER RAUSCHSCHWELLE (ImageAdjustments.SharpenNoiseThresholdModel): Schwelle UND Maske
    ' auf dem Bild vor der Punktkette.
    '
    ' Fassung 0 misst am Eingang der Schaerfestufe, hinter Punktkette, Klarheit und
    ' Rauschminderung (ImageProcessorSharpenThreshold.vb). Gemessen am 2026-12-06 folgt die Schwelle
    ' dort den Tonreglern in beide Richtungen und faellt in 8 von 98 Stellungen auf 0; die Schaerfe
    ' wird mit jedem Tonregler im ganzen Bild schwaecher oder staerker
    ' (Diagnostics/Schaerfeschwelle/ergebnisse/schwelle-tonregler-2026-12-06.txt). Fassung 1 misst
    ' beim Eintritt in die Punktkette, nach Farbsaum, Geometrie, Hintergrund und Farbrauschen, auf
    ' demselben Raster wie am Eingang der Schaerfe (dazwischen aendert keine Stufe die Masse):
    '   - die Schwelle mit derselben Suche, aber mit Ersatz: findet die feine Nachsuche keine flach
    '     genuge Kachel, gilt ihre flachste (MeasureSharpenNoiseBeforeChain). Ohne jede gueltige
    '     Kachel bleibt die Schwelle 0 und das Protokoll vermerkt es.
    '   - die Maske zur Schwelle mal Faktor des Rezepts, auf demselben Bild.
    ' Die Schaerfestufe misst dann nicht, sondern nimmt beide (TakeSharpenNoiseBeforeChain).
    ' Belichtung und Lichterknie der RAW-Stufe stecken im Bild vor der Kette; umgerechnet wird nicht.
    '
    ' ZWISCHENSPEICHER. Schwelle und Maske haengen nur am Bild vor der Kette. Der Name ist der des
    ' Zwischenspeichers nach dem Farbrauschen (Quelle, Groesse, Stempel, Rezept bis vor die Kette,
    ' wie _pointChainSourceKey und der Name des Ausgangsbilds der Kartenanzeige); die Maske traegt
    ' dazu ihre Schwelle mal Faktor. Ein Zug an Belichtung in der Kette, Kurve, Tiefen, Klarheit,
    ' Rauschminderung oder Schaerfe misst also nicht neu. Ein Eintrag je Quelle, hoechstens
    ' NoiseBeforeChainKept. Ohne Namen (Export, Stapel, Ebenen) wird je Lauf gemessen.
    '
    ' DER TONSPEICHER. Springt ein Lauf ueber den Tonspeicher hinter die Kette (cachedTone), gibt es
    ' das Bild vor der Kette nicht. Dann MUSS die Maske aus dem Zwischenspeicher kommen; fehlt sie,
    ' wirft der Lauf SharpenNoiseBeforeChainMissingException, und ProcessBitmapBaseBeforeMaskedLayers
    ' rechnet ihn ohne Tonspeicher noch einmal, wie einen Fehltreffer. Eine Messung am Eingang der
    ' Stufe gibt es in Fassung 1 nie.
    '
    ' DIE KARTE. Liegt das Ergebnis des Farbrauschens als Textur auf der Karte (die Uebergabe an die
    ' Punktkette, TakeColorNoiseHandover), messen Karte und Prozessor darauf wie in Fassung 0
    ' (MeasureSharpenNoiseBeforeChainOnGpu: die Karte waehlt die Kachel, der Prozessor rechnet die
    ' Schwelle), und die Maske entsteht dort (SharpenNoiseMaskOnGpu). Die Masken-Textur bleibt im
    ' Eintrag und geht in SharpnessOnGpu; rechnet die Schaerfe auf dem Prozessor, wird sie einmal
    ' zurueckgelesen. Umgekehrt laedt eine Maske des Prozessors einmal hoch, wenn die Schaerfe auf der
    ' Karte rechnet. Ohne Uebergabe misst der Prozessor auf dem Bild vor der Kette.
    '
    ' DAS TIEFE BILD. Vor der Kette haengt an jedem 8-Bit-Bild der 16-Bit-Ausgabe sein tiefes Bild,
    ' und beide halten Schritt: die Geometrie rechnet sie nebeneinander (RunStepWithDeep), das
    ' Farbrauschen bildet das 8-Bit-Bild aus dem tiefen (RunDeepStage). Gemessen wird auf dem 8-Bit-
    ' Bild, und die tiefe Schaerfe nimmt dieselbe Maske; Export und Vorschau schaerfen damit gleich.
    Partial Public Class ImageProcessor

        ''' <summary>Messung und Maske der Fassung 1 fuer ein Bild vor der Punktkette.</summary>
        Friend NotInheritable Class SharpenNoiseBeforeChain
            ''' <summary>Die Schwelle ohne den Faktor des Rezepts samt Kachel.</summary>
            Public Measurement As SharpenNoiseMeasurement
            Public Width As Integer
            Public Height As Integer
            ''' <summary>Gehoert der Eintrag dem Zwischenspeicher? Sonst gilt er nur fuer einen Lauf.</summary>
            Public Cached As Boolean
            ''' <summary>Gemessen auf der Karte (Uebergabe des Farbrauschens)?</summary>
            Public MeasuredOnGpu As Boolean
            Friend ReadOnly Gate As New Object()
            ''' <summary>Die Maske auf dem Prozessor zu <see cref="MaskLimit"/>; gehoert dem Eintrag.</summary>
            Friend Mask As Single()
            Friend MaskLimit As Single = -1
            ''' <summary>Dieselbe Maske als Bild (16 Bit in Rot und Gruen), auf der Karte oder im
            ''' Pruefmodus im Speicher, zu <see cref="MaskImageLimit"/>.</summary>
            Friend MaskImage As SKImage
            Friend MaskImageLimit As Single = -1
            Friend MaskImageOnCard As Boolean
            Friend Users As Integer
            Friend Retired As Boolean

            ''' <summary>Liegt eine Maske zu dieser Schwelle (mit Faktor) vor? Ohne Schwelle braucht es keine.</summary>
            Public Function HasMaskFor(limit As Single) As Boolean
                If limit <= 0 Then Return True
                SyncLock Gate
                    Return MaskLimit = limit OrElse (MaskImage IsNot Nothing AndAlso MaskImageLimit = limit)
                End SyncLock
            End Function
        End Class

        ''' <summary>Die Schaerfestufe einer Fassung 1 findet Schwelle und Maske vor der Kette nicht;
        ''' der Lauf rechnet ohne Tonspeicher noch einmal (siehe Kopf der Datei).</summary>
        Friend NotInheritable Class SharpenNoiseBeforeChainMissingException
            Inherits Exception

            Public Sub New(message As String)
                MyBase.New(message)
            End Sub
        End Class

        ''' <summary>Wie oft vor der Kette gemessen (davon auf der Karte), wie oft eine Maske gebaut
        ''' und wie oft ein Lauf wegen fehlender Maske ohne Tonspeicher wiederholt wurde; fuer den
        ''' Pruefstand.</summary>
        Friend Shared SharpenNoiseBeforeChainMeasured As Integer
        Friend Shared SharpenNoiseBeforeChainMeasuredOnGpu As Integer
        Friend Shared SharpenNoiseBeforeChainMasksBuilt As Integer
        Friend Shared SharpenNoiseBeforeChainReruns As Integer

        ''' <summary>Messung und Maske fuer die Schaerfestufe dieses Laufs, je Faden, mit dem Rezept,
        ''' fuer das sie gelten.</summary>
        <ThreadStatic> Private Shared _noiseBeforeChain As SharpenNoiseBeforeChain
        <ThreadStatic> Private Shared _noiseBeforeChainFor As ImageAdjustments

        ''' <summary>Rechnet die Schaerfe dieses Rezepts mit Schwelle und Maske vor der Kette?</summary>
        Friend Shared Function SharpenNoiseBeforeChainApplies(adj As ImageAdjustments) As Boolean
            Return adj IsNot Nothing AndAlso adj.SharpenNoiseThresholdModel >= 1 AndAlso SharpenNoiseThresholdApplies(adj)
        End Function

        ' ── Zwischenspeicher ─────────────────────────────────────────────────────

        Private Shared ReadOnly _noiseBeforeChainCache As New List(Of KeyValuePair(Of String, SharpenNoiseBeforeChain))()
        Private Const NoiseBeforeChainKept As Integer = 3

        ''' <summary>Der Name des Bilds vor der Kette: wie der Zwischenspeicher nach dem Farbrauschen
        ''' und das Ausgangsbild der Kartenanzeige (DisplayBase.Key).</summary>
        Private Shared Function NoiseBeforeChainKey(source As SKBitmap, width As Integer, height As Integer,
                                                    stamp As Long, adj As ImageAdjustments) As String
            Return $"{SourceIdentity(source)}|{width}x{height}|{stamp}|{ComputeColorNoiseCacheKey(adj)}"
        End Function

        Private Shared Function CachedNoiseBeforeChain(key As String) As SharpenNoiseBeforeChain
            If key Is Nothing Then Return Nothing
            SyncLock _noiseBeforeChainCache
                For i = 0 To _noiseBeforeChainCache.Count - 1
                    Dim pair = _noiseBeforeChainCache(i)
                    If Not String.Equals(pair.Key, key, StringComparison.Ordinal) Then Continue For
                    ' Nach vorn: die Eintraege stehen nach letzter Nutzung.
                    _noiseBeforeChainCache.RemoveAt(i)
                    _noiseBeforeChainCache.Insert(0, pair)
                    Return pair.Value
                Next
            End SyncLock
            Return Nothing
        End Function

        ''' <summary>Merkt einen Eintrag. Einer derselben Quelle (gleicher Anfang des Namens) wird
        ''' ersetzt; was ueber <see cref="NoiseBeforeChainKept"/> hinausgeht, faellt ab dem am
        ''' laengsten nicht benutzten.</summary>
        Private Shared Sub RememberNoiseBeforeChain(key As String, entry As SharpenNoiseBeforeChain)
            If key Is Nothing OrElse entry Is Nothing Then Return
            Dim sourcePart = key.Substring(0, Math.Max(0, key.IndexOf("|"c))) & "|"
            Dim dropped As New List(Of SharpenNoiseBeforeChain)()
            SyncLock _noiseBeforeChainCache
                For i = _noiseBeforeChainCache.Count - 1 To 0 Step -1
                    If _noiseBeforeChainCache(i).Key.StartsWith(sourcePart, StringComparison.Ordinal) Then
                        dropped.Add(_noiseBeforeChainCache(i).Value)
                        _noiseBeforeChainCache.RemoveAt(i)
                    End If
                Next
                _noiseBeforeChainCache.Insert(0, New KeyValuePair(Of String, SharpenNoiseBeforeChain)(key, entry))
                While _noiseBeforeChainCache.Count > NoiseBeforeChainKept
                    dropped.Add(_noiseBeforeChainCache(_noiseBeforeChainCache.Count - 1).Value)
                    _noiseBeforeChainCache.RemoveAt(_noiseBeforeChainCache.Count - 1)
                End While
            End SyncLock
            For Each old In dropped
                If old IsNot entry Then RetireNoiseBeforeChain(old)
            Next
        End Sub

        ''' <summary>Leert den Zwischenspeicher (Pruefstand).</summary>
        Friend Shared Sub ClearNoiseBeforeChainCache()
            Dim dropped As New List(Of SharpenNoiseBeforeChain)()
            SyncLock _noiseBeforeChainCache
                For Each pair In _noiseBeforeChainCache
                    dropped.Add(pair.Value)
                Next
                _noiseBeforeChainCache.Clear()
            End SyncLock
            For Each old In dropped
                RetireNoiseBeforeChain(old)
            Next
        End Sub

        ''' <summary>Gibt die Masken-Textur eines Eintrags frei, sobald ihn niemand mehr benutzt.</summary>
        Private Shared Sub RetireNoiseBeforeChain(entry As SharpenNoiseBeforeChain)
            If entry Is Nothing Then Return
            Dim image As SKImage = Nothing
            Dim onCard = False
            SyncLock entry.Gate
                entry.Retired = True
                If entry.Users <= 0 Then
                    image = entry.MaskImage
                    onCard = entry.MaskImageOnCard
                    entry.MaskImage = Nothing
                    entry.MaskImageLimit = -1
                End If
            End SyncLock
            DisposeNoiseMaskImage(image, onCard)
        End Sub

        Private Shared Sub DisposeNoiseMaskImage(image As SKImage, onCard As Boolean)
            If image Is Nothing Then Return
            If onCard Then
                DisposeImageOnGpu(image)
            Else
                image.Dispose()
            End If
        End Sub

        ' ── Beim Eintritt in die Punktkette ──────────────────────────────────────

        ''' <summary>Misst Schwelle und Maske auf dem Bild vor der Kette, oder nimmt sie aus dem
        ''' Zwischenspeicher, und legt sie fuer die Schaerfestufe dieses Laufs bereit. Ohne Fassung 1
        ''' geschieht nichts. <paramref name="key"/>: der Name des Bilds (NoiseBeforeChainKey), Nothing
        ''' ohne Zwischenspeicher.</summary>
        Private Shared Sub CaptureSharpenNoiseBeforeChain(preChain As SKBitmap, adj As ImageAdjustments, key As String)
            _noiseBeforeChain = Nothing
            _noiseBeforeChainFor = Nothing
            If preChain Is Nothing OrElse Not SharpenNoiseBeforeChainApplies(adj) Then Return
            Dim entry = CachedNoiseBeforeChain(key)
            If entry IsNot Nothing AndAlso (entry.Width <> preChain.Width OrElse entry.Height <> preChain.Height) Then entry = Nothing
            Dim factor = SharpenNoiseThresholdFactor(adj)
            ' Die Uebergabe des Farbrauschens, wenn genau dieses Bild ihr Ergebnis ist; sie bleibt
            ' der Punktkette (hier nur gelesen).
            Dim handover = If(_colorNoiseHandoverImage IsNot Nothing AndAlso Object.ReferenceEquals(preChain, _colorNoiseHandoverBitmap),
                              _colorNoiseHandoverImage, Nothing)
            If entry Is Nothing Then
                entry = New SharpenNoiseBeforeChain With {.Width = preChain.Width, .Height = preChain.Height, .Cached = key IsNot Nothing}
                If handover Is Nothing OrElse Not TryNoiseBeforeChainOnGpu(handover, entry, factor, measure:=True) Then
                    Dim measured = PerformanceTraceService.Measure("Pixel: Schaerfe, Rauschschwelle vor der Kette messen",
                                                                   Function() MeasureSharpenNoiseBeforeChain(preChain))
                    entry.Measurement = measured
                End If
                Interlocked.Increment(SharpenNoiseBeforeChainMeasured)
                NoteNoiseBeforeChainMeasurement(entry, preChain.Width, preChain.Height)
                RememberNoiseBeforeChain(key, entry)
            End If
            Dim limit = entry.Measurement.Limit * factor
            If Not entry.HasMaskFor(limit) AndAlso
               (handover Is Nothing OrElse Not TryNoiseBeforeChainOnGpu(handover, entry, factor, measure:=False)) Then
                Dim mask = PerformanceTraceService.Measure("Pixel: Schaerfe, Rauschmaske vor der Kette",
                                                           Function() SharpenNoiseMaskOf(preChain, limit))
                SyncLock entry.Gate
                    entry.Mask = mask
                    entry.MaskLimit = limit
                End SyncLock
                Interlocked.Increment(SharpenNoiseBeforeChainMasksBuilt)
            End If
            _noiseBeforeChain = entry
            _noiseBeforeChainFor = adj
        End Sub

        ''' <summary>Bei einem Lauf ueber den Tonspeicher: Schwelle und Maske aus dem Zwischenspeicher
        ''' fuer die Schaerfestufe bereitlegen. Fehlen sie, wirft es (siehe Kopf der Datei).</summary>
        Private Shared Sub PrepareSharpenNoiseFromCache(source As SKBitmap, cachedTone As SKBitmap, adj As ImageAdjustments,
                                                        stamp As Long, useCache As Boolean)
            _noiseBeforeChain = Nothing
            _noiseBeforeChainFor = Nothing
            If Not SharpenNoiseBeforeChainApplies(adj) Then Return
            Dim key = If(useCache, NoiseBeforeChainKey(source, cachedTone.Width, cachedTone.Height, stamp, adj), Nothing)
            Dim entry = CachedNoiseBeforeChain(key)
            If entry Is Nothing OrElse entry.Width <> cachedTone.Width OrElse entry.Height <> cachedTone.Height OrElse
               Not entry.HasMaskFor(entry.Measurement.Limit * SharpenNoiseThresholdFactor(adj)) Then
                Throw New SharpenNoiseBeforeChainMissingException("Tonspeicher ohne Maske der Rauschschwelle vor der Kette")
            End If
            _noiseBeforeChain = entry
            _noiseBeforeChainFor = adj
        End Sub

        Private Shared Sub ClearSharpenNoiseBeforeChain()
            _noiseBeforeChain = Nothing
            _noiseBeforeChainFor = Nothing
        End Sub

        ''' <summary>Protokoll: Ersatzkachel oder gar keine gueltige Kachel.</summary>
        Private Shared Sub NoteNoiseBeforeChainMeasurement(entry As SharpenNoiseBeforeChain, width As Integer, height As Integer)
            Dim m = entry.Measurement
            If m.TileSize = 0 Then
                DiagnosticLogService.LogAlways("Schaerfe", $"Rauschschwelle vor der Kette: keine gueltige Kachel im Bild {width}x{height}, Schwelle 0")
            ElseIf m.NextBest Then
                DiagnosticLogService.LogAlways("Schaerfe", String.Format(Globalization.CultureInfo.InvariantCulture,
                    "Rauschschwelle vor der Kette: naechstbeste Kachel {0},{1} (Flachheit {2:F1}), Schwelle {3:F2}, Bild {4}x{5}{6}",
                    m.TileX, m.TileY, m.Index * 327.68F, m.Limit, width, height, If(entry.MeasuredOnGpu, ", Karte", "")))
            End If
        End Sub

        ''' <summary>Messung (mit <paramref name="measure"/>) und Maske auf der Uebergabe des
        ''' Farbrauschens. False, wenn die Karte scheitert; dann rechnet der Prozessor.</summary>
        Private Shared Function TryNoiseBeforeChainOnGpu(handover As SKImage, entry As SharpenNoiseBeforeChain, factor As Single,
                                                         measure As Boolean) As Boolean
            Dim known = entry.Measurement
            Dim result As (Measurement As SharpenNoiseMeasurement, Mask As SKImage, Limit As Single, Ok As Boolean) = Nothing
            Dim ran = GpuImageService.TryRun(
                Function(gr)
                    Dim m = known
                    If measure Then
                        Dim onGpu = MeasureSharpenNoiseBeforeChainOnGpu(gr, handover)
                        If Not onGpu.HasValue Then Return (m, CType(Nothing, SKImage), 0.0F, False)
                        m = onGpu.Value
                    End If
                    Dim limit = m.Limit * factor
                    If limit <= 0 Then Return (m, CType(Nothing, SKImage), limit, True)
                    Using surface = SharpenNoiseMaskOnGpu(gr, handover, limit)
                        If surface Is Nothing Then Return (m, CType(Nothing, SKImage), limit, False)
                        Return (m, surface.Snapshot(), limit, True)
                    End Using
                End Function, result, Nothing, Sub(late) late.Item2?.Dispose())
            If Not ran OrElse Not result.Ok Then
                If result.Mask IsNot Nothing Then DisposeImageOnGpu(result.Mask)
                NoteGpuFallback("Rauschschwelle vor der Kette: Karte gescheitert, rechnet auf dem Prozessor")
                Return False
            End If
            If measure Then
                entry.Measurement = result.Measurement
                entry.MeasuredOnGpu = True
                Interlocked.Increment(SharpenNoiseBeforeChainMeasuredOnGpu)
            End If
            If result.Mask IsNot Nothing Then
                Dim old As SKImage = Nothing
                Dim oldOnCard = False
                Dim stored = False
                SyncLock entry.Gate
                    ' Ein inzwischen ausgemusterter Eintrag ohne Benutzer gibt nichts mehr frei:
                    ' die Textur ginge sonst ohne Freigabe verloren.
                    If Not (entry.Retired AndAlso entry.Users <= 0) Then
                        old = entry.MaskImage
                        oldOnCard = entry.MaskImageOnCard
                        entry.MaskImage = result.Mask
                        entry.MaskImageLimit = result.Limit
                        entry.MaskImageOnCard = True
                        stored = True
                    End If
                End SyncLock
                If Not stored Then
                    DisposeImageOnGpu(result.Mask)
                    Return False
                End If
                DisposeNoiseMaskImage(old, oldOnCard)
                Interlocked.Increment(SharpenNoiseBeforeChainMasksBuilt)
            End If
            Return True
        End Function

        ' ── In der Schaerfestufe ─────────────────────────────────────────────────

        ''' <summary>Nimmt Schwelle und Maske der Fassung 1 fuer die Schaerfestufe dieses Laufs und
        ''' meldet einen Benutzer an (ReleaseSharpenNoiseBeforeChain). Wirft, wenn sie fehlen oder
        ''' nicht zu Rezept und Bild passen.</summary>
        Private Shared Function TakeSharpenNoiseBeforeChain(adj As ImageAdjustments, stageInput As SKBitmap) As SharpenNoiseBeforeChain
            Dim entry = _noiseBeforeChain
            Dim owner = _noiseBeforeChainFor
            ClearSharpenNoiseBeforeChain()
            If entry Is Nothing OrElse Not Object.ReferenceEquals(owner, adj) Then
                Throw New SharpenNoiseBeforeChainMissingException("Schaerfestufe ohne Rauschschwelle vor der Kette")
            End If
            If stageInput Is Nothing OrElse entry.Width <> stageInput.Width OrElse entry.Height <> stageInput.Height OrElse
               Not entry.HasMaskFor(entry.Measurement.Limit * SharpenNoiseThresholdFactor(adj)) Then
                Throw New SharpenNoiseBeforeChainMissingException("Rauschschwelle vor der Kette passt nicht zur Schaerfestufe")
            End If
            SyncLock entry.Gate
                entry.Users += 1
            End SyncLock
            Return entry
        End Function

        ''' <summary>Meldet den Benutzer ab; ein Eintrag ohne Zwischenspeicher gibt seine Textur dann frei.</summary>
        Private Shared Sub ReleaseSharpenNoiseBeforeChain(entry As SharpenNoiseBeforeChain)
            If entry Is Nothing Then Return
            Dim image As SKImage = Nothing
            Dim onCard = False
            SyncLock entry.Gate
                entry.Users -= 1
                If Not entry.Cached Then entry.Retired = True
                If entry.Retired AndAlso entry.Users <= 0 Then
                    image = entry.MaskImage
                    onCard = entry.MaskImageOnCard
                    entry.MaskImage = Nothing
                    entry.MaskImageLimit = -1
                End If
            End SyncLock
            DisposeNoiseMaskImage(image, onCard)
        End Sub

        ''' <summary>Die Maske fuer die Schaerfe auf dem Prozessor (auch die tiefe): die des Eintrags,
        ''' sonst einmal von der Karte gelesen. Nothing ohne Schwelle; wirft, wenn keine da ist.</summary>
        Private Shared Function NoiseMaskForCpu(entry As SharpenNoiseBeforeChain, limit As Single) As Single()
            If limit <= 0 Then Return Nothing
            Dim image As SKImage = Nothing
            Dim onCard = False
            SyncLock entry.Gate
                If entry.MaskLimit = limit Then Return entry.Mask
                If entry.MaskImage IsNot Nothing AndAlso entry.MaskImageLimit = limit Then
                    image = entry.MaskImage
                    onCard = entry.MaskImageOnCard
                End If
            End SyncLock
            Dim mask = If(image Is Nothing, Nothing, ReadNoiseMaskImage(image, onCard, entry.Width, entry.Height))
            If mask Is Nothing Then Throw New SharpenNoiseBeforeChainMissingException("Maske der Rauschschwelle vor der Kette nicht lesbar")
            SyncLock entry.Gate
                entry.Mask = mask
                entry.MaskLimit = limit
            End SyncLock
            Return mask
        End Function

        ''' <summary>Die Maske fuer die Schaerfe auf der Karte (auf dem GPU-Faden gerufen, im
        ''' Pruefmodus mit <paramref name="gr"/> Nothing): die Textur des Eintrags, sonst die Maske des
        ''' Prozessors einmal hochgeladen. Nothing, wenn keine passt; dann rechnet der Prozessor.</summary>
        Private Shared Function NoiseMaskImageFor(entry As SharpenNoiseBeforeChain, limit As Single, gr As GRContext) As SKImage
            Dim onCard = gr IsNot Nothing
            Dim mask As Single() = Nothing
            SyncLock entry.Gate
                If entry.MaskImage IsNot Nothing AndAlso entry.MaskImageLimit = limit AndAlso entry.MaskImageOnCard = onCard Then Return entry.MaskImage
                If entry.MaskLimit = limit Then mask = entry.Mask
            End SyncLock
            If mask Is Nothing Then Return Nothing
            Dim image = EncodeNoiseMask(mask, entry.Width, entry.Height)
            If image Is Nothing Then Return Nothing
            If onCard Then
                Dim texture = image.ToTextureImage(gr)
                image.Dispose()
                If texture Is Nothing Then Return Nothing
                CountGpuUpload()
                image = texture
            End If
            Dim old As SKImage = Nothing
            Dim oldOnCard = False
            SyncLock entry.Gate
                old = entry.MaskImage
                oldOnCard = entry.MaskImageOnCard
                entry.MaskImage = image
                entry.MaskImageLimit = limit
                entry.MaskImageOnCard = onCard
            End SyncLock
            ' Auf dem GPU-Faden darf eine Textur direkt gehen; vom Prozessorweg aus ueber den Faden.
            If old IsNot Nothing Then
                If oldOnCard AndAlso Not onCard Then DisposeImageOnGpu(old) Else old.Dispose()
            End If
            Return image
        End Function

        ''' <summary>Die Maske als Bild wie SharpenNoiseMaskCoding: 16 Bit, oberes Byte in Rot, unteres
        ''' in Gruen, deckend.</summary>
        Private Shared Function EncodeNoiseMask(mask As Single(), width As Integer, height As Integer) As SKImage
            If mask Is Nothing OrElse mask.Length < width * height Then Return Nothing
            Dim bytes = New Byte(width * height * 4 - 1) {}
            ForEachRow(width, height,
                Sub(y)
                    Dim at = y * width
                    For x = 0 To width - 1
                        Dim q = CInt(Math.Floor(Math.Clamp(mask(at + x), 0.0F, 1.0F) * 65535.0F + 0.5F))
                        Dim o = (at + x) * 4
                        bytes(o) = CByte(q >> 8)
                        bytes(o + 1) = CByte(q And &HFF)
                        bytes(o + 2) = 0
                        bytes(o + 3) = 255
                    Next
                End Sub)
            Dim info = New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)
            Dim handle = GCHandle.Alloc(bytes, GCHandleType.Pinned)
            Try
                Return SKImage.FromPixelCopy(info, handle.AddrOfPinnedObject(), width * 4)
            Finally
                handle.Free()
            End Try
        End Function

        ''' <summary>Liest eine kodierte Maske zurueck (von der Karte ueber ihren Faden).</summary>
        Private Shared Function ReadNoiseMaskImage(image As SKImage, onCard As Boolean, width As Integer, height As Integer) As Single()
            Dim info = New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)
            Dim bytes = New Byte(width * height * 4 - 1) {}
            Dim read As Boolean
            Dim handle = GCHandle.Alloc(bytes, GCHandleType.Pinned)
            Try
                Dim address = handle.AddrOfPinnedObject()
                If onCard Then
                    Dim ok = False
                    If Not GpuImageService.TryRun(Function(gr)
                                                      If gr IsNot Nothing Then
                                                          gr.Flush()
                                                          gr.Submit(True)
                                                      End If
                                                      Return image.ReadPixels(info, address, width * 4, 0, 0)
                                                  End Function, ok) Then Return Nothing
                    read = ok
                    If ok Then CountGpuReadback()
                Else
                    read = image.ReadPixels(info, address, width * 4, 0, 0)
                End If
            Finally
                handle.Free()
            End Try
            If Not read Then Return Nothing
            Dim mask = New Single(width * height - 1) {}
            ForEachRow(width, height,
                Sub(y)
                    Dim at = y * width
                    For x = 0 To width - 1
                        Dim o = (at + x) * 4
                        mask(at + x) = (bytes(o) * 256 + bytes(o + 1)) / 65535.0F
                    Next
                End Sub)
            Return mask
        End Function

        ' ── Kartenanzeige im Zug ─────────────────────────────────────────────────

        ''' <summary>Die Schwelle (ohne Faktor) des Ausgangsbilds der Kartenanzeige, das genau das
        ''' Bild vor der Kette ist: aus dem Zwischenspeicher, sonst hier gemessen und gemerkt. Im Zug
        ''' an einem Tonregler ist sie damit die richtige, nicht die der letzten Szene.</summary>
        Friend Shared Function NoiseBeforeChainLimitFor(baseKey As String, baseBitmap As SKBitmap) As Single?
            If baseBitmap Is Nothing Then Return Nothing
            Dim entry = CachedNoiseBeforeChain(baseKey)
            If entry IsNot Nothing AndAlso entry.Width = baseBitmap.Width AndAlso entry.Height = baseBitmap.Height Then
                Return entry.Measurement.Limit
            End If
            entry = New SharpenNoiseBeforeChain With {.Width = baseBitmap.Width, .Height = baseBitmap.Height,
                                                       .Cached = Not String.IsNullOrEmpty(baseKey)}
            Dim bitmap = baseBitmap
            entry.Measurement = PerformanceTraceService.Measure("Kartenanzeige: Rauschschwelle vor der Kette messen",
                                                                Function() MeasureSharpenNoiseBeforeChain(bitmap))
            Interlocked.Increment(SharpenNoiseBeforeChainMeasured)
            NoteNoiseBeforeChainMeasurement(entry, baseBitmap.Width, baseBitmap.Height)
            If Not String.IsNullOrEmpty(baseKey) Then RememberNoiseBeforeChain(baseKey, entry)
            Return entry.Measurement.Limit
        End Function

    End Class

End Namespace
