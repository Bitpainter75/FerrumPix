Imports System
Imports System.Buffers
Imports System.Linq
Imports System.Runtime.InteropServices
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Die verschmolzene Gleitkomma-Tonwertkette.
    '''
    ''' PROBLEM: In ProcessBitmapBase liefen acht Farbstufen NACHEINANDER, jede erzeugte ein neues
    ''' 8-Bit-Bitmap und rundete dabei. Der Verlust summiert sich - gemessen an einem Verlauf durch
    ''' Belichtung + Kontrast + Gamma + Tiefen: 40 auf 37 Tonwerte, groesster Sprung 1 auf 3 Stufen.
    ''' Das ist die Streifenbildung in Himmel und Hauttoenen.
    '''
    ''' LOESUNG: Alle acht sind reine PUNKTOPERATIONEN (Ergebnis haengt nur vom eigenen Pixel ab).
    ''' Sie werden zu EINER Gleitkomma-Stufe verschmolzen, die einmal ueber die Pixel laeuft und
    ''' EINMAL am Ende quantisiert. Nachbarschaftsoperationen (Weichzeichnen, Schaerfe, Vignette)
    ''' bleiben unberuehrt bei 8 Bit.
    '''
    ''' NICHT die ganze Pipeline auf 16 Bit: gemessen 2x Speicher und 2,8x langsameres Weichzeichnen,
    ''' waehrend eigene Pixelschleifen in Gleitkomma sogar 0,76x der Zeit von Bytes brauchen. Die
    ''' Praezision ist genau dort gratis, wo sie gebraucht wird.
    '''
    ''' DREI REGELN, die den Umbau tragen:
    '''  1. KLEMMUNGEN BLEIBEN, exakt an den heutigen Stellen. Jede Altstufe klemmt implizit auf
    '''     [0,1], weil sie ein 8-Bit-Bitmap erzeugt; Skia klemmt zusaetzlich zwischen Farbmatrix und
    '''     Tabelle (gemessen). Sie wegzulassen aendert das Bild sichtbar - die
    '''     Kontrast-Presets mit negativem Offset und Saettigungsmatrizen ueber 1 laufen regelmaessig
    '''     aus dem Bereich.
    '''  2. ALPHA einheitlich korrekt: entpremultiplizieren, rechnen, premultiplizieren. Die alten
    '''     Skia-Stufen taten das, die alten Pixelschleifen rechneten dagegen auf vormultiplizierten
    '''     Werten, als waeren es Farben - bei Objekt-Ebenen mit weicher Kante also falsch.
    '''  3. DITHERING: geordnetes 8x8-Bayer, positionsbasiert, nur EINMAL am Ende. Keine
    '''     Fehlerdiffusion - die ist weder zeilenunabhaengig (ForEachRow) noch deterministisch unter
    '''     Parallel.For, und die Diagnose prueft beides.
    ''' </summary>
    Partial Public Class ImageProcessor

        ''' <summary>Stuetzstellen der verschmolzenen Skalartabellen. 4096 Schritte liegen drei
        ''' Groessenordnungen unter einer 8-Bit-Stufe; das 4097. Element traegt exakt x=1.0, damit der
        ''' obere Rand ohne Sonderfall interpoliert.</summary>
        Friend Const PointOpTableSize As Integer = 4097

        ''' <summary>Vorberechneter Zustand der Kette - einmal pro Bild gebaut, nicht pro Pixel.
        ''' Die teuren Teile (Spline-Auswertung, Exp in SoftShoulder) landen damit in der
        ''' Vorberechnung; pro Pixel bleiben Tabellenzugriffe mit linearer Interpolation.</summary>
        Friend NotInheritable Class PointOpChain
            ''' Nichts zu tun - der Aufrufer gibt dann die Quelle unveraendert zurueck.
            Public IsIdentity As Boolean = True

            ''' Verschmolzene per-Kanal-Skalarkette (Tonwertkurve + Lichter/Tiefen/Weiss/Schwarz +
            ''' RGB- und Kanalkurven). Nothing = neutral.
            Public ScalarR As Single()
            Public ScalarG As Single()
            Public ScalarB As Single()

            ''' <summary>Nur bei Lichter/Tiefen/Weiss/Schwarz gesetzt, dann ist die Skalarkette
            ''' dreigeteilt: ToneBefore je Kanal (Belichtung, Kontrast, Helligkeit; Nothing, wenn
            ''' neutral), ToneZones ueber die Helligkeit des Pixels, danach ScalarR/G/B mit den
            ''' Kurven. Ohne die vier Regler bleibt alles in ScalarR/G/B verschmolzen.</summary>
            Public ToneBefore As Single()
            ''' <summary>ToneBefore farbtonerhaltend statt je Kanal: hellster und dunkelster Kanal durch
            ''' die Tabelle, der mittlere im Linearlicht anteilig (ApplyRawStageToneCore). Gesetzt fuer
            ''' die Belichtung an fertigen Bildern in der Fassung 1 (ImageAdjustments.
            ''' UsesExposureShapeVersion1); dann steht ToneBefore auch ohne Tonregler und Kurven.</summary>
            Public ToneBeforeByExtremes As Boolean
            Public ToneZones As Single()
            ''' <summary>Nur bei Weiss oder Schwarz gesetzt: Faktor auf den Abstand der Kanaele vom
            ''' Grau nach den Tonzonen, ueber die Helligkeit VOR ihnen (BuildToneChromaTable).</summary>
            Public ToneChroma As Single()

            ''' <summary>Der Vorgriff auf den Neuaufbau aus der RAW-Stufe (Belichtung, Schwarzabzug,
            ''' Schulter; RawStageExposureAt) als Tabelle auf dem Gammawert. Wirkt als ERSTE Stufe,
            ''' weil die RAW-Stufe vor allem anderen liegt, und nach der RGBTone-Regel des Decodes
            ''' (ApplyRawStageTone): die Tabelle auf dem hellsten und dem dunkelsten Kanal, der
            ''' mittlere linear dazwischen. Je Kanal gerechnet lag der Vorgriff in gesaettigten Farben
            ''' sichtbar neben dem Neuaufbau. Nothing, wenn nichts vorzugreifen ist.</summary>
            Public RawStageTone As Single()
            ''' Die Daempfung der Tiefen der RAW-Stufe (ImageAdjustments.ShadowSaturationInSource),
            ''' nur zusammen mit RawStageTone: der Vorgriff hebt sie bei der alten Helligkeit auf und
            ''' daempft bei der neuen.
            Public RawStageShadowSaturation As Single()
            ''' Rechnet die RAW-Stufe ihre Tonkurve in ProPhoto (RawDecodeService.WideToneStage)? Dann
            ''' der Vorgriff ebenso, sonst lag er bei satten Farben bis zum Neuaufbau daneben.
            Public RawStageInProPhoto As Boolean
            ''' Der Vorgriff in der Fassung 1 der Farbe heller Flaechen (ImageProcessorRawStageJoint.vb),
            ''' nur zusammen mit RawStageTone und RawStageInProPhoto; Nothing in der Fassung 0.
            Public RawStageJointTables As RawStageJoint

            ''' <summary>Lichter und Tiefen allein als Tabelle, ausgewertet nicht am Bildpunkt, sondern
            ''' an der Basisschicht seiner Umgebung (LocalToneBase, gebaut im Durchlauf aus dem Bild
            ''' selbst). ToneZones haelt dann die gemeinsame Tabelle aller fuenf Regler abzueglich
            ''' dieses Hubs. Nothing ohne Lichter und Tiefen.</summary>
            Public LocalToneZones As Single()

            ''' <summary>Um wie viel Lichter und Tiefen die Feinstruktur der Helligkeit zusaetzlich
            ''' verstaerken (Faktor minus 1), ueber dem Grauwert der geglaetteten Umgebung
            ''' (ToneSliderCurves.LuminanceDetailGain). Nothing, wenn kein Faktor von 1 abweicht.</summary>
            Public LocalDetailGain As Single()

            ''' <summary>Ebenso fuer den Abstand der Kanaele vom Grau, also die Buntheit
            ''' (ToneSliderCurves.DetailGain). Nothing, wenn kein Faktor von 1 abweicht.</summary>
            Public LocalColorGain As Single()

            ''' <summary>Der oertliche Hub der Lichter allein, ueber dem Basiswert (ohne den Wert
            ''' selbst), nur bei abgesenkten Lichtern. Daran haengt die Buntheit JE BILDPUNKT
            ''' (HighlightLiftChromaExcess): ob ein abgedunkelter Punkt Farbe verliert oder gewinnt,
            ''' entscheidet seine eigene Helligkeit, nicht die der Umgebung. Nothing ohne.</summary>
            Public LocalHighlightShift As Single()
            ''' <summary>Fassung der Buntheit abgesenkter Lichter (ImageAdjustments.HighlightsChromaVersion),
            ''' mit der HighlightLiftChromaExcess rechnet; ohne LocalHighlightShift ohne Wirkung.</summary>
            Public LocalHighlightChromaVersion As Integer

            ''' <summary>Gehobene Tiefen als Verstaerkung im Linearlicht (ImageAdjustments.
            ''' ShadowsGainVersion ab 1): je Basiswert der Faktor und sein Gewicht gegen die
            ''' Verschiebung (BuildShadowsGainTables). Nothing in der Fassung 0 und ohne Hub.</summary>
            Public LocalShadowGain As Single()
            Public LocalShadowGainWeight As Single()
            ''' Die Werte der Fassung, mit denen die beiden Tabellen gebaut sind (Prozessor und Shader).
            Public LocalShadowGainParameters As ShadowsGainParameters

            ''' <summary>Mitteltoene in Blenden (ImageAdjustments.MidtonesStops), 0 ohne. Nur mit
            ''' oertlichen Tonzonen; dann liest die Kette die grobe Fuehrungsebene der Basis
            ''' (LocalToneBase.Midtones, MidtonesGuide).</summary>
            Public MidtonesStops As Double
            ''' Die Werte der Fassung der Mitteltoene (Glocke und Fuehrung); Nothing ohne.
            Public MidtonesParameters As MidtonesParameters
            ''' <summary>Der oertliche Hub der Lichter allein ueber dem Basiswert (wie
            ''' LocalHighlightShift, aber fuer jede Stellung der Lichter): die Lichter lesen mit
            ''' Mitteltoenen die Lage nach den Mitteltoenen, und die Tiefen-Lage der Mitteltoene
            ''' rechnet ohne die Lichter. Nothing ohne Mitteltoene.</summary>
            Public MidtonesHighlightLift As Single()

            ''' <summary>Der Saettigungs-Restore der Tonstufe in Fassung 1 (ImageAdjustments.
            ''' ToneRestoreVersion): die Farbe kommt aus der geglaetteten Umgebung statt aus dem
            ''' Bildpunkt (AddSurroundRestore). Nur mit Tonstufe (ScalarR); die Kette braucht dann eine
            ''' Basis aus dem Bild wie die oertlichen Lichter und Tiefen.</summary>
            Public ToneRestoreFromSurround As Boolean

            ''' <summary>Weissabgleich als chromatische Adaption, 3x3 zeilenweise, ODER Nothing.
            ''' Nothing ist der Normalfall: Modell 1 rechnet den Weissabgleich weiter in der
            ''' Farbmatrix, und auch unter Modell 2 steht der Regler meist auf dem Anker.
            '''
            ''' Eigene Stufe und nicht in die Farbmatrix gefaltet, weil sie im LINEARLICHT rechnet:
            ''' sie dekodiert, multipliziert und kodiert wieder. Zusammenfalten liesse sich nur mit
            ''' einer Matrix, die im selben Raum arbeitet.</summary>
            Public WhiteBalanceMatrix As Single()

            ''' Weissabgleich ab Modell 4 bei RAW: die Matrix wirkt auf der Rampe VOR der ACR3-Kurve
            ''' (WhiteBalanceOnRamp). RampIn fuehrt einen Gammawert des Bildes auf die Rampe (linear,
            ''' durch WhiteBalanceRampHeadroom geteilt), RampOut den Gammawert einer solchen Stelle
            ''' zurueck aufs Bild (linear). WhiteBalanceMatrix steht dann im Tonraum der RAW-Stufe
            ''' (WhiteBalanceRampProPhoto: lineares ProPhoto, sonst lineares sRGB). Nothing ohne Rampe.
            Public WhiteBalanceRampIn As Single()
            Public WhiteBalanceRampOut As Single()
            Public WhiteBalanceRampProPhoto As Boolean
            ''' <summary>Die Farbtabellen des Kameraprofils nach dem Weissabgleich
            ''' (ImageAdjustments.ProfileTableOrderVersion ab 1): je Farbe vor der Stufe der Abstand, der
            ''' auf ihr Ergebnis kommt, als Wuerfel mit ProfileCubeSize Stufen je Achse (Rot laeuft am
            ''' schnellsten, drei Werte; ImageProcessorProfileTables.vb). Nothing ohne.</summary>
            Public ProfileCube As Single()
            Public ProfileCubeSize As Integer

            ''' <summary>Die Saettigung vor der Tonkurve (ImageAdjustments.SaturationVersion ab 1): der
            ''' Faktor auf den Abstand von der Leuchtdichte, 0 (Grau) bis 2. Nothing ohne; dann steckt
            ''' die Saettigung in <see cref="ColorMatrix"/> (ImageProcessorSaturation.vb).</summary>
            Public SaturationFactor As Single?

            ''' Farbmatrix (Temperatur/Toenung/Saettigung), 20 Eintraege wie bei Skia.
            ''' Die Offset-Spalte liegt hier bereits in 0..1 vor. Dynamik liegt NICHT mehr hier -
            ''' sie ist chroma-abhaengig und damit keine lineare Matrix (siehe Vibrance).
            Public ColorMatrix As Single()

            ''' Dynamik (Vibrance) als -1..1. Echte, chroma-gewichtete Saettigung: schwach saturierte
            ''' Pixel werden staerker angehoben als bereits kraeftige, ein neutrales Grau (sat=0) bleibt
            ''' neutral. Deshalb per-Pixel im HSL-Raum statt in der Farbmatrix - eine lineare Matrix
            ''' koennte die Chroma-Abhaengigkeit nicht abbilden und wuerde nur wie eine zweite
            ''' Saettigung wirken (und liesse sich von der Saettigung nicht mehr auf Grau ziehen).
            Public Vibrance As Single
            ''' Negative Dynamik: sat * exp(Vibrance * (1 - sat)) statt der linearen Formel. Die
            ''' lineare schlaegt auf Referenzstaerke schon bei -50 an der Null an, und -100 brachte
            ''' nichts mehr dazu.
            Public VibranceExponential As Boolean
            ''' Positive Dynamik je Farbton: v der Formel sat * (1 + v * (1 - sat)) fuer 18 Felder
            ''' zu 20 Grad, Mitte bei 10, 30, ... 350 Grad (siehe MeasuredVibranceByHue). Nothing bei
            ''' negativer Dynamik, die ueber den Farbton gleich wirkt.
            Public VibranceByHue As Single()
            ''' ScalarR/G/B halten nur die Kurven und wirken in ProPhoto-Primaerfarben mit
            ''' sRGB-Gammakurve (ApplyCurvesInMelissa); die Tonwertkurve steht dann in ToneBefore.
            Public CurvesInMelissa As Boolean
            ''' Die Hauptkurve im selben Raum, aber nach der RGBTone-Regel statt je Kanal: hellster
            ''' und dunkelster Kanal durch die Kurve, der mittlere an derselben Stelle zwischen
            ''' beiden. Gemessen an Null- und Reglerbildern der Referenz
            ''' (Diagnostics/Reglereichung/parametrikraum.py, 57 bis 62 Bilder): parametrische
            ''' Zonen und S-Kurve liegen so 5 bis 10 % naeher als je Kanal, und eine abgesenkte
            ''' dunkle Zone dreht Haut in dieselbe Richtung wie dort. ScalarR/G/B tragen dann nur
            ''' noch die Kanalkurven. Nothing ohne Hauptkurve.
            Public MelissaMaster As Single()

            ''' Filmnegativ - laeuft als ERSTE Stufe, noch vor der Farbmatrix. Eigene Tabellen statt
            ''' der verschmolzenen, weil im S/W-Fall die Graumatrix DAZWISCHEN liegt.
            Public NegR As Single()
            Public NegG As Single()
            Public NegB As Single()
            Public NegMonochrome As Boolean

            ''' Luminanzkurve - kanaluebergreifend (HSL-Roundtrip), deshalb keine Skalartabelle
            ''' sondern eine Nachschlagetabelle auf der L-Achse.
            Public LuminanceCurve As Single()

            ''' HSL-Baender und Split-Toning brauchen die Reglerwerte im Pixel - der Zustand wird
            ''' mitgefuehrt statt kopiert.
            Public Hsl As ImageAdjustments
            ''' Nur im Messversuch MixerInProPhoto: die Bandwerte mit der geeichten Luminanz des
            ''' bisherigen Wegs (ReferenceHslLuminance), fuer die Luminanz nach MixerProPhotoLumFromHsl.
            Public HslReference As ImageAdjustments
            ''' Ebenso: die Entsaettigung der Baender, die sie auf dem alten Weg rechnen (BuildHslDownReference).
            Public HslDownReference As ImageAdjustments
            ''' Die wirksamen Farbfelder der Punktfarbe, oder Nothing (PointColorMath).
            Public PointColors As PointColorMath.Prepared()
            ''' Die Farbgradierung, oder Nothing. Die Toenung ist ein Versatz in Y/Cb/Cr je Zone
            ''' (ApplyColorGrade) statt einer Mischung zur Tonfarbe. SplitOffsets haelt je Zone
            ''' (Tiefen, Mitten, Lichter, Global) dY, dCb, dCr bei vollem Gewicht.
            Public SplitToning As ImageAdjustments
            Public SplitOffsets As Single()
            ''' Zonengewichte von Tiefen und Lichtern nach Ueberblendung und Balance, und der
            ''' Helligkeitsversatz aller vier Zonen, je 20 Stufen ueber Y (BuildColorGradeTables).
            Public SplitShadowTable As Single()
            Public SplitHighTable As Single()
            Public SplitLumTable As Single()

            ''' Gruen-/Magenta-Verschiebung, am staerksten in den Tiefen (crs:ShadowTint).
            ''' Luminanzabhaengig, laesst sich also nicht in die Matrix falten. Steht hier schon
            ''' mit der Kennlinie aus ShadowTintResponse, nicht als roher Reglerwert.
            Public ShadowTint As Single
            ''' Abdunkeln aller Kanaele, das mit der Schattentoenung einhergeht (gleiches Gewicht).
            Public ShadowTintDark As Single

            ''' Preset-Farbmatrix samt Ueberblendstaerke (das Preset wird ueber das Original geblendet).
            Public PresetMatrix As Single()
            Public PresetStrength As Single

            ''' Die Farbgradierung erst NACH der Preset-Matrix: gesetzt, wenn die Matrix ein reines
            ''' Grau ergibt (S/W). Sonst rechnete die Matrix jede Tonung wieder auf Grau, und wer ein
            ''' S/W-Bild tonen wollte, sah im Bild nichts davon. Siehe BuildPointOpChain.
            Public ToneAfterPreset As Boolean

            ''' 3D-Cube-LUT mit trilinearer Interpolation.
            Public CubeTable As Single()
            Public CubeSize As Integer
            Public CubeStrength As Single

            ''' Kanalmixer als 3x4 zeilenweise (Anteile und Konstante, schon durch 100 geteilt).
            Public Mixer As Single()

            ''' Verlaufsumsetzung: Tiefen- und Lichterfarbe 0..1, Staerke 0..1.
            Public MapShadow As Single()
            Public MapHighlight As Single()
            Public MapAmount As Single

            ''' Tontrennung (Stufen, 0 = aus) und Schwellenwert (1..255, 0 = aus), ganz am Ende.
            Public PosterizeLevels As Integer
            Public ThresholdLevel As Integer

            ''' <summary>Nur fuer die Ansicht eines Reglers unter ALT (RenderSliderInfluence): das
            ''' Ergebnis ist dann statt der Farbe das Gewicht dieses Reglers je Bildpunkt, als Grau.
            ''' Nothing in jedem gewoehnlichen Durchlauf; nur der Prozessor liest es.</summary>
            Public Influence As SliderInfluence
        End Class

        ' ── Aufsatzpunkt ─────────────────────────────────────────────────────────

        ''' <summary>Wendet die verschmolzene Kette an. Gibt <paramref name="source"/> unveraendert
        ''' zurueck, wenn nichts zu tun ist - ReplaceBitmap erkennt Referenzgleichheit und disposed
        ''' dann nicht.</summary>
        ''' <param name="measured">Quelle fuer die Filmnegativ-Messung. Die Basis-/Dichtefarbe wird am
        ''' UNVERAENDERTEN Bild gemessen; seit die Umkehr Teil der Kette ist, muss das ausdruecklich
        ''' dasselbe Bitmap sein, das auch in die Kette geht.</param>
        ''' <param name="toneReference">Helligkeit des GANZEN Bildes, nach der Lichter, Tiefen und
        ''' Weiss ihre Kennlinie waehlen. Ungemessen heisst: an <paramref name="source"/> messen.
        ''' Gesetzt nur, wo die Kette auf einem Ausschnitt laeuft (Maskenebene im Rechteck) - dort
        ''' waeren Median und Spitze andere und die Ebene wirkte innen anders als ueber das ganze
        ''' Bild.</param>
        Friend Shared Function ApplyPointOpChain(source As SKBitmap, adj As ImageAdjustments,
                                                 Optional toneReference As ToneReference = Nothing) As SKBitmap
            If source Is Nothing OrElse adj Is Nothing Then Return source
            Dim chain = PerformanceTraceService.Measure("Pixel: build the point chain",
                                                        Function() BuildPointOpChain(adj, source, toneReference))
            If chain.IsIdentity Then Return source
            ' Mit tiefem Bild (Ausgabe in 16 Bit) rechnet der Prozessor: nur dieser Durchlauf
            ' fuehrt es mit, und die Karte legt keine Flaeche mit 16 Bit ganzzahlig an.
            Dim deep = DeepOf(source)
            If deep IsNot Nothing Then
                ' Scheitert der Durchlauf mit dem tiefen Bild (er haelt ein Bild mit 16 Bit mehr),
                ' endet nur das tiefe Bild: darunter rechnet die Kette wie ohne es.
                Try
                    Return RunPointOpChainCore(source, chain, deep)
                Catch ex As Exception
                    DiagnosticLogService.LogException("ImageProcessor.Deep", ex)
                    NoteDeepLost("die Punktkette: " & ex.GetType().Name)
                End Try
            End If
            Dim onGpu = TryRunPointOpChainOnGpu(source, chain)
            If onGpu IsNot Nothing Then Return onGpu
            Return RunPointOpChain(source, chain)
        End Function

        ''' <summary>Rechnet ein neutrales RGB-Gitter mit <paramref name="gridSize"/> Punkten je Achse
        ''' durch die verschmolzene Kette und gibt die Ausgabe in der Reihenfolge einer .cube-Datei
        ''' zurueck (Rot laeuft am schnellsten, je Punkt drei Werte 0 bis 1). Der Weg der LUT, die
        ''' der Dialog "Anpassung speichern" schreibt (CubeLutWriter).
        '''
        ''' GERECHNET WIRD JEDER PUNKT FUER SICH (_pointwiseChain): auf dem Gitter liegen Farben
        ''' nebeneinander, die im Bild nie Nachbarn sind. Lichter und Tiefen wirken deshalb wie auf
        ''' einer glatten Flaeche, und ihre Kennlinie waehlen sie nach <paramref name="toneReference"/>,
        ''' der Helligkeit des Fotos, nicht des Gitters. Ungemessen misst die Kette am Gitter.
        '''
        ''' Eingang und Ausgang laufen ueber das tiefe Bild (16 Bit, ohne Dither): ein Gitterpunkt
        ''' wie 1/32 liegt zwischen zwei Bytewerten, und der Dither des 8-Bit-Bilds waere in der
        ''' Tabelle Rauschen. Auf dem Prozessor, nie auf der Karte: nur dort gilt der Schalter.
        ''' Das Filmnegativ bleibt draussen; es misst seine Grundfarbe am Bild.</summary>
        Friend Shared Function RenderPointOpLutGrid(adj As ImageAdjustments, gridSize As Integer,
                                                    Optional toneReference As ToneReference = Nothing) As Single()
            Dim n = Math.Max(2, Math.Min(256, gridSize))
            Dim table(n * n * n * 3 - 1) As Single
            Dim recipe = If(adj Is Nothing, New ImageAdjustments(), adj.Clone())
            recipe.NegativeEnabled = False
            Dim width = n * n
            Using grid As New SKBitmap(New SKImageInfo(width, n, SKColorType.Rgba8888, SKAlphaType.Premul))
                Dim deep = NewDeepBitmap(width, n, SKAlphaType.Premul)
                If deep Is Nothing Then Throw New InvalidOperationException("kein Speicher fuer das Gitter der LUT")
                Dim bytes(width * n * 4 - 1) As Byte
                Dim deepPixels = deep.GetPixels()
                For b = 0 To n - 1
                    Dim deepRow(width * 4 - 1) As Short
                    For g = 0 To n - 1
                        For r = 0 To n - 1
                            Dim x = g * n + r
                            Dim o = (b * width + x) * 4
                            Dim rv = r / CSng(n - 1), gv = g / CSng(n - 1), bv = b / CSng(n - 1)
                            bytes(o) = CByte(Math.Round(rv * 255.0F))
                            bytes(o + 1) = CByte(Math.Round(gv * 255.0F))
                            bytes(o + 2) = CByte(Math.Round(bv * 255.0F))
                            bytes(o + 3) = 255
                            deepRow(x * 4) = QuantizeDeep(rv)
                            deepRow(x * 4 + 1) = QuantizeDeep(gv)
                            deepRow(x * 4 + 2) = QuantizeDeep(bv)
                            deepRow(x * 4 + 3) = ToDeepShort(65535)
                        Next
                    Next
                    WriteDeepRow(deep, deepPixels, b, deepRow)
                Next
                Marshal.Copy(bytes, 0, grid.GetPixels(), bytes.Length)
                AttachDeep(grid, deep)
                Dim result As SKBitmap = Nothing
                Try
                    Dim chain = BuildPointOpChain(recipe, grid, toneReference)
                    If Not chain.IsIdentity Then
                        Dim previous = _pointwiseChain
                        _pointwiseChain = True
                        Try
                            result = RunPointOpChainCore(grid, chain, DeepOf(grid))
                        Finally
                            _pointwiseChain = previous
                        End Try
                    End If
                    Dim output = If(result, grid)
                    Dim outDeep = DeepOf(output)
                    If outDeep IsNot Nothing Then
                        Dim outPixels = outDeep.GetPixels()
                        Dim row(width * 4 - 1) As Short
                        For b = 0 To n - 1
                            ReadDeepRow(outDeep, outPixels, b, row)
                            For x = 0 To width - 1
                                Dim t = (b * width + x) * 3
                                table(t) = (row(x * 4) And &HFFFF) / 65535.0F
                                table(t + 1) = (row(x * 4 + 1) And &HFFFF) / 65535.0F
                                table(t + 2) = (row(x * 4 + 2) And &HFFFF) / 65535.0F
                            Next
                        Next
                    Else
                        ' Ohne tiefes Ergebnis (kein Speicher dafuer) bleibt das 8-Bit-Bild.
                        Dim outBytes(width * n * 4 - 1) As Byte
                        Marshal.Copy(output.GetPixels(), outBytes, 0, outBytes.Length)
                        Dim swap = output.ColorType = SKColorType.Bgra8888
                        For i = 0 To width * n - 1
                            table(i * 3) = outBytes(i * 4 + If(swap, 2, 0)) / 255.0F
                            table(i * 3 + 1) = outBytes(i * 4 + 1) / 255.0F
                            table(i * 3 + 2) = outBytes(i * 4 + If(swap, 0, 2)) / 255.0F
                        Next
                    End If
                Finally
                    If result IsNot Nothing AndAlso result IsNot grid Then
                        DropDeep(result)
                        result.Dispose()
                    End If
                    DropDeep(grid)
                End Try
            End Using
            Return table
        End Function

        ''' <summary>Baut den Ketten-Zustand. Die Frueh-Ausstiege der Altfunktionen werden hier exakt
        ''' nachgebildet: ein neutraler Regler muss weiterhin GAR NICHTS tun, sonst kostet die Kette
        ''' Zeit, wo heute nur ein If steht.</summary>
        Friend Shared Function BuildPointOpChain(adj As ImageAdjustments,
                                                 Optional measured As SKBitmap = Nothing,
                                                 Optional toneReference As ToneReference = Nothing) As PointOpChain
            Dim chain As New PointOpChain()

            ' --- Filmnegativ: ERSTE Stufe, exakt die Bedingung aus ApplyFilmNegative ---
            ' Die Umkehr steht vor allen Farbanpassungen: Belichtung, Weissabgleich, Kurven und Filter
            ' sollen auf dem fertigen Positiv arbeiten - auf dem Negativ waeren sie seitenverkehrt.
            If adj.NegativeEnabled AndAlso measured IsNot Nothing Then
                Dim stats = ResolveFilmNegativeStats(measured, adj)
                Dim gamma = CSng(Math.Pow(2.0, adj.NegativeGamma / 100.0))
                ' Der Graufarbausgleich auf Rot und Blau, in dieselbe Tabelle gefaltet
                ' (ImageProcessorNegativeBalance). Im Schwarzweiss-Modus bliebe davon nichts uebrig.
                Dim balance As (Red As Double(), Blue As Double())? = Nothing
                If Not adj.NegativeMonochrome Then
                    balance = ResolveFilmNegativeGrayBalance(measured, adj, stats.BaseColor, stats.DensityColor)
                End If
                chain.NegR = BuildPointOpFilmNegativeTable(stats.BaseColor.Red, stats.DensityColor.Red, gamma,
                                                           If(balance.HasValue, balance.Value.Red, Nothing))
                chain.NegG = BuildPointOpFilmNegativeTable(stats.BaseColor.Green, stats.DensityColor.Green, gamma)
                chain.NegB = BuildPointOpFilmNegativeTable(stats.BaseColor.Blue, stats.DensityColor.Blue, gamma,
                                                           If(balance.HasValue, balance.Value.Blue, Nothing))
                chain.NegMonochrome = adj.NegativeMonochrome
                chain.IsIdentity = False
            End If

            ' --- Weissabgleich als Adaption (Modell 2), NACH dem Filmnegativ und VOR der Farbmatrix ---
            ' Reihenfolge wie beim Filmnegativ begruendet: der Weissabgleich gehoert an den Anfang
            ' der Farbbearbeitung, alles danach soll auf dem abgeglichenen Bild arbeiten. Unter
            ' Modell 1 liefert der Bauer Nothing, und die Kette ist dann bitgleich wie bisher.
            chain.WhiteBalanceMatrix = BuildWhiteBalanceMatrix(adj)
            If chain.WhiteBalanceMatrix IsNot Nothing Then
                EnsureGammaTables()
                chain.IsIdentity = False
            End If

            ' --- Farbmatrix: exakt die Bedingung aus ApplyColorAdjustments, nur OHNE Dynamik ---
            ' Dynamik ist keine Matrixstufe mehr (chroma-abhaengig, siehe unten), also nicht mehr hier.
            ' Die Belichtung zaehlt nur, soweit sie nicht schon im Quellbild steckt (ExposureInSource).
            Dim wantsColor = adj.ChainExposure() <> 0 OrElse adj.Temperature <> 0 OrElse adj.Tint <> 0 OrElse
                             (adj.Saturation <> 0 AndAlso Not adj.UsesSaturationBeforeCurve()) OrElse adj.Contrast <> 0 OrElse
                             adj.Brightness <> 0
            ' Kalibrierung wirkt auf die Primaerfarben des ABGEGLICHENEN Bildes, also NACH dem
            ' Weissabgleich und vor der Saettigung. Davor gerechnet traf sie mit einem kraeftigen
            ' Weissabgleich nicht: an 20 Bildern mit einem warmen Preset (2850 K, Toenung -66) und dessen
            ' Kalibrierung, die Matrix direkt auf die Referenz mit Weissabgleich allein gelegt, lag
            ' die Vorhersage danach bei 7,5 dE, davor bei 17,1, ohne Kalibrierung bei 20,5
            ' (kalreihenfolge.py). Ohne Weissabgleich ist die Reihenfolge gleichgueltig.
            '
            ' SIE RECHNET LINEAR, in derselben Matrix wie der Weissabgleich (3x3 ohne Versatz), der
            ' Pixeldurchlauf bleibt also unveraendert schnell. Als Matrix auf gammakodierten Werten
            ' schaukelte sie sich mit den Kurven eines Presets auf: an TEL_0674 mit einem Kanalkurven-Preset Rot
            ' 1,34 statt 1,20 der Buntheit der Referenz, der Farbton 6 statt 3 Grad daneben. Linear
            ' und neu geeicht trifft auch jeder Regler fuer sich besser (BuildCalibrationMatrix).
            Dim kalibrierung = BuildCalibrationMatrix(adj)
            Dim whiteOnly = chain.WhiteBalanceMatrix
            Dim calibrationOnly As Single() = Nothing
            If kalibrierung IsNot Nothing Then
                Dim cal = {kalibrierung(0), kalibrierung(1), kalibrierung(2),
                           kalibrierung(5), kalibrierung(6), kalibrierung(7),
                           kalibrierung(10), kalibrierung(11), kalibrierung(12)}
                calibrationOnly = cal
                Dim w = chain.WhiteBalanceMatrix
                If w IsNot Nothing Then
                    ' Kalibrierung mal Weissabgleich: auf den Bildpunkt wirkt zuerst der Weissabgleich.
                    Dim combined(8) As Single
                    For i = 0 To 2
                        For j = 0 To 2
                            combined(i * 3 + j) = cal(i * 3) * w(j) + cal(i * 3 + 1) * w(3 + j) + cal(i * 3 + 2) * w(6 + j)
                        Next
                    Next
                    cal = combined
                End If
                chain.WhiteBalanceMatrix = cal
                chain.IsIdentity = False
                EnsureGammaTables()
            End If
            If chain.WhiteBalanceMatrix IsNot Nothing AndAlso WhiteBalanceOnRamp(adj) Then
                BuildWhiteBalanceRamp(chain, adj)
                AttachProfileCube(chain, adj, whiteOnly, calibrationOnly)
            End If
            ' Nach Weissabgleich und Kalibrierung, vor allem anderen: die Saettigung der Fassung 1.
            If adj.UsesSaturationBeforeCurve() Then
                chain.SaturationFactor = SaturationFactorOf(adj)
                EnsureGammaTables()
                EnsureSaturationTables()
                chain.IsIdentity = False
            End If
            If wantsColor Then
                chain.ColorMatrix = BuildPointOpColorMatrix(adj)
                chain.IsIdentity = False
            End If

            ' --- Dynamik (Vibrance): eigene, chroma-gewichtete Stufe im HSL-Raum ---
            ' Laeuft NACH der Saettigungsmatrix: eine per Saettigung=-100 auf Grau gezogene Flaeche hat
            ' dann sat=0 und bleibt grau, egal wie hoch die Dynamik steht - genau das Verhalten, das
            ' die flache Alt-Fusion (Dynamik einfach zu sat addiert) verhinderte.
            If adj.Vibrance <> 0 Then
                chain.Vibrance = MeasuredVibrance(adj.Vibrance)
                chain.VibranceExponential = adj.Vibrance < 0
                If adj.Vibrance > 0 Then
                    chain.VibranceByHue = MeasuredVibranceByHue(adj.Vibrance)
                    ' Die gehaltene Leuchtdichte rechnet linear (siehe die Pixelschleife).
                    EnsureGammaTables()
                End If
                chain.IsIdentity = False
            End If

            ' --- Skalarkette: Tonwertkurve und Kurven in EINER Tabelle ---
            ' Die Bedingungen bleiben getrennt (wie die Frueh-Ausstiege der Altfunktionen), die
            ' AUSWERTUNG wird verschmolzen: v durchlaeuft beide Formeln stetig, ohne Zwischenrundung.
            ' Genau hier verschwindet eine der 8-Bit-Stufen.
            ' Der Kontrast gehoert zu den Zonen (gemessene Kennlinie, farbtonerhaltend) und nicht
            ' zur Tonwertkurve.
            ' Der Vorgriff auf den Neuaufbau aus der RAW-Stufe ist eine eigene, erste Stufe.
            chain.RawStageTone = BuildRawStageToneTable(adj)
            If chain.RawStageTone IsNot Nothing Then
                chain.RawStageShadowSaturation = adj.ShadowSaturationInSource
                chain.RawStageInProPhoto = RawDecodeService.WideToneStage
                chain.RawStageJointTables = If(chain.RawStageInProPhoto, BuildRawStageJoint(adj), Nothing)
                EnsureGammaTables()
                chain.IsIdentity = False
            End If
            Dim wantsTone = (adj.ChainExposure() <> 0 AndAlso Not adj.ChainExposureInRawStage()) OrElse adj.Brightness <> 0
            Dim wantsTonal = adj.Highlights <> 0 OrElse adj.ShadowsLevel <> 0 OrElse
                             adj.Whites <> 0 OrElse adj.Blacks <> 0 OrElse adj.Contrast <> 0 OrElse
                             adj.MidtonesStops() <> 0.0
            ' RGB-Kurve und Kanalkurven kommen in DIESELBE Tabelle. Heute steht dort
            ' redLut(rgbLut(i)) - eine DOPPELTE Byte-Rundung, die schlimmste Stelle der ganzen
            ' Kette. Stetig verkettet verschwindet sie ersatzlos.
            Dim wantsRgbCurve = Not ImageAdjustments.IsIdentityCurve(adj.CurveRgbPoints)
            Dim wantsChannelCurves = Not ImageAdjustments.IsIdentityCurve(adj.CurveRedPoints) OrElse
                                     Not ImageAdjustments.IsIdentityCurve(adj.CurveGreenPoints) OrElse
                                     Not ImageAdjustments.IsIdentityCurve(adj.CurveBluePoints)

            If wantsTone OrElse wantsTonal OrElse wantsRgbCurve OrElse wantsChannelCurves Then
                ' Die Kanaele trennen sich erst bei den Kanalkurven - vorher ist die Kette identisch,
                ' deshalb wird der gemeinsame Teil nur EINMAL gerechnet.
                ' Lichter/Tiefen/Weiss/Schwarz wirken FARBTONERHALTEND, nicht je Kanal: je Kanal
                ' rueckte der mittlere Kanal dorthin, wo die Kennlinie flach wird, und ein Orange
                ' kippte bei Lichter -100 / Tiefen +100 ins Gelbgraue (Forum pixls.us, 2026-10-07).
                ' Dafuer muss die Kette an dieser Stelle aufgetrennt werden (ApplyToneZones).
                ' Punkt- und Kanalkurven rechnen im Raum der Referenz: ProPhoto-Primaerfarben mit
                ' sRGB-Gammakurve (CurvesInMelissa). Die Tonwertkurve davor bleibt im sRGB-Gamma, die
                ' Kette wird dafuer auch ohne Tonregler aufgetrennt.
                Dim curvesInMelissa = wantsRgbCurve OrElse wantsChannelCurves
                ' Die Belichtung an fertigen Bildern in der Fassung 1 rechnet farbtonerhaltend und
                ' braucht dafuer die eigene Stufe ToneBefore, auch ohne Tonregler und Kurven.
                Dim exposureShift = wantsTone AndAlso adj.UsesExposureShapeVersion1()
                If wantsTonal OrElse curvesInMelissa OrElse exposureShift Then
                    If wantsTone Then chain.ToneBefore = BuildPointOpScalarTable(adj, True, False)
                    If exposureShift Then
                        chain.ToneBeforeByExtremes = True
                        EnsureGammaTables()
                    End If
                    If wantsTonal Then
                        ' Lichter und Tiefen haengen an der Helligkeit des ganzen Bildes, Weiss an
                        ' seiner Spitze (ToneReference). Gemessen VOR der Kette, dann durch die
                        ' Tonwertkurve davor geschickt: Belichtung verschiebt sie mit. Bei einem
                        ' Filmnegativ wird das Positiv gemessen, das bei den Tonzonen ankommt.
                        Dim reference As ToneReference = Nothing
                        If adj.ReadsImageStatistics() Then
                            reference = If(toneReference.IsMeasured, toneReference,
                                           MeasureToneReference(measured, chain))
                            Dim moved As Func(Of Double, Double) = Nothing
                            If reference.IsMeasured AndAlso (chain.ToneBefore IsNot Nothing OrElse chain.RawStageTone IsNot Nothing) Then
                                ' Durch beide Stufen davor: den Vorgriff auf die RAW-Stufe (an Grau
                                ' wirkt er wie je Kanal) und die Tonwertkurve.
                                Dim toneBefore = chain.ToneBefore
                                Dim rawStage = chain.RawStageTone
                                moved = Function(l As Double) As Double
                                            Dim v = CSng(LightnessToGrayV(l))
                                            If rawStage IsNot Nothing Then v = SampleTable(rawStage, v)
                                            If toneBefore IsNot Nothing Then v = SampleTable(toneBefore, v)
                                            Return GrayVToLightness(v)
                                        End Function
                                reference.MedianL = moved(reference.MedianL)
                                reference.TopL = moved(reference.TopL)
                                ' Der Anteil heller Bildpunkte wandert ebenso mit: gezaehlt wird, was
                                ' NACH der Stufe ueber der Grenze liegt.
                                reference.BrightShare = reference.ShareAboveAfter(moved, ToneSliderCurves.BrightShareLimitL)
                            End If
                            ' Ebenso das ganze Histogramm, nach dem Lichter und Tiefen ihre Kurven waehlen.
                            If reference.IsMeasured AndAlso (adj.Highlights <> 0 OrElse adj.ShadowsLevel <> 0) Then
                                reference.PrepareShapeCurves(moved, adj.HighlightsShapeVersion, adj.HighlightsTopEnd())
                            End If
                        End If
                        ' Lichter und Tiefen in eine eigene Tabelle, die an der Basisschicht
                        ' ausgewertet wird; Kontrast, Weiss und Schwarz bleiben am Bildpunkt. So
                        ' rechnet die Referenz (Messung in RAW_UND_FARBE.md, Grundton).
                        If adj.UsesLocalToneZones() Then
                            EnsureGammaTables()
                            chain.LocalToneZones = BuildToneZoneTable(adj, reference, ToneZonePart.Local)
                            chain.LocalDetailGain = BuildLocalDetailTable(adj, True)
                            chain.LocalColorGain = AddLiftChroma(BuildLocalDetailTable(adj, False), adj, reference)
                            chain.LocalHighlightShift = BuildLocalHighlightShift(adj, reference)
                            chain.LocalHighlightChromaVersion = adj.HighlightsChromaVersion
                            BuildShadowsGainTables(adj, chain)
                            BuildMidtonesTables(adj, chain, reference)
                            ' Die Tabelle am Bildpunkt ist die gemeinsame monotone Tabelle aller fuenf
                            ' Regler MINUS dem oertlichen Hub. Wo Basis und Bildpunkt gleich sind (glatte
                            ' Flaeche, Verlauf), kommt so genau die gemeinsame Tabelle heraus, samt
                            ' deren Schutz gegen Tonumkehr. Zwei fuer sich monotone Teile waeren
                            ' zusammen nicht monoton: Weiss -100 und Lichter -100 flachen beide die
                            ' Lichter ab.
                            Dim combined = BuildToneZoneTable(adj, reference)
                            For i = 0 To combined.Length - 1
                                combined(i) -= chain.LocalToneZones(i) - i / CSng(PointOpTableSize - 1)
                            Next
                            chain.ToneZones = combined
                        Else
                            chain.ToneZones = BuildToneZoneTable(adj, reference)
                        End If
                        chain.ToneChroma = BuildToneChromaTable(adj)
                    End If
                End If
                If curvesInMelissa Then
                    chain.CurvesInMelissa = True
                    EnsureGammaTables()
                End If
                Dim common = BuildPointOpScalarTable(adj, wantsTone AndAlso Not wantsTonal AndAlso Not curvesInMelissa AndAlso Not exposureShift, wantsRgbCurve)
                If curvesInMelissa AndAlso wantsRgbCurve Then
                    ' Die Hauptkurve (Punktkurve samt gefalteter parametrischer) laeuft nach der
                    ' RGBTone-Regel (MelissaMaster), die Kanalkurven danach je Kanal auf dem Ergebnis.
                    chain.MelissaMaster = common
                    common = BuildPointOpScalarTable(adj, False, False)
                End If
                If wantsChannelCurves Then
                    chain.ScalarR = ChainCurveOntoTable(common, adj.CurveRedPoints)
                    chain.ScalarG = ChainCurveOntoTable(common, adj.CurveGreenPoints)
                    chain.ScalarB = ChainCurveOntoTable(common, adj.CurveBluePoints)
                Else
                    chain.ScalarR = common
                    chain.ScalarG = common
                    chain.ScalarB = common
                End If
                chain.IsIdentity = False
            End If

            ' --- Luminanzkurve (kanaluebergreifend, HSL-Roundtrip) ---
            ' Bleibt eine eigene Stufe: sie wirkt auf L, nicht auf die Kanaele, und laesst sich deshalb
            ' nicht in die Skalartabelle falten. Stetig ausgewertet statt aus einer 256er-Bytetabelle.
            If Not ImageAdjustments.IsIdentityCurve(adj.CurveLuminancePoints) Then
                Dim points = ParseCurvePoints(adj.CurveLuminancePoints)
                Dim table = New Single(PointOpTableSize - 1) {}
                For i = 0 To PointOpTableSize - 1
                    Dim v = i / CSng(PointOpTableSize - 1)
                    table(i) = Clamp(CSng(EvaluateCurveSpline(points, v * 255.0) / 255.0), 0.0F, 1.0F)
                Next
                chain.LuminanceCurve = table
                chain.IsIdentity = False
            End If

            ' --- HSL-Baender: exakt die Bedingung aus ApplyHsl ---
            If adj.HasHslChanges() Then
                ' Der Messversuch im ProPhoto-HSV hat eigene Staerken und nimmt die Reglerwerte roh.
                chain.Hsl = If(MixerInProPhoto, adj, ReferenceHslLuminance(adj))
                If MixerInProPhoto Then
                    chain.HslReference = ReferenceHslLuminance(adj)
                    chain.HslDownReference = BuildHslDownReference(adj)
                End If
                chain.IsIdentity = False
            End If

            ' --- Punktfarbe: direkt nach dem Farbmischer, wie beim Referenzprogramm ---
            Dim pointColors = PointColorMath.Prepare(adj.PointColors)
            If pointColors IsNot Nothing Then
                chain.PointColors = pointColors
                chain.IsIdentity = False
            End If

            If adj.CalibrationShadowTint <> 0 Then
                Dim tint = ShadowTintResponse(adj.CalibrationShadowTint)
                chain.ShadowTint = 100.0F * tint
                chain.ShadowTintDark = ShadowTintDarkening * Math.Abs(tint) + ShadowTintDarkeningMagenta * tint
                chain.IsIdentity = False
            End If

            ' --- Farbgradierung (frueher Split-Toning) ---
            ' Jede Zone einzeln pruefen: sonst faellt eine reine Mitten- oder Global-Toenung durch das
            ' Gitter und die Stufe wird uebersprungen, obwohl sie etwas zu tun haette.
            Dim hasShadow = adj.ColorGradeShadowSaturation <> 0
            Dim hasHighlight = adj.ColorGradeHighlightSaturation <> 0
            Dim hasMidtone = adj.ColorGradeMidtoneSaturation <> 0
            Dim hasGlobal = adj.ColorGradeGlobalSaturation <> 0
            Dim hasLuminance = adj.ColorGradeShadowLuminance <> 0 OrElse adj.ColorGradeMidtoneLuminance <> 0 OrElse
                               adj.ColorGradeHighlightLuminance <> 0 OrElse adj.ColorGradeGlobalLuminance <> 0
            If hasShadow OrElse hasHighlight OrElse hasMidtone OrElse hasGlobal OrElse hasLuminance Then
                chain.SplitToning = adj
                ' Ueberblendung, Balance und die Helligkeit der Zonen stecken in den Tabellen.
                BuildColorGradeTables(adj, chain)
                chain.SplitOffsets = New Single(11) {}
                GradeVector(If(hasShadow, adj.ColorGradeShadowHue, 0), If(hasShadow, adj.ColorGradeShadowSaturation, 0), chain.SplitOffsets, 0)
                GradeVector(If(hasMidtone, adj.ColorGradeMidtoneHue, 0), If(hasMidtone, adj.ColorGradeMidtoneSaturation, 0), chain.SplitOffsets, 3)
                GradeVector(If(hasHighlight, adj.ColorGradeHighlightHue, 0), If(hasHighlight, adj.ColorGradeHighlightSaturation, 0), chain.SplitOffsets, 6)
                GradeVector(If(hasGlobal, adj.ColorGradeGlobalHue, 0), If(hasGlobal, adj.ColorGradeGlobalSaturation, 0), chain.SplitOffsets, 9)
                ' Tiefen und Lichter toenen bei der Referenz ohne Helligkeitsversatz (gemessen an
                ' gg-tiefen/lichter-h30/h210: dL unter 0,7 in jeder Zone, global und Mitten dagegen bis
                ' 2,5); der Farbtonanteil dY gilt deshalb nur fuer Mitten und Global.
                chain.SplitOffsets(0) = 0.0F
                chain.SplitOffsets(6) = 0.0F
                chain.IsIdentity = False
            End If

            ' --- Preset-Farbmatrix: exakt die Bedingungen aus ApplyFilterPreset ---
            ' "weich" liefert bewusst KEINE Matrix (es ist ein Weichzeichner) und bleibt draussen.
            Dim presetStrength = Clamp(adj.FilterStrength / 100.0F, 0, 1)
            If presetStrength > 0 AndAlso Not String.IsNullOrWhiteSpace(adj.FilterPreset) AndAlso
               Not String.Equals(adj.FilterPreset, "Keine", StringComparison.OrdinalIgnoreCase) Then
                ' Ein Schwarzweiß-Look traegt seinen eigenen Namen im Filterplatz, rechnet aber die
                ' Matrix von S/W, und zwar immer voll: seine Staerke mischt nur die Regler, die der
                ' Look gesetzt hat. Halb umgewandelt waere er bloss ein blasses Farbbild.
                Dim monochromeLook = ImageAdjustments.IsMonochromeLook(adj.FilterPreset)
                Dim m = BuildFilterPresetMatrix(If(monochromeLook, "S/W", adj.FilterPreset))
                If m IsNot Nothing Then
                    chain.PresetMatrix = m
                    ' Die Altstufe blendet mit einem BYTE-Alpha ueber - der Wert wird hier genauso
                    ' quantisiert, sonst weicht die Staerke um bis zu 1/255 ab.
                    chain.PresetStrength = If(monochromeLook, 1.0F, ClampToByte(255 * presetStrength) / 255.0F)
                    chain.IsIdentity = False
                    ' Ein S/W-Look rechnet jede Farbe auf Grau, auch die der Farbgradierung davor.
                    ' Die Tonung wandert deshalb hinter die Matrix; alles andere zwischen beiden
                    ' Stufen (Kanalmixer, Verlaufsumsetzung, Schattentoenung) bleibt, wo es ist,
                    ' und wirkt aufs Graubild wie bisher.
                    chain.ToneAfterPreset = chain.SplitToning IsNot Nothing AndAlso IsGrayMatrix(m)
                End If
            End If

            ' --- Cube-LUT: exakt die Bedingungen aus ApplyCubeLut ---
            Dim lutStrength = Clamp(adj.LutStrength / 100.0F, 0, 1)
            If lutStrength > 0 AndAlso Not String.IsNullOrWhiteSpace(adj.LutPath) AndAlso RecipeReferences.Allows(adj.LutPath) Then
                Dim lut = LoadCubeLut(adj.LutPath)
                If lut IsNot Nothing Then
                    chain.CubeTable = lut.Table
                    chain.CubeSize = lut.Size
                    chain.CubeStrength = lutStrength
                    chain.IsIdentity = False
                End If
            End If

            BuildExtraCorrections(adj, chain)
            ' Der Restore der Tonstufe in Fassung 1 liest die geglaettete Umgebung, nur wo die
            ' Tonstufe rechnet.
            chain.ToneRestoreFromSurround = chain.ScalarR IsNot Nothing AndAlso adj.ToneRestoreReadsSurround()
            ' Die Basis fuer die Umgebung rechnet mit den Gammatabellen. Bisher entstand sie nur
            ' zusammen mit den oertlichen Tonzonen, die die Tabellen selbst anlegen.
            If chain.ToneRestoreFromSurround Then EnsureGammaTables()
            Return chain
        End Function

        ''' <summary>Die weiteren Korrekturen (Kanalmixer, Verlaufsumsetzung, Tontrennung,
        ''' Schwellenwert). Jede nur, wenn sie vom Werkszustand
        ''' abweicht - ein neutraler Regler kostet keine Zeit.</summary>
        Private Shared Sub BuildExtraCorrections(adj As ImageAdjustments, chain As PointOpChain)
            If adj.HasChannelMixerChanges() Then
                If adj.ChannelMixerMonochrome Then
                    Dim row = {adj.ChannelMixerGrayRed / 100.0F, adj.ChannelMixerGrayGreen / 100.0F,
                               adj.ChannelMixerGrayBlue / 100.0F, adj.ChannelMixerGrayConstant / 100.0F}
                    chain.Mixer = row.Concat(row).Concat(row).ToArray()
                Else
                    chain.Mixer = {adj.ChannelMixerRedRed / 100.0F, adj.ChannelMixerRedGreen / 100.0F, adj.ChannelMixerRedBlue / 100.0F, adj.ChannelMixerRedConstant / 100.0F,
                                   adj.ChannelMixerGreenRed / 100.0F, adj.ChannelMixerGreenGreen / 100.0F, adj.ChannelMixerGreenBlue / 100.0F, adj.ChannelMixerGreenConstant / 100.0F,
                                   adj.ChannelMixerBlueRed / 100.0F, adj.ChannelMixerBlueGreen / 100.0F, adj.ChannelMixerBlueBlue / 100.0F, adj.ChannelMixerBlueConstant / 100.0F}
                End If
                chain.IsIdentity = False
            End If

            If adj.GradientMapAmount > 0 Then
                Dim s = ParseColor(adj.GradientMapShadowColor, SKColors.Black)
                Dim h = ParseColor(adj.GradientMapHighlightColor, SKColors.White)
                chain.MapShadow = {s.Red / 255.0F, s.Green / 255.0F, s.Blue / 255.0F}
                chain.MapHighlight = {h.Red / 255.0F, h.Green / 255.0F, h.Blue / 255.0F}
                chain.MapAmount = Clamp(adj.GradientMapAmount / 100.0F, 0.0F, 1.0F)
                chain.IsIdentity = False
            End If

            If adj.PosterizeLevels >= 2 Then
                chain.PosterizeLevels = CInt(Math.Min(64.0F, Math.Round(adj.PosterizeLevels)))
                chain.IsIdentity = False
            End If

            If adj.ThresholdLevel >= 1 Then
                chain.ThresholdLevel = CInt(Math.Min(255.0F, Math.Round(adj.ThresholdLevel)))
                chain.IsIdentity = False
            End If
        End Sub

        ''' <summary>Filmnegativ-Tonwertkurve eines Kanals als stetige Tabelle - wortgleich zu
        ''' BuildFilmNegativeLut, nur an 4097 statt 256 Stuetzstellen und ohne Byte-Rundung. Diese
        ''' Stufe streckt den Tonwertumfang am aggressivsten und rundete bisher als ERSTE, also bevor
        ''' Belichtung und Kurven ueberhaupt greifen konnten.
        '''
        ''' Basis, Dichtepunkt und Bildpunkt werden vor dem Logarithmus von sRGB in lineares Licht
        ''' gewandelt, die Dichte ist dann die echte Durchlaessigkeit des Films. Auf den kodierten
        ''' Werten stimmte sie im linearen Fuss der sRGB-Kurve nicht, und genau dort liegt der
        ''' Blaukanal eines Farbnegativs in den dichten Stellen. Das Ergebnis ist die normierte Dichte.
        '''
        ''' <paramref name="grayBalance"/> (nur Rot und Blau): die Kurve des
        ''' Graufarbausgleichs auf die normierte Dichte, VOR der Gradation, die auf alle Kanaele
        ''' gleich wirkt.</summary>
        Private Shared Function BuildPointOpFilmNegativeTable(baseValue As Byte, densityValue As Byte,
                                                              gamma As Single,
                                                              Optional grayBalance As Double() = Nothing) As Single()
            Dim baseLevel = Math.Max(2.0, CDbl(baseValue))
            Dim densityLevel = Math.Min(Math.Max(1.0, CDbl(densityValue)), baseLevel - 1.0)
            Dim invGamma = 1.0 / Math.Max(0.05, CDbl(gamma))

            Dim table = New Single(PointOpTableSize - 1) {}
            Dim baseLinear = SrgbToLinear(baseLevel / 255.0)
            Dim densityLinear = SrgbToLinear(densityLevel / 255.0)
            Dim linearSpan = Math.Log(baseLinear / densityLinear)
            ' Untergrenze fuer den Logarithmus: weit unter jeder Stufe, die ein Bild traegt.
            Const floor As Double = 0.000001
            For i = 0 To PointOpTableSize - 1
                Dim level = Math.Max(floor, SrgbToLinear(i / CDbl(PointOpTableSize - 1)))
                Dim t = Clamp(CSng(Math.Log(baseLinear / level) / linearSpan), 0.0F, 1.0F)
                If grayBalance IsNot Nothing Then
                    t = Clamp(CSng(EvaluateGrayBalanceCurve(grayBalance, t)), 0.0F, 1.0F)
                End If
                table(i) = Clamp(CSng(Math.Pow(t, invGamma)), 0.0F, 1.0F)
            Next
            Return table
        End Function

        ' ── Vorberechnung ────────────────────────────────────────────────────────

        ''' <summary>Matrix der KAMERAKALIBRIERUNG. Jede Primaerfarbe wird um die Grauachse gedreht
        ''' (Farbton) und in ihrem Abstand davon skaliert (Saettigung); die gedrehten Primaerfarben
        ''' bilden die Spalten der Matrix.
        ''' Die Drehung um die Grauachse haelt Neutralgrau neutral - eine naive Kanalvertauschung
        ''' wuerde dagegen jedes Grau einfaerben.
        ''' Nothing, wenn alle sechs Regler auf 0 stehen (kein Rechenaufwand im Normalfall).</summary>
        ' SCHATTENTOENUNG nach der Referenz (geeicht 2026-10-25 an 57 Bildern, Reglereichung mit
        ' kal-schattentoenung+-50). Sie wirkt dort ueber das GANZE Bild, am staerksten bei L 10 bis 20
        ' und zu den Lichtern hin auslaufend, und laesst die Helligkeit stehen. Die Vorgaengerin wirkte
        ' nur unter der Bildmitte, in den tiefsten Schatten doppelt so stark und drehte Rot- und
        ' Hauttoene dort sechsmal so weit (Farbton der Rottoene +35,7 Grad gegen +5,6 bei -50).
        ' Die Helligkeit laesst sie dort aber NICHT stehen (nachgemessen 2026-10-28 an 20 Bildern
        ' bei +-50 und +-100, schattentoenung_modell.py): beide Richtungen dunkeln mit demselben
        ' Gewicht ab, Magenta etwas mehr (bei +100 rund 3,4 L in den Tiefen, bei -100 rund 1,1),
        ' und die Wirkung waechst flacher als linear (bei 100 nicht doppelt so stark wie bei 50).
        Private Const ShadowTintStrength As Single = 0.062F
        Private Const ShadowTintExponent As Double = 0.81
        Private Const ShadowTintScale As Single = 0.95F
        Private Const ShadowTintDarkening As Single = 0.42F
        Private Const ShadowTintDarkeningMagenta As Single = 0.044F
        Private Const ShadowTintRed As Single = 0.7F
        Private Const ShadowTintBlue As Single = 0.483F
        Private Shared ReadOnly ShadowTintLevels As Single() = {0.0F, 0.05F, 0.15F, 0.27F, 0.42F, 0.6F, 0.85F, 1.0F}
        Private Shared ReadOnly ShadowTintWeights As Single() = {0.217F, 0.483F, 1.0F, 0.977F, 0.828F, 0.51F, 0.229F, 0.038F}

        ''' <summary>Dieselben Zahlen fuer den Shader der Punktkette.</summary>
        Private Shared Function ShadowTintParameters() As (Strength As Single, Red As Single, Blue As Single, Weights As Single())
            Return (ShadowTintStrength, ShadowTintRed, ShadowTintBlue, ShadowTintWeights)
        End Function

        ''' <summary>Wirksame Staerke der Schattentoenung (-0,95 bis 0,95) zum Reglerwert (-100 bis 100).</summary>
        Private Shared Function ShadowTintResponse(slider As Single) As Single
            Dim magnitude = ShadowTintScale * CSng(Math.Pow(Math.Abs(slider) / 100.0, ShadowTintExponent))
            Return If(slider < 0, -magnitude, magnitude)
        End Function

        ''' <summary>Gewicht der Schattentoenung ueber der Helligkeit (Rec.601, 0 bis 1).</summary>
        Private Shared Function ShadowTintWeight(brightness As Single) As Single
            If brightness <= ShadowTintLevels(0) Then Return ShadowTintWeights(0)
            For i = 1 To ShadowTintLevels.Length - 1
                If brightness <= ShadowTintLevels(i) Then
                    Dim t = (brightness - ShadowTintLevels(i - 1)) / (ShadowTintLevels(i) - ShadowTintLevels(i - 1))
                    Return ShadowTintWeights(i - 1) + (ShadowTintWeights(i) - ShadowTintWeights(i - 1)) * t
                End If
            Next
            Return ShadowTintWeights(ShadowTintWeights.Length - 1)
        End Function

        ''' <summary>Wie weit der Saettigungs-Restore der Tiefen greifen darf: 1, solange die Kurven den
        ''' Farbton um hoechstens 30 Grad gedreht haben, auslaufend bis 0 bei 60 Grad.
        '''
        ''' Der Restore setzt die Saettigung von VOR der Tonstufe auf den Farbton von DANACH. Das ist
        ''' richtig, wenn die Kurven die Tiefen nur anheben (der Farbton bleibt, die Buntheit fiel mit
        ''' der Steigung). Es ist falsch, wenn Kanalkurven die Farbe ueber Grau hinweg drehen: am Rand
        ''' eines roten Scheinwerfers unter einer Teal-Tiefenkurve wurde ein fast grauer Punkt je nach
        ''' Rauschen satt rot oder satt teal, und es entstand eine harte, zackige Kante, wo die
        ''' Referenz weich verlaeuft. Gemessen wird in Gegenfarben (Rot gegen Gruen-Blau, Gruen gegen
        ''' Blau), ohne Winkelfunktion; ohne Buntheit danach gibt es keinen Farbton und kein Restore.
        ''' Derselbe Ausdruck steht im Shader der Punktkette (restoreHueGate).</summary>
        Private Shared Function RestoreHueGate(r0 As Single, g0 As Single, b0 As Single,
                                               r1 As Single, g1 As Single, b1 As Single) As Double
            Dim a0 = r0 - 0.5 * (g0 + b0), c0 = 0.8660254 * (g0 - b0)
            Dim a1 = r1 - 0.5 * (g1 + b1), c1 = 0.8660254 * (g1 - b1)
            Dim lengths = Math.Sqrt((a0 * a0 + c0 * c0) * (a1 * a1 + c1 * c1))
            If lengths < 0.0000001 Then Return 0.0
            Dim t = ((a0 * a1 + c0 * c1) / lengths - 0.5) / (0.8660254 - 0.5)
            If t <= 0.0 Then Return 0.0
            If t >= 1.0 Then Return 1.0
            Return t * t * (3.0 - 2.0 * t)
        End Function

        ''' <summary>DIE KALIBRIERUNG JE PRIMAERFARBE, in dieser Folge: Rot Farbton (Grad bei 100), Rot
        ''' Saettigung nach oben und nach unten (k in e^(k Wert/100)), dann Gruen und Blau ebenso. Fest
        ''' (Werte der Modelle des Weissabgleichs); die Reglereichung setzt eigene Zahlen nur ueber
        ''' CalibrationGainsOverride.
        '''
        ''' Angepasst 2026-10-28 an 20 Bildern, Einzelregler bei +-50 und +-100, direkt an den
        ''' Referenzbildern (Diagnostics/Reglereichung/kalmodell.py): das Nullbild der Referenz
        ''' linearisiert, mit der Matrix multipliziert und gegen ihre Kalibrierungsstellung gemessen.
        ''' Drei Primaerfarben fast gleich: 27 bis 30 Grad, nach oben k 1,3 bis 1,4, nach unten 1.</summary>
        Private Shared ReadOnly CalibrationGains As Single() = {29.0F, 1.32F, 1.0F, 27.0F, 1.3F, 1.0F, 30.0F, 1.38F, 0.98F}

        ''' <summary>Dieselben Zahlen fuer die Matrix auf der Rampe vor der ACR3-Kurve (Weissabgleich ab
        ''' Modell 4 bei RAW, WhiteBalanceOnRamp), ebenso angepasst (kalmodell.py mit
        ''' KALMODELL_RAMPE=1). Rot und Gruen saettigen dort nach oben staerker, Blau schwaecher; die
        ''' Kalibrierung eines warmen Presets ohne Schattentoenung trifft damit 5,20 statt 5,72 dE.</summary>
        Private Shared ReadOnly CalibrationGainsOnRamp As Single() = {29.0F, 1.48F, 1.03F, 28.0F, 1.45F, 1.03F, 30.0F, 1.13F, 0.97F}

        ''' MESSSCHALTER (REGLER_KAL_GAINS): eigene Zahlen fuer beide Wege statt der festen, nur fuer
        ''' die Reglereichung; ab Werk Nothing. Die Zahlen gehoeren zu den Modellen des Weissabgleichs
        ''' und sind deshalb fest.
        Friend Shared CalibrationGainsOverride As Single() = Nothing

        ''' <summary>Die Kalibrierung als EINE lineare Matrix auf sRGB, oder Nothing.
        '''
        ''' Wie die Referenz verschiebt sie die Primaerfarben eines weiten Farbraums und skaliert die
        ''' Spalten so, dass Weiss weiss bleibt: hier lineares ProPhoto als Stellvertreter der
        ''' Kameraprimaerfarben, jede Primaerfarbe um die Grauachse gedreht, ihr Abstand von der
        ''' Grauachse mal e^(k Wert/100), dann die Spalten mal s mit P s = (1,1,1), hin und zurueck ueber
        ''' dieselbe Matrix wie die Kurven (ApplyCurvesInMelissa).
        '''
        ''' Vorher drehte und saettigte jede Primaerfarbe in linearem sRGB mit eigener, zeilennormierter
        ''' Matrix, nacheinander. Einzeln trafen die Regler damit leidlich, zusammen gar nicht: die
        ''' Kalibrierung eines warmen Presets (Rot +100/+45, Gruen -62/-33, Blau -62/-100) lag 17,1 dE neben der
        ''' Referenz bei 16,7 Wirkung, die Blau-Saettigung wirkte nur auf Blau statt vor allem Gelb und
        ''' Gruen zu entfaerben. Mit diesem Modell 5,7; die Einzelregler bei +-100 im Mittel 3,3 statt
        ''' 5,0 (alles in der Naeherung von kalmodell.py, ohne Tonkurve).</summary>
        Private Shared Function BuildCalibrationMatrix(adj As ImageAdjustments) As Single()
            If adj.CalibrationRedHue = 0 AndAlso adj.CalibrationRedSaturation = 0 AndAlso
               adj.CalibrationGreenHue = 0 AndAlso adj.CalibrationGreenSaturation = 0 AndAlso
               adj.CalibrationBlueHue = 0 AndAlso adj.CalibrationBlueSaturation = 0 Then Return Nothing

            Dim gains = If(CalibrationGainsOverride, If(WhiteBalanceOnRamp(adj), CalibrationGainsOnRamp, CalibrationGains))
            Dim hueValues = {adj.CalibrationRedHue, adj.CalibrationGreenHue, adj.CalibrationBlueHue}
            Dim saturationValues = {adj.CalibrationRedSaturation, adj.CalibrationGreenSaturation, adj.CalibrationBlueSaturation}
            ' Spalten der verschobenen Primaerfarben, zeilenweise abgelegt: primaries(Zeile * 3 + Spalte).
            Dim primaries(8) As Double
            For p = 0 To 2
                ' Drehung um die Grauachse (1,1,1)/sqrt(3), Standardform, angewandt auf den Einheitsvektor.
                Dim angle = hueValues(p) / 100.0 * gains(p * 3) * Math.PI / 180.0
                Dim c = Math.Cos(angle), sn = Math.Sin(angle)
                Dim k = (1.0 - c) / 3.0
                Dim w = Math.Sqrt(1.0 / 3.0) * sn
                Dim m = {c + k, k - w, k + w, k + w, c + k, k - w, k - w, k + w, c + k}
                Dim q = {m(p), m(3 + p), m(6 + p)}
                Dim factor = Math.Exp(saturationValues(p) / 100.0 * If(saturationValues(p) >= 0, gains(p * 3 + 1), gains(p * 3 + 2)))
                Dim mean = (q(0) + q(1) + q(2)) / 3.0
                For row = 0 To 2
                    primaries(row * 3 + p) = mean + (q(row) - mean) * factor
                Next
            Next
            ' Spalten skalieren: P s = (1,1,1), damit Weiss weiss bleibt.
            Dim inv = Invert3(primaries)
            If inv Is Nothing Then Return Nothing
            Dim sc = {inv(0) + inv(1) + inv(2), inv(3) + inv(4) + inv(5), inv(6) + inv(7) + inv(8)}
            Dim scaled(8) As Double
            For i = 0 To 2
                For j = 0 To 2
                    scaled(i * 3 + j) = primaries(i * 3 + j) * sc(j)
                Next
            Next
            Dim toProPhoto = {0.529214, 0.330063, 0.140723, 0.098324, 0.873625, 0.028051, 0.016879, 0.117714, 0.865407}
            Dim toSrgb = {2.034515, -0.727257, -0.307258, -0.228704, 1.23143, -0.002726, -0.008573, -0.153316, 1.161889}
            Dim t = Multiply3(toSrgb, Multiply3(scaled, toProPhoto))
            Return New Single() {
                CSng(t(0)), CSng(t(1)), CSng(t(2)), 0, 0,
                CSng(t(3)), CSng(t(4)), CSng(t(5)), 0, 0,
                CSng(t(6)), CSng(t(7)), CSng(t(8)), 0, 0,
                0, 0, 0, 1, 0}
        End Function

        ''' <summary>Produkt zweier 3x3-Matrizen, zeilenweise abgelegt.</summary>
        Private Shared Function Multiply3(a As Double(), b As Double()) As Double()
            Dim r(8) As Double
            For i = 0 To 2
                For j = 0 To 2
                    r(i * 3 + j) = a(i * 3) * b(j) + a(i * 3 + 1) * b(3 + j) + a(i * 3 + 2) * b(6 + j)
                Next
            Next
            Return r
        End Function

        ''' <summary>Inverse einer 3x3-Matrix, zeilenweise abgelegt, oder Nothing, wenn sie singulaer ist.</summary>
        Private Shared Function Invert3(m As Double()) As Double()
            Dim det = m(0) * (m(4) * m(8) - m(5) * m(7)) - m(1) * (m(3) * m(8) - m(5) * m(6)) + m(2) * (m(3) * m(7) - m(4) * m(6))
            If Math.Abs(det) < 0.000000001 Then Return Nothing
            Dim d = 1.0 / det
            Return {(m(4) * m(8) - m(5) * m(7)) * d, (m(2) * m(7) - m(1) * m(8)) * d, (m(1) * m(5) - m(2) * m(4)) * d,
                    (m(5) * m(6) - m(3) * m(8)) * d, (m(0) * m(8) - m(2) * m(6)) * d, (m(2) * m(3) - m(0) * m(5)) * d,
                    (m(3) * m(7) - m(4) * m(6)) * d, (m(1) * m(6) - m(0) * m(7)) * d, (m(0) * m(4) - m(1) * m(3)) * d}
        End Function

        ''' <summary>Die Adaptionsmatrix fuer diese Anpassungen, oder Nothing.
        '''
        ''' Nothing heisst: keine Stufe rechnen. Das gilt fuer Modell 1 (dort steckt der
        ''' Weissabgleich in der Farbmatrix) und fuer jeden Regler, der auf dem Anker steht.
        '''
        ''' ZWEI REGLERFORMEN, wie bei Adobe: eine absolute Kelvin-Zahl gilt fuer RAW-Dateien und
        ''' nennt das Licht der Szene; ein relativer Wert verschiebt vom Anker aus und gilt fuer
        ''' alles andere. Ist beides gesetzt, gewinnt die absolute Zahl - sie ist die genauere
        ''' Aussage.</summary>
        Friend Shared Function BuildWhiteBalanceMatrix(adj As ImageAdjustments) As Single()
            If adj Is Nothing OrElse adj.WhiteBalanceModel < 2 Then Return Nothing

            Dim anchor = WhiteBalanceAnchorOf(adj)
            Dim claimed = ClaimedWhitePointOf(adj)
            Dim camera = WhiteBalanceCameraOf(adj)
            Dim m = WhiteBalanceAdaptation.BuildMatrix(anchor, claimed, camera)
            If m Is Nothing Then Return Nothing
            Dim gain = BakedBalanceGainOf(adj, anchor, claimed, camera)
            Dim result(8) As Single
            For i = 0 To 8
                result(i) = CSng(m(i) * gain)
            Next
            Return result
        End Function

        ''' <summary>Der Helligkeitsfaktor des Weissabgleichs fuer Daten, in denen die Kamera ihren
        ''' Abgleich schon eingerechnet hat (<see cref="ImageAdjustments.WhiteBalanceBakedGains"/>),
        ''' sonst genau 1. Ab Modell 5, nur mit den Kameramatrizen der Aufnahme.
        '''
        ''' WARUM: die Matrix des Weissabgleichs haelt die Helligkeit von Weiss fest
        ''' (WhiteBalanceAdaptation.NormalizeLuminance). Nach der DNG-Spezifikation haengt sie bei
        ''' solchen Daten aber am behaupteten Licht (CameraIlluminantMatrixTable.BakedBalanceGain),
        ''' an Sonys Groessen M und S bei 3200 K um 0,4 bis 0,7 Blendenstufen. Ohne den Faktor lagen
        ''' sie dort im Median 8,5 L* unter dem Referenzprogramm, die volle Groesse nicht.
        ''' Der Faktor gilt auf der Rampe vor der Tonkurve, wie eine Belichtung.</summary>
        Private Shared Function BakedBalanceGainOf(adj As ImageAdjustments, anchor As WhitePoint, claimed As WhitePoint,
                                                   camera As CameraIlluminantMatrixTable.Entry) As Double
            If adj.WhiteBalanceModel < 5 OrElse camera Is Nothing Then Return 1.0
            Dim gains = WhiteBalanceAdaptation.ParseBakedGains(adj.WhiteBalanceBakedGains)
            If gains Is Nothing Then Return 1.0
            Return CameraIlluminantMatrixTable.BakedBalanceGain(camera, anchor.X, anchor.Y, claimed.X, claimed.Y, gains)
        End Function

        ''' <summary>Wie weit die Rampe des Weissabgleichs ueber Weiss reicht (Vielfaches von Weiss).
        ''' Die Lichterschulter der RAW-Stufe staucht alles bis weit darueber unter 1; umgekehrt
        ''' landet ein Bildpunkt knapp unter Weiss bei rund 2,6, ausgefressenes Weiss bei gut 6.
        ''' Bis 4 bleibt nach einem Weissabgleich, der einen Kanal halbiert, noch Zeichnung.</summary>
        Private Const WhiteBalanceRampHeadroom As Double = 4.0

        ''' <summary>Rechnet der Weissabgleich (samt Kalibrierungsmatrix) auf der Rampe der RAW-Stufe,
        ''' VOR der ACR3-Kurve? Nicht im Modell 1, nur mit Aufnahme-Anker (also bei einer RAW, deren Bild
        ''' die RAW-Stufe mit dieser Kurve entwickelt hat) und nicht beim Filmnegativ, dessen Umkehr
        ''' vor dem Weissabgleich steht.
        '''
        ''' WARUM: das Referenzprogramm gleicht vor seiner Tonkurve ab. Hinter der Kurve verfaerbten
        ''' sich bei einem kraeftigen Weissabgleich die Lichter voll, bei der Referenz laufen sie
        ''' gegen Weiss aus; an 10 Bildern mit einem warmen Preset (2850 K, Toenung -66) trafen frei gesuchte
        ''' Kanalgewinne die Referenz vor der Kurve mit 3,67 dE, dahinter mit 5,08, jedes Bild
        ''' besser (wbreihenfolge.py). Oeffentlich, weil die Pipette dieselbe Entscheidung braucht.</summary>
        Public Shared Function WhiteBalanceOnRamp(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.WhiteBalanceModel < 2 OrElse adj.NegativeEnabled Then Return False
            Return adj.WhiteBalanceAnchorX > 0.0 AndAlso adj.WhiteBalanceAnchorY > 0.0
        End Function

        ''' <summary>Das Knie der Lichterschulter, mit dem das Bild an der Stufe des Weissabgleichs
        ''' entwickelt ist: das des Quellbilds, solange die Kette keinem anderen vorgreift, sonst das
        ''' neue (der Vorgriff der RAW-Stufe laeuft vor dem Weissabgleich).</summary>
        Private Shared Function WhiteBalanceRampKnee(adj As ImageAdjustments) As Double
            ' Ein linear entwickeltes Quellbild (Filmnegativ, gerade ausgeschaltet) hat
            ' kein Knie; bis zum Neuaufbau gilt das, mit dem es gleich entsteht.
            If adj.SourceFollowsRawExposure AndAlso Not adj.ChainFollowsRawKnee() AndAlso
               adj.KneeInSource <> RawDecodeService.LinearToneKnee Then Return adj.KneeInSource
            Return adj.RawHighlightKnee()
        End Function

        ''' <summary>Baut die beiden Tabellen der Rampe und stellt die Matrix in den Tonraum der
        ''' RAW-Stufe um (siehe <see cref="PointOpChain.WhiteBalanceRampIn"/>).</summary>
        Private Shared Sub BuildWhiteBalanceRamp(chain As PointOpChain, adj As ImageAdjustments)
            Dim knee = WhiteBalanceRampKnee(adj)
            Dim rampIn = New Single(PointOpTableSize - 1) {}
            Dim rampOut = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                Dim v = i / CSng(PointOpTableSize - 1)
                Dim ramp = RawDecodeService.Acr3CurveInverse(SrgbToLinear(v))
                Dim scene = RawDecodeService.ShoulderInverse(ramp, knee)
                rampIn(i) = CSng(Math.Min(scene, WhiteBalanceRampHeadroom) / WhiteBalanceRampHeadroom)
                Dim back = SrgbToLinear(v) * WhiteBalanceRampHeadroom
                rampOut(i) = CSng(RawDecodeService.Acr3CurveAt(RawDecodeService.ShoulderAt(back, knee)))
            Next
            chain.WhiteBalanceRampIn = rampIn
            chain.WhiteBalanceRampOut = rampOut
            chain.WhiteBalanceRampProPhoto = RawDecodeService.WideToneStage
            If chain.WhiteBalanceRampProPhoto Then
                ' P * M * P^-1: dieselbe Matrix, ausgedrueckt in linearem ProPhoto.
                Dim m = chain.WhiteBalanceMatrix
                Dim p = RawToProPhoto, q = RawFromProPhoto
                Dim pm(8) As Single, result(8) As Single
                For i = 0 To 2
                    For j = 0 To 2
                        pm(i * 3 + j) = p(i * 3) * m(j) + p(i * 3 + 1) * m(3 + j) + p(i * 3 + 2) * m(6 + j)
                    Next
                Next
                For i = 0 To 2
                    For j = 0 To 2
                        result(i * 3 + j) = pm(i * 3) * q(j) + pm(i * 3 + 1) * q(3 + j) + pm(i * 3 + 2) * q(6 + j)
                    Next
                Next
                chain.WhiteBalanceMatrix = result
            End If
        End Sub

        ''' <summary>Die Stufe des Weissabgleichs (mit Kalibrierung) auf einem Bildpunkt (Gammawerte).
        ''' Ohne Rampe linear: dekodieren, 3x3, kodieren. Mit Rampe nach der RGBTone-Regel der
        ''' RAW-Stufe zurueck vor die Kurve (hellster und dunkelster Kanal durch RampIn, der mittlere
        ''' im Verhaeltnis), dort die Matrix, dann ebenso wieder durch die Kurve. Die Klemmung liegt
        ''' im LINEAREN Raum, vor dem Kodieren: eine Adaption kann einen Kanal ueber 1 heben.</summary>
        Private Shared Sub ApplyWhiteBalanceStage(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                  wbm As Single(), rampIn As Single(), rampOut As Single(),
                                                  rampProPhoto As Boolean, toLinear As Single(), toGamma As Single())
            Dim linR = SampleTable(toLinear, rr)
            Dim linG = SampleTable(toLinear, gg)
            Dim linB = SampleTable(toLinear, bb)
            If rampIn Is Nothing Then
                Dim ar = wbm(0) * linR + wbm(1) * linG + wbm(2) * linB
                Dim ag = wbm(3) * linR + wbm(4) * linG + wbm(5) * linB
                Dim ab = wbm(6) * linR + wbm(7) * linG + wbm(8) * linB
                rr = SampleTable(toGamma, If(ar < 0.0F, 0.0F, If(ar > 1.0F, 1.0F, ar)))
                gg = SampleTable(toGamma, If(ag < 0.0F, 0.0F, If(ag > 1.0F, 1.0F, ag)))
                bb = SampleTable(toGamma, If(ab < 0.0F, 0.0F, If(ab > 1.0F, 1.0F, ab)))
                Return
            End If
            Dim pr = linR, pg = linG, pb = linB
            If rampProPhoto Then
                Dim p = RawToProPhoto
                pr = Math.Max(0.0F, p(0) * linR + p(1) * linG + p(2) * linB)
                pg = Math.Max(0.0F, p(3) * linR + p(4) * linG + p(5) * linB)
                pb = Math.Max(0.0F, p(6) * linR + p(7) * linG + p(8) * linB)
            End If
            ToneByExtremes(pr, pg, pb, rampIn, toGamma)
            Dim sr = Clamp(wbm(0) * pr + wbm(1) * pg + wbm(2) * pb, 0.0F, 1.0F)
            Dim sg = Clamp(wbm(3) * pr + wbm(4) * pg + wbm(5) * pb, 0.0F, 1.0F)
            Dim sb = Clamp(wbm(6) * pr + wbm(7) * pg + wbm(8) * pb, 0.0F, 1.0F)
            ToneByExtremes(sr, sg, sb, rampOut, toGamma)
            If rampProPhoto Then
                Dim s = RawFromProPhoto
                Dim nr = s(0) * sr + s(1) * sg + s(2) * sb
                Dim ng = s(3) * sr + s(4) * sg + s(5) * sb
                Dim nb = s(6) * sr + s(7) * sg + s(8) * sb
                sr = nr : sg = ng : sb = nb
            End If
            rr = SampleTable(toGamma, Clamp(sr, 0.0F, 1.0F))
            gg = SampleTable(toGamma, Clamp(sg, 0.0F, 1.0F))
            bb = SampleTable(toGamma, Clamp(sb, 0.0F, 1.0F))
        End Sub

        ''' <summary>Die RGBTone-Regel auf linearen Werten: hellster und dunkelster Kanal durch die
        ''' Tabelle (abgetastet am Gammawert, Ergebnis linear), der mittlere an derselben Stelle
        ''' zwischen beiden.</summary>
        Private Shared Sub ToneByExtremes(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                          table As Single(), toGamma As Single())
            Dim hi = Math.Max(r, Math.Max(g, b))
            Dim lo = Math.Min(r, Math.Min(g, b))
            Dim hiOut = SampleTable(table, SampleTable(toGamma, Clamp(hi, 0.0F, 1.0F)))
            If hi - lo < 0.0000001F Then
                r = hiOut : g = hiOut : b = hiOut
                Return
            End If
            Dim loOut = SampleTable(table, SampleTable(toGamma, Clamp(lo, 0.0F, 1.0F)))
            Dim k = (hiOut - loOut) / (hi - lo)
            r = loOut + (r - lo) * k
            g = loOut + (g - lo) * k
            b = loOut + (b - lo) * k
        End Sub

        ''' <summary>Fuer die Pipette: ein linearer Bildpunkt (sRGB) so, wie ihn der Weissabgleich
        ''' vorfindet. Mit Rampe (<see cref="WhiteBalanceOnRamp"/>) zurueck vor die Kurve, im
        ''' Tonraum der RAW-Stufe und wieder nach linearem sRGB; der Massstab spielt fuer das
        ''' Neutralisieren keine Rolle. Ohne Rampe der Bildpunkt selbst.</summary>
        Public Shared Function WhiteBalanceSample(adj As ImageAdjustments, linear As Double()) As Double()
            If Not WhiteBalanceOnRamp(adj) Then Return linear
            Dim withoutTables = ProfileWhiteBalanceSample(adj, linear)
            If withoutTables IsNot Nothing Then Return withoutTables
            EnsureGammaTables()
            Dim knee = WhiteBalanceRampKnee(adj)
            Dim wide = RawDecodeService.WideToneStage
            Dim c = linear.Select(Function(v) Math.Max(0.0, v)).ToArray()
            If wide Then c = Transform3(PointColorMath.SrgbToProPhoto, c)
            Dim hi = c.Max(), lo = c.Min()
            Dim toScene = Function(y As Double) RawDecodeService.ShoulderInverse(RawDecodeService.Acr3CurveInverse(Math.Max(0.0, Math.Min(1.0, y))), knee)
            Dim hiS = toScene(hi)
            Dim scene As Double()
            If hi - lo < 0.0000001 Then
                scene = {hiS, hiS, hiS}
            Else
                Dim loS = toScene(lo)
                Dim k = (hiS - loS) / (hi - lo)
                scene = c.Select(Function(v) loS + (v - lo) * k).ToArray()
            End If
            If wide Then scene = Transform3(PointColorMath.ProPhotoToSrgb, scene)
            Return scene
        End Function

        ''' <summary>Eine 3x3-Matrix (zeilenweise) mal einen Vektor.</summary>
        Private Shared Function Transform3(m As Double(), v As Double()) As Double()
            Return {m(0) * v(0) + m(1) * v(1) + m(2) * v(2),
                    m(3) * v(0) + m(4) * v(1) + m(5) * v(2),
                    m(6) * v(0) + m(7) * v(1) + m(8) * v(2)}
        End Function

        ''' <summary>Die beiden Kameramatrizen, mit denen der Anker bestimmt ist, oder Nothing: nur
        ''' in der Adaption (nicht im Modell 1) und nur, wenn die Tabelle die Kamera kennt. Oeffentlich, weil
        ''' die Pipette dieselbe Entscheidung braucht.</summary>
        Public Shared Function WhiteBalanceCameraOf(adj As ImageAdjustments) As CameraIlluminantMatrixTable.Entry
            If adj Is Nothing OrElse adj.WhiteBalanceModel < 2 Then Return Nothing
            ' Mit Kameraprofil die Matrizen des Profils: mit ihnen hat der Decode entwickelt. Fehlt
            ' es, entwickelt der Decode im Standard, und es gilt die eigene Tabelle wie ohne.
            If Not String.IsNullOrWhiteSpace(adj.CameraProfile) Then
                ' DIESELBE AUFLOESUNG WIE DER DECODE (RawDecodeService.CameraProfileStageOf), mit der
                ' Datei, die das Rezept nennt (CameraProfileSourcePath): auch ein Verweis nach Namen
                ' loest hier zum selben Profil auf wie dort.
                Dim stage = RawDecodeService.CameraProfileStageOf(ImageProcessor.LensChoiceFrom(adj), adj.CameraProfileSourcePath)
                If stage IsNot Nothing Then Return stage.Entry
            End If
            If String.IsNullOrWhiteSpace(adj.WhiteBalanceCamera) Then Return Nothing
            Dim entry As CameraIlluminantMatrixTable.Entry = Nothing
            Return If(CameraIlluminantMatrixTable.Entries.TryGetValue(adj.WhiteBalanceCamera, entry), entry, Nothing)
        End Function

        ''' <summary>Der Anker dieser Anpassungen: das Licht der Aufnahme, oder D65 fuer alles ohne
        ''' Aufnahme-Weissabgleich.</summary>
        Public Shared Function WhiteBalanceAnchorOf(adj As ImageAdjustments) As WhitePoint
            If adj Is Nothing Then Return WhiteBalanceAdaptation.D65
            If adj.WhiteBalanceAnchorX > 0.0 AndAlso adj.WhiteBalanceAnchorY > 0.0 Then
                Return New WhitePoint(adj.WhiteBalanceAnchorX, adj.WhiteBalanceAnchorY)
            End If
            Return WhiteBalanceAdaptation.D65
        End Function

        ''' <summary>Das Licht, das die Regler BEHAUPTEN. Der Anker selbst, wenn keiner der Regler
        ''' etwas sagt - dann ist die Matrix spaeter die Einheitsmatrix.
        '''
        ''' ZWEI REGLERFORMEN, wie bei Adobe: eine absolute Kelvin-Zahl gilt fuer RAW-Dateien und
        ''' nennt das Licht der Szene; ein relativer Wert verschiebt vom Anker aus und gilt fuer
        ''' alles andere. Ist beides gesetzt, gewinnt die absolute Zahl - sie ist die genauere
        ''' Aussage.
        '''
        ''' EIGENE FUNKTION, weil die Pipette dieselbe Entscheidung braucht: sie rechnet von einem
        ''' Bildpunkt aus auf einen neuen Weisspunkt zurueck und muss dafuer wissen, von welchem
        ''' der Regler gerade ausgeht. Stuende die Kette hier ein zweites Mal im ViewModel, liefen
        ''' Kette und Pipette bei jeder Aenderung auseinander.
        '''
        ''' OEFFENTLICH und nicht Friend, damit die Pipettenprobe des Pruefstands genau diese
        ''' Entscheidung misst und keine nachgebaute.</summary>
        Public Shared Function ClaimedWhitePointOf(adj As ImageAdjustments) As WhitePoint
            Dim anchor = WhiteBalanceAnchorOf(adj)
            If adj Is Nothing Then Return anchor

            If adj.WhiteBalanceKelvin >= 1000.0 Then
                Return WhiteBalanceAdaptation.FromKelvinAndTint(adj.WhiteBalanceKelvin, adj.WhiteBalanceKelvinTint)
            End If
            If adj.WhiteBalanceKelvinTint <> 0.0 Then
                ' NUR DIE TÖNUNG, bei „wie aufgenommen". Ohne diesen Zweig fiel eine reine
                ' Toenungsaenderung durch alle Bedingungen und wirkte nicht: die Kelvin-Zahl steht
                ' dabei auf 0 (der Anker selbst) und die alten relativen Regler auf 0. Der Regler
                ' aenderte damit den Zustand der Oberflaeche und der Datei, aber kein Bildpunkt.
                ' Verschoben wird vom Anker aus, quer zur Kurve.
                Return WhiteBalanceAdaptation.ShiftFromAnchor(anchor, 0.0, adj.WhiteBalanceKelvinTint)
            End If
            If adj.Temperature <> 0.0F OrElse adj.Tint <> 0.0F Then
                Return WhiteBalanceAdaptation.ShiftFromAnchor(anchor, adj.Temperature, adj.Tint)
            End If
            Return anchor
        End Function

        ''' <summary>Das Weißabgleichsmodell, das neue Rezepte bekommen: chromatische Adaption mit
        ''' Kelvin-Zahl und Tönung nach der DNG-Spezifikation, bei RAW auf der Rampe vor der
        ''' ACR3-Kurve (ImageAdjustments.WhiteBalanceModel, WhiteBalanceOnRamp), bei Daten mit
        ''' eingerechnetem Weissabgleich mit deren Helligkeit (BakedBalanceGainOf).</summary>
        Public Const CurrentWhiteBalanceModel As Integer = 5

        ''' <summary>Schreibt ein Rezept mit Weißabgleich Modell 2 auf Modell 3 um, OHNE dass sich
        ''' der Weißpunkt ändert. Modell 2 rechnete Kelvin und Tönung auf einer Kurve aus Planck und
        ''' Tageslicht mit 0,0001 v je Tönungspunkt; Modell 3 nach der DNG-Spezifikation. Der
        ''' behauptete Weißpunkt wird deshalb mit der früheren Rechnung bestimmt und in Zahlen der
        ''' heutigen zurückgelesen:
        '''
        ''' <list type="bullet">
        ''' <item>Kelvin-Zahl gesetzt, oder nur ein Tönungsversatz bei „wie aufgenommen": das Paar
        ''' aus Kelvin und Tönung, das genau auf diesen Weißpunkt fällt. Der Tönungsversatz wird
        ''' damit zur absoluten Angabe.</item>
        ''' <item>Relative Regler: mired- und Tönungsversatz zwischen dem Paar des Ankers und dem
        ''' des Weißpunkts. ShiftFromAnchor trifft damit genau denselben Punkt.</item>
        ''' </list>
        '''
        ''' Modell 1 und Rezepte ohne Weißabgleich bleiben, wie sie sind. Aufgerufen beim Laden
        ''' (FpxService) und beim Übernehmen eines Rezepts in den Editor; ein Rezept mit Modell 2
        ''' im Speicher würde sonst mit Zahlen angezeigt, die in der heutigen Rechnung etwas
        ''' anderes bedeuten.</summary>
        Public Shared Sub UpgradeWhiteBalanceModel(adj As ImageAdjustments)
            If adj Is Nothing OrElse adj.WhiteBalanceModel <> 2 Then Return
            adj.WhiteBalanceModel = CurrentWhiteBalanceModel
            Dim anchor = WhiteBalanceAnchorOf(adj)

            If adj.WhiteBalanceKelvin >= 1000.0 OrElse adj.WhiteBalanceKelvinTint <> 0.0 Then
                Dim claimed = If(adj.WhiteBalanceKelvin >= 1000.0,
                    WhiteBalanceAdaptation.LegacyFromKelvinAndTint(adj.WhiteBalanceKelvin, adj.WhiteBalanceKelvinTint),
                    WhiteBalanceAdaptation.LegacyShiftFromAnchor(anchor, 0.0, adj.WhiteBalanceKelvinTint))
                Dim pair = WhiteBalanceAdaptation.KelvinAndTintOf(claimed)
                If Double.IsFinite(pair.Kelvin) AndAlso Double.IsFinite(pair.Tint) Then
                    adj.WhiteBalanceKelvin = pair.Kelvin
                    adj.WhiteBalanceKelvinTint = pair.Tint
                End If
                Return
            End If

            If adj.Temperature <> 0.0F OrElse adj.Tint <> 0.0F Then
                Dim claimed = WhiteBalanceAdaptation.LegacyShiftFromAnchor(anchor, adj.Temperature, adj.Tint)
                Dim from = WhiteBalanceAdaptation.KelvinAndTintOf(anchor)
                Dim upto = WhiteBalanceAdaptation.KelvinAndTintOf(claimed)
                If Double.IsFinite(from.Kelvin) AndAlso Double.IsFinite(upto.Kelvin) AndAlso
                   Double.IsFinite(from.Tint) AndAlso Double.IsFinite(upto.Tint) Then
                    adj.Temperature = CSng(1000000.0 / from.Kelvin - 1000000.0 / upto.Kelvin)
                    adj.Tint = CSng(upto.Tint - from.Tint)
                End If
            End If
        End Sub

        ''' <summary>sRGB-Gamma nach Linearlicht und zurueck, als Tabellen mit der Aufloesung der
        ''' Kette. Einmal gebaut, danach nur noch gelesen: die Adaptionsstufe braucht sie je
        ''' Bildpunkt sechsmal, und <c>Math.Pow</c> wuerde dort die ganze Kette ausbremsen.
        '''
        ''' Der Interpolationsfehler ist rechnerisch belanglos: die Kurve ist unterhalb von 0,0031
        ''' exakt eine Gerade (und genau dort liegt die erste Stuetzstelle), darueber liegt der
        ''' Fehler der linearen Zwischenwerte bei 4097 Stuetzstellen unter einem Hundertstel eines
        ''' 8-Bit-Schritts.</summary>
        Private Shared _srgbToLinearTable As Single()
        Private Shared _linearToSrgbTable As Single()
        ' L* je Grauwert, fuer HighlightLiftChromaExcess je Bildpunkt statt zweier Potenzen.
        Private Shared _grayToLightnessTable As Single()
        Private Shared ReadOnly _gammaTableLock As New Object()

        Private Shared Sub EnsureGammaTables()
            If _srgbToLinearTable IsNot Nothing Then Return
            SyncLock _gammaTableLock
                If _srgbToLinearTable IsNot Nothing Then Return
                Dim decodeTable = New Single(PointOpTableSize - 1) {}
                Dim encodeTable = New Single(PointOpTableSize - 1) {}
                Dim lightnessTable = New Single(PointOpTableSize - 1) {}
                For i = 0 To PointOpTableSize - 1
                    Dim v = i / CDbl(PointOpTableSize - 1)
                    decodeTable(i) = CSng(If(v <= 0.04045, v / 12.92, Math.Pow((v + 0.055) / 1.055, 2.4)))
                    encodeTable(i) = CSng(If(v <= 0.0031308, v * 12.92, 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055))
                    lightnessTable(i) = CSng(GrayVToLightness(v))
                Next
                _linearToSrgbTable = encodeTable
                _grayToLightnessTable = lightnessTable
                ' ZULETZT zuweisen: der Wächter oben prüft dieses Feld, und beide Tabellen müssen
                ' fertig sein, bevor ein anderer Faden an ihnen vorbeikommt.
                _srgbToLinearTable = decodeTable
            End SyncLock
        End Sub

        ''' <summary>Farbmatrix wie in ApplyColorAdjustments - Belichtung bleibt bewusst DRAUSSEN und
        ''' wandert in die Tonwerttabelle, weil dort die weiche Schulter greift.</summary>
        Private Shared Function BuildPointOpColorMatrix(adj As ImageAdjustments) As Single()
            ' MODELL 2 NIMMT TEMPERATUR UND TÖNUNG HIER HERAUS: sie laufen dort als eigene
            ' Adaptionsstufe im Linearlicht (siehe BuildWhiteBalanceMatrix). Bliebe der Anteil
            ' hier stehen, wirkte der Weissabgleich zweimal - einmal richtig und einmal falsch.
            Dim adaptive = adj.WhiteBalanceModel >= 2
            Dim tempR = If(adaptive, 1.0F, 1.0F + adj.Temperature / 200.0F)
            Dim tempB = If(adaptive, 1.0F, 1.0F - adj.Temperature / 200.0F)
            Dim tintG = If(adaptive, 1.0F, 1.0F - adj.Tint / 200.0F)

            Const lumR As Single = 0.299F
            Const lumG As Single = 0.587F
            Const lumB As Single = 0.114F
            ' Dynamik NICHT mehr hier addieren - sie ist eine eigene, chroma-gewichtete Stufe im
            ' Pixeldurchlauf (chain.Vibrance). Frueher war sat = 1 + Saett/100 + Dynamik/200, wodurch
            ' Dynamik nur eine halb so starke, flache Saettigung war und sich von der Saettigung nicht
            ' auf Grau zurueckziehen liess.
            ' In der Fassung 1 hat die Saettigung ihre eigene Stufe (chain.SaturationFactor).
            Dim sat = If(adj.UsesSaturationBeforeCurve(), 1.0F, 1.0F + adj.Saturation / 100.0F)
            Dim invSat = 1.0F - sat

            Return New Single() {
                (lumR * invSat + sat) * tempR, lumG * invSat * tempR, lumB * invSat * tempR, 0, 0,
                lumR * invSat, (lumG * invSat + sat) * tintG, lumB * invSat, 0, 0,
                lumR * invSat * tempB, lumG * invSat * tempB, (lumB * invSat + sat) * tempB, 0, 0,
                0, 0, 0, 1, 0
            }
        End Function

        ''' <summary>Die Umkehrung des Weissabgleichs aus <see cref="BuildPointOpColorMatrix"/>,
        ''' fuer die Pipette im ALTEN Modell: welche Reglerwerte machen einen Bildpunkt neutral,
        ''' der jetzt <paramref name="sampleR"/>/<paramref name="sampleG"/>/<paramref name="sampleB"/>
        ''' zeigt? Angegeben wird der Bildpunkt gammakodiert, also so, wie er auf dem Schirm steht -
        ''' das alte Modell rechnet ebenfalls auf gammakodierten Werten.
        '''
        ''' <para>DER KNOTEN: drei Kanaele, aber nur zwei Regler. Die Temperatur verstaerkt Rot und
        ''' Blau GEGENLAEUFIG (1+T/200 gegen 1-T/200), ihre Summe ist immer 2. Frei waehlbar ist
        ''' also nur ihr VERHAELTNIS, und daraus faellt die Temperatur; der gemeinsame Faktor, der
        ''' dabei uebrig bleibt, geht anschliessend in die Toenung ein, sonst zoege Gruen nicht
        ''' mit.</para>
        '''
        ''' <para>DIE SAETTIGUNG GEHOERT MIT HINEIN, weil sie in DERSELBEN Matrix steht und VOR der
        ''' Verstaerkung wirkt: die Zeile lautet tempR mal (sat mal Rot plus Rest mal Helligkeit).
        ''' Ohne diesen Schritt griff die Pipette bei Saettigung +40 daneben - gemessen blieben von
        ''' 84 Stufen Farbstich noch 27 stehen. Was HINTER der Matrix steht (Dynamik, Belichtung,
        ''' Kontrast, Kurven), braucht sie dagegen nicht: diese Stufen rechnen fuer alle drei
        ''' Kanaele gleich und lassen Neutral neutral.</para>
        '''
        ''' <para>Geklemmt wird auf die Reglerbereiche. Ein starker Farbstich laesst sich damit
        ''' nicht in einem Zug wegnehmen - das ist eine Eigenschaft des alten Modells, keine der
        ''' Pipette.</para></summary>
        Public Shared Sub NeutralizeLegacyWhiteBalance(temperature As Double, tint As Double,
                                                       saturation As Double,
                                                       sampleR As Double, sampleG As Double, sampleB As Double,
                                                       ByRef newTemperature As Double, ByRef newTint As Double)
            newTemperature = temperature
            newTint = tint
            If sampleR <= 0.0 OrElse sampleG <= 0.0 OrElse sampleB <= 0.0 Then Return

            ' Dieselbe Rechnung wie in BuildPointOpColorMatrix, nur fuer EINE Farbe.
            Dim sat = 1.0 + saturation / 100.0
            Dim invSat = 1.0 - sat
            Dim luma = 0.299 * sampleR + 0.587 * sampleG + 0.114 * sampleB
            Dim satR = sat * sampleR + invSat * luma
            Dim satG = sat * sampleG + invSat * luma
            Dim satB = sat * sampleB + invSat * luma
            If satR <= 0.0 OrElse satG <= 0.0 OrElse satB <= 0.0 Then Return

            Const gainPerPoint As Double = 200.0
            Dim tempR = 1.0 + temperature / gainPerPoint
            Dim tempB = 1.0 - temperature / gainPerPoint
            Dim tintG = 1.0 - tint / gainPerPoint
            If tempR <= 0.0 OrElse tempB <= 0.0 OrElse tintG <= 0.0 Then Return

            ' Das gesuchte Verhaeltnis von Rot- zu Blauverstaerkung, und die Temperatur daraus.
            Dim ratio = (tempR / tempB) * (satB / satR)
            If Not Double.IsFinite(ratio) OrElse ratio <= 0.0 Then Return
            newTemperature = Math.Max(-100.0, Math.Min(100.0, gainPerPoint * (ratio - 1.0) / (ratio + 1.0)))

            ' Gruen folgt der GEKLEMMTEN Temperatur, nicht der gewuenschten: sonst zoege die
            ' Toenung an einem Rot/Blau-Stand vorbei, den es gar nicht gibt.
            Dim newTempR = 1.0 + newTemperature / gainPerPoint
            Dim wantedTintG = tintG * newTempR * satR / (tempR * satG)
            If Not Double.IsFinite(wantedTintG) OrElse wantedTintG <= 0.0 Then Return
            newTint = Math.Max(-150.0, Math.Min(150.0, gainPerPoint * (1.0 - wantedTintG)))
        End Sub

        ''' <summary>Kleinste Steigung, die Lichter/Tiefen/Weiss/Schwarz zusammen der Kennlinie lassen.
        ''' Darunter wird ein Verlauf so flach, dass er im 8-Bit-Bild zur Flaeche wird.</summary>
        Private Const ToneZoneMinSlope As Double = 0.2

        ''' <summary>Gegenseitige Daempfung von Lichter und Tiefen in GEGENSINNIGER Stellung. Gesetzt
        ''' zusammen verliert jeder der beiden beim Referenzprogramm einen Teil seiner Wirkung, um so
        ''' mehr, je groesser der andere Betrag gegen den eigenen ist. Gemessen mit
        ''' Diagnostics/Reglereichung/daempfung.py an 57 Bildern (Lichter/Tiefen -50/+50, -100/+100,
        ''' -100/+50, -50/+100, +50/-50) und den Werten eines Kanalkurven-Presets an 27 Bildern: Lichter
        ''' verlieren 10 bis 42 %, Tiefen 6 bis 34 %, wir vorher 1 bis 6 %. Angepasst als Anteil je
        ''' Verhaeltnis der Betraege, gedeckelt.</summary>
        Private Const HighlightsDampingPerRatio As Double = 0.24
        Private Const ShadowsDampingPerRatio As Double = 0.19
        Private Const ToneZoneDampingMax As Double = 0.6
        ''' <summary>Gegenseitige Verstaerkung in GLEICHSINNIGER Stellung: beide heben oder beide senken,
        ''' dann gewinnt jeder beim Referenzprogramm Wirkung dazu, statt sie zu verlieren. Gemessen mit
        ''' daempfung.py an denselben 57 Bildern: bei gleichen Betraegen (+50/+50 bis -100/-100)
        ''' gewinnen Lichter 29 bis 40 %, Tiefen 22 bis 37 %; bei ungleichen (+100/+50, +50/+100,
        ''' -100/-50, -50/-100) beide nur 9 bis 21 %. Die Verstaerkung waechst deshalb mit dem
        ''' Verhaeltnis des kleineren zum groesseren Betrag, fuer beide Regler gleich. Je Richtung eigene
        ''' Werte, weil beim Senken die Lichter mehr gewinnen als die Tiefen, beim Heben umgekehrt. Die
        ''' Werte liegen ueber dem Ziel, weil ein verstaerkter Hub nicht voll im Bild ankommt (Lichter
        ''' nach oben stossen an Weiss).</summary>
        ''' Die beiden Werte beim Heben sind Felder statt Konstanten, damit die Reglereichung sie
        ''' verstellen kann (Messschalter REGLER_ZUSCHLAG_HEBEN); die Anwendung setzt sie nie.
        Private Shared HighlightsBoostRaise As Double = 0.6
        Private Shared ShadowsBoostRaise As Double = 0.45
        Private Const HighlightsBoostLower As Double = 0.43
        Private Const ShadowsBoostLower As Double = 0.28
        ''' Nur fuer die Reglereichung (Messschalter REGLER_DAEMPFUNG=0), in der Anwendung immer an.
        Private Shared ToneZoneDampingEnabled As Boolean = True
        ''' Nur fuer die Reglereichung (Messschalter REGLER_MONOTONIE=oben), in der Anwendung immer
        ''' aus: bei gehobenen Lichtern nimmt BuildMonotoneToneZones den Ausgleich einer zu flachen
        ''' Stelle nur von den Stellen ab der ersten zu flachen bis Weiss, nicht von der ganzen Kurve
        ''' (OFFENE_PUNKTE.md, "Tiefen und Lichter beide nach oben").
        Private Shared ToneZoneMonotoneAboveFirstFlat As Boolean = False
        ''' Nur fuer die Reglereichung (Messschalter REGLER_TIEFEN_TIEF), in der Anwendung immer 1
        ''' und damit ohne Wirkung: beim Heben der Tiefen der Faktor auf ihren Hub in den tiefen
        ''' Toenen, voll bis L ShadowsRaiseDeepFullL des Grauwerts, in L linear auf 1 bei
        ''' ShadowsRaiseDeepEndL (OFFENE_PUNKTE.md, "Tiefen und Lichter beide nach oben").
        Private Shared ShadowsRaiseDeepScale As Double = 1.0
        Private Shared ShadowsRaiseDeepFullL As Double = 25.0
        Private Shared ShadowsRaiseDeepEndL As Double = 45.0

        ''' <summary>Der Faktor des Messschalters ShadowsRaiseDeepScale am Grauwert
        ''' <paramref name="d0"/>.</summary>
        Private Shared Function ShadowsRaiseDeepFactor(d0 As Double) As Double
            Dim l = GrayVToLightness(Math.Max(0.0, Math.Min(1.0, d0)))
            If l <= ShadowsRaiseDeepFullL Then Return ShadowsRaiseDeepScale
            If l >= ShadowsRaiseDeepEndL Then Return 1.0
            Return ShadowsRaiseDeepScale + (1.0 - ShadowsRaiseDeepScale) *
                   (l - ShadowsRaiseDeepFullL) / (ShadowsRaiseDeepEndL - ShadowsRaiseDeepFullL)
        End Function

        Private Shared Function ToneZoneDamping(perRatio As Double, own As Double, other As Double) As Double
            If Not ToneZoneDampingEnabled OrElse own = 0.0 OrElse other = 0.0 Then Return 0.0
            Return Math.Min(ToneZoneDampingMax, perRatio * Math.Abs(other) / Math.Abs(own))
        End Function

        ''' <summary>Der Faktor auf den Hub eines der beiden Regler, wenn der andere mitwirkt: unter 1
        ''' bei verschiedenen Vorzeichen (Daempfung), ueber 1 bei gleichen (Verstaerkung).</summary>
        Private Shared Function ToneZoneInterplay(dampingPerRatio As Double, boostRaise As Double,
                                                  boostLower As Double, own As Double, other As Double) As Double
            If Not ToneZoneDampingEnabled OrElse own = 0.0 OrElse other = 0.0 Then Return 1.0
            If Math.Sign(own) <> Math.Sign(other) Then Return 1.0 - ToneZoneDamping(dampingPerRatio, own, other)
            Dim boost = If(own > 0.0, boostRaise, boostLower)
            Return 1.0 + boost * Math.Min(Math.Abs(own), Math.Abs(other)) / Math.Max(Math.Abs(own), Math.Abs(other))
        End Function

        ''' <summary>Der Hub von Kontrast, Lichter, Tiefen, Weiss und Schwarz am Eingangston
        ''' <paramref name="d0"/>, aus den gemessenen Kennlinien (ToneSliderCurves). Jeder Regler fuer
        ''' sich bleibt monoton; zusammen koennen sie es nicht, das faengt BuildMonotoneToneZones ab.
        ''' <paramref name="part"/> Local liefert nur Lichter und Tiefen, die an der Basisschicht der
        ''' Umgebung ausgewertet werden.</summary>
        Private Shared Function ToneZoneLift(adj As ImageAdjustments, d0 As Double,
                                             Optional reference As ToneReference = Nothing,
                                             Optional part As ToneZonePart = ToneZonePart.All) As Double
            ' Die gemessenen Kennlinien, Kontrast eingeschlossen; ihre Enden sind gemessen und laufen
            ' auf null aus. Lichter und Tiefen nehmen ihre Kurve nach dem ganzen Histogramm des Bildes
            ' (ToneReference.PrepareShapeCurves), ohne diese Regel Lichter nach dem Median, Tiefen
            ' nach dem Anteil heller Bildpunkte; Weiss nach der Spitze.
            ' Die Lichter mit dem Wert der Kette: in Tonfassung 1 nach positiver Belichtung in der
            ' RAW-Stufe zurueckgenommen (ImageAdjustments.ChainHighlights), sonst der Regler selbst.
            ' Das Strukturglied (BuildLocalDetailTable) behaelt den ganzen Wert, sein Verstaerker
            ' faellt schon selbst mit der Belichtung.
            Dim highlights = adj.ChainHighlights()
            Dim highlightLift = If(reference.HighlightCurves IsNot Nothing,
                                   ToneSliderCurves.LiftFromCurves(reference.HighlightCurves, highlights, d0),
                                   ToneSliderCurves.LiftByMedian("Highlights", highlights, d0, reference.MedianL))
            Dim shadowLift = If(reference.ShadowCurves IsNot Nothing,
                                ToneSliderCurves.LiftFromCurves(reference.ShadowCurves, adj.ShadowsLevel, d0),
                                ToneSliderCurves.LiftByBrightShare("Shadows", adj.ShadowsLevel, d0, reference.BrightShare,
                                                                   reference.MedianL))
            ' Messschalter ShadowsRaiseDeepScale; ab Werk 1, der Zweig laeuft dann nie.
            If ShadowsRaiseDeepScale <> 1.0 AndAlso adj.ShadowsLevel > 0.0F Then shadowLift *= ShadowsRaiseDeepFactor(d0)
            ' Zusammen gesetzt daempfen sich beide gegensinnig und verstaerken sich gleichsinnig
            ' (ToneZoneInterplay).
            If highlights <> 0 AndAlso adj.ShadowsLevel <> 0 Then
                highlightLift *= ToneZoneInterplay(HighlightsDampingPerRatio, HighlightsBoostRaise, HighlightsBoostLower,
                                                   highlights, adj.ShadowsLevel)
                shadowLift *= ToneZoneInterplay(ShadowsDampingPerRatio, ShadowsBoostRaise, ShadowsBoostLower,
                                                adj.ShadowsLevel, highlights)
            End If
            If part = ToneZonePart.ShadowsLocal Then Return shadowLift
            If part = ToneZonePart.HighlightsLocal Then Return highlightLift
            Dim highlightsShadows = highlightLift + shadowLift
            If part = ToneZonePart.Local Then Return highlightsShadows
            ' Der Kontrast dreht in Fassung 1 um den Punkt des Bildes (ImageAdjustments.UsesContrastPivot),
            ' sonst fest; ohne Kontrast liefern beide 0.
            Dim contrastLift = If(adj.UsesContrastPivot(),
                                  ToneSliderCurves.LiftAtPivot("Contrast", adj.Contrast, d0, adj.ContrastPivotInSource),
                                  ToneSliderCurves.Lift("Contrast", adj.Contrast, d0))
            ' Schwarz in seiner Fassung (ImageAdjustments.BlacksShapeVersion; ab 1 unter 0 mit
            ' umgerechnetem Betrag und eigenen Verstaerkungen, BlacksShapeVersion1).
            Return contrastLift +
                   ToneSliderCurves.LiftByTop("Whites", adj.Whites, d0, reference.TopL, adj.WhitesShapeVersion) +
                   ToneSliderCurves.LiftBlacks(adj.Blacks, d0, adj.BlacksShapeVersion) + highlightsShadows
        End Function

        ''' <summary>Die Buntheit von Weiss und Schwarz, gemessen gegen das Referenzprogramm
        ''' (Diagnostics/Reglereichung/tonbuntheit.py, 57 Bilder, 2026-10-25). Die Tonzonen wirken auf
        ''' den groessten und den kleinsten Kanal, die Buntheit folgt damit der Steigung der Kennlinie.
        ''' Fuer Weiss nach unten und Schwarz nach oben nimmt das zu viel Farbe heraus: bei Weiss -100
        ''' behielt die Referenz in den Lichtern 103 Prozent ihrer Buntheit, wir 86, bei Schwarz +100
        ''' in den Mitten 98 gegen 82. Je Stellung steht hier das Verhaeltnis Referenz durch uns an
        ''' vier Helligkeiten des Bildpunkts vor der Tonstufe (Mitten der Messstufen L 0-30, 30-50,
        ''' 50-70, 70-100, gelesen als Gammawert); dazwischen linear, ueber die Reglerstellung im
        ''' Logarithmus, bei 0 ohne Wirkung. Weiss und Schwarz zusammen multiplizieren sich.</summary>
        Private Shared ReadOnly ToneChromaKnots As Double() = {0.15, 0.4, 0.6, 0.85}
        ' Zweite Runde: die Werte der ersten mal dem Verhaeltnis, das danach noch blieb. Die
        ' Interpolation zwischen den Stufen laesst eine starke Stufe in die Nachbarstufe wirken
        ' (Schwarz -100 bei L 30-50), das gleicht die zweite Runde aus.
        Private Shared ReadOnly WhitesChroma As Double()() = {
            New Double() {1.033, 1.061, 1.132, 1.247},   ' -100
            New Double() {1.031, 1.053, 1.089, 1.075},   ' -50
            New Double() {0.988, 1.017, 1.015, 1.041},   ' +50
            New Double() {1.01, 1.052, 0.947, 0.465}}    ' +100
        Private Shared ReadOnly BlacksChroma As Double()() = {
            New Double() {0.536, 1.075, 1.012, 1.043},
            New Double() {1.034, 0.998, 0.993, 1.009},
            New Double() {0.944, 1.046, 1.085, 1.059},
            New Double() {1.03, 1.227, 1.221, 1.147}}

        ''' <summary>Faktor auf den Abstand vom Grau je Helligkeit vor der Tonstufe, oder Nothing ohne
        ''' Weiss und Schwarz.</summary>
        Private Shared Function BuildToneChromaTable(adj As ImageAdjustments) As Single()
            If adj.Whites = 0 AndAlso adj.Blacks = 0 Then Return Nothing
            Dim n = PointOpTableSize - 1
            Dim table = New Single(n) {}
            ' Die Buntheit von Weiss folgt dem wirksamen Wert (in Fassung 1 umgerechnet, sonst der
            ' Regler selbst, ImageAdjustments.WhitesShapeVersion).
            Dim whites = ToneSliderCurves.WhitesEffectiveValue(adj.Whites, adj.WhitesShapeVersion)
            ' Schwarz unter 0 in Fassung 1 nimmt seine eigene Buntheit (BlacksShapeVersion1.ChromaRows):
            ' die Zeile -100 ist dort neu geeicht, weil Fassung 1 in den Mitten staerker abdunkelt.
            Dim blacksRows = If(adj.UsesBlacksShapeVersion1(), BlacksShapeVersion1.ChromaRows, BlacksChroma)
            For i = 0 To n
                Dim l = i / CDbl(n)
                Dim logFactor = ToneChromaLog(WhitesChroma, whites, l) + ToneChromaLog(blacksRows, adj.Blacks, l)
                table(i) = CSng(Math.Exp(logFactor))
            Next
            Return table
        End Function

        ''' <summary>Logarithmus des Faktors einer Tabelle bei <paramref name="value"/> (-100 bis 100)
        ''' und der Helligkeit <paramref name="l"/>.</summary>
        Private Shared Function ToneChromaLog(rows As Double()(), value As Double, l As Double) As Double
            If value = 0 Then Return 0.0
            Dim v = Math.Max(-100.0, Math.Min(100.0, value))
            Dim at = Function(row As Integer) As Double
                         Dim k = ToneChromaKnots
                         Dim r = rows(row)
                         If l <= k(0) Then Return Math.Log(r(0))
                         For j = 1 To k.Length - 1
                             If l <= k(j) Then
                                 Dim t = (l - k(j - 1)) / (k(j) - k(j - 1))
                                 Return Math.Log(r(j - 1)) + (Math.Log(r(j)) - Math.Log(r(j - 1))) * t
                             End If
                         Next
                         Return Math.Log(r(k.Length - 1))
                     End Function
            If v < 0 Then
                If v >= -50 Then Return at(1) * (-v / 50.0)
                Return at(1) + (at(0) - at(1)) * ((-v - 50.0) / 50.0)
            End If
            If v <= 50 Then Return at(2) * (v / 50.0)
            Return at(2) + (at(3) - at(2)) * ((v - 50.0) / 50.0)
        End Function

        ''' <summary>Die Buntheitskorrektur der Tonstufe auf einen Bildpunkt: der Abstand jedes Kanals
        ''' vom Grau (Rec.601 auf den Gammawerten) mal dem Faktor an der Helligkeit davor.</summary>
        Private Shared Sub ApplyToneChroma(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                           table As Single(), lightnessBefore As Single)
            Dim f = SampleTable(table, Clamp(lightnessBefore, 0.0F, 1.0F))
            Dim gray = 0.299F * rr + 0.587F * gg + 0.114F * bb
            rr = Clamp(gray + (rr - gray) * f, 0.0F, 1.0F)
            gg = Clamp(gray + (gg - gray) * f, 0.0F, 1.0F)
            bb = Clamp(gray + (bb - gray) * f, 0.0F, 1.0F)
        End Sub

        ''' <summary>Lichter/Tiefen/Weiss/Schwarz als monotone Tabelle, oder Nothing, solange die
        ''' Kennlinie ohnehin nirgends flacher als ToneZoneMinSlope wird. Die fallenden Flanken der
        ''' Tiefen- und der Lichter-Glocke liegen beide in den Mitten: Lichter -100 / Tiefen +100
        ''' kehrte dort die Toene um (Steigung -0,23 zwischen 0,43 und 0,57). Hier wird jede zu
        ''' flache Stelle auf die Mindeststeigung angehoben und der Zuwachs den steileren Stellen
        ''' anteilig abgezogen, ueber ihren Ueberschuss. Beide Enden bleiben, wo der Hub sie
        ''' hinsetzt, und die Mindeststeigung gilt danach ueberall. Nothing heisst: die Kette rechnet
        ''' wie bisher direkt, bitgleich.</summary>
        Private Shared Function BuildMonotoneToneZones(adj As ImageAdjustments,
                                                       Optional reference As ToneReference = Nothing,
                                                       Optional part As ToneZonePart = ToneZonePart.All) As Single()
            Dim n = PointOpTableSize - 1
            Dim stepSize = 1.0 / n
            Dim curve = New Double(n) {}
            For i = 0 To n
                Dim d = i * stepSize
                curve(i) = d + ToneZoneLift(adj, d, reference, part)
            Next
            ' Schwarz unter 0 in der Fassung 1: freier Fuss fuer die ganze Tabelle (nicht fuer die
            ' oertlichen Teile, die Schwarz nicht tragen).
            If part = ToneZonePart.All AndAlso adj.UsesBlacksShapeVersion1() Then Return MonotoneWithFreeFoot(curve, n, stepSize)

            Dim slopes = New Double(n - 1) {}
            Dim deficit = 0.0
            Dim surplus = 0.0
            For i = 0 To n - 1
                Dim s = (curve(i + 1) - curve(i)) / stepSize
                slopes(i) = s
                If s < ToneZoneMinSlope Then
                    deficit += (ToneZoneMinSlope - s) * stepSize
                Else
                    surplus += (s - ToneZoneMinSlope) * stepSize
                End If
            Next
            If deficit <= 0.0 Then Return Nothing
            ' Messschalter ToneZoneMonotoneAboveFirstFlat: bei gehobenen Lichtern kommt der
            ' Ausgleich nur von den Stellen ab der ersten zu flachen, darunter bleibt die Kurve, wie
            ' der Hub sie setzt. Ab Werk ist first 0 und alles rechnet wie zuvor.
            Dim first = 0
            If ToneZoneMonotoneAboveFirstFlat AndAlso adj.Highlights > 0.0F Then
                first = Array.FindIndex(slopes, Function(s) s < ToneZoneMinSlope)
                surplus = 0.0
                For i = first To n - 1
                    If slopes(i) >= ToneZoneMinSlope Then surplus += (slopes(i) - ToneZoneMinSlope) * stepSize
                Next
            End If
            ' Der Ueberschuss reicht immer: die Enden liegen mindestens ToneZoneMinSlope
            ' auseinander, solange kein Regler ueber 100 steht. Sonst so weit wie moeglich.
            Dim keep = If(surplus > deficit, (surplus - deficit) / surplus, 0.0)

            Dim table = New Single(n) {}
            Dim y = curve(0)
            table(0) = CSng(y)
            For i = 0 To n - 1
                Dim s = slopes(i)
                If i >= first Then
                    s = If(s < ToneZoneMinSlope, ToneZoneMinSlope, ToneZoneMinSlope + (s - ToneZoneMinSlope) * keep)
                End If
                y += s * stepSize
                table(i + 1) = CSng(y)
            Next
            Return table
        End Function

        ''' <summary>Die monotone Tabelle mit freiem Fuss, fuer Schwarz unter 0 in der Fassung 1
        ''' (ImageAdjustments.BlacksShapeVersion). Wie <see cref="BuildMonotoneToneZones"/>, aber die
        ''' Kurve wird erst bei 0 geklemmt (was unter Schwarz faellt, ist Schwarz, keine Tonumkehr), und
        ''' die Mindeststeigung je Abschnitt richtet sich nach dessen unterem Ausgang y: 0 bei y = 0,
        ''' linear bis ToneZoneMinSlope bei y = BlacksShapeVersion1.FootOutput, darueber voll. Fallen
        ''' darf die Kurve nie. Mit der vollen Mindeststeigung hob die Tabelle den Fuss, den Schwarz
        ''' unter 0 legt, und Schwarz -100 blieb bei rund 0,72 der Wirkung der Referenz. Nothing heisst
        ''' wie dort: die Kette rechnet direkt (mit derselben Klemme).</summary>
        Private Shared Function MonotoneWithFreeFoot(curve As Double(), n As Integer, stepSize As Double) As Single()
            For i = 0 To n
                curve(i) = Math.Max(0.0, curve(i))
            Next
            Dim slopes = New Double(n - 1) {}
            Dim floors = New Double(n - 1) {}
            Dim deficit = 0.0
            Dim surplus = 0.0
            For i = 0 To n - 1
                Dim s = (curve(i + 1) - curve(i)) / stepSize
                Dim floor = ToneZoneMinSlope * Math.Min(1.0, Math.Min(curve(i), curve(i + 1)) / BlacksShapeVersion1.FootOutput)
                slopes(i) = s
                floors(i) = floor
                If s < floor Then
                    deficit += (floor - s) * stepSize
                Else
                    surplus += (s - floor) * stepSize
                End If
            Next
            If deficit <= 0.0 Then Return Nothing
            Dim keep = If(surplus > deficit, (surplus - deficit) / surplus, 0.0)
            Dim table = New Single(n) {}
            Dim y = curve(0)
            table(0) = CSng(y)
            For i = 0 To n - 1
                Dim s = slopes(i)
                s = If(s < floors(i), floors(i), floors(i) + (s - floors(i)) * keep)
                y += s * stepSize
                table(i + 1) = CSng(y)
            Next
            Return table
        End Function

        ''' <summary>Welche Tonregler eine Zonentabelle traegt: All alle fuenf, Local nur Lichter und
        ''' Tiefen, die oertlich an der Basisschicht ausgewertet werden.</summary>
        Friend Enum ToneZonePart
            All
            Local
            ''' Nur der Hub der Tiefen bzw. der Lichter, gedaempft wie im Ganzen (fuer AddLiftChroma).
            ShadowsLocal
            HighlightsLocal
        End Enum

        ''' <summary>Lichter/Tiefen/Weiss/Schwarz allein als Tabelle, angewandt ueber ApplyToneZones.
        ''' Monoton wie in der verschmolzenen Kette.</summary>
        Private Shared Function BuildToneZoneTable(adj As ImageAdjustments,
                                                   Optional reference As ToneReference = Nothing,
                                                   Optional part As ToneZonePart = ToneZonePart.All) As Single()
            Dim monotone = BuildMonotoneToneZones(adj, reference, part)
            Dim table = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                Dim v = i / CSng(PointOpTableSize - 1)
                table(i) = If(monotone IsNot Nothing,
                              Clamp(monotone(i), 0.0F, 1.0F),
                              Clamp(CSng(v + ToneZoneLift(adj, v, reference, part)), 0.0F, 1.0F))
            Next
            Return table
        End Function

        ''' <summary>Helligkeit des ganzen Bildes, nach der Tonregler ihre Kennlinie waehlen: der
        ''' Median von L fuer Lichter, die Spitze (99. Perzentil von L) fuer Weiss. Beide in L, 0 bis
        ''' 100; ungemessen steht beides auf 0. Dazu fuer die Tiefen der Anteil heller Bildpunkte,
        ''' in Prozent (ohne dessen Kurven gilt auch fuer sie der Median).</summary>
        Friend Structure ToneReference
            Public MedianL As Double
            Public TopL As Double
            ''' <summary>Prozent der gezaehlten Bildpunkte ueber ToneSliderCurves.BrightShareLimitL.</summary>
            Public BrightShare As Double
            ''' <summary>Das Histogramm von L in Zehntelstufen (1001 Faecher), aus dem alle drei Werte
            ''' stammen. Damit laesst sich der Anteil nach einer Tonwertstufe neu bestimmen
            ''' (<see cref="ShareAboveAfter"/>); der Median wandert einfach durch die Stufe mit.</summary>
            Public Histogram As Long()
            Public Total As Long
            ''' <summary>Die Kurven von Tiefen und Lichtern nach dem ganzen Histogramm
            ''' (ToneSliderCurves.ShapeCurves), gesetzt von <see cref="PrepareShapeCurves"/>. Nothing,
            ''' wenn keine solche Regel vorliegt; dann gelten die Gruppen.</summary>
            Public ShadowCurves As Double()()
            Public HighlightCurves As Double()()

            ''' <summary>Rechnet die Kurven nach dem Histogramm, wie es NACH der Abbildung
            ''' <paramref name="map"/> (L auf L, steigend; Nothing fuer keine) bei den Tonzonen ankommt.
            ''' Einmal je Bild, nicht je Eintrag der Tabelle. <paramref name="highlightsShapeVersion"/>
            ''' ist die Fassung der Lichter des Rezepts (ImageAdjustments.HighlightsShapeVersion),
            ''' <paramref name="highlightsTopEnd"/> ihr oberes Ende (ImageAdjustments.HighlightsTopEnd).</summary>
            Public Sub PrepareShapeCurves(map As Func(Of Double, Double), Optional highlightsShapeVersion As Integer = 0,
                                          Optional highlightsTopEnd As Double = 1.0)
                ShadowCurves = Nothing
                HighlightCurves = Nothing
                If Histogram Is Nothing OrElse Total <= 0 Then Return
                Dim shape = New Double(1000) {}
                For k = 0 To Math.Min(1000, Histogram.Length - 1)
                    If Histogram(k) = 0 Then Continue For
                    Dim l = k / 10.0
                    If map IsNot Nothing Then l = map(l)
                    shape(Math.Max(0, Math.Min(1000, CInt(l * 10.0)))) += Histogram(k) / CDbl(Total)
                Next
                ShadowCurves = ToneSliderCurves.ShapeCurves("Shadows", shape)
                HighlightCurves = ToneSliderCurves.ShapeCurves("Highlights", shape, highlightsShapeVersion, highlightsTopEnd)
            End Sub

            Public ReadOnly Property IsMeasured As Boolean
                Get
                    Return MedianL > 0.0
                End Get
            End Property

            ''' <summary>Prozent der Bildpunkte, die NACH der Abbildung <paramref name="map"/> (L auf L,
            ''' steigend) ueber <paramref name="limitL"/> liegen. Ohne Histogramm der gemessene Anteil.</summary>
            Public Function ShareAboveAfter(map As Func(Of Double, Double), limitL As Double) As Double
                If Histogram Is Nothing OrElse Total <= 0 Then Return BrightShare
                Dim above = 0L
                For k = Histogram.Length - 1 To 0 Step -1
                    If map(k / 10.0) <= limitL Then Exit For
                    above += Histogram(k)
                Next
                Return 100.0 * above / Total
            End Function
        End Structure

        ''' <summary>Anteil der Bildpunkte unter der Spitze, die Weiss misst. Das 99.
        ''' Perzentil traf in der Kreuzprobe am besten (Weiss +100: 3,3 L gegen 3,8 bei 99,5 und 3,6
        ''' bei 98); geglaettet gemessen war es nicht besser. Diagnostics/Reglereichung/kennlinien.py
        ''' (TOP_PERCENTILE) muss denselben Wert tragen.</summary>
        Private Const ToneTopFraction As Double = 0.99

        ''' <summary>Was ein Faden beim Zaehlen in <see cref="MeasureToneReference"/> fuer sich hat.</summary>
        Private NotInheritable Class ToneMeasureLocal
            Public Counts As Long()
            Public Row As Byte()
            Public Total As Long
        End Class

        ''' <summary>Median und Spitze der Helligkeit L (CIE, 0 bis 100) eines Bildes, aus einem
        ''' Raster von rund 250 000 Bildpunkten; voll durchsichtige zaehlen nicht. Ungemessen, wenn
        ''' kein Bild da ist oder das Format nicht 8 Bit RGBA ist. Gelesen wird zeilenweise ueber den
        ''' nativen Zeiger, ohne das Bild zu kopieren.</summary>
        ''' <param name="negative">Eine Kette mit Filmumkehr (NegR, NegG, NegB): dann wird das POSITIV
        ''' gemessen, so wie es bei den Tonzonen ankommt; die hellen Stellen dort sind die dunklen des
        ''' Negativs. Ohne Umkehr oder Nothing das Bild selbst.
        ''' Halbtransparente Bildpunkte eines vormultiplizierten Bildes werden erst durch Alpha
        ''' geteilt, wie die Kette es vor dem Rechnen tut.</param>
        Friend Shared Function MeasureToneReference(bmp As SKBitmap, Optional negative As PointOpChain = Nothing) As ToneReference
            Dim none As ToneReference = Nothing
            If bmp Is Nothing OrElse bmp.Width <= 0 OrElse bmp.Height <= 0 Then Return none
            Dim rOff, bOff As Integer
            Select Case bmp.ColorType
                Case SKColorType.Bgra8888 : rOff = 2 : bOff = 0
                Case SKColorType.Rgba8888 : rOff = 0 : bOff = 2
                Case Else : Return none
            End Select
            Dim pixels = bmp.GetPixels()
            If pixels = IntPtr.Zero Then Return none
            Dim toLinear = Function(c As Double) If(c <= 0.04045, c / 12.92, Math.Pow((c + 0.055) / 1.055, 2.4))
            Dim linear = New Double(255) {}
            For i = 0 To 255
                linear(i) = toLinear(i / 255.0)
            Next
            ' Die Umkehr als Tabelle je Kanal, auf den Gammawert des Positivs. Einfarbig mischt die
            ' Kette die drei Gammawerte zu einem Grau (wie ApplyStagesBeforeToneZones).
            Dim inverts = negative IsNot Nothing AndAlso negative.NegR IsNot Nothing
            Dim dividesAlpha = bmp.AlphaType = SKAlphaType.Premul
            Dim negGamma As Double()() = Nothing
            Dim negLinear As Double()() = Nothing
            If inverts Then
                negGamma = New Double(2)() {}
                negLinear = New Double(2)() {}
                Dim tables = {negative.NegR, negative.NegG, negative.NegB}
                For ch = 0 To 2
                    negGamma(ch) = New Double(255) {}
                    negLinear(ch) = New Double(255) {}
                    For i = 0 To 255
                        Dim g = CDbl(SampleTable(tables(ch), CSng(i / 255.0)))
                        negGamma(ch)(i) = g
                        negLinear(ch)(i) = toLinear(Math.Max(0.0, Math.Min(1.0, g)))
                    Next
                Next
            End If
            ' DAS RASTER LIEGT AUF DEN SICHTBAREN BILDPUNKTEN, nicht auf der Bitmap. Dasselbe Objekt
            ' entsteht im Bildrender auf einer Ebene in Bildgroesse, im Kompositor auf einem knappen
            ' Bitmap. Mit Schrittweite und Ursprung aus den Bitmap-Massen sah das Raster dort andere
            ' Punkte, und eine duenne Linie auf einem grossen Bild konnte es ganz verfehlen: Weiss
            ' sah dann je nach Weg anders aus. Bei einem deckenden Bild ist das Rechteck die ganze
            ' Bitmap, und es bleibt wie zuvor.
            ' Eine Messmaske (WithToneMeasureMask) laesst nur den Teil eines Objekts zaehlen, der im
            ' Bild liegt: der Bildrender sieht auf seiner Ebene in Bildgroesse nichts anderes.
            Dim mask = If(_toneMeasureMask IsNot Nothing AndAlso _toneMeasureMaskWidth = bmp.Width AndAlso
                          _toneMeasureMaskHeight = bmp.Height AndAlso _toneMeasureMask.Length = bmp.Width * bmp.Height,
                          _toneMeasureMask, Nothing)
            Dim rowBytes = bmp.RowBytes
            Dim bounds = OpaqueBounds(pixels, bmp.Width, bmp.Height, rowBytes, mask)
            If bounds.IsEmpty Then Return none
            Dim stepSize = Math.Max(1, CInt(Math.Sqrt(CDbl(bounds.Width) * bounds.Height / 250000.0)))
            Dim histogram As Long() = Nothing
            Dim total = 0L
            ' DUENN BESETZT HEISST: JEDEN BILDPUNKT ZAEHLEN. Ein festes Raster kann sichtbare Punkte
            ' systematisch verfehlen: eine weisse Diagonale in einem grossen durchsichtigen Objekt
            ' liegt bei Schrittweite 4 auf keinem Rasterpunkt, ein einzelner schwarzer daneben schon,
            ' und Median und Spitze beschrieben Schwarz. Trifft das Raster weniger als ein Viertel
            ' seiner Punkte sichtbar, ist der Inhalt duenn, und der zweite Durchgang liest das ganze
            ' Rechteck. Ein deckendes Foto trifft fast jeden Rasterpunkt und bleibt beim Raster.
            Do
                histogram = New Long(1000) {}
                total = 0L
                ' VERSETZT: je Rasterzeile eine feste, pseudozufaellige Zeile in ihrer Zelle, je
                ' Zelle eine ebensolche Spalte. Ein Raster immer in der linken oberen Ecke sah ein
                ' regelmaessiges Muster nur von einer Seite: ein schwarz-weisses Schachbrett mit einem
                ' Bildpunkt je Feld traf bei Schrittweite 4 nur Schwarz. Der Versatz haengt allein an
                ' der Lage der Zelle im Rechteck, Bildrender und Kompositor sehen also dieselben Punkte.
                '
                ' DIE RASTERZEILEN ZAEHLEN NEBENEINANDER, jeder Faden in ein eigenes Histogramm, am
                ' Ende zusammengezaehlt. Es sind ganze Zahlen, die Summe ist also dieselbe wie der
                ' Reihe nach. Der Reihe nach kostete die Messung an einem Foto rund 8 ms und war
                ' damit der groesste Teil des Kettenbaus bei jedem Zugschritt mit Lichtern oder Tiefen.
                Dim jitter = stepSize > 1
                Dim gridStep = stepSize
                Dim counts = histogram
                Dim cellRows = (bounds.Height + gridStep - 1) \ gridStep
                Dim merge As New Object()
                Dim counted = 0L
                Parallel.For(0, cellRows,
                    Function() New ToneMeasureLocal With {.Counts = New Long(1000) {}, .Row = New Byte(rowBytes - 1) {}},
                    Function(cellRow As Integer, loopState As ParallelLoopState, local As ToneMeasureLocal) As ToneMeasureLocal
                    Dim counting = local.Counts
                    Dim rowBuffer = local.Row
                    Dim yCell = bounds.Top + cellRow * stepSize
                    Dim y = If(jitter, Math.Min(bounds.Bottom - 1, yCell + RasterJitter(cellRow, -1, stepSize)), yCell)
                    Marshal.Copy(IntPtr.Add(pixels, y * rowBytes), rowBuffer, 0, rowBytes)
                    Dim maskRow = y * bmp.Width
                    For xCell = bounds.Left To bounds.Right - 1 Step stepSize
                        Dim x = If(jitter, Math.Min(bounds.Right - 1, xCell + RasterJitter((xCell - bounds.Left) \ stepSize, cellRow, stepSize)), xCell)
                        Dim o = x * 4
                        If rowBuffer(o + 3) = 0 Then Continue For
                        If mask IsNot Nothing AndAlso mask(maskRow + x) = 0 Then Continue For
                        Dim lum As Double
                        Dim alpha = rowBuffer(o + 3)
                        If dividesAlpha AndAlso alpha < 255 Then
                            ' Wie die Kette: erst durch Alpha teilen, dann wie ein deckender Bildpunkt.
                            Dim r = Math.Min(1.0, rowBuffer(o + rOff) / CDbl(alpha))
                            Dim g = Math.Min(1.0, rowBuffer(o + 1) / CDbl(alpha))
                            Dim b = Math.Min(1.0, rowBuffer(o + bOff) / CDbl(alpha))
                            If inverts Then
                                r = SampleTable(negative.NegR, CSng(r))
                                g = SampleTable(negative.NegG, CSng(g))
                                b = SampleTable(negative.NegB, CSng(b))
                                If negative.NegMonochrome Then
                                    Dim gray = 0.299 * r + 0.587 * g + 0.114 * b
                                    r = gray : g = gray : b = gray
                                End If
                            End If
                            lum = 0.2126 * toLinear(Math.Max(0.0, Math.Min(1.0, r))) +
                                  0.7152 * toLinear(Math.Max(0.0, Math.Min(1.0, g))) +
                                  0.0722 * toLinear(Math.Max(0.0, Math.Min(1.0, b)))
                        ElseIf Not inverts Then
                            lum = 0.2126 * linear(rowBuffer(o + rOff)) + 0.7152 * linear(rowBuffer(o + 1)) + 0.0722 * linear(rowBuffer(o + bOff))
                        ElseIf negative.NegMonochrome Then
                            Dim gray = 0.299 * negGamma(0)(rowBuffer(o + rOff)) + 0.587 * negGamma(1)(rowBuffer(o + 1)) + 0.114 * negGamma(2)(rowBuffer(o + bOff))
                            lum = toLinear(Math.Max(0.0, Math.Min(1.0, gray)))
                        Else
                            lum = 0.2126 * negLinear(0)(rowBuffer(o + rOff)) + 0.7152 * negLinear(1)(rowBuffer(o + 1)) + 0.0722 * negLinear(2)(rowBuffer(o + bOff))
                        End If
                        Dim l = If(lum > 0.008856, 116.0 * Math.Pow(lum, 1.0 / 3.0) - 16.0, 903.3 * lum)
                        counting(Math.Max(0, Math.Min(1000, CInt(l * 10.0)))) += 1
                        local.Total += 1
                    Next
                    Return local
                    End Function,
                    Sub(local As ToneMeasureLocal)
                        SyncLock merge
                            For k = 0 To 1000
                                counts(k) += local.Counts(k)
                            Next
                            counted += local.Total
                        End SyncLock
                    End Sub)
                total = counted
                If stepSize > 1 Then
                    Dim gridPoints = CLng((bounds.Height + stepSize - 1) \ stepSize) * ((bounds.Width + stepSize - 1) \ stepSize)
                    If total * 4L < gridPoints Then
                        stepSize = 1
                        Continue Do
                    End If
                End If
                Exit Do
            Loop
            If total = 0 Then Return none
            Dim half = total \ 2
            Dim topCount = CLng(Math.Ceiling(total * ToneTopFraction))
            Dim result As New ToneReference With {.MedianL = 100.0, .TopL = 100.0, .Histogram = histogram, .Total = total}
            ' Ueber der Grenze heisst: Fach k mit k / 10 > Grenze, wie im Messwerkzeug (L > 70).
            Dim bright = 0L
            For k = CInt(Math.Floor(ToneSliderCurves.BrightShareLimitL * 10.0)) + 1 To 1000
                bright += histogram(k)
            Next
            result.BrightShare = 100.0 * bright / total
            Dim medianFound = False
            Dim acc = 0L
            For k = 0 To 1000
                acc += histogram(k)
                If Not medianFound AndAlso acc > half Then
                    result.MedianL = Math.Max(0.05, k / 10.0)
                    medianFound = True
                End If
                If acc >= topCount Then
                    result.TopL = Math.Max(0.05, k / 10.0)
                    Exit For
                End If
            Next
            Return result
        End Function

        ''' <summary>Fester Versatz 0 bis <paramref name="stepSize"/> - 1 fuer die Rasterzelle
        ''' (<paramref name="a"/>, <paramref name="b"/>), aus einer Ganzzahl-Streuung. In Long gerechnet:
        ''' VB wirft bei einem Ueberlauf der Integer-Multiplikation.</summary>
        Private Shared Function RasterJitter(a As Integer, b As Integer, stepSize As Integer) As Integer
            Dim h = (CLng(a) * 73856093L) Xor (CLng(b) * 19349663L) Xor 83492791L
            h = (h Xor (h >> 13)) And &H7FFFFFFFL
            h = (h * 1274126177L) And &H7FFFFFFFL
            Return CInt(h Mod stepSize)
        End Function

        ''' <summary>Das kleinste Rechteck um alle nicht voll durchsichtigen Bildpunkte einer 8-Bit-
        ''' RGBA-Bitmap; leer, wenn alle durchsichtig sind. Oben und unten bis zur ersten sichtbaren
        ''' Zeile, links und rechts je Zeile nur, bis der bisherige Rand erreicht ist: ein deckendes
        ''' Bild kostet damit zwei Bildpunkte je Zeile.
        '''
        ''' Ein kleines Objekt auf einer Ebene in Bildgroesse kostet dagegen fast die ganze Flaeche,
        ''' bevor es gefunden ist. Deshalb zeilenweise am Stueck kopiert und als Ganzzahl je
        ''' Bildpunkt geprueft (Alpha ist das oberste Byte), nicht Byte fuer Byte ueber den Zeiger:
        ''' das ist ein Kopieren in Speichergeschwindigkeit statt eines Aufrufs je Bildpunkt. Im
        ''' Verhaeltnis bleibt es klein, denn die Kette rechnet danach ohnehin jeden Bildpunkt der
        ''' Ebene.
        '''
        ''' Mit <paramref name="mask"/> zaehlt ein Bildpunkt nur, wo die Maske nicht 0 ist (siehe
        ''' WithToneMeasureMask).</summary>
        Private Shared Function OpaqueBounds(pixels As IntPtr, width As Integer, height As Integer,
                                             rowBytes As Integer, Optional mask As Byte() = Nothing) As SKRectI
            Const AlphaMask As Integer = &HFF000000
            Dim row = New Integer(width - 1) {}
            Dim loadRow = Sub(y As Integer)
                              Marshal.Copy(IntPtr.Add(pixels, y * rowBytes), row, 0, width)
                              If mask Is Nothing Then Return
                              Dim maskRow = y * width
                              For x = 0 To width - 1
                                  If mask(maskRow + x) = 0 Then row(x) = 0
                              Next
                          End Sub
            Dim top = -1
            For y = 0 To height - 1
                loadRow(y)
                For x = 0 To width - 1
                    If (row(x) And AlphaMask) <> 0 Then top = y : Exit For
                Next
                If top >= 0 Then Exit For
            Next
            If top < 0 Then Return SKRectI.Empty
            Dim bottom = top
            For y = height - 1 To top Step -1
                loadRow(y)
                Dim found = False
                For x = 0 To width - 1
                    If (row(x) And AlphaMask) <> 0 Then found = True : Exit For
                Next
                If found Then bottom = y : Exit For
            Next
            Dim left = width
            Dim right = -1
            For y = top To bottom
                ' Ein deckendes Bild hat beide Raender nach der ersten Zeile; dann gibt es nichts mehr
                ' zu lesen.
                If left = 0 AndAlso right = width - 1 Then Exit For
                loadRow(y)
                For x = 0 To Math.Min(left, width) - 1
                    If (row(x) And AlphaMask) <> 0 Then left = x : Exit For
                Next
                For x = width - 1 To right + 1 Step -1
                    If (row(x) And AlphaMask) <> 0 Then right = x : Exit For
                Next
            Next
            If right < left Then Return SKRectI.Empty
            Return New SKRectI(left, top, right + 1, bottom + 1)
        End Function

        ''' <summary>L (0 bis 100) eines Graus auf seinen sRGB-Gammawert, und zurueck.</summary>
        Private Shared Function LightnessToGrayV(l As Double) As Double
            Dim y = If(l > 8.0, Math.Pow((l + 16.0) / 116.0, 3.0), l / 903.3)
            y = Math.Max(0.0, Math.Min(1.0, y))
            Return If(y <= 0.0031308, 12.92 * y, 1.055 * Math.Pow(y, 1.0 / 2.4) - 0.055)
        End Function

        Private Shared Function GrayVToLightness(v As Double) As Double
            Dim c = Math.Max(0.0, Math.Min(1.0, v))
            Dim y = If(c <= 0.04045, c / 12.92, Math.Pow((c + 0.055) / 1.055, 2.4))
            Return If(y > 0.008856, 116.0 * Math.Pow(y, 1.0 / 3.0) - 16.0, 903.3 * y)
        End Function

        ' ── Dynamik, Farbmischer-Luminanz, Farbgradierung auf gemessener Staerke ─────────────
        ' Gemessen gegen eine verbreitete RAW-Entwicklung an 34 Aufnahmen (Diagnostics/
        ' Reglereichung): Faktor unserer Wirkung durch die Referenz, je Stellung. Die Werte hier sind
        ' die Kehrwerte; dazwischen wird linear geteilt.

        ''' <summary>Dynamik: unsere Formel wirkte bei +50 mit 0,81, bei +100 mit 0,59, bei -50 mit
        ''' 0,43 und bei -100 mit 0,53 der Referenz. Positiv ist der Rueckgabewert das v der Formel
        ''' sat * (1 + v * (1 - sat)) und darf ueber 1 gehen (die Kette klemmt sat); negativ der
        ''' Exponent k in sat * exp(k * (1 - sat)) (PointOpChain.VibranceExponential).</summary>
        Private Shared Function MeasuredVibrance(value As Single) As Single
            Dim v = Math.Max(-1.0, Math.Min(1.0, value / 100.0))
            If v >= 0 Then
                Return CSng(If(v <= 0.5, v / 0.5 * 0.62, 0.62 + (v - 0.5) / 0.5 * (1.7 - 0.62)))
            End If
            Return CSng(v * VibranceNegativeK)
        End Function

        ''' <summary>Exponent der negativen Dynamik bei -100 (linear im Reglerwert).</summary>
        Private Const VibranceNegativeK As Double = 3.2

        ' Positive Dynamik je Farbton, gemessen gegen dieselbe Referenz an 57 Aufnahmen
        ' (Diagnostics/Reglereichung, Stellungen dynamik+50 und dynamik+100): v der Formel
        ' sat * (1 + v * (1 - sat)), abgelesen am Ausgabebild der Referenz gegen ihr Nullbild, Median je
        ' Farbtonfeld zu 20 Grad und Saettigung bis 0,4, ueber die Bilder wieder der Median, leicht
        ' geglaettet (1/4, 1/2, 1/4 ueber die Nachbarfelder). Die Referenz schont Rot, Orange und Pink
        ' - die Hauttoene - deutlich und hebt Gruen bis Cyan am staerksten; die alte, ueber den Farbton
        ' gleiche Formel gab der Haut bei +50 das Dreifache (Dynamik wirkte wie Saettigung). Die
        ' negative Dynamik wirkt bei der Referenz ueber den Farbton gleich und bleibt bei
        ' MeasuredVibrance. Feld i hat seine Mitte bei 20 * i + 10 Grad.
        '
        ' NACHGEEICHT AN DER BUNTHEIT. Abgelesen war v an der HSL-Saettigung, und die Verstaerkung
        ' unten glich die fehlende Abdunklung durch mehr Farbe aus. Gemessen an der Buntheit in Lab
        ' (Median je Farbtonfeld, Saettigung 0,1 bis 0,5) lag die Dynamik dadurch fast ueberall zu
        ' hoch: Rot und Pink 1,7- bis 1,9-fach, Blau bis Violett 1,4- bis 1,6-fach, an Gesichtern
        ' (26 Portraets) 1,6-fach. Jedes Feld ist durch dieses Verhaeltnis geteilt, bei +50 und +100
        ' getrennt. Fuer 20 bis 40 Grad das geometrische Mittel aus Flaechen (1,17) und Gesichtern
        ' (1,65 bzw. 1,54): die Referenz schont Haut dort staerker als gleichfarbige Flaechen, und
        ' das laesst sich ueber den Farbton allein nicht nachbilden.
        Private Shared ReadOnly VibranceHue50 As Single() = {
            0.12F, 0.22F, 0.45F, 0.46F, 0.46F, 0.43F, 0.48F, 0.46F, 0.54F,
            0.59F, 0.46F, 0.3F, 0.28F, 0.31F, 0.36F, 0.34F, 0.23F, 0.12F}
        Private Shared ReadOnly VibranceHue100 As Single() = {
            0.49F, 0.89F, 1.82F, 1.93F, 1.91F, 1.74F, 1.92F, 1.85F, 2.16F,
            2.1F, 1.47F, 1.08F, 1.01F, 1.11F, 1.29F, 1.2F, 0.83F, 0.45F}

        ''' <summary>Verstaerkung der Tabellen, weil die Dynamik die Leuchtdichte haelt. Abgelesen
        ''' sind die Tabellen an einer Wirkung, die die Helligkeit mitnimmt; ohne sie fiel die Wirkung
        ''' bei +100 auf 11,9 gegen 14,9 der Referenz. Gemessen an 57 Aufnahmen, Abstand / Treffer:
        ''' 1,0 ergab 6,17 / 59 % bei +100 und 2,40 / 55 % bei +50, 1,25 ergab 6,15 / 59 % und
        ''' 2,23 / 58 %, 1,5 ergab 6,66 / 55 % und 2,43 / 54 %.</summary>
        Private Const VibranceLumaKeepGain As Double = 1.25

        ''' <summary>Positive Dynamik je Farbtonfeld: zwischen 0, +50 und +100 linear in den
        ''' gemessenen Tabellen. Werte ueber 100 (handbearbeitete Rezepte) werden auf 100 begrenzt.</summary>
        Private Shared Function MeasuredVibranceByHue(value As Single) As Single()
            Dim v = Math.Max(0.0, Math.Min(1.0, value / 100.0))
            Dim result(VibranceHue100.Length - 1) As Single
            For i = 0 To result.Length - 1
                result(i) = CSng(VibranceLumaKeepGain * If(v <= 0.5,
                                    v / 0.5 * VibranceHue50(i),
                                    VibranceHue50(i) + (v - 0.5) / 0.5 * (VibranceHue100(i) - VibranceHue50(i))))
            Next
            Return result
        End Function

        ''' <summary>v der positiven Dynamik am Farbton <paramref name="hue"/> (Grad), zwischen den
        ''' Feldmitten linear und ueber 0/360 Grad hinweg geschlossen.</summary>
        Private Shared Function SampleVibranceByHue(table As Single(), hue As Double) As Double
            Dim n = table.Length
            Dim position = hue / 20.0 - 0.5
            Dim lower = CInt(Math.Floor(position))
            Dim t = position - lower
            Dim i0 = ((lower Mod n) + n) Mod n
            Dim i1 = (i0 + 1) Mod n
            Return table(i0) + t * (table(i1) - table(i0))
        End Function

        ''' <summary>Farbmischer: die Luminanz je Band und Richtung gestaucht.
        ''' Unsere Wirkung lag bei +60 1,2- bis 2,9-fach, bei -60 2,1- bis 6,2-fach ueber der
        ''' Referenz. Farbton und Saettigung bleiben (Saettigung traf, der Farbton ist eine Frage der
        ''' Bandform, nicht der Staerke). Magenta ist nur ueber alle Bilder zusammen messbar: nach
        ''' unten -3,7 L bei der Referenz gegen -7,2 mit 0,3, also 0,15; nach oben das Mittel.
        ''' Eine leichte Kopie nur der 24 Bandwerte und der Fassung des Farbmischers; mehr liest
        ''' GetHslBandAdjustments nicht.</summary>
        Private Shared Function ReferenceHslLuminance(adj As ImageAdjustments) As ImageAdjustments
            ' Nach der Bandsuche im ProPhoto-HSV (ProPhotoBandHue) nachgemessen, 57 Bilder, je Band
            ' der alte Faktor mal Adobes Wirkung durch unsere bei +-60 (2026-10-27). Aqua und Magenta
            ' sind in den Messbildern zu schwach vertreten und behalten ihren Wert.
            Dim up = {0.585F, 0.614F, 0.509F, 0.488F, 0.34F, 0.698F, 0.741F, 0.57F}
            Dim down = {0.359F, 0.316F, 0.289F, 0.35F, 0.15F, 0.369F, 0.354F, 0.15F}
            ' In der Fassung 1 des Farbmischers (ImageAdjustments.MixerVersion) die dort geeichten
            ' Staerken der Luminanz, als feste Werte in MixerVersion1. Die Fassung geht in die Kopie mit:
            ' Bandlage (GetHslBandAdjustments) und Tor der Luminanz (Punktkette, Shader) lesen sie dort.
            If adj.UsesMixerVersion1() Then
                up = MixerVersion1.LuminanceUp
                down = MixerVersion1.LuminanceDown
            End If
            Dim S = Function(value As Single, band As Integer) value * If(value >= 0, up(band), down(band))
            Dim T = Function(value As Single, band As Integer) value * If(value >= 0, MixerSatUpGains(band), MixerSatDownGains(band))
            Return New ImageAdjustments With {
                .MixerVersion = If(adj.UsesMixerVersion1(), adj.MixerVersion, 0),
                .RedHue = adj.RedHue, .RedSaturation = T(adj.RedSaturation, 0), .RedLuminance = S(adj.RedLuminance, 0),
                .OrangeHue = adj.OrangeHue, .OrangeSaturation = T(adj.OrangeSaturation, 1), .OrangeLuminance = S(adj.OrangeLuminance, 1),
                .YellowHue = adj.YellowHue, .YellowSaturation = T(adj.YellowSaturation, 2), .YellowLuminance = S(adj.YellowLuminance, 2),
                .GreenHue = adj.GreenHue, .GreenSaturation = T(adj.GreenSaturation, 3), .GreenLuminance = S(adj.GreenLuminance, 3),
                .AquaHue = adj.AquaHue, .AquaSaturation = T(adj.AquaSaturation, 4), .AquaLuminance = S(adj.AquaLuminance, 4),
                .BlueHue = adj.BlueHue, .BlueSaturation = T(adj.BlueSaturation, 5), .BlueLuminance = S(adj.BlueLuminance, 5),
                .PurpleHue = adj.PurpleHue, .PurpleSaturation = T(adj.PurpleSaturation, 6), .PurpleLuminance = S(adj.PurpleLuminance, 6),
                .MagentaHue = adj.MagentaHue, .MagentaSaturation = T(adj.MagentaSaturation, 7), .MagentaLuminance = S(adj.MagentaLuminance, 7)}
        End Function

        ''' <summary>Staerke der Bandsaettigung je Band (Rot bis Magenta) nach UNTEN und OBEN: der
        ''' Kehrwert unserer Wirkung durch Adobes bei -60 und +60 (Rot unten aus -20, -40, -60), gemessen
        ''' mit der Bandsuche im ProPhoto-HSV an 57 Bildern (2026-10-27), aber NUR WO WIR ZU STARK SIND.
        ''' Abschwaechen half (Rot -60 66 auf 71 Prozent, Gelb +60 29 auf 41, Orange +60 36 auf 40),
        ''' Verstaerken schadete trotz dann passender Staerke (Blau +60 30 auf 21, Lila +60 45 auf 36,
        ''' Rot +60 30 auf 23): dort ist die Form anders, nicht die Staerke. Felder, damit die
        ''' Reglereichung sie per Reflexion setzen kann.</summary>
        Friend Shared MixerSatDownGains As Single() = {0.91F, 1.0F, 0.93F, 1.0F, 1.0F, 1.0F, 1.0F, 1.0F}
        Friend Shared MixerSatUpGains As Single() = {1.0F, 0.91F, 0.81F, 0.95F, 1.0F, 1.0F, 1.0F, 1.0F}

        ''' <summary>Toenung der Farbgradierung, gemessen an 34 Aufnahmen
        ''' (Diagnostics/Reglereichung/gradmodell.py): die Referenz legt einen GLEICHEN Farbversatz auf
        ''' alle Bildpunkte der Zone, statt sie zur Tonfarbe hin zu mischen; ihr Farbrad ist nicht der
        ''' HSL-Farbkreis; ihre Zonen sind breiter (Tiefen bis Y 0,9, Lichter ab Y 0,15); und die
        ''' Helligkeit aendert sich nur um den kleinen Anteil, den der Farbton selbst mitbringt, und
        ''' das nur in Mitten und Global (Tiefen und Lichter halten Y).
        ''' Gerechnet in Y/Cb/Cr (BT.601) auf den Gammawerten: der Versatz je Zone mal deren Gewicht an
        ''' der Helligkeit Y des Bildpunkts, alle vier Zonen addiert.</summary>
        Private Shared Sub ApplyColorGrade(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                              chain As PointOpChain)
            Dim y = GradeLuma(rr, gg, bb)
            Dim o = chain.SplitOffsets
            Dim wS = SampleGradeWeight(chain.SplitShadowTable, y)
            Dim wM = SampleGradeWeight(GradeMid, y)
            Dim wH = SampleGradeWeight(chain.SplitHighTable, y)
            Dim wG = SampleGradeWeight(GradeGlobal, y)
            Dim dY = wS * o(0) + wM * o(3) + wH * o(6) + wG * o(9) + SampleGradeWeight(chain.SplitLumTable, y)
            Dim dCb = wS * o(1) + wM * o(4) + wH * o(7) + wG * o(10)
            Dim dCr = wS * o(2) + wM * o(5) + wH * o(8) + wG * o(11)
            Dim dR = dY + dCr / 0.713F
            Dim dB = dY + dCb / 0.564F
            Dim dG = dY - (0.299F * dCr / 0.713F + 0.114F * dCb / 0.564F) / 0.587F
            rr = Clamp(rr + dR, 0.0F, 1.0F)
            gg = Clamp(gg + dG, 0.0F, 1.0F)
            bb = Clamp(bb + dB, 0.0F, 1.0F)
        End Sub

        ''' <summary>Die Helligkeit, an der die Farbgradierung ihre Zonen abliest.</summary>
        Private Shared Function GradeLuma(rr As Single, gg As Single, bb As Single) As Single
            Return 0.299F * rr + 0.587F * gg + 0.114F * bb
        End Function

        ''' <summary>Zonengewicht an der Helligkeit <paramref name="y"/>: 20 Stufen, linear dazwischen.</summary>
        Friend Shared Function SampleGradeWeight(table As Single(), y As Single) As Single
            Dim pos = y * table.Length - 0.5F
            If pos <= 0.0F Then Return table(0)
            If pos >= table.Length - 1 Then Return table(table.Length - 1)
            Dim i = CInt(Math.Floor(pos))
            Return table(i) + (table(i + 1) - table(i)) * (pos - i)
        End Function

        ''' <summary>Versatz dY, dCb, dCr einer Zone bei vollem Gewicht, aus dem Farbton der
        ''' Farbgradierung (Farbrad der Referenz, 30-Grad-Stufen, linear dazwischen) und ihrer
        ''' Saettigung (linear, gemessen 25/50/100). Schreibt nach <paramref name="target"/> ab
        ''' <paramref name="offset"/>.</summary>
        Private Shared Sub GradeVector(hue As Single, saturation As Single, target As Single(), offset As Integer)
            Dim h = ((hue Mod 360.0F) + 360.0F) Mod 360.0F
            Dim i = CInt(Math.Floor(h / 30.0F)) Mod 12
            Dim f = (h - i * 30.0F) / 30.0F
            Dim j = (i + 1) Mod 12
            Dim k = saturation / 50.0F
            For c = 0 To 2
                target(offset + c) = (GradeHue(i, c) + (GradeHue(j, c) - GradeHue(i, c)) * f) * k
            Next
        End Sub

        ''' Versatz dY, dCb, dCr je 30 Grad Farbton bei Saettigung 50 (gemessen, Mittel Y 0,2 bis 0,8).
        Private Shared ReadOnly GradeHue As Single(,) = {
            {-0.0089F, -0.0185F, 0.0996F}, {0.0184F, -0.0395F, 0.0628F}, {0.0427F, -0.0603F, 0.023F},
            {0.018F, -0.046F, -0.0335F}, {-0.0121F, -0.0288F, -0.0965F}, {-0.0112F, 0.0007F, -0.1094F},
            {-0.0107F, 0.0296F, -0.1226F}, {-0.0267F, 0.0435F, -0.0734F}, {-0.045F, 0.0578F, -0.0265F},
            {-0.0226F, 0.045F, 0.029F}, {-0.0044F, 0.0346F, 0.0808F}, {-0.0063F, 0.0081F, 0.0907F}}

        ''' Zonengewichte ueber Y in 20 Stufen, bezogen auf den globalen Versatz in der Bildmitte.
        Private Shared ReadOnly GradeGlobal As Single() = {0.142F, 0.365F, 0.491F, 0.616F, 0.745F, 0.872F, 0.967F, 1.06F, 1.151F, 1.171F, 1.103F, 1.118F, 1.1F, 1.033F, 0.88F, 0.801F, 0.719F, 0.573F, 0.395F, 0.155F}
        Private Shared ReadOnly GradeMid As Single() = {0.008F, 0.049F, 0.132F, 0.263F, 0.383F, 0.584F, 0.691F, 0.792F, 0.924F, 0.97F, 0.941F, 0.926F, 0.819F, 0.702F, 0.522F, 0.387F, 0.256F, 0.143F, 0.068F, 0.014F}

        ''' Tiefen und Lichter bei Ueberblendung 100 (so rechnet die Referenz auch, wenn ein Preset
        ''' keine Ueberblendung angibt) und 0, dazu bei Balance -50 und +50 (Ueberblendung 100).
        ''' Gemessen an 57 Aufnahmen, gg-*-h30-s50-* (Diagnostics/Reglereichung/stellungen.py).
        Private Shared ReadOnly GradeShadow100 As Single() = {0.316F, 0.821F, 0.997F, 1.291F, 1.405F, 1.428F, 1.423F, 1.453F, 1.360F, 1.263F, 1.104F, 0.993F, 0.840F, 0.698F, 0.563F, 0.425F, 0.292F, 0.171F, 0.081F, 0.022F}
        Private Shared ReadOnly GradeShadow0 As Single() = {0.285F, 0.698F, 0.769F, 0.842F, 0.816F, 0.721F, 0.580F, 0.424F, 0.293F, 0.181F, 0.097F, 0.053F, 0.028F, 0.016F, 0.016F, 0.010F, 0.004F, 0.002F, 0.001F, 0.002F}
        Private Shared ReadOnly GradeShadowBalM As Single() = {0.322F, 0.886F, 1.091F, 1.485F, 1.651F, 1.726F, 1.786F, 1.904F, 1.857F, 1.806F, 1.686F, 1.600F, 1.445F, 1.274F, 1.072F, 0.849F, 0.618F, 0.377F, 0.184F, 0.044F}
        Private Shared ReadOnly GradeShadowBalP As Single() = {0.302F, 0.714F, 0.819F, 0.961F, 1.003F, 0.963F, 0.887F, 0.849F, 0.742F, 0.645F, 0.522F, 0.439F, 0.352F, 0.281F, 0.219F, 0.163F, 0.109F, 0.060F, 0.032F, 0.009F}
        Private Shared ReadOnly GradeHigh100 As Single() = {0.010F, 0.055F, 0.129F, 0.263F, 0.377F, 0.556F, 0.638F, 0.833F, 0.873F, 0.997F, 1.146F, 1.250F, 1.365F, 1.434F, 1.390F, 1.363F, 1.283F, 1.058F, 0.749F, 0.279F}
        Private Shared ReadOnly GradeHigh0 As Single() = {0.001F, 0.000F, 0.001F, 0.004F, 0.020F, 0.046F, 0.053F, 0.066F, 0.070F, 0.090F, 0.157F, 0.220F, 0.356F, 0.491F, 0.620F, 0.764F, 0.875F, 0.829F, 0.633F, 0.247F}
        Private Shared ReadOnly GradeHighBalM As Single() = {0.004F, 0.013F, 0.048F, 0.114F, 0.182F, 0.288F, 0.325F, 0.445F, 0.460F, 0.545F, 0.665F, 0.751F, 0.867F, 0.953F, 0.974F, 1.019F, 1.029F, 0.912F, 0.677F, 0.265F}
        Private Shared ReadOnly GradeHighBalP As Single() = {0.026F, 0.149F, 0.291F, 0.542F, 0.746F, 0.961F, 1.098F, 1.350F, 1.403F, 1.521F, 1.640F, 1.715F, 1.782F, 1.790F, 1.662F, 1.557F, 1.409F, 1.125F, 0.781F, 0.287F}

        ''' Helligkeitsversatz dY der Zonen bei -50 und +50 (gemessen, gg-*-lum*), je 20 Stufen.
        Private Shared ReadOnly GradeLum As Single()() = {
            New Single() {-0.0115F, -0.0296F, -0.0363F, -0.0394F, -0.0403F, -0.0416F, -0.0382F, -0.0324F, -0.0239F, -0.0185F, -0.0147F, -0.0122F, -0.0098F, -0.0081F, -0.0061F, -0.0044F, -0.0029F, -0.0016F, -0.0007F, -0.0003F}, New Single() {0.0581F, 0.0582F, 0.0562F, 0.0501F, 0.0454F, 0.0405F, 0.0318F, 0.0239F, 0.0173F, 0.0128F, 0.0104F, 0.0086F, 0.0069F, 0.0055F, 0.0042F, 0.0029F, 0.0018F, 0.0009F, 0.0003F, -0.0001F},
            New Single() {0.0002F, -0.0002F, -0.0011F, -0.0033F, -0.0071F, -0.0127F, -0.0209F, -0.0293F, -0.0364F, -0.0416F, -0.0441F, -0.0427F, -0.0377F, -0.0320F, -0.0241F, -0.0169F, -0.0104F, -0.0052F, -0.0020F, -0.0006F}, New Single() {0.0002F, 0.0008F, 0.0021F, 0.0049F, 0.0087F, 0.0147F, 0.0233F, 0.0313F, 0.0375F, 0.0416F, 0.0433F, 0.0414F, 0.0361F, 0.0299F, 0.0217F, 0.0145F, 0.0085F, 0.0040F, 0.0013F, -0.0001F},
            New Single() {0.0001F, -0.0000F, -0.0003F, -0.0008F, -0.0012F, -0.0015F, -0.0025F, -0.0041F, -0.0061F, -0.0081F, -0.0101F, -0.0138F, -0.0206F, -0.0283F, -0.0377F, -0.0462F, -0.0537F, -0.0585F, -0.0598F, -0.0563F}, New Single() {0.0001F, 0.0002F, 0.0006F, 0.0014F, 0.0022F, 0.0032F, 0.0043F, 0.0059F, 0.0083F, 0.0105F, 0.0142F, 0.0193F, 0.0269F, 0.0340F, 0.0423F, 0.0477F, 0.0490F, 0.0434F, 0.0313F, 0.0117F},
            New Single() {-0.0047F, -0.0118F, -0.0164F, -0.0209F, -0.0253F, -0.0302F, -0.0347F, -0.0386F, -0.0410F, -0.0430F, -0.0447F, -0.0453F, -0.0448F, -0.0440F, -0.0414F, -0.0380F, -0.0332F, -0.0265F, -0.0181F, -0.0069F}, New Single() {0.0067F, 0.0138F, 0.0182F, 0.0231F, 0.0281F, 0.0338F, 0.0378F, 0.0408F, 0.0425F, 0.0438F, 0.0448F, 0.0448F, 0.0439F, 0.0420F, 0.0388F, 0.0345F, 0.0293F, 0.0224F, 0.0147F, 0.0049F}}

        ''' <summary>Baut die Zonentabellen einer Farbgradierung: Tiefen und
        ''' Lichter linear zwischen Ueberblendung 0 und 100, die Balance als gemessene Abweichung bei
        ''' -50/+50 linear dazu (bei +-100 doppelt); die Helligkeit aller vier Zonen als Summe ihrer
        ''' gemessenen Kurven, je nach Vorzeichen, linear im Wert.</summary>
        Private Shared Sub BuildColorGradeTables(adj As ImageAdjustments, chain As PointOpChain)
            Dim t = Clamp(adj.ColorGradeBlending, 0, 100) / 100.0F
            Dim b = Clamp(adj.ColorGradeBalance, -100, 100) / 50.0F
            chain.SplitShadowTable = BlendGradeTable(GradeShadow0, GradeShadow100, GradeShadowBalM, GradeShadowBalP, t, b)
            chain.SplitHighTable = BlendGradeTable(GradeHigh0, GradeHigh100, GradeHighBalM, GradeHighBalP, t, b)
            Dim lums = {adj.ColorGradeShadowLuminance, adj.ColorGradeMidtoneLuminance,
                        adj.ColorGradeHighlightLuminance, adj.ColorGradeGlobalLuminance}
            Dim lum = New Single(19) {}
            For z = 0 To 3
                If lums(z) = 0.0F Then Continue For
                Dim curve = GradeLum(z * 2 + If(lums(z) > 0, 1, 0))
                Dim k = Clamp(lums(z), -100, 100) / 50.0F
                If k < 0 Then k = -k
                For i = 0 To 19
                    lum(i) += curve(i) * k
                Next
            Next
            chain.SplitLumTable = lum
        End Sub

        Private Shared Function BlendGradeTable(zero As Single(), full As Single(), balM As Single(), balP As Single(),
                                                t As Single, b As Single) As Single()
            Dim result = New Single(19) {}
            For i = 0 To 19
                Dim v = zero(i) + (full(i) - zero(i)) * t
                v += If(b < 0, (balM(i) - full(i)) * -b, (balP(i) - full(i)) * b)
                result(i) = Math.Max(0.0F, v)
            Next
            Return result
        End Function

        ''' <summary>Punkt- und Kanalkurven im Raum der Referenz. Gemessen an 20 Aufnahmen
        ''' (Diagnostics/Reglereichung/kurvenraum.py) wendet die Referenz ihre Kurven in ProPhoto-
        ''' Primaerfarben mit sRGB-Gammakurve an: eine Rot-Kanalkurve lag so 2,1 dE neben ihr, im
        ''' sRGB-Gamma 7,8, eine Blau-Kurve 1,8 gegen 3,5; die Masterkurve 2,5 gegen 2,8. Hin ueber
        ''' Linearlicht und die Primaermatrix (Zeilen auf 1 normiert, Grau bleibt grau), Kurven je
        ''' Kanal, zurueck und auf sRGB geklemmt.</summary>
        Private Shared Sub ApplyCurvesInMelissa(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                sr As Single(), sg As Single(), sb As Single(),
                                                master As Single(),
                                                toLinear As Single(), toGamma As Single())
            Dim lr = SampleTable(toLinear, rr)
            Dim lg = SampleTable(toLinear, gg)
            Dim lb = SampleTable(toLinear, bb)
            Dim pr = 0.529214F * lr + 0.330063F * lg + 0.140723F * lb
            Dim pg = 0.098324F * lr + 0.873625F * lg + 0.028051F * lb
            Dim pb = 0.016879F * lr + 0.117714F * lg + 0.865407F * lb
            pr = SampleTable(toGamma, Clamp(pr, 0.0F, 1.0F))
            pg = SampleTable(toGamma, Clamp(pg, 0.0F, 1.0F))
            pb = SampleTable(toGamma, Clamp(pb, 0.0F, 1.0F))
            If master IsNot Nothing Then MasterCurveByExtremes(pr, pg, pb, master)
            pr = SampleTable(sr, pr)
            pg = SampleTable(sg, pg)
            pb = SampleTable(sb, pb)
            pr = SampleTable(toLinear, pr)
            pg = SampleTable(toLinear, pg)
            pb = SampleTable(toLinear, pb)
            Dim nr = 2.034515F * pr - 0.727257F * pg - 0.307258F * pb
            Dim ng = -0.228704F * pr + 1.23143F * pg - 0.002726F * pb
            Dim nb = -0.008573F * pr - 0.153316F * pg + 1.161889F * pb
            rr = SampleTable(toGamma, Clamp(nr, 0.0F, 1.0F))
            gg = SampleTable(toGamma, Clamp(ng, 0.0F, 1.0F))
            bb = SampleTable(toGamma, Clamp(nb, 0.0F, 1.0F))
        End Sub

        ''' <summary>Die Hauptkurve nach der RGBTone-Regel auf den gammakodierten ProPhoto-Werten:
        ''' hellster und dunkelster Kanal durch die Kurve, der mittlere an derselben Stelle zwischen
        ''' beiden (siehe <see cref="PointOpChain.MelissaMaster"/>). Grau bleibt dabei je Kanal
        ''' dieselbe Kurve.</summary>
        Private Shared Sub MasterCurveByExtremes(ByRef r As Single, ByRef g As Single, ByRef b As Single,
                                                 master As Single())
            Dim hi = Math.Max(r, Math.Max(g, b))
            Dim lo = Math.Min(r, Math.Min(g, b))
            Dim hiOut = SampleTable(master, hi)
            If hi - lo < 0.0000001F Then
                r = hiOut : g = hiOut : b = hiOut
                Return
            End If
            Dim loOut = SampleTable(master, lo)
            Dim k = (hiOut - loOut) / (hi - lo)
            r = loOut + (r - lo) * k
            g = loOut + (g - lo) * k
            b = loOut + (b - lo) * k
        End Sub

        ''' <summary>MESSVERSUCH, ab Werk aus: der Farbmischer im HSV von LINEAREM ProPhoto statt in
        ''' HSL von sRGB. Messungen am Referenzprogramm legen ihn dort hin: ein Farbtonregler laesst HSV-Saettigung und Wert
        ''' in diesem Raum unveraendert. Gesetzt nur von der Reglereichung (REGLER_MISCHER_PROPHOTO)
        ''' und von der Vergleichspruefung Diagnostics/Mischershader; in der Anwendung bleibt er aus.
        ''' Der Shader rechnet den Zweig mit (mixerProPhotoPixel), solange die Kodierung linear bleibt
        ''' und die Luminanz auf dem alten Weg (CanRunPointOpChainShader).
        '''
        ''' Die Bandmitten sind die Nennwerte des Referenzprogramms im ProPhoto-HSV; fuenf der acht
        ''' gemessenen Mitten in sRGB-HSL (ReferenceBandFrom) sind deren Abbild auf 2 bis 5 Grad.
        ''' Die Luminanz folgt dem Regler nicht linear (beim Abdunkeln mit Exponent 1,6, beim
        ''' Aufhellen 0,79) und wirkt als Faktor auf den Wert; die
        ''' Staerken sind Startwerte fuer die Eichung.</summary>
        Friend Shared MixerInProPhoto As Boolean = False
        Friend Shared MixerProPhotoCenters As Double() = {0.0, 30.0, 60.0, 120.0, 180.0, 240.0, 270.0, 300.0}
        ''' <summary>Grad je Reglerschritt des Farbtons im ProPhoto-HSV.</summary>
        Friend Shared MixerProPhotoHueGain As Double = 1.0
        ''' <summary>Log2 des Werts bei Luminanz -100 bzw. +100 (Betrag).</summary>
        Friend Shared MixerProPhotoLumDown As Double = 1.0
        Friend Shared MixerProPhotoLumUp As Double = 0.6
        ''' <summary>Verstaerkung der Saettigung nach unten bzw. oben (1 = Reglerwert wie er ist).</summary>
        Friend Shared MixerProPhotoSatDown As Double = 1.0
        Friend Shared MixerProPhotoSatUp As Double = 1.0
        ''' <summary>HSV-Saettigung der Fuehrungsfarbe, ab der ein Band voll greift; darunter
        ''' smoothstep gegen 0, damit kein Band ein Grau bewegt.</summary>
        Friend Shared MixerProPhotoGate As Double = 0.1
        ''' <summary>Zusaetzlich das Tor des alten Wegs an der echten Buntheit in sRGB (siehe
        ''' ApplyMixerInProPhoto).</summary>
        Friend Shared MixerProPhotoChromaGate As Boolean = True
        ''' <summary>Buntheit, ab der dieses Tor voll oeffnet (wie im alten Weg 0,2).</summary>
        Friend Shared MixerProPhotoChromaGateFull As Double = 0.2
        ''' <summary>Staerken JE BAND (Rot, Orange, Gelb, Gruen, Aqua, Blau, Lila, Magenta), mal den
        ''' Gesamtwerten oben. Aus der zweiten Runde (2026-10-25, 57 Bilder, je Stellung +-60): der
        ''' Kehrwert des gemessenen Faktors. Aqua beim Farbton auf 2,5 gedeckelt (gemessen 0,25, der
        ''' Treffer blieb dort aber auch bei gleicher Staerke niedrig); Magenta hat nur bei
        ''' Saettigung -60 genug Bildpunkte, sonst 1 bzw. der Gesamtwert.</summary>
        Friend Shared MixerProPhotoHueGains As Double() = {0.97, 1.02, 0.77, 2.2, 2.5, 1.63, 2.35, 1.0}
        ''' <summary>Der Farbton nach UNTEN, je Band. Lila traf in Runde zwei mit 1,0 bei -60 noch 41
        ''' Prozent, in Runde drei mit 2,35 nur 8; nach oben gewann es mit 2,35 (15 auf 40). Die
        ''' uebrigen Baender gewannen in Runde drei in beide Richtungen.</summary>
        Friend Shared MixerProPhotoHueDownGains As Double() = {0.97, 1.02, 0.77, 2.2, 2.5, 1.63, 1.0, 1.0}
        ''' <summary>Die Saettigung nach UNTEN auf dem bisherigen Weg (HSL von sRGB, Band und Tor wie
        ''' dort), nach oben im ProPhoto-HSV. Bei -60 traf der bisherige Weg Gruen, Gelb und Rot besser
        ''' (65, 55, 68 gegen 56, 44, 66 Prozent).</summary>
        Friend Shared MixerProPhotoSatDownFromHsl As Boolean = False
        ''' <summary>Dasselbe JE BAND (Rot, Orange, Gelb, Gruen, Aqua, Blau, Lila, Magenta). Runde vier
        ''' (2026-10-25, Saettigung -60): der alte Weg traf Gruen, Gelb und Rot besser (65, 55, 68
        ''' gegen 56, 44, 66 Prozent), der ProPhoto-HSV Blau, Magenta, Orange und Lila (50, 47, 61, 46
        ''' gegen 43, 20, 54, 37). Mit MixerProPhotoSatDownFromHsl gilt der alte Weg fuer alle.</summary>
        Friend Shared MixerProPhotoSatDownFromHslBands As Boolean() = {True, False, True, True, False, False, False, False}

        ''' <summary>Gilt fuer dieses Band die Entsaettigung auf dem alten Weg?</summary>
        Private Shared Function SatDownOnHsl(band As Integer) As Boolean
            Return MixerProPhotoSatDownFromHsl OrElse MixerProPhotoSatDownFromHslBands(band)
        End Function

        ''' <summary>Die Bandwerte fuer die Entsaettigung auf dem alten Weg: nur die negativen
        ''' Saettigungen der Baender, die ihn nehmen (SatDownOnHsl), alles andere null.</summary>
        Private Shared Function BuildHslDownReference(adj As ImageAdjustments) As ImageAdjustments
            Dim d = Function(value As Single, band As Integer) If(value < 0 AndAlso SatDownOnHsl(band), value, 0.0F)
            Return New ImageAdjustments With {
                .RedSaturation = d(adj.RedSaturation, 0), .OrangeSaturation = d(adj.OrangeSaturation, 1),
                .YellowSaturation = d(adj.YellowSaturation, 2), .GreenSaturation = d(adj.GreenSaturation, 3),
                .AquaSaturation = d(adj.AquaSaturation, 4), .BlueSaturation = d(adj.BlueSaturation, 5),
                .PurpleSaturation = d(adj.PurpleSaturation, 6), .MagentaSaturation = d(adj.MagentaSaturation, 7)}
        End Function
        Friend Shared MixerProPhotoSatDownGains As Double() = {0.625, 0.743, 0.556, 1.25, 0.915, 0.72, 0.904, 0.735}
        Friend Shared MixerProPhotoSatUpGains As Double() = {0.33, 0.435, 0.36, 0.698, 0.6, 0.577, 0.75, 0.6}
        ''' <summary>Die Luminanz auf dem bisherigen Weg (HSL von sRGB, geeichte Faktoren, Tor und
        ''' Bandlage wie dort) statt als Faktor auf den HSV-Wert. In Runde zwei traf die Luminanz im
        ''' ProPhoto-HSV auch bei richtiger Staerke schlechter (Treffer 21 bis 35 statt 36 bis 46
        ''' Prozent bei Rot und Blau): die Form ist dort eine andere.</summary>
        Friend Shared MixerProPhotoLumFromHsl As Boolean = True
        ''' <summary>Kodierung der ProPhoto-Werte vor HSV: 0 linear, 1 Gamma 1,8 (ProPhoto nach Norm),
        ''' 2 sRGB-Kurve (wie die Kurven der Referenz, ApplyCurvesInMelissa). Eine Farbtondrehung
        ''' laesst groessten und kleinsten Kanal bei JEDER Kodierung stehen; was sich unterscheidet,
        ''' sind der Farbton eines Bildpunkts und wie Saettigung und Wert auf eine Aenderung
        ''' reagieren.</summary>
        Friend Shared MixerProPhotoEncoding As Integer = 0

        Private Shared Function EncodeProPhoto(v As Double) As Double
            If v <= 0.0 Then Return 0.0
            Select Case MixerProPhotoEncoding
                Case 1 : Return Math.Pow(v, 1.0 / 1.8)
                Case 2 : Return PointColorMath.SrgbEncode(Math.Min(1.0, v))
                Case Else : Return v
            End Select
        End Function

        Private Shared Function DecodeProPhoto(v As Double) As Double
            If v <= 0.0 Then Return 0.0
            Select Case MixerProPhotoEncoding
                Case 1 : Return Math.Pow(v, 1.8)
                Case 2 : Return PointColorMath.SrgbDecode(Math.Min(1.0, v))
                Case Else : Return v
            End Select
        End Function

        ''' <summary>Der Farbmischer im HSV von linearem ProPhoto, auf einem Bildpunkt in sRGB mit
        ''' Gamma (rein und raus). Band und Tor aus der Fuehrungsfarbe, wie im sRGB-Zweig.</summary>
        Private Shared Sub ApplyMixerInProPhoto(ByRef r As Double, ByRef g As Double, ByRef b As Double,
                                                guideR As Double, guideG As Double, guideB As Double,
                                                adj As ImageAdjustments)
            Dim pr = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, r)))
            Dim pg = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, g)))
            Dim pb = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, b)))
            PointColorMath.Transform(PointColorMath.SrgbToProPhoto, pr, pg, pb)
            pr = EncodeProPhoto(pr) : pg = EncodeProPhoto(pg) : pb = EncodeProPhoto(pb)
            Dim h As Double, s As Double, v As Double
            If Not PointColorMath.ToHsv(pr, pg, pb, h, s, v) Then Return

            Dim qr = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, guideR)))
            Dim qg = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, guideG)))
            Dim qb = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, guideB)))
            PointColorMath.Transform(PointColorMath.SrgbToProPhoto, qr, qg, qb)
            qr = EncodeProPhoto(qr) : qg = EncodeProPhoto(qg) : qb = EncodeProPhoto(qb)
            Dim gh As Double, gs As Double, gv As Double
            If Not PointColorMath.ToHsv(qr, qg, qb, gh, gs, gv) Then Return

            Dim gate = Math.Min(1.0, gs / MixerProPhotoGate)
            gate = gate * gate * (3.0 - 2.0 * gate)
            If MixerProPhotoChromaGate Then
                ' Dazu das Tor des alten Wegs: die echte Buntheit der Fuehrung in sRGB (max - min),
                ' voll ab 0,2. Die HSV-Saettigung im linearen Raum ist gerade in tiefen Schatten auch bei
                ' Rauschen gross; ohne dieses Tor faerbte ein Kanalkurven-Preset die dunklen Flaechen der
                ' Konzertbilder rot (Tiefen R +8 statt +4 gegen den Export).
                Dim chroma = Math.Max(guideR, Math.Max(guideG, guideB)) - Math.Min(guideR, Math.Min(guideG, guideB))
                Dim cg = Math.Min(1.0, Math.Max(0.0, chroma) / MixerProPhotoChromaGateFull)
                gate *= cg * cg * (3.0 - 2.0 * cg)
            End If
            If gate <= 0.0 Then Return

            Dim hueShift As Single = 0, satShift As Single = 0, lumShift As Single = 0
            GetBandAdjustmentsAt(gh * 180.0 / Math.PI, MixerProPhotoCenters, adj, hueShift, satShift, lumShift)

            h += hueShift * MixerProPhotoHueGain * gate * Math.PI / 180.0
            Dim sa = satShift * gate / 100.0
            s = ApplyHslSaturationGain(s, sa * If(sa < 0.0, MixerProPhotoSatDown, MixerProPhotoSatUp))
            ' Mit MixerProPhotoLumFromHsl rechnet der Aufrufer die Luminanz danach auf dem alten Weg.
            Dim a = If(MixerProPhotoLumFromHsl, 0.0, Math.Max(-1.0, Math.Min(1.0, lumShift * gate / 100.0)))
            If a < 0.0 Then
                v *= Math.Pow(2.0, -MixerProPhotoLumDown * Math.Pow(-a, 1.6))
            ElseIf a > 0.0 Then
                v *= Math.Pow(2.0, MixerProPhotoLumUp * Math.Pow(a, 0.79))
            End If

            PointColorMath.FromHsv(h, s, v, pr, pg, pb)
            pr = DecodeProPhoto(pr) : pg = DecodeProPhoto(pg) : pb = DecodeProPhoto(pb)
            PointColorMath.Transform(PointColorMath.ProPhotoToSrgb, pr, pg, pb)
            r = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, pr)))
            g = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, pg)))
            b = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, pb)))
        End Sub

        ''' <summary>Wie GetHslBandAdjustments, mit eigenen Bandmitten (aufsteigend, Grad) und den
        ''' Staerken je Band (MixerProPhotoHueGains, MixerProPhotoSatDownGains/UpGains) schon auf den
        ''' Bandwerten, bevor zwischen zwei Baendern gemischt wird.</summary>
        Private Shared Sub GetBandAdjustmentsAt(hue As Double, centers As Double(), adj As ImageAdjustments,
                                                ByRef hueShift As Single, ByRef satShift As Single, ByRef lumShift As Single)
            Dim h = ((hue Mod 360.0) + 360.0) Mod 360.0
            Dim lo = 7
            For k = 0 To 7
                If h < centers(k) Then
                    lo = (k + 7) Mod 8
                    Exit For
                End If
            Next
            Dim hi = (lo + 1) Mod 8
            Dim span = centers(hi) - centers(lo)
            If span <= 0.0 Then span += 360.0
            Dim pos = h - centers(lo)
            If pos < 0.0 Then pos += 360.0
            Dim t = If(span > 0.0, pos / span, 0.0)
            If t < 0.0 Then t = 0.0 Else If t > 1.0 Then t = 1.0
            Dim w = CSng(t * t * (3.0 - 2.0 * t))
            Dim h0, s0, l0, h1, s1, l1 As Single
            GetHslBandValues(lo, adj, h0, s0, l0)
            GetHslBandValues(hi, adj, h1, s1, l1)
            h0 = CSng(h0 * If(h0 < 0, MixerProPhotoHueDownGains(lo), MixerProPhotoHueGains(lo)))
            h1 = CSng(h1 * If(h1 < 0, MixerProPhotoHueDownGains(hi), MixerProPhotoHueGains(hi)))
            ' Mit MixerProPhotoSatDownFromHsl rechnet der Aufrufer die Entsaettigung auf dem alten Weg.
            If s0 < 0 AndAlso SatDownOnHsl(lo) Then s0 = 0
            If s1 < 0 AndAlso SatDownOnHsl(hi) Then s1 = 0
            s0 = CSng(s0 * If(s0 < 0, MixerProPhotoSatDownGains(lo), MixerProPhotoSatUpGains(lo)))
            s1 = CSng(s1 * If(s1 < 0, MixerProPhotoSatDownGains(hi), MixerProPhotoSatUpGains(hi)))
            hueShift = h0 + (h1 - h0) * w
            satShift = s0 + (s1 - s0) * w
            lumShift = l0 + (l1 - l0) * w
        End Sub

        ''' <summary>Farbton fuer die Bandsuche des Farbmischers. Gemessen an 34 Aufnahmen
        ''' (Diagnostics/Reglereichung/bandlage.py) liegen die Baender der Referenz anders auf dem
        ''' Farbkreis: Orange bis Aqua rund 12 bis 15 Grad tiefer, Lila und Magenta rund 9 Grad
        ''' hoeher, Rot und Blau gleich. Der Farbton wird stueckweise linear so verschoben, dass die
        ''' gemessenen Bandmitten der Referenz auf die gemessenen Mitten unseres Farbmischers fallen;
        ''' die Breiten folgen den Abstaenden. Nur fuer die SUCHE, verschoben wird der echte Farbton.</summary>
        Private Shared Function ReferenceBandHue(h As Double) As Double
            Return WarpCircular(h, ReferenceBandFrom, ReferenceBandTo)
        End Function

        Private Shared ReadOnly ReferenceBandFrom As Double() = {18.6, 53.8, 108.8, 156.4, 226.9, 278.4, 324.0, 354.5}
        Private Shared ReadOnly ReferenceBandTo As Double() = {30.5, 68.7, 120.1, 171.1, 224.2, 270.2, 314.6, 355.5}

        ''' <summary>DIE BAENDER DER REFERENZ LIEGEN IM HSV VON LINEAREM PROPHOTO. Gemessen gegen den
        ''' DNG-Konverter (2026-10-27, Diagnostics/Reglereichung/bandgewicht.py und bandmitten.py, 80
        ''' Bilder, Saettigung -60 je Band): dort haengt das Bandgewicht kaum an der Buntheit (Rot bei
        ''' 340 bis 350 Grad 0,46 / 0,44 / 0,44 fuer schwache, mittlere und kraeftige Farbe), im HSL von
        ''' sRGB stark (0,44 / 0,72 / 0,85). Die Verschiebung ReferenceBandHue war an mittelbunten
        ''' Farben gemessen und traf kraeftige nicht: tiefes Buehnenrot liegt im sRGB-HSL bei rund 328
        ''' Grad, also im Magenta-Band, und der Rot-Regler erreichte es kaum (Rot -60 bei C* ueber 50:
        ''' 0,83 der Buntheit statt 0,58).
        '''
        ''' Gesucht wird das Band deshalb am ProPhoto-Farbton; die gemessenen Bandmitten dort gehen auf
        ''' die Anker des Farbmischers (HslBandCenters), dazwischen linear. Nur fuer die SUCHE: Farbton,
        ''' Saettigung und Luminanz werden weiter im HSL von sRGB verschoben, wo ihre Staerken geeicht
        ''' sind. Dieselbe Rechnung steht im Shader der Punktkette (proPhotoHue).</summary>
        Private Shared ReadOnly ProPhotoBandFrom As Double() = {0.3, 29.8, 59.3, 99.9, 154.7, 229.3, 276.7, 323.0}

        ''' <summary>Messschalter fuer die Reglereichung (REGLER_MISCHER_ALT): False stellt auf dem
        ''' Prozessor die alte Bandsuche (ReferenceBandHue im HSL von sRGB) und das Tor auch fuer die
        ''' Entsaettigung wieder her, damit beide Fassungen aus demselben Bau verglichen werden. Die
        ''' Anwendung setzt ihn nie.</summary>
        Friend Shared MixerBandsInProPhoto As Boolean = True

        ''' <summary>DIE KURVEN LAUFEN HINTER DEM FARBMISCHER, sobald beide im Rezept stehen, wie bei
        ''' der Referenz. Gemessen an TEL_0674 mit einem Kanalkurven-Preset gegen den DNG-Konverter (2026-10-27,
        ''' Teil-Presets "ohne HSL" gegen "alle"): das Teal, das die Kurven des Presets in die Tiefen
        ''' legen, laesst der Farbmischer der Referenz trotz Aqua -36 und Gruen -62 stehen (Buntheit
        ''' danach 0,96 bis 1,01), weil er das Bild VOR den Kurven sieht; unser Mischer hinter den
        ''' Kurven nahm ihm 0,72 bis 0,60. Nur die Punkt- und Kanalkurven wandern: die Tonregler bleiben
        ''' davor, samt dem Saettigungs-Restore, den der Schatten-Lift braucht. Mit Kurven liegen die
        ''' Tonregler ohnehin in ToneBefore und den Tonzonen, die Skalartabellen sind dann reine
        ''' Kurventabellen. Ohne Farbmischer bleibt alles wie vorher. Auch die Fuehrungsfarbe des
        ''' Mischers sieht so das Bild vor den Kurven. Derselbe Schalter im Shader (deferCurves).</summary>
        Friend Shared Function CurvesAfterMixer(chain As PointOpChain) As Boolean
            Return CurvesAfterMixerEnabled AndAlso chain.CurvesInMelissa AndAlso chain.Hsl IsNot Nothing
        End Function

        ''' <summary>Messversuch (REGLER_MISCHER_SAT_PROPHOTO): die Bandsaettigung als Faktor auf die
        ''' HSV-Saettigung in linearem ProPhoto statt auf die HSL-Saettigung von sRGB, mit derselben
        ''' Kennlinie (ApplyHslSaturationGain). Nur auf dem Prozessor; die Anwendung setzt ihn nie.</summary>
        Friend Shared MixerSatInProPhotoHsv As Boolean = False

        ''' <summary>Daempfung dazu (REGLER_MISCHER_SAT_PROPHOTO_STAERKE), Faktor auf den Reglerwert.</summary>
        Friend Shared MixerSatProPhotoStrength As Double = 1.0

        ''' <summary>Wendet <paramref name="amount"/> auf die HSV-Saettigung der Farbe in linearem
        ''' ProPhoto an: Wert und Farbton bleiben, die Kanaele ruecken anteilig zum groessten hin oder
        ''' von ihm weg. Ein- und Ausgabe als HSL von sRGB.</summary>
        Private Shared Sub ApplySaturationInProPhotoHsv(ByRef h As Double, ByRef sat As Double, ByRef lum As Double, amount As Double)
            Dim r As Double, g As Double, b As Double
            HslToRgbF(h, sat, lum, r, g, b)
            Dim lr = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, r)))
            Dim lg = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, g)))
            Dim lb = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, b)))
            Dim pr = 0.529214 * lr + 0.330063 * lg + 0.140723 * lb
            Dim pg = 0.098324 * lr + 0.873625 * lg + 0.028051 * lb
            Dim pb = 0.016879 * lr + 0.117714 * lg + 0.865407 * lb
            Dim mx = Math.Max(pr, Math.Max(pg, pb))
            Dim mn = Math.Min(pr, Math.Min(pg, pb))
            If mx <= 0.0000001 OrElse mx - mn <= 0.0000001 Then Return
            Dim s0 = (mx - mn) / mx
            Dim k = ApplyHslSaturationGain(s0, amount * MixerSatProPhotoStrength) / s0
            pr = mx - (mx - pr) * k : pg = mx - (mx - pg) * k : pb = mx - (mx - pb) * k
            Dim nr = 2.034515 * pr - 0.727257 * pg - 0.307258 * pb
            Dim ng = -0.228704 * pr + 1.23143 * pg - 0.002726 * pb
            Dim nb = -0.008573 * pr - 0.153316 * pg + 1.161889 * pb
            r = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, nr)))
            g = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, ng)))
            b = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, nb)))
            RgbToHslF(r, g, b, h, sat, lum)
        End Sub

        ''' <summary>DER FARBTON EINES BANDS DREHT IM HSV VON LINEAREM PROPHOTO, nicht im HSL von sRGB,
        ''' wie die Bandsuche. Gemessen gegen den DNG-Konverter an 79 Aufnahmen (Stellungen ±60):
        ''' im sRGB-Kreis trafen die Farbton-Regler im Mittel 37 %, im ProPhoto-Kreis mit den
        ''' Importfaktoren je Band (XmpPresetService.HueImportScales) rund 58 %, kein Band wurde
        ''' schlechter. Im sRGB-Kreis kippten Gruen, Aqua und Lila in falsche Nachbarfarben, weil die
        ''' Abstaende der Farbtoene dort anders liegen. Saettigung und Wert im ProPhoto-HSV bleiben
        ''' bei der Drehung stehen. Derselbe Weg im Shader (rotateHueProPhoto). False ist nur der
        ''' Messschalter der Reglereichung (REGLER_MISCHER_FARBTON_PROPHOTO=0) und wirkt nur auf
        ''' dem Prozessor; die Anwendung setzt ihn nie.</summary>
        Friend Shared MixerHueInProPhotoHsv As Boolean = True

        ''' <summary>Messschalter: Faktor auf die Drehung (REGLER_MISCHER_FARBTON_PROPHOTO_STAERKE).</summary>
        Friend Shared MixerHueProPhotoStrength As Double = 1.0

        ''' <summary>Dreht den HSV-Farbton der Farbe in linearem ProPhoto um <paramref name="degrees"/>;
        ''' HSV-Saettigung und Wert bleiben. Ein- und Ausgabe als HSL von sRGB.</summary>
        Private Shared Sub ApplyHueInProPhotoHsv(ByRef h As Double, ByRef sat As Double, ByRef lum As Double, degrees As Double)
            Dim r As Double, g As Double, b As Double
            HslToRgbF(h, sat, lum, r, g, b)
            Dim lr = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, r)))
            Dim lg = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, g)))
            Dim lb = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, b)))
            Dim pr = 0.529214 * lr + 0.330063 * lg + 0.140723 * lb
            Dim pg = 0.098324 * lr + 0.873625 * lg + 0.028051 * lb
            Dim pb = 0.016879 * lr + 0.117714 * lg + 0.865407 * lb
            Dim mx = Math.Max(pr, Math.Max(pg, pb))
            Dim mn = Math.Min(pr, Math.Min(pg, pb))
            If mx <= 0.0000001 OrElse mx - mn <= 0.0000001 Then Return
            ' Neuer Farbton als Sechstel des Kreises; die Kanaele aus Wert, Minimum und Lage im Sechstel.
            ' Klammer um das Mod: "/" bindet in VB staerker.
            Dim hp = ((((ProPhotoHue(lr, lg, lb) + degrees) Mod 360.0) + 360.0) Mod 360.0) / 60.0
            Dim sector = CInt(Math.Floor(hp)) Mod 6
            Dim f = hp - Math.Floor(hp)
            Dim rising = mn + (mx - mn) * f
            Dim falling = mx - (mx - mn) * f
            Select Case sector
                Case 0 : pr = mx : pg = rising : pb = mn
                Case 1 : pr = falling : pg = mx : pb = mn
                Case 2 : pr = mn : pg = mx : pb = rising
                Case 3 : pr = mn : pg = falling : pb = mx
                Case 4 : pr = rising : pg = mn : pb = mx
                Case Else : pr = mx : pg = mn : pb = falling
            End Select
            Dim nr = 2.034515 * pr - 0.727257 * pg - 0.307258 * pb
            Dim ng = -0.228704 * pr + 1.23143 * pg - 0.002726 * pb
            Dim nb = -0.008573 * pr - 0.153316 * pg + 1.161889 * pb
            r = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, nr)))
            g = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, ng)))
            b = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, nb)))
            RgbToHslF(r, g, b, h, sat, lum)
        End Sub

        ''' <summary>Messschalter fuer die Reglereichung (REGLER_KURVEN_VOR_MISCHER): False legt die
        ''' Kurven wieder vor den Farbmischer. Die Anwendung setzt ihn nie.</summary>
        Friend Shared CurvesAfterMixerEnabled As Boolean = True

        ''' <summary>Der Farbton (Grad) einer sRGB-Farbe im HSV von linearem ProPhoto, abgebildet auf die
        ''' Anker des Farbmischers. Ohne Buntheit Rot (0), wie der HSL-Farbton eines Graus.</summary>
        Private Shared Function ProPhotoBandHue(r As Double, g As Double, b As Double) As Double
            ' Die feste sRGB-Kurve statt der Tabelle toLinear: die Kette legt sie nur an, wenn eine
            ' Stufe sie braucht.
            Dim lr = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, r)))
            Dim lg = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, g)))
            Dim lb = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, b)))
            Return WarpCircular(ProPhotoHue(lr, lg, lb), ProPhotoBandFrom, HslBandCenters)
        End Function

        ''' <summary>Unterhalb dieser Buntheit (Abstand des groessten zum kleinsten Kanal, sRGB 0 bis 1)
        ''' hat eine Farbe fuer die Pipette des Farbmischers kein Band: ihr Farbton ist Rauschen, und
        ''' die Kette gewichtet die Bandwirkung dort ohnehin gegen null.</summary>
        Public Const MixerPipetteMinimumChroma As Double = 0.04

        ''' <summary>Das Farbband (0 Rot bis 7 Magenta), dem der Farbmischer diese Farbe zuordnet, fuer
        ''' seine Pipette. DIESELBE Bandsuche wie die Kette (ProPhotoBandHue, ersatzweise
        ''' ReferenceBandHue im HSL von sRGB), dann der naechste Anker auf dem Kreis: liegt die Farbe
        ''' zwischen zwei Baendern, gewinnt das, das sie staerker bewegt. -1 fuer eine Farbe ohne
        ''' nennenswerte Buntheit. r, g, b in sRGB von 0 bis 1.</summary>
        Public Shared Function HslBandIndexForSrgb(r As Double, g As Double, b As Double) As Integer
            Dim chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))
            If chroma < MixerPipetteMinimumChroma Then Return -1
            Dim hue As Double
            If MixerBandsInProPhoto Then
                hue = ProPhotoBandHue(r, g, b)
            Else
                Dim h As Double, s As Double, l As Double
                RgbToHslF(r, g, b, h, s, l)
                hue = ReferenceBandHue(h)
            End If
            hue = ((hue Mod 360.0) + 360.0) Mod 360.0
            Dim best = 0
            Dim bestDistance = Double.MaxValue
            For i = 0 To HslBandCenters.Length - 1
                Dim d = Math.Abs(hue - HslBandCenters(i))
                d = Math.Min(d, 360.0 - d)
                If d < bestDistance Then
                    bestDistance = d
                    best = i
                End If
            Next
            Return best
        End Function

        ''' <summary>HSV-Farbton (Grad) von linearem sRGB nach der Umrechnung in ProPhoto (dieselbe
        ''' Matrix wie die Kurven, ApplyCurvesInMelissa).</summary>
        Private Shared Function ProPhotoHue(lr As Double, lg As Double, lb As Double) As Double
            Dim pr = 0.529214 * lr + 0.330063 * lg + 0.140723 * lb
            Dim pg = 0.098324 * lr + 0.873625 * lg + 0.028051 * lb
            Dim pb = 0.016879 * lr + 0.117714 * lg + 0.865407 * lb
            Dim mx = Math.Max(pr, Math.Max(pg, pb))
            Dim d = mx - Math.Min(pr, Math.Min(pg, pb))
            If d <= 0.0000000001 Then Return 0.0
            Dim h As Double
            If mx = pr Then
                h = (pg - pb) / d
                If h < 0.0 Then h += 6.0
            ElseIf mx = pg Then
                h = (pb - pr) / d + 2.0
            Else
                h = (pr - pg) / d + 4.0
            End If
            Return h * 60.0
        End Function

        ''' <summary>Stueckweise lineare Abbildung auf dem Kreis: die steigend sortierten Stuetzstellen
        ''' <paramref name="from"/> gehen auf <paramref name="target"/>, dazwischen linear, ueber 360
        ''' hinweg geschlossen.</summary>
        Private Shared Function WarpCircular(h As Double, from As Double(), target As Double()) As Double
            Dim n = from.Length
            h = ((h Mod 360.0) + 360.0) Mod 360.0
            For i = 0 To n - 1
                Dim a = from(i)
                Dim b = If(i + 1 < n, from(i + 1), from(0) + 360.0)
                Dim x = h
                If x < a Then x += 360.0
                If x >= a AndAlso x < b Then
                    Dim ta = target(i)
                    Dim tb = If(i + 1 < n, target(i + 1), target(0) + 360.0)
                    If tb < ta Then tb += 360.0
                    Return ((ta + (tb - ta) * (x - a) / (b - a)) Mod 360.0 + 360.0) Mod 360.0
                End If
            Next
            Return h
        End Function


        ''' <summary>Lichter/Tiefen/Weiss/Schwarz auf einen Pixel, farbtonerhaltend wie Adobes
        ''' RGB-Tonkurve im DNG-SDK: die Tabelle wirkt auf den groessten und den kleinsten Kanal, der
        ''' mittlere behaelt seine relative Lage dazwischen. Je Kanal gerechnet rueckte er dorthin, wo
        ''' die Kennlinie flach ist, und ein Orange 0,9/0,6/0,3 wurde bei Lichter -100 / Tiefen +100
        ''' zu Gruen gleich Blau, also gelblich grau (Forum pixls.us, 2026-10-07). Die Saettigung folgt
        ''' dagegen weiter der Steigung, wie bei Lightroom: dieselbe Rechnung mit einem gemeinsamen
        ''' Faktor auf alle drei Kanaele (Farbverhaeltnis ganz erhalten) lag gemessen weiter weg
        ''' (dE 7,69 gegen 5,15 am Export "nur Grundregler", Mitten zu rot). Ein Grau rechnet genau
        ''' wie die Tabelle selbst.</summary>
        Private Shared Sub ApplyToneZones(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                          zones As Single())
            Dim vMax = Math.Max(rr, Math.Max(gg, bb))
            Dim vMin = Math.Min(rr, Math.Min(gg, bb))
            Dim newMax = SampleTable(zones, vMax)
            Dim newMin = SampleTable(zones, vMin)
            If vMax - vMin < 0.000001F Then
                rr = newMax : gg = newMax : bb = newMax
                Return
            End If
            Dim scale = (newMax - newMin) / (vMax - vMin)
            rr = newMin + (rr - vMin) * scale
            gg = newMin + (gg - vMin) * scale
            bb = newMin + (bb - vMin) * scale
        End Sub

        ''' <summary>Wie <see cref="ApplyToneZones"/>, mit oertlichen Lichtern und Tiefen: <paramref name="pixelZones"/>
        ''' (die gemeinsame Tabelle ohne den oertlichen Hub) wirkt am Kanalwert,
        ''' <paramref name="localZones"/> (Lichter, Tiefen) an der Basisschicht
        ''' <paramref name="baseValue"/> statt am Bildpunkt. Wo die Basis der Grauwert selbst ist,
        ''' ist das genau die gemeinsame Tabelle. <paramref name="detailShift"/>
        ''' ist das Strukturglied: die Feinstruktur des Bildpunkts mal der Verstaerkung seiner Zone
        ''' (PointOpChain.LocalDetailGain).
        '''
        ''' Der oertliche Hub wird EINMAL an der Basis abgelesen und gilt fuer alle Kanaele. Den
        ''' Abstand der Kanaele vom Grau <paramref name="gray"/> streckt
        ''' <paramref name="colorExcess"/> (PointOpChain.LocalColorGain, Faktor minus 1) wie die
        ''' Feinstruktur. Abgelesen je Kanal an seiner eigenen Stelle folgte die Buntheit der
        ''' Steigung der Kennlinie und lief der Referenz entgegen: Lichter -100 machte die Lichter
        ''' blasser (L 70 bis 85 0,77 gegen 1,07), Tiefen +100 die Tiefen (0,84 gegen 1,09).</summary>
        Private Shared Sub ApplyLocalToneZones(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                               pixelZones As Single(), localZones As Single(), baseValue As Single,
                                               gray As Single, detailShift As Single, colorExcess As Single,
                                               smoothValue As Single, shadowGain As Single(), shadowGainWeight As Single(),
                                               shadowGainParameters As ShadowsGainParameters,
                                               Optional extraShift As Single = 0.0F)
            Dim at = Clamp(baseValue, 0.0F, 1.0F)
            ' extraShift: was die Lichter mit Mitteltoenen an ihrer verschobenen Lage mehr heben oder
            ' senken (MidtonesHighlightShift); ohne Mitteltoene 0, und die Summe bleibt bitgleich.
            Dim shift = SampleTable(localZones, at) - at + detailShift + extraShift
            Dim vMax = Math.Max(rr, Math.Max(gg, bb))
            Dim vMin = Math.Min(rr, Math.Min(gg, bb))
            Dim gain = 0.0F, gainWeight = 0.0F
            If shadowGain IsNot Nothing Then
                gainWeight = SampleTable(shadowGainWeight, at)
                If gainWeight > 0.0F Then gain = SampleTable(shadowGain, at)
            End If
            Dim newMax = LocalZoneValue(vMax, pixelZones, shift, gray, colorExcess)
            If vMax - vMin < 0.000001F Then
                If gainWeight > 0.0F Then
                    Dim grayOnly = newMax
                    BlendShadowsGain(newMax, grayOnly, vMax, vMax, pixelZones, gain, gainWeight, detailShift, gray, smoothValue, shadowGainParameters)
                End If
                rr = newMax : gg = newMax : bb = newMax
                Return
            End If
            Dim newMin = LocalZoneValue(vMin, pixelZones, shift, gray, colorExcess)
            If gainWeight > 0.0F Then BlendShadowsGain(newMax, newMin, vMax, vMin, pixelZones, gain, gainWeight, detailShift, gray, smoothValue, shadowGainParameters)
            ' Mit Verschiebung ist die Kennlinie an diesem Bildpunkt nicht mehr zwingend monoton.
            ' Kehrte sich die Reihenfolge von groesstem und kleinstem Kanal um, kippte der Farbton;
            ' dann bleibt ein Grau.
            If newMax < newMin Then
                Dim mid = (newMax + newMin) * 0.5F
                rr = mid : gg = mid : bb = mid
                Return
            End If
            Dim scale = (newMax - newMin) / (vMax - vMin)
            rr = newMin + (rr - vMin) * scale
            gg = newMin + (gg - vMin) * scale
            bb = newMin + (bb - vMin) * scale
        End Sub

        Private Shared Function LocalZoneValue(v As Single, pixelZones As Single(), shift As Single,
                                               gray As Single, colorExcess As Single) As Single
            Dim pixel = If(pixelZones IsNot Nothing, SampleTable(pixelZones, v), v)
            Dim result = pixel + shift + colorExcess * (v - gray)
            Return If(result < 0.0F, 0.0F, If(result > 1.0F, 1.0F, result))
        End Function

        ''' <summary>Gehobene Tiefen in grossen dunklen Flaechen, Fassung 1
        ''' (ImageAdjustments.ShadowsGainVersion): der Hub der Tiefen in tiefen Basen als VERSTAERKUNG
        ''' im Linearlicht statt als Verschiebung im Gammawert. Die Verschiebung gibt jedem Kanal eines
        ''' Bildpunkts denselben Betrag; Abstand der Kanaele und Zeichnung bleiben dabei so klein wie
        ''' im Nullbild, und eine fast schwarze Flaeche wird beim Heben hell, aber grau und flach
        ''' (Issue 173, die Zypressen: L 0,8 auf 7,8, Buntheit nur mal 2,7, Zeichnung mal 3,0, die
        ''' Referenz mal 8,7 und 9,5). Als Verstaerkung gilt das Verhaeltnis, das die Kennlinie der
        ''' Basis vorgibt, fuer jeden Kanal.
        '''
        ''' DIE WERTE EINER FASSUNG SIND KONSTANTEN (<see cref="ShadowsGainParameters.Version1"/>,
        ''' <see cref="ShadowsGainParameters.Version2"/>): eine gespeicherte Bearbeitung rechnet fuer
        ''' immer mit denen ihrer Fassung; eine Neueichung ist eine neue Fassung. Die Messprogramme setzen per Reflexion
        ''' <see cref="ShadowsLiftGainOverride"/> (eigene Werte statt der Fassung) und
        ''' <see cref="ShadowsLiftGainWeight"/> (die Rechnung fuer jedes Rezept mit gehobenen Tiefen
        ''' erzwingen); beide sind ab Werk aus.</summary>
        Friend Shared ShadowsLiftGainWeight As Double = 0.0
        ''' MESSSCHALTER: eigene Werte statt der Fassung, nur fuer die Messprogramme; ab Werk Nothing.
        Friend Shared ShadowsLiftGainOverride As ShadowsGainParameters = Nothing

        ''' <summary>Die Werte einer Fassung der gehobenen Tiefen, unveraenderlich.</summary>
        Friend NotInheritable Class ShadowsGainParameters
            ''' Gewicht 1 bis zu diesem L* der Basis, weich auf 0 bei EndL.
            Public ReadOnly FullL As Double
            Public ReadOnly EndL As Double
            ''' Hoechstens so viele Blenden Verstaerkung.
            Public ReadOnly MaxStops As Double
            ''' Anteil des Strukturglieds, der unter der Verstaerkung bleibt.
            Public ReadOnly Detail As Double
            ''' Wie weit der Abstand der Kanaele DES BILDPUNKTS der Verstaerkung folgt statt der
            ''' Verschiebung (1 ganz). In der Fassung 1 gar nicht: mit dem Kanalabstand des Bildpunkts
            ''' wuchs dessen Farbkorn mit (ein Viertel: Farbkorn der SX710 ISO 150 1,05 statt 0,61). Die
            ''' Farbe kommt statt dessen aus der Umgebung (Surround).
            Public ReadOnly Chroma As Double
            ''' Die Verstaerkung in Blenden mal (1 + diesem Wert): ein Faktor hebt Punkte unter ihrer
            ''' Basis weniger als die Verschiebung, im Mittel einer gegliederten Flaeche fehlte dadurch
            ''' Helligkeit (am Rand grosser dunkler Flaechen 1,9 L unter der Referenz, mit 0,15 0,2 L
            ''' darueber).
            Public ReadOnly Boost As Double
            ''' Welcher Anteil der Mehrverstaerkung das feine Band erreicht (Grauwert minus
            ''' geglaettetem Grauwert, die Breite des Strukturglieds): 1 voll wie die Flaeche, darunter
            ''' waechst Korn und feinste Zeichnung weniger als die Helligkeit. Voll lag die Zeichnung
            ''' der Zypressen ueber der Referenz (mal 13,0 gegen 9,5), mit 0,6 mal 9,3.
            Public ReadOnly Fine As Double
            ''' Farbe aus der Umgebung: wie stark die Buntheit, die die Verstaerkung der geglaetteten
            ''' Farbe der Umgebung mehr gibt als die Verschiebung, auf den Bildpunkt kommt (0 aus). Mit
            ''' einem Viertel trifft die Buntheit grosser dunkler Flaechen die Referenz (1,04 an 86
            ''' Bildern), das Farbkorn bleibt bei dem der Fassung 0 (SX710 ISO 150 0,67 gegen 0,61).
            Public ReadOnly Surround As Double

            Public Sub New(fullL As Double, endL As Double, maxStops As Double, detail As Double, chroma As Double,
                           boost As Double, fine As Double, surround As Double)
                Me.FullL = fullL : Me.EndL = endL : Me.MaxStops = maxStops : Me.Detail = detail
                Me.Chroma = chroma : Me.Boost = boost : Me.Fine = fine : Me.Surround = surround
            End Sub

            ''' <summary>Fassung 1, geeicht an 86 Bildern gegen die Referenz (Wirkung gegen das eigene
            ''' Nullbild, Punkte in grossen dunklen Flaechen, Tiefen +100, je Bild wir durch Referenz):
            ''' Buntheit 1,04, Zeichnung 0,76, oertlicher Kontrast 0,86 statt 0,90 / 0,54 / 0,63 in der
            ''' Fassung 0; ab L 30 unveraendert. NIE AENDERN: gespeicherte Bearbeitungen rechnen damit.</summary>
            Public Shared ReadOnly Version1 As New ShadowsGainParameters(3.0, 12.0, 4.0, 1.0, 0.0, 0.15, 0.6, 0.25)

            ''' <summary>Fassung 2: wie Fassung 1, nur erreicht das feine Band 0,75 der
            ''' Mehrverstaerkung statt 0,6. Mit 0,6 faellt die Ausgabe auf der Diagonale Basis gleich
            ''' Bildpunkt in den tiefsten Basen, und eine feine Kante im gehobenen Dunkel bekommt einen
            ''' duennen dunklen Saum (Diagnostics/Tonumkehr, restore-fassung2-2026-12-05.txt Teil 8:
            ''' 0,75 nimmt rund 93 % davon, an der grauen Tafel jede Umkehr ueber 2 L*; Korn der SX710
            ''' trifft die Referenz). NIE AENDERN: gespeicherte Bearbeitungen rechnen damit.</summary>
            Public Shared ReadOnly Version2 As New ShadowsGainParameters(3.0, 12.0, 4.0, 1.0, 0.0, 0.15, 0.75, 0.25)

            ''' <summary>Die Werte der Fassung <paramref name="version"/> (ab 1).</summary>
            Public Shared Function ForVersion(version As Integer) As ShadowsGainParameters
                Return If(version >= 2, Version2, Version1)
            End Function
        End Class

        ''' <summary>Legt auf einen Bildpunkt gehobener Tiefen die Buntheit, die die Verstaerkung der
        ''' geglaetteten Farbe der Umgebung (<paramref name="sr"/>, <paramref name="sg"/>,
        ''' <paramref name="sb"/>) mehr gibt als die Verschiebung, mal
        ''' ShadowsGainParameters.Surround und dem Gewicht der Fassung 1 an der Basis. Ein
        ''' Grau der Umgebung gibt nichts.</summary>
        Private Shared Sub AddSurroundGainChroma(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, baseValue As Single,
                                                 sr As Single, sg As Single, sb As Single, pixelZones As Single(),
                                                 shadowGain As Single(), shadowGainWeight As Single(),
                                                 parameters As ShadowsGainParameters)
            Dim at = Clamp(baseValue, 0.0F, 1.0F)
            Dim weight = SampleTable(shadowGainWeight, at)
            If weight <= 0.0F Then Return
            Dim gain = SampleTable(shadowGain, at)
            Dim sgray = LocalToneGray(sr, sg, sb, _srgbToLinearTable, _linearToSrgbTable)
            Dim lifted = GainZoneValue(sgray, pixelZones, gain)
            Dim shifted = If(pixelZones IsNot Nothing, SampleTable(pixelZones, Clamp(sgray, 0.0F, 1.0F)), sgray)
            Dim k = CSng(parameters.Surround) * weight
            Dim excess = Function(c As Single) As Single
                             Dim z = If(pixelZones IsNot Nothing, SampleTable(pixelZones, Clamp(c, 0.0F, 1.0F)), c)
                             Return (GainZoneValue(c, pixelZones, gain) - lifted) - (z - shifted)
                         End Function
            rr = Clamp(rr + k * excess(sr), 0.0F, 1.0F)
            gg = Clamp(gg + k * excess(sg), 0.0F, 1.0F)
            bb = Clamp(bb + k * excess(sb), 0.0F, 1.0F)
        End Sub

        ''' <summary>Die Tabellen der Fassung 1 je Basiswert (PointOpChain.LocalShadowGain und
        ''' LocalShadowGainWeight), aus dem oertlichen Hub der Kennlinie; Prozessor und Shader lesen
        ''' dieselben. Nichts in der Fassung 0, ohne gehobene Tiefen und ohne Hub.</summary>
        Private Shared Sub BuildShadowsGainTables(adj As ImageAdjustments, chain As PointOpChain)
            chain.LocalShadowGain = Nothing
            chain.LocalShadowGainWeight = Nothing
            chain.LocalShadowGainParameters = Nothing
            If chain.LocalToneZones Is Nothing OrElse Not adj.ShadowsGainMatters() Then Return
            Dim strength = If(ShadowsLiftGainWeight > 0.0, ShadowsLiftGainWeight, If(adj.ShadowsGainVersion >= 1, 1.0, 0.0))
            If strength <= 0.0 Then Return
            Dim parameters = If(ShadowsLiftGainOverride, ShadowsGainParameters.ForVersion(adj.ShadowsGainVersion))
            Dim gains = New Single(PointOpTableSize - 1) {}
            Dim weights = New Single(PointOpTableSize - 1) {}
            Dim any = False
            For i = 0 To PointOpTableSize - 1
                Dim at = i / CSng(PointOpTableSize - 1)
                ShadowsLiftAsGain(at, chain.LocalToneZones(i) - at, strength, parameters, gains(i), weights(i))
                If weights(i) > 0.0F Then any = True
            Next
            If Not any Then Return
            chain.LocalShadowGain = gains
            chain.LocalShadowGainWeight = weights
            chain.LocalShadowGainParameters = parameters
        End Sub

        ' ── Mitteltoene (ImageAdjustments.Midtones) ──────────────────────────────────────────
        '
        ' Eine Verstaerkung in Blenden, gleich fuer alle drei Kanaele, im Linearlicht nach den
        ' oertlichen Tonzonen. Abgelesen an einer groben Fuehrungsebene (MidtonesGuide): der
        ' Logarithmus der Helligkeit je Feld des Rasters der Basis, an sich selbst gefuehrt gefiltert
        ' (Radius ein Vierzigstel der Kante, Schwelle 2 Blenden zum Quadrat). Innerhalb einer Region
        ' ist der Hub eine Konstante, die Zeichnung behaelt ihren Kontrast. Das Gewicht ist eine Glocke
        ' ueber der Lage der Region; ihre Mitte steht 1 Blende unter dem Fuss der Spanne der Ebene
        ' (Median bis 99-%-Wert, auf 1,6 bis 3,5 Blenden begrenzt und von oben gehaengt). So findet sie
        ' die Mitte eines dunklen wie eines hellen Bildes, und das obere Ende bewegt sich nicht.
        '
        ' REIHENFOLGE: die Mitteltoene lesen die Lage nach dem echten Weg der Tiefen (ein Grau vom Wert
        ' der Ebene durch die Tonzonen samt Verstaerkung der gehobenen Tiefen, ohne die Lichter), die
        ' Lichter lesen danach die Lage nach den Mitteltoenen (Basis mal Verstaerkung). Geeicht an 16
        ' und gegengeprueft an 57 Eichbildern (Build-Repo, Diagnostics/Mitteltoene, Audit
        ' RENDERPIPELINE, "Mitteltöne (Fassung 1)", Variante v3r); die hellsten Zehntel bleiben ruhig. Bei 0 rechnet die Kette
        ' bitgleich wie ohne das Feld; Tiefen und Lichter brauchen dafuer keine neue Fassung.

        ''' <summary>Die Werte einer Fassung der Mitteltoene, unveraenderlich. Eine Neueichung ist eine
        ''' neue Fassung (ImageAdjustments.MidtonesVersion).</summary>
        Friend NotInheritable Class MidtonesParameters
            Public ReadOnly Version As Integer
            ''' Spitze der Glocke: Anteil des Reglers an der Verstaerkung in ihrer Mitte (bei +2 hebt
            ''' die Mitte um 2 mal Peak Blenden).
            Public ReadOnly Peak As Double
            ''' Wie weit die Glocke je Seite reicht, in Blenden der Lage (smoothstep auf null).
            Public ReadOnly Reach As Double
            ''' Die Mitte der Glocke liegt so viele Blenden unter dem Fuss der Spanne.
            Public ReadOnly Under As Double
            ''' Die Breite der Spanne (Median bis Quantil <see cref="Top"/> der Ebene) wird auf
            ''' SpanMin bis SpanMax Blenden begrenzt und von oben gehaengt.
            Public ReadOnly SpanMin As Double
            Public ReadOnly SpanMax As Double
            Public ReadOnly Top As Double
            ''' Radius der Fuehrung als Anteil der langen Kante (Bezug wie die Basis).
            Public ReadOnly GuideRadius As Double
            ''' Schwelle des gefuehrten Filters in Blenden zum Quadrat.
            Public ReadOnly GuideEpsilon As Double

            Public Sub New(version As Integer, peak As Double, reach As Double, under As Double, spanMin As Double,
                           spanMax As Double, top As Double, guideRadius As Double, guideEpsilon As Double)
                Me.Version = version : Me.Peak = peak : Me.Reach = reach : Me.Under = under
                Me.SpanMin = spanMin : Me.SpanMax = spanMax : Me.Top = top
                Me.GuideRadius = guideRadius : Me.GuideEpsilon = guideEpsilon
            End Sub

            ''' <summary>Fassung 1, geeicht an 16 Bildern und gegengeprueft an 57 (Eichung und Reihenfolge
            ''' vom 2026-12-06 im Build-Repo): Spitze 0,55, Reichweite 2,8 Blenden, Mitte 1,0 Blende unter
            ''' dem Fuss, Spanne 1,6 bis 3,5 Blenden bis zum 99-%-Wert, Fuehrung mit Radius 0,025 der Kante
            ''' und Schwelle 2 Blenden zum Quadrat. Die kleinste Steigung der Glocke bei plus/minus 2
            ''' liegt damit bei 0,41. NIE AENDERN: gespeicherte Bearbeitungen rechnen damit.</summary>
            Public Shared ReadOnly Version1 As New MidtonesParameters(1, 0.55, 2.8, 1.0, 1.6, 3.5, 0.99, 0.025, 2.0)

            ''' <summary>Die Werte der Fassung <paramref name="version"/>; jede bekannte ist 1.</summary>
            Public Shared Function ForVersion(version As Integer) As MidtonesParameters
                Return Version1
            End Function
        End Class

        ''' MESSSCHALTER: eigene Werte statt der Fassung der Mitteltoene, nur fuer die Messprogramme;
        ''' ab Werk Nothing.
        Friend Shared MidtonesParametersOverride As MidtonesParameters = Nothing

        ''' <summary>Die grobe Fuehrungsebene der Mitteltoene zu einem Raster der Basis: je Feld die
        ''' Lage in Blenden ueber Mittelgrau, auf demselben Raster wie die Basis (Lage, Groesse,
        ''' Schrittweite), dazu die Mitte der Glocke nach der Spanne der Ebene. Haengt nur am Raster
        ''' und an der Fassung.</summary>
        Friend NotInheritable Class MidtonesGuide
            Public Plane As Single()
            Public Width As Integer
            Public Height As Integer
            Public StepSize As Integer
            Public OriginX As Integer
            Public OriginY As Integer
            ''' Median und Quantil Top der Ebene und die Mitte der Glocke, in Blenden.
            Public Median As Double
            Public TopValue As Double
            Public Center As Double
            Public Parameters As MidtonesParameters

            ''' <summary>Die Lage am Bildpunkt (<paramref name="x"/>, <paramref name="y"/>), bilinear
            ''' wie LocalToneBase.Sample.</summary>
            Public Function Sample(x As Integer, y As Integer) As Single
                Dim gx = Math.Max(0.0F, Math.Min(Width - 1.0F, (x - OriginX + 0.5F) / StepSize - 0.5F))
                Dim gy = Math.Max(0.0F, Math.Min(Height - 1.0F, (y - OriginY + 0.5F) / StepSize - 0.5F))
                Dim x0 = CInt(Math.Floor(gx))
                Dim y0 = CInt(Math.Floor(gy))
                Dim x1 = Math.Min(x0 + 1, Width - 1)
                Dim y1 = Math.Min(y0 + 1, Height - 1)
                Dim fx = gx - x0
                Dim fy = gy - y0
                Dim w00 = (1.0F - fx) * (1.0F - fy), w01 = fx * (1.0F - fy)
                Dim w10 = (1.0F - fx) * fy, w11 = fx * fy
                Dim i00 = y0 * Width + x0, i01 = y0 * Width + x1
                Dim i10 = y1 * Width + x0, i11 = y1 * Width + x1
                Return Plane(i00) * w00 + Plane(i01) * w01 + Plane(i10) * w10 + Plane(i11) * w11
            End Function
        End Class

        ''' <summary>Die Tabellen der Mitteltoene in der Kette: Stellung, Werte der Fassung und der Hub
        ''' der Lichter allein. Nichts ohne Mitteltoene oder ohne oertliche Tonzonen.</summary>
        Private Shared Sub BuildMidtonesTables(adj As ImageAdjustments, chain As PointOpChain, reference As ToneReference)
            chain.MidtonesStops = 0.0
            chain.MidtonesParameters = Nothing
            chain.MidtonesHighlightLift = Nothing
            Dim stops = adj.MidtonesStops()
            If stops = 0.0 OrElse chain.LocalToneZones Is Nothing Then Return
            chain.MidtonesStops = stops
            chain.MidtonesParameters = If(MidtonesParametersOverride, MidtonesParameters.ForVersion(adj.MidtonesVersion))
            Dim lift = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                lift(i) = CSng(ToneZoneLift(adj, i / CDbl(PointOpTableSize - 1), reference, ToneZonePart.HighlightsLocal))
            Next
            chain.MidtonesHighlightLift = lift
        End Sub

        ''' <summary>Die Verstaerkung der Mitteltoene an der Lage <paramref name="level"/> (Blenden ueber
        ''' Mittelgrau) fuer die Stellung <paramref name="stops"/>: 2 hoch (Stellung mal Glocke).</summary>
        Friend Shared Function MidtonesGain(stops As Double, level As Double, center As Double, parameters As MidtonesParameters) As Single
            Dim reach = Math.Min(1.0, Math.Abs(level - center) / parameters.Reach)
            Dim weight = parameters.Peak * (1.0 - reach * reach * (3.0 - 2.0 * reach))
            Return CSng(Math.Pow(2.0, stops * weight))
        End Function

        ''' <summary>Die untere Grenze der Lage: 12 Blenden unter Mittelgrau.</summary>
        Private Const MidtonesFloorLinear As Double = 0.18 * 0.000244140625

        ''' <summary>Baut die Fuehrungsebene der Mitteltoene aus dem Raster der Basis: Logarithmus der
        ''' linearen Helligkeit je Feld (Grauwert des Rasters, Blenden ueber Mittelgrau), gefuehrter
        ''' Filter an sich selbst, Spanne aus Median und Quantil Top der Ebene. Felder ohne Deckung
        ''' zaehlen bei der Spanne nicht; auf einem deckenden Bild sind es alle.</summary>
        Friend Shared Function BuildMidtonesGuide(grid As LocalToneGrid, parameters As MidtonesParameters) As MidtonesGuide
            EnsureGammaTables()
            Dim n = grid.Gray.Length
            Dim gw = grid.Width, gh = grid.Height
            Dim r = grid.Radius * (parameters.GuideRadius / LocalToneRadius)
            Dim logv = New Single(n - 1) {}
            Dim squares = New Single(n - 1) {}
            For i = 0 To n - 1
                Dim lin = SampleTable(_srgbToLinearTable, Clamp(grid.Gray(i), 0.0F, 1.0F))
                logv(i) = CSng(Math.Log(Math.Max(lin, MidtonesFloorLinear) / 0.18, 2.0))
                squares(i) = logv(i) * logv(i)
            Next
            ' Wie die Basis: ein leeres Feld ist kein schwarzer Bildpunkt (BoxMeanWithCoverage).
            Dim hasTransparency = grid.Coverage.Any(Function(value) value < 0.999999F)
            Dim weights = If(hasTransparency, grid.Coverage, Nothing)
            Dim weightsMean = If(hasTransparency, FractionalBoxMean(grid.Coverage, gw, gh, r), Nothing)
            Dim mean = BoxMeanWithCoverage(logv, weights, weightsMean, gw, gh, r)
            Dim meanSquare = BoxMeanWithCoverage(squares, weights, weightsMean, gw, gh, r)
            Dim coefA = New Single(n - 1) {}
            Dim coefB = New Single(n - 1) {}
            For i = 0 To n - 1
                Dim variance = Math.Max(0.0F, meanSquare(i) - mean(i) * mean(i))
                coefA(i) = CSng(variance / (variance + parameters.GuideEpsilon))
                coefB(i) = mean(i) - coefA(i) * mean(i)
            Next
            Dim meanA = BoxMeanWithCoverage(coefA, weights, weightsMean, gw, gh, r)
            Dim meanB = BoxMeanWithCoverage(coefB, weights, weightsMean, gw, gh, r)
            Dim plane = New Single(n - 1) {}
            For i = 0 To n - 1
                plane(i) = meanA(i) * logv(i) + meanB(i)
            Next
            ' Die Spanne: Median und Quantil Top der Ebene, nur ueber gedeckte Felder.
            Dim counted = If(hasTransparency, Enumerable.Range(0, n).Where(Function(i) grid.Coverage(i) > 0.0F).Select(Function(i) plane(i)).ToArray(),
                             CType(plane.Clone(), Single()))
            If counted.Length = 0 Then counted = CType(plane.Clone(), Single())
            Dim last = counted.Length - 1
            Dim medianIndex = CInt(Math.Round(last * 0.5))
            Dim topIndex = CInt(Math.Round(last * parameters.Top))
            SelectInPlace(counted, 0, last, Math.Max(medianIndex, topIndex))
            Dim upper = CDbl(counted(Math.Max(medianIndex, topIndex)))
            SelectInPlace(counted, 0, Math.Max(medianIndex, topIndex), Math.Min(medianIndex, topIndex))
            Dim lower = CDbl(counted(Math.Min(medianIndex, topIndex)))
            Dim median = If(medianIndex <= topIndex, lower, upper)
            Dim top = If(medianIndex <= topIndex, upper, lower)
            Dim span = Math.Min(parameters.SpanMax, Math.Max(parameters.SpanMin, top - median))
            Dim foot = top - span
            Return New MidtonesGuide With {
                .Plane = plane, .Width = gw, .Height = gh, .StepSize = grid.StepSize,
                .OriginX = grid.OriginX, .OriginY = grid.OriginY,
                .Median = median, .TopValue = top, .Center = foot - parameters.Under, .Parameters = parameters}
        End Function

        ''' <summary>Stellt das Element mit Rang <paramref name="k"/> zwischen <paramref name="left"/>
        ''' und <paramref name="right"/> an seinen Platz wie eine Sortierung (links davon nichts
        ''' Groesseres, rechts nichts Kleineres). Der Wert ist genau der des sortierten Felds, ohne es
        ''' ganz zu sortieren.</summary>
        Private Shared Sub SelectInPlace(values As Single(), left As Integer, right As Integer, k As Integer)
            While right > left
                Dim middle = left + (right - left) \ 2
                If values(middle) < values(left) Then SwapValues(values, middle, left)
                If values(right) < values(left) Then SwapValues(values, right, left)
                If values(right) < values(middle) Then SwapValues(values, right, middle)
                Dim pivot = values(middle)
                Dim i = left, j = right
                Do While i <= j
                    Do While values(i) < pivot
                        i += 1
                    Loop
                    Do While values(j) > pivot
                        j -= 1
                    Loop
                    If i <= j Then
                        SwapValues(values, i, j)
                        i += 1
                        j -= 1
                    End If
                Loop
                If k <= j Then
                    right = j
                ElseIf k >= i Then
                    left = i
                Else
                    Return
                End If
            End While
        End Sub

        Private Shared Sub SwapValues(values As Single(), a As Integer, b As Integer)
            Dim t = values(a)
            values(a) = values(b)
            values(b) = t
        End Sub

        ''' <summary>Haengt die Fuehrungsebene der Mitteltoene an die Basis <paramref name="base"/> und
        ''' an ihr Raster, wenn die Kette Mitteltoene rechnet. Eine Basis aus dem Zwischenspeicher
        ''' kommt aus genau diesem Raster und bringt ihre Ebene schon mit, wenn sie in derselben Fassung
        ''' entstand. Eine Basis, die dem Bildpunkt folgt (Gitter einer LUT), bekommt keine; die
        ''' Mitteltoene wirken dort nicht (sie passen in keine LUT, CubeLutWriter.BlockReason).</summary>
        Friend Shared Sub AttachMidtonesGuide(chain As PointOpChain, grid As LocalToneGrid, base As LocalToneBase)
            If chain Is Nothing OrElse chain.MidtonesStops = 0.0 OrElse chain.MidtonesParameters Is Nothing Then Return
            If grid Is Nothing OrElse base Is Nothing OrElse base.FollowsPixel Then Return
            Dim parameters = chain.MidtonesParameters
            Dim guide = grid.Midtones
            If guide Is Nothing OrElse guide.Parameters IsNot parameters Then
                guide = base.Midtones
                If guide Is Nothing OrElse guide.Parameters IsNot parameters Then
                    Dim forGrid = grid
                    guide = PerformanceTraceService.Measure("Pixel: Punktkette, Fuehrung der Mitteltoene",
                                                            Function() BuildMidtonesGuide(forGrid, parameters))
                End If
                grid.Midtones = guide
            End If
            base.AttachMidtones(guide)
        End Sub

        ''' <summary>Mischt groessten und kleinsten Kanal (<paramref name="newMax"/>,
        ''' <paramref name="newMin"/>, aus der Verschiebung) mit <paramref name="weight"/> zur
        ''' Verstaerkung der Fassung 1 hin: Helligkeit aus der Verstaerkung, der Abstand der
        ''' Kanaele zwischen beiden nach ShadowsGainParameters.Chroma, das feine Band nach
        ''' ShadowsGainParameters.Fine.</summary>
        Private Shared Sub BlendShadowsGain(ByRef newMax As Single, ByRef newMin As Single, vMax As Single, vMin As Single,
                                            pixelZones As Single(), gain As Single, weight As Single, detailShift As Single,
                                            gray As Single, smoothValue As Single, parameters As ShadowsGainParameters)
            Dim detail = CSng(parameters.Detail) * detailShift
            If parameters.Fine < 1.0 Then
                ' Was die Verstaerkung am feinen Band mehr gibt als eine Verschiebung, anteilig zurueck.
                Dim fineExcess = GainZoneValue(gray, pixelZones, gain) - GainZoneValue(Clamp(smoothValue, 0.0F, 1.0F), pixelZones, gain) -
                                 (gray - smoothValue)
                detail -= CSng(1.0 - parameters.Fine) * fineExcess
            End If
            Dim gMax = GainZoneValue(vMax, pixelZones, gain) + detail
            Dim gMin = GainZoneValue(vMin, pixelZones, gain) + detail
            Dim c = CSng(parameters.Chroma)
            Dim mid = (gMax + gMin) * 0.5F
            Dim spread = c * (gMax - gMin) + (1.0F - c) * (newMax - newMin)
            gMax = Clamp(mid + spread * 0.5F, 0.0F, 1.0F)
            gMin = Clamp(mid - spread * 0.5F, 0.0F, 1.0F)
            newMax += weight * (gMax - newMax)
            newMin += weight * (gMin - newMin)
        End Sub

        ''' <summary>Verstaerkung und Gewicht der Fassung 1 an der Basis <paramref name="at"/> mit dem
        ''' oertlichen Hub <paramref name="lift"/> (ohne Strukturglied). Gewicht 0, wo nicht gehoben
        ''' wird.</summary>
        Private Shared Sub ShadowsLiftAsGain(at As Single, lift As Single, strength As Double, parameters As ShadowsGainParameters,
                                             ByRef gain As Single, ByRef weight As Single)
            weight = 0.0F
            gain = 1.0F
            If lift <= 0.0F Then Return
            EnsureGammaTables()
            Dim l As Double = SampleTable(_grayToLightnessTable, at)
            Dim w = If(l <= parameters.FullL, 1.0,
                       If(l >= parameters.EndL, 0.0, 1.0 - (l - parameters.FullL) / (parameters.EndL - parameters.FullL)))
            w = w * w * (3.0 - 2.0 * w) * strength
            If w <= 0.0 Then Return
            Dim linBase As Double = SampleTable(_srgbToLinearTable, at)
            Dim linLifted As Double = SampleTable(_srgbToLinearTable, Clamp(at + lift, 0.0F, 1.0F))
            Dim maxGain = Math.Pow(2.0, parameters.MaxStops)
            Dim ratio = If(linBase * maxGain <= linLifted, maxGain, linLifted / linBase)
            If parameters.Boost <> 0.0 Then ratio = Math.Min(maxGain, Math.Pow(ratio, 1.0 + parameters.Boost))
            gain = CSng(ratio)
            weight = CSng(Math.Min(1.0, w))
        End Sub

        ''' <summary>Ein Kanal unter der Verstaerkung der Fassung 1: erst die gemeinsame Tabelle am
        ''' Kanalwert wie in <see cref="LocalZoneValue"/>, dann mal <paramref name="gain"/> im
        ''' Linearlicht, ohne Strukturglied und ohne Buntheitsfaktor.</summary>
        Private Shared Function GainZoneValue(v As Single, pixelZones As Single(), gain As Single) As Single
            Dim pixel = If(pixelZones IsNot Nothing, SampleTable(pixelZones, v), v)
            Dim lin = SampleTable(_srgbToLinearTable, Clamp(pixel, 0.0F, 1.0F)) * gain
            Return If(lin >= 1.0F, 1.0F, SampleTable(_linearToSrgbTable, lin))
        End Function

        ''' <summary>Grauwert eines Bildpunkts fuer die Basisschicht: Luminanz im Linearlicht,
        ''' zurueck in den Gammawert. Derselbe Massstab, an dem die Kennlinien gemessen sind (L des
        ''' Bildpunkts, als Grau gelesen).</summary>
        Private Shared Function LocalToneGray(rr As Single, gg As Single, bb As Single,
                                              toLinear As Single(), toGamma As Single()) As Single
            Dim y = 0.2126F * SampleTable(toLinear, Clamp(rr, 0.0F, 1.0F)) +
                    0.7152F * SampleTable(toLinear, Clamp(gg, 0.0F, 1.0F)) +
                    0.0722F * SampleTable(toLinear, Clamp(bb, 0.0F, 1.0F))
            Return SampleTable(toGamma, Clamp(y, 0.0F, 1.0F))
        End Function

        ''' <summary>Die verschmolzene per-Kanal-Skalarkette als STETIGE Tabelle: erst die
        ''' Tonwertkurve (Belichtung, Helligkeit), dann die Punktkurve - beide an 4097 statt 256
        ''' Stuetzstellen und in Single statt Byte. Die Zwischenrundung zwischen den beiden
        ''' entfaellt damit ersatzlos. Kontrast, Lichter, Tiefen, Weiss und Schwarz rechnen in den
        ''' Tonzonen (BuildToneZoneTable), nicht hier.</summary>
        Private Shared Function BuildPointOpScalarTable(adj As ImageAdjustments,
                                                        includeTone As Boolean,
                                                        includeRgbCurve As Boolean) As Single()
            ' Greift die Belichtung nur dem Neuaufbau aus der RAW-Stufe vor, steht sie nicht hier,
            ' sondern in PointOpChain.RawStageTone (BuildRawStageToneTable).
            Dim exposureGain = If(adj.ChainExposureInRawStage(), 1.0F, CSng(Math.Pow(2.0, adj.ChainExposure() / 100.0 * 4.0)))
            Dim brightness = adj.Brightness / 100.0F * 80.0F / 255.0F

            Dim rgbPoints = If(includeRgbCurve, ParseCurvePoints(adj.CurveRgbPoints), Nothing)

            Dim low = ToneTransfer(0.0F, exposureGain, brightness)
            Dim high = ToneTransfer(1.0F, exposureGain, brightness)
            Dim overshootHigh = Math.Max(0.0F, high - 1.0F)
            Dim overshootLow = Math.Max(0.0F, -low)
            Dim shoulder = Clamp(ToneShoulderBase + 0.5F * overshootHigh, ToneShoulderBase, ToneShoulderMax)
            Dim toe = Clamp(ToneShoulderBase + 0.5F * overshootLow, ToneShoulderBase, ToneShoulderMax)
            Dim rolloff = Clamp((overshootHigh + overshootLow) / ToneShoulderBase, 0.0F, 1.0F)
            Dim peakHard = Clamp(high, 0.0F, 1.0F)
            Dim peakSoft = SoftShoulder(high, toe, shoulder)
            Dim peakAfterShoulder = Clamp(peakHard + (peakSoft - peakHard) * rolloff, 0.0F, 1.0F)

            ' Fassung 1 der Belichtung an fertigen Bildern (ImageAdjustments.ExposureShapeVersion): eine
            ' Verschiebung entlang der gemessenen Kurve statt Faktor und Schulter; nur mit Helligkeit 0.
            Dim shiftStops = If(includeTone AndAlso adj.UsesExposureShapeVersion1(),
                                CDbl(adj.ChainExposure()) / ImageAdjustments.ExposurePointsPerStop, Double.NaN)

            Dim table = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                Dim v = i / CSng(PointOpTableSize - 1)

                If includeTone AndAlso Not Double.IsNaN(shiftStops) Then
                    v = CSng(ExposureShapeVersion1.Shift(v, shiftStops))
                ElseIf includeTone Then
                    Dim y = ToneTransfer(v, exposureGain, brightness)
                    Dim hard = Clamp(y, 0.0F, 1.0F)
                    Dim soft = SoftShoulder(y, toe, shoulder)
                    v = Clamp(hard + (soft - hard) * rolloff, 0.0F, 1.0F)
                    v = PreserveRecoveredHighlightSeparation(v, peakAfterShoulder, adj)
                End If

                If includeRgbCurve Then
                    ' Stetig ausgewertet in 0..255, nicht aus einer 256er-Tabelle gelesen.
                    v = Clamp(CSng(EvaluateCurveSplineReference(rgbPoints, v * 255.0) / 255.0), 0.0F, 1.0F)
                End If

                table(i) = v
            Next
            Return table
        End Function

        ''' <summary>Der Vorgriff auf den Neuaufbau aus der RAW-Stufe als Tabelle
        ''' (<see cref="PointOpChain.RawStageTone"/>), oder Nothing, wenn das Quellbild nicht mit der
        ''' Belichtung neu entsteht oder Belichtung und Knie schon stimmen.</summary>
        Private Shared Function BuildRawStageToneTable(adj As ImageAdjustments) As Single()
            If Not adj.ChainExposureInRawStage() Then Return Nothing
            Dim gain = CSng(Math.Pow(2.0, adj.ChainExposure() / 100.0 * 4.0))
            If gain = 1.0F AndAlso Not adj.ChainFollowsRawKnee() Then Return Nothing
            ' Bei positiver Reglerbelichtung schrumpft der Schwarzabzug der Rampe mit dem
            ' Weisspunkt (RawDecodeService.ToneRampFor). Beide Abzuege in Einheiten des
            ' Weisspunkts des Quellbilds; fehlte das, lag der Vorgriff bei +1 Blende in den Tiefen
            ' um rund 7 Tonwerte zu dunkel, und das Bild sprang beim Neuaufbau.
            Dim blackFrom = 0.0, blackTo = 0.0
            Dim share = adj.RampBlackShareInSource
            If share > 0.0 Then
                Dim evFrom = adj.ExposureInSource / ImageAdjustments.ExposurePointsPerStop
                Dim evTo = adj.Exposure / ImageAdjustments.ExposurePointsPerStop
                blackFrom = share * 2.0 ^ (evFrom - Math.Max(evFrom, 0.0))
                blackTo = share * 2.0 ^ (evFrom - Math.Max(evTo, 0.0))
            End If
            ' Die Schulter immer, auch bei gleichem Knie (RawStageExposureAt).
            Dim kneeFrom = adj.KneeInSource
            Dim kneeTo = adj.RawHighlightKnee()
            Dim table = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                table(i) = RawStageExposureAt(i / CSng(PointOpTableSize - 1), gain, kneeFrom, kneeTo, blackFrom, blackTo)
            Next
            Return table
        End Function

        ''' <summary>Wendet <see cref="PointOpChain.RawStageTone"/> nach der RGBTone-Regel des Decodes
        ''' an (RawDecodeService.Convert16Rows): die Tabelle auf dem hellsten und dem dunkelsten
        ''' Kanal, der mittlere an derselben Stelle zwischen beiden, im Linearlicht. Der Decode legt
        ''' den mittleren Kanal mit dem Verhaeltnis seiner Sensorwerte fest; Belichtung und
        ''' Schwarzabzug verschieben alle drei gleich, das Verhaeltnis bleibt also, und es laesst
        ''' sich aus dem Quellbild selbst ablesen.</summary>
        Private Shared Sub ApplyRawStageTone(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                             table As Single(), toLinear As Single(), toGamma As Single(),
                                             Optional shadow As Single() = Nothing,
                                             Optional inProPhoto As Boolean = False,
                                             Optional joint As RawStageJoint = Nothing)
            ' Die Daempfung der Tiefen sitzt in der RAW-Stufe nach der Tonkurve und haengt an der
            ' Helligkeit (RawDecodeService.Convert16Rows). Vor dem Vorgriff wird sie aufgehoben,
            ' danach bei der neuen Helligkeit wieder angewandt, wie es der Neuaufbau tut.
            If shadow IsNot Nothing Then ScaleShadowSaturation(rr, gg, bb, shadow, toLinear, toGamma, True)
            If inProPhoto Then
                ' Steht ein Kanal schon am Anschlag von sRGB, hat das Quellbild die Farbe dort
                ' abgeschnitten, und ihre ProPhoto-Werte sind geraten: an der blauen Wand der K10D lag
                ' der Vorgriff bei +1 Blende um 10 Tonwerte zu hell. Dort die Rechnung des sRGB-Wegs,
                ' der eine abgeschnittene 0 bei 0 laesst wie der Neuaufbau, weich ueber 12 Tonwerte.
                Dim weight = RawStageProPhotoWeight(rr, gg, bb)
                If weight >= 1.0F Then
                    ApplyRawStageToneProPhoto(rr, gg, bb, table, toLinear, toGamma, joint)
                ElseIf weight <= 0.0F Then
                    ApplyRawStageToneCore(rr, gg, bb, table, toLinear, toGamma)
                Else
                    Dim pr = rr, pg = gg, pb = bb
                    ApplyRawStageToneProPhoto(pr, pg, pb, table, toLinear, toGamma, joint)
                    ApplyRawStageToneCore(rr, gg, bb, table, toLinear, toGamma)
                    rr += (pr - rr) * weight
                    gg += (pg - gg) * weight
                    bb += (pb - bb) * weight
                End If
            Else
                ApplyRawStageToneCore(rr, gg, bb, table, toLinear, toGamma)
            End If
            If shadow IsNot Nothing Then ScaleShadowSaturation(rr, gg, bb, shadow, toLinear, toGamma, False)
        End Sub

        ''' <summary>Die Daempfung der Tiefen wie in der RAW-Stufe: linear um die Helligkeit des
        ''' Bildpunkts skaliert, mit dem Faktor der Tabelle an dieser Helligkeit; mit
        ''' <paramref name="undo"/> geteilt statt multipliziert.</summary>
        Private Shared Sub ScaleShadowSaturation(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                 shadow As Single(), toLinear As Single(), toGamma As Single(),
                                                 undo As Boolean)
            Dim lr = SampleTable(toLinear, rr), lg = SampleTable(toLinear, gg), lb = SampleTable(toLinear, bb)
            Dim yl = 0.2126F * lr + 0.7152F * lg + 0.0722F * lb
            Dim f = shadow(Math.Max(0, Math.Min(shadow.Length - 1, CInt(yl * (shadow.Length - 1)))))
            If undo Then f = 1.0F / Math.Max(f, 0.05F)
            rr = SampleTable(toGamma, Clamp(yl + f * (lr - yl), 0.0F, 1.0F))
            gg = SampleTable(toGamma, Clamp(yl + f * (lg - yl), 0.0F, 1.0F))
            bb = SampleTable(toGamma, Clamp(yl + f * (lb - yl), 0.0F, 1.0F))
        End Sub

        Private Shared Sub ApplyRawStageToneCore(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                 table As Single(), toLinear As Single(), toGamma As Single())
            Dim hi = Math.Max(rr, Math.Max(gg, bb))
            Dim lo = Math.Min(rr, Math.Min(gg, bb))
            Dim hiOut = SampleTable(table, hi)
            If hi - lo < 0.000001F Then
                rr = hiOut : gg = hiOut : bb = hiOut
                Return
            End If
            Dim loOut = SampleTable(table, lo)
            Dim hiLin = SampleTable(toLinear, hi), loLin = SampleTable(toLinear, lo)
            Dim hiOutLin = SampleTable(toLinear, hiOut), loOutLin = SampleTable(toLinear, loOut)
            Dim span = hiLin - loLin
            If span < 0.0000001F Then
                rr = hiOut : gg = hiOut : bb = hiOut
                Return
            End If
            Dim scale = (hiOutLin - loOutLin) / span
            rr = SampleTable(toGamma, Clamp(loOutLin + (SampleTable(toLinear, rr) - loLin) * scale, 0.0F, 1.0F))
            gg = SampleTable(toGamma, Clamp(loOutLin + (SampleTable(toLinear, gg) - loLin) * scale, 0.0F, 1.0F))
            bb = SampleTable(toGamma, Clamp(loOutLin + (SampleTable(toLinear, bb) - loLin) * scale, 0.0F, 1.0F))
        End Sub

        ''' <summary>Wie weit der Vorgriff in ProPhoto rechnet (1) oder im sRGB-Weg (0): 0, solange der
        ''' dunkelste Kanal hoechstens 2 Tonwerte ueber null liegt, 1 ab 14, dazwischen linear. Nur
        ''' der UNTERE Anschlag: ein Kanal bei 255 sagt der ProPhoto-Rechnung mehr als dem sRGB-Weg
        ''' (bei -2,5 Blenden lag RYN03000 mit beiden Anschlaegen bei 1,98, mit dem unteren allein
        ''' bei 0,79). Der Shader rechnet dasselbe.</summary>
        Private Shared Function RawStageProPhotoWeight(rr As Single, gg As Single, bb As Single) As Single
            Return Clamp((Math.Min(rr, Math.Min(gg, bb)) - 2.0F / 255.0F) / (12.0F / 255.0F), 0.0F, 1.0F)
        End Function

        Private Shared ReadOnly RawToProPhoto As Single() = PointColorMath.SrgbToProPhoto.Select(Function(v) CSng(v)).ToArray()
        Private Shared ReadOnly RawFromProPhoto As Single() = PointColorMath.ProPhotoToSrgb.Select(Function(v) CSng(v)).ToArray()

        ''' <summary>Wie <see cref="ApplyRawStageToneCore"/>, aber in linearem ProPhoto, wie die
        ''' RAW-Stufe mit <c>RawDecodeService.WideToneStage</c> rechnet: hellster und dunkelster
        ''' Kanal dort durch die Tabelle, der mittlere im Verhaeltnis seiner Lage, dann zurueck nach
        ''' sRGB. Die Tabelle haengt nur am linearen Wert, sie gilt in beiden Raeumen. Was das
        ''' Quellbild schon ausserhalb von sRGB abgeschnitten hat, kommt nicht zurueck; dafuer ist der
        ''' Neuaufbau da.</summary>
        Private Shared Sub ApplyRawStageToneProPhoto(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                     table As Single(), toLinear As Single(), toGamma As Single(),
                                                     Optional joint As RawStageJoint = Nothing)
            Dim m = RawToProPhoto
            Dim lr = SampleTable(toLinear, rr), lg = SampleTable(toLinear, gg), lb = SampleTable(toLinear, bb)
            Dim pr = Math.Max(0.0F, m(0) * lr + m(1) * lg + m(2) * lb)
            Dim pg = Math.Max(0.0F, m(3) * lr + m(4) * lg + m(5) * lb)
            Dim pb = Math.Max(0.0F, m(6) * lr + m(7) * lg + m(8) * lb)
            Dim hi = Math.Max(pr, Math.Max(pg, pb))
            Dim lo = Math.Min(pr, Math.Min(pg, pb))
            Dim hiOut = SampleTable(toLinear, SampleTable(table, SampleTable(toGamma, Clamp(hi, 0.0F, 1.0F))))
            Dim qr As Single, qg As Single, qb As Single
            If hi - lo < 0.0000001F Then
                qr = hiOut : qg = hiOut : qb = hiOut
            Else
                Dim loOut = SampleTable(toLinear, SampleTable(table, SampleTable(toGamma, Clamp(lo, 0.0F, 1.0F))))
                Dim k = (hiOut - loOut) / (hi - lo)
                qr = loOut + (pr - lo) * k
                qg = loOut + (pg - lo) * k
                qb = loOut + (pb - lo) * k
                ' Fassung 1 der Farbe heller Flaechen: die Buntheit waechst um die Helligkeit wie mit
                ' der gemeinsamen Schulter, gedeckelt an sRGB, wie der Decode (SpreadAroundLuminance).
                If joint IsNot Nothing Then
                    Dim loJoint = RawStageJointLow(joint, SampleTable(toGamma, Clamp(hi, 0.0F, 1.0F)), SampleTable(toGamma, Clamp(lo, 0.0F, 1.0F)), loOut)
                    If loJoint <> loOut Then RawDecodeService.SpreadAroundLuminance(qr, qg, qb, hiOut, loOut, loJoint, RawFromProPhoto)
                End If
            End If
            Dim s = RawFromProPhoto
            rr = SampleTable(toGamma, Clamp(s(0) * qr + s(1) * qg + s(2) * qb, 0.0F, 1.0F))
            gg = SampleTable(toGamma, Clamp(s(3) * qr + s(4) * qg + s(5) * qb, 0.0F, 1.0F))
            bb = SampleTable(toGamma, Clamp(s(6) * qr + s(7) * qg + s(8) * qb, 0.0F, 1.0F))
        End Sub

        ''' <summary>Die Belichtung wie in der RAW-Stufe auf einen Tonwert des entwickelten Bildes
        ''' (Gammawert): zurueck ins Linearlicht und durch die umgekehrte ACR3-Kurve auf die Rampe,
        ''' dort mal Faktor und bei 1 abgeschnitten, dann wieder durch die Kurve. Mit
        ''' <paramref name="blackFrom"/> und <paramref name="blackTo"/> rechnet sie den Schwarzabzug
        ''' der Rampe vorher und nachher mit (<see cref="MoveRamp"/>), ohne beide wie frueher nur den
        ''' Faktor. Je Kanal statt nach der RGBTone-Regel des Decodes; fuer die Zeit bis zum
        ''' Neuaufbau nah genug. Bei Faktor 1 der Wert selbst, bitgleich.
        '''
        ''' Unterscheiden sich <paramref name="kneeFrom"/> (das Knie im Quellbild) und
        ''' <paramref name="kneeTo"/>, wird zusaetzlich die Schulter getauscht: auf der Rampe
        ''' zurueck durch die alte, mal Faktor, vorwaerts durch die neue. Was im Quellbild am
        ''' Anschlag liegt, bleibt dort, so wie es der Neuaufbau aus ausgefressenen Daten auch
        ''' liefert.</summary>
        Friend Shared Function RawStageExposureAt(v As Single, gain As Single,
                                                  Optional kneeFrom As Double = 1.0,
                                                  Optional kneeTo As Double = 1.0,
                                                  Optional blackFrom As Double = 0.0,
                                                  Optional blackTo As Double = 0.0) As Single
            If gain = 1.0F AndAlso kneeFrom = kneeTo AndAlso blackFrom = blackTo Then Return v
            ' Eine 0 im Quellbild ist kein Wert AUF dem Schwarzpunkt, sondern einer an oder unter ihm,
            ' meist ein Kanal, den die Umrechnung nach sRGB unter null schob (gesaettigte Farben). Der
            ' Neuaufbau laesst ihn bei 0; der kleinere Schwarzabzug einer positiven Belichtung hob
            ' ihn hier an, und eine kraeftig farbige Flaeche kam im Vorgriff zu hell.
            If v <= 0.0F Then Return 0.0F
            Dim ramp = RawDecodeService.Acr3CurveInverse(SrgbToLinear(Clamp(v, 0.0F, 1.0F)))
            ' IMMER durch die Schulter, auch bei gleichem Knie: mit der Lichterrettung steht sie ab
            ' Werk bei 0,45, und alles darueber ist gestaucht. Den gestauchten Wert nur mal Faktor
            ' zu nehmen, machte die Lichter bei negativer Belichtung viel zu dunkel und flach, und
            ' beim Neuaufbau kamen sie hell zurueck. Ohne Schulter (Knie 1) ist der Weg bitgleich.
            Dim scene = MoveRamp(RawDecodeService.ShoulderInverse(ramp, kneeFrom), gain, blackFrom, blackTo)
            Return Clamp(LinearToSrgb(CSng(RawDecodeService.Acr3CurveAt(RawDecodeService.ShoulderAt(scene, kneeTo)))), 0.0F, 1.0F)
        End Function

        ''' <summary>Eine Stelle der alten Rampe auf der neuen: zurueck auf den Sensorwert (in
        ''' Einheiten des alten Weisspunkts, Abzug <paramref name="blackFrom"/>), dann vorwaerts mit
        ''' dem um <paramref name="gain"/> tieferen Weisspunkt und dem Abzug
        ''' <paramref name="blackTo"/>. Ohne Abzug genau <c>ramp * gain</c>. Den weichen Fuss der
        ''' Rampe um den Schwarzpunkt laesst sie aus; er ist schmaler als eine Tonwertstufe.</summary>
        Private Shared Function MoveRamp(ramp As Double, gain As Single, blackFrom As Double, blackTo As Double) As Double
            If blackFrom = 0.0 AndAlso blackTo = 0.0 Then Return ramp * gain
            Dim sensor = blackFrom + ramp * (1.0 - blackFrom)
            Return Math.Max(0.0, (sensor - blackTo) / (1.0 / gain - blackTo))
        End Function

        ''' <summary>Gibt einer absichtlich abgesenkten Lichterzone nach positiver Belichtung wieder
        ''' Abstand. Die RAW-Lichterrettung legt oberhalb des Weisspunkts echte Sensorwerte frei;
        ''' die Belichtungs-Schulter muss diese aber vor der 8-Bit-Ausgabe verdichten. Ohne den
        ''' Ausgleich wurden bei +0,30 EV Werte von 0,90 bis 1,00 auf nur etwa 0,94 bis 0,97
        ''' zusammengedrueckt. Der anschliessende Lichter-Regler sah dann praktisch eine Flaeche,
        ''' obwohl die Wolkenzeichnung noch vorhanden war.
        '''
        ''' Der Schritt gilt NUR, wenn die RAW-Rettung eingeschaltet ist, die Belichtung positiv
        ''' steht und der Nutzer die Lichter bewusst absenkt. Er erweitert ausschliesslich die
        ''' obere Zone und laesst den Weisspunkt unveraendert; normale Belichtung, JPEGs und ein
        ''' neutraler oder positiver Lichter-Regler bleiben bitgleich.</summary>
        Private Shared Function PreserveRecoveredHighlightSeparation(v As Single, peak As Single, adj As ImageAdjustments) As Single
            ' Nur die Belichtung, die die Kette rechnet: steckt sie schon im Quellbild (RAW-Stufe),
            ' hat die Rampe die geretteten Lichter selbst ausgerollt.
            ' Ebenso, wenn sie nur dem Neuaufbau aus der RAW-Stufe vorgreift.
            Dim chainExposure = adj?.ChainExposure()
            If adj Is Nothing OrElse Not adj.RawHighlightRecovery OrElse chainExposure <= 0.0F OrElse adj.Highlights >= 0.0F Then Return v
            If adj.ChainExposureInRawStage() Then Return v

            ' Der UI-Wert speichert 25 Punkte je EV. Bei +0,30 EV und Lichter -30 ergibt sich
            ' Faktor 1,54: genug Abstand fuer die gerettete Struktur, mit einer festen Obergrenze
            ' gegen unnatuerlichen Mikrokontrast bei extremen Einstellungen.
            Dim ev = Math.Min(5.0, CDbl(chainExposure) / 25.0)
            Dim loweredHighlights = Math.Min(1.0, -adj.Highlights / 100.0)
            Dim expansion = CSng(1.0 + Math.Min(0.75, ev * loweredHighlights * 6.0))
            If expansion <= 1.0F Then Return v

            ' EINE KUBISCHE HERMITE-KURVE zwischen einem unteren Anker und dem tatsaechlichen
            ' Schulter-Weiss (peak): am Anker Wert und Steigung 1, oben Steigung topSlope, Weiss
            ' trifft sie exakt. Mit 1,0 zu verankern waere falsch: nach positiver Belichtung liegt
            ' auch ein weisser Eingabepunkt durch die Schulter etwas darunter und wuerde sonst
            ' ungewollt dunkler.
            '
            ' Mehr Abstand oben bei festem Weiss heisst zwingend weniger Abstand darunter. Die
            ' Kurve verteilt das gleichmaessig ueber 0,75 bis Weiss: ihre kleinste Steigung ist
            ' 1 - (topSlope - 1) / 3, also 0,76 bei Faktor 1,54 und 0,67 am Deckel. Vorher dehnte
            ' eine Einblendung von 0,82 bis 0,94 den Abstand zum Weiss direkt, und knapp ueber
            ' 0,82 fiel die Steigung bis 0,26: helle Haut und heller Himmel verloren dort bis zur
            ' Haelfte ihrer Tonwertstufen. Monoton bleibt sie bis topSlope 2. Der Zuschlag von 35
            ' Prozent auf die obere Steigung haelt die Dehnung oben mindestens dort, wo sie vorher
            ' lag (Pruefung "+EV und Lichter erhalten die Zeichnung": 12,2 statt 12,0 Stufen).
            Const lowAnchor As Single = 0.75F
            If v <= lowAnchor OrElse peak <= lowAnchor + 0.05F Then Return v
            Dim topSlope = Math.Min(2.0F, 1.0F + (expansion - 1.0F) * 1.35F)
            Dim u = Clamp((v - lowAnchor) / (peak - lowAnchor), 0.0F, 1.0F)
            Dim shaped = u + u * u * (1.0F - u) * (1.0F - topSlope)
            Return Clamp(lowAnchor + (peak - lowAnchor) * shaped, 0.0F, 1.0F)
        End Function

        ''' <summary>Haengt eine Kanalkurve stetig an eine bereits gebaute Tabelle. Ersetzt das
        ''' heutige redLut(rgbLut(i)), bei dem der Zwischenwert auf ein Byte gerundet wird.</summary>
        Private Shared Function ChainCurveOntoTable(source As Single(), pointsCsv As String) As Single()
            If ImageAdjustments.IsIdentityCurve(pointsCsv) Then Return source
            Dim points = ParseCurvePoints(pointsCsv)
            Dim table = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                table(i) = Clamp(CSng(EvaluateCurveSplineReference(points, source(i) * 255.0) / 255.0), 0.0F, 1.0F)
            Next
            Return table
        End Function

        ''' <summary>Ergibt die Matrix fuer jede Eingabe ein Grau? Drei gleiche Farbzeilen ohne
        ''' Versatz - so sieht der S/W-Look aus, und so jede kuenftige Graumischung.</summary>
        Friend Shared Function IsGrayMatrix(m As Single()) As Boolean
            If m Is Nothing OrElse m.Length < 15 Then Return False
            For c = 0 To 4
                If m(c) <> m(5 + c) OrElse m(c) <> m(10 + c) Then Return False
            Next
            Return m(4) = 0.0F
        End Function

        ''' <summary>Tabellenzugriff mit linearer Interpolation. <paramref name="v"/> wird geklemmt -
        ''' die Kette darf nie ausserhalb [0,1] indizieren.</summary>
        Private Shared Function SampleTable(table As Single(), v As Single) As Single
            If v <= 0.0F Then Return table(0)
            If v >= 1.0F Then Return table(PointOpTableSize - 1)
            Dim pos = v * (PointOpTableSize - 1)
            Dim i = CInt(Math.Floor(pos))
            Dim f = pos - i
            Return table(i) + (table(i + 1) - table(i)) * f
        End Function

        ' ── Dithering ────────────────────────────────────────────────────────────

        ''' <summary>Geordnete 8x8-Bayer-Matrix, auf [-0.5, +0.5) normiert. Amplitude also genau
        ''' 1 LSB, Mittelwert 0 - der Rundungsfehler wird raeumlich verteilt statt aufaddiert.
        ''' Positionsbasiert und damit zeilenunabhaengig und deterministisch: Pflicht, weil die
        ''' Kette unter Parallel.For laeuft und wiederholte Laeufe bitgleich sein muessen.
        ''' Friend, weil das Entrauschen mit Modell beim Zurueckschreiben dieselbe Matrix nimmt.</summary>
        Friend Shared ReadOnly DitherMatrix As Single() = BuildBayer8()

        Private Shared Function BuildBayer8() As Single()
            ' Rekursive Bayer-Konstruktion: M(2n) = [4M(n), 4M(n)+2; 4M(n)+3, 4M(n)+1]
            Dim base2 = New Integer() {0, 2, 3, 1}
            Dim m4 = ExpandBayer(base2, 2)
            Dim m8 = ExpandBayer(m4, 4)
            Dim result = New Single(63) {}
            For i = 0 To 63
                result(i) = (m8(i) + 0.5F) / 64.0F - 0.5F
            Next
            Return result
        End Function

        Private Shared Function ExpandBayer(src As Integer(), size As Integer) As Integer()
            Dim n = size * 2
            Dim dst = New Integer(n * n - 1) {}
            For y = 0 To size - 1
                For x = 0 To size - 1
                    Dim v = src(y * size + x) * 4
                    dst(y * n + x) = v
                    dst(y * n + (x + size)) = v + 2
                    dst((y + size) * n + x) = v + 3
                    dst((y + size) * n + (x + size)) = v + 1
                Next
            Next
            Return dst
        End Function

        ''' <summary>Quantisierung mit Dither. Abschneiden statt Runden, weil der Dither-Term den
        ''' Rundungsversatz bereits enthaelt. Klemmt VOR der Konvertierung - CByte wirft bei
        ''' Ueberlauf (VB-Falle).</summary>
        Private Shared Function QuantizeDithered(v As Single, dither As Single) As Byte
            Dim scaled = v * 255.0F + 0.5F + dither
            If scaled <= 0.0F Then Return 0
            If scaled >= 255.0F Then Return 255
            Return CByte(Math.Floor(scaled))
        End Function

        ' ── Pufferzugriff mit Kanalindizes ───────────────────────────────────────

        ''' <summary>Wie TryBorrowBgraBuffer, akzeptiert aber AUCH Rgba8888 und liefert die
        ''' Kanalindizes mit. Objekt-Ebenen sind Rgba8888 - TryBorrowBgraBuffer lehnt die ab, weshalb
        ''' HSL/Split-Toning/Cube-LUT dort bisher auf GetPixel/SetPixel zurueckfielen (P/Invoke pro
        ''' Pixel). Damit entfaellt dieser Rueckfall ersatzlos.</summary>
        Private Shared Function TryBorrowRgbaLikeBuffer(bmp As SKBitmap, ByRef buffer As Byte(),
                                                        ByRef stride As Integer,
                                                        ByRef ri As Integer, ByRef gi As Integer,
                                                        ByRef bi As Integer, ByRef ai As Integer) As Boolean
            buffer = Nothing
            stride = 0
            ri = 0 : gi = 0 : bi = 0 : ai = 0
            If bmp Is Nothing Then Return False

            Select Case bmp.ColorType
                Case SKColorType.Bgra8888
                    ri = 2 : gi = 1 : bi = 0 : ai = 3
                Case SKColorType.Rgba8888
                    ri = 0 : gi = 1 : bi = 2 : ai = 3
                Case Else
                    Return False
            End Select

            stride = bmp.RowBytes
            Dim length = stride * bmp.Height
            If length <= 0 Then Return False
            buffer = New Byte(length - 1) {}
            Marshal.Copy(bmp.GetPixels(), buffer, 0, length)
            Return True
        End Function

        ' ── HSL ohne Byte-Zwischenstufe ──────────────────────────────────────────
        ' Bewusst DANEBENGELEGT statt RgbToHsl/HslToRgb ersetzt: die haben zehn weitere Nutzer und
        ' nehmen Bytes entgegen. Der Algorithmus ist 1:1 uebernommen - einschliesslich des Epsilons
        ' 0.00001 und der Reihenfolge der maxV-Vergleiche, weil beides bei Grautoenen und exakt
        ' gleichen Kanaelen ueber das Ergebnis entscheidet.
        '
        ' GERECHNET WIRD IN DOUBLE, nicht in Single. Der urspruengliche Grund ist inzwischen weg:
        ' GetHslBandAdjustments waehlte das Band einmal ueber HARTE Grenzen, und dort entschied auf
        ' der Grenze das letzte Bit, welcher Regler greift - gemessen sprang Pixel (128,127,124) bei
        ' Farbton exakt 45,0 in Single nach 44,999998 und damit um 27 Tonwerte. Heute wird zwischen
        ' den Baendern uebergeblendet, eine Grenze in diesem Sinn gibt es nicht mehr. Double bleibt
        ' trotzdem: der Gewinn dieser Stufe liegt im Wegfall der BYTE-Zwischenstufe, Single spart
        ' hier nichts Messbares, und die Zahlen der frueheren Messungen bleiben vergleichbar.

        ''' <summary>Kennlinie der HSL-Band-SAETTIGUNG. Eigene Kurve, nicht die von der Luminanz -
        ''' die beiden Groessen vertragen Verschiedenes: L = 1 ist Weiss (und darf nicht ausbrennen),
        ''' S = 1 ist nur volle Farbe.
        '''
        ''' <c>1 − f = (1−v) · e^(−a·v/(1−v))</c>. Die Enden sind dieselben wie bei der Parabel -
        ''' f(0) = 0 (Schwarz bleibt fest), f(1) = 1 (keine Klemmung), monoton, bei a = 0 exakt die
        ''' Kennlinie der Ruhe (bitgleich, ohne Sonderfall). Die STEIGUNG AM NULLPUNKT ist 1 + a und
        ''' damit dieselbe wie beim globalen Saettigungsregler: schwache Farben werden gleich stark
        ''' angehoben, erst nach oben biegt die Kurve weg, weil x2 auf einer bereits satten Farbe
        ''' nicht mehr in den Wertebereich passt.
        '''
        ''' WARUM NICHT MEHR DIE PARABEL: sie bog viel zu frueh ab. Gemessen an echten Farbwerten
        ''' brachte +100 auf dem Hauptband nur zwischen 16 und 58 Prozent mehr Chroma, waehrend der
        ''' globale Regler bei +100 genau verdoppelt - dieselbe Zahl am Regler bedeutete je nach
        ''' Regler etwas voellig anderes. Die Minusseite war davon nie betroffen: −100 entsaettigt
        ''' seit jeher vollstaendig. Der Regler war also einseitig, und genau so fuehlte er sich an.
        ''' Mit dieser Kurve (und dem Bandkern in GetHslBandAdjustments) kommen dieselben Farben auf
        ''' 28 bis 75 Prozent, ohne dass irgendwo geklemmt wird.
        '''
        ''' FOLGE FUER PRESETS: importierte Adobe-Werte wirken auf der Plusseite staerker als vorher.
        ''' Ein Gegenbeleg aus Lightroom liegt nicht vor (siehe LIGHTROOM_ANGLEICH.md, es fehlen
        ''' preset-freie Referenzexporte); die Eichung stuetzt sich auf den Vergleich mit dem
        ''' eigenen globalen Regler, nicht auf eine Messung gegen Adobe.</summary>
        Private Shared Function ApplyHslSaturationGain(value As Double, amount As Double) As Double
            If amount > 1.0 Then amount = 1.0 Else If amount < -1.0 Then amount = -1.0
            If amount = 0.0 Then Return value
            If amount < 0.0 Then Return value * (1.0 + amount)
            If value <= 0.0 Then Return 0.0
            If value >= 1.0 Then Return 1.0
            Return 1.0 - (1.0 - value) * Math.Exp(-amount * value / (1.0 - value))
        End Function

        ''' <summary>Kennlinie der HSL-Band-LUMINANZ. <paramref name="amount"/>
        ''' ist der Reglerwert geteilt durch 100 und mit der Chroma gewichtet, liegt also in [-1, 1];
        ''' <paramref name="value"/> ist L in [0, 1]. Ergebnis bleibt ohne Klemmung in [0, 1].
        '''
        ''' Die SAETTIGUNG hatte einmal dieselbe Kurve und hat inzwischen eine eigene, siehe
        ''' <see cref="ApplyHslSaturationGain"/>: bei L ist das obere Ende Weiss und darf nicht
        ''' ausbrennen, bei S ist es nur volle Farbe.
        '''
        ''' NACH OBEN: <c>v · (1 + a·(1−v))</c> - multiplikativ am unteren Ende, auslaufend zum
        ''' Endwert. Die Kennlinie hat hier zwei Fehler hinter sich, je einer pro Ende:
        ''' 1. URSPRUENGLICH stand hier <c>v · (1+a)</c> mit Kappung auf 1 - das brannte Farben AUS
        '''    (Luminanz +50: jedes Pixel ab L 0,67 wurde exakt Weiss, eine plattgedrueckte Flaeche
        '''    ohne Binnenzeichnung; bei der Saettigung kippte mit der Kappung auch der Farbton).
        ''' 2. Der ERSTE Fix interpolierte linear zum Endwert (<c>v + (1−v)·a</c>) - der hob dafuer
        '''    SCHWARZ an: f(0) = a, ein dunkles sattes Pixel (L 0,05) sprang bei +28 auf 0,32.
        '''    Gemessen am Konzertfoto-Vergleich: die Magenta/Purpur-Buehnenlichter hoben
        '''    den ganzen dunklen Hintergrund an, waehrend der Schwarzboden der Referenz exakt am
        '''    Kurven-Fusspunkt blieb - Adobes Regler nageln Schwarz fest.
        ''' Die Parabel erfuellt beide Enden: f(0) = 0 (Schwarz bleibt Schwarz, unten wirkt sie wie
        ''' die Multiplikation), f(1) = 1 mit Steigung 1−a (laeuft weich aus statt zu klemmen),
        ''' monoton fuer |a| <= 1 (f' = 1 + a − 2av >= 1 − a >= 0). Kein gekappter Bereich, Verlaeufe
        ''' bleiben ueberall unterscheidbar.
        '''
        ''' NACH UNTEN bleibt die Multiplikation gegen 0 (<c>v · (1+a)</c>). Sie kann nicht klemmen
        ''' (amount >= -1) und war immer richtig. Beide Zweige treffen sich bei a = 0 im Wert; die
        ''' Reglersteigung springt dort minimal (1·(1−v)-Faktor nur auf der Plusseite) - das liegt in
        ''' der REGLER-Achse, das Bild bleibt fuer jede Reglerstellung stetig.
        '''
        ''' EICHUNG GEGEN ADOBE: ±100 bedeutet damit wie bei Adobe "volle Wirkung", der Import
        ''' uebernimmt LuminanceAdjustment*/GrayMixer* weiterhin 1:1 (nur der Farbton braucht
        ''' HueImportScale).</summary>
        Private Shared Function ApplyHslBandGain(value As Double, amount As Double) As Double
            ' Die Parabel ist nur fuer |amount| <= 1 randtreu (f(1)=1). Der Preset-Import klemmt
            ' auf +-100, eine handbearbeitete .fpx/.fpxmp kann aber mehr enthalten - dann liefe
            ' das Ergebnis ueber 1 und HslToRgbF darueber aus dem Wertebereich.
            If amount > 1.0 Then amount = 1.0 Else If amount < -1.0 Then amount = -1.0
            If amount >= 0.0 Then Return value * (1.0 + amount * (1.0 - value))
            Return value * (1.0 + amount)
        End Function

        Private Shared Sub RgbToHslF(r As Double, g As Double, b As Double,
                                     ByRef h As Double, ByRef s As Double, ByRef l As Double)
            Dim maxV = Math.Max(r, Math.Max(g, b))
            Dim minV = Math.Min(r, Math.Min(g, b))
            l = (maxV + minV) / 2.0

            If Math.Abs(maxV - minV) < 0.00001 Then
                h = 0.0
                s = 0.0
                Return
            End If

            Dim d = maxV - minV
            s = If(l > 0.5, d / (2.0 - maxV - minV), d / (maxV + minV))
            If maxV = r Then
                h = (g - b) / d + If(g < b, 6.0, 0.0)
            ElseIf maxV = g Then
                h = (b - r) / d + 2.0
            Else
                h = (r - g) / d + 4.0
            End If
            h *= 60.0
        End Sub

        Private Shared Sub HslToRgbF(h As Double, s As Double, l As Double,
                                     ByRef r As Double, ByRef g As Double, ByRef b As Double)
            If s <= 0.0 Then
                r = l : g = l : b = l
                Return
            End If

            Dim q = If(l < 0.5, l * (1.0 + s), l + s - l * s)
            Dim p = 2.0 * l - q
            Dim hk = h / 360.0
            r = HueToRgbF(p, q, hk + 1.0 / 3.0)
            g = HueToRgbF(p, q, hk)
            b = HueToRgbF(p, q, hk - 1.0 / 3.0)
        End Sub

        Private Shared Function HueToRgbF(p As Double, q As Double, t As Double) As Double
            If t < 0 Then t += 1
            If t > 1 Then t -= 1
            If t < 1.0 / 6.0 Then Return p + (q - p) * 6.0 * t
            If t < 1.0 / 2.0 Then Return q
            If t < 2.0 / 3.0 Then Return p + (q - p) * (2.0 / 3.0 - t) * 6.0
            Return p
        End Function

        ''' <summary>Trilineare Cube-LUT-Abtastung in Gleitkomma - wie ProcessCubeLutPixel, aber mit
        ''' stetigem Eingang statt eines Bytes.</summary>
        Private Shared Sub SampleCubeLutF(table As Single(), size As Integer,
                                          ByRef r As Single, ByRef g As Single, ByRef b As Single)
            Dim maxIndex = size - 1
            Dim rf = Clamp(r, 0.0F, 1.0F) * maxIndex
            Dim gf = Clamp(g, 0.0F, 1.0F) * maxIndex
            Dim bf = Clamp(b, 0.0F, 1.0F) * maxIndex

            Dim r0 = CInt(Math.Floor(rf)) : Dim g0 = CInt(Math.Floor(gf)) : Dim b0 = CInt(Math.Floor(bf))
            Dim r1 = Math.Min(maxIndex, r0 + 1)
            Dim g1 = Math.Min(maxIndex, g0 + 1)
            Dim b1 = Math.Min(maxIndex, b0 + 1)
            Dim rt = rf - r0 : Dim gt = gf - g0 : Dim bt = bf - b0

            r = TrilinearChannel(table, size, r0, r1, g0, g1, b0, b1, rt, gt, bt, 0)
            g = TrilinearChannel(table, size, r0, r1, g0, g1, b0, b1, rt, gt, bt, 1)
            b = TrilinearChannel(table, size, r0, r1, g0, g1, b0, b1, rt, gt, bt, 2)
        End Sub

        ' ── Pixelzugriff mit GetPixel-Semantik ───────────────────────────────────

        ''' <summary>Liest einen Pixel aus einem geliehenen Puffer GENAU so, wie SKBitmap.GetPixel es
        ''' liefert: entpremultipliziert.
        '''
        ''' Gemessen: gespeichert (100,50,25,128) gibt GetPixel als (199,100,50,128)
        ''' zurueck. Wer eine Stufe von GetPixel/SetPixel auf Rohpuffer umstellt und das uebersieht,
        ''' aendert das Bild bei jedem teiltransparenten Pixel - lautlos.</summary>
        Friend Shared Sub ReadUnpremultiplied(buf As Byte(), o As Integer, ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                              ByRef r As Integer, ByRef g As Integer, ByRef b As Integer, ByRef a As Integer)
            a = buf(o + ai)
            If a = 255 Then
                r = buf(o + ri) : g = buf(o + gi) : b = buf(o + bi)
            ElseIf a = 0 Then
                r = 0 : g = 0 : b = 0
            Else
                r = Math.Min(255, buf(o + ri) * 255 \ a)
                g = Math.Min(255, buf(o + gi) * 255 \ a)
                b = Math.Min(255, buf(o + bi) * 255 \ a)
            End If
        End Sub

        ''' <summary>Schreibt einen Pixel GENAU so, wie SKBitmap.SetPixel es tut: premultipliziert.
        ''' Gegenstueck zu <see cref="ReadUnpremultiplied"/>.</summary>
        Friend Shared Sub WritePremultiplied(buf As Byte(), o As Integer, ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                             r As Byte, g As Byte, b As Byte, a As Integer)
            If a = 0 Then
                buf(o) = 0 : buf(o + 1) = 0 : buf(o + 2) = 0 : buf(o + 3) = 0
                Return
            End If
            If a <> 255 Then
                r = CByte(Math.Min(a, CInt(r) * a \ 255))
                g = CByte(Math.Min(a, CInt(g) * a \ 255))
                b = CByte(Math.Min(a, CInt(b) * a \ 255))
            End If
            buf(o + ri) = r
            buf(o + gi) = g
            buf(o + bi) = b
            buf(o + ai) = CByte(a)
        End Sub

        ' ── Die Basisschicht fuer Lichter und Tiefen ─────────────────
        '
        ' Lichter und Tiefen werten ihre Kennlinie an der geglaetteten Helligkeit der Umgebung aus,
        ' nicht am Bildpunkt; die Abweichung des Bildpunkts davon, also die Struktur, wandert
        ' unveraendert mit. Ein Lichterregler staucht so die grossen Helligkeitsunterschiede und
        ' laesst die Zeichnung in der hellen Flaeche stehen. Gemessen an Referenzentwicklungen mit je
        ' einem gesetzten Regler: bei Lichter und Tiefen trifft die Basisschicht besser als der
        ' Bildpunkt, bei Kontrast, Weiss und Schwarz schlechter (Audits, RAW_UND_FARBE.md).
        '
        ' Die Basisschicht ist ein kantenerhaltender Fuehrungsfilter, an sich selbst gefuehrt, auf
        ' einem verkleinerten Raster; die Koeffizienten werden auf die volle Aufloesung gelesen und
        ' dort am eigenen Grauwert des Bildpunkts ausgewertet. Harte Kanten bleiben damit in der
        ' Basis und bekommen keinen Saum.

        ''' <summary>Hoechstens so viele Punkte hat das Raster an der langen Kante. Auf dieser Groesse
        ''' sind Radius und Kantenschwelle gemessen.</summary>
        Private Const LocalToneGridEdge As Integer = 1024

        ''' <summary>Radius des Filters als Anteil der langen Kante. Gemessen lagen 1 und 2 % gleich
        ''' gut, 0,5 % und 4 % etwas schlechter; der Anteil macht die Stufe unabhaengig von der
        ''' Aufloesung, die Vorschau rechnet wie der Export. Auf dem Raster gilt er als gebrochener
        ''' Radius (FractionalBoxMean): auf ganze Rasterpunkte gerundet laege er je nach Bildgroesse
        ''' bis zu einem halben Punkt daneben.</summary>
        Private Const LocalToneRadius As Double = 0.01

        ''' <summary>Kantenschwelle des Filters im Quadrat des Gammawerts: Stufen deutlich ueber
        ''' 0,1 bleiben in der Basis. Gemessen war 0,01 besser als 0,003 und 0,03; bei 0,1 geht die
        ''' Kantentreue verloren.</summary>
        Private Const LocalToneEpsilon As Single = 0.01F

        ''' <summary>Breite der Glaettung, gegen die die Feinstruktur gemessen wird: die
        ''' Standardabweichung als Anteil der langen Kante, angenaehert durch drei Kastenmittel.
        '''
        ''' Die Verstaerkungen je Zone (ToneSliderCurves.DetailGain) sind an Vorschauen mit 1024
        ''' Punkten Kante gemessen, geglaettet mit drei Kastenmitteln vom Radius 3 (nominell „0,5 %",
        ''' Radius 0,5 % durch 1,7, gerundet). Das ist eine Standardabweichung von Wurzel aus 12
        ''' Punkten, also 0,338 % der Kante, und genau diese Breite gilt hier fuer jede Bildgroesse
        ''' (Diagnostics/Reglereichung/oertlich.py rechnet dieselbe). Ein auf ganze Rasterpunkte
        ''' gerundeter Radius traf sie nur bei 1024 Rasterpunkten; sonst lag sie je nach Bildgroesse
        ''' zwischen 0,33 und 0,48 %, und Vorschau und Export zeigten verschieden viel Struktur.</summary>
        Private Const LocalToneDetailSigma As Double = 0.0033829117335329633

        ''' <summary>Lange Kante, auf die sich Radius und Glaettung der Basisschicht beziehen; 0 heisst:
        ''' die Kante der sichtbaren Flaeche des Bildes, das gerade durch die Kette laeuft. Gesetzt nur
        ''' fuer die Ebene eines Objekts mit eigenen Anpassungen (WithLocalToneReference): dieselbe
        ''' Ebene entsteht im Bildrender, im Ausschnitt und im Kompositor verschieden gross und, im
        ''' Kompositor, ungedreht. Das Objektrechteck ist dagegen ueberall dasselbe.
        ''' Je Faden, weil Bildrender und Kompositor gleichzeitig laufen koennen; gelesen wird er auf
        ''' dem Faden, der die Kette aufruft, vor dem verteilten Durchlauf.</summary>
        <ThreadStatic> Private Shared _localToneReferenceEdge As Double

        ''' <summary>Welche Bildpunkte die Bildstatistik (MeasureToneReference) zaehlen darf: ein Byte je
        ''' Bildpunkt, 0 heisst draussen. Gesetzt vom Kompositor fuer ein Objekt, das ueber den
        ''' Bildrand reicht (RenderAnnotationOverlaySk); gilt nur fuer eine Bitmap genau dieser Groesse.
        ''' Je Faden wie _localToneReferenceEdge.</summary>
        <ThreadStatic> Private Shared _toneMeasureMask As Byte()
        <ThreadStatic> Private Shared _toneMeasureMaskWidth As Integer
        <ThreadStatic> Private Shared _toneMeasureMaskHeight As Integer

        ''' <summary>Rechnet die Kette jeden Bildpunkt fuer sich, ohne Nachbarn? Gesetzt nur fuer
        ''' das Gitter einer LUT (RenderPointOpLutGrid): dort liegen nebeneinander Farben, die im
        ''' Bild nie Nachbarn sind. Die oertliche Basis der Lichter und Tiefen folgt dann dem
        ''' Bildpunkt selbst (wie auf einer glatten Flaeche), und der Farbmischer nimmt seine
        ''' Fuehrung am Bildpunkt statt am geglaetteten Bild. Je Faden wie _localToneReferenceEdge;
        ''' gelesen vor dem verteilten Durchlauf.</summary>
        <ThreadStatic> Private Shared _pointwiseChain As Boolean

        ''' <summary>Fuehrt <paramref name="work"/> mit <paramref name="mask"/> als Messmaske aus und
        ''' stellt danach die vorige her. Nothing als Maske misst wie gewohnt alles.</summary>
        Friend Shared Function WithToneMeasureMask(mask As Byte(), width As Integer, height As Integer,
                                                   work As Func(Of SKBitmap)) As SKBitmap
            Dim previous = _toneMeasureMask
            Dim previousWidth = _toneMeasureMaskWidth
            Dim previousHeight = _toneMeasureMaskHeight
            _toneMeasureMask = mask
            _toneMeasureMaskWidth = width
            _toneMeasureMaskHeight = height
            Try
                Return work()
            Finally
                _toneMeasureMask = previous
                _toneMeasureMaskWidth = previousWidth
                _toneMeasureMaskHeight = previousHeight
            End Try
        End Function

        ''' <summary>Fuehrt <paramref name="work"/> mit <paramref name="referenceEdge"/> als Bezug der
        ''' Basisschicht aus (siehe _localToneReferenceEdge) und stellt danach den vorigen Bezug her.</summary>
        Friend Shared Function WithLocalToneReference(referenceEdge As Double, work As Func(Of SKBitmap)) As SKBitmap
            Dim previous = _localToneReferenceEdge
            _localToneReferenceEdge = Math.Max(0.0, referenceEdge)
            Try
                Return work()
            Finally
                _localToneReferenceEdge = previous
            End Try
        End Function

        ''' <summary>Die Basisschicht als Koeffizienten des Fuehrungsfilters auf dem Raster:
        ''' Basis = A * Grauwert + B, A und B bilinear auf den Bildpunkt gelesen. Dazu der geglaettete
        ''' Grauwert fuer das Strukturglied. Das Raster deckt nur die sichtbare Flaeche ab und
        ''' beginnt bei OriginX/OriginY.</summary>
        Friend NotInheritable Class LocalToneBase
            Public Width As Integer
            Public Height As Integer
            Public StepSize As Integer
            Public OriginX As Integer
            Public OriginY As Integer
            Public MeanA As Single()
            Public MeanB As Single()
            Public Smooth As Single()
            ''' Die Basis ist der Grauwert des Bildpunkts selbst, wie auf einer glatten Flaeche;
            ''' Raster und Koeffizienten bleiben leer. Nur fuer das Gitter einer LUT.
            Public FollowsPixel As Boolean
            Private _shaderValues As Short()
            Private ReadOnly _shaderValuesLock As New Object()
            Private _midtones As MidtonesGuide

            ''' <summary>Die grobe Fuehrungsebene der Mitteltoene auf demselben Raster
            ''' (AttachMidtonesGuide), Nothing ohne Mitteltoene.</summary>
            Public ReadOnly Property Midtones As MidtonesGuide
                Get
                    SyncLock _shaderValuesLock
                        Return _midtones
                    End SyncLock
                End Get
            End Property

            ''' <summary>Haengt die Fuehrungsebene an. Die Werte fuer den Shader tragen sie als letzten
            ''' Block (<see cref="MidtonesBlock"/>); eine andere Ebene wandelt sie deshalb neu.</summary>
            Public Sub AttachMidtones(guide As MidtonesGuide)
                SyncLock _shaderValuesLock
                    If Object.ReferenceEquals(_midtones, guide) Then Return
                    _midtones = guide
                    _shaderValues = Nothing
                End SyncLock
            End Sub

            ''' <summary>Der Block der Fuehrungsebene im Rasterbild der Karte: hinter A, B und dem
            ''' geglaetteten Grau, der Farbe der gehobenen Tiefen und der Farbe des Restores, wenn sie
            ''' eigene Felder hat (wie EncodeLocalBase und SmoothLocalBaseImages); -1 ohne Ebene.</summary>
            Public ReadOnly Property MidtonesBlock As Integer
                Get
                    If Midtones Is Nothing Then Return -1
                    Dim count = 3
                    If SmoothR IsNot Nothing OrElse SurroundOnGpu Then count += 3
                    If RestoreBlock >= 0 AndAlso RestoreBlock = count Then count += 3
                    Return count
                End Get
            End Property

            ''' <summary>Die Werte fuer den Shader der Karte, einmal je Basis gewandelt
            ''' (<paramref name="encode"/> bekommt Breite, Hoehe und die Basis).</summary>
            Public Function ShaderValues(encode As Func(Of Integer, Integer, LocalToneBase, Short())) As Short()
                SyncLock _shaderValuesLock
                    If _shaderValues Is Nothing Then _shaderValues = encode(Width, Height, Me)
                    Return _shaderValues
                End SyncLock
            End Function

            Public Sub Sample(x As Integer, y As Integer, gray As Single, ByRef baseValue As Single, ByRef smoothValue As Single)
                If FollowsPixel Then
                    baseValue = gray
                    smoothValue = gray
                    Return
                End If
                Dim gx = Math.Max(0.0F, Math.Min(Width - 1.0F, (x - OriginX + 0.5F) / StepSize - 0.5F))
                Dim gy = Math.Max(0.0F, Math.Min(Height - 1.0F, (y - OriginY + 0.5F) / StepSize - 0.5F))
                Dim x0 = CInt(Math.Floor(gx))
                Dim y0 = CInt(Math.Floor(gy))
                Dim x1 = Math.Min(x0 + 1, Width - 1)
                Dim y1 = Math.Min(y0 + 1, Height - 1)
                Dim fx = gx - x0
                Dim fy = gy - y0
                Dim w00 = (1.0F - fx) * (1.0F - fy), w01 = fx * (1.0F - fy)
                Dim w10 = (1.0F - fx) * fy, w11 = fx * fy
                Dim i00 = y0 * Width + x0, i01 = y0 * Width + x1
                Dim i10 = y1 * Width + x0, i11 = y1 * Width + x1
                Dim a = MeanA(i00) * w00 + MeanA(i01) * w01 + MeanA(i10) * w10 + MeanA(i11) * w11
                Dim b = MeanB(i00) * w00 + MeanB(i01) * w01 + MeanB(i10) * w10 + MeanB(i11) * w11
                baseValue = a * gray + b
                smoothValue = Smooth(i00) * w00 + Smooth(i01) * w01 + Smooth(i10) * w10 + Smooth(i11) * w11
            End Sub

            ''' <summary>Die geglaettete Farbe der Umgebung (Gammawerte nach den Stufen vor den
            ''' Tonzonen), nur fuer gehobene Tiefen in Fassung 1 mit Farbe aus der Umgebung
            ''' (ShadowsLiftGainSurround); sonst Nothing.</summary>
            Public SmoothR As Single()
            Public SmoothG As Single()
            Public SmoothB As Single()
            ''' <summary>Nur am Platzhalter der Karte (LocalToneBaseStubFor): die Farbe der Umgebung
            ''' glaettet erst der Auftrag dort, die Werte fehlen hier.</summary>
            Public SurroundOnGpu As Boolean

            ''' <summary>Liest die geglaettete Farbe der Umgebung bilinear wie <see cref="Sample"/>;
            ''' False ohne sie.</summary>
            Public Function SampleColor(x As Integer, y As Integer, ByRef r As Single, ByRef g As Single, ByRef b As Single) As Boolean
                If FollowsPixel OrElse SmoothR Is Nothing Then Return False
                Dim gx = Math.Max(0.0F, Math.Min(Width - 1.0F, (x - OriginX + 0.5F) / StepSize - 0.5F))
                Dim gy = Math.Max(0.0F, Math.Min(Height - 1.0F, (y - OriginY + 0.5F) / StepSize - 0.5F))
                Dim x0 = CInt(Math.Floor(gx))
                Dim y0 = CInt(Math.Floor(gy))
                Dim x1 = Math.Min(x0 + 1, Width - 1)
                Dim y1 = Math.Min(y0 + 1, Height - 1)
                Dim fx = gx - x0
                Dim fy = gy - y0
                Dim w00 = (1.0F - fx) * (1.0F - fy), w01 = fx * (1.0F - fy)
                Dim w10 = (1.0F - fx) * fy, w11 = fx * fy
                Dim i00 = y0 * Width + x0, i01 = y0 * Width + x1
                Dim i10 = y1 * Width + x0, i11 = y1 * Width + x1
                r = SmoothR(i00) * w00 + SmoothR(i01) * w01 + SmoothR(i10) * w10 + SmoothR(i11) * w11
                g = SmoothG(i00) * w00 + SmoothG(i01) * w01 + SmoothG(i10) * w10 + SmoothG(i11) * w11
                b = SmoothB(i00) * w00 + SmoothB(i01) * w01 + SmoothB(i10) * w10 + SmoothB(i11) * w11
                Return True
            End Function

            ''' <summary>Die geglaettete Farbe der Umgebung vor der Tonwertkurve, nur fuer den Restore
            ''' der Tonstufe in Fassung 1 (PointOpChain.ToneRestoreFromSurround); sonst Nothing. Ohne
            ''' Tonwertkurve dieselben Felder wie SmoothR, SmoothG, SmoothB, wenn auch die gesetzt sind.</summary>
            Public RestoreR As Single()
            Public RestoreG As Single()
            Public RestoreB As Single()
            ''' <summary>Nur am Platzhalter der Karte: die Farbe des Restores glaettet erst der Auftrag dort.</summary>
            Public RestoreOnGpu As Boolean
            ''' <summary>Ab welchem Block des Rasterbilds der Karte die Farbe des Restores steht (drei
            ''' Bloecke, Rot, Gruen, Blau); -1 ohne. Nach A, B und dem geglaetteten Grau (0 bis 2) und,
            ''' wenn sie eigene Felder hat, nach der Farbe der gehobenen Tiefen (3 bis 5).</summary>
            Public RestoreBlock As Integer = -1

            ''' <summary>Liest die Farbe des Restores bilinear wie <see cref="Sample"/>; False ohne sie.</summary>
            Public Function SampleRestoreColor(x As Integer, y As Integer, ByRef r As Single, ByRef g As Single, ByRef b As Single) As Boolean
                If FollowsPixel OrElse RestoreR Is Nothing Then Return False
                Dim gx = Math.Max(0.0F, Math.Min(Width - 1.0F, (x - OriginX + 0.5F) / StepSize - 0.5F))
                Dim gy = Math.Max(0.0F, Math.Min(Height - 1.0F, (y - OriginY + 0.5F) / StepSize - 0.5F))
                Dim x0 = CInt(Math.Floor(gx))
                Dim y0 = CInt(Math.Floor(gy))
                Dim x1 = Math.Min(x0 + 1, Width - 1)
                Dim y1 = Math.Min(y0 + 1, Height - 1)
                Dim fx = gx - x0
                Dim fy = gy - y0
                Dim w00 = (1.0F - fx) * (1.0F - fy), w01 = fx * (1.0F - fy)
                Dim w10 = (1.0F - fx) * fy, w11 = fx * fy
                Dim i00 = y0 * Width + x0, i01 = y0 * Width + x1
                Dim i10 = y1 * Width + x0, i11 = y1 * Width + x1
                r = RestoreR(i00) * w00 + RestoreR(i01) * w01 + RestoreR(i10) * w10 + RestoreR(i11) * w11
                g = RestoreG(i00) * w00 + RestoreG(i01) * w01 + RestoreG(i10) * w10 + RestoreG(i11) * w11
                b = RestoreB(i00) * w00 + RestoreB(i01) * w01 + RestoreB(i10) * w10 + RestoreB(i11) * w11
                Return True
            End Function

            ''' <summary>Der erste Block der Farbe des Restores im Rasterbild der Karte: gleich hinter
            ''' dem geglaetteten Grau, oder hinter der Farbe der gehobenen Tiefen, wenn beide eigene
            ''' Felder haben.</summary>
            Public Shared Function RestoreBlockFor(hasSurround As Boolean, sharesSurround As Boolean) As Integer
                Return If(hasSurround AndAlso Not sharesSurround, 6, 3)
            End Function
        End Class

        ''' <summary>Die Buntheit folgt dem oertlichen Hub von Tiefen und Lichtern. Die oertliche
        ''' Stufe verschiebt hellsten und dunkelsten Kanal um denselben Betrag, die Farbe blieb damit
        ''' fast gleich, wie weit ein Punkt auch gehoben oder gesenkt wurde. Beim Referenzprogramm
        ''' haengt sie am Hub, gemessen mit Diagnostics/Reglereichung/buntheit_abdunkeln.py an 57
        ''' Bildern (je Hubklasse Referenz durch uns, gleich ueber alle Ausgangsbuntheiten):
        ''' Tiefen +50 und +100 1,03 bei +4,5 L, 1,08 bei +7,5, 1,16 bei +10,5, 1,21 bei +15;
        ''' Tiefen -50 und -100 0,98 bei -4,5, 0,91 bei -7,5, 0,83 bei -10,5, 0,75 bei -15.
        ''' Lichter -25 bis -100 haengen an der Helligkeit des Punkts: unter L 60 verliert ein
        ''' abgedunkelter Punkt Farbe (0,98 bei -4,5, 0,90 bei -7,5, 0,87 bei -10,5, 0,78 bei -15),
        ''' ueber L 60 gewinnt er etwas (1,04 bei -7,5, 1,06 bei -10,5 und -15); bei -50 und -100
        ''' gleich, der scheinbare Gegensatz der beiden Stellungen kam aus dem Anteil heller Punkte.
        ''' Je Regler ein Exponentialgesetz ueber seinem Hub in L (gedaempft wie im Ganzen). Die
        ''' Tiefen gehen auf die Tabelle LocalColorGain (Faktor minus 1, am geglaetteten Basiswert).
        ''' Die Lichter rechnen JE BILDPUNKT (HighlightLiftChromaExcess), weil ihr Gesetz an der
        ''' Helligkeit des Punkts haengt: ein dunkler Punkt in heller Umgebung wird von den Lichtern
        ''' stark abgesenkt und muss dabei Farbe verlieren; am Basiswert bekam er das Gesetz der
        ''' hellen Stellen und gewann welche (gemessen: Lichter -36 an Punkten unter L 60 mit Hub
        ''' -6 bis -9 unveraendert 1,07 gegen 0,95 der Referenz). Lichter positiv sind nicht
        ''' gemessen und bleiben, wie sie sind.</summary>
        Private Const ShadowChromaUpPerL As Double = 0.019
        Private Const ShadowChromaUpFrom As Double = 3.0
        Private Const ShadowChromaDownPerL As Double = 0.025
        Private Const ShadowChromaDownFrom As Double = 3.5
        Private Const ShadowChromaMin As Double = 0.72
        Private Const ShadowChromaMax As Double = 1.25
        Private Const HighlightChromaDarkPerL As Double = 0.022
        Private Const HighlightChromaDarkFrom As Double = 3.5
        Private Const HighlightChromaDarkMin As Double = 0.75
        Private Const HighlightChromaBrightPerL As Double = 0.009
        Private Const HighlightChromaBrightFrom As Double = 4.0
        Private Const HighlightChromaBrightMax As Double = 1.07
        Private Const HighlightChromaBlendFromL As Double = 50.0
        Private Const HighlightChromaBlendToL As Double = 70.0
        ''' Die Fassung 1 der Lichter (ImageAdjustments.HighlightsChromaVersion): Abdunkeln in L, ab dem
        ''' warme Farben zur Buntheit einer Verstaerkung uebergehen und ab dem sie dort sind; Helligkeit
        ''' des Punkts, bis zu der das voll gilt und bei der es ausgelaufen ist; der Versatz der
        ''' Gammakurve, mit dem ein Hub im Gammawert zur Verstaerkung im Linearlicht wird. Gemessen mit
        ''' Diagnostics/Lichterfarbe. Festgeschrieben: andere Werte sind eine neue Fassung.
        Private Const HighlightChromaGainFromDrop As Double = 12.0
        Private Const HighlightChromaGainFullDrop As Double = 34.0
        Private Const HighlightChromaGainFullToL As Double = 65.0
        Private Const HighlightChromaGainEndL As Double = 90.0
        Private Const HighlightChromaGainGammaOffset As Double = 0.055
        ''' Nur fuer die Reglereichung (Messschalter REGLER_TIEFEN_BUNTHEIT=0 und
        ''' REGLER_LICHTER_BUNTHEIT=0), in der Anwendung immer an.
        Private Shared ShadowLiftChromaEnabled As Boolean = True
        Private Shared HighlightLiftChromaEnabled As Boolean = True

        Private Shared Function AddLiftChroma(table As Single(), adj As ImageAdjustments, reference As ToneReference) As Single()
            If adj.ShadowsLevel = 0 OrElse Not ShadowLiftChromaEnabled Then Return table
            Dim result = If(table, New Single(PointOpTableSize - 1) {})
            Dim any = table IsNot Nothing
            For i = 0 To PointOpTableSize - 1
                Dim v = i / CDbl(PointOpTableSize - 1)
                Dim lift = ToneZoneLift(adj, v, reference, ToneZonePart.ShadowsLocal)
                Dim dl = GrayVToLightness(Math.Min(1.0, Math.Max(0.0, v + lift))) - GrayVToLightness(v)
                Dim factor = 1.0
                If dl > ShadowChromaUpFrom Then
                    factor = Math.Min(ShadowChromaMax, Math.Exp(ShadowChromaUpPerL * (dl - ShadowChromaUpFrom)))
                ElseIf dl < -ShadowChromaDownFrom Then
                    factor = Math.Max(ShadowChromaMin, Math.Exp(-ShadowChromaDownPerL * (-dl - ShadowChromaDownFrom)))
                End If
                If factor <> 1.0 Then
                    result(i) += CSng(factor - 1.0)
                    any = True
                End If
            Next
            Return If(any, result, Nothing)
        End Function

        ''' <summary>Der oertliche Hub der Lichter allein ueber dem Basiswert (PointOpChain.
        ''' LocalHighlightShift), oder Nothing ohne abgesenkte Lichter.</summary>
        Private Shared Function BuildLocalHighlightShift(adj As ImageAdjustments, reference As ToneReference) As Single()
            If adj.Highlights >= 0 OrElse Not HighlightLiftChromaEnabled Then Return Nothing
            Dim table = New Single(PointOpTableSize - 1) {}
            For i = 0 To PointOpTableSize - 1
                table(i) = CSng(ToneZoneLift(adj, i / CDbl(PointOpTableSize - 1), reference, ToneZonePart.HighlightsLocal))
            Next
            Return table
        End Function

        ''' <summary>Buntheit je Bildpunkt aus dem Hub der Lichter, als Faktor minus 1 (wie
        ''' LocalColorGain): <paramref name="gray"/> ist der Grauwert des Punkts, <paramref
        ''' name="shift"/> der Hub der Lichter an seiner Basis. Unter L 50 das dunkle Gesetz (Farbe
        ''' geht), ueber L 70 das helle (Farbe kommt), dazwischen weich uebergeblendet. Ab
        ''' <paramref name="version"/> 1 (ImageAdjustments.HighlightsChromaVersion) gehen warme Farben
        ''' (<paramref name="warmth"/>, HighlightChromaWarmth) mit dem Abdunkeln weich zu der Buntheit
        ''' ueber, die dieselbe Absenkung als Verstaerkung im Linearlicht liesse: im Gammawert schrumpft
        ''' der Abstand der Kanaele dann im Verhaeltnis (Grau danach + 0,055) zu (Grau davor + 0,055).
        ''' Derselbe Rechenweg steht im Shader (hlChromaExcess).</summary>
        Friend Shared Function HighlightLiftChromaExcess(gray As Single, shift As Single, detailShift As Single,
                                                         Optional version As Integer = 0, Optional warmth As Single = 0.0F) As Single
            If shift >= 0.0F Then Return 0.0F
            ' Das tatsaechliche Abdunkeln des Punkts: Hub an der Basis plus Strukturglied. Bei
            ' Lichter -36 kam ein Gutteil davon aus dem Strukturglied, mit dem Hub allein blieb
            ' die Regel dort fast wirkungslos.
            EnsureGammaTables()
            Dim l As Double = SampleTable(_grayToLightnessTable, Clamp(gray, 0.0F, 1.0F))
            Dim down = l - SampleTable(_grayToLightnessTable, Clamp(gray + shift + detailShift, 0.0F, 1.0F))
            Dim dark = If(down > HighlightChromaDarkFrom,
                          Math.Max(HighlightChromaDarkMin, Math.Exp(-HighlightChromaDarkPerL * (down - HighlightChromaDarkFrom))), 1.0)
            Dim bright = If(down > HighlightChromaBrightFrom,
                            Math.Min(HighlightChromaBrightMax, Math.Exp(HighlightChromaBrightPerL * (down - HighlightChromaBrightFrom))), 1.0)
            Dim w = Math.Min(1.0, Math.Max(0.0, (l - HighlightChromaBlendFromL) / (HighlightChromaBlendToL - HighlightChromaBlendFromL)))
            w = w * w * (3.0 - 2.0 * w)
            Dim excess = dark + (bright - dark) * w - 1.0
            If version < 1 Then Return CSng(excess)
            Dim asGain As Double = (Clamp(gray + shift + detailShift, 0.0F, 1.0F) - gray) / (gray + HighlightChromaGainGammaOffset)
            Dim t = Math.Min(1.0, Math.Max(0.0, (down - HighlightChromaGainFromDrop) / (HighlightChromaGainFullDrop - HighlightChromaGainFromDrop)))
            t = t * t * (3.0 - 2.0 * t)
            Dim share = t * Math.Min(1.0, Math.Max(0.0, (HighlightChromaGainEndL - l) / (HighlightChromaGainEndL - HighlightChromaGainFullToL))) * warmth
            Return CSng(excess + share * (asGain - excess))
        End Function

        ''' <summary>Wie warm eine Farbe ist, fuer die Fassung 1 von HighlightLiftChromaExcess: 1, wo
        ''' Blau der kleinste Kanal ist, stetig bis 0, wo Blau der groesste ist; Grau zaehlt als warm
        ''' (dort ist kein Abstand, der sich aendern koennte).</summary>
        Friend Shared Function HighlightChromaWarmth(r As Single, g As Single, b As Single) As Single
            Dim hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b))
            If hi - lo < 0.000001F Then Return 1.0F
            Return 1.0F - Clamp((b - Math.Min(r, g)) / (hi - lo), 0.0F, 1.0F)
        End Function

        ''' <summary>Das Strukturglied als Tabelle ueber dem geglaetteten Grauwert: Faktor minus 1,
        ''' Lichter und Tiefen addiert, fuer die Helligkeit (<paramref name="luminance"/>) oder fuer
        ''' den Abstand der Kanaele vom Grau. Nothing, wenn beide Faktoren ueberall 1 sind. Der
        ''' Verstaerker der Helligkeit haengt an der ganzen Belichtung des Rezepts, auch dem Teil,
        ''' der schon in der RAW-Stufe steckt: geeicht ist er am Ergebnis nach Belichtung. Er gilt nur
        ''' fuer eine Quelle aus der RAW-Stufe (ImageAdjustments.BoostsLuminanceDetail); sonst traegt
        ''' die Helligkeit denselben Faktor wie die Buntheit.</summary>
        Private Shared Function BuildLocalDetailTable(adj As ImageAdjustments, luminance As Boolean) As Single()
            Dim table = New Single(PointOpTableSize - 1) {}
            Dim any = False
            Dim exposureEv = adj.Exposure / ImageAdjustments.ExposurePointsPerStop
            Dim boost = adj.BoostsLuminanceDetail()
            Dim gainAt = If(luminance,
                            New Func(Of String, Double, Double, Double)(Function(s, v, l) ToneSliderCurves.LuminanceDetailGain(s, v, l, exposureEv, boost)),
                            New Func(Of String, Double, Double, Double)(AddressOf ToneSliderCurves.DetailGain))
            For i = 0 To PointOpTableSize - 1
                Dim l = GrayVToLightness(i / CDbl(PointOpTableSize - 1))
                Dim excess = (gainAt("Highlights", adj.Highlights, l) - 1.0) +
                             (gainAt("Shadows", adj.ShadowsLevel, l) - 1.0)
                table(i) = CSng(excess)
                If Math.Abs(excess) > 0.000001 Then any = True
            Next
            Return If(any, table, Nothing)
        End Function

        ''' <summary>Baut die Basisschicht aus dem Bild, das gerade durch die Kette laeuft: je
        ''' Rasterfeld das Farbmittel, durch die Stufen VOR den Tonzonen geschickt, als Grauwert
        ''' gefiltert. Ein Ausschnitt bekaeme so eine andere Basis als das ganze Bild; die
        ''' Maskenebene im Rechteck nimmt solche Ebenen deshalb nicht
        ''' (ImageAdjustments.UsesLocalToneZones).
        '''
        ''' Gerechnet wird nur ueber das Rechteck der sichtbaren Bildpunkte: ein Objekt auf einer
        ''' Ebene von Bildgroesse bekommt so dasselbe Raster wie auf einer Ebene, die es knapp
        ''' umschliesst. Radius und Glaettung beziehen sich auf <paramref name="referenceEdge"/>,
        ''' ohne Angabe (0) auf die lange Kante dieses Rechtecks; auf einem deckenden Bild ist das die
        ''' lange Bildkante.</summary>
        Private Shared Function BuildLocalToneBase(srcBuf As Byte(), stride As Integer, width As Integer, height As Integer,
                                                   ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                                   srcPremul As Boolean, chain As PointOpChain,
                                                   referenceEdge As Double) As LocalToneBase
            Dim grid = BuildLocalToneGrid(srcBuf, stride, width, height, ri, gi, bi, ai, srcPremul, chain, referenceEdge)
            Dim built = LocalToneBaseFromGrid(grid, allowSmoothing:=True)
            AttachMidtonesGuide(chain, grid, built)
            Return built
        End Function

        ''' <summary>Die Basis zu einem Raster. Alles hier haengt nur am Raster und an den Radien.
        ''' Beim Ziehen von Lichtern, Tiefen, Weiss, Schwarz oder Dynamik bleibt das Raster Bit fuer
        ''' Bit gleich (die Stufen vor den Tonzonen stecken schon darin), und das Glaetten waere
        ''' dieselbe Rechnung noch einmal: gemessen gut drei Viertel der Basis. Ohne
        ''' <paramref name="allowSmoothing"/> nur aus dem Zwischenspeicher, sonst Nothing.</summary>
        Friend Shared Function LocalToneBaseFromGrid(grid As LocalToneGrid, allowSmoothing As Boolean) As LocalToneBase
            Dim cached = FindLocalToneBase(grid.Gray, grid.Coverage, grid.Width, grid.Height, grid.StepSize,
                                           grid.OriginX, grid.OriginY, grid.Radius, grid.SmoothRadius, grid.ColorR, grid.ColorG, grid.ColorB,
                                           grid.RestoreR, grid.RestoreG, grid.RestoreB)
            If cached IsNot Nothing OrElse Not allowSmoothing Then Return cached
            Dim built = SmoothLocalToneBase(grid.Gray, grid.Coverage, grid.Width, grid.Height, grid.StepSize,
                                            grid.OriginX, grid.OriginY, grid.Radius, grid.SmoothRadius)
            SmoothGridColors(grid, built)
            RememberLocalToneBase(grid.Gray, grid.Coverage, grid.Radius, grid.SmoothRadius, built, grid.ColorR, grid.ColorG, grid.ColorB,
                                  grid.RestoreR, grid.RestoreG, grid.RestoreB)
            Return built
        End Function

        ''' <summary>Glaettet die Farben eines Rasters auf die Basis: die der gehobenen Tiefen und die
        ''' des Restores der Tonstufe. Teilen sich beide ihre Felder, wird einmal geglaettet.</summary>
        Private Shared Sub SmoothGridColors(grid As LocalToneGrid, built As LocalToneBase)
            If grid.ColorR IsNot Nothing Then SmoothSurroundColor(grid, built)
            If grid.RestoreR Is Nothing Then Return
            If grid.RestoreSharesColor Then
                built.RestoreR = built.SmoothR : built.RestoreG = built.SmoothG : built.RestoreB = built.SmoothB
            Else
                built.RestoreR = SmoothGridChannel(grid, grid.RestoreR)
                built.RestoreG = SmoothGridChannel(grid, grid.RestoreG)
                built.RestoreB = SmoothGridChannel(grid, grid.RestoreB)
            End If
            built.RestoreBlock = LocalToneBase.RestoreBlockFor(grid.ColorR IsNot Nothing, grid.RestoreSharesColor)
        End Sub

        ''' <summary>Ein Farbkanal des Rasters mit derselben Glaettung wie der geglaettete Grauwert
        ''' (drei Kastenmittel), nach Deckung gewichtet wie dort.</summary>
        Private Shared Function SmoothGridChannel(grid As LocalToneGrid, values As Single()) As Single()
            Dim gw = grid.Width, gh = grid.Height
            Dim hasTransparency = grid.Coverage.Any(Function(value) value < 0.999999F)
            Dim weights = If(hasTransparency, grid.Coverage, Nothing)
            Dim weightsSmooth = If(hasTransparency, FractionalBoxMean(grid.Coverage, gw, gh, grid.SmoothRadius), Nothing)
            Dim s = values
            For pass = 1 To 3
                s = BoxMeanWithCoverage(s, weights, weightsSmooth, gw, gh, grid.SmoothRadius)
            Next
            Return s
        End Function

        ''' <summary>Die Farbe der Umgebung fuer gehobene Tiefen (ShadowsLiftGainSurround): je Kanal
        ''' dieselbe Glaettung wie der geglaettete Grauwert (drei Kastenmittel), nach Deckung
        ''' gewichtet wie dort.</summary>
        Private Shared Sub SmoothSurroundColor(grid As LocalToneGrid, built As LocalToneBase)
            Dim gw = grid.Width, gh = grid.Height
            Dim hasTransparency = grid.Coverage.Any(Function(value) value < 0.999999F)
            Dim weights = If(hasTransparency, grid.Coverage, Nothing)
            Dim weightsSmooth = If(hasTransparency, FractionalBoxMean(grid.Coverage, gw, gh, grid.SmoothRadius), Nothing)
            Dim smoothOf = Function(values As Single()) As Single()
                               Dim s = values
                               For pass = 1 To 3
                                   s = BoxMeanWithCoverage(s, weights, weightsSmooth, gw, gh, grid.SmoothRadius)
                               Next
                               Return s
                           End Function
            built.SmoothR = smoothOf(grid.ColorR)
            built.SmoothG = smoothOf(grid.ColorG)
            built.SmoothB = smoothOf(grid.ColorB)
        End Sub

        ''' <summary>Das Raster der Basisschicht vor dem Glaetten: je Feld der Grauwert nach den
        ''' Stufen vor den Tonzonen, die Deckung, Lage und Radien in Rasterpunkten. Geteilt zwischen
        ''' dem Glaetten auf dem Prozessor (SmoothLocalToneBase) und auf der Karte
        ''' (SmoothLocalToneBaseOnGpu).</summary>
        Friend NotInheritable Class LocalToneGrid
            Public Gray As Single()
            Public Coverage As Single()
            Public Width As Integer
            Public Height As Integer
            Public StepSize As Integer
            Public OriginX As Integer
            Public OriginY As Integer
            Public Radius As Double
            Public SmoothRadius As Double
            ''' Die Farbe je Feld nach den Stufen vor den Tonzonen (Gammawerte), nur wenn die Kette
            ''' gehobene Tiefen mit Farbe aus der Umgebung rechnet (ShadowsLiftGainSurround).
            Public ColorR As Single()
            Public ColorG As Single()
            Public ColorB As Single()
            ''' Die Farbe je Feld vor der Tonwertkurve (Gammawerte nach Vorgriff, Filmnegativ,
            ''' Weissabgleich und Farbmatrix), nur fuer den Restore der Tonstufe in Fassung 1
            ''' (PointOpChain.ToneRestoreFromSurround). Ohne Tonwertkurve dieselben Felder wie
            ''' ColorR, ColorG, ColorB, wenn auch die gesetzt sind (RestoreSharesColor).
            Public RestoreR As Single()
            Public RestoreG As Single()
            Public RestoreB As Single()
            ''' Die grobe Fuehrungsebene der Mitteltoene zu diesem Raster (AttachMidtonesGuide), nur
            ''' wenn die Kette Mitteltoene rechnet; das Glaetten auf der Karte legt sie als letzten
            ''' Block an (SmoothLocalToneBaseOnGpu).
            Public Midtones As MidtonesGuide

            ''' <summary>Dasselbe Raster als eigenes Objekt, ohne Fuehrungsebene; die Felder sind
            ''' gemeinsam und werden nur gelesen.</summary>
            Public Function ShareFields() As LocalToneGrid
                Dim copy = CType(MemberwiseClone(), LocalToneGrid)
                copy.Midtones = Nothing
                Return copy
            End Function

            ''' <summary>Dieselben Felder und Radien, also dieselbe geglaettete Basis?</summary>
            Public Function SharesFieldsWith(other As LocalToneGrid) As Boolean
                Return other IsNot Nothing AndAlso Object.ReferenceEquals(Gray, other.Gray) AndAlso
                       Object.ReferenceEquals(ColorR, other.ColorR) AndAlso Object.ReferenceEquals(RestoreR, other.RestoreR) AndAlso
                       Radius = other.Radius AndAlso SmoothRadius = other.SmoothRadius
            End Function

            ''' <summary>Teilt die Farbe des Restores ihre Felder mit der Farbe der gehobenen Tiefen?</summary>
            Public ReadOnly Property RestoreSharesColor As Boolean
                Get
                    Return RestoreR IsNot Nothing AndAlso Object.ReferenceEquals(RestoreR, ColorR)
                End Get
            End Property

            ''' <summary>Jedes Feld voll gedeckt? Nur dann rechnet die Karte; mit Durchsichtigkeit
            ''' mitteln die Kastenmittel nach Deckung gewichtet, das bleibt beim Prozessor.</summary>
            Public ReadOnly Property IsOpaque As Boolean
                Get
                    For Each value In Coverage
                        If value < 0.999999F Then Return False
                    Next
                    Return True
                End Get
            End Property
        End Class

        Private Shared Function BuildLocalToneGrid(srcBuf As Byte(), stride As Integer, width As Integer, height As Integer,
                                                   ri As Integer, gi As Integer, bi As Integer, ai As Integer,
                                                   srcPremul As Boolean, chain As PointOpChain,
                                                   referenceEdge As Double) As LocalToneGrid
            Dim bounds = VisibleBounds(srcBuf, stride, width, height, ai)
            If bounds.Width <= 0 OrElse bounds.Height <= 0 Then bounds = New SKRectI(0, 0, width, height)
            Dim originX = bounds.Left, originY = bounds.Top
            Dim boundsRight = bounds.Right, boundsBottom = bounds.Bottom
            Dim visibleEdge = Math.Max(bounds.Width, bounds.Height)
            Dim stepSize = LocalToneGridStep(visibleEdge)
            Dim gw = (bounds.Width + stepSize - 1) \ stepSize
            Dim gh = (bounds.Height + stepSize - 1) \ stepSize
            Dim gray = New Single(gw * gh - 1) {}
            Dim coverage = New Single(gw * gh - 1) {}
            Dim withColor = chain.LocalShadowGain IsNot Nothing AndAlso chain.LocalShadowGainParameters.Surround > 0.0
            Dim colorR = If(withColor, New Single(gw * gh - 1) {}, Nothing)
            Dim colorG = If(withColor, New Single(gw * gh - 1) {}, Nothing)
            Dim colorB = If(withColor, New Single(gw * gh - 1) {}, Nothing)
            Dim restoreR As Single() = Nothing, restoreG As Single() = Nothing, restoreB As Single() = Nothing
            NewRestoreColorArrays(chain, gw * gh, colorR, colorG, colorB, restoreR, restoreG, restoreB)
            Dim withRestore = restoreR IsNot Nothing
            EnsureGammaTables()
            Dim toLinear = _srgbToLinearTable
            Dim toGamma = _linearToSrgbTable
            ' Eigener Messpunkt: das Mitteln liest ALLE Bildpunkte und haengt nur am Bild, der Rest
            ' rechnet auf dem kleinen Raster. Lohnt ein Zwischenspeicher, steht es hier.
            PerformanceTraceService.Measure("Pixel: oertliche Basis, Raster mitteln", Sub()
            ForEachRow(gw, gh,
                Sub(gy)
                    Dim yStart = originY + gy * stepSize
                    Dim yEnd = Math.Min(boundsBottom, yStart + stepSize)
                    For gx = 0 To gw - 1
                        Dim xStart = originX + gx * stepSize
                        Dim xEnd = Math.Min(boundsRight, xStart + stepSize)
                        Dim sumR = 0.0F, sumG = 0.0F, sumB = 0.0F
                        Dim totalAlpha = 0.0F
                        For y = yStart To yEnd - 1
                            Dim row = y * stride
                            For x = xStart To xEnd - 1
                                Dim o = row + x * 4
                                Dim a = srcBuf(o + ai)
                                If a = 0 Then Continue For
                                Dim weight = a / 255.0F
                                If a = 255 OrElse Not srcPremul Then
                                    sumR += srcBuf(o + ri) / 255.0F * weight
                                    sumG += srcBuf(o + gi) / 255.0F * weight
                                    sumB += srcBuf(o + bi) / 255.0F * weight
                                Else
                                    Dim inv = 1.0F / a
                                    sumR += Math.Min(1.0F, srcBuf(o + ri) * inv) * weight
                                    sumG += Math.Min(1.0F, srcBuf(o + gi) * inv) * weight
                                    sumB += Math.Min(1.0F, srcBuf(o + bi) * inv) * weight
                                End If
                                totalAlpha += weight
                            Next
                        Next
                        Dim value = 0.0F
                        If totalAlpha > 0 Then
                            Dim rr = sumR / totalAlpha, gg = sumG / totalAlpha, bb = sumB / totalAlpha
                            If withRestore Then
                                ' Die Farbe fuer den Restore vor der Tonwertkurve, dort, wo er misst.
                                ApplyStagesBeforeTone(rr, gg, bb, chain, toLinear, toGamma)
                                restoreR(gy * gw + gx) = rr : restoreG(gy * gw + gx) = gg : restoreB(gy * gw + gx) = bb
                                ApplyToneBefore(rr, gg, bb, chain)
                            Else
                                ApplyStagesBeforeToneZones(rr, gg, bb, chain, toLinear, toGamma)
                            End If
                            value = LocalToneGray(rr, gg, bb, toLinear, toGamma)
                            If withColor Then
                                colorR(gy * gw + gx) = rr : colorG(gy * gw + gx) = gg : colorB(gy * gw + gx) = bb
                            End If
                        End If
                        gray(gy * gw + gx) = value
                        coverage(gy * gw + gx) = totalAlpha / ((xEnd - xStart) * (yEnd - yStart))
                    Next
                End Sub)
            End Sub)

            Dim radii = LocalToneGridRadii(stepSize, visibleEdge, referenceEdge)
            Return New LocalToneGrid With {
                .Gray = gray, .Coverage = coverage, .Width = gw, .Height = gh, .StepSize = stepSize,
                .OriginX = originX, .OriginY = originY, .Radius = radii.Radius, .SmoothRadius = radii.SmoothRadius,
                .ColorR = colorR, .ColorG = colorG, .ColorB = colorB,
                .RestoreR = restoreR, .RestoreG = restoreG, .RestoreB = restoreB}
        End Function

        ''' <summary>Schrittweite des Rasters der oertlichen Basis zur langen Kante der sichtbaren
        ''' Flaeche: hoechstens LocalToneGridEdge Felder an der langen Kante.</summary>
        Private Shared Function LocalToneGridStep(visibleEdge As Integer) As Integer
            Return Math.Max(1, CInt(Math.Ceiling(visibleEdge / CDbl(LocalToneGridEdge))))
        End Function

        ''' <summary>Radius und Glaettung in Bildpunkten der vollen Aufloesung, umgerechnet aufs Raster,
        ''' als Bruchteil statt auf ganze Rasterpunkte gerundet. Die Glaettung zieht die Breite ab, die
        ''' schon das Zusammenfassen eines Rasterfelds mitbringt (ein Kasten aus stepSize Punkten hat
        ''' die Varianz (stepSize^2 - 1) / 12 Bildpunkte zum Quadrat). Eine Stelle fuer das Raster des
        ''' Prozessors, das aus den Farbmitteln der Kartenanzeige und das der Ebenen auf der Karte.</summary>
        Private Shared Function LocalToneGridRadii(stepSize As Integer, visibleEdge As Integer,
                                                   referenceEdge As Double) As (Radius As Double, SmoothRadius As Double)
            Dim edge = If(referenceEdge > 0.0, referenceEdge, CDbl(visibleEdge))
            Dim radius = LocalToneRadius * edge / stepSize
            Dim sigmaPixels = LocalToneDetailSigma * edge
            Dim gridVariance = Math.Max(0.0, (sigmaPixels * sigmaPixels - (CDbl(stepSize) * stepSize - 1.0) / 12.0) /
                                             (CDbl(stepSize) * stepSize))
            Return (radius, FractionalBoxRadiusForVariance(gridVariance / 3.0))
        End Function

        ''' <summary>Dasselbe Raster wie BuildLocalToneBase, fuer den Weg ueber die Karte; Nothing,
        ''' wenn das Bild kein 8-Bit-Format hat.</summary>
        Friend Shared Function BuildLocalToneGridFor(source As SKBitmap, chain As PointOpChain, referenceEdge As Double) As LocalToneGrid
            Dim srcBuf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            If Not TryRentRgbaLikeBuffer(source, srcBuf, length, stride, ri, gi, bi, ai) Then Return Nothing
            Try
                Return BuildLocalToneGrid(srcBuf, stride, source.Width, source.Height, ri, gi, bi, ai,
                                          source.AlphaType = SKAlphaType.Premul, chain, referenceEdge)
            Finally
                ReturnPooledBuffer(srcBuf)
            End Try
        End Function

        ''' <summary>Das Glaetten auf dem Prozessor, fuer einen Weg ueber die Karte, der dort nicht
        ''' rechnen konnte.</summary>
        Friend Shared Function SmoothLocalToneGrid(grid As LocalToneGrid) As LocalToneBase
            Dim built = SmoothLocalToneBase(grid.Gray, grid.Coverage, grid.Width, grid.Height, grid.StepSize,
                                            grid.OriginX, grid.OriginY, grid.Radius, grid.SmoothRadius)
            ' Seit die Karte auch die Farbe der Umgebung glaettet, kommt ein Raster mit ihr hierher,
            ' wenn die Karte scheitert; ebenso mit der Farbe des Restores.
            SmoothGridColors(grid, built)
            ' Und mit der Fuehrungsebene der Mitteltoene, die schon am Raster haengt.
            If grid.Midtones IsNot Nothing Then built.AttachMidtones(grid.Midtones)
            Return built
        End Function

        ''' <summary>Ein gemerktes Ergebnis der Basisschicht samt dem Raster, aus dem es entstand.</summary>
        Private NotInheritable Class LocalToneBaseEntry
            Public Gray As Single()
            Public Coverage As Single()
            Public Radius As Double
            Public SmoothRadius As Double
            Public ColorR As Single()
            Public ColorG As Single()
            Public ColorB As Single()
            Public RestoreR As Single()
            Public RestoreG As Single()
            Public RestoreB As Single()
            Public Result As LocalToneBase
        End Class

        ''' <summary>Wenige Eintraege, weil Zugvorschau, volle Vorschau und Zoom-Detail
        ''' abwechselnd mit verschiedenen Rastern kommen.</summary>
        Private Const LocalToneBaseCacheSize As Integer = 4
        Private Shared ReadOnly _localToneBaseCache As New List(Of LocalToneBaseEntry)()
        Private Shared ReadOnly _localToneBaseCacheLock As New Object()

        ''' <summary>Das gemerkte Ergebnis fuer genau dieses Raster, oder Nothing. Verglichen wird
        ''' jeder Wert, nicht ein Fingerabdruck: ein Treffer liefert so dasselbe wie die Rechnung.</summary>
        Private Shared Function FindLocalToneBase(gray As Single(), coverage As Single(), gw As Integer, gh As Integer,
                                                  stepSize As Integer, originX As Integer, originY As Integer,
                                                  radius As Double, smoothRadius As Double,
                                                  Optional colorR As Single() = Nothing, Optional colorG As Single() = Nothing,
                                                  Optional colorB As Single() = Nothing, Optional restoreR As Single() = Nothing,
                                                  Optional restoreG As Single() = Nothing, Optional restoreB As Single() = Nothing) As LocalToneBase
            SyncLock _localToneBaseCacheLock
                For i = 0 To _localToneBaseCache.Count - 1
                    Dim entry = _localToneBaseCache(i)
                    Dim r = entry.Result
                    If r.Width <> gw OrElse r.Height <> gh OrElse r.StepSize <> stepSize OrElse
                       r.OriginX <> originX OrElse r.OriginY <> originY OrElse
                       entry.Radius <> radius OrElse entry.SmoothRadius <> smoothRadius Then Continue For
                    If Not SameValues(entry.Gray, gray) OrElse Not SameValues(entry.Coverage, coverage) Then Continue For
                    ' Mit Farbe der Umgebung nur ein Eintrag, der dieselbe traegt.
                    If colorR IsNot Nothing AndAlso (entry.ColorR Is Nothing OrElse Not SameValues(entry.ColorR, colorR) OrElse
                       Not SameValues(entry.ColorG, colorG) OrElse Not SameValues(entry.ColorB, colorB)) Then Continue For
                    ' Ebenso mit der Farbe des Restores der Tonstufe.
                    If restoreR IsNot Nothing AndAlso (entry.RestoreR Is Nothing OrElse Not SameValues(entry.RestoreR, restoreR) OrElse
                       Not SameValues(entry.RestoreG, restoreG) OrElse Not SameValues(entry.RestoreB, restoreB)) Then Continue For
                    ' Nach vorn: die Eintraege stehen nach letzter Nutzung.
                    _localToneBaseCache.RemoveAt(i)
                    _localToneBaseCache.Insert(0, entry)
                    Return r
                Next
            End SyncLock
            Return Nothing
        End Function

        Private Shared Sub RememberLocalToneBase(gray As Single(), coverage As Single(), radius As Double, smoothRadius As Double,
                                                 result As LocalToneBase, Optional colorR As Single() = Nothing,
                                                 Optional colorG As Single() = Nothing, Optional colorB As Single() = Nothing,
                                                 Optional restoreR As Single() = Nothing, Optional restoreG As Single() = Nothing,
                                                 Optional restoreB As Single() = Nothing)
            SyncLock _localToneBaseCacheLock
                _localToneBaseCache.Insert(0, New LocalToneBaseEntry With {
                    .Gray = gray, .Coverage = coverage, .Radius = radius, .SmoothRadius = smoothRadius,
                    .ColorR = colorR, .ColorG = colorG, .ColorB = colorB,
                    .RestoreR = restoreR, .RestoreG = restoreG, .RestoreB = restoreB, .Result = result})
                If _localToneBaseCache.Count > LocalToneBaseCacheSize Then _localToneBaseCache.RemoveAt(_localToneBaseCache.Count - 1)
            End SyncLock
        End Sub

        Private Shared Function SameValues(a As Single(), b As Single()) As Boolean
            If a.Length <> b.Length Then Return False
            For i = 0 To a.Length - 1
                If a(i) <> b(i) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Der Teil der Basisschicht, der nur am Raster haengt: Fuehrungsfilter und Glaettung.
        ''' Die Eingaben werden nicht veraendert (der Zwischenspeicher haelt sie).</summary>
        Private Shared Function SmoothLocalToneBase(gray As Single(), coverage As Single(), gw As Integer, gh As Integer,
                                                    stepSize As Integer, originX As Integer, originY As Integer,
                                                    radius As Double, smoothRadius As Double) As LocalToneBase
            Dim squares = New Single(gray.Length - 1) {}
            For i = 0 To gray.Length - 1
                squares(i) = gray(i) * gray(i)
            Next
            ' Ein leeres Rasterfeld ist KEIN schwarzer Bildpunkt. Die Deckung wird bei jedem
            ' Mittel mitgefuehrt; auf deckenden Bildern bleibt der bisherige schnelle Weg. Ihr
            ' Kastenmittel haengt nur am Radius und wird je Radius einmal gerechnet, nicht bei
            ' jedem der sieben Mittel neu.
            Dim hasTransparency = coverage.Any(Function(value) value < 0.999999F)
            Dim weights = If(hasTransparency, coverage, Nothing)
            Dim weightsMean = If(hasTransparency, FractionalBoxMean(coverage, gw, gh, radius), Nothing)
            Dim weightsSmooth = If(hasTransparency, FractionalBoxMean(coverage, gw, gh, smoothRadius), Nothing)
            Dim mean = BoxMeanWithCoverage(gray, weights, weightsMean, gw, gh, radius)
            Dim meanSquare = BoxMeanWithCoverage(squares, weights, weightsMean, gw, gh, radius)
            Dim coefA = New Single(gray.Length - 1) {}
            Dim coefB = New Single(gray.Length - 1) {}
            For i = 0 To gray.Length - 1
                Dim variance = Math.Max(0.0F, meanSquare(i) - mean(i) * mean(i))
                coefA(i) = variance / (variance + LocalToneEpsilon)
                coefB(i) = mean(i) - coefA(i) * mean(i)
            Next
            Dim smooth = gray
            For pass = 1 To 3
                smooth = BoxMeanWithCoverage(smooth, weights, weightsSmooth, gw, gh, smoothRadius)
            Next
            Return New LocalToneBase With {
                .Width = gw, .Height = gh, .StepSize = stepSize,
                .OriginX = originX, .OriginY = originY,
                .MeanA = BoxMeanWithCoverage(coefA, weights, weightsMean, gw, gh, radius),
                .MeanB = BoxMeanWithCoverage(coefB, weights, weightsMean, gw, gh, radius),
                .Smooth = smooth
            }
        End Function

        ''' <summary>Wie weit die Basisschicht eines Bildes mit der langen Kante
        ''' <paramref name="edge"/> um einen Bildpunkt herum liest, in Bildpunkten: der Fuehrungsfilter
        ''' mittelt zweimal mit seinem Radius (erst die Statistik, dann die Koeffizienten), die
        ''' Glaettung des Strukturglieds dreimal mit ihrem; dazu ein Rasterfeld fuer das bilineare
        ''' Lesen. Fuer Ebenen, die nur ueber einem Ausschnitt neu gerechnet werden sollen.</summary>
        Friend Shared Function LocalToneReach(edge As Double) As Double
            If edge <= 0.0 Then Return 0.0
            Dim stepSize = Math.Max(1.0, Math.Ceiling(edge / LocalToneGridEdge))
            Dim guidedReach = 2.0 * (Math.Ceiling(LocalToneRadius * edge / stepSize) + 1.0) * stepSize
            Dim sigma = LocalToneDetailSigma * edge / stepSize
            Dim smoothReach = 3.0 * (Math.Ceiling(FractionalBoxRadiusForVariance(sigma * sigma / 3.0)) + 1.0) * stepSize
            Return Math.Max(guidedReach, smoothReach) + 2.0 * stepSize
        End Function

        ''' <summary>Das Rechteck um alle nicht voll durchsichtigen Bildpunkte (rechte und untere Kante
        ''' ausschliessend); leer, wenn keiner sichtbar ist. Auf einem deckenden Bild liest es je
        ''' Zeile nur die beiden Randpunkte.</summary>
        Private Shared Function VisibleBounds(srcBuf As Byte(), stride As Integer, width As Integer, height As Integer,
                                              ai As Integer) As SKRectI
            Dim top = -1
            For y = 0 To height - 1
                If RowHasVisiblePixel(srcBuf, y * stride, width, ai) Then
                    top = y
                    Exit For
                End If
            Next
            If top < 0 Then Return SKRectI.Empty
            Dim bottom = top
            For y = height - 1 To top Step -1
                If RowHasVisiblePixel(srcBuf, y * stride, width, ai) Then
                    bottom = y
                    Exit For
                End If
            Next
            Dim left = width, right = -1
            For y = top To bottom
                Dim row = y * stride
                For x = 0 To left - 1
                    If srcBuf(row + x * 4 + ai) <> 0 Then
                        left = x
                        Exit For
                    End If
                Next
                For x = width - 1 To right + 1 Step -1
                    If srcBuf(row + x * 4 + ai) <> 0 Then
                        right = x
                        Exit For
                    End If
                Next
            Next
            If right < left Then Return SKRectI.Empty
            Return New SKRectI(left, top, right + 1, bottom + 1)
        End Function

        Private Shared Function RowHasVisiblePixel(srcBuf As Byte(), row As Integer, width As Integer, ai As Integer) As Boolean
            For x = 0 To width - 1
                If srcBuf(row + x * 4 + ai) <> 0 Then Return True
            Next
            Return False
        End Function

        ''' <summary>Mittelt nur sichtbare Anteile; transparente Felder verdunkeln die Umgebung nicht.
        ''' <paramref name="coverageMean"/> ist das Kastenmittel der Deckung mit demselben Radius; der
        ''' Aufrufer rechnet es einmal fuer alle Mittel dieses Radius.</summary>
        Private Shared Function BoxMeanWithCoverage(source As Single(), coverage As Single(), coverageMean As Single(),
                                                    width As Integer, height As Integer, radius As Double) As Single()
            If coverage Is Nothing Then Return FractionalBoxMean(source, width, height, radius)
            Dim weighted = New Single(source.Length - 1) {}
            For i = 0 To source.Length - 1
                weighted(i) = source(i) * coverage(i)
            Next
            Dim sums = FractionalBoxMean(weighted, width, height, radius)
            For i = 0 To sums.Length - 1
                sums(i) = If(coverageMean(i) > 0.0000001F, sums(i) / coverageMean(i), 0.0F)
            Next
            Return sums
        End Function

        ''' <summary>Der gebrochene Radius eines Kastenmittels (FractionalBoxMean) mit der Varianz
        ''' <paramref name="variance"/> in Rasterpunkten zum Quadrat. Mit dem Bruchteil f waechst die
        ''' Varianz stetig von r(r+1)/3 (f = 0) bis (r+1)(r+2)/3 (f = 1); drei solche Mittel
        ''' hintereinander haben die dreifache Varianz.</summary>
        Private Shared Function FractionalBoxRadiusForVariance(variance As Double) As Double
            If variance <= 0.0 Then Return 0.0
            Dim whole = 0
            While (whole + 1.0) * (whole + 2.0) / 3.0 <= variance
                whole += 1
            End While
            ' Summe von k^2 ueber -whole..whole und das Gewicht der beiden Randpunkte.
            Dim inner = whole * (whole + 1.0) * (2.0 * whole + 1.0) / 3.0
            Dim edgeSquare = (whole + 1.0) * (whole + 1.0)
            Dim part = (variance * (2.0 * whole + 1.0) - inner) / (2.0 * (edgeSquare - variance))
            Return whole + Math.Max(0.0, Math.Min(1.0, part))
        End Function

        ''' <summary>Die Stufen der Kette VOR den Tonzonen, fuer ein Rasterfeld der Basisschicht:
        ''' Filmnegativ, Weissabgleich, Farbmatrix und die Tonwertkurve davor. Dieselbe Rechnung und
        ''' Reihenfolge wie im Durchlauf (RunPointOpChain, Stufen 1 bis 3); wer dort eine Stufe vor
        ''' den Tonzonen einfuegt, traegt sie hier nach.</summary>
        Private Shared Sub ApplyStagesBeforeToneZones(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                      chain As PointOpChain, toLinear As Single(), toGamma As Single())
            ApplyStagesBeforeTone(rr, gg, bb, chain, toLinear, toGamma)
            ApplyToneBefore(rr, gg, bb, chain)
        End Sub

        ''' <summary>Die Tonwertkurve vor den Tonzonen (PointOpChain.ToneBefore), je Kanal oder mit
        ''' PointOpChain.ToneBeforeByExtremes farbtonerhaltend.</summary>
        Private Shared Sub ApplyToneBefore(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, chain As PointOpChain)
            If chain.ToneBefore Is Nothing Then Return
            If chain.ToneBeforeByExtremes Then
                ApplyRawStageToneCore(rr, gg, bb, chain.ToneBefore, _srgbToLinearTable, _linearToSrgbTable)
                Return
            End If
            rr = SampleTable(chain.ToneBefore, rr)
            gg = SampleTable(chain.ToneBefore, gg)
            bb = SampleTable(chain.ToneBefore, bb)
        End Sub

        ''' <summary>Braucht die Kette eine Basis aus dem Bild? Fuer oertliche Lichter und Tiefen und
        ''' fuer den Restore der Tonstufe in Fassung 1 (seine Farbe der Umgebung).</summary>
        Friend Shared Function ChainNeedsLocalBase(chain As PointOpChain) As Boolean
            Return chain IsNot Nothing AndAlso (chain.LocalToneZones IsNot Nothing OrElse chain.ToneRestoreFromSurround)
        End Function

        ''' <summary>Legt die Felder fuer die Farbe der Umgebung des Restores der Tonstufe an
        ''' (PointOpChain.ToneRestoreFromSurround), Nothing ohne ihn. Ohne Tonwertkurve davor ist sie
        ''' dieselbe wie die Farbe der Umgebung der gehobenen Tiefen; liegen beide vor, teilen sie sich
        ''' dann dieselben Felder.</summary>
        Private Shared Sub NewRestoreColorArrays(chain As PointOpChain, count As Integer,
                                                 colorR As Single(), colorG As Single(), colorB As Single(),
                                                 ByRef restoreR As Single(), ByRef restoreG As Single(), ByRef restoreB As Single())
            restoreR = Nothing : restoreG = Nothing : restoreB = Nothing
            If Not chain.ToneRestoreFromSurround Then Return
            If colorR IsNot Nothing AndAlso chain.ToneBefore Is Nothing Then
                restoreR = colorR : restoreG = colorG : restoreB = colorB
                Return
            End If
            restoreR = New Single(count - 1) {}
            restoreG = New Single(count - 1) {}
            restoreB = New Single(count - 1) {}
        End Sub

        ''' <summary>Die Stufen vor der Tonstufe (Vorgriff, Filmnegativ, Weissabgleich, Farbmatrix),
        ''' ohne die Tonwertkurve davor (ToneBefore): dort misst der Restore der Tonstufe die
        ''' Saettigung (PreMixerStages.ApplyTone).</summary>
        Private Shared Sub ApplyStagesBeforeTone(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                                 chain As PointOpChain, toLinear As Single(), toGamma As Single())
            If chain.RawStageTone IsNot Nothing Then ApplyRawStageTone(rr, gg, bb, chain.RawStageTone, toLinear, toGamma, chain.RawStageShadowSaturation, chain.RawStageInProPhoto, chain.RawStageJointTables)
            If chain.NegR IsNot Nothing Then
                rr = SampleTable(chain.NegR, rr)
                gg = SampleTable(chain.NegG, gg)
                bb = SampleTable(chain.NegB, bb)
                If chain.NegMonochrome Then
                    Dim gray = 0.299F * rr + 0.587F * gg + 0.114F * bb
                    rr = gray : gg = gray : bb = gray
                End If
            End If
            Dim wbm = chain.WhiteBalanceMatrix
            If wbm IsNot Nothing Then
                Dim sr = rr, sg = gg, sb = bb
                ApplyWhiteBalanceStage(rr, gg, bb, wbm, chain.WhiteBalanceRampIn, chain.WhiteBalanceRampOut,
                                       chain.WhiteBalanceRampProPhoto, toLinear, toGamma)
                If chain.ProfileCube IsNot Nothing Then AddProfileCube(rr, gg, bb, sr, sg, sb, chain.ProfileCube, chain.ProfileCubeSize)
            End If
            If chain.SaturationFactor.HasValue Then ApplySaturationBeforeCurve(rr, gg, bb, chain.SaturationFactor.Value, toLinear, toGamma)
            Dim m = chain.ColorMatrix
            If m IsNot Nothing Then
                Dim nr = m(0) * rr + m(1) * gg + m(2) * bb + m(4)
                Dim ng = m(5) * rr + m(6) * gg + m(7) * bb + m(9)
                Dim nb = m(10) * rr + m(11) * gg + m(12) * bb + m(14)
                rr = Clamp(nr, 0.0F, 1.0F)
                gg = Clamp(ng, 0.0F, 1.0F)
                bb = Clamp(nb, 0.0F, 1.0F)
            End If
        End Sub

        ''' <summary>Kastenmittel mit gebrochenem Radius <paramref name="radius"/>: die Punkte bis zum
        ''' ganzen Teil des Radius zaehlen voll, der naechste auf jeder Seite mit dem Bruchteil. So
        ''' waechst die Breite stetig mit dem Radius statt in ganzen Rasterpunkten; bei ganzem Radius
        ''' ist es das gewoehnliche Kastenmittel. Zeilen- und dann spaltenweise ueber Praefixsummen;
        ''' am Rand ueber die vorhandenen Punkte gemittelt.</summary>
        Private Shared Function FractionalBoxMean(source As Single(), width As Integer, height As Integer, radius As Double) As Single()
            Dim whole = CInt(Math.Floor(Math.Max(0.0, radius)))
            Dim part = Math.Max(0.0, radius) - whole
            Dim rows = New Single(source.Length - 1) {}
            Dim result = New Single(source.Length - 1) {}
            ForEachRow(width, height,
                Sub(y)
                    Dim offset = y * width
                    Dim prefix = New Double(width) {}
                    For x = 0 To width - 1
                        prefix(x + 1) = prefix(x) + source(offset + x)
                    Next
                    For x = 0 To width - 1
                        rows(offset + x) = CSng(FractionalWindowMean(prefix, width, x, whole, part))
                    Next
                End Sub)
            ' Spalten in STREIFEN von BoxColumnBand nebeneinanderliegenden Spalten, Zeile fuer Zeile
            ' durchlaufen. Je Spalte einzeln hiesse, mit einer ganzen Rasterzeile Abstand durch den
            ' Speicher zu springen - bei 1024 Feldern 4 KB je Schritt, und jeder Schritt ein neuer
            ' Zwischenspeicher-Fehlgriff. Gerechnet wird je Spalte exakt dasselbe in derselben
            ' Reihenfolge wie vorher (Praefixsumme von oben nach unten, dann dasselbe Fenster), das
            ' Ergebnis ist also bitgleich.
            Dim bands = (width + BoxColumnBand - 1) \ BoxColumnBand
            Dim columnBand As Action(Of Integer) =
                Sub(band)
                    Dim x0 = band * BoxColumnBand
                    Dim span = Math.Min(BoxColumnBand, width - x0)
                    ' Praefixsummen des Streifens, zeilenweise abgelegt: (height + 1) Zeilen zu span.
                    Dim prefix = New Double((height + 1) * span - 1) {}
                    For y = 0 To height - 1
                        Dim src = y * width + x0
                        Dim before = y * span
                        Dim after = before + span
                        For j = 0 To span - 1
                            prefix(after + j) = prefix(before + j) + rows(src + j)
                        Next
                    Next
                    For y = 0 To height - 1
                        Dim dst = y * width + x0
                        For j = 0 To span - 1
                            result(dst + j) = CSng(FractionalWindowMeanStrided(prefix, span, j, height, y, whole, part))
                        Next
                    Next
                End Sub
            If CLng(width) * height < ParallelPixelThreshold Then
                For band = 0 To bands - 1
                    columnBand(band)
                Next
            Else
                Parallel.For(0, bands, columnBand)
            End If
            Return result
        End Function

        ''' <summary>Wie viele nebeneinanderliegende Spalten FractionalBoxMean gemeinsam durchlaeuft.
        ''' 64 Werte zu acht Byte je Zeile sind acht Zwischenspeicherzeilen: genug, dass jeder Zugriff
        ''' trifft, und klein genug, dass sich die Streifen auf die Kerne verteilen.</summary>
        Private Const BoxColumnBand As Integer = 64

        ''' <summary><see cref="FractionalWindowMean"/> fuer Praefixsummen, die mit Abstand
        ''' <paramref name="stride"/> ab <paramref name="offset"/> abgelegt sind. Dieselbe Rechnung in
        ''' derselben Reihenfolge, damit das Ergebnis bitgleich bleibt.</summary>
        Private Shared Function FractionalWindowMeanStrided(prefix As Double(), stride As Integer, offset As Integer,
                                                            count As Integer, center As Integer,
                                                            whole As Integer, part As Double) As Double
            Dim i0 = Math.Max(0, center - whole)
            Dim i1 = Math.Min(count, center + whole + 1)
            Dim sum = prefix(i1 * stride + offset) - prefix(i0 * stride + offset)
            Dim weight As Double = i1 - i0
            If part > 0.0 Then
                Dim before = center - whole - 1
                If before >= 0 Then
                    sum += part * (prefix((before + 1) * stride + offset) - prefix(before * stride + offset))
                    weight += part
                End If
                Dim after = center + whole + 1
                If after < count Then
                    sum += part * (prefix((after + 1) * stride + offset) - prefix(after * stride + offset))
                    weight += part
                End If
            End If
            Return sum / weight
        End Function

        ''' <summary>Ein Fenster des gebrochenen Kastenmittels ueber den Praefixsummen einer Zeile oder
        ''' Spalte mit <paramref name="count"/> Punkten.</summary>
        Private Shared Function FractionalWindowMean(prefix As Double(), count As Integer, center As Integer,
                                                     whole As Integer, part As Double) As Double
            Dim i0 = Math.Max(0, center - whole)
            Dim i1 = Math.Min(count, center + whole + 1)
            Dim sum = prefix(i1) - prefix(i0)
            Dim weight As Double = i1 - i0
            If part > 0.0 Then
                Dim before = center - whole - 1
                If before >= 0 Then
                    sum += part * (prefix(before + 1) - prefix(before))
                    weight += part
                End If
                Dim after = center + whole + 1
                If after < count Then
                    sum += part * (prefix(after + 1) - prefix(after))
                    weight += part
                End If
            End If
            Return sum / weight
        End Function

        ''' <summary>Die Stufen der Kette bis vor den HSL-Block: Vorgriff auf die RAW-Stufe,
        ''' Filmnegativ, Weissabgleich (mit Kalibrierung), Farbmatrix und Tonstufe. Eine eigene
        ''' Einheit, weil sie je Bildpunkt ZWEIMAL laeuft, wenn der Farbmischer aktiv ist: fuer den
        ''' Bildpunkt und fuer seine Fuehrungsfarbe (MixerGuideSigma).</summary>
        Private NotInheritable Class PreMixerStages
            Private ReadOnly m, wbm, toLinear, toGamma, sr, sg, sb, toneBefore, toneZones, rawStageTone,
                             negR, negG, negB, localZones, localDetail, localColor, rawShadow, toneChroma,
                             wbRampIn, wbRampOut, profileCube, master, localHighlight, shadowGain, shadowGainWeight As Single()
            Private ReadOnly profileCubeSize As Integer
            Private ReadOnly negMono, curvesMelissa, rawInProPhoto, wbRampProPhoto, toneBeforeByExtremes, saturates As Boolean
            Private ReadOnly saturationFactor As Single
            Private ReadOnly highlightChromaVersion As Integer
            Private ReadOnly localBase As LocalToneBase
            Private ReadOnly shadowGainParameters As ShadowsGainParameters
            Private ReadOnly rawJoint As RawStageJoint
            Private ReadOnly midStops As Double
            Private ReadOnly midHighlightLift As Single()
            Private ReadOnly midGuide As MidtonesGuide

            ''' <summary>Die Kurven laufen HINTER dem Farbmischer (CurvesAfterMixer): Apply laesst sie
            ''' aus, der Durchlauf ruft ApplyCurves nach Mischer und Punktfarbe.</summary>
            Public ReadOnly DefersCurves As Boolean

            Public Sub New(chain As PointOpChain, base As LocalToneBase, linearTable As Single(), gammaTable As Single())
                m = chain.ColorMatrix
                wbm = chain.WhiteBalanceMatrix
                wbRampIn = chain.WhiteBalanceRampIn
                wbRampOut = chain.WhiteBalanceRampOut
                wbRampProPhoto = chain.WhiteBalanceRampProPhoto
                profileCube = chain.ProfileCube
                profileCubeSize = chain.ProfileCubeSize
                saturates = chain.SaturationFactor.HasValue
                saturationFactor = If(saturates, chain.SaturationFactor.Value, 1.0F)
                toLinear = linearTable
                toGamma = gammaTable
                sr = chain.ScalarR
                sg = chain.ScalarG
                sb = chain.ScalarB
                master = chain.MelissaMaster
                toneBefore = chain.ToneBefore
                toneBeforeByExtremes = chain.ToneBefore IsNot Nothing AndAlso chain.ToneBeforeByExtremes
                toneZones = chain.ToneZones
                toneChroma = chain.ToneChroma
                rawStageTone = chain.RawStageTone
                rawShadow = chain.RawStageShadowSaturation
                rawInProPhoto = chain.RawStageInProPhoto
                rawJoint = chain.RawStageJointTables
                negR = chain.NegR
                negG = chain.NegG
                negB = chain.NegB
                negMono = chain.NegMonochrome
                curvesMelissa = chain.CurvesInMelissa
                localZones = chain.LocalToneZones
                localDetail = chain.LocalDetailGain
                localColor = chain.LocalColorGain
                localHighlight = chain.LocalHighlightShift
                highlightChromaVersion = chain.LocalHighlightChromaVersion
                shadowGain = chain.LocalShadowGain
                shadowGainWeight = chain.LocalShadowGainWeight
                shadowGainParameters = chain.LocalShadowGainParameters
                localBase = base
                ' Die Mitteltoene nur mit ihrer Fuehrungsebene an der Basis (AttachMidtonesGuide).
                midGuide = If(chain.MidtonesStops <> 0.0 AndAlso base IsNot Nothing, base.Midtones, Nothing)
                If midGuide IsNot Nothing AndAlso Not Object.ReferenceEquals(midGuide.Parameters, chain.MidtonesParameters) Then midGuide = Nothing
                midStops = If(midGuide IsNot Nothing, chain.MidtonesStops, 0.0)
                midHighlightLift = chain.MidtonesHighlightLift
                DefersCurves = CurvesAfterMixer(chain)
            End Sub

            ''' <summary>Die Verstaerkung der Mitteltoene an einem Bildpunkt (Fassung 1), aus der Lage
            ''' der Region nach dem echten Weg der Tiefen. Haengt nur an (<paramref name="x"/>,
            ''' <paramref name="y"/>) und an der Kette, nicht an der Farbe: je Bildpunkt einmal
            ''' gerechnet, lesen Bildpunkt, Umgebung des Restores und Fuehrung des Farbmischers dieselbe
            ''' (siehe ApplyTone, midGainAt).</summary>
            Private Function MidtonesGainAt(x As Integer, y As Integer) As Single
                Dim coarse = SampleTable(toGamma, Clamp(CSng(0.18 * Math.Pow(2.0, midGuide.Sample(x, y))), 0.0F, 1.0F))
                ' Die Lage nach dem echten Weg der Tiefen: ein Grau vom Wert der Ebene durch die
                ' Tonzonen samt Verstaerkung der gehobenen Tiefen, ohne die Lichter (ihr Hub wieder
                ' abgezogen). Die Tabelle der Tiefen allein ist flacher als dieser Weg; an ihr gelesen
                ' kehrte -2 auf gehobenen Tiefen einen Verlauf um.
                Dim tr = coarse, tg = coarse, tb = coarse
                ApplyLocalToneZones(tr, tg, tb, toneZones, localZones, coarse, coarse, 0.0F, 0.0F, coarse,
                                    shadowGain, shadowGainWeight, shadowGainParameters,
                                    -SampleTable(midHighlightLift, coarse))
                Dim t = Clamp(tg, 0.0F, 1.0F)
                Dim level = Math.Log(Math.Max(SampleTable(toLinear, t), MidtonesFloorLinear) / 0.18, 2.0)
                Return MidtonesGain(midStops, level, midGuide.Center, midGuide.Parameters)
            End Function

            ''' <summary>Was die Lichter an der Lage nach den Mitteltoenen mehr heben oder senken, auf
            ''' den Hub der Tonzonen: die Basis <paramref name="baseValue"/> des Bildpunkts mal der
            ''' Verstaerkung <paramref name="gain"/> (MidtonesGainAt). Haengt an der Basis, also an der
            ''' Farbe, und wird je Aufruf gerechnet.</summary>
            Private Function MidtonesHighlightShift(baseValue As Single, gain As Single) As Single
                Dim b = Clamp(baseValue, 0.0F, 1.0F)
                Dim moved = SampleTable(toGamma, Clamp(SampleTable(toLinear, b) * gain, 0.0F, 1.0F))
                Return SampleTable(midHighlightLift, moved) - SampleTable(midHighlightLift, b)
            End Function

            ''' <summary>Die Punkt- und Kanalkurven allein, fuer den Durchlauf hinter dem Farbmischer.</summary>
            Public Sub ApplyCurves(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single)
                ApplyCurvesInMelissa(rr, gg, bb, sr, sg, sb, master, toLinear, toGamma)
            End Sub

            ''' <summary>Rechnet die Stufen auf (rr, gg, bb) und liefert die HSL-Saettigung vor der
            ''' Tonstufe fuer deren Restore (0, wenn er nicht greift). <paramref name="midGainAt"/> wie
            ''' an ApplyTone.</summary>
            Public Function Apply(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, x As Integer, y As Integer,
                                  ByRef midGainAt As Single) As Double
                ApplyBeforeTone(rr, gg, bb)
                Return ApplyTone(rr, gg, bb, x, y, RestoreChromaFloor, RestoreChromaWidth, midGainAt)
            End Function

            ''' <summary>Die Stufen 0 bis 2: Vorgriff auf die RAW-Stufe, Filmnegativ, Weissabgleich und
            ''' Farbmatrix.</summary>
            Public Sub ApplyBeforeTone(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single)
                ' --- 0. Vorgriff auf den Neuaufbau aus der RAW-Stufe (vor allem anderen) ---
                If rawStageTone IsNot Nothing Then ApplyRawStageTone(rr, gg, bb, rawStageTone, toLinear, toGamma, rawShadow, rawInProPhoto, rawJoint)

                ' --- 1. Filmnegativ (vor allen Farbanpassungen) ---
                If negR IsNot Nothing Then
                    rr = SampleTable(negR, rr)
                    gg = SampleTable(negG, gg)
                    bb = SampleTable(negB, bb)
                    If negMono Then
                        ' Erst kanalweise auf die eigene Basis normiert (nimmt auch dem
                        ' S/W-Traeger seinen Eigenfarbton), DANN entsaettigen - wie die
                        ' Compose-Reihenfolge der Altstufe (Tabelle innen, Graumatrix aussen).
                        Dim gray = 0.299F * rr + 0.587F * gg + 0.114F * bb
                        rr = gray : gg = gray : bb = gray
                    End If
                End If

                ' --- 1b. Weissabgleich als Adaption, im LINEARLICHT, ab Modell 4 bei RAW auf der
                ' Rampe vor der ACR3-Kurve (ApplyWhiteBalanceStage) ---
                If wbm IsNot Nothing Then
                    Dim beforeR = rr, beforeG = gg, beforeB = bb
                    ApplyWhiteBalanceStage(rr, gg, bb, wbm, wbRampIn, wbRampOut, wbRampProPhoto, toLinear, toGamma)
                    If profileCube IsNot Nothing Then AddProfileCube(rr, gg, bb, beforeR, beforeG, beforeB, profileCube, profileCubeSize)
                End If

                ' --- 1c. Saettigung der Fassung 1, vor der Tonkurve (ApplySaturationBeforeCurve) ---
                If saturates Then ApplySaturationBeforeCurve(rr, gg, bb, saturationFactor, toLinear, toGamma)

                ' --- 2. Farbmatrix. Skia klemmt danach auf [0,1] (gemessen) - hier ebenso. ---
                If m IsNot Nothing Then
                    Dim nr = m(0) * rr + m(1) * gg + m(2) * bb + m(4)
                    Dim ng = m(5) * rr + m(6) * gg + m(7) * bb + m(9)
                    Dim nb = m(10) * rr + m(11) * gg + m(12) * bb + m(14)
                    rr = If(nr < 0.0F, 0.0F, If(nr > 1.0F, 1.0F, nr))
                    gg = If(ng < 0.0F, 0.0F, If(ng > 1.0F, 1.0F, ng))
                    bb = If(nb < 0.0F, 0.0F, If(nb > 1.0F, 1.0F, nb))
                End If
            End Sub

            ''' <summary>Stufe 3, die Tonstufe, auf eine Farbe nach den Stufen 0 bis 2; liefert die
            ''' HSL-Saettigung vor ihr fuer den Restore (0, wenn er nicht greift). Das Chroma-Tor
            ''' oeffnet ab <paramref name="chromaFloor"/> und ist voll nach weiteren
            ''' <paramref name="chromaWidth"/>: in Fassung 0 des Restores 0,02 und 0,04, fuer die
            ''' Umgebung in Fassung 1 ToneRestoreVersion1.ChromaFloor und das Doppelte davon.
            ''' <paramref name="midGainAt"/> ist die Verstaerkung der Mitteltoene an (x, y)
            ''' (MidtonesGainAt), Single.NaN, solange sie fuer diesen Bildpunkt noch nicht gerechnet
            ''' ist; der erste Aufruf traegt sie ein, die weiteren am selben Bildpunkt lesen sie.</summary>
            Public Function ApplyTone(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, x As Integer, y As Integer,
                                      chromaFloor As Double, chromaWidth As Double, ByRef midGainAt As Single) As Double
                If sr Is Nothing Then Return 0.0
                Return ApplyToneGated(rr, gg, bb, x, y, SaturationBeforeTone(rr, gg, bb, chromaFloor, chromaWidth), midGainAt)
            End Function

            ''' <summary>Die HSL-Saettigung vor der Tonstufe, schon mit Chroma-Tor und Auslauf ueber
            ''' der Helligkeit gewichtet, aber noch ohne das Tor des Farbtons (RestoreHueGate, erst nach
            ''' der Tonstufe bekannt); 0, wo der Restore nicht greift: Helligkeit ab 0,25 oder Chroma
            ''' bis <paramref name="chromaFloor"/>. Ist sie 0, liefert auch ApplyTone 0.</summary>
            Private Shared Function SaturationBeforeTone(rr As Single, gg As Single, bb As Single,
                                                         chromaFloor As Double, chromaWidth As Double) As Double
                ' Die HSL-Saettigung VOR der Tonstufe festhalten: die per-Kanal-Kurven
                ' duerfen sie nach unten nicht druecken (Restore unten). Gemessen am
                ' Adobe-Referenz-Render (DCP-Basis, DNG-SDK-Reihenfolge) desselben Fotos:
                ' Die Grundabstimmung der Referenz hebt die Tiefen mit KOMPRESSIVER Steigung
                ' (~0,6) und verdoppelt dabei trotzdem die Chroma - das geht nur, wenn die
                ' Tonstufen sich konstant-S verhalten (Chroma waechst mit der Hebung mit).
                ' Unsere per-Kanal-Anwendung skaliert die Chroma dagegen mit der Steigung
                ' und entsaettigte die Tiefen (0,059 gegen LRs 0,106 am Konzertfoto).
                ' NUR nach unten begrenzen: wo die Kurve die Saettigung ERHOEHT (S-Kurven-
                ' Kontrast in den Mitten), bleibt die per-Kanal-Wirkung erhalten. Und NUR
                ' fuer die TIEFEN (Gewicht 1 unter L 0,10, smoothstep auslaufend bis 0,25):
                ' der Vergleich traegt nur den Schatten-Lift als konstant-S; ein globaler
                ' Restore uebersaettigte gemessen die Mitten (Bin 0,2-0,3: 0,169 gegen LRs
                ' 0,067), wo die Referenz der per-Kanal-Senkung des Presets folgt.
                '
                ' CHROMA-TOR ist Pflicht: HSL-S ist in den Tiefen riesig,
                ' obwohl kaum Farbe da ist - ein fast schwarzes Pixel (4,0,0) hat S = 1,0.
                ' Ohne Tor haette der Restore aus einem einzelnen Sensor-LSB nach der
                ' Aufhellung gesaettigtes Rot gemacht ((61,0,0) statt (31,30,30)). Getort
                ' wird an der ECHTEN Chroma (max-min), die in HSL genau der Zaehler von S
                ' ist: dunkles Teal (10,25,25) hat 0,059 und kommt voll durch, ein LSB
                ' Rauschen 0,016 und bleibt draussen.
                Dim satVorTon As Double = 0.0
                ' S und L direkt aus max/min statt ueber RgbToHslF: der Farbton wird hier
                ' nicht gebraucht, und diese Stufe laeuft bei JEDER Tonbearbeitung.
                Dim vMax = If(rr > gg, If(rr > bb, rr, bb), If(gg > bb, gg, bb))
                Dim vMin = If(rr < gg, If(rr < bb, rr, bb), If(gg < bb, gg, bb))
                Dim lVor = (vMax + vMin) / 2.0
                Dim chromaVor = vMax - vMin
                If lVor < 0.25 AndAlso chromaVor > chromaFloor Then
                    Dim nenner = 1.0 - Math.Abs(2.0 * lVor - 1.0)
                    If nenner > 0.00001 Then
                        satVorTon = chromaVor / nenner
                        Dim torC = Math.Min(1.0, (chromaVor - chromaFloor) / chromaWidth)
                        torC = torC * torC * (3.0 - 2.0 * torC)
                        Dim tFade = 1.0
                        If lVor > 0.1 Then
                            tFade = 1.0 - (lVor - 0.1) / 0.15
                            tFade = tFade * tFade * (3.0 - 2.0 * tFade)
                        End If
                        satVorTon *= torC * tFade
                    End If
                End If
                Return satVorTon
            End Function

            ''' <summary>Die Tonstufe selbst (nur mit ScalarR), mit der Saettigung vor ihr aus
            ''' SaturationBeforeTone; liefert diese mal dem Tor des Farbtons.</summary>
            Private Function ApplyToneGated(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single, x As Integer, y As Integer,
                                            satVorTon As Double, ByRef midGainAt As Single) As Double
                ' --- 3. Verschmolzene Skalarkette (Ton + Tonwerte + RGB-/Kanalkurven) ---
                Dim rVor = rr, gVor = gg, bVor = bb
                ' ToneBefore steht sonst nur mit Tonzonen oder Kurven; allein nur mit der Belichtung an
                ' fertigen Bildern in der Fassung 1, und dann farbtonerhaltend.
                If toneZones IsNot Nothing OrElse localZones IsNot Nothing OrElse curvesMelissa OrElse toneBeforeByExtremes Then
                    If toneBeforeByExtremes Then
                        ApplyRawStageToneCore(rr, gg, bb, toneBefore, toLinear, toGamma)
                    ElseIf toneBefore IsNot Nothing Then
                        rr = SampleTable(toneBefore, rr)
                        gg = SampleTable(toneBefore, gg)
                        bb = SampleTable(toneBefore, bb)
                    End If
                    Dim lightnessBefore = 0.299F * rr + 0.587F * gg + 0.114F * bb
                    If localZones IsNot Nothing Then
                        Dim gray = LocalToneGray(rr, gg, bb, toLinear, toGamma)
                        Dim baseValue As Single, smoothValue As Single
                        localBase.Sample(x, y, gray, baseValue, smoothValue)
                        Dim smoothAt = Clamp(smoothValue, 0.0F, 1.0F)
                        Dim detailShift = If(localDetail IsNot Nothing,
                                             SampleTable(localDetail, smoothAt) * (gray - smoothValue),
                                             0.0F)
                        Dim colorExcess = If(localColor IsNot Nothing, SampleTable(localColor, smoothAt), 0.0F)
                        If localHighlight IsNot Nothing Then
                            colorExcess += HighlightLiftChromaExcess(gray, SampleTable(localHighlight, Clamp(baseValue, 0.0F, 1.0F)), detailShift,
                                                                     highlightChromaVersion,
                                                                     If(highlightChromaVersion >= 1, HighlightChromaWarmth(rr, gg, bb), 0.0F))
                        End If
                        ' Mitteltoene: Verstaerkung und Zusatzhub der Lichter; ohne sie 1 und 0. Die
                        ' Verstaerkung nur einmal je Bildpunkt (midGainAt), der Zusatzhub haengt an
                        ' der Basis und wird jedes Mal gerechnet.
                        Dim midGain = 1.0F
                        Dim midShift = 0.0F
                        If midStops <> 0.0 Then
                            If Single.IsNaN(midGainAt) Then midGainAt = MidtonesGainAt(x, y)
                            midGain = midGainAt
                            midShift = MidtonesHighlightShift(baseValue, midGain)
                        End If
                        ApplyLocalToneZones(rr, gg, bb, toneZones, localZones, baseValue, gray, detailShift, colorExcess, smoothValue,
                                            shadowGain, shadowGainWeight, shadowGainParameters, midShift)
                        If shadowGain IsNot Nothing AndAlso shadowGainParameters.Surround > 0.0 Then
                            Dim sr As Single, sg As Single, sb As Single
                            If localBase.SampleColor(x, y, sr, sg, sb) Then
                                AddSurroundGainChroma(rr, gg, bb, baseValue, sr, sg, sb, toneZones, shadowGain, shadowGainWeight, shadowGainParameters)
                            End If
                        End If
                        If midGain <> 1.0F Then
                            ' Eine Verstaerkung auf alle drei Kanaele im Linearlicht: Farbton und
                            ' Verhaeltnis der Kanaele bleiben.
                            rr = SampleTable(toGamma, Clamp(SampleTable(toLinear, Clamp(rr, 0.0F, 1.0F)) * midGain, 0.0F, 1.0F))
                            gg = SampleTable(toGamma, Clamp(SampleTable(toLinear, Clamp(gg, 0.0F, 1.0F)) * midGain, 0.0F, 1.0F))
                            bb = SampleTable(toGamma, Clamp(SampleTable(toLinear, Clamp(bb, 0.0F, 1.0F)) * midGain, 0.0F, 1.0F))
                        End If
                    ElseIf toneZones IsNot Nothing Then
                        ApplyToneZones(rr, gg, bb, toneZones)
                    End If
                    If toneChroma IsNot Nothing Then ApplyToneChroma(rr, gg, bb, toneChroma, lightnessBefore)
                End If
                If DefersCurves Then
                    ' Die Kurven kommen erst hinter dem Farbmischer (ApplyCurves).
                ElseIf curvesMelissa Then
                    ApplyCurvesInMelissa(rr, gg, bb, sr, sg, sb, master, toLinear, toGamma)
                Else
                    rr = SampleTable(sr, rr)
                    gg = SampleTable(sg, gg)
                    bb = SampleTable(sb, bb)
                End If
                If satVorTon > 0.0 Then satVorTon *= RestoreHueGate(rVor, gVor, bVor, rr, gg, bb)
                Return satVorTon
            End Function

            ''' <summary>Der Restore der Tonstufe in Fassung 1 (PointOpChain.ToneRestoreFromSurround):
            ''' (rr, gg, bb) ist der Bildpunkt nach der Tonstufe und behaelt Helligkeit und Buntheit;
            ''' dazu kommt je Kanal im Linearlicht, was der Restore der geglaetteten Umgebung an Farbe
            ''' gibt, bei gehaltener Leuchtdichte. Die Umgebung ist die Farbe vor der Tonwertkurve aus
            ''' der Basis (LocalToneBase.SampleRestoreColor), auf dem Gitter einer LUT der Bildpunkt
            ''' selbst (<paramref name="pr"/>, <paramref name="pg"/>, <paramref name="pb"/>, nach den
            ''' Stufen 0 bis 2); sie geht durch dieselbe Tonstufe, mit dem Chroma-Tor der Fassung 1.
            ''' Ein Rauschpunkt bringt so keine eigene Farbe mehr mit, und seine Helligkeit bleibt die
            ''' der Tonstufe. <paramref name="midGainAt"/> wie an ApplyTone (derselbe Bildpunkt).</summary>
            Public Sub AddSurroundRestore(ByRef rr As Single, ByRef gg As Single, ByRef bb As Single,
                                          pr As Single, pg As Single, pb As Single, x As Integer, y As Integer,
                                          ByRef midGainAt As Single)
                If sr Is Nothing Then Return
                Dim qr = pr, qg = pg, qb = pb
                If localBase IsNot Nothing Then localBase.SampleRestoreColor(x, y, qr, qg, qb)
                Dim floor = ToneRestoreChromaFloorV1()
                ' Vorpruefung: die Tonstufe der Umgebung gibt nur einen Beitrag, wenn ihre Saettigung
                ' vor der Tonstufe greift (Helligkeit unter 0,25, Chroma ueber dem Tor). Sonst liefert
                ' ApplyTone 0, und der Beitrag ist null; die Tonstufe ein zweites Mal je Bildpunkt zu
                ' rechnen, war dann reine Arbeit ohne Wirkung (die meisten Bildpunkte eines Fotos).
                ' Bitgleich: dieselbe Saettigung geht unveraendert in die Tonstufe.
                Dim satBefore = SaturationBeforeTone(qr, qg, qb, floor, 2.0 * floor)
                If satBefore <= 0.0 Then Return
                Dim satS = ApplyToneGated(qr, qg, qb, x, y, satBefore, midGainAt)
                If satS <= 0.0 Then Return
                Dim hS As Double, sAfter As Double, lS As Double
                RgbToHslF(qr, qg, qb, hS, sAfter, lS)
                If satS <= sAfter Then Return
                RestoreHeldLuminance(hS, sAfter, lS, satS)
                Dim wr As Double, wg As Double, wb As Double
                HslToRgbF(hS, sAfter, lS, wr, wg, wb)
                Dim dr = RestoreToLinear(wr) - RestoreToLinear(qr)
                Dim dg = RestoreToLinear(wg) - RestoreToLinear(qg)
                Dim db = RestoreToLinear(wb) - RestoreToLinear(qb)
                rr = CSng(RestoreToGamma(RestoreToLinear(rr) + dr))
                gg = CSng(RestoreToGamma(RestoreToLinear(gg) + dg))
                bb = CSng(RestoreToGamma(RestoreToLinear(bb) + db))
            End Sub
        End Class

        ''' <summary>Das Chroma-Tor des Restores in Fassung 0: offen ab 0,02 Kanalabstand vor der
        ''' Tonstufe, voll nach weiteren 0,04.</summary>
        Private Const RestoreChromaFloor As Double = 0.02
        Private Const RestoreChromaWidth As Double = 0.04

        ''' <summary>Die Werte der Fassung 1 des Restores der Tonstufe (ImageAdjustments.
        ''' ToneRestoreVersion), unveraenderlich. Gemessen mit Diagnostics/Tonumkehr
        ''' (restore-fassung2-2026-12-05.txt, Variante 7c) an 29 dunklen Eichbildern gegen die
        ''' Referenz: mit 0,02 blieb die Buntheit wenig bunter dunkler Flaechen bei 0,83 bis 0,91 der
        ''' Referenz, weil die geglaettete Farbe einer fast grauen Flaeche das Tor nicht oeffnet; mit
        ''' 0,014 bei 0,94 bis 0,98, so bunt wie mit Fassung 0. Die Glaettung der Umgebung ist die des
        ''' Strukturglieds (LocalToneDetailSigma, 0,34 % der langen Kante). NIE AENDERN: gespeicherte
        ''' Bearbeitungen rechnen damit; eine Neueichung ist eine neue Fassung.</summary>
        Friend NotInheritable Class ToneRestoreVersion1
            ''' Untere Schwelle des Chroma-Tors an der Farbe der Umgebung (Kanalabstand vor der
            ''' Tonstufe); voll ab dem Dreifachen.
            Public Const ChromaFloor As Double = 0.014

            Private Sub New()
            End Sub
        End Class

        ''' MESSSCHALTER: eigene untere Schwelle des Chroma-Tors der Fassung 1 des Restores statt
        ''' ToneRestoreVersion1.ChromaFloor, nur fuer die Messprogramme; 0 heisst die Fassung, ab Werk 0.
        Friend Shared ToneRestoreChromaFloorOverride As Double = 0.0

        Private Shared Function ToneRestoreChromaFloorV1() As Double
            Return If(ToneRestoreChromaFloorOverride > 0.0, ToneRestoreChromaFloorOverride, ToneRestoreVersion1.ChromaFloor)
        End Function

        ''' <summary>Ein Gammawert der sRGB-Kurve ins Linearlicht, genau gerechnet (nicht ueber die
        ''' Tabelle); fuer den Restore der Fassung 1.</summary>
        Private Shared Function RestoreToLinear(v As Double) As Double
            v = Math.Max(0.0, Math.Min(1.0, v))
            Return If(v <= 0.04045, v / 12.92, Math.Pow((v + 0.055) / 1.055, 2.4))
        End Function

        ''' <summary>Zurueck in den Gammawert, ebenso genau.</summary>
        Private Shared Function RestoreToGamma(v As Double) As Double
            v = Math.Max(0.0, Math.Min(1.0, v))
            Return If(v <= 0.0031308, v * 12.92, 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055)
        End Function

        ''' <summary>Hebt die HSL-Saettigung einer Farbe auf <paramref name="target"/> und skaliert
        ''' danach im Linearlicht auf die Leuchtdichte (Rec. 709) der Farbe davor zurueck; Farbton und
        ''' Verhaeltnis der Kanaele bleiben. Fuer den Restore der Fassung 1.</summary>
        Private Shared Sub RestoreHeldLuminance(ByRef h As Double, ByRef sat As Double, ByRef lum As Double, target As Double)
            Dim r0 As Double, g0 As Double, b0 As Double
            HslToRgbF(h, sat, lum, r0, g0, b0)
            Dim y0 = 0.2126 * RestoreToLinear(r0) + 0.7152 * RestoreToLinear(g0) + 0.0722 * RestoreToLinear(b0)
            Dim r1 As Double, g1 As Double, b1 As Double
            HslToRgbF(h, target, lum, r1, g1, b1)
            Dim lr = RestoreToLinear(r1), lg = RestoreToLinear(g1), lb = RestoreToLinear(b1)
            Dim y1 = 0.2126 * lr + 0.7152 * lg + 0.0722 * lb
            If y1 > 0.0000001 Then
                Dim k = y0 / y1
                r1 = RestoreToGamma(lr * k) : g1 = RestoreToGamma(lg * k) : b1 = RestoreToGamma(lb * k)
            End If
            RgbToHslF(r1, g1, b1, h, sat, lum)
        End Sub

        ''' <summary>WIE STARK DIE FUEHRUNGSFARBE DES FARBMISCHERS GEGLAETTET IST (Gauss, Sigma in
        ''' Bildpunkten). Band und Tore des Mischers kommen aus dieser Farbe, die Wirkung trifft den
        ''' Bildpunkt selbst. Ohne sie entschied das Rauschen jedes Bildpunkts, welches Band und
        ''' wie viel davon greift: zwischen zwei weit auseinanderliegenden Baendern oder im steilen
        ''' Teil eines Tors wechselten Nachbarn die Behandlung, und eine Flaeche wurde fleckig
        ''' (TEL_0674 mit einem Kanalkurven-Preset, Schriftzug im Hintergrund).</summary>
        Friend Shared MixerGuideSigma As Single = 1.5F

        ''' <summary>Das geglaettete Bild, aus dem der Farbmischer seine Fuehrungsfarbe nimmt, im
        ''' Format der Quelle; Nothing ohne Farbmischer oder ohne Glaettung. Raster-Skia fuer
        ''' Prozessor und Karte gleichermassen, damit beide dieselbe Fuehrung sehen.</summary>
        Friend Shared Function BuildMixerGuide(source As SKBitmap, chain As PointOpChain) As SKBitmap
            If source Is Nothing Then Return Nothing
            Using image = SKImage.FromBitmap(source)
                Return BuildMixerGuide(image, chain)
            End Using
        End Function

        ''' <summary>Dasselbe aus einem Bild, fuer die Wege ueber den Shader.</summary>
        Friend Shared Function BuildMixerGuide(source As SKImage, chain As PointOpChain) As SKBitmap
            If source Is Nothing OrElse chain Is Nothing OrElse chain.Hsl Is Nothing OrElse MixerGuideSigma <= 0.0F Then Return Nothing
            ' Ein Raster-Canvas zeichnet nur vormultipliziert oder deckend; eine Quelle mit geradem
            ' Alpha (PSD, ICO) behaelt die Fuehrung am Bildpunkt selbst.
            If source.AlphaType = SKAlphaType.Unpremul Then Return Nothing
            If source.ColorType <> SKColorType.Bgra8888 AndAlso source.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            Dim info = New SKImageInfo(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim guide = New SKBitmap(info)
            Using pixmap = source.PeekPixels()
                BlurInto(guide, pixmap, MixerGuideSigma, clampEdges:=True, asMask:=False,
                         Sub(canvas, paint) canvas.DrawImage(source, 0, 0, paint))
            End Using
            Return guide
        End Function

        ' ── Der eine Durchlauf ───────────────────────────────────────────────────

        Private Shared Function RunPointOpChain(source As SKBitmap, chain As PointOpChain) As SKBitmap
            Return RunPointOpChainCore(source, chain, Nothing)
        End Function

        ''' <summary>Der Durchlauf selbst. Mit <paramref name="deepSource"/> (dem tiefen Bild zu
        ''' <paramref name="source"/>, ImageProcessorDeep.vb) kommen die Farbwerte jedes Bildpunkts
        ''' aus dem tiefen Bild statt aus den Bytes, und das Ergebnis traegt sein tiefes Bild als
        ''' Begleiter: dieselben Gleitkommawerte, einmal mit Dither auf 8 Bit und einmal auf 16 Bit
        ''' gerundet. Alles, was am Bild GEMESSEN wird (oertliche Basis, Fuehrung des Farbmischers,
        ''' Deckung), liest weiter das 8-Bit-Bild, wie in der Vorschau.</summary>
        Private Shared Function RunPointOpChainCore(source As SKBitmap, chain As PointOpChain,
                                                    deepSource As SKBitmap) As SKBitmap
            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing, guideBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0, dstLen = 0
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return source

            ' Quellen sind IMMER 8 Bit (Bgra8888/Rgba8888; TryBorrowRgbaLikeBuffer lehnt anderes ab
            ' und die Kette laesst die Quelle dann unveraendert). Ein 16-Bit-Arbeitsbild wurde
            ' gebaut, gemessen und wieder ausgebaut (siehe Rendering-Notizen Abschnitt 8) - der
            ' Gewinn lag nicht in der Bittiefe der Quelle, sondern darin, dass diese Kette
            ' ZWISCHENDURCH nicht mehr quantisiert.
            ' Premul oder nicht? Das entscheidet, ob RGB vor dem Rechnen durch Alpha geteilt werden
            ' muss. Vorher wurde IMMER geteilt und am Ende wieder multipliziert - bei einer
            ' Unpremul-Quelle (PSD mit Transparenz, ICO) ergab das gemessen (128,98,24) statt der
            ' korrekten (238,88,13), weil die Division die Werte ueber 1 hebt und die Klemmung sie
            ' dort abschneidet. Zusaetzlich landeten vormultiplizierte Werte in einem Bitmap, das
            ' weiterhin als Unpremul deklariert war.
            Dim srcPremul = source.AlphaType = SKAlphaType.Premul
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim width = source.Width
            ' Dicht gepackt (width*4 je Zeile), also ohne Zeilenauffuellung - und die Kette schreibt
            ' jeden Bildpunkt. Ein geliehenes, ungenulltes Feld ist hier deshalb ohne Folgen.
            dstLen = width * source.Height * 4
            dstBuf = PlanePool(Of Byte).Rent(dstLen)
            Dim dstStride = width * 4

            ' Das tiefe Bild laeuft zeilenweise mit: gelesen aus dem Begleiter der Quelle,
            ' geschrieben in den des Ergebnisses. Passt der Begleiter nicht, rechnet der Durchlauf
            ' wie ohne ihn, und das Ergebnis hat dann keinen.
            Dim deepResult As SKBitmap = Nothing
            Dim deepSourcePixels = IntPtr.Zero, deepResultPixels = IntPtr.Zero
            If deepSource IsNot Nothing AndAlso deepSource.ColorType = DeepColorType AndAlso
               deepSource.Width = width AndAlso deepSource.Height = source.Height Then
                deepSourcePixels = deepSource.GetPixels()
                If deepSourcePixels <> IntPtr.Zero Then deepResult = NewDeepBitmap(width, source.Height, source.AlphaType)
                If deepResult IsNot Nothing Then deepResultPixels = deepResult.GetPixels()
            End If
            Dim deepRowLength = width * 4

            Dim m = chain.ColorMatrix
            Dim wbm = chain.WhiteBalanceMatrix
            Dim toLinear = _srgbToLinearTable
            Dim toGamma = _linearToSrgbTable
            Dim sr = chain.ScalarR
            Dim sg = chain.ScalarG
            Dim sb = chain.ScalarB
            Dim toneBefore = chain.ToneBefore
            Dim toneZones = chain.ToneZones
            Dim rawStageTone = chain.RawStageTone
            Dim negR = chain.NegR
            Dim negG = chain.NegG
            Dim negB = chain.NegB
            Dim negMono = chain.NegMonochrome
            Dim lumCurve = chain.LuminanceCurve
            Dim vibrance = chain.Vibrance
            Dim vibranceExponential = chain.VibranceExponential
            Dim vibranceByHue = chain.VibranceByHue
            Dim curvesMelissa = chain.CurvesInMelissa
            Dim hslAdj = chain.Hsl
            ' Die Fassung des Farbmischers einmal je Lauf, nicht je Bildpunkt (ImageAdjustments.MixerVersion).
            Dim mixerGateVersion1 = hslAdj IsNot Nothing AndAlso hslAdj.UsesMixerVersion1()
            Dim schattenToenung = chain.ShadowTint
            Dim shadowTintDark = chain.ShadowTintDark
            Dim splitAdj = chain.SplitToning
            Dim pm = chain.PresetMatrix
            Dim pmStrength = chain.PresetStrength
            Dim toneAfterPreset = chain.ToneAfterPreset
            Dim cube = chain.CubeTable
            Dim cubeSize = chain.CubeSize
            Dim cubeStrength = chain.CubeStrength
            Dim mixer = chain.Mixer
            Dim mapShadow = chain.MapShadow
            Dim mapHigh = chain.MapHighlight
            Dim mapAmount = chain.MapAmount
            Dim posterize = chain.PosterizeLevels
            Dim threshold = chain.ThresholdLevel
            Dim influence = chain.Influence
            ' Einmal ausserhalb der Pixelschleife entschieden (schleifeninvariant).
            Dim pointColors = chain.PointColors
            Dim hslBlockAktiv = lumCurve IsNot Nothing OrElse hslAdj IsNot Nothing OrElse
                                splitAdj IsNot Nothing OrElse vibrance <> 0.0F OrElse pointColors IsNot Nothing
            ' Die Basisschicht fuer Lichter und Tiefen entsteht aus DIESEM Bild, vor dem Durchlauf.
            Dim localZones = chain.LocalToneZones
            Dim localDetail = chain.LocalDetailGain
            Dim localColor = chain.LocalColorGain
            Dim localBase As LocalToneBase = Nothing
            ' Auch der Restore der Tonstufe in Fassung 1 liest die Basis (ihre Farbe der Umgebung).
            Dim restoreFromSurround = chain.ToneRestoreFromSurround
            Dim needsBase = localZones IsNot Nothing OrElse restoreFromSurround
            If needsBase AndAlso _pointwiseChain Then
                localBase = New LocalToneBase With {.FollowsPixel = True}
            ElseIf needsBase Then
                ' Eigener Messpunkt: die Basis ist eine Nachbarschaftsrechnung und steckt sonst
                ' unsichtbar in "Punktkette" - ob deren Zeit in der Punktrechnung oder hier liegt,
                ' entscheidet, was zuerst schneller werden muss.
                localBase = PerformanceTraceService.Measure("Pixel: Punktkette, oertliche Basis",
                    Function() BuildLocalToneBase(srcBuf, stride, width, source.Height, ri, gi, bi, ai, srcPremul, chain,
                                                  _localToneReferenceEdge))
            End If
            Dim stages = New PreMixerStages(chain, localBase, toLinear, toGamma)
            ' Die Fuehrung des Farbmischers in derselben Anordnung wie die Quelle (Zeilenbreite,
            ' Kanalfolge), damit derselbe Versatz beide liest.
            If hslAdj IsNot Nothing AndAlso Not _pointwiseChain Then
                Using guide = PerformanceTraceService.Measure("Pixel: Punktkette, Fuehrung des Farbmischers",
                                                              Function() BuildMixerGuide(source, chain))
                    If guide IsNot Nothing Then
                        Dim gLen = 0, gStride, gri, ggi, gbi, gai As Integer
                        If TryRentRgbaLikeBuffer(guide, guideBuf, gLen, gStride, gri, ggi, gbi, gai) AndAlso
                           (gStride <> stride OrElse gri <> ri OrElse ggi <> gi OrElse gbi <> bi OrElse gai <> ai) Then
                            PlanePool(Of Byte).Return(guideBuf)
                            guideBuf = Nothing
                        End If
                    End If
                End Using
            End If

            ForEachRow(width, source.Height,
                Sub(y)
                    Dim rowOffset = y * stride
                    Dim dstRow = y * dstStride
                    Dim ditherRow = (y And 7) << 3
                    ' Die Zeile des tiefen Bilds: jeder Bildpunkt liest seine vier Werte und
                    ' schreibt sein Ergebnis an dieselbe Stelle.
                    Dim deepRow As Short() = Nothing
                    If deepResult IsNot Nothing Then
                        deepRow = ArrayPool(Of Short).Shared.Rent(deepRowLength)
                        ReadDeepRow(deepSource, deepSourcePixels, y, deepRow)
                    End If
                    For x = 0 To width - 1
                        Dim o = rowOffset + x * 4
                        Dim d = dstRow + x * 4
                        Dim a = srcBuf(o + ai)

                        ' Vollstaendig transparent: RGB bleibt 0. Ohne diesen Zweig erfinden die
                        ' Farbstufen dort Farbe, und A=0 mit RGB>0 ist ein ungueltiger
                        ' Premul-Zustand, der beim Ueberblenden als Farbsaum durchschlaegt.
                        If a = 0 Then
                            dstBuf(d) = 0 : dstBuf(d + 1) = 0 : dstBuf(d + 2) = 0 : dstBuf(d + 3) = 0
                            If deepRow IsNot Nothing Then
                                Dim q = x * 4
                                deepRow(q) = 0S : deepRow(q + 1) = 0S : deepRow(q + 2) = 0S : deepRow(q + 3) = 0S
                            End If
                            Continue For
                        End If

                        Dim rr As Single, gg As Single, bb As Single
                        ' Gewicht des Farbfelds, dessen Bereich die Vorschau zeigt; -1 ohne Anzeige.
                        Dim pointColorShown = -1.0
                        ' Gewicht des Reglers, dessen Wirkung die Ansicht unter ALT zeigt.
                        Dim influenceShown = 0.0F
                        If deepRow IsNot Nothing Then
                            ' Aus dem tiefen Bild, mit dessen eigener Deckung zurueckgerechnet.
                            Dim q = x * 4
                            Dim deepAlpha = deepRow(q + 3) And &HFFFF
                            If deepAlpha = 65535 OrElse deepAlpha = 0 OrElse Not srcPremul Then
                                rr = (deepRow(q) And &HFFFF) / 65535.0F
                                gg = (deepRow(q + 1) And &HFFFF) / 65535.0F
                                bb = (deepRow(q + 2) And &HFFFF) / 65535.0F
                            Else
                                Dim inv = 1.0F / deepAlpha
                                rr = Math.Min(1.0F, (deepRow(q) And &HFFFF) * inv)
                                gg = Math.Min(1.0F, (deepRow(q + 1) And &HFFFF) * inv)
                                bb = Math.Min(1.0F, (deepRow(q + 2) And &HFFFF) * inv)
                            End If
                        ElseIf a = 255 OrElse Not srcPremul Then
                            ' Deckend, oder die Werte liegen ohnehin schon unvormultipliziert vor.
                            rr = srcBuf(o + ri) / 255.0F
                            gg = srcBuf(o + gi) / 255.0F
                            bb = srcBuf(o + bi) / 255.0F
                        Else
                            Dim inv = 1.0F / a
                            rr = srcBuf(o + ri) * inv
                            gg = srcBuf(o + gi) * inv
                            bb = srcBuf(o + bi) * inv
                            If rr > 1.0F Then rr = 1.0F
                            If gg > 1.0F Then gg = 1.0F
                            If bb > 1.0F Then bb = 1.0F
                        End If

                        ' --- 0. bis 3.: Vorgriff, Filmnegativ, Weissabgleich, Farbmatrix, Tonstufe ---
                        Dim satVorTon As Double
                        ' Die Verstaerkung der Mitteltoene an diesem Bildpunkt: haengt nur an der
                        ' Lage, der erste Lauf der Tonstufe rechnet sie, Restore und Fuehrung lesen sie.
                        Dim midGainAt = Single.NaN
                        If restoreFromSurround Then
                            ' Restore in Fassung 1: die Farbe kommt aus der Umgebung, der Bildpunkt
                            ' selbst bekommt danach keinen Restore mehr (satVorTon 0).
                            stages.ApplyBeforeTone(rr, gg, bb)
                            Dim pr = rr, pg = gg, pb = bb
                            stages.ApplyTone(rr, gg, bb, x, y, RestoreChromaFloor, RestoreChromaWidth, midGainAt)
                            stages.AddSurroundRestore(rr, gg, bb, pr, pg, pb, x, y, midGainAt)
                            satVorTon = 0.0
                        Else
                            satVorTon = stages.Apply(rr, gg, bb, x, y, midGainAt)
                        End If

                        ' Die Fuehrungsfarbe des Farbmischers: dieselbe Stelle des geglaetteten
                        ' Bilds durch dieselben Stufen (siehe MixerGuideSigma).
                        Dim guideH As Double, guideSat As Double, guideLum As Double
                        Dim guideRgbR As Double, guideRgbG As Double, guideRgbB As Double
                        Dim hasGuide = False
                        If guideBuf IsNot Nothing Then
                            Dim ga = guideBuf(o + ai)
                            If ga > 0 Then
                                Dim guideR As Single, guideG As Single, guideB As Single
                                If ga = 255 OrElse Not srcPremul Then
                                    guideR = guideBuf(o + ri) / 255.0F
                                    guideG = guideBuf(o + gi) / 255.0F
                                    guideB = guideBuf(o + bi) / 255.0F
                                Else
                                    Dim inv = 1.0F / ga
                                    guideR = Math.Min(1.0F, guideBuf(o + ri) * inv)
                                    guideG = Math.Min(1.0F, guideBuf(o + gi) * inv)
                                    guideB = Math.Min(1.0F, guideBuf(o + bi) * inv)
                                End If
                                stages.Apply(guideR, guideG, guideB, x, y, midGainAt)
                                guideRgbR = guideR : guideRgbG = guideG : guideRgbB = guideB
                                RgbToHslF(guideR, guideG, guideB, guideH, guideSat, guideLum)
                                If lumCurve IsNot Nothing Then
                                    guideLum = SampleTable(lumCurve, Clamp(CSng(guideLum), 0.0F, 1.0F))
                                End If
                                hasGuide = True
                            End If
                        End If

                        ' --- 4./5./6. Luminanzkurve, HSL-Baender, Split-Toning ---
                        ' Alle drei brauchen HSL. Der Roundtrip wird deshalb EINMAL gemacht statt
                        ' dreimal - in der alten Pipeline lief er pro Stufe erneut, jedes Mal ueber
                        ' Bytes und mit eigener Rundung.
                        If hslBlockAktiv Then
                            Dim h As Double, sat As Double, lum As Double
                            RgbToHslF(rr, gg, bb, h, sat, lum)

                            ' Saettigungs-Restore der Tonstufe (siehe Kommentar an Stufe 3).
                            If sat < satVorTon Then sat = satVorTon

                            If lumCurve IsNot Nothing Then
                                lum = SampleTable(lumCurve, Clamp(CSng(lum), 0.0F, 1.0F))
                            End If

                            ' --- Dynamik: chroma-gewichtete Saettigung ---
                            ' Faktor (1 + v*(1-sat)) haengt an der vorhandenen Saettigung: schwach
                            ' saturierte Pixel werden am staerksten angehoben, ein bereits kraeftiges
                            ' (sat=1) bleibt unangetastet, ein neutrales Grau (sat=0) bleibt neutral.
                            ' Damit kann Dynamik keine Farbe erfinden, die die Saettigung entfernt hat.
                            ' Positiv zusaetzlich je Farbton (VibranceByHue): Hauttoene bekommen wie bei
                            ' der Referenz deutlich weniger als Gruen, Cyan und Blau. Und sie haelt die
                            ' LEUCHTDICHTE: mehr HSL-Saettigung bei gleichem HSL-L macht eine Farbe
                            ' sichtbar heller (gemessen +3,3 L in den Mitten bei +100), die Referenz
                            ' dagegen dunkelt leicht ab (-2,4). Mit gehaltener Leuchtdichte sank der
                            ' Abstand zur Referenz bei +100 von 7,45 auf 6,15 (siehe VibranceLumaKeepGain).
                            If vibranceExponential Then
                                sat = sat * Math.Exp(vibrance * (1.0 - sat))
                            ElseIf vibranceByHue IsNot Nothing Then
                                Dim v = SampleVibranceByHue(vibranceByHue, h)
                                Dim satNew = Math.Max(0.0, Math.Min(1.0, sat * (1.0 + v * (1.0 - sat))))
                                If satNew <> sat Then
                                    Dim ar As Double, ag As Double, ab As Double
                                    Dim br As Double, bg As Double, bbv As Double
                                    HslToRgbF(h, sat, lum, ar, ag, ab)
                                    HslToRgbF(h, satNew, lum, br, bg, bbv)
                                    Dim lr = SampleTable(toLinear, CSng(br))
                                    Dim lg = SampleTable(toLinear, CSng(bg))
                                    Dim lb = SampleTable(toLinear, CSng(bbv))
                                    Dim y0 = 0.2126 * SampleTable(toLinear, CSng(ar)) +
                                             0.7152 * SampleTable(toLinear, CSng(ag)) +
                                             0.0722 * SampleTable(toLinear, CSng(ab))
                                    Dim y1 = 0.2126 * lr + 0.7152 * lg + 0.0722 * lb
                                    If y1 > 0.000001 Then
                                        Dim k = y0 / y1
                                        br = SampleTable(toGamma, Clamp(CSng(lr * k), 0.0F, 1.0F))
                                        bg = SampleTable(toGamma, Clamp(CSng(lg * k), 0.0F, 1.0F))
                                        bbv = SampleTable(toGamma, Clamp(CSng(lb * k), 0.0F, 1.0F))
                                    End If
                                    RgbToHslF(br, bg, bbv, h, sat, lum)
                                End If
                            ElseIf vibrance <> 0.0F Then
                                sat = Math.Max(0.0, Math.Min(1.0, sat * (1.0 + vibrance * (1.0 - sat))))
                            End If

                            If hslAdj IsNot Nothing AndAlso MixerInProPhoto Then
                                ' Messversuch: Hin nach sRGB, dort im ProPhoto-HSV mischen, zurueck nach
                                ' HSL fuer die Stufen danach. Ohne Fuehrung fuehrt der Bildpunkt selbst.
                                Dim mr As Double, mg As Double, mb As Double
                                HslToRgbF(h, sat, lum, mr, mg, mb)
                                If hasGuide Then
                                    ApplyMixerInProPhoto(mr, mg, mb, guideRgbR, guideRgbG, guideRgbB, hslAdj)
                                Else
                                    ApplyMixerInProPhoto(mr, mg, mb, mr, mg, mb, hslAdj)
                                End If
                                RgbToHslF(mr, mg, mb, h, sat, lum)
                                If MixerProPhotoLumFromHsl AndAlso chain.HslReference IsNot Nothing Then
                                    ' Die Luminanz wie im sRGB-Zweig unten: Band aus der Fuehrung nach der
                                    ' Bandlage der Referenz, Tor an Buntheit und Saettigung wie dort.
                                    Dim lBandHue = If(hasGuide, guideH, h)
                                    Dim lGateSat = If(hasGuide, guideSat, sat)
                                    Dim lGateLum = If(hasGuide, guideLum, lum)
                                    Dim lHue As Single = 0, lSat As Single = 0, lLum As Single = 0
                                    GetHslBandAdjustments(ReferenceBandHue(lBandHue), chain.HslReference, lHue, lSat, lLum)
                                    Dim lChroma = lGateSat * (1.0 - Math.Abs(2.0 * lGateLum - 1.0))
                                    Dim lWeight = Math.Min(1.0, If(lGateLum > 0.5, lChroma, lGateSat) / 0.1)
                                    lWeight = lWeight * lWeight * (3.0 - 2.0 * lWeight)
                                    If lGateLum <= 0.5 Then
                                        Dim lDark = Math.Min(1.0, lChroma / 0.1)
                                        lWeight *= lDark * lDark * (3.0 - 2.0 * lDark)
                                    End If
                                    lum = ApplyHslBandGain(lum, lLum * lWeight / 100.0)
                                    If chain.HslDownReference IsNot Nothing Then
                                        ' Nur die Entsaettigung der Baender, die den alten Weg nehmen, Tor an
                                        ' der echten Buntheit wie im sRGB-Zweig.
                                        Dim dHue As Single = 0, dSat As Single = 0, dLum As Single = 0
                                        GetHslBandAdjustments(ReferenceBandHue(lBandHue), chain.HslDownReference, dHue, dSat, dLum)
                                        If dSat < 0 Then
                                            Dim lGateCs = Math.Min(1.0, lChroma / 0.2)
                                            lGateCs = lGateCs * lGateCs * (3.0 - 2.0 * lGateCs)
                                            sat = ApplyHslSaturationGain(sat, dSat * lGateCs / 100.0)
                                        End If
                                    End If
                                End If
                            ElseIf hslAdj IsNot Nothing Then
                                ' Band und Tore aus der FUEHRUNGSFARBE (MixerGuideSigma), angewandt auf
                                ' den Bildpunkt selbst: Nachbarn mit derselben Farbe bekommen dieselbe
                                ' Behandlung, auch wenn ihr Rauschen sie ueber eine Bandgrenze oder durch
                                ' den steilen Teil eines Tors traegt.
                                ' Das Band am ProPhoto-Farbton (ProPhotoBandHue), wie die Referenz.
                                Dim bandR As Double, bandG As Double, bandB As Double
                                If hasGuide Then
                                    bandR = guideRgbR : bandG = guideRgbG : bandB = guideRgbB
                                Else
                                    HslToRgbF(h, sat, lum, bandR, bandG, bandB)
                                End If
                                Dim gateSat = If(hasGuide, guideSat, sat)
                                Dim gateLum = If(hasGuide, guideLum, lum)
                                Dim hueShift As Single = 0, satShift As Single = 0, lumShift As Single = 0
                                GetHslBandAdjustments(If(MixerBandsInProPhoto,
                                                         ProPhotoBandHue(bandR, bandG, bandB),
                                                         ReferenceBandHue(If(hasGuide, guideH, h))),
                                                      hslAdj, hueShift, satShift, lumShift)
                                ' Bandwirkung mit der Chroma GEWICHTEN: ein neutrales Grau hat keinen
                                ' Farbton, bekam aber ueber h=0 die volle LUMINANZ des Rot-Bands ab (nur
                                ' satShift war durch sat*x=0 automatisch neutral) - der Regler
                                ' "Rot -> Luminanz" verschob damit alle Grauflaechen, und bei
                                ' fast-neutralen Pixeln entschied das Rauschen, welches Band greift
                                ' (fleckige Flaechen). Smoothstep, damit die Schwelle keine Kante zieht.
                                '
                                ' ZWEI Tore statt einem: fuer FARBTON/SAETTIGUNG zaehlt die ECHTE
                                ' CHROMA - HSL-S ist in Tiefen/Lichtern riesig, obwohl kaum Farbe da
                                ' ist (dunkles Teal 10/25/25: S 0,43, Chroma 0,06), der Mischer
                                ' entsaettigte dort voll. Dunkles Rauschen ist die Fehlerklasse dieses
                                ' Tors: S rauscht dort gross, C bleibt klein. Die LUMINANZ behaelt das
                                ' alte S-Tor: ein C-Tor hebelte gemessen die dunklen Luminanzbaender
                                ' (Aqua -43) mit aus und kippte die Tonlage (P50 0,091 -> 0,110). In
                                ' den Mitten ist C ~ S, dort aendert sich praktisch nichts.
                                '
                                ' In den LICHTERN aber doch das C-Tor: dort ist S = d / (2 - max - min),
                                ' der Nenner geht an Weiss gegen 0, und ein fast weisser Punkt hat
                                ' S = 1. Mit dem S-Tor faerbte die Luminanz eines Bands ihn kraeftig
                                ' ein: (255, 255, 254) mit Gelb-Luminanz -100 wurde (255, 255, 131),
                                ' helle Wolken und ausgefressene Lichter wurden bunt. Ab L = 0,5 gilt
                                ' deshalb C; dort ist C = S, der Uebergang ist stetig, die Tiefen
                                ' bleiben beim S-Tor.
                                Dim chromaC = gateSat * (1.0 - Math.Abs(2.0 * gateLum - 1.0))
                                Dim gateCs = Math.Min(1.0, chromaC / 0.2)
                                gateCs = gateCs * gateCs * (3.0 - 2.0 * gateCs)
                                ' In den Tiefen zusaetzlich ein schwaches C-Tor (voll ab C 0,04): ein
                                ' dunkles Teal (C 0,06) bleibt voll im Band, ein fast neutraler, nur
                                ' verrauschter Punkt nicht. Ohne das sprang am Rand eines roten
                                ' Scheinwerfers unter einem Kanalkurven-Preset jeder dunkle Punkt zwischen Aqua -43,
                                ' Blau -38, Lila +24 und Magenta +28 und zog eine zackige Kante.
                                Dim chromaW As Double
                                If mixerGateVersion1 Then
                                    ' Fassung 1 (ImageAdjustments.MixerVersion): linear in der Buntheit
                                    ' mal einem Faktor der Helligkeit, ohne Sprung an L 0,5.
                                    chromaW = MixerVersion1.LuminanceGate(gateSat, gateLum)
                                Else
                                    chromaW = Math.Min(1.0, If(gateLum > 0.5, chromaC, gateSat) / 0.1)
                                    chromaW = chromaW * chromaW * (3.0 - 2.0 * chromaW)
                                    If gateLum <= 0.5 Then
                                        Dim darkGate = Math.Min(1.0, chromaC / 0.1)
                                        chromaW *= darkGate * darkGate * (3.0 - 2.0 * darkGate)
                                    End If
                                End If
                                If influence IsNot Nothing Then
                                    influenceShown = influence.MixerWeight(CSng(hueShift * gateCs), CSng(satShift * gateCs), CSng(lumShift * chromaW))
                                End If
                                If MixerHueInProPhotoHsv AndAlso hueShift <> 0.0F Then
                                    ApplyHueInProPhotoHsv(h, sat, lum, hueShift * gateCs * MixerHueProPhotoStrength)
                                Else
                                    h = (h + hueShift * gateCs + 360.0) Mod 360.0
                                End If
                                ' Das Tor nur fuer Farbton und Anheben: Entsaettigen multipliziert und
                                ' kann aus Rauschen keine Farbe machen. Mit Tor nahm der Mischer schwach
                                ' bunten Punkten zu wenig (gegen den DNG-Konverter an 80 Bildern, C* 6
                                ' bis 15 bei Rot -60: 0,88 gegen 0,73, ohne Tor 0,71), und unter Cool
                                ' Glow blieb gedaempftes Buehnenrot und Haut zu bunt.
                                Dim satAmount = satShift * If(satShift < 0.0F AndAlso MixerBandsInProPhoto, 1.0, gateCs) / 100.0
                                If MixerSatInProPhotoHsv AndAlso satAmount <> 0.0 Then
                                    ApplySaturationInProPhotoHsv(h, sat, lum, satAmount)
                                Else
                                    sat = ApplyHslSaturationGain(sat, satAmount)
                                End If
                                lum = ApplyHslBandGain(lum, lumShift * chromaW / 100.0)
                            End If

                            Dim hr As Double, hg As Double, hb As Double
                            HslToRgbF(h, sat, lum, hr, hg, hb)

                            ' --- Punktfarbe, nach dem Farbmischer und vor der Farbgradierung ---
                            ' Im HSV von LINEAREM ProPhoto, wo sie gemessen ist: dekodieren, in
                            ' ProPhoto umrechnen, die Farbfelder anwenden, zurück. Was danach
                            ' ausserhalb von sRGB liegt, wird je Kanal geklemmt, wie beim
                            ' Referenzprogramm.
                            If pointColors IsNot Nothing Then
                                Dim pr = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, hr)))
                                Dim pg = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, hg)))
                                Dim pb = PointColorMath.SrgbDecode(Math.Max(0.0, Math.Min(1.0, hb)))
                                PointColorMath.Transform(PointColorMath.SrgbToProPhoto, pr, pg, pb)
                                pointColorShown = PointColorMath.Apply(pointColors, pr, pg, pb)
                                PointColorMath.Transform(PointColorMath.ProPhotoToSrgb, pr, pg, pb)
                                hr = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, pr)))
                                hg = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, pg)))
                                hb = PointColorMath.SrgbEncode(Math.Max(0.0, Math.Min(1.0, pb)))
                            End If
                            rr = CSng(hr) : gg = CSng(hg) : bb = CSng(hb)

                            ' Die Kurven hinter Farbmischer und Punktfarbe (CurvesAfterMixer).
                            If stages.DefersCurves Then stages.ApplyCurves(rr, gg, bb)

                            ' Bei S/W wartet die Tonung hinter der Matrix (ToneAfterPreset).
                            If splitAdj IsNot Nothing AndAlso Not toneAfterPreset Then
                                If influence IsNot Nothing Then influenceShown = influence.GradeWeight(GradeLuma(rr, gg, bb), influenceShown)
                                ApplyColorGrade(rr, gg, bb, chain)
                            End If
                        ElseIf sr IsNot Nothing AndAlso satVorTon > 0.0 Then
                            ' Saettigungs-Restore auch OHNE HSL-Stufen (reine Ton-Bearbeitung).
                            ' Der HSL-Roundtrip laeuft nur fuer Pixel, die das Chroma-Tor oben
                            ' ueberhaupt passiert haben - fuer alle anderen (die grosse Mehrheit)
                            ' bleibt der Pfad bitgleich UND kostenfrei.
                            Dim hN As Double, sN As Double, lN As Double
                            RgbToHslF(rr, gg, bb, hN, sN, lN)
                            If sN < satVorTon Then
                                Dim wr As Double, wg As Double, wb As Double
                                HslToRgbF(hN, satVorTon, lN, wr, wg, wb)
                                rr = CSng(wr) : gg = CSng(wg) : bb = CSng(wb)
                            End If
                        End If

                        ' --- Schattentoenung (Kalibrierung): Gruen/Magenta, am staerksten in den Tiefen ---
                        If schattenToenung <> 0.0F Then
                            Dim brightness = 0.299F * rr + 0.587F * gg + 0.114F * bb
                            Dim weight = ShadowTintStrength * ShadowTintWeight(brightness)
                            Dim strength = schattenToenung / 100.0F * weight
                            ' Positiv = Magenta, negativ = Gruen; der Farbversatz haelt die
                            ' Helligkeit (Rec.601), das Abdunkeln kommt getrennt dazu.
                            Dim dr = ShadowTintRed * strength
                            Dim db = ShadowTintBlue * strength
                            Dim dark = shadowTintDark * weight
                            rr = Clamp(rr + dr - dark, 0.0F, 1.0F)
                            bb = Clamp(bb + db - dark, 0.0F, 1.0F)
                            gg = Clamp(gg - (0.299F * dr + 0.114F * db) / 0.587F - dark, 0.0F, 1.0F)
                        End If

                        ' --- 6b. Weitere Korrekturen: auf das fertig korrigierte Farbbild, vor Preset
                        ' und LUT. Erst die Kanaele mischen, dann die Helligkeit auf den Verlauf
                        ' umsetzen.
                        If mixer IsNot Nothing Then
                            Dim mr = mixer(0) * rr + mixer(1) * gg + mixer(2) * bb + mixer(3)
                            Dim mg = mixer(4) * rr + mixer(5) * gg + mixer(6) * bb + mixer(7)
                            Dim mb = mixer(8) * rr + mixer(9) * gg + mixer(10) * bb + mixer(11)
                            rr = Clamp(mr, 0.0F, 1.0F) : gg = Clamp(mg, 0.0F, 1.0F) : bb = Clamp(mb, 0.0F, 1.0F)
                        End If

                        If mapShadow IsNot Nothing Then
                            Dim lumMap = Clamp(0.299F * rr + 0.587F * gg + 0.114F * bb, 0.0F, 1.0F)
                            Dim tr = mapShadow(0) + (mapHigh(0) - mapShadow(0)) * lumMap
                            Dim tg = mapShadow(1) + (mapHigh(1) - mapShadow(1)) * lumMap
                            Dim tb = mapShadow(2) + (mapHigh(2) - mapShadow(2)) * lumMap
                            rr += (tr - rr) * mapAmount : gg += (tg - gg) * mapAmount : bb += (tb - bb) * mapAmount
                        End If

                        ' --- 7. Preset-Farbmatrix, ueber das Original geblendet ---
                        If pm IsNot Nothing Then
                            Dim fr = pm(0) * rr + pm(1) * gg + pm(2) * bb + pm(4)
                            Dim fg = pm(5) * rr + pm(6) * gg + pm(7) * bb + pm(9)
                            Dim fb = pm(10) * rr + pm(11) * gg + pm(12) * bb + pm(14)
                            ' Skia klemmt die Matrixausgabe, BEVOR sie ueberblendet wird - ohne diese
                            ' Klemmung zoege ein ueberschiessendes Preset das Original mit hoch.
                            fr = Clamp(fr, 0.0F, 1.0F)
                            fg = Clamp(fg, 0.0F, 1.0F)
                            fb = Clamp(fb, 0.0F, 1.0F)
                            rr += (fr - rr) * pmStrength
                            gg += (fg - gg) * pmStrength
                            bb += (fb - bb) * pmStrength
                            ' Tonung eines S/W-Bildes: erst jetzt, auf das Grau.
                            If toneAfterPreset Then
                                If influence IsNot Nothing Then influenceShown = influence.GradeWeight(GradeLuma(rr, gg, bb), influenceShown)
                                ApplyColorGrade(rr, gg, bb, chain)
                            End If
                        End If

                        ' --- 8. Cube-LUT ---
                        If cube IsNot Nothing Then
                            Dim lr = rr, lg = gg, lb = bb
                            SampleCubeLutF(cube, cubeSize, lr, lg, lb)
                            If cubeStrength >= 0.999F Then
                                rr = lr : gg = lg : bb = lb
                            Else
                                rr += (lr - rr) * cubeStrength
                                gg += (lg - gg) * cubeStrength
                                bb += (lb - bb) * cubeStrength
                            End If
                        End If

                        ' --- 9. Tontrennung und Schwellenwert, ganz am Ende: sie verfremden das
                        ' Ergebnis und sollen auf allem anderen arbeiten. Die Stufen liegen genau auf
                        ' ganzen Bytewerten - das Dithering darunter laesst sie dann unberuehrt, und
                        ' die Flaechen bleiben wirklich flach.
                        If posterize >= 2 Then
                            Dim steps = posterize - 1
                            rr = CSng(Math.Round(Math.Round(Clamp(rr, 0.0F, 1.0F) * steps) / steps * 255.0) / 255.0)
                            gg = CSng(Math.Round(Math.Round(Clamp(gg, 0.0F, 1.0F) * steps) / steps * 255.0) / 255.0)
                            bb = CSng(Math.Round(Math.Round(Clamp(bb, 0.0F, 1.0F) * steps) / steps * 255.0) / 255.0)
                        End If
                        If threshold >= 1 Then
                            Dim lumT = (0.299F * rr + 0.587F * gg + 0.114F * bb) * 255.0F
                            Dim t = If(lumT >= threshold - 0.0001F, 1.0F, 0.0F)
                            rr = t : gg = t : bb = t
                        End If

                        If pointColorShown >= 0.0 Then PointColorMath.Visualize(pointColorShown, rr, gg, bb)
                        If influence IsNot Nothing Then
                            If influence.Part = SliderInfluence.InfluencePart.Midtones Then influenceShown = influence.MidtonesWeight(midGainAt)
                            rr = influenceShown : gg = influenceShown : bb = influenceShown
                        End If

                        Dim dth = DitherMatrix(ditherRow Or (x And 7))
                        Dim outR = QuantizeDithered(rr, dth)
                        Dim outG = QuantizeDithered(gg, dth)
                        Dim outB = QuantizeDithered(bb, dth)

                        If deepRow IsNot Nothing Then
                            ' Dieselben Werte ohne Dither auf 16 Bit, vormultipliziert wie das 8-Bit-Bild.
                            Dim q = x * 4
                            Dim cover = If(a <> 255 AndAlso srcPremul, a / 255.0F, 1.0F)
                            deepRow(q) = QuantizeDeep(Clamp(rr, 0.0F, 1.0F) * cover)
                            deepRow(q + 1) = QuantizeDeep(Clamp(gg, 0.0F, 1.0F) * cover)
                            deepRow(q + 2) = QuantizeDeep(Clamp(bb, 0.0F, 1.0F) * cover)
                            deepRow(q + 3) = ToDeepShort(a * 257)
                        End If

                        ' Nur zurueck nach Premultipliziert, wenn die AUSGABE premultipliziert ist.
                        ' Bei einer Unpremul-Ausgabe bleiben die Werte die Farbe selbst.
                        If a <> 255 AndAlso srcPremul Then
                            ' Nie groesser als Alpha, sonst ist der Premul-Zustand ungueltig.
                            Dim af = a / 255.0F
                            outR = CByte(Math.Min(CInt(a), CInt(outR * af)))
                            outG = CByte(Math.Min(CInt(a), CInt(outG * af)))
                            outB = CByte(Math.Min(CInt(a), CInt(outB * af)))
                        End If

                        dstBuf(d + ri) = outR
                        dstBuf(d + gi) = outG
                        dstBuf(d + bi) = outB
                        dstBuf(d + ai) = a
                    Next
                    If deepRow IsNot Nothing Then
                        WriteDeepRow(deepResult, deepResultPixels, y, deepRow)
                        ArrayPool(Of Short).Shared.Return(deepRow)
                    End If
                End Sub)

            Marshal.Copy(dstBuf, 0, result.GetPixels(), dstLen)
            If deepResult IsNot Nothing Then AttachDeep(result, deepResult)
            Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
                ReturnPooledBuffer(guideBuf)
            End Try
        End Function

    End Class

End Namespace
