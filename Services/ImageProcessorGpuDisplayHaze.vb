Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ' DUNST IN DER KARTENANZEIGE.
    '
    ' Der Dunst wird am Bild nach der Kette, dem Filter "weich", der Klarheit und der Struktur
    ' geschaetzt: Flaechenmittel auf der Karte, dann Dunstlicht und Karte bzw. Durchlaessigkeit auf dem
    ' Prozessor. Der Renderfaden darf dafuer weder zuruecklesen noch so lange rechnen. Deshalb rechnet
    ' der Rahmenbau im Hintergrund den Anfang des Rahmens einmal im Kontext des Bilddiensts, mit
    ' denselben Shadern, liest nur die kleinen Mittel zurueck und schaetzt daraus. Der fertige Stand geht
    ' mit dem Rahmen an den Renderfaden, der nur noch zeichnet.
    '
    ' Der Stand bleibt am Ausgangsbild liegen, solange sich vor dem Dunst nichts aendert: ein Zug am
    ' Dunst selbst (in eine Richtung) oder an einem Regler dahinter schaetzt einmal. Ohne Grafikkarte
    ' fuer die Bildbearbeitung gibt es keinen Rahmen, der Zug laeuft dann ueber die Szene.
    Partial Public Class ImageProcessor

        Private Const DisplayHazeStage As String = "Dunst"

        ''' <summary>Was die Stufe Dunst eines Rahmens zum Zeichnen braucht.</summary>
        Friend NotInheritable Class DisplayHaze
            Public Property Draw As Func(Of GRContext, SKImage, SKSurface)
        End Class

        ''' <summary>Die Ablage des Vorlaufs im Kontext des Bilddiensts; nur auf dessen Faden angefasst.</summary>
        Private Shared ReadOnly _hazePreludeResidency As New DisplayResidency()

        ''' <summary>Das Ausgangsbild, das den Vorlauf zuletzt benutzt hat; nur auf dem Faden des Bilddiensts.</summary>
        Private Shared _hazePreludeOwner As DisplayBase

        ''' <summary>Gibt die Sicherung eines Rahmens zurueck, wenn der Auftrag an den Bilddienst endet
        ''' oder sicher nie mehr beginnt.</summary>
        Private NotInheritable Class FrameUse
            Implements IDisposable
            Private _frame As DisplayFrame

            Public Sub New(frame As DisplayFrame)
                _frame = frame
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                Dim frame = _frame
                _frame = Nothing
                frame?.EndUseWithBase()
            End Sub
        End Class

        ''' <summary>Die Staerke wie in der Szene, in einfacher Genauigkeit: dieselbe Schwelle, unter der
        ''' die Stufe nichts tut.</summary>
        Private Shared Function DisplayHazeAmount(adj As ImageAdjustments) As Single
            Return Clamp(adj.Haze / 100.0F, -1, 1)
        End Function

        ''' <summary>Darf der Vorlauf im Bilddienst rechnen? Wie die Szene erst nach bestandener
        ''' Selbstpruefung; steht sie aus, wird sie angestossen, und dieser Zug laeuft ueber die Szene.</summary>
        Friend Shared Function DisplayHazeReady() As Boolean
            If Not GpuImageService.Enabled OrElse Not GpuImageService.IsAvailable Then Return False
            EnsureGpuChecked()
            Return LastGpuCheck.State = GpuCheckState.Works
        End Function

        ''' <summary>Alles, woran der Stand des Dunsts haengt: das Rezept bis zur Punktkette und die
        ''' Stufen davor, dazu die Richtung. Das Ausgangsbild steckt nicht darin, dort liegt der
        ''' Stand. Traegt jede Stufe, die in BuildDisplayStages vor dem Dunst steht.</summary>
        Private Shared Function DisplayHazeKey(adj As ImageAdjustments, onGpu As Boolean) As String
            Dim soft = String.Equals(If(adj.FilterPreset, "").Trim(), "weich", StringComparison.OrdinalIgnoreCase)
            Return String.Join("#", ComputeToneCacheKey(adj),
                               If(soft, adj.FilterStrength, 0.0F).ToString("R", CultureInfo.InvariantCulture),
                               adj.Clarity.ToString("R", CultureInfo.InvariantCulture),
                               adj.[Structure].ToString("R", CultureInfo.InvariantCulture),
                               If(adj.UsesStructureVersion1(), adj.StructureVersion, 0).ToString(CultureInfo.InvariantCulture),
                               If(adj.UsesTransparentEdgeModel1(), "1", "0"),
                               If(adj.Haze > 0, "+", "-"),
                               AddedHazeVeilOverride.ToString(CultureInfo.InvariantCulture), If(onGpu, "k", "p"))
        End Function

        ''' <summary>Der fertige Rahmen samt Dunst, oder Nothing samt Grund (der Rahmen ist dann
        ''' freigegeben).</summary>
        Private Shared Function WithDisplayHaze(frame As DisplayFrame, adj As ImageAdjustments, haze As DisplayHaze,
                                                key As String, onGpu As Boolean, ByRef reason As String) As DisplayFrame
            If Not frame.Stages.Any(Function(s) String.Equals(s.Name, DisplayHazeStage, StringComparison.Ordinal)) Then Return frame
            Try
                Dim refusal = PrepareDisplayHaze(frame, adj, haze, key, onGpu)
                If refusal Is Nothing Then Return frame
                reason = refusal
            Catch
                frame.Dispose()
                Throw
            End Try
            frame.Dispose()
            Return Nothing
        End Function

        ''' <summary>Schaetzt den Dunst fuer diesen Rahmen und fuellt <paramref name="haze"/>. Der Rahmen
        ''' ist bis auf den Dunst fertig. Gibt den Grund zurueck, warum es nicht geht, sonst Nothing.</summary>
        ''' <param name="key">Der Name des Stands (DisplayHazeKey), gebildet vor der Kette.</param>
        ''' <param name="onGpu">Vorlauf im Bilddienst; sonst ueber Skia auf dem Prozessor (Pruefstand).</param>
        Private Shared Function PrepareDisplayHaze(frame As DisplayFrame, adj As ImageAdjustments, haze As DisplayHaze,
                                                   key As String, onGpu As Boolean) As String
            Dim strength = CDbl(Math.Abs(DisplayHazeAmount(adj)))
            Dim area = If(adj.UsesTransparentEdgeModel1(), frame.Base.TransparentFillArea(), Nothing)
            Dim toneState = frame.Base.ToneState
            Dim state = toneState.HazeFor(key)
            If state Is Nothing Then
                Dim means = PerformanceTraceService.Measure("Kartenanzeige: Dunst, Vorlauf", Function() MeasureDisplayHaze(frame, onGpu, area))
                If means Is Nothing Then Return "Dunst: Vorlauf im Bilddienst gescheitert"
                state = PerformanceTraceService.Measure("Kartenanzeige: Dunst schaetzen",
                    Function() As Object
                        If adj.Haze > 0 Then
                            Return BuildAddedHazeState(means.R, means.G, means.B, means.Own, means.Width, means.Height, means.Coverage)
                        End If
                        Return BuildDehazeState(means.R, means.G, means.B, means.Width, means.Height, means.Coverage)
                    End Function)
                toneState.RememberHaze(key, state)
            End If
            Dim added = TryCast(state, AddedHazeState)
            If added IsNot Nothing Then
                Dim map = SingleMapImage(added.Map, added.Width, added.Height)
                frame.Owned.Add(map)
                haze.Draw = OnCoveredCrop(Function(gr, image) DrawAddedHaze(gr, image, added, map, strength), area)
            Else
                Dim removed = DirectCast(state, DehazeState)
                Dim transmission = SingleMapImage(DehazeTransmission(removed, strength), removed.Width, removed.Height)
                frame.Owned.Add(transmission)
                haze.Draw = OnCoveredCrop(Function(gr, image) DrawDehaze(gr, image, removed, transmission, strength), area)
            End If
            Return Nothing
        End Function

        ''' <summary>Der Dunst rechnet bei einem Bild mit Transparenz auf dem Ausschnitt um das, was deckt.</summary>
        Private Shared Function OnCoveredCrop(draw As Func(Of GRContext, SKImage, SKSurface), area As TransparentEdgeArea) As Func(Of GRContext, SKImage, SKSurface)
            Return If(area.IsEmpty, draw, OnCropGpu(draw, area.Bounds))
        End Function

        ''' <summary>Die Flaechenmittel des Bilds vor dem Dunst.</summary>
        Private NotInheritable Class HazeMeans
            Public Width As Integer
            Public Height As Integer
            Public R As Double()
            Public G As Double()
            Public B As Double()
            Public Own As Double()
            ''' <summary>Die Deckung je Zelle bei einem Bild mit Transparenz, sonst Nothing.</summary>
            Public Coverage As HazeCoverage
        End Class

        Private Shared Function MeasureDisplayHaze(frame As DisplayFrame, onGpu As Boolean, area As TransparentEdgeArea) As HazeMeans
            Dim lead = LeadingFrame(frame)
            If Not onGpu Then
                Dim residency As New DisplayResidency()
                residency.BeginRender(Nothing)
                Try
                    Return HazeMeansOf(Nothing, RenderDisplayFrame(Nothing, lead, residency), area)
                Finally
                    residency.ReleaseAll()
                End Try
            End If
            If Not frame.TryUseWithBase() Then Return Nothing
            Dim displayBase = frame.Base
            ' Vor dem Auftrag: auch ein gescheiterter hat vielleicht schon Texturen angelegt.
            displayBase.HazePreludeUsed = True
            Dim means As HazeMeans = Nothing
            Dim ran = GpuImageService.TryRun(Of HazeMeans)(
                Function(gr)
                    _hazePreludeOwner = displayBase
                    _hazePreludeResidency.BeginRender(gr)
                    Return HazeMeansOf(gr, RenderDisplayFrame(gr, lead, _hazePreludeResidency), area)
                End Function, means, New FrameUse(frame))
            Return If(ran, means, Nothing)
        End Function

        ''' <summary>Der Rahmen bis vor den Dunst. Teilt sich alle Bilder mit <paramref name="frame"/> und
        ''' besitzt nichts, wird also nie freigegeben.</summary>
        Private Shared Function LeadingFrame(frame As DisplayFrame) As DisplayFrame
            Return New DisplayFrame With {
                .Base = frame.Base, .Chain = frame.Chain, .Table = frame.Table, .Dither = frame.Dither,
                .CubeA = frame.CubeA, .CubeB = frame.CubeB, .Guide = frame.Guide, .LocalBaseImage = frame.LocalBaseImage,
                .LocalBase = frame.LocalBase, .GpuGrid = frame.GpuGrid, .CardBase = frame.CardBase, .Width = frame.Width, .Height = frame.Height,
                .Premul = frame.Premul, .Sequence = frame.Sequence,
                .Stages = frame.Stages.TakeWhile(Function(s) Not String.Equals(s.Name, DisplayHazeStage, StringComparison.Ordinal)).ToList()}
        End Function

        Private Shared Function HazeMeansOf(gr As GRContext, image As SKImage, area As TransparentEdgeArea) As HazeMeans
            If Not area.IsEmpty AndAlso Not CoversWholeImage(area.Bounds, image.Width, image.Height) Then
                Using crop = CropOnGpu(gr, image, area.Bounds)
                    Return If(crop Is Nothing, Nothing, HazeMeansOf(gr, crop, area.OnOwnCrop()))
                End Using
            End If
            Dim size = HazeCellGrid(image.Width, image.Height, area)
            If size.Width = 0 Then Return Nothing
            Dim count = size.Width * size.Height
            Dim means As New HazeMeans With {
                .Width = size.Width, .Height = size.Height,
                .R = New Double(count - 1) {}, .G = New Double(count - 1) {}, .B = New Double(count - 1) {}, .Own = New Double(count - 1) {}}
            Dim coverage = If(area.IsEmpty, Nothing, New Double(count - 1) {})
            If Not If(coverage IsNot Nothing, CoveredHazeCellMeansOnGpu(gr, image, means.Width, means.Height, means.R, means.G, means.B, means.Own, coverage),
                      DehazeCellMeansOnGpu(gr, image, means.Width, means.Height, means.R, means.G, means.B, means.Own)) Then Return Nothing
            If coverage IsNot Nothing Then means.Coverage = NewHazeCoverage(coverage, image.Width, image.Height, area)
            Return means
        End Function

        ''' <summary>Das Raster der Flaechenmittel zu einem Bild; (0, 0), wenn eine Zelle groesser ist, als
        ''' der Shader kann (<see cref="DehazeCellMax"/>). <paramref name="area"/>: die gedeckte Flaeche
        ''' bei einem Bild mit Transparenz.</summary>
        Private Shared Function HazeCellGrid(width As Integer, height As Integer, area As TransparentEdgeArea) As (Width As Integer, Height As Integer)
            Dim scale = Math.Min(1.0, DehazeWorkMaxDimension / CDbl(Math.Max(width, height)))
            Dim lw = Math.Max(1, CInt(Math.Round(width * scale)))
            Dim lh = Math.Max(1, CInt(Math.Round(height * scale)))
            If Not area.IsEmpty Then
                Dim covered = CoveredHazeCellGrid(width, height, area)
                lw = covered.Width : lh = covered.Height
            End If
            If (width + lw - 1) \ lw + 1 > DehazeCellMax OrElse (height + lh - 1) \ lh + 1 > DehazeCellMax Then Return (0, 0)
            Return (lw, lh)
        End Function

        ''' <summary>Das Ausgangsbild eines Zugs geht: seine Texturen im Bilddienst auch. Wartet nicht.
        ''' Hat der naechste Zug die Ablage schon uebernommen, bleibt sie.</summary>
        Private Shared Sub ReleaseHazePrelude(displayBase As DisplayBase)
            Task.Run(
                Sub()
                    Dim done = False
                    GpuImageService.TryRun(Of Boolean)(
                        Function(gr)
                            If Object.ReferenceEquals(_hazePreludeOwner, displayBase) Then
                                _hazePreludeOwner = Nothing
                                ' Zuerst der Kontext: Texturen eines verlorenen werden nur vergessen.
                                _hazePreludeResidency.BeginRender(gr)
                                _hazePreludeResidency.ReleaseAll()
                            End If
                            Return True
                        End Function, done)
                End Sub)
        End Sub

    End Class

End Namespace
