Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>
    ''' Von Hand nachgestellte Lage einer Aufnahme (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 8,
    ''' Teilschritt 3): eine Verschiebung in Punkten des Rasters der Bezugsaufnahme, die NACH der
    ''' gefundenen Abbildung wirkt. Die Aufnahme wandert um (X, Y) nach rechts und unten; die
    ''' gefundene Abbildung T wird zu T(q - (X, Y)). Weil sie getrennt von der gefundenen Abbildung
    ''' gefuehrt wird, ueberlebt sie neue Laeufe, gemerkte Ausrichtungen, die Vorschau (dort durch den
    ''' Faktor geteilt, <see cref="Scaled"/>) und das Ausschliessen anderer Aufnahmen.
    ''' </summary>
    Public Structure MergeAlignmentOffset
        ''' <summary>Nach rechts, in Punkten (auch Bruchteile).</summary>
        Public ReadOnly X As Double
        ''' <summary>Nach unten, in Punkten (auch Bruchteile).</summary>
        Public ReadOnly Y As Double

        Public Sub New(x As Double, y As Double)
            Me.X = If(Double.IsFinite(x), x, 0.0)
            Me.Y = If(Double.IsFinite(y), y, 0.0)
        End Sub

        ''' <summary>Keine Verschiebung: dann bleibt jeder Weg des Kerns bitgleich zu dem ohne.</summary>
        Public ReadOnly Property IsZero As Boolean
            Get
                Return X = 0.0 AndAlso Y = 0.0
            End Get
        End Property

        ''' <summary>Dieselbe Verschiebung in einem um <paramref name="factor"/> verkleinerten Raster
        ''' (MergePreviewFrames): eine Verschiebung d vor der Abbildung wird dort zu d / f, genau.</summary>
        Public Function Scaled(factor As Integer) As MergeAlignmentOffset
            Dim f = CDbl(Math.Max(1, factor))
            Return New MergeAlignmentOffset(X / f, Y / f)
        End Function

        ''' <summary>Die gefundene Abbildung (Bezug auf Aufnahme, 3 x 3 in Punkten; Nothing heisst
        ''' keine Bewegung) mit dieser Verschiebung davor: jede Stelle q zeigt die Aufnahme an
        ''' T(q - (X, Y)).</summary>
        Public Function Apply(transform As Double()) As Double()
            Dim found = If(transform, ImageAlignmentService.IdentityTransform())
            If IsZero Then Return found
            Return ImageAlignmentService.Compose({1.0, 0.0, -X, 0.0, 1.0, -Y, 0.0, 0.0, 1.0}, found)
        End Function

        ''' <summary>Die Verschiebung einer Aufnahme (Pfad) aus der Tabelle, keine ohne Eintrag.</summary>
        Public Shared Function Lookup(offsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset), path As String) As MergeAlignmentOffset
            Dim found As MergeAlignmentOffset
            If offsets IsNot Nothing AndAlso offsets.TryGetValue(If(path, ""), found) Then Return found
            Return New MergeAlignmentOffset()
        End Function
    End Structure

End Namespace
