Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports FerrumPix.Services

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
