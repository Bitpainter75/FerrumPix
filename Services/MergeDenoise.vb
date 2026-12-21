Imports System
Imports System.Threading

Namespace Services

    ''' <summary>Entrauschen mit Modell in der Arbeitsflaeche zum Zusammenfuegen (Plan ZUSAMMENFUEGEN.md,
    ''' Entscheidung 7 vor V5). Gerechnet je Aufnahme beim Lesen auf dem Sensormuster, VOR dem
    ''' Ausrichten, mit denselben Bausteinen wie "DNG linear" (RawDecodeService.ApplyModelDenoiseToCameraRgb).
    '''
    ''' EINE STAERKE FUER DIE GANZE REIHE, gemessen an der Bezugsaufnahme mit der Automatik des Exports
    ''' (DenoiseModelService.StrengthForRequest samt "lohnt nicht" und "zu klein"): so tragen alle
    ''' Aufnahmen dasselbe Restkorn, und zwischen Flaechen aus verschiedenen Aufnahmen entsteht keine
    ''' Naht. Eine feste Staerke gilt so, wie sie ist. Nur RAW; die schnelle Vorschau rechnet ohne Modell.</summary>
    Public NotInheritable Class MergeDenoise

        Private Sub New()
        End Sub

        ''' <summary>Wie der Lauf entrauscht: Nothing = gar nicht (aus, Automatik laesst aus, Modell
        ''' fehlt), sonst die Staerke fuer jede Aufnahme und ob das Modell fehlte.</summary>
        Public NotInheritable Class SeriesPlan
            Public Property Strength As Double?
            ''' <summary>Das Verfahren der Bezugsaufnahme (Netz und Muster).</summary>
            Public Property Method As RawDenoiseMethod
            ''' <summary>Das Modell fuer diese Kamera ist nicht da; der Lauf rechnet ohne.</summary>
            Public Property ModelMissing As Boolean
            ''' <summary>Die Automatik hielt den Lauf fuer unnoetig (oder das Bild fuer zu klein).</summary>
            Public Property Skipped As Boolean
        End Class

        ''' <summary>Die Staerke fuer die Reihe, gemessen an der Bezugsaufnahme (Automatik) oder fest.
        ''' Liest bei der Automatik die Bezugsaufnahme einmal entwickelt (durch DecodeGate).</summary>
        Public Shared Function PlanFor(referencePath As String, request As DenoiseModelService.DenoiseRequest) As SeriesPlan
            Dim plan As New SeriesPlan()
            If request Is Nothing OrElse String.IsNullOrWhiteSpace(referencePath) OrElse
               Not DenoiseModelService.SupportsFile(referencePath) Then Return plan
            plan.Method = ImageAdjustments.ModelDenoiseMethodForDevelopment(referencePath, ImageAdjustments.CurrentChdkDevelopmentVersion)
            If Not DenoiseModelService.AvailableFor(plan.Method) Then
                plan.ModelMissing = True
                DiagnosticLogService.LogAlways("Entrauschen", $"{IO.Path.GetFileName(referencePath)}: Reihe ohne Entrauschen, das Modell fehlt")
                Return plan
            End If
            Dim name = IO.Path.GetFileName(referencePath) & " (Reihe)"
            If request.Automatic Then
                Using developed = RawDecodeService.TryDecode(referencePath)
                    If developed Is Nothing Then Return plan
                    plan.Strength = DenoiseModelService.StrengthForRequest(developed, request, name, rawStage:=True, method:=plan.Method)
                End Using
                plan.Skipped = Not plan.Strength.HasValue
            Else
                plan.Strength = DenoiseModelService.StrengthForRequest(Nothing, request, name, rawStage:=True, method:=plan.Method)
            End If
            Return plan
        End Function

        ''' <summary>Entrauscht eine gelesene Aufnahme mit der Staerke der Reihe. Zurueck der Vermerk
        ''' wie bei "DNG linear" (Verfahren und Staerke), leer, wenn es nicht ging.</summary>
        Public Shared Function Apply(path As String, image As LinearDngImage, strength As Double, cancel As CancellationToken) As String
            If image Is Nothing Then Return ""
            Return RawDecodeService.ApplyModelDenoiseToCameraRgb(path, image,
                New DenoiseModelService.DenoiseRequest With {.Automatic = False, .Strength = strength}, cancel)
        End Function

    End Class

End Namespace
