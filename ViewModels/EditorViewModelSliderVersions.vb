Imports FerrumPix.Services

Namespace ViewModels
    ' DIE FASSUNGEN DER REGLER GEHOEREN DEM REGLERZIEL
    '
    ' Die Felder der Sitzung (_toneRuleVersion bis _transparentEdgeModel) gelten fuer das, was die
    ' Regler gerade bedienen. Bedienen sie ein Objekt, liegen die Fassungen des Bildes hier geparkt,
    ' wie seine Werte in _imagePixelAdjustments. Ein Objekt beginnt mit den aktuellen; wo einer seiner
    ' Regler schon wirkt, gilt die Fassung, die es traegt. So nimmt weder das naechste Objekt noch das
    ' Bild oder eine Maske die Fassungen eines aelteren Objekts mit.
    Partial Public Class EditorViewModel

        ''' <summary>Die Fassungen, die mit einem Regler wandern, als ein Satz.</summary>
        Private Structure SliderVersions
            Public ToneRule As Integer
            Public ContrastPivot As Integer
            Public HighlightsShape As Integer
            Public HighlightsChroma As Integer
            Public ShadowsGain As Integer
            Public Midtones As Integer
            Public Saturation As Integer
            Public WhitesShape As Integer
            Public BlacksShape As Integer
            Public ExposureShape As Integer
            Public ToneRestore As Integer
            Public Mixer As Integer
            Public TransparentEdge As Integer
            Public [Structure] As Integer

            ''' <summary>Der Satz, den eine neue Bearbeitung bekommt.</summary>
            Public Shared Function Current() As SliderVersions
                Return New SliderVersions With {
                    .ToneRule = ImageAdjustments.CurrentToneRuleVersion,
                    .ContrastPivot = ImageAdjustments.CurrentContrastPivotVersion,
                    .HighlightsShape = ImageAdjustments.CurrentHighlightsShapeVersion,
                    .HighlightsChroma = ImageAdjustments.CurrentHighlightsChromaVersion,
                    .ShadowsGain = ImageAdjustments.CurrentShadowsGainVersion,
                    .Midtones = ImageAdjustments.CurrentMidtonesVersion,
                    .Saturation = ImageAdjustments.CurrentSaturationVersion,
                    .WhitesShape = ImageAdjustments.CurrentWhitesShapeVersion,
                    .BlacksShape = ImageAdjustments.CurrentBlacksShapeVersion,
                    .ExposureShape = ImageAdjustments.CurrentExposureShapeVersion,
                    .ToneRestore = ImageAdjustments.CurrentToneRestoreVersion,
                    .Mixer = ImageAdjustments.CurrentMixerVersion,
                    .TransparentEdge = ImageAdjustments.CurrentTransparentEdgeModel,
                    .[Structure] = ImageAdjustments.CurrentStructureVersion}
            End Function

            ''' <summary>Uebernimmt aus einem Rezept jede Fassung, die darin oder in seinen Maskenebenen
            ''' wirkt; die uebrigen bleiben.</summary>
            Public Sub TakeFromImage(recipe As ImageAdjustments)
                ToneRule = If(ImageAdjustments.ToneRuleVersionOfImage(recipe), ToneRule)
                ContrastPivot = If(ImageAdjustments.ContrastPivotVersionOfImage(recipe), ContrastPivot)
                HighlightsShape = If(ImageAdjustments.HighlightsShapeVersionOfImage(recipe), HighlightsShape)
                HighlightsChroma = If(ImageAdjustments.HighlightsChromaVersionOfImage(recipe), HighlightsChroma)
                ShadowsGain = If(ImageAdjustments.ShadowsGainVersionOfImage(recipe), ShadowsGain)
                Midtones = If(ImageAdjustments.MidtonesVersionOfImage(recipe), Midtones)
                Saturation = If(ImageAdjustments.SaturationVersionOfImage(recipe), Saturation)
                WhitesShape = If(ImageAdjustments.WhitesShapeVersionOfImage(recipe), WhitesShape)
                BlacksShape = If(ImageAdjustments.BlacksShapeVersionOfImage(recipe), BlacksShape)
                ExposureShape = If(ImageAdjustments.ExposureShapeVersionOfImage(recipe), ExposureShape)
                ToneRestore = If(ImageAdjustments.ToneRestoreVersionOfImage(recipe), ToneRestore)
                Mixer = If(ImageAdjustments.MixerVersionOfImage(recipe), Mixer)
                TransparentEdge = If(ImageAdjustments.TransparentEdgeModelOfImage(recipe), TransparentEdge)
                [Structure] = If(ImageAdjustments.StructureVersionOfImage(recipe), [Structure])
            End Sub

            ''' <summary>Dasselbe aus den Reglern eines Objekts. <paramref name="recipe"/> ist das ganze
            ''' Rezept mit den Werten des Objekts; seine Maskenebenen gehoeren dem Bild und zaehlen
            ''' nicht.</summary>
            Public Sub TakeFromObject(recipe As ImageAdjustments)
                Dim own = recipe.ExtractPixelAdjustments()
                TakeFromImage(own)
                ' Am Objekt haengen die Raender an weiteren Reglern.
                TransparentEdge = If(ImageAdjustments.TransparentEdgeModelOfObject(own), TransparentEdge)
            End Sub
        End Structure

        ''' <summary>Die Fassungen des BILDES, solange die Regler ein Objekt bedienen.</summary>
        Private _imageSliderVersions As SliderVersions = SliderVersions.Current()

        ''' <summary>Die Fassungen der Sitzung, also des jetzigen Reglerziels.</summary>
        Private Property SessionSliderVersions As SliderVersions
            Get
                Return New SliderVersions With {
                    .ToneRule = _toneRuleVersion,
                    .ContrastPivot = _contrastPivotVersion,
                    .HighlightsShape = _highlightsShapeVersion,
                    .HighlightsChroma = _highlightsChromaVersion,
                    .ShadowsGain = _shadowsGainVersion,
                    .Midtones = _midtonesVersion,
                    .Saturation = _saturationVersion,
                    .WhitesShape = _whitesShapeVersion,
                    .BlacksShape = _blacksShapeVersion,
                    .ExposureShape = _exposureShapeVersion,
                    .ToneRestore = _toneRestoreVersion,
                    .Mixer = _mixerVersion,
                    .TransparentEdge = _transparentEdgeModel,
                    .[Structure] = _structureVersion}
            End Get
            Set(value As SliderVersions)
                _toneRuleVersion = value.ToneRule
                _contrastPivotVersion = value.ContrastPivot
                _highlightsShapeVersion = value.HighlightsShape
                _highlightsChromaVersion = value.HighlightsChroma
                _shadowsGainVersion = value.ShadowsGain
                _midtonesVersion = value.Midtones
                _saturationVersion = value.Saturation
                _whitesShapeVersion = value.WhitesShape
                _blacksShapeVersion = value.BlacksShape
                _exposureShapeVersion = value.ExposureShape
                _toneRestoreVersion = value.ToneRestore
                _mixerVersion = value.Mixer
                _transparentEdgeModel = value.TransparentEdge
                _structureVersion = value.[Structure]
            End Set
        End Property

        ''' <summary>Uebernimmt die Fassungen eines Rezepts, das gerade in die Regler kommt
        ''' (ApplyAdjustments).</summary>
        Private Sub TakeSliderVersions(recipe As ImageAdjustments)
            If IsObjectAdjustModeActive() AndAlso Not _objectAdjustSwapInProgress Then
                ' Rueckgaengig, waehrend die Regler ein Objekt bedienen: der Stand traegt die Werte des
                ' Bildes, dessen Fassungen liegen geparkt. Die des Objekts kommen danach mit seinen Werten.
                _imageSliderVersions.TakeFromImage(recipe)
                Return
            End If
            Dim versions = SessionSliderVersions
            If IsObjectAdjustModeActive() Then versions.TakeFromObject(recipe) Else versions.TakeFromImage(recipe)
            SessionSliderVersions = versions
        End Sub
    End Class
End Namespace
