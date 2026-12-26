Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>Was die Auswertung eines Fokusstapels ergibt (MergeOriginMap.FocusAnalysis), je Aufnahme
    ''' in Reihenfolge der Quellen.</summary>
    Public NotInheritable Class MergeFocusAnalysis
        ''' <summary>Anteil der Felder mit Unterschied, in denen die Aufnahme die schaerfste ist.</summary>
        Public Property WinShares As Double()
        ''' <summary>Liegt zwischen dieser und der naechsten Aufnahme eine Luecke in der Schaerfe?</summary>
        Public Property GapAfter As Boolean()
        ''' <summary>Aufnahmen am Anfang oder Ende ohne scharfe Stelle.</summary>
        Public Property WithoutSharpness As Boolean()
        ''' <summary>Zahl der Felder mit Unterschied.</summary>
        Public Property ContrastBlocks As Integer
        ''' <summary>Je Aufnahme die Zahl ihrer scharfen Felder (fuer Messungen).</summary>
        Public Property SharpBlocks As Integer()
        ''' <summary>Je Aufnahme die scharfen Felder, die sie mit der naechsten teilt (fuer Messungen).</summary>
        Public Property CommonBlocks As Integer()
    End Class

    ''' <summary>Die Schwellen der Luecke in der Schaerfe (MergeOriginMap.FocusAnalysis); die Werkswerte
    ''' kommen aus der Messung (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 7).</summary>
    Public NotInheritable Class MergeGapRules
        ''' <summary>Scharf ist eine Aufnahme in einem Feld ab diesem Anteil des hoechsten Gewichts dort.</summary>
        Public Property SharpFraction As Double = 0.5
        ''' <summary>Weniger gemeinsame scharfe Felder als dieser Anteil der kleineren Menge: Luecke.</summary>
        Public Property GapOverlap As Double = 0.02
        ''' <summary>In Feldern ohne Unterschied teilen zwei Nachbarn die Schaerfe, wenn beide wenigstens diesen
        ''' Anteil des hoechsten Gewichts dort haben.</summary>
        Public Property EqualBand As Double = 0.8
        ''' <summary>Felder zaehlen fuer die Luecke erst mit diesem Unterschied zwischen schaerfster und
        ''' unschaerfster Aufnahme (darunter Rauschen strukturloser Flaechen).</summary>
        Public Property GapContrast As Double = 2.0
        ''' <summary>Ein Paar zaehlt nur, wenn wenigstens eine Aufnahme diesen Anteil traegt.</summary>
        Public Property MinShare As Double = 0.02
    End Class

    ''' <summary>Welche Aufnahme an welcher Stelle des Ergebnisses am meisten traegt, in Vorschaugroesse
    ''' (Plan ZUSAMMENFUEGEN.md, Stufe V2): beim Fokusstapel die Herkunftskarte (hoechstes Gewicht der
    ''' feinsten Stufe), bei HDR die Gewichtskarte (groesster Zuwachs der Gewichtssumme). Dazu bei HDR,
    ''' wo die Maske fuer Bewegung eine Aufnahme herausgenommen hat.
    '''
    ''' Die Karte LIEST nur: je Zelle der Wert an ihrer Mitte, nachdem die Mischung einer Aufnahme
    ''' fertig ist. Sie greift nicht in die Mischung ein, das Ergebnis bleibt bitgleich. Weil nur nach
    ''' den parallelen Schleifen und in fester Reihenfolge gelesen wird, ist sie selbst ueber Laeufe und
    ''' Fadenzahl gleich.</summary>
    Public NotInheritable Class MergeOriginMap

        ''' <summary>Die laengere Seite der Karte in Zellen.</summary>
        Public Const MaxLongSide As Integer = 1024

        ''' <summary>Kennung fuer "keine Aufnahme traegt hier".</summary>
        Public Const NoSource As Byte = 255

        Private ReadOnly _best As Single()
        Private ReadOnly _previous As Single()

        Private Sub New(sourceWidth As Integer, sourceHeight As Integer, cellSize As Integer)
            Me.SourceWidth = sourceWidth
            Me.SourceHeight = sourceHeight
            Me.CellSize = cellSize
            Width = (sourceWidth + cellSize - 1) \ cellSize
            Height = (sourceHeight + cellSize - 1) \ cellSize
            Origin = New Byte(Width * Height - 1) {}
            Array.Fill(Origin, NoSource)
            Ghost = New Byte(Width * Height - 1) {}
            Painted = New Byte(Width * Height - 1) {}
            _best = New Single(Width * Height - 1) {}
            _previous = New Single(Width * Height - 1) {}
        End Sub

        ''' <summary>Eine Karte fuer ein Ergebnis dieser Masse, Nothing bei mehr Aufnahmen, als ein Byte
        ''' fasst, oder ohne Flaeche.</summary>
        Public Shared Function Create(sourceWidth As Integer, sourceHeight As Integer, frameCount As Integer) As MergeOriginMap
            If sourceWidth <= 0 OrElse sourceHeight <= 0 OrElse frameCount <= 0 OrElse frameCount >= NoSource Then Return Nothing
            Dim cell = Math.Max(1, CInt(Math.Ceiling(Math.Max(sourceWidth, sourceHeight) / CDbl(MaxLongSide))))
            Return New MergeOriginMap(sourceWidth, sourceHeight, cell)
        End Function

        ''' <summary>Baut eine gespeicherte Karte wieder auf (Arbeitsstand, Fahrplan Punkt 12): Herkunft,
        ''' Bewegung und gemalte Flaechen je Zelle. Nothing, wenn Masse und Laengen nicht zusammenpassen;
        ''' ohne Bewegung oder gemalte Flaechen bleiben diese leer. Die Auswertung je Feld
        ''' (<see cref="FocusAnalysis"/>) braucht dazu die Gewichte je Feld (<see cref="RestoreBlockSharpness"/>).</summary>
        Public Shared Function Restore(sourceWidth As Integer, sourceHeight As Integer, cellSize As Integer,
                                       origin As Byte(), ghost As Byte(), painted As Byte()) As MergeOriginMap
            If sourceWidth <= 0 OrElse sourceHeight <= 0 OrElse cellSize <= 0 OrElse origin Is Nothing Then Return Nothing
            Dim cells = CLng((sourceWidth + cellSize - 1) \ cellSize) * ((sourceHeight + cellSize - 1) \ cellSize)
            If cells > CLng(MaxLongSide) * MaxLongSide OrElse origin.LongLength <> cells Then Return Nothing
            If (ghost IsNot Nothing AndAlso ghost.LongLength <> cells) OrElse (painted IsNot Nothing AndAlso painted.LongLength <> cells) Then Return Nothing
            Dim map As New MergeOriginMap(sourceWidth, sourceHeight, cellSize)
            Array.Copy(origin, map.Origin, origin.Length)
            If ghost IsNot Nothing Then Array.Copy(ghost, map.Ghost, ghost.Length)
            If painted IsNot Nothing Then Array.Copy(painted, map.Painted, painted.Length)
            Return map
        End Function

        Public ReadOnly Property SourceWidth As Integer
        Public ReadOnly Property SourceHeight As Integer
        ''' <summary>Kantenlaenge einer Zelle in Punkten des Ergebnisses.</summary>
        Public ReadOnly Property CellSize As Integer
        Public ReadOnly Property Width As Integer
        Public ReadOnly Property Height As Integer

        ''' <summary>Je Zelle die Nummer der Aufnahme (Reihenfolge der Quellen), <see cref="NoSource"/> ohne.</summary>
        Public ReadOnly Property Origin As Byte()

        ''' <summary>Je Zelle 1, wo die Maske fuer Bewegung mindestens eine Aufnahme herausgenommen hat.</summary>
        Public ReadOnly Property Ghost As Byte()

        ''' <summary>Je Zelle 1, wo ein frueheres Ergebnis als Pinselquelle mindestens zur Haelfte
        ''' (<see cref="PaintedThreshold"/>) ins Ergebnis gemalt hat (Fahrplan Punkt 12, Teil C).</summary>
        Public ReadOnly Property Painted As Byte()

        ''' <summary>Ab diesem Anteil der Pinselquelle an einer Stelle gilt sie als gemalt.</summary>
        Public Const PaintedThreshold As Double = 0.5

        ''' <summary>Hat ueberhaupt eine Zelle eine gemalte Flaeche?</summary>
        Public ReadOnly Property HasPainted As Boolean
            Get
                Return Array.IndexOf(Painted, CByte(1)) >= 0
            End Get
        End Property

        ''' <summary>Vermerkt die gemalten Flaechen einer Pinselquelle: <paramref name="amountAt"/> liefert
        ''' den Anteil der Quelle an einem Punkt (x, y) des Ergebnisses, gelesen an den Mitten der Zellen.
        ''' Liest nur, die Mischung bleibt unberuehrt.</summary>
        Public Sub MarkPainted(amountAt As Func(Of Integer, Integer, Double))
            If amountAt Is Nothing Then Return
            For cy = 0 To Height - 1
                Dim y = Math.Min(SourceHeight - 1, cy * CellSize + CellSize \ 2)
                For cx = 0 To Width - 1
                    Dim x = Math.Min(SourceWidth - 1, cx * CellSize + CellSize \ 2)
                    If amountAt(x, y) >= PaintedThreshold Then Painted(cy * Width + cx) = 1
                Next
            Next
        End Sub

        ''' <summary>Ist die Zelle an der Bildstelle (Anteile 0 bis 1) gemalt?</summary>
        Public Function IsPaintedAt(imageX As Double, imageY As Double) As Boolean
            If Not Double.IsFinite(imageX) OrElse Not Double.IsFinite(imageY) OrElse imageX < 0 OrElse imageX >= 1 OrElse imageY < 0 OrElse imageY >= 1 Then Return False
            Dim cx = Math.Min(Width - 1, CInt(Math.Floor(imageX * SourceWidth / CellSize)))
            Dim cy = Math.Min(Height - 1, CInt(Math.Floor(imageY * SourceHeight / CellSize)))
            Return Painted(cy * Width + cx) <> 0
        End Function

        Private _calm As (Origin As Byte(), Strength As Single())?

        ''' <summary>Halbe Fensterbreite von <see cref="Calmed"/> bei einer Karte voller Groesse; eine kleinere
        ''' Karte nimmt entsprechend weniger.</summary>
        Private Const CalmRadius As Integer = 10
        ''' <summary>Anteil der haeufigsten Aufnahme im Fenster, unter dem eine Zelle ohne Farbe bleibt, und der,
        ''' ab dem sie ihre volle Farbe hat.</summary>
        Private Const CalmFrom As Single = 0.45F
        Private Const CalmTo As Single = 0.6F

        ''' <summary>Die Karte zum Ansehen, fuer den Fokusstapel: je Zelle die haeufigste Aufnahme ihrer Umgebung
        ''' und wie deutlich sie ueberwiegt (0 bis 1). In unscharfen Flaechen ist keine Aufnahme die
        ''' schaerfste, dort entscheidet das Rauschen von Zelle zu Zelle, und die rohe Karte ist
        ''' gesprenkelt. <see cref="Origin"/>, Auswertung und Ergebnis bleiben unberuehrt. Erst nach dem Lauf
        ''' rufen; einmal gerechnet und gemerkt.</summary>
        Public Function Calmed() As (Origin As Byte(), Strength As Single())
            If _calm.HasValue Then Return _calm.Value
            Dim r = Math.Max(1, CInt(Math.Round(Math.Max(Width, Height) * CalmRadius / CDbl(MaxLongSide))))
            Dim labels(Origin.Length - 1) As Byte
            Array.Fill(labels, NoSource)
            Dim best(Origin.Length - 1) As Integer
            ' Summentafel: Zahl der Zellen links oberhalb, je Aufnahme und fuer alle belegten Zellen.
            Dim stride = Width + 1
            Dim sums(stride * (Height + 1) - 1) As Integer
            Dim total(sums.Length - 1) As Integer
            Dim present(255) As Boolean
            For Each o In Origin
                present(o) = True
            Next
            For label = 0 To 255
                ' Zuletzt (NoSource) alle belegten Zellen, als Bezug der Anteile.
                Dim all = label = NoSource
                If Not all AndAlso Not present(label) Then Continue For
                Dim table = If(all, total, sums)
                For y = 0 To Height - 1
                    Dim line = 0
                    For x = 0 To Width - 1
                        Dim o = Origin(y * Width + x)
                        If If(all, o <> NoSource, o = label) Then line += 1
                        table((y + 1) * stride + x + 1) = table(y * stride + x + 1) + line
                    Next
                Next
                If all Then Continue For
                For y = 0 To Height - 1
                    Dim top = Math.Max(0, y - r) * stride
                    Dim bottom = Math.Min(Height, y + r + 1) * stride
                    For x = 0 To Width - 1
                        Dim left = Math.Max(0, x - r)
                        Dim right = Math.Min(Width, x + r + 1)
                        Dim votes = sums(bottom + right) - sums(top + right) - sums(bottom + left) + sums(top + left)
                        Dim c = y * Width + x
                        If votes > best(c) Then best(c) = votes : labels(c) = CByte(label)
                    Next
                Next
            Next
            Dim strength(Origin.Length - 1) As Single
            For y = 0 To Height - 1
                Dim top = Math.Max(0, y - r) * stride
                Dim bottom = Math.Min(Height, y + r + 1) * stride
                For x = 0 To Width - 1
                    Dim c = y * Width + x
                    If Origin(c) = NoSource Then
                        labels(c) = NoSource
                        strength(c) = 1.0F
                        Continue For
                    End If
                    Dim left = Math.Max(0, x - r)
                    Dim right = Math.Min(Width, x + r + 1)
                    Dim count = total(bottom + right) - total(top + right) - total(bottom + left) + total(top + left)
                    strength(c) = Math.Max(0.0F, Math.Min(1.0F, (CSng(best(c)) / count - CalmFrom) / (CalmTo - CalmFrom)))
                Next
            Next
            Dim result = (labels, strength)
            _calm = result
            Return result
        End Function

        ''' <summary>Hat ueberhaupt eine Zelle eine Bewegung?</summary>
        Public ReadOnly Property HasGhosts As Boolean
            Get
                Return Array.IndexOf(Ghost, CByte(1)) >= 0
            End Get
        End Property

        ''' <summary>Liest nach dem Einmischen einer Aufnahme ihre Gewichte an den Mitten der Zellen.
        ''' <paramref name="cumulative"/> True: <paramref name="values"/> ist die laufende Summe aller
        ''' bisherigen Aufnahmen, gezaehlt wird der Zuwachs seit dem letzten Aufruf.</summary>
        Public Sub Observe(frameIndex As Integer, values As Single(), cumulative As Boolean)
            If values Is Nothing OrElse values.LongLength < CLng(SourceWidth) * SourceHeight Then Return
            ObserveAt(frameIndex, Function(x, y, c) values(y * SourceWidth + x), cumulative)
        End Sub

        ''' <summary>Wie <see cref="Observe"/> ohne laufende Summe, aber <paramref name="cells"/> hat schon je Zelle den
        ''' Wert an ihrer Mitte (<see cref="FocusStackGpu.Merge"/>).</summary>
        Friend Sub ObserveCells(frameIndex As Integer, cells As Single())
            If cells Is Nothing OrElse cells.Length <> Width * Height Then Return
            ObserveAt(frameIndex, Function(x, y, c) cells(c), cumulative:=False)
        End Sub

        Private Sub ObserveAt(frameIndex As Integer, valueAt As Func(Of Integer, Integer, Integer, Single), cumulative As Boolean)
            If frameIndex < 0 OrElse frameIndex >= NoSource Then Return
            ' Beim Fokusstapel (Gewichte je Aufnahme, nicht laufend summiert) dazu das Mittel je Feld der
            ' Auswertung (FocusAnalysis).
            Dim sums As Double() = Nothing
            Dim counts As Integer() = Nothing
            If Not cumulative Then
                sums = New Double(AnalysisWidth * AnalysisHeight - 1) {}
                counts = New Integer(sums.Length - 1) {}
            End If
            For cy = 0 To Height - 1
                Dim y = Math.Min(SourceHeight - 1, cy * CellSize + CellSize \ 2)
                For cx = 0 To Width - 1
                    Dim x = Math.Min(SourceWidth - 1, cx * CellSize + CellSize \ 2)
                    Dim c = cy * Width + cx
                    Dim v = valueAt(x, y, c)
                    Dim w = If(cumulative, v - _previous(c), v)
                    If cumulative Then _previous(c) = v
                    If Not cumulative AndAlso sums IsNot Nothing Then
                        Dim block = (y \ AnalysisBlock) * AnalysisWidth + (x \ AnalysisBlock)
                        sums(block) += w
                        counts(block) += 1
                    End If
                    If w > _best(c) Then
                        _best(c) = w
                        Origin(c) = CByte(frameIndex)
                    End If
                Next
            Next
            If sums IsNot Nothing Then
                Dim means(sums.Length - 1) As Single
                For b = 0 To sums.Length - 1
                    means(b) = If(counts(b) > 0, CSng(sums(b) / counts(b)), 0.0F)
                Next
                _blockSharpness(frameIndex) = means
            End If
        End Sub

        ''' <summary>Die laufende Summe wurde nachtraeglich mit <paramref name="scale"/> gesenkt, wo
        ''' <paramref name="valid"/> 0 ist (HdrMergeService, Punkte, die bisher jede Aufnahme gesaettigt
        ''' hatte). Ohne diese Meldung maesse <see cref="Observe"/> den Zuwachs der naechsten Aufnahme gegen
        ''' die alte Summe, und die dunkelste Aufnahme kaeme dort nie in die Karte.</summary>
        Friend Sub ScaleObserved(valid As Byte(), scale As Single)
            For cy = 0 To Height - 1
                Dim y = Math.Min(SourceHeight - 1, cy * CellSize + CellSize \ 2)
                For cx = 0 To Width - 1
                    Dim x = Math.Min(SourceWidth - 1, cx * CellSize + CellSize \ 2)
                    If valid(y * SourceWidth + x) <> 0 Then Continue For
                    Dim c = cy * Width + cx
                    _previous(c) *= scale
                    _best(c) *= scale
                Next
            Next
        End Sub

        ''' <summary>Kantenlaenge der Felder der Auswertung in Punkten des Ergebnisses (Fahrplan Punkt 7).</summary>
        Public Const AnalysisBlock As Integer = 64

        Public ReadOnly Property AnalysisWidth As Integer
            Get
                Return Math.Max(1, (SourceWidth + AnalysisBlock - 1) \ AnalysisBlock)
            End Get
        End Property

        Public ReadOnly Property AnalysisHeight As Integer
            Get
                Return Math.Max(1, (SourceHeight + AnalysisBlock - 1) \ AnalysisBlock)
            End Get
        End Property

        ''' <summary>Je Aufnahme (Nummer) das mittlere Gewicht der feinsten Stufe je Feld der Auswertung;
        ''' nur beim Fokusstapel.</summary>
        Private ReadOnly _blockSharpness As New Dictionary(Of Integer, Single())()

        ''' <summary>Hat die Karte Schaerfe je Feld (Fokusstapel)?</summary>
        Public ReadOnly Property HasSharpness As Boolean
            Get
                Return _blockSharpness.Count > 0
            End Get
        End Property

        ''' <summary>Felder mit Unterschied: das hoechste Gewicht mindestens so oft wie das kleinste.</summary>
        Public Const ContrastRatio As Double = 2.0
        ''' <summary>Eine Aufnahme am Anfang oder Ende gilt als ohne scharfe Stelle, wenn sie in weniger als
        ''' diesem Anteil der Felder mit Unterschied die schaerfste ist.</summary>
        Public Const EmptyShare As Double = 0.005

        ''' <summary>Das mittlere Gewicht je Feld der Aufnahme Nummer <paramref name="frameIndex"/>, Nothing
        ''' ohne (fuer Messungen).</summary>
        Public Function BlockSharpness(frameIndex As Integer) As Single()
            Dim values As Single() = Nothing
            Return If(_blockSharpness.TryGetValue(frameIndex, values), values, Nothing)
        End Function

        ''' <summary>Setzt das mittlere Gewicht je Feld der Aufnahme Nummer <paramref name="frameIndex"/>
        ''' aus einem gespeicherten Arbeitsstand, damit <see cref="FocusAnalysis"/> nach dem Wiederoeffnen
        ''' wieder geht. False bei falscher Laenge oder Nummer.</summary>
        Public Function RestoreBlockSharpness(frameIndex As Integer, values As Single()) As Boolean
            If values Is Nothing OrElse values.Length <> AnalysisWidth * AnalysisHeight OrElse frameIndex < 0 OrElse frameIndex >= NoSource Then Return False
            _blockSharpness(frameIndex) = CType(values.Clone(), Single())
            Return True
        End Function

        ''' <summary>Die Auswertung des Fokusstapels (Fahrplan Punkt 7) fuer <paramref name="frameCount"/>
        ''' Aufnahmen in Reihenfolge der Quellen: je Aufnahme, in wie vielen Feldern mit Unterschied sie die
        ''' schaerfste ist (Anteil), je Nachbarpaar, ob eine Luecke in der Schaerfe liegt, und welche
        ''' Aufnahmen am Anfang und Ende keine scharfe Stelle tragen. Nothing ohne Schaerfe je Feld.
        '''
        ''' DIE LUECKE (Regeln in <see cref="MergeGapRules"/>): scharf ist eine Aufnahme in einem Feld mit
        ''' Unterschied ab <see cref="MergeGapRules.SharpFraction"/> des hoechsten Gewichts dort. Zwei Nachbarn
        ''' teilen diese Felder und dazu die Felder ohne Unterschied, in denen beide im Band
        ''' <see cref="MergeGapRules.EqualBand"/> der schaerfsten liegen (dort sind alle gleich scharf). Eine
        ''' Luecke ist, wenn sie weniger als <see cref="MergeGapRules.GapOverlap"/> der kleineren Menge teilen
        ''' und wenigstens eine von beiden <see cref="MergeGapRules.MinShare"/> Anteil traegt. Eine untere
        ''' Grenze der Schaerfe je Feld gibt es bewusst nicht: die Felder einer echten Luecke sind selbst
        ''' wenig scharf (gemessen, Plan Fahrplan Punkt 7).</summary>
        Public Function FocusAnalysis(frameCount As Integer, Optional rules As MergeGapRules = Nothing) As MergeFocusAnalysis
            If frameCount <= 0 OrElse _blockSharpness.Count = 0 Then Return Nothing
            If rules Is Nothing Then rules = New MergeGapRules()
            Dim blocks = AnalysisWidth * AnalysisHeight
            Dim result As New MergeFocusAnalysis With {.WinShares = New Double(frameCount - 1) {}, .GapAfter = New Boolean(frameCount - 1) {},
                                                       .WithoutSharpness = New Boolean(frameCount - 1) {}}
            Dim sharp(frameCount - 1) As HashSet(Of Integer)
            For i = 0 To frameCount - 1
                sharp(i) = New HashSet(Of Integer)()
            Next
            ' Je Feld das hoechste und kleinste Gewicht und wer am schaerfsten ist.
            Dim bests(blocks - 1) As Single
            Dim leasts(blocks - 1) As Single
            Dim contrasted = 0
            For b = 0 To blocks - 1
                Dim best = 0.0F, least = Single.MaxValue, winner = -1
                For i = 0 To frameCount - 1
                    Dim values As Single() = Nothing
                    If Not _blockSharpness.TryGetValue(i, values) Then Continue For
                    If values(b) > best Then best = values(b) : winner = i
                    least = Math.Min(least, values(b))
                Next
                bests(b) = best
                leasts(b) = If(least = Single.MaxValue, 0.0F, least)
                If winner < 0 OrElse best <= 0 OrElse best < ContrastRatio * least Then Continue For
                contrasted += 1
                result.WinShares(winner) += 1
            Next
            result.ContrastBlocks = contrasted
            If contrasted = 0 Then Return result
            For i = 0 To frameCount - 1
                result.WinShares(i) /= contrasted
            Next
            ' Scharfe Felder nur, wo es einen Unterschied gibt (strukturlose Flaechen sind ueberall gleich
            ' unscharf und sagen nichts).
            For b = 0 To blocks - 1
                If bests(b) <= 0 OrElse bests(b) < rules.GapContrast * leasts(b) Then Continue For
                For i = 0 To frameCount - 1
                    Dim values As Single() = Nothing
                    If _blockSharpness.TryGetValue(i, values) AndAlso values(b) >= rules.SharpFraction * bests(b) Then sharp(i).Add(b)
                Next
            Next
            result.SharpBlocks = sharp.Select(Function(s) s.Count).ToArray()
            result.CommonBlocks = New Integer(frameCount - 1) {}
            For i = 0 To frameCount - 2
                Dim nextSharp = sharp(i + 1)
                Dim common = Enumerable.Count(sharp(i), Function(b) nextSharp.Contains(b))
                ' Felder ohne Unterschied, in denen beide Nachbarn im Band der schaerfsten liegen, teilen
                ' die beiden auch: dort sind alle gleich scharf, das ist keine Luecke.
                Dim own As Single() = Nothing, other As Single() = Nothing
                If Not _blockSharpness.TryGetValue(i, own) OrElse Not _blockSharpness.TryGetValue(i + 1, other) Then Continue For
                For b = 0 To blocks - 1
                    If bests(b) <= 0 OrElse bests(b) >= rules.GapContrast * leasts(b) Then Continue For
                    If own(b) >= rules.EqualBand * bests(b) AndAlso other(b) >= rules.EqualBand * bests(b) Then common += 1
                Next
                result.CommonBlocks(i) = common
                Dim smaller = Math.Min(sharp(i).Count, sharp(i + 1).Count)
                If smaller = 0 Then Continue For
                If result.WinShares(i) < rules.MinShare AndAlso result.WinShares(i + 1) < rules.MinShare Then Continue For
                result.GapAfter(i) = common < rules.GapOverlap * smaller
            Next
            ' Vom Anfang und vom Ende, solange keine scharfe Stelle; nie alle.
            Dim first = 0
            While first < frameCount AndAlso result.WinShares(first) < EmptyShare
                first += 1
            End While
            If first < frameCount Then
                For i = 0 To first - 1
                    result.WithoutSharpness(i) = True
                Next
                Dim last = frameCount - 1
                While last > first AndAlso result.WinShares(last) < EmptyShare
                    result.WithoutSharpness(last) = True
                    last -= 1
                End While
            End If
            Return result
        End Function

        ''' <summary>Schreibt die Zellen der Aufnahme <paramref name="frameIndex"/> zu, wo
        ''' <paramref name="values"/> ueber <paramref name="threshold"/> liegt und <paramref name="where"/> nicht 0
        ''' ist (HDR: die Bezugsaufnahme gilt, weil alle anderen ihrem Weiss widersprechen).</summary>
        Friend Sub Assign(frameIndex As Integer, values As Single(), threshold As Single, where As Byte())
            For cy = 0 To Height - 1
                Dim y = Math.Min(SourceHeight - 1, cy * CellSize + CellSize \ 2)
                For cx = 0 To Width - 1
                    Dim p = y * SourceWidth + Math.Min(SourceWidth - 1, cx * CellSize + CellSize \ 2)
                    If where(p) <> 0 AndAlso values(p) > threshold Then Origin(cy * Width + cx) = CByte(frameIndex)
                Next
            Next
        End Sub

        ''' <summary>Uebernimmt eine Maske fuer Bewegung aus Feldern von <paramref name="blockSize"/>
        ''' Punkten (1 = bewegt) in die Zellen.</summary>
        Public Sub MarkGhosts(mask As Byte(), blockSize As Integer, Optional blocksPerRow As Integer = 0)
            If mask Is Nothing OrElse blockSize <= 0 Then Return
            Dim blocksX = If(blocksPerRow > 0, blocksPerRow, (SourceWidth + blockSize - 1) \ blockSize)
            For cy = 0 To Height - 1
                Dim y = Math.Min(SourceHeight - 1, cy * CellSize + CellSize \ 2)
                For cx = 0 To Width - 1
                    Dim x = Math.Min(SourceWidth - 1, cx * CellSize + CellSize \ 2)
                    Dim b = (y \ blockSize) * blocksX + (x \ blockSize)
                    If b < mask.Length AndAlso mask(b) <> 0 Then Ghost(cy * Width + cx) = 1
                Next
            Next
        End Sub

        ''' <summary>Anteil der Zellen je Aufnahme, fuer Pruefungen und spaeter fuer die Auswertung je
        ''' Aufnahme.</summary>
        Public Function Shares(frameCount As Integer) As Double()
            Dim counts(Math.Max(0, frameCount) - 1) As Double
            If Origin.Length = 0 OrElse frameCount <= 0 Then Return counts
            For Each o In Origin
                If o < frameCount Then counts(o) += 1
            Next
            For i = 0 To counts.Length - 1
                counts(i) /= Origin.Length
            Next
            Return counts
        End Function

    End Class

End Namespace
