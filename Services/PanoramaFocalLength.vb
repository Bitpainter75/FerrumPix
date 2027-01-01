Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Der Startwert der Brennweite in Punkten: aus den Aufnahmedaten, sonst aus den Homographien zwischen
    ''' den Aufnahmen, sonst angenommen. Der Ausgleich verbessert ihn danach.
    ''' </summary>
    Friend NotInheritable Class PanoramaFocalLength

        Private Sub New()
        End Sub

        ''' <summary>Diagonale des Kleinbilds in Millimetern.</summary>
        Private Const FilmDiagonalMm As Double = 43.266615305567875
        Private Const AssumedFocalLength35mm As Double = 35.0
        ''' <summary>Brennweiten ausserhalb dieser Anteile der Diagonale (rund 6 bis 1300 mm Kleinbild) gelten
        ''' als Unsinn.</summary>
        Private Const MinDiagonalShare As Double = 0.14
        Private Const MaxDiagonalShare As Double = 30.0
        ''' <summary>So weit auseinander (Verhaeltnis) gelten Brennweiten als verschieden, das Runden der Angaben
        ''' schon abgezogen (<see cref="AreMixed"/>).</summary>
        Private Const MixedRatio As Double = 1.03
        ''' <summary>So weit muss die Bildmitte wandern (Anteil der Diagonale), damit eine Homographie etwas
        ''' ueber die Brennweite sagt.</summary>
        Private Const MinCenterTravel As Double = 0.05

        Public Shared Function Choose(frames As IReadOnlyList(Of PanoramaFrame), metadata As IReadOnlyList(Of PanoramaFrameMetadata),
                                      group As IReadOnlyList(Of Integer), homographyEstimate As Double) As (FocalLength As Double, Source As PanoramaFocalSource, Mixed As Boolean)
            Dim diagonal = DiagonalOf(frames(group(0)))
            If metadata IsNot Nothing Then
                For Each source In {PanoramaFocalSource.FilmEquivalent, PanoramaFocalSource.SensorSize, PanoramaFocalSource.CameraCropFactor}
                    Dim values As New List(Of Double)()
                    For Each index In group
                        Dim value = FromMetadata(If(index < metadata.Count, metadata(index), Nothing), source, diagonal)
                        If IsSane(value, diagonal) Then values.Add(value)
                    Next
                    If values.Count > 0 Then Return (PanoramaMath.Median(values), source, AreMixed(group.Where(Function(i) i < metadata.Count).Select(Function(i) metadata(i))))
                Next
            End If
            If IsSane(homographyEstimate, diagonal) Then Return (homographyEstimate, PanoramaFocalSource.Homographies, False)
            Return (AssumedFocalLength35mm / FilmDiagonalMm * diagonal, PanoramaFocalSource.Assumed, False)
        End Function

        ''' <summary>
        ''' Nennen die Aufnahmedaten verschiedene Brennweiten, auch wenn jede Angabe so guenstig wie moeglich gerundet
        ''' ist? Gilt fuer Aufnahmen derselben Kamera. Verglichen wird die Kleinbildangabe, und nur wenn sie einer
        ''' Aufnahme fehlt, die Brennweite des Objektivs. Aufnahmen ohne Angaben zaehlen nicht mit.
        '''
        ''' Die Bilder selbst entscheiden hier nichts: ohne Angaben ist die Brennweite der Ausrichtung auch bei
        ''' festem Objektiv so unsicher (bis rund 15 Prozent Spielraum) wie nach einem kleinen Zoom.
        ''' </summary>
        Public Shared Function AreMixed(shots As IEnumerable(Of PanoramaFrameMetadata)) As Boolean
            Dim hasFilm = Function(shot As PanoramaFrameMetadata) IsSane(shot.FocalLength35mm, FilmDiagonalMm)
            Dim known = shots.Where(Function(s) s IsNot Nothing AndAlso (s.FocalLengthMm > 0 OrElse hasFilm(s))).ToList()
            Dim values = If(known.All(hasFilm), known.Select(Function(s) s.FocalLength35mm),
                            known.Where(Function(s) s.FocalLengthMm > 0).Select(Function(s) s.FocalLengthMm)).ToList()
            If values.Count < 2 Then Return False
            Return values.Max(Function(v) v - RoundingOf(v)) > values.Min(Function(v) v + RoundingOf(v)) * MixedRatio
        End Function

        ''' <summary>So weit kann der wahre Wert von der Angabe abliegen: ganze Millimeter oder eine Stelle nach dem
        ''' Komma.</summary>
        Private Shared Function RoundingOf(value As Double) As Double
            Return If(Math.Abs(value - Math.Round(value)) < 0.001, 0.5, 0.05)
        End Function

        Private Shared Function DiagonalOf(frame As PanoramaFrame) As Double
            Return Math.Sqrt(CDbl(frame.Width) * frame.Width + CDbl(frame.Height) * frame.Height)
        End Function

        Private Shared Function IsSane(value As Double, diagonal As Double) As Boolean
            Return value >= MinDiagonalShare * diagonal AndAlso value <= MaxDiagonalShare * diagonal
        End Function

        ''' <summary>Alle drei Wege rechnen ueber die Diagonale; sie ist bei Hoch- und Querformat dieselbe,
        ''' die Drehung aus den Aufnahmedaten spielt deshalb keine Rolle.</summary>
        Private Shared Function FromMetadata(data As PanoramaFrameMetadata, source As PanoramaFocalSource, diagonal As Double) As Double
            If data Is Nothing Then Return 0.0
            Select Case source
                Case PanoramaFocalSource.FilmEquivalent
                    Return data.FocalLength35mm / FilmDiagonalMm * diagonal
                Case PanoramaFocalSource.SensorSize
                    Return If(data.SensorDiagonalMm > 0, data.FocalLengthMm / data.SensorDiagonalMm * diagonal, 0.0)
                Case PanoramaFocalSource.CameraCropFactor
                    Return data.FocalLengthMm * data.CropFactor / FilmDiagonalMm * diagonal
            End Select
            Return 0.0
        End Function

        ''' <summary>Median der Brennweiten aus den Homographien der gueltigen Paare; NaN ohne brauchbares.</summary>
        Public Shared Function FromHomographies(frames As IReadOnlyList(Of PanoramaFrame), pairs As IEnumerable(Of PanoramaPair)) As Double
            Dim values As New List(Of Double)()
            For Each pair In pairs
                Dim value = FromHomography(pair.Transform, frames(pair.First), frames(pair.Second))
                If Not Double.IsNaN(value) Then values.Add(value)
            Next
            Return PanoramaMath.Median(values)
        End Function

        ''' <summary>
        ''' Brennweite aus einer Homographie zweier nur gedrehter Aufnahmen (Szeliski und Shum 1997).
        ''' Mit den Bildmitten als Ursprung ist H = K2 R K1^-1 bis auf einen Faktor, K = diag(f, f, 1).
        ''' H K1 = K2 R: die ersten beiden Zeilen links stehen senkrecht aufeinander und sind gleich lang, das
        ''' ergibt f der ersten Aufnahme. K2^-1 H = R K1^-1: dasselbe fuer die ersten beiden Spalten ergibt f der
        ''' zweiten. Je Aufnahme zaehlt die Gleichung mit dem groesseren Nenner, zusammen das geometrische
        ''' Mittel. NaN, wenn die Drehung zu klein oder ein Quadrat negativ ist.
        ''' </summary>
        Friend Shared Function FromHomography(transform As Double(), first As PanoramaFrame, second As PanoramaFrame) As Double
            If transform Is Nothing Then Return Double.NaN
            Dim diagonal = DiagonalOf(first)
            Dim cx1 = (first.Width - 1) / 2.0, cy1 = (first.Height - 1) / 2.0
            Dim cx2 = (second.Width - 1) / 2.0, cy2 = (second.Height - 1) / 2.0
            Dim fromCenter = {1.0, 0.0, cx1, 0.0, 1.0, cy1, 0.0, 0.0, 1.0}
            Dim toCenter = {1.0, 0.0, -cx2, 0.0, 1.0, -cy2, 0.0, 0.0, 1.0}
            Dim h = PanoramaMath.Multiply(toCenter, PanoramaMath.Multiply(transform, fromCenter))
            Dim travel = Math.Sqrt(h(2) * h(2) + h(5) * h(5)) / Math.Abs(h(8))
            If Not (travel >= MinCenterTravel * diagonal) Then Return Double.NaN
            ' Zeilen: f^2 (h0 h3 + h1 h4) + h2 h5 = 0 und f^2 (h0^2 + h1^2 - h3^2 - h4^2) = h5^2 - h2^2.
            Dim squaredFirst = BetterQuotient(-h(2) * h(5), h(0) * h(3) + h(1) * h(4),
                                              h(5) * h(5) - h(2) * h(2), h(0) * h(0) + h(1) * h(1) - h(3) * h(3) - h(4) * h(4))
            ' Spalten: (h0 h1 + h3 h4) / f^2 + h6 h7 = 0 und (h0^2 + h3^2 - h1^2 - h4^2) / f^2 = h7^2 - h6^2.
            Dim squaredSecond = BetterQuotient(-(h(0) * h(1) + h(3) * h(4)), h(6) * h(7),
                                               h(0) * h(0) + h(3) * h(3) - h(1) * h(1) - h(4) * h(4), h(7) * h(7) - h(6) * h(6))
            If Not (squaredFirst > 0 AndAlso squaredSecond > 0) Then Return Double.NaN
            Dim value = Math.Sqrt(Math.Sqrt(squaredFirst) * Math.Sqrt(squaredSecond))
            Return If(IsSane(value, diagonal), value, Double.NaN)
        End Function

        Private Shared Function BetterQuotient(numeratorA As Double, denominatorA As Double, numeratorB As Double, denominatorB As Double) As Double
            If Math.Abs(denominatorA) > Math.Abs(denominatorB) Then Return numeratorA / denominatorA
            Return numeratorB / denominatorB
        End Function
    End Class

End Namespace
