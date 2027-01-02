Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Wasserzeichen-Vorlagen: was das Werkzeug im Editor und "Wasserzeichen verwalten"
    ''' (WatermarkManagerViewModel) gemeinsam haben. Die Verwaltung zeigt dieselben Bedienfelder wie der
    ''' Editor und haengt sie dafuer an eine eigene Instanz OHNE Bild, die Werkbank: gearbeitet wird in
    ''' den Puffern, die auch ein noch nicht gesetztes Wasserzeichen im Editor benutzt. Es entsteht dort
    ''' nie ein Objekt, kein Rendern und kein Schritt im Verlauf.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Die Bildgroesse, auf die sich Abstaende und Masse der Werkbank beziehen; im Editor
        ''' leer, dort gilt das geoeffnete Bild.</summary>
        Private _watermarkBenchSize As Avalonia.PixelSize?

        Private _reloadingWatermarkPresets As Boolean

        ''' <summary>Ist diese Instanz die Werkbank der Vorlagenverwaltung? Steht von Anfang an fest.
        ''' Die Bedienfelder blenden dann aus, was die Verwaltung selbst traegt (Vorlage, Name, Speichern,
        ''' Löschen) und was eine Vorlage nicht speichert (Ausrichtung, Pfad).</summary>
        Public ReadOnly Property IsWatermarkBench As Boolean
            Get
                Return _watermarkBenchSize.HasValue
            End Get
        End Property

        Friend Shared Function CreateWatermarkBench(imageSize As Avalonia.PixelSize) As EditorViewModel
            Dim bench As New EditorViewModel(Nothing)
            bench._watermarkBenchSize = imageSize
            bench._suppressUndoCapture = True
            ' Am Setter vorbei: der Werkzeugwechsel dort stellt auch gemeinsame Anzeigen um.
            bench._currentTool = EditorTool.Text
            bench._armedInsertKind = "Watermark"
            bench.PendingInsertKind = "Watermark"
            Return bench
        End Function

        ''' <summary>Stellt die Werkbank auf die Vorgaben eines neuen Wasserzeichens, dieselben wie
        ''' beim Werkzeug im Editor.</summary>
        Friend Sub ResetWatermarkBench(imageSize As Avalonia.PixelSize)
            _watermarkBenchSize = imageSize
            PendingInsertKind = ""
            PendingInsertKind = "Watermark"
        End Sub

        Friend Sub LoadWatermarkBench(preset As WatermarkPresetSettings, imageSize As Avalonia.PixelSize)
            _watermarkBenchSize = imageSize
            _annotationLockAspect = preset Is Nothing OrElse preset.LockAspect
            Me.RaisePropertyChanged(NameOf(AnnotationLockAspect))
            Me.RaisePropertyChanged(NameOf(DisplayImageWidthPixels))
            Me.RaisePropertyChanged(NameOf(DisplayImageHeightPixels))
            ' Erst die Grenzen, dann die Werte: ein Regler mit den Grenzen der vorigen Bildgroesse klemmt
            ' den neuen Wert und schreibt ihn zurueck.
            RaiseAnnotationSizeChanged()
            ApplyWatermarkPreset(preset)
            RaiseAnnotationSizeChanged()
            RaiseFillGroupActiveChanged()
            Me.RaisePropertyChanged(NameOf(AnnotationFillEnabled))
            Me.RaisePropertyChanged(NameOf(AnnotationStrokeEnabled))
        End Sub

        ''' <summary>Der Stand der Bedienelemente als Vorlage, ohne Namen.</summary>
        Friend Function CaptureWatermarkPreset() As WatermarkPresetSettings
            Dim captured As New WatermarkPresetSettings()
            CaptureWatermarkPresetInto(captured)
            Return captured
        End Function

        ''' <summary>Schreibt den Stand der Bedienelemente in eine Vorlage. Die eine Feldliste fuer
        ''' "Speichern" im Werkzeug und fuer die Verwaltung; Name, Id und fremde Felder bleiben.</summary>
        Private Sub CaptureWatermarkPresetInto(target As WatermarkPresetSettings)
            target.Text = If(_annotationText, "")
            target.ImagePath = If(_watermarkImagePath, "")
            target.OffsetXPixels = AnnotationXPixels
            target.OffsetYPixels = AnnotationYPixels
            target.WidthPixels = AnnotationWidthPixels
            target.HeightPixels = AnnotationHeightPixels
            target.Anchor = NormalizeAnnotationAnchor(_annotationAnchor)
            target.LockAspect = _annotationLockAspect
            target.RotationDegrees = _annotationRotation
            target.Opacity = _annotationOpacity
            target.FontFamily = _annotationFontFamily
            target.FontSizePixels = _annotationFontSize
            target.FillColor = _annotationFillColor
            target.StrokeColor = _annotationStrokeColor
            target.StrokeWidth = _annotationStrokeWidth
            target.FillKind = _annotationFillKind
            target.FillColor2 = _annotationFillColor2
            target.GradientAngleDegrees = _annotationGradientAngle
            target.GradientInverted = _annotationGradientInverted
            target.GradientStops = _annotationGradientStops
            target.GradientScalePercent = _annotationGradientScale
            target.GradientOffsetXPercent = _annotationGradientOffsetX
            target.GradientOffsetYPercent = _annotationGradientOffsetY
            target.GradientRepeat = _annotationGradientRepeat
            target.BlendMode = _annotationBlendMode
            target.BlendIncludesStroke = _annotationBlendIncludesStroke
            target.StrokePosition = _annotationStrokePosition
            target.StrokeHardness = _annotationStrokeHardness
            target.StrokeCorners = _annotationStrokeCorners
            target.Bold = _annotationBold
            target.Italic = _annotationItalic
            target.AllCaps = _annotationAllCaps
            target.LetterSpacingPercent = _annotationLetterSpacingPercent
            target.LineSpacingPercent = _annotationLineSpacingPercent
            target.FlipHorizontal = _annotationFlipH
            target.FlipVertical = _annotationFlipV
            target.ShadowEnabled = _annotationShadowEnabled
            target.ShadowOffsetXPercent = _annotationShadowOffsetX
            target.ShadowOffsetYPercent = _annotationShadowOffsetY
            target.ShadowBlur = _annotationShadowBlur
            target.ShadowStrength = _annotationShadowStrength
            target.ShadowColor = _annotationShadowColor
            target.ShadowRounded = _annotationShadowRounded
            target.ShadowCornerRadiusPercent = _annotationShadowCornerRadius
            target.ShadowSizePercent = _annotationShadowSize
            target.GlowEnabled = _annotationGlowEnabled
            target.GlowBlur = _annotationGlowBlur
            target.GlowStrength = _annotationGlowStrength
            target.GlowColor = _annotationGlowColor
            target.ShadowPlacement = _annotationShadowPlacement
            target.GlowPlacement = _annotationGlowPlacement
        End Sub

        ''' <summary>Der ungedrehte Rahmen des Wasserzeichens auf der Werkbank in Prozent des Bilds.</summary>
        Friend Function GetWatermarkBenchRectPercent() As Avalonia.Rect
            Dim origin = ComputeAnnotationOriginPercent("Watermark", _annotationXPercent, _annotationYPercent,
                                                        _annotationWidthPercent, _annotationHeightPercent, _annotationAnchor)
            Return New Avalonia.Rect(origin.X, origin.Y, _annotationWidthPercent, _annotationHeightPercent)
        End Function

        ''' <summary>Wo im Rahmen die Zeichen stehen, wie <see cref="GetSelectedTextInkPercent"/> fuer ein
        ''' markiertes Objekt; Nothing bei einem Bild.</summary>
        Friend Function GetWatermarkBenchInkPercent() As Avalonia.Rect?
            Return MeasureStoredTextInkPercent(GalleryViewModel.CreateWatermarkAnnotation(CaptureWatermarkPreset()), allowRotated:=True)
        End Function

        ''' <summary>Liest die Vorlagen neu, nachdem die Verwaltung sie geaendert hat. Die gewaehlte
        ''' Vorlage bleibt gewaehlt, auch unter neuem Namen; angewendet wird nichts, ein gesetztes
        ''' Wasserzeichen und die Bedienelemente behalten ihren Stand.</summary>
        Friend Sub ReloadWatermarkPresets()
            Dim selectedId = _watermarkPresets.FirstOrDefault(
                Function(p) String.Equals(p.Name, _selectedWatermarkPresetName, StringComparison.OrdinalIgnoreCase))?.Id
            Dim previousName = _selectedWatermarkPresetName
            _reloadingWatermarkPresets = True
            Try
                LoadWatermarkPresets()
                Dim current = If(selectedId Is Nothing, Nothing, _watermarkPresets.FirstOrDefault(Function(p) p.Id = selectedId))
                _selectedWatermarkPresetName = If(current?.Name, "")
                ' Ein getippter, noch nicht gespeicherter Name bleibt stehen.
                If String.Equals(_watermarkPresetNameDraft, previousName, StringComparison.Ordinal) Then
                    _watermarkPresetNameDraft = _selectedWatermarkPresetName
                    Me.RaisePropertyChanged(NameOf(WatermarkPresetNameDraft))
                End If
            Finally
                _reloadingWatermarkPresets = False
            End Try
            Me.RaisePropertyChanged(NameOf(SelectedWatermarkPresetName))
        End Sub

    End Class

End Namespace
