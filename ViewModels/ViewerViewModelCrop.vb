Imports System
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports Avalonia
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Zuschneiden im Betrachter: ein Rahmen ueber dem gezeigten Bild, ohne den Editor zu oeffnen.
    '
    ' DER RAHMEN STEHT IN ANTEILEN DES GEZEIGTEN BILDES (CropShare, 0 bis 1), nach der offenen Drehung
    ' des Betrachters. Gespeichert wird er deshalb als LETZTER Geometrieschritt: ein Schritt "crop"
    ' meint immer das Bild, das die Schritte davor ergeben, also genau das Gezeigte. Vorhandene
    ' Schritte (Drehung, Spiegelung, Perspektive, Verformung) bleiben, wie sie sind; Masken und
    ' Objekte haengen an der Quelle und brauchen keine Umrechnung. Steht dort schon ein Zuschnitt am
    ' Ende, rechnen beide zu EINEM zusammen: so laesst er sich im Editor weiter aufziehen.
    '
    ' WOHIN ES GEHT, sagt dieselbe Regel wie beim Drehen (CanPersistRotation, WritesRecipe): ins Rezept
    ' ohne Frage, in die Bildpunkte einer JPG-, PNG- oder WebP-Datei erst nach einer Rueckfrage.
    '
    ' SOLANGE DER RAHMEN STEHT, wechselt kein Bild darunter weg (RefusesWhileCropping). Wird das Bild
    ' auf anderem Weg ersetzt (Oeffnen, Neuladen, Vergleich, Vollbild, andere Ansicht), endet das
    ' Zuschneiden, ohne etwas zu speichern (EndCrop).
    '
    ' EIN LAUFENDES SPEICHERN WIRD FERTIG. Wer Bild oder Ansicht wechselt, wartet darauf
    ' (WaitForCropSaveAsync); ein EndCrop aus der Ansicht wirkt erst danach.
    Partial Public Class ViewerViewModel

        Private _isCropping As Boolean
        Private _isStartingCrop As Boolean
        Private _isSavingCrop As Boolean
        ''' Laeuft ein Speichern, wird sie an seinem Ende erfuellt; sonst Nothing.
        Private _cropSaveDone As TaskCompletionSource
        ''' Waehrend des Speicherns sollte der Rahmen weg: nachzuholen, falls er dann noch steht.
        Private _endCropAfterSave As Boolean
        ''' Die Datei, von der feststeht, dass ein Zuschnitt an ihr gespeichert werden kann.
        Private _cropSupportedPath As String
        Private _cropShare As New Rect(0, 0, 1, 1)
        ''' Das Seitenverhaeltnis der Leiste: leer fuer frei, "Original" oder etwa "3:2".
        Private _cropAspectPreset As String = ""
        Private _cropPortrait As Boolean
        ''' Die Masse des Ergebnisses ohne Zuschnitt, so herum wie gezeigt. Bei einer RAW sind das die
        ''' der Entwicklung, auch wenn die kleinere Vorschau zu sehen ist.
        Private _cropPixelWidth As Integer
        Private _cropPixelHeight As Integer

        Public Property ToggleCropCommand As ICommand
        Public Property ApplyCropCommand As ICommand
        Public Property CancelCropCommand As ICommand
        Public Property SetCropAspectCommand As ICommand
        Public Property SetCropOrientationCommand As ICommand

        Private Sub SetUpCropCommands()
            ToggleCropCommand = ReactiveCommand.CreateFromTask(Function() ToggleCropAsync())
            ApplyCropCommand = ReactiveCommand.CreateFromTask(Function() ApplyCropAsync())
            CancelCropCommand = ReactiveCommand.Create(Sub() CancelCrop())
            SetCropAspectCommand = ReactiveCommand.Create(Of String)(Sub(preset) SetCropAspect(preset))
            SetCropOrientationCommand = ReactiveCommand.Create(Of String)(
                Sub(orientation) SetCropOrientation(String.Equals(orientation, "Portrait", StringComparison.Ordinal)))
        End Sub

        ' ── Zustand ───────────────────────────────────────────────────────────────

        Public ReadOnly Property IsCropping As Boolean
            Get
                Return _isCropping
            End Get
        End Property

        ''' <summary>Die Leiste und der Rahmen nehmen nichts an, solange gespeichert wird.</summary>
        Public ReadOnly Property IsCropEditable As Boolean
            Get
                Return _isCropping AndAlso Not _isSavingCrop
            End Get
        End Property

        ''' <summary>Wird gerade ein Zuschnitt gespeichert, samt der Rueckfrage davor?</summary>
        Public ReadOnly Property IsSavingCrop As Boolean
            Get
                Return _isSavingCrop
            End Get
        End Property

        ''' <summary>Fertig, sobald kein Zuschnitt mehr gespeichert wird.</summary>
        Public Function WaitForCropSaveAsync() As Task
            Return If(_cropSaveDone?.Task, Task.CompletedTask)
        End Function

        Private Async Sub RunAfterCropSave(action As Action)
            Try
                Await WaitForCropSaveAsync()
                action()
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.RunAfterCropSave", ex)
            End Try
        End Sub

        ''' <summary>Laesst sich das gezeigte Bild hier zuschneiden? Nicht im Vergleich, nicht gespiegelt
        ''' (die Spiegelung ist reine Ansicht) und nicht, wo nichts gespeichert werden kann: Video, SVG,
        ''' Projektbuendel, Arbeitskopien vom Server.</summary>
        Public ReadOnly Property CanCrop As Boolean
            Get
                Return Not _isCompareMode AndAlso _currentImage IsNot Nothing AndAlso CanEdit AndAlso _scaleX = 1.0 AndAlso
                       Not String.IsNullOrEmpty(_currentImagePath) AndAlso
                       String.Equals(_cropSupportedPath, _currentImagePath, PathIdentity.Comparison)
            End Get
        End Property

        ''' <summary>Die Drehknoepfe: der Rahmen liegt auf dem Bild, wie es steht.</summary>
        Public ReadOnly Property CanRotateView As Boolean
            Get
                Return IsSingleImageMode AndAlso Not _isCropping
            End Get
        End Property

        ''' <summary>Der Rahmen in Anteilen des gezeigten Bildes.</summary>
        Public ReadOnly Property CropShare As Rect
            Get
                Return _cropShare
            End Get
        End Property

        Public ReadOnly Property CropPixelWidth As Integer
            Get
                Return _cropPixelWidth
            End Get
        End Property

        Public ReadOnly Property CropPixelHeight As Integer
            Get
                Return _cropPixelHeight
            End Get
        End Property

        ''' <summary>Die Groesse des Ausschnitts in Bildpunkten, fuer die Plakette am Rahmen.</summary>
        Public ReadOnly Property CropSizeText As String
            Get
                Dim edges = CropEdgePixels()
                Return $"{edges.Width} × {edges.Height} px"
            End Get
        End Property

        Public ReadOnly Property CropAspectPreset As String
            Get
                Return _cropAspectPreset
            End Get
        End Property

        Public ReadOnly Property IsCropAspectFree As Boolean
            Get
                Return _cropAspectPreset.Length = 0
            End Get
        End Property

        ''' <summary>Hochformat? Mit eingerastetem Verhaeltnis das gewaehlte, frei das des Rahmens.</summary>
        Public ReadOnly Property IsCropPortrait As Boolean
            Get
                If Not IsCropAspectFree Then Return _cropPortrait
                Dim edges = CropEdgePixels()
                Return edges.Height > edges.Width
            End Get
        End Property

        Public ReadOnly Property IsCropLandscape As Boolean
            Get
                Return Not IsCropPortrait
            End Get
        End Property

        ''' <summary>Das eingerastete Verhaeltnis Breite zu Hoehe, 0 fuer frei.</summary>
        Public ReadOnly Property CropAspectRatio As Double
            Get
                Dim ratio As Double
                Select Case _cropAspectPreset
                    Case "Original"
                        If _cropPixelWidth <= 0 OrElse _cropPixelHeight <= 0 Then Return 0
                        ratio = _cropPixelWidth / CDbl(_cropPixelHeight)
                    Case "1:1" : ratio = 1.0
                    Case "3:2" : ratio = 3.0 / 2.0
                    Case "4:3" : ratio = 4.0 / 3.0
                    Case "16:9" : ratio = 16.0 / 9.0
                    Case Else : Return 0
                End Select
                If ratio > 1.0 AndAlso _cropPortrait Then Return 1.0 / ratio
                If ratio < 1.0 AndAlso Not _cropPortrait Then Return 1.0 / ratio
                Return ratio
            End Get
        End Property

        Private Sub RaiseCropFrameChanged()
            Me.RaisePropertyChanged(NameOf(CropShare))
            Me.RaisePropertyChanged(NameOf(CropSizeText))
            Me.RaisePropertyChanged(NameOf(IsCropPortrait))
            Me.RaisePropertyChanged(NameOf(IsCropLandscape))
        End Sub

        Private Sub RaiseCropAspectChanged()
            Me.RaisePropertyChanged(NameOf(CropAspectPreset))
            Me.RaisePropertyChanged(NameOf(IsCropAspectFree))
            Me.RaisePropertyChanged(NameOf(IsCropPortrait))
            Me.RaisePropertyChanged(NameOf(IsCropLandscape))
        End Sub

        Private Sub RaiseCropModeChanged()
            Me.RaisePropertyChanged(NameOf(IsCropping))
            Me.RaisePropertyChanged(NameOf(IsCropEditable))
            Me.RaisePropertyChanged(NameOf(CanRotateView))
            Me.RaisePropertyChanged(NameOf(ShowsMotionPlayOverlay))
        End Sub

        ''' <summary>Fragt im Hintergrund, ob ein Zuschnitt am gerade geladenen Bild gespeichert werden
        ''' koennte: die Regel liest Begleitdatei und Dateianfang.</summary>
        Private Async Sub RefreshCropSupport(path As String, token As Integer)
            Dim supported = False
            Try
                supported = Await Task.Run(Function() CanPersistRotation(path))
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.CropSupport", ex)
            End Try
            If token <> System.Threading.Volatile.Read(_bitmapLoadToken) Then Return
            _cropSupportedPath = If(supported, path, Nothing)
            Me.RaisePropertyChanged(NameOf(CanCrop))
        End Sub

        ''' <summary>Steht ein Zuschneiderahmen, wechselt das Bild nicht; der Grund steht in der
        ''' Fusszeile.</summary>
        Private Function RefusesWhileCropping() As Boolean
            If Not _isCropping Then Return False
            HintFinishCropFirst()
            Return True
        End Function

        Public Sub HintFinishCropFirst()
            StatusInfo = LocalizationService.T("Zuerst den Zuschnitt übernehmen oder abbrechen")
        End Sub

        ' ── Beginnen und Beenden ──────────────────────────────────────────────────

        Private Async Function ToggleCropAsync() As Task
            If _isCropping Then
                CancelCrop()
            Else
                Await BeginCropAsync()
            End If
        End Function

        ''' <summary>Was vor dem Rahmen zu klaeren ist: die Masse des Ergebnisses und ob das Gezeigte
        ''' ueberhaupt das Ergebnis der Geometrie ist.</summary>
        Private Structure CropFacts
            Public NeedsEditor As Boolean
            Public Width As Integer
            Public Height As Integer
        End Structure

        ''' <summary>Nur bei der eingebetteten Vorschau einer RAW kann das Gezeigte von dem abweichen, was
        ''' das Rezept ergibt. Dann laege der Rahmen spaeter woanders, und zugeschnitten wird im Editor:
        ''' bei Begradigung, Perspektive, Verformung oder Leinwand im Rezept, bei einer Spiegelung, die
        ''' die Vorschau nicht zeigt, und wenn die Kamera ihre Vorschau anders beschnitten hat. Ob die
        ''' Vorschau den Zuschnitt des Rezepts traegt, sagt der Lader (<paramref name="applied"/>), nicht
        ''' ihr Seitenverhaeltnis.</summary>
        Private Shared Function ReadCropFacts(path As String, recipeKey As String, developed As Boolean,
                                              shownWidth As Integer, shownHeight As Integer,
                                              applied As ImageAdjustments) As CropFacts
            Dim facts As New CropFacts With {.Width = shownWidth, .Height = shownHeight}
            If Not RawPreviewService.IsSupportedRaw(path) Then Return facts
            Dim recipe = If(RawSidecarService.Exists(path), RawSidecarService.TryRead(recipeKey), Nothing)
            If Not developed AndAlso applied IsNot Nothing Then
                Dim cropped = ImageProcessor.ComputeGeometryOutputSize(CInt(applied.SourceWidthPixels), CInt(applied.SourceHeightPixels), applied)
                facts.Width = cropped.Width
                facts.Height = cropped.Height
                Return facts
            End If
            Dim reference = RawPreviewGeometry.ReferenceSize(path, recipe)
            Dim output = ImageProcessor.ComputeGeometryOutputSize(reference.Width, reference.Height, recipe)
            Dim sameShape = RawPreviewGeometry.SameShape(output.Width, output.Height, shownWidth, shownHeight)
            If sameShape Then
                facts.Width = output.Width
                facts.Height = output.Height
            End If
            If Not developed Then
                facts.NeedsEditor = Not sameShape OrElse Not RawPreviewGeometry.IsPlain(recipe) OrElse
                                    RawPreviewGeometry.HasFlip(recipe) OrElse RawPreviewGeometry.HasCrop(recipe)
            End If
            Return facts
        End Function

        ''' <summary>Beginnt das Zuschneiden: mit dem ganzen Bild oder mit dem aufgezogenen Rechteck
        ''' <paramref name="share"/> in Anteilen des gezeigten Bildes. Laesst sich das Bild nur im Editor
        ''' richtig zuschneiden, oeffnet es sich dort mit diesem Rechteck. False, wenn nichts davon
        ''' geschah.</summary>
        Public Async Function BeginCropAsync(Optional share As Rect? = Nothing) As Task(Of Boolean)
            If _isCropping OrElse _isStartingCrop OrElse Not CanCrop OrElse IsFullscreenMode OrElse _isMotionPlaying Then Return False
            _isStartingCrop = True
            Try
                Dim token = System.Threading.Volatile.Read(_bitmapLoadToken)
                Dim path = _currentImagePath
                Dim recipeKey = ItemPathFor(path)
                Dim developed = IsRawDeveloped
                Dim shown = _currentImage.PixelSize
                Dim applied = RawPreviewGeometry.AppliedTo(_currentImage)
                Dim angle = NormalizeRotationAngle(_rotationAngle)
                Dim facts = Await Task.Run(Function() ReadCropFacts(path, recipeKey, developed, shown.Width, shown.Height, applied))
                ' Waehrend der Frage gewechselt, gedreht oder den Betrachter anders gestellt.
                If token <> System.Threading.Volatile.Read(_bitmapLoadToken) OrElse Not CanCrop OrElse IsFullscreenMode OrElse
                   _isMotionPlaying OrElse NormalizeRotationAngle(_rotationAngle) <> angle Then Return False

                If facts.NeedsEditor Then
                    ' Mit offener Drehung fragt der Wechsel erst nach ihr; ob das Rechteck danach noch
                    ' passt, haengt an der Antwort. Dann ohne Vorschlag.
                    Dim proposal = If(angle = 0 AndAlso share.HasValue, share.Value, New Rect(0, 0, 1, 1))
                    OpenCropInEditor(proposal.Left * 100.0, proposal.Top * 100.0,
                                     (1.0 - proposal.Right) * 100.0, (1.0 - proposal.Bottom) * 100.0)
                    Return True
                End If

                CancelFaceMarking()
                Dim quarterTurned = angle = 90 OrElse angle = 270
                _cropPixelWidth = If(quarterTurned, facts.Height, facts.Width)
                _cropPixelHeight = If(quarterTurned, facts.Width, facts.Height)
                _cropAspectPreset = ""
                _cropPortrait = _cropPixelHeight > _cropPixelWidth
                _cropShare = New Rect(0, 0, 1, 1)
                _isCropping = True
                If share.HasValue Then SetCropShare(share.Value)
                RaiseCropAspectChanged()
                RaiseCropFrameChanged()
                RaiseCropModeChanged()
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.BeginCrop", ex)
                Return False
            Finally
                _isStartingCrop = False
            End Try
        End Function

        ''' <summary>Verwirft den Rahmen (ESC, Abbrechen). Nicht mitten im Speichern.</summary>
        Public Sub CancelCrop()
            If _isSavingCrop Then Return
            EndCrop()
        End Sub

        ''' <summary>Beendet das Zuschneiden, ohne etwas zu speichern. Waehrend eines Speicherns erst
        ''' danach, ausser das Bild darunter wird ersetzt.</summary>
        Public Sub EndCrop(Optional imageReplaced As Boolean = False)
            If Not _isCropping Then Return
            If _isSavingCrop AndAlso Not imageReplaced Then
                _endCropAfterSave = True
                Return
            End If
            _isCropping = False
            RaiseCropModeChanged()
            UpdateStatus()
        End Sub

        ' ── Rahmen ────────────────────────────────────────────────────────────────

        ''' <summary>Setzt den Rahmen, auf das Bild begrenzt und mindestens einen Bildpunkt gross.</summary>
        Public Sub SetCropShare(share As Rect)
            If Not IsCropEditable Then Return
            Dim smallestWidth = 1.0 / Math.Max(1, _cropPixelWidth)
            Dim smallestHeight = 1.0 / Math.Max(1, _cropPixelHeight)
            Dim left = Math.Clamp(share.Left, 0.0, 1.0 - smallestWidth)
            Dim top = Math.Clamp(share.Top, 0.0, 1.0 - smallestHeight)
            Dim right = Math.Clamp(share.Right, left + smallestWidth, 1.0)
            Dim bottom = Math.Clamp(share.Bottom, top + smallestHeight, 1.0)
            _cropShare = New Rect(left, top, right - left, bottom - top)
            RaiseCropFrameChanged()
        End Sub

        ''' <summary>Rastet ein Seitenverhaeltnis ein und setzt den groessten passenden Rahmen in die
        ''' Mitte, wie die Vorgaben des Editors. "Frei" loest nur die Sperre.</summary>
        Private Sub SetCropAspect(preset As String)
            If Not IsCropEditable Then Return
            Dim name = If(preset, "").Trim()
            If name = "Frei" Then name = ""
            If name.Length > 0 AndAlso IsCropAspectFree Then _cropPortrait = _cropPixelHeight > _cropPixelWidth
            ' Original meint das Bild, wie es steht, auch wenn vorher Hoch oder Quer gewaehlt war.
            If name = "Original" Then _cropPortrait = _cropPixelHeight > _cropPixelWidth
            _cropAspectPreset = name
            RaiseCropAspectChanged()
            If name.Length > 0 Then PlaceLargestCrop(CropAspectRatio)
        End Sub

        Private Sub SetCropOrientation(portrait As Boolean)
            If Not IsCropEditable OrElse portrait = IsCropPortrait Then Return
            If IsCropAspectFree Then
                ' Frei: Breite und Hoehe des Rahmens tauschen, um seine Mitte und so gross, wie er passt.
                Dim edges = CropEdgePixels()
                Dim scale = Math.Min(1.0, Math.Min(_cropPixelWidth / CDbl(edges.Height), _cropPixelHeight / CDbl(edges.Width)))
                Dim width = edges.Height * scale / _cropPixelWidth
                Dim height = edges.Width * scale / _cropPixelHeight
                Dim left = Math.Clamp(_cropShare.Center.X - width / 2.0, 0.0, Math.Max(0.0, 1.0 - width))
                Dim top = Math.Clamp(_cropShare.Center.Y - height / 2.0, 0.0, Math.Max(0.0, 1.0 - height))
                SetCropShare(New Rect(left, top, width, height))
                Return
            End If
            _cropPortrait = portrait
            RaiseCropAspectChanged()
            PlaceLargestCrop(CropAspectRatio)
        End Sub

        Private Sub PlaceLargestCrop(ratio As Double)
            If ratio <= 0 OrElse _cropPixelWidth <= 0 OrElse _cropPixelHeight <= 0 Then Return
            Dim width = CDbl(_cropPixelWidth), height = CDbl(_cropPixelHeight)
            If width / height > ratio Then width = height * ratio Else height = width / ratio
            Dim shareWidth = width / _cropPixelWidth, shareHeight = height / _cropPixelHeight
            SetCropShare(New Rect((1.0 - shareWidth) / 2.0, (1.0 - shareHeight) / 2.0, shareWidth, shareHeight))
        End Sub

        ''' <summary>Der Rahmen in ganzen Bildpunkten des Ergebnisses. Gerundet werden Ecke und Groesse,
        ''' nicht die vier Kanten: ein Quadrat bleibt so eines.</summary>
        Private Function CropEdgePixels() As (Left As Integer, Top As Integer, Width As Integer, Height As Integer)
            Dim fullWidth = Math.Max(1, _cropPixelWidth), fullHeight = Math.Max(1, _cropPixelHeight)
            Dim width = Math.Clamp(CInt(Math.Round(_cropShare.Width * fullWidth)), 1, fullWidth)
            Dim height = Math.Clamp(CInt(Math.Round(_cropShare.Height * fullHeight)), 1, fullHeight)
            Dim left = Math.Clamp(CInt(Math.Round(_cropShare.Left * fullWidth)), 0, fullWidth - width)
            Dim top = Math.Clamp(CInt(Math.Round(_cropShare.Top * fullHeight)), 0, fullHeight - height)
            Return (left, top, width, height)
        End Function

        ' ── Speichern ─────────────────────────────────────────────────────────────

        ''' <summary>Uebernimmt den Rahmen (ENTER). Umfasst er das ganze Bild, gibt es nichts zu
        ''' speichern. Nach einem Abbruch in der Rueckfrage und nach einem Fehler steht er noch.</summary>
        Public Async Function ApplyCropAsync() As Task
            If Not IsCropEditable Then Return
            Dim edges = CropEdgePixels()
            If edges.Width >= _cropPixelWidth AndAlso edges.Height >= _cropPixelHeight Then
                EndCrop()
                Return
            End If
            Dim frame As New Rect(edges.Left / CDbl(_cropPixelWidth), edges.Top / CDbl(_cropPixelHeight),
                                  edges.Width / CDbl(_cropPixelWidth), edges.Height / CDbl(_cropPixelHeight))
            Dim path = _currentImagePath
            Dim entry = ItemPathFor(path)
            Dim angle = CInt(NormalizeRotationAngle(_rotationAngle))
            ' Der Rahmen gilt der Fassung, die zu sehen ist (NoteShownFileStamp).
            Dim shownStamp As (WriteUtc As DateTime, Length As Long)? = Nothing
            If PathIdentity.AreSame(path, _shownStampPath) AndAlso _shownStampLength >= 0 Then shownStamp = (_shownStampWriteUtc, _shownStampLength)
            _isSavingCrop = True
            _endCropAfterSave = False
            Dim saveDone As New TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
            _cropSaveDone = saveDone
            Me.RaisePropertyChanged(NameOf(IsCropEditable))
            Try
                Dim target = CropSaveTarget.Original
                If Not Await Task.Run(Function() RawSidecarService.WritesRecipe(path) OrElse ImageProcessor.OriginalCarriesVideo(path)) Then
                    target = Await _mainVm.AskCropSaveTargetAsync(IO.Path.GetFileName(path))
                End If
                If target = CropSaveTarget.Cancelled OrElse Not _isCropping OrElse
                   Not String.Equals(path, _currentImagePath, PathIdentity.Comparison) OrElse
                   Not String.Equals(entry, ItemPathFor(path), PathIdentity.Comparison) Then Return

                ' Eine noch nicht gespeicherte Drehung gehoert zum Gezeigten: sie kommt im selben
                ' Schreibvorgang vor den Zuschnitt.
                Dim appendSteps = Sub(adj As ImageAdjustments)
                                      AppendRotationStep(adj, angle)
                                      AppendCropStep(adj, frame)
                                  End Sub
                If target = CropSaveTarget.Copy Then
                    Dim copyPath = Await SaveCroppedCopyAsync(path, entry, appendSteps)
                    If copyPath Is Nothing Then Return
                    If Not String.Equals(path, _currentImagePath, PathIdentity.Comparison) Then Return
                    EndCrop(imageReplaced:=True)
                    StatusInfo = String.Format(LocalizationService.T("Zuschnitt als Kopie gespeichert: {0}"), IO.Path.GetFileName(copyPath))
                    Return
                End If
                If Not Await SaveGeometryAsync(appendSteps, LocalizationService.T("Zuschnitt speichern"),
                                               LocalizationService.T("Zuschnitt konnte nicht gespeichert werden"),
                                               shownStamp) Then Return
                ' Beim Rezept ist die Kachel schon neu angefordert, bei der Datei noch nicht.
                _mainVm?.ReloadThumbnailsForFile(path)
                If String.Equals(path, _currentImagePath, PathIdentity.Comparison) Then LoadInfoPanelData(path)
            Catch ex As Exception
                DiagnosticLogService.LogException("Viewer.ApplyCrop", ex)
                StatusInfo = LocalizationService.T("Zuschnitt konnte nicht gespeichert werden")
            Finally
                _isSavingCrop = False
                _cropSaveDone = Nothing
                If _endCropAfterSave Then EndCrop()
                _endCropAfterSave = False
                Me.RaisePropertyChanged(NameOf(IsCropEditable))
                saveDone.TrySetResult()
            End Try
        End Function

        ''' <summary>Haengt den Zuschnitt als letzten Schritt an. Ist der letzte schon einer, rechnen beide
        ''' zusammen; <paramref name="frame"/> meint das Bild, das der vorhandene uebrig laesst.</summary>
        Private Shared Sub AppendCropStep(adj As ImageAdjustments, frame As Rect)
            If adj Is Nothing Then Return
            If adj.GeometryOperations Is Nothing Then adj.GeometryOperations = New List(Of GeometryOperation)()
            Dim last = adj.GeometryOperations.LastOrDefault()
            If last?.Adjustments Is Nothing OrElse Not String.Equals(last.Kind, "crop", StringComparison.OrdinalIgnoreCase) Then
                last = New GeometryOperation With {.Kind = "crop", .Adjustments = New ImageAdjustments()}
                adj.GeometryOperations.Add(last)
            End If
            Dim crop = last.Adjustments
            Dim left = CDbl(crop.CropLeftPercent), top = CDbl(crop.CropTopPercent)
            Dim width = 100.0 - left - crop.CropRightPercent, height = 100.0 - top - crop.CropBottomPercent
            crop.CropLeftPercent = CSng(left + width * frame.Left)
            crop.CropTopPercent = CSng(top + height * frame.Top)
            crop.CropRightPercent = CSng(crop.CropRightPercent + width * (1.0 - frame.Right))
            crop.CropBottomPercent = CSng(crop.CropBottomPercent + height * (1.0 - frame.Bottom))
        End Sub

        ''' <summary>Schreibt das Bild mit den Schritten als neue Datei neben das Original, unter dem Namen
        ''' einer Kopie (CopyFileNames). Geschrieben wird unter einem versteckten Namen und dann
        ''' umbenannt, ohne je eine vorhandene Datei zu ersetzen. Bewertung, Favorit, Etikett,
        ''' Stichwoerter und die uebrigen Angaben gehen mit wie bei Speichern unter; welche, sagt die
        ''' letzte Stellung der Schalter dort (LastTakeOver). Nothing, wenn es nicht gelang; der Grund
        ''' ist dann gemeldet.</summary>
        ''' <param name="catalogSource">Der Katalogeintrag, von dem die Angaben kommen.</param>
        Private Async Function SaveCroppedCopyAsync(source As String, catalogSource As String,
                                                    appendSteps As Action(Of ImageAdjustments)) As Task(Of String)
            Dim settings = AppSettingsService.Load()
            Dim preserveMetadata = If(_mainVm?.Settings IsNot Nothing, _mainVm.Settings.PreserveMetadataOnSave, settings.PreserveMetadataOnSave)
            Dim parts = ImageProcessor.SavedMetadataParts.None
            If settings.LastTakeOverRating Then parts = parts Or ImageProcessor.SavedMetadataParts.Rating
            If settings.LastTakeOverColorLabel Then parts = parts Or ImageProcessor.SavedMetadataParts.ColorLabel
            If settings.LastTakeOverKeywords Then parts = parts Or ImageProcessor.SavedMetadataParts.Keywords
            If settings.LastTakeOverDescription Then parts = parts Or ImageProcessor.SavedMetadataParts.Description
            If settings.LastTakeOverCopyright Then parts = parts Or ImageProcessor.SavedMetadataParts.Copyright
            If settings.LastTakeOverPlace Then parts = parts Or ImageProcessor.SavedMetadataParts.Place
            Dim errorMessage As String = Nothing
            Try
                Dim written = Await Task.Run(
                    Function() As String
                        Dim temp = IO.Path.Combine(IO.Path.GetDirectoryName(source),
                                                   $".{ImageProcessor.WithoutHiddenPrefix(IO.Path.GetFileNameWithoutExtension(source))}.ferrumpix-crop-{Guid.NewGuid():N}{IO.Path.GetExtension(source)}")
                        Try
                            Dim adj As New ImageAdjustments()
                            appendSteps(adj)
                            If Not ImageProcessor.SaveImage(source, temp, adj, 95, preserveMetadata,
                                                            missingSource:=ImageProcessor.MissingSourceMetadata.Fail,
                                                            metadataParts:=parts) Then Return Nothing
                            If Not File.Exists(temp) Then Return Nothing
                            While True
                                Dim target = CopyFileNames.UniqueCopyPath(source)
                                Try
                                    KeywordFileWriter.MoveWithRecord(temp, target, Sub() File.Move(temp, target))
                                    LibraryService.Instance.CopyEntryMeta(catalogSource, target,
                                                                          settings.LastTakeOverRating, settings.LastTakeOverFavorite,
                                                                          settings.LastTakeOverColorLabel, settings.LastTakeOverKeywords)
                                    Return target
                                Catch ex As IOException When File.Exists(target) AndAlso File.Exists(temp)
                                    ' Den Namen hat gerade jemand anderes vergeben: der naechste freie.
                                End Try
                            End While
                            Return Nothing
                        Finally
                            Try
                                If File.Exists(temp) Then File.Delete(temp)
                            Catch
                            End Try
                        End Try
                    End Function)
                If written IsNot Nothing Then Return written
            Catch ex As Exception
                errorMessage = ex.Message
            End Try
            Await _mainVm.ShowMessageAsync(LocalizationService.T("Zuschnitt speichern"),
                                           If(errorMessage, LocalizationService.T("Zuschnitt konnte nicht gespeichert werden")))
            Return Nothing
        End Function

    End Class

End Namespace
