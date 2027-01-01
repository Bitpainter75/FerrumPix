Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Numerics
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Was der Fokusstapel an einer Aufnahme gefunden hat.</summary>
    Public NotInheritable Class FocusStackFrameReport
        Public Property Path As String = ""
        ''' <summary>Modell der Ausrichtung gegen die Nachbaraufnahme (zur Bezugsaufnahme hin).</summary>
        Public Property Model As AlignmentModel
        ''' <summary>Abbildung Bezug auf Aufnahme in Punkten (3 x 3), verkettet ueber die Nachbarn; genau
        ''' keine Bewegung, wenn die Kette keine Ecke um <see cref="ImageAlignmentService.IdentityTolerance"/>
        ''' bewegt (dann wird die Aufnahme nicht umgerechnet).</summary>
        Public Property Transform As Double() = ImageAlignmentService.IdentityTransform()
        ''' <summary>Massstab der Abbildung gegen die Bezugsaufnahme (Fokusatmen), 1 ohne.</summary>
        Public Property Scale As Double = 1.0
        ''' <summary>Ist die Ausrichtung gegen den Nachbarn gescheitert? Dann gilt dessen Abbildung.</summary>
        Public Property AlignmentFailed As Boolean
        ''' <summary>Helligkeit gegen die Bezugsaufnahme (Faktor), 1 ohne Messung.</summary>
        Public Property Brightness As Double = 1.0
        ''' <summary>Anteil der Flaeche, den die Maske fuer Bewegung dieser Aufnahme nimmt (0 ohne Maske).</summary>
        Public Property GhostFraction As Double
        ''' <summary>Die Nachbarin, gegen die ausgerichtet wurde (zur Bezugsaufnahme hin).</summary>
        Public Property PreviousPath As String = ""
        ''' <summary>Die Abbildung gegen diese Nachbarin allein, ungerundet
        ''' (<see cref="AlignmentResult.UnroundedTransform"/>), Nothing, wenn die Ausrichtung scheiterte.</summary>
        Public Property PairTransform As Double()
        ''' <summary>Kam die Ausrichtung gegen die Nachbarin aus einem frueheren Lauf?</summary>
        Public Property AlignmentReused As Boolean
        ''' <summary>Gefunden an entrauschten Aufnahmen? Sonst sucht ein Lauf mit Entrauschen neu
        ''' (<see cref="MergeKnownAlignments"/>).</summary>
        Public Property FoundDenoised As Boolean
        ''' <summary>Kam die Abbildung ueber die Startschaetzung aus den Merkmalen zustande?</summary>
        Public Property ByFeatures As Boolean
        ''' <summary>Die von Hand nachgestellte Verschiebung, die dieser Lauf nach der verketteten
        ''' Abbildung angewandt hat (Fahrplan Punkt 8). Sie gilt nur fuer diese Aufnahme; die Kette und
        ''' <see cref="Transform"/> bleiben die gefundenen.</summary>
        Public Property AlignmentOffset As MergeAlignmentOffset

        ''' <summary>Wie die Aufnahme im Ergebnis liegt: die verkettete Abbildung samt Verschiebung von
        ''' Hand.</summary>
        Public Function PlacedTransform() As Double()
            Return AlignmentOffset.Apply(Transform)
        End Function

        ''' <summary>Oertliche Nachausrichtung nach <see cref="Transform"/> (Parallaxe aus der Hand),
        ''' Nothing ohne.</summary>
        Public Property Field As AlignmentField

        ''' <summary>Das Feld samt Verschiebung von Hand, passend zu <see cref="PlacedTransform"/>.</summary>
        Public Function PlacedField() As AlignmentField
            Return Field?.Shifted(AlignmentOffset)
        End Function
    End Class

    ''' <summary>Eine gemerkte Ausrichtung zweier Nachbarn der Kette: die Abbildung Nachbarin auf
    ''' Aufnahme (Nothing, wenn sie scheiterte) und ihr Modell. Sie haengt nur an den beiden Aufnahmen,
    ''' deshalb gilt sie in jedem Lauf, in dem dieselben zwei Nachbarn sind.</summary>
    Public NotInheritable Class FocusStackPair
        ''' <summary>Die Aufnahme des Paars, nicht die Nachbarin.</summary>
        Public Property Path As String = ""
        ''' <summary>Gefunden an entrauschten Aufnahmen? Sonst sucht ein Lauf mit Entrauschen neu
        ''' (<see cref="MergeKnownAlignments"/>).</summary>
        Public Property FoundDenoised As Boolean
        Public Property Transform As Double()
        Public Property Model As AlignmentModel
        ''' <summary>Die oertliche Nachausrichtung der Aufnahme gegen die Bezugsaufnahme (Nothing: keine) und die
        ''' verkettete Lage, fuer die sie gemessen ist. Sie haengt an der ganzen Kette: liegt die Aufnahme in
        ''' einem Lauf anders (eine ausgeschlossene Nachbarin), wird neu gemessen. Ohne Lage unbekannt.</summary>
        Public Property Field As AlignmentField
        Public Property FieldTransform As Double()
    End Class

    ''' <summary>Das Ergebnis von <see cref="FocusStackService.Stack"/>.</summary>
    Public NotInheritable Class FocusStackResult
        Public Property Image As LinearDngImage
        Public Property Frames As New List(Of FocusStackFrameReport)()
        ''' <summary>Anteil der Flaeche der Bezugsaufnahme, den jede Aufnahme deckt.</summary>
        Public Property CommonAreaFraction As Double = 1.0
        ''' <summary>Das groesste Rechteck, das jede Aufnahme deckt (MergeCommonCrop), in Punkten des
        ''' Ergebnisses; Nothing, wenn keine Stelle alle Aufnahmen hat.</summary>
        Public Property CommonRect As SkiaSharp.SKRectI?
        Public Property FailedAlignments As Integer
        ''' <summary>Anteil der Flaeche, an dem mindestens eine Aufnahme als bewegt herausfiel.</summary>
        Public Property GhostFraction As Double
        ''' <summary>Herkunftskarte in Vorschaugroesse (welche Aufnahme auf der feinsten Stufe das hoechste
        ''' Gewicht hat), Nummern in der Reihenfolge der Eingabe; Nothing bei zu vielen Aufnahmen.</summary>
        Public Property OriginMap As MergeOriginMap
        ''' <summary>Hat die Grafikkarte gemischt (<see cref="FocusStackGpu"/>) oder der Prozessor?</summary>
        Public Property ComputedOnCard As Boolean
        ''' <summary>Dasselbe mit dem Grund, wenn es trotz eingeschalteter Karte der Prozessor war.</summary>
        Public Property Device As FocusStackDevice
        ''' <summary>Was die Nachstufen getan haben (FocusStackFinish).</summary>
        Public Property Finish As New FocusStackFinishReport()
    End Class

    ''' <summary>Wer einen Fokusstapel gemischt hat, und warum nicht die Karte.</summary>
    Public Enum FocusStackDevice
        Unspecified
        Card
        ''' <summary>Karte ausgeschaltet, macOS oder zu kleine Aufnahmen: dazu gibt es nichts zu sagen.</summary>
        ProcessorByDesign
        ''' <summary>Geister entfernen, Masken je Aufnahme oder eine Aufnahme je Flaeche.</summary>
        ProcessorOptions
        ''' <summary>Der Speicher der Karte reicht nicht fuer das Entrauschen beim Lesen und das Mischen zugleich.</summary>
        ProcessorDenoising
        ''' <summary>Grafik im Prozessor, oder Vulkan nennt keinen freien Speicher.</summary>
        ProcessorNoCardMemory
        ProcessorCardFull
        ''' <summary>Nicht bereit, Selbsttest nicht bestanden, mitten im Lauf ausgefallen, zu grosse Aufnahmen.</summary>
        ProcessorCardUnusable
    End Enum

    ''' <summary>Was die Nachstufen des Fokusstapels getan haben: Anteil der Punkte ausserhalb der Spanne
    ''' der Aufnahmen vor und nach dem Schutz vor Halos, Anteil der ganz gemittelten Punkte.</summary>
    Public NotInheritable Class FocusStackFinishReport
        Public Property HaloBefore As Double
        Public Property HaloAfter As Double
        Public Property SmoothedFraction As Double
    End Class

    ''' <summary>Wie ein Fokusstapel ueber Dateien ausging.</summary>
    Public NotInheritable Class FocusStackOutcome
        Public Property Success As Boolean
        Public Property Cancelled As Boolean
        ''' <summary>Gescheitert, weil der Arbeitsspeicher nicht reichte (keine unlesbare Datei).</summary>
        Public Property NotEnoughMemory As Boolean
        ''' <summary>Gescheitert an dieser Aufnahme (nicht lesbar oder andere Masse), sonst Nothing.</summary>
        Public Property FrameProblem As MergeFrameProblem
        ''' <summary>Gescheitert an der Vorpruefung: ihr Ergebnis, sonst Nothing.</summary>
        Public Property FailedCheck As HdrMergeCheck
        Public Property TargetPath As String = ""
        Public Property Result As FocusStackResult
        ''' <summary>Das Startrezept des Ergebnisses (<see cref="FocusStackService.StartRecipeFrom"/>).</summary>
        Public Property StartRecipe As ImageAdjustments
        ''' <summary>Breite und Hoehe des Ergebnisses, eigene Werte wie bei HDR.</summary>
        Public Property ResultWidth As Integer
        Public Property ResultHeight As Integer
        ''' <summary>Aus fertigen Bildern gestapelt: das Ergebnis ist ein TIFF, kein DNG.</summary>
        Public Property IsImageSeries As Boolean
        ''' <summary>Fruehere Ergebnisse als Pinselquelle, die nicht passten (MergeResultLayers).</summary>
        Public Property SkippedResultLayers As New List(Of String)()
        ''' <summary>Fruehere Ergebnisse als Pinselquelle, deren Datei fehlte oder nicht lesbar war (ein Fehler).</summary>
        Public Property UnreadableResultLayers As New List(Of String)()
        ''' <summary>Die Bezugsaufnahme, wenn sich ihre Bearbeitung nicht lesen liess: das Ergebnis beginnt dann
        ''' ohne sie. Sonst leer.</summary>
        Public Property UnreadableReference As String = ""
    End Class

    ''' <summary>
    ''' Fokusstapel (Plan ZUSAMMENFUEGEN.md, Stufe 4): Aufnahmen mit verschiedener Schaerfeebene zu einem
    ''' Bild, das ueberall die schaerfste Stelle traegt, als lineare DNG in Kamera-RGB.
    '''
    ''' EIN DURCHGANG: jede Aufnahme wird einmal gelesen (durch DecodeGate), ausgerichtet, gewichtet und in
    ''' die Summen einer Laplace-Pyramide gemischt, dann freigegeben. Gehalten werden die Bezugsaufnahme,
    ''' die Summen (Baender und Gewichte) und die Ausrichtungspyramide der vorigen Aufnahme; der Bedarf
    ''' haengt nicht an der Zahl der Aufnahmen (<see cref="BytesPerPixel"/>).
    '''
    ''' AUSRICHTUNG als Kette: ab der Bezugsaufnahme erst nach hinten, dann nach vorn, jede Aufnahme gegen
    ''' ihre Nachbarin zur Bezugsaufnahme hin (die Unschaerfe zweier Nachbarn unterscheidet sich am
    ''' wenigsten), mit einer groben Suche fuer groessere Versaetze und dem Modell Aehnlichkeit
    ''' (Verschiebung, Drehung, Massstab gegen das Fokusatmen); eine Homographie nur, wo eine Kippung der
    ''' Kamera belegt ist (<see cref="ImageAlignmentService.AlignNeighbors"/>). Die Abbildungen werden verkettet, und zwar
    ''' ungerundet: ein Massstab, der je Schritt unter der Schwelle fuer "keine Bewegung" liegt, summiert
    ''' sich ueber eine lange Reihe auf viele Punkte. Erst die fertige Lage gegen die Bezugsaufnahme
    ''' entscheidet, ob umgerechnet wird. Umgerechnet wird mit Lanczos-3.
    '''
    ''' OERTLICH NACHAUSGERICHTET wird danach, was keine Abbildung der ganzen Flaeche trifft: wandert die
    ''' Kamera zwischen den Aufnahmen, verschiebt sich Nahes gegen Fernes. Das Feld der Verschiebungen
    ''' (<see cref="AlignmentFieldEstimator"/>) gilt nur, wo es belegt ist, und geht in dieselbe eine
    ''' Umrechnung ein.
    '''
    ''' GEWICHTE: das Schaerfemass E ist die Energie des Laplace-Filters auf dem vorgeglaetteten Gruen
    ''' (Quadrat, geglaettet ueber rund 5 Punkte). Der Rauschboden B kommt aus der Bezugsaufnahme
    ''' (<see cref="EstimateNoiseFloor"/>) und wird abgezogen; bezogen wird auf das weite Mass W der Bezugsaufnahme
    ''' (unten), damit die Potenz auch bei sehr starker Energie nicht an die Grenze von Single stoesst:
    ''' w = ((max(0, E - B) + B/4) / (max(0, W_Bezug - B_W) + B/4))^8. In schwacher Textur
    ''' sind die Gewichte damit gleich, und das Rauschen mittelt sich, statt dass die rauschigste Aufnahme
    ''' gewinnt. Dazu kommt ein weites Schaerfemass (dasselbe ueber rund 65 Punkte geglaettet, Potenz 2):
    ''' neben einer scharfen Kante vor strukturloser Flaeche haelt es die Aufnahme fest, in der die Kante
    ''' scharf ist, statt dort die Aufnahmen zu mitteln, in denen sie weit verschwimmt (dunkler Saum).
    '''
    ''' MISCHEN nach Burt und Adelson ueber eine Laplace-Pyramide (ImagePyramid) im Bereich der Wurzel
    ''' (Wert hoch 1/2,2), nicht linear: dort sind Saeume an harten Kanten schwaecher. Die Gewichte gehen als
    ''' Gauss-Pyramide ein, so blenden grobe Baender weich und feine hart.
    '''
    ''' BEWEGUNG (Schalter "Geister entfernen", Vorgabe aus wie bei HDR): eine Differenz wie bei HDR sieht
    ''' hier vor allem die wandernde Schaerfe. Verglichen wird deshalb auf einer groben Gauss-Stufe (rund
    ''' 1/150 der laengeren Seite): Unschaerfe ist ein Tiefpass und laesst die groben Anteile fast
    ''' unveraendert, eine Bewegung verschiebt sie. Und verglichen wird jede Aufnahme mit der vorigen der
    ''' Kette, nicht mit der Bezugsaufnahme: Nachbarn unterscheiden sich in der Schaerfe am wenigsten. Was
    ''' sich einmal bewegt hat, bleibt fuer den Rest der Kette markiert (um ein Feld erweitert). In der
    ''' Maske hat die Aufnahme auf jeder Stufe der Pyramide das Gewicht null; dort mischen also nur die
    ''' Bezugsaufnahme und die Aufnahmen, die bis dahin denselben Stand zeigen, und von denen die
    ''' schaerfste. Das gibt kein Doppelbild und ist schaerfer als die Bezugsaufnahme allein. Weiche
    ''' Uebergaenge: die Maske wirkt je Stufe, ausserhalb stimmen die groben Stufen aller Aufnahmen ueberein.
    ''' Kleine bewegte Dinge (unter rund zwei Feldern) sieht die grobe Stufe nicht.
    '''
    ''' DER RAND wie bei HDR: das Ergebnis behaelt die Flaeche der Bezugsaufnahme; wo eine Aufnahme durch
    ''' das Fokusatmen nicht hinreicht, tragen die uebrigen.
    '''
    ''' BITGLEICH ueber Laeufe und Fadenzahl: jeder Punkt in einem Faden, Summen ueber Zeilen in Zeilenfolge.
    ''' </summary>
    Public NotInheritable Class FocusStackService

        Private Sub New()
        End Sub

        ''' <summary>Der Zusatz am Dateinamen, in jeder Sprache gleich.</summary>
        Public Const FileSuffix As String = "-stack"

        ''' <summary>Der Schluessel eines gemerkten Paars: Nachbarin und Aufnahme.</summary>
        Public Shared Function PairKey(previousPath As String, path As String) As String
            Return If(previousPath, "") & ChrW(10) & If(path, "")
        End Function

        ''' <summary>Bedarf je Punkt fuer die Vorpruefung (Byte); gemessen als Spitze des Prozesses mit
        ''' Nachstufen (FocusStackFinish) und Geister entfernen 155 bis 171 bei 24 bis 40 MP (Bayer, X-Trans,
        ''' TIFF, JPEG) und 185 bei 40 Aufnahmen mit 24 MP. Mit der Zahl der Aufnahmen wachsen nur die
        ''' kleinen Vorschaubilder der Arbeitsflaeche. Ohne vorausgelesene und vorbereitete Aufnahme: die gibt es
        ''' nur, wenn darueber hinaus Platz ist (<see cref="MergeFrameReadAhead"/>,
        ''' <see cref="FocusStackLookAhead"/>).</summary>
        Public Const BytesPerPixel As Long = 200
        ''' <summary>Exponent des Wurzelbereichs, in dem gemischt wird.</summary>
        Friend Const FusionGamma As Double = 2.2

        ''' <summary>Die Gauss-Stufe der Gewichte, an der "eine Aufnahme je Stelle" die schaerfste
        ''' Aufnahme abliest: geglaettet ueber rund 2^3 = 8 Punkte, damit nicht jedes Rauschkorn die
        ''' Herkunft wechselt.</summary>
        Friend Const SmoothLevel As Integer = 3

        ''' <summary>Ab so vielen Punkten je Aufnahme gibt <see cref="ReleaseUnused"/> Speicher ans System
        ''' zurueck; die kleinen Vorschaulaeufe der Arbeitsflaeche liegen weit darunter.</summary>
        Private Const ReleasePixels As Long = 4000000

        ''' <summary>Sammelt ein UND gibt die freien Bereiche ans System zurueck. Ein gewoehnliches GC.Collect
        ''' behaelt sie: gemessen standen beim Lesen der naechsten Aufnahme rund 90 Byte je Punkt als frei,
        ''' aber weiter belegt neben dem Speicher von LibRaw. Das haelt alle Faeden an, auch die Oberflaeche.
        ''' Kleine Bilder sammeln deshalb nur am Ende einer Aufnahme ein (<paramref name="endOfFrame"/>) und
        ''' geben nichts zurueck.</summary>
        Private Shared Sub ReleaseUnused(pixelCount As Long, endOfFrame As Boolean)
            Using MergeRunTrace.Section("Speicher einsammeln")
                If pixelCount >= ReleasePixels Then
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking:=True, compacting:=True)
                ElseIf endOfFrame Then
                    GC.Collect()
                End If
            End Using
        End Sub

        ''' <summary>Uebernimmt fuer jeden Punkt die Werte dieser Aufnahme, wenn ihr geglaettetes Gewicht
        ''' (die Gauss-Stufe <paramref name="smoothed"/>, am naechsten Punkt abgelesen) hoeher ist als das
        ''' bisher beste. Bei Gleichstand bleibt die fruehere (zuerst die Bezugsaufnahme).</summary>
        Private Shared Sub KeepBest(fusion As Single(), smoothed As PyramidLevel, width As Integer, height As Integer,
                                    bestScore As Single(), bestFusion As Single(), parallel As ParallelOptions)
            Dim lw = smoothed.Width, lh = smoothed.Height
            Dim values = smoothed.Values
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim ly = Math.Min(lh - 1, CInt(CLng(y) * lh \ height))
                    For x = 0 To width - 1
                        Dim lx = Math.Min(lw - 1, CInt(CLng(x) * lw \ width))
                        Dim score = values(ly * lw + lx)
                        Dim p = y * width + x
                        If score > bestScore(p) Then
                            bestScore(p) = score
                            bestFusion(p * 3) = fusion(p * 3)
                            bestFusion(p * 3 + 1) = fusion(p * 3 + 1)
                            bestFusion(p * 3 + 2) = fusion(p * 3 + 2)
                        End If
                    Next
                End Sub)
        End Sub
        ''' <summary>Die kleinste Stufe der Pyramide hat mindestens so viele Punkte an der kuerzeren Seite.</summary>
        Private Const SmallestLevel As Integer = 16
        ''' <summary>Suchweite der groben Suche in Punkten der groebsten Ausrichtungsstufe.</summary>
        Private Const CoarseSearch As Integer = 6
        ''' <summary>Potenz des Schaerfemasses: hoch genug, dass die schaerfste Aufnahme eine Stelle fast
        ''' allein traegt (bei doppelter Energie 256-fach), auch wenn viele unscharfe daneben liegen.</summary>
        Friend Const WeightExponent As Double = 8.0
        ''' <summary>Welcher Teil des Rauschbodens als Sockel bleibt, nachdem das Rauschen abgezogen ist.</summary>
        Friend Const FloorShare As Double = 0.25
        ''' <summary>Halbe Breite des weiten Schaerfemasses (zweimal ein Kasten, rund 65 Punkte Reichweite).</summary>
        Friend Const WideRadius As Integer = 16
        ''' <summary>Potenz des weiten Schaerfemasses.</summary>
        Friend Const WideExponent As Double = 2.0
        ''' <summary>Schwelle der Maske fuer Bewegung: Unterschied der groben linearen Helligkeit zweier
        ''' Nachbaraufnahmen, bezogen auf die hellere (0,2 sind rund eine Viertelblende; mit 0,1 markierte
        ''' die ruhige Reihe mit Bernstein 29 Prozent, mit 0,2 noch 10) ...</summary>
        Private Const GhostThreshold As Single = 0.2F
        ''' <summary>... plus ein fester Sockel fuer die Tiefen (linear, Weiss 1).</summary>
        Private Const GhostFloor As Single = 0.002F
        ''' <summary>So viele Felder braucht die Messung des Lichts (<see cref="MeasureBrightness"/>).</summary>
        Private Const MinimumBrightnessFields As Integer = 20
        ''' <summary>Mittleres Gruen (linear, Weiss 1), ab dem ein Feld fuer das Licht zaehlt.</summary>
        Friend Const BrightnessFloor As Double = 0.002
        ''' <summary>Bis zu dieser Streuung der Kacheln (Anteil) gilt der gemessene Faktor ganz (gemessen: bis
        ''' 0,04 bei echtem Lichtunterschied) ...</summary>
        Private Const BrightnessSpreadTrusted As Double = 0.1
        ''' <summary>... ab dieser gar nicht (0,23 bei einer Reihe, deren Aufnahmen verschiedene Ausschnitte
        ''' und bewegte Blaetter zeigen).</summary>
        Private Const BrightnessSpreadRejected As Double = 0.2
        ''' <summary>Grenze des Gewichts als natuerlicher Logarithmus nach oben und unten (1e32 und 1e-32),
        ''' damit Summen und Gauss-Pyramide in Single bleiben.</summary>
        Friend Const MaxLogWeight As Double = 73.68

        ''' <summary>Stapelt die Aufnahmen in der gegebenen Reihenfolge (die der Schaerfeebenen).
        ''' Nothing, wenn eine Aufnahme sich nicht lesen laesst oder andere Masse hat; ein Abbruch wirft.</summary>
        Public Shared Function Stack(frames As IReadOnlyList(Of HdrMergeFrame), referenceIndex As Integer,
                                     Optional progress As Action(Of HdrMergeStage, Integer, Integer) = Nothing,
                                     Optional cancellation As CancellationToken = Nothing,
                                     Optional removeGhosts As Boolean = False,
                                     Optional knownPairs As IReadOnlyDictionary(Of String, FocusStackPair) = Nothing,
                                     Optional frameAligned As Action(Of FocusStackFrameReport) = Nothing,
                                     Optional shotMasks As IReadOnlyDictionary(Of String, MergeShotMask) = Nothing,
                                     Optional blendMethod As FocusBlendMethod = FocusBlendMethod.Pyramid,
                                     Optional ghostStrength As MergeGhostLevel = MergeGhostLevel.Medium,
                                     Optional finish As FocusStackFinish = Nothing,
                                     Optional alignmentOffsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset) = Nothing,
                                     Optional alignmentRegion As MergeAlignmentRegion = Nothing,
                                     Optional resultGrowing As Action(Of LinearDngImage) = Nothing,
                                     Optional loadDenoises As Boolean = False,
                                     Optional expectedWidth As Integer = 0, Optional expectedHeight As Integer = 0,
                                     Optional readAheadOnProcessor As Boolean = False) As FocusStackResult
            ' Die Karte rechnet nur das einfache Mischen: keine Geister, keine Masken, keine eine Aufnahme je Flaeche.
            Dim hasMasks = shotMasks IsNot Nothing AndAlso shotMasks.Values.Any(Function(m) m IsNot Nothing AndAlso Not m.IsEmpty())
            Dim allowCard = Not removeGhosts AndAlso blendMethod = FocusBlendMethod.Pyramid AndAlso Not hasMasks
            Dim exclusions As New List(Of String)()
            If removeGhosts Then exclusions.Add("Geister entfernen ist an")
            If blendMethod <> FocusBlendMethod.Pyramid Then exclusions.Add("eine Aufnahme je Flaeche")
            If hasMasks Then exclusions.Add("Masken je Aufnahme")
            Dim excluded = String.Join(", ", exclusions)
            Dim card As FocusStackGpu = Nothing
            Dim ahead = DenoisingAhead(loadDenoises)
            Dim expectedPixels = CLng(expectedWidth) * expectedHeight
            ' Entrauscht ein Modell beim Lesen auf derselben Karte, rechnen beide dort nebeneinander.
            Dim modelOnCard = loadDenoises AndAlso GpuAccelerationService.ShouldUse
            Dim keeping As IDisposable = Nothing
            Try
                ' Mischt die Karte sicher nicht, bleiben unbenutzte Modelle freigebbar: das Entrauschen braucht den Platz.
                If modelOnCard AndAlso allowCard AndAlso FocusStackGpu.MayMerge(expectedWidth, expectedHeight, If(frames?.Count, 0)) Then
                    FocusStackGpu.MakeRoomBeforeDenoising(expectedWidth, expectedHeight)
                    keeping = GpuMemoryBudget.KeepSessions()
                End If
                Dim result = StackCore(frames, referenceIndex, progress, cancellation, removeGhosts, knownPairs, frameAligned, shotMasks, blendMethod,
                                 ghostStrength, finish, alignmentOffsets, alignmentRegion, resultGrowing, allowCard, False, ahead, card, excluded, expectedPixels, readAheadOnProcessor)
                ' StackCore kennt nur den vollen Speicher; dass ein Modell mitrechnet, weiss erst dieser Aufruf.
                If modelOnCard AndAlso result IsNot Nothing AndAlso result.Device = FocusStackDevice.ProcessorCardFull Then result.Device = FocusStackDevice.ProcessorDenoising
                Return result
            Catch ex As FocusStackGpu.FailedException
                FocusStackGpu.Block(ex.Message)
                DiagnosticLogService.LogAlways("FocusStack", $"Die Grafikkarte ist beim Stapeln ausgefallen ({ex.Message}); der Lauf beginnt auf dem Prozessor neu.")
            Finally
                ahead?.Dispose()
                card?.Dispose()
                keeping?.Dispose()
            End Try
            cancellation.ThrowIfCancellationRequested()
            ReleaseUnused(ReleasePixels, endOfFrame:=True)
            Dim again As FocusStackResult
            Using aheadAgain = DenoisingAhead(loadDenoises)
                again = StackCore(frames, referenceIndex, progress, cancellation, removeGhosts, knownPairs, frameAligned, shotMasks, blendMethod,
                                  ghostStrength, finish, alignmentOffsets, alignmentRegion, resultGrowing, False, False, aheadAgain, Nothing, "die Karte ist mitten im Lauf ausgefallen", expectedPixels, readAheadOnProcessor)
            End Using
            If again IsNot Nothing Then again.Device = FocusStackDevice.ProcessorCardUnusable
            Return again
        End Function

        ''' <summary>Der Vorauslaeufer fuer einen Lauf, dessen Lesen entrauscht. Haelt der Faden die Schleuse der Decodes
        ''' selbst, kaeme er nie hinein; dann Nothing.</summary>
        Private Shared Function DenoisingAhead(loadDenoises As Boolean) As FocusStackLookAhead
            Return If(loadDenoises AndAlso Not DecodeGate.IsHeldByCurrentThread, New FocusStackLookAhead(denoises:=True), Nothing)
        End Function

        ''' <summary>Ein Lauf auf einem vorgegebenen Weg, fuer die Selbstpruefung der Karte
        ''' (<see cref="FocusStackGpu.CompareOnSample"/>). Ein Fehler der Karte geht an den Aufrufer.</summary>
        Friend Shared Function StackSample(frames As IReadOnlyList(Of HdrMergeFrame), referenceIndex As Integer, onCard As Boolean,
                                           knownPairs As IReadOnlyDictionary(Of String, FocusStackPair), finish As FocusStackFinish,
                                           cancellation As CancellationToken) As FocusStackResult
            Dim card As FocusStackGpu = Nothing
            Dim suspended = MergeRunTrace.Suspend()
            Try
                Return StackCore(frames, referenceIndex, Nothing, cancellation, False, knownPairs, Nothing, Nothing, FocusBlendMethod.Pyramid,
                                 MergeGhostLevel.Medium, finish, Nothing, Nothing, Nothing, onCard, True, Nothing, card)
            Finally
                card?.Dispose()
                suspended?.Dispose()
            End Try
        End Function

        ''' <summary>Der Lauf selbst. Mit <paramref name="allowCard"/> mischt die Grafikkarte, wenn sie sich eignet
        ''' (<see cref="FocusStackGpu.Refusal"/>); sie steht dann in <paramref name="card"/>, und der Aufrufer gibt sie
        ''' frei. Faellt sie aus, wirft der Lauf <see cref="FocusStackGpu.FailedException"/>.
        ''' <paramref name="denoisingAhead"/>: das Lesen einer Aufnahme entrauscht sie mit einem Modell; dann liest auch
        ''' ein Lauf auf dem Prozessor voraus. Der Aufrufer gibt ihn frei, auch wenn der Lauf vorzeitig endet. Mit
        ''' <paramref name="expectedPixels"/>, den Punkten je Aufnahme laut Vorpruefung, beginnt das schon neben der
        ''' Bezugsaufnahme. <paramref name="readAheadOnProcessor"/>: auch ohne Entrauschen liest ein Lauf auf dem Prozessor
        ''' die naechste Aufnahme voraus; nur fuer RAWs, fertige Bilder liest schon <see cref="MergeFrameReadAhead"/>
        ''' voraus.</summary>
        Private Shared Function StackCore(frames As IReadOnlyList(Of HdrMergeFrame), referenceIndex As Integer,
                                          progress As Action(Of HdrMergeStage, Integer, Integer), cancellation As CancellationToken,
                                          removeGhosts As Boolean, knownPairs As IReadOnlyDictionary(Of String, FocusStackPair),
                                          frameAligned As Action(Of FocusStackFrameReport), shotMasks As IReadOnlyDictionary(Of String, MergeShotMask),
                                          blendMethod As FocusBlendMethod, ghostStrength As MergeGhostLevel, finish As FocusStackFinish,
                                          alignmentOffsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset),
                                          alignmentRegion As MergeAlignmentRegion, resultGrowing As Action(Of LinearDngImage),
                                          allowCard As Boolean, checkingCard As Boolean, denoisingAhead As FocusStackLookAhead, ByRef card As FocusStackGpu,
                                          Optional cardExcluded As String = "", Optional expectedPixels As Long = 0,
                                          Optional readAheadOnProcessor As Boolean = False) As FocusStackResult
            If frames Is Nothing OrElse frames.Count < 2 OrElse referenceIndex < 0 OrElse referenceIndex >= frames.Count Then Return Nothing
            Dim parallel As New ParallelOptions With {.CancellationToken = cancellation}
            Dim workingSetAtStart = Environment.WorkingSet
            Dim count = frames.Count
            Dim reports = Enumerable.Range(0, count).Select(Function(i) New FocusStackFrameReport With {.Path = If(frames(i).Path, "")}).ToList()

            Dim loadDenoises = denoisingAhead IsNot Nothing
            ' Nach einem Speichermangel liest der Lauf bis zum Ende selbst, auch wenn die Karte mischt.
            Dim oneByOne = False
            ' Ab der Bezugsaufnahme nach hinten, dann nach vorn; je Richtung startet die Kette neu.
            Dim order As New List(Of Integer)()
            For i = referenceIndex + 1 To count - 1
                order.Add(i)
            Next
            For i = referenceIndex - 1 To 0 Step -1
                order.Add(i)
            Next

            progress?.Invoke(HdrMergeStage.Reading, 1, count)
            MergeRunTrace.SetFrame(frames(referenceIndex).Path)
            Dim reference As LinearDngImage = Nothing
            Dim readByRun = Not loadDenoises OrElse expectedPixels <= 0 OrElse
                            Not MergeFrameReadAhead.HasRoom(expectedPixels * (BytesPerPixel + FocusStackLookAhead.ExtraDenoiseBytesPerPixel), workingSetAtStart)
            If Not readByRun Then
                ' Die erste nach der Bezugsaufnahme beginnt, sobald das Modell an dieser rechnet. Ihre Masse prueft der
                ' Lauf, wenn er sie holt: hier sind die der Bezugsaufnahme noch nicht bekannt.
                Dim whole As LinearDngImage = Nothing
                denoisingAhead.Start(referenceIndex,
                                     Function()
                                         cancellation.ThrowIfCancellationRequested()
                                         Using MergeRunTrace.Section("Aufnahme voraus lesen", If(frames(referenceIndex).Path, ""))
                                             whole = frames(referenceIndex).Load?.Invoke()
                                         End Using
                                         Return New FocusStackLookAhead.PreparedFrame With {.Pixels = whole?.Pixels}
                                     End Function)
                Dim first = frames(order(0))
                denoisingAhead.Start(order(0),
                                     Function()
                                         cancellation.ThrowIfCancellationRequested()
                                         Return PrepareFrame(first, 0, 0, False, parallel)
                                     End Function)
                Try
                    Using MergeRunTrace.Section("Warten auf die vorausgelesene Aufnahme")
                        denoisingAhead.Take(referenceIndex)
                    End Using
                    reference = whole
                Catch ex As Exception When PanoramaMemory.IsShortageOrNoBitmap(ex)
                    ' Fuer zwei zugleich reichte der Speicher nicht: der ganze Lauf nacheinander.
                    DiagnosticLogService.LogException("FocusStackLookAhead", ex)
                    denoisingAhead.Dispose()
                    denoisingAhead = Nothing
                    oneByOne = True
                    readByRun = True
                    ReleaseUnused(ReleasePixels, endOfFrame:=True)
                End Try
                whole = Nothing
            End If
            If readByRun Then
                Using MergeRunTrace.Section("Aufnahme lesen (Lauf wartet)")
                    reference = frames(referenceIndex).Load?.Invoke()
                End Using
            End If
            If reference Is Nothing OrElse reference.Pixels Is Nothing Then Return Nothing
            Dim width = reference.Width, height = reference.Height
            Dim pixelCount = CLng(width) * height
            If reference.Pixels.LongLength <> pixelCount * 3 Then Return Nothing
            Dim refPixels = reference.Pixels
            Dim preparing = MergeRunTrace.Section("Bezugsaufnahme vorbereiten")
            Dim refSaturated = HdrMergeService.SaturationMask(refPixels, width, height, parallel)
            Dim refAlignment = ImageAlignmentService.BuildImage(refPixels, width, height, parallel:=parallel)
            Dim levels = ImagePyramid.LevelCount(width, height, SmallestLevel)
            Dim refWorking = AlignmentFieldEstimator.Prepare(refPixels, width, height, parallel)

            ' Rauschboden des Schaerfemasses aus der Bezugsaufnahme.
            Dim refFusion = ToFusion(refPixels, 1.0, parallel)
            Dim refLaplace = LaplaceSquared(refFusion, width, height, parallel)
            Dim noiseFloor = Math.Max(EstimateNoiseFloor(refLaplace), 0.000000000001)
            Dim useSmooth = finish IsNot Nothing AndAlso finish.UsesSmoothing AndAlso blendMethod = FocusBlendMethod.Pyramid
            Dim noiseCurve = If(useSmooth, FocusStackFinish.NoiseCurve(refFusion, refLaplace, refSaturated, width, height, noiseFloor, parallel), Nothing)
            Dim refEnergy = SmoothEnergy(refLaplace, width, height, parallel)
            refLaplace = Nothing
            Dim refWide = WideEnergy(refEnergy, width, height, parallel)
            Dim wideFloor = Math.Max(LowerQuartile(refWide), 0.000000000001)
            refEnergy = Nothing
            preparing?.Dispose()

            ' Grafikkarte oder Prozessor: hier entschieden, weil erst jetzt die Masse bekannt sind.
            Dim gpu As FocusStackGpu = Nothing
            Dim device = If(OperatingSystem.IsMacOS() OrElse Not GpuImageService.Enabled OrElse pixelCount < If(FocusStackGpu.MinimumPixelsForChecks, FocusStackGpu.MinimumPixels), FocusStackDevice.ProcessorByDesign,
                            FocusStackDevice.ProcessorOptions)
            If allowCard Then
                Dim choosing = MergeRunTrace.Section("Karte pruefen und Flaechen anlegen")
                Dim claim As IDisposable = Nothing
                Dim refusal = FocusStackGpu.Refusal(width, height, count, checkingCard, cancellation, device, claim)
                If refusal Is Nothing Then
                    Try
                        gpu = New FocusStackGpu(width, height, levels, refPixels, refWide, noiseFloor, wideFloor,
                                                If(MergeOriginMap.Create(width, height, count)?.CellSize, 64), cancellation)
                    Finally
                        claim.Dispose()
                    End Try
                    card = gpu
                    refWide = Nothing
                End If
                choosing?.Dispose()
                If Not checkingCard AndAlso pixelCount >= FocusStackGpu.MinimumPixels Then
                    DiagnosticLogService.LogAlways("FocusStack", If(gpu IsNot Nothing, $"Mischen auf der Grafikkarte ({GpuImageService.Renderer}), {FocusStackGpu.NeededMiB(width, height)} MiB",
                                                                    $"Mischen auf dem Prozessor: {refusal}"))
                    MergeRunTrace.Note("Mischen", If(gpu IsNot Nothing, $"Grafikkarte ({GpuImageService.Renderer})", $"Prozessor, weil: {refusal}"))
                End If
            ElseIf Not checkingCard AndAlso pixelCount >= FocusStackGpu.MinimumPixels Then
                ' Ohne diese Zeile stand im Protokoll nur "Prozessor", aber nicht, welche Einstellung es war.
                Dim reason = cardExcluded & If(GpuImageService.Enabled, "", If(cardExcluded.Length > 0, ", ", "") & "die Grafikkarte ist ausgeschaltet")
                DiagnosticLogService.LogAlways("FocusStack", $"Mischen auf dem Prozessor: {reason}")
                MergeRunTrace.Note("Mischen", $"Prozessor, weil: {reason}")
            End If
            MergeRunTrace.Note("Groesse", $"{count} Aufnahmen, {width}x{height}")

            ' Summen je Stufe: gewichtete Baender (drei Kanaele) und Gewichte.
            Dim bandSums As List(Of PyramidLevel) = Nothing
            Dim weightSums As List(Of PyramidLevel) = Nothing
            Dim common(CInt(pixelCount) - 1) As Byte
            Array.Fill(common, CByte(1))

            ' Nachstufen (FocusStackFinish): Spanne der Helligkeit je Punkt gegen Halos, Schaerfe und
            ' ungewichtete feinste Stufe fuer das Glaetten strukturloser Flaechen. Nur bei der Pyramide.
            Dim useRange = finish IsNot Nothing AndAlso finish.UsesRange AndAlso blendMethod = FocusBlendMethod.Pyramid
            Dim rangeMin As Single() = Nothing, rangeMax As Single() = Nothing
            If useRange AndAlso gpu Is Nothing Then
                rangeMin = New Single(CInt(pixelCount) - 1) {}
                rangeMax = New Single(CInt(pixelCount) - 1) {}
                Array.Fill(rangeMin, Single.MaxValue)
                Array.Fill(rangeMax, Single.MinValue)
            End If
            Dim energySum As Single() = Nothing, energyMax As Single() = Nothing, contributors As Single() = Nothing, plainSum As Single() = Nothing
            If useSmooth AndAlso gpu Is Nothing Then
                energySum = New Single(CInt(pixelCount) - 1) {}
                energyMax = New Single(CInt(pixelCount) - 1) {}
                contributors = New Single(CInt(pixelCount) - 1) {}
                plainSum = New Single(CInt(pixelCount * 3) - 1) {}
            End If

            ' Maske fuer Bewegung (nur mit removeGhosts): verglichen wird auf der Gauss-Stufe ghostLevel
            ' (rund 1/150 der laengeren Seite, mindestens Felder von 16 Punkten), je Aufnahme gegen die
            ' vorige der Kette.
            Dim ghostLevel = Math.Max(1, Math.Min(levels - 1, Math.Max(4, CInt(Math.Round(Math.Log(Math.Max(width, height) / 150.0, 2))))))
            Dim refCoarse As PyramidLevel = If(removeGhosts, GreenCoarse(refFusion, Nothing, width, height, ghostLevel, parallel), Nothing)
            Dim anyGhost As Byte() = If(removeGhosts, New Byte(refCoarse.Values.Length - 1) {}, Nothing)

            ' Die Herkunftskarte liest nur mit (MergeOriginMap): die Gewichte der feinsten Stufe der
            ' gerade eingemischten Aufnahme, nach der Maske fuer Bewegung. currentFrame nennt sie.
            Dim originMap = MergeOriginMap.Create(width, height, count)
            ' Fuer das Verfahren "eine Aufnahme je Stelle": das bisher hoechste geglaettete Gewicht je
            ' Punkt und die Punkte der Aufnahme, die es hatte (in der Kodierung der Mischung).
            Dim bestScore As Single() = Nothing
            Dim bestFusion As Single() = Nothing
            If blendMethod = FocusBlendMethod.OneShotPerArea Then
                bestScore = New Single(CInt(pixelCount) - 1) {}
                Array.Fill(bestScore, -1.0F)
                bestFusion = New Single(CInt(pixelCount * 3) - 1) {}
            End If
            Dim currentFrame = referenceIndex
            Dim addFrame As Action(Of Single(), Byte(), Byte()) =
                Sub(fusion, covered, ghost)
                    ' Wo die Aufnahme nicht hinreicht, die Bezugsaufnahme einsetzen (Gewicht dort 0): eine
                    ' schwarze Flaeche gaebe in den Baendern eine harte Kante, und die groben Stufen der
                    ' Gewichte reichen ueber den Rand hinaus; das ergab helle und dunkle Saeume am Rand.
                    If covered IsNot Nothing Then FillUncovered(fusion, refPixels, covered, width, height, parallel)
                    ' Erst danach messen: sonst gilt die schwarze Kante am Ende der Aufnahme als sehr scharf und
                    ' verdraengt dort die wirklich scharfen Aufnahmen (Streifen am Bildrand).
                    Dim energy = FocusEnergyInside(fusion, covered, width, height, parallel)
                    If useRange Then FocusStackFinish.ObserveRange(fusion, covered, width, height, rangeMin, rangeMax, parallel)
                    Dim wide = WideEnergyInside(energy, covered, width, height, parallel)
                    Dim weight = PyramidLevel.Create(width, height, 1)
                    Dim w = weight.Values
                    Dim floorValue = noiseFloor
                    Dim wideFloorValue = wideFloor
                    Dim refWideValues = refWide
                    System.Threading.Tasks.Parallel.For(0, height, parallel,
                        Sub(y)
                            For x = 0 To width - 1
                                Dim p = y * width + x
                                If covered IsNot Nothing AndAlso covered(p) = 0 Then Continue For
                                ' Energie ueber dem Rauschen (im Flachen fast null, dort gleiche Gewichte), bezogen
                                ' auf das weite Mass der Bezugsaufnahme ueber dem Rauschen: so bleiben die Gewichte
                                ' auch bei sehr starker Energie unterscheidbar (ein fester Bezug liefe an der Grenze
                                ' von Single an, dann mischten alle Aufnahmen gleich). Der Bezug ist glatt, im
                                ' Flachen gilt der Rauschboden; das Rauschen einer Aufnahme kommt so nicht hinein.
                                Dim refExcess = Math.Max(0.0, refWideValues(p) - wideFloorValue)
                                Dim ratio = (Math.Max(0.0, energy(p) - floorValue) + FloorShare * floorValue) / (refExcess + FloorShare * floorValue)
                                Dim wideRatio = (Math.Max(0.0, wide(p) - wideFloorValue) + FloorShare * wideFloorValue) / (refExcess + FloorShare * wideFloorValue)
                                Dim logWeight = WeightExponent * Math.Log(ratio) + WideExponent * Math.Log(wideRatio)
                                w(p) = CSng(Math.Exp(Math.Max(-MaxLogWeight, Math.Min(MaxLogWeight, logWeight))))
                            Next
                        End Sub)
                    If Not useSmooth Then energy = Nothing
                    wide = Nothing
                    ' Gewichte je Stufe normiert: sonst unterliefe ein sehr kleines Gewicht die Genauigkeit.
                    Dim weights = ImagePyramid.Gaussian(weight, levels, parallel)
                    ' Bewegte Felder auf JEDER Stufe heraus: sonst truegen die groben Stufen die Aufnahme
                    ' ueber die Maske hinein (ein weicher Schatten des bewegten Gegenstands). Ausserhalb der
                    ' Maske stimmen alle Aufnahmen auf der groben Stufe ueberein, also gibt der harte Rand
                    ' je Stufe keine Stufe im Bild.
                    If ghost IsNot Nothing Then
                        For l = 0 To levels - 1
                            ApplyGhostMask(weights(l), ghost, refCoarse.Width, refCoarse.Height, parallel)
                        Next
                    End If
                    ' Maske je Aufnahme (Stufe V4): auf jeder Stufe, bei Detail nur auf den feinen.
                    Dim shotMask As MergeShotMask = Nothing
                    If shotMasks IsNot Nothing AndAlso shotMasks.TryGetValue(If(frames(currentFrame).Path, ""), shotMask) AndAlso
                       shotMask IsNot Nothing AndAlso Not shotMask.IsEmpty() Then
                        ' Aufhellen und Abdunkeln: nur, wo diese Aufnahme heller bzw. dunkler ist als die
                        ' Bezugsaufnahme (beide in der Kodierung der Mischung, also vergleichbar).
                        Dim compares = shotMask.Effect = MergeMaskEffect.Lighten OrElse shotMask.Effect = MergeMaskEffect.Darken
                        shotMask = MergeShotMask.ForFrame(shotMask, fusion, If(compares, ToFusion(refPixels, 1.0, parallel), Nothing), width, height, 1.0)
                        For l = 0 To levels - 1
                            ' Eine Aufnahme je Flaeche waehlt nach einer groben Stufe: dort wirkt Detail wie Bevorzugen.
                            If shotMask.Effect = MergeMaskEffect.Detail AndAlso blendMethod <> FocusBlendMethod.OneShotPerArea AndAlso l >= MergeShotMask.DetailLevels Then Continue For
                            shotMask.ApplyToLevel(weights(l).Values, weights(l).Width, weights(l).Height, MaxLogWeight, parallel)
                        Next
                    End If
                    originMap?.Observe(currentFrame, weights(0).Values, cumulative:=False)
                    If blendMethod = FocusBlendMethod.OneShotPerArea Then
                        ' Eine Aufnahme je Stelle: die mit dem hoechsten geglaetteten Gewicht (Gauss-Stufe
                        ' SmoothLevel, an der Stelle abgelesen) gibt ihre Punkte; kein Mischen.
                        KeepBest(fusion, weights(Math.Min(SmoothLevel, levels - 1)), width, height, bestScore, bestFusion, parallel)
                        Return
                    End If
                    ' An Ort und Stelle: fusion ist danach die feinste Stufe und wird nicht mehr gebraucht.
                    Dim bands = ImagePyramid.LaplacianInPlace(New PyramidLevel With {.Width = width, .Height = height, .Channels = 3, .Values = fusion}, levels, parallel)
                    If useSmooth Then
                        FocusStackFinish.ObserveFlat(energy, bands(0).Values, weights(0).Values, covered, width, height,
                                                     energySum, energyMax, contributors, plainSum, parallel)
                        energy = Nothing
                    End If
                    If bandSums Is Nothing Then
                        bandSums = bands.Select(Function(b) PyramidLevel.Create(b.Width, b.Height, 3)).ToList()
                        weightSums = weights.Select(Function(b) PyramidLevel.Create(b.Width, b.Height, 1)).ToList()
                    End If
                    ImagePyramid.AccumulateWeighted(bandSums, weightSums, bands, weights, parallel)
                End Sub

            progress?.Invoke(HdrMergeStage.Merging, 1, count)
            If gpu Is Nothing Then
                Using MergeRunTrace.Section("Mischen auf dem Prozessor")
                    addFrame(refFusion, Nothing, Nothing)
                End Using
            Else
                Using MergeRunTrace.Section("Mischen auf der Karte")
                    gpu.Place(refPixels, Nothing, Nothing)
                    ' Erst mischen, dann eintragen: ohne Herkunftskarte wertet ?. auch die Argumente nicht aus.
                    Dim referenceCells = gpu.Merge(1.0)
                    originMap?.ObserveCells(referenceIndex, referenceCells)
                End Using
            End If
            ' Verbraucht (LaplacianInPlace). Wo der Wurzelbereich der Bezugsaufnahme spaeter noch gebraucht
            ' wird, entsteht er je Punkt neu aus refPixels (FusionValue).
            refFusion = Nothing
            Using MergeRunTrace.Section("Fortschrittsbild der Oberflaeche")
                frameAligned?.Invoke(reports(referenceIndex))
            End Using
            ReleaseUnused(pixelCount, endOfFrame:=True)

            ' Gemerkte Paare (Plan Stufe V3): je Aufnahme die Nachbarin, gegen die sie ausgerichtet wird,
            ' und welche Nachbarin danach ein Ausrichtungsbild braucht (dann muss es gebaut werden, auch
            ' wenn ihr eigenes Paar bekannt ist). Die Kette wird dafuer vorab nachgespielt, mit derselben
            ' Luecke nach einer gescheiterten Aufnahme wie unten; fuer ein unbekanntes Paar wird ein
            ' Gelingen angenommen. Liegt das daneben, laedt die Ausrichtung die Nachbarin einmal neu.
            Dim pathOf = Function(i As Integer) If(frames(i).Path, "")
            Dim needsImage As New HashSet(Of Integer)()
            Dim plannedBase = referenceIndex
            Dim plannedGap = False
            For position = 0 To order.Count - 1
                Dim current = order(position)
                If position = 0 OrElse Math.Sign(order(position - 1) - referenceIndex) <> Math.Sign(current - referenceIndex) Then
                    plannedBase = referenceIndex
                    plannedGap = False
                End If
                Dim knownPair As FocusStackPair = Nothing
                If knownPairs IsNot Nothing AndAlso knownPairs.TryGetValue(PairKey(pathOf(plannedBase), pathOf(current)), knownPair) AndAlso knownPair IsNot Nothing Then
                    If knownPair.Transform Is Nothing AndAlso Not plannedGap Then
                        plannedGap = True
                        Continue For
                    End If
                Else
                    needsImage.Add(plannedBase)
                End If
                plannedBase = current
                plannedGap = False
            Next
            Dim stepNumber = 1
            Dim alignedSoFar As New List(Of (Index As Integer, Transform As Double())) From {(referenceIndex, ImageAlignmentService.IdentityTransform())}
            Dim previousAlignment = refAlignment
            Dim previousTransform = ImageAlignmentService.IdentityTransform()
            Dim previousIndex = referenceIndex
            Dim chainPrevious = referenceIndex
            ' Ist die vorige Aufnahme gescheitert, bleibt die letzte gelungene die Nachbarin (eine Luecke).
            Dim chainGap = False
            Dim previousCoarse = refCoarse
            ' Die vorige Aufnahme der Kette, gelegt und verkleinert, als Gegenprobe des Verschiebungsfelds.
            Dim previousWorking As AlignmentFieldEstimator.WorkingImage = Nothing
            Dim ghostMask As Byte() = Nothing
            ' Mit der Karte laufen drei Dinge zugleich: die naechste Aufnahme wird vorbereitet
            ' (FocusStackLookAhead), diese hier bekommt ihr Feld, und die vorige wird auf der Karte gemischt.
            ' Die Karte bekommt immer nur eine Aufnahme zur selben Zeit, in der Folge der Kette.
            Dim merging As Task(Of LinearDngImage) = Nothing
            Dim mergingReport As FocusStackFrameReport = Nothing
            Dim finishMerging =
                Sub()
                    If merging Is Nothing Then Return
                    Dim current = merging
                    merging = Nothing
                    Dim growing As LinearDngImage
                    Using MergeRunTrace.Section("Warten auf das Mischen der vorigen")
                        growing = current.GetAwaiter().GetResult()
                    End Using
                    Using MergeRunTrace.Section("Fortschrittsbild der Oberflaeche")
                        frameAligned?.Invoke(mergingReport)
                        If growing IsNot Nothing Then resultGrowing.Invoke(growing)
                    End Using
                End Sub
            ' Mischt der Prozessor, wird die naechste RAW nur gelesen, waehrend diese hier ausgerichtet und gemischt wird;
            ' entrauscht das Lesen, sind es die naechsten beiden.
            Dim onlyRead = gpu Is Nothing
            Dim ahead = If(denoisingAhead, If(oneByOne OrElse (onlyRead AndAlso Not readAheadOnProcessor) OrElse DecodeGate.IsHeldByCurrentThread, Nothing, New FocusStackLookAhead(denoises:=False)))
            Dim mostPending = If(onlyRead AndAlso Not loadDenoises, 1, FocusStackLookAhead.MaximumPending)
            Dim aheadBytes = pixelCount * (BytesPerPixel + If(onlyRead, 0L, FocusStackLookAhead.ExtraBytesPerPixel) +
                                           If(loadDenoises, FocusStackLookAhead.ExtraDenoiseBytesPerPixel, 0L))
            ' Eine RAW entwickelt voll, auch wenn der Lauf (die Vorschau) danach nur ihre kleine Fassung mischt.
            If onlyRead AndAlso Not loadDenoises Then aheadBytes += Math.Max(pixelCount, expectedPixels) * MergeFrameReadAhead.ExtraRawBytesPerPixel
            ' Zwei Paare zugleich nur, wo die Nachbarin feststeht, solange kein Paar scheitert: ohne gemerkte Paare (sie
            ' sparen Bilder ein, die hier gebraucht wuerden) und ohne Bereich (er liegt in der Nachbarin dort, wohin ihre
            ' Abbildung ihn bringt).
            Dim secondBytes = pixelCount * If(loadDenoises, FocusStackLookAhead.SecondDenoiseBytesPerPixel, FocusStackLookAhead.SecondFrameBytesPerPixel)
            Dim overlapPairs = Not onlyRead AndAlso alignmentRegion.IsWhole AndAlso (knownPairs Is Nothing OrElse knownPairs.Count = 0)
            MergeRunTrace.Note("Vorauslesen", If(ahead Is Nothing, "nein, der Lauf liest selbst", If(onlyRead, If(loadDenoises, "zwei Aufnahmen versetzt lesen und entrauschen, Ausrichten im Lauf", "die naechste Aufnahme lesen, Ausrichten im Lauf"),
                                                 If(loadDenoises, "zwei Aufnahmen versetzt lesen und entrauschen, samt Ausrichten", "die naechste Aufnahme samt Ausrichten"))) & If(overlapPairs, ", zwei Paare zugleich", ", ein Paar zur Zeit"))
            Dim prepareSecond =
                Sub(position As Integer)
                    ' Beim Entrauschen lohnt die zweite auch ohne ihr Paar: das Modell ist sonst nicht ausgelastet.
                    If Not (overlapPairs OrElse loadDenoises) OrElse ahead Is Nothing OrElse ahead.PendingCount <> 1 OrElse position >= order.Count - 2 OrElse
                       Not MergeFrameReadAhead.HasRoom(aheadBytes + secondBytes, workingSetAtStart) Then Return
                    Dim first = order(position + 1), second = order(position + 2)
                    Dim turns = Math.Sign(second - referenceIndex) <> Math.Sign(first - referenceIndex)
                    ahead.Start(second, Function()
                                            cancellation.ThrowIfCancellationRequested()
                                            Return PrepareFrame(frames(second), width, height, overlapPairs, parallel)
                                        End Function,
                                Sub(before, frame)
                                    If Not overlapPairs Then Return
                                    Dim neighbor = If(turns, refAlignment, before?.Alignment)
                                    If neighbor Is Nothing Then Return
                                    frame.Pair = AlignPair(neighbor, ImageAlignmentService.IdentityTransform(), frame.Alignment, alignmentRegion, parallel)
                                    frame.NeighborIndex = If(turns, referenceIndex, first)
                                End Sub)
                End Sub
            Dim readFollowing =
                Sub(position As Integer)
                    ' Geholt wird in dieser Folge, also liegen die begonnenen unmittelbar hinter position.
                    While ahead IsNot Nothing AndAlso ahead.PendingCount < mostPending
                        Dim following = position + 1 + ahead.PendingCount
                        If following >= order.Count OrElse
                           Not MergeFrameReadAhead.HasRoom(aheadBytes + If(ahead.PendingCount > 0, secondBytes, 0L), workingSetAtStart) Then Return
                        Dim source = frames(order(following))
                        ahead.Start(order(following),
                                    Function()
                                        cancellation.ThrowIfCancellationRequested()
                                        Return PrepareFrame(source, width, height, False, parallel)
                                    End Function)
                    End While
                End Sub
            Try
                ' Laeuft die erste schon neben der Bezugsaufnahme, folgt ihr gleich die zweite.
                If ahead IsNot Nothing AndAlso ahead.PendingCount > 0 Then
                    If onlyRead Then readFollowing(-1) Else prepareSecond(-1)
                End If
                For position = 0 To order.Count - 1
                    Dim index = order(position)
                    stepNumber += 1
                    cancellation.ThrowIfCancellationRequested()
                    MergeRunTrace.SetFrame(frames(index).Path)
                    ' Richtungswechsel: die Kette beginnt wieder bei der Bezugsaufnahme.
                    If Math.Sign(index - referenceIndex) <> Math.Sign(previousIndex - referenceIndex) Then
                        previousAlignment = refAlignment
                        previousTransform = ImageAlignmentService.IdentityTransform()
                        previousCoarse = refCoarse
                        previousWorking = Nothing
                        chainPrevious = referenceIndex
                        chainGap = False
                        ghostMask = Nothing
                    End If
                    progress?.Invoke(HdrMergeStage.Reading, stepNumber, count)
                    Dim prepared As FocusStackLookAhead.PreparedFrame = Nothing
                    Try
                        Using MergeRunTrace.Section("Warten auf die vorausgelesene Aufnahme")
                            prepared = ahead?.Take(index)
                        End Using
                    Catch ex As Exception When (loadDenoises OrElse onlyRead) AndAlso PanoramaMemory.IsShortageOrNoBitmap(ex)
                        ' Neben dem Mischen reichte der Speicher doch nicht: ab hier nacheinander.
                        DiagnosticLogService.LogException("FocusStackLookAhead", ex)
                        ahead.Dispose()
                        ahead = Nothing
                        ReleaseUnused(pixelCount, endOfFrame:=True)
                    End Try
                    If prepared Is Nothing Then
                        MergeRunTrace.Count("nicht vorausgelesen")
                        prepared = PrepareFrame(frames(index), width, height, False, parallel)
                    End If
                    If prepared.Pixels Is Nothing OrElse prepared.Width <> width OrElse prepared.Height <> height Then Return Nothing
                    ' Die uebernaechste wartet nur auf die naechste, nicht auf das Paar dieser Aufnahme.
                    prepareSecond(position)
                    ' Fehlt das Ausrichtungsbild der Nachbarin, laedt die Ausrichtung sie unten vielleicht neu; dann erst danach.
                    If onlyRead AndAlso previousAlignment IsNot Nothing Then readFollowing(position)
                    Dim pixels = prepared.Pixels
                    Dim report = reports(index)

                    progress?.Invoke(HdrMergeStage.Aligning, stepNumber, count)
                    Dim frameAlignment As AlignmentImage = Nothing
                    Dim transform = previousTransform
                    Dim pair As FocusStackPair = Nothing
                    report.PreviousPath = pathOf(chainPrevious)
                    If knownPairs IsNot Nothing AndAlso knownPairs.TryGetValue(PairKey(pathOf(chainPrevious), pathOf(index)), pair) AndAlso pair IsNot Nothing Then
                        ' Dieses Paar ist aus einem frueheren Lauf bekannt: dieselbe Abbildung, kein Suchen.
                        ' Verkettet wird wie sonst, also stimmt das Ergebnis mit einem frischen Lauf ueberein.
                        report.AlignmentReused = True
                        report.FoundDenoised = pair.FoundDenoised
                        report.Model = pair.Model
                        report.PairTransform = pair.Transform
                        If pair.Transform IsNot Nothing Then
                            transform = ImageAlignmentService.Compose(previousTransform, pair.Transform)
                        Else
                            report.AlignmentFailed = True
                        End If
                        If needsImage.Contains(index) Then frameAlignment = If(prepared.Alignment, AlignmentImageOf(pixels, width, height, parallel))
                    Else
                        frameAlignment = If(prepared.Alignment, AlignmentImageOf(pixels, width, height, parallel))
                        If previousAlignment Is Nothing Then
                            ' Die Nachbarin kam aus einem gemerkten Paar ohne Ausrichtungsbild (die Kette lief
                            ' anders als vorab nachgespielt): einmal neu laden.
                            Dim source = frames(chainPrevious)
                            Dim again = If(ahead Is Nothing, source.Load?.Invoke(), ahead.ReadBeside(Function() source.Load?.Invoke(), cancellation))
                            If again IsNot Nothing AndAlso again.Pixels IsNot Nothing AndAlso again.Width = width AndAlso again.Height = height Then
                                previousAlignment = ImageAlignmentService.BuildImage(again.Pixels, width, height, parallel:=parallel)
                            End If
                            again = Nothing
                        End If
                        ' Ein Paar gegen eine andere als die Nachbarin zaehlt nicht: die davor ist gescheitert.
                        Dim aligned = If(prepared.Pair IsNot Nothing AndAlso prepared.NeighborIndex = chainPrevious, prepared.Pair,
                                         AlignPair(previousAlignment, previousTransform, frameAlignment, alignmentRegion, parallel))
                        If aligned.Converged Then
                            report.Model = aligned.Model
                            report.PairTransform = aligned.UnroundedTransform
                            report.ByFeatures = aligned.ByFeatures
                            transform = ImageAlignmentService.Compose(previousTransform, aligned.UnroundedTransform)
                        Else
                            report.AlignmentFailed = True
                        End If
                    End If
                    If report.AlignmentFailed Then
                        ' Gescheitert: die Lage aus der Kurve der schon ausgerichteten Aufnahmen statt der der
                        ' Nachbarin (das Fokusatmen aendert den Massstab stetig). Gemessen an einer erzwungen
                        ' gescheiterten Aufnahme der gerechneten Reihe: Lagefehler 3,1 auf 0,15 bis 0,34 Punkte.
                        Dim curve = CurveTransform(alignedSoFar, index)
                        If curve IsNot Nothing Then transform = curve
                    End If
                    If transform(8) <> 1.0 Then
                        ' Verkettete Homographien: auf den letzten Eintrag 1 gebracht, damit die Eintraege
                        ' verschiedener Aufnahmen vergleichbar sind (Kurve oben, Rezept).
                        Dim divisor = transform(8)
                        transform = transform.Select(Function(v) v / divisor).ToArray()
                    End If
                    ' Die Kette rechnet mit der ungerundeten Lage weiter; nur diese Aufnahme bleibt ohne Umrechnen,
                    ' wenn sie am Ende auf der Bezugsaufnahme liegt.
                    report.Transform = If(ImageAlignmentService.CornerTravel(transform, width, height) < ImageAlignmentService.IdentityTolerance,
                                          ImageAlignmentService.IdentityTransform(), transform)
                    If Not report.AlignmentFailed Then alignedSoFar.Add((index, transform))
                    report.Scale = CenterScale(report.Transform, width, height)
                    previousIndex = index
                    If report.AlignmentFailed AndAlso Not chainGap Then
                        ' Gescheitert: die naechste Aufnahme richtet sich gegen die letzte gelungene aus statt
                        ' gegen diese, sonst erbt der Rest der Kette ihren Fehler (gemessen: eine um 160
                        ' Punkte verschobene Aufnahme liess auch die folgende scheitern, Lagefehler 6 statt
                        ' 0,1 Punkte bis zum Ende der Kette). Hoechstens eine Luecke; scheitert auch die
                        ' naechste, wird sie wie bisher zur Nachbarin.
                        chainGap = True
                    Else
                        previousAlignment = frameAlignment
                        previousTransform = transform
                        chainPrevious = index
                        chainGap = False
                    End If

                    ' Jetzt steht fest, gegen welche Nachbarin die naechste Aufnahme ausgerichtet wird. Ist sie schon im
                    ' Voraus begonnen, folgt nur noch die uebernaechste.
                    If onlyRead Then
                        readFollowing(position)
                    ElseIf ahead IsNot Nothing Then
                        If ahead.PendingCount = 0 AndAlso position < order.Count - 1 AndAlso MergeFrameReadAhead.HasRoom(aheadBytes, workingSetAtStart) Then
                            Dim following = order(position + 1)
                            Dim turns = Math.Sign(following - referenceIndex) <> Math.Sign(index - referenceIndex)
                            Dim neighbor = If(turns, refAlignment, previousAlignment)
                            Dim neighborIndex = If(turns, referenceIndex, chainPrevious)
                            Dim neighborTransform = If(turns, ImageAlignmentService.IdentityTransform(), previousTransform)
                            Dim knownNext As FocusStackPair = Nothing
                            Dim isKnown = knownPairs IsNot Nothing AndAlso
                                          knownPairs.TryGetValue(PairKey(pathOf(neighborIndex), pathOf(following)), knownNext) AndAlso knownNext IsNot Nothing
                            Dim withImage = Not isKnown OrElse needsImage.Contains(following)
                            ahead.Start(following, Function()
                                                       cancellation.ThrowIfCancellationRequested()
                                                       Return PrepareFrame(frames(following), width, height, withImage, parallel)
                                                   End Function,
                                        Sub(before, frame)
                                            If isKnown OrElse neighbor Is Nothing Then Return
                                            frame.Pair = AlignPair(neighbor, neighborTransform, frame.Alignment, alignmentRegion, parallel)
                                            frame.NeighborIndex = neighborIndex
                                        End Sub)
                        End If
                        prepareSecond(position)
                    End If

                    Dim covered As Byte() = Nothing
                    ' Von Hand nachgestellt (Fahrplan Punkt 8): nur die Lage dieser Aufnahme, die Kette
                    ' rechnet mit der gefundenen Abbildung weiter.
                    report.AlignmentOffset = MergeAlignmentOffset.Lookup(alignmentOffsets, pathOf(index))
                    Dim placed = report.PlacedTransform()
                    Dim fieldSection = MergeRunTrace.Section("Verschiebungsfeld")
                    Dim working = AlignmentFieldEstimator.Prepare(pixels, width, height, parallel)
                    prepared = Nothing
                    ' Der Rest nach der globalen Lage (Parallaxe): ein Feld je Aufnahme, immer unmittelbar gegen
                    ' die Bezugsaufnahme, so summiert sich nichts. Ein gemerktes gilt nur fuer dieselbe Lage.
                    If pair IsNot Nothing AndAlso SamePlacement(pair.FieldTransform, report.Transform, width, height) Then
                        report.Field = pair.Field
                    Else
                        report.Field = AlignmentFieldEstimator.Estimate(refWorking, working, report.Transform, previousWorking, parallel, gpu)
                    End If
                    previousWorking = AlignmentFieldEstimator.PlaceFrame(working, report.Transform, report.Field, parallel)
                    fieldSection?.Dispose()
                    If gpu IsNot Nothing Then
                        finishMerging()
                        ' Einsammeln ohne Verdichten: die naechste Aufnahme bekommt dieselben Bereiche wieder. Zurueck an das
                        ' System gehen sie nach der letzten.
                        Using MergeRunTrace.Section("Speicher einsammeln")
                            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking:=True, compacting:=False)
                        End Using
                        cancellation.ThrowIfCancellationRequested()
                        progress?.Invoke(HdrMergeStage.Merging, stepNumber, count)
                        mergingReport = report
                        merging = StartMerging(gpu, index, pixels, placed, report, refPixels, refSaturated, originMap, resultGrowing IsNot Nothing,
                                               reference.AsShotNeutral, width, height, parallel)
                        pixels = Nothing
                        working = Nothing
                        Continue For
                    End If
                    Dim placing = MergeRunTrace.Section("Umrechnen und Helligkeit")
                    If Not IsIdentity(placed) OrElse report.Field IsNot Nothing Then
                        pixels = ImageAlignmentService.Warp(pixels, width, height, placed, covered, parallel, report.PlacedField())
                        For i = 0 To covered.Length - 1
                            If covered(i) = 0 Then common(i) = 0
                        Next
                    End If
                    ' Helligkeit gegen die Bezugsaufnahme (Flackern des Lichts), ueber die gedeckten Punkte.
                    Dim saturated = SaturatedOrUncovered(pixels, covered, width, height, parallel)
                    report.Brightness = MeasureBrightness(refPixels, refSaturated, pixels, saturated, width, height, parallel)
                    saturated = Nothing
                    placing?.Dispose()
                    Using MergeRunTrace.Section("Fortschrittsbild der Oberflaeche")
                        frameAligned?.Invoke(report)
                    End Using

                    cancellation.ThrowIfCancellationRequested()
                    progress?.Invoke(HdrMergeStage.Merging, stepNumber, count)
                    Dim encoding = MergeRunTrace.Section("Wurzelbereich und Geistersuche")
                    Dim fusion = ToFusion(pixels, report.Brightness, parallel)
                    pixels = Nothing
                    If removeGhosts Then
                        Dim coarse = GreenCoarse(fusion, covered, width, height, ghostLevel, parallel)
                        ghostMask = GrowGhostMaskAt(ghostMask, previousCoarse, coarse, GhostThresholdFor(ghostStrength))
                        previousCoarse = coarse
                        Dim marked = 0
                        For i = 0 To ghostMask.Length - 1
                            If ghostMask(i) <> 0 Then
                                marked += 1
                                anyGhost(i) = 1
                            End If
                        Next
                        report.GhostFraction = marked / CDbl(ghostMask.Length)
                    End If
                    encoding?.Dispose()
                    ' Die gelesene Aufnahme und die Felder der Ausrichtung sind verbraucht; ohne Einsammeln stuenden
                    ' sie neben den Pyramiden des Mischens, der Stelle mit dem hoechsten Bedarf.
                    ReleaseUnused(pixelCount, endOfFrame:=False)
                    currentFrame = index
                    Using MergeRunTrace.Section("Mischen auf dem Prozessor")
                        addFrame(fusion, covered, If(removeGhosts AndAlso report.GhostFraction > 0, ghostMask, Nothing))
                    End Using
                    ' Das Ergebnis im Aufbau fuer die Arbeitsflaeche (MergeBuildPreview), nur lesend.
                    If resultGrowing IsNot Nothing Then
                        Dim showing = MergeRunTrace.Section("Bild im Aufbau fuer die Oberflaeche")
                        Dim growing = If(blendMethod = FocusBlendMethod.OneShotPerArea,
                                         MergeBuildPreview.FromEncoded(bestFusion, width, height, FusionGamma, reference.AsShotNeutral),
                                         MergeBuildPreview.FromPyramid(bandSums, weightSums, FusionGamma, False, reference.AsShotNeutral))
                        If growing IsNot Nothing Then resultGrowing.Invoke(growing)
                        showing?.Dispose()
                    End If
                    fusion = Nothing
                    covered = Nothing
                    ReleaseUnused(pixelCount, endOfFrame:=True)
                Next
                finishMerging()
            Finally
                ' Nach Abbruch oder Fehler laeuft nichts weiter: die Karte wird gleich freigegeben.
                ahead?.Dispose()
                If merging IsNot Nothing Then
                    Try
                        merging.Wait()
                    Catch ex As AggregateException
                        If TypeOf ex.GetBaseException() IsNot OperationCanceledException Then DiagnosticLogService.LogException("FocusStack", ex.GetBaseException())
                    End Try
                End If
            End Try
            previousAlignment = Nothing
            refAlignment = Nothing
            refWide = Nothing

            Dim composing = MergeRunTrace.Section("Ergebnis zusammensetzen")
            Dim finishReport As New FocusStackFinishReport()
            ' Zusammensetzen: Baender durch Gewichte, Pyramide falten, zurueck ins Lineare. Bei einer
            ' Aufnahme je Stelle liegt das Ergebnis schon in bestFusion.
            cancellation.ThrowIfCancellationRequested()
            Dim fused As Single()
            If blendMethod = FocusBlendMethod.OneShotPerArea Then
                fused = bestFusion
                bestFusion = Nothing
                bestScore = Nothing
            Else
            If gpu Is Nothing Then
                ImagePyramid.NormalizeWeighted(bandSums, weightSums, parallel)
            Else
                ' Ab hier rechnet wieder der Prozessor; die Karte wird sofort frei.
                Dim state As FocusStackGpu.FinalState
                Using MergeRunTrace.Section("Zuruecklesen von der Karte")
                    state = gpu.ReadFinal(useRange, useSmooth)
                End Using
                gpu.Dispose()
                bandSums = state.Bands
                common = state.Common
                rangeMin = state.RangeMin : rangeMax = state.RangeMax
                energySum = state.EnergySum : energyMax = state.EnergyMax : contributors = state.Contributors : plainSum = state.PlainSum
                ' Die zurueckgelesenen Flaechen (halbe Gleitkomma) sind verbraucht; ohne Einsammeln stuenden sie neben
                ' dem Falten und den Nachstufen.
                ReleaseUnused(pixelCount, endOfFrame:=False)
            End If
            weightSums = Nothing
            Dim smoothedFraction = 0.0
            If useSmooth Then
                smoothedFraction = FocusStackFinish.SmoothFinestLevel(bandSums(0).Values, width, height, finish.SmoothFeatureless,
                                                                      energySum, energyMax, contributors, plainSum, refPixels, noiseCurve, parallel)
                energySum = Nothing : energyMax = Nothing : contributors = Nothing : plainSum = Nothing
            End If
            fused = ImagePyramid.Collapse(bandSums, parallel).Values
            bandSums = Nothing
            finishReport.SmoothedFraction = smoothedFraction
            If useRange Then
                Dim halo = FocusStackFinish.ProjectRange(fused, width, height, finish.HaloRadius, rangeMin, rangeMax, parallel)
                finishReport.HaloBefore = halo.Before
                finishReport.HaloAfter = halo.After
                rangeMin = Nothing : rangeMax = Nothing
            End If
            End If
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For i = y * width * 3 To (y + 1) * width * 3 - 1
                        Dim v = fused(i)
                        fused(i) = If(v > 0.0F, CSng(Math.Pow(v, FusionGamma)), 0.0F)
                    Next
                End Sub)

            Dim commonCount = 0L
            For Each c In common
                commonCount += c
            Next
            Dim image As New LinearDngImage With {
                .Width = width, .Height = height, .Pixels = fused,
                .ColorMatrix = reference.ColorMatrix, .AsShotNeutral = reference.AsShotNeutral,
                .Make = reference.Make, .Model = reference.Model,
                .BaselineExposure = reference.BaselineExposure,
                .CameraBaseOffset = reference.CameraBaseOffset, .SourceLevelEv = reference.SourceLevelEv,
                .CameraName = reference.CameraName,
                .MetadataSourcePath = reference.MetadataSourcePath,
                .Origin = "stack"}
            Dim ghostCount = 0
            If anyGhost IsNot Nothing Then
                For Each g In anyGhost
                    ghostCount += g
                Next
                ' Die Maske fuer Bewegung liegt auf der Gauss-Stufe ghostLevel: ein Feld deckt 2^Stufe
                ' Punkte, die Felder je Zeile stehen in refCoarse.Width.
                originMap?.MarkGhosts(anyGhost, 1 << ghostLevel, refCoarse.Width)
            End If
            Dim result As New FocusStackResult With {
                .GhostFraction = If(anyGhost Is Nothing, 0.0, ghostCount / CDbl(anyGhost.Length)),
                .Image = image, .CommonAreaFraction = commonCount / CDbl(pixelCount),
                .CommonRect = MergeCommonCrop.LargestRectangle(common, width, height),
                .FailedAlignments = reports.Where(Function(r) r.AlignmentFailed).Count(),
                .OriginMap = originMap, .Finish = finishReport, .ComputedOnCard = gpu IsNot Nothing, .Device = device}
            result.Frames.AddRange(reports)
            composing?.Dispose()
            Return result
        End Function

        ''' <summary>Das Ausrichtungsbild einer Aufnahme, mit Messpunkt.</summary>
        Private Shared Function AlignmentImageOf(pixels As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As AlignmentImage
            Using MergeRunTrace.Section("Ausrichtungsbild")
                Return ImageAlignmentService.BuildImage(pixels, width, height, parallel:=parallel)
            End Using
        End Function

        ''' <summary>Liest eine Aufnahme und rechnet, wenn sie im Voraus dran ist (<paramref name="neighborTransform"/>
        ''' gegeben), gleich Ausrichtungsbild und Paar. Ohne <paramref name="neighbor"/> bleibt
        ''' das Paar offen. Mit <paramref name="width"/> 0 sind die Masse noch nicht bekannt; geprueft werden sie dann
        ''' beim Holen.</summary>
        Private Shared Function PrepareFrame(source As HdrMergeFrame, width As Integer, height As Integer, withImage As Boolean,
                                             parallel As ParallelOptions) As FocusStackLookAhead.PreparedFrame
            Dim result As New FocusStackLookAhead.PreparedFrame()
            Dim frame As LinearDngImage
            Using MergeRunTrace.Section(If(MergeRunTrace.IsFrontThread, "Aufnahme lesen (Lauf wartet)", "Aufnahme voraus lesen"), If(source.Path, ""))
                frame = source.Load?.Invoke()
            End Using
            If frame Is Nothing OrElse frame.Pixels Is Nothing OrElse (width > 0 AndAlso (frame.Width <> width OrElse frame.Height <> height)) Then Return result
            result.Pixels = frame.Pixels
            result.Width = frame.Width
            result.Height = frame.Height
            If withImage Then result.Alignment = AlignmentImageOf(result.Pixels, frame.Width, frame.Height, parallel)
            Return result
        End Function

        ''' <summary>Richtet eine Aufnahme gegen ihre Nachbarin aus. Ein Bereich fuer die Ausrichtung liegt in der
        ''' Bezugsaufnahme; in der Nachbarin dort, wohin ihre Abbildung ihn bringt. Ohne Bereich dieselbe
        ''' Nachbarin.</summary>
        Private Shared Function AlignPair(neighbor As AlignmentImage, neighborTransform As Double(), frame As AlignmentImage,
                                          region As MergeAlignmentRegion, parallel As ParallelOptions) As AlignmentResult
            Using MergeRunTrace.Section("Paar ausrichten")
                Return ImageAlignmentService.AlignNeighbors(region.MaskAlignment(neighbor, neighborTransform, parallel), frame, parallel, CoarseSearch)
            End Using
        End Function

        ''' <summary>Legt und mischt eine Aufnahme auf der Karte, auf einem eigenen Faden. Traegt die Helligkeit in
        ''' <paramref name="report"/> ein; das Ergebnis ist das Bild im Aufbau, wenn eines gewuenscht ist.</summary>
        Private Shared Function StartMerging(gpu As FocusStackGpu, index As Integer, pixels As Single(), placed As Double(), report As FocusStackFrameReport,
                                             refPixels As Single(), refSaturated As Byte(), originMap As MergeOriginMap, withPreview As Boolean,
                                             asShotNeutral As Double(), width As Integer, height As Integer, parallel As ParallelOptions) As Task(Of LinearDngImage)
            Return Task.Factory.StartNew(
                Function() As LinearDngImage
                    Dim merging = MergeRunTrace.Section("Mischen auf der Karte", If(report.Path, ""))
                    Try
                        Dim fieldSums = gpu.Place(pixels, placed, report.PlacedField())
                        Dim factor = FactorFromFields(fieldSums.Reference, fieldSums.Frame, width, height)
                        If Not factor.HasValue Then
                            ' Zu wenige Felder: der Vergleich Punkt gegen Punkt braucht die gelegte Aufnahme hier.
                            Dim covered As Byte() = Nothing
                            Dim placedPixels = ImageAlignmentService.Warp(pixels, width, height, placed, covered, parallel, report.PlacedField())
                            factor = FactorByPoints(refPixels, refSaturated, placedPixels, SaturatedOrUncovered(placedPixels, covered, width, height, parallel), width, height)
                        End If
                        pixels = Nothing
                        report.Brightness = factor.Value
                        ' Erst mischen, dann eintragen: ohne Herkunftskarte wertet ?. auch die Argumente nicht aus.
                        Dim cells = gpu.Merge(report.Brightness)
                        originMap?.ObserveCells(index, cells)
                        If Not withPreview Then Return Nothing
                        Dim state = gpu.ReadCoarseLevels(MergePreviewFrames.LongSide)
                        Return MergeBuildPreview.FromPyramid(state.Bands, state.Weights, FusionGamma, False, asShotNeutral)
                    Finally
                        merging?.Dispose()
                    End Try
                End Function, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
        End Function

        ''' <summary>Lage einer Aufnahme aus der Kurve der schon ausgerichteten: je Eintrag der Abbildung
        ''' (die ersten acht) eine Ausgleichskurve ueber den Index der Aufnahme, quadratisch ab vier
        ''' bekannten, linear ab zwei. Nothing bei weniger als zwei.</summary>
        Friend Shared Function CurveTransform(known As IReadOnlyList(Of (Index As Integer, Transform As Double())), index As Integer) As Double()
            If known Is Nothing OrElse known.Count < 2 Then Return Nothing
            Dim degree = If(known.Count >= 4, 2, 1)
            Dim center = known.Average(Function(k) CDbl(k.Index))
            Dim size = degree + 1
            Dim result = ImageAlignmentService.IdentityTransform()
            For e = 0 To 7
                ' Normalgleichungen der kleinsten Quadrate fuer a0 + a1 u + a2 u^2, u = Index - Mitte.
                Dim m(size - 1, size) As Double
                For Each k In known
                    Dim u = k.Index - center
                    Dim powers(size - 1) As Double
                    powers(0) = 1.0
                    For d = 1 To size - 1
                        powers(d) = powers(d - 1) * u
                    Next
                    For r = 0 To size - 1
                        For c = 0 To size - 1
                            m(r, c) += powers(r) * powers(c)
                        Next
                        m(r, size) += powers(r) * k.Transform(e)
                    Next
                Next
                ' Gauss mit Spaltenpivot.
                For col = 0 To size - 1
                    Dim pivot = col
                    For r = col + 1 To size - 1
                        If Math.Abs(m(r, col)) > Math.Abs(m(pivot, col)) Then pivot = r
                    Next
                    If Math.Abs(m(pivot, col)) < 0.000000000001 Then Return Nothing
                    For c = 0 To size
                        Dim t = m(col, c) : m(col, c) = m(pivot, c) : m(pivot, c) = t
                    Next
                    For r = 0 To size - 1
                        If r = col Then Continue For
                        Dim f = m(r, col) / m(col, col)
                        For c = col To size
                            m(r, c) -= f * m(col, c)
                        Next
                    Next
                Next
                Dim x = index - center, value = 0.0, power = 1.0
                For d = 0 To size - 1
                    value += m(d, size) / m(d, d) * power
                    power *= x
                Next
                result(e) = value
            Next
            Return result
        End Function

        ''' <summary>Massstab der Abbildung in der Bildmitte (mit Perspektive ist er nicht ueberall gleich).</summary>
        Private Shared Function CenterScale(t As Double(), width As Integer, height As Integer) As Double
            If t(6) = 0 AndAlso t(7) = 0 Then Return Math.Sqrt(Math.Abs(t(0) * t(4) - t(1) * t(3)))
            Dim x = (width - 1) / 2.0, y = (height - 1) / 2.0
            Dim w = t(6) * x + t(7) * y + t(8)
            Dim mapped = ImageAlignmentService.MapPoint(t, x, y)
            Dim a = (t(0) - mapped.X * t(6)) / w, b = (t(1) - mapped.X * t(7)) / w
            Dim c = (t(3) - mapped.Y * t(6)) / w, d = (t(4) - mapped.Y * t(7)) / w
            Return Math.Sqrt(Math.Abs(a * d - b * c))
        End Function

        ''' <summary>Liegen beide Abbildungen an allen Ecken auf ein Tausendstel Punkt gleich?</summary>
        Private Shared Function SamePlacement(known As Double(), transform As Double(), width As Integer, height As Integer) As Boolean
            If known Is Nothing Then Return False
            For Each corner In {(0.0, 0.0), (width - 1.0, 0.0), (0.0, height - 1.0), (width - 1.0, height - 1.0)}
                Dim a = ImageAlignmentService.MapPoint(known, corner.Item1, corner.Item2)
                Dim b = ImageAlignmentService.MapPoint(transform, corner.Item1, corner.Item2)
                If Not (Math.Abs(a.X - b.X) < 0.001 AndAlso Math.Abs(a.Y - b.Y) < 0.001) Then Return False
            Next
            Return True
        End Function

        Private Shared Function IsIdentity(t As Double()) As Boolean
            Dim id = ImageAlignmentService.IdentityTransform()
            For i = 0 To 8
                If t(i) <> id(i) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Der Faktor, der das Licht einer gelegten Aufnahme auf das der Bezugsaufnahme bringt (Flackern,
        ''' Lichtverlust beim Naeherstellen), 1 ohne brauchbare Messung.
        '''
        ''' SUMMEN UEBER FELDER statt einzelner Punkte: Unschaerfe verteilt das Licht nur um. Punkt gegen Punkt
        ''' verglichen (wie bei HDR) sieht das aus wie anderes Licht, zumal ein Punkt je nach Schaerfe die Grenzen
        ''' des Vergleichs unter- oder ueberschreitet; die Summe ueber die Flaeche bleibt. Es zaehlen Felder von
        ''' rund 1/150 der laengeren Seite (mindestens 16 Punkte), in denen kein Punkt in einer der beiden
        ''' Aufnahmen gesaettigt oder ungedeckt ist.
        '''
        ''' WIE WEIT IHR ZU TRAUEN IST: anderes Licht aendert alle Teile des Bildes gleich, eine Bewegung oder ein
        ''' anderer Ausschnitt jeden Teil anders. Streuen die Summen von 4 x 4 grossen Kacheln um mehr als
        ''' <see cref="BrightnessSpreadTrusted"/>, wird der Faktor zur 1 hin gezogen, ab
        ''' <see cref="BrightnessSpreadRejected"/> ganz.</summary>
        Friend Shared Function MeasureBrightness(refPixels As Single(), refSaturated As Byte(), pixels As Single(), saturated As Byte(),
                                                 width As Integer, height As Integer, parallel As ParallelOptions) As Double
            Dim size = BrightnessFieldSize(width, height)
            Dim columns = width \ size, rows = height \ size
            Dim refSums(Math.Max(0, columns * rows - 1)) As Double
            Dim sums(refSums.Length - 1) As Double
            System.Threading.Tasks.Parallel.For(0, rows, parallel,
                Sub(row)
                    For column = 0 To columns - 1
                        Dim a = 0.0, b = 0.0
                        Dim usable = True
                        For y = row * size To (row + 1) * size - 1
                            For p = y * width + column * size To y * width + (column + 1) * size - 1
                                If refSaturated(p) <> 0 OrElse saturated(p) <> 0 Then
                                    usable = False
                                    Exit For
                                End If
                                a += refPixels(p * 3 + 1)
                                b += pixels(p * 3 + 1)
                            Next
                            If Not usable Then Exit For
                        Next
                        ' Fast schwarze Felder tragen nur Rauschen und den Rest des Schwarzabzugs.
                        Dim darkest = BrightnessFloor * size * size
                        If Not usable OrElse a <= darkest OrElse b <= darkest Then Continue For
                        refSums(row * columns + column) = a
                        sums(row * columns + column) = b
                    Next
                End Sub)
            Return If(FactorFromFields(refSums, sums, width, height), FactorByPoints(refPixels, refSaturated, pixels, saturated, width, height))
        End Function

        ''' <summary>Kante eines Felds von <see cref="MeasureBrightness"/> in Punkten.</summary>
        Friend Shared Function BrightnessFieldSize(width As Integer, height As Integer) As Integer
            Return Math.Max(16, Math.Max(width, height) \ 150)
        End Function

        ''' <summary>Die gesaettigten Punkte (<see cref="HdrMergeService.SaturationMask"/>) und die ungedeckten.</summary>
        Private Shared Function SaturatedOrUncovered(pixels As Single(), covered As Byte(), width As Integer, height As Integer, parallel As ParallelOptions) As Byte()
            Dim saturated = HdrMergeService.SaturationMask(pixels, width, height, parallel)
            If covered IsNot Nothing Then
                For i = 0 To covered.Length - 1
                    If covered(i) = 0 Then saturated(i) = 1
                Next
            End If
            Return saturated
        End Function

        ''' <summary>Der Vergleich Punkt gegen Punkt wie bei HDR, wenn kaum ein Feld ohne ausgefressene Stelle ist.</summary>
        Private Shared Function FactorByPoints(refPixels As Single(), refSaturated As Byte(), pixels As Single(), saturated As Byte(),
                                               width As Integer, height As Integer) As Double
            Dim byPoints = HdrMergeService.MeasureFactor(refPixels, refSaturated, pixels, saturated, width, height, 0, 0)
            Return If(byPoints.Samples >= HdrMergeService.MinimumFactorSamples AndAlso byPoints.Factor > 0.5 AndAlso byPoints.Factor < 2.0, byPoints.Factor, 1.0)
        End Function

        ''' <summary>Der Faktor aus den Summen je Feld (0, wo ein Feld nicht zaehlt), Nothing bei zu wenigen Feldern.</summary>
        Friend Shared Function FactorFromFields(refSums As Double(), sums As Double(), width As Integer, height As Integer) As Double?
            Dim size = BrightnessFieldSize(width, height)
            Dim columns = width \ size, rows = height \ size
            Const tiles As Integer = 4
            Dim refTiles(tiles * tiles - 1) As Double, frameTiles(tiles * tiles - 1) As Double
            Dim refTotal = 0.0, total = 0.0
            Dim used = 0
            For row = 0 To rows - 1
                For column = 0 To columns - 1
                    Dim i = row * columns + column
                    If sums(i) <= 0 Then Continue For
                    Dim tile = (row * tiles \ rows) * tiles + column * tiles \ columns
                    refTiles(tile) += refSums(i) : frameTiles(tile) += sums(i)
                    refTotal += refSums(i) : total += sums(i)
                    used += 1
                Next
            Next
            If used < MinimumBrightnessFields Then Return Nothing
            Dim factor = refTotal / total
            If Not (factor > 0.5 AndAlso factor < 2.0) Then Return 1.0
            Dim variance = 0.0
            For t = 0 To refTiles.Length - 1
                If frameTiles(t) > 0 Then variance += refTiles(t) / refTotal * (refTiles(t) / frameTiles(t) / factor - 1) ^ 2
            Next
            Dim trust = (BrightnessSpreadRejected - Math.Sqrt(variance)) / (BrightnessSpreadRejected - BrightnessSpreadTrusted)
            Return 1.0 + (factor - 1.0) * Math.Max(0.0, Math.Min(1.0, trust))
        End Function

        ''' <summary>Kamera-RGB mal Helligkeit in den Wurzelbereich (Wert hoch 1/<see cref="FusionGamma"/>).</summary>
        Private Shared Function ToFusion(pixels As Single(), brightness As Double, parallel As ParallelOptions) As Single()
            Dim result(pixels.Length - 1) As Single
            Dim inverse = 1.0 / FusionGamma
            Dim rows = pixels.Length \ 3
            Dim chunk = 4096
            System.Threading.Tasks.Parallel.For(0, (rows + chunk - 1) \ chunk, parallel,
                Sub(c)
                    For i = c * chunk * 3 To Math.Min(rows, (c + 1) * chunk) * 3 - 1
                        Dim v = pixels(i) * brightness
                        result(i) = If(v > 0, CSng(Math.Pow(v, inverse)), 0.0F)
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Ein Wert der Bezugsaufnahme im Wurzelbereich, bitgleich zu <see cref="ToFusion"/> mit
        ''' Helligkeit 1.</summary>
        Friend Shared Function FusionValue(pixel As Single) As Single
            Dim v = CDbl(pixel)
            Return If(v > 0, CSng(Math.Pow(v, 1.0 / FusionGamma)), 0.0F)
        End Function

        ''' <summary>Schaerfemass je Punkt: Quadrat des Laplace-Filters (Kreuz, Abstand 1) auf dem Gruen
        ''' des Wurzelbereichs, dreimal mit einem Kasten von 5 Punkten geglaettet (rund Gauss mit 2,5).</summary>
        Friend Shared Function FocusEnergy(fusion As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Return SmoothEnergy(LaplaceSquared(fusion, width, height, parallel), width, height, parallel)
        End Function

        ''' <summary>Wie <see cref="FocusEnergy"/>, aber wo der Filter einen Punkt ohne Deckung beruehrt, zaehlt
        ''' nichts: dort steht die Kante zur eingesetzten Bezugsaufnahme. Geglaettet wird nur ueber die uebrigen
        ''' Punkte, damit eine Aufnahme bis an ihr Ende so scharf gilt, wie sie ist.</summary>
        Private Shared Function FocusEnergyInside(fusion As Single(), covered As Byte(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Return SmoothEnergyInside(LaplaceSquared(fusion, width, height, parallel), covered, width, height, parallel)
        End Function

        ''' <summary><see cref="SmoothEnergy"/> nur ueber die Punkte, deren Filter ganz in der Deckung liegt.</summary>
        Private Shared Function SmoothEnergyInside(laplaceSquared As Single(), covered As Byte(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            If covered Is Nothing OrElse Not covered.Contains(CByte(0)) Then Return SmoothEnergy(laplaceSquared, width, height, parallel)
            Dim share = ClearAtCoverageEdge(laplaceSquared, covered, width, height, parallel)
            Dim energy = SmoothEnergy(laplaceSquared, width, height, parallel)
            DivideByShare(energy, SmoothEnergy(share, width, height, parallel), width, height, parallel)
            Return energy
        End Function

        ''' <summary><see cref="WideEnergy"/> nur ueber die gedeckten Punkte; ausserhalb wird
        ''' <paramref name="energy"/> dabei null.</summary>
        Private Shared Function WideEnergyInside(energy As Single(), covered As Byte(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            If covered Is Nothing OrElse Not covered.Contains(CByte(0)) Then Return WideEnergy(energy, width, height, parallel)
            Dim share(energy.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For p = y * width To (y + 1) * width - 1
                        If covered(p) = 0 Then energy(p) = 0.0F Else share(p) = 1.0F
                    Next
                End Sub)
            share = WideEnergy(share, width, height, parallel)
            Dim wide = WideEnergy(energy, width, height, parallel)
            DivideByShare(wide, share, width, height, parallel)
            Return wide
        End Function

        ''' <summary>Teilt eine geglaettete Summe durch den Anteil der Punkte, die eingingen; wo fast keiner
        ''' einging, null.</summary>
        Private Shared Sub DivideByShare(values As Single(), share As Single(), width As Integer, height As Integer, parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For p = y * width To (y + 1) * width - 1
                        If share(p) < 0.01F Then
                            values(p) = 0.0F
                        ElseIf share(p) < 0.9999F Then
                            values(p) /= share(p)
                        End If
                    Next
                End Sub)
        End Sub

        ''' <summary>Setzt die Energie auf null, wo der Filter (5 x 5 mit dem Vorglaetten) einen Punkt ohne
        ''' Deckung beruehrt, und gibt zurueck, welche Punkte bleiben (1, sonst 0).</summary>
        Private Shared Function ClearAtCoverageEdge(energy As Single(), covered As Byte(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim remaining(energy.Length - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim ya = Math.Max(0, y - 2), yb = Math.Min(height - 1, y + 2)
                    For x = 0 To width - 1
                        Dim xa = Math.Max(0, x - 2), xb = Math.Min(width - 1, x + 2)
                        Dim complete = True
                        For j = ya To yb
                            For i = xa To xb
                                If covered(j * width + i) = 0 Then
                                    complete = False
                                    Exit For
                                End If
                            Next
                            If Not complete Then Exit For
                        Next
                        If complete Then remaining(y * width + x) = 1.0F Else energy(y * width + x) = 0.0F
                    Next
                End Sub)
            Return remaining
        End Function

        ''' <summary>Glaettet das Quadrat des Laplace (<see cref="LaplaceSquared"/>) zum Schaerfemass, an Ort und
        ''' Stelle: das Feld wird zum Ergebnis.</summary>
        Private Shared Function SmoothEnergy(laplaceSquared As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim rows(laplaceSquared.Length - 1) As Single
            For pass = 1 To 3
                BoxBlur(laplaceSquared, rows, width, height, 2, parallel)
            Next
            Return laplaceSquared
        End Function

        ''' <summary>Rauschboden des Schaerfemasses: das Quadrat der Streuung des Laplace, geschaetzt aus
        ''' dem Median seines Betrags (Median / 0,6745 bei Gauss-Rauschen), an jedem 16. Punkt. Rauschen
        ''' allein gibt im Mittel genau diese Energie. Gegen das fruehere untere Viertel des geglaetteten
        ''' Masses gemessen: weniger Rauschen in flachen Feldern bei gleicher Schaerfe (Plan
        ''' Zusammenfuegen, 13b, Z6).</summary>
        Private Shared Function EstimateNoiseFloor(laplaceSquared As Single()) As Double
            Dim median = Quantile(laplaceSquared, 0.5)
            Return median / (0.6745 * 0.6745)
        End Function

        ''' <summary>Quadrat des Laplace-Filters (Kreuz, Abstand 1) auf dem mit 1 2 1 geglaetteten Gruen
        ''' des Wurzelbereichs, ungeglaettet.</summary>
        Private Shared Function LaplaceSquared(fusion As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            ' Vorher mit 1 2 1 geglaettet (Laplace eines Gauss): der reine Laplace sieht vor allem das
            ' Rauschen, das in jeder Aufnahme gleich ist, und kaum die Unschaerfe.
            Dim green(CInt(CLng(width) * height) - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim ya = Math.Max(0, y - 1), yb = Math.Min(height - 1, y + 1)
                    For x = 0 To width - 1
                        Dim xa = Math.Max(0, x - 1), xb = Math.Min(width - 1, x + 1)
                        Dim sum = 4.0 * fusion((y * width + x) * 3 + 1) +
                                  2.0 * (fusion((y * width + xa) * 3 + 1) + fusion((y * width + xb) * 3 + 1) + fusion((ya * width + x) * 3 + 1) + fusion((yb * width + x) * 3 + 1)) +
                                  fusion((ya * width + xa) * 3 + 1) + fusion((ya * width + xb) * 3 + 1) + fusion((yb * width + xa) * 3 + 1) + fusion((yb * width + xb) * 3 + 1)
                        green(y * width + x) = CSng(sum / 16.0)
                    Next
                End Sub)
            Dim energy(CInt(CLng(width) * height) - 1) As Single
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim ya = Math.Max(0, y - 1), yb = Math.Min(height - 1, y + 1)
                    For x = 0 To width - 1
                        Dim xa = Math.Max(0, x - 1), xb = Math.Min(width - 1, x + 1)
                        Dim c = green(y * width + x)
                        Dim lap = 4.0 * c - green(y * width + xa) - green(y * width + xb) -
                                  green(ya * width + x) - green(yb * width + x)
                        energy(y * width + x) = CSng(lap * lap)
                    Next
                End Sub)
            Return energy
        End Function

        ''' <summary>Kasten an Ort und Stelle; <paramref name="rows"/> ist ein Hilfsfeld gleicher Groesse.</summary>
        Private Shared Sub BoxBlur(values As Single(), rows As Single(), width As Integer, height As Integer, radius As Integer, parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim sum = 0.0
                        For d = -radius To radius
                            sum += values(y * width + Math.Min(width - 1, Math.Max(0, x + d)))
                        Next
                        rows(y * width + x) = CSng(sum / (2 * radius + 1))
                    Next
                End Sub)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim sum = 0.0
                        For d = -radius To radius
                            sum += rows(Math.Min(height - 1, Math.Max(0, y + d)) * width + x)
                        Next
                        values(y * width + x) = CSng(sum / (2 * radius + 1))
                    Next
                End Sub)
        End Sub

        ''' <summary>Setzt, wo die Aufnahme nicht hinreicht, die Werte der Bezugsaufnahme ein.</summary>
        Private Shared Sub FillUncovered(fusion As Single(), refPixels As Single(), covered As Byte(), width As Integer, height As Integer, parallel As ParallelOptions)
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        If covered(p) <> 0 Then Continue For
                        fusion(p * 3) = FusionValue(refPixels(p * 3))
                        fusion(p * 3 + 1) = FusionValue(refPixels(p * 3 + 1))
                        fusion(p * 3 + 2) = FusionValue(refPixels(p * 3 + 2))
                    Next
                End Sub)
        End Sub

        ''' <summary>Das Gruen des Wurzelbereichs auf der Gauss-Stufe <paramref name="level"/>: so weit
        ''' geglaettet, dass der Unterschied der Unschaerfe zweier Nachbaraufnahmen darin kaum noch steht
        ''' (Unschaerfe ist ein Tiefpass, die groben Anteile bleiben), eine Bewegung aber schon. Zweiter
        ''' Kanal ist die Deckung (1, wo die Aufnahme hinreicht): am Rand steht sonst die eingesetzte
        ''' Bezugsaufnahme gegen die Nachbarin und saehe aus wie Bewegung. Gerechnet linear.</summary>
        Private Shared Function GreenCoarse(fusion As Single(), covered As Byte(), width As Integer, height As Integer, level As Integer, parallel As ParallelOptions) As PyramidLevel
            Dim green = PyramidLevel.Create(width, height, 2)
            Dim g = green.Values
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    For x = 0 To width - 1
                        Dim p = y * width + x
                        ' Linear: Unschaerfe verteilt das Licht nur um, der Mittelwert bleibt; im Wurzelbereich
                        ' saenke eine scharfe Textur den Mittelwert (gekruemmte Kennlinie), das saehe aus wie Bewegung.
                        Dim v = fusion(p * 3 + 1)
                        g(p * 2) = If(v > 0.0F, CSng(Math.Pow(v, FusionGamma)), 0.0F)
                        g(p * 2 + 1) = If(covered Is Nothing OrElse covered(p) <> 0, 1.0F, 0.0F)
                    Next
                End Sub)
            Dim current = green
            For l = 1 To level
                current = ImagePyramid.Reduce(current, parallel)
            Next
            Return current
        End Function

        ''' <summary>Felder, deren grobe Helligkeit gegen die vorige Aufnahme der Kette um mehr als
        ''' <see cref="GhostThreshold"/> abweicht, um ein Feld erweitert und zur bisherigen Maske der Kette
        ''' hinzugenommen: was sich einmal bewegt hat, zeigt ab dort einen anderen Stand als die
        ''' Bezugsaufnahme.</summary>
        Private Shared Function GrowGhostMask(mask As Byte(), previous As PyramidLevel, current As PyramidLevel) As Byte()
            Return GrowGhostMaskAt(mask, previous, current, GhostThreshold)
        End Function

        ''' <summary>Die Schwelle einer Stufe von Geister entfernen (Fahrplan Punkt 2): mittel ist
        ''' <see cref="GhostThreshold"/>, schwach das Doppelte, stark die Haelfte.</summary>
        Public Shared Function GhostThresholdFor(level As MergeGhostLevel) As Single
            Select Case level
                Case MergeGhostLevel.Low : Return GhostThreshold * 2.0F
                Case MergeGhostLevel.High : Return GhostThreshold * 0.5F
                Case Else : Return GhostThreshold
            End Select
        End Function

        ''' <summary>Wie <see cref="GrowGhostMask"/> mit eigener Schwelle.</summary>
        Private Shared Function GrowGhostMaskAt(mask As Byte(), previous As PyramidLevel, current As PyramidLevel, threshold As Single) As Byte()
            Dim w = current.Width, h = current.Height
            Dim result(w * h - 1) As Byte
            If mask IsNot Nothing Then Array.Copy(mask, result, result.Length)
            Dim a = previous.Values, b = current.Values
            Dim exceeds(w * h - 1) As Boolean
            For p = 0 To w * h - 1
                If a(p * 2 + 1) < 0.999F OrElse b(p * 2 + 1) < 0.999F Then Continue For
                exceeds(p) = Math.Abs(a(p * 2) - b(p * 2)) > threshold * Math.Max(a(p * 2), b(p * 2)) + GhostFloor
            Next
            For y = 0 To h - 1
                For x = 0 To w - 1
                    If Not exceeds(y * w + x) Then Continue For
                    ' Ein einzelnes Feld zaehlt nicht: dort liegt eher ein Rest der Unschaerfe an einer
                    ' kraeftigen Kante; ein bewegter Gegenstand deckt zusammenhaengende Felder.
                    Dim neighbour = False
                    For dy = Math.Max(0, y - 1) To Math.Min(h - 1, y + 1)
                        For dx = Math.Max(0, x - 1) To Math.Min(w - 1, x + 1)
                            If (dx <> x OrElse dy <> y) AndAlso exceeds(dy * w + dx) Then neighbour = True
                        Next
                    Next
                    If Not neighbour Then Continue For
                    For dy = Math.Max(0, y - 1) To Math.Min(h - 1, y + 1)
                        For dx = Math.Max(0, x - 1) To Math.Min(w - 1, x + 1)
                            result(dy * w + dx) = 1
                        Next
                    Next
                Next
            Next
            Return result
        End Function

        ''' <summary>Setzt das Gewicht einer Stufe dort auf null, wo ein Feld der Maske (Groesse
        ''' <paramref name="maskWidth"/> mal <paramref name="maskHeight"/>) den Punkt beruehrt.</summary>
        Private Shared Sub ApplyGhostMask(level As PyramidLevel, mask As Byte(), maskWidth As Integer, maskHeight As Integer, parallel As ParallelOptions)
            Dim lw = level.Width, lh = level.Height
            Dim values = level.Values
            System.Threading.Tasks.Parallel.For(0, lh, parallel,
                Sub(y)
                    Dim ry0 = CInt(CLng(y) * maskHeight \ lh)
                    Dim ry1 = CInt((CLng(y + 1) * maskHeight - 1) \ lh)
                    For x = 0 To lw - 1
                        Dim mx0 = CInt(CLng(x) * maskWidth \ lw)
                        Dim mx1 = CInt((CLng(x + 1) * maskWidth - 1) \ lw)
                        Dim hit = False
                        For ry = ry0 To Math.Min(maskHeight - 1, ry1)
                            For mx = mx0 To Math.Min(maskWidth - 1, mx1)
                                If mask(ry * maskWidth + mx) <> 0 Then hit = True
                            Next
                        Next
                        If hit Then values(y * lw + x) = 0.0F
                    Next
                End Sub)
        End Sub

        ''' <summary>Das weite Schaerfemass: das Schaerfemass zweimal ueber einen Kasten von
        ''' 2 * <see cref="WideRadius"/> + 1 Punkten geglaettet. Es haelt an einer scharfen Kante vor
        ''' strukturloser Flaeche die Aufnahme fest, in der die Kante scharf ist; dort mischten sonst alle
        ''' Aufnahmen gleich, auch die, in denen die Kante weit verschwimmt (Saum auf der Flaeche).</summary>
        Private Shared Function WideEnergy(energy As Single(), width As Integer, height As Integer, parallel As ParallelOptions) As Single()
            Dim rows(energy.Length - 1) As Single
            Dim result(energy.Length - 1) As Single
            RunningBoxBlur(energy, rows, result, width, height, WideRadius, parallel)
            RunningBoxBlur(result, rows, result, width, height, WideRadius, parallel)
            Return result
        End Function

        ''' <summary>Kasten mit laufender Summe (je Zeile und je Spalte in fester Folge, also bitgleich);
        ''' am Rand wird der naechste Punkt wiederholt wie in <see cref="BoxBlur"/>. Der Schritt der Summe
        ''' rechnet in Double: in Single blieb nach einer hellen Stelle ein Rundungsrest stehen, und in fast
        ''' schwarzen Flaechen waehlte er die Aufnahme aus.</summary>
        Friend Shared Function RunningBoxBlur(values As Single(), width As Integer, height As Integer, radius As Integer, parallel As ParallelOptions) As Single()
            Dim result(values.Length - 1) As Single
            RunningBoxBlur(values, New Single(values.Length - 1) {}, result, width, height, radius, parallel)
            Return result
        End Function

        ''' <summary>Dasselbe mit Hilfsfeld <paramref name="rows"/> und Ziel vom Aufrufer; das Ziel darf die
        ''' Quelle sein, denn die Spalten lesen nur noch das Hilfsfeld.</summary>
        Private Shared Sub RunningBoxBlur(values As Single(), rows As Single(), result As Single(), width As Integer, height As Integer,
                                          radius As Integer, parallel As ParallelOptions)
            Dim size = 2 * radius + 1
            System.Threading.Tasks.Parallel.For(0, height, parallel,
                Sub(y)
                    Dim row = y * width
                    Dim sum = 0.0
                    For d = -radius To radius
                        sum += values(row + Math.Min(width - 1, Math.Max(0, d)))
                    Next
                    For x = 0 To width - 1
                        rows(row + x) = CSng(sum / size)
                        sum += CDbl(values(row + Math.Min(width - 1, x + radius + 1))) - values(row + Math.Max(0, x - radius))
                    Next
                End Sub)
            ' Spalten in Streifen von 64, damit jeder Faden zusammenhaengend liest; je Punkt dieselbe Rechnung,
            ' mehrere Spalten auf einmal.
            Dim lanes = Vector(Of Double).Count
            Dim sizes As New Vector(Of Double)(size)
            Dim stripes = (width + 63) \ 64
            System.Threading.Tasks.Parallel.For(0, stripes, parallel,
                Sub(stripe)
                    Dim x0 = stripe * 64, x1 = Math.Min(width, x0 + 64)
                    Dim sums(x1 - x0 - 1) As Double
                    For x = x0 To x1 - 1
                        Dim sum = 0.0
                        For d = -radius To radius
                            sum += rows(Math.Min(height - 1, Math.Max(0, d)) * width + x)
                        Next
                        sums(x - x0) = sum
                    Next
                    For y = 0 To height - 1
                        Dim addRow = Math.Min(height - 1, y + radius + 1) * width
                        Dim dropRow = Math.Max(0, y - radius) * width
                        Dim x = x0
                        While x <= x1 - lanes * 2
                            Dim low As New Vector(Of Double)(sums, x - x0), high As New Vector(Of Double)(sums, x - x0 + lanes)
                            Vector.Narrow(low / sizes, high / sizes).CopyTo(result, y * width + x)
                            Dim addLow As Vector(Of Double), addHigh As Vector(Of Double), dropLow As Vector(Of Double), dropHigh As Vector(Of Double)
                            Vector.Widen(New Vector(Of Single)(rows, addRow + x), addLow, addHigh)
                            Vector.Widen(New Vector(Of Single)(rows, dropRow + x), dropLow, dropHigh)
                            Dim nextLow = low + (addLow - dropLow), nextHigh = high + (addHigh - dropHigh)
                            nextLow.CopyTo(sums, x - x0)
                            nextHigh.CopyTo(sums, x - x0 + lanes)
                            x += lanes * 2
                        End While
                        While x < x1
                            result(y * width + x) = CSng(sums(x - x0) / size)
                            sums(x - x0) += CDbl(rows(addRow + x)) - rows(dropRow + x)
                            x += 1
                        End While
                    Next
                End Sub)
        End Sub

        ''' <summary>Das untere Viertel (25. Perzentil) der Werte, an jedem 16. Punkt gemessen.</summary>
        Private Shared Function LowerQuartile(values As Single()) As Double
            Return Quantile(values, 0.25)
        End Function

        ''' <summary>Der Wert beim Anteil <paramref name="share"/> (0 bis 1) der sortierten Werte, an jedem
        ''' 16. Punkt gemessen.</summary>
        Private Shared Function Quantile(values As Single(), share As Double) As Double
            Dim sample As New List(Of Single)(values.Length \ 16 + 1)
            For i = 0 To values.Length - 1 Step 16
                sample.Add(values(i))
            Next
            sample.Sort()
            If sample.Count = 0 Then Return 0.0
            Return CDbl(sample(Math.Min(sample.Count - 1, CInt(Math.Floor(sample.Count * share)))))
        End Function

        ''' <summary>Stapelt die Dateien und schreibt das Ergebnis neben die erste Quelle (Zusatz
        ''' <see cref="FileSuffix"/>). Rezept beim Oeffnen: das der Bezugsaufnahme mit Belichtung, ohne
        ''' Entrauschen mit Modell und gebackene Vorgaenge. Ein Abbruch oder Fehler hinterlaesst nichts.</summary>
        Public Shared Function Run(paths As IReadOnlyList(Of String), referencePath As String,
                                   Optional progress As Action(Of HdrMergeStage, Integer, Integer) = Nothing,
                                   Optional cancellation As CancellationToken = Nothing,
                                   Optional targetPath As String = Nothing,
                                   Optional removeGhosts As Boolean = False,
                                   Optional adoptSources As Boolean = True,
                                   Optional loadFrame As Func(Of String, LinearDngImage) = Nothing,
                                   Optional knownPairs As IReadOnlyDictionary(Of String, FocusStackPair) = Nothing,
                                   Optional frameAligned As Action(Of FocusStackFrameReport) = Nothing,
                                   Optional shotMasks As IReadOnlyDictionary(Of String, MergeShotMask) = Nothing,
                                   Optional blendMethod As FocusBlendMethod = FocusBlendMethod.Pyramid,
                                   Optional denoiseNote As String = "",
                                   Optional ghostStrength As MergeGhostLevel = MergeGhostLevel.Medium,
                                   Optional finish As FocusStackFinish = Nothing,
                                   Optional resultLayers As IReadOnlyList(Of MergeResultLayer) = Nothing,
                                   Optional alignmentOffsets As IReadOnlyDictionary(Of String, MergeAlignmentOffset) = Nothing,
                                   Optional alignmentRegion As MergeAlignmentRegion = Nothing,
                                   Optional resultGrowing As Action(Of LinearDngImage) = Nothing,
                                   Optional denoiseComplete As Func(Of Boolean) = Nothing) As FocusStackOutcome
            Dim outcome As New FocusStackOutcome()
            If paths Is Nothing OrElse paths.Count < 2 Then Return outcome
            Dim referenceIndex = -1
            For i = 0 To paths.Count - 1
                If String.Equals(paths(i), referencePath, StringComparison.Ordinal) Then referenceIndex = i
            Next
            If referenceIndex < 0 Then Return outcome
            Dim check As HdrMergeCheck
            Dim onRun = MergeRunTrace.Front()
            Dim checking = MergeRunTrace.Section("Quellen pruefen")
            Try
                check = HdrMergeService.CheckSources(paths, keepOrder:=True, pixelBytes:=BytesPerPixel, allowImages:=True, throwWithoutMemory:=True)
            Catch ex As OutOfMemoryException
                DiagnosticLogService.LogException("FocusStack", ex)
                outcome.NotEnoughMemory = True
                Return outcome
            Finally
                checking?.Dispose()
                onRun?.Dispose()
            End Try
            If Not check.CanMerge Then
                outcome.FailedCheck = check
                DiagnosticLogService.LogAlways("FocusStack", $"Quellen passen nicht: Kamera gleich {check.SameCamera}, Masse gleich {check.SameSize}, Drehung gleich {check.SameRotation}, gemischt {check.MixedKinds}, nicht lesbar {check.Unsupported.Count}")
                Return outcome
            End If
            ' Fertige Bilder (TIFF, JPEG, PNG) rechnen im Farbraum ihrer Datei (FocusStackImageInput).
            Dim images = check.IsImageSeries
            outcome.IsImageSeries = images
            Dim read = If(loadFrame, If(images, Function(p As String) FocusStackImageInput.LoadValues(p, throwWithoutMemory:=True),
                                        Function(p As String) RawDecodeService.DecodeCameraRgb(p, throwWithoutMemory:=True)))
            Dim frames = paths.Select(Function(p) New HdrMergeFrame With {.Path = p, .Load = Function() read(p)}).ToList()
            Dim watch As New MergeFrameWatch(referencePath)
            Dim started = Diagnostics.Stopwatch.StartNew()
            onRun = MergeRunTrace.Front()
            Try
                Dim result As FocusStackResult
                ' Nur fertige Bilder: RAWs liest der Kern selbst voraus (FocusStackLookAhead).
                Using ahead = If(images, New MergeFrameReadAhead(paths, referenceIndex, check.Sources(0).Width, check.Sources(0).Height, BytesPerPixel, read), Nothing)
                    For i = 0 To frames.Count - 1
                        Dim index = i
                        ' Die Wache liegt aussen: sie sieht eine Aufnahme erst, wenn der Kern sie holt.
                        frames(i).Load = watch.Watch(frames(i).Path, If(ahead Is Nothing, frames(i).Load, Function() ahead.Load(index)))
                    Next
                    result = Stack(frames, referenceIndex, progress, cancellation, removeGhosts, knownPairs, frameAligned, shotMasks, blendMethod, ghostStrength, finish, alignmentOffsets, alignmentRegion, resultGrowing,
                                   loadDenoises:=Not images AndAlso Not String.IsNullOrEmpty(denoiseNote),
                                   expectedWidth:=check.Sources(0).Width, expectedHeight:=check.Sources(0).Height, readAheadOnProcessor:=Not images)
                End Using
                If result Is Nothing Then
                    outcome.FrameProblem = watch.Problem()
                    DiagnosticLogService.LogAlways("FocusStack", $"Stapeln fehlgeschlagen: {Path.GetFileName(outcome.FrameProblem?.Path)} {outcome.FrameProblem?.Kind}")
                    Return outcome
                End If
                outcome.Result = result
                ' Vor Objektivkorrektur, Vorschau und Schreiben zurueckgeben, was das Stapeln hinterliess.
                ReleaseUnused(CLng(result.Image.Width) * result.Image.Height, endOfFrame:=False)
                cancellation.ThrowIfCancellationRequested()
                progress?.Invoke(HdrMergeStage.Writing, paths.Count, paths.Count)
                Dim image = result.Image
                If images Then
                    If resultLayers IsNot Nothing Then outcome.SkippedResultLayers = MergeResultLayers.Apply(image, resultLayers, cancellation, result.OriginMap, outcome.UnreadableResultLayers)
                    ' Ergebnis als TIFF mit 16 Bit, Profil und Aufnahmedaten der Bezugsaufnahme; ohne
                    ' Objektivkorrektur (die gibt es nur fuer das Kamera-RGB einer RAW) und ohne Rezept.
                    Dim imageTarget = If(String.IsNullOrWhiteSpace(targetPath),
                                         HdrMergeService.TargetPathFor(paths(0), FileSuffix, FocusStackImageInput.ResultExtension), targetPath)
                    Dim saved As Boolean
                    Using MergeRunTrace.Section("TIFF schreiben")
                        saved = FocusStackImageInput.WriteResult(imageTarget, image, referencePath, cancellation)
                    End Using
                    If Not saved Then
                        cancellation.ThrowIfCancellationRequested()
                        Return outcome
                    End If
                    outcome.Success = True
                    outcome.TargetPath = imageTarget
                    outcome.ResultWidth = image.Width
                    outcome.ResultHeight = image.Height
                    If adoptSources Then HdrMergeService.AdoptSourceData(imageTarget, paths, Nothing, image.Width, image.Height)
                    DiagnosticLogService.LogAlways("FocusStack",
                        $"{Path.GetFileName(imageTarget)}: {paths.Count} Bilder, Bezug {Path.GetFileName(referencePath)}, " &
                        $"gemeinsam {result.CommonAreaFraction * 100:0.0} %, gescheitert {result.FailedAlignments}, {If(result.ComputedOnCard, "Karte", "Prozessor")}, {started.Elapsed.TotalSeconds:0.0} s")
                    Return outcome
                End If
                Dim recipe As ImageAdjustments = Nothing
                If RawSidecarService.ReadRecipeBeside(referencePath, recipe) = RawSidecarService.SidecarReadResult.Unreadable Then outcome.UnreadableReference = referencePath
                Dim correcting = MergeRunTrace.Section("Objektivkorrektur")
                ' Die Wahl im Rezept geht vor der Einstellung, wie im Editor (LensDataService.Filtere).
                Dim lens = RawDecodeService.LensCorrectionForCameraRgb(referencePath, ImageProcessor.LensChoiceForMerge(recipe))
                If lens IsNot Nothing AndAlso (lens.HasVignetting OrElse lens.HasChromaticAberration OrElse lens.HasDistortion) Then
                    LinearDngConversionService.ApplyLensCorrection(image, lens)
                    image.LensCorrected = True
                    image.LensName = If(lens.LensName, "")
                End If
                correcting?.Dispose()
                cancellation.ThrowIfCancellationRequested()
                ' Fruehere Ergebnisse als Pinselquelle: nach der Objektivkorrektur, in deren Lage sie stehen.
                If resultLayers IsNot Nothing Then outcome.SkippedResultLayers = MergeResultLayers.Apply(image, resultLayers, cancellation, result.OriginMap, outcome.UnreadableResultLayers)
                image.Keywords = HdrMergeService.SourceKeywords(paths)
                ' Vermerk des Entrauschens beim Lesen (wie bei "DNG linear"), damit der Editor nicht noch einmal entrauscht.
                image.Denoise = If(denoiseComplete Is Nothing OrElse denoiseComplete.Invoke(), If(denoiseNote, ""), "")
                image.Recipe = ProvenanceText(paths, referenceIndex, result, image.LensCorrected, removeGhosts, ghostStrength, finish)
                Dim target = If(String.IsNullOrWhiteSpace(targetPath), HdrMergeService.TargetPathFor(paths(0), FileSuffix), targetPath)
                Dim start = StartRecipeFrom(recipe)
                Dim written As Boolean
                Using MergeRunTrace.Section("DNG samt Vorschau schreiben")
                    written = LinearDngWriterService.WriteWithPreview(target, image, start, cancellation, throwWithoutMemory:=True)
                End Using
                If Not written Then
                    cancellation.ThrowIfCancellationRequested()
                    Return outcome
                End If
                outcome.Success = True
                outcome.TargetPath = target
                outcome.StartRecipe = start
                outcome.ResultWidth = image.Width
                outcome.ResultHeight = image.Height
                If adoptSources Then HdrMergeService.AdoptSourceData(target, paths, start, image.Width, image.Height)
                DiagnosticLogService.LogAlways("FocusStack",
                    $"{Path.GetFileName(target)}: {paths.Count} Aufnahmen, Bezug {Path.GetFileName(referencePath)}, " &
                    $"gemeinsam {result.CommonAreaFraction * 100:0.0} %, gescheitert {result.FailedAlignments}, {If(result.ComputedOnCard, "Karte", "Prozessor")}, {started.Elapsed.TotalSeconds:0.0} s")
                Return outcome
            Catch ex As OperationCanceledException
                outcome.Cancelled = True
                Return outcome
            Catch ex As Exception
                DiagnosticLogService.LogException("FocusStack", ex)
                outcome.NotEnoughMemory = Not outcome.Success AndAlso PanoramaMemory.IsShortageOrNoBitmap(ex)
                Return outcome
            Finally
                onRun?.Dispose()
            End Try
        End Function

        ''' <summary>Das Startrezept: das der Bezugsaufnahme MIT Belichtung (jede Aufnahme ist gleich belichtet),
        ''' ohne Entrauschen mit Modell und ohne gebackene Vorgaenge; Nothing ohne Rezept.</summary>
        Friend Shared Function StartRecipeFrom(recipe As ImageAdjustments) As ImageAdjustments
            If recipe Is Nothing Then Return Nothing
            Dim start = recipe.Clone()
            start.RawModelDenoise = False
            start.BakedOperations.Clear()
            start.BakedOperationsApplied = False
            Return start
        End Function

        Private Shared Function ProvenanceText(paths As IReadOnlyList(Of String), referenceIndex As Integer,
                                               result As FocusStackResult, lensCorrected As Boolean, removeGhosts As Boolean,
                                               ghostStrength As MergeGhostLevel, Optional finish As FocusStackFinish = Nothing) As String
            Dim inv = Globalization.CultureInfo.InvariantCulture
            Using buffer As New MemoryStream()
                Using json As New Text.Json.Utf8JsonWriter(buffer)
                    json.WriteStartObject()
                    json.WriteString("kind", "stack")
                    json.WriteNumber("version", 1)
                    json.WriteNumber("reference", referenceIndex)
                    json.WriteBoolean("lensCorrected", lensCorrected)
                    json.WriteBoolean("removeGhosts", removeGhosts)
                    If removeGhosts Then json.WriteString("ghostLevel", ghostStrength.ToString().ToLowerInvariant())
                    If finish IsNot Nothing AndAlso finish.UsesRange Then json.WriteNumber("haloRadius", finish.HaloRadius)
                    If finish IsNot Nothing AndAlso finish.UsesSmoothing Then json.WriteNumber("smoothFeatureless", Math.Round(finish.SmoothFeatureless, 3))
                    json.WriteStartArray("sources")
                    For i = 0 To paths.Count - 1
                        Dim report = result.Frames(i)
                        json.WriteStartObject()
                        json.WriteString("name", Path.GetFileName(paths(i)))
                        Dim length = 0L
                        Try
                            length = New FileInfo(paths(i)).Length
                        Catch
                        End Try
                        json.WriteNumber("size", length)
                        json.WriteString("quickSum", HdrMergeService.QuickSum(paths(i)))
                        json.WriteString("transform", String.Join(" ", report.Transform.Select(Function(v) v.ToString("R", inv))))
                        If report.Field IsNot Nothing Then json.WriteNumber("localShift", Math.Round(report.Field.LargestOffset(), 2))
                        json.WriteNumber("brightness", Math.Round(report.Brightness, 6))
                        json.WriteEndObject()
                    Next
                    json.WriteEndArray()
                    json.WriteEndObject()
                End Using
                Return Text.Encoding.UTF8.GetString(buffer.ToArray())
            End Using
        End Function

    End Class

End Namespace
