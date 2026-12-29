Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.Intrinsics
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Eine Aufnahme einer Belichtungsreihe fuer <see cref="HdrMergeService.Merge"/>: woher
    ''' ihr lineares Kamera-RGB kommt und wie sie belichtet war.</summary>
    Public NotInheritable Class HdrMergeFrame
        ''' <summary>Die Datei, fuer Bericht und Herkunftsfeld; leer bei gerechneten Aufnahmen.</summary>
        Public Property Path As String = ""
        ''' <summary>Belichtungszeit in Sekunden, 0 wenn unbekannt.</summary>
        Public Property ExposureSeconds As Double
        ''' <summary>Blendenzahl, 0 wenn unbekannt.</summary>
        Public Property Aperture As Double
        ''' <summary>ISO, 0 wenn unbekannt.</summary>
        Public Property Iso As Double
        ''' <summary>Liefert das lineare Kamera-RGB (0 Schwarz, 1,0 Weiss des Sensors), oder Nothing.
        ''' Wird genau einmal gerufen; die Aufnahmen werden nacheinander gelesen, nie alle gehalten.</summary>
        Public Property Load As Func(Of LinearDngImage)
    End Class

    ''' <summary>Die Schalter eines Laufs.</summary>
    Public NotInheritable Class HdrMergeOptions
        ''' <summary>Vermerk eines Entrauschens mit Modell, das die Aufnahmen beim Lesen bekommen haben
        ''' (Verfahren und Staerke wie bei "DNG linear"); er kommt in die DNG, damit der Editor nicht noch
        ''' einmal entrauscht. Leer ohne.</summary>
        Public Property DenoiseNote As String = ""
        ''' <summary>Gefragt nach dem Lesen aller Aufnahmen: hat jede ihr Entrauschen bekommen? Bei False
        ''' entfaellt der Vermerk. Nothing heisst ja.</summary>
        Public Property DenoiseComplete As Func(Of Boolean)
        ''' <summary>Das Startrezept bekommt die automatischen Einstellungen des Editors, gemessen am
        ''' Ergebnis (Fahrplan Punkt 1); sonst das Rezept der Bezugsaufnahme ohne Belichtung.</summary>
        Public Property AutoStartRecipe As Boolean
        ''' <summary>Das Ergebnis oeffnet auf den gemeinsamen Bereich zugeschnitten (Fahrplan Punkt 3): die
        ''' Automatik des Startrezepts misst dann nur darin.</summary>
        Public Property CropToCommon As Boolean
        ''' <summary>Wie streng bewegte Bereiche erkannt werden (Fahrplan Punkt 2); dort zaehlt nur das
        ''' Basisbild (<see cref="GhostBasePath"/>, ab Werk die Bezugsaufnahme).</summary>
        Public Property GhostLevel As MergeGhostLevel = MergeGhostLevel.Off
        ''' <summary>Kurzform: an heisst die Stufe <see cref="MergeGhostLevel.Medium"/>, das Verhalten von
        ''' vor den Stufen.</summary>
        Public Property RemoveGhosts As Boolean
            Get
                Return GhostLevel <> MergeGhostLevel.Off
            End Get
            Set(value As Boolean)
                GhostLevel = If(value, MergeGhostLevel.Medium, MergeGhostLevel.Off)
            End Set
        End Property
        ''' <summary>Die Aufnahme (Pfad), aus der bewegte Bereiche kommen; leer oder unbekannt: die
        ''' Bezugsaufnahme. Die Bezugsaufnahme bestimmt weiter Belichtung und Rezept.</summary>
        Public Property GhostBasePath As String = ""
        ''' <summary>Eine Verschiebung je Aufnahme suchen und, wenn sie sicher ist, ausgleichen.</summary>
        Public Property AlignShift As Boolean = True
        ''' <summary>Wie weit ausgerichtet wird (nur mit <see cref="AlignShift"/>).</summary>
        Public Property Alignment As HdrAlignment = HdrAlignment.Full
        ''' <summary>Ausrichtungen aus einem frueheren Lauf je Pfad (Verschiebung, Abbildung, umgerechnet
        ''' ja oder nein), in Punkten dieses Laufs. Eine Aufnahme mit Eintrag wird nicht neu gesucht; so
        ''' geht Ausschliessen ohne neues Ausrichten der uebrigen (Plan ZUSAMMENFUEGEN.md, Stufe V3).</summary>
        Public Property KnownAlignments As IReadOnlyDictionary(Of String, HdrFrameReport)
        ''' <summary>Gerufen, sobald eine Aufnahme ausgerichtet und ihr Faktor gemessen ist (auf dem Faden
        ''' des Laufs); die Arbeitsflaeche zeigt sie damit als Fortschritt. Liest nur, aendert nichts.</summary>
        Public Property FrameAligned As Action(Of HdrFrameReport)
        ''' <summary>Gerufen, nachdem eine weitere Aufnahme eingemischt ist (auf dem Faden des Laufs), mit
        ''' dem Ergebnis im Aufbau in kleiner Groesse (MergeBuildPreview). Liest nur, aendert nichts;
        ''' ohne Empfaenger wird es nicht gerechnet.</summary>
        Public Property ResultGrowing As Action(Of LinearDngImage)
        ''' <summary>Masken je Aufnahme (Pfad), in Anteilen der Flaeche der Bezugsaufnahme (Stufe V4):
        ''' bevorzugen hebt das Gewicht der Aufnahme dort, meiden senkt es fast auf null.</summary>
        Public Property ShotMasks As IReadOnlyDictionary(Of String, MergeShotMask)
        ''' <summary>Fruehere Ergebnisse mit derselben Bezugsaufnahme als Pinselquelle (Fahrplan Punkt 5),
        ''' ins Ergebnis gemalt, bevor es geschrieben wird (MergeResultLayers).</summary>
        Public Property ResultLayers As IReadOnlyList(Of MergeResultLayer)
        ''' <summary>Von Hand nachgestellte Lage je Aufnahme (Pfad), in Punkten dieses Laufs (Fahrplan
        ''' Punkt 8): wirkt nach der gefundenen oder gemerkten Ausrichtung, auch ohne Ausrichten.</summary>
        Public Property AlignmentOffsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset)
        ''' <summary>Wahlweiser Bereich fuer die Ausrichtung in Anteilen der Bezugsaufnahme (Fahrplan Punkt
        ''' 8): nur er traegt zur Suche der Verschiebung und zur Ausrichtung bei; ohne Bereich bitgleich.
        ''' Gemerkte Ausrichtungen gelten nur fuer denselben Bereich, das prueft der Aufrufer.</summary>
        Public Property AlignmentRegion As MergeAlignmentRegion
        ''' <summary>Laengste Seite, in der der Aufrufer das Ergebnis zeigt: aus fertigen Bildern traegt es dann
        ''' <see cref="HdrMergeOutcome.DisplaySource"/>. 0 ohne Anzeige.</summary>
        Public Property DisplayLongSide As Integer
        ''' <summary>Fertige Bilder (Fahrplan Punkt 9): Belichtungsverschmelzung (ExposureFusion) statt
        ''' der Mischung im Licht. Ausrichtung, Faktor und Geistermaske bleiben dieselben.</summary>
        Public Property ExposureFusion As Boolean
        ''' <summary>Exponenten der Gewichte der Belichtungsverschmelzung; ab Werk die der Klasse.</summary>
        Public Property FusionContrastExponent As Double = Services.ExposureFusion.ContrastExponent
        Public Property FusionSaturationExponent As Double = Services.ExposureFusion.SaturationExponent
        Public Property FusionExposureExponent As Double = Services.ExposureFusion.ExposureExponent
    End Class

    ''' <summary>Stufen von Geister entfernen (Fahrplan Punkt 2). Mittel ist das Verhalten von vor den
    ''' Stufen; schwach greift erst bei deutlicher Bewegung, stark schon bei leichter und weiter um sie
    ''' herum.</summary>
    Public Enum MergeGhostLevel
        Off = 0
        Low = 1
        Medium = 2
        High = 3
    End Enum

    ''' <summary>Wie weit eine Aufnahme ausgerichtet wird.</summary>
    Public Enum HdrAlignment
        ''' <summary>Nur eine Verschiebung in ganzen Punkten (Stativ, Stufe 2).</summary>
        ShiftOnly = 0
        ''' <summary>Dazu die Ausrichtung mit Modellwahl bis zur Homographie (ImageAlignmentService),
        ''' umgerechnet mit Lanczos-3, wo eine ganze Verschiebung nicht reicht (aus der Hand, Stufe 5).</summary>
        Full = 1
    End Enum

    ''' <summary>Die Abschnitte eines Laufs, fuer die Fortschrittsanzeige.</summary>
    Public Enum HdrMergeStage
        Reading = 0
        Aligning = 1
        Merging = 2
        Writing = 3
    End Enum

    ''' <summary>Was der Lauf an einer Aufnahme gefunden hat.</summary>
    Public NotInheritable Class HdrFrameReport
        Public Property Path As String = ""
        ''' <summary>Faktor auf die Bezugsaufnahme nach den Aufnahmedaten (Zeit, Blende, ISO); NaN ohne.</summary>
        Public Property ExifFactor As Double = Double.NaN
        ''' <summary>Faktor aus den Bildpunkten (Median des Verhaeltnisses), NaN ohne genug Punkte.</summary>
        Public Property MeasuredFactor As Double = Double.NaN
        ''' <summary>Der genommene Faktor.</summary>
        Public Property Factor As Double = 1.0
        ''' <summary>Punkte, aus denen der Faktor gemessen wurde.</summary>
        Public Property FactorSamples As Integer
        ''' <summary>Ausgeglichene Verschiebung in ganzen Punkten: die Aufnahme zeigt bei (x+ShiftX,
        ''' y+ShiftY), was die Bezugsaufnahme bei (x, y) zeigt.</summary>
        Public Property ShiftX As Integer
        Public Property ShiftY As Integer
        ''' <summary>Hatte die Suche Struktur in beiden Richtungen? Sonst gilt keine Verschiebung.</summary>
        Public Property ShiftTrusted As Boolean
        ''' <summary>Restversatz nach dem Ausgleich in Bruchteilen eines Punkts (Parabel durch die
        ''' Nachbarn des Minimums), NaN ohne sichere Suche.</summary>
        Public Property ResidualX As Double = Double.NaN
        Public Property ResidualY As Double = Double.NaN
        ''' <summary>Anteil der Bildflaeche, der als bewegt aus dieser Aufnahme fiel (0 bis 1).</summary>
        Public Property GhostFraction As Double
        ''' <summary>Das Modell der Ausrichtung (Identity auch bei einer ganzen Verschiebung ohne
        ''' Umrechnen, siehe <see cref="Warped"/>).</summary>
        Public Property Model As AlignmentModel
        ''' <summary>Wurde die Aufnahme umgerechnet (Lanczos-3)?</summary>
        Public Property Warped As Boolean
        ''' <summary>Die Abbildung Bezug auf Aufnahme in vollen Punkten (3 x 3), Nothing ohne.</summary>
        Public Property Transform As Double()
        ''' <summary>Ist die Ausrichtung gescheitert (die feine Rechnung ging nicht auf, und die grobe
        ''' Suche fand keine sichere Verschiebung)? Dann gilt keine Bewegung.</summary>
        Public Property AlignmentFailed As Boolean
        ''' <summary>Groesste Verschiebung einer Bildecke durch die Ausrichtung (Punkte).</summary>
        Public Property CornerShift As Double
        ''' <summary>Kam die Abbildung ueber die Startschaetzung aus den Merkmalen zustande?</summary>
        Public Property ByFeatures As Boolean
        ''' <summary>Kam die Ausrichtung aus einem frueheren Lauf?</summary>
        Public Property AlignmentReused As Boolean
        ''' <summary>Gefunden an entrauschten Aufnahmen? Sonst sucht ein Lauf mit Entrauschen neu
        ''' (<see cref="MergeKnownAlignments"/>).</summary>
        Public Property FoundDenoised As Boolean
        ''' <summary>Die von Hand nachgestellte Verschiebung, die dieser Lauf nach der gefundenen
        ''' Abbildung angewandt hat (Fahrplan Punkt 8); die Felder oben bleiben die gefundenen, damit ein
        ''' neuer Lauf mit gemerkter Ausrichtung sie nicht doppelt nimmt.</summary>
        Public Property AlignmentOffset As MergeAlignmentOffset

        ''' <summary>Die gefundene Abbildung Bezug auf Aufnahme: umgerechnet die Abbildung, sonst die
        ''' Verschiebung in ganzen Punkten; Nothing ohne Bewegung.</summary>
        Public Function FoundTransform() As Double()
            If Warped AndAlso Transform IsNot Nothing Then Return Transform
            If ShiftX = 0 AndAlso ShiftY = 0 Then Return Nothing
            Return {1.0, 0.0, CDbl(ShiftX), 0.0, 1.0, CDbl(ShiftY), 0.0, 0.0, 1.0}
        End Function

        ''' <summary>Wie die Aufnahme im Ergebnis liegt: die gefundene Abbildung samt Verschiebung von
        ''' Hand; Nothing ohne beides.</summary>
        Public Function PlacedTransform() As Double()
            If AlignmentOffset.IsZero Then Return FoundTransform()
            Return AlignmentOffset.Apply(FoundTransform())
        End Function
    End Class

    ''' <summary>Das Ergebnis von <see cref="HdrMergeService.Merge"/>.</summary>
    Public NotInheritable Class HdrMergeResult
        ''' <summary>Das zusammengefuegte Bild in den Einheiten der Bezugsaufnahme (1,0 = ihr Weiss),
        ''' mit Matrix, Aufnahmeweiss und Aufnahmedaten der Bezugsaufnahme.</summary>
        Public Property Image As LinearDngImage
        ''' <summary>Je Aufnahme in der Reihenfolge der Eingabe.</summary>
        Public Property Frames As New List(Of HdrFrameReport)()
        ''' <summary>Bildpunkte, die in jeder Aufnahme gesaettigt waren, samt ihrer Umgebung (dort steht die
        ''' dunkelste Aufnahme mit angehobenen Kanaelen).</summary>
        Public Property AllSaturatedPixels As Long
        ''' <summary>Der Faktor, der die Mitten des Ergebnisses zuletzt auf die Bezugsaufnahme gelegt hat.</summary>
        Public Property ReferenceScale As Double = 1.0
        ''' <summary>Anteil der Flaeche der Bezugsaufnahme, den jede Aufnahme deckt (0 bis 1). Am Rand
        ''' ausserhalb tragen nur die Aufnahmen bei, die ihn zeigen, mindestens die Bezugsaufnahme.</summary>
        Public Property CommonAreaFraction As Double = 1.0
        ''' <summary>Das groesste Rechteck, das jede Aufnahme deckt (MergeCommonCrop), in Punkten des
        ''' Ergebnisses; Nothing, wenn keine Stelle alle Aufnahmen hat.</summary>
        Public Property CommonRect As SkiaSharp.SKRectI?
        ''' <summary>Aufnahmen, deren Ausrichtung gescheitert ist.</summary>
        Public Property FailedAlignments As Integer
        ''' <summary>Gewichtskarte und Geistermaske in Vorschaugroesse, Nummern in der Reihenfolge der
        ''' Eingabe; Nothing bei zu vielen Aufnahmen.</summary>
        Public Property OriginMap As MergeOriginMap
        ''' <summary>Belichtungsverschmelzung: Werte (je Kanal), die vor dem Schreiben auf 0 bis 1
        ''' geklemmt wurden.</summary>
        Public Property ClampedSamples As Long
    End Class

    ''' <summary>
    ''' HDR vom Stativ: eine Belichtungsreihe in linearem Kamera-RGB zu einem Bild mit dem Umfang der
    ''' ganzen Reihe, in den Einheiten der Bezugsaufnahme (Plan ZUSAMMENFUEGEN.md, Stufe 2). Kein
    ''' Tonemapping: das Ergebnis geht als lineare DNG (LinearDngWriterService) in die Entwicklung.
    '''
    ''' ABLAUF: zuerst die Bezugsaufnahme, dann jede weitere einzeln (gelesen, ausgerichtet, gemessen,
    ''' eingemischt, freigegeben). Gehalten werden die Bezugsaufnahme, die laufende Aufnahme, die
    ''' gewichteten Summen und zwei Masken; der Bedarf haengt nicht an der Zahl der Aufnahmen.
    '''
    ''' SKALA: der Faktor einer Aufnahme auf die Bezugsaufnahme kommt zuerst aus Zeit, Blende und ISO,
    ''' dann aus den Bildpunkten: Verhaeltnis der Gruensummen ueber die Punkte, die in beiden Aufnahmen
    ''' zwischen 1 und 70 Prozent der Saettigung liegen (<see cref="MeasureFactor"/>). Die Angaben
    ''' weichen bis 0,18 Blenden vom gemessenen Faktor ab (M1 im Plan), und ein falscher Faktor zeigt
    ''' sich als Band an den Uebergaengen der Gewichte. Ohne genug Punkte gegen die Bezugsaufnahme wird
    ''' gegen das bisher Gemischte gemessen (die Aufnahmen kommen in der Reihenfolge ihres Abstands zur
    ''' Bezugsaufnahme), erst dann gilt der Faktor der Aufnahmedaten. Er gilt auch, wenn die Ausrichtung
    ''' scheiterte oder die Messung weit daneben liegt (<see cref="IsPlausibleFactor"/>).
    '''
    ''' MITTEN: zuletzt wird das Ergebnis als Ganzes so skaliert, dass es die Bezugsaufnahme dort trifft,
    ''' wo sie gut belichtet ist (5 bis 70 Prozent der Saettigung, gleiche Rechnung wie der Faktor). Die
    ''' Kennlinien der Kameras sind nicht ganz proportional; ohne den Abgleich lagen die Mitten bis 0,07
    ''' Blenden neben der Bezugsaufnahme, weil sie vor allem aus der naechsthelleren Aufnahme kommen.
    '''
    ''' GEWICHTE: inverse Varianz nach einem Rauschmodell aus Schuss- und Lesrauschen,
    ''' var(v) = g (v / <see cref="ShotNoiseGain"/> + <see cref="ReadNoise"/>^2) je Wert v der Aufnahme,
    ''' auf die Bezugsaufnahme hochgerechnet mit dem Faktor k: w = s(v) / (k^2 var(v)). Die beiden
    ''' Groessen sind angenommen, nicht je Kamera gemessen; fuer die Verteilung zwischen den Aufnahmen
    ''' zaehlt bei Schussrauschen nur das Licht auf dem Sensor, das Lesrauschen nur in den tiefsten
    ''' Tiefen. g ist die Verstaerkung gegen die Bezugsaufnahme (<see cref="NoiseGain"/>), bei gleicher
    ''' ISO genau 1. s(v) blendet zwischen 80 und 95 Prozent der Saettigung weich aus, damit an der
    ''' Uebergabe keine Stufe entsteht.
    '''
    ''' LICHTER: ein Punkt, dessen hellster Kanal 95 Prozent der Saettigung erreicht, faellt samt zwei
    ''' Punkten Umgebung aus seiner Aufnahme (das Demosaik verschmiert gesaettigte Kanaele in die
    ''' Nachbarn). Er behaelt ein verschwindend kleines Gewicht, das mit dem Faktor waechst: wo jede
    ''' Aufnahme gesaettigt ist, bleibt so die dunkelste. Ihre abgeschnittenen Kanaele werden dort aus den
    ''' uebrigen angehoben (<see cref="RebuildClipped"/>), je mehr Kanaele fehlen, desto naeher an
    ''' neutral; ohne das gaeben die ungleich abgeschnittenen Kanaele nach dem Weissabgleich eine rosa
    ''' Sonne. Die Umgebung ohne eigenen gesaettigten Kanal bleibt, wie die dunkelste Aufnahme sie zeigt.
    '''
    ''' BEWEGUNG nur als Verschiebung in ganzen Punkten (Stufe 2, Stativ): gesucht ueber die Streuung
    ''' des Unterschieds der logarithmischen Helligkeit, erst auf einem Viertel der Groesse (bis 32
    ''' Punkte), dann auf der Haelfte und voll. Geglaubt wird sie nur, wenn das Minimum in BEIDEN
    ''' Richtungen deutlich ist; sonst gilt keine.
    '''
    ''' AUS DER HAND (HdrAlignment.Full, ab Werk): von dieser Verschiebung aus richtet
    ''' ImageAlignmentService mit Modellwahl aus (Verschiebung bis Homographie). Reicht keine Bewegung
    ''' oder eine um ganze Punkte, bleibt es beim Weg oben, ohne Umrechnen: eine Reihe vom Stativ kommt
    ''' unveraendert heraus. Sonst wird die Aufnahme mit Lanczos-3 auf das Raster der Bezugsaufnahme
    ''' umgerechnet. Scheitert die Ausrichtung (sehr dunkle Aufnahme), folgt ein zweiter Versuch auf
    ''' gemittelten Punkten (<see cref="AlignDark"/>). DER RAND: das Ergebnis behaelt die Flaeche der Bezugsaufnahme (Maße, Aufnahmedaten,
    ''' Gesichter und Zuschnitt des Rezepts bleiben gueltig); wo eine Aufnahme nicht hinreicht, tragen
    ''' die uebrigen, mindestens die Bezugsaufnahme. Nichts wird erfunden, und zuschneiden kann man im
    ''' Editor; wie viel Flaeche alle Aufnahmen decken, steht in HdrMergeResult.CommonAreaFraction.
    '''
    ''' GEISTER (Schalter): die Bezugsaufnahme gilt als Wahrheit. In Feldern von 16 x 16 Punkten wird
    ''' der Mittelwert jeder Aufnahme mit dem der Bezugsaufnahme verglichen; weicht er um mehr als vier
    ''' Standardabweichungen nach dem Rauschmodell UND um mehr als 10 Prozent ab, ist das Feld bewegt.
    ''' Felder unter 1 Prozent der Saettigung in einer der beiden bleiben ungeprueft (abgeschnittenes
    ''' Rauschen hebt dort den Mittelwert). Die Maske wird um ein Feld erweitert, und in ihr zaehlt die
    ''' Aufnahme nicht, ausser dort, wo die Bezugsaufnahme selbst gesaettigt ist.
    '''
    ''' REIHENFOLGE: nach der Bezugsaufnahme (und dem Basisbild) kommt zuerst, was ihr in der Belichtung
    ''' am naechsten liegt, unabhaengig von der Reihenfolge der Eingabe. Der Faktor und die Bewegung
    ''' gegen das bisher Gemischte brauchen die naehere Aufnahme vor der ferneren.
    '''
    ''' BITGLEICH ueber Laeufe und Fadenzahl: jeder Bildpunkt wird von genau einem Faden gerechnet, die
    ''' Aufnahmen gehen in fester Reihenfolge ein, und jede Summe ueber das Bild (Kosten der
    ''' Verschiebung, Felder der Geister) entsteht je Zeile und wird danach in Zeilenfolge addiert.
    ''' </summary>
    Partial Public NotInheritable Class HdrMergeService

        Private Sub New()
        End Sub

        ''' <summary>Ab diesem Anteil der Saettigung (hellster Kanal) gilt ein Punkt als gesaettigt.</summary>
        Public Const SaturationLevel As Single = 0.95F
        ''' <summary>Ab hier beginnt das Gewicht weich abzufallen.</summary>
        Public Const RolloffStart As Single = 0.8F
        ''' <summary>Ab hier gilt ein Kanal als ganz abgeschnitten; zwischen
        ''' <see cref="SaturationLevel"/> und hier wird er nur zum Teil angehoben
        ''' (<see cref="RebuildClipped"/>).</summary>
        Public Const FullyClippedLevel As Single = 0.985F
        ''' <summary>So hoch steigt ein abgeschnittener Kanal hoechstens, nach dem Weissabgleich in
        ''' Einheiten des Weisses der Aufnahme (<see cref="RebuildClipped"/>): eine Blende.</summary>
        Public Const RebuildLimit As Single = 2.0F
        ''' <summary>Ab dieser Helligkeit (Anteil des Weisses) schuetzt <see cref="RebuildClipped"/> vor Rosa, voll ab
        ''' <see cref="SaturationLevel"/>.</summary>
        Public Const RebuildGuardStart As Single = 0.6F
        ''' <summary>So weit reicht ein gesaettigter Punkt in die Nachbarn (Punkte).</summary>
        Public Const SaturationGrow As Integer = 2
        ''' <summary>Schussrauschen: Werte je Einheit der Saettigung (Elektronen bei vollem Topf).</summary>
        Public Const ShotNoiseGain As Double = 20000.0
        ''' <summary>Lesrauschen in Einheiten der Saettigung.</summary>
        Public Const ReadNoise As Double = 0.0005
        ''' <summary>Groesstes Verhaeltnis der Verstaerkungen, das <see cref="NoiseGain"/> glaubt.</summary>
        Public Const MaxNoiseGain As Double = 1024.0
        ''' <summary>Fuer den Faktor zaehlen Punkte zwischen diesen Anteilen der Saettigung.</summary>
        Public Const FactorLow As Single = 0.01F
        Public Const FactorHigh As Single = 0.7F
        ''' <summary>Fuer den Abgleich der Mitten mit der Bezugsaufnahme zaehlen ihre Punkte in diesem
        ''' Bereich der Saettigung.</summary>
        Public Const AnchorLow As Single = 0.05F
        Public Const AnchorHigh As Single = 0.7F
        ''' <summary>So viele Punkte braucht ein gemessener Faktor.</summary>
        Public Const MinimumFactorSamples As Integer = 1000
        ''' <summary>So viele Blenden darf ein gemessener Faktor hoechstens neben dem der Aufnahmedaten liegen
        ''' (<see cref="IsPlausibleFactor"/>). Echte Reihen weichen bis 0,18 ab, eine erweiterte ISO, die auf dem
        ''' Sensor keine ist, um eine ganze Blende (gemessen 1,09); falsch uebereinander liegende Aufnahmen um 1,4
        ''' bis 7.</summary>
        Public Const MaxFactorDeviationStops As Double = 1.5
        ''' <summary>Suchweite der Verschiebung auf dem Viertel der Groesse (mal 4 in Punkten).</summary>
        Public Const QuarterSearch As Integer = 8
        ''' <summary>Blockgroesse des zweiten Versuchs der Ausrichtung (<see cref="AlignDark"/>) ...</summary>
        Private Const DarkAlignBlock As Integer = 4
        ''' <summary>... und das kleinste Gruen eines Blocks, das dort noch zaehlt: gemittelt rauscht die Tiefe so
        ''' viel weniger, dass weit unter der Grenze des einzelnen Punkts noch Struktur steht.</summary>
        Private Const DarkAlignFloor As Double = 0.0003
        ''' <summary>Hin und zurueck gerechnet darf keine Ecke weiter als so viele Bloecke danebenliegen. Gemessen:
        ''' richtige Lagen hoechstens 1,2, Aufnahmen, die nicht zusammengehoeren, mindestens 10.</summary>
        Private Const DarkAlignRoundTrip As Double = 1.5
        ''' <summary>So viel groesser muss der Rest zwei Bloecke daneben sein (Anteil). Gemessen: richtige Lagen ab
        ''' 0,048, Aufnahmen, die nicht zusammengehoeren, hoechstens 0,02.</summary>
        Private Const DarkAlignMargin As Double = 0.035
        ''' <summary>Erst ab so vielen Punkten Unterschied an einer Ecke ersetzt der zweite Versuch eine sichere
        ''' Verschiebung der groben Suche. Gemessen: vom Stativ hoechstens 1,0, bei einer Drehung um 0,1 Grad
        ''' mindestens 2.</summary>
        Private Const DarkAlignReplaces As Double = 1.5
        ''' <summary>... und nur bei einer Aufnahme, die nach den Aufnahmedaten um diesen Faktor dunkler ist als die
        ''' Bezugsaufnahme (eine Blende). An etwa gleich hellen, stark verrauschten Aufnahmen vom Stativ lag der
        ''' zweite Versuch an den Ecken 4 bis 6 Punkte neben der richtigen Verschiebung.</summary>
        Private Const DarkAlignMinimumFactor As Double = 2.0
        ''' <summary>Kantenlaenge der Felder der Geistermaske.</summary>
        Public Const GhostBlock As Integer = 16
        ''' <summary>So weit muss eine Abweichung mindestens gehen, damit ein Feld als bewegt gilt (Stufe
        ''' mittel; die anderen Stufen in <see cref="GhostParameters"/>).</summary>
        Public Const GhostRelative As Double = 0.1
        ''' <summary>Felder, deren Mittel in einer der beiden Aufnahmen darunter liegt (Anteil der
        ''' Saettigung), werden nicht verglichen.</summary>
        Public Const GhostFloor As Double = 0.01
        ''' <summary>Stufen und Mindestzahl Punkte je Stufe der Kennlinie fuer die Geistermaske der
        ''' Belichtungsverschmelzung (<see cref="BrightnessMapping"/>).</summary>
        Public Const MappingBins As Integer = 48
        Public Const MappingMinimumSamples As Integer = 64
        ''' <summary>Bedarf an Arbeitsspeicher je Bildpunkt (Byte) fuer die Vorpruefung: Bezugsaufnahme,
        ''' laufende Aufnahme, Summen und Masken, dazu der Decode der laufenden Aufnahme. Gemessen als
        ''' Spitze des ganzen Prozesses mit der Ausrichtung aus der Hand 120 bis 159 Byte (M1, 24 MP, drei
        ''' bis sieben Aufnahmen; Pyramiden und die umgerechnete Aufnahme neben der gelesenen).</summary>
        Public Const BytesPerPixel As Long = 168

        ''' <summary>Fuegt die Aufnahmen zusammen. <paramref name="referenceIndex"/> zeigt auf die
        ''' Bezugsaufnahme. Nothing, wenn eine Aufnahme sich nicht lesen laesst oder andere Masse hat;
        ''' ein Abbruch wirft <see cref="OperationCanceledException"/>.</summary>
        ''' <param name="progress">Abschnitt, laufende Nummer ab 1, Zahl der Aufnahmen.</param>
        Public Shared Function Merge(frames As IReadOnlyList(Of HdrMergeFrame), referenceIndex As Integer,
                                     options As HdrMergeOptions,
                                     Optional progress As Action(Of HdrMergeStage, Integer, Integer) = Nothing,
                                     Optional cancellation As CancellationToken = Nothing) As HdrMergeResult
            Return MergeCore(frames, referenceIndex, options, progress, cancellation, Nothing)
        End Function

        ''' <param name="orderKnown">Gerufen vor dem ersten Lesen mit der Reihenfolge, in der die Aufnahmen
        ''' geholt werden (fuer <see cref="MergeFrameReadAhead"/>); darf Nothing sein.</param>
        Private Shared Function MergeCore(frames As IReadOnlyList(Of HdrMergeFrame), referenceIndex As Integer, options As HdrMergeOptions,
                                          progress As Action(Of HdrMergeStage, Integer, Integer), cancellation As CancellationToken,
                                          orderKnown As Action(Of IReadOnlyList(Of Integer))) As HdrMergeResult
            If frames Is Nothing OrElse frames.Count < 2 OrElse referenceIndex < 0 OrElse referenceIndex >= frames.Count Then Return Nothing
            If options Is Nothing Then options = New HdrMergeOptions()
            Dim count = frames.Count
            Dim parallel As New ParallelOptions With {.CancellationToken = cancellation}
            ' Basisbild fuer bewegte Bereiche (Fahrplan Punkt 2): ist es nicht die Bezugsaufnahme, kommt es
            ' gleich nach ihr, und die Bezugsaufnahme wird erst danach gemischt, mit einer Maske gegen das
            ' Basisbild wie jede andere Aufnahme.
            Dim ghostLevel = options.GhostLevel
            Dim baseIndex = referenceIndex
            If ghostLevel <> MergeGhostLevel.Off AndAlso Not String.IsNullOrEmpty(options.GhostBasePath) Then
                For i = 0 To count - 1
                    If String.Equals(frames(i).Path, options.GhostBasePath, StringComparison.Ordinal) Then baseIndex = i : Exit For
                Next
            End If
            Dim separateBase = baseIndex <> referenceIndex
            Dim order = New List(Of Integer) From {referenceIndex}
            If separateBase Then order.Add(baseIndex)
            Dim reports = Enumerable.Range(0, count).Select(Function(i) New HdrFrameReport With {.Path = If(frames(i).Path, "")}).ToList()

            ' Faktoren nach den Aufnahmedaten; ohne Zeit bei einer Aufnahme gilt fuer keine einer.
            Dim exifExposure = frames.Select(Function(f) RelativeExposure(f, frames)).ToArray()
            Dim exifKnown = exifExposure.All(Function(e) e > 0)
            Dim exifComplete = HasUniformShotData(frames)
            For i = 0 To count - 1
                If exifKnown Then reports(i).ExifFactor = exifExposure(referenceIndex) / exifExposure(i)
            Next
            ' Die uebrigen nach dem Abstand zur Bezugsaufnahme, ohne Aufnahmedaten wie eingegeben.
            order.AddRange(Enumerable.Range(0, count).Where(Function(i) i <> referenceIndex AndAlso i <> baseIndex).
                               OrderBy(Function(i) If(exifKnown, Math.Round(Math.Abs(Math.Log(reports(i).ExifFactor, 2.0)), 3), 0.0)).ThenBy(Function(i) i))
            ' Der groesste Faktor der bisher gemischten Aufnahmen: die dunkelste bekommt beim Saettigen
            ' das groesste Gewicht. Kommt eine dunklere, senkt DemoteSaturated die bisherigen.
            Dim largestFactor = 1.0

            progress?.Invoke(HdrMergeStage.Reading, 1, count)
            cancellation.ThrowIfCancellationRequested()
            orderKnown?.Invoke(order)
            Dim reference = frames(referenceIndex).Load?.Invoke()
            If reference Is Nothing OrElse reference.Pixels Is Nothing Then Return Nothing
            Dim width = reference.Width, height = reference.Height
            Dim pixelCount = CLng(width) * height
            If pixelCount <= 0 OrElse reference.Pixels.LongLength <> pixelCount * 3 Then Return Nothing
            Dim refPixels = reference.Pixels
            Dim neutral = NormalizedNeutral(reference.AsShotNeutral)
            Dim refSaturated = SaturationMask(refPixels, width, height, parallel)
            Dim fullAlignment = options.AlignShift AndAlso options.Alignment = HdrAlignment.Full
            Dim region = options.AlignmentRegion
            Dim refAlignment = If(fullAlignment, region.MaskAlignment(ImageAlignmentService.BuildImage(refPixels, width, height, parallel:=parallel), parallel:=parallel), Nothing)
            ' 1, wo jede Aufnahme die Bezugsaufnahme deckt.
            Dim common(CInt(pixelCount) - 1) As Byte
            Array.Fill(common, CByte(1))

            ' Fertige Bilder: Belichtungsverschmelzung statt der Summen im Licht (Fahrplan Punkt 9).
            Dim fusion = If(options.ExposureFusion, New ExposureFusion(width, height, parallel), Nothing)
            Dim sums = If(fusion Is Nothing, New Single(CInt(pixelCount * 3) - 1) {}, Nothing)
            Dim weights = If(fusion Is Nothing, New Single(CInt(pixelCount) - 1) {}, Nothing)
            Dim valid = If(fusion Is Nothing, New Byte(CInt(pixelCount) - 1) {}, Nothing)
            reports(referenceIndex).Factor = 1.0
            reports(referenceIndex).MeasuredFactor = 1.0
            reports(referenceIndex).ShiftTrusted = True
            progress?.Invoke(HdrMergeStage.Merging, 1, count)
            ' Die Gewichtskarte liest nur mit (MergeOriginMap), die Mischung bleibt unberuehrt.
            Dim originMap = MergeOriginMap.Create(width, height, count)
            If Not separateBase Then
                Dim refMask = MergeShotMask.ForFrame(MaskFor(options, frames(referenceIndex)), refPixels, refPixels, width, height, 1.0)
                If fusion IsNot Nothing Then
                    FuseFrame(fusion, options, refPixels, refPixels, width, height, 0, 0, Nothing, Nothing, Nothing, refMask, originMap, referenceIndex, parallel)
                Else
                    Accumulate(refPixels, width, height, 1.0, 1.0, largestFactor, neutral, 0, 0, refSaturated, Nothing, Nothing, Nothing,
                               sums, weights, valid, parallel, refMask)
                    originMap?.Observe(referenceIndex, weights, cumulative:=True)
                End If
            End If
            options.FrameAligned?.Invoke(reports(referenceIndex))
            ' Das Basisbild in den Punkten der Bezugsaufnahme (unverschoben, nicht mit seinem Faktor
            ' multipliziert) und wo es gesaettigt ist oder nicht deckt; nur mit eigenem Basisbild.
            Dim basePixels As Single() = Nothing
            Dim baseSaturated As Byte() = Nothing
            Dim baseFactor = 1.0
            Dim baseGain = 1.0
            ' Wie sehr jede Aufnahme dem Weiss der Bezugsaufnahme widerspricht (GhostMaskAgainstClipped); erst da,
            ' wenn eine Aufnahme das tut.
            Dim contradiction As Single() = Nothing

            Dim stepNumber = 1
            For Each index In order.Skip(1)
                stepNumber += 1
                cancellation.ThrowIfCancellationRequested()
                progress?.Invoke(HdrMergeStage.Reading, stepNumber, count)
                Dim frame = frames(index).Load?.Invoke()
                If frame Is Nothing OrElse frame.Pixels Is Nothing OrElse frame.Width <> width OrElse frame.Height <> height Then Return Nothing
                Dim pixels = frame.Pixels
                frame = Nothing
                Dim saturated = SaturationMask(pixels, width, height, parallel)
                Dim report = reports(index)
                Dim startFactor = If(Double.IsNaN(report.ExifFactor), 1.0, report.ExifFactor)

                progress?.Invoke(HdrMergeStage.Aligning, stepNumber, count)
                Dim covered As Byte() = Nothing
                Dim known As HdrFrameReport = Nothing
                ' Von Hand nachgestellt (Fahrplan Punkt 8): umgerechnet wird dann einmal aus der gelesenen
                ' Aufnahme mit gefundener Abbildung und Verschiebung zusammen.
                Dim offset = MergeAlignmentOffset.Lookup(options.AlignmentOffsets, frames(index).Path)
                Dim original = pixels
                If options.KnownAlignments IsNot Nothing AndAlso options.KnownAlignments.TryGetValue(If(frames(index).Path, ""), known) AndAlso known IsNot Nothing Then
                    ' Ausrichtung aus einem frueheren Lauf: dieselben Werte, kein neues Suchen. Die
                    ' Umrechnung und die Deckung folgen demselben Weg wie in AlignFrame.
                    report.AlignmentReused = True
                    report.FoundDenoised = known.FoundDenoised
                    report.ShiftX = known.ShiftX
                    report.ShiftY = known.ShiftY
                    report.ShiftTrusted = known.ShiftTrusted
                    report.ResidualX = known.ResidualX
                    report.ResidualY = known.ResidualY
                    report.Model = known.Model
                    report.Transform = known.Transform
                    report.CornerShift = known.CornerShift
                    report.AlignmentFailed = known.AlignmentFailed
                    report.Warped = known.Warped AndAlso known.Transform IsNot Nothing
                    If report.Warped AndAlso offset.IsZero Then
                        pixels = ImageAlignmentService.Warp(pixels, width, height, known.Transform, covered, parallel)
                    End If
                ElseIf options.AlignShift Then
                    Dim shift = EstimateShift(refPixels, pixels, width, height, startFactor, parallel, region)
                    report.ShiftTrusted = shift.Trusted
                    If shift.Trusted Then
                        report.ShiftX = shift.X
                        report.ShiftY = shift.Y
                        report.ResidualX = shift.ResidualX
                        report.ResidualY = shift.ResidualY
                    End If
                    If fullAlignment Then
                        ' Fertige Bilder: als Gegenprobe auch mit der Tonkurve der Aufnahme auf die der Bezugsaufnahme gebracht.
                        Dim toneMatched = If(fusion Is Nothing, Nothing,
                            ToneMatchedAlignmentImage(refPixels, refSaturated, pixels, saturated, width, height, report.ShiftX, report.ShiftY, parallel))
                        Dim aligned = AlignFrame(refAlignment, refPixels, pixels, width, height, startFactor, report, parallel, region, toneMatched, retryDark:=fusion Is Nothing)
                        If aligned IsNot Nothing Then
                            pixels = aligned.Value.Pixels
                            covered = aligned.Value.Covered
                        End If
                    End If
                End If
                ' Die Verschiebung, mit der die Punkte unten genommen werden: die gefundene, oder keine,
                ' wenn die Aufnahme von Hand nachgestellt und dafuer umgerechnet ist.
                Dim shiftX = report.ShiftX, shiftY = report.ShiftY
                If Not offset.IsZero Then
                    report.AlignmentOffset = offset
                    pixels = ImageAlignmentService.Warp(original, width, height, report.PlacedTransform(), covered, parallel)
                    shiftX = 0
                    shiftY = 0
                End If
                original = Nothing
                If covered IsNot Nothing Then
                    saturated = SaturationMask(pixels, width, height, parallel)
                    For i = 0 To covered.Length - 1
                        If covered(i) = 0 Then saturated(i) = 1 : common(i) = 0
                    Next
                Else
                    MarkShiftCoverage(common, width, height, shiftX, shiftY)
                End If
                Dim measured = MeasureFactor(refPixels, refSaturated, pixels, saturated, width, height, shiftX, shiftY)
                report.FactorSamples = measured.Samples
                ' Aus fertigen Bildern traegt der Faktor die Tonkurve mit und liegt gewollt neben den Aufnahmedaten.
                Dim misplaced = report.AlignmentFailed AndAlso offset.IsZero
                Dim expectedFactor = If(exifComplete, report.ExifFactor, Double.NaN)
                If measured.Samples >= MinimumFactorSamples AndAlso
                   (fusion IsNot Nothing OrElse IsPlausibleFactor(measured.Factor, expectedFactor, misplaced)) Then report.MeasuredFactor = measured.Factor
                If Double.IsNaN(report.MeasuredFactor) AndAlso fusion Is Nothing Then
                    ' Zu wenig gemeinsame Punkte mit der Bezugsaufnahme: gegen das bisher Gemischte, das
                    ' ueber ihr Weiss hinausreicht, sobald eine dunklere Aufnahme darin steckt.
                    Dim chained = MeasureFactor(sums, valid, pixels, saturated, width, height, shiftX, shiftY, mergedWeights:=weights)
                    If chained.Samples >= MinimumFactorSamples AndAlso IsPlausibleFactor(chained.Factor, expectedFactor, misplaced) Then
                        report.FactorSamples = chained.Samples
                        report.MeasuredFactor = chained.Factor
                    End If
                End If
                report.Factor = If(Double.IsNaN(report.MeasuredFactor), startFactor, report.MeasuredFactor)
                Dim gain = If(fusion Is Nothing, NoiseGain(frames(referenceIndex), frames(index), report.Factor, frames), 1.0)
                options.FrameAligned?.Invoke(report)

                Dim ghosts As Byte() = Nothing
                Dim saturatedGhosts As Byte() = Nothing
                Dim clippedGhosts As Byte() = Nothing
                ' Belichtungsverschmelzung: statt des Faktors die Kennlinie zum Vergleichsbild.
                If ghostLevel <> MergeGhostLevel.Off AndAlso Not separateBase Then
                    Dim mapping = If(fusion Is Nothing, Nothing, BrightnessMapping(refPixels, refSaturated, pixels, saturated, width, height, shiftX, shiftY))
                    Dim moving = GhostMaskAt(refPixels, refSaturated, pixels, saturated, width, height,
                                             If(mapping Is Nothing, report.Factor, 1.0), shiftX, shiftY, ghostLevel, 1.0, mapping, gain)
                    ghosts = moving.Mask
                    report.GhostFraction = moving.Fraction
                    ' Wo die Bezugsaufnahme gesaettigt ist, gegen das bisher Gemischte (13b, Z3 Teil 2).
                    If fusion Is Nothing Then
                        saturatedGhosts = GhostMaskAgainstSum(sums, weights, valid, refSaturated, pixels, saturated, width, height,
                                                              report.Factor, shiftX, shiftY, ghostLevel, gain)
                        ' Und gegen ihr Weiss selbst: zeigt die Aufnahme dort weniger Licht, hat sich etwas bewegt.
                        clippedGhosts = GhostMaskAgainstClipped(refPixels, pixels, saturated, width, height,
                                                                report.Factor, shiftX, shiftY, ghostLevel, gain)
                        If clippedGhosts IsNot Nothing AndAlso contradiction Is Nothing Then contradiction = StartContradiction(valid, parallel)
                        If saturatedGhosts IsNot Nothing OrElse clippedGhosts IsNot Nothing Then
                            Dim union = 0L
                            For i = 0 To ghosts.Length - 1
                                If ghosts(i) <> 0 OrElse (saturatedGhosts IsNot Nothing AndAlso saturatedGhosts(i) <> 0) OrElse
                                   (clippedGhosts IsNot Nothing AndAlso clippedGhosts(i) <> 0) Then union += 1
                            Next
                            report.GhostFraction = union / CDbl(ghosts.Length)
                        End If
                    End If
                ElseIf separateBase AndAlso index <> baseIndex Then
                    Dim mapping = If(fusion Is Nothing, Nothing, BrightnessMapping(basePixels, baseSaturated, pixels, saturated, width, height, shiftX, shiftY))
                    Dim moving = GhostMaskAt(basePixels, baseSaturated, pixels, saturated, width, height,
                                             If(mapping Is Nothing, report.Factor, 1.0), shiftX, shiftY, ghostLevel,
                                             If(mapping Is Nothing, baseFactor, 1.0), mapping, gain, baseGain)
                    ghosts = moving.Mask
                    report.GhostFraction = moving.Fraction
                End If

                cancellation.ThrowIfCancellationRequested()
                progress?.Invoke(HdrMergeStage.Merging, stepNumber, count)
                ' Aufhellen und Abdunkeln vergleichen bei der Verschmelzung die Werte, wie sie zu sehen sind.
                Dim frameMask = MergeShotMask.ForFrame(MaskFor(options, frames(index)), pixels, refPixels, width, height,
                                                       If(fusion IsNot Nothing, 1.0, report.Factor), shiftX, shiftY)
                If fusion IsNot Nothing Then
                    FuseFrame(fusion, options, pixels, refPixels, width, height, shiftX, shiftY, ghosts,
                              If(separateBase, baseSaturated, refSaturated), covered, frameMask, originMap, index, parallel)
                Else
                    If report.Factor > largestFactor Then
                        DemoteSaturated(sums, weights, valid, width, height, largestFactor / report.Factor, originMap, parallel)
                        largestFactor = report.Factor
                    End If
                    Accumulate(pixels, width, height, report.Factor, gain, largestFactor, neutral, shiftX, shiftY,
                               saturated, ghosts, If(separateBase, baseSaturated, refSaturated), covered, sums, weights, valid, parallel,
                               frameMask, saturatedGhosts, clippedGhosts, contradiction)
                    originMap?.Observe(index, weights, cumulative:=True)
                End If
                If ghosts IsNot Nothing Then originMap?.MarkGhosts(ghosts, GhostBlock)
                If saturatedGhosts IsNot Nothing Then originMap?.MarkGhosts(saturatedGhosts, GhostBlock)
                If clippedGhosts IsNot Nothing Then originMap?.MarkGhosts(clippedGhosts, GhostBlock)
                If separateBase AndAlso index = baseIndex Then
                    ' Die Bezugsaufnahme kommt jetzt dazu, mit der Maske gegen das Basisbild.
                    baseFactor = report.Factor
                    baseGain = gain
                    basePixels = New Single(refPixels.Length - 1) {}
                    baseSaturated = New Byte(refSaturated.Length - 1) {}
                    Dim bp = basePixels, bs = baseSaturated, src = pixels, srcSaturated = saturated, srcCovered = covered
                    Dim sx0 = shiftX, sy0 = shiftY
                    System.Threading.Tasks.Parallel.For(0, height, parallel,
                        Sub(y)
                            Dim sy = y + sy0
                            For x = 0 To width - 1
                                Dim p = y * width + x
                                Dim sx = x + sx0
                                If sy < 0 OrElse sy >= height OrElse sx < 0 OrElse sx >= width OrElse
                                   (srcCovered IsNot Nothing AndAlso srcCovered(p) = 0) Then
                                    bs(p) = 1
                                    Continue For
                                End If
                                Dim sp = sy * width + sx
                                bs(p) = srcSaturated(sp)
                                bp(p * 3) = src(sp * 3)
                                bp(p * 3 + 1) = src(sp * 3 + 1)
                                bp(p * 3 + 2) = src(sp * 3 + 2)
                            Next
                        End Sub)
                    Dim refMapping = If(fusion Is Nothing, Nothing, BrightnessMapping(basePixels, baseSaturated, refPixels, refSaturated, width, height, 0, 0))
                    Dim refMoving = GhostMaskAt(basePixels, baseSaturated, refPixels, refSaturated, width, height,
                                                1.0, 0, 0, ghostLevel, If(refMapping Is Nothing, baseFactor, 1.0), refMapping, 1.0, baseGain)
                    reports(referenceIndex).GhostFraction = refMoving.Fraction
                    Dim refMask = MergeShotMask.ForFrame(MaskFor(options, frames(referenceIndex)), refPixels, refPixels, width, height, 1.0)
                    If fusion IsNot Nothing Then
                        FuseFrame(fusion, options, refPixels, refPixels, width, height, 0, 0, refMoving.Mask, baseSaturated, Nothing,
                                  refMask, originMap, referenceIndex, parallel)
                    Else
                        Accumulate(refPixels, width, height, 1.0, 1.0, largestFactor, neutral, 0, 0, refSaturated, refMoving.Mask, baseSaturated, Nothing,
                                   sums, weights, valid, parallel, refMask)
                        originMap?.Observe(referenceIndex, weights, cumulative:=True)
                    End If
                    originMap?.MarkGhosts(refMoving.Mask, GhostBlock)
                End If
                If options.ResultGrowing IsNot Nothing Then
                    Dim growing = If(fusion IsNot Nothing, fusion.Preview(reference.AsShotNeutral),
                                     MergeBuildPreview.FromSums(sums, weights, width, height, reference.AsShotNeutral))
                    If growing IsNot Nothing Then options.ResultGrowing.Invoke(growing)
                End If
                pixels = Nothing
                saturated = Nothing
                ghosts = Nothing
                saturatedGhosts = Nothing
                clippedGhosts = Nothing
                covered = Nothing
                ' Die grossen Felder dieser Aufnahme liegen im Haufen fuer grosse Objekte, den die
                ' Laufzeit nur selten aufraeumt; ohne das stuende die naechste Aufnahme neben der
                ' alten, und der Spitzenbedarf wuechse um eine ganze Aufnahme.
                GC.Collect()
            Next

            Dim commonCount = 0L
            For Each c In common
                commonCount += c
            Next
            If fusion IsNot Nothing Then
                ' Belichtungsverschmelzung: das Ergebnis ist schon ein fertiges Bild, ohne Kopfraum,
                ' Neutralsetzen und Abgleich der Mitten.
                cancellation.ThrowIfCancellationRequested()
                Dim clamped = 0L
                Dim fused = fusion.Result(clamped)
                Dim fusedResult As New HdrMergeResult With {
                    .Image = New LinearDngImage With {.Width = width, .Height = height, .Pixels = fused,
                                                      .MetadataSourcePath = reference.MetadataSourcePath, .Origin = "hdr"},
                    .ClampedSamples = clamped,
                    .CommonAreaFraction = commonCount / CDbl(pixelCount),
                    .CommonRect = MergeCommonCrop.LargestRectangle(common, width, height),
                    .FailedAlignments = reports.Where(Function(r) r.AlignmentFailed).Count(),
                    .OriginMap = originMap}
                fusedResult.Frames.AddRange(reports)
                Return fusedResult
            End If

            ' Die Summen werden zum Ergebnis; die Bezugsaufnahme wird dafuer nicht mehr gebraucht.
            cancellation.ThrowIfCancellationRequested()
            Dim allSaturated(height - 1) As Long
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim rowCount = 0L
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim o = p * 3
                        Dim w = weights(p)
                        Dim r = 0.0F, g = 0.0F, b = 0.0F
                        If w > 0.0F Then
                            r = sums(o) / w : g = sums(o + 1) / w : b = sums(o + 2) / w
                        End If
                        If valid(p) = 0 Then rowCount += 1
                        sums(o) = r : sums(o + 1) = g : sums(o + 2) = b
                    Next
                    allSaturated(y) = rowCount
                End Sub)

            If contradiction IsNot Nothing Then
                FillContradicted(sums, refPixels, refSaturated, contradiction, neutral, width, height, parallel)
                originMap?.Assign(referenceIndex, contradiction, 0.5F, refSaturated)
            End If

            ' Die Mitten auf die Bezugsaufnahme legen (siehe Kopf der Klasse, MITTEN).
            cancellation.ThrowIfCancellationRequested()
            Dim anchor = MeasureFactor(refPixels, refSaturated, sums, New Byte(CInt(pixelCount) - 1) {}, width, height, 0, 0,
                                       AnchorLow, AnchorHigh)
            Dim referenceScale = If(anchor.Samples >= MinimumFactorSamples AndAlso anchor.Factor > 0.5 AndAlso anchor.Factor < 2.0,
                                    anchor.Factor, 1.0)
            If referenceScale <> 1.0 Then
                Dim scaleSingle = CSng(referenceScale)
                System.Threading.Tasks.Parallel.For(0, height, parallel,
                    Sub(y)
                        For i = y * width * 3 To (y + 1) * width * 3 - 1
                            sums(i) *= scaleSingle
                        Next
                    End Sub)
            End If

            ' Die Abschattungskarte einer DNG: gemischt wurde in den Werten des Sensors (DngShading), hier kommt sie
            ' einmal auf das Ergebnis, das in der Lage der Bezugsaufnahme steht.
            reference.Shading?.Apply(sums, width, height, parallel, drawn:=valid)

            Dim image As New LinearDngImage With {
                .Width = width, .Height = height, .Pixels = sums,
                .ColorMatrix = reference.ColorMatrix, .AsShotNeutral = reference.AsShotNeutral,
                .Make = reference.Make, .Model = reference.Model,
                .BaselineExposure = reference.BaselineExposure,
                .CameraBaseOffset = reference.CameraBaseOffset, .SourceLevelEv = reference.SourceLevelEv,
                .CameraName = reference.CameraName,
                .MetadataSourcePath = reference.MetadataSourcePath,
                .Drawn = valid, .Origin = "hdr"}
            Dim result As New HdrMergeResult With {.Image = image, .AllSaturatedPixels = allSaturated.Sum(), .ReferenceScale = referenceScale,
                                                   .CommonAreaFraction = commonCount / CDbl(pixelCount),
                                                   .CommonRect = MergeCommonCrop.LargestRectangle(common, width, height),
                                                   .FailedAlignments = reports.Where(Function(r) r.AlignmentFailed).Count(),
                                                   .OriginMap = originMap}
            result.Frames.AddRange(reports)
            Return result
        End Function

        ''' <summary>Richtet eine Aufnahme mit Modellwahl aus (ImageAlignmentService), gestartet bei der
        ''' Verschiebung der groben Suche, die schon in <paramref name="report"/> steht. Reicht keine
        ''' Bewegung oder eine Verschiebung um ganze Punkte (Rest unter
        ''' <see cref="ImageAlignmentService.IdentityTolerance"/>), bleibt es beim alten Weg ohne Umrechnen
        ''' und Nothing kommt zurueck; so aendert sich an einer Reihe vom Stativ nichts. Sonst die
        ''' umgerechnete Aufnahme auf dem Raster der Bezugsaufnahme und welche Punkte sie deckt.
        ''' <paramref name="toneMatched"/>: bei fertigen Bildern das Ausrichtungsbild nach der Kennlinie
        ''' (<see cref="ToneMatchedAlignmentImage"/>). Es wird zusaetzlich ausgerichtet und gilt, wenn es aufgeht
        ''' und den kleineren Rest hat (oder die Rechnung auf den Punkten scheitert).
        ''' <paramref name="retryDark"/>: geht die Rechnung nicht auf, ein zweiter Versuch (<see cref="AlignDark"/>);
        ''' gegen eine sichere Verschiebung nur ab <see cref="DarkAlignMinimumFactor"/> und erst ab
        ''' <see cref="DarkAlignReplaces"/>.</summary>
        Private Shared Function AlignFrame(refAlignment As AlignmentImage, refPixels As Single(), pixels As Single(),
                                           width As Integer, height As Integer, startFactor As Double,
                                           report As HdrFrameReport, parallel As ParallelOptions,
                                           region As MergeAlignmentRegion,
                                           Optional toneMatched As AlignmentImage = Nothing,
                                           Optional retryDark As Boolean = False) As (Pixels As Single(), Covered As Byte())?
            Dim searchX = report.ShiftX + If(Double.IsNaN(report.ResidualX), 0.0, report.ResidualX)
            Dim searchY = report.ShiftY + If(Double.IsNaN(report.ResidualY), 0.0, report.ResidualY)
            Dim frameAlignment = ImageAlignmentService.BuildImage(pixels, width, height, parallel:=parallel)
            Dim aligned = ImageAlignmentService.AlignChecked(refAlignment, frameAlignment, report.ShiftX, report.ShiftY, parallel:=parallel)
            frameAlignment = Nothing
            If toneMatched IsNot Nothing Then
                ' Eine Tonkurve aendert auch die Steigung der logarithmischen Helligkeit; bei einem Verlauf
                ' durchs Bild nimmt dann der Massstab den Unterschied auf (synthetisch: Ecken 8,4 Punkte ohne
                ' Bewegung). Die angeglichene Fassung hat dort den kleineren Rest.
                Dim matched = ImageAlignmentService.AlignChecked(refAlignment, toneMatched, report.ShiftX, report.ShiftY, parallel:=parallel)
                If matched.Converged AndAlso (Not aligned.Converged OrElse matched.ResidualSigma < aligned.ResidualSigma) Then aligned = matched
            End If
            If Not aligned.Converged Then
                Dim asksAgain = retryDark AndAlso (Not report.ShiftTrusted OrElse startFactor >= DarkAlignMinimumFactor)
                aligned = If(asksAgain, AlignDark(refPixels, pixels, width, height, parallel, region), Nothing)
                ' Gescheitert heisst: auch die grobe Suche fand nichts Sicheres. Eine sehr dunkle
                ' Aufnahme hat oft zu wenig nutzbare Punkte fuer die feine Rechnung; dort gilt die
                ' Verschiebung der Suche wie vom Stativ, und das ist kein Fehlschlag. Eine Drehung kennt
                ' die Suche aber nicht: findet der zweite Versuch eine deutlich andere Lage, gilt diese.
                If report.ShiftTrusted Then
                    Dim shifted = {1.0, 0.0, CDbl(report.ShiftX), 0.0, 1.0, CDbl(report.ShiftY), 0.0, 0.0, 1.0}
                    If aligned Is Nothing OrElse Not (CornerDistance(aligned.Transform, shifted, width, height) > DarkAlignReplaces) Then Return Nothing
                End If
                If aligned Is Nothing Then
                    report.AlignmentFailed = True
                    Return Nothing
                End If
            End If
            report.Model = aligned.Model
            report.Transform = aligned.Transform
            report.CornerShift = aligned.CornerShift
            report.ByFeatures = aligned.ByFeatures
            Dim t = aligned.Transform
            If aligned.Model = AlignmentModel.Identity OrElse
               (aligned.Model = AlignmentModel.Translation AndAlso
                Math.Abs(t(2) - Math.Round(t(2))) < ImageAlignmentService.IdentityTolerance AndAlso
                Math.Abs(t(5) - Math.Round(t(5))) < ImageAlignmentService.IdentityTolerance) Then
                Dim shiftX = If(aligned.Model = AlignmentModel.Identity, 0, CInt(Math.Round(t(2))))
                Dim shiftY = If(aligned.Model = AlignmentModel.Identity, 0, CInt(Math.Round(t(5))))
                report.ShiftX = shiftX
                report.ShiftY = shiftY
                report.ShiftTrusted = True
                report.ResidualX = If(aligned.Model = AlignmentModel.Identity, -shiftX, t(2) - shiftX)
                report.ResidualY = If(aligned.Model = AlignmentModel.Identity, -shiftY, t(5) - shiftY)
                Return Nothing
            End If
            Dim covered As Byte() = Nothing
            Dim warped = ImageAlignmentService.Warp(pixels, width, height, t, covered, parallel)
            report.Warped = True
            report.ShiftX = 0
            report.ShiftY = 0
            report.ShiftTrusted = True
            ' Der Rest nach dem Umrechnen, gemessen wie vom Stativ.
            Dim rest = EstimateShift(refPixels, warped, width, height, startFactor, parallel, region)
            report.ResidualX = If(rest.Trusted, rest.X + rest.ResidualX, Double.NaN)
            report.ResidualY = If(rest.Trusted, rest.Y + rest.ResidualY, Double.NaN)
            Return (warped, covered)
        End Function

        ''' <summary>So weit liegen zwei Abbildungen (volle Punkte) an der schlechtesten Bildecke auseinander.</summary>
        Private Shared Function CornerDistance(first As Double(), second As Double(), width As Integer, height As Integer) As Double
            Dim furthest = 0.0
            For Each corner In {(0.0, 0.0), (width - 1.0, 0.0), (0.0, height - 1.0), (width - 1.0, height - 1.0)}
                Dim a = ImageAlignmentService.MapPoint(first, corner.Item1, corner.Item2)
                Dim b = ImageAlignmentService.MapPoint(second, corner.Item1, corner.Item2)
                furthest = Math.Max(furthest, Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)))
            Next
            Return furthest
        End Function

        ''' <summary>Zweiter Versuch fuer eine Aufnahme, deren Ausrichtung scheiterte, weil sie mit der
        ''' Bezugsaufnahme kaum nutzbare Punkte teilt (dunkler Raum mit hellen Fenstern): dieselbe Rechnung auf
        ''' Mitteln von <see cref="DarkAlignBlock"/> mal <see cref="DarkAlignBlock"/> Punkten mit der Grenze
        ''' <see cref="DarkAlignFloor"/>. Gemessen an gerechneten Reihen aus der Hand auf 0,4 Punkte genau, acht
        ''' Blenden unter der Bezugsaufnahme auf 1,8.
        '''
        ''' GUETE: das Ergebnis gilt nur, wenn die Gegenrichtung es bestaetigt (<see cref="DarkAlignRoundTrip"/>)
        ''' und der Rest dort ein deutliches Minimum hat, also zwei Bloecke daneben in jeder Richtung um
        ''' <see cref="DarkAlignMargin"/> groesser ist. Sonst Nothing, und die Aufnahme bleibt als unsicher
        ''' gemeldet. Die Abbildung steht in vollen Punkten.</summary>
        Private Shared Function AlignDark(refPixels As Single(), pixels As Single(), width As Integer, height As Integer,
                                          parallel As ParallelOptions, region As MergeAlignmentRegion) As AlignmentResult
            Dim blocksX = width \ DarkAlignBlock, blocksY = height \ DarkAlignBlock
            If blocksX < 4 * QuarterSearch OrElse blocksY < 4 * QuarterSearch Then Return Nothing
            Dim refBlocks = BlockLog(refPixels, width, height, DarkAlignBlock, 1.0, parallel, DarkAlignFloor)
            Dim blocks = BlockLog(pixels, width, height, DarkAlignBlock, 1.0, parallel, DarkAlignFloor)
            region.MaskBlocks(refBlocks, blocksX, blocksY, DarkAlignBlock, width, height)
            Dim refImage = ImageAlignmentService.FromValues(refBlocks, blocksX, blocksY, parallel)
            Dim image = ImageAlignmentService.FromValues(blocks, blocksX, blocksY, parallel)
            Dim there = ImageAlignmentService.AlignChecked(refImage, image, 0, 0, parallel:=parallel)
            If Not there.Converged Then Return Nothing
            ' Zurueck mit hoechstens demselben Modell: bei so wenig Punkten laeuft ein freieres an den Ecken davon.
            Dim backModel = CType(Math.Max(CInt(there.Model), CInt(AlignmentModel.Translation)), AlignmentModel)
            Dim back = ImageAlignmentService.AlignChecked(image, refImage, 0, 0, mostGeneral:=backModel, parallel:=parallel)
            If Not back.Converged Then Return Nothing
            Dim roundTrip = ImageAlignmentService.Compose(there.Transform, back.Transform)
            For Each corner In {(0.0, 0.0), (blocksX - 1.0, 0.0), (0.0, blocksY - 1.0), (blocksX - 1.0, blocksY - 1.0)}
                Dim at = ImageAlignmentService.MapPoint(roundTrip, corner.Item1, corner.Item2)
                Dim dx = at.X - corner.Item1, dy = at.Y - corner.Item2
                If Not (dx * dx + dy * dy <= DarkAlignRoundTrip * DarkAlignRoundTrip) Then Return Nothing
            Next
            Dim best = SpreadAt(refBlocks, blocks, blocksX, blocksY, there.Transform, 0, 0)
            For Each stepAside In {(2, 0), (-2, 0), (0, 2), (0, -2)}
                If Not (SpreadAt(refBlocks, blocks, blocksX, blocksY, there.Transform, stepAside.Item1, stepAside.Item2) > best * (1.0 + DarkAlignMargin)) Then Return Nothing
            Next
            there.Transform = MergePreviewFrames.ToFull(there.Transform, DarkAlignBlock)
            there.UnroundedTransform = MergePreviewFrames.ToFull(there.UnroundedTransform, DarkAlignBlock)
            there.CornerShift *= DarkAlignBlock
            Return there
        End Function

        ''' <summary>Die Streuung des Unterschieds zweier Raster (logarithmisch, NaN = nicht nutzbar) unter einer
        ''' Abbildung, um (<paramref name="asideX"/>, <paramref name="asideY"/>) daneben, am naechsten Punkt
        ''' gelesen; NaN bei unter <see cref="MinimumFactorSamples"/> gemeinsamen Punkten.</summary>
        Private Shared Function SpreadAt(a As Single(), b As Single(), width As Integer, height As Integer,
                                         transform As Double(), asideX As Integer, asideY As Integer) As Double
            Dim sum = 0.0, square = 0.0
            Dim n = 0
            For y = 0 To height - 1
                For x = 0 To width - 1
                    Dim va = a(y * width + x)
                    If Single.IsNaN(va) Then Continue For
                    Dim at = ImageAlignmentService.MapPoint(transform, x, y)
                    Dim sx = Math.Round(at.X) + asideX, sy = Math.Round(at.Y) + asideY
                    If Not (sx >= 0 AndAlso sx < width AndAlso sy >= 0 AndAlso sy < height) Then Continue For
                    Dim vb = b(CInt(sy) * width + CInt(sx))
                    If Single.IsNaN(vb) Then Continue For
                    Dim d = CDbl(vb) - va
                    sum += d : square += d * d : n += 1
                Next
            Next
            If n < MinimumFactorSamples Then Return Double.NaN
            Return square / n - (sum / n) * (sum / n)
        End Function

        ''' <summary>Gilt ein gemessener Faktor gegen den der Aufnahmedaten? Ohne Aufnahmedaten immer. Liegt die
        ''' Aufnahme falsch (<paramref name="misplaced"/>), vergleicht die Messung verschiedene Stellen des Motivs,
        ''' und eine dunkle Aufnahme gaelte als fast so hell wie die Bezugsaufnahme: ihre Lichter fehlten dann im
        ''' Ergebnis. Sonst entscheidet <see cref="MaxFactorDeviationStops"/>.</summary>
        Friend Shared Function IsPlausibleFactor(measured As Double, fromShotData As Double, misplaced As Boolean) As Boolean
            If Not (fromShotData > 0) OrElse Double.IsInfinity(fromShotData) Then Return True
            If misplaced OrElse Not (measured > 0) Then Return False
            Return Math.Abs(Math.Log(measured / fromShotData, 2.0)) <= MaxFactorDeviationStops
        End Function

        ''' <summary>Setzt in <paramref name="common"/> die Punkte auf 0, die eine um ganze Punkte
        ''' verschobene Aufnahme nicht deckt.</summary>
        Private Shared Sub MarkShiftCoverage(common As Byte(), width As Integer, height As Integer, shiftX As Integer, shiftY As Integer)
            If shiftX = 0 AndAlso shiftY = 0 Then Return
            For y = 0 To height - 1
                Dim rowOutside = y + shiftY < 0 OrElse y + shiftY >= height
                For x = 0 To width - 1
                    If rowOutside OrElse x + shiftX < 0 OrElse x + shiftX >= width Then common(y * width + x) = 0
                Next
            Next
        End Sub

        ''' <summary>Um wie viel eine Aufnahme staerker verstaerkt ist als die Bezugsaufnahme: Elektronen
        ''' je Wert der Bezugsaufnahme durch die der Aufnahme. Gerechnet aus dem Licht (Zeit durch Blende
        ''' zum Quadrat) und dem genommenen Faktor statt aus der ISO allein: eine erweiterte ISO 50 ist auf
        ''' dem Sensor ISO 100, und nur der Faktor zeigt es. Das Rauschen der Varianz waechst damit fuer
        ''' Schuss- und Lesrauschen gleich; an einer Reihe von ISO 50 bis 25600 trifft das die Verhaeltnisse
        ''' der Varianzen in den Mitten auf wenige Prozent (Plan ZUSAMMENFUEGEN.md, M1). Genau 1 bei
        ''' gleicher oder unbekannter ISO; ohne Zeiten das Verhaeltnis der ISO.</summary>
        Friend Shared Function NoiseGain(reference As HdrMergeFrame, frame As HdrMergeFrame, factor As Double,
                                         all As IReadOnlyList(Of HdrMergeFrame)) As Double
            If Not (reference.Iso > 0) OrElse Not (frame.Iso > 0) OrElse reference.Iso = frame.Iso Then Return 1.0
            Dim gain = frame.Iso / reference.Iso
            If reference.ExposureSeconds > 0 AndAlso frame.ExposureSeconds > 0 AndAlso factor > 0 Then
                Dim light = frame.ExposureSeconds / reference.ExposureSeconds
                If all.All(Function(f) f.Aperture > 0) Then light *= (reference.Aperture * reference.Aperture) / (frame.Aperture * frame.Aperture)
                gain = 1.0 / (light * factor)
            End If
            Return Math.Max(1.0 / MaxNoiseGain, Math.Min(MaxNoiseGain, gain))
        End Function

        ''' <summary>Das Aufnahmeweiss mit 1 im groessten Kanal, neutral ohne brauchbare Angabe.</summary>
        Friend Shared Function NormalizedNeutral(asShot As Double()) As Single()
            If asShot Is Nothing OrElse asShot.Length < 3 OrElse asShot.Take(3).Any(Function(v) Not (v > 0) OrElse Double.IsInfinity(v)) Then Return {1.0F, 1.0F, 1.0F}
            Dim largest = Math.Max(asShot(0), Math.Max(asShot(1), asShot(2)))
            Return asShot.Take(3).Select(Function(v) CSng(v / largest)).ToArray()
        End Function

        ''' <summary>Wie weit ein Kanal abgeschnitten ist: 0 bis <see cref="SaturationLevel"/>, 1 ab
        ''' <see cref="FullyClippedLevel"/>, dazwischen weich.</summary>
        Private Shared Function ClipDegree(value As Single) As Single
            If value <= SaturationLevel Then Return 0.0F
            If value >= FullyClippedLevel Then Return 1.0F
            Dim t = (value - SaturationLevel) / (FullyClippedLevel - SaturationLevel)
            Return t * t * (3.0F - 2.0F * t)
        End Function

        ''' <summary>Hebt die abgeschnittenen Kanaele eines Punkts an (Werte einer Aufnahme, 1,0 ihr
        ''' Weiss; <paramref name="white"/> das Aufnahmeweiss). Ein abgeschnittener Kanal ist nur eine
        ''' Untergrenze. Gerechnet wird nach dem Weissabgleich: ist EIN Kanal abgeschnitten, steigt er
        ''' hoechstens auf das Mittel der beiden anderen, die Farbe des Punkts bleibt also; sind alle drei
        ''' abgeschnitten, steigen alle auf den hellsten, der Punkt wird neutral; dazwischen und unterhalb
        ''' von <see cref="FullyClippedLevel"/> stetig. Eine weisse
        ''' Lichtquelle wird so nicht rosa: ist nur Gruen abgeschnitten, kommt es auf das Mittel von Rot und
        ''' Blau. Angehoben wird hoechstens auf <see cref="RebuildLimit"/>, und mit allen drei Kanaelen
        ''' abgeschnitten gilt diese Grenze auch fuer einen Kanal, der nach dem Weissabgleich darueber
        ''' liegt (Blau unter Gluehlicht): sonst kosteten wenige weisse Punkte bis zwei Blenden
        ''' Kopfraum.
        '''
        ''' Zuletzt faellt Gruen nicht unter Rot UND Blau, zunehmend ab <see cref="RebuildGuardStart"/> im
        ''' hellsten Kanal nach dem Weissabgleich: neben abgeschnittenen Punkten vermischt das Demosaic die Kanaele, und in
        ''' schmalen dunklen Stellen einer weissen Flaeche standen sonst einzelne rosa Punkte.</summary>
        Friend Shared Sub RebuildClipped(ByRef r As Single, ByRef g As Single, ByRef b As Single, white As Single())
            Dim tr = ClipDegree(r), tg = ClipDegree(g), tb = ClipDegree(b)
            Dim clipped = tr + tg + tb
            Dim ar = r / white(0), ag = g / white(1), ab = b / white(2)
            Dim highest = Math.Max(ar, Math.Max(ag, ab))
            Dim closeness = Math.Max(0.0F, Math.Min(1.0F, (highest - RebuildGuardStart) / (SaturationLevel - RebuildGuardStart)))
            If closeness <= 0.0F Then Return
            Dim towardsWhite = Math.Max(0.0F, Math.Min(1.0F, (clipped - 1.0F) / 2.0F))
            Dim meanR = (ag + ab) / 2.0F, meanG = (ar + ab) / 2.0F, meanB = (ar + ag) / 2.0F
            ar = RebuiltChannel(ar, tr, meanR + towardsWhite * (highest - meanR), towardsWhite)
            ag = RebuiltChannel(ag, tg, meanG + towardsWhite * (highest - meanG), towardsWhite)
            ab = RebuiltChannel(ab, tb, meanB + towardsWhite * (highest - meanB), towardsWhite)
            ag += closeness * Math.Max(0.0F, Math.Min(Math.Min(ar, ab), RebuildLimit) - ag)
            r = ar * white(0) : g = ag * white(1) : b = ab * white(2)
        End Sub

        ''' <summary>Ein Kanal nach dem Weissabgleich fuer <see cref="RebuildClipped"/>: zum Anteil
        ''' <paramref name="degree"/> auf <paramref name="target"/> angehoben, mit
        ''' <see cref="RebuildLimit"/>.</summary>
        Private Shared Function RebuiltChannel(value As Single, degree As Single, target As Single, towardsWhite As Single) As Single
            Dim lifted = value + degree * Math.Max(0.0F, Math.Min(target, RebuildLimit) - value)
            Return lifted - towardsWhite * Math.Max(0.0F, lifted - RebuildLimit)
        End Function

        ''' <summary>Senkt die Gewichte der Punkte, die bisher jede Aufnahme gesaettigt hatte, wenn eine
        ''' dunklere dazukommt: <paramref name="ratio"/> ist der bisher groesste Faktor durch den neuen.
        ''' So zaehlt dort am Ende die dunkelste, gleich in welcher Reihenfolge die Aufnahmen kamen und ob
        ''' ihre Aufnahmedaten bekannt sind.</summary>
        Private Shared Sub DemoteSaturated(sums As Single(), weights As Single(), valid As Byte(),
                                           width As Integer, height As Integer, ratio As Double, originMap As MergeOriginMap,
                                           parallel As ParallelOptions)
            Dim scale = CSng(Math.Pow(ratio, 8.0))
            originMap?.ScaleObserved(valid, scale)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For p = y * width To (y + 1) * width - 1
                        If valid(p) <> 0 Then Continue For
                        weights(p) *= scale
                        sums(p * 3) *= scale : sums(p * 3 + 1) *= scale : sums(p * 3 + 2) *= scale
                    Next
                End Sub)
        End Sub

        ''' <summary>Licht auf dem Sensor je Wert einer Aufnahme, relativ: Zeit mal ISO durch Blende zum
        ''' Quadrat. Blende und ISO zaehlen nur, wenn ALLE Aufnahmen sie nennen (wie in
        ''' ExposureBracketService). 0 ohne Zeit.</summary>
        Friend Shared Function RelativeExposure(frame As HdrMergeFrame, all As IReadOnlyList(Of HdrMergeFrame)) As Double
            If frame Is Nothing OrElse Not (frame.ExposureSeconds > 0) Then Return 0
            Dim value = frame.ExposureSeconds
            If all.All(Function(f) f.Iso > 0) Then value *= frame.Iso / 100.0
            If all.All(Function(f) f.Aperture > 0) Then value /= frame.Aperture * frame.Aperture
            Return value
        End Function

        ''' <summary>Nennen alle Aufnahmen ISO und Blende, oder keine? Fehlt eine Angabe nur bei einzelnen, laesst
        ''' <see cref="RelativeExposure"/> sie weg, und der Faktor daraus taugt nicht als Gegenprobe zur Messung.</summary>
        Friend Shared Function HasUniformShotData(all As IReadOnlyList(Of HdrMergeFrame)) As Boolean
            Return all.Select(Function(f) f.Iso > 0).Distinct().Count() <= 1 AndAlso all.Select(Function(f) f.Aperture > 0).Distinct().Count() <= 1
        End Function

        ''' <summary>1 an jedem Punkt, dessen hellster Kanal <see cref="SaturationLevel"/> erreicht,
        ''' erweitert um <see cref="SaturationGrow"/> Punkte in jede Richtung (Quadrat).</summary>
        Friend Shared Function SaturationMask(pixels As Single(), width As Integer, height As Integer,
                                              parallel As ParallelOptions) As Byte()
            Dim count = CInt(CLng(width) * height)
            Dim raw(count - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim o = (y * width + x) * 3
                        If pixels(o) >= SaturationLevel OrElse pixels(o + 1) >= SaturationLevel OrElse pixels(o + 2) >= SaturationLevel Then
                            raw(y * width + x) = 1
                        End If
                    Next
                End Sub)
            ' Erweitern in zwei Durchgaengen: erst waagerecht, dann senkrecht.
            Dim horizontal(count - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim row = y * width
                    For x = 0 To width - 1
                        If raw(row + x) = 0 Then Continue For
                        For d = Math.Max(0, x - SaturationGrow) To Math.Min(width - 1, x + SaturationGrow)
                            horizontal(row + d) = 1
                        Next
                    Next
                End Sub)
            Dim result(count - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        For d = Math.Max(0, y - SaturationGrow) To Math.Min(height - 1, y + SaturationGrow)
                            If horizontal(d * width + x) <> 0 Then
                                result(y * width + x) = 1
                                Exit For
                            End If
                        Next
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Die Maske einer Aufnahme aus den Optionen, Nothing ohne oder wenn sie leer ist.</summary>
        Private Shared Function MaskFor(options As HdrMergeOptions, frame As HdrMergeFrame) As MergeShotMask
            Dim mask As MergeShotMask = Nothing
            If options?.ShotMasks Is Nothing OrElse Not options.ShotMasks.TryGetValue(If(frame?.Path, ""), mask) Then Return Nothing
            Return If(mask Is Nothing OrElse mask.IsEmpty(), Nothing, mask)
        End Function

        ''' <summary>Kern des weichen Rands der Maske fuer Bewegung: dreimal ein Kasten mit Radius 3
        ''' (rund Gauss mit 3,5 Punkten), 19 Gewichte.</summary>
        Private Shared ReadOnly SoftGhostKernel As Single() = BuildSoftGhostKernel()

        Private Shared Function BuildSoftGhostKernel() As Single()
            Dim kernel As Single() = {1.0F}
            For pass = 1 To 3
                Dim wider(kernel.Length + 5) As Single
                For i = 0 To kernel.Length - 1
                    For d = 0 To 6
                        wider(i + d) += kernel(i) / 7.0F
                    Next
                Next
                kernel = wider
            Next
            Return kernel
        End Function

        ''' <summary>Die Felder der Maske fuer Bewegung (<see cref="GhostBlock"/>) senkrecht weich
        ''' gezeichnet, je Spalte der Felder und Zeile ein Wert (ein Sechzehntel der Punkte); waagerecht
        ''' zeichnet <see cref="SoftGhostAt"/> beim Lesen weich. Die Felder sind schon um ein Feld
        ''' erweitert, der weiche Rand bleibt also im Puffer: an der kuenstlichen Reihe kein Durchlassen
        ''' am Rand des bewegten Felds, an der A6400-Reihe 0744 verschwinden die Kaestchen (Sprung an den
        ''' Feldgrenzen 18 Prozent ueber dem daneben, weich keiner; Plan Zusammenfuegen 13b, Z3).</summary>
        Private Shared Function SoftGhostColumns(ghosts As Byte(), width As Integer, height As Integer) As Single()
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            Dim half = SoftGhostKernel.Length \ 2
            Dim columns(blocksX * height - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height,
                Sub(y)
                    For bx = 0 To blocksX - 1
                        Dim sum = 0.0F
                        For d = -half To half
                            Dim yy = Math.Min(height - 1, Math.Max(0, y + d))
                            If ghosts((yy \ GhostBlock) * blocksX + bx) <> 0 Then sum += SoftGhostKernel(d + half)
                        Next
                        columns(y * blocksX + bx) = sum
                    Next
                End Sub)
            Return columns
        End Function

        ''' <summary>Die weiche Maske fuer Bewegung (0 bis 1) am Punkt x, y aus
        ''' <see cref="SoftGhostColumns"/>.</summary>
        Private Shared Function SoftGhostAt(columns As Single(), width As Integer, x As Integer, y As Integer) As Single
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            Dim half = SoftGhostKernel.Length \ 2
            Dim row = y * blocksX
            Dim bx = x \ GhostBlock
            If columns(row + bx) = 0.0F AndAlso columns(row + Math.Max(0, bx - 1)) = 0.0F AndAlso
               columns(row + Math.Min(blocksX - 1, bx + 1)) = 0.0F Then Return 0.0F
            Dim sum = 0.0F
            For d = -half To half
                Dim xx = Math.Min(width - 1, Math.Max(0, x + d))
                sum += SoftGhostKernel(d + half) * columns(row + xx \ GhostBlock)
            Next
            Return Math.Min(1.0F, sum)
        End Function

        ''' <summary>Mischt eine Aufnahme in die Summen. <paramref name="ghosts"/> (Felder von
        ''' <see cref="GhostBlock"/>) nimmt sie in bewegten Feldern heraus, mit weichem Rand
        ''' (<see cref="SoftGhostColumns"/>), ausser die Bezugsaufnahme ist dort gesaettigt; dort gilt
        ''' <paramref name="saturatedGhosts"/> (Vergleich mit dem bisher Gemischten,
        ''' <see cref="GhostMaskAgainstSum"/>), ebenso weich, und <paramref name="clippedGhosts"/> (Vergleich mit dem
        ''' Weiss der Bezugsaufnahme, <see cref="GhostMaskAgainstClipped"/>). Wie sehr die Aufnahme dort herausfaellt,
        ''' steht danach in <paramref name="contradiction"/>, je Punkt der kleinste Wert aller Aufnahmen: passt eine
        ''' zum Weiss, gilt sie, erst wenn alle widersprechen, die Bezugsaufnahme. Bevorzugt eine Maske die
        ''' Aufnahme, faellt sie nicht heraus.</summary>
        Private Shared Sub Accumulate(pixels As Single(), width As Integer, height As Integer,
                                      factor As Double, gain As Double, largestFactor As Double, white As Single(),
                                      shiftX As Integer, shiftY As Integer,
                                      saturated As Byte(), ghosts As Byte(), refSaturated As Byte(), covered As Byte(),
                                      sums As Single(), weights As Single(), valid As Byte(),
                                      parallel As ParallelOptions, Optional mask As MergeShotMask = Nothing,
                                      Optional saturatedGhosts As Byte() = Nothing,
                                      Optional clippedGhosts As Byte() = Nothing,
                                      Optional contradiction As Single() = Nothing)
            Dim k = CSng(factor)
            Dim scale = 1.0 / (factor * factor * gain)
            ' Gewicht gesaettigter Punkte: verschwindend klein gegen jedes echte Gewicht (das kleinste
            ' echte liegt bei Faktor 128 ueber 1), und mit dem Faktor so steil steigend, dass die
            ' dunkelste Aufnahme dort bleibt.
            Dim fallback = CSng(0.000000000001 * Math.Pow(Math.Max(0.0, factor / Math.Max(largestFactor, factor)), 8.0))
            Dim readVariance = ReadNoise * ReadNoise
            Const rolloffSpan As Single = SaturationLevel - RolloffStart
            Dim softColumns = If(ghosts Is Nothing, Nothing, SoftGhostColumns(ghosts, width, height))
            Dim saturatedColumns = If(saturatedGhosts Is Nothing, Nothing, SoftGhostColumns(saturatedGhosts, width, height))
            Dim clippedColumns = If(clippedGhosts Is Nothing, Nothing, SoftGhostColumns(clippedGhosts, width, height))
            Dim prefers = mask IsNot Nothing AndAlso mask.Effect <> MergeMaskEffect.Avoid
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim sy = y + shiftY
                    If sy < 0 OrElse sy >= height Then Return
                    For x = 0 To width - 1
                        Dim sx = x + shiftX
                        If sx < 0 OrElse sx >= width Then Continue For
                        Dim p = y * width + x
                        If covered IsNot Nothing AndAlso covered(p) = 0 Then Continue For
                        Dim sp = sy * width + sx
                        Dim so = sp * 3
                        Dim r = pixels(so), g = pixels(so + 1), b = pixels(so + 2)
                        Dim highest = Math.Max(r, Math.Max(g, b))
                        Dim w As Single
                        Dim real = False
                        If saturated(sp) <> 0 OrElse highest >= SaturationLevel Then
                            w = fallback
                        Else
                            Dim s = 1.0F
                            If highest > RolloffStart Then
                                Dim t = (highest - RolloffStart) / rolloffSpan
                                s = 1.0F - t * t * (3.0F - 2.0F * t)
                            End If
                            Dim mean = Math.Max(0.0, (CDbl(r) + g + b) / 3.0)
                            w = CSng(s * scale / (mean / ShotNoiseGain + readVariance))
                            real = s > 0.0F
                            If Not real Then w = fallback
                        End If
                        If Not real Then RebuildClipped(r, g, b, white)
                        If softColumns IsNot Nothing AndAlso refSaturated(p) = 0 Then w *= 1.0F - SoftGhostAt(softColumns, width, x, y)
                        If saturatedColumns IsNot Nothing AndAlso refSaturated(p) <> 0 Then w *= 1.0F - SoftGhostAt(saturatedColumns, width, x, y)
                        If contradiction IsNot Nothing AndAlso real AndAlso refSaturated(p) <> 0 Then
                            Dim against = If(clippedColumns Is Nothing, 0.0F, SoftGhostAt(clippedColumns, width, x, y))
                            If prefers AndAlso against > 0.0F Then against *= CSng(1.0 - mask.AmountAt((x + 0.5) / width, (y + 0.5) / height))
                            w *= 1.0F - against
                            contradiction(p) = If(contradiction(p) < 0.0F, against, Math.Min(contradiction(p), against))
                        End If
                        ' Maske je Aufnahme: nur auf echte Gewichte, ein gesaettigter Punkt bleibt draussen.
                        If mask IsNot Nothing AndAlso real Then w *= mask.HdrGainAt(x, y, width, height)
                        If w <= 0.0F Then Continue For
                        Dim o = p * 3
                        sums(o) += w * k * Math.Max(0.0F, r)
                        sums(o + 1) += w * k * Math.Max(0.0F, g)
                        sums(o + 2) += w * k * Math.Max(0.0F, b)
                        weights(p) += w
                        If real Then valid(p) = 1
                    Next
                End Sub)
        End Sub

        ''' <summary>Die Belichtungsverschmelzung statt <see cref="Accumulate"/> (fertige Bilder): die
        ''' Aufnahme in den Werten der Datei auf dem Raster der Bezugsaufnahme, ihre Gewichte nach Mertens,
        ''' null wo sie nicht deckt und in bewegten Feldern (ausser die Bezugsaufnahme ist dort gesaettigt,
        ''' dieselbe Regel wie im Licht), die Maske je Aufnahme als Faktor wie bei HDR.</summary>
        Private Shared Sub FuseFrame(fusion As ExposureFusion, options As HdrMergeOptions, pixels As Single(), refPixels As Single(),
                                     width As Integer, height As Integer, shiftX As Integer, shiftY As Integer,
                                     ghosts As Byte(), refSaturated As Byte(), covered As Byte(), mask As MergeShotMask,
                                     originMap As MergeOriginMap, frameIndex As Integer, parallel As ParallelOptions)
            Dim encoded = ExposureFusion.Encode(pixels, width, height, shiftX, shiftY, covered, refPixels, parallel)
            Dim weights = ExposureFusion.Weights(encoded, width, height, options.FusionContrastExponent,
                                                 options.FusionSaturationExponent, options.FusionExposureExponent, parallel)
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim sy = y + shiftY
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim sx = x + shiftX
                        If sy < 0 OrElse sy >= height OrElse sx < 0 OrElse sx >= width OrElse
                           (covered IsNot Nothing AndAlso covered(p) = 0) OrElse
                           (ghosts IsNot Nothing AndAlso ghosts((y \ GhostBlock) * blocksX + (x \ GhostBlock)) <> 0 AndAlso refSaturated(p) = 0) Then
                            weights(p) = 0.0F
                        ElseIf mask IsNot Nothing Then
                            weights(p) *= mask.HdrGainAt(x, y, width, height)
                        End If
                    Next
                End Sub)
            originMap?.Observe(frameIndex, weights, cumulative:=False)
            fusion.Add(encoded, weights)
        End Sub

        ''' <summary>Der Faktor, der die Aufnahme auf die Bezugsaufnahme bringt, aus den Punkten (jeder
        ''' vierte beider Achsen), wo beide ungesaettigt zwischen <see cref="FactorLow"/> und
        ''' <see cref="FactorHigh"/> liegen: Gruen der Bezugsaufnahme durch Gruen der Aufnahme als
        ''' Verhaeltnis der SUMMEN, nach Abzug der Punkte, deren eigenes Verhaeltnis unter dem 10. oder
        ''' ueber dem 90. Perzentil liegt (Bewegung, Kanten).
        '''
        ''' Summen statt Median der einzelnen Verhaeltnisse: die Kennlinie der Kameras ist nicht ganz
        ''' proportional (M1: das Verhaeltnis zweier Aufnahmen wandert ueber die Helligkeit um einige
        ''' Hundertstel Blenden), und der Median gab den vielen dunklen Punkten dasselbe Gewicht wie den
        ''' hellen. Die Summe gewichtet nach dem Wert, also dort, wo die Aufnahme in der Mischung
        ''' zaehlt; die Mitten trafen die Bezugsaufnahme damit besser (Plan, M1).
        '''
        ''' Mit <paramref name="mergedWeights"/> gegen das bisher Gemischte: <paramref name="refPixels"/> sind
        ''' dann die Summen, <paramref name="refSaturated"/> ist die Karte der Punkte mit echtem Beitrag
        ''' (1 heisst brauchbar), und die obere Grenze gilt nur fuer die Aufnahme.</summary>
        Friend Shared Function MeasureFactor(refPixels As Single(), refSaturated As Byte(),
                                             pixels As Single(), saturated As Byte(),
                                             width As Integer, height As Integer,
                                             shiftX As Integer, shiftY As Integer,
                                             Optional low As Single = FactorLow,
                                             Optional high As Single = FactorHigh,
                                             Optional mergedWeights As Single() = Nothing) As (Factor As Double, Samples As Integer)
            Const stride As Integer = 4
            Dim rows = (height + stride - 1) \ stride
            Dim perRow(rows - 1) As List(Of (Ratio As Double, A As Double, B As Double))
            System.Threading.Tasks.Parallel.For(0, rows,
                Sub(row)
                    Dim y = row * stride
                    Dim list As New List(Of (Ratio As Double, A As Double, B As Double))()
                    perRow(row) = list
                    Dim sy = y + shiftY
                    If sy < 0 OrElse sy >= height Then Return
                    For x = 0 To width - 1 Step stride
                        Dim sx = x + shiftX
                        If sx < 0 OrElse sx >= width Then Continue For
                        Dim p = y * width + x
                        Dim sp = sy * width + sx
                        If saturated(sp) <> 0 OrElse Not InFactorRange(pixels, sp * 3, low, high) Then Continue For
                        Dim a = refPixels(p * 3 + 1), b = pixels(sp * 3 + 1)
                        If mergedWeights Is Nothing Then
                            If refSaturated(p) <> 0 OrElse Not InFactorRange(refPixels, p * 3, low, high) Then Continue For
                        Else
                            If refSaturated(p) = 0 OrElse mergedWeights(p) <= 0.0F Then Continue For
                            a /= mergedWeights(p)
                            If a < low Then Continue For
                        End If
                        If a <= 0.0F OrElse b <= 0.0F Then Continue For
                        list.Add((CDbl(a) / b, CDbl(a), CDbl(b)))
                    Next
                End Sub)
            Dim all As New List(Of (Ratio As Double, A As Double, B As Double))()
            For Each list In perRow
                all.AddRange(list)
            Next
            If all.Count = 0 Then Return (Double.NaN, 0)
            Dim ratios = all.Select(Function(t) t.Ratio).ToArray()
            Array.Sort(ratios)
            Dim lowRatio = ratios(CInt(Math.Floor((ratios.Length - 1) * 0.1)))
            Dim highRatio = ratios(CInt(Math.Ceiling((ratios.Length - 1) * 0.9)))
            ' In der Reihenfolge der Zeilen summiert: dasselbe Ergebnis bei jeder Fadenzahl.
            Dim sumA = 0.0, sumB = 0.0
            Dim used = 0
            For Each t In all
                If t.Ratio < lowRatio OrElse t.Ratio > highRatio Then Continue For
                sumA += t.A
                sumB += t.B
                used += 1
            Next
            If used = 0 OrElse sumB <= 0 Then Return (Double.NaN, 0)
            Return (sumA / sumB, all.Count)
        End Function

        Private Shared Function InFactorRange(pixels As Single(), o As Integer, low As Single, high As Single) As Boolean
            Dim highest = Math.Max(pixels(o), Math.Max(pixels(o + 1), pixels(o + 2)))
            Return highest >= low AndAlso highest <= high
        End Function

        ''' <summary>Die Verschiebung einer Aufnahme gegen die Bezugsaufnahme in ganzen Punkten, ueber
        ''' drei Stufen (Viertel, Haelfte, voll). Kosten je Lage: Streuung des Unterschieds der
        ''' logarithmischen Gruenwerte ueber die Punkte, die in beiden Aufnahmen gut belichtet sind
        ''' (die Streuung, nicht das Quadrat: ein falscher Faktor verschiebt den Unterschied nur).
        ''' Trusted, wenn das Minimum der vollen Stufe in beiden Richtungen deutlich ist und nicht am
        ''' Rand der groben Suche liegt.
        '''
        ''' ZWEI KANDIDATEN: das Minimum der groben Suche und die Lage ohne Verschiebung, beide auf der
        ''' Haelfte und voll verfeinert; es gilt der mit den kleineren vollen Kosten. Ein feines,
        ''' regelmaessiges Muster (Zaun, Fliesen) kann im Viertel ein falsches Minimum weit weg
        ''' vortaeuschen; vom Stativ liegt die richtige Lage nahe null.</summary>
        Friend Shared Function EstimateShift(refPixels As Single(), pixels As Single(), width As Integer, height As Integer,
                                             factor As Double, parallel As ParallelOptions,
                                             Optional region As MergeAlignmentRegion = Nothing) As (X As Integer, Y As Integer, Trusted As Boolean, ResidualX As Double, ResidualY As Double)
            Dim none = (0, 0, False, Double.NaN, Double.NaN)
            ' Viertel und Haelfte: Mittel des Gruens je Block, logarithmisch, NaN wo nicht nutzbar. Mit
            ' einem Bereich fuer die Ausrichtung zaehlen nur die Bloecke der Bezugsaufnahme darin.
            Dim quarterRef = BlockLog(refPixels, width, height, 4, 1.0, parallel)
            Dim quarterImg = BlockLog(pixels, width, height, 4, factor, parallel)
            Dim qw = width \ 4, qh = height \ 4
            region.MaskBlocks(quarterRef, qw, qh, 4, width, height)
            If qw < 4 * QuarterSearch OrElse qh < 4 * QuarterSearch Then Return none
            Dim best = SearchShift(quarterRef, quarterImg, qw, qh, 0, 0, QuarterSearch, 1, parallel)
            If best.Costs Is Nothing Then Return none
            Dim coarseUsable = Math.Abs(best.X) < QuarterSearch AndAlso Math.Abs(best.Y) < QuarterSearch
            quarterRef = Nothing : quarterImg = Nothing

            Dim halfRef = BlockLog(refPixels, width, height, 2, 1.0, parallel)
            Dim halfImg = BlockLog(pixels, width, height, 2, factor, parallel)
            Dim fullRef = BlockLog(refPixels, width, height, 1, 1.0, parallel)
            Dim fullImg = BlockLog(pixels, width, height, 1, factor, parallel)
            region.MaskBlocks(halfRef, width \ 2, height \ 2, 2, width, height)
            region.MaskBlocks(fullRef, width, height, 1, width, height)
            Dim candidates As New List(Of (X As Integer, Y As Integer))()
            If coarseUsable Then candidates.Add((best.X, best.Y))
            If Not coarseUsable OrElse best.X <> 0 OrElse best.Y <> 0 Then candidates.Add((0, 0))
            Dim chosen As (HalfX As Integer, HalfY As Integer, X As Integer, Y As Integer, Costs As Double())? = Nothing
            Dim chosenCost = Double.MaxValue
            For Each candidate In candidates
                Dim half = SearchShift(halfRef, halfImg, width \ 2, height \ 2, candidate.X * 2, candidate.Y * 2, 2, 1, parallel)
                If half.Costs Is Nothing Then Continue For
                Dim fullTry = SearchShift(fullRef, fullImg, width, height, half.X * 2, half.Y * 2, 2, 2, parallel)
                If fullTry.Costs Is Nothing Then Continue For
                Dim index = (fullTry.Y - half.Y * 2 + 2) * 5 + (fullTry.X - half.X * 2 + 2)
                Dim cost = fullTry.Costs(index)
                If cost < chosenCost Then
                    chosenCost = cost
                    chosen = (half.X, half.Y, fullTry.X, fullTry.Y, fullTry.Costs)
                End If
            Next
            If Not chosen.HasValue Then Return none
            Dim full = (X:=chosen.Value.X, Y:=chosen.Value.Y, Costs:=chosen.Value.Costs)
            ' Die Kosten um das Minimum: (dx, dy) relativ zur Mitte der Suche, Feld 5 x 5.
            Dim cx = full.X - chosen.Value.HalfX * 2 + 2, cy = full.Y - chosen.Value.HalfY * 2 + 2
            If cx < 1 OrElse cx > 3 OrElse cy < 1 OrElse cy > 3 Then Return none
            Dim c0 = full.Costs(cy * 5 + cx)
            Dim left = full.Costs(cy * 5 + cx - 1), right = full.Costs(cy * 5 + cx + 1)
            Dim up = full.Costs((cy - 1) * 5 + cx), down = full.Costs((cy + 1) * 5 + cx)
            If Double.IsNaN(c0) OrElse Double.IsNaN(left) OrElse Double.IsNaN(right) OrElse Double.IsNaN(up) OrElse Double.IsNaN(down) Then Return none
            ' Struktur in beiden Richtungen: jeder Nachbar mindestens 2 Prozent teurer.
            Dim margin = c0 * 0.02 + 0.000000001
            If left - c0 < margin OrElse right - c0 < margin OrElse up - c0 < margin OrElse down - c0 < margin Then Return none
            Dim residualX = (left - right) / (2.0 * (left - 2.0 * c0 + right))
            Dim residualY = (up - down) / (2.0 * (up - 2.0 * c0 + down))
            Return (full.X, full.Y, True, residualX, residualY)
        End Function

        ''' <summary>Log des mittleren Gruens je Block von <paramref name="size"/> Punkten, mal
        ''' <paramref name="factor"/>; NaN, wo ein Kanal gesaettigt ist oder das Gruen unter
        ''' <paramref name="floor"/> liegt.</summary>
        Private Shared Function BlockLog(pixels As Single(), width As Integer, height As Integer, size As Integer,
                                         factor As Double, parallel As ParallelOptions,
                                         Optional floor As Double = 0.005) As Single()
            Dim bw = width \ size, bh = height \ size
            Dim result(bw * bh - 1) As Single
            Dim area = size * size
            System.Threading.Tasks.Parallel.For(0, bh, parallel,
                Sub(by)
                    For bx = 0 To bw - 1
                        Dim sum = 0.0
                        Dim bad = False
                        For dy = 0 To size - 1
                            Dim row = (by * size + dy) * width
                            For dx = 0 To size - 1
                                Dim o = (row + bx * size + dx) * 3
                                Dim gv = pixels(o + 1)
                                If pixels(o) >= SaturationLevel OrElse gv >= SaturationLevel OrElse pixels(o + 2) >= SaturationLevel Then bad = True
                                sum += gv
                            Next
                        Next
                        Dim mean = sum / area
                        result(by * bw + bx) = If(bad OrElse mean < floor, Single.NaN, CSng(Math.Log(mean * factor)))
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Sucht in einem Quadrat von +-<paramref name="radius"/> um (centerX, centerY) die
        ''' Lage mit der kleinsten Streuung des Unterschieds; <paramref name="stride"/> duennt die
        ''' Punkte aus. Costs traegt die Kosten aller Lagen zeilenweise, NaN bei zu wenig Ueberdeckung.</summary>
        Private Shared Function SearchShift(a As Single(), b As Single(), width As Integer, height As Integer,
                                            centerX As Integer, centerY As Integer, radius As Integer, stride As Integer,
                                            parallel As ParallelOptions) As (X As Integer, Y As Integer, Costs As Double())
            Dim side = radius * 2 + 1
            Dim costs(side * side - 1) As Double
            Dim counts(side * side - 1) As Long
            ShiftCosts(a, b, width, height, centerX, centerY, radius, stride, costs, counts, parallel)
            ' Zu wenig Ueberdeckung zaehlt nicht: unter einem Viertel der besten.
            Dim most = counts.Max()
            If most < 100 Then Return (0, 0, Nothing)
            Dim bestIndex = -1
            For i = 0 To costs.Length - 1
                If counts(i) * 4 < most Then costs(i) = Double.NaN : Continue For
                If bestIndex < 0 OrElse costs(i) < costs(bestIndex) Then bestIndex = i
            Next
            If bestIndex < 0 Then Return (0, 0, Nothing)
            Return (centerX - radius + (bestIndex Mod side), centerY - radius + (bestIndex \ side), costs)
        End Function

        ''' <summary>Fuer jede Lage (dx, dy) um (centerX, centerY) die Streuung von a(x, y) minus
        ''' b(x+dx, y+dy) ueber die Punkte, die in beiden gelten (<paramref name="costs"/>, NaN ohne
        ''' Punkte), und deren Zahl.
        '''
        ''' Alle Lagen laufen in EINEM Durchgang ueber die Zeilen: je Lage ein eigener Durchgang zog die
        ''' beiden Bilder dutzendfach durch den Speicher. Summiert wird je Lage und Zeile in der Folge der
        ''' Punkte, danach in Zeilenfolge; auch die Fassung mit acht Lagen nebeneinander haelt diese Folge
        ''' ein (gebuendelt sind die Lagen, nicht die Punkte), das Ergebnis haengt also weder am Prozessor
        ''' noch an der Fadenzahl.</summary>
        Private Shared Sub ShiftCosts(a As Single(), b As Single(), width As Integer, height As Integer,
                                      centerX As Integer, centerY As Integer, radius As Integer, stride As Integer,
                                      costs As Double(), counts As Long(), parallel As ParallelOptions)
            Dim side = radius * 2 + 1
            Dim places = side * side
            Dim rows = (height + stride - 1) \ stride
            Dim sum(rows * places - 1) As Double
            Dim square(rows * places - 1) As Double
            Dim count(rows * places - 1) As Long
            Dim firstDx = centerX - radius
            Dim wide = Vector256.IsHardwareAccelerated
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(row)
                    Dim y = row * stride
                    For j = 0 To side - 1
                        Dim sy = y + centerY - radius + j
                        If sy < 0 OrElse sy >= height Then Continue For
                        Dim into = row * places + j * side
                        For i = 0 To side - 1 Step ShiftLanes
                            If wide Then
                                ShiftRowWide(a, y * width, b, sy * width, width, firstDx + i, stride, Math.Min(ShiftLanes, side - i), sum, square, count, into + i)
                            Else
                                For lane = i To Math.Min(side, i + ShiftLanes) - 1
                                    ShiftRow(a, y * width, b, sy * width, 0, width, firstDx + lane, width, stride,
                                             sum(into + lane), square(into + lane), count(into + lane))
                                Next
                            End If
                        Next
                    Next
                End Sub)
            For place = 0 To places - 1
                Dim total = 0.0, totalSquare = 0.0
                Dim totalCount = 0L
                For row = 0 To rows - 1
                    Dim o = row * places + place
                    total += sum(o) : totalSquare += square(o) : totalCount += count(o)
                Next
                counts(place) = totalCount
                If totalCount = 0 Then
                    costs(place) = Double.NaN
                Else
                    Dim mean = total / totalCount
                    costs(place) = totalSquare / totalCount - mean * mean
                End If
            Next
        End Sub

        ''' <summary>So viele Lagen nebeneinander rechnet <see cref="ShiftRowWide"/> zugleich.</summary>
        Private Const ShiftLanes As Integer = 8

        ''' <summary>Eine Zeile einer Lage fuer x ab <paramref name="fromX"/> bis vor
        ''' <paramref name="toX"/>, zu den Summen dazu.</summary>
        Private Shared Sub ShiftRow(a As Single(), rowA As Integer, b As Single(), rowB As Integer, fromX As Integer, toX As Integer,
                                    dx As Integer, width As Integer, stride As Integer,
                                    ByRef sum As Double, ByRef square As Double, ByRef count As Long)
            Dim s = sum, q = square
            Dim n = count
            For x = fromX To toX - 1 Step stride
                Dim sx = x + dx
                If sx < 0 OrElse sx >= width Then Continue For
                Dim d = CDbl(a(rowA + x)) - b(rowB + sx)
                If Double.IsNaN(d) Then Continue For
                s += d : q += d * d : n += 1
            Next
            sum = s : square = q : count = n
        End Sub

        ''' <summary>Dieselbe Zeile fuer <paramref name="lanes"/> Lagen ab <paramref name="dx"/> zugleich:
        ''' die Mitte, in der alle acht im Bild liegen, gebuendelt, die Raender je Lage einzeln davor und
        ''' danach, damit die Folge der Summanden dieselbe bleibt.</summary>
        Private Shared Sub ShiftRowWide(a As Single(), rowA As Integer, b As Single(), rowB As Integer, width As Integer,
                                        dx As Integer, stride As Integer, lanes As Integer,
                                        sum As Double(), square As Double(), count As Long(), into As Integer)
            Dim first = Math.Max(0, -dx)
            first = Math.Min(width, ((first + stride - 1) \ stride) * stride)
            ' Bis vor die Stelle, an der die letzte der acht Lagen aus der Zeile liefe.
            Dim last = Math.Max(first, Math.Min(width, width - dx - ShiftLanes + 1))
            Dim s0 = Vector256(Of Double).Zero, s1 = Vector256(Of Double).Zero
            Dim q0 = Vector256(Of Double).Zero, q1 = Vector256(Of Double).Zero
            Dim n0 = Vector256(Of Double).Zero, n1 = Vector256(Of Double).Zero
            Dim ones = Vector256.Create(1.0)
            Dim head(ShiftLanes * 3 - 1) As Double
            Dim n As Long
            For lane = 0 To lanes - 1
                n = 0
                ShiftRow(a, rowA, b, rowB, 0, first, dx + lane, width, stride, head(lane), head(ShiftLanes + lane), n)
                head(ShiftLanes * 2 + lane) = n
            Next
            s0 = Vector256.Create(head(0), head(1), head(2), head(3)) : s1 = Vector256.Create(head(4), head(5), head(6), head(7))
            q0 = Vector256.Create(head(8), head(9), head(10), head(11)) : q1 = Vector256.Create(head(12), head(13), head(14), head(15))
            n0 = Vector256.Create(head(16), head(17), head(18), head(19)) : n1 = Vector256.Create(head(20), head(21), head(22), head(23))
            Dim x = first
            While x < last
                Dim va = a(rowA + x)
                If Not Single.IsNaN(va) Then
                    Dim o = rowB + x + dx
                    Dim va2 = Vector256.Create(CDbl(va))
                    Dim values = Vector256.LoadUnsafe(b(o))
                    Dim d0 = Vector256.Subtract(va2, Vector256.WidenLower(values))
                    Dim d1 = Vector256.Subtract(va2, Vector256.WidenUpper(values))
                    ' Nur NaN ist ungleich sich selbst; dort wird null addiert, was keine Summe aendert.
                    Dim m0 = Vector256.Equals(d0, d0), m1 = Vector256.Equals(d1, d1)
                    d0 = Vector256.BitwiseAnd(d0, m0) : d1 = Vector256.BitwiseAnd(d1, m1)
                    s0 = Vector256.Add(s0, d0) : s1 = Vector256.Add(s1, d1)
                    q0 = Vector256.Add(q0, Vector256.Multiply(d0, d0)) : q1 = Vector256.Add(q1, Vector256.Multiply(d1, d1))
                    n0 = Vector256.Add(n0, Vector256.BitwiseAnd(ones, m0)) : n1 = Vector256.Add(n1, Vector256.BitwiseAnd(ones, m1))
                End If
                x += stride
            End While
            For lane = 0 To lanes - 1
                Dim upper = lane >= 4
                Dim part = lane And 3
                Dim s = If(upper, s1, s0).GetElement(part), q = If(upper, q1, q0).GetElement(part)
                n = CLng(If(upper, n1, n0).GetElement(part))
                ShiftRow(a, rowA, b, rowB, x, width, dx + lane, width, stride, s, q, n)
                sum(into + lane) = s : square(into + lane) = q : count(into + lane) = n
            Next
        End Sub

        ''' <summary>Die Werte einer Stufe: Mindestabweichung (Anteil des groesseren Mittels), wie viele
        ''' Standardabweichungen des Rauschens, und um wie viele Felder erweitert wird.</summary>
        Public Shared Function GhostParameters(level As MergeGhostLevel) As (Relative As Double, Sigmas As Double, Grow As Integer)
            Select Case level
                Case MergeGhostLevel.Low : Return (0.2, 6.0, 1)
                Case MergeGhostLevel.High : Return (0.05, 3.0, 2)
                Case Else : Return (GhostRelative, 4.0, 1)
            End Select
        End Function

        ''' <summary>Die Felder, in denen sich die Aufnahme gegen die Bezugsaufnahme bewegt hat, um ein
        ''' Feld erweitert, samt ihrem Anteil an der Flaeche (Stufe mittel).</summary>
        Friend Shared Function GhostMask(refPixels As Single(), refSaturated As Byte(),
                                         pixels As Single(), saturated As Byte(),
                                         width As Integer, height As Integer,
                                         factor As Double, shiftX As Integer, shiftY As Integer) As (Mask As Byte(), Fraction As Double)
            Return GhostMaskAt(refPixels, refSaturated, pixels, saturated, width, height, factor, shiftX, shiftY, MergeGhostLevel.Medium, 1.0)
        End Function

        ''' <summary>Belichtungsverschmelzung: das Ausrichtungsbild einer Aufnahme, deren Gruen vorher ueber
        ''' die Kennlinie (<see cref="BrightnessMapping"/>, gemessen bei der Verschiebung der groben Suche) in
        ''' die Helligkeit der Bezugsaufnahme gebracht ist. Die Ausrichtung rechnet auf der logarithmischen
        ''' Helligkeit und schaetzt einen festen Summand fuer die Belichtung; eine Tonkurve aendert aber auch
        ''' die Steigung (die Tiefen einer dunklen Aufnahme liegen nach einer S-Kurve doppelt so steil), und
        ''' bei einem Verlauf durchs Bild nimmt dann der Massstab den Unterschied auf (gemessen an einer
        ''' synthetischen Reihe: Ecken bis 8,4 Punkte ohne Bewegung). Wo die Kennlinie nichts weiss, ist der
        ''' Punkt nicht nutzbar (NaN). Nothing ohne Kennlinie; dann gilt das Bild aus den Punkten.</summary>
        Friend Shared Function ToneMatchedAlignmentImage(refPixels As Single(), refSaturated As Byte(),
                                                         pixels As Single(), saturated As Byte(),
                                                         width As Integer, height As Integer,
                                                         shiftX As Integer, shiftY As Integer,
                                                         parallel As ParallelOptions) As AlignmentImage
            Dim mapping = BrightnessMapping(refPixels, refSaturated, pixels, saturated, width, height, shiftX, shiftY)
            If mapping Is Nothing Then Return Nothing
            ' Dieselben Grenzen wie ImageAlignmentService.BuildImage, die Untergrenze nach dem Angleichen.
            Const saturation As Single = 0.95F
            Const floor As Double = 0.003
            Dim values(CInt(CLng(width) * height) - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        Dim o = p * 3
                        values(p) = Single.NaN
                        If pixels(o) >= saturation OrElse pixels(o + 1) >= saturation OrElse pixels(o + 2) >= saturation Then Continue For
                        Dim mapped = mapping(pixels(o + 1))
                        If Double.IsNaN(mapped) OrElse mapped < floor Then Continue For
                        values(p) = CSng(Math.Log(mapped))
                    Next
                End Sub)
            Return ImageAlignmentService.FromValues(values, width, height, parallel)
        End Function

        ''' <summary>Belichtungsverschmelzung: die Kennlinie, die das Gruen der Aufnahme auf das des
        ''' Vergleichsbilds bringt, als Funktion. Fertige Bilder tragen eine Tonkurve; ein einzelner Faktor
        ''' trifft sie nicht (gemessen bis zwei Blenden neben den Aufnahmedaten, und die Geistermaske griff
        ''' dann an ruhigen Reihen auf bis 69 Prozent der Flaeche). Je Stufe des Logarithmus der Aufnahme
        ''' (<see cref="MappingBins"/> Stufen von 2^-12 bis 1) der Median des Verhaeltnisses ueber jeden
        ''' vierten Punkt beider Achsen, wo beide ungesaettigt sind; leere Stufen zwischen besetzten nehmen die
        ''' naechste besetzte, dazwischen linear im Logarithmus. Unter der ersten und ueber der letzten
        ''' besetzten Stufe gibt die Funktion NaN: dort ist die Kurve unbekannt, und ein Fortschreiben gab an
        ''' den tiefen Stellen einer dunklen Aufnahme falsche Bewegung. Nothing ohne eine besetzte Stufe.</summary>
        Friend Shared Function BrightnessMapping(target As Single(), targetSaturated As Byte(),
                                                 pixels As Single(), saturated As Byte(),
                                                 width As Integer, height As Integer,
                                                 shiftX As Integer, shiftY As Integer) As Func(Of Double, Double)
            Const stride As Integer = 4
            Const lowest As Double = -12.0
            Dim binWidth = -lowest / MappingBins
            Dim rows = (height + stride - 1) \ stride
            Dim perRow(rows - 1) As List(Of (Bin As Integer, Ratio As Double))
            System.Threading.Tasks.Parallel.For(0, rows,
                Sub(row)
                    Dim y = row * stride
                    Dim list As New List(Of (Bin As Integer, Ratio As Double))()
                    perRow(row) = list
                    Dim sy = y + shiftY
                    If sy < 0 OrElse sy >= height Then Return
                    For x = 0 To width - 1 Step stride
                        Dim sx = x + shiftX
                        If sx < 0 OrElse sx >= width Then Continue For
                        Dim p = y * width + x
                        Dim sp = sy * width + sx
                        If targetSaturated(p) <> 0 OrElse saturated(sp) <> 0 Then Continue For
                        Dim a = CDbl(target(p * 3 + 1)), v = CDbl(pixels(sp * 3 + 1))
                        If a <= 0 OrElse v <= 0 Then Continue For
                        Dim position = Math.Log(v, 2.0)
                        If position < lowest Then Continue For
                        list.Add((Math.Min(MappingBins - 1, CInt(Math.Floor((position - lowest) / binWidth))), Math.Log(a / v, 2.0)))
                    Next
                End Sub)
            Dim byBin(MappingBins - 1) As List(Of Double)
            For b = 0 To MappingBins - 1
                byBin(b) = New List(Of Double)()
            Next
            For Each list In perRow
                For Each entry In list
                    byBin(entry.Bin).Add(entry.Ratio)
                Next
            Next
            Dim logRatio(MappingBins - 1) As Double
            Dim known(MappingBins - 1) As Boolean
            For b = 0 To MappingBins - 1
                If byBin(b).Count < MappingMinimumSamples Then Continue For
                byBin(b).Sort()
                logRatio(b) = byBin(b)(byBin(b).Count \ 2)
                known(b) = True
            Next
            If Not known.Contains(True) Then Return Nothing
            Dim firstKnown = Array.IndexOf(known, True), lastKnown = Array.LastIndexOf(known, True)
            Dim lowValid = lowest + firstKnown * binWidth, highValid = lowest + (lastKnown + 1) * binWidth
            ' Leere Stufen: die naechste besetzte (nach unten, sonst nach oben).
            For b = 0 To MappingBins - 1
                If known(b) Then Continue For
                Dim nearest = -1
                For d = 1 To MappingBins
                    If b - d >= 0 AndAlso known(b - d) Then nearest = b - d : Exit For
                    If b + d < MappingBins AndAlso known(b + d) Then nearest = b + d : Exit For
                Next
                logRatio(b) = logRatio(nearest)
            Next
            Return Function(v As Double) As Double
                       If v <= 0 Then Return Double.NaN
                       Dim position = Math.Log(v, 2.0)
                       If position < lowValid OrElse position > highValid Then Return Double.NaN
                       Dim t = (position - lowest) / binWidth - 0.5
                       Dim i0 = CInt(Math.Max(0.0, Math.Min(MappingBins - 1, Math.Floor(t))))
                       Dim i1 = Math.Min(MappingBins - 1, i0 + 1)
                       Dim f = Math.Max(0.0, Math.Min(1.0, t - i0))
                       Return v * Math.Pow(2.0, logRatio(i0) + f * (logRatio(i1) - logRatio(i0)))
                   End Function
        End Function

        ''' <summary>Wie <see cref="GhostMask"/> mit Stufe und einem Faktor fuer das Vergleichsbild
        ''' (<paramref name="refPixels"/> mal <paramref name="refFactor"/> liegt in der Helligkeit der
        ''' Bezugsaufnahme; 1 fuer die Bezugsaufnahme selbst, sonst das Basisbild).
        ''' <paramref name="mapping"/> (Belichtungsverschmelzung) bringt das Gruen der Aufnahme vor dem
        ''' Faktor auf das Vergleichsbild (<see cref="BrightnessMapping"/>); wo sie keinen Wert kennt, zaehlt
        ''' die Stelle nicht. <paramref name="gain"/> und <paramref name="refGain"/> sind die Verstaerkungen
        ''' fuer das Rauschmodell (<see cref="NoiseGain"/>).</summary>
        Friend Shared Function GhostMaskAt(refPixels As Single(), refSaturated As Byte(),
                                           pixels As Single(), saturated As Byte(),
                                           width As Integer, height As Integer,
                                           factor As Double, shiftX As Integer, shiftY As Integer,
                                           level As MergeGhostLevel, refFactor As Double,
                                           Optional mapping As Func(Of Double, Double) = Nothing,
                                           Optional gain As Double = 1.0, Optional refGain As Double = 1.0) As (Mask As Byte(), Fraction As Double)
            Dim parameters = GhostParameters(level)
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            Dim blocksY = (height + GhostBlock - 1) \ GhostBlock
            Dim moving(blocksX * blocksY - 1) As Byte
            Dim readVariance = ReadNoise * ReadNoise
            System.Threading.Tasks.Parallel.For(0, blocksY,
                Sub(by)
                    For bx = 0 To blocksX - 1
                        Dim sumRef = 0.0, sumImg = 0.0, variance = 0.0
                        Dim n = 0
                        For y = by * GhostBlock To Math.Min(height, (by + 1) * GhostBlock) - 1
                            Dim sy = y + shiftY
                            If sy < 0 OrElse sy >= height Then Continue For
                            For x = bx * GhostBlock To Math.Min(width, (bx + 1) * GhostBlock) - 1
                                Dim sx = x + shiftX
                                If sx < 0 OrElse sx >= width Then Continue For
                                Dim p = y * width + x
                                Dim sp = sy * width + sx
                                If refSaturated(p) <> 0 OrElse saturated(sp) <> 0 Then Continue For
                                Dim a = CDbl(refPixels(p * 3 + 1))
                                Dim v = CDbl(pixels(sp * 3 + 1))
                                If a < 0 Then a = 0
                                If v < 0 Then v = 0
                                If mapping IsNot Nothing Then
                                    ' Ausserhalb der bekannten Kennlinie sagt die Stelle nichts.
                                    v = mapping(v)
                                    If Double.IsNaN(v) Then Continue For
                                End If
                                sumRef += a * refFactor
                                sumImg += v * factor
                                variance += refFactor * refFactor * refGain * (a / ShotNoiseGain + readVariance) + factor * factor * gain * (v / ShotNoiseGain + readVariance)
                                n += 1
                            Next
                        Next
                        If n < 32 Then Continue For
                        ' Zu dunkle Felder sagen nichts: LibRaw schneidet das Rauschen unter Schwarz ab,
                        ' der Mittelwert liegt dort zu hoch, bei einer dunklen Aufnahme mal ihrem Faktor
                        ' weit ueber der Bezugsaufnahme.
                        If sumRef / (refFactor * n) < GhostFloor OrElse sumImg / (factor * n) < GhostFloor Then Continue For
                        Dim difference = Math.Abs(sumRef - sumImg)
                        Dim larger = Math.Max(sumRef, sumImg)
                        If difference > parameters.Sigmas * Math.Sqrt(variance) AndAlso difference > parameters.Relative * larger Then
                            moving(by * blocksX + bx) = 1
                        End If
                    Next
                End Sub)
            ' Um ein Feld erweitern: der Rand einer Bewegung liegt oft knapp unter der Schwelle.
            Dim grown(moving.Length - 1) As Byte
            Dim marked = 0L
            For by = 0 To blocksY - 1
                For bx = 0 To blocksX - 1
                    Dim hit = False
                    For ny = Math.Max(0, by - parameters.Grow) To Math.Min(blocksY - 1, by + parameters.Grow)
                        For nx = Math.Max(0, bx - parameters.Grow) To Math.Min(blocksX - 1, bx + parameters.Grow)
                            If moving(ny * blocksX + nx) <> 0 Then hit = True
                        Next
                    Next
                    If hit Then
                        grown(by * blocksX + bx) = 1
                        marked += 1
                    End If
                Next
            Next
            Return (grown, marked / CDbl(grown.Length))
        End Function

        ''' <summary>Die Felder, in denen die Aufnahme dort, wo die Bezugsaufnahme gesaettigt ist, vom
        ''' bisher Gemischten abweicht (Plan Zusammenfuegen 13b, Z3 Teil 2). Der Vergleich gegen die
        ''' Bezugsaufnahme (<see cref="GhostMaskAt"/>) sieht dort nichts; tragen dort aber zwei dunklere
        ''' Aufnahmen, mischte die Summe eine Bewegung zwischen ihnen halbdurchsichtig (gemessen an einer
        ''' kuenstlichen Reihe mit fuenf Aufnahmen: ein Drittel bis die Haelfte der Bewegung blieb stehen).
        ''' Verglichen wird mit dem Mittel aus <paramref name="sums"/> und <paramref name="weights"/>, nur
        ''' an Punkten, wo schon eine Aufnahme echt beigetragen hat (<paramref name="valid"/>); seine
        ''' Varianz ist 1 / Gewicht, weil die Gewichte die Kehrwerte der Varianzen sind. Dieselben Stufen,
        ''' Untergrenzen und dieselbe Erweiterung um Felder wie beim Vergleich gegen die Bezugsaufnahme.</summary>
        Friend Shared Function GhostMaskAgainstSum(sums As Single(), weights As Single(), valid As Byte(), refSaturated As Byte(),
                                                   pixels As Single(), saturated As Byte(),
                                                   width As Integer, height As Integer,
                                                   factor As Double, shiftX As Integer, shiftY As Integer,
                                                   level As MergeGhostLevel, Optional gain As Double = 1.0) As Byte()
            Dim parameters = GhostParameters(level)
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            Dim blocksY = (height + GhostBlock - 1) \ GhostBlock
            Dim moving(blocksX * blocksY - 1) As Byte
            Dim readVariance = ReadNoise * ReadNoise
            Dim any = 0
            System.Threading.Tasks.Parallel.For(0, blocksY,
                Sub(by)
                    For bx = 0 To blocksX - 1
                        Dim sumMerged = 0.0, sumImg = 0.0, variance = 0.0
                        Dim n = 0
                        For y = by * GhostBlock To Math.Min(height, (by + 1) * GhostBlock) - 1
                            Dim sy = y + shiftY
                            If sy < 0 OrElse sy >= height Then Continue For
                            For x = bx * GhostBlock To Math.Min(width, (bx + 1) * GhostBlock) - 1
                                Dim sx = x + shiftX
                                If sx < 0 OrElse sx >= width Then Continue For
                                Dim p = y * width + x
                                If refSaturated(p) = 0 OrElse valid(p) = 0 OrElse weights(p) <= 0.0F Then Continue For
                                Dim sp = sy * width + sx
                                If saturated(sp) <> 0 OrElse pixels(sp * 3 + 1) >= RolloffStart Then Continue For
                                Dim a = Math.Max(0.0, CDbl(sums(p * 3 + 1)) / weights(p))
                                Dim v = Math.Max(0.0, CDbl(pixels(sp * 3 + 1)))
                                ' Nur wo das Gemischte mindestens so sicher ist wie die Aufnahme selbst: stammt
                                ' es aus einer Aufnahme kurz vor dem Saettigen (kleines Gewicht), ist die
                                ' Aufnahme hier das bessere Licht und darf nicht herausfallen (an der
                                ' kuenstlichen Reihe sonst 31 Prozent zu hell, weil nur Abgeschnittenes blieb).
                                If weights(p) < 1.0 / (factor * factor * gain * (v / ShotNoiseGain + readVariance)) Then Continue For
                                sumMerged += a
                                sumImg += v * factor
                                variance += 1.0 / weights(p) + factor * factor * gain * (v / ShotNoiseGain + readVariance)
                                n += 1
                            Next
                        Next
                        If n < 32 Then Continue For
                        If sumMerged / n < GhostFloor OrElse sumImg / (factor * n) < GhostFloor Then Continue For
                        Dim difference = Math.Abs(sumMerged - sumImg)
                        Dim larger = Math.Max(sumMerged, sumImg)
                        If difference > parameters.Sigmas * Math.Sqrt(variance) AndAlso difference > parameters.Relative * larger Then
                            moving(by * blocksX + bx) = 1
                            System.Threading.Interlocked.Exchange(any, 1)
                        End If
                    Next
                End Sub)
            If any = 0 Then Return Nothing
            Return GrowBlocks(moving, blocksX, blocksY, parameters.Grow)
        End Function

        ''' <summary>Felder um <paramref name="grow"/> Felder in jede Richtung erweitert.</summary>
        Private Shared Function GrowBlocks(moving As Byte(), blocksX As Integer, blocksY As Integer, grow As Integer) As Byte()
            Dim grown(moving.Length - 1) As Byte
            For by = 0 To blocksY - 1
                For bx = 0 To blocksX - 1
                    For ny = Math.Max(0, by - grow) To Math.Min(blocksY - 1, by + grow)
                        For nx = Math.Max(0, bx - grow) To Math.Min(blocksX - 1, bx + grow)
                            If moving(ny * blocksX + nx) <> 0 Then grown(by * blocksX + bx) = 1
                        Next
                    Next
                Next
            Next
            Return grown
        End Function

        ''' <summary>So weit unter dem Weiss der Bezugsaufnahme muss eine Aufnahme zusaetzlich zur
        ''' Mindestabweichung der Stufe liegen, damit sie ihm widerspricht (<see cref="GhostMaskAgainstClipped"/>):
        ''' kurz vor dem Saettigen verlaesst die Kennlinie mancher Kamera die Gerade.</summary>
        Public Const ClippedMargin As Double = 0.05
        ''' <summary>So weit muss ein Punkt vom Rand einer abgeschnittenen Flaeche weg sein, damit er dort
        ''' zaehlt: am Rand zeigt schon ein kleiner Rest der Ausrichtung oder das Demosaic weniger Licht.</summary>
        Public Const ClippedInset As Integer = 3

        ''' <summary>Die Felder, in denen die Aufnahme dem Weiss der Bezugsaufnahme widerspricht. Ein
        ''' abgeschnittener Kanal ist eine Untergrenze: jede andere Aufnahme muss dort mindestens so viel Licht
        ''' zeigen. Zeigt sie deutlich weniger, stand in ihr etwas Dunkleres davor, und ohne diesen Vergleich blieb
        ''' es im Ergebnis stehen, weil die Bezugsaufnahme dort kein Gewicht hat. Mehr Licht ist kein
        ''' Widerspruch, das sind die Lichter, fuer die die dunkle Aufnahme da ist. Verglichen werden nur
        ''' Kanaele, die in der Bezugsaufnahme an der Stelle und <see cref="ClippedInset"/> Punkte rundum
        ''' abgeschnitten sind; angrenzende Felder, in denen nur der Rand einer solchen Flaeche liegt, kommen
        ''' dazu. Das Licht zaehlt hoechstens bis zum Weiss, damit helle Punkte im Feld den
        ''' Widerspruch nicht aufwiegen; was das Rauschen dadurch abzieht, ist herausgerechnet. Nothing ohne
        ''' ein solches Feld.</summary>
        Friend Shared Function GhostMaskAgainstClipped(refPixels As Single(), pixels As Single(), saturated As Byte(),
                                                       width As Integer, height As Integer,
                                                       factor As Double, shiftX As Integer, shiftY As Integer,
                                                       level As MergeGhostLevel, Optional gain As Double = 1.0) As Byte()
            Dim parameters = GhostParameters(level)
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            Dim blocksY = (height + GhostBlock - 1) \ GhostBlock
            Dim moving(blocksX * blocksY - 1) As Byte
            Dim readVariance = ReadNoise * ReadNoise
            Dim any = 0
            System.Threading.Tasks.Parallel.For(0, blocksY,
                Sub(by)
                    For bx = 0 To blocksX - 1
                        ' 0: Punkte mit Abstand zum Rand, 1: alle abgeschnittenen.
                        Dim white(1) As Double, light(1) As Double, variance(1) As Double, bias(1) As Double
                        Dim n(1) As Integer
                        For y = Math.Max(ClippedInset, by * GhostBlock) To Math.Min(height - ClippedInset, (by + 1) * GhostBlock) - 1
                            Dim sy = y + shiftY
                            If sy < 0 OrElse sy >= height Then Continue For
                            For x = Math.Max(ClippedInset, bx * GhostBlock) To Math.Min(width - ClippedInset, (bx + 1) * GhostBlock) - 1
                                Dim sx = x + shiftX
                                If sx < 0 OrElse sx >= width Then Continue For
                                Dim o = (y * width + x) * 3
                                If refPixels(o) < SaturationLevel AndAlso refPixels(o + 1) < SaturationLevel AndAlso refPixels(o + 2) < SaturationLevel Then Continue For
                                Dim sp = sy * width + sx
                                If saturated(sp) <> 0 Then Continue For
                                Dim inside = False
                                For c = 0 To 2
                                    If refPixels(o + c) < SaturationLevel Then Continue For
                                    Dim v = Math.Max(0.0, CDbl(pixels(sp * 3 + c)))
                                    Dim spread = factor * factor * gain * (v / ShotNoiseGain + readVariance)
                                    For kind = If(IsClippedAround(refPixels, o + c, width), 0, 1) To 1
                                        white(kind) += SaturationLevel
                                        light(kind) += Math.Min(CDbl(SaturationLevel), v * factor)
                                        variance(kind) += spread
                                        bias(kind) += 0.4 * Math.Sqrt(spread)
                                        If kind = 0 Then inside = True
                                    Next
                                Next
                                If inside Then n(0) += 1
                                n(1) += 1
                            Next
                        Next
                        For kind = 0 To 1
                            Dim missing = white(kind) - light(kind) - bias(kind)
                            ' Fehlt mehr als die Haelfte des Lichts, genuegen weniger Punkte (kleine Lampen).
                            Dim enough = If(kind = 1, 4, If(missing > 0.5 * white(kind), 8, 32))
                            If n(kind) < enough Then Continue For
                            If missing > parameters.Sigmas * Math.Sqrt(variance(kind)) AndAlso
                               missing > (parameters.Relative + ClippedMargin) * white(kind) Then
                                moving(by * blocksX + bx) = CByte(If(kind = 0, 2, 1))
                                If kind = 0 Then System.Threading.Interlocked.Exchange(any, 1)
                                Exit For
                            End If
                        Next
                    Next
                End Sub)
            If any = 0 Then Return Nothing
            ' Von den sicheren Feldern (2) aus auch die angrenzenden, in denen nur der Rand der
            ' abgeschnittenen Flaeche liegt (1); allein sagen die nichts.
            Dim open As New Stack(Of Integer)(Enumerable.Range(0, moving.Length).Where(Function(i) moving(i) = 2))
            Do While open.Count > 0
                Dim at = open.Pop()
                For ny = Math.Max(0, at \ blocksX - 1) To Math.Min(blocksY - 1, at \ blocksX + 1)
                    For nx = Math.Max(0, at Mod blocksX - 1) To Math.Min(blocksX - 1, at Mod blocksX + 1)
                        If moving(ny * blocksX + nx) = 1 Then
                            moving(ny * blocksX + nx) = 2
                            open.Push(ny * blocksX + nx)
                        End If
                    Next
                Next
            Loop
            For i = 0 To moving.Length - 1
                moving(i) = CByte(If(moving(i) = 2, 1, 0))
            Next
            Return GrowBlocks(moving, blocksX, blocksY, parameters.Grow)
        End Function

        ''' <summary>Ist der Kanalwert an <paramref name="o"/> abgeschnitten und auch
        ''' <see cref="ClippedInset"/> Punkte daneben in jeder der acht Richtungen? Der Punkt liegt so weit
        ''' vom Bildrand weg.</summary>
        Private Shared Function IsClippedAround(values As Single(), o As Integer, width As Integer) As Boolean
            Const across As Integer = ClippedInset * 3
            Dim down = across * width
            Return values(o) >= SaturationLevel AndAlso
                   values(o - across) >= SaturationLevel AndAlso values(o + across) >= SaturationLevel AndAlso
                   values(o - down) >= SaturationLevel AndAlso values(o + down) >= SaturationLevel AndAlso
                   values(o - down - across) >= SaturationLevel AndAlso values(o - down + across) >= SaturationLevel AndAlso
                   values(o + down - across) >= SaturationLevel AndAlso values(o + down + across) >= SaturationLevel
        End Function

        ''' <summary>So weit reicht der Umkreis, aus dem <see cref="FillContradicted"/> die Farbe nimmt (Felder).</summary>
        Private Const ContradictionRing As Integer = 4
        ''' <summary>Ab dieser Helligkeit (hellster Kanal der Bezugsaufnahme) gehoert ein Punkt zur hellen Flaeche.</summary>
        Private Const ContradictionBright As Single = 0.5F

        ''' <summary>Setzt die Bezugsaufnahme ein, wo alle anderen ihrem Weiss widersprechen
        ''' (<paramref name="contradiction"/> ueber 0, anteilig). Ihre abgeschnittenen Kanaele sind dort nur
        ''' Untergrenzen. Meist ist in farbigem Licht nur einer davon betroffen; ergaenzt wird er aus den
        ''' uebrigen mit den Verhaeltnissen der Kanaele, die das Ergebnis im Umkreis derselben hellen Flaeche
        ''' hat (wo eine dunklere Aufnahme sie zeigt oder die Bezugsaufnahme hell, aber nicht abgeschnitten ist). Ohne einen solchen Umkreis gilt
        ''' <see cref="RebuildClipped"/>.</summary>
        Private Shared Sub FillContradicted(pixels As Single(), refPixels As Single(), refSaturated As Byte(), contradiction As Single(),
                                            neutral As Single(), width As Integer, height As Integer, parallel As ParallelOptions)
            Dim blocksX = (width + GhostBlock - 1) \ GhostBlock
            Dim blocksY = (height + GhostBlock - 1) \ GhostBlock
            Dim affected(blocksX * blocksY - 1) As Byte
            System.Threading.Tasks.Parallel.For(0, blocksY, parallel,
                Sub(by)
                    For y = by * GhostBlock To Math.Min(height, (by + 1) * GhostBlock) - 1
                        For x = 0 To width - 1
                            If contradiction(y * width + x) > 0.0F AndAlso refSaturated(y * width + x) <> 0 Then affected(by * blocksX + x \ GhostBlock) = 1
                        Next
                    Next
                End Sub)
            Dim seen(affected.Length - 1) As Byte
            For start = 0 To affected.Length - 1
                If affected(start) = 0 OrElse seen(start) <> 0 Then Continue For
                parallel.CancellationToken.ThrowIfCancellationRequested()
                ' Zusammenhaengende Felder und ihr Umkreis.
                Dim region As New List(Of Integer) From {start}
                seen(start) = 1
                Dim ring As New HashSet(Of Integer)()
                Dim head = 0
                Do While head < region.Count
                    Dim bx = region(head) Mod blocksX, by = region(head) \ blocksX
                    head += 1
                    For ny = Math.Max(0, by - ContradictionRing) To Math.Min(blocksY - 1, by + ContradictionRing)
                        For nx = Math.Max(0, bx - ContradictionRing) To Math.Min(blocksX - 1, bx + ContradictionRing)
                            Dim at = ny * blocksX + nx
                            ring.Add(at)
                            If Math.Abs(ny - by) <= 1 AndAlso Math.Abs(nx - bx) <= 1 AndAlso affected(at) <> 0 AndAlso seen(at) = 0 Then
                                seen(at) = 1
                                region.Add(at)
                            End If
                        Next
                    Next
                Loop
                Dim red As New List(Of Single)(), blue As New List(Of Single)()
                For Each at In ring.OrderBy(Function(i) i)
                    For y = (at \ blocksX) * GhostBlock To Math.Min(height, (at \ blocksX + 1) * GhostBlock) - 1 Step 2
                        For x = (at Mod blocksX) * GhostBlock To Math.Min(width, (at Mod blocksX + 1) * GhostBlock) - 1 Step 2
                            Dim p = y * width + x
                            If Not (pixels(p * 3 + 1) > 0.0F) Then Continue For
                            If refSaturated(p) <> 0 Then
                                ' 0: hier traegt eine Aufnahme, die zum Weiss passt.
                                If contradiction(p) <> 0.0F Then Continue For
                            ElseIf Math.Max(refPixels(p * 3), Math.Max(refPixels(p * 3 + 1), refPixels(p * 3 + 2))) < ContradictionBright Then
                                Continue For
                            End If
                            red.Add(pixels(p * 3) / pixels(p * 3 + 1))
                            blue.Add(pixels(p * 3 + 2) / pixels(p * 3 + 1))
                        Next
                    Next
                Next
                Dim ratios As Single() = Nothing
                If red.Count >= 64 Then
                    red.Sort() : blue.Sort()
                    ratios = {red(red.Count \ 2), 1.0F, blue(blue.Count \ 2)}
                    If Not (ratios(0) > 0.0F AndAlso ratios(2) > 0.0F) Then ratios = Nothing
                End If
                For Each at In region
                    For y = (at \ blocksX) * GhostBlock To Math.Min(height, (at \ blocksX + 1) * GhostBlock) - 1
                        For x = (at Mod blocksX) * GhostBlock To Math.Min(width, (at Mod blocksX + 1) * GhostBlock) - 1
                            Dim p = y * width + x
                            Dim share = contradiction(p)
                            If Not (share > 0.0F) OrElse refSaturated(p) = 0 Then Continue For
                            Dim o = p * 3
                            Dim r = refPixels(o), g = refPixels(o + 1), b = refPixels(o + 2)
                            If ratios Is Nothing Then
                                RebuildClipped(r, g, b, neutral)
                            Else
                                CompleteClipped(r, g, b, ratios)
                            End If
                            pixels(o) += share * (Math.Max(0.0F, r) - pixels(o))
                            pixels(o + 1) += share * (Math.Max(0.0F, g) - pixels(o + 1))
                            pixels(o + 2) += share * (Math.Max(0.0F, b) - pixels(o + 2))
                        Next
                    Next
                Next
            Next
        End Sub

        ''' <summary>Hebt abgeschnittene Kanaele auf den Wert, den die uebrigen mit den Verhaeltnissen
        ''' <paramref name="ratios"/> zu Gruen verlangen, hoechstens auf <see cref="RebuildLimit"/> und nie unter ihren
        ''' eigenen Wert; sind alle abgeschnitten, gilt die hoechste der drei Untergrenzen.</summary>
        Friend Shared Sub CompleteClipped(ByRef r As Single, ByRef g As Single, ByRef b As Single, ratios As Single())
            Dim tr = ClipDegree(r), tg = ClipDegree(g), tb = ClipDegree(b)
            Const smallest As Single = 0.001F
            Dim highest = Math.Max(r / ratios(0), Math.Max(g, b / ratios(2)))
            Dim level = ((1.0F - tr) * r / ratios(0) + (1.0F - tg) * g + (1.0F - tb) * b / ratios(2) + smallest * highest) /
                        (3.0F - tr - tg - tb + smallest)
            r += tr * Math.Max(0.0F, Math.Min(level * ratios(0), RebuildLimit) - r)
            g += tg * Math.Max(0.0F, Math.Min(level, RebuildLimit) - g)
            b += tb * Math.Max(0.0F, Math.Min(level * ratios(2), RebuildLimit) - b)
        End Sub

        ''' <summary>Das Feld fuer <see cref="Accumulate"/>, wenn die erste Aufnahme dem Weiss widerspricht: 0,
        ''' wo schon eine Aufnahme echt beigetragen hat, sonst -1 (noch keine).</summary>
        Private Shared Function StartContradiction(valid As Byte(), parallel As ParallelOptions) As Single()
            Dim result(valid.Length - 1) As Single
            System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, valid.Length), parallel,
                Sub(range)
                    For i = range.Item1 To range.Item2 - 1
                        If valid(i) = 0 Then result(i) = -1.0F
                    Next
                End Sub)
            Return result
        End Function

    End Class

End Namespace
