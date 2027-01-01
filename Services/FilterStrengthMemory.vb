Imports System
Imports System.Collections.Generic
Imports System.Text.Json

Namespace Services

    ''' <summary>DIE GEMERKTE STÄRKE JE FILTER: womit ein Filter beim Anklicken startet
    ''' (AppSettings.FilterStrengths, Schlüssel ist der interne Filtername). Ohne Eintrag gilt die
    ''' Vorgabe (<see cref="ImageAdjustments.DefaultFilterStrength"/>).
    '''
    ''' GESCHRIEBEN WIRD NUR AUS DER BEDIENUNG des Stärkereglers im Editor
    ''' (EditorViewModel.FilterStrengthInput). Gelesen wird beim Filterklick, für die Kacheln und
    ''' als Start der Dialoge für Stapel und Export. Ein Rezept trägt seine Stärke immer selbst.
    '''
    ''' DIE WERTE LIEGEN ROH im Stand der Einstellungen: ein unsinniger Wert oder ein unbekannter Name
    ''' wird beim Lesen übergangen und bleibt in der Datei stehen, statt das ganze Feld zu kosten.</summary>
    Public NotInheritable Class FilterStrengthMemory

        Private Sub New()
        End Sub

        ''' <summary>Die Stärke, mit der dieser Filter startet: die gemerkte, sonst seine Vorgabe.</summary>
        Public Shared Function StartStrength(filterName As String) As Double
            Dim remembered = RememberedStrength(filterName)
            Return If(remembered.HasValue, remembered.Value, CDbl(ImageAdjustments.DefaultFilterStrength(filterName)))
        End Function

        ''' <summary>Die gemerkte Stärke, Nothing ohne brauchbaren Eintrag.</summary>
        Public Shared Function RememberedStrength(filterName As String) As Double?
            If Not IsRealFilter(filterName) Then Return Nothing
            Dim stored = AppSettingsService.Load().FilterStrengths
            Dim raw As JsonElement = Nothing
            If stored Is Nothing OrElse Not stored.TryGetValue(filterName, raw) Then Return Nothing
            Dim number As Double = 0
            If raw.ValueKind <> JsonValueKind.Number OrElse Not raw.TryGetDouble(number) Then Return Nothing
            If Not Double.IsFinite(number) OrElse number > 100 Then Return Nothing
            number = Math.Round(number, MidpointRounding.AwayFromZero)
            If number < 1 Then Return Nothing
            Return number
        End Function

        ''' <summary>Merkt die Stärke, auf ganze Prozent wie in der Anzeige. 0 wird nicht gemerkt, der
        ''' vorige Eintrag bleibt dann stehen; die Vorgabe selbst braucht keinen Eintrag und löscht ihn.</summary>
        ''' <returns>Ob sich der gemerkte Stand geändert hat.</returns>
        Public Shared Function Remember(filterName As String, strength As Double) As Boolean
            If Not IsRealFilter(filterName) OrElse Not Double.IsFinite(strength) Then Return False
            Dim rounded = Math.Round(Math.Max(0, Math.Min(100, strength)), MidpointRounding.AwayFromZero)
            If rounded < 1 Then Return False
            If rounded = ImageAdjustments.DefaultFilterStrength(filterName) Then Return Forget(filterName)
            Dim current = RememberedStrength(filterName)
            If current.HasValue AndAlso current.Value = rounded Then Return False
            AppSettingsService.Update(
                Sub(s)
                    If s.FilterStrengths Is Nothing Then s.FilterStrengths = New Dictionary(Of String, JsonElement)(StringComparer.Ordinal)
                    s.FilterStrengths(filterName) = JsonSerializer.SerializeToElement(rounded)
                End Sub)
            Return True
        End Function

        ''' <summary>Löscht den gemerkten Wert; der Filter startet wieder mit seiner Vorgabe.</summary>
        ''' <returns>Ob es einen Eintrag gab.</returns>
        Public Shared Function Forget(filterName As String) As Boolean
            If Not IsRealFilter(filterName) Then Return False
            Dim stored = AppSettingsService.Load().FilterStrengths
            If stored Is Nothing OrElse Not stored.ContainsKey(filterName) Then Return False
            AppSettingsService.Update(Sub(s) s.FilterStrengths?.Remove(filterName))
            Return True
        End Function

        ''' "Keine" ist der neutrale Zustand und kein Filter.
        Private Shared Function IsRealFilter(filterName As String) As Boolean
            Return Not String.Equals(filterName, "Keine", StringComparison.Ordinal) AndAlso
                   Array.IndexOf(ImageAdjustments.FilterPresetNames, filterName) >= 0
        End Function

    End Class

End Namespace
