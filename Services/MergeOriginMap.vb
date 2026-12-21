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
                    Dim v = values(y * SourceWidth + x)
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
        ''' <summary>Scharf ist eine Aufnahme in einem Feld ab diesem Anteil des hoechsten Gewichts dort.</summary>
        Public Const SharpFraction As Double = 0.5
        ''' <summary>Zwei Nachbarn mit weniger gemeinsamen scharfen Feldern als diesem Anteil (der kleineren
        ''' Menge) lassen eine Luecke in der Schaerfe.</summary>
        Public Const GapOverlap As Double = 0.05
        ''' <summary>Eine Aufnahme am Anfang oder Ende gilt als ohne scharfe Stelle, wenn sie in weniger als
        ''' diesem Anteil der Felder mit Unterschied die schaerfste ist.</summary>
        Public Const EmptyShare As Double = 0.005

        ''' <summary>Die Auswertung des Fokusstapels (Fahrplan Punkt 7) fuer <paramref name="frameCount"/>
        ''' Aufnahmen in Reihenfolge der Quellen: je Aufnahme, in wie vielen Feldern mit Unterschied sie die
        ''' schaerfste ist (Anteil), je Nachbarpaar, ob eine Luecke in der Schaerfe liegt, und welche
        ''' Aufnahmen am Anfang und Ende keine scharfe Stelle tragen. Nothing ohne Schaerfe je Feld.</summary>
        Public Function FocusAnalysis(frameCount As Integer) As MergeFocusAnalysis
            If frameCount <= 0 OrElse _blockSharpness.Count = 0 Then Return Nothing
            Dim blocks = AnalysisWidth * AnalysisHeight
            Dim result As New MergeFocusAnalysis With {.WinShares = New Double(frameCount - 1) {}, .GapAfter = New Boolean(frameCount - 1) {},
                                                       .WithoutSharpness = New Boolean(frameCount - 1) {}}
            Dim sharp(frameCount - 1) As HashSet(Of Integer)
            For i = 0 To frameCount - 1
                sharp(i) = New HashSet(Of Integer)()
            Next
            Dim contrasted = 0
            For b = 0 To blocks - 1
                Dim best = 0.0F, least = Single.MaxValue, winner = -1
                For i = 0 To frameCount - 1
                    Dim values As Single() = Nothing
                    If Not _blockSharpness.TryGetValue(i, values) Then Continue For
                    If values(b) > best Then best = values(b) : winner = i
                    least = Math.Min(least, values(b))
                Next
                If winner < 0 OrElse best <= 0 OrElse best < ContrastRatio * least Then Continue For
                contrasted += 1
                result.WinShares(winner) += 1
                For i = 0 To frameCount - 1
                    Dim values As Single() = Nothing
                    If _blockSharpness.TryGetValue(i, values) AndAlso values(b) >= SharpFraction * best Then sharp(i).Add(b)
                Next
            Next
            result.ContrastBlocks = contrasted
            If contrasted = 0 Then Return result
            For i = 0 To frameCount - 1
                result.WinShares(i) /= contrasted
            Next
            For i = 0 To frameCount - 2
                Dim smaller = Math.Min(sharp(i).Count, sharp(i + 1).Count)
                If smaller = 0 Then Continue For
                Dim nextSharp = sharp(i + 1)
                Dim common = Enumerable.Count(sharp(i), Function(b) nextSharp.Contains(b))
                result.GapAfter(i) = common < GapOverlap * smaller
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
