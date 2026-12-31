Imports System
Imports System.Buffers
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.IO
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform
Imports System.Text.RegularExpressions
Imports System.Text.Json.Serialization
Imports System.Runtime.InteropServices
Imports QRCoder

Namespace Services

    ' Partial: die Gleitkomma-Tonwertkette liegt in ImageProcessorPointOps.vb, die automatische
    ' Bildverbesserung in ImageProcessorAutoAdjust.vb.
    ' Die Datenmodelle standen bis 2026-08-06 im Kopf dieser Datei und liegen jetzt daneben:
    ' ImageAnnotationModels.vb (Objekte), ImageMaskModels.vb (Masken),
    ' ImageAdjustmentsModels.vb (Rezept).
    Partial Public Class ImageProcessor

        ''' SKPaint trug bis SkiaSharp 2 die Schrift selbst. Sein interner Ersatz-SKFont hat
        ''' LinearMetrics=True - ein frisch erzeugter SKFont dagegen False, was Textbreiten und das
        ''' Rendering messbar verändert (geprüft: identische Bytes erst mit LinearMetrics=True).
        Private Shared Function CreateFont(fontFamily As String, fontSize As Single,
                                           Optional bold As Boolean = False, Optional italic As Boolean = False) As SKFont
            Return New SKFont(GetTypeface(fontFamily, bold, italic), fontSize) With {.LinearMetrics = True}
        End Function

        ''' SkiaSharp hat SKFilterQuality zugunsten von SKSamplingOptions abgekündigt. Diese Werte sind
        ''' exakt die, auf die SkiaSharp die alten Stufen intern abbildet (siehe SkiaExtensions.ToSamplingOptions):
        ''' High = kubisch (Mitchell), Medium = linear mit Mipmaps.
        ''' Friend: auch PrintService skaliert Bilder auf die Druckseite und braucht dieselbe Abtastung.
        Friend Shared ReadOnly SamplingHigh As New SKSamplingOptions(SKCubicResampler.Mitchell)

        ''' Die mittlere Stufe derselben Abbildung. Friend, weil die Gesichtsausschnitte der
        ''' Infoleiste und der Personenverwaltung sie brauchen: ein Feld von 88 Punkten rechtfertigt
        ''' die kubische Abtastung nicht, und ohne ausdrueckliche Angabe faellt es auf Nearest.
        Friend Shared ReadOnly SamplingMedium As New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)

        ''' <summary>Ein Bild UEBER den Bildpunkten der Bitmap, ohne sie zu kopieren.
        '''
        ''' SKCanvas.DrawBitmap legt je Aufruf ein SKImage aus der Bitmap an, und das ist bei einer
        ''' veraenderlichen Bitmap eine Kopie ALLER ihrer Bildpunkte (nachgeschlagen im Paket), auch
        ''' wenn nur ein Ausschnitt gezeichnet wird. Gemessen an 24 Megapixeln 39 ms je Aufruf
        ''' gegen 15 ms; wer aus dem vollen Arbeitsbild einen kleinen Ausschnitt holt, zahlt die
        ''' Kopie des ganzen Bildes.
        '''
        ''' NUR FUER SOFORTIGES ZEICHNEN AUF EINE RASTERFLAECHE. Das Bild gilt, solange die Bitmap
        ''' lebt und niemand in sie schreibt. Eine Flaeche, die erst spaeter ausfuehrt (PDF, Karte),
        ''' braucht weiter die Kopie, ebenso das Zeichnen einer Bitmap in sich selbst.</summary>
        Private Shared Function ShareBitmapPixels(bitmap As SKBitmap) As SKImage
            Dim pixmap = bitmap.PeekPixels()
            If pixmap Is Nothing Then Return SKImage.FromBitmap(bitmap)
            Using pixmap
                Return If(SKImage.FromPixels(pixmap), SKImage.FromBitmap(bitmap))
            End Using
        End Function

        ''' <summary>Wie SKCanvas.DrawBitmap, aber ohne die Kopie der Bitmap
        ''' (siehe <see cref="ShareBitmapPixels"/> fuer die Bedingungen).</summary>
        Friend Shared Sub DrawBitmapShared(canvas As SKCanvas, bitmap As SKBitmap, x As Single, y As Single,
                                           Optional paint As SKPaint = Nothing)
            Using image = ShareBitmapPixels(bitmap)
                canvas.DrawImage(image, x, y, paint)
            End Using
        End Sub

        ''' <summary>Dasselbe fuer einen Ausschnitt der Bitmap in ein Zielrechteck.</summary>
        Friend Shared Sub DrawBitmapShared(canvas As SKCanvas, bitmap As SKBitmap, source As SKRect, dest As SKRect,
                                           Optional paint As SKPaint = Nothing)
            Using image = ShareBitmapPixels(bitmap)
                canvas.DrawImage(image, source, dest, paint)
            End Using
        End Sub

        ''' Zeichnet eine Bitmap mit ausdrücklicher Abtastung. SKCanvas.DrawBitmap kennt keine
        ''' SKSamplingOptions-Überladung, DrawImage schon - ohne sie fiele die Skalierung auf
        ''' Nearest zurück, weil SKSamplingOptions.Default nicht filtert.
        ''' Gezeichnet wird ueber den Bildpunkten der Bitmap, ohne Kopie (ShareBitmapPixels und seine
        ''' Bedingungen). copyPixels verlangt die Kopie: fuer eine Flaeche, die erst spaeter ausfuehrt
        ''' (die PDF-Seite beim Druck).
        Friend Shared Sub DrawBitmapSampled(canvas As SKCanvas, bitmap As SKBitmap, source As SKRect, dest As SKRect,
                                             sampling As SKSamplingOptions, paint As SKPaint,
                                             Optional copyPixels As Boolean = False)
            Using image = If(copyPixels, SKImage.FromBitmap(bitmap), ShareBitmapPixels(bitmap))
                canvas.DrawImage(image, source, dest, sampling, paint)
            End Using
        End Sub

        ''' <summary>Schreibt einzelne Bildpunkte wie <see cref="SKBitmap.SetPixel"/>, aber ohne dessen
        ''' Kosten, wo das Ergebnis nachweislich dasselbe ist.
        '''
        ''' SetPixel legt bei JEDEM Aufruf eine Zeichenflaeche an, liest die Bildbeschreibung aus der
        ''' nativen Bibliothek und zeichnet einen Punkt mit normaler Ueberblendung - gemessen rund
        ''' 700 ns je Punkt. Eine DECKENDE Farbe ersetzt dabei den Punkt einfach; genau diesen Fall
        ''' schreibt der Schreiber direkt in den Speicher, sofort, damit ein folgendes GetPixel ihn
        ''' sieht. Alles andere - halbtransparente Farbe (die ueberblendet), ein anderer Farbtyp als
        ''' BGRA/RGBA oder ein Farbraum ausser sRGB (dort rechnet Skia die Farbe um) - geht weiter
        ''' ueber SetPixel. Abgesichert durch die Pruefung "Punktschreiber: dasselbe Ergebnis wie
        ''' SetPixel".
        '''
        ''' Die Bitmap darf sich waehrend der Lebensdauer nicht in Groesse oder Speicher aendern.</summary>
        Friend NotInheritable Class PixelWriter
            Private ReadOnly _bitmap As SKBitmap
            Private ReadOnly _pixels As IntPtr
            Private ReadOnly _stride As Integer
            Private ReadOnly _width As Integer
            Private ReadOnly _height As Integer
            Private ReadOnly _direct As Boolean
            Private ReadOnly _bgra As Boolean

            Public Sub New(bitmap As SKBitmap)
                _bitmap = bitmap
                If bitmap Is Nothing Then Return
                Dim info = bitmap.Info
                _width = info.Width
                _height = info.Height
                _bgra = info.ColorType = SKColorType.Bgra8888
                Dim srgb = info.ColorSpace Is Nothing OrElse info.ColorSpace.IsSrgb
                _pixels = bitmap.GetPixels()
                _stride = bitmap.RowBytes
                _direct = srgb AndAlso _pixels <> IntPtr.Zero AndAlso
                          (_bgra OrElse info.ColorType = SKColorType.Rgba8888) AndAlso _stride >= _width * 4
            End Sub

            Public Sub SetPixel(x As Integer, y As Integer, color As SKColor)
                If Not _direct OrElse color.Alpha <> 255 Then
                    _bitmap.SetPixel(x, y, color)
                    Return
                End If
                ' Dieselben Grenzen wie SetPixel, mit derselben Ausnahme.
                If x < 0 OrElse x >= _width Then Throw New ArgumentOutOfRangeException(NameOf(x))
                If y < 0 OrElse y >= _height Then Throw New ArgumentOutOfRangeException(NameOf(y))
                Dim first = If(_bgra, color.Blue, color.Red)
                Dim third = If(_bgra, color.Red, color.Blue)
                Dim value = CInt(first) Or (CInt(color.Green) << 8) Or (CInt(third) << 16) Or (&HFF << 24)
                Marshal.WriteInt32(_pixels, y * _stride + x * 4, value)
            End Sub
        End Class

        ''' Friend wie die Rechteck-Fassung darueber: das Vergleichsmodell zeichnet sein Gesicht
        ''' ueber eine gesetzte Matrix und braucht deshalb genau diese Ueberladung.
        Friend Shared Sub DrawBitmapSampled(canvas As SKCanvas, bitmap As SKBitmap, x As Single, y As Single,
                                             sampling As SKSamplingOptions, paint As SKPaint)
            Using image = ShareBitmapPixels(bitmap)
                canvas.DrawImage(image, x, y, sampling, paint)
            End Using
        End Sub

        ''' <summary>Ab so vielen Punkten im Ziel zeichnet DrawSampledAntialiasedInBands auf
        ''' mehreren Kernen; darunter lohnt die eigene Deckungsmaske nicht.</summary>
        Private Const BandedGeometryMinPixels As Integer = 262144

        ''' <summary>Zeilen je Band in DrawSampledAntialiasedInBands.</summary>
        Private Const BandedGeometryRows As Integer = 64

        ''' <summary>Dasselbe wie ein DrawBitmapSampled(canvas, source, x, y, SamplingHigh) mit
        ''' Kantenglaettung auf <paramref name="canvas"/> (Matrix und Ausschnitt so, wie sie dort
        ''' stehen), aber auf mehreren Kernen. Gedacht fuer Geradestellen und Perspektive: Skia
        ''' rechnet die kubische Abtastung eines gedrehten Bildes auf einem Faden, gemessen an einer
        ''' Vorschau von 3072 Punkten rund 200 ms mit 8 Bit und rund eine Sekunde mit 16 Bit.
        '''
        ''' Einfach in Baendern mit Ausschnitt zu zeichnen ist NICHT dasselbe: stutzt ein Ausschnitt
        ''' die schraege Bildkante, rechnet Skia ihre Kantenglaettung mit anderer Rundung, an der
        ''' Kante wichen Punkte um bis zu 27 Stufen ab (siehe auch ClipCanvasToOccupied). Deshalb in
        ''' drei Schritten. Die Deckung der Bildkante entsteht einmal am Stueck, als einfarbiges
        ''' Rechteck mit derselben Matrix, demselben Ausschnitt und Kantenglaettung in eine
        ''' Alpha8-Maske (wenige Millisekunden, die Flaeche ist einfarbig). Die Baender zeichnen diese
        ''' Maske mit dem Bild als Shader, mit genau der Gesamtmatrix, die Skia selbst fuer das Bild
        ''' ansetzt: jeder Punkt mit voller oder ohne Deckung ist damit fertig. An Punkten mit
        ''' Teildeckung verrechnet Skia die Kante eines halbdurchsichtigen Bildes aber anders als die
        ''' Maske, um eine Stufe (an einer Vorschau rund drei von hundert Faellen). Diese Punkte
        ''' zeichnet zuletzt die Zeichnung am Stueck selbst nach, beschnitten auf sie
        ''' (BuildCoverageEdgePath); das sind nur die Punkte entlang der Kante. Byte fuer Byte
        ''' dasselbe, gemessen an Winkeln, Perspektiven, Leinwandarten, ungeraden Massen, 8 und
        ''' 16 Bit, Alphaverlauf und Zeilenausschnitt (Geometriemessung skia und zufall; Pruefung
        ''' "Geometrie: Geradestellen und Perspektive in Baendern bytegleich zum Lauf am Stueck").
        '''
        ''' False, wenn der Weg nicht greift (kleines Ziel, leerer Ausschnitt, Pruefschalter, keine
        ''' Flaeche ueber dem Ziel); dann zeichnet der Aufrufer wie bisher am Stueck.</summary>
        Private Shared Function DrawSampledAntialiasedInBands(canvas As SKCanvas, target As SKBitmap, source As SKBitmap,
                                                              x As Single, y As Single) As Boolean
            If SerialGeometryForChecks OrElse canvas Is Nothing OrElse target Is Nothing OrElse source Is Nothing Then Return False
            Dim info = target.Info
            If CLng(info.Width) * info.Height < BandedGeometryMinPixels Then Return False
            Dim clip = canvas.DeviceClipBounds
            If clip.Width <= 0 OrElse clip.Height <= 0 Then Return False
            Dim pixels = target.GetPixels()
            If pixels = IntPtr.Zero Then Return False
            Dim rowBytes = target.RowBytes
            Dim matrix = canvas.TotalMatrix
            Dim destination = SKRect.Create(x, y, source.Width, source.Height)

            Using cover = New SKBitmap(New SKImageInfo(info.Width, info.Height, SKColorType.Alpha8, SKAlphaType.Premul))
                If cover.GetPixels() = IntPtr.Zero Then Return False
                Using coverCanvas = New SKCanvas(cover)
                    coverCanvas.Clear(SKColors.Transparent)
                    If clip.Left > 0 OrElse clip.Top > 0 OrElse clip.Right < info.Width OrElse clip.Bottom < info.Height Then
                        coverCanvas.ClipRect(New SKRect(clip.Left, clip.Top, clip.Right, clip.Bottom))
                    End If
                    coverCanvas.SetMatrix(matrix)
                    Using white = New SKPaint With {.IsAntialias = True, .Color = SKColors.White}
                        coverCanvas.DrawRect(destination, white)
                    End Using
                End Using

                ' Die Gesamtmatrix des Bildes, wie Skia sie fuer DrawImage an (x, y) bildet.
                Dim local = matrix.PreConcat(SKMatrix.CreateTranslation(x, y))
                Dim bandCount = (clip.Height + BandedGeometryRows - 1) \ BandedGeometryRows
                Dim failed = 0
                Using image = ShareBitmapPixels(source)
                    Using coverImage = ShareBitmapPixels(cover)
                        Using shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SamplingHigh, local)
                            Parallel.For(0, bandCount,
                                Sub(band)
                                    Using surface = SKSurface.Create(info, pixels, rowBytes)
                                        If surface Is Nothing Then
                                            Interlocked.Exchange(failed, 1)
                                            Return
                                        End If
                                        Dim top = clip.Top + band * BandedGeometryRows
                                        surface.Canvas.ClipRect(New SKRect(clip.Left, top, clip.Right, Math.Min(clip.Bottom, top + BandedGeometryRows)))
                                        Using paint = New SKPaint With {.Shader = shader}
                                            surface.Canvas.DrawImage(coverImage, 0, 0, paint)
                                        End Using
                                    End Using
                                End Sub)
                        End Using
                    End Using
                    ' Eine Flaeche kam nicht zustande: das Ziel ist unvollstaendig und wird ganz neu
                    ' gezeichnet. Leeren genuegt, der Aufrufer zeichnet am Stueck darueber.
                    If failed <> 0 Then
                        Using clear = New SKCanvas(target)
                            clear.Clear(SKColors.Transparent)
                        End Using
                        Return False
                    End If

                    ' Die Kante am Stueck nachzeichnen: Punkte mit Teildeckung, Wechsel der Deckung
                    ' und ein Punkt Rand darum werden geleert und mit genau der Zeichnung des
                    ' Aufrufers neu gezeichnet, beschnitten auf diese Punkte. Ein Ausschnitt aus
                    ' Rechtecken ganzer Punkte ist fuer Skia eine Region; sie aendert die Rechnung der
                    ' Kantenglaettung nicht, nur wohin geschrieben wird, und der Shader rechnet nur dort.
                    Using edge = BuildCoverageEdgePath(cover, clip)
                        canvas.Save()
                        canvas.ResetMatrix()
                        canvas.ClipPath(edge, SKClipOperation.Intersect, False)
                        canvas.Clear(SKColors.Transparent)
                        canvas.SetMatrix(matrix)
                        Using paint = New SKPaint With {.IsAntialias = True}
                            canvas.DrawImage(image, x, y, SamplingHigh, paint)
                        End Using
                        canvas.Restore()
                    End Using
                End Using
            End Using
            target.NotifyPixelsChanged()
            Return True
        End Function

        ''' <summary>Die Punkte der Bildkante in einer Deckungsmaske als Pfad aus Rechtecken ganzer
        ''' Punkte, je Zeile ein Rechteck je Strecke: Punkte mit Teildeckung und Punkte, an denen die
        ''' Deckung zum linken oder oberen Nachbarn zwischen leer, teilweise und voll wechselt, um
        ''' einen Punkt in jede Richtung erweitert. Dazu je ein Punkt in der linken oberen und der
        ''' rechten unteren Ecke von <paramref name="clip"/>, dem Ausschnitt der Zeichnung: so hat
        ''' der Ausschnitt dieselben Grenzen wie ohne die Kante. Lagen die Ecken ausserhalb eines
        ''' Zeilenausschnitts, wurde er enger, und Skia glaettete die Kante wieder anders (bis zu
        ''' acht Stufen, Geometriemessung zufall).</summary>
        Private Shared Function BuildCoverageEdgePath(cover As SKBitmap, clip As SKRectI) As SKPath
            Dim w = cover.Width, h = cover.Height, stride = cover.RowBytes
            Dim bytes(stride * h - 1) As Byte
            Marshal.Copy(cover.GetPixels(), bytes, 0, bytes.Length)
            ' Waagerecht erweitert; jede Zeile schreibt nur in ihre eigene Zeile.
            Dim wide(w * h - 1) As Byte
            ForEachRow(w, h,
                Sub(row As Integer)
                    Dim own = row * stride, above = (row - 1) * stride, mark = row * w
                    For col = 0 To w - 1
                        Dim v = bytes(own + col)
                        Dim isEdge = v <> 0 AndAlso v <> 255
                        If Not isEdge AndAlso col > 0 Then
                            Dim l = bytes(own + col - 1)
                            isEdge = (v = 0) <> (l = 0) OrElse (v = 255) <> (l = 255)
                        End If
                        If Not isEdge AndAlso row > 0 Then
                            Dim t = bytes(above + col)
                            isEdge = (v = 0) <> (t = 0) OrElse (v = 255) <> (t = 255)
                        End If
                        If isEdge Then
                            If col > 0 Then wide(mark + col - 1) = 1
                            wide(mark + col) = 1
                            If col < w - 1 Then wide(mark + col + 1) = 1
                        End If
                    Next
                End Sub)
            ' Senkrecht erweitert und in Strecken zerlegt, je Zeile fuer sich.
            Dim runs(h - 1) As List(Of Integer)
            ForEachRow(w, h,
                Sub(row As Integer)
                    Dim list As List(Of Integer) = Nothing
                    Dim first = Math.Max(0, row - 1), last = Math.Min(h - 1, row + 1)
                    Dim start = -1
                    For col = 0 To w
                        Dim marked = False
                        If col < w Then
                            For r = first To last
                                If wide(r * w + col) <> 0 Then
                                    marked = True
                                    Exit For
                                End If
                            Next
                        End If
                        If marked AndAlso start < 0 Then start = col
                        If Not marked AndAlso start >= 0 Then
                            If list Is Nothing Then list = New List(Of Integer)()
                            list.Add(start)
                            list.Add(col)
                            start = -1
                        End If
                    Next
                    runs(row) = list
                End Sub)
            Dim path = New SKPath()
            For row = 0 To h - 1
                Dim list = runs(row)
                If list Is Nothing Then Continue For
                For i = 0 To list.Count - 1 Step 2
                    path.AddRect(New SKRect(list(i), row, list(i + 1), row + 1))
                Next
            Next
            path.AddRect(New SKRect(clip.Left, clip.Top, clip.Left + 1, clip.Top + 1))
            path.AddRect(New SKRect(clip.Right - 1, clip.Bottom - 1, clip.Right, clip.Bottom))
            Return path
        End Function


        ' Cache des zuletzt berechneten Bildes VOR dem Einzeichnen der Objekte (Annotations).
        ' Beim Live-Verschieben/Bearbeiten eines Objekts ändert sich nur dieser letzte Schritt,
        ' daher muss die teure Pipeline (Belichtung, Kurven, Filter, Schärfen, ...) nicht jedes
        ' Mal neu durchlaufen werden - nur bei der Vorschau (previewSource), nicht beim finalen
        ' Export/Speichern, das immer frisch vom Originalbild rechnet.
        Private Shared ReadOnly _baseCacheLock As New Object()
        Private Shared _baseCacheKey As String = Nothing
        Private Shared _baseCacheSourceRef As SKBitmap = Nothing
        Private Shared _baseCacheBitmap As SKBitmap = Nothing
        ' 1, wenn ClearBaseCache die Sperre belegt fand; siehe dort.
        Private Shared _baseCacheClearPending As Integer

        ''' <summary>DIE QUELLE KANN SICH AENDERN, OHNE EINE ANDERE ZU WERDEN. Das Arbeitsbild wird
        ''' beim Backen einer Region IN DERSELBEN Bitmap-Instanz veraendert; die Vorschau-Ableitung
        ''' zieht dabei Stueck fuer Stueck nach (WorkingImageService.CommitRegion). Der
        ''' Referenzvergleich auf die Quelle merkt davon nichts, und der Rezept-Schluessel erst
        ''' recht nicht - der Cache hielt das Bild von VOR der Aenderung fuer gueltig.
        '''
        ''' Sichtbar wurde das beim Ausschneiden mit anschliessendem Einfuegen: der ausgeschnittene
        ''' Bereich stand doppelt da, einmal als eingefuegtes Objekt und einmal noch im Hintergrund,
        ''' weil die schnellen Wege ihre Komposition auf dem alten Basisbild aufbauten
        ''' (Nutzerbefund). Erst ein Vollrender raeumte ihn weg.
        '''
        ''' Der Zaehler ist die fehlende Angabe: wer die Bildpunkte der Quelle anfasst, erhoeht ihn,
        ''' und der Cache gilt nur fuer den Stand, mit dem er gebaut wurde.</summary>
        Private Shared _baseSourceStamp As Long = 0
        Private Shared _baseCacheSourceStamp As Long = -1
        ' Der Zwischenstand VOR den Maskenebenen, mit eigenem Schluessel (derselbe Bauplan ohne den
        ' Maskenanteil). Er haengt an derselben Quelle und demselben Stempel wie der Basis-Cache.
        Private Shared _preMaskBitmap As SKBitmap = Nothing
        Private Shared _preMaskKey As String = Nothing
        ' Ton/Farbe vor den raeumlichen Details. Der Detail-Cache darunter ist der seit langem
        ' vorhandene _preMaskBitmap: er liegt nach Details/Effekten, aber vor Maskenebenen.
        Private Shared _toneCacheBitmap As SKBitmap = Nothing
        Private Shared _toneCacheKey As String = Nothing

        ''' <summary>Eine fortlaufende Nummer je Quellbitmap, solange sie lebt. Der Hashwert des Objekts
        ''' taugt dafuer nicht: er ist nicht eindeutig, und ein neues Bild mit gleichem Rezept bekaeme
        ''' sonst die Textur des alten (Weg 4).</summary>
        Private Shared ReadOnly _sourceIdentities As New Runtime.CompilerServices.ConditionalWeakTable(Of SKBitmap, Object)()
        Private Shared _nextSourceIdentity As Long = 0

        Friend Shared Function SourceIdentity(source As SKBitmap) As Long
            Return CLng(_sourceIdentities.GetValue(source, Function(b) Interlocked.Increment(_nextSourceIdentity)))
        End Function

        ''' <summary>Meldet, dass die Bildpunkte der Vorschauquelle sich geaendert haben, ohne dass
        ''' eine neue Bitmap entstanden ist.</summary>
        Public Shared Sub MarkBaseSourceChanged()
            Interlocked.Increment(_baseSourceStamp)
        End Sub

        ''' <summary>Warum ein Objekt-Region-Render kein Patch liefern konnte. Busy darf kurz
        ''' wiederholt werden; Stale braucht zwingend einen neuen Vollrender, weil nur dieser den
        ''' Basis-Cache mit den aktuellen Bildanpassungen aufbauen kann.</summary>
        Public Enum AnnotationPatchCacheState
            Unknown = 0
            Current = 1
            Busy = 2
            Stale = 3
        End Enum

        ' Zweiter Cache neben dem Base-Cache: das Basisbild MIT allen Raster-Strichen (Pinsel/Radierer),
        ' in Preview-Auflösung. Damit muss beim Malen nur das NEUE Strichsegment nachgezeichnet werden,
        ' statt alle Striche pro Maus-Batch neu zu rendern. Der Zustand + die Zeichenlogik liegen in
        ' RasterCompositeCache; hier werden die öffentlichen Einstiege unter _baseCacheLock gehalten und
        ' das gültige Base-Bitmap hereingereicht (siehe TryRenderRasterPaintIncrementalPatch).

        ' Ersetzt SKBitmap.Decode(path) an den Stellen, die das tatsächlich bearbeitete Foto laden
        ' (nicht Icons/Sticker-Assets oder reine Pixel-Statistik) - korrigiert die EXIF-Orientierung
        ' einmalig an der Quelle, damit die gesamte Anpassungs-/Export-Pipeline darauf aufbaut.
        ''' Liefert den zu dekodierenden Bild-Stream für einen Pfad: bei RAW die eingebettete
        ''' JPEG-Vorschau (RawPreviewService), bei PSD/PSB das zusammengesetzte Gesamtbild, sonst
        ''' die Datei direkt.
        '''
        ''' ACHTUNG - das ist NICHT mehr der einzige RAW-Weg: DecodeOriented versucht ZUERST die
        ''' echte RAW-Entwicklung über das System-libraw (volles Demosaic mit Kamera-Weißabgleich,
        ''' und landet erst dann hier. Diese Funktion ist also der
        ''' RÜCKFALL, wenn libraw fehlt oder die Datei nicht entwickelt werden kann.
        ''' Der Satz "Bearbeitung wirkt bei RAW nur auf die eingebettete Vorschau" stimmt seit der
        ''' libraw-Anbindung nur noch für diesen Rückfall.
        '''
        ''' Unverändert gilt: die RAW-Datei wird nie als Schreibziel berührt - Speichern schreibt
        ''' immer in eine neue Zieldatei, Reglerstände gehen in das .fpxmp-Sidecar.
        '''
        ''' largestPreview: bei einer RAW die groesste eingebettete Vorschau statt der schnellen, fuer
        ''' eine Ausgabe ohne Entwicklung.
        Private Shared Function OpenSourceStream(path As String, Optional largestPreview As Boolean = False) As Stream
            If RawPreviewService.IsSupportedRaw(path) Then
                ' Hier ist LibRaw schon gescheitert (DecodeOriented); ein gewoehnliches TIFF unter
                ' RAW-Endung liest dann der TIFF-Leser (siehe RawPreviewService.PlainImageKind).
                Dim small As MemoryStream = Nothing
                Dim preview = If(RawPreviewService.ExtractDisplayPreview(path, small, largestPreview), small)
                Return If(preview Is Nothing, RawPreviewService.PlainTiffFallback(path), UprightUnlessJpeg(path, preview))
            End If
            ' ICO ist ein Container, den SkiaSharp nicht kennt - hier als PNG hereingereicht.
            If IcoPreviewService.IsSupportedIco(path) Then Return IcoPreviewService.ExtractPreview(path)
            ' PSD/PSB nur-lesend: das zusammengesetzte Gesamtbild als PNG (siehe PsdPreviewService).
            If PsdPreviewService.IsSupportedPsd(path) Then Return PsdPreviewService.ExtractPreview(path)
            ' HEIC/HEIF/AVIF kann SkiaSharp nicht - libheif liefert es als PNG herein (nur lesend,
            ' siehe HeifDecodeService), ohne Dekoder das eingebettete JPEG-Vorschaubild. Fehlt
            ' beides, faellt es auf den normalen Datei-Strom zurueck; der Decode scheitert dann wie
            ' bisher sichtbar statt still falsch.
            If HeifDecodeService.CanRead(path) Then
                Dim heif = HeifDecodeService.ExtractPreview(path)
                If heif IsNot Nothing Then Return heif
            End If
            ' JPEG XL ebenso, ueber libjxl (siehe JxlDecodeService).
            If JxlDecodeService.IsSupportedJxl(path) AndAlso JxlDecodeService.IsAvailable Then
                Dim jxl = JxlDecodeService.ExtractPreview(path)
                If jxl IsNot Nothing Then Return jxl
            End If
            ' TIFF kann SkiaSharp ebenfalls nicht - LibTiff.NET liefert es als PNG herein.
            If TiffPreviewService.IsSupportedTiff(path) Then
                Dim tiff = TiffPreviewService.ExtractPreview(path)
                If tiff IsNot Nothing Then Return tiff
            End If
            ' JPEG 2000 kennt Skia nicht, OpenJPEG schon.
            If Jpeg2000DecodeService.IsSupportedJpeg2000(path) AndAlso Jpeg2000DecodeService.IsAvailable Then
                Dim jp2 = Jpeg2000DecodeService.ExtractPreview(path)
                If jp2 IsNot Nothing Then Return jp2
            End If
            ' .kra und .ora: das Gesamtbild aus dem ZIP-Behaelter (LayeredArchivePreviewService);
            ' das ZIP selbst kann kein Codec lesen, also nie der Dateistrom.
            If LayeredArchivePreviewService.IsSupportedLayeredArchive(path) Then Return LayeredArchivePreviewService.ExtractPreview(path)
            ' Affinity: hier gibt es nur eine kleine Vorschau, und die darf nie als das Bild der
            ' Datei herauskommen (Druck, Collage, Export). Kein Bild ist die richtige Antwort; der
            ' Editor arbeitet auf einem eigenen Grundbild (AffinityImportService).
            If AffinityPreviewService.IsSupportedAffinity(path) Then Return Nothing
            Return File.OpenRead(path)
        End Function

        ''' <summary>Der Weg zum fertigen Bild für Ausgabewege (Drucken, PDF): wie DecodeOriented,
        ''' aber .fpx-Projekte werden aus Basisbild + Rezept gerendert statt als ZIP an den Codec
        ''' gereicht - dort kam bisher Nothing zurück, was in einer leeren Seite endete. Der Aufrufer
        ''' übernimmt das SKBitmap.</summary>
        Friend Shared Function DecodeForOutput(path As String, Optional developRaw As Boolean = True) As SKBitmap
            If FpxService.IsFpx(path) Then Return RenderFpxFullResolution(path)
            Return DecodeOriented(path, developRaw)
        End Function

        ''' <summary>Wie <see cref="DecodeForOutput"/>, wendet aber zusätzlich ein danebenliegendes
        ''' Rezept an: Druck und Collage zeigen damit die BEARBEITETE Fassung - also das Bild, das
        ''' der Nutzer im Editor gespeichert hat, statt der rohen Quelle daneben.
        '''
        ''' Bewusst NICHT in DecodeForOutput selbst: die automatische Bildverbesserung misst dort
        ''' die unbearbeitete Quelle und dürfte das Rezept nicht schon eingerechnet bekommen.</summary>
        ''' <param name="developRaw">Nur wirksam, solange KEIN Rezept vorliegt. Mit Rezept wird immer
        ''' entwickelt - die eingebettete Vorschau wäre dort schlicht das falsche Bild.</param>
        ''' <param name="applyPendingBaked">Sollen vermerkte, aber noch nicht in den Pixeln
        ''' steckende Vorgaenge (Objektentfernen, Retusche, Striche, Entrauschen mit Modell) mitgerechnet
        ''' werden? Vorgabe NEIN, und das mit Absicht: es kostet Minuten je Bild, und wer eine
        ''' Vorschau aufbaut, wartet nicht minutenlang. Die Ausgabewege fragen den Nutzer und geben
        ''' seine Antwort hier herein.</param>
        ''' <param name="withDeep">Fuer die Ausgabe in 16 Bit: das Ergebnis traegt sein tiefes Bild als
        ''' Begleiter (ImageProcessorDeep.vb), wenn die Quelle eine RAW ist und die Kette es bis ans
        ''' Ende mitrechnet. Der Aufrufer gibt es mit DropDeep frei, bevor er das Bild freigibt.</param>
        ''' <param name="refuseUnreadable">Nothing liefern, wenn neben der Datei eine Bearbeitung liegt, die
        ''' sich nicht lesen laesst. Fuer jeden Weg, der ein Bild AUSGIBT: ohne das kaeme es still
        ''' unbearbeitet heraus. Eine Vorschau laesst es aus und zeigt die Quelle.</param>
        ''' <param name="outcome">Nimmt auf, welche gespeicherten Schritte trotz
        ''' <paramref name="applyPendingBaked"/> nicht im Bild sind (<see cref="SaveOutcome.MissesSavedSteps"/>).</param>
        Friend Shared Function DecodeDevelopedForOutput(path As String, Optional developRaw As Boolean = True,
                                                        Optional applyPendingBaked As Boolean = False,
                                                        Optional withDeep As Boolean = False,
                                                        Optional refuseUnreadable As Boolean = False,
                                                        Optional outcome As SaveOutcome = Nothing) As SKBitmap
            If FpxService.IsFpx(path) Then Return RenderFpxFullResolution(path, applyPendingBaked, outcome:=outcome)

            Dim rezept As ImageAdjustments = Nothing
            If RawSidecarService.ReadRecipeBeside(path, rezept) = RawSidecarService.SidecarReadResult.Unreadable AndAlso
               refuseUnreadable Then Return Nothing

            ' Ohne Rezept die rohe Quelle, mit Rezept der Decode fuer die Kette (mit der Belichtung
            ' in der RAW-Stufe).
            If rezept Is Nothing Then
                Dim plain = DecodeForAdjustments(path, Nothing, developRaw)
                If withDeep AndAlso plain IsNot Nothing Then AttachDeepRawSource(plain, path, Nothing, developRaw)
                Return plain
            End If
            ' Das Rezept, wie es in der Datei steht: der Decode unten ersetzt die Variable durch
            ' das Rezept fuer die Kette, das tiefe Bild braucht die Angaben der RAW-Stufe.
            Dim rawStageRecipe = rezept
            ' Ein Entrauschen mit Modell kostet wie die gebackenen Vorgaenge Zeit und laeuft deshalb
            ' nur mit derselben Zustimmung (CountPathsWithPendingBakedOperations zaehlt es mit). Eine
            ' passende .fpdnz braucht keine: sie wird immer geladen, auch ohne Modell.
            If applyPendingBaked Then
                If Not PrepareRecipeModelDenoise(path, rezept) AndAlso outcome IsNot Nothing Then outcome.DenoiseFailed = True
            Else
                LoadRecipeModelDenoiseFile(path, rezept)
            End If
            Dim decoded = DecodeForRender(path, rezept, rezept, True)
            If decoded Is Nothing Then Return Nothing
            Using decoded
                ' Die gebackenen Vorgaenge gehoeren VOR die Reglerkette - sie sind Teil des Bildes,
                ' nicht eine Stufe darauf. Das Entfernen etwa arbeitet auf dem entwickelten Bild
                ' und nicht auf einem, dem schon Kontrast und Klarheit angetan wurden.
                Dim input = decoded
                Dim reapplied As SKBitmap = Nothing
                Try
                    If applyPendingBaked Then
                        reapplied = ApplyPendingBakedOperations(decoded, rezept, outcome:=outcome)
                        If reapplied IsNot Nothing Then input = reapplied
                    End If
                    If withDeep Then
                        If reapplied Is Nothing Then
                            AttachDeepRawSource(decoded, path, rawStageRecipe, True)
                        Else
                            AttachDeepEditedRawSource(reapplied, path, rawStageRecipe, True)
                        End If
                    End If
                    Return ProcessBitmap(input, rezept)
                Finally
                    DropDeep(decoded)
                    If reapplied IsNot Nothing Then
                        DropDeep(reapplied)
                        reapplied.Dispose()
                    End If
                End Try
            End Using
        End Function

        ''' <summary>Wie <see cref="DecodeDevelopedForOutput"/>, aber nur zum Ansehen in klein (Vorschau
        ''' der Collage, Telefon): eine RAW ohne Rezept kommt mit ihrer schnellen Vorschau statt der
        ''' groessten.</summary>
        Friend Shared Function DecodeDevelopedForDisplay(path As String, developRaw As Boolean,
                                                         Optional applyPendingBaked As Boolean = False) As SKBitmap
            Dim recipe As ImageAdjustments = Nothing
            If Not developRaw AndAlso RawPreviewService.IsSupportedRaw(path) Then
                RawSidecarService.ReadRecipeBeside(path, recipe)
                If recipe Is Nothing Then Return DecodeFastPreview(path)
            End If
            Return DecodeDevelopedForOutput(path, developRaw, applyPendingBaked)
        End Function

        ''' <summary>Wie viele dieser Dateien tragen einen offenen Vorgang? Fuer die Frage vor dem
        ''' Drucken oder vor einer Collage: "es dauert laenger" muss man begruenden koennen, und bei
        ''' null betroffenen Bildern wird gar nicht erst gefragt. Ein Eintrag darf der Schluessel einer
        ''' Variante sein, dann zaehlt deren Bearbeitung.</summary>
        Public Shared Function CountPathsWithPendingBakedOperations(paths As IEnumerable(Of String)) As Integer
            If paths Is Nothing Then Return 0
            Dim count = 0
            For Each path In paths
                If String.IsNullOrWhiteSpace(path) Then Continue For
                If FpxService.IsFpx(path) Then
                    If FpxService.HasPendingPixelEdits(path) Then count += 1
                    Continue For
                End If
                If Not RawSidecarService.HasRecipeBeside(path) Then Continue For
                Dim recipe = RawSidecarService.TryRead(path)
                If HasPendingBakedOperations(recipe) OrElse NeedsModelDenoiseRun(VariantKey.FileOf(path), recipe) Then count += 1
            Next
            Return count
        End Function

        ''' <summary>Liegt in diesem Rezept ein Vorgang, der in die PIXEL gehoert, aber in den Pixeln
        ''' daneben NICHT steckt?
        '''
        ''' Mehrere Vorgaenge fallen darunter, und alle haben dasselbe Problem: sie lassen sich
        ''' nicht als Regler ausdruecken, sondern nur rechnen. Bei einer .fpx liegen ihre Pixel im
        ''' Buendel und ueberleben; neben einem RAW oder PSD liegt nur das Rezept, und die Pixel
        ''' entstehen bei jedem Oeffnen neu aus den Sensordaten.
        '''
        ''' Entrauschen am fertigen Bild, Objektentfernen und Hochskalieren stehen dafuer in
        ''' <see cref="ImageAdjustments.BakedOperations"/>. Das Entrauschen einer RAW gehoert nicht
        ''' dazu, es ist eine Einstellung der RAW-Stufe (ImageAdjustments.RawModelDenoise).
        ''' Retusche und Pinselstriche standen schon immer im Rezept - sie wurden nur nirgends wieder
        ''' angewandt, womit sie neben einem RAW genauso still verlorengingen. Deshalb zaehlen sie
        ''' hier mit.
        '''
        ''' Ein Vorgang, der in einem Projekt neben Offenem schon im Arbeitsbild steckt
        ''' (BakedOperation.InWorkingImage), zaehlt nicht.</summary>
        Public Shared Function HasPendingBakedOperations(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.BakedOperationsApplied Then Return False
            If adj.BakedOperations IsNot Nothing AndAlso adj.BakedOperations.Any(Function(o) o Is Nothing OrElse Not o.InWorkingImage) Then Return True
            If adj.RetouchSpots IsNot Nothing AndAlso adj.RetouchSpots.Count > 0 Then Return True
            If adj.RasterPaintStrokes IsNot Nothing AndAlso adj.RasterPaintStrokes.Count > 0 Then Return True
            Return False
        End Function

        ''' <summary>Was offen ist, in Worten - fuer die Frage vor dem Anwenden. Eine Frage, die nur
        ''' "es liegt etwas an" sagt, kann niemand beantworten.</summary>
        Public Shared Function DescribePendingBakedOperations(adj As ImageAdjustments) As String
            If Not HasPendingBakedOperations(adj) Then Return ""
            Dim parts As New List(Of String)()
            Dim denoiseCount = 0, removalCount = 0
            If adj.BakedOperations IsNot Nothing Then
                For Each op In adj.BakedOperations
                    If op Is Nothing OrElse op.InWorkingImage Then Continue For
                    If IsDenoiseOperation(op) Then
                        denoiseCount += 1
                    ElseIf String.Equals(op.Kind, BakedOperation.KindObjectRemoval, StringComparison.OrdinalIgnoreCase) Then
                        removalCount += 1
                    End If
                Next
            End If
            Dim upscaleCount = 0
            If adj.BakedOperations IsNot Nothing Then
                For Each op In adj.BakedOperations
                    If op IsNot Nothing AndAlso Not op.InWorkingImage AndAlso
                       String.Equals(op.Kind, BakedOperation.KindUpscale, StringComparison.OrdinalIgnoreCase) Then
                        upscaleCount += 1
                    End If
                Next
            End If
            If denoiseCount > 0 Then parts.Add(LocalizationService.T("Entrauschen"))
            If upscaleCount > 0 Then parts.Add(LocalizationService.T("Hochskalieren"))
            If removalCount = 1 Then
                parts.Add(LocalizationService.T("Objekt entfernen"))
            ElseIf removalCount > 1 Then
                parts.Add(String.Format(LocalizationService.T("Objekt entfernen ({0} Stellen)"), removalCount))
            End If
            If adj.RetouchSpots IsNot Nothing AndAlso adj.RetouchSpots.Count > 0 Then
                parts.Add(LocalizationService.T("Retusche"))
            End If
            If adj.RasterPaintStrokes IsNot Nothing AndAlso adj.RasterPaintStrokes.Count > 0 Then
                parts.Add(LocalizationService.T("Pinsel"))
            End If
            Return String.Join(", ", parts)
        End Function

        ''' <summary>Die offenen Vorgaenge auf ein frisch entwickeltes Bild nachziehen. Zurueck kommt
        ''' ein NEUES Bitmap, das der Aufrufer uebernimmt - oder Nothing, wenn nichts zu tun war oder
        ''' nichts gelungen ist; dann behaelt der Aufrufer sein eigenes.
        '''
        ''' DIE EINZIGE STELLE, die das tut. Nicht aus Ordnungsliebe: waeren es zwei, koennte ein
        ''' Bild durch beide laufen, und ein zweimal gefuelltes Bild sieht
        ''' man erst, wenn man es nebeneinanderlegt.
        '''
        ''' REIHENFOLGE. Zuerst Entrauschen, Entfernen und Hochskalieren in der Reihenfolge, in der sie
        ''' gemacht wurden, danach Retusche und Striche. Das Entrauschen gehoert nach vorn, weil es
        ''' das ganze Bild anfasst. Das Entrauschen einer RAW steckt schon im Decode davor.
        '''
        ''' FEHLT EIN MODELL, wird der Vorgang UEBERSPRUNGEN und der Rest trotzdem gemacht. Alles
        ''' abzubrechen hiesse, wegen eines fehlenden Modells auch die Retusche zu verlieren.</summary>
        ''' <param name="cancel">Abbruch durch den Nutzer. Hier laufen dieselben Modelle wie beim
        ''' ersten Mal, also dauert es genauso lange - und ein Abbruch muss genauso gehen. Bricht
        ''' einer der Vorgaenge ab, wird der GANZE Nachzug verworfen: ein Bild mit dem Entfernen,
        ''' aber ohne die Retusche waere ein Zustand, den niemand bestellt hat.</param>
        ''' <param name="outcome">Wer speichert, erfaehrt hier, was ausgefallen ist
        ''' (SaveOutcome.UpscaleFailed, DenoiseFailed, EditsFailed, FailedOperations).</param>
        Friend Shared Function ApplyPendingBakedOperations(source As SKBitmap, adj As ImageAdjustments,
                                                           Optional cancel As Threading.CancellationToken = Nothing,
                                                           Optional outcome As SaveOutcome = Nothing) As SKBitmap
            If source Is Nothing OrElse Not HasPendingBakedOperations(adj) Then Return Nothing

            Dim current = source
            Dim owned = False
            Try
                If adj.BakedOperations IsNot Nothing Then
                    For index = 0 To adj.BakedOperations.Count - 1
                        Dim op = adj.BakedOperations(index)
                        ' Was schon im Arbeitsbild steckt, liefe sonst ein zweites Mal darueber.
                        If op Is Nothing OrElse op.InWorkingImage Then Continue For
                        If cancel.IsCancellationRequested Then
                            If owned Then current.Dispose()
                            Return Nothing
                        End If
                        If IsDenoiseOperation(op) Then
                            Dim cleaned = RunBakedDenoise(current, op, cancel)
                            If cleaned Is Nothing AndAlso outcome IsNot Nothing AndAlso Not cancel.IsCancellationRequested Then
                                outcome.DenoiseFailed = True
                                outcome.FailedOperations.Add(index)
                            End If
                            current = ReplaceBitmapOwned(current, cleaned, owned)
                        ElseIf IsObjectRemovalOperation(op) Then
                            Dim filled = RunBakedObjectRemoval(current, op, cancel)
                            ' Ohne Maske war nichts zu entfernen.
                            If filled Is Nothing AndAlso op.Mask IsNot Nothing AndAlso outcome IsNot Nothing AndAlso
                               Not cancel.IsCancellationRequested Then
                                outcome.EditsFailed = True
                                outcome.FailedOperations.Add(index)
                            End If
                            current = ReplaceBitmapOwned(current, filled, owned)
                        ElseIf String.Equals(op.Kind, BakedOperation.KindUpscale, StringComparison.OrdinalIgnoreCase) Then
                            ' Der EINZIGE Vorgang hier, der die BILDMASSE aendert. Das geht, weil
                            ' diese Stufe das ganze Bitmap tauscht und VOR der Reglerkette liegt:
                            ' ein Beschnitt steht als Prozentwert im Rezept, eine Maske
                            ' aufloesungsunabhaengig, und eine Groessenaenderung dahinter rechnet
                            ' auf ihr eigenes Zielmass. Faellt er aus, bleibt das Bild in seiner
                            ' Groesse - siehe RunBakedUpscale.
                            Dim enlarged = RunBakedUpscale(current, op, cancel)
                            If enlarged Is Nothing AndAlso outcome IsNot Nothing AndAlso
                               Not cancel.IsCancellationRequested Then
                                outcome.UpscaleFailed = True
                                outcome.FailedOperations.Add(index)
                            End If
                            current = ReplaceBitmapOwned(current, enlarged, owned)
                        End If
                    Next
                End If
                If cancel.IsCancellationRequested Then
                    If owned Then current.Dispose()
                    Return Nothing
                End If

                ' Retusche und Striche zeichnen IN das Bild statt ein neues zu liefern. Solange noch
                ' die fremde Quelle dasteht, muss sie deshalb erst kopiert werden - hineinzumalen
                ' hiesse, dem Aufrufer sein eigenes Bild unter den Haenden zu veraendern.
                Dim hasSpots = adj.RetouchSpots IsNot Nothing AndAlso adj.RetouchSpots.Count > 0
                Dim hasStrokes = adj.RasterPaintStrokes IsNot Nothing AndAlso adj.RasterPaintStrokes.Count > 0
                If hasSpots OrElse hasStrokes Then
                    If Not owned Then
                        Dim copy = CopyBitmap(current)
                        If copy IsNot Nothing Then
                            current = copy
                            owned = True
                        ElseIf outcome IsNot Nothing Then
                            outcome.EditsFailed = True
                        End If
                    End If
                    If owned Then
                        Dim baseW = If(adj.SourceWidthPixels > 0, adj.SourceWidthPixels, current.Width)
                        Dim baseH = If(adj.SourceHeightPixels > 0, adj.SourceHeightPixels, current.Height)
                        If hasSpots Then
                            ApplyRetouchSpotsInPlace(current, current, adj.RetouchSpots, baseW, baseH)
                        End If
                        If hasStrokes Then
                            Using canvas = New SKCanvas(current)
                                NoteRasterTarget(canvas, current)
                                Dim drawAdj As New ImageAdjustments With {
                                    .SourceWidthPixels = baseW, .SourceHeightPixels = baseH}
                                For Each stroke In adj.RasterPaintStrokes
                                    If stroke Is Nothing Then Continue For
                                    DrawAnnotationsOnCanvas(canvas, drawAdj, current.Width, current.Height,
                                                            0, 0, current.Width, current.Height,
                                                            New List(Of ImageAnnotation) From {stroke.ToRenderAnnotation()})
                                Next
                            End Using
                        End If
                    End If
                End If

                If Not owned Then Return Nothing
                Return current
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.BakedOperations", ex)
                ' Der ganze Nachzug faellt weg, ein schon gelungenes Hochskalieren mit ihm.
                If outcome IsNot Nothing Then
                    Dim all = If(adj.BakedOperations, New List(Of BakedOperation)())
                    Dim operations = all.Where(Function(o) o IsNot Nothing AndAlso Not o.InWorkingImage).ToList()
                    outcome.FailedOperations.Clear()
                    outcome.FailedOperations.AddRange(Enumerable.Range(0, all.Count).Where(Function(i) all(i) Is Nothing OrElse Not all(i).InWorkingImage))
                    If operations.Any(Function(o) IsUpscaleOperation(o)) Then outcome.UpscaleFailed = True
                    If operations.Any(Function(o) IsDenoiseOperation(o)) Then outcome.DenoiseFailed = True
                    If operations.Any(Function(o) IsObjectRemovalOperation(o)) OrElse
                       (adj.RetouchSpots IsNot Nothing AndAlso adj.RetouchSpots.Count > 0) OrElse
                       (adj.RasterPaintStrokes IsNot Nothing AndAlso adj.RasterPaintStrokes.Count > 0) Then outcome.EditsFailed = True
                End If
                If owned Then current.Dispose()
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein vermerktes Hochskalieren nachziehen. Nothing, wenn es nicht geht - dann
        ''' behaelt der Aufrufer sein Bild in der bisherigen Groesse.
        '''
        ''' KEIN RUECKFALL AUF EIN ANDERES MODELL: der Massstab haengt am Modell, und ein anderes
        ''' liefe auf eine andere Bildgroesse hinaus als in der Sitzung, in der der Vermerk entstand.
        ''' Ein Rezept, das mal die vierfache und mal die zweifache Groesse ergibt, waere schlimmer
        ''' als eines, das die Vergroesserung liegen laesst.</summary>
        Private Shared Function RunBakedUpscale(source As SKBitmap, op As BakedOperation,
                                                cancel As Threading.CancellationToken) As SKBitmap
            If source Is Nothing Then Return Nothing
            If String.IsNullOrWhiteSpace(op.UpscaleModel) Then Return Nothing
            ' GENAU dieses Modell muss da sein. UpscaleModelService.Upscale nimmt sonst das
            ' erstbeste - fuer einen Vermerk waere das falsch, denn der Massstab haengt am Modell.
            If String.IsNullOrEmpty(AiModelService.BestFile(op.UpscaleModel)) Then
                DiagnosticLogService.LogAlways("Hochskalieren",
                    $"Vermerk nennt das Modell '{op.UpscaleModel}', das hier fehlt - die Vergroesserung wird nicht nachgezogen")
                Return Nothing
            End If
            ' Das Modell nimmt nur Bgra8888 - wie beim Entrauschen wird ein anders belegtes Bild
            ' einmal umgelegt, statt den Vorgang wortlos ausfallen zu lassen.
            Dim converted As SKBitmap = Nothing
            Try
                Dim input = source
                If source.ColorType <> SKColorType.Bgra8888 Then
                    converted = New SKBitmap(New SKImageInfo(source.Width, source.Height,
                                                             SKColorType.Bgra8888, source.AlphaType))
                    Using canvas = New SKCanvas(converted)
                        canvas.Clear(SKColors.Transparent)
                        Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                            DrawBitmapShared(canvas, source, 0, 0, paint)
                        End Using
                    End Using
                    input = converted
                End If
                Return UpscaleModelService.Upscale(input, op.UpscaleModel, cancel)
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.RunBakedUpscale", ex)
                Return Nothing
            Finally
                converted?.Dispose()
            End Try
        End Function

        ''' <summary>Ein Entrauschen am fertigen Bild als gebackener Vorgang (Bildmodell). Bei einer
        ''' RAW, die TreeNet kann, steht es nach dem Lesen nicht mehr hier, sondern in der RAW-Stufe
        ''' (DenoiseModelService.MigrateLegacyRecipe).</summary>
        Friend Shared Function IsDenoiseOperation(op As BakedOperation) As Boolean
            Return op IsNot Nothing AndAlso
                   String.Equals(op.Kind, BakedOperation.KindDenoise, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Ein Objektentfernen als gebackener Vorgang.</summary>
        Friend Shared Function IsObjectRemovalOperation(op As BakedOperation) As Boolean
            Return op IsNot Nothing AndAlso
                   String.Equals(op.Kind, BakedOperation.KindObjectRemoval, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Ein Hochskalieren mit Modell als gebackener Vorgang.</summary>
        Friend Shared Function IsUpscaleOperation(op As BakedOperation) As Boolean
            Return op IsNot Nothing AndAlso
                   String.Equals(op.Kind, BakedOperation.KindUpscale, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Traegt das Rezept ein Entrauschen am Bild, das <see cref="ApplyPendingBakedOperations"/>
        ''' auch nachziehen KANN (Bildmodell vorhanden)? Der Stapel fragt danach, ob ein Entrauschen
        ''' schon in den Pixeln steckt.</summary>
        Friend Shared Function HasRunnableDenoiseOperation(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.BakedOperations Is Nothing Then Return False
            Return DenoiseModelService.ImageAvailable AndAlso adj.BakedOperations.Any(Function(o) IsDenoiseOperation(o))
        End Function

        ''' <summary>Ein vermerktes Entrauschen am Bild nachziehen, mit dem Bildmodell. Jeder Vermerk
        ''' ("fast", ein alter "quality" oder leer) rechnet mit ihm: das fruehere gruendliche Modell
        ''' gibt es nicht mehr. Nothing, wenn die Modelldatei fehlt - dann bleibt der Vorgang liegen.</summary>
        Private Shared Function RunBakedDenoise(source As SKBitmap, op As BakedOperation,
                                                cancel As Threading.CancellationToken) As SKBitmap
            If Not DenoiseModelService.ImageAvailable Then
                DiagnosticLogService.LogAlways("Entrauschen", "Bildmodell fehlt - vermerktes Entrauschen wird nicht nachgezogen")
                Return Nothing
            End If
            Return DenoiseModelService.DenoiseImage(source,
                CSng(Math.Max(0.0, Math.Min(100.0, op.DenoiseStrength)) / 100.0), cancel)
        End Function

        ''' <summary>Muesste fuer diese Datei das Modell erst laufen, damit ihr Rezept vollstaendig
        ''' herauskommt? Fuer die Frage vor Druck, Collage und Stapel. Eine passende .fpdnz zaehlt
        ''' nicht: sie ist in Sekunden geladen und braucht keine Zustimmung
        ''' (<see cref="LoadRecipeModelDenoiseFile"/>).</summary>
        Friend Shared Function NeedsModelDenoiseRun(path As String, adj As ImageAdjustments) As Boolean
            Return adj IsNot Nothing AndAlso adj.RawModelDenoise AndAlso DenoiseModelService.AvailableFor(adj.ModelDenoiseMethod()) AndAlso
                   DenoiseModelService.SupportsFile(path) AndAlso
                   Not RawDecodeService.HasModelDenoised(path, adj.ModelDenoiseMethod()) AndAlso
                   Not RawDecodeService.HasMatchingModelDenoiseFile(path, adj.ModelDenoiseMethod())
        End Function

        ''' <summary>Fuer jeden Ausgabeweg, auch OHNE Zustimmung zu den Modelllaeufen: traegt das
        ''' Rezept ein Entrauschen mit Modell und liegt eine passende .fpdnz neben der RAW, wird sie
        ''' geladen. Das ist kein Modelllauf, nur Lesen; ohne Modell ist es der einzige Weg zum
        ''' entrauschten Bild.
        '''
        ''' SCHEITERT DAS LADEN einer Datei, deren Kopf passte (Bruch mitten in den Daten, den erst
        ''' Deflate bemerkt), rechnet das Modell nach, wenn es da ist. Die Rueckfrage vor dem Druck
        ''' ist ja gerade deshalb entfallen, weil die Datei genuegen sollte
        ''' (<see cref="NeedsModelDenoiseRun"/>); ihr Bruch darf dann nicht still ein unentrauschtes
        ''' Bild ergeben. Der Fall ist selten, die Wartezeit der kleinere Schaden. False, wenn auch das
        ''' Nachrechnen scheiterte; eine fehlende .fpdnz ist kein Fehlschlag.</summary>
        Friend Shared Function LoadRecipeModelDenoiseFile(path As String, adj As ImageAdjustments,
                                                          Optional cancel As Threading.CancellationToken = Nothing) As Boolean
            If adj Is Nothing OrElse Not adj.RawModelDenoise Then Return True
            If Not RawPreviewService.IsSupportedRaw(path) Then Return True
            If RawDecodeService.HasModelDenoised(path, adj.ModelDenoiseMethod()) Then Return True
            Dim promised = RawDecodeService.HasMatchingModelDenoiseFile(path, adj.ModelDenoiseMethod())
            If RawDecodeService.LoadModelDenoiseFile(path, adj.ModelDenoiseMethod()) Then Return True
            If Not promised Then Return True
            DiagnosticLogService.LogAlways("Entrauschen", $"{IO.Path.GetFileName(path)}: .fpdnz passte im Kopf, liess sich aber nicht lesen - Modell rechnet nach")
            Return PrepareRecipeModelDenoise(path, adj, cancel)
        End Function

        ''' <summary>Fuer einen Ausgabeweg, der auf das Ergebnis warten darf (Speichern, Stapel,
        ''' Druck, Collage): traegt das Rezept ein Entrauschen mit Modell, das Modell ueber diese
        ''' Datei laufen lassen, damit der folgende Decode es enthaelt. Der Decode selbst rechnet es
        ''' nie (RawDecodeServiceModelDenoise.vb). Fehlt das Modell, passt die Datei nicht oder wird
        ''' abgebrochen, bleibt sie unentrauscht; das Protokoll sagt, warum, und die Rueckgabe ist
        ''' False. True heisst: das Ergebnis liegt bereit, oder das Rezept verlangt keines.</summary>
        Friend Shared Function PrepareRecipeModelDenoise(path As String, adj As ImageAdjustments,
                                                         Optional cancel As Threading.CancellationToken = Nothing) As Boolean
            If adj Is Nothing OrElse Not adj.RawModelDenoise Then Return True
            If Not RawPreviewService.IsSupportedRaw(path) Then Return True
            If RawDecodeService.HasModelDenoised(path, adj.ModelDenoiseMethod()) Then Return True
            ' Eine passende .fpdnz neben der RAW ersetzt das Modell, auch wenn es fehlt.
            If RawDecodeService.LoadModelDenoiseFile(path, adj.ModelDenoiseMethod()) Then Return True
            If Not DenoiseModelService.AvailableFor(adj.ModelDenoiseMethod()) Then
                DiagnosticLogService.LogAlways("Entrauschen",
                    $"{IO.Path.GetFileName(path)}: Modell {adj.ModelDenoiseMethod()} fehlt - ohne Entrauschen")
                Return False
            End If
            Return RawDecodeService.PrepareModelDenoise(path, cancel, adj.ModelDenoiseMethod())
        End Function

        ''' <summary>Ein vermerktes Objektentfernen. Ohne Maske gibt es nichts nachzuziehen - sie IST
        ''' der Auftrag.</summary>
        Private Shared Function RunBakedObjectRemoval(source As SKBitmap, op As BakedOperation,
                                                      cancel As Threading.CancellationToken) As SKBitmap
            If op.Mask Is Nothing Then Return Nothing
            If Not ObjectRemovalService.Available Then Return Nothing
            Using mask = MaskAsSourceBitmap(op.Mask, source.Width, source.Height)
                If mask Is Nothing Then Return Nothing
                Return ObjectRemovalService.Fill(source, mask, cancel)
            End Using
        End Function

        ''' <summary>Eine Rezeptmaske als Alpha8-Bild in der Groesse des Zielbildes.
        '''
        ''' MASSSTAB: die Maske liegt im Raum des ANZEIGEbildes (ImageMask.SourceWidthPixels), das
        ''' Ziel hat die volle Aufloesung der Datei. Bei einem 40-Megapixel-Foto, das auf 1600 Punkte
        ''' heruntergerechnet angezeigt wird, sind das Faktor drei: ohne die Umrechnung landet die
        ''' Maske im linken oberen Viertel und trifft nichts von dem, was sie treffen soll.</summary>
        Friend Shared Function MaskAsSourceBitmap(m As ImageMask, width As Integer, height As Integer) As SKBitmap
            If m Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            ' Den kurzen Weg nimmt nur die EINTEILIGE gemalte Maske. Alles andere - mehrere
            ' Bestandteile oder ein gerechneter Verlauf - geht über den gemeinsamen Rasterisierer,
            ' der die Zielgröße ohnehin entgegennimmt. Vorher las diese Stelle allein den ersten
            ' Bestandteil: die Masken hier sind heute konstruktionsbedingt einteilig, eine
            ' mehrteilige verlöre ihre übrigen Teile aber still.
            If m.ComponentCount > 1 OrElse m.IsGradient OrElse m.InvertResult Then
                Return BuildCombinedMaskRaster(m, width, height)
            End If
            If Not m.HasPixelData Then Return Nothing
            Dim w = m.Right - m.Left, h = m.Bottom - m.Top
            If w <= 0 OrElse h <= 0 Then Return Nothing
            Dim target = New SKBitmap(New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul))
            Try
                Dim sx = If(m.SourceWidthPixels > 0, width / CDbl(m.SourceWidthPixels), 1.0)
                Dim sy = If(m.SourceHeightPixels > 0, height / CDbl(m.SourceHeightPixels), 1.0)
                Using roh = If(m.Raster Is Nothing, Nothing, m.Raster.ToBitmap())
                    If roh Is Nothing Then
                        target.Dispose()
                        Return Nothing
                    End If
                    Using canvas = New SKCanvas(target)
                        canvas.Clear(SKColors.Transparent)
                        Using image = SKImage.FromBitmap(roh)
                            canvas.DrawImage(image, New SKRect(CSng(m.Left * sx), CSng(m.Top * sy),
                                                              CSng((m.Left + w) * sx), CSng((m.Top + h) * sy)),
                                             New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), Nothing)
                        End Using
                    End Using
                End Using
                If m.Inverted Then
                    ' Umgekehrte Auswahl heisst hier: alles ausser dem Markierten. Selten gewollt,
                    ' aber wenn es dasteht, muss es auch gelten.
                    Dim n = width * height
                    Dim buffer(n - 1) As Byte
                    Runtime.InteropServices.Marshal.Copy(target.GetPixels(), buffer, 0, n)
                    For i = 0 To n - 1
                        buffer(i) = CByte(255 - buffer(i))
                    Next
                    Runtime.InteropServices.Marshal.Copy(buffer, 0, target.GetPixels(), n)
                End If
                Return target
            Catch
                target.Dispose()
                Return Nothing
            End Try
        End Function

        ''' <summary>Kostet das Oeffnen dieser Datei genug Zeit, dass der Nutzer es gesagt bekommen
        ''' muss? Formate, die wirklich entwickelt oder gerendert werden, brauchen Sekunden; ein
        ''' gewoehnliches JPEG oder PNG steht sofort da und soll beim Blaettern nicht flackern.
        '''
        ''' <para>EINE Liste fuer beide Ansichten. Der Betrachter hatte sie schon, der Editor eine
        ''' eigene und engere (nur .fpx, RAW und PSD) - und genau die drei fehlenden Formate fielen
        ''' auf: beim Wechsel aus dem Filmstreifen auf ein TIFF sprang die Auswahl sofort weiter,
        ''' die Buehne zeigte aber noch sekundenlang das vorige Bild und kein Ladezeichen. Zwei
        ''' Listen fuer dieselbe Frage waren die Ursache.</para></summary>
        Public Shared Function IsSlowToOpen(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            Return RawPreviewService.IsSupportedRaw(path) OrElse
                   PsdPreviewService.IsSupportedPsd(path) OrElse
                   HeifDecodeService.IsSupportedHeif(path) OrElse
                   JxlDecodeService.IsSupportedJxl(path) OrElse
                   TiffPreviewService.IsSupportedTiff(path) OrElse
                   Jpeg2000DecodeService.IsSupportedJpeg2000(path) OrElse
                   LayeredArchivePreviewService.IsSupportedLayeredArchive(path) OrElse
                   FpxService.IsFpx(path)
        End Function

        ''' <summary>Friend statt Private, damit PrintService dieselbe Dekodier-Route benutzt -
        ''' sie ist die einzige, die RAW/ICO/WebP und die EXIF-Orientierung korrekt behandelt.</summary>
        ''' <param name="developRaw">False = eine RAW-Quelle NICHT entwickeln, sondern ihre
        ''' eingebettete JPEG-Vorschau nehmen. Fuer Stapellaeufe, in denen Geschwindigkeit vor
        ''' Aufloesung geht (Einstellung "RAWs ohne Rezept im Stapel entwickeln"). Auf alles
        ''' andere hat der Schalter keine Wirkung. Es ist die groesste brauchbare Vorschau der Datei.</param>
        ''' <param name="lensChoice">Welche Objektivkorrekturen fuer DIESES Bild gelten. Nothing =
        ''' wie in den Einstellungen vorgegeben. Sie gehoert hierher und nicht in die Reglerkette:
        ''' sie veraendert den DECODE, nicht die Nachbearbeitung.</param>
        ''' <param name="recoverHighlights">Lichter aus den Rohdaten zurueckholen. Gehoert aus
        ''' demselben Grund hierher wie die Objektivkorrektur: sie veraendert den DECODE.</param>
        Friend Shared Function DecodeOriented(path As String, Optional developRaw As Boolean = True,
                                              Optional lensChoice As LensDataService.Wahl = Nothing,
                                              Optional recoverHighlights As Boolean = True) As SKBitmap
            Return DecodeOrientedCore(path, developRaw, lensChoice, recoverHighlights, largestPreview:=Not developRaw)
        End Function

        ''' <summary>Eine RAW ohne Entwickeln, mit der schnellen Vorschau wie im Betrachter statt der
        ''' groessten: wo nur klein gezeigt wird, und immer, wenn sich die RAW nicht entwickeln laesst.
        ''' Eine gespeicherte Bearbeitung rechnet dort mit den Massen dieser Vorschau.</summary>
        Private Shared Function DecodeFastPreview(path As String) As SKBitmap
            Return DecodeOrientedCore(path, False, Nothing, True, largestPreview:=False)
        End Function

        Private Shared Function DecodeOrientedCore(path As String, developRaw As Boolean,
                                                   lensChoice As LensDataService.Wahl,
                                                   recoverHighlights As Boolean,
                                                   largestPreview As Boolean) As SKBitmap
            ' Echte RAW-Entwicklung, wenn das System-libraw da ist: voll aufgelöstes Demosaic mit
            ' Kamera-Weißabgleich statt der eingebetteten JPEG-Vorschau. Liefert der Decode nichts
            ' (defekte Datei, exotisches Format), greift darunter der bisherige Vorschau-Weg.
            ' Lineares Licht (EXR, Radiance, TIFF mit Gleitkomma) traegt keine Vorschau: es wird
            ' immer entwickelt, auch wenn der Aufrufer die Vorschau einer RAW wollte. Ein JPEG oder
            ' PNG mit RAW-Endung ist sicher kein RAW: LibRaw nicht erst fragen, der Vorschauweg
            ' darunter liefert die ganze Datei (RawPreviewService.PlainImageKind).
            If (developRaw OrElse RawDecodeService.IsLinearLightSource(path)) AndAlso
               RawPreviewService.IsSupportedRaw(path) AndAlso RawDecodeService.CanDevelop(path) AndAlso
               Not RawPreviewService.IsJpegOrPngContent(path) Then
                Dim developed = RawDecodeService.TryDecode(path, lensChoice, recoverHighlights)
                If developed IsNot Nothing Then Return developed
                ' Abgebrochen, weil niemand das Ergebnis mehr braucht (RawDecodeService.RunWhileWanted):
                ' dann auch keine Vorschau als Rueckfall.
                If RawDecodeService.IsAbandoned() Then Return Nothing
            ElseIf Not RawPreviewService.IsSupportedRaw(path) Then
                ' Anderes Hauptbild -> der ~180-MB-Entwicklungs-Cache ist stale und kann weg.
                RawDecodeService.ClearCache()
            End If
            ' Formate mit eigenem Leser: das Bitmap direkt, ohne PNG dazwischen. Es ist dasselbe Bild,
            ' das der Weg unten aus dem PNG-Strom laese, mit Farbraum sRGB (siehe
            ' ForeignImageDecoder); eine Wandlung waere also keine. Liefert der Leser nichts, bleibt
            ' es beim alten Weg und damit bei dessen Rueckfall auf die Datei selbst.
            If ForeignImageDecoder.CanDecode(path) Then
                Dim foreign = ForeignImageDecoder.TryDecode(path, If(lensChoice Is Nothing, ImageAdjustments.CurrentHdrStillVersion, lensChoice.HdrStillVersion))
                If foreign IsNot Nothing Then Return foreign
            End If
            ' SKCodec.Create(Stream) übernimmt den Stream, und manche Codecs (insbesondere WebP) schließen
            ' ihn dabei sofort. Ein späteres stream.Seek für den Fallback-Decode wirft dann
            ' ObjectDisposedException - WebP-Quellen ließen sich deshalb weder öffnen noch konvertieren.
            ' Den Inhalt daher einmal in SKData puffern und alle Decode-Pfade daraus bedienen.
            Dim data As SKData
            Using stream = OpenSourceStream(path, largestPreview)
                If stream Is Nothing Then Return Nothing
                data = SKData.Create(stream)
            End Using
            If data Is Nothing Then Return Nothing

            Using data
                Using codec = SKCodec.Create(data)
                    ' Ein JPEG, dessen Rahmen mehr Bildpunkte verspricht, als seine Bytes tragen
                    ' koennen, wird gar nicht erst angelegt (IsImplausibleJpegFrame).
                    If IsImplausibleJpegFrame(codec, data.Size) Then Return Nothing
                    Dim origin = SourceOrigin(path, codec)
                    If origin = SKEncodedOrigin.TopLeft Then
                        ' SKBitmap.Decode nimmt das Profil der Datei in die Bitmap mit. Fehlt dort
                        ' eines, fragt EffectiveProfile das EXIF - sonst liefe ein Adobe-RGB-Bild
                        ' ohne eingebettetes Profil weiter als sRGB durch.
                        Dim decoded = SKBitmap.Decode(data)
                        Return ToManagedSrgb(decoded,
                                             ColorManagementService.EffectivePreviewProfile(decoded?.ColorSpace, data, path))
                    End If

                    Dim info = codec.Info
                    ' Die Zielangabe bleibt farbraumlos, der Decode also unveraendert: der Codec
                    ' liefert die Zahlen so, wie sie in der Datei stehen. Gewandelt wird erst ganz
                    ' am Ende, mit dem Profil aus dem Dateikopf.
                    Dim sourceProfile = ColorManagementService.EffectivePreviewProfile(info.ColorSpace, data, path)
                    Dim decodeInfo = New SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                    Dim original = New SKBitmap(decodeInfo)
                    Dim result = codec.GetPixels(decodeInfo, original.GetPixels())
                    If result <> SKCodecResult.Success AndAlso result <> SKCodecResult.IncompleteInput Then
                        original.Dispose()
                        ' MIT dem oben ermittelten Profil, auch auf diesem Weg: der Rueckfall
                        ' dekodiert nur anders, die Datei ist dieselbe. Ohne das kaeme ausgerechnet
                        ' im Fehlerfall ein Adobe-RGB-Bild unbehandelt heraus.
                        Return ToManagedSrgb(SKBitmap.Decode(data), sourceProfile)
                    End If

                    Dim corrected = ImageOrientationService.ApplyOrientation(original, origin)
                    If Not Object.ReferenceEquals(corrected, original) Then original.Dispose()
                    Return ToManagedSrgb(corrected, sourceProfile)
                End Using
            End Using
        End Function

        ''' Die Antworten von <see cref="HasUndevelopedSource"/> je Datei und Stand: ein Stapel fragt je
        ''' Bild mehrmals, und bei einer kleinen Vorschau kostet die Antwort eine halbe Entwicklung.
        Private Shared ReadOnly _undevelopedSources As New Concurrent.ConcurrentDictionary(Of String, Boolean)(StringComparer.Ordinal)

        ''' <summary>Taugt eine RAW ohne Entwickeln als Bild? Nur mit einer eingebetteten Vorschau, die
        ''' auch dem Betrachter reicht (RawPreviewService.ExtractDisplayPreview). Darunter wird
        ''' entwickelt, ausser das Entwickeln braechte nichts: die Datei laesst sich nicht entwickeln
        ''' oder ihr Bild ist kaum groesser als die Vorschau.</summary>
        Friend Shared Function HasUndevelopedSource(path As String) As Boolean
            If Not RawPreviewService.IsSupportedRaw(path) OrElse RawPreviewService.IsJpegOrPngContent(path) Then Return True
            Dim key As String
            Try
                Dim info As New FileInfo(path)
                key = String.Join("|", path, info.LastWriteTimeUtc.Ticks.ToString(Globalization.CultureInfo.InvariantCulture),
                                  info.Length.ToString(Globalization.CultureInfo.InvariantCulture))
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return False
            End Try
            Dim known = False
            If _undevelopedSources.TryGetValue(key, known) Then Return known
            Dim answer = FindUndevelopedSource(path)
            If _undevelopedSources.Count > 4096 Then _undevelopedSources.Clear()
            _undevelopedSources(key) = answer
            Return answer
        End Function

        ''' Kaum groesser: bis zu einem Viertel mehr lange Kante.
        Private Const BarelyLargerThanPreview As Double = 1.25

        Private Shared Function FindUndevelopedSource(path As String) As Boolean
            Dim small As MemoryStream = Nothing
            Try
                Using embedded = RawPreviewService.ExtractDisplayPreview(path, small)
                    If embedded IsNot Nothing Then Return True
                End Using
                If small Is Nothing Then small = RawPreviewService.PlainTiffFallback(path)
                If small Is Nothing Then Return False
                Using data = SKData.CreateCopy(small.ToArray()), codec = SKCodec.Create(data)
                    If codec Is Nothing Then Return False
                    Dim facts = RawDecodeService.ReadFileMetadata(path)
                    If facts IsNot Nothing AndAlso facts.OrientedWidth > 0 AndAlso
                       Math.Max(facts.OrientedWidth, facts.OrientedHeight) <=
                       Math.Max(codec.Info.Width, codec.Info.Height) * BarelyLargerThanPreview Then Return True
                End Using
                ' Am Entwickeln selbst geprueft, nicht am Dateikopf: scheitert es erst beim Auspacken,
                ' bekaeme die Vorschau sonst Belichtung, Schaerfe und Rauschminderung der RAW.
                Using developed = RawDecodeService.TryRenderPreviewBitmap(path)
                    Return developed Is Nothing
                End Using
            Catch
                Return False
            Finally
                small?.Dispose()
            End Try
        End Function

        ''' Eine Vorschau, die LibRaw als blanke Bildpunkte herausgibt (hier PNG), liegt wie der Sensor.
        ''' Sie wird gleich aufgerichtet: ihr PNG kann keinen Vermerk tragen, und das des TIFF-Lesers
        ''' steht schon richtig (SourceOrigin). Ein JPEG bleibt, wie es ist, Byte fuer Byte.
        Private Shared Function UprightUnlessJpeg(path As String, preview As MemoryStream) As MemoryStream
            Using data = SKData.CreateCopy(preview.ToArray()), codec = SKCodec.Create(data)
                If codec Is Nothing OrElse codec.EncodedFormat = SKEncodedImageFormat.Jpeg Then Return preview
                Dim origin = ImageOrientationService.RawPreviewOrigin(path, codec.EncodedOrigin, codec.Info.Width, codec.Info.Height)
                If origin = SKEncodedOrigin.TopLeft Then Return preview
                Using lying = SKBitmap.Decode(data)
                    If lying Is Nothing Then Return preview
                    Dim upright = ImageOrientationService.ApplyOrientation(lying, origin)
                    Try
                        Dim encoded = PngEncoder.EncodeToStream(upright, PngPurpose.Transient)
                        If encoded Is Nothing Then Return preview
                        preview.Dispose()
                        Return encoded
                    Finally
                        If upright IsNot lying Then upright.Dispose()
                    End Try
                End Using
            End Using
        End Function

        ''' <summary>Die Ausrichtung, nach der ein Bild aus <see cref="OpenSourceStream"/> zu drehen ist.
        ''' Die Vorschau einer RAW traegt oft selbst keine; dann gilt die der RAW, wie im Betrachter und
        ''' in den Kacheln (ImageOrientationService.RawPreviewOrigin). Was unter RAW-Endung nicht als JPEG
        ''' kommt, steht schon aufrecht (TIFF-Leser, UprightUnlessJpeg).</summary>
        Private Shared Function SourceOrigin(path As String, codec As SKCodec) As SKEncodedOrigin
            If codec Is Nothing Then Return SKEncodedOrigin.TopLeft
            If codec.EncodedFormat <> SKEncodedImageFormat.Jpeg OrElse Not RawPreviewService.IsSupportedRaw(path) Then Return codec.EncodedOrigin
            Return ImageOrientationService.RawPreviewOrigin(path, codec.EncodedOrigin, codec.Info.Width, codec.Info.Height)
        End Function

        ''' <summary>Wie oft <see cref="DecodeCodecReduced"/> auf diesem Faden kleiner als die Datei
        ''' dekodiert hat. Fuer den Pruefstand: ein Zuwachs belegt, dass eine Vorschau den schnellen
        ''' Weg nahm. Je Faden, damit eine Pruefung nicht den Decode einer anderen mitzaehlt.</summary>
        <ThreadStatic> Private Shared _reducedDecodeCount As Integer

        Friend Shared ReadOnly Property ReducedDecodeCount As Integer
            Get
                Return _reducedDecodeCount
            End Get
        End Property

        ''' <summary>Die kleinste Groesse, in der der Codec selbst dekodiert und deren lange Kante noch
        ''' mindestens <paramref name="minLongEdge"/> misst; die volle Groesse, wenn keine kleinere
        ''' Stufe reicht. JPEG rechnet dabei im Decoder in Achteln herunter (die DCT wird gleich
        ''' kleiner ausgewertet), WebP ebenso; alle anderen Formate kennen keine kleinere Stufe und
        ''' bleiben in voller Groesse.
        '''
        ''' NIE KLEINER ALS VERLANGT: ein Decode unter der Zielkante waere danach hochzurechnen und
        ''' saehe weicher aus als der volle Weg. Darum aufsteigend die erste Stufe, die reicht.</summary>
        Friend Shared Function ReducedDecodeSize(codec As SKCodec, minLongEdge As Integer) As SKSizeI
            Dim info = codec.Info
            Dim full = New SKSizeI(info.Width, info.Height)
            If minLongEdge <= 0 OrElse Math.Max(info.Width, info.Height) <= minLongEdge Then Return full
            For eighths = 1 To 7
                Dim size = codec.GetScaledDimensions(eighths / 8.0F)
                If size.Width <= 0 OrElse size.Height <= 0 Then Continue For
                If Math.Max(size.Width, size.Height) < minLongEdge Then Continue For
                If size.Width >= info.Width OrElse size.Height >= info.Height Then Return full
                Return size
            Next
            Return full
        End Function

        ''' <summary>Dekodiert in der Groesse aus <see cref="ReducedDecodeSize"/>, sonst genau wie
        ''' <c>SKBitmap.Decode(codec)</c>: Bildaufbau und Farbraum des Codecs, Durchsichtiges
        ''' vormultipliziert. Mit <paramref name="plainBgra"/> statt dessen farbraumlos in Bgra8888,
        ''' wie <see cref="DecodeOriented"/> eine gedrehte Datei liest. Nothing, wenn keine kleinere
        ''' Stufe reicht (dann bleibt es beim gewohnten Weg) oder der Decode scheitert.</summary>
        Friend Shared Function DecodeCodecReduced(codec As SKCodec, minLongEdge As Integer,
                                                  Optional plainBgra As Boolean = False) As SKBitmap
            If codec Is Nothing Then Return Nothing
            Dim size = ReducedDecodeSize(codec, minLongEdge)
            If size.Width >= codec.Info.Width AndAlso size.Height >= codec.Info.Height Then Return Nothing
            Dim decodeInfo As SKImageInfo
            If plainBgra Then
                decodeInfo = New SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Else
                decodeInfo = codec.Info.WithSize(size.Width, size.Height)
                If decodeInfo.AlphaType = SKAlphaType.Unpremul Then decodeInfo = decodeInfo.WithAlphaType(SKAlphaType.Premul)
            End If
            Dim decoded = SKBitmap.Decode(codec, decodeInfo)
            If decoded IsNot Nothing Then _reducedDecodeCount += 1
            Return decoded
        End Function

        ''' <summary>Das unbearbeitete Bild fuer eine Vorschau, gleich im Decoder verkleinert: lange
        ''' Kante mindestens <paramref name="minLongEdge"/>. Dieselbe Quelle, Drehung und
        ''' Farbbehandlung wie <see cref="DecodeOriented"/> ohne Entwicklung, nur ohne das ganze Bild
        ''' in voller Aufloesung: ein Foto mit 40 Megapixeln fuer eine Vorschau mit 2048 Punkten
        ''' ganz zu dekodieren kostete mehr als eine Sekunde und mehrere hundert MB.
        '''
        ''' Nur fuer Dateien, die DecodeOriented unmittelbar an Skia gibt und deren Codec kleiner
        ''' dekodieren kann (JPEG, WebP). RAW, die Formate mit eigenem Leser (HEIF, JPEG XL, TIFF,
        ''' PSD, ICO, JPEG 2000), .fpx und alles, was keine kleinere Stufe kennt, liefern Nothing: der
        ''' Aufrufer nimmt dann den vollen Weg.</summary>
        Friend Shared Function DecodeOrientedReduced(path As String, minLongEdge As Integer) As SKBitmap
            If minLongEdge <= 0 OrElse String.IsNullOrWhiteSpace(path) Then Return Nothing
            If RawPreviewService.IsSupportedRaw(path) OrElse FpxService.IsFpx(path) OrElse
               ForeignImageDecoder.CanDecode(path) OrElse IcoPreviewService.IsSupportedIco(path) OrElse
               PsdPreviewService.IsSupportedPsd(path) OrElse HeifDecodeService.IsSupportedHeif(path) OrElse
               JxlDecodeService.IsSupportedJxl(path) OrElse TiffPreviewService.IsSupportedTiff(path) OrElse
               Jpeg2000DecodeService.IsSupportedJpeg2000(path) Then Return Nothing
            ' Gepuffert wie in DecodeOriented: SKCodec.Create(Stream) schliesst den Strom bei manchen
            ' Formaten, und das EXIF fuer das Farbprofil wird danach noch einmal gelesen.
            Dim data As SKData
            Using stream = File.OpenRead(path)
                data = SKData.Create(stream)
            End Using
            If data Is Nothing Then Return Nothing
            Using data
                Using codec = SKCodec.Create(data)
                    If codec Is Nothing OrElse IsImplausibleJpegFrame(codec, data.Size) Then Return Nothing
                    If codec.EncodedFormat <> SKEncodedImageFormat.Jpeg AndAlso codec.EncodedFormat <> SKEncodedImageFormat.Webp Then Return Nothing
                    If codec.EncodedOrigin = SKEncodedOrigin.TopLeft Then
                        ' Wie SKBitmap.Decode(data) dort: das Profil der Datei bleibt an der Bitmap.
                        Dim plain = DecodeCodecReduced(codec, minLongEdge)
                        If plain Is Nothing Then Return Nothing
                        Return ToManagedSrgb(plain, ColorManagementService.EffectiveProfile(plain.ColorSpace, data))
                    End If
                    ' Gedreht: farbraumlos dekodiert, gewandelt mit dem Profil aus dem Dateikopf.
                    Dim sourceProfile = ColorManagementService.EffectiveProfile(codec.Info.ColorSpace, data)
                    Dim original = DecodeCodecReduced(codec, minLongEdge, plainBgra:=True)
                    If original Is Nothing Then Return Nothing
                    Dim corrected = ImageOrientationService.ApplyOrientation(original, codec.EncodedOrigin)
                    If Not Object.ReferenceEquals(corrected, original) Then original.Dispose()
                    Return ToManagedSrgb(corrected, sourceProfile)
                End Using
            End Using
        End Function

        ''' <summary>Hoechstens so viele Bildpunkte darf ein JPEG je Byte seiner Datei versprechen.
        ''' Jeder 8x8-Block braucht in jedem Verfahren (auch progressiv, wo die AC-Durchgaenge ganze
        ''' Bloecke ueberspringen) mindestens einen Code fuer seinen Gleichanteil, also ein bis zwei
        ''' Bit: mehr als 256 bis 512 Bildpunkte je Byte kann keine echte Datei tragen. 2048 laesst
        ''' den vierfachen Abstand.</summary>
        Friend Const MaxJpegPixelsPerByte As Long = 2048

        ''' <summary>True fuer ein JPEG, dessen Rahmen mehr Bildpunkte angibt, als seine Bytes tragen
        ''' koennen (<see cref="MaxJpegPixelsPerByte"/>). WARUM: Skia legt das Bitmap nach dem Rahmen
        ''' an und fuellt fehlende Zeilen auf; eine Datei von 161 Byte mit dem Rahmen 45000 x 45000
        ''' ergab so ein Bild von 8,1 GB, ab 60000 x 60000 eine Ausnahme. Andere Formate bleiben
        ''' aussen vor: ein PNG mit einem Bit je Punkt packt legitim weit dichter.</summary>
        Friend Shared Function IsImplausibleJpegFrame(codec As SKCodec, encodedBytes As Long) As Boolean
            If codec Is Nothing OrElse codec.EncodedFormat <> SKEncodedImageFormat.Jpeg Then Return False
            Dim pixels = CLng(codec.Info.Width) * CLng(codec.Info.Height)
            Return pixels > Math.Max(1L, encodedBytes) * MaxJpegPixelsPerByte
        End Function

        ''' <summary>Farbmanagement am Ausgang des Decodes: ein abweichendes Profil wird nach sRGB
        ''' gewandelt, alles andere laeuft unveraendert durch (siehe ColorManagementService).
        '''
        ''' Die Freigabe der Vorgaengerbitmap gehoert hierher und nicht an jede Aufrufstelle: sie
        ''' darf NUR erfolgen, wenn tatsaechlich gewandelt wurde.</summary>
        Private Shared Function ToManagedSrgb(decoded As SKBitmap,
                                              Optional sourceProfile As SKColorSpace = Nothing) As SKBitmap
            If decoded Is Nothing Then Return Nothing
            Dim managed = ColorManagementService.ToSrgb(decoded, sourceProfile)
            If Not Object.ReferenceEquals(managed, decoded) Then decoded.Dispose()
            Return managed
        End Function

        ''' <summary>Dekodiert eine Quelle mit allen Einstellungen, die bereits den Decode
        ''' beeinflussen. Damit dürfen Ausgabewege nicht versehentlich nur die Reglerkette,
        ''' aber weder Objektivkorrektur noch RAW-Lichterrettung übernehmen.</summary>
        ''' <remarks>OHNE die Belichtung: das Bild ist das, auf das die Reglerkette die volle
        ''' Belichtung noch anwenden muss. Wer danach die Kette rechnet, nimmt
        ''' <see cref="DecodeForRender"/>, das die Belichtung in die RAW-Stufe legt.</remarks>
        Friend Shared Function DecodeForAdjustments(path As String, adj As ImageAdjustments,
                                                    Optional developRaw As Boolean = True) As SKBitmap
            ' Ein Negativ entwickelt die RAW-Stufe linear (ImageAdjustments.NegativeDevelopsLinear);
            ' die Belichtung gehoert beim Negativ ohnehin nicht in die RAW-Stufe.
            If adj IsNot Nothing AndAlso adj.NegativeDevelopsLinear() Then
                Dim applied = 0.0
                Return DecodeOrientedWithExposure(path, developRaw, LensChoiceFrom(adj), adj.RawHighlightRecovery, 0.0, applied,
                                                  knee:=RawDecodeService.LinearToneKnee)
            End If
            Return DecodeOriented(path, developRaw, LensChoiceFrom(adj),
                                  adj IsNot Nothing AndAlso adj.RawHighlightRecovery)
        End Function

        ''' <summary>Der Decode mit der Belichtung in der Rampe der RAW-Stufe.
        ''' <paramref name="appliedEv"/> sagt, wie viel davon wirklich im Bild steckt: die gewuenschte,
        ''' wenn die Datei ueber die RAW-Stufe kam, sonst 0, etwa wenn LibRaw sie nicht entwickeln kann
        ''' und die eingebettete Vorschau einspringt. Dann muss die Kette die Belichtung rechnen.
        ''' <paramref name="rawDeveloped"/> sagt, ob LibRaw die Datei entwickelt hat, auch ohne
        ''' Belichtung. Wer das wissen muss, fragt hier und nicht den Zwischenspeicher von
        ''' RawDecodeService: der haelt nur ein Bild und gehoert nach dem naechsten Decode einem
        ''' anderen.</summary>
        ''' <remarks>Eigener Name statt einer zweiten Fassung von DecodeOriented: Pruefstand und
        ''' Messwerkzeuge holen DecodeOriented per Reflexion ueber den Namen.</remarks>
        Friend Shared Function DecodeOrientedWithExposure(path As String, developRaw As Boolean,
                                                          lensChoice As LensDataService.Wahl,
                                                          recoverHighlights As Boolean,
                                                          exposureEv As Double,
                                                          ByRef appliedEv As Double,
                                                          Optional ByRef rawDeveloped As Boolean = False,
                                                          Optional knee As Double = RawDecodeService.HighlightRecoveryKnee,
                                                          Optional ByRef rawStage As Boolean = False) As SKBitmap
            appliedEv = 0.0
            rawDeveloped = False
            rawStage = False
            If DevelopsWithLibRaw(path, developRaw) Then
                ' Ohne Belichtung und mit dem Knie ab Werk derselbe Aufruf wie in DecodeOriented.
                Dim developed = RawDecodeService.TryDecode(path, lensChoice, recoverHighlights, knee:=knee, exposureEv:=exposureEv)
                If developed IsNot Nothing Then
                    ' Entwickelt hat LibRaw, aber nur ueber die RAW-Stufe kommen Belichtung und
                    ' Knie an (RawDecodeService.DevelopsThroughRawStage). Sonst rechnet die Kette
                    ' die Belichtung; bis 2026-10-21 meldete dieser Weg sie trotzdem als im Bild,
                    ' und bei einer DNG-Huelle um ein fertiges Bild ging sie verloren.
                    rawDeveloped = True
                    rawStage = RawDecodeService.DevelopsThroughRawStageFor(path, lensChoice)
                    appliedEv = If(rawStage, exposureEv, 0.0)
                    Return developed
                End If
                ' Abgebrochen, weil niemand das Ergebnis mehr braucht (RawDecodeService.RunWhileWanted):
                ' kein Rueckfall, sonst liefe die ganze Kette noch auf der Vorschau.
                If RawDecodeService.IsAbandoned() Then Return Nothing
                ' LibRaw kann die Datei nicht entwickeln: die eingebettete Vorschau, ohne zweiten
                ' Versuch (DecodeOriented faellt mit developRaw auf denselben Weg zurueck).
                Return DecodeFastPreview(path)
            End If
            Return DecodeOriented(path, developRaw, lensChoice, recoverHighlights)
        End Function

        ''' <summary>Geht <see cref="DecodeOrientedWithExposure"/> fuer diese Datei den Weg ueber
        ''' RawDecodeService.TryDecode? Lineares Licht immer entwickelt, siehe DecodeOriented.</summary>
        Friend Shared Function DevelopsWithLibRaw(path As String, developRaw As Boolean) As Boolean
            Return (developRaw OrElse RawDecodeService.IsLinearLightSource(path)) AndAlso
                   RawPreviewService.IsSupportedRaw(path) AndAlso RawDecodeService.CanDevelop(path) AndAlso
                   Not RawPreviewService.IsJpegOrPngContent(path)
        End Function

        ''' <summary>Der Decode fuer einen Render mit der Reglerkette: die Belichtung steckt danach
        ''' in der RAW-Stufe. <paramref name="renderAdj"/> ist das Rezept, mit dem
        ''' die Kette zu rechnen ist: <paramref name="adj"/> selbst, oder eine Kopie, die vermerkt, wie
        ''' viel Belichtung schon im Bild steckt (ImageAdjustments.ExposureInSource). Das uebergebene
        ''' Rezept bleibt unveraendert; es gehoert dem Aufrufer.</summary>
        Friend Shared Function DecodeForRender(path As String, adj As ImageAdjustments,
                                               ByRef renderAdj As ImageAdjustments,
                                               Optional developRaw As Boolean = True) As SKBitmap
            Dim applied = 0.0
            Dim rawStage = False
            Dim decoded = DecodeOrientedWithExposure(path, developRaw, LensChoiceFrom(adj),
                                                     adj IsNot Nothing AndAlso adj.RawHighlightRecovery,
                                                     If(adj Is Nothing, 0.0, adj.RawExposureEv()), applied,
                                                     knee:=If(adj Is Nothing, RawDecodeService.HighlightRecoveryKnee, adj.RawHighlightKnee()),
                                                     rawStage:=rawStage)
            renderAdj = WithExposureInSource(adj, applied, rawStage, ContrastPivotForSource(path, rawStage), path)
            ' Steckt die Belichtung schon in der RAW-Stufe, traegt die Quelle einen Regler, den eine
            ' Protokollebene zuruecknehmen soll. Dann den Ursprung ohne Belichtung dazu, ein zweiter
            ' Decode NACH dem ersten (nie zwei gleichzeitig) und nur, wenn eine solche Ebene wirkt.
            If decoded IsNot Nothing AndAlso applied <> 0.0 AndAlso HasVisibleRestoreLayer(adj) Then
                RegisterRestoreOrigin(decoded, DecodeRestoreOrigin(path, adj, developRaw))
            End If
            Return decoded
        End Function

        ''' <summary>Das Ursprungsbild einer Datei fuer die Protokollebene: derselbe Decode wie fuer das
        ''' Rendern (Objektiv, Lichterrettung, Grundentwicklung), aber ohne Belichtung in der RAW-Stufe,
        ''' denn die Belichtung ist ein Regler.</summary>
        Friend Shared Function DecodeRestoreOrigin(path As String, adj As ImageAdjustments,
                                                   Optional developRaw As Boolean = True) As SKBitmap
            Dim applied = 0.0
            Return DecodeOrientedWithExposure(path, developRaw, LensChoiceFrom(adj),
                                              adj IsNot Nothing AndAlso adj.RawHighlightRecovery, 0.0, applied,
                                              knee:=If(adj Is Nothing, RawDecodeService.HighlightRecoveryKnee, adj.RawHighlightKnee()))
        End Function

        ''' <summary>Der halbgrosse RAW-Decode fuer Kacheln, mit derselben Belichtung in der RAW-Stufe
        ''' wie der volle. Wie <see cref="DecodeForRender"/> meldet <paramref name="renderAdj"/> das
        ''' Rezept fuer die Kette.</summary>
        Friend Shared Function DecodeReducedForRender(path As String, adj As ImageAdjustments,
                                                      ByRef renderAdj As ImageAdjustments) As SKBitmap
            Dim exposureEv = If(adj Is Nothing, 0.0, adj.RawExposureEv())
            Dim decoded = RawDecodeService.TryDecodeThumbnail(path, LensChoiceFrom(adj),
                                                              adj IsNot Nothing AndAlso adj.RawHighlightRecovery, exposureEv,
                                                              If(adj Is Nothing, RawDecodeService.HighlightRecoveryKnee, adj.RawHighlightKnee()))
            Dim rawStage = decoded IsNot Nothing AndAlso RawDecodeService.DevelopsThroughRawStageFor(path, LensChoiceFrom(adj))
            Dim inSource = If(rawStage, exposureEv, 0.0)
            renderAdj = WithExposureInSource(adj, inSource, rawStage, ContrastPivotForSource(path, rawStage), path)
            ' Wie beim vollen Decode: mit Protokollebene der Ursprung ohne Belichtung dazu.
            If decoded IsNot Nothing AndAlso inSource <> 0.0 AndAlso HasVisibleRestoreLayer(adj) Then
                RegisterRestoreOrigin(decoded, RawDecodeService.TryDecodeThumbnail(path, LensChoiceFrom(adj),
                                                                                   adj.RawHighlightRecovery, 0.0,
                                                                                   adj.RawHighlightKnee()))
            End If
            Return decoded
        End Function

        ''' <summary>Das Rezept fuer die Kette zu einem Quellbild, in dem schon
        ''' <paramref name="appliedEv"/> Blendenstufen Belichtung stecken. Stimmt der Vermerk im
        ''' Rezept schon, das Rezept selbst, sonst eine Kopie. Auch ein Vermerk, der aus dem
        ''' Arbeitsbild des Editors stammt, wird ueberschrieben: das Bild hier ist frisch gelesen.
        ''' Ebenso <paramref name="fromRawStage"/>, ob es durch die RAW-Stufe kam
        ''' (ImageAdjustments.SourceFromRawStage), und <paramref name="contrastPivot"/>, der
        ''' Drehpunkt des Kontrasts dieses Bildes (ImageAdjustments.ContrastPivotInSource, 0 ohne).</summary>
        Friend Shared Function WithExposureInSource(adj As ImageAdjustments, appliedEv As Double,
                                                    fromRawStage As Boolean,
                                                    Optional contrastPivot As Double = 0.0,
                                                    Optional sourcePath As String = Nothing) As ImageAdjustments
            ' <sourcePath>: die Datei des Quellbilds, fuer den Weissabgleich mit Kameraprofil
            ' (ImageAdjustments.CameraProfileSourcePath); Nothing laesst den Vermerk, wie er ist.
            If adj Is Nothing Then Return Nothing
            Dim points = CSng(appliedEv * ImageAdjustments.ExposurePointsPerStop)
            ' Nur mit Kameraprofil: ohne bleibt alles wie vorher, auch das Rezept selbst als Rueckgabe.
            Dim wantedPath = If(String.IsNullOrEmpty(adj.CameraProfile), adj.CameraProfileSourcePath,
                                If(sourcePath, adj.CameraProfileSourcePath))
            ' Der Startwert der Belichtung gehoert der Datei; ohne Pfad bleibt der Vermerk.
            Dim startExposure = If(Not fromRawStage, 0.0F,
                                   If(String.IsNullOrEmpty(sourcePath), adj.StartExposureInSource,
                                      ImageAdjustments.StartExposurePoints(sourcePath, adj.ChdkDevelopmentVersion)))
            If adj.ExposureInSource = points AndAlso adj.SourceFromRawStage = fromRawStage AndAlso
               adj.ContrastPivotInSource = contrastPivot AndAlso adj.StartExposureInSource = startExposure AndAlso
               String.Equals(adj.CameraProfileSourcePath, wantedPath, StringComparison.Ordinal) Then Return adj
            Dim copy = adj.Clone()
            copy.ExposureInSource = points
            copy.SourceFromRawStage = fromRawStage
            copy.ContrastPivotInSource = contrastPivot
            copy.StartExposureInSource = startExposure
            copy.CameraProfileSourcePath = If(wantedPath, "")
            Return copy
        End Function

        ''' <summary>Der Drehpunkt des Kontrasts fuer ein Quellbild aus <paramref name="path"/>: der
        ''' des Decodes, wenn es durch die RAW-Stufe kam (<paramref name="fromRawStage"/>), sonst 0.
        ''' Gefragt nach dem Decode, der ihn ablegt (RawDecodeService.ContrastPivotForFile).</summary>
        Friend Shared Function ContrastPivotForSource(path As String, fromRawStage As Boolean) As Double
            If Not fromRawStage OrElse String.IsNullOrEmpty(path) Then Return 0.0
            Return RawDecodeService.ContrastPivotForFile(path)
        End Function

        ''' <summary>Kaeme <paramref name="path"/> beim Entwickeln durch die RAW-Stufe? Dieselbe
        ''' Bedingung wie in <see cref="DecodeOrientedWithExposure"/>, ohne zu dekodieren: fuer ein
        ''' Bild, das schon entwickelt vorliegt (Uebergabe vom Betrachter, eingebackenes Arbeitsbild
        ''' eines Buendels), aber aus dieser Datei stammt. <paramref name="lensChoice"/> traegt die
        ''' Fassung der CHDK-Entwicklung des Rezepts, mit dem das Bild entstand (LensChoiceFrom);
        ''' Nothing heisst ohne Rezept.</summary>
        Friend Shared Function SourceDevelopsThroughRawStage(path As String, lensChoice As LensDataService.Wahl) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Return RawPreviewService.IsSupportedRaw(path) AndAlso RawDecodeService.CanDevelop(path) AndAlso
                   RawDecodeService.DevelopsThroughRawStageFor(path, lensChoice)
        End Function

        ''' TEMPORÄR ( Vorher/Nachher dunkler): protokolliert den Farbraum des rohen
        ''' Datei-Decodes und ob eine Farbkonvertierung nach sRGB den Mittelpixel ändert. So lässt sich
        ''' hart bestätigen, ob die Skia-Pipeline (farbraumlose Zwischen-Bitmaps) gegenüber dem
        ''' Avalonia-Decoder (New Bitmap) einen Helligkeits-/Farbversatz erzeugt. Nach der Auswertung
        ''' wieder entfernen.
        Public Shared Sub LogDecodeColorDiagnostics(path As String)
            Try
                If String.IsNullOrWhiteSpace(path) Then Return
                Dim data As SKData
                Using stream = OpenSourceStream(path)
                    If stream Is Nothing Then Return
                    data = SKData.Create(stream)
                End Using
                If data Is Nothing Then Return
                Using data
                    Using raw = SKBitmap.Decode(data)
                        If raw Is Nothing Then Return
                        Dim cs = raw.ColorSpace
                        Dim csDesc = If(cs Is Nothing, "null", If(cs.IsSrgb, "sRGB", "non-sRGB"))
                        Dim cx = raw.Width \ 2
                        Dim cy = raw.Height \ 2
                        Dim pRaw = raw.GetPixel(cx, cy)

                        ' Ziel farbraumlos (wie der Pipeline-Start via New SKBitmap ohne ColorSpace):
                        Dim pNull As SKColor = pRaw
                        Using drawnNull = New SKBitmap(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                            Using canvas = New SKCanvas(drawnNull)
                                canvas.Clear(SKColors.Transparent)
                                DrawBitmapShared(canvas, raw, 0, 0)
                            End Using
                            pNull = drawnNull.GetPixel(cx, cy)
                        End Using

                        ' Ziel explizit sRGB (farbverwaltet):
                        Dim pSrgb As SKColor = pRaw
                        Dim srgbInfo = New SKImageInfo(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb())
                        Using drawnSrgb = New SKBitmap(srgbInfo)
                            Using canvas = New SKCanvas(drawnSrgb)
                                canvas.Clear(SKColors.Transparent)
                                DrawBitmapShared(canvas, raw, 0, 0)
                            End Using
                            pSrgb = drawnSrgb.GetPixel(cx, cy)
                        End Using

                        DiagnosticLogService.LogAlways("Editor.DecodeColorCheck",
                            $"file={IO.Path.GetFileName(path)} colorType={raw.ColorType} colorSpace={csDesc} " &
                            $"rawCenter=#{pRaw.Red:X2}{pRaw.Green:X2}{pRaw.Blue:X2} " &
                            $"nullTarget=#{pNull.Red:X2}{pNull.Green:X2}{pNull.Blue:X2} " &
                            $"srgbTarget=#{pSrgb.Red:X2}{pSrgb.Green:X2}{pSrgb.Blue:X2} " &
                            $"nullVsSrgbDiffers={pNull <> pSrgb}")
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.DecodeColorCheck", ex)
            End Try
        End Sub

        ''' <param name="preferReducedRawDecode">Nur fuer den Bildvergleich: ein RAW ueber half_size
        ''' statt voll aufgeloest dekodieren. Derselbe Weg wie bei den Kacheln (TryDecodeThumbnail),
        ''' er beruehrt den MRU-Cache des Editors also nicht. Andere Formate und ein RAW, das LibRaw
        ''' nicht halb dekodieren kann, laufen ueber den gewohnten Decode.</param>
        Public Shared Function ApplyAdjustments(sourcePath As String, adj As ImageAdjustments,
                                                Optional preferReducedRawDecode As Boolean = False) As Bitmap
            Dim reduced As SKBitmap = Nothing
            Dim renderAdj = adj
            If preferReducedRawDecode AndAlso RawPreviewService.IsSupportedRaw(sourcePath) Then
                reduced = DecodeReducedForRender(sourcePath, adj, renderAdj)
            End If
            Using original = If(reduced, DecodeForRender(sourcePath, adj, renderAdj))
                If original Is Nothing Then Return Nothing
                ' Braucht das Ergebnis niemand mehr (RawDecodeService.RunWhileWanted, etwa ein Vorlauf
                ' der Nachbarbilder, vor dessen Schleuse jetzt ein echter Auftrag wartet), entfaellt die
                ' Reglerkette: sie hat keinen Abbruch und hielte die Schleuse sonst so lange fest.
                If RawDecodeService.IsAbandoned() Then Return Nothing

                Using processed = ProcessBitmap(original, renderAdj)
                    Return ToAvaloniaBitmap(processed)
                End Using
            End Using
        End Function

        ''' <summary>Obergrenze für das Anzeigebild (composite.png) in einem .fpx-Bündel. Es ist nur
        ''' die schnelle Vorschau für Galerie und Betrachter; die volle Auflösung entsteht beim
        ''' Öffnen wieder aus Basisbild und Rezept. Ohne Deckel wäre jedes Bündel doppelt so groß
        ''' wie nötig.
        '''
        ''' DIESELBE Zahl für JEDEN Schreibweg: Editor, Stapel-Speichern und Collage. Der Editor
        ''' legt seine fertige Vorschau ab, und deren Kantenlänge hängt am Bildschirm (siehe
        ''' PreviewMaxDimension im EditorViewModel). Ohne gemeinsamen Deckel trüge dasselbe Projekt
        ''' an einem 4K-Schirm ein anderes Anzeigebild als an einem kleineren, und der Stapelweg
        ''' wieder ein drittes in voller Auflösung.</summary>
        Public Const FpxCompositeMaxDimension As Integer = 3072

        ''' <summary>Die Vorschaugroesse, fuer die die Rahmen der Zwischenspeicher bemessen sind: Kante
        ''' 3840 bei 3:2. Mehrere Rahmen zaehlen in "so viele Staende an der Vorschau 3840".</summary>
        Friend Const BudgetReferencePreviewPixels As Long = 3840L * 2560L

        Private Shared _previewBudgetPixels As Long

        ''' <summary>Die Flaeche der Vorschau, wenn der Editor sie mit der Karte groesser macht als auf
        ''' dem Prozessorweg (PreviewSizePolicy), sonst 0. Gesetzt vom Editor bei jedem Arbeitsbild.
        ''' Daran wachsen die Rahmen der Zwischenspeicher, die in Vorschaustaenden zaehlen
        ''' (<see cref="PreviewScaledBudget"/>): eine Vorschau in voller Groesse mit 24 MP belegt
        ''' 96 MB je Stand und passte sonst in manchen gar nicht hinein (Staende vor dem Farbrauschen,
        ''' hoechstens 64 MB je Stand) oder verdraengte dort alle anderen. Auf dem Prozessorweg bleibt
        ''' der Wert 0 und jeder Rahmen wie bisher.</summary>
        Friend Shared Property PreviewBudgetPixels As Long
            Get
                Return Threading.Interlocked.Read(_previewBudgetPixels)
            End Get
            Set(value As Long)
                Threading.Interlocked.Exchange(_previewBudgetPixels, Math.Max(0L, value))
            End Set
        End Property

        ''' <summary>Ein Rahmen, der in Vorschaustaenden zaehlt, an die Groesse der Vorschau angepasst:
        ''' unveraendert, solange die Vorschau nicht groesser ist als die, fuer die er bemessen ist,
        ''' sonst im Verhaeltnis der Flaechen groesser. Nie kleiner.</summary>
        Friend Shared Function PreviewScaledBudget(baseBytes As Long) As Long
            Dim pixels = PreviewBudgetPixels
            If pixels <= BudgetReferencePreviewPixels Then Return baseBytes
            Return CLng(Math.Ceiling(baseBytes * (pixels / CDbl(BudgetReferencePreviewPixels))))
        End Function

        ''' <summary>Kodiert ein Bitmap als PNG in einen Speicherstrom, bei Bedarf auf
        ''' <paramref name="maxDimension"/> verkleinert. Der Aufrufer übernimmt den Strom.</summary>
        Friend Shared Function EncodePngStream(bitmap As SKBitmap, Optional maxDimension As Integer = 0) As MemoryStream
            If bitmap Is Nothing Then Return Nothing
            Dim scaled As SKBitmap = Nothing
            Dim source = bitmap
            Try
                If maxDimension > 0 AndAlso (bitmap.Width > maxDimension OrElse bitmap.Height > maxDimension) Then
                    Dim ratio = Math.Min(maxDimension / CDbl(bitmap.Width), maxDimension / CDbl(bitmap.Height))
                    Dim w = Math.Max(1, CInt(Math.Round(bitmap.Width * ratio)))
                    Dim h = Math.Max(1, CInt(Math.Round(bitmap.Height * ratio)))
                    scaled = ResizeBitmapHighQuality(bitmap, w, h)
                    If scaled IsNot Nothing Then source = scaled
                End If

                ' Alle Aufrufer legen das Ergebnis in ein Buendel.
                Return PngEncoder.EncodeToStream(source, PngPurpose.Stored)
            Finally
                scaled?.Dispose()
            End Try
        End Function

        Public Shared Function RenderPngStream(sourcePath As String, adj As ImageAdjustments) As MemoryStream
            Dim decodeMs As Long = 0
            Dim processMs As Long = 0
            Dim encodeMs As Long = 0
            Return RenderPngStream(sourcePath, adj, 0, decodeMs, processMs, encodeMs)
        End Function

        Public Shared Function RenderPngStream(sourcePath As String, adj As ImageAdjustments,
                                               maxDimension As Integer,
                                               ByRef decodeMs As Long, ByRef processMs As Long, ByRef encodeMs As Long,
                                               Optional preferReducedRawDecode As Boolean = False) As MemoryStream
            Dim sw = Diagnostics.Stopwatch.StartNew()
            ' Nur die Kachelpipeline darf den halben RAW-Decode anfordern. Der allgemeine Weg
            ' bleibt voll aufgeloest, damit Editor, Export und Druck nie eine Vorschauauflosung
            ' bekommen. Die Objektivwahl gehoert zum Decode und muss auch fuer die Kachel gelten.
            Dim renderAdj = adj
            Using original = If(preferReducedRawDecode,
                                DecodeReducedForRender(sourcePath, adj, renderAdj),
                                DecodeForRender(sourcePath, adj, renderAdj))
                decodeMs = sw.ElapsedMilliseconds
                If original Is Nothing Then Return Nothing

                Dim workingSource = CreatePreviewWorkingBitmap(original, maxDimension)
                If workingSource Is Nothing Then Return Nothing

                Try
                    sw.Restart()
                    Using processed = ProcessBitmap(workingSource, renderAdj)
                        processMs = sw.ElapsedMilliseconds
                        Return EncodePngStream(processed, encodeMs)
                    End Using
                Finally
                    If Not Object.ReferenceEquals(workingSource, original) Then workingSource.Dispose()
                End Try
            End Using
        End Function

        ''' <summary>Derselbe Weg wie <see cref="RenderPngStream(String, ImageAdjustments, Integer, ByRef Long, ByRef Long, ByRef Long, Boolean)"/>,
        ''' aber das fertige Bild als Bitmap statt als PNG. Fuer Abnehmer, die ohnehin neu kodieren
        ''' (die JPEG-Vorschau des Browsers): ohne Umweg ueber PNG-Kodieren und Skia-Lesen, der
        ''' bei einer Vorschau in Bildschirmgroesse mehr kostete als das Rechnen selbst. Besitz
        ''' beim Aufrufer; Nothing, wenn die Quelle nicht lesbar ist.</summary>
        Public Shared Function RenderPreviewBitmap(sourcePath As String, adj As ImageAdjustments, maxDimension As Integer,
                                                   Optional preferReducedRawDecode As Boolean = False) As SKBitmap
            Dim renderAdj = adj
            Using original = DecodeForPreviewRender(sourcePath, adj, maxDimension, preferReducedRawDecode, renderAdj)
                If original Is Nothing Then Return Nothing
                Dim workingSource = CreatePreviewWorkingBitmap(original, maxDimension)
                If workingSource Is Nothing Then Return Nothing
                Try
                    _fileLongEdge = FileLongEdgeForStructure(sourcePath, renderAdj)
                    Dim processed = ProcessBitmap(workingSource, renderAdj)
                    If processed Is Nothing Then Return Nothing
                    ' Gibt die Kette ihre Eingabe unveraendert zurueck, gehoert diese noch dem Using
                    ' bzw. dem Finally: dann eine eigene Kopie.
                    If Object.ReferenceEquals(processed, original) OrElse Object.ReferenceEquals(processed, workingSource) Then
                        Return CopyBitmap(processed)
                    End If
                    Return processed
                Finally
                    _fileLongEdge = 0
                    If Not Object.ReferenceEquals(workingSource, original) Then workingSource.Dispose()
                End Try
            End Using
        End Function

        ''' <summary>Die Fassung, aus der <see cref="RenderPreviewBitmap"/> eine TIFF zeigt, die gerade mit
        ''' diesen Werten und diesem Profil geschrieben wurde, ohne sie zurueckzulesen
        ''' (<see cref="TiffPreviewService.AsReadBack"/>). Besitz beim Aufrufer; Nothing, wenn es nur ueber
        ''' die Datei geht.</summary>
        Friend Shared Function PreviewSourceFromWritten(written As SKBitmap, icc As Byte(), maxDimension As Integer) As SKBitmap
            Dim original = TiffPreviewService.AsReadBack(written, icc)
            Dim working = CreatePreviewWorkingBitmap(original, maxDimension)
            If Not Object.ReferenceEquals(working, original) Then original.Dispose()
            Return working
        End Function

        ''' <summary>Wie <see cref="RenderPreviewBitmap"/> aus der Datei, von einer Fassung aus
        ''' <see cref="PreviewSourceFromWritten"/>; die bleibt beim Aufrufer.</summary>
        Friend Shared Function RenderPreviewFromSource(source As SKBitmap, sourcePath As String, adj As ImageAdjustments) As SKBitmap
            ' Wie beim Lesen der Datei: ein anderes Bild, das Ergebnis des letzten Entwickelns kann weg.
            RawDecodeService.ClearCache()
            Dim processed = ProcessBitmap(source, WithExposureInSource(adj, 0.0, False, 0.0, sourcePath))
            Return If(Object.ReferenceEquals(processed, source), CopyBitmap(processed), processed)
        End Function

        ''' <summary>Der Decode fuer <see cref="RenderPreviewBitmap"/>.
        '''
        ''' Eine RAW mit <paramref name="preferReducedRawDecode"/> halb aufgeloest
        ''' (<see cref="DecodeReducedForRender"/>), und nur dort: scheitert er, Nothing wie bisher,
        ''' der Aufrufer zeigt dann die eingebettete Vorschau statt voll zu entwickeln. Vorher lief
        ''' auch ein JPEG mit Rezept in diesen RAW-Weg, LibRaw lehnte ab, und der Aufrufer rechnete
        ''' die Kette ersatzweise am ganzen Bild.
        '''
        ''' Alles andere, das Skia selbst kleiner dekodieren kann (JPEG, WebP), kommt gleich in
        ''' Vorschaugroesse aus dem Decoder (<see cref="DecodeOrientedReduced"/>), mindestens so
        ''' gross wie die Arbeitsfassung (<see cref="CreatePreviewWorkingBitmap"/>). Die Kette sieht
        ''' danach dasselbe Bild in derselben Groesse wie auf dem vollen Weg, nur anders verkleinert:
        ''' sie kennt die Groesse der Datei nicht, ihre Radien haengen am Arbeitsbild. Fuer diese
        ''' Formate ist DecodeForRender dasselbe wie DecodeOriented (keine Belichtung in der Quelle,
        ''' keine Protokollebene), das Rezept fuer die Kette also das ohne Belichtung im Bild.
        ''' Sonst der volle Decode.</summary>
        Private Shared Function DecodeForPreviewRender(sourcePath As String, adj As ImageAdjustments, maxDimension As Integer,
                                                       preferReducedRawDecode As Boolean,
                                                       ByRef renderAdj As ImageAdjustments) As SKBitmap
            renderAdj = adj
            If RawPreviewService.IsSupportedRaw(sourcePath) Then
                If preferReducedRawDecode Then Return DecodeReducedForRender(sourcePath, adj, renderAdj)
                Return DecodeForRender(sourcePath, adj, renderAdj)
            End If
            If maxDimension > 0 Then
                Dim reduced = DecodeOrientedReduced(sourcePath, Math.Max(256, maxDimension))
                If reduced IsNot Nothing Then
                    renderAdj = WithExposureInSource(adj, 0.0, False)
                    Return reduced
                End If
            End If
            Return DecodeForRender(sourcePath, adj, renderAdj)
        End Function

        Public Shared Function RenderPngStream(source As SKBitmap, adj As ImageAdjustments,
                                               ByRef processMs As Long, ByRef encodeMs As Long) As MemoryStream
            If source Is Nothing Then Return Nothing
            Dim sw = Diagnostics.Stopwatch.StartNew()
            Using processed = ProcessBitmap(source, adj)
                processMs = sw.ElapsedMilliseconds
                Return EncodePngStream(processed, encodeMs)
            End Using
        End Function

        ''' <summary>Die beiden Bilder des Ebenen-Exports in voller Groesse: das fertige Bild
        ''' (Rueckgabe) und dasselbe ohne Objekte (<paramref name="background"/>, die unterste
        ''' Ebene). Besitz beider beim Aufrufer.
        '''
        ''' EIN DECODE FUER BEIDE. Vorher lief je Bild ein eigener Render ueber einen PNG-Strom:
        ''' die Quelle zweimal dekodiert (eine RAW zweimal entwickelt), jedes Ergebnis als PNG
        ''' kodiert und gleich wieder gelesen. Die Kette rechnet weiter zweimal, einmal je Rezept:
        ''' so bleibt es dieselbe Rechnung wie zuvor.
        '''
        ''' DER PNG-RUNDWEG BLEIBT, WO ER ETWAS TUT. Ein deckendes Bild kommt aus ihm mit denselben
        ''' Bytes zurueck und geht deshalb direkt weiter. Mit Transparenz wandelt er vormultipliziert
        ''' nach gerade und zurueck; ohne ihn koennten einzelne Werte um eine Stufe abweichen, also
        ''' laeuft er dort wie bisher.</summary>
        ''' <param name="working">Das Arbeitsbild mit gebackenem Inhalt als Eingang, oder Nothing:
        ''' dann wird <paramref name="sourcePath"/> dekodiert.</param>
        Friend Shared Function RenderLayeredExportPair(sourcePath As String, working As SKBitmap, adj As ImageAdjustments,
                                                       ByRef background As SKBitmap) As SKBitmap
            background = Nothing
            If adj Is Nothing Then Return Nothing
            Using PlanePoolScope.BeginOutput()
                Dim renderAdj = adj
                Dim decoded As SKBitmap = Nothing
                Dim source = working
                If source Is Nothing Then
                    decoded = DecodeForRender(sourcePath, adj, renderAdj)
                    source = decoded
                End If
                If source Is Nothing Then Return Nothing
                Try
                    Dim withoutObjects = renderAdj.Clone()
                    withoutObjects.Annotations?.Clear()
                    Dim composite = RenderForLayeredExport(source, renderAdj)
                    If composite Is Nothing Then Return Nothing
                    background = RenderForLayeredExport(source, withoutObjects)
                    Return composite
                Finally
                    decoded?.Dispose()
                End Try
            End Using
        End Function

        ''' <summary>Ein Bild fuer <see cref="RenderLayeredExportPair"/>: die Kette, danach nur bei
        ''' Transparenz der PNG-Rundweg.</summary>
        Private Shared Function RenderForLayeredExport(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            Dim processed = ProcessBitmap(source, adj)
            If processed Is Nothing Then Return Nothing
            Dim keep = False
            Try
                If processed.AlphaType = SKAlphaType.Opaque AndAlso
                   (processed.ColorType = SKColorType.Bgra8888 OrElse processed.ColorType = SKColorType.Rgba8888) Then
                    If Object.ReferenceEquals(processed, source) Then Return CopyBitmap(processed)
                    keep = True
                    Return processed
                End If
                Dim encodeMs As Long = 0
                Using stream = EncodePngStream(processed, encodeMs)
                    Return If(stream Is Nothing, Nothing, SKBitmap.Decode(stream))
                End Using
            Finally
                If Not keep AndAlso Not Object.ReferenceEquals(processed, source) Then processed.Dispose()
            End Try
        End Function

        ''' Abgelegt, nicht durchgereicht: der Editor legt das Ergebnis als Anzeigebild ins Buendel.
        ''' Die Miniaturen nehmen denselben Weg, sind aber klein genug, dass die Stufe dort nicht
        ''' ins Gewicht faellt.
        Private Shared Function EncodePngStream(bitmap As SKBitmap, ByRef encodeMs As Long) As MemoryStream
            Dim sw = Diagnostics.Stopwatch.StartNew()
            Dim ms = PngEncoder.EncodeToStream(bitmap, PngPurpose.Stored)
            encodeMs = sw.ElapsedMilliseconds
            Return ms
        End Function

        ''' <summary>Die Objektiv-Wahl aus einem Rezept. Eigene Stelle, damit jeder Weg, der aus
        ''' einem Rezept dekodiert, dieselbe Umsetzung benutzt.</summary>
        Friend Shared Function LensChoiceFrom(adj As ImageAdjustments) As LensDataService.Wahl
            If adj Is Nothing Then Return Nothing
            Return New LensDataService.Wahl With {
                .Distortion = adj.LensDistortion,
                .ChromaticAberration = adj.LensTca,
                .Vignetting = adj.LensVignetting,
                .DistortionStrength = adj.LensDistortionAmount / 100.0,
                .ChromaticAberrationStrength = adj.LensTcaAmount / 100.0,
                .VignettingStrength = adj.LensVignettingAmount / 100.0,
                .LensModel = adj.LensModel,
                .ChromaticAberrationRed = adj.LensTcaRed,
                .ChromaticAberrationBlue = adj.LensTcaBlue,
                .CropSensorEdge = adj.RawSensorEdgeCrop,
                .CropCameraAspect = adj.RawCameraAspectCrop,
                .ModelDenoiseStrength = adj.ModelDenoiseStrengthForDecode(),
                .ModelDenoiseMethod = adj.ModelDenoiseMethod(),
                .ChdkDevelopmentVersion = adj.ChdkDevelopmentVersion,
                .HighlightColorVersion = adj.HighlightColorVersion,
                .CameraVignettingVersion = adj.CameraVignettingVersion,
                .HdrStillVersion = adj.HdrStillVersion,
                .CameraProfile = adj.CameraProfile,
                .CameraProfileName = adj.CameraProfileName,
                .CameraProfileDigest = adj.CameraProfileDigest,
                .CameraProfileToneCurve = adj.CameraProfileToneCurve}
        End Function

        Public Shared Function ApplyAdjustments(source As SKBitmap, adj As ImageAdjustments) As Bitmap
            Return ApplyAdjustments(source, adj, 0)
        End Function

        Public Shared Function ApplyAdjustments(source As SKBitmap, adj As ImageAdjustments, maxDimension As Integer) As Bitmap
            If source Is Nothing Then Return Nothing

            Dim workingSource = CreatePreviewWorkingBitmap(source, maxDimension)
            If workingSource Is Nothing Then Return Nothing

            If Not Object.ReferenceEquals(workingSource, source) Then
                Try
                    Using processed = ProcessBitmap(workingSource, adj)
                        Return ToAvaloniaBitmap(processed)
                    End Using
                Finally
                    workingSource.Dispose()
                End Try
            End If

            Monitor.Enter(_baseCacheLock)
            Try
                Dim baseBitmap = GetOrComputeBaseLocked(workingSource, adj)
                Dim annotated = ApplyAnnotations(baseBitmap, adj)
                Try
                    Return ToAvaloniaBitmap(annotated)
                Finally
                    If Not Object.ReferenceEquals(annotated, baseBitmap) Then annotated.Dispose()
                End Try
            Finally
                ReleaseBaseCacheLock()
            End Try
        End Function

        Public Shared Function RenderPreviewSkBitmap(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing
            Return ProcessBitmap(source, adj)
        End Function

        ''' <summary>Wie <see cref="RenderPreviewSkBitmap"/>, merkt sich aber den Stand nach Geometrie
        ''' und Farbrauschen fuer diese Quelle und nimmt ihn beim naechsten Mal wieder (siehe
        ''' TakeColorNoiseState). Nur fuer eine Quelle, die ueber mehrere Aufrufe dieselbe bleibt,
        ''' wie die des Zoom-Details; sonst kostet es eine Abschrift und verdraengt einen
        ''' brauchbaren Eintrag. Ein eigener Name statt eines weiteren Parameters, weil der
        ''' Pruefstand ProcessBitmap und ProcessBitmapBase ueber Reflexion mit genau zwei Argumenten ruft.</summary>
        Public Shared Function RenderPreviewSkBitmapKeepingColorNoise(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim processed = ProcessBitmapBaseCore(source, adj, useColorNoiseCache:=True)
            Return ReplaceBitmap(processed, ApplyAnnotations(processed, WithAnnotationSourceSpace(adj, source)))
        End Function

        ''' <summary>STUFE 5: Klon der warmen Basis (Pixel-Pipeline INKL. committeter Retusche, OHNE
        ''' Objekte) - das ist exakt das "Zielbild" der Retusche-Live-Puffer. Spart den vollen
        ''' Pipeline-Render, wenn der Cache zur aktuellen Einstellung passt; sonst Nothing.</summary>
        Public Shared Function TryCloneBaseCachedBitmap(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing
            If Not Monitor.TryEnter(_baseCacheLock, 12) Then Return Nothing
            Try
                DrainPendingBaseCacheClearLocked()
                Dim key = ComputeBaseKey(adj)
                If Not Object.ReferenceEquals(_baseCacheSourceRef, source) OrElse
                   Not String.Equals(_baseCacheKey, key, StringComparison.Ordinal) OrElse
                   Interlocked.Read(_baseSourceStamp) <> _baseCacheSourceStamp OrElse
                   _baseCacheBitmap Is Nothing Then
                    Return Nothing
                End If
                Return CloneBitmap(_baseCacheBitmap)
            Finally
                ReleaseBaseCacheLock()
            End Try
        End Function

        ''' <summary>STUFE 2: Szenen-Vollrender als SKBitmap UEBER den Base-Cache (GetOrComputeBaseLocked) -
        ''' im Gegensatz zu RenderPreviewSkBitmap/ProcessBitmap, die den Cache UMGEHEN. Ohne das Waermen
        ''' schlagen ALLE nachfolgenden Region-Renders (TryRenderAnnotationsPatchSkOnCachedBase) dauerhaft
        ''' mit cacheMissOrBusy fehl (Log-Befund). Liefert immer ein eigenes Bitmap
        ''' (Aufrufer disposed).</summary>
        Public Shared Function RenderSceneSkCached(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing
            Monitor.Enter(_baseCacheLock)
            Try
                Dim baseBitmap = GetOrComputeBaseLocked(source, adj)
                Dim annotated = ApplyAnnotations(baseBitmap, adj)
                ' Ohne sichtbare Annotationen liefert ApplyAnnotations die gecachte Basis selbst zurueck -
                ' dann klonen, sonst wuerde der Aufrufer das Cache-Bitmap disposen. WICHTIG: als Rgba8888
                ' (CloneBitmapForAnnotationComposite), damit die Szene IMMER dasselbe Pixelformat hat wie
                ' der ApplyAnnotations-Ausgang - der Display-Blit kopiert rohe Bytes und wuerde bei
                ' gemischten Formaten Rot/Blau vertauschen.
                If Object.ReferenceEquals(annotated, baseBitmap) Then Return CloneBitmapForAnnotationComposite(baseBitmap)
                Return annotated
            Finally
                ' Ein ClearBaseCache, das waehrend dieses Renders kam, gilt auch fuer sein Ergebnis.
                ReleaseBaseCacheLock()
            End Try
        End Function

        ''' <summary>Rendert eine fertige Szene ohne Editor-Zwischenspeicher in voller Aufloesung.
        '''
        ''' Der Editor zeichnet den unteren Stapel in die Szene und legt die einfachen Objekte des
        ''' oberen Stapels anschliessend aus dem Objekt-Cache darueber. Dieser Weg muss auch fuer
        ''' Datei, Export und Viewer gelten: bei eigener Verzerrung und Drehung ist das Aufbringen
        ''' der Verzerrung vor bzw. nach der Drehung sichtbar verschieden. Eine reine
        ''' <see cref="ProcessBitmap"/>-Ausgabe konnte deshalb von der Editor-Szene abweichen.
        ''' </summary>
        Public Shared Function RenderSceneFullResolution(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing

            ' Die Dateipipeline bekommt oft ein Rezept ohne Quellmasse. Der Editor setzt diese
            ' Masse schon beim Erzeugen seines Szenenrezepts; hier wird derselbe Bezug hergestellt.
            Dim compositorAdjustments = WithAnnotationSourceSpace(If(adj, New ImageAdjustments()).Clone(), source)
            Dim bakedAdjustments = compositorAdjustments.Clone()
            If bakedAdjustments.Annotations IsNot Nothing Then
                Dim startIndex = OverlaySceneRenderer.ComputeCompositorStartIndex(compositorAdjustments)
                For i = startIndex To bakedAdjustments.Annotations.Count - 1
                    Dim annotation = bakedAdjustments.Annotations(i)
                    If annotation IsNot Nothing AndAlso OverlaySceneRenderer.IsOverlayAnnotation(annotation) Then
                        annotation.IsVisible = False
                    End If
                Next
            End If

            Dim scene = ProcessBitmap(source, bakedAdjustments)
            If scene Is Nothing Then Return Nothing

            ' Der kurzlebige Cache ist hier kein Optimierungsversuch, sondern der gemeinsame
            ' Kompositionsvertrag mit dem Editor. Er wird danach sofort wieder freigegeben.
            Dim annotationCache As New AnnotationBitmapCache()
            Try
                Using canvas As New SKCanvas(scene)
                    OverlaySceneRenderer.DrawCachedAnnotations(canvas, compositorAdjustments,
                                                                scene.Width, scene.Height, annotationCache)
                End Using
                Return scene
            Catch
                scene.Dispose()
                Throw
            Finally
                annotationCache.Clear()
            End Try
        End Function

        Public Shared Function CloneForEditing(source As SKBitmap) As SKBitmap
            If source Is Nothing Then Return Nothing
            Return CloneBitmap(source)
        End Function

        ''' <summary>Farbe der Lichterwarnung. Rot, weil die Markierung auf einer WEISSEN Fläche
        ''' liegt und dort auffallen muss.</summary>
        Private Shared ReadOnly ClippingHighlightColor As Byte() = {255, 0, 0}

        ''' <summary>Farbe der Tiefenwarnung. Kein reines Blau: auf einer SCHWARZEN Fläche ist ein
        ''' dunkles Blau kaum vom Untergrund zu unterscheiden, deshalb ein heller Ton.</summary>
        Private Shared ReadOnly ClippingShadowColor As Byte() = {60, 140, 255}

        ''' <summary>Markiert im gegebenen Rechteck die Bildpunkte AM ANSCHLAG: ausgefressene
        ''' Lichter rot, abgesoffene Tiefen blau. Arbeitet an Ort und Stelle auf dem ANZEIGEBILD -
        ''' das Bild selbst, das Rezept und jeder Ausgabeweg bleiben unberührt.
        '''
        ''' ALLE DREI KANÄLE müssen am Anschlag stehen, nicht einer. Ein einzelner Kanal auf 255
        ''' ist an jeder kräftigen Farbe der Normalfall - eine Warnung, die an jeder roten Blume und
        ''' jedem blauen Himmel angeht, wird nach dem zweiten Mal ignoriert. Wo alle drei anstehen,
        ''' ist dagegen wirklich keine Zeichnung mehr da, und genau das ist die Frage, die der
        ''' Nutzer stellt.
        '''
        ''' Nur voll deckende Bildpunkte werden geprüft. Die Anzeige ist vormultipliziert; an einer
        ''' halbtransparenten Stelle sagt ein Kanalwert nichts über die Zeichnung darunter aus.
        '''
        ''' Der Aufwand ist ein Durchgang über die Region: die Zeile wird gelesen, geprüft und nur
        ''' dann zurückgeschrieben, wenn wirklich etwas markiert wurde. Auf einem Bild ohne
        ''' Anschläge kostet die Warnung damit nur das Lesen.</summary>
        Public Shared Sub MarkClippingInPlace(target As SKBitmap, rect As SKRectI,
                                              Optional markHighlights As Boolean = True,
                                              Optional markShadows As Boolean = True)
            If target Is Nothing OrElse (Not markHighlights AndAlso Not markShadows) Then Return
            Dim ri As Integer, gi As Integer, bi As Integer, ai As Integer
            Select Case target.ColorType
                Case SKColorType.Bgra8888
                    ri = 2 : gi = 1 : bi = 0 : ai = 3
                Case SKColorType.Rgba8888
                    ri = 0 : gi = 1 : bi = 2 : ai = 3
                Case Else
                    Return
            End Select

            Dim left = Math.Max(0, rect.Left)
            Dim top = Math.Max(0, rect.Top)
            Dim right = Math.Min(target.Width, rect.Right)
            Dim bottom = Math.Min(target.Height, rect.Bottom)
            If right <= left OrElse bottom <= top Then Return

            Dim basePointer = target.GetPixels()
            If basePointer = IntPtr.Zero Then Return
            Dim stride = target.RowBytes
            Dim rowWidth = right - left
            Dim rowBytes = rowWidth * 4
            Dim rowOffset = left * 4

            ' Zeilenweise und unabhängig: jede Zeile liest und schreibt ausschliesslich ihren
            ' eigenen Abschnitt, deshalb ohne Sperre.
            ForEachRow(rowWidth, bottom - top,
                Sub(index)
                    Dim y = top + index
                    Dim rowPointer = IntPtr.Add(basePointer, y * stride + rowOffset)
                    Dim row(rowBytes - 1) As Byte
                    Marshal.Copy(rowPointer, row, 0, rowBytes)
                    Dim marked = False
                    For x = 0 To rowBytes - 4 Step 4
                        If row(x + ai) <> 255 Then Continue For
                        Dim r = row(x + ri), g = row(x + gi), b = row(x + bi)
                        If markHighlights AndAlso r = 255 AndAlso g = 255 AndAlso b = 255 Then
                            row(x + ri) = ClippingHighlightColor(0)
                            row(x + gi) = ClippingHighlightColor(1)
                            row(x + bi) = ClippingHighlightColor(2)
                            marked = True
                        ElseIf markShadows AndAlso r = 0 AndAlso g = 0 AndAlso b = 0 Then
                            row(x + ri) = ClippingShadowColor(0)
                            row(x + gi) = ClippingShadowColor(1)
                            row(x + bi) = ClippingShadowColor(2)
                            marked = True
                        End If
                    Next
                    If marked Then Marshal.Copy(row, 0, rowPointer, rowBytes)
                End Sub)
        End Sub

        ''' <summary>Nur das Beschnittene, die Ansicht eines Tonreglers unter ALT. Derselbe Anschlag wie
        ''' <see cref="MarkClippingInPlace"/> (255 oben, 0 unten, nur voll deckende Punkte), aber JE
        ''' KANAL: oben ist der Grund schwarz, und ein Kanal am Anschlag leuchtet in seiner Farbe, alle
        ''' drei ergeben Weiss. Unten (<paramref name="lowEnd"/>) ist der Grund weiss, ein Kanal am
        ''' Anschlag fehlt darin, alle drei ergeben Schwarz. Hier fragt der Nutzer, welcher Kanal unter
        ''' seiner Hand anschlaegt; bei der Warnung, die immer an sein kann, zaehlen nur alle drei.
        ''' Das Ergebnis ist ein neues, deckendes Bild; die Quelle bleibt unberuehrt.</summary>
        Public Shared Function RenderClippingView(source As SKBitmap, lowEnd As Boolean) As SKBitmap
            If source Is Nothing OrElse source.Width <= 0 OrElse source.Height <= 0 Then Return Nothing
            Dim ri As Integer, bi As Integer
            Select Case source.ColorType
                Case SKColorType.Bgra8888 : ri = 2 : bi = 0
                Case SKColorType.Rgba8888 : ri = 0 : bi = 2
                Case Else : Return Nothing
            End Select
            Dim sourcePointer = source.GetPixels()
            If sourcePointer = IntPtr.Zero Then Return Nothing

            Dim width = source.Width
            Dim sourceStride = source.RowBytes
            Dim result = New SKBitmap(width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Dim resultPointer = result.GetPixels()
            Dim resultStride = result.RowBytes
            Dim ground = If(lowEnd, CByte(255), CByte(0))
            Dim limit = If(lowEnd, CByte(0), CByte(255))
            Dim mark = If(lowEnd, CByte(0), CByte(255))
            ForEachRow(width, source.Height,
                Sub(y)
                    Dim row(width * 4 - 1) As Byte
                    Marshal.Copy(IntPtr.Add(sourcePointer, y * sourceStride), row, 0, row.Length)
                    For o = 0 To row.Length - 4 Step 4
                        Dim opaque = row(o + 3) = 255
                        Dim r = row(o + ri), g = row(o + 1), b = row(o + bi)
                        row(o) = If(opaque AndAlso b = limit, mark, ground)
                        row(o + 1) = If(opaque AndAlso g = limit, mark, ground)
                        row(o + 2) = If(opaque AndAlso r = limit, mark, ground)
                        row(o + 3) = 255
                    Next
                    Marshal.Copy(row, 0, IntPtr.Add(resultPointer, y * resultStride), row.Length)
                End Sub)
            Return result
        End Function

        ''' <summary>Schneidet ein Rechteck aus <paramref name="source"/> als Avalonia-Bitmap aus.
        ''' <paramref name="rotationDegrees"/> (0/90/180/270) dreht den AUSGESCHNITTENEN Inhalt zusätzlich -
        ''' nötig für das Retusche-Live-Overlay: dessen Bitmap liegt im ungedrehten Arbeitsbild, das Overlay
        ''' aber über dem per Rezept gedrehten Anzeigebild.
        ''' <paramref name="markClipping"/> markiert im ausgeschnittenen Stück die Anschläge
        ''' (siehe <see cref="MarkClippingInPlace"/>) - der Weg des Zoom-Details zur selben Warnung,
        ''' die der Anzeige-Blit auf der Szene zeichnet.</summary>
        Public Shared Function RenderBitmapPatch(source As SKBitmap, rect As SKRectI, Optional rotationDegrees As Integer = 0,
                                                 Optional markClipping As Boolean = False) As Bitmap
            If source Is Nothing Then Return Nothing

            Dim clipped = New SKRectI(Math.Max(0, rect.Left),
                                      Math.Max(0, rect.Top),
                                      Math.Min(source.Width, rect.Right),
                                      Math.Min(source.Height, rect.Bottom))
            If clipped.Width <= 0 OrElse clipped.Height <= 0 Then Return Nothing

            Using patch = New SKBitmap(clipped.Width, clipped.Height, source.ColorType, source.AlphaType)
                Using canvas = New SKCanvas(patch)
                    canvas.Clear(SKColors.Transparent)
                    DrawBitmapShared(canvas, source,
                                      New SKRect(clipped.Left, clipped.Top, clipped.Right, clipped.Bottom),
                                      New SKRect(0, 0, clipped.Width, clipped.Height))
                End Using
                ' VOR dem Drehen: die Markierung gehört auf die Bildpunkte, und gedreht wird nur
                ' die Lage. Danach markiert liefe es aufs Gleiche hinaus, kostete aber einen
                ' zweiten Durchgang über die bereits gedrehte Kopie.
                If markClipping Then MarkClippingInPlace(patch, New SKRectI(0, 0, patch.Width, patch.Height))
                Dim q = (((rotationDegrees \ 90) Mod 4) + 4) Mod 4
                If q = 0 Then Return ToAvaloniaBitmap(patch)
                Using rotated = RotateBitmapQuarter(patch, q)
                    Return ToAvaloniaBitmap(If(rotated, patch))
                End Using
            End Using
        End Function

        Public Shared Function RenderChangedBitmapPatch(source As SKBitmap,
                                                        baseline As SKBitmap,
                                                        rect As SKRectI,
                                                        Optional tolerance As Integer = 1) As Bitmap
            If source Is Nothing Then Return Nothing

            Dim clipped = New SKRectI(Math.Max(0, rect.Left),
                                      Math.Max(0, rect.Top),
                                      Math.Min(source.Width, rect.Right),
                                      Math.Min(source.Height, rect.Bottom))
            If clipped.Width <= 0 OrElse clipped.Height <= 0 Then Return Nothing

            Using patch = New SKBitmap(clipped.Width, clipped.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(patch)
                    canvas.Clear(SKColors.Transparent)
                    DrawBitmapShared(canvas, source,
                                      New SKRect(clipped.Left, clipped.Top, clipped.Right, clipped.Bottom),
                                      New SKRect(0, 0, clipped.Width, clipped.Height))
                End Using

                If baseline IsNot Nothing AndAlso baseline.Width = source.Width AndAlso baseline.Height = source.Height Then
                    Using baselinePatch = New SKBitmap(clipped.Width, clipped.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                        Using canvas = New SKCanvas(baselinePatch)
                            canvas.Clear(SKColors.Transparent)
                            DrawBitmapShared(canvas, baseline,
                                              New SKRect(clipped.Left, clipped.Top, clipped.Right, clipped.Bottom),
                                              New SKRect(0, 0, clipped.Width, clipped.Height))
                        End Using

                        Dim tol = Math.Max(0, tolerance)
                        Dim rowBytes = patch.RowBytes
                        Dim activeBytes = clipped.Width * 4
                        Dim patchRow = PlanePool(Of Byte).Rent(rowBytes)
                        Dim baselineRow = PlanePool(Of Byte).Rent(rowBytes)
                        Try
                            ' Nur je eine Zeile statt zwei kompletter Patch-Kopien puffern. Dieser
                            ' Pfad laeuft waehrend Verwischen und Stempeln bis zu etwa 40-mal/s und
                            ' das Patch-Rechteck waechst ueber den ganzen Zug; flaechenbreite Byte-
                            ' Arrays verursachten deshalb vermeidbare LOH-/GC-Spitzen.
                            Dim patchPixels = patch.GetPixels()
                            Dim baselinePixels = baselinePatch.GetPixels()
                            For y = 0 To clipped.Height - 1
                                Dim nativeOffset = y * rowBytes
                                Marshal.Copy(IntPtr.Add(patchPixels, nativeOffset), patchRow, 0, rowBytes)
                                Marshal.Copy(IntPtr.Add(baselinePixels, nativeOffset), baselineRow, 0, rowBytes)
                                For offset = 0 To activeBytes - 4 Step 4
                                    Dim delta = Math.Abs(CInt(patchRow(offset)) - CInt(baselineRow(offset))) +
                                                Math.Abs(CInt(patchRow(offset + 1)) - CInt(baselineRow(offset + 1))) +
                                                Math.Abs(CInt(patchRow(offset + 2)) - CInt(baselineRow(offset + 2))) +
                                                Math.Abs(CInt(patchRow(offset + 3)) - CInt(baselineRow(offset + 3)))
                                    If delta <= tol Then
                                        patchRow(offset) = 0
                                        patchRow(offset + 1) = 0
                                        patchRow(offset + 2) = 0
                                        patchRow(offset + 3) = 0
                                    End If
                                Next
                                Marshal.Copy(patchRow, 0, IntPtr.Add(patchPixels, nativeOffset), rowBytes)
                            Next
                        Finally
                            PlanePool(Of Byte).Return(patchRow)
                            PlanePool(Of Byte).Return(baselineRow)
                        End Try
                    End Using
                End If

                Return ToAvaloniaBitmap(patch)
            End Using
        End Function

        ''' <summary>90°-Schritt-Drehung eines SKBitmap im Uhrzeigersinn (gleiche Transform wie
        ''' ApplyGeometryTransforms). q: 1=90°, 2=180°, 3=270°. Nothing bei Fehler.</summary>
        Friend Shared Function RotateBitmapQuarter(src As SKBitmap, q As Integer) As SKBitmap
            Dim n = ((q Mod 4) + 4) Mod 4
            If n = 0 OrElse src Is Nothing Then Return Nothing
            Dim swap = (n = 1 OrElse n = 3)
            Dim rw = If(swap, src.Height, src.Width)
            Dim rh = If(swap, src.Width, src.Height)
            Dim rotated As SKBitmap = Nothing
            Try
                rotated = New SKBitmap(New SKImageInfo(rw, rh, src.ColorType, src.AlphaType))
                ' Wie in ApplyGeometryTransforms: fuer die ueblichen Farbtypen verwaltet umgesetzt.
                If Not SerialGeometryForChecks AndAlso ReorderQuarterTurnSupported(src) AndAlso ReorderQuarterTurnSupported(rotated) Then
                    ReorderQuarterTurn(src, rotated, n, False, False, New SKRectI(0, 0, rw, rh), New SKRectI(0, 0, rw, rh))
                    Return rotated
                End If
                Using canvas = New SKCanvas(rotated)
                    canvas.Clear(SKColors.Transparent)
                    Select Case n
                        Case 1
                            canvas.Translate(rw, 0) : canvas.RotateDegrees(90)
                        Case 2
                            canvas.Translate(rw, rh) : canvas.RotateDegrees(180)
                        Case 3
                            canvas.Translate(0, rh) : canvas.RotateDegrees(270)
                    End Select
                    DrawBitmapShared(canvas, src, 0, 0)
                End Using
                Return rotated
            Catch
                rotated?.Dispose()
                Return Nothing
            End Try
        End Function

        Public Shared Function RenderRetouchMaskPatch(spots As IEnumerable(Of RetouchSpot),
                                                      rect As SKRectI,
                                                      bitmapWidth As Integer,
                                                      bitmapHeight As Integer,
                                                      sourceWidthPixels As Integer,
                                                      sourceHeightPixels As Integer,
                                                      Optional rotationDegrees As Integer = 0) As Bitmap
            If spots Is Nothing OrElse bitmapWidth <= 0 OrElse bitmapHeight <= 0 Then Return Nothing

            Dim clipped = New SKRectI(Math.Max(0, rect.Left),
                                      Math.Max(0, rect.Top),
                                      Math.Min(bitmapWidth, rect.Right),
                                      Math.Min(bitmapHeight, rect.Bottom))
            If clipped.Width <= 0 OrElse clipped.Height <= 0 Then Return Nothing

            Dim scaleX As Single = 1.0F
            Dim scaleY As Single = 1.0F
            If sourceWidthPixels > 0 AndAlso sourceHeightPixels > 0 Then
                scaleX = bitmapWidth / CSng(sourceWidthPixels)
                scaleY = bitmapHeight / CSng(sourceHeightPixels)
            End If
            Dim radiusScale = CSng(Math.Sqrt(Math.Max(0.0001F, scaleX * scaleY)))

            Using patch = New SKBitmap(clipped.Width, clipped.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(patch)
                    canvas.Clear(SKColors.Transparent)
                    canvas.Translate(-clipped.Left, -clipped.Top)
                    Using paint = New SKPaint With {
                        .Color = New SKColor(255, 136, 0, 96),
                        .Style = SKPaintStyle.Fill,
                        .IsAntialias = True
                    }
                        For Each spot In spots
                            If spot Is Nothing Then Continue For
                            Dim cx = Clamp(spot.XPixels * scaleX, 0, bitmapWidth)
                            Dim cy = Clamp(spot.YPixels * scaleY, 0, bitmapHeight)
                            Dim radius = Math.Max(1.0F, spot.RadiusPixels * radiusScale)
                            canvas.DrawCircle(cx, cy, radius, paint)
                        Next
                    End Using
                End Using
                Dim q = (((rotationDegrees \ 90) Mod 4) + 4) Mod 4
                If q = 0 Then Return ToAvaloniaBitmap(patch)
                Using rotated = RotateBitmapQuarter(patch, q)
                    Return ToAvaloniaBitmap(If(rotated, patch))
                End Using
            End Using
        End Function

        ''' <summary>Fuegt einen einzelnen Reparaturpunkt in eine persistente Live-Maske ein.
        ''' Der Editor kann dadurch nur dessen kleine Umgebung zur Anzeige kopieren, statt die
        ''' gesamte bisherige Zugspur bei jeder Mausbewegung erneut zu rastern.</summary>
        Friend Shared Sub DrawRetouchMaskSpot(target As SKBitmap, spot As RetouchSpot,
                                              sourceWidthPixels As Integer, sourceHeightPixels As Integer)
            If target Is Nothing OrElse spot Is Nothing OrElse sourceWidthPixels <= 0 OrElse sourceHeightPixels <= 0 Then Return
            Dim scaleX = target.Width / CSng(sourceWidthPixels)
            Dim scaleY = target.Height / CSng(sourceHeightPixels)
            Dim radiusScale = CSng(Math.Sqrt(Math.Max(0.0001F, scaleX * scaleY)))
            Dim cx = Clamp(spot.XPixels * scaleX, 0, target.Width)
            Dim cy = Clamp(spot.YPixels * scaleY, 0, target.Height)
            Dim radius = Math.Max(1.0F, spot.RadiusPixels * radiusScale)
            Using canvas As New SKCanvas(target)
                Using paint As New SKPaint With {.Color = New SKColor(255, 136, 0, 96), .Style = SKPaintStyle.Fill, .IsAntialias = True}
                    canvas.DrawCircle(cx, cy, radius, paint)
                End Using
            End Using
        End Sub

        ''' Schneller, UI-Thread-tauglicher Pfad, der NUR die Annotationen auf ein bereits
        ''' gecachtes Base-Bitmap neu komposiert (kein Neuberechnen der teuren Anpassungs-Pipeline).
        ''' Wird genutzt, um beim (De-)Selektieren eines Text-/Wasserzeichen-Objekts das Ausblenden
        ''' im gebackenen Vorschaubild synchron mit dem Anzeigen des Live-Overlays zu koppeln, statt
        ''' auf einen asynchronen Task.Run-Render zu warten (siehe EditorViewModel.TryRenderAnnotationOverlaySync).
        ''' Nutzt Monitor.TryEnter mit kurzem Timeout statt eines blockierenden SyncLock, damit der
        ''' UI-Thread nie hängt, falls ein Hintergrund-Task den Cache gerade neu berechnet - in dem
        ''' Fall (oder bei kaltem Cache) liefert die Funktion Nothing, der Aufrufer fällt dann auf
        ''' den bestehenden asynchronen Renderpfad zurück.
        Public Shared Function TryRenderAnnotationsOnCachedBase(source As SKBitmap, adj As ImageAdjustments) As Bitmap
            If source Is Nothing Then Return Nothing

            If Not Monitor.TryEnter(_baseCacheLock, 12) Then Return Nothing
            Try
                DrainPendingBaseCacheClearLocked()
                Dim key = ComputeBaseKey(adj)
                If Not Object.ReferenceEquals(_baseCacheSourceRef, source) OrElse
                   Not String.Equals(_baseCacheKey, key, StringComparison.Ordinal) OrElse
                   Interlocked.Read(_baseSourceStamp) <> _baseCacheSourceStamp OrElse
                   _baseCacheBitmap Is Nothing Then
                    Return Nothing
                End If

                Dim annotated = ApplyAnnotations(_baseCacheBitmap, adj)
                Try
                    Return ToAvaloniaBitmap(annotated)
                Finally
                    If Not Object.ReferenceEquals(annotated, _baseCacheBitmap) Then annotated.Dispose()
                End Try
            Finally
                ReleaseBaseCacheLock()
            End Try
        End Function

        ''' <summary>
        ''' Rendert nur einen Bildausschnitt aus dem gecachten Basisbild plus aktueller Annotationen.
        ''' Der Pfad vermeidet beim Verschieben/Ändern von Objekten den teuren Vollbild-Composite.
        ''' </summary>
        Public Shared Function TryRenderAnnotationsPatchOnCachedBase(source As SKBitmap, adj As ImageAdjustments, dirtyRect As SKRectI) As Bitmap
            Dim clampedRect As SKRectI
            Dim patch = TryRenderAnnotationsPatchSkOnCachedBase(source, adj, dirtyRect, clampedRect)
            If patch Is Nothing Then Return Nothing
            Using patch
                Return ToAvaloniaBitmap(patch)
            End Using
        End Function

        ''' <summary>SK-Kern des Region-Renderers (Basis + Striche + Objekte im Dirty-Rect). Liefert das
        ''' Patch-SKBitmap (Aufrufer disposed) und per clampedRect die tatsächlich gerenderte Region -
        ''' der Szenen-Renderer zeichnet das Patch dort in die persistente Szene. Nothing bei kaltem/
        ''' gesperrtem Base-Cache.</summary>
        Public Shared Function TryRenderAnnotationsPatchSkOnCachedBase(source As SKBitmap, adj As ImageAdjustments, dirtyRect As SKRectI,
                                                                       ByRef clampedRect As SKRectI) As SKBitmap
            Dim ignored = AnnotationPatchCacheState.Unknown
            Dim ignoredDrawn = 0
            Return TryRenderAnnotationsPatchSkOnCachedBase(source, adj, dirtyRect, clampedRect, ignored, ignoredDrawn)
        End Function

        Public Shared Function TryRenderAnnotationsPatchSkOnCachedBase(source As SKBitmap, adj As ImageAdjustments, dirtyRect As SKRectI,
                                                                       ByRef clampedRect As SKRectI,
                                                                       ByRef cacheState As AnnotationPatchCacheState) As SKBitmap
            Dim ignoredDrawn = 0
            Return TryRenderAnnotationsPatchSkOnCachedBase(source, adj, dirtyRect, clampedRect, cacheState, ignoredDrawn)
        End Function

        ''' <param name="drawnObjects">Messpunkt fuer den Kompositor-Umbau: wie viele Objekte dieser
        ''' Patch WIRKLICH gezeichnet hat (nach Sichtbarkeits- und Clip-Pruefung).</param>
        Public Shared Function TryRenderAnnotationsPatchSkOnCachedBase(source As SKBitmap, adj As ImageAdjustments, dirtyRect As SKRectI,
                                                                       ByRef clampedRect As SKRectI,
                                                                       ByRef cacheState As AnnotationPatchCacheState,
                                                                       ByRef drawnObjects As Integer) As SKBitmap
            clampedRect = SKRectI.Empty
            cacheState = AnnotationPatchCacheState.Unknown
            drawnObjects = 0
            If source Is Nothing OrElse dirtyRect.IsEmpty Then
                cacheState = AnnotationPatchCacheState.Stale
                Return Nothing
            End If

            If Not Monitor.TryEnter(_baseCacheLock, 12) Then
                cacheState = AnnotationPatchCacheState.Busy
                Return Nothing
            End If
            Try
                DrainPendingBaseCacheClearLocked()
                Dim key = ComputeBaseKey(adj)
                If Not Object.ReferenceEquals(_baseCacheSourceRef, source) OrElse
                   Not String.Equals(_baseCacheKey, key, StringComparison.Ordinal) OrElse
                   Interlocked.Read(_baseSourceStamp) <> _baseCacheSourceStamp OrElse
                   _baseCacheBitmap Is Nothing Then
                    cacheState = AnnotationPatchCacheState.Stale
                    Return Nothing
                End If
                cacheState = AnnotationPatchCacheState.Current

                Dim rect = ClampRectToBitmap(dirtyRect, _baseCacheBitmap.Width, _baseCacheBitmap.Height)
                If rect.IsEmpty OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return Nothing

                Dim patch = New SKBitmap(rect.Width, rect.Height, SKColorType.Rgba8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(patch)
                    NoteRasterTarget(canvas, patch)
                    canvas.Clear(SKColors.Transparent)
                    ' ARBEITSBILD-Umbau (Stufe D): Pinsel-/Radiererstriche sind ins Arbeitsbild
                    ' eingebacken und stecken damit bereits im Base-Cache-Bitmap - der Patch
                    ' schneidet nur noch Basis-Slice + Z-Order-Objekte (der RasterCompositeCache
                    ' und sein Strich-Stamp sind entfallen).
                    If adj Is Nothing OrElse Not adj.BackgroundHidden Then
                        DrawBitmapShared(canvas, _baseCacheBitmap,
                                          New SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom),
                                          New SKRect(0, 0, rect.Width, rect.Height))
                    End If
                    If adj IsNot Nothing AndAlso adj.Annotations IsNot Nothing AndAlso adj.Annotations.Count > 0 Then
                        drawnObjects = DrawAnnotationsOnCanvas(canvas, adj, _baseCacheBitmap.Width, _baseCacheBitmap.Height,
                                                               rect.Left, rect.Top, rect.Width, rect.Height, adj.Annotations)
                    End If
                End Using
                clampedRect = rect
                Return patch
            Finally
                ReleaseBaseCacheLock()
            End Try
        End Function

        ''' <summary>Dirty-Rect eines Objekts im ZIEL-Koordinatenraum (sourceWidth/Height, z.B. die
        ''' gedeckelte Preview). Die Annotation ist in BASIS-Bildpixeln gespeichert; baseWidth/baseHeight
        ''' geben diesen Basisraum an, damit hier dieselbe Skalierung greift wie beim Zeichnen
        ''' (DrawAnnotationsOnCanvas via ScaleAnnotationForSource). 0/0 oder gleiche Masse = keine
        ''' Skalierung (historisches Verhalten, als preview==base galt).</summary>
        Public Shared Function ComputeAnnotationDirtyRect(sourceWidth As Integer, sourceHeight As Integer, annotation As ImageAnnotation,
                                                          Optional baseWidth As Integer = 0, Optional baseHeight As Integer = 0) As SKRectI
            If annotation Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return SKRectI.Empty
            If baseWidth > 0 AndAlso baseHeight > 0 AndAlso (baseWidth <> sourceWidth OrElse baseHeight <> sourceHeight) Then
                annotation = ScaleAnnotationForSource(annotation, sourceWidth / CSng(baseWidth), sourceHeight / CSng(baseHeight))
            End If
            Return ComputeAnnotationDirtyRectCore(sourceWidth, sourceHeight, annotation)
        End Function

        ''' <param name="followGlyphs">False: auch bei Text der Rahmen samt pauschalem Rand statt der
        ''' gezeichneten Zeichen. Fuer eine neue Ebenenmaske, die auch Zeichen decken soll, die
        ''' spaeter im Rahmen dazukommen.</param>
        Public Shared Function ComputeAnnotationDirtyRect(sourceWidth As Integer, sourceHeight As Integer, annotation As ImageAnnotation,
                                                          adj As ImageAdjustments, Optional followGlyphs As Boolean = True) As SKRectI
            If annotation Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return SKRectI.Empty
            annotation = TransformAnnotationForGeometry(annotation, adj, sourceWidth, sourceHeight)
            Return ComputeAnnotationDirtyRectCore(sourceWidth, sourceHeight, annotation, followGlyphs)
        End Function

        ''' <summary>
        ''' Wo liegt eine MASKE in der Szene? Gerechnet wird über dieselbe Geometriekette wie bei
        ''' Objekten - dafür wandert das Maskenrechteck als Pseudo-Objekt hindurch, statt die Kette
        ''' (Crop, Vierteldrehung, Spiegelung, Skalierung) ein zweites Mal nachzubilden. Eine zweite
        ''' Formel wäre genau die Sorte Abweichung, die im Koordinaten-Audit steht.
        '''
        ''' Gebraucht wird das, um zu entscheiden, ob eine im Objektstapel hängende Korrektur eine
        ''' bestimmte Region überhaupt berührt (sonst darf der schnelle Region-Patch laufen).
        ''' Die weiche Kante wird großzügig mitgerechnet.
        ''' </summary>
        Public Shared Function ComputeMaskDirtyRect(sourceWidth As Integer, sourceHeight As Integer,
                                                    mask As ImageMask, adj As ImageAdjustments) As SKRectI
            If mask Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return SKRectI.Empty
            Dim width = mask.Right - mask.Left
            Dim height = mask.Bottom - mask.Top
            If width <= 0 OrElse height <= 0 Then Return SKRectI.Empty
            Dim border = Math.Max(0.0F, mask.FeatherPixels) + 2.0F
            Dim pseudo As New ImageAnnotation With {
                .Kind = "Rectangle",
                .XPixels = mask.Left - border,
                .YPixels = mask.Top - border,
                .WidthPixels = width + 2.0F * border,
                .HeightPixels = height + 2.0F * border
            }
            Return ComputeAnnotationDirtyRect(sourceWidth, sourceHeight, pseudo, adj)
        End Function

        ''' <summary>Der Bereich, den ein Objekt samt Effekten bemalt. <paramref name="insideImage"/>: auf das
        ''' Bild begrenzt; sonst reicht er bei Formen, Text und Bildern so weit darueber hinaus wie das
        ''' Objekt.</summary>
        Private Shared Function ComputeAnnotationDirtyRectCore(sourceWidth As Integer, sourceHeight As Integer, annotation As ImageAnnotation,
                                                               Optional followGlyphs As Boolean = True,
                                                               Optional insideImage As Boolean = True) As SKRectI
            If annotation Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return SKRectI.Empty
            Dim kind = If(annotation.Kind, "Text").Trim().ToLowerInvariant()
            If IsPaintKind(kind) Then
                Dim bounds As SKRect? = Nothing
                If annotation.Strokes IsNot Nothing Then
                    For Each stroke In annotation.Strokes
                        If stroke Is Nothing OrElse stroke.Points Is Nothing Then Continue For
                        For Each pt In stroke.Points
                            Dim pRect = New SKRect(CSng(pt.X), CSng(pt.Y), CSng(pt.X), CSng(pt.Y))
                            If bounds.HasValue Then
                                Dim b = bounds.Value
                                b.Union(pRect)
                                bounds = b
                            Else
                                bounds = pRect
                            End If
                        Next
                    Next
                End If
                If Not bounds.HasValue Then Return SKRectI.Empty
                ' Muss die RENDER-Reichweite von DrawBrushStrokeWithEffects spiegeln:
                ' dort pad = strokeWidth + |shadowDx| + |shadowDy| + Weitung + 3*max(shadowSigma, glowSigma) + 4.
                ' Der alte Pauschalwert Max(4, strokeWidth*2) war kleiner als die Glow-Reichweite
                ' (glowSigma bis 0,8*strokeWidth => 3 Sigma = 2,4*strokeWidth ZUSAETZLICH zum Strich) -
                ' beim Patch-Render blieben abgeschnittene/veraltete Glow-Saeume am Patchrand stehen.
                ' Formen/Text rechnen ihre Effektraender unten laengst ein, nur Paint-Kinds nicht.
                Dim paintObjSize = Math.Max(1.0F, annotation.StrokeWidth)
                Dim paintShadowDx = If(annotation.ShadowEnabled, Clamp(annotation.ShadowOffsetXPercent, -100, 100) / 100.0F * paintObjSize, 0.0F)
                Dim paintShadowDy = If(annotation.ShadowEnabled, Clamp(annotation.ShadowOffsetYPercent, -100, 100) / 100.0F * paintObjSize, 0.0F)
                Dim paintShadowSigma = BrushShadowSigma(annotation, paintObjSize)
                Dim paintShadowGrow = Math.Max(0, BrushShadowGrow(annotation, paintObjSize))
                Dim paintGlowSigma = If(annotation.GlowEnabled, Clamp(annotation.GlowBlur, 0, 100) / 100.0F * paintObjSize * 0.8F, 0.0F)
                Dim paintPad = Math.Max(Math.Max(4.0F, annotation.StrokeWidth * 2.0F),
                                        paintObjSize + Math.Abs(paintShadowDx) + Math.Abs(paintShadowDy) + paintShadowGrow +
                                        Math.Max(paintShadowSigma, paintGlowSigma) * 3.0F + 4.0F)
                Return ClampRectToBitmap(InflateToRectI(bounds.Value, paintPad), sourceWidth, sourceHeight)
            End If

            Dim rect = ComputeAnnotationRect(sourceWidth, sourceHeight, kind, annotation)
            Dim frame = rect
            ' Ein gerader TEXT malt nur seine Zeichen: Rahmen und pauschaler Rand sind fuer ihn viel
            ' zu gross (siehe ComputeTextInkDirtyRect). Was sich so nicht sicher sagen laesst, geht
            ' den allgemeinen Weg darunter.
            ' Ein Wasserzeichen ohne Bild zeichnet ebenso nur Text, mit "FerrumPix", wenn keiner steht.
            Dim inkText As String = Nothing
            If kind = "text" Then
                If Not String.IsNullOrWhiteSpace(annotation.Text) Then inkText = If(annotation.DisplayText(), "")
            ElseIf kind = "watermark" AndAlso String.IsNullOrWhiteSpace(annotation.ImagePath) Then
                inkText = If(String.IsNullOrWhiteSpace(annotation.Text), "FerrumPix", annotation.DisplayText())
            End If
            If inkText IsNot Nothing AndAlso followGlyphs Then
                Dim ink = ComputeTextInkDirtyRect(sourceWidth, sourceHeight, annotation, inkText, rect)
                If ink.HasValue Then Return ink.Value
            End If
            ' FREIER PFAD: seine Punkte duerfen ueber das Objektrechteck hinausreichen (ein Griff
            ' traegt die Kurve nach aussen, und ein gezogener Stuetzpunkt wird bewusst nicht
            ' geklemmt). Das Rechteck allein waere dann zu klein, und der Teil ausserhalb bliebe beim
            ' Auffrischen der Anzeige stehen - er sah aus, als waere er abgeschnitten.
            If Not String.IsNullOrWhiteSpace(annotation.PathPoints) Then
                Dim nodes = ParsePathPoints(annotation.PathPoints)
                If nodes.Count > 0 Then
                    Dim minX = Single.MaxValue, minY = Single.MaxValue
                    Dim maxX = Single.MinValue, maxY = Single.MinValue
                    For Each n In nodes
                        For Each p In {n.Anchor, n.HandleIn, n.HandleOut}
                            minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                            minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
                        Next
                    Next
                    If maxX > minX OrElse maxY > minY Then
                        ' Die Grenzen sind schon sortiert (Minimum vor Maximum), es braucht also kein
                        ' Geraderuecken - eine gespiegelte Ebene steckt in der Zeichnung, nicht hier.
                        Dim pathRect = New SKRect(rect.Left + minX / 100.0F * rect.Width,
                                                  rect.Top + minY / 100.0F * rect.Height,
                                                  rect.Left + maxX / 100.0F * rect.Width,
                                                  rect.Top + maxY / 100.0F * rect.Height)
                        rect.Union(pathRect)
                    End If
                End If
            End If
            ' TEXT, DER ÜBER SEINEN RAHMEN RAGT, gehört ebenfalls in den Bereich - dieselbe Rechnung wie
            ' beim Zwischenspeicher der Anzeige (MeasureAnnotationTextExtent). Ohne sie schnitt das
            ' Zusammenlegen mit einem kleineren Objekt den Überstand ab (gemessen: gut 8 Prozent eines
            ' Wasserzeichens fehlten danach), und ein Auffrischen nur des Rahmens ließ ihn stehen.
            Dim textForExtent = ""
            If kind = "watermark" Then
                If String.IsNullOrWhiteSpace(annotation.ImagePath) Then
                    textForExtent = If(String.IsNullOrWhiteSpace(annotation.Text), "FerrumPix", annotation.DisplayText())
                End If
            ElseIf kind = "text" Then
                textForExtent = If(annotation.DisplayText(), "")
            End If
            If textForExtent.Length > 0 AndAlso String.IsNullOrWhiteSpace(annotation.TextPathKind) Then
                Dim textExtent = MeasureAnnotationTextExtent(textForExtent, annotation.FontFamily,
                                                             Math.Max(8.0F, annotation.FontSizePixels),
                                                             annotation.LetterSpacingPercent,
                                                             annotation.Bold, annotation.Italic, annotation.StrokeWidth,
                                                             annotation.LineSpacingPercent)
                If Not textExtent.IsEmpty Then
                    textExtent.Offset(rect.Left, rect.Top)
                    rect.Union(textExtent)
                End If
            End If
            rect = RotationBounds(rect, annotation.RotationDegrees)

            Dim effectPad = Math.Max(8.0F, annotation.StrokeWidth * 3.0F)
            ' Text an Pfad: die Glyphen stehen SENKRECHT zum Pfad und ragen bis zu einer
            ' Schrifthoehe ueber das Layout-Rechteck hinaus (Baseline liegt AUF dem Pfad).
            ' Der Ueberstand kommt ZU den Effekten hinzu, nicht als einer von ihnen: ein Schatten
            ' faellt auch von einem Zeichen, das ueber den Rahmen ragt. Als Maximum gerechnet blieb
            ' am Kreis mit Schatten ein Rand stehen (Pruefung "Text: das enge Auffrisch-Rechteck").
            ' Das Anderthalbfache, weil der Rand nach der Drehung dazukommt.
            If Not String.IsNullOrWhiteSpace(annotation.TextPathKind) Then
                ' EFFEKTIVE Groesse: der Kreis-Fit kann die Schrift ueber FontSizePixels hinaus wachsen lassen.
                Dim pathPad = annotation.FontSizePixels * ComputeTextPathFitRatio(annotation) * 1.2F + Math.Max(0.0F, annotation.StrokeWidth)
                rect.Inflate(pathPad * 1.5F, pathPad * 1.5F)
            End If
            If annotation.ShadowEnabled Then
                Dim objSize = Math.Max(1.0F, Math.Min(rect.Width, rect.Height))
                Dim shadowBlurPx = objSize * Clamp(annotation.ShadowBlur, 0, 100) / 100.0F * ShadowBlurSigmaFactor
                Dim shadowOffset = Math.Max(Math.Abs(objSize * annotation.ShadowOffsetXPercent / 100.0F),
                                            Math.Abs(objSize * annotation.ShadowOffsetYPercent / 100.0F))
                ' Der Weichzeichner und der Versatz folgen bewusst der kleineren Kante. Das
                ' Skalieren geschieht aber um die Mitte des ganzen Rechtecks: bei einer breiten,
                ' flachen Textzeile kann ein grosser Schatten deshalb seitlich um ein Vielfaches
                ' der Texthöhe wachsen. Die grössere Kante ist hier absichtlich konservativ,
                ' damit ein Regions-Patch beim Verschieben auch den alten Schatten wegzeichnet.
                Dim shadowGrow = Math.Max(0.0F, Clamp(annotation.ShadowSizePercent, 10, 400) / 100.0F - 1.0F) * Math.Max(rect.Width, rect.Height) * 0.5F
                effectPad = Math.Max(effectPad, shadowBlurPx * 3.0F + shadowOffset + shadowGrow + 4.0F)
            End If
            If annotation.GlowEnabled Then
                Dim objSize = Math.Max(1.0F, Math.Min(rect.Width, rect.Height))
                Dim glowReach = objSize * Clamp(annotation.GlowBlur, 0, 100) / 100.0F * 1.5F
                Dim glowDilate = Math.Max(0, CInt(Math.Round(glowReach * 0.5F)))
                Dim glowSigma = Math.Max(0.1F, glowReach * 0.17F)
                effectPad = Math.Max(effectPad, glowDilate + 3.0F * glowSigma + 4.0F)
            End If
            If HasObjectAdjustments(annotation) OrElse Not IsNormalAnnotationBlendMode(annotation.BlendMode) Then
                effectPad = Math.Max(effectPad, 24.0F)
            End If
            ' Weichzeichnen und Tilt-Shift tragen auch Schatten und Gluehen weiter nach aussen.
            effectPad += AnnotationBlurReach(annotation, Math.Min(rect.Width, rect.Height) + 2.0F * effectPad)

            rect.Inflate(effectPad, effectPad)
            If HasWarp(annotation) Then rect = WarpedAnnotationBounds(annotation, frame, rect, sourceWidth, sourceHeight)
            Dim painted = InflateToRectI(rect, 0.0F)
            Return If(insideImage, ClampRectToBitmap(painted, sourceWidth, sourceHeight), painted)
        End Function

        ''' <summary>Wohin eine VERZERRUNG das Rechteck eines Objekts traegt. Ohne sie blieb das Rechteck
        ''' das unverzerrte, und was die Verzerrung nach aussen schob, lag ausserhalb: beim Zusammenlegen
        ''' abgeschnitten, in einem Patch daneben vom Zeichnen ausgenommen (QuickReject).
        '''
        ''' Die eigene Verzerrung steht in Prozent des Objektrahmens (RenderAnnotationToLayer), sie wird
        ''' an einem dichten Raster ueber dem Rechteck abgetastet. Das gezeichnete Netz liegt auf einem
        ''' anderen Raster (dem der Ebene); deshalb kommt die groesste Maschenweite des abgetasteten
        ''' Rasters als Rand dazu. Die Verzerrung des BILDES haengt an der Geometriekette, die hier nicht
        ''' bekannt ist: dann gilt das ganze Bild. Ein so verzerrtes Objekt rechnet ohnehin im
        ''' Vollrender (SelectedAnnotationsNeedFullRender).</summary>
        Private Shared Function WarpedAnnotationBounds(annotation As ImageAnnotation, frame As SKRect, bounds As SKRect,
                                                       sourceWidth As Integer, sourceHeight As Integer) As SKRect
            If annotation.Warp IsNot Nothing AndAlso Not annotation.Warp.IsEmpty Then
                Return SKRect.Union(bounds, New SKRect(0, 0, sourceWidth, sourceHeight))
            End If
            Dim warp = annotation.OwnWarp
            If warp Is Nothing OrElse warp.IsEmpty Then Return bounds
            Dim rx = CSng(Math.Floor(frame.Left)), ry = CSng(Math.Floor(frame.Top))
            Dim rw = Math.Max(1, CInt(Math.Round(frame.Width)))
            Dim rh = Math.Max(1, CInt(Math.Round(frame.Height)))
            Const Steps As Integer = 64
            Dim minX = Single.MaxValue, minY = Single.MaxValue
            Dim maxX = Single.MinValue, maxY = Single.MinValue
            Dim mesh = 0.0F
            Dim previousRow(Steps) As SKPoint
            For rowIdx = 0 To Steps
                Dim previous As SKPoint = Nothing
                For colIdx = 0 To Steps
                    Dim px = bounds.Left + colIdx / CSng(Steps) * bounds.Width
                    Dim py = bounds.Top + rowIdx / CSng(Steps) * bounds.Height
                    Dim moved = MovePoint(warp, px - rx, py - ry, rw, rh)
                    Dim z = New SKPoint(moved.X + rx, moved.Y + ry)
                    minX = Math.Min(minX, z.X) : maxX = Math.Max(maxX, z.X)
                    minY = Math.Min(minY, z.Y) : maxY = Math.Max(maxY, z.Y)
                    If colIdx > 0 Then mesh = Math.Max(mesh, SKPoint.Distance(z, previous))
                    If rowIdx > 0 Then mesh = Math.Max(mesh, SKPoint.Distance(z, previousRow(colIdx)))
                    previous = z
                    previousRow(colIdx) = z
                Next
            Next
            If maxX < minX OrElse maxY < minY Then Return New SKRect(0, 0, sourceWidth, sourceHeight)
            Dim pad = mesh + 2.0F
            Return New SKRect(minX - pad, minY - pad, maxX + pad, maxY + pad)
        End Function

        ''' <summary>Gehrungsgrenze, die Skia einer Kontur ohne eigene Angabe gibt: eine spitze Ecke
        ''' ragt hoechstens um das Vierfache der halben Konturbreite ueber den Umriss.</summary>
        Private Const DefaultStrokeMiterLimit As Single = 4.0F

        ''' <summary>Rand um die gemessenen Zeichenkanten: Kantenglaettung, gerundete Glyphengrenzen
        ''' und das lineare Abtasten einer gedrehten Objekt-Bitmap im Kompositor.</summary>
        Private Const TextInkMargin As Single = 3.0F

        ''' <summary>DIE FLAECHE, DIE EIN GERADER TEXT WIRKLICH BEMALT, samt Kontur, Schatten und
        ''' Schein, nach Spiegelung und Drehung um die Rahmenmitte. Nothing, wenn sich das nicht sicher
        ''' sagen laesst; dann rechnet der allgemeine Weg mit Rahmen und pauschalem Rand.
        '''
        ''' Der allgemeine Weg nimmt den ganzen Rahmen, den Ueberstand der Zeilen mit einem halben
        ''' Geviert Rand (MeasureAnnotationTextExtent) und die Effektraender ueber die groessere
        ''' Kante. Bei einer grossen Zahl in einem hohen Rahmen war das das Doppelte bis Dreifache der
        ''' bemalten Flaeche, und jeder Zugschritt im gebackenen Block rechnete die ganze Szene darin
        ''' neu. Das Rechteck bestimmt ausserdem, welche Objekte ein Patch zeichnet (QuickReject), wie
        ''' weit die Mischflaeche reicht und welche Ebenen ein Zusammenlegen erfasst.
        '''
        ''' Gerechnet wird mit denselben Groessen wie beim Zeichnen: Zeilen und Ausrichtung wie in
        ''' DrawWrappedText (MeasureAnnotationTextInk mit der Rahmenbreite), Effekte bezogen auf die
        ''' kleinere Kante des RAHMENS und skaliert um seine Mitte (DrawAnnotationEffects und
        ''' DrawSilhouetteEffects). Jeder Rand ist eine obere Schranke:
        ''' - Kontur: mit Lage aussen oder innen doppelt so breit gezeichnet, an spitzen Ecken bis zur
        '''   Gehrungsgrenze, dazu drei Sigma des weichen Rands.
        ''' - Schatten: die Silhouette um die Mitte skaliert und versetzt, drei Sigma Weichzeichnung,
        '''   dazu ein Bildpunkt je Skalierungsstufe fuer das Abtasten der vergroesserten Maske.
        ''' - Schein: Dilate und drei Sigma, dazu acht Punkte des verkleinerten Rasters, auf dem er
        '''   gerechnet wird (Abtasten beim Verkleinern und Vergroessern, Runden des Dilate). Der
        '''   Massstab dieses Rasters haengt an der Maskengroesse; genommen wird der kleinste, den eine
        '''   Maske in Bild- oder Objekt-Bitmap erreichen kann.
        ''' Innenschatten und inneres Gluehen bleiben in der Silhouette.
        '''
        ''' Ausgenommen sind Text am Pfad (die Zeichen stehen auf einer Kurve), Objekte mit eigenen
        ''' Anpassungen (eine Weichzeichnung traegt ueber die Zeichen hinaus, und die Ebene haengt am
        ''' Rechteck), verzerrte Objekte und ein Text ohne sichtbares Zeichen.
        '''
        ''' Gilt fuer Textobjekte und fuer Wasserzeichen ohne Bild: beide zeichnet DrawAnnotationText
        ''' gleich, das Wasserzeichen nur an einem Rahmen, den sein Anker festlegt.</summary>
        ''' <param name="text">Der gezeichnete Text, beim Wasserzeichen ohne eigenen Text "FerrumPix".</param>
        Private Shared Function ComputeTextInkDirtyRect(sourceWidth As Integer, sourceHeight As Integer,
                                                        annotation As ImageAnnotation, text As String,
                                                        frame As SKRect) As SKRectI?
            If Not String.IsNullOrWhiteSpace(annotation.TextPathKind) OrElse
               Not String.IsNullOrWhiteSpace(annotation.PathPoints) Then Return Nothing
            If HasObjectAdjustments(annotation) OrElse HasWarp(annotation) Then Return Nothing
            Dim fontSize = Math.Max(8.0F, annotation.FontSizePixels)
            Dim ink = MeasureAnnotationTextInk(text, annotation.FontFamily, fontSize,
                                               annotation.LetterSpacingPercent, annotation.Bold, annotation.Italic,
                                               0.0F, annotation.TextAlignment, frame.Width, annotation.LineSpacingPercent)
            If ink.IsEmpty Then Return Nothing
            ink.Offset(frame.Left, frame.Top)

            Dim strokeReach = 0.0F
            If annotation.StrokeWidth > 0 Then
                Dim strokeWidth = Math.Max(1.0F, annotation.StrokeWidth)
                Dim widthFactor = If(NormalizedStrokePosition(annotation.StrokePosition) = "Center", 1.0F, 2.0F)
                strokeReach = strokeWidth * widthFactor / 2.0F * DefaultStrokeMiterLimit +
                              3.0F * StrokeBlurSigma(annotation.StrokeHardness, strokeWidth)
            End If
            Dim silhouette = SKRect.Inflate(ink, strokeReach + TextInkMargin, strokeReach + TextInkMargin)
            Dim painted = silhouette

            Dim objSize = Math.Max(1.0F, Math.Min(frame.Width, frame.Height))
            If annotation.ShadowEnabled Then
                Dim scale = Clamp(annotation.ShadowSizePercent, 10, 400) / 100.0F
                Dim blur = objSize * Clamp(annotation.ShadowBlur, 0, 100) / 100.0F * ShadowBlurSigmaFactor
                Dim dx = objSize * annotation.ShadowOffsetXPercent / 100.0F
                Dim dy = objSize * annotation.ShadowOffsetYPercent / 100.0F
                Dim shadow = New SKRect(frame.MidX + (silhouette.Left - frame.MidX) * scale + dx,
                                        frame.MidY + (silhouette.Top - frame.MidY) * scale + dy,
                                        frame.MidX + (silhouette.Right - frame.MidX) * scale + dx,
                                        frame.MidY + (silhouette.Bottom - frame.MidY) * scale + dy)
                Dim shadowPad = 3.0F * blur + 2.0F * Math.Max(1.0F, scale) + TextInkMargin
                shadow.Inflate(shadowPad, shadowPad)
                painted.Union(shadow)
            End If
            If annotation.GlowEnabled Then
                Dim glowReach = objSize * Clamp(annotation.GlowBlur, 0, 100) / 100.0F * 1.5F
                Dim glowDilate = Math.Max(0, CInt(Math.Round(glowReach * 0.5F)))
                Dim glowSigma = Math.Max(0.1F, glowReach * 0.17F)
                ' Die groesste denkbare Maske: das ganze Bild (gedrehtes Objekt) oder die
                ' Objekt-Bitmap des Kompositors, die um Ueberstand und alle Effektraender waechst.
                Dim maskBound = Math.Max(Math.Max(frame.Width, frame.Height), Math.Max(silhouette.Width, silhouette.Height)) +
                                2.0F * (fontSize + glowReach * 1.7F + objSize + strokeReach + 16.0F)
                Dim longestSide = Math.Max(CSng(Math.Max(sourceWidth, sourceHeight)), maskBound)
                Dim glowScale = 1.0F
                If glowDilate > MaxGlowDilatePx Then glowScale = MaxGlowDilatePx / CSng(glowDilate)
                If longestSide > MaxGlowDim Then glowScale = Math.Min(glowScale, MaxGlowDim / longestSide)
                Dim glowPad = glowDilate + 3.0F * glowSigma + 8.0F / glowScale + TextInkMargin
                painted.Union(SKRect.Inflate(silhouette, glowPad, glowPad))
            End If

            ' Erst spiegeln, dann drehen, beides um die Rahmenmitte - die Reihenfolge der Leinwand in
            ' DrawAnnotationOnCanvas, von innen nach aussen gelesen.
            If annotation.FlipHorizontal Then
                painted = New SKRect(2.0F * frame.MidX - painted.Right, painted.Top, 2.0F * frame.MidX - painted.Left, painted.Bottom)
            End If
            If annotation.FlipVertical Then
                painted = New SKRect(painted.Left, 2.0F * frame.MidY - painted.Bottom, painted.Right, 2.0F * frame.MidY - painted.Top)
            End If
            If Math.Abs(annotation.RotationDegrees) > 0.01F Then
                Dim radians = annotation.RotationDegrees * Math.PI / 180.0
                Dim cos = Math.Cos(radians), sin = Math.Sin(radians)
                Dim xs = {painted.Left, painted.Right, painted.Right, painted.Left}
                Dim ys = {painted.Top, painted.Top, painted.Bottom, painted.Bottom}
                Dim minX = Single.MaxValue, minY = Single.MaxValue
                Dim maxX = Single.MinValue, maxY = Single.MinValue
                For i = 0 To 3
                    Dim px = xs(i) - frame.MidX, py = ys(i) - frame.MidY
                    Dim x = CSng(frame.MidX + px * cos - py * sin)
                    Dim y = CSng(frame.MidY + px * sin + py * cos)
                    minX = Math.Min(minX, x) : maxX = Math.Max(maxX, x)
                    minY = Math.Min(minY, y) : maxY = Math.Max(maxY, y)
                Next
                painted = New SKRect(minX - TextInkMargin, minY - TextInkMargin, maxX + TextInkMargin, maxY + TextInkMargin)
            End If
            Return ClampRectToBitmap(InflateToRectI(painted, 0.0F), sourceWidth, sourceHeight)
        End Function

        Public Shared Function ComputePixelPaintDirtyRect(sourceWidth As Integer,
                                                          sourceHeight As Integer,
                                                          paintStroke As PixelPaintStroke,
                                                          Optional lastStroke As BrushStroke = Nothing) As SKRectI
            If paintStroke Is Nothing OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return SKRectI.Empty
            Dim renderStroke = paintStroke.ToRenderAnnotation()
            If lastStroke IsNot Nothing Then renderStroke.Strokes = New List(Of BrushStroke) From {lastStroke}
            Return ComputeAnnotationDirtyRect(sourceWidth, sourceHeight, renderStroke)
        End Function

        ''' <summary>Rechnet ein Rect von einem Koordinatenraum in einen anderen um (z.B. Basis-Bildpixel ->
        ''' gedeckelte Preview). Konservativ gerundet (Floor/Ceiling), damit der Zielbereich nie kleiner wird
        ''' als der Quellbereich - ein zu kleines Dirty-Rect liesse Randpixel veraltet stehen.</summary>
        Public Shared Function ScaleRectBetweenSpaces(rect As SKRectI,
                                                      fromWidth As Integer, fromHeight As Integer,
                                                      toWidth As Integer, toHeight As Integer) As SKRectI
            If rect.IsEmpty OrElse fromWidth <= 0 OrElse fromHeight <= 0 OrElse toWidth <= 0 OrElse toHeight <= 0 Then
                Return SKRectI.Empty
            End If
            If fromWidth = toWidth AndAlso fromHeight = toHeight Then Return rect
            Dim sx = toWidth / CDbl(fromWidth)
            Dim sy = toHeight / CDbl(fromHeight)
            Return New SKRectI(CInt(Math.Floor(rect.Left * sx)),
                               CInt(Math.Floor(rect.Top * sy)),
                               CInt(Math.Ceiling(rect.Right * sx)),
                               CInt(Math.Ceiling(rect.Bottom * sy)))
        End Function

        Public Shared Function UnionRects(a As SKRectI, b As SKRectI) As SKRectI
            If a.IsEmpty Then Return b
            If b.IsEmpty Then Return a
            Return New SKRectI(Math.Min(a.Left, b.Left),
                               Math.Min(a.Top, b.Top),
                               Math.Max(a.Right, b.Right),
                               Math.Max(a.Bottom, b.Bottom))
        End Function

        Private Shared Function InflateToRectI(rect As SKRect, padding As Single) As SKRectI
            Return New SKRectI(CInt(Math.Floor(rect.Left - padding)),
                               CInt(Math.Floor(rect.Top - padding)),
                               CInt(Math.Ceiling(rect.Right + padding)),
                               CInt(Math.Ceiling(rect.Bottom + padding)))
        End Function

        Friend Shared Function ClampRectToBitmap(rect As SKRectI, width As Integer, height As Integer) As SKRectI
            If width <= 0 OrElse height <= 0 OrElse rect.IsEmpty Then Return SKRectI.Empty
            Dim left = Math.Max(0, Math.Min(width, rect.Left))
            Dim top = Math.Max(0, Math.Min(height, rect.Top))
            Dim right = Math.Max(left, Math.Min(width, rect.Right))
            Dim bottom = Math.Max(top, Math.Min(height, rect.Bottom))
            If right <= left OrElse bottom <= top Then Return SKRectI.Empty
            Return New SKRectI(left, top, right, bottom)
        End Function

        Private Shared Function RotationBounds(rect As SKRect, degrees As Single) As SKRect
            If Math.Abs(degrees) < 0.01F Then Return rect
            Dim radians = degrees * Math.PI / 180.0
            Dim cos = Math.Cos(radians)
            Dim sin = Math.Sin(radians)
            Dim cx = rect.MidX
            Dim cy = rect.MidY
            Dim xs = New Single() {rect.Left, rect.Right, rect.Right, rect.Left}
            Dim ys = New Single() {rect.Top, rect.Top, rect.Bottom, rect.Bottom}
            Dim minX As Single = Single.MaxValue
            Dim minY As Single = Single.MaxValue
            Dim maxX As Single = Single.MinValue
            Dim maxY As Single = Single.MinValue
            For i = 0 To 3
                Dim dx = xs(i) - cx
                Dim dy = ys(i) - cy
                Dim x = CSng(cx + dx * cos - dy * sin)
                Dim y = CSng(cy + dx * sin + dy * cos)
                minX = Math.Min(minX, x)
                minY = Math.Min(minY, y)
                maxX = Math.Max(maxX, x)
                maxY = Math.Max(maxY, y)
            Next
            Return New SKRect(minX, minY, maxX, maxY)
        End Function

        ' Obergrenze für die interne Renderauflösung des Auswahl-Overlays. Das Bitmap wird ohnehin
        ' per Stretch="Fill" auf die Bildschirmgröße skaliert, daher genügt eine gedeckelte Auflösung.
        ' Wichtig für die Performance: RenderAnnotationOverlay wird bei JEDER Schatten-/Glow-Slider-
        ' Änderung neu aufgerufen (siehe EditorViewModel.SyncSelectedAnnotation) und das Bitmap wächst
        ' um den (bei großem Blur erheblichen) Effekt-Rand - ohne Deckelung würden mehrere hundert MB
        ' pro Slider-Tick auf dem UI-Thread alloziert.
        Private Const MaxOverlayRenderDim As Single = 720.0F

        ''' Ergebnis von RenderAnnotationOverlay: das Bitmap UND die Lage des Objekts darin (Bitmap-Pixel).
        ''' Die View braucht beides: sie legt das Bitmap per Stretch="Fill" und negativen Margins über die
        ''' Objekt-Border. Die Effekt-Ränder sind in Bitmap-Pixeln bemessen, die Border in Display-Pixeln -
        ''' die View darf die Padding-Formel deshalb nicht nachbauen, sondern rechnet dieses Rechteck um
        ''' (siehe EditorView.ComputeSelectedOverlayImageMargin).
        Public NotInheritable Class AnnotationOverlayRender
            Public Property Image As Bitmap
            Public Property BitmapWidth As Double
            Public Property BitmapHeight As Double
            Public Property ObjectX As Double
            Public Property ObjectY As Double
            Public Property ObjectWidth As Double
            Public Property ObjectHeight As Double
        End Class

        ''' <summary>Ergebnis des Skia-Kerns: die Bitmap (Eigentum geht an den Aufrufer) und die Lage
        ''' des Objekts darin, in Bitmap-Pixeln. Grundlage fuer das Auswahl-Overlay (Avalonia-Fassung
        ''' unten) UND fuer den Objekt-Bitmap-Cache des Kompositor-Umbaus - beide muessen dieselbe
        ''' Zeichnung sehen, eine zweite Formel liefe auseinander.</summary>
        Public NotInheritable Class AnnotationOverlaySkRender
            Public Property Bitmap As SKBitmap
            Public Property ObjectX As Integer
            Public Property ObjectY As Integer
            Public Property ObjectWidth As Integer
            Public Property ObjectHeight As Integer
        End Class

        ''' <summary>Zeichnet das selektierte Objekt so, wie es im gebackenen Bild aussieht - Silhouette
        ''' mit Schatten und Glühen, darüber das Objekt selbst. Die View legt das Bitmap deckungsgleich
        ''' über die Objekt-Border (siehe AnnotationOverlayRender).</summary>
        Public Shared Function RenderAnnotationOverlay(annotation As ImageAnnotation, pixelWidth As Integer, pixelHeight As Integer) As AnnotationOverlayRender
            Dim sk = RenderAnnotationOverlaySk(annotation, pixelWidth, pixelHeight)
            If sk Is Nothing Then Return Nothing
            Using sk.Bitmap
                Return New AnnotationOverlayRender With {
                    .Image = ToAvaloniaBitmap(sk.Bitmap),
                    .BitmapWidth = sk.Bitmap.Width,
                    .BitmapHeight = sk.Bitmap.Height,
                    .ObjectX = sk.ObjectX,
                    .ObjectY = sk.ObjectY,
                    .ObjectWidth = sk.ObjectWidth,
                    .ObjectHeight = sk.ObjectHeight
                }
            End Using
        End Function

        ''' <summary>Aufloesung und Raender des Objekt-Bitmaps, wie <see cref="RenderAnnotationOverlaySk"/>
        ''' sie nimmt: der ungedrehte, auf die Aufloesung skalierte Klon, die Objektgroesse im Bitmap
        ''' und der Rand fuer Kontur, Schatten, Gluehen und ueberstehenden Text.</summary>
        Private NotInheritable Class OverlayLayout
            Public RenderAnnotation As ImageAnnotation
            Public RenderScale As Single
            Public ObjectWidth As Integer
            Public ObjectHeight As Integer
            Public LeftPad As Integer
            Public TopPad As Integer
            Public RightPad As Integer
            Public BottomPad As Integer
        End Class

        ''' <summary>Wo das Objekt-Bitmap samt Raendern liegt, in Einheiten von
        ''' <paramref name="pixelWidth"/> und <paramref name="pixelHeight"/> und relativ zur linken oberen
        ''' Ecke des Objektrechtecks, ungedreht. Ohne zu zeichnen: der Kompositor fragt es VOR dem
        ''' Rendern, um zu wissen, ob das Bitmap ueber den Bildrand reicht.</summary>
        Friend Shared Function ComputeOverlayExtent(annotation As ImageAnnotation, pixelWidth As Integer, pixelHeight As Integer,
                                                    Optional maxRenderDimension As Single = MaxOverlayRenderDim) As SKRect
            If annotation Is Nothing Then Return SKRect.Empty
            Dim layout = ComputeOverlayLayout(annotation, pixelWidth, pixelHeight, maxRenderDimension)
            Dim s = Math.Max(0.000001F, layout.RenderScale)
            Return New SKRect(-layout.LeftPad / s, -layout.TopPad / s,
                              (layout.ObjectWidth + layout.RightPad) / s, (layout.ObjectHeight + layout.BottomPad) / s)
        End Function

        Private Shared Function ComputeOverlayLayout(annotation As ImageAnnotation, pixelWidth As Integer, pixelHeight As Integer,
                                                     maxRenderDimension As Single) As OverlayLayout
            Dim renderAnnotation = annotation.Clone()
            renderAnnotation.RotationDegrees = 0

            ' Interne Objektauflösung (gedeckelt, Seitenverhältnis erhalten). Die Ränder sind damit in
            ' Bitmap-Pixeln bemessen, nicht in Display-Pixeln; die View rechnet sie über das zurückgegebene
            ' Objekt-Rechteck um, statt die Formel nachzubauen.
            Dim requestedLongest = CSng(Math.Max(1, Math.Max(pixelWidth, pixelHeight)))
            Dim cap = If(maxRenderDimension > 0, maxRenderDimension, MaxOverlayRenderDim)
            Dim renderScale = If(requestedLongest > cap, cap / requestedLongest, 1.0F)
            Dim objW = Math.Max(1, CInt(Math.Round(Math.Max(1, pixelWidth) * renderScale)))
            Dim objH = Math.Max(1, CInt(Math.Round(Math.Max(1, pixelHeight) * renderScale)))

            ' Schriftgrad und Konturbreite stehen in Bildpixeln und müssen mit dem Objekt-Rechteck
            ' schrumpfen - am Klon selbst, nicht nur in lokalen Variablen: DrawAnnotationShape und
            ' DrawAnnotationEffects lesen für Text und Kontur direkt aus der Annotation weiter. Beim
            ' Backen erledigt ScaleAnnotationForSource dasselbe.
            renderAnnotation.FontSizePixels *= renderScale
            renderAnnotation.StrokeWidth *= renderScale

            Dim objSize = CSng(Math.Max(1, Math.Min(objW, objH)))
            ' Schattengröße >100% lässt den (um seine Mitte skalierten) Schatten übers Objekt hinauswachsen;
            ' der Wachstumsrand wird über die größere Objektkante bemessen, damit auf keiner Achse abgeschnitten wird.
            Dim shadowGrow = If(renderAnnotation.ShadowEnabled, Math.Max(objW, objH) * Math.Max(0.0F, Clamp(renderAnnotation.ShadowSizePercent, 10, 400) / 100.0F - 1.0F) * 0.5F, 0.0F)
            ' Faktor 1.7 deckt die Glow-Reichweite (Dilate + Blur, siehe DrawAnnotationEffects: ~1.5x objSize
            ' bei Maximalwert) mit etwas Reserve ab.
            Dim glowPad = If(renderAnnotation.GlowEnabled, objSize * Clamp(renderAnnotation.GlowBlur, 0, 100) / 100.0F * 1.7F, 0.0F)
            Dim shadowPad = If(renderAnnotation.ShadowEnabled, objSize * Clamp(renderAnnotation.ShadowBlur, 0, 100) / 100.0F * ShadowBlurSigmaFactor * 3.0F + shadowGrow, 0.0F)
            Dim offsetX = If(renderAnnotation.ShadowEnabled, objSize * renderAnnotation.ShadowOffsetXPercent / 100.0F, 0.0F)
            Dim offsetY = If(renderAnnotation.ShadowEnabled, objSize * renderAnnotation.ShadowOffsetYPercent / 100.0F, 0.0F)
            ' Die Kontur wird mittig auf der Objektkante gezeichnet und ragt daher um ihre halbe
            ' Breite aus dem Rechteck. Dieser Rand gehoert auch ohne Schatten/Gluehen in das
            ' Overlay: das selektierte Objekt kommt aus dieser Bitmap, waehrend die Auswahlbox
            ' nur seine eigentliche Objektgroesse beschreibt. Ohne den Rand schnitt eine dicke
            ' Kontur an der Bitmapkante ab; ein aktivierter Schatten verdeckte den Fehler nur,
            ' weil sein Effekt-Rand zufaellig gross genug war.
            ' Mit Lage und Haerte reicht sie weiter: aussen um die ganze Breite, dazu der weiche Rand
            ' (ObjectStrokeReach).
            Dim strokePad = ObjectStrokeReach(renderAnnotation)
            Dim effectPad = Math.Max(strokePad, Math.Max(glowPad, shadowPad))
            If Not String.IsNullOrWhiteSpace(renderAnnotation.TextPathKind) Then
                effectPad = Math.Max(effectPad, renderAnnotation.FontSizePixels * ComputeTextPathFitRatio(renderAnnotation) * 1.2F)
            End If
            ' Auf ganze Pixel aufrunden, damit das Objekt verlustfrei im Bitmap-Raster liegt: die View
            ' skaliert genau dieses Rechteck auf die Border, jeder Bruchteil würde das Objekt verzerren.
            Dim leftPad = CInt(Math.Ceiling(4.0F + effectPad + Math.Max(0.0F, -offsetX)))
            Dim rightPad = CInt(Math.Ceiling(4.0F + effectPad + Math.Max(0.0F, offsetX)))
            Dim topPad = CInt(Math.Ceiling(4.0F + effectPad + Math.Max(0.0F, -offsetY)))
            Dim bottomPad = CInt(Math.Ceiling(4.0F + effectPad + Math.Max(0.0F, offsetY)))

            ' TEXT, DER ÜBER DEN RAHMEN HINAUSRAGT, braucht ebenfalls Rand. Ein langes Wort oder ein
            ' Wasserzeichen mit großer Schrift reicht über seinen Rahmen, und der gebackene Weg zeichnet
            ' es ganz - hier wurde es an der Bitmapkante abgeschnitten. Die Anzeige zeigte den Text
            ' dadurch woanders, als er im Ergebnis steht, und beim Zusammenlegen schien er zu springen
            ' (Nutzerbefund). Auf dem Textpfad deckt effectPad das schon ab.
            Dim overlayKind = If(renderAnnotation.Kind, "Text").Trim().ToLowerInvariant()
            Dim drawnText = ""
            If overlayKind = "watermark" Then
                If String.IsNullOrWhiteSpace(renderAnnotation.ImagePath) Then
                    drawnText = If(String.IsNullOrWhiteSpace(renderAnnotation.Text), "FerrumPix", renderAnnotation.DisplayText())
                End If
            ElseIf overlayKind = "text" OrElse overlayKind = "" Then
                drawnText = If(renderAnnotation.DisplayText(), "")
            End If
            If drawnText.Length > 0 AndAlso String.IsNullOrWhiteSpace(renderAnnotation.TextPathKind) Then
                Dim extent = MeasureAnnotationTextExtent(drawnText, renderAnnotation.FontFamily,
                                                         Math.Max(8.0F, renderAnnotation.FontSizePixels),
                                                         renderAnnotation.LetterSpacingPercent,
                                                         renderAnnotation.Bold, renderAnnotation.Italic,
                                                         renderAnnotation.StrokeWidth,
                                                         renderAnnotation.LineSpacingPercent)
                If Not extent.IsEmpty Then
                    leftPad += CInt(Math.Ceiling(Math.Max(0.0F, -extent.Left)))
                    topPad += CInt(Math.Ceiling(Math.Max(0.0F, -extent.Top)))
                    rightPad += CInt(Math.Ceiling(Math.Max(0.0F, extent.Right - objW)))
                    bottomPad += CInt(Math.Ceiling(Math.Max(0.0F, extent.Bottom - objH)))
                End If
            End If

            Return New OverlayLayout With {
                .RenderAnnotation = renderAnnotation,
                .RenderScale = renderScale,
                .ObjectWidth = objW,
                .ObjectHeight = objH,
                .LeftPad = leftPad,
                .TopPad = topPad,
                .RightPad = rightPad,
                .BottomPad = bottomPad
            }
        End Function

        ''' <summary>Der Skia-Kern: Objekt inkl. Effekten und eigenen Pixel-Anpassungen, Drehung bewusst
        ''' NICHT eingerechnet (die legt der Anzeiger als Transformation darueber), Lage nicht enthalten.
        ''' Genau die Eigenschaften, die den Objekt-Bitmap-Cache tragen.
        '''
        ''' <paramref name="maxRenderDimension"/>: Deckel der internen Aufloesung. Der GHOST nimmt die
        ''' 720 (er wird ohnehin auf die Bildschirmgroesse gestreckt und bei jedem Effektregler-Tick
        ''' neu gerendert); der Objekt-Bitmap-Cache rendert UNGEDECKELT in Szenenaufloesung - das
        ''' komponierte Bild muss pixelgleich zur gebackenen Qualitaet sein.
        '''
        ''' <paramref name="measureClip"/>: der Teil des Objekts, der IM BILD liegt, als Vieleck in
        ''' denselben Einheiten wie <see cref="ComputeOverlayExtent"/>. Nur die Bildstatistik der
        ''' eigenen Anpassungen (Median und Spitze fuer Lichter, Tiefen und Weiss) sieht dann allein
        ''' diesen Teil, wie der Bildrender, der das Objekt auf einer Ebene in Bildgroesse rechnet und
        ''' den Rest dabei abschneidet. Gezeichnet wird trotzdem das ganze Objekt. Nothing, wenn das
        ''' Bitmap ganz im Bild liegt. Bei einem verzerrten Objekt liegt das Vieleck im Bezug des
        ''' Objektrechtecks; das Bitmap wird um die Verzerrung groesser, das Rechteck bleibt.
        '''
        ''' <paramref name="applyOwnWarp"/>: die eigene Verzerrung des Objekts hier rechnen, VOR den
        ''' Anpassungen (der Objekt-Bitmap-Cache). ObjectX und ObjectY geben dann die Lage des
        ''' Objektrechtecks im verzerrten Bitmap an.
        '''
        ''' <paramref name="sceneShortEdge"/>: kurze Kante des Bildes im Massstab von
        ''' <paramref name="pixelWidth"/>, fuer die Korngroesse der eigenen Anpassungen (ObjectFrame).
        ''' <paramref name="sceneScale"/>: siehe <see cref="ObjectSceneScale"/>.
        '''
        ''' Diese Huelle ist der Messpunkt um ein einzelnes Objekt, wie es der Kompositor des Editors
        ''' zeichnet; gerechnet wird in <see cref="RenderAnnotationOverlaySkCore"/>.</summary>
        Public Shared Function RenderAnnotationOverlaySk(annotation As ImageAnnotation, pixelWidth As Integer, pixelHeight As Integer,
                                                         Optional maxRenderDimension As Single = MaxOverlayRenderDim,
                                                         Optional measureClip As SKPoint() = Nothing,
                                                         Optional applyOwnWarp As Boolean = False,
                                                         Optional sceneShortEdge As Integer = 0,
                                                         Optional sceneScale As Double = 1.0) As AnnotationOverlaySkRender
            Return PerformanceTraceService.Measure("Objekte: einzelnes Objekt zeichnen",
                Function() RenderAnnotationOverlaySkCore(annotation, pixelWidth, pixelHeight, maxRenderDimension, measureClip, applyOwnWarp,
                                                         sceneShortEdge, sceneScale))
        End Function

        Private Shared Function RenderAnnotationOverlaySkCore(annotation As ImageAnnotation, pixelWidth As Integer, pixelHeight As Integer,
                                                              maxRenderDimension As Single, measureClip As SKPoint(),
                                                              applyOwnWarp As Boolean, sceneShortEdge As Integer,
                                                              sceneScale As Double) As AnnotationOverlaySkRender
            If annotation Is Nothing Then Return Nothing
            Dim layout = ComputeOverlayLayout(annotation, pixelWidth, pixelHeight, maxRenderDimension)
            Dim renderAnnotation = layout.RenderAnnotation
            Dim renderScale = layout.RenderScale
            Dim objW = layout.ObjectWidth
            Dim objH = layout.ObjectHeight
            Dim leftPad = layout.LeftPad
            Dim topPad = layout.TopPad
            Dim rightPad = layout.RightPad
            Dim bottomPad = layout.BottomPad

            ' Das Bitmap um die Effekt-Ränder VERGRÖSSERN (nicht das Objekt hineinschrumpfen): so wird
            ' der Schatten/Glow nie an der Bitmap-Kante abgeschnitten - im Gegensatz zum gebackenen Bild,
            ' das ins ganze Foto ausbluten kann.
            ' Damit entfällt auch der frühere "Reset auf 2px"-Notausgang, der bei flachen/breiten Objekten
            ' (Effekt-Rand > Objektgröße) die Auswahl-Vorschau komplett von der gebackenen Ansicht abweichen ließ.
            Dim width = objW + leftPad + rightPad
            Dim height = objH + topPad + bottomPad

            Dim rect = SKRect.Create(leftPad, topPad, objW, objH)
            Dim kind = If(renderAnnotation.Kind, "Text").Trim().ToLowerInvariant()
            Dim x = rect.Left
            Dim y = rect.Top
            Dim maxWidth = rect.Width
            Dim fontSize = Math.Max(8.0F, renderAnnotation.FontSizePixels)
            Dim alphaFactor = Clamp(renderAnnotation.Opacity, 0, 100) / 100.0F
            Dim fill = ApplyAlpha(ParseColor(renderAnnotation.FillColor, SKColors.White), alphaFactor)
            Dim stroke = ApplyAlpha(ParseColor(renderAnnotation.StrokeColor, SKColors.Black), alphaFactor)
            ' NULL HEISST KEINE KONTUR - dieselbe Regel wie im Bildrender (DrawAnnotationOnCanvas).
            ' Die Untergrenze steht hier ein ZWEITES Mal, und genau daran zeichnete der Kompositor
            ' weiter eine Haarlinie, nachdem der Bildrender sie schon nicht mehr zog: das markierte
            ' Objekt kommt aus DIESEM Weg (Nutzerbefund: "beim Pfad bleibt weiterhin eine
            ' Linie zu sehen"). Zwei Stellen, eine Regel - siehe EDITOR_OBJEKTE.md.
            Dim strokeWidth = If(renderAnnotation.StrokeWidth <= 0.0F, 0.0F,
                                 Math.Max(1.0F, renderAnnotation.StrokeWidth))

            ' KEIN Using: das Bitmap gehoert ab hier dem Aufrufer (Overlay-Fassung oder Cache).
            Dim bitmap = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Using canvas = New SKCanvas(bitmap)
                canvas.Clear(SKColors.Transparent)
                ' Die DREHUNG legt die View über eine RenderTransform auf das Overlay (oben deshalb auf 0
                ' gesetzt) - die SPIEGELUNG aber nicht. Ohne sie zeigte das Overlay ein markiertes Objekt
                ' ungespiegelt an, und Spiegeln sah aus, als täte es gar nichts: das gebackene Bild, in
                ' dem die Spiegelung längst drin war, blendet das markierte Objekt ja aus.
                If renderAnnotation.FlipHorizontal OrElse renderAnnotation.FlipVertical Then
                    canvas.Translate(rect.MidX, rect.MidY)
                    canvas.Scale(If(renderAnnotation.FlipHorizontal, -1.0F, 1.0F),
                                 If(renderAnnotation.FlipVertical, -1.0F, 1.0F))
                    canvas.Translate(-rect.MidX, -rect.MidY)
                End If
                If renderAnnotation.HasOuterEffects() Then
                    DrawAnnotationEffects(canvas, kind, renderAnnotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor, width, height)
                End If
                DrawAnnotationShape(canvas, kind, renderAnnotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor)
                ' Innen nach dem Objekt, wie im Bildrender (DrawAnnotationOnCanvas).
                If renderAnnotation.HasInnerEffects() Then
                    DrawAnnotationEffects(canvas, kind, renderAnnotation, rect, x, y, maxWidth, fontSize, fill, stroke, strokeWidth, alphaFactor, width, height, inner:=True)
                End If
            End Using

            ' DIE EIGENE VERZERRUNG VOR DEN ANPASSUNGEN, wie im Bildrender (RenderAnnotationToLayer):
            ' sie ist Geometrie und kann helle und dunkle Teile verschieden stark vergroessern, also
            ' Statistik und Umgebung der Tonregler aendern. Der Bezug ist das Objektrechteck; das
            ' Bitmap kann dabei wachsen, und die Lage des Objekts darin wandert mit.
            Dim objectX = leftPad
            Dim objectY = topPad
            If applyOwnWarp AndAlso renderAnnotation.OwnWarp IsNot Nothing AndAlso Not renderAnnotation.OwnWarp.IsEmpty Then
                Dim layerX = -objectX, layerY = -objectY
                Dim warped = WarpObjectLayer(bitmap, renderAnnotation.OwnWarp, objW, objH, layerX, layerY)
                If warped IsNot Nothing Then
                    bitmap.Dispose()
                    bitmap = warped
                    objectX = -layerX
                    objectY = -layerY
                End If
            End If

            If HasObjectAdjustments(renderAnnotation) Then
                Dim objectAdj = renderAnnotation.Adjustments.ExtractPixelAdjustments()
                ' Weichzeichnen und Tilt-Shift laufen ueber das Objekt hinaus und brauchen dort Platz.
                Dim blurMargin = If(objectAdj.UsesObjectFrameModel1(), ObjectBlurReach(objectAdj, Math.Min(bitmap.Width, bitmap.Height)), 0)
                If blurMargin > 0 Then
                    Dim widened = WithEmptyMargin(bitmap, blurMargin)
                    bitmap.Dispose()
                    bitmap = widened
                    objectX += blurMargin
                    objectY += blurMargin
                End If
                Dim measureMask = RasterizeMeasureClip(measureClip, bitmap.Width, bitmap.Height, objectX, objectY, renderScale)
                ' Bezug der oertlichen Lichter und Tiefen ist das Objektrechteck, wie im Bildrender
                ' (DrawAnnotationViaLayer), nicht dieses Bitmap samt Effektrand.
                Dim processed = ProcessObjectLayer(bitmap, objectAdj, SKRect.Create(objectX, objectY, objW, objH),
                                                   sceneShortEdge * CDbl(renderScale), measureMask, Math.Min(1.0, sceneScale * renderScale))
                If Not Object.ReferenceEquals(processed, bitmap) Then bitmap.Dispose()
                bitmap = processed
            End If

            Return New AnnotationOverlaySkRender With {
                .Bitmap = bitmap,
                .ObjectX = objectX,
                .ObjectY = objectY,
                .ObjectWidth = objW,
                .ObjectHeight = objH
            }
        End Function

        ''' <summary>Das Vieleck aus <see cref="RenderAnnotationOverlaySk"/> als Maske ueber dem
        ''' Objekt-Bitmap: ein Byte je Bildpunkt, 0 ausserhalb. Ohne Kantenglaettung, damit ein
        ''' Bildpunkt ganz dazugehoert oder gar nicht, wie auf der Ebene in Bildgroesse. Nothing ohne
        ''' Vieleck.</summary>
        Private Shared Function RasterizeMeasureClip(clip As SKPoint(), width As Integer, height As Integer,
                                                     leftPad As Integer, topPad As Integer, renderScale As Single) As Byte()
            If clip Is Nothing OrElse clip.Length < 3 OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            Using mask = New SKBitmap(New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul))
                Using canvas = New SKCanvas(mask)
                    canvas.Clear(SKColors.Transparent)
                    canvas.Translate(leftPad, topPad)
                    canvas.Scale(renderScale)
                    Using path = New SKPath()
                        path.AddPoly(clip, close:=True)
                        Using paint = New SKPaint With {.Color = SKColors.White, .IsAntialias = False, .Style = SKPaintStyle.Fill}
                            canvas.DrawPath(path, paint)
                        End Using
                    End Using
                End Using
                Dim result = New Byte(width * height - 1) {}
                Dim rowBytes = mask.RowBytes
                Dim source = mask.GetPixels()
                For y = 0 To height - 1
                    Marshal.Copy(IntPtr.Add(source, y * rowBytes), result, y * width, width)
                Next
                Return result
            End Using
        End Function

        ''' <summary>Zeilenabstand des gebackenen Textes, aus den Metriken der Schrift statt aus einem
        ''' festen Faktor. Genau diesen Abstand benutzt auch Avalonia, wenn an der Live-Textbox kein
        ''' LineHeight gesetzt ist - beides liest dieselben hhea-Werte über SkiaSharp. Ein eigener Faktor
        ''' hier (früher 1.22) ließ mehrzeiligen Text im Editor enger stehen als im Ergebnis; ihn über
        ''' TextBox.LineHeight nachzuziehen verschob dafür die erste Zeile nach unten, weil Avalonia die
        ''' zusätzliche Durchschusshöhe über der Grundlinie verteilt.</summary>
        Private Shared Function GetLineHeight(metrics As SKFontMetrics) As Single
            Return -metrics.Ascent + metrics.Descent + metrics.Leading
        End Function

        ''' <summary>Der Abstand von Grundlinie zu Grundlinie, mit dem ein Textobjekt seine Zeilen
        ''' setzt: eingestellt (<see cref="ImageAnnotation.LineSpacingPercent"/> größer 0) in Prozent
        ''' des Grads, sonst automatisch aus den Metriken der Schrift wie bisher. Alle Wege, die
        ''' Zeilen setzen oder messen, gehen hierüber, damit Bild, Rahmen und Schreibmarke dieselben
        ''' Grundlinien haben.</summary>
        Friend Shared Function GetTextLineHeight(font As SKFont, lineSpacingPercent As Single) As Single
            If lineSpacingPercent > 0 Then Return font.Size * lineSpacingPercent / 100.0F
            Return GetLineHeight(font.Metrics)
        End Function

        ''' <summary>Zeilenabstand in Pixeln für einen Schriftschnitt - für die Größenschätzung des
        ''' Textrechtecks im EditorViewModel.</summary>
        Public Shared Function GetBakedTextLineHeight(fontFamily As String, fontSize As Single,
                                                      Optional lineSpacingPercent As Single = 0) As Double
            If fontSize <= 0 Then Return 0
            Using font = CreateFont(fontFamily, fontSize)
                Return GetTextLineHeight(font, lineSpacingPercent)
            End Using
        End Function

        ''' <summary>Der Zeilenabstand, mit dem DrawWrappedText dieses Textobjekt setzt: derselbe
        ''' Schnitt samt Ersatzschrift für fehlende Zeichen, derselbe Grad, der eingestellte
        ''' Zeilenabstand. Der PSD-Import fragt damit den automatischen Abstand der Schrift ab.</summary>
        Public Shared Function GetTextAnnotationLineHeight(annotation As ImageAnnotation) As Double
            If annotation Is Nothing OrElse annotation.FontSizePixels <= 0 Then Return 0
            Using font = CreateTextFont(annotation.FontFamily, annotation.FontSizePixels, annotation.DisplayText(),
                                        annotation.Bold, annotation.Italic)
                Return GetTextLineHeight(font, annotation.LineSpacingPercent)
            End Using
        End Function

        ''' <summary>DrawWrappedText setzt die Grundlinie der ersten Zeile auf rect.Top + fontSize, die
        ''' Glyphen-Oberkante liegt also um (fontSize - Ascent) unter der Oberkante des Objekt-Rechtecks.
        ''' Avalonia setzt die Glyphen-Oberkante einer TextBox dagegen direkt auf deren Oberkante. Der
        ''' Rückgabewert ist der Versatz, um den die Live-TextBox nach unten geschoben werden muss, damit
        ''' ihre Glyphen dort landen, wo das gebackene Bild sie zeichnet.</summary>
        Public Shared Function GetBakedTextTopOffset(fontFamily As String, fontSize As Single,
                                                     Optional text As String = "", Optional bold As Boolean = False,
                                                     Optional italic As Boolean = False) As Double
            If fontSize <= 0 Then Return 0
            Using font = CreateTextFont(fontFamily, fontSize, If(text, ""), bold, italic)
                Return fontSize + font.Metrics.Ascent
            End Using
        End Function

        Public Shared Function TryGetSvgAspectRatio(iconPath As String) As Double
            If String.IsNullOrWhiteSpace(iconPath) Then Return 1.0

            Dim shape = GetShapePath(iconPath)
            If shape Is Nothing OrElse shape.Bounds.Width <= 0 OrElse shape.Bounds.Height <= 0 Then Return 1.0
            Return Math.Max(0.01, shape.Bounds.Width / shape.Bounds.Height)
        End Function

        Public Shared Function ApplyGeometryAdjustments(sourcePath As String, adj As ImageAdjustments) As Bitmap
            Using original = DecodeForAdjustments(sourcePath, adj)
                If original Is Nothing Then Return Nothing

                Dim processed As SKBitmap = CloneBitmap(original)
                processed = ApplyGeometryPipeline(processed, adj)
                processed = ReplaceBitmap(processed, ApplyDocumentBackground(processed, adj))

                Using processedBitmap = processed
                    Return ToAvaloniaBitmap(processedBitmap)
                End Using
            End Using
        End Function

        Public Shared Function ApplyGeometryAdjustments(source As SKBitmap, adj As ImageAdjustments) As Bitmap
            Return ApplyGeometryAdjustments(source, adj, 0)
        End Function

        Public Shared Function ApplyGeometryAdjustments(source As SKBitmap, adj As ImageAdjustments, maxDimension As Integer) As Bitmap
            If source Is Nothing Then Return Nothing

            Dim workingSource = CreatePreviewWorkingBitmap(source, maxDimension)
            If workingSource Is Nothing Then Return Nothing

            Dim processed As SKBitmap = CloneBitmap(workingSource)
            If Not Object.ReferenceEquals(workingSource, source) Then workingSource.Dispose()
            processed = ApplyGeometryPipeline(processed, adj)
            processed = ReplaceBitmap(processed, ApplyDocumentBackground(processed, adj))

            Using processedBitmap = processed
                Return ToAvaloniaBitmap(processedBitmap)
            End Using
        End Function

        ''' <summary>Geometrie-only-Render als SKBitmap (Vorher-Seite des Zoom-Details): dieselben
        ''' Schritte wie ApplyGeometryAdjustments, aber ohne Avalonia-Konvertierung - der Aufrufer
        ''' extrahiert daraus Viewport-Regionen. Der Aufrufer übernimmt den Besitz.</summary>
        Public Shared Function ApplyGeometryAdjustmentsSk(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing

            Dim processed As SKBitmap = CloneBitmap(source)
            processed = ApplyGeometryPipeline(processed, adj)
            processed = ReplaceBitmap(processed, ApplyDocumentBackground(processed, adj))
            Return processed
        End Function

        ''' <summary>Das Analysebild zum Bild: Histogramm, Waveform oder RGB-Parade, je nach
        ''' Einstellung (siehe AppSettingsService.ScopeMode). Alle drei kosten denselben Decode -
        ''' und genau deshalb wird das Ergebnis gemerkt (siehe <see cref="ScopeImageCache"/>): wer
        ''' zwischen den drei Darstellungen hin und her schaltet, bezahlt den Decode sonst jedes
        ''' Mal neu, obwohl sich am Bild nichts geaendert hat.</summary>
        Public Shared Function BuildScopeImage(sourcePath As String, width As Integer, height As Integer,
                                               Optional scopeMode As String = Nothing) As Bitmap
            Try
                Dim mode = If(String.IsNullOrEmpty(scopeMode), CurrentScopeMode(),
                              AppSettingsService.NormalizeScopeMode(scopeMode))
                Dim sourceKey = ScopeImageCache.FileSourceKey(sourcePath)
                Using cached = ScopeImageCache.TryGetCopy(sourceKey, mode, width, height)
                    If cached IsNot Nothing Then Return ToAvaloniaBitmap(cached)
                End Using

                Using original = DecodeHistogramSource(sourcePath)
                    If original Is Nothing Then Return Nothing
                    Dim scopeImage = RenderScope(original, width, height, mode)
                    If scopeImage Is Nothing Then Return Nothing
                    ' Erst die Anzeige-Kopie erstellen, DANN darf der Speicher das Skia-Bild
                    ' übernehmen. Sonst könnte ein paralleler Lauf beim Cache-Wechsel dieses Bild
                    ' zwischen Put und ToAvaloniaBitmap freigeben.
                    Try
                        Dim result = ToAvaloniaBitmap(scopeImage)
                        ScopeImageCache.Put(sourceKey, mode, width, height, scopeImage)
                        scopeImage = Nothing
                        Return result
                    Finally
                        scopeImage?.Dispose()
                    End Try
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Dasselbe mit eigener Quelle: erst der Zwischenspeicher unter
        ''' <paramref name="sourceKey"/>, und nur wenn dort nichts liegt, wird <paramref name="decode"/>
        ''' gerufen. Der Schluessel muss alles tragen, was das Bild der Quelle veraendert.</summary>
        Public Shared Function BuildScopeImage(sourceKey As String, decode As Func(Of SKBitmap),
                                               width As Integer, height As Integer,
                                               Optional scopeMode As String = Nothing) As Bitmap
            Try
                Dim mode = If(String.IsNullOrEmpty(scopeMode), CurrentScopeMode(),
                              AppSettingsService.NormalizeScopeMode(scopeMode))
                If Not String.IsNullOrEmpty(sourceKey) Then
                    Using cached = ScopeImageCache.TryGetCopy(sourceKey, mode, width, height)
                        If cached IsNot Nothing Then Return ToAvaloniaBitmap(cached)
                    End Using
                End If
                Using source = decode()
                    If source Is Nothing Then Return Nothing
                    Return BuildScopeImage(source, width, height, sourceKey, mode)
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Die eingestellte Darstellung, normiert. Steht im Schluessel des
        ''' Zwischenspeichers und entscheidet in RenderScope ueber den Weg.</summary>
        Private Shared Function CurrentScopeMode() As String
            Return AppSettingsService.NormalizeScopeMode(AppSettingsService.Load().ScopeMode)
        End Function

        ''' <summary>Waehlt die Darstellung. Eine unbekannte Einstellung landet beim Histogramm,
        ''' und das ist auch der Rueckfall, wenn eine der neuen Darstellungen scheitert: lieber
        ''' das gewohnte Bild als ein leeres Feld.</summary>
        Private Shared Function RenderScope(source As SKBitmap, width As Integer, height As Integer,
                                            Optional scopeMode As String = Nothing) As SKBitmap
            Dim mode = If(String.IsNullOrEmpty(scopeMode), CurrentScopeMode(),
                          AppSettingsService.NormalizeScopeMode(scopeMode))
            If mode.StartsWith("Histogram", StringComparison.Ordinal) Then
                Return RenderHistogram(source, width, height, mode.Substring("Histogram".Length))
            End If
            Try
                Return RenderWaveform(source, width, height, mode = "Parade")
            Catch ex As Exception
                DiagnosticLogService.LogException("Scope.Render", ex)
                Return RenderHistogram(source, width, height)
            End Try
        End Function

        ''' <summary>Histogramme einer FPX beschreiben das gespeicherte Ergebnis und werden deshalb
        ''' direkt aus composite.png gebildet. Die normale Decode-Pipeline kann den FPX-ZIP-Container
        ''' selbst nicht dekodieren und lieferte hier bisher ein leeres Histogramm.</summary>
        Private Shared Function DecodeHistogramSource(sourcePath As String) As SKBitmap
            If FpxService.IsFpx(sourcePath) Then
                Using composite = FpxService.ExtractComposite(sourcePath)
                    If composite Is Nothing Then Return Nothing
                    Return SKBitmap.Decode(composite)
                End Using
            End If
            Return DecodeOriented(sourcePath)
        End Function

        ''' <summary>Dasselbe aus einer bereits vorliegenden Bitmap (Editor: die Szene). Mit
        ''' <paramref name="sourceKey"/> wird das Ergebnis gemerkt - der Aufrufer sagt damit, WAS
        ''' derselbe Bildstand ist; im Editor ist das die laufende Nummer der Szene, die sich mit
        ''' jeder Reglerbewegung erhoeht. Ohne Schluessel wird gerechnet wie bisher.</summary>
        Public Shared Function BuildScopeImage(source As SKBitmap, width As Integer, height As Integer,
                                               Optional sourceKey As String = Nothing,
                                               Optional scopeMode As String = Nothing) As Bitmap
            If source Is Nothing Then Return Nothing
            Dim mode = If(String.IsNullOrEmpty(scopeMode), CurrentScopeMode(),
                          AppSettingsService.NormalizeScopeMode(scopeMode))
            If Not String.IsNullOrEmpty(sourceKey) Then
                Using cached = ScopeImageCache.TryGetCopy(sourceKey, mode, width, height)
                    If cached IsNot Nothing Then Return ToAvaloniaBitmap(cached)
                End Using
            End If
            Dim scopeImage = RenderScope(source, width, height, mode)
            If scopeImage Is Nothing Then Return Nothing
            If String.IsNullOrEmpty(sourceKey) Then
                Using scopeImage
                    Return ToAvaloniaBitmap(scopeImage)
                End Using
            End If
            ' Wie beim Dateipfad: die Anzeige besitzt ihre eigene Kopie, bevor die Cache-Instanz
            ' an einen parallelen Lauf übergeben wird.
            Try
                Dim result = ToAvaloniaBitmap(scopeImage)
                ScopeImageCache.Put(sourceKey, mode, width, height, scopeImage)
                scopeImage = Nothing
                Return result
            Finally
                scopeImage?.Dispose()
            End Try
        End Function

        ''' <summary>Voll aufgelöster Decode für das ARBEITSBILD: öffentlicher
        ''' Zugang zum universellen Decode-Chokepoint (RAW/ICO-Sonderfälle + EXIF-Orientierung).
        ''' Der Aufrufer übernimmt den Besitz des Bitmaps.</summary>
        Public Shared Function DecodeWorkingImage(path As String,
                                                  Optional lensChoice As LensDataService.Wahl = Nothing,
                                                  Optional recoverHighlights As Boolean = True) As SKBitmap
            Try
                Return DecodeOriented(path, True, lensChoice, recoverHighlights)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Dasselbe mit der Belichtung in der RAW-Stufe;
        ''' <paramref name="appliedEv"/> meldet, wie viel davon wirklich im Bild steckt.</summary>
        Friend Shared Function DecodeWorkingImageWithExposure(path As String, lensChoice As LensDataService.Wahl,
                                                              recoverHighlights As Boolean, exposureEv As Double,
                                                              ByRef appliedEv As Double,
                                                              Optional ByRef rawDeveloped As Boolean = False,
                                                              Optional knee As Double = RawDecodeService.HighlightRecoveryKnee,
                                                              Optional ByRef rawStage As Boolean = False) As SKBitmap
            appliedEv = 0.0
            rawDeveloped = False
            rawStage = False
            Try
                Return DecodeOrientedWithExposure(path, True, lensChoice, recoverHighlights, exposureEv, appliedEv, rawDeveloped, knee, rawStage)
            Catch
                appliedEv = 0.0
                rawDeveloped = False
                rawStage = False
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Maße des Bildes, wie die Ausgabe es zeigt (<see cref="DecodeDevelopedForOutput"/>):
        ''' die orientierten Maße der Datei und, wenn ein Rezept daneben liegt, dessen Geometrie
        ''' darauf (Zuschnitt, Drehung, Leinwand, Größe). Für Seitenverhältnisse in Collage und Druck:
        ''' der Dateikopf allein nannte bei einem zugeschnittenen Bild das Seitenverhältnis des
        ''' Originals. (0,0) wie bei <see cref="GetOrientedImageSize"/>, wenn nichts zu haben ist.</summary>
        Public Shared Function GetDevelopedImageSize(path As String) As (Width As Integer, Height As Integer)
            Dim size = GetOrientedImageSize(path)
            If size.Width <= 0 OrElse size.Height <= 0 OrElse Not RawSidecarService.HasRecipeBeside(path) Then Return size
            Try
                Dim recipe = RawSidecarService.TryRead(path)
                If recipe Is Nothing Then Return size
                Dim developed = ComputeGeometryOutputSize(size.Width, size.Height, recipe)
                If developed.Width <= 0 OrElse developed.Height <= 0 Then Return size
                Return (developed.Width, developed.Height)
            Catch
                Return size
            End Try
        End Function

        ''' <summary>ORIENTIERTE Bildmaße (wie DecodeOriented sie liefert) ohne Voll-Decode - zum
        ''' Abgleich, ob ein retouch.png wirklich das voll aufgelöste Arbeitsbild ist. (0,0) wenn
        ''' nicht bestimmbar; der Aufrufer behandelt das als „Prüfung nicht möglich".</summary>
        ''' <param name="developRaw">Wie bei <see cref="DecodeOriented"/>: False nennt bei einer RAW die
        ''' Masse der eingebetteten Vorschau.</param>
        Public Shared Function GetOrientedImageSize(path As String, Optional developRaw As Boolean = True) As (Width As Integer, Height As Integer)
            Try
                ' RAW mit warmem Entwicklungs-Cache: dessen Maße sind die des echten Decodes.
                ' Kalter Cache -> die Maße, die LibRaw beim Öffnen meldet, gedreht wie der Decode.
                ' Erst wenn die nicht zu haben sind, die eingebettete Vorschau. Die war vorher der
                ' einzige Weg und ist bei vielen Kameras kleiner (ARW: 1616 x 1080): beim schnellen
                ' Blättern stand im Infopanel mal die eine, mal die andere Größe, je nachdem, ob
                ' der Decode des Bildes schon fertig war.
                If developRaw AndAlso RawPreviewService.IsSupportedRaw(path) AndAlso RawDecodeService.CanDevelop(path) Then
                    Dim cached = RawDecodeService.TryGetCachedSize(path)
                    If cached.Width > 0 Then Return cached
                    Dim facts = RawDecodeService.ReadFileMetadata(path)
                    If facts IsNot Nothing AndAlso facts.OrientedWidth > 0 Then
                        Return (facts.OrientedWidth, facts.OrientedHeight)
                    End If
                End If
                ' Formate mit eigenem Leser: die Masse aus IHREM Dateikopf, gedreht wie ihr Decode.
                ' Infopanel und Betrachter fragen das bei jedem Bildwechsel; ein voller Decode nur fuer
                ' Breite und Hoehe kostete bei einem 20-MP-HEIC 875 ms und belegte solange das
                ' Decode-Tor. Dass Kopf und Decode dieselben Masse nennen, haelt eine Pruefung an allen
                ' Vorlagen fest ("Fremdformate: Masse aus dem Dateikopf ...").
                If ForeignImageDecoder.CanDecode(path) Then
                    Dim header = ForeignHeaderSize(path)
                    If header.Width > 0 AndAlso header.Height > 0 Then Return header
                    ' Kein Kopf zu haben (ICO, beschaedigte Datei): dann doch der Decode.
                    Using foreign = ForeignImageDecoder.TryDecode(path)
                        If foreign IsNot Nothing Then Return (foreign.Width, foreign.Height)
                    End Using
                End If
                Dim data As SKData
                If FpxService.IsFpx(path) Then
                    ' Eine FPX ist ein ZIP-Container und kann nicht selbst an SKCodec gehen. Fuer
                    ' Viewer/Infopanel sind die gespeicherten Composite-Masse die richtige schnelle
                    ' Header-Antwort. Ohne diesen Sonderweg fiel der asynchrone Viewer auf seine
                    ' zuvor angezeigten Bildmasse zurueck.
                    Using stream = FpxService.ExtractComposite(path)
                        If stream Is Nothing Then Return (0, 0)
                        data = SKData.Create(stream)
                    End Using
                Else
                    Using stream = OpenSourceStream(path, largestPreview:=Not developRaw)
                        If stream Is Nothing Then Return (0, 0)
                        data = SKData.Create(stream)
                    End Using
                End If
                If data Is Nothing Then Return (0, 0)
                Using data
                    Using codec = SKCodec.Create(data)
                        If codec Is Nothing Then Return (0, 0)
                        Dim info = codec.Info
                        Select Case SourceOrigin(path, codec)
                            Case SKEncodedOrigin.LeftTop, SKEncodedOrigin.RightTop, SKEncodedOrigin.RightBottom, SKEncodedOrigin.LeftBottom
                                ' 90°/270°-Orientierungen tauschen Breite und Höhe.
                                Return (info.Height, info.Width)
                            Case Else
                                Return (info.Width, info.Height)
                        End Select
                    End Using
                End Using
            Catch
                Return (0, 0)
            End Try
        End Function

        ''' <summary>Die Datei dekodiert und auf <paramref name="maxDimension"/> verkleinert.</summary>
        ''' <param name="lensChoice">Wie bei <see cref="DecodeOriented"/>. Wer das Ergebnis neben ein
        ''' Bild aus dem Editor legt, MUSS hier dessen Beschnitte mitgeben (Sensorrand, Format der
        ''' Kamera): ohne Wahl kommt eine RAW in der ganzen Sensorflaeche heraus und hat andere Masse
        ''' als das Arbeitsbild.</param>
        Public Shared Function LoadPreviewSource(imagePath As String, maxDimension As Integer,
                                                 Optional lensChoice As LensDataService.Wahl = Nothing) As SKBitmap
            Try
                Using original = DecodeOriented(imagePath, True, lensChoice)
                    If original Is Nothing Then Return Nothing
                    Dim working = CreatePreviewWorkingBitmap(original, maxDimension)
                    If working Is Nothing Then Return Nothing
                    If Object.ReferenceEquals(working, original) Then Return CloneBitmap(original)
                    Return working
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        Public Shared Function CreatePreviewWorkingBitmap(source As SKBitmap, maxDimension As Integer) As SKBitmap
            If source Is Nothing Then Return Nothing

            Dim limit = If(maxDimension > 0, Math.Max(256, maxDimension), Integer.MaxValue)
            Dim longest = Math.Max(source.Width, source.Height)
            If longest <= limit Then Return source

            Dim scale = limit / CDbl(longest)
            Dim width = Math.Max(1, CInt(Math.Round(source.Width * scale)))
            Dim height = Math.Max(1, CInt(Math.Round(source.Height * scale)))

            ' BEWUSST Skias Mitchell und NICHT ImageResampler, obwohl der flaechentreu mittelt und
            ' "Einpassen" damit naeher am verkleinerten Ergebnis laege. Versucht und zurueckgenommen:
            ' bei starkem Zoom blendet ein Reglerzug das Zoom-Detail aus und zeigt diese Quelle
            ' vergroessert. Flaechentreu verkleinert war das Farbrauschen darin weggemittelt, und
            ' nach dem Zug kam es mit dem Detail in voller Staerke zurueck - ein Springen bei jedem
            ' Zug. Mitchell laesst das Rauschen stehen, Vorschau und Detail sehen gleich aus.
            Dim result = New SKBitmap(width, height, source.ColorType, source.AlphaType)
            If ScalePreviewInBands(result, source) Then Return result
            Using canvas = New SKCanvas(result)
                canvas.Clear(SKColors.Transparent)
                Using paint = New SKPaint With {.IsAntialias = True}
                    DrawBitmapSampled(canvas, source, New SKRect(0, 0, source.Width, source.Height), New SKRect(0, 0, width, height), SamplingHigh, paint)
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Dasselbe Bild als vormultipliziert, OHNE Umzeichnen: fuer ein deckendes 8-Bit-Bild
        ''' (Bgra8888, Rgba8888), in dem JEDER Punkt Alpha 255 traegt, ist vormultipliziert Byte fuer
        ''' Byte dasselbe, und wie beim Umzeichnen in WorkingImageService.Prepare traegt das Ergebnis
        ''' keinen Farbraum. Die neue Bitmap teilt den Speicher der alten und uebernimmt sie; sie wird
        ''' mit ihr freigegeben, der Aufrufer gibt <paramref name="bitmap"/> danach NICHT mehr frei.
        ''' Nothing, wenn das nicht gilt (anderer Typ, ein Punkt mit anderem Alpha, Pruefschalter);
        ''' dann bleibt <paramref name="bitmap"/> beim Aufrufer, und er zeichnet wie bisher um.
        ''' Belegt an den RAWs des Messprogramms und kuenstlichen Bildern (Pruefung "Arbeitsbild
        ''' vorbereiten: Alphatyp ohne Umzeichnen bytegleich").</summary>
        Friend Shared Function RelabelOpaqueAsPremul(bitmap As SKBitmap) As SKBitmap
            If SerialGeometryForChecks OrElse bitmap Is Nothing OrElse bitmap.AlphaType <> SKAlphaType.Opaque Then Return Nothing
            If bitmap.ColorType <> SKColorType.Bgra8888 AndAlso bitmap.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            ' Das Umzeichnen legt das Ziel ohne Farbraum an und rechnet aus sRGB nichts um; ein
            ' anderer Farbraum bleibt beim Umzeichnen.
            If bitmap.ColorSpace IsNot Nothing AndAlso Not bitmap.ColorSpace.IsSrgb Then Return Nothing
            Dim pixels = bitmap.GetPixels()
            If pixels = IntPtr.Zero OrElse Not EveryAlphaOpaque(pixels, bitmap.Width, bitmap.Height, bitmap.RowBytes) Then Return Nothing
            Dim relabeled = New SKBitmap()
            ' Skia ruft die Freigabe auch dann, wenn InstallPixels scheitert; dann gehoert die alte
            ' Bitmap weiter dem Aufrufer und darf hier nicht freigegeben werden.
            Dim installed = False
            Dim owner = bitmap
            Dim info = New SKImageInfo(bitmap.Width, bitmap.Height, bitmap.ColorType, SKAlphaType.Premul)
            If Not relabeled.InstallPixels(info, pixels, bitmap.RowBytes,
                                           Sub(address As IntPtr, context As Object)
                                               If installed Then owner.Dispose()
                                           End Sub) Then
                relabeled.Dispose()
                Return Nothing
            End If
            installed = True
            Return relabeled
        End Function

        ''' <summary>Traegt jeder Punkt eines 8-Bit-Bildes mit vier Bytes je Punkt (Alpha im vierten)
        ''' Alpha 255? Zeilenweise auf allen Kernen.</summary>
        Private Shared Function EveryAlphaOpaque(pixels As IntPtr, width As Integer, height As Integer, rowBytes As Integer) As Boolean
            If width <= 0 OrElse height <= 0 Then Return False
            Dim bandCount = (height + PreviewScaleBandRows - 1) \ PreviewScaleBandRows
            Dim transparent = 0
            Parallel.For(0, bandCount,
                Sub(band As Integer, state As ParallelLoopState)
                    Dim row(width - 1) As Integer
                    Dim last = Math.Min(height, (band + 1) * PreviewScaleBandRows) - 1
                    For y = band * PreviewScaleBandRows To last
                        If Volatile.Read(transparent) <> 0 Then Return
                        Marshal.Copy(New IntPtr(pixels.ToInt64() + CLng(y) * rowBytes), row, 0, width)
                        ' Alpha ist das oberste Byte des Punkts (vier Bytes, kleines Ende vorn).
                        For x = 0 To width - 1
                            If (row(x) And &HFF000000) <> &HFF000000 Then
                                Interlocked.Exchange(transparent, 1)
                                state.Stop()
                                Return
                            End If
                        Next
                    Next
                End Sub)
            Return transparent = 0
        End Function

        ''' <summary>Zeilen je Band in <see cref="ScalePreviewInBands"/>.</summary>
        Private Const PreviewScaleBandRows As Integer = 64

        ''' <summary>Dasselbe Verkleinern wie in <see cref="CreatePreviewWorkingBitmap"/> (Mitchell,
        ''' ganzes Bild in das ganze Ziel, Kantenglaettung an), aber in waagerechten Baendern auf
        ''' allen Kernen. Skia rechnet das am Stueck auf einem Faden; beim Oeffnen einer RAW kostete
        ''' das an jedem Bild rund 320 ms, egal wie gross (Plan RAW_OEFFNEN, Zerlegung 2026-12-05).
        '''
        ''' Byte fuer Byte dasselbe: das Zielrechteck liegt auf ganzen Punkten, es gibt also keine
        ''' Punkte mit Teildeckung (anders als bei der schraegen Kante in
        ''' DrawSampledAntialiasedInBands), und jedes Band zeichnet mit derselben Matrix ueber
        ''' denselben Bildpunkten, beschnitten auf ganze Zeilen; die Abtastung eines Punktes haengt
        ''' nur an seiner Lage. Belegt an Farb- und Alphatypen, ungeraden Massen und den RAWs des
        ''' Messprogramms (Pruefung "Vorschau verkleinern in Baendern bytegleich zum Lauf am Stueck").
        '''
        ''' False, wenn der Weg nicht greift (kleines Ziel, Pruefschalter, keine Flaeche ueber dem
        ''' Ziel); dann zeichnet der Aufrufer am Stueck.</summary>
        Private Shared Function ScalePreviewInBands(result As SKBitmap, source As SKBitmap) As Boolean
            If SerialGeometryForChecks OrElse result Is Nothing OrElse source Is Nothing Then Return False
            Dim info = result.Info
            If CLng(info.Width) * info.Height < BandedGeometryMinPixels Then Return False
            Dim pixels = result.GetPixels()
            If pixels = IntPtr.Zero Then Return False
            Dim rowBytes = result.RowBytes
            Dim sourceRect = New SKRect(0, 0, source.Width, source.Height)
            Dim targetRect = New SKRect(0, 0, info.Width, info.Height)
            Dim bandCount = (info.Height + PreviewScaleBandRows - 1) \ PreviewScaleBandRows
            Dim failed = 0
            Using image = ShareBitmapPixels(source)
                Parallel.For(0, bandCount,
                    Sub(band)
                        Using surface = SKSurface.Create(info, pixels, rowBytes)
                            If surface Is Nothing Then
                                Interlocked.Exchange(failed, 1)
                                Return
                            End If
                            Dim top = band * PreviewScaleBandRows
                            Dim canvas = surface.Canvas
                            canvas.ClipRect(New SKRect(0, top, info.Width, Math.Min(info.Height, top + PreviewScaleBandRows)))
                            canvas.Clear(SKColors.Transparent)
                            Using paint = New SKPaint With {.IsAntialias = True}
                                canvas.DrawImage(image, sourceRect, targetRect, SamplingHigh, paint)
                            End Using
                        End Using
                    End Sub)
            End Using
            ' Eine Flaeche kam nicht zustande: der Aufrufer zeichnet am Stueck darueber, und das
            ' leert vorher selbst.
            If failed <> 0 Then Return False
            result.NotifyPixelsChanged()
            Return True
        End Function

        ''' <summary>Die Masse eines Formats mit eigenem Leser aus seinem Dateikopf, oder (0,0).
        ''' Jeder Leser nennt sie so, wie sein Decode sie liefert (JPEG XL und HEIF gedreht).</summary>
        Friend Shared Function ForeignHeaderSize(path As String) As (Width As Integer, Height As Integer)
            If JxlDecodeService.IsSupportedJxl(path) Then Return JxlDecodeService.TryGetSize(path)
            If HeifDecodeService.IsSupportedHeif(path) Then Return HeifDecodeService.TryGetSize(path)
            If TiffPreviewService.IsSupportedTiff(path) Then Return TiffPreviewService.TryGetSize(path)
            If PsdPreviewService.IsSupportedPsd(path) Then Return PsdPreviewService.TryGetSize(path)
            If Jpeg2000DecodeService.IsSupportedJpeg2000(path) Then Return Jpeg2000DecodeService.TryGetSize(path)
            If LayeredArchivePreviewService.IsSupportedLayeredArchive(path) Then Return LayeredArchivePreviewService.TryGetSize(path)
            Return (0, 0)
        End Function

        ''' <summary>Bildabmessungen aus den Kopfdaten, ohne vollstaendiges Dekodieren. (0,0), wenn
        ''' das Format unbekannt ist - Aufrufer MUESSEN das abfangen, statt mit 0 weiterzurechnen.</summary>
        Public Shared Function GetImageSize(imagePath As String) As (Width As Integer, Height As Integer)
            ' HEIC/HEIF/AVIF kennt SKCodec nicht - dort antwortet libheif aus dem Container.
            If HeifDecodeService.IsSupportedHeif(imagePath) AndAlso HeifDecodeService.CanRead(imagePath) Then
                Dim heifSize = HeifDecodeService.TryGetSize(imagePath)
                If heifSize.Width > 0 AndAlso heifSize.Height > 0 Then Return heifSize
            End If
            If JxlDecodeService.IsSupportedJxl(imagePath) AndAlso JxlDecodeService.IsAvailable Then
                Dim jxlSize = JxlDecodeService.TryGetSize(imagePath)
                If jxlSize.Width > 0 AndAlso jxlSize.Height > 0 Then Return jxlSize
            End If
            If TiffPreviewService.IsSupportedTiff(imagePath) Then
                Dim tiffSize = TiffPreviewService.TryGetSize(imagePath)
                If tiffSize.Width > 0 AndAlso tiffSize.Height > 0 Then Return tiffSize
            End If
            ' JPEG 2000 aus seinem Kopf; lineares Licht (EXR, Radiance, TIFF mit Gleitkomma) aus dem
            ' Kopf seines Lesers, so wie die RAW-Stufe es ausgibt.
            If Jpeg2000DecodeService.IsSupportedJpeg2000(imagePath) Then
                Dim jp2Size = Jpeg2000DecodeService.TryGetSize(imagePath)
                If jp2Size.Width > 0 AndAlso jp2Size.Height > 0 Then Return jp2Size
            End If
            ' .kra und .ora: ein ZIP, das SKCodec nicht kennt; die Masse des Gesamtbilds darin.
            If LayeredArchivePreviewService.IsSupportedLayeredArchive(imagePath) Then Return LayeredArchivePreviewService.TryGetSize(imagePath)
            If RawDecodeService.IsLinearLightSource(imagePath) Then
                Dim linearSize = RawDecodeService.LinearLightSize(imagePath)
                If linearSize.Width > 0 AndAlso linearSize.Height > 0 Then Return linearSize
            End If
            Try
                Using codec = SKCodec.Create(imagePath)
                    If codec IsNot Nothing Then
                        Return (codec.Info.Width, codec.Info.Height)
                    End If
                End Using
            Catch
            End Try
            Return (0, 0)
        End Function


        ''' <summary>Grundbreite von Fuß und Schulter der Tonwertkurve, in Anteilen des Tonwertumfangs.</summary>
        Private Const ToneShoulderBase As Single = 0.12F
        Private Const ToneShoulderMax As Single = 0.4F


        Private Shared Function ToneTransfer(x As Single, exposureGain As Single, brightness As Single) As Single
            ' Belichtung in LINEARLICHT: frueher x*exposureGain im Gamma-Raum - das
            ' staucht die Lichter brutal (gemessen: +50 zog 64->218). Belichtung ist physikalisch ein
            ' linearer Faktor: sRGB dekodieren, multiplizieren, wieder kodieren. Ergebnis darf >1 sein
            ' (Ueberstrahlung), die weiche Schulter (SoftShoulder/rolloff) faengt es danach ab.
            ' Die Helligkeit bleibt bewusst im Gamma-Raum - dort ist ihre Schulter definiert.
            Dim y As Single
            If exposureGain = 1.0F Then
                y = x
            Else
                y = LinearToSrgb(SrgbToLinear(x) * exposureGain)
            End If
            ' Der Weg ueber 0,5 stammt vom Kontrast, der hier frueher wirkte (heute rechnet er in den
            ' Tonzonen). Er bleibt, weil er im Gleitkomma nicht ganz neutral ist: unter 0,25 rundet
            ' die Subtraktion, und ohne ihn verschoebe sich das Ergebnis um Bruchteile einer Stufe.
            y = (y - 0.5F) + 0.5F
            Return y + brightness
        End Function

        ''' <summary>sRGB-Gamma -> Linearlicht (Standard-sRGB-EOTF). Nur fuer die Belichtung; der Rest
        ''' der Kette rechnet weiter im Gamma-Raum.</summary>
        Private Shared Function SrgbToLinear(c As Single) As Single
            If c <= 0.0F Then Return 0.0F
            If c <= 0.04045F Then Return c / 12.92F
            Return CSng(Math.Pow((c + 0.055) / 1.055, 2.4))
        End Function

        ''' <summary>Linearlicht -> sRGB-Gamma. Werte >1 bleiben >1 (Ueberstrahlung), damit die
        ''' Schulter-Logik sie wie bisher abrollen kann.</summary>
        Private Shared Function LinearToSrgb(c As Single) As Single
            If c <= 0.0F Then Return 0.0F
            If c <= 0.0031308F Then Return c * 12.92F
            Return CSng(1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055)
        End Function

        ''' Identisch im mittleren Bereich, exponentiell auslaufend zu Schwarz und Weiß - erreicht die
        ''' Enden nie ganz, sodass in den Lichtern und Tiefen Zeichnung bleibt statt einer Fläche.
        Private Shared Function SoftShoulder(y As Single, toe As Single, shoulder As Single) As Single
            Dim knee = 1.0F - shoulder
            If y > knee Then Return CSng(1.0 - shoulder * Math.Exp(-(y - knee) / shoulder))
            If y < toe Then Return CSng(toe * Math.Exp((y - toe) / toe))
            Return y
        End Function

        Private Shared Function ProcessBitmap(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            Dim processed = ProcessBitmapBase(source, adj)
            ' Mit tiefem Bild (Ausgabe in 16 Bit) zeichnet ApplyAnnotationsCore die Objekte auch
            ' darauf; das Ergebnis traegt dann seinen Begleiter schon.
            Return ReplaceBitmap(processed, ApplyAnnotations(processed, WithAnnotationSourceSpace(adj, source)))
        End Function

        ''' <summary>Stapel- und Export-Aufrufer bauen ihre Anpassungen frisch zusammen und kennen die
        ''' Maße der Quelle nicht - SourceWidthPixels bleibt dort 0. Ohne Bezugsgröße rechnet
        ''' TransformAnnotationForGeometry die Objekte gar nicht um: ein Wasserzeichen behielt seine
        ''' Pixelmaße, obwohl das Bild verkleinert wurde, und wirkte auf dem kleinen Bild riesig.
        ''' Bezug ist hier das dekodierte Bild selbst - genau der Raum, in dem die Pipeline gleich
        ''' arbeitet; eine aus der Datei geschätzte Größe läge bei RAW/PSD/.fpx daneben.</summary>
        Private Shared Function WithAnnotationSourceSpace(adj As ImageAdjustments, source As SKBitmap) As ImageAdjustments
            If adj Is Nothing OrElse source Is Nothing Then Return adj
            If adj.SourceWidthPixels > 0 AndAlso adj.SourceHeightPixels > 0 Then Return adj
            If adj.Annotations Is Nothing OrElse adj.Annotations.Count = 0 Then Return adj

            Dim ergaenzt = adj.Clone()
            ergaenzt.SourceWidthPixels = source.Width
            ergaenzt.SourceHeightPixels = source.Height
            Return ergaenzt
        End Function

        ' Alle Pipeline-Schritte AUSSER dem Einzeichnen der Objekte (Annotations). Wird von
        ' ProcessBitmap sowie vom Basis-Cache in ApplyAdjustments(source As SKBitmap, ...) genutzt.
        ' ARBEITSBILD (Stufe E): Retusche ist KEIN Pipeline-Schritt mehr - sie steckt bereits im
        ' Eingangsbild (Arbeitsbild); die Pipeline beginnt direkt mit der Geometrie.
        ''' <summary>Die ganze Basisstufe: alles vor den Maskenebenen, danach die Maskenebenen.
        ''' Beide Haelften gibt es einzeln, weil der Zwischenspeicher sie getrennt haelt - hier
        ''' bleiben sie zusammen, damit jeder vorhandene Aufrufer bekommt, was er immer bekam.</summary>
        Private Shared Function ProcessBitmapBase(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            Return ProcessBitmapBaseCore(source, adj, useColorNoiseCache:=False)
        End Function

        ''' <summary><see cref="ProcessBitmapBase"/>, wahlweise mit dem Zwischenspeicher nach dem
        ''' Farbrauschen (siehe RenderPreviewSkBitmapKeepingColorNoise).</summary>
        Private Shared Function ProcessBitmapBaseCore(source As SKBitmap, adj As ImageAdjustments,
                                                      useColorNoiseCache As Boolean) As SKBitmap
            Dim preMask = ProcessBitmapBaseBeforeMaskedLayers(source, adj, useColorNoiseCache:=useColorNoiseCache)
            ' Der Zwischenstand gehoert uns, die Ebenen duerfen also direkt hineinschreiben - und
            ' genau deshalb wird er hier NICHT noch einmal entsorgt. Liefert die Ebenenkette ein
            ' neues Bild, hat sie den Zwischenstand beim ersten Ersetzen selbst entsorgt
            ' (ReplaceBitmapOwned mit owned = True); liefert sie Nothing, steht das Ergebnis darin
            ' und er wird zurueckgegeben. Ein Dispose an dieser Stelle traf also immer entweder ein
            ' bereits entsorgtes oder das gerade zurueckgegebene Bild.
            Dim withLayers = ProcessBitmapMaskedLayers(preMask, adj, source.Width, source.Height, ownsInput:=True,
                                                       geometrySource:=source)
            Return If(withLayers, preMask)
        End Function

        ''' <summary>Geometrie, globale Pixelkette und Auswahl-Skopus - alles, was NICHT an den
        ''' Masken haengt. Das Ergebnis gehoert dem Aufrufer.</summary>
        Private Shared Function ProcessBitmapBaseBeforeMaskedLayers(source As SKBitmap, adj As ImageAdjustments,
                                                                     Optional cachedTone As SKBitmap = Nothing,
                                                                     Optional ByRef builtTone As SKBitmap = Nothing,
                                                                     Optional useColorNoiseCache As Boolean = False,
                                                                     Optional keepBuiltTone As Boolean = False) As SKBitmap
            ' Auf dem Kartenweg kann ein Ergebnis nur auf der Karte liegen (ImageProcessorGpuChain.vb).
            ' Ist es dort verloren, gibt es kein Prozessorbild, auf dem sich weiterrechnen liesse: dann
            ' rechnet dieser Durchlauf noch einmal ganz auf dem Prozessor. Ein ausstehender Tonstand
            ' (cachedTone aus TakeGpuToneState) gilt dabei nicht mehr.
            Try
                Return ProcessBitmapBaseBeforeMaskedLayersCore(source, adj, cachedTone, builtTone, useColorNoiseCache, keepBuiltTone)
            Catch ex As SharpenNoiseBeforeChainMissingException
                ' Fassung 1 der Rauschschwelle: die Maske vor der Kette fehlt, ueber den Tonspeicher
                ' oder weil die Textur der Karte nicht mehr lesbar ist
                ' (ImageProcessorSharpenThresholdBeforeChain.vb). Wie ein Fehltreffer noch einmal
                ' ohne Tonspeicher und mit frischer Messung, nie mit einer Messung am Eingang der
                ' Stufe. Lag die Maske schon vor (kein Tonspeicher), rechnet der zweite Lauf auf dem
                ' Prozessor.
                Threading.Interlocked.Increment(SharpenNoiseBeforeChainReruns)
                Dim fromTone = cachedTone IsNot Nothing
                cachedTone?.Dispose()
                ClearGpuPending()
                ClearSharpenNoiseBeforeChain()
                If Not fromTone Then ClearNoiseBeforeChainCache()
                builtTone = Nothing
                Dim wasForcedOff = _gpuForcedOffOnThisThread
                If Not fromTone Then _gpuForcedOffOnThisThread = True
                Try
                    Return ProcessBitmapBaseBeforeMaskedLayersCore(source, adj, Nothing, builtTone, useColorNoiseCache, keepBuiltTone)
                Finally
                    _gpuForcedOffOnThisThread = wasForcedOff
                End Try
            Catch ex As GpuStateLostException
                Threading.Interlocked.Increment(GpuPendingLostReruns)
                NoteGpuFallback("Kette auf der Grafikkarte: " & ex.Message & ", dieser Durchlauf rechnet auf dem Prozessor")
                If cachedTone IsNot Nothing Then cachedTone.Dispose()
                builtTone = Nothing
                Dim wasForcedOff = _gpuForcedOffOnThisThread
                _gpuForcedOffOnThisThread = True
                Try
                    Return ProcessBitmapBaseBeforeMaskedLayersCore(source, adj, Nothing, builtTone, useColorNoiseCache, keepBuiltTone)
                Finally
                    _gpuForcedOffOnThisThread = wasForcedOff
                End Try
            Finally
                ClearGpuPending()
                ReleaseColorNoiseHandover()
                ClearSharpenNoiseBeforeChain()
                _pointChainMayDefer = False
                _keepColorNoiseHandover = False
            End Try
        End Function

        Private Shared Function ProcessBitmapBaseBeforeMaskedLayersCore(source As SKBitmap, adj As ImageAdjustments,
                                                                        cachedTone As SKBitmap,
                                                                        ByRef builtTone As SKBitmap,
                                                                        useColorNoiseCache As Boolean,
                                                                        keepBuiltTone As Boolean) As SKBitmap
            ' Copy-on-write: die Kette startet auf der FREMDEN Quelle und kopiert erst, wenn eine Stufe
            ' wirklich ein neues Bild liefert. Siehe ReplaceBitmapOwned.
            '
            ' Ein gemerkter Tonstand kommt als ABSCHRIFT herein, die der Kette gehoert: sie gilt
            ' deshalb gleich als eigen. Sonst kopierte TakeOwnership am Ende ein zweites Mal, obwohl
            ' schon die Abschrift eine Kopie war - eine Vollkopie je Schritt an einem Detailregler.
            ' Die Kette entsorgt sie selbst, sobald eine Stufe ein neues Bild liefert; der Aufrufer
            ' fasst sie danach nicht mehr an.
            Dim processed As SKBitmap = If(cachedTone, source)
            Dim owned = cachedTone IsNot Nothing

            ' DER STAND NACH GEOMETRIE UND FARBRAUSCHEN, aus dem eigenen Zwischenspeicher
            ' (TakeColorNoiseState). Der Tonspeicher haelt den Stand NACH der Punktkette; ohne diesen
            ' rechnete jeder Zug an Belichtung, Kurve oder Farbmischer das Farbrauschen neu, obwohl
            ' seine Eingabe gleich blieb. Auch hier eine Abschrift, die der Kette gehoert.
            Dim noiseKey As String = Nothing
            Dim noiseStamp As Long = 0
            ' Vor der Geometrie gelesen, wie beim Farbrauschen: aendert sich die Quelle waehrend des
            ' Laufs, traegt das Ergebnis den alten Stempel und wird nie wiederverwendet.
            Dim stampAtStart = Interlocked.Read(_baseSourceStamp)
            ' Ueber den Tonspeicher gibt es kein Bild vor der Kette: Schwelle und Maske der Fassung 1
            ' der Rauschschwelle muessen dann gemerkt sein, sonst wirft es hier und der Lauf beginnt
            ' ohne Tonspeicher neu (ImageProcessorSharpenThresholdBeforeChain.vb).
            If cachedTone IsNot Nothing AndAlso adj IsNot Nothing AndAlso Not adj.GlobalAdjustmentsHidden Then
                PrepareSharpenNoiseFromCache(source, cachedTone, adj, stampAtStart, useColorNoiseCache)
            End If
            Dim noiseFromCache = False
            If cachedTone Is Nothing AndAlso useColorNoiseCache AndAlso ColorNoiseCacheApplies(adj) Then
                noiseKey = ComputeColorNoiseCacheKey(adj)
                noiseStamp = Interlocked.Read(_baseSourceStamp)
                Dim key = noiseKey, stamp = noiseStamp
                Dim hit = PerformanceTraceService.Measure("Pixel: Farbrauschen (Zwischenspeicher)",
                                                          Function() TakeColorNoiseState(source, stamp, key))
                If hit IsNot Nothing Then
                    processed = hit
                    owned = True
                    noiseFromCache = True
                End If
            End If

            ' EIN MESSPUNKT UM DIE GANZE GEOMETRIE. Diese acht Stufen haengen ausschliesslich an den
            ' Geometriewerten - kein Ton-, Farb- oder Effektregler, keine Retusche und keine Maske
            ' aendert daran etwas. Damit sind sie der erste Kandidat fuer eine Abkuerzung, und die
            ' Zahl hier sagt, ob sie sich lohnt. Steht keine Geometrie an, liefert jede Stufe ihre
            ' Quelle unveraendert zurueck (Copy-on-write) und der Messwert liegt bei null - genau
            ' das muss man wissen, bevor man einen Zwischenspeicher dafuer baut.
            ' Auf dem Kartenweg kann die Geometrie in der Sitzung des Farbrauschens rechnen
            ' (ImageProcessorGpuGeometry.vb); bis dahin steht sie aus.
            Dim geometryDeferred = False
            If cachedTone Is Nothing AndAlso Not noiseFromCache Then
                ' Farbsaum, Geometrie und Hintergrund, mit den gemerkten Staenden davor
                ' (ImageProcessorPreNoiseStates.vb): ein Zug am Farbrauschen oder an der Geometrie
                ' rechnet so nur, was sich wirklich aendert.
                processed = ApplyStagesBeforeColorNoise(processed, source, adj, owned, useColorNoiseCache, stampAtStart,
                                                        geometryDeferred)
                ' Nur das Farbrauschen unten nimmt die Geometrie mit; laeuft es nicht, rechnet sie hier.
                If geometryDeferred AndAlso (adj Is Nothing OrElse adj.GlobalAdjustmentsHidden OrElse SelectionScopeIsEnabled(adj)) Then
                    processed = ApplyGeometryWithBackgroundOwned(processed, adj, owned)
                    geometryDeferred = False
                End If
            End If

            ' Eine Auswahl wird im bereits gerenderten Display-Raum angelegt. Deshalb muss auch der
            ' unveraenderte Vergleichsstand fuer selektive Farb-/Detailanpassungen NACH der Geometrie
            ' aufgenommen werden. `source` ist hier noch SourceSpace und passt nach Rotation/Flip weder
            ' in den Abmessungen noch in der Pixelanordnung zur sichtbaren Auswahl.
            If adj IsNot Nothing AndAlso Not adj.GlobalAdjustmentsHidden Then
                Dim selectionBaseline As SKBitmap = Nothing
                If SelectionScopeIsEnabled(adj) Then
                    selectionBaseline = CloneBitmap(processed)
                    ' Mit tiefem Bild (Ausgabe in 16 Bit) auch dessen Stand vor den Anpassungen.
                    CopyDeepTo(processed, selectionBaseline)
                End If

                If cachedTone Is Nothing Then
                    ' Die Tonstufe in ihren zwei Haelften (ApplyToneAdjustmentStagesCore), damit der
                    ' Stand dazwischen gemerkt werden kann. Mit aktivem Auswahl-Skopus gibt es keinen
                    ' Treffer (ColorNoiseCacheApplies): der Vergleichsstand oben braucht die Geometrie.
                    If Not noiseFromCache Then
                        ' Das Ergebnis des Farbrauschens darf fuer die Punktkette auf der Karte liegen
                        ' bleiben (TakeColorNoiseHandover); nur mit 8-Bit-Bild, das tiefe rechnet der Prozessor.
                        _keepColorNoiseHandover = DeepOf(processed) Is Nothing
                        Try
                            processed = ApplyColorNoiseStageCore(processed, adj, owned, geometryDeferred)
                            geometryDeferred = False
                        Finally
                            _keepColorNoiseHandover = False
                        End Try
                        If noiseKey IsNot Nothing Then RememberColorNoiseState(source, noiseStamp, noiseKey, processed)
                    End If
                    ' Der Inhalt, auf dem die Punktkette jetzt rechnet, ist durch Quelle, Zeitstempel und
                    ' Rezept bis zum Farbrauschen bestimmt: mit diesem Namen darf ihre Textur auf der Karte
                    ' liegen bleiben (_pointChainSourceKey, Weg 4).
                    ' Auch ohne Farbrauschminderung: der Schluessel des Farbrauschens beschreibt das Rezept bis
                    ' vor die Kette ohnehin. Nur wo der Aufrufer eine gleichbleibende Quelle zusagt
                    ' (useColorNoiseCache), denn nur dort meldet MarkBaseSourceChanged eine Aenderung
                    ' ihrer Bildpunkte. Gemessen: eine RAW mit Farbrauschen 0 lud bei jedem Schritt hoch.
                    Dim chainKey = noiseKey
                    Dim chainStamp = noiseStamp
                    If chainKey Is Nothing AndAlso cachedTone Is Nothing AndAlso useColorNoiseCache Then
                        chainKey = ComputeColorNoiseCacheKey(adj)
                        chainStamp = stampAtStart
                    End If
                    _pointChainSourceKey = If(chainKey Is Nothing, Nothing,
                        $"{SourceIdentity(source)}|{processed.Width}x{processed.Height}|{chainStamp}|{chainKey}")
                    ' Fassung 1 der Rauschschwelle: Schwelle und Maske auf genau diesem Bild, unter
                    ' demselben Namen gemerkt (ImageProcessorSharpenThresholdBeforeChain.vb). Mit
                    ' dem Stempel des Laufbeginns: so findet ein Lauf ueber den Tonspeicher sie wieder.
                    If SharpenNoiseBeforeChainApplies(adj) Then
                        CaptureSharpenNoiseBeforeChain(processed, adj,
                            If(useColorNoiseCache, NoiseBeforeChainKey(source, processed.Width, processed.Height, stampAtStart, adj), Nothing))
                    End If
                    ' DAS ERGEBNIS DARF AUF DER KARTE BLEIBEN (ImageProcessorGpuChain.vb), wenn danach
                    ' nur die Detailstufen kommen: nicht mit Auswahl-Skopus (sein Vergleich braucht
                    ' Bildpunkte), nicht mit tiefem Bild, nicht mit Lichtquellen hinter der Kette.
                    _pointChainMayDefer = selectionBaseline Is Nothing AndAlso DeepOf(processed) Is Nothing AndAlso
                                          Not HasActiveLightSources(adj)
                    Try
                        processed = ApplyPointChainStageCore(processed, adj, owned)
                    Finally
                        _pointChainSourceKey = Nothing
                        _pointChainMayDefer = False
                        ' Hat die Punktkette die Textur des Farbrauschens nicht genommen, geht sie hier frei.
                        ReleaseColorNoiseHandover()
                    End Try
                    ' Die Abschrift nur fuer den, der sie haben will (keepBuiltTone): ohne den
                    ' Schalter landete sie in der verworfenen Vorgabe des optionalen ByRef-Parameters,
                    ' eine Vollkopie je Aufruf, die erst der Finalizer freigab. Liegt das Ergebnis noch
                    ' auf der Karte, gibt es keine: dort ist die gemerkte Textur der Detailstufen der
                    ' Tonspeicher (TakeGpuToneState).
                    If selectionBaseline Is Nothing AndAlso keepBuiltTone AndAlso Not IsGpuPending(processed) Then builtTone = CloneBitmap(processed)
                End If
                ' Der Name des Bilds vor den Detailstufen: Quelle, Stempel und Rezept bis einschliesslich
                ' der Tonstufe (wie der Tonspeicher). Nur wo der Aufrufer eine gleichbleibende Quelle
                ' zusagt; dann bleibt seine Textur auf der Karte liegen (GpuDetailSession).
                _detailSourceKey = If(useColorNoiseCache,
                    $"{SourceIdentity(source)}|{processed.Width}x{processed.Height}|{stampAtStart}|{ComputeToneCacheKey(adj)}", Nothing)
                _transparencyKey = If(useColorNoiseCache AndAlso adj.UsesTransparentEdgeModel1(),
                    $"{SourceIdentity(source)}|{processed.Width}x{processed.Height}|{stampAtStart}|{ComputeColorNoiseCacheKey(adj)}", Nothing)
                ' Wer den Tonspeicher fuehrt, bekommt ihn auf dem Kartenweg als Textur (TakeGpuToneState).
                _toneTextureWanted = keepBuiltTone AndAlso selectionBaseline Is Nothing AndAlso useColorNoiseCache
                ' Folgen Korrekturebenen (GetOrComputeBaseLocked setzt den Namen), bleibt das Ergebnis
                ' fuer deren Sitzung auf der Karte; mit Auswahl-Skopus ist es noch nicht der Stand vor
                ' den Masken.
                _layerSourceKeyAfterDetail = If(selectionBaseline Is Nothing AndAlso useColorNoiseCache, _layerSourceKey, Nothing)
                Try
                    processed = ApplyDetailAdjustmentStagesCore(processed, adj, owned, DisplayOutputScale(source, adj),
                                                                If(_objectSourceScale, StructureScaleFor(source.Width, source.Height, adj)))
                    ' Die Detailstufen enden mit dem Zuruecklesen; ein ausstehendes Bild bleibt hier nie.
                    processed = MaterializeGpuPending(processed, owned)
                Finally
                    _detailSourceKey = Nothing
                    _transparencyKey = Nothing
                    _toneTextureWanted = False
                    _layerSourceKeyAfterDetail = Nothing
                End Try

                ' Auswahl-Skopus: Anpassungen nur INNERHALB der aktiven Auswahl wirken lassen. Maske,
                ' Vergleichsstand und angepasstes Bild liegen hier gemeinsam im gerenderten Display-Raum.
                If selectionBaseline IsNot Nothing Then
                    Dim scopeMask = BuildSelectionScopeMask(adj, processed.Width, processed.Height)
                    If scopeMask IsNot Nothing Then
                        Using scopeMask
                            Dim composite = CompositeSelectionScoped(selectionBaseline, processed, scopeMask)
                            AttachSelectionScopedDeep(composite, selectionBaseline, processed, scopeMask)
                            processed = ReplaceBitmapOwned(processed, composite, owned)
                        End Using
                    Else
                        ' Eine aktive, aber unlesbare/leer gewordene Maske darf niemals still auf eine
                        ' globale Anpassung zurueckfallen. Im Fehlerfall bleibt das Bild unveraendert.
                        Dim unchanged = CloneBitmap(selectionBaseline)
                        CopyDeepTo(selectionBaseline, unchanged)
                        processed = ReplaceBitmapOwned(processed, unchanged, owned)
                    End If
                    DropDeep(selectionBaseline)
                    selectionBaseline.Dispose()
                End If
            End If

            Return TakeOwnership(processed, owned)
        End Function

        ''' <summary>Die Maskenebenen auf einen fertigen Zwischenstand. Getrennt, weil sie die
        ''' LETZTE Stufe sind und als einzige an den Masken haengen: ein Pinselstrich in einer Maske
        ''' laesst damit alles davor stehen. Der Zwischenstand gehoert dem Aufrufer und bleibt
        ''' unveraendert - die Kette kopiert bei der ersten wirksamen Stufe (Copy-on-write).</summary>
        ''' <param name="ownsInput">Gehoert der Zwischenstand dem Aufrufer? NUR dann darf die Kette
        ''' direkt hineinschreiben - und genau das setzt der Ausschnittweg der Ebenen voraus, der
        ''' die Anpassung auf das Maskenrechteck begrenzt. Ohne Besitz faellt er auf den Weg ueber
        ''' das ganze Bild zurueck; die Diagnose misst das („Ebenen-Ausschnitt: kein Regler rutscht
        ''' durch die Whitelist").</param>
        ''' <returns>Ein NEUES Bild, oder Nothing - dann steht das Ergebnis bereits im
        ''' uebergebenen Zwischenstand (direkt hineingeschrieben oder unveraendert).</returns>
        ''' <param name="geometrySource">Die Renderquelle vor der Geometrie. Nur eine Protokollebene
        ''' braucht sie: sie rechnet daraus das Ursprungsbild (RestoreOriginFor) durch dieselbe
        ''' Geometrie. Ohne sie bleibt eine Protokollebene wirkungslos.</param>
        Private Shared Function ProcessBitmapMaskedLayers(preMask As SKBitmap, adj As ImageAdjustments,
                                                          sourceWidth As Integer, sourceHeight As Integer,
                                                          ownsInput As Boolean,
                                                          Optional geometrySource As SKBitmap = Nothing) As SKBitmap
            Dim owned = ownsInput
            ' Messpunkt: jede Ebene laeuft durch die Pixelkette und laedt auf der Grafikkarte ihr
            ' Bild einzeln hoch und zurueck. Ob sich eine gemeinsame Sitzung lohnt, sagt diese Zahl.
            Dim processed = PerformanceTraceService.Measure("Ebenen: Maskenebenen anwenden",
                Function() ApplyMaskedAdjustmentLayersCore(preMask, adj, sourceWidth, sourceHeight, Nothing, owned, geometrySource))
            If Object.ReferenceEquals(processed, preMask) Then Return Nothing
            Return TakeOwnership(processed, owned)
        End Function

        ''' <summary>Wirkt in der BASISSTUFE ueberhaupt eine Maskenebene? Absichtlich grosszuegig:
        ''' ein True zu viel kostet eine Abschrift, ein False zu viel waere ein falsches Bild.</summary>
        Private Shared Function HasBaseMaskedLayers(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.MaskedAdjustmentLayers Is Nothing OrElse adj.Masks Is Nothing Then Return False
            For Each layer In adj.MaskedAdjustmentLayers
                If layer Is Nothing OrElse Not String.IsNullOrEmpty(layer.StackAboveAnnotationId) Then Continue For
                If adj.IsMaskedLayerRenderVisible(layer) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Die wiederverwendbare Pixelkette ohne Geometrie, Objekte und Auswahl-Compositing.
        ''' Sie dient sowohl der globalen Bearbeitung als auch jeder lokalen Einstellungsebene.</summary>
        ''' <param name="toneReference">Siehe ApplyPointOpChain: Helligkeit des ganzen Bildes, wenn
        ''' <paramref name="source"/> nur ein Ausschnitt davon ist; ungemessen misst an der Quelle.</param>
        Private Shared Function ApplyPixelAdjustmentStages(source As SKBitmap, adj As ImageAdjustments,
                                                           Optional toneReference As ToneReference = Nothing) As SKBitmap
            Dim owned = False
            Return TakeOwnership(ApplyPixelAdjustmentStagesCore(source, adj, owned, toneReference), owned)
        End Function

        ''' <summary>Dieselbe Kette auf einer verkleinerten Quelle.</summary>
        ''' <param name="sourceScale">Siehe <see cref="StructureScaleFor"/>; 1 ist die volle Groesse.</param>
        Private Shared Function ApplyPixelAdjustmentStagesAtScale(source As SKBitmap, adj As ImageAdjustments,
                                                                  sourceScale As Double) As SKBitmap
            Dim owned = False
            Return TakeOwnership(ApplyPixelAdjustmentStagesCore(source, adj, owned, sourceScale:=sourceScale), owned)
        End Function

        ''' <summary>Der Kern der Pixelkette. <paramref name="owned"/> wandert durch: beim Eintritt
        ''' sagt es, ob <paramref name="source"/> uns gehört, beim Austritt, ob das Ergebnis uns
        ''' gehört. Nur so kann die Kette ohne Eingangskopie beginnen - siehe
        ''' <see cref="ReplaceBitmapOwned"/>.</summary>
        Private Shared Function ApplyPixelAdjustmentStagesCore(source As SKBitmap, adj As ImageAdjustments,
                                                               ByRef owned As Boolean,
                                                               Optional toneReference As ToneReference = Nothing,
                                                               Optional sourceScale As Double = 1.0) As SKBitmap
            Try
                Dim toned = ApplyToneAdjustmentStagesCore(source, adj, owned, toneReference)
                Return ApplyDetailAdjustmentStagesCore(toned, adj, owned, sourceScale:=sourceScale)
            Finally
                ClearSharpenNoiseBeforeChain()
            End Try
        End Function

        ''' <summary>Die ausschliesslich punktweise Ton- und Farbkorrekturen. Diese Stufe ist die
        ''' Grenze vor allen raeumlichen Details/Effekten und damit der Inhalt des Tone-Caches.</summary>
        Private Shared Function ApplyToneAdjustmentStagesCore(source As SKBitmap, adj As ImageAdjustments,
                                                              ByRef owned As Boolean,
                                                              Optional toneReference As ToneReference = Nothing) As SKBitmap
            Dim processed = ApplyColorNoiseStageCore(source, adj, owned)
            ' Fassung 1 der Rauschschwelle: Schwelle und Maske vor der Kette, hier ohne
            ' Zwischenspeicher (ImageProcessorSharpenThresholdBeforeChain.vb).
            If SharpenNoiseBeforeChainApplies(adj) Then CaptureSharpenNoiseBeforeChain(processed, adj, Nothing)
            Return ApplyPointChainStageCore(processed, adj, owned, toneReference)
        End Function

        ''' <summary>Die erste Haelfte der Tonstufe: das Farbrauschen. Getrennt, weil der
        ''' Zwischenspeicher nach Geometrie und Farbrauschen genau zwischen den beiden Haelften
        ''' liegt (siehe ProcessBitmapBaseBeforeMaskedLayers).</summary>
        ''' <param name="deferredGeometry">Die Geometrie steht noch aus und rechnet in der Sitzung des
        ''' Farbrauschens auf der Karte vor dessen Shadern (ImageProcessorGpuGeometry.vb); scheitert die
        ''' Karte, rechnet sie hier zuerst der Prozessor.</param>
        Private Shared Function ApplyColorNoiseStageCore(source As SKBitmap, adj As ImageAdjustments,
                                                         ByRef owned As Boolean,
                                                         Optional deferredGeometry As Boolean = False) As SKBitmap
            Dim processed = source

            ' FARBRAUSCHEN VOR ALLEN FARB- UND TONSTUFEN, wie beim Referenzprogramm am Kamerabild.
            ' Lief es zuletzt, sah der Farbmischer noch das volle Farbrauschen: an der Grenze zweier
            ' Baender, die ein Preset verschieden behandelt (etwa ein Kanalkurven-Preset: Lila entsaettigt und
            ' aufgehellt, Blau satt und dunkel), entschied das Rauschen je Bildpunkt, welches Band
            ' griff, und auf einer ruhigen Flaeche standen dunkelblaue Sprenkel.
            '
            ' Auf der Grafikkarte, wenn die Einstellung an ist (TryColorNoiseReductionOnGpu); sonst
            ' und bei jedem Fehlschlag dort auf dem Prozessor.
            If adj IsNot Nothing AndAlso adj.ColorNoiseReduction > 0 Then
                Dim input = processed
                Dim amount = adj.ColorNoiseReduction / 100.0F
                ' Ab Fassung 1 bekommt jeder Bildpunkt die Leuchtdichte seines Eingangs zurueck
                ' (ImageAdjustments.ColorNoiseModel, ChromaKeepLuminance); Fassung 0 rechnet wie zuvor.
                Dim keepLuminance = adj.ColorNoiseModel >= 1
                ' Ab Fassung 2 kommt der Ausgleich dort, wo er das Rauschen der schwachen Kanaele auf
                ' den starken truege (sattes Blau), aus der geglaetteten Leuchtdichte (ChromaKeepLuminance).
                Dim smoothSaturated = adj.ColorNoiseModel >= 2
                ' MESSSCHALTER ColorNoiseShadowLiftExponent, ab Werk aus: dann gibt es keinen Hub und
                ' alles rechnet wie ohne ihn. Mit Hub nur auf dem Prozessor (der Shader kennt ihn
                ' nicht), und der Zwischenspeicher nach dem Farbrauschen kennt ihn auch nicht: nur fuer
                ' den Export und die Messung, nicht fuer die Vorschau des Editors.
                Dim lift As ShadowLiftMap = Nothing
                If ColorNoiseShadowLiftExponent > 0 AndAlso adj.ShadowsLevel > 0 Then lift = BuildShadowLiftMap(input, adj)
                _colorNoiseShadowLift = lift
                Try
                    ' Mit tiefem Bild (Ausgabe in 16 Bit) die tiefe Fassung, das 8-Bit-Bild folgt ihr.
                    Dim fromDeep = RunDeepStage(input, "Pixel: Farbrauschen", Function(d) ApplyColorNoiseReductionDeep(d, amount, keepLuminance, smoothSaturated))
                    If fromDeep IsNot Nothing Then Return ReplaceBitmapOwned(processed, fromDeep, owned)
                    Dim onGpu = If(lift Is Nothing, TryColorNoiseReductionOnGpu(input, amount, keepLuminance,
                                                                               If(deferredGeometry, adj, Nothing), smoothSaturated), Nothing)
                    If onGpu Is Nothing AndAlso deferredGeometry Then
                        ' Die Karte hat nicht gerechnet: die Geometrie jetzt wie sonst auf dem Prozessor.
                        processed = ApplyGeometryWithBackgroundOwned(processed, adj, owned)
                        input = processed
                    End If
                    processed = ReplaceBitmapOwned(processed, If(onGpu, PerformanceTraceService.Measure(
                        "Pixel: Farbrauschen", Function() ApplyColorNoiseReduction(input, amount, keepLuminance, smoothSaturated))), owned)
                Finally
                    _colorNoiseShadowLift = Nothing
                End Try
            End If
            Return processed
        End Function

        ''' <summary>MESSSCHALTER ColorNoiseShadowLiftExponent: wie stark die Tiefen die Leuchtdichte
        ''' je Stelle heben, auf einem Achtel der Kantenlaenge. Die Punktkette laeuft auf dem
        ''' verkleinerten Eingang einmal mit und einmal ohne Tiefen; Hub = Y mit durch Y ohne (nie unter
        ''' 1), ueber 5 x 5 Rasterpunkte gemittelt.</summary>
        Private Shared Function BuildShadowLiftMap(input As SKBitmap, adj As ImageAdjustments) As ShadowLiftMap
            Dim w = Math.Max(1, input.Width \ 8), h = Math.Max(1, input.Height \ 8)
            Using small = ResizeBitmapHighQuality(input, w, h)
                Dim ownedLifted = False, ownedFlat = False
                Dim lifted = ApplyPointChainStageCore(small, adj, ownedLifted)
                Dim flatAdj = adj.Clone()
                flatAdj.ShadowsLevel = 0
                Dim flat = ApplyPointChainStageCore(small, flatAdj, ownedFlat)
                Dim raw = New Single(w * h - 1) {}
                For y = 0 To h - 1
                    For x = 0 To w - 1
                        Dim a = lifted.GetPixel(x, y), b = flat.GetPixel(x, y)
                        Dim ya = 0.2126F * SrgbToLinear(a.Red / 255.0F) + 0.7152F * SrgbToLinear(a.Green / 255.0F) + 0.0722F * SrgbToLinear(a.Blue / 255.0F)
                        Dim yb = 0.2126F * SrgbToLinear(b.Red / 255.0F) + 0.7152F * SrgbToLinear(b.Green / 255.0F) + 0.0722F * SrgbToLinear(b.Blue / 255.0F)
                        raw(y * w + x) = If(yb > 0.0001F, Math.Max(1.0F, ya / yb), 1.0F)
                    Next
                Next
                If lifted IsNot small Then lifted.Dispose()
                If flat IsNot small Then flat.Dispose()
                Dim gain = New Single(w * h - 1) {}
                For y = 0 To h - 1
                    For x = 0 To w - 1
                        Dim sum = 0.0F, count = 0
                        For dy = -2 To 2
                            For dx = -2 To 2
                                Dim yy = y + dy, xx = x + dx
                                If yy < 0 OrElse yy >= h OrElse xx < 0 OrElse xx >= w Then Continue For
                                sum += raw(yy * w + xx) : count += 1
                            Next
                        Next
                        gain(y * w + x) = sum / count
                    Next
                Next
                Return New ShadowLiftMap With {.Gain = gain, .Width = w, .Height = h}
            End Using
        End Function

        ''' <summary>Die zweite Haelfte der Tonstufe: die verschmolzene Punktkette.</summary>
        Private Shared Function ApplyPointChainStageCore(source As SKBitmap, adj As ImageAdjustments,
                                                         ByRef owned As Boolean,
                                                         Optional toneReference As ToneReference = Nothing) As SKBitmap
            Dim processed = source

            ' Alle Farb-Punktoperationen laufen in EINER verschmolzenen Gleitkomma-Stufe
            ' (ImageProcessorPointOps.vb): Filmnegativ, Farbmatrix, Tonwertkurve, Lichter/Tiefen/
            ' Weiß/Schwarz, RGB- und Kanalkurven, Luminanzkurve, HSL-Bänder, Split-Toning,
            ' Preset-Matrix und Cube-LUT. Vorher waren das acht aufeinanderfolgende Stufen mit je
            ' einem eigenen 8-Bit-Zwischenbild - die gestapelten Rundungen waren die Streifenbildung
            ' in Himmel und Hauttönen. Jetzt wird EINMAL am Ende quantisiert (mit Dither).
            ' Die Umkehr steckt dabei ganz vorn in der Kette: Belichtung, Weißabgleich, Kurven und
            ' Filter sollen auf dem fertigen Positiv arbeiten - auf dem Negativ wären sie
            ' seitenverkehrt (Aufhellen würde abdunkeln).
            ' Die Lichtquellen des Werkzeugs Beleuchtung (ImageProcessorLights.vb) VOR der Kette: sie
            ' rechnen auf den Szenenwerten wie die Belichtung der RAW-Stufe, und Belichtung,
            ' Tonregler, Kurven und Farbe arbeiten danach auf dem beleuchteten Bild. Bei einem
            ' Filmnegativ danach, denn vor der Umkehr wuerde ein Licht abdunkeln.
            Dim lightsFirst = HasActiveLightSources(adj) AndAlso Not adj.NegativeEnabled
            If lightsFirst Then
                processed = ApplyLightingStage(processed, adj, owned)
                ' Die Lichter aendern das Ausgangsbild der Kette: es hat keinen Namen mehr.
                _pointChainSourceKey = Nothing
            End If

            processed = ReplaceBitmapOwned(processed, PerformanceTraceService.Measure(
                "Pixel: Punktkette (Ton/Farbe)", Function() ApplyPointOpChain(processed, adj, toneReference)), owned)
            ' Nur fuer die Punktkette mitgerechnet (PointChainWantsDeepSource): dahinter endet das
            ' tiefe Bild, und die Stufen danach rechnen auf 8 Bit wie ohne es.
            If _deepEndsAfterPointChain AndAlso owned Then DropDeep(processed)

            If HasActiveLightSources(adj) AndAlso Not lightsFirst Then processed = ApplyLightingStage(processed, adj, owned)

            Return processed
        End Function

        ''' <summary>Die Lichtstufe mit der Schulter, die im Quellbild steckt: bei einer RAW, deren
        ''' Belichtung in der RAW-Stufe liegt, das Knie der Lichterrettung, sonst keine.</summary>
        Private Shared Function ApplyLightingStage(source As SKBitmap, adj As ImageAdjustments, ByRef owned As Boolean) As SKBitmap
            Dim lights = adj.LightSources
            Dim ambient = adj.LightAmbient
            Dim token = adj.LightDepthToken
            ' Ein linear entwickeltes Quellbild (Filmnegativ) traegt keine Schulter.
            Dim knee = If(adj.SourceFollowsRawExposure AndAlso adj.KneeInSource <> RawDecodeService.LinearToneKnee,
                          adj.KneeInSource, 1.0)
            Return ReplaceBitmapOwned(source, PerformanceTraceService.Measure(
                "Pixel: Lichtquellen", Function() ApplyLightSources(source, lights, ambient, token, knee)), owned)
        End Function

        ''' <summary>Um wieviel das fertige Bild groesser ist als <paramref name="source"/>, wenn
        ''' der Aufrufer die Schaerfe im Massstab der Ausgabe sehen will
        ''' (<see cref="ImageAdjustments.SharpnessAtOutputScale"/>); sonst 1. Gemessen an der Quelle
        ''' VOR der Geometrie gegen <see cref="ImageAdjustments.SourceWidthPixels"/>: Zuschnitt,
        ''' Drehung und Bildgroesse wirken auf Vorschau und Ausgabe gleich.</summary>
        Private Shared Function DisplayOutputScale(source As SKBitmap, adj As ImageAdjustments) As Double
            If source Is Nothing OrElse adj Is Nothing OrElse Not adj.SharpnessAtOutputScale Then Return 1.0
            If adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 OrElse source.Width <= 0 OrElse source.Height <= 0 Then Return 1.0
            Return Math.Max(1.0, Math.Max(adj.SourceWidthPixels / CDbl(source.Width), adj.SourceHeightPixels / CDbl(source.Height)))
        End Function

        ''' <summary>Die Exponenten der Daempfung je Verfahren ueber dem Radiusregler (0 bis 1):
        ''' die Wirkung der Schaerfe auf einer um den Faktor f verkleinerten Quelle ist f hoch
        ''' Exponent mal so kraeftig wie die Wirkung des geschaerften und danach flaechentreu
        ''' verkleinerten Bildes. Gemessen an der Pruef-RAW (6024x4020) bei f 1,6, 2 und 2,67 als
        ''' Verhaeltnis der Effektivwerte der Wirkung auf der Helligkeit, eingetragen der Wert bei
        ''' f 2 (Unschaerfemaske bei Radius 0, 25, 50, 75 und 100, die beiden anderen bei 0, 50 und
        ''' 100). Bei 1,6 und 2,67 weicht der Exponent der Unschaerfemaske um hoechstens 0,08 ab, der
        ''' der beiden anderen um hoechstens 0,32 (Hochpass bei Radius 0). Pruefung: "Vorschau
        ''' gegen Export: Schaerfe der RAW im Editor, Zoom-Detail und Szene gegen die Kopie".</summary>
        Private Shared ReadOnly SharpnessScaleRadiiUnsharp As Single() = {0.0F, 0.25F, 0.5F, 0.75F, 1.0F}
        Private Shared ReadOnly SharpnessScaleExponentsUnsharp As Single() = {0.79F, 0.63F, 0.62F, 0.6F, 0.38F}
        Private Shared ReadOnly SharpnessScaleRadii As Single() = {0.0F, 0.5F, 1.0F}
        Private Shared ReadOnly SharpnessScaleExponentsDeconvolution As Single() = {1.39F, 0.69F, 0.43F}
        Private Shared ReadOnly SharpnessScaleExponentsHighPass As Single() = {2.38F, 1.2F, 0.77F}

        ''' <summary>Der Faktor auf die Staerke der Schaerfe, damit eine um <paramref name="outputScale"/>
        ''' verkleinerte Anzeige so kraeftig geschaerft aussieht wie das fertige Bild in dieser Groesse.
        '''
        ''' Die Schaerfe denkt in Bildpunkten: ihr Radius ist auf der kleinen Vorschau ein viel
        ''' groberes Band als im fertigen Bild, und beim Verkleinern des fertigen Bildes geht ein
        ''' grosser Teil ihrer Wirkung wieder verloren. Die Anzeige zeigte deshalb mehr Schaerfe, als
        ''' der Export bekommt. Gewaehlt ist die Staerke und nicht der Radius: einen Radius unter
        ''' einem halben Bildpunkt kann die Vorschau nicht darstellen, und die Staerke geht auf dem
        ''' Prozessor, auf der Karte und in allen drei Verfahren durch denselben Regler. Abgeglichen
        ''' ist der Gesamteindruck (Effektivwert der Wirkung), nicht jeder Bildpunkt: das feinere
        ''' Band des fertigen Bildes hat die Vorschau nicht.
        '''
        ''' Bei 1 (Export, Kopie, Zoom-Detail bis zur Deckelgroesse) genau 1, die Kette rechnet dann
        ''' bitgleich wie ohne Umrechnung.</summary>
        Friend Shared Function SharpnessDisplayFactor(outputScale As Double, method As SharpenMethod,
                                                      radiusAmount As Single) As Single
            If outputScale <= 1.0001 Then Return 1.0F
            Dim radius = Clamp(radiusAmount, 0, 1)
            Dim exponent As Single
            Select Case method
                Case SharpenMethod.Deconvolution
                    exponent = SharpenInterpolate(radius, SharpnessScaleRadii, SharpnessScaleExponentsDeconvolution)
                Case SharpenMethod.HighPass
                    exponent = SharpenInterpolate(radius, SharpnessScaleRadii, SharpnessScaleExponentsHighPass)
                Case Else
                    exponent = SharpenInterpolate(radius, SharpnessScaleRadiiUnsharp, SharpnessScaleExponentsUnsharp)
            End Select
            Return CSng(Math.Pow(outputScale, -exponent))
        End Function

        ''' <summary>Die raeumlichen Detail- und Effektstufen. Ihr Ergebnis ist die Grundlage
        ''' des Detail-Caches vor den Maskenebenen.</summary>
        ''' <param name="outputScale">Siehe <see cref="DisplayOutputScale"/>; 1 rechnet wie die Ausgabe.</param>
        ''' <param name="sourceScale">Siehe <see cref="StructureScaleFor"/>; 1 ist die volle Groesse.</param>
        Private Shared Function ApplyDetailAdjustmentStagesCore(source As SKBitmap, adj As ImageAdjustments,
                                                                ByRef owned As Boolean,
                                                                Optional outputScale As Double = 1.0,
                                                                Optional sourceScale As Double = 1.0) As SKBitmap
            Dim processed = source
            ' Der Name fuer das Ausgangsbild der Korrekturebenen gilt nur fuer diesen Lauf, nicht fuer
            ' eine Kette darin (genommen, nicht nur gelesen).
            Dim keepAsLayerSource = _layerSourceKeyAfterDetail
            _layerSourceKeyAfterDetail = Nothing
            ' Mit tiefem Bild (Ausgabe in 16 Bit) ohne Sitzung auf der Karte: die tiefen Stufen
            ' rechnen auf dem Prozessor, und ein Bild, das oben liegt, haette seinen Begleiter nicht bei sich.
            Dim session = If(DeepOf(processed) IsNot Nothing, Nothing, GpuDetailSession.TryCreate(processed))
            ' Schwelle und Maske der Fassung 1, solange die Stufen sie brauchen (bis zum Zuruecklesen).
            Dim noiseBeforeChainInUse As SharpenNoiseBeforeChain = Nothing
            Try

            ' Lesen Stufen dieses Laufs ihre Nachbarn und hat das Bild Transparenz, rechnen sie in der
            ' Fassung 1 auf einem aufgefuellten Bild (ImageProcessorTransparentEdge.vb).
            Dim fillArea = NeedsTransparentEdgeFill(session, processed, owned, adj)
            Dim objectFrame = ObjectFrameFor(processed.Width, processed.Height)
            If objectFrame IsNot Nothing Then objectFrame.CoveredShortEdge = If(fillArea.IsEmpty, 0.0, fillArea.ShortEdge)

            ' "weich" steht im selben Select Case wie die 15 Farbpresets, ist aber als einziges KEINE
            ' Punktoperation, sondern eine echte räumliche Unschärfe. BuildFilterPresetMatrix liefert
            ' dafür bewusst Nothing; die Stufe läuft hier getrennt.
            If String.Equals(If(adj.FilterPreset, "").Trim(), "weich", StringComparison.OrdinalIgnoreCase) Then
                Dim softStrength = Clamp(adj.FilterStrength / 100.0F, 0, 1)
                processed = RunDetailStage(session, processed, owned, "Pixel: Filter weich", SoftFocusOnGpu(softStrength),
                                           Function(s) ApplySoftFocusBlur(s, softStrength),
                                           Function(d) ApplySoftFocusDeep(d, softStrength))
            End If

            ' JE STUFE EIN MESSPUNKT. Die Kette kostet an einem realistischen Bild rund 150 ms
            ' Vorschau, aber WELCHE Stufe das ist, stand nirgends - und ohne diese Aufteilung ist
            ' jede Beschleunigung geraten. Die Messung haengt in den If-Zweigen und kostet deshalb
            ' nur, was auch wirklich rechnet; bei ausgeschaltetem Diagnoselog kostet sie gar nichts
            ' (PerformanceTraceService prueft den Schalter zuerst).
            '
            ' JEDE STUFE GEHT UEBER RunDetailStage: sie rechnet auf der Grafikkarte, wenn die
            ' Einstellung an ist und die Stufe einen Shader hat (zweites Argument nicht Nothing), und
            ' laesst das Bild fuer die naechste dort liegen. Eine Stufe, die direkt auf `processed`
            ' rechnete, saehe dann einen veralteten Stand - deshalb keine Abkuerzung daran vorbei.
            If adj.Clarity <> 0 Then
                processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Klarheit", ClarityOnGpu(adj.Clarity / 100.0F, fillArea.ShortEdge),
                                           Function(s) ApplyClarity(s, adj.Clarity / 100.0F, fillArea.ShortEdge),
                                           Function(d) ApplyClarityDeep(d, adj.Clarity / 100.0F, fillArea.ShortEdge))
            End If
            If adj.[Structure] <> 0 Then
                processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Struktur", StructureStageOnGpu(adj, sourceScale),
                                           Function(s) ApplyStructureStage(s, adj, sourceScale),
                                           Function(d) ApplyStructureStageDeep(d, adj, sourceScale))
            End If
            If adj.Haze <> 0 Then
                ' Der Name des Bilds an dieser Stelle, solange es nur am Rezept davor haengt: dann
                ' bleiben Zellmittel, Dunstlicht und Karte im Zug liegen (ImageProcessorHazeState.vb).
                Dim hazeInput = HazeInputKey(adj, sourceScale)
                ' Mit Transparenz schaetzt der Dunst nur aus dem, was deckt (ImageProcessorTransparentHaze.vb).
                processed = RunDetailStage(session, processed, owned, "Pixel: Dunst",
                                           If(adj.Haze > 0, HazeOnGpu(adj.Haze / 100.0F, hazeInput, fillArea),
                                              DehazeOnGpu(adj.Haze / 100.0F, hazeInput, fillArea)),
                                           Function(s) ApplyHaze(s, adj.Haze / 100.0F, hazeInput, fillArea),
                                           Function(d) ApplyHazeDeep(d, adj.Haze / 100.0F, fillArea))
            End If

            If adj.NoiseReduction > 0 Then
                Select Case adj.NoiseReductionMethod
                    Case NoiseReductionMethod.Median
                        processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Rauschen (Median)",
                                                   MedianOnGpu(processed, adj.NoiseReduction / 100.0F),
                                                   Function(s) ApplyMedianBlur(s, adj.NoiseReduction / 100.0F),
                                                   Function(d) ApplyMedianBlurDeep(d, adj.NoiseReduction / 100.0F))
                    Case NoiseReductionMethod.Guided
                        processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Rauschen (Fuehrung)",
                                                   GuidedNoiseReductionOnGpu(adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F,
                                                                             adaptive:=False, multiScale:=False),
                                                   Function(s) ApplyGuidedNoiseReduction(
                                                       s, adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F),
                                                   Function(d) ApplyGuidedNoiseReductionDeep(
                                                       d, adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F))
                    Case NoiseReductionMethod.AdaptiveGuided
                        Dim noiseAmount = adj.NoiseReduction / 100.0F, noiseDetail = adj.NoiseReductionDetail / 100.0F
                        If Not fillArea.IsEmpty Then
                            ' Das Rauschprofil misst nur, wo das Original deckt: die aufgefuellte Flaeche
                            ' ist glatt und zoege die Schwelle herunter.
                            Dim whole = fillArea.OnOwnCrop().Bounds
                            processed = RunDetailStage(session, processed, owned, "Pixel: Rauschen (Fuehrung angepasst)",
                                                       AdaptiveGuidedOnFilledGpu(noiseAmount, noiseDetail, fillArea),
                                                       Function(s) ApplyOnCrop(s, fillArea.Bounds, Function(c) ApplyOnFilled(
                                                           c, whole, Function(filled, original) ApplyMultiScaleGuidedNoiseReduction(
                                                               filled, noiseAmount, noiseDetail, original))),
                                                       Function(d) ApplyOnCrop(d, fillArea.Bounds, Function(c) ApplyOnFilledDeep(
                                                           c, whole, Function(filled, original) ApplyMultiScaleGuidedNoiseReductionDeep(
                                                               filled, noiseAmount, noiseDetail, original))))
                        Else
                            processed = RunDetailStage(session, processed, owned, "Pixel: Rauschen (Fuehrung angepasst)",
                                                       GuidedNoiseReductionOnGpu(noiseAmount, noiseDetail, adaptive:=True, multiScale:=True),
                                                       Function(s) ApplyMultiScaleGuidedNoiseReduction(s, noiseAmount, noiseDetail),
                                                       Function(d) ApplyMultiScaleGuidedNoiseReductionDeep(d, noiseAmount, noiseDetail))
                        End If
                    Case Else
                        processed = RunDetailStage(session, processed, owned, "Pixel: Rauschen",
                                                   NoiseReductionOnGpu(adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F),
                                                   Function(s) ApplyNoiseReduction(s, adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F),
                                                   Function(d) ApplyNoiseReductionDeep(d, adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F))
                End Select
            End If
            ' Der Weichzeichner direkt hinter dem Glaetten und VOR der Schaerfe, der Vignette und der
            ' Koernung: Korn auf einem weichgezeichneten Bild soll scharf bleiben, wie auf Film.
            If adj.Blur > 0 Then
                processed = RunDetailStage(session, processed, owned, "Pixel: Weichzeichnen", ImageBlurOnGpu(processed, adj.Blur / 100.0F),
                                           Function(s) ApplyImageBlur(s, adj.Blur / 100.0F),
                                           Function(d) ApplyImageBlurDeep(d, adj.Blur / 100.0F))
                fillArea = AreaAfterBlur(fillArea, adj, processed.Width, processed.Height)
            End If
            ' Die beiden Seiten desselben Panel-Reglers: Minus glaettet die Farbanteile, Plus faerbt
            ' sie ein. Getrennte Felder, weil nur die Reduzierung eine Entsprechung in den Presets hat
            ' (crs:ColorNoiseReduction) - siehe ImageAdjustments.ColorNoiseAdd.
            ' Das Farbrauschen (crs:ColorNoiseReduction) laeuft nicht hier, sondern vor der
            ' Punktkette (ApplyToneAdjustmentStagesCore); die groben Farbflecken kommen danach, auf
            ' einem Bild, dessen feines Farbkorn schon weg ist.
            If adj.FarbrauschGrob > 0 Then
                processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Farbrauschen grob",
                                           MultiScaleDenoiseOnGpu(adj.FarbrauschGrob / 100.0F, adj.ColorNoiseCoarseScale / 100.0F),
                                           Function(s) ApplyMultiScaleDenoise(
                                               s, adj.FarbrauschGrob / 100.0F, adj.ColorNoiseCoarseScale / 100.0F),
                                           Function(d) ApplyMultiScaleDenoiseDeep(
                                               d, adj.FarbrauschGrob / 100.0F, adj.ColorNoiseCoarseScale / 100.0F))
            End If
            If adj.ColorNoiseAdd > 0 Then
                processed = RunDetailStage(session, processed, owned, "Pixel: Farbflecken", ColorNoiseAddOnGpu(adj.ColorNoiseAdd / 100.0F),
                                           Function(s) ApplyColorNoiseAdd(s, adj.ColorNoiseAdd / 100.0F),
                                           Function(d) ApplyColorNoiseAddDeep(d, adj.ColorNoiseAdd / 100.0F))
            End If
            If adj.DustScratches <> 0 Then
                ' Auch das Hinzufuegen: gezeichnet wird sonst ins Leere, und die Deckkraft aendert sich.
                ' Es rechnet auf dem ganzen Bild statt auf dem Ausschnitt: Zahl und Lage der Koerner folgen aus
                ' der Groesse, und auf dem Ausschnitt spraenge das Muster, sobald daneben etwas dazukommt.
                processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Staub/Kratzer", DustScratchesOnGpu(processed, adj.DustScratches / 100.0F),
                                           Function(s) ApplyDustScratches(s, adj.DustScratches / 100.0F),
                                           Function(d) ApplyDustScratchesDeep(d, adj.DustScratches / 100.0F),
                                           onCrop:=adj.DustScratches < 0)
            End If
            If adj.Glow <> 0 Then
                processed = RunDetailStage(session, processed, owned, "Pixel: Gluehen", GlowOnGpu(adj.Glow / 100.0F),
                                           Function(s) ApplyImageGlow(s, adj.Glow / 100.0F),
                                           Function(d) ApplyImageGlowDeep(d, adj.Glow / 100.0F))
            End If

            If adj.Sharpness > 0 Then
                ' In einer verkleinerten ANZEIGE gedaempft, sonst Faktor genau 1 (SharpnessDisplayFactor).
                Dim sharpAmount = adj.Sharpness / 100.0F *
                                  SharpnessDisplayFactor(outputScale, adj.SharpenMethod, adj.SharpenRadius / 100.0F)
                ' Die Rauschschwelle (SharpenNoiseThreshold) wird hier gemessen, auf dem Eingang der
                ' Stufe, einmal fuer alle drei Wege: Prozessor, tiefes Bild und Karte rechnen mit
                ' derselben Zahl. Ohne Feld bleibt sie 0, und die Stufe rechnet wie zuvor; ebenso
                ' das Zurueckrechnen in Fassung 0 (SharpenDeconvolutionModel).
                Dim noiseLimit = 0.0F
                ' Fassung 1 (SharpenNoiseThresholdModel): Schwelle und Maske kommen vom Bild vor der
                ' Punktkette (ImageProcessorSharpenThresholdBeforeChain.vb); hier wird nicht gemessen.
                Dim beforeChain As SharpenNoiseBeforeChain = Nothing
                If SharpenNoiseBeforeChainApplies(adj) Then
                    beforeChain = TakeSharpenNoiseBeforeChain(adj, processed)
                    noiseBeforeChainInUse = beforeChain
                    RememberSceneNoiseLimit(beforeChain.Measurement.Limit, processed)
                    noiseLimit = beforeChain.Measurement.Limit * SharpenNoiseThresholdFactor(adj)
                ElseIf SharpenNoiseThresholdApplies(adj) Then
                    ' Liegt das Bild auf der Karte, misst die Karte (ImageProcessorSharpenThresholdGpu.vb)
                    ' und es bleibt oben; sonst holt die Messung es heim wie bisher.
                    Dim onGpuLimit As Single? = Nothing
                    If session IsNot Nothing AndAlso (session.OnGpu OrElse IsGpuPending(processed)) Then
                        Dim gpuInput = processed
                        onGpuLimit = PerformanceTraceService.Measure("Pixel: Schaerfe, Rauschschwelle messen (Grafikkarte)",
                                                                     Function() MeasureSharpenNoiseLimitCachedOnGpu(session, gpuInput, adj))
                    End If
                    If onGpuLimit.HasValue Then
                        noiseLimit = onGpuLimit.Value
                    Else
                        processed = BringDetailSessionHome(session, processed, owned)
                        Dim measuredInput = processed
                        ' Gemerkt, solange der Eingang derselbe bleibt (MeasureSharpenNoiseLimitCached).
                        noiseLimit = PerformanceTraceService.Measure("Pixel: Schaerfe, Rauschschwelle messen",
                                                                     Function() MeasureSharpenNoiseLimitCached(measuredInput, adj))
                    End If
                    RememberSceneNoiseLimit(noiseLimit, processed)
                    noiseLimit *= SharpenNoiseThresholdFactor(adj)
                End If
                If beforeChain Is Nothing Then
                    processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Schaerfe",
                                               SharpnessOnGpu(sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F,
                                                              adj.SharpenMasking / 100.0F, adj.SharpenMethod, noiseLimit),
                                               Function(s) ApplySharpness(s, sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F, adj.SharpenMasking / 100.0F, adj.SharpenMethod, noiseLimit),
                                               Function(d) ApplySharpnessDeep(d, sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F,
                                                                              adj.SharpenMasking / 100.0F, adj.SharpenMethod, noiseLimit), onCrop:=False)
                Else
                    ' Die Maske vor der Kette: auf der Karte als Textur des Eintrags, auf dem
                    ' Prozessor und im tiefen Bild als Ebene; ohne Schwelle keine.
                    Dim entry = beforeChain
                    Dim limit = noiseLimit
                    Dim gpuMask As Func(Of GRContext, SKImage) = If(limit > 0, Function(gr As GRContext) NoiseMaskImageFor(entry, limit, gr), Nothing)
                    processed = RunSurroundStage(session, processed, owned, fillArea, "Pixel: Schaerfe",
                                               SharpnessOnGpu(sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F,
                                                              adj.SharpenMasking / 100.0F, adj.SharpenMethod, limit, gpuMask),
                                               Function(s)
                                                   Dim mask = NoiseMaskForCpu(entry, limit)
                                                   Return ApplySharpnessWithMask(s, sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F,
                                                                                 adj.SharpenMasking / 100.0F, adj.SharpenMethod,
                                                                                 If(mask Is Nothing, 0.0F, limit), mask)
                                               End Function,
                                               Function(d)
                                                   Dim mask = NoiseMaskForCpu(entry, limit)
                                                   Return ApplySharpnessDeepWithMask(d, sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F,
                                                                                     adj.SharpenMasking / 100.0F, adj.SharpenMethod,
                                                                                     If(mask Is Nothing, 0.0F, limit), mask)
                                               End Function, onCrop:=False)
                End If
            End If

            ' Tilt-Shift HINTER der Schaerfe: das scharfe Band behaelt sie, die Unschaerfe davor und
            ' dahinter nimmt sie mit weg. Vor Vignette und Korn, aus demselben Grund wie beim
            ' Weichzeichner oben.
            If adj.TiltShiftAmount > 0 Then
                processed = RunDetailStage(session, processed, owned, "Pixel: Tilt-Shift",
                                           TiltShiftOnGpu(processed, adj.TiltShiftAmount / 100.0F, adj.TiltShiftCenterX, adj.TiltShiftCenterY,
                                                          adj.TiltShiftAngle, adj.TiltShiftFocus, adj.TiltShiftTransition),
                                           Function(s) ApplyTiltShift(s, adj.TiltShiftAmount / 100.0F, adj.TiltShiftCenterX, adj.TiltShiftCenterY,
                                                                      adj.TiltShiftAngle, adj.TiltShiftFocus, adj.TiltShiftTransition),
                                           Function(d) ApplyTiltShiftDeep(d, adj.TiltShiftAmount / 100.0F, adj.TiltShiftCenterX, adj.TiltShiftCenterY,
                                                                          adj.TiltShiftAngle, adj.TiltShiftFocus, adj.TiltShiftTransition))
            End If

            If adj.Vignette <> 0 Then
                ' Gemessen gegen eine verbreitete RAW-Entwicklung wirkte das Abdunkeln (unser +, dort -)
                ' 1,70-fach, das Aufhellen 1,18-fach zu stark; daher die Faktoren.
                Dim vignetteAmount = adj.Vignette / 100.0F
                vignetteAmount *= If(vignetteAmount > 0, 0.59F, 0.85F)
                processed = RunDetailStage(session, processed, owned, "Pixel: Vignette",
                                           VignetteOnGpu(processed, vignetteAmount, adj.VignetteTransition, adj.VignetteRoundness, adj.VignetteFeather, adj.VignetteCenterX, adj.VignetteCenterY, adj.VignetteStyle),
                                           Function(s) ApplyVignette(s, vignetteAmount, adj.VignetteTransition, adj.VignetteRoundness, adj.VignetteFeather, adj.VignetteCenterX, adj.VignetteCenterY, adj.VignetteStyle),
                                           Function(d) ApplyVignetteDeep(d, vignetteAmount, adj.VignetteTransition, adj.VignetteRoundness, adj.VignetteFeather, adj.VignetteCenterX, adj.VignetteCenterY, adj.VignetteStyle))
            End If

            ' Die Erweiterungen haben zwei feste Stellen, vor und hinter der Koernung: davor wird
            ' das Ergebnis gekoernt, dahinter rechnet die Erweiterung das Korn mit (etwa beim Tonen).
            processed = ApplyExtensionStages(session, processed, owned, adj, ExtensionStages.BeforeGrain)

            If adj.Grain > 0 Then
                ' Weiches Korn am Bild, nach der Helligkeit.
                processed = RunDetailStage(session, processed, owned, "Pixel: Koernung",
                                           GrainFilmOnGpu(adj.Grain / 100.0F, adj.GrainSize / 100.0F, adj.GrainFrequency / 100.0F, adj.GrainColor / 100.0F),
                                           Function(s) ApplyGrainFilm(s, adj.Grain / 100.0F, adj.GrainSize / 100.0F, adj.GrainFrequency / 100.0F, adj.GrainColor / 100.0F),
                                           Function(d) ApplyGrainFilmDeep(d, adj.Grain / 100.0F, adj.GrainSize / 100.0F, adj.GrainFrequency / 100.0F, adj.GrainColor / 100.0F))
            End If

            processed = ApplyExtensionStages(session, processed, owned, adj, ExtensionStages.AfterGrain)
            If adj.AddNoise > 0 Then
                processed = RunDetailStage(session, processed, owned, "Pixel: Rauschen hinzufuegen", AddNoiseOnGpu(adj.AddNoise / 100.0F),
                                           Function(s) ApplyAddNoise(s, adj.AddNoise / 100.0F),
                                           Function(d) ApplyAddNoiseDeep(d, adj.AddNoise / 100.0F))
            ElseIf adj.AddNoise < 0 Then
                ' Negative Haelfte = Rauschen REDUZIEREN (gleichmaessiges Weichzeichnen wie der
                ' Gaussian-Modus der Rauschreduzierung) - ein Regler, beide Richtungen.
                processed = RunDetailStage(session, processed, owned, "Pixel: Rauschen hinzufuegen",
                                           NoiseReductionOnGpu(-adj.AddNoise / 100.0F),
                                           Function(s) ApplyNoiseReduction(s, -adj.AddNoise / 100.0F),
                                           Function(d) ApplyNoiseReductionDeep(d, -adj.AddNoise / 100.0F, 0))
            End If

            ' Der Rahmen war bis hierher die letzte Stufe der Pixelkette. Er ist jetzt ein OBJEKT
            ' und wird mit den anderen Objekten gezeichnet - deshalb steht hier nichts mehr.

            ' Das Ergebnis ist der Stand vor den Masken; folgen Korrekturebenen, bleibt es fuer deren
            ' Sitzung auf der Karte (_layerSourceKey, ImageProcessorGpuGeometry.vb).
            processed = BringDetailSessionHome(session, processed, owned, keepAsLayerSource)
            Finally
                session?.Dispose()
                ' Hat keine Stufe die Flaeche der Punktkette uebernommen, wird sie hier frei.
                ReleasePointOpHandover()
                ReleaseSharpenNoiseBeforeChain(noiseBeforeChainInUse)
            End Try
            Return processed
        End Function


        ''' <summary>Mehrskaliges Entrauschen der FARBE: nimmt grobfleckiges Farbrauschen weg, ohne
        ''' weichzuzeichnen.
        '''
        ''' Der Unterschied zu allem, was wir sonst haben, ist die SKALA. Ein Weichzeichner - egal ob
        ''' Gauss, Median oder kantenerhaltend - arbeitet auf einer Groesse. Grobfleckiges Rauschen
        ''' aus hochgezogenen Aufnahmen ist aber zehn bis zwanzig Bildpunkte gross; um daran zu
        ''' kommen, braucht so ein Filter einen Radius, der alles andere gleich mitfrisst. Genau
        ''' deshalb sah unser Farbrausch-Regler bei solchen Bildern schwach aus - er arbeitet auf der
        ''' falschen Skala.
        '''
        ''' Hier wird das Bild stattdessen in mehrere Groessenstufen ZERLEGT. Ein 20-Punkte-Fleck
        ''' liegt auf einer groben Stufe und ist DORT ein kleiner Ausschlag - ihn wegzunehmen kostet
        ''' fast nichts. Die Kanten des Motivs sind auf jeder Stufe grosse Ausschlaege und bleiben.
        '''
        ''' Geschrumpft wird mit einer Kennlinie, die grosse Ausschlaege fast unangetastet laesst
        ''' (y = x - T hoch 2 / x oberhalb der Schwelle, null darunter). Ein glattes Abziehen der
        ''' Schwelle von allem wuerde auch die Kanten um denselben Betrag abschwaechen - das ist der
        ''' Unterschied zwischen "entrauscht" und "matt".
        '''
        ''' Angefasst werden NUR die Farbkanaele. Das Auge loest Farbdetails ohnehin kaum auf, und
        ''' die Struktur eines Bildes steckt in der Helligkeit - die bleibt hier unberuehrt. Fuer
        ''' Helligkeitsrauschen gibt es die beiden bestehenden Regler.</summary>
        ''' <param name="strength">0 bis 1.</param>
        ''' <param name="coarse">0 bis 1: wie grosse Flecken noch erfasst werden.</param>
        Public Shared Function ApplyMultiScaleDenoise(source As SKBitmap, strength As Single,
                                                          coarse As Single) As SKBitmap
            If source Is Nothing OrElse strength <= 0.001F Then Return CloneBitmap(source)
            Dim w = source.Width, h = source.Height
            If w < 8 OrElse h < 8 Then Return CloneBitmap(source)

            ' Wie viele Stufen. Jede verdoppelt die erfasste Fleckengroesse; sechs Stufen reichen bis
            ' etwa 64 Bildpunkte, und groeber als das ist kein Rauschen mehr, sondern Motiv.
            Dim steps = Math.Max(3, Math.Min(7, CInt(Math.Round(3.0 + coarse * 4.0))))
            Dim n = w * h

            ' Gelesen wird DIREKT aus der Quelle. Der frühere Arbeitsklon war eine reine Vollkopie,
            ' aus der nur gelesen wurde - bei 45 MP allein rund 145 ms.
            Dim srcBuffer As Byte() = Nothing
            Dim srcStride, ri, gi, bi, ai As Integer
            Dim hasBuffer = TryBorrowRgbaLikeBuffer(source, srcBuffer, srcStride, ri, gi, bi, ai)
            Dim target = New SKBitmap(w, h, source.ColorType, source.AlphaType)

            ' ZWEI ANNAHMEN, die der Pufferweg still voraussetzte - jetzt geprueft, statt geglaubt.
            '
            ' 1. GLEICHE ZEILENLAENGE. Geschrieben wird in einen Puffer in der Groesse der QUELLE,
            '    indiziert mit deren Stride, und am Stueck in das FRISCH angelegte Ziel kopiert. Wäre
            '    die Quelle gepolstert, liefe die Kopie ueber das Ziel hinaus. Fuer alles, was Skia
            '    hier selbst anlegt, sind beide gleich - aber die Invariante steht nirgends.
            '
            ' 2. PREMULTIPLIZIERT. Ent- und Rueckrechnung bilden nach, was GetPixel/SetPixel auf
            '    einem Premul-Bitmap tun. Auf einem UNPREMUL-Bitmap tun die beiden gar nichts, und
            '    der Pufferweg lieferte an teiltransparenten Stellen ein anderes Bild als der
            '    Rueckfallzweig darunter. Bei Opaque ist Alpha 255 und beide Rechnungen sind die
            '    Identitaet, das ist also unbedenklich.
            '
            ' Trifft eine der beiden nicht zu, geht es ueber GetPixel/SetPixel weiter - langsam, aber
            ' richtig. Das ist derselbe Rueckfall, den exotische Farbtypen ohnehin nehmen.
            If hasBuffer AndAlso (srcStride <> target.RowBytes OrElse
                                  source.AlphaType = SKAlphaType.Unpremul) Then
                hasBuffer = False
                srcBuffer = Nothing
            End If

            Dim work As SKBitmap = If(hasBuffer, Nothing, CloneBitmap(source))
            Try
                ' In Helligkeit und zwei Farbdifferenzen zerlegen. Nicht wegen der Norm, sondern weil
                ' sich nur so unterschiedlich hart schrumpfen laesst.
                Dim y(n - 1) As Single, cb(n - 1) As Single, cr(n - 1) As Single
                Dim alpha(n - 1) As Byte
                If hasBuffer Then
                    ' Über den Byte-Puffer statt über GetPixel: derselbe Zeilenblock kostete mit
                    ' GetPixel/SetPixel gemessen rund 4 s je Vorschaubild, über den Puffer und
                    ' zeilenparallel rund 7 ms. Entpremultipliziert wird mit derselben Tabelle, die
                    ' GetPixel benutzt, damit das Bild an weichen Kanten bitgleich bleibt.
                    ForEachRow(w, h,
                        Sub(row)
                            Dim ro = row * srcStride
                            Dim rk = row * w
                            For i = 0 To w - 1
                                Dim o = ro + i * 4
                                Dim k = rk + i
                                Dim a = srcBuffer(o + ai)
                                Dim pr = UnpremultiplyByte(srcBuffer(o + ri), a)
                                Dim pg = UnpremultiplyByte(srcBuffer(o + gi), a)
                                Dim pb = UnpremultiplyByte(srcBuffer(o + bi), a)
                                y(k) = 0.299F * pr + 0.587F * pg + 0.114F * pb
                                cb(k) = pb - y(k)
                                cr(k) = pr - y(k)
                                alpha(k) = a
                            Next
                        End Sub)
                Else
                    ' Rückfall für exotische Farbtypen, die der Puffer nicht abdeckt.
                    For j = 0 To h - 1
                        For i = 0 To w - 1
                            Dim p = work.GetPixel(i, j)
                            Dim k = j * w + i
                            y(k) = 0.299F * p.Red + 0.587F * p.Green + 0.114F * p.Blue
                            cb(k) = p.Blue - y(k)
                            cr(k) = p.Red - y(k)
                            alpha(k) = p.Alpha
                        Next
                    Next
                End If

                ' Die Schwellen. Die Farbkanaele bekommen ein Vielfaches - dort darf es haerter zur
                ' Sache gehen, ohne dass man es sieht.
                ' NUR die Farbkanaele. Die Helligkeit bleibt unberuehrt, und das ist eine bewusste
                ' Grenze: eine Schrumpfung ueber viele Stufen nimmt auch die Auslaeufer einer Kante
                ' mit, und die tragen deren Kontrast. Gemessen fiel eine harte Kante dadurch von 120
                ' auf 43 Stufen - am sauberen Bild genauso wie am verrauschten, es lag also nicht am
                ' Rauschen, sondern am Verfahren. Fuer die Helligkeit gibt es die beiden bestehenden
                ' Regler; hier geht es um das grobfleckige FARBrauschen, an das die nicht herankommen.
                ' Kennlinie, gemessen an Flecken der Hoehe plus/minus 26. Vorher lief die Schwelle
                ' linear von 4 auf 38, und der Regler war damit bei Stellung 25 fertig: von 25 bis
                ' 100 aenderte sich NICHTS mehr, und fast 60 Prozent der Wirkung lagen schon im
                ' ersten Schritt. Drei Viertel des Weges waren wirkungslos.
                '
                ' Der Grund ist das Verfahren, nicht die Zahl: geschrumpft wird auf mehreren Stufen
                ' nacheinander, die Ausschlaege je Stufe sind viel kleiner als der Fleck im Bild.
                ' Der nutzbare Schwellenbereich liegt deshalb bei etwa 0 bis 13 und nicht bei 38.
                '
                ' Jetzt 1 bis 20 mit einem Exponenten von 1,5: der untere Bereich wird gedehnt, wo
                ' die Wirkung sitzt, und ueber der Saettigung bleibt Luft fuer starkes Rauschen.
                ' Die Kennlinie steht als Info-Zeile im Pruefstand - sie zeigt sofort, wenn eine
                ' Aenderung den Bereich wieder zusammenschiebt.
                Dim thresholdC = 1.0F + 19.0F * CSng(Math.Pow(strength, 1.5))
                ShrinkSteps(cb, w, h, steps, thresholdC, 1.0F)
                ShrinkSteps(cr, w, h, steps, thresholdC, 1.0F)

                If hasBuffer Then
                    Dim dstBuffer = New Byte(srcBuffer.Length - 1) {}
                    ForEachRow(w, h,
                        Sub(row)
                            Dim ro = row * srcStride
                            Dim rk = row * w
                            For i = 0 To w - 1
                                Dim o = ro + i * 4
                                Dim k = rk + i
                                Dim r = y(k) + cr(k)
                                Dim b = y(k) + cb(k)
                                Dim g = (y(k) - 0.299F * r - 0.114F * b) / 0.587F
                                Dim a = alpha(k)
                                ' Premultiplizieren wie SetPixel, sonst stimmen weiche Kanten nicht.
                                dstBuffer(o + ri) = PremultiplyByte(KlemmeByte(r), a)
                                dstBuffer(o + gi) = PremultiplyByte(KlemmeByte(g), a)
                                dstBuffer(o + bi) = PremultiplyByte(KlemmeByte(b), a)
                                dstBuffer(o + ai) = a
                            Next
                        End Sub)
                    Marshal.Copy(dstBuffer, 0, target.GetPixels(), dstBuffer.Length)
                Else
                    For j = 0 To h - 1
                        For i = 0 To w - 1
                            Dim k = j * w + i
                            Dim r = y(k) + cr(k)
                            Dim b = y(k) + cb(k)
                            Dim g = (y(k) - 0.299F * r - 0.114F * b) / 0.587F
                            target.SetPixel(i, j, New SKColor(KlemmeByte(r), KlemmeByte(g), KlemmeByte(b), alpha(k)))
                        Next
                    Next
                End If
                Return target
            Catch
                target.Dispose()
                Return CloneBitmap(source)
            Finally
                If work IsNot Nothing Then work.Dispose()
            End Try
        End Function

        ''' <summary>Zerlegt einen Kanal in Groessenstufen, schrumpft jede und setzt wieder zusammen.
        ''' Der Kanal wird an Ort und Stelle geaendert.
        '''
        ''' <paramref name="growth"/> sagt, wie die Schwelle von Stufe zu Stufe waechst. Groeber
        ''' heisst mehr Flaeche und damit weniger Zufall - dort steht ein Ausschlag eher fuer etwas
        ''' Echtes und die Schwelle darf mitwachsen, sonst frisst man auf den groben Stufen den
        ''' Farbverlauf des Motivs mit.</summary>
        Private Shared Sub ShrinkSteps(channel As Single(), w As Integer, h As Integer,
                                           steps As Integer, threshold As Single, growth As Single)
            Dim n = w * h
            Dim baseline(n - 1) As Single
            Array.Copy(channel, baseline, n)
            Dim result(n - 1) As Single
            Dim smoothed(n - 1) As Single
            Dim s = threshold

            ' "Step" ist in VB ein Schlüsselwort (For ... Step) und taugt nicht als Name.
            For level = 1 To steps
                Dim radius = CInt(Math.Pow(2, level - 1))
                Array.Copy(baseline, smoothed, n)
                BoxBlur(smoothed, w, h, radius)
                ' Was die Glaettung wegnimmt, ist der Anteil DIESER Stufe.
                ' Elementweise und damit zeilenunabhängig - siehe Hinweis in BoxBlur.
                Dim sStep = s
                ForEachRow(w, h,
                    Sub(j)
                        Dim row = j * w
                        For i = 0 To w - 1
                            Dim k = row + i
                            result(k) += Shrink(baseline(k) - smoothed(k), sStep)
                        Next
                    End Sub)
                Array.Copy(smoothed, baseline, n)
                s *= growth
            Next

            ' Der Rest ist der grobe Bildaufbau - der bleibt unangetastet.
            ForEachRow(w, h,
                Sub(j)
                    Dim row = j * w
                    For i = 0 To w - 1
                        Dim k = row + i
                        channel(k) = result(k) + baseline(k)
                    Next
                End Sub)
        End Sub

        ''' <summary>Die Schrumpfkennlinie. Unterhalb der Schwelle null, darueber wird nur ein mit
        ''' dem Betrag FALLENDER Anteil abgezogen - ein grosser Ausschlag bleibt damit praktisch
        ''' erhalten. Ein glattes Abziehen der Schwelle wuerde jede Kante um denselben Betrag
        ''' abschwaechen.</summary>
        Private Shared Function Shrink(x As Single, schwelle As Single) As Single
            Dim a = Math.Abs(x)
            If a <= schwelle Then Return 0.0F
            ' Deutlich ueber der Schwelle: UNANGETASTET lassen. Die weiche Kennlinie zieht auch
            ' grossen Ausschlaegen noch etwas ab, und ueber fuenf Stufen summiert sich das - eine
            ' harte Kante fiel so von 120 auf 41, also mehr als um die Haelfte. Was so weit ueber
            ' der Schwelle liegt, ist kein Rauschen mehr, sondern das Motiv.
            ' Der Uebergangsbereich ist BEWUSST schmal. Er wird ueber alle Stufen aufsummiert: an
            ' einer harten Kante liegt der Ausschlag auf den mittleren Stufen genau in diesem Band,
            ' und ein breiter Bereich hat die Kante von 120 auf 43 Stufen fallen lassen - am
            ' sauberen Bild genauso wie am verrauschten. Das war kein Entrauschen mehr.
            If a >= schwelle * 1.5F Then Return x
            Dim soft = CSng(x - schwelle * schwelle / x)
            Dim t = (a - schwelle) / (schwelle * 0.5F)
            Return soft * (1.0F - t) + x * t
        End Function

        ''' <summary>Kastenunschaerfe, zweimal getrennt - waagerecht, dann senkrecht. Ueber laufende
        ''' Summen, damit die Kosten NICHT mit dem Radius wachsen: auf den groben Stufen ist der
        ''' Radius 32, und eine gewoehnliche Faltung waere dort unbezahlbar.</summary>
        Private Shared Sub BoxBlur(field As Single(), w As Integer, h As Integer, radius As Integer)
            If radius < 1 Then Return
            Dim intermediate(w * h - 1) As Single
            Dim window = radius * 2 + 1

            ' Beide Durchgänge laufen zeilen- bzw. spaltenWEISE und jeder schreibt nur in seine eigene
            ' Zeile bzw. Spalte - die laufende Summe ist je Durchlauf lokal. Damit ist das Ergebnis
            ' unabhängig von der Thread-Aufteilung bitgleich zum seriellen Lauf.
            ForEachRow(w, h,
                Sub(j)
                    Dim row = j * w
                    Dim sum As Single = 0
                    For i = -radius To radius
                        sum += field(row + Math.Max(0, Math.Min(w - 1, i)))
                    Next
                    For i = 0 To w - 1
                        intermediate(row + i) = sum / window
                        Dim leaving = Math.Max(0, Math.Min(w - 1, i - radius))
                        Dim entering = Math.Max(0, Math.Min(w - 1, i + radius + 1))
                        sum += field(row + entering) - field(row + leaving)
                    Next
                End Sub)

            ' Der senkrechte Durchgang läuft über SPALTEN. ForEachRow iteriert über den zweiten
            ' Parameter, deshalb stehen h und w hier vertauscht - die Lastschwelle bleibt dieselbe.
            ForEachRow(h, w,
                Sub(i)
                    Dim sum As Single = 0
                    For j = -radius To radius
                        sum += intermediate(Math.Max(0, Math.Min(h - 1, j)) * w + i)
                    Next
                    For j = 0 To h - 1
                        field(j * w + i) = sum / window
                        Dim leaving = Math.Max(0, Math.Min(h - 1, j - radius))
                        Dim entering = Math.Max(0, Math.Min(h - 1, j + radius + 1))
                        sum += intermediate(entering * w + i) - intermediate(leaving * w + i)
                    Next
                End Sub)
        End Sub

        Private Shared Function KlemmeByte(v As Single) As Byte
            If Single.IsNaN(v) Then Return 0
            Return CByte(Math.Max(0, Math.Min(255, CInt(Math.Round(v)))))
        End Function

        ''' <summary>Wendet lokale Korrekturen in Ebenenreihenfolge an. Eine fehlende oder beschädigte
        ''' Maske bewirkt absichtlich gar nichts; sie darf nie zu einer globalen Korrektur werden.</summary>
        ''' <param name="onlyStackedAboveId">Nothing = nur die Korrekturen des BASISBILDS (ohne
        ''' Einsortierung in den Objektstapel). Sonst genau die Korrekturen, die über dem Objekt mit
        ''' dieser Id liegen - sie wirken damit auf Basis UND die bereits gezeichneten Objekte.</param>
        Private Shared Function ApplyMaskedAdjustmentLayers(source As SKBitmap, adj As ImageAdjustments,
                                                             pipelineInputWidth As Integer,
                                                             pipelineInputHeight As Integer,
                                                             Optional onlyStackedAboveId As String = Nothing) As SKBitmap
            Dim owned = False
            Return TakeOwnership(ApplyMaskedAdjustmentLayersCore(source, adj, pipelineInputWidth,
                                                                 pipelineInputHeight, onlyStackedAboveId, owned), owned)
        End Function

        ''' <summary>Der Kern der Korrekturebenen. <paramref name="owned"/> wandert wie in
        ''' <see cref="ApplyPixelAdjustmentStagesCore"/> durch: ohne sichtbare Korrektur - der Regelfall -
        ''' fällt hier gar keine Kopie mehr an.</summary>
        ''' Das Objekt mit dieser Kennung, oder Nothing.
        Private Shared Function FindAnnotationById(adj As ImageAdjustments, id As String) As ImageAnnotation
            If adj Is Nothing OrElse adj.Annotations Is Nothing OrElse String.IsNullOrEmpty(id) Then Return Nothing
            For Each a In adj.Annotations
                If a IsNot Nothing AndAlso String.Equals(a.Id, id, StringComparison.Ordinal) Then Return a
            Next
            Return Nothing
        End Function

        ''' <summary>Multipliziert eine Alpha8-Maske Punkt fuer Punkt mit einer Deckung (ein Byte je
        ''' Punkt, gleiche Maße). Damit wird aus "wo die Maske gilt" ein "wo die Maske UND die Ebene
        ''' darunter gelten".</summary>
        Private Shared Sub MultiplyMaskByCoverage(mask As SKBitmap, coverage As Byte())
            If mask Is Nothing OrElse coverage Is Nothing Then Return
            If mask.ColorType <> SKColorType.Alpha8 Then Return
            Dim w = mask.Width, h = mask.Height
            If coverage.Length < w * h Then Return
            Dim stride = mask.RowBytes
            Dim buffer = New Byte(stride * h - 1) {}
            Marshal.Copy(mask.GetPixels(), buffer, 0, buffer.Length)
            For y = 0 To h - 1
                Dim row = y * stride, cov = y * w
                For x = 0 To w - 1
                    Dim m = CInt(buffer(row + x))
                    If m = 0 Then Continue For
                    buffer(row + x) = CByte((m * CInt(coverage(cov + x)) + 127) \ 255)
                Next
            Next
            Marshal.Copy(buffer, 0, mask.GetPixels(), buffer.Length)
        End Sub

        ' --- Protokollebene: das Ursprungsbild (GitHub #106) ---------------------------------------

        ''' <summary>Je Renderquelle ihr Ursprungsbild, wenn es nicht die Quelle selbst ist: im Editor das
        ''' Bild ohne eingebackene Retusche (die Vorher-Seite), beim .fpx das Basisbild des Bündels.
        ''' Schwache Verweise: die Eintraege verschwinden mit ihrer Quelle, niemand muss aufraeumen.
        ''' Ohne Eintrag ist die Quelle selbst das Ursprungsbild; so ist es bei JPEG, PNG und RAW mit
        ''' Begleitdatei immer, denn eingebackene Bildpunkte kann eine Begleitdatei nicht tragen.</summary>
        Private Shared ReadOnly _restoreOrigins As New System.Runtime.CompilerServices.ConditionalWeakTable(Of SKBitmap, SKBitmap)()
        Private Shared _restoreOriginGeneration As Long

        ''' <summary>Legt fest, welches Ursprungsbild eine Protokollebene zur Renderquelle
        ''' <paramref name="source"/> einmischt. Gleiche Maße wie die Quelle, gleicher Raum (SourceSpace);
        ''' sonst wird es nicht benutzt. Nothing nimmt die Zuordnung zurueck.</summary>
        Public Shared Sub RegisterRestoreOrigin(source As SKBitmap, origin As SKBitmap)
            If source Is Nothing Then Return
            If ReferenceEquals(origin, source) Then origin = Nothing
            SyncLock _restoreOrigins
                ' Gleichbleibend: dieselbe Zuordnung noch einmal einzutragen aendert nichts, auch nicht
                ' den Schluessel. Der Editor traegt bei jedem Render ein; zaehlte das hoch, fiele der
                ' Basis-Zwischenspeicher bei jedem Bild durch.
                Dim existing As SKBitmap = Nothing
                Dim had = _restoreOrigins.TryGetValue(source, existing)
                If (had AndAlso ReferenceEquals(existing, origin)) OrElse (Not had AndAlso origin Is Nothing) Then Return
                _restoreOrigins.Remove(source)
                If origin IsNot Nothing Then _restoreOrigins.Add(source, origin)
            End SyncLock
            Interlocked.Increment(_restoreOriginGeneration)
        End Sub

        ''' <summary>Das Ursprungsbild zu einer Quelle: das eingetragene, wenn es zu ihr passt, sonst die
        ''' Quelle selbst.</summary>
        Friend Shared Function RestoreOriginFor(source As SKBitmap) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim origin As SKBitmap = Nothing
            SyncLock _restoreOrigins
                If Not _restoreOrigins.TryGetValue(source, origin) Then origin = Nothing
            End SyncLock
            If origin Is Nothing OrElse origin.Handle = IntPtr.Zero OrElse
               origin.Width <> source.Width OrElse origin.Height <> source.Height Then Return source
            Return origin
        End Function

        ''' <summary>Der Anteil des Ursprungsbilds am Basisschluessel: nur wenn eine Protokollebene
        ''' wirkt, dann die Zahl der Eintragungen. Eine neue Zuordnung zu derselben Quelle ergibt so
        ''' einen neuen Schluessel, statt das alte Ergebnis aus dem Zwischenspeicher zu holen.</summary>
        Private Shared Function RestoreOriginKeyPart(adj As ImageAdjustments) As String
            If Not HasVisibleRestoreLayer(adj) Then Return "-"
            Return "o" & Interlocked.Read(_restoreOriginGeneration).ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        Friend Shared Function HasVisibleRestoreLayer(adj As ImageAdjustments) As Boolean
            If adj Is Nothing OrElse adj.MaskedAdjustmentLayers Is Nothing Then Return False
            For Each layer In adj.MaskedAdjustmentLayers
                If layer IsNot Nothing AndAlso layer.RestoresOriginal AndAlso
                   String.IsNullOrEmpty(layer.StackAboveAnnotationId) AndAlso
                   adj.IsMaskedLayerRenderVisible(layer) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Das Ursprungsbild durch dieselbe Geometrie wie das Foto, ohne jeden Regler: genau
        ''' der Stand, den die Pixelkette sonst als Eingang bekommt, nur aus dem Ursprung statt aus dem
        ''' Arbeitsbild. Nothing, wenn er nicht zu den Maßen des Zwischenstands passt.</summary>
        Private Shared Function BuildRestoreBaseline(geometrySource As SKBitmap, adj As ImageAdjustments,
                                                     target As SKBitmap) As SKBitmap
            Dim origin = RestoreOriginFor(geometrySource)
            If origin Is Nothing Then Return Nothing
            Dim result As SKBitmap = origin
            Dim resultOwned = False
            ' Derselbe Eingang wie in ProcessBitmapBaseBeforeMaskedLayers: auch der Farbsaum.
            result = ApplyDefringeStageOwned(result, adj, resultOwned)
            result = ApplyGeometryPipelineOwned(result, adj, resultOwned)
            result = ReplaceBitmapOwned(result, ApplyDocumentBackground(result, adj), resultOwned)
            If result.Width <> target.Width OrElse result.Height <> target.Height Then
                If resultOwned Then result.Dispose()
                Return Nothing
            End If
            If result.ColorType <> target.ColorType Then
                Dim converted = result.Copy(target.ColorType)
                If resultOwned Then result.Dispose()
                Return converted
            End If
            Return If(resultOwned, result, CloneBitmap(result))
        End Function

        Private Shared Function ApplyMaskedAdjustmentLayersCore(source As SKBitmap, adj As ImageAdjustments,
                                                                pipelineInputWidth As Integer,
                                                                pipelineInputHeight As Integer,
                                                                onlyStackedAboveId As String,
                                                                ByRef owned As Boolean,
                                                                Optional geometrySource As SKBitmap = Nothing) As SKBitmap
            Dim processed = source
            If adj Is Nothing OrElse adj.MaskedAdjustmentLayers Is Nothing OrElse adj.Masks Is Nothing Then Return processed

            Dim masksById = adj.Masks.Where(Function(m) m IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(m.Id)).
                                     GroupBy(Function(m) m.Id, StringComparer.Ordinal).
                                     ToDictionary(Function(g) g.Key, Function(g) g.First(), StringComparer.Ordinal)
            ' Ebenen mit DERSELBEN Anpassung wirken GEMEINSAM, nicht nacheinander. Sonst trifft die
            ' Anpassung jeden Pixel, den zwei Masken gemeinsam abdecken, zweimal - wer eine Gruppe
            ' oder eine Mehrfachauswahl von Maskenebenen anpasst, bekommt in der Ueberschneidung die
            ' doppelte Wirkung. Zusammengefasst wird ueber den Fingerabdruck der Pixelwerte: das ist
            ' genau das, was eine gemeinsame Anpassung hinterlaesst, und es bleibt nach dem Abwaehlen
            ' und nach dem Neuladen gleich (eine Mehrfachauswahl selbst ist fluechtig und stuende
            ' beim naechsten Oeffnen nicht mehr zur Verfuegung).
            ' Bei DISJUNKTEN Masken aendert das Zusammenfassen nichts - jeder Pixel wird ohnehin nur
            ' einmal getroffen -, es greift also genau dort, wo sich etwas ueberschneidet.
            ' Zusammengefasst wird nur INNERHALB EINER GRUPPE. Gleiche Werte allein reichen NICHT:
            ' mehrere Korrekturen duerfen dieselbe Maske mit verschiedenen Deckkraeften tragen und
            ' sollen sich dann ausdruecklich aufaddieren (eigene Pruefung). Die Gruppe ist die
            ' ausdrueckliche Aussage "das gehoert zusammen" - und sie ueberlebt das Abwaehlen und
            ' das Neuladen, anders als eine Mehrfachauswahl.
            Dim gemeinsam = adj.MaskedAdjustmentLayers.
                Where(Function(l) l IsNot Nothing AndAlso Not String.IsNullOrEmpty(l.GroupId) AndAlso
                                  l.Adjustments IsNot Nothing AndAlso l.Adjustments.HasPixelAdjustments()).
                GroupBy(Function(l) l.GroupId & "|" & PixelAdjustmentsFingerprint(l.Adjustments), StringComparer.Ordinal).
                Where(Function(g) g.Count() > 1).
                ToDictionary(Function(g) g.Key, Function(g) g.ToList(), StringComparer.Ordinal)
            Dim erledigt As New HashSet(Of String)(StringComparer.Ordinal)

            ' Ebenen, die nur aus der Punktkette bestehen, laufen nacheinander in EINER Sitzung auf
            ' der Karte (LayerOnGpu); das Bild geht einmal hinauf und einmal zurueck. Alles andere
            ' rechnet der Prozessor, nachdem das Bild zurueckgeholt ist. Die Masken der Ebenen auf der
            ' Karte bleiben bis dahin liegen: scheitert das Zurueckholen, rechnet BringDetailSessionHome
            ' die Ebenen mit ihnen auf dem Prozessor nach.
            Dim session As GpuDetailSession = Nothing
            Dim sessionTried = False
            Dim heldMasks As New List(Of SKBitmap)()
            ' Ob das Bild unter den Ebenen deckend ist (fuer ihre oertliche Basis auf der Karte),
            ' einmal je Bitmap; die Ebenen auf der Karte aendern Alpha nicht.
            Dim opacity As New LayerOpacityMemo()
            Dim restoreBaseline As SKBitmap = Nothing
            Dim restoreBaselineTried = False
            Try
            For Each layer In adj.MaskedAdjustmentLayers
                If Not adj.IsMaskedLayerRenderVisible(layer) Then Continue For
                Dim stackedAbove = If(layer.StackAboveAnnotationId, "")
                If onlyStackedAboveId Is Nothing Then
                    If stackedAbove.Length > 0 Then Continue For          ' liegt im Objektstapel
                ElseIf Not String.Equals(stackedAbove, onlyStackedAboveId, StringComparison.Ordinal) Then
                    Continue For
                End If

                ' PROTOKOLLEBENE: unter ihrer Maske das Ursprungsbild durch dieselbe Geometrie, an
                ' ihrer Stelle im Stapel; alles unter ihr ist dort zurueckgenommen, alles ueber ihr
                ' wirkt weiter. Nur im Basisbild: im Objektstapel fehlt die Quelle, und ein Ursprung
                ' unter Objekten waere eine Frage, die niemand gestellt hat.
                If layer.RestoresOriginal Then
                    If onlyStackedAboveId IsNot Nothing OrElse geometrySource Is Nothing Then Continue For
                    Dim restoreMaskData As ImageMask = Nothing
                    If Not masksById.TryGetValue(If(layer.MaskId, ""), restoreMaskData) Then Continue For
                    If Not restoreBaselineTried Then
                        restoreBaselineTried = True
                        Dim target = processed
                        restoreBaseline = PerformanceTraceService.Measure("Layers: restore baseline",
                                                                          Function() BuildRestoreBaseline(geometrySource, adj, target))
                    End If
                    If restoreBaseline Is Nothing Then Continue For
                    ' Der neueste Stand muss im Speicher sein, nicht auf der Karte.
                    If session IsNot Nothing AndAlso session.OnGpu Then processed = BringDetailSessionHome(session, processed, owned)
                    Dim restoreTarget = processed
                    Using restoreMask = BuildLayerMaskForOutput(restoreMaskData, adj, pipelineInputWidth, pipelineInputHeight,
                                                                restoreTarget.Width, restoreTarget.Height, layer.Opacity, Nothing,
                                                                restoreTarget)
                        If restoreMask Is Nothing Then Continue For
                        Dim baselineForMix = restoreBaseline
                        Dim restored = PerformanceTraceService.Measure("Layers: restore original",
                                                           Function() CompositeSelectionScoped(restoreTarget, baselineForMix, restoreMask))
                        ' Mit tiefem Bild (Ausgabe in 16 Bit) dieselbe Mischung fuer die Begleiter;
                        ' traegt das Ursprungsbild keines, endet das tiefe Bild hier.
                        AttachSelectionScopedDeep(restored, restoreTarget, baselineForMix, restoreMask)
                        processed = ReplaceBitmapOwned(processed, restored, owned)
                    End Using
                    Continue For
                End If

                Dim hasAdj = layer.Adjustments IsNot Nothing AndAlso layer.Adjustments.HasPixelAdjustments()
                Dim hasFill = layer.HasFill()
                ' Eine Kontur gibt es nur an einer AUSWAHL-Ebene; an einer Maskenebene stuft das Weiss
                ' der Maske die Anpassung ab und waere keine Linie.
                Dim hasStroke = layer.HasStroke() AndAlso Not layer.IsMaskLayer
                ' Schatten und Glühen ebenso nur an einer AUSWAHL-Ebene.
                Dim hasEffects = layer.HasEffects() AndAlso Not layer.IsMaskLayer
                ' Auch Ebenen OHNE Pixel-Anpassung verarbeiten, wenn sie eine deklarative Füllung oder
                ' Kontur tragen (sichtbare Auswahl-Füllung bzw. Masken-Abstufung, Linie an der Kante).
                If Not hasAdj AndAlso Not hasFill AndAlso Not hasStroke AndAlso Not hasEffects Then Continue For
                Dim maskData As ImageMask = Nothing
                If Not masksById.TryGetValue(If(layer.MaskId, ""), maskData) Then Continue For

                ' Rolle der Füllung nach Zweck, nicht nur nach Ebenenart: Eine Füllung, die MIT einer
                ' Anpassung auf derselben Ebene liegt, existiert, um diese Anpassung ABZUSTUFEN (Luminanz →
                ' Maskenstärke) - egal ob Masken- oder Auswahl-Ebene. Eine Füllung OHNE Anpassung ist reine
                ' sichtbare Farb-/Verlaufsfläche. (Geometrische Auswahlen kommen als IsMaskLayer=False; ohne
                ' diese hasAdj-Weiche stufte eine Verlaufsfüllung die Anpassung dort nie ab.)
                Dim modulateFill = hasFill AndAlso (layer.IsMaskLayer OrElse hasAdj)
                ' DIE MASKE AUF DER KARTE (ImageProcessorGpuGeometry.vb): eine Ebene nur mit Anpassung,
                ' ohne gemeinsame Anpassung einer Gruppe und ausserhalb des Objektstapels, deren Maske
                ' durch eine Geometrie geht, die ganz auf die Karte passt. Dann bildet die Karte die
                ' Maske ab, statt dass der Prozessor sie durch die Geometrie zeichnet.
                If hasAdj AndAlso Not hasFill AndAlso Not hasStroke AndAlso Not hasEffects AndAlso onlyStackedAboveId Is Nothing AndAlso
                   (String.IsNullOrEmpty(layer.GroupId) OrElse
                    Not gemeinsam.ContainsKey(layer.GroupId & "|" & PixelAdjustmentsFingerprint(layer.Adjustments))) Then
                    If TryLayerWithGpuMask(layer, maskData, adj, pipelineInputWidth, pipelineInputHeight,
                                           processed, session, sessionTried, opacity) Then Continue For
                End If
                ' KANTE VERFEINERN liest das Bild unter der Ebene (BuildLayerMaskForOutput). Liegt der
                ' neueste Stand dafuer auf der Karte, erst zurueckholen - sonst fuehrte ein veraltetes
                ' Bild die Kante.
                If maskData.EdgeRefineRadius > 0 AndAlso session IsNot Nothing AndAlso session.OnGpu Then
                    processed = BringDetailSessionHome(session, processed, owned)
                End If
                Dim maskSource = processed
                Using mask = PerformanceTraceService.Measure("Layers: build mask",
                                                             Function() BuildLayerMaskForOutput(maskData, adj, pipelineInputWidth, pipelineInputHeight,
                                                                                                maskSource.Width, maskSource.Height, layer.Opacity,
                                                                                                If(modulateFill, layer, Nothing), maskSource))
                    If mask Is Nothing Then Continue For
                    ' SCHNITTMASKE: die Korrektur gilt nur, wo das Objekt deckt, ueber dem sie
                    ' einsortiert ist. Die Deckung kommt aus derselben Quelle wie die Schnittmaske
                    ' eines Objekts (BuildClipBaseCoverage) - zwei Wege dahin liefen auseinander.
                    ' Ohne Anker gibt es keine Ebene darunter, dann bleibt der Schalter wirkungslos;
                    ' dieselbe Entscheidung wie am Objekt, wo eine fehlende Basis den Schalter
                    ' verpuffen laesst, statt die Ebene verschwinden zu lassen.
                    If layer.ClipToLayerBelow AndAlso stackedAbove.Length > 0 Then
                        Dim clipBase = FindAnnotationById(adj, stackedAbove)
                        If clipBase IsNot Nothing AndAlso adj.IsAnnotationRenderVisible(clipBase) Then
                            Dim clip = BuildClipBaseCoverage(adj, clipBase, pipelineInputWidth, pipelineInputHeight,
                                                             0, 0, processed.Width, processed.Height)
                            If clip IsNot Nothing Then MultiplyMaskByCoverage(mask, clip)
                        End If
                    End If
                    If hasAdj Then
                        ' Teilt diese Ebene ihre Anpassung mit anderen, wird EINMAL ueber die
                        ' Vereinigung aller ihrer Masken angewendet - an der Stelle der ERSTEN
                        ' Ebene der Gruppe, damit die Reihenfolge gegenueber anderen Korrekturen
                        ' erhalten bleibt.
                        Dim key = If(layer.GroupId, "") & "|" & PixelAdjustmentsFingerprint(layer.Adjustments)
                        Dim geschwister As List(Of MaskedAdjustmentLayer) = Nothing
                        If gemeinsam.TryGetValue(key, geschwister) Then
                            If erledigt.Contains(key) Then Continue For
                            erledigt.Add(key)
                        End If
                        Dim effectMask = mask
                        Dim eigene As SKBitmap = Nothing
                        Try
                            If geschwister IsNot Nothing Then
                                eigene = MergeEffectMasks(geschwister, layer, mask, adj, masksById,
                                                             pipelineInputWidth, pipelineInputHeight,
                                                             processed.Width, processed.Height, onlyStackedAboveId,
                                                             maskSource)
                                If eigene IsNot Nothing Then effectMask = eigene
                            End If
                            ' NUR IM MASKENRECHTECK rechnen, wo das geht. Die Kette lief hier je
                            ' Ebene ueber das GANZE Bild und schnitt erst danach zu; gemessen sind
                            ' das bei 45 MP rund 100 ms je Ebene mit zwei Punktreglern. Die
                            ' Bedingungen dafuer stehen an LayerAdjustmentsAreCropSafe und
                            ' TryGetMaskScopeRect, beide gegen Messungen gesetzt.
                            ' Der Ausschnittweg schreibt DIREKT in processed und setzt deshalb
                            ' Besitz voraus - ohne ihn gehoert das Bild dem Aufrufer, und eine
                            ' Kopie waere genau die Vollkopie, die der Weg vermeiden soll.
                            Dim layerPixelAdjustments = PrepareLayerPixelAdjustments(layer, adj)

                            ' Erst die Karte, wenn die Ebene nur aus der Punktkette besteht und nichts
                            ' danach den Prozessor-Stand braucht.
                            Dim ranOnGpu = False
                            If Not hasStroke AndAlso Not hasEffects Then
                                If Not sessionTried Then
                                    Dim sessionSource = processed
                                    ' Mit tiefem Bild keine Sitzung auf der Karte: ein Bild, das oben
                                    ' liegt, haette seinen Begleiter nicht bei sich.
                                    If DeepOf(sessionSource) Is Nothing Then
                                        session = PerformanceTraceService.Measure("Layers: start the GPU session",
                                                                                  Function() GpuDetailSession.TryCreate(sessionSource, forLayers:=True))
                                    End If
                                    sessionTried = True
                                End If
                                If session IsNot Nothing Then
                                    ' Lichter, Tiefen und Weiss messen das Bild selbst; liegt der
                                    ' neueste Stand auf der Karte, erst zurueckholen.
                                    If layerPixelAdjustments.ReadsImageStatistics() AndAlso session.OnGpu Then
                                        processed = BringDetailSessionHome(session, processed, owned)
                                    End If
                                    Dim measuredImage = processed
                                    Dim chain = PerformanceTraceService.Measure("Pixel: build the point chain",
                                                                                Function() BuildPointOpChain(layerPixelAdjustments, measuredImage, Nothing))
                                    ' Oertliche Lichter und Tiefen und der Restore der Tonstufe in
                                    ' Fassung 1 lesen eine Basis aus dem ganzen Bild unter der Ebene;
                                    ' die Karte baut sie selbst, wenn das Bild deckend ist.
                                    Dim localPlan As LayerLocalBasePlan = Nothing
                                    If ChainNeedsLocalBase(chain) AndAlso Not chain.IsIdentity Then
                                        localPlan = PlanLayerLocalBaseFor(chain, processed, session, owned, opacity)
                                    End If
                                    If LayerRunsAsGpuStage(layerPixelAdjustments, chain, processed, localPlan) Then
                                        Dim held As SKBitmap = Nothing
                                        Dim maskCopy As SKImage = Nothing
                                        PerformanceTraceService.Measure("Layers: copy the mask for the GPU",
                                            Sub()
                                                ' Nicht SKBitmap.Copy: das kostete bei 2048 Punkten
                                                ' 23 ms je Maske, ReadPixels ist eine Speicherkopie.
                                                held = New SKBitmap(effectMask.Info)
                                                Using pixmap = effectMask.PeekPixels()
                                                    If pixmap Is Nothing OrElse
                                                       Not pixmap.ReadPixels(held.Info, held.GetPixels(), held.RowBytes, 0, 0) Then
                                                        held.Dispose()
                                                        held = Nothing
                                                        Return
                                                    End If
                                                End Using
                                                held.NotifyPixelsChanged()
                                                maskCopy = SKImage.FromPixelCopy(effectMask.Info, effectMask.GetPixels(), effectMask.RowBytes)
                                            End Sub)
                                        If held IsNot Nothing AndAlso maskCopy IsNot Nothing Then
                                            Dim current = processed
                                            ranOnGpu = PerformanceTraceService.Measure("Layers: layer on the GPU",
                                                                                       Function() session.TryApply(current, LayerOnGpu(chain, maskCopy, localPlan)))
                                        End If
                                        If ranOnGpu Then
                                            heldMasks.Add(held)
                                            Dim cpuAdjustments = layerPixelAdjustments
                                            session.PendingOnGpu.Add(("Layers: layer",
                                                Function(input As SKBitmap) As SKBitmap
                                                    Using adjustedOnCpu = ApplyPixelAdjustmentStages(input, cpuAdjustments)
                                                        Return CompositeSelectionScoped(input, adjustedOnCpu, held)
                                                    End Using
                                                End Function))
                                        Else
                                            held?.Dispose()
                                            NoteGpuFallback("Korrekturebene: Lauf auf der Grafikkarte gescheitert, rechnet auf dem Prozessor")
                                        End If
                                    End If
                                End If
                            End If

                            If Not ranOnGpu Then
                            processed = BringDetailSessionHome(session, processed, owned)
                            Dim scopeRect As SKRectI? = Nothing
                            ' Der Weg im Rechteck aendert processed AN ORT UND STELLE. Mit tiefem Bild
                            ' bliebe dessen Begleiter dabei veraltet haengen, deshalb dann der ganze Weg.
                            ' Ebenso mit Transparenz in der Fassung 1 der Raender (TransparentEdgeModel): das
                            ' Auffuellen liest ueber den Rand des Rechtecks hinaus.
                            If owned AndAlso DeepOf(processed) Is Nothing AndAlso LayerAdjustmentsAreCropSafe(layerPixelAdjustments) AndAlso
                               (Not layerPixelAdjustments.UsesTransparentEdgeModel1() OrElse IsFullyOpaque(processed)) Then
                                scopeRect = TryGetMaskScopeRect(effectMask, processed.Width, processed.Height)
                            End If

                            If scopeRect.HasValue AndAlso
                               ApplyLayerAdjustmentsInRect(processed, effectMask, layerPixelAdjustments, scopeRect.Value) Then
                                ' Fertig: processed traegt die Korrektur bereits.
                            Else
                                Dim layerInput = processed
                                Dim layerScale = StructureScaleFor(pipelineInputWidth, pipelineInputHeight, adj)
                                Using adjusted = PerformanceTraceService.Measure("Layers: chain of the layer",
                                                                                 Function() ApplyPixelAdjustmentStagesAtScale(layerInput, layerPixelAdjustments, layerScale))
                                    Dim blended = PerformanceTraceService.Measure("Layers: blend through the mask",
                                                                                  Function() CompositeSelectionScoped(layerInput, adjusted, effectMask))
                                    ' Die Kette der Ebene hat das tiefe Bild mitgerechnet; gemischt wird
                                    ' es mit derselben Maske. Der Begleiter des Zwischenbilds geht mit ihm.
                                    AttachSelectionScopedDeep(blended, layerInput, adjusted, effectMask)
                                    DropDeep(adjusted)
                                    processed = ReplaceBitmapOwned(processed, blended, owned)
                                End Using
                            End If
                            End If
                        Finally
                            eigene?.Dispose()
                        End Try
                    End If
                    ' Alles ab hier rechnet der Prozessor: liegt der neueste Stand auf der Karte,
                    ' zuerst zurueckholen.
                    If hasEffects OrElse (hasFill AndAlso Not layer.IsMaskLayer AndAlso Not hasAdj) OrElse hasStroke Then
                        processed = BringDetailSessionHome(session, processed, owned)
                    End If
                    ' Schatten und Glühen liegen UNTER Füllung und Kontur, wie an einem Objekt.
                    If hasEffects AndAlso processed IsNot Nothing Then
                        ' Effekte, Fuellung und Kontur zeichnen ueber Skia auf eine Kopie des Bildes;
                        ' mit tiefem Bild laeuft dieselbe Stufe darauf mit (RunStepWithDeep).
                        Dim withEffects = RunStepWithDeep(processed, Function(b) CompositeLayerEffects(b, mask, layer))
                        If withEffects IsNot Nothing Then processed = ReplaceBitmapOwned(processed, withEffects, owned)
                    End If
                    ' Sichtbare Füllung nur, wenn die Füllung NICHT bereits eine Anpassung abstuft.
                    If hasFill AndAlso Not layer.IsMaskLayer AndAlso Not hasAdj Then
                        Dim filled = RunStepWithDeep(processed, Function(b) CompositeVisibleFill(b, mask, layer))
                        If filled IsNot Nothing Then processed = ReplaceBitmapOwned(processed, filled, owned)
                    End If
                    ' Die Kontur liegt ueber Fuellung und Anpassung. Ihre Breite steht in Punkten der
                    ' Quelle; die Vorschau rechnet auf einer verkleinerten Quelle (pipelineInput).
                    If hasStroke Then
                        Dim strokeScale = If(adj.SourceWidthPixels > 0, pipelineInputWidth / CSng(adj.SourceWidthPixels), 1.0F)
                        If processed IsNot Nothing Then
                            Dim stroked = RunStepWithDeep(processed, Function(b) CompositeVisibleStroke(b, mask, layer, strokeScale))
                            If stroked IsNot Nothing Then processed = ReplaceBitmapOwned(processed, stroked, owned)
                        End If
                    End If
                End Using
            Next
            processed = BringDetailSessionHome(session, processed, owned)
            Finally
                session?.Dispose()
                For Each held In heldMasks
                    held.Dispose()
                Next
                restoreBaseline?.Dispose()
            End Try
            Return processed
        End Function

        ''' <summary>Die Anpassung einer Korrekturebene so, wie sie gerechnet wird: nur die
        ''' Bildregler, mit den Fassungen und der Herkunft des Bildes darunter. An einer Stelle, damit
        ''' die Kette der Ebenen und die Anzeige im Reglerzug (ImageProcessorGpuDisplay.vb) dieselbe
        ''' Ebene rechnen.</summary>
        Friend Shared Function PrepareLayerPixelAdjustments(layer As MaskedAdjustmentLayer, adj As ImageAdjustments) As ImageAdjustments
            Dim layerPixelAdjustments = layer.Adjustments.ExtractPixelAdjustments()
            ' Die Ebene rechnet mit den Fassungen des Bildes, nicht mit ihren eigenen
            ' (ImageAdjustments.AdoptImageRecipeVersions): hier und nur hier, damit
            ' gleich ist, auf welchem Weg sie entstand.
            ' Dazu der Drehpunkt des Kontrasts aus dem Decode: in Fassung 1 dreht der
            ' Kontrast der Ebene um denselben Punkt wie der des Bildes, und wie dort nur
            ' bei einer Quelle aus der RAW-Stufe (ImageAdjustments.UsesContrastPivot).
            If ImageAdjustments.LayersFollowImageRecipeVersions Then
                layerPixelAdjustments.AdoptImageRecipeVersions(adj)
                layerPixelAdjustments.ContrastPivotInSource = adj.ContrastPivotInSource
            End If
            ' Die Ebene wirkt auf dieselben Bildpunkte wie das Bild darunter, also mit
            ' dessen Herkunft (ImageAdjustments.SourceFromRawStage); ein Filmnegativ
            ' darunter hat kein verschobenes Knie.
            layerPixelAdjustments.SourceFromRawStage = adj.BoostsLuminanceDetail()
            ' Die Belichtung einer Ebene rechnet in der Fassung 0 (ImageAdjustments.
            ' ExposureShapeVersion): die Fassung 1 ist nur fuer das Bild selbst gemessen.
            layerPixelAdjustments.ExposureShapeVersion = 0
            ' Ueber einem Filmnegativ rechnet die Saettigung wie im Bild mit der Farbmatrix
            ' (ImageAdjustments.UsesSaturationBeforeCurve); die Ebene selbst traegt die Umkehr nicht.
            If adj.NegativeEnabled Then layerPixelAdjustments.SaturationVersion = 0
            ' Die Mitteltoene einer Ebene kommen zu denen des Bildes hinzu; die Summe bleibt bei
            ' plus/minus 2 Blenden. Gerechnet wird die Ebene mit dem Teil, der darin noch Platz hat.
            ' Gespeichert bleibt ihr eigener Wert.
            If layerPixelAdjustments.Midtones <> 0.0 Then
                Dim imageStops = adj.MidtonesStops()
                Dim total = Math.Max(-ImageAdjustments.MidtonesLimitStops,
                                     Math.Min(ImageAdjustments.MidtonesLimitStops, imageStops + layerPixelAdjustments.MidtonesStops()))
                layerPixelAdjustments.Midtones = total - imageStops
            End If
            Return layerPixelAdjustments
        End Function

        ''' <summary>Darf diese Korrekturebene als Stufe auf der Karte laufen (LayerOnGpu)? Nur wenn
        ''' sie aus der Punktkette allein besteht: keine raeumliche Stufe (der Ton-Schluessel ist der
        ''' ganze Schluessel, dieselbe Liste wie beim Tone-Cache), kein Farbrauschen, keine
        ''' Lichtquellen, kein Filmnegativ (misst das Bild) und keine Fuehrung des Farbmischers (beide
        ''' brauchen das Bild auf dem Prozessor), und der Shader kann die Kette. Oertliche Tonzonen und
        ''' der Restore aus der Umgebung (ImageAdjustments.ToneRestoreReadsSurround) lesen eine Basis
        ''' aus dem Bild unter der Ebene: sie gehen nur mit <paramref name="localPlan"/>, nach dem die
        ''' Karte diese Basis selbst baut (PlanLayerLocalBase). Alles andere bleibt beim Prozessor.</summary>
        Private Shared Function LayerRunsAsGpuStage(layerAdjustments As ImageAdjustments, chain As PointOpChain,
                                                    source As SKBitmap, localPlan As LayerLocalBasePlan) As Boolean
            If layerAdjustments Is Nothing OrElse chain Is Nothing OrElse chain.IsIdentity Then Return False
            If layerAdjustments.NegativeEnabled OrElse layerAdjustments.ColorNoiseReduction > 0 OrElse
               HasActiveLightSources(layerAdjustments) Then Return False
            If chain.Hsl IsNot Nothing Then Return False
            If ChainNeedsLocalBase(chain) AndAlso localPlan Is Nothing Then Return False
            If Not String.Equals(ComputeToneCacheKey(layerAdjustments), ComputeBaseKeyBeforeMasks(layerAdjustments),
                                 StringComparison.Ordinal) Then Return False
            Dim reason As String = Nothing
            Return CanRunPointOpChainShader(source, chain, reason)
        End Function

        ''' <summary>Schatten und Glühen einer AUSWAHL-Ebene, mit derselben Rechnung wie an einem
        ''' Objekt (DrawSilhouetteEffects): Silhouette ist die Maske, die Objektgröße ihr Rechteck.
        '''
        ''' INNERHALB der Auswahl bleibt das Bild unberührt, Schatten und Glühen wirken nur außen herum
        ''' (wie "Ebene spart Schlagschatten aus"). Sonst läge der versetzte Schatten einer Auswahl ohne
        ''' Füllung sichtbar auf dem Motiv selbst; mit Füllung deckt die ohnehin darüber.</summary>
        Private Shared Function CompositeLayerEffects(processed As SKBitmap, mask As SKBitmap, layer As MaskedAdjustmentLayer) As SKBitmap
            If processed Is Nothing OrElse mask Is Nothing OrElse layer Is Nothing Then Return Nothing
            Dim w = processed.Width, h = processed.Height
            If mask.Width <> w OrElse mask.Height <> h OrElse mask.ColorType <> SKColorType.Alpha8 Then Return Nothing
            Dim maskBytes = New Byte(mask.RowBytes * h - 1) {}
            Marshal.Copy(mask.GetPixels(), maskBytes, 0, maskBytes.Length)
            Dim bounds = NonZeroBounds(maskBytes, mask.RowBytes, w, h)
            If bounds.IsEmpty Then Return Nothing
            Dim rect = New SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)

            ' Ein Objekt mit denselben Werten: DrawSilhouetteEffects liest sie von dort.
            Dim effects = New ImageAnnotation With {
                .ShadowEnabled = layer.ShadowEnabled, .ShadowOffsetXPercent = layer.ShadowOffsetXPercent,
                .ShadowOffsetYPercent = layer.ShadowOffsetYPercent, .ShadowBlur = layer.ShadowBlur,
                .ShadowStrength = layer.ShadowStrength, .ShadowColor = layer.ShadowColor,
                .ShadowSizePercent = layer.ShadowSizePercent, .ShadowRounded = layer.ShadowRounded,
                .ShadowCornerRadiusPercent = layer.ShadowCornerRadiusPercent,
                .GlowEnabled = layer.GlowEnabled, .GlowBlur = layer.GlowBlur, .GlowStrength = layer.GlowStrength,
                .GlowColor = layer.GlowColor,
                .ShadowPlacement = layer.ShadowPlacement, .GlowPlacement = layer.GlowPlacement}

            ' Die Silhouette als deckend weisses RGBA, wie DrawAnnotationEffects sie zeichnet. Ueber das
            ' ganze Bild: Schatten und Glühen reichen über das Rechteck der Maske hinaus, und am
            ' Bildrand werden sie ohnehin abgeschnitten.
            Using silhouette = New SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul)
                Dim stride = silhouette.RowBytes
                Dim rgba = New Byte(stride * h - 1) {}
                Dim maskStride = mask.RowBytes
                ' Jede Zeile schreibt nur ihre eigenen Bytes: auf mehreren Kernen dasselbe Feld.
                ForEachRow(bounds.Width, bounds.Height,
                    Sub(row As Integer)
                        Dim y = bounds.Top + row
                        Dim mRow = y * maskStride, sRow = y * stride
                        For x = bounds.Left To bounds.Right - 1
                            Dim a = maskBytes(mRow + x)
                            If a = 0 Then Continue For
                            Dim o = sRow + x * 4
                            rgba(o) = a : rgba(o + 1) = a : rgba(o + 2) = a : rgba(o + 3) = a
                        Next
                    End Sub)
                Marshal.Copy(rgba, 0, silhouette.GetPixels(), rgba.Length)
                silhouette.NotifyPixelsChanged()

                Dim result = CloneBitmap(processed)
                If Not CompositeLayerEffectsInBands(result, silhouette, rect, effects) Then
                    Using canvas = New SKCanvas(result)
                        canvas.SaveLayer()
                        DrawSilhouetteEffects(canvas, silhouette, 0, 0, w, h, rect, effects, 1.0F)
                        ' Innen ausstanzen: die Auswahl selbst bleibt, wie sie ist.
                        Using knockOut = New SKPaint With {.BlendMode = SKBlendMode.DstOut}
                            DrawBitmapShared(canvas, silhouette, 0, 0, knockOut)
                        End Using
                        canvas.Restore()
                    End Using
                End If
                ' Innen dagegen AUF den Pixeln der Auswahl, auf sie beschnitten.
                If effects.HasInnerEffects() Then
                    Using canvas = New SKCanvas(result)
                        DrawInnerSilhouetteEffects(canvas, silhouette, 0, 0, w, h, rect, effects, 1.0F, target:=result)
                    End Using
                End If
                Return result
            End Using
        End Function

        ''' <summary>Ab so vielen Punkten zeichnet CompositeLayerEffectsInBands auf mehreren Kernen.</summary>
        Private Const BandedEffectsMinPixels As Integer = 262144

        ''' <summary>Zeilen je Band für Glühen, Ausstanzen und Mischen; der Schatten nimmt Bänder von
        ''' mindestens der vierfachen Reichweite seiner Weichzeichnung.</summary>
        Private Const BandedEffectsRows As Integer = 64

        ''' <summary>Dasselbe wie der Weg am Stück in CompositeLayerEffects (SaveLayer, Glühen und
        ''' Schatten, Ausstanzen mit der Silhouette, Restore), aber Band für Band auf mehreren Kernen.
        ''' Skia rechnet jede dieser Zeichnungen auf einem Faden: an 24 MP das Hochziehen des Glühens
        ''' mit Mitchell rund 600 ms, der Weichzeichner des Schattens rund 300 ms, das Ausstanzen samt
        ''' Restore rund 160 ms.
        '''
        ''' Die Ebene ist eine eigene Bitmap im Farbtyp des Bildes, wie die von SaveLayer. Jede Stufe
        ''' zeichnet in Bändern mit Ausschnitt über den Zeilen der Ebene, mit genau der Zeichnung des
        ''' Wegs am Stück (SilhouetteEffects); zwischen den Stufen wartet jede auf alle Bänder, die
        ''' Reihenfolge je Punkt bleibt also Glühen, Schatten, Ausstanzen, Mischen. Das Glühen hat
        ''' keine schräge Kante (das Zielrechteck liegt auf ganzen Punkten), die Weichzeichnung des
        ''' Schattens holt sich ihren Überstand aus der ganzen Quelle selbst. Zuletzt mischt jedes Band
        ''' seine Zeilen der Ebene über das Bild, wie Restore. Bytegleich, Prüfung "Effekte: Schatten
        ''' und Glühen in Bändern bytegleich zum Lauf am Stück".
        '''
        ''' False, wenn der Weg nicht greift (Prüfschalter, kleines Bild, anderer Farbtyp, keine Fläche
        ''' über der Ebene); das Bild ist dann unberührt, und der Aufrufer zeichnet am Stück.</summary>
        Private Shared Function CompositeLayerEffectsInBands(result As SKBitmap, silhouette As SKBitmap, rect As SKRect,
                                                            effects As ImageAnnotation) As Boolean
            If SerialGeometryForChecks OrElse result Is Nothing OrElse silhouette Is Nothing OrElse effects Is Nothing Then Return False
            Dim info = result.Info
            Dim w = info.Width, h = info.Height
            If CLng(w) * h < BandedEffectsMinPixels Then Return False
            If info.ColorType <> SKColorType.Bgra8888 AndAlso info.ColorType <> SKColorType.Rgba8888 AndAlso
               info.ColorType <> SKColorType.Rgba16161616 Then Return False
            If info.AlphaType <> SKAlphaType.Premul AndAlso info.AlphaType <> SKAlphaType.Opaque Then Return False
            If silhouette.Width <> w OrElse silhouette.Height <> h Then Return False
            If result.GetPixels() = IntPtr.Zero Then Return False
            ' Mit 16 Bit nur der Schatten in Bändern, siehe CompositeLayerEffectsInSavedBands.
            If info.ColorType = SKColorType.Rgba16161616 AndAlso effects.GlowEnabled AndAlso
               ImageAnnotation.EffectDrawsOutside(effects.GlowPlacement) Then Return False

            Using plan = SilhouetteEffects.Prepare(silhouette, w, h, rect, effects, 1.0F)
                ' Nichts außen: SaveLayer und Restore um eine leere Ebene lassen das Bild, wie es ist.
                If Not plan.HasGlow AndAlso plan.ShadowSource Is Nothing Then Return True
                If info.ColorType = SKColorType.Rgba16161616 Then
                    Return CompositeLayerEffectsInSavedBands(result, silhouette, plan)
                End If
                Using layer = New SKBitmap(New SKImageInfo(w, h, info.ColorType, SKAlphaType.Premul, info.ColorSpace))
                    If layer.GetPixels() = IntPtr.Zero Then Return False
                    Dim shadowRows = Math.Max(BandedEffectsRows, 4 * plan.ShadowReach)
                    Using silhouetteImage = ShareBitmapPixels(silhouette)
                        Using shadowImage = If(plan.ShadowSource Is Nothing, Nothing, ShareBitmapPixels(plan.ShadowSource))
                            DrawInRowBands(layer, BandedEffectsRows,
                                           Sub(canvas)
                                               canvas.Clear(SKColors.Transparent)
                                               plan.DrawGlow(canvas, 0, 0)
                                           End Sub)
                            If shadowImage IsNot Nothing Then
                                DrawInRowBands(layer, shadowRows, Sub(canvas) plan.DrawShadow(canvas, 0, 0, shadowImage))
                            End If
                            ' Innen ausstanzen: die Auswahl selbst bleibt, wie sie ist.
                            DrawInRowBands(layer, BandedEffectsRows,
                                           Sub(canvas)
                                               Using knockOut = New SKPaint With {.BlendMode = SKBlendMode.DstOut}
                                                   canvas.DrawImage(silhouetteImage, 0, 0, knockOut)
                                               End Using
                                           End Sub)
                        End Using
                    End Using
                    ' Wie Restore: die Ebene ueber das Bild mischen.
                    Using layerImage = ShareBitmapPixels(layer)
                        DrawInRowBands(result, BandedEffectsRows, Sub(canvas) canvas.DrawImage(layerImage, 0, 0))
                    End Using
                End Using
            End Using
            Return True
        End Function

        ''' <summary>Zeichnet <paramref name="draw"/> Band für Band auf <paramref name="target"/>, auf
        ''' mehreren Kernen: je Band eine Fläche über den Punkten der Bitmap, beschnitten auf seine
        ''' <paramref name="rows"/> Zeilen. Kommt eine Fläche nicht zustande, zeichnet das Band danach
        ''' dasselbe über eine Zeichenfläche der Bitmap, nacheinander. Kehrt erst zurück, wenn alle
        ''' Bänder fertig sind; ein Band darf also nur aus Bildern lesen, in die gerade niemand
        ''' schreibt. Voraussetzung für Bytegleichheit mit einer Zeichnung am Stück: die Zeichnung
        ''' hängt an einem Punkt nicht davon ab, wo der Ausschnitt endet (für Effekte geprüft, siehe
        ''' CompositeLayerEffectsInBands).</summary>
        Friend Shared Sub DrawInRowBands(target As SKBitmap, rows As Integer, draw As Action(Of SKCanvas))
            Dim info = target.Info
            Dim w = info.Width, h = info.Height
            Dim pixels = target.GetPixels()
            Dim rowBytes = target.RowBytes
            Dim count = (h + rows - 1) \ rows
            Dim missed = New List(Of Integer)()
            Parallel.For(0, count,
                Sub(band)
                    Dim top = band * rows
                    Using surface = If(pixels = IntPtr.Zero, Nothing, SKSurface.Create(info, pixels, rowBytes))
                        If surface Is Nothing Then
                            SyncLock missed
                                missed.Add(band)
                            End SyncLock
                            Return
                        End If
                        surface.Canvas.ClipRect(New SKRect(0, top, w, Math.Min(h, top + rows)))
                        draw(surface.Canvas)
                    End Using
                End Sub)
            For Each band In missed
                Dim top = band * rows
                Using canvas = New SKCanvas(target)
                    canvas.ClipRect(New SKRect(0, top, w, Math.Min(h, top + rows)))
                    draw(canvas)
                End Using
            Next
            target.NotifyPixelsChanged()
        End Sub

        ''' <summary>Der Bandweg von CompositeLayerEffectsInBands für Bilder mit 16 Bit je Kanal, nur
        ''' für den Schatten. Eine eigene Ebene trifft hier die von SaveLayer nicht: Glühen allein und
        ''' Schatten allein gleichen einer Ebene Rgba8888, beide zusammen in keinem der Farbtypen
        ''' Rgba8888, Bgra8888, Rgba16161616 und RgbaF16 (Effektmessung ebene). Deshalb legt jedes Band
        ''' selbst SaveLayer an, auf seinen Ausschnitt begrenzt, und zeichnet darin die Folge des Wegs
        ''' am Stück. Für den Schatten ist das bytegleich, für das Glühen NICHT: in einer Ebene, die
        ''' nicht bei Zeile 0 beginnt, rechnet Skia die Abtastpunkte des Hochziehens mit anderer
        ''' Rundung (Effektmessung hochziehen, in jedem Farbtyp). Mit Glühen läuft ein Bild mit
        ''' 16 Bit deshalb weiter am Stück. Die Bänder sind mindestens viermal so hoch wie die
        ''' Reichweite des Schattens, weil jede Stufe in ihnen läuft. Prüfung wie dort.</summary>
        Private Shared Function CompositeLayerEffectsInSavedBands(result As SKBitmap, silhouette As SKBitmap,
                                                                 plan As SilhouetteEffects) As Boolean
            Dim rows = Math.Max(BandedEffectsRows, 4 * plan.ShadowReach)
            Using silhouetteImage = ShareBitmapPixels(silhouette)
                Using shadowImage = If(plan.ShadowSource Is Nothing, Nothing, ShareBitmapPixels(plan.ShadowSource))
                    DrawInRowBands(result, rows,
                                   Sub(canvas)
                                       canvas.SaveLayer()
                                       If shadowImage IsNot Nothing Then plan.DrawShadow(canvas, 0, 0, shadowImage)
                                       Using knockOut = New SKPaint With {.BlendMode = SKBlendMode.DstOut}
                                           canvas.DrawImage(silhouetteImage, 0, 0, knockOut)
                                       End Using
                                       canvas.Restore()
                                   End Sub)
                End Using
            End Using
            Return True
        End Function

        ''' <summary>Zeichnet die deklarative Kontur einer AUSWAHL-Ebene: eine Linie entlang der Kante
        ''' ihrer Maske, mit Lage, Härte und Ecken wie BuildSelectionStroke. Gerechnet nur im Rechteck
        ''' der Maske samt Platz für die Linie. Nothing, wenn keine Linie entsteht.</summary>
        Private Shared Function CompositeVisibleStroke(processed As SKBitmap, mask As SKBitmap, layer As MaskedAdjustmentLayer,
                                                       scale As Single) As SKBitmap
            If processed Is Nothing OrElse mask Is Nothing OrElse layer Is Nothing Then Return Nothing
            Dim w = processed.Width, h = processed.Height
            If mask.Width <> w OrElse mask.Height <> h OrElse mask.ColorType <> SKColorType.Alpha8 Then Return Nothing
            Dim width = CSng(layer.StrokeWidth) * Math.Max(0.0001F, scale)
            If width < 0.25F Then Return Nothing

            Dim maskBytes = New Byte(mask.RowBytes * h - 1) {}
            Marshal.Copy(mask.GetPixels(), maskBytes, 0, maskBytes.Length)
            Dim rect = NonZeroBounds(maskBytes, mask.RowBytes, w, h)
            If rect.IsEmpty Then Return Nothing
            Using cropped = New SKBitmap()
                If Not mask.ExtractSubset(cropped, rect) Then Return Nothing
                Dim position = ToSelectionStrokePosition(layer.StrokePosition)
                Dim placement As SKRectI
                Using stroke = BuildSelectionStroke(cropped, rect, w, h, width, position,
                                                    CSng(layer.StrokeHardness / 100.0), layer.StrokeSquareCorners,
                                                    ParseColor(layer.StrokeColor, SKColors.Black), placement, layer.StrokeEdgeVersion)
                    If stroke Is Nothing Then Return Nothing
                    Dim result = CloneBitmap(processed)
                    Using canvas = New SKCanvas(result)
                        DrawBitmapShared(canvas, stroke, placement.Left, placement.Top)
                    End Using
                    Return result
                End Using
            End Using
        End Function

        Private Shared Function ToSelectionStrokePosition(value As String) As SelectionStrokePosition
            Select Case NormalizedStrokePosition(value)
                Case "Inside" : Return SelectionStrokePosition.Inside
                Case "Outside" : Return SelectionStrokePosition.Outside
                Case Else : Return SelectionStrokePosition.Center
            End Select
        End Function

        ''' <summary>Komponiert die deklarative Füllung einer AUSWAHL-Ebene SICHTBAR in ihre Auswahlregion:
        ''' Vollfarbe/Verlauf/radial über die Bounding-Box der Maske, Deckung = Maskenwert × Eigen-Alpha der
        ''' Füllung. So erscheint die Füllung als Farbfläche/Verlauf in der Auswahl - ohne PNG-Objekt.</summary>
        Private Shared Function CompositeVisibleFill(processed As SKBitmap, mask As SKBitmap, layer As MaskedAdjustmentLayer) As SKBitmap
            If processed Is Nothing OrElse mask Is Nothing OrElse layer Is Nothing Then Return Nothing
            Dim w = processed.Width, h = processed.Height
            If mask.Width <> w OrElse mask.Height <> h Then Return Nothing

            ' Bounding-Box der Maske, damit der Verlauf die Auswahl umspannt (nicht das ganze Bild).
            Dim mStride = mask.RowBytes
            Dim mBuf = New Byte(mStride * h - 1) {}
            Marshal.Copy(mask.GetPixels(), mBuf, 0, mBuf.Length)
            ' Dasselbe Rechteck wie der fruehere Lauf ueber jeden Punkt, nur ohne die leeren
            ' Strecken jeder Zeile zu Ende zu lesen.
            Dim bounds = NonZeroBounds(mBuf, mStride, w, h)
            If bounds.IsEmpty Then Return Nothing
            Dim minX = bounds.Left, minY = bounds.Top, maxX = bounds.Right - 1, maxY = bounds.Bottom - 1

            Dim col = ParseColor(layer.FillColor, SKColors.White)
            Using fill = New SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)
                Using canvas = New SKCanvas(fill)
                    canvas.Clear(SKColors.Transparent)
                    Dim rect = New SKRect(minX, minY, maxX + 1, maxY + 1)
                    Dim gradient = GradientFillSpec.FromLayer(layer)
                    If gradient IsNot Nothing Then
                        Using shader = CreateFillGradientShader(rect, gradient)
                            Using paint = New SKPaint With {.Shader = shader, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                                canvas.DrawRect(rect, paint)
                            End Using
                        End Using
                    Else
                        Using paint = New SKPaint With {.Color = col, .Style = SKPaintStyle.Fill, .IsAntialias = True}
                            canvas.DrawRect(rect, paint)
                        End Using
                    End If
                End Using

                ' Deckung = Maskenwert einmultiplizieren (premultipliziert: alle Kanäle skalieren).
                ' Nur im Rechteck der Maske und zeilenweise auf mehreren Kernen: ausserhalb ist die
                ' Fuellung schon durchsichtig (das Rechteck liegt auf ganzen Punkten), und ein
                ' Produkt mit null bliebe null.
                Dim fStride = fill.RowBytes
                Dim fBuf = New Byte(fStride * h - 1) {}
                Marshal.Copy(fill.GetPixels(), fBuf, 0, fBuf.Length)
                ForEachRow(maxX - minX + 1, maxY - minY + 1,
                    Sub(row As Integer)
                        Dim y = minY + row
                        Dim fRow = y * fStride, mRow = y * mStride
                        For x = minX To maxX
                            Dim m = CInt(mBuf(mRow + x))
                            If m < 255 Then
                                Dim o = fRow + x * 4
                                fBuf(o) = CByte(CInt(fBuf(o)) * m \ 255)
                                fBuf(o + 1) = CByte(CInt(fBuf(o + 1)) * m \ 255)
                                fBuf(o + 2) = CByte(CInt(fBuf(o + 2)) * m \ 255)
                                fBuf(o + 3) = CByte(CInt(fBuf(o + 3)) * m \ 255)
                            End If
                        Next
                    End Sub)
                Marshal.Copy(fBuf, 0, fill.GetPixels(), fBuf.Length)

                Dim result = CloneBitmap(processed)
                Using canvas = New SKCanvas(result)
                    DrawBitmapShared(canvas, fill, 0, 0)   ' SrcOver: Füllung über das Bild
                End Using
                Return result
            End Using
        End Function

        ''' <summary>Fingerabdruck NUR der Pixelwerte einer Anpassung. Zwei Ebenen, die gemeinsam
        ''' angepasst wurden, tragen danach denselben - und genau daran werden sie beim Rendern
        ''' wieder zusammengefuehrt.</summary>
        Private Shared Function PixelAdjustmentsFingerprint(adjustments As ImageAdjustments) As String
            If adjustments Is Nothing Then Return ""
            Try
                Return System.Text.Json.JsonSerializer.Serialize(adjustments.ExtractPixelAdjustments())
            Catch
                ' Nicht serialisierbar: dann lieber NICHT zusammenfassen (jede Ebene bekommt einen
                ' eigenen Schluessel) - das ist das bisherige Verhalten und nie schlechter als falsch.
                Return Guid.NewGuid().ToString("N")
            End Try
        End Function

        ''' <summary>Exakte Ausgabemaße der Geometriekette ohne Pixelanpassungen/Objekte.</summary>
        Public Shared Function ComputeGeometryOutputSize(sourceWidth As Integer, sourceHeight As Integer,
                                                         adj As ImageAdjustments) As SKSizeI
            If sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return New SKSizeI(0, 0)
            ' KEINE Schritte heisst KEINE Geometrie. Die oberen Felder werden nicht mehr gelesen:
            ' alte Rezepte verlieren sie beim Laden, und alles, was heute Geometrie erzeugt - Editor,
            ' Stapel, Betrachter, XMP-Import - legt Schritte an.
            Dim size = New SKSizeI(sourceWidth, sourceHeight)
            Dim steps = GeometrySteps(adj, sourceWidth, sourceHeight)
            For Each stepItem In steps
                If stepItem?.Adjustments Is Nothing Then Continue For
                size = ComputeGeometryOperationOutputSize(size.Width, size.Height, stepItem)
            Next
            Return size
        End Function

        ''' <summary>Die Hülle eines um <paramref name="degrees"/> gedrehten Rechtecks - die Maße,
        ''' die eine Begradigung MIT erweiterter Leinwand bekommt.
        '''
        ''' MIT DEM BETRAG DES KOSINUS. Über 90 Grad ist er negativ, und ohne Betrag wurde die
        ''' Leinwand KLEINER statt größer: bei 102 Grad schrumpfte sie von 1088 auf 827, das
        ''' gedrehte Bild ragte weit darüber hinaus und man sah nur noch dessen Mitte; bei 180
        ''' Grad blieb rechnerisch eine Kante von einem Pixel. Nutzerbefund mit zwei
        ''' Bildschirmaufnahmen, mit und ohne Haken. Der Sinus ist über den Betrag des
        ''' Winkels ohnehin nie negativ, steht hier aber der Symmetrie halber genauso.
        '''
        ''' EINE Stelle für alle: Ausgabemaße, Renderer, Punktabbildung hin und zurück und die
        ''' Objektabbildung rechneten dieselbe Formel siebenmal nach. Laufen sie auseinander,
        ''' sitzen Anfasser und Objekte neben dem Bild.</summary>
        Friend Shared Function StraightenExpandedSize(width As Double, height As Double, degrees As Double) As (Width As Double, Height As Double)
            Dim radians = Math.Abs(degrees) * Math.PI / 180.0
            Dim cosPart = Math.Abs(Math.Cos(radians))
            Dim sinPart = Math.Abs(Math.Sin(radians))
            Return (Math.Max(1.0, Math.Ceiling(width * cosPart + height * sinPart)),
                    Math.Max(1.0, Math.Ceiling(width * sinPart + height * cosPart)))
        End Function

        ''' <summary>Der Faktor, mit dem eine Begradigung OHNE erweiterte Leinwand zeichnet.
        '''
        ''' Er ist nie kleiner als 1: die Leinwand bleibt, wie sie ist, und was aus ihr
        ''' herauskippt, faellt weg. Verkleinert wird nicht - sonst schrumpfte das Bild bei jedem
        ''' Ausrichten.
        '''
        ''' HEUTE IST ER IMMER GENAU 1, denn die Huelle eines gedrehten Rechtecks ist nie kleiner
        ''' als das Rechteck. Die Rechnung steht trotzdem hier und nicht als Konstante in den
        ''' Aufrufern: sie ist die Stelle, an der ein Hineinzoomen einzubauen waere, und sie haelt
        ''' Pixelweg und Punktabbildung zusammen, falls es je dazu kommt.</summary>
        Friend Shared Function StraightenFillScale(width As Double, height As Double, degrees As Double) As Double
            Dim expanded = StraightenExpandedSize(width, height, degrees)
            If expanded.Width <= 0 OrElse expanded.Height <= 0 Then Return 1.0
            Return Math.Max(1.0, Math.Max(width / expanded.Width, height / expanded.Height))
        End Function

        ''' <summary>Die Masse einer Begradigung MIT automatischem Zuschnitt: das groesste
        ''' achsenparallele Rechteck im Seitenverhaeltnis der Vorlage, das ganz im gekippten Bild
        ''' liegt. Damit bleibt kein leerer Keil in einer Ecke stehen.
        '''
        ''' DIE RECHNUNG IST DIE UMKEHRUNG VON <see cref="StraightenExpandedSize"/>: ein Rechteck
        ''' der Kantenlaengen f*Breite und f*Hoehe passt genau dann in die gekippte Vorlage, wenn
        ''' seine eigene gekippte Huelle nicht groesser ist als sie - also fuer
        ''' f = min(Breite/HuelleBreite, Hoehe/HuelleHoehe). Abgerundet und nicht aufgerundet:
        ''' ein aufgerundetes Pixel liegt schon im Leeren, und genau darum geht es hier.</summary>
        Friend Shared Function StraightenAutoCropSize(width As Double, height As Double, degrees As Double) As (Width As Double, Height As Double)
            Dim expanded = StraightenExpandedSize(width, height, degrees)
            If expanded.Width <= 0 OrElse expanded.Height <= 0 Then Return (width, height)
            Dim factor = Math.Min(width / expanded.Width, height / expanded.Height)
            If factor <= 0.0 OrElse factor >= 1.0 Then Return (width, height)
            Return (Math.Max(1.0, Math.Floor(width * factor)), Math.Max(1.0, Math.Floor(height * factor)))
        End Function

        ''' <summary>Masse UND Massstab der Begradigungsstufe in EINER Rechnung - die Stelle, an
        ''' der die drei Leinwand-Regeln stehen:
        '''   * erweiterte Leinwand: die Huelle des gekippten Bildes, nichts fehlt;
        '''   * automatischer Zuschnitt: das eingeschriebene Rechteck, keine leeren Ecken;
        '''   * keins von beiden: die Leinwand bleibt, die Ecken bleiben leer.
        ''' Die erweiterte Leinwand hat Vorrang: sie will die Ecken ausdruecklich behalten, und das
        ''' Zuschneide-Werkzeug stellt jede Begradigung darauf um.
        '''
        ''' EINE STELLE FUER ALLE - Ausgabemasse, Renderer, Punktabbildung hin und zurueck und die
        ''' Objektabbildung. Laufen sie auseinander, sitzen Anfasser und Objekte neben dem Bild.</summary>
        Friend Shared Function StraightenStageSize(width As Double, height As Double, degrees As Double,
                                                   expandCanvas As Boolean, autoCrop As Boolean) As (Width As Double, Height As Double, Scale As Double)
            If Math.Abs(degrees) < 0.01 Then Return (width, height, 1.0)
            If expandCanvas Then
                Dim expanded = StraightenExpandedSize(width, height, degrees)
                Return (expanded.Width, expanded.Height, 1.0)
            End If
            If autoCrop Then
                Dim cropped = StraightenAutoCropSize(width, height, degrees)
                Return (cropped.Width, cropped.Height, 1.0)
            End If
            Return (width, height, StraightenFillScale(width, height, degrees))
        End Function

        Private Shared Function ComputeGeometryOperationOutputSize(width As Integer, height As Integer,
                                                                    operation As GeometryOperation) As SKSizeI
            If operation?.Adjustments Is Nothing Then Return New SKSizeI(width, height)
            Dim a = operation.Adjustments
            Select Case If(operation.Kind, "").Trim().ToLowerInvariant()
                Case "crop"
                    Dim crop = ComputeGeometryCropRect(width, height, a)
                    Return New SKSizeI(crop.Width, crop.Height)
                Case "transform"
                    Dim w = width, h = height
                    Dim q = ImageGeometryMapper.NormalizeQuarterTurn(a.RotationDegrees)
                    If q = 90 OrElse q = 270 Then
                        Dim swap = w : w = h : h = swap
                    End If
                    If Math.Abs(a.StraightenDegrees) >= 0.01F Then
                        Dim stage = StraightenStageSize(w, h, a.StraightenDegrees, a.StraightenExpandCanvas, a.StraightenAutoCrop)
                        w = Math.Max(1, CInt(stage.Width))
                        h = Math.Max(1, CInt(stage.Height))
                    End If
                    Return New SKSizeI(w, h)
                Case "resize"
                    Return ComputeResizeOutputSize(width, height, a)
                Case "canvas"
                    Return New SKSizeI(If(a.CanvasWidth > 0, a.CanvasWidth, width), If(a.CanvasHeight > 0, a.CanvasHeight, height))
                Case "warp", "perspective"
                    Return New SKSizeI(width, height)
                Case Else
                    ' Eine unbekannte Art aendert die Groesse nicht. Frueher stand hier die alte
                    ' Sammelrechnung fuer den Schritt "legacy"; den gibt es nicht mehr.
                    Return New SKSizeI(width, height)
            End Select
        End Function

        Private Shared Function ComputeResizeOutputSize(width As Integer, height As Integer, adj As ImageAdjustments) As SKSizeI
            If width <= 0 OrElse height <= 0 Then Return New SKSizeI(0, 0)
            Dim targetWidth = adj.ResizeWidth, targetHeight = adj.ResizeHeight
            If adj.ResizeScalePercent > 0 Then
                targetWidth = Math.Max(1, CInt(Math.Round(width * adj.ResizeScalePercent / 100.0)))
                targetHeight = Math.Max(1, CInt(Math.Round(height * adj.ResizeScalePercent / 100.0)))
            End If
            If targetWidth <= 0 AndAlso targetHeight <= 0 Then Return New SKSizeI(width, height)
            If adj.ResizeFitInsideBox AndAlso adj.LockResizeAspect Then
                If targetWidth <= 0 Xor targetHeight <= 0 Then
                    Dim longest = Math.Max(targetWidth, targetHeight)
                    If width >= height Then
                        targetWidth = longest
                        targetHeight = 0
                    Else
                        targetHeight = longest
                        targetWidth = 0
                    End If
                Else
                    Dim factor = Math.Min(targetWidth / CDbl(width), targetHeight / CDbl(height))
                    targetWidth = Math.Max(1, CInt(Math.Round(width * factor)))
                    targetHeight = Math.Max(1, CInt(Math.Round(height * factor)))
                End If
            End If
            If targetWidth <= 0 Then targetWidth = CInt(Math.Round(width * (targetHeight / CDbl(height))))
            If targetHeight <= 0 Then targetHeight = CInt(Math.Round(height * (targetWidth / CDbl(width))))
            If adj.NoResizeUpscale Then
                If adj.LockResizeAspect Then
                    Dim cap = Math.Min(1.0, Math.Min(targetWidth / CDbl(width), targetHeight / CDbl(height)))
                    targetWidth = Math.Max(1, CInt(Math.Round(width * cap)))
                    targetHeight = Math.Max(1, CInt(Math.Round(height * cap)))
                Else
                    targetWidth = Math.Min(targetWidth, width) : targetHeight = Math.Min(targetHeight, height)
                End If
            End If
            Return New SKSizeI(Math.Max(1, targetWidth), Math.Max(1, targetHeight))
        End Function

        ' Der Rumpf der Punktabbildung rechnet eine VOLLSTAENDIGE feste Kette; die Schrittschleife
        ' ruft ihn fuer jeden Schritt einzeln auf. Ein Schritt gibt deshalb nur die Felder heraus,
        ' die seine Art im Pixelweg auch benutzt: sonst koennte ein stehengebliebenes fremdes Feld
        ' einen Anfasser verschieben, ohne die Pixel mitzunehmen - Regler und Bild liefen still
        ' auseinander.
        Private Shared Function GeometryMappingAdjustments(operation As GeometryOperation) As ImageAdjustments
            Dim source = operation.Adjustments
            Dim a As New ImageAdjustments()
            Select Case If(operation.Kind, "").Trim().ToLowerInvariant()
                Case "crop"
                    a.CropLeftPercent = source.CropLeftPercent : a.CropTopPercent = source.CropTopPercent
                    a.CropRightPercent = source.CropRightPercent : a.CropBottomPercent = source.CropBottomPercent
                Case "transform"
                    CopyTransformGeometry(source, a)
                Case "perspective"
                    CopyPerspectiveGeometry(source, a)
                Case "warp"
                    a.ImageWarp = source.ImageWarp
                Case "resize"
                    a.ResizeWidth = source.ResizeWidth : a.ResizeHeight = source.ResizeHeight
                    a.ResizeScalePercent = source.ResizeScalePercent : a.ResizeFitInsideBox = source.ResizeFitInsideBox
                    a.LockResizeAspect = source.LockResizeAspect : a.NoResizeUpscale = source.NoResizeUpscale
                Case "canvas"
                    a.CanvasWidth = source.CanvasWidth : a.CanvasHeight = source.CanvasHeight : a.CanvasAnchor = source.CanvasAnchor
            End Select
            Return a
        End Function

        Private Shared Sub CopyTransformGeometry(source As ImageAdjustments, target As ImageAdjustments)
            target.RotationDegrees = source.RotationDegrees : target.StraightenDegrees = source.StraightenDegrees
            target.StraightenExpandCanvas = source.StraightenExpandCanvas : target.StraightenAutoCrop = source.StraightenAutoCrop
            target.FlipHorizontal = source.FlipHorizontal : target.FlipVertical = source.FlipVertical
        End Sub

        Private Shared Sub CopyPerspectiveGeometry(source As ImageAdjustments, target As ImageAdjustments)
            target.PerspectiveHorizontal = source.PerspectiveHorizontal : target.PerspectiveVertical = source.PerspectiveVertical
            target.PerspectiveAspect = source.PerspectiveAspect : target.PerspectiveScale = source.PerspectiveScale
            target.PerspectiveCorner0X = source.PerspectiveCorner0X : target.PerspectiveCorner0Y = source.PerspectiveCorner0Y
            target.PerspectiveCorner1X = source.PerspectiveCorner1X : target.PerspectiveCorner1Y = source.PerspectiveCorner1Y
            target.PerspectiveCorner2X = source.PerspectiveCorner2X : target.PerspectiveCorner2Y = source.PerspectiveCorner2Y
            target.PerspectiveCorner3X = source.PerspectiveCorner3X : target.PerspectiveCorner3Y = source.PerspectiveCorner3Y
        End Sub

        Friend Shared Function ComputeGeometryCropRect(sourceWidth As Integer, sourceHeight As Integer,
                                                        adj As ImageAdjustments) As SKRectI
            Dim left = Math.Max(0, Math.Min(CInt(Math.Round(sourceWidth * Clamp(adj.CropLeftPercent, 0, 100) / 100.0F)), sourceWidth - 1))
            Dim top = Math.Max(0, Math.Min(CInt(Math.Round(sourceHeight * Clamp(adj.CropTopPercent, 0, 100) / 100.0F)), sourceHeight - 1))
            Dim right = Math.Max(left + 1, Math.Min(sourceWidth - CInt(Math.Round(sourceWidth * Clamp(adj.CropRightPercent, 0, 100) / 100.0F)), sourceWidth))
            Dim bottom = Math.Max(top + 1, Math.Min(sourceHeight - CInt(Math.Round(sourceHeight * Clamp(adj.CropBottomPercent, 0, 100) / 100.0F)), sourceHeight))
            Return New SKRectI(left, top, right, bottom)
        End Function

        ''' <summary>Bildet einen Punkt des unbeschnittenen SourceSpace durch dieselbe Geometriekette
        ''' wie der Renderer ab. False bedeutet: Der Punkt wurde vom Crop entfernt.
        ''' Public, weil der Editor dieselbe VOLLSTÄNDIGE Abbildung braucht für
        ''' Pinsel-/Retusche-Overlays - die Mapper-Kurzform (nur Drehung/Flip) saß nach
        ''' angewendetem Crop/Resize/Canvas daneben.</summary>
        Public Shared Function TrySourcePointToGeometryOutput(sourceX As Double, sourceY As Double,
                                                              sourceWidth As Integer, sourceHeight As Integer,
                                                              adj As ImageAdjustments, ByRef output As SKPoint) As Boolean
            Return TrySourcePointToGeometryOutput(sourceX, sourceY, sourceWidth, sourceHeight, adj, output, clipToOutput:=True)
        End Function

        ''' <summary>Wie oben, aber OHNE die Frage, ob der Punkt am Ende noch im sichtbaren Bild
        ''' liegt. Fuer ein OBJEKT-Rechteck ist das der richtige Weg: seine Ecken sollen abgebildet
        ''' und erst beim Zeichnen beschnitten werden.
        '''
        ''' Der Unterschied faellt an einem Objekt auf, das die Schnittkante beruehrt: seine beiden
        ''' unteren Ecken liegen genau auf der Kante, werden abgewiesen, und aus dem umschliessenden
        ''' Rechteck der uebrigen Ecken wird ein ein Pixel hoher Strich. Der alte Feldweg kannte das
        ''' Problem nicht - er zog den Crop-Ursprung ab, und ein Punkt ausserhalb bekam dabei
        ''' einfach eine negative Koordinate.</summary>
        Friend Shared Function TrySourcePointToGeometryOutputUnclipped(sourceX As Double, sourceY As Double,
                                                                      sourceWidth As Integer, sourceHeight As Integer,
                                                                      adj As ImageAdjustments, ByRef output As SKPoint) As Boolean
            Return TrySourcePointToGeometryOutput(sourceX, sourceY, sourceWidth, sourceHeight, adj, output, clipToOutput:=False)
        End Function

        ''' <summary>Der Punkt durch die SCHRITTFOLGE, Schritt fuer Schritt. Ohne Schritte ist das die
        ''' Identitaet - die oberen Geometriefelder werden hier so wenig gelesen wie im Pixelweg.
        ''' Frueher rechnete diese Stelle bei leerer Liste die ganze alte Feldkette; damit bewegten
        ''' die Felder Anfasser und Masken weiter, obwohl die Pixel sich nicht mehr ruehrten.</summary>
        Private Shared Function TrySourcePointToGeometryOutput(sourceX As Double, sourceY As Double,
                                                              sourceWidth As Integer, sourceHeight As Integer,
                                                              adj As ImageAdjustments, ByRef output As SKPoint,
                                                              clipToOutput As Boolean) As Boolean
            Dim operationX = sourceX, operationY = sourceY, width = sourceWidth, height = sourceHeight
            For Each stepItem In GeometrySteps(adj, sourceWidth, sourceHeight)
                If stepItem?.Adjustments Is Nothing Then Continue For
                Dim mapped As SKPoint
                If Not TryStepPointToOutput(operationX, operationY, width, height,
                                            GeometryMappingAdjustments(stepItem), mapped, clipToOutput) Then Return False
                operationX = mapped.X : operationY = mapped.Y
                Dim size = ComputeGeometryOperationOutputSize(width, height, stepItem)
                width = size.Width : height = size.Height
            Next
            output = New SKPoint(CSng(operationX), CSng(operationY))
            Return True
        End Function

        ''' <summary>Die Feldgruppe EINES Schrittes auf einen Punkt anwenden. Der Rumpf rechnet die
        ''' vollstaendige alte Kette; <see cref="GeometryMappingAdjustments"/> gibt ihm nur die Felder
        ''' der jeweiligen Art heraus, alles andere laeuft neutral durch.</summary>
        Private Shared Function TryStepPointToOutput(sourceX As Double, sourceY As Double,
                                                     sourceWidth As Integer, sourceHeight As Integer,
                                                     adj As ImageAdjustments, ByRef output As SKPoint,
                                                     clipToOutput As Boolean) As Boolean
            ' --- Verzerren (Knotenraster) --- ZUERST, wie in der Bildkette: das Raster liegt im
            ' unbeschnittenen Quellraum, der Beschnitt greift erst auf dem verzogenen Bild.
            Dim warpedSource = WarpSourcePoint(sourceX, sourceY, sourceWidth, sourceHeight, adj)
            sourceX = warpedSource.X : sourceY = warpedSource.Y

            Dim crop = ComputeGeometryCropRect(sourceWidth, sourceHeight, adj)
            If clipToOutput AndAlso
               (sourceX < crop.Left OrElse sourceY < crop.Top OrElse sourceX >= crop.Right OrElse sourceY >= crop.Bottom) Then Return False
            Dim x = sourceX - crop.Left, y = sourceY - crop.Top
            Dim w As Double = crop.Width, h As Double = crop.Height

            Dim p = ImageGeometryMapper.SourcePointToDisplay(x, y, w, h, adj.RotationDegrees,
                                                              adj.FlipHorizontal, adj.FlipVertical)
            x = p.X : y = p.Y
            Dim q = ImageGeometryMapper.NormalizeQuarterTurn(adj.RotationDegrees)
            If q = 90 OrElse q = 270 Then
                Dim swap = w : w = h : h = swap
            End If

            If Math.Abs(adj.StraightenDegrees) >= 0.01F Then
                Dim radians = adj.StraightenDegrees * Math.PI / 180.0
                Dim stage = StraightenStageSize(w, h, adj.StraightenDegrees, adj.StraightenExpandCanvas, adj.StraightenAutoCrop)
                Dim outW = stage.Width, outH = stage.Height, scale = stage.Scale
                Dim dx = x - w / 2.0, dy = y - h / 2.0
                Dim cosA = Math.Cos(radians), sinA = Math.Sin(radians)
                x = outW / 2.0 + scale * (cosA * dx - sinA * dy)
                y = outH / 2.0 + scale * (sinA * dx + cosA * dy)
                w = outW : h = outH
                ' Ohne Leinwand-Erweiterung schneidet die Begradigung die gedrehten Ecken
                ' ab. Der Hinweg darf sie nicht als Anzeigeort ausgeben: der Rueckweg
                ' weist denselben Punkt sonst zu Recht ab, und Verlauf-/Maskengriffe
                ' erscheinen neben dem Bild.
                If clipToOutput AndAlso (Not TryClampToRange(x, w) OrElse Not TryClampToRange(y, h)) Then Return False
            End If

            ' --- Verzerren --- (dieselbe Stelle wie im Bildweg: nach der Begradigung, vor dem
            ' Skalieren; die Stufe laesst die Masse unveraendert, deshalb aendert sich hier nur der
            ' Punkt und nicht w/h)
            Dim warp = ImageGeometryMapper.WarpMatrix(w, h,
                                 adj.PerspectiveHorizontal, adj.PerspectiveVertical,
                                 adj.PerspectiveAspect, adj.PerspectiveScale,
                                 ImageGeometryMapper.CornerOffset(adj))
            If Not warp.IsIdentity Then
                Dim v = warp.MapPoint(New SKPoint(CSng(x), CSng(y)))
                x = v.X : y = v.Y
                ' Was aus dem Rahmen kippt, wird von der Stufe abgeschnitten - fuer so einen Punkt
                ' gibt es im Ausgabebild keine Stelle. Ohne diese Pruefung meldete der Hinweg einen
                ' Punkt ausserhalb des Bildes als gueltig, und der Rueckweg wiese ihn ab.
                If clipToOutput AndAlso (Not TryClampToRange(x, w) OrElse Not TryClampToRange(y, h)) Then Return False
            End If

            Dim resizeSize = ComputeResizeOutputSize(CInt(Math.Round(w)), CInt(Math.Round(h)), adj)
            If resizeSize.Width <> CInt(Math.Round(w)) OrElse resizeSize.Height <> CInt(Math.Round(h)) Then
                x *= resizeSize.Width / w : y *= resizeSize.Height / h
                w = resizeSize.Width : h = resizeSize.Height
            End If

            Dim canvasW = If(adj.CanvasWidth > 0, adj.CanvasWidth, CInt(Math.Round(w)))
            Dim canvasH = If(adj.CanvasHeight > 0, adj.CanvasHeight, CInt(Math.Round(h)))
            If canvasW <> CInt(Math.Round(w)) OrElse canvasH <> CInt(Math.Round(h)) Then
                Dim offsetX As Double, offsetY As Double
                Select Case If(adj.CanvasAnchor, "Center").Trim().ToLowerInvariant()
                    Case "top-left", "left-top" : offsetX = 0 : offsetY = 0
                    Case "top", "top-center" : offsetX = (canvasW - w) / 2.0 : offsetY = 0
                    Case "top-right", "right-top" : offsetX = canvasW - w : offsetY = 0
                    Case "left", "middle-left" : offsetX = 0 : offsetY = (canvasH - h) / 2.0
                    Case "right", "middle-right" : offsetX = canvasW - w : offsetY = (canvasH - h) / 2.0
                    Case "bottom-left", "left-bottom" : offsetX = 0 : offsetY = canvasH - h
                    Case "bottom", "bottom-center" : offsetX = (canvasW - w) / 2.0 : offsetY = canvasH - h
                    Case "bottom-right", "right-bottom" : offsetX = canvasW - w : offsetY = canvasH - h
                    Case Else : offsetX = (canvasW - w) / 2.0 : offsetY = (canvasH - h) / 2.0
                End Select
                x += offsetX : y += offsetY
            End If
            ' Eine kleinere Leinwand ist ein weiterer Beschnitt. Erst hier sind die
            ' endgueltigen Ausgabemasse bekannt; Punkte ausserhalb haben im sichtbaren
            ' Bild keinen Ort und muessen wie beim Rueckweg abgewiesen werden.
            If clipToOutput AndAlso (Not TryClampToRange(x, canvasW) OrElse Not TryClampToRange(y, canvasH)) Then Return False
            output = New SKPoint(CSng(x), CSng(y))
            Return True
        End Function

        ''' <summary>EXAKTE Inverse von <see cref="TrySourcePointToGeometryOutput"/>:
        ''' bildet einen Punkt des AUSGABE-Raums (Anzeigebild nach Crop/Vierteldrehung/Begradigung/
        ''' Resize/Canvas) zurück auf den unbeschnittenen SourceSpace. Jede Stufe wird in umgekehrter
        ''' Reihenfolge mit den IDENTISCHEN Maß-Formeln (inkl. Rundungen) abgelöst, damit Hin- und
        ''' Rückweg dieselben Zwischengrößen sehen. False bedeutet: der Punkt liegt außerhalb des
        ''' Bildinhalts (Canvas-Rand, leere Begradigungs-Ecke) oder des Crop-Ausschnitts - dort gibt
        ''' es keinen Source-Pixel, ein Backen (Pinsel/Retusche) muss den Punkt überspringen.
        ''' Randtoleranz: bis 0,5 px außerhalb wird auf die Kante geklemmt (Rundungsrauschen der
        ''' Anzeige), erst darüber hinaus ist der Punkt wirklich "neben dem Bild".
        '''
        ''' <paramref name="allowOutside"/> rechnet einen Punkt neben dem Bild WEITER, statt ihn
        ''' abzulehnen: Beschnitt, Vierteldrehung, Spiegeln, Begradigen, Verzerren und Groesse sind
        ''' lineare Abbildungen, der Punkt landet also an der richtigen Stelle neben dem Quellbild. Fuer
        ''' Pinsel und Radierer, deren Kreis ueber den Bildrand ragt: ihr Mittelpunkt darf daneben
        ''' liegen, gemalt wird ohnehin nur, was auf das Bild faellt. Die Rasterverzerrung kennt
        ''' ausserhalb keine Umkehrung; dort bleibt der Punkt unverzerrt.</summary>
        Public Shared Function TryGeometryOutputToSourcePoint(outputX As Double, outputY As Double,
                                                              sourceWidth As Integer, sourceHeight As Integer,
                                                              adj As ImageAdjustments, ByRef source As SKPoint,
                                                              Optional allowOutside As Boolean = False) As Boolean
            If sourceWidth <= 0 OrElse sourceHeight <= 0 OrElse adj Is Nothing Then Return False
            Return TryGeometryOutputToSourcePoint(outputX, outputY, PrepareGeometryInverse(sourceWidth, sourceHeight, adj), source, allowOutside)
        End Function

        ''' <summary>Was die Rueckabbildung je Aufruf vorbereitet: die Schrittfolge, die Masse vor
        ''' jedem Schritt und je Schritt seine Feldgruppe. Fuer EINEN Punkt ist das dieselbe Arbeit
        ''' wie bisher; wer viele Punkte zurueckrechnet, baut es einmal und reicht es weiter
        ''' (<see cref="BuildSelectionMaskFromLayerMask"/>). Sonst entstand je Punkt und Schritt
        ''' ein vollstaendiges Rezeptobjekt, und parallele Zeilen warteten aufeinander, weil der
        ''' Speicher staendig aufgeraeumt werden musste. Nur lesen - mehrere Faeden teilen es.</summary>
        Friend NotInheritable Class GeometryInverse
            Public Steps As List(Of GeometryOperation)
            Public Sizes As List(Of SKSizeI)
            Public Mappings As ImageAdjustments()
        End Class

        Friend Shared Function PrepareGeometryInverse(sourceWidth As Integer, sourceHeight As Integer,
                                                      adj As ImageAdjustments) As GeometryInverse
            ' Rueckwaerts durch die SCHRITTFOLGE. Ohne Schritte ist das die Identitaet - dieselbe
            ' Regel wie auf dem Hinweg und im Pixelweg.
            Dim steps = GeometrySteps(adj, sourceWidth, sourceHeight)
            Dim sizes As New List(Of SKSizeI) From {New SKSizeI(sourceWidth, sourceHeight)}
            Dim mappings(steps.Count - 1) As ImageAdjustments
            For index = 0 To steps.Count - 1
                Dim stepItem = steps(index)
                Dim previous = sizes(sizes.Count - 1)
                sizes.Add(ComputeGeometryOperationOutputSize(previous.Width, previous.Height, stepItem))
                If stepItem?.Adjustments IsNot Nothing Then mappings(index) = GeometryMappingAdjustments(stepItem)
            Next
            Return New GeometryInverse With {.Steps = steps, .Sizes = sizes, .Mappings = mappings}
        End Function

        Friend Shared Function TryGeometryOutputToSourcePoint(outputX As Double, outputY As Double,
                                                              prepared As GeometryInverse, ByRef source As SKPoint,
                                                              Optional allowOutside As Boolean = False) As Boolean
            Dim operationX = outputX, operationY = outputY
            For index = prepared.Steps.Count - 1 To 0 Step -1
                Dim stepItem = prepared.Steps(index)
                If stepItem?.Adjustments Is Nothing Then Continue For
                Dim before = prepared.Sizes(index), mapped As SKPoint
                If Not TryStepOutputToSourcePoint(operationX, operationY, before.Width, before.Height,
                                                  prepared.Mappings(index), mapped, allowOutside) Then Return False
                operationX = mapped.X : operationY = mapped.Y
            Next
            source = New SKPoint(CSng(operationX), CSng(operationY))
            Return True
        End Function

        ''' <summary>Die Feldgruppe EINES Schrittes rueckwaerts auf einen Punkt anwenden - das
        ''' Gegenstueck zu <see cref="TryStepPointToOutput"/>.</summary>
        Private Shared Function TryStepOutputToSourcePoint(outputX As Double, outputY As Double,
                                                           sourceWidth As Integer, sourceHeight As Integer,
                                                           adj As ImageAdjustments, ByRef source As SKPoint,
                                                           Optional allowOutside As Boolean = False) As Boolean
            If sourceWidth <= 0 OrElse sourceHeight <= 0 OrElse adj Is Nothing Then Return False
            Dim crop = ComputeGeometryCropRect(sourceWidth, sourceHeight, adj)
            Dim w As Double = crop.Width, h As Double = crop.Height

            ' Maße der Kette VORWÄRTS nachvollziehen (gleiche Formeln wie oben), um sie rückwärts
            ' Stufe für Stufe abzulösen.
            Dim q = ImageGeometryMapper.NormalizeQuarterTurn(adj.RotationDegrees)
            Dim rotW = If(q = 90 OrElse q = 270, h, w)
            Dim rotH = If(q = 90 OrElse q = 270, w, h)

            Dim hasStraighten = Math.Abs(adj.StraightenDegrees) >= 0.01F
            Dim outW = rotW, outH = rotH, scale = 1.0
            If hasStraighten Then
                Dim stage = StraightenStageSize(rotW, rotH, adj.StraightenDegrees, adj.StraightenExpandCanvas, adj.StraightenAutoCrop)
                outW = stage.Width : outH = stage.Height : scale = stage.Scale
            End If

            Dim resizeSize = ComputeResizeOutputSize(CInt(Math.Round(outW)), CInt(Math.Round(outH)), adj)
            Dim resized = resizeSize.Width <> CInt(Math.Round(outW)) OrElse resizeSize.Height <> CInt(Math.Round(outH))
            Dim afterResizeW = If(resized, CDbl(resizeSize.Width), outW)
            Dim afterResizeH = If(resized, CDbl(resizeSize.Height), outH)

            Dim x = outputX, y = outputY

            ' --- Canvas-Offset zurück ---
            Dim canvasW = If(adj.CanvasWidth > 0, adj.CanvasWidth, CInt(Math.Round(afterResizeW)))
            Dim canvasH = If(adj.CanvasHeight > 0, adj.CanvasHeight, CInt(Math.Round(afterResizeH)))
            If canvasW <> CInt(Math.Round(afterResizeW)) OrElse canvasH <> CInt(Math.Round(afterResizeH)) Then
                Dim offsetX As Double, offsetY As Double
                Select Case If(adj.CanvasAnchor, "Center").Trim().ToLowerInvariant()
                    Case "top-left", "left-top" : offsetX = 0 : offsetY = 0
                    Case "top", "top-center" : offsetX = (canvasW - afterResizeW) / 2.0 : offsetY = 0
                    Case "top-right", "right-top" : offsetX = canvasW - afterResizeW : offsetY = 0
                    Case "left", "middle-left" : offsetX = 0 : offsetY = (canvasH - afterResizeH) / 2.0
                    Case "right", "middle-right" : offsetX = canvasW - afterResizeW : offsetY = (canvasH - afterResizeH) / 2.0
                    Case "bottom-left", "left-bottom" : offsetX = 0 : offsetY = canvasH - afterResizeH
                    Case "bottom", "bottom-center" : offsetX = (canvasW - afterResizeW) / 2.0 : offsetY = canvasH - afterResizeH
                    Case "bottom-right", "right-bottom" : offsetX = canvasW - afterResizeW : offsetY = canvasH - afterResizeH
                    Case Else : offsetX = (canvasW - afterResizeW) / 2.0 : offsetY = (canvasH - afterResizeH) / 2.0
                End Select
                x -= offsetX : y -= offsetY
            End If
            If Not allowOutside AndAlso (Not TryClampToRange(x, afterResizeW) OrElse Not TryClampToRange(y, afterResizeH)) Then Return False

            ' --- Resize zurück ---
            If resized Then
                x *= outW / afterResizeW
                y *= outH / afterResizeH
            End If

            ' --- Verzerren zurück --- (Gegenstueck zur Vorwaertsstufe oben; die Umkehrmatrix
            ' existiert immer, solange die Homographie nicht entartet ist)
            ' outW/outH, NICHT rotW/rotH: an dieser Stelle liegt der Punkt im Raum NACH der
            ' Begradigung, und genau darauf rechnet die Vorwaertsstufe.
            Dim warp = ImageGeometryMapper.WarpMatrix(outW, outH,
                                 adj.PerspectiveHorizontal, adj.PerspectiveVertical,
                                 adj.PerspectiveAspect, adj.PerspectiveScale,
                                 ImageGeometryMapper.CornerOffset(adj))
            If Not warp.IsIdentity Then
                Dim umkehr As SKMatrix = Nothing
                If Not warp.TryInvert(umkehr) Then Return False
                Dim v = umkehr.MapPoint(New SKPoint(CSng(x), CSng(y)))
                x = v.X : y = v.Y
            End If

            ' --- Begradigung zurück (invers: erst ent-drehen, dann ent-skalieren) ---
            If hasStraighten Then
                Dim radians = adj.StraightenDegrees * Math.PI / 180.0
                Dim cosA = Math.Cos(radians), sinA = Math.Sin(radians)
                Dim dx = x - outW / 2.0, dy = y - outH / 2.0
                Dim ux = (cosA * dx + sinA * dy) / scale
                Dim uy = (-sinA * dx + cosA * dy) / scale
                x = rotW / 2.0 + ux
                y = rotH / 2.0 + uy
                If Not allowOutside AndAlso (Not TryClampToRange(x, rotW) OrElse Not TryClampToRange(y, rotH)) Then Return False
            End If

            ' --- Vierteldrehung/Flip zurück (auf den beschnittenen Ausschnitt bezogen) ---
            Dim p = ImageGeometryMapper.DisplayPointToSource(x, y, w, h, adj.RotationDegrees,
                                                             adj.FlipHorizontal, adj.FlipVertical)
            Dim sx As Double = p.X, sy As Double = p.Y
            If Not allowOutside AndAlso (Not TryClampToRange(sx, w) OrElse Not TryClampToRange(sy, h)) Then Return False

            ' --- Verzerren (Knotenraster) zurueck --- als LETZTES, weil es in der Kette das ERSTE
            ' war. False heisst hier: an dieser Stelle liegt nach der Verzerrung kein Bildinhalt
            ' mehr, es gibt also keinen Quellpunkt - genau wie neben dem Beschnitt.
            Dim beforeWarp As SKPoint = Nothing
            If Not TryUnwarpSourcePoint(sx + crop.Left, sy + crop.Top, sourceWidth, sourceHeight, adj, beforeWarp) Then
                If Not allowOutside Then Return False
                beforeWarp = New SKPoint(CSng(sx + crop.Left), CSng(sy + crop.Top))
            End If
            source = beforeWarp
            Return True
        End Function

        ''' <summary>Wohin ein Punkt des unbeschnittenen Quellraums durch die Rasterverzerrung
        ''' wandert. Ohne Verzerrung bleibt er, wo er ist.</summary>
        Private Shared Function WarpSourcePoint(x As Double, y As Double,
                                                sourceWidth As Integer, sourceHeight As Integer,
                                                adj As ImageAdjustments) As SKPoint
            Dim v = adj?.ImageWarp
            If v Is Nothing OrElse v.IsEmpty OrElse Not String.Equals(v.Kind, "Gitter", StringComparison.Ordinal) Then
                Return New SKPoint(CSng(x), CSng(y))
            End If
            Dim refined = RefinedWarpMesh.TryGet(v)
            If refined IsNot Nothing Then Return refined.Forward(x, y, sourceWidth, sourceHeight)
            Return ImageGeometryMapper.MeshPoint(v.Nodes, v.Columns, v.Rows, x, y, sourceWidth, sourceHeight)
        End Function

        ''' <summary>Gegenrichtung zu <see cref="WarpSourcePoint"/>.</summary>
        Private Shared Function TryUnwarpSourcePoint(x As Double, y As Double,
                                                     sourceWidth As Integer, sourceHeight As Integer,
                                                     adj As ImageAdjustments, ByRef source As SKPoint) As Boolean
            Dim v = adj?.ImageWarp
            If v Is Nothing OrElse v.IsEmpty OrElse Not String.Equals(v.Kind, "Gitter", StringComparison.Ordinal) Then
                source = New SKPoint(CSng(x), CSng(y))
                Return True
            End If
            Dim refined = RefinedWarpMesh.TryGet(v)
            If refined IsNot Nothing Then Return refined.TryInverse(x, y, sourceWidth, sourceHeight, source)
            Return ImageGeometryMapper.MeshInversePoint(v.Nodes, v.Columns, v.Rows, x, y,
                                                        sourceWidth, sourceHeight, source)
        End Function

        ''' Klemmt einen Wert in [0, size): bis 0,5 px außerhalb ist Rundungsrauschen und wird auf
        ''' die Kante gelegt, darüber hinaus liegt der Punkt echt außerhalb (False).
        Private Shared Function TryClampToRange(ByRef value As Double, size As Double) As Boolean
            If value < -0.5 OrElse value > size + 0.5 Then Return False
            If value < 0 Then value = 0
            If value >= size Then value = Math.Max(0.0, size - 0.001)
            Return True
        End Function

        ''' <summary>Gibt das gecachte Basis-Bitmap frei. Muss aufgerufen werden, sobald die zugehörige
        ''' Quelle verschwindet (Bildwechsel, Editor verlassen) - der Cache ist statisch und hielte sonst
        ''' ein Bitmap in Vorschauauflösung sowie eine Referenz auf das bereits disposte Quell-SKBitmap
        ''' bis zum Programmende fest.
        '''
        ''' <para>Wartet NICHT auf einen laufenden Render. Der haelt die Sperre fuer seine ganze
        ''' Dauer, und gerufen wird das hier auch auf dem Anzeigefaden (Uebernehmen eines neuen
        ''' Arbeitsbilds): der stand dann so lange wie der Render, gemessen 370 ms. Ist die Sperre
        ''' belegt, wird das Leeren vorgemerkt, und wer sie haelt, holt es nach, wenn er sie abgibt
        ''' (<see cref="ReleaseBaseCacheLock"/>). Einen falschen Treffer kann der Aufschub nicht
        ''' erzeugen: der Cache vergleicht die Quelle ueber ihre Identitaet, und eine neue Quelle ist
        ''' ein neues Objekt. Er verschiebt nur, wann der Speicher frei wird.</para></summary>
        Public Shared Sub ClearBaseCache()
            If Monitor.TryEnter(_baseCacheLock, 20) Then
                Try
                    ClearBaseCacheLocked()
                Finally
                    ReleaseBaseCacheLock()
                End Try
            Else
                Interlocked.Exchange(_baseCacheClearPending, 1)
                ' Der Halter kann die Sperre zwischen dem vergeblichen Versuch oben und dem Setzen
                ' eben abgegeben haben, ohne die Vormerkung noch zu sehen. Deshalb nach dem Setzen
                ' selbst noch einmal versuchen - siehe ReleaseBaseCacheLock.
                DrainPendingBaseCacheClearAfterRelease()
            End If
            ' Die gemerkten Masken der Korrekturebenen gehoeren demselben Bild und haben denselben
            ' Grund wegzukommen. Sie stehen in ImageProcessorMasks.vb, aber an EINEM Aufraeumen -
            ' ein zweites, das der Aufrufer extra rufen muesste, wuerde irgendwann vergessen.
            ClearMaskRasterCache()
        End Sub

        ''' <summary>Holt ein vorgemerktes <see cref="ClearBaseCache"/> nach. Nur unter
        ''' _baseCacheLock rufen.</summary>
        Private Shared Sub DrainPendingBaseCacheClearLocked()
            If Interlocked.Exchange(_baseCacheClearPending, 0) = 1 Then ClearBaseCacheLocked()
        End Sub

        ''' <summary>Gibt _baseCacheLock ab und laesst dabei kein vorgemerktes Leeren liegen.
        '''
        ''' Zweimal, und das ist Absicht: VOR dem Abgeben fuer alles, was bis dahin vorgemerkt
        ''' wurde, und DANACH fuer eine Vormerkung, die genau in diesem Augenblick kam. Setzer und
        ''' Halter gehen in umgekehrter Reihenfolge vor - der eine setzt und versucht dann die
        ''' Sperre, der andere gibt sie ab und sieht dann nach -, also sieht immer einer von beiden
        ''' den anderen. Ohne den zweiten Blick blieben Bitmaps und Quellreferenz liegen, bis der
        ''' naechste Zugriff kommt, und nach dem Verlassen des Editors kommt keiner.</summary>
        Private Shared Sub ReleaseBaseCacheLock()
            Try
                DrainPendingBaseCacheClearLocked()
            Finally
                Monitor.Exit(_baseCacheLock)
            End Try
            DrainPendingBaseCacheClearAfterRelease()
        End Sub

        ''' Holt eine Vormerkung nach, wenn die Sperre gerade frei ist. Ist sie belegt, tut es der
        ''' Halter beim Abgeben.
        Private Shared Sub DrainPendingBaseCacheClearAfterRelease()
            If Volatile.Read(_baseCacheClearPending) = 0 Then Return
            If Not Monitor.TryEnter(_baseCacheLock) Then Return
            Try
                DrainPendingBaseCacheClearLocked()
            Finally
                Monitor.Exit(_baseCacheLock)
            End Try
        End Sub

        Private Shared Sub ClearBaseCacheLocked()
            DropStatesBeforeMasksLocked()
            ClearColorNoiseStates()
            ' Schwelle und Maske vor der Kette leben so lange wie der Stand des Farbrauschens.
            ClearNoiseBeforeChainCache()
            ClearPreNoiseStates()
            ClearHazeStates()
            ClearExtensionResults()
            _baseCacheBitmap?.Dispose()
            _baseCacheBitmap = Nothing
            _baseCacheKey = Nothing
            _baseCacheSourceRef = Nothing
            _baseCacheSourceStamp = -1
        End Sub

        ' Liefert die gecachte Basis (Bild vor den Objekten) wenn sich seit dem letzten Aufruf nur
        ' die Objekte geändert haben, sonst wird die Pipeline neu berechnet und der Cache erneuert.
        Private Shared Function GetOrComputeBaseLocked(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            DrainPendingBaseCacheClearLocked()
            Dim key = ComputeBaseKey(adj)
            Dim stamp = Interlocked.Read(_baseSourceStamp)
            Dim sameSource = Object.ReferenceEquals(_baseCacheSourceRef, source) AndAlso stamp = _baseCacheSourceStamp
            If sameSource AndAlso
               String.Equals(_baseCacheKey, key, StringComparison.Ordinal) AndAlso
               _baseCacheBitmap IsNot Nothing Then
                Return _baseCacheBitmap
            End If

            ' ZWEI EBENEN. Die Maskenebenen sind die letzte Stufe und haengen als einzige an den
            ' Masken; alles davor bleibt bei einem Pinselstrich unveraendert. Gemessen kostete ein
            ' Strich bei 24 MP sonst die ganze Kette, obwohl nur die Maske anders war.
            Dim preKey = ComputeBaseKeyBeforeMasks(adj)
            ' Der Name des Stands vor den Masken fuer die Karte: die Detailstufen lassen ihr Ergebnis
            ' darunter liegen, die Sitzung der Korrekturebenen beginnt darauf ohne Hochladen
            ' (ImageProcessorGpuGeometry.vb). Nur fuer diesen Aufruf und diesen Faden.
            _layerSourceKey = If(HasBaseMaskedLayers(adj) AndAlso Not SelectionScopeIsEnabled(adj),
                                 $"{SourceIdentity(source)}|{stamp}|{preKey}", Nothing)
            Try
                Return GetOrComputeBaseWithLayerKeyLocked(source, adj, key, stamp, sameSource, preKey)
            Finally
                _layerSourceKey = Nothing
            End Try
        End Function

        ''' <summary>Entsorgt den Tonstand und den Stand vor den Masken; gerufen unter _baseCacheLock.</summary>
        Private Shared Sub DropStatesBeforeMasksLocked()
            If _preMaskBitmap IsNot Nothing AndAlso Not Object.ReferenceEquals(_preMaskBitmap, _baseCacheBitmap) Then _preMaskBitmap.Dispose()
            _preMaskBitmap = Nothing
            _preMaskKey = Nothing
            _toneCacheBitmap?.Dispose()
            _toneCacheBitmap = Nothing
            _toneCacheKey = Nothing
        End Sub

        Private Shared Function GetOrComputeBaseWithLayerKeyLocked(source As SKBitmap, adj As ImageAdjustments, key As String,
                                                                   stamp As Long, sameSource As Boolean, preKey As String) As SKBitmap
            ' DIE QUELLE IST EINE ANDERE ODER TRAEGT ANDERE BILDPUNKTE: der Tonstand und der Stand vor den
            ' Masken gelten nicht mehr und gehen sofort weg. Nur der Basis-Cache fuehrt Quelle und
            ' Stempel mit; blieben die beiden liegen, wenn dieser Lauf sie nicht ersetzt (Tonstand auf
            ' der Karte, keine wirkende Ebene), hielte der naechste Lauf mit ihrem Rezept sie fuer
            ' gueltig und zeigte das Bild von vor der Aenderung.
            If Not sameSource Then DropStatesBeforeMasksLocked()

            Dim preMask As SKBitmap = Nothing
            Dim preMaskIsCached = False
            If sameSource AndAlso _preMaskBitmap IsNot Nothing AndAlso
               String.Equals(_preMaskKey, preKey, StringComparison.Ordinal) Then
                preMask = _preMaskBitmap
                preMaskIsCached = True
            Else
                Dim useToneCache = Not SelectionScopeIsEnabled(adj)
                Dim toneKey = If(useToneCache, ComputeToneCacheKey(adj), Nothing)
                Dim cachedTone As SKBitmap = Nothing
                If sameSource AndAlso useToneCache AndAlso _toneCacheBitmap IsNot Nothing AndAlso
                   String.Equals(_toneCacheKey, toneKey, StringComparison.Ordinal) Then
                    cachedTone = CloneBitmap(_toneCacheBitmap)
                End If
                ' Auf dem Kartenweg liegt der Tonstand auf der Karte (ImageProcessorGpuChain.vb):
                ' ein ausstehendes Bild, das die Detailstufen ohne Hochladen nehmen.
                If cachedTone Is Nothing AndAlso sameSource AndAlso useToneCache Then
                    cachedTone = TakeGpuToneState(source, stamp, toneKey)
                End If
                Dim builtTone As SKBitmap = Nothing
                ' Die Abschrift cachedTone gehoert ab hier der Kette: entweder ist sie das Ergebnis,
                ' oder die Kette hat sie beim Ersetzen schon entsorgt.
                preMask = ProcessBitmapBaseBeforeMaskedLayers(source, adj, cachedTone, builtTone,
                                                              useColorNoiseCache:=True, keepBuiltTone:=useToneCache)
                If builtTone IsNot Nothing Then
                    _toneCacheBitmap?.Dispose()
                    _toneCacheBitmap = builtTone
                    _toneCacheKey = toneKey
                End If
            End If

            ' Der Zwischenstand BLEIBT im Speicher stehen, die Ebenen duerfen ihn also nicht
            ' anfassen. Sie bekommen eine Abschrift - dieselbe, die die Kette sonst selbst anlegte,
            ' nur diesmal in unserem Besitz: damit greift der Ausschnittweg, der die Anpassung auf
            ' das Maskenrechteck begrenzt.
            Dim computed As SKBitmap = Nothing
            If HasBaseMaskedLayers(adj) Then
                Dim arbeit = CloneBitmap(preMask)
                computed = ProcessBitmapMaskedLayers(arbeit, adj, source.Width, source.Height, ownsInput:=True,
                                                     geometrySource:=source)
                If computed Is Nothing Then computed = arbeit
            Else
                computed = ProcessBitmapMaskedLayers(preMask, adj, source.Width, source.Height, ownsInput:=False,
                                                     geometrySource:=source)
            End If
            If computed Is Nothing Then
                ' Keine Ebene hat gewirkt: der Zwischenstand IST das Ergebnis. Dann gibt es nichts
                ' zu trennen - zwei Verweise auf dasselbe Bild waeren nur eine doppelte Entsorgung.
                computed = preMask
                If preMaskIsCached Then
                    _preMaskBitmap = Nothing
                    _preMaskKey = Nothing
                End If
                preMaskIsCached = False
                preMask = Nothing
            End If

            If _baseCacheBitmap IsNot Nothing AndAlso Not Object.ReferenceEquals(_baseCacheBitmap, preMask) Then _baseCacheBitmap.Dispose()
            _baseCacheBitmap = computed
            _baseCacheKey = key
            _baseCacheSourceRef = source
            _baseCacheSourceStamp = stamp

            If preMask IsNot Nothing AndAlso Not preMaskIsCached Then
                If _preMaskBitmap IsNot Nothing Then _preMaskBitmap.Dispose()
                _preMaskBitmap = preMask
                _preMaskKey = preKey
            End If
            Return computed
        End Function

        ' Signatur aller Anpassungen AUSSER Annotations - solange sie sich nicht ändert, kann die
        ' gecachte Basis wiederverwendet werden. Friend: der Editor nutzt sie auch als
        ' Gültigkeitsstempel der vorgewärmten Retusche-Live-Puffer.
        ''' <summary>Kulturunabhaengige Textform eines Schluesselbestandteils. String.Join ruft sonst
        ''' das implizite ToString auf, und das formatiert Single/Double nach der aktuellen Kultur -
        ''' "0,5" hier und "0.5" dort. Der Schluessel ist zwar nur sitzungsintern, aber ein
        ''' Kulturwechsel zur Laufzeit (Spracheinstellung) wuerde den Cache stillschweigend
        ''' entwerten oder - schlimmer - zwei verschiedene Einstellungen gleich benennen.</summary>
        Private Shared Function KeyPart(value As Object) As String
            If value Is Nothing Then Return ""
            Dim f = TryCast(value, IFormattable)
            If f IsNot Nothing Then Return f.ToString(Nothing, Globalization.CultureInfo.InvariantCulture)
            Return value.ToString()
        End Function

        Friend Shared Function ComputeBaseKey(adj As ImageAdjustments) As String
            Return ComputeBaseKeyCore(adj, includeMasks:=True)
        End Function

        ''' <summary>Derselbe Schluessel OHNE den Maskenanteil - fuer den Zwischenstand vor den
        ''' Maskenebenen. Beide kommen aus DEMSELBEN Bauplan, damit sie nicht auseinanderlaufen
        ''' koennen: ein neues Feld steht sofort in beiden.</summary>
        Private Shared Function ComputeBaseKeyBeforeMasks(adj As ImageAdjustments) As String
            Return ComputeBaseKeyCore(adj, includeMasks:=False)
        End Function

        ''' <summary>Schluessel des Tone-Caches. Detail-/Effektregler werden neutralisiert;
        ''' Geometrie und jede Ton-/Farbentscheidung bleiben im gemeinsamen Bauplan enthalten.</summary>
        Private Shared Function ComputeToneCacheKey(adj As ImageAdjustments) As String
            Dim tone = adj.Clone()
            NeutralizeDetailStages(tone)
            Return ComputeBaseKeyBeforeMasks(tone)
        End Function

        ''' <summary>Setzt alle Regler der raeumlichen Details und Effekte
        ''' (ApplyDetailAdjustmentStagesCore) auf ihren Ausgangswert. Die Liste muss Stufe fuer
        ''' Stufe dazu passen, siehe ComputeToneCacheKey.</summary>
        Private Shared Sub NeutralizeDetailStages(tone As ImageAdjustments)
            Dim neutral = New ImageAdjustments()
            tone.Clarity = neutral.Clarity : tone.Structure = neutral.Structure : tone.StructureVersion = neutral.StructureVersion : tone.Haze = neutral.Haze
            tone.HazeModel = neutral.HazeModel
            tone.NoiseReduction = neutral.NoiseReduction : tone.NoiseReductionMethod = neutral.NoiseReductionMethod
            tone.NoiseReductionDetail = neutral.NoiseReductionDetail : tone.Blur = neutral.Blur
            ' Das Farbrauschen bleibt im Schluessel: es laeuft VOR der Punktkette, gehoert also zum Tonstand.
            tone.FarbrauschGrob = neutral.FarbrauschGrob
            tone.ColorNoiseCoarseScale = neutral.ColorNoiseCoarseScale : tone.ColorNoiseAdd = neutral.ColorNoiseAdd
            tone.DustScratches = neutral.DustScratches : tone.Glow = neutral.Glow
            tone.Sharpness = neutral.Sharpness : tone.SharpenRadius = neutral.SharpenRadius
            tone.SharpenDetail = neutral.SharpenDetail : tone.SharpenMasking = neutral.SharpenMasking
            tone.SharpenMethod = neutral.SharpenMethod : tone.SharpnessAtOutputScale = neutral.SharpnessAtOutputScale
            tone.SharpenNoiseThreshold = neutral.SharpenNoiseThreshold
            tone.SharpenNoiseThresholdModel = neutral.SharpenNoiseThresholdModel
            tone.SharpenDeconvolutionModel = neutral.SharpenDeconvolutionModel
            tone.TransparentEdgeModel = neutral.TransparentEdgeModel
            tone.Vignette = neutral.Vignette : tone.VignetteTransition = neutral.VignetteTransition
            tone.VignetteRoundness = neutral.VignetteRoundness : tone.VignetteFeather = neutral.VignetteFeather
            tone.VignetteCenterX = neutral.VignetteCenterX : tone.VignetteCenterY = neutral.VignetteCenterY
            tone.VignetteStyle = neutral.VignetteStyle
            tone.TiltShiftAmount = neutral.TiltShiftAmount : tone.TiltShiftAngle = neutral.TiltShiftAngle
            tone.TiltShiftCenterX = neutral.TiltShiftCenterX : tone.TiltShiftCenterY = neutral.TiltShiftCenterY
            tone.TiltShiftFocus = neutral.TiltShiftFocus : tone.TiltShiftTransition = neutral.TiltShiftTransition
            ' Die Erweiterungen rechnen um die Koernung herum, gehoeren also zu den Detailstufen.
            tone.ExtensionSettings = neutral.ExtensionSettings
            tone.Grain = neutral.Grain : tone.GrainSize = neutral.GrainSize
            tone.GrainFrequency = neutral.GrainFrequency : tone.GrainColor = neutral.GrainColor
            tone.GrainModel = neutral.GrainModel
            tone.AddNoise = neutral.AddNoise
            If String.Equals(If(tone.FilterPreset, "").Trim(), "weich", StringComparison.OrdinalIgnoreCase) Then
                tone.FilterPreset = "" : tone.FilterStrength = 0
            End If
        End Sub

        ' ── Zwischenspeicher nach Geometrie und Farbrauschen ─────────────────────
        '
        ' Der Tonspeicher haelt den Stand NACH der Punktkette. Ein Zug an Belichtung, Kurve oder
        ' Farbmischer verfehlt ihn also jedesmal und rechnete bis hierher auch das Farbrauschen neu,
        ' obwohl dessen Eingabe gleich blieb: im Betrieb gemessen 313 ms im Mittel je Vorschau,
        ' hoechstens 1066 ms. Dieser Speicher haelt den Stand dazwischen. Ein Eintrag je Quelle, weil
        ' Vorschau und Zoom-Detail abwechselnd mit verschiedenen Quellen kommen (wie
        ' FindLocalToneBase); gueltig nur fuer dieselbe Quelle mit demselben Aenderungsstempel wie
        ' Basis-, Detail- und Tonspeicher.
        '
        ' Der Schluessel ist der Schluessel vor den Masken, in dem alle Stufen NACH dem Farbrauschen
        ' auf ihren Ausgangswert gesetzt sind. Wie beim Tonspeicher ist die Richtung des Irrtums
        ' gutartig: ein Regler der Punktkette, der hier nicht neutralisiert wird, kostet nur einen
        ' Treffer; Geometrie und Farbrauschen bleiben unangetastet im Schluessel.

        ''' <summary>Ein gemerkter Stand nach Geometrie und Farbrauschen.</summary>
        Private NotInheritable Class ColorNoiseState
            ''' <summary>Nur die Identitaet der Quelle; schwach gehalten, damit ein gemerkter Eintrag
            ''' kein fremdes Bild am Leben haelt.</summary>
            Public Source As WeakReference(Of SKBitmap)
            Public Stamp As Long
            Public Key As String
            Public Bitmap As SKBitmap
        End Class

        ''' <summary>Vorschau, Zugvorschau und Zoom-Detail; mehr Quellen wechseln sich nicht ab.</summary>
        Private Const ColorNoiseStateCount As Integer = 3
        ''' <summary>Hoechstens so viel Speicher fuer alle Eintraege zusammen: ein Zoom-Detail mit
        ''' 8192 Punkten belegt allein rund 180 MB.</summary>
        Private Const ColorNoiseStateBudgetBytes As Long = 256L * 1024 * 1024
        Private Shared ReadOnly _colorNoiseStates As New List(Of ColorNoiseState)()
        Private Shared ReadOnly _colorNoiseStatesLock As New Object()

        ''' <summary>Lohnt und taugt der Zwischenspeicher fuer dieses Rezept? Ohne Farbrauschen und
        ''' ohne Farbsaum gibt es nichts zu sparen; mit aktivem Auswahl-Skopus braucht die Kette den
        ''' Stand nach der Geometrie als Vergleich, und der liegt hier nicht vor.
        '''
        ''' Der Farbsaum (ImageProcessorDefringe.vb) laeuft vor der Geometrie und steckt damit im
        ''' gemerkten Stand: ohne ihn rechnete jeder Schritt an Belichtung oder Farbe die Stufe neu,
        ''' gemessen rund 100 ms an einer Vorschau von 2560 Punkten.</summary>
        Private Shared Function ColorNoiseCacheApplies(adj As ImageAdjustments) As Boolean
            Return adj IsNot Nothing AndAlso Not adj.GlobalAdjustmentsHidden AndAlso
                   (adj.ColorNoiseReduction > 0 OrElse adj.DefringePurple) AndAlso Not SelectionScopeIsEnabled(adj)
        End Function

        ''' <summary>Schluessel des Zwischenspeichers nach dem Farbrauschen: die Detailstufen wie
        ''' beim Tonspeicher und dazu jede Stufe der Punktkette neutralisiert.</summary>
        Private Shared Function ComputeColorNoiseCacheKey(adj As ImageAdjustments) As String
            Dim state = adj.Clone()
            NeutralizeDetailStages(state)
            Dim neutral = New ImageAdjustments()
            ' Die Lichter laufen nach dem Farbrauschen, vor der Punktkette.
            state.LightSources = New List(Of LightSource)() : state.LightAmbient = neutral.LightAmbient
            state.Exposure = neutral.Exposure : state.Brightness = neutral.Brightness : state.Contrast = neutral.Contrast
            state.ContrastPivotVersion = neutral.ContrastPivotVersion
            state.Saturation = neutral.Saturation : state.SaturationVersion = neutral.SaturationVersion : state.Vibrance = neutral.Vibrance
            state.Highlights = neutral.Highlights : state.ToneRuleVersion = neutral.ToneRuleVersion
            state.HighlightsShapeVersion = neutral.HighlightsShapeVersion
            state.HighlightsChromaVersion = neutral.HighlightsChromaVersion
            state.ShadowsLevel = neutral.ShadowsLevel : state.ShadowsGainVersion = neutral.ShadowsGainVersion
            state.Midtones = neutral.Midtones : state.MidtonesVersion = neutral.MidtonesVersion
            state.Whites = neutral.Whites : state.WhitesShapeVersion = neutral.WhitesShapeVersion : state.Blacks = neutral.Blacks
            state.BlacksShapeVersion = neutral.BlacksShapeVersion
            state.ExposureShapeVersion = neutral.ExposureShapeVersion
            state.ToneRestoreVersion = neutral.ToneRestoreVersion
            state.Temperature = neutral.Temperature : state.Tint = neutral.Tint
            state.WhiteBalanceModel = neutral.WhiteBalanceModel
            state.WhiteBalanceAnchorX = neutral.WhiteBalanceAnchorX : state.WhiteBalanceAnchorY = neutral.WhiteBalanceAnchorY
            state.WhiteBalanceCamera = neutral.WhiteBalanceCamera : state.WhiteBalanceBakedGains = neutral.WhiteBalanceBakedGains
            state.WhiteBalanceKelvin = neutral.WhiteBalanceKelvin : state.WhiteBalanceKelvinTint = neutral.WhiteBalanceKelvinTint
            state.ProfileTableOrderVersion = neutral.ProfileTableOrderVersion
            state.CalibrationRedHue = neutral.CalibrationRedHue : state.CalibrationRedSaturation = neutral.CalibrationRedSaturation
            state.CalibrationGreenHue = neutral.CalibrationGreenHue : state.CalibrationGreenSaturation = neutral.CalibrationGreenSaturation
            state.CalibrationBlueHue = neutral.CalibrationBlueHue : state.CalibrationBlueSaturation = neutral.CalibrationBlueSaturation
            state.CalibrationShadowTint = neutral.CalibrationShadowTint
            state.ChannelMixerRedRed = neutral.ChannelMixerRedRed : state.ChannelMixerRedGreen = neutral.ChannelMixerRedGreen
            state.ChannelMixerRedBlue = neutral.ChannelMixerRedBlue : state.ChannelMixerRedConstant = neutral.ChannelMixerRedConstant
            state.ChannelMixerGreenRed = neutral.ChannelMixerGreenRed : state.ChannelMixerGreenGreen = neutral.ChannelMixerGreenGreen
            state.ChannelMixerGreenBlue = neutral.ChannelMixerGreenBlue : state.ChannelMixerGreenConstant = neutral.ChannelMixerGreenConstant
            state.ChannelMixerBlueRed = neutral.ChannelMixerBlueRed : state.ChannelMixerBlueGreen = neutral.ChannelMixerBlueGreen
            state.ChannelMixerBlueBlue = neutral.ChannelMixerBlueBlue : state.ChannelMixerBlueConstant = neutral.ChannelMixerBlueConstant
            state.ChannelMixerMonochrome = neutral.ChannelMixerMonochrome
            state.ChannelMixerGrayRed = neutral.ChannelMixerGrayRed : state.ChannelMixerGrayGreen = neutral.ChannelMixerGrayGreen
            state.ChannelMixerGrayBlue = neutral.ChannelMixerGrayBlue : state.ChannelMixerGrayConstant = neutral.ChannelMixerGrayConstant
            state.GradientMapShadowColor = neutral.GradientMapShadowColor
            state.GradientMapHighlightColor = neutral.GradientMapHighlightColor : state.GradientMapAmount = neutral.GradientMapAmount
            state.PosterizeLevels = neutral.PosterizeLevels : state.ThresholdLevel = neutral.ThresholdLevel
            state.CurveRgbPoints = neutral.CurveRgbPoints : state.CurveRedPoints = neutral.CurveRedPoints
            state.CurveGreenPoints = neutral.CurveGreenPoints : state.CurveBluePoints = neutral.CurveBluePoints
            state.CurveLuminancePoints = neutral.CurveLuminancePoints
            state.RedHue = neutral.RedHue : state.RedSaturation = neutral.RedSaturation : state.RedLuminance = neutral.RedLuminance
            state.OrangeHue = neutral.OrangeHue : state.OrangeSaturation = neutral.OrangeSaturation : state.OrangeLuminance = neutral.OrangeLuminance
            state.YellowHue = neutral.YellowHue : state.YellowSaturation = neutral.YellowSaturation : state.YellowLuminance = neutral.YellowLuminance
            state.GreenHue = neutral.GreenHue : state.GreenSaturation = neutral.GreenSaturation : state.GreenLuminance = neutral.GreenLuminance
            state.AquaHue = neutral.AquaHue : state.AquaSaturation = neutral.AquaSaturation : state.AquaLuminance = neutral.AquaLuminance
            state.BlueHue = neutral.BlueHue : state.BlueSaturation = neutral.BlueSaturation : state.BlueLuminance = neutral.BlueLuminance
            state.PurpleHue = neutral.PurpleHue : state.PurpleSaturation = neutral.PurpleSaturation : state.PurpleLuminance = neutral.PurpleLuminance
            state.MagentaHue = neutral.MagentaHue : state.MagentaSaturation = neutral.MagentaSaturation : state.MagentaLuminance = neutral.MagentaLuminance
            state.MixerVersion = neutral.MixerVersion
            state.PointColors = neutral.PointColors
            state.ColorGradeShadowHue = neutral.ColorGradeShadowHue : state.ColorGradeShadowSaturation = neutral.ColorGradeShadowSaturation
            state.ColorGradeShadowLuminance = neutral.ColorGradeShadowLuminance
            state.ColorGradeMidtoneHue = neutral.ColorGradeMidtoneHue : state.ColorGradeMidtoneSaturation = neutral.ColorGradeMidtoneSaturation
            state.ColorGradeMidtoneLuminance = neutral.ColorGradeMidtoneLuminance
            state.ColorGradeHighlightHue = neutral.ColorGradeHighlightHue : state.ColorGradeHighlightSaturation = neutral.ColorGradeHighlightSaturation
            state.ColorGradeHighlightLuminance = neutral.ColorGradeHighlightLuminance
            state.ColorGradeGlobalHue = neutral.ColorGradeGlobalHue : state.ColorGradeGlobalSaturation = neutral.ColorGradeGlobalSaturation
            state.ColorGradeGlobalLuminance = neutral.ColorGradeGlobalLuminance
            state.ColorGradeBalance = neutral.ColorGradeBalance : state.ColorGradeBlending = neutral.ColorGradeBlending
            state.NegativeEnabled = neutral.NegativeEnabled : state.NegativeMonochrome = neutral.NegativeMonochrome
            state.NegativeBaseColor = neutral.NegativeBaseColor : state.NegativeDensityColor = neutral.NegativeDensityColor
            state.NegativeGamma = neutral.NegativeGamma : state.NegativeModel = neutral.NegativeModel
            state.NegativeGrayBalance = neutral.NegativeGrayBalance
            ' Die Farbvorgaben sind eine Matrix der Punktkette; "weich" hat NeutralizeDetailStages schon geleert.
            state.FilterPreset = neutral.FilterPreset : state.FilterStrength = neutral.FilterStrength
            state.LutPath = neutral.LutPath : state.LutStrength = neutral.LutStrength
            Return ComputeBaseKeyBeforeMasks(state)
        End Function

        ''' <summary>Eine Abschrift des gemerkten Stands fuer genau diese Quelle, diesen Stempel und
        ''' diesen Schluessel, oder Nothing. Die Abschrift gehoert dem Aufrufer; der Eintrag selbst
        ''' bleibt unangetastet.</summary>
        Private Shared Function TakeColorNoiseState(source As SKBitmap, stamp As Long, key As String) As SKBitmap
            SyncLock _colorNoiseStatesLock
                For i = 0 To _colorNoiseStates.Count - 1
                    Dim entry = _colorNoiseStates(i)
                    Dim target As SKBitmap = Nothing
                    If Not entry.Source.TryGetTarget(target) OrElse Not Object.ReferenceEquals(target, source) Then Continue For
                    If entry.Stamp <> stamp OrElse Not String.Equals(entry.Key, key, StringComparison.Ordinal) Then Return Nothing
                    ' Nach vorn: die Eintraege stehen nach letzter Nutzung.
                    _colorNoiseStates.RemoveAt(i)
                    _colorNoiseStates.Insert(0, entry)
                    Return CloneBitmap(entry.Bitmap)
                Next
            End SyncLock
            Return Nothing
        End Function

        ''' <summary>Merkt eine Abschrift von <paramref name="state"/> als Stand nach Geometrie und
        ''' Farbrauschen fuer diese Quelle. Ein vorhandener Eintrag derselben Quelle wird ersetzt;
        ''' danach faellt, was ueber Zahl oder Speicherrahmen hinausgeht, ab dem am laengsten nicht
        ''' benutzten.</summary>
        Private Shared Sub RememberColorNoiseState(source As SKBitmap, stamp As Long, key As String, state As SKBitmap)
            If source Is Nothing OrElse state Is Nothing Then Return
            Dim bytes = CLng(state.RowBytes) * state.Height
            If bytes > ColorNoiseStateBudgetBytes Then Return
            Dim copy = CloneBitmap(state)
            If copy Is Nothing Then Return
            SyncLock _colorNoiseStatesLock
                For i = _colorNoiseStates.Count - 1 To 0 Step -1
                    Dim target As SKBitmap = Nothing
                    Dim entry = _colorNoiseStates(i)
                    ' Dieselbe Quelle oder eine, die es nicht mehr gibt: weg damit.
                    If Not entry.Source.TryGetTarget(target) OrElse Object.ReferenceEquals(target, source) Then
                        entry.Bitmap.Dispose()
                        _colorNoiseStates.RemoveAt(i)
                    End If
                Next
                _colorNoiseStates.Insert(0, New ColorNoiseState With {
                    .Source = New WeakReference(Of SKBitmap)(source), .Stamp = stamp, .Key = key, .Bitmap = copy})
                Dim total = 0L
                For i = 0 To _colorNoiseStates.Count - 1
                    Dim entry = _colorNoiseStates(i)
                    total += CLng(entry.Bitmap.RowBytes) * entry.Bitmap.Height
                    If i >= ColorNoiseStateCount OrElse total > ColorNoiseStateBudgetBytes Then
                        For j = _colorNoiseStates.Count - 1 To i Step -1
                            _colorNoiseStates(j).Bitmap.Dispose()
                            _colorNoiseStates.RemoveAt(j)
                        Next
                        Exit For
                    End If
                Next
            End SyncLock
        End Sub

        ''' <summary>Entsorgt alle Eintraege; gerufen mit dem Leeren des Basis-Caches.</summary>
        Private Shared Sub ClearColorNoiseStates()
            SyncLock _colorNoiseStatesLock
                For Each entry In _colorNoiseStates
                    entry.Bitmap.Dispose()
                Next
                _colorNoiseStates.Clear()
            End SyncLock
        End Sub

        ''' <summary>Die Farbtabellen des Kameraprofils in der Punktkette (ImageProcessorProfileTables.vb).</summary>
        Private Shared Function ProfileTableOrderKey(adj As ImageAdjustments) As String
            If adj.ProfileTableOrderVersion < 1 OrElse Not adj.ProfileTableOrderMatters() Then Return "0"
            Return $"{adj.ProfileTableOrderVersion}:{adj.CameraProfile}:{adj.CameraProfileDigest}:{adj.CameraProfileToneCurve}"
        End Function

        Private Shared Function ComputeBaseKeyCore(adj As ImageAdjustments, includeMasks As Boolean) As String
            ' HasActiveSelection und ihre editierbare Display-Maske sind reine UI-Zustände. Seit
            ' Auswahlkorrekturen als persistente MaskedAdjustmentLayers gespeichert werden, wirken
            ' sie nur noch dann direkt auf die globale Pixelpipeline, wenn der explizite Legacy-
            ' SelectionScopeEnabled gesetzt ist. Die UI-Auswahl trotzdem in den Base-Key aufzunehmen
            ' machte den Cache unmittelbar nach jedem Zauberstab-/Lasso-Klick scheinbar veraltet,
            ' obwohl sich kein Bildpixel geändert hatte. Ein danach platziertes Objekt konnte deshalb
            ' nie als Region gerendert werden und war nur im Selektions-Ghost zu sehen.
            Dim selectionScopeKey = If(adj.SelectionScopeEnabled,
                String.Join(",", New Object() {
                    adj.SelectionXPercent, adj.SelectionYPercent,
                    adj.SelectionWidthPercent, adj.SelectionHeightPercent, adj.SelectionShapeMode,
                    adj.SelectionMaskLeft, adj.SelectionMaskTop, adj.SelectionMaskRight, adj.SelectionMaskBottom,
                    SelectionRasterFingerprint(adj), adj.SelectionFeatherPixels
                }.Select(AddressOf KeyPart)), "")
            ' JEDES Feld, das ProcessBitmapBase liest, MUSS hier stehen: die
            ' Untergruppen-Regler SharpenRadius/SharpenDetail, NoiseReductionDetail, GrainSize/
            ' GrainFrequency und VignetteStyle fehlten - wer NUR so einen Regler bewegte, bekam
            ' das gecachte alte Bild zurueck ("Regler macht nix"), und Patch-Renderer
            ' komponierten auf veralteter Basis. Das gilt auch fuer APP-WEITE Render-Schalter,
            ' nicht nur adj-Felder - wer einen einfuehrt, muss ihn hier eintragen.
            Return String.Join("|", New Object() {
                adj.Exposure, adj.ExposureInSource, adj.ChainExposureInRawStage(), adj.KneeInSource, adj.SourceFromRawStage, adj.ContrastPivotInSource, adj.StartExposureInSource, adj.RampBlackShareInSource, If(adj.ShadowSaturationInSource IsNot Nothing, 1, 0), adj.Brightness, adj.Contrast, adj.ContrastPivotVersion, adj.Saturation, adj.SaturationVersion, adj.Highlights, adj.ToneRuleVersion, adj.HighlightsShapeVersion, adj.HighlightsChromaVersion, adj.ShadowsLevel, adj.ShadowsGainVersion,
                adj.Midtones, adj.MidtonesVersion,
                adj.Whites, adj.WhitesShapeVersion, adj.Blacks, adj.BlacksShapeVersion, adj.ExposureShapeVersion, adj.ToneRestoreVersion, adj.Temperature, adj.Tint, adj.Sharpness, adj.SharpenRadius, adj.SharpenDetail,
                adj.SharpnessAtOutputScale,
                adj.WhiteBalanceModel, adj.WhiteBalanceAnchorX, adj.WhiteBalanceAnchorY, adj.WhiteBalanceCamera, adj.WhiteBalanceBakedGains,
                adj.WhiteBalanceKelvin, adj.WhiteBalanceKelvinTint, ProfileTableOrderKey(adj),
                adj.SharpenMasking, adj.SharpenMethod, adj.SharpenNoiseThreshold, adj.SharpenNoiseThresholdModel, adj.SharpenDeconvolutionModel,
                adj.TransparentEdgeModel,
                adj.NoiseReduction, adj.NoiseReductionMethod, adj.NoiseReductionDetail, adj.Blur, adj.ColorNoiseReduction,
                adj.ColorNoiseModel, adj.FarbrauschGrob, adj.ColorNoiseCoarseScale,
                adj.ColorNoiseAdd,
                adj.DustScratches, adj.Haze, adj.HazeModel, adj.AddNoise, adj.[Structure], adj.StructureVersion, adj.Glow,
                adj.PerspectiveHorizontal, adj.PerspectiveVertical, adj.PerspectiveAspect, adj.PerspectiveScale,
                adj.PerspectiveCorner0X, adj.PerspectiveCorner0Y, adj.PerspectiveCorner1X, adj.PerspectiveCorner1Y,
                adj.PerspectiveCorner2X, adj.PerspectiveCorner2Y, adj.PerspectiveCorner3X, adj.PerspectiveCorner3Y,
                ImageWarpSignature(adj.ImageWarp),
adj.CalibrationRedHue, adj.CalibrationRedSaturation,
                adj.CalibrationGreenHue, adj.CalibrationGreenSaturation,
                adj.CalibrationBlueHue, adj.CalibrationBlueSaturation, adj.CalibrationShadowTint,
                adj.ChannelMixerRedRed, adj.ChannelMixerRedGreen, adj.ChannelMixerRedBlue, adj.ChannelMixerRedConstant,
                adj.ChannelMixerGreenRed, adj.ChannelMixerGreenGreen, adj.ChannelMixerGreenBlue, adj.ChannelMixerGreenConstant,
                adj.ChannelMixerBlueRed, adj.ChannelMixerBlueGreen, adj.ChannelMixerBlueBlue, adj.ChannelMixerBlueConstant,
                adj.ChannelMixerMonochrome, adj.ChannelMixerGrayRed, adj.ChannelMixerGrayGreen, adj.ChannelMixerGrayBlue,
                adj.ChannelMixerGrayConstant,
                adj.GradientMapShadowColor, adj.GradientMapHighlightColor, adj.GradientMapAmount,
                adj.PosterizeLevels, adj.ThresholdLevel,
                                adj.Vibrance, adj.Vignette, adj.VignetteTransition, adj.VignetteRoundness, adj.VignetteFeather,
                adj.VignetteCenterX, adj.VignetteCenterY, adj.VignetteStyle,
                adj.TiltShiftAmount, adj.TiltShiftCenterX, adj.TiltShiftCenterY, adj.TiltShiftAngle,
                adj.TiltShiftFocus, adj.TiltShiftTransition,
                LightSourcesKey(adj),
                ExtensionsKey(adj),
                adj.Grain, adj.GrainSize, adj.GrainFrequency, adj.GrainColor, adj.GrainModel, adj.Clarity,
                adj.NegativeEnabled, adj.NegativeMonochrome, adj.NegativeBaseColor, adj.NegativeDensityColor, adj.NegativeGamma,
                adj.NegativeModel, adj.NegativeGrayBalance,
                adj.CurveRgbPoints, adj.CurveRedPoints, adj.CurveGreenPoints, adj.CurveBluePoints, adj.CurveLuminancePoints,
                adj.RedHue, adj.RedSaturation, adj.RedLuminance, adj.OrangeHue, adj.OrangeSaturation, adj.OrangeLuminance,
                adj.YellowHue, adj.YellowSaturation, adj.YellowLuminance, adj.GreenHue, adj.GreenSaturation, adj.GreenLuminance,
                adj.AquaHue, adj.AquaSaturation, adj.AquaLuminance, adj.BlueHue, adj.BlueSaturation, adj.BlueLuminance,
                adj.PurpleHue, adj.PurpleSaturation, adj.PurpleLuminance, adj.MagentaHue, adj.MagentaSaturation, adj.MagentaLuminance,
                adj.MixerVersion,
                adj.PointColors,
                adj.ColorGradeShadowHue, adj.ColorGradeShadowSaturation, adj.ColorGradeShadowLuminance,
                adj.ColorGradeMidtoneHue, adj.ColorGradeMidtoneSaturation, adj.ColorGradeMidtoneLuminance,
                adj.ColorGradeHighlightHue, adj.ColorGradeHighlightSaturation, adj.ColorGradeHighlightLuminance,
                adj.ColorGradeGlobalHue, adj.ColorGradeGlobalSaturation, adj.ColorGradeGlobalLuminance,
                adj.ColorGradeBalance, adj.ColorGradeBlending,
                adj.RotationDegrees, adj.StraightenDegrees, adj.StraightenExpandCanvas, adj.StraightenAutoCrop, adj.FlipHorizontal, adj.FlipVertical,
                adj.CropLeftPercent, adj.CropTopPercent, adj.CropRightPercent, adj.CropBottomPercent,
                adj.ResizeWidth, adj.ResizeHeight, adj.LockResizeAspect, adj.ResizeFitInsideBox, adj.ResizeScalePercent, adj.NoResizeUpscale, adj.ResizeInterpolation,
                adj.CanvasWidth, adj.CanvasHeight, adj.LockCanvasAspect, adj.CanvasAnchor, adj.CanvasBackgroundColor,
                GeometryOperationsKey(adj.GeometryOperations),
                adj.SourceWidthPixels, adj.SourceHeightPixels,
                adj.DefringePurple,
                adj.FilterPreset, adj.FilterStrength, CubeLutKeyPart(adj.LutPath), adj.LutStrength,
                adj.SelectionScopeEnabled, selectionScopeKey,
                adj.GlobalAdjustmentsHidden,
                If(includeMasks, PersistentMasksFingerprint(adj), "-"),
                If(includeMasks, RestoreOriginKeyPart(adj), "-"),
                adj.WorkingImageVersion
            }.Select(AddressOf KeyPart))
        End Function

        ' GeometryOperations ist das Rezept. Die alte Feldgruppe bleibt nur als Einlese- und
        ' Live-Vorschauformat bestehen; sie darf den Cache niemals unsichtbar umgehen.
        '
        ' JEDES Feld, das eine Stufe der Kette liest, gehoert hier hinein - auch die drei Schalter
        ' der Groessenaenderung (Verhaeltnis halten, in den Kasten einpassen, nicht vergroessern).
        ' Sie aendern das Ausgabemass (ApplyResize, ComputeResizeOutputSize); zwei Rezepte mit
        ' gleichem Zielmass, aber unterschiedlichen Schaltern bekaemen sonst denselben Schluessel
        ' und damit das Bild des jeweils anderen aus dem Zwischenspeicher.
        Friend Shared Function GeometryOperationsKey(operations As List(Of GeometryOperation)) As String
            If operations Is Nothing OrElse operations.Count = 0 Then Return ""
            Return String.Join(";", operations.Where(Function(operation) operation IsNot Nothing).Select(
                Function(operation)
                    Dim a = operation.Adjustments
                    If a Is Nothing Then Return If(operation.Kind, "")
                    Return String.Join(",", If(operation.Kind, ""), a.CropLeftPercent, a.CropTopPercent, a.CropRightPercent, a.CropBottomPercent,
                                       a.RotationDegrees, a.StraightenDegrees, a.StraightenExpandCanvas, a.StraightenAutoCrop, a.FlipHorizontal, a.FlipVertical,
                                       a.PerspectiveHorizontal, a.PerspectiveVertical, a.PerspectiveAspect, a.PerspectiveScale,
                                       a.PerspectiveCorner0X, a.PerspectiveCorner0Y, a.PerspectiveCorner1X, a.PerspectiveCorner1Y,
                                       a.PerspectiveCorner2X, a.PerspectiveCorner2Y, a.PerspectiveCorner3X, a.PerspectiveCorner3Y,
                                       ImageWarpSignature(a.ImageWarp), a.ResizeWidth, a.ResizeHeight, a.ResizeScalePercent,
                                       a.LockResizeAspect, a.ResizeFitInsideBox, a.NoResizeUpscale,
                                       a.ResizeInterpolation, a.CanvasWidth, a.CanvasHeight, a.CanvasAnchor, a.CanvasBackgroundColor)
                End Function))
        End Function

        ' Persistierte Schritte - die EINZIGE Quelle der Geometrie. Eine leere Liste heisst keine
        ' Geometrie; die alten oberen Felder werden von keiner Stufe mehr gelesen.
        ' Leere Liste EINMAL statt je Aufruf: die Punktabbildung fragt hier fuer JEDEN Punkt an, und
        ' bei einer projizierten Maske sind das Millionen. Eine neue Liste je Punkt war reiner
        ' Speicherdurchsatz - der haeufigste Fall (kein einziger Schritt) kommt jetzt ohne aus.
        Private Shared ReadOnly NoGeometrySteps As New List(Of GeometryOperation)()

        Private Shared Function GeometrySteps(adj As ImageAdjustments) As List(Of GeometryOperation)
            Dim operations = adj?.GeometryOperations
            If operations Is Nothing OrElse operations.Count = 0 Then Return NoGeometrySteps
            ' Der Normalfall ist eine Liste ohne Luecken; dann wird sie unveraendert
            ' weitergereicht. Gefiltert - und damit kopiert - wird nur, wenn wirklich ein
            ' unvollstaendiger Eintrag darin steht. Die Aufrufer lesen sie ausschliesslich.
            Dim usable = True
            For Each operation In operations
                If operation Is Nothing OrElse operation.Adjustments Is Nothing Then
                    usable = False
                    Exit For
                End If
            Next
            If usable Then Return operations
            Return operations.Where(Function(operation) operation IsNot Nothing AndAlso operation.Adjustments IsNot Nothing).ToList()
        End Function

        ''' <summary>Die Schritte fuer eine Quelle der Groesse <paramref name="sourceWidth"/> mal
        ''' <paramref name="sourceHeight"/>.
        '''
        ''' WOFUER: <c>resize</c> und <c>canvas</c> stehen in Pixeln des Raums, den
        ''' <c>SourceWidthPixels</c> nennt. Die Vorschau des Editors rechnet aber auf einer
        ''' verkleinerten Quelle (PreviewMaxDimension, beim Reglerzug noch kleiner), Betrachter und
        ''' Anzeigebild des Buendels ebenso. Liefen die Pixelzahlen dort unveraendert durch, stand
        ''' eine um einen Punkt vergroesserte Leinwand von 4949 um ein Vorschaubild von 2560, und
        ''' das Foto schrumpfte auf die Haelfte (Nutzerbefund). Alle anderen Arten stehen in
        ''' Prozent und wachsen von selbst mit; diese beiden werden hier im selben Verhaeltnis
        ''' mitgenommen, und zwar fuer Pixelweg, Massrechnung und Punktabbildung gemeinsam - sonst
        ''' saessen Objekte und Masken neben dem Bild.
        '''
        ''' Ohne Bezugsgroesse oder bei passender Quelle bleibt alles, wie es ist, und zwar ohne
        ''' jede Kopie: die Punktabbildung fragt hier fuer jeden Punkt einer Maske an.</summary>
        Private Shared Function GeometrySteps(adj As ImageAdjustments,
                                              sourceWidth As Integer, sourceHeight As Integer) As List(Of GeometryOperation)
            Dim steps = GeometrySteps(adj)
            If steps.Count = 0 Then Return steps
            Dim recipeWidth = adj.SourceWidthPixels, recipeHeight = adj.SourceHeightPixels
            If recipeWidth <= 0 OrElse recipeHeight <= 0 OrElse sourceWidth <= 0 OrElse sourceHeight <= 0 Then Return steps
            If sourceWidth = recipeWidth AndAlso sourceHeight = recipeHeight Then Return steps
            Dim scaled = New List(Of GeometryOperation)(steps)
            ScaleGeometryStepsForSource(scaled, sourceWidth / CSng(recipeWidth), sourceHeight / CSng(recipeHeight))
            Return scaled
        End Function

        ''' <summary>Fingerabdruck EINER Maske. Ausgelagert, weil neben dem Basis-Schlüssel auch der
        ''' Deckungs-Speicher der Objekt-Ebenenmasken ihn braucht - zwei Listen derselben Felder
        ''' liefen auseinander, und dann gäbe eine der beiden Seiten nach einem Pinselstrich die
        ''' alte Maske zurück.
        '''
        ''' Verlaufsmasken tragen ihre Geometrie statt eines PNG - sie MUSS mit hinein, sonst bliebe
        ''' die Vorschau beim Ziehen der Griffe stehen (der Cache gäbe die alte Basis zurück, und das
        ''' Werkzeug „macht nichts"). Dasselbe gilt für die Pinselkorrektur eines Verlaufs: ohne sie
        ''' bliebe die Vorschau beim Malen stehen.</summary>
        ''' <remarks>Oeffentlich, weil auch die Miniatur im Ebenenpanel daran erkennt, dass sie neu
        ''' gezeichnet werden muss - zwei Fingerabdruecke fuer dieselbe Maske liefen unweigerlich
        ''' auseinander, und dann zeigte die Zeile die Maske von vorhin.</remarks>
        Public Shared Function MaskFingerprint(m As ImageMask) As String
            ' JEDER Bestandteil gehoert hinein, nicht nur der erste: sonst gaebe der Cache nach dem
            ' Anhaengen eines Verlaufs an dieselbe Maske das alte Bild zurueck, und das Werkzeug
            ' "macht nichts".
            ' Die DICHTE gehoert dazu: sie liegt an der Maske und nicht an einem Bestandteil, und
            ' ohne sie gaebe der Zwischenspeicher nach dem Verschieben des Reglers das alte Bild
            ' zurueck - der Regler "macht nichts".
            ' Die Verfeinerung der Kante nur, wenn sie an ist: ohne sie bleibt der Schluessel jeder
            ' Maske, was er war.
            Dim refine = If(m.EdgeRefineRadius > 0, ":r" & KeyPart(m.EdgeRefineRadius), "")
            Return String.Join(":", m.Id, m.SourceWidthPixels, m.SourceHeightPixels,
                               KeyPart(m.Density), m.IsDisabled, m.InvertResult) & refine & ":" &
                   String.Join("/", m.GetComponents().Select(AddressOf MaskComponentFingerprint))
        End Function

        ''' <summary>Der Fingerabdruck von Bildpunkten, die als Raster ODER als Speicherform
        ''' vorliegen - er haengt am INHALT, nicht an den Bytes einer Speicherform. Zwei Wege, die
        ''' dieselbe Form erzeugen, bekommen damit dieselbe Antwort, auch wenn ihre PNG-Bytes
        ''' verschieden waeren.
        '''
        ''' BEIDE Seiten kommen SO HEREIN, WIE SIE LIEGEN, und keine der beiden wird hier erzeugt.
        ''' Das ist der ganze Sinn dieser Funktion: der Schluessel entsteht bei JEDEM Render, und
        ''' auf den Schnellwegen (<see cref="TryCloneBaseCachedBitmap"/>, der Bereichsrender beim
        ''' Objektschieben) sogar je Mausbewegung, OHNE dass danach ueberhaupt gerechnet wird. Wer
        ''' hier die Eigenschaft <c>Raster</c> statt <c>StoredRaster</c> uebergibt, entpackt bei
        ''' jedem dieser Aufrufe das ganze PNG - bei 50 MP sind das rund 90 ms fuer einen Wert, der
        ''' auch aus der Zeichenkette zu haben ist. Und weil VB alle Argumente auswertet, bevor es
        ''' hierher springt, entscheidet allein die AUFRUFSTELLE darueber.
        '''
        ''' Liegt nur die Speicherform vor, zaehlt sie - ueber denselben gepufferten Weg wie
        ''' bisher. Zwei Masken mit gleichen Bildpunkten, von denen eine als Raster und eine als
        ''' PNG vorliegt, bekommen dabei verschiedene Werte; das kostet einen Neuaufbau zu viel,
        ''' nie ein falsches Bild.</summary>
        Private Shared Function StoredPixelsFingerprint(raster As AlphaRaster, storedPng As String) As String
            If raster IsNot Nothing Then Return raster.Fingerprint
            Return SelectionMaskFingerprint(storedPng)
        End Function

        ''' <summary>Der Fingerabdruck der aktiven Auswahlmaske - aus dem, was vorliegt, siehe
        ''' <see cref="StoredPixelsFingerprint"/>.</summary>
        Private Shared Function SelectionRasterFingerprint(adj As ImageAdjustments) As String
            If adj Is Nothing OrElse Not adj.HasSelectionMaskData Then Return "0"
            Return StoredPixelsFingerprint(adj.StoredSelectionMaskRaster, adj.StoredSelectionMaskPng)
        End Function

        Private Shared Function MaskComponentFingerprint(c As MaskComponent) As String
            Return String.Join(":", c.Mode, c.IsVisible, c.Left, c.Top, c.Right, c.Bottom, c.FeatherPixels,
                               c.Inverted, StoredPixelsFingerprint(c.StoredRaster, c.StoredPng),
                               If(c.GradientTwoSided, c.Kind & "TwoSided", c.Kind), KeyPart(c.GradientStartXPercent), KeyPart(c.GradientStartYPercent),
                               KeyPart(c.GradientEndXPercent), KeyPart(c.GradientEndYPercent),
                               KeyPart(c.GradientRadiusRatio), KeyPart(c.GradientFeatherPercent),
                               c.BrushLeft, c.BrushTop, c.BrushRight, c.BrushBottom,
                               StoredPixelsFingerprint(c.StoredBrushAddRaster, c.StoredBrushAddPng),
                               StoredPixelsFingerprint(c.StoredBrushSubtractRaster, c.StoredBrushSubtractPng))
        End Function

        Private Shared Function PersistentMasksFingerprint(adj As ImageAdjustments) As String
            Dim masks = If(adj.Masks, New List(Of ImageMask)()).
                Where(Function(m) m IsNot Nothing).
                Select(AddressOf MaskFingerprint)
            ' Ebenen IM OBJEKTSTAPEL gehören NICHT in den Basis-Schlüssel: die Basis-Stufe überspringt
            ' sie (ApplyMaskedAdjustmentLayers ohne onlyStackedAboveId), sie wirken erst im
            ' Objektdurchlauf. Stünden sie hier, würde jede Änderung an ihnen den Basis-Cache
            ' wegwerfen - und der Zug, der sie für die Live-Darstellung kurz weglässt, würde ihn
            ' gleich zweimal neu aufbauen.
            Dim backgroundLayers = If(adj.MaskedAdjustmentLayers, New List(Of MaskedAdjustmentLayer)()).
                Where(Function(l) l IsNot Nothing AndAlso String.IsNullOrEmpty(l.StackAboveAnnotationId)).ToList()
            Dim layers = backgroundLayers.
                Select(Function(l)
                           Dim values = If(l.Adjustments, New ImageAdjustments())
                           Dim pixelValues = ImageAdjustments.PixelAdjustmentProperties().
                               Select(Function(p) KeyPart(p.GetValue(values)))
                           ' IsMaskLayer und die DEKLARATIVE Füllung MÜSSEN mit in den Schlüssel: beide
                           ' liest ApplyMaskedAdjustmentLayers (Art der Füll-Wirkung bzw. Farbe/Verlauf).
                           ' Ohne sie lieferte der Basis-Cache nach einem erneuten Füllen dasselbe Bild
                           ' zurück - die ERSTE Füllung blieb sichtbar und liess sich nie ersetzen
                           ' (exakt die im Kopf von ComputeBaseKey beschriebene
                           ' Fehlerklasse "Regler macht nix").
                           ' Die Sichtbarkeit der GRUPPE gehört mit hinein: liegt die Korrektur in einer
                           ' Gruppe, entscheidet deren Auge mit darüber, ob sie gerendert wird
                           ' (IsMaskedLayerRenderVisible). Ohne sie war der Schlüssel vor und nach dem
                           ' Umschalten identisch - der Vollrender bekam die gecachte Basis zurück und
                           ' die Korrektur blieb sichtbar.
                           Dim groupVisible = adj.IsMaskedLayerRenderVisible(l)
                           Return String.Join(":", l.Id, l.MaskId, l.IsVisible, groupVisible, l.Opacity, l.GroupId,
                                              l.StackAboveAnnotationId,
                                              l.IsMaskLayer, l.RestoresOriginal, l.FillKind, l.FillColor, l.FillColor2,
                                              KeyPart(l.FillAngle), l.FillInverted,
                                              l.FillStops, KeyPart(l.FillScale), KeyPart(l.FillOffsetX),
                                              KeyPart(l.FillOffsetY), l.FillRepeat,
                                              KeyPart(l.StrokeWidth), l.StrokeColor, l.StrokePosition,
                                              KeyPart(l.StrokeHardness), l.StrokeSquareCorners, l.StrokeEdgeVersion,
                                              l.EffectsKey(),
                                              String.Join(",", pixelValues))
                       End Function)
            Dim layerKeys = String.Join(";", layers)
            ' Die Ebenen rechnen mit den Fassungen des Bildes, und die kann aus einer Ebene im
            ' Objektstapel stammen (ImageAdjustments.AdoptImageRecipeVersions), die oben fehlt.
            If backgroundLayers.Count > 0 Then layerKeys &= "|" & LayerRecipeVersionsKey(adj, backgroundLayers)
            Return String.Join(";", masks) & "|" & layerKeys
        End Function

        ''' <summary>Die Fassungen, mit denen die Maskenebenen des Hintergrunds rechnen. Eine Fassung,
        ''' deren Regler in keiner von ihnen wirkt, bleibt leer: sonst baute jede Aenderung an einem
        ''' Regler, der nur in einer Ebene im Objektstapel steht, die Basis umsonst neu. Bedingungen wie
        ''' in ImageAdjustments.AdoptImageRecipeVersions.</summary>
        Private Shared Function LayerRecipeVersionsKey(adj As ImageAdjustments, backgroundLayers As List(Of MaskedAdjustmentLayer)) As String
            Dim used = Function(acts As Func(Of ImageAdjustments, Boolean), versionOfImage As Func(Of ImageAdjustments, Integer?)) As Integer?
                           If Not backgroundLayers.Any(Function(l) l.Adjustments IsNot Nothing AndAlso acts(l.Adjustments)) Then Return Nothing
                           Return versionOfImage(adj)
                       End Function
            Return String.Join(",", New Integer?() {
                used(Function(a) a.ToneRuleMatters(), AddressOf ImageAdjustments.ToneRuleVersionOfImage),
                used(Function(a) a.ContrastPivotMatters(), AddressOf ImageAdjustments.ContrastPivotVersionOfImage),
                used(Function(a) a.HighlightsShapeMatters(), AddressOf ImageAdjustments.HighlightsShapeVersionOfImage),
                used(Function(a) a.HighlightsChromaMatters(), AddressOf ImageAdjustments.HighlightsChromaVersionOfImage),
                used(Function(a) a.ShadowsGainMatters(), AddressOf ImageAdjustments.ShadowsGainVersionOfImage),
                used(Function(a) a.MidtonesMatters(), AddressOf ImageAdjustments.MidtonesVersionOfImage),
                used(Function(a) a.SaturationMatters(), AddressOf ImageAdjustments.SaturationVersionOfImage),
                used(Function(a) a.WhitesShapeMatters(), AddressOf ImageAdjustments.WhitesShapeVersionOfImage),
                used(Function(a) a.BlacksShapeMatters(), AddressOf ImageAdjustments.BlacksShapeVersionOfImage),
                used(Function(a) a.ExposureShapeMatters(), AddressOf ImageAdjustments.ExposureShapeVersionOfImage),
                used(Function(a) a.ToneRestoreMatters(), AddressOf ImageAdjustments.ToneRestoreVersionOfImage),
                used(Function(a) a.MixerMatters(), AddressOf ImageAdjustments.MixerVersionOfImage),
                used(Function(a) a.ColorNoiseReduction > 0, AddressOf ImageAdjustments.ColorNoiseModelOfImage),
                used(Function(a) a.Haze > 0, AddressOf ImageAdjustments.HazeModelOfImage),
                used(Function(a) a.Grain > 0, AddressOf ImageAdjustments.GrainModelOfImage),
                used(Function(a) a.SharpenMethod = SharpenMethod.Deconvolution, AddressOf ImageAdjustments.SharpenDeconvolutionModelOfImage),
                used(Function(a) a.TransparentEdgeMatters(), AddressOf ImageAdjustments.TransparentEdgeModelOfImage),
                used(Function(a) a.StructureMatters(), AddressOf ImageAdjustments.StructureVersionOfImage)})
        End Function

        ''' <summary>Stabiler Fingerabdruck der Auswahlmaske für den Basis-Cache-Schlüssel.
        '''
        ''' Vorher stand hier nur die LÄNGE der Base64-Zeichenkette. Zwei verschiedene Masken mit
        ''' gleicher Bounding-Box und gleicher Länge bekamen damit denselben Cache-Schlüssel - die
        ''' zweite Vorschau lief dann mit dem selektiv gerechneten Ergebnis der ERSTEN Maske. Das ist
        ''' ein echter Bildfehler, kein Performance-Thema.
        '''
        ''' Und es war nicht selten: an 63 lasso-artigen Masken mit identischer Bounding-Box gemessen
        ''' teilten sich 90,5 % ihre Base64-Länge mit einer anderen Maske - PNG-Kompression
        ''' quantisiert die Längen stark (drei verschiedene Masken lagen auf exakt 1092 Zeichen).
        '''
        ''' Gemerkt werden die letzten MEHREREN Werte, nicht nur der letzte: ComputeBaseKey läuft bei
        ''' jedem Vorschaubild und geht dabei über ALLE Masken, und der Deckungs-Speicher der
        ''' Objekt-Ebenenmasken fragt gleich danach eine bestimmte noch einmal. Mit nur einem Platz
        ''' verdrängt jede Maske die vorige, und ab der zweiten Maske wird in jedem Frame über eine
        ''' womöglich megabytegroße Zeichenkette gehasht.</summary>
        Private Class MaskFingerprintEntry
            Public Property Source As String
            Public Property Value As String
        End Class

        Private Shared ReadOnly _maskFingerprints As New List(Of MaskFingerprintEntry)()
        Private Shared ReadOnly _maskFingerprintLock As New Object()
        Private Const MaskFingerprintSlots As Integer = 12

        Private Shared Function SelectionMaskFingerprint(maskBase64 As String) As String
            If String.IsNullOrEmpty(maskBase64) Then Return "0"
            SyncLock _maskFingerprintLock
                For i = 0 To _maskFingerprints.Count - 1
                    Dim entry = _maskFingerprints(i)
                    ' Referenzgleichheit zuerst: waehrend eines Reglerzugs ist es dieselbe Instanz.
                    If Object.ReferenceEquals(entry.Source, maskBase64) OrElse
                       String.Equals(entry.Source, maskBase64, StringComparison.Ordinal) Then
                        ' Nach vorn holen: der zuletzt gebrauchte Eintrag wird als naechstes wieder
                        ' gebraucht, und der aelteste faellt unten heraus.
                        _maskFingerprints.RemoveAt(i)
                        _maskFingerprints.Insert(0, entry)
                        Return entry.Value
                    End If
                Next

                Dim hash As String
                Using sha = Security.Cryptography.SHA256.Create()
                    hash = Convert.ToHexString(sha.ComputeHash(Text.Encoding.ASCII.GetBytes(maskBase64)))
                End Using
                _maskFingerprints.Insert(0, New MaskFingerprintEntry With {.Source = maskBase64, .Value = hash})
                While _maskFingerprints.Count > MaskFingerprintSlots
                    _maskFingerprints.RemoveAt(_maskFingerprints.Count - 1)
                End While
                Return hash
            End SyncLock
        End Function

        Private Shared Function ReplaceBitmap(oldBitmap As SKBitmap, newBitmap As SKBitmap) As SKBitmap
            If newBitmap Is Nothing OrElse Object.ReferenceEquals(oldBitmap, newBitmap) Then Return oldBitmap
            ' Mit dem alten Bild geht sein tiefer Begleiter (ImageProcessorDeep.vb).
            If DeepOf(oldBitmap) IsNot Nothing AndAlso DeepOf(newBitmap) Is Nothing Then NoteDeepLost("eine Stufe ohne tiefes Ergebnis")
            DropDeep(oldBitmap)
            oldBitmap.Dispose()
            Return newBitmap
        End Function

        ''' <summary>Wie <see cref="ReplaceBitmap"/>, aber für Ketten, die MIT DER FREMDEN QUELLE
        ''' beginnen dürfen: <paramref name="owned"/> sagt, ob das aktuelle Bild uns gehört und beim
        ''' Ersetzen entsorgt werden darf.
        '''
        ''' WARUM: Die Pixelkette begann an drei Stellen mit einem unbedingten Klon, damit jede Stufe
        ''' ihren Vorgänger entsorgen darf. Eine neutrale Stufe gibt ihre Quelle aber unverändert
        ''' zurück - bei einem Bild ohne gesetzte Regler wurde also dreimal das ganze Bild kopiert,
        ''' ohne dass sich ein Pixel ändert. Gemessen an 45 MP waren das 445 ms Grundlast, also genau
        ''' drei Vollkopien zu je rund 145 ms. Jetzt wird erst kopiert, wenn eine Stufe wirklich
        ''' etwas liefert; bleibt am Ende die Quelle stehen, klont der Aufrufer EINMAL.</summary>
        Private Shared Function ReplaceBitmapOwned(oldBitmap As SKBitmap, newBitmap As SKBitmap,
                                                   ByRef owned As Boolean) As SKBitmap
            If newBitmap Is Nothing OrElse Object.ReferenceEquals(oldBitmap, newBitmap) Then Return oldBitmap
            If DeepOf(oldBitmap) IsNot Nothing AndAlso DeepOf(newBitmap) Is Nothing Then NoteDeepLost("eine Stufe ohne tiefes Ergebnis")
            If owned Then
                DropDeep(oldBitmap)
                oldBitmap.Dispose()
            End If
            owned = True
            Return newBitmap
        End Function

        ''' <summary>Schlusspunkt einer <see cref="ReplaceBitmapOwned"/>-Kette: sorgt dafür, dass der
        ''' Aufrufer IMMER ein eigenes Bitmap bekommt. Hat keine Stufe etwas geändert, steht hier noch
        ''' die fremde Quelle und wird einmal kopiert.</summary>
        Private Shared Function TakeOwnership(bitmap As SKBitmap, owned As Boolean) As SKBitmap
            If owned OrElse bitmap Is Nothing Then Return bitmap
            Dim clone = CloneBitmap(bitmap)
            ' Die fremde Quelle behaelt ihr tiefes Bild, die Kopie bekommt ein eigenes.
            Dim deep = DeepOf(bitmap)
            If deep IsNot Nothing AndAlso clone IsNot Nothing Then AttachDeep(clone, CopyBitmap(deep))
            Return clone
        End Function

        ''' Kopiert den rohen Pixelspeicher eines Bgra8888-Bitmaps in ein verwaltetes Byte-Array, damit
        ''' Pixel-Loops per Array-Index statt über SkiaSharps P/Invoke-lastiges GetPixel/SetPixel
        ''' laufen können (bei mehreren Millionen Pixeln ein erheblicher Geschwindigkeitsunterschied).
        ''' Liefert False bei jedem anderen Farbformat - die Pipeline erzeugt Bitmaps praktisch immer
        ''' als Bgra8888 (siehe DecodeOriented), Aufrufer müssen für diesen seltenen Fall aber weiterhin
        ''' auf GetPixel/SetPixel zurückfallen können.
        Private Shared Function TryBorrowBgraBuffer(bmp As SKBitmap, ByRef buffer As Byte(), ByRef stride As Integer) As Boolean
            buffer = Nothing
            stride = 0
            If bmp Is Nothing OrElse bmp.ColorType <> SKColorType.Bgra8888 Then Return False
            stride = bmp.RowBytes
            Dim length = stride * bmp.Height
            If length <= 0 Then Return False
            buffer = New Byte(length - 1) {}
            Marshal.Copy(bmp.GetPixels(), buffer, 0, length)
            Return True
        End Function

        ''' <summary>Wie <see cref="TryBorrowRgbaLikeBuffer"/>, nimmt das Feld aber aus dem
        ''' <see cref="ArrayPool(Of Byte)"/> statt es neu anzulegen. Der Aufrufer MUSS es mit
        ''' <see cref="ReturnPooledBuffer"/> zurueckgeben, am besten in einem Finally.
        '''
        ''' <para>WARUM: "Borrow" im Namen der aelteren Fassung ist eine Untertreibung - sie legt ein
        ''' frisches Byte-Feld in BILDGROESSE an und kopiert das ganze Bitmap hinein. Bei einer
        ''' Vorschau von 9,85 Megapixeln sind das 39 MB je Aufruf, und zwar auf dem Large Object
        ''' Heap. ApplyLocalContrast holt sich zwei davon, legt ein drittes fuer die Ausgabe an und
        ''' kopiert am Ende zurueck: rund 156 MB belegt und 117 MB kopiert - je Aufruf, und die
        ''' Stufe laeuft zweimal je Render (Klarheit und Struktur).</para>
        '''
        ''' <para>Das Feld aus dem Pool ist NICHT genullt und meist GROESSER als angefordert. Beides
        ''' ist hier ohne Folgen, solange der Aufrufer mit der angeforderten Laenge rechnet und nicht
        ''' mit <c>buffer.Length</c> - genau daran wuerde ein Marshal.Copy sonst ueber das Bitmap
        ''' hinausschreiben.</para></summary>
        Private Shared Function TryRentRgbaLikeBuffer(bmp As SKBitmap, ByRef buffer As Byte(),
                                                      ByRef length As Integer,
                                                      ByRef stride As Integer,
                                                      ByRef ri As Integer, ByRef gi As Integer,
                                                      ByRef bi As Integer, ByRef ai As Integer) As Boolean
            buffer = Nothing
            length = 0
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
            length = stride * bmp.Height
            If length <= 0 Then
                length = 0
                Return False
            End If
            buffer = PlanePool(Of Byte).Rent(length)
            Marshal.Copy(bmp.GetPixels(), buffer, 0, length)
            Return True
        End Function

        ''' <summary>Ein Feld aus <see cref="TryRentRgbaLikeBuffer"/> oder aus einer eigenen
        ''' Anforderung zurueckgeben. Nothing ist erlaubt, damit der Finally-Zweig nicht pruefen
        ''' muss. NICHT genullt zurueckgeben: das kostet die Ersparnis wieder auf, und jeder Nutzer
        ''' beschreibt die Bytes, die er liest.</summary>
        Private Shared Sub ReturnPooledBuffer(buffer As Byte())
            If buffer IsNot Nothing Then PlanePool(Of Byte).Return(buffer)
        End Sub

        Private Shared Sub CommitBgraBuffer(bmp As SKBitmap, buffer As Byte())
            Marshal.Copy(buffer, 0, bmp.GetPixels(), buffer.Length)
        End Sub

        ''' <summary>Die Entpremultiplikation, die <c>SKBitmap.GetPixel</c> auf einem Premul-Bitmap
        ''' vornimmt - als Tabelle über alle 256 mal 256 Kombinationen aus Kanalwert und Alpha.
        '''
        ''' WARUM EINE TABELLE UND KEINE FORMEL: Wer eine Pixelschleife von GetPixel/SetPixel auf einen
        ''' Byte-Puffer umstellt, muss diese Umrechnung selbst machen - und sie muss BITGLEICH sein,
        ''' sonst ändert der Umbau das Bild an teiltransparenten Stellen. Gemessen über alle 65536
        ''' Kombinationen trifft keine der naheliegenden Formeln: das übliche <c>v * 255 \ a</c> weicht
        ''' in 15760 Fällen um eine Stufe ab, eine Nachbildung der Reziprok-Tabelle in fast allen. Die
        ''' Tabelle wird deshalb aus Skia SELBST erhoben statt nachgerechnet. Das bleibt auch dann
        ''' richtig, wenn ein SkiaSharp-Wechsel die Rundung ändert.
        '''
        ''' Kosten: einmalig rund 20 ms beim ERSTEN Bedarf (Lazy), danach ein Tabellenzugriff je Pixel.
        ''' Die Gegenrechnung: GetPixel/SetPixel kosteten in der mehrskaligen Entrauschung allein für
        ''' Ein- und Ausgang rund 4 s je Vorschaubild.</summary>
        Private Shared ReadOnly _unpremultiplyTable As New Lazy(Of Byte())(
            AddressOf BuildUnpremultiplyTable, Threading.LazyThreadSafetyMode.ExecutionAndPublication)

        Private Shared Function BuildUnpremultiplyTable() As Byte()
            Dim table = New Byte(256 * 256 - 1) {}
            ' Zeile = Alpha, Spalte = premultiplizierter Kanalwert. Auch die Fälle mit Wert über Alpha
            ' werden erhoben: sie kommen in sauber premultiplizierten Bildern nicht vor, können aber
            ' aus Rundung entstehen, und was Skia dort liefert, ist die maßgebliche Antwort.
            Using probe = New SKBitmap(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul)
                Dim stride = probe.RowBytes
                Dim raw = New Byte(stride * 256 - 1) {}
                For a = 0 To 255
                    For v = 0 To 255
                        Dim o = a * stride + v * 4
                        raw(o) = CByte(v) : raw(o + 1) = CByte(v) : raw(o + 2) = CByte(v) : raw(o + 3) = CByte(a)
                    Next
                Next
                Marshal.Copy(raw, 0, probe.GetPixels(), raw.Length)
                For a = 0 To 255
                    For v = 0 To 255
                        table(a * 256 + v) = probe.GetPixel(v, a).Red
                    Next
                Next
            End Using
            Return table
        End Function

        ''' <summary>Premultiplizierten Kanalwert zu dem Wert machen, den <c>GetPixel</c> melden würde.</summary>
        Private Shared Function UnpremultiplyByte(value As Byte, alpha As Byte) As Byte
            Return _unpremultiplyTable.Value(CInt(alpha) * 256 + CInt(value))
        End Function

        ''' <summary>Die Premultiplikation, die <c>SKBitmap.SetPixel</c> vornimmt: Skias
        ''' <c>SkMulDiv255Round</c>. Über alle 65536 Kombinationen gegen SetPixel geprüft, keine
        ''' Abweichung - hier ist die Formel exakt und eine Tabelle unnötig. Ein einfaches
        ''' <c>v * a \ 255</c> wäre es NICHT (31770 Abweichungen um je eine Stufe).
        ''' Überlaufsicher: der Zwischenwert bleibt unter 65536.</summary>
        Private Shared Function PremultiplyByte(value As Byte, alpha As Byte) As Byte
            Dim product = CInt(value) * CInt(alpha) + 128
            Return CByte((product + (product >> 8)) >> 8)
        End Function

        ''' <summary>NUR FUER DEN PRUEFSTAND: wahr schaltet die Wege der Geometrie, der Masken und
        ''' der Auswahl, die auf mehrere Kerne verteilt rechnen, auf ihren frueheren Lauf am Stueck
        ''' zurueck, ebenso das Verkleinern der Vorschau (ScalePreviewInBands) und das Setzen des
        ''' Alphatyps ohne Umzeichnen (RelabelOpaqueAsPremul). Die Pruefungen vergleichen damit beide
        ''' Wege Byte fuer Byte. Die Anwendung
        ''' setzt ihn nie.</summary>
        Friend Shared SerialGeometryForChecks As Boolean = False

        ' Ab dieser Pixelzahl lohnt der Thread-Overhead von Parallel.For. Darunter (Miniaturen,
        ' entartete Größen) bleibt es seriell.
        Private Const ParallelPixelThreshold As Integer = 65536

        ''' <summary>Führt eine zeilenweise Bildoperation über y = 0..height-1 aus - parallel, sobald sich
        ''' der Thread-Overhead lohnt, sonst seriell. Voraussetzung: Die Zeilen sind unabhängig, jeder
        ''' Aufruf schreibt nur in seine eigene Zeile und liest höchstens aus unveränderten Quellpuffern.
        ''' Dann ist das Ergebnis unabhängig von der Thread-Aufteilung bitgleich zum seriellen Lauf.
        '''
        ''' Unterhalb von <see cref="ParallelPixelThreshold"/> seriell. DER Hausstandard dafuer - auch fuer die ViewModels (FRIEND), damit es nicht zwei
        ''' Schwellen gibt, die auseinanderlaufen.</summary>
        Friend Shared Sub ForEachRow(width As Integer, height As Integer, body As Action(Of Integer))
            If height <= 0 Then Return
            If CLng(width) * height < ParallelPixelThreshold Then
                For y As Integer = 0 To height - 1
                    body(y)
                Next
            Else
                Parallel.For(0, height, body)
            End If
        End Sub

        ''' <summary>Identitätstabelle (Index -> Index) für den Alpha-Kanal von SKColorFilter.CreateTable.
        ''' Seit SkiaSharp 3.119 wirft die Überladung eine ArgumentNullException, wenn die Alpha-Tabelle
        ''' Nothing ist - früher stand Nothing für "Alpha unverändert lassen". Diese Tabelle stellt genau
        ''' dieses Verhalten wieder her und wird von Skia beim Bau des nativen Filters kopiert, ist also
        ''' gefahrlos gemeinsam nutzbar.</summary>
        Private Shared ReadOnly IdentityByteTable As Byte() = BuildIdentityByteTable()

        Private Shared Function BuildIdentityByteTable() As Byte()
            Dim table = New Byte(255) {}
            For i As Integer = 0 To 255
                table(i) = CByte(i)
            Next
            Return table
        End Function

        ''' <summary>Eine eigene Kopie desselben Bildes, Byte fuer Byte, fuer jeden Farbtyp. Ersatz fuer
        ''' <c>SKBitmap.Copy()</c>: das kostete gemessen bei 2048 x 1365 rund 22 ms, gleich ob
        ''' Bgra8888 oder Alpha8, ReadPixels in dasselbe Format 0,15 bis 0,7 ms (Kettenmessung zug,
        ''' "Nebenkosten"). Dasselbe Format heisst reine Speicherkopie, das Ergebnis ist also
        ''' dasselbe. Nothing bleibt Nothing; laesst sich das Bild nicht lesen, rechnet Copy().</summary>
        Friend Shared Function CopyBitmap(source As SKBitmap) As SKBitmap
            If source Is Nothing Then Return Nothing
            If source.Width <= 0 OrElse source.Height <= 0 Then Return source.Copy()
            Dim copy = New SKBitmap(source.Info)
            Using pixmap = source.PeekPixels()
                If pixmap IsNot Nothing AndAlso copy.GetPixels() <> IntPtr.Zero AndAlso
                   pixmap.ReadPixels(copy.Info, copy.GetPixels(), copy.RowBytes, 0, 0) Then
                    copy.NotifyPixelsChanged()
                    Return copy
                End If
            End Using
            copy.Dispose()
            Return source.Copy()
        End Function

        ''' <summary>Dasselbe wie <c>SKBitmap.ScalePixels</c>, in parallelen Baendern. Ersatz fuer
        ''' ScalePixels in der ganzen Anwendung.
        '''
        ''' ScalePixels zeichnet intern einen Bild-Shader mit der Skalierungsmatrix und Src auf eine
        ''' Flaeche ueber dem Ziel, auf EINEM Faden, und legt dafuer bei jedem Aufruf ein neues Bild
        ''' ueber die Quellpixel an. Hier derselbe Weg in Baendern mit je eigener Flaeche und
        ''' Ausschnitt (ein Ausschnitt aendert die Rechnung je Bildpunkt nicht), das Bild der Quelle
        ''' ohne Kopie ueber ihren Pixeln. Byte fuer Byte dasselbe (Kettenmessung modelle, masken;
        ''' Pruefung "Skalieren: der schnelle Weg ist bytegleich zu ScalePixels").
        '''
        ''' Bei gleicher Groesse kopiert ScalePixels nur (readPixels), und sind beide Seiten
        ''' unvormultipliziert, rechnet es einen eigenen Weg ohne Vormultiplizieren; beides bleibt
        ''' bei ScalePixels, ebenso jeder Fall, in dem keine Flaeche ueber dem Ziel entsteht.</summary>
        Friend Shared Function ScalePixelsFast(source As SKBitmap, destination As SKBitmap,
                                               sampling As SKSamplingOptions) As Boolean
            If source Is Nothing OrElse destination Is Nothing Then Return False
            If source.Width = destination.Width AndAlso source.Height = destination.Height Then Return source.ScalePixels(destination, sampling)
            If source.AlphaType = SKAlphaType.Unpremul AndAlso destination.AlphaType = SKAlphaType.Unpremul Then Return source.ScalePixels(destination, sampling)
            Using pixmap = source.PeekPixels()
                If pixmap IsNot Nothing Then
                    Using image = SKImage.FromPixels(pixmap)
                        If image IsNot Nothing AndAlso ScaleIntoFromImage(image, destination, sampling) Then Return True
                    End Using
                End If
            End Using
            Return source.ScalePixels(destination, sampling)
        End Function

        ''' <summary>Dasselbe wie <c>SKBitmap.Resize</c>: ein neues Bitmap mit <paramref name="info"/>,
        ''' gefuellt ueber <see cref="ScalePixelsFast"/>. Resize ist in SkiaSharp genau das mit
        ''' ScalePixels (neues Bitmap, ScalePixels, bei Fehlschlag Nothing), also Byte fuer Byte
        ''' dasselbe Ergebnis, nur in parallelen Baendern statt auf einem Faden.</summary>
        Friend Shared Function ResizeFast(source As SKBitmap, info As SKImageInfo,
                                          sampling As SKSamplingOptions) As SKBitmap
            If source Is Nothing OrElse info.IsEmpty Then Return Nothing
            Dim result = New SKBitmap(info)
            If ScalePixelsFast(source, result, sampling) Then Return result
            result.Dispose()
            Return Nothing
        End Function

        ''' <summary>Der Kern von <see cref="ScalePixelsFast"/>, aus einem Bild, das der Aufrufer
        ''' behalten kann: wird dieselbe Quelle mehrfach verkleinert (die Stufen der
        ''' Tiefen-Unschaerfe), baut Skia ihre Mipmaps nur einmal, weil es sie je Bildkennung merkt.
        ''' ScalePixels baute sie mit jedem neuen Bild neu; gemessen steckten so 24 von 31 Sekunden
        ''' der Tiefen-Unschaerfe am 20-MP-Bild in ScalePixels. Die Regeln fuer gleiche Groesse und
        ''' zwei unvormultiplizierte Seiten stehen beim Aufrufer (ScalePixelsFast). False, wenn keine
        ''' Flaeche ueber dem Ziel entsteht.</summary>
        Friend Shared Function ScaleIntoFromImage(image As SKImage, destination As SKBitmap,
                                                  sampling As SKSamplingOptions) As Boolean
            If image Is Nothing OrElse destination Is Nothing Then Return False
            If destination.Width <= 0 OrElse destination.Height <= 0 Then Return False
            Dim matrix = SKMatrix.CreateScale(destination.Width / CSng(image.Width), destination.Height / CSng(image.Height))
            Dim info = destination.Info
            Dim pixels = destination.GetPixels()
            Dim rowBytes = destination.RowBytes
            Const BandRows As Integer = 128
            Dim bands = (destination.Height + BandRows - 1) \ BandRows
            Dim failed = 0
            Using shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, matrix)
                Parallel.For(0, bands,
                    Sub(band)
                        Using surface = SKSurface.Create(info, pixels, rowBytes)
                            If surface Is Nothing Then
                                Threading.Interlocked.Exchange(failed, 1)
                                Return
                            End If
                            Dim top = band * BandRows
                            surface.Canvas.ClipRect(New SKRect(0, top, destination.Width, Math.Min(destination.Height, top + BandRows)))
                            Using paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                surface.Canvas.DrawPaint(paint)
                            End Using
                        End Using
                    End Sub)
            End Using
            If failed <> 0 Then Return False
            destination.NotifyPixelsChanged()
            Return True
        End Function

        ''' <summary>Wie <c>SKBitmap.Copy(colorType)</c>, schnell fuer die beiden 8-Bit-Typen: von
        ''' Bgra8888 oder Rgba8888 (vormultipliziert oder deckend) nach Bgra8888 oder Rgba8888 ist es
        ''' ein reiner Kanaltausch, ReadPixels liefert gemessen dieselben Bytes wie Copy, auch mit
        ''' Alphaverlauf (Kettenmessung zug). Jede andere Wandlung rechnet weiter Copy.</summary>
        Friend Shared Function CopyBitmap(source As SKBitmap, colorType As SKColorType) As SKBitmap
            If source Is Nothing Then Return Nothing
            If source.ColorType = colorType Then Return CopyBitmap(source)
            Dim eightBit = Function(t As SKColorType) t = SKColorType.Bgra8888 OrElse t = SKColorType.Rgba8888
            If eightBit(source.ColorType) AndAlso eightBit(colorType) AndAlso
               (source.AlphaType = SKAlphaType.Premul OrElse source.AlphaType = SKAlphaType.Opaque) AndAlso
               source.Width > 0 AndAlso source.Height > 0 Then
                Dim copy = New SKBitmap(New SKImageInfo(source.Width, source.Height, colorType, source.AlphaType))
                Using pixmap = source.PeekPixels()
                    If pixmap IsNot Nothing AndAlso copy.GetPixels() <> IntPtr.Zero AndAlso
                       pixmap.ReadPixels(copy.Info, copy.GetPixels(), copy.RowBytes, 0, 0) Then
                        copy.NotifyPixelsChanged()
                        Return copy
                    End If
                End Using
                copy.Dispose()
            End If
            Return source.Copy(colorType)
        End Function

        Friend Shared Function CloneBitmap(source As SKBitmap) As SKBitmap
            Dim clone = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            ' Schneller Weg wie in CloneBitmapForAnnotationComposite: bei 8 Bit mit vormultipliziertem
            ' oder deckendem Alpha ist DrawBitmap auf die frische (genullte) Flaeche eine reine Kopie,
            ' ReadPixels liefert dieselben Bytes ohne die Zeichenstrecke (2048 x 1365: 2,9 auf unter
            ' 1 ms). Nicht bei Unpremul: dort rechnet DrawBitmap ueber Vormultiplizieren und zurueck
            ' und ist eben KEINE reine Kopie; das Ergebnis bliebe nicht dasselbe.
            If (source.AlphaType = SKAlphaType.Premul OrElse source.AlphaType = SKAlphaType.Opaque) AndAlso
               (source.ColorType = SKColorType.Bgra8888 OrElse source.ColorType = SKColorType.Rgba8888) Then
                Using pixmap = source.PeekPixels()
                    If pixmap IsNot Nothing AndAlso
                       pixmap.ReadPixels(clone.Info, clone.GetPixels(), clone.RowBytes, 0, 0) Then
                        clone.NotifyPixelsChanged()
                        Return clone
                    End If
                End Using
            End If
            Using canvas = New SKCanvas(clone)
                DrawBitmapShared(canvas, source, 0, 0)
            End Using
            Return clone
        End Function

        ''' <summary>Kopiert ein Bitmap in einen anderen Farbtyp (premultipliziert). Wird gebraucht, wo
        ''' Stufen mit festem Farbtyp auf das Objekt-Komposit treffen - ohne die Umwandlung fallen sie
        ''' still durch (bekannte Fallenklasse dieses Projekts).</summary>
        Private Shared Function ConvertBitmapToColorType(source As SKBitmap, colorType As SKColorType) As SKBitmap
            If source Is Nothing Then Return Nothing
            If source.ColorType = colorType Then Return CloneBitmap(source)
            Dim clone = New SKBitmap(source.Width, source.Height, colorType, SKAlphaType.Premul)
            Using canvas = New SKCanvas(clone)
                canvas.Clear(SKColors.Transparent)
                DrawBitmapShared(canvas, source, 0, 0)
            End Using
            Return clone
        End Function

        Private Shared Function CloneBitmapForAnnotationComposite(source As SKBitmap) As SKBitmap
            Dim clone = New SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul)
            ' Schneller Weg fuer 8-Bit-Quellen mit vormultipliziertem Alpha: ReadPixels tauscht nur
            ' die Kanaele (eigene Vektorroutine in Skia), statt das Bild durch die Zeichenstrecke zu
            ' schicken. Gemessen bei 2048 x 1365: 14,6 auf 0,8 ms, Byte fuer Byte gleich, auch mit
            ' Alphaverlauf (Kettenmessung zug, "Nebenkosten"). Die Kopie laeuft bei JEDEM Zugschritt
            ' ohne Objekte. Andere Farbtypen nehmen weiter den Weg ueber die Zeichenflaeche.
            If source.AlphaType = SKAlphaType.Premul AndAlso
               (source.ColorType = SKColorType.Bgra8888 OrElse source.ColorType = SKColorType.Rgba8888) Then
                Using pixmap = source.PeekPixels()
                    If pixmap IsNot Nothing AndAlso
                       pixmap.ReadPixels(clone.Info, clone.GetPixels(), clone.RowBytes, 0, 0) Then
                        clone.NotifyPixelsChanged()
                        Return clone
                    End If
                End Using
            End If
            Using canvas = New SKCanvas(clone)
                ' Src statt Leeren und Darueberzeichnen: das Ziel wird ohnehin vollstaendig
                ' beschrieben, ein vorheriges Loeschen ist eine zweite Fahrt ueber dieselben Bytes.
                ' Bei 24 MP gemessen 143 auf 130 ms - dieselben Bildpunkte, eine Fahrt weniger.
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                    DrawBitmapShared(canvas, source, 0, 0, paint)
                End Using
            End Using
            Return clone
        End Function

        ''' <summary>Führt bestätigte Geometrieschritte in ihrer Bearbeitungsreihenfolge aus.
        ''' Eine leere Liste bewahrt die feste Reihenfolge bestehender Rezepte.</summary>
        ''' <param name="occupied">Nur fuer den Maskenweg: das Rechteck, ausserhalb dessen die Quelle
        ''' vollstaendig durchsichtig ist. Jede Stufe bildet es ab und zeichnet nur noch darin (mit
        ''' Kantenglaettung nur die betroffenen Zeilen, siehe ClipCanvasToOccupied); was ausserhalb
        ''' laege, waere ohnehin null. Die Stufen rechnen dabei mit derselben Matrix, derselben
        ''' Quelle und derselben Abtastung wie ohne Rechteck, das Ergebnis ist also bitgleich
        ''' (Pruefung "Maskengeometrie: nur im belegten Rechteck gezeichnet ist bitgleich").
        ''' Ohne Angabe laeuft jede Stufe unveraendert ueber das ganze Bild.
        '''
        ''' ANLASS (Befund): ein Projekt mit sechs Korrekturebenen brauchte 2 s zum Oeffnen, davon
        ''' 1,65 s fuer die Masken - jede lief ueber das ganze Bild durch zwei Begradigungen, auch
        ''' wenn sie nur ein Zwanzigstel davon bedeckte. Mit Rechteck gemessen 1,05 s, bitgleich.</param>
        Private Shared Function ApplyGeometryPipeline(source As SKBitmap, adj As ImageAdjustments,
                                                      Optional occupied As SKRectI? = Nothing) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim result = source
            ' KEINE Schritte heisst KEINE Geometrie - die oberen Felder werden nicht mehr gelesen.
            ' Pixelmasse auf die Groesse DIESER Quelle gebracht, siehe GeometrySteps.
            For Each stepItem In GeometrySteps(adj, source.Width, source.Height)
                Dim stepAdj = stepItem?.Adjustments
                If stepAdj Is Nothing Then Continue For
                Select Case If(stepItem.Kind, "").ToLowerInvariant()
                    Case "crop" : result = ReplaceBitmap(result, ApplyCrop(result, stepAdj, occupied))
                    Case "transform"
                        result = ReplaceBitmap(result, ApplyGeometryTransforms(result, stepAdj, occupied))
                        result = ReplaceBitmap(result, ApplyStraighten(result, stepAdj, occupied))
                    Case "perspective" : result = ReplaceBitmap(result, ApplyPerspective(result, stepAdj, occupied))
                    Case "warp" : result = ReplaceBitmap(result, ApplyImageWarp(result, stepAdj, occupied))
                    Case "resize" : result = ReplaceBitmap(result, ApplyResize(result, stepAdj, occupied))
                    Case "canvas" : result = ReplaceBitmap(result, ApplyCanvasResize(result, stepAdj, occupied))
                End Select
            Next
            Return result
        End Function

        ''' <summary>Rand um das belegte Rechteck IN DER QUELLE: so weit reicht der Abtastkern
        ''' (kubisch zwei Punkte, einer Reserve).</summary>
        Private Const OccupiedSourcePad As Integer = 3

        ''' <summary>Rand um das abgebildete Rechteck IM ZIEL: die Kantenglaettung der Bildkante
        ''' und das Runden auf ganze Punkte.</summary>
        Private Const OccupiedTargetPad As Integer = 2

        ''' <summary>Begrenzt das Zeichnen einer Stufe auf das Bild des belegten Rechtecks und gibt
        ''' dieses Bild als neues belegtes Rechteck zurueck.
        '''
        ''' Aufzurufen NACHDEM die Stufe ihre Matrix gesetzt hat und UNMITTELBAR vor dem Zeichnen.
        ''' Die Matrix wird dabei nicht veraendert: der Ausschnitt geht ueber einen Clip in
        ''' Geraetekoordinaten, damit jeder Punkt innerhalb genau so gerechnet wird wie ohne ihn.
        ''' <paramref name="sourceToCanvas"/> ist die Lage der Quelle im Zeichenraum der Stufe
        ''' (Versatz beim Zeichnen oder Rechteck auf Rechteck). Laesst sich das Bild nicht sicher
        ''' bestimmen (Perspektive hinter dem Horizont), wird nicht begrenzt und das Rechteck
        ''' verworfen - die Stufe rechnet dann wie bisher ueber alles.
        '''
        ''' <paramref name="antialiased"/>: die Stufe zeichnet mit Kantenglaettung. Dann werden nur
        ''' ZEILEN begrenzt, nie Spalten, und eine Bildkante, an die die Maske reicht, bleibt in
        ''' voller Laenge im Clip. Beides ist gemessen, nicht vorsichtshalber: endet eine Zeile mitten
        ''' im Bild, oder stutzt der Clip eine schraege Bildkante, rechnet Skia die Kantenglaettung
        ''' der Bildkante mit anderer Rundung, und entlang der Kante wichen Punkte der Maske um bis zu
        ''' 49 Stufen ab (Bitgleichheitspruefung, Begradigen mit Masken am Rand). Eine Kante ohne
        ''' Maske daneben traegt nur Nullen, dort ist die Rundung gleichgueltig. Ohne
        ''' Kantenglaettung gibt es diese Rechnung nicht, dort gilt das Rechteck in beide Richtungen.
        '''
        ''' Zurueck kommt immer das enge Rechteck um den Inhalt, nicht der Clip.</summary>
        Private Shared Function ClipCanvasToOccupied(canvas As SKCanvas, occupied As SKRectI?,
                                                     sourceToCanvas As SKMatrix,
                                                     sourceWidth As Integer, sourceHeight As Integer,
                                                     targetWidth As Integer, targetHeight As Integer,
                                                     antialiased As Boolean) As SKRectI?
            If Not occupied.HasValue Then Return Nothing
            Dim current = canvas.TotalMatrix
            Dim full = current.PreConcat(sourceToCanvas)
            Dim area = occupied.Value
            Dim content = SKRectI.Empty
            Dim clip = SKRectI.Empty
            If area.Width > 0 AndAlso area.Height > 0 Then
                Dim left = Math.Max(0, area.Left - OccupiedSourcePad)
                Dim top = Math.Max(0, area.Top - OccupiedSourcePad)
                Dim right = Math.Min(sourceWidth, area.Right + OccupiedSourcePad)
                Dim bottom = Math.Min(sourceHeight, area.Bottom + OccupiedSourcePad)
                If right > left AndAlso bottom > top Then
                    Dim corners = New List(Of SKPoint) From {
                        New SKPoint(left, top), New SKPoint(right, top),
                        New SKPoint(left, bottom), New SKPoint(right, bottom)}
                    Dim contentBounds = MapPointBounds(full, corners, targetWidth, targetHeight)
                    If Not contentBounds.HasValue Then Return Nothing
                    content = contentBounds.Value
                    If Not antialiased Then
                        clip = content
                    ElseIf content.Width > 0 AndAlso content.Height > 0 Then
                        If left = 0 Then corners.AddRange({New SKPoint(0, 0), New SKPoint(0, sourceHeight)})
                        If top = 0 Then corners.AddRange({New SKPoint(0, 0), New SKPoint(sourceWidth, 0)})
                        If right = sourceWidth Then corners.AddRange({New SKPoint(sourceWidth, 0), New SKPoint(sourceWidth, sourceHeight)})
                        If bottom = sourceHeight Then corners.AddRange({New SKPoint(0, sourceHeight), New SKPoint(sourceWidth, sourceHeight)})
                        Dim rowBounds = MapPointBounds(full, corners, targetWidth, targetHeight)
                        If Not rowBounds.HasValue Then Return Nothing
                        If rowBounds.Value.Height > 0 Then
                            clip = New SKRectI(0, rowBounds.Value.Top, targetWidth, rowBounds.Value.Bottom)
                        End If
                    End If
                End If
            End If
            canvas.ResetMatrix()
            canvas.ClipRect(New SKRect(clip.Left, clip.Top, clip.Right, clip.Bottom))
            canvas.SetMatrix(current)
            Return content
        End Function

        ''' <summary>Das achsenparallele Rechteck um die abgebildeten Punkte: nach aussen auf ganze
        ''' Punkte gerundet, um <see cref="OccupiedTargetPad"/> erweitert, auf das Ziel begrenzt.
        ''' Nothing, wenn ein Punkt hinter dem Horizont einer Perspektive liegt oder nicht endlich
        ''' abgebildet wird.</summary>
        Private Shared Function MapPointBounds(matrix As SKMatrix, points As List(Of SKPoint),
                                               targetWidth As Integer, targetHeight As Integer) As SKRectI?
            For Each point In points
                Dim w = matrix.Persp0 * point.X + matrix.Persp1 * point.Y + matrix.Persp2
                If Not (w > 0.000001F) Then Return Nothing
            Next
            Dim minX = Double.MaxValue, minY = Double.MaxValue
            Dim maxX = Double.MinValue, maxY = Double.MinValue
            For Each p In matrix.MapPoints(points.ToArray())
                If Single.IsNaN(p.X) OrElse Single.IsNaN(p.Y) OrElse
                   Single.IsInfinity(p.X) OrElse Single.IsInfinity(p.Y) Then Return Nothing
                minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
            Next
            Dim boxLeft = CInt(Math.Max(0.0, Math.Floor(minX) - OccupiedTargetPad))
            Dim boxTop = CInt(Math.Max(0.0, Math.Floor(minY) - OccupiedTargetPad))
            Dim boxRight = CInt(Math.Min(CDbl(targetWidth), Math.Ceiling(maxX) + OccupiedTargetPad))
            Dim boxBottom = CInt(Math.Min(CDbl(targetHeight), Math.Ceiling(maxY) + OccupiedTargetPad))
            If boxRight <= boxLeft OrElse boxBottom <= boxTop Then Return SKRectI.Empty
            Return New SKRectI(boxLeft, boxTop, boxRight, boxBottom)
        End Function

        ''' <summary>Gleicher Weg wie <see cref="ApplyGeometryPipeline"/>, aber für den
        ''' Copy-on-write-Hauptrenderer: die Eingangsbitmap gehört dem Aufrufer möglicherweise
        ''' nicht und darf erst nach der ersten tatsächlich wirksamen Stufe freigegeben werden.</summary>
        Private Shared Function ApplyGeometryPipelineOwned(source As SKBitmap, adj As ImageAdjustments,
                                                            ByRef owned As Boolean) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim result = source
            ' KEINE Schritte heisst KEINE Geometrie - siehe ApplyGeometryPipeline.
            For Each stepItem In GeometrySteps(adj, source.Width, source.Height)
                Dim stepAdj = stepItem?.Adjustments
                If stepAdj Is Nothing Then Continue For
                Select Case If(stepItem.Kind, "").ToLowerInvariant()
                    ' Jede Stufe ueber RunStepWithDeep: haengt an der Quelle ein tiefes Bild (Ausgabe
                    ' in 16 Bit, ImageProcessorDeep.vb), rechnet dieselbe Stufe es mit.
                    Case "crop" : result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyCrop(b, stepAdj)), owned)
                    Case "transform"
                        result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyGeometryTransforms(b, stepAdj)), owned)
                        result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyStraighten(b, stepAdj)), owned)
                    Case "perspective" : result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyPerspective(b, stepAdj)), owned)
                    Case "warp" : result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyImageWarp(b, stepAdj)), owned)
                    Case "resize" : result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyResize(b, stepAdj)), owned)
                    Case "canvas" : result = ReplaceBitmapOwned(result, RunStepWithDeep(result, Function(b) ApplyCanvasResize(b, stepAdj)), owned)
                End Select
            Next
            Return result
        End Function

        ''' <summary>Nur die Geometrie eines Rezepts auf ein fertiges Bild, ohne Regler, Masken und
        ''' Objekte. Die Quelle gehoert weiter dem Aufrufer; ohne wirksamen Schritt kommt sie selbst
        ''' zurueck.</summary>
        Friend Shared Function ApplyRecipeGeometry(source As SKBitmap, recipe As ImageAdjustments) As SKBitmap
            Dim owned = False
            Return ApplyGeometryPipelineOwned(source, recipe, owned)
        End Function

        ''' <summary>Das Rechteck des Beschnitts in Punkten eines Bilds dieser Groesse; Nothing, wenn
        ''' der Beschnitt nichts wegnimmt. Geteilt von ApplyCrop und der Geometrie auf der Karte
        ''' (ImageProcessorGpuGeometry.vb).</summary>
        Private Shared Function CropBounds(width As Integer, height As Integer, adj As ImageAdjustments) As SKRectI?
            Dim leftPct = Clamp(adj.CropLeftPercent, 0, 100) / 100.0F
            Dim topPct = Clamp(adj.CropTopPercent, 0, 100) / 100.0F
            Dim rightPct = Clamp(adj.CropRightPercent, 0, 100) / 100.0F
            Dim bottomPct = Clamp(adj.CropBottomPercent, 0, 100) / 100.0F

            If leftPct = 0 AndAlso topPct = 0 AndAlso rightPct = 0 AndAlso bottomPct = 0 Then Return Nothing

            ' Der Beschnitt kommt pixelgenau aus dem Editor, wird aber prozentual transportiert (die
            ' Vorschau ist kleiner als das Original). Deshalb hier hart in gültige Pixelgrenzen zwingen,
            ' statt bei zu engem Ausschnitt den Beschnitt stillschweigend fallen zu lassen: mindestens
            ' ein Pixel bleibt stehen, die linke/obere Kante gewinnt.
            Dim left = Math.Max(0, Math.Min(CInt(Math.Round(width * leftPct)), width - 1))
            Dim top = Math.Max(0, Math.Min(CInt(Math.Round(height * topPct)), height - 1))
            Dim right = Math.Max(left + 1, Math.Min(width - CInt(Math.Round(width * rightPct)), width))
            Dim bottom = Math.Max(top + 1, Math.Min(height - CInt(Math.Round(height * bottomPct)), height))
            If right - left = width AndAlso bottom - top = height Then Return Nothing
            Return New SKRectI(left, top, right, bottom)
        End Function

        Private Shared Function ApplyCrop(source As SKBitmap, adj As ImageAdjustments,
                                          Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            Dim bounds = CropBounds(source.Width, source.Height, adj)
            If Not bounds.HasValue Then Return source
            Dim left = bounds.Value.Left, top = bounds.Value.Top
            Dim right = bounds.Value.Right, bottom = bounds.Value.Bottom

            Dim cropWidth = right - left
            Dim cropHeight = bottom - top
            ' Der Zuschnitt kopiert nur um: das belegte Rechteck wird mitgeschnitten und verschoben.
            If occupied.HasValue Then
                Dim kept = SKRectI.Intersect(occupied.Value, New SKRectI(left, top, right, bottom))
                occupied = If(kept.Width > 0 AndAlso kept.Height > 0,
                              New SKRectI(kept.Left - left, kept.Top - top, kept.Right - left, kept.Bottom - top),
                              SKRectI.Empty)
            End If
            Dim result = New SKBitmap(cropWidth, cropHeight, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                Dim srcRect = New SKRect(left, top, right, bottom)
                Dim dstRect = New SKRect(0, 0, cropWidth, cropHeight)
                DrawBitmapShared(canvas, source, srcRect, dstRect)
            End Using
            Return result
        End Function

        Private Shared Function ClampByte(value As Integer) As Byte
            If value <= 0 Then Return 0
            If value >= 255 Then Return 255
            Return CByte(value)
        End Function

        Private Shared Function BlendByte(dst As Byte, src As Byte, alpha As Single) As Byte
            Return ClampByte(CInt(Math.Round(dst + (CInt(src) - CInt(dst)) * alpha)))
        End Function

        Private Shared Function ApplyResize(source As SKBitmap, adj As ImageAdjustments,
                                            Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            Dim targetWidth = adj.ResizeWidth
            Dim targetHeight = adj.ResizeHeight

            ' Prozentuale Zielgroesse auf dem TATSAECHLICHEN Bild - siehe ResizeScalePercent.
            If adj.ResizeScalePercent > 0 AndAlso source.Width > 0 AndAlso source.Height > 0 Then
                targetWidth = Math.Max(1, CInt(Math.Round(source.Width * adj.ResizeScalePercent / 100.0)))
                targetHeight = Math.Max(1, CInt(Math.Round(source.Height * adj.ResizeScalePercent / 100.0)))
            End If

            If targetWidth <= 0 AndAlso targetHeight <= 0 Then Return source

            ' KASTEN-Modus (nur Stapel/Export, siehe ResizeFitInsideBox): das Bild wird NICHT
            ' verzerrt, die Zielwerte sind eine Schranke statt eines exakten Masses:
            '   * nur EIN Wert  -> er begrenzt die LAENGSTE Kante, unabhaengig von der Ausrichtung
            '     (ein gemischter Stapel kommt so einheitlich heraus statt in zwei Groessen);
            '   * BEIDE Werte   -> das Bild wird in diesen Kasten EINGEPASST (kleinerer Faktor).
            ' Ohne den Modus gelten die Werte exakt (Editor: die zweite Kante haengt dort ohnehin
            ' am Seitenverhaeltnis, und der Nutzer sieht die Zahlen im Panel).
            If adj.ResizeFitInsideBox AndAlso adj.LockResizeAspect AndAlso source.Width > 0 AndAlso source.Height > 0 Then
                If targetWidth <= 0 Xor targetHeight <= 0 Then
                    Dim laengste = Math.Max(targetWidth, targetHeight)
                    If source.Width >= source.Height Then
                        targetWidth = laengste
                        targetHeight = 0
                    Else
                        targetHeight = laengste
                        targetWidth = 0
                    End If
                Else
                    Dim factor = Math.Min(targetWidth / CDbl(source.Width), targetHeight / CDbl(source.Height))
                    targetWidth = Math.Max(1, CInt(Math.Round(source.Width * factor)))
                    targetHeight = Math.Max(1, CInt(Math.Round(source.Height * factor)))
                End If
            End If

            If targetWidth <= 0 Then targetWidth = CInt(Math.Round(source.Width * (targetHeight / CDbl(source.Height))))
            If targetHeight <= 0 Then targetHeight = CInt(Math.Round(source.Height * (targetWidth / CDbl(source.Width))))

            ' "Nicht vergroessern": ein Bild, das schon kleiner ist als das Ziel, bleibt wie es ist.
            ' Mit gehaltenem Seitenverhaeltnis wird EINHEITLICH herunterskaliert (ein gemeinsamer
            ' Faktor), sonst wuerde die Deckelung je Achse das Bild doch wieder verzerren.
            If adj.NoResizeUpscale AndAlso source.Width > 0 AndAlso source.Height > 0 Then
                If adj.LockResizeAspect Then   ' einheitlicher Faktor, sonst verzerrt die Deckelung
                    Dim cap = Math.Min(1.0, Math.Min(targetWidth / CDbl(source.Width), targetHeight / CDbl(source.Height)))
                    targetWidth = Math.Max(1, CInt(Math.Round(source.Width * cap)))
                    targetHeight = Math.Max(1, CInt(Math.Round(source.Height * cap)))
                Else
                    targetWidth = Math.Min(targetWidth, source.Width)
                    targetHeight = Math.Min(targetHeight, source.Height)
                End If
            End If

            targetWidth = Math.Max(1, targetWidth)
            targetHeight = Math.Max(1, targetHeight)
            If targetWidth = source.Width AndAlso targetHeight = source.Height Then Return source

            Dim result = New SKBitmap(targetWidth, targetHeight, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                canvas.Clear(SKColors.Transparent)
                occupied = ClipCanvasToOccupied(canvas, occupied,
                                                SKMatrix.CreateScale(targetWidth / CSng(source.Width), targetHeight / CSng(source.Height)),
                                                source.Width, source.Height, targetWidth, targetHeight, antialiased:=True)
                ' Verkleinert wird mit einem Filter, der mit dem Faktor waechst (ImageResampler);
                ' Skias fester Filter faltet feines Muster in grobe Streifen. "Naechstgelegen"
                ' bleibt bei Skia, wer das waehlt, will die harten Punkte.
                Dim downscaled As SKBitmap = Nothing
                If adj.ResizeInterpolation <> ResizeInterpolationMode.Nearest AndAlso
                   ImageResampler.IsDownscale(source.Width, source.Height, targetWidth, targetHeight) Then
                    downscaled = ImageResampler.Resize(source, targetWidth, targetHeight,
                                                       If(adj.ResizeInterpolation = ResizeInterpolationMode.Bilinear,
                                                          ImageResampler.Kernel.Triangle, ImageResampler.Kernel.CatmullRom))
                End If
                Using paint = New SKPaint With {.IsAntialias = True}
                    If downscaled IsNot Nothing Then
                        DrawBitmapShared(canvas, downscaled, 0, 0, paint)
                        downscaled.Dispose()
                    Else
                        DrawBitmapSampled(canvas, source, New SKRect(0, 0, source.Width, source.Height), New SKRect(0, 0, targetWidth, targetHeight),
                                          ToSampling(adj.ResizeInterpolation), paint)
                    End If
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Bringt ein Bild auf eine kleinere Groesse fuer Druck, Collage und Vorschaubilder
        ''' im Buendel: verkleinert ueber <see cref="ImageResampler"/>, sonst (vergroessern, anderer
        ''' Farbtyp) wie bisher ueber Skia mit <see cref="SamplingHigh"/>.</summary>
        Friend Shared Function ResizeBitmapHighQuality(source As SKBitmap, targetWidth As Integer, targetHeight As Integer) As SKBitmap
            If ImageResampler.IsDownscale(source.Width, source.Height, targetWidth, targetHeight) Then
                Dim resampled = ImageResampler.Resize(source, targetWidth, targetHeight, ImageResampler.Kernel.CatmullRom)
                If resampled IsNot Nothing Then Return resampled
            End If
            Return ResizeFast(source, New SKImageInfo(targetWidth, targetHeight), SamplingHigh)
        End Function

        Private Shared Function ToSampling(mode As ResizeInterpolationMode) As SKSamplingOptions
            Select Case mode
                Case ResizeInterpolationMode.Nearest
                    Return New SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None)
                Case ResizeInterpolationMode.Bilinear
                    Return New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)
                Case Else
                    Return SamplingHigh
            End Select
        End Function

        ''' <summary>Die Hintergrundfarbe des Dokuments, oder durchsichtig. EINE Stelle dafuer: sie
        ''' wird an zwei Enden gebraucht - unter dem fertigen Bild (hier) und unter den Objekten,
        ''' wenn die Hintergrundebene ausgeblendet ist. Zwei Auslegungen von "keine Farbe gesetzt"
        ''' liefen auseinander.</summary>
        Friend Shared Function DocumentBackgroundColor(adj As ImageAdjustments) As SKColor
            If adj Is Nothing OrElse String.IsNullOrWhiteSpace(adj.CanvasBackgroundColor) Then Return SKColors.Transparent
            Dim color As SKColor
            If SKColor.TryParse(adj.CanvasBackgroundColor, color) Then Return color
            ' Ein Farbname aus einer alten Datei (TryParseColorName).
            If TryParseColorName(adj.CanvasBackgroundColor, color) Then Return color
            Return SKColors.Transparent
        End Function

        ''' <summary>Legt das Bild auf die Hintergrundfarbe des Dokuments. Ohne gesetzte Farbe kommt
        ''' dasselbe Objekt unveraendert zurueck - kein Umkopieren fuer nichts.
        '''
        ''' Am Ende der Kette, damit sie ALLES fuellt, was vorher durchsichtig geblieben ist:
        ''' erweiterte Leinwand, leere Ecken von Begradigen und Verzerren, weggeradierte Stellen.</summary>
        Private Shared Function ApplyDocumentBackground(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing OrElse adj Is Nothing Then Return source
            Dim color = DocumentBackgroundColor(adj)
            ' Voellig durchsichtig heisst: keine Farbe gewuenscht.
            If color.Alpha = 0 Then Return source

            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                canvas.Clear(color)
                DrawBitmapShared(canvas, source, 0, 0)
            End Using
            Return result
        End Function

        Private Shared Function ApplyCanvasResize(source As SKBitmap, adj As ImageAdjustments,
                                                  Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            Dim targetWidth = If(adj.CanvasWidth > 0, adj.CanvasWidth, source.Width)
            Dim targetHeight = If(adj.CanvasHeight > 0, adj.CanvasHeight, source.Height)
            If targetWidth = source.Width AndAlso targetHeight = source.Height Then Return source
            If targetWidth <= 0 OrElse targetHeight <= 0 Then Return source

            Dim offsetX As Single = 0
            Dim offsetY As Single = 0
            Dim anchor = If(adj.CanvasAnchor, "Center").Trim().ToLowerInvariant()

            Select Case anchor
                Case "top-left", "left-top" : offsetX = 0 : offsetY = 0
                Case "top", "top-center" : offsetX = (targetWidth - source.Width) / 2.0F : offsetY = 0
                Case "top-right", "right-top" : offsetX = targetWidth - source.Width : offsetY = 0
                Case "left", "middle-left" : offsetX = 0 : offsetY = (targetHeight - source.Height) / 2.0F
                Case "right", "middle-right" : offsetX = targetWidth - source.Width : offsetY = (targetHeight - source.Height) / 2.0F
                Case "bottom-left", "left-bottom" : offsetX = 0 : offsetY = targetHeight - source.Height
                Case "bottom", "bottom-center" : offsetX = (targetWidth - source.Width) / 2.0F : offsetY = targetHeight - source.Height
                Case "bottom-right", "right-bottom" : offsetX = targetWidth - source.Width : offsetY = targetHeight - source.Height
                Case Else
                    offsetX = (targetWidth - source.Width) / 2.0F
                    offsetY = (targetHeight - source.Height) / 2.0F
            End Select

            Dim result = New SKBitmap(targetWidth, targetHeight, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                ' Durchsichtig lassen: gefuellt wird EINMAL am Ende der Kette
                ' (ApplyDocumentBackground), sonst faerbte diese Stufe ihr Loch selbst und die
                ' anderen Loecher blieben durchsichtig.
                canvas.Clear(SKColors.Transparent)
                occupied = ClipCanvasToOccupied(canvas, occupied, SKMatrix.CreateTranslation(offsetX, offsetY),
                                                source.Width, source.Height, targetWidth, targetHeight, antialiased:=False)
                DrawBitmapShared(canvas, source, offsetX, offsetY)
            End Using
            Return result
        End Function

        Private Shared Function IsPaintKind(kind As String) As Boolean
            Dim normalized = If(kind, "").Trim().ToLowerInvariant()
            Return normalized = "brush" OrElse normalized = "eraser"
        End Function

        ''' <summary>Retuschestellen und gemalte Striche auf einen neuen Quellraum umrechnen, an Ort
        ''' und Stelle. Beim Laden eines Rezepts und beim Hochskalieren im Editor dieselbe Rechnung.</summary>
        Friend Shared Sub ScaleSpotsAndStrokesForSource(spots As IEnumerable(Of RetouchSpot), strokes As IEnumerable(Of PixelPaintStroke),
                                                        scaleX As Single, scaleY As Single)
            Dim uniform = CSng(Math.Sqrt(Math.Max(0.0001F, scaleX * scaleY)))
            If spots IsNot Nothing Then
                For Each spot In spots
                    If spot Is Nothing Then Continue For
                    spot.XPixels *= scaleX
                    spot.YPixels *= scaleY
                    ' Die Klonquelle ebenso; ein negativer Wert heisst "keine" und bleibt.
                    If spot.HasCloneSource Then
                        spot.SourceXPixels *= scaleX
                        spot.SourceYPixels *= scaleY
                    End If
                    ' Ein Radius hat nur EINEN Massstab. Bei ungleichen Faktoren ist das
                    ' geometrische Mittel die einzige Wahl, die keine Achse bevorzugt.
                    spot.RadiusPixels *= uniform
                Next
            End If

            If strokes IsNot Nothing Then
                For Each stroke In strokes
                    If stroke Is Nothing Then Continue For
                    stroke.XPixels *= scaleX
                    stroke.YPixels *= scaleY
                    stroke.WidthPixels *= scaleX
                    stroke.HeightPixels *= scaleY
                    stroke.StrokeWidth *= uniform
                    If stroke.Strokes IsNot Nothing Then
                        stroke.Strokes = stroke.Strokes.Select(Function(b) b.Scale(scaleX, scaleY)).ToList()
                    End If
                Next
            End If
        End Sub

        ''' <summary>Ein GELADENES Rezept auf die Masse des Bildes umrechnen, das wirklich vorliegt.
        '''
        ''' WOFUER: im Rezept steht mit <c>SourceWidthPixels</c>, in welchem Pixelraum seine Objekte,
        ''' Retuschestellen und Pinselstriche liegen. Weicht das geladene Bild davon ab, zeigt jedes
        ''' davon an der falschen Stelle - und der Editor stempelt beim naechsten Rezeptaufbau
        ''' stillschweigend die AKTUELLEN Masse darauf, womit die Abweichung nicht mehr zu erkennen
        ''' ist. Systematisch wird das durch das Hochskalieren mit Modell: der Editor speichert das
        ''' Rezept im vierfachen Raum, die Datei wird beim naechsten Oeffnen aber einfach entwickelt.
        '''
        ''' Rueckgabe WAHR, wenn etwas umgerechnet wurde. Masken bleiben unberuehrt: sie tragen ihre
        ''' eigenen Quellmasse und sind damit selbsterklaerend. Der Beschnitt steht in Prozent.</summary>
        Friend Shared Function ScaleRecipeToSource(adj As ImageAdjustments,
                                                   width As Integer, height As Integer) As Boolean
            If adj Is Nothing OrElse width < 2 OrElse height < 2 Then Return False
            Dim recipeWidth = adj.SourceWidthPixels, recipeHeight = adj.SourceHeightPixels
            If recipeWidth < 2 OrElse recipeHeight < 2 Then Return False
            If recipeWidth = width AndAlso recipeHeight = height Then Return False

            Dim scaleX = width / CSng(recipeWidth)
            Dim scaleY = height / CSng(recipeHeight)

            ' Die Geometrie gehoert dazu, auch wenn sie kein Objekt ist: zwei Arten stehen in
            ' PIXELN. Ohne sie zeigte ein Rezept aus dem vierfachen Raum seine Leinwand von 28000
            ' Punkten um ein Bild von 6000 - und beim spaeteren Anwenden des vermerkten
            ' Hochskalierens waere sie ein zweites Mal falsch.
            ScaleGeometryStepsForSource(adj.GeometryOperations, scaleX, scaleY)

            If adj.Annotations IsNot Nothing Then
                For i = 0 To adj.Annotations.Count - 1
                    Dim annotation = adj.Annotations(i)
                    If annotation Is Nothing Then Continue For
                    ' DIESELBE AUSNAHME wie beim Zeichnen: ein verankertes Wasserzeichen, das nicht
                    ' mitwachsen soll, traegt seine Masse im Ausgaberaum.
                    If String.Equals(If(annotation.Kind, "").Trim(), "watermark", StringComparison.OrdinalIgnoreCase) AndAlso
                       Not String.IsNullOrWhiteSpace(annotation.Anchor) AndAlso Not annotation.ScaleWithImage Then Continue For
                    adj.Annotations(i) = ScaleAnnotationForSource(annotation, scaleX, scaleY)
                Next
            End If

            ScaleSpotsAndStrokesForSource(adj.RetouchSpots, adj.RasterPaintStrokes, scaleX, scaleY)

            adj.SourceWidthPixels = width
            adj.SourceHeightPixels = height
            DiagnosticLogService.LogAlways("Rezept",
                $"auf die Bildmasse umgerechnet: {recipeWidth}x{recipeHeight} auf {width}x{height}")
            Return True
        End Function

        ''' <summary>Die Geometrieschritte von einem Quellraum in einen anderen bringen.
        '''
        ''' NUR ZWEI ARTEN STEHEN IN PIXELN: <c>resize</c> und <c>canvas</c>. Beschnitt, Drehung,
        ''' Ausrichten, Perspektive und Bildverzerrung stehen in Prozent und wachsen von selbst mit.
        '''
        ''' Der Quellraum wechselt an genau zwei Stellen, und beide brauchen dieselbe Rechnung: das
        ''' Hochskalieren mit Modell macht das Arbeitsbild groesser, das Laden eines Rezepts rechnet
        ''' es auf die tatsaechlich dekodierte Datei herunter (<see cref="ScaleRecipeToSource"/>).
        ''' Bleiben die Zahlen stehen, pinnen sie das Ergebnis auf ein fremdes Mass - eine
        ''' bestaetigte Leinwand zeigte nach dem vierfachen Hochskalieren einen Ausschnitt in ihrem
        ''' alten Kasten (Nutzerbefund).
        '''
        ''' ERSETZT STATT GEAENDERT: dieselben Schritt-Objekte liegen als Abschrift auch in den
        ''' Rueckgaengig-Eintraegen des Editors, und die duerfen sich nicht mitverstellen.</summary>
        Friend Shared Sub ScaleGeometryStepsForSource(steps As List(Of GeometryOperation),
                                                      scaleX As Single, scaleY As Single)
            If steps Is Nothing Then Return
            If Math.Abs(scaleX - 1.0F) < 0.0001F AndAlso Math.Abs(scaleY - 1.0F) < 0.0001F Then Return

            For i = 0 To steps.Count - 1
                Dim operation = steps(i)
                Dim a = operation?.Adjustments
                If a Is Nothing Then Continue For
                Select Case If(operation.Kind, "").Trim().ToLowerInvariant()
                    Case "resize"
                        If a.ResizeWidth <= 0 AndAlso a.ResizeHeight <= 0 Then Continue For
                        Dim scaledResize = operation.Clone()
                        scaledResize.Adjustments.ResizeWidth = ScaleEdgeForSource(a.ResizeWidth, scaleX)
                        scaledResize.Adjustments.ResizeHeight = ScaleEdgeForSource(a.ResizeHeight, scaleY)
                        steps(i) = scaledResize
                    Case "canvas"
                        If a.CanvasWidth <= 0 AndAlso a.CanvasHeight <= 0 Then Continue For
                        Dim scaledCanvas = operation.Clone()
                        scaledCanvas.Adjustments.CanvasWidth = ScaleEdgeForSource(a.CanvasWidth, scaleX)
                        scaledCanvas.Adjustments.CanvasHeight = ScaleEdgeForSource(a.CanvasHeight, scaleY)
                        steps(i) = scaledCanvas
                End Select
            Next
        End Sub

        ''' <summary>Eine Kantenlaenge mitziehen. 0 heisst "nicht gesetzt" und bleibt es - eine
        ''' fehlende Kante leitet die Kette selbst aus dem Bildformat ab.</summary>
        Friend Shared Function ScaleEdgeForSource(value As Integer, scale As Single) As Integer
            If value <= 0 Then Return 0
            Return Math.Max(1, CInt(Math.Round(value * CDbl(scale))))
        End Function

        ''' <summary>Ein Objekt von einem Quellraum in einen anderen bringen. Friend, weil das
        ''' Hochskalieren im Editor denselben Weg braucht: es aendert die Masse der QUELLE, und
        ''' Objekte leben in deren Pixelraum. Zwei Fassungen davon waeren zwei Gelegenheiten, ein
        ''' Feld zu vergessen - und ein vergessenes Feld sieht man erst am fertigen Bild.</summary>
        Friend Shared Function ScaleAnnotationForSource(annotation As ImageAnnotation, scaleX As Single, scaleY As Single) As ImageAnnotation
            If annotation Is Nothing Then Return Nothing
            If Math.Abs(scaleX - 1.0F) < 0.0001F AndAlso Math.Abs(scaleY - 1.0F) < 0.0001F Then Return annotation

            Dim scaled = annotation.Clone()
            Dim uniformScale = CSng(Math.Sqrt(Math.Max(0.0001F, scaleX * scaleY)))
            scaled.XPixels *= scaleX
            scaled.YPixels *= scaleY
            scaled.WidthPixels *= scaleX
            scaled.HeightPixels *= scaleY
            scaled.FontSizePixels *= uniformScale
            scaled.StrokeWidth *= uniformScale
            If IsPaintKind(scaled.Kind) Then
                scaled.Strokes = scaled.Strokes.Select(Function(s) s.Scale(scaleX, scaleY)).ToList()
            End If
            Return scaled
        End Function

        ''' <summary>Wie die Objektabbildung ein Rechteck vom Quell- in den Ausgaberaum bringt -
        ''' abgetastet statt nachgerechnet.
        '''
        ''' Die Abbildung ist AFFIN: Beschnitt verschiebt, Vierteldrehung und Spiegelung
        ''' permutieren, Ausrichten dreht, Groesse und Leinwand skalieren und verschieben. Eine
        ''' solche Abbildung liegt fest, sobald man EIN Rechteck durch sie schickt - Mittelpunkt,
        ''' Massstab je Achse, Drehwinkel und Spiegelungen lassen sich daran ablesen.
        '''
        ''' Genau das passiert hier, mit einem Probe-Rechteck ueber dem ganzen Bild. Der Gewinn:
        ''' der Rueckweg (<see cref="TryAnnotationOutputToSource"/>) wird aus dem HINWEG gewonnen
        ''' und kann per Bauart nicht von ihm abweichen. Eine zweite, rueckwaerts geschriebene
        ''' Fassung derselben Kette waere die naechste Stelle, an der beide auseinanderlaufen.</summary>
        Public Shared Function TryAnnotationOutputMapping(adj As ImageAdjustments, outputWidth As Integer, outputHeight As Integer,
                                                          ByRef mapping As AnnotationMapping) As Boolean
            mapping = Nothing
            If adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return False
            If outputWidth <= 0 OrElse outputHeight <= 0 Then Return False

            ' DREI Proben statt einer: eine affine Abbildung liegt durch drei Punkte fest, die nicht
            ' auf einer Geraden liegen. Ein einzelnes Probe-Rechteck haette zwar Mittelpunkt und
            ' Masse geliefert, aber nicht, WIE die Achsen liegen - und genau daran (Vierteldrehung
            ' gegen Spiegelung gegen Ausrichten) waere die Zerlegung falsch geworden.
            Dim probeSize = CSng(Math.Max(4.0, Math.Min(adj.SourceWidthPixels, adj.SourceHeightPixels) / 8.0))
            Dim ax = adj.SourceWidthPixels * 0.25, ay = adj.SourceHeightPixels * 0.25
            Dim bx = adj.SourceWidthPixels * 0.75, by = adj.SourceHeightPixels * 0.25
            Dim cx = adj.SourceWidthPixels * 0.25, cy = adj.SourceHeightPixels * 0.75

            Dim a As (X As Double, Y As Double) = Nothing, b As (X As Double, Y As Double) = Nothing, c As (X As Double, Y As Double) = Nothing
            If Not TryMapAnnotationProbe(ax, ay, probeSize, adj, outputWidth, outputHeight, a) Then Return False
            If Not TryMapAnnotationProbe(bx, by, probeSize, adj, outputWidth, outputHeight, b) Then Return False
            If Not TryMapAnnotationProbe(cx, cy, probeSize, adj, outputWidth, outputHeight, c) Then Return False

            Dim spanX = bx - ax, spanY = cy - ay
            If Math.Abs(spanX) < 0.0001 OrElse Math.Abs(spanY) < 0.0001 Then Return False
            Dim result As New AnnotationMapping With {
                .M11 = (b.X - a.X) / spanX,
                .M21 = (b.Y - a.Y) / spanX,
                .M12 = (c.X - a.X) / spanY,
                .M22 = (c.Y - a.Y) / spanY
            }
            result.TX = a.X - (result.M11 * ax + result.M12 * ay)
            result.TY = a.Y - (result.M21 * ax + result.M22 * ay)
            If Not result.IsInvertible Then Return False
            mapping = result
            Return True
        End Function

        ''' <summary>Wohin die Objektabbildung den Punkt (x|y) legt - gemessen an einem kleinen
        ''' Probe-Rechteck um ihn herum, dessen Mittelpunkt abgelesen wird.</summary>
        Private Shared Function TryMapAnnotationProbe(x As Double, y As Double, size As Single, adj As ImageAdjustments,
                                                      outputWidth As Integer, outputHeight As Integer,
                                                      ByRef point As (X As Double, Y As Double)) As Boolean
            Dim probe As New ImageAnnotation With {
                .Kind = "Rectangle",
                .XPixels = CSng(x - size / 2.0), .YPixels = CSng(y - size / 2.0),
                .WidthPixels = size, .HeightPixels = size,
                .IsVisible = True
            }
            Dim mapped = TransformAnnotationForGeometry(probe, adj, outputWidth, outputHeight)
            If mapped Is Nothing Then Return False
            point = (mapped.XPixels + mapped.WidthPixels / 2.0, mapped.YPixels + mapped.HeightPixels / 2.0)
            Return True
        End Function

        ''' <summary>Der Rueckweg der Objektabbildung: aus einem Rechteck im AUSGABEBILD wird das
        ''' Rechteck im Quellbild. Nutzt die abgetastete Abbildung des Hinwegs und kehrt sie um.</summary>
        Public Shared Function TryAnnotationOutputToSource(outputRect As SKRect, adj As ImageAdjustments,
                                                           outputWidth As Integer, outputHeight As Integer,
                                                           ByRef sourceRect As SKRect) As Boolean
            sourceRect = SKRect.Empty
            Dim mapping As AnnotationMapping = Nothing
            If Not TryAnnotationOutputMapping(adj, outputWidth, outputHeight, mapping) Then Return False

            Dim source = mapping.OutputPointToSource(outputRect.MidX, outputRect.MidY)
            ' Breite und Hoehe gehoeren dem OBJEKT, nicht dem Bildschirm: eine Vierteldrehung
            ' tauscht sie NICHT, sie wandert in den Drehwinkel des Objekts (siehe die Pruefung
            ' "Bilddrehung addiert Rotation, aber backt sie nicht in Bounds"). Zurueck geht deshalb
            ' jede Kante ueber den Massstab ihrer eigenen Achse.
            Dim width = outputRect.Width / mapping.ScaleX
            Dim height = outputRect.Height / mapping.ScaleY
            If width <= 0 OrElse height <= 0 Then Return False
            sourceRect = New SKRect(CSng(source.X - width / 2.0), CSng(source.Y - height / 2.0),
                                    CSng(source.X + width / 2.0), CSng(source.Y + height / 2.0))
            Return True
        End Function

        Friend Shared Function TransformAnnotationForGeometry(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                              outputWidth As Integer, outputHeight As Integer) As ImageAnnotation
            If annotation Is Nothing Then Return Nothing
            If adj Is Nothing OrElse adj.SourceWidthPixels <= 0 OrElse adj.SourceHeightPixels <= 0 Then Return annotation
            ' Die Schrittfolge ist der einzige Weg. Ohne Schritte laeuft sie durch, ohne etwas zu
            ' tun - die oberen Geometriefelder werden nicht mehr gelesen.
            Dim result = TransformAnnotationThroughGeometryPipeline(annotation, adj, outputWidth, outputHeight)
            If result Is Nothing Then Return Nothing

            ' DIE EIGENE VERZERRUNG WIRD GENAU EINMAL GEDREHT, UND ZWAR HIER AM ENDE.
            '
            ' Sie wird ueber die FERTIGE Objektebene gelegt (ImageProcessorObjects.RenderAnnotationToLayer),
            ' und die ist zu diesem Zeitpunkt schon gedreht und gespiegelt. Ihr Bezugsraum ist also
            ' die endgueltige Lage des Objekts - nicht die gespeicherte, nicht eine Zwischenstufe.
            '
            ' Vorher stand die Rechnung in DREI Teilen: die eigene Drehung des Objekts einmal vor
            ' der Kette, die Vierteldrehung des Bildes je Schritt, und das Ausrichten ueberhaupt
            ' nicht. Drei Teile, die nur zusammenfallen, solange hoechstens einer von ihnen
            ' ungleich null ist. Sobald das BILD und das OBJEKT beide etwas mitbrachten, liefen sie
            ' auseinander: eine Objektspiegelung samt Vierteldrehung des Bildes um zweimal die
            ' Vierteldrehung, eine Begradigung um ihren vollen Winkel. Genau das war der Befund
            ' "bei gedrehtem Bild wirkt ein Verzerren am Objekt in die falsche Richtung".
            '
            ' Gerechnet wird vom UNVERAENDERTEN Feld aus, damit keine Zwischenstufe mehr eingeht.
            Dim conjugated = TransformOwnWarpForGeometry(annotation.OwnWarp, result.RotationDegrees,
                                                          result.FlipHorizontal, result.FlipVertical)
            If Object.ReferenceEquals(conjugated, annotation.OwnWarp) Then Return result
            ' Eine Kette ohne Wirkung gibt das Objekt des Aufrufers unveraendert zurueck - dann darf
            ' hier nichts hineingeschrieben werden, sonst traegt das Modell die Renderfassung.
            If Object.ReferenceEquals(result, annotation) Then result = annotation.Clone()
            result.OwnWarp = conjugated
            Return result
        End Function

        ''' <summary>Die Objektabbildung EINER Feldgruppe - der Weg, den es vor der geordneten
        ''' Schrittfolge allein gab, und heute die Umsetzung EINES Schrittes.
        '''
        ''' Sie deckt Beschnitt, Groesse, Vierteldrehung, Spiegelung und das Ausrichten ab - alles,
        ''' was den Bildinhalt bewegt und sich als Rechteck mit Drehwinkel ausdruecken laesst. Ein
        ''' Objekt liegt AUF diesem Inhalt und geht deshalb mit.
        '''
        ''' NICHT hier stehen die beiden projektiven Stufen, Perspektive und Bildverzerrung: sie
        ''' lassen sich nicht als Rechteck plus Winkel schreiben. Ein Objekt traegt sie in seinem
        ''' eigenen Verzerrungsfeld, das der Editor beim Bestaetigen fuellt (ApplyWarpToObjects und
        ''' das Gegenstueck fuer die Perspektive); die Punktabbildung fuer Objekte laesst beide
        ''' Stufen deshalb aus (siehe GeometryForAnnotations).</summary>
        Private Shared Function TransformAnnotationThroughGeometryFields(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                                        outputWidth As Integer, outputHeight As Integer) As ImageAnnotation
            ' DAS AUSRICHTEN IST EINE DREHUNG DES BILDINHALTS, und ein Objekt liegt auf diesem
            ' Inhalt: wer es an einer Linie im Bild ausgerichtet hat, will es nach dem Begradigen
            ' weiter an dieser Linie sehen. Es dreht deshalb mit - um denselben Mittelpunkt, um
            ' denselben Winkel, und sein eigener Drehwinkel waechst um denselben Betrag.
            '
            ' Getrennt vom Rumpf, weil der die uebrige Feldgruppe in EINEM Massstab auf die Ausgabe
            ' bringt. Mit der Begradigung darin waere dieser Massstab falsch: die erweiterte
            ' Leinwand ist groesser als das Bild, und das Objekt waere um genau diesen Betrag
            ' mitgewachsen (so war es bis hierher - das Objekt blieb waagerecht stehen und wurde
            ' dabei auch noch groesser).
            If Math.Abs(adj.StraightenDegrees) >= 0.01F AndAlso adj.SourceWidthPixels > 0 AndAlso adj.SourceHeightPixels > 0 Then
                Dim crop = ComputeGeometryCropRect(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
                Dim turned = ImageGeometryMapper.NormalizeQuarterTurn(adj.RotationDegrees)
                Dim beforeWidth = If(turned = 90 OrElse turned = 270, crop.Height, crop.Width)
                Dim beforeHeight = If(turned = 90 OrElse turned = 270, crop.Width, crop.Height)
                If beforeWidth > 0 AndAlso beforeHeight > 0 Then
                    Dim afterSize = StraightenOutputSize(beforeWidth, beforeHeight, adj.StraightenDegrees,
                                                        adj.StraightenExpandCanvas, adj.StraightenAutoCrop)
                    Dim body = TransformAnnotationThroughGeometryFieldsCore(annotation, adj, beforeWidth, beforeHeight)
                    body = StraightenAnnotation(body, beforeWidth, beforeHeight, adj.StraightenDegrees,
                                                adj.StraightenExpandCanvas, adj.StraightenAutoCrop)
                    If body Is Nothing Then Return Nothing
                    If afterSize.Width <= 0 OrElse afterSize.Height <= 0 Then Return body
                    If outputWidth = afterSize.Width AndAlso outputHeight = afterSize.Height Then Return body
                    Dim finalKind = If(body.Kind, "").Trim().ToLowerInvariant()
                    If finalKind = "watermark" AndAlso Not String.IsNullOrWhiteSpace(body.Anchor) AndAlso Not body.ScaleWithImage Then Return body
                    Return ScaleAnnotationForSource(body, outputWidth / CSng(afterSize.Width), outputHeight / CSng(afterSize.Height))
                End If
            End If
            Return TransformAnnotationThroughGeometryFieldsCore(annotation, adj, outputWidth, outputHeight)
        End Function

        ''' <summary>Die Masse nach dem Begradigen. Dieselbe Rechnung wie <see cref="ApplyStraighten"/>
        ''' und wie im Punktweg - laufen die drei auseinander, sitzt das Objekt neben dem Bild.</summary>
        Private Shared Function StraightenOutputSize(width As Double, height As Double, degrees As Single,
                                                     expandCanvas As Boolean, autoCrop As Boolean) As SKSizeI
            Dim stage = StraightenStageSize(width, height, degrees, expandCanvas, autoCrop)
            Return New SKSizeI(Math.Max(1, CInt(Math.Round(stage.Width))), Math.Max(1, CInt(Math.Round(stage.Height))))
        End Function

        ''' <summary>Dreht ein Objekt mit der Begradigung des Bildes: sein Mittelpunkt wandert um
        ''' den Bildmittelpunkt, und sein eigener Drehwinkel waechst um denselben Winkel. Den
        ''' Massstab der Stufe nimmt es mit, falls sie einen hat.
        '''
        ''' AUSGENOMMEN sind das verankerte Wasserzeichen und der Rahmen: die liegen bewusst AUF dem
        ''' fertigen Bild und loesen ihre Lage gegen die Ausgabe auf. Ein mitgekipptes Wasserzeichen
        ''' waere kein Wasserzeichen mehr.</summary>
        Private Shared Function StraightenAnnotation(annotation As ImageAnnotation, width As Double, height As Double,
                                                    degrees As Single, expandCanvas As Boolean, autoCrop As Boolean) As ImageAnnotation
            If annotation Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return annotation
            Dim kind = If(annotation.Kind, "").Trim().ToLowerInvariant()
            If kind = "frame" Then Return annotation
            If kind = "watermark" AndAlso Not String.IsNullOrWhiteSpace(annotation.Anchor) Then Return annotation

            Dim radians = degrees * Math.PI / 180.0
            Dim stage = StraightenStageSize(width, height, degrees, expandCanvas, autoCrop)
            Dim outWidth = stage.Width, outHeight = stage.Height, scale = stage.Scale
            Dim cosA = Math.Cos(radians), sinA = Math.Sin(radians)
            Dim MapPoint = Function(px As Double, py As Double) As (X As Double, Y As Double)
                               Dim dx = px - width / 2.0, dy = py - height / 2.0
                               Return (outWidth / 2.0 + scale * (cosA * dx - sinA * dy),
                                       outHeight / 2.0 + scale * (sinA * dx + cosA * dy))
                           End Function

            Dim result = annotation.Clone()
            Dim centre = MapPoint(result.XPixels + result.WidthPixels / 2.0, result.YPixels + result.HeightPixels / 2.0)
            result.WidthPixels = CSng(Math.Max(1.0, result.WidthPixels * scale))
            result.HeightPixels = CSng(Math.Max(1.0, result.HeightPixels * scale))
            result.XPixels = CSng(centre.X - result.WidthPixels / 2.0)
            result.YPixels = CSng(centre.Y - result.HeightPixels / 2.0)
            result.RotationDegrees = CSng(NormalizeObjectRotation(result.RotationDegrees + degrees))
            If IsPaintKind(kind) AndAlso result.Strokes IsNot Nothing Then
                result.Strokes = result.Strokes.Where(Function(stroke) stroke IsNot Nothing).Select(
                    Function(stroke) stroke.WithPoints(stroke.Points.Select(
                        Function(p)
                            Dim moved = MapPoint(p.X, p.Y)
                            Return New StrokePoint(CSng(moved.X), CSng(moved.Y))
                        End Function).ToList())).ToList()
            End If
            Return result
        End Function

        Private Shared Function NormalizeObjectRotation(degrees As Double) As Double
            Dim value = degrees Mod 360.0
            If value > 180.0 Then value -= 360.0
            If value <= -180.0 Then value += 360.0
            Return value
        End Function

        Private Shared Function TransformAnnotationThroughGeometryFieldsCore(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                                            outputWidth As Integer, outputHeight As Integer) As ImageAnnotation
            Dim rotation = ImageGeometryMapper.NormalizeQuarterTurn(adj.RotationDegrees)
            Dim q = rotation \ 90
            Dim preWidth = If(rotation = 90 OrElse rotation = 270, outputHeight, outputWidth)
            Dim preHeight = If(rotation = 90 OrElse rotation = 270, outputWidth, outputHeight)
            If preWidth <= 0 OrElse preHeight <= 0 Then Return annotation

            ' Annotationen leben im Pixelraum des unbeschnittenen Basisbilds. Nach ApplyCrop beginnt
            ' der Renderraum jedoch an der linken/oberen Crop-Kante. Nur auf die Restgroesse zu
            ' skalieren (das fruehere Verhalten) verschob deshalb jedes Objekt: x=500 wurde bei einem
            ' 10-%-Crop zu 450 statt zu 400. Erst den Crop-Ursprung abziehen, danach eine eventuelle
            ' Preview-/Resize-Skalierung auf die beschnittene Groesse anwenden.
            Dim crop = ComputeGeometryCropRect(adj.SourceWidthPixels, adj.SourceHeightPixels, adj)
            Dim croppedAnnotation = annotation.Clone()
            Dim kind = If(croppedAnnotation.Kind, "").Trim().ToLowerInvariant()
            Dim isAnchoredWatermark = kind = "watermark" AndAlso Not String.IsNullOrWhiteSpace(croppedAnnotation.Anchor)
            If Not isAnchoredWatermark Then
                croppedAnnotation.XPixels -= crop.Left
                croppedAnnotation.YPixels -= crop.Top
            End If
            If IsPaintKind(kind) AndAlso croppedAnnotation.Strokes IsNot Nothing AndAlso
               (crop.Left <> 0 OrElse crop.Top <> 0) Then
                croppedAnnotation.Strokes = croppedAnnotation.Strokes.Where(Function(stroke) stroke IsNot Nothing).Select(
                    Function(stroke) stroke.WithPoints(stroke.Points.Select(
                        Function(p) New StrokePoint(p.X - crop.Left, p.Y - crop.Top)).ToList())).ToList()
            End If

            ' „Größe behalten": ein verankertes Wasserzeichen, das NICHT mitwachsen soll, wird gar
            ' nicht erst umgerechnet - seine Zahlen gelten dann direkt im Ausgabebild. Die Verankerung
            ' rechnet ComputeAnnotationRect ohnehin gegen die Ausgabemaße, die Lage stimmt also weiter.
            Dim renderAnnotation As ImageAnnotation
            If isAnchoredWatermark AndAlso Not croppedAnnotation.ScaleWithImage Then
                renderAnnotation = croppedAnnotation
            Else
                renderAnnotation = ScaleAnnotationForSource(croppedAnnotation,
                                                            preWidth / CSng(crop.Width),
                                                            preHeight / CSng(crop.Height))
            End If
            If renderAnnotation Is Nothing Then Return Nothing
            ' Ein verankertes Wasserzeichen liegt auf dem FERTIGEN Bild, nicht auf dessen
            ' mitgedrehtem Inhalt. Seine X/Y-Werte sind Abstände zum Anker und werden erst in
            ' ComputeAnnotationRect gegen die endgültige Ausgabegröße aufgelöst. Würden sie hier
            ' durch die Vierteldrehung oder Spiegelung laufen, läge sowohl das Bild als auch sein
            ' Auswahlrahmen an einer falschen Kante (besonders bei 90/270 Grad).
            If isAnchoredWatermark Then Return renderAnnotation
            If q = 0 AndAlso Not adj.FlipHorizontal AndAlso Not adj.FlipVertical Then Return renderAnnotation

            Dim transformed = renderAnnotation.Clone()
            Dim objectGeometry = ImageGeometryMapper.SourceObjectToDisplay(
                New SKRect(transformed.XPixels, transformed.YPixels,
                           transformed.XPixels + transformed.WidthPixels,
                           transformed.YPixels + transformed.HeightPixels),
                preWidth, preHeight, outputWidth, outputHeight,
                rotation, adj.FlipHorizontal, adj.FlipVertical,
                transformed.RotationDegrees)
            transformed.XPixels = objectGeometry.Rect.Left
            transformed.YPixels = objectGeometry.Rect.Top
            transformed.WidthPixels = objectGeometry.Rect.Width
            transformed.HeightPixels = objectGeometry.Rect.Height
            transformed.RotationDegrees = objectGeometry.RotationDegrees
            If adj.FlipHorizontal Then transformed.FlipHorizontal = Not transformed.FlipHorizontal
            If adj.FlipVertical Then transformed.FlipVertical = Not transformed.FlipVertical
            ' Das eigene Warp-Feld wird hier bewusst NICHT angefasst. Es wird ueber die fertige
            ' Objektebene gelegt und gehoert deshalb in deren ENDGUELTIGE Lage; gedreht wird es
            ' genau einmal, am Ende der ganzen Kette (TransformAnnotationForGeometry). Je Schritt
            ' ein Stueck davon einzurechnen war der Weg, auf dem Bild- und Objektlage auseinander
            ' liefen.
            If IsPaintKind(transformed.Kind) AndAlso transformed.Strokes IsNot Nothing Then
                transformed.Strokes = transformed.Strokes.Select(
                    Function(stroke) TransformStrokeForGeometry(stroke, preWidth, preHeight, rotation, adj.FlipHorizontal, adj.FlipVertical)).
                    Where(Function(stroke) stroke IsNot Nothing).
                    ToList()
            End If
            Return transformed
        End Function

        ' Object coordinates are source-space coordinates. A confirmed geometry recipe may contain
        ' several crops/turns/resizes, so the old one-crop/one-quarter-turn shortcut is invalid.
        ''' <summary>Die Geometrie, wie ein OBJEKT sie sieht: dieselbe Schrittfolge, aber ohne
        ''' Bildverzerrung und Perspektive.
        '''
        ''' Sie ist das Gegenstueck zur Objektabbildung selbst
        ''' (<see cref="TransformAnnotationThroughGeometryFields"/>): die fasst genau diese beiden
        ''' Stufen nicht an. Wer einen Punkt fuer ein Objekt hin- oder zurueckrechnet, muss
        ''' dieselbe verkuerzte Kette nehmen, sonst laufen Hinweg und Rueckweg auseinander - ein
        ''' Zug am Objekt schriebe dann eine versetzte Lage zurueck. An den AUSGABEMASSEN aendert
        ''' das Weglassen nichts: beide Stufen geben die Groesse unveraendert weiter.
        '''
        ''' Objekte machen ein Gitterverzerren nicht ueber ihre Lage mit, sondern ueber ihr eigenes
        ''' Feld: beim Bestaetigen traegt der Editor die Verformung in ImageAnnotation.Warp ein
        ''' (ApplyWarpToObjects), und der Zeichenweg legt sie ueber den fertigen Objektinhalt. Wer
        ''' das Rechteck zusaetzlich durch den Verzerren-Schritt schickt, verschiebt es ein zweites
        ''' Mal - der Inhalt liefe sichtbar vom Bild darunter weg, am staerksten abseits der Mitte.
        ''' Die feste Kette macht es genauso: dort lief die Objektabbildung immer nur ueber
        ''' Beschnitt, Groesse, Vierteldrehung und Spiegelung.
        '''
        ''' An den AUSGABEMASSEN aendert das Weglassen nichts - ein Verzerren-Schritt gibt die
        ''' Groesse unveraendert weiter (siehe ComputeGeometryOperationOutputSize). Die verkuerzte
        ''' Kette ist also massgleich mit der vollen, und beide Richtungen bleiben zueinander
        ''' invers.</summary>
        Friend Shared Function GeometryForAnnotations(adj As ImageAdjustments) As ImageAdjustments
            If adj Is Nothing Then Return adj
            Dim steps = GeometrySteps(adj)
            If steps.Count = 0 Then Return adj
            Dim result As New ImageAdjustments With {
                .SourceWidthPixels = adj.SourceWidthPixels,
                .SourceHeightPixels = adj.SourceHeightPixels
            }
            ' Jeder Schritt traegt genau eine Sache, es reicht also, die beiden Arten wegzulassen.
            For Each stepItem In steps
                Dim kind = If(stepItem.Kind, "").Trim().ToLowerInvariant()
                If kind = "warp" OrElse kind = "perspective" Then Continue For
                result.GeometryOperations.Add(stepItem)
            Next
            Return result
        End Function

        Private Shared Function HasPerspectiveValues(adj As ImageAdjustments) As Boolean
            If adj Is Nothing Then Return False
            Return adj.PerspectiveHorizontal <> 0 OrElse adj.PerspectiveVertical <> 0 OrElse
                   adj.PerspectiveAspect <> 0 OrElse adj.PerspectiveScale <> 0 OrElse
                   adj.PerspectiveCorner0X <> 0 OrElse adj.PerspectiveCorner0Y <> 0 OrElse
                   adj.PerspectiveCorner1X <> 0 OrElse adj.PerspectiveCorner1Y <> 0 OrElse
                   adj.PerspectiveCorner2X <> 0 OrElse adj.PerspectiveCorner2Y <> 0 OrElse
                   adj.PerspectiveCorner3X <> 0 OrElse adj.PerspectiveCorner3Y <> 0
        End Function

        ''' <summary>Ein Objekt durch die geordnete Schrittfolge - SCHRITT FUER SCHRITT durch
        ''' dieselbe Routine, die auch die feste Feldgruppe abbildet.
        '''
        ''' Warum nicht einfach die vier Ecken durch die ganze Kette schicken: die Punktabbildung
        ''' kennt nur Orte. Ein Objekt hat darueber hinaus eine eigene DREHUNG, eigene
        ''' SPIEGELUNGEN und ein eigenes Verzerrungsfeld, die eine Vierteldrehung des Bildes
        ''' mitmachen muessen, und ein verankertes Wasserzeichen speichert in X/Y ueberhaupt
        ''' keinen Ort, sondern den Abstand zu seinem Anker. All das steht bereits in
        ''' <see cref="TransformAnnotationThroughGeometryFields"/>; sie je Schritt aufzurufen
        ''' spart die zweite Fassung derselben Regeln. Ohne Schritte laeuft sie durch, ohne etwas
        ''' zu tun.</summary>
        Private Shared Function TransformAnnotationThroughGeometryPipeline(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                                            outputWidth As Integer, outputHeight As Integer) As ImageAnnotation
            Dim steps = GeometrySteps(adj)
            ' Das eigene Verzerrungsfeld laeuft UNVERAENDERT durch die Kette; gedreht wird es genau
            ' einmal am Ende (TransformAnnotationForGeometry), wenn die endgueltige Lage feststeht.
            Dim current = annotation.Clone()
            Dim width = adj.SourceWidthPixels, height = adj.SourceHeightPixels
            For Each stepItem In steps
                Dim size = ComputeGeometryOperationOutputSize(width, height, stepItem)
                If size.Width <= 0 OrElse size.Height <= 0 Then Return Nothing
                Dim kind = If(stepItem.Kind, "").Trim().ToLowerInvariant()
                If kind = "canvas" Then
                    ' Eine groessere Leinwand VERSCHIEBT das Bild in ihr, sie vergroessert es nicht.
                    ' Die Feldroutine wuerde hier skalieren (so tat es die feste Kette, und ein
                    ' Objekt wuchs mit der Leinwand mit) - fuer einen eigenen Leinwandschritt ist
                    ' das Verschieben um den Ankerversatz das Richtige.
                    current = TranslateAnnotationForCanvasStep(current, stepItem.Adjustments, width, height, size.Width, size.Height)
                Else
                    Dim fields = GeometryOperation.CloneGeometryAdjustments(stepItem.Kind, stepItem.Adjustments)
                    If fields Is Nothing Then Continue For
                    fields.SourceWidthPixels = width
                    fields.SourceHeightPixels = height
                    current = TransformAnnotationThroughGeometryFields(current, fields, size.Width, size.Height)
                End If
                If current Is Nothing Then Return Nothing
                width = size.Width : height = size.Height
            Next

            ' Die Vorschau rechnet auf einer kleineren Ausgabe als das Rezept. Der letzte Schritt
            ' bringt das Objekt deshalb auf die TATSAECHLICHEN Ausgabemasse - ein verankertes
            ' Wasserzeichen, das nicht mitwachsen soll, ausgenommen.
            If current Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return current
            If width = outputWidth AndAlso height = outputHeight Then Return current
            Dim finalKind = If(current.Kind, "").Trim().ToLowerInvariant()
            If finalKind = "watermark" AndAlso Not String.IsNullOrWhiteSpace(current.Anchor) AndAlso Not current.ScaleWithImage Then Return current
            Return ScaleAnnotationForSource(current, outputWidth / CSng(width), outputHeight / CSng(height))
        End Function

        ''' <summary>Der Leinwandschritt fuer ein Objekt: es bleibt, wo es im Bild sitzt, und
        ''' wandert mit dem Bild um den Ankerversatz der neuen Leinwand. Dieselben Ankernamen und
        ''' dieselbe Rechnung wie <see cref="ApplyCanvasResize"/> - laufen die beiden auseinander,
        ''' sitzt das Objekt neben dem Bildinhalt, auf den es zeigt.</summary>
        Private Shared Function TranslateAnnotationForCanvasStep(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                                 sourceWidth As Integer, sourceHeight As Integer,
                                                                 targetWidth As Integer, targetHeight As Integer) As ImageAnnotation
            If annotation Is Nothing Then Return Nothing
            If targetWidth = sourceWidth AndAlso targetHeight = sourceHeight Then Return annotation
            Dim kind = If(annotation.Kind, "").Trim().ToLowerInvariant()
            ' Ein verankertes Wasserzeichen loest seine Lage beim Zeichnen gegen die AUSGABE auf -
            ' eine neue Leinwand versetzt es damit von selbst richtig.
            If kind = "watermark" AndAlso Not String.IsNullOrWhiteSpace(annotation.Anchor) Then Return annotation

            Dim offsetX As Single = 0, offsetY As Single = 0
            Select Case If(adj?.CanvasAnchor, "Center").Trim().ToLowerInvariant()
                Case "top-left", "left-top" : offsetX = 0 : offsetY = 0
                Case "top", "top-center" : offsetX = (targetWidth - sourceWidth) / 2.0F : offsetY = 0
                Case "top-right", "right-top" : offsetX = targetWidth - sourceWidth : offsetY = 0
                Case "left", "middle-left" : offsetX = 0 : offsetY = (targetHeight - sourceHeight) / 2.0F
                Case "right", "middle-right" : offsetX = targetWidth - sourceWidth : offsetY = (targetHeight - sourceHeight) / 2.0F
                Case "bottom-left", "left-bottom" : offsetX = 0 : offsetY = targetHeight - sourceHeight
                Case "bottom", "bottom-center" : offsetX = (targetWidth - sourceWidth) / 2.0F : offsetY = targetHeight - sourceHeight
                Case "bottom-right", "right-bottom" : offsetX = targetWidth - sourceWidth : offsetY = targetHeight - sourceHeight
                Case Else
                    offsetX = (targetWidth - sourceWidth) / 2.0F
                    offsetY = (targetHeight - sourceHeight) / 2.0F
            End Select
            If offsetX = 0 AndAlso offsetY = 0 Then Return annotation

            Dim moved = annotation.Clone()
            moved.XPixels += offsetX
            moved.YPixels += offsetY
            If IsPaintKind(kind) AndAlso moved.Strokes IsNot Nothing Then
                moved.Strokes = moved.Strokes.Where(Function(stroke) stroke IsNot Nothing).Select(
                    Function(stroke) stroke.WithPoints(stroke.Points.Select(
                        Function(p) New StrokePoint(p.X + offsetX, p.Y + offsetY)).ToList())).ToList()
            End If
            Return moved
        End Function

        ''' <summary>Überträgt eine Drehung oder Spiegelung des Objekts auf dessen lokales
        ''' Verzerrungsfeld. Die gespeicherten Werte bleiben unverändert; nur die Renderkopie wird
        ''' als Gitter abgetastet.</summary>
        Private Shared Function TransformOwnWarpForGeometry(warp As ObjectWarp,
                                                             rotationDegrees As Double,
                                                             flipH As Boolean, flipV As Boolean) As ObjectWarp
            If warp Is Nothing OrElse warp.IsEmpty Then Return warp
            If Math.Abs(rotationDegrees) < 0.0001 AndAlso Not flipH AndAlso Not flipV Then Return warp
            ' Dieselbe Auswertungsfeinheit wie der Objekt-Renderer: die konjugierte Kopie darf
            ' bei Drehung/Flip keine gröberen Segmente als die sichtbare Verformung erhalten.
            Const steps As Integer = 48
            Dim nodes((steps + 1) * (steps + 1) * 2 - 1) As Double
            For row = 0 To steps
                For column = 0 To steps
                    Dim i = (row * (steps + 1) + column) * 2
                    Dim x = column / CDbl(steps) * 100.0
                    Dim y = row / CDbl(steps) * 100.0
                    Dim source = InverseObjectWarpTransform(x, y, rotationDegrees, flipH, flipV)
                    x = source.X : y = source.Y
                    Dim moved = MovePoint(warp, x, y, 100, 100)
                    Dim target = ObjectWarpTransform(moved.X, moved.Y, rotationDegrees, flipH, flipV)
                    nodes(i) = target.X
                    nodes(i + 1) = target.Y
                Next
            Next
            Return New ObjectWarp With {.Kind = "Gitter", .Columns = steps, .Rows = steps, .Nodes = nodes}
        End Function

        Private Shared Function ObjectWarpTransform(x As Double, y As Double, rotationDegrees As Double,
                                                    flipH As Boolean, flipV As Boolean) As (X As Double, Y As Double)
            Dim radians = rotationDegrees * Math.PI / 180.0
            Dim cos = Math.Cos(radians), sin = Math.Sin(radians)
            Dim dx = x - 50.0, dy = y - 50.0
            Dim resultX = 50.0 + cos * dx - sin * dy
            Dim resultY = 50.0 + sin * dx + cos * dy
            If flipH Then resultX = 100.0 - resultX
            If flipV Then resultY = 100.0 - resultY
            Return (resultX, resultY)
        End Function

        Private Shared Function InverseObjectWarpTransform(x As Double, y As Double, rotationDegrees As Double,
                                                           flipH As Boolean, flipV As Boolean) As (X As Double, Y As Double)
            If flipH Then x = 100.0 - x
            If flipV Then y = 100.0 - y
            Return ObjectWarpTransform(x, y, -rotationDegrees, False, False)
        End Function

        ''' <summary>Striche in die Ausgabegeometrie. Ueber die gemeinsame Matrix des Mappers statt
        ''' ueber eine eigene Fallunterscheidung - die war die letzte Sorte, die ihre eigene Kopie
        ''' der Dreh- und Spiegelregeln fuehrte. Zwei Kopien derselben Formel laufen frueher oder
        ''' spaeter auseinander; hier ist es nur deshalb nie passiert, weil beide gleichzeitig
        ''' geschrieben wurden.</summary>
        Private Shared Function TransformStrokeForGeometry(stroke As BrushStroke,
                                                           preWidth As Integer, preHeight As Integer,
                                                           rotationDegrees As Integer,
                                                           flipH As Boolean, flipV As Boolean) As BrushStroke
            If stroke Is Nothing OrElse stroke.Points Is Nothing Then Return Nothing
            Dim m = ImageGeometryMapper.SourceToDisplayMatrix(preWidth, preHeight, rotationDegrees, flipH, flipV)
            Dim points As New List(Of StrokePoint)(stroke.Points.Count)
            For Each p In stroke.Points
                Dim mapped = m.MapPoint(New SKPoint(CSng(p.X), CSng(p.Y)))
                points.Add(New StrokePoint(mapped.X, mapped.Y))
            Next
            Return stroke.WithPoints(points)
        End Function

        ''' <summary>Schärfen: die Unschärfemaske auf der Helligkeit, oder das Zurückrechnen.
        ''' <paramref name="noiseLimit"/>: die Rauschschwelle in L* (schon mit dem Faktor des
        ''' Rezepts), 0 heisst ohne; der Hochpass kennt sie nicht. Die Maske entsteht aus
        ''' <paramref name="source"/> (Fassung 0); mit fertiger Maske siehe ApplySharpnessWithMask.</summary>
        Private Shared Function ApplySharpness(source As SKBitmap, amount As Single, radiusAmount As Single,
                                               detailAmount As Single, maskingAmount As Single,
                                               Optional method As SharpenMethod = SharpenMethod.UnsharpMask,
                                               Optional noiseLimit As Single = 0) As SKBitmap
            Return ApplySharpnessWithMask(source, amount, radiusAmount, detailAmount, maskingAmount, method, noiseLimit, Nothing)
        End Function

        ''' <summary><see cref="ApplySharpness"/> mit der Maske zu <paramref name="noiseLimit"/>, schon
        ''' gebaut (Fassung 1, vor der Punktkette); sie gehoert dem Aufrufer. Nothing baut sie aus
        ''' <paramref name="source"/>.</summary>
        Private Shared Function ApplySharpnessWithMask(source As SKBitmap, amount As Single, radiusAmount As Single,
                                                       detailAmount As Single, maskingAmount As Single,
                                                       method As SharpenMethod, noiseLimit As Single,
                                                       noiseMask As Single()) As SKBitmap
            If method = SharpenMethod.Deconvolution Then
                Return ApplyDeconvolutionSharpening(source, amount, radiusAmount, detailAmount, maskingAmount, noiseLimit, noiseMask)
            End If
            If method = SharpenMethod.HighPass Then Return ApplyHighPassSharpening(source, amount, radiusAmount, maskingAmount)
            Return ApplyUnsharpMask(source, amount, radiusAmount, detailAmount, maskingAmount, noiseLimit, noiseMask)
        End Function

        ' ── Der Hochpass ──────────────────────────────────────────────────────────────────
        '
        ' DAS VERFAHREN DER EBENENPROGRAMME: Ebene kopieren, Hochpassfilter mit kleinem Radius
        ' darauf, mit "Lineares Licht" ueber das Bild mischen. Der Hochpass ist Bild minus
        ' Weichzeichnung um Grau 0,5; Lineares Licht rechnet Bild + 2 * Ebene - 1. Zusammen bleibt
        ' Bild + 2 * (Bild - Weichzeichnung). Das wird hier in einem Schritt gerechnet, ohne die
        ' graue Zwischenebene und ohne deren Rundung auf 8 Bit.
        '
        ' AUF DER HELLIGKEIT wie die beiden anderen Verfahren (das entspricht der entsaettigten
        ' Hochpass-Ebene): je Kanal gerechnet hoebe der Schritt Farbsaeume und Farbrauschen mit an.
        '
        ' NICHT GEFORMT UND NICHT GEEICHT: kein Hof-Massstab, keine schwaecheren dunklen Hoefe, keine
        ' Stuetzstellen aus einer Referenz. Wer dieses Verfahren waehlt, will genau die rohe Rechnung.
        ' Der Regler Details hat hier deshalb nichts zu stellen.

        ''' <summary>Sigma der Weichzeichnung bei Radius 0 und der Zuwachs bis Radius 100: 0,3 bis
        ''' 2,0 Punkte. Die feine Zeichnung, fuer die das Verfahren da ist, liegt bei 0,3 bis 0,5.
        ''' Nicht tiefer: bei 0,2 traegt der Nachbarpunkt vier Millionstel, der Hochpass ist dann
        ''' null und der Regler haette eine Stellung, an der nichts geschieht (gemessen).</summary>
        Private Const HighPassSigmaBase As Single = 0.3F
        Private Const HighPassSigmaRange As Single = 1.7F
        ''' <summary>Staerke 100 ist "Lineares Licht" bei voller Deckkraft: der Hochpass doppelt.</summary>
        Private Const HighPassGainScale As Single = 2.0F
        ''' <summary>Weiteste Reichweite des Kerns in Punkten. Bis Sigma 1,6 sind das 2,5 Sigma, bei
        ''' 2,0 noch 2 Sigma. Fest, weil der Shader dieselben neun mal neun Punkte liest.</summary>
        Friend Const HighPassReach As Integer = 4

        ''' <summary>Sigma und Verstaerkung des Hochpasses fuer Schaerfe als Anteil von 100 (0 bis
        ''' 1,5) und den Radiusregler als Anteil von 100.</summary>
        Friend Shared Function HighPassParameters(amount As Single, radiusAmount As Single) As (Sigma As Single, Gain As Single)
            Return (HighPassSigmaBase + Clamp(radiusAmount, 0, 1) * HighPassSigmaRange,
                    Clamp(amount, 0, 1.5F) * HighPassGainScale)
        End Function

        ''' <summary>Die Gewichte der Weichzeichnung des Hochpasses: Gaussglocke fuer die Mitte und
        ''' die Abstaende 1 bis <see cref="HighPassReach"/>, jenseits von 2,5 Sigma null, Summe
        ''' ueber beide Seiten 1. Prozessor, tiefes Bild und Shader bekommen dieselben fuenf Zahlen.</summary>
        Friend Shared Function HighPassWeights(sigma As Single) As Single()
            Dim weights(HighPassReach) As Single
            Dim reach = Math.Min(HighPassReach, CInt(Math.Ceiling(2.5 * sigma)))
            Dim sum = 0.0
            For i = 0 To reach
                Dim value = Math.Exp(-(i * i) / (2.0 * sigma * sigma))
                weights(i) = CSng(value)
                sum += If(i = 0, value, 2.0 * value)
            Next
            For i = 0 To reach
                weights(i) = CSng(weights(i) / sum)
            Next
            Return weights
        End Function

        ''' <summary>Weichzeichnet eine Ebene mit den Gewichten aus <see cref="HighPassWeights"/>:
        ''' erst je Zeile, dann je Spalte, Rand fortgesetzt. Der Shader summiert in derselben Folge.</summary>
        Friend Shared Function HighPassBlurPlane(plane As Single(), width As Integer, height As Integer,
                                                 weights As Single()) As Single()
            Dim rows(width * height - 1) As Single
            Dim result(width * height - 1) As Single
            ForEachRow(width, height,
                Sub(y)
                    Dim at = y * width
                    For x = 0 To width - 1
                        Dim sum = weights(0) * plane(at + x)
                        For i = 1 To HighPassReach
                            sum += weights(i) * (plane(at + Math.Max(x - i, 0)) + plane(at + Math.Min(x + i, width - 1)))
                        Next
                        rows(at + x) = sum
                    Next
                End Sub)
            ForEachRow(width, height,
                Sub(y)
                    Dim at = y * width
                    For x = 0 To width - 1
                        Dim sum = weights(0) * rows(at + x)
                        For i = 1 To HighPassReach
                            sum += weights(i) * (rows(Math.Max(y - i, 0) * width + x) + rows(Math.Min(y + i, height - 1) * width + x))
                        Next
                        result(at + x) = sum
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Schaerfen ueber den Hochpass: die Rec.-709-Luma minus ihre Weichzeichnung, mit
        ''' der Verstaerkung aus <see cref="HighPassParameters"/> gleich auf alle drei Kanaele
        ''' addiert. Die Maskierung gewichtet wie bei der Unschaerfemaske
        ''' (<see cref="SharpenEdgeFactor"/>), damit die ALT-Vorschau auch hier stimmt.</summary>
        Private Shared Function ApplyHighPassSharpening(source As SKBitmap, amount As Single, radiusAmount As Single,
                                                        maskingAmount As Single) As SKBitmap
            Dim p = HighPassParameters(amount, radiusAmount)
            Dim gain = p.Gain
            Dim masking = Clamp(maskingAmount, 0, 1)
            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)

            Dim srcBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
                If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return result
                dstBuf = PlanePool(Of Byte).Rent(sLen)
                If stride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)
                Dim w = source.Width, h = source.Height

                Dim lumaPlane(w * h - 1) As Single
                ForEachRow(w, h,
                    Sub(y)
                        Dim rowOffset = y * stride
                        Dim at = y * w
                        For x = 0 To w - 1
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            ReadUnpremultiplied(srcBuf, rowOffset + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                            lumaPlane(at + x) = 0.2126F * cr + 0.7152F * cg + 0.0722F * cb
                        Next
                    End Sub)
                Dim blurred = HighPassBlurPlane(lumaPlane, w, h, HighPassWeights(p.Sigma))

                ForEachRow(w, h,
                    Sub(y)
                        Dim rowOffset = y * stride
                        Dim at = y * w
                        Dim upRow = If(y > 0, (y - 1) * stride, rowOffset)
                        Dim downRow = If(y < h - 1, (y + 1) * stride, rowOffset)
                        For x = 0 To w - 1
                            Dim o = rowOffset + x * 4
                            Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                            ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, a)

                            Dim pixelGain = gain
                            If masking > 0 Then
                                Dim edge = SharpenEdgeFactor(srcBuf, rowOffset, upRow, downRow, x, w, ri, gi, bi, ai)
                                pixelGain = gain * ((1.0F - masking) + masking * edge)
                            End If

                            Dim delta = pixelGain * (lumaPlane(at + x) - blurred(at + x))
                            WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                                ClampToByte(cr + delta), ClampToByte(cg + delta), ClampToByte(cb + delta), a)
                        Next
                    End Sub)

                Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
                Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(dstBuf)
            End Try
        End Function

        ' ── Die Unschärfemaske, an der Referenz geeicht ────────────────────────────────────
        '
        ' GESCHAERFT WIRD NUR DIE HELLIGKEIT: ein Bandpass der Rec.-709-Luma des fertigen Bildes
        ' (leicht weichgezeichnet minus stark weichgezeichnet), derselbe Betrag auf alle drei Kanaele.
        ' Eine fruehere Fassung schaerfte jeden Kanal fuer sich und hob damit Farbsaeume, Farbrauschen
        ' und Fehlfarben des Demosaic gleich mit an; gemessen aenderte sie bei 150 die Farbe fast so
        ' stark wie die Helligkeit (1,56 gegen 1,80), die Referenz kaum (0,25).
        '
        ' DIE WIRKUNG HAENGT AN DER KANTE: der Bandpass d wird zu d / (1 + (|d| / Hof)^3) geformt,
        ' starke Kanten bekommen also weniger als schwache, und dunkle Hoefe sind schwaecher als
        ' helle. Stärke je Reglerwert, die Sigmas je Radius und die Faktoren von Detail sind an
        ' Vorschauen des DNG-Konverters in voller Groesse geeicht (Diagnostics/Lightroommessung,
        ' schaerfeeichung.py, fuenf Bilder aus drei Kameras): die Uebertragung je Frequenz, also
        ' geschaerftes Bild gegen das eigene Nullbild, im selben Programm gemessen und zwischen 0,05
        ' und 0,35 Zyklen je Punkt angeglichen.
        '
        ' Die Regler meinen dasselbe wie in einem Preset: Schaerfe 0 bis 150, Radius 1,0 bis 3,0
        ' (unser Regler 0 bis 100), Detail 0 bis 100 mit 25 als Mitte der Referenz.

        ''' <summary>Stuetzstellen der Staerke: Reglerwert und Verstaerkung bei Radius 1, Detail 25.</summary>
        Private Shared ReadOnly SharpenAmounts As Single() = {0.0F, 25.0F, 40.0F, 60.0F, 80.0F, 150.0F}
        Private Shared ReadOnly SharpenGains As Single() = {0.0F, 1.19F, 2.01F, 3.13F, 4.28F, 7.01F}
        ''' <summary>Radius der Referenz, die Sigmas der grossen und der kleinen Unschaerfe dazu und ein
        ''' Faktor der Staerke. Skias Weichzeichner kennt nur ganze Fensterbreiten: 0,9 und 1,4 liegen
        ''' auf den Breiten 2 und 3, 2,0 auf 4; dazwischen springt die grosse Unschaerfe.</summary>
        Private Shared ReadOnly SharpenRadii As Single() = {1.0F, 1.5F, 2.0F, 3.0F}
        Private Shared ReadOnly SharpenSigmas As Single() = {0.9F, 1.4F, 1.4F, 2.0F}
        Private Shared ReadOnly SharpenInnerSigmas As Single() = {0.7F, 0.7F, 0.8F, 1.0F}
        Private Shared ReadOnly SharpenRadiusGains As Single() = {1.0F, 0.794F, 0.858F, 0.596F}
        ''' <summary>Detail 0, 25, 50, 75, 100: Faktor der Staerke.</summary>
        Private Shared ReadOnly SharpenDetails As Single() = {0.0F, 0.25F, 0.5F, 0.75F, 1.0F}
        Private Shared ReadOnly SharpenDetailGains As Single() = {0.47F, 1.0F, 1.274F, 1.493F, 1.673F}
        ''' <summary>Hof-Massstab (Anteil der vollen Helligkeit) und Staerke dunkler Hoefe.</summary>
        Private Const SharpenHalo As Single = 0.11F
        Private Const SharpenDark As Single = 0.4F

        Private Shared Function SharpenInterpolate(x As Single, xs As Single(), ys As Single()) As Single
            If x <= xs(0) Then Return ys(0)
            For i = 1 To xs.Length - 1
                If x <= xs(i) Then Return ys(i - 1) + (ys(i) - ys(i - 1)) * (x - xs(i - 1)) / (xs(i) - xs(i - 1))
            Next
            Return ys(ys.Length - 1)
        End Function

        ''' <summary>Sigma der grossen Unschaerfe, Sigma der kleinen (der Bandpass beginnt dort),
        ''' Verstaerkung (Anteil der vollen Helligkeit je Anteil Bandpass) und Hof fuer Schaerfe als
        ''' Anteil von 100 (0 bis 1,5), Radius- und Detailregler als Anteil von 100.</summary>
        Friend Shared Function SharpenParameters(amount As Single, radiusAmount As Single, detailAmount As Single) As (Sigma As Single, InnerSigma As Single, Gain As Single, Halo As Single, Dark As Single)
            Dim radius = 1.0F + Clamp(radiusAmount, 0, 1) * 2.0F
            Dim gain = SharpenInterpolate(Clamp(amount, 0, 1.5F) * 100.0F, SharpenAmounts, SharpenGains) *
                       SharpenInterpolate(radius, SharpenRadii, SharpenRadiusGains) *
                       SharpenInterpolate(Clamp(detailAmount, 0, 1), SharpenDetails, SharpenDetailGains)
            Return (SharpenInterpolate(radius, SharpenRadii, SharpenSigmas),
                    SharpenInterpolate(radius, SharpenRadii, SharpenInnerSigmas), gain, SharpenHalo, SharpenDark)
        End Function

        ''' <summary>Die Gewichte der kleinen Unschaerfe: Gaussglocke mit Radius 2, Summe 1, fuer
        ''' Mitte, Abstand 1 und Abstand 2. Ein eigener Kern, weil Skias Weichzeichner unter Sigma 0,8
        ''' gar nichts tut (Fensterbreite 1). Der Shader bekommt dieselben drei Zahlen.</summary>
        Friend Shared Function SharpenInnerWeights(sigma As Single) As (W0 As Single, W1 As Single, W2 As Single)
            Dim e1 = CSng(Math.Exp(-1.0 / (2.0 * sigma * sigma)))
            Dim e2 = CSng(Math.Exp(-4.0 / (2.0 * sigma * sigma)))
            Dim sum = 1.0F + 2.0F * e1 + 2.0F * e2
            Return (1.0F / sum, e1 / sum, e2 / sum)
        End Function

        ''' <summary>Die geformte Aenderung der Helligkeit fuer Bandpass <paramref name="d"/> (Anteil der
        ''' vollen Helligkeit).</summary>
        Private Shared Function SharpenDelta(d As Single, gain As Single, halo As Single, dark As Single) As Single
            Dim r = Math.Abs(d) / halo
            Dim shaped = d / (1.0F + r * r * r)
            If shaped < 0 Then shaped *= dark
            Return gain * shaped
        End Function

        ''' <summary>Kantenstärke, ab der die Maskierung voll durchlässt - gemessen als Summe der
        ''' Helligkeitsunterschiede zu den vier Nachbarn (0..255 je Richtung). 48 liegt deutlich über dem
        ''' Rauschen eines normal belichteten Fotos und deutlich unter einer echten Motivkante.</summary>
        Private Const SharpenEdgeFullScale As Single = 48.0F

        ''' <summary>Helligkeit eines Pixels für die Kantenmessung. Über ReadUnpremultiplied, weil die
        ''' Puffer premultipliziert vorliegen können - roh gelesen wäre in halbtransparenten Bereichen die
        ''' Alpha-Kante als Motivkante durchgegangen.</summary>
        Private Shared Function LumaAt(buf As Byte(), offset As Integer, ri As Integer, gi As Integer,
                                       bi As Integer, ai As Integer) As Single
            Dim r As Integer, g As Integer, b As Integer, a As Integer
            ReadUnpremultiplied(buf, offset, ri, gi, bi, ai, r, g, b, a)
            Return 0.299F * r + 0.587F * g + 0.114F * b
        End Function

        ''' <summary>Wie sehr ein Bildpunkt als KANTE gilt: 0 auf glatter Flaeche, 1 auf einer vollen
        ''' Motivkante. Gemessen als Summe der beiden Helligkeitsgefaelle (waagerecht, senkrecht),
        ''' bezogen auf <see cref="SharpenEdgeFullScale"/> und mit Smoothstep geglaettet.
        '''
        ''' Steht als EIGENE Funktion da, weil zwei Stellen genau dieselbe Antwort brauchen: die
        ''' Schaerfung, die damit gewichtet, und die Vorschau bei gedrueckter ALT-Taste, die genau
        ''' diese Gewichtung als Bild zeigt. Zwei Abschriften derselben Formel liefen frueher oder
        ''' spaeter auseinander - und dann zeigte die Vorschau etwas anderes, als die Schaerfung
        ''' tut. Eine Vorschau, die luegt, ist schlimmer als keine.</summary>
        Private Shared Function SharpenEdgeFactor(buf As Byte(), rowOffset As Integer, upRow As Integer,
                                                  downRow As Integer, x As Integer, w As Integer,
                                                  ri As Integer, gi As Integer, bi As Integer, ai As Integer) As Single
            ' Am Bildrand auf den Rand geklemmt, wie die restliche Randbehandlung dieser Datei.
            Dim leftOff = rowOffset + If(x > 0, (x - 1) * 4, 0)
            Dim rightOff = rowOffset + If(x < w - 1, (x + 1) * 4, (w - 1) * 4)
            Dim edge = Clamp((Math.Abs(LumaAt(buf, leftOff, ri, gi, bi, ai) - LumaAt(buf, rightOff, ri, gi, bi, ai)) +
                              Math.Abs(LumaAt(buf, upRow + x * 4, ri, gi, bi, ai) - LumaAt(buf, downRow + x * 4, ri, gi, bi, ai))) /
                             SharpenEdgeFullScale, 0, 1)
            ' Smoothstep: an beiden Enden Ableitung null, der Übergang von "glatt" nach "Kante" zieht
            ' deshalb keine sichtbare Linie ins Bild.
            Return edge * edge * (3.0F - 2.0F * edge)
        End Function

        ''' <summary>Unschärfemaske auf der Helligkeit: die Luma leicht weichgezeichnet (eigener Kern,
        ''' <see cref="SharpenInnerWeights"/>) minus ihre große Unschärfe ist der Bandpass, geformt nach
        ''' <see cref="SharpenDelta"/> und gleich auf alle drei Kanäle addiert. Sigma, Stärke und Hof
        ''' aus <see cref="SharpenParameters"/>.
        '''
        ''' BANDPASS STATT HOCHPASS: die Referenz hebt am stärksten um 0,3 Zyklen je Punkt an und
        ''' lässt die Nähe der Nyquist-Grenze stehen oder senkt sie sogar. Der Hochpass hob genau
        ''' dort am meisten an, also Rauschen und Demosaic-Reste, und blieb in der feinen Zeichnung
        ''' darunter zu schwach.
        '''
        ''' MASKIERUNG (Adobes „Maskieren", crs:SharpenEdgeMasking): die Verstärkung wird je Pixel mit der
        ''' lokalen Kantenstärke gewichtet. 0 = überall voll (wie bisher), 100 = nur noch an Kanten. Die
        ''' Formel ist eine NÄHERUNG an Adobe (deren Maske steckt im geschlossenen Camera-Raw-Kern):
        ''' gewicht = (1 − m) + m · kante, mit kante = smoothstep der Gradientensumme. Sie hat die
        ''' richtigen Endpunkte (m=0 → überall 1, m=100 → glatte Fläche 0, Kante 1) und läuft dazwischen
        ''' stetig, statt eine harte Schwelle zu ziehen - eine harte Schwelle setzt bei Rauschen sichtbare
        ''' Flecken, weil benachbarte Pixel auf verschiedene Seiten fallen.
        '''
        ''' RAUSCHSCHWELLE (<paramref name="noiseLimit"/> groesser 0, ImageProcessorSharpenThreshold.vb):
        ''' die Verstaerkung je Bildpunkt zusaetzlich mal dem Faktor der Rauschmaske, nach der
        ''' Maskierung. Bei 0 entsteht keine Maske, und die Rechnung ist bitgleich wie ohne.
        ''' <paramref name="presetMask"/>: siehe ApplySharpness.</summary>
        Private Shared Function ApplyUnsharpMask(source As SKBitmap, amount As Single, radiusAmount As Single,
                                                 detailAmount As Single, maskingAmount As Single,
                                                 Optional noiseLimit As Single = 0,
                                                 Optional presetMask As Single() = Nothing) As SKBitmap
            Dim p = SharpenParameters(amount, radiusAmount, detailAmount)
            Dim gain = p.Gain, halo = p.Halo, dark = p.Dark
            Dim masking = Clamp(maskingAmount, 0, 1)

            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            ' Rand fortgesetzt, auf ein geleertes Ziel (siehe ApplyNoiseReduction). Die Unschaerfe
            ' der Kanaele ergibt die Unschaerfe der Luma, die Luma ist linear in ihnen.
            Dim blurred = GaussianClamped(source, p.Sigma)

            Dim srcBuf As Byte() = Nothing, blurBuf As Byte() = Nothing, dstBuf As Byte() = Nothing
            Dim lumaPlane As Single() = Nothing, innerPlane As Single() = Nothing
            Dim noiseMask As Single() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim bStride, bri, bgi, bbi, bai As Integer
            Dim sLen = 0, bLen = 0
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) OrElse
               Not TryRentRgbaLikeBuffer(blurred, blurBuf, bLen, bStride, bri, bgi, bbi, bai) Then
                blurred.Dispose()
                Return result
            End If
            dstBuf = PlanePool(Of Byte).Rent(sLen)
            If stride <> source.Width * 4 Then Array.Clear(dstBuf, 0, sLen)
            Dim w = source.Width, h = source.Height
            If noiseLimit > 0 Then noiseMask = If(presetMask, BuildSharpenNoiseMask(srcBuf, stride, ri, gi, bi, ai, w, h, noiseLimit))

            ' Die kleine Unschaerfe der Luma: erst waagerecht in eine eigene Ebene, unten senkrecht
            ' daraus, Rand fortgesetzt. Der Shader summiert in derselben Reihenfolge.
            Dim k = SharpenInnerWeights(p.InnerSigma)
            Dim k0 = k.W0, k1 = k.W1, k2 = k.W2
            lumaPlane = PlanePool(Of Single).Rent(w * h)
            innerPlane = PlanePool(Of Single).Rent(w * h)
            ForEachRow(w, h,
                Sub(y)
                    Dim rowOffset = y * stride
                    Dim at = y * w
                    For x = 0 To w - 1
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(srcBuf, rowOffset + x * 4, ri, gi, bi, ai, cr, cg, cb, a)
                        lumaPlane(at + x) = 0.2126F * cr + 0.7152F * cg + 0.0722F * cb
                    Next
                End Sub)
            ForEachRow(w, h,
                Sub(y)
                    Dim at = y * w
                    For x = 0 To w - 1
                        Dim l1 = at + Math.Max(x - 1, 0), r1 = at + Math.Min(x + 1, w - 1)
                        Dim l2 = at + Math.Max(x - 2, 0), r2 = at + Math.Min(x + 2, w - 1)
                        innerPlane(at + x) = k0 * lumaPlane(at + x) + k1 * (lumaPlane(l1) + lumaPlane(r1)) +
                                             k2 * (lumaPlane(l2) + lumaPlane(r2))
                    Next
                End Sub)

            ForEachRow(w, h,
                Sub(y)
                    Dim rowOffset = y * stride
                    Dim bRow = y * bStride
                    Dim at = y * w
                    Dim u1 = Math.Max(y - 1, 0) * w, d1 = Math.Min(y + 1, h - 1) * w
                    Dim u2 = Math.Max(y - 2, 0) * w, d2 = Math.Min(y + 2, h - 1) * w
                    ' Zeilen ober-/unterhalb für den senkrechten Gradienten; am Bildrand auf die eigene
                    ' Zeile geklemmt (wie die restliche Randbehandlung dieser Datei).
                    Dim upRow = If(y > 0, (y - 1) * stride, rowOffset)
                    Dim downRow = If(y < h - 1, (y + 1) * stride, rowOffset)
                    For x = 0 To w - 1
                        Dim o = rowOffset + x * 4
                        Dim bo = bRow + x * 4
                        Dim cr As Integer, cg As Integer, cb As Integer, a As Integer
                        ReadUnpremultiplied(srcBuf, o, ri, gi, bi, ai, cr, cg, cb, a)
                        Dim lr As Integer, lg As Integer, lb As Integer, la As Integer
                        ReadUnpremultiplied(blurBuf, bo, bri, bgi, bbi, bai, lr, lg, lb, la)

                        Dim pixelGain = gain
                        If masking > 0 Then
                            Dim edge = SharpenEdgeFactor(srcBuf, rowOffset, upRow, downRow, x, w, ri, gi, bi, ai)
                            pixelGain = gain * ((1.0F - masking) + masking * edge)
                        End If
                        If noiseMask IsNot Nothing Then pixelGain *= noiseMask(at + x)

                        Dim inner = k0 * innerPlane(at + x) + k1 * (innerPlane(u1 + x) + innerPlane(d1 + x)) +
                                    k2 * (innerPlane(u2 + x) + innerPlane(d2 + x))
                        Dim d = (inner - (0.2126F * lr + 0.7152F * lg + 0.0722F * lb)) / 255.0F
                        Dim delta = SharpenDelta(d, pixelGain, halo, dark) * 255.0F
                        WritePremultiplied(dstBuf, o, ri, gi, bi, ai,
                            ClampToByte(cr + delta), ClampToByte(cg + delta), ClampToByte(cb + delta), a)
                    Next
                End Sub)

            Runtime.InteropServices.Marshal.Copy(dstBuf, 0, result.GetPixels(), sLen)
            blurred.Dispose()
            Return result
            Finally
                ReturnPooledBuffer(srcBuf)
                ReturnPooledBuffer(blurBuf)
                ReturnPooledBuffer(dstBuf)
                If lumaPlane IsNot Nothing Then PlanePool(Of Single).Return(lumaPlane)
                If innerPlane IsNot Nothing Then PlanePool(Of Single).Return(innerPlane)
                If noiseMask IsNot Nothing AndAlso noiseMask IsNot presetMask Then PlanePool(Of Single).Return(noiseMask)
            End Try
        End Function

        ' ── Vorschau der Maskierung ─────────────────────────────────────────────
        '
        ' Wie in Lightroom: ALT gedrueckt halten und den Maskierungsregler ziehen zeigt statt des
        ' Bildes die GEWICHTUNG - weiss heisst "hier wird voll geschaerft", schwarz "hier bleibt es,
        ' wie es ist". Ohne sie stellt man den Regler blind ein: an einer glatten Flaeche sieht man
        ' bei 40 und bei 70 dasselbe, und erst beim spaeteren Blick auf den Himmel faellt auf, dass
        ' das Rauschen mitgeschaerft wurde.
        '
        ' Zweigeteilt, und zwar aus einem Messgrund: die KANTENKARTE haengt nur vom Bild ab, die
        ' Gewichtung nur vom Reglerwert. Waehrend des Zuges bleibt die Karte also stehen, und jede
        ' Reglerbewegung kostet nur noch eine Punktrechnung statt eines Kettendurchlaufs. Sonst
        ' haenge die Anzeige dem Regler hinterher - bei einer Vorschau, die man zum EINSTELLEN
        ' benutzt, waere das der Sinn der Sache.

        ''' <summary>Die Kantenkarte eines Bildes: ein Byte je Bildpunkt, zeilenweise, 0 = glatte
        ''' Flaeche, 255 = volle Kante. Dieselbe Rechnung, mit der die Schaerfung gewichtet - siehe
        ''' <see cref="SharpenEdgeFactor"/>.
        '''
        ''' Das Bild muss der Zustand VOR der Schaerfung sein, sonst misst die Karte die eigene
        ''' Wirkung mit: ein geschaerftes Bild hat staerkere Kanten, die Karte zeigte mehr Weiss als
        ''' die Gewichtung wirklich hergibt, und man stellte den Regler zu hoch ein.</summary>
        Public Shared Function ComputeSharpenEdgeMap(source As SKBitmap) As Byte()
            If source Is Nothing OrElse source.Width <= 0 OrElse source.Height <= 0 Then Return Nothing
            Dim srcBuf As Byte() = Nothing
            Dim stride, ri, gi, bi, ai As Integer
            Dim sLen = 0
            Try
            If Not TryRentRgbaLikeBuffer(source, srcBuf, sLen, stride, ri, gi, bi, ai) Then Return Nothing

            Dim w = source.Width, h = source.Height
            ' Die KARTE bleibt eine eigene Belegung: sie verlaesst die Funktion und wird vom
            ' Aufrufer ueber den ganzen Reglerzug gehalten. Ein geliehenes Feld duerfte man dann
            ' nicht zurueckgeben, und ein zurueckgegebenes waere fremder Besitz.
            Dim map = New Byte(w * h - 1) {}
            ForEachRow(w, h,
                Sub(y)
                    Dim rowOffset = y * stride
                    Dim upRow = If(y > 0, (y - 1) * stride, rowOffset)
                    Dim downRow = If(y < h - 1, (y + 1) * stride, rowOffset)
                    Dim mapRow = y * w
                    For x = 0 To w - 1
                        Dim edge = SharpenEdgeFactor(srcBuf, rowOffset, upRow, downRow, x, w, ri, gi, bi, ai)
                        map(mapRow + x) = CByte(Math.Max(0, Math.Min(255, CInt(Math.Round(edge * 255.0F)))))
                    Next
                End Sub)
            Return map
            Finally
                ReturnPooledBuffer(srcBuf)
            End Try
        End Function

        ''' <summary>Das Anzeigebild zur Kantenkarte bei einem bestimmten Maskierungswert: genau die
        ''' Gewichtung, die die Schaerfung an dieser Stelle anlegt, als Graustufe.
        '''
        ''' Bei 0 ist alles weiss - die Schaerfung wirkt ueberall gleich, und das ist ehrlich so
        ''' anzuzeigen, statt die Vorschau erst ab einem Wert "interessant" werden zu lassen.</summary>
        Public Shared Function RenderSharpenMaskPreview(edgeMap As Byte(), width As Integer, height As Integer,
                                                        maskingPercent As Double) As SKBitmap
            If edgeMap Is Nothing OrElse width <= 0 OrElse height <= 0 Then Return Nothing
            If edgeMap.Length < width * height Then Return Nothing

            Dim masking = Clamp(CSng(maskingPercent / 100.0), 0, 1)
            Dim result = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Dim buffer = New Byte(width * height * 4 - 1) {}
            ForEachRow(width, height,
                Sub(y)
                    Dim mapRow = y * width
                    Dim rowOffset = mapRow * 4
                    For x = 0 To width - 1
                        Dim edge = edgeMap(mapRow + x) / 255.0F
                        Dim weight = (1.0F - masking) + masking * edge
                        Dim v = CByte(Math.Max(0, Math.Min(255, CInt(Math.Round(weight * 255.0F)))))
                        Dim o = rowOffset + x * 4
                        ' Deckend grau: Bgra8888 premultipliziert, Alpha voll - ein Grauwert ist bei
                        ' vollem Alpha in beiden Formen derselbe.
                        buffer(o) = v
                        buffer(o + 1) = v
                        buffer(o + 2) = v
                        buffer(o + 3) = 255
                    Next
                End Sub)
            Runtime.InteropServices.Marshal.Copy(buffer, 0, result.GetPixels(), buffer.Length)
            Return result
        End Function

        ''' <summary>Das Bild an genau der Stelle der Kette, an der die Schaerfung ansetzt: alles
        ''' davor gerechnet, die Schaerfung selbst und die Stufen danach neutral.
        '''
        ''' Korn und Rauschen MUESSEN mit heraus. Sie kommen nach der Schaerfung und sind fuer eine
        ''' Kantenmessung genau das, was sie ueberall sind: Kanten. Mit Korn im Bild waere die halbe
        ''' Flaeche weiss, und die Vorschau zeigte etwas, das mit der Gewichtung nichts zu tun hat.
        ''' Die Vignette faellt aus demselben Grund weg, wenn auch schwaecher: sie zieht die
        ''' Helligkeit in den Ecken zusammen und daempft dort die Gefaelle.</summary>
        Public Shared Function RenderPreSharpenBase(source As SKBitmap, adj As ImageAdjustments) As SKBitmap
            If source Is Nothing Then Return Nothing
            If adj Is Nothing Then Return CloneBitmap(source)
            Return ProcessBitmapBase(source, WithoutSharpening(adj))
        End Function

        ''' <summary>Der Gueltigkeitsstempel der Kantenkarte: derselbe Schluessel, den auch der
        ''' Rendercache benutzt, aber vom Stand OHNE Schaerfung. Er aendert sich bei jeder Einstellung,
        ''' die das Bild vor der Schaerfung anfasst, und ausdruecklich NICHT bei den Schaerfe-Reglern
        ''' selbst - sonst waere die Karte genau dann hinfaellig, wenn man sie benutzt.</summary>
        Public Shared Function PreSharpenKey(adj As ImageAdjustments) As String
            If adj Is Nothing Then Return ""
            Return ComputeBaseKey(WithoutSharpening(adj))
        End Function

        ''' <summary>Ein Klon ohne Schaerfung und ohne die Stufen danach. EINE Stelle, damit Stempel
        ''' und Bild nicht auseinanderlaufen koennen.</summary>
        Private Shared Function WithoutSharpening(adj As ImageAdjustments) As ImageAdjustments
            Dim unsharpened = adj.Clone()
            unsharpened.Sharpness = 0
            unsharpened.SharpenRadius = 0
            unsharpened.SharpenDetail = 0
            unsharpened.SharpenMasking = 0
            unsharpened.SharpenMethod = SharpenMethod.UnsharpMask
            unsharpened.SharpenNoiseThreshold = 0
            unsharpened.SharpenNoiseThresholdModel = 0
            unsharpened.SharpenDeconvolutionModel = 0
            If Not unsharpened.TransparentEdgeMatters() Then unsharpened.TransparentEdgeModel = 0
            unsharpened.Vignette = 0
            unsharpened.TiltShiftAmount = 0
            unsharpened.ExtensionSettings = ""
            unsharpened.Grain = 0
            unsharpened.AddNoise = 0
            Return unsharpened
        End Function

        ''' <summary>Taugt die Bitmap fuer <see cref="ReorderQuarterTurn"/>? Skia zeichnet eine
        ''' Vierteldrehung oder Spiegelung ohne Abtastung auf eine geleerte Flaeche, und fuer diese
        ''' Farbtypen mit vormultipliziertem oder deckendem Alpha ist das ein reines Umsetzen der
        ''' Bildpunkte. Unvormultipliziert rechnet Skia ueber das Vormultiplizieren und zurueck, das
        ''' ist kein Umsetzen und bleibt bei der Zeichnung. Gilt fuer Quelle und Ziel: der Weg liest
        ''' und schreibt ueber eine Span ueber den ganzen Pixelspeicher, die Zeilenlaenge muss daher
        ''' ein Vielfaches der Punktgroesse sein und der Speicher unter 2 GB bleiben. Darueber (ab
        ''' rund 268 MP in 16 Bit) zeichnet Skia, mit demselben Ergebnis.</summary>
        Private Shared Function ReorderQuarterTurnSupported(bitmap As SKBitmap) As Boolean
            If bitmap Is Nothing Then Return False
            Dim info = bitmap.Info
            If info.Width <= 0 OrElse info.Height <= 0 Then Return False
            If info.AlphaType <> SKAlphaType.Premul AndAlso info.AlphaType <> SKAlphaType.Opaque Then Return False
            Select Case info.ColorType
                Case SKColorType.Bgra8888, SKColorType.Rgba8888, SKColorType.Rgba16161616, SKColorType.Alpha8
                    Dim length As IntPtr
                    If bitmap.GetPixels(length) = IntPtr.Zero Then Return False
                    If bitmap.RowBytes Mod info.BytesPerPixel <> 0 Then Return False
                    Dim needed = CLng(bitmap.RowBytes) * (info.Height - 1) + CLng(info.Width) * info.BytesPerPixel
                    Return length.ToInt64() >= needed AndAlso length.ToInt64() <= Integer.MaxValue
                Case Else
                    Return False
            End Select
        End Function

        ''' <summary>Vierteldrehung im Uhrzeigersinn um <paramref name="quarter"/> Schritte, danach
        ''' waagerecht und senkrecht gespiegelt, in EINEM verwalteten Durchgang auf mehreren Kernen.
        ''' Dasselbe wie die beiden Zeichnungen in ApplyGeometryTransforms (Drehung, dann Spiegeln,
        ''' je mit ihrem Ausschnitt): <paramref name="rotatedClip"/> ist der Ausschnitt der Drehung im
        ''' gedrehten Bild, <paramref name="finalClip"/> der des Spiegelns im Ergebnis; ausserhalb
        ''' bleibt der Punkt durchsichtig. Skia brauchte dafuer an einer Vorschau von 3072 Punkten
        ''' rund 110 ms mit 8 Bit und 230 bis 360 ms mit 16 Bit, die Umordnung rund 5 bis 9 ms
        ''' (Geometriemessung skia). <paramref name="result"/> hat die Masse des gedrehten Bilds und
        ''' denselben Farbtyp; jeder Punkt wird geschrieben. Beide Bitmaps muessen
        ''' <see cref="ReorderQuarterTurnSupported"/> bestehen.
        '''
        ''' Gerechnet wird in Baendern zu <see cref="QuarterTurnTile"/> Zeilen des Ergebnisses, ab
        ''' <see cref="ParallelPixelThreshold"/> auf mehreren Kernen, bei 90 und 270 Grad innerhalb
        ''' des Bands in Kacheln zu ebenso vielen Spalten: eine Kachel liest dann nur so viele Zeilen
        ''' der Quelle, und die bleiben im Zwischenspeicher. Gelesen und geschrieben wird ueber eine
        ''' Span statt ueber Marshal je Punkt. Gemessen an 61 MP auf einem Kern Faktor 1,5 bis 3,
        ''' auf allen Kernen begrenzt die Speicherbandbreite, dort bleibt es etwa gleich
        ''' (Pruefstand, MESSUNG Vierteldrehung).</summary>
        Private Shared Sub ReorderQuarterTurn(source As SKBitmap, result As SKBitmap, quarter As Integer,
                                              flipHorizontal As Boolean, flipVertical As Boolean,
                                              rotatedClip As SKRectI, finalClip As SKRectI)
            Dim rw = result.Width, rh = result.Height
            Dim bands = (rh + QuarterTurnTile - 1) \ QuarterTurnTile
            ' Eine Span darf nicht in einen Lambda; der Bandkoerper ist deshalb eine eigene Methode.
            Dim band As Action(Of Integer) =
                Sub(index As Integer)
                    Dim y0 = index * QuarterTurnTile
                    ReorderQuarterTurnBand(source, result, quarter, flipHorizontal, flipVertical, rotatedClip, finalClip,
                                           y0, Math.Min(rh, y0 + QuarterTurnTile))
                End Sub
            If CLng(rw) * rh < ParallelPixelThreshold Then
                For index = 0 To bands - 1
                    band(index)
                Next
            Else
                Parallel.For(0, bands, band)
            End If
            result.NotifyPixelsChanged()
        End Sub

        ''' <summary>Kantenlaenge der Kacheln von <see cref="ReorderQuarterTurn"/> in Punkten. 64 war
        ''' in der Messung zum Umbau im Mittel die beste, 32 und 128 schwankten.</summary>
        Private Const QuarterTurnTile As Integer = 64

        ''' <summary>Ein Band von <see cref="ReorderQuarterTurn"/>, die Zeilen y0 bis y1 - 1 des
        ''' Ergebnisses, nach der Punktgroesse auf den passenden Elementtyp verteilt.</summary>
        Private Shared Sub ReorderQuarterTurnBand(source As SKBitmap, result As SKBitmap, quarter As Integer,
                                                  flipHorizontal As Boolean, flipVertical As Boolean,
                                                  rotatedClip As SKRectI, finalClip As SKRectI, y0 As Integer, y1 As Integer)
            Select Case source.Info.BytesPerPixel
                Case 4
                    ReorderQuarterTurnBand(Of UInteger)(source, result, quarter, flipHorizontal, flipVertical, rotatedClip, finalClip, y0, y1)
                Case 8
                    ReorderQuarterTurnBand(Of ULong)(source, result, quarter, flipHorizontal, flipVertical, rotatedClip, finalClip, y0, y1)
                Case Else
                    ReorderQuarterTurnBand(Of Byte)(source, result, quarter, flipHorizontal, flipVertical, rotatedClip, finalClip, y0, y1)
            End Select
        End Sub

        ''' <summary>Der Bandkoerper mit T als ganzem Bildpunkt (4, 8 oder 1 Byte). Alle Versaetze
        ''' zaehlen in Punkten, nicht in Bytes; die Zeilenlaenge ist ein Vielfaches der
        ''' Punktgroesse, das prueft <see cref="ReorderQuarterTurnSupported"/>.</summary>
        Private Shared Sub ReorderQuarterTurnBand(Of T As Structure)(source As SKBitmap, result As SKBitmap, quarter As Integer,
                                                                     flipHorizontal As Boolean, flipVertical As Boolean,
                                                                     rotatedClip As SKRectI, finalClip As SKRectI,
                                                                     y0 As Integer, y1 As Integer)
            Dim bpp = source.Info.BytesPerPixel
            Dim sw = source.Width, sh = source.Height
            Dim rw = result.Width, rh = result.Height
            Dim sourceStride = source.RowBytes \ bpp
            Dim resultStride = result.RowBytes \ bpp
            Dim sourcePixels = MemoryMarshal.Cast(Of Byte, T)(source.GetPixelSpan())
            Dim resultPixels = MemoryMarshal.Cast(Of Byte, T)(result.GetPixelSpan())
            ' Schrittweite in der Quelle, wenn xf (die Spalte im gedrehten Bild) um eins waechst,
            ' und mit dem waagerechten Spiegeln, wenn x im Ergebnis um eins waechst.
            Dim stepPerX As Integer
            Select Case quarter
                Case 1 : stepPerX = -sourceStride
                Case 2 : stepPerX = -1
                Case 3 : stepPerX = sourceStride
                Case Else : stepPerX = 1
            End Select
            If flipHorizontal Then stepPerX = -stepPerX
            ' Die Spalten des Ergebnisses, deren gespiegelter Punkt im Ausschnitt der Drehung liegt.
            Dim rotatedLeft = If(flipHorizontal, rw - rotatedClip.Right, rotatedClip.Left)
            Dim rotatedRight = If(flipHorizontal, rw - rotatedClip.Left, rotatedClip.Right)
            Dim runLeft = Math.Max(finalClip.Left, rotatedLeft)
            Dim runRight = Math.Min(finalClip.Right, rotatedRight)
            ' Der Quellpunkt zur Spalte x = 0 ist xf = 0 oder, gespiegelt, rw - 1.
            Dim xf0 = If(flipHorizontal, rw - 1, 0)
            ' Erst je Zeile: was ausserhalb der Ausschnitte liegt, wird durchsichtig, und fuer die
            ' uebrigen Zeilen steht der Quellpunkt zu x = 0 fest.
            Dim rows = y1 - y0
            Dim rowSources(rows - 1) As Integer
            Dim rowCopied(rows - 1) As Boolean
            For y = y0 To y1 - 1
                Dim rowTarget = y * resultStride
                Dim yf = If(flipVertical, rh - 1 - y, y)
                If y < finalClip.Top OrElse y >= finalClip.Bottom OrElse yf < rotatedClip.Top OrElse yf >= rotatedClip.Bottom OrElse
                   runRight <= runLeft Then
                    resultPixels.Slice(rowTarget, rw).Clear()
                    Continue For
                End If
                If runLeft > 0 Then resultPixels.Slice(rowTarget, runLeft).Clear()
                If runRight < rw Then resultPixels.Slice(rowTarget + runRight, rw - runRight).Clear()
                Select Case quarter
                    Case 1 : rowSources(y - y0) = (sh - 1 - xf0) * sourceStride + yf
                    Case 2 : rowSources(y - y0) = (sh - 1 - yf) * sourceStride + (sw - 1 - xf0)
                    Case 3 : rowSources(y - y0) = xf0 * sourceStride + (sw - 1 - yf)
                    Case Else : rowSources(y - y0) = yf * sourceStride + xf0
                End Select
                rowCopied(y - y0) = True
            Next
            ' Dann Kachel fuer Kachel. Bei 0 und 180 Grad liest die Quelle ohnehin am Stueck, dort
            ' ist die Kachel die ganze Zeile.
            Dim tileWidth = If(quarter = 1 OrElse quarter = 3, QuarterTurnTile, Math.Max(1, runRight - runLeft))
            Dim x0 = runLeft
            While x0 < runRight
                Dim x1 = Math.Min(runRight, x0 + tileWidth)
                For i = 0 To rows - 1
                    If Not rowCopied(i) Then Continue For
                    Dim rowTarget = (y0 + i) * resultStride
                    Dim rowSource = rowSources(i)
                    For x = x0 To x1 - 1
                        resultPixels(rowTarget + x) = sourcePixels(rowSource + x * stepPerX)
                    Next
                Next
                x0 = x1
            End While
        End Sub

        ''' <summary>ApplyGeometryTransforms ueber <see cref="ReorderQuarterTurn"/>: die beiden
        ''' Leinwaende entstehen wie dort, aber nur, um mit ClipCanvasToOccupied denselben
        ''' Ausschnitt und dasselbe belegte Rechteck zu bestimmen; gezeichnet wird nicht. Nothing,
        ''' wenn der Weg nicht greift, dann zeichnet ApplyGeometryTransforms wie bisher.</summary>
        Private Shared Function TryApplyGeometryTransformsReordered(source As SKBitmap, adj As ImageAdjustments, normalized As Integer,
                                                                    ByRef occupied As SKRectI?) As SKBitmap
            If SerialGeometryForChecks OrElse Not ReorderQuarterTurnSupported(source) Then Return Nothing
            Dim sw = source.Width, sh = source.Height
            Dim rw = If(normalized = 90 OrElse normalized = 270, sh, sw)
            Dim rh = If(normalized = 90 OrElse normalized = 270, sw, sh)
            Dim result = New SKBitmap(rw, rh, source.ColorType, source.AlphaType)
            If Not ReorderQuarterTurnSupported(result) Then
                result.Dispose()
                Return Nothing
            End If
            Dim stepOccupied = occupied
            Dim rotatedClip As SKRectI
            Using canvas = New SKCanvas(result)
                Select Case normalized
                    Case 90
                        canvas.Translate(rw, 0)
                        canvas.RotateDegrees(90)
                    Case 180
                        canvas.Translate(rw, rh)
                        canvas.RotateDegrees(180)
                    Case 270
                        canvas.Translate(0, rh)
                        canvas.RotateDegrees(270)
                End Select
                stepOccupied = ClipCanvasToOccupied(canvas, stepOccupied, SKMatrix.Identity, sw, sh, rw, rh, antialiased:=False)
                rotatedClip = canvas.DeviceClipBounds
            End Using
            Dim finalClip = New SKRectI(0, 0, rw, rh)
            If adj.FlipHorizontal OrElse adj.FlipVertical Then
                Using canvas = New SKCanvas(result)
                    Dim matrix = SKMatrix.Identity
                    If adj.FlipHorizontal Then
                        matrix = matrix.PostConcat(SKMatrix.CreateScale(-1, 1, rw / 2.0F, rh / 2.0F))
                    End If
                    If adj.FlipVertical Then
                        matrix = matrix.PostConcat(SKMatrix.CreateScale(1, -1, rw / 2.0F, rh / 2.0F))
                    End If
                    canvas.SetMatrix(matrix)
                    stepOccupied = ClipCanvasToOccupied(canvas, stepOccupied, SKMatrix.Identity, rw, rh, rw, rh, antialiased:=False)
                    finalClip = canvas.DeviceClipBounds
                End Using
            End If
            ReorderQuarterTurn(source, result, normalized \ 90, adj.FlipHorizontal, adj.FlipVertical, rotatedClip, finalClip)
            occupied = stepOccupied
            Return result
        End Function

        Private Shared Function ApplyGeometryTransforms(source As SKBitmap, adj As ImageAdjustments,
                                                        Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            If adj.RotationDegrees = 0 AndAlso Not adj.FlipHorizontal AndAlso Not adj.FlipVertical Then
                Return source
            End If

            Dim normalized = ((adj.RotationDegrees Mod 360) + 360) Mod 360
            ' Fuer die ueblichen Farbtypen ein verwaltetes Umsetzen in einem Durchgang, bytegleich
            ' zu den beiden Zeichnungen darunter (ReorderQuarterTurn).
            If normalized Mod 90 = 0 Then
                Dim reordered = TryApplyGeometryTransformsReordered(source, adj, normalized, occupied)
                If reordered IsNot Nothing Then Return reordered
            End If
            Dim sw = source.Width
            Dim sh = source.Height
            Dim rw = If(normalized = 90 OrElse normalized = 270, sh, sw)
            Dim rh = If(normalized = 90 OrElse normalized = 270, sw, sh)

            ' Farbtyp/Alpha der Quelle DURCHREICHEN: das war die einzige Stufe der
            ' Geometriekette ohne (Crop, Straighten, Resize, Canvas tun es alle) - nach Drehung/Flip
            ' lief die Pipeline im Plattform-Default-Format. Auf Plattformen, deren N32 nicht
            ' Bgra8888 ist, fielen danach alle Bgra-only-Pfade still um (Auswahl-Composite,
            ' Filmnegativ-Messung, Vignette-Pufferpfad).
            Dim rotated = New SKBitmap(rw, rh, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(rotated)
                canvas.Clear(SKColors.Transparent)
                Select Case normalized
                    Case 90
                        canvas.Translate(rw, 0)
                        canvas.RotateDegrees(90)
                    Case 180
                        canvas.Translate(rw, rh)
                        canvas.RotateDegrees(180)
                    Case 270
                        canvas.Translate(0, rh)
                        canvas.RotateDegrees(270)
                End Select
                occupied = ClipCanvasToOccupied(canvas, occupied, SKMatrix.Identity, sw, sh, rw, rh, antialiased:=False)
                DrawBitmapShared(canvas, source, 0, 0)
            End Using

            If Not adj.FlipHorizontal AndAlso Not adj.FlipVertical Then Return rotated

            Dim w = rotated.Width
            Dim h = rotated.Height
            Dim result = New SKBitmap(w, h, rotated.ColorType, rotated.AlphaType)
            Using canvas = New SKCanvas(result)
                ' Nur mit Rechteck: diese Stufe deckt sonst jeden Punkt selbst und leert nicht vorher.
                ' Mit Clip bliebe ausserhalb stehen, was der neue Speicher zufaellig enthaelt.
                If occupied.HasValue Then canvas.Clear(SKColors.Transparent)
                Dim matrix = SKMatrix.Identity
                If adj.FlipHorizontal Then
                    matrix = matrix.PostConcat(SKMatrix.CreateScale(-1, 1, w / 2.0F, h / 2.0F))
                End If
                If adj.FlipVertical Then
                    matrix = matrix.PostConcat(SKMatrix.CreateScale(1, -1, w / 2.0F, h / 2.0F))
                End If
                canvas.SetMatrix(matrix)
                occupied = ClipCanvasToOccupied(canvas, occupied, SKMatrix.Identity, w, h, w, h, antialiased:=False)
                DrawBitmapShared(canvas, rotated, 0, 0)
            End Using
            rotated.Dispose()
            Return result
        End Function

        ''' <summary>Kurzform der Rasterverzerrung fuer den Render-Schluessel. Die Knoten selbst
        ''' waeren hunderte Zahlen im Schluessel jeder Kachel - gerundete Summen genuegen, um eine
        ''' Aenderung zu erkennen, und ein gezogener Punkt aendert sie garantiert.</summary>
        Private Shared Function ImageWarpSignature(v As ObjectWarp) As String
            If v Is Nothing OrElse v.IsEmpty Then Return ""
            Dim sum = 0.0, weighted = 0.0
            For i = 0 To v.Nodes.Length - 1
                sum += v.Nodes(i)
                weighted += v.Nodes(i) * (i + 1)
            Next
            Dim plain = String.Format(Globalization.CultureInfo.InvariantCulture, "{0}:{1}x{2}:{3:F4}:{4:F4}",
                                      v.Kind, v.Columns, v.Rows, sum, weighted)
            ' Die oertliche Verfeinerung haengt sich nur an, wo es eine gibt: der Schluessel aller
            ' uebrigen Verzerrungen bleibt, wie er war.
            If v.RefinementVersion = 0 OrElse v.RefinedNodes Is Nothing Then Return plain
            Dim fine = 0.0, fineWeighted = 0.0
            For i = 0 To v.RefinedNodes.Length - 1
                fine += v.RefinedNodes(i)
                fineWeighted += v.RefinedNodes(i) * (i + 1)
            Next
            Dim cellSum = 0L
            If v.RefinedCells IsNot Nothing Then
                For i = 0 To v.RefinedCells.Length - 1
                    cellSum += CLng(v.RefinedCells(i)) * (i + 1) + If(v.RefinedSubdivisions IsNot Nothing AndAlso i < v.RefinedSubdivisions.Length, v.RefinedSubdivisions(i), 0)
                Next
            End If
            Return String.Format(Globalization.CultureInfo.InvariantCulture, "{0}:r{1}:{2}:{3}:{4:F6}:{5:F6}",
                                 plain, v.RefinementVersion, v.RefinedNodes.Length, cellSum, fine, fineWeighted)
        End Function

        ''' <summary>Die Verzerrung ueber ein KNOTENRASTER (Gitter, Linien, Verformen). Sie steht als
        ''' Rezeptwert im Bild und laeuft deshalb bei jedem Render mit, statt einmal in die Pixel
        ''' gebacken zu werden.
        '''
        ''' Sie ist die ERSTE Stufe der Kette, noch vor dem Beschnitt: das Raster liegt im
        ''' unbeschnittenen Quellraum, genau dort, wo es auch gezogen wurde. Liefe sie spaeter,
        ''' bedeuteten dieselben Prozentwerte nach jedem Zuschnitt etwas anderes.
        '''
        ''' Die Masse bleiben gleich - aus demselben Grund wie bei der Perspektive: die Stufe laeuft
        ''' im Bild- UND im Maskenweg, und unterschiedliche Ausgabemasse liessen die Maske nicht mehr
        ''' aufs Bild passen. Was aus dem Rahmen geschoben wird, ist abgeschnitten; wo nichts mehr
        ''' liegt, bleibt es durchsichtig.</summary>
        Private Shared Function ApplyImageWarp(source As SKBitmap, adj As ImageAdjustments,
                                               Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            If source Is Nothing OrElse adj Is Nothing Then Return source
            Dim v = adj.ImageWarp
            If v Is Nothing OrElse v.IsEmpty OrElse Not String.Equals(v.Kind, "Gitter", StringComparison.Ordinal) Then Return source
            ' Mit oertlicher Verfeinerung (kleine Pinsel beim Verfluessigen) ueber deren Netz. Ein
            ' Feld ohne sie nimmt unveraendert den Weg darunter.
            Dim refined = RefinedWarpMesh.TryGet(v)
            If refined IsNot Nothing Then
                Dim refinedResult = ImageGeometryMapper.WarpOverRefinedGrid(source, refined, source.Width, source.Height, 0, 0)
                If refinedResult Is Nothing Then Return source
                occupied = Nothing
                Return refinedResult
            End If
            Dim count = (v.Columns + 1) * (v.Rows + 1)
            ' Unbewegt heisst unbenutzt: kein Umkopieren, keine Neuabtastung.
            Dim moved = False
            For rowIdx = 0 To v.Rows
                For colIdx = 0 To v.Columns
                    Dim i = (rowIdx * (v.Columns + 1) + colIdx) * 2
                    If Math.Abs(v.Nodes(i) - colIdx * 100.0 / v.Columns) > 0.01 OrElse
                       Math.Abs(v.Nodes(i + 1) - rowIdx * 100.0 / v.Rows) > 0.01 Then
                        moved = True
                        Exit For
                    End If
                Next
                If moved Then Exit For
            Next
            If Not moved Then Return source

            Dim zx(count - 1) As Single
            Dim zy(count - 1) As Single
            For i = 0 To count - 1
                zx(i) = CSng(v.Nodes(i * 2) / 100.0 * source.Width)
                zy(i) = CSng(v.Nodes(i * 2 + 1) / 100.0 * source.Height)
            Next
            Dim warped = ImageGeometryMapper.WarpOverGrid(source, v.Columns, v.Rows, zx, zy)
            If warped Is Nothing OrElse Object.ReferenceEquals(warped, source) Then Return source
            ' Das Raster bildet ein Rechteck nicht auf ein Rechteck ab: ab hier gilt keines mehr,
            ' die folgenden Stufen rechnen wieder ueber das ganze Bild.
            occupied = Nothing
            Return warped
        End Function

        ''' <summary>Perspektivische Verzerrung. Die Bildmasse bleiben gleich - was aus dem Rahmen
        ''' kippt, wird abgeschnitten, und wo nichts mehr liegt, bleibt es durchsichtig. Der Regler
        ''' "Groesse" ist dafuer da, die leeren Ecken wieder zuzudecken.
        '''
        ''' Warum die Masse gleich bleiben: die Stufe laeuft im Bild- UND im Maskenweg. Wuerde sie
        ''' die Groesse aendern, muessten beide Wege exakt dieselbe neue Groesse errechnen, sonst
        ''' passt die Maske nicht mehr aufs Bild. Gleiche Masse machen das zur Selbstverstaendlichkeit
        ''' statt zu einer Bedingung, an die jemand denken muss.</summary>
        Private Shared Function ApplyPerspective(source As SKBitmap, adj As ImageAdjustments,
                                                 Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            If source Is Nothing OrElse adj Is Nothing Then Return source
            Dim m = ImageGeometryMapper.WarpMatrix(source.Width, source.Height,
                                                          adj.PerspectiveHorizontal, adj.PerspectiveVertical,
                                                          adj.PerspectiveAspect, adj.PerspectiveScale,
                                                          ImageGeometryMapper.CornerOffset(adj))
            ' Unbenutzt heisst unbenutzt: kein Umkopieren, keine Neuabtastung.
            If m.IsIdentity Then Return source

            Dim result = New SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                canvas.Clear(SKColors.Transparent)
                canvas.SetMatrix(m)
                occupied = ClipCanvasToOccupied(canvas, occupied, SKMatrix.Identity,
                                                source.Width, source.Height, source.Width, source.Height, antialiased:=True)
                If Not DrawSampledAntialiasedInBands(canvas, result, source, 0, 0) Then
                    Using paint = New SKPaint With {.IsAntialias = True}
                        DrawBitmapSampled(canvas, source, 0, 0, SamplingHigh, paint)
                    End Using
                End If
            End Using
            Return result
        End Function

        Private Shared Function ApplyStraighten(source As SKBitmap, adj As ImageAdjustments,
                                                Optional ByRef occupied As SKRectI? = Nothing) As SKBitmap
            Dim degrees = adj.StraightenDegrees
            If Math.Abs(degrees) < 0.01F Then Return source

            ' EINE Leinwandrechnung fuer alle drei Faelle (erweitern, automatisch zuschneiden,
            ' lassen wie sie ist) - siehe StraightenStageSize. Die Zeichnung ist in allen drei
            ' dieselbe: um die Mitte der neuen Leinwand drehen und die Vorlage mittig darauf
            ' legen; ohne Massstab ist die Skalierung eine Eins.
            Dim stage = StraightenStageSize(source.Width, source.Height, degrees,
                                            adj.StraightenExpandCanvas, adj.StraightenAutoCrop)
            Dim targetWidth = Math.Max(1, CInt(stage.Width))
            Dim targetHeight = Math.Max(1, CInt(stage.Height))

            Dim result = New SKBitmap(targetWidth, targetHeight, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                ' Siehe ApplyCanvasResize: gefuellt wird einmal am Ende der Kette.
                canvas.Clear(SKColors.Transparent)
                canvas.Translate(targetWidth / 2.0F, targetHeight / 2.0F)
                canvas.Scale(CSng(stage.Scale))
                canvas.RotateDegrees(degrees)
                occupied = ClipCanvasToOccupied(canvas, occupied,
                                                SKMatrix.CreateTranslation(-source.Width / 2.0F, -source.Height / 2.0F),
                                                source.Width, source.Height, targetWidth, targetHeight, antialiased:=True)
                If Not DrawSampledAntialiasedInBands(canvas, result, source, -source.Width / 2.0F, -source.Height / 2.0F) Then
                    Using paint = New SKPaint With {.IsAntialias = True}
                        DrawBitmapSampled(canvas, source, -source.Width / 2.0F, -source.Height / 2.0F, SamplingHigh, paint)
                    End Using
                End If
            End Using
            Return result
        End Function

        ''' <summary>Das fertig gerechnete ANZEIGEBILD, wie es der Editor zeigt - Besitz beim
        ''' Aufrufer. Fuer alles, was auf dem gesehenen Bild arbeiten muss statt auf der Datei:
        ''' Zauberstab, Objektauswahl per Modell.
        '''
        ''' <paramref name="workingFull"/> ist das Arbeitsbild, falls schon eines vorliegt; sonst
        ''' wird die Quelle gelesen. Es wird HIER verbraucht, der Aufrufer gibt es nicht selbst
        ''' frei.</summary>
        Public Shared Function RenderDisplayImage(sourcePath As String, adj As ImageAdjustments,
                                                 Optional workingFull As SKBitmap = Nothing) As SKBitmap
            Try
                ' Das Arbeitsbild bringt seine Belichtung im Rezept mit (ExposureInSource, vom
                ' Editor gesetzt); eine frisch gelesene Quelle meldet sie ueber DecodeForRender.
                Dim renderAdj = adj
                Using original = If(workingFull, DecodeForRender(sourcePath, adj, renderAdj))
                    If original Is Nothing Then Return Nothing
                    Return ProcessBitmap(original, renderAdj)
                End Using
            Catch ex As Exception
                Return Nothing
            End Try
        End Function

        ''' <summary>Dekodiert und verarbeitet das Bild (alle Anpassungen/Objekte gebacken) und liefert die
        ''' Zauberstab-Maske am Saatpunkt in Bildpixeln. <paramref name="bounds"/> ist das umschließende
        ''' Rechteck in Bildpixeln.</summary>
        ''' <param name="workingFull">Arbeitsbild statt Datei-Decode (siehe SaveImage; Besitz wechselt hierher).</param>
        Public Shared Function BuildMagicWandMaskFromFile(sourcePath As String, adj As ImageAdjustments,
                                                          seedX As Integer, seedY As Integer, tolerance As Single,
                                                          ByRef bounds As SKRectI,
                                                          Optional workingFull As SKBitmap = Nothing,
                                                          Optional confineRect As SKRectI = Nothing,
                                                          Optional confine As SKBitmap = Nothing) As SKBitmap
            bounds = SKRectI.Empty
            Using processed = RenderDisplayImage(sourcePath, adj, workingFull)
                If processed Is Nothing Then Return Nothing
                Return BuildMagicWandMask(processed, seedX, seedY, tolerance, bounds, confineRect, confine)
            End Using
        End Function

        ''' <summary>Kante verfeinern mit dem Bild als Führung, das der Zauberstab auch sieht: die
        ''' fertige Anzeige samt Reglern, in der Größe des Koordinatensystems der Auswahl.</summary>
        Public Shared Function RefineSelectionEdgeFromFile(sourcePath As String, adj As ImageAdjustments,
                                                           mask As SKBitmap, rect As SKRectI, amount As Integer,
                                                           Optional workingFull As SKBitmap = Nothing) As (Mask As SKBitmap, Rect As SKRectI)?
            Using processed = RenderDisplayImage(sourcePath, adj, workingFull)
                If processed Is Nothing Then Return Nothing
                Return RefineSelectionEdge(mask, rect, processed, amount)
            End Using
        End Function

        Private Shared Function Clamp(value As Single, min As Single, max As Single) As Single
            If Single.IsNaN(value) OrElse Single.IsInfinity(value) Then Return min
            Return Math.Max(min, Math.Min(max, value))
        End Function

        Private Shared Function ClampToByte(value As Double) As Byte
            If Double.IsNaN(value) Then Return 0
            Return CByte(Math.Max(0.0, Math.Min(255.0, Math.Round(value))))
        End Function

        Private Shared Sub RgbToHsl(rByte As Byte, gByte As Byte, bByte As Byte, ByRef h As Double, ByRef s As Double, ByRef l As Double)
            Dim r = rByte / 255.0
            Dim g = gByte / 255.0
            Dim b = bByte / 255.0
            Dim maxV = Math.Max(r, Math.Max(g, b))
            Dim minV = Math.Min(r, Math.Min(g, b))
            l = (maxV + minV) / 2.0

            If Math.Abs(maxV - minV) < 0.00001 Then
                h = 0
                s = 0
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

        Private Shared Function HslToRgb(h As Double, s As Double, l As Double, alpha As Byte) As SKColor
            If s <= 0 Then
                Dim gray = ClampToByte(l * 255.0)
                Return New SKColor(gray, gray, gray, alpha)
            End If

            Dim q = If(l < 0.5, l * (1.0 + s), l + s - l * s)
            Dim p = 2.0 * l - q
            Dim hk = h / 360.0
            Dim r = HueToRgb(p, q, hk + 1.0 / 3.0)
            Dim g = HueToRgb(p, q, hk)
            Dim b = HueToRgb(p, q, hk - 1.0 / 3.0)
            Return New SKColor(ClampToByte(r * 255.0), ClampToByte(g * 255.0), ClampToByte(b * 255.0), alpha)
        End Function

        Private Shared Function HueToRgb(p As Double, q As Double, t As Double) As Double
            If t < 0 Then t += 1
            If t > 1 Then t -= 1
            If t < 1.0 / 6.0 Then Return p + (q - p) * 6.0 * t
            If t < 1.0 / 2.0 Then Return q
            If t < 2.0 / 3.0 Then Return p + (q - p) * (2.0 / 3.0 - t) * 6.0
            Return p
        End Function

        ''' <summary>Das Histogramm, alle drei Farbkanaele uebereinander oder EIN Kanal allein
        ''' (<paramref name="channel"/>: "Red", "Green", "Blue", "Luminance", leer fuer alle drei).
        '''
        ''' Die Hoehe richtet sich nach dem hoechsten Fach der GEZEIGTEN Kanaele. Nach allen dreien
        ''' bemessen, druckte ein Blauhimmel den Rotkanal allein flach an den Boden - genau dann,
        ''' wenn man ihn gezielt ansehen will.</summary>
        Private Shared Function RenderHistogram(source As SKBitmap, width As Integer, height As Integer,
                                                Optional channel As String = "") As SKBitmap
            width = Math.Max(120, width)
            height = Math.Max(70, height)
            Dim counts = BuildChannelHistogramCounts(source)
            Dim red = New SKColor(255, 70, 70, 165)
            Dim green = New SKColor(70, 220, 90, 165)
            Dim blue = New SKColor(70, 130, 255, 165)
            Dim shown As (Bins As Integer(), Color As SKColor)()
            Select Case channel
                Case "Red"
                    shown = {(counts.R, red)}
                Case "Green"
                    shown = {(counts.G, green)}
                Case "Blue"
                    shown = {(counts.B, blue)}
                Case "Luminance"
                    ' Das Hellgrau der Waveform: beide zeigen dieselbe gewichtete Helligkeit.
                    shown = {(counts.L, New SKColor(226, 236, 240, 190))}
                Case Else
                    shown = {(counts.R, red), (counts.G, green), (counts.B, blue)}
            End Select
            Dim maxBin = Math.Max(1, shown.Max(Function(s) s.Bins.Max()))

            Dim result = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Using canvas = New SKCanvas(result)
                canvas.Clear(New SKColor(18, 20, 24, 255))
                Using gridPaint = New SKPaint With {.Color = New SKColor(255, 255, 255, 26), .StrokeWidth = 1}
                    For i As Integer = 1 To 3
                        Dim x = CSng(width * i / 4.0)
                        canvas.DrawLine(x, 0, x, height, gridPaint)
                    Next
                End Using

                For Each s In shown
                    DrawHistogramChannel(canvas, s.Bins, maxBin, width, height, s.Color)
                Next
            End Using
            Return result
        End Function

        ''' <summary>Waveform und RGB-Parade: was das Histogramm nicht kann.
        '''
        ''' Ein Histogramm zaehlt nur, WIE OFT ein Wert vorkommt, und verliert dabei, WO er steht.
        ''' Die Waveform behaelt die waagerechte Lage: jede Bildspalte wird zu einer Spalte des
        ''' Diagramms, senkrecht steht die Helligkeit, die Schwaerzung ist die Haeufigkeit. Damit
        ''' liest man ab, ob der Himmel links ausfrisst, waehrend rechts noch Zeichnung ist - eine
        ''' Frage, die das Histogramm nicht beantworten kann.
        '''
        ''' Die Parade ist dieselbe Darstellung, aber je Farbkanal nebeneinander. Sie ist das
        ''' Werkzeug fuer Farbstiche: liegen die drei Bloecke am unteren Rand nicht auf gleicher
        ''' Hoehe, hat das Bild in den Tiefen einen Stich, und man sieht sofort, in welchem Kanal.
        '''
        ''' <para>Beide teilen sich den Zaehlweg unten. Die Kosten haengen an der Abtastung, nicht
        ''' an der Bildgroesse: gezaehlt wird ein Raster von hoechstens ein paar hunderttausend
        ''' Punkten, genau wie beim Histogramm.</para></summary>
        Private Shared Function RenderWaveform(source As SKBitmap, width As Integer, height As Integer,
                                               parade As Boolean) As SKBitmap
            width = Math.Max(120, width)
            height = Math.Max(70, height)

            ' Bei der Parade teilen sich drei Bloecke die Breite; zwei schmale Luecken trennen sie.
            Const gap As Integer = 4
            Dim blocks = If(parade, 3, 1)
            Dim blockWidth = Math.Max(1, (width - gap * (blocks - 1)) \ blocks)

            Dim result = New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
            Dim background = New SKColor(18, 20, 24, 255)
            ' Die Farben der Parade sind die des Histogramms, damit beide dasselbe meinen.
            Dim colors = If(parade,
                            {New SKColor(255, 70, 70), New SKColor(70, 220, 90), New SKColor(70, 130, 255)},
                            {New SKColor(226, 236, 240)})

            Using canvas = New SKCanvas(result)
                canvas.Clear(background)
            End Using

            Dim pixels = result.GetPixels()
            If pixels = IntPtr.Zero Then Return result
            Dim rowBytes = result.RowBytes
            Dim row(rowBytes - 1) As Byte

            ' Je Block ein eigenes Zaehlfeld: Spalte mal Helligkeitsstufe.
            Dim counts(blocks - 1)() As Integer
            For b = 0 To blocks - 1
                counts(b) = New Integer(blockWidth * height - 1) {}
            Next
            Dim peak = 0

            ' Waagerecht auf die Blockbreite abtasten, senkrecht auf hoechstens 600 Zeilen: das
            ' reicht fuer ein ruhiges Bild und deckelt die Kosten bei grossen Aufnahmen.
            '
            ' Gelesen wird die Quelle ZEILENWEISE aus ihrem Speicher und nicht Punkt fuer Punkt ueber
            ' GetPixel. Gemessen an einem 24-Megapixel-Bild kostete der Punktweg 78 Millisekunden je
            ' Lauf; im Editor faellt der auf dem Anzeigefaden an, und dort ist eine Achtzehntelsekunde
            ' ein sichtbares Stocken. Die Kanalreihenfolge muss dabei selbst beachtet werden - das ist
            ' der Dienst, den GetPixel leistet und der ihn so teuer macht.
            Dim sourcePixels = source.GetPixels()
            Dim sourceIsBgra = source.ColorType = SKColorType.Bgra8888
            Dim sourceIsRgba = source.ColorType = SKColorType.Rgba8888
            Dim fastRead = sourcePixels <> IntPtr.Zero AndAlso (sourceIsBgra OrElse sourceIsRgba)
            ' Die Szene des Editors ist VORMULTIPLIZIERT. Der schnelle Weg liest die Bytes roh, das
            ' Histogramm liest ueber GetPixel und bekommt sie zurueckgerechnet - ohne dieselbe
            ' Rechnung zeigen die drei Analysebilder am selben Bild verschiedene Werte, sobald es
            ' Transparenz gibt (Befund 2026-08-16).
            Dim sourceIsPremul = source.AlphaType = SKAlphaType.Premul
            ' Ohne Deckungskanal steht in seinem Byte irgendetwas, auch 0.
            Dim hasAlpha = source.AlphaType <> SKAlphaType.Opaque
            Dim sourceRowBytes = source.RowBytes
            Dim sourceRow(If(fastRead, sourceRowBytes, 1) - 1) As Byte

            ' Die Spaltenzuordnung ist fuer jede Zeile dieselbe - einmal ausrechnen statt millionenfach.
            Dim columnOffsets(blockWidth - 1) As Integer
            For column = 0 To blockWidth - 1
                Dim sx = CInt(CLng(column) * (source.Width - 1) \ Math.Max(1, blockWidth - 1))
                If sx >= source.Width Then sx = source.Width - 1
                columnOffsets(column) = sx * 4
            Next

            Dim stepY = Math.Max(1, source.Height \ 600)
            For y As Integer = 0 To source.Height - 1 Step stepY
                If fastRead Then Marshal.Copy(IntPtr.Add(sourcePixels, y * sourceRowBytes), sourceRow, 0, sourceRowBytes)
                For column As Integer = 0 To blockWidth - 1
                    Dim c As SKColor
                    If fastRead Then
                        Dim p = columnOffsets(column)
                        Dim r0 As Byte, g0 As Byte, b0 As Byte
                        If sourceIsBgra Then
                            b0 = sourceRow(p) : g0 = sourceRow(p + 1) : r0 = sourceRow(p + 2)
                        Else
                            r0 = sourceRow(p) : g0 = sourceRow(p + 1) : b0 = sourceRow(p + 2)
                        End If
                        Dim a0 = sourceRow(p + 3)
                        ' Ganz durchsichtig gehoert nicht zum Foto (freigestelltes PNG, Ecken nach
                        ' dem Begradigen) und zaehlt wie im Histogramm nicht als Schwarz.
                        If a0 = 0 AndAlso hasAlpha Then Continue For
                        ' Bei Alpha 0 stehen in einem vormultiplizierten Bild ohnehin Nullen, bei 255
                        ' aendert die Rechnung nichts - nur dazwischen muss zurueckgerechnet werden.
                        ' CInt VOR der Multiplikation: eine Byte-Multiplikation wirft bei Ueberlauf.
                        If sourceIsPremul AndAlso a0 > 0 AndAlso a0 < 255 Then
                            r0 = CByte(Math.Min(255, CInt(r0) * 255 \ CInt(a0)))
                            g0 = CByte(Math.Min(255, CInt(g0) * 255 \ CInt(a0)))
                            b0 = CByte(Math.Min(255, CInt(b0) * 255 \ CInt(a0)))
                        End If
                        c = New SKColor(r0, g0, b0)
                    Else
                        c = source.GetPixel(columnOffsets(column) \ 4, y)
                        If c.Alpha = 0 AndAlso hasAlpha Then Continue For
                    End If
                    For b = 0 To blocks - 1
                        Dim value As Integer
                        If parade Then
                            value = If(b = 0, CInt(c.Red), If(b = 1, CInt(c.Green), CInt(c.Blue)))
                        Else
                            value = CInt(Math.Max(0, Math.Min(255, c.Red * 0.299 + c.Green * 0.587 + c.Blue * 0.114)))
                        End If
                        ' Oben ist hell: Wert 255 gehoert in die oberste Zeile.
                        Dim targetRow = (255 - value) * (height - 1) \ 255
                        Dim index = targetRow * blockWidth + column
                        counts(b)(index) += 1
                        If counts(b)(index) > peak Then peak = counts(b)(index)
                    Next
                Next
            Next
            If peak <= 0 Then Return result

            ' Zeilenweise ausgeben. Die Wurzelkennlinie hebt duenn besetzte Stellen an: ohne sie
            ' bliebe alles ausser den Flaechen unsichtbar, und gerade die duennen Spuren sind das
            ' Interessante an einer Waveform.
            For y As Integer = 0 To height - 1
                Marshal.Copy(IntPtr.Add(pixels, y * rowBytes), row, 0, rowBytes)
                For b = 0 To blocks - 1
                    Dim offsetX = b * (blockWidth + gap)
                    For column As Integer = 0 To blockWidth - 1
                        Dim count = counts(b)(y * blockWidth + column)
                        If count <= 0 Then Continue For
                        Dim strength = Math.Pow(count / CDbl(peak), 0.35)
                        Dim x = offsetX + column
                        If x >= width Then Exit For
                        Dim p = x * 4
                        Dim tint = colors(b)
                        ' Bgra8888: Blau, Gruen, Rot, Alpha.
                        row(p) = MixChannel(row(p), tint.Blue, strength)
                        row(p + 1) = MixChannel(row(p + 1), tint.Green, strength)
                        row(p + 2) = MixChannel(row(p + 2), tint.Red, strength)
                        row(p + 3) = 255
                    Next
                Next
                Marshal.Copy(row, 0, IntPtr.Add(pixels, y * rowBytes), rowBytes)
            Next

            ' Waagerechte Marken bei 0, 25, 50, 75 und 100 Prozent - ohne sie fehlt der Waveform
            ' der Massstab, und genau der ist ihr Zweck.
            Using canvas = New SKCanvas(result)
                Using gridPaint = New SKPaint With {.Color = New SKColor(255, 255, 255, 30), .StrokeWidth = 1}
                    For i As Integer = 0 To 4
                        Dim y = CSng((height - 1) * i / 4.0)
                        canvas.DrawLine(0, y, width, y, gridPaint)
                    Next
                End Using
            End Using
            Return result
        End Function

        ''' <summary>Eine Farbe in Richtung einer anderen ziehen, mit 0 bis 1 als Staerke.</summary>
        Private Shared Function MixChannel(background As Byte, tint As Byte, strength As Double) As Byte
            Dim mixed = background + (CInt(tint) - CInt(background)) * strength
            Return CByte(Math.Max(0, Math.Min(255, mixed)))
        End Function

        Private Shared Sub DrawHistogramChannel(canvas As SKCanvas, bins As Integer(), maxBin As Integer, width As Integer, height As Integer, color As SKColor)
            Using paint = New SKPaint With {.Color = color, .StrokeWidth = Math.Max(1.0F, width / 256.0F), .IsAntialias = True, .BlendMode = SKBlendMode.Plus}
                For i As Integer = 0 To 255
                    If bins(i) <= 0 Then Continue For
                    Dim x = CSng(i / 255.0 * (width - 1))
                    Dim bar = CSng(Math.Pow(bins(i) / CDbl(maxBin), 0.45) * (height - 6))
                    canvas.DrawLine(x, height - 2, x, height - 2 - bar, paint)
                Next
            End Using
        End Sub


        ''' Wird für JEDEN Live-Vorschau-Frame aufgerufen (Regler, Filter, Annotationen, Histogramm),
        ''' daher lohnt sich hier der schnelle Direktkopie-Pfad (ImageOrientationService.ToAvaloniaBitmapFast)
        ''' besonders: kein PNG-Encode/Decode-Umweg mehr, nur eine reine Zeilen-Speicherkopie. Die
        ''' interne Verarbeitungs-Pipeline erzeugt Bitmaps praktisch immer als Bgra8888/Premul (siehe
        ''' DecodeOriented sowie die durchgängige source.ColorType/AlphaType-Weitergabe in den
        ''' Anpassungsfunktionen), der PNG-Umweg bleibt nur als Sicherheitsnetz für den seltenen Fall
        ''' eines abweichenden Farbformats erhalten.
        Friend Shared Function ToAvaloniaBitmap(skBitmap As SKBitmap) As Bitmap
            If skBitmap.ColorType = SKColorType.Bgra8888 AndAlso skBitmap.AlphaType = SKAlphaType.Premul Then
                Return ImageOrientationService.ToAvaloniaBitmapFast(skBitmap)
            End If
            ' Rgba8888/Premul (z.B. jede Ausgabe von ApplyAnnotations und damit die SZENE) ebenfalls per
            ' reiner Zeilen-Speicherkopie - der fruehere PNG-Encode/Decode-Umweg kostete pro Vorschau-
            ' Update einen kompletten 9,8-MP-Roundtrip (CPU hoch, Regler nur "haeppchenweise").
            If skBitmap.ColorType = SKColorType.Rgba8888 AndAlso skBitmap.AlphaType = SKAlphaType.Premul Then
                Return ToAvaloniaBitmapFastRgba(skBitmap)
            End If

            ' Jedes andere Format erst auf 8 Bit bringen und dann denselben schnellen Weg nehmen.
            '
            ' NICHT ueber einen PNG-Umweg, wie es hier frueher stand: SKImage.FromBitmap liefert
            ' fuer manche Farbtypen (etwa Rgba16161616) schlicht Nothing, und der Encode lief danach
            ' in eine NullReferenceException. Das riss beim Oeffnen jeder RAW-Datei die Anwendung um,
            ' solange das Arbeitsbild 16 Bit trug. Der 16-Bit-Weg ist inzwischen wieder
            ' ausgebaut, die Konvertierung hier bleibt aber der robustere Weg fuer alles Unerwartete.
            '
            ' Bewusst OHNE Try/Catch um den Aufruf: ein erster Anlauf fing hier breit ab und gab im
            ' Fehlerfall Nothing zurueck - damit haette ein echter Plattformfehler stumm ein leeres
            ' Bild ergeben statt einer Meldung. Faellt hier etwas aus, soll es auffallen.
            Dim acht = New SKBitmap(New SKImageInfo(skBitmap.Width, skBitmap.Height,
                                                    SKColorType.Bgra8888, SKAlphaType.Premul))
            Try
                Using cv As New SKCanvas(acht)
                    cv.Clear(SKColors.Transparent)
                    DrawBitmapShared(cv, skBitmap, 0, 0)
                End Using
                Return ImageOrientationService.ToAvaloniaBitmapFast(acht)
            Finally
                acht.Dispose()
            End Try
        End Function

        ''' <summary>Wie ImageOrientationService.ToAvaloniaBitmapFast, nur fuer Rgba8888/Premul
        ''' (Avalonia PixelFormat.Rgba8888) - reine Zeilenkopie ohne Kompressions-Umweg.</summary>
        Private Shared Function ToAvaloniaBitmapFastRgba(skBitmap As SKBitmap) As Bitmap
            Dim width = skBitmap.Width
            Dim height = skBitmap.Height
            Dim wb = New WriteableBitmap(New Avalonia.PixelSize(width, height), New Avalonia.Vector(96, 96),
                                         Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Premul)
            Using fb = wb.Lock()
                ' Wie der Bgra-Weg (ImageOrientationService.ToAvaloniaBitmapFast): Skia kopiert in
                ' dasselbe Format direkt in den Puffer, ohne jede Zeile zweimal ueber ein
                ' verwaltetes Feld zu tragen.
                Using source = skBitmap.PeekPixels()
                    Dim target = New SKImageInfo(width, height, SKColorType.Rgba8888, skBitmap.AlphaType, skBitmap.ColorSpace)
                    If source IsNot Nothing AndAlso source.ReadPixels(target, fb.Address, fb.RowBytes) Then Return wb
                End Using
                Dim srcStride = skBitmap.RowBytes
                Dim dstStride = fb.RowBytes
                Dim rowBytes = Math.Min(srcStride, dstStride)
                Dim srcBase = skBitmap.GetPixels()
                Dim buffer(rowBytes - 1) As Byte
                For y = 0 To height - 1
                    Runtime.InteropServices.Marshal.Copy(IntPtr.Add(srcBase, y * srcStride), buffer, 0, rowBytes)
                    Runtime.InteropServices.Marshal.Copy(buffer, 0, IntPtr.Add(fb.Address, y * dstStride), rowBytes)
                Next
            End Using
            Return wb
        End Function
    End Class

End Namespace
