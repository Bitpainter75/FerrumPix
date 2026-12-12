Imports System

Namespace Services

    ''' <summary>
    ''' Der Verlauf am Rand der Masken, die ein XMP-Preset beschreibt (crs "Mask/CircularGradient" und
    ''' "Mask/Gradient"), und die Form eines Pinseltupfers ("Mask/Paint"), so wie das Referenzprogramm
    ''' sie zeichnet. Gemessen, nicht hergeleitet
    ''' (Diagnostics/Maskenmessung, ergebnisse/kantenprofil.tsv).
    ''' </summary>
    Friend NotInheritable Class PresetMaskProfile

        Private Sub New()
        End Sub

        Private Shared ReadOnly FeatherSteps As Double() = {0, 5, 10, 20, 25, 30, 40, 50, 60, 70, 75, 80, 90, 100}

        ''' Abstand zweier Spalten in Halbmessern: Deckung bei 0,00, 0,05, 0,10 und so weiter.
        Private Const DistanceStep As Double = 0.05

        ''' Je Zeile eine weiche Kante aus FeatherSteps. Die Kante reicht ueber den Rahmen (1,0) hinaus.
        Private Shared ReadOnly Coverage As Double()() = {
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.309, 0, 0, 0, 0, 0, 0, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.996, 0.94, 0.219, 0, 0, 0, 0, 0, 0, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.996, 0.982, 0.959, 0.886, 0.669, 0.215, 0.022, 0, 0, 0, 0, 0, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.989, 0.972, 0.955, 0.922, 0.875, 0.807, 0.706, 0.571, 0.4, 0.213, 0.086, 0.034, 0.014, 0.003, 0, 0, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.984, 0.966, 0.944, 0.908, 0.859, 0.794, 0.712, 0.608, 0.484, 0.348, 0.211, 0.108, 0.053, 0.025, 0.013, 0.002, 0, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 0.996, 0.981, 0.964, 0.942, 0.901, 0.852, 0.794, 0.718, 0.631, 0.533, 0.429, 0.316, 0.208, 0.125, 0.07, 0.037, 0.019, 0.011, 0, 0},
            New Double() {1, 1, 1, 1, 1, 0.999, 0.988, 0.977, 0.965, 0.946, 0.915, 0.875, 0.828, 0.763, 0.693, 0.612, 0.528, 0.441, 0.355, 0.275, 0.202, 0.139, 0.094, 0.059, 0.036, 0.019, 0.01, 0},
            New Double() {1, 1, 1, 1, 1, 0.983, 0.981, 0.968, 0.953, 0.928, 0.894, 0.854, 0.795, 0.727, 0.649, 0.565, 0.481, 0.397, 0.322, 0.252, 0.193, 0.142, 0.103, 0.071, 0.048, 0.029, 0.016, 0},
            New Double() {1, 1, 0.995, 0.973, 0.968, 0.95, 0.932, 0.91, 0.883, 0.858, 0.821, 0.778, 0.723, 0.658, 0.589, 0.513, 0.438, 0.362, 0.295, 0.233, 0.18, 0.136, 0.097, 0.069, 0.045, 0.028, 0.015, 0},
            New Double() {1, 1, 0.978, 0.96, 0.936, 0.905, 0.878, 0.854, 0.823, 0.792, 0.75, 0.703, 0.649, 0.592, 0.527, 0.462, 0.391, 0.327, 0.268, 0.213, 0.166, 0.125, 0.092, 0.064, 0.043, 0.026, 0.014, 0},
            New Double() {1, 1, 0.973, 0.945, 0.917, 0.881, 0.861, 0.826, 0.79, 0.755, 0.714, 0.667, 0.614, 0.556, 0.496, 0.435, 0.367, 0.311, 0.252, 0.204, 0.158, 0.121, 0.088, 0.062, 0.042, 0.024, 0.013, 0},
            New Double() {1, 1, 0.968, 0.935, 0.897, 0.872, 0.835, 0.797, 0.754, 0.721, 0.677, 0.627, 0.58, 0.522, 0.466, 0.408, 0.347, 0.293, 0.24, 0.193, 0.152, 0.115, 0.084, 0.059, 0.039, 0.023, 0.012, 0},
            New Double() {1, 0.995, 0.949, 0.906, 0.865, 0.828, 0.783, 0.737, 0.694, 0.649, 0.603, 0.556, 0.503, 0.458, 0.404, 0.356, 0.303, 0.256, 0.214, 0.174, 0.137, 0.105, 0.078, 0.056, 0.038, 0.023, 0.011, 0},
            New Double() {1, 0.991, 0.939, 0.884, 0.834, 0.788, 0.734, 0.687, 0.631, 0.58, 0.53, 0.48, 0.432, 0.386, 0.344, 0.302, 0.258, 0.222, 0.188, 0.152, 0.125, 0.096, 0.072, 0.051, 0.036, 0.019, 0.005, 0}}

        ''' Ab hier ist die Maske leer, gleich wie weich (letzte Spalte der Tabelle).
        Private Const OuterEnd As Double = 1.35

        ''' <summary>Deckung eines Kreisverlaufs. <paramref name="distance"/>: Abstand von der Mitte in
        ''' Halbmessern (1 = auf dem Rahmen), <paramref name="feather"/>: weiche Kante 0 bis 100.</summary>
        Friend Shared Function Radial(distance As Double, feather As Double) As Double
            If distance <= 0 Then Return 1.0
            If distance >= OuterEnd Then Return 0.0
            If feather <= 0 Then Return If(distance <= 1.0, 1.0, 0.0)
            Dim row = 0
            While row < FeatherSteps.Length - 2 AndAlso feather > FeatherSteps(row + 1)
                row += 1
            End While
            Dim ty = Math.Min(1.0, (feather - FeatherSteps(row)) / (FeatherSteps(row + 1) - FeatherSteps(row)))
            Dim position = distance / DistanceStep
            Dim column = Math.Min(Coverage(row).Length - 2, CInt(Math.Floor(position)))
            Dim tx = Math.Min(1.0, position - column)
            Dim upper = Coverage(row)(column) + tx * (Coverage(row)(column + 1) - Coverage(row)(column))
            Dim lower = Coverage(row + 1)(column) + tx * (Coverage(row + 1)(column + 1) - Coverage(row + 1)(column))
            Return upper + ty * (lower - upper)
        End Function

        ''' <summary>Deckung eines linearen Verlaufs, <paramref name="t"/> von 0 (Zero) bis 1 (Full):
        ''' weich an beiden Enden und in der Mitte etwas unter der Haelfte (0,44).</summary>
        Friend Shared Function Linear(t As Double) As Double
            If t <= 0 Then Return 0.0
            If t >= 1 Then Return 1.0
            Return Math.Pow(t * t * (3.0 - 2.0 * t), 1.18)
        End Function

        ''' Haerten (crs:CenterWeight) der Zeilen von DabCoverage: 0, 1/8 und so weiter bis 1.
        Private Const DabHardnessSteps As Integer = 8

        ''' Deckung eines Pinseltupfers bei vollem Fluss, je Zeile eine Haerte, Abstand von der Mitte in
        ''' Radien: 0,00, 0,05 bis 1,00 (gemessen, Stellungen "pinselform"). Ab dem Radius ist nichts.
        Private Shared ReadOnly DabCoverage As Double()() = {
            New Double() {1, 0.982, 0.922, 0.827, 0.708, 0.584, 0.462, 0.349, 0.255, 0.183, 0.129, 0.089, 0.064, 0.047, 0.034, 0.023, 0.014, 0.007, 0, 0, 0},
            New Double() {1, 0.99, 0.953, 0.906, 0.834, 0.753, 0.668, 0.576, 0.49, 0.406, 0.33, 0.262, 0.208, 0.161, 0.125, 0.094, 0.068, 0.044, 0.021, 0.006, 0},
            New Double() {1, 1, 0.983, 0.953, 0.92, 0.873, 0.822, 0.766, 0.705, 0.639, 0.568, 0.496, 0.424, 0.352, 0.284, 0.222, 0.164, 0.114, 0.064, 0.021, 0},
            New Double() {1, 1, 0.992, 0.984, 0.963, 0.941, 0.921, 0.891, 0.857, 0.819, 0.772, 0.718, 0.653, 0.579, 0.494, 0.402, 0.308, 0.219, 0.131, 0.047, 0},
            New Double() {1, 1, 1, 0.995, 0.988, 0.981, 0.972, 0.96, 0.94, 0.926, 0.905, 0.872, 0.83, 0.773, 0.7, 0.603, 0.486, 0.355, 0.22, 0.084, 0},
            New Double() {1, 1, 1, 1, 1, 1, 0.995, 0.989, 0.985, 0.977, 0.969, 0.956, 0.938, 0.903, 0.854, 0.776, 0.662, 0.511, 0.331, 0.135, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.997, 0.987, 0.982, 0.967, 0.941, 0.896, 0.807, 0.666, 0.459, 0.199, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.992, 0.984, 0.962, 0.91, 0.798, 0.593, 0.274, 0},
            New Double() {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.991, 0.966, 0.896, 0.722, 0.363, 0}}

        ''' Stufen der Nachschlagetabelle eines Tupfers.
        Friend Const DabFalloffSteps As Integer = 2048

        ''' <summary>Der Abfall eines Pinseltupfers mit dieser Haerte (0 bis 1) als Tabelle ueber das
        ''' QUADRAT des Abstands in Radien, Eintrag i fuer i / <see cref="DabFalloffSteps"/>: so
        ''' kommt die Schleife ueber die Bildpunkte ohne Wurzel aus.</summary>
        Friend Shared Function DabFalloff(hardness As Double) As Single()
            Dim position = Math.Max(0.0, Math.Min(1.0, hardness)) * DabHardnessSteps
            Dim row = Math.Min(DabHardnessSteps - 1, CInt(Math.Floor(position)))
            Dim ty = position - row
            Dim table = New Single(DabFalloffSteps) {}
            For i = 0 To DabFalloffSteps - 1
                Dim distance = Math.Sqrt(i / CDbl(DabFalloffSteps)) / DistanceStep
                Dim column = Math.Min(DabCoverage(row).Length - 2, CInt(Math.Floor(distance)))
                Dim tx = distance - column
                Dim upper = DabCoverage(row)(column) + tx * (DabCoverage(row)(column + 1) - DabCoverage(row)(column))
                Dim lower = DabCoverage(row + 1)(column) + tx * (DabCoverage(row + 1)(column + 1) - DabCoverage(row + 1)(column))
                table(i) = CSng(upper + ty * (lower - upper))
            Next
            Return table
        End Function

        ''' <summary>Was ein Tupfer bei diesem Fluss (crs:Flow, 0 bis 1) in seiner Mitte hinterlaesst:
        ''' d / (1 - d) = f / (1 - f) / 8, gemessen an 14 Stufen auf 0,01 genau.</summary>
        Friend Shared Function DabDeposit(flow As Double) As Double
            If flow <= 0 Then Return 0.0
            If flow >= 1 Then Return 1.0
            Return flow / 8.0 / (1.0 - flow + flow / 8.0)
        End Function

    End Class

End Namespace
