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

    ''' <summary>Die Arten der Arbeitsflaeche zum Zusammenfuegen. Panorama folgt spaeter als dritte
    ''' Art in derselben Ansicht (Plan ZUSAMMENFUEGEN.md, "Visuelle Arbeitsflaeche").</summary>
    Public Enum MergeKind
        Hdr = 0
        FocusStack = 1
    End Enum

    ''' <summary>Eine Aufnahme in der Liste der Arbeitsflaeche: Nummer, Name, Belichtung, Abstand zur
    ''' Bezugsaufnahme und ein kleines Bild. Die Wahl der Bezugsaufnahme meldet die Zeile an die
    ''' Arbeitsflaeche zurueck.</summary>
    Public NotInheritable Class MergeShotRow
        Inherits ViewModelBase

        Private _isReference As Boolean
        Private _offsetText As String = ""
        Private _thumbnail As Bitmap
        Private ReadOnly _onChosen As Action(Of MergeShotRow)
        Private ReadOnly _onIncludedChanged As Action(Of MergeShotRow)
        Private _isIncluded As Boolean = True

        Public Sub New(source As HdrSourceInfo, number As Integer, onChosen As Action(Of MergeShotRow),
                       Optional onIncludedChanged As Action(Of MergeShotRow) = Nothing)
            Me.Source = source
            Me.Number = number
            _onChosen = onChosen
            _onIncludedChanged = onIncludedChanged
        End Sub

        ''' <summary>Rechnet diese Aufnahme mit? Ausschliessen geht ohne Rueckfrage und ohne neues
        ''' Ausrichten der uebrigen (Stufe V3); die Bezugsaufnahme rechnet immer mit.</summary>
        Public Property IsIncluded As Boolean
            Get
                Return _isIncluded
            End Get
            Set(value As Boolean)
                If _isIncluded = value Then Return
                Me.RaiseAndSetIfChanged(_isIncluded, value)
                _onIncludedChanged?.Invoke(Me)
            End Set
        End Property

        Friend Sub SetIncludedQuietly(value As Boolean)
            If _isIncluded = value Then Return
            _isIncluded = value
            Me.RaisePropertyChanged(NameOf(IsIncluded))
        End Sub

        Public ReadOnly Property Source As HdrSourceInfo

        ''' <summary>Steht die Zeile fuer ein frueheres Ergebnis als Pinselquelle (Fahrplan Punkt 5), ist
        ''' das dessen Zwischenstand; Nothing bei einer Aufnahme. Solche Zeilen stehen nicht in der Liste
        ''' der Aufnahmen, sie tragen nur die Maske, mit der das Ergebnis ins naechste gemalt wird.</summary>
        Public Property ResultSource As MergeCheckpoint

        Public ReadOnly Property IsResultSource As Boolean
            Get
                Return ResultSource IsNot Nothing
            End Get
        End Property

        ''' <summary>Die Stelle in der Reihe, ab 1.</summary>
        Public ReadOnly Property Number As Integer

        Public ReadOnly Property NumberText As String
            Get
                Return Number.ToString(CultureInfo.CurrentCulture)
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
                Return ExposureTextFor(Source)
            End Get
        End Property

        Friend Shared Function ExposureTextFor(source As HdrSourceInfo) As String
            Dim parts As New List(Of String)()
            If source.ExposureSeconds > 0 Then
                parts.Add(If(source.ExposureSeconds < 1.0,
                             "1/" & Math.Round(1.0 / source.ExposureSeconds).ToString(CultureInfo.CurrentCulture),
                             source.ExposureSeconds.ToString("0.#", CultureInfo.CurrentCulture)) & " s")
            End If
            If source.Aperture > 0 Then parts.Add("f/" & source.Aperture.ToString("0.#", CultureInfo.CurrentCulture))
            If source.Iso > 0 Then parts.Add("ISO " & Math.Round(source.Iso).ToString(CultureInfo.CurrentCulture))
            Return String.Join(", ", parts)
        End Function

        ''' <summary>Abstand zur Bezugsaufnahme in Blenden (nur HDR), leer ohne Belichtungsangaben.</summary>
        Public Property OffsetText As String
            Get
                Return _offsetText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_offsetText, If(value, ""))
            End Set
        End Property

        ''' <summary>Um wie viele Blenden die Aufnahme fuer die linke Seite verschoben wird, damit sie so
        ''' hell wie die Bezugsaufnahme erscheint (nur HDR, sonst 0).</summary>
        Public Property PreviewExposureOffset As Double

        Public Property IsReference As Boolean
            Get
                Return _isReference
            End Get
            Set(value As Boolean)
                If _isReference = value Then Return
                Me.RaiseAndSetIfChanged(_isReference, value)
                If value Then _onChosen?.Invoke(Me)
            End Set
        End Property

        ''' <summary>Setzt die Wahl ohne Rueckmeldung (fuer die Arbeitsflaeche selbst).</summary>
        Friend Sub SetReferenceQuietly(value As Boolean)
            If _isReference = value Then Return
            _isReference = value
            Me.RaisePropertyChanged(NameOf(IsReference))
        End Sub

        ''' <summary>Die Farbe der Aufnahme in der Herkunfts- bzw. Gewichtskarte; der Punkt in der
        ''' Liste ist deren Legende.</summary>
        Public Property MarkColor As SkiaSharp.SKColor

        Public ReadOnly Property MarkBrush As Avalonia.Media.IBrush
            Get
                Return New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(MarkColor.Red, MarkColor.Green, MarkColor.Blue))
            End Get
        End Property

        Private _mask As MergeShotMask
        Private _maskEffect As MergeMaskEffect = MergeMaskEffect.Prefer
        Private _maskStrength As Double = 1.0

        ''' <summary>Woraus die Maske besteht: eine Maske des Editors mit ihren Bestandteilen (Verlaeufe
        ''' mit Griffen, gemalte und gerechnete Raster) auf dem Raster der Maske; Nothing ohne. Gerastert
        ''' ergibt sie <see cref="Mask"/>.</summary>
        Public Property Shape As ImageMask

        ''' <summary>Der bediente Bestandteil von <see cref="Shape"/>; ausserhalb der Liste gilt der letzte,
        ''' wie im Editor.</summary>
        Public Property ActiveComponentIndex As Integer = -1

        ''' <summary>Die eigene, ausgerichtete Aufnahme auf dem Maskenraster, an der "Kante verfeinern"
        ''' die Maske fuehrt; Nothing, solange der Regler nicht gezogen wurde.</summary>
        Public Property EdgeGuide As SkiaSharp.SKBitmap

        ''' <summary>Wozu die Fuehrung gehoert (Pfad, Helligkeit, Ausrichtung, Ergebnisgroesse).</summary>
        Public Property EdgeGuideKey As String = ""

        ''' <summary>Die Maske dieser Aufnahme (Stufe V4) als Raster, Nothing ohne. Sie entsteht aus
        ''' <see cref="Shape"/>; ein Lauf bekommt eine Kopie.</summary>
        Public Property Mask As MergeShotMask
            Get
                Return _mask
            End Get
            Set(value As MergeShotMask)
                _mask = value
                Me.RaisePropertyChanged(NameOf(Mask))
                RaiseMaskChanged()
            End Set
        End Property

        Friend Sub RaiseMaskChanged()
            Me.RaisePropertyChanged(NameOf(HasMask))
            Me.RaisePropertyChanged(NameOf(MaskText))
        End Sub

        Public ReadOnly Property HasMask As Boolean
            Get
                Return _mask IsNot Nothing AndAlso Not _mask.IsEmpty()
            End Get
        End Property

        ''' <summary>Die Wirkung der Maske in der Zeile, leer ohne Maske.</summary>
        Public ReadOnly Property MaskText As String
            Get
                If Not HasMask Then Return ""
                Select Case _maskEffect
                    Case MergeMaskEffect.Avoid : Return LocalizationService.T("Maske: meiden")
                    Case MergeMaskEffect.Detail : Return LocalizationService.T("Maske: Detail")
                    Case MergeMaskEffect.Lighten : Return LocalizationService.T("Maske: aufhellen")
                    Case MergeMaskEffect.Darken : Return LocalizationService.T("Maske: abdunkeln")
                    Case Else : Return LocalizationService.T("Maske: bevorzugen")
                End Select
            End Get
        End Property

        Public Property MaskEffect As MergeMaskEffect
            Get
                Return _maskEffect
            End Get
            Set(value As MergeMaskEffect)
                Me.RaiseAndSetIfChanged(_maskEffect, value)
                Me.RaisePropertyChanged(NameOf(MaskText))
            End Set
        End Property

        ''' <summary>0 bis 1, ab Werk voll.</summary>
        Public Property MaskStrength As Double
            Get
                Return _maskStrength
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_maskStrength, Math.Max(0.0, Math.Min(1.0, value)))
            End Set
        End Property

        ''' <summary>Was ein Lauf von dieser Maske bekommt: eine Kopie mit Wirkung und Staerke, Nothing ohne.</summary>
        Friend Function MaskForRun() As MergeShotMask
            If Not HasMask Then Return Nothing
            Dim copy = _mask.Snapshot()
            copy.Effect = _maskEffect
            copy.Strength = _maskStrength
            Return copy
        End Function

        Private _analysisText As String = ""

        ''' <summary>Nach einem Lauf (Fahrplan Punkt 7): Anteil der Aufnahme am Ergebnis, beim Fokusstapel
        ''' dazu eine Luecke in der Schaerfe zur naechsten oder "keine scharfe Stelle"; leer ohne Lauf.</summary>
        Public Property AnalysisText As String
            Get
                Return _analysisText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_analysisText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasAnalysis))
            End Set
        End Property

        Public ReadOnly Property HasAnalysis As Boolean
            Get
                Return _analysisText.Length > 0
            End Get
        End Property

        ''' <summary>Am Anfang oder Ende der Reihe ohne scharfe Stelle (nur Fokusstapel).</summary>
        Public Property IsWithoutSharpness As Boolean

        Private _alignmentText As String = ""

        ''' <summary>Nach einem Lauf: ob die Ausrichtung dieser Aufnahme unsicher blieb; leer, wenn sie
        ''' sicher ist oder noch nicht gerechnet wurde.</summary>
        Public Property AlignmentText As String
            Get
                Return _alignmentText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_alignmentText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasAlignmentWarning))
            End Set
        End Property

        Public ReadOnly Property HasAlignmentWarning As Boolean
            Get
                Return _alignmentText.Length > 0
            End Get
        End Property

        Private _trendText As String = ""

        ''' <summary>Nach einem Lauf (Fahrplan Punkt 11a): Massstab und Versatz der Mitte gegen die
        ''' Bezugsaufnahme (MergeAlignmentTrend); leer ohne Lauf.</summary>
        Public Property TrendText As String
            Get
                Return _trendText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_trendText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasTrend))
                Me.RaisePropertyChanged(NameOf(TrendHint))
            End Set
        End Property

        ''' <summary>Der Verlauf als Hinweis an der Zeile; Nothing ohne Lauf, damit kein leerer Hinweis
        ''' aufgeht.</summary>
        Public ReadOnly Property TrendHint As String
            Get
                Return If(HasTrend, _trendText, Nothing)
            End Get
        End Property

        Public ReadOnly Property HasTrend As Boolean
            Get
                Return _trendText.Length > 0
            End Get
        End Property

        Private _alignmentOffset As MergeAlignmentOffset

        ''' <summary>Von Hand nachgestellte Lage (Fahrplan Punkt 8) in Punkten des vollen Bildes, nach
        ''' der gefundenen Ausrichtung; geht an jeden Lauf, die Vorschau teilt sie durch ihren Faktor.</summary>
        Public Property AlignmentOffset As MergeAlignmentOffset
            Get
                Return _alignmentOffset
            End Get
            Set(value As MergeAlignmentOffset)
                If value.X = _alignmentOffset.X AndAlso value.Y = _alignmentOffset.Y Then Return
                _alignmentOffset = value
                Me.RaisePropertyChanged(NameOf(AlignmentOffset))
                Me.RaisePropertyChanged(NameOf(AlignmentOffsetX))
                Me.RaisePropertyChanged(NameOf(AlignmentOffsetY))
                Me.RaisePropertyChanged(NameOf(HasAlignmentOffset))
                Me.RaisePropertyChanged(NameOf(AlignmentOffsetText))
            End Set
        End Property

        Public ReadOnly Property AlignmentOffsetX As Double
            Get
                Return _alignmentOffset.X
            End Get
        End Property

        Public ReadOnly Property AlignmentOffsetY As Double
            Get
                Return _alignmentOffset.Y
            End Get
        End Property

        Public ReadOnly Property HasAlignmentOffset As Boolean
            Get
                Return Not _alignmentOffset.IsZero
            End Get
        End Property

        ''' <summary>Die Verschiebung von Hand fuer die Liste, leer ohne.</summary>
        Public ReadOnly Property AlignmentOffsetText As String
            Get
                If _alignmentOffset.IsZero Then Return ""
                Return String.Format(LocalizationService.T("Von Hand verschoben: X {0}, Y {1}"),
                                     _alignmentOffset.X.ToString("0.0#", CultureInfo.CurrentCulture),
                                     _alignmentOffset.Y.ToString("0.0#", CultureInfo.CurrentCulture))
            End Get
        End Property

        ''' <summary>Das kleine Bild aus dem Kachelspeicher, Nothing bis es geladen ist.</summary>
        Public Property Thumbnail As Bitmap
            Get
                Return _thumbnail
            End Get
            Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_thumbnail, value)
            End Set
        End Property
    End Class

    ''' <summary>Ein Zwischenstand der Arbeitsflaeche (Stufe V4): das Ergebnis eines Laufs samt seiner
    ''' Datei im Zwischenordner, seinen Ebenen und den Einstellungen, mit denen es entstand (Masken,
    ''' ausgeschlossene Aufnahmen, Bezugsaufnahme, Verfahren). Nur in der Sitzung.</summary>
    Public NotInheritable Class MergeCheckpoint
        Inherits ViewModelBase

        Private _isCurrent As Boolean
        Private _savedPath As String = ""

        Public Property Number As Integer
        Public Property IsPreview As Boolean
        Public Property Title As String = ""
        Public Property Detail As String = ""
        Public Property Thumbnail As Bitmap
        Friend Property RunFolder As String = ""
        Friend Property WorkResultPath As String = ""
        Friend Property ResultBitmap As Bitmap
        Friend Property OriginBitmap As Bitmap
        Friend Property SecondBitmap As Bitmap
        Friend Property GhostBitmap As Bitmap
        Friend Property Width As Integer
        Friend Property Height As Integer
        Friend Property Note As String = ""
        Friend Property LastHdr As HdrMergeOutcome
        Friend Property LastStack As FocusStackOutcome
        Friend Property MapPaths As New List(Of String)()
        Friend Property Reference As String = ""
        Friend Property Included As New HashSet(Of String)(StringComparer.Ordinal)
        Friend Property Masks As New Dictionary(Of String, MergeShotMask)(StringComparer.Ordinal)
        ''' <summary>Die Bestandteile der Masken je Pfad, damit Verlaeufe nach dem Zurueckholen ihre Griffe
        ''' behalten.</summary>
        Friend Property Shapes As New Dictionary(Of String, ImageMask)(StringComparer.Ordinal)
        ''' <summary>Die von Hand nachgestellten Lagen je Pfad (Fahrplan Punkt 8).</summary>
        Friend Property Offsets As New Dictionary(Of String, MergeAlignmentOffset)(StringComparer.Ordinal)
        Friend Property Blend As FocusBlendMethod
        Friend Property GhostLevel As MergeGhostLevel
        ''' <summary>Basisbild fuer bewegte Bereiche (HDR), leer: die Bezugsaufnahme.</summary>
        Friend Property GhostBasePath As String = ""
        ''' <summary>Der nachgestellte Zuschnitt in Anteilen des Ergebnisses, Nothing: der gemeinsame Bereich.</summary>
        Friend Property CropRect As Avalonia.Rect?
        ''' <summary>Der Bereich fuer die Ausrichtung, mit dem gerechnet wurde (Fahrplan Punkt 8).</summary>
        Friend Property AlignmentRegion As MergeAlignmentRegion
        ''' <summary>Die Nachstufen des Fokusstapels, mit denen gerechnet wurde.</summary>
        Friend Property HaloProtection As Boolean
        Friend Property SmoothFeaturelessPercent As Double
        ''' <summary>Entrauschen, Startrezept und Zuschnitt auf den gemeinsamen Bereich, wie sie beim Lauf
        ''' galten; fuer den Arbeitsstand im gespeicherten Ergebnis (Stufe V5).</summary>
        Friend Property DenoiseMode As String = ""
        Friend Property DenoiseStrength As Integer
        Friend Property DenoiseGrain As Integer
        Friend Property AutoStartRecipe As Boolean
        Friend Property CropToCommon As Boolean
        ''' <summary>Von selbst gerechnete Vorschau (nach dem Ausschliessen, Malen, Verschieben): die
        ''' naechste solche ersetzt sie, damit sie keinen anderen Zwischenstand verdraengt.</summary>
        Friend Property IsAutomatic As Boolean

        Private _isBrushSource As Boolean
        Private _canServeAsSource As Boolean

        ''' <summary>Die Zeile, die die Maske traegt, mit der dieses Ergebnis ins naechste gemalt wird;
        ''' entsteht beim ersten Waehlen als Quelle.</summary>
        Friend Property SourceRow As MergeShotRow

        ''' <summary>Das Ergebnis verkleinert fuer die Vorschau, einmal gelesen und gehalten.</summary>
        Friend Property PreviewImage As LinearDngImage

        ''' <summary>Ist dieser Zwischenstand gerade die gewaehlte Pinselquelle?</summary>
        Public Property IsBrushSource As Boolean
            Get
                Return _isBrushSource
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isBrushSource, value)
            End Set
        End Property

        ''' <summary>Passt dieser Zwischenstand Punkt fuer Punkt zum naechsten Lauf (dieselbe
        ''' Bezugsaufnahme)? Nur dann laesst er sich als Pinselquelle waehlen.</summary>
        Public Property CanServeAsSource As Boolean
            Get
                Return _canServeAsSource
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_canServeAsSource, value)
            End Set
        End Property

        ''' <summary>Hat die Maske dieser Quelle Inhalt?</summary>
        Public ReadOnly Property HasSourceMask As Boolean
            Get
                Return SourceRow IsNot Nothing AndAlso SourceRow.HasMask
            End Get
        End Property

        Friend Sub RaiseSourceMaskChanged()
            Me.RaisePropertyChanged(NameOf(HasSourceMask))
        End Sub

        ''' <summary>Steht dieser Zwischenstand gerade rechts?</summary>
        Public Property IsCurrent As Boolean
            Get
                Return _isCurrent
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isCurrent, value)
            End Set
        End Property

        ''' <summary>Wohin er gespeichert wurde, leer solange nicht.</summary>
        Public Property SavedPath As String
            Get
                Return _savedPath
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_savedPath, If(value, ""))
                Me.RaisePropertyChanged(NameOf(IsSaved))
            End Set
        End Property

        Public ReadOnly Property IsSaved As Boolean
            Get
                Return _savedPath.Length > 0
            End Get
        End Property
    End Class

    ''' <summary>Die Arbeitsflaeche zum Zusammenfuegen, eine eigene Ansicht neben Galerie, Betrachter
    ''' und Editor (Plan ZUSAMMENFUEGEN.md, Stufe V1). Eine Ansicht mit zwei Arten, HDR und
    ''' Fokusstapel: links die in der Liste gewaehlte Aufnahme, rechts das Ergebnis, rechts im Panel
    ''' die Liste der Aufnahmen mit Bezugsaufnahme und Optionen, oben die Leiste im Stil des Editors,
    ''' links die Werkzeugleiste.
    '''
    ''' Der Rechenkern ist der gebaute (HdrMergeService, FocusStackService). "Zusammenfuegen" rechnet
    ''' in einen Zwischenordner, erst "Speichern" legt die lineare DNG neben die erste Aufnahme und
    ''' uebernimmt Stichwoerter, Personen und Rezept. So entsteht im Fotobestand nur durch bewusstes
    ''' Speichern eine Datei.
    '''
    ''' Die Ergebnisflaeche hat ihre eigenen Masse (ResultPixelWidth, ResultPixelHeight) und ist nicht an
    ''' die Groesse der Bezugsaufnahme gebunden; ein Panorama bekommt spaeter eine breitere Flaeche in
    ''' derselben Ansicht.</summary>
    Partial Public Class MergeViewModel
        Inherits MergeStageViewModel

        ''' <summary>Immer nur ein Zusammenfuegen zur Zeit: jedes haelt mehrere Gigabyte, und die
        ''' Entwicklung der Aufnahmen geht ohnehin einzeln durch die Schleuse (DecodeGate).</summary>
        Friend Shared ReadOnly _mergeQueue As New SemaphoreSlim(1, 1)

        ''' <summary>Laeuft gerade ein Zusammenfuegen (HDR, Fokusstapel oder Panorama)? Zwischen zwei Decodes
        ''' rechnet es lange ohne die Schleuse; der regelmaessige Index wartet trotzdem
        ''' (CatalogIndexViewModel.IsHeavyWorkRunning).</summary>
        Public Shared ReadOnly Property IsMergeRunning As Boolean
            Get
                Return _mergeQueue.CurrentCount = 0
            End Get
        End Property

        ''' <summary>Laengere Seite der Aufnahme links. Halber Decode, damit ein Wechsel in der Liste
        ''' rund eine Sekunde dauert und nicht mehrere.</summary>
        Public Const ShotPreviewLongSide As Integer = 1600

        ''' <summary>Laengere Seite des Ergebnisses rechts.</summary>
        Public Const ResultPreviewLongSide As Integer = 2048

        ''' <summary>Wartezeit nach einem Wechsel in der Liste, bevor die Aufnahme entwickelt wird: wer
        ''' mit den Pfeiltasten durch die Liste laeuft, startet sonst einen Decode je Zeile.</summary>
        Friend Const ShotPreviewDelayMs As Integer = 150

        ''' <summary>So viele Aufnahmen links bleiben im Speicher, damit ein Zurueckspringen sofort steht.</summary>
        Private Const ShotCacheSize As Integer = 6

        ''' <summary>Unter diesem Anteil gemeinsamer Flaeche sagt die Meldung, dass der Rand schmaler belegt ist.</summary>
        Friend Const CommonAreaNotice As Double = 0.95

        Private _kind As MergeKind = MergeKind.Hdr
        Private _check As HdrMergeCheck
        Private _paths As New List(Of String)()
        ''' <summary>Die Quelle, neben der das Ergebnis entsteht (bei Serverbildern im offenen Ordner).</summary>
        Private _firstSource As String = ""
        Private _selectedRow As MergeShotRow
        ''' <summary>Geister entfernen ab Werk: bei HDR an, beim Fokusstapel aus.</summary>
        Public Shared Function DefaultRemoveGhostsFor(kind As MergeKind) As Boolean
            Return kind = MergeKind.Hdr
        End Function

        ''' <summary>Die Stufe ab Werk (Fahrplan Punkt 2 und 9): bei HDR aus RAW mittel, das Verhalten von
        ''' vor den Stufen; bei HDR aus fertigen Bildern schwach, weil mittel dort auch an ruhigen Reihen auf
        ''' bis 11 Prozent der Flaeche greift (Tonkurve der Dateien); beim Fokusstapel aus.</summary>
        Public Shared Function DefaultGhostLevelFor(kind As MergeKind, Optional imageSeries As Boolean = False) As MergeGhostLevel
            If Not DefaultRemoveGhostsFor(kind) Then Return MergeGhostLevel.Off
            Return If(imageSeries, MergeGhostLevel.Low, MergeGhostLevel.Medium)
        End Function

        Private _ghostLevel As MergeGhostLevel
        Private _ghostBasePath As String = ""
        Private _summaryText As String = ""
        Private _problemText As String = ""
        Private _memoryText As String = ""
        Private _warningText As String = ""
        Private _statusText As String = ""
        Private _isRunning As Boolean
        ''' <summary>Der Lauf gibt Ebenen aus und rechnet kein Ergebnis.</summary>
        Private _isExportingLayers As Boolean
        Private _isSaving As Boolean
        ''' <summary>Das laufende oder letzte Speichern, damit das Verlassen darauf warten kann.</summary>
        Private _saveTask As Task(Of String)
        Private _progressText As String = ""
        Private _progressPercent As Double
        Private _cancel As CancellationTokenSource
        Private _shotBitmap As Bitmap
        Private _isShotLoading As Boolean
        Private _shotGeneration As Integer
        Private ReadOnly _shotCache As New List(Of KeyValuePair(Of String, ShotLayers))()
        Private _resultBitmap As Bitmap
        Private _resultPixelWidth As Integer
        Private _resultPixelHeight As Integer
        Private _resultNoteText As String = ""
        Private _hasUnsavedResult As Boolean
        Private _savedPath As String = ""
        ''' <summary>Der Zwischenordner des letzten Laufs; geloescht bei neuem Lauf, Speichern und Verlassen.</summary>
        Private _workFolder As String = ""
        ''' <summary>Die gerechnete Datei im Zwischenordner, leer ohne Ergebnis.</summary>
        Private _workResultPath As String = ""
        ''' <summary>Was der letzte Lauf ergab (ohne das Bild selbst, das wird nach dem Schreiben freigegeben).</summary>
        Private _lastHdr As HdrMergeOutcome
        Private _lastStack As FocusStackOutcome
        Private _loadGeneration As Integer

        Public Sub New(mainVm As MainWindowViewModel)
            MyBase.New(mainVm)
            BackCommand = ReactiveCommand.Create(Sub() RequestBack())
            MergeCommand = ReactiveCommand.Create(Sub() StartMerge())
            CancelCommand = ReactiveCommand.Create(Sub() CancelRun())
            SaveCommand = ReactiveCommand.Create(Sub() StartSave())
            OpenInEditorCommand = ReactiveCommand.Create(Sub() StartOpenInEditor())
            ExportLayersCommand = ReactiveCommand.Create(Of String)(Sub(name) StartExportLayers(name))
            ToggleCompareCommand = ReactiveCommand.Create(Sub() ShowCompare = Not ShowCompare)
            ToggleOriginOverlayCommand = ReactiveCommand.Create(Sub() ShowOriginOverlay = Not ShowOriginOverlay)
            ToggleLargeShotPreviewsCommand = ReactiveCommand.Create(Sub() ShowLargeShotPreviews = Not ShowLargeShotPreviews)
            ToggleSecondOverlayCommand = ReactiveCommand.Create(Sub() ShowSecondOverlay = Not ShowSecondOverlay)
            PreviewCommand = ReactiveCommand.Create(Sub() StartPreview())
            ToggleGhostOverlayCommand = ReactiveCommand.Create(Sub() ShowGhostOverlay = Not ShowGhostOverlay)
            ToggleSaturationCommand = ReactiveCommand.Create(Sub() ShowSaturation = Not ShowSaturation)
            ToggleDifferenceCommand = ReactiveCommand.Create(AddressOf ToggleDifference)
            ResetAlignmentOffsetCommand = ReactiveCommand.Create(Sub() ResetSelectedOffset())
            ToggleCropToolCommand = ReactiveCommand.Create(Sub() ToggleCropTool())
            ResetCropCommand = ReactiveCommand.Create(Sub() ResetCropFrame())
            ToggleAlignmentRegionToolCommand = ReactiveCommand.Create(Sub() ToggleAlignmentRegionTool())
            ResetAlignmentRegionCommand = ReactiveCommand.Create(Sub() ResetAlignmentRegion())
            SetMaskBrushCommand = ReactiveCommand.Create(Sub() StageTool = If(IsMaskBrushActive, MergeStageTool.None, MergeStageTool.MaskBrush))
            SetMaskEraserCommand = ReactiveCommand.Create(Sub() StageTool = If(IsMaskEraserActive, MergeStageTool.None, MergeStageTool.MaskEraser))
            SelectPanelTabCommand = ReactiveCommand.Create(Of String)(Sub(name) SelectPanelTab(name))
            ClearMaskCommand = ReactiveCommand.Create(Sub() ClearSelectedMask())
            UndoMaskCommand = ReactiveCommand.Create(Sub() UndoMask())
            SetMaskEffectCommand = ReactiveCommand.Create(Of String)(Sub(name) SetMaskEffect(name))
            SetMaskToolCommand = ReactiveCommand.Create(Of String)(Sub(name) ToggleMaskTool(name))
            ' Dieselben Befehle wie im Editor: die gemeinsame Liste (Controls/MaskComponentList) ruft sie.
            SelectMaskComponentCommand = ReactiveCommand.Create(Of Integer)(Sub(index) SelectMaskComponent(index))
            RemoveMaskComponentCommand = ReactiveCommand.Create(Of Integer)(Sub(index) RemoveMaskComponent(index))
            ToggleMaskComponentVisibleCommand = ReactiveCommand.Create(Of Integer)(Sub(index) ToggleMaskComponentVisible(index))
            MoveMaskComponentUpCommand = ReactiveCommand.Create(Of Integer)(Sub(index) MoveMaskComponent(index, -1))
            MoveMaskComponentDownCommand = ReactiveCommand.Create(Of Integer)(Sub(index) MoveMaskComponent(index, 1))
            CycleMaskComponentModeCommand = ReactiveCommand.Create(Of Integer)(Sub(index) CycleMaskComponentMode(index))
            RestoreCheckpointCommand = ReactiveCommand.CreateFromTask(Of MergeCheckpoint)(AddressOf RestoreCheckpointAskingAsync)
            UseCheckpointAsSourceCommand = ReactiveCommand.Create(Of MergeCheckpoint)(Sub(checkpoint) UseCheckpointAsSource(checkpoint))
            ExcludeWithoutSharpnessCommand = ReactiveCommand.Create(Sub() ExcludeShotsWithoutSharpness())
            AddHandler Checkpoints.CollectionChanged, Sub(s, e) RefreshCheckpointSources()
            TogglePaintPreviewCommand = ReactiveCommand.Create(Sub() IsPaintPreviewOn = Not IsPaintPreviewOn)
            SetMaskCombineModeCommand = ReactiveCommand.Create(Of String)(Sub(name) MaskCombineMode = name)
            ApplySubjectCommand = ReactiveCommand.Create(Sub() StartContentMask("Subject"))
            ApplyBackgroundCommand = ReactiveCommand.Create(Sub() StartContentMask("Background"))
            ApplyLuminanceCommand = ReactiveCommand.Create(Sub() StartContentMask("Luminance"))
            ApplyDepthCommand = ReactiveCommand.Create(Sub() StartContentMask("Depth"))
        End Sub

        Public ReadOnly Property BackCommand As ICommand
        Public ReadOnly Property MergeCommand As ICommand
        Public ReadOnly Property CancelCommand As ICommand
        Public ReadOnly Property SaveCommand As ICommand
        Public ReadOnly Property OpenInEditorCommand As ICommand
        ''' <summary>Gibt die ausgerichteten Aufnahmen als Ebenen aus, Parameter "Psd" oder "Tiff" (Fahrplan Punkt 11).</summary>
        Public ReadOnly Property ExportLayersCommand As ICommand

        Public ReadOnly Property Rows As New ObservableCollection(Of MergeShotRow)()

        ' ── Art ───────────────────────────────────────────────────────────────

        Public ReadOnly Property Kind As MergeKind
            Get
                Return _kind
            End Get
        End Property

        Public ReadOnly Property IsHdr As Boolean
            Get
                Return _kind = MergeKind.Hdr
            End Get
        End Property

        Public ReadOnly Property IsFocusStack As Boolean
            Get
                Return _kind = MergeKind.FocusStack
            End Get
        End Property

        Public ReadOnly Property Title As String
            Get
                Return If(IsFocusStack, LocalizationService.T("Zu Fokusstapel zusammenfügen"), LocalizationService.T("Zu HDR zusammenfügen"))
            End Get
        End Property

        Public ReadOnly Property Description As String
            Get
                If IsImageSeries AndAlso IsHdr Then Return LocalizationService.T("Die Bilder werden durch Belichtungsverschmelzung zu einem TIFF mit 16 Bit zusammengefügt: jede trägt dort, wo sie gut belichtet ist, im Farbraum der Bilder.")
                If IsImageSeries Then Return LocalizationService.T("Die Bilder werden zu einem TIFF mit 16 Bit zusammengefügt, das überall die schärfste Stelle trägt, im Farbraum der Bilder.")
                Return If(IsFocusStack,
                          LocalizationService.T("Die Aufnahmen werden zu einer linearen DNG zusammengefügt, die überall die schärfste Stelle trägt und sich danach wie jede RAW entwickeln lässt."),
                          LocalizationService.T("Die Aufnahmen werden zu einer linearen DNG zusammengefügt, die sich danach wie jede RAW entwickeln lässt."))
            End Get
        End Property

        ''' <summary>Gebunden statt im XAML: der Hinweis daran wechselt je Art, und der Baumdurchlauf
        ''' der Uebersetzung ersetzte sonst die Bindung.</summary>
        Public ReadOnly Property ReferenceLabel As String
            Get
                Return LocalizationService.T("Bezugsaufnahme")
            End Get
        End Property

        Public ReadOnly Property ReferenceHint As String
            Get
                If IsHdr AndAlso IsImageSeries Then Return LocalizationService.T("Auf sie wird ausgerichtet; ihr Farbprofil und ihre Aufnahmedaten gelten für das Ergebnis")
                If IsHdr AndAlso _autoStartRecipe Then Return LocalizationService.T("Ihre Mitteltöne gelten für das Ergebnis; Licht bis fünf Blenden über ihr bleibt erhalten")
                Return If(IsFocusStack,
                          LocalizationService.T("Ihr Ausschnitt, ihre Helligkeit und ihr Rezept gelten für das Ergebnis"),
                          LocalizationService.T("Ihre Mitteltöne und ihr Rezept gelten für das Ergebnis; Licht bis fünf Blenden über ihr bleibt erhalten"))
            End Get
        End Property

        ' ── Entrauschen mit Modell ────────────────────────────────────────────
        ' Die Wahl selbst (Schalter, Art, Mass) liegt in MergeStageViewModel; hier steht, was der Lauf damit macht.

        Private _isResultOutdated As Boolean
        ''' <summary>Staerke fuer den laufenden vollen Lauf (an der Bezugsaufnahme gemessen), Nothing ohne.</summary>
        Private _runDenoiseStrength As Double?
        Private _runDenoiseFailed As Boolean
        ''' <summary>Was die Automatik des Entrauschens in diesem Lauf schon gelesen hat.</summary>
        Private _runFrames As MergeFrameStore
        Private _runDenoiseCancel As CancellationToken

        ''' <summary>Das gezeigte Ergebnis passt nicht mehr zu den Einstellungen: erst ein
        ''' neuer Lauf rechnet es neu.</summary>
        Public Property IsResultOutdated As Boolean
            Get
                Return _isResultOutdated
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isResultOutdated, value)
            End Set
        End Property

        ''' <summary>Meldet das gezeigte Ergebnis als veraltet. <paramref name="fullOnly"/>: nur ein voll
        ''' gerechnetes, weil die Vorschau die Einstellung nicht kennt (Entrauschen) oder von selbst neu
        ''' rechnet (Lage und Bereich der Ausrichtung).</summary>
        Private Sub MarkResultOutdated(Optional fullOnly As Boolean = False)
            If HasResult AndAlso Not (fullOnly AndAlso IsPreviewResult) Then IsResultOutdated = True
        End Sub

        ''' <summary>Entrauschen gibt es nur fuer RAW-Reihen; aus TIFF, JPEG und PNG ist es verborgen.</summary>
        Public Overrides ReadOnly Property IsDenoiseApplicable As Boolean
            Get
                Return Not IsImageSeries
            End Get
        End Property

        Protected Overrides Sub OnDenoiseChanged()
            MyBase.OnDenoiseChanged()
            Me.RaisePropertyChanged(NameOf(HasAdvancedSettings))
            MarkResultOutdated(fullOnly:=True)
        End Sub

        Protected Overrides Sub OnDenoiseAmountChanged()
            MarkResultOutdated(fullOnly:=True)
        End Sub

        Protected Overrides Sub RaiseDenoiseApplicability()
            MyBase.RaiseDenoiseApplicability()
            Me.RaisePropertyChanged(NameOf(HasAdvancedSettings))
        End Sub

        ''' <summary>Laedt eine Aufnahme voll und entrauscht sie mit der Staerke der Reihe (nur im vollen
        ''' Lauf mit Entrauschen). Faellt es bei einer aus, entfaellt der Vermerk im Ergebnis.</summary>
        Private Sub ApplyRunDenoise(path As String, image As LinearDngImage)
            If Not _runDenoiseStrength.HasValue OrElse image Is Nothing Then Return
            If MergeDenoise.Apply(path, image, _runDenoiseStrength.Value, _runDenoiseCancel).Length = 0 Then _runDenoiseFailed = True
        End Sub

        ' ── Automatische Einstellungen als Startrezept (Fahrplan Punkt 1) ──────

        Private _autoStartRecipe As Boolean = True

        ''' <summary>HDR: das Ergebnis oeffnet mit den automatischen Einstellungen des Editors, gemessen
        ''' am Ergebnis; ab Werk an. Der Fokusstapel behaelt das Rezept der Bezugsaufnahme.</summary>
        Public Property AutoStartRecipe As Boolean
            Get
                Return _autoStartRecipe
            End Get
            Set(value As Boolean)
                If _autoStartRecipe = value Then Return
                Me.RaiseAndSetIfChanged(_autoStartRecipe, value)
                Me.RaisePropertyChanged(NameOf(ReferenceHint))
                MarkResultOutdated()
            End Set
        End Property

        ' ── Nachstufen des Fokusstapels (Fahrplan Punkt 4) ──────────────────────

        Private _haloProtection As Boolean = DefaultHaloProtection
        Private _smoothFeaturelessPercent As Double = DefaultSmoothFeaturelessPercent

        ''' <summary>Ab Werk aus der Messung (Plan, Fahrplan Punkt 4 und 13): der Halo-Schutz mit Radius 1
        ''' senkte am Saemling den Anteil ausserhalb der Spanne der Aufnahmen von 13,9 auf 6,25 Prozent bei
        ''' gleicher Schaerfe und aenderte an den uebrigen Reihen wenig.</summary>
        Public Const DefaultHaloProtection As Boolean = True
        ''' <summary>Kleinste Breite (Radius in Punkten) einer Flaeche, die als Halo zurueckgeholt wird; der
        ''' kleinste Wert schuetzt am staerksten und ist fest.</summary>
        Private Const HaloRadius As Integer = 1
        Public Const DefaultSmoothFeaturelessPercent As Double = 30
        ''' <summary>Halo-Schutz eines gespeicherten Arbeitsstands ohne diesen Wert: der Stand entstand, als
        ''' der Schutz ab Werk aus war.</summary>
        Public Const SessionHaloProtectionIfMissing As Boolean = False

        ''' <summary>Fokusstapel: Helligkeiten ausserhalb der Spanne der Aufnahmen (dunkle Ringe, helle
        ''' Saeume an harten Kanten) zurueckholen (FocusStackFinish). Wechsel macht das Ergebnis veraltet.</summary>
        Public Property HaloProtection As Boolean
            Get
                Return _haloProtection
            End Get
            Set(value As Boolean)
                If _haloProtection = value Then Return
                Me.RaiseAndSetIfChanged(_haloProtection, value)
                MarkResultOutdated()
            End Set
        End Property

        ''' <summary>Strukturlose Flaechen glaetten, 0 bis 100 (t = Wert / 100); 0 ist aus.</summary>
        Public Property SmoothFeaturelessPercent As Double
            Get
                Return _smoothFeaturelessPercent
            End Get
            Set(value As Double)
                Dim clamped = Math.Max(0.0, Math.Min(100.0, Math.Round(value)))
                If _smoothFeaturelessPercent = clamped Then Return
                Me.RaiseAndSetIfChanged(_smoothFeaturelessPercent, clamped)
                MarkResultOutdated()
            End Set
        End Property

        ''' <summary>Halos und Glaetten wirken nur bei weichen Uebergaengen des Fokusstapels.</summary>
        Public ReadOnly Property IsFinishVisible As Boolean
            Get
                Return IsFocusStack AndAlso IsPyramidBlend
            End Get
        End Property

        ''' <summary>Steht unter "Erweitert" in den Einstellungen gerade etwas?</summary>
        Public ReadOnly Property HasAdvancedSettings As Boolean
            Get
                Return IsDialogBatchDenoiseModelVisible OrElse IsFinishVisible OrElse IsRawHdr OrElse CanNudgeSelectedShot
            End Get
        End Property

        Friend Function FinishForRun() As FocusStackFinish
            Return New FocusStackFinish With {.HaloRadius = If(_haloProtection, HaloRadius, 0),
                                              .SmoothFeatureless = _smoothFeaturelessPercent / 100.0}
        End Function

        ' ── Zuschnitt auf den gemeinsamen Bereich (Fahrplan Punkt 3) ───────────

        Private _cropToCommon As Boolean = True
        ''' <summary>Der nachgestellte Rahmen in Anteilen des Ergebnisses (0 bis 1); Nothing: der
        ''' gemeinsame Bereich des gezeigten Laufs.</summary>
        Private _cropRect As Avalonia.Rect?

        ''' <summary>Das Ergebnis oeffnet im Editor zugeschnitten auf den Rahmen (ab Werk der groesste
        ''' Bereich, den alle Aufnahmen decken). Nur im Rezept: die Datei behaelt die volle Flaeche, und
        ''' der Zuschnitt laesst sich im Editor wieder aufziehen. Ab Werk an, bei HDR und Fokusstapel;
        ''' ein Wechsel rechnet nichts neu.</summary>
        Public Property CropToCommon As Boolean
            Get
                Return _cropToCommon
            End Get
            Set(value As Boolean)
                If _cropToCommon = value Then Return
                If _isSaving Then
                    Me.RaisePropertyChanged(NameOf(CropToCommon))
                    Return
                End If
                MarkSavedCropChanged()
                Me.RaiseAndSetIfChanged(_cropToCommon, value)
                If _currentCheckpoint IsNot Nothing Then _currentCheckpoint.CropToCommon = value
                If Not value AndAlso _stageTool = MergeStageTool.Crop Then StageTool = MergeStageTool.None
                ' Bei HDR messen Automatik und Entrauschen dann nur im gemeinsamen Bereich: neu rechnen.
                If IsHdr Then MarkResultOutdated()
                RaiseCropChanged()
            End Set
        End Property

        ''' <summary>Das groesste Rechteck, das alle Aufnahmen des gezeigten Laufs decken, in Anteilen des
        ''' Ergebnisses; Nothing ohne Ergebnis oder wenn keine Stelle alle hat.</summary>
        Public ReadOnly Property CommonCropRect As Avalonia.Rect?
            Get
                Dim rect As SkiaSharp.SKRectI? = If(IsFocusStack, _lastStack?.Result?.CommonRect, _lastHdr?.Result?.CommonRect)
                Dim width = If(IsFocusStack, If(_lastStack?.ResultWidth, 0), If(_lastHdr?.ResultWidth, 0))
                Dim height = If(IsFocusStack, If(_lastStack?.ResultHeight, 0), If(_lastHdr?.ResultHeight, 0))
                If Not rect.HasValue OrElse width <= 0 OrElse height <= 0 Then Return Nothing
                Dim r = rect.Value
                Return New Avalonia.Rect(r.Left / CDbl(width), r.Top / CDbl(height), r.Width / CDbl(width), r.Height / CDbl(height))
            End Get
        End Property

        ''' <summary>Der Rahmen, der gilt (nachgestellt oder der gemeinsame Bereich), in Anteilen des
        ''' Ergebnisses; Nothing ohne Ergebnis, ohne Zuschnitt oder wenn er das ganze Bild deckt und das
        ''' Werkzeug nicht offen ist.</summary>
        Public ReadOnly Property CropFrame As Avalonia.Rect?
            Get
                If Not _cropToCommon OrElse Not HasResult Then Return Nothing
                Dim rect = If(_cropRect, CommonCropRect)
                If Not rect.HasValue Then Return Nothing
                If _stageTool <> MergeStageTool.Crop AndAlso IsFullFrame(rect.Value) Then Return Nothing
                Return rect
            End Get
        End Property

        Friend Shared Function IsFullFrame(rect As Avalonia.Rect) As Boolean
            Return rect.X <= 0.0001 AndAlso rect.Y <= 0.0001 AndAlso rect.Right >= 0.9999 AndAlso rect.Bottom >= 0.9999
        End Function

        ''' <summary>Das Werkzeug Zuschnitt: Griffe an Kanten und Ecken, Ziehen im Rahmen verschiebt ihn.</summary>
        Public ReadOnly Property IsCropToolActive As Boolean
            Get
                Return _stageTool = MergeStageTool.Crop
            End Get
        End Property

        Public ReadOnly Property ToggleCropToolCommand As ICommand
        Public ReadOnly Property ResetCropCommand As ICommand

        ''' <summary>Schaltet das Werkzeug; Einschalten schaltet den Zuschnitt mit ein.</summary>
        Private Sub ToggleCropTool()
            If _stageTool = MergeStageTool.Crop Then
                StageTool = MergeStageTool.None
                Return
            End If
            If Not HasResult Then Return
            CropToCommon = True
            StageTool = MergeStageTool.Crop
        End Sub

        ''' <summary>Setzt den Rahmen aus der Buehne (Anteile des Ergebnisses), begrenzt auf das Bild.</summary>
        Public Sub SetCropFrame(rect As Avalonia.Rect)
            Dim left = Math.Max(0.0, Math.Min(1.0, rect.X))
            Dim top = Math.Max(0.0, Math.Min(1.0, rect.Y))
            Dim right = Math.Max(left, Math.Min(1.0, rect.Right))
            Dim bottom = Math.Max(top, Math.Min(1.0, rect.Bottom))
            If right - left <= 0 OrElse bottom - top <= 0 Then Return
            ' Waehrend des Speicherns steht der Zuschnitt fest, der in die Datei geht.
            If _isSaving Then Return
            _cropRect = New Avalonia.Rect(left, top, right - left, bottom - top)
            MarkSavedCropChanged()
            If _currentCheckpoint IsNot Nothing Then _currentCheckpoint.CropRect = _cropRect
            RaiseCropChanged()
        End Sub

        ''' <summary>Der Zuschnitt eines schon gespeicherten Ergebnisses ist anders als in seiner Datei: es
        ''' gilt wieder als ungespeichert, damit Speichern geht und das Verlassen danach fragt. Die
        ''' gespeicherte Datei bleibt, wie sie ist (sie kann inzwischen bearbeitet sein).</summary>
        Private Sub MarkSavedCropChanged()
            If _currentCheckpoint Is Nothing OrElse Not _currentCheckpoint.IsSaved Then Return
            _currentCheckpoint.SavedPath = ""
            SavedPath = ""
            HasUnsavedResult = True
        End Sub

        ''' <summary>Zurueck auf den gemeinsamen Bereich des gezeigten Laufs.</summary>
        Public Sub ResetCropFrame()
            If _isSaving Then Return
            If _cropRect.HasValue Then MarkSavedCropChanged()
            _cropRect = Nothing
            If _currentCheckpoint IsNot Nothing Then _currentCheckpoint.CropRect = Nothing
            RaiseCropChanged()
        End Sub

        ''' <summary>Groesse des Rahmens und sein Anteil an der Flaeche, leer ohne Zuschnitt.</summary>
        Public ReadOnly Property CropText As String
            Get
                Dim pixel = CropPixelRect()
                If Not pixel.HasValue OrElse _resultPixelWidth <= 0 OrElse _resultPixelHeight <= 0 Then Return ""
                Dim share = 100.0 * pixel.Value.Width * pixel.Value.Height / (CDbl(_resultPixelWidth) * _resultPixelHeight)
                Return String.Format(LocalizationService.T("Zuschnitt {0} x {1} Punkte, {2} Prozent der Fläche"),
                                     pixel.Value.Width, pixel.Value.Height, Math.Floor(share).ToString(CultureInfo.CurrentCulture))
            End Get
        End Property

        Public ReadOnly Property HasCropText As Boolean
            Get
                Return CropText.Length > 0
            End Get
        End Property

        ''' <summary>Der Rahmen in Punkten des Ergebnisses, Nothing ohne Zuschnitt oder wenn er alles deckt.</summary>
        Friend Function CropPixelRect() As SkiaSharp.SKRectI?
            If Not _cropToCommon OrElse Not HasResult OrElse _resultPixelWidth <= 0 OrElse _resultPixelHeight <= 0 Then Return Nothing
            Dim rect = If(_cropRect, CommonCropRect)
            If Not rect.HasValue Then Return Nothing
            Dim r = rect.Value
            Dim left = CInt(Math.Round(r.X * _resultPixelWidth))
            Dim top = CInt(Math.Round(r.Y * _resultPixelHeight))
            Dim right = Math.Max(left + 1, Math.Min(_resultPixelWidth, CInt(Math.Round(r.Right * _resultPixelWidth))))
            Dim bottom = Math.Max(top + 1, Math.Min(_resultPixelHeight, CInt(Math.Round(r.Bottom * _resultPixelHeight))))
            Dim pixel As New SkiaSharp.SKRectI(left, top, right, bottom)
            If MergeCommonCrop.IsFull(pixel, _resultPixelWidth, _resultPixelHeight) Then Return Nothing
            Return pixel
        End Function

        ''' <summary>Das Startrezept fuers Speichern mit dem Zuschnitt (MergeCommonCrop.WithCrop), am
        ''' Rand der Entwicklung (Sensorrand, Format der Kamera) des Ergebnisses gemessen. Ein fertiges
        ''' Bild (TIFF aus einer Bildreihe) bekommt ein neutrales Rezept nur mit dem Zuschnitt.</summary>
        Friend Shared Function StartRecipeWithCrop(start As ImageAdjustments, resultPath As String, crop As SkiaSharp.SKRectI,
                                                   width As Integer, height As Integer) As ImageAdjustments
            Dim isRaw = RawPreviewService.IsCameraRaw(resultPath)
            Dim edge As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)? = Nothing
            If isRaw Then
                Dim effective = If(start, ImageAdjustments.ForUneditedRaw(resultPath))
                edge = RawDecodeService.SensorEdgeCropFor(resultPath, ImageProcessor.LensChoiceFrom(effective))
            End If
            Return MergeCommonCrop.WithCrop(start, Function() If(isRaw, ImageAdjustments.ForUneditedRaw(resultPath), New ImageAdjustments()),
                                            crop, width, height, edge)
        End Function

        Private Sub RaiseCropChanged()
            Me.RaisePropertyChanged(NameOf(CommonCropRect))
            Me.RaisePropertyChanged(NameOf(CropFrame))
            Me.RaisePropertyChanged(NameOf(CropText))
            Me.RaisePropertyChanged(NameOf(HasCropText))
        End Sub

        ' ── Bereich fuer die Ausrichtung (Fahrplan Punkt 8, Teilschritt 3b) ────

        ''' <summary>Der Bereich in Anteilen der Bezugsaufnahme; der Wert ohne Angaben heisst das ganze Bild.</summary>
        Private _alignmentRegion As MergeAlignmentRegion

        ''' <summary>Der Bereich, der fuer den naechsten Lauf gilt.</summary>
        Public ReadOnly Property AlignmentRegion As MergeAlignmentRegion
            Get
                Return _alignmentRegion
            End Get
        End Property

        ''' <summary>Ist ein Bereich gesetzt (nicht das ganze Bild)?</summary>
        Public ReadOnly Property HasAlignmentRegion As Boolean
            Get
                Return Not _alignmentRegion.IsWhole
            End Get
        End Property

        ''' <summary>Das Werkzeug Ausrichtungsbereich: der Rahmen des Zuschnitts mit Griffen.</summary>
        Public ReadOnly Property IsAlignmentRegionToolActive As Boolean
            Get
                Return _stageTool = MergeStageTool.AlignmentRegion
            End Get
        End Property

        ''' <summary>Der Rahmen auf der Buehne in Anteilen des Bildes: im Werkzeug der Bereich oder das
        ''' ganze Bild, ausserhalb nur ein gesetzter Bereich (als Kante); sonst Nothing.</summary>
        Public ReadOnly Property AlignmentRegionFrame As Avalonia.Rect?
            Get
                Dim r = _alignmentRegion
                If Not r.IsWhole Then Return New Avalonia.Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)
                If _stageTool = MergeStageTool.AlignmentRegion Then Return New Avalonia.Rect(0, 0, 1, 1)
                Return Nothing
            End Get
        End Property

        Public ReadOnly Property ToggleAlignmentRegionToolCommand As ICommand
        Public ReadOnly Property ResetAlignmentRegionCommand As ICommand

        ''' <summary>Schaltet das Werkzeug; es braucht ein Bild auf der Buehne (Aufnahme oder Ergebnis).</summary>
        Private Sub ToggleAlignmentRegionTool()
            If _stageTool = MergeStageTool.AlignmentRegion Then
                StageTool = MergeStageTool.None
                Return
            End If
            If ShotBitmap Is Nothing AndAlso ResultBitmap Is Nothing Then Return
            StageTool = MergeStageTool.AlignmentRegion
        End Sub

        ''' <summary>Setzt den Bereich aus der Buehne (Anteile des Bildes), begrenzt auf das Bild. Ein
        ''' anderer Bereich macht das Ergebnis veraltet; gemerkte Ausrichtungen gelten nur fuer den
        ''' Bereich, mit dem sie gefunden wurden (KnownHdrAlignments, KnownStackPairs).</summary>
        Public Sub SetAlignmentRegion(rect As Avalonia.Rect)
            Dim region As New MergeAlignmentRegion(rect.X, rect.Y, rect.Right, rect.Bottom)
            If region.Right - region.Left <= 0 OrElse region.Bottom - region.Top <= 0 Then Return
            ApplyAlignmentRegion(region)
        End Sub

        ''' <summary>Zurueck auf das ganze Bild.</summary>
        Public Sub ResetAlignmentRegion()
            ApplyAlignmentRegion(New MergeAlignmentRegion())
        End Sub

        Private Sub ApplyAlignmentRegion(region As MergeAlignmentRegion)
            If region.SameAs(_alignmentRegion) Then
                ' Gleich fuer die Ausrichtung; im Werkzeug trotzdem dem Zug folgen.
                _alignmentRegion = region
                RaiseAlignmentRegionChanged()
                Return
            End If
            _alignmentRegion = region
            RaiseAlignmentRegionChanged()
            MarkResultOutdated(fullOnly:=True)
            SchedulePreviewRefresh()
        End Sub

        ''' <summary>Groesse des Bereichs in Punkten der Bezugsaufnahme und sein Anteil an der Flaeche;
        ''' leer ohne Bereich.</summary>
        Public ReadOnly Property AlignmentRegionText As String
            Get
                Dim pixel = AlignmentRegionPixels()
                If Not pixel.HasValue Then Return ""
                Dim size = ReferencePixelSize()
                Dim share = 100.0 * pixel.Value.Width * pixel.Value.Height / (CDbl(size.Width) * size.Height)
                Return String.Format(LocalizationService.T("Ausrichtungsbereich {0} x {1} Punkte, {2} Prozent der Fläche"),
                                     pixel.Value.Width, pixel.Value.Height, Math.Floor(share).ToString(CultureInfo.CurrentCulture))
            End Get
        End Property

        ''' <summary>Der Bereich in Punkten der Bezugsaufnahme (Breite und Hoehe), Nothing ohne Bereich
        ''' oder ohne bekannte Groesse.</summary>
        Friend Function AlignmentRegionPixels() As (Width As Integer, Height As Integer)?
            If _alignmentRegion.IsWhole Then Return Nothing
            Dim size = ReferencePixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return Nothing
            Dim rect = _alignmentRegion.PixelRect(size.Width, size.Height)
            Return (rect.X1 - rect.X0, rect.Y1 - rect.Y0)
        End Function

        ''' <summary>Breite und Hoehe des Bildes in vollen Punkten, auf dem der Rahmen des offenen Werkzeugs
        ''' liegt: das Ergebnis beim Zuschnitt, die Bezugsaufnahme beim Bereich fuer die Ausrichtung.
        ''' Daraus rechnet die Buehne einen Bildpunkt als Untergrenze des Rahmens.</summary>
        Friend Function ActiveFramePixelSize() As (Width As Integer, Height As Integer)
            If IsAlignmentRegionToolActive Then Return ReferencePixelSize()
            Return (_resultPixelWidth, _resultPixelHeight)
        End Function

        ''' <summary>Breite und Hoehe der Bezugsaufnahme in vollen Punkten (aus den Quellen).</summary>
        Private Function ReferencePixelSize() As (Width As Integer, Height As Integer)
            Dim source = Rows.FirstOrDefault(Function(r) r.IsReference)?.Source
            If source Is Nothing Then Return (0, 0)
            Return (source.Width, source.Height)
        End Function

        Private Sub RaiseAlignmentRegionChanged()
            Me.RaisePropertyChanged(NameOf(AlignmentRegion))
            Me.RaisePropertyChanged(NameOf(HasAlignmentRegion))
            Me.RaisePropertyChanged(NameOf(AlignmentRegionFrame))
            Me.RaisePropertyChanged(NameOf(AlignmentRegionText))
        End Sub

        ' ── Vorpruefung ───────────────────────────────────────────────────────

        ''' <summary>Geister entfernen an oder aus; an heisst die Stufe mittel.</summary>
        Public Property RemoveGhosts As Boolean
            Get
                Return _ghostLevel <> MergeGhostLevel.Off
            End Get
            Set(value As Boolean)
                If value = RemoveGhosts Then Return
                GhostLevel = If(value, MergeGhostLevel.Medium, MergeGhostLevel.Off)
            End Set
        End Property

        ''' <summary>Wie streng bewegte Bereiche erkannt werden (Fahrplan Punkt 2).</summary>
        Public Property GhostLevel As MergeGhostLevel
            Get
                Return _ghostLevel
            End Get
            Set(value As MergeGhostLevel)
                If value = _ghostLevel Then Return
                Me.RaiseAndSetIfChanged(_ghostLevel, value)
                Me.RaisePropertyChanged(NameOf(RemoveGhosts))
                Me.RaisePropertyChanged(NameOf(GhostLevelIndex))
                Me.RaisePropertyChanged(NameOf(IsGhostBaseVisible))
                MarkResultOutdated()
            End Set
        End Property

        ''' <summary>Die Stufen in der Auswahl, in der Reihenfolge von <see cref="MergeGhostLevel"/>.</summary>
        Public ReadOnly Property GhostLevelOptions As IReadOnlyList(Of String)
            Get
                Return New String() {LocalizationService.T("Aus"), LocalizationService.T("Schwach"), LocalizationService.T("Mittelstark"), LocalizationService.T("Stark")}
            End Get
        End Property

        Public Property GhostLevelIndex As Integer
            Get
                Return CInt(_ghostLevel)
            End Get
            Set(value As Integer)
                If value < 0 OrElse value > CInt(MergeGhostLevel.High) Then Return
                GhostLevel = CType(value, MergeGhostLevel)
            End Set
        End Property

        ''' <summary>Das Basisbild fuer bewegte Bereiche (nur HDR): dort zeigt das Ergebnis diese Aufnahme;
        ''' leer heisst die Bezugsaufnahme. Belichtung und Rezept bleiben bei der Bezugsaufnahme.</summary>
        Public Property GhostBasePath As String
            Get
                Return _ghostBasePath
            End Get
            Set(value As String)
                value = If(value, "")
                If String.Equals(value, _ghostBasePath, StringComparison.Ordinal) Then Return
                _ghostBasePath = value
                Me.RaisePropertyChanged(NameOf(GhostBasePath))
                Me.RaisePropertyChanged(NameOf(GhostBaseIndex))
                MarkResultOutdated()
            End Set
        End Property

        ''' <summary>Die Auswahl des Basisbilds: zuerst "Bezugsaufnahme", dann jede Aufnahme mit Nummer.</summary>
        Public ReadOnly Property GhostBaseOptions As IReadOnlyList(Of String)
            Get
                Dim list As New List(Of String) From {LocalizationService.T("Bezugsaufnahme")}
                For Each row In Rows
                    list.Add(row.NumberText & "  " & row.FileName)
                Next
                Return list
            End Get
        End Property

        Public Property GhostBaseIndex As Integer
            Get
                If _ghostBasePath.Length = 0 Then Return 0
                Dim index = Rows.ToList().FindIndex(Function(r) String.Equals(r.Source.Path, _ghostBasePath, StringComparison.Ordinal))
                Return If(index < 0, 0, index + 1)
            End Get
            Set(value As Integer)
                If value <= 0 OrElse value > Rows.Count Then
                    GhostBasePath = ""
                Else
                    GhostBasePath = Rows(value - 1).Source.Path
                End If
            End Set
        End Property

        ''' <summary>Die Auswahl des Basisbilds zeigt sich bei HDR mit Geister entfernen.</summary>
        Public ReadOnly Property IsGhostBaseVisible As Boolean
            Get
                Return IsHdr AndAlso _ghostLevel <> MergeGhostLevel.Off
            End Get
        End Property

        ''' <summary>Der Pfad des Basisbilds fuer einen Lauf: nur, wenn es mitrechnet und nicht die
        ''' Bezugsaufnahme ist; sonst leer.</summary>
        Private Function GhostBaseForRun(paths As IReadOnlyList(Of String), reference As String) As String
            If _ghostBasePath.Length = 0 OrElse String.Equals(_ghostBasePath, reference, StringComparison.Ordinal) Then Return ""
            Return If(paths.Contains(_ghostBasePath), _ghostBasePath, "")
        End Function

        ''' <summary>Was zusammengefuegt wird: Zahl, Kamera, Masse.</summary>
        Public Property SummaryText As String
            Get
                Return _summaryText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_summaryText, If(value, ""))
            End Set
        End Property

        ''' <summary>Warum es nicht geht (andere Kamera, andere Masse, nicht lesbar); leer, wenn es geht.</summary>
        Public Property ProblemText As String
            Get
                Return _problemText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_problemText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasProblem))
                Me.RaisePropertyChanged(NameOf(CanMerge))
            End Set
        End Property

        Public ReadOnly Property HasProblem As Boolean
            Get
                Return _problemText.Length > 0
            End Get
        End Property

        Public Property MemoryText As String
            Get
                Return _memoryText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_memoryText, If(value, ""))
            End Set
        End Property

        ''' <summary>Hinweise, die den Lauf nicht verhindern: knapper Speicher, abgeschnittenes Licht.</summary>
        Public Property WarningText As String
            Get
                Return _warningText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_warningText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasWarning))
            End Set
        End Property

        Public ReadOnly Property HasWarning As Boolean
            Get
                Return _warningText.Length > 0
            End Get
        End Property

        ''' <summary>Der Name, unter dem "Speichern" das Ergebnis ablegen wird. Gerechnet beim Lesen,
        ''' damit ein inzwischen belegter Name schon nummeriert erscheint.</summary>
        Public ReadOnly Property TargetText As String
            Get
                If _firstSource.Length = 0 Then Return ""
                Return String.Format(LocalizationService.T("Ziel: {0}"), Path.GetFileName(HdrMergeService.TargetPathFor(_firstSource, FileSuffix, ResultExtension)))
            End Get
        End Property

        ''' <summary>Eine Reihe aus fertigen Bildern (TIFF, JPEG, PNG): das Ergebnis wird ein TIFF
        ''' (FocusStackImageInput); bei HDR ist es die Belichtungsverschmelzung (ExposureFusion).</summary>
        Public ReadOnly Property IsImageSeries As Boolean
            Get
                Return _check IsNot Nothing AndAlso _check.IsImageSeries
            End Get
        End Property

        ''' <summary>HDR aus RAW: nur dort gibt es Kopfraum und das Startrezept der Automatik.</summary>
        Public ReadOnly Property IsRawHdr As Boolean
            Get
                Return IsHdr AndAlso Not IsImageSeries
            End Get
        End Property

        ''' <summary>Die Endung des Ergebnisses: ".tif" aus fertigen Bildern, sonst ".dng".</summary>
        Private ReadOnly Property ResultExtension As String
            Get
                Return If(IsImageSeries, FocusStackImageInput.ResultExtension, ".dng")
            End Get
        End Property

        ''' <summary>Laedt eine Aufnahme voll fuer den Kern: eine RAW als Kamera-RGB, ein fertiges Bild in
        ''' den Werten seiner Datei (FocusStackImageInput). Nothing, wenn sie sich nicht lesen laesst; fehlt
        ''' nur der Speicher, eine OutOfMemoryException, damit der Lauf den Mangel nennt.</summary>
        Private Function DecodeFrame(path As String, Optional keepForDenoise As Boolean = False) As LinearDngImage
            Dim forChecks = SeriesLoaderForChecks.Value
            If forChecks IsNot Nothing Then Return forChecks(path)
            If IsImageSeries Then Return FocusStackImageInput.LoadValues(path, throwWithoutMemory:=True)
            Return RawDecodeService.DecodeCameraRgb(path, throwWithoutMemory:=True, keepForDenoise:=keepForDenoise, sensorLevels:=IsHdr)
        End Function

        Private ReadOnly Property FileSuffix As String
            Get
                Return If(IsFocusStack, FocusStackService.FileSuffix, HdrMergeService.FileSuffix)
            End Get
        End Property

        Public ReadOnly Property CanMerge As Boolean
            Get
                Return Not _isRunning AndAlso Not _isSaving AndAlso _check IsNot Nothing AndAlso _check.CanMerge AndAlso
                       Rows.Any(Function(r) r.IsReference) AndAlso _firstSource.Length > 0 AndAlso
                       Rows.Where(Function(r) r.IsIncluded).Count() >= 2
            End Get
        End Property

        ' ── Lauf ──────────────────────────────────────────────────────────────

        Public Property IsRunning As Boolean
            Get
                Return _isRunning
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isRunning, value)
                Me.RaisePropertyChanged(NameOf(CanMerge))
                Me.RaisePropertyChanged(NameOf(CanSave))
                Me.RaisePropertyChanged(NameOf(IsMergeNextStep))
                Me.RaisePropertyChanged(NameOf(CanExportLayers))
                Me.RaisePropertyChanged(NameOf(CanOpenInEditor))
                RaiseDifferenceState()
                Me.RaisePropertyChanged(NameOf(IsIdle))
                Me.RaisePropertyChanged(NameOf(IsResultPlaceholderVisible))
                RaiseNudgeChanged()
            End Set
        End Property

        ''' <summary>Gibt der laufende Auftrag Ebenen aus? Er meldet keinen Anteil, der Balken laeuft
        ''' dann durch.</summary>
        Public Property IsExportingLayers As Boolean
            Get
                Return _isExportingLayers
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isExportingLayers, value)
            End Set
        End Property

        ''' <summary>Wird gerade ein Ergebnis abgelegt? Bis dahin beginnen kein Lauf, keine Ebenenausgabe
        ''' und kein zweites Speichern, und kein anderer Zwischenstand kommt nach rechts.</summary>
        Public Property IsSaving As Boolean
            Get
                Return _isSaving
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isSaving, value)
                Me.RaisePropertyChanged(NameOf(CanMerge))
                Me.RaisePropertyChanged(NameOf(CanSave))
                Me.RaisePropertyChanged(NameOf(IsMergeNextStep))
                Me.RaisePropertyChanged(NameOf(CanExportLayers))
                Me.RaisePropertyChanged(NameOf(CanOpenInEditor))
            End Set
        End Property

        ''' <summary>Gegenteil von <see cref="IsRunning"/>, fuer Liste und Optionen, die waehrend des
        ''' Laufs gesperrt sind.</summary>
        Public ReadOnly Property IsIdle As Boolean
            Get
                Return Not _isRunning
            End Get
        End Property

        ''' <summary>Die Zeile des Fortschritts in der Ansicht: "Aufnahme k von n lesen" und so weiter.</summary>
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

        ''' <summary>Was zuletzt geschah: gespeichert, abgebrochen, gescheitert.</summary>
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

        ' ── Buehne ────────────────────────────────────────────────────────────

        Public Property SelectedRow As MergeShotRow
            Get
                Return _selectedRow
            End Get
            Set(value As MergeShotRow)
                If _selectedRow Is value Then Return
                Me.RaiseAndSetIfChanged(_selectedRow, value)
                Me.RaisePropertyChanged(NameOf(SelectedShotRow))
                Me.RaisePropertyChanged(NameOf(IsResultSourceSelected))
                For Each checkpoint In Checkpoints
                    checkpoint.IsBrushSource = value IsNot Nothing AndAlso checkpoint.SourceRow Is value
                Next
                Me.RaisePropertyChanged(NameOf(ShotCaption))
                Me.RaisePropertyChanged(NameOf(StageCaption))
                RaiseSelectedMaskChanged()
                RefreshMaskComponentRows()
                RaiseGradientSettingsChanged()
                UpdateMaskOverlay()
                RaiseNudgeChanged()
                Dim ignored = LoadShotPreviewAsync(value)
                UpdateOriginSolo()
                PrefetchShotGuide()
            End Set
        End Property

        ''' <summary>Die Wahl in der Liste der Aufnahmen: wie <see cref="SelectedRow"/>, aber ohne die
        ''' Zeile eines frueheren Ergebnisses (sie steht nicht in der Liste). Waehrend eine solche Quelle
        ''' gewaehlt ist, zeigt die Liste keine Wahl, und das Leeren durch die Liste aendert nichts.</summary>
        Public Property SelectedShotRow As MergeShotRow
            Get
                Return If(_selectedRow IsNot Nothing AndAlso _selectedRow.IsResultSource, Nothing, _selectedRow)
            End Get
            Set(value As MergeShotRow)
                If value Is Nothing AndAlso _selectedRow IsNot Nothing AndAlso _selectedRow.IsResultSource Then Return
                SelectedRow = value
            End Set
        End Property

        ''' <summary>Ist ein frueheres Ergebnis als Pinselquelle gewaehlt statt einer Aufnahme?</summary>
        Public ReadOnly Property IsResultSourceSelected As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.IsResultSource
            End Get
        End Property

        ''' <summary>Die gewaehlte Aufnahme links, bei HDR auf die Helligkeit der Bezugsaufnahme gebracht.</summary>
        Public Property ShotBitmap As Bitmap
            Get
                Return _shotBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_shotBitmap, value)
                RaiseStageChanged()
            End Set
        End Property

        Public Property IsShotLoading As Boolean
            Get
                Return _isShotLoading
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isShotLoading, value)
                RaiseStageChanged()
            End Set
        End Property

        Public ReadOnly Property ShotCaption As String
            Get
                Dim row = _selectedRow
                If row Is Nothing Then Return ""
                If row.IsResultSource Then Return String.Format(LocalizationService.T("{0} als Pinselquelle"), row.ResultSource.Title)
                If _showDifference Then
                    Return String.Format(LocalizationService.T("Aufnahme {0}: Differenz zur Bezugsaufnahme"), row.NumberText)
                End If
                If IsHdr AndAlso Math.Abs(row.PreviewExposureOffset) > 0.05 Then
                    Return String.Format(LocalizationService.T("Aufnahme {0}: {1}, auf die Bezugsaufnahme belichtet"), row.NumberText, row.FileName)
                End If
                Return String.Format(LocalizationService.T("Aufnahme {0}: {1}"), row.NumberText, row.FileName)
            End Get
        End Property

        ''' <summary>Das Ergebnis rechts, gerechnet aus der Datei im Zwischenordner mit dem Startrezept,
        ''' also so, wie es nach dem Speichern als Kachel und im Editor erscheint.</summary>
        Public Property ResultBitmap As Bitmap
            Get
                Return _resultBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_resultBitmap, value)
                RaiseStageChanged()
                Me.RaisePropertyChanged(NameOf(HasResult))
                Me.RaisePropertyChanged(NameOf(IsResultPlaceholderVisible))
                RaiseNudgeChanged()
            End Set
        End Property

        Public ReadOnly Property HasResult As Boolean
            Get
                Return _resultBitmap IsNot Nothing
            End Get
        End Property

        ''' <summary>Der Hinweis auf der leeren Ergebnisseite, solange nichts gerechnet wird.</summary>
        Public ReadOnly Property IsResultPlaceholderVisible As Boolean
            Get
                Return _resultBitmap Is Nothing AndAlso _shotBitmap Is Nothing AndAlso Not _isRunning AndAlso Not _isShotLoading
            End Get
        End Property

        ''' <summary>Masse der Ergebnisflaeche in Punkten. Eigene Werte, nicht die der Bezugsaufnahme.</summary>
        Public Property ResultPixelWidth As Integer
            Get
                Return _resultPixelWidth
            End Get
            Private Set(value As Integer)
                Me.RaiseAndSetIfChanged(_resultPixelWidth, value)
                Me.RaisePropertyChanged(NameOf(ResultCaption))
                Me.RaisePropertyChanged(NameOf(StageCaption))
            End Set
        End Property

        Public Property ResultPixelHeight As Integer
            Get
                Return _resultPixelHeight
            End Get
            Private Set(value As Integer)
                Me.RaiseAndSetIfChanged(_resultPixelHeight, value)
                Me.RaisePropertyChanged(NameOf(ResultCaption))
                Me.RaisePropertyChanged(NameOf(StageCaption))
            End Set
        End Property

        Public ReadOnly Property ResultCaption As String
            Get
                If _resultPixelWidth <= 0 OrElse _resultPixelHeight <= 0 Then Return LocalizationService.T("Ergebnis")
                If _isPreviewResult Then Return String.Format(LocalizationService.T("Vorschau, {0} x {1} Punkte"), _resultPixelWidth, _resultPixelHeight)
                Return String.Format(LocalizationService.T("Ergebnis, {0} x {1} Punkte"), _resultPixelWidth, _resultPixelHeight)
            End Get
        End Property

        ''' <summary>Was der Lauf zu sagen hat: unsichere Ausrichtung, schmaler gemeinsamer Bereich.</summary>
        Public Property ResultNoteText As String
            Get
                Return _resultNoteText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_resultNoteText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasResultNote))
            End Set
        End Property

        Public ReadOnly Property HasResultNote As Boolean
            Get
                Return _resultNoteText.Length > 0
            End Get
        End Property

        ''' <summary>Ein gerechnetes Ergebnis, das noch nicht gespeichert ist.</summary>
        Public Property HasUnsavedResult As Boolean
            Get
                Return _hasUnsavedResult
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_hasUnsavedResult, value)
                Me.RaisePropertyChanged(NameOf(CanSave))
                Me.RaisePropertyChanged(NameOf(IsMergeNextStep))
                Me.RaisePropertyChanged(NameOf(CanExportLayers))
                Me.RaisePropertyChanged(NameOf(CanOpenInEditor))
                RaiseDifferenceState()
            End Set
        End Property

        Public ReadOnly Property CanSave As Boolean
            Get
                Return _hasUnsavedResult AndAlso Not _isRunning AndAlso Not _isSaving AndAlso Not _isPreviewResult AndAlso _workResultPath.Length > 0
            End Get
        End Property

        ''' <summary>Welcher Knopf der Kopfleiste als naechster Schritt hervorgehoben ist: Zusammenfuegen, bis
        ''' ein volles, ungespeichertes Ergebnis da ist, dann Speichern.</summary>
        Public ReadOnly Property IsMergeNextStep As Boolean
            Get
                Return Not CanSave AndAlso Not _isSaving
            End Get
        End Property

        ''' <summary>In den Editor geht ein volles Ergebnis: ein ungespeichertes wird vorher abgelegt, ein
        ''' gespeichertes muss noch da sein.</summary>
        Public ReadOnly Property CanOpenInEditor As Boolean
            Get
                If CanSave Then Return True
                Return Not _isRunning AndAlso Not _isSaving AndAlso Not _isPreviewResult AndAlso CurrentSavedPath().Length > 0
            End Get
        End Property

        ''' <summary>Die Datei zu dem Ergebnis rechts, leer ohne oder wenn sie nicht mehr da ist.</summary>
        Private Function CurrentSavedPath() As String
            Dim path = If(_currentCheckpoint?.SavedPath, "")
            Return If(path.Length > 0 AndAlso File.Exists(path), path, "")
        End Function

        ''' <summary>Ebenen ausgeben geht mit einem vollen Ergebnis, auch nach dem Speichern, und braucht die
        ''' gefundenen Abbildungen (nach dem Wiederoeffnen aus dem Arbeitsstand, sonst erst nach neuem Lauf).</summary>
        Public ReadOnly Property CanExportLayers As Boolean
            Get
                Dim frames = If(IsFocusStack, _lastStack?.Result?.Frames?.Count, _lastHdr?.Result?.Frames?.Count)
                Return Not _isRunning AndAlso Not _isSaving AndAlso Not _isPreviewResult AndAlso _workResultPath.Length > 0 AndAlso File.Exists(_workResultPath) AndAlso
                       If(frames, 0) > 0
            End Get
        End Property

        Private _exportResultLayer As Boolean = True

        ''' <summary>Das Ergebnis als oberste Ebene mitgeben (ab Werk an).</summary>
        Public Property ExportResultLayer As Boolean
            Get
                Return _exportResultLayer
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_exportResultLayer, value)
            End Set
        End Property

        ''' <summary>Die zuletzt gespeicherte Datei, leer ohne.</summary>
        Public Property SavedPath As String
            Get
                Return _savedPath
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_savedPath, If(value, ""))
            End Set
        End Property

        ' ── Werkzeuge und Aufteilung ──────────────────────────────────────────

        ' ── Vergleich (wie im Editor) ─────────────────────────────────────────
        ' Eine Buehne: Nachher das Ergebnis, Vorher die gewaehlte, ausgerichtete Aufnahme links des
        ' Teilers (Controls/CompareSplitter). Der Wechsel der Ansicht ist weg (Entscheidung 2026-12-21).

        Private _showCompare As Boolean = True
        Private _comparePosition As Double = 0.5

        Public ReadOnly Property ToggleCompareCommand As ICommand

        ''' <summary>Vergleich an (ab Werk): mit Ergebnis steht links des Teilers die Aufnahme.</summary>
        Public Property ShowCompare As Boolean
            Get
                Return _showCompare
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_showCompare, value)
                RaiseStageChanged()
            End Set
        End Property

        Private _holdShot As Boolean

        ''' <summary>Solange X gehalten wird (Fahrplan Punkt 11a): die gewaehlte Aufnahme allein statt
        ''' des Ergebnisses, ohne Teiler; beim Loslassen wieder wie vorher.</summary>
        Public Property HoldShot As Boolean
            Get
                Return _holdShot
            End Get
            Set(value As Boolean)
                If _holdShot = value Then Return
                Me.RaiseAndSetIfChanged(_holdShot, value)
                RaiseStageChanged()
            End Set
        End Property

        ''' <summary>Lage des Teilers als Anteil der Bildbreite, 0 bis 1; geklemmt setzt sie die Ansicht.</summary>
        Public Property ComparePosition As Double
            Get
                Return _comparePosition
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_comparePosition, Math.Max(0.0, Math.Min(1.0, If(Double.IsNaN(value), 0.5, value))))
            End Set
        End Property

        ''' <summary>Steht gerade ein Vergleich (Ergebnis und Aufnahme da, Vergleich an)?</summary>
        Public ReadOnly Property IsComparing As Boolean
            Get
                Return _showCompare AndAlso Not _holdShot AndAlso _resultBitmap IsNot Nothing AndAlso _shotBitmap IsNot Nothing
            End Get
        End Property

        ''' <summary>Die Aufnahme ist zu sehen: allein ohne Ergebnis oder solange X gehalten wird, sonst
        ''' links des Teilers.</summary>
        Public ReadOnly Property IsBeforeLayerVisible As Boolean
            Get
                Return _shotBitmap IsNot Nothing AndAlso (_resultBitmap Is Nothing OrElse _showCompare OrElse _holdShot)
            End Get
        End Property

        ''' <summary>Die Zeile ueber der Buehne: mit Vergleich beide Namen, sonst der des Gezeigten.</summary>
        Public ReadOnly Property StageCaption As String
            Get
                If _resultBitmap Is Nothing OrElse (_holdShot AndAlso _shotBitmap IsNot Nothing) Then Return ShotCaption
                If IsComparing Then Return ShotCaption & "  |  " & ResultCaption
                Return ResultCaption
            End Get
        End Property

        Friend Sub RaiseStageChanged()
            Me.RaisePropertyChanged(NameOf(IsComparing))
            Me.RaisePropertyChanged(NameOf(IsBeforeLayerVisible))
            Me.RaisePropertyChanged(NameOf(StageCaption))
            Me.RaisePropertyChanged(NameOf(IsResultPlaceholderVisible))
        End Sub

        ' ── Oeffnen ───────────────────────────────────────────────────────────

        ''' <summary>Belegt die Arbeitsflaeche mit den Aufnahmen: Vorpruefung (Kamera, Masse, Speicher),
        ''' Liste mit Bezugsaufnahme (Vorgabe die mittlere Stufe bzw. Aufnahme), Ziel. Ein voriges
        ''' Ergebnis wird verworfen; die Rueckfrage dazu stellt der Aufrufer.</summary>
        ''' <param name="paths">Die lokalen Pfade der Aufnahmen, HDR nach Namen, Fokusstapel in der
        ''' Reihenfolge der Aufnahme.</param>
        ''' <param name="firstSource">Die Quelle, neben der das Ergebnis entsteht, leer, wenn es keinen
        ''' lokalen Ort gibt.</param>
        ''' <returns>False, wenn inzwischen eine andere Reihe geladen wird; dann gilt die.</returns>
        Friend Async Function LoadAsync(kind As MergeKind, paths As List(Of String), firstSource As String) As Task(Of Boolean)
            DiscardAll()
            Dim generation = _loadGeneration
            ' Bis die neue Reihe geprueft ist, laesst sich nichts rechnen, auch nicht die alte Liste.
            _check = Nothing
            Me.RaisePropertyChanged(NameOf(CanMerge))
            _kind = kind
            _paths = If(paths, New List(Of String)()).ToList()
            _firstSource = If(firstSource, "")
            Dim focusStack = kind = MergeKind.FocusStack
            Dim check = Await Task.Run(Function() CheckSeries(kind, _paths))
            If generation <> _loadGeneration Then Return False
            _check = check
            For Each oldRow In Rows
                oldRow.EdgeGuide?.Dispose()
                oldRow.EdgeGuide = Nothing
            Next
            Rows.Clear()
            ClearShotCache()
            SyncLock _previewFramesLock
                _previewFrames.Clear()
            End SyncLock
            _fullHdr.Clear()
            _fullStack.Clear()
            _fullReference = ""
            _fullRegion = New MergeAlignmentRegion()
            _alignmentRegion = New MergeAlignmentRegion()
            _maskUndo.Clear()
            StageTool = MergeStageTool.None
            RaiseAlignmentRegionChanged()
            BlendMethod = FocusBlendMethod.Pyramid
            MaskOverlayBitmap = Nothing
            ShotBitmap = Nothing
            Dim number = 1
            For Each source In check.Sources
                Rows.Add(New MergeShotRow(source, number, AddressOf OnReferenceChosen, AddressOf OnIncludedChanged))
                number += 1
            Next
            For i = 0 To Rows.Count - 1
                Rows(i).MarkColor = MarkColorFor(i, Rows.Count)
            Next
            If Rows.Count > 0 Then Rows(Math.Min(check.DefaultReference, Rows.Count - 1)).SetReferenceQuietly(True)
            ResetRunSettings()
            ' Ab Werk: bei HDR an, beim Fokusstapel aus (nach der Messung im Plan ZUSAMMENFUEGEN.md: am Saemling griff die Maske auf zwei Dritteln der Flaeche, weil sich
            ' die Unschaerfe von Aufnahme zu Aufnahme aendert, und das Ergebnis verlor ein Viertel der
            ' Schaerfe). Zurueckgeholte Zwischenstaende behalten ihren Wert.
            GhostLevel = DefaultGhostLevelFor(kind, check.IsImageSeries)
            GhostBasePath = ""
            Me.RaisePropertyChanged(NameOf(GhostBaseOptions))
            Me.RaisePropertyChanged(NameOf(GhostBaseIndex))
            Me.RaisePropertyChanged(NameOf(IsGhostBaseVisible))
            ShowCompare = True
            ComparePosition = 0.5
            ResetView()
            StatusText = ""
            SavedPath = ""
            ProgressText = ""
            ProgressPercent = 0

            Dim problems As New List(Of String)()
            For Each unreadable In check.Unsupported
                problems.Add(String.Format(If(focusStack OrElse Not RawPreviewService.IsCameraRaw(unreadable), LocalizationService.T("Nicht lesbar: {0}"), LocalizationService.T("Nicht als RAW lesbar: {0}")), Path.GetFileName(unreadable)))
            Next
            If check.MixedKinds Then
                problems.Add(LocalizationService.T("RAW und fertige Bilder lassen sich nicht zusammen stapeln. Entweder nur RAW oder nur TIFF, JPEG und PNG wählen."))
            ElseIf Not check.SameCamera Then
                problems.Add(LocalizationService.T("Die Aufnahmen stammen nicht von derselben Kamera."))
            End If
            If Not check.SameSize Then problems.Add(LocalizationService.T("Die Aufnahmen haben nicht dieselben Maße."))
            If Not check.SameRotation Then problems.Add(LocalizationService.T("Die Kamera hat die Aufnahmen verschieden gedreht gespeichert. Zum Zusammenfügen müssen alle dieselbe Drehung haben."))
            If _firstSource.Length = 0 Then problems.Add(LocalizationService.T("Für Bilder vom Server einen lokalen Ordner öffnen; dort entsteht das Ergebnis."))
            ProblemText = String.Join(Environment.NewLine, problems)
            Dim usable = check.Sources.FirstOrDefault(Function(s) s.Supported)
            SummaryText = If(usable Is Nothing, "",
                String.Format(LocalizationService.T("{0} Aufnahmen, {1}, je {2} x {3} Punkte"),
                              check.Sources.Count, ImageInfoService.DisplayCameraName((usable.Make & " " & usable.Model).Trim()),
                              usable.Width, usable.Height))
            MemoryText = MemoryEstimateText(check.RequiredBytes, check.AvailableBytes)
            UpdateReferenceTexts()
            RaiseKindChanged()
            ' Links steht zuerst die Bezugsaufnahme.
            _selectedRow = Nothing
            SelectedRow = Rows.FirstOrDefault(Function(r) r.IsReference)
            Dim ignored = LoadThumbnailsAsync(generation)
            Return True
        End Function

        ''' <summary>Eine neue Reihe beginnt mit den Werten ab Werk (Entrauschen, automatische
        ''' Einstellungen, Zuschnitt, Halo-Schutz, Glaetten). Geister und Mischung setzt das Laden je
        ''' nach Art selbst.</summary>
        Private Sub ResetRunSettings()
            ResetDenoise()
            AutoStartRecipe = True
            CropToCommon = True
            HaloProtection = DefaultHaloProtection
            SmoothFeaturelessPercent = DefaultSmoothFeaturelessPercent
            IsResultOutdated = False
        End Sub

        Private Sub RaiseKindChanged()
            Me.RaisePropertyChanged(NameOf(Kind))
            Me.RaisePropertyChanged(NameOf(IsHdr))
            Me.RaisePropertyChanged(NameOf(IsFocusStack))
            Me.RaisePropertyChanged(NameOf(Title))
            Me.RaisePropertyChanged(NameOf(Description))
            Me.RaisePropertyChanged(NameOf(IsImageSeries))
            Me.RaisePropertyChanged(NameOf(IsRawHdr))
            Me.RaisePropertyChanged(NameOf(IsFinishVisible))
            Me.RaisePropertyChanged(NameOf(HasAdvancedSettings))
            RaiseDenoiseApplicability()
            Me.RaisePropertyChanged(NameOf(ReferenceHint))
            Me.RaisePropertyChanged(NameOf(TargetText))
            Me.RaisePropertyChanged(NameOf(CanMerge))
            Me.RaisePropertyChanged(NameOf(AreToolLabelsVisible))
            Me.RaisePropertyChanged(NameOf(ToolSidebarWidth))
            Me.RaisePropertyChanged(NameOf(ToolSidebarReservedWidth))
            Me.RaisePropertyChanged(NameOf(IncludedCountText))
        End Sub

        ''' <summary>Die kleinen Bilder der Liste aus dem Kachelspeicher, eins nach dem anderen im
        ''' Hintergrund. Eigene Bilder und nicht die der Galerie: die gibt ihre Kacheln frei, wenn sie
        ''' aus dem Blick rollen.</summary>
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
                    DiagnosticLogService.LogException("Merge.Thumbnail", ex)
                End Try
                If generation <> _loadGeneration Then Return
                row.Thumbnail = thumb
            Next
        End Function

        ''' <summary>Stellt die Wahl einer Bezugsaufnahme sie auch nach links? Nicht mit einem
        ''' Maskenwerkzeug oder einem frueheren Ergebnis als Pinselquelle: die gewaehlte Zeile ist dort die
        ''' Quelle, und der naechste Strich traefe eine andere. Nicht mit der Differenz: die
        ''' Bezugsaufnahme gegen sich selbst ist schwarz.</summary>
        Private ReadOnly Property ShowsChosenReference As Boolean
            Get
                Return Not IsMaskToolActive AndAlso Not IsResultSourceSelected AndAlso Not _showDifference
            End Get
        End Property

        Private Sub OnReferenceChosen(chosen As MergeShotRow)
            For Each row In Rows
                If row IsNot chosen Then row.SetReferenceQuietly(False)
            Next
            ' Die Bezugsaufnahme rechnet immer mit.
            chosen.SetIncludedQuietly(True)
            Me.RaisePropertyChanged(NameOf(IncludedCountText))
            UpdateReferenceTexts()
            SchedulePreviewRefresh()
            Me.RaisePropertyChanged(NameOf(CanMerge))
            Me.RaisePropertyChanged(NameOf(ShotCaption))
            Me.RaisePropertyChanged(NameOf(StageCaption))
            RaiseNudgeChanged()
            Dim shown = _selectedRow
            If ShowsChosenReference Then SelectedRow = chosen
            ' Bei HDR haengt die Helligkeit links an der Bezugsaufnahme, die Differenz immer. Eine neue
            ' Wahl laedt ihr Bild schon selbst.
            If (IsHdr OrElse _showDifference) AndAlso _selectedRow IsNot Nothing AndAlso _selectedRow Is shown Then
                Dim ignored = LoadShotPreviewAsync(_selectedRow)
            End If
        End Sub

        ''' <summary>Abstand jeder Aufnahme zur Bezugsaufnahme und die Hinweise, die an ihr haengen.</summary>
        Private Sub UpdateReferenceTexts()
            ' Welche Zwischenstaende als Pinselquelle passen, haengt an der Bezugsaufnahme.
            RefreshCheckpointSources()
            Dim check = _check
            If check Is Nothing Then Return
            Dim reference = Rows.ToList().FindIndex(Function(r) r.IsReference)
            For i = 0 To Rows.Count - 1
                ' Blenden, die die Aufnahme HELLER ist als die Bezugsaufnahme.
                Dim stops = If(reference < 0, Double.NaN, check.StopsAboveReference(i) - check.StopsAboveReference(reference))
                Dim known = Not Double.IsNaN(stops) AndAlso IsHdr
                Rows(i).OffsetText = If(known, stops.ToString("+0.0;-0.0;0.0", CultureInfo.CurrentCulture) & " EV", "")
                Rows(i).PreviewExposureOffset = If(known, -stops, 0.0)
            Next
            Dim warnings As New List(Of String)()
            If check.MemoryTight Then
                warnings.Add(LocalizationService.T("Der freie Arbeitsspeicher reicht vermutlich nicht. Das Zusammenfügen lässt sich trotzdem versuchen, kann aber länger dauern. Andere Programme zu schließen hilft."))
            End If
            Dim span = If(reference < 0, Double.NaN, check.StopsAboveReference(reference))
            If IsRawHdr AndAlso Not Double.IsNaN(span) AndAlso span > LinearDngWriterService.MaxHeadroomStops + 0.05 Then
                warnings.Add(LocalizationService.T("Licht mehr als fünf Blenden über der Bezugsaufnahme wird abgeschnitten. Eine dunklere Bezugsaufnahme wählen."))
            End If
            ' Platz fuer die DNG: einmal im Zwischenordner, einmal am Ziel.
            Dim space = DiskSpaceWarning(check, _firstSource)
            If space.Length > 0 Then warnings.Add(space)
            WarningText = String.Join(Environment.NewLine, warnings)
        End Sub

        ' ── Aufnahme links ────────────────────────────────────────────────────

        ''' <summary>Entwickelt die gewaehlte Aufnahme fuer die linke Seite: erst nach einer kurzen
        ''' Wartezeit und danach das Aktualitaetsmerkmal pruefen, damit ein schnelles Durchlaufen der
        ''' Liste keine Decodes stapelt. Der Decode geht durch die Schleuse wie jeder andere.</summary>
        Friend Async Function LoadShotPreviewAsync(row As MergeShotRow) As Task
            Dim generation = Interlocked.Increment(_shotGeneration)
            If row Is Nothing Then
                ShotBitmap = Nothing
                ShotDifferenceBitmap = Nothing
                IsShotLoading = False
                Return
            End If
            ' Ein frueheres Ergebnis zeigt sich so, wie es in seinem Zwischenstand gerechnet wurde.
            If row.IsResultSource Then
                ShotBitmap = row.ResultSource.ResultBitmap
                ShotSaturationBitmap = Nothing
                ShotDifferenceBitmap = Nothing
                IsShotLoading = False
                Return
            End If
            Dim offset = If(IsHdr, row.PreviewExposureOffset, 0.0)
            Dim source = row.Source.Path
            Dim alignment = AlignmentFor(source)
            Dim field = AlignmentFieldFor(source)
            Dim withSaturation = IsHdr AndAlso _showSaturation
            ' Die Differenz braucht die Bezugsaufnahme so hell, wie sie im Ergebnis steht.
            Dim referenceRow = If(_showDifference, Rows.FirstOrDefault(Function(r) r.IsReference), Nothing)
            Dim referencePath = If(referenceRow?.Source.Path, "")
            Dim referenceOffset = If(IsHdr AndAlso referenceRow IsNot Nothing, referenceRow.PreviewExposureOffset, 0.0)
            Dim key = source & "|" & offset.ToString("0.00", CultureInfo.InvariantCulture) & "|" &
                      AlignmentKey(alignment, field) &
                      "|" & withSaturation.ToString() & "|" & referencePath & "|" & referenceOffset.ToString("0.00", CultureInfo.InvariantCulture)
            Dim cached = _shotCache.FirstOrDefault(Function(e) e.Key = key)
            If cached.Value IsNot Nothing Then
                ShotBitmap = cached.Value.Shot
                ShotSaturationBitmap = cached.Value.Saturation
                ShotDifferenceBitmap = cached.Value.Difference
                IsShotLoading = False
                Return
            End If
            IsShotLoading = True
            Await Task.Delay(ShotPreviewDelayMs)
            If generation <> _shotGeneration Then Return
            Dim width = _resultPixelWidth, height = _resultPixelHeight
            Dim layers As ShotLayers = Nothing
            Try
                layers = Await Task.Run(Function() RenderShotLayers(source, offset, alignment, width, height, withSaturation, referencePath, referenceOffset, field))
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.ShotPreview", ex)
            End Try
            If generation <> _shotGeneration Then Return
            If layers?.Shot IsNot Nothing Then
                _shotCache.Add(New KeyValuePair(Of String, ShotLayers)(key, layers))
                ' Nicht freigeben, was rausfaellt: es kann noch angezeigt werden; der Speicher geht
                ' mit dem letzten Verweis.
                While _shotCache.Count > ShotCacheSize
                    _shotCache.RemoveAt(0)
                End While
            End If
            ShotBitmap = layers?.Shot
            ShotSaturationBitmap = layers?.Saturation
            ShotDifferenceBitmap = layers?.Difference
            IsShotLoading = False
        End Function

        ''' <summary>Eine Aufnahme links: das Bild und, bei HDR auf Wunsch, ihre gesaettigten Stellen;
        ''' auf Wunsch ihre Differenz zur Bezugsaufnahme.</summary>
        Friend NotInheritable Class ShotLayers
            Public Property Shot As Bitmap
            Public Property Saturation As Bitmap
            Public Property Difference As Bitmap
        End Class

        ''' <summary>Ab diesem Wert (8 Bit, hellster Kanal) gilt eine Stelle der unverschobenen Aufnahme
        ''' als ausgefressen. Gemessen an der Darstellung, nicht am Sensor: die Lichterbehandlung der
        ''' Kette kann einen knapp gesaettigten Wert noch darunter bringen.</summary>
        Friend Const SaturationLevel As Byte = 250

        ''' <summary>Die Aufnahme mit den Startwerten einer RAW, bei HDR um <paramref name="exposureOffset"/>
        ''' Blenden verschoben, damit sie so hell wie die Bezugsaufnahme erscheint. Mit
        ''' <paramref name="alignment"/> (Abbildung Bezug auf Aufnahme in Punkten des Ergebnisses,
        ''' <paramref name="resultWidth"/> mal <paramref name="resultHeight"/>) so umgerechnet, wie der
        ''' Rechenkern sie gelegt hat; dann ohne Sensorrand und Seitenverhaeltnis, damit das Bild die
        ''' Flaeche des Kamera-RGB traegt, in der die Abbildung gilt. Mit <paramref name="referencePath"/>
        ''' dazu die Differenz zur Bezugsaufnahme (Fahrplan Punkt 8), die nacheinander im selben Faden
        ''' entwickelt wird, nie neben der Aufnahme.</summary>
        Friend Shared Function RenderShotLayers(path As String, exposureOffset As Double, alignment As Double(),
                                                resultWidth As Integer, resultHeight As Integer, withSaturation As Boolean,
                                                Optional referencePath As String = "", Optional referenceExposureOffset As Double = 0.0,
                                                Optional field As AlignmentField = Nothing) As ShotLayers
            Dim layers As New ShotLayers()
            Dim aligned = (alignment IsNot Nothing OrElse field IsNot Nothing) AndAlso resultWidth > 0 AndAlso resultHeight > 0
            Using rendered = RenderShotBitmap(path, exposureOffset, aligned)
                If rendered Is Nothing Then Return layers
                Using shown = If(aligned, PlaceOnReference(rendered, alignment, field, resultWidth, resultHeight), Nothing)
                    layers.Shot = ImageProcessor.ToAvaloniaBitmap(If(shown, rendered))
                    If Not String.IsNullOrEmpty(referencePath) Then
                        Using reference = RenderShotBitmap(referencePath, referenceExposureOffset, aligned)
                            Using difference = BuildDifferenceLayer(If(shown, rendered), reference)
                                If difference IsNot Nothing Then layers.Difference = ImageProcessor.ToAvaloniaBitmap(difference)
                            End Using
                        End Using
                    End If
                End Using
            End Using
            If withSaturation Then
                ' Die gesaettigten Stellen an der Aufnahme selbst, ohne Verschiebung.
                Using plain = RenderShotBitmap(path, 0.0, aligned)
                    If plain IsNot Nothing Then
                        Using mask = BuildSaturationLayer(plain)
                            Using shown = If(aligned, PlaceOnReference(mask, alignment, field, resultWidth, resultHeight), Nothing)
                                layers.Saturation = ImageProcessor.ToAvaloniaBitmap(If(shown, mask))
                            End Using
                        End Using
                    End If
                End Using
            End If
            Return layers
        End Function

        Friend Shared Function RenderShotBitmap(path As String, exposureOffset As Double, fullSensor As Boolean) As SkiaSharp.SKBitmap
            Return ImageProcessor.RenderPreviewBitmap(path, MergeLayerExport.ShotStart(path, exposureOffset, fullSensor), ShotPreviewLongSide, preferReducedRawDecode:=True)
        End Function

        ''' <summary>Rechnet eine Aufnahme in die Lage der Bezugsaufnahme: jede Stelle q des Ziels zeigt
        ''' die Aufnahme an T(q). Gezeichnet mit der Umkehrung, umgerechnet von den Punkten des
        ''' Ergebnisses auf die Groesse der Vorschau.</summary>
        Friend Shared Function WarpToReference(source As SkiaSharp.SKBitmap, transform As Double(), resultWidth As Integer, resultHeight As Integer) As SkiaSharp.SKBitmap
            Dim inverse = Invert3(transform)
            If inverse Is Nothing Then Return Nothing
            Dim sx = source.Width / CDbl(resultWidth), sy = source.Height / CDbl(resultHeight)
            Dim scale = {sx, sy, 1.0}
            Dim m(8) As Single
            For i = 0 To 2
                For j = 0 To 2
                    m(i * 3 + j) = CSng(scale(i) * inverse(i * 3 + j) / scale(j))
                Next
            Next
            Dim matrix As New SkiaSharp.SKMatrix(m(0), m(1), m(2), m(3), m(4), m(5), m(6), m(7), m(8))
            Dim target As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(source.Width, source.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            Using canvas As New SkiaSharp.SKCanvas(target)
                canvas.Clear(SkiaSharp.SKColors.Transparent)
                canvas.SetMatrix(matrix)
                Using image = SkiaSharp.SKImage.FromBitmap(source)
                    canvas.DrawImage(image, 0, 0, New SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.None))
                End Using
            End Using
            Return target
        End Function

        ''' <summary>Wie <see cref="WarpToReference"/>, beim Fokusstapel mit der oertlichen Nachausrichtung des
        ''' Rechenkerns: dann Punkt fuer Punkt (bilinear), weil das keine Abbildung der ganzen Flaeche ist.</summary>
        Friend Shared Function PlaceOnReference(source As SkiaSharp.SKBitmap, transform As Double(), field As AlignmentField,
                                                resultWidth As Integer, resultHeight As Integer) As SkiaSharp.SKBitmap
            Dim t = If(transform, ImageAlignmentService.IdentityTransform())
            If field Is Nothing Then Return WarpToReference(source, t, resultWidth, resultHeight)
            Dim info As New SkiaSharp.SKImageInfo(source.Width, source.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul)
            Dim w = source.Width, h = source.Height
            Dim input(w * h * 4 - 1) As Byte, output(w * h * 4 - 1) As Byte
            Using image = SkiaSharp.SKImage.FromBitmap(source)
                Dim pin = Runtime.InteropServices.GCHandle.Alloc(input, Runtime.InteropServices.GCHandleType.Pinned)
                Try
                    If Not image.ReadPixels(info, pin.AddrOfPinnedObject(), w * 4, 0, 0) Then Return Nothing
                Finally
                    pin.Free()
                End Try
            End Using
            Dim scaleX = resultWidth / CDbl(w), scaleY = resultHeight / CDbl(h)
            Parallel.For(0, h,
                Sub(y)
                    Dim dx = 0.0, dy = 0.0
                    For x = 0 To w - 1
                        ' Punktmitten: die Abbildung gilt in Punkten des Ergebnisses.
                        Dim qx = (x + 0.5) * scaleX - 0.5, qy = (y + 0.5) * scaleY - 0.5
                        field.Offset(qx, qy, dx, dy)
                        qx += dx
                        qy += dy
                        Dim d = t(6) * qx + t(7) * qy + t(8)
                        Dim sx = ((t(0) * qx + t(1) * qy + t(2)) / d + 0.5) / scaleX - 0.5
                        Dim sy = ((t(3) * qx + t(4) * qy + t(5)) / d + 0.5) / scaleY - 0.5
                        If Not (sx >= -0.5 AndAlso sy >= -0.5 AndAlso sx <= w - 0.5 AndAlso sy <= h - 0.5) Then Continue For
                        sx = Math.Min(w - 1.0, Math.Max(0.0, sx))
                        sy = Math.Min(h - 1.0, Math.Max(0.0, sy))
                        Dim x0 = CInt(Math.Floor(sx)), y0 = CInt(Math.Floor(sy))
                        Dim x1 = Math.Min(w - 1, x0 + 1), y1 = Math.Min(h - 1, y0 + 1)
                        Dim fx = sx - x0, fy = sy - y0
                        For c = 0 To 3
                            Dim top = input((y0 * w + x0) * 4 + c) * (1.0 - fx) + input((y0 * w + x1) * 4 + c) * fx
                            Dim bottom = input((y1 * w + x0) * 4 + c) * (1.0 - fx) + input((y1 * w + x1) * 4 + c) * fx
                            output((y * w + x) * 4 + c) = CByte(Math.Round(top * (1.0 - fy) + bottom * fy))
                        Next
                    Next
                End Sub)
            Dim target As New SkiaSharp.SKBitmap(info)
            Runtime.InteropServices.Marshal.Copy(output, 0, target.GetPixels(), output.Length)
            Return target
        End Function

        ''' <summary>Umkehrung einer 3x3-Abbildung, Nothing wenn sie nicht umkehrbar ist.</summary>
        Friend Shared Function Invert3(m As Double()) As Double()
            If m Is Nothing OrElse m.Length < 9 Then Return Nothing
            Dim a = m(0), b = m(1), c = m(2), d = m(3), e = m(4), f = m(5), g = m(6), h = m(7), k = m(8)
            Dim det = a * (e * k - f * h) - b * (d * k - f * g) + c * (d * h - e * g)
            If Math.Abs(det) < 0.000000000001 OrElse Not Double.IsFinite(det) Then Return Nothing
            Return {(e * k - f * h) / det, (c * h - b * k) / det, (b * f - c * e) / det,
                    (f * g - d * k) / det, (a * k - c * g) / det, (c * d - a * f) / det,
                    (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det}
        End Function

        ''' <summary>Die gesaettigten Stellen in Rot, sonst durchsichtig.</summary>
        Friend Shared Function BuildSaturationLayer(source As SkiaSharp.SKBitmap) As SkiaSharp.SKBitmap
            Dim mask As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(source.Width, source.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            Dim input = source.Pixels
            Dim output(input.Length - 1) As SkiaSharp.SKColor
            For i = 0 To input.Length - 1
                Dim c = input(i)
                output(i) = If(Math.Max(c.Red, Math.Max(c.Green, c.Blue)) >= SaturationLevel, FocusPeakingService.MarkColor, SkiaSharp.SKColors.Transparent)
            Next
            mask.Pixels = output
            Return mask
        End Function

        ''' <summary>Die Abbildung Bezug auf Aufnahme aus dem letzten Lauf, Nothing ohne Lauf, fuer die
        ''' Bezugsaufnahme und wo keine Bewegung gefunden wurde. Bei HDR vom Stativ die Verschiebung in
        ''' ganzen Punkten. Dazu die JETZT eingestellte Verschiebung von Hand (Fahrplan Punkt 8), im
        ''' Raster dieses Laufs: so zeigt die Aufnahme links ein Nachstellen sofort, vor dem neuen Lauf.</summary>
        Public Function AlignmentFor(path As String) As Double()
            Dim found As Double() = Nothing
            Dim known As Boolean
            If IsFocusStack Then
                Dim report = _lastStack?.Result?.Frames.FirstOrDefault(Function(f) String.Equals(f.Path, path, StringComparison.Ordinal))
                known = report IsNot Nothing
                found = report?.Transform
            Else
                Dim hdr = _lastHdr?.Result?.Frames.FirstOrDefault(Function(f) String.Equals(f.Path, path, StringComparison.Ordinal))
                known = hdr IsNot Nothing
                found = hdr?.FoundTransform()
            End If
            If Not known Then Return Nothing
            Dim row = Rows.FirstOrDefault(Function(r) String.Equals(r.Source.Path, path, StringComparison.Ordinal))
            If row IsNot Nothing AndAlso row.HasAlignmentOffset AndAlso Not row.IsReference Then
                found = If(_isPreviewResult, row.AlignmentOffset.Scaled(PreviewFactor()), row.AlignmentOffset).Apply(found)
            End If
            If found Is Nothing OrElse IsIdentity(found) Then Return Nothing
            Return found
        End Function

        ''' <summary>Die oertliche Nachausrichtung zu <see cref="AlignmentFor"/> im Raster dieses Laufs, samt der
        ''' jetzt eingestellten Verschiebung von Hand; Nothing ohne (immer bei HDR).</summary>
        Public Function AlignmentFieldFor(path As String) As AlignmentField
            If Not IsFocusStack Then Return Nothing
            Dim field = _lastStack?.Result?.Frames.FirstOrDefault(Function(f) String.Equals(f.Path, path, StringComparison.Ordinal))?.Field
            If field Is Nothing Then Return Nothing
            Dim row = Rows.FirstOrDefault(Function(r) String.Equals(r.Source.Path, path, StringComparison.Ordinal))
            If row Is Nothing OrElse Not row.HasAlignmentOffset OrElse row.IsReference Then Return field
            Return field.Shifted(If(_isPreviewResult, row.AlignmentOffset.Scaled(PreviewFactor()), row.AlignmentOffset))
        End Function

        ''' <summary>Abbildung und Nachausrichtung als Teil eines Schluessels der Zwischenspeicher.</summary>
        Private Shared Function AlignmentKey(alignment As Double(), field As AlignmentField) As String
            Return If(alignment Is Nothing, "-", String.Join(",", alignment.Select(Function(v) v.ToString("R", CultureInfo.InvariantCulture)))) &
                   If(field Is Nothing, "", "~" & field.Signature())
        End Function

        Private Shared Function IsIdentity(m As Double()) As Boolean
            Dim identity = {1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0}
            For i = 0 To 8
                If Math.Abs(m(i) - identity(i)) > 0.000001 Then Return False
            Next
            Return True
        End Function

        Private Sub ClearShotCache()
            _shotCache.Clear()
        End Sub

        ' ── Zusammenfuegen ────────────────────────────────────────────────────

        Private Async Sub StartMerge()
            Try
                Await RunAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.Run", ex)
                StatusText = RunFailureText(PanoramaMemory.IsShortageOrNoBitmap(ex), Nothing, Nothing, IsFocusStack)
            End Try
        End Sub

        ''' <summary>Rechnet das Ergebnis in den Zwischenordner, mit Fortschritt und Abbruch in der
        ''' Ansicht, und zeigt es danach rechts. True, wenn ein Ergebnis bereitsteht.
        '''
        ''' Mit <paramref name="preview"/> die schnelle Vorschau (Stufe V3): dieselbe Rechnung an den
        ''' verkleinerten Aufnahmen (<see cref="MergePreviewFrames"/>), die ein voller Lauf schon
        ''' mitgenommen hat oder die einmal entwickelt und dann gehalten werden. Eine Vorschau laesst sich
        ''' nicht speichern. Gerechnet werden nur die Aufnahmen, die nicht ausgeschlossen sind; liegen die
        ''' Ausrichtungen eines vollen Laufs mit derselben Bezugsaufnahme vor, werden sie uebernommen
        ''' statt neu gesucht.
        '''
        ''' Endet der Lauf ohne Ergebnis (Abbruch, Fehler), steht wieder der Zwischenstand da, der vorher
        ''' gezeigt wurde. Masken und Einstellungen des neuen Zwischenstands sind die vom Beginn des
        ''' Laufs; was waehrenddessen dazukam, rechnet danach eine Vorschau. Ein Lauf, dessen Reihe
        ''' inzwischen verlassen ist, verwirft sein Ergebnis und fasst die Ansicht nicht mehr an.</summary>
        ''' <param name="automatic">Eine Vorschau, die von selbst rechnet (SchedulePreviewRefresh).</param>
        Public Async Function RunAsync(Optional preview As Boolean = False, Optional automatic As Boolean = False) As Task(Of Boolean)
            If Not CanMerge Then Return False
            Dim trace = If(preview OrElse Not IsFocusStack, Nothing, MergeRunTrace.Begin("Arbeitsflaeche"))
            CancelScheduledPreview()
            _previewWanted = False
            Dim generation = _loadGeneration
            Dim reference = Rows.First(Function(r) r.IsReference).Source.Path
            Dim paths = IncludedPaths()
            Dim focusStack = IsFocusStack
            Dim ghostLevel = _ghostLevel
            Dim removeGhosts = ghostLevel <> MergeGhostLevel.Off
            Dim ghostBase = GhostBaseForRun(paths, reference)
            Dim suffix = FileSuffix
            Dim loader = If(preview, New Func(Of String, LinearDngImage)(AddressOf LoadPreviewFrame), New Func(Of String, LinearDngImage)(AddressOf LoadFullFrameAndKeep))
            Dim region = _alignmentRegion
            Dim knownHdr = KnownHdrAlignments(reference, paths, preview, region)
            Dim knownStack = KnownStackPairs(reference, preview, region)
            Dim offsets = AlignmentOffsetsForRun(preview)
            Dim masks = MasksForRun()
            Dim resultLayers = ResultLayersForRun(reference)
            Dim blend = _blendMethod
            Dim cropToCommon = _cropToCommon
            Dim finish = FinishForRun()
            Dim denoiseRequest = If(preview, Nothing, DenoiseRequestForRun())
            Dim checkpoint = CaptureRunState(reference, region)
            checkpoint.IsPreview = preview
            checkpoint.IsAutomatic = preview AndAlso automatic
            ' Was vorher rechts stand: kommt nach einem Abbruch zurueck, sein Rahmen gilt weiter.
            Dim previous = _currentCheckpoint
            Dim previousOutdated = _isResultOutdated
            Dim previousCrop = _cropRect
            Dim editedBefore = _masksEditedSinceCheckpoint
            _masksEditedSinceCheckpoint = False
            _sliderUndoKey = ""
            Dim runFolder = ""
            Dim finished = False
            ' Nur bei HDR aus fertigen Bildern: das Ergebnis, wie die Anzeige es sonst aus der Datei laese.
            Dim displaySource As SkiaSharp.SKBitmap = Nothing
            _keepDifferenceForRun = True
            DiscardResult()
            _progressScale = Double.NaN
            StatusText = ""
            Using cancel As New CancellationTokenSource()
                _cancel = cancel
                IsRunning = True
                ProgressPercent = 0
                ProgressText = If(focusStack, LocalizationService.T("Fokusstapel wartet auf den laufenden Auftrag"), LocalizationService.T("HDR wartet auf den laufenden Auftrag"))
                Dim entered = False
                Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Zusammenfügen"))
                Try
                    Dim waitingSince = Diagnostics.Stopwatch.GetTimestamp()
                    Await _mergeQueue.WaitAsync(cancel.Token)
                    trace?.AddFront("Warten auf einen anderen Auftrag", waitingSince)
                    entered = True
                    ' Entrauschen mit Modell nur im vollen Lauf: EINE Staerke fuer die Reihe, an der
                    ' Bezugsaufnahme gemessen (MergeDenoise); jede Aufnahme bekommt sie beim Lesen.
                    _runDenoiseStrength = Nothing
                    _runDenoiseFailed = False
                    _runDenoiseCancel = cancel.Token
                    Dim denoiseHint = ""
                    Dim denoiseNote = ""
                    If denoiseRequest IsNot Nothing Then
                        Dim runFrames = New MergeFrameStore()
                        _runFrames = runFrames
                        ProgressText = If(focusStack, LocalizationService.T("Entrauschen: Stärke an der Bezugsaufnahme messen"), LocalizationService.T("Entrauschen: Stärke an der Reihe messen"))
                        ' HDR misst die Automatik am ohne Modell gemischten Ausschnitt, der Fokusstapel an der Bezugsaufnahme.
                        Dim measuringSince = Diagnostics.Stopwatch.GetTimestamp()
                        Dim plan = Await Task.Run(Function() If(focusStack, MergeDenoise.PlanFor(reference, denoiseRequest),
                                                                MergeDenoise.PlanForHdr(paths, reference, denoiseRequest, cancel.Token, cropToCommon, runFrames)))
                        trace?.AddFront("Staerke des Entrauschens messen", measuringSince)
                        cancel.Token.ThrowIfCancellationRequested()
                        _runDenoiseStrength = plan.Strength
                        If plan.Strength.HasValue Then
                            denoiseNote = plan.Method.KeyText & " " & plan.Strength.Value.ToString("0", CultureInfo.InvariantCulture)
                        ElseIf plan.ModelMissing Then
                            denoiseHint = EditorViewModel.MissingModelHint
                        ElseIf plan.Skipped Then
                            denoiseHint = If(focusStack, LocalizationService.T("Entrauschen ausgelassen: die Bezugsaufnahme ist sauber genug."), LocalizationService.T("Entrauschen ausgelassen: die Reihe ist sauber genug."))
                        End If
                    End If
                    If Not preview Then
                        knownHdr = MergeKnownAlignments.ForFullRun(knownHdr, _runDenoiseStrength.HasValue, offsets)
                        knownStack = MergeKnownAlignments.ForFullRun(knownStack, _runDenoiseStrength.HasValue, offsets, paths, reference)
                    End If
                    trace?.SetNote("Entrauschen", If(_runDenoiseStrength.HasValue, "an, " & denoiseNote, If(denoiseRequest Is Nothing, "aus", "ausgelassen")))
                    trace?.SetNote("Geister entfernen", If(removeGhosts, "an, " & ghostLevel.ToString(), "aus"))
                    ' Ein Zwischenordner je Sitzung, darin ein Unterordner je Lauf: so behaelt jeder
                    ' Zwischenstand seine Datei, bis er aus der Liste faellt oder die Ansicht schliesst.
                    If String.IsNullOrEmpty(_workFolder) OrElse Not Directory.Exists(_workFolder) Then
                        _workFolder = Path.Combine(Path.GetTempPath(), WorkFolderPrefix & Guid.NewGuid().ToString("N"))
                        Directory.CreateDirectory(_workFolder)
                    End If
                    _runNumber += 1
                    checkpoint.Number = _runNumber
                    runFolder = Path.Combine(_workFolder, "run-" & _runNumber.ToString(CultureInfo.InvariantCulture))
                    Directory.CreateDirectory(runFolder)
                    ' Der Name des spaeteren Ziels, damit eine Meldung, die ihn nennt, schon passt.
                    Dim workTarget = Path.Combine(runFolder, Path.GetFileName(HdrMergeService.TargetPathFor(_firstSource, suffix, ResultExtension)))
                    Dim progress As Action(Of HdrMergeStage, Integer, Integer) =
                        Sub(stage, k, n)
                            Dim text = If(focusStack, FocusStackProgressText(stage, k, n), HdrProgressText(stage, k, n))
                            Dim percent = StagePercent(stage, k, n)
                            Dispatcher.UIThread.Post(
                                Sub()
                                    If cancel.IsCancellationRequested Then Return
                                    ProgressText = text
                                    ProgressPercent = percent
                                End Sub)
                        End Sub
                    Dim success As Boolean
                    Dim start As ImageAdjustments = Nothing
                    Dim width, height As Integer
                    Dim note = ""
                    Dim cancelled As Boolean
                    Dim runFailure = ""
                    If focusStack Then
                        Dim aligned As Action(Of FocusStackFrameReport) =
                            Sub(report) ShowProgressFrame(report.Path, report.PlacedTransform(), report.Brightness, cancel.Token, report.PlacedField())
                        Dim outcome = Await Task.Run(Function() FocusStackService.Run(paths, reference, progress, cancel.Token, workTarget, removeGhosts,
                                                                                     adoptSources:=False, loadFrame:=loader, knownPairs:=knownStack,
                                                                                     frameAligned:=aligned, shotMasks:=masks, blendMethod:=blend,
                                                                                     denoiseNote:=denoiseNote, ghostStrength:=If(removeGhosts, ghostLevel, MergeGhostLevel.Medium),
                                                                                     finish:=finish, resultLayers:=resultLayers, alignmentOffsets:=offsets,
                                                                                     alignmentRegion:=region,
                                                                                     resultGrowing:=Sub(image) ShowGrowingResult(image, cancel.Token),
                                                                                     denoiseComplete:=Function() Not _runDenoiseFailed))
                        ' Das Bild selbst ist geschrieben; im Speicher bleiben nur die Angaben.
                        If outcome.Result IsNot Nothing Then outcome.Result.Image = Nothing
                        cancel.Token.ThrowIfCancellationRequested()
                        MergeKnownAlignments.MarkFound(outcome.Result?.Frames, _runDenoiseStrength.HasValue AndAlso Not _runDenoiseFailed)
                        _lastStack = outcome
                        trace?.SetOutcome(If(outcome.Success, "fertig", If(outcome.Cancelled, "abgebrochen", "gescheitert")))
                        runFailure = RunFailureText(outcome.NotEnoughMemory, outcome.FrameProblem, outcome.FailedCheck, focusStack)
                        success = outcome.Success
                        cancelled = outcome.Cancelled
                        start = outcome.StartRecipe
                        width = outcome.ResultWidth
                        height = outcome.ResultHeight
                        If success Then note = WithSentence(WithSentence(ResultNotes(outcome.Result?.FailedAlignments, outcome.Result?.CommonAreaFraction),
                                                                         SkippedSourcesNote(outcome.SkippedResultLayers, outcome.UnreadableResultLayers)),
                                                            DeviceNote(If(outcome.Result?.Device, FocusStackDevice.Unspecified)))
                        If success Then note = WithSentence(note, UnreadableReferenceNote(outcome.UnreadableReference))
                        If success AndAlso outcome.Result IsNot Nothing Then
                            MarkAlignment(outcome.Result.Frames.Select(Function(f) (f.Path, f.PlacedTransform(), f.AlignmentFailed)).ToList())
                        End If
                    Else
                        Dim options As New HdrMergeOptions With {.GhostLevel = ghostLevel, .GhostBasePath = ghostBase, .KnownAlignments = knownHdr, .ShotMasks = masks,
                            .ResultLayers = resultLayers, .AlignmentOffsets = offsets, .AlignmentRegion = region,
                            .DenoiseNote = denoiseNote, .DenoiseComplete = Function() Not _runDenoiseFailed, .AutoStartRecipe = _autoStartRecipe, .CropToCommon = cropToCommon,
                            .DisplayLongSide = ResultPreviewLongSide,
                            .FrameAligned = Sub(report) ShowProgressFrame(report.Path, HdrTransformOf(report), report.Factor, cancel.Token),
                            .ResultGrowing = Sub(image) ShowGrowingResult(image, cancel.Token)}
                        Dim outcome = Await Task.Run(Function() HdrMergeService.Run(paths, reference, options, progress, cancel.Token, workTarget,
                                                                                   adoptSources:=False, loadFrame:=loader))
                        displaySource = outcome.DisplaySource
                        outcome.DisplaySource = Nothing
                        If outcome.Result IsNot Nothing Then outcome.Result.Image = Nothing
                        cancel.Token.ThrowIfCancellationRequested()
                        MergeKnownAlignments.MarkFound(outcome.Result?.Frames, _runDenoiseStrength.HasValue AndAlso Not _runDenoiseFailed)
                        _lastHdr = outcome
                        runFailure = RunFailureText(outcome.NotEnoughMemory, outcome.FrameProblem, outcome.FailedCheck, focusStack)
                        success = outcome.Success
                        cancelled = outcome.Cancelled
                        start = outcome.StartRecipe
                        width = outcome.ResultWidth
                        height = outcome.ResultHeight
                        If success Then note = WithSentence(HdrResultNotes(outcome.Result),
                                                            SkippedSourcesNote(outcome.SkippedResultLayers, outcome.UnreadableResultLayers))
                        If success Then note = WithSentence(note, UnreadableReferenceNote(outcome.UnreadableReference))
                        If success AndAlso outcome.Result IsNot Nothing Then
                            MarkAlignment(outcome.Result.Frames.Select(Function(f) (f.Path, f.PlacedTransform(), f.AlignmentFailed)).ToList())
                        End If
                    End If
                    If cancelled Then
                        StatusText = CancelledText(focusStack)
                        Return False
                    End If
                    If Not success Then
                        StatusText = runFailure
                        Return False
                    End If
                    _workResultPath = workTarget
                    IsResultOutdated = False
                    If _runDenoiseFailed Then denoiseHint = LocalizationService.T("Entrauschen fehlgeschlagen")
                    If denoiseHint.Length > 0 Then note = WithSentence(note, denoiseHint)
                    ProgressText = LocalizationService.T("Vorschau des Ergebnisses wird gerechnet")
                    ProgressPercent = 100
                    Dim map = If(focusStack, _lastStack?.Result?.OriginMap, _lastHdr?.Result?.OriginMap)
                    Dim colors = MarkColorsByFrame(paths)
                    Dim renderingSince = Diagnostics.Stopwatch.GetTimestamp()
                    Dim rendered = Await Task.Run(Function() RenderResultLayers(workTarget, start, map, colors, focusStack, displaySource))
                    trace?.AddFront("Ergebnis oeffnen und anzeigen", renderingSince)
                    ' Auch das Rechnen der Anzeige laesst sich abbrechen; ab hier steht das Ergebnis.
                    If cancel.IsCancellationRequested Then DisposeResultLayers(rendered)
                    cancel.Token.ThrowIfCancellationRequested()
                    ResultBitmap = rendered.Result
                    OriginOverlayBitmap = rendered.Origin
                    SecondOverlayBitmap = rendered.Second
                    GhostOverlayBitmap = rendered.Ghost
                    _mapPaths = paths.ToList()
                    UpdateOriginSolo()
                    UpdateAnalysis()
                    Me.RaisePropertyChanged(NameOf(HasOriginMap))
                    Me.RaisePropertyChanged(NameOf(HasPaintedOrigin))
                    ResultPixelWidth = width
                    ResultPixelHeight = height
                    ' Ein neuer Lauf hat einen neuen gemeinsamen Bereich. Ein von Hand gezogener Rahmen
                    ' bleibt, solange er dieselbe Flaeche meint: gleiche Bezugsaufnahme, gleiche Masse.
                    _cropRect = If(previousCrop.HasValue AndAlso IsSameFrame(previous, reference, width, height), previousCrop, CType(Nothing, Avalonia.Rect?))
                    RaiseCropChanged()
                    ResultNoteText = note
                    IsPreviewResult = preview
                    HasUnsavedResult = True
                    If preview Then
                        StatusText = LocalizationService.T("Vorschau in kleiner Größe. Für die Datei Zusammenfügen.")
                    Else
                        StatusText = If(IsImageSeries, LocalizationService.T("Ergebnis bereit. Speichern legt es als TIFF neben das erste Bild."),
                                        LocalizationService.T("Ergebnis bereit. Speichern legt es als DNG neben die erste Aufnahme."))
                        RememberFullAlignments(reference, width, height, region)
                    End If
                    AddCheckpoint(checkpoint, runFolder)
                    finished = True
                    ' Der Zuschnitt laesst sich auch waehrend des Laufs schalten; bei HDR misst die
                    ' Automatik mit ihm, dann passt das Ergebnis nicht mehr.
                    If _cropToCommon <> cropToCommon AndAlso Not focusStack Then MarkResultOutdated()
                    ' Nach einem vollen Lauf kann sich die Ausrichtung geaendert haben: die Fuehrung der
                    ' Kante folgt (gilt fuer den naechsten Lauf).
                    If Not preview Then
                        For Each edgeRow In Rows.Where(Function(r) r.Shape IsNot Nothing AndAlso r.Shape.EdgeRefineRadius > 0).ToList()
                            StartEdgeGuide(edgeRow)
                        Next
                    End If
                    ' Links jetzt so ausgerichtet, wie der Rechenkern die Aufnahme gelegt hat.
                    If _selectedRow IsNot Nothing Then
                        Dim ignored = LoadShotPreviewAsync(_selectedRow)
                    End If
                    PrefetchShotGuide()
                    Return True
                Catch ex As OperationCanceledException
                    trace?.SetOutcome("abgebrochen")
                    If generation = _loadGeneration Then StatusText = CancelledText(focusStack)
                    Return False
                Catch ex As Exception When generation <> _loadGeneration
                    ' Der Zwischenordner der verlassenen Reihe ist weg; das geht die neue nichts an.
                    DiagnosticLogService.LogException("Merge.AbandonedRun", ex)
                    Return False
                Finally
                    awake.Dispose()
                    trace?.Finish()
                    ' Vor der Schlange: der naechste Lauf in ihr setzt seinen eigenen Vorrat.
                    If entered Then
                        _runFrames?.Dispose()
                        _runFrames = Nothing
                        _mergeQueue.Release()
                    End If
                    displaySource?.Dispose()
                    _cancel = Nothing
                    ProgressBitmap = Nothing
                    ProgressText = ""
                    If Not finished Then DeleteFolderQuietly(runFolder)
                    IsRunning = False
                    If generation <> _loadGeneration Then
                        ' Die Reihe ist verlassen: ihr Zwischenordner sollte schon weg sein, der Lauf kann
                        ' ihn beim Schreiben aber noch einmal angelegt haben.
                        If runFolder.Length > 0 Then DeleteFolderQuietly(Path.GetDirectoryName(runFolder))
                    ElseIf Not finished Then
                        _masksEditedSinceCheckpoint = _masksEditedSinceCheckpoint OrElse editedBefore
                        DiscardResult()
                        If previous IsNot Nothing AndAlso Checkpoints.Contains(previous) Then
                            ShowCheckpointResult(previous)
                            IsResultOutdated = previousOutdated
                        End If
                    ElseIf _previewWanted Then
                        SchedulePreviewRefresh()
                    End If
                    ' Erst jetzt: nach einem Abbruch steht die Ausrichtung des vorigen Stands wieder da.
                    _keepDifferenceForRun = False
                    RaiseDifferenceState()
                End Try
            End Using
        End Function

        ''' <summary>Meint ein Rahmen in Anteilen auf dem neuen Ergebnis dieselben Stellen wie auf dem
        ''' Zwischenstand? Dieselbe Bezugsaufnahme und dieselben Masse; Vorschau und voller Lauf derselben
        ''' Reihe unterscheiden sich nur im Massstab, verglichen wird deshalb das Seitenverhaeltnis (mit
        ''' Luft fuer das Runden der Vorschau).</summary>
        Friend Shared Function IsSameFrame(previous As MergeCheckpoint, reference As String, width As Integer, height As Integer) As Boolean
            If previous Is Nothing OrElse previous.Width <= 0 OrElse previous.Height <= 0 OrElse width <= 0 OrElse height <= 0 Then Return False
            If Not String.Equals(previous.Reference, reference, StringComparison.Ordinal) Then Return False
            Return Math.Abs(previous.Width / CDbl(previous.Height) - width / CDbl(height)) < 0.01
        End Function

        ' ── Masken je Aufnahme und Mischverfahren (Stufe V4) ───────────────────

        ''' <summary>Das Werkzeug auf der Buehne: nichts (Zoom und Verschieben), Pinsel oder
        ''' Radierer fuer die Maske der gewaehlten Aufnahme.</summary>
        Public Enum MergeStageTool
            None = 0
            MaskBrush = 2
            MaskEraser = 3
            ''' <summary>Verlauf, Radialverlauf, Rechteck und Lasso: ziehen; Farbe: klicken. Gerechnet mit
            ''' den Bausteinen des Editors (MergeMaskSources).</summary>
            MaskLinear = 4
            MaskRadial = 5
            MaskRectangle = 6
            MaskLasso = 7
            MaskColor = 8
            ''' <summary>Objekt per Klick wie die Objektauswahl des Editors; ALT nimmt das Objekt weg.</summary>
            MaskObject = 9
            ''' <summary>Zuschnitt: der Rahmen des gemeinsamen Bereichs mit Griffen zum Nachstellen.</summary>
            Crop = 10
            ''' <summary>Bereich fuer die Ausrichtung (Fahrplan Punkt 8): derselbe Rahmen wie der Zuschnitt,
            ''' ab Werk das ganze Bild.</summary>
            AlignmentRegion = 11
        End Enum

        ''' <summary>Die laengere Seite des Maskenrasters: genug fuer einen Pinsel, klein genug, dass ein
        ''' Strich sofort steht.</summary>
        Public Const MaskLongSide As Integer = 512

        Private _stageTool As MergeStageTool = MergeStageTool.None
        Private _panelTab As MergePanelTab = MergePanelTab.Settings
        Private _brushSize As Double = 0.05
        Private _brushHardness As Double = 0.5
        Private _brushOpacity As Double = 1.0
        Private _maskOverlayBitmap As Bitmap
        Private _blendMethod As FocusBlendMethod = FocusBlendMethod.Pyramid
        ''' <summary>Rueckgaengig je Schritt: die Aufnahme und eine Abschrift ihrer Maske samt bedientem
        ''' Bestandteil davor (Nothing = keine Maske).</summary>
        Private ReadOnly _maskUndo As New List(Of (Row As MergeShotRow, Shape As ImageMask, Active As Integer))()
        Private _strokeLast As (X As Double, Y As Double)?
        Private Const MaskUndoDepth As Integer = 30

        Public Property StageTool As MergeStageTool
            Get
                Return _stageTool
            End Get
            Set(value As MergeStageTool)
                If _stageTool = value Then Return
                Dim wasMaskTool = IsMaskToolActive
                Me.RaiseAndSetIfChanged(_stageTool, value)
                ' Das Panel folgt dem Werkzeug: ein Maskenwerkzeug holt seine Optionen nach vorn, sein
                ' Ende gibt die Einstellungen zurueck.
                If IsMaskToolActive AndAlso Not wasMaskTool Then
                    PanelTab = MergePanelTab.Mask
                ElseIf wasMaskTool AndAlso Not IsMaskToolActive AndAlso _panelTab = MergePanelTab.Mask Then
                    PanelTab = MergePanelTab.Settings
                End If
                Me.RaisePropertyChanged(NameOf(IsMaskBrushActive))
                Me.RaisePropertyChanged(NameOf(IsMaskEraserActive))
                Me.RaisePropertyChanged(NameOf(IsMaskToolActive))
                Me.RaisePropertyChanged(NameOf(IsMaskPaintActive))
                Me.RaisePropertyChanged(NameOf(IsMaskShapeActive))
                Me.RaisePropertyChanged(NameOf(IsMaskLinearActive))
                Me.RaisePropertyChanged(NameOf(IsMaskRadialActive))
                Me.RaisePropertyChanged(NameOf(IsMaskRectangleActive))
                Me.RaisePropertyChanged(NameOf(IsMaskLassoActive))
                Me.RaisePropertyChanged(NameOf(IsMaskColorActive))
                Me.RaisePropertyChanged(NameOf(IsMaskObjectActive))
                Me.RaisePropertyChanged(NameOf(IsMaskOverlayVisible))
                Me.RaisePropertyChanged(NameOf(IsCropToolActive))
                Me.RaisePropertyChanged(NameOf(IsAlignmentRegionToolActive))
                RaiseGradientSettingsChanged()
                RaiseCropChanged()
                RaiseAlignmentRegionChanged()
            End Set
        End Property

        ''' <summary>Die Reiter des Panels unter der Liste der Aufnahmen.</summary>
        Public Enum MergePanelTab
            Settings = 0
            Mask = 1
            Checkpoints = 2
        End Enum

        ''' <summary>Der gewaehlte Reiter. Zwischenstaende gelten nur, solange es welche gibt; sonst stehen
        ''' die Einstellungen da.</summary>
        Public Property PanelTab As MergePanelTab
            Get
                Return If(_panelTab = MergePanelTab.Checkpoints AndAlso Not HasCheckpoints, MergePanelTab.Settings, _panelTab)
            End Get
            Set(value As MergePanelTab)
                If _panelTab = value Then Return
                _panelTab = value
                RaisePanelTabChanged()
            End Set
        End Property

        Private Sub RaisePanelTabChanged()
            Me.RaisePropertyChanged(NameOf(PanelTab))
            Me.RaisePropertyChanged(NameOf(IsSettingsTab))
            Me.RaisePropertyChanged(NameOf(IsMaskTab))
            Me.RaisePropertyChanged(NameOf(IsCheckpointTab))
        End Sub

        Public ReadOnly Property IsSettingsTab As Boolean
            Get
                Return PanelTab = MergePanelTab.Settings
            End Get
        End Property

        Public ReadOnly Property IsMaskTab As Boolean
            Get
                Return PanelTab = MergePanelTab.Mask
            End Get
        End Property

        Public ReadOnly Property IsCheckpointTab As Boolean
            Get
                Return PanelTab = MergePanelTab.Checkpoints
            End Get
        End Property

        Public ReadOnly Property SelectPanelTabCommand As ICommand

        ''' <summary>Ein Klick auf den Reiter. Maske ohne Maskenwerkzeug nimmt den Pinsel, sonst gaebe es
        ''' dort nichts zu tun.</summary>
        Private Sub SelectPanelTab(name As String)
            Dim tab As MergePanelTab
            If Not [Enum].TryParse(name, tab) Then Return
            If tab = MergePanelTab.Mask AndAlso Not IsMaskToolActive Then StageTool = MergeStageTool.MaskBrush
            PanelTab = tab
        End Sub

        Public ReadOnly Property IsMaskBrushActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskBrush
            End Get
        End Property

        Public ReadOnly Property IsMaskEraserActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskEraser
            End Get
        End Property

        Public ReadOnly Property IsMaskToolActive As Boolean
            Get
                Return _stageTool >= MergeStageTool.MaskBrush AndAlso _stageTool <= MergeStageTool.MaskObject
            End Get
        End Property

        ''' <summary>Pinsel oder Radierer: Ziehen malt Tupfer, der Ring zeigt die Pinselgroesse.</summary>
        Public ReadOnly Property IsMaskPaintActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskBrush OrElse _stageTool = MergeStageTool.MaskEraser
            End Get
        End Property

        ''' <summary>Verlauf, Radialverlauf, Rechteck oder Lasso: Ziehen zeichnet eine Form.</summary>
        Public ReadOnly Property IsMaskShapeActive As Boolean
            Get
                Return _stageTool >= MergeStageTool.MaskLinear AndAlso _stageTool <= MergeStageTool.MaskLasso
            End Get
        End Property

        Public ReadOnly Property IsMaskLinearActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskLinear
            End Get
        End Property

        Public ReadOnly Property IsMaskRadialActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskRadial
            End Get
        End Property

        Public ReadOnly Property IsMaskRectangleActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskRectangle
            End Get
        End Property

        Public ReadOnly Property IsMaskLassoActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskLasso
            End Get
        End Property

        Public ReadOnly Property IsMaskColorActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskColor
            End Get
        End Property

        Public ReadOnly Property IsMaskObjectActive As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskObject
            End Get
        End Property

        Public ReadOnly Property SetMaskBrushCommand As ICommand
        Public ReadOnly Property SetMaskEraserCommand As ICommand
        Public ReadOnly Property ClearMaskCommand As ICommand
        Public ReadOnly Property UndoMaskCommand As ICommand
        Public ReadOnly Property SetMaskEffectCommand As ICommand

        ''' <summary>Durchmesser des Pinsels als Anteil der laengeren Bildseite.</summary>
        Public Property BrushSize As Double
            Get
                Return _brushSize
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_brushSize, Math.Max(0.005, Math.Min(0.5, value)))
                Me.RaisePropertyChanged(NameOf(BrushSizePercent))
            End Set
        End Property

        ' Die Regler der Ansicht zeigen Prozent wie die Regler im Editor (RoundSlider mit Zahlenfeld);
        ' gerechnet wird weiter in Anteilen.

        ''' <summary>Pinselgroesse in Prozent der laengeren Bildseite (0,5 bis 50).</summary>
        Public Property BrushSizePercent As Double
            Get
                Return _brushSize * 100.0
            End Get
            Set(value As Double)
                BrushSize = value / 100.0
            End Set
        End Property

        ''' <summary>Haerte in Prozent (0 bis 100).</summary>
        Public Property BrushHardnessPercent As Double
            Get
                Return _brushHardness * 100.0
            End Get
            Set(value As Double)
                BrushHardness = value / 100.0
            End Set
        End Property

        ''' <summary>Deckkraft je Tupfer in Prozent (1 bis 100).</summary>
        Public Property BrushOpacityPercent As Double
            Get
                Return _brushOpacity * 100.0
            End Get
            Set(value As Double)
                BrushOpacity = value / 100.0
            End Set
        End Property

        ''' <summary>0 weich bis 1 hart.</summary>
        Public Property BrushHardness As Double
            Get
                Return _brushHardness
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_brushHardness, Math.Max(0.0, Math.Min(1.0, value)))
                Me.RaisePropertyChanged(NameOf(BrushHardnessPercent))
            End Set
        End Property

        ''' <summary>Deckkraft je Tupfer, 0 bis 1.</summary>
        Public Property BrushOpacity As Double
            Get
                Return _brushOpacity
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_brushOpacity, Math.Max(0.01, Math.Min(1.0, value)))
                Me.RaisePropertyChanged(NameOf(BrushOpacityPercent))
            End Set
        End Property

        ''' <summary>Beim Fokusstapel: weiche Mischung ueber die Pyramide (ab Werk) oder eine Aufnahme je
        ''' Flaeche.</summary>
        Public Property BlendMethod As FocusBlendMethod
            Get
                Return _blendMethod
            End Get
            Set(value As FocusBlendMethod)
                If _blendMethod = value Then Return
                Me.RaiseAndSetIfChanged(_blendMethod, value)
                Me.RaisePropertyChanged(NameOf(IsPyramidBlend))
                Me.RaisePropertyChanged(NameOf(IsFinishVisible))
                Me.RaisePropertyChanged(NameOf(HasAdvancedSettings))
                Me.RaisePropertyChanged(NameOf(IsOneShotBlend))
                SchedulePreviewRefresh()
            End Set
        End Property

        Public Property IsPyramidBlend As Boolean
            Get
                Return _blendMethod = FocusBlendMethod.Pyramid
            End Get
            Set(value As Boolean)
                If value Then BlendMethod = FocusBlendMethod.Pyramid
            End Set
        End Property

        Public Property IsOneShotBlend As Boolean
            Get
                Return _blendMethod = FocusBlendMethod.OneShotPerArea
            End Get
            Set(value As Boolean)
                If value Then BlendMethod = FocusBlendMethod.OneShotPerArea
            End Set
        End Property

        ''' <summary>Die Maske der gewaehlten Aufnahme in ihrer Farbe ueber dem Bild, solange ein
        ''' Maskenwerkzeug aktiv ist.</summary>
        Public Property MaskOverlayBitmap As Bitmap
            Get
                Return _maskOverlayBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_maskOverlayBitmap, value)
                Me.RaisePropertyChanged(NameOf(IsMaskOverlayVisible))
            End Set
        End Property

        Public ReadOnly Property IsMaskOverlayVisible As Boolean
            Get
                Return IsMaskToolActive AndAlso _maskOverlayBitmap IsNot Nothing
            End Get
        End Property

        ''' <summary>Hat irgendeine Aufnahme eine Maske?</summary>
        Public ReadOnly Property HasAnyMask As Boolean
            Get
                Return Rows.Any(Function(r) r.HasMask) OrElse Checkpoints.Any(Function(c) c.HasSourceMask)
            End Get
        End Property

        ''' <summary>Die frueheren Ergebnisse mit Maske fuer einen Lauf, in der Reihenfolge der Liste von
        ''' unten (aeltestes) nach oben; Nothing ohne. Nur Zwischenstaende mit der Bezugsaufnahme des
        ''' Laufs; ein voller Zwischenstand dient auch der Vorschau (verkleinert wie die Aufnahmen), eine
        ''' Vorschau nur der Vorschau.</summary>
        Private Function ResultLayersForRun(reference As String) As IReadOnlyList(Of MergeResultLayer)
            Dim result As New List(Of MergeResultLayer)()
            For Each checkpoint In Checkpoints.Reverse()
                Dim mask = checkpoint.SourceRow?.MaskForRun()
                If mask Is Nothing OrElse Not String.Equals(checkpoint.Reference, reference, StringComparison.Ordinal) Then Continue For
                Dim source = checkpoint
                result.Add(New MergeResultLayer With {.Label = checkpoint.Title, .Mask = mask,
                                                      .Load = Function(w, h) LoadResultLayerImage(source, w, h)})
            Next
            Return If(result.Count = 0, Nothing, result)
        End Function

        ''' <summary>Liest einen Zwischenstand fuer einen Lauf mit Ergebnis <paramref name="width"/> mal
        ''' <paramref name="height"/>: in voller Groesse aus seiner Datei, fuer eine Vorschau aus einem vollen
        ''' Zwischenstand verkleinert wie die Aufnahmen (MergePreviewFrames, gehalten). Nothing, wenn die
        ''' Groesse nicht passt. Auf dem Faden des Laufs.</summary>
        Private Function LoadResultLayerImage(checkpoint As MergeCheckpoint, width As Integer, height As Integer) As LinearDngImage
            If checkpoint.Width = width AndAlso checkpoint.Height = height Then Return ReadCheckpointImage(checkpoint)
            If checkpoint.IsPreview Then Return Nothing
            Dim small = checkpoint.PreviewImage
            If small Is Nothing Then
                small = MergePreviewFrames.Downscale(ReadCheckpointImage(checkpoint),
                                                     MergePreviewFrames.FactorFor(checkpoint.Width, checkpoint.Height))
                If small Is Nothing Then Throw New IO.InvalidDataException("result of checkpoint not downscaled")
                small.LensCorrected = RawDecodeService.OwnLinearDngLensCorrected(checkpoint.WorkResultPath)
                checkpoint.PreviewImage = small
            End If
            If small.Width <> width OrElse small.Height <> height Then Return Nothing
            Return small
        End Function

        ''' <summary>Die Datei eines Zwischenstands in den Einheiten des Kerns: die lineare DNG ueber ihren
        ''' Kopfraum, das TIFF einer Bildreihe ueber den Leser der Bildreihe. Wirft, wenn die Datei fehlt oder
        ''' nicht lesbar ist (MergeResultLayers meldet das als Fehler, nicht als Nichtpassen).</summary>
        Private Shared Function ReadCheckpointImage(checkpoint As MergeCheckpoint) As LinearDngImage
            Dim resultFile = checkpoint.WorkResultPath
            If String.IsNullOrEmpty(resultFile) OrElse Not IO.File.Exists(resultFile) Then
                Throw New IO.FileNotFoundException("result of checkpoint missing", If(resultFile, ""))
            End If
            Dim image = If(FocusStackImageInput.IsStackImage(resultFile), FocusStackImageInput.Load(resultFile), LinearDngWriterService.ReadOwn(resultFile))
            If image Is Nothing Then Throw New IO.InvalidDataException("result of checkpoint not readable: " & IO.Path.GetFileName(resultFile))
            Return image
        End Function

        ''' <summary>Die Masken fuer einen Lauf, je Pfad eine Kopie; Nothing ohne.</summary>
        Private Function MasksForRun() As IReadOnlyDictionary(Of String, MergeShotMask)
            Dim result As New Dictionary(Of String, MergeShotMask)(StringComparer.Ordinal)
            For Each row In Rows
                If Not row.IsIncluded Then Continue For
                Dim mask = row.MaskForRun()
                If mask IsNot Nothing Then result(row.Source.Path) = mask
            Next
            Return If(result.Count = 0, Nothing, result)
        End Function

        ''' <summary>Das Raster einer neuen Maske im Seitenverhaeltnis der Aufnahmen.</summary>
        Private Function NewMask() As MergeShotMask
            Dim usable = _check?.Sources.FirstOrDefault(Function(s) s.Supported)
            Dim w = If(usable Is Nothing, 3, usable.Width), h = If(usable Is Nothing, 2, usable.Height)
            Dim scale = MaskLongSide / CDbl(Math.Max(1, Math.Max(w, h)))
            Dim mw = Math.Max(1, CInt(Math.Round(w * scale))), mh = Math.Max(1, CInt(Math.Round(h * scale)))
            Return New MergeShotMask With {.Width = mw, .Height = mh, .Values = New Single(mw * mh - 1) {}}
        End Function

        ' ── Bestandteile der Maske je Aufnahme ─────────────────────────────────
        ' Die Maske einer Aufnahme ist eine Maske des Editors (ImageMask) auf dem Raster der Maske:
        ' Quellbild = Raster, ohne Drehung und Zuschnitt, Anteile des Bildes = Prozent der Maske.
        ' Verlaeufe bleiben Verlaeufe mit Griffen; Pinsel, Rechteck, Lasso, Farbe, Motiv, Hintergrund,
        ' Helligkeit und Tiefe sind Raster-Bestandteile. Gerastert wird ueber
        ' ImageProcessor.BuildCombinedMaskRaster, wie im Editor.

        ''' <summary>Die Maske einer Aufnahme fuer die Bestandteile; legt sie an, wenn es keine gibt. Eine
        ''' Maske, die nur als Raster vorliegt (etwa aus einer Pruefung), wird zu einem gemalten
        ''' Bestandteil.</summary>
        Private Function EnsureShape(row As MergeShotRow) As ImageMask
            If row.Shape IsNot Nothing Then Return row.Shape
            Dim grid = If(row.Mask, NewMask())
            Dim shape As New ImageMask With {.SourceWidthPixels = grid.Width, .SourceHeightPixels = grid.Height}
            If row.Mask IsNot Nothing AndAlso Not row.Mask.IsEmpty() Then
                shape.AddComponent(RasterComponent(row.Mask.Values, grid.Width, grid.Height, "", "Add"))
            End If
            row.Shape = shape
            Return shape
        End Function

        ''' <summary>Ein Raster-Bestandteil ueber das ganze Maskenraster.</summary>
        Private Shared Function RasterComponent(values As Single(), width As Integer, height As Integer,
                                                kind As String, mode As String) As MaskComponent
            Return New MaskComponent With {
                .Kind = If(kind, ""), .Mode = If(mode, "Add"),
                .Left = 0, .Top = 0, .Right = width, .Bottom = height,
                .Raster = ToAlphaRaster(values, width, height)}
        End Function

        Private Shared Function ToAlphaRaster(values As Single(), width As Integer, height As Integer) As AlphaRaster
            Dim bytes(width * height - 1) As Byte
            For i = 0 To bytes.Length - 1
                bytes(i) = CByte(Math.Round(Math.Max(0.0F, Math.Min(1.0F, values(i))) * 255.0F))
            Next
            Return New AlphaRaster(width, height, bytes)
        End Function

        Private Shared Function FromAlphaRaster(raster As AlphaRaster, width As Integer, height As Integer) As Single()
            Dim values(width * height - 1) As Single
            If raster Is Nothing OrElse raster.Width <> width OrElse raster.Height <> height Then Return values
            Dim pixels = raster.Pixels
            For i = 0 To values.Length - 1
                values(i) = pixels(i) / 255.0F
            Next
            Return values
        End Function

        ''' <summary>Eine Pinselkorrektur eines Verlaufs auf dem ganzen Maskenraster: das Raster liegt an
        ''' seinem Rechteck (nach dem Verschieben eines Verlaufs auch teils daneben); ohne Korrektur leer.</summary>
        Private Shared Function CorrectionOnGrid(component As MaskComponent, raster As AlphaRaster, width As Integer, height As Integer) As Single()
            Dim values(width * height - 1) As Single
            If raster Is Nothing OrElse Not component.HasBrushCorrection Then Return values
            Dim rw = component.BrushRight - component.BrushLeft, rh = component.BrushBottom - component.BrushTop
            If raster.Width <> rw OrElse raster.Height <> rh Then Return values
            Dim pixels = raster.Pixels
            For y = 0 To rh - 1
                Dim gy = y + component.BrushTop
                If gy < 0 OrElse gy >= height Then Continue For
                For x = 0 To rw - 1
                    Dim gx = x + component.BrushLeft
                    If gx < 0 OrElse gx >= width Then Continue For
                    values(gy * width + gx) = pixels(y * rw + x) / 255.0F
                Next
            Next
            Return values
        End Function

        ''' <summary>Der bediente Bestandteil der gewaehlten Aufnahme (ausserhalb der Liste der letzte),
        ''' -1 ohne Bestandteile.</summary>
        Private Function ActiveComponentIndexOf(row As MergeShotRow) As Integer
            Dim count = If(row?.Shape Is Nothing, 0, row.Shape.ComponentCount)
            If count = 0 Then Return -1
            If row.ActiveComponentIndex < 0 OrElse row.ActiveComponentIndex >= count Then Return count - 1
            Return row.ActiveComponentIndex
        End Function

        ''' <summary>Eine Abschrift des Bestandteils an der Stelle; Aenderungen kommen ueber
        ''' <see cref="CommitComponent"/> zurueck (der erste liegt in den Feldern der Maske).</summary>
        Private Shared Function ComponentCopyAt(shape As ImageMask, index As Integer) As MaskComponent
            If shape Is Nothing Then Return Nothing
            Dim components = shape.GetComponents()
            If index < 0 OrElse index >= components.Count Then Return Nothing
            Return components(index)
        End Function

        Private Shared Sub CommitComponent(shape As ImageMask, index As Integer, component As MaskComponent)
            If shape Is Nothing OrElse component Is Nothing Then Return
            If index = 0 Then
                shape.SetPrimaryFromComponent(component)
            ElseIf shape.ExtraComponents IsNot Nothing AndAlso index - 1 < shape.ExtraComponents.Count Then
                shape.ExtraComponents(index - 1) = component
            End If
        End Sub

        ''' <summary>Rastert die Bestandteile der Aufnahme neu auf ihre Maske. Die Maske bleibt dasselbe
        ''' Objekt (die Werte werden ersetzt); ohne Bestandteile faellt sie weg.</summary>
        Private Sub RebuildMask(row As MergeShotRow)
            If row Is Nothing Then Return
            Dim shape = row.Shape
            If shape Is Nothing OrElse shape.ComponentCount = 0 Then
                row.Shape = Nothing
                row.Mask = Nothing
                Return
            End If
            Dim w = shape.SourceWidthPixels, h = shape.SourceHeightPixels
            Dim values As Single()
            Using raster = ImageProcessor.BuildCombinedMaskRaster(shape, w, h)
                ' Kante verfeinern wie im Editor: derselbe Filter auf der fertigen Maske, gefuehrt am
                ' gemerkten Bild; ohne Fuehrung oder bei 0 bleibt die Maske, wie sie ist.
                Dim cells = EdgeRefineCells(shape)
                Dim refined As SkiaSharp.SKBitmap = Nothing
                If raster IsNot Nothing AndAlso cells > 0 AndAlso row.EdgeGuide IsNot Nothing AndAlso
                   row.EdgeGuide.Width = w AndAlso row.EdgeGuide.Height = h Then
                    refined = ImageProcessor.RefineMaskWithGuide(raster, row.EdgeGuide, cells, protectInterior:=True)
                End If
                Using refined
                    values = If(MergeMaskSources.ToValues(If(refined, raster), w, h), New Single(w * h - 1) {})
                End Using
            End Using
            If row.Mask Is Nothing OrElse row.Mask.Width <> w OrElse row.Mask.Height <> h Then
                row.Mask = New MergeShotMask With {.Width = w, .Height = h, .Values = values}
            Else
                row.Mask.Values = values
                row.RaiseMaskChanged()
            End If
        End Sub

        ''' <summary>Wurden Masken bearbeitet, seit der letzte Zwischenstand sie festhielt? Dann gingen die
        ''' Aenderungen beim Zurueckholen eines Zwischenstands oder beim Verlassen verloren, und es wird
        ''' vorher gefragt.</summary>
        Private _masksEditedSinceCheckpoint As Boolean

        ''' <summary>Merkt den Stand der Maske der Aufnahme fuer Rueckgaengig.</summary>
        Private Sub PushMaskUndo(row As MergeShotRow)
            _masksEditedSinceCheckpoint = True
            _sliderUndoKey = ""
            _maskUndo.Add((row, row.Shape?.Clone(), row.ActiveComponentIndex))
            While _maskUndo.Count > MaskUndoDepth
                _maskUndo.RemoveAt(0)
            End While
        End Sub

        ''' <summary>Nach jeder Aenderung an den Bestandteilen: Raster, Liste, Griffe, Anzeige, Vorschau.</summary>
        Private Sub AfterShapeChange(row As MergeShotRow, Optional refreshPreview As Boolean = True)
            RebuildMask(row)
            RefreshMaskComponentRows()
            RaiseGradientSettingsChanged()
            RaiseSelectedMaskChanged()
            UpdateMaskOverlay()
            Me.RaisePropertyChanged(NameOf(HasAnyMask))
            If refreshPreview Then SchedulePreviewRefresh()
        End Sub

        ' Der laufende Strich: welcher Bestandteil, und die beiden Raster, die er hebt bzw. senkt (bei
        ' einem gemalten Bestandteil sein Raster; bei einem Verlauf dessen Pinselkorrektur hinzu und
        ' weg, wie im Editor). Die Zeile wird zu Beginn gemerkt: ein Wechsel der Aufnahme mitten im Zug
        ' (BILD-Tasten, Mausrad) darf den Strich nicht in eine andere Maske schreiben.
        Private _strokeRow As MergeShotRow
        Private _shapeRow As MergeShotRow
        Private _gradientRow As MergeShotRow
        Private _strokeIndex As Integer = -1
        Private _strokeRaise As Single()
        Private _strokeLower As Single()
        Private _strokeOnGradient As Boolean
        Private _strokeRaiseIsAdd As Boolean
        ' Fuer "An Kanten halten": der Stand vor dem Strich und seine Punkte auf dem Raster.
        Private _strokeStartRaise As Single()
        Private _strokeStartLower As Single()
        Private ReadOnly _strokePoints As New List(Of SkiaSharp.SKPoint)()
        Private _strokeRadiusCells As Double

        Private _maskBrushFollowsContent As Boolean
        Private _maskBrushContentTolerance As Double = 20

        ''' <summary>Der Pinsel haelt an Kanten wie im Editor (EditorViewModel.MaskBrushFollowsContent): er
        ''' deckt nur, was der Farbe unter der Pinselmitte aehnelt und mit ihr zusammenhaengt, verglichen
        ''' an der eigenen, ausgerichteten Aufnahme der Maske (bei einem frueheren Ergebnis an dessen Bild).
        ''' Gerechnet mit ImageProcessor.BuildContentMatchWeights beim Loslassen. Eine Einstellung des
        ''' Werkzeugs, nicht je Aufnahme gespeichert.</summary>
        Public Property MaskBrushFollowsContent As Boolean
            Get
                Return _maskBrushFollowsContent
            End Get
            Set(value As Boolean)
                If _maskBrushFollowsContent = value Then Return
                Me.RaiseAndSetIfChanged(_maskBrushFollowsContent, value)
                If value Then PrefetchShotGuide()
            End Set
        End Property

        ''' <summary>Wie weit eine Farbe von der unter der Pinselmitte abweichen darf, 1 bis 100, wie im Editor.</summary>
        Public Property MaskBrushContentTolerance As Double
            Get
                Return _maskBrushContentTolerance
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_maskBrushContentTolerance, Math.Max(1, Math.Min(100, value)))
            End Set
        End Property

        ''' <summary>Rechnet die Fuehrung der gewaehlten Zeile im Hintergrund vor, damit der erste Strich
        ''' mit "An Kanten halten" nicht warten muss.</summary>
        Private Async Sub PrefetchShotGuide()
            ' Eine Rechnung zur Zeit: jeder Versuch zu malen, solange sie laeuft, ruft wieder hierher.
            If _prefetchingGuide OrElse Not _maskBrushFollowsContent OrElse _selectedRow Is Nothing Then Return
            _prefetchingGuide = True
            Try
                Await EnsureShotGuideAsync(_selectedRow)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.BrushGuide", ex)
            Finally
                _prefetchingGuide = False
            End Try
        End Sub

        Private _prefetchingGuide As Boolean

        ''' <summary>Passt die gemerkte Fuehrung noch zur Zeile?</summary>
        Private Function HasCurrentShotGuide(row As MergeShotRow) As Boolean
            Return row?.EdgeGuide IsNot Nothing AndAlso String.Equals(row.EdgeGuideKey, EdgeGuideKey(row), StringComparison.Ordinal)
        End Function

        ''' <summary>Beginnt einen Strich auf der Maske der gewaehlten Aufnahme; merkt den alten Stand fuer
        ''' Rueckgaengig. Der Pinsel malt in den bedienten Bestandteil (ein Verlauf bekommt eine
        ''' Pinselkorrektur wie im Editor); ohne Bestandteil legt er einen gemalten an. Der Radierer
        ''' nimmt aus dem bedienten Bestandteil. False ohne gewaehlte Aufnahme oder Maskenwerkzeug.</summary>
        Public Function BeginMaskStroke() As Boolean
            Dim row = _selectedRow
            If row Is Nothing OrElse Not IsMaskPaintActive OrElse _isRunning Then Return False
            Dim erasing = _stageTool = MergeStageTool.MaskEraser
            Dim index = ActiveComponentIndexOf(row)
            If index < 0 AndAlso erasing AndAlso (row.Mask Is Nothing OrElse row.Mask.IsEmpty()) Then Return False
            ' An Kanten halten braucht das Bild, an dem verglichen wird; ohne es kein blinder Strich.
            If _maskBrushFollowsContent AndAlso Not HasCurrentShotGuide(row) Then
                StatusText = LocalizationService.T("Bild wird für den Pinsel gelesen…")
                PrefetchShotGuide()
                Return False
            End If
            PushMaskUndo(row)
            Dim shape = EnsureShape(row)
            index = ActiveComponentIndexOf(row)
            If index < 0 Then
                If erasing Then
                    _maskUndo.RemoveAt(_maskUndo.Count - 1)
                    Return False
                End If
                shape.AddComponent(RasterComponent(New Single(shape.SourceWidthPixels * shape.SourceHeightPixels - 1) {},
                                                   shape.SourceWidthPixels, shape.SourceHeightPixels, "", "Add"))
                index = shape.ComponentCount - 1
                row.ActiveComponentIndex = index
            End If
            Dim component = ComponentCopyAt(shape, index)
            Dim w = shape.SourceWidthPixels, h = shape.SourceHeightPixels
            HoldPreviewForDrag()
            _strokeRow = row
            _strokeIndex = index
            _strokeOnGradient = component.IsGradient
            If _strokeOnGradient Then
                Dim add = CorrectionOnGrid(component, component.BrushAddRaster, w, h)
                Dim subtract = CorrectionOnGrid(component, component.BrushSubtractRaster, w, h)
                _strokeRaiseIsAdd = Not erasing
                _strokeRaise = If(erasing, subtract, add)
                _strokeLower = If(erasing, add, subtract)
            Else
                Dim raster = FromAlphaRaster(component.Raster, w, h)
                _strokeRaise = If(erasing, Nothing, raster)
                _strokeLower = If(erasing, raster, Nothing)
            End If
            _strokeLast = Nothing
            _strokePoints.Clear()
            _strokeStartRaise = CType(_strokeRaise?.Clone(), Single())
            _strokeStartLower = CType(_strokeLower?.Clone(), Single())
            RefreshMaskComponentRows()
            Return True
        End Function

        ''' <summary>Schreibt die Raster des laufenden Strichs in seinen Bestandteil.</summary>
        Private Sub CommitStroke(row As MergeShotRow)
            Dim shape = row?.Shape
            Dim component = ComponentCopyAt(shape, _strokeIndex)
            If component Is Nothing Then Return
            Dim w = shape.SourceWidthPixels, h = shape.SourceHeightPixels
            If _strokeOnGradient Then
                Dim add = If(_strokeRaiseIsAdd, _strokeRaise, _strokeLower)
                Dim subtract = If(_strokeRaiseIsAdd, _strokeLower, _strokeRaise)
                component.BrushAddRaster = ToAlphaRaster(add, w, h)
                component.BrushSubtractRaster = ToAlphaRaster(subtract, w, h)
                component.BrushLeft = 0 : component.BrushTop = 0 : component.BrushRight = w : component.BrushBottom = h
            Else
                component.Raster = ToAlphaRaster(If(_strokeRaise, _strokeLower), w, h)
                component.Left = 0 : component.Top = 0 : component.Right = w : component.Bottom = h
            End If
            CommitComponent(shape, _strokeIndex, component)
        End Sub

        ''' <summary>Ein einzelner Punkt des Strichs, siehe <see cref="PaintMaskAlong"/>.</summary>
        Public Sub PaintMaskAt(u As Double, v As Double)
            PaintMaskAlong({New Avalonia.Point(u, v)})
        End Sub

        ''' <summary>Alle Punkte einer Bewegung des Strichs in ihrer Reihenfolge (Anteile 0 bis 1 des
        ''' Bildes). Tupfer im Abstand eines Viertels des Radius entlang des Wegs: gemessen am Pinsel
        ''' ist er auf dem Bildschirm bei jedem Zoom gleich fein, und er haengt nicht an der Zahl der
        ''' Punkte, sonst naehme der weiche Radierer mit einer schnelleren Maus mehr weg. Maske und Anzeige kommen einmal je
        ''' Bewegung nach, und nur, wenn ein Tupfer dazukam.</summary>
        Public Sub PaintMaskAlong(points As IReadOnlyList(Of Avalonia.Point))
            Dim row = _strokeRow
            Dim shape = row?.Shape
            If shape Is Nothing OrElse _strokeIndex < 0 OrElse Not IsMaskPaintActive Then Return
            Dim w = shape.SourceWidthPixels, h = shape.SourceHeightPixels
            Dim radiusCells = Math.Max(0.5, _brushSize * Math.Max(w, h) / 2.0)
            _strokeRadiusCells = radiusCells
            Dim painted = False
            For Each point In points
                If PaintStrokePoint(w, h, point.X * w, point.Y * h, radiusCells) Then painted = True
            Next
            If Not painted Then Return
            CommitStroke(row)
            RebuildMask(row)
            UpdateMaskOverlay()
        End Sub

        ''' <summary>Fuehrt den Strich bis zu einem Punkt des Rasters. True, wenn dabei ein Tupfer fiel; ein
        ''' kuerzerer Rest wartet auf den naechsten Punkt.</summary>
        Private Function PaintStrokePoint(w As Integer, h As Integer, x As Double, y As Double, radiusCells As Double) As Boolean
            _strokePoints.Add(New SkiaSharp.SKPoint(CSng(x), CSng(y)))
            If _strokeLast.HasValue Then
                Dim dx = x - _strokeLast.Value.X, dy = y - _strokeLast.Value.Y
                Dim distance = Math.Sqrt(dx * dx + dy * dy)
                Dim stepLength = Math.Max(0.5, radiusCells / 4.0)
                Dim steps = CInt(Math.Floor(distance / stepLength))
                For i = 1 To steps
                    Dim t = i * stepLength / distance
                    Dab(w, h, _strokeLast.Value.X + dx * t, _strokeLast.Value.Y + dy * t, radiusCells)
                Next
                If steps > 0 Then _strokeLast = (_strokeLast.Value.X + dx * steps * stepLength / distance, _strokeLast.Value.Y + dy * steps * stepLength / distance)
                Return steps > 0
            End If
            Dab(w, h, x, y, radiusCells)
            _strokeLast = (x, y)
            Return True
        End Function

        ''' <summary>Ein Tupfer: innen voll, nach aussen ueber den weichen Rand abfallend (Haerte 1 hart).
        ''' Hebt das eine Raster des Strichs auf das Maximum und senkt das andere.</summary>
        Private Sub Dab(width As Integer, height As Integer, cx As Double, cy As Double, radius As Double)
            Dim inner = radius * _brushHardness
            Dim x0 = Math.Max(0, CInt(Math.Floor(cx - radius))), x1 = Math.Min(width - 1, CInt(Math.Ceiling(cx + radius)))
            Dim y0 = Math.Max(0, CInt(Math.Floor(cy - radius))), y1 = Math.Min(height - 1, CInt(Math.Ceiling(cy + radius)))
            For y = y0 To y1
                For x = x0 To x1
                    Dim d = Math.Sqrt((x + 0.5 - cx) ^ 2 + (y + 0.5 - cy) ^ 2)
                    If d > radius Then Continue For
                    Dim falloff = If(d <= inner OrElse radius <= inner, 1.0, 1.0 - (d - inner) / (radius - inner))
                    Dim amount = CSng(falloff * _brushOpacity)
                    Dim p = y * width + x
                    If _strokeRaise IsNot Nothing Then _strokeRaise(p) = Math.Max(_strokeRaise(p), amount)
                    If _strokeLower IsNot Nothing Then _strokeLower(p) = Math.Max(0.0F, _strokeLower(p) * (1.0F - amount))
                Next
            Next
        End Sub

        ''' <summary>Ende des Strichs: Liste und Anzeige nachziehen; die Vorschau rechnet neu, wenn sie das
        ''' ohne Decode kann.</summary>
        Public Sub EndMaskStroke()
            Dim row = _strokeRow
            If row Is Nothing Then Return
            If _maskBrushFollowsContent AndAlso _strokeIndex >= 0 AndAlso _strokePoints.Count > 0 AndAlso HasCurrentShotGuide(row) Then
                KeepStrokeToContent(row)
            End If
            _strokeLast = Nothing
            _strokeIndex = -1
            _strokeRaise = Nothing
            _strokeLower = Nothing
            _strokeStartRaise = Nothing
            _strokeStartLower = Nothing
            _strokePoints.Clear()
            _strokeRow = Nothing
            ' Begann waehrend des Strichs ein Lauf, steckt der Rest nicht in seinem Zwischenstand.
            _masksEditedSinceCheckpoint = True
            AfterShapeChange(row)
        End Sub

        ''' <summary>An Kanten halten beim Loslassen, wie im Editor: der Strich wirkt je Rasterpunkt nur so
        ''' weit, wie ImageProcessor.BuildContentMatchWeights ihm an der Fuehrung der Zeile Gewicht gibt;
        ''' der Rest geht auf den Stand vor dem Strich zurueck.</summary>
        Private Sub KeepStrokeToContent(row As MergeShotRow)
            Dim guide = row.EdgeGuide
            Dim w = guide.Width, h = guide.Height
            Dim weights = ImageProcessor.BuildContentMatchWeights(guide, New SkiaSharp.SKRectI(0, 0, w, h), _strokePoints,
                                                                  CSng(_strokeRadiusCells), CSng(_maskBrushContentTolerance / 100.0),
                                                                  contiguous:=True)
            If weights Is Nothing Then Return
            For Each pair In {(Stroked:=_strokeRaise, Start:=_strokeStartRaise), (Stroked:=_strokeLower, Start:=_strokeStartLower)}
                If pair.Stroked Is Nothing OrElse pair.Start Is Nothing OrElse pair.Stroked.Length <> weights.Length Then Continue For
                For p = 0 To weights.Length - 1
                    pair.Stroked(p) = pair.Start(p) + (pair.Stroked(p) - pair.Start(p)) * (weights(p) / 255.0F)
                Next
            Next
            CommitStroke(row)
            RebuildMask(row)
            UpdateMaskOverlay()
        End Sub

        ''' <summary>Nimmt den letzten Schritt an den Masken zurueck (Strich, Bestandteil, Griff, Liste,
        ''' Loeschen). Waehrend eines Zugs siehe <see cref="UndoMaskDuringGesture"/>.</summary>
        Public Sub UndoMask()
            If _maskUndo.Count = 0 OrElse _isRunning Then Return
            If UndoMaskDuringGesture() Then Return
            TakeBackMaskStep()
            RebaseGestureOnMasks()
        End Sub

        Private Sub TakeBackMaskStep()
            _sliderUndoKey = ""
            Dim last = _maskUndo(_maskUndo.Count - 1)
            _maskUndo.RemoveAt(_maskUndo.Count - 1)
            last.Row.Shape = last.Shape?.Clone()
            last.Row.ActiveComponentIndex = last.Active
            AfterShapeChange(last.Row)
        End Sub

        Public Sub ClearSelectedMask()
            Dim row = _selectedRow
            If row Is Nothing OrElse (row.Mask Is Nothing AndAlso row.Shape Is Nothing) OrElse _isRunning Then Return
            EnsureShape(row)
            PushMaskUndo(row)
            row.Shape = Nothing
            row.ActiveComponentIndex = -1
            AfterShapeChange(row)
        End Sub

        ' ── Liste der Bestandteile (gemeinsam mit dem Editor) ──────────────────

        Public ReadOnly Property SelectMaskComponentCommand As ICommand
        Public ReadOnly Property RemoveMaskComponentCommand As ICommand
        Public ReadOnly Property ToggleMaskComponentVisibleCommand As ICommand
        Public ReadOnly Property MoveMaskComponentUpCommand As ICommand
        Public ReadOnly Property MoveMaskComponentDownCommand As ICommand
        Public ReadOnly Property CycleMaskComponentModeCommand As ICommand

        ''' <summary>Die Bestandteile der Maske der gewaehlten Aufnahme als Zeilen, wie im Editor.</summary>
        Public ReadOnly Property MaskComponentRows As New ObservableCollection(Of MaskComponentRow)()

        ''' <summary>Gibt es Bestandteile? Anders als im Editor schon ab einem: hier ist die Liste der
        ''' einzige Ort, der sagt, woraus die Maske besteht, und an ihr waehlt man den Verlauf, dessen
        ''' Griffe man fassen will.</summary>
        Public ReadOnly Property HasMaskComponents As Boolean
            Get
                Return MaskComponentRows.Count > 0
            End Get
        End Property

        Private Sub RefreshMaskComponentRows()
            MaskComponentRows.Clear()
            Dim row = _selectedRow
            If row?.Shape IsNot Nothing Then
                Dim components = row.Shape.GetComponents()
                Dim active = ActiveComponentIndexOf(row)
                For i = 0 To components.Count - 1
                    MaskComponentRows.Add(New MaskComponentRow(i, components(i), i = active, components.Count))
                Next
            End If
            Me.RaisePropertyChanged(NameOf(HasMaskComponents))
        End Sub

        ''' <summary>Einen Bestandteil zum bedienten machen (Pinsel malt hinein, Griffe gehoeren ihm).</summary>
        Public Sub SelectMaskComponent(index As Integer)
            Dim row = _selectedRow
            If row?.Shape Is Nothing OrElse index < 0 OrElse index >= row.Shape.ComponentCount Then Return
            row.ActiveComponentIndex = index
            ' Ein Verlauf zeigt seine Griffe mit seinem Werkzeug; ausser beim Malen wechselt es dorthin.
            Dim component = ComponentCopyAt(row.Shape, index)
            If component IsNot Nothing AndAlso component.IsGradient AndAlso Not IsMaskPaintActive Then
                StageTool = If(component.IsRadialGradient, MergeStageTool.MaskRadial, MergeStageTool.MaskLinear)
            End If
            RefreshMaskComponentRows()
            RaiseGradientSettingsChanged()
        End Sub

        Public Sub RemoveMaskComponent(index As Integer)
            Dim row = _selectedRow
            If row?.Shape Is Nothing OrElse _isRunning OrElse index < 0 OrElse index >= row.Shape.ComponentCount Then Return
            PushMaskUndo(row)
            row.Shape.RemoveComponentAt(index)
            row.ActiveComponentIndex = -1
            AfterShapeChange(row)
        End Sub

        Public Sub ToggleMaskComponentVisible(index As Integer)
            Dim row = _selectedRow
            If row?.Shape Is Nothing OrElse _isRunning OrElse index < 0 OrElse index >= row.Shape.ComponentCount Then Return
            PushMaskUndo(row)
            If Not row.Shape.ToggleComponentVisible(index) Then
                _maskUndo.RemoveAt(_maskUndo.Count - 1)
                Return
            End If
            AfterShapeChange(row)
        End Sub

        ''' <summary>Verschiebt einen Bestandteil (-1 nach oben, +1 nach unten); der bediente wandert mit.</summary>
        Public Sub MoveMaskComponent(index As Integer, delta As Integer)
            Dim row = _selectedRow
            If row?.Shape Is Nothing OrElse _isRunning Then Return
            Dim target = index + delta
            Dim count = row.Shape.ComponentCount
            If index < 0 OrElse index >= count OrElse target < 0 OrElse target >= count Then Return
            PushMaskUndo(row)
            Dim active = ActiveComponentIndexOf(row)
            row.Shape.MoveComponent(index, target)
            If active = index Then
                row.ActiveComponentIndex = target
            ElseIf active = target Then
                row.ActiveComponentIndex = index
            End If
            AfterShapeChange(row)
        End Sub

        ''' <summary>Hinzufuegen, abziehen, schneiden, und wieder von vorn; der erste hat keinen Modus.</summary>
        Public Sub CycleMaskComponentMode(index As Integer)
            Dim row = _selectedRow
            If row?.Shape Is Nothing OrElse _isRunning OrElse index <= 0 Then Return
            Dim isPrimary = False
            Dim component = row.Shape.ComponentAt(index, isPrimary)
            If component Is Nothing Then Return
            PushMaskUndo(row)
            component.Mode = MaskComponent.NextMode(component.Mode)
            AfterShapeChange(row)
        End Sub

        ' ── Griffe eines Verlaufs (gemeinsame Geometrie: MaskGradientHandles) ──

        Private _gradientHandle As Integer = MaskGradientHandles.NoHandle
        Private _gradientRefX, _gradientRefY As Double
        Private _gradientSlopX, _gradientSlopY As Double
        ''' <summary>Der laufende Zug an einem linearen Verlauf; Nothing beim radialen.</summary>
        Private _linearGradientDrag As LinearGradientDrag
        Private _gradientMoveStart, _gradientMoveEnd As (X As Double, Y As Double)
        Private _gradientMoveBrush As (Left As Integer, Top As Integer, Right As Integer, Bottom As Integer)
        ''' <summary>Hat der laufende Zug schon seinen Schritt? Er entsteht mit der ersten echten Aenderung,
        ''' ein blosser Klick hinterlaesst keinen (wie im Editor).</summary>
        Private _gradientStepPushed As Boolean

        ' ── Kante verfeinern (gemeinsames Steuerelement MaskEdgeRefineSettings) ─────
        ' Wie im Editor ein Wert der Maske (ImageMask.EdgeRefineRadius, Bildpunkte der Quelle, 0 bis
        ' 128) und derselbe Fuehrungsfilter (ImageProcessor.RefineMaskWithGuide, Inneres geschuetzt).
        ' Gefuehrt wird an der EIGENEN Aufnahme der Maske, so ausgerichtet, wie der Kern sie gelegt hat
        ' (Entscheidung 2026-12-21): unabhaengig davon, was die Ansicht gerade zeigt, und beim Wieder-
        ' oeffnen (V5) gleich wieder herzustellen. Sie wird wie die Aufnahme links entwickelt
        ' (RenderShotLayers), aufs Maskenraster gebracht und mit ihrem Schluessel (Pfad, Helligkeit,
        ' Ausrichtung, Ergebnisgroesse) an der Aufnahme gemerkt; aendert sich die Ausrichtung nach
        ' einem Lauf, wird sie neu geholt.

        ''' <summary>Wie im Editor: nur, wenn die Maske etwas anderes als Verlaeufe traegt (ein reiner
        ''' Verlauf hat keine Kante, der etwas folgen koennte).</summary>
        Public ReadOnly Property ShowMaskEdgeRefine As Boolean
            Get
                Dim shape = _selectedRow?.Shape
                Return IsMaskToolActive AndAlso shape IsNot Nothing AndAlso shape.GetComponents().Any(Function(c) Not c.IsGradient)
            End Get
        End Property

        Public Property MaskEdgeRefine As Double
            Get
                Return If(_selectedRow?.Shape?.EdgeRefineRadius, 0.0)
            End Get
            Set(value As Double)
                Dim row = _selectedRow
                Dim shape = row?.Shape
                If shape Is Nothing OrElse _isRunning Then Return
                Dim clamped = Math.Round(Math.Max(0, Math.Min(ImageProcessor.MaskEdgeRefineMaxPixels, value)))
                If Math.Abs(shape.EdgeRefineRadius - clamped) < 0.0001 Then Return
                Dim key = row.Source.Path & "|edge"
                If key <> _sliderUndoKey Then PushMaskUndo(row)
                _sliderUndoKey = key
                shape.EdgeRefineRadius = clamped
                RebuildMask(row)
                UpdateMaskOverlay()
                Me.RaisePropertyChanged(NameOf(MaskEdgeRefine))
                Me.RaisePropertyChanged(NameOf(HasAnyMask))
                SchedulePreviewRefresh()
                ' Fehlt die Fuehrung noch oder passt sie nicht mehr, wird sie geholt und die Maske danach
                ' neu gerastert (bis dahin unverfeinert).
                StartEdgeGuide(row)
            End Set
        End Property

        Private Async Sub StartEdgeGuide(row As MergeShotRow)
            Try
                Await EnsureEdgeGuideAsync(row)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.EdgeGuide", ex)
            End Try
        End Sub

        ''' <summary>Der Schluessel der Fuehrung einer Aufnahme: Pfad, Helligkeit (HDR), Ausrichtung und
        ''' Ergebnisgroesse.</summary>
        Private Function EdgeGuideKey(row As MergeShotRow) As String
            Dim offset = If(IsHdr, row.PreviewExposureOffset, 0.0)
            Dim alignment = AlignmentFor(row.Source.Path)
            Dim field = AlignmentFieldFor(row.Source.Path)
            Return row.Source.Path & "|" & offset.ToString("0.00", CultureInfo.InvariantCulture) & "|" &
                   AlignmentKey(alignment, field) &
                   "|" & _resultPixelWidth.ToString(CultureInfo.InvariantCulture) & "x" & _resultPixelHeight.ToString(CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Holt die Fuehrung der Kante fuer die Aufnahme, wenn sie fehlt oder nicht mehr passt:
        ''' ihre eigene, ausgerichtete Aufnahme auf dem Maskenraster. Danach wird die Maske neu gerastert.
        ''' Ohne Verfeinerung geschieht nichts.</summary>
        Public Async Function EnsureEdgeGuideAsync(row As MergeShotRow) As Task
            Dim shape = row?.Shape
            If shape Is Nothing OrElse shape.EdgeRefineRadius <= 0 Then Return
            If Not Await EnsureShotGuideAsync(row) OrElse row.Shape Is Nothing Then Return
            RebuildMask(row)
            If row Is _selectedRow Then UpdateMaskOverlay()
            SchedulePreviewRefresh()
        End Function

        ''' <summary>Die eigene, ausgerichtete Aufnahme der Zeile auf dem Maskenraster (<see cref="MergeShotRow.EdgeGuide"/>),
        ''' an der Kante verfeinern und der Pinsel mit Farbtoleranz fuehren; gerechnet, wenn sie fehlt oder
        ''' nicht mehr passt. True, wenn danach eine passende da ist.</summary>
        Private Async Function EnsureShotGuideAsync(row As MergeShotRow) As Task(Of Boolean)
            If row Is Nothing Then Return False
            Dim key = EdgeGuideKey(row)
            If row.EdgeGuide IsNot Nothing AndAlso String.Equals(row.EdgeGuideKey, key, StringComparison.Ordinal) Then Return True
            Dim offset = If(IsHdr, row.PreviewExposureOffset, 0.0)
            Dim alignment = AlignmentFor(row.Source.Path)
            Dim field = AlignmentFieldFor(row.Source.Path)
            Dim width = _resultPixelWidth, height = _resultPixelHeight
            Dim grid = If(row.Shape IsNot Nothing, (Width:=row.Shape.SourceWidthPixels, Height:=row.Shape.SourceHeightPixels),
                          (Width:=If(row.Mask, NewMask()).Width, Height:=If(row.Mask, NewMask()).Height))
            Dim gw = grid.Width, gh = grid.Height
            Dim path = row.Source.Path
            ' Bei einem frueheren Ergebnis fuehrt dessen eigenes Bild.
            Dim resultShown = row.ResultSource?.ResultBitmap
            Dim guide = Await Task.Run(Function()
                                           Dim shown = If(resultShown, RenderShotLayers(path, offset, alignment, width, height, False, field:=field)?.Shot)
                                           Using shot = ToSkBitmap(shown)
                                               If shot Is Nothing Then Return CType(Nothing, SkiaSharp.SKBitmap)
                                               Dim scaled As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(gw, gh, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
                                               shot.ScalePixels(scaled, New SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear))
                                               Return scaled
                                           End Using
                                       End Function)
            If guide Is Nothing Then Return False
            ' Inzwischen geaendert (anderer Lauf)? Dann gilt diese Fuehrung nicht.
            If Not String.Equals(EdgeGuideKey(row), key, StringComparison.Ordinal) Then
                guide.Dispose()
                Return False
            End If
            row.EdgeGuide?.Dispose()
            row.EdgeGuide = guide
            row.EdgeGuideKey = key
            Return True
        End Function

        ''' <summary>Der Radius in Punkten des Maskenrasters: der Regler meint Punkte der Quelle.</summary>
        Private Function EdgeRefineCells(shape As ImageMask) As Integer
            Dim usable = _check?.Sources.FirstOrDefault(Function(s) s.Supported)
            Dim sourceLong = If(usable Is Nothing, 0, Math.Max(usable.Width, usable.Height))
            Dim gridLong = Math.Max(shape.SourceWidthPixels, shape.SourceHeightPixels)
            If sourceLong <= 0 OrElse shape.EdgeRefineRadius <= 0 Then Return 0
            Return Math.Max(1, CInt(Math.Round(Math.Min(ImageProcessor.MaskEdgeRefineMaxPixels, shape.EdgeRefineRadius) * gridLong / sourceLong)))
        End Function

        ''' <summary>Der bediente Bestandteil der gewaehlten Aufnahme, wenn er ein Verlauf ist und ein
        ''' Maskenwerkzeug aktiv ist: Start X/Y, Ende X/Y in Prozent des Bildes, Stauchung, Uebergang,
        ''' 1 = radial, 1 = umgekehrt, beim linearen dazu seine drei Linien; der Aufbau von EditorViewModel.GradientGeometry (die Arbeitsflaeche
        ''' hat weder Drehung noch Zuschnitt, Anzeige und Quelle sind dasselbe). Nothing sonst.</summary>
        Public ReadOnly Property GradientGeometry As Double()
            Get
                ' Griffe gibt es mit den beiden Verlaufswerkzeugen; mit Pinsel, Rechteck oder Lasso
                ' meint ein Zug auf dem Verlauf etwas anderes.
                If _stageTool <> MergeStageTool.MaskLinear AndAlso _stageTool <> MergeStageTool.MaskRadial Then Return Nothing
                Dim row = _selectedRow
                Dim c = ComponentCopyAt(row?.Shape, ActiveComponentIndexOf(row))
                If c Is Nothing OrElse Not c.IsGradient Then Return Nothing
                Dim geo = New Double() {c.GradientStartXPercent, c.GradientStartYPercent, c.GradientEndXPercent, c.GradientEndYPercent,
                                        c.GradientRadiusRatio, c.GradientFeatherPercent,
                                        If(c.IsRadialGradient, 1.0, 0.0), If(c.Inverted, 1.0, 0.0)}
                If c.IsRadialGradient Then Return geo
                Return MaskGradientHandles.LinearGeometry(geo, c, row.Shape.SourceWidthPixels, row.Shape.SourceHeightPixels,
                                                          Function(x, y) New SkiaSharp.SKPoint(CSng(x), CSng(y)))
            End Get
        End Property

        ' ── Regler des bedienten Verlaufs (gemeinsames Steuerelement GradientMaskSettings) ──
        ' Dieselben Eigenschaften wie im Editor; geaendert wird der bediente Bestandteil der gewaehlten
        ' Aufnahme. Ein Zug am Regler ist EIN Schritt fuer Rueckgaengig.

        Private _sliderUndoKey As String = ""

        ''' <summary>Die Regler gelten mit den beiden Verlaufswerkzeugen.</summary>
        Public ReadOnly Property ShowGradientControls As Boolean
            Get
                Return _stageTool = MergeStageTool.MaskLinear OrElse _stageTool = MergeStageTool.MaskRadial
            End Get
        End Property

        Private Function ActiveGradient() As MaskComponent
            Dim row = _selectedRow
            Dim c = ComponentCopyAt(row?.Shape, ActiveComponentIndexOf(row))
            Return If(c IsNot Nothing AndAlso c.IsGradient, c, Nothing)
        End Function

        Public ReadOnly Property HasSelectedGradientMask As Boolean
            Get
                Return ActiveGradient() IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property ShowRadialRatioControl As Boolean
            Get
                Dim c = ActiveGradient()
                If c IsNot Nothing Then Return c.IsRadialGradient
                Return _stageTool = MergeStageTool.MaskRadial
            End Get
        End Property

        Public Property GradientFeatherPercent As Double
            Get
                Return If(ActiveGradient()?.GradientFeatherPercent, MergeMaskSources.DefaultGradientFeatherPercent)
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                ChangeActiveGradient(NameOf(GradientFeatherPercent), Function(c)
                                                                        If Math.Abs(c.GradientFeatherPercent - v) <= 0.0001 Then Return False
                                                                        c.GradientFeatherPercent = v
                                                                        Return True
                                                                    End Function)
            End Set
        End Property

        Public Property GradientRadiusRatio As Double
            Get
                Return If(ActiveGradient()?.GradientRadiusRatio, 1.0)
            End Get
            Set(value As Double)
                Dim v = Math.Max(MaskGradientHandles.MinRadiusRatio, Math.Min(MaskGradientHandles.MaxRadiusRatio, value))
                ChangeActiveGradient(NameOf(GradientRadiusRatio), Function(c)
                                                                     If Math.Abs(c.GradientRadiusRatio - v) <= 0.0001 Then Return False
                                                                     c.GradientRadiusRatio = v
                                                                     Return True
                                                                 End Function)
            End Set
        End Property

        ''' <summary>Der Schalter fuer den naechsten linearen Verlauf, wenn keiner bedient wird.</summary>
        Private _gradientTwoSided As Boolean

        ''' <summary>Der lineare Verlauf laeuft nach beiden Seiten aus, wie im Editor.</summary>
        Public Property GradientTwoSided As Boolean
            Get
                Dim c = ActiveGradient()
                Return If(c IsNot Nothing AndAlso c.IsLinearGradient, c.GradientTwoSided, _gradientTwoSided)
            End Get
            Set(value As Boolean)
                _gradientTwoSided = value
                ChangeActiveGradient(NameOf(GradientTwoSided), Function(c) MaskGradientHandles.SetTwoSided(c, value))
                ' Ein Schalter ist kein Reglerzug: jedes Umlegen ist ein eigener Schritt.
                _sliderUndoKey = ""
                ' Der Umbau verteilt den Uebergang neu, ohne dass sich die Lage aendert.
                RaiseGradientSettingsChanged()
            End Set
        End Property

        ''' <summary>Den Schalter gibt es nur fuer den linearen Verlauf.</summary>
        Public ReadOnly Property ShowTwoSidedControl As Boolean
            Get
                Dim c = ActiveGradient()
                If c IsNot Nothing Then Return c.IsLinearGradient
                Return _stageTool = MergeStageTool.MaskLinear
            End Get
        End Property

        Public Property GradientInverted As Boolean
            Get
                Dim c = ActiveGradient()
                Return c IsNot Nothing AndAlso c.Inverted
            End Get
            Set(value As Boolean)
                ChangeActiveGradient(NameOf(GradientInverted), Function(c)
                                                                  If c.Inverted = value Then Return False
                                                                  c.Inverted = value
                                                                  Return True
                                                              End Function)
            End Set
        End Property

        Public Property GradientAngleDegrees As Double
            Get
                Dim shape = _selectedRow?.Shape
                Dim c = ActiveGradient()
                If shape Is Nothing OrElse c Is Nothing Then Return 0
                Return MaskGradientHandles.AxisAngleDegrees(c, shape.SourceWidthPixels, shape.SourceHeightPixels)
            End Get
            Set(value As Double)
                Dim shape = _selectedRow?.Shape
                If shape Is Nothing Then Return
                ChangeActiveGradient(NameOf(GradientAngleDegrees), Function(c)
                                                                      If Math.Abs(MaskGradientHandles.AxisAngleDegrees(c, shape.SourceWidthPixels, shape.SourceHeightPixels) - value) < 0.5 Then Return False
                                                                      Return MaskGradientHandles.RotateAxis(c, value, shape.SourceWidthPixels, shape.SourceHeightPixels)
                                                                  End Function)
            End Set
        End Property

        ''' <summary>Aendert den bedienten Verlauf ueber <paramref name="change"/> (True = geaendert):
        ''' Rueckgaengig einmal je Regler und Bestandteil, dann Raster, Griffe und Vorschau.</summary>
        Private Sub ChangeActiveGradient(propertyName As String, change As Func(Of MaskComponent, Boolean))
            Dim row = _selectedRow
            If row?.Shape Is Nothing OrElse _isRunning Then Return
            Dim index = ActiveComponentIndexOf(row)
            Dim c = ComponentCopyAt(row.Shape, index)
            If c Is Nothing OrElse Not c.IsGradient Then Return
            Dim key = row.Source.Path & "|" & index.ToString(CultureInfo.InvariantCulture) & "|" & propertyName
            Dim undoBefore = _maskUndo.Count
            If key <> _sliderUndoKey Then PushMaskUndo(row)
            If Not change(c) Then
                If _maskUndo.Count > undoBefore Then _maskUndo.RemoveAt(_maskUndo.Count - 1)
                Return
            End If
            _sliderUndoKey = key
            CommitComponent(row.Shape, index, c)
            RebuildMask(row)
            UpdateMaskOverlay()
            Me.RaisePropertyChanged(propertyName)
            Me.RaisePropertyChanged(NameOf(GradientGeometry))
            Me.RaisePropertyChanged(NameOf(HasAnyMask))
            SchedulePreviewRefresh()
        End Sub

        Private Sub RaiseGradientSettingsChanged()
            Me.RaisePropertyChanged(NameOf(ShowGradientControls))
            Me.RaisePropertyChanged(NameOf(HasSelectedGradientMask))
            Me.RaisePropertyChanged(NameOf(ShowRadialRatioControl))
            Me.RaisePropertyChanged(NameOf(GradientFeatherPercent))
            Me.RaisePropertyChanged(NameOf(GradientRadiusRatio))
            Me.RaisePropertyChanged(NameOf(GradientInverted))
            Me.RaisePropertyChanged(NameOf(GradientTwoSided))
            Me.RaisePropertyChanged(NameOf(ShowTwoSidedControl))
            Me.RaisePropertyChanged(NameOf(GradientAngleDegrees))
            Me.RaisePropertyChanged(NameOf(GradientGeometry))
            Me.RaisePropertyChanged(NameOf(ShowMaskEdgeRefine))
            Me.RaisePropertyChanged(NameOf(MaskEdgeRefine))
        End Sub

        ''' <summary>Trifft der Druckpunkt (Prozent des Bildes) einen Griff des bedienten Verlaufs, beginnt
        ''' dessen Zug (Treffertest wie im Editor). False = kein Griff.</summary>
        Public Function TryBeginGradientHandleDrag(xPercent As Double, yPercent As Double,
                                                   slopXPercent As Double, slopYPercent As Double,
                                                   Optional visibleArea As Double() = Nothing) As Boolean
            If _isRunning Then Return False
            Dim geo = GradientGeometry
            If geo Is Nothing Then Return False
            Dim handle = MaskGradientHandles.HitTest(geo, xPercent, yPercent, slopXPercent, slopYPercent, visibleArea)
            If handle < 0 Then Return False
            _gradientStepPushed = False
            HoldPreviewForDrag()
            _gradientRow = _selectedRow
            _gradientHandle = handle
            _gradientRefX = xPercent
            _gradientRefY = yPercent
            _gradientSlopX = slopXPercent
            _gradientSlopY = slopYPercent
            _gradientMoveStart = (geo(0), geo(1))
            _gradientMoveEnd = (geo(2), geo(3))
            Dim c = ComponentCopyAt(_selectedRow.Shape, ActiveComponentIndexOf(_selectedRow))
            _gradientMoveBrush = (c.BrushLeft, c.BrushTop, c.BrushRight, c.BrushBottom)
            _linearGradientDrag = If(c.IsRadialGradient, Nothing,
                                     New LinearGradientDrag(c, _selectedRow.Shape.SourceWidthPixels, _selectedRow.Shape.SourceHeightPixels,
                                                            handle, xPercent, yPercent))
            Return True
        End Function

        Public ReadOnly Property IsGradientHandleDragActive As Boolean
            Get
                Return _gradientHandle >= 0
            End Get
        End Property

        ''' <summary>Zieht den angefassten Griff; die Maske zeigt das Ergebnis sofort. Mit
        ''' <paramref name="snap"/> rastet die Drehung eines linearen Verlaufs, mit
        ''' <paramref name="bothBorders"/> wandern beide Grenzlinien gegengleich, wie im Editor.</summary>
        Public Sub UpdateGradientHandleDrag(xPercent As Double, yPercent As Double, Optional snap As Boolean = False,
                                            Optional bothBorders As Boolean = False)
            ' Die Griffe zeigt nur die gewaehlte Aufnahme; nach einem Wechsel ruht der Zug.
            If _gradientHandle < 0 OrElse _selectedRow IsNot _gradientRow Then Return
            Dim row = _gradientRow
            Dim index = ActiveComponentIndexOf(row)
            Dim component = ComponentCopyAt(row?.Shape, index)
            Dim geo = GradientGeometry
            If component Is Nothing OrElse geo Is Nothing Then Return
            ' Bis zur ersten echten Aenderung auf einer Abschrift: hinter dem ersten Bestandteil liefert
            ' ComponentCopyAt das Original, und der Schritt sichert den Stand davor.
            Dim unchanged As MaskComponent = Nothing
            If Not _gradientStepPushed Then
                If MaskGradientHandles.IsAtGrabPoint(xPercent, yPercent, _gradientRefX, _gradientRefY) Then Return
                unchanged = component
                component = component.Clone()
            End If
            If _linearGradientDrag IsNot Nothing Then
                If Not _linearGradientDrag.Apply(component, xPercent, yPercent, snap, bothBorders) Then Return
            Else
                Select Case _gradientHandle
                    Case MaskGradientHandles.SqueezeHandleIndex
                        Dim squeeze = MaskGradientHandles.SqueezeFromPointer(geo, xPercent, yPercent, _gradientSlopX, _gradientSlopY)
                        If squeeze < 0.0 Then Return
                        component.GradientRadiusRatio = squeeze
                    Case MaskGradientHandles.TransitionHandle
                        Dim transition = MaskGradientHandles.RadialTransitionFromPointer(geo, xPercent, yPercent, _gradientSlopX, _gradientSlopY)
                        If transition < 0.0 Then Return
                        component.GradientFeatherPercent = transition
                    Case MaskGradientHandles.MoveHandle
                        Dim dx = xPercent - _gradientRefX, dy = yPercent - _gradientRefY
                        component.GradientStartXPercent = _gradientMoveStart.X + dx
                        component.GradientStartYPercent = _gradientMoveStart.Y + dy
                        component.GradientEndXPercent = _gradientMoveEnd.X + dx
                        component.GradientEndYPercent = _gradientMoveEnd.Y + dy
                        ' Die Pinselkorrektur wandert mit, um denselben Versatz in Punkten des Rasters (wie im Editor).
                        If component.HasBrushCorrection Then
                            Dim dxCells = CInt(Math.Round(dx / 100.0 * row.Shape.SourceWidthPixels))
                            Dim dyCells = CInt(Math.Round(dy / 100.0 * row.Shape.SourceHeightPixels))
                            component.BrushLeft = _gradientMoveBrush.Left + dxCells
                            component.BrushTop = _gradientMoveBrush.Top + dyCells
                            component.BrushRight = _gradientMoveBrush.Right + dxCells
                            component.BrushBottom = _gradientMoveBrush.Bottom + dyCells
                        End If
                    Case MaskGradientHandles.StartHandle
                        component.GradientStartXPercent = xPercent
                        component.GradientStartYPercent = yPercent
                    Case Else
                        component.GradientEndXPercent = xPercent
                        component.GradientEndYPercent = yPercent
                End Select
            End If
            If unchanged IsNot Nothing Then
                If Not MaskGradientHandles.IsGeometryChanged(unchanged, component) Then Return
                PushMaskUndo(row)
                _gradientStepPushed = True
            End If
            CommitComponent(row.Shape, index, component)
            RebuildMask(row)
            UpdateMaskOverlay()
            RaiseGradientSettingsChanged()
        End Sub

        ''' <summary>Ende des Griff-Zugs: Liste und Vorschau nachziehen. Hat er nichts geaendert, laeuft nur eine
        ''' fuer den Zug zurueckgestellte Vorschau weiter.</summary>
        Public Sub EndGradientHandleDrag()
            If _gradientHandle < 0 Then Return
            _gradientHandle = MaskGradientHandles.NoHandle
            _linearGradientDrag = Nothing
            Dim row = _gradientRow
            _gradientRow = Nothing
            If Not _gradientStepPushed Then
                If _previewWanted Then SchedulePreviewRefresh()
                Return
            End If
            _gradientStepPushed = False
            _masksEditedSinceCheckpoint = True
            If row IsNot Nothing Then AfterShapeChange(row)
        End Sub

        ''' <summary>Setzt die Wirkung der Maske der gewaehlten Aufnahme ("Prefer", "Avoid", "Detail").</summary>
        Private Sub SetMaskEffect(name As String)
            Dim row = _selectedRow
            Dim parsed As MergeMaskEffect
            If row Is Nothing OrElse Not [Enum].TryParse(If(name, ""), True, parsed) Then Return
            If parsed = MergeMaskEffect.Detail AndAlso Not IsFocusStack Then parsed = MergeMaskEffect.Prefer
            Dim changed = row.MaskEffect <> parsed
            row.MaskEffect = parsed
            RaiseSelectedMaskChanged()
            If Not changed OrElse Not row.HasMask Then Return
            _masksEditedSinceCheckpoint = True
            SchedulePreviewRefresh()
        End Sub

        Private Sub RaiseSelectedMaskChanged()
            Me.RaisePropertyChanged(NameOf(SelectedMaskPrefer))
            Me.RaisePropertyChanged(NameOf(SelectedMaskAvoid))
            Me.RaisePropertyChanged(NameOf(SelectedMaskDetail))
            Me.RaisePropertyChanged(NameOf(SelectedMaskLighten))
            Me.RaisePropertyChanged(NameOf(SelectedMaskDarken))
            Me.RaisePropertyChanged(NameOf(ExpandAdvancedMask))
            Me.RaisePropertyChanged(NameOf(SelectedMaskStrength))
            Me.RaisePropertyChanged(NameOf(SelectedHasMask))
        End Sub

        Public ReadOnly Property SelectedMaskPrefer As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.MaskEffect = MergeMaskEffect.Prefer
            End Get
        End Property

        Public ReadOnly Property SelectedMaskAvoid As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.MaskEffect = MergeMaskEffect.Avoid
            End Get
        End Property

        Public ReadOnly Property SelectedMaskDetail As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.MaskEffect = MergeMaskEffect.Detail
            End Get
        End Property

        Public ReadOnly Property SelectedMaskLighten As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.MaskEffect = MergeMaskEffect.Lighten
            End Get
        End Property

        ''' <summary>"Erweitert" im Reiter Maske bleibt offen, solange Aufhellen oder Abdunkeln gewaehlt ist;
        ''' sonst gilt der gemerkte Stand (Nothing).</summary>
        Public ReadOnly Property ExpandAdvancedMask As Boolean?
            Get
                If SelectedMaskLighten OrElse SelectedMaskDarken Then Return True
                Return Nothing
            End Get
        End Property

        Public ReadOnly Property SelectedMaskDarken As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.MaskEffect = MergeMaskEffect.Darken
            End Get
        End Property

        Public ReadOnly Property SelectedHasMask As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.HasMask
            End Get
        End Property

        ''' <summary>Der Buchstabe der Wirkung am Zeiger des Pinsels (Fahrplan Nr. 10), leer ohne gewaehlte
        ''' Aufnahme. Die Ansicht liest ihn bei jeder Bewegung, also gilt eine neue Wirkung sofort.</summary>
        Public ReadOnly Property BrushEffectLetter As String
            Get
                Return If(_selectedRow Is Nothing, "", EffectLetterFor(_selectedRow.MaskEffect))
            End Get
        End Property

        ''' <summary>Der kuerzeste Anfang des uebersetzten Namens der Wirkung (wie an ihrem Optionsknopf),
        ''' der unter allen fuenf Wirkungen eindeutig ist; meist ein Buchstabe, sonst zwei (deutsch
        ''' Aufhellen "Au", Abdunkeln "Ab"). Gezaehlt in Schriftzeichen, nicht in UTF-16-Einheiten.</summary>
        Friend Shared Function EffectLetterFor(effect As MergeMaskEffect) As String
            Dim effects = {MergeMaskEffect.Prefer, MergeMaskEffect.Avoid, MergeMaskEffect.Detail, MergeMaskEffect.Lighten, MergeMaskEffect.Darken}
            Dim names = {LocalizationService.T("Bevorzugen"), LocalizationService.T("Meiden"), LocalizationService.T("Detail"),
                         LocalizationService.T("Aufhellen"), LocalizationService.T("Abdunkeln")}.Select(Function(n) n.Trim()).ToArray()
            Dim index = Array.IndexOf(effects, effect)
            If index < 0 Then Return ""
            Dim own As New StringInfo(names(index))
            For length = 1 To own.LengthInTextElements
                Dim prefix = own.SubstringByTextElements(0, length)
                Dim taken = False
                For i = 0 To names.Length - 1
                    If i <> index AndAlso names(i).StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase) Then taken = True
                Next
                If Not taken Then
                    Dim head = New StringInfo(prefix).SubstringByTextElements(0, 1)
                    Return head.ToUpper(CultureInfo.CurrentCulture) & prefix.Substring(head.Length)
                End If
            Next
            Return names(index)
        End Function

        ''' <summary>Staerke der Maske der gewaehlten Aufnahme, 0 bis 100 Prozent fuer den Regler.</summary>
        Public Property SelectedMaskStrength As Double
            Get
                Return If(_selectedRow Is Nothing, 100.0, _selectedRow.MaskStrength * 100.0)
            End Get
            Set(value As Double)
                If _selectedRow Is Nothing Then Return
                If Math.Abs(_selectedRow.MaskStrength - value / 100.0) < 0.000001 Then Return
                _selectedRow.MaskStrength = value / 100.0
                Me.RaisePropertyChanged(NameOf(SelectedMaskStrength))
                ' Die Vorschau wartet ohnehin kurz (SchedulePreviewRefresh); so rechnet auch eine Eingabe
                ' im Zahlenfeld neu, nicht nur das Loslassen des Reglers.
                If _selectedRow.HasMask Then
                    _masksEditedSinceCheckpoint = True
                    SchedulePreviewRefresh()
                End If
            End Set
        End Property

        ''' <summary>Nach dem Loslassen des Staerkereglers: neu rechnen, wenn es ohne Decode geht.</summary>
        Public Sub CommitMaskStrength()
            If _selectedRow IsNot Nothing AndAlso _selectedRow.HasMask Then SchedulePreviewRefresh()
        End Sub

        ' ── Die Maskenwerkzeuge des Editors (ueber MergeMaskSources) ───────────

        Public ReadOnly Property SetMaskToolCommand As ICommand
        Public ReadOnly Property SetMaskCombineModeCommand As ICommand
        Public ReadOnly Property ApplySubjectCommand As ICommand
        Public ReadOnly Property ApplyBackgroundCommand As ICommand
        Public ReadOnly Property ApplyLuminanceCommand As ICommand
        Public ReadOnly Property ApplyDepthCommand As ICommand

        Private _maskCombineMode As String = "Add"
        Private _luminanceFrom As Double = 0.0
        Private _luminanceTo As Double = 50.0
        Private _depthFrom As Double = EditorViewModel.DefaultDepthFrom
        Private _depthTo As Double = EditorViewModel.DefaultDepthTo
        Private _shapeStart As (X As Double, Y As Double)?
        Private _shapeEnd As (X As Double, Y As Double)
        Private ReadOnly _shapePoints As New List(Of (X As Double, Y As Double))()
        Private _isMaskBusy As Boolean

        ''' <summary>Wie ein neuer Bestandteil mit der Maske verrechnet wird, wie im Editor: "Add",
        ''' "Subtract" oder "Intersect". Der Pinsel malt immer hinzu, der Radierer zieht ab.</summary>
        Public Property MaskCombineMode As String
            Get
                Return _maskCombineMode
            End Get
            Set(value As String)
                Dim mode = If(String.Equals(value, "Subtract", StringComparison.OrdinalIgnoreCase), "Subtract",
                           If(String.Equals(value, "Intersect", StringComparison.OrdinalIgnoreCase), "Intersect", "Add"))
                Me.RaiseAndSetIfChanged(_maskCombineMode, mode)
                Me.RaisePropertyChanged(NameOf(IsCombineAdd))
                Me.RaisePropertyChanged(NameOf(IsCombineSubtract))
                Me.RaisePropertyChanged(NameOf(IsCombineIntersect))
            End Set
        End Property

        Public ReadOnly Property IsCombineAdd As Boolean
            Get
                Return _maskCombineMode = "Add"
            End Get
        End Property

        Public ReadOnly Property IsCombineSubtract As Boolean
            Get
                Return _maskCombineMode = "Subtract"
            End Get
        End Property

        Public ReadOnly Property IsCombineIntersect As Boolean
            Get
                Return _maskCombineMode = "Intersect"
            End Get
        End Property

        ''' <summary>Bereich nach Helligkeit, 0 bis 100.</summary>
        Public Property LuminanceFrom As Double
            Get
                Return _luminanceFrom
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_luminanceFrom, Math.Max(0.0, Math.Min(100.0, value)))
            End Set
        End Property

        Public Property LuminanceTo As Double
            Get
                Return _luminanceTo
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_luminanceTo, Math.Max(0.0, Math.Min(100.0, value)))
            End Set
        End Property

        ''' <summary>Bereich nach Tiefe, 0 fern bis 100 nah, ab Werk wie im Editor.</summary>
        Public Property DepthFrom As Double
            Get
                Return _depthFrom
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_depthFrom, Math.Max(0.0, Math.Min(100.0, value)))
            End Set
        End Property

        Public Property DepthTo As Double
            Get
                Return _depthTo
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_depthTo, Math.Max(0.0, Math.Min(100.0, value)))
            End Set
        End Property

        ''' <summary>Rechnet gerade ein Modell (Motiv, Tiefe)?</summary>
        Public Property IsMaskBusy As Boolean
            Get
                Return _isMaskBusy
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isMaskBusy, value)
            End Set
        End Property

        Private Sub ToggleMaskTool(name As String)
            Dim parsed As MergeStageTool
            If Not [Enum].TryParse(If(name, ""), True, parsed) OrElse parsed < MergeStageTool.MaskBrush OrElse parsed > MergeStageTool.MaskObject Then Return
            StageTool = If(_stageTool = parsed, MergeStageTool.None, parsed)
        End Sub

        ''' <summary>Legt einen gerechneten Raster-Bestandteil (Werte 0 bis 1 auf dem Maskenraster) auf die
        ''' Maske der gewaehlten Aufnahme, mit seiner Art fuer die Liste (MaskComponentKinds).</summary>
        Public Function ApplyMaskPart(part As Single(), Optional mode As String = Nothing, Optional kind As String = "") As Boolean
            If _isRunning Then Return False
            Return ApplyMaskPartTo(_selectedRow, part, mode, kind)
        End Function

        ''' <summary>Wie <see cref="ApplyMaskPart"/>, fuer die Aufnahme, bei der das Rechnen der Maske
        ''' begann. Auch waehrend eines Laufs: der rechnet mit Abschriften, und danach folgt eine
        ''' Vorschau. False, wenn die Aufnahme nicht mehr da ist (andere Reihe, Quelle entfernt).</summary>
        Private Function ApplyMaskPartTo(row As MergeShotRow, part As Single(), mode As String, kind As String) As Boolean
            If row Is Nothing OrElse part Is Nothing Then Return False
            If row.IsResultSource Then
                If Not Checkpoints.Contains(row.ResultSource) Then Return False
            ElseIf Not Rows.Contains(row) Then
                Return False
            End If
            Dim grid = MaskGrid(row)
            If part.Length <> grid.Width * grid.Height Then Return False
            AddComponentTo(row, RasterComponent(part, grid.Width, grid.Height, kind, If(mode, _maskCombineMode)))
            Return True
        End Function

        ''' <summary>Haengt einen Bestandteil an die Maske der gewaehlten Aufnahme und macht ihn zum
        ''' bedienten: mit Rueckgaengig, im Modus der Verknuepfung (der erste setzt das Ergebnis),
        ''' danach Raster, Liste, Anzeige und Vorschau. False ohne gewaehlte Aufnahme.</summary>
        Public Function AddMaskComponent(component As MaskComponent) As Boolean
            Dim row = _selectedRow
            If row Is Nothing OrElse component Is Nothing OrElse _isRunning Then Return False
            AddComponentTo(row, component)
            Return True
        End Function

        Private Sub AddComponentTo(row As MergeShotRow, component As MaskComponent)
            PushMaskUndo(row)
            Dim shape = EnsureShape(row)
            shape.AddComponent(component)
            row.ActiveComponentIndex = shape.ComponentCount - 1
            AfterShapeChange(row)
        End Sub

        ''' <summary>Das Raster der Maske einer Aufnahme (oder einer neuen Maske): Breite und Hoehe.</summary>
        Private Function MaskGrid(row As MergeShotRow) As (Width As Integer, Height As Integer)
            Dim shape = row?.Shape
            If shape IsNot Nothing Then Return (shape.SourceWidthPixels, shape.SourceHeightPixels)
            Dim mask = If(row?.Mask, NewMask())
            Return (mask.Width, mask.Height)
        End Function

        ''' <summary>Der Weg des Lassos in Anteilen des Bildes, solange es gezogen wird; sonst Nothing.
        ''' Die Ansicht zeichnet daraus die Laufameisen.</summary>
        Public ReadOnly Property LassoPath As IReadOnlyList(Of (X As Double, Y As Double))
            Get
                Return If(_shapeStart.HasValue AndAlso _stageTool = MergeStageTool.MaskLasso, _shapePoints, Nothing)
            End Get
        End Property

        ''' Der Schalter "Beidseitig" beim Beginn der Form: waehrend des Ziehens kann die Aufnahme wechseln.
        Private _shapeTwoSided As Boolean

        ''' <summary>Beginn einer Form (Verlauf, Radialverlauf, Rechteck, Lasso) an der Bildstelle.</summary>
        Public Function BeginMaskShape(u As Double, v As Double) As Boolean
            If Not IsMaskShapeActive OrElse _selectedRow Is Nothing OrElse _isRunning Then Return False
            HoldPreviewForDrag()
            _shapeRow = _selectedRow
            _shapeTwoSided = GradientTwoSided
            _shapeStart = (u, v)
            _shapeEnd = (u, v)
            _shapePoints.Clear()
            _shapePoints.Add((u, v))
            Return True
        End Function

        ''' <summary>Alle Punkte einer Bewegung des Lassos in ihrer Reihenfolge; gemeldet wird einmal.</summary>
        Public Sub ExtendMaskLasso(points As IReadOnlyList(Of Avalonia.Point))
            If Not _shapeStart.HasValue OrElse _stageTool <> MergeStageTool.MaskLasso OrElse points.Count = 0 Then Return
            For Each point In points
                _shapePoints.Add((point.X, point.Y))
            Next
            _shapeEnd = (points(points.Count - 1).X, points(points.Count - 1).Y)
            Me.RaisePropertyChanged(NameOf(LassoPath))
        End Sub

        ''' <summary>Die Form folgt dem Zeiger; Verlaeufe zeigen ihr Ergebnis schon waehrend des Ziehens.</summary>
        Public Sub UpdateMaskShape(u As Double, v As Double)
            If Not _shapeStart.HasValue Then Return
            _shapeEnd = (u, v)
            If _stageTool = MergeStageTool.MaskLasso Then
                ExtendMaskLasso({New Avalonia.Point(u, v)})
                Return
            End If
            Dim grid = MaskGrid(_shapeRow)
            Dim component = ShapeComponent(grid.Width, grid.Height)
            If component Is Nothing Then Return
            ' Vorschau auf einer Abschrift: die Maske selbst aendert sich erst beim Loslassen.
            Dim preview = If(_shapeRow.Shape?.Clone(), New ImageMask With {.SourceWidthPixels = grid.Width, .SourceHeightPixels = grid.Height})
            preview.AddComponent(component)
            Using raster = ImageProcessor.BuildCombinedMaskRaster(preview, grid.Width, grid.Height)
                Dim shown = MergeMaskSources.ToValues(raster, grid.Width, grid.Height)
                If shown IsNot Nothing Then ShowMaskValues(shown, grid.Width, grid.Height)
            End Using
        End Sub

        ''' <summary>Ende des Ziehens: der Bestandteil kommt auf die Maske.</summary>
        Public Sub EndMaskShape()
            If Not _shapeStart.HasValue Then Return
            Dim row = _shapeRow
            Dim grid = MaskGrid(row)
            Dim component = ShapeComponent(grid.Width, grid.Height)
            _shapeStart = Nothing
            _shapeRow = Nothing
            Me.RaisePropertyChanged(NameOf(LassoPath))
            If component Is Nothing Then
                UpdateMaskOverlay()
                ' Zu klein, nichts geaendert: eine Vorschau, die der Zug aufhielt, kommt jetzt.
                If _previewWanted Then SchedulePreviewRefresh()
                Return
            End If
            AddComponentTo(row, component)
        End Sub

        ''' <summary>Der Bestandteil der gezogenen Form: Verlaeufe als Verlauf mit Griffen, Rechteck und
        ''' Lasso als Raster. Nothing, solange die Form zu klein ist.</summary>
        Private Function ShapeComponent(width As Integer, height As Integer) As MaskComponent
            Dim a = _shapeStart.Value, b = _shapeEnd
            Select Case _stageTool
                Case MergeStageTool.MaskLinear
                    If Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 0.002 Then Return Nothing
                    Return MergeMaskSources.GradientComponent("Linear", a.X, a.Y, b.X, b.Y, _maskCombineMode, twoSided:=_shapeTwoSided)
                Case MergeStageTool.MaskRadial
                    If Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 0.002 Then Return Nothing
                    Return MergeMaskSources.GradientComponent("Radial", a.X, a.Y, b.X, b.Y, _maskCombineMode)
                Case MergeStageTool.MaskRectangle
                    If Math.Abs(a.X - b.X) < 0.002 OrElse Math.Abs(a.Y - b.Y) < 0.002 Then Return Nothing
                    Dim rectangle = MergeMaskSources.Rectangle(a.X, a.Y, b.X, b.Y, width, height)
                    Return If(rectangle Is Nothing, Nothing, RasterComponent(rectangle, width, height, MaskComponentKinds.Rectangle, _maskCombineMode))
                Case MergeStageTool.MaskLasso
                    Dim polygon = MergeMaskSources.Polygon(_shapePoints.ToList(), width, height)
                    Return If(polygon Is Nothing, Nothing, RasterComponent(polygon, width, height, MaskComponentKinds.Lasso, _maskCombineMode))
            End Select
            Return Nothing
        End Function

        ''' <summary>Der Klick der Ansicht: startet <see cref="ApplyObjectAtAsync"/> und protokolliert Fehler.</summary>
        Public Async Sub StartObjectAt(u As Double, v As Double, subtract As Boolean)
            Try
                Await ApplyObjectAtAsync(u, v, subtract)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.ObjectMask", ex)
            End Try
        End Sub

        ' Objekt per Klick: die Einbettung des gezeigten Bildes, gemerkt solange dasselbe Bild gezeigt wird.
        Private _objectEmbedding As SubjectMaskService.Einbettung
        Private _objectEmbeddingSource As Bitmap

        ''' <summary>Warum eine Maske mit Modell nicht entsteht: die Datei fehlt, oder es gibt auf
        ''' diesem Geraet keine Laufzeit dafuer.</summary>
        Private Shared ReadOnly Property MissingMaskModelText As String
            Get
                If Not AiModelService.RuntimeAvailable Then Return EditorViewModel.MissingRuntimeHint
                Return LocalizationService.T("Für diese Maske fehlt das Modell. In den Einstellungen unter Modelle laden.")
            End Get
        End Property

        ''' <summary>Objekt per Klick wie die Objektauswahl des Editors: das Objekt unter der Stelle am
        ''' gezeigten Bild (Ergebnis, sonst die Aufnahme links) kommt als Bestandteil auf die Maske, in
        ''' der Verknuepfung, mit <paramref name="subtract"/> (ALT) abgezogen. Das Bild wird einmal
        ''' kodiert und gemerkt. Ohne Modell sagt die Statuszeile, was fehlt.</summary>
        Public Async Function ApplyObjectAtAsync(u As Double, v As Double, Optional subtract As Boolean = False) As Task(Of Boolean)
            If _selectedRow Is Nothing OrElse _isRunning OrElse _isMaskBusy Then Return False
            If Not SubjectMaskService.Available Then
                StatusText = MissingMaskModelText
                Return False
            End If
            Dim shown = If(_resultBitmap, _shotBitmap)
            If shown Is Nothing Then
                StatusText = LocalizationService.T("Für diese Maske zuerst ein Ergebnis oder eine Aufnahme zeigen.")
                Return False
            End If
            Dim row = _selectedRow
            Dim grid = MaskGrid(row)
            Dim mode = If(subtract, "Subtract", _maskCombineMode)
            IsMaskBusy = True
            Dim part As Single() = Nothing
            Try
                Dim embedding = If(_objectEmbeddingSource Is shown, _objectEmbedding, Nothing)
                If embedding Is Nothing Then
                    StatusText = LocalizationService.T("Bild wird für die Objektauswahl gelesen…")
                    Dim source = ToSkBitmap(shown)
                    embedding = Await Task.Run(Function()
                                                   Using source
                                                       Return MergeMaskSources.EncodeForObjects(source)
                                                   End Using
                                               End Function)
                    If embedding Is Nothing Then
                        StatusText = LocalizationService.T("Objektauswahl nicht möglich")
                        Return False
                    End If
                    _objectEmbedding = embedding
                    _objectEmbeddingSource = shown
                End If
                part = Await Task.Run(Function() MergeMaskSources.ObjectAt(embedding, u, v, grid.Width, grid.Height))
            Finally
                IsMaskBusy = False
            End Try
            If part Is Nothing OrElse Not part.Any(Function(value) value > 0.0F) Then
                StatusText = LocalizationService.T("An dieser Stelle wurde kein Objekt gefunden")
                Return False
            End If
            If Not _isRunning Then StatusText = ""
            Return ApplyMaskPartTo(row, part, mode, MaskComponentKinds.Object)
        End Function

        ''' <summary>Farbe: ein Klick nimmt alles in der Farbe dieser Stelle am gezeigten Bild.</summary>
        Public Function ApplyColorAt(u As Double, v As Double) As Boolean
            If _stageTool <> MergeStageTool.MaskColor OrElse _selectedRow Is Nothing OrElse _isRunning Then Return False
            Using source = MaskSourceImage()
                If source Is Nothing Then
                    StatusText = LocalizationService.T("Für diese Maske zuerst ein Ergebnis oder eine Aufnahme zeigen.")
                    Return False
                End If
                Dim grid = MaskGrid(_selectedRow)
                Return ApplyMaskPart(MergeMaskSources.ColorRange(source, u, v, EditorViewModel.DefaultColorRangeTolerance,
                                                                 EditorViewModel.DefaultColorRangeFeather, grid.Width, grid.Height),
                                     kind:=MaskComponentKinds.Color)
            End Using
        End Function

        Private Async Sub StartContentMask(kind As String)
            Try
                Await ApplyContentMaskAsync(kind)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.ContentMask", ex)
            End Try
        End Sub

        ''' <summary>Motiv, Hintergrund, Helligkeit oder Tiefe am gezeigten Bild (Ergebnis, sonst die
        ''' Aufnahme links), auf einem Hintergrundfaden. Ohne Modell sagt die Statuszeile, was fehlt.</summary>
        Public Async Function ApplyContentMaskAsync(kind As String) As Task(Of Boolean)
            If _selectedRow Is Nothing OrElse _isRunning OrElse _isMaskBusy Then Return False
            Dim source = MaskSourceImage()
            If source Is Nothing Then
                StatusText = LocalizationService.T("Für diese Maske zuerst ein Ergebnis oder eine Aufnahme zeigen.")
                Return False
            End If
            Dim row = _selectedRow
            Dim grid = MaskGrid(row)
            Dim mode = _maskCombineMode
            Dim lumFrom = _luminanceFrom, lumTo = _luminanceTo, depthFrom = _depthFrom, depthTo = _depthTo
            IsMaskBusy = True
            Dim part As Single() = Nothing
            Try
                part = Await Task.Run(Function()
                                          Select Case kind
                                              Case "Subject" : Return MergeMaskSources.Subject(source, False, grid.Width, grid.Height)
                                              Case "Background" : Return MergeMaskSources.Subject(source, True, grid.Width, grid.Height)
                                              Case "Luminance" : Return MergeMaskSources.LuminanceRange(source, lumFrom, lumTo, EditorViewModel.DefaultLuminanceRangeFeather, grid.Width, grid.Height)
                                              Case "Depth" : Return MergeMaskSources.DepthRange(source, depthFrom, depthTo, EditorViewModel.DefaultDepthFeather, grid.Width, grid.Height)
                                          End Select
                                          Return CType(Nothing, Single())
                                      End Function)
            Finally
                source.Dispose()
                IsMaskBusy = False
            End Try
            If part Is Nothing Then
                StatusText = If(kind = "Luminance", LocalizationService.T("Die Maske ließ sich nicht rechnen."),
                                MissingMaskModelText)
                Return False
            End If
            Dim componentKind = If(kind = "Subject", MaskComponentKinds.Subject,
                                If(kind = "Background", MaskComponentKinds.Background,
                                If(kind = "Luminance", MaskComponentKinds.Luminance, MaskComponentKinds.Depth)))
            Return ApplyMaskPartTo(row, part, mode, componentKind)
        End Function

        ''' <summary>Das Bild, an dem Farbe, Helligkeit, Motiv und Tiefe gemessen werden: das Ergebnis,
        ''' sonst die Aufnahme links. Eine eigene Kopie, die der Aufrufer freigibt.</summary>
        Private Function MaskSourceImage() As SkiaSharp.SKBitmap
            Return ToSkBitmap(If(_resultBitmap, _shotBitmap))
        End Function

        Friend Shared Function ToSkBitmap(bitmap As Bitmap) As SkiaSharp.SKBitmap
            If bitmap Is Nothing Then Return Nothing
            Dim w = bitmap.PixelSize.Width, h = bitmap.PixelSize.Height
            If w <= 0 OrElse h <= 0 Then Return Nothing
            Dim result As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            bitmap.CopyPixels(New Avalonia.PixelRect(0, 0, w, h), result.GetPixels(), result.RowBytes * h, result.RowBytes)
            Return result
        End Function

        ''' <summary>Zeigt Werte (etwa waehrend des Ziehens eines Verlaufs) als Maskenebene.</summary>
        Private Sub ShowMaskValues(values As Single(), width As Integer, height As Integer)
            Dim row = _selectedRow
            If row Is Nothing OrElse values Is Nothing Then Return
            Using sk = BuildMaskLayer(New MergeShotMask With {.Width = width, .Height = height, .Values = values}, row.MarkColor)
                MaskOverlayBitmap = ImageProcessor.ToAvaloniaBitmap(sk)
            End Using
        End Sub

        ''' <summary>Die Maske der gewaehlten Aufnahme als Bild in ihrer Farbe, halb deckend.</summary>
        Private Sub UpdateMaskOverlay()
            Dim row = _selectedRow
            Dim mask = row?.Mask
            If mask Is Nothing Then
                MaskOverlayBitmap = Nothing
                Return
            End If
            Using sk = BuildMaskLayer(mask, row.MarkColor)
                MaskOverlayBitmap = ImageProcessor.ToAvaloniaBitmap(sk)
            End Using
        End Sub

        Friend Shared Function BuildMaskLayer(mask As MergeShotMask, color As SkiaSharp.SKColor) As SkiaSharp.SKBitmap
            Dim bitmap As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(mask.Width, mask.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            Dim pixels(mask.Width * mask.Height - 1) As SkiaSharp.SKColor
            For i = 0 To pixels.Length - 1
                Dim a = CByte(Math.Round(Math.Max(0.0F, Math.Min(1.0F, mask.Values(i))) * 160))
                pixels(i) = color.WithAlpha(a)
            Next
            bitmap.Pixels = pixels
            Return bitmap
        End Function

        ' ── Zwischenstaende (Stufe V4) ─────────────────────────────────────────

        ''' <summary>So viele Zwischenstaende bleiben; darueber faellt der aelteste entbehrliche samt Datei
        ''' heraus (<see cref="IsCheckpointExpendable"/>). Gibt es keinen, wird die Liste laenger.</summary>
        Public Const CheckpointLimit As Integer = 10

        Public ReadOnly Property Checkpoints As New ObservableCollection(Of MergeCheckpoint)()
        Public ReadOnly Property RestoreCheckpointCommand As ICommand
        ''' <summary>Macht einen Zwischenstand zur Pinselquelle (Fahrplan Punkt 5).</summary>
        Public ReadOnly Property UseCheckpointAsSourceCommand As ICommand
        Public ReadOnly Property TogglePaintPreviewCommand As ICommand
        Private _currentCheckpoint As MergeCheckpoint
        Private _isPaintPreviewOn As Boolean

        ''' <summary>Pinselvorschau (Taste P): beim Malen zeigt der Kreis am Zeiger die Quelle zu
        ''' <see cref="PaintPreviewOpacity"/> ueber dem Ergebnis, bevor man malt.</summary>
        Public Property IsPaintPreviewOn As Boolean
            Get
                Return _isPaintPreviewOn
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isPaintPreviewOn, value)
            End Set
        End Property

        ''' <summary>Die Deckkraft der Quelle in der Pinselvorschau.</summary>
        Public Const PaintPreviewOpacity As Double = 0.8
        Private _runNumber As Integer

        Public ReadOnly Property HasCheckpoints As Boolean
            Get
                Return Checkpoints.Count > 0
            End Get
        End Property

        ''' <summary>Masken, ausgeschlossene Aufnahmen und Einstellungen, wie sie gerade gelten: der
        ''' Zwischenstand eines Laufs, der jetzt beginnt. Sein Ergebnis traegt
        ''' <see cref="AddCheckpoint"/> nach.</summary>
        Private Function CaptureRunState(reference As String, region As MergeAlignmentRegion) As MergeCheckpoint
            Dim checkpoint As New MergeCheckpoint With {
                .AlignmentRegion = region,
                .Reference = reference, .Blend = _blendMethod, .GhostLevel = _ghostLevel, .GhostBasePath = _ghostBasePath,
                .HaloProtection = _haloProtection,
                .SmoothFeaturelessPercent = _smoothFeaturelessPercent,
                .DenoiseMode = _denoiseMode, .DenoiseStrength = _denoiseStrength, .DenoiseGrain = _denoiseGrain,
                .AutoStartRecipe = _autoStartRecipe, .CropToCommon = _cropToCommon}
            ' Mit den Masken der frueheren Ergebnisse als Pinselquelle (Schluessel ist ihre Datei).
            For Each row In Rows.Concat(Checkpoints.Where(Function(c) c.SourceRow IsNot Nothing).Select(Function(c) c.SourceRow))
                If row.IsIncluded AndAlso Not row.IsResultSource Then checkpoint.Included.Add(row.Source.Path)
                If row.Mask IsNot Nothing Then
                    Dim copy = row.Mask.Snapshot()
                    copy.Effect = row.MaskEffect
                    copy.Strength = row.MaskStrength
                    checkpoint.Masks(row.Source.Path) = copy
                End If
                If row.Shape IsNot Nothing Then checkpoint.Shapes(row.Source.Path) = row.Shape.Clone()
                If row.HasAlignmentOffset Then checkpoint.Offsets(row.Source.Path) = row.AlignmentOffset
            Next
            Return checkpoint
        End Function

        ''' <summary>Haelt das eben gerechnete Ergebnis als Zwischenstand oben in der Liste fest, mit den
        ''' Masken und Einstellungen vom Beginn des Laufs (<see cref="CaptureRunState"/>).</summary>
        Private Sub AddCheckpoint(checkpoint As MergeCheckpoint, runFolder As String)
            checkpoint.RunFolder = runFolder
            checkpoint.WorkResultPath = _workResultPath
            checkpoint.ResultBitmap = _resultBitmap
            checkpoint.Thumbnail = _resultBitmap
            checkpoint.OriginBitmap = _originOverlayBitmap
            checkpoint.SecondBitmap = _secondOverlayBitmap
            checkpoint.GhostBitmap = _ghostOverlayBitmap
            checkpoint.Width = _resultPixelWidth
            checkpoint.Height = _resultPixelHeight
            checkpoint.Note = _resultNoteText
            checkpoint.LastHdr = _lastHdr
            checkpoint.LastStack = _lastStack
            checkpoint.MapPaths = _mapPaths.ToList()
            ' Der Zuschnitt gehoert zur Anzeige und nicht zur Rechnung: er gilt, wie er jetzt steht.
            checkpoint.CropRect = _cropRect
            checkpoint.CropToCommon = _cropToCommon
            Dim included = checkpoint.Included.Count
            checkpoint.Title = String.Format(If(checkpoint.IsPreview, LocalizationService.T("Vorschau {0}"), LocalizationService.T("Zwischenstand {0}")), checkpoint.Number)
            checkpoint.Detail = String.Format(LocalizationService.T("{0} Aufnahmen, {1} mit Maske"), included, checkpoint.Masks.Count)
            For Each other In Checkpoints
                other.IsCurrent = False
            Next
            checkpoint.IsCurrent = True
            _currentCheckpoint = checkpoint
            Checkpoints.Insert(0, checkpoint)
            TrimCheckpoints()
            Me.RaisePropertyChanged(NameOf(HasCheckpoints))
            RaisePanelTabChanged()
            RefreshCheckpointSources()
        End Sub

        ''' <summary>Raeumt die Liste nach einem neuen Eintrag auf: eine von selbst gerechnete Vorschau
        ''' ersetzt die vorige solche, ueber <see cref="CheckpointLimit"/> hinaus faellt der aelteste
        ''' entbehrliche Stand.</summary>
        Private Sub TrimCheckpoints()
            If Checkpoints(0).IsAutomatic Then
                For Each old In Checkpoints.Skip(1).Where(Function(c) c.IsAutomatic AndAlso IsCheckpointExpendable(c)).ToList()
                    RemoveCheckpoint(old)
                Next
            End If
            While Checkpoints.Count > CheckpointLimit
                Dim oldest = Checkpoints.LastOrDefault(Function(c) IsCheckpointExpendable(c))
                If oldest Is Nothing Then Return
                RemoveCheckpoint(oldest)
            End While
        End Sub

        Private Sub RemoveCheckpoint(checkpoint As MergeCheckpoint)
            Checkpoints.Remove(checkpoint)
            DeleteFolderQuietly(checkpoint.RunFolder)
        End Sub

        ''' <summary>Darf dieser Zwischenstand still aus der Liste fallen? Nicht der gezeigte, kein voller,
        ''' der nirgends gespeichert ist, und keine Pinselquelle, die gerade gewaehlt ist, eine Maske
        ''' traegt oder in einem anderen Zwischenstand gemalt wurde.</summary>
        Private Function IsCheckpointExpendable(checkpoint As MergeCheckpoint) As Boolean
            If checkpoint Is _currentCheckpoint Then Return False
            If Not checkpoint.IsPreview AndAlso Not checkpoint.IsSaved Then Return False
            If checkpoint.HasSourceMask OrElse (_selectedRow IsNot Nothing AndAlso _selectedRow.ResultSource Is checkpoint) Then Return False
            Return Not Checkpoints.Any(Function(c) c IsNot checkpoint AndAlso c.Masks.ContainsKey(checkpoint.WorkResultPath))
        End Function

        ''' <summary>Steht irgendwo in der Liste ein volles Ergebnis, das nicht gespeichert ist?</summary>
        Public ReadOnly Property HasUnsavedCheckpoint As Boolean
            Get
                Return Checkpoints.Any(Function(c) Not c.IsPreview AndAlso Not c.IsSaved)
            End Get
        End Property

        ''' <summary>Waehlt einen Zwischenstand als Pinselquelle: seine Maske wird bedient wie die einer
        ''' Aufnahme, links steht sein Ergebnis. Nur mit derselben Bezugsaufnahme wie der naechste Lauf.</summary>
        Public Sub UseCheckpointAsSource(checkpoint As MergeCheckpoint)
            If checkpoint Is Nothing OrElse _isRunning OrElse Not Checkpoints.Contains(checkpoint) Then Return
            If Not checkpoint.CanServeAsSource Then
                StatusText = LocalizationService.T("Als Pinselquelle passt nur ein Zwischenstand mit derselben Bezugsaufnahme.")
                Return
            End If
            SelectedRow = EnsureSourceRow(checkpoint)
            ' Eine Quelle waehlt man zum Malen: ohne Maskenwerkzeug gleich den Pinsel.
            If Not IsMaskToolActive Then StageTool = MergeStageTool.MaskBrush
        End Sub

        ''' <summary>Die Zeile, die die Maske eines Zwischenstands als Pinselquelle traegt; entsteht beim
        ''' ersten Gebrauch.</summary>
        Private Shared Function EnsureSourceRow(checkpoint As MergeCheckpoint) As MergeShotRow
            If checkpoint.SourceRow IsNot Nothing Then Return checkpoint.SourceRow
            Dim info As New HdrSourceInfo With {.Path = checkpoint.WorkResultPath, .Width = checkpoint.Width, .Height = checkpoint.Height}
            Dim row As New MergeShotRow(info, 0, Nothing) With {.ResultSource = checkpoint, .MarkColor = ResultSourceColor}
            AddHandler row.PropertyChanged, Sub(s, e) checkpoint.RaiseSourceMaskChanged()
            checkpoint.SourceRow = row
            Return row
        End Function

        ''' <summary>Die Farbe der Maske eines frueheren Ergebnisses (die Aufnahmen tragen den Farbkreis).</summary>
        Private Shared ReadOnly ResultSourceColor As SkiaSharp.SKColor = New SkiaSharp.SKColor(235, 235, 235)

        ''' <summary>Welche Zwischenstaende als Pinselquelle passen: dieselbe Bezugsaufnahme wie jetzt
        ''' gewaehlt. Ist die gewaehlte Quelle nicht mehr da oder passt nicht mehr, gilt wieder die
        ''' Bezugsaufnahme.</summary>
        Private Sub RefreshCheckpointSources()
            Dim reference = Rows.FirstOrDefault(Function(r) r.IsReference)?.Source.Path
            For Each checkpoint In Checkpoints
                checkpoint.CanServeAsSource = reference IsNot Nothing AndAlso String.Equals(checkpoint.Reference, reference, StringComparison.Ordinal)
            Next
            Dim selected = _selectedRow?.ResultSource
            If selected IsNot Nothing AndAlso (Not Checkpoints.Contains(selected) OrElse Not selected.CanServeAsSource) Then
                SelectedRow = Rows.FirstOrDefault(Function(r) r.IsReference)
            End If
            Me.RaisePropertyChanged(NameOf(HasAnyMask))
        End Sub

        ''' <summary>Stellt das Ergebnis eines Zwischenstands samt Karten und Zuschnitt nach rechts, ohne
        ''' Masken, Aufnahmen und Einstellungen anzufassen.</summary>
        Private Sub ShowCheckpointResult(checkpoint As MergeCheckpoint)
            _lastHdr = checkpoint.LastHdr
            _lastStack = checkpoint.LastStack
            RaiseDifferenceState()
            _workResultPath = checkpoint.WorkResultPath
            _mapPaths = checkpoint.MapPaths.ToList()
            UpdateAnalysis()
            ResultBitmap = checkpoint.ResultBitmap
            OriginOverlayBitmap = checkpoint.OriginBitmap
            UpdateOriginSolo()
            SecondOverlayBitmap = checkpoint.SecondBitmap
            GhostOverlayBitmap = checkpoint.GhostBitmap
            ResultPixelWidth = checkpoint.Width
            ResultPixelHeight = checkpoint.Height
            ResultNoteText = checkpoint.Note
            IsPreviewResult = checkpoint.IsPreview
            HasUnsavedResult = Not checkpoint.IsSaved
            Me.RaisePropertyChanged(NameOf(HasOriginMap))
            Me.RaisePropertyChanged(NameOf(HasPaintedOrigin))
            Dim stackFrames = checkpoint.LastStack?.Result?.Frames
            Dim hdrFrames = checkpoint.LastHdr?.Result?.Frames
            If stackFrames IsNot Nothing Then
                MarkAlignment(stackFrames.Select(Function(f) (f.Path, f.PlacedTransform(), f.AlignmentFailed)).ToList())
            ElseIf hdrFrames IsNot Nothing Then
                MarkAlignment(hdrFrames.Select(Function(f) (f.Path, f.PlacedTransform(), f.AlignmentFailed)).ToList())
            End If
            _cropRect = checkpoint.CropRect
            RaiseCropChanged()
            For Each other In Checkpoints
                other.IsCurrent = other Is checkpoint
            Next
            _currentCheckpoint = checkpoint
            ' Haengt am gezeigten Zwischenstand, der erst jetzt feststeht.
            Me.RaisePropertyChanged(NameOf(CanOpenInEditor))
        End Sub

        ''' <summary>Holt einen Zwischenstand zurueck: sein Ergebnis steht wieder rechts (Speichern legt
        ''' dann genau dieses ab), dazu die Masken, ausgeschlossenen Aufnahmen, Bezugsaufnahme und alle
        ''' Einstellungen, mit denen er entstand, so dass ein neuer Lauf dort weitermacht.</summary>
        Public Sub RestoreCheckpoint(checkpoint As MergeCheckpoint)
            If checkpoint Is Nothing OrElse _isRunning OrElse _isSaving OrElse Not Checkpoints.Contains(checkpoint) Then Return
            CancelScheduledPreview()
            _masksEditedSinceCheckpoint = False
            _sliderUndoKey = ""
            ' Alle Masken kommen gleich aus dem Zwischenstand. Schritte an den Masken davor wuerden sie
            ' beim Zuruecknehmen durch eine Form ersetzen, die zu diesem Stand nicht gehoert.
            _maskUndo.Clear()
            ShowCheckpointResult(checkpoint)
            For Each row In Rows
                row.SetIncludedQuietly(checkpoint.Included.Contains(row.Source.Path))
                Dim mask As MergeShotMask = Nothing
                If checkpoint.Masks.TryGetValue(row.Source.Path, mask) Then
                    Dim copy = mask.Snapshot()
                    row.Mask = copy
                    row.MaskEffect = mask.Effect
                    row.MaskStrength = mask.Strength
                Else
                    row.Mask = Nothing
                End If
                Dim shape As ImageMask = Nothing
                row.Shape = If(checkpoint.Shapes.TryGetValue(row.Source.Path, shape), shape.Clone(), Nothing)
                row.ActiveComponentIndex = -1
                row.AlignmentOffset = MergeAlignmentOffset.Lookup(checkpoint.Offsets, row.Source.Path)
                If String.Equals(row.Source.Path, checkpoint.Reference, StringComparison.Ordinal) Then row.SetReferenceQuietly(True) Else row.SetReferenceQuietly(False)
            Next
            ' Die Masken der frueheren Ergebnisse, die damals als Pinselquelle dienten.
            For Each other In Checkpoints
                Dim sourceMask As MergeShotMask = Nothing
                Dim hasSourceMask = checkpoint.Masks.TryGetValue(other.WorkResultPath, sourceMask)
                If other.SourceRow Is Nothing AndAlso Not hasSourceMask Then Continue For
                Dim sourceRow = EnsureSourceRow(other)
                If hasSourceMask Then
                    sourceRow.Mask = sourceMask.Snapshot()
                    sourceRow.MaskEffect = sourceMask.Effect
                    sourceRow.MaskStrength = sourceMask.Strength
                Else
                    sourceRow.Mask = Nothing
                End If
                Dim sourceShape As ImageMask = Nothing
                sourceRow.Shape = If(checkpoint.Shapes.TryGetValue(other.WorkResultPath, sourceShape), sourceShape.Clone(), Nothing)
                sourceRow.ActiveComponentIndex = -1
            Next
            UpdateReferenceTexts()
            _blendMethod = checkpoint.Blend
            Me.RaisePropertyChanged(NameOf(BlendMethod))
            Me.RaisePropertyChanged(NameOf(IsPyramidBlend))
            Me.RaisePropertyChanged(NameOf(IsFinishVisible))
            Me.RaisePropertyChanged(NameOf(HasAdvancedSettings))
            Me.RaisePropertyChanged(NameOf(IsOneShotBlend))
            ' Ohne MarkResultOutdated: rechts steht genau das Ergebnis dieser Einstellung.
            _ghostLevel = checkpoint.GhostLevel
            _ghostBasePath = If(checkpoint.GhostBasePath, "")
            Me.RaisePropertyChanged(NameOf(GhostLevel))
            Me.RaisePropertyChanged(NameOf(RemoveGhosts))
            Me.RaisePropertyChanged(NameOf(GhostLevelIndex))
            Me.RaisePropertyChanged(NameOf(GhostBasePath))
            Me.RaisePropertyChanged(NameOf(GhostBaseIndex))
            Me.RaisePropertyChanged(NameOf(IsGhostBaseVisible))
            _cropToCommon = checkpoint.CropToCommon
            Me.RaisePropertyChanged(NameOf(CropToCommon))
            If Not _cropToCommon AndAlso _stageTool = MergeStageTool.Crop Then StageTool = MergeStageTool.None
            RaiseCropChanged()
            _autoStartRecipe = checkpoint.AutoStartRecipe
            Me.RaisePropertyChanged(NameOf(AutoStartRecipe))
            Me.RaisePropertyChanged(NameOf(ReferenceHint))
            _denoiseMode = If(String.IsNullOrEmpty(checkpoint.DenoiseMode), _denoiseMode, checkpoint.DenoiseMode)
            If _denoiseMode <> MainWindowViewModel.BatchDenoiseOff Then _denoiseOnMode = _denoiseMode
            _denoiseStrength = checkpoint.DenoiseStrength
            _denoiseGrain = checkpoint.DenoiseGrain
            Me.RaisePropertyChanged(NameOf(DialogBatchDenoiseStrength))
            Me.RaisePropertyChanged(NameOf(DialogBatchDenoiseGrain))
            OnDenoiseChanged()
            ' Der Bereich, mit dem dieser Stand ausgerichtet wurde; ohne MarkResultOutdated wie oben.
            _alignmentRegion = checkpoint.AlignmentRegion
            RaiseAlignmentRegionChanged()
            _haloProtection = checkpoint.HaloProtection
            _smoothFeaturelessPercent = checkpoint.SmoothFeaturelessPercent
            Me.RaisePropertyChanged(NameOf(HaloProtection))
            Me.RaisePropertyChanged(NameOf(SmoothFeaturelessPercent))
            IsResultOutdated = False
            Me.RaisePropertyChanged(NameOf(IncludedCountText))
            Me.RaisePropertyChanged(NameOf(HasAnyMask))
            Me.RaisePropertyChanged(NameOf(CanMerge))
            RaiseSelectedMaskChanged()
            RefreshMaskComponentRows()
            RaiseGradientSettingsChanged()
            UpdateMaskOverlay()
            RaiseNudgeChanged()
            StatusText = String.Format(LocalizationService.T("{0} zurückgeholt."), checkpoint.Title)
            If _selectedRow IsNot Nothing Then
                Dim ignored = LoadShotPreviewAsync(_selectedRow)
            End If
        End Sub

        ' ── Fortschritt als Bild ──────────────────────────────────────────────

        Private _progressBitmap As Bitmap
        ''' <summary>Der Massstab der Anzeige im Fortschritt, aus der Bezugsaufnahme (sie kommt zuerst);
        ''' NaN bis dahin. Alle Aufnahmen erscheinen damit gleich hell wie im Ergebnis.</summary>
        Private _progressScale As Double = Double.NaN
        ''' <summary>Breite und Hoehe des Rasters, in dem der laufende Kern rechnet (voll oder klein);
        ''' darin gelten die gemeldeten Abbildungen.</summary>
        Private _runRasterWidth, _runRasterHeight As Integer

        ''' <summary>Waehrend des Laufs: die zuletzt ausgerichtete Aufnahme, so gelegt und so hell, wie sie
        ''' ins Ergebnis eingeht, und nach jedem Einmischen das Ergebnis im Aufbau. Nothing ausserhalb
        ''' eines Laufs.</summary>
        Public Property ProgressBitmap As Bitmap
            Get
                Return _progressBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_progressBitmap, value)
            End Set
        End Property

        ''' <summary>Wie eine HDR-Aufnahme im Ergebnis liegt (HdrFrameReport.PlacedTransform), Nothing
        ''' ohne Bewegung.</summary>
        Private Shared Function HdrTransformOf(report As HdrFrameReport) As Double()
            Return report?.PlacedTransform()
        End Function

        ''' <summary>Vom Faden des Laufs gerufen: rechnet das Bild der ausgerichteten Aufnahme dort und
        ''' reicht es an die Anzeige weiter. Liest nur die verkleinerte Fassung, keinen Decode.</summary>
        Private Sub ShowProgressFrame(path As String, transform As Double(), brightness As Double, token As CancellationToken,
                                      Optional field As AlignmentField = Nothing)
            Try
                If token.IsCancellationRequested Then Return
                Dim small As LinearDngImage = Nothing
                SyncLock _previewFramesLock
                    _previewFrames.TryGetValue(If(path, ""), small)
                End SyncLock
                If small Is Nothing Then Return
                If Double.IsNaN(_progressScale) Then _progressScale = ProgressScaleFor(small, brightness)
                Using rendered = RenderProgressFrame(small, brightness, _progressScale)
                    If rendered Is Nothing Then Return
                    Dim unmoved = field Is Nothing AndAlso (transform Is Nothing OrElse IsIdentity(transform))
                    Using placed = If(unmoved OrElse _runRasterWidth <= 0, Nothing, PlaceOnReference(rendered, transform, field, _runRasterWidth, _runRasterHeight))
                        Dim bitmap = ImageProcessor.ToAvaloniaBitmap(If(placed, rendered))
                        Dim trace = MergeRunTrace.Current, postedAt = Diagnostics.Stopwatch.GetTimestamp()
                        Dispatcher.UIThread.Post(
                            Sub()
                                trace?.AddBeside("Anzeigefaden: bis er das Bild nimmt", postedAt)
                                If token.IsCancellationRequested OrElse Not _isRunning Then Return
                                ProgressBitmap = bitmap
                            End Sub)
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.ProgressFrame", ex)
            End Try
        End Sub

        ''' <summary>Vom Faden des Laufs gerufen, nachdem eine weitere Aufnahme eingemischt ist: zeigt das
        ''' Ergebnis im Aufbau (MergeBuildPreview) im Ergebnisfeld, gerechnet wie die ausgerichteten
        ''' Aufnahmen und mit demselben Massstab, also gleich hell.</summary>
        Private Sub ShowGrowingResult(image As LinearDngImage, token As CancellationToken)
            Try
                If token.IsCancellationRequested OrElse image Is Nothing Then Return
                If Double.IsNaN(_progressScale) Then _progressScale = ProgressScaleFor(image, 1.0)
                Using rendered = RenderProgressFrame(image, 1.0, _progressScale)
                    If rendered Is Nothing Then Return
                    Dim bitmap = ImageProcessor.ToAvaloniaBitmap(rendered)
                    Dim trace = MergeRunTrace.Current, postedAt = Diagnostics.Stopwatch.GetTimestamp()
                    Dispatcher.UIThread.Post(
                        Sub()
                            trace?.AddBeside("Anzeigefaden: bis er das Bild nimmt", postedAt)
                            If token.IsCancellationRequested OrElse Not _isRunning Then Return
                            ProgressBitmap = bitmap
                        End Sub)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.GrowingResult", ex)
            End Try
        End Sub

        ''' <summary>Der Massstab, der das Gruen der Aufnahme im Mittel auf 0,18 legt (Mittelgrau), nach
        ''' dem Faktor zur Bezugsaufnahme.</summary>
        Friend Shared Function ProgressScaleFor(image As LinearDngImage, brightness As Double) As Double
            Dim sum = 0.0
            Dim n = 0
            Dim p = image.Pixels
            For i = 1 To p.Length - 1 Step 3 * 7
                sum += p(i) * brightness
                n += 1
            Next
            Dim mean = If(n = 0, 0.0, sum / n)
            Return If(mean > 0.000001, 0.18 / mean, 1.0)
        End Function

        ''' <summary>Das Kamera-RGB als schnelles Anzeigebild: Weiss der Aufnahme auf neutral, Faktor zur
        ''' Bezugsaufnahme, gemeinsamer Massstab, sRGB-Kennlinie. Keine Farbmatrix und keine Entwicklung:
        ''' es zeigt Lage und Helligkeit, nicht den Look des Ergebnisses.</summary>
        Friend Shared Function RenderProgressFrame(image As LinearDngImage, brightness As Double, scale As Double) As SkiaSharp.SKBitmap
            If image Is Nothing OrElse image.Pixels Is Nothing OrElse image.Width <= 0 OrElse image.Height <= 0 Then Return Nothing
            Dim neutral = If(image.AsShotNeutral, New Double() {1.0, 1.0, 1.0})
            Dim gains(2) As Double
            For c = 0 To 2
                gains(c) = If(neutral(c) > 0, neutral(1) / neutral(c), 1.0) * brightness * scale
            Next
            Dim bitmap As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(image.Width, image.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            Dim pixels(image.Width * image.Height - 1) As SkiaSharp.SKColor
            Dim src = image.Pixels
            For i = 0 To pixels.Length - 1
                pixels(i) = New SkiaSharp.SKColor(ToDisplay(src(i * 3) * gains(0)), ToDisplay(src(i * 3 + 1) * gains(1)), ToDisplay(src(i * 3 + 2) * gains(2)))
            Next
            bitmap.Pixels = pixels
            Return bitmap
        End Function

        Private Shared Function ToDisplay(value As Double) As Byte
            Dim v = Math.Max(0.0, Math.Min(1.0, value))
            Dim encoded = If(v <= 0.0031308, 12.92 * v, 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055)
            Return CByte(Math.Round(encoded * 255.0))
        End Function

        ' ── Schnelle Vorschau und Ausschliessen (Stufe V3) ──────────────────────

        ''' <summary>Die verkleinerten Aufnahmen je Pfad, einmal entwickelt und fuer weitere Vorschauen
        ''' gehalten (bei 50 Aufnahmen in 1024 Punkten rund 400 MB). Der Rechenkern laeuft auf einem
        ''' Hintergrundfaden, deshalb unter Sperre.</summary>
        Private ReadOnly _previewFrames As New Dictionary(Of String, LinearDngImage)(StringComparer.Ordinal)
        Private ReadOnly _previewFramesLock As New Object()

        ''' <summary>Die Ausrichtungen des letzten vollen Laufs, zum Wiederverwenden beim Ausschliessen
        ''' und fuer die Vorschau. Gilt nur fuer dieselbe Art und Bezugsaufnahme.</summary>
        Private _fullReference As String = ""
        Private _fullKind As MergeKind
        ''' <summary>Der Bereich fuer die Ausrichtung, mit dem die gemerkten Ausrichtungen gefunden wurden.</summary>
        Private _fullRegion As MergeAlignmentRegion
        Private _fullWidth, _fullHeight As Integer
        ''' <summary>Der Faktor, mit dem zuletzt eine Aufnahme verkleinert wurde; gilt, solange es noch
        ''' keinen vollen Lauf gibt.</summary>
        Private _previewFactorSeen As Integer
        Private ReadOnly _fullHdr As New Dictionary(Of String, HdrFrameReport)(StringComparer.Ordinal)
        Private ReadOnly _fullStack As New Dictionary(Of String, FocusStackPair)(StringComparer.Ordinal)

        Private _isPreviewResult As Boolean
        ''' <summary>Die geplante Vorschau, die noch auf ihre Wartezeit wartet; Nothing ohne.</summary>
        Private _previewRefresh As CancellationTokenSource
        ''' <summary>Waehrend eines Laufs, eines Speicherns oder eines Zugs in der Maske haette eine
        ''' Vorschau beginnen sollen; sie wird danach geplant.</summary>
        Private _previewWanted As Boolean

        ''' <summary>Das Ergebnis rechts ist eine Vorschau in kleiner Groesse; Speichern braucht den
        ''' vollen Lauf.</summary>
        Public Property IsPreviewResult As Boolean
            Get
                Return _isPreviewResult
            End Get
            Private Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_isPreviewResult, value)
                Me.RaisePropertyChanged(NameOf(CanSave))
                Me.RaisePropertyChanged(NameOf(IsMergeNextStep))
                Me.RaisePropertyChanged(NameOf(CanExportLayers))
                Me.RaisePropertyChanged(NameOf(CanOpenInEditor))
                RaiseDifferenceState()
                Me.RaisePropertyChanged(NameOf(ResultCaption))
                Me.RaisePropertyChanged(NameOf(StageCaption))
            End Set
        End Property

        Public ReadOnly Property PreviewCommand As ICommand

        Private Async Sub StartPreview()
            Try
                Await RunAsync(preview:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.Preview", ex)
            End Try
        End Sub

        ''' <summary>Die Pfade der Aufnahmen, die mitgerechnet werden, in der Reihenfolge der Quellen.</summary>
        Public Function IncludedPaths() As List(Of String)
            Dim excluded = New HashSet(Of String)(Rows.Where(Function(r) Not r.IsIncluded).Select(Function(r) r.Source.Path), StringComparer.Ordinal)
            Return _paths.Where(Function(p) Not excluded.Contains(p)).ToList()
        End Function

        ''' <summary>Laedt eine Aufnahme voll fuer den Rechenkern und behaelt nebenbei ihre verkleinerte
        ''' Fassung fuer spaetere Vorschauen.</summary>
        Private Function LoadFullFrameAndKeep(path As String) As LinearDngImage
            Dim image = If(_runFrames?.Take(path), DecodeFrame(path, keepForDenoise:=_runDenoiseStrength.HasValue))
            If image Is Nothing Then Return Nothing
            _runRasterWidth = image.Width
            _runRasterHeight = image.Height
            _previewFactorSeen = MergePreviewFrames.FactorFor(image.Width, image.Height)
            SyncLock _previewFramesLock
                If Not _previewFrames.ContainsKey(path) Then
                    Using MergeRunTrace.Section("kleine Fassung fuer die Oberflaeche")
                        _previewFrames(path) = MergePreviewFrames.Downscale(image, MergePreviewFrames.FactorFor(image.Width, image.Height))
                    End Using
                End If
            End SyncLock
            ' Entrauschen erst nach der verkleinerten Fassung: die Vorschau rechnet ohne Modell.
            ApplyRunDenoise(path, image)
            Return image
        End Function

        ''' <summary>Die verkleinerte Aufnahme fuer die Vorschau: aus dem Speicher oder einmal entwickelt.
        ''' Immer eine eigene Kopie, der Rechenkern verbraucht die Punkte.</summary>
        Private Function LoadPreviewFrame(path As String) As LinearDngImage
            Dim small As LinearDngImage = Nothing
            SyncLock _previewFramesLock
                _previewFrames.TryGetValue(path, small)
            End SyncLock
            If small Is Nothing Then
                Dim image = DecodeFrame(path)
                If image Is Nothing Then Return Nothing
                _previewFactorSeen = MergePreviewFrames.FactorFor(image.Width, image.Height)
                small = MergePreviewFrames.Downscale(image, _previewFactorSeen)
                If small Is Nothing Then Return Nothing
                SyncLock _previewFramesLock
                    _previewFrames(path) = small
                End SyncLock
            End If
            _runRasterWidth = small.Width
            _runRasterHeight = small.Height
            Return MergePreviewFrames.Copy(small)
        End Function

        ''' <summary>Liegen die verkleinerten Fassungen aller mitgerechneten Aufnahmen schon vor? Dann
        ''' kostet eine Vorschau keinen Decode.</summary>
        Public Function HasAllPreviewFrames() As Boolean
            Dim paths = IncludedPaths()
            SyncLock _previewFramesLock
                Return paths.Count > 0 AndAlso paths.All(Function(p) _previewFrames.ContainsKey(p))
            End SyncLock
        End Function

        Private Function PreviewFactor() As Integer
            If _fullWidth <= 0 AndAlso _previewFactorSeen > 0 Then Return _previewFactorSeen
            Return MergePreviewFrames.FactorFor(_fullWidth, _fullHeight)
        End Function

        ''' <summary>Die Verschiebungen von Hand (Fahrplan Punkt 8) fuer einen Lauf, je Pfad in Punkten
        ''' seines Rasters (bei der Vorschau durch ihren Faktor geteilt); Nothing ohne.</summary>
        Private Function AlignmentOffsetsForRun(preview As Boolean) As IReadOnlyDictionary(Of String, MergeAlignmentOffset)
            Dim result As New Dictionary(Of String, MergeAlignmentOffset)(StringComparer.Ordinal)
            For Each row In Rows.Where(Function(r) r.HasAlignmentOffset AndAlso Not r.IsReference)
                result(row.Source.Path) = If(preview, row.AlignmentOffset.Scaled(PreviewFactor()), row.AlignmentOffset)
            Next
            Return If(result.Count = 0, Nothing, result)
        End Function

        ''' <summary>Die HDR-Ausrichtungen des letzten vollen Laufs fuer diese Aufnahmen, bei der
        ''' Vorschau ins kleine Raster umgerechnet; Nothing, wenn keine passen (auch bei einem anderen
        ''' Bereich fuer die Ausrichtung: dann wird neu ausgerichtet).</summary>
        Private Function KnownHdrAlignments(reference As String, paths As IEnumerable(Of String), preview As Boolean,
                                            region As MergeAlignmentRegion) As IReadOnlyDictionary(Of String, HdrFrameReport)
            If _fullKind <> MergeKind.Hdr OrElse Not String.Equals(_fullReference, reference, StringComparison.Ordinal) OrElse _fullHdr.Count = 0 Then Return Nothing
            If Not _fullRegion.SameAs(region) Then Return Nothing
            Dim result As New Dictionary(Of String, HdrFrameReport)(StringComparer.Ordinal)
            For Each p In paths
                Dim report As HdrFrameReport = Nothing
                If p = reference OrElse Not _fullHdr.TryGetValue(p, report) Then Continue For
                result(p) = If(preview, MergePreviewFrames.HdrToPreview(report, PreviewFactor()), report)
            Next
            Return If(result.Count = 0, Nothing, result)
        End Function

        ''' <summary>Die gemerkten Paare des letzten vollen Fokusstapels (Nachbarin und Aufnahme mit
        ''' ihrer Abbildung), bei der Vorschau ins kleine Raster umgerechnet. Der Kern sucht nur Paare
        ''' neu, die es so noch nicht gab, etwa ueber eine ausgeschlossene Aufnahme hinweg; das Ergebnis
        ''' stimmt dann mit einem frischen Lauf ohne sie ueberein.</summary>
        Private Function KnownStackPairs(reference As String, preview As Boolean, region As MergeAlignmentRegion) As IReadOnlyDictionary(Of String, FocusStackPair)
            If _fullKind <> MergeKind.FocusStack OrElse Not String.Equals(_fullReference, reference, StringComparison.Ordinal) OrElse _fullStack.Count = 0 Then Return Nothing
            If Not _fullRegion.SameAs(region) Then Return Nothing
            If Not preview Then Return New Dictionary(Of String, FocusStackPair)(_fullStack, StringComparer.Ordinal)
            Dim result As New Dictionary(Of String, FocusStackPair)(StringComparer.Ordinal)
            For Each entry In _fullStack
                result(entry.Key) = New FocusStackPair With {
                    .Model = entry.Value.Model,
                    .Transform = MergePreviewFrames.ToPreview(entry.Value.Transform, PreviewFactor()),
                    .Field = entry.Value.Field?.Scaled(PreviewFactor()),
                    .FieldTransform = MergePreviewFrames.ToPreview(entry.Value.FieldTransform, PreviewFactor())}
            Next
            Return result
        End Function

        ''' <summary>Merkt die Ausrichtungen eines vollen Laufs. Was schon bekannt ist, bleibt; neu
        ''' gerechnete kommen dazu, damit spaeter auch eine wieder aufgenommene Aufnahme passt. Ein
        ''' anderer Bereich fuer die Ausrichtung verwirft die alten. Auch gescheiterte stehen hier: die
        ''' Vorschau zeigt sie so, der naechste volle Lauf sucht sie neu (MergeKnownAlignments).</summary>
        Private Sub RememberFullAlignments(reference As String, width As Integer, height As Integer, region As MergeAlignmentRegion)
            Dim kind = _kind
            If kind <> _fullKind OrElse Not String.Equals(reference, _fullReference, StringComparison.Ordinal) OrElse Not _fullRegion.SameAs(region) Then
                _fullHdr.Clear()
                _fullStack.Clear()
            End If
            _fullKind = kind
            _fullReference = reference
            _fullRegion = region
            _fullWidth = width
            _fullHeight = height
            If kind = MergeKind.Hdr Then
                For Each report In If(_lastHdr?.Result?.Frames, New List(Of HdrFrameReport)())
                    If Not String.Equals(report.Path, reference, StringComparison.Ordinal) Then _fullHdr(report.Path) = report
                Next
            Else
                For Each report In If(_lastStack?.Result?.Frames, New List(Of FocusStackFrameReport)())
                    If String.Equals(report.Path, reference, StringComparison.Ordinal) Then Continue For
                    _fullStack(FocusStackService.PairKey(report.PreviousPath, report.Path)) =
                        New FocusStackPair With {.Path = report.Path, .FoundDenoised = report.FoundDenoised,
                                                 .Transform = report.PairTransform, .Model = report.Model,
                                                 .Field = report.Field, .FieldTransform = report.Transform}
                Next
            End If
        End Sub

        ''' <summary>Nach Ausschliessen oder neuer Bezugsaufnahme: liegt schon ein Ergebnis vor und sind
        ''' alle verkleinerten Aufnahmen da, rechnet die Vorschau kurz danach von selbst neu (ohne Decode,
        ''' Ausrichtungen aus dem vollen Lauf). Sonst bleibt es beim Knopf. Waehrend eines Laufs, eines
        ''' Speicherns oder eines Zugs in der Maske merkt sie sich nur, dass danach zu rechnen ist.</summary>
        Private Async Sub SchedulePreviewRefresh()
            Try
                CancelScheduledPreview()
                If _isRunning OrElse _isSaving OrElse IsMaskDragActive Then
                    _previewWanted = True
                    Return
                End If
                _previewWanted = False
                If Not HasResult OrElse Not CanMerge OrElse Not HasAllPreviewFrames() Then Return
                Dim token As New CancellationTokenSource()
                _previewRefresh = token
                Await Task.Delay(300)
                If token.IsCancellationRequested Then Return
                _previewRefresh = Nothing
                If Not CanMerge Then Return
                Await RunAsync(preview:=True, automatic:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.PreviewRefresh", ex)
            End Try
        End Sub

        ''' <summary>Nimmt eine geplante Vorschau zurueck, die noch nicht rechnet. True, wenn es eine gab.</summary>
        Private Function CancelScheduledPreview() As Boolean
            Dim scheduled = _previewRefresh
            _previewRefresh = Nothing
            scheduled?.Cancel()
            Return scheduled IsNot Nothing
        End Function

        ''' <summary>Laeuft gerade ein Zug in der Maske (Strich, Form, Griff eines Verlaufs) oder am Rahmen?</summary>
        Private ReadOnly Property IsMaskDragActive As Boolean
            Get
                Return _strokeIndex >= 0 OrElse _shapeStart.HasValue OrElse _gradientHandle >= 0 OrElse _isFrameDragActive
            End Get
        End Property

        Private _isFrameDragActive As Boolean

        ''' <summary>Zieht die Ansicht gerade am Rahmen (Zuschnitt oder Bereich fuer die Ausrichtung)? Bis
        ''' zum Loslassen beginnt keine Vorschau, sie naehme dem Zug das Bild weg.</summary>
        Public Property IsFrameDragActive As Boolean
            Get
                Return _isFrameDragActive
            End Get
            Set(value As Boolean)
                If _isFrameDragActive = value Then Return
                _isFrameDragActive = value
                If value Then
                    HoldPreviewForDrag()
                ElseIf _previewWanted Then
                    SchedulePreviewRefresh()
                End If
            End Set
        End Property

        ''' <summary>Beginn eines Zugs in der Maske: eine geplante Vorschau rechnete mit dem halben Strich
        ''' und naehme dem Zug das Bild weg. Sie kommt nach dem Loslassen.</summary>
        Private Sub HoldPreviewForDrag()
            If CancelScheduledPreview() Then _previewWanted = True
        End Sub

        Private Sub OnIncludedChanged(row As MergeShotRow)
            ' Die Bezugsaufnahme rechnet immer mit.
            If row.IsReference AndAlso Not row.IsIncluded Then
                row.SetIncludedQuietly(True)
                Return
            End If
            Me.RaisePropertyChanged(NameOf(CanMerge))
            Me.RaisePropertyChanged(NameOf(HasShotsWithoutSharpness))
            Me.RaisePropertyChanged(NameOf(IncludedCountText))
            ' Eine Aufnahme, die im gezeigten Ergebnis nicht steckt: es passt nicht mehr zur Liste.
            If row.IsIncluded AndAlso Not IsPartOfLastRun(row.Source.Path) Then MarkResultOutdated(fullOnly:=True)
            SchedulePreviewRefresh()
        End Sub

        ''' <summary>Steckt die Aufnahme im letzten Lauf (hat er eine Lage fuer sie gefunden)?</summary>
        Private Function IsPartOfLastRun(path As String) As Boolean
            If IsFocusStack Then Return _lastStack?.Result IsNot Nothing AndAlso _lastStack.Result.Frames.Any(Function(f) String.Equals(f.Path, path, StringComparison.Ordinal))
            Return _lastHdr?.Result IsNot Nothing AndAlso _lastHdr.Result.Frames.Any(Function(f) String.Equals(f.Path, path, StringComparison.Ordinal))
        End Function

        ''' <summary>"n von m Aufnahmen", sobald eine ausgeschlossen ist; sonst leer.</summary>
        Public ReadOnly Property IncludedCountText As String
            Get
                Dim included = Rows.Where(Function(r) r.IsIncluded).Count()
                If included = Rows.Count Then Return ""
                Return String.Format(LocalizationService.T("{0} von {1} Aufnahmen werden zusammengefügt"), included, Rows.Count)
            End Get
        End Property

        ''' <summary>Die Auswertung des gezeigten Ergebnisses in die Zeilen (Fahrplan Punkt 7): Anteil je
        ''' Aufnahme aus der Karte (Fokusstapel: Felder mit Unterschied, in denen sie die schaerfste ist; HDR:
        ''' Zellen, in denen sie am meisten traegt), beim Fokusstapel dazu Luecken zwischen Nachbarn und
        ''' Aufnahmen ohne scharfe Stelle am Anfang und Ende.</summary>
        Private Sub UpdateAnalysis()
            For Each row In Rows
                row.AnalysisText = ""
                row.IsWithoutSharpness = False
            Next
            Dim map = CurrentOriginMap()
            Dim paths = _mapPaths
            If map Is Nothing OrElse paths Is Nothing OrElse paths.Count = 0 Then
                Me.RaisePropertyChanged(NameOf(HasShotsWithoutSharpness))
                Return
            End If
            Dim byPath = Rows.ToDictionary(Function(r) r.Source.Path, StringComparer.Ordinal)
            Dim focus = If(IsFocusStack, map.FocusAnalysis(paths.Count), Nothing)
            Dim shares = If(focus?.WinShares, map.Shares(paths.Count))
            For i = 0 To paths.Count - 1
                Dim row As MergeShotRow = Nothing
                If Not byPath.TryGetValue(paths(i), row) Then Continue For
                Dim percent = Math.Round(shares(i) * 100).ToString("0", CultureInfo.CurrentCulture)
                If focus IsNot Nothing AndAlso focus.WithoutSharpness(i) AndAlso Not row.IsReference Then
                    row.IsWithoutSharpness = True
                    row.AnalysisText = String.Format(LocalizationService.T("Anteil {0} %, keine scharfe Stelle"), percent)
                ElseIf focus IsNot Nothing AndAlso focus.GapAfter(i) Then
                    row.AnalysisText = String.Format(LocalizationService.T("Anteil {0} %, Lücke zur nächsten Aufnahme"), percent)
                Else
                    row.AnalysisText = String.Format(LocalizationService.T("Anteil {0} %"), percent)
                End If
            Next
            Me.RaisePropertyChanged(NameOf(HasShotsWithoutSharpness))
        End Sub

        Public ReadOnly Property ExcludeWithoutSharpnessCommand As ICommand

        ''' <summary>Gibt es Aufnahmen ohne scharfe Stelle, die mitrechnen?</summary>
        Public ReadOnly Property HasShotsWithoutSharpness As Boolean
            Get
                Return Rows.Any(Function(r) r.IsWithoutSharpness AndAlso r.IsIncluded)
            End Get
        End Property

        ''' <summary>Schliesst die Aufnahmen ohne scharfe Stelle aus (ein Klick, ohne Rueckfrage, wie der Haken).</summary>
        Public Sub ExcludeShotsWithoutSharpness()
            If _isRunning Then Return
            For Each row In Rows.Where(Function(r) r.IsWithoutSharpness AndAlso Not r.IsReference).ToList()
                row.IsIncluded = False
            Next
            Me.RaisePropertyChanged(NameOf(HasShotsWithoutSharpness))
        End Sub

        ''' <summary>Setzt in der Liste den Hinweis an den Aufnahmen, deren Ausrichtung unsicher blieb oder
        ''' deren Lage gegen die vorige springt, und den Verlauf von Massstab und Versatz
        ''' (MergeAlignmentTrend, Fahrplan Punkt 11a); nimmt beides an allen anderen weg.
        ''' <paramref name="frames"/>: Pfad, Abbildung samt Lage von Hand, gescheitert; in der
        ''' Reihenfolge des Laufs.</summary>
        Private Sub MarkAlignment(frames As IReadOnlyList(Of (Path As String, Transform As Double(), Failed As Boolean)))
            Dim byPath As New Dictionary(Of String, (Entry As MergeAlignmentTrend.Entry, Failed As Boolean))(StringComparer.Ordinal)
            Dim size = Rows.Select(Function(r) r.Source).FirstOrDefault(Function(s) s IsNot Nothing AndAlso s.Width > 0)
            If frames IsNot Nothing AndAlso size IsNot Nothing Then
                Dim trend = MergeAlignmentTrend.Compute(frames.Select(Function(f) f.Transform).ToList(), size.Width, size.Height)
                For i = 0 To frames.Count - 1
                    byPath(frames(i).Path) = (trend(i), frames(i).Failed)
                Next
            End If
            For Each row In Rows
                Dim found As (Entry As MergeAlignmentTrend.Entry, Failed As Boolean) = Nothing
                If Not byPath.TryGetValue(row.Source.Path, found) Then
                    row.AlignmentText = ""
                    row.TrendText = ""
                    Continue For
                End If
                row.AlignmentText = If(found.Failed, LocalizationService.T("Ausrichtung unsicher"),
                                       If(found.Entry.IsJump, LocalizationService.T("Sprung in der Lage zur vorigen Aufnahme"), ""))
                row.TrendText = String.Format(LocalizationService.T("Maßstab {0} %, Mitte X {1}, Y {2}"),
                                              ((found.Entry.Scale - 1.0) * 100.0).ToString("+0.00;-0.00;0.00", CultureInfo.CurrentCulture),
                                              found.Entry.OffsetX.ToString("0.0", CultureInfo.CurrentCulture),
                                              found.Entry.OffsetY.ToString("0.0", CultureInfo.CurrentCulture))
            Next
        End Sub

        ''' <summary>Waehlt die naechste (+1) oder vorige (-1) Aufnahme der Liste, ohne ueber das Ende
        ''' hinauszugehen; STRG und Mausrad ueber der Buehne.</summary>
        Public Sub SelectNeighborShot(direction As Integer)
            If Rows.Count = 0 OrElse direction = 0 Then Return
            Dim index = If(_selectedRow Is Nothing, -1, Rows.IndexOf(_selectedRow))
            Dim target = Math.Max(0, Math.Min(Rows.Count - 1, index + Math.Sign(direction)))
            If index < 0 Then target = 0
            SelectedRow = Rows(target)
        End Sub

        ''' <summary>Die Vorpruefung einer Reihe samt Schaetzung des Arbeitsspeichers. Arbeitsflaeche und
        ''' mehrere Reihen rufen beide diese eine Stelle, damit sie dieselbe Schaetzung lesen. Mit
        ''' <paramref name="throwWithoutMemory"/> wird fehlender Speicher beim Lesen zur
        ''' OutOfMemoryException, statt eine Aufnahme als nicht lesbar zu melden.</summary>
        Friend Shared Function CheckSeries(kind As MergeKind, paths As IEnumerable(Of String), Optional throwWithoutMemory As Boolean = False) As HdrMergeCheck
            Dim focusStack = kind = MergeKind.FocusStack
            Dim check = HdrMergeService.CheckSources(paths, keepOrder:=focusStack,
                                                     pixelBytes:=If(focusStack, FocusStackService.BytesPerPixel, HdrMergeService.BytesPerPixel),
                                                     allowImages:=True, throwWithoutMemory:=throwWithoutMemory)
            ' HDR aus fertigen Bildern ist die Belichtungsverschmelzung mit eigenem Bedarf.
            Dim usable = check.Sources.FirstOrDefault(Function(s) s.Supported)
            If Not focusStack AndAlso check.IsImageSeries AndAlso usable IsNot Nothing Then
                check.RequiredBytes = CLng(usable.Width) * usable.Height * ExposureFusion.BytesPerPixel
            End If
            ' Die Ebenenausgabe zaehlt hier nicht mit: sie prueft ihren Bedarf, wenn sie beginnt (LayerExportMemoryHint).
            Return check
        End Function

        ''' <summary>Bedarf und freier Speicher in GB als Satz; ohne Angabe des Systems nur der Bedarf.</summary>
        Private Shared Function MemoryEstimateText(requiredBytes As Long, availableBytes As Long) As String
            Const Gigabyte As Double = 1024.0 * 1024.0 * 1024.0
            Dim requiredText = (requiredBytes / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture)
            If availableBytes <= 0 Then Return String.Format(LocalizationService.T("Speicherbedarf rund {0} GB"), requiredText)
            Return String.Format(LocalizationService.T("Speicherbedarf rund {0} GB, frei {1} GB"), requiredText,
                                 (availableBytes / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture))
        End Function

        ''' <summary>Der Hinweis vor der Ebenenausgabe eines Ergebnisses dieser Groesse, wenn der freie
        ''' Speicher nach der Schaetzung nicht reicht; sonst leer. Er haelt die Ausgabe nicht auf.</summary>
        Friend Shared Function LayerExportMemoryHint(width As Integer, height As Integer) As String
            Dim required = CLng(width) * height * MergeLayerExport.BytesPerPixel
            Dim available = AvailableMemoryService.AvailableBytes()
            Return If(available > 0 AndAlso required > available, MemoryEstimateText(required, available), "")
        End Function

        ''' <summary>Die Warnung, wenn das Ergebnis im Zwischenordner oder am Ziel neben
        ''' <paramref name="firstSource"/> keinen Platz findet; leer, wenn es passt oder sich nichts lesen
        ''' laesst. Arbeitsflaeche und mehrere Reihen nutzen dieselbe Rechnung.</summary>
        Friend Shared Function DiskSpaceWarning(check As HdrMergeCheck, firstSource As String) As String
            Dim usable = check?.Sources.FirstOrDefault(Function(s) s.Supported)
            If usable Is Nothing Then Return ""
            Dim needed = EstimatedResultBytes(usable.Width, usable.Height)
            Dim tempFree = FreeBytesAt(Path.GetTempPath())
            Dim targetFree = FreeBytesAt(If(Path.GetDirectoryName(If(firstSource, "")), ""))
            If (tempFree >= 0 AndAlso tempFree < needed) OrElse (targetFree >= 0 AndAlso targetFree < needed) Then
                Return String.Format(LocalizationService.T("Für das Ergebnis sind rund {0} MB Platz nötig, auf dem Laufwerk ist weniger frei."),
                                     (needed \ (1024L * 1024L)).ToString(CultureInfo.CurrentCulture))
            End If
            Return ""
        End Function

        ''' <summary>Bytes, die das Ergebnis auf der Platte hoechstens ungefaehr braucht: 16 Bit je Kanal
        ''' (HDR aus RAW gepackt, also weniger), dazu ein Zuschlag fuer Vorschau und Kopf.</summary>
        Friend Shared Function EstimatedResultBytes(width As Integer, height As Integer) As Long
            Return CLng(width) * height * 6L + 4L * 1024L * 1024L
        End Function

        ''' <summary>Freier Platz auf dem Laufwerk des Ordners, -1 wenn er sich nicht lesen laesst.</summary>
        Friend Shared Function FreeBytesAt(folder As String) As Long
            Try
                If String.IsNullOrEmpty(folder) Then Return -1
                ' Der tiefste Einhaengepunkt, unter dem der Ordner liegt, nicht nur die Wurzel.
                Dim best = DriveInfo.GetDrives().Where(Function(d) d.IsReady AndAlso
                                                                  Path.GetFullPath(folder).StartsWith(d.RootDirectory.FullName, StringComparison.Ordinal)).
                                                     OrderByDescending(Function(d) d.RootDirectory.FullName.Length).FirstOrDefault()
                Return If(best Is Nothing, -1L, best.AvailableFreeSpace)
            Catch ex As Exception
                Return -1
            End Try
        End Function

        Private Shared Function CancelledText(focusStack As Boolean) As String
            Return If(focusStack, LocalizationService.T("Fokusstapel abgebrochen"), LocalizationService.T("HDR abgebrochen"))
        End Function

        ''' <summary>Die Hinweise eines Laufs: unsichere Ausrichtung, schmaler gemeinsamer Bereich. Je
        ''' ein ganzer Satz mit eigenem Schluessel; leer, wenn es nichts zu sagen gibt.</summary>
        Friend Shared Function ResultNotes(failedAlignments As Integer?, commonAreaFraction As Double?) As String
            Dim sentences As New List(Of String)()
            If failedAlignments.HasValue AndAlso failedAlignments.Value > 0 Then
                sentences.Add(String.Format(LocalizationService.T("Bei {0} Aufnahme(n) blieb die Ausrichtung unsicher; Kanten können doppelt erscheinen."),
                                            failedAlignments.Value))
            End If
            If commonAreaFraction.HasValue AndAlso commonAreaFraction.Value < CommonAreaNotice Then
                sentences.Add(String.Format(LocalizationService.T("Nur {0} % der Fläche liegen in allen Aufnahmen; am Rand lohnt ein Zuschnitt."),
                                            Math.Floor(commonAreaFraction.Value * 100).ToString(CultureInfo.CurrentCulture)))
            End If
            Return String.Join(" ", sentences)
        End Function

        ''' <summary>Wie <see cref="ResultNotes"/>, bei HDR mit den Namen der unsicheren Aufnahmen und dem Hinweis auf
        ''' die Lichter: meist ist es die dunkelste, und nur sie zeigt die hellsten Stellen.</summary>
        Friend Shared Function HdrResultNotes(result As HdrMergeResult) As String
            If result Is Nothing Then Return ""
            Dim uncertain = result.Frames.Where(Function(f) f.AlignmentFailed AndAlso Not String.IsNullOrEmpty(f.Path)).
                                          Select(Function(f) Path.GetFileName(f.Path)).ToList()
            If uncertain.Count = 0 Then Return ResultNotes(result.FailedAlignments, result.CommonAreaFraction)
            Return WithSentence(String.Format(LocalizationService.T("Ausrichtung unsicher bei {0}: Kanten können doppelt erscheinen, und in den Lichtern kann Zeichnung fehlen."), String.Join(", ", uncertain)),
                                ResultNotes(0, result.CommonAreaFraction))
        End Function

        ''' <summary>Bricht einen laufenden Auftrag ab; es bleibt keine Datei zurueck.</summary>
        Public Sub CancelRun()
            Try
                _cancel?.Cancel()
            Catch ex As ObjectDisposedException
            End Try
        End Sub

        ' ── Overlays (Stufe V2) ───────────────────────────────────────────────

        Private _originOverlayBitmap As Bitmap
        Private _secondOverlayBitmap As Bitmap
        Private _showOriginOverlay As Boolean
        Private _showSecondOverlay As Boolean
        Private _overlayOpacity As Double = 0.65

        ''' <summary>Die Herkunfts- (Fokusstapel) bzw. Gewichtskarte (HDR) in den Farben der Liste.</summary>
        Public Property OriginOverlayBitmap As Bitmap
            Get
                Return _originOverlayBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_originOverlayBitmap, value)
                Me.RaisePropertyChanged(NameOf(HasOriginOverlay))
                Me.RaisePropertyChanged(NameOf(IsOriginOverlayVisible))
                Me.RaisePropertyChanged(NameOf(IsMapBarVisible))
            End Set
        End Property

        ''' <summary>Die Schaerfe des Fokusstapels: die scharfen Kanten des Ergebnisses (Fokus-Peaking).
        ''' Bei HDR leer.</summary>
        Public Property SecondOverlayBitmap As Bitmap
            Get
                Return _secondOverlayBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_secondOverlayBitmap, value)
                Me.RaisePropertyChanged(NameOf(HasSecondOverlay))
                Me.RaisePropertyChanged(NameOf(IsSecondOverlayVisible))
            End Set
        End Property

        Public ReadOnly Property HasOriginOverlay As Boolean
            Get
                Return _originOverlayBitmap IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property HasSecondOverlay As Boolean
            Get
                Return _secondOverlayBitmap IsNot Nothing
            End Get
        End Property

        Public Property ShowOriginOverlay As Boolean
            Get
                Return _showOriginOverlay
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_showOriginOverlay, value)
                Me.RaisePropertyChanged(NameOf(IsOriginOverlayVisible))
                Me.RaisePropertyChanged(NameOf(IsMapBarVisible))
            End Set
        End Property

        Public Property ShowSecondOverlay As Boolean
            Get
                Return _showSecondOverlay
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_showSecondOverlay, value)
                Me.RaisePropertyChanged(NameOf(IsSecondOverlayVisible))
            End Set
        End Property

        ''' <summary>Deckkraft und Legende an der Buehne: nur mit einer Karte darueber.</summary>
        Public ReadOnly Property IsMapBarVisible As Boolean
            Get
                Return IsOriginOverlayVisible OrElse IsGhostOverlayVisible
            End Get
        End Property

        Public ReadOnly Property IsOriginOverlayVisible As Boolean
            Get
                Return _showOriginOverlay AndAlso _originOverlayBitmap IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property IsSecondOverlayVisible As Boolean
            Get
                Return _showSecondOverlay AndAlso _secondOverlayBitmap IsNot Nothing
            End Get
        End Property

        ''' <summary>Deckkraft der Herkunfts- bzw. Gewichtskarte, ab Werk 65 Prozent.</summary>
        Public Property OverlayOpacity As Double
            Get
                Return _overlayOpacity
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_overlayOpacity, Math.Max(0.0, Math.Min(1.0, value)))
                Me.RaisePropertyChanged(NameOf(OverlayOpacityPercent))
            End Set
        End Property

        ''' <summary>Deckkraft der Karten in Prozent, fuer den Regler wie im Editor.</summary>
        Public Property OverlayOpacityPercent As Double
            Get
                Return _overlayOpacity * 100.0
            End Get
            Set(value As Double)
                OverlayOpacity = value / 100.0
            End Set
        End Property

        ''' <summary>Die Liste der Aufnahmen mit grossen Vorschauen (Fahrplan Nr. 11), um eine verwackelte
        ''' oder falsch belichtete Aufnahme zu finden. Gilt fuer die Sitzung der Anwendung, auch ueber
        ''' ein neues Oeffnen der Arbeitsflaeche hinweg.</summary>
        Private Shared _largeShotPreviews As Boolean

        Public Property ShowLargeShotPreviews As Boolean
            Get
                Return _largeShotPreviews
            End Get
            Set(value As Boolean)
                If _largeShotPreviews = value Then Return
                _largeShotPreviews = value
                Me.RaisePropertyChanged(NameOf(ShowLargeShotPreviews))
                Me.RaisePropertyChanged(NameOf(ShowSmallShotPreviews))
            End Set
        End Property

        ''' <summary>Das Gegenteil, fuer das kleine Bild in der Zeile.</summary>
        Public ReadOnly Property ShowSmallShotPreviews As Boolean
            Get
                Return Not _largeShotPreviews
            End Get
        End Property

        Public ReadOnly Property ToggleLargeShotPreviewsCommand As ICommand
        Public ReadOnly Property ToggleOriginOverlayCommand As ICommand
        Public ReadOnly Property ToggleSecondOverlayCommand As ICommand
        Public ReadOnly Property ToggleGhostOverlayCommand As ICommand
        Public ReadOnly Property ToggleSaturationCommand As ICommand

        Private _ghostOverlayBitmap As Bitmap
        Private _showGhostOverlay As Boolean

        ''' <summary>Wo die Maske fuer Bewegung gegriffen hat, in Rot, bei HDR wie beim Fokusstapel.</summary>
        Public Property GhostOverlayBitmap As Bitmap
            Get
                Return _ghostOverlayBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_ghostOverlayBitmap, value)
                Me.RaisePropertyChanged(NameOf(HasGhostOverlay))
                Me.RaisePropertyChanged(NameOf(IsGhostOverlayVisible))
                Me.RaisePropertyChanged(NameOf(IsMapBarVisible))
            End Set
        End Property

        Public ReadOnly Property HasGhostOverlay As Boolean
            Get
                Return _ghostOverlayBitmap IsNot Nothing
            End Get
        End Property

        Public Property ShowGhostOverlay As Boolean
            Get
                Return _showGhostOverlay
            End Get
            Set(value As Boolean)
                Me.RaiseAndSetIfChanged(_showGhostOverlay, value)
                Me.RaisePropertyChanged(NameOf(IsGhostOverlayVisible))
                Me.RaisePropertyChanged(NameOf(IsMapBarVisible))
            End Set
        End Property

        Public ReadOnly Property IsGhostOverlayVisible As Boolean
            Get
                Return _showGhostOverlay AndAlso _ghostOverlayBitmap IsNot Nothing
            End Get
        End Property

        Private _showSaturation As Boolean
        Private _shotSaturationBitmap As Bitmap

        ''' <summary>Bei HDR: die gesaettigten Stellen der links gezeigten Aufnahme in Rot. Kostet einen
        ''' zweiten Decode je Aufnahme, deshalb erst auf Wunsch.</summary>
        Public Property ShowSaturation As Boolean
            Get
                Return _showSaturation
            End Get
            Set(value As Boolean)
                If _showSaturation = value Then Return
                Me.RaiseAndSetIfChanged(_showSaturation, value)
                Me.RaisePropertyChanged(NameOf(IsSaturationVisible))
                If value AndAlso _selectedRow IsNot Nothing Then
                    Dim ignored = LoadShotPreviewAsync(_selectedRow)
                End If
            End Set
        End Property

        Public Property ShotSaturationBitmap As Bitmap
            Get
                Return _shotSaturationBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_shotSaturationBitmap, value)
                Me.RaisePropertyChanged(NameOf(IsSaturationVisible))
            End Set
        End Property

        Public ReadOnly Property IsSaturationVisible As Boolean
            Get
                Return _showSaturation AndAlso IsHdr AndAlso _shotSaturationBitmap IsNot Nothing
            End Get
        End Property

        ' ── Differenz und Nachstellen der Ausrichtung (Fahrplan Punkt 8) ──────

        Private _showDifference As Boolean
        Private _shotDifferenceBitmap As Bitmap

        ''' <summary>Differenz: statt der Aufnahme links ihr Unterschied zur Bezugsaufnahme, beide so
        ''' gelegt und so hell wie im Ergebnis (<see cref="BuildDifferenceLayer"/>). Wo die Ausrichtung
        ''' stimmt, bleibt es dunkel; ein Versatz zeigt helle Doppelkanten. Kostet einen zweiten Decode
        ''' je Aufnahme (die Bezugsaufnahme), deshalb erst auf Wunsch.</summary>
        Public Property ShowDifference As Boolean
            Get
                Return _showDifference
            End Get
            Set(value As Boolean)
                If _showDifference = value Then Return
                Me.RaiseAndSetIfChanged(_showDifference, value)
                Me.RaisePropertyChanged(NameOf(IsDifferenceVisible))
                Me.RaisePropertyChanged(NameOf(ShotCaption))
                Me.RaisePropertyChanged(NameOf(StageCaption))
                If value AndAlso _selectedRow IsNot Nothing Then
                    Dim ignored = LoadShotPreviewAsync(_selectedRow)
                End If
            End Set
        End Property

        Public ReadOnly Property ToggleDifferenceCommand As ICommand

        ''' <summary>Gibt es eine gueltige Ausrichtung, gegen die die Differenz die Aufnahme legen kann? Nach
        ''' einem Lauf ja; nach dem Wiederoeffnen nur, wenn die gespeicherte Ausrichtung noch gilt. Sonst
        ''' zeigte die Differenz die Aufnahme ungelegt, und jede Aufnahme saehe falsch ausgerichtet aus.</summary>
        Public ReadOnly Property CanShowDifference As Boolean
            Get
                Dim frames = If(IsFocusStack, _lastStack?.Result?.Frames?.Count, _lastHdr?.Result?.Frames?.Count)
                Return If(frames, 0) > 0
            End Get
        End Property

        ''' <summary>Die Differenz ein oder aus (Knopf, Taste D). Ohne gueltige Ausrichtung bleibt sie aus,
        ''' und die Statuszeile sagt, warum.</summary>
        Private Sub ToggleDifference()
            If Not _showDifference AndAlso Not CanShowDifference Then
                StatusText = LocalizationService.T("Die Differenz braucht eine gültige Ausrichtung. Erst Zusammenfügen oder Vorschau rechnen.")
                Return
            End If
            ShowDifference = Not ShowDifference
        End Sub

        Private _keepDifferenceForRun As Boolean

        ''' <summary>Meldet <see cref="CanShowDifference"/> neu und schaltet eine Differenz ab, die keine gueltige
        ''' Ausrichtung mehr hat. Waehrend eines Laufs fehlt sie nur voruebergehend: erst an seinem Ende
        ''' entscheidet sich, ob die Differenz bleibt.</summary>
        Private Sub RaiseDifferenceState()
            Me.RaisePropertyChanged(NameOf(CanShowDifference))
            If _showDifference AndAlso Not _keepDifferenceForRun AndAlso Not CanShowDifference Then ShowDifference = False
        End Sub

        Public Property ShotDifferenceBitmap As Bitmap
            Get
                Return _shotDifferenceBitmap
            End Get
            Private Set(value As Bitmap)
                Me.RaiseAndSetIfChanged(_shotDifferenceBitmap, value)
                Me.RaisePropertyChanged(NameOf(IsDifferenceVisible))
            End Set
        End Property

        Public ReadOnly Property IsDifferenceVisible As Boolean
            Get
                Return _showDifference AndAlso _shotDifferenceBitmap IsNot Nothing
            End Get
        End Property

        ''' <summary>Laesst sich die gewaehlte Aufnahme von Hand nachstellen? Nur nach einem Lauf (vorher
        ''' gibt es keine Lage, an der man sie pruefen koennte), nicht die Bezugsaufnahme und kein
        ''' frueheres Ergebnis, nicht waehrend eines Laufs.</summary>
        Public ReadOnly Property CanNudgeSelectedShot As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso Not _selectedRow.IsResultSource AndAlso Not _selectedRow.IsReference AndAlso
                       HasResult AndAlso Not _isRunning
            End Get
        End Property

        ''' <summary>Die Verschiebung von Hand der gewaehlten Aufnahme nach rechts, in Punkten des vollen
        ''' Bildes.</summary>
        Public Property SelectedOffsetX As Double
            Get
                Return If(_selectedRow?.AlignmentOffsetX, 0.0)
            End Get
            Set(value As Double)
                SetSelectedOffset(value, SelectedOffsetY)
            End Set
        End Property

        ''' <summary>Die Verschiebung von Hand der gewaehlten Aufnahme nach unten, in Punkten des vollen
        ''' Bildes.</summary>
        Public Property SelectedOffsetY As Double
            Get
                Return If(_selectedRow?.AlignmentOffsetY, 0.0)
            End Get
            Set(value As Double)
                SetSelectedOffset(SelectedOffsetX, value)
            End Set
        End Property

        Public ReadOnly Property HasSelectedOffset As Boolean
            Get
                Return _selectedRow IsNot Nothing AndAlso _selectedRow.HasAlignmentOffset
            End Get
        End Property

        Public ReadOnly Property ResetAlignmentOffsetCommand As ICommand

        ''' <summary>Groesste Verschiebung von Hand je Richtung (Punkte): weiter weg ist es keine
        ''' Feinarbeit mehr, sondern eine gescheiterte Ausrichtung.</summary>
        Public Const MaxAlignmentOffset As Double = 50.0

        ''' <summary>Verschiebt die gewaehlte Aufnahme um (<paramref name="dx"/>, <paramref name="dy"/>)
        ''' Punkte; Pfeiltasten 1, mit SHIFT 0,1.</summary>
        Public Sub NudgeSelectedShot(dx As Double, dy As Double)
            If Not CanNudgeSelectedShot Then Return
            SetSelectedOffset(_selectedRow.AlignmentOffsetX + dx, _selectedRow.AlignmentOffsetY + dy)
        End Sub

        ''' <summary>Setzt die gewaehlte Aufnahme zurueck auf die gefundene Ausrichtung.</summary>
        Public Sub ResetSelectedOffset()
            SetSelectedOffset(0.0, 0.0)
        End Sub

        ''' <summary>Setzt die Verschiebung von Hand der gewaehlten Aufnahme, auf Hundertstel gerundet
        ''' (sonst sammeln Schritte von 0,1 Rundungsreste) und auf
        ''' <see cref="MaxAlignmentOffset"/> begrenzt. Links zeigt die Aufnahme die neue Lage sofort; das
        ''' Ergebnis ist danach veraltet, eine Vorschau rechnet von selbst neu.</summary>
        Private Sub SetSelectedOffset(x As Double, y As Double)
            Dim row = _selectedRow
            If row Is Nothing OrElse Not CanNudgeSelectedShot Then Return
            Dim clampX = Math.Round(Math.Max(-MaxAlignmentOffset, Math.Min(MaxAlignmentOffset, If(Double.IsFinite(x), x, 0.0))), 2)
            Dim clampY = Math.Round(Math.Max(-MaxAlignmentOffset, Math.Min(MaxAlignmentOffset, If(Double.IsFinite(y), y, 0.0))), 2)
            If clampX = row.AlignmentOffsetX AndAlso clampY = row.AlignmentOffsetY Then Return
            row.AlignmentOffset = New MergeAlignmentOffset(clampX, clampY)
            RaiseNudgeChanged()
            MarkResultOutdated(fullOnly:=True)
            Dim ignored = LoadShotPreviewAsync(row)
            SchedulePreviewRefresh()
        End Sub

        Private Sub RaiseNudgeChanged()
            Me.RaisePropertyChanged(NameOf(CanNudgeSelectedShot))
            Me.RaisePropertyChanged(NameOf(HasAdvancedSettings))
            Me.RaisePropertyChanged(NameOf(SelectedOffsetX))
            Me.RaisePropertyChanged(NameOf(SelectedOffsetY))
            Me.RaisePropertyChanged(NameOf(HasSelectedOffset))
        End Sub

        ''' <summary>Der Unterschied einer Aufnahme zur Bezugsaufnahme, je Kanal der Betrag mal
        ''' <see cref="DifferenceGain"/>; durchsichtig, wo die Aufnahme nicht ganz deckt (ausserhalb und am
        ''' Rand nach dem Umrechnen). Beide Bilder gleich gross, sonst Nothing.</summary>
        Friend Shared Function BuildDifferenceLayer(shot As SkiaSharp.SKBitmap, reference As SkiaSharp.SKBitmap) As SkiaSharp.SKBitmap
            If shot Is Nothing OrElse reference Is Nothing OrElse shot.Width <> reference.Width OrElse shot.Height <> reference.Height Then Return Nothing
            Dim a = shot.Pixels
            Dim b = reference.Pixels
            Dim output(a.Length - 1) As SkiaSharp.SKColor
            For i = 0 To a.Length - 1
                Dim c = a(i)
                If c.Alpha < 255 Then
                    output(i) = SkiaSharp.SKColors.Transparent
                    Continue For
                End If
                Dim r = b(i)
                output(i) = New SkiaSharp.SKColor(DifferenceByte(c.Red, r.Red), DifferenceByte(c.Green, r.Green), DifferenceByte(c.Blue, r.Blue))
            Next
            Dim layer As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(shot.Width, shot.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            layer.Pixels = output
            Return layer
        End Function

        ''' <summary>Verstaerkung der Differenz: kleine Versaetze an weichen Kanten sollen sichtbar werden.</summary>
        Friend Const DifferenceGain As Integer = 4

        Private Shared Function DifferenceByte(a As Byte, b As Byte) As Byte
            Return CByte(Math.Min(255, Math.Abs(CInt(a) - CInt(b)) * DifferenceGain))
        End Function

        ' ── Aufnahme und Farbe unter dem Zeiger ───────────────────────────────

        ''' <summary>Die Nummerierung der Karte: die Quellen in der Reihenfolge des letzten Laufs.</summary>
        Private _mapPaths As New List(Of String)()

        ''' <summary>Gibt es eine Karte, an der sich die Aufnahme unter dem Zeiger ablesen laesst?</summary>
        Public ReadOnly Property HasOriginMap As Boolean
            Get
                Return CurrentOriginMap() IsNot Nothing
            End Get
        End Property

        ''' <summary>Traegt die Karte aus einem frueheren Ergebnis gemalte Flaechen? Dann zeigt das Panel
        ''' ihre Farbe als Legende.</summary>
        Public ReadOnly Property HasPaintedOrigin As Boolean
            Get
                Return If(CurrentOriginMap()?.HasPainted, False)
            End Get
        End Property

        ''' <summary>Die Farbe der gemalten Flaechen fuer die Legende.</summary>
        Public ReadOnly Property PaintedOriginBrush As Avalonia.Media.IBrush
            Get
                Return New Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(ResultSourceColor.Red, ResultSourceColor.Green, ResultSourceColor.Blue))
            End Get
        End Property

        Private Function CurrentOriginMap() As MergeOriginMap
            Return If(IsFocusStack, _lastStack?.Result?.OriginMap, _lastHdr?.Result?.OriginMap)
        End Function

        ''' <summary>Die Zeile der Aufnahme, die an der Bildstelle (<paramref name="imageX"/>,
        ''' <paramref name="imageY"/>, Anteile 0 bis 1 des Ergebnisses) am meisten traegt; Nothing ausserhalb
        ''' oder ohne Karte.</summary>
        Public Function ShotAt(imageX As Double, imageY As Double) As MergeShotRow
            Dim map = CurrentOriginMap()
            If map Is Nothing OrElse Not Double.IsFinite(imageX) OrElse Not Double.IsFinite(imageY) Then Return Nothing
            If imageX < 0 OrElse imageX >= 1 OrElse imageY < 0 OrElse imageY >= 1 Then Return Nothing
            Dim cx = Math.Min(map.Width - 1, CInt(Math.Floor(imageX * map.SourceWidth / map.CellSize)))
            Dim cy = Math.Min(map.Height - 1, CInt(Math.Floor(imageY * map.SourceHeight / map.CellSize)))
            ' Dieselbe Karte, die zu sehen ist.
            Dim origin = If(IsFocusStack, map.Calmed().Origin, map.Origin)(cy * map.Width + cx)
            If origin = MergeOriginMap.NoSource OrElse origin >= _mapPaths.Count Then Return Nothing
            Dim path = _mapPaths(origin)
            Return Rows.FirstOrDefault(Function(r) String.Equals(r.Source.Path, path, StringComparison.Ordinal))
        End Function

        Private _hoverShotText As String = ""

        ''' <summary>Welche Aufnahme an der Stelle unter dem Zeiger am meisten traegt, als "Aufnahme N:
        ''' Name" ueber der Buehne; leer ohne Ergebnis, ohne Karte oder ausserhalb des Bildes.</summary>
        Public Property HoverShotText As String
            Get
                Return _hoverShotText
            End Get
            Private Set(value As String)
                Me.RaiseAndSetIfChanged(_hoverShotText, If(value, ""))
            End Set
        End Property

        ''' <summary>Vom Zeiger gerufen (Anteile 0 bis 1 des Ergebnisses); NaN loescht die Anzeige.</summary>
        Public Sub UpdateHoverShot(imageX As Double, imageY As Double)
            If HasResult AndAlso CurrentOriginMap()?.IsPaintedAt(imageX, imageY) Then
                HoverShotText = LocalizationService.T("Aus einem früheren Ergebnis gemalt")
                Return
            End If
            Dim row = If(HasResult, ShotAt(imageX, imageY), Nothing)
            HoverShotText = If(row Is Nothing, "", String.Format(LocalizationService.T("Aufnahme {0}: {1}"), row.NumberText, row.FileName))
        End Sub

        ''' <summary>ALT und Klick: waehlt die Aufnahme unter der Bildstelle in der Liste. True, wenn eine
        ''' gewaehlt wurde.</summary>
        Public Function PickShotAt(imageX As Double, imageY As Double) As Boolean
            If _isRunning Then Return False
            Dim row = ShotAt(imageX, imageY)
            If row Is Nothing Then Return False
            SelectedRow = row
            Return True
        End Function

        ''' <summary>Die Farbe der Aufnahme Nummer <paramref name="index"/> von <paramref name="count"/>:
        ''' ein Farbkreis in der Reihenfolge der Liste, gleiche Saettigung und Helligkeit.</summary>
        Public Shared Function MarkColorFor(index As Integer, count As Integer) As SkiaSharp.SKColor
            Dim hue = If(count <= 0, 0.0, 360.0 * index / count)
            Return HslToColor(hue, 0.75, 0.55)
        End Function

        ''' <summary>Farbton in Grad, Saettigung und Helligkeit 0 bis 1, nach der ueblichen Formel.</summary>
        Private Shared Function HslToColor(hue As Double, saturation As Double, lightness As Double) As SkiaSharp.SKColor
            Dim c = (1.0 - Math.Abs(2.0 * lightness - 1.0)) * saturation
            Dim h = (hue Mod 360.0) / 60.0
            Dim x = c * (1.0 - Math.Abs(h Mod 2.0 - 1.0))
            Dim r, g, b As Double
            Select Case CInt(Math.Floor(h))
                Case 0 : r = c : g = x : b = 0
                Case 1 : r = x : g = c : b = 0
                Case 2 : r = 0 : g = c : b = x
                Case 3 : r = 0 : g = x : b = c
                Case 4 : r = x : g = 0 : b = c
                Case Else : r = c : g = 0 : b = x
            End Select
            Dim m = lightness - c / 2.0
            Return New SkiaSharp.SKColor(CByte(Math.Round((r + m) * 255)), CByte(Math.Round((g + m) * 255)), CByte(Math.Round((b + m) * 255)))
        End Function

        ''' <summary>Die Farben je Aufnahme in der Reihenfolge der Quellen (so nummeriert der Rechenkern
        ''' die Karte), gefunden ueber den Pfad der Zeile.</summary>
        Private Function MarkColorsByFrame(paths As IReadOnlyList(Of String)) As SkiaSharp.SKColor()
            Dim colors(paths.Count - 1) As SkiaSharp.SKColor
            For i = 0 To paths.Count - 1
                Dim path = paths(i)
                Dim row = Rows.FirstOrDefault(Function(r) String.Equals(r.Source.Path, path, StringComparison.Ordinal))
                colors(i) = If(row Is Nothing, MarkColorFor(i, paths.Count), row.MarkColor)
            Next
            Return colors
        End Function

        ''' <summary>Das Ergebnis und seine Ebenen: Karte in den Farben der Liste (ohne Aufnahme grau),
        ''' beim Fokusstapel das Fokus-Peaking des Ergebnisses, bei beiden Arten die bewegten Stellen in
        ''' Rot. Auf einem Hintergrundfaden.</summary>
        ''' <param name="source">Das Ergebnis aus <see cref="HdrMergeOutcome.DisplaySource"/>; ohne wird die
        ''' Datei gelesen.</param>
        Friend Shared Function RenderResultLayers(dngPath As String, startRecipe As ImageAdjustments, map As MergeOriginMap,
                                                  colors As SkiaSharp.SKColor(), focusStack As Boolean,
                                                  Optional source As SkiaSharp.SKBitmap = Nothing) As (Result As Bitmap, Origin As Bitmap, Second As Bitmap, Ghost As Bitmap)
            Dim adjustments = If(startRecipe?.Clone(), If(RawPreviewService.IsCameraRaw(dngPath), ImageAdjustments.ForUneditedRaw(dngPath), New ImageAdjustments()))
            Using rendered = If(source Is Nothing, ImageProcessor.RenderPreviewBitmap(dngPath, adjustments, ResultPreviewLongSide, preferReducedRawDecode:=True),
                                ImageProcessor.RenderPreviewFromSource(source, dngPath, adjustments))
                If rendered Is Nothing Then Return (Nothing, Nothing, Nothing, Nothing)
                Dim result = ImageProcessor.ToAvaloniaBitmap(rendered)
                Dim origin As Bitmap = Nothing
                Dim second As Bitmap = Nothing
                Dim ghost As Bitmap = Nothing
                If map IsNot Nothing Then
                    Using originSk = BuildOriginLayer(map, colors, focusStack)
                        origin = ImageProcessor.ToAvaloniaBitmap(originSk)
                    End Using
                    If map.HasGhosts Then
                        Using ghostSk = BuildGhostLayer(map)
                            ghost = ImageProcessor.ToAvaloniaBitmap(ghostSk)
                        End Using
                    End If
                End If
                If focusStack Then
                    Using peaking = FocusPeakingService.Build(rendered)
                        If peaking IsNot Nothing Then second = ImageProcessor.ToAvaloniaBitmap(peaking)
                    End Using
                End If
                Return (result, origin, second, ghost)
            End Using
        End Function

        ''' <summary>Gibt die Bilder von <see cref="RenderResultLayers"/> frei, wenn sie niemand mehr anzeigt.</summary>
        Private Shared Sub DisposeResultLayers(layers As (Result As Bitmap, Origin As Bitmap, Second As Bitmap, Ghost As Bitmap))
            layers.Result?.Dispose()
            layers.Origin?.Dispose()
            layers.Second?.Dispose()
            layers.Ghost?.Dispose()
        End Sub

        ''' <summary>Saettigung der uebrigen Aufnahmen auf der Karte, wenn eine andere als die Bezugsaufnahme
        ''' gewaehlt ist (Solo): sie bleiben als Lage erkennbar, die gewaehlte sticht heraus.</summary>
        Private Const SoloOtherSaturation As Single = 0.34F

        ''' <summary>Zeichnet die Karte neu: ist eine andere Aufnahme als die Bezugsaufnahme gewaehlt, behaelt
        ''' nur sie ihre volle Farbe, die uebrigen werden entsaettigt (Solo); sonst alle in ihrer Farbe.
        ''' Die Karte hat Zellgroesse, das Zeichnen kostet kaum etwas.</summary>
        Private Sub UpdateOriginSolo()
            Dim map = CurrentOriginMap()
            If map Is Nothing OrElse _mapPaths Is Nothing OrElse _mapPaths.Count = 0 OrElse _isRunning Then Return
            Dim colors = MarkColorsByFrame(_mapPaths)
            Dim row = _selectedRow
            Dim solo = If(row Is Nothing OrElse row.IsReference OrElse row.IsResultSource, -1,
                          _mapPaths.ToList().FindIndex(Function(p) String.Equals(p, row.Source.Path, StringComparison.Ordinal)))
            If solo >= 0 Then
                For i = 0 To colors.Length - 1
                    If i = solo Then Continue For
                    Dim c = colors(i)
                    Dim gray = 0.299F * c.Red + 0.587F * c.Green + 0.114F * c.Blue
                    colors(i) = New SkiaSharp.SKColor(CByte(Math.Round(gray + SoloOtherSaturation * (c.Red - gray))),
                                                      CByte(Math.Round(gray + SoloOtherSaturation * (c.Green - gray))),
                                                      CByte(Math.Round(gray + SoloOtherSaturation * (c.Blue - gray))), c.Alpha)
                Next
            End If
            Using layer = BuildOriginLayer(map, colors, IsFocusStack)
                OriginOverlayBitmap = ImageProcessor.ToAvaloniaBitmap(layer)
            End Using
        End Sub

        ''' <summary>Die Farbe der Karte, wo keine Aufnahme traegt oder ihre Quelle fehlt.</summary>
        Private Shared ReadOnly NoSourceColor As New SkiaSharp.SKColor(128, 128, 128, 255)

        ''' <summary>Die Karte als Bild in Zellgroesse; die Deckkraft setzt die Ansicht. Beim Fokusstapel die
        ''' beruhigte Karte (<see cref="MergeOriginMap.Calmed"/>): ohne Farbe, wo keine Aufnahme klar die schaerfste
        ''' ist. Aus einem frueheren Ergebnis gemalte Flaechen tragen dessen Farbe in der Liste (Fahrplan
        ''' Punkt 12, Teil C).</summary>
        Friend Shared Function BuildOriginLayer(map As MergeOriginMap, colors As SkiaSharp.SKColor(), focusStack As Boolean) As SkiaSharp.SKBitmap
            Dim bitmap As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(map.Width, map.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            Dim pixels(map.Width * map.Height - 1) As SkiaSharp.SKColor
            Dim calm = If(focusStack, map.Calmed(), (Origin:=map.Origin, Strength:=CType(Nothing, Single())))
            For i = 0 To pixels.Length - 1
                If map.Painted(i) <> 0 Then
                    pixels(i) = ResultSourceColor
                    Continue For
                End If
                Dim o = calm.Origin(i)
                Dim color = If(o < colors.Length, colors(o), NoSourceColor)
                pixels(i) = If(calm.Strength Is Nothing, color, color.WithAlpha(CByte(Math.Round(color.Alpha * calm.Strength(i)))))
            Next
            bitmap.Pixels = pixels
            Return bitmap
        End Function

        ''' <summary>Die bewegten Stellen in Rot, sonst durchsichtig.</summary>
        Friend Shared Function BuildGhostLayer(map As MergeOriginMap) As SkiaSharp.SKBitmap
            Dim bitmap As New SkiaSharp.SKBitmap(New SkiaSharp.SKImageInfo(map.Width, map.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            Dim pixels(map.Width * map.Height - 1) As SkiaSharp.SKColor
            For i = 0 To pixels.Length - 1
                pixels(i) = If(map.Ghost(i) <> 0, FocusPeakingService.MarkColor, SkiaSharp.SKColors.Transparent)
            Next
            bitmap.Pixels = pixels
            Return bitmap
        End Function

        ''' <summary>Verwirft das gerechnete Ergebnis samt Zwischenordner.</summary>
        Private Sub DiscardResult()
            OriginOverlayBitmap = Nothing
            SecondOverlayBitmap = Nothing
            GhostOverlayBitmap = Nothing
            _mapPaths = New List(Of String)()
            UpdateAnalysis()
            Me.RaisePropertyChanged(NameOf(HasOriginMap))
            Me.RaisePropertyChanged(NameOf(HasPaintedOrigin))
            ResultBitmap = Nothing
            ResultPixelWidth = 0
            ResultPixelHeight = 0
            ResultNoteText = ""
            _workResultPath = ""
            HasUnsavedResult = False
            IsPreviewResult = False
            _lastHdr = Nothing
            _lastStack = Nothing
            RaiseDifferenceState()
            _cropRect = Nothing
            RaiseCropChanged()
            For Each row In Rows
                row.AlignmentText = ""
                row.TrendText = ""
            Next
            _currentCheckpoint = Nothing
            For Each checkpoint In Checkpoints
                checkpoint.IsCurrent = False
            Next
        End Sub

        ''' <summary>Verwirft alles der Sitzung: das gezeigte Ergebnis, alle Zwischenstaende samt ihren
        ''' Dateien und den Zwischenordner (beim Laden neuer Aufnahmen und beim Verlassen). Was noch
        ''' laeuft (Lauf, geplante Vorschau, Laden), gilt danach nicht mehr und aendert nichts.</summary>
        Private Sub DiscardAll()
            Interlocked.Increment(_loadGeneration)
            CancelRun()
            CancelScheduledPreview()
            _previewWanted = False
            _strokeIndex = -1
            _strokeRow = Nothing
            _shapeStart = Nothing
            _shapeRow = Nothing
            Me.RaisePropertyChanged(NameOf(LassoPath))
            _gradientHandle = MaskGradientHandles.NoHandle
            _linearGradientDrag = Nothing
            _gradientRow = Nothing
            _masksEditedSinceCheckpoint = False
            _sliderUndoKey = ""
            DiscardResult()
            Checkpoints.Clear()
            Me.RaisePropertyChanged(NameOf(HasCheckpoints))
            RaisePanelTabChanged()
            DeleteWorkFolder()
        End Sub

        Friend Shared Sub DeleteFolderQuietly(folder As String)
            Try
                If Not String.IsNullOrEmpty(folder) AndAlso Directory.Exists(folder) Then Directory.Delete(folder, recursive:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.RunFolder", ex)
            End Try
        End Sub

        ''' <summary>Der Anfang des Namens jedes Zwischenordners im Temp-Ordner.</summary>
        Friend Const WorkFolderPrefix As String = "ferrumpix-merge-"

        ''' <summary>Wenn das Fenster zu ist: einen Lauf abbrechen und den Zwischenordner loeschen. Die
        ''' Rueckfrage stellt vorher das Fenster (MainWindow, ueber <see cref="ConfirmLeaveAsync"/>); hier
        ''' bleibt nur etwas uebrig, wenn das System die Anwendung ohne Rueckfrage beendet.</summary>
        Public Sub ReleaseWorkFolder()
            CancelRun()
            Checkpoints.Clear()
            DeleteWorkFolder()
        End Sub

        ''' <summary>Zwischenordner frueherer Sitzungen, die abstuerzten, bevor sie aufraeumen konnten:
        ''' alles mit <see cref="WorkFolderPrefix"/>, das aelter ist als <paramref name="minimumAge"/>.
        ''' Juengere bleiben, weil sie zu einer zweiten laufenden Anwendung gehoeren koennen.</summary>
        Public Shared Function DeleteStaleWorkFolders(minimumAge As TimeSpan) As Integer
            Dim removed = 0
            Try
                For Each folder In Directory.EnumerateDirectories(Path.GetTempPath(), WorkFolderPrefix & "*")
                    Try
                        If DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) < minimumAge Then Continue For
                        Directory.Delete(folder, recursive:=True)
                        removed += 1
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Merge.StaleWorkFolder", ex)
                    End Try
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.StaleWorkFolders", ex)
            End Try
            Return removed
        End Function

        Private Sub DeleteWorkFolder()
            Dim folder = _workFolder
            _workFolder = ""
            If String.IsNullOrEmpty(folder) Then Return
            Try
                If Directory.Exists(folder) Then Directory.Delete(folder, recursive:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.WorkFolder", ex)
            End Try
        End Sub

        ' ── Speichern ─────────────────────────────────────────────────────────

        Private Async Sub StartSave()
            Try
                Await SaveAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.Save", ex)
                StatusText = LocalizationService.T("Das Ergebnis konnte nicht gespeichert werden.")
            End Try
        End Sub

        ''' <summary>Legt das gerechnete Ergebnis atomar neben die erste Aufnahme (Name erst jetzt
        ''' gewaehlt, ein belegter wird nummeriert), uebernimmt Stichwoerter, Personen und Rezept der
        ''' Quellen und laesst die Galerie den Ordner neu lesen. Gibt den Pfad zurueck, leer bei Fehler.
        ''' Gespeichert ist danach der Zwischenstand, der beim Druecken rechts stand.</summary>
        Public Function SaveAsync() As Task(Of String)
            If Not CanSave Then Return Task.FromResult("")
            _saveTask = SaveCurrentAsync()
            Return _saveTask
        End Function

        Private Async Function SaveCurrentAsync() As Task(Of String)
            Dim generation = _loadGeneration
            If CancelScheduledPreview() Then _previewWanted = True
            IsSaving = True
            Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Wird gespeichert…"))
            Try
                Return Await SaveCheckpointAsync(_currentCheckpoint)
            Finally
                awake.Dispose()
                IsSaving = False
                If _previewWanted AndAlso generation = _loadGeneration Then SchedulePreviewRefresh()
            End Try
        End Function

        Private Async Function SaveCheckpointAsync(checkpoint As MergeCheckpoint) As Task(Of String)
            Dim source = _workResultPath
            Dim focusStack = IsFocusStack
            Dim target = HdrMergeService.TargetPathFor(_firstSource, FileSuffix, ResultExtension)
            Dim paths = _paths.ToList()
            Dim lastStack = _lastStack
            Dim lastHdr = _lastHdr
            Dim start = If(focusStack, lastStack?.StartRecipe, lastHdr?.StartRecipe)
            Dim width = _resultPixelWidth
            Dim height = _resultPixelHeight
            Dim crop = CropPixelRect()
            ' Der Arbeitsstand (Stufe V5) kommt im selben atomaren Schreiben in die Datei.
            Dim session = BuildSession(checkpoint, target)
            Dim withSession = False
            Dim written = Await Task.Run(Function()
                                             Dim patch = If(session Is Nothing, Nothing, MergeSessionFile.PreparePatch(source, session))
                                             withSession = patch IsNot Nothing
                                             If Not CopyResult(source, target, patch) Then Return False
                                             ' Der Zuschnitt geht nur ins Rezept; die Datei behaelt die volle Flaeche.
                                             If crop.HasValue Then start = StartRecipeWithCrop(start, target, crop.Value, width, height)
                                             HdrMergeService.AdoptSourceData(target, paths, start, width, height)
                                             Return True
                                         End Function)
            If Not written Then
                StatusText = LocalizationService.T("Das Ergebnis konnte nicht gespeichert werden.")
                Return ""
            End If
            SavedPath = target
            If checkpoint IsNot Nothing Then checkpoint.SavedPath = target
            If checkpoint Is _currentCheckpoint Then HasUnsavedResult = False
            Dim message As String
            If focusStack Then
                Dim outcome = If(lastStack, New FocusStackOutcome())
                outcome.TargetPath = target
                message = FocusStackResultText(outcome)
            Else
                Dim outcome = If(lastHdr, New HdrMergeOutcome())
                outcome.TargetPath = target
                message = HdrResultText(outcome)
            End If
            If Not withSession Then
                message &= Environment.NewLine & LocalizationService.T("Der Arbeitsstand konnte nicht in der Datei vermerkt werden; sie lässt sich nicht wieder im Zusammenfügen öffnen.")
            End If
            StatusText = message
            Me.RaisePropertyChanged(NameOf(TargetText))
            _mainVm?.Gallery?.SyncFolderAfterMerge(target, message)
            Return target
        End Function

        Private Async Sub StartOpenInEditor()
            Try
                Await OpenInEditorAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.OpenInEditor", ex)
                StatusText = LocalizationService.T("Aktion fehlgeschlagen")
            End Try
        End Sub

        ''' <summary>Wechselt mit dem Ergebnis in den Editor: legt es ab, falls das noch aussteht, und
        ''' verlaesst die Arbeitsflaeche. Geht dabei noch etwas anderes verloren (ein weiteres
        ''' ungespeichertes Ergebnis, neue Masken), fragt sie wie beim Zurueckgehen; die Datei bleibt dann
        ''' trotzdem gespeichert. Gibt den Pfad zurueck, leer, wenn es hier bleibt.</summary>
        Public Async Function OpenInEditorAsync() As Task(Of String)
            If Not CanOpenInEditor OrElse _isOpeningInEditor Then Return ""
            _isOpeningInEditor = True
            Try
                Dim path = If(CanSave, Await SaveAsync(), CurrentSavedPath())
                If String.IsNullOrEmpty(path) Then Return ""
                Dim firstSource = _firstSource
                ' Verlassen gibt die Bilder der Arbeitsflaeche frei, bevor der Editor die Datei entwickelt.
                If Not Await ConfirmLeaveAsync() Then Return ""
                If _mainVm IsNot Nothing Then Await _mainVm.OpenMergeResultInEditorAsync(path, firstSource)
                Return path
            Finally
                _isOpeningInEditor = False
            End Try
        End Function

        ''' <summary>Der Wechsel in den Editor ist unterwegs; Zurueck wartet so lange, sonst fuehrte seine
        ''' Antwort nachtraeglich aus dem Editor wieder heraus.</summary>
        Private _isOpeningInEditor As Boolean

        Private Async Sub StartExportLayers(name As String)
            Try
                Await ExportLayersAsync(If(String.Equals(name, "Tiff", StringComparison.OrdinalIgnoreCase), MergeLayerFormat.Tiff, MergeLayerFormat.Psd))
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.ExportLayers", ex)
                StatusText = LocalizationService.T("Die Ebenen konnten nicht ausgegeben werden.")
            End Try
        End Sub

        ''' <summary>Gibt die eingeschlossenen Aufnahmen so gelegt wie im letzten vollen Lauf als Ebenen aus
        ''' (<see cref="MergeLayerExport"/>), mit dem Zuschnitt, neben die erste Aufnahme mit dem Zusatz
        ''' "-layers" (Name erst, wenn die Ausgabe an der Reihe ist). Laeuft als Auftrag der Arbeitsflaeche
        ''' wie das Zusammenfuegen: in der Warteschlange, mit Anzeige und Abbrechen; RAW gehen einzeln
        ''' durch die Schleuse. Knapper Speicher steht waehrenddessen als Hinweis da
        ''' (<see cref="LayerExportMemoryHint"/>). Gibt den Pfad zurueck, leer bei Fehler oder Abbruch.</summary>
        Public Async Function ExportLayersAsync(format As MergeLayerFormat) As Task(Of String)
            If Not CanExportLayers Then Return ""
            Dim images = IsImageSeries
            Dim hdr = IsHdr
            Dim shots As New List(Of MergeLayerShot)()
            For Each row In Rows
                If Not row.IsIncluded OrElse row.IsResultSource Then Continue For
                Dim path = row.Source.Path
                ' Nach dem Lauf erst dazugenommen: fuer sie gibt es keine Lage, die Ebene laege versetzt.
                If Not IsPartOfLastRun(path) Then Continue For
                shots.Add(New MergeLayerShot With {
                    .Path = path, .Transform = AlignmentFor(path), .Field = AlignmentFieldFor(path),
                    .ExposureOffset = If(hdr AndAlso Not images, row.PreviewExposureOffset, 0.0),
                    .Mask = row.MaskForRun()})
            Next
            If shots.Count = 0 Then Return ""
            Dim firstSource = _firstSource
            Dim suffix = FileSuffix & "-layers"
            Dim target = ""
            Dim source = _workResultPath
            Dim start = If(IsFocusStack, _lastStack?.StartRecipe, _lastHdr?.StartRecipe)
            Dim width = _resultPixelWidth, height = _resultPixelHeight
            Dim crop = CropPixelRect()
            Dim withResult = _exportResultLayer
            Dim resultName = IO.Path.GetFileNameWithoutExtension(HdrMergeService.TargetPathFor(_firstSource, FileSuffix, ResultExtension))
            Dim generation = _loadGeneration
            If CancelScheduledPreview() Then _previewWanted = True
            StatusText = ""
            Dim written As Boolean
            Dim cancelled As Boolean
            Dim shortage As Boolean
            Using cancel As New CancellationTokenSource()
                _cancel = cancel
                IsExportingLayers = True
                IsRunning = True
                ProgressPercent = 0
                ProgressText = LocalizationService.T("Ebenen werden ausgegeben")
                Dim entered = False
                Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Ebenen werden ausgegeben"))
                Try
                    Await _mergeQueue.WaitAsync(cancel.Token)
                    entered = True
                    ' Erst hier: vorher belegt ein Lauf davor in der Schlange noch seinen Speicher.
                    If generation = _loadGeneration Then StatusText = LayerExportMemoryHint(width, height)
                    target = HdrMergeService.TargetPathFor(firstSource, suffix, If(format = MergeLayerFormat.Tiff, ".tif", ".psd"))
                    written = Await Task.Run(Function() MergeLayerExport.Export(target, format, shots, source, start, images, width, height,
                                                                                crop, withResult, resultName, cancel.Token))
                Catch ex As OperationCanceledException
                Catch ex As Exception When PanoramaMemory.IsShortageOrNoBitmap(ex)
                    ' Das Ziel entsteht erst am Ende in einem Zug, die Zwischendateien raeumt die Ausgabe selbst weg.
                    DiagnosticLogService.LogException("Merge.ExportLayers", ex)
                    shortage = True
                Finally
                    awake.Dispose()
                    cancelled = cancel.IsCancellationRequested AndAlso Not written
                    If entered Then _mergeQueue.Release()
                    _cancel = Nothing
                    ProgressText = ""
                    IsRunning = False
                    IsExportingLayers = False
                    If _previewWanted AndAlso generation = _loadGeneration Then SchedulePreviewRefresh()
                End Try
            End Using
            If generation <> _loadGeneration Then
                If written Then _mainVm?.Gallery?.SyncFolderAfterMerge(target,
                                                                      String.Format(LocalizationService.T("Ebenen ausgegeben: {0}"), IO.Path.GetFileName(target)))
                Return If(written, target, "")
            End If
            If cancelled Then
                StatusText = LocalizationService.T("Abgebrochen.")
                Return ""
            End If
            If Not written Then
                StatusText = WithSentence(LocalizationService.T("Die Ebenen konnten nicht ausgegeben werden."), If(shortage, SeriesShortageText(), ""))
                Return ""
            End If
            StatusText = String.Format(LocalizationService.T("Ebenen ausgegeben: {0}"), IO.Path.GetFileName(target))
            _mainVm?.Gallery?.SyncFolderAfterMerge(target, StatusText)
            Return target
        End Function

        ''' <summary>Kopiert die gerechnete Datei atomar ans Ziel, mit dem vorbereiteten Arbeitsstand
        ''' (<see cref="MergeSessionFile.PreparePatch"/>, Nothing: reine Kopie); ein Fehler hinterlaesst
        ''' dort nichts.</summary>
        Friend Shared Function CopyResult(source As String, target As String,
                                          Optional patch As MergeSessionFile.SessionPatch = Nothing) As Boolean
            If String.IsNullOrEmpty(source) OrElse Not File.Exists(source) Then Return False
            Return ImageProcessor.WriteFileAtomic(target,
                Sub(stream) MergeSessionFile.CopyWithSession(source, stream, patch))
        End Function

        ' ── Verlassen ─────────────────────────────────────────────────────────

        Private Async Sub RequestBack()
            If _isOpeningInEditor Then Return
            Try
                If Await ConfirmLeaveAsync() Then _mainVm?.CloseMerge()
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.Back", ex)
            End Try
        End Sub

        ''' <summary>Holt einen Zwischenstand zurueck und fragt vorher, wenn Masken bearbeitet sind, die in
        ''' keinem Zwischenstand stecken.</summary>
        Private Async Function RestoreCheckpointAskingAsync(checkpoint As MergeCheckpoint) As Task
            If checkpoint Is Nothing OrElse _isRunning OrElse _isSaving OrElse Not Checkpoints.Contains(checkpoint) Then Return
            ' Unter der offenen Frage darf keine geplante Vorschau zu rechnen beginnen.
            Dim scheduled = CancelScheduledPreview()
            If Await ConfirmDiscardMaskEditsAsync() Then
                RestoreCheckpoint(checkpoint)
            ElseIf scheduled Then
                SchedulePreviewRefresh()
            End If
        End Function

        ''' <summary>Fragt, ob Maskenaenderungen, die in keinem Zwischenstand stecken, verworfen werden duerfen.
        ''' True ohne solche Aenderungen.</summary>
        Private Async Function ConfirmDiscardMaskEditsAsync() As Task(Of Boolean)
            If Not _masksEditedSinceCheckpoint OrElse _mainVm Is Nothing Then Return True
            Return Await _mainVm.ShowConfirmAsync(Title,
                LocalizationService.T("Die Masken, die du seit dem letzten Lauf bearbeitet hast, stecken in keinem Ergebnis und gehen verloren. Verwerfen?"),
                "Verwerfen", "Abbrechen")
        End Function

        ''' <summary>Gibt es etwas, das beim Verlassen verloren ginge oder noch laeuft? Dann fragt
        ''' <see cref="ConfirmLeaveAsync"/>.</summary>
        Public ReadOnly Property NeedsLeaveConfirmation As Boolean
            Get
                Return _isRunning OrElse _isSaving OrElse _hasUnsavedResult OrElse HasUnsavedCheckpoint OrElse _masksEditedSinceCheckpoint
            End Get
        End Property

        ''' <summary>Fragt vor dem Verlassen (und dem Schliessen des Fensters) nach, wenn noch etwas
        ''' laeuft, irgendein volles Ergebnis der Liste nicht gespeichert ist oder Masken in keinem
        ''' Zwischenstand stecken; bricht einen Lauf dann ab und verwirft alles. Ein laufendes Speichern
        ''' wird abgewartet, nicht abgebrochen. True, wenn verlassen werden darf.</summary>
        Public Async Function ConfirmLeaveAsync() As Task(Of Boolean)
            Dim scheduled = CancelScheduledPreview()
            If Not Await AskLeaveAsync() Then
                If scheduled Then SchedulePreviewRefresh()
                Return False
            End If
            DiscardAll()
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
            Dim abandonsRun = _isRunning AndAlso Not _isExportingLayers
            If _isRunning AndAlso
               Not Await _mainVm.ShowConfirmAsync(Title,
                                                  If(_isExportingLayers,
                                                     LocalizationService.T("Die Ebenen werden noch ausgegeben. Abbrechen und die Ansicht verlassen?"),
                                                     LocalizationService.T("Das Zusammenfügen läuft noch. Abbrechen und die Ansicht verlassen?")),
                                                  "Abbrechen und verlassen", "Weiterrechnen") Then
                Return False
            End If
            If _hasUnsavedResult OrElse HasUnsavedCheckpoint Then
                ' Ist das gezeigte gespeichert, geht es um ein anderes der Liste; sonst wunderte die Frage.
                Return Await _mainVm.ShowDeleteConfirmAsync(Title,
                                                            If(_hasUnsavedResult,
                                                               LocalizationService.T("Das Ergebnis ist noch nicht gespeichert. Verwerfen?"),
                                                               LocalizationService.T("Unter den Zwischenständen ist noch ein volles Ergebnis nicht gespeichert. Verwerfen?")),
                                                            True, "Verwerfen", "Abbrechen")
            End If
            Return abandonsRun OrElse Await ConfirmDiscardMaskEditsAsync()
        End Function

        ' ── Texte, die auch die Pruefungen lesen ──────────────────────────────

        ''' <summary>Die Meldung nach dem Speichern eines HDR: der Name, und falls noetig, dass eine
        ''' Ausrichtung unsicher blieb oder die Aufnahmen am Rand nicht alle ueberdecken.</summary>
        Friend Shared Function HdrResultText(outcome As HdrMergeOutcome) As String
            Dim text = WithSentence(String.Format(LocalizationService.T("HDR gespeichert: {0}"), Path.GetFileName(outcome.TargetPath)),
                                    UnreadableReferenceNote(outcome.UnreadableReference))
            Dim result = outcome.Result
            If result Is Nothing Then Return text
            Return WithSentence(text, HdrResultNotes(result))
        End Function

        ''' <summary>Die Meldung nach dem Speichern eines Fokusstapels, mit denselben Hinweisen wie bei HDR.</summary>
        Friend Shared Function FocusStackResultText(outcome As FocusStackOutcome) As String
            Dim text = WithSentence(String.Format(LocalizationService.T("Fokusstapel gespeichert: {0}"), Path.GetFileName(outcome.TargetPath)),
                                    UnreadableReferenceNote(outcome.UnreadableReference))
            Dim result = outcome.Result
            If result Is Nothing Then Return text
            Return WithSentence(text, ResultNotes(result.FailedAlignments, result.CommonAreaFraction))
        End Function

        ''' <summary>Wer den Stapel gerechnet hat: sonst sieht niemand, dass die eingeschaltete Karte nicht zum Zug kam
        ''' und der Lauf deshalb ein Vielfaches dauerte.</summary>
        Friend Shared Function DeviceNote(device As FocusStackDevice) As String
            Select Case device
                Case FocusStackDevice.Card
                    Return LocalizationService.T("Auf der Grafikkarte gerechnet.")
                Case FocusStackDevice.ProcessorOptions
                    Return LocalizationService.T("Auf dem Prozessor gerechnet, weil die Grafikkarte nur den Fokusstapel ohne Geister entfernen, Masken und andere Verfahren rechnet.")
                Case FocusStackDevice.ProcessorDenoising
                    Return LocalizationService.T("Auf dem Prozessor gerechnet, weil der freie Speicher der Grafikkarte nicht für Entrauschen und Mischen zugleich reichte.")
                Case FocusStackDevice.ProcessorNoCardMemory
                    Return String.Format(LocalizationService.T("Auf dem Prozessor gerechnet: {0} hat keinen eigenen Speicher, oder er ist nicht bekannt. Eine andere Grafikkarte lässt sich in den Einstellungen unter Leistung wählen."), VulkanMemoryService.CardNameOf(GpuImageService.Renderer))
                Case FocusStackDevice.ProcessorCardFull
                    Return LocalizationService.T("Auf dem Prozessor gerechnet, weil auf der Grafikkarte zu wenig Speicher frei war.")
                Case FocusStackDevice.ProcessorCardUnusable
                    Return LocalizationService.T("Auf dem Prozessor gerechnet, weil die Grafikkarte dafür nicht nutzbar war.")
                Case Else
                    Return ""
            End Select
        End Function

        ''' <summary>Haengt einen Satz an; endet der Text ohne Satzzeichen, kommt ein Punkt dazwischen.</summary>
        Friend Shared Function WithSentence(text As String, sentence As String) As String
            If String.IsNullOrEmpty(sentence) Then Return text
            Dim trimmed = If(text, "").TrimEnd()
            If trimmed.Length = 0 Then Return sentence
            If Not ".!?。".Contains(trimmed(trimmed.Length - 1)) Then trimmed &= "."
            Return trimmed & " " & sentence
        End Function

        ''' <summary>Der Satz, wenn sich die Bearbeitung der Bezugsaufnahme nicht lesen liess und das Ergebnis
        ''' ohne sie beginnt; leer ohne. Auch fuer das Panorama.</summary>
        Friend Shared Function UnreadableReferenceNote(referencePath As String) As String
            If String.IsNullOrEmpty(referencePath) Then Return ""
            Return String.Format(LocalizationService.T("Die Bearbeitung der Bezugsaufnahme ließ sich nicht lesen und fehlt im Ergebnis: {0}."),
                                 Path.GetFileName(referencePath))
        End Function

        ''' <summary>Die Saetze fuer fruehere Ergebnisse, die als Pinselquelle nicht lesbar waren (Fehler, zuerst)
        ''' oder nicht passten; leer ohne.</summary>
        Friend Shared Function SkippedSourcesNote(skipped As IReadOnlyCollection(Of String),
                                                  Optional unreadable As IReadOnlyCollection(Of String) = Nothing) As String
            Dim parts As New List(Of String)()
            If unreadable IsNot Nothing AndAlso unreadable.Count > 0 Then
                parts.Add(String.Format(LocalizationService.T("Fehler: Die Pinselquelle ließ sich nicht lesen und fehlt im Ergebnis: {0}."),
                                        String.Join(", ", unreadable)))
            End If
            If skipped IsNot Nothing AndAlso skipped.Count > 0 Then
                parts.Add(String.Format(LocalizationService.T("Als Pinselquelle übergangen, weil es nicht zum neuen Ergebnis passt: {0}."),
                                        String.Join(", ", skipped)))
            End If
            Return String.Join(" ", parts)
        End Function

        ''' <summary>Die Zeile des Fortschritts je Abschnitt: "Aufnahme k von n lesen / ausrichten /
        ''' mischen", zuletzt "schreiben".</summary>
        Public Shared Function HdrProgressText(stage As HdrMergeStage, k As Integer, n As Integer) As String
            Select Case stage
                Case HdrMergeStage.Reading
                    Return String.Format(LocalizationService.T("HDR: Aufnahme {0} von {1} lesen"), k, n)
                Case HdrMergeStage.Aligning
                    Return String.Format(LocalizationService.T("HDR: Aufnahme {0} von {1} ausrichten"), k, n)
                Case HdrMergeStage.Merging
                    Return String.Format(LocalizationService.T("HDR: Aufnahme {0} von {1} mischen"), k, n)
                Case Else
                    Return LocalizationService.T("HDR: schreiben")
            End Select
        End Function

        Public Shared Function FocusStackProgressText(stage As HdrMergeStage, k As Integer, n As Integer) As String
            Select Case stage
                Case HdrMergeStage.Reading
                    Return String.Format(LocalizationService.T("Fokusstapel: Aufnahme {0} von {1} lesen"), k, n)
                Case HdrMergeStage.Aligning
                    Return String.Format(LocalizationService.T("Fokusstapel: Aufnahme {0} von {1} ausrichten"), k, n)
                Case HdrMergeStage.Merging
                    Return String.Format(LocalizationService.T("Fokusstapel: Aufnahme {0} von {1} mischen"), k, n)
                Case Else
                    Return LocalizationService.T("Fokusstapel: schreiben")
            End Select
        End Function

        ''' <summary>Nach einem Sprachwechsel die gerechneten Texte neu melden.</summary>
        Friend Sub RefreshLocalization()
            RaiseKindChanged()
            Me.RaisePropertyChanged(NameOf(ReferenceLabel))
            Me.RaisePropertyChanged(NameOf(ShotCaption))
            Me.RaisePropertyChanged(NameOf(StageCaption))
            Me.RaisePropertyChanged(NameOf(ResultCaption))
            Me.RaisePropertyChanged(NameOf(StageCaption))
        End Sub

    End Class

End Namespace
