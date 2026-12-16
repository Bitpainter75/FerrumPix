Imports System
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Das sichtbare Bayer-Mosaik einer RAW, wie LibRaw es ausgepackt hat, samt den Pegeln,
    ''' mit denen LibRaw danach rechnet. Eine Kopie: das Entrauschen auf dem Mosaik
    ''' (DenoiseModelServiceMosaic.vb) laeuft, waehrend LibRaw laengst wieder geschlossen ist.
    '''
    ''' Normiert wird (roh - Schwarz) / (Weiss - Schwarz), ohne Weissabgleich. Schwarz gilt je STELLE:
    ''' Grundwert, Wert je Farbe und ein sich wiederholendes Muster, wie in LibRaws Schwarzabzug.
    ''' Gehalten werden nur die Rohwerte (zwei Byte je Stelle); normiert wird beim Lesen. Als
    ''' Gleitkommabilder waeren Wert, Schwarz und Bereich das Sechsfache.</summary>
    Friend NotInheritable Class SensorMosaic

        ''' <summary>Breite und Hoehe in Sensorlage, also vor LibRaws Drehung.</summary>
        Public ReadOnly Width As Integer
        Public ReadOnly Height As Integer
        ''' <summary>Die Rohwerte, Zeile an Zeile ohne Rand.</summary>
        Public ReadOnly Samples As UShort()
        ''' <summary>LibRaws Drehung: 4 vertauscht die Achsen, 2 spiegelt die Zeilen, 1 die Spalten.</summary>
        Public ReadOnly Flip As Integer
        ''' <summary>Zeile und Spalte der ersten roten Stelle, je 0 oder 1.</summary>
        Public ReadOnly RedRow As Integer
        Public ReadOnly RedColumn As Integer

        Private ReadOnly _periodY As Integer
        Private ReadOnly _periodX As Integer
        ''' Schwarz und Bereich je Stelle, einmal je Wiederholung von Farbmuster und Schwarzmuster.
        Private ReadOnly _black As Single()
        Private ReadOnly _range As Single()

        Private Sub New(width As Integer, height As Integer, samples As UShort(), flip As Integer,
                        redRow As Integer, redColumn As Integer,
                        periodY As Integer, periodX As Integer, black As Single(), range As Single())
            Me.Width = width
            Me.Height = height
            Me.Samples = samples
            Me.Flip = flip
            Me.RedRow = redRow
            Me.RedColumn = redColumn
            _periodY = periodY
            _periodX = periodX
            _black = black
            _range = range
        End Sub

        ''' <summary>Das Mosaik aus Rohwerten und Pegeln, oder Nothing mit Grund, wenn es keines ist,
        ''' auf dem das Netz rechnen kann.</summary>
        ''' <param name="filters">LibRaws Farbmuster (iparams.filters).</param>
        ''' <param name="black">Grundwert des Schwarzpunkts.</param>
        ''' <param name="blackPerColor">Aufschlag je Farbe, vier Werte.</param>
        ''' <param name="blackPattern">Aufschlag je Stelle, <paramref name="patternRows"/> mal
        ''' <paramref name="patternColumns"/> Werte, oder Nothing.</param>
        ''' <param name="white">Der rohe Weisspunkt; gilt nur ohne <paramref name="fixedRange"/>.</param>
        ''' <param name="fixedRange">Tonumfang ueber dem Schwarzpunkt (params.user_sat), 0 fuer keinen.</param>
        Public Shared Function Create(width As Integer, height As Integer, samples As UShort(), filters As UInteger, flip As Integer,
                                      black As Integer, blackPerColor As Integer(),
                                      blackPattern As Integer(), patternRows As Integer, patternColumns As Integer,
                                      white As Integer, fixedRange As Integer, ByRef reason As String) As SensorMosaic
            reason = ""
            Dim redRow = 0, redColumn = 0
            If Not TryBayerPhase(filters, redRow, redColumn) Then
                reason = $"Muster {filters:X8} ist kein gewoehnliches Bayer-Muster"
                Return Nothing
            End If
            Dim hasPattern = blackPattern IsNot Nothing AndAlso patternRows > 0 AndAlso patternColumns > 0
            Dim periodY = If(hasPattern, EvenPeriod(patternRows), 2)
            Dim periodX = If(hasPattern, EvenPeriod(patternColumns), 2)
            Dim blacks(periodY * periodX - 1) As Single
            Dim ranges(periodY * periodX - 1) As Single
            For y = 0 To periodY - 1
                For x = 0 To periodX - 1
                    Dim site = black + blackPerColor(FilterIndex(filters, y, x))
                    If hasPattern Then site += blackPattern((y Mod patternRows) * patternColumns + x Mod patternColumns)
                    Dim range = If(fixedRange > 0, fixedRange, white - site)
                    If range <= 0 Then
                        reason = $"Weisspunkt {white} liegt nicht ueber dem Schwarzpunkt {site}"
                        Return Nothing
                    End If
                    blacks(y * periodX + x) = site
                    ranges(y * periodX + x) = range
                Next
            Next
            Return New SensorMosaic(width, height, samples, flip, redRow, redColumn, periodY, periodX, blacks, ranges)
        End Function

        Private Shared Function EvenPeriod(length As Integer) As Integer
            Return If((length And 1) = 0, length, length * 2)
        End Function

        ''' <summary>LibRaws Farbnummer einer Stelle: 0 Rot, 1 Gruen, 2 Blau, 3 das zweite Gruen.</summary>
        Private Shared Function FilterIndex(filters As UInteger, y As Integer, x As Integer) As Integer
            Return CInt((filters >> ((((y << 1) And 14) Or (x And 1)) << 1)) And 3UI)
        End Function

        ''' <summary>Ist das Muster EIN 2x2-Feld aus Rot, zweimal Gruen und Blau, und wo steht Rot?
        ''' LibRaws Muster reicht ueber acht Zeilen. Nur wenn sich dasselbe Feld darin viermal
        ''' wiederholt und die Gruenen ueber Eck liegen, ist es ein gewoehnlicher Bayer-Sensor. Ein
        ''' Vierfach-Bayer (2x2 gleiche Stellen) und jedes andere Muster faellt hier heraus.</summary>
        Public Shared Function TryBayerPhase(filters As UInteger, ByRef redRow As Integer, ByRef redColumn As Integer) As Boolean
            Dim field = CULng(filters And &HFFUI)
            If field * &H1010101UL <> CULng(filters) Then Return False
            For y = 0 To 1
                For x = 0 To 1
                    If FilterIndex(filters, y, x) = 0 AndAlso FilterIndex(filters, y Xor 1, x Xor 1) = 2 AndAlso
                       (FilterIndex(filters, y, x Xor 1) And 1) = 1 AndAlso (FilterIndex(filters, y Xor 1, x) And 1) = 1 Then
                        redRow = y
                        redColumn = x
                        Return True
                    End If
                Next
            Next
            Return False
        End Function

        ''' <summary>0 Rot, 1 Gruen, 2 Blau.</summary>
        Public Function ColorAt(y As Integer, x As Integer) As Integer
            Return ((y Xor RedRow) And 1) + ((x Xor RedColumn) And 1)
        End Function

        ''' <summary>Der normierte Wert einer Stelle, NICHT geklemmt: unter Schwarz ist er negativ.</summary>
        Public Function ValueAt(y As Integer, x As Integer) As Single
            Dim level = (y Mod _periodY) * _periodX + x Mod _periodX
            Return (CSng(Samples(y * Width + x)) - _black(level)) / _range(level)
        End Function

        ''' <summary>Steht diese helle Stelle ALLEIN, ist sie also ein heisser Pixel und kein Licht? Ein echtes
        ''' Licht trifft durch das Objektiv immer mehrere Stellen, auch die der anderen Farben.
        ''' Allein heisst: die acht direkten Nachbarn und die acht gleichfarbigen im Abstand zwei bleiben
        ''' unter einem Viertel ihres Werts, und die direkten liegen im Mittel hoechstens 0,02 ueber den
        ''' Stellen ihrer Farbe zwei Schritte weiter aussen. Ohne die zweite Bedingung gingen kleine
        ''' scharfe Glanzpunkte mit: ihr Schein hebt die Nachbarn, ein heisser Pixel nicht. Im Zweifel
        ''' und am aeussersten Rand False.</summary>
        Public Function IsSingleBrightSite(y As Integer, x As Integer) As Boolean
            If y < 3 OrElse x < 3 OrElse y >= Height - 3 OrElse x >= Width - 3 Then Return False
            Dim limit = 0.25F * ValueAt(y, x)
            Dim lift = 0.0F
            For dy = -1 To 1
                For dx = -1 To 1
                    If dy = 0 AndAlso dx = 0 Then Continue For
                    Dim near = ValueAt(y + dy, x + dx)
                    If near >= limit OrElse ValueAt(y + 2 * dy, x + 2 * dx) >= limit Then Return False
                    lift += near - ValueAt(y + 3 * dy, x + 3 * dx)
                Next
            Next
            Return lift < 8.0F * 0.02F
        End Function

        ''' <summary>Der Wert, den die acht gleichfarbigen Nachbarn einer Stelle nahelegen. Nicht fuer die
        ''' zwei aeussersten Zeilen und Spalten.</summary>
        Public Function SameColorMean(y As Integer, x As Integer) As Single
            Dim sum = 0.0F
            For dy = -2 To 2 Step 2
                For dx = -2 To 2 Step 2
                    If dy <> 0 OrElse dx <> 0 Then sum += ValueAt(y + dy, x + dx)
                Next
            Next
            Return sum / 8.0F
        End Function

        ''' <summary>Eine ganze Zeile normiert, mit <paramref name="clamped"/> unten bei 0 geklemmt, wie das
        ''' Netz sie sieht.</summary>
        Public Sub ReadRow(y As Integer, target As Single(), offset As Integer, clamped As Boolean)
            Dim source = y * Width
            Dim levelRow = (y Mod _periodY) * _periodX
            Dim column = 0
            For x = 0 To Width - 1
                Dim level = levelRow + column
                Dim value = (CSng(Samples(source + x)) - _black(level)) / _range(level)
                target(offset + x) = If(clamped, MathF.Max(0.0F, value), value)
                column += 1
                If column = _periodX Then column = 0
            Next
        End Sub

        ''' <summary>Ein normierter Wert zurueck als Rohwert dieser Stelle.</summary>
        Public Function ToSample(y As Integer, x As Integer, value As Single) As UShort
            Dim level = (y Mod _periodY) * _periodX + x Mod _periodX
            Dim raw = MathF.Round(value * _range(level) + _black(level))
            If Not raw > 0.0F Then Return 0US
            If raw >= 65535.0F Then Return 65535US
            Return CUShort(raw)
        End Function

        ''' <summary>Breite und Hoehe nach LibRaws Drehung, also die des entwickelten Bildes.</summary>
        Public ReadOnly Property OrientedWidth As Integer
            Get
                Return If((Flip And 4) <> 0, Height, Width)
            End Get
        End Property

        Public ReadOnly Property OrientedHeight As Integer
            Get
                Return If((Flip And 4) <> 0, Width, Height)
            End Get
        End Property

        ''' <summary>Die Mittel des Mosaiks je 16er Zelle des entwickelten (gedrehten) Bildes und je
        ''' Farbe, UNGEKLEMMT. Daran holt der Abgleich nach dem Netz die Helligkeit grober Flaechen
        ''' zurueck (DenoiseModelServiceMosaicLevels.vb): ein Mittel ueber das Mosaik kennt die
        ''' Anhebung nicht, die das Klemmen unter Schwarz in tiefen Schatten erzeugt.</summary>
        Public Function CollectCells() As MosaicCells
            Dim cells As New MosaicCells(OrientedWidth, OrientedHeight)
            Dim swapped = (Flip And 4) <> 0, mirrorRows = (Flip And 2) <> 0, mirrorColumns = (Flip And 1) <> 0
            Parallel.For(0, cells.GridHeight,
                Sub(by)
                    For oy = by * MosaicCells.Edge To Math.Min(cells.Height, (by + 1) * MosaicCells.Edge) - 1
                        For ox = 0 To cells.Width - 1
                            Dim y = If(swapped, ox, oy)
                            Dim x = If(swapped, oy, ox)
                            If mirrorRows Then y = Height - 1 - y
                            If mirrorColumns Then x = Width - 1 - x
                            Dim i = (by * cells.GridWidth + ox \ MosaicCells.Edge) * 3 + ColorAt(y, x)
                            Dim v = ValueAt(y, x)
                            cells.Sum(i) += v
                            cells.Count(i) += 1
                            If v < 0.0F Then cells.BelowBlack(i) += 1
                        Next
                    Next
                End Sub)
            Return cells
        End Function

    End Class

    ''' <summary>Summen des Mosaiks je Zelle und Farbe (<see cref="SensorMosaic.CollectCells"/>).</summary>
    Friend NotInheritable Class MosaicCells

        ''' <summary>Kantenlaenge einer Zelle in Bildpunkten.</summary>
        Public Const Edge As Integer = 16

        Public ReadOnly Width As Integer
        Public ReadOnly Height As Integer
        Public ReadOnly GridWidth As Integer
        Public ReadOnly GridHeight As Integer
        Public ReadOnly Sum As Double()
        Public ReadOnly Count As Integer()
        ''' <summary>Wie viele Stellen der Zelle unter dem Schwarzpunkt liegen.</summary>
        Public ReadOnly BelowBlack As Integer()

        Public Sub New(width As Integer, height As Integer)
            Me.Width = width
            Me.Height = height
            GridWidth = (width + Edge - 1) \ Edge
            GridHeight = (height + Edge - 1) \ Edge
            Dim cells = GridWidth * GridHeight
            Sum = New Double(cells * 3 - 1) {}
            Count = New Integer(cells * 3 - 1) {}
            BelowBlack = New Integer(cells * 3 - 1) {}
        End Sub

        ''' <summary>Das Mittel, oder NaN fuer eine Zelle ohne Stelle dieser Farbe (nur in einem
        ''' Randstreifen von einem Punkt moeglich).</summary>
        Public Function Mean(cell As Integer, color As Integer) As Double
            Dim n = Count(cell * 3 + color)
            Return If(n > 0, Sum(cell * 3 + color) / n, Double.NaN)
        End Function

    End Class

End Namespace
