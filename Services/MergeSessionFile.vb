Imports System
Imports System.Buffers.Binary
Imports System.Collections.Generic
Imports System.IO
Imports System.IO.Compression
Imports System.Linq
Imports System.Text
Imports System.Text.Json
Imports System.Xml

Namespace Services

    ''' <summary>
    ''' Der Arbeitsstand der Arbeitsflaeche zum Zusammenfuegen, wie er im gespeicherten Ergebnis steht
    ''' (Plan ZUSAMMENFUEGEN.md, Stufe V5, Fahrplan Punkt 12): Quellen, Bezugsaufnahme, ausgeschlossene
    ''' Aufnahmen, Masken je Aufnahme (Bestandteile und fertiges Raster), Lage von Hand, Bereich fuer die
    ''' Ausrichtung, Einstellungen und die Pinselquellen. Damit oeffnet die Arbeitsflaeche das Ergebnis
    ''' spaeter wieder und macht dort weiter.
    '''
    ''' Jedes Feld darf fehlen; was fehlt, nimmt beim Wiederoeffnen den Wert ab Werk. Unbekannte Felder
    ''' einer neueren Fassung werden uebergangen. Aufzaehlungen stehen als Text, damit ein unbekannter
    ''' Wert nur diesen einen Wert kostet.
    ''' </summary>
    Public NotInheritable Class MergeSession
        ''' <summary>Die Fassung des Aufbaus (<see cref="MergeSessionFile.FormatVersion"/>).</summary>
        Public Property Version As Integer
        ''' <summary>"hdr" oder "stack".</summary>
        Public Property Kind As String = ""
        ''' <summary>Fertige Bilder (TIFF, JPEG, PNG) statt RAW; bei HDR also die Belichtungsverschmelzung.</summary>
        Public Property ImageSeries As Boolean
        Public Property ResultWidth As Integer
        Public Property ResultHeight As Integer
        ''' <summary>Stelle der Bezugsaufnahme in <see cref="Sources"/>, -1 ohne.</summary>
        Public Property Reference As Integer = -1
        Public Property Sources As New List(Of MergeSessionSource)()
        ''' <summary>Name aus <see cref="FocusBlendMethod"/>.</summary>
        Public Property Blend As String = ""
        ''' <summary>Name aus <see cref="MergeGhostLevel"/>.</summary>
        Public Property GhostLevel As String = ""
        ''' <summary>Stelle des Basisbilds fuer bewegte Bereiche in <see cref="Sources"/>, -1: die Bezugsaufnahme.</summary>
        Public Property GhostBase As Integer = -1
        ''' <summary>Art des Entrauschens mit Modell (aus, automatisch, fest), leer ohne Angabe.</summary>
        Public Property DenoiseMode As String = ""
        Public Property DenoiseStrength As Integer?
        Public Property DenoiseGrain As Integer?
        Public Property HaloProtection As Boolean?
        Public Property SmoothFeaturelessPercent As Double?
        Public Property AutoStartRecipe As Boolean?
        Public Property CropToCommon As Boolean?
        ''' <summary>Der nachgestellte Zuschnitt in Anteilen des Ergebnisses, Nothing: der gemeinsame Bereich.</summary>
        Public Property Crop As MergeSessionRect
        ''' <summary>Der Bereich fuer die Ausrichtung in Anteilen der Bezugsaufnahme, Nothing: das ganze Bild.</summary>
        Public Property AlignmentRegion As MergeSessionRect
        ''' <summary>Fruehere Ergebnisse, aus denen ins gespeicherte gemalt wurde, mit ihrer Maske.</summary>
        Public Property BrushSources As New List(Of MergeSessionBrushSource)()
        ''' <summary>Die Herkunfts- bzw. Gewichtskarte des Laufs samt gemalten Flaechen (ab Fassung 2),
        ''' Nothing ohne.</summary>
        Public Property OriginMap As MergeSessionOriginMap
        ''' <summary>Die gefundenen Abbildungen des Laufs (ab Fassung 2), Nothing ohne.</summary>
        Public Property Alignments As MergeSessionAlignments
    End Class

    ''' <summary>Eine Quelle des Arbeitsstands: wo sie lag, woran sie wiederzuerkennen ist, ob sie
    ''' mitgerechnet wurde, ihre Lage von Hand und ihre Maske.</summary>
    Public NotInheritable Class MergeSessionSource
        ''' <summary>Der volle Pfad beim Speichern.</summary>
        Public Property Path As String = ""
        ''' <summary>Der Pfad relativ zum Ordner des Ergebnisses, damit ein gemeinsam verschobener Ordner
        ''' seine Quellen wiederfindet.</summary>
        Public Property RelativePath As String = ""
        Public Property Length As Long
        ''' <summary>Aenderungszeit (UTC, Format "O"), leer ohne Angabe.</summary>
        Public Property WriteUtc As String = ""
        Public Property Included As Boolean = True
        Public Property OffsetX As Double
        Public Property OffsetY As Double
        Public Property Mask As MergeSessionMask
    End Class

    ''' <summary>Eine Maske je Aufnahme: Wirkung, Staerke, das fertige Raster (immer, damit eine fehlende
    ''' Quelle nie eine Maske kostet) und die Bestandteile der Editor-Maske (wenn es sie gibt).</summary>
    Public NotInheritable Class MergeSessionMask
        ''' <summary>Name aus <see cref="MergeMaskEffect"/>.</summary>
        Public Property Effect As String = ""
        Public Property Strength As Double = 1.0
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Ein Byte je Punkt (0 bis 255), gepackt und als Base64.</summary>
        Public Property Raster As String = ""
        ''' <summary>Die Editor-Maske mit Bestandteilen als JSON (<see cref="FpxService.SerializeMask"/>), leer ohne.</summary>
        Public Property Shape As String = ""
    End Class

    ''' <summary>Ein frueheres Ergebnis als Pinselquelle: sein Name in der Sitzung und seine Maske.</summary>
    Public NotInheritable Class MergeSessionBrushSource
        Public Property Title As String = ""
        Public Property Mask As MergeSessionMask
    End Class

    ''' <summary>Die Karte eines Laufs (<see cref="MergeOriginMap"/>): je Zelle die Nummer der Aufnahme,
    ''' Bewegung und gemalte Flaeche, je ein Byte gepackt und als Base64. Die Nummern zaehlen in
    ''' <see cref="MapSources"/>, das die Stelle jeder Nummer in <see cref="MergeSession.Sources"/> nennt.</summary>
    Public NotInheritable Class MergeSessionOriginMap
        Public Property SourceWidth As Integer
        Public Property SourceHeight As Integer
        Public Property CellSize As Integer
        Public Property MapSources As New List(Of Integer)()
        Public Property Origin As String = ""
        Public Property Ghost As String = ""
        Public Property Painted As String = ""
        ''' <summary>Fokusstapel (Fassung 3): je Nummer der Karte das mittlere Gewicht je Feld der
        ''' Auswertung als Logarithmus zur Basis 2 mal 256 in Int16 (kleinster Wert: kein Gewicht), gepackt;
        ''' leer ohne.</summary>
        Public Property Sharpness As String = ""
    End Class

    ''' <summary>Die gefundenen Abbildungen eines vollen Laufs, damit nach dem Wiederoeffnen Vorschau,
    ''' Ausschliessen, Ebenen und Differenz ohne neuen Lauf gehen. Gelten nur fuer unveraenderte Quellen,
    ''' dieselbe Bezugsaufnahme und den Bereich, mit dem sie gefunden wurden.</summary>
    Public NotInheritable Class MergeSessionAlignments
        ''' <summary>Stelle der Bezugsaufnahme des Laufs in <see cref="MergeSession.Sources"/>.</summary>
        Public Property Reference As Integer = -1
        ''' <summary>Breite und Hoehe des Ergebnisses dieses Laufs.</summary>
        Public Property Width As Integer
        Public Property Height As Integer
        ''' <summary>Der Bereich fuer die Ausrichtung, mit dem sie gefunden wurden; Nothing: das ganze Bild.</summary>
        Public Property Region As MergeSessionRect
        ''' <summary>Das groesste Rechteck, das jede Aufnahme deckt, in Punkten; Nothing ohne.</summary>
        Public Property CommonRect As MergeSessionRect
        Public Property CommonAreaFraction As Double = 1.0
        Public Property FailedAlignments As Integer
        Public Property Frames As New List(Of MergeSessionFrameAlignment)()
    End Class

    ''' <summary>Die Abbildung einer Aufnahme. Felder, die nur eine Art kennt, fehlen bei der anderen;
    ''' Werte ohne Angabe (NaN) fehlen ebenfalls.</summary>
    Public NotInheritable Class MergeSessionFrameAlignment
        ''' <summary>Stelle in <see cref="MergeSession.Sources"/>.</summary>
        Public Property Source As Integer = -1
        ''' <summary>Name aus <see cref="AlignmentModel"/>.</summary>
        Public Property Model As String = ""
        Public Property Transform As Double()
        Public Property AlignmentFailed As Boolean
        Public Property ByFeatures As Boolean
        ''' <summary>Gefunden an entrauschten Aufnahmen; Nothing in Dateien, die das noch nicht vermerken
        ''' (gilt dann als nein, ein Lauf mit Entrauschen sucht neu).</summary>
        Public Property Denoised As Boolean?
        Public Property GhostFraction As Double
        ' HDR
        Public Property Factor As Double?
        Public Property ExifFactor As Double?
        Public Property MeasuredFactor As Double?
        Public Property FactorSamples As Integer?
        Public Property ShiftX As Integer?
        Public Property ShiftY As Integer?
        Public Property ShiftTrusted As Boolean?
        Public Property ResidualX As Double?
        Public Property ResidualY As Double?
        Public Property Warped As Boolean?
        Public Property CornerShift As Double?
        ' Fokusstapel
        ''' <summary>Stelle der Nachbarin, gegen die ausgerichtet wurde, -1 ohne.</summary>
        Public Property Previous As Integer = -1
        Public Property PairTransform As Double()
        Public Property Scale As Double?
        Public Property Brightness As Double?
        Public Property AlignmentReused As Boolean?
        Public Property Field As MergeSessionField
    End Class

    ''' <summary>Die oertliche Nachausrichtung einer Aufnahme (<see cref="AlignmentField"/>).</summary>
    Public NotInheritable Class MergeSessionField
        Public Property Columns As Integer
        Public Property Rows As Integer
        Public Property OriginX As Double
        Public Property OriginY As Double
        Public Property StepSize As Double
        Public Property Unit As Double
        ''' <summary>Je Knoten zwei Int16 (Little Endian), gepackt und als Base64.</summary>
        Public Property Values As String = ""
    End Class

    ''' <summary>Ein Rechteck in Anteilen (0 bis 1).</summary>
    Public NotInheritable Class MergeSessionRect
        Public Property Left As Double
        Public Property Top As Double
        Public Property Right As Double
        Public Property Bottom As Double
    End Class

    ''' <summary>Was das Lesen des Arbeitsstands ergab.</summary>
    Public Enum MergeSessionReadStatus
        ''' <summary>Die Datei traegt keinen Arbeitsstand (oder ist kein TIFF/DNG).</summary>
        Absent = 0
        ''' <summary>Gelesen; einzelne Teile koennen trotzdem in <see cref="MergeSessionReadResult.Problems"/> stehen.</summary>
        Ok = 1
        ''' <summary>Die Marke ist da, der Inhalt aber nicht lesbar.</summary>
        Corrupt = 2
    End Enum

    Public NotInheritable Class MergeSessionReadResult
        Public Property Status As MergeSessionReadStatus
        Public Property Session As MergeSession
        ''' <summary>Eine neuere Fassung hat geschrieben; was diese nicht kennt, fehlt.</summary>
        Public Property IsNewerVersion As Boolean
        ''' <summary>Was nicht lesbar war, fuer die Meldung (Englisch, nur fuers Protokoll).</summary>
        Public Property Problems As New List(Of String)()
    End Class

    ''' <summary>Wie es um eine Quelle beim Wiederoeffnen steht.</summary>
    Public Enum MergeSourceState
        ''' <summary>Am gespeicherten Ort, Groesse und Zeit wie beim Speichern.</summary>
        Present = 0
        ''' <summary>Gefunden ueber den relativen Pfad oder den Namen neben dem Ergebnis.</summary>
        Moved = 1
        ''' <summary>Da, aber Groesse oder Zeit stimmen nicht mehr.</summary>
        Changed = 2
        Missing = 3
    End Enum

    Public NotInheritable Class MergeSourceStatus
        Public Property Source As MergeSessionSource
        Public Property State As MergeSourceState
        ''' <summary>Wo sie jetzt liegt, leer wenn sie fehlt.</summary>
        Public Property FoundPath As String = ""
    End Class

    ''' <summary>
    ''' Schreibt und liest den Arbeitsstand (<see cref="MergeSession"/>) im XMP eines Ergebnisses der
    ''' Arbeitsflaeche: lineare DNG aus RAW und TIFF mit 16 Bit aus fertigen Bildern.
    '''
    ''' DIE MARKE: eine eigene rdf:Description im Namensraum <see cref="OwnNamespace"/> mit Fassung und
    ''' Art als Attribut und dem Arbeitsstand als Element (JSON, gepackt, Base64; die Raster der Masken
    ''' machen ihn gross, so bleibt das XMP klein und frei von Zeichen, die maskiert werden muessten).
    ''' Ein vorhandenes XMP (bei der DNG das Herkunftsfeld) bleibt, ein alter Arbeitsstand wird ersetzt.
    '''
    ''' DAS SCHREIBEN geschieht beim Kopieren des gerechneten Ergebnisses ans Ziel, also im selben
    ''' atomaren Schreiben wie die Datei selbst (<see cref="CopyWithSession"/>): die Datei wird
    ''' unveraendert kopiert, dahinter kommen das neue XMP und ein neues erstes Verzeichnis mit dem
    ''' Feld 700, und der Kopf zeigt auf dieses. Alle uebrigen Verweise bleiben gueltig, weil nichts
    ''' verschoben wird. Nur klassisches TIFF (beide Bytefolgen); anderes schreibt keinen Arbeitsstand.
    '''
    ''' DAS LESEN nimmt das Feld 700 des ersten Verzeichnisses selbst, ohne den allgemeinen Leser der
    ''' Metadaten, und wirft nie: kaputte Teile stehen im Ergebnis.
    ''' </summary>
    Public NotInheritable Class MergeSessionFile

        Private Sub New()
        End Sub

        ''' <summary>Der Namensraum der Marke; aufgerufen wird die Adresse nie.</summary>
        Public Const OwnNamespace As String = "https://github.com/Bitpainter75/FerrumPix/ns/merge/1.0/"

        ''' <summary>Die Fassung, die diese Anwendung schreibt. 2: dazu Karte und gefundene Abbildungen;
        ''' Fassung 1 ohne beides oeffnet weiter (dann ohne Karte, Ausrichtung erst nach neuem Lauf).
        ''' 3: dazu beim Fokusstapel die Schaerfe je Feld der Auswertung; ohne sie keine Luecken.</summary>
        Public Const FormatVersion As Integer = 3

        Private Const Prefix As String = "fpmerge"
        Private Const RdfNamespace As String = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
        Private Const TagXmp As Integer = 700
        ''' <summary>Hoechstens so viele Eintraege im ersten Verzeichnis; mehr ist keine Datei von uns.</summary>
        Private Const MaxEntries As Integer = 4096
        ''' <summary>Hoechstens so gross darf ein XMP sein, das gelesen wird.</summary>
        Private Const MaxXmpBytes As Long = 512L * 1024 * 1024

        Private Shared ReadOnly JsonOptions As New JsonSerializerOptions With {
            .PropertyNameCaseInsensitive = True,
            .WriteIndented = False
        }

        ' ── Arbeitsstand als Text ──────────────────────────────────────────────

        ''' <summary>Der Arbeitsstand als JSON, gepackt und in Base64.</summary>
        Public Shared Function Encode(session As MergeSession) As String
            Dim json = JsonSerializer.SerializeToUtf8Bytes(session, JsonOptions)
            Using buffer As New MemoryStream()
                Using zip As New GZipStream(buffer, CompressionLevel.Optimal, leaveOpen:=True)
                    zip.Write(json, 0, json.Length)
                End Using
                Return Convert.ToBase64String(buffer.GetBuffer(), 0, CInt(buffer.Length))
            End Using
        End Function

        ''' <summary>Gegenstueck zu <see cref="Encode"/>. Wirft bei kaputtem Inhalt (FormatException,
        ''' InvalidDataException, JsonException).</summary>
        Public Shared Function Decode(text As String) As MergeSession
            Dim packed = Convert.FromBase64String(If(text, "").Trim())
            Using input As New MemoryStream(packed)
                Using zip As New GZipStream(input, CompressionMode.Decompress)
                    Using plain As New MemoryStream()
                        CopyLimited(zip, plain, MaxXmpBytes)
                        Dim session = JsonSerializer.Deserialize(Of MergeSession)(plain.ToArray(), JsonOptions)
                        If session Is Nothing Then Throw New InvalidDataException("empty session")
                        Return session
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Entpackt hoechstens <paramref name="limit"/> Byte. Der Arbeitsstand ist ausgepackt kaum
        ''' groesser als sein XMP, denn seine Raster sind schon gepackt; mehr ist eine beschaedigte Datei.</summary>
        Private Shared Sub CopyLimited(source As Stream, target As Stream, limit As Long)
            Dim buffer(81919) As Byte
            Dim total = 0L
            Do
                Dim read = source.Read(buffer, 0, buffer.Length)
                If read <= 0 Then Return
                total += read
                If total > limit Then Throw New InvalidDataException("session size")
                target.Write(buffer, 0, read)
            Loop
        End Sub

        ' ── Masken ─────────────────────────────────────────────────────────────

        ''' <summary>Eine Maske je Aufnahme fuer den Arbeitsstand; Nothing ohne Raster.</summary>
        Public Shared Function MaskToData(mask As MergeShotMask, effect As MergeMaskEffect, strength As Double,
                                          shape As ImageMask) As MergeSessionMask
            If mask Is Nothing OrElse mask.Values Is Nothing OrElse mask.Width <= 0 OrElse mask.Height <= 0 Then Return Nothing
            If mask.Values.Length <> mask.Width * mask.Height Then Return Nothing
            Dim bytes(mask.Values.Length - 1) As Byte
            For i = 0 To bytes.Length - 1
                Dim v = mask.Values(i)
                bytes(i) = If(Single.IsFinite(v), CByte(Math.Round(Math.Max(0.0F, Math.Min(1.0F, v)) * 255.0F)), CByte(0))
            Next
            Dim raster = PackBytes(bytes)
            Return New MergeSessionMask With {
                .Effect = effect.ToString(), .Strength = If(Double.IsFinite(strength), Math.Max(0.0, Math.Min(1.0, strength)), 1.0),
                .Width = mask.Width, .Height = mask.Height, .Raster = raster,
                .Shape = If(shape Is Nothing, "", FpxService.SerializeMask(shape))}
        End Function

        ''' <summary>So viele Punkte darf das Raster einer gespeicherten Maske haben. Gemalt wird mit 512 Punkten an
        ''' der langen Seite; gepackt ist ein riesiges, leeres Raster winzig und fuellte erst beim Oeffnen den Speicher.</summary>
        Private Const MaxMaskCells As Long = 2048L * 2048

        ''' <summary>Das fertige Raster einer gespeicherten Maske mit Wirkung und Staerke. Wirft
        ''' InvalidDataException, wenn es nicht zu seinen Massen passt oder nicht lesbar ist.</summary>
        Public Shared Function MaskRasterFromData(data As MergeSessionMask) As MergeShotMask
            If data Is Nothing Then Throw New InvalidDataException("no mask")
            If data.Width <= 0 OrElse data.Height <= 0 OrElse CLng(data.Width) * data.Height > MaxMaskCells Then
                Throw New InvalidDataException("mask size")
            End If
            Dim count = data.Width * data.Height
            Dim bytes = UnpackBytes(data.Raster, count)
            Dim values(count - 1) As Single
            For i = 0 To count - 1
                values(i) = bytes(i) / 255.0F
            Next
            Dim effect As MergeMaskEffect
            If Not [Enum].TryParse(If(data.Effect, ""), effect) OrElse Not [Enum].IsDefined(effect) Then effect = MergeMaskEffect.Prefer
            Dim strength = If(Double.IsFinite(data.Strength), Math.Max(0.0, Math.Min(1.0, data.Strength)), 1.0)
            Return New MergeShotMask With {.Width = data.Width, .Height = data.Height, .Values = values,
                                           .Effect = effect, .Strength = strength}
        End Function

        ''' <summary>Die Bestandteile einer gespeicherten Maske, Nothing ohne. Wirft bei kaputtem JSON.</summary>
        Public Shared Function MaskShapeFromData(data As MergeSessionMask) As ImageMask
            If data Is Nothing OrElse String.IsNullOrWhiteSpace(data.Shape) Then Return Nothing
            Return FpxService.DeserializeMask(data.Shape)
        End Function

        ''' <summary>Bytes gepackt (gzip) und als Base64, fuer Masken und Karte.</summary>
        Friend Shared Function PackBytes(bytes As Byte()) As String
            Using buffer As New MemoryStream()
                Using zip As New GZipStream(buffer, CompressionLevel.Optimal, leaveOpen:=True)
                    zip.Write(bytes, 0, bytes.Length)
                End Using
                Return Convert.ToBase64String(buffer.GetBuffer(), 0, CInt(buffer.Length))
            End Using
        End Function

        ''' <summary>Gegenstueck zu <see cref="PackBytes"/> fuer genau <paramref name="count"/> Bytes. Wirft
        ''' InvalidDataException bei anderer Laenge oder unlesbarem Inhalt.</summary>
        Friend Shared Function UnpackBytes(text As String, count As Integer) As Byte()
            Dim bytes(count - 1) As Byte
            Try
                Using input As New MemoryStream(Convert.FromBase64String(If(text, "").Trim()))
                    Using zip As New GZipStream(input, CompressionMode.Decompress)
                        Dim read = 0
                        While read < count
                            Dim n = zip.Read(bytes, read, count - read)
                            If n <= 0 Then Exit While
                            read += n
                        End While
                        If read <> count OrElse zip.ReadByte() <> -1 Then Throw New InvalidDataException("raster length")
                    End Using
                End Using
            Catch ex As FormatException
                Throw New InvalidDataException("raster base64", ex)
            End Try
            Return bytes
        End Function

        ' ── Karte und gefundene Abbildungen (Fassung 2) ───────────────────────

        ''' <summary>Die Karte fuer den Arbeitsstand; <paramref name="mapSources"/> nennt je Nummer der
        ''' Karte die Stelle der Quelle. Nothing ohne Karte.</summary>
        Public Shared Function OriginMapToData(map As MergeOriginMap, mapSources As IEnumerable(Of Integer)) As MergeSessionOriginMap
            If map Is Nothing OrElse mapSources Is Nothing Then Return Nothing
            Dim sources = mapSources.ToList()
            Return New MergeSessionOriginMap With {
                .SourceWidth = map.SourceWidth, .SourceHeight = map.SourceHeight, .CellSize = map.CellSize,
                .MapSources = sources, .Origin = PackBytes(map.Origin),
                .Ghost = If(map.HasGhosts, PackBytes(map.Ghost), ""), .Painted = If(map.HasPainted, PackBytes(map.Painted), ""),
                .Sharpness = If(map.HasSharpness, PackBytes(SharpnessBytes(map, sources.Count)), "")}
        End Function

        ''' <summary>Hoechstens so gross wird die Schaerfe je Feld ausgepackt; 254 Aufnahmen mit einem Gigapixel
        ''' brauchen halb so viel.</summary>
        Private Const MaxSharpnessBytes As Long = 256L * 1024 * 1024

        ''' <summary>Kleinster Wert der gespeicherten Schaerfe: kein Gewicht (0).</summary>
        Private Const NoSharpness As Short = Short.MinValue

        ''' <summary>Die Schaerfe je Feld aller <paramref name="count"/> Nummern der Karte als Bytes
        ''' (<see cref="MergeSessionOriginMap.Sharpness"/>, Int16 in Little Endian).</summary>
        Private Shared Function SharpnessBytes(map As MergeOriginMap, count As Integer) As Byte()
            Dim blocks = map.AnalysisWidth * map.AnalysisHeight
            Dim bytes(count * blocks * 2 - 1) As Byte
            For k = 0 To count - 1
                Dim values = map.BlockSharpness(k)
                For b = 0 To blocks - 1
                    Dim v = If(values Is Nothing, 0.0F, values(b))
                    Dim code = If(v > 0.0F AndAlso Single.IsFinite(v),
                                  CShort(Math.Max(NoSharpness + 1, Math.Min(Short.MaxValue, Math.Round(Math.Log2(v) * 256.0)))),
                                  NoSharpness)
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan((k * blocks + b) * 2, 2), code)
                Next
            Next
            Return bytes
        End Function

        ''' <summary>Die gespeicherte Karte; Nothing ohne oder wenn sie nicht lesbar ist oder nicht zu ihren
        ''' Massen passt. Mit <paramref name="withSharpness"/> dazu die Schaerfe je Feld (Fassung 3), wenn sie
        ''' lesbar ist und passt; sonst bleibt die Karte ohne (keine Auswertung je Feld).</summary>
        Public Shared Function OriginMapFromData(data As MergeSessionOriginMap, Optional withSharpness As Boolean = True) As MergeOriginMap
            If data Is Nothing OrElse data.SourceWidth <= 0 OrElse data.SourceHeight <= 0 OrElse data.CellSize <= 0 Then Return Nothing
            ' Eine beschaedigte Datei kann Masse nahe Integer.MaxValue nennen; die Summen hier und in der Karte liefen ueber.
            If CLng(Math.Max(data.SourceWidth, data.SourceHeight)) + data.CellSize > Integer.MaxValue Then Return Nothing
            Dim cells = CLng((data.SourceWidth + data.CellSize - 1) \ data.CellSize) * ((data.SourceHeight + data.CellSize - 1) \ data.CellSize)
            If cells > CLng(MergeOriginMap.MaxLongSide) * MergeOriginMap.MaxLongSide Then Return Nothing
            Try
                Dim count = CInt(cells)
                Dim origin = UnpackBytes(data.Origin, count)
                Dim ghost = If(String.IsNullOrWhiteSpace(data.Ghost), Nothing, UnpackBytes(data.Ghost, count))
                Dim painted = If(String.IsNullOrWhiteSpace(data.Painted), Nothing, UnpackBytes(data.Painted, count))
                Dim map = MergeOriginMap.Restore(data.SourceWidth, data.SourceHeight, data.CellSize, origin, ghost, painted)
                If map IsNot Nothing AndAlso withSharpness Then RestoreSharpness(map, data)
                Return map
            Catch ex As InvalidDataException
                Return Nothing
            End Try
        End Function

        ''' <summary>Setzt die gespeicherte Schaerfe je Feld in die Karte; eine unlesbare oder unpassende
        ''' laesst die Karte ohne.</summary>
        Private Shared Sub RestoreSharpness(map As MergeOriginMap, data As MergeSessionOriginMap)
            Dim count = If(data.MapSources?.Count, 0)
            If String.IsNullOrWhiteSpace(data.Sharpness) OrElse count <= 0 OrElse count >= MergeOriginMap.NoSource Then Return
            ' Die Zahl der Felder folgt aus den Massen der Quelle, die eine beschaedigte Datei beliebig gross nennt.
            If CLng(map.AnalysisWidth) * map.AnalysisHeight * count * 2 > MaxSharpnessBytes Then Return
            Dim blocks = map.AnalysisWidth * map.AnalysisHeight
            Dim bytes As Byte()
            Try
                bytes = UnpackBytes(data.Sharpness, count * blocks * 2)
            Catch ex As InvalidDataException
                Return
            End Try
            For k = 0 To count - 1
                Dim values(blocks - 1) As Single
                For b = 0 To blocks - 1
                    Dim code = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((k * blocks + b) * 2, 2))
                    values(b) = If(code = NoSharpness, 0.0F, CSng(Math.Pow(2.0, code / 256.0)))
                Next
                map.RestoreBlockSharpness(k, values)
            Next
        End Sub

        Private Shared Function Finite(value As Double) As Double?
            Return If(Double.IsFinite(value), value, CType(Nothing, Double?))
        End Function

        ''' <summary>Eine HDR-Abbildung fuer den Arbeitsstand.</summary>
        Public Shared Function HdrFrameToData(report As HdrFrameReport, source As Integer) As MergeSessionFrameAlignment
            Return New MergeSessionFrameAlignment With {
                .Source = source, .Model = report.Model.ToString(), .Transform = report.Transform?.ToArray(),
                .AlignmentFailed = report.AlignmentFailed, .ByFeatures = report.ByFeatures, .Denoised = report.FoundDenoised, .GhostFraction = report.GhostFraction,
                .Factor = Finite(report.Factor), .ExifFactor = Finite(report.ExifFactor), .MeasuredFactor = Finite(report.MeasuredFactor),
                .FactorSamples = report.FactorSamples, .ShiftX = report.ShiftX, .ShiftY = report.ShiftY, .ShiftTrusted = report.ShiftTrusted,
                .ResidualX = Finite(report.ResidualX), .ResidualY = Finite(report.ResidualY), .Warped = report.Warped,
                .CornerShift = Finite(report.CornerShift)}
        End Function

        ''' <summary>Gegenstueck zu <see cref="HdrFrameToData"/>; Nothing bei einer Abbildung, die nicht
        ''' 3 x 3 endliche Werte hat.</summary>
        Public Shared Function HdrFrameFromData(data As MergeSessionFrameAlignment, path As String, offset As MergeAlignmentOffset) As HdrFrameReport
            If data Is Nothing OrElse Not ValidTransform(data.Transform, allowNothing:=True) Then Return Nothing
            Return New HdrFrameReport With {
                .Path = path, .Model = ParseModel(data.Model), .Transform = data.Transform?.ToArray(),
                .AlignmentFailed = data.AlignmentFailed, .ByFeatures = data.ByFeatures, .FoundDenoised = If(data.Denoised, False), .GhostFraction = data.GhostFraction,
                .Factor = If(data.Factor, 1.0), .ExifFactor = If(data.ExifFactor, Double.NaN), .MeasuredFactor = If(data.MeasuredFactor, Double.NaN),
                .FactorSamples = If(data.FactorSamples, 0), .ShiftX = If(data.ShiftX, 0), .ShiftY = If(data.ShiftY, 0),
                .ShiftTrusted = If(data.ShiftTrusted, False), .ResidualX = If(data.ResidualX, Double.NaN), .ResidualY = If(data.ResidualY, Double.NaN),
                .Warped = If(data.Warped, False), .CornerShift = If(data.CornerShift, 0.0), .AlignmentOffset = offset}
        End Function

        ''' <summary>Eine Abbildung des Fokusstapels fuer den Arbeitsstand.</summary>
        Public Shared Function StackFrameToData(report As FocusStackFrameReport, source As Integer, previous As Integer) As MergeSessionFrameAlignment
            Return New MergeSessionFrameAlignment With {
                .Source = source, .Previous = previous, .Model = report.Model.ToString(), .Transform = report.Transform?.ToArray(),
                .PairTransform = report.PairTransform?.ToArray(), .AlignmentFailed = report.AlignmentFailed, .ByFeatures = report.ByFeatures, .Denoised = report.FoundDenoised,
                .GhostFraction = report.GhostFraction, .Scale = Finite(report.Scale), .Brightness = Finite(report.Brightness),
                .AlignmentReused = report.AlignmentReused, .Field = FieldToData(report.Field)}
        End Function

        ''' <summary>Gegenstueck zu <see cref="StackFrameToData"/>; Nothing bei unbrauchbarer Abbildung.</summary>
        Public Shared Function StackFrameFromData(data As MergeSessionFrameAlignment, path As String, previousPath As String,
                                                  offset As MergeAlignmentOffset) As FocusStackFrameReport
            If data Is Nothing OrElse Not ValidTransform(data.Transform, allowNothing:=False) OrElse
               Not ValidTransform(data.PairTransform, allowNothing:=True) Then Return Nothing
            Return New FocusStackFrameReport With {
                .Path = path, .PreviousPath = If(previousPath, ""), .Model = ParseModel(data.Model), .Transform = data.Transform.ToArray(),
                .PairTransform = data.PairTransform?.ToArray(), .AlignmentFailed = data.AlignmentFailed, .ByFeatures = data.ByFeatures, .FoundDenoised = If(data.Denoised, False),
                .GhostFraction = data.GhostFraction, .Scale = If(data.Scale, 1.0), .Brightness = If(data.Brightness, 1.0),
                .AlignmentReused = If(data.AlignmentReused, False), .Field = FieldFromData(data.Field), .AlignmentOffset = offset}
        End Function

        ''' <summary>Das Feld fuer den Arbeitsstand, Nothing ohne.</summary>
        Private Shared Function FieldToData(field As AlignmentField) As MergeSessionField
            If field Is Nothing Then Return Nothing
            Dim bytes(field.Values.Length * 2 - 1) As Byte
            For i = 0 To field.Values.Length - 1
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), field.Values(i))
            Next
            Return New MergeSessionField With {
                .Columns = field.Columns, .Rows = field.Rows, .OriginX = field.OriginX, .OriginY = field.OriginY,
                .StepSize = field.StepSize, .Unit = field.Unit, .Values = PackBytes(bytes)}
        End Function

        ''' <summary>Gegenstueck zu <see cref="FieldToData"/>; Nothing ohne oder wenn es nicht lesbar ist
        ''' (dann gilt die globale Abbildung).</summary>
        Private Shared Function FieldFromData(data As MergeSessionField) As AlignmentField
            If data Is Nothing OrElse data.Columns < 2 OrElse data.Rows < 2 OrElse data.Columns > 4096 OrElse data.Rows > 4096 OrElse
               Not (Double.IsFinite(data.OriginX) AndAlso Double.IsFinite(data.OriginY) AndAlso Double.IsFinite(data.Unit) AndAlso
                    Double.IsFinite(data.StepSize) AndAlso data.StepSize > 0.0) Then Return Nothing
            Try
                Dim count = data.Columns * data.Rows * 2
                Dim bytes = UnpackBytes(data.Values, count * 2)
                Dim values(count - 1) As Short
                For i = 0 To count - 1
                    values(i) = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2, 2))
                Next
                Return New AlignmentField(data.Columns, data.Rows, data.OriginX, data.OriginY, data.StepSize, data.Unit, values)
            Catch ex As Exception
                DiagnosticLogService.LogException("Merge.SessionField", ex)
                Return Nothing
            End Try
        End Function

        Private Shared Function ValidTransform(values As Double(), allowNothing As Boolean) As Boolean
            If values Is Nothing Then Return allowNothing
            Return values.Length = 9 AndAlso values.All(Function(v) Double.IsFinite(v))
        End Function

        Private Shared Function ParseModel(text As String) As AlignmentModel
            Dim model As AlignmentModel
            If [Enum].TryParse(If(text, ""), model) AndAlso [Enum].IsDefined(model) Then Return model
            Return AlignmentModel.Identity
        End Function

        ' ── Quellen ────────────────────────────────────────────────────────────

        ''' <summary>Die Angaben einer Quelle zum Wiedererkennen, relativ zum Ordner des Ergebnisses.</summary>
        Public Shared Function DescribeSource(path As String, resultPath As String) As MergeSessionSource
            Dim source As New MergeSessionSource With {.Path = If(path, "")}
            Try
                Dim folder = IO.Path.GetDirectoryName(If(resultPath, ""))
                If Not String.IsNullOrEmpty(folder) AndAlso Not String.IsNullOrEmpty(path) Then
                    source.RelativePath = IO.Path.GetRelativePath(folder, path)
                End If
                Dim stamp = FileStamp.Read(path)
                If stamp IsNot Nothing AndAlso stamp.Exists Then
                    source.Length = stamp.Length
                    source.WriteUtc = stamp.WriteUtc.ToString("O", Globalization.CultureInfo.InvariantCulture)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSession.DescribeSource", ex)
            End Try
            Return source
        End Function

        ''' <summary>Sucht jede Quelle: zuerst am gespeicherten Ort, dann ueber den relativen Pfad vom
        ''' Ergebnis aus, dann mit gleichem Namen und gleicher Groesse im Ordner des Ergebnisses. Fehlt
        ''' sie ueberall, steht sie als fehlend da; still uebergangen wird keine.</summary>
        Public Shared Function ResolveSources(session As MergeSession, resultPath As String) As List(Of MergeSourceStatus)
            Dim result As New List(Of MergeSourceStatus)()
            If session?.Sources Is Nothing Then Return result
            Dim folder = ""
            Try
                folder = If(IO.Path.GetDirectoryName(If(resultPath, "")), "")
            Catch
                folder = ""
            End Try
            For Each source In session.Sources
                Dim status As New MergeSourceStatus With {.Source = source, .State = MergeSourceState.Missing}
                If source IsNot Nothing Then
                    Dim candidates As New List(Of (Path As String, Moved As Boolean))()
                    If Not String.IsNullOrWhiteSpace(source.Path) Then candidates.Add((source.Path, False))
                    If folder.Length > 0 AndAlso Not String.IsNullOrWhiteSpace(source.RelativePath) Then
                        candidates.Add((SafeCombine(folder, source.RelativePath), True))
                    End If
                    Dim name = SafeFileName(source.Path)
                    If folder.Length > 0 AndAlso name.Length > 0 Then candidates.Add((IO.Path.Combine(folder, name), True))
                    For Each candidate In candidates
                        If String.IsNullOrEmpty(candidate.Path) OrElse Not File.Exists(candidate.Path) Then Continue For
                        Dim same = SameStamp(source, candidate.Path)
                        ' Ueber den Namen allein nur mit passender Groesse: sonst waere es eine andere Datei.
                        If candidate.Moved AndAlso source.Length > 0 AndAlso Not SameLength(source, candidate.Path) Then Continue For
                        ' Zwei gleichnamige Quellen aus verschiedenen Ordnern duerfen nicht dieselbe Datei bekommen.
                        Dim fullPath = IO.Path.GetFullPath(candidate.Path)
                        If candidate.Moved AndAlso result.Any(Function(r) String.Equals(r.FoundPath, fullPath, StringComparison.Ordinal)) Then Continue For
                        status.FoundPath = fullPath
                        status.State = If(Not same, MergeSourceState.Changed, If(candidate.Moved AndAlso
                                          Not String.Equals(status.FoundPath, source.Path, StringComparison.Ordinal),
                                          MergeSourceState.Moved, MergeSourceState.Present))
                        Exit For
                    Next
                End If
                result.Add(status)
            Next
            Return result
        End Function

        Private Shared Function SafeCombine(folder As String, relative As String) As String
            Try
                Return IO.Path.GetFullPath(IO.Path.Combine(folder, relative))
            Catch
                Return ""
            End Try
        End Function

        Private Shared Function SafeFileName(path As String) As String
            Try
                Return If(IO.Path.GetFileName(If(path, "")), "")
            Catch
                Return ""
            End Try
        End Function

        Private Shared Function SameLength(source As MergeSessionSource, path As String) As Boolean
            Dim stamp = FileStamp.Read(path)
            Return stamp IsNot Nothing AndAlso stamp.Exists AndAlso stamp.Length = source.Length
        End Function

        ''' <summary>Groesse und Zeit wie gespeichert; ohne gespeicherte Angaben gilt die Datei als gleich.</summary>
        Private Shared Function SameStamp(source As MergeSessionSource, path As String) As Boolean
            If source.Length <= 0 AndAlso String.IsNullOrEmpty(source.WriteUtc) Then Return True
            Dim stamp = FileStamp.Read(path)
            If stamp Is Nothing OrElse Not stamp.Exists Then Return False
            If source.Length > 0 AndAlso stamp.Length <> source.Length Then Return False
            Dim written As DateTime
            If Not String.IsNullOrEmpty(source.WriteUtc) AndAlso
               DateTime.TryParse(source.WriteUtc, Globalization.CultureInfo.InvariantCulture,
                                 Globalization.DateTimeStyles.RoundtripKind, written) Then
                Return written.ToUniversalTime() = stamp.WriteUtc
            End If
            Return True
        End Function

        ' ── XMP ────────────────────────────────────────────────────────────────

        ''' <summary>Die eigene rdf:Description mit dem Arbeitsstand.</summary>
        Friend Shared Function BuildDescription(session As MergeSession) As String
            session.Version = FormatVersion
            Dim text As New StringBuilder()
            text.Append("<rdf:Description rdf:about="""" xmlns:").Append(Prefix).Append("=""").Append(OwnNamespace).Append("""")
            text.Append(" ").Append(Prefix).Append(":Version=""").Append(FormatVersion.ToString(Globalization.CultureInfo.InvariantCulture)).Append("""")
            text.Append(" ").Append(Prefix).Append(":Kind=""").Append(Security.SecurityElement.Escape(If(session.Kind, ""))).Append("""")
            text.Append("><").Append(Prefix).Append(":Session>").Append(Encode(session))
            text.Append("</").Append(Prefix).Append(":Session></rdf:Description>")
            Return text.ToString()
        End Function

        ''' <summary>Ein XMP-Paket mit dem Arbeitsstand: das vorhandene (leer: ein neues) ohne einen
        ''' alten Arbeitsstand, die neue Beschreibung dazu. Nothing, wenn das vorhandene nicht lesbar ist;
        ''' es zu verwerfen hiesse, das Herkunftsfeld zu verlieren.</summary>
        Friend Shared Function BuildPacket(existingXmp As String, session As MergeSession) As String
            Dim description = BuildDescription(session)
            If String.IsNullOrWhiteSpace(existingXmp) Then
                Return "<?xpacket begin=""" & ChrW(&HFEFF) & """ id=""W5M0MpCehiHzreSzNTczkc9d""?>" &
                       "<x:xmpmeta xmlns:x=""adobe:ns:meta/""><rdf:RDF xmlns:rdf=""" & RdfNamespace & """>" &
                       description & "</rdf:RDF></x:xmpmeta><?xpacket end=""w""?>"
            End If
            Dim document = ParseXmp(existingXmp)
            If document Is Nothing Then Return Nothing
            Dim rdf = document.GetElementsByTagName("RDF", RdfNamespace).OfType(Of XmlElement)().FirstOrDefault()
            If rdf Is Nothing Then Return Nothing
            For Each old In rdf.ChildNodes.OfType(Of XmlElement)().Where(AddressOf IsOwnDescription).ToList()
                rdf.RemoveChild(old)
            Next
            ' Die neue Beschreibung als Text, damit ihr Praefix bleibt, wie es ist; VOR die uebrigen, damit
            ' die Marke in den ersten Bytes des Pakets steht (HasSession liest nur diese).
            Dim wrapper = document.CreateElement("w")
            wrapper.InnerXml = "<rdf:Description xmlns:rdf=""" & RdfNamespace & """" & description.Substring("<rdf:Description".Length)
            rdf.PrependChild(wrapper.FirstChild)
            Using writer As New StringWriter(Globalization.CultureInfo.InvariantCulture)
                Using xml = XmlWriter.Create(writer, New XmlWriterSettings With {.OmitXmlDeclaration = True, .Indent = False})
                    document.Save(xml)
                End Using
                Return writer.ToString()
            End Using
        End Function

        Private Shared Function IsOwnDescription(element As XmlElement) As Boolean
            If element.LocalName <> "Description" OrElse element.NamespaceURI <> RdfNamespace Then Return False
            If element.Attributes.OfType(Of XmlAttribute)().Any(Function(a) a.NamespaceURI = OwnNamespace) Then Return True
            Return element.ChildNodes.OfType(Of XmlElement)().Any(Function(c) c.NamespaceURI = OwnNamespace)
        End Function

        ''' <summary>Liest XMP ohne DTD und ohne Aufloesen von Verweisen; Nothing bei Fehler.</summary>
        Private Shared Function ParseXmp(xmp As String) As XmlDocument
            Try
                Dim document As New XmlDocument With {.PreserveWhitespace = True, .XmlResolver = Nothing}
                Dim settings As New XmlReaderSettings With {.DtdProcessing = DtdProcessing.Prohibit, .XmlResolver = Nothing}
                Using reader = XmlReader.Create(New StringReader(xmp.TrimEnd(ChrW(0))), settings)
                    document.Load(reader)
                End Using
                Return document
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSession.ParseXmp", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Liest den Arbeitsstand aus einem XMP-Paket. Wirft nie.</summary>
        Public Shared Function ReadFromXmp(xmp As String) As MergeSessionReadResult
            Dim result As New MergeSessionReadResult With {.Status = MergeSessionReadStatus.Absent}
            If String.IsNullOrWhiteSpace(xmp) OrElse Not xmp.Contains(OwnNamespace, StringComparison.Ordinal) Then Return result
            Dim document = ParseXmp(xmp)
            If document Is Nothing Then
                result.Status = MergeSessionReadStatus.Corrupt
                result.Problems.Add("xmp not readable")
                Return result
            End If
            Dim element = document.GetElementsByTagName("Session", OwnNamespace).OfType(Of XmlElement)().FirstOrDefault()
            Dim description = document.GetElementsByTagName("Description", RdfNamespace).OfType(Of XmlElement)().
                              FirstOrDefault(AddressOf IsOwnDescription)
            Dim versionText = If(description?.GetAttribute("Version", OwnNamespace), "")
            Dim version As Integer
            If Integer.TryParse(versionText, Globalization.NumberStyles.Integer, Globalization.CultureInfo.InvariantCulture, version) Then
                result.IsNewerVersion = version > FormatVersion
            End If
            If element Is Nothing Then
                result.Status = MergeSessionReadStatus.Corrupt
                result.Problems.Add("session element missing")
                Return result
            End If
            Try
                Dim session = Decode(element.InnerText)
                If session.Sources Is Nothing Then session.Sources = New List(Of MergeSessionSource)()
                If session.BrushSources Is Nothing Then session.BrushSources = New List(Of MergeSessionBrushSource)()
                session.Sources.RemoveAll(Function(s) s Is Nothing)
                session.BrushSources.RemoveAll(Function(s) s Is Nothing)
                If session.Version > FormatVersion Then result.IsNewerVersion = True
                If session.Reference < -1 OrElse session.Reference >= session.Sources.Count Then
                    result.Problems.Add("reference out of range")
                    session.Reference = -1
                End If
                If session.GhostBase < -1 OrElse session.GhostBase >= session.Sources.Count Then
                    result.Problems.Add("ghost base out of range")
                    session.GhostBase = -1
                End If
                result.Session = session
                result.Status = MergeSessionReadStatus.Ok
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSession.Decode", ex)
                result.Status = MergeSessionReadStatus.Corrupt
                result.Problems.Add("session not readable: " & ex.GetType().Name)
            End Try
            Return result
        End Function

        ''' <summary>Liest den Arbeitsstand aus einer Datei (Feld 700 im ersten Verzeichnis). Wirft nie;
        ''' fehlt die Datei oder ist sie kein TIFF, heisst das <see cref="MergeSessionReadStatus.Absent"/>.</summary>
        Public Shared Function Read(path As String) As MergeSessionReadResult
            Try
                If String.IsNullOrEmpty(path) OrElse Not File.Exists(path) Then Return New MergeSessionReadResult()
                Using input = File.OpenRead(path)
                    Dim layout = ReadLayout(input)
                    If layout Is Nothing OrElse layout.XmpBytes Is Nothing Then Return New MergeSessionReadResult()
                    Return ReadFromXmp(Encoding.UTF8.GetString(layout.XmpBytes))
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSession.Read", ex)
                Return New MergeSessionReadResult With {.Status = MergeSessionReadStatus.Corrupt, .Problems = New List(Of String) From {"file not readable"}}
            End Try
        End Function

        ''' <summary>Traegt dieses gelesene XMP die Marke? Wirft nie: ein Namensraum, den der Leser der
        ''' Metadaten noch nie gesehen hat, ist dort nicht angemeldet und laesst die Abfrage scheitern;
        ''' das heisst dann nur "keine Marke".</summary>
        Friend Shared Function HasMarker(meta As XmpCore.IXmpMeta) As Boolean
            If meta Is Nothing Then Return False
            Try
                Return Not String.IsNullOrEmpty(meta.GetProperty(OwnNamespace, "Version")?.Value)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Traegt die Datei die Marke? Billig genug fuers Kontextmenue: nur DNG und TIFF, nur das
        ''' erste Verzeichnis und die ersten <see cref="MarkerProbeBytes"/> des XMP, wo die Marke steht
        ''' (<see cref="BuildPacket"/> setzt sie nach vorn).</summary>
        Public Shared Function HasSession(path As String) As Boolean
            Try
                If String.IsNullOrEmpty(path) Then Return False
                Dim extension = IO.Path.GetExtension(path).ToLowerInvariant()
                If extension <> ".dng" AndAlso extension <> ".tif" AndAlso extension <> ".tiff" Then Return False
                If Not File.Exists(path) Then Return False
                Using input = File.OpenRead(path)
                    Dim layout = ReadLayout(input, MarkerProbeBytes)
                    If layout?.XmpBytes Is Nothing Then Return False
                    Return Encoding.UTF8.GetString(layout.XmpBytes).Contains(OwnNamespace, StringComparison.Ordinal)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSession.HasSession", ex)
                Return False
            End Try
        End Function

        ' ── Schreiben ins TIFF ─────────────────────────────────────────────────

        ''' <summary>Das erste Verzeichnis einer klassischen TIFF-Datei: Bytefolge, Lage, Eintraege
        ''' (je 12 Bytes, wie in der Datei) und das XMP, falls da.</summary>
        Private NotInheritable Class TiffLayout
            Public LittleEndian As Boolean
            Public FileLength As Long
            Public Entries As New List(Of Byte())()
            Public NextIfd As UInteger
            Public XmpBytes As Byte()
        End Class

        ''' <summary>So viele Bytes des XMP liest <see cref="HasSession"/>.</summary>
        Private Const MarkerProbeBytes As Integer = 4096

        ''' <summary>Liest das erste Verzeichnis; vom XMP hoechstens <paramref name="maxXmpRead"/> Bytes
        ''' (0: ganz).</summary>
        Private Shared Function ReadLayout(input As Stream, Optional maxXmpRead As Integer = 0) As TiffLayout
            Dim header(7) As Byte
            If input.Length < 8 OrElse ReadFully(input, header, 8) <> 8 Then Return Nothing
            Dim layout As New TiffLayout With {.FileLength = input.Length}
            If header(0) = &H49 AndAlso header(1) = &H49 Then
                layout.LittleEndian = True
            ElseIf header(0) = &H4D AndAlso header(1) = &H4D Then
                layout.LittleEndian = False
            Else
                Return Nothing
            End If
            If ToUInt16(header, 2, layout.LittleEndian) <> 42 Then Return Nothing
            Dim ifdOffset = ToUInt32(header, 4, layout.LittleEndian)
            If ifdOffset < 8 OrElse ifdOffset + 2L > input.Length Then Return Nothing
            input.Position = ifdOffset
            Dim countBytes(1) As Byte
            If ReadFully(input, countBytes, 2) <> 2 Then Return Nothing
            Dim count = ToUInt16(countBytes, 0, layout.LittleEndian)
            If count = 0 OrElse count > MaxEntries OrElse ifdOffset + 2L + count * 12L + 4L > input.Length Then Return Nothing
            Dim xmpOffset As Long = -1, xmpLength As Long = 0
            For i = 0 To count - 1
                Dim entry(11) As Byte
                If ReadFully(input, entry, 12) <> 12 Then Return Nothing
                layout.Entries.Add(entry)
                If ToUInt16(entry, 0, layout.LittleEndian) = TagXmp Then
                    Dim type = ToUInt16(entry, 2, layout.LittleEndian)
                    If type <> 1 AndAlso type <> 7 Then Continue For
                    xmpLength = ToUInt32(entry, 4, layout.LittleEndian)
                    xmpOffset = If(xmpLength <= 4, ifdOffset + 2L + i * 12L + 8L, ToUInt32(entry, 8, layout.LittleEndian))
                End If
            Next
            Dim nextBytes(3) As Byte
            If ReadFully(input, nextBytes, 4) <> 4 Then Return Nothing
            layout.NextIfd = ToUInt32(nextBytes, 0, layout.LittleEndian)
            If xmpOffset >= 0 AndAlso xmpLength > 0 AndAlso xmpLength <= MaxXmpBytes AndAlso xmpOffset + xmpLength <= input.Length Then
                Dim xmp(CInt(If(maxXmpRead > 0, Math.Min(xmpLength, maxXmpRead), xmpLength)) - 1) As Byte
                input.Position = xmpOffset
                If ReadFully(input, xmp, xmp.Length) = xmp.Length Then layout.XmpBytes = xmp
            End If
            Return layout
        End Function

        ''' <summary>Was hinter die kopierte Datei kommt: das neue XMP, das neue erste Verzeichnis und
        ''' wohin der Kopf danach zeigt.</summary>
        Public NotInheritable Class SessionPatch
            Friend Tail As Byte()
            Friend IfdOffset As UInteger
            Friend LittleEndian As Boolean
            Friend SourceLength As Long
        End Class

        ''' <summary>Bereitet den Arbeitsstand fuer <paramref name="sourcePath"/> vor, ohne zu schreiben.
        ''' Nothing, wenn die Datei kein klassisches TIFF ist, ihr XMP nicht lesbar ist oder das Ergebnis
        ''' die Grenze von 4 GB ueberschritte.</summary>
        Public Shared Function PreparePatch(sourcePath As String, session As MergeSession) As SessionPatch
            If session Is Nothing Then Return Nothing
            Try
                Using input = File.OpenRead(sourcePath)
                    Dim layout = ReadLayout(input)
                    If layout Is Nothing Then Return Nothing
                    Dim existing = If(layout.XmpBytes Is Nothing, "", Encoding.UTF8.GetString(layout.XmpBytes))
                    session.Version = FormatVersion
                    Dim packet = BuildPacket(existing, session)
                    If packet Is Nothing Then Return Nothing
                    Dim xmp = Encoding.UTF8.GetBytes(packet)
                    Dim le = layout.LittleEndian
                    ' Hinter der Datei auf gerader Stelle: das XMP, dann das Verzeichnis.
                    Dim start = layout.FileLength + (layout.FileLength And 1L)
                    Dim xmpOffset = start
                    Dim ifdOffset = xmpOffset + xmp.Length + (xmp.Length And 1)
                    Dim entries = layout.Entries.Where(Function(e) ToUInt16(e, 0, le) <> TagXmp).ToList()
                    Dim xmpEntry(11) As Byte
                    WriteUInt16(xmpEntry, 0, TagXmp, le)
                    WriteUInt16(xmpEntry, 2, 1, le)
                    WriteUInt32(xmpEntry, 4, CUInt(xmp.Length), le)
                    WriteUInt32(xmpEntry, 8, CUInt(xmpOffset), le)
                    entries.Add(xmpEntry)
                    entries = entries.OrderBy(Function(e) ToUInt16(e, 0, le)).ToList()
                    Dim ifdLength = 2L + entries.Count * 12L + 4L
                    If ifdOffset + ifdLength > UInteger.MaxValue Then Return Nothing
                    Using tail As New MemoryStream()
                        If (layout.FileLength And 1L) <> 0 Then tail.WriteByte(0)
                        tail.Write(xmp, 0, xmp.Length)
                        If (xmp.Length And 1) <> 0 Then tail.WriteByte(0)
                        Dim countBytes(1) As Byte
                        WriteUInt16(countBytes, 0, CUShort(entries.Count), le)
                        tail.Write(countBytes, 0, 2)
                        For Each entry In entries
                            tail.Write(entry, 0, 12)
                        Next
                        Dim nextBytes(3) As Byte
                        WriteUInt32(nextBytes, 0, layout.NextIfd, le)
                        tail.Write(nextBytes, 0, 4)
                        Return New SessionPatch With {.Tail = tail.ToArray(), .IfdOffset = CUInt(ifdOffset),
                                                      .LittleEndian = le, .SourceLength = layout.FileLength}
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("MergeSession.PreparePatch", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Kopiert <paramref name="sourcePath"/> nach <paramref name="output"/> und haengt den
        ''' vorbereiteten Arbeitsstand an (<see cref="PreparePatch"/>). Ohne Vorbereitung eine reine
        ''' Kopie. <paramref name="output"/> muss sich setzen lassen (die Nachbardatei des atomaren
        ''' Schreibens). Wirft bei Fehlern, damit das atomare Schreiben keine halbe Datei hinterlaesst.</summary>
        Public Shared Sub CopyWithSession(sourcePath As String, output As Stream, patch As SessionPatch)
            Using input = File.OpenRead(sourcePath)
                If patch IsNot Nothing AndAlso input.Length <> patch.SourceLength Then Throw New IOException("source changed")
                input.CopyTo(output)
            End Using
            If patch Is Nothing Then Return
            output.Write(patch.Tail, 0, patch.Tail.Length)
            Dim pointer(3) As Byte
            WriteUInt32(pointer, 0, patch.IfdOffset, patch.LittleEndian)
            output.Position = 4
            output.Write(pointer, 0, 4)
            output.Position = output.Length
        End Sub

        ' ── Bytes ──────────────────────────────────────────────────────────────

        Private Shared Function ReadFully(input As Stream, buffer As Byte(), count As Integer) As Integer
            Dim read = 0
            While read < count
                Dim n = input.Read(buffer, read, count - read)
                If n <= 0 Then Exit While
                read += n
            End While
            Return read
        End Function

        Private Shared Function ToUInt16(data As Byte(), offset As Integer, le As Boolean) As UShort
            Return If(le, CUShort(data(offset) Or (CInt(data(offset + 1)) << 8)),
                          CUShort((CInt(data(offset)) << 8) Or data(offset + 1)))
        End Function

        Private Shared Function ToUInt32(data As Byte(), offset As Integer, le As Boolean) As UInteger
            If le Then
                Return CUInt(data(offset)) Or (CUInt(data(offset + 1)) << 8) Or (CUInt(data(offset + 2)) << 16) Or (CUInt(data(offset + 3)) << 24)
            End If
            Return (CUInt(data(offset)) << 24) Or (CUInt(data(offset + 1)) << 16) Or (CUInt(data(offset + 2)) << 8) Or CUInt(data(offset + 3))
        End Function

        Private Shared Sub WriteUInt16(data As Byte(), offset As Integer, value As Integer, le As Boolean)
            Dim b0 = CByte(value And &HFF), b1 = CByte((value >> 8) And &HFF)
            If le Then
                data(offset) = b0 : data(offset + 1) = b1
            Else
                data(offset) = b1 : data(offset + 1) = b0
            End If
        End Sub

        Private Shared Sub WriteUInt32(data As Byte(), offset As Integer, value As UInteger, le As Boolean)
            For i = 0 To 3
                Dim b = CByte((value >> (8 * i)) And &HFFUI)
                data(If(le, offset + i, offset + 3 - i)) = b
            Next
        End Sub

    End Class

End Namespace
