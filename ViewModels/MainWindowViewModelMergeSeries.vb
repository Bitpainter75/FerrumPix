Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Eine Aufnahme in der Vorschau der Reihen. Der Haken "Neue Reihe" ist die Teilung selbst:
    ''' aus heisst mit der vorigen Reihe zusammenlegen, an heisst hier teilen.</summary>
    Public Class MergeSeriesRow
        Inherits ReactiveObject

        Private ReadOnly _changed As Action
        Private _startsSeries As Boolean
        Private _headerText As String = ""

        Public Sub New(shot As MergeSeriesShot, isFirst As Boolean, changed As Action)
            Me.Shot = shot
            Me.IsFirst = isFirst
            _changed = changed
            FileName = Path.GetFileName(shot.Path)
            Dim parts As New List(Of String)()
            If shot.Taken.HasValue Then parts.Add(shot.Taken.Value.ToString("yyyy-MM-dd HH:mm:ss.ff", CultureInfo.InvariantCulture))
            If shot.ExposureSeconds > 0 Then parts.Add(ExifService.FormatShutter(shot.ExposureSeconds))
            If shot.Aperture > 0 Then parts.Add("f/" & shot.Aperture.ToString("0.0", CultureInfo.InvariantCulture))
            If shot.Iso > 0 Then parts.Add("ISO " & shot.Iso.ToString("0", CultureInfo.InvariantCulture))
            DetailText = String.Join("   ", parts)
        End Sub

        Public ReadOnly Property Shot As MergeSeriesShot
        Public ReadOnly Property IsFirst As Boolean
        Public ReadOnly Property FileName As String
        Public ReadOnly Property DetailText As String

        Public ReadOnly Property CanToggle As Boolean
            Get
                Return Not IsFirst
            End Get
        End Property

        Public Property StartsSeries As Boolean
            Get
                Return _startsSeries OrElse IsFirst
            End Get
            Set(value As Boolean)
                If value = _startsSeries Then Return
                Me.RaiseAndSetIfChanged(_startsSeries, value)
                _changed?.Invoke()
            End Set
        End Property

        ''' <summary>Setzt den Merker ohne Rueckmeldung (beim Teilen nach einer Regel).</summary>
        Friend Sub SetStartsSeriesQuietly(value As Boolean)
            Me.RaiseAndSetIfChanged(_startsSeries, value, NameOf(StartsSeries))
        End Sub

        ''' <summary>"Reihe 2: 5 Aufnahmen" an der ersten Aufnahme einer Reihe, sonst leer.</summary>
        Public Property HeaderText As String
            Get
                Return _headerText
            End Get
            Set(value As String)
                Me.RaiseAndSetIfChanged(_headerText, If(value, ""))
                Me.RaisePropertyChanged(NameOf(HasHeader))
            End Set
        End Property

        Public ReadOnly Property HasHeader As Boolean
            Get
                Return _headerText.Length > 0
            End Get
        End Property
    End Class

    ''' <summary>Der Dialog "Mehrere Reihen zusammenfügen" der Galerie (Plan ZUSAMMENFUEGEN.md, Fahrplan
    ''' Punkt 10): Art (HDR oder Fokusstapel), Regel der Teilung und die Vorschau der gefundenen Reihen,
    ''' die sich vor dem Start Aufnahme fuer Aufnahme nachstellen laesst. Gerechnet wird danach in der
    ''' Galerie (GalleryViewModel.OpenMergeSeriesDialog) mit den Einstellungen der Arbeitsflaeche.</summary>
    Partial Public Class MainWindowViewModel

        Private _dialogMergeSeriesShots As New List(Of MergeSeriesShot)()
        Private _dialogMergeSeriesFocusStack As Boolean
        Private _dialogMergeSeriesMode As MergeSeriesSplitMode = MergeSeriesSplitMode.TimeGap
        Private _dialogMergeSeriesGap As Double = MergeSeriesSplitter.DefaultGapSeconds
        Private _dialogMergeSeriesCount As Integer = MergeSeriesSplitter.DefaultCount
        Private _dialogMergeSeriesSummary As String = ""

        Public ReadOnly Property DialogMergeSeriesRows As New ObservableCollection(Of MergeSeriesRow)()

        Public ReadOnly Property DialogShowsMergeSeries As Boolean
            Get
                Return _dialogKind = AppDialogKind.MergeSeries
            End Get
        End Property

        Public Property DialogMergeSeriesIsHdr As Boolean
            Get
                Return Not _dialogMergeSeriesFocusStack
            End Get
            Set(value As Boolean)
                If value Then SetMergeSeriesKind(focusStack:=False)
            End Set
        End Property

        Public Property DialogMergeSeriesIsFocusStack As Boolean
            Get
                Return _dialogMergeSeriesFocusStack
            End Get
            Set(value As Boolean)
                If value Then SetMergeSeriesKind(focusStack:=True)
            End Set
        End Property

        Public Property DialogMergeSeriesByTime As Boolean
            Get
                Return _dialogMergeSeriesMode = MergeSeriesSplitMode.TimeGap
            End Get
            Set(value As Boolean)
                If value Then SetMergeSeriesMode(MergeSeriesSplitMode.TimeGap)
            End Set
        End Property

        Public Property DialogMergeSeriesByCount As Boolean
            Get
                Return _dialogMergeSeriesMode = MergeSeriesSplitMode.Count
            End Get
            Set(value As Boolean)
                If value Then SetMergeSeriesMode(MergeSeriesSplitMode.Count)
            End Set
        End Property

        Public Property DialogMergeSeriesByExposure As Boolean
            Get
                Return _dialogMergeSeriesMode = MergeSeriesSplitMode.ExposurePattern
            End Get
            Set(value As Boolean)
                If value Then SetMergeSeriesMode(MergeSeriesSplitMode.ExposurePattern)
            End Set
        End Property

        ''' <summary>Das Belichtungsmuster gibt es nur bei HDR; ein Fokusstapel ist gleich belichtet.</summary>
        Public ReadOnly Property IsDialogMergeSeriesExposureAvailable As Boolean
            Get
                Return Not _dialogMergeSeriesFocusStack
            End Get
        End Property

        Public Property DialogMergeSeriesGapSeconds As Double
            Get
                Return _dialogMergeSeriesGap
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_dialogMergeSeriesGap, Math.Max(0.1, Math.Min(3600.0, value)))
                If _dialogMergeSeriesMode = MergeSeriesSplitMode.TimeGap Then ApplyMergeSeriesRule()
            End Set
        End Property

        Public Property DialogMergeSeriesCount As Integer
            Get
                Return _dialogMergeSeriesCount
            End Get
            Set(value As Integer)
                Me.RaiseAndSetIfChanged(_dialogMergeSeriesCount, Math.Max(2, Math.Min(999, value)))
                If _dialogMergeSeriesMode = MergeSeriesSplitMode.Count Then ApplyMergeSeriesRule()
            End Set
        End Property

        Public ReadOnly Property DialogMergeSeriesSummary As String
            Get
                Return _dialogMergeSeriesSummary
            End Get
        End Property

        ''' <summary>Die Reihen nach der Vorschau, nur die mit mindestens zwei Aufnahmen.</summary>
        Friend Function DialogMergeSeriesPlan() As List(Of IReadOnlyList(Of String))
            Dim groups = MergeSeriesSplitter.Group(DialogMergeSeriesRows.ToList(), DialogMergeSeriesRows.Select(Function(r) r.StartsSeries).ToList())
            Return groups.Where(Function(g) g.Count >= 2).
                Select(Function(g) CType(g.Select(Function(r) r.Shot.Path).ToList(), IReadOnlyList(Of String))).ToList()
        End Function

        ''' <summary>Oeffnet den Dialog mit den lokalen Aufnahmen. Zurueck kommen die Art und die Reihen,
        ''' Nothing bei Abbrechen.</summary>
        Friend Async Function ShowMergeSeriesDialogAsync(paths As IReadOnlyList(Of String)) As Task(Of (Kind As MergeKind, Series As List(Of IReadOnlyList(Of String)))?)
            Dim shots = Await Task.Run(Function() paths.Select(Function(p) MergeSeriesShot.Read(p)).ToList())
            _dialogMergeSeriesShots = MergeSeriesSplitter.InShootingOrder(shots)
            ' Ab Werk HDR, wenn mindestens vier RAWs verschieden belichtet sind; sonst Fokusstapel.
            Dim raws = _dialogMergeSeriesShots.Where(Function(s) RawPreviewService.IsCameraRaw(s.Path)).ToList()
            Dim exposures = raws.Select(Function(s) ExposureBracketService.ExposureValue(s.ExposureSeconds, s.Aperture, s.Iso, s.Aperture > 0, s.Iso > 0)).
                Where(Function(v) v.HasValue).Select(Function(v) Math.Round(v.Value / ExposureBracketService.SameExposure)).Distinct().Count()
            _dialogMergeSeriesFocusStack = Not (raws.Count >= 4 AndAlso exposures >= 2)
            _dialogMergeSeriesMode = MergeSeriesSplitMode.TimeGap
            _dialogMergeSeriesGap = MergeSeriesSplitter.DefaultGapSeconds
            _dialogMergeSeriesCount = MergeSeriesSplitter.DefaultCount
            RebuildMergeSeriesRows()
            RaiseMergeSeriesDialog()
            Dim answer = Await ShowDialogAsync(AppDialogKind.MergeSeries,
                                               "Mehrere Reihen zusammenfügen",
                                               "Die Auswahl wird in Reihen geteilt; jede Reihe ergibt ein eigenes Ergebnis neben ihren Aufnahmen. Mit dem Haken Neue Reihe lassen sich Reihen teilen und zusammenlegen. Es gelten die Einstellungen der Arbeitsfläche, Bezugsaufnahme ist die mittlere.",
                                               "", "Zusammenfügen", "Abbrechen")
            If answer Is Nothing Then Return Nothing
            Dim plan = DialogMergeSeriesPlan()
            If plan.Count = 0 Then Return Nothing
            Return (If(_dialogMergeSeriesFocusStack, MergeKind.FocusStack, MergeKind.Hdr), plan)
        End Function

        Private Sub SetMergeSeriesKind(focusStack As Boolean)
            If _dialogMergeSeriesFocusStack = focusStack Then Return
            _dialogMergeSeriesFocusStack = focusStack
            If focusStack AndAlso _dialogMergeSeriesMode = MergeSeriesSplitMode.ExposurePattern Then _dialogMergeSeriesMode = MergeSeriesSplitMode.TimeGap
            RebuildMergeSeriesRows()
            RaiseMergeSeriesDialog()
        End Sub

        Private Sub SetMergeSeriesMode(mode As MergeSeriesSplitMode)
            If _dialogMergeSeriesMode = mode Then Return
            _dialogMergeSeriesMode = mode
            ApplyMergeSeriesRule()
            RaiseMergeSeriesDialog()
        End Sub

        ''' <summary>Die Zeilen fuer die Art neu: HDR nimmt nur RAWs, der Fokusstapel auch fertige Bilder
        ''' (dieselbe Auswahl wie die Eintraege der Galerie).</summary>
        Private Sub RebuildMergeSeriesRows()
            DialogMergeSeriesRows.Clear()
            Dim shots = _dialogMergeSeriesShots.Where(Function(s) _dialogMergeSeriesFocusStack OrElse RawPreviewService.IsCameraRaw(s.Path)).ToList()
            For i = 0 To shots.Count - 1
                DialogMergeSeriesRows.Add(New MergeSeriesRow(shots(i), i = 0, AddressOf UpdateMergeSeriesHeaders))
            Next
            ApplyMergeSeriesRule()
        End Sub

        ''' <summary>Teilt nach der gewaehlten Regel; Nachgestelltes geht dabei verloren, wie erwartet.</summary>
        Private Sub ApplyMergeSeriesRule()
            Dim starts = MergeSeriesSplitter.SeriesStarts(DialogMergeSeriesRows.Select(Function(r) r.Shot).ToList(), _dialogMergeSeriesMode,
                                                          _dialogMergeSeriesGap, _dialogMergeSeriesCount)
            For i = 0 To DialogMergeSeriesRows.Count - 1
                DialogMergeSeriesRows(i).SetStartsSeriesQuietly(starts(i))
            Next
            UpdateMergeSeriesHeaders()
        End Sub

        ''' <summary>Kopfzeilen und Zusammenfassung nach jeder Aenderung der Teilung.</summary>
        Private Sub UpdateMergeSeriesHeaders()
            Dim rows = DialogMergeSeriesRows.ToList()
            Dim groups = MergeSeriesSplitter.Group(rows, rows.Select(Function(r) r.StartsSeries).ToList())
            Dim number = 0
            For Each group In groups
                number += 1
                For Each row In group
                    row.HeaderText = ""
                Next
                group(0).HeaderText = If(group.Count >= 2,
                    String.Format(LocalizationService.T("Reihe {0}: {1} Aufnahmen"), number, group.Count),
                    String.Format(LocalizationService.T("Reihe {0}: nur eine Aufnahme, wird übersprungen"), number))
            Next
            Dim usable = groups.Where(Function(g) g.Count >= 2).ToList()
            _dialogMergeSeriesSummary = String.Format(LocalizationService.T("{0} Reihen mit zusammen {1} Aufnahmen werden zusammengefügt."),
                                                      usable.Count, usable.Sum(Function(g) g.Count))
            Me.RaisePropertyChanged(NameOf(DialogMergeSeriesSummary))
            Me.RaisePropertyChanged(NameOf(IsDialogPrimaryEnabled))
        End Sub

        Private Sub RaiseMergeSeriesDialog()
            For Each name In {NameOf(DialogMergeSeriesIsHdr), NameOf(DialogMergeSeriesIsFocusStack), NameOf(DialogMergeSeriesByTime),
                              NameOf(DialogMergeSeriesByCount), NameOf(DialogMergeSeriesByExposure), NameOf(IsDialogMergeSeriesExposureAvailable),
                              NameOf(DialogMergeSeriesGapSeconds), NameOf(DialogMergeSeriesCount), NameOf(DialogMergeSeriesSummary)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

    End Class

End Namespace
