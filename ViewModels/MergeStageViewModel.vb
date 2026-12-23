Imports System
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Was die Ansichten zum Zusammenfuegen gemeinsam haben, HDR und Fokusstapel (MergeViewModel)
    ''' wie Panorama (PanoramaViewModel): die Breite und Beschriftung der Werkzeugleiste, Zoom und
    ''' Verschieben der Buehne in Anteilen des Bildes und die Wahl des Entrauschens. Lauf, Ergebnis und
    ''' Speichern gehoeren der einzelnen Ansicht.</summary>
    Public MustInherit Class MergeStageViewModel
        Inherits ViewModelBase
        Implements IDenoiseFormHost

        Protected ReadOnly _mainVm As MainWindowViewModel

        Protected Sub New(mainVm As MainWindowViewModel)
            _mainVm = mainVm
        End Sub

        ' ── Entrauschen mit Modell (Plan ZUSAMMENFUEGEN.md, Entscheidung 7 vor V5) ───
        ' Ab Werk Automatisch. Das Formular ist das der Stapeldialoge (Views/DenoiseFormView, gleiche
        ' Eigenschaften DialogBatchDenoise*), der Schalter "Entrauschen" oben im Panel schaltet zwischen
        ' aus und der zuletzt gewaehlten Art. Nur RAW, nur im vollen Lauf (MergeDenoise).

        Protected _denoiseMode As String = MainWindowViewModel.BatchDenoiseAuto
        Protected _denoiseOnMode As String = MainWindowViewModel.BatchDenoiseAuto
        Protected _denoiseStrength As Integer = CInt(Math.Round(EditorViewModel.ClampDenoiseStrength(AppSettingsService.Load().BatchDenoiseStrength)))
        Protected Const DefaultDenoiseGrain As Integer = 50
        Protected _denoiseGrain As Integer = DefaultDenoiseGrain

        Public Sub SetDialogBatchDenoiseMode(mode As String) Implements IDenoiseFormHost.SetDialogBatchDenoiseMode
            Dim parsed = If(mode = MainWindowViewModel.BatchDenoiseOff OrElse mode = MainWindowViewModel.BatchDenoiseFixed, mode, MainWindowViewModel.BatchDenoiseAuto)
            If parsed = _denoiseMode Then Return
            _denoiseMode = parsed
            If parsed <> MainWindowViewModel.BatchDenoiseOff Then _denoiseOnMode = parsed
            OnDenoiseChanged()
        End Sub

        ''' <summary>Der Schalter oben im Panel: an heisst Automatisch (oder die zuletzt gewaehlte feste Staerke).</summary>
        Public Property IsDenoiseEnabled As Boolean
            Get
                Return _denoiseMode <> MainWindowViewModel.BatchDenoiseOff
            End Get
            Set(value As Boolean)
                SetDialogBatchDenoiseMode(If(value, _denoiseOnMode, MainWindowViewModel.BatchDenoiseOff))
            End Set
        End Property

        ''' <summary>Entrauschen gibt es nur fuer RAW-Reihen; aus TIFF, JPEG und PNG ist es verborgen.</summary>
        Public MustOverride ReadOnly Property IsDenoiseApplicable As Boolean

        ''' <summary>Das Formular unter dem Schalter: Art und Mass, nur bei eingeschaltetem Entrauschen.</summary>
        Public ReadOnly Property IsDenoiseFormVisible As Boolean
            Get
                Return IsDenoiseApplicable AndAlso IsDenoiseEnabled
            End Get
        End Property

        ''' <summary>Entrauschen ist an, aber das Modell fehlt: der Grund steht gleich unter dem Schalter.</summary>
        Public ReadOnly Property IsDenoiseMissingHintVisible As Boolean
            Get
                Return IsDenoiseFormVisible AndAlso Not IsDialogBatchDenoiseAvailable
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseAvailable As Boolean
            Get
                Return AiModelService.RuntimeAvailable AndAlso IsDenoiseApplicable
            End Get
        End Property

        Public ReadOnly Property DialogBatchDenoiseMissingHint As String
            Get
                Return EditorViewModel.MissingModelHint
            End Get
        End Property

        ''' <summary>Kein Knopf "Aus" im Formular: das tut der Schalter darueber.</summary>
        Public ReadOnly Property IsDialogBatchDenoiseOffVisible As Boolean
            Get
                Return False
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseOff As Boolean
            Get
                Return _denoiseMode = MainWindowViewModel.BatchDenoiseOff
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseFixed As Boolean
            Get
                Return _denoiseMode = MainWindowViewModel.BatchDenoiseFixed
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseAuto As Boolean
            Get
                Return _denoiseMode = MainWindowViewModel.BatchDenoiseAuto
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseModelVisible As Boolean
            Get
                Return _denoiseMode <> MainWindowViewModel.BatchDenoiseOff AndAlso IsDialogBatchDenoiseAvailable
            End Get
        End Property

        Public ReadOnly Property DialogBatchDenoiseStrengthDefault As Double
            Get
                Return Math.Round(EditorViewModel.ClampDenoiseStrength(AppSettingsService.Load().BatchDenoiseStrength))
            End Get
        End Property

        Public Property DialogBatchDenoiseStrength As Integer
            Get
                Return _denoiseStrength
            End Get
            Set(value As Integer)
                Dim v = Math.Max(0, Math.Min(100, value))
                If v = _denoiseStrength Then Return
                _denoiseStrength = v
                Me.RaisePropertyChanged(NameOf(DialogBatchDenoiseStrength))
                If IsDialogBatchDenoiseFixed Then OnDenoiseAmountChanged()
            End Set
        End Property

        Public Property DialogBatchDenoiseGrain As Integer
            Get
                Return _denoiseGrain
            End Get
            Set(value As Integer)
                Dim v = Math.Max(0, Math.Min(100, value))
                If v = _denoiseGrain Then Return
                _denoiseGrain = v
                Me.RaisePropertyChanged(NameOf(DialogBatchDenoiseGrain))
                If IsDialogBatchDenoiseAuto Then OnDenoiseAmountChanged()
            End Set
        End Property

        ''' <summary>Die Teile des Formulars, die nur die Stapeldialoge betreffen, bleiben hier verborgen.</summary>
        Public ReadOnly Property IsDialogFilterNoneHintVisible As Boolean
            Get
                Return False
            End Get
        End Property

        Public ReadOnly Property IsDialogBatchDenoiseNoteVisible As Boolean
            Get
                Return False
            End Get
        End Property

        Public Property DialogBatchDenoiseNoteInRecipe As Boolean

        ''' <summary>Der Auftrag fuer einen vollen Lauf, Nothing bei aus oder ohne RAW.</summary>
        Friend Function DenoiseRequestForRun() As DenoiseModelService.DenoiseRequest
            If Not IsDialogBatchDenoiseAvailable Then Return Nothing
            Return DenoiseRequestFromSettings()
        End Function

        ''' <summary>Der Auftrag nach der Einstellung allein, ohne zu fragen, ob die geladenen Aufnahmen
        ''' RAWs sind; Nothing bei aus. Fuer mehrere Reihen, die selbst wissen, was sie sind.</summary>
        Friend Function DenoiseRequestFromSettings() As DenoiseModelService.DenoiseRequest
            If _denoiseMode = MainWindowViewModel.BatchDenoiseOff Then Return Nothing
            Return New DenoiseModelService.DenoiseRequest With {
                .Automatic = _denoiseMode = MainWindowViewModel.BatchDenoiseAuto,
                .Strength = _denoiseStrength, .Grain = _denoiseGrain}
        End Function

        ''' <summary>Art oder Schalter des Entrauschens haben sich geaendert.</summary>
        Protected Overridable Sub OnDenoiseChanged()
            Me.RaisePropertyChanged(NameOf(IsDenoiseEnabled))
            Me.RaisePropertyChanged(NameOf(IsDenoiseFormVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchDenoiseOff))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchDenoiseFixed))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchDenoiseAuto))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchDenoiseModelVisible))
            Me.RaisePropertyChanged(NameOf(IsDenoiseMissingHintVisible))
        End Sub

        ''' <summary>Staerke oder Korn der gewaehlten Art haben sich geaendert.</summary>
        Protected MustOverride Sub OnDenoiseAmountChanged()

        ''' <summary>Eine andere Reihe ist geladen: ob es Entrauschen gibt, kann sich geaendert haben.</summary>
        Protected Overridable Sub RaiseDenoiseApplicability()
            Me.RaisePropertyChanged(NameOf(IsDenoiseApplicable))
            Me.RaisePropertyChanged(NameOf(IsDenoiseFormVisible))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchDenoiseAvailable))
            Me.RaisePropertyChanged(NameOf(IsDialogBatchDenoiseModelVisible))
            Me.RaisePropertyChanged(NameOf(IsDenoiseMissingHintVisible))
        End Sub

        ''' <summary>Art und Mass zurueck auf die Werte ab Werk, fuer eine neue Reihe.</summary>
        Protected Sub ResetDenoise()
            SetDialogBatchDenoiseMode(MainWindowViewModel.BatchDenoiseAuto)
            _denoiseOnMode = MainWindowViewModel.BatchDenoiseAuto
            DialogBatchDenoiseStrength = CInt(DialogBatchDenoiseStrengthDefault)
            DialogBatchDenoiseGrain = DefaultDenoiseGrain
        End Sub

        ' ── Werkzeugleiste ────────────────────────────────────────────────────

        Private _toolSidebarHovered As Boolean

        ''' <summary>Der Modus der Werkzeugleiste aus den Einstellungen des Editors (Automatisch, Nur
        ''' Symbole, Mit Text).</summary>
        Private ReadOnly Property ToolSelectorMode As String
            Get
                Return If(_mainVm?.Settings?.EditorToolSelectorMode, AppSettingsService.ToolSelectorModeExpanded)
            End Get
        End Property

        ''' <summary>Beschriftungen in der Werkzeugleiste nach der Einstellung des Editors: mit Text im
        ''' Modus "Mit Text", nur Symbole im Modus "Nur Symbole", in der Automatik mit Text, solange der
        ''' Zeiger ueber der Leiste steht (wie im Editor, siehe <see cref="SetToolSidebarHovered"/>).</summary>
        Public ReadOnly Property AreToolLabelsVisible As Boolean
            Get
                Select Case ToolSelectorMode
                    Case AppSettingsService.ToolSelectorModeCompact : Return False
                    Case AppSettingsService.ToolSelectorModeExpanded : Return True
                    Case Else : Return _toolSidebarHovered
                End Select
            End Get
        End Property

        Private Shared ReadOnly Property ExpandedToolWidth As Double
            Get
                Return 190.0 + Math.Max(0, FontScaleService.CurrentOffset) * 10.0
            End Get
        End Property

        Private Const CompactToolWidth As Double = 54.0

        ''' <summary>Dieselben Breiten wie die Werkzeugleiste des Editors.</summary>
        Public ReadOnly Property ToolSidebarWidth As Double
            Get
                Return If(AreToolLabelsVisible, ExpandedToolWidth, CompactToolWidth)
            End Get
        End Property

        ''' <summary>Was die Leiste der Buehne dauernd wegnimmt: in der Automatik nur die schmale
        ''' Breite, die aufgeklappte Leiste liegt dann UEBER der Buehne, und das Bild springt nicht.</summary>
        Public ReadOnly Property ToolSidebarReservedWidth As Double
            Get
                Return If(String.Equals(ToolSelectorMode, AppSettingsService.ToolSelectorModeExpanded, StringComparison.Ordinal),
                          ExpandedToolWidth, CompactToolWidth)
            End Get
        End Property

        ''' <summary>Der Zeiger steht ueber der Werkzeugleiste (die Ansicht ruft das nach 200 ms
        ''' Verweilen bzw. Verlassen, wie der Editor). Wirkt nur in der Automatik.</summary>
        Public Sub SetToolSidebarHovered(value As Boolean)
            If _toolSidebarHovered = value Then Return
            _toolSidebarHovered = value
            Me.RaisePropertyChanged(NameOf(AreToolLabelsVisible))
            Me.RaisePropertyChanged(NameOf(AreToolbarLabelsVisible))
            Me.RaisePropertyChanged(NameOf(ToolSidebarWidth))
        End Sub

        ' ── Zoom und Verschieben ──────────────────────────────────────────────

        Private _zoomFactor As Double = 1.0
        Private _viewCenterX As Double = 0.5
        Private _viewCenterY As Double = 0.5

        ''' <summary>Hoechste Vergroesserung gegenueber dem Einpassen.</summary>
        Public Const MaxZoom As Double = 32.0

        ''' <summary>Kleinste Vergroesserung gegenueber dem Einpassen (die Zoom-Gruppe darf wie im Editor
        ''' unter das Einpassen gehen).</summary>
        Public Const MinZoom As Double = 0.1

        Private _actualZoomFactor As Double = 1.0

        ''' <summary>Die Vergroesserung, bei der ein Punkt der Vorschau ein Punkt des Bildschirms ist
        ''' (100 %); setzt die Ansicht, die die Groessen kennt.</summary>
        Public Property ActualZoomFactor As Double
            Get
                Return _actualZoomFactor
            End Get
            Set(value As Double)
                If Not (value > 0) OrElse Math.Abs(value - _actualZoomFactor) < 0.000001 Then Return
                _actualZoomFactor = value
                Me.RaisePropertyChanged(NameOf(ActualZoomFactor))
                Me.RaisePropertyChanged(NameOf(IsZoomActualActive))
            End Set
        End Property

        ''' <summary>Fuer die Zoom-Gruppe (wie im Editor): steht der Zoom auf 100 % bzw. eingepasst?</summary>
        Public ReadOnly Property IsZoomActualActive As Boolean
            Get
                Return Math.Abs(_zoomFactor - _actualZoomFactor) < 0.001
            End Get
        End Property

        Public ReadOnly Property IsZoomFitActive As Boolean
            Get
                Return Math.Abs(_zoomFactor - 1.0) < 0.001
            End Get
        End Property

        ''' <summary>Fuer die Zoom-Gruppe: die Beschriftung "Einpassen" wie die der Werkzeugleiste.</summary>
        Public Shadows ReadOnly Property AreToolbarLabelsVisible As Boolean
            Get
                Return AreToolLabelsVisible
            End Get
        End Property

        ''' <summary>Vergroesserung gegenueber dem Einpassen, 1 = ganzes Bild. Beide Flaechen teilen sie,
        ''' damit Aufnahme und Ergebnis dieselbe Stelle zeigen.</summary>
        Public ReadOnly Property ZoomFactor As Double
            Get
                Return _zoomFactor
            End Get
        End Property

        ''' <summary>Die Stelle des Bildes in der Mitte der Flaeche, 0 bis 1 je Achse. In Anteilen und
        ''' nicht in Punkten, damit sie fuer Aufnahme und Ergebnis gleich gilt, auch wenn deren Masse
        ''' verschieden sind.</summary>
        Public ReadOnly Property ViewCenterX As Double
            Get
                Return _viewCenterX
            End Get
        End Property

        Public ReadOnly Property ViewCenterY As Double
            Get
                Return _viewCenterY
            End Get
        End Property

        ''' <summary>Setzt Vergroesserung und Mitte. Die Mitte bleibt so, dass der Rand des Bildes nicht
        ''' in die Flaeche hinein gezogen wird; bei 1 ist sie immer die Bildmitte.</summary>
        Public Sub SetView(zoom As Double, centerX As Double, centerY As Double)
            Dim z = Math.Max(MinZoom, Math.Min(MaxZoom, If(Double.IsFinite(zoom), zoom, 1.0)))
            ' Bis zum Einpassen steht das Bild in der Mitte; darueber bleibt sein Rand an der Flaeche.
            Dim half = 0.5 / Math.Max(1.0, z)
            Dim cx = If(z <= 1.0 OrElse Not Double.IsFinite(centerX), 0.5, Math.Max(half, Math.Min(1.0 - half, centerX)))
            Dim cy = If(z <= 1.0 OrElse Not Double.IsFinite(centerY), 0.5, Math.Max(half, Math.Min(1.0 - half, centerY)))
            If z = _zoomFactor AndAlso cx = _viewCenterX AndAlso cy = _viewCenterY Then Return
            _zoomFactor = z
            _viewCenterX = cx
            _viewCenterY = cy
            Me.RaisePropertyChanged(NameOf(ZoomFactor))
            Me.RaisePropertyChanged(NameOf(IsZoomActualActive))
            Me.RaisePropertyChanged(NameOf(IsZoomFitActive))
            Me.RaisePropertyChanged(NameOf(ViewCenterX))
            Me.RaisePropertyChanged(NameOf(ViewCenterY))
        End Sub

        ''' <summary>Vergroessert um <paramref name="factor"/> und haelt dabei die Bildstelle
        ''' (<paramref name="imageX"/>, <paramref name="imageY"/>, Anteile) unter dem Zeiger fest, der
        ''' <paramref name="offsetX"/>, <paramref name="offsetY"/> Anteile des sichtbaren Bildes von der
        ''' Mitte der Flaeche entfernt steht.</summary>
        Public Sub ZoomAt(factor As Double, imageX As Double, imageY As Double, offsetX As Double, offsetY As Double)
            Dim z = Math.Max(MinZoom, Math.Min(MaxZoom, _zoomFactor * factor))
            SetView(z, imageX - offsetX / z, imageY - offsetY / z)
        End Sub

        Public Sub ResetView()
            SetView(1.0, 0.5, 0.5)
        End Sub

    End Class

End Namespace
