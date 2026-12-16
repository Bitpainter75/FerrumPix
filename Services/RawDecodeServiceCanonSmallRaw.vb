Imports System
Imports System.IO

Namespace Services

    ' CANONS VERKLEINERTE RAW (sRAW und mRAW): die Grundhelligkeit.
    '
    ' WAS IN DER DATEI STEHT. Kein Farbmuster, sondern fertige Farbwerte, aus YCbCr gerechnet. Die
    ' Kamera hat die Kanaele dabei schon mit eigenen Multiplikatoren aneinander angeglichen (je
    ' Aufnahme in ColorData, WB_RGGBLevels fuer sRAW, Gruen immer 1170). Weiss liegt je Modell
    ' woanders, zwischen 9000 und 15600.
    '
    ' WAS LIBRAW DARAUS MACHT. canon_sraw_load_raw nimmt die Multiplikatoren wieder heraus und
    ' skaliert auf den groessten (Gruen also mit 1336/1024), setzt den Hoechstwert aber fest auf 16383,
    ' gleich welche Kamera und welcher Weisspunkt. Gegen den Umwandler des Referenzprogramms kam die 7D
    ' so 1,16 Stufen zu dunkel herein, ihr Ausgefressenes wurde grau; andere Modelle lagen zwischen
    ' 0,24 zu hell (1D X Mark II) und 0,36 zu dunkel (60D).
    '
    ' WAS HIER GERECHNET WIRD. Der Weisspunkt des Modells (Kameratabelle, canonSmallRawWhites) in
    ' LibRaws Skala umgerechnet, mit den Multiplikatoren der Datei; aus dem Verhaeltnis zu 16383
    ' folgt eine Verstaerkung, die in die Grundbelichtung geht (BaseExposureForDevelopment). An allen 14
    ' verkleinerten CR2 des Bestands (elf Modelle) stimmen die dabei gerechneten neutralen Werte auf
    ' 0,001 mit denen des Referenzprogramms (AsShotNeutral) ueberein.
    '
    ' DER WEISSPUNKT IM EINTRAG ist nicht der aus der DNG, sondern der, bei dem die verkleinerte RAW so
    ' hell ankommt wie die volle RAW desselben Modells plus das, was das Referenzprogramm zwischen den
    ' beiden unterscheidet: Weiss der DNG * 2^(BaselineExposure der vollen RAW ohne deren Dateistufe
    ' - BaselineExposure der verkleinerten). Ein Wert je Modell genuegt, weil das Referenzprogramm
    ' Weiss und BaselineExposure je ISO gemeinsam verschiebt: ihr Verhaeltnis ist an Kopien mit 22
    ' ISO-Stufen je Modell ab ISO 100 fest (5D Mark IV bei ISO 160 0,17 daneben). Nicht gedeckt ist die erweiterte ISO 50 (dort eine
    ' Stufe weniger, wie bei der vollen RAW); im Bestand gibt es davon keine Aufnahme.
    '
    ' NICHT UEBER LIBRAWS HOECHSTWERT (user_sat), obwohl der Fehler dort liegt: die linearen Daten
    ' bleiben so dieselben, und mit ihnen der 16-Bit-Zwischenspeicher und die neben der RAW
    ' abgelegten entrauschten Daten, aus denen auch eine alte Bearbeitung weiter entwickelt. Verloren
    ' geht nichts, weil LibRaw ungeklemmt rechnet.
    '
    ' FASSUNG. Das gilt ab ImageAdjustments.ChdkDevelopmentVersion 1 wie bei CHDK- und
    ' Telefon-DNGs; eine gespeicherte Bearbeitung ohne das Feld (Fassung 0) entwickelt wie bisher.
    Partial Public NotInheritable Class RawDecodeService

        ''' LibRaws fester Hoechstwert fuer diese Dateien (canon_sraw_load_raw).
        Private Const CanonSmallRawLibRawMaximum As Double = 16383.0
        ''' Wort des Aufnahme-Weissabgleichs (R, G, G, B) in ColorData, in jeder Fassung mit sRAW.
        Private Const CanonAsShotWhiteBalanceWord As Integer = &H3F
        ''' SRawType im Verzeichnis der Rohdaten einer CR2: 1 Sensordaten, 4 verkleinerte RAW.
        Private Const CanonSRawTypeTag As Integer = &HC6C5
        Private Const CanonSRawTypeSmall As Integer = 4

        ''' <summary>Die Verstaerkung einer verkleinerten Canon-RAW aus ihrem Weisspunkt, in Stufen.</summary>
        Private NotInheritable Class CanonSmallRawInfo
            Public WriteTime As DateTime
            Public Known As Boolean
            Public LevelEv As Double
        End Class

        Private Shared ReadOnly _canonSmallRawByPath As New Concurrent.ConcurrentDictionary(Of String, CanonSmallRawInfo)(StringComparer.Ordinal)

        ''' <summary>Ist diese Datei eine verkleinerte Canon-RAW, deren Pegel die Kameratabelle kennt? Nur
        ''' dann zaehlt fuer sie die Fassung der Entwicklung (<see cref="HasDevelopmentVersion"/>).</summary>
        Public Shared Function IsCanonSmallRawWithLevels(path As String) As Boolean
            Return CanonSmallRawInfoOf(path).Known
        End Function

        ''' <summary>Die Verstaerkung aus dem Weisspunkt einer verkleinerten Canon-RAW in Stufen, 0 fuer jede
        ''' andere Datei.</summary>
        Public Shared Function CanonSmallRawLevelEv(path As String) As Double
            Return CanonSmallRawInfoOf(path).LevelEv
        End Function

        ''' <summary>Je Datei gemerkt, mit der Aenderungszeit, unter der es galt: gefragt wird bei jedem
        ''' Decode und fuer jede Kachel einer CR2, gelesen nur ihr Kopf.</summary>
        Private Shared Function CanonSmallRawInfoOf(path As String) As CanonSmallRawInfo
            Dim none As New CanonSmallRawInfo()
            If String.IsNullOrEmpty(path) OrElse Not path.EndsWith(".cr2", StringComparison.OrdinalIgnoreCase) Then Return none
            Try
                none.WriteTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return none
            End Try
            Dim remembered As CanonSmallRawInfo = Nothing
            If _canonSmallRawByPath.TryGetValue(path, remembered) AndAlso remembered.WriteTime = none.WriteTime Then Return remembered
            Dim result = none
            Try
                Dim camera = CanonColorData.ReadCr2RawType(path)
                If camera.SRawType = CanonSRawTypeSmall Then
                    Dim white = CameraBaselineTable.CanonSmallRawWhiteFor(camera.Make, camera.Model)
                    Dim gain = CanonSmallRawLevelEvFromWords(If(white > 0, CanonColorData.ReadColorData(path), Nothing), white,
                                                             CanonSmallRawMaximum(camera.Model, camera.Iso))
                    If gain.HasValue Then
                        result = New CanonSmallRawInfo With {.WriteTime = none.WriteTime, .Known = True, .LevelEv = gain.Value}
                    End If
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.CanonSmallRaw", ex)
                result = none
            End Try
            _canonSmallRawByPath(path) = result
            Return result
        End Function

        ''' <summary>Der Hoechstwert, mit dem die Daten entwickelt werden: LibRaws fester, oder der Tonumfang
        ''' aus levelOverrides, wenn die Kamera bei dieser ISO dort steht (EOS 40D bei ISO 100 und 200).
        ''' Die Eintraege sind an vollen RAW gemessen, TryApplyLevelOverride setzt sie aber auch hier;
        ''' das bleibt so, weil die Fassung 0 dieselben linearen Daten nimmt.</summary>
        Private Shared Function CanonSmallRawMaximum(model As String, iso As Integer) As Double
            Dim name = If(model, "")
            If name.StartsWith("Canon ", StringComparison.OrdinalIgnoreCase) Then name = name.Substring(6)
            Dim levels As (Black As Integer, Range As Integer, White As Integer) = Nothing
            If LevelOverrides.TryGetValue("Canon|" & name & "|" & iso.ToString(Globalization.CultureInfo.InvariantCulture), levels) AndAlso
               levels.Range > 0 Then Return levels.Range
            Return CanonSmallRawLibRawMaximum
        End Function

        ''' <summary>Wort der sRAW-Multiplikatoren (R, G, G, B) in ColorData nach der Laenge des Blocks, wie
        ''' LibRaw sie erkennt (metadata/canon.cpp, sRAW_WB); -1 bei jeder anderen.</summary>
        Private Shared Function CanonSmallRawMultiplierWord(wordCount As Integer) As Integer
            Select Case wordCount
                Case 674, 692, 702, 1250, 1251, 1337, 1338, 1346 : Return &H4E
                Case 1273, 1275 : Return &H62
                Case 1312, 1313, 1316, 1506 : Return &H7B
                Case 1353, 1560, 1592, 1602 : Return &H80
                Case Else : Return -1
            End Select
        End Function

        ''' <summary>Um wie viele Stufen LibRaw eine verkleinerte Canon-RAW zu dunkel (positiv) oder zu hell
        ''' hereingibt, aus ihrer ColorData und dem Weisspunkt des Modells; Nothing, wenn die Worte nicht
        ''' passen.
        '''
        ''' <para>DIE RECHNUNG. Ein Wert p der Datei kommt aus LibRaw als p * m / 1024 heraus, m der
        ''' Multiplikator des Kanals (auf den groessten skaliert), und nach dem Weissabgleich w als
        ''' p * m * w / (1024 * kleinstes w). Weiss ist in der Datei der Pegel des Modells, und der Kanal
        ''' mit dem kleinsten m * w soll dort genau 1 erreichen, die uebrigen mehr: so normiert auch das
        ''' Referenzprogramm (AsShotNeutral, groesster Wert 1). LibRaws Hoechstwert muesste also
        ''' Weiss * kleinstes (m * w) / (1024 * kleinstes w) sein; gesetzt ist 16383.</para></summary>
        Public Shared Function CanonSmallRawLevelEvFromWords(words As UShort(), white As Integer,
                                                             Optional libRawMaximum As Double = CanonSmallRawLibRawMaximum) As Double?
            If words Is Nothing OrElse white <= 0 Then Return Nothing
            Dim multiplierWord = CanonSmallRawMultiplierWord(words.Length)
            If multiplierWord < 0 Then Return Nothing
            Dim multipliers = CanonColorData.WhiteBalanceFromWords(words, multiplierWord)
            Dim whiteBalance = CanonColorData.WhiteBalanceFromWords(words, CanonAsShotWhiteBalanceWord)
            If multipliers Is Nothing OrElse whiteBalance Is Nothing Then Return Nothing
            Dim largest = Math.Max(multipliers(0), Math.Max(multipliers(1), multipliers(2)))
            Dim smallestBalance = Math.Min(whiteBalance(0), Math.Min(whiteBalance(1), whiteBalance(2)))
            Dim smallestProduct = Double.MaxValue
            For c = 0 To 2
                ' Wie LibRaw auf ganze Zahlen abgeschnitten.
                Dim scaled = Math.Floor(multipliers(c) * (largest / 1024.0))
                smallestProduct = Math.Min(smallestProduct, scaled * whiteBalance(c))
            Next
            Dim maximum = white * smallestProduct / (1024.0 * smallestBalance)
            If Not Double.IsFinite(maximum) OrElse maximum <= 0.0 Then Return Nothing
            Dim gain = Math.Log(libRawMaximum / maximum, 2.0)
            ' Mehr als drei Stufen ist kein Pegel mehr, sondern ein falsch gelesener Block.
            Return If(Math.Abs(gain) <= 3.0, gain, CType(Nothing, Double?))
        End Function

    End Class

End Namespace
