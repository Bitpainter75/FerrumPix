Imports System

Namespace Services

    ''' <summary>
    ''' Der Verlauf am Rand der Masken, die ein XMP-Preset beschreibt (crs "Mask/CircularGradient" und
    ''' "Mask/Gradient"), so wie ihn das Referenzprogramm zeichnet. Gemessen, nicht hergeleitet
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

    End Class

End Namespace
