Namespace Services

    ''' <summary>Was beim Uebertragen von Anpassungen auf ein anderes Bild nicht ankam.</summary>
    Public NotInheritable Class AdjustmentTransferOutcome
        ''' <summary>Die Quelle bringt einen Weissabgleich in Kelvin mit, das Ziel kennt keinen: JPEG, TIFF und
        ''' die uebrigen fertigen Bilder, eine RAW ohne Aufnahme-Weisspunkt und ein Rezept im alten
        ''' Weissabgleichmodell.</summary>
        Public Property WhiteBalanceDropped As Boolean
    End Class

    ''' <summary>Die Anpassungen eines Bildes auf ein ANDERES uebertragen: Kopieren und Einfuegen im
    ''' Editor, in Galerie und Betrachter, Einfuegen mit Auswahl, eigene Vorlagen speichern und
    ''' anwenden (auch als Vorschau) und der Stapel samt Export. EINE Stelle fuer alle Wege; sie
    ''' unterscheiden sich nur darin, ob der Look ersetzt (<see cref="Replace"/>) oder nur mit seinen
    ''' gesetzten Reglern darueberkommt (<see cref="Overlay"/>).
    '''
    ''' STARTWERTE GEHOEREN DER DATEI. Eine RAW startet mit Werten, die niemand eingestellt hat:
    ''' Kalibrierung des Kameramodells, Belichtungsangabe der Datei, Schaerfe und Rauschminderung aus
    ''' den Einstellungen (ImageAdjustments.ForUneditedRaw); jedes andere Bild startet neutral. Auf
    ''' einem anderen Bild sind sie falsch: die Farbkorrektur der einen Kamera verfaerbte die andere,
    ''' die Belichtungsangabe hellte ein JPEG um Stufen auf. Beim Kopieren und beim Speichern einer
    ''' Vorlage wird deshalb vermerkt, welche Regler auf dem Startwert der Quelle stehen
    ''' (<see cref="Extract"/>, ImageAdjustments.StartValueFields); beim Uebertragen bekommt das Ziel
    ''' dort SEINEN Startwert. Verstellte Regler wandern mit ihrem Wert.
    '''
    ''' OHNE VERMERK WIRD NICHT GERATEN: eine Ablage oder Vorlage aus einer Fassung davor sagt nicht,
    ''' was verstellt war, und kommt mit allen Werten an.
    '''
    ''' DER WEISSABGLEICH hat zwei Formen (ImageProcessor.ClaimedWhitePointOf): Kelvin und Toenung bei
    ''' einer RAW, einen relativen Versatz bei allem anderen. Relativ auf Kelvin wird umgerechnet wie
    ''' bei einem XMP-Preset im Editor (EditorViewModel.ApplyLookAdjustments), sonst zeigte der Regler
    ''' "wie aufgenommen" zu einem verschobenen Bild. Kelvin auf ein Bild ohne Aufnahme-Weisspunkt hat
    ''' dort keine Bedeutung und bleibt weg, mit Vermerk im Ergebnis.
    '''
    ''' EIN XMP-PRESET (XmpPresetService.LoadBatchLook) gehoert zu keinem Bild. Was es nicht nennt,
    ''' laesst den Startwert der Aufnahme stehen; eine Belichtung kommt auf ihn obendrauf, immer auf den
    ''' Startwert und nie auf den Stand des Reglers, sonst zaehlte sie beim zweiten Anwenden doppelt.
    ''' Seine Kelvin-Zahl gilt an einer RAW, wie sie ist, an jedem anderen Bild als Versatz. Der Stapel
    ''' legt es auf (<see cref="Overlay"/>), der Editor wechselt den ganzen Look
    ''' (<see cref="FitPresetToImage"/>).
    '''
    ''' EIN EINGEBAUTER LOOK folgt derselben Regel wie ein XMP-Preset: im Stapel ueber
    ''' <see cref="BuiltInLook"/>, im Editor ueber <see cref="FitPresetToImage"/>.
    '''
    ''' NICHT HIERHER gehoert alles am SELBEN Bild (Verlauf, Varianten, Oeffnen, Zuruecksetzen,
    ''' Masken) und kein Filter mit eigener Matrix und keine LUT: sie tragen kein StartValueFields
    ''' und gehen unveraendert durch. Ebenso die Entwicklung aus einer XMP-Beistelldatei: sie ist das
    ''' Rezept ihres Bildes (RawSidecarService) und nimmt von hier nur die Regel der Belichtung
    ''' (<see cref="RaiseExposureOfImport"/>).</summary>
    Public NotInheritable Class AdjustmentTransfer

        Private Sub New()
        End Sub

        ''' <summary>Ab welchem Abstand ein Regler als verstellt gilt.</summary>
        Private Const Tolerance As Single = 0.0001F

        Private Shared ReadOnly CalibrationFields As String() = {
            NameOf(ImageAdjustments.CalibrationRedHue), NameOf(ImageAdjustments.CalibrationRedSaturation),
            NameOf(ImageAdjustments.CalibrationGreenHue), NameOf(ImageAdjustments.CalibrationGreenSaturation),
            NameOf(ImageAdjustments.CalibrationBlueHue), NameOf(ImageAdjustments.CalibrationBlueSaturation),
            NameOf(ImageAdjustments.CalibrationShadowTint)}

        ''' <summary>Die Regler, die bei einer RAW auf einem Startwert stehen koennen. Alle vom Typ
        ''' Single. SharpenDetail gehoert zur Schaerfe (<see cref="FieldsOnStart"/>).</summary>
        Friend Shared ReadOnly StartFields As String() = CalibrationFields.Concat({
            NameOf(ImageAdjustments.Exposure), NameOf(ImageAdjustments.Sharpness), NameOf(ImageAdjustments.SharpenDetail),
            NameOf(ImageAdjustments.NoiseReduction), NameOf(ImageAdjustments.ColorNoiseReduction),
            NameOf(ImageAdjustments.FarbrauschGrob)}).ToArray()

        Private Shared ReadOnly StartProperties As Dictionary(Of String, Reflection.PropertyInfo) =
            StartFields.ToDictionary(Function(name) name, Function(name) GetType(ImageAdjustments).GetProperty(name), StringComparer.Ordinal)

        ' ---------------------------------------------------------------- Startwerte

        Private Shared ReadOnly _startLock As New Object()
        Private Shared _startKey As String
        Private Shared _startValues As ImageAdjustments

        ''' <summary>Worauf die Regler einer Datei ohne Bearbeitung stehen, so wie der Editor sie auch
        ''' zuruecksetzt: beim Negativ ohne Kamerawerte, mit einem Kameraprofil ohne Kalibrierung.
        ''' Neutral fuer alles, was keine RAW ist.
        '''
        ''' Die letzte Antwort ist gemerkt: die Vorschau einer Vorlage fragt je Bild der Anzeige, und
        ''' die Kalibrierung liest jedes Mal den Kopf der Datei. Die Einstellungen, von denen die
        ''' Werte abhaengen, stehen im Schluessel. Das Ergebnis gehoert dem Merker, nie veraendern.</summary>
        ''' <param name="path">Der Pfad oder der Schluessel einer Variante.</param>
        Friend Shared Function StartValuesOf(path As String, negative As Boolean, chdkVersion As Integer,
                                             cameraProfile As String) As ImageAdjustments
            Dim file = If(String.IsNullOrWhiteSpace(path), "", VariantKey.FileOf(path))
            If file.Length = 0 OrElse Not RawPreviewService.IsSupportedRaw(file) Then Return New ImageAdjustments()
            Dim settings = AppSettingsService.Load()
            Dim hasProfile = Not String.IsNullOrWhiteSpace(cameraProfile)
            Dim stamp As Long = 0
            Try
                stamp = IO.File.GetLastWriteTimeUtc(file).Ticks
            Catch
            End Try
            Dim key = String.Join("|", {file, stamp.ToString(Globalization.CultureInfo.InvariantCulture),
                                        negative.ToString(), chdkVersion.ToString(Globalization.CultureInfo.InvariantCulture), hasProfile.ToString(),
                                        settings.UseCameraColorTable.ToString(),
                                        settings.UneditedRawSharpness.ToString(Globalization.CultureInfo.InvariantCulture),
                                        settings.UneditedRawNoiseReduction.ToString(Globalization.CultureInfo.InvariantCulture),
                                        settings.UneditedRawColorNoise.ToString(Globalization.CultureInfo.InvariantCulture)})
            SyncLock _startLock
                If String.Equals(_startKey, key, StringComparison.Ordinal) Then Return _startValues
            End SyncLock
            Dim values = ImageAdjustments.ForUneditedRaw(file, forNegative:=negative, chdkVersion:=chdkVersion,
                                                         withCaptureWhiteBalance:=False, withCameraProfileDefault:=False)
            If hasProfile Then
                For Each name In CalibrationFields
                    StartProperties(name).SetValue(values, 0.0F)
                Next
            End If
            SyncLock _startLock
                _startKey = key
                _startValues = values
            End SyncLock
            Return values
        End Function

        ''' <summary>Welche Regler in <paramref name="recipe"/> auf dem Startwert seiner Datei
        ''' stehen. SharpenDetail nur zusammen mit der Schaerfe: zu einer verstellten Schaerfe
        ''' gehoert ihr Detail, sonst saehe sie auf dem Ziel anders aus.</summary>
        Friend Shared Function FieldsOnStart(recipe As ImageAdjustments, path As String) As List(Of String)
            Dim start = StartValuesOf(path, recipe.NegativeEnabled, recipe.ChdkDevelopmentVersion, recipe.CameraProfile)
            Dim result = StartFields.Where(
                Function(name) Math.Abs(CSng(StartProperties(name).GetValue(recipe)) - CSng(StartProperties(name).GetValue(start))) < Tolerance).ToList()
            If Not result.Contains(NameOf(ImageAdjustments.Sharpness)) Then result.Remove(NameOf(ImageAdjustments.SharpenDetail))
            Return result
        End Function

        ' ---------------------------------------------------------------- Quelle

        ''' <summary>Der uebertragbare Teil eines Rezepts fuer Ablage und Vorlage
        ''' (ImageAdjustments.ExtractTransferableAdjustments), mit dem Vermerk, welche Regler auf dem
        ''' Startwert der Datei stehen.</summary>
        ''' <param name="path">Die Datei des Rezepts oder der Schluessel einer Variante.</param>
        Public Shared Function Extract(recipe As ImageAdjustments, path As String) As ImageAdjustments
            Dim result = recipe.ExtractTransferableAdjustments()
            result.StartValueFields = FieldsOnStart(recipe, path)
            Return result
        End Function

        ''' <summary>Liest eine Ablage oder Vorlage. Ohne Vermerk (aus einer Fassung davor) ist die
        ''' Liste danach leer: von einem Bild, aber kein Regler als Startwert bekannt. Nothing, wenn
        ''' nichts zu lesen ist; eine beschaedigte wirft wie FpxService.DeserializeAdjustments.</summary>
        Public Shared Function ReadLook(recipeJson As String) As ImageAdjustments
            Dim look = FpxService.DeserializeAdjustments(recipeJson)
            If look IsNot Nothing AndAlso look.StartValueFields Is Nothing Then look.StartValueFields = New List(Of String)()
            Return look
        End Function

        ' ---------------------------------------------------------------- Ziel

        ''' <summary>Ein eingebauter Look fuer <see cref="Overlay"/> (Stapel und Export). Er gehoert zu
        ''' keinem Bild: seine Belichtung kommt auf den Startwert der Aufnahme obendrauf, sein relativer
        ''' Weissabgleich steht in der Form des Ziels. Nothing, wenn es den Look nicht gibt.</summary>
        Public Shared Function BuiltInLook(name As String, strengthPercent As Double) As ImageAdjustments
            Dim look = ImageAdjustments.CreateBuiltInLook(name, strengthPercent)
            If look Is Nothing Then Return Nothing
            look.StartValueFields = New List(Of String)()
            look.ExposureOnStartValue = True
            Return look
        End Function

        ''' <summary>Die Startwerte, von denen die Bearbeitung mit dem eingebauten Look
        ''' <paramref name="plain"/> ausging. Eine aeltere Bearbeitung steht dort, wo der Look nichts nennt,
        ''' auf neutral statt auf dem Startwert der Aufnahme, und ihre Belichtung ist die des Looks
        ''' allein: dort bleibt es dabei, sonst spraenge sie beim ersten Zug an der Staerke. Die
        ''' Kalibrierung gilt als Ganzes, sie wurde als Ganzes geleert.</summary>
        ''' <param name="plain">Der stehende Look bei seiner Staerke, ohne Startwerte.</param>
        ''' <param name="current">Der Stand der Regler.</param>
        ''' <param name="start">Die Startwerte des Bildes, nur gelesen.</param>
        Friend Shared Function StartValuesUnderLook(plain As ImageAdjustments, current As ImageAdjustments,
                                                    start As ImageAdjustments) As ImageAdjustments
            Dim result = start.Clone()
            If plain Is Nothing OrElse current Is Nothing Then Return result
            Dim neutral As New ImageAdjustments()
            Dim valueOf = Function(name As String, recipe As ImageAdjustments) CSng(StartProperties(name).GetValue(recipe))
            Dim leftNeutral = StartFields.Where(
                Function(name) Math.Abs(valueOf(name, start) - valueOf(name, neutral)) >= Tolerance AndAlso
                               Math.Abs(valueOf(name, current) - valueOf(name, plain)) < Tolerance AndAlso
                               (name = NameOf(ImageAdjustments.Exposure) OrElse
                                Math.Abs(valueOf(name, plain) - valueOf(name, neutral)) < Tolerance)).ToList()
            If leftNeutral.Any(Function(name) CalibrationFields.Contains(name)) Then
                leftNeutral = leftNeutral.Union(CalibrationFields).ToList()
            End If
            result.StartValueFields = leftNeutral
            SetStartValues(result, neutral)
            result.StartValueFields = Nothing
            Return result
        End Function

        ''' <summary>Der Look ERSETZT die Bildanpassungen von <paramref name="target"/>: Einfuegen und
        ''' Vorlage im Editor, Einfuegen in Galerie und Betrachter. Rahmen, Kameraprofil und
        ''' Graufarbausgleich uebertraegt der Aufrufer danach; das Kameraprofil muss danach kommen,
        ''' die Kalibrierung folgt ihm (ImageAdjustments.ApplyTransferredCameraProfileFrom).</summary>
        ''' <param name="path">Die Datei des Ziels oder der Schluessel einer Variante.</param>
        ''' <param name="entries">Nur diese Eintraege (AdjustmentEntries.Apply, der Rahmen
        ''' eingeschlossen); Nothing ersetzt alle.</param>
        ''' <param name="developsRaw">False, wenn der Stapel eine RAW aus ihrer eingebetteten Vorschau
        ''' schreibt: sie ist dann ein fertiges Bild und startet neutral.</param>
        Public Shared Function Replace(target As ImageAdjustments, look As ImageAdjustments, path As String,
                                       Optional entries As IEnumerable(Of AdjustmentEntry) = Nothing,
                                       Optional developsRaw As Boolean = True) As AdjustmentTransferOutcome
            Dim outcome As New AdjustmentTransferOutcome()
            If target Is Nothing OrElse look Is Nothing Then Return outcome
            Dim chosen = entries?.ToList()
            Dim own = look
            If look.StartValueFields IsNot Nothing Then
                own = look.Clone()
                Dim bringsNegative = chosen Is Nothing OrElse Includes(chosen, NameOf(ImageAdjustments.NegativeEnabled))
                Dim start = If(developsRaw,
                               StartValuesOf(path, If(bringsNegative, look.NegativeEnabled, target.NegativeEnabled),
                                             target.ChdkDevelopmentVersion, target.CameraProfile),
                               New ImageAdjustments())
                SetStartValues(own, start)
                If chosen Is Nothing OrElse Includes(chosen, NameOf(ImageAdjustments.WhiteBalanceKelvin)) Then
                    AdaptWhiteBalance(own, target, path, developsRaw, outcome)
                End If
            End If
            If chosen Is Nothing Then
                Dim tableOrderBefore = target.EffectiveProfileTableOrder()
                target.CopyPixelAdjustmentsFrom(own)
                target.SettleProfileTableOrder(tableOrderBefore, look)
            Else
                AdjustmentEntries.Apply(target, own, chosen)
            End If
            Return outcome
        End Function

        ''' <summary>Der Look kommt UEBER die Bildanpassungen von <paramref name="target"/>, nur mit
        ''' den Reglern, die er setzt (ImageAdjustments.MergeNonDefaultPixelAdjustmentsFrom): Stapel
        ''' und Export. Ein Regler auf dem Startwert der Quelle ist keiner davon, das Ziel behaelt
        ''' dort seinen, ohne Bearbeitung also den eigenen Startwert.</summary>
        ''' <param name="path">Die Datei des Ziels oder der Schluessel einer Variante.</param>
        ''' <param name="developsRaw">Wie bei <see cref="Replace"/>.</param>
        Public Shared Function Overlay(target As ImageAdjustments, look As ImageAdjustments, path As String,
                                       Optional developsRaw As Boolean = True) As AdjustmentTransferOutcome
            Dim outcome As New AdjustmentTransferOutcome()
            If target Is Nothing OrElse look Is Nothing Then Return outcome
            Dim tableOrderBefore = target.EffectiveProfileTableOrder()
            If look.StartValueFields Is Nothing Then
                target.MergeNonDefaultPixelAdjustmentsFrom(look)
                target.SettleProfileTableOrder(tableOrderBefore, look)
                Return outcome
            End If
            Dim own = look.Clone()
            SetStartValues(own, New ImageAdjustments())
            Dim setsExposure = own.ExposureOnStartValue AndAlso own.Exposure <> 0.0F
            If setsExposure AndAlso developsRaw Then
                RaiseExposureFrom(own, StartValuesOf(path, target.NegativeEnabled, target.ChdkDevelopmentVersion, target.CameraProfile))
            End If
            Dim setsWhiteBalance = own.SetsWhiteBalance OrElse Not CaptureWhiteBalanceService.IsWhiteBalanceUntouched(own)
            AdaptWhiteBalance(own, target, path, developsRaw, outcome)
            target.MergeNonDefaultPixelAdjustmentsFrom(own)
            If setsExposure AndAlso own.Exposure = 0.0F Then
                ' Startwert und Preset heben sich auf: die Null ist gemeint und kein Neutralwert.
                target.Exposure = 0.0F
                target.ExposureShapeVersion = 0
                target.ToneRuleVersion = 0
            End If
            If setsWhiteBalance AndAlso Not outcome.WhiteBalanceDropped Then
                ' Der Weissabgleich ist EINE Angabe (AdjustmentEntries): eine Null darin ist gemeint und darf
                ' nicht als Neutralwert uebergangen werden, sonst bliebe die halbe des Ziels stehen. Nur eine
                ' Toenung heisst Temperatur der Aufnahme mit dieser Toenung, lauter Nullen "Wie Aufnahme".
                target.WhiteBalanceKelvin = own.WhiteBalanceKelvin
                target.WhiteBalanceKelvinTint = own.WhiteBalanceKelvinTint
                target.Temperature = own.Temperature
                target.Tint = own.Tint
            End If
            target.SettleProfileTableOrder(tableOrderBefore, look)
            Return outcome
        End Function

        ''' <summary>Macht aus einem XMP-Preset oder einem eingebauten Look den ganzen Look fuer ein Bild, wie der Editor ihn
        ''' setzt: Regler, die das Preset nicht nennt, stehen auf dem Startwert der Aufnahme, die
        ''' Belichtung kommt auf ihn obendrauf, der Weissabgleich steht in der Form des Bildes. Dieselben
        ''' Werte, die <see cref="Overlay"/> einem Bild ohne Bearbeitung gibt.</summary>
        ''' <param name="look">Aus XmpPresetService.LoadBatchLook oder ImageAdjustments.CreateBuiltInLook;
        ''' wird veraendert.</param>
        ''' <param name="target">Das Rezept des Bildes, nur gelesen.</param>
        ''' <param name="start">Die Startwerte des Bildes (<see cref="StartValuesOf"/>), nur gelesen.</param>
        Public Shared Sub FitPresetToImage(look As ImageAdjustments, target As ImageAdjustments, start As ImageAdjustments)
            If look Is Nothing OrElse target Is Nothing OrElse start Is Nothing Then Return
            RaiseExposureFrom(look, start, unsetToo:=True)
            Dim neutral As New ImageAdjustments()
            look.StartValueFields = StartFields.Where(
                Function(name) name <> NameOf(ImageAdjustments.Exposure) AndAlso
                               Equals(StartProperties(name).GetValue(look), StartProperties(name).GetValue(neutral))).ToList()
            SetStartValues(look, start)
            look.StartValueFields = New List(Of String)()
            ' Der Editor hat den Weisspunkt der Aufnahme beim Oeffnen eingetragen; hier wird keiner gesucht.
            AdaptWhiteBalance(look, target, Nothing, developsRaw:=False, New AdjustmentTransferOutcome())
        End Sub

        ''' <summary>Die Belichtung eines NEUEN Rezepts aus einer fremden Entwicklung (Beistelldatei,
        ''' Katalog; RawSidecarService.ApplyImportedRecipeStart), nach derselben Regel wie bei einem
        ''' XMP-Preset: sie kommt auf den Startwert der Aufnahme obendrauf. Genau einmal je Rezept, der
        ''' Import legt nur an, wo keines ist.</summary>
        ''' <param name="look">Die gelesene Entwicklung; wird veraendert.</param>
        ''' <param name="sourceXmp">Ihr Text. Nennt er in einer eigenen Feldliste die Belichtung
        ''' (XmpPresetWriter), ist sie schon der Reglerstand und bleibt.</param>
        Friend Shared Sub RaiseExposureOfImport(look As ImageAdjustments, path As String, sourceXmp As String)
            Dim ownFields = XmpPresetService.PresetFieldsFromText(If(sourceXmp, ""))
            If ownFields IsNot Nothing AndAlso ownFields.Contains(NameOf(ImageAdjustments.Exposure)) Then Return
            RaiseExposureFrom(look, StartValuesOf(path, look.NegativeEnabled, look.ChdkDevelopmentVersion, look.CameraProfile), unsetToo:=True)
        End Sub

        ''' <summary>Setzt die Belichtung eines XMP-Presets auf den Startwert der Aufnahme obendrauf,
        ''' begrenzt auf den Bereich des Reglers, in der aktuellen Fassung.</summary>
        ''' <param name="unsetToo">Auch ohne Belichtung in der Quelle: dann ist es der Startwert selbst.</param>
        Private Shared Sub RaiseExposureFrom(look As ImageAdjustments, start As ImageAdjustments, Optional unsetToo As Boolean = False)
            If start.Exposure = 0.0F OrElse (look.Exposure = 0.0F AndAlso Not unsetToo) Then Return
            Dim named = look.Exposure <> 0.0F
            Dim toneRuleMattered = look.ToneRuleMatters()
            Dim limit = CSng(ImageAdjustments.ExposurePointsPerStop * 5.0)
            look.Exposure = Math.Max(-limit, Math.Min(limit, start.Exposure + look.Exposure))
            look.ExposureShapeVersion = If(Not look.ExposureShapeMatters(), 0,
                                           If(named, ImageAdjustments.CurrentExposureShapeVersion, start.ExposureShapeVersion))
            If Not look.ToneRuleMatters() Then
                look.ToneRuleVersion = 0
            ElseIf Not toneRuleMattered Then
                look.ToneRuleVersion = ImageAdjustments.CurrentToneRuleVersion
            End If
        End Sub

        Private Shared Function Includes(entries As IEnumerable(Of AdjustmentEntry), field As String) As Boolean
            Return entries.Any(Function(e) e.Fields.Contains(field))
        End Function

        ''' <summary>Setzt die vermerkten Regler des Looks auf <paramref name="start"/>, mit den
        ''' Fassungen, die an ihnen haengen.</summary>
        Private Shared Sub SetStartValues(look As ImageAdjustments, start As ImageAdjustments)
            Dim toneRuleMattered = look.ToneRuleMatters()
            Dim edgeMattered = look.TransparentEdgeMatters()
            For Each name In look.StartValueFields
                Dim p As Reflection.PropertyInfo = Nothing
                ' Ein Name aus einer neueren Fassung oder von Hand: uebergehen.
                If name Is Nothing OrElse Not StartProperties.TryGetValue(name, p) Then Continue For
                p.SetValue(look, p.GetValue(start))
                Select Case name
                    Case NameOf(ImageAdjustments.Exposure)
                        look.ExposureShapeVersion = start.ExposureShapeVersion
                    Case NameOf(ImageAdjustments.Sharpness)
                        look.SharpenNoiseThreshold = start.SharpenNoiseThreshold
                        look.SharpenNoiseThresholdModel = start.SharpenNoiseThresholdModel
                    Case NameOf(ImageAdjustments.ColorNoiseReduction)
                        look.ColorNoiseModel = start.ColorNoiseModel
                End Select
            Next
            ' Die Tonfassung haengt an Belichtung und Lichtern zusammen.
            If Not look.ToneRuleMatters() Then
                look.ToneRuleVersion = 0
            ElseIf Not toneRuleMattered Then
                look.ToneRuleVersion = ImageAdjustments.CurrentToneRuleVersion
            End If
            ' Ebenso die Fassung der Raender zur Transparenz, an Schaerfe und Rauschminderung.
            If Not look.TransparentEdgeMatters() Then
                look.TransparentEdgeModel = 0
            ElseIf Not edgeMattered Then
                look.TransparentEdgeModel = ImageAdjustments.CurrentTransparentEdgeModel
            End If
        End Sub

        ''' <summary>Bringt den Weissabgleich des Looks in die Form des Ziels. Traegt eine RAW noch
        ''' keinen Aufnahme-Weisspunkt im Rezept, wird er dafuer eingetragen, wie beim Oeffnen im
        ''' Editor (CaptureWhiteBalanceService.EnsureAnchor).</summary>
        Private Shared Sub AdaptWhiteBalance(look As ImageAdjustments, target As ImageAdjustments, path As String,
                                             developsRaw As Boolean, outcome As AdjustmentTransferOutcome)
            Dim absolute = look.WhiteBalanceKelvin <> 0.0 OrElse look.WhiteBalanceKelvinTint <> 0.0
            Dim relative = Not absolute AndAlso (look.Temperature <> 0.0F OrElse look.Tint <> 0.0F)
            If Not absolute AndAlso Not relative Then Return
            If Not TakesKelvin(target, path, developsRaw) Then
                If absolute AndAlso look.KelvinHasRelativeForm Then
                    look.WhiteBalanceKelvin = 0.0 : look.WhiteBalanceKelvinTint = 0.0
                ElseIf absolute Then
                    ' Ein relativer Rest daneben wirkte in der Quelle nicht (Kelvin gewinnt).
                    look.WhiteBalanceKelvin = 0.0 : look.WhiteBalanceKelvinTint = 0.0
                    look.Temperature = 0.0F : look.Tint = 0.0F
                    outcome.WhiteBalanceDropped = True
                End If
                Return
            End If
            If relative Then
                If look.Temperature = 0.0F Then
                    look.WhiteBalanceKelvinTint = look.Tint
                Else
                    look.WhiteBalanceKelvin = WhiteBalanceAdaptation.MiredShiftToKelvin(
                        WhiteBalanceAdaptation.CaptureKelvinOf(target.WhiteBalanceAnchorX, target.WhiteBalanceAnchorY), look.Temperature)
                    look.WhiteBalanceKelvinTint = Math.Max(-150.0, Math.Min(150.0,
                        WhiteBalanceAdaptation.CaptureTintOf(target.WhiteBalanceAnchorX, target.WhiteBalanceAnchorY) + look.Tint))
                End If
            End If
            look.Temperature = 0.0F
            look.Tint = 0.0F
        End Sub

        ''' <summary>Rechnet das Ziel mit Kelvin und Toenung (EditorViewModel.HasAbsoluteWhiteBalance)?</summary>
        Private Shared Function TakesKelvin(target As ImageAdjustments, path As String, developsRaw As Boolean) As Boolean
            If target.WhiteBalanceAnchorX > 0.0 AndAlso target.WhiteBalanceAnchorY > 0.0 Then Return target.WhiteBalanceModel >= 2
            If Not developsRaw OrElse String.IsNullOrWhiteSpace(path) Then Return False
            Dim file = VariantKey.FileOf(path)
            Return RawPreviewService.IsSupportedRaw(file) AndAlso CaptureWhiteBalanceService.EnsureAnchor(target, file)
        End Function
    End Class

End Namespace
