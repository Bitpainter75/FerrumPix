Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>Woran die Bestimmung der Lage scheiterte. Die Oberflaeche macht daraus ihren Text.</summary>
    Public Enum PanoramaFailure
        None = 0
        ''' <summary>Weniger als zwei Aufnahmen.</summary>
        TooFewFrames = 1
        ''' <summary>Eine Aufnahme liess sich nicht lesen (<see cref="PanoramaAlignment.UnreadablePaths"/>).</summary>
        FrameUnreadable = 2
        ''' <summary>Die Aufnahmen haben verschiedene Masse (hoch und quer gemischt ist erlaubt).</summary>
        DifferentSizes = 3
        ''' <summary>Keine zwei Aufnahmen haben genug gemeinsam.</summary>
        NoOverlap = 4
        ''' <summary>Die Ausgleichsrechnung ging nicht auf.</summary>
        NotSolvable = 5
        ''' <summary>Die Reihe reicht weiter, als die Projektion abbilden kann (zu hoch oder, bei der
        ''' planaren, zu breit).</summary>
        ProjectionNotPossible = 6
        ''' <summary>Der freie Speicher reicht nicht, um eine Aufnahme zu lesen.</summary>
        NotEnoughMemory = 7
    End Enum

    ''' <summary>Wie die Aufnahmen auf die Leinwand kommen.</summary>
    Public Enum PanoramaProjectionKind
        ''' <summary>Auf eine Ebene: gerade Linien bleiben gerade, taugt bis rund 90 Grad.</summary>
        Planar = 0
        ''' <summary>Auf einen aufrechten Zylinder.</summary>
        Cylindrical = 1
    End Enum

    ''' <summary>Die Projektion, die verlangt wird.</summary>
    Public Enum PanoramaProjectionChoice
        Automatic = 0
        Planar = 1
        Cylindrical = 2
    End Enum

    ''' <summary>Woher der Startwert der Brennweite kam.</summary>
    Public Enum PanoramaFocalSource
        ''' <summary>Kleinbildangabe der Aufnahmedaten.</summary>
        FilmEquivalent = 0
        ''' <summary>Brennweite und Groesse der Sensorflaeche aus den Aufnahmedaten.</summary>
        SensorSize = 1
        ''' <summary>Brennweite und Formatfaktor der Kamera aus der Sammlung.</summary>
        CameraCropFactor = 2
        ''' <summary>Aus den Abbildungen zwischen den Aufnahmen geschaetzt.</summary>
        Homographies = 3
        ''' <summary>Angenommen: rund 35 mm Kleinbild.</summary>
        Assumed = 4
    End Enum

    Public NotInheritable Class PanoramaOptions
        Public Property Projection As PanoramaProjectionChoice = PanoramaProjectionChoice.Automatic
        ''' <summary>Eine gemeinsame radiale Verzeichnung k1 und den Versatz der optischen Mitte
        ''' mitrechnen, mit Rueckhaltung gegen 0.</summary>
        Public Property EstimateDistortion As Boolean = True
        ''' <summary>Mehr Bildpunkte bekommt kein Panorama. LibRaw entpackt eine Gleitkomma-DNG nur bis 2 GB
        ''' (178 Millionen Punkte); darunter laesst sich das Ergebnis auch mit anderen Programmen oeffnen, die LibRaw
        ''' benutzen, und als Aufnahme eines weiteren Zusammenfuegens laden.
        ''' <see cref="LinearLightImage.MaxPixels"/> gilt nur fuer fremde Dateien in linearem Licht.</summary>
        Public Const MaxResultPixels As Long = 175L * 1000L * 1000L
        ''' <summary>Hoechstzahl der Bildpunkte der Leinwand; darueber wird der Massstab kleiner.</summary>
        Public Property MaxCanvasPixels As Long = MaxResultPixels
    End Class

    ''' <summary>Zwei Aufnahmen, die sich ueberlappen.</summary>
    Public NotInheritable Class PanoramaPair
        ''' <summary>Stellen der beiden Aufnahmen in der Eingabe, First kleiner als Second.</summary>
        Public Property First As Integer
        Public Property Second As Integer
        ''' <summary>Alle gegenseitig naechsten Merkmale.</summary>
        Public Property Matches As Integer
        ''' <summary>Davon die in der Ueberlappung; gegen sie zaehlt die Regel fuer ein gueltiges Paar.</summary>
        Public Property OverlapMatches As Integer
        ''' <summary>Davon die, die die Abbildung traegt.</summary>
        Public ReadOnly Property Inliers As Integer
            Get
                Return Points.Count
            End Get
        End Property
        ''' <summary>Gilt das Paar, als Homographie nach der Regel von Brown und Lowe (2007) oder als reine
        ''' Drehung (<see cref="PanoramaRotationMatcher"/>)? Nur gueltige Paare kommen in
        ''' Gruppe und Ausgleich.</summary>
        Public Property Accepted As Boolean
        ''' <summary>Traegt das Paar zum Ergebnis bei? False bei ungueltigen, bei solchen ausserhalb der Gruppe
        ''' und bei denen, die wegen eines grossen Rests herausfielen.</summary>
        Public Property Used As Boolean
        ''' <summary>Quadratisches Mittel des Rests nach dem Ausgleich, in vollen Punkten, ueber beide
        ''' Richtungen; NaN, wenn nicht gerechnet. Bei einem herausgefallenen Paar der Wert, der dazu fuehrte.</summary>
        Public Property ResidualRms As Double = Double.NaN
        ''' <summary>Homographie in vollen Punkten: Punkt der ersten auf den der zweiten Aufnahme.</summary>
        Public Property Transform As Double()
        ''' <summary>Die tragenden Paare in vollen Punkten: (X, Y) in der ersten, (U, V) in der zweiten
        ''' Aufnahme.</summary>
        Friend Property Points As New List(Of (X As Double, Y As Double, U As Double, V As Double))()
        ''' <summary>Sitzen die Punkte auf Bruchteilen statt auf dem Raster der kleinen Fassung?</summary>
        Friend Property Refined As Boolean
        ''' <summary>Alle Treffer in vollen Punkten, tragend oder nicht.</summary>
        Friend Property AllPoints As New List(Of (X As Double, Y As Double, U As Double, V As Double))()
    End Class

    ''' <summary>Eine Luecke zwischen zwei nebeneinander liegenden Aufnahmen, in Stellen der Eingabe.</summary>
    Public NotInheritable Class PanoramaGap
        Public Property Left As Integer
        Public Property Right As Integer
        ''' <summary>Drehung nach rechts von der einen zur anderen, in Grad.</summary>
        Public Property Degrees As Double
        ''' <summary>Verbindet kein Paar ueber diese Stelle hinweg? Dann ist sie nicht gemessen, sondern nur, was
        ''' auf der anderen Seite des Kreises uebrig blieb. Sonst fehlen hier nur Aufnahmen.</summary>
        Public Property Unconnected As Boolean
    End Class

    ''' <summary>Das Ergebnis von <see cref="PanoramaAlignmentService"/>. Alle Stellen (Frames, Gruppe,
    ''' Paare) zaehlen in der Reihenfolge der Eingabe.</summary>
    Public NotInheritable Class PanoramaAlignment
        Public Property Failure As PanoramaFailure = PanoramaFailure.None
        Public ReadOnly Property Success As Boolean
            Get
                Return Failure = PanoramaFailure.None
            End Get
        End Property
        ''' <summary>Je Aufnahme die Kamera, Nothing fuer eine ausgelassene.</summary>
        Public Property Cameras As PanoramaCamera() = Array.Empty(Of PanoramaCamera)()
        ''' <summary>Die Aufnahmen in ihren kleinen Fassungen, fuer <see cref="PanoramaRenderService"/>.</summary>
        Friend Property Frames As IReadOnlyList(Of PanoramaFrame)
        ''' <summary>Die groesste zusammenhaengende Gruppe, aufsteigend.</summary>
        Public Property Group As New List(Of Integer)()
        ''' <summary>Die Aufnahmen, die zu keiner anderen der Gruppe passen.</summary>
        Public Property Omitted As New List(Of Integer)()
        ''' <summary>Dateien, die sich nicht lesen liessen.</summary>
        Public Property UnreadablePaths As New List(Of String)()
        ''' <summary>Alle geprueften Paare mit wenigstens einem Treffer.</summary>
        Public Property Pairs As New List(Of PanoramaPair)()
        ''' <summary>Quadratisches Mittel des Rests ueber alle benutzten Paare, in vollen Punkten.</summary>
        Public Property ResidualRms As Double = Double.NaN
        ''' <summary>Gemeinsame Brennweite in Punkten nach dem Ausgleich.</summary>
        Public Property FocalLength As Double
        ''' <summary>Ist die Brennweite nur grob bestimmt? Dann sind Bildwinkel und Woelbung der Reihe unsicher,
        ''' die Nachbarn passen trotzdem so gut wie moeglich.</summary>
        Public Property FocalLengthUncertain As Boolean
        ''' <summary>Um diesen Anteil koennte die Brennweite anders sein, ohne dass die Aufnahmen merklich
        ''' schlechter aufeinanderpassen.</summary>
        Public Property FocalLengthTolerance As Double
        ''' <summary>Der Startwert und seine Herkunft.</summary>
        Public Property InitialFocalLength As Double
        Public Property FocalSource As PanoramaFocalSource
        ''' <summary>Was die Homographien allein ergeben, zum Vergleich; NaN, wenn sie nichts hergeben.</summary>
        Public Property HomographyFocalLength As Double = Double.NaN
        ''' <summary>Nennen die Aufnahmedaten der Gruppe verschiedene Brennweiten
        ''' (<see cref="PanoramaFocalLength.AreMixed"/>)? Gerechnet wird trotzdem mit einer gemeinsamen.</summary>
        Public Property MixedFocalLengths As Boolean
        ''' <summary>Gemeinsame radiale Verzeichnung, 0 ohne.</summary>
        Public Property K1 As Double
        ''' <summary>Versatz der optischen Mitte gegen die Bildmitte in Punkten; 0, wenn hoch und quer
        ''' gemischt ist oder <see cref="PanoramaOptions.EstimateDistortion"/> aus.</summary>
        Public Property CenterShiftX As Double
        Public Property CenterShiftY As Double
        ''' <summary>Wurde der Horizont aus den Querachsen bestimmt? Sonst (etwa bei einer Reihe von unten nach
        ''' oben) steht das Bild nach dem Mittel der Kameras.</summary>
        Public Property HorizonFromAxes As Boolean
        ''' <summary>Projektion samt Leinwand; Nothing ohne Ergebnis.</summary>
        Public Property Projection As PanoramaProjection
        ''' <summary>Bildwinkel der ganzen Reihe in Grad: waagerecht rundum, senkrecht vom tiefsten zum
        ''' hoechsten Punkt.</summary>
        Public Property HorizontalDegrees As Double
        Public Property VerticalDegrees As Double
        ''' <summary>Die Reihe schliesst sich zum Kreis. Die Leinwand ist dann der Zylinder, hinter der Mitte
        ''' aufgeschnitten; dass linker und rechter Rand aneinanderpassen, nutzt sie nicht.</summary>
        Public Property IsFullCircle As Boolean
        ''' <summary>Stellen, an denen die Reihe nicht wie der Rest belegt ist, von links nach rechts; auch
        ''' bei einem vollen Kreis moeglich. Leer, wenn alles in Ordnung ist.</summary>
        Public Property Gaps As New List(Of PanoramaGap)()

        ''' <summary>Eine zweite Fassung zum Aendern der eigenen Angaben. Paare, Gruppe und Luecken teilen sich beide,
        ''' nach dem Ausgleich aendert sie niemand mehr.</summary>
        Friend Function ShallowCopy() As PanoramaAlignment
            Return DirectCast(MemberwiseClone(), PanoramaAlignment)
        End Function
    End Class

    ''' <summary>
    ''' Eine bestimmte Lage ohne Projektion und Leinwand, wie die Arbeitsflaeche sie von Lauf zu Lauf behaelt
    ''' (<see cref="PanoramaPreparedSeries"/>). <see cref="ToAlignment"/> macht daraus die Lage eines Laufs und laesst
    ''' die behaltene unberuehrt.
    ''' </summary>
    Friend NotInheritable Class PanoramaSolution
        Private ReadOnly _solved As PanoramaAlignment

        Public Sub New(solved As PanoramaAlignment, frames As IReadOnlyList(Of PanoramaFrame), estimatedDistortion As Boolean)
            _solved = solved
            Me.Frames = frames
            Me.EstimatedDistortion = estimatedDistortion
        End Sub

        ''' <summary>Die kleinen Fassungen, aus denen die Lage stammt.</summary>
        Public ReadOnly Property Frames As IReadOnlyList(Of PanoramaFrame)
        ''' <summary>Mit <see cref="PanoramaOptions.EstimateDistortion"/> gerechnet?</summary>
        Public ReadOnly Property EstimatedDistortion As Boolean
        ''' <summary>Der gedeckte Bereich; Nothing, wenn keine Projektion ihn abbilden kann.</summary>
        Public Property Coverage As PanoramaProjection.Coverage

        Public ReadOnly Property Success As Boolean
            Get
                Return _solved.Success
            End Get
        End Property

        ''' <summary>Die Lage mit der verlangten Projektion.</summary>
        ''' <param name="reduction">Ueber 1: alles in Punkten der Kopien, deren Punkte so viele volle breit sind (Mittel
        ''' ueber Felder, ein Rest am Rand faellt weg, <see cref="MergePreviewFrames.Downscale"/>). Die Paare
        ''' bleiben in vollen Punkten.</param>
        Public Function ToAlignment(options As PanoramaOptions, reduction As Integer) As PanoramaAlignment
            Dim result = _solved.ShallowCopy()
            If Not result.Success Then Return result
            If reduction > 1 Then
                Dim first = Frames(result.Group(0))
                Dim shift = SmallShift(result.CenterShiftX, result.CenterShiftY, first.Width, first.Height, reduction)
                result.Cameras = result.Cameras.Select(Function(camera) SmallCamera(camera, reduction)).ToArray()
                result.Frames = Frames.Select(Function(frame) frame.ForSmallCopy(reduction)).ToList()
                result.FocalLength /= reduction
                result.InitialFocalLength /= reduction
                result.HomographyFocalLength /= reduction
                result.ResidualRms /= reduction
                result.CenterShiftX = shift.X
                result.CenterShiftY = shift.Y
            Else
                result.Cameras = result.Cameras.ToArray()
            End If
            If Coverage IsNot Nothing Then
                result.Projection = PanoramaProjection.Create(result.Group.Select(Function(i) result.Cameras(i)).ToList(), Coverage,
                                                              options.Projection, options.MaxCanvasPixels)
            End If
            If result.Projection Is Nothing Then result.Failure = PanoramaFailure.ProjectionNotPossible
            Return result
        End Function

        Private Shared Function SmallCamera(camera As PanoramaCamera, reduction As Integer) As PanoramaCamera
            If camera Is Nothing Then Return Nothing
            Dim shift = SmallShift(camera.ShiftX, camera.ShiftY, camera.Width, camera.Height, reduction)
            Return New PanoramaCamera With {.Rotation = camera.Rotation, .FocalLength = camera.FocalLength / reduction, .K1 = camera.K1,
                                            .ShiftX = shift.X, .ShiftY = shift.Y,
                                            .Width = camera.Width \ reduction, .Height = camera.Height \ reduction}
        End Function

        ''' <summary>Der Versatz der optischen Mitte in der Kopie. Punkt i der Kopie steht fuer den vollen
        ''' i * n + (n - 1) / 2; faellt am Rand ein Rest weg, liegt ihre Bildmitte woanders als die volle.</summary>
        Private Shared Function SmallShift(x As Double, y As Double, width As Integer, height As Integer, reduction As Integer) As (X As Double, Y As Double)
            Return ((x + (width Mod reduction) / 2.0) / reduction, (y + (height Mod reduction) / 2.0) / reduction)
        End Function
    End Class

End Namespace
