Imports System
Imports SkiaSharp

Namespace Services

    ' DIE KETTE ALS EINE SITZUNG AUF DER KARTE (Plan GRAFIKKARTE_UND_PROZESSOR.md, Schritt 2).
    '
    ' Vorher las die Punktkette ihr Ergebnis immer zurueck, auch wenn die Detailstufen gleich danach
    ' auf der Karte weiterrechneten: der Tonspeicher hielt ein Prozessorbild. Jetzt bleibt das
    ' Ergebnis auf der Karte (die Uebergabeflaeche der Punktkette), und zurueckgelesen wird erst,
    ' wenn eine Stufe es auf dem Prozessor braucht, sonst am Ende der Detailstufen.
    '
    ' DAS AUSSTEHENDE BILD. Die Kette reicht Bitmaps weiter. Das Ergebnis der Punktkette ist deshalb
    ' ein Bitmap mit Massen und Format des Ergebnisses, dessen Bildpunkte noch NICHT gelesen sind
    ' (IsGpuPending). Es lebt nur zwischen Punktkette und Ende der Detailstufen, in EINEM Durchlauf
    ' von ProcessBitmapBaseBeforeMaskedLayers auf einem Faden. Jede Stelle, die Bildpunkte auf dem
    ' Prozessor liest, geht dort ueber BringDetailSessionHome, und das holt ein ausstehendes Bild
    ' zuerst (MaterializeGpuPending). Uebernimmt eine Stufe der Karte die Flaeche, liest niemand die
    ' Bildpunkte; am Ende liest die Sitzung ihr Ergebnis zurueck, wie bisher.
    '
    ' ZWEI QUELLEN des Inhalts: die Uebergabeflaeche der Punktkette (gerade gerechnet) oder die
    ' gemerkte Textur der Detailstufen (der Tonspeicher auf der Karte, unten). Ist der Inhalt weg
    ' (Karte verloren, Textur ersetzt, Zuruecklesen gescheitert), gibt es kein Prozessorbild, auf dem
    ' sich die Stufen nachrechnen liessen. Dann wirft die Stelle GpuStateLostException, und
    ' ProcessBitmapBaseBeforeMaskedLayers rechnet den ganzen Durchlauf noch einmal auf dem
    ' Prozessor. Das kostet nur in diesem seltenen Fall Zeit, nie ein falsches Bild.
    '
    ' DER TONSPEICHER AUF DER KARTE. Der Tonspeicher (_toneCacheBitmap) haelt den Stand nach der
    ' Punktkette fuer jeden Zug an einem Detailregler. Auf dem Kartenweg wird er nicht mehr gefuellt
    ' (das waere das Zuruecklesen, das hier wegfaellt). Statt seiner gilt die gemerkte Textur der
    ' Detailstufen (_residentDetailSource), die jetzt auch aus der Uebergabe der Punktkette entsteht,
    ' unter demselben Namen (_detailSourceKey: Quelle, Groesse, Stempel, Schluessel des Tonspeichers).
    ' GetOrComputeBaseLocked fragt sie nach dem Tonspeicher (TakeGpuToneState) und reicht ein
    ' ausstehendes Bild in die Kette, das die Sitzung der Detailstufen ohne Hochladen nimmt. Der
    ' Prozessorweg und sein Tonspeicher bleiben unberuehrt.
    Partial Public Class ImageProcessor

        ''' <summary>Der Inhalt eines ausstehenden Bilds ist auf der Karte verloren; der Durchlauf
        ''' rechnet noch einmal auf dem Prozessor (siehe Kopf der Datei).</summary>
        Friend NotInheritable Class GpuStateLostException
            Inherits Exception

            Public Sub New(message As String)
                MyBase.New(message)
            End Sub
        End Class

        ''' <summary>Das ausstehende Bild dieses Fadens, die Stichproben seines Eingangs fuer die
        ''' Pruefung beim Zuruecklesen und, wenn es aus dem Tonspeicher der Karte kommt, der Name der
        ''' gemerkten Textur (sonst Nothing: Inhalt in der Uebergabe der Punktkette).</summary>
        <ThreadStatic> Private Shared _gpuPendingBitmap As SKBitmap
        <ThreadStatic> Private Shared _gpuPendingSample As GpuResultSample
        <ThreadStatic> Private Shared _gpuPendingResidentKey As String

        ''' <summary>Gesetzt von ProcessBitmapBaseBeforeMaskedLayers genau um die Punktkette: sie darf
        ''' ihr Ergebnis auf der Karte lassen. TryRunPointOpChainOnGpu nimmt den Schalter beim Eintritt
        ''' weg, eine andere Punktkette darin (Lichter, Ebenen) liest also wie bisher zurueck.</summary>
        <ThreadStatic> Private Shared _pointChainMayDefer As Boolean

        ''' <summary>Wie oft ein ausstehendes Bild doch zurueckgelesen und wie oft ein Durchlauf wegen
        ''' verlorenen Inhalts auf dem Prozessor wiederholt wurde; fuer den Pruefstand.</summary>
        Friend Shared GpuPendingMaterialized As Integer
        Friend Shared GpuPendingLostReruns As Integer

        ''' <summary>Jedes Hochladen eines Bilds und jedes Zuruecklesen der Ketten (Punktkette,
        ''' Detailstufen, Farbrauschen, Ebenen), gezaehlt fuer den Pruefstand: die Zahl je Vorschau ist
        ''' stabil, Zeiten schwanken mit der Last.</summary>
        Friend Shared GpuChainUploads As Integer
        Friend Shared GpuChainReadbacks As Integer

        Private Shared Sub CountGpuUpload()
            Threading.Interlocked.Increment(GpuChainUploads)
        End Sub

        Private Shared Sub CountGpuReadback()
            Threading.Interlocked.Increment(GpuChainReadbacks)
        End Sub

        ''' <summary>Pruefschalter: das naechste Holen eines ausstehenden Bilds scheitert, als waere
        ''' die Karte verloren. Setzt sich nach einem Gebrauch zurueck.</summary>
        Friend Shared FailNextPendingMaterializeForCheck As Boolean = False

        Friend Shared Function IsGpuPending(bitmap As SKBitmap) As Boolean
            Return bitmap IsNot Nothing AndAlso Object.ReferenceEquals(bitmap, _gpuPendingBitmap)
        End Function

        Private Shared Sub ClearGpuPending()
            _gpuPendingBitmap = Nothing
            _gpuPendingSample = Nothing
            _gpuPendingResidentKey = Nothing
        End Sub

        ''' <summary>Die Stichproben des Eingangs eines ausstehenden Bilds (fuer die Sitzung, die es
        ''' uebernimmt), sonst Nothing.</summary>
        Private Shared Function GpuPendingSampleFor(bitmap As SKBitmap) As GpuResultSample
            Return If(IsGpuPending(bitmap), _gpuPendingSample, Nothing)
        End Function

        ''' <summary>Der Name der gemerkten Textur, aus der ein ausstehendes Bild kommt, sonst Nothing.</summary>
        Private Shared Function GpuPendingResidentKeyFor(bitmap As SKBitmap) As String
            Return If(IsGpuPending(bitmap), _gpuPendingResidentKey, Nothing)
        End Function

        ''' <summary>Meldet ein ausstehendes Bild an. Es gibt hoechstens eines je Faden.</summary>
        Private Shared Function NewGpuPending(info As SKImageInfo, sample As GpuResultSample, residentKey As String) As SKBitmap
            Dim placeholder = New SKBitmap(info)
            _gpuPendingBitmap = placeholder
            _gpuPendingSample = sample
            _gpuPendingResidentKey = residentKey
            Return placeholder
        End Function

        ''' <summary>Liest die Bildpunkte eines ausstehenden Bilds von der Karte und ersetzt es durch
        ''' das gelesene Bitmap; jedes andere Bild bleibt, wie es ist. Ist der Inhalt verloren, wirft
        ''' es GpuStateLostException.</summary>
        Private Shared Function MaterializeGpuPending(processed As SKBitmap, ByRef owned As Boolean) As SKBitmap
            If Not IsGpuPending(processed) Then Return processed
            Dim sample = _gpuPendingSample
            Dim residentKey = _gpuPendingResidentKey
            ClearGpuPending()
            Dim info = processed.Info
            Dim back As SKBitmap = Nothing
            If FailNextPendingMaterializeForCheck Then
                FailNextPendingMaterializeForCheck = False
            ElseIf residentKey Is Nothing Then
                ' Die Uebergabe der Punktkette bleibt dabei liegen: eine Stufe der Karte danach nimmt
                ' sie weiter ohne Hochladen.
                Dim surface = If(Object.ReferenceEquals(_pointOpHandoverBitmap, processed), _pointOpHandoverSurface, Nothing)
                If surface IsNot Nothing Then
                    back = PerformanceTraceService.Measure("Pixel: Punktkette, Zuruecklesen",
                                                           Function() ReadGpuSurface(surface, info))
                    ' Das gelesene Bild ist jetzt das Ergebnis der Punktkette, die Uebergabe gilt dafuer.
                    If back IsNot Nothing Then _pointOpHandoverBitmap = back
                End If
            Else
                back = PerformanceTraceService.Measure("Pixel: Tonspeicher der Karte, Zuruecklesen",
                                                       Function() ReadResidentDetailSource(residentKey, info))
            End If
            If back IsNot Nothing AndAlso Not AcceptGpuResult(JudgeGpuResult(sample, back), "Punktkette") Then
                back.Dispose()
                back = Nothing
            End If
            If back Is Nothing Then
                Throw New GpuStateLostException("Das Ergebnis auf der Grafikkarte ist verloren")
            End If
            Threading.Interlocked.Increment(GpuPendingMaterialized)
            Return ReplaceBitmapOwned(processed, back, owned)
        End Function

        ''' <summary>Liest eine Flaeche der Karte in ein neues Bitmap; angelegt im Auftrag, damit ein
        ''' verspaeteter Auftrag nie in ein freigegebenes Bitmap schreibt. Nothing beim Scheitern.</summary>
        Private Shared Function ReadGpuSurface(surface As SKSurface, info As SKImageInfo) As SKBitmap
            Dim result As SKBitmap = Nothing
            If Not GpuImageService.TryRun(
                Function(gr)
                    gr.Flush()
                    gr.Submit(True)
                    Dim bmp = New SKBitmap(info)
                    If Not surface.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0) Then
                        bmp.Dispose()
                        Return Nothing
                    End If
                    CountGpuReadback()
                    Return bmp
                End Function, result, Nothing, Sub(late) late?.Dispose()) Then Return Nothing
            Return result
        End Function

        ''' <summary>Liest die gemerkte Textur der Detailstufen, wenn sie noch diesen Namen traegt.</summary>
        Private Shared Function ReadResidentDetailSource(key As String, info As SKImageInfo) As SKBitmap
            Dim result As SKBitmap = Nothing
            If Not GpuImageService.TryRun(
                Function(gr)
                    Dim texture = TakeResidentDetailSource(gr, key)
                    If texture Is Nothing Then Return Nothing
                    Dim bmp = New SKBitmap(info)
                    Using surface = SKSurface.Create(gr, False, New SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul))
                        If surface Is Nothing Then
                            bmp.Dispose()
                            Return Nothing
                        End If
                        Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                            surface.Canvas.DrawImage(texture, 0, 0, paint)
                        End Using
                        gr.Flush()
                        gr.Submit(True)
                        If Not surface.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0) Then
                            bmp.Dispose()
                            Return Nothing
                        End If
                    End Using
                    CountGpuReadback()
                    Return bmp
                End Function, result, Nothing, Sub(late) late?.Dispose()) Then Return Nothing
            Return result
        End Function

        ''' <summary>Der Tonspeicher auf der Karte: ein ausstehendes Bild aus der gemerkten Textur der
        ''' Detailstufen, wenn sie zu Quelle, Stempel und Schluessel des Tonspeichers passt und die
        ''' Detailstufen auf der Karte rechnen werden. Sonst Nothing, und die Kette rechnet wie bisher.</summary>
        Private Shared Function TakeGpuToneState(source As SKBitmap, stamp As Long, toneKey As String) As SKBitmap
            If source Is Nothing OrElse toneKey Is Nothing Then Return Nothing
            If DetailStageShadersOnRaster OrElse Not GpuImageService.Enabled OrElse _gpuForcedOffOnThisThread Then Return Nothing
            If _gpuPendingBitmap IsNot Nothing Then Return Nothing
            If LastGpuCheck.State <> GpuCheckState.Works OrElse Not GpuImageService.IsAvailable Then Return Nothing
            Dim info As SKImageInfo
            Dim sample As GpuResultSample = Nothing
            Dim key As String = Nothing
            SyncLock _residentDetailLock
                If _residentDetailSource Is Nothing OrElse _residentDetailKey Is Nothing Then Return Nothing
                info = _residentDetailInfo
                key = $"{SourceIdentity(source)}|{info.Width}x{info.Height}|{stamp}|{toneKey}"
                If Not String.Equals(_residentDetailKey, key, StringComparison.Ordinal) Then Return Nothing
                sample = _residentDetailSample
            End SyncLock
            If info.Width <= 0 OrElse info.Height <= 0 OrElse CLng(info.Width) * info.Height < GpuMinimumPixels Then Return Nothing
            Return NewGpuPending(info, sample, key)
        End Function

        ' ── Vom Farbrauschen zur Punktkette ohne neues Hochladen ──────────────────
        '
        ' Das Farbrauschen rechnet in einer eigenen Sitzung und liest zurueck: sein Ergebnis braucht
        ' der Prozessor fuer den Zwischenspeicher nach dem Farbrauschen und fuer das Raster der
        ' oertlichen Basis. Die Punktkette danach lud dasselbe Bild wieder hoch. Jetzt bleibt die
        ' Flaeche als Textur liegen, und die Punktkette rechnet darauf, wenn sie genau mit diesem
        ' Ergebnis beginnt (TakeColorNoiseHandover). Nur um diese beiden Stufen herum
        ' (ProcessBitmapBaseBeforeMaskedLayers), je Faden.

        <ThreadStatic> Private Shared _keepColorNoiseHandover As Boolean
        <ThreadStatic> Private Shared _colorNoiseHandoverBitmap As SKBitmap
        <ThreadStatic> Private Shared _colorNoiseHandoverImage As SKImage

        ''' <summary>Merkt die Textur des Farbrauschens zu seinem zurueckgelesenen Ergebnis.</summary>
        Private Shared Sub SetColorNoiseHandover(result As SKBitmap, image As SKImage)
            ReleaseColorNoiseHandover()
            _colorNoiseHandoverBitmap = result
            _colorNoiseHandoverImage = image
        End Sub

        ''' <summary>Die Textur des Farbrauschens, wenn <paramref name="current"/> genau sein Ergebnis
        ''' ist; sonst Nothing (eine nicht passende geht frei). Der Aufrufer gibt sie frei.</summary>
        Private Shared Function TakeColorNoiseHandover(current As SKBitmap) As SKImage
            Dim image = _colorNoiseHandoverImage
            Dim matches = image IsNot Nothing AndAlso Object.ReferenceEquals(current, _colorNoiseHandoverBitmap)
            _colorNoiseHandoverImage = Nothing
            _colorNoiseHandoverBitmap = Nothing
            If matches Then Return image
            If image IsNot Nothing Then DisposeImageOnGpu(image)
            Return Nothing
        End Function

        Private Shared Sub ReleaseColorNoiseHandover()
            Dim image = _colorNoiseHandoverImage
            _colorNoiseHandoverImage = Nothing
            _colorNoiseHandoverBitmap = Nothing
            If image IsNot Nothing Then DisposeImageOnGpu(image)
        End Sub

        Private Shared Sub DisposeImageOnGpu(image As SKImage)
            Dim ignored As Boolean
            GpuImageService.TryRun(Function(gr)
                                       image.Dispose()
                                       Return True
                                   End Function, ignored)
        End Sub

        ''' <summary>Eine Stufe, die das Bild unveraendert auf eine eigene Flaeche zeichnet: so
        ''' uebernimmt eine Sitzung ein ausstehendes Bild fuer eine Messung ohne Stufe davor.</summary>
        Private Shared Function CopyStageOnGpu(gr As GRContext, image As SKImage) As SKSurface
            Dim surface = NewStageSurface(gr, image.Width, image.Height)
            If surface Is Nothing Then Return Nothing
            Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                surface.Canvas.DrawImage(image, 0, 0, paint)
            End Using
            Return surface
        End Function

    End Class

End Namespace
