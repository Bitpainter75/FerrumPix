Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Der Arbeitsstand im gespeicherten Ergebnis (Plan ZUSAMMENFUEGEN.md, Stufe V5, Fahrplan Punkt 12):
    ' was beim Speichern in die Datei kommt. Format und Lesen stehen in Services/MergeSessionFile.vb.
    Partial Public Class MergeViewModel

        ''' <summary>Der Arbeitsstand eines Zwischenstands, so wie er gerechnet wurde: Quellen (alle, auch
        ''' ausgeschlossene), Bezugsaufnahme, Masken je Aufnahme samt Bestandteilen und fertigem Raster,
        ''' Lage von Hand, Bereich fuer die Ausrichtung, Einstellungen und die Pinselquellen. Pfade relativ
        ''' zu <paramref name="target"/>. Nothing ohne Zwischenstand.</summary>
        Friend Function BuildSession(checkpoint As MergeCheckpoint, target As String) As MergeSession
            Return BuildSessionFor(checkpoint, target, _kind, IsImageSeries, _paths, Checkpoints)
        End Function

        ''' <summary>Wie <see cref="BuildSession"/>, ohne Ansicht: auch jede Reihe eines Auftrags mit
        ''' mehreren Reihen traegt ihren Arbeitsstand.</summary>
        ''' <param name="paths">Alle Aufnahmen der Reihe, die erste gibt dem Ergebnis den Namen.</param>
        ''' <param name="others">Die Zwischenstaende, aus denen Pinselquellen stammen koennen.</param>
        Private Shared Function BuildSessionFor(checkpoint As MergeCheckpoint, target As String, kind As MergeKind, imageSeries As Boolean,
                                                paths As IReadOnlyList(Of String), others As IEnumerable(Of MergeCheckpoint)) As MergeSession
            If checkpoint Is Nothing Then Return Nothing
            Dim session As New MergeSession With {
                .Version = MergeSessionFile.FormatVersion,
                .Kind = If(kind = MergeKind.FocusStack, "stack", "hdr"),
                .ImageSeries = imageSeries,
                .ResultWidth = checkpoint.Width, .ResultHeight = checkpoint.Height,
                .Blend = checkpoint.Blend.ToString(),
                .GhostLevel = checkpoint.GhostLevel.ToString(),
                .DenoiseMode = If(checkpoint.DenoiseMode, ""),
                .DenoiseStrength = checkpoint.DenoiseStrength, .DenoiseGrain = checkpoint.DenoiseGrain,
                .HaloProtection = checkpoint.HaloProtection,
                .SmoothFeaturelessPercent = checkpoint.SmoothFeaturelessPercent,
                .AutoStartRecipe = checkpoint.AutoStartRecipe, .CropToCommon = checkpoint.CropToCommon}
            If checkpoint.CropRect.HasValue Then
                Dim crop = checkpoint.CropRect.Value
                session.Crop = New MergeSessionRect With {.Left = crop.X, .Top = crop.Y, .Right = crop.Right, .Bottom = crop.Bottom}
            End If
            If Not checkpoint.AlignmentRegion.IsWhole Then
                Dim region = checkpoint.AlignmentRegion
                session.AlignmentRegion = New MergeSessionRect With {.Left = region.Left, .Top = region.Top, .Right = region.Right, .Bottom = region.Bottom}
            End If
            For Each path In paths
                Dim source = MergeSessionFile.DescribeSource(path, target)
                source.Included = checkpoint.Included.Contains(path)
                Dim offset = MergeAlignmentOffset.Lookup(checkpoint.Offsets, path)
                source.OffsetX = offset.X
                source.OffsetY = offset.Y
                source.Mask = SessionMask(checkpoint, path)
                If String.Equals(path, checkpoint.Reference, StringComparison.Ordinal) Then session.Reference = session.Sources.Count
                If String.Equals(path, checkpoint.GhostBasePath, StringComparison.Ordinal) Then session.GhostBase = session.Sources.Count
                session.Sources.Add(source)
            Next
            ' Die Pinselquellen: Masken, deren Schluessel keine Aufnahme ist, gehoeren zu frueheren Ergebnissen.
            Dim known As New HashSet(Of String)(paths, StringComparer.Ordinal)
            For Each key In checkpoint.Masks.Keys.Where(Function(k) Not known.Contains(k)).OrderBy(Function(k) k, StringComparer.Ordinal)
                Dim mask = SessionMask(checkpoint, key)
                If mask Is Nothing Then Continue For
                Dim origin = others.FirstOrDefault(Function(c) String.Equals(c.WorkResultPath, key, StringComparison.Ordinal))
                session.BrushSources.Add(New MergeSessionBrushSource With {.Title = If(origin?.Title, ""), .Mask = mask})
            Next
            ' Karte und gefundene Abbildungen (Fassung 2), Nummern als Stellen in den Quellen.
            Dim indexOf As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            For i = 0 To paths.Count - 1
                indexOf(paths(i)) = i
            Next
            Dim lookup = Function(p As String) As Integer
                             Dim index As Integer
                             Return If(p IsNot Nothing AndAlso indexOf.TryGetValue(p, index), index, -1)
                         End Function
            Dim map = If(checkpoint.LastStack?.Result?.OriginMap, checkpoint.LastHdr?.Result?.OriginMap)
            session.OriginMap = MergeSessionFile.OriginMapToData(map, checkpoint.MapPaths.Select(lookup))
            If Not checkpoint.IsPreview Then session.Alignments = SessionAlignments(checkpoint, lookup)
            Return session
        End Function

        ''' <summary>Die gefundenen Abbildungen des Zwischenstands fuer den Arbeitsstand; Nothing bei einer
        ''' Vorschau oder ohne Lauf.</summary>
        Private Shared Function SessionAlignments(checkpoint As MergeCheckpoint, lookup As Func(Of String, Integer)) As MergeSessionAlignments
            Dim result As New MergeSessionAlignments With {
                .Reference = lookup(checkpoint.Reference), .Width = checkpoint.Width, .Height = checkpoint.Height}
            If Not checkpoint.AlignmentRegion.IsWhole Then
                Dim r = checkpoint.AlignmentRegion
                result.Region = New MergeSessionRect With {.Left = r.Left, .Top = r.Top, .Right = r.Right, .Bottom = r.Bottom}
            End If
            Dim common As SkiaSharp.SKRectI?
            If checkpoint.LastStack?.Result IsNot Nothing Then
                Dim stack = checkpoint.LastStack.Result
                common = stack.CommonRect
                result.CommonAreaFraction = stack.CommonAreaFraction
                result.FailedAlignments = stack.FailedAlignments
                For Each report In stack.Frames
                    Dim index = lookup(report.Path)
                    If index >= 0 Then result.Frames.Add(MergeSessionFile.StackFrameToData(report, index, lookup(report.PreviousPath)))
                Next
            ElseIf checkpoint.LastHdr?.Result IsNot Nothing Then
                Dim hdr = checkpoint.LastHdr.Result
                common = hdr.CommonRect
                result.CommonAreaFraction = hdr.CommonAreaFraction
                result.FailedAlignments = hdr.FailedAlignments
                For Each report In hdr.Frames
                    Dim index = lookup(report.Path)
                    If index >= 0 Then result.Frames.Add(MergeSessionFile.HdrFrameToData(report, index))
                Next
            Else
                Return Nothing
            End If
            If common.HasValue Then
                Dim c = common.Value
                result.CommonRect = New MergeSessionRect With {.Left = c.Left, .Top = c.Top, .Right = c.Right, .Bottom = c.Bottom}
            End If
            Return If(result.Reference < 0 OrElse result.Frames.Count = 0, Nothing, result)
        End Function

        ''' <summary>Oeffnet die Arbeitsflaeche aus einem gespeicherten Ergebnis mit Arbeitsstand: die
        ''' gefundenen Quellen als Liste, das Ergebnis rechts als Zwischenstand "Gespeichertes Ergebnis"
        ''' (gespeichert, also ohne Rueckfrage beim Verlassen; Speichern legt erst nach einem neuen Lauf
        ''' eine NEUE Datei an, <see cref="HdrMergeService.TargetPathFor"/> nummeriert), dazu Masken,
        ''' Lage von Hand, Bereich und Einstellungen. Was fehlt oder anders ist, steht einzeln im
        ''' Hinweis der Liste. In den Fotobestand schreibt das Oeffnen nichts.</summary>
        Friend Async Function LoadSessionAsync(resultPath As String, read As MergeSessionReadResult) As Task
            Dim session = read.Session
            Dim statuses = Await Task.Run(Function() MergeSessionFile.ResolveSources(session, resultPath))
            Dim found = statuses.Where(Function(s) s.FoundPath.Length > 0).Select(Function(s) s.FoundPath).ToList()
            Dim kind = If(String.Equals(session.Kind, "stack", StringComparison.OrdinalIgnoreCase), MergeKind.FocusStack, MergeKind.Hdr)
            Dim firstName = If(IO.Path.GetFileName(If(session.Sources.FirstOrDefault()?.Path, "")), "")
            If Not Await LoadAsync(kind, found, FirstSourceBeside(resultPath, firstName, kind)) Then Return
            Dim generation = _loadGeneration

            ' Einstellungen, die der Zwischenstand selbst nicht zurueckholt; vor ihm, damit er zuletzt gilt.
            Dim denoise = If(session.DenoiseMode, "")
            If denoise.Length > 0 Then SetDialogBatchDenoiseMode(denoise)
            If session.DenoiseStrength.HasValue Then DialogBatchDenoiseStrength = session.DenoiseStrength.Value
            If session.DenoiseGrain.HasValue Then DialogBatchDenoiseGrain = session.DenoiseGrain.Value
            If session.AutoStartRecipe.HasValue Then AutoStartRecipe = session.AutoStartRecipe.Value
            If session.CropToCommon.HasValue Then CropToCommon = session.CropToCommon.Value

            Dim notes As New List(Of String)()
            If read.IsNewerVersion Then notes.Add(LocalizationService.T("Diese Datei stammt aus einer neueren Fassung; was diese Fassung nicht kennt, fehlt."))
            Dim checkpoint As New MergeCheckpoint With {
                .Number = 0, .Title = LocalizationService.T("Gespeichertes Ergebnis"), .WorkResultPath = resultPath,
                .Width = session.ResultWidth, .Height = session.ResultHeight,
                .Blend = ParseEnum(session.Blend, FocusBlendMethod.Pyramid),
                .GhostLevel = ParseEnum(session.GhostLevel, DefaultGhostLevelFor(kind, session.ImageSeries)),
                .HaloProtection = If(session.HaloProtection, SessionHaloProtectionIfMissing),
                .SmoothFeaturelessPercent = If(session.SmoothFeaturelessPercent, DefaultSmoothFeaturelessPercent),
                .DenoiseMode = _denoiseMode, .DenoiseStrength = _denoiseStrength, .DenoiseGrain = _denoiseGrain,
                .AutoStartRecipe = _autoStartRecipe, .CropToCommon = _cropToCommon}
            checkpoint.SavedPath = resultPath
            If session.Crop IsNot Nothing Then
                Dim c = session.Crop
                checkpoint.CropRect = New Avalonia.Rect(c.Left, c.Top, Math.Max(0.0, c.Right - c.Left), Math.Max(0.0, c.Bottom - c.Top))
            End If
            If session.AlignmentRegion IsNot Nothing Then
                Dim r = session.AlignmentRegion
                checkpoint.AlignmentRegion = New MergeAlignmentRegion(r.Left, r.Top, r.Right, r.Bottom)
            End If
            For i = 0 To statuses.Count - 1
                Dim status = statuses(i)
                Dim source = status.Source
                Dim name = If(IO.Path.GetFileName(If(source.Path, "")), "")
                Select Case status.State
                    Case MergeSourceState.Missing
                        notes.Add(String.Format(LocalizationService.T("Fehlende Aufnahme: {0}"), name))
                        If source.Mask IsNot Nothing Then
                            notes.Add(String.Format(LocalizationService.T("Die Maske von {0} bleibt in der Datei, wirkt aber erst wieder, wenn die Aufnahme da ist."), name))
                        End If
                        Continue For
                    Case MergeSourceState.Changed
                        notes.Add(String.Format(LocalizationService.T("Seit dem Speichern geändert: {0}"), name))
                    Case MergeSourceState.Moved
                        notes.Add(String.Format(LocalizationService.T("An anderem Ort gefunden: {0}"), status.FoundPath))
                End Select
                Dim path = status.FoundPath
                If source.Included Then checkpoint.Included.Add(path)
                If source.OffsetX <> 0 OrElse source.OffsetY <> 0 Then
                    checkpoint.Offsets(path) = New MergeAlignmentOffset(source.OffsetX, source.OffsetY)
                End If
                If i = session.Reference Then checkpoint.Reference = path
                If i = session.GhostBase Then checkpoint.GhostBasePath = path
                If source.Mask Is Nothing Then Continue For
                Try
                    checkpoint.Masks(path) = MergeSessionFile.MaskRasterFromData(source.Mask)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Merge.SessionMask", ex)
                    notes.Add(String.Format(LocalizationService.T("Die Maske von {0} ist beschädigt und fehlt."), name))
                    Continue For
                End Try
                Try
                    Dim shape = MergeSessionFile.MaskShapeFromData(source.Mask)
                    If shape IsNot Nothing Then checkpoint.Shapes(path) = shape
                Catch ex As Exception
                    DiagnosticLogService.LogException("Merge.SessionShape", ex)
                End Try
                If Not checkpoint.Shapes.ContainsKey(path) Then
                    notes.Add(String.Format(LocalizationService.T("Die Maske von {0} steht als festes Raster da; ihre Bestandteile lassen sich nicht mehr bearbeiten."), name))
                End If
            Next
            ' Ohne gefundene Bezugsaufnahme gilt die, die das Laden gewaehlt hat.
            If checkpoint.Reference.Length = 0 Then
                Dim fallback = Rows.FirstOrDefault(Function(r) r.IsReference)
                If fallback IsNot Nothing Then
                    checkpoint.Reference = fallback.Source.Path
                    If session.Reference >= 0 Then notes.Add(String.Format(LocalizationService.T("Die Bezugsaufnahme fehlt; als Bezugsaufnahme gilt jetzt {0}."), fallback.FileName))
                End If
            End If
            If session.BrushSources.Count > 0 Then
                notes.Add(String.Format(LocalizationService.T("Pinselquellen aus früheren Zwischenständen: {0}. Sie sind vermerkt, lassen sich aber nicht mehr als Quelle wählen."), session.BrushSources.Count))
            End If
            Dim missing = statuses.Count - found.Count
            If missing > 0 Then
                notes.Add(If(found.Count >= 2,
                    String.Format(LocalizationService.T("{0} von {1} Aufnahmen gefunden. Das gespeicherte Ergebnis steht rechts; ein neuer Lauf nimmt nur die gefundenen Aufnahmen."), found.Count, statuses.Count),
                    LocalizationService.T("Für einen neuen Lauf sind zu wenige Aufnahmen da. Das gespeicherte Ergebnis und seine Einstellungen lassen sich ansehen.")))
            End If

            ' Das Ergebnis rechts in voller Flaeche (der Zuschnitt liegt als Rahmen darueber); ohne
            ' Startrezept mit den Startwerten.
            Dim focusStack = kind = MergeKind.FocusStack
            Dim start = MergeCommonCrop.WithoutCrop(Await Task.Run(Function() RawSidecarService.TryRead(resultPath)))
            Dim restored = RestoreRun(session, statuses, checkpoint, kind, start, resultPath, notes)
            Dim map = restored.Map
            Dim colors = MarkColorsByFrame(checkpoint.MapPaths)
            For i = 0 To checkpoint.MapPaths.Count - 1
                If checkpoint.MapPaths(i).Length = 0 Then colors(i) = NoSourceColor
            Next
            Dim rendered = Await Task.Run(Function() RenderResultLayers(resultPath, start, map, colors, focusStack))
            ' Inzwischen verlassen oder eine andere Reihe geladen: dieses Ergebnis gehoert dort nicht hin.
            If generation <> _loadGeneration Then
                DisposeResultLayers(rendered)
                Return
            End If
            checkpoint.ResultBitmap = rendered.Result
            checkpoint.Thumbnail = rendered.Result
            checkpoint.OriginBitmap = rendered.Origin
            checkpoint.GhostBitmap = rendered.Ghost
            checkpoint.SecondBitmap = rendered.Second
            checkpoint.Detail = String.Format(LocalizationService.T("{0} Aufnahmen, {1} mit Maske"), checkpoint.Included.Count, checkpoint.Masks.Count)
            Checkpoints.Insert(0, checkpoint)
            Me.RaisePropertyChanged(NameOf(HasCheckpoints))
            RaisePanelTabChanged()
            ' Ein eben abgebrochener Lauf rechnet noch bis zum Ende seines Schritts; solange nimmt die
            ' Arbeitsflaeche keinen Zwischenstand an.
            While _isRunning OrElse _isSaving
                Await Task.Delay(50)
            End While
            If generation <> _loadGeneration Then Return
            RestoreCheckpoint(checkpoint)
            ' Die gespeicherten Abbildungen gelten wie die eines vollen Laufs: Vorschau, Ausschliessen,
            ' Ebenen und Differenz brauchen keinen neuen Lauf.
            If restored.Aligned Then
                RememberFullAlignments(checkpoint.Reference, checkpoint.Width, checkpoint.Height, restored.Region)
                If focusStack Then
                    MarkAlignment(checkpoint.LastStack.Result.Frames.Select(Function(f) (f.Path, f.PlacedTransform(), f.AlignmentFailed)).ToList())
                Else
                    MarkAlignment(checkpoint.LastHdr.Result.Frames.Select(Function(f) (f.Path, f.PlacedTransform(), f.AlignmentFailed)).ToList())
                End If
            End If
            IsResultOutdated = False
            If notes.Count > 0 Then
                ProblemText = String.Join(Environment.NewLine, {ProblemText}.Concat(notes).Where(Function(t) Not String.IsNullOrEmpty(t)))
            End If
            SavedPath = resultPath
            StatusText = String.Format(LocalizationService.T("Gespeichertes Ergebnis geöffnet: {0}"), IO.Path.GetFileName(resultPath))
        End Function

        ''' <summary>Die Quelle, neben der ein neues Ergebnis entsteht, wenn die Arbeitsflaeche aus einem
        ''' gespeicherten geoeffnet ist: im Ordner des gespeicherten, nicht in dem der Aufnahmen (die
        ''' koennen verschoben sein oder als geholte Serverbilder nur im Temp-Ordner liegen). Der Stamm
        ''' kommt aus dem Namen des Ergebnisses ohne Zusatz und Nummer; ein umbenanntes nimmt den der
        ''' ersten Aufnahme.</summary>
        Friend Shared Function FirstSourceBeside(resultPath As String, firstName As String, kind As MergeKind) As String
            Dim folder = If(IO.Path.GetDirectoryName(resultPath), "")
            Dim suffix = If(kind = MergeKind.FocusStack, FocusStackService.FileSuffix, HdrMergeService.FileSuffix)
            Dim found = Text.RegularExpressions.Regex.Match(IO.Path.GetFileNameWithoutExtension(resultPath),
                                                            "^(.+)" & Text.RegularExpressions.Regex.Escape(suffix) & "(_\d+)?$")
            If found.Success Then Return IO.Path.Combine(folder, found.Groups(1).Value & IO.Path.GetExtension(resultPath))
            Return IO.Path.Combine(folder, If(String.IsNullOrEmpty(firstName), IO.Path.GetFileName(resultPath), firstName))
        End Function

        ''' <summary>Holt Karte und gefundene Abbildungen des gespeicherten Laufs in den Zwischenstand
        ''' (<see cref="MergeCheckpoint.LastHdr"/> bzw. <see cref="MergeCheckpoint.LastStack"/>, dazu
        ''' <see cref="MergeCheckpoint.MapPaths"/>, fehlende Quellen leer). Die Abbildungen gelten nur, wenn
        ''' keine Quelle seit dem Speichern geaendert ist und die Bezugsaufnahme des Laufs da ist; sonst
        ''' sagt ein Hinweis, dass erst ein neuer Lauf sie wieder liefert. Die Schaerfe je Feld der Karte
        ''' (Auswertung des Fokusstapels) kommt nur mit, wenn keine Quelle geaendert ist.</summary>
        Private Shared Function RestoreRun(session As MergeSession, statuses As List(Of MergeSourceStatus), checkpoint As MergeCheckpoint,
                                           kind As MergeKind, start As ImageAdjustments, resultPath As String,
                                           notes As List(Of String)) As (Map As MergeOriginMap, Aligned As Boolean, Region As MergeAlignmentRegion)
            Dim pathAt = Function(index As Integer) As String
                             Return If(index >= 0 AndAlso index < statuses.Count, If(statuses(index).FoundPath, ""), "")
                         End Function
            ' Die Auswertung je Feld (Anteile, Luecken) nur, solange keine Quelle seit dem Speichern
            ' geaendert ist; sonst sagt der Hinweis unten, dass erst ein neuer Lauf gilt.
            Dim map = MergeSessionFile.OriginMapFromData(session.OriginMap,
                                                         withSharpness:=Not statuses.Any(Function(s) s.State = MergeSourceState.Changed))
            If map IsNot Nothing Then checkpoint.MapPaths = session.OriginMap.MapSources.Select(pathAt).ToList()
            Dim data = session.Alignments
            Dim region As New MergeAlignmentRegion()
            Dim frames As New List(Of MergeSessionFrameAlignment)()
            If data IsNot Nothing Then
                Dim usable = Not statuses.Any(Function(s) s.State = MergeSourceState.Changed) AndAlso
                             pathAt(data.Reference).Length > 0 AndAlso
                             String.Equals(pathAt(data.Reference), checkpoint.Reference, StringComparison.Ordinal)
                If usable Then
                    frames = If(data.Frames, New List(Of MergeSessionFrameAlignment)()).Where(Function(f) f IsNot Nothing AndAlso pathAt(f.Source).Length > 0).ToList()
                    If data.Region IsNot Nothing Then region = New MergeAlignmentRegion(data.Region.Left, data.Region.Top, data.Region.Right, data.Region.Bottom)
                Else
                    notes.Add(LocalizationService.T("Die gespeicherte Ausrichtung gilt nicht mehr, weil Aufnahmen fehlen oder geändert sind. Vorschau, Ebenen und Differenz brauchen erst einen neuen Lauf."))
                End If
            End If
            If map Is Nothing AndAlso frames.Count = 0 Then Return (Nothing, False, region)
            Dim common As SkiaSharp.SKRectI? = Nothing
            If frames.Count > 0 AndAlso data.CommonRect IsNot Nothing Then
                Dim c = data.CommonRect
                ' Eine beschaedigte Datei kann hier jede Zahl tragen; CInt wirft ausserhalb von Integer.
                If {c.Left, c.Top, c.Right, c.Bottom}.All(Function(v) Math.Abs(v) < 1000000.0) Then
                    common = New SkiaSharp.SKRectI(CInt(c.Left), CInt(c.Top), CInt(c.Right), CInt(c.Bottom))
                End If
            End If
            Dim offsetOf = Function(p As String) MergeAlignmentOffset.Lookup(checkpoint.Offsets, p)
            If kind = MergeKind.FocusStack Then
                Dim result As New FocusStackResult With {.OriginMap = map}
                For Each f In frames
                    Dim report = MergeSessionFile.StackFrameFromData(f, pathAt(f.Source), pathAt(f.Previous), offsetOf(pathAt(f.Source)))
                    If report IsNot Nothing Then result.Frames.Add(report)
                Next
                If result.Frames.Count > 0 Then
                    result.CommonRect = common
                    result.CommonAreaFraction = data.CommonAreaFraction
                    result.FailedAlignments = data.FailedAlignments
                End If
                checkpoint.LastStack = New FocusStackOutcome With {
                    .Success = True, .TargetPath = resultPath, .Result = result, .StartRecipe = start,
                    .ResultWidth = checkpoint.Width, .ResultHeight = checkpoint.Height, .IsImageSeries = session.ImageSeries}
                Return (map, result.Frames.Count > 0, region)
            End If
            Dim hdr As New HdrMergeResult With {.OriginMap = map}
            For Each f In frames
                Dim report = MergeSessionFile.HdrFrameFromData(f, pathAt(f.Source), offsetOf(pathAt(f.Source)))
                If report IsNot Nothing Then hdr.Frames.Add(report)
            Next
            If hdr.Frames.Count > 0 Then
                hdr.CommonRect = common
                hdr.CommonAreaFraction = data.CommonAreaFraction
                hdr.FailedAlignments = data.FailedAlignments
            End If
            checkpoint.LastHdr = New HdrMergeOutcome With {
                .Success = True, .TargetPath = resultPath, .Result = hdr, .StartRecipe = start,
                .ResultWidth = checkpoint.Width, .ResultHeight = checkpoint.Height}
            Return (map, hdr.Frames.Count > 0, region)
        End Function

        Private Shared Function ParseEnum(Of T As Structure)(text As String, fallback As T) As T
            Dim value As T = Nothing
            If [Enum].TryParse(If(text, ""), value) AndAlso [Enum].IsDefined(GetType(T), value) Then Return value
            Return fallback
        End Function

        ''' <summary>Die Maske eines Pfads im Zwischenstand fuer den Arbeitsstand, Nothing ohne.</summary>
        Private Shared Function SessionMask(checkpoint As MergeCheckpoint, path As String) As MergeSessionMask
            Dim mask As MergeShotMask = Nothing
            If Not checkpoint.Masks.TryGetValue(path, mask) OrElse mask Is Nothing OrElse mask.IsEmpty() Then Return Nothing
            Dim shape As ImageMask = Nothing
            checkpoint.Shapes.TryGetValue(path, shape)
            Return MergeSessionFile.MaskToData(mask, mask.Effect, mask.Strength, shape)
        End Function

    End Class

End Namespace
