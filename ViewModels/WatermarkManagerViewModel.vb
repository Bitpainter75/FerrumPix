Imports System.Collections.ObjectModel
Imports System.Reflection
Imports System.Threading.Tasks
Imports Avalonia
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Eine Kachel in "Wasserzeichen verwalten": eine Vorlage als Arbeitskopie.</summary>
    Public Class WatermarkPresetItem
        Inherits ReactiveObject

        Private _isRenaming As Boolean
        Private _renameText As String = ""
        Private _thumbnail As Bitmap
        Private _isImageMissing As Boolean

        Friend Sub New(working As WatermarkPresetSettings, original As WatermarkPresetSettings)
            Me.Working = working
            Me.Original = original
        End Sub

        ''' <summary>Was im Fenster bearbeitet wird; geschrieben erst mit "Speichern".</summary>
        Friend ReadOnly Property Working As WatermarkPresetSettings
        ''' <summary>Der Stand beim Oeffnen; Nothing bei einer hier angelegten Vorlage.</summary>
        Friend ReadOnly Property Original As WatermarkPresetSettings

        Public Property Name As String
            Get
                Return Working.Name
            End Get
            Friend Set(value As String)
                If String.Equals(Working.Name, value, StringComparison.Ordinal) Then Return
                Working.Name = value
                Me.RaisePropertyChanged(NameOf(Name))
            End Set
        End Property

        Public Property Thumbnail As Bitmap
            Get
                Return _thumbnail
            End Get
            Friend Set(value As Bitmap)
                Dim previous = _thumbnail
                Me.RaiseAndSetIfChanged(_thumbnail, value)
                If previous IsNot Nothing AndAlso previous IsNot value Then previous.Dispose()
            End Set
        End Property

        Public Property IsRenaming As Boolean
            Get
                Return _isRenaming
            End Get
            Friend Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isRenaming, value)
                Me.RaisePropertyChanged(NameOf(ShowsName))
            End Set
        End Property

        Public ReadOnly Property ShowsName As Boolean
            Get
                Return Not _isRenaming
            End Get
        End Property

        Public Property RenameText As String
            Get
                Return _renameText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_renameText, If(value, ""))
            End Set
        End Property

        ''' <summary>Die Bilddatei der Vorlage ist gerade nicht zu lesen. Die Vorlage bleibt, samt
        ''' ihrem Pfad.</summary>
        Public Property IsImageMissing As Boolean
            Get
                Return _isImageMissing
            End Get
            Friend Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isImageMissing, value)
            End Set
        End Property
    End Class

    ''' <summary>Eine Bildgroesse, fuer die die Vorschau das Wasserzeichen zeigt.</summary>
    Public Class WatermarkPreviewSize
        Friend Sub New(width As Integer, height As Integer)
            Size = New PixelSize(width, height)
        End Sub

        Friend ReadOnly Property Size As PixelSize

        Public ReadOnly Property Label As String
            Get
                Return String.Format(LocalizationService.T("{0} x {1} Bildpunkte"), Size.Width, Size.Height)
            End Get
        End Property

        Public Overrides Function ToString() As String
            Return Label
        End Function
    End Class

    ''' <summary>Der Inhalt des Fensters "Wasserzeichen verwalten": Vorlagen anlegen, bearbeiten,
    ''' umbenennen, duplizieren und loeschen, ohne ein Bild zu oeffnen.
    '''
    ''' <para>GEARBEITET WIRD AN KOPIEN. Erst <see cref="Save"/> schreibt, und zwar nur, was hier
    ''' geaendert wurde: je Vorlage die geaenderten Felder, alles uebrige bleibt, wie es in den
    ''' Einstellungen steht. Wer das Fenster ohne Speichern schliesst, wird vorher gefragt
    ''' (<see cref="HasUnsavedChanges"/>).</para>
    '''
    ''' <para>Die Bedienelemente sind die Bereiche des Editors an einer Werkbank
    ''' (EditorViewModel.CreateWatermarkBench). Die Werkbank rundet und klemmt beim Laden, was auf ihr
    ''' Bild nicht passt; uebernommen wird deshalb nie ihr ganzer Stand, sondern was sich gegenueber
    ''' dem Stand nach dem Laden bewegt hat (<see cref="TakeOverBench"/>).</para></summary>
    Public Class WatermarkManagerViewModel
        Inherits ReactiveObject

        ''' <summary>Die eine Werkbank der Anwendung: ein Editor haengt an gemeinsamen Ereignissen und
        ''' wird nie abgemeldet, also entsteht er nur einmal und erst beim ersten Oeffnen.</summary>
        Private Shared _sharedBench As EditorViewModel

        ''' <summary>Alles, was eine Vorlage ausmacht, ohne Name, Id und fremde Felder.</summary>
        Private Shared ReadOnly PresetFields As PropertyInfo() =
            GetType(WatermarkPresetSettings).GetProperties(BindingFlags.Public Or BindingFlags.Instance).
                Where(Function(p) p.CanRead AndAlso p.CanWrite AndAlso
                                  p.Name <> NameOf(WatermarkPresetSettings.Id) AndAlso
                                  p.Name <> NameOf(WatermarkPresetSettings.Name) AndAlso
                                  p.Name <> NameOf(WatermarkPresetSettings.ExtensionData)).ToArray()

        Private ReadOnly _deleted As New List(Of WatermarkPresetSettings)()
        Private ReadOnly _tileQueue As New List(Of WatermarkPresetItem)()
        Private _selected As WatermarkPresetItem
        Private _baseline As WatermarkPresetSettings
        Private _loading As Boolean
        Private _settling As Boolean
        Private _takeOverQueued As Boolean
        Private _previewWanted As Boolean
        Private _rendering As Boolean
        Private _released As Boolean
        Private _preview As Bitmap
        Private _previewSize As WatermarkPreviewSize
        Private _wantedSize As WatermarkPreviewSize
        Private _isConfirmingDelete As Boolean
        Private _nameMessage As String = ""
        ''' Der laufende Zug in der Vorschau: seine Vorlage, ihr Stand und der der Werkbank beim Druck.
        Private _dragItem As WatermarkPresetItem
        Private _dragWorking As WatermarkPresetSettings
        Private _dragBench As WatermarkPresetSettings

        Public Sub New()
            If _sharedBench Is Nothing Then _sharedBench = EditorViewModel.CreateWatermarkBench(PreviewSizes(0).Size)
            Bench = _sharedBench
            _wantedSize = PreviewSizes.First(Function(s) s.Size.Width = 6000)
            _previewSize = _wantedSize
            AddHandler Bench.PropertyChanged, AddressOf OnBenchChanged
            Dim settings = AppSettingsService.Load()
            For Each preset In settings.WatermarkPresets
                Items.Add(New WatermarkPresetItem(preset.Clone(), preset.Clone()))
            Next
            Dim last = Items.FirstOrDefault(Function(i) SameName(i.Name, settings.LastWatermarkPresetName))
            _tileQueue.AddRange(Items)
            SelectedItem = If(last, Items.FirstOrDefault())
            If Items.Count = 0 Then RequestPreview()
        End Sub

        Public ReadOnly Property Items As New ObservableCollection(Of WatermarkPresetItem)()

        ''' <summary>Traegt die Bedienelemente rechts, siehe EditorViewModel.IsWatermarkBench.</summary>
        Public ReadOnly Property Bench As EditorViewModel

        ''' <summary>Uebliche Bildgroessen im Format des Vorschaumotivs.</summary>
        Public ReadOnly Property PreviewSizes As IReadOnlyList(Of WatermarkPreviewSize) =
            {New WatermarkPreviewSize(1920, 1280), New WatermarkPreviewSize(3840, 2560),
             New WatermarkPreviewSize(6000, 4000), New WatermarkPreviewSize(9000, 6000)}

        ''' <summary>Die Lage des Rahmens in der Vorschau hat sich geaendert.</summary>
        Friend Event FrameChanged As EventHandler

        ''' <summary>Ein Namensfeld ist aufgegangen und will den Fokus.</summary>
        Friend Event RenameStarted As EventHandler

        ''' <summary>ESC hat den laufenden Zug in der Vorschau verworfen.</summary>
        Friend Event DragCancelled As EventHandler

        Public Property SelectedItem As WatermarkPresetItem
            Get
                Return _selected
            End Get
            Set(value As WatermarkPresetItem)
                ' Die Liste meldet beim Umbauen kurz "nichts gewaehlt"; ohne Auswahl gibt es hier nur
                ' die leere Liste.
                If value Is Nothing AndAlso Items.Count > 0 Then Return
                If _selected Is value Then Return
                TakeOverBench()
                CloseNameEdit()
                IsConfirmingDelete = False
                _selected = value
                Me.RaisePropertyChanged(NameOf(SelectedItem))
                LoadBench()
                RaiseSelectionState()
            End Set
        End Property

        Public ReadOnly Property HasSelection As Boolean
            Get
                Return _selected IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property IsEmpty As Boolean
            Get
                Return _selected Is Nothing
            End Get
        End Property

        ''' <summary>Die Bildgroesse der Vorschau. Sie gehoert zur Ansicht und nicht zur Vorlage: eine
        ''' Vorlage misst in Bildpunkten und faellt auf einem kleinen Bild entsprechend groesser aus.</summary>
        Public Property SelectedPreviewSize As WatermarkPreviewSize
            Get
                Return _previewSize
            End Get
            Set(value As WatermarkPreviewSize)
                If value Is Nothing OrElse value Is _previewSize Then Return
                TakeOverBench()
                _wantedSize = value
                LoadBench()
            End Set
        End Property

        Public Property Preview As Bitmap
            Get
                Return _preview
            End Get
            Private Set(value As Bitmap)
                Dim previous = _preview
                Me.RaiseAndSetIfChanged(_preview, value)
                previous?.Dispose()
            End Set
        End Property

        ''' <summary>Was es zur gewaehlten Vorlage zu sagen gibt: ihr Bild fehlt, oder es ist nichts zu
        ''' zeichnen. Leer, wenn alles stimmt.</summary>
        Public ReadOnly Property ContentMessage As String
            Get
                If _selected Is Nothing Then Return ""
                If _selected.IsImageMissing Then
                    Return String.Format(LocalizationService.T("Die Bilddatei wurde nicht gefunden: {0}"), _selected.Working.ImagePath)
                End If
                If GalleryViewModel.CreateWatermarkAnnotation(_selected.Working) Is Nothing Then
                    Return LocalizationService.T("Dieses Wasserzeichen enthält keinen Text und kein Bild.")
                End If
                Return ""
            End Get
        End Property

        ''' <summary>Warum ein Name nicht angenommen wurde.</summary>
        Public Property NameMessage As String
            Get
                Return _nameMessage
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_nameMessage, If(value, ""))
            End Set
        End Property

        ''' <summary>Der Papierkorb fragt an seiner Stelle: der erste Klick macht ihn zu "Löschen?", der
        ''' zweite loescht, wie in "Anpassungen verwalten".</summary>
        Public Property IsConfirmingDelete As Boolean
            Get
                Return _isConfirmingDelete
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isConfirmingDelete, value)
                Me.RaisePropertyChanged(NameOf(ShowsDeleteIcon))
            End Set
        End Property

        Public ReadOnly Property ShowsDeleteIcon As Boolean
            Get
                Return Not _isConfirmingDelete
            End Get
        End Property

        Public ReadOnly Property DeletePrompt As String
            Get
                Return LocalizationService.T("Löschen?")
            End Get
        End Property

        Private ReadOnly Property RenamingItem As WatermarkPresetItem
            Get
                Return Items.FirstOrDefault(Function(i) i.IsRenaming)
            End Get
        End Property

        Private Sub RaiseSelectionState()
            Me.RaisePropertyChanged(NameOf(HasSelection))
            Me.RaisePropertyChanged(NameOf(IsEmpty))
            Me.RaisePropertyChanged(NameOf(ContentMessage))
        End Sub

        ' ── Werkbank ────────────────────────────────────────────────────────────────────────────

        ''' <summary>Die gewuenschte Bildgroesse, oder die naechstgroessere, auf die das Wasserzeichen
        ''' samt Abstand passt; die groesste, wenn keine reicht.</summary>
        Private Function SizeFor(preset As WatermarkPresetSettings) As WatermarkPreviewSize
            Return If(PreviewSizes.FirstOrDefault(
                          Function(s) s.Size.Width >= _wantedSize.Size.Width AndAlso
                                      preset.WidthPixels <= s.Size.Width AndAlso preset.HeightPixels <= s.Size.Height AndAlso
                                      Math.Abs(preset.OffsetXPixels) <= s.Size.Width / 2.0 AndAlso
                                      Math.Abs(preset.OffsetYPixels) <= s.Size.Height / 2.0),
                      PreviewSizes(PreviewSizes.Count - 1))
        End Function

        Private Sub LoadBench()
            If _selected Is Nothing Then Return
            _loading = True
            Try
                _previewSize = SizeFor(_selected.Working)
                Bench.LoadWatermarkBench(_selected.Working, _previewSize.Size)
                _baseline = Bench.CaptureWatermarkPreset()
            Finally
                _loading = False
            End Try
            Me.RaisePropertyChanged(NameOf(SelectedPreviewSize))
            SettleBench()
            RequestPreview()
            RaiseEvent FrameChanged(Me, EventArgs.Empty)
        End Sub

        ''' <summary>Was die Bedienelemente beim Anzeigen der neuen Werte von sich aus zurueckmelden (ein
        ''' gerundeter Wert, eine Schrift, die es hier nicht gibt), ist keine Bearbeitung.</summary>
        Private Sub SettleBench()
            _settling = True
            Dispatcher.UIThread.Post(Sub()
                                         If Not _settling OrElse _released Then Return
                                         _settling = False
                                         _baseline = Bench.CaptureWatermarkPreset()
                                     End Sub, DispatcherPriority.Background)
        End Sub

        Private Sub OnBenchChanged(sender As Object, e As ComponentModel.PropertyChangedEventArgs)
            If _loading OrElse _settling OrElse _takeOverQueued OrElse _selected Is Nothing Then Return
            ' Ein Regler meldet viele Eigenschaften je Bewegung; ausgewertet wird einmal danach.
            _takeOverQueued = True
            Dispatcher.UIThread.Post(AddressOf TakeOverBench, DispatcherPriority.Render)
        End Sub

        ''' <summary>Uebernimmt in die Vorlage, was sich an den Bedienelementen bewegt hat, und nur
        ''' das.</summary>
        Friend Sub TakeOverBench()
            _takeOverQueued = False
            If _released OrElse _loading OrElse _selected Is Nothing OrElse _baseline Is Nothing Then Return
            Dim current = Bench.CaptureWatermarkPreset()
            If _settling Then Return
            Dim moved = ChangedFields(_baseline, current)
            _baseline = current
            If moved.Count = 0 Then Return
            For Each field In moved
                field.SetValue(_selected.Working, field.GetValue(current))
            Next
            ' Von Bild auf Text umgestellt: das Textfeld zeigt dann schon die Vorgabe der Werkbank, die
            ' Vorlage selbst hatte noch keinen Text.
            If moved.Any(Function(p) p.Name = NameOf(WatermarkPresetSettings.ImagePath)) AndAlso
               current.ImagePath.Length = 0 AndAlso String.IsNullOrWhiteSpace(_selected.Working.Text) Then
                _selected.Working.Text = current.Text
            End If
            Me.RaisePropertyChanged(NameOf(ContentMessage))
            RequestPreview()
            RaiseEvent FrameChanged(Me, EventArgs.Empty)
        End Sub

        Private Shared Function ChangedFields(before As WatermarkPresetSettings, after As WatermarkPresetSettings) As List(Of PropertyInfo)
            Return PresetFields.Where(Function(p) Not Equals(p.GetValue(before), p.GetValue(after))).ToList()
        End Function

        ' ── Zug in der Vorschau ─────────────────────────────────────────────────────────────────

        ''' <summary>Ein Zug beginnt: merkt sich den Stand, zu dem ESC zurueckfuehrt.</summary>
        Friend Sub BeginDrag()
            If _selected Is Nothing Then Return
            TakeOverBench()
            _dragItem = _selected
            _dragWorking = _selected.Working.Clone()
            _dragBench = Bench.CaptureWatermarkPreset()
        End Sub

        Friend Sub CompleteDrag()
            _dragItem = Nothing
            _dragWorking = Nothing
            _dragBench = Nothing
        End Sub

        ''' <summary>Verwirft den laufenden Zug: Vorlage und Bedienelemente stehen wie vor dem Druck.</summary>
        ''' <returns>False, wenn keiner laeuft.</returns>
        Private Function CancelDrag() As Boolean
            If _dragItem Is Nothing OrElse _dragItem IsNot _selected Then Return False
            Dim working = _dragWorking
            Dim benchState = _dragBench
            CompleteDrag()
            RaiseEvent DragCancelled(Me, EventArgs.Empty)
            For Each field In PresetFields
                field.SetValue(_selected.Working, field.GetValue(working))
            Next
            _loading = True
            Try
                Bench.LoadWatermarkBench(benchState, _previewSize.Size)
                _baseline = Bench.CaptureWatermarkPreset()
            Finally
                _loading = False
            End Try
            Me.RaisePropertyChanged(NameOf(ContentMessage))
            SettleBench()
            RequestPreview()
            RaiseEvent FrameChanged(Me, EventArgs.Empty)
            Return True
        End Function

        ' ── Bilder ──────────────────────────────────────────────────────────────────────────────

        Private Sub RequestPreview()
            _previewWanted = True
            RenderInBackground()
        End Sub

        ''' <summary>Zeichnet im Hintergrund, immer nur EIN Bild zur Zeit und immer den juengsten Stand:
        ''' beim Ziehen eines Reglers fallen Zwischenstaende weg, statt sich aufzustauen. Die Kacheln der
        ''' uebrigen Vorlagen kommen in den Pausen dran.</summary>
        Private Async Sub RenderInBackground()
            If _rendering OrElse _released Then Return
            _rendering = True
            Try
                While Not _released AndAlso (_previewWanted OrElse _tileQueue.Count > 0)
                    Dim forPreview = _previewWanted
                    Dim item = If(forPreview, _selected, _tileQueue(0))
                    _previewWanted = False
                    _tileQueue.Remove(item)
                    Dim preset = item?.Working.Clone()
                    Dim size = _previewSize.Size
                    Dim result = Await Task.Run(Function() RenderBoth(preset, size, forPreview))
                    If _released Then
                        result.Scene?.Dispose()
                        result.Tile?.Dispose()
                        Return
                    End If
                    If result.Scene IsNot Nothing Then Preview = result.Scene
                    If item IsNot Nothing Then
                        item.Thumbnail = result.Tile
                        item.IsImageMissing = result.ImageMissing
                        If item Is _selected Then Me.RaisePropertyChanged(NameOf(ContentMessage))
                    End If
                End While
            Catch ex As Exception
                DiagnosticLogService.LogException("WatermarkManager.Render", ex)
            Finally
                _rendering = False
            End Try
        End Sub

        Private Shared Function RenderBoth(preset As WatermarkPresetSettings, size As PixelSize,
                                           withScene As Boolean) As (Scene As Bitmap, Tile As Bitmap, ImageMissing As Boolean)
            Dim scene As Bitmap = Nothing
            Dim tile As Bitmap = Nothing
            If withScene Then
                Using rendered = WatermarkPreviewRenderer.RenderScene(preset, size)
                    scene = ImageProcessor.ToAvaloniaBitmap(rendered)
                End Using
            End If
            If preset Is Nothing Then Return (scene, Nothing, False)
            Using rendered = WatermarkPreviewRenderer.RenderTile(preset)
                tile = ImageProcessor.ToAvaloniaBitmap(rendered)
            End Using
            Dim path = If(preset.ImagePath, "").Trim()
            Return (scene, tile, path.Length > 0 AndAlso Not IO.File.Exists(path))
        End Function

        ' ── Vorlagen ────────────────────────────────────────────────────────────────────────────

        Private Shared Function SameName(a As String, b As String) As Boolean
            Return String.Equals(If(a, "").Trim(), If(b, "").Trim(), StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Ein freier Name: der gewuenschte, sonst mit der naechsten freien Nummer.</summary>
        Private Function FreeName(wanted As String) As String
            Dim name = wanted
            Dim number = 2
            While Items.Any(Function(i) SameName(i.Name, name))
                name = wanted & " " & number.ToString(Globalization.CultureInfo.InvariantCulture)
                number += 1
            End While
            Return name
        End Function

        Public Sub AddTextPreset()
            AddPreset("", LocalizationService.T("Wasserzeichen"))
        End Sub

        Public Sub AddImagePreset(imagePath As String)
            If String.IsNullOrWhiteSpace(imagePath) Then Return
            AddPreset(imagePath, IO.Path.GetFileNameWithoutExtension(imagePath))
        End Sub

        ''' <summary>Eine neue Vorlage mit den Vorgaben, mit denen das Werkzeug im Editor auf einem Bild
        ''' der gewaehlten Groesse begaenne.</summary>
        Private Sub AddPreset(imagePath As String, wantedName As String)
            TakeOverBench()
            CloseNameEdit()
            Dim preset As WatermarkPresetSettings
            _loading = True
            Try
                Bench.ResetWatermarkBench(_wantedSize.Size)
                If imagePath.Length > 0 Then Bench.SetWatermarkImagePath(imagePath)
                preset = Bench.CaptureWatermarkPreset()
                ' Die Werkbank zeigt ab hier die neue Vorlage; ohne Vergleichsstand schreibt sie beim
                ' Wechsel nichts mehr in die bisher gewaehlte.
                _baseline = Nothing
            Finally
                _loading = False
            End Try
            preset.Name = FreeName(If(String.IsNullOrWhiteSpace(wantedName), LocalizationService.T("Wasserzeichen"), wantedName.Trim()))
            Append(preset)
        End Sub

        Public Sub DuplicateSelected()
            If _selected Is Nothing Then Return
            TakeOverBench()
            CloseNameEdit()
            Dim copy = _selected.Working.Clone()
            copy.Id = Guid.NewGuid().ToString("N")
            copy.Name = FreeName(copy.Name)
            Append(copy)
        End Sub

        Private Sub Append(preset As WatermarkPresetSettings)
            Dim item As New WatermarkPresetItem(preset, Nothing)
            Items.Add(item)
            SelectedItem = item
            BeginRename()
        End Sub

        Public Sub BeginRename()
            If _selected Is Nothing OrElse _selected.IsRenaming Then Return
            IsConfirmingDelete = False
            _selected.RenameText = _selected.Name
            NameMessage = ""
            _selected.IsRenaming = True
            RaiseEvent RenameStarted(Me, EventArgs.Empty)
        End Sub

        ''' <summary>Uebernimmt den getippten Namen. Ein leerer und ein schon vergebener bleiben mit einer
        ''' Meldung im Feld stehen.</summary>
        ''' <returns>False, wenn das Feld offen bleibt.</returns>
        Public Function CommitRename() As Boolean
            Dim item = RenamingItem
            If item Is Nothing Then Return True
            Dim wanted = item.RenameText.Trim()
            If wanted.Length = 0 Then
                NameMessage = LocalizationService.T("Bitte einen Namen eingeben.")
                Return False
            End If
            If Items.Any(Function(i) i IsNot item AndAlso SameName(i.Name, wanted)) AndAlso Not SameName(item.Name, wanted) Then
                NameMessage = LocalizationService.T("Diesen Namen trägt schon ein anderes Wasserzeichen.")
                Return False
            End If
            item.Name = wanted
            NameMessage = ""
            item.IsRenaming = False
            Return True
        End Function

        Public Sub CancelRename()
            Dim item = RenamingItem
            NameMessage = ""
            If item IsNot Nothing Then item.IsRenaming = False
        End Sub

        ''' <summary>Das Namensfeld verliert den Fokus oder etwas anderes beginnt: ein brauchbarer Name
        ''' gilt, sonst bleibt der bisherige.</summary>
        Public Sub CloseNameEdit()
            If Not CommitRename() Then CancelRename()
        End Sub

        ''' <summary>Der Papierkorb: erst die Rueckfrage, beim zweiten Mal wird geloescht.</summary>
        Public Sub DeleteSelected()
            If _selected Is Nothing Then Return
            If Not IsConfirmingDelete Then
                CloseNameEdit()
                IsConfirmingDelete = True
                Return
            End If
            IsConfirmingDelete = False
            CancelRename()
            Dim item = _selected
            Dim index = Items.IndexOf(item)
            If item.Original IsNot Nothing Then _deleted.Add(item.Original)
            _tileQueue.Remove(item)
            _selected = Nothing
            _baseline = Nothing
            Items.Remove(item)
            item.Thumbnail = Nothing
            If Items.Count > 0 Then
                SelectedItem = Items(Math.Min(index, Items.Count - 1))
            Else
                Me.RaisePropertyChanged(NameOf(SelectedItem))
                RaiseSelectionState()
            End If
        End Sub

        Public Sub CancelDelete()
            IsConfirmingDelete = False
        End Sub

        ' ── Tastatur ────────────────────────────────────────────────────────────────────────────

        ''' <summary>Was eine Taste im Fenster tut. ESC schliesst erst Zug, Namensfeld oder Rueckfrage und
        ''' danach das Fenster; EINGABE uebernimmt den Namen und gehoert sonst dem Feld mit dem Fokus;
        ''' F2 benennt um, ENTF fragt nach dem Loeschen.</summary>
        ''' <param name="sourceIsNameField">Der Fokus steht im Namensfeld einer Kachel.</param>
        Public Function HandleKey(key As Avalonia.Input.Key, sourceIsTextInput As Boolean, sourceIsNameField As Boolean) As AdjustmentPresetKeyResult
            Select Case key
                Case Avalonia.Input.Key.Escape
                    If CancelDrag() Then Return AdjustmentPresetKeyResult.Handled
                    If RenamingItem IsNot Nothing Then
                        CancelRename()
                        Return AdjustmentPresetKeyResult.Handled
                    End If
                    If IsConfirmingDelete Then
                        CancelDelete()
                        Return AdjustmentPresetKeyResult.Handled
                    End If
                Case Avalonia.Input.Key.Enter
                    If sourceIsNameField Then
                        CommitRename()
                        Return AdjustmentPresetKeyResult.Handled
                    End If
                    ' Ein Zahlenfeld uebernimmt damit seinen Wert, das Textfeld nimmt STRG+EINGABE und
                    ' SHIFT+EINGABE als neue Zeile.
                    If sourceIsTextInput Then Return AdjustmentPresetKeyResult.PassThrough
                    If IsConfirmingDelete Then Return AdjustmentPresetKeyResult.PassThrough
                Case Avalonia.Input.Key.F2
                    If sourceIsTextInput Then Return AdjustmentPresetKeyResult.PassThrough
                    BeginRename()
                    Return AdjustmentPresetKeyResult.Handled
                Case Avalonia.Input.Key.Delete
                    If sourceIsTextInput Then Return AdjustmentPresetKeyResult.PassThrough
                    If Not IsConfirmingDelete Then DeleteSelected()
                    Return AdjustmentPresetKeyResult.Handled
            End Select
            Return AdjustmentPresetKeyResult.NotHandled
        End Function

        ' ── Speichern ───────────────────────────────────────────────────────────────────────────

        Private Shared Function IsChanged(item As WatermarkPresetItem) As Boolean
            Return item.Original Is Nothing OrElse
                   Not String.Equals(item.Original.Name, item.Working.Name, StringComparison.Ordinal) OrElse
                   ChangedFields(item.Original, item.Working).Count > 0
        End Function

        ''' <summary>Gibt es etwas, das beim Schliessen ohne Speichern verloren ginge? Nimmt vorher auf,
        ''' was an den Bedienelementen gerade erst bewegt wurde.</summary>
        Friend Function HasUnsavedChanges() As Boolean
            TakeOverBench()
            Return _deleted.Count > 0 OrElse Items.Any(AddressOf IsChanged)
        End Function

        ''' <summary>Schreibt die Aenderungen in die Einstellungen, in einem Vorgang. Ohne Aenderung wird
        ''' nichts geschrieben.</summary>
        ''' <returns>True, wenn etwas geschrieben wurde.</returns>
        Public Function Save() As Boolean
            TakeOverBench()
            CloseNameEdit()
            Dim changed = Items.Where(AddressOf IsChanged).ToList()
            If changed.Count = 0 AndAlso _deleted.Count = 0 Then Return False
            AppSettingsService.Update(
                Sub(s)
                    For Each gone In _deleted
                        Dim stored = FindStored(s.WatermarkPresets, gone)
                        If stored IsNot Nothing Then s.WatermarkPresets.Remove(stored)
                    Next
                    ' Erst alle nachschlagen, dann schreiben: zwei Vorlagen koennen ihre Namen getauscht haben.
                    Dim targets = changed.Select(Function(i) If(i.Original Is Nothing, Nothing, FindStored(s.WatermarkPresets, i.Original))).ToList()
                    Dim lastItem = Items.FirstOrDefault(Function(i) i.Original IsNot Nothing AndAlso SameName(i.Original.Name, s.LastWatermarkPresetName))
                    For n = 0 To changed.Count - 1
                        Dim item = changed(n)
                        Dim stored = targets(n)
                        If stored Is Nothing Then
                            s.WatermarkPresets.Add(item.Working.Clone())
                            Continue For
                        End If
                        stored.Name = item.Working.Name
                        For Each field In ChangedFields(item.Original, item.Working)
                            field.SetValue(stored, field.GetValue(item.Working))
                        Next
                    Next
                    ' Die zuletzt benutzte Vorlage bleibt vorgewaehlt, auch unter neuem Namen.
                    If lastItem IsNot Nothing Then s.LastWatermarkPresetName = lastItem.Name
                End Sub)
            Return True
        End Function

        ''' <summary>Die gespeicherte Fassung einer Vorlage. Ueber die Kennung; der Name hilft, wenn eine
        ''' von Hand bearbeitete Datei dieselbe Kennung zweimal traegt.</summary>
        Private Shared Function FindStored(presets As List(Of WatermarkPresetSettings), original As WatermarkPresetSettings) As WatermarkPresetSettings
            Dim sameId = presets.Where(Function(p) String.Equals(p.Id, original.Id, StringComparison.Ordinal)).ToList()
            Return If(sameId.FirstOrDefault(Function(p) String.Equals(p.Name, original.Name, StringComparison.Ordinal)), sameId.FirstOrDefault())
        End Function

        ''' <summary>Das Fenster ist zu: Bilder freigeben und von der Werkbank abmelden.</summary>
        Public Sub Release()
            If _released Then Return
            _released = True
            RemoveHandler Bench.PropertyChanged, AddressOf OnBenchChanged
            Preview = Nothing
            For Each item In Items
                item.Thumbnail = Nothing
            Next
        End Sub

    End Class

End Namespace
