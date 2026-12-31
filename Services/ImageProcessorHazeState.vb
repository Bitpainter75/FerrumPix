Imports System
Imports System.Collections.Generic
Imports System.Globalization

Namespace Services

    ' DER ZWISCHENSTAND DES DUNSTS IM ZUG.
    '
    ' Zellmittel, Dunstlicht und die Karte des hinzugefuegten Dunsts haengen nur am Bild vor der Stufe,
    ' nicht an der Staerke; beim Entfernen gilt das fuer alles vor der Durchlaessigkeit. Wer am Dunst
    ' zieht oder an einem Regler dahinter (Schaerfe, Koernung, Vignette), bekam bei jedem Schritt
    ' trotzdem alles neu gerechnet, auf dem Kartenweg mit zwei oder drei Ruecklesungen.
    '
    ' Das Bild vor der Stufe heisst nach _detailSourceKey (Quelle, Stempel, Rezept bis zur Punktkette)
    ' und den Detailstufen davor. Ohne diesen Namen (Export, Stapel, Ebenen, Ausgabe in 16 Bit) wird
    ' gerechnet wie immer. Was gemerkt ist, wird nur gelesen; das Ergebnis ist bytegleich.
    Partial Public Class ImageProcessor

        ''' <summary>Was beim Hinzufuegen von Dunst nicht an der Staerke haengt.</summary>
        Private NotInheritable Class AddedHazeState
            Public Width As Integer
            Public Height As Integer
            Public Map As Double()
            Public Veil As Double()
            Public LightFactor As Double
        End Class

        ''' <summary>Was beim Entfernen von Dunst nicht an der Staerke haengt.</summary>
        Private NotInheritable Class DehazeState
            Public Width As Integer
            Public Height As Integer
            Public AtmR As Double
            Public AtmG As Double
            Public AtmB As Double
            Public DarkNormalized As Double()
            Public Radius As Double
            Public Guide As GuidedFilterGuide
        End Class

        ''' <summary>Die Fuehrung des kantenerhaltenden Filters mit ihren Mitteln.</summary>
        Private NotInheritable Class GuidedFilterGuide
            Public ReadOnly Values As Double()
            Public ReadOnly Mean As Double()
            Public ReadOnly MeanSquared As Double()
            ''' <summary>Das Gewicht je Zelle eines Bilds mit Transparenz, sonst Nothing.</summary>
            Public ReadOnly Weight As Double()
            Private ReadOnly _weightMean As Double()

            Public Sub New(guide As Double(), width As Integer, height As Integer, radius As Double, weight As Double())
                Values = guide
                Me.Weight = weight
                If weight IsNot Nothing Then _weightMean = BoxMean(weight, width, height, radius)
                Dim squared(guide.Length - 1) As Double
                For i = 0 To guide.Length - 1
                    squared(i) = guide(i) * guide(i)
                Next
                Mean = MeanOf(guide, width, height, radius)
                MeanSquared = MeanOf(squared, width, height, radius)
            End Sub

            ''' <summary>Das Mittel im Fenster des Filters, mit dem Gewicht der Zellen.</summary>
            Public Function MeanOf(values As Double(), width As Integer, height As Integer, radius As Double) As Double()
                Return WeightedBoxMean(values, Weight, _weightMean, width, height, radius)
            End Function
        End Class

        ''' <summary>Vorschau, Zugvorschau und Zoom-Detail wechseln sich ab; je Eintrag hoechstens rund
        ''' 6 MB.</summary>
        Private Const HazeStatesKept As Integer = 3
        Private Shared ReadOnly _hazeStates As New List(Of KeyValuePair(Of String, Object))()

        ''' <summary>Der Name des Bilds vor der Dunststufe, oder Nothing ohne benannten Eingang der
        ''' Detailstufen. Traegt jede Stufe, die in ApplyDetailAdjustmentStagesCore davor steht. Auf dem
        ''' rufenden Faden zu bilden, _detailSourceKey gilt je Faden.</summary>
        Private Shared Function HazeInputKey(adj As ImageAdjustments, sourceScale As Double) As String
            Dim detailKey = _detailSourceKey
            If detailKey Is Nothing OrElse adj Is Nothing Then Return Nothing
            Dim soft = String.Equals(If(adj.FilterPreset, "").Trim(), "weich", StringComparison.OrdinalIgnoreCase)
            ' Rechnen die Stufen davor auf der Karte, weicht ihr Ergebnis in Bruchteilen ab.
            Dim route = If(GpuImageService.Enabled AndAlso Not _gpuForcedOffOnThisThread, "Karte", "Prozessor")
            Return String.Join("#", detailKey, route, If(soft, adj.FilterStrength, 0.0F).ToString("R", CultureInfo.InvariantCulture),
                               adj.Clarity.ToString("R", CultureInfo.InvariantCulture),
                               adj.[Structure].ToString("R", CultureInfo.InvariantCulture),
                               If(adj.UsesStructureVersion1(), $"{adj.StructureVersion}:{sourceScale.ToString("R", CultureInfo.InvariantCulture)}", "0"),
                               If(adj.UsesTransparentEdgeModel1(), 1, 0))
        End Function

        ''' <summary>Dazu Richtung und der Weg, auf dem die Stufe selbst rechnet.</summary>
        Private Shared Function HazeStateKey(inputKey As String, direction As String, onGpu As Boolean) As String
            If inputKey Is Nothing Then Return Nothing
            Return $"{inputKey}#{direction}#{AddedHazeVeilOverride}#{If(onGpu, "k", "p")}"
        End Function

        Private Shared Function TakeHazeState(Of T As Class)(key As String) As T
            If key Is Nothing Then Return Nothing
            SyncLock _hazeStates
                For i = 0 To _hazeStates.Count - 1
                    Dim entry = _hazeStates(i)
                    If Not String.Equals(entry.Key, key, StringComparison.Ordinal) Then Continue For
                    ' Nach vorn: die Eintraege stehen nach letzter Nutzung.
                    _hazeStates.RemoveAt(i)
                    _hazeStates.Insert(0, entry)
                    Return TryCast(entry.Value, T)
                Next
            End SyncLock
            Return Nothing
        End Function

        Private Shared Sub RememberHazeState(key As String, state As Object)
            If key Is Nothing OrElse state Is Nothing Then Return
            SyncLock _hazeStates
                _hazeStates.RemoveAll(Function(e) String.Equals(e.Key, key, StringComparison.Ordinal))
                _hazeStates.Insert(0, New KeyValuePair(Of String, Object)(key, state))
                If _hazeStates.Count > HazeStatesKept Then _hazeStates.RemoveRange(HazeStatesKept, _hazeStates.Count - HazeStatesKept)
            End SyncLock
        End Sub

        ''' <summary>Gerufen mit dem Leeren des Basis-Caches.</summary>
        Private Shared Sub ClearHazeStates()
            SyncLock _hazeStates
                _hazeStates.Clear()
            End SyncLock
        End Sub

        ''' <summary>Karte, Schleier und Lichtfaktor (<see cref="AddedHazeMap"/>) als gemerkter Stand.</summary>
        Private Shared Function BuildAddedHazeState(lowR As Double(), lowG As Double(), lowB As Double(), lowOwn As Double(),
                                                    lw As Integer, lh As Integer,
                                                    Optional coverage As HazeCoverage = Nothing) As AddedHazeState
            Dim veil As Double() = Nothing
            Dim lightFactor As Double
            Dim map = AddedHazeMap(lowR, lowG, lowB, lowOwn, lw, lh, veil, lightFactor, coverage)
            Return New AddedHazeState With {.Width = lw, .Height = lh, .Map = map, .Veil = veil, .LightFactor = lightFactor}
        End Function

    End Class

End Namespace
