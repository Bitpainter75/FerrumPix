Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ' "Zu HDR zusammenfuegen", "Zu Fokusstapel zusammenfuegen" und "Zu Panorama zusammenfuegen" in der
    ' Galerie: welche Aufnahmen gemeint sind, Serverbilder vorher holen (wie die Collage), dann die Ansicht
    ' oeffnen (MergeViewModel, PanoramaViewModel). Gerechnet, gezeigt und gespeichert wird dort; die Galerie liest danach nur den
    ' Ordner neu.
    Partial Public Class GalleryViewModel

        ''' <summary>Die Aufnahmen, die der Eintrag meint: bei EINER Kachel einer Serie mit
        ''' Belichtungsreihe die Aufnahmen der Reihe, in der sie steht (sonst der ersten der Serie); sonst
        ''' die markierten. Darunter die RAWs; ohne RAW die fertigen Bilder (TIFF, JPEG, PNG), die zur
        ''' Belichtungsverschmelzung gehen. Nach dem Namen geordnet, damit "neben der ersten Quelle" die
        ''' erste Aufnahme der Reihe meint. Das Kontextmenue bietet den Eintrag ab zwei solchen an.</summary>
        Friend Shared Function HdrMergeSources(selected As IEnumerable(Of ImageItem)) As List(Of ImageItem)
            Dim items = If(selected, Enumerable.Empty(Of ImageItem)()).Where(Function(i) i IsNot Nothing).ToList()
            If items.Count = 1 AndAlso items(0).Stack IsNot Nothing AndAlso items(0).Stack.HasExposureBracket Then
                Dim stack = items(0).Stack
                Dim shot = stack.ShotOf(items(0))
                Dim bracket = If(stack.Brackets.FirstOrDefault(Function(b) b.Contains(shot)), stack.Brackets(0))
                ' Beim Paar fuehrt das RAW (StackShot.Primary).
                items = bracket.Select(Function(s) s.Primary).ToList()
            End If
            Dim raws = items.Where(AddressOf IsMergeableRaw).ToList()
            Dim sources = If(raws.Count > 0, raws, items.Where(AddressOf IsFocusStackCandidate).ToList())
            Return sources.OrderBy(Function(i) i.FileName, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Die Reihe der Kamera an der Aufnahme dieser Kachel, wenn die Kachel zu einer Serie
        ''' gehoert (CameraBracketService liest die MakerNote, einmal je Datei). Serverbilder und Einzelbilder:
        ''' None.</summary>
        ''' <param name="maxWaitMs">Fuer das Kontextmenue: so lange wartet der Anzeigefaden hoechstens auf das
        ''' Lesen der Datei. Danach gilt None, und das Ergebnis steht beim naechsten Oeffnen bereit.</param>
        Friend Shared Function SeriesBracketKind(item As ImageItem, Optional maxWaitMs As Integer = Timeout.Infinite) As CameraBracketKind
            If item Is Nothing OrElse item.IsRemoteAsset OrElse item.Stack Is Nothing OrElse Not item.Stack.IsBurst Then Return CameraBracketKind.None
            Dim shot = item.Stack.ShotOf(item)
            Dim primary = If(shot?.Primary, item)
            If primary.IsRemoteAsset Then Return CameraBracketKind.None
            If maxWaitMs = Timeout.Infinite Then Return CameraBracketService.KindOf(primary.FilePath)
            Dim path = primary.FilePath
            Dim reading = Task.Run(Function() CameraBracketService.KindOf(path))
            Return If(reading.Wait(maxWaitMs), reading.Result, CameraBracketKind.None)
        End Function

        ''' <summary>EINE Kachel einer Serie, deren Aufnahme laut Kamera zu einer Reihe der gesuchten Art
        ''' gehoert: die zusammenhaengenden Aufnahmen der Serie mit derselben Art um diese herum (beim
        ''' Paar das fuehrende RAW). Sonst die Auswahl unveraendert. Liest die MakerNote jeder Aufnahme der
        ''' Serie, deshalb nicht auf dem Oberflaechenfaden rufen.</summary>
        Friend Shared Function ExpandCameraBracket(selected As IReadOnlyList(Of ImageItem), kind As CameraBracketKind) As IReadOnlyList(Of ImageItem)
            If selected Is Nothing OrElse selected.Count <> 1 Then Return selected
            Dim item = selected(0)
            If SeriesBracketKind(item) <> kind Then Return selected
            Dim shots = item.Stack.Shots
            Dim marked = shots.Select(Function(s) Not s.Primary.IsRemoteAsset AndAlso CameraBracketService.KindOf(s.Primary.FilePath) = kind).ToList()
            Dim index = shots.IndexOf(item.Stack.ShotOf(item))
            If index < 0 OrElse Not marked(index) Then Return selected
            Dim first = index, last = index
            While first > 0 AndAlso marked(first - 1)
                first -= 1
            End While
            While last < shots.Count - 1 AndAlso marked(last + 1)
                last += 1
            End While
            Return shots.Skip(first).Take(last - first + 1).Select(Function(s) s.Primary).ToList()
        End Function

        ''' <summary>Taugt diese Datei als Aufnahme zum Zusammenfuegen: ein Bild, kein Video, eine RAW.</summary>
        Private Shared Function IsMergeableRaw(item As ImageItem) As Boolean
            Return item IsNot Nothing AndAlso item.IsImage AndAlso Not item.IsVideoFile AndAlso
                   (item.IsRawFile OrElse RawPreviewService.IsCameraRaw(item.FileName))
        End Function

        ''' <summary>Die Aufnahmen eines Fokusstapels: die markierten RAWs in der Reihenfolge der Aufnahme
        ''' (Zeit, dann der Name mit Zahlen nach ihrem Wert, also burst_2 vor burst_10); die Kette der
        ''' Ausrichtung geht von Nachbar zu Nachbar.</summary>
        Friend Shared Function FocusStackSources(selected As IEnumerable(Of ImageItem)) As List(Of ImageItem)
            Return If(selected, Enumerable.Empty(Of ImageItem)()).
                Where(AddressOf IsFocusStackCandidate).
                OrderBy(Function(i) If(i.ExifDateTaken, DateTime.MinValue)).
                ThenBy(Function(i) NaturalFileKey(i.FileName), StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Taugt die Datei als Aufnahme eines Fokusstapels: eine RAW oder ein fertiges Bild
        ''' (TIFF, JPEG, PNG). Gemischt wird nicht; das sagt erst die Vorpruefung
        ''' (HdrMergeService.CheckSources), damit die Ansicht es deutlich melden kann.</summary>
        Friend Shared Function IsFocusStackCandidate(item As ImageItem) As Boolean
            If item Is Nothing OrElse Not item.IsImage OrElse item.IsVideoFile Then Return False
            If item.IsRawFile OrElse RawPreviewService.IsCameraRaw(item.FileName) Then Return True
            Select Case IO.Path.GetExtension(If(item.FileName, "")).ToLowerInvariant()
                Case ".tif", ".tiff", ".jpg", ".jpeg", ".png" : Return True
            End Select
            Return False
        End Function

        ''' <summary>Der Dateiname mit jeder Zahl auf zehn Stellen aufgefuellt, zum Ordnen nach dem Wert.</summary>
        Friend Shared Function NaturalFileKey(name As String) As String
            Return Text.RegularExpressions.Regex.Replace(If(name, ""), "\d+", Function(m) m.Value.PadLeft(10, "0"c))
        End Function

        Public Async Sub OpenFocusStackView()
            Try
                Await OpenMergeViewAsync(SelectedItems, MergeKind.FocusStack)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.OpenFocusStackView", ex)
            End Try
        End Sub

        Public Async Sub OpenHdrMergeView()
            Try
                Await OpenMergeViewAsync(SelectedItems, MergeKind.Hdr)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher.
                DiagnosticLogService.LogException("Gallery.OpenHdrMergeView", ex)
            End Try
        End Sub

        ''' <summary>Oeffnet die Ansicht fuer ein Panorama mit den markierten Aufnahmen. Ihre Reihenfolge ist
        ''' gleich, die Lage findet der Lauf.</summary>
        Public Async Sub OpenPanoramaView()
            Try
                Dim items = FocusStackSources(SelectedItems)
                Dim resolved = If(items.Count < 2, Nothing, Await ResolveMergeSourcesAsync(items))
                If resolved.Paths Is Nothing OrElse resolved.Paths.Count < 2 Then
                    StatusText = LocalizationService.T("Für ein Panorama müssen mindestens zwei Aufnahmen ausgewählt sein, RAW oder TIFF, JPEG und PNG.")
                    Return
                End If
                If _mainVm IsNot Nothing Then Await _mainVm.OpenPanoramaAsync(resolved.Paths, resolved.FirstSource)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.OpenPanoramaView", ex)
            End Try
        End Sub

        ''' <summary>Oeffnet ein gespeichertes Ergebnis mit Arbeitsstand wieder in der Arbeitsflaeche
        ''' (Stufe V5); der Eintrag steht nur an einer einzelnen lokalen Datei mit Marke.</summary>
        Public Async Sub OpenInMergeView()
            Try
                Dim item = SelectedItems?.FirstOrDefault()
                If item Is Nothing OrElse item.IsRemoteAsset OrElse _mainVm Is Nothing Then Return
                Await _mainVm.OpenMergeSessionAsync(item.FilePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.OpenInMergeView", ex)
            End Try
        End Sub

        ''' <summary>Mehrere Reihen in einem Auftrag (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 10): der Dialog
        ''' teilt die lokalen Aufnahmen der Auswahl in Reihen, danach rechnet die Arbeitsflaeche sie
        ''' nacheinander (MergeViewModel.RunSeriesAsync) hinter der abbrechbaren Warteanzeige der Stapel.
        ''' Zum Schluss eine Meldung je Reihe, die nicht gelang, und die Ordner neu gelesen.</summary>
        Public Async Sub OpenMergeSeriesDialog()
            Try
                If _mainVm Is Nothing OrElse _mainVm.Merge Is Nothing Then Return
                Dim paths = FocusStackSources(SelectedItems).Where(Function(i) Not i.IsRemoteAsset).Select(Function(i) i.FilePath).ToList()
                If paths.Count < 4 Then
                    StatusText = LocalizationService.T("Für mehrere Reihen müssen mindestens vier lokale Aufnahmen ausgewählt sein.")
                    Return
                End If
                Dim plan = Await _mainVm.ShowMergeSeriesDialogAsync(paths)
                If Not plan.HasValue Then Return
                Dim shown = LocalizationService.T("Reihen werden zusammengefügt…")
                Dim cancel = _mainVm.BeginBusyOverlayCancellation(False, Function() shown)
                Dim outcomes As List(Of MergeSeriesOutcome)
                Try
                    _mainVm.BeginBusyOverlay(shown)
                    outcomes = Await _mainVm.Merge.RunSeriesAsync(plan.Value.Kind, plan.Value.Series,
                        Sub(text) Avalonia.Threading.Dispatcher.UIThread.Post(
                            Sub()
                                ' Nach dem X steht dort "Wird abgebrochen…"; das bleibt stehen.
                                If cancel.IsCancellationRequested Then Return
                                shown = text
                                _mainVm.UpdateBusyOverlay(text)
                            End Sub), cancel)
                Finally
                    _mainVm.EndBusyOverlay()
                    _mainVm.EndBusyOverlayCancellation(cancel)
                End Try
                For Each target In outcomes.Where(Function(o) o.Success).Select(Function(o) o.TargetPath).ToList()
                    SyncFolderAfterMerge(target, "")
                Next
                Dim done = outcomes.Where(Function(o) o.Success).ToList()
                Dim lines As New List(Of String) From {
                    String.Format(LocalizationService.T("{0} von {1} Reihen zusammengefügt."), done.Count, plan.Value.Series.Count)}
                For Each outcome In outcomes
                    lines.Add(String.Format(LocalizationService.T("Reihe {0} ({1}): {2}"), outcome.Number,
                                            Path.GetFileName(If(outcome.Paths.FirstOrDefault(), "")), outcome.Message))
                Next
                If outcomes.Any(Function(o) o.Cancelled) Then
                    lines.Add(LocalizationService.T("Abgebrochen: die laufende Reihe hat nichts hinterlassen, fertige Ergebnisse bleiben."))
                End If
                StatusText = lines(0)
                Await _mainVm.ShowMessageAsync(LocalizationService.T("Mehrere Reihen zusammenfügen"), String.Join(Environment.NewLine, lines))
            Catch ex As Exception
                DiagnosticLogService.LogException("Gallery.OpenMergeSeriesDialog", ex)
            End Try
        End Sub

        ''' <summary>Holt Serverbilder (wie die Collage) und oeffnet die Arbeitsflaeche mit den
        ''' Aufnahmen. Das Ergebnis kommt spaeter neben die erste LOKALE Quelle; ein geholtes
        ''' Serverbild liegt nur im Zwischenordner, dann gilt der offene Ordner.</summary>
        Friend Async Function OpenMergeViewAsync(selected As IEnumerable(Of ImageItem), kind As MergeKind) As Task
            Dim focusStack = kind = MergeKind.FocusStack
            ' Eine Kachel einer Serie, die die Kamera als Reihe markiert hat: deren Aufnahmen.
            Dim chosen = If(selected, Enumerable.Empty(Of ImageItem)()).ToList()
            Dim bracketKind = If(focusStack, CameraBracketKind.Focus, CameraBracketKind.Exposure)
            If chosen.Count = 1 AndAlso Not (Not focusStack AndAlso chosen(0).Stack IsNot Nothing AndAlso chosen(0).Stack.HasExposureBracket) Then
                Dim single0 = chosen
                selected = Await Task.Run(Function() ExpandCameraBracket(single0, bracketKind))
            End If
            Dim items = If(focusStack, FocusStackSources(selected), HdrMergeSources(selected))
            Dim tooFew = If(focusStack,
                            LocalizationService.T("Für einen Fokusstapel müssen mindestens zwei Aufnahmen ausgewählt sein, RAW oder TIFF, JPEG und PNG."),
                            LocalizationService.T("Für HDR müssen mindestens zwei Aufnahmen ausgewählt sein, RAW oder TIFF, JPEG und PNG."))
            If items.Count < 2 Then
                StatusText = tooFew
                Return
            End If
            Dim sources = Await ResolveMergeSourcesAsync(items)
            If sources.Paths.Count < 2 Then
                StatusText = tooFew
                Return
            End If
            If _mainVm IsNot Nothing Then Await _mainVm.OpenMergeAsync(kind, sources.Paths, sources.FirstSource)
        End Function

        ''' <summary>Die lokalen Pfade der Aufnahmen (Serverbilder geholt) und die Quelle, neben der das Ergebnis
        ''' entsteht; leer, wenn es keinen lokalen Ort gibt.</summary>
        Private Async Function ResolveMergeSourcesAsync(items As List(Of ImageItem)) As Task(Of (Paths As List(Of String), FirstSource As String))
            Dim resolved = Await ResolveLocalPathsAsync(items)
            Dim firstLocal = items.FirstOrDefault(Function(i) Not i.IsRemoteAsset)
            Dim folder = If(firstLocal IsNot Nothing, Path.GetDirectoryName(firstLocal.FilePath),
                            If(Not _isVirtualFolder AndAlso Directory.Exists(If(CurrentFolder, "")), CurrentFolder, ""))
            Dim firstName = If(firstLocal IsNot Nothing, firstLocal.FileName, items(0).FileName)
            Dim firstSource = If(String.IsNullOrEmpty(folder), "", Path.Combine(folder, firstName))
            Return (resolved.Paths, firstSource)
        End Function

        ''' <summary>Die im Editor bearbeitbaren Bilder der Galerie, wenn sie gerade diesen Ordner zeigt;
        ''' sonst leer.</summary>
        Friend Function EditablePathsOf(folder As String) As List(Of String)
            If _isVirtualFolder OrElse Not PathIdentity.Comparer.Equals(If(CurrentFolder, ""), If(folder, "")) Then Return New List(Of String)()
            Return Items.Where(Function(i) i.IsImage AndAlso i.CanEditFile AndAlso Not i.IsOffline).Select(Function(i) i.ItemPath).ToList()
        End Function

        ''' <summary>Nach dem Speichern in der Arbeitsflaeche: die Meldung in die Statuszeile und, wenn
        ''' der Ordner gerade offen ist, ihn neu lesen, damit das Ergebnis als Kachel erscheint.
        '''
        ''' Die Kachel des Ergebnisses wird dabei neu geladen: der Beobachter des Ordners meldet die Datei
        ''' schon, bevor ihr Rezept danebenliegt. Eine Kachel von da zeigt die eingebettete Vorschau ohne
        ''' Zuschnitt, und der Abgleich laesst sie stehen, weil sich die Datei selbst nicht mehr aendert.</summary>
        Friend Sub SyncFolderAfterMerge(target As String, message As String)
            If Not String.IsNullOrEmpty(message) Then StatusText = message
            If String.IsNullOrEmpty(target) Then Return
            If _mainVm IsNot Nothing Then
                _mainVm.ReloadThumbnailsForFile(target)
            Else
                RefreshThumbnailFor(target)
            End If
            If Not _isVirtualFolder AndAlso PathIdentity.Comparer.Equals(If(CurrentFolder, ""), If(Path.GetDirectoryName(target), "")) Then SyncFolderItems()
        End Sub

    End Class

End Namespace
