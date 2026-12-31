Imports System
Imports SkiaSharp

Namespace Services

    ' WAS DIE KARTENANZEIGE IM ZUG ZWISCHEN ZWEI RAHMEN BEHAELT (ImageProcessorGpuDisplay.vb).
    '
    ' Am Ausgangsbild (DisplayBase), im Speicher des Prozessors: die Tonstatistik, das Raster der
    ' oertlichen Basis, die Fuehrungsebene der Mitteltoene und der geschaetzte Dunst. In der Ablage des Renderfadens
    ' (DisplayResidency), auf der Karte: die geglaettete Basis und die Rauschmaske der Schaerfe.
    '
    ' Bei einem deckenden Bild ohne Mitteltoene entsteht die ganze Basis auf der Karte
    ' (ImageProcessorGpuDisplayCardBase.vb); das Raster vom Prozessor gibt es dann nicht.
    '
    ' Das Raster haengt am Ausgangsbild und an den Stufen der Kette VOR den Tonzonen. Verglichen werden
    ' deren Tabellen und Matrizen selbst (LocalGridInputs), kein Name aus dem Rezept: ein neuer Regler,
    ' der vor den Tonzonen wirkt, aendert eine davon. Kommt in ApplyStagesBeforeTone oder ApplyToneBefore
    ' eine Stufe dazu, gehoert sie auch hierher; der Pruefstand vergleicht je Regler einen Rahmen im Zug
    ' mit einem frischen ("Kartenanzeige: was im Zug liegen bleibt, aendert den Rahmen nicht").
    Partial Public Class ImageProcessor

        ''' <summary>Alles aus der Kette, was in das Raster der oertlichen Basis eingeht
        ''' (<see cref="LocalToneGridFromMeans"/>).</summary>
        Private NotInheritable Class LocalGridInputs
            Private ReadOnly _tables As Single()()
            Private ReadOnly _values As Double()

            Public Sub New(chain As PointOpChain, referenceEdge As Double)
                Dim joint = chain.RawStageJointTables
                _tables = New Single()() {chain.RawStageTone, joint?.Low, joint?.Gain, joint?.Tone, chain.NegR, chain.NegG, chain.NegB,
                           chain.WhiteBalanceMatrix, chain.WhiteBalanceRampIn, chain.WhiteBalanceRampOut, chain.ProfileCube,
                           chain.ColorMatrix, chain.ToneBefore, chain.RawStageShadowSaturation}
                Dim flag = Function(value As Boolean) If(value, 1.0, 0.0)
                _values = New Double() {referenceEdge, flag(chain.RawStageInProPhoto),
                           flag(joint IsNot Nothing), If(joint Is Nothing, 0.0, joint.Weight), flag(chain.NegMonochrome),
                           flag(chain.WhiteBalanceRampProPhoto), flag(chain.ToneBeforeByExtremes), flag(chain.ToneRestoreFromSurround),
                           flag(chain.LocalShadowGain IsNot Nothing AndAlso chain.LocalShadowGainParameters.Surround > 0.0),
                           If(chain.SaturationFactor.HasValue, CDbl(chain.SaturationFactor.Value), -1.0)}
            End Sub

            Public Function SameAs(other As LocalGridInputs) As Boolean
                If other Is Nothing Then Return False
                If Not _values.AsSpan().SequenceEqual(other._values) Then Return False
                For i = 0 To _tables.Length - 1
                    Dim a = _tables(i), b = other._tables(i)
                    If Object.ReferenceEquals(a, b) Then Continue For
                    If a Is Nothing OrElse b Is Nothing OrElse Not a.AsSpan().SequenceEqual(b) Then Return False
                Next
                Return True
            End Function
        End Class

        ''' <summary>Der Zwischenstand am Ausgangsbild. Was hier liegt, wird nach dem Anlegen nur noch
        ''' gelesen; der Renderfaden kann also mit einem aelteren Rahmen daraus rechnen.</summary>
        Friend NotInheritable Class DisplayToneState
            Private ReadOnly _lock As New Object()
            Private _toneReference As ToneReference
            Private _inputs As LocalGridInputs
            Private _grid As LocalToneGrid
            Private _midtones As MidtonesGuide

            ''' <summary>Wie oft gemessen und wie oft das Raster gerechnet wurde; fuer den Pruefstand.</summary>
            Public Property ReferencesMeasured As Integer
            Public Property GridsBuilt As Integer

            ''' <summary>Median, Spitze und Histogramm des Ausgangsbilds (MeasureToneReference), oder
            ''' ungemessen, wenn das Rezept sie nicht braucht. Mit Filmnegativ misst die Kette selbst:
            ''' dort zaehlt das Positiv, und das haengt am Rezept.</summary>
            Public Function ToneReferenceFor(bitmap As SKBitmap, adj As ImageAdjustments) As ToneReference
                Dim none As ToneReference = Nothing
                If adj.NegativeEnabled OrElse Not adj.ReadsImageStatistics() Then Return none
                SyncLock _lock
                    If Not _toneReference.IsMeasured Then
                        _toneReference = MeasureToneReference(bitmap)
                        ReferencesMeasured += 1
                    End If
                    Return _toneReference
                End SyncLock
            End Function

            ''' <summary>Das Raster fuer diese Kette, neu gerechnet nur, wenn sich eine Stufe vor den
            ''' Tonzonen geaendert hat. Jeder Rahmen bekommt sein eigenes Objekt ueber denselben Feldern:
            ''' die Fuehrungsebene der Mitteltoene haengt der Rahmenbau daran.</summary>
            Public Function GridFor(chain As PointOpChain, referenceEdge As Double, build As Func(Of LocalToneGrid)) As LocalToneGrid
                Dim inputs As New LocalGridInputs(chain, referenceEdge)
                SyncLock _lock
                    If _grid Is Nothing OrElse Not inputs.SameAs(_inputs) Then
                        _midtones = Nothing
                        _grid = build()
                        _inputs = inputs
                        GridsBuilt += 1
                    End If
                    If _grid Is Nothing Then Return Nothing
                    Dim copy = _grid.ShareFields()
                    copy.Midtones = _midtones
                    Return copy
                End SyncLock
            End Function

            Private _cardInputs As LocalGridInputs

            ''' <summary>Die Stufen vor den Tonzonen als Kennung: dasselbe Objekt, solange sich keine
            ''' aendert. Gilt nur fuer dieses Ausgangsbild.</summary>
            Public Function CardInputsFor(chain As PointOpChain, referenceEdge As Double) As Object
                Dim inputs As New LocalGridInputs(chain, referenceEdge)
                SyncLock _lock
                    If Not inputs.SameAs(_cardInputs) Then _cardInputs = inputs
                    Return _cardInputs
                End SyncLock
            End Function

            Private _cardBaseFailed As Integer

            ''' <summary>Ist die Basis fuer dieses Ausgangsbild auf der Karte schon gescheitert? Dann nimmt
            ''' der Zug das Raster vom Prozessor. Gesetzt vom Renderfaden und vom Bilddienst.</summary>
            Public Property CardBaseFailed As Boolean
                Get
                    Return Threading.Volatile.Read(_cardBaseFailed) <> 0
                End Get
                Set(value As Boolean)
                    Threading.Volatile.Write(_cardBaseFailed, If(value, 1, 0))
                End Set
            End Property

            Private _hazeKey As String
            Private _haze As Object
            ''' <summary>Wie oft der Dunst geschaetzt wurde; fuer den Pruefstand.</summary>
            Public Property HazeEstimates As Integer

            ''' <summary>Der geschaetzte Dunst zu diesem Namen (DisplayHazeKey), oder Nothing.</summary>
            Public Function HazeFor(key As String) As Object
                SyncLock _lock
                    Return If(String.Equals(_hazeKey, key, StringComparison.Ordinal), _haze, Nothing)
                End SyncLock
            End Function

            Public Sub RememberHaze(key As String, state As Object)
                SyncLock _lock
                    _hazeKey = key
                    _haze = state
                    HazeEstimates += 1
                End SyncLock
            End Sub

            ''' <summary>Merkt die Fuehrungsebene, die der Rahmenbau an sein Raster gehaengt hat.</summary>
            Public Sub RememberMidtones(grid As LocalToneGrid)
                SyncLock _lock
                    If grid?.Midtones IsNot Nothing AndAlso _grid IsNot Nothing AndAlso _grid.SharesFieldsWith(grid) Then _midtones = grid.Midtones
                End SyncLock
            End Sub
        End Class

    End Class

End Namespace
