Imports System
Imports System.Collections.Generic
Imports SkiaSharp

Namespace Services

    ''' <summary>Warum kein Bild herauskam. Die Oberflaeche macht daraus ihren Text.</summary>
    Public Enum PanoramaRenderFailure
        None = 0
        ''' <summary>Die Lage ist nicht bestimmt (<see cref="PanoramaAlignment.Failure"/>).</summary>
        NoAlignment = 1
        ''' <summary>Eine Aufnahme liess sich beim zweiten Lesen nicht oder nur mit anderen Massen lesen.</summary>
        FrameUnreadable = 2
        ''' <summary>Der freie Speicher reicht auch in schmalen Streifen nicht, oder nicht zum Lesen.</summary>
        NotEnoughMemory = 3
        ''' <summary>Mehr Aufnahmen, als die Naht unterscheiden kann (<see cref="PanoramaSeamMap.None"/>).</summary>
        TooManyFrames = 4
    End Enum

    ''' <summary>Die Abschnitte von <see cref="PanoramaRenderService.Render"/>, fuer den Fortschritt.</summary>
    Public Enum PanoramaRenderStage
        ''' <summary>Helligkeit und Naht auf der kleinen Fassung.</summary>
        Seams = 0
        ''' <summary>Aufnahmen voll lesen und mischen.</summary>
        Blending = 1
        ''' <summary>Baender zusammensetzen, Zuschnitt suchen.</summary>
        Finishing = 2
    End Enum

    Public NotInheritable Class PanoramaRenderOptions
        ''' <summary>Vignette und Farbquerfehler aus der Objektivkorrektur einer RAW anwenden. Die
        ''' Verzeichnung kommt immer aus der Lage (<see cref="PanoramaLens"/>).</summary>
        Public Property LensCorrection As Boolean = True
        ''' <summary>Die Wahl des Nutzers zum Objektiv; Nothing nimmt das gefundene.</summary>
        Public Property LensChoice As LensDataService.Wahl
        ''' <summary>Helligkeit der Aufnahmen angleichen.</summary>
        Public Property MatchBrightness As Boolean = True
        ''' <summary>Die gewaehlte Bezugsaufnahme (Stelle der Eingabe): sie behaelt ihre Helligkeit, die anderen gleichen
        ''' sich ihr an. -1 laesst die Automatik gelten, die Aufnahme der Leinwandmitte bei gemittelter
        ''' Helligkeit; ebenso eine Aufnahme ausserhalb der Gruppe.</summary>
        Public Property ReferenceIndex As Integer = -1
        ''' <summary>Zahl der Streifen, in denen gemischt wird; 0 waehlt nach dem freien Speicher. Das Bild haengt
        ''' nicht davon ab.</summary>
        Public Property Strips As Integer
    End Class

    ''' <summary>Welche Aufnahme wo steht, in Zellen von <see cref="Cell"/> mal <see cref="Cell"/>
    ''' Leinwandpunkten.</summary>
    Public NotInheritable Class PanoramaSeamMap
        ''' <summary>Keine Aufnahme.</summary>
        Public Const None As Byte = 255
        Public Property Cell As Integer
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Je Zelle die Stelle in <see cref="PanoramaAlignment.Group"/> oder <see cref="None"/>.</summary>
        Public Property Labels As Byte()
    End Class

    ''' <summary>Was entlang der Naht zwischen zwei Aufnahmen bleibt (Stellen der Eingabe).</summary>
    Public NotInheritable Class PanoramaSeam
        Public Property First As Integer
        Public Property Second As Integer
        ''' <summary>Laenge in Leinwandpunkten.</summary>
        Public Property Length As Double
        ''' <summary>Helligkeitssprung in Blendenstufen, erste gegen zweite Aufnahme, Median entlang der Naht:
        ''' vor jeder Korrektur und nach Vignette und Angleich. NaN ohne vergleichbare Stellen.</summary>
        Public Property StepBefore As Double
        Public Property StepAfter As Double
        ''' <summary>Mittlerer Farbunterschied entlang der Naht nach dem Angleich, in Werten mit Gamma 2,2
        ''' (0 bis 1).</summary>
        Public Property Difference As Double
    End Class

    ''' <summary>Das fertige Bild.</summary>
    Public NotInheritable Class PanoramaImage
        Public Property Failure As PanoramaRenderFailure = PanoramaRenderFailure.None
        Public ReadOnly Property Success As Boolean
            Get
                Return Failure = PanoramaRenderFailure.None
            End Get
        End Property
        ''' <summary>Die volle Leinwand in linearem Licht, ungedeckte Punkte 0. Farbangaben und Aufnahmedaten von
        ''' <see cref="ReferenceIndex"/>. LensCorrected steht immer: die Verzeichnung ist eingerechnet, ein
        ''' Profil darf beim Oeffnen nicht noch einmal greifen. Werte ueber 1 sind moeglich.</summary>
        Public Property Image As LinearDngImage
        ''' <summary>Die Bezugsaufnahme (Stelle der Eingabe): die gewaehlte (<see cref="PanoramaRenderOptions.ReferenceIndex"/>),
        ''' sonst die, deren Mitte der Leinwandmitte am naechsten ist.</summary>
        Public Property ReferenceIndex As Integer = -1
        ''' <summary>Das groesste ganz gedeckte Rechteck.</summary>
        Public Property Crop As SKRectI?
        ''' <summary>Je Aufnahme der Eingabe der Faktor je Kanal, Nothing fuer eine ausgelassene.</summary>
        Public Property Gains As Double()()
        ''' <summary>Aus den Ueberlappungen geschaetzte Aufhellung zum Rand, weil kein Profil eine Vignette
        ''' kennt: exp(Quadratic r^2 + Quartic r^4), r = 1 in der Ecke. 0 ohne.</summary>
        Public Property ShadingQuadratic As Double
        Public Property ShadingQuartic As Double
        ''' <summary>Das Objektivprofil, dessen Vignette und Farbquerfehler eingerechnet sind, oder leer.</summary>
        Public Property LensName As String = ""
        Public Property Seams As New List(Of PanoramaSeam)()
        Public Property SeamMap As PanoramaSeamMap
        ''' <summary>In so vielen Streifen wurde gemischt.</summary>
        Public Property Strips As Integer
    End Class

End Namespace
