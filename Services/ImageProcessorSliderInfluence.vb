Imports System
Imports System.Linq
Imports System.Threading
Imports SkiaSharp

Namespace Services

    ''' <summary>Welcher Regler gezeigt wird (Farbmischer, Farbgradierung oder Mitteltoene), und sein
    ''' Gewicht je Bildpunkt. Das Gewicht kommt aus den Groessen, mit denen die Punktkette den Regler anwendet;
    ''' hier wird es nur auf 0 bis 1 bezogen (1 ist die staerkste Stelle dieses Reglers).</summary>
    Friend NotInheritable Class SliderInfluence

        Friend Enum InfluencePart
            MixerHue
            MixerSaturation
            MixerLuminance
            GradeColor
            GradeLuminance
            Midtones
        End Enum

        Public ReadOnly Part As InfluencePart
        ''' <summary>Band 0 (Rot) bis 7 (Magenta), oder Zone 0 Tiefen, 1 Mitten, 2 Lichter, 3 Global;
        ''' bei den Mitteltoenen ohne Bedeutung.</summary>
        Public ReadOnly Index As Integer

        ''' <summary>Bandwert der Kette bei vollem Gewicht.</summary>
        Private _fullShift As Single
        ''' <summary>Zonentabelle der Kette und ihr groesster Betrag.</summary>
        Private _zoneTable As Single()
        Private _zonePeak As Single
        ''' <summary>Blenden, die die Mitteltoene in der Mitte ihrer Glocke anlegen.</summary>
        Private _midtonesFullStops As Double

        Public Sub New(part As InfluencePart, index As Integer)
            Me.Part = part
            Me.Index = index
        End Sub

        Public ReadOnly Property IsMixer As Boolean
            Get
                Return Part <= InfluencePart.MixerLuminance
            End Get
        End Property

        Public Sub UseBandValue(fullShift As Single)
            _fullShift = fullShift
        End Sub

        Public Sub UseZoneTable(table As Single())
            _zoneTable = table
            _zonePeak = table.Max(Function(v) Math.Abs(v))
        End Sub

        Public Sub UseMidtones(fullStops As Double)
            _midtonesFullStops = fullStops
        End Sub

        ''' <summary>Das Gewicht der Mitteltoene aus der Verstaerkung, die die Kette an diesem Bildpunkt
        ''' angelegt hat (MidtonesGainAt); 0, wo sie keine gerechnet hat.</summary>
        Public Function MidtonesWeight(gain As Single) As Single
            If _midtonesFullStops = 0.0 OrElse Single.IsNaN(gain) OrElse gain <= 0.0F Then Return 0.0F
            Return CSng(Math.Max(0.0, Math.Min(1.0, Math.Log(gain, 2.0) / _midtonesFullStops)))
        End Function

        ''' <summary>Das Gewicht im Farbmischer, aus den drei schon mit ihrem Tor gewichteten
        ''' Verschiebungen dieses Bildpunkts.</summary>
        Public Function MixerWeight(hue As Single, saturation As Single, luminance As Single) As Single
            If Not IsMixer OrElse _fullShift = 0.0F Then Return 0.0F
            Dim shift = If(Part = InfluencePart.MixerHue, hue, If(Part = InfluencePart.MixerSaturation, saturation, luminance))
            Return Math.Max(0.0F, Math.Min(1.0F, shift / _fullShift))
        End Function

        ''' <summary>Das Zonengewicht der Farbgradierung an der Helligkeit <paramref name="luma"/>;
        ''' <paramref name="current"/> unveraendert, wenn ein Regler des Farbmischers gezeigt wird.</summary>
        Public Function GradeWeight(luma As Single, current As Single) As Single
            If IsMixer Then Return current
            If _zonePeak <= 0.0F Then Return 0.0F
            Return Math.Max(0.0F, Math.Min(1.0F, Math.Abs(ImageProcessor.SampleGradeWeight(_zoneTable, luma)) / _zonePeak))
        End Function

    End Class

    Partial Public Class ImageProcessor

        ' WO EIN REGLER WIRKT, als Graubild: hell, wo er voll greift, schwarz, wo er nichts tut.
        '
        ' NICHTS IST NACHGEBAUT. Dieselbe Punktkette laeuft mit demselben Rezept auf demselben
        ' Ausgangsbild, nur steht in ihrem Ergebnis statt der Farbe das Gewicht, das sie an diesem
        ' Bildpunkt gerade angelegt hat (PointOpChain.Influence). Band, Fuehrungsfarbe, Tore, Fassung
        ' des Farbmischers und Zonentabellen sind damit immer die der Wirkung.
        '
        ' AUF DEM PROZESSOR, auch wenn die Karte die Vorschau rechnet: beide Wege liefern dasselbe
        ' Bild, und die Ansicht entsteht einmal je Tastendruck, nicht je Schritt am Regler. Der Wert des
        ' gezeigten Reglers steckt nicht darin.

        Private Shared ReadOnly InfluenceBands As String() = {"Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"}
        Private Shared ReadOnly InfluenceZones As String() = {"Shadow", "Midtone", "Highlight", "Global"}

        ''' <summary>Der Regler zu einem Namen aus dem XAML (AltPreview.Target): MixerHue,
        ''' MixerSaturation, MixerLuminance am Band <paramref name="band"/>, GradeShadowColor bis
        ''' GradeGlobalLuminance, oder Midtones. Nothing fuer jeden anderen Namen.</summary>
        Friend Shared Function SliderInfluenceFor(target As String, band As String) As SliderInfluence
            If String.IsNullOrEmpty(target) Then Return Nothing
            Dim part As SliderInfluence.InfluencePart
            If String.Equals(target, NameOf(ImageAdjustments.Midtones), StringComparison.Ordinal) Then
                Return New SliderInfluence(SliderInfluence.InfluencePart.Midtones, 0)
            End If
            If target.StartsWith("Mixer", StringComparison.Ordinal) Then
                Dim bandIndex = Array.IndexOf(InfluenceBands, band)
                If bandIndex < 0 OrElse Not [Enum].TryParse(target, part) Then Return Nothing
                Return New SliderInfluence(part, bandIndex)
            End If
            For zone = 0 To InfluenceZones.Length - 1
                Dim prefix = "Grade" & InfluenceZones(zone)
                If target.StartsWith(prefix, StringComparison.Ordinal) AndAlso
                   [Enum].TryParse("Grade" & target.Substring(prefix.Length), part) Then Return New SliderInfluence(part, zone)
            Next
            Return Nothing
        End Function

        ''' <summary>Das Rezept der Ansicht: alles wie eingestellt, aber von Farbmischer bzw.
        ''' Farbgradierung nur der gezeigte Regler, auf einem festen Ausschlag, ebenso die Mitteltoene. So zeigt sie auch einen
        ''' Regler auf 0, und die Nachbarn mischen sich nicht ein.
        ''' <paramref name="mixerVersion"/> ist die Fassung, die der erste Zug am Farbmischer bekaeme.</summary>
        Private Shared Function InfluenceRecipe(adj As ImageAdjustments, influence As SliderInfluence, mixerVersion As Integer) As ImageAdjustments
            Const probeValue As Single = 50.0F
            Dim recipe = adj.Clone()
            Dim setValue = Sub(name As String, value As Single) GetType(ImageAdjustments).GetProperty(name).SetValue(recipe, value)
            If influence.Part = SliderInfluence.InfluencePart.Midtones Then
                ' Ihr Gewicht haengt an der Lage nach den Tiefen und nicht an der eigenen Stellung; die
                ' Fassung ist die des Rezepts, ohne Wirkung die, die der erste Zug bekaeme.
                recipe.MidtonesVersion = ImageAdjustments.MidtonesVersionOnOpen(adj)
                recipe.Midtones = 1.0
            ElseIf influence.IsMixer Then
                For Each band In InfluenceBands
                    setValue(band & "Hue", 0.0F) : setValue(band & "Saturation", 0.0F) : setValue(band & "Luminance", 0.0F)
                Next
                setValue(InfluenceBands(influence.Index) & influence.Part.ToString().Substring("Mixer".Length), probeValue)
                recipe.MixerVersion = mixerVersion
            Else
                Dim shown = "ColorGrade" & InfluenceZones(influence.Index) & "Luminance"
                ' Die Helligkeit hat nach oben und unten eigene Kurven: gezeigt wird die Richtung, in der
                ' der Regler steht.
                Dim darkens = CSng(GetType(ImageAdjustments).GetProperty(shown).GetValue(adj)) < 0.0F
                For Each zone In InfluenceZones
                    setValue("ColorGrade" & zone & "Saturation", 0.0F) : setValue("ColorGrade" & zone & "Luminance", 0.0F)
                Next
                If influence.Part = SliderInfluence.InfluencePart.GradeColor Then
                    setValue("ColorGrade" & InfluenceZones(influence.Index) & "Saturation", probeValue)
                Else
                    setValue(shown, If(darkens, -probeValue, probeValue))
                End If
            End If
            Return recipe
        End Function

        ''' <summary>Name der Ansicht: gleich, solange sich an ihr nichts aendert. Ein Zug am gezeigten
        ''' Regler aendert sie nicht.</summary>
        Friend Shared Function SliderInfluenceKey(source As SKBitmap, adj As ImageAdjustments, influence As SliderInfluence,
                                                  mixerVersion As Integer) As String
            Return $"{SourceIdentity(source)}|{Interlocked.Read(_baseSourceStamp)}|{influence.Part}|{influence.Index}|" &
                   ComputeToneCacheKey(InfluenceRecipe(adj, influence, mixerVersion))
        End Function

        ''' <summary>Die Ansicht zu <paramref name="influence"/> in Groesse und Lage der Szene, oder
        ''' Nothing, wenn die Anpassungen des Fotos ausgeblendet sind.</summary>
        Friend Shared Function RenderSliderInfluence(source As SKBitmap, adj As ImageAdjustments, influence As SliderInfluence,
                                                     mixerVersion As Integer) As SKBitmap
            If source Is Nothing OrElse adj Is Nothing OrElse influence Is Nothing OrElse adj.GlobalAdjustmentsHidden Then Return Nothing
            Dim recipe = InfluenceRecipe(adj, influence, mixerVersion)
            Dim processed = RenderBeforePointChain(source, recipe, Interlocked.Read(_baseSourceStamp), ComputeColorNoiseCacheKey(recipe))
            If processed Is Nothing Then Return Nothing
            Dim owned = True
            Try
                ' Die Lichtquellen rechnen vor der Kette, ausser beim Filmnegativ (ApplyPointChainStageCore).
                If HasActiveLightSources(recipe) AndAlso Not recipe.NegativeEnabled Then processed = ApplyLightingStage(processed, recipe, owned)
                Dim chain = BuildPointOpChain(recipe, processed)
                If influence.Part = SliderInfluence.InfluencePart.Midtones Then
                    If chain.MidtonesParameters Is Nothing Then Return Nothing
                    influence.UseMidtones(chain.MidtonesStops * chain.MidtonesParameters.Peak)
                ElseIf influence.IsMixer Then
                    Dim hue, saturation, luminance As Single
                    GetHslBandValues(influence.Index, chain.Hsl, hue, saturation, luminance)
                    influence.UseBandValue(hue + saturation + luminance)
                Else
                    influence.UseZoneTable(If(influence.Part = SliderInfluence.InfluencePart.GradeLuminance, chain.SplitLumTable,
                                              {chain.SplitShadowTable, GradeMid, chain.SplitHighTable, GradeGlobal}(influence.Index)))
                End If
                chain.Influence = influence
                Dim view = RunPointOpChain(processed, chain)
                If Object.ReferenceEquals(view, processed) Then Return Nothing
                If Not SelectionScopeIsEnabled(recipe) Then Return view
                ' Mit einer Auswahl wirkt der Regler nur in ihr.
                Using view
                    Using scopeMask = BuildSelectionScopeMask(recipe, view.Width, view.Height)
                        Dim black = New SKBitmap(view.Width, view.Height, view.ColorType, view.AlphaType)
                        black.Erase(SKColors.Black)
                        If scopeMask Is Nothing Then Return black
                        Using black
                            Return CompositeSelectionScoped(black, view, scopeMask)
                        End Using
                    End Using
                End Using
            Finally
                DropDeep(processed)
                processed.Dispose()
            End Try
        End Function

    End Class

End Namespace
