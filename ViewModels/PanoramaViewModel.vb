Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Eine Aufnahme in der Liste des Panoramas: Nummer nach ihrer Lage von links nach rechts, Name,
    ''' Belichtung, ein kleines Bild, ob sie mitrechnet und ob sie zu den anderen passt.</summary>
    Public NotInheritable Class PanoramaShotRow
        Inherits ViewModelBase

        Private ReadOnly _onIncludedChanged As Action(Of PanoramaShotRow)
        Private _number As Integer
        Private _isIncluded As Boolean = True
        Private _isOmitted As Boolean
        Private _isReference As Boolean
        Private _isReferenceChosen As Boolean
        Private _thumbnail As Bitmap

        Public Sub New(source As HdrSourceInfo, number As Integer, onIncludedChanged As Action(Of PanoramaShotRow),
                       onReferenceClicked As Action(Of PanoramaShotRow))
            Me.Source = source
            _number = number
            _onIncludedChanged = onIncludedChanged
            ReferenceCommand = ReactiveCommand.Create(Sub() onReferenceClicked(Me))
        End Sub

        ''' <summary>Der Knopf der Bezugsaufnahme: waehlt sie oder nimmt ihre Wahl zurueck.</summary>
        Public ReadOnly Property ReferenceCommand As ICommand

        Public ReadOnly Property Source As HdrSourceInfo

        Public Property Number As Integer
            Get
                Return _number
            End Get
            Friend Set(value As Integer)
                Me.RaiseAndSetIfChanged(_number, value)
                Me.RaisePropertyChanged(NameOf(NumberText))
            End Set
        End Property

        Public ReadOnly Property NumberText As String
            Get
                Return _number.ToString(CultureInfo.CurrentCulture)
            End Get
        End Property

        Public ReadOnly Property FileName As String
            Get
                Return Path.GetFileName(Source.Path)
            End Get
        End Property

        ''' <summary>Zeit, Blende und ISO, wie die Kamera sie nennt.</summary>
        Public ReadOnly Property ExposureText As String
            Get
                Return MergeShotRow.ExposureTextFor(Source)
            End Get
        End Property

        ''' <summary>Rechnet die Aufnahme mit? Eine selbst gewaehlte Bezugsaufnahme immer.</summary>
        Public Property IsIncluded As Boolean
            Get
                Return _isIncluded
            End Get
            Set(value As Boolean)
                If _isIncluded = value Then Return
                If _isReferenceChosen Then
                    Me.RaisePropertyChanged(NameOf(IsIncluded))
                    Return
                End If
                Me.RaiseAndSetIfChanged(_isIncluded, value)
                _onIncludedChanged?.Invoke(Me)
            End Set
        End Property

        ''' <summary>Nimmt den letzten Wechsel des Hakens zurueck, ohne ihn zu melden.</summary>
        Friend Sub RevertIncluded()
            _isIncluded = Not _isIncluded
            Me.RaisePropertyChanged(NameOf(IsIncluded))
        End Sub

        ''' <summary>Setzt den Haken, ohne ihn zu melden.</summary>
        Friend Sub SetIncludedQuietly(value As Boolean)
            If _isIncluded <> value Then RevertIncluded()
        End Sub

        ''' <summary>Traegt den Knopf der Bezugsaufnahme: die selbst gewaehlte oder die der Automatik.</summary>
        Public ReadOnly Property IsReference As Boolean
            Get
                Return _isReference
            End Get
        End Property

        ''' <summary>Nur eine selbst gewaehlte Bezugsaufnahme sperrt ihren Haken.</summary>
        Public ReadOnly Property CanExclude As Boolean
            Get
                Return Not _isReferenceChosen
            End Get
        End Property

        Public ReadOnly Property ReferenceHint As String
            Get
                If _isReferenceChosen Then Return LocalizationService.T("Selbst gewählte Bezugsaufnahme. Noch ein Klick kehrt zur Automatik zurück, dann ist die Helligkeit das Mittel aller Aufnahmen.")
                If _isReference Then Return LocalizationService.T("Bezugsaufnahme der Automatik: Bei RAW gilt ihre Bearbeitung, die Helligkeit ist das Mittel aller Aufnahmen. Ein Klick wählt sie fest.")
                Return LocalizationService.T("Als Bezugsaufnahme wählen: Ihre Helligkeit gilt für das Panorama, bei RAW auch ihre Bearbeitung.")
            End Get
        End Property

        Friend Sub SetReference(isReference As Boolean, isChosen As Boolean)
            If _isReference <> isReference Then
                _isReference = isReference
                Me.RaisePropertyChanged(NameOf(IsReference))
            End If
            _isReferenceChosen = isChosen
            Me.RaisePropertyChanged(NameOf(CanExclude))
            Me.RaisePropertyChanged(NameOf(ReferenceHint))
        End Sub

        ''' <summary>Hat der letzte Lauf sie weggelassen, weil sie zu keiner anderen passt?</summary>
        Public Property IsOmitted As Boolean
            Get
                Return _isOmitted
            End Get
            Friend Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isOmitted, value)
            End Set
        End Property

        Public Property Thumbnail As Bitmap
            Get
                Return _thumbnail
            End Get
            Friend Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_thumbnail, value)
            End Set
        End Property
    End Class

    ''' <summary>Was ein Lauf ergab, solange die Ansicht es zeigt. Das Bild selbst liegt nur als Datei im
    ''' Zwischenordner.</summary>
    Friend NotInheritable Class PanoramaStageResult
        Public Property Outcome As PanoramaOutcome
        ''' <summary>Die Aufnahmen des Laufs; auf ihre Stellen beziehen sich Gruppe und Kameras.</summary>
        Public Property Paths As New List(Of String)()
        Public Property Projection As PanoramaProjectionChoice
        ''' <summary>Die selbst gewaehlte Bezugsaufnahme des Laufs, leer bei der Automatik.</summary>
        Public Property ReferencePath As String = ""
        ''' <summary>Die Wahl des Entrauschens im vollen Lauf, leer in einer Vorschau.</summary>
        Public Property DenoiseKey As String = ""
        Public Property IsPreview As Boolean
        ''' <summary>Wie viel kleiner die Aufnahmen der Vorschau waren, 1 im vollen Lauf.</summary>
        Public Property Reduction As Double = 1.0
        Public Property RunFolder As String = ""
        Public Property WorkPath As String = ""
        Public Property SavedPath As String = ""
        Public Property Note As String = ""
        Public Property ResultBitmap As Bitmap
        Public Property SeamBitmap As Bitmap
        ''' <summary>Der von Hand gezogene Rahmen in Anteilen, Nothing fuer den gedeckten Bereich.</summary>
        Public Property CropRect As Avalonia.Rect?
        ''' <summary>Die Rueckfrage ist bejaht: die naechste Vorschau darf dieses ungespeicherte Ergebnis
        ''' ersetzen.</summary>
        Public Property IsReplaceConfirmed As Boolean

        ''' <summary>Masse des vollen Ergebnisses ohne Obergrenze; in der Vorschau hochgerechnet.</summary>
        Public ReadOnly Property FullWidth As Double
            Get
                Return Outcome.FullWidth * Reduction
            End Get
        End Property

        Public ReadOnly Property FullHeight As Double
            Get
                Return Outcome.FullHeight * Reduction
            End Get
        End Property

        ''' <summary>Masse der Datei: im vollen Lauf die geschriebenen, in der Vorschau die zu erwartenden.</summary>
        Public ReadOnly Property FileSize As (Width As Integer, Height As Integer)
            Get
                If Not IsPreview Then Return (Outcome.ResultWidth, Outcome.ResultHeight)
                Dim scale = Math.Min(1.0, Math.Sqrt(PanoramaOptions.MaxResultPixels / (FullWidth * FullHeight)))
                scale = Math.Min(scale, 65534.0 / Math.Max(FullWidth, FullHeight))
                Return (CInt(Math.Floor(FullWidth * scale)), CInt(Math.Floor(FullHeight * scale)))
            End Get
        End Property
    End Class

    ''' <summary>Die Ansicht zum Zusammenfuegen eines Panoramas. Sie sieht aus wie die fuer HDR und Fokusstapel
    ''' und bedient sich genauso, hat aber nur, was ein Panorama braucht: Vorschau, voller Lauf, Speichern,
    ''' Zuschnitt, Naehte, Projektion und Entrauschen.
    '''
    ''' Der Rechenkern ist PanoramaService. Vorschau und voller Lauf gehen denselben Weg, die Vorschau mit
    ''' verkleinerten Aufnahmen; beide schreiben in einen Zwischenordner, erst Speichern legt die Datei in den
    ''' Bestand.</summary>
    Public Class PanoramaViewModel
        Inherits MergeStageViewModel

        ''' <summary>So viele Punkte hat die Leinwand der Vorschau hoechstens; gezeigt wird sie kleiner.</summary>
        Private Const PreviewCanvasPixels As Long = 6000000
        ''' <summary>Wartezeit nach einem Haken oder einer anderen Projektion, bevor die Vorschau rechnet.</summary>
        Private Const PreviewDelayMs As Integer = 300

        Private _paths As New List(Of String)()
        ''' <summary>Die Quelle, neben der das Ergebnis entsteht.</summary>
        Private _firstSource As String = ""
        Private _result As PanoramaStageResult
        Private _workFolder As String = ""
        Private _runNumber As Integer
        ''' <summary>Zaehlt die geladenen Reihen; ein Lauf einer verlassenen Reihe fasst nichts mehr an.</summary>
        Private _loadGeneration As Integer
        Private _cancel As CancellationTokenSource
        Private _scheduledPreview As CancellationTokenSource
        Private _saveTask As Task(Of String)
        Private _isOpeningInEditor As Boolean

        ''' <summary>Was von einem Lauf dieser Reihe zum naechsten bleibt: kleine Fassungen der Aufnahmen und ihre Lage.
        ''' Mit jeder neuen Reihe ein neues, damit ein auslaufender Lauf der alten nichts hineinlegt.</summary>
        Private _prepared As New PanoramaPreparedSeries()

        Private _isRunning As Boolean
        Private _isFullRun As Boolean
        Private _isSaving As Boolean
        Private _progressText As String = ""
        Private _progressPercent As Double
        Private _statusText As String = ""
        ''' <summary>Woran der letzte Lauf scheiterte; faellt mit dem naechsten.</summary>
        Private _runProblem As String = ""
        Private _projection As PanoramaProjectionChoice = PanoramaProjectionChoice.Automatic
        ''' <summary>Die selbst gewaehlte Bezugsaufnahme, leer bei der Automatik.</summary>
        Private _referencePath As String = ""
        Private _cropToCovered As Boolean = True
        Private _isCropToolActive As Boolean
        Private _showSeams As Boolean
        Private _selectedRow As PanoramaShotRow
        Private _holdShot As Boolean
        Private _shotBitmap As Bitmap
        Private _shotGeneration As Integer

        Public Sub New(mainVm As MainWindowViewModel)
            MyBase.New(mainVm)
            BackCommand = ReactiveCommand.Create(Sub() RequestBack())
            PreviewCommand = ReactiveCommand.Create(Sub() StartRun(preview:=True))
            MergeCommand = ReactiveCommand.Create(Sub() StartRun(preview:=False))
            CancelCommand = ReactiveCommand.Create(Sub() CancelRun())
            SaveCommand = ReactiveCommand.Create(Sub() StartSave())
            OpenInEditorCommand = ReactiveCommand.Create(Sub() StartOpenInEditor())
            SelectHandCommand = ReactiveCommand.Create(Sub() IsCropToolActive = False)
            ToggleCropToolCommand = ReactiveCommand.Create(Sub() ToggleCropTool())
            ToggleSeamsCommand = ReactiveCommand.Create(Sub() ShowSeams = Not ShowSeams)
            ResetCropCommand = ReactiveCommand.Create(Sub() ResetCropFrame())
        End Sub

        Public ReadOnly Property BackCommand As ICommand
        Public ReadOnly Property PreviewCommand As ICommand
        Public ReadOnly Property MergeCommand As ICommand
        Public ReadOnly Property CancelCommand As ICommand
        Public ReadOnly Property SaveCommand As ICommand
        Public ReadOnly Property OpenInEditorCommand As ICommand
        Public ReadOnly Property SelectHandCommand As ICommand
        Public ReadOnly Property ToggleCropToolCommand As ICommand
        Public ReadOnly Property ToggleSeamsCommand As ICommand
        Public ReadOnly Property ResetCropCommand As ICommand

        Public ReadOnly Property Rows As New ObservableCollection(Of PanoramaShotRow)()

        Public ReadOnly Property Title As String
            Get
                Return LocalizationService.T("Zu Panorama zusammenfügen")
            End Get
        End Property

        ' ── Reihe ─────────────────────────────────────────────────────────────

        ''' <summary>Belegt die Ansicht mit den Aufnahmen: Vorpruefung und Liste. Ein voriges Ergebnis wird
        ''' verworfen; die Rueckfrage dazu stellt der Aufrufer, die Vorschau startet er danach
        ''' (<see cref="StartRun"/>).</summary>
        ''' <param name="paths">Die lokalen Pfade in beliebiger Reihenfolge.</param>
        ''' <param name="firstSource">Die Quelle, neben der das Ergebnis entsteht, leer, wenn es keinen lokalen
        ''' Ort gibt.</param>
        ''' <returns>False, wenn inzwischen eine andere Reihe geladen wird.</returns>
        Friend Async Function LoadAsync(paths As List(Of String), firstSource As String) As Task(Of Boolean)
            DiscardAll()
            Dim generation = _loadGeneration
            _paths = If(paths, New List(Of String)()).ToList()
            _firstSource = If(firstSource, "")
            Rows.Clear()
            RaiseRunState()
            Dim sources = Await Task.Run(Function() ReadSources(_paths))
            If generation <> _loadGeneration Then Return False
            For i = 0 To sources.Count - 1
                Rows.Add(New PanoramaShotRow(sources(i), i + 1, AddressOf OnIncludedChanged, AddressOf ChooseReference))
            Next
            ResetDenoise()
            _projection = PanoramaProjectionChoice.Automatic
            _referencePath = ""
            _cropToCovered = True
            IsCropToolActive = False
            ShowSeams = False
            SelectedRow = Nothing
            ResetView()
            StatusText = ""
            RaiseAll()
            Dim ignored = LoadThumbnailsAsync(generation)
            Return True
        End Function

        ''' <summary>Kamera, Masse, Belichtung und Brennweite der Dateien, ohne sie zu entwickeln.</summary>
        Private Shared Function ReadSources(paths As List(Of String)) As List(Of HdrSourceInfo)
            Dim sources = HdrMergeService.CheckSources(paths, keepOrder:=True, allowImages:=True).Sources
            ' Bei fertigen Bildern liest die Vorpruefung in dieser Reihenfolge keine Belichtung.
            For Each source In sources.Where(Function(s) s.IsImage)
                Dim shot = MergeSeriesShot.Read(source.Path)
                source.ExposureSeconds = shot.ExposureSeconds
                source.Aperture = shot.Aperture
                source.Iso = shot.Iso
            Next
            For Each source In sources.Where(Function(s) s.Supported)
                source.FocalData = PanoramaFrameMetadata.Read(source.Path)
            Next
            Return sources
        End Function

        ''' <summary>Die kleinen Bilder der Liste aus dem Kachelspeicher, eins nach dem anderen im
        ''' Hintergrund.</summary>
        Private Async Function LoadThumbnailsAsync(generation As Integer) As Task
            For Each row In Rows.ToList()
                If generation <> _loadGeneration Then Return
                Dim source = row.Source.Path
                Dim thumb As Bitmap = Nothing
                Try
                    thumb = Await Task.Run(Function()
                                               Dim info As New FileInfo(source)
                                               If Not info.Exists Then Return CType(Nothing, Bitmap)
                                               Return ThumbnailCacheService.LoadOrCreate(source, info.LastWriteTimeUtc, info.Length)
                                           End Function)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Panorama.Thumbnail", ex)
                End Try
                If generation <> _loadGeneration Then Return
                row.Thumbnail = thumb
            Next
        End Function

        ''' <summary>Die Aufnahmen, die mitrechnen, in der Reihenfolge der Auswahl.</summary>
        Public Function IncludedPaths() As List(Of String)
            Dim included = New HashSet(Of String)(Rows.Where(Function(r) r.IsIncluded).Select(Function(r) r.Source.Path), StringComparer.Ordinal)
            Return _paths.Where(Function(p) included.Contains(p)).Distinct(StringComparer.Ordinal).ToList()
        End Function

        Private Async Sub OnIncludedChanged(row As PanoramaShotRow)
            Try
                Dim generation = _loadGeneration
                If Not Await ConfirmReplaceAsync() Then
                    If generation = _loadGeneration Then row.RevertIncluded()
                    Return
                End If
                If generation <> _loadGeneration Then Return
                If Not row.IsIncluded Then row.IsOmitted = False
                _runProblem = ""
                RaiseAll()
                SchedulePreview()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.IncludedChanged", ex)
            End Try
        End Sub

        ''' <summary>Klick auf den Knopf einer Aufnahme: sie wird Bezugsaufnahme und rechnet damit mit. War sie es schon
        ''' durch eigene Wahl, gilt wieder die Automatik.</summary>
        Private Async Sub ChooseReference(row As PanoramaShotRow)
            Try
                If Not IsIdle Then Return
                Dim generation = _loadGeneration
                Dim before = _referencePath, wasIncluded = row.IsIncluded
                Dim path = row.Source.Path
                _referencePath = If(String.Equals(before, path, StringComparison.Ordinal), "", path)
                If _referencePath.Length > 0 Then row.SetIncludedQuietly(True)
                MarkReference()
                If Not Await ConfirmReplaceAsync() Then
                    If generation <> _loadGeneration Then Return
                    _referencePath = before
                    row.SetIncludedQuietly(wasIncluded)
                    MarkReference()
                    Return
                End If
                If generation <> _loadGeneration Then Return
                _runProblem = ""
                RaiseAll()
                SchedulePreview()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.ChooseReference", ex)
            End Try
        End Sub

        ''' <summary>Zeigt an den Knoepfen, wer Bezugsaufnahme ist: die gewaehlte, sonst die, die der gezeigte Lauf nahm,
        ''' und ohne einen solchen die mittlere der Aufnahmen mit Haken.</summary>
        Private Sub MarkReference()
            Dim shown = _referencePath
            If shown.Length = 0 Then
                Dim included = Rows.Where(Function(r) r.IsIncluded).Select(Function(r) r.Source.Path).ToList()
                If _result IsNot Nothing AndAlso _result.ReferencePath.Length = 0 Then shown = _result.Paths(_result.Outcome.Image.ReferenceIndex)
                If Not included.Contains(shown) Then shown = If(included.Count > 0, included(included.Count \ 2), "")
            End If
            For Each row In Rows
                row.SetReference(String.Equals(row.Source.Path, shown, StringComparison.Ordinal),
                                 String.Equals(row.Source.Path, _referencePath, StringComparison.Ordinal))
            Next
        End Sub

        ''' <summary>Fragt, bevor die neue Vorschau nach einer Aenderung ein ungespeichertes volles Ergebnis ersetzt.
        ''' Bis diese Vorschau gerechnet oder abgebrochen ist, fragt eine weitere Aenderung nicht noch
        ''' einmal. False: es soll bleiben, und die Aenderung ist zurueckzunehmen.</summary>
        Private Async Function ConfirmReplaceAsync() As Task(Of Boolean)
            Dim shown = _result
            If _mainVm Is Nothing OrElse Not HasUnsavedResult OrElse shown.IsReplaceConfirmed Then Return True
            Dim confirmed = Await _mainVm.ShowDeleteConfirmAsync(Title, LocalizationService.T("Das Ergebnis ist noch nicht gespeichert. Verwerfen?"),
                                                                 True, "Verwerfen", "Abbrechen")
            shown.IsReplaceConfirmed = confirmed
            ' Das Bedienelement nimmt den alten Wert erst an, wenn es mit seiner eigenen Aenderung fertig ist.
            If Not confirmed Then Await Task.Yield()
            Return confirmed
        End Function

        Public ReadOnly Property SummaryText As String
            Get
                Dim usable = Rows.FirstOrDefault(Function(r) r.Source.Supported)?.Source
                If usable Is Nothing Then Return ""
                Return String.Format(LocalizationService.T("{0} Aufnahmen, {1}, je {2} x {3} Punkte"), Rows.Count,
                                     ImageInfoService.DisplayCameraName((usable.Make & " " & usable.Model).Trim()), usable.Width, usable.Height)
            End Get
        End Property

        Public ReadOnly Property IncludedCountText As String
            Get
                Dim included = Rows.Where(Function(r) r.IsIncluded).Count()
                If included = Rows.Count Then Return ""
                Return String.Format(LocalizationService.T("{0} von {1} Aufnahmen werden zusammengefügt"), included, Rows.Count)
            End Get
        End Property

        ''' <summary>Eine Reihe aus fertigen Bildern: das Ergebnis wird ein TIFF statt einer DNG.</summary>
        Public ReadOnly Property IsImageSeries As Boolean
            Get
                Dim included = Rows.Where(Function(r) r.IsIncluded).ToList()
                Return included.Count > 0 AndAlso included.All(Function(r) r.Source.IsImage)
            End Get
        End Property

        Private ReadOnly Property ResultExtension As String
            Get
                Return If(IsImageSeries, FocusStackImageInput.ResultExtension, ".dng")
            End Get
        End Property

        ''' <summary>Warum sich diese Aufnahmen nicht zusammen rechnen lassen, gemessen nur an denen mit Haken;
        ''' leer, wenn es geht.</summary>
        Private Function SourceProblem() As String
            If Rows.Count = 0 Then Return ""
            Dim included = Rows.Where(Function(r) r.IsIncluded).Select(Function(r) r.Source).ToList()
            Dim problems As New List(Of String)()
            For Each source In included.Where(Function(s) Not s.Supported)
                problems.Add(String.Format(If(IsMergedSource(source.Path),
                    LocalizationService.T("{0} ist schon zusammengefügt oder in lineares Licht umgerechnet. Ein Panorama braucht die ursprünglichen Aufnahmen."),
                    LocalizationService.T("Nicht lesbar: {0}")), Path.GetFileName(source.Path)))
            Next
            Dim usable = included.Where(Function(s) s.Supported).ToList()
            If usable.Any(Function(s) s.IsImage) AndAlso usable.Any(Function(s) Not s.IsImage) Then
                problems.Add(LocalizationService.T("RAW und fertige Bilder lassen sich nicht zu einem Panorama zusammenfügen. Entweder nur RAW oder nur TIFF, JPEG und PNG wählen."))
            ElseIf usable.Any(Function(s) Not (String.Equals(s.Make, usable(0).Make, StringComparison.OrdinalIgnoreCase) AndAlso
                                               String.Equals(s.Model, usable(0).Model, StringComparison.OrdinalIgnoreCase))) Then
                problems.Add(LocalizationService.T("Die Aufnahmen stammen nicht von derselben Kamera."))
            End If
            If included.Count < 2 Then problems.Add(LocalizationService.T("Für ein Panorama müssen mindestens zwei Aufnahmen ausgewählt sein, RAW oder TIFF, JPEG und PNG."))
            If _firstSource.Length = 0 Then problems.Add(LocalizationService.T("Für Bilder vom Server einen lokalen Ordner öffnen; dort entsteht das Ergebnis."))
            Return String.Join(Environment.NewLine, problems)
        End Function

        ''' <summary>Ein HDR, ein Fokusstapel oder eine andere Datei in linearem Licht statt einer Aufnahme.</summary>
        Private Shared Function IsMergedSource(path As String) As Boolean
            Return File.Exists(path) AndAlso (RawDecodeService.IsLinearLightSource(path) OrElse HdrMergeService.IsOwnLinearDng(path))
        End Function

        ' ── Meldungen ─────────────────────────────────────────────────────────

        ''' <summary>Warum es kein Ergebnis gibt; leer, wenn alles geht.</summary>
        Public ReadOnly Property ProblemText As String
            Get
                Dim source = SourceProblem()
                Return If(source.Length > 0, source, _runProblem)
            End Get
        End Property

        Public ReadOnly Property HasProblem As Boolean
            Get
                Return ProblemText.Length > 0
            End Get
        End Property

        ''' <summary>Nennen die Aufnahmen mit Haken, die auch dazu passen, verschiedene Brennweiten? Bei Aufnahmen
        ''' verschiedener Kameras steht schon der Grund da, warum sie nicht zusammengehen.</summary>
        Private Function HasMixedFocalLengths() As Boolean
            Return PanoramaFocalLength.AreMixed(Rows.Where(Function(r) r.IsIncluded AndAlso Not r.IsOmitted).Select(Function(r) r.Source.FocalData)) AndAlso
                   SourceProblem().Length = 0
        End Function

        ''' <summary>Hinweise: verschiedene Brennweiten (schon vor dem ersten Ergebnis), dann zum gezeigten Ergebnis
        ''' weggelassene Aufnahmen, Verkleinerung, nicht lesbare Bearbeitung der Bezugsaufnahme, Entrauschen.</summary>
        Public ReadOnly Property NoteText As String
            Get
                Dim notes As New List(Of String)()
                If HasMixedFocalLengths() Then notes.Add(LocalizationService.T("Die Aufnahmen haben verschiedene Brennweiten. Das Panorama kann dadurch schief werden."))
                If _result Is Nothing Then Return String.Join(Environment.NewLine, notes)
                Dim omitted = _result.Outcome.Alignment.Omitted.Count
                If omitted = 1 Then
                    notes.Add(LocalizationService.T("1 Aufnahme passt nicht dazu und wurde weggelassen."))
                ElseIf omitted > 1 Then
                    notes.Add(String.Format(LocalizationService.T("{0} Aufnahmen passen nicht dazu und wurden weggelassen."), omitted))
                End If
                Dim size = _result.FileSize
                Dim megapixels = size.Width / 1000000.0 * size.Height
                Dim fullMegapixels = _result.FullWidth * _result.FullHeight / 1000000.0
                If If(_result.IsPreview, fullMegapixels > megapixels * 1.005, _result.Outcome.IsReduced) Then
                    notes.Add(String.Format(LocalizationService.T("Auf {0} MP verkleinert, voll wären es {1} MP."),
                                            megapixels.ToString("0", CultureInfo.CurrentCulture), fullMegapixels.ToString("0", CultureInfo.CurrentCulture)))
                End If
                Dim unreadable = MergeViewModel.UnreadableReferenceNote(_result.Outcome.UnreadableReference)
                If unreadable.Length > 0 Then notes.Add(unreadable)
                If _result.Note.Length > 0 Then notes.Add(_result.Note)
                Return String.Join(Environment.NewLine, notes)
            End Get
        End Property

        Public ReadOnly Property HasNote As Boolean
            Get
                Return NoteText.Length > 0
            End Get
        End Property

        ''' <summary>Was zuletzt geschah: Vorschau, bereit, gespeichert, abgebrochen.</summary>
        Public Property StatusText As String
            Get
                Return _statusText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_statusText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasStatus))
            End Set
        End Property

        Public ReadOnly Property HasStatus As Boolean
            Get
                Return _statusText.Length > 0
            End Get
        End Property

        ''' <summary>Der Name, unter dem Speichern das Ergebnis ablegt; ein belegter erscheint schon nummeriert.</summary>
        Public ReadOnly Property TargetText As String
            Get
                If _firstSource.Length = 0 Then Return ""
                Return String.Format(LocalizationService.T("Ziel: {0}"), Path.GetFileName(TargetPath()))
            End Get
        End Property

        Private Function TargetPath() As String
            Return HdrMergeService.TargetPathFor(_firstSource, PanoramaService.FileSuffix, ResultExtension)
        End Function

        ''' <summary>Masse der Datei; nach der Vorschau die zu erwartenden.</summary>
        Public ReadOnly Property SizeText As String
            Get
                If _result Is Nothing Then Return ""
                Dim size = _result.FileSize
                Return String.Format(LocalizationService.T("Ergebnis: {0} x {1} Punkte, {2} MP"), size.Width, size.Height,
                                     (size.Width / 1000000.0 * size.Height).ToString("0.#", CultureInfo.CurrentCulture))
            End Get
        End Property

        ''' <summary>Bedarf des vollen Laufs an Arbeitsspeicher; er haengt an der Groesse des Panoramas und steht
        ''' deshalb erst nach der Vorschau da.</summary>
        Public ReadOnly Property MemoryText As String
            Get
                Dim source = Rows.FirstOrDefault(Function(r) r.Source.Supported)?.Source
                If _result Is Nothing OrElse source Is Nothing Then Return ""
                Dim size = _result.FileSize
                Dim available = AvailableMemoryService.AvailableBytes()
                Dim needed = PanoramaMemory.EstimatedBytes(CLng(size.Width) * size.Height, CLng(source.Width) * source.Height, available)
                Const Gigabyte As Double = 1024.0 * 1024.0 * 1024.0
                Dim neededText = (needed / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture)
                If available <= 0 Then Return String.Format(LocalizationService.T("Speicherbedarf rund {0} GB"), neededText)
                Return String.Format(LocalizationService.T("Speicherbedarf rund {0} GB, frei {1} GB"), neededText,
                                     (available / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture))
            End Get
        End Property

        ' ── Einstellungen ─────────────────────────────────────────────────────

        Public ReadOnly Property ProjectionOptions As IReadOnlyList(Of String)
            Get
                Return {LocalizationService.T("Automatisch"), LocalizationService.T("Eben"), LocalizationService.T("Zylindrisch")}
            End Get
        End Property

        ''' <summary>Stelle in <see cref="ProjectionOptions"/>, in der Reihenfolge von PanoramaProjectionChoice.</summary>
        Public Property ProjectionIndex As Integer
            Get
                Return CInt(_projection)
            End Get
            Set(value As Integer)
                If value < 0 OrElse value > CInt(PanoramaProjectionChoice.Cylindrical) OrElse value = CInt(_projection) Then Return
                ChangeProjection(CType(value, PanoramaProjectionChoice))
            End Set
        End Property

        Private Async Sub ChangeProjection(value As PanoramaProjectionChoice)
            Try
                Dim generation = _loadGeneration
                Dim before = _projection
                _projection = value
                If Not Await ConfirmReplaceAsync() Then
                    If generation <> _loadGeneration Then Return
                    _projection = before
                    Me.RaisePropertyChanged(NameOf(ProjectionIndex))
                    Return
                End If
                If generation <> _loadGeneration Then Return
                _runProblem = ""
                RaiseAll()
                SchedulePreview()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.ProjectionChanged", ex)
            End Try
        End Sub

        ''' <summary>Was die Automatik gewaehlt hat, und der Bildwinkel; leer ohne Ergebnis.</summary>
        Public ReadOnly Property ProjectionText As String
            Get
                If _result Is Nothing Then Return ""
                Dim alignment = _result.Outcome.Alignment
                Dim across = Math.Round(alignment.HorizontalDegrees).ToString("0", CultureInfo.CurrentCulture)
                Dim down = Math.Round(alignment.VerticalDegrees).ToString("0", CultureInfo.CurrentCulture)
                If _result.Projection <> PanoramaProjectionChoice.Automatic Then
                    Return String.Format(LocalizationService.T("Bildwinkel {0} x {1} Grad"), across, down)
                End If
                Return String.Format(If(alignment.Projection.Kind = PanoramaProjectionKind.Planar,
                                        LocalizationService.T("Gewählt: Eben. Bildwinkel {0} x {1} Grad"),
                                        LocalizationService.T("Gewählt: Zylindrisch. Bildwinkel {0} x {1} Grad")), across, down)
            End Get
        End Property

        Public ReadOnly Property HasProjectionText As Boolean
            Get
                Return _result IsNot Nothing
            End Get
        End Property

        Public Overrides ReadOnly Property IsDenoiseApplicable As Boolean
            Get
                Return Not IsImageSeries
            End Get
        End Property

        Protected Overrides Sub OnDenoiseChanged()
            MyBase.OnDenoiseChanged()
            Me.RaisePropertyChanged(NameOf(IsResultOutdated))
        End Sub

        Protected Overrides Sub OnDenoiseAmountChanged()
            Me.RaisePropertyChanged(NameOf(IsResultOutdated))
        End Sub

        ''' <summary>Die Wahl des Entrauschens als Text zum Vergleichen, leer ohne.</summary>
        Private Function DenoiseKey() As String
            Dim request = DenoiseRequestForRun()
            If request Is Nothing Then Return ""
            Return String.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", request.Automatic, request.Strength, request.Grain)
        End Function

        ''' <summary>Das gezeigte Ergebnis ist mit anderen Aufnahmen oder Einstellungen gerechnet, etwa nach einer
        ''' abgebrochenen Vorschau. Das Entrauschen zaehlt nur beim vollen Lauf.</summary>
        Public ReadOnly Property IsResultOutdated As Boolean
            Get
                If _result Is Nothing OrElse _isRunning Then Return False
                Return _result.Projection <> _projection OrElse _result.ReferencePath <> _referencePath OrElse Not _result.Paths.SequenceEqual(IncludedPaths()) OrElse
                       (Not _result.IsPreview AndAlso _result.DenoiseKey <> DenoiseKey())
            End Get
        End Property

        ' ── Buehne ────────────────────────────────────────────────────────────

        Public ReadOnly Property ResultBitmap As Bitmap
            Get
                Return _result?.ResultBitmap
            End Get
        End Property

        Public ReadOnly Property SeamBitmap As Bitmap
            Get
                Return _result?.SeamBitmap
            End Get
        End Property

        Public ReadOnly Property HasResult As Boolean
            Get
                Return ResultBitmap IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property IsPlaceholderVisible As Boolean
            Get
                Return Not HasResult AndAlso Not _isRunning
            End Get
        End Property

        Public Property ShowSeams As Boolean
            Get
                Return _showSeams
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_showSeams, value)
                Me.RaisePropertyChanged(NameOf(IsSeamLayerVisible))
            End Set
        End Property

        Public ReadOnly Property IsSeamLayerVisible As Boolean
            Get
                Return _showSeams AndAlso SeamBitmap IsNot Nothing AndAlso Not IsShotShownAlone
            End Get
        End Property

        ''' <summary>Die in der Liste gewaehlte Aufnahme; die Buehne umrandet sie.</summary>
        Public Property SelectedRow As PanoramaShotRow
            Get
                Return _selectedRow
            End Get
            Set(value As PanoramaShotRow)
                If _selectedRow Is value Then Return
                _selectedRow = value
                Me.RaisePropertyChanged(NameOf(SelectedRow))
                RefreshShot()
            End Set
        End Property

        ''' <summary>Der Umriss der gewaehlten Aufnahme in Anteilen des Panoramas, als Linienzuege; leer ohne.</summary>
        Friend Function SelectedOutline() As List(Of List(Of (X As Double, Y As Double)))
            Return PanoramaStageLayers.Outline(_result?.Outcome.Alignment, SelectedIndex())
        End Function

        ''' <summary>Die Stelle der gewaehlten Aufnahme im gezeigten Lauf, -1 ohne.</summary>
        Private Function SelectedIndex() As Integer
            If _result Is Nothing OrElse _selectedRow Is Nothing Then Return -1
            Return _result.Paths.IndexOf(_selectedRow.Source.Path)
        End Function

        ''' <summary>Waehlt die vorige (-1) oder naechste (1) Aufnahme der Liste.</summary>
        Public Sub SelectNeighborShot(direction As Integer)
            If Rows.Count = 0 Then Return
            Dim index = If(_selectedRow Is Nothing, -1, Rows.IndexOf(_selectedRow))
            SelectedRow = Rows(If(index < 0, 0, Math.Max(0, Math.Min(Rows.Count - 1, index + direction))))
        End Sub

        ''' <summary>X gehalten: die gewaehlte Aufnahme allein an ihrem Platz.</summary>
        Public Property HoldShot As Boolean
            Get
                Return _holdShot
            End Get
            Set(value As Boolean)
                If _holdShot = value Then Return
                _holdShot = value
                RaiseShotState()
            End Set
        End Property

        ''' <summary>Die gewaehlte Aufnahme an ihrem Platz im Panorama, ringsum durchsichtig.</summary>
        Public ReadOnly Property ShotBitmap As Bitmap
            Get
                Return _shotBitmap
            End Get
        End Property

        Public ReadOnly Property IsShotShownAlone As Boolean
            Get
                Return _holdShot AndAlso _shotBitmap IsNot Nothing
            End Get
        End Property

        ''' <summary>Das Panorama selbst; weg, solange eine Aufnahme allein steht.</summary>
        Public ReadOnly Property IsResultVisible As Boolean
            Get
                Return HasResult AndAlso Not IsShotShownAlone
            End Get
        End Property

        Private Sub RaiseShotState()
            Me.RaisePropertyChanged(NameOf(HoldShot))
            Me.RaisePropertyChanged(NameOf(ShotBitmap))
            Me.RaisePropertyChanged(NameOf(IsShotShownAlone))
            Me.RaisePropertyChanged(NameOf(IsResultVisible))
            Me.RaisePropertyChanged(NameOf(IsSeamLayerVisible))
        End Sub

        ''' <summary>Entwickelt die gewaehlte Aufnahme fuer <see cref="HoldShot"/>, kurz nach der Wahl, damit das
        ''' Laufen durch die Liste nicht jede entwickelt.</summary>
        Private Async Sub RefreshShot()
            Try
                Dim generation = Interlocked.Increment(_shotGeneration)
                ReleaseLater(_shotBitmap)
                _shotBitmap = Nothing
                RaiseShotState()
                Dim index = SelectedIndex()
                Dim shown = _result
                If index < 0 OrElse shown?.ResultBitmap Is Nothing OrElse shown.Outcome.Alignment.Cameras(index) Is Nothing Then Return
                Await Task.Delay(MergeViewModel.ShotPreviewDelayMs)
                If generation <> _shotGeneration Then Return
                Dim size = shown.ResultBitmap.PixelSize
                Dim source = shown.Paths(index)
                Dim layer = Await Task.Run(Function() RenderShot(source, shown.Outcome, index, size.Width, size.Height))
                If generation <> _shotGeneration Then
                    layer?.Dispose()
                    Return
                End If
                _shotBitmap = layer
                RaiseShotState()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.Shot", ex)
            End Try
        End Sub

        ''' <summary>Eine RAW so hell, wie das Panorama sie nimmt: der Angleich ist dort ein Faktor auf lineares
        ''' Licht, hier Blenden der Belichtung.</summary>
        Private Shared Function RenderShot(path As String, outcome As PanoramaOutcome, index As Integer, width As Integer, height As Integer) As Bitmap
            Dim gain = outcome.Image.Gains(index)
            Dim stops = If(gain IsNot Nothing AndAlso gain(1) > 0 AndAlso RawPreviewService.IsCameraRaw(path), Math.Log2(gain(1)), 0.0)
            Using shot = MergeViewModel.RenderShotBitmap(path, stops, fullSensor:=True)
                Using layer = PanoramaStageLayers.ShotLayer(shot, outcome.Alignment, index, width, height)
                    If layer Is Nothing Then Return Nothing
                    Return ImageProcessor.ToAvaloniaBitmap(layer)
                End Using
            End Using
        End Function

        ' ── Zuschnitt ─────────────────────────────────────────────────────────

        ''' <summary>Das Ergebnis oeffnet im Editor auf den Rahmen zugeschnitten; die Datei behaelt die ganze
        ''' Flaeche.</summary>
        Public Property CropToCovered As Boolean
            Get
                Return _cropToCovered
            End Get
            Set(value As Boolean)
                If _cropToCovered = value OrElse _isSaving Then
                    Me.RaisePropertyChanged(NameOf(CropToCovered))
                    Return
                End If
                MarkSavedCropChanged()
                _cropToCovered = value
                If Not value Then IsCropToolActive = False
                RaiseCropChanged()
            End Set
        End Property

        Public Property IsCropToolActive As Boolean
            Get
                Return _isCropToolActive
            End Get
            Private Set(value As Boolean)
                _isCropToolActive = value
                Me.RaisePropertyChanged(NameOf(IsCropToolActive))
                Me.RaisePropertyChanged(NameOf(IsHandActive))
                Me.RaisePropertyChanged(NameOf(CropFrame))
            End Set
        End Property

        ''' <summary>Ziehen verschiebt das Bild.</summary>
        Public ReadOnly Property IsHandActive As Boolean
            Get
                Return Not _isCropToolActive
            End Get
        End Property

        ''' <summary>Schaltet das Werkzeug; Einschalten schaltet den Zuschnitt mit ein.</summary>
        Private Sub ToggleCropTool()
            If _isCropToolActive Then
                IsCropToolActive = False
            ElseIf HasResult AndAlso Not _isSaving Then
                CropToCovered = True
                IsCropToolActive = True
            End If
        End Sub

        ''' <summary>Das groesste ganz gedeckte Rechteck in Anteilen; das ganze Bild, wenn es keins gibt.</summary>
        Private Function CoveredRect() As Avalonia.Rect
            Dim crop = _result?.Outcome.Image.Crop
            If Not crop.HasValue Then Return New Avalonia.Rect(0, 0, 1, 1)
            Dim width = CDbl(_result.Outcome.ResultWidth), height = CDbl(_result.Outcome.ResultHeight)
            Return New Avalonia.Rect(crop.Value.Left / width, crop.Value.Top / height, crop.Value.Width / width, crop.Value.Height / height)
        End Function

        ''' <summary>Der Rahmen, der gilt, in Anteilen; Nothing ohne Ergebnis, ohne Zuschnitt oder wenn er alles
        ''' deckt und das Werkzeug nicht offen ist.</summary>
        Public ReadOnly Property CropFrame As Avalonia.Rect?
            Get
                If Not _cropToCovered OrElse Not HasResult Then Return Nothing
                Dim rect = If(_result.CropRect, CoveredRect())
                If Not _isCropToolActive AndAlso MergeViewModel.IsFullFrame(rect) Then Return Nothing
                Return rect
            End Get
        End Property

        ''' <summary>Setzt den Rahmen von der Buehne aus, begrenzt auf das Bild.</summary>
        Public Sub SetCropFrame(rect As Avalonia.Rect)
            If _result Is Nothing OrElse _isSaving OrElse _isRunning Then Return
            Dim limited = rect.Intersect(New Avalonia.Rect(0, 0, 1, 1))
            If limited.Width <= 0 OrElse limited.Height <= 0 Then Return
            _result.CropRect = limited
            MarkSavedCropChanged()
            RaiseCropChanged()
        End Sub

        ' Der Stand vor einem Zug auf der Buehne, auf den ESC zurueckfuehrt. Aendern kann ein Zug hier nur
        ' den Zuschnitt des gezeigten Ergebnisses.
        Private _gestureResult As PanoramaStageResult
        Private _gestureCropRect As Avalonia.Rect?
        Private _gestureSavedPath As String = ""

        ''' <summary>Ein Druck auf der Buehne.</summary>
        Friend Sub BeginGesture()
            _gestureResult = _result
            _gestureCropRect = _result?.CropRect
            _gestureSavedPath = If(_result?.SavedPath, "")
        End Sub

        ''' <summary>Losgelassen: der Zug gilt.</summary>
        Friend Sub CompleteGesture()
            _gestureResult = Nothing
        End Sub

        ''' <summary>Verwirft den laufenden Zug.</summary>
        Friend Sub CancelGesture()
            Dim before = _gestureResult
            _gestureResult = Nothing
            If before Is Nothing OrElse Not Object.ReferenceEquals(before, _result) Then Return
            before.CropRect = _gestureCropRect
            If before.SavedPath <> _gestureSavedPath Then
                before.SavedPath = _gestureSavedPath
                RaiseRunState()
            End If
            RaiseCropChanged()
        End Sub

        ''' <summary>Zurueck auf den gedeckten Bereich.</summary>
        Public Sub ResetCropFrame()
            If _result Is Nothing OrElse _isSaving OrElse _isRunning Then Return
            If _result.CropRect.HasValue Then MarkSavedCropChanged()
            _result.CropRect = Nothing
            RaiseCropChanged()
        End Sub

        ''' <summary>Der Zuschnitt eines gespeicherten Ergebnisses ist anders als in seiner Datei: es gilt wieder
        ''' als ungespeichert. Die gespeicherte Datei bleibt, wie sie ist.</summary>
        Private Sub MarkSavedCropChanged()
            If _result Is Nothing OrElse _result.SavedPath.Length = 0 Then Return
            _result.SavedPath = ""
            RaiseRunState()
        End Sub

        ''' <summary>Der Rahmen in Punkten einer Flaeche dieser Masse, Nothing ohne Zuschnitt oder wenn er alles
        ''' deckt.</summary>
        Private Function CropPixels(width As Integer, height As Integer) As SkiaSharp.SKRectI?
            If Not _cropToCovered OrElse Not HasResult OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            Dim r = If(_result.CropRect, CoveredRect())
            Dim left = CInt(Math.Round(r.X * width)), top = CInt(Math.Round(r.Y * height))
            Dim right = Math.Max(left + 1, Math.Min(width, CInt(Math.Round(r.Right * width))))
            Dim bottom = Math.Max(top + 1, Math.Min(height, CInt(Math.Round(r.Bottom * height))))
            Dim pixels As New SkiaSharp.SKRectI(left, top, right, bottom)
            If MergeCommonCrop.IsFull(pixels, width, height) Then Return Nothing
            Return pixels
        End Function

        ''' <summary>Der Rahmen in Punkten der Datei, wie <see cref="SizeText"/> sie nennt.</summary>
        Friend Function CropPixelRect() As SkiaSharp.SKRectI?
            If _result Is Nothing Then Return Nothing
            Dim size = _result.FileSize
            Return CropPixels(size.Width, size.Height)
        End Function

        ''' <summary>Masse der Datei fuer den Zug am Rahmen.</summary>
        Friend Function FrameAreaSize() As (Width As Integer, Height As Integer)
            Return If(_result Is Nothing, (0, 0), _result.FileSize)
        End Function

        Public ReadOnly Property CropText As String
            Get
                Dim pixels = CropPixelRect()
                If Not pixels.HasValue Then Return ""
                Dim size = _result.FileSize
                Dim share = 100.0 * pixels.Value.Width * pixels.Value.Height / (CDbl(size.Width) * size.Height)
                Return String.Format(LocalizationService.T("Zuschnitt {0} x {1} Punkte, {2} Prozent der Fläche"),
                                     pixels.Value.Width, pixels.Value.Height, Math.Floor(share).ToString(CultureInfo.CurrentCulture))
            End Get
        End Property

        Public ReadOnly Property HasCropText As Boolean
            Get
                Return CropText.Length > 0
            End Get
        End Property

        Private Sub RaiseCropChanged()
            Me.RaisePropertyChanged(NameOf(CropToCovered))
            Me.RaisePropertyChanged(NameOf(CropFrame))
            Me.RaisePropertyChanged(NameOf(CropText))
            Me.RaisePropertyChanged(NameOf(HasCropText))
        End Sub

        ' ── Zustand der Knoepfe ───────────────────────────────────────────────

        Public ReadOnly Property IsRunning As Boolean
            Get
                Return _isRunning
            End Get
        End Property

        ''' <summary>Weder Lauf noch Speichern: Liste und Einstellungen sind bedienbar.</summary>
        Public ReadOnly Property IsIdle As Boolean
            Get
                Return Not _isRunning AndAlso Not _isSaving
            End Get
        End Property

        Public ReadOnly Property CanMerge As Boolean
            Get
                Return IsIdle AndAlso Rows.Count > 0 AndAlso SourceProblem().Length = 0
            End Get
        End Property

        ''' <summary>Ein volles Ergebnis, das noch nicht gespeichert ist.</summary>
        Public ReadOnly Property HasUnsavedResult As Boolean
            Get
                Return _result IsNot Nothing AndAlso Not _result.IsPreview AndAlso _result.SavedPath.Length = 0
            End Get
        End Property

        Public ReadOnly Property CanSave As Boolean
            Get
                Return IsIdle AndAlso HasUnsavedResult
            End Get
        End Property

        ''' <summary>Welcher Knopf hervorgehoben ist: Zusammenfuegen, bis ein volles, ungespeichertes Ergebnis da
        ''' ist, dann Speichern.</summary>
        Public ReadOnly Property IsMergeNextStep As Boolean
            Get
                Return Not CanSave AndAlso Not _isSaving
            End Get
        End Property

        Public ReadOnly Property CanOpenInEditor As Boolean
            Get
                Return IsIdle AndAlso (HasUnsavedResult OrElse CurrentSavedPath().Length > 0)
            End Get
        End Property

        Private Function CurrentSavedPath() As String
            Dim path = If(_result?.SavedPath, "")
            Return If(path.Length > 0 AndAlso File.Exists(path), path, "")
        End Function

        Public Property ProgressText As String
            Get
                Return _progressText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_progressText, If(value, ""))
            End Set
        End Property

        Public Property ProgressPercent As Double
            Get
                Return _progressPercent
            End Get
            Private Set(value As Double)
                Me.RaiseAndSetIfChanged(_progressPercent, value)
            End Set
        End Property

        Private Sub RaiseRunState()
            For Each name In {NameOf(IsRunning), NameOf(IsIdle), NameOf(CanMerge), NameOf(CanSave), NameOf(IsMergeNextStep),
                              NameOf(CanOpenInEditor), NameOf(HasUnsavedResult), NameOf(IsPlaceholderVisible), NameOf(IsResultOutdated)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        ''' <summary>Alles, was an Reihe, Einstellungen und Ergebnis haengt.</summary>
        Private Sub RaiseAll()
            For Each name In {NameOf(SummaryText), NameOf(IncludedCountText), NameOf(IsImageSeries), NameOf(ProblemText), NameOf(HasProblem),
                              NameOf(NoteText), NameOf(HasNote), NameOf(TargetText), NameOf(SizeText), NameOf(MemoryText),
                              NameOf(ProjectionIndex), NameOf(ProjectionText), NameOf(HasProjectionText),
                              NameOf(ResultBitmap), NameOf(SeamBitmap), NameOf(HasResult)}
                Me.RaisePropertyChanged(name)
            Next
            MarkReference()
            RaiseDenoiseApplicability()
            RaiseCropChanged()
            RaiseShotState()
            RaiseRunState()
        End Sub

        ' ── Lauf ──────────────────────────────────────────────────────────────

        ''' <summary>Startet Vorschau oder vollen Lauf ohne zu warten.</summary>
        Friend Async Sub StartRun(preview As Boolean)
            Try
                Await RunAsync(preview)
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.Run", ex)
                StatusText = LocalizationService.T("Panorama konnte nicht erstellt werden")
            End Try
        End Sub

        ''' <summary>Rechnet die Vorschau kurz nach einer Aenderung neu.</summary>
        Private Async Sub SchedulePreview()
            Try
                CancelScheduledPreview()
                If Not CanMerge Then Return
                Dim token As New CancellationTokenSource()
                _scheduledPreview = token
                Await Task.Delay(PreviewDelayMs)
                If token.IsCancellationRequested Then Return
                _scheduledPreview = Nothing
                Await RunAsync(preview:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.ScheduledPreview", ex)
            End Try
        End Sub

        ''' <summary>Nimmt eine geplante Vorschau zurueck, die noch nicht rechnet. True, wenn es eine gab.</summary>
        Private Function CancelScheduledPreview() As Boolean
            Dim scheduled = _scheduledPreview
            _scheduledPreview = Nothing
            scheduled?.Cancel()
            Return scheduled IsNot Nothing
        End Function

        ''' <summary>Rechnet das Panorama in den Zwischenordner und zeigt es. True, wenn ein Ergebnis bereitsteht.
        '''
        ''' Nach einem Abbruch steht wieder das vorige Ergebnis da. Scheitert die Vorschau, gibt es keins mehr: es
        ''' gehoerte zu anderen Aufnahmen oder Einstellungen. Scheitert der volle Lauf (etwa am Speicher), bleibt
        ''' die Vorschau stehen.</summary>
        Public Async Function RunAsync(Optional preview As Boolean = False) As Task(Of Boolean)
            CancelScheduledPreview()
            If Not CanMerge Then Return False
            Dim generation = _loadGeneration
            Dim prepared = _prepared
            Dim previous = _result
            Dim result As New PanoramaStageResult With {
                .Paths = IncludedPaths(), .Projection = _projection, .ReferencePath = _referencePath, .IsPreview = preview, .DenoiseKey = If(preview, "", DenoiseKey())}
            Dim target = Path.GetFileName(TargetPath())
            Dim finished = False
            Dim entered = False
            _runProblem = ""
            StatusText = ""
            Using cancel As New CancellationTokenSource()
                _cancel = cancel
                _isRunning = True
                _isFullRun = Not preview
                ProgressPercent = 0
                ProgressText = LocalizationService.T("Panorama wartet auf den laufenden Auftrag")
                RaiseAll()
                Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Zusammenfügen"))
                Try
                    ' Eine Schlange mit HDR und Fokusstapel: jeder Lauf haelt mehrere Gigabyte.
                    Await MergeViewModel._mergeQueue.WaitAsync(cancel.Token)
                    entered = True
                    result.RunFolder = NewRunFolder()
                    Dim workTarget = Path.Combine(result.RunFolder, target)
                    Dim options As New PanoramaRunOptions With {.CropToCovered = _cropToCovered, .ReferencePath = _referencePath}
                    options.Alignment.Projection = _projection
                    Dim loader As Func(Of String, LinearDngImage) = Nothing
                    If preview Then
                        options.Alignment.MaxCanvasPixels = PreviewCanvasPixels
                    Else
                        loader = Await PrepareFullRunAsync(result, options, previous, cancel.Token)
                    End If
                    result.Outcome = Await Task.Run(Function() PanoramaService.Run(result.Paths, options,
                        Sub(stage, done, total) ReportProgress(stage, done, total, cancel), cancel.Token, workTarget, adoptSources:=False, loadImage:=loader,
                        prepared:=prepared, isPreview:=preview))
                    cancel.Token.ThrowIfCancellationRequested()
                    If Not result.Outcome.Success Then
                        _runProblem = FailureText(result.Outcome)
                        Return False
                    End If
                    If Not preview AndAlso DenoiseRequestForRun() IsNot Nothing AndAlso _denoiseFailed Then result.Note = LocalizationService.T("Entrauschen fehlgeschlagen")
                    result.WorkPath = workTarget
                    ' Die kleinen Fassungen der Aufnahmen braucht nur der Lauf; ueber ihr Behalten entscheidet _prepared.
                    result.Outcome.Alignment.Frames = Nothing
                    If preview Then result.Reduction = prepared.ReductionOf(result.Paths(0))
                    ProgressText = LocalizationService.T("Vorschau des Ergebnisses wird gerechnet")
                    ProgressPercent = 100
                    Await Task.Run(Sub() RenderLayers(result))
                    cancel.Token.ThrowIfCancellationRequested()
                    If result.ResultBitmap Is Nothing Then
                        _runProblem = LocalizationService.T("Panorama konnte nicht erstellt werden")
                        Return False
                    End If
                    If previous IsNot Nothing AndAlso IsSameArea(previous, result) Then result.CropRect = previous.CropRect
                    _result = result
                    finished = True
                    ApplyOrder(result)
                    StatusText = If(preview, LocalizationService.T("Vorschau in kleiner Größe. Für die Datei Zusammenfügen."),
                                    If(result.Outcome.IsImageSeries, LocalizationService.T("Ergebnis bereit. Speichern legt es als TIFF neben das erste Bild."),
                                       LocalizationService.T("Ergebnis bereit. Speichern legt es als DNG neben die erste Aufnahme.")))
                    Return True
                Catch ex As OperationCanceledException
                    If generation = _loadGeneration Then StatusText = LocalizationService.T("Panorama abgebrochen")
                    Return False
                Catch ex As Exception When generation <> _loadGeneration
                    ' Der Zwischenordner der verlassenen Reihe ist weg; das geht die neue nichts an.
                    DiagnosticLogService.LogException("Panorama.AbandonedRun", ex)
                    Return False
                Catch ex As Exception
                    DiagnosticLogService.LogException("Panorama.Run", ex)
                    _runProblem = LocalizationService.T("Panorama konnte nicht erstellt werden")
                    Return False
                Finally
                    awake.Dispose()
                    If entered Then MergeViewModel._mergeQueue.Release()
                    If _cancel Is cancel Then _cancel = Nothing
                    _isRunning = False
                    _isFullRun = False
                    ProgressText = ""
                    If generation <> _loadGeneration Then
                        ' Die Reihe ist verlassen; ein Lauf kann ihren Zwischenordner noch einmal angelegt haben.
                        If finished Then _result = Nothing
                        If result.RunFolder.Length > 0 Then MergeViewModel.DeleteFolderQuietly(Path.GetDirectoryName(result.RunFolder))
                    ElseIf finished Then
                        If previous IsNot Nothing Then MergeViewModel.DeleteFolderQuietly(previous.RunFolder)
                    Else
                        MergeViewModel.DeleteFolderQuietly(result.RunFolder)
                        If previous IsNot Nothing Then previous.IsReplaceConfirmed = False
                        If preview AndAlso _runProblem.Length > 0 Then DropResult()
                    End If
                    RaiseAll()
                    ' Nach der Meldung: die Ansicht haelt sie nicht mehr.
                    Dim replaced = If(_result Is result, previous, result)
                    ReleaseLater(replaced?.ResultBitmap)
                    ReleaseLater(replaced?.SeamBitmap)
                    If generation <> _loadGeneration Then
                        ' Die neue Reihe konnte ihre Vorschau nicht beginnen, solange dieser Lauf noch auslief.
                        If Rows.Count > 0 Then SchedulePreview()
                    ElseIf finished Then
                        RefreshShot()
                    End If
                End Try
            End Using
        End Function

        ''' <summary>Meint ein Rahmen in Anteilen auf beiden Ergebnissen dieselben Stellen? Dieselben Aufnahmen und
        ''' dieselbe Projektion, und die Leinwand hat (bis auf das Runden der Vorschau) dieselbe Form.</summary>
        Private Shared Function IsSameArea(first As PanoramaStageResult, second As PanoramaStageResult) As Boolean
            If first.Projection <> second.Projection OrElse Not first.Paths.SequenceEqual(second.Paths) OrElse
               Not first.Outcome.Alignment.Group.SequenceEqual(second.Outcome.Alignment.Group) Then Return False
            Dim a = first.Outcome.ResultWidth / CDbl(first.Outcome.ResultHeight), b = second.Outcome.ResultWidth / CDbl(second.Outcome.ResultHeight)
            Return Math.Abs(a / b - 1.0) < 0.01
        End Function

        Private Function NewRunFolder() As String
            If _workFolder.Length = 0 OrElse Not Directory.Exists(_workFolder) Then
                _workFolder = Path.Combine(Path.GetTempPath(), MergeViewModel.WorkFolderPrefix & Guid.NewGuid().ToString("N"))
            End If
            _runNumber += 1
            Dim folder = Path.Combine(_workFolder, "run-" & _runNumber.ToString(CultureInfo.InvariantCulture))
            Directory.CreateDirectory(folder)
            Return folder
        End Function

        Private Sub ReportProgress(stage As PanoramaRunStage, done As Integer, total As Integer, cancel As CancellationTokenSource)
            Dim text = StageText(stage, done, total)
            Dim percent = StagePercent(stage, done, total)
            Dispatcher.UIThread.Post(
                Sub()
                    If _cancel IsNot cancel Then Return
                    ProgressText = text
                    ProgressPercent = percent
                End Sub)
        End Sub

        Friend Shared Function StageText(stage As PanoramaRunStage, done As Integer, total As Integer) As String
            Select Case stage
                Case PanoramaRunStage.Reading
                    Return String.Format(LocalizationService.T("Panorama: {0} von {1} Aufnahmen gelesen"), done, total)
                Case PanoramaRunStage.Aligning
                    Return LocalizationService.T("Panorama: Helligkeit und Nähte bestimmen")
                Case PanoramaRunStage.Blending
                    Return String.Format(LocalizationService.T("Panorama: mischen, {0} von {1}"), done, total)
                Case Else
                    Return LocalizationService.T("Panorama: schreiben")
            End Select
        End Function

        ''' <summary>Anteil am ganzen Lauf: Lesen und Mischen lesen beide jede Aufnahme und dauern am laengsten.</summary>
        Friend Shared Function StagePercent(stage As PanoramaRunStage, done As Integer, total As Integer) As Double
            Dim share = If(total > 0, Math.Max(0.0, Math.Min(1.0, done / CDbl(total))), 0.0)
            Select Case stage
                Case PanoramaRunStage.Reading : Return 45.0 * share
                Case PanoramaRunStage.Aligning : Return 45.0 + 5.0 * share
                Case PanoramaRunStage.Blending : Return 50.0 + 42.0 * share
                Case Else : Return 92.0 + 6.0 * share
            End Select
        End Function

        ''' <summary>Der Text zu einem Lauf ohne Ergebnis.</summary>
        Friend Shared Function FailureText(outcome As PanoramaOutcome) As String
            Select Case outcome.Failure
                Case PanoramaRunFailure.NotEnoughMemory
                    Return LocalizationService.T("Der freie Arbeitsspeicher reicht für dieses Panorama nicht.")
                Case PanoramaRunFailure.UnsupportedSource
                    Return String.Join(Environment.NewLine, outcome.UnsupportedPaths.Select(
                        Function(p) String.Format(LocalizationService.T("Nicht lesbar: {0}"), Path.GetFileName(p))))
                Case PanoramaRunFailure.MixedKinds
                    Return LocalizationService.T("RAW und fertige Bilder lassen sich nicht zu einem Panorama zusammenfügen. Entweder nur RAW oder nur TIFF, JPEG und PNG wählen.")
                Case PanoramaRunFailure.DifferentCameras
                    Return LocalizationService.T("Die Aufnahmen stammen nicht von derselben Kamera.")
                Case PanoramaRunFailure.ReferenceOmitted
                    Return LocalizationService.T("Die gewählte Bezugsaufnahme überlappt sich zu wenig mit den anderen. Wähle eine andere oder kehre mit einem Klick auf ihren Knopf zur Automatik zurück.")
                Case PanoramaRunFailure.Alignment
                    Select Case outcome.Alignment?.Failure
                        Case PanoramaFailure.NoOverlap
                            Return LocalizationService.T("Die Aufnahmen überlappen sich zu wenig. Benachbarte Aufnahmen sollten etwa ein Drittel gemeinsam haben.")
                        Case PanoramaFailure.DifferentSizes
                            Return LocalizationService.T("Die Aufnahmen haben nicht dieselben Maße.")
                        Case PanoramaFailure.FrameUnreadable
                            Return String.Join(Environment.NewLine, outcome.Alignment.UnreadablePaths.Select(
                                Function(p) String.Format(LocalizationService.T("Nicht lesbar: {0}"), Path.GetFileName(p))))
                        Case PanoramaFailure.NotEnoughMemory
                            Return LocalizationService.T("Der freie Arbeitsspeicher reicht für dieses Panorama nicht.")
                        Case PanoramaFailure.ProjectionNotPossible
                            Return LocalizationService.T("Die Reihe reicht für diese Projektion zu weit.")
                        Case Else
                            Return LocalizationService.T("Die Lage der Aufnahmen ließ sich nicht bestimmen.")
                    End Select
                Case Else
                    Return LocalizationService.T("Panorama konnte nicht erstellt werden")
            End Select
        End Function

        ''' <summary>Entwickelt das Ergebnis ohne Zuschnitt (der Rahmen liegt auf der Buehne) und zeichnet die
        ''' Naehte. Auf einem Hintergrundfaden.</summary>
        Private Shared Sub RenderLayers(result As PanoramaStageResult)
            Dim outcome = result.Outcome
            result.ResultBitmap = MergeViewModel.RenderResultLayers(result.WorkPath, MergeCommonCrop.WithoutCrop(outcome.StartRecipe), Nothing, Nothing, False).Result
            If result.ResultBitmap Is Nothing Then Return
            Dim size = result.ResultBitmap.PixelSize
            Using seams = PanoramaStageLayers.SeamLayer(outcome.Image.SeamMap, outcome.ResultWidth, outcome.ResultHeight, size.Width, size.Height)
                If seams IsNot Nothing Then result.SeamBitmap = ImageProcessor.ToAvaloniaBitmap(seams)
            End Using
        End Sub

        ''' <summary>Ordnet die Liste nach der gefundenen Lage: von links nach rechts, dann die weggelassenen, dann
        ''' die ohne Haken. Die Wahl in der Liste bleibt.</summary>
        Private Sub ApplyOrder(result As PanoramaStageResult)
            Dim alignment = result.Outcome.Alignment
            Dim order = PanoramaStageLayers.LeftToRight(alignment).Concat(alignment.Omitted).Select(Function(i) result.Paths(i)).ToList()
            Dim selected = _selectedRow
            Dim sorted = Rows.OrderBy(Function(r)
                                          Dim place = order.IndexOf(r.Source.Path)
                                          Return If(place < 0, Integer.MaxValue, place)
                                      End Function).ToList()
            For i = 0 To sorted.Count - 1
                Dim row = sorted(i)
                row.IsOmitted = alignment.Omitted.Any(Function(place) result.Paths(place) = row.Source.Path)
                row.Number = i + 1
                Dim current = Rows.IndexOf(row)
                If current <> i Then Rows.Move(current, i)
            Next
            ' Beim Umordnen meldet die Liste ihre Wahl zeitweise ab.
            _selectedRow = selected
            Me.RaisePropertyChanged(NameOf(SelectedRow))
        End Sub

        ' ── Aufnahmen lesen ───────────────────────────────────────────────────

        Private _denoiseFailed As Boolean

        ''' <summary>Bereitet das Entrauschen des vollen Laufs vor (eine Staerke fuer die Reihe, gemessen an der
        ''' Bezugsaufnahme der Vorschau) und gibt zurueck, wie er seine Aufnahmen zum Mischen liest. Entrauscht wird
        ''' nur dort: Lage, Helligkeit und Naht rechnen mit Mitteln ueber Bloecke, sie kommen aus dem Lesen davor
        ''' (<see cref="PanoramaPreparedSeries"/>), und das Modell liefe sonst fuer jede Aufnahme zweimal.</summary>
        Private Async Function PrepareFullRunAsync(result As PanoramaStageResult, options As PanoramaRunOptions, previous As PanoramaStageResult,
                                                   cancellation As CancellationToken) As Task(Of Func(Of String, LinearDngImage))
            _denoiseFailed = False
            Dim strength As Double? = Nothing
            Dim request = DenoiseRequestForRun()
            If request IsNot Nothing Then
                ProgressText = LocalizationService.T("Entrauschen: Stärke an der Bezugsaufnahme messen")
                Dim reference = result.Paths(result.Paths.Count \ 2)
                If result.ReferencePath.Length > 0 Then
                    reference = result.ReferencePath
                ElseIf previous IsNot Nothing AndAlso previous.ReferencePath.Length = 0 Then
                    Dim shown = previous.Paths(previous.Outcome.Image.ReferenceIndex)
                    If result.Paths.Contains(shown) Then reference = shown
                End If
                Dim plan = Await Task.Run(Function() MergeDenoise.PlanFor(reference, request))
                cancellation.ThrowIfCancellationRequested()
                strength = plan.Strength
                If strength.HasValue Then
                    options.DenoiseNote = plan.Method.KeyText & " " & strength.Value.ToString("0", CultureInfo.InvariantCulture)
                ElseIf plan.ModelMissing Then
                    result.Note = EditorViewModel.MissingModelHint
                ElseIf plan.Skipped Then
                    result.Note = LocalizationService.T("Entrauschen ausgelassen: die Bezugsaufnahme ist sauber genug.")
                End If
            End If
            ProgressText = StageText(PanoramaRunStage.Reading, 0, result.Paths.Count)
            Return Function(path)
                       Dim image = If(strength.HasValue AndAlso RawPreviewService.IsCameraRaw(path),
                                      RawDecodeService.DecodeCameraRgb(path, throwWithoutMemory:=True, keepForDenoise:=True), PanoramaFrame.LoadImage(path))
                       If strength.HasValue AndAlso image IsNot Nothing AndAlso
                          MergeDenoise.Apply(path, image, strength.Value, cancellation).Length = 0 Then
                           _denoiseFailed = True
                           ' Der Vermerk gilt nur, wenn jede Aufnahme entrauscht ist; geschrieben wird er nach dem Lesen.
                           options.DenoiseNote = ""
                       End If
                       Return image
                   End Function
        End Function

        ''' <summary>Bricht einen laufenden Auftrag ab; es bleibt keine Datei zurueck.</summary>
        Public Sub CancelRun()
            Try
                _cancel?.Cancel()
            Catch ex As ObjectDisposedException
            End Try
        End Sub

        ' ── Verwerfen ─────────────────────────────────────────────────────────

        ''' <summary>Gibt ein abgeloestes Bild frei, sobald die Aenderung gemeldet und gezeichnet ist. Der
        ''' Speicherbereiniger kennt den nativen Speicher nicht und liesse viele Vorschauen liegen.</summary>
        Private Shared Sub ReleaseLater(bitmap As Bitmap)
            If bitmap Is Nothing Then Return
            Avalonia.Threading.Dispatcher.UIThread.Post(Sub() bitmap.Dispose(), Avalonia.Threading.DispatcherPriority.Background)
        End Sub

        Private Sub DropResult()
            If _result IsNot Nothing Then MergeViewModel.DeleteFolderQuietly(_result.RunFolder)
            ReleaseLater(_result?.ResultBitmap)
            ReleaseLater(_result?.SeamBitmap)
            ReleaseLater(_shotBitmap)
            _result = Nothing
            IsCropToolActive = False
            Interlocked.Increment(_shotGeneration)
            _shotBitmap = Nothing
            For Each row In Rows
                row.IsOmitted = False
            Next
        End Sub

        ''' <summary>Verwirft Lauf, Ergebnis, Zwischenordner und die gehaltenen Aufnahmen.</summary>
        Private Sub DiscardAll()
            Interlocked.Increment(_loadGeneration)
            CancelScheduledPreview()
            CancelRun()
            DropResult()
            _runProblem = ""
            _holdShot = False
            _prepared.Clear()
            _prepared = New PanoramaPreparedSeries()
            MergeViewModel.DeleteFolderQuietly(_workFolder)
            _workFolder = ""
            RaiseAll()
        End Sub

        ''' <summary>Wenn das Fenster zu ist: Lauf abbrechen und Zwischenordner loeschen. Die Rueckfrage stellt
        ''' vorher das Fenster (<see cref="ConfirmLeaveAsync"/>).</summary>
        Public Sub ReleaseWorkFolder()
            CancelScheduledPreview()
            CancelRun()
            _prepared.Clear()
            MergeViewModel.DeleteFolderQuietly(_workFolder)
            _workFolder = ""
        End Sub

        ' ── Speichern ─────────────────────────────────────────────────────────

        Private Async Sub StartSave()
            Try
                Await SaveAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.Save", ex)
                StatusText = LocalizationService.T("Das Ergebnis konnte nicht gespeichert werden.")
            End Try
        End Sub

        ''' <summary>Legt das volle Ergebnis atomar neben die erste Aufnahme, dazu Stichwoerter und Rezept mit dem
        ''' Zuschnitt. Gibt den Pfad zurueck, leer bei Fehler.</summary>
        Public Function SaveAsync() As Task(Of String)
            If Not CanSave Then Return Task.FromResult("")
            _saveTask = SaveResultAsync(_result)
            Return _saveTask
        End Function

        Private Async Function SaveResultAsync(result As PanoramaStageResult) As Task(Of String)
            Dim hadSchedule = CancelScheduledPreview()
            _isSaving = True
            RaiseRunState()
            Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Wird gespeichert…"))
            Try
                Dim target = HdrMergeService.TargetPathFor(_firstSource, PanoramaService.FileSuffix, Path.GetExtension(result.WorkPath))
                Dim width = result.Outcome.ResultWidth, height = result.Outcome.ResultHeight
                Dim crop = CropPixels(width, height)
                Dim used = result.Outcome.Alignment.Group.Select(Function(i) result.Paths(i)).ToList()
                Dim written = Await Task.Run(Function()
                                                 If Not MergeViewModel.CopyResult(result.WorkPath, target) Then Return False
                                                 PanoramaService.AdoptSourceData(target, used, StartRecipeFor(result.Outcome.StartRecipe, target, crop, width, height))
                                                 Return True
                                             End Function)
                If Not written Then
                    StatusText = LocalizationService.T("Das Ergebnis konnte nicht gespeichert werden.")
                    Return ""
                End If
                result.SavedPath = target
                StatusText = String.Format(LocalizationService.T("Panorama gespeichert: {0}"), Path.GetFileName(target))
                _mainVm?.Gallery?.SyncFolderAfterMerge(target, StatusText)
                Return target
            Finally
                awake.Dispose()
                _isSaving = False
                Me.RaisePropertyChanged(NameOf(TargetText))
                RaiseRunState()
                If hadSchedule Then SchedulePreview()
            End Try
        End Function

        ''' <summary>Das Rezept des Laufs mit dem Rahmen, der jetzt gilt. Nothing, wenn danach nur die Startwerte
        ''' uebrig sind: die Datei oeffnet dann wie jede ohne Rezept.</summary>
        Friend Shared Function StartRecipeFor(start As ImageAdjustments, target As String, crop As SkiaSharp.SKRectI?,
                                              width As Integer, height As Integer) As ImageAdjustments
            Dim recipe = MergeCommonCrop.WithoutCrop(start)
            If crop.HasValue Then Return MergeViewModel.StartRecipeWithCrop(recipe, target, crop.Value, width, height)
            If recipe Is Nothing Then Return Nothing
            Dim untouched = If(RawPreviewService.IsCameraRaw(target), ImageAdjustments.ForUneditedRaw(target), New ImageAdjustments())
            If recipe.GeometryOperations IsNot Nothing AndAlso recipe.GeometryOperations.Count = 0 Then recipe.GeometryOperations = untouched.GeometryOperations
            Return If(FpxService.SerializeAdjustments(recipe) = FpxService.SerializeAdjustments(untouched), Nothing, recipe)
        End Function

        Private Async Sub StartOpenInEditor()
            Try
                Await OpenInEditorAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.OpenInEditor", ex)
                StatusText = LocalizationService.T("Aktion fehlgeschlagen")
            End Try
        End Sub

        ''' <summary>Wechselt mit dem Ergebnis in den Editor und legt es vorher ab, falls das noch aussteht. Gibt den
        ''' Pfad zurueck, leer, wenn es hier bleibt.</summary>
        Public Async Function OpenInEditorAsync() As Task(Of String)
            If Not CanOpenInEditor OrElse _isOpeningInEditor Then Return ""
            _isOpeningInEditor = True
            Try
                Dim path = If(CanSave, Await SaveAsync(), CurrentSavedPath())
                If String.IsNullOrEmpty(path) Then Return ""
                Dim firstSource = _firstSource
                If Not Await ConfirmLeaveAsync() Then Return ""
                If _mainVm IsNot Nothing Then Await _mainVm.OpenPanoramaResultInEditorAsync(path, firstSource)
                Return path
            Finally
                _isOpeningInEditor = False
            End Try
        End Function

        ' ── Verlassen ─────────────────────────────────────────────────────────

        Private Async Sub RequestBack()
            If _isOpeningInEditor Then Return
            Try
                If Await ConfirmLeaveAsync() Then _mainVm?.ClosePanorama()
            Catch ex As Exception
                DiagnosticLogService.LogException("Panorama.Back", ex)
            End Try
        End Sub

        ''' <summary>Ginge beim Verlassen etwas verloren? Ein voller Lauf, ein Speichern oder ein ungespeichertes
        ''' volles Ergebnis. Die Vorschau zaehlt nicht: sie entsteht von selbst beim Oeffnen.</summary>
        Public ReadOnly Property NeedsLeaveConfirmation As Boolean
            Get
                Return (_isRunning AndAlso _isFullRun) OrElse _isSaving OrElse HasUnsavedResult
            End Get
        End Property

        ''' <summary>Fragt vor dem Verlassen nach, wenn etwas verloren ginge, und verwirft dann alles. Ein laufendes
        ''' Speichern wird abgewartet. True, wenn verlassen werden darf.</summary>
        Public Async Function ConfirmLeaveAsync() As Task(Of Boolean)
            Dim hadSchedule = CancelScheduledPreview()
            If Not Await AskLeaveAsync() Then
                If hadSchedule Then SchedulePreview()
                Return False
            End If
            DiscardAll()
            Rows.Clear()
            _selectedRow = Nothing
            RaiseAll()
            Return True
        End Function

        Private Async Function AskLeaveAsync() As Task(Of Boolean)
            If _mainVm Is Nothing Then Return True
            If _isSaving Then
                If Not Await _mainVm.ShowConfirmAsync(Title, LocalizationService.T("Das Ergebnis wird noch gespeichert. Danach die Ansicht verlassen?"),
                                                      "OK", "Abbrechen") Then Return False
                ' Scheitert es, ist das Ergebnis weiter ungespeichert, und die Frage unten kommt.
                Await Task.WhenAny(_saveTask)
            End If
            If _isRunning AndAlso _isFullRun Then
                Return Await _mainVm.ShowConfirmAsync(Title, LocalizationService.T("Das Zusammenfügen läuft noch. Abbrechen und die Ansicht verlassen?"),
                                                      "Abbrechen und verlassen", "Weiterrechnen")
            End If
            If HasUnsavedResult Then
                Return Await _mainVm.ShowDeleteConfirmAsync(Title, LocalizationService.T("Das Ergebnis ist noch nicht gespeichert. Verwerfen?"),
                                                            True, "Verwerfen", "Abbrechen")
            End If
            Return True
        End Function

        ''' <summary>Nach einem Sprachwechsel die gerechneten Texte neu melden.</summary>
        Friend Sub RefreshLocalization()
            Me.RaisePropertyChanged(NameOf(Title))
            Me.RaisePropertyChanged(NameOf(ProjectionOptions))
            RaiseAll()
        End Sub

    End Class

End Namespace
