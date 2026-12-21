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
            If checkpoint Is Nothing Then Return Nothing
            Dim session As New MergeSession With {
                .Version = MergeSessionFile.FormatVersion,
                .Kind = If(_kind = MergeKind.FocusStack, "stack", "hdr"),
                .ImageSeries = IsImageSeries,
                .ResultWidth = checkpoint.Width, .ResultHeight = checkpoint.Height,
                .Blend = checkpoint.Blend.ToString(),
                .GhostLevel = checkpoint.GhostLevel.ToString(),
                .DenoiseMode = If(checkpoint.DenoiseMode, ""),
                .DenoiseStrength = checkpoint.DenoiseStrength, .DenoiseGrain = checkpoint.DenoiseGrain,
                .HaloProtection = checkpoint.HaloProtection, .HaloRadius = checkpoint.HaloRadius,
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
            For Each path In _paths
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
            Dim known As New HashSet(Of String)(_paths, StringComparer.Ordinal)
            For Each key In checkpoint.Masks.Keys.Where(Function(k) Not known.Contains(k)).OrderBy(Function(k) k, StringComparer.Ordinal)
                Dim mask = SessionMask(checkpoint, key)
                If mask Is Nothing Then Continue For
                Dim origin = Checkpoints.FirstOrDefault(Function(c) String.Equals(c.WorkResultPath, key, StringComparison.Ordinal))
                session.BrushSources.Add(New MergeSessionBrushSource With {.Title = If(origin?.Title, ""), .Mask = mask})
            Next
            Return session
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
            Await LoadAsync(kind, found, If(found.Count > 0, found(0), resultPath))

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
                .HaloProtection = If(session.HaloProtection, DefaultHaloProtection),
                .HaloRadius = If(session.HaloRadius, DefaultHaloRadius),
                .SmoothFeaturelessPercent = If(session.SmoothFeaturelessPercent, DefaultSmoothFeaturelessPercent)}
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

            ' Das Ergebnis rechts; ohne Startrezept mit den Startwerten.
            Dim colors = MarkColorsByFrame(found)
            Dim focusStack = kind = MergeKind.FocusStack
            Dim start = Await Task.Run(Function() RawSidecarService.TryRead(resultPath))
            Dim rendered = Await Task.Run(Function() RenderResultLayers(resultPath, start, Nothing, colors, focusStack))
            checkpoint.ResultBitmap = rendered.Result
            checkpoint.Thumbnail = rendered.Result
            checkpoint.Detail = String.Format(LocalizationService.T("{0} Aufnahmen, {1} mit Maske"), checkpoint.Included.Count, checkpoint.Masks.Count)
            Checkpoints.Insert(0, checkpoint)
            Me.RaisePropertyChanged(NameOf(HasCheckpoints))
            RestoreCheckpoint(checkpoint)
            IsResultOutdated = False
            If notes.Count > 0 Then
                ProblemText = String.Join(Environment.NewLine, {ProblemText}.Concat(notes).Where(Function(t) Not String.IsNullOrEmpty(t)))
            End If
            SavedPath = resultPath
            StatusText = String.Format(LocalizationService.T("Gespeichertes Ergebnis geöffnet: {0}"), IO.Path.GetFileName(resultPath))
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
