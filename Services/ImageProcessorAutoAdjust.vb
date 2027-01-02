Imports System
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Automatische Bildverbesserung ("Auto" im Filter-Werkzeug).
    '''
    ''' Gemessen wird das UNBEARBEITETE Bild; herauskommen ABSOLUTE Reglerwerte, keine Zuschläge auf
    ''' den aktuellen Stand. Das hat zwei Folgen, die so gewollt sind: zweimal "Auto" ergibt dasselbe
    ''' Ergebnis wie einmal, und der Nutzer kann jeden gesetzten Regler danach von Hand nachziehen -
    ''' es ist dieselbe Bearbeitung wie von Hand, nur schon einmal grob eingestellt.
    '''
    ''' Die Zahlenwerte sind an der ECHTEN Kennlinie der Engine ausgerechnet, nicht geraten:
    ''' Belichtung wirkt als Faktor im Linearlicht (ToneTransfer), an fertigen Bildern in der Fassung 1
    ''' als Verschiebung entlang der Kurve (ExposureShapeVersion1), Schwarz/Weiss verschieben den
    ''' Tonwert um höchstens 0,28 mal ihrem Zonengewicht (BuildPointOpScalarTable). Ändert sich dort
    ''' die Mathematik, gehören die Konstanten hier mit angefasst.
    '''
    ''' Alles ist bewusst gedämpft und geklemmt: eine Automatik, die ein Bild bis an die Anschläge
    ''' zieht, ist schlechter als eine, die es in die richtige Richtung schiebt und den Rest dem
    ''' Nutzer lässt. Bilder, die schon gut stehen, kommen durch die Totbänder unverändert heraus.
    ''' </summary>
    Partial Public Class ImageProcessor

        ''' <summary>Zielhelligkeit für den Median (Gamma-Raum). An 20 Landschafts-/Strandfotos
        ''' gemessen: deren Mediane liegen um 0,55, nicht bei den 0,46, die als "Mittelgrau" im Kopf
        ''' herumgeistern. Mit 0,46 dunkelte die Automatik reihenweise gut belichtete Fotos ab.</summary>
        Private Const AutoTargetMidtone As Double = 0.5

        ''' <summary>Zielposition für den dunkelsten (0,5%) und hellsten (99,5%) Bildton. Nicht 0 und
        ''' 1: ein Schwarzpunkt exakt auf 0 frisst die Zeichnung, die gerade gerettet werden soll.</summary>
        Private Const AutoTargetBlackPoint As Double = 0.02
        ''' Der Weisspunkt liegt bei echten Fotos bei 0,89 bis 0,95 - mit dem frueheren Ziel 0,97 lief
        ''' der Weiss-Regler bei 12 von 20 Bildern in seine Klemmung. 0,94 ist das, was ein gut
        ''' durchgezeichnetes Foto tatsaechlich zeigt.
        Private Const AutoTargetWhitePoint As Double = 0.94

        ''' <summary>Zielspreizung der Mitteltöne (Quartilsabstand). An echten Fotos gemessen liegt sie
        ''' zwischen 0,20 und 0,61 mit Schwerpunkt um 0,40 - der frühere Wert 0,24 stammte aus einer
        ''' synthetischen Glockenkurve und liess die Automatik jedes zweite Foto flacher rechnen.</summary>
        Private Const AutoTargetIqr As Double = 0.3

        ''' <summary>Wie weit die rechnerisch nötige Korrektur tatsächlich gefahren wird. Der volle
        ''' Wert ist bei Belichtung und Weissabgleich fast immer zu viel: Gegenlicht, Sonnenuntergang
        ''' und Nachtaufnahmen sind absichtlich nicht mittelgrau und nicht neutral.</summary>
        Private Const AutoExposureDamping As Double = 0.6
        Private Const AutoWhiteBalanceDamping As Double = 0.6

        ''' <summary>Ab dieser Buntheit gilt ein gruener Ton in der Messung des Farbstichs als Laub oder Gras
        ''' (<see cref="AutoIsFoliageTone"/>). Darunter ist er fast grau und zaehlt weiter: dort zeigt sich
        ''' ein echter Gruenstich.</summary>
        Private Const AutoFoliageChroma As Double = 0.06

        ''' <summary>HOHE ISO. Ab hier beginnt die Automatik, Aufhellung, Weiss, Tiefen und
        ''' Weissabgleich zu daempfen; bei <see cref="AutoNoiseIsoFull"/> ist die Daempfung voll.
        ''' BEFUND (Nutzer, GX8 bei ISO 6400 unter Kunstlicht): die Automatik hob das Bild um eine
        ''' halbe Blende und Weiss um 56 Punkte, rechnete die Glühlampenstimmung kuehl und holte das
        ''' Rauschen in die Mitteltoene. Ein Bild bei hoher ISO ist fast immer eines bei wenig Licht:
        ''' dunkel und warm ist dort die Szene, nicht der Fehler, und jede Aufhellung zieht das
        ''' Rauschen mit hoch.</summary>
        Private Const AutoNoiseIsoStart As Double = 800.0
        Private Const AutoNoiseIsoFull As Double = 6400.0
        ''' <summary>Was bei voller Daempfung von Aufhellung, Weiss und Tiefen bleibt.</summary>
        Private Const AutoNoiseLiftKeep As Double = 0.4
        ''' <summary>Was bei voller Daempfung vom Weissabgleich bleibt.</summary>
        Private Const AutoNoiseWhiteBalanceKeep As Double = 0.5

        ''' <summary>0 bis ISO 800, 1 ab ISO 6400, dazwischen nach Blendenstufen (log2). Ohne
        ''' bekannte ISO 0: dann bleibt alles wie bisher.</summary>
        Friend Shared Function AutoNoiseFactor(iso As Double) As Double
            If Double.IsNaN(iso) OrElse iso <= AutoNoiseIsoStart Then Return 0.0
            Return AutoClamp(Math.Log(iso / AutoNoiseIsoStart, 2.0) / Math.Log(AutoNoiseIsoFull / AutoNoiseIsoStart, 2.0), 0.0, 1.0)
        End Function

        ''' <summary>Die ISO einer Datei aus ihren Aufnahmedaten, 0 wenn sie keine traegt oder nicht
        ''' lesbar ist.</summary>
        Public Shared Function AutoIsoOf(path As String) As Double
            If String.IsNullOrWhiteSpace(path) OrElse Not IO.File.Exists(path) Then Return 0.0
            Try
                ' ExifData traegt die ISO als Text; die Suchfelder lesen die Zahl daraus.
                Dim data = ExifService.ReadExif(path)
                If data Is Nothing Then Return 0.0
                Dim iso = ExifService.ExtractSearchFields(data, path).Iso
                Return If(iso.HasValue AndAlso iso.Value > 0, CDbl(iso.Value), 0.0)
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.AutoIsoOf", ex)
                Return 0.0
            End Try
        End Function

        ''' <summary>Ergebnis der Bildanalyse: die Reglerwerte, die "Auto" setzt. Alles andere (Kurven,
        ''' HSL, Effekte, Filter) fasst die Automatik nicht an.</summary>
        Public Class AutoAdjustResult
            ''' <summary>False, wenn nichts messbar war (kein Bild, nur transparente Pixel) - dann
            ''' darf der Aufrufer KEINE Regler setzen.</summary>
            Public Property HasMeasurement As Boolean = False
            Public Property Exposure As Double = 0
            Public Property Contrast As Double = 0
            Public Property Highlights As Double = 0
            Public Property ShadowsLevel As Double = 0
            Public Property Whites As Double = 0
            Public Property Blacks As Double = 0
            Public Property Vibrance As Double = 0
            Public Property Temperature As Double = 0
            ''' <summary>Der Ausschlag für Grün, im Mass der alten Verstärkung: positiv hebt Grün an. Der
            ''' Regler zählt andersherum (positiv ist Magenta).</summary>
            Public Property Tint As Double = 0

            ''' <summary>True, wenn die Messung das Bild schon für gut befunden hat und alle Regler auf
            ''' 0 stehen bleiben.</summary>
            Public Function IsNeutral() As Boolean
                Return Exposure = 0 AndAlso Contrast = 0 AndAlso Highlights = 0 AndAlso ShadowsLevel = 0 AndAlso
                       Whites = 0 AndAlso Blacks = 0 AndAlso Vibrance = 0 AndAlso Temperature = 0 AndAlso Tint = 0
            End Function
        End Class

        ''' <summary>Eine Kopie des Ausschnitts (Anteile 0 bis 1); Nothing, wenn er das ganze Bild ist
        ''' oder leer waere.</summary>
        Friend Shared Function RegionSubset(bmp As SKBitmap, region As SKRect) As SKBitmap
            If bmp Is Nothing Then Return Nothing
            Dim left = Math.Max(0, CInt(Math.Floor(region.Left * bmp.Width)))
            Dim top = Math.Max(0, CInt(Math.Floor(region.Top * bmp.Height)))
            Dim right = Math.Min(bmp.Width, CInt(Math.Ceiling(region.Right * bmp.Width)))
            Dim bottom = Math.Min(bmp.Height, CInt(Math.Ceiling(region.Bottom * bmp.Height)))
            If right - left < 16 OrElse bottom - top < 16 Then Return Nothing
            If left = 0 AndAlso top = 0 AndAlso right = bmp.Width AndAlso bottom = bmp.Height Then Return Nothing
            Dim subset As New SKBitmap()
            If Not bmp.ExtractSubset(subset, New SKRectI(left, top, right, bottom)) Then
                subset.Dispose()
                Return Nothing
            End If
            Dim copy = CopyBitmap(subset)
            subset.Dispose()
            Return copy
        End Function

        ''' <summary>Die Brücke fuer Stapelverarbeitung und Export: dekodiert die Datei, misst sie
        ''' wie der Editor-Knopf "Automatische Bildverbesserung" und schreibt die gemessenen Werte
        ''' als ABSOLUTE Reglerwerte in die uebergebenen Anpassungen. Bewusst pro Bild aufzurufen -
        ''' die Messung des einen Bildes taugt nicht als Vorlage fuer ein anderes. Ohne Messung
        ''' (Datei nicht lesbar) bleiben die Anpassungen unveraendert.
        ''' <paramref name="developRaw"/>: wird die RAW ausgegeben, wie LibRaw sie entwickelt? Sonst
        ''' misst die Automatik die eingebettete Vorschau, aus der die Ausgabe dann entsteht.
        ''' <paramref name="previewEdge"/>: laengste Kante des Messbilds zu Breite und Hoehe. Der Stapel
        ''' gibt die der Editorvorschau mit (EditorViewModel.AutoMeasureEdge): Perzentile an einem
        ''' verkleinerten Bild weichen sonst um einen oder zwei Reglerpunkte ab. Ohne das volle Bild.
        ''' <paramref name="region"/> (Anteile 0 bis 1 des Bildes) misst nur diesen Ausschnitt, etwa den
        ''' gemeinsamen Bereich eines zusammengefuegten Ergebnisses; ohne das ganze Bild.</summary>
        ''' <returns>False, wenn nichts zu messen war; die Anpassungen sind dann unveraendert.</returns>
        Public Shared Function ApplyAutoAdjustmentsTo(adj As ImageAdjustments, sourcePath As String, Optional region As SKRect? = Nothing,
                                                 Optional developRaw As Boolean = True,
                                                 Optional previewEdge As Func(Of Integer, Integer, Integer) = Nothing) As Boolean
            If adj Is Nothing OrElse String.IsNullOrWhiteSpace(sourcePath) Then Return False
            ' Der Stapel reicht auch den Schluessel einer Variante herein; gelesen wird die Datei.
            sourcePath = VariantKey.FileOf(sourcePath)
            ' DecodeForOutput statt DecodeOriented: .fpx-Projekte muessen aus Basisbild + Rezept
            ' gerendert werden - DecodeOriented reicht das ZIP an den Codec weiter und liefert
            ' Nothing, die Messung waere fuer Projektdateien still ausgefallen.
            Dim isFpx = FpxService.IsFpx(sourcePath)
            Dim applied = 0.0
            Dim developed = False
            Dim throughRawStage = False
            ' Entwickelt wird wie das Arbeitsbild des Editors: mit Objektiv, Kameraprofil,
            ' Lichterrettung und der Belichtung, die im Rezept steht; die Messung rechnet sie heraus wie
            ' dort. Nur das Entrauschen mit Modell bleibt weg, es liefe sonst fuer eine Messung.
            ' <throughRawStage>: springt die eingebettete Vorschau ein, rechnet die Ausgabe die
            ' Belichtung in der Kette, und die Automatik muss ihre Werte fuer diesen Weg waehlen.
            Dim choice = LensChoiceFrom(adj)
            choice.ModelDenoiseStrength = -1.0
            Using bmp = If(isFpx, DecodeForOutput(sourcePath),
                           DecodeOrientedWithExposure(sourcePath, developRaw, choice, adj.RawHighlightRecovery, adj.RawExposureEv(),
                                                      applied, developed, knee:=adj.RawHighlightKnee(), rawStage:=throughRawStage))
                If bmp Is Nothing Then Return False
                ' Ein .fpx kommt hier schon fertig gerendert an, samt Umkehr aus seinem Rezept; ein
                ' zweites Umkehren gaebe wieder das Negativ.
                Dim rawStage = throughRawStage AndAlso adj.ExposureBelongsToRawStage()
                Dim iso = If(isFpx, 0.0, AutoIsoOf(sourcePath))
                Dim part = If(region.HasValue, RegionSubset(bmp, region.Value), Nothing)
                Dim whole = If(part, bmp)
                Dim measured = whole
                Dim r As AutoAdjustResult
                Try
                    If previewEdge IsNot Nothing Then measured = If(CreatePreviewWorkingBitmap(whole, previewEdge(whole.Width, whole.Height)), whole)
                    ' Ob das Bild durch die RAW-Stufe kam und wie viel Belichtung darin steckt, weiss nur
                    ' der Decode hier. Die Fassung der Belichtung leitet die Messung aus dem Rezept ab.
                    r = If(isFpx, AnalyzeAutoAdjustments(measured),
                           AnalyzeAutoAdjustments(measured, WithExposureInSource(adj, applied, throughRawStage), rawStage, iso,
                                                  AutoExposureShapeVersionFor(adj), sourceFromRawStage:=throughRawStage))
                Finally
                    If measured IsNot whole Then measured.Dispose()
                    part?.Dispose()
                End Try
                If Not r.HasMeasurement Then Return False
                ' Der Aufnahme-Weisspunkt wie beim Oeffnen im Editor; die eingebettete Vorschau hat keinen.
                If developed Then CaptureWhiteBalanceService.EnsureAnchor(adj, sourcePath)
                WriteAutoAdjustResult(adj, r)
                Return True
            End Using
        End Function

        ''' <summary>Schreibt die Werte der Automatik ins Rezept, wie der Knopf "Auto" im Editor sie an
        ''' seine Regler gibt (EditorViewModel.ApplyAutoAdjustments): alle neun Regler, auch wenn die
        ''' Messung 0 ergibt, der Weissabgleich mit Aufnahme-Anker als Kelvin-Zahl und Toenung, und die
        ''' Fassungen nach der Regel der Sitzung (ImageAdjustments.AdoptToneVersions): was im Bild oder
        ''' in einer Maskenebene schon wirkte, behaelt seine, was neu dazukommt, traegt die aktuelle.</summary>
        Friend Shared Sub WriteAutoAdjustResult(adj As ImageAdjustments, r As AutoAdjustResult)
            Dim before = adj.Clone()
            ' Die Messung rechnet in Double, die Regler sind Single.
            adj.Exposure = CSng(r.Exposure)
            adj.Contrast = CSng(r.Contrast)
            adj.Highlights = CSng(r.Highlights)
            adj.ShadowsLevel = CSng(r.ShadowsLevel)
            adj.Whites = CSng(r.Whites)
            adj.Blacks = CSng(r.Blacks)
            adj.Vibrance = CSng(r.Vibrance)
            WriteAutoWhiteBalance(adj, r)
            adj.AdoptToneVersions(before)
            adj.SettleProfileTableOrder(before.EffectiveProfileTableOrder(), Nothing)
        End Sub

        ''' <summary>Nur der Weissabgleich davon, mit Aufnahme-Anker als Kelvin-Zahl und Toenung.</summary>
        Friend Shared Sub WriteAutoWhiteBalance(adj As ImageAdjustments, r As AutoAdjustResult)
            If adj.WhiteBalanceModel >= 2 AndAlso adj.WhiteBalanceAnchorX > 0.0 AndAlso adj.WhiteBalanceAnchorY > 0.0 Then
                Dim x = adj.WhiteBalanceAnchorX, y = adj.WhiteBalanceAnchorY
                ' Die Messung zählt Grün positiv, der Regler Magenta, deshalb abgezogen.
                Dim pair = WhiteBalanceAdaptation.RecipePairOf(x, y,
                    WhiteBalanceAdaptation.MiredShiftToKelvin(WhiteBalanceAdaptation.CaptureKelvinOf(x, y), r.Temperature),
                    WhiteBalanceAdaptation.CaptureTintOf(x, y) - r.Tint)
                adj.WhiteBalanceKelvin = pair.Kelvin
                adj.WhiteBalanceKelvinTint = pair.Tint
                adj.Temperature = 0.0F
                adj.Tint = 0.0F
            Else
                adj.Temperature = CSng(r.Temperature)
                ' Positiv hebt Grün an, am Regler ist positiv Magenta. Von 0 abgezogen, damit keine -0 entsteht.
                adj.Tint = CSng(0.0 - r.Tint)
            End If
        End Sub

        ''' <summary>Misst ein Bildobjekt an seinem EIGENEN Inhalt. Gezeichnet wird es allein, an seiner Stelle
        ''' und ohne das, was nicht sein Bild ist: eigene Anpassungen, Deckkraft, Mischmethode, Kontur,
        ''' Schatten und Gluehen. Was durchsichtig ist oder unter seiner Maske liegt, zaehlt nicht; laesst die
        ''' Maske nirgends etwas voll stehen, gilt das Bild ohne sie.
        ''' <paramref name="context"/> ist das ganze Rezept, <paramref name="item"/> das Objekt darin; beide
        ''' gehoeren dem Aufrufer allein und werden hier veraendert. <paramref name="width"/> und
        ''' <paramref name="height"/>: das ganze Bild im Massstab der Messung.</summary>
        Friend Shared Function AnalyzeObjectAdjustments(item As ImageAnnotation, context As ImageAdjustments,
                                                        width As Integer, height As Integer) As AutoAdjustResult
            Dim own = If(item.Adjustments, New ImageAdjustments())
            item.Adjustments = Nothing
            item.IsVisible = True
            item.GroupId = ""
            item.Opacity = 100
            item.BlendMode = "Normal"
            item.StrokeWidth = 0
            item.ShadowEnabled = False
            item.GlowEnabled = False
            Dim iso = AutoIsoOf(item.ImagePath)
            Dim result = AnalyzeObjectPixels(item, context, width, height, own, iso)
            If Not result.HasMeasurement AndAlso UsesLayerCoverage(item) Then
                item.MaskId = ""
                item.ClipToLayerBelow = False
                result = AnalyzeObjectPixels(item, context, width, height, own, iso)
            End If
            Return result
        End Function

        Private Shared Function AnalyzeObjectPixels(item As ImageAnnotation, context As ImageAdjustments, width As Integer, height As Integer,
                                                    own As ImageAdjustments, iso As Double) As AutoAdjustResult
            ' Nur der Ausschnitt mit dem Objekt: die Messung nimmt Stichproben, ein kleines Objekt auf einer
            ' grossen leeren Flaeche bekaeme sonst zu wenige. Wie weit ein verzerrtes reicht, sagt erst das Zeichnen.
            Dim area = New SKRectI(0, 0, width, height)
            If Not HasWarp(item) Then
                Dim extent = ComputeAnnotationDirtyRectCore(width, height, TransformAnnotationForGeometry(item, context, width, height))
                If Not extent.IsEmpty Then area = SKRectI.Intersect(area, extent)
            End If
            If area.IsEmpty Then Return New AutoAdjustResult()
            Using layer = New SKBitmap(New SKImageInfo(area.Width, area.Height, SKColorType.Rgba8888, SKAlphaType.Premul))
                Using canvas = New SKCanvas(layer)
                    NoteRasterTarget(canvas, layer)
                    canvas.Clear(SKColors.Transparent)
                    DrawAnnotationsOnCanvas(canvas, context, width, height, area.Left, area.Top, area.Width, area.Height,
                                            New List(Of ImageAnnotation) From {item})
                End Using
                Return AnalyzeAutoAdjustments(layer, own, iso:=iso)
            End Using
        End Function

        ''' <summary>Wie <see cref="AnalyzeAutoAdjustments(SKBitmap)"/>, aber bei einem Filmnegativ am
        ''' UMGEKEHRTEN Bild gemessen.
        '''
        ''' BEFUND (Forum, C-41-Scan: "way too aggressive"): gemessen wurde die Quelle, also das
        ''' Negativ, die Regler wirken aber nach der Umkehr. Die Automatik sah die orange Maske und
        ''' setzte die Temperatur kaelter, sah ein helles Negativ und dunkelte ein dunkles Positiv
        ''' weiter ab. Gemessen am Farb-Testnegativ: Temperatur -20 und Schwarz -45 statt +4 und 0.
        '''
        ''' Gemessen wird deshalb das Bild nach Geometrie und Umkehr, OHNE die uebrigen Regler: die
        ''' Automatik liefert absolute Werte, ein Messen nach den Reglern rechnete deren Stand doppelt.
        ''' Ohne Negativ bleibt alles wie bisher (die Quelle, ungeschnitten).
        '''
        ''' Wie viel Belichtung schon in <paramref name="source"/> steckt, sagt
        ''' <see cref="ImageAdjustments.ExposureInSource"/> (das Arbeitsbild des Editors).
        ''' <paramref name="exposureInRawStage"/>: wirkt eine neue Belichtung in der RAW-Stufe, weil
        ''' das Bild mit ihr neu entwickelt wird? Siehe die Kernfunktion.
        ''' <paramref name="iso"/>: die ISO der Aufnahme, 0 wenn unbekannt; ein Filmnegativ hat keine
        ''' sinnvolle und wird ohne gemessen.
        ''' <paramref name="exposureShapeVersion"/>: die Fassung der Belichtung
        ''' (ImageAdjustments.ExposureShapeVersion), mit der das Rezept die gewaehlte Belichtung rechnen
        ''' wird; -1 leitet sie aus <paramref name="adj"/> ab (<see cref="AutoExposureShapeVersionFor"/>).
        ''' Der Editor gibt die Fassung seiner Sitzung mit.
        ''' <paramref name="sourceFromRawStage"/>: kam <paramref name="source"/> durch die RAW-Stufe,
        ''' auch wenn <paramref name="adj"/> es nicht vermerkt (ImageAdjustments.SourceFromRawStage)?
        ''' Beides zusammen entscheidet, ob die Kette die Belichtung als Verschiebung entlang der Kurve
        ''' rechnet (<see cref="AutoExposureFollowsShapeVersion1"/>).</summary>
        Public Shared Function AnalyzeAutoAdjustments(source As SKBitmap, adj As ImageAdjustments,
                                                      Optional exposureInRawStage As Boolean = False,
                                                      Optional iso As Double = 0.0,
                                                      Optional exposureShapeVersion As Integer = -1,
                                                      Optional sourceFromRawStage As Boolean = False) As AutoAdjustResult
            Dim version = If(exposureShapeVersion >= 0, exposureShapeVersion, AutoExposureShapeVersionFor(adj))
            Dim exposureShift = AutoExposureFollowsShapeVersion1(adj, version, exposureInRawStage, sourceFromRawStage)
            If source Is Nothing OrElse adj Is Nothing OrElse Not adj.NegativeEnabled Then
                Return AnalyzeAutoAdjustments(source, exposureInRawStage,
                                              If(adj Is Nothing, 0.0, CDbl(adj.ExposureInSource)), iso, exposureShift)
            End If
            Dim measure As New ImageAdjustments With {
                .NegativeEnabled = True,
                .NegativeMonochrome = adj.NegativeMonochrome,
                .NegativeBaseColor = adj.NegativeBaseColor,
                .NegativeDensityColor = adj.NegativeDensityColor,
                .NegativeGamma = adj.NegativeGamma,
                .NegativeModel = adj.NegativeModel,
                .NegativeGrayBalance = adj.NegativeGrayBalance,
                .RotationDegrees = adj.RotationDegrees,
                .StraightenDegrees = adj.StraightenDegrees,
                .StraightenExpandCanvas = adj.StraightenExpandCanvas,
                .StraightenAutoCrop = adj.StraightenAutoCrop,
                .FlipHorizontal = adj.FlipHorizontal,
                .FlipVertical = adj.FlipVertical,
                .CropLeftPercent = adj.CropLeftPercent,
                .CropTopPercent = adj.CropTopPercent,
                .CropRightPercent = adj.CropRightPercent,
                .CropBottomPercent = adj.CropBottomPercent}
            ' Nur die Schritte, die festlegen, WELCHER Bildteil bleibt. Groesse aendert das
            ' Histogramm nicht, kostet aber auf einer Vorschau den Weg zur vollen Pixelzahl; eine
            ' Leinwand legte ihre Randfarbe mit in die Messung. Die Kette fasst die Schritte nicht
            ' an, eine Abschrift der Liste genuegt.
            If adj.GeometryOperations IsNot Nothing Then
                For Each op In adj.GeometryOperations
                    Select Case If(op?.Kind, "").Trim().ToLowerInvariant()
                        Case "crop", "transform", "perspective", "warp"
                            measure.GeometryOperations.Add(op)
                    End Select
                Next
            End If
            Using inverted = ProcessBitmap(source, measure)
                If inverted Is Nothing Then Return AnalyzeAutoAdjustments(source, exposureShift:=exposureShift)
                Return AnalyzeAutoAdjustments(inverted, exposureShift:=exposureShift)
            End Using
        End Function

        ''' <summary>Die Fassung der Belichtung, mit der ein Rezept eine von der Automatik gesetzte
        ''' Belichtung rechnet: wirkt sie darin oder in einer Maskenebene schon, deren, sonst die aktuelle.
        ''' Dieselbe Regel, nach der <see cref="WriteAutoAdjustResult"/> das Feld danach setzt.</summary>
        Friend Shared Function AutoExposureShapeVersionFor(adj As ImageAdjustments) As Integer
            Return If(ImageAdjustments.ExposureShapeVersionOfImage(adj), ImageAdjustments.CurrentExposureShapeVersion)
        End Function

        ''' <summary>Rechnet die Kette eine Belichtung, die die Automatik fuer <paramref name="adj"/>
        ''' waehlt, in der Fassung 1 (ImageAdjustments.UsesExposureShapeVersion1)? Gefragt wird die
        ''' Rezeptfunktion selbst, an einem Probe-Rezept mit der Fassung <paramref name="version"/>, einer
        ''' Belichtung in der Kette und allem, was sonst darueber entscheidet (Helligkeit, Herkunft des
        ''' Quellbilds, Vorgriff auf die RAW-Stufe). Ohne Rezept, mit Belichtung in der RAW-Stufe oder an
        ''' einem Quellbild aus der RAW-Stufe nie: dort rechnet die Automatik wie bisher.</summary>
        Friend Shared Function AutoExposureFollowsShapeVersion1(adj As ImageAdjustments, version As Integer,
                                                                exposureInRawStage As Boolean,
                                                                sourceFromRawStage As Boolean) As Boolean
            If adj Is Nothing OrElse exposureInRawStage OrElse version < 1 Then Return False
            Dim probe As New ImageAdjustments With {
                .ExposureShapeVersion = version,
                .Brightness = adj.Brightness,
                .NegativeEnabled = adj.NegativeEnabled,
                .ExposureInSource = adj.ExposureInSource,
                .SourceFollowsRawExposure = adj.SourceFollowsRawExposure,
                .KneeInSource = adj.KneeInSource,
                .SourceFromRawStage = adj.SourceFromRawStage OrElse sourceFromRawStage}
            probe.Exposure = probe.ExposureInSource + 1.0F
            Return probe.UsesExposureShapeVersion1()
        End Function

        ''' <summary>Misst ein Bild und liefert die Reglerwerte der automatischen Bildverbesserung.
        ''' Rein lesend, deterministisch und ohne Seiteneffekte - genau deshalb prüfbar.
        ''' Kontrast, Weiss und Schwarz loest sie mit den gemessenen Kennlinien auf, mit denen die
        ''' Kette sie rechnet (ToneSliderCurves).
        '''
        ''' WO DIE BELICHTUNG WIRKT. Bei einer RAW, die mit der Belichtung neu
        ''' entwickelt wird (<paramref name="exposureInRawStage"/>), ist sie ein Faktor in der Rampe
        ''' VOR der ACR3-Kurve, sonst ein Faktor im Linearlicht nach allem (ToneTransfer). Beide
        ''' Kennlinien sind verschieden: vor der Kurve wirkt dieselbe Blende in den Mitten
        ''' kraeftiger, und die Kurve rollt die Lichter weich aus, statt sie abzuschneiden.
        '''
        ''' <paramref name="sourceExposure"/> ist die Belichtung in Reglerpunkten, die schon im
        ''' gemessenen Bild steckt. Wirkt die Belichtung in der RAW-Stufe, wird sie vor der Messung
        ''' herausgerechnet: das Bild entsteht mit dem neuen Wert ja neu, und nur so ergibt zweimal
        ''' „Auto" dasselbe wie einmal. Sonst bleibt das Bild, wie es ist (eingebackener Inhalt), und
        ''' die Automatik waehlt den Unterschied, den die Kette darauf rechnet.
        '''
        ''' <paramref name="iso"/> daempft bei hoher ISO Aufhellung, Weiss, Tiefen und Weissabgleich
        ''' (<see cref="AutoNoiseFactor"/>); 0 heisst unbekannt und laesst alles wie ohne.
        '''
        ''' <paramref name="exposureShift"/>: rechnet die Kette die Belichtung an diesem fertigen Bild in
        ''' der Fassung 1 (ImageAdjustments.UsesExposureShapeVersion1), als Verschiebung entlang der Kurve
        ''' T (<see cref="ExposureShapeVersion1"/>)? Dann waehlt die Automatik die Blenden als Abstand in
        ''' u = log2 T^-1 und schiebt alle Tonwerte fuer die folgenden Regler durch dieselbe Kurve; der
        ''' Zielmittelton wird so getroffen, wie die Kette ihn rechnet. Ohne (Vorgabe) alles wie bisher,
        ''' bitgleich; mit <paramref name="exposureInRawStage"/> gilt es nie.</summary>
        Public Shared Function AnalyzeAutoAdjustments(source As SKBitmap,
                                                      Optional exposureInRawStage As Boolean = False,
                                                      Optional sourceExposure As Double = 0.0,
                                                      Optional iso As Double = 0.0,
                                                      Optional exposureShift As Boolean = False) As AutoAdjustResult
            Dim rawStage = exposureInRawStage
            Dim alongCurve = exposureShift AndAlso Not rawStage
            Dim noise = AutoNoiseFactor(iso)
            Dim liftKeep = 1.0 - (1.0 - AutoNoiseLiftKeep) * noise
            Dim whiteBalanceKeep = 1.0 - (1.0 - AutoNoiseWhiteBalanceKeep) * noise
            ' Die Belichtung, von der aus die Automatik rechnet: in der RAW-Stufe ist sie
            ' herausgerechnet, sonst steht das Bild mit ihr fest.
            Dim baseExposure = If(rawStage, 0.0, sourceExposure)
            Dim result As New AutoAdjustResult()
            If source Is Nothing OrElse source.Width <= 0 OrElse source.Height <= 0 Then Return result

            Dim buffer As Byte() = Nothing
            Dim stride As Integer = 0
            Dim ri As Integer, gi As Integer, bi As Integer, ai As Integer
            If Not TryBorrowRgbaLikeBuffer(source, buffer, stride, ri, gi, bi, ai) Then Return result

            Dim histL = New Integer(255) {}
            Dim total As Long = 0
            Dim sumR As Double = 0, sumG As Double = 0, sumB As Double = 0
            Dim midCount As Long = 0
            ' Dasselbe ohne die Toene von Laub und Gras.
            Dim plainR As Double = 0, plainG As Double = 0, plainB As Double = 0
            Dim plainCount As Long = 0
            Dim sumChroma As Double = 0
            Dim chromaCount As Long = 0

            ' Die Belichtung, die schon in der RAW-Stufe steckt, je Kanal zurueckrechnen. Je Kanal
            ' statt nach der RGBTone-Regel des Decodes: fuer die Messung von Helligkeit und Stich
            ' genau genug. Was im Bild schon ausgefressen ist, bleibt verloren und kommt als hoher
            ' Ton unter Weiss zurueck.
            Dim undo As Double() = Nothing
            If rawStage AndAlso sourceExposure <> 0.0 Then
                undo = New Double(255) {}
                Dim undoGain = Math.Pow(2.0, -sourceExposure / ImageAdjustments.ExposurePointsPerStop)
                For i = 0 To 255
                    undo(i) = AutoMapExposure(i / 255.0, undoGain, True) * 255.0
                Next
            End If

            ' Wie bei der Filmnegativ-Messung: ab gut hunderttausend Stichproben sind Perzentile
            ' stabil, jedes Pixel eines 40-MP-Bildes anzufassen macht die Messung nur langsamer.
            Dim stepPx = Math.Max(1, CInt(Math.Sqrt(source.Width * CDbl(source.Height) / 250000.0)))
            For y As Integer = 0 To source.Height - 1 Step stepPx
                Dim row = y * stride
                For x As Integer = 0 To source.Width - 1 Step stepPx
                    Dim o = row + x * 4
                    ' NUR voll deckende Pixel: bei Premultiplied-Alpha sind halbtransparente Pixel
                    ' bereits abgedunkelt und würden die Helligkeitsmessung nach unten ziehen.
                    If buffer(o + ai) < 250 Then Continue For

                    Dim r = If(undo Is Nothing, CDbl(buffer(o + ri)), undo(buffer(o + ri)))
                    Dim g = If(undo Is Nothing, CDbl(buffer(o + gi)), undo(buffer(o + gi)))
                    Dim b = If(undo Is Nothing, CDbl(buffer(o + bi)), undo(buffer(o + bi)))
                    Dim lum = 0.299 * r + 0.587 * g + 0.114 * b
                    Dim li = CInt(Math.Floor(Math.Max(0.0, Math.Min(255.0, lum))))
                    histL(li) += 1
                    total += 1

                    ' Farbstich und Buntheit NUR aus den Mitteltönen: tiefe Schatten rauschen, und
                    ' ausgefressene Lichter sind ohnehin farblos - beide würden die Messung verfälschen.
                    If lum >= 38.0 AndAlso lum <= 230.0 Then
                        Dim maxV = Math.Max(r, Math.Max(g, b))
                        Dim minV = Math.Min(r, Math.Min(g, b))
                        Dim chroma = (maxV - minV) / 255.0
                        sumChroma += chroma
                        chromaCount += 1
                        ' WEISSABGLEICH nur aus NAHEZU NEUTRALEN Pixeln. Die reine Grauwelt ("im Mittel
                        ' ist ein Bild grau") scheitert an jedem Foto mit dominanter Farbe: an echten
                        ' Fotos gemessen lief sie reihenweise in ihre Klemmung (Nachtaufnahme mit
                        ' orangen Straßenlaternen, Hauttöne, Sonnenuntergang) und hätte sie alle kühl
                        ' gerechnet. Kräftige Farben sind Bildinhalt, kein Farbstich - der Stich zeigt
                        ' sich an den Flächen, die neutral sein SOLLTEN.
                        If chroma <= 0.16 Then
                            sumR += r : sumG += g : sumB += b
                            midCount += 1
                            If Not AutoIsFoliageTone(r, g, b, chroma) Then
                                plainR += r : plainG += g : plainB += b
                                plainCount += 1
                            End If
                        End If
                    End If
                Next
            Next

            If total = 0 Then Return result
            result.HasMeasurement = True

            Dim median = AutoPercentile(histL, total, 0.5)
            Dim pLow = AutoPercentile(histL, total, 0.005)
            Dim pHigh = AutoPercentile(histL, total, 0.995)
            Dim p25 = AutoPercentile(histL, total, 0.25)
            Dim p75 = AutoPercentile(histL, total, 0.75)
            Dim clippedBlack = AutoFractionBelow(histL, total, 2.0 / 255.0)
            Dim clippedWhite = AutoFractionAbove(histL, total, 253.0 / 255.0)

            ' ── 1) Belichtung ────────────────────────────────────────────────────────────────
            ' Den Median auf den Zielmittelton ziehen, gerechnet in LINEARLICHT - genau so wendet
            ' ToneTransfer die Belichtung an, deshalb trifft die Umrechnung in Blendenstufen. In der
            ' RAW-Stufe ist es derselbe Quotient, nur auf der Rampe vor der ACR3-Kurve. In der Fassung 1
            ' an fertigen Bildern der Abstand in u = log2 T^-1, die Verschiebung, die die Kette rechnet.
            Dim gain As Double
            If median > 0.004 AndAlso rawStage Then
                gain = AutoRampOf(AutoTargetMidtone) / Math.Max(0.000001, AutoRampOf(median))
            ElseIf median > 0.004 AndAlso alongCurve Then
                gain = Math.Pow(2.0, ExposureShapeVersion1.UAt(AutoTargetMidtone) - ExposureShapeVersion1.UAt(median))
            ElseIf median > 0.004 Then
                gain = SrgbToLinear(CSng(AutoTargetMidtone)) / Math.Max(0.000001, CDbl(SrgbToLinear(CSng(median))))
            Else
                ' Praktisch schwarzes Bild: ein rechnerisch riesiger Faktor würde nur Rauschen
                ' hochziehen, deshalb hart gedeckelt.
                gain = 4.0
            End If
            Dim ev = Math.Log(Math.Max(0.000001, gain), 2.0) * AutoExposureDamping
            ev = AutoClamp(ev, -1.5, 1.5)

            ' LOW-KEY/HIGH-KEY: Nicht jedes dunkle Bild ist unterbelichtet. Eine Nachtaufnahme, ein
            ' Studioporträt vor Schwarz oder ein Schneefeld sind absichtlich nicht mittelgrau -
            ' gemessen an echten Fotos zog die Automatik eine Nachtstadt um 1,2 Blenden hoch und
            ' machte aus der Nacht einen grauen Abend. Je mehr Bildfläche in einem Ende liegt, desto
            ' weniger wird in diese Richtung korrigiert.
            '
            ' Der Unterschied zum wirklich unterbelichteten Foto steht NICHT im dunklen Ende (beide
            ' sind dunkel), sondern im HELLEN: ein Dämmerungs-, Nacht- oder Low-Key-Bild reicht mit
            ' seinen Lichtern schon bis oben (es NUTZT seinen Tonwertumfang, es ist nur dunkel
            ' gestaltet); ein unterbelichtetes Foto hat oben nichts stehen. Gemessen an einem
            ' Dämmerungsfoto (Median 0,26, hellster Ton 0,94): die Automatik zog es um 1,2 Blenden
            ' hoch und wusch die Abendfarben aus - die Belichtung war aber gar nicht das Problem.
            ' Also: je weniger Luft nach oben, desto weniger wird aufgehellt (und umgekehrt unten).
            Dim headroom = AutoClamp((0.92 - pHigh) / 0.22, 0.0, 1.0)
            Dim footroom = AutoClamp((pLow - 0.08) / 0.22, 0.0, 1.0)
            Dim lowKeyDamping = AutoClamp(0.35 + 0.65 * headroom, 0.35, 1.0)
            Dim highKeyDamping = AutoClamp(0.35 + 0.65 * footroom, 0.35, 1.0)
            If ev > 0 Then ev *= lowKeyDamping * liftKeep
            If ev < 0 Then ev *= highKeyDamping

            ' Wer schon ausgefressene Lichter hat, braucht keine Aufhellung mehr - und ein Bild mit
            ' viel echtem Schwarz (Nacht, Studio) soll nicht abgedunkelt werden.
            If clippedWhite > 0.02 Then ev = Math.Min(ev, 0.0)
            If clippedBlack > 0.05 Then ev = Math.Max(ev, 0.0)
            If Math.Abs(ev) < 0.08 Then ev = 0.0
            ' Reglerwert: die Engine rechnet Belichtung = 4 Blendenstufen je 100 Punkte. Steht das
            ' Bild mit einer Belichtung fest, kommt der Unterschied auf sie drauf.
            result.Exposure = baseExposure + Math.Round(ev / 4.0 * 100.0)

            ' Alle folgenden Stufen sehen das Bild NACH der Belichtung. Weil die Belichtung streng
            ' monoton ist, dürfen Perzentile einfach durch dieselbe Kennlinie geschoben werden.
            Dim usedGain = Math.Pow(2.0, (result.Exposure - baseExposure) / 100.0 * 4.0)

            ' ── 2) Kontrast ──────────────────────────────────────────────────────────────────
            ' VOR Schwarz/Weiss, weil die Engine in dieser Reihenfolge rechnet: der Kontrast spreizt
            ' um die Bildmitte, und erst danach steht fest, wo die Bildenden liegen, die Schwarz/Weiss
            ' setzen sollen. (Andersherum gerechnet blieb ein flaues Bild flau: seine Tonwerte liegen
            ' alle um 0,5, und genau dort haben die Schwarz/Weiss-Zonengewichte ihr Minimum - der
            ' Umfang wuchs gemessen nur von 67 auf 83 Tonwerte.)
            '
            ' Gemessen wird der Quartilsabstand, also die Spreizung der MITTE.
            Dim iqrAfter = AutoMapExposure(p75, usedGain, rawStage, alongCurve) - AutoMapExposure(p25, usedGain, rawStage, alongCurve)
            Dim k = AutoTargetIqr / Math.Max(0.02, iqrAfter)
            ' Totband als VERHÄLTNIS, bewusst BREIT und UNSYMMETRISCH: flau ist ein Mangel, knackig
            ' ist eine Gestaltung. Fotos streuen im Quartilsabstand stark (0,20 bis 0,61 gemessen),
            ' deshalb greift die Automatik erst weit ausserhalb der Mitte: aufgezogen ab k > 1,25
            ' (also IQR unter 0,24), weggenommen erst ab k < 0,6 (IQR über 0,5) und dann höchstens
            ' 15 Punkte. Und selbst dann nur halb so weit wie gerechnet - dieselbe Dämpfung wie bei
            ' der Belichtung, aus demselben Grund.
            ' Der Kontrast ist eine gemessene Kennlinie, kein Faktor. Gesucht wird der Reglerwert,
            ' der den Quartilsabstand um den gedaempften Faktor spreizt (halb so weit wie gerechnet).
            Dim spread = Function(c As Double) AutoMapToneMeasured(p75, usedGain, c, rawStage, alongCurve) - AutoMapToneMeasured(p25, usedGain, c, rawStage, alongCurve)
            If k > 1.25 Then
                Dim wanted = iqrAfter * (1.0 + (AutoClamp(k, 1.0, 2.5) - 1.0) * 0.5)
                result.Contrast = AutoDeadband(AutoSolveRising(spread, wanted, 0.0, 50.0))
            ElseIf k < 0.6 Then
                Dim wanted = iqrAfter * (1.0 + (AutoClamp(k, 0.5, 1.0) - 1.0) * 0.5)
                result.Contrast = AutoDeadband(AutoSolveRising(spread, wanted, -15.0, 0.0))
            End If
            Dim contrastValue = result.Contrast

            Dim lowAfter = AutoMapToneMeasured(pLow, usedGain, contrastValue, rawStage, alongCurve)
            Dim highAfter = AutoMapToneMeasured(pHigh, usedGain, contrastValue, rawStage, alongCurve)

            ' ── 3) Schwarz- und Weisspunkt ───────────────────────────────────────────────────
            ' Flaue Bilder (Dunst, Scan, Screenshot mit Grauschleier) nutzen den Tonwertumfang nicht
            ' aus. Kontrast, Schwarz und Weiss heben denselben Eingangston, ihre Huebe addieren sich
            ' (ImageProcessor.ToneZoneLift). Gesucht wird der Reglerwert, der den Bildrand auf sein
            ' Ziel setzt. Die gemessenen Regler wirken in den Mitten schwach, die Grenzen sind
            ' deshalb weit: ein flaues Bild kam mit +-45 nur von 67 auf 93 Tonwerte.
            Dim lowIn = AutoMapExposure(pLow, usedGain, rawStage, alongCurve)
            Dim highIn = AutoMapExposure(pHigh, usedGain, rawStage, alongCurve)
            Dim wantsBlack = clippedBlack <= 0.005 AndAlso lowAfter > AutoTargetBlackPoint
            Dim wantsWhite = clippedWhite <= 0.005 AndAlso highAfter < AutoTargetWhitePoint
            ' Weiss waehlt seine Kurve nach der Spitze des Bildes, gemessen wie in der Kette und wie
            ' dort durch die Belichtung geschoben; die Automatik loest mit derselben Kurve auf, die
            ' das Bild dann rechnet.
            Dim topL = 0.0
            Dim reference = MeasureToneReference(source)
            If reference.IsMeasured Then
                ' Gemessen am Bild, wie es vorliegt: die schon enthaltene Belichtung der RAW-Stufe
                ' erst heraus, dann die neue hinein.
                Dim topV = LightnessToGrayV(reference.TopL)
                If undo IsNot Nothing Then
                    topV = AutoMapExposure(topV, Math.Pow(2.0, -sourceExposure / ImageAdjustments.ExposurePointsPerStop), True)
                End If
                topL = GrayVToLightness(AutoMapExposure(topV, usedGain, rawStage, alongCurve))
            End If
            ' SCHWARZ UND WEISS GEMEINSAM, WEISS NACH DEM GEWINN AN UMFANG. Bei einem flauen Bild
            ' liegt die Spitze unter allen Eichbildern, und die Kurve dieser Gruppe hebt die Mitten
            ' und das untere Ende kraeftig, dort sogar staerker als oben (Weiss +100 bei v 0,45 um
            ' +0,43, bei 0,6 um +0,33). Weiss bis zum oberen Ziel aufzuloesen hob dann alles mit, und
            ' auch Schwarz -100 holte das untere Ende nicht zurueck: aus einem Umfang von 67
            ' Tonwerten wurden 76, mit gemeinsamem Aufloesen gar keiner mehr. Deshalb wird Weiss so
            ' gewaehlt, dass der Abstand zwischen oberem und unterem Ende am groessten ist, wobei oben
            ' nichts ueber das Ziel hinaus zaehlt; Schwarz loest je Versuch mit dem Hub von Weiss am
            ' unteren Ende. Bei einer gewoehnlichen Kurve ist das genau der Wert, der das obere Ziel
            ' trifft. Geloest wird mit der Fassung von Weiss, die eine neue Einstellung bekommt
            ' (ImageAdjustments.CurrentWhitesShapeVersion).
            Dim whitesVersion = ImageAdjustments.CurrentWhitesShapeVersion
            ' Ebenso Schwarz mit seiner Fassung (ImageAdjustments.CurrentBlacksShapeVersion): in der
            ' Fassung 1 mit umgerechnetem Betrag und eigenen Verstaerkungen. Die monotone Tontabelle
            ' rechnet die Automatik in keiner Fassung nach; in der Fassung 1 hat sie unter Schwarz 0
            ' einen freien Fuss und laesst die Kurve am unteren Ende so, wie der Hub sie setzt (unter 0
            ' geklemmt), die Voraussage trifft dort also die Kette.
            Dim blacksVersion = ImageAdjustments.CurrentBlacksShapeVersion
            Dim blacksFor = Function(w As Double) As Double
                                If Not wantsBlack Then Return 0.0
                                Return AutoSolveRising(
                                    Function(b) lowAfter + ToneSliderCurves.LiftByTop("Whites", w, lowIn, topL, whitesVersion) +
                                                ToneSliderCurves.LiftBlacks(b, lowIn, blacksVersion),
                                    AutoTargetBlackPoint, -100.0, 0.0)
                            End Function
            Dim spanFor = Function(w As Double, b As Double) As Double
                              Dim high = highAfter + ToneSliderCurves.LiftBlacks(b, highIn, blacksVersion) +
                                         ToneSliderCurves.LiftByTop("Whites", w, highIn, topL, whitesVersion)
                              Dim low = lowAfter + ToneSliderCurves.LiftByTop("Whites", w, lowIn, topL, whitesVersion) +
                                        ToneSliderCurves.LiftBlacks(b, lowIn, blacksVersion)
                              Return Math.Min(high, AutoTargetWhitePoint) - Math.Max(low, AutoTargetBlackPoint)
                          End Function
            Dim whites = 0.0
            Dim blacks = blacksFor(0.0)
            If wantsWhite Then
                Dim bestSpan = spanFor(0.0, blacks)
                For candidate = 1 To 100
                    Dim b = blacksFor(candidate)
                    Dim span = spanFor(candidate, b)
                    ' Nur ein echter Gewinn zaehlt; bei Gleichstand bleibt der kleinere Wert.
                    If span > bestSpan + 0.0005 Then
                        bestSpan = span : whites = candidate : blacks = b
                    End If
                Next
            End If
            If wantsBlack Then result.Blacks = AutoDeadband(blacks)
            ' Bei hoher ISO zieht Weiss die Mitten mit hoch und damit ihr Rauschen; gedaempft wie
            ' die Belichtung. Schwarz bleibt: es dunkelt, das Rauschen faellt damit eher.
            If wantsWhite Then result.Whites = AutoDeadband(whites * liftKeep)

            ' ── 4) Lichter und Tiefen ────────────────────────────────────────────────────────
            ' Nicht an einem einzelnen Extremwert, sondern an der MASSE in der jeweiligen Endzone:
            ' ein paar helle Spitzlichter sind normal, ein weiss zugelaufenes Fünftel des Bildes
            ' nicht. Die Schwellen sind auf das Ausgangsbild zurückgerechnet.
            Dim hiMass = AutoFractionAbove(histL, total,
                AutoSolveRising(Function(v) AutoMapToneMeasured(v, usedGain, contrastValue, rawStage, alongCurve), 0.86, 0.0, 1.0))
            Dim loMass = AutoFractionBelow(histL, total,
                AutoSolveRising(Function(v) AutoMapToneMeasured(v, usedGain, contrastValue, rawStage, alongCurve), 0.14, 0.0, 1.0))
            ' Die Schwelle von 8% ist gemessen, nicht geraten: Fotos haben regelmässig 10-40% ihrer
            ' Fläche in einer Endzone (Gegenlicht, dunkles Vordergrund-Ufer, heller Himmel) - das ist
            ' Bildaufbau, kein Fehler. Erst darüber wird geöffnet bzw. zurückgeholt, und höchstens
            ' 30 Punkte weit.
            result.Highlights = -AutoDeadband(AutoClamp((hiMass - 0.08) * 150.0, 0.0, 30.0) * highKeyDamping)
            ' Die Tiefen-Anhebung teilt sich die Low-Key-Dämpfung mit der Belichtung: ein Nachtbild
            ' hat viel dunkle Fläche, WEIL es eine Nacht zeigt - sie voll aufzuziehen macht daraus
            ' einen grauen Schleier.
            result.ShadowsLevel = AutoDeadband(AutoClamp((loMass - 0.08) * 150.0, 0.0, 30.0) * lowKeyDamping * liftKeep)

            ' ── 5) Dynamik ───────────────────────────────────────────────────────────────────
            ' Nur anheben, nie entsättigen: kräftige Farben sind eine gestalterische Entscheidung,
            ' blasse sind meistens keine. Dynamik statt Sättigung, weil sie schwach gesättigte Töne
            ' anhebt und bereits kräftige in Ruhe lässt (Hauttöne).
            Dim meanChroma = If(chromaCount > 0, sumChroma / chromaCount, 0.0)
            ' Buntheit = mittlerer Kanalabstand (max-min) der Mitteltoene. Ein normales Farbfoto liegt
            ' bei etwa 0,10-0,20; erst darunter ist ein Bild wirklich blass.
            ' Der Regler wirkt bei 50 je Farbton verschieden (ImageProcessor.VibranceHue50), im
            ' Mittel ueber die achtzehn Farbtonfelder mit 0,37; umgerechnet, damit die Automatik so
            ' weit geht wie die gemessene Buntheit verlangt. Hauttoene bekommen dabei weniger,
            ' Gruen und Blau mehr - wie beim Regler selbst.
            ' Die Totzone gilt der WIRKUNG, nicht dem Reglerwert: mit der Nacheichung wirkt ein
            ' Reglerschritt schwaecher, und dieselbe kaum sichtbare Wirkung lag ploetzlich ueber 3
            ' Stufen. Schwelle wie vorher, 3 Stufen bei der damaligen Staerke 0,46.
            Dim vibranceWanted = AutoClamp((0.10 - meanChroma) * 250.0, 0.0, 30.0)
            Dim vibranceEffect = vibranceWanted * 0.5
            result.Vibrance = If(vibranceEffect < 3.0 * 0.46, 0.0, Math.Round(vibranceEffect / 0.37))

            ' ── 6) Weissabgleich ─────────────────────────────────────────────────────────────
            ' Grauwelt über die Mitteltöne: im Mittel sollte ein Bild neutral sein. Gedämpft und eng
            ' geklemmt, weil die Annahme bei Sonnenuntergang, Kerzenlicht oder einer einfarbigen
            ' Fläche gerade NICHT stimmt - dort soll die Automatik nur den groben Stich nehmen.
            '
            ' LAUB UND GRAS MESSEN NICHT MIT. Schattiges oder mattes Laub liegt unter der Grenze fuer nahezu
            ' neutrale Flaechen und saehe sonst wie ein Gruenstich aus: die Automatik naehme das Gruen zurueck,
            ' das Laub wuerde matt und Helles rosa. Weil dabei nur gruene Toene wegfallen, neigt der Rest
            ' ein wenig zu Magenta. Die Auswahl darf die Korrektur gegen Gruen deshalb verkleinern, aber kein
            ' Gruen hinzufuegen, das die Messung ueber alle neutralen Flaechen nicht verlangt.
            Dim every = AutoWhiteBalanceOf(sumR, sumG, sumB, midCount, total, whiteBalanceKeep)
            Dim plain = AutoWhiteBalanceOf(plainR, plainG, plainB, plainCount, total, whiteBalanceKeep)
            result.Temperature = plain.Temperature
            result.Tint = Math.Min(plain.Tint, Math.Max(every.Tint, 0.0))

            Return result
        End Function

        ''' <summary>Ein Ton wie Laub oder Gras: Gruen ist der staerkste Kanal, der Farbton liegt zwischen Gelb
        ''' (60 Grad) und knapp vor Cyan (170 Grad), und er ist bunter als <see cref="AutoFoliageChroma"/>.
        ''' <paramref name="chroma"/>: Abstand des staerksten vom schwaechsten Kanal, 0 bis 1.</summary>
        Private Shared Function AutoIsFoliageTone(r As Double, g As Double, b As Double, chroma As Double) As Boolean
            If chroma <= AutoFoliageChroma OrElse g < r OrElse g < b Then Return False
            ' 170 Grad: Blau liegt um 50/60 der Spanne ueber Rot.
            Return b - r <= chroma * 255.0 * (50.0 / 60.0)
        End Function

        ''' <summary>Temperatur und Ausschlag fuer Gruen aus der Summe nahezu neutraler Bildpunkte; 0 und 0, wenn
        ''' es zu wenige sind. <paramref name="total"/>: alle Stichproben des Bildes,
        ''' <paramref name="keep"/>: was die hohe ISO vom Weissabgleich uebrig laesst.</summary>
        Private Shared Function AutoWhiteBalanceOf(sumR As Double, sumG As Double, sumB As Double, count As Long,
                                                   total As Long, keep As Double) As (Temperature As Double, Tint As Double)
            Dim temperature = 0.0, tint = 0.0
            ' Unter 5% neutralen Stichproben ist die Messung Zufall (Makro auf eine Blüte, Sonnenuntergang
            ' formatfüllend) - dann lieber gar kein Weissabgleich als ein geratener.
            If count <= 0 OrElse count < total \ 20 Then Return (temperature, tint)
            Dim mr = sumR / count
            Dim mg = sumG / count
            Dim mb = sumB / count
            ' Engine: Rot wird mit (1 + Temp/200), Blau mit (1 - Temp/200) multipliziert. Gleich
            ' gesetzt und nach Temp aufgelöst ergibt das genau diesen Ausdruck.
            If mr + mb > 1.0 Then
                ' Bei hoher ISO weniger: dort ist das Licht meist Kunstlicht, und seine Farbe ist
                ' die Stimmung der Szene.
                temperature = 200.0 * (mb - mr) / (mr + mb) * AutoWhiteBalanceDamping * keep
                temperature = AutoClamp(temperature, -20.0, 20.0)
                If Math.Abs(temperature) < 1.5 Then temperature = 0.0
                temperature = Math.Round(temperature)
            End If
            If mg > 1.0 Then
                ' Grün gegen den (bereits temperaturkorrigierten) Rot/Blau-Mittelwert abgleichen.
                Dim neutral = (mr * (1.0 + temperature / 200.0) + mb * (1.0 - temperature / 200.0)) / 2.0
                tint = 200.0 * (neutral - mg) / mg * AutoWhiteBalanceDamping * keep
                tint = AutoClamp(tint, -20.0, 20.0)
                If Math.Abs(tint) < 1.5 Then tint = 0.0
                tint = Math.Round(tint)
            End If
            Return (temperature, tint)
        End Function

        ''' <summary>Kleinster Tonwert (0..1), unterhalb dessen <paramref name="fraction"/> aller
        ''' gezählten Pixel liegen.</summary>
        Private Shared Function AutoPercentile(histogram As Integer(), total As Long, fraction As Double) As Double
            Dim target = Math.Max(1L, Math.Min(total, CLng(Math.Round(total * fraction))))
            Dim running As Long = 0
            For i As Integer = 0 To 255
                running += histogram(i)
                If running >= target Then Return i / 255.0
            Next
            Return 1.0
        End Function

        Private Shared Function AutoFractionBelow(histogram As Integer(), total As Long, value01 As Double) As Double
            If total <= 0 Then Return 0.0
            Dim limit = CInt(Math.Floor(AutoClamp(value01, 0.0, 1.0) * 255.0))
            Dim running As Long = 0
            For i As Integer = 0 To limit
                running += histogram(i)
            Next
            Return running / CDbl(total)
        End Function

        Private Shared Function AutoFractionAbove(histogram As Integer(), total As Long, value01 As Double) As Double
            If total <= 0 Then Return 0.0
            Dim limit = CInt(Math.Ceiling(AutoClamp(value01, 0.0, 1.0) * 255.0))
            Dim running As Long = 0
            For i As Integer = limit To 255
                running += histogram(i)
            Next
            Return running / CDbl(total)
        End Function

        ''' <summary>Tonwert durch die Belichtungskennlinie schieben: Linearlicht mal Faktor, oder mit
        ''' <paramref name="rawStage"/> die Rampe der RAW-Stufe mal Faktor, danach die ACR3-Kurve,
        ''' mit derselben Rechnung, die die Kette bis zum Neuaufbau nimmt
        ''' (<see cref="RawStageExposureAt"/>). Mit <paramref name="alongCurve"/> (und ohne RAW-Stufe)
        ''' die Verschiebung um log2 <paramref name="gain"/> Blenden entlang der Kurve der Fassung 1
        ''' (ExposureShapeVersion1.Shift), wie die Kette sie an einem fertigen Bild rechnet; an Grau ist
        ''' das dieselbe Rechnung wie ihre farbtonerhaltende Regel.</summary>
        Private Shared Function AutoMapExposure(value01 As Double, gain As Double, Optional rawStage As Boolean = False,
                                                Optional alongCurve As Boolean = False) As Double
            If gain = 1.0 Then Return value01
            If rawStage Then Return RawStageExposureAt(CSng(AutoClamp(value01, 0.0, 1.0)), CSng(gain))
            If alongCurve Then Return ExposureShapeVersion1.Shift(value01, Math.Log(gain, 2.0))
            Return AutoClamp(LinearToSrgb(CSng(SrgbToLinear(CSng(value01)) * gain)), 0.0, 1.0)
        End Function

        ''' <summary>Die Stelle der Rampe in der RAW-Stufe, aus der ein Tonwert des entwickelten Bildes
        ''' (Gammawert 0..1) hervorging: zurueck ins Linearlicht, dann durch die umgekehrte
        ''' ACR3-Kurve.</summary>
        Private Shared Function AutoRampOf(value01 As Double) As Double
            Return RawDecodeService.Acr3CurveInverse(SrgbToLinear(CSng(AutoClamp(value01, 0.0, 1.0))))
        End Function

        ''' <summary>Rundet auf ganze Reglerpunkte und wirft Kleinstausschläge weg. Unter drei Punkten
        ''' ist kein Regler sichtbar wirksam - ein Bild, das nur solche Werte bekäme, soll ganz in Ruhe
        ''' gelassen werden, statt mit lauter Einsen und Zweien "bearbeitet" auszusehen.</summary>
        Private Shared Function AutoDeadband(value As Double, Optional threshold As Double = 3.0) As Double
            If Math.Abs(value) < threshold Then Return 0.0
            Return Math.Round(value)
        End Function

        ''' <summary>Tonwert durch Belichtung UND Kontrast schieben: der Kontrast ist die gemessene
        ''' Kennlinie (ToneSliderCurves) auf dem Ton nach der Belichtung.</summary>
        Private Shared Function AutoMapToneMeasured(value01 As Double, gain As Double, contrast As Double,
                                                    Optional rawStage As Boolean = False,
                                                    Optional alongCurve As Boolean = False) As Double
            Dim v = AutoMapExposure(value01, gain, rawStage, alongCurve)
            Return AutoClamp(v + ToneSliderCurves.Lift("Contrast", contrast, v), 0.0, 1.0)
        End Function

        ''' <summary>Sucht in [<paramref name="low"/>, <paramref name="high"/>] den Wert, an dem die
        ''' steigende Funktion <paramref name="f"/> das Ziel erreicht; liegt es ausserhalb, die
        ''' naechste Grenze. Halbierung, 40 Schritte: fuer Reglerwerte und Tonwerte mehr als genau.</summary>
        Private Shared Function AutoSolveRising(f As Func(Of Double, Double), target As Double,
                                                low As Double, high As Double) As Double
            If f(low) >= target Then Return low
            If f(high) <= target Then Return high
            For i = 1 To 40
                Dim mid = (low + high) / 2.0
                If f(mid) < target Then low = mid Else high = mid
            Next
            Return (low + high) / 2.0
        End Function

        Private Shared Function AutoClamp(value As Double, min As Double, max As Double) As Double
            If Double.IsNaN(value) OrElse Double.IsInfinity(value) Then Return 0.0
            Return Math.Max(min, Math.Min(max, value))
        End Function

    End Class

End Namespace
