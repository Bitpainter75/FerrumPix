Imports System

Namespace Services

    ''' <summary>
    ''' Was je Aufnahme am Objektiv ausgeglichen wird, an einem Punkt der UNKORRIGIERTEN Aufnahme.
    '''
    ''' DIE VERZEICHNUNG IST NICHT DABEI, auch wenn das Profil eine kennt: die Lage ist an den Aufnahmen
    ''' gemessen, wie die Datei sie liefert, und ihr k1 (<see cref="PanoramaCamera"/>) enthaelt die ganze
    ''' Verzeichnung schon. Ein Profil dazu glich sie doppelt aus. Vignette und Farbquerfehler stehen in den
    ''' Kennlinien am Radius der unkorrigierten Aufnahme (wie LinearDngConversionService.ApplyLensCorrection)
    ''' und vertragen sich mit jeder Herkunft der Verzeichnung.
    ''' </summary>
    Friend NotInheritable Class PanoramaLens
        ''' <summary>Kleiner wird der Lichtrest einer Kennlinie nicht genommen: drei Blenden.</summary>
        Private Const LeastLight As Double = 0.125

        Private ReadOnly _lens As LensDataService.Korrektur
        Private ReadOnly _planeGains As DngGainMapService.PlaneGainSampler
        Private ReadOnly _norm As Double
        Private ReadOnly _centerX As Double
        Private ReadOnly _centerY As Double
        Private ReadOnly _cornerSquared As Double
        ''' <summary>Aus den Ueberlappungen geschaetzte Aufhellung, siehe PanoramaImage.ShadingQuadratic.</summary>
        Public Property ShadingQuadratic As Double
        Public Property ShadingQuartic As Double

        Public Sub New(lens As LensDataService.Korrektur, width As Integer, height As Integer)
            _norm = If(lens Is Nothing, 0.0, LensDataService.NormScaleFor(lens, width, height))
            _lens = If(_norm > 0.0, lens, Nothing)
            If HasVignetting Then _planeGains = _lens.GainMaps?.SamplerForReduced(width, height, _lens.VignettingStrength)
            _centerX = (width - 1) / 2.0
            _centerY = (height - 1) / 2.0
            _cornerSquared = _centerX * _centerX + _centerY * _centerY
        End Sub

        Public ReadOnly Property HasVignetting As Boolean
            Get
                Return _lens IsNot Nothing AndAlso _lens.HasVignetting
            End Get
        End Property

        Public ReadOnly Property HasFringe As Boolean
            Get
                Return _lens IsNot Nothing AndAlso _lens.HasChromaticAberration
            End Get
        End Property

        Public ReadOnly Property Name As String
            Get
                Return If(HasVignetting OrElse HasFringe, If(_lens.LensName, ""), "")
            End Get
        End Property

        ''' <summary>Quadrat des Abstands von der Bildmitte, 1 in der Ecke.</summary>
        Public Function RadiusSquared(x As Double, y As Double) As Double
            Return ((x - _centerX) * (x - _centerX) + (y - _centerY) * (y - _centerY)) / _cornerSquared
        End Function

        ''' <summary>Der Faktor, der den Lichtabfall an diesem Punkt aufhebt.</summary>
        Public Function Brightening(x As Double, y As Double) As Double
            Dim s = RadiusSquared(x, y)
            Dim result = 1.0
            If ShadingQuadratic <> 0.0 OrElse ShadingQuartic <> 0.0 Then result = Math.Exp(s * (ShadingQuadratic + s * ShadingQuartic))
            If HasVignetting Then
                result /= Math.Max(LeastLight, LensDataService.VignettingFactor(_lens, Math.Sqrt(s * _cornerSquared) * _norm * _lens.CornerScale))
            End If
            Return result
        End Function

        ''' <summary>Traegt die Datei Verstaerkungskarten je Kanal (OpcodeList3)? Sie gehoeren zur
        ''' Vignettierung und kommen zu <see cref="Brightening"/> dazu.</summary>
        Public ReadOnly Property HasPlaneGains As Boolean
            Get
                Return _planeGains IsNot Nothing
            End Get
        End Property

        ''' <summary>Die Verstaerkung je Kanal aus den Karten; nur mit <see cref="HasPlaneGains"/>.</summary>
        Public Sub PlaneGainsAt(x As Double, y As Double, ByRef red As Single, ByRef green As Single, ByRef blue As Single)
            _planeGains.GainsAt(x, y, red, green, blue)
        End Sub

        ''' <summary>Der Abstand von der Mitte, an dem Rot bzw. Blau statt am Punkt (x, y) steht, als
        ''' Vielfaches.</summary>
        Public Function Fringe(x As Double, y As Double, red As Boolean) As Double
            Return LensDataService.ChromaticAberrationFactor(_lens, Math.Sqrt(RadiusSquared(x, y) * _cornerSquared) * _norm, red)
        End Function

        Public ReadOnly Property CenterX As Double
            Get
                Return _centerX
            End Get
        End Property

        Public ReadOnly Property CenterY As Double
            Get
                Return _centerY
            End Get
        End Property
    End Class

End Namespace
