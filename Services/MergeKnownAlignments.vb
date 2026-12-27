Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Welche gemerkten Ausrichtungen ein neuer voller Lauf uebernimmt (HDR und Fokusstapel, auch die aus einem
    ''' gespeicherten Ergebnis). Neu gesucht wird, was gescheitert war, und was ohne Entrauschen gefunden ist, wenn
    ''' jetzt entrauscht wird: im Rauschen liegt die Lage daneben oder ist gar nicht zu finden.
    '''
    ''' <para>Eine von Hand nachgestellte Aufnahme behaelt ihre gemerkte Lage in jedem Fall, auch die gescheiterte.
    ''' Die Verschiebung von Hand gilt gegen genau diese; faende die Suche jetzt die richtige, laege die Aufnahme um
    ''' die Verschiebung daneben.</para>
    '''
    ''' <para>Die Vorschau uebernimmt dagegen alles: sie zeigt die Lage des letzten vollen Laufs, und gegen die
    ''' stellt man von Hand nach.</para>
    ''' </summary>
    Public NotInheritable Class MergeKnownAlignments

        Private Sub New()
        End Sub

        ''' <summary>Darf ein voller Lauf diese Ausrichtung uebernehmen?</summary>
        Friend Shared Function IsReusable(failed As Boolean, foundDenoised As Boolean, denoises As Boolean, placedByHand As Boolean) As Boolean
            Return placedByHand OrElse (Not failed AndAlso (foundDenoised OrElse Not denoises))
        End Function

        ''' <summary>Die HDR-Ausrichtungen fuer einen vollen Lauf; Nothing, wenn keine bleibt.</summary>
        ''' <param name="denoises">Entrauscht dieser Lauf die Aufnahmen?</param>
        Public Shared Function ForFullRun(known As IReadOnlyDictionary(Of String, HdrFrameReport), denoises As Boolean,
                                          offsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset)) As IReadOnlyDictionary(Of String, HdrFrameReport)
            If known Is Nothing Then Return Nothing
            Dim kept = known.Where(Function(entry) entry.Value IsNot Nothing AndAlso
                                       IsReusable(entry.Value.AlignmentFailed, entry.Value.FoundDenoised, denoises, IsPlacedByHand(offsets, entry.Key))).
                ToDictionary(Function(entry) entry.Key, Function(entry) entry.Value, StringComparer.Ordinal)
            Return If(kept.Count = 0, Nothing, kept)
        End Function

        ''' <summary>Die Paare des Fokusstapels fuer einen vollen Lauf; Nothing, wenn keines bleibt.</summary>
        Public Shared Function ForFullRun(known As IReadOnlyDictionary(Of String, FocusStackPair), denoises As Boolean,
                                          offsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset)) As IReadOnlyDictionary(Of String, FocusStackPair)
            If known Is Nothing Then Return Nothing
            Dim kept = known.Where(Function(entry) entry.Value IsNot Nothing AndAlso
                                       IsReusable(entry.Value.Transform Is Nothing, entry.Value.FoundDenoised, denoises, IsPlacedByHand(offsets, entry.Value.Path))).
                ToDictionary(Function(entry) entry.Key, Function(entry) entry.Value, StringComparer.Ordinal)
            Return If(kept.Count = 0, Nothing, kept)
        End Function

        ''' <summary>Vermerkt an den neu gesuchten Ausrichtungen eines Laufs, ob er entrauscht hat. Uebernommene
        ''' behalten ihren Vermerk.</summary>
        Public Shared Sub MarkFound(frames As IEnumerable(Of HdrFrameReport), denoised As Boolean)
            If frames Is Nothing Then Return
            For Each report In frames.Where(Function(f) Not f.AlignmentReused)
                report.FoundDenoised = denoised
            Next
        End Sub

        ''' <summary>Wie oben, fuer den Fokusstapel.</summary>
        Public Shared Sub MarkFound(frames As IEnumerable(Of FocusStackFrameReport), denoised As Boolean)
            If frames Is Nothing Then Return
            For Each report In frames.Where(Function(f) Not f.AlignmentReused)
                report.FoundDenoised = denoised
            Next
        End Sub

        Private Shared Function IsPlacedByHand(offsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset), path As String) As Boolean
            Return Not MergeAlignmentOffset.Lookup(offsets, path).IsZero
        End Function

    End Class

End Namespace
