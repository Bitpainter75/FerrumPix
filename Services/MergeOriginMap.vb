Imports System

Namespace Services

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
            For cy = 0 To Height - 1
                Dim y = Math.Min(SourceHeight - 1, cy * CellSize + CellSize \ 2)
                For cx = 0 To Width - 1
                    Dim x = Math.Min(SourceWidth - 1, cx * CellSize + CellSize \ 2)
                    Dim c = cy * Width + cx
                    Dim v = values(y * SourceWidth + x)
                    Dim w = If(cumulative, v - _previous(c), v)
                    If cumulative Then _previous(c) = v
                    If w > _best(c) Then
                        _best(c) = w
                        Origin(c) = CByte(frameIndex)
                    End If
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
