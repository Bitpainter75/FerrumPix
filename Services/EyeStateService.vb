Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Runtime.InteropServices
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors
Imports SkiaSharp

Namespace Services

    ''' <summary>Ein Gesicht und wie weit seine Lider geschlossen sind. Lage und Groesse im
    ''' Verhaeltnis zur langen Bildkante, damit sich Aufnahmen verschiedener Groesse vergleichen
    ''' lassen.</summary>
    Public Structure FaceEyes
        ''' <summary>Mitte des Gesichts.</summary>
        Public X As Double
        Public Y As Double
        Public Size As Double
        ''' <summary>0 offen bis 1 geschlossen, vom OFFENEREN der beiden Augen; -1 heisst
        ''' unbekannt (zu klein, im Profil, verdeckt).</summary>
        Public Blink As Double

        Public ReadOnly Property IsKnown As Boolean
            Get
                Return Blink >= 0
            End Get
        End Property
    End Structure

    ''' <summary>Was an den Augen einer Aufnahme gemessen wurde. Ohne Gesichter heisst: nichts
    ''' bekannt, nicht: alle offen.</summary>
    Public NotInheritable Class EyeReading
        ''' <summary>Gemessen, aber ohne Ergebnis (Datei nicht lesbar, Modell gescheitert).</summary>
        Public Shared ReadOnly Unknown As New EyeReading(Array.Empty(Of FaceEyes)())

        Public ReadOnly Property Faces As IReadOnlyList(Of FaceEyes)

        Public Sub New(faces As IReadOnlyList(Of FaceEyes))
            Me.Faces = faces
        End Sub
    End Class

    ''' <summary>Misst an einer Aufnahme, ob die Augen der Hauptgesichter geschlossen sind. Gedacht
    ''' allein fuer den Vergleich INNERHALB einer Serie (<see cref="SeriesJudgementService"/>): ueber
    ''' einen ganzen Bestand waeren zu viele Meldungen falsch.
    '''
    ''' <para>DREI MODELLE nacheinander: YuNet findet die Gesichter
    ''' (<see cref="FaceDetectionService.Locate"/>), das zweite setzt 478 Punkte in einen
    ''' Ausschnitt von 256 Punkten, das dritte macht aus 146 davon 52 Ausdruckswerte, darunter den
    ''' Lidschluss je Auge. Der Ausschnitt kommt erst aus dem Gesichtskasten, danach noch einmal aus
    ''' den eigenen Punkten; ein Durchgang allein ist ungenauer.</para>
    '''
    ''' <para>ES ZAEHLT DAS OFFENERE AUGE. Das groessere der beiden meldete im Bestand jedes achte
    ''' offene Gesicht (Halbprofil, Blinzeln gegen die Sonne), das kleinere jedes fuenfzigste.</para>
    '''
    ''' <para>Die Werte bleiben wie die Schaerfe in einer kleinen Datei im Anwendungsordner, nie
    ''' neben den Fotos. Merkmale, an denen sich jemand wiedererkennen liesse, entstehen nicht.</para></summary>
    Public NotInheritable Class EyeStateService

        Public Const LandmarksKey As String = "face-landmarks"
        Public Const BlendshapesKey As String = "face-blendshapes"

        ''' <summary>Laengste Kante, auf die verkleinert gesucht wird. Das Suchmodell rechnet auf 640
        ''' Punkten; ein Gesicht von <see cref="MinimumFaceSize"/> ist dort noch 25 gross.</summary>
        Public Const AnalysisEdge As Integer = 2560

        ''' <summary>Kleiner als so viele Bildpunkte wird kein Gesicht beurteilt. Gemessen an
        ''' verkleinerten Gesichtern: bei 100 stimmen 19 von 20 Meldungen, bei 80 neun von zehn, bei
        ''' 60 nur noch sieben.</summary>
        Public Const MinimumFaceSize As Single = 100.0F

        ''' <summary>Hauptgesicht ist, was wenigstens halb so gross ist wie das groesste im Bild. Wer
        ''' hinten durchs Bild laeuft, darf blinzeln.</summary>
        Public Const MainFaceShare As Double = 0.5

        ''' <summary>Unter diesem Trefferwert haelt das Punktemodell den Ausschnitt selbst nicht fuer
        ''' ein Gesicht (Profil, Sonnenbrille, Tier). Dann ist der Lidschluss Zufall.</summary>
        Private Const MinimumPresence As Double = 0.5

        Private Const LandmarkEdge As Integer = 256
        Private Const LandmarkCount As Integer = 478
        Private Const BoxMargin As Double = 1.5

        ''' <summary>Aeussere Augenwinkel: an ihnen richtet sich der zweite Ausschnitt aus.</summary>
        Private Const RightEyeCorner As Integer = 33
        Private Const LeftEyeCorner As Integer = 263

        Private Const BlinkLeftIndex As Integer = 9
        Private Const BlinkRightIndex As Integer = 10

        ''' <summary>Welche der 478 Punkte das dritte Modell bekommt. Die Liste gehoert zum
        ''' Modell.</summary>
        Private Shared ReadOnly BlendshapePoints As Integer() = {
            0, 1, 4, 5, 6, 7, 8, 10, 13, 14, 17, 21, 33, 37, 39,
            40, 46, 52, 53, 54, 55, 58, 61, 63, 65, 66, 67, 70, 78, 80,
            81, 82, 84, 87, 88, 91, 93, 95, 103, 105, 107, 109, 127, 132, 133,
            136, 144, 145, 146, 148, 149, 150, 152, 153, 154, 155, 157, 158, 159, 160,
            161, 162, 163, 168, 172, 173, 176, 178, 181, 185, 191, 195, 197, 234, 246,
            249, 251, 263, 267, 269, 270, 276, 282, 283, 284, 285, 288, 291, 293, 295,
            296, 297, 300, 308, 310, 311, 312, 314, 317, 318, 321, 323, 324, 332, 334,
            336, 338, 356, 361, 362, 365, 373, 374, 375, 377, 378, 379, 380, 381, 382,
            384, 385, 386, 387, 388, 389, 390, 397, 398, 400, 402, 405, 409, 415, 454,
            466, 468, 469, 470, 471, 472, 473, 474, 475, 476, 477}

        ''' <summary>Fassung des Verfahrens im Schluessel der Ablage. Aendern sich Modell oder
        ''' Ausschnitt, gelten alte Werte damit nicht mehr.</summary>
        Private Const MethodVersion As String = "|eyes1"

        Private Shared ReadOnly _cache As New ConcurrentDictionary(Of String, EyeReading)(StringComparer.Ordinal)
        Private Shared ReadOnly _fileLock As New Object()
        Private Shared _loaded As Boolean

        ''' <summary>Ablage der Messwerte; im Pruefstand auf einen eigenen Ort umgelenkt.</summary>
        Friend Shared Property CacheFilePath As String = AppFolders.InData("eyes.tsv")

        Private Sub New()
        End Sub

        ''' <summary>Liegen alle drei Modelle vor? Nachgefragt wird nie: ohne sie zeigt die Serie nur
        ''' die Schaerfe.</summary>
        Public Shared ReadOnly Property Available As Boolean
            Get
                Return AiModelService.RuntimeAvailable AndAlso
                       Not String.IsNullOrEmpty(AiModelService.BestFile(LandmarksKey)) AndAlso
                       Not String.IsNullOrEmpty(AiModelService.BestFile(BlendshapesKey)) AndAlso
                       Not String.IsNullOrEmpty(AiModelService.BestFile(FaceDetectionService.DetectorKey))
            End Get
        End Property

        ''' <summary>Die Augen einer Aufnahme, aus dem Zwischenspeicher oder neu gemessen. Nothing,
        ''' wenn sich kein Bild lesen liess oder ein Modell scheiterte. Dekodiert durch
        ''' <see cref="DecodeGate"/>, gerechnet wird ausserhalb; gehoert auf einen
        ''' Hintergrundfaden.</summary>
        Public Shared Function Measure(filePath As String) As EyeReading
            Dim key = SharpnessService.CacheKey(filePath)
            If key Is Nothing Then Return Nothing
            key &= MethodVersion
            EnsureLoaded()
            Dim cached As EyeReading = Nothing
            If _cache.TryGetValue(key, cached) Then Return cached
            If Not Available Then Return Nothing
            Try
                Using bitmap = DecodeGate.Run(Function() LoadUpright(filePath))
                    If bitmap Is Nothing Then Return Nothing
                    Dim reading = MeasureBitmap(bitmap)
                    If reading IsNot Nothing Then Remember(key, reading)
                    Return reading
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Eyes.Measure", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Das aufrechte Bild, gleich im Decoder verkleinert, wo er das kann. Beim RAW die
        ''' eingebettete Vorschau; entwickelt wird nie.</summary>
        Private Shared Function LoadUpright(filePath As String) As SKBitmap
            If RawPreviewService.IsSupportedRaw(filePath) Then
                Dim scale As Double
                Return FaceScanRunner.DecodeRawUprightForFacesReduced(filePath, 1.0, scale, AnalysisEdge)
            End If
            Return If(ImageProcessor.DecodeOrientedReduced(filePath, AnalysisEdge),
                      FaceScanRunner.DecodeUprightForFaces(filePath))
        End Function

        ''' <summary>Die Messung selbst. Nothing, wenn ein Modell nicht zu laden ist. Friend fuer den
        ''' Pruefstand.</summary>
        Friend Shared Function MeasureBitmap(bitmap As SKBitmap) As EyeReading
            Dim found = FaceDetectionService.Locate(bitmap)
            If found Is Nothing Then Return Nothing
            If found.Count = 0 Then Return EyeReading.Unknown
            Dim landmarks = AiModelService.SessionFor(LandmarksKey)
            Dim blendshapes = AiModelService.SessionFor(BlendshapesKey)
            If landmarks Is Nothing OrElse blendshapes Is Nothing Then Return Nothing

            Dim longEdge = CDbl(Math.Max(bitmap.Width, bitmap.Height))
            Dim largest = found.Max(Function(f) Math.Max(f.Width, f.Height))
            Dim faces As New List(Of FaceEyes)(found.Count)
            For Each face In found
                Dim size = Math.Max(face.Width, face.Height)
                Dim blink = -1.0
                If size >= MinimumFaceSize AndAlso size >= largest * MainFaceShare Then
                    blink = MeasureBlink(landmarks, blendshapes, bitmap, face)
                End If
                faces.Add(New FaceEyes With {
                    .X = (face.X + face.Width / 2) / longEdge, .Y = (face.Y + face.Height / 2) / longEdge,
                    .Size = size / longEdge, .Blink = blink})
            Next
            Return New EyeReading(faces)
        End Function

        Private Shared Function MeasureBlink(landmarks As InferenceSession, blendshapes As InferenceSession,
                                             source As SKBitmap, face As DetectedFace) As Double
            Dim eyeLine = Math.Atan2(face.Landmarks(3) - face.Landmarks(1), face.Landmarks(2) - face.Landmarks(0))
            Dim presence As Double
            Dim points = LocatePoints(landmarks, source, face.X + face.Width / 2, face.Y + face.Height / 2,
                                      Math.Max(face.Width, face.Height) * BoxMargin, eyeLine, presence)

            ' Zweiter Durchgang: der Ausschnitt um die gefundenen Punkte, entlang der Augenlinie.
            Dim angle = Math.Atan2(points(LeftEyeCorner * 2 + 1) - points(RightEyeCorner * 2 + 1),
                                   points(LeftEyeCorner * 2) - points(RightEyeCorner * 2))
            Dim cos = Math.Cos(angle), sin = Math.Sin(angle)
            Dim minU = Double.MaxValue, maxU = Double.MinValue, minV = Double.MaxValue, maxV = Double.MinValue
            For i = 0 To LandmarkCount - 1
                Dim u = cos * points(i * 2) + sin * points(i * 2 + 1)
                Dim v = cos * points(i * 2 + 1) - sin * points(i * 2)
                minU = Math.Min(minU, u) : maxU = Math.Max(maxU, u)
                minV = Math.Min(minV, v) : maxV = Math.Max(maxV, v)
            Next
            Dim midU = (minU + maxU) / 2, midV = (minV + maxV) / 2
            points = LocatePoints(landmarks, source, cos * midU - sin * midV, sin * midU + cos * midV,
                                  Math.Max(maxU - minU, maxV - minV) * BoxMargin, angle, presence)
            If Not (presence >= MinimumPresence) Then Return -1

            Dim input(BlendshapePoints.Length * 2 - 1) As Single
            For i = 0 To BlendshapePoints.Length - 1
                input(i * 2) = CSng(points(BlendshapePoints(i) * 2))
                input(i * 2 + 1) = CSng(points(BlendshapePoints(i) * 2 + 1))
            Next
            Using outputs = GpuModelRunService.Run(blendshapes, New List(Of NamedOnnxValue) From {
                    NamedOnnxValue.CreateFromTensor(blendshapes.InputMetadata.First().Key,
                        New DenseTensor(Of Single)(input, New Integer() {1, BlendshapePoints.Length, 2}))})
                Dim values = outputs.First().AsTensor(Of Single)().ToArray()
                Dim blink = CDbl(Math.Min(values(BlinkLeftIndex), values(BlinkRightIndex)))
                If Double.IsNaN(blink) Then Return -1
                Return Math.Max(0.0, Math.Min(1.0, blink))
            End Using
        End Function

        ''' <summary>Schneidet ein gedrehtes Quadrat um die Mitte aus und liefert die Punkte, zurueck
        ''' in Bildpunkten der Quelle (abwechselnd X und Y).</summary>
        Private Shared Function LocatePoints(session As InferenceSession, source As SKBitmap,
                                             centerX As Double, centerY As Double, size As Double, angle As Double,
                                             ByRef presence As Double) As Double()
            presence = 0
            Dim scale = Math.Max(size, 1.0) / LandmarkEdge
            Dim cos = Math.Cos(angle) * scale, sin = Math.Sin(angle) * scale
            Dim half = LandmarkEdge / 2.0
            Dim originX = centerX - (cos - sin) * half
            Dim originY = centerY - (sin + cos) * half

            Dim input(LandmarkEdge * LandmarkEdge * 3 - 1) As Single
            Using crop = New SKBitmap(LandmarkEdge, LandmarkEdge, SKColorType.Bgra8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(crop)
                    canvas.Clear(SKColors.Black)
                    Dim toImage = SKMatrix.CreateIdentity()
                    toImage.ScaleX = CSng(cos) : toImage.SkewX = CSng(-sin) : toImage.TransX = CSng(originX)
                    toImage.SkewY = CSng(sin) : toImage.ScaleY = CSng(cos) : toImage.TransY = CSng(originY)
                    canvas.SetMatrix(toImage.Invert())
                    ' Ein grosses Gesicht schrumpft auf ein Viertel und mehr: ohne die Zwischenstufen
                    ' blieben dabei nur einzelne Bildpunkte der Wimpern uebrig.
                    Dim sampling = New SKSamplingOptions(SKFilterMode.Linear, If(scale > 1.5, SKMipmapMode.Linear, SKMipmapMode.None))
                    ImageProcessor.DrawBitmapSampled(canvas, source, 0, 0, sampling, Nothing)
                End Using
                Dim stride = crop.RowBytes
                Dim raw(stride * LandmarkEdge - 1) As Byte
                Marshal.Copy(crop.GetPixels(), raw, 0, raw.Length)
                Dim target = 0
                For y = 0 To LandmarkEdge - 1
                    For x = 0 To LandmarkEdge - 1
                        Dim o = y * stride + x * 4
                        input(target) = raw(o + 2) / 255.0F
                        input(target + 1) = raw(o + 1) / 255.0F
                        input(target + 2) = raw(o) / 255.0F
                        target += 3
                    Next
                Next
            End Using

            Dim result(LandmarkCount * 2 - 1) As Double
            Using outputs = GpuModelRunService.Run(session, New List(Of NamedOnnxValue) From {
                    NamedOnnxValue.CreateFromTensor(session.InputMetadata.First().Key,
                        New DenseTensor(Of Single)(input, New Integer() {1, LandmarkEdge, LandmarkEdge, 3}))})
                Dim points = outputs.First(Function(r) r.Name = "Identity").AsTensor(Of Single)().ToArray()
                Dim logit = outputs.First(Function(r) r.Name = "Identity_1").AsTensor(Of Single)().ToArray()(0)
                presence = 1.0 / (1.0 + Math.Exp(-logit))
                For i = 0 To LandmarkCount - 1
                    Dim px = points(i * 3), py = points(i * 3 + 1)
                    result(i * 2) = cos * px - sin * py + originX
                    result(i * 2 + 1) = sin * px + cos * py + originY
                Next
            End Using
            Return result
        End Function

        ' ── Ablage ──────────────────────────────────────────────────────────────
        '
        ' Eine Zeile je Aufnahme: Schluessel, Tab, Gesichter mit Strichpunkt getrennt, je Gesicht
        ' X Y Groesse Lidschluss mit Leerzeichen. Keine Gesichter ergeben eine leere Angabe.

        Friend Shared Function Format(reading As EyeReading) As String
            Return String.Join(";", reading.Faces.Select(
                Function(f) String.Format(CultureInfo.InvariantCulture, "{0:0.####} {1:0.####} {2:0.####} {3:0.###}", f.X, f.Y, f.Size, f.Blink)))
        End Function

        ''' <summary>Nothing, wenn die Angabe beschaedigt ist.</summary>
        Friend Shared Function Parse(text As String) As EyeReading
            If text.Length = 0 Then Return EyeReading.Unknown
            Dim faces As New List(Of FaceEyes)()
            For Each part In text.Split(";"c)
                Dim numbers = part.Split(" "c)
                If numbers.Length <> 4 Then Return Nothing
                Dim v(3) As Double
                For i = 0 To 3
                    If Not Double.TryParse(numbers(i), NumberStyles.Float, CultureInfo.InvariantCulture, v(i)) Then Return Nothing
                Next
                faces.Add(New FaceEyes With {.X = v(0), .Y = v(1), .Size = v(2), .Blink = v(3)})
            Next
            Return New EyeReading(faces)
        End Function

        Private Shared Sub EnsureLoaded()
            If _loaded Then Return
            SyncLock _fileLock
                If _loaded Then Return
                Try
                    If File.Exists(CacheFilePath) Then
                        For Each line In File.ReadLines(CacheFilePath)
                            Dim tab = line.LastIndexOf(ControlChars.Tab)
                            If tab <= 0 Then Continue For
                            Dim reading = Parse(line.Substring(tab + 1))
                            If reading IsNot Nothing Then _cache(line.Substring(0, tab)) = reading
                        Next
                    End If
                Catch ex As Exception
                    DiagnosticLogService.LogException("Eyes.Load", ex)
                End Try
                _loaded = True
            End SyncLock
        End Sub

        Private Shared Sub Remember(key As String, reading As EyeReading)
            _cache(key) = reading
            SyncLock _fileLock
                Try
                    Directory.CreateDirectory(Path.GetDirectoryName(CacheFilePath))
                    File.AppendAllText(CacheFilePath, key & ControlChars.Tab & Format(reading) & Environment.NewLine)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Eyes.Save", ex)
                End Try
            End SyncLock
        End Sub

        ''' <summary>Fuer den Pruefstand: Zwischenspeicher leeren und neu von der Datei lesen.</summary>
        Friend Shared Sub ResetCache()
            SyncLock _fileLock
                _cache.Clear()
                _loaded = False
            End SyncLock
        End Sub
    End Class

End Namespace
