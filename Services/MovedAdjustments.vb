Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Reflection

Namespace Services

    ''' <summary>
    ''' Uebertraegt nur die BEWEGTEN Regler auf ein weiteres Ziel, wenn mehrere Objekte markiert sind: die
    ''' Regler zeigen eines von ihnen, und jedes andere behaelt, was niemand angefasst hat.
    '''
    ''' WAS ZUSAMMENGEHOERT, GEHT ZUSAMMEN: ein Band des Farbmischers, ein Farbrad, der Kanalmixer, das
    ''' Filmnegativ und eine Kelvin-Zahl mit ihrer Toenung. Welche Felder das sind, sagt dieselbe Tabelle
    ''' wie beim Einfuegen mit Auswahl (AdjustmentEntries).
    '''
    ''' DIE FASSUNGEN WANDERN NICHT MIT. Was im Ziel zu Beginn schon wirkte, rechnet dort weiter wie
    ''' bisher; was durch den Zug neu dazukommt, bekommt die aktuelle Fassung
    ''' (ImageAdjustments.AdoptImageRecipeVersions).
    ''' </summary>
    Friend NotInheritable Class MovedAdjustments

        Private Sub New()
        End Sub

        Private Shared ReadOnly _properties As Dictionary(Of String, PropertyInfo) =
            ImageAdjustments.PixelAdjustmentProperties().ToDictionary(Function(p) p.Name, StringComparer.Ordinal)

        Private Shared ReadOnly _unitOfField As Dictionary(Of String, String()) = BuildUnits()

        Private Shared Function BuildUnits() As Dictionary(Of String, String())
            Dim result As New Dictionary(Of String, String())(StringComparer.Ordinal)
            For Each entry In AdjustmentEntries.All
                If Not {"hsl", "color-grading", "channel-mixer", "film-negative"}.Contains(entry.GroupKey) Then Continue For
                Dim fields = entry.Fields.Where(Function(f) _properties.ContainsKey(f) AndAlso Not IsVersionField(f)).ToArray()
                For Each field In fields
                    result(field) = fields
                Next
            Next
            ' Eine Kelvin-Zahl gilt nur mit ihrer Toenung und loest den relativen Versatz ab. Der Versatz
            ' selbst sind zwei Regler fuer sich.
            Dim kelvin = {NameOf(ImageAdjustments.WhiteBalanceKelvin), NameOf(ImageAdjustments.WhiteBalanceKelvinTint),
                          NameOf(ImageAdjustments.Temperature), NameOf(ImageAdjustments.Tint)}
            result(kelvin(0)) = kelvin
            result(kelvin(1)) = kelvin
            result(NameOf(ImageAdjustments.FilterPreset)) = {NameOf(ImageAdjustments.FilterPreset), NameOf(ImageAdjustments.FilterStrength)}
            result(NameOf(ImageAdjustments.LutPath)) = {NameOf(ImageAdjustments.LutPath), NameOf(ImageAdjustments.LutStrength)}
            Return result
        End Function

        ''' <summary>Sagt dieses Feld, in welcher Fassung ein Regler rechnet, und nicht, wie er steht? Das
        ''' Modell des Filmnegativs gehoert zum Filmnegativ und wandert mit ihm.</summary>
        Private Shared Function IsVersionField(name As String) As Boolean
            Return name <> NameOf(ImageAdjustments.NegativeModel) AndAlso
                   (name.EndsWith("Version", StringComparison.Ordinal) OrElse name.EndsWith("Model", StringComparison.Ordinal))
        End Function

        ''' <summary>Was zwischen zwei Staenden der Regler bewegt wurde, als Einheiten von Feldern.</summary>
        Public Shared Function UnitsBetween(start As ImageAdjustments, after As ImageAdjustments) As List(Of String())
            Dim result As New List(Of String())()
            Dim taken As New HashSet(Of String)(StringComparer.Ordinal)
            For Each pair In _properties
                If IsVersionField(pair.Key) OrElse Object.Equals(pair.Value.GetValue(start), pair.Value.GetValue(after)) Then Continue For
                Dim unit As String() = Nothing
                If Not _unitOfField.TryGetValue(pair.Key, unit) Then unit = {pair.Key}
                If unit.All(Function(f) taken.Contains(f)) Then Continue For
                taken.UnionWith(unit)
                result.Add(unit)
            Next
            Return result
        End Function

        ''' <summary>Die Werte einer Einheit, zum Merken und Vergleichen.</summary>
        Public Shared Function ValuesOf(source As ImageAdjustments, unit As String()) As Object()
            Dim values = If(source, New ImageAdjustments())
            Return unit.Select(Function(f) _properties(f).GetValue(values)).ToArray()
        End Function

        Public Shared Sub SetValues(target As ImageAdjustments, unit As String(), values As Object())
            For i = 0 To unit.Length - 1
                _properties(unit(i)).SetValue(target, values(i))
            Next
        End Sub

        ''' <summary>Setzt eine bewegte Einheit in <paramref name="target"/>.</summary>
        Public Shared Sub Apply(target As ImageAdjustments, unit As String(), start As ImageAdjustments, after As ImageAdjustments)
            If unit.Length = 1 Then
                Select Case unit(0)
                    Case NameOf(ImageAdjustments.ExtensionSettings)
                        ' Alle Erweiterungen stehen in EINEM Feld, bewegt wurde ein Element von einer.
                        target.ExtensionSettings = MergeExtensions(target.ExtensionSettings, start.ExtensionSettings, after.ExtensionSettings)
                        Return
                    Case NameOf(ImageAdjustments.FilterStrength)
                        ' Die Staerke eines eingebauten Looks steckt in seinen Reglern, und ohne Filter hat
                        ' sie nichts zu bedeuten.
                        Dim name = If(target.FilterPreset, "").Trim()
                        If name.Length = 0 OrElse String.Equals(name, "Keine", StringComparison.OrdinalIgnoreCase) OrElse
                           ImageAdjustments.IsBuiltInLook(name) Then Return
                    Case NameOf(ImageAdjustments.LutStrength)
                        If String.IsNullOrWhiteSpace(target.LutPath) Then Return
                End Select
            End If
            SetValues(target, unit, ValuesOf(after, unit))
            ' Die Kelvin-Zahl rechnet gegen den Aufnahme-Weisspunkt des Bildes.
            If unit.Contains(NameOf(ImageAdjustments.WhiteBalanceKelvin)) Then target.CopyCaptureWhiteBalanceFrom(after)
        End Sub

        ''' <summary>Stellt die Fassungen in <paramref name="target"/> ein, nach dem Stand
        ''' <paramref name="before"/>, den das Ziel vor dem ersten Zug hatte.</summary>
        Public Shared Sub SettleVersions(target As ImageAdjustments, before As ImageAdjustments)
            Dim own = If(before, New ImageAdjustments())
            Dim threshold = target.SharpenNoiseThreshold
            Dim thresholdModel = target.SharpenNoiseThresholdModel
            target.AdoptImageRecipeVersions(own)
            ' Die Rauschschwelle hat keinen Regler: niemand hat sie bewegt.
            target.SharpenNoiseThreshold = threshold
            target.SharpenNoiseThresholdModel = thresholdModel
            ' Am Objekt haengen die Raender an weiteren Reglern.
            target.TransparentEdgeModel = If(target.TransparentEdgeMatters() OrElse target.ObjectFrameMatters(),
                                             If(ImageAdjustments.TransparentEdgeModelOfObject(own), ImageAdjustments.CurrentTransparentEdgeModel), 0)
        End Sub

        ''' <summary>Tragen beide dieselben Werte, gleich in welcher Fassung?</summary>
        Public Shared Function SameValues(a As ImageAdjustments, b As ImageAdjustments) As Boolean
            Return UnitsBetween(If(a, New ImageAdjustments()), If(b, New ImageAdjustments())).Count = 0
        End Function

        ''' <summary>Die Erweiterungen des Ziels mit dem, was sich an denen des Ankers zwischen
        ''' <paramref name="start"/> und <paramref name="after"/> geaendert hat, je Element. Die Reihenfolge des
        ''' Ziels (seine Rechenfolge) bleibt, Neues kommt hinten dran.</summary>
        Private Shared Function MergeExtensions(own As String, start As String, after As String) As String
            Dim result = ExtensionRecipe.Parse(own)
            Dim before = ExtensionRecipe.Parse(start)
            Dim moved = ExtensionRecipe.Parse(after)
            For Each id In before.Concat(moved).Select(Function(e) e.Id).Distinct(StringComparer.Ordinal).ToList()
                Dim definition = ExtensionService.Find(id)
                Dim isThis = Function(e As ExtensionEntry) String.Equals(e.Id, id, StringComparison.Ordinal)
                Dim a = before.FirstOrDefault(isThis)
                Dim b = moved.FirstOrDefault(isThis)
                Dim target = result.FirstOrDefault(isThis)
                If definition Is Nothing Then
                    ' Ohne die Erweiterung sind ihre Vorgaben unbekannt: der Eintrag geht als Ganzes.
                    If a IsNot Nothing AndAlso b IsNot Nothing AndAlso
                       ExtensionRecipe.Serialize({a}) = ExtensionRecipe.Serialize({b}) Then Continue For
                    If target IsNot Nothing Then result.Remove(target)
                    If b IsNot Nothing Then result.Add(b)
                    Continue For
                End If
                Dim neutral = NeutralEntry(definition)
                a = If(a, neutral)
                b = If(b, neutral)
                Dim added = target Is Nothing
                If added Then target = neutral.Clone()
                Dim switched = a.Enabled <> b.Enabled
                If switched Then target.Enabled = b.Enabled
                Dim changed = False
                For Each control In definition.Controls
                    Dim key = control.Key
                    If control.IsColor Then
                        Dim value = ValueOr(b.Colors, key, control.DefaultColor)
                        If String.Equals(value, ValueOr(a.Colors, key, control.DefaultColor), StringComparison.OrdinalIgnoreCase) Then Continue For
                        target.Colors(key) = value
                    ElseIf control.IsCurve Then
                        Dim points = ValueOr(b.Curves, key, control.DefaultCurve)
                        If points.SequenceEqual(ValueOr(a.Curves, key, control.DefaultCurve)) Then Continue For
                        target.Curves(key) = points.ToList()
                    Else
                        Dim value = ValueOr(b.Values, key, control.DefaultValue)
                        If value = ValueOr(a.Values, key, control.DefaultValue) Then Continue For
                        target.Values(key) = value
                    End If
                    changed = True
                Next
                If Not changed AndAlso Not switched Then Continue For
                ' Ein bewegter Regler schaltet die Erweiterung ein, am Ziel wie am Anker.
                If changed AndAlso b.Enabled Then target.Enabled = True
                If added Then result.Add(target)
                If IsNeutral(target, definition) Then result.Remove(target)
            Next
            Return ExtensionRecipe.Serialize(result)
        End Function

        ''' Eine Erweiterung, an der nichts eingestellt ist: aus, alles auf den Vorgaben.
        Private Shared Function NeutralEntry(definition As ExtensionDefinition) As ExtensionEntry
            Dim result As New ExtensionEntry With {.Id = definition.Id, .Version = definition.Version, .Enabled = False}
            For Each control In definition.Controls
                If control.IsColor Then
                    result.Colors(control.Key) = control.DefaultColor
                ElseIf control.IsCurve Then
                    result.Curves(control.Key) = control.DefaultCurve.ToList()
                Else
                    result.Values(control.Key) = control.DefaultValue
                End If
            Next
            Return result
        End Function

        Private Shared Function IsNeutral(entry As ExtensionEntry, definition As ExtensionDefinition) As Boolean
            Return Not entry.Enabled AndAlso definition.Controls.All(
                Function(c)
                    If c.IsColor Then Return String.Equals(ValueOr(entry.Colors, c.Key, c.DefaultColor), c.DefaultColor, StringComparison.OrdinalIgnoreCase)
                    If c.IsCurve Then Return ValueOr(entry.Curves, c.Key, c.DefaultCurve).SequenceEqual(c.DefaultCurve)
                    Return ValueOr(entry.Values, c.Key, c.DefaultValue) = c.DefaultValue
                End Function)
        End Function

        Private Shared Function ValueOr(Of T)(values As IDictionary(Of String, T), key As String, fallback As T) As T
            Dim found As T = Nothing
            Return If(values.TryGetValue(key, found), found, fallback)
        End Function
    End Class

End Namespace
