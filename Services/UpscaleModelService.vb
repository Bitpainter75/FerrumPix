Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports Microsoft.ML.OnnxRuntime
Imports Microsoft.ML.OnnxRuntime.Tensors
Imports SkiaSharp

Namespace Services

    ''' <summary>Ein Bild mit einem gelernten Modell vergroessern.
    '''
    ''' Der Unterschied zur gewoehnlichen Vergroesserung ist derselbe wie beim Entrauschen: eine
    ''' Interpolation kann nur mitteln, was schon da ist, und je weiter man sie treibt, desto
    ''' weicher wird das Ergebnis. Das Modell hat gelernt, wie eine Kante, ein Haar oder eine
    ''' Ziegelfuge in gross AUSSIEHT, und setzt sie neu - es erfindet also Bildpunkte, statt sie
    ''' zu verschmieren.
    '''
    ''' Genau deshalb ist es KEINE Reglerfunktion und laeuft nicht in der Vorschaukette mit: es
    ''' kostet Sekunden bis Minuten und wird wie das Entrauschen in die Bildpunkte gerechnet.
    '''
    ''' MEHRERE MODELLE, EIN WEG. Alle Kandidaten teilen denselben Vertrag - [1,3,h,w] hinein,
    ''' [1,3,s*h,s*w] heraus, freie Bildgroesse. Der Massstab wird deshalb nicht eingetragen,
    ''' sondern beim ersten Lauf GEMESSEN. Ein weiteres Modell derselben Bauform ist damit ein
    ''' Registereintrag und keine Codeaenderung.</summary>
    Public NotInheritable Class UpscaleModelService

        Private Sub New()
        End Sub

        ''' <summary>Ein Modell, wie es in der Auswahl steht. Der Schluessel ist der des
        ''' Modellregisters; was fehlt, erscheint dort nicht.</summary>
        Public NotInheritable Class UpscaleModel
            Public Property Key As String = ""
            ''' <summary>Der deutsche Quelltext fuer die Anzeige - uebersetzt wird erst beim Lesen,
            ''' sonst steht die Liste nach einem Sprachwechsel in der alten Sprache da.</summary>
            Public Property Label As String = ""
            Public Property Hint As String = ""
            ''' <summary>Der erwartete Massstab. Nur fuer die Anzeige und die Vorauswahl - was das
            ''' Modell wirklich tut, wird beim Rechnen gemessen.</summary>
            Public Property Scale As Integer = 4
        End Class

        ''' <summary>Die bekannten Modelle, in der Reihenfolge, in der sie in der Auswahl stehen.
        '''
        ''' Die Rollen sind gemessen und nicht geraten (Zahlen im Audit): das kleine Modell ist auf
        ''' dem PROZESSOR sechzehnmal schneller als das grosse und auf der Karte dreimal langsamer -
        ''' bei so wenig Rechnung je Bildpunkt kostet die Fahrt zur Karte mehr als die Rechnung.
        ''' Wer keine Karte hat, nimmt also das kleine; wer eine hat, das grosse.</summary>
        Public Shared ReadOnly Property KnownModels As IReadOnlyList(Of UpscaleModel) =
            New List(Of UpscaleModel) From {
                New UpscaleModel With {.Key = "realesrgan-x4", .Scale = 4,
                                       .Label = "Vierfach, gründlich",
                                       .Hint = "Das genaueste für Fotos. Auf einer Grafikkarte gut eine Minute je Foto, auf dem Prozessor mehrere."},
                New UpscaleModel With {.Key = "realesrgan-x2", .Scale = 2,
                                       .Label = "Zweifach, gründlich",
                                       .Hint = "Dasselbe für die doppelte Größe. Deutlich schneller als vierfach, weil viermal weniger Fläche entsteht."},
                New UpscaleModel With {.Key = "realesrgan-fast-x4", .Scale = 4,
                                       .Label = "Vierfach, zügig",
                                       .Hint = "Ein sehr kleines Modell: auf dem Prozessor sechzehnmal schneller als der gründliche Weg, dafür etwas weniger Zeichnung. Es nimmt dabei auch Rauschen mit heraus. Ohne Grafikkarte die richtige Wahl."},
                New UpscaleModel With {.Key = "realesrgan-fast-wdn-x4", .Scale = 4,
                                       .Label = "Vierfach, zügig, Korn bleibt",
                                       .Hint = "Dasselbe kleine Modell in der Fassung, die das Korn STEHEN lässt. Für Aufnahmen, deren Körnung zum Bild gehört und nicht mit weggerechnet werden soll."},
                New UpscaleModel With {.Key = "realesrgan-anime-x4", .Scale = 4,
                                       .Label = "Vierfach, für Zeichnungen",
                                       .Hint = "Für Gezeichnetes statt Fotografiertes: hält Flächen glatt und Linien scharf. An einem Foto wirkt es wachsartig."}}

        ''' <summary>Kantenlaenge einer Kachel, je Massstab.
        '''
        ''' Die AUSGABE ist das Nadeloehr, nicht die Eingabe: bei vierfacher Vergroesserung wird aus
        ''' einer 256er Kachel eine von 1024, und genau dort geht auf einer Karte mit acht Gigabyte
        ''' der Speicher aus, wenn nebenher noch ein Browser laeuft. Deshalb haengt die Kachel am
        ''' Massstab und ist nicht fest verdrahtet.</summary>
        Private Shared Function TileEdgeFor(scale As Integer) As Integer
            Return If(scale >= 4, 192, 256)
        End Function

        ''' <summary>Die kleine Kachel, wenn der freie Speicher der Karte fuer die gewoehnliche nicht reicht.</summary>
        Private Const SmallTileEdge As Integer = 96

        ''' <summary>Die Kacheln, unter denen der freie Speicher der Karte entscheidet
        ''' (<see cref="AiModelService.RunInCardMemory"/>), die groesste zuerst.
        '''
        ''' Kleiner rechnen nur die beiden zuegigen Modelle: bei ihnen ist das Ergebnis bis auf unsichtbare
        ''' Reste dasselbe (gemessen im Mittel hoechstens 0,3 Stufen von 255). Die gruendlichen und das fuer
        ''' Zeichnungen sehen weiter: mit kleinerer Kachel geben sie dieselbe Stelle sichtbar anders wieder, mal
        ''' scharf, mal weich. Fuer sie rechnet dann der Prozessor.</summary>
        Friend Shared Function TileEdgesForCard(model As UpscaleModel) As Integer()
            Dim edge = TileEdgeFor(model.Scale)
            If model.Key.StartsWith("realesrgan-fast", StringComparison.Ordinal) Then Return New Integer() {edge, SmallTileEdge}
            Return New Integer() {edge}
        End Function

        ''' <summary>Wie weit sich zwei Kacheln ueberlappen - in der EINGABE gerechnet.
        '''
        ''' Dieselbe Begruendung wie beim Entrauschen: am Kachelrand hat das Modell auf einer Seite
        ''' keinen Zusammenhang, und was es dort erfindet, weicht von der Nachbarkachel ab. Ohne
        ''' Ueberlappung stuende ein Gitter im Bild - beim Hochskalieren staerker als beim
        ''' Entrauschen, weil hier wirklich neue Bildpunkte entstehen.</summary>
        Private Const TileOverlap As Integer = 16

        ''' <summary>Wieviel Speicher das ERGEBNIS hoechstens belegen darf.
        '''
        ''' Das Ziel-Bitmap liegt vollstaendig im Speicher, und zwar an einem Stueck: bei vierfacher
        ''' Vergroesserung sind das die sechzehnfache Flaeche der Quelle mal vier Byte. Aus einem
        ''' 45-Megapixel-Foto werden so knapp drei Gigabyte, aus einem 90-Megapixel-Foto knapp sechs. Was
        ''' darueber liegt, scheitert an der Speicheranforderung - aber erst nach Minuten Rechnung,
        ''' und das ist die schlechteste aller Antworten. Deshalb wird vorher gerechnet.</summary>
        Private Const MaxOutputBytes As Long = 6L * 1024L * 1024L * 1024L

        ''' <summary>Was der letzte Durchlauf gerechnet hat. Wird danach angezeigt.</summary>
        Public Shared Property LastReport As String = ""

        ''' <summary>Wird nach jeder Kachel gerufen, mit erledigten und gesamten Kacheln.</summary>
        Public Shared Property Progress As Action(Of Integer, Integer)

        ''' <summary>Die Modelle, deren Datei wirklich vorliegt. Was fehlt, steht nicht in der
        ''' Auswahl - ein Eintrag, der ins Leere fuehrt, ist schlechter als keiner.</summary>
        Public Shared ReadOnly Property AvailableModels As IReadOnlyList(Of UpscaleModel)
            Get
                If Not AiModelService.RuntimeAvailable Then Return New List(Of UpscaleModel)()
                Return KnownModels.Where(
                    Function(m) Not String.IsNullOrEmpty(AiModelService.BestFile(m.Key))).ToList()
            End Get
        End Property

        Public Shared ReadOnly Property Available As Boolean
            Get
                Return AvailableModels.Count > 0
            End Get
        End Property

        ''' <summary>Der Eintrag zu einem Schluessel, oder der erste vorhandene.
        '''
        ''' Der Rueckfall ist Absicht - ein Rezept mit einem Modell, das inzwischen geloescht wurde,
        ''' soll trotzdem ein Ergebnis liefern. Er STAND aber nirgends: das Bild sah anders aus als
        ''' beim letzten Mal, und niemand konnte sagen, warum. Deshalb eine Zeile ins Protokoll.</summary>
        Public Shared Function ModelFor(key As String) As UpscaleModel
            Dim match = KnownModels.FirstOrDefault(
                Function(m) String.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase))
            If match IsNot Nothing AndAlso Not String.IsNullOrEmpty(AiModelService.BestFile(match.Key)) Then
                Return match
            End If
            Dim fallback = AvailableModels.FirstOrDefault()
            If Not String.IsNullOrWhiteSpace(key) AndAlso fallback IsNot Nothing AndAlso
               Not String.Equals(fallback.Key, key, StringComparison.OrdinalIgnoreCase) Then
                DiagnosticLogService.LogAlways("Hochskalieren",
                    $"Modell '{key}' fehlt - es wird mit '{fallback.Key}' gerechnet")
            End If
            Return fallback
        End Function

        ''' <summary>Das Bild vergroessern. Zurueck kommt eine KOPIE, oder Nothing bei jedem
        ''' Fehlschlag - der Aufrufer behaelt dann sein Original.
        '''
        ''' Der Massstab kommt aus dem MODELL und nicht aus einem Wunsch: ein Vierfach-Modell macht
        ''' vierfach. Wer eine andere Zielgroesse will, laesst danach gewoehnlich skalieren - vom
        ''' Grossen herunter ist ein Mitteln und verliert nichts, im Gegensatz zum Hinaufrechnen.</summary>
        ''' <param name="cancel">Abbruch durch den Nutzer, geprueft an der KACHELGRENZE - dieselbe
        ''' Stelle wie beim Entrauschen, denn ein laufender Modelldurchlauf laesst sich nicht
        ''' mittendrin anhalten. Wird abgebrochen, kommt NOTHING zurueck; ein halb vergroessertes
        ''' Bild darf der Aufrufer gar nicht erst in die Finger bekommen.</param>
        Public Shared Function Upscale(image As SKBitmap, key As String,
                                       Optional cancel As Threading.CancellationToken = Nothing) As SKBitmap
            If image Is Nothing OrElse image.Width <= 0 OrElse image.Height <= 0 Then Return Nothing
            Dim model = ModelFor(key)
            If model Is Nothing Then Return Nothing
            Return AiModelService.RunInCardMemory(model.Key, Function(deviceKey) TileEdgesForCard(model),
                                                  Function(loaded) UpscaleOn(loaded, model, image, key, cancel))
        End Function

        ''' <summary>Derselbe Auftrag auf einer bestimmten Sitzung. Sie kommt samt Rechenwerk: scheitert der
        ''' Lauf auf der Karte, muss der Rueckfall wissen, auf welcher.</summary>
        Private Shared Function UpscaleOn(loaded As AiModelService.SessionHandle, model As UpscaleModel, image As SKBitmap,
                                          key As String, cancel As Threading.CancellationToken) As SKBitmap
            Dim session = loaded.Session

            ' Wie beim Entrauschen: die Kachelschleife liest die Bytes fest als BGRA, und ein anders
            ' belegtes Bild wird deshalb einmal umgelegt statt abgewiesen. Ein Arbeitsbild mit
            ' Objekt-Ebenen ist Rgba8888, auf Apple-Geraeten ist es JEDES Arbeitsbild. Zurueck kommt
            ' Bgra8888.
            Dim converted As SKBitmap = Nothing
            If image.ColorType <> SKColorType.Bgra8888 Then
                converted = DenoiseModelService.AsBgra8888(image)
                If converted Is Nothing Then
                    DiagnosticLogService.LogAlways("Hochskalieren",
                        $"Bild liegt als {image.ColorType} vor und liess sich nicht auf Bgra8888 umlegen - Lauf faellt aus")
                    Return Nothing
                End If
                image = converted
            End If

            ' Prueft jede Kachel und wechselt auf den Prozessor, wenn die Karte Unsinn liefert.
            Dim modelRun = New CheckedModelRun(model.Key, loaded, cancel)

            Dim result As SKBitmap = Nothing
            Try
                Dim name = session.InputMetadata.Keys.First()

                ' Den Massstab MESSEN statt glauben: eine Kachel durch das Modell, und das
                ' Verhaeltnis der Kanten ist die Antwort. So traegt derselbe Weg jedes weitere
                ' Modell der Familie, und ein falscher Eintrag im Register faellt hier auf, statt
                ' ein verzerrtes Bild zu erzeugen.
                Dim scale = MeasureScale(session, name)
                If scale < 2 OrElse scale > 8 Then
                    DiagnosticLogService.LogAlways("Hochskalieren", $"unerwarteter Massstab {scale}")
                    Return Nothing
                End If

                ' Zuerst die Frage, ob das Ergebnis ueberhaupt passt - VOR der ersten Kachel. Ein
                ' Lauf dieser Art kostet Minuten, und ein Abbruch am Ende haette sie verschenkt;
                ' schlimmer noch, der Speicherweg speicherte dann ohne Vergroesserung, und der
                ' Grund stuende nirgends.
                Dim sizeProblem = OutputTooLarge(image.Width, image.Height, scale)
                If sizeProblem.Length > 0 Then
                    LastReport = sizeProblem
                    DiagnosticLogService.LogAlways("Hochskalieren", sizeProblem)
                    Return Nothing
                End If

                Dim tileEdge = If(loaded.TileEdge > 0, loaded.TileEdge, TileEdgeFor(scale))
                Dim stride = Math.Max(1, tileEdge - 2 * TileOverlap)
                Dim tilesX = Math.Max(1, CInt(Math.Ceiling(image.Width / CDbl(stride))))
                Dim tilesY = Math.Max(1, CInt(Math.Ceiling(image.Height / CDbl(stride))))
                Dim tiles = tilesX * tilesY

                result = New SKBitmap(image.Width * scale, image.Height * scale,
                                      image.ColorType, image.AlphaType)
                Dim clock = Diagnostics.Stopwatch.StartNew()
                Dim done = 0

                Dim y = 0
                While y < image.Height
                    Dim x = 0
                    While x < image.Width
                        ' ABBRUCH an der Kachelgrenze - die einzige Stelle, an der es sauber geht.
                        ' Zurueck kommt Nothing, nicht das halbe Ergebnis: ein Bild, das oben
                        ' vergroessert ist und unten nicht, waere das schlechteste aller Enden.
                        If cancel.IsCancellationRequested Then
                            DiagnosticLogService.LogAlways("Hochskalieren",
                                $"abgebrochen nach {done} von {tiles} Kacheln")
                            ' Das Zielbild von Hand abraeumen: es haengt an einer lokalen Variablen
                            ' und nicht in einem Using, und bei vierfacher Vergroesserung sind das
                            ' schnell mehrere hundert Megabyte.
                            result.Dispose()
                            Return Nothing
                        End If
                        ' Der Ausschnitt darf ueber den Bildrand hinausragen; er wird dann nach
                        ' innen geschoben. Ein beschnittener Randstreifen waere kleiner als die
                        ' Kachel, und das ist bei diesen Modellen zwar erlaubt, kostet aber eine
                        ' zweite Aufwaermrunde auf der Karte.
                        Dim l = Math.Max(0, Math.Min(x - TileOverlap, image.Width - tileEdge))
                        Dim t = Math.Max(0, Math.Min(y - TileOverlap, image.Height - tileEdge))
                        Dim r = Math.Min(image.Width, l + tileEdge)
                        Dim b = Math.Min(image.Height, t + tileEdge)
                        Dim keepL = x, keepT = y
                        Dim keepR = Math.Min(image.Width, x + stride)
                        Dim keepB = Math.Min(image.Height, y + stride)
                        If r > l AndAlso b > t AndAlso keepR > keepL AndAlso keepB > keepT Then
                            UpscaleTile(modelRun, name, image, result, scale,
                                        New SKRectI(l, t, r, b), New SKRectI(keepL, keepT, keepR, keepB))
                            done += 1
                            Progress?.Invoke(done, tiles)
                        End If
                        x += stride
                    End While
                    y += stride
                End While

                ' Der Alphakanal kommt NICHT aus dem Modell - das rechnet drei Kanaele und weiss von
                ' Durchsichtigkeit nichts. Ohne diesen Schritt stuende in jedem Zielpunkt volle
                ' Deckung, und ein PNG mit freigestelltem Motiv kaeme undurchsichtig heraus.
                If image.AlphaType <> SKAlphaType.Opaque Then ScaleAlphaInto(image, result)

                clock.Stop()
                ' Eine SCHABLONE mit Platzhaltern statt einer Verkettung: der Bericht landet in der
                ' Statuszeile und im Verlauf, und zusammengesetzte Texte lassen sich nicht
                ' uebersetzen. Das Modell-Label wird EINZELN uebersetzt - es steht mit demselben
                ' deutschen Wortlaut in den Sprachdateien wie hier im Register.
                LastReport = String.Format(
                    LocalizationService.T("Bild {0}x{1} auf {2}x{3}, {4} Kacheln, {5} s, {6}"),
                    image.Width, image.Height, result.Width, result.Height, done,
                    clock.Elapsed.TotalSeconds.ToString("F0"),
                    LocalizationService.T(model.Label))
                DiagnosticLogService.LogAlways("Hochskalieren", LastReport)
                Dim finished = result
                result = Nothing
                Return finished
            Catch ex As GpuMemoryShortException
                ' Der Karte fehlte Speicher: derselbe Auftrag noch einmal, von dort aus, wo er begann
                ' (AiModelService.RunInCardMemory).
                result?.Dispose()
                Throw
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Hochskalieren", ex.Message)
                result?.Dispose()
                result = Nothing
                ' Auf der Karte gescheitert: derselbe Auftrag noch
                ' einmal, jetzt auf dem Prozessor. Das umgelegte Bild lebt bis zum Finally.
                If Not AiModelService.NoteRunFailureForRetry(model.Key, modelRun.Accelerator, ex, cancel) Then Return Nothing
                Return Upscale(image, key, cancel)
            Finally
                ' Nur die eigene Umlegung, nie das Bild des Aufrufers.
                converted?.Dispose()
            End Try
        End Function

        ''' <summary>Passt das Ergebnis? Leer heisst ja, sonst steht dort der Grund im Klartext -
        ''' derselbe Text, der danach in der Statuszeile und im Diagnoselog steht.
        '''
        ''' Zwei Schranken. Die erste ist hart: die Zeilenlaenge eines Bitmaps und die Laenge eines
        ''' Speicher-Kopiervorgangs sind 32-Bit-Zahlen, ein breiteres Bild liesse sich gar nicht
        ''' anlegen. Die zweite ist eine Vorsichtsgrenze gegen den Speicher (siehe
        ''' <see cref="MaxOutputBytes"/>).</summary>
        Private Shared Function OutputTooLarge(width As Integer, height As Integer, scale As Integer) As String
            Dim outWidth = CLng(width) * scale
            Dim outHeight = CLng(height) * scale
            Dim rowBytes = outWidth * 4L
            If outWidth > Integer.MaxValue OrElse outHeight > Integer.MaxValue OrElse
               rowBytes > Integer.MaxValue Then
                Return String.Format(
                    LocalizationService.T("Das Ergebnis wäre {0} mal {1} Bildpunkte groß und damit zu groß für diesen Weg."),
                    outWidth, outHeight)
            End If
            Dim bytes = rowBytes * outHeight
            If bytes > MaxOutputBytes Then
                Return String.Format(
                    LocalizationService.T("Das Ergebnis wäre {0} mal {1} Bildpunkte groß und bräuchte {2} GB Speicher am Stück - so viel nimmt dieser Weg nicht an."),
                    outWidth, outHeight, (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F1"))
            End If
            Return ""
        End Function

        ''' <summary>Der Anfang einer Bildzeile im Speicher.
        '''
        ''' Der Versatz wird in 64 Bit gerechnet, und das ist hier kein Schmuck: bei vierfacher
        ''' Vergroesserung eines 45-Megapixel-Fotos ist das Ziel rund 32000 mal 22000 Bildpunkte
        ''' gross, und Zeilennummer mal Zeilenlaenge ueberschreitet ab etwa drei Vierteln der Hoehe den Bereich einer
        ''' 32-Bit-Zahl. In VB WIRFT die Multiplikation dann, statt still umzulaufen - der ganze
        ''' Lauf risse ab, und gespeichert wuerde wortlos ohne Vergroesserung.</summary>
        Private Shared Function RowStart(basePointer As IntPtr, row As Integer, stride As Integer) As IntPtr
            Return New IntPtr(basePointer.ToInt64() + CLng(row) * CLng(stride))
        End Function

        ''' <summary>Den Massstab des Modells an einer kleinen Kachel messen.</summary>
        Private Shared Function MeasureScale(session As InferenceSession, name As String) As Integer
            Const probe As Integer = 32
            Dim tensor = New DenseTensor(Of Single)(New Integer() {1, 3, probe, probe})
            Using run = GpuModelRunService.Run(session, New List(Of NamedOnnxValue) From {
                    NamedOnnxValue.CreateFromTensor(name, tensor)})
                Dim output = TryCast(run.First().Value, DenseTensor(Of Single))
                If output Is Nothing Then Return 0
                Dim dims = output.Dimensions.ToArray()
                If dims.Length < 2 Then Return 0
                Return dims(dims.Length - 1) \ probe
            End Using
        End Function

        ''' <summary>Den Alphakanal der Quelle auf die Zielgroesse ziehen und ins Ergebnis legen.
        '''
        ''' Das Modell rechnet DREI Kanaele und weiss von Durchsichtigkeit nichts; die Kacheln
        ''' setzen deshalb ueberall volle Deckung. Fuer ein Foto ist das richtig, fuer ein
        ''' freigestelltes PNG waere es der stille Verlust der Freistellung.
        '''
        ''' Getrennt und WEICH skaliert (bilinear): den Alphakanal punktweise zu vervielfachen
        ''' gaebe an der freigestellten Kante eine Treppe, waehrend die Farbe daneben vom Modell
        ''' fein gesetzt ist.
        '''
        ''' Bei VORMULTIPLIZIERTEN Bildern werden die drei Farbkanaele danach auf das Alpha
        ''' begrenzt. Das Modell hat sie ohne Kenntnis der Durchsichtigkeit gerechnet und kann
        ''' dabei darueber hinauslaufen; ein Bildpunkt mit mehr Farbe als Deckung bricht die Zusage
        ''' dieses Formats, und was daraus wird, haengt dann am Zeichenweg.
        '''
        ''' Geht etwas schief, bleibt es beim undurchsichtigen Ergebnis - eine Vergroesserung ohne
        ''' Freistellung ist immer noch besser als gar keine.</summary>
        Private Shared Sub ScaleAlphaInto(source As SKBitmap, target As SKBitmap)
            Try
                Using sourceAlpha = New SKBitmap(New SKImageInfo(source.Width, source.Height,
                                                                SKColorType.Alpha8, SKAlphaType.Premul))
                    Dim srcStride = source.RowBytes
                    Dim srcRow(srcStride - 1) As Byte
                    Dim alphaStride = sourceAlpha.RowBytes
                    Dim alphaRow(alphaStride - 1) As Byte
                    Dim srcPixels = source.GetPixels()
                    Dim alphaPixels = sourceAlpha.GetPixels()
                    For y = 0 To source.Height - 1
                        Runtime.InteropServices.Marshal.Copy(
                            RowStart(srcPixels, y, srcStride), srcRow, 0, srcStride)
                        For x = 0 To source.Width - 1
                            alphaRow(x) = srcRow(x * 4 + 3)
                        Next
                        Runtime.InteropServices.Marshal.Copy(
                            alphaRow, 0, RowStart(alphaPixels, y, alphaStride), alphaStride)
                    Next

                    Using scaled = New SKBitmap(New SKImageInfo(target.Width, target.Height,
                                                               SKColorType.Alpha8, SKAlphaType.Premul))
                        If Not ImageProcessor.ScalePixelsFast(sourceAlpha,
                            scaled, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)) Then
                            DiagnosticLogService.LogAlways("Hochskalieren", "Alphakanal liess sich nicht skalieren")
                            Return
                        End If

                        Dim premultiplied = target.AlphaType = SKAlphaType.Premul
                        Dim dstStride = target.RowBytes
                        Dim dstRow(dstStride - 1) As Byte
                        Dim scaledStride = scaled.RowBytes
                        Dim scaledRow(scaledStride - 1) As Byte
                        Dim dstPixels = target.GetPixels()
                        Dim scaledPixels = scaled.GetPixels()
                        For y = 0 To target.Height - 1
                            Runtime.InteropServices.Marshal.Copy(
                                RowStart(scaledPixels, y, scaledStride), scaledRow, 0, scaledStride)
                            Runtime.InteropServices.Marshal.Copy(
                                RowStart(dstPixels, y, dstStride), dstRow, 0, dstStride)
                            For x = 0 To target.Width - 1
                                Dim alpha = scaledRow(x)
                                Dim p = x * 4
                                dstRow(p + 3) = alpha
                                If premultiplied Then
                                    If dstRow(p) > alpha Then dstRow(p) = alpha
                                    If dstRow(p + 1) > alpha Then dstRow(p + 1) = alpha
                                    If dstRow(p + 2) > alpha Then dstRow(p + 2) = alpha
                                End If
                            Next
                            Runtime.InteropServices.Marshal.Copy(
                                dstRow, 0, RowStart(dstPixels, y, dstStride), dstStride)
                        Next
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Hochskalieren", $"Alphakanal nicht uebernommen: {ex.Message}")
            End Try
        End Sub

        ''' <summary>Eine Kachel durch das Modell und nur ihren INNEREN Teil zurueckschreiben -
        ''' derselbe Aufbau wie beim Entrauschen, nur dass Ziel- und Quellraum sich um den
        ''' Massstab unterscheiden.</summary>
        Private Shared Sub UpscaleTile(modelRun As CheckedModelRun, name As String,
                                       source As SKBitmap, target As SKBitmap, scale As Integer,
                                       window As SKRectI, keep As SKRectI)
            Dim w = window.Width, h = window.Height
            Dim layer = w * h
            Dim tensor = New DenseTensor(Of Single)(New Integer() {1, 3, h, w})
            Dim z = tensor.Buffer.Span

            Dim srcStride = source.RowBytes
            Dim row(srcStride - 1) As Byte
            Dim srcPixels = source.GetPixels()
            For yy = 0 To h - 1
                Runtime.InteropServices.Marshal.Copy(
                    RowStart(srcPixels, window.Top + yy, srcStride), row, 0, srcStride)
                Dim line = yy * w
                For xx = 0 To w - 1
                    Dim p = (window.Left + xx) * 4
                    Dim i = line + xx
                    ' BGRA im Speicher, das Modell erwartet RGB in 0 bis 1.
                    z(i) = row(p + 2) / 255.0F
                    z(layer + i) = row(p + 1) / 255.0F
                    z(layer * 2 + i) = row(p) / 255.0F
                Next
            Next

            Using run = modelRun.Run(New List(Of NamedOnnxValue) From {
                    NamedOnnxValue.CreateFromTensor(name, tensor)}, layer * 3,
                    CheckedModelRun.IsVisible(tensor.Buffer, layer * 3))
                Dim output = DirectCast(run.First().Value, DenseTensor(Of Single))
                Dim dims = output.Dimensions.ToArray()
                Dim rh = dims(dims.Length - 2), rw = dims(dims.Length - 1)
                Dim rLayer = rw * rh
                Dim values = output.Buffer.Span
                If values.Length < rLayer * 3 Then Throw New UnusableModelResultException("unbrauchbares Ergebnis: unerwartete Form")

                Dim dstStride = target.RowBytes
                Dim dstPixels = target.GetPixels()
                Dim dstRow(dstStride - 1) As Byte
                For yy = keep.Top * scale To keep.Bottom * scale - 1
                    If yy < 0 OrElse yy >= target.Height Then Continue For
                    Runtime.InteropServices.Marshal.Copy(
                        RowStart(dstPixels, yy, dstStride), dstRow, 0, dstStride)
                    Dim sy = Math.Min(Math.Max(0, yy - window.Top * scale), rh - 1)
                    For xx = keep.Left * scale To keep.Right * scale - 1
                        If xx < 0 OrElse xx >= target.Width Then Continue For
                        Dim sx = Math.Min(Math.Max(0, xx - window.Left * scale), rw - 1)
                        Dim i = sy * rw + sx
                        Dim p = xx * 4
                        ' Volle Deckung. Traegt die Quelle einen Alphakanal, wird er nach dem
                        ' letzten Kachellauf ueber ScaleAlphaInto darueber gelegt. Das steht VOR
                        ' der Pruefung unten: ein uebergangener Bildpunkt darf kein Loch werden.
                        dstRow(p + 3) = 255
                        Dim newRed = values(i) * 255.0F
                        Dim newGreen = values(rLayer + i) * 255.0F
                        Dim newBlue = values(rLayer * 2 + i) * 255.0F
                        ' Ein einzelner unsinniger Wert darf nicht den Bildpunkt verderben - dann
                        ' bleibt stehen, was dort schon steht, statt einen schwarzen Punkt zu
                        ' setzen. Genau so haelt es der Entrausch-Weg auch.
                        If Single.IsNaN(newRed) OrElse Single.IsNaN(newGreen) OrElse Single.IsNaN(newBlue) Then
                            Continue For
                        End If
                        dstRow(p) = ToByte(newBlue)
                        dstRow(p + 1) = ToByte(newGreen)
                        dstRow(p + 2) = ToByte(newRed)
                    Next
                    Runtime.InteropServices.Marshal.Copy(dstRow, 0, RowStart(dstPixels, yy, dstStride), dstStride)
                Next
            End Using
        End Sub

        ''' <summary>Einen gerechneten Kanalwert in eine Stufe zurueckholen. Beschnitten wird in
        ''' Fliesskomma und ERST DANN gerundet: ein Modellwert weit jenseits des Wertebereichs
        ''' wuerde beim Umwandeln in eine Ganzzahl sonst eine Ausnahme werfen.</summary>
        ''' <remarks>Der Fang fuer NaN ist nur noch die letzte Reissleine. Die eigentliche Antwort
        ''' darauf steht beim Aufrufer: dort wird der Bildpunkt uebergangen und behaelt, was er
        ''' hat - hier unten ist das Original nicht mehr bekannt.</remarks>
        Private Shared Function ToByte(value As Single) As Byte
            If Single.IsNaN(value) Then Return 0
            Return CByte(Math.Max(0.0F, Math.Min(255.0F, value)))
        End Function

    End Class

End Namespace
