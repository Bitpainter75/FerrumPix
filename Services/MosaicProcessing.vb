Imports System

Namespace Services

    ''' <summary>Wie das Original zu den Lichtern hin im entrauschten Mosaik bleibt. Ausgefressene Stellen
    ''' kennt das Netz nur als 1 und zieht sie zu ihren Nachbarn hin; LibRaws Lichterrettung braucht sie
    ''' aber genau.</summary>
    Friend Enum MosaicHighlightGuard
        ''' <summary>Mit dem Pegel der Stelle selbst, weich von 0,72 bis 0,98.</summary>
        Shoulder = 0
        ''' <summary>Dazu das Original in der UMGEBUNG: bis vier Stellen neben einer ausgefressenen voll,
        ''' auslaufend bis 32. So rechnet das Messprogramm, und nur fuer den Vergleich mit ihm steht es
        ''' hier. Um jedes Licht blieb damit das volle Rauschen stehen, im Dunkeln daneben als schwarze
        ''' Punkte zu sehen: bei einer TG-4 mit ISO 6400 2275 je Million Punkte nahe den Lichtern, ohne
        ''' die Umgebung 7. Die Lichter selbst bleiben ohne sie gleich gut stehen (gemessen an R6, TG-4
        ''' und P1100, Pruefstand "dunkle Punkte um Lichter").</summary>
        Surroundings = 1
    End Enum

    ''' <summary>Alles, was UM das Netz auf dem Mosaik herum gerechnet wird und zu ihm passen muss. Je
    ''' Netzfassung eine Zusammenstellung (<see cref="ForNetwork"/>): ein neu trainiertes Netz kann eine
    ''' andere Rauschschaetzung erwarten oder einen Nachschritt nicht mehr brauchen. Gespeicherte Bilder
    ''' behalten ihre Netzfassung und damit ihre Zusammenstellung.
    '''
    ''' Der Text dazu (<see cref="KeyText"/>) steht im Schluessel von Zwischenspeicher und .fpdnz: eine
    ''' andere Zusammenstellung nimmt nie ein altes Ergebnis.</summary>
    Friend NotInheritable Class MosaicProcessing

        ''' <summary>Das Rauschmodell am unten geklemmten Mosaik schaetzen, wie im Training. Ab etwa
        ''' ISO 5000 kommt der Leseanteil b dabei um ein Drittel bis die Haelfte zu klein heraus. Das
        ''' gleicht hier niemand aus: das Netz der Fassung 1 hat genau so gelernt, und ein berichtigtes b
        ''' waere fuer es ein anderes Rauschen.</summary>
        Public Property NoiseFromClampedMosaic As Boolean = True
        Public Property HighlightGuard As MosaicHighlightGuard = MosaicHighlightGuard.Shoulder
        ''' <summary>Die Helligkeit grober Flaechen nach dem Netz auf das Mosaikmittel zurueckholen. AUS:
        ''' gegen wirklich saubere Bilder gemessen bewirkt es beim Netz der Fassung 1 bis etwa ISO 50000
        ''' nichts (hoechstens 0,08 dB) und schadet darueber.</summary>
        Public Property RestoreSensorLevels As Boolean = False
        ''' <summary>Die Farbe in den Tiefen weich machen. AUS: von ISO 1600 bis 25600 entfernt es sich
        ''' damit vom sauberen Bild (0,1 bis 0,7 dB), erst darueber hilft es leicht.</summary>
        Public Property SmoothDarkChroma As Boolean = False

        ''' <summary>Fuer Pruefstand und Messprogramme: diese Zusammenstellung statt der der Fassung.</summary>
        Friend Shared OverrideForMeasurement As MosaicProcessing

        Public Shared Function ForNetwork(network As Integer) As MosaicProcessing
            If OverrideForMeasurement IsNot Nothing Then Return OverrideForMeasurement
            Select Case network
                Case Else
                    Return New MosaicProcessing()
            End Select
        End Function

        Public Function EstimateNoise(mosaic As SensorMosaic) As MosaicNoiseModel
            Return MosaicNoiseModel.Estimate(mosaic, NoiseFromClampedMosaic)
        End Function

        Public ReadOnly Property KeyText As String
            Get
                Return $"n{If(NoiseFromClampedMosaic, 0, 1)}h{CInt(HighlightGuard)}c{If(RestoreSensorLevels, 1, 0)}t{If(SmoothDarkChroma, 1, 0)}"
            End Get
        End Property

    End Class

End Namespace
