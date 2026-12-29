Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Reflection
Imports System.Text
Imports System.Text.Json

Namespace Services

    ''' <summary>
    ''' Referenzwerte der Grundbelichtung je Kameramodell.
    '''
    ''' WOZU: Unsere Basisstufe traegt eine feste Grundbelichtung (RawDecodeService.BaseExposureEv).
    ''' Adobe hinterlegt den entsprechenden Wert JE KAMERA - unserer ist an genau einer Kamera
    ''' gefittet (EOS R6). Auf den meisten anderen Modellen entwickelt er zu hell, gegen Lightroom im
    ''' Median um 0,7 Blendenstufen. Diese Tabelle gleicht die Modelle UNTEREINANDER an.
    '''
    ''' WIE GEMESSEN (2026-09-27, Diagnostics/Grundbelichtung): Bezug ist Adobes eigene Entwicklung.
    ''' Adobes DNG-Konverter legt eine Vorschau in voller Groesse in die DNG, gerechnet mit Adobes
    ''' Entwicklung in der Grundeinstellung; an der R6 deckt sie sich mit dem echten
    ''' Lightroom-Export ohne Preset. Je Modell wurde die Grundbelichtung ueber diese Tabelle
    ''' verschoben, bis unsere Entwicklung im Mittel von fuenf Perzentilen auf Adobes traf. Der
    ''' Eintrag ist das Mittel aus dieser Messung (ueber alle belastbaren Bilder des Modells) und
    ''' Adobes BaselineExposure. Beide Quellen stimmen eng ueberein (Korrelation 0,94); das Mittel
    ''' trifft das Mittel der uebrigen Bilder eines Modells auf 0,07 EV. Ausgelassen sind Kameras,
    ''' die selbst DNG schreiben, und Fujis SuperCCD und EXR. Modelle ohne neue Messung behalten den
    ''' frueheren Wert aus dem Abgleich mit der Kameravorschau.
    '''
    ''' WAS DIE TABELLE NICHT KANN: bei einzelnen Modellen haengt Adobes Wert an der Aufnahme
    ''' (Canons Tonwert-Prioritaet, Nikons Bittiefe), eine Zahl je Modell bildet das nicht ab. Und
    ''' sie wirkt auf JEDE Entwicklung, auch auf Bilder, deren Regler auf der festen
    ''' Grundbelichtung eingestellt wurden. Deshalb ist sie eine EINSTELLUNG und nicht das
    ''' Standardverhalten.
    '''
    ''' VERANKERUNG: Alle Werte sind RELATIV zu verstehen. Angewendet wird die Differenz zum Anker,
    ''' einer FESTEN Zahl: dem frueheren Eintrag der EOS R6, an der die Grundbelichtung gefittet
    ''' wurde. Die R6 selbst ist seitdem ein Modell wie jedes andere mit eigenem, gemessenem
    ''' Eintrag. Eine neue Messung der R6 bewegt deshalb nur sie und keine der uebrigen Kameras.
    '''
    ''' WO DIE ZAHLEN STEHEN: in Resources/CameraBaselineTable.json, als eingebettete Ressource.
    ''' Diese Klasse liest sie EINMAL und faellt bei einem Lesefehler geschlossen auf leere
    ''' Tabellen und die Notbehelfe zurueck - nie auf eine Mischung aus beidem.
    ''' </summary>
    Public NotInheritable Class CameraBaselineTable

        Private Sub New()
        End Sub

        ''' <summary>Der Anker: der fruehere Eintrag der Kamera, an der BaseExposureEv gefittet wurde
        ''' (Canon EOS R6). Er bleibt fest, auch wenn sich ihr eigener Eintrag mit einer Messung
        ''' aendert. Nur diese eine Zahl verankert die Tabelle absolut - alles andere ist relativ.
        ''' Die Ressource bringt sie mit; dieser Wert ist der Notbehelf, wenn sie nicht lesbar ist.</summary>
        Private Const DefaultReferenceOffsetEv As Double = -0.26

        ''' <summary>Aeusserste Grenze der Verschiebung, als Notbehelf; die Ressource bringt ihren
        ''' eigenen Deckel mit (2 EV, weil gemessene Versaetze bis rund 1,6 EV reichen). Ein einzelner
        ''' Tabellenwert kann danebenliegen; ohne Deckel wuerde daraus ein unbrauchbares Bild.</summary>
        Private Const DefaultMaxShiftEv As Double = 1.0

        Private Const ResourceFileName As String = "CameraBaselineTable.json"

        ''' <summary>Der EINE gelesene Stand der Ressource. Anker, Deckel, Versatztabelle,
        ''' Farbkalibrierung und Pegelkorrekturen stehen in derselben Datei und entstehen deshalb in einem Zug: zwei
        ''' getrennte Ladewege haetten sie zweimal geparst und koennten bei einem Lesefehler
        ''' unterschiedlich weit gekommen sein.</summary>
        Private NotInheritable Class BaselineResource
            Public ReadOnly ReferenceOffsetEv As Double
            Public ReadOnly MaxShiftEv As Double
            Public ReadOnly Offsets As Dictionary(Of String, Double)
            Public ReadOnly ColorCalibrations As Dictionary(Of String, ColorCalibration)
            Public ReadOnly DefaultColorCalibration As ColorCalibration
            Public ReadOnly LevelOverrides As Dictionary(Of String, (Black As Integer, Range As Integer, White As Integer))
            ''' Wo Canons ColorData einer Kamera ihre Pegel hat, je Pegeleintrag mit black = -3.
            Public ReadOnly LevelColorData As New Dictionary(Of String, (Version As Integer, BlackWord As Integer, WhiteWord As Integer))(StringComparer.OrdinalIgnoreCase)
            ''' Wo Canons ColorData ihre Pegel hat, je Fassung und Laenge ("66|3778"): Wort des
            ''' ersten Schwarzwerts; SpecularWhiteLevel steht fuenf Worte dahinter.
            Public ReadOnly CanonColorDataLayouts As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            ''' Wo Canons ColorData den Aufnahme-Weissabgleich hat, je Fassung und Laenge: Wort des
            ''' ersten von vier Pegeln R, G, G, B (WB_RGGBLevelsAsShot).
            Public ReadOnly CanonColorDataWhiteBalance As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            ''' Bezug des NormalWhiteLevel je Canon-Modell (Schluessel wie offsets), fuer die Stufe
            ''' der Datei (RawDecodeService.CanonWhiteLevelStops).
            Public ReadOnly CanonNormalWhiteLevels As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            ''' Grundwert von RawExposureBias je Fujifilm-Modell in Stufen, positiv (Schluessel wie offsets,
            ''' aus Marke und Modell der EXIF-Daten), fuer die Stufe der Datei
            ''' (RawDecodeService.FujiRawExposureStops).
            Public ReadOnly FujiRawExposureBases As New Dictionary(Of String, Double)(StringComparer.Ordinal)
            ''' Weisspunkt von sRAW und mRAW je Canon-Modell (Schluessel wie offsets, aus Marke und
            ''' Modell der EXIF-Daten), siehe RawDecodeServiceCanonSmallRaw.vb.
            Public ReadOnly CanonSmallRawWhites As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            ''' ISO-Stufen der Grundbelichtung je Modell (Schluessel wie offsets), aufsteigend nach der
            ''' ISO, ab der sie gelten, fuer die Stufe der Datei (RawDecodeService.IsoStepStops).
            Public ReadOnly IsoExposureSteps As New Dictionary(Of String, (FromIso As Integer, Ev As Double)())(StringComparer.Ordinal)
            ''' Dasselbe fuer umgewandelte DNGs, nur wo es dort abweicht: sie bringen einen eigenen Weisspunkt mit.
            Public ReadOnly ConvertedIsoExposureSteps As New Dictionary(Of String, (FromIso As Integer, Ev As Double)())(StringComparer.Ordinal)
            ''' Generation des Referenzprofils je Modell, nur wo sie vom Standard abweicht.
            Public ReadOnly ProfileGenerations As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            Public DefaultProfileGeneration As Integer = 1
            ''' Die Daempfung der Tiefen: Faktor auf die Farbigkeit je linearer Helligkeit
            ''' (ShadowSaturationSteps Stufen), und fuer welche Generation sie gilt.
            Public ShadowSaturation As Single()
            Public ShadowSaturationGeneration As Integer
            ''' Der Rueckfall fuer Kameras ohne Eintrag (Schalter "fallback" der Ressource): True fuer
            ''' den Median der Marke, False fuer den festen Anker (der Notbehelf).
            Public BrandMedianFallback As Boolean
            ''' Der Median aller Versaetze, fuer eine Marke mit zu wenigen Eintraegen.
            Public OverallMedianOffset As Double
            ''' Die Versaetze, wie sie geladen wurden, als Grundlage der Mediane. Eine eigene Kopie:
            ''' die Messprogramme belegen Offsets fuer ihre Suche um, der Rueckfall soll davon nichts
            ''' sehen.
            Public FallbackSource As KeyValuePair(Of String, Double)()
            ''' Der Median der Versaetze je Marke, beim ersten Bedarf gebildet.
            Public ReadOnly BrandMedians As New System.Collections.Concurrent.ConcurrentDictionary(Of String, Double)(StringComparer.Ordinal)

            Public Sub New(referenceOffsetEv As Double, maxShiftEv As Double,
                           offsets As Dictionary(Of String, Double),
                           colorCalibrations As Dictionary(Of String, ColorCalibration),
                           defaultColorCalibration As ColorCalibration,
                           levelOverrides As Dictionary(Of String, (Black As Integer, Range As Integer, White As Integer)))
                Me.ReferenceOffsetEv = referenceOffsetEv
                Me.MaxShiftEv = maxShiftEv
                Me.Offsets = offsets
                Me.ColorCalibrations = colorCalibrations
                Me.DefaultColorCalibration = defaultColorCalibration
                Me.LevelOverrides = levelOverrides
            End Sub
        End Class

        Private Shared ReadOnly Resource As BaselineResource = LoadResource()

        ''' <summary>Die vorhandenen Regler der Kamerakalibrierung als Vorgabe. Sie werden nur mit
        ''' der Einstellung "Farben an das Kameramodell anpassen" auf unbearbeitete RAWs gesetzt.</summary>
        Public NotInheritable Class ColorCalibration
            Public Property RedHue As Single
            Public Property RedSaturation As Single
            Public Property GreenHue As Single
            Public Property GreenSaturation As Single
            Public Property BlueHue As Single
            Public Property BlueSaturation As Single
            Public Property ShadowTint As Single
        End Class

        Private Shared Function LoadResource() As BaselineResource
            Dim offsets As New Dictionary(Of String, Double)(StringComparer.Ordinal)
            Dim calibrations As New Dictionary(Of String, ColorCalibration)(StringComparer.Ordinal)
            Dim levels As New Dictionary(Of String, (Black As Integer, Range As Integer, White As Integer))(StringComparer.OrdinalIgnoreCase)
            Dim levelColorData As New Dictionary(Of String, (Version As Integer, BlackWord As Integer, WhiteWord As Integer))(StringComparer.OrdinalIgnoreCase)
            Dim canonLayouts As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            Dim canonWhiteBalance As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            Dim canonNormalWhite As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            Dim fujiBases As New Dictionary(Of String, Double)(StringComparer.Ordinal)
            Dim canonSmallRaw As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            Dim isoSteps As New Dictionary(Of String, (FromIso As Integer, Ev As Double)())(StringComparer.Ordinal)
            Dim convertedIsoSteps As New Dictionary(Of String, (FromIso As Integer, Ev As Double)())(StringComparer.Ordinal)
            Dim defaultCalibration As ColorCalibration = Nothing
            Dim generations As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            Dim defaultGeneration = 1
            Dim shadowSaturation As Single() = Nothing
            Dim shadowSaturationGeneration = 0
            Dim brandMedianFallback = False
            ' Anker und Deckel werden erst zugewiesen, wenn die ganze Datei gelesen ist. Sonst
            ' stuende nach einem Abbruch zwischen beiden der eine Wert aus der Datei neben dem
            ' anderen aus dem Notbehelf - eine Mischung, die es nirgends geben darf.
            Dim referenceOffsetEv As Double = DefaultReferenceOffsetEv
            Dim maxShiftEv As Double = DefaultMaxShiftEv

            Try
                Dim assembly = GetType(CameraBaselineTable).GetTypeInfo().Assembly
                Dim resourceName = assembly.GetManifestResourceNames().
                    FirstOrDefault(Function(name) name.EndsWith(ResourceFileName, StringComparison.OrdinalIgnoreCase))
                If resourceName Is Nothing Then Throw New InvalidDataException("Kamera-Referenzwerte fehlen.")
                Using stream = assembly.GetManifestResourceStream(resourceName)
                    If stream Is Nothing Then Throw New InvalidDataException("Kamera-Referenzwerte fehlen.")
                    Using document = JsonDocument.Parse(stream)
                        Dim root = document.RootElement
                        Dim readReferenceOffsetEv = root.GetProperty("referenceOffsetEv").GetDouble()
                        Dim readMaxShiftEv = root.GetProperty("maxShiftEv").GetDouble()
                        For Each entry In root.GetProperty("offsets").EnumerateObject()
                            offsets(entry.Name) = entry.Value.GetDouble()
                        Next
                        Dim calibrationEntries As JsonElement
                        If root.TryGetProperty("colorCalibrations", calibrationEntries) Then
                            For Each entry In calibrationEntries.EnumerateObject()
                                calibrations(entry.Name) = ReadColorCalibration(entry.Value)
                            Next
                        End If
                        ' Der Standard fuer jede Kamera ohne eigenen Eintrag: Adobes Bildstil ist zum
                        ' groessten Teil fuer alle Kameras derselbe (gemessen an rund 400 Aufnahmen).
                        ' Ein Modelleintrag ersetzt ihn ganz, er ist also
                        ' vollstaendig und keine Abweichung davon.
                        Dim defaultEntry As JsonElement
                        If root.TryGetProperty("colorCalibrationDefault", defaultEntry) Then
                            defaultCalibration = ReadColorCalibration(defaultEntry)
                        End If
                        ' Schwarzpunkt und Tonumfang fuer Kameras, die LibRaw falsch liest; siehe
                        ' RawDecodeService.LevelOverrides. Die LibRaw-Werte und die Quelle daneben
                        ' sind Nachweis und werden nicht gelesen.
                        Dim levelEntries As JsonElement
                        If root.TryGetProperty("levelOverrides", levelEntries) Then
                            For Each entry In levelEntries.EnumerateObject()
                                ' range und white sind beide wahlfrei (-1 = bei LibRaw lassen): der
                                ' Tonumfang, wenn der Schwarzpunkt feststeht, der rohe Weisspunkt,
                                ' wenn er je Datei gemessen wird (black = -2, siehe
                                ' RawDecodeService.MeasuredBlackMarker).
                                Dim rangeValue, whiteValue, colorDataValue As JsonElement
                                levels(entry.Name) = (entry.Value.GetProperty("black").GetInt32(),
                                                      If(entry.Value.TryGetProperty("range", rangeValue), rangeValue.GetInt32(), -1),
                                                      If(entry.Value.TryGetProperty("white", whiteValue), whiteValue.GetInt32(), -1))
                                ' black = -3: Schwarz- und Weisspunkt aus Canons ColorData der Datei;
                                ' dazu gehoert, wo sie in welcher Fassung stehen (CanonColorData).
                                If entry.Value.TryGetProperty("colorData", colorDataValue) Then
                                    levelColorData(entry.Name) = (colorDataValue.GetProperty("version").GetInt32(),
                                                                  colorDataValue.GetProperty("black").GetInt32(),
                                                                  colorDataValue.GetProperty("white").GetInt32())
                                End If
                            Next
                        End If
                        ' Die Lage der Pegel in Canons ColorData je Fassung, fuer alle Canons ohne
                        ' eigenen Pegeleintrag (RawDecodeService.TryApplyLevelOverride).
                        Dim layoutEntries As JsonElement
                        If root.TryGetProperty("canonColorDataLayouts", layoutEntries) Then
                            For Each entry In layoutEntries.EnumerateObject()
                                canonLayouts(entry.Name) = entry.Value.GetInt32()
                            Next
                        End If
                        ' Ebenso der Aufnahme-Weissabgleich, fuer Canons, deren Weissabgleich LibRaw
                        ' nicht kennt (RawDecodeService.AsShotMultipliers).
                        Dim whiteBalanceEntries As JsonElement
                        If root.TryGetProperty("canonColorDataWhiteBalance", whiteBalanceEntries) Then
                            For Each entry In whiteBalanceEntries.EnumerateObject()
                                canonWhiteBalance(entry.Name) = entry.Value.GetInt32()
                            Next
                        End If
                        ' Der Bezug des NormalWhiteLevel je Canon-Modell, fuer die Stufe der Datei
                        ' (RawDecodeService.CanonWhiteLevelStops).
                        Dim normalWhiteEntries As JsonElement
                        If root.TryGetProperty("canonNormalWhiteLevels", normalWhiteEntries) Then
                            For Each entry In normalWhiteEntries.EnumerateObject()
                                canonNormalWhite(entry.Name) = entry.Value.GetInt32()
                            Next
                        End If
                        ' Der Grundwert von RawExposureBias je Fujifilm-Modell, fuer die Stufe der Datei
                        ' (RawDecodeService.FujiRawExposureStops).
                        Dim fujiBaseEntries As JsonElement
                        If root.TryGetProperty("fujiRawExposureBases", fujiBaseEntries) Then
                            For Each entry In fujiBaseEntries.EnumerateObject()
                                fujiBases(entry.Name) = entry.Value.GetDouble()
                            Next
                        End If
                        ' Der Weisspunkt von Canons verkleinerten RAW je Modell.
                        Dim smallRawEntries As JsonElement
                        If root.TryGetProperty("canonSmallRawWhites", smallRawEntries) Then
                            For Each entry In smallRawEntries.EnumerateObject()
                                canonSmallRaw(entry.Name) = entry.Value.GetInt32()
                            Next
                        End If
                        ' Die ISO-Stufen der Grundbelichtung je Modell: ab welcher ISO welche Stufe gilt.
                        ReadIsoSteps(root, "isoExposureSteps", isoSteps)
                        ReadIsoSteps(root, "isoExposureStepsConvertedDng", convertedIsoSteps)
                        ' Die Generation des Referenzprofils und die Daempfung der Tiefen, die nur an
                        ' einer Generation gilt (siehe ShadowSaturationFor).
                        Dim generationEntries, generationDefault, shadowEntry As JsonElement
                        If root.TryGetProperty("profileGenerations", generationEntries) Then
                            For Each entry In generationEntries.EnumerateObject()
                                generations(entry.Name) = entry.Value.GetInt32()
                            Next
                        End If
                        If root.TryGetProperty("profileGenerationDefault", generationDefault) Then
                            defaultGeneration = generationDefault.GetInt32()
                        End If
                        If root.TryGetProperty("shadowSaturation", shadowEntry) Then
                            shadowSaturation = BuildShadowSaturation(
                                shadowEntry.GetProperty("lightness").EnumerateArray().Select(Function(v) v.GetDouble()).ToArray(),
                                shadowEntry.GetProperty("factor").EnumerateArray().Select(Function(v) v.GetDouble()).ToArray())
                            shadowSaturationGeneration = shadowEntry.GetProperty("generation").GetInt32()
                        End If
                        ' Der Rueckfall fuer Kameras ohne Eintrag: "brandMedian" oder "anchor". Ein
                        ' unbekannter Wert ist ein Fehler der Datei und kein stiller Anker.
                        Dim fallbackEntry As JsonElement
                        If root.TryGetProperty("fallback", fallbackEntry) Then
                            Select Case fallbackEntry.GetString()
                                Case "brandMedian" : brandMedianFallback = True
                                Case "anchor" : brandMedianFallback = False
                                Case Else : Throw New InvalidDataException("Kamera-Referenzwerte: unbekannter Rueckfall.")
                            End Select
                        End If
                        referenceOffsetEv = readReferenceOffsetEv
                        maxShiftEv = readMaxShiftEv
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraBaselineTable.LoadResource", ex)
                offsets.Clear()
                calibrations.Clear()
                defaultCalibration = Nothing
                levels.Clear()
                levelColorData.Clear()
                canonLayouts.Clear()
                canonWhiteBalance.Clear()
                canonNormalWhite.Clear()
                fujiBases.Clear()
                canonSmallRaw.Clear()
                isoSteps.Clear()
                convertedIsoSteps.Clear()
                generations.Clear()
                defaultGeneration = 1
                shadowSaturation = Nothing
                shadowSaturationGeneration = 0
                brandMedianFallback = False
                referenceOffsetEv = DefaultReferenceOffsetEv
                maxShiftEv = DefaultMaxShiftEv
            End Try

            Dim result = New BaselineResource(referenceOffsetEv, maxShiftEv, offsets, calibrations, defaultCalibration, levels)
            For Each pair In levelColorData
                result.LevelColorData(pair.Key) = pair.Value
            Next
            For Each pair In canonLayouts
                result.CanonColorDataLayouts(pair.Key) = pair.Value
            Next
            For Each pair In canonWhiteBalance
                result.CanonColorDataWhiteBalance(pair.Key) = pair.Value
            Next
            For Each pair In canonNormalWhite
                result.CanonNormalWhiteLevels(pair.Key) = pair.Value
            Next
            For Each pair In fujiBases
                result.FujiRawExposureBases(pair.Key) = pair.Value
            Next
            For Each pair In canonSmallRaw
                result.CanonSmallRawWhites(pair.Key) = pair.Value
            Next
            For Each pair In isoSteps
                result.IsoExposureSteps(pair.Key) = pair.Value
            Next
            For Each pair In convertedIsoSteps
                result.ConvertedIsoExposureSteps(pair.Key) = pair.Value
            Next
            For Each pair In generations
                result.ProfileGenerations(pair.Key) = pair.Value
            Next
            result.DefaultProfileGeneration = defaultGeneration
            result.ShadowSaturation = shadowSaturation
            result.ShadowSaturationGeneration = shadowSaturationGeneration
            ' Ohne Eintraege gibt es keinen Median; dann bleibt es beim Anker.
            result.BrandMedianFallback = brandMedianFallback AndAlso offsets.Count > 0
            result.OverallMedianOffset = If(offsets.Count > 0, Median(offsets.Values), referenceOffsetEv)
            result.FallbackSource = offsets.ToArray()
            Return result
        End Function

        ''' <summary>Stufen der Daempfungstabelle ueber die lineare Helligkeit 0 bis 1.</summary>
        Friend Const ShadowSaturationSteps As Integer = 1024

        ''' <summary>Die Kennlinie der Ressource (Faktor je L*) als Tabelle ueber die LINEARE
        ''' Helligkeit, weil die RAW-Stufe linear rechnet. Zwischen den Stuetzstellen linear, vor der
        ''' ersten und nach der letzten waagerecht.</summary>
        Private Shared Function BuildShadowSaturation(lightness As Double(), factor As Double()) As Single()
            If lightness.Length = 0 OrElse lightness.Length <> factor.Length Then
                Throw New InvalidDataException("Daempfung der Tiefen: Stuetzstellen passen nicht zusammen.")
            End If
            Dim table(ShadowSaturationSteps - 1) As Single
            For i = 0 To ShadowSaturationSteps - 1
                Dim y = i / (ShadowSaturationSteps - 1.0)
                Dim l = If(y > 0.008856, 116.0 * Math.Pow(y, 1.0 / 3.0) - 16.0, 903.3 * y)
                Dim f As Double
                If l <= lightness(0) Then
                    f = factor(0)
                ElseIf l >= lightness(lightness.Length - 1) Then
                    f = factor(factor.Length - 1)
                Else
                    Dim k = 1
                    While lightness(k) < l
                        k += 1
                    End While
                    Dim t = (l - lightness(k - 1)) / (lightness(k) - lightness(k - 1))
                    f = factor(k - 1) + t * (factor(k) - factor(k - 1))
                End If
                table(i) = CSng(f)
            Next
            Return table
        End Function

        Private Shared Function ReadColorCalibration(item As JsonElement) As ColorCalibration
            Return New ColorCalibration With {
                .RedHue = item.GetProperty("redHue").GetSingle(), .RedSaturation = item.GetProperty("redSaturation").GetSingle(),
                .GreenHue = item.GetProperty("greenHue").GetSingle(), .GreenSaturation = item.GetProperty("greenSaturation").GetSingle(),
                .BlueHue = item.GetProperty("blueHue").GetSingle(), .BlueSaturation = item.GetProperty("blueSaturation").GetSingle(),
                .ShadowTint = item.GetProperty("shadowTint").GetSingle()}
        End Function

        ''' <summary>Schluessel aus Hersteller und Modell: nur Buchstaben und Ziffern, gross.
        ''' Die Marke wird vorangestellt, wenn das Modell sie nicht schon enthaelt - Nikon schreibt
        ''' "NIKON D800", Fujifilm nur "X-Pro1".</summary>
        Friend Shared Function Key(maker As String, model As String) As String
            Dim token = LettersAndDigitsOnly(If(maker, "").Split(" "c)(0))
            Dim m = LettersAndDigitsOnly(model)
            If m.Length = 0 Then Return ""
            Return If(token.Length > 0 AndAlso m.StartsWith(token, StringComparison.Ordinal), m, token & m)
        End Function

        Private Shared Function LettersAndDigitsOnly(s As String) As String
            If String.IsNullOrEmpty(s) Then Return ""
            Dim sb As New StringBuilder(s.Length)
            For Each c In s.ToUpperInvariant()
                If (c >= "A"c AndAlso c <= "Z"c) OrElse (c >= "0"c AndAlso c <= "9"c) Then sb.Append(c)
            Next
            Return sb.ToString()
        End Function

        ''' <summary>Schwarzpunkt und Tonumfang ueber Schwarz fuer Kameras, die LibRaw falsch liest,
        ''' aus dem Abschnitt levelOverrides der Ressource. Anders als die Versaetze gilt diese
        ''' Tabelle IMMER, nicht nur mit der Einstellung: sie behebt Fehler, sie verschiebt keine
        ''' Wiedergabe. Angewandt wird sie in RawDecodeService.TryApplyLevelOverride.</summary>
        Friend Shared ReadOnly Property LevelOverrides As Dictionary(Of String, (Black As Integer, Range As Integer, White As Integer))
            Get
                Return Resource.LevelOverrides
            End Get
        End Property

        ''' <summary>Wo Canons ColorData ihre Pegel hat, je Pegeleintrag mit black = -3; siehe
        ''' CanonColorData und RawDecodeService.ColorDataBlackMarker.</summary>
        Friend Shared ReadOnly Property LevelColorData As Dictionary(Of String, (Version As Integer, BlackWord As Integer, WhiteWord As Integer))
            Get
                Return Resource.LevelColorData
            End Get
        End Property

        ''' <summary>Wo Canons ColorData ihre Pegel hat, je Fassung und Laenge ("66|3778"): Wort des
        ''' ersten Schwarzwerts. Gilt fuer JEDE Canon ohne eigenen Pegeleintrag; siehe
        ''' RawDecodeService.TryApplyLevelOverride.</summary>
        Friend Shared ReadOnly Property CanonColorDataLayouts As Dictionary(Of String, Integer)
            Get
                Return Resource.CanonColorDataLayouts
            End Get
        End Property

        ''' <summary>Wo Canons ColorData den Aufnahme-Weissabgleich hat, je Fassung und Laenge: Wort
        ''' des Rotpegels, dahinter G, G, B. Gilt nur, wo LibRaw keinen Weissabgleich liest; siehe
        ''' RawDecodeService.AsShotMultipliers.</summary>
        Friend Shared ReadOnly Property CanonColorDataWhiteBalance As Dictionary(Of String, Integer)
            Get
                Return Resource.CanonColorDataWhiteBalance
            End Get
        End Property

        ''' <summary>Der Bezug des NormalWhiteLevel fuer dieses Canon-Modell aus dem Abschnitt
        ''' canonNormalWhiteLevels, 0 ohne Eintrag. Gegen ihn rechnet
        ''' RawDecodeService.CanonWhiteLevelStops die Stufe der Datei; ohne Eintrag bleibt sie 0.</summary>
        Public Shared Function CanonNormalWhiteLevelFor(maker As String, model As String) As Integer
            Dim k = Key(maker, model)
            Dim level As Integer
            If k.Length = 0 OrElse Not Resource.CanonNormalWhiteLevels.TryGetValue(k, level) Then Return 0
            Return level
        End Function

        ''' <summary>Liest einen Abschnitt mit ISO-Stufen je Modell, aufsteigend nach der ISO.</summary>
        Private Shared Sub ReadIsoSteps(root As JsonElement, section As String, target As Dictionary(Of String, (FromIso As Integer, Ev As Double)()))
            Dim entries As JsonElement
            If Not root.TryGetProperty(section, entries) Then Return
            For Each entry In entries.EnumerateObject()
                target(entry.Name) = entry.Value.EnumerateObject().
                    Select(Function(s) (FromIso:=Integer.Parse(s.Name, Globalization.CultureInfo.InvariantCulture), Ev:=s.Value.GetDouble())).
                    OrderBy(Function(s) s.FromIso).ToArray()
            Next
        End Sub

        ''' <summary>Die Stufe, um die dieses Modell bei dieser ISO vom Wert seines Eintrags in offsets
        ''' abweicht, aus dem Abschnitt isoExposureSteps: die der hoechsten Schwelle, die die ISO
        ''' erreicht. 0 ohne Eintrag und ohne ISO-Angabe; siehe RawDecodeService.IsoStepStops. Mit
        ''' <paramref name="converted"/> (umgewandelte DNG) geht isoExposureStepsConvertedDng vor.</summary>
        Public Shared Function IsoExposureStepFor(maker As String, model As String, iso As Double, Optional converted As Boolean = False) As Double
            Dim k = Key(maker, model)
            Dim steps As (FromIso As Integer, Ev As Double)() = Nothing
            If iso <= 0.0 OrElse k.Length = 0 Then Return 0.0
            If Not (converted AndAlso Resource.ConvertedIsoExposureSteps.TryGetValue(k, steps)) AndAlso
               Not Resource.IsoExposureSteps.TryGetValue(k, steps) Then Return 0.0
            Dim ev = 0.0
            For Each isoStep In steps
                If iso >= isoStep.FromIso Then ev = isoStep.Ev
            Next
            Return ev
        End Function

        ''' <summary>Der Grundwert von RawExposureBias fuer dieses Fujifilm-Modell aus dem Abschnitt
        ''' fujiRawExposureBases, Nothing ohne Eintrag. Gegen ihn rechnet
        ''' RawDecodeService.FujiRawExposureStops die Stufe der Datei; ohne Eintrag gilt der
        ''' DR-Modus.</summary>
        Public Shared Function FujiRawExposureBaseFor(maker As String, model As String) As Double?
            Dim k = Key(maker, model)
            Dim base As Double
            If k.Length = 0 OrElse Not Resource.FujiRawExposureBases.TryGetValue(k, base) Then Return Nothing
            Return base
        End Function

        ''' <summary>Der Weisspunkt von sRAW und mRAW dieses Canon-Modells aus dem Abschnitt
        ''' canonSmallRawWhites, 0 ohne Eintrag; dann entwickelt die Datei mit LibRaws Hoechstwert
        ''' (RawDecodeServiceCanonSmallRaw.vb).</summary>
        Public Shared Function CanonSmallRawWhiteFor(maker As String, model As String) As Integer
            Dim k = Key(maker, model)
            Dim white As Integer
            If k.Length = 0 OrElse Not Resource.CanonSmallRawWhites.TryGetValue(k, white) Then Return 0
            Return white
        End Function

        ''' <summary>Anzahl der hinterlegten Modelle - fuer die Diagnose und die Einstellungsseite.</summary>
        Public Shared ReadOnly Property ModelCount As Integer
            Get
                Return Resource.Offsets.Count
            End Get
        End Property

        ''' <summary>Anzahl der Modelle mit EIGENER Farbkalibrierung, ohne den Standard. Fuer die
        ''' Diagnose.</summary>
        Public Shared ReadOnly Property ColorCalibrationCount As Integer
            Get
                Return Resource.ColorCalibrations.Count
            End Get
        End Property

        ''' <summary>Die Grundbelichtung fuer diese Kamera. Unbekanntes Modell oder fehlende Angaben:
        ''' der uebergebene Standardwert bleibt unveraendert. Was eine Kamera ohne Eintrag bekommt,
        ''' entscheidet der Aufrufer mit <see cref="FallbackBaseExposureFor"/>.</summary>
        Public Shared Function BaseExposureFor(maker As String, model As String,
                                                   standardEv As Double) As Double
            Dim k = Key(maker, model)
            If k.Length = 0 Then Return standardEv
            Dim offset As Double
            If Not Resource.Offsets.TryGetValue(k, offset) Then Return standardEv
            ' Relativ zum festen Anker.
            Dim delta = offset - Resource.ReferenceOffsetEv
            If delta > Resource.MaxShiftEv Then delta = Resource.MaxShiftEv
            If delta < -Resource.MaxShiftEv Then delta = -Resource.MaxShiftEv
            Return standardEv - delta
        End Function

        ''' <summary>Hat dieses Modell einen eigenen Eintrag der Grundbelichtung?</summary>
        Public Shared Function HasBaseExposureEntry(maker As String, model As String) As Boolean
            Dim k = Key(maker, model)
            Return k.Length > 0 AndAlso Resource.Offsets.ContainsKey(k)
        End Function

        ''' <summary>Mindestzahl der Eintraege einer Marke, ab der ihr Median gilt; darunter der
        ''' Median aller. Mit fuenf statt drei aenderte sich der mittlere Fehler um hoechstens
        ''' 0,002 EV (Diagnostics/Grundbelichtung/rueckfall.py).</summary>
        Friend Const BrandMedianMinimumEntries As Integer = 3

        ''' <summary>Die Grundbelichtung fuer eine Kamera OHNE eigenen Eintrag.
        '''
        ''' WOZU: frueher bekam sie den festen Wert, also einen Versatz gleich dem Anker. Der liegt
        ''' einseitig: der Median aller Eintraege steht rund eine halbe Blende ueber ihm, eine Kamera
        ''' ohne Eintrag kam im Mittel so viel zu hell gegen die Referenz heraus. Jeden Eintrag so
        ''' behandelt, als fehle er, und aus den uebrigen vorhergesagt (646 Eintraege): fester Anker
        ''' 0,58 EV im Mittel daneben, Median aller 0,32, Median der Marke 0,28
        ''' (Diagnostics/Grundbelichtung/rueckfall.py). Deshalb der Median der Marke, bei weniger als
        ''' <see cref="BrandMedianMinimumEntries"/> Eintraegen der Median aller.
        '''
        ''' Die Marke ist das erste Wort des Herstellers wie in <see cref="Key"/>, OM Digital zaehlt
        ''' zu Olympus; die Eintraege einer Marke sind die, deren Schluessel mit ihr beginnt. Der
        ''' Anker selbst bleibt der Bezug, der Deckel gilt wie fuer einen Eintrag. Steht die
        ''' Ressource auf "anchor" oder ist sie nicht lesbar, bleibt der Standardwert.</summary>
        Public Shared Function FallbackBaseExposureFor(maker As String, standardEv As Double) As Double
            If Not Resource.BrandMedianFallback Then Return standardEv
            Dim offset = Resource.OverallMedianOffset
            Dim brand = BrandToken(maker)
            If brand.Length > 0 Then
                offset = Resource.BrandMedians.GetOrAdd(brand, Function(b) BrandMedianOffset(b))
            End If
            Dim delta = offset - Resource.ReferenceOffsetEv
            If delta > Resource.MaxShiftEv Then delta = Resource.MaxShiftEv
            If delta < -Resource.MaxShiftEv Then delta = -Resource.MaxShiftEv
            Return standardEv - delta
        End Function

        ''' <summary>Die Marke als Schluesselanfang: erstes Wort des Herstellers, nur Buchstaben und
        ''' Ziffern; OM Digital Solutions schreibt die frueheren Olympus-Modelle fort.</summary>
        Private Shared Function BrandToken(maker As String) As String
            Dim token = LettersAndDigitsOnly(If(maker, "").Split(" "c)(0))
            If token = "OM" OrElse token = "OMDIGITAL" Then Return "OLYMPUS"
            Return token
        End Function

        ''' <summary>Median der Eintraege dieser Marke, oder der Median aller, wenn sie zu wenige hat.</summary>
        Private Shared Function BrandMedianOffset(brand As String) As Double
            Dim values As New List(Of Double)
            For Each pair In Resource.FallbackSource
                If pair.Key.StartsWith(brand, StringComparison.Ordinal) Then values.Add(pair.Value)
            Next
            Return If(values.Count >= BrandMedianMinimumEntries, Median(values), Resource.OverallMedianOffset)
        End Function

        ''' <summary>Median; bei gerader Anzahl das Mittel der beiden mittleren Werte.</summary>
        Private Shared Function Median(values As IEnumerable(Of Double)) As Double
            Dim sorted = values.OrderBy(Function(v) v).ToArray()
            Dim n = sorted.Length
            If n = 0 Then Return 0.0
            Return If(n Mod 2 = 1, sorted(n \ 2), (sorted(n \ 2 - 1) + sorted(n \ 2)) / 2.0)
        End Function

        ''' <summary>Der Standard der Farbkalibrierung fuer Kameras ohne eigenen Eintrag, oder
        ''' Nothing, wenn die Ressource keinen traegt.</summary>
        Public Shared ReadOnly Property DefaultColorCalibration As ColorCalibration
            Get
                Return Resource.DefaultColorCalibration
            End Get
        End Property

        ''' <summary>Hat dieses Modell einen EIGENEN Eintrag (und nicht nur den Standard)?</summary>
        Public Shared Function HasOwnColorCalibration(maker As String, model As String) As Boolean
            Dim k = Key(maker, model)
            Return k.Length > 0 AndAlso Resource.ColorCalibrations.ContainsKey(k)
        End Function

        ''' <summary>Die Daempfung der Tiefen fuer dieses Modell, oder Nothing, wenn sie dort nicht
        ''' gilt.
        '''
        ''' WOZU: das Referenzprogramm entwickelt Kameras ab etwa 2014 in den Tiefen blasser als
        ''' aeltere, seine Profile dafuer tragen eine eigene Generation. Unsere Basis kennt diesen
        ''' Unterschied nicht und lag an diesen Kameras in den Tiefen rund ein Viertel zu satt, an
        ''' den aelteren innerhalb weniger Prozent (RAW_UND_FARBE.md, Daempfung der Tiefen). Die
        ''' Ressource traegt je Modell nur die Generation; die Kennlinie ist an unseren Eichbildern
        ''' gegen die Referenz gemessen. Unbekannte Modelle bekommen den Standard, die neueste
        ''' Generation: unbekannt ist meist, was nach der Messung erschienen ist.</summary>
        Friend Shared Function ShadowSaturationFor(maker As String, model As String) As Single()
            If Resource.ShadowSaturation Is Nothing Then Return Nothing
            ' TryGetValue setzt bei einem Fehlschlag 0, deshalb erst danach auf den Standard.
            Dim generation As Integer
            Dim k = Key(maker, model)
            If k.Length = 0 OrElse Not Resource.ProfileGenerations.TryGetValue(k, generation) Then
                generation = Resource.DefaultProfileGeneration
            End If
            Return If(generation = Resource.ShadowSaturationGeneration, Resource.ShadowSaturation, Nothing)
        End Function

        ''' <summary>Anzahl der Modelle mit eigener Generation des Referenzprofils. Fuer die
        ''' Diagnose.</summary>
        Friend Shared ReadOnly Property ProfileGenerationCount As Integer
            Get
                Return Resource.ProfileGenerations.Count
            End Get
        End Property

        ''' <summary>Die Kalibrierungsregler fuer dieses Modell: sein eigener Eintrag, sonst der
        ''' Standard, sonst Nothing. Ohne Kameranamen gibt es ebenfalls den Standard, denn er haengt
        ''' an keiner Kamera.</summary>
        Public Shared Function ColorCalibrationFor(maker As String, model As String) As ColorCalibration
            Dim result As ColorCalibration = Nothing
            Dim k = Key(maker, model)
            If k.Length > 0 AndAlso Resource.ColorCalibrations.TryGetValue(k, result) Then Return result
            Return Resource.DefaultColorCalibration
        End Function

    End Class

End Namespace
