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

' Speichern und Ausgabe: SaveImage mit der ganzen Kette, der PSD-Export mit Ebenen und das
' Uebertragen der Metadaten in die Zieldatei (JPEG-Segmente, PNG-Chunks, WebP-Chunks) samt der
' Byte-Helfer dafuer. Kein geteilter Zustand, reine Byte-Arbeit.
' Herausgeloest am 2026-08-06 aus ImageProcessor.vb, Zeile fuer Zeile unveraendert.
Namespace Services

    Partial Public Class ImageProcessor

        ''' <summary>True, wenn SaveImage das Ziel-FORMAT dieser Endung tatsächlich erzeugen kann
        ''' (JPEG/PNG/WEBP/PDF). Alles andere lehnt SaveImage ab, statt still JPEG-Bytes unter
        ''' fremder Endung zu schreiben - Aufrufer nutzen die Funktion, um
        ''' in-place-Speichern/Umschreiben vorab auszuschließen und auf "Speichern unter" zu lenken.</summary>
        Public Shared Function CanEncodeToTargetExtension(path As String) As Boolean
            Select Case IO.Path.GetExtension(If(path, "")).ToLowerInvariant()
                Case ".jpg", ".jpeg", ".png", ".webp", ".pdf"
                    Return True
                Case ".fpx"
                    ' Kein Bildformat, sondern ein Projektbündel - geschrieben wird es unten über
                    ' FpxService, nicht über Skia. Ist das Format abgeschaltet, bleibt es verboten.
                    Return FpxService.Enabled
                Case Else
                    Return False
            End Select
        End Function

        ''' <summary>True, wenn SaveImage eine NEUE Datei in diesem Format schreiben kann. Das ist
        ''' mehr als <see cref="CanEncodeToTargetExtension"/>: TIFF gibt es nur als neue Datei
        ''' (Speichern unter, Stapelwege mit Zielordner), nie ueber ein TIFF-Original. Das Original
        ''' kann 16 Bit, mehrere Seiten oder Ebenen tragen, und ein Speichern darueber machte daraus
        ''' still ein einseitiges 8-Bit-Bild. CanEncodeToTargetExtension bleibt deshalb bei TIFF
        ''' False: danach richten sich Editor und Stapel, wenn sie ueber das Original schreiben.</summary>
        ''' <remarks>JPEG XL gilt wie TIFF: nur als neue Datei und nur, wenn libjxl mit Encoder geladen ist.
        ''' Ein JPEG-XL-Original kann 16 Bit, HDR oder eine Animation tragen; ueber das Original
        ''' geschrieben, waere daraus still ein 8-Bit-Einzelbild geworden.</remarks>
        Public Shared Function CanEncodeAsNewFile(path As String) As Boolean
            Return CanEncodeToTargetExtension(path) OrElse TiffPreviewService.IsSupportedTiff(path) OrElse
                   (JxlDecodeService.IsSupportedJxl(path) AndAlso JxlEncodeService.IsAvailable)
        End Function

        ''' <summary>Schreibt das Dokument als Photoshop-Datei MIT Ebenen - der Weg aus dem eigenen
        ''' Format hinaus zu Photoshop, Affinity oder GIMP.
        '''
        ''' Bewusst ein eigener Einstieg und NICHT Teil von SaveImage: dort ist ein Ziel mit
        ''' .psd-Endung streng verboten, und das aus gutem Grund - die Sperre hat schon einmal
        ''' verhindert, dass eine Originaldatei durch ihre eigene Vorschau ersetzt wird. Ein Export
        ''' ist etwas anderes als ein Speichern: er wird ausdrücklich verlangt, schreibt nie über die
        ''' Quelle und geht durch einen eigenen Schreiber.
        '''
        ''' <paramref name="composite"/> ist das fertige Bild, wie der Nutzer es sieht; es wird als
        ''' Gesamtbild eingebettet, damit fremde Programme sofort das Richtige zeigen.
        ''' <paramref name="background"/> ist dasselbe Bild OHNE die Objekte - es wird die unterste
        ''' Ebene. Jedes Objekt darüber bekommt seine eigene Ebene.
        '''
        ''' Was dabei fest wird: Korrekturebenen und Formen kommen als Bildpunkte heraus. In der
        ''' .fpx bleiben sie veränderbar, im PSD nicht - Photoshop legt sie je Art in einem eigenen,
        ''' kaum dokumentierten Datensatz ab. Text geht als Textebene hinaus, soweit er sich so
        ''' beschreiben lässt (siehe <see cref="BuildPsdTextBlock"/>), sonst ebenfalls als Bild.
        '''
        ''' Aus <paramref name="sourcePath"/> kommen die Aufloesung (immer, sie ist eine Eigenschaft
        ''' des Bilds) und die Angaben, die auch ein JPEG derselben Quelle bekaeme, als XMP und IPTC
        ''' (ImageProcessorPsdMetadata.vb). <paramref name="preserveMetadata"/>,
        ''' <paramref name="metadataParts"/>, <paramref name="copyrightText"/> und
        ''' <paramref name="placeSource"/> bedeuten dasselbe wie bei SaveImage.</summary>
        ''' <param name="deepComposite">Das Gesamtbild mit 16 Bit je Kanal. Mit ihm entsteht eine
        ''' Datei mit 16 Bit (PsdWriterService.Save); <paramref name="deepBackground"/> ist dann
        ''' die unterste Ebene in 16 Bit. Die Objektebenen entstehen wie sonst und werden beim
        ''' Schreiben gespreizt. Der Einstieg dafuer ist <see cref="ExportLayeredPsdDeep"/>.</param>
        Public Shared Function ExportLayeredPsd(targetPath As String, composite As SKBitmap,
                                                background As SKBitmap, adj As ImageAdjustments,
                                                Optional sourcePath As String = Nothing,
                                                Optional preserveMetadata As Boolean = False,
                                                Optional deepComposite As SKBitmap = Nothing,
                                                Optional deepBackground As SKBitmap = Nothing,
                                                Optional metadataParts As SavedMetadataParts? = Nothing,
                                                Optional copyrightText As String = "",
                                                Optional outcome As SaveOutcome = Nothing,
                                                Optional placeSource As String = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(targetPath) OrElse composite Is Nothing Then Return False

            Dim layers As New List(Of PsdWriterService.PsdLayerInput)()
            Dim width = composite.Width
            Dim height = composite.Height

            Try
                If background IsNot Nothing Then
                    ' Die Sperren, mit denen die unterste Ebene einst aus einer PSD kam - das Basisbild
                    ' selbst kennt keine, ohne sie verloere der Rundweg sie (siehe BaseLayerLockPosition).
                    layers.Add(New PsdWriterService.PsdLayerInput With {
                        .Name = LocalizationService.T("Hintergrund"),
                        .Pixels = background,
                        .DeepPixels = If(deepComposite Is Nothing, Nothing, deepBackground),
                        .Left = 0,
                        .Top = 0,
                        .LockPosition = adj IsNot Nothing AndAlso adj.BaseLayerLockPosition,
                        .LockTransparency = adj IsNot Nothing AndAlso adj.BaseLayerLockTransparency
                    })
                End If

                ' Die Gruppen, die gerade offen sind - von außen nach innen. Eine Gruppe ist im PSD
                ' kein Behälter, sondern eine Klammer aus zwei Datensätzen; welche davon fällig
                ' sind, ergibt sich aus dem Vergleich mit der Gruppenkette der nächsten Ebene.
                Dim openChain As New List(Of AnnotationGroup)()
                ' Jede Textebene der Datei bekommt ihre eigene Nummer (siehe PsdTextLayerWriter).
                Dim textIndex = 0

                If adj?.Annotations IsNot Nothing Then
                    For Each annotation In adj.Annotations
                        If annotation Is Nothing Then Continue For

                        ' Die Bildpunkte OHNE Deckkraft, Mischmethode, Beschneidung und Maske
                        ' rendern: die vier trägt das PSD selbst. Würde der Renderer sie einbacken
                        ' und das Format sie noch einmal anwenden, käme alles doppelt heraus - eine
                        ' halb durchsichtige Ebene wäre plötzlich zu einem Viertel sichtbar.
                        ' Sichtbarkeit ebenso: eine ausgeblendete Ebene wird trotzdem gezeichnet und
                        ' reist als ausgeblendete Ebene mit, statt unterwegs verloren zu gehen.
                        Dim forRender = annotation.Clone()
                        forRender.Opacity = 100
                        forRender.BlendMode = "Normal"
                        forRender.ClipToLayerBelow = False
                        forRender.MaskId = ""
                        forRender.IsVisible = True

                        Dim layerBitmap = New SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)
                        Dim drawn = 0
                        Using canvas = New SKCanvas(layerBitmap)
                            NoteRasterTarget(canvas, layerBitmap)
                            canvas.Clear(SKColors.Transparent)
                            drawn = DrawAnnotationsOnCanvas(canvas, adj, width, height, 0, 0, width, height,
                                                            New List(Of ImageAnnotation) From {forRender})
                        End Using

                        If drawn = 0 Then
                            layerBitmap.Dispose()
                            Continue For
                        End If

                        ' Eng um den Inhalt zuschneiden. Gezeichnet wird auf einer Leinwand in voller
                        ' Bildgroesse, weil das Zeichnen die Lage im Bild braucht - in die Datei
                        ' gehoert aber nur das belegte Rechteck. Ohne das ist jede Ebene beim
                        ' Zurueckladen bildgross, und Auswahlrahmen, Anfasser und Miniaturbild
                        ' ziehen sich ueber das ganze Bild.
                        ' Drei Fälle ohne Zuschnitt, und sie verlangen Verschiedenes: reicht der
                        ' Inhalt an alle Ränder, ist die Leinwand richtig; ist nichts zu sehen,
                        ' wird es eine LEERE Ebene (sie bleibt im Stapel, ein Text darin als
                        ' Textebene bearbeitbar); lässt sie sich nicht lesen, bleibt die Leinwand -
                        ' lieber zu gross als ohne Inhalt, und das Protokoll nennt den Grund.
                        Dim layerLeft = 0
                        Dim layerTop = 0
                        Dim cropOutcome As PsdWriterService.CropOutcome
                        Dim cropped = PsdWriterService.CropToContent(layerBitmap, layerLeft, layerTop, cropOutcome)
                        Dim emptyContent = False
                        Select Case cropOutcome
                            Case PsdWriterService.CropOutcome.Cropped
                                layerBitmap.Dispose()
                                layerBitmap = cropped
                            Case PsdWriterService.CropOutcome.Empty
                                layerBitmap.Dispose()
                                layerBitmap = Nothing
                                emptyContent = True
                            Case PsdWriterService.CropOutcome.Failed
                                DiagnosticLogService.LogAlways("PsdExport.CropToContent",
                                                               "Ebene nicht zuschneidbar, geht bildgross hinaus: " & If(annotation.Kind, ""))
                        End Select

                        ' Fällt die Beschriftung aus, tritt die Art an ihre Stelle - ein technisches
                        ' Wort, aber nie leer und ohne neuen Ressourcentext.
                        Dim layerName = If(String.IsNullOrWhiteSpace(annotation.LayerLabel),
                                           If(annotation.Kind, "Layer"), annotation.LayerLabel)

                        ' Die Maske als eigener Kanal statt eingebacken. Sie kommt fertig gerechnet
                        ' aus dem Renderweg - mit allen Bestandteilen, ihrer Dichte und ihrer
                        ' Umkehrung -, denn ein Verlauf oder eine mehrteilige Maske hat im PSD kein
                        ' Gegenstück und muss dort ein Raster werden. Anfassbar bleibt sie trotzdem:
                        ' in Photoshop lässt sie sich weiter übermalen.
                        ' Eine leere Ebene hat kein Rechteck, ihre Maske aber ein eigenes: sie geht
                        ' bildgross mit, wie die Maske einer Gruppe. Sonst fehlte sie, sobald der
                        ' Inhalt in Photoshop sichtbar gemacht wird.
                        Dim maskBitmap = If(emptyContent,
                                            BuildMaskRaster(adj, annotation.MaskId, width, height, 0, 0, width, height),
                                            BuildMaskRaster(adj, annotation.MaskId, width, height,
                                                            layerLeft, layerTop,
                                                            layerBitmap.Width, layerBitmap.Height))

                        ' Erst die Klammern nachziehen, dann die Ebene. In dieser Reihenfolge, weil
                        ' das untere Ende einer Gruppe VOR ihrem ersten Mitglied stehen muss.
                        SyncGroupMarkers(layers, openChain, adj, adj.GroupChainOf(annotation.GroupId),
                                         width, height)

                        ' Bei der Sichtbarkeit steht hier NUR das eigene Auge. Die der Gruppe steht
                        ' an der Gruppe, und beides zugleich hieße, sie zweimal anzuwenden - beim
                        ' Zurückladen wäre die Ebene dann dauerhaft ausgeblendet. Der Kommentar
                        ' steht vor der Liste und nicht darin: VB bricht die Zeilenfortsetzung nach
                        ' einem Komma ab, sobald ein Kommentar dazwischenkommt.
                        ' Ein Text, der sich als Textebene beschreiben lässt, bekommt dazu den Block
                        ' "TySh"; die Bildpunkte darüber gehen unverändert mit.
                        Dim textBlock = BuildPsdTextBlock(forRender, adj, width, height, textIndex)
                        If textBlock IsNot Nothing Then textIndex += 1
                        layers.Add(New PsdWriterService.PsdLayerInput With {
                            .Name = layerName,
                            .Pixels = layerBitmap,
                            .Left = layerLeft,
                            .Top = layerTop,
                            .OpacityPercent = annotation.Opacity,
                            .BlendMode = annotation.BlendMode,
                            .ClipToLayerBelow = annotation.ClipToLayerBelow,
                            .IsVisible = annotation.IsVisible,
                            .MaskPixels = maskBitmap,
                            .MaskLeft = layerLeft,
                            .MaskTop = layerTop,
                            .TextBlock = textBlock,
                            .IsEmptyContent = emptyContent,
                            .LockPosition = annotation.IsLocked,
                            .LockTransparency = annotation.LockTransparentPixels
                        })
                    Next

                    ' Was am Ende noch offen ist, wird geschlossen - sonst stünde in der Datei eine
                    ' Gruppe ohne Kopfzeile, und Photoshop meldet das als beschädigt.
                    SyncGroupMarkers(layers, openChain, adj, New List(Of AnnotationGroup)(), width, height)
                End If

                ' Das Rezept fuer den Rueckweg mit hineinlegen, damit die eigene Datei spaeter wieder
                ' mit Text als Text und Formen als Formen aufgeht. Fremde Programme ueberspringen den
                ' Block; wird er zu gross, bleibt er weg und die Datei ist eine gewoehnliche PSD.
                '
                ' NICHT die volle Bearbeitung: die unterste Ebene ist bereits fertig durchgerechnet -
                ' Regler, Korrekturebenen, Retusche und eingebackene Vorgaenge stecken in ihren
                ' Bildpunkten. Truege das Rezept sie noch einmal, wirkte beim Wiederoeffnen alles
                ' doppelt (Belichtung +1 wuerde +2, der Beschnitt schnitte zweimal), denn das
                ' Grundbild des Rezeptwegs IST diese unterste Ebene.
                Dim roundtrip = BuildPsdRoundtripRecipe(adj)
                Dim metadata = BuildPsdMetadata(sourcePath, preserveMetadata, metadataParts, copyrightText, placeSource)
                Dim sourceXmp = metadata.Xmp
                If sourceXmp IsNot Nothing Then
                    ' Gesichtsrahmen auf das exportierte Bild umrechnen, wie beim Speichern.
                    Dim uprightWidth = If(adj IsNot Nothing AndAlso adj.SourceWidthPixels > 0, adj.SourceWidthPixels, width)
                    Dim uprightHeight = If(adj IsNot Nothing AndAlso adj.SourceHeightPixels > 0, adj.SourceHeightPixels, height)
                    sourceXmp = If(WithCarriedRegions(sourceXmp, BuildRegionCarrier(adj, ImageOrientationService.ReadOrigin(sourcePath),
                                                                                    uprightWidth, uprightHeight, width, height)), sourceXmp)
                End If
                Return PsdWriterService.Save(targetPath, composite, layers,
                                             If(roundtrip Is Nothing, Nothing, PsdRecipeService.Build(roundtrip)),
                                             ReadSourceResolutionDpi(sourcePath),
                                             sourceXmp,
                                             deepComposite,
                                             iptc:=metadata.Iptc, outcome:=outcome)
            Finally
                ' Nur die selbst erzeugten Objektebenen freigeben - Hintergrund und Gesamtbild
                ' gehören dem Aufrufer und werden hier nur gelesen. Die Maskenraster entstehen
                ' immer hier und gehen immer mit.
                For Each layer In layers
                    If layer.Pixels IsNot Nothing AndAlso Not Object.ReferenceEquals(layer.Pixels, background) Then
                        layer.Pixels.Dispose()
                    End If
                    layer.MaskPixels?.Dispose()
                Next
            End Try
        End Function

        ''' <summary>Die Aufloesung der Quelle in Punkten je Zoll, oder 0, wenn sie keine nennt.
        '''
        ''' Gelesen aus Ressource 1005 einer PSD, sonst aus EXIF (Einheit Zoll oder Zentimeter),
        ''' JFIF (dieselben Einheiten) oder dem PNG-Block pHYs (Punkte je Meter). EXIF geht vor, weil
        ''' Kameras und Bearbeiter dort den gemeinten Wert eintragen und JFIF oft nur 1:1 ohne
        ''' Einheit steht. Eine Angabe ohne Einheit ist ein Seitenverhaeltnis und keine Aufloesung.</summary>
        Friend Shared Function ReadSourceResolutionDpi(sourcePath As String) As Double
            If String.IsNullOrWhiteSpace(sourcePath) OrElse Not File.Exists(sourcePath) Then Return 0
            Try
                If PsdPreviewService.IsSupportedPsd(sourcePath) Then
                    Dim info = PsdPreviewService.ReadResourceFromFile(sourcePath, 1005)
                    If info Is Nothing OrElse info.Length < 16 Then Return 0
                    Dim fixedValue = (CLng(info(0)) << 24) Or (CLng(info(1)) << 16) Or (CLng(info(2)) << 8) Or CLng(info(3))
                    Dim unit = (CInt(info(4)) << 8) Or info(5)
                    Dim value = fixedValue / 65536.0
                    ' Einheit 2 heisst Punkte je Zentimeter.
                    Return PlausibleDpi(If(unit = 2, value * 2.54, value))
                End If

                Dim directories = ExifService.ReadMetadataDirectories(sourcePath)
                For Each exif In directories.OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)()
                    Dim resolution As MetadataExtractor.Rational
                    If Not MetadataExtractor.DirectoryExtensions.TryGetRational(exif, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagXResolution, resolution) Then Continue For
                    Dim unit As Integer
                    If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(exif, MetadataExtractor.Formats.Exif.ExifDirectoryBase.TagResolutionUnit, unit) Then unit = 2
                    If unit = 1 Then Continue For
                    Dim dpi = PlausibleDpi(If(unit = 3, resolution.ToDouble() * 2.54, resolution.ToDouble()))
                    If dpi > 0 Then Return dpi
                Next
                For Each jfif In directories.OfType(Of MetadataExtractor.Formats.Jfif.JfifDirectory)()
                    Dim unit, resX As Integer
                    If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(jfif, MetadataExtractor.Formats.Jfif.JfifDirectory.TagUnits, unit) OrElse unit = 0 Then Continue For
                    If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(jfif, MetadataExtractor.Formats.Jfif.JfifDirectory.TagResX, resX) Then Continue For
                    Dim dpi = PlausibleDpi(If(unit = 2, resX * 2.54, resX))
                    If dpi > 0 Then Return dpi
                Next
                For Each png In directories.OfType(Of MetadataExtractor.Formats.Png.PngDirectory)()
                    Dim unit, perUnit As Integer
                    If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(png, MetadataExtractor.Formats.Png.PngDirectory.TagUnitSpecifier, unit) OrElse unit <> 1 Then Continue For
                    If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(png, MetadataExtractor.Formats.Png.PngDirectory.TagPixelsPerUnitX, perUnit) Then Continue For
                    Dim dpi = PlausibleDpi(perUnit * 0.0254)
                    If dpi > 0 Then Return dpi
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("PsdExport.Resolution", ex)
            End Try
            Return 0
        End Function

        ''' <summary>Gerundet auf zwei Stellen (aus Zentimetern und Metern kommen krumme Werte wie
        ''' 299,9994); alles ausserhalb 1 bis 30000 gilt als unbrauchbar.</summary>
        Private Shared Function PlausibleDpi(value As Double) As Double
            If Double.IsNaN(value) OrElse value < 1 OrElse value > 30000 Then Return 0
            Return Math.Round(value, 2)
        End Function

        ''' <summary>Zieht die Gruppenklammern nach, bis die offene Kette der gewünschten entspricht.
        '''
        ''' Verglichen wird das gemeinsame Stück von außen her: was darüber hinaus offen ist, wird
        ''' geschlossen (von innen nach außen), was fehlt, wird geöffnet (von außen nach innen).
        ''' Damit entstehen genau so viele Klammern wie nötig - eine Reihe von Ebenen derselben
        ''' Gruppe öffnet sie einmal und schließt sie einmal.
        '''
        ''' Die Reihenfolge im Format ist dabei umgekehrt zur Anschauung: die Datei zählt von unten
        ''' nach oben, also kommt das ENDE einer Gruppe vor ihren Inhalt und ihre Zeile mit Namen und
        ''' Deckkraft danach.</summary>
        Private Shared Sub SyncGroupMarkers(layers As List(Of PsdWriterService.PsdLayerInput),
                                            openChain As List(Of AnnotationGroup),
                                            adj As ImageAdjustments,
                                            wanted As List(Of AnnotationGroup),
                                            sourceWidth As Integer, sourceHeight As Integer)
            Dim target = If(wanted, New List(Of AnnotationGroup)())

            Dim common = 0
            While common < openChain.Count AndAlso common < target.Count AndAlso
                  String.Equals(openChain(common).Id, target(common).Id, StringComparison.Ordinal)
                common += 1
            End While

            For k = openChain.Count - 1 To common Step -1
                Dim group = openChain(k)
                openChain.RemoveAt(k)
                ' Die Gruppenmaske gilt für alles, was in der Gruppe liegt. Sie bekommt das ganze
                ' Dokument als Rechteck, weil die Gruppenzeile selbst keine Fläche hat, an der sich
                ' ein engeres Rechteck festmachen ließe.
                Dim groupMask = BuildMaskRaster(adj, group.MaskId, sourceWidth, sourceHeight,
                                                0, 0, sourceWidth, sourceHeight)
                layers.Add(New PsdWriterService.PsdLayerInput With {
                    .Name = GeneratedLayerNames.Display(group.Name),
                    .SectionType = If(group.IsCollapsed, 2, 1),
                    .OpacityPercent = CSng(group.Opacity),
                    .BlendMode = group.BlendMode,
                    .IsVisible = group.IsVisible,
                    .LockPosition = group.IsLocked,
                    .MaskPixels = groupMask,
                    .MaskLeft = 0,
                    .MaskTop = 0
                })
            Next

            For k = common To target.Count - 1
                openChain.Add(target(k))
                ' Der Name des unteren Endes ist Konvention und steht in jeder Photoshop-Datei so
                ' drin; er wird nie angezeigt, aber ältere Leser suchen genau danach.
                layers.Add(New PsdWriterService.PsdLayerInput With {
                    .Name = "</Layer group>",
                    .SectionType = 3
                })
            Next
        End Sub

        ''' <summary>Eine Maske als Alpha8-Raster im angegebenen Rechteck, oder Nothing, wenn es
        ''' keine gibt.
        '''
        ''' Bei einer Objektebene wird auf GENAU ihr Rechteck zugeschnitten. Außerhalb davon hat die
        ''' Ebene keine Bildpunkte, dort ist die Maske also gegenstandslos - und eine bildgroße Maske
        ''' je Ebene bliese die Datei um ein Vielfaches auf.
        '''
        ''' Die SCHNITTMASKE bleibt draußen, obwohl sie im Renderweg dieselbe Deckung erzeugt: sie
        ''' steht im PSD als eigenes Merkmal am Ebenendatensatz und wird dort geschrieben. Beides
        ''' zugleich hieße, sie zweimal anzuwenden.</summary>
        Private Shared Function BuildMaskRaster(adj As ImageAdjustments, maskId As String,
                                                sourceWidth As Integer, sourceHeight As Integer,
                                                layerLeft As Integer, layerTop As Integer,
                                                layerWidth As Integer, layerHeight As Integer) As SKBitmap
            If adj Is Nothing OrElse String.IsNullOrEmpty(maskId) OrElse adj.Masks Is Nothing Then Return Nothing
            If layerWidth < 1 OrElse layerHeight < 1 Then Return Nothing

            Try
                Dim maskData = adj.Masks.FirstOrDefault(Function(m) m IsNot Nothing AndAlso
                                                            String.Equals(m.Id, maskId, StringComparison.Ordinal))
                Dim coverage = GetAnnotationMaskCoverage(maskData, adj, sourceWidth, sourceHeight)
                If coverage Is Nothing Then Return Nothing

                Dim plane(layerWidth * layerHeight - 1) As Byte
                For y = 0 To layerHeight - 1
                    Dim sy = layerTop + y
                    If sy < 0 OrElse sy >= sourceHeight Then Continue For
                    For x = 0 To layerWidth - 1
                        Dim sx = layerLeft + x
                        If sx < 0 OrElse sx >= sourceWidth Then Continue For
                        plane(y * layerWidth + x) = coverage(sy * sourceWidth + sx)
                    Next
                Next

                Dim bmp = New SKBitmap(New SKImageInfo(layerWidth, layerHeight, SKColorType.Alpha8, SKAlphaType.Premul))
                Try
                    ' ZEILENWEISE über RowBytes: Skia darf die Zeilenlänge aufrunden, und ein
                    ' Kopieren am Stück verschöbe dann jede Zeile gegen die vorige.
                    Dim target = bmp.GetPixels()
                    Dim stride = bmp.RowBytes
                    For y = 0 To layerHeight - 1
                        Runtime.InteropServices.Marshal.Copy(plane, y * layerWidth,
                                                             IntPtr.Add(target, y * stride), layerWidth)
                    Next
                    Return bmp
                Catch
                    bmp.Dispose()
                    Return Nothing
                End Try
            Catch
                ' Eine Maske, die sich nicht schreiben lässt, kostet die Maske und nicht die Datei.
                Return Nothing
            End Try
        End Function

        ''' <summary>Das Rezept, das in eine exportierte PSD gehoert: NUR die Objekte samt ihren
        ''' Gruppen und Masken, alles andere neutral.
        '''
        ''' Aufgebaut als AUFZAEHLUNG dessen, was mitkommt, nicht als Streichliste: ein neuer
        ''' globaler Regler bleibt damit von selbst draussen, statt beim Vergessen doppelt zu
        ''' wirken. Was die unterste Ebene schon traegt (Regler, Korrekturebenen, Retusche,
        ''' Striche, eingebackene Vorgaenge), kommt beim Wiederoeffnen aus ihren Bildpunkten -
        ''' es ist dann Bestandteil des Fotos, so wie es auch jedes fremde Programm sieht.
        '''
        ''' Nothing heisst: KEIN Rezeptblock, die Datei oeffnet als gewoehnliche Ebenen-PSD. Zwei
        ''' Faelle erzwingen das, weil das Rezept sonst sichtbar Falsches ergaebe:
        ''' - Aktive GEOMETRIE (Beschnitt, Drehung, Begradigen, Perspektive, Verzerren, Zielmass,
        '''   Leinwand, Hochskalier-Modell): Objekte und Masken stehen im Quellraum des
        '''   UNBESCHNITTENEN Bilds, das Grundbild des Rezeptwegs ist aber die fertig gerechnete
        '''   Ausgabe. Die Objekte saessen neben ihrer Stelle, die Masken ebenso - die Umrechnung
        '''   der Masken durch die Geometriekette gibt es bislang nur zur Renderzeit.
        ''' - TRANSPARENZ im Arbeitsbild (Radierer): die unterste Ebene ist dann nicht deckend,
        '''   der Import nimmt sie nicht als Grundbild und der Rezeptweg begaenne mit einer
        '''   leeren Flaeche.</summary>
        Friend Shared Function BuildPsdRoundtripRecipe(adj As ImageAdjustments) As ImageAdjustments
            If adj Is Nothing Then Return Nothing
            If adj.WorkingImageHasTransparency Then Return Nothing

            ' Dieselben Felder, durch die auch eine Maske auf dem Weg in die Ausgabe laeuft
            ' (BuildMaskGeometry) - dazu das Hochskalier-Modell, das die Ausgabegroesse aendert.
            Dim geometryActive =
                (adj.GeometryOperations IsNot Nothing AndAlso adj.GeometryOperations.Count <> 0) OrElse
                adj.CropLeftPercent <> 0 OrElse adj.CropTopPercent <> 0 OrElse
                adj.CropRightPercent <> 0 OrElse adj.CropBottomPercent <> 0 OrElse
                adj.RotationDegrees <> 0 OrElse adj.StraightenDegrees <> 0 OrElse
                adj.FlipHorizontal OrElse adj.FlipVertical OrElse
                adj.PerspectiveHorizontal <> 0 OrElse adj.PerspectiveVertical <> 0 OrElse
                adj.PerspectiveAspect <> 0 OrElse adj.PerspectiveScale <> 0 OrElse
                adj.PerspectiveCorner0X <> 0 OrElse adj.PerspectiveCorner0Y <> 0 OrElse
                adj.PerspectiveCorner1X <> 0 OrElse adj.PerspectiveCorner1Y <> 0 OrElse
                adj.PerspectiveCorner2X <> 0 OrElse adj.PerspectiveCorner2Y <> 0 OrElse
                adj.PerspectiveCorner3X <> 0 OrElse adj.PerspectiveCorner3Y <> 0 OrElse
                (adj.ImageWarp IsNot Nothing AndAlso Not adj.ImageWarp.IsEmpty) OrElse
                adj.ResizeWidth > 0 OrElse adj.ResizeHeight > 0 OrElse adj.ResizeScalePercent > 0 OrElse
                adj.CanvasWidth > 0 OrElse adj.CanvasHeight > 0 OrElse
                Not String.IsNullOrEmpty(adj.UpscaleModel)
            If geometryActive Then Return Nothing

            Return New ImageAdjustments With {
                .SourceWidthPixels = adj.SourceWidthPixels,
                .SourceHeightPixels = adj.SourceHeightPixels,
                .RecipeCoordinateVersion = adj.RecipeCoordinateVersion,
                .BaseLayerLockPosition = adj.BaseLayerLockPosition,
                .BaseLayerLockTransparency = adj.BaseLayerLockTransparency,
                .Annotations = If(adj.Annotations, New List(Of ImageAnnotation)()).
                    Where(Function(a) a IsNot Nothing).Select(Function(a) a.Clone()).ToList(),
                .AnnotationGroups = If(adj.AnnotationGroups, New List(Of AnnotationGroup)()).
                    Where(Function(g) g IsNot Nothing).Select(Function(g) g.Clone()).ToList(),
                .Masks = If(adj.Masks, New List(Of ImageMask)()).
                    Where(Function(m) m IsNot Nothing).Select(Function(m) m.Clone()).ToList()}
        End Function

        ''' <summary>Der Block "TySh" für ein Textobjekt, oder Nothing, wenn es als Bild hinausgeht.
        '''
        ''' Als Textebene geht nur, was sich in Photoshops Textmodell genau so beschreiben lässt,
        ''' wie der eigene Renderer es zeichnet: ein Stil für alles, eine Farbe, gerade Zeilen.
        ''' Pfadtext, Verformung, Verlaufsfüllung, Kontur, Schatten, Schein und eigene Anpassungen
        ''' des Objekts haben dort kein Gegenstück, ebenso eine Spiegelung. Mit ihnen bliebe nach dem
        ''' ersten Bearbeiten in Photoshop ein anderer Text stehen als vorher; dann lieber Bild.
        '''
        ''' Die Lage kommt aus derselben Abbildung wie beim Zeichnen (TransformAnnotationForGeometry),
        ''' also auch bei Beschnitt, Drehung oder Zielmass richtig. Gesetzt wird wie in
        ''' DrawWrappedText: die erste Grundlinie einen Schriftgrad unter der Oberkante des Rahmens,
        ''' jede weitere eine Zeilenhöhe der Schrift tiefer, waagerecht nach der Ausrichtung.</summary>
        Friend Shared Function BuildPsdTextBlock(annotation As ImageAnnotation, adj As ImageAdjustments,
                                                 width As Integer, height As Integer, textIndex As Integer) As Byte()
            If annotation Is Nothing OrElse adj Is Nothing Then Return Nothing
            If Not String.Equals(If(annotation.Kind, "").Trim(), "Text", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            If String.IsNullOrWhiteSpace(annotation.Text) Then Return Nothing
            If Not String.IsNullOrWhiteSpace(annotation.TextPathKind) Then Return Nothing
            If HasWarp(annotation) OrElse HasObjectAdjustments(annotation) Then Return Nothing
            If GradientFillSpec.FromAnnotation(annotation) IsNot Nothing Then Return Nothing
            If annotation.StrokeWidth > 0 OrElse annotation.ShadowEnabled OrElse annotation.GlowEnabled Then Return Nothing

            Dim render = TransformAnnotationForGeometry(annotation, adj, width, height)
            If render Is Nothing OrElse render.FlipHorizontal OrElse render.FlipVertical OrElse HasWarp(render) Then Return Nothing

            ' Gemessen wird der gezeichnete Wortlaut (bei AllCaps in Großbuchstaben), geschrieben
            ' der eingegebene samt FontCaps: so zeigt Photoshop dasselbe und der Import holt die
            ' ursprüngliche Schreibung zurück.
            Dim lines = render.DisplayText().Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(ControlChars.Lf)
            Dim alignment = If(render.TextAlignment, "Left").Trim()
            ' Blocksatz streckt jede Zeile ausser der letzten auf die Rahmenbreite; Punkttext kennt
            ' das nicht. Eine einzelne Zeile setzt der Renderer ohnehin linksbündig.
            Dim justify = String.Equals(alignment, "Justify", StringComparison.OrdinalIgnoreCase)
            If justify AndAlso lines.Length > 1 Then Return Nothing
            Dim alignCenter = String.Equals(alignment, "Center", StringComparison.OrdinalIgnoreCase)
            Dim alignRight = String.Equals(alignment, "Right", StringComparison.OrdinalIgnoreCase)

            Dim rect = ComputeAnnotationRect(width, height, "text", render)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return Nothing
            Dim fontSize = Math.Max(8.0F, render.FontSizePixels)

            Dim postScriptName As String
            Dim fontType As Integer
            Dim lineHeight As Single
            Using font = CreateTextFont(render.FontFamily, fontSize, render.DisplayText(), render.Bold, render.Italic)
                postScriptName = If(font.Typeface?.PostScriptName, "")
                If String.IsNullOrWhiteSpace(postScriptName) Then
                    postScriptName = If(font.Typeface?.FamilyName, "Arial").Replace(" ", "") & "-Regular"
                End If
                fontType = If(HasCffOutlines(font.Typeface), 0, 1)
                ' Der Abstand, mit dem das Bild die Zeilen setzt, als fester Zeilenabstand: auch
                ' der automatische des Textobjekts ist der der Schrift und nicht Photoshops 120
                ' Prozent. Der Import erkennt den Abstand der Schrift wieder als automatisch.
                lineHeight = GetTextLineHeight(font, render.LineSpacingPercent)
                ' Mittig und rechts weicht der Renderer bei einer Zeile, die breiter ist als der
                ' Rahmen, auf linksbündig aus; ein Punkttext liefe dort über den linken Rand.
                If alignCenter OrElse alignRight Then
                    Dim spacing = font.Size * render.LetterSpacingPercent / 100.0F
                    For Each line In lines
                        If MeasureTextSpaced(font, line, spacing) > rect.Width + 0.5F Then Return Nothing
                    Next
                End If
            End Using
            If Not Single.IsFinite(lineHeight) OrElse lineHeight <= 0 Then Return Nothing

            ' Der Ursprung des Textraums auf der ersten Grundlinie, vor der Drehung.
            Dim originX As Double = If(alignCenter, rect.MidX, If(alignRight, rect.Right, rect.Left))
            Dim originY As Double = rect.Top + fontSize

            ' Gedreht wird um die Rahmenmitte, wie DrawAnnotationOnCanvas es tut.
            Dim radians = render.RotationDegrees * Math.PI / 180.0
            Dim cos = Math.Cos(radians)
            Dim sin = Math.Sin(radians)
            Dim dx = originX - rect.MidX
            Dim dy = originY - rect.MidY
            Dim tx = rect.MidX + cos * dx - sin * dy
            Dim ty = rect.MidY + sin * dx + cos * dy

            Dim fillColor = ParseColor(render.FillColor, SKColors.White)
            Return PsdTextLayerWriter.Build(New PsdTextLayerWriter.TextLayerSpec With {
                .Text = render.Text,
                .AllCaps = render.AllCaps,
                .FontPostScriptName = postScriptName,
                .FontType = fontType,
                .FontSize = fontSize,
                .Leading = lineHeight,
                .Tracking = CInt(Math.Round(render.LetterSpacingPercent * 10.0F)),
                .Justification = If(alignCenter, 2, If(alignRight, 1, 0)),
                .ColorA = fillColor.Alpha,
                .ColorR = fillColor.Red,
                .ColorG = fillColor.Green,
                .ColorB = fillColor.Blue,
                .Matrix = {cos, sin, -sin, cos, tx, ty},
                .BoundsLeft = rect.Left - originX,
                .BoundsTop = rect.Top - originY,
                .BoundsRight = rect.Right - originX,
                .BoundsBottom = rect.Bottom - originY,
                .TextIndex = textIndex
            })
        End Function

        ''' <summary>Ob der Schriftschnitt CFF-Umrisse traegt (OpenType mit Tabelle "CFF " oder "CFF2")
        ''' statt TrueType-Umrissen. Die Textebene der PSD nennt die Art der Schrift; Photoshop sucht
        ''' bei falscher Angabe eine andere Schrift aus.</summary>
        Private Shared Function HasCffOutlines(typeface As SKTypeface) As Boolean
            If typeface Is Nothing Then Return False
            Const cffTag As UInteger = &H43464620UI   ' "CFF "
            Const cff2Tag As UInteger = &H43464632UI  ' "CFF2"
            Dim tags = typeface.GetTableTags()
            Return tags IsNot Nothing AndAlso (Array.IndexOf(tags, cffTag) >= 0 OrElse Array.IndexOf(tags, cff2Tag) >= 0)
        End Function

        ''' <summary>Welche Angaben eine NEU geschriebene Datei traegt: die Schalter der Zeile
        ''' "Uebernehmen" in Speichern unter, Export und den Stapeldialogen. Ein gesetztes Bit heisst:
        ''' die Angabe, wie die Quelle sie in der Anwendung zeigt, steht in der Zieldatei, auch wenn
        ''' sie nur in Beistelldatei, .fpxmp oder Katalog stand. Ein fehlendes Bit heisst: sie steht
        ''' NICHT darin, auch wenn sie mit den kopierten Aufnahmedaten mitgekommen waere.
        '''
        ''' Unabhaengig vom Schalter EXIF: der entscheidet nur ueber die Aufnahmedaten selbst
        ''' (Kamera, Zeit, Objektiv). Siehe CarryShownMetadataIntoSavedFile.</summary>
        <Flags>
        Public Enum SavedMetadataParts
            None = 0
            Rating = 1
            ColorLabel = 2
            Keywords = 4
            ''' Titel, Ueberschrift, Beschreibung, Urheber, Quellenangabe.
            Description = 8
            Copyright = 16
            ''' Koordinate.
            Place = 32
            ''' Behalten oder verworfen.
            PickState = 64
            All = 127
        End Enum

        ''' <summary>Was SaveImage tut, wenn die Aufnahmedaten mitgenommen werden sollen, die Quelle
        ''' dafuer aber nicht mehr da ist (geloescht oder von aussen umbenannt, waehrend der Editor sie
        ''' offen hatte, oder zwischen Dekodieren und Lesen der Aufnahmedaten verschwunden).
        '''
        ''' Eine NICHT ERREICHBARE Quelle (Zugriffsfehler, Netzlaufwerk weg) faellt nicht hierunter:
        ''' das ist ein Lesefehler, und der bricht immer ab. Siehe ProbeMetadataSource.</summary>
        Public Enum MissingSourceMetadata
            ''' Abbrechen, wenn das Ziel dieselbe Datei ist wie die Quelle (Speichern ueber das
            ''' Original), sonst ohne Aufnahmedaten speichern. Die Vorgabe.
            FailWhenSameFile
            ''' Immer abbrechen. Fuer Aufrufer, die in eine Nachbardatei schreiben und sie danach
            ''' ueber das Original legen: fuer SaveImage sind das zwei Pfade, gemeint ist dieselbe Datei.
            Fail
            ''' Ohne Aufnahmedaten speichern und es protokollieren. Fuer neue Dateien (Speichern
            ''' unter, Export, Stapel, Zwischenablage): das Bild ist der Auftrag, die Aufnahmedaten
            ''' sind die Zugabe, und aus "ohne EXIF gespeichert" darf kein "gar nicht gespeichert" werden.
            SaveWithoutMetadata
        End Enum

        ''' <param name="workingFull">Voll aufgelöstes ARBEITSBILD des Editors - wenn gesetzt,
        ''' ersetzt es den Datei-Decode als Pipeline-Eingang (Besitz wechselt hierher, wird
        ''' disposed). Aufrufer übergeben einen Klon (WorkingImageService.CloneFull).</param>
        ''' <param name="applyPendingBaked">Vermerkte, aber noch nicht in den Pixeln steckende
        ''' Vorgaenge mitrechnen (Objektentfernen, Retusche, Striche, Entrauschen mit Modell)? Wirkt NUR, wenn
        ''' hier selbst dekodiert wird - also im Stapel. Kommt ein fertiges Arbeitsbild herein
        ''' (<paramref name="workingFull"/>), stecken die Vorgaenge bereits darin, und ein zweiter
        ''' Durchlauf wuerde sie doppelt anwenden.</param>
        Public Shared Function SaveImage(sourcePath As String, targetPath As String, adj As ImageAdjustments, quality As Integer,
                                         Optional preserveMetadata As Boolean = True,
                                         Optional workingFull As SKBitmap = Nothing,
                                         Optional developRaw As Boolean = True,
                                         Optional applyPendingBaked As Boolean = False,
                                         Optional copyrightText As String = "",
                                         Optional cancel As Threading.CancellationToken = Nothing,
                                         Optional denoise As DenoiseModelService.DenoiseRequest = Nothing,
                                         Optional missingSource As MissingSourceMetadata = MissingSourceMetadata.FailWhenSameFile,
                                         Optional metadataParts As SavedMetadataParts? = Nothing,
                                         Optional bitDepth As Integer = 8,
                                         Optional outcome As SaveOutcome = Nothing,
                                         Optional cropAspect As String = "",
                                         Optional placeSource As String = Nothing) As Boolean
            ' <placeSource>: das geoeffnete Dokument, wenn sourcePath nur sein ausgepacktes Grundbild ist (.fpx).
            ' Neben ihm liegt die Beistelldatei, die den Ort korrigiert oder geloescht hat (SetDocumentPlace).
            ' <cropAspect>: Zuschnitt auf ein Seitenverhaeltnis beim Export, siehe AddAspectCropStep.
            ' Der Rahmen der Ausgabe fuer den Vorrat der bildgrossen Felder (PlanePool): solange
            ' er steht, bekommen die Filterstufen ihre Ebenen in genauer Laenge und reichen sie
            ' von Stufe zu Stufe weiter; mit seinem Ende wird der Vorrat geleert.
            ' Mit verlangten 16 Bit nimmt der Decode der RAW-Stufe das tiefe Bild gleich mit
            ' (RawDecodeService.BeginDeepCapture): ein Umsetzen statt zweier. Ebenso, wenn die
            ' gehobenen Tiefen auf dem tiefen Bild rechnen (PointChainWantsDeepSource).
            Dim captureDeep = workingFull Is Nothing AndAlso
                              ((bitDepth = 16 AndAlso CanEncodeDeep(targetPath)) OrElse PointChainWantsDeepSource(adj))
            ' Ohne Objekt vom Aufrufer ein eigenes: ob das Hochskalieren ausfiel, muss der Speicherweg
            ' auch selbst wissen (KeepsOriginalWithoutUpscale).
            If outcome Is Nothing Then outcome = New SaveOutcome()
            outcome.Failure = SaveFailureKind.None
            If (EffectiveMetadataParts(metadataParts, preserveMetadata) And SavedMetadataParts.Keywords) <> 0 Then
                KeywordFileWriter.AdoptBeforeSave(sourcePath, targetPath)
            End If
            ' Das Prozessende gilt als Abbruch: Modelle und LibRaw lehnen dann ab, und ohne diese Marke
            ' entstuende eine Datei, der der abgelehnte Schritt fehlt.
            Using stopping = Threading.CancellationTokenSource.CreateLinkedTokenSource(cancel, GpuShutdownService.ClosingToken),
                  fileScope = GpuShutdownService.BeginFile(),
                  planes = PlanePoolScope.BeginOutput()
                Using RawDecodeService.BeginDeepCapture(captureDeep)
                    Return outcome.Settle(
                        SaveImageCore(sourcePath, targetPath, adj, quality, preserveMetadata, workingFull, developRaw,
                                      applyPendingBaked, copyrightText, stopping.Token, denoise, missingSource, metadataParts,
                                      bitDepth, outcome, cropAspect, placeSource), stopping.Token)
                End Using
            End Using
        End Function

        ''' <summary>Haengt den Zuschnitt auf ein Seitenverhaeltnis als gewoehnlichen Beschnitt an das
        ''' Rezept: hinter alle Schritte des Bilds, aber VOR eine Groessenaenderung am Ende, denn die
        ''' gehoert dem Export. Masken, Objekte, Gesichtsrahmen und Wasserzeichen folgen damit
        ''' denselben Wegen wie bei jedem anderen Beschnitt. Ein Bild, das das Verhaeltnis schon hat,
        ''' bekommt keinen Schritt.</summary>
        Friend Shared Sub AddAspectCropStep(adj As ImageAdjustments, sourceWidth As Integer, sourceHeight As Integer, aspectName As String)
            If adj Is Nothing Then Return
            If adj.GeometryOperations Is Nothing Then adj.GeometryOperations = New List(Of GeometryOperation)()
            Dim steps = adj.GeometryOperations
            Dim position = steps.Count
            If position > 0 AndAlso String.Equals(steps(position - 1)?.Kind, "resize", StringComparison.OrdinalIgnoreCase) Then position -= 1

            Dim before = ComputeGeometryOutputSize(sourceWidth, sourceHeight, New ImageAdjustments With {
                .SourceWidthPixels = adj.SourceWidthPixels,
                .SourceHeightPixels = adj.SourceHeightPixels,
                .GeometryOperations = steps.Take(position).ToList()})
            Dim area = CropAspectRatios.CenteredCrop(before.Width, before.Height, aspectName)
            If area.IsEmpty OrElse (area.Width = before.Width AndAlso area.Height = before.Height) Then Return
            steps.Insert(position, New GeometryOperation With {
                .Kind = "crop",
                .Adjustments = New ImageAdjustments With {
                    .CropLeftPercent = CSng(area.Left * 100.0 / before.Width),
                    .CropTopPercent = CSng(area.Top * 100.0 / before.Height),
                    .CropRightPercent = CSng((before.Width - area.Right) * 100.0 / before.Width),
                    .CropBottomPercent = CSng((before.Height - area.Bottom) * 100.0 / before.Height)}})
        End Sub

        ''' <summary>Ersetzt das Ergebnis dieses Speicherns seine Quelle? Ja bei demselben Pfad, bei
        ''' derselben Datei auf der Platte (Verweis auf Datei oder Ordner, andere Schreibweise,
        ''' PathIdentity.IsSameFileOnDisk) und dort, wo der Aufrufer eine Nachbardatei danach ueber das
        ''' Original legt oder damit das Original auf dem Server ersetzt: Stapel sagen das mit
        ''' <see cref="ReplacingSource"/>, Editor und Betrachter mit MissingSourceMetadata.Fail.</summary>
        Private Shared Function ReplacesOriginal(sourcePath As String, targetPath As String,
                                                 missingSource As MissingSourceMetadata) As Boolean
            Return _replacingSourceDepth > 0 OrElse missingSource = MissingSourceMetadata.Fail OrElse
                   PathIdentity.AreSame(sourcePath, targetPath) OrElse PathIdentity.IsSameFileOnDisk(sourcePath, targetPath)
        End Function

        ''' <summary>Fiel das verlangte Hochskalieren aus und ist das Ziel das Original, wird nichts
        ''' geschrieben: sonst ersetzte eine neu kodierte Fassung in alter Groesse das Original, und
        ''' das Rezept daneben samt vermerktem Hochskalieren waere fort. Vermerkt es im Ergebnis
        ''' (SaveOutcome.OriginalKept); der Aufrufer raeumt sein Bild auf und gibt False zurueck.</summary>
        Private Shared Function KeepsOriginalWithoutUpscale(outcome As SaveOutcome, sourcePath As String, targetPath As String,
                                                            missingSource As MissingSourceMetadata) As Boolean
            If Not outcome.UpscaleFailed OrElse Not ReplacesOriginal(sourcePath, targetPath, missingSource) Then Return False
            outcome.OriginalKept = True
            outcome.NoteRefusal($"refused: Hochskalieren ausgefallen, das Original bleibt unveraendert source={IO.Path.GetFileName(sourcePath)}")
            DiagnosticLogService.LogAlways("Hochskalieren",
                $"nicht angewandt auf {IO.Path.GetFileName(sourcePath)} - das Original bleibt unveraendert")
            Return True
        End Function

        ''' <summary>Dasselbe, wenn ein vermerktes Objektentfernen ausfiel oder Retusche und Striche
        ''' nicht ins Bild kamen (SaveOutcome.EditsFailed).</summary>
        Private Shared Function KeepsOriginalWithoutEdits(outcome As SaveOutcome, sourcePath As String, targetPath As String,
                                                          missingSource As MissingSourceMetadata) As Boolean
            If Not outcome.EditsFailed OrElse Not ReplacesOriginal(sourcePath, targetPath, missingSource) Then Return False
            outcome.OriginalKept = True
            outcome.NoteRefusal($"refused: vermerkte Vorgaenge ausgefallen, das Original bleibt unveraendert source={IO.Path.GetFileName(sourcePath)}")
            DiagnosticLogService.LogAlways("ImageProcessor.BakedOperations",
                $"nicht vollstaendig angewandt auf {IO.Path.GetFileName(sourcePath)} - das Original bleibt unveraendert")
            Return True
        End Function

        ''' <summary>Dasselbe fuer das Entrauschen: beim Ersetzen durch eine Nachbardatei
        ''' (<see cref="ReplacingSource"/>), mit einem Auftrag zum Entrauschen oder mit der Zustimmung,
        ''' die im Rezept vermerkten Vorgaenge nachzuziehen.</summary>
        Private Shared Function KeepsOriginalWithoutDenoise(outcome As SaveOutcome, sourcePath As String, targetPath As String,
                                                            requested As Boolean, missingSource As MissingSourceMetadata) As Boolean
            If Not outcome.DenoiseFailed Then Return False
            If _replacingSourceDepth = 0 AndAlso Not (requested AndAlso ReplacesOriginal(sourcePath, targetPath, missingSource)) Then Return False
            outcome.OriginalKept = True
            outcome.NoteRefusal($"refused: Entrauschen ausgefallen, das Original bleibt unveraendert source={IO.Path.GetFileName(sourcePath)}")
            DiagnosticLogService.LogAlways("Entrauschen",
                $"nicht angewandt auf {IO.Path.GetFileName(sourcePath)} - das Original bleibt unveraendert")
            Return True
        End Function

        ''' <summary>Der Inhalt von <see cref="SaveImage"/>, ohne den Rahmen fuer den Vorrat.</summary>
        Private Shared Function SaveImageCore(sourcePath As String, targetPath As String, adj As ImageAdjustments, quality As Integer,
                                              preserveMetadata As Boolean,
                                              workingFull As SKBitmap,
                                              developRaw As Boolean,
                                              applyPendingBaked As Boolean,
                                              copyrightText As String,
                                              cancel As Threading.CancellationToken,
                                              denoise As DenoiseModelService.DenoiseRequest,
                                              missingSource As MissingSourceMetadata,
                                              metadataParts As SavedMetadataParts?,
                                              bitDepth As Integer,
                                              outcome As SaveOutcome,
                                              cropAspect As String, placeSource As String) As Boolean
            ' <metadataParts>: die Schalter "Uebernehmen" des Dialogs. Ohne Angabe gilt, was vorher
            ' galt: mit Aufnahmedaten alles, ohne nichts.
            ' <bitDepth>: 16 verlangt eine Datei mit 16 Bit je Kanal. Geschrieben wird sie nur, wenn
            ' das Ziel sie traegt (CanEncodeDeep) UND die Kette ein tiefes Bild durchgehend
            ' mitgerechnet hat (ImageProcessorDeep.vb). Sonst entsteht dieselbe Datei mit 8 Bit, und
            ' das Protokoll sagt es: eine 16-Bit-Datei mit 8-Bit-Inhalt gibt es nicht.
            ' <outcome>: wer wissen will, mit welcher Farbtiefe die Datei wirklich entstand oder
            ' woran das Speichern scheiterte, gibt ein Objekt hinein und liest es danach.
            outcome.WrittenBitDepth = 8
            outcome.UpscaleFailed = False
            outcome.DenoiseFailed = False
            outcome.EditsFailed = False
            outcome.OriginalKept = False
            ' <denoise>: Entrauschen mit Modell aus dem Stapel, siehe weiter unten beim Anwenden.
            ' <missingSource>: siehe MissingSourceMetadata und ProbeMetadataSource.
            '
            ' Zentraler Schutz: Bearbeitung einer RAW-Quelle wirkt nur auf deren eingebettete
            ' JPEG-Vorschau (siehe OpenSourceStream/DecodeOriented) - ein Speichern-in-place würde
            ' hier fälschlich die RAW-Rohdaten JPEG-kodiert über die Original-RAW-Datei schreiben.
            ' PSD/PSB sind NUR-LESEND (die Pipeline sieht nur das zusammengesetzte Gesamtbild,
            ' Ebenen gingen beim Überschreiben verloren) - gleiches Verbot.
            '
            ' Verboten ist nicht nur der GLEICHE Pfad, sondern jedes Ziel mit RAW-/PSD-Endung:
            ' die Viewer-Drehung schrieb in eine Temp-Datei MIT der Endung des Originals
            ' (".foto.ferrumpix-rotate-1234.cr2") und kopierte sie erst danach über die Quelle -
            ' der Pfadvergleich sah zwei verschiedene Dateien, und die Formatwahl unten machte aus
            ' ".cr2" mangels eigenem Zweig ein JPEG. Ergebnis: die Original-RAW war unwiederbringlich
            ' durch ihre eigene eingebettete Vorschau ersetzt. Ein Ziel
            ' mit RAW-/PSD-Endung ist IMMER falsch - wir können diese Formate nicht schreiben.
            ' TIFF steht NICHT in dieser Reihe: eine neue TIFF-Datei schreibt TiffWriterService. Ueber
            ' ein TIFF-Original schreiben darf dagegen nichts, das haelt die Regel darunter fest.
            ' Ebenso .kra und .ora und die Dateien von Affinity: ein JPEG unter dieser Endung waere
            ' fuer das Ursprungsprogramm kaputt.
            If RawPreviewService.IsSupportedRaw(targetPath) OrElse PsdPreviewService.IsSupportedPsd(targetPath) OrElse
               HeifDecodeService.IsSupportedHeif(targetPath) OrElse AffinityPreviewService.IsSupportedAffinity(targetPath) OrElse
               LayeredArchivePreviewService.IsSupportedLayeredArchive(targetPath) Then
                outcome.NoteRefusal($"refused: dieses Format wird nicht geschrieben target={IO.Path.GetFileName(targetPath)}")
                workingFull?.Dispose()
                Return False
            End If
            If (RawPreviewService.IsSupportedRaw(sourcePath) OrElse PsdPreviewService.IsSupportedPsd(sourcePath) OrElse
                HeifDecodeService.IsSupportedHeif(sourcePath) OrElse JxlDecodeService.IsSupportedJxl(sourcePath) OrElse
                TiffPreviewService.IsSupportedTiff(sourcePath)) AndAlso
               PathIdentity.AreSame(sourcePath, targetPath) Then
                outcome.NoteRefusal($"refused: dieses Original wird nicht ueberschrieben target={IO.Path.GetFileName(targetPath)}")
                workingFull?.Dispose()
                Return False
            End If
            ' Ein JPEG mit angehaengtem Film (Motion Photo) wird nie ueber sich selbst geschrieben:
            ' kodiert wird nur das Bild, der Film dahinter waere weg, und das uebernommene XMP
            ' behauptete ihn weiter. Dasselbe gilt fuer eine Gain Map
            ' (JpegAttachmentService). Die Aufrufer leiten so eine Datei vorher ins Rezept daneben
            ' (RawSidecarService.SavesRecipeBeside, CanReplaceOriginal); das hier ist die letzte
            ' Sperre fuer einen Weg, der daran vorbeikommt. Sie fragt die Datei selbst und nicht den
            ' Katalog: hier kostet das eine Datei je Speichern.
            If PathIdentity.AreSame(sourcePath, targetPath) AndAlso JpegAttachmentService.LosesAttachmentInFile(targetPath) Then
                outcome.NoteRefusal($"refused: Bild mit angehaengtem Film oder Gain Map wird nicht ueberschrieben target={IO.Path.GetFileName(targetPath)}")
                workingFull?.Dispose()
                Return False
            End If
            ' Dasselbe fuer ein ANDERES, schon vorhandenes TIFF als Ziel ("Speichern unter" mit
            ' Ueberschreiben): ersetzt wird es nur, wenn es nicht mehr traegt, als wir schreiben -
            ' sonst wuerde aus einem mehrseitigen oder 16-Bit-TIFF still ein 8-Bit-Einzelbild.
            ' Mit verlangten 16 Bit darf auch ein vorhandenes Ziel mit 16 Bit weichen.
            Dim wantsDeep = bitDepth = 16 AndAlso CanEncodeDeep(targetPath)
            ' Ohne 16 Bit in der Datei: das tiefe Bild nur bis hinter die Punktkette, fuer die
            ' gehobenen Tiefen (PointChainWantsDeepSource).
            Dim deepForPointChain = Not wantsDeep AndAlso PointChainWantsDeepSource(adj)
            ResetDeepLossNote()
            If TiffPreviewService.IsSupportedTiff(targetPath) AndAlso Not TiffWriterService.CanReplaceExisting(targetPath, wantsDeep) Then
                outcome.NoteRefusal($"refused: vorhandenes TIFF traegt mehr als 8 Bit, mehrere Seiten, CMYK oder Ebenen target={IO.Path.GetFileName(targetPath)}")
                workingFull?.Dispose()
                Return False
            End If
            ' Und genauso fuer ein vorhandenes JPEG XL als Ziel: 16 Bit, HDR oder eine Animation
            ' gingen beim Ersetzen verloren.
            If JxlDecodeService.IsSupportedJxl(targetPath) AndAlso Not JxlDecodeService.CanReplaceExisting(targetPath, wantsDeep) Then
                outcome.NoteRefusal($"refused: vorhandenes JPEG XL traegt mehr als 8 Bit, Gleitkomma, PQ, HLG, eine Gain Map oder eine Animation target={IO.Path.GetFileName(targetPath)}")
                workingFull?.Dispose()
                Return False
            End If
            ' Dieselbe Fehlerklasse eine Formatstufe weiter: die Formatwahl unten
            ' kennt nur PNG/WEBP/TIFF/PDF und faellt sonst auf JPEG zurueck. Ein Ziel ".bmp"/
            ' ".gif"/".heic"/... bekam damit still JPEG-Bytes unter fremder Endung - beim
            ' in-place-Speichern wurde das Original verlustbehaftet konvertiert UND falsch
            ' etikettiert. Verboten wird am Ziel-FORMAT, nicht am Pfad (siehe RAW-Lehre oben).
            If Not CanEncodeAsNewFile(targetPath) Then
                outcome.NoteRefusal($"refused: target extension not encodable target={IO.Path.GetFileName(targetPath)}")
                workingFull?.Dispose()
                Return False
            End If
            Try
                ' .fpx-Projekte beim echten Speichern/Konvertieren immer aus Basisbild + Rezept rendern.
                ' composite.png ist nur ein schnelles Anzeige-/Thumbnail-Bild und kann bewusst verkleinert sein.
                Dim isFpxSource = FpxService.IsFpx(sourcePath)
                ' renderAdj ist das Rezept fuer die Kette: ein hereingereichtes Arbeitsbild bringt
                ' seine Belichtung im Rezept mit (ExposureInSource), ein selbst entwickeltes RAW
                ' meldet sie ueber DecodeForRender. Gespeichert wird weiter adj.
                Dim renderAdj = adj
                ' Ein Entrauschen mit Modell im Rezept einer RAW rechnet der Decode nicht selbst: wer
                ' den Vorgaengen zugestimmt hat, laesst das Modell vorher laufen. Ohne Zustimmung
                ' nimmt der Decode das Ergebnis nur, wenn es aus dem Editor schon bereitliegt.
                If workingFull Is Nothing AndAlso Not isFpxSource AndAlso applyPendingBaked Then
                    outcome.DenoiseFailed = Not PrepareRecipeModelDenoise(sourcePath, adj, cancel) AndAlso Not cancel.IsCancellationRequested
                ElseIf workingFull Is Nothing AndAlso Not isFpxSource Then
                    ' Ohne Zustimmung kein Modell, eine passende .fpdnz aber schon: das ist nur Lesen.
                    outcome.DenoiseFailed = Not LoadRecipeModelDenoiseFile(sourcePath, adj, cancel) AndAlso Not cancel.IsCancellationRequested
                End If
                Dim fpxDenoised = False
                Dim decoded = If(workingFull, If(isFpxSource, RenderFpxFullResolution(sourcePath, applyPendingBaked, denoise, cancel, outcome, fpxDenoised), DecodeForRender(sourcePath, adj, renderAdj, developRaw)))
                ' Fuer die Ausgabe in 16 Bit: das Bild, wie es aus der RAW-Stufe kam, und das Rezept
                ' dazu. Ersetzt ein spaeterer Schritt die Bildpunkte (gebackene Vorgaenge, Entrauschen
                ' am fertigen Bild, Hochskalieren), ist es nicht mehr dasselbe Bild, und es bleibt bei
                ' 8 Bit.
                Dim rawStageBitmap = If(workingFull Is Nothing AndAlso Not isFpxSource, decoded, Nothing)
                Dim rawStageAdj = adj
                ' Ein hereingereichtes Arbeitsbild traegt Retusche (und bei RAW die Belichtung); das
                ' Ursprungsbild einer Protokollebene ist die Datei dahinter, ohne Belichtung.
                If workingFull IsNot Nothing AndAlso Not isFpxSource AndAlso HasVisibleRestoreLayer(adj) Then
                    RegisterRestoreOrigin(decoded, DecodeRestoreOrigin(sourcePath, adj, developRaw))
                End If
                ' Nur auf dem SELBST dekodierten Bild: ein hereingereichtes Arbeitsbild traegt die
                ' Vorgaenge schon, und ein zweites Entfernen sieht man erst, wenn man die Bilder
                ' nebeneinanderlegt. Und VOR der Reglerkette, weil sie zum Bild gehoeren und nicht
                ' zu den Reglern.
                ' Ein Projektbuendel hat beides schon hinter sich (RenderFpxFullResolution).
                Dim fpxTarget = String.Equals(IO.Path.GetExtension(targetPath), ".fpx", StringComparison.OrdinalIgnoreCase)
                Dim edits As New PixelEdits()
                If decoded IsNot Nothing AndAlso workingFull Is Nothing AndAlso Not isFpxSource Then
                    edits = ApplyPixelEdits(decoded, sourcePath, adj, If(fpxTarget, Nothing, denoise), applyPendingBaked, developRaw, cancel, outcome,
                                            Function() KeepsOriginalWithoutUpscale(outcome, sourcePath, targetPath, missingSource) OrElse
                                                       KeepsOriginalWithoutEdits(outcome, sourcePath, targetPath, missingSource))
                    decoded = edits.Bitmap
                    If edits.Stopped Then
                        decoded?.Dispose()
                        Return False
                    End If
                    If edits.FromRaw IsNot Nothing Then rawStageBitmap = edits.FromRaw
                    If edits.DenoiseRecipe IsNot Nothing Then rawStageAdj = edits.DenoiseRecipe
                ElseIf decoded IsNot Nothing AndAlso isFpxSource AndAlso
                       (KeepsOriginalWithoutUpscale(outcome, sourcePath, targetPath, missingSource) OrElse
                        KeepsOriginalWithoutEdits(outcome, sourcePath, targetPath, missingSource)) Then
                    decoded.Dispose()
                    Return False
                End If
                Dim editedRawBitmap = edits.EditedFromRaw
                If decoded IsNot Nothing AndAlso denoise IsNot Nothing AndAlso workingFull Is Nothing AndAlso (isFpxSource Xor fpxTarget) Then
                    ' Ein Buendel als ZIEL speichert Original und Rezept, nicht die gerechneten
                    ' Bildpunkte; als Quelle kann es den Auftrag nicht immer erfuellen. Bleibt er
                    ' unerfuellt, ist das ein Ausfall wie der des Modells.
                    If BundleMissesDenoise(decoded, denoise, sourcePath, adj, isFpxSource, fpxDenoised) Then
                        DiagnosticLogService.LogAlways("Entrauschen", $"{IO.Path.GetFileName(sourcePath)}: Projektbuendel als Quelle oder Ziel - im Stapel nicht entrauscht")
                        outcome.DenoiseFailed = True
                    End If
                End If

                If KeepsOriginalWithoutDenoise(outcome, sourcePath, targetPath, denoise IsNot Nothing OrElse applyPendingBaked, missingSource) Then
                    decoded?.Dispose()
                    Return False
                End If

                ' Das Ergebnis des Modells als .fpdnz neben die RAW, wenn die Einstellung an ist
                ' (ModelDenoiseFileService). Auch aus dem Editor heraus (Arbeitsbild hereingereicht):
                ' dann liegt das Ergebnis noch im Speicher. Geschrieben wird nur, was dort WIRKLICH
                ' liegt; ohne Ergebnis, ohne Einstellung oder bei aktueller Datei geschieht nichts.
                ' Soll der Stapel das Entrauschen ins Rezept der RAW schreiben
                ' (DenoiseRequest.NoteInRecipe), kommt sein Ergebnis auch ohne die Einstellung
                ' daneben: sonst truege das Rezept ein Entrauschen, das der Editor beim Oeffnen erst
                ' wieder minutenlang rechnen muesste.
                If Not isFpxSource AndAlso Not cancel.IsCancellationRequested AndAlso
                   (edits.DenoiseRecipe IsNot Nothing OrElse (adj IsNot Nothing AndAlso adj.RawModelDenoise)) AndAlso
                   RawPreviewService.IsSupportedRaw(sourcePath) Then
                    RawDecodeService.StoreModelDenoiseFile(sourcePath, If(edits.DenoiseRecipe, adj).ModelDenoiseMethod(),
                                                           evenWithoutSetting:=edits.DenoiseRecipe IsNot Nothing AndAlso denoise.NoteInRecipe)
                End If

                ' ABGEBROCHEN heisst: KEINE Datei. Ein Entrauschen, das der Nutzer angehalten hat,
                ' gibt Nothing zurueck - ohne diese Frage liefe der Weg weiter und schriebe das
                ' Bild ohne den Vorgang, den der Stapel gerade versprochen hat.
                If cancel.IsCancellationRequested Then
                    decoded?.Dispose()
                    Return False
                End If

                ' Hochskalieren mit Modell - HIER und nur hier, also im Speicherweg. Es steht VOR der
                ' Reglerkette: dann kann deren Groessenaenderung danach noch auf ein Zielmass
                ' verkleinern, und das ist die richtige Reihenfolge. Faellt es aus (Modell fehlt,
                ' Speicher reicht nicht), wird eine NEUE Datei gespeichert wie ohne - eine
                ' Vergroesserung, die nicht geht, darf keine Datei kosten. Ueber das Original geht die
                ' nicht vergroesserte Fassung dagegen nie (KeepsOriginalWithoutUpscale). Der Aufrufer
                ' erfaehrt beides ueber das SaveOutcome.
                If decoded IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(adj.UpscaleModel) Then
                    Dim upscaled = UpscaleModelService.Upscale(decoded, adj.UpscaleModel, cancel)
                    If upscaled IsNot Nothing Then
                        decoded.Dispose()
                        decoded = upscaled
                    ElseIf cancel.IsCancellationRequested Then
                        ' Angehalten, nicht ausgefallen: hier darf NICHTS geschrieben werden. Sonst
                        ' laege nach einem Abbruch eine Datei in Originalgroesse im Zielordner, und
                        ' der Nutzer haelt sie fuer das vergroesserte Ergebnis.
                        decoded.Dispose()
                        Return False
                    Else
                        outcome.UpscaleFailed = True
                        If KeepsOriginalWithoutUpscale(outcome, sourcePath, targetPath, missingSource) Then
                            decoded.Dispose()
                            Return False
                        End If
                        DiagnosticLogService.LogAlways("Hochskalieren",
                            $"nicht angewandt auf {IO.Path.GetFileName(sourcePath)} - es wird ohne gespeichert")
                    End If
                End If

                Using original = decoded, originalDeep = DeepGuard(decoded)
                    If original Is Nothing Then
                        outcome.NoteRefusal($"refused: die Quelle liess sich nicht dekodieren source={IO.Path.GetFileName(sourcePath)}")
                        Return False
                    End If
                    ' Erst hier steht die Groesse fest, von der der Zuschnitt ausgeht: entwickelt,
                    ' gebacken und hochskaliert ist das Bild jetzt.
                    If Not String.IsNullOrEmpty(cropAspect) Then
                        AddAspectCropStep(adj, original.Width, original.Height, cropAspect)
                        If renderAdj IsNot adj AndAlso renderAdj.GeometryOperations IsNot adj.GeometryOperations Then
                            AddAspectCropStep(renderAdj, original.Width, original.Height, cropAspect)
                        End If
                    End If
                    Dim attachDeep = wantsDeep OrElse deepForPointChain
                    If attachDeep AndAlso ReferenceEquals(decoded, rawStageBitmap) Then
                        AttachDeepRawSource(original, sourcePath, rawStageAdj, developRaw)
                    ElseIf attachDeep AndAlso editedRawBitmap IsNot Nothing AndAlso ReferenceEquals(decoded, editedRawBitmap) Then
                        ' Selbst entwickelt, danach Retusche, Striche oder Objekt entfernen
                        ' nachgezogen: tief bis auf die bearbeiteten Stellen.
                        AttachDeepEditedRawSource(original, sourcePath, rawStageAdj, developRaw)
                    ElseIf attachDeep AndAlso workingFull IsNot Nothing AndAlso ReferenceEquals(decoded, workingFull) AndAlso
                           Not isFpxSource Then
                        ' Das Arbeitsbild des Editors: die Entwicklung der RAW-Stufe, tief bis auf
                        ' die Stellen, an denen es davon abweicht (Retusche, Malerei).
                        AttachDeepWorkingSource(original, sourcePath, adj, developRaw)
                    End If

                    Dim ext = IO.Path.GetExtension(targetPath).ToLowerInvariant()
                    Dim isPdf = ext = ".pdf"
                    ' Ziel .fpx: kein Encode, sondern ein Projektbündel aus Originaldatei + Rezept +
                    ' gerendertem Vorschaubild. Ein Stapel-Export bleibt damit weiterbearbeitbar,
                    ' statt nur ein fertiges Bild zu liefern. Eine .fpx als QUELLE bleibt außen vor -
                    ' das Bündel würde sich sonst selbst als Basisbild eintragen.
                    Dim isFpxTarget = ext = ".fpx" AndAlso FpxService.Enabled AndAlso Not isFpxSource
                    If ext = ".fpx" AndAlso Not isFpxTarget Then
                        outcome.NoteRefusal($"refused: .fpx-Ziel nicht moeglich target={IO.Path.GetFileName(targetPath)}")
                        Return False
                    End If
                    Dim fileFormat = If(ext = ".png", SKEncodedImageFormat.Png,
                                 If(ext = ".webp", SKEncodedImageFormat.Webp,
                                    SKEncodedImageFormat.Jpeg))
                    Dim isTiff = TiffPreviewService.IsSupportedTiff(targetPath)
                    Dim isJxl = JxlDecodeService.IsSupportedJxl(targetPath)

                    ' DIE AUFNAHMEDATEN DER QUELLE VOR DEM SCHREIBEN EINLESEN. Beim Speichern ueber
                    ' das Original sind Quelle und Ziel dieselbe Datei; danach gelesen kaeme nur noch
                    ' die frisch kodierte heraus. Siehe ReadSourceMetadata, dort steht der ganze
                    ' Hergang. Ein .fpx-Buendel traegt keine, und in ein PDF passt kein EXIF-Block.
                    Dim keepMetadata = preserveMetadata AndAlso Not isFpxSource AndAlso Not isPdf AndAlso Not isFpxTarget
                    ' ERST DIE ERREICHBARKEIT, DANN DAS ZERLEGEN. Ein Lesefehler fliegt hier heraus
                    ' und bricht ab, bevor etwas geschrieben ist; alles, was danach beim Zerlegen
                    ' schiefgeht, kostet nur die Aufnahmedaten (siehe ReadSourceMetadata).
                    If keepMetadata AndAlso Not ProbeMetadataSource(sourcePath) Then
                        Dim fails = missingSource = MissingSourceMetadata.Fail OrElse
                                    (missingSource = MissingSourceMetadata.FailWhenSameFile AndAlso
                                     PathIdentity.AreSame(sourcePath, targetPath))
                        If fails Then
                            outcome.NoteRefusal($"refused: Quelle fehlt, Aufnahmedaten nicht lesbar source={IO.Path.GetFileName(sourcePath)}")
                            Return False
                        End If
                        DiagnosticLogService.LogAlways("ImageProcessor.Save",
                            $"Quelle fehlt, gespeichert ohne Aufnahmedaten source={IO.Path.GetFileName(sourcePath)} target={IO.Path.GetFileName(targetPath)}")
                        keepMetadata = False
                    End If
                    ' UEBER DAS ORIGINAL: ERST GANZ LESEN, DANN ZERLEGEN. Die Zerleger unten werten
                    ' jeden Fehler als Zerlegefehler und speichern ohne Aufnahmedaten weiter (siehe
                    ' ReadSourceMetadata). Faellt zwischen der Vorfrage und dem Lesen das Netzlaufwerk
                    ' weg, ersetzte das Original sich so ohne seinen Block. Deshalb kommt die Quelle
                    ' zuerst vollstaendig in eine lokale Momentaufnahme: ein Lesefehler fliegt dabei
                    ' heraus und bricht ab, bevor etwas geschrieben ist, und was danach beim Zerlegen
                    ' scheitert, ist wirklich nur noch ein Zerlegefehler.
                    ' NICHT NUR BEI GLEICHEM PFAD. Drehen im Betrachter, die Stapel der Galerie und die
                    ' Serverwege schreiben in eine Nachbardatei und kopieren sie danach ueber das
                    ' Original; fuer SaveImage sind das zwei Pfade. Betrachter und Editor sagen es mit
                    ' MissingSourceMetadata.Fail. Die Stapel-Schreiber dienen auch neuen Dateien und
                    ' sagen es deshalb nicht selbst; der Ablauf, der ueberschreibt, legt den Aufruf in
                    ' ReplacingSource. Ueberschrieben werden kann dabei nur, was SaveImage selbst
                    ' kodiert (JPEG, PNG, WebP); eine RAW, HEIC oder TIFF als Quelle bleibt beim
                    ' direkten Lesen. Ein Export in eine neue Datei kopiert die Quelle NICHT: bei einem
                    ' Stapel ueber Hunderte grosse Fotos waere das jedes Mal die ganze Datei, um ein paar
                    ' Kilobyte Aufnahmedaten zu lesen.
                    Dim metadataSource = sourcePath
                    Dim snapshot As String = Nothing
                    Dim sourceCanBeReplaced = PathIdentity.AreSame(sourcePath, targetPath) OrElse
                                              missingSource = MissingSourceMetadata.Fail OrElse
                                              (_replacingSourceDepth > 0 AndAlso IsRewritableInPlace(sourcePath))
                    ' Der Stand VOR dem Lesen: bis zum Schreiben vergehen Sekunden, in denen ein Ort oder
                    ' eine Bewertung in dieselbe Datei gehen kann (RefreshSourceMetadata).
                    Dim sourceStamp As FileStamp = Nothing
                    If keepMetadata AndAlso sourceCanBeReplaced Then
                        sourceStamp = FileStamp.Read(sourcePath)
                        snapshot = SnapshotMetadataSource(sourcePath)
                        metadataSource = snapshot
                    End If
                    ' Ueber den echten Pfad: neben der Momentaufnahme liegt keine Beistelldatei.
                    Dim place = If(keepMetadata, ExifService.ReadSidecarPlace(If(placeSource, sourcePath)), New SidecarPlace())
                    Dim sourceMetadata As SourceMetadata = Nothing
                    Dim tiffMetadata As ExifBuilderService.ExifFieldSet = Nothing
                    Dim jxlExif As Byte() = Nothing
                    Dim jxlXmp As Byte() = Nothing
                    ' Ebenfalls vorher: beim Speichern ueber das Original traegt es danach keine mehr.
                    Dim sourceOrigin = SKEncodedOrigin.TopLeft
                    Try
                        If keepMetadata Then sourceOrigin = ImageOrientationService.ReadOrigin(metadataSource)
                        If keepMetadata Then sourceMetadata = ReadSourceMetadata(metadataSource, targetPath, place)
                        ' TIFF nimmt die Aufnahmedaten nicht bytegenau mit, sondern als einzelne Felder: die
                        ' Datei IST dort der TIFF-Block, und die Felder gehen beim Schreiben selbst hinein.
                        If isTiff AndAlso keepMetadata Then tiffMetadata = ExifBuilderService.CollectFieldsWithPlace(metadataSource, place)
                        ' JPEG XL nimmt EXIF und XMP als Boxen, und die muessen beim Kodieren dabei sein:
                        ' ein Nachlauf, der die fertige Datei aufschneidet, wie bei JPEG und PNG, braeuchte
                        ' einen eigenen Behaelter-Schreiber. Die Masse kommen erst nach der Reglerkette.
                        If isJxl AndAlso keepMetadata Then
                            jxlExif = ExtractExifTiffBytes(metadataSource, place)
                            Dim xmp = ExtractXmpBytes(metadataSource, place)
                            If xmp IsNot Nothing Then jxlXmp = If(StripXmpColorFields(xmp), xmp)
                        End If
                    Finally
                        ' Alles oben liest sofort in den Speicher; die Momentaufnahme wird danach nicht
                        ' mehr gebraucht.
                        If snapshot IsNot Nothing Then
                            Try
                                File.Delete(snapshot)
                            Catch ex As Exception
                                DiagnosticLogService.LogException("ImageProcessor.Save.Snapshot", ex)
                            End Try
                        End If
                    End Try

                    ' ABGEWAEHLT HEISST: ES KOMMT GAR NICHT ERST HINEIN. Nur mit den Schaltern des
                    ' Dialogs und nur in eine neue Datei. Der Hinweis aus dem Dialog kommt spaeter
                    ' dazu und bleibt davon unberuehrt. Ebenso, was der Anwender weggenommen hat.
                    Dim removal = MetadataRemovalFields.None
                    If keepMetadata AndAlso metadataParts.HasValue AndAlso Not PathIdentity.AreSame(sourcePath, targetPath) Then
                        removal = UnselectedFields(metadataParts.Value) Or DeliberatelyRemovedFields(sourcePath, metadataParts.Value)
                        RemoveFromSourceMetadata(sourceMetadata, removal)
                        RemoveFromExifFields(tiffMetadata, removal)
                        jxlExif = WithoutExifFields(jxlExif, removal)
                        jxlXmp = WithoutXmpFields(jxlXmp, removal)
                        If isJxl Then
                            Dim removedWords = RemovedKeywordsOf(sourcePath, metadataParts.Value)
                            jxlExif = If(ExifWithoutWords(jxlExif, removedWords), jxlExif)
                            jxlXmp = If(XmpWithoutWords(jxlXmp, removedWords), jxlXmp)
                        End If
                    End If

                    ' Ein geleerter Titel kommt auch ohne die Schalter nicht mit, wie nach dem Schreiben bei
                    ' JPEG, PNG und WebP; ein JPEG XL laesst sich danach nicht mehr aendern.
                    If isJxl AndAlso keepMetadata AndAlso Not PathIdentity.AreSame(sourcePath, targetPath) Then
                        jxlXmp = WithoutClearedDescription(jxlXmp, sourcePath, EffectiveMetadataParts(metadataParts, preserveMetadata))
                    End If

                    Using processed = RunWithDeepEndingAfterPointChain(deepForPointChain, Function() ProcessBitmap(original, renderAdj)),
                          processedDeep = DeepGuard(processed)
                        ' DIE LETZTE FRAGE VOR DEM SCHREIBEN. Die Modellwege steigen an ihrer
                        ' Kachelgrenze aus, aber die Reglerkette darunter laeuft am Stueck und kostet
                        ' bei einem grossen Bild Sekunden. Wer in dieser Zeit abbricht, bekaeme sonst
                        ' doch noch eine Datei - und die saehe aus wie das Ergebnis.
                        If cancel.IsCancellationRequested OrElse Not GpuShutdownService.TryCommitFile() Then Return False
                        If isFpxTarget Then
                            ' composite.png ist nur das Anzeigebild des Bündels und auf dieselbe
                            ' Kantenlänge gedeckelt wie auf jedem anderen Schreibweg - die volle
                            ' Auflösung entsteht beim Öffnen wieder aus Basisbild und Rezept.
                            Using composite = EncodePngStream(processed, FpxCompositeMaxDimension)
                                If composite Is Nothing Then Return False
                                FpxService.Save(targetPath, adj, sourcePath, composite)
                            End Using
                            ' Das Buendel enthaelt die Quelldatei samt ihren Stichwoertern.
                            KeywordFileWriter.CarryRecord(sourcePath, targetPath)
                            Return IO.File.Exists(targetPath)
                        End If

                        ' Gesichtsrahmen im XMP der Quelle auf das neue Bild umrechnen.
                        Dim refresh As Func(Of SourceMetadata) = Nothing
                        If keepMetadata Then
                            Dim regions = BuildRegionCarrier(renderAdj, sourceOrigin, original.Width, original.Height,
                                                             processed.Width, processed.Height)
                            CarryRegions(sourceMetadata, regions)
                            If sourceStamp IsNot Nothing Then
                                refresh = Function()
                                              Dim current = RefreshSourceMetadata(sourcePath, targetPath, sourceStamp, place)
                                              If current Is Nothing Then Return Nothing
                                              If removal <> MetadataRemovalFields.None Then RemoveFromSourceMetadata(current, removal)
                                              CarryRegions(current, regions)
                                              Return current
                                          End Function
                            End If
                            jxlXmp = If(WithCarriedRegions(jxlXmp, regions), jxlXmp)
                        End If

                        ' JPEG und PDF kennen kein Alpha: transparente Bereiche (Radierer-Löcher,
                        ' ausgeblendeter Hintergrund) liefen beim Encode auf SCHWARZ
                        '. Auf WEISS flatten - wie Photoshop.
                        Dim toEncode = processed
                        ' TIFF und JPEG XL tragen Alpha wie PNG und bleiben deshalb ohne weissen
                        ' Untergrund. Beide landen in fileFormat auf dem JPEG-Rueckfall, weil Skia sie
                        ' nicht kennt - deshalb stehen sie hier einzeln.
                        If isPdf OrElse (fileFormat = SKEncodedImageFormat.Jpeg AndAlso Not isTiff AndAlso Not isJxl) Then
                            toEncode = FlattenAlphaToWhite(processed)
                        End If
                        ' Verlangte 16 Bit: das tiefe Bild geht in die Datei, wenn die Kette es bis
                        ' hierher mitgerechnet hat und es dasselbe Bild ist wie das 8-Bit-Ergebnis.
                        ' Sonst dieselbe Datei mit 8 Bit.
                        If wantsDeep Then
                            Dim deepResult = DetachDeep(processed)
                            If deepResult Is Nothing Then NoteDeepLost("die Quelle brachte kein tiefes Bild mit")
                            If deepResult IsNot Nothing AndAlso Not DeepMatchesShallow(processed, deepResult) Then
                                NoteDeepLost("der Vergleich vor dem Schreiben: das tiefe Bild ist nicht das 8-Bit-Bild")
                                deepResult.Dispose()
                                deepResult = Nothing
                            End If
                            If deepResult IsNot Nothing Then
                                toEncode = deepResult
                                If outcome IsNot Nothing Then outcome.WrittenBitDepth = 16
                            Else
                                If outcome IsNot Nothing Then outcome.DeepLostAt = DeepLossNote()
                                ' Die Frage von oben noch einmal, jetzt mit dem, was wirklich
                                ' geschrieben wird: dort durfte ein vorhandenes Ziel mit 16 Bit
                                ' weichen, weil 16 Bit verlangt waren. Mit 8 Bit darf es das nicht.
                                If (isTiff AndAlso Not TiffWriterService.CanReplaceExisting(targetPath)) OrElse
                                   (isJxl AndAlso Not JxlDecodeService.CanReplaceExisting(targetPath)) Then
                                    outcome.NoteRefusal($"refused: 16 Bit verlangt, die Kette hat kein tiefes Bild geliefert, und das vorhandene Ziel traegt mehr als 8 Bit target={IO.Path.GetFileName(targetPath)}")
                                    Return False
                                End If
                                DiagnosticLogService.LogAlways("ImageProcessor.Save",
                                    $"16 Bit verlangt, die Kette hat kein tiefes Bild geliefert, gespeichert mit 8 Bit target={IO.Path.GetFileName(targetPath)}")
                            End If
                        End If
                        Try
                            If isPdf Then
                                ' Druckfertiges einseitiges PDF mit dem zuletzt im Druckdialog
                                ' gewählten Seitenlayout - so sehen Drucken und PDF-Export gleich aus.
                                If Not PrintService.WriteSinglePagePdf(toEncode, targetPath,
                                                                      AppSettingsService.Load().ToPrintOptions(), outcome) Then Return False
                            ElseIf isTiff Then
                                ' Aufnahmedaten und Urheberhinweis gehen beim Schreiben selbst mit
                                ' hinein; atomar ueber die Nachbardatei wie alle anderen Formate.
                                If Not TiffWriterService.Write(targetPath, toEncode, tiffMetadata, copyrightText) Then Return False
                            ElseIf isJxl Then
                                ' Wie beim JPEG: Ausrichtung gerade (die Bildpunkte sind schon gedreht),
                                ' Farbraum sRGB, Masse und Vorschaubild auf das geschriebene Bild. Der
                                ' Urheberhinweis geht in denselben Block, nicht in eine Beistelldatei.
                                ' Aus einem PNG kommen die Bildpunkte UNGEDREHT (siehe
                                ' ExtractExifTiffBytes): seine Angabe gilt weiter. JPEG XL dreht nach dem
                                ' Codestream und nicht nach dem EXIF, sie wandert also dorthin.
                                Dim storedOrientation = 1
                                If jxlExif IsNot Nothing Then
                                    If IsPngPath(sourcePath) Then storedOrientation = ReadExifOrientation(jxlExif)
                                    PatchExifOrientationToNormal(jxlExif, 0)
                                    PatchExifColorSpaceToSrgb(jxlExif, 0)
                                    PatchExifToWrittenSize(jxlExif, 0, toEncode.Width, toEncode.Height)
                                End If
                                Dim copyright = CopyrightService.NormalizeText(copyrightText)
                                If copyright.Length > 0 Then
                                    If jxlExif Is Nothing Then
                                        jxlExif = CopyrightService.CreateTiffWithCopyright(copyright)
                                    Else
                                        ' Laesst sich der vorhandene Block nicht erweitern, bleiben die
                                        ' Aufnahmedaten stehen - sie gegen einen Block nur mit dem
                                        ' Hinweis zu tauschen, verloere mehr, als es bringt.
                                        Dim withCopyright = CopyrightService.SetCopyrightInTiff(jxlExif, copyright)
                                        If withCopyright IsNot Nothing Then
                                            jxlExif = withCopyright
                                        Else
                                            DiagnosticLogService.LogAlways("Save.Copyright", "JPEG XL: EXIF-Block nicht erweiterbar, Hinweis nicht gesetzt")
                                        End If
                                    End If
                                End If
                                Dim exifForBox = jxlExif
                                WriteFileAtomic(targetPath, Sub(fs) JxlEncodeService.Encode(toEncode, fs, quality, exifForBox, jxlXmp, storedOrientation))
                            Else
                                ' PNG ueber den gemeinsamen Kodierer: die Qualitaetszahl wirkt dort nicht,
                                ' die Packstufe der Ausgabe steht in PngEncoder.
                                ' Das SKImage braucht nur der Rest (WebP und so weiter): PNG und JPEG
                                ' gehen ueber die eigenen Kodierer, und FromBitmap kopiert das ganze
                                ' Bild, bei einem tiefen mit 8 Byte je Bildpunkt.
                                Dim ownEncoder = fileFormat = SKEncodedImageFormat.Png OrElse fileFormat = SKEncodedImageFormat.Jpeg
                                Using image = If(ownEncoder, Nothing, SKImage.FromBitmap(toEncode))
                                    Using data = If(fileFormat = SKEncodedImageFormat.Png,
                                                    PngEncoder.Encode(toEncode, PngPurpose.Export),
                                                    If(fileFormat = SKEncodedImageFormat.Jpeg,
                                                       JpegEncoder.Encode(toEncode, quality),
                                                       image.Encode(fileFormat, quality)))
                                        ' Atomar: erst daneben schreiben, dann darüberbewegen - ein
                                        ' abgebrochener Encode darf das Original nicht zerstören.
                                        ' Mit Aufnahmedaten kommen sie vorher im Speicher hinzu.
                                        WriteEncodedImage(sourcePath, targetPath, data, sourceMetadata, refresh)
                                    End Using
                                End Using
                            End If
                        Finally
                            If Not Object.ReferenceEquals(toEncode, processed) Then toEncode.Dispose()
                        End Try
                    End Using
                    ' Der Urheberrechtshinweis kommt NACH dem Kopieren der Metadaten: sonst
                    ' ueberschriebe der Hinweis aus der Quelle den gerade gesetzten wieder. Ein
                    ' leerer Text tut nichts - das ist die Regel der Stapelformulare, "leer heisst
                    ' dieses Feld nicht anfassen". In ein PDF und in ein Buendel geht er nicht, und ein
                    ' TIFF traegt ihn schon: TiffWriterService hat ihn in IFD0 geschrieben, und der Weg
                    ' hier legte fuer alles ausser JPEG eine Beistelldatei an.
                    If Not isPdf AndAlso Not isFpxTarget AndAlso Not isTiff AndAlso Not isJxl Then ApplyCopyright(targetPath, copyrightText)
                    ' Die Schalter "Uebernehmen" des Dialogs. Ohne sie (Speichern ueber das Original,
                    ' Ueberschreiben im Stapel, Wege ohne Dialog) wie vorher: mit den Aufnahmedaten
                    ' Stichwoerter und Beschreibung, sonst nichts, und nichts wird entfernt.
                    Dim parts = EffectiveMetadataParts(metadataParts, preserveMetadata)
                    ' Die Stichwoerter aus dem Katalog, ebenfalls NACH dem Kopieren der
                    ' Metadaten. Ob und wohin, sagt die Einstellung (ApplyCatalogKeywords).
                    If (parts And SavedMetadataParts.Keywords) <> 0 AndAlso Not isPdf AndAlso Not isFpxTarget Then ApplyCatalogKeywords(sourcePath, targetPath)
                    ' Was die Quelle in der Anwendung zeigt, aber nicht in ihrer Datei traegt, und
                    ' was abgewaehlt ist, heraus. Nur in eine NEUE Datei.
                    If Not isPdf AndAlso Not isFpxTarget Then
                        CarryShownMetadataIntoSavedFile(sourcePath, targetPath, copyrightText, parts,
                                                        removeUnselected:=metadataParts.HasValue AndAlso preserveMetadata)
                        SetDocumentPlace(placeSource, targetPath, metadataParts, preserveMetadata)
                    End If
                    Return True
                End Using
            Catch ex As Exception
                ' Ein False ohne jede Spur lässt den Editor beim Verlassen immer wieder nach
                ' dem Speichern fragen, obwohl der eigentliche Fehler (besonders gut sichtbar
                ' bei einer Objektverzerrung) längst passiert ist. Der aufrufende Editor kann
                ' den Vorgang dann sauber abbrechen; die Diagnose enthält die Ursache, ihre Art
                ' steht im SaveOutcome.
                DiagnosticLogService.LogException("ImageProcessor.Save", ex)
                outcome.NoteFailure(ex, sourcePath)
                Return False
            Finally
                ' Nach einer Ausgabe mit tiefem Bild: was ohne sein 8-Bit-Bild liegen blieb, weg.
                SweepDeepCompanions()
            End Try
        End Function

        ''' <summary>Packt ein unbearbeitetes JPEG verlustfrei nach JPEG XL um, statt es ueber die
        ''' Bildpunkte neu zu kodieren. Die Datei wird rund ein Fuenftel kleiner, keine Stufe geht
        ''' verloren, und das JPEG laesst sich Byte fuer Byte zurueckholen.
        '''
        ''' False heisst "nicht diesen Weg nehmen", und der Aufrufer schreibt wie gewohnt ueber
        ''' SaveImage. Das gilt, wenn:
        ''' - die Quelle kein JPEG oder das Ziel kein JPEG XL ist,
        ''' - die Aufnahmedaten NICHT uebernommen werden sollen, also EXIF im Dialog abgewaehlt ist
        '''   (umgepackt wandern sie zwingend mit). Gemeint ist der Schalter, NICHT der Inhalt: ein
        '''   JPEG ohne EXIF-Block wird genauso umgepackt, denn dabei geht nichts verloren, was der
        '''   Schalter schuetzen soll,
        ''' - ein Urheberhinweis gesetzt werden soll (er aenderte den EXIF-Block, und das JPEG liesse
        '''   sich nicht mehr bitgenau zurueckholen),
        ''' - libjxl dieses JPEG nicht umpacken kann (etwa CMYK).
        '''
        ''' Ein JPEG mit Rezept daneben (RawSidecarService.HasRecipeBeside) wird NICHT umgepackt: in
        ''' der Galerie ist es bearbeitet zu sehen, umgepackt kaeme das unbearbeitete Original heraus.
        ''' Dann gilt der gewoehnliche Weg, der das Rezept einrechnet.
        '''
        ''' DIE SCHALTER "UEBERNEHMEN" (<paramref name="metadataParts"/>) gelten auch hier. Umgepackt
        ''' werden die Segmente des JPEG unveraendert mit; deshalb laufen die Schalter vorher ueber
        ''' eine Kopie des JPEG (WithMetadataParts), mit demselben Schritt wie beim Speichern eines
        ''' JPEG, und erst die Kopie wird umgepackt. Die Bildpunkte bleiben dabei unangetastet;
        ''' zurueckholen laesst sich das JPEG mit genau den gewaehlten Angaben. Ohne die Schalter
        ''' (Nothing) wird die Quelle so umgepackt, wie sie ist.</summary>
        Public Shared Function TryTranscodeJpegToJxl(sourcePath As String, targetPath As String,
                                                     preserveMetadata As Boolean, copyrightText As String,
                                                     Optional metadataParts As SavedMetadataParts? = Nothing) As Boolean
            If Not IsJpegPath(sourcePath) OrElse Not JxlDecodeService.IsSupportedJxl(targetPath) Then Return False
            If Not preserveMetadata OrElse CopyrightService.NormalizeText(copyrightText).Length > 0 Then Return False
            If Not JxlEncodeService.CanTranscodeJpeg OrElse Not File.Exists(sourcePath) Then Return False
            If PathIdentity.AreSame(sourcePath, targetPath) Then Return False
            If RawSidecarService.MayHaveRecipeBeside(sourcePath) Then Return False
            ' Ein JPEG, dessen XMP einen angehaengten Film behauptet, wird nicht umgepackt: die
            ' Segmente gingen unveraendert mit, die neue Datei kuendigte also einen Film an, den sie
            ' so nicht traegt. Der gewoehnliche Weg kodiert neu und laesst die Felder weg.
            If MotionPhotoService.IsClaimed(sourcePath) Then Return False
            If Not JxlDecodeService.CanReplaceExisting(targetPath) Then Return False
            Try
                Dim jpeg = File.ReadAllBytes(sourcePath)
                If metadataParts.HasValue Then
                    jpeg = WithMetadataParts(sourcePath, jpeg, metadataParts.Value)
                    If jpeg Is Nothing Then Return False
                End If
                Using packed As New MemoryStream()
                    If Not JxlEncodeService.TryTranscodeJpeg(jpeg, packed) Then
                        DiagnosticLogService.LogAlways("ImageProcessor.Save",
                            $"JPEG nicht umpackbar, wird neu kodiert source={IO.Path.GetFileName(sourcePath)}")
                        Return False
                    End If
                    Using GpuShutdownService.BeginFile()
                        If Not GpuShutdownService.TryCommitFile() OrElse Not WriteAllBytesAtomic(targetPath, packed.ToArray()) Then Return False
                        KeywordFileWriter.CarryRecord(sourcePath, targetPath, written:=metadataParts.HasValue)
                        Return True
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.TryTranscodeJpegToJxl", ex)
                Return False
            End Try
        End Function

        ''' <summary>Die Bytes eines JPEG, nachdem die Schalter "Uebernehmen" darauf angewendet sind:
        ''' Stichwoerter aus dem Katalog (ApplyCatalogKeywords), dann CarryShownMetadataIntoSavedFile,
        ''' beides wie nach SaveImage. Gerechnet an einer Kopie im temporaeren Ordner, die danach
        ''' wieder verschwindet; die Quelle bleibt unberuehrt. Nothing, wenn das nicht ging - dann
        ''' wird nicht umgepackt, sondern neu kodiert.</summary>
        Private Shared Function WithMetadataParts(sourcePath As String, jpeg As Byte(), parts As SavedMetadataParts) As Byte()
            Dim folder = Path.Combine(Path.GetTempPath(), "FerrumPix", "transcode")
            Dim copy = Path.Combine(folder, $"{Guid.NewGuid():N}.jpg")
            Try
                Directory.CreateDirectory(folder)
                File.WriteAllBytes(copy, jpeg)
                If (parts And SavedMetadataParts.Keywords) <> 0 Then
                    KeywordFileWriter.AdoptBeforeSave(sourcePath, copy)
                    ApplyCatalogKeywords(sourcePath, copy, noteTarget:=False)
                End If
                CarryShownMetadataIntoSavedFile(sourcePath, copy, "", parts, removeUnselected:=True)
                Return File.ReadAllBytes(copy)
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.WithMetadataParts", ex)
                Return Nothing
            Finally
                Try
                    If File.Exists(copy) Then File.Delete(copy)
                Catch
                End Try
                ExifService.Invalidate(copy)
            End Try
        End Function

        ''' <summary>Weißer Untergrund für Formate ohne Alphakanal (JPEG). Liefert das Original
        ''' zurück, wenn nichts zu tun ist; sonst ein NEUES Bitmap (Aufrufer disposed es).</summary>
        Private Shared Function FlattenAlphaToWhite(source As SKBitmap) As SKBitmap
            If source Is Nothing Then Return source
            Dim flattened = New SKBitmap(source.Width, source.Height, source.ColorType, SKAlphaType.Premul)
            Using canvas = New SKCanvas(flattened)
                canvas.Clear(SKColors.White)
                canvas.DrawBitmap(source, 0, 0)
            End Using
            Return flattened
        End Function

        ''' <summary>Was <see cref="ApplyPixelEdits"/> mit dem Bild getan hat.</summary>
        Private NotInheritable Class PixelEdits
            ''' Das Bild danach; gehoert dem Aufrufer.
            Public Property Bitmap As SKBitmap
            ''' Neu aus der RAW entwickelt, weil das Entrauschen in der RAW-Stufe lief: das Bild, wie es
            ''' dort herauskam. Nur zum Vergleichen, es kann schon freigegeben sein.
            Public Property FromRaw As SKBitmap
            ''' Das Bild nach den nachgezogenen Vorgaengen, wenn davor das der RAW-Stufe stand.
            Public Property EditedFromRaw As SKBitmap
            ''' Das Rezept mit dem Entrauschen, das der Auftrag in die RAW-Stufe gebracht hat.
            Public Property DenoiseRecipe As ImageAdjustments
            ''' Nicht weitermachen: der Grund steht im SaveOutcome.
            Public Property Stopped As Boolean
        End Class

        ''' <summary>Vermerkte Vorgaenge und das Entrauschen aus dem Stapel auf ein eben entwickeltes Bild,
        ''' vor der Reglerkette. EIN WEG fuer eine Datei und fuer die Basis eines Projektbuendels.
        '''
        ''' ENTRAUSCHEN, je nach Datei auf einem von zwei Wegen:
        '''
        ''' - Eine RAW, die TreeNet kann (DenoiseModelService.UsesRawStage): der Auftrag geht in eine
        '''   Kopie des Rezepts (RawModelDenoise), das Modell laeuft, und das Bild wird aus den
        '''   entrauschten linearen Daten neu umgesetzt. Die Automatik misst dafuer am eben
        '''   entwickelten, noch verrauschten Bild. Traegt das Rezept schon ein Entrauschen, gilt
        '''   dessen Staerke. Das steht VOR den vermerkten Vorgaengen: die Neuentwicklung verwuerfe sie.
        ''' - Alles andere: das Bildmodell am Bild nach den vermerkten Vorgaengen. Steckt ein vermerktes
        '''   Entrauschen schon in den Pixeln, laesst die FESTE Staerke das Bild aus; die Automatik
        '''   misst ein entrauschtes Bild ohnehin als sauber.</summary>
        ''' <param name="developed">Geht an diese Funktion ueber; zurueck kommt PixelEdits.Bitmap.</param>
        ''' <param name="stopAfterPending">Gefragt nach den vermerkten Vorgaengen: True heisst, das Ergebnis
        ''' wuerde verworfen, das Entrauschen am Bild lohnt nicht mehr.</param>
        Private Shared Function ApplyPixelEdits(developed As SKBitmap, sourcePath As String, adj As ImageAdjustments,
                                                denoise As DenoiseModelService.DenoiseRequest, applyPendingBaked As Boolean,
                                                developRaw As Boolean, cancel As Threading.CancellationToken,
                                                outcome As SaveOutcome, stopAfterPending As Func(Of Boolean)) As PixelEdits
            Dim edits As New PixelEdits() With {.Bitmap = developed}
            Dim sourceName = IO.Path.GetFileName(sourcePath)
            Dim inRawStage = denoise IsNot Nothing AndAlso DenoiseModelService.UsesRawStage(sourcePath)
            If inRawStage Then
                DenoiseInRawStage(edits, sourcePath, sourceName, adj, denoise, applyPendingBaked, developRaw, cancel, outcome)
                If edits.Stopped OrElse cancel.IsCancellationRequested Then Return edits
            End If

            ' Ob ein vermerktes Entrauschen am Bild dabei WIRKLICH nachgezogen wurde: fehlt das
            ' Bildmodell, kommt das Nachziehen ohne Entrauschen zurueck.
            Dim pendingDenoiseApplied = False
            If applyPendingBaked Then
                Dim reapplied = ApplyPendingBakedOperations(edits.Bitmap, adj, cancel, outcome)
                If reapplied IsNot Nothing Then
                    edits.EditedFromRaw = reapplied
                    edits.Bitmap.Dispose()
                    edits.Bitmap = reapplied
                    pendingDenoiseApplied = HasRunnableDenoiseOperation(adj)
                End If
                If stopAfterPending IsNot Nothing AndAlso stopAfterPending() Then
                    edits.Stopped = True
                    Return edits
                End If
            End If

            If denoise IsNot Nothing AndAlso Not inRawStage Then
                If Not denoise.Automatic AndAlso HasDenoiseOperation(adj) AndAlso (adj.BakedOperationsApplied OrElse pendingDenoiseApplied) Then
                    DiagnosticLogService.LogAlways("Entrauschen", $"{sourceName}: schon im Editor entrauscht - ausgelassen")
                Else
                    Dim failed = False
                    Dim cleaned = DenoiseModelService.ApplyImageRequest(edits.Bitmap, denoise, sourceName, cancel, failed)
                    If failed Then outcome.DenoiseFailed = True
                    If cleaned IsNot Nothing Then
                        edits.Bitmap.Dispose()
                        edits.Bitmap = cleaned
                    End If
                End If
            End If
            Return edits
        End Function

        ''' <summary>Das Entrauschen aus dem Stapel in der RAW-Stufe, siehe <see cref="ApplyPixelEdits"/>.</summary>
        Private Shared Sub DenoiseInRawStage(edits As PixelEdits, sourcePath As String, sourceName As String, adj As ImageAdjustments,
                                             denoise As DenoiseModelService.DenoiseRequest, applyPendingBaked As Boolean,
                                             developRaw As Boolean, cancel As Threading.CancellationToken, outcome As SaveOutcome)
            If adj IsNot Nothing AndAlso adj.RawModelDenoise Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{sourceName}: Rezept traegt schon ein Entrauschen - es gilt")
                ' Ohne Zustimmung zu den vermerkten Vorgaengen lief dessen Modell noch nicht. Der
                ' Auftrag verlangt aber ein Entrauschen: dann rechnet es hier.
                If applyPendingBaked OrElse outcome.DenoiseFailed OrElse RawDecodeService.HasModelDenoised(sourcePath, adj.ModelDenoiseMethod()) Then Return
                If PrepareRecipeModelDenoise(sourcePath, adj, cancel) Then
                    RedevelopInto(edits, sourcePath, adj, developRaw)
                ElseIf Not cancel.IsCancellationRequested Then
                    outcome.DenoiseFailed = True
                End If
                Return
            End If
            If RawDecodeService.OwnLinearDngDenoised(sourcePath) Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{sourceName}: lineare DNG mit eingerechnetem Entrauschen - ausgelassen")
                Return
            End If
            ' Ein vermerktes Entrauschen am Bild, das in den Pixeln steckt oder gleich nachgezogen
            ' wird. Bei einer CHDK-DNG kann es neben der RAW-Stufe stehen (aus der Zeit, als sie am
            ' fertigen Bild entrauscht wurde, DenoiseModelService.MigrateLegacyRecipe); ein zweites
            ' Entrauschen in der RAW-Stufe waere doppelt.
            If HasDenoiseOperation(adj) AndAlso (adj.BakedOperationsApplied OrElse (applyPendingBaked AndAlso HasRunnableDenoiseOperation(adj))) Then
                DiagnosticLogService.LogAlways("Entrauschen", $"{sourceName}: schon am fertigen Bild entrauscht - ausgelassen")
                Return
            End If
            If developRaw AndAlso Not cancel.IsCancellationRequested AndAlso Not RawDecodeService.WarmRawCache(sourcePath) Then
                ' Die RAW liess sich nicht entwickeln, das Bild ist die eingebettete Vorschau. Das
                ' Entrauschen braucht die Sensordaten: lieber keine Datei als still eine ohne.
                outcome.NoteRefusal($"refused: Entrauschen verlangt, die RAW laesst sich aber nicht entwickeln source={sourceName}")
                edits.Stopped = True
                Return
            End If
            Dim method = ImageAdjustments.ModelDenoiseMethodForNewRecipe(sourcePath)
            Dim strength = DenoiseModelService.StrengthForRequest(edits.Bitmap, denoise, sourceName, rawStage:=True, method:=method)
            If Not strength.HasValue Then Return
            ' Ohne Rezept die Fassung, in der eben entwickelt wurde (ohne Wahl: die aktuelle);
            ' ein leeres Rezept truege 0 und entwickelte eine Telefon-DNG auf dem alten Weg.
            Dim withDenoise = If(adj, New ImageAdjustments() With {
                .ChdkDevelopmentVersion = ImageAdjustments.ChdkDevelopmentVersionForNewRecipe(sourcePath),
                .CameraVignettingVersion = ImageAdjustments.CameraVignettingVersionForNewRecipe(sourcePath)}).Clone()
            withDenoise.EnableModelDenoise(CSng(strength.Value), method)
            If RawDecodeService.PrepareModelDenoise(sourcePath, cancel, withDenoise.ModelDenoiseMethod()) Then
                ' Fuer den Aufrufer, der das Entrauschen ins Rezept der Quelle uebernimmt
                ' (DenoiseRequest.NoteInRecipe): genau die Werte, mit denen eben gerechnet wird, die
                ' Staerke so gerundet wie im Rezept.
                outcome.ModelDenoiseStrength = CDbl(withDenoise.RawModelDenoiseStrength)
                outcome.ModelDenoiseMethod = withDenoise.ModelDenoiseMethod()
                edits.DenoiseRecipe = withDenoise
                If Not RedevelopInto(edits, sourcePath, withDenoise, developRaw) Then outcome.DenoiseFailed = True
            ElseIf Not cancel.IsCancellationRequested Then
                outcome.DenoiseFailed = True
            End If
        End Sub

        ''' <summary>Das Bild mit dem Ergebnis des Modells neu aus der RAW entwickeln. Dieselbe Belichtung in der
        ''' RAW-Stufe wie davor, das Rezept fuer die Kette bleibt also gueltig. False: das bisherige Bild bleibt.</summary>
        Private Shared Function RedevelopInto(edits As PixelEdits, sourcePath As String, adj As ImageAdjustments, developRaw As Boolean) As Boolean
            Dim ignoredAdj As ImageAdjustments = Nothing
            Dim redeveloped = DecodeForRender(sourcePath, adj, ignoredAdj, developRaw)
            If redeveloped Is Nothing Then Return False
            edits.Bitmap.Dispose()
            edits.Bitmap = redeveloped
            edits.FromRaw = redeveloped
            Return True
        End Function

        Private Shared Function HasDenoiseOperation(adj As ImageAdjustments) As Boolean
            Return adj IsNot Nothing AndAlso adj.BakedOperations IsNot Nothing AndAlso adj.BakedOperations.Any(Function(o) IsDenoiseOperation(o))
        End Function

        ''' <summary>Fehlt einem Projektbuendel als Quelle oder Ziel das Entrauschen, das der Stapel
        ''' verlangt? Nein, wenn das Bild es schon traegt (als Quelle in den Pixeln, als Ziel im
        ''' Rezept, das mit ins Buendel geht) oder die Automatik es fuer unnoetig haelt.</summary>
        Private Shared Function BundleMissesDenoise(developed As SKBitmap, request As DenoiseModelService.DenoiseRequest,
                                                    sourcePath As String, adj As ImageAdjustments,
                                                    isFpxSource As Boolean, fpxDenoised As Boolean) As Boolean
            Dim sourceName = IO.Path.GetFileName(sourcePath)
            If isFpxSource Then
                Return Not fpxDenoised AndAlso DenoiseModelService.StrengthForRequest(developed, request, sourceName).HasValue
            End If
            If adj IsNot Nothing AndAlso (adj.RawModelDenoise OrElse HasDenoiseOperation(adj)) Then Return False
            If RawDecodeService.OwnLinearDngDenoised(sourcePath) Then Return False
            Dim rawStage = DenoiseModelService.UsesRawStage(sourcePath)
            Dim method As RawDenoiseMethod = Nothing
            If rawStage Then method = ImageAdjustments.ModelDenoiseMethodForNewRecipe(sourcePath)
            Return DenoiseModelService.StrengthForRequest(developed, request, sourceName, rawStage:=rawStage, method:=method).HasValue
        End Function

        ''' <summary>Rendert ein .fpx-Bündel in voller Basisauflösung. Der Aufrufer übernimmt das SKBitmap.
        '''
        ''' OHNE EINGEBACKENES ARBEITSBILD entsteht das Bild wie das der Basisdatei selbst: ein
        ''' Entrauschen mit Modell und die vermerkten Vorgaenge nur mit
        ''' <paramref name="applyPendingBaked"/>, der Auftrag <paramref name="denoise"/> des Stapels
        ''' ueber denselben <see cref="ApplyPixelEdits"/>, und zwar vor Reglern, Ebenen und Texten. MIT Arbeitsbild
        ''' steckt alles schon darin, ausser was der Editor dort als offen vermerkt hat (vertagt oder
        ''' ausgefallen): das zieht nur er nach, hier gilt es als ausgefallen (SaveOutcome.EditsFailed).
        '''
        ''' Der Auftrag gilt nur bei einer RAW als Basis; bei jeder anderen meldet ihn der Speicherweg als
        ''' nicht erfuellt.</summary>
        ''' <param name="denoised">Kommt zurueck: der Auftrag des Stapels ist abgehandelt, oder das
        ''' Entrauschen des Projekts steckte schon in den Pixeln.</param>
        Private Shared Function RenderFpxFullResolution(fpxPath As String, Optional applyPendingBaked As Boolean = False,
                                                        Optional denoise As DenoiseModelService.DenoiseRequest = Nothing,
                                                        Optional cancel As Threading.CancellationToken = Nothing,
                                                        Optional outcome As SaveOutcome = Nothing,
                                                        Optional ByRef denoised As Boolean = False) As SKBitmap
            denoised = False
            outcome = If(outcome, New SaveOutcome())
            Dim loaded = FpxService.Load(fpxPath)
            If loaded Is Nothing OrElse String.IsNullOrWhiteSpace(loaded.BaseImagePath) OrElse Not File.Exists(loaded.BaseImagePath) Then Return Nothing
            Try
                ' Gebackenes Arbeitsbild (voll aufgelöstes retouch.png) als Pipeline-Eingang -
                ' Pinsel-/Radiererstriche stehen seit Stufe D NUR noch dort, nicht mehr im Rezept.
                ' Ob es zur Basis passt, hat FpxService.Load entschieden (StageFitsBase).
                Dim inputPath = loaded.BaseImagePath
                Dim fromStage = False
                If Not String.IsNullOrWhiteSpace(loaded.RetouchStagePath) AndAlso File.Exists(loaded.RetouchStagePath) Then
                    inputPath = loaded.RetouchStagePath
                    fromStage = True
                End If
                ' Das eingebackene Arbeitsbild traegt die Belichtung, die beim Speichern darin stak
                ' (WorkingImageExposure); die Basis wird frisch entwickelt, mit der Belichtung in
                ' der RAW-Stufe.
                Dim recipe = If(loaded.Adjustments, New ImageAdjustments())
                denoised = fromStage AndAlso
                           (recipe.RawModelDenoise OrElse RawDecodeService.OwnLinearDngDenoised(loaded.BaseImagePath) OrElse
                            (HasDenoiseOperation(recipe) AndAlso
                             (recipe.BakedOperationsApplied OrElse
                              recipe.BakedOperations.Any(Function(o) IsDenoiseOperation(o) AndAlso o.InWorkingImage))))
                Dim renderAdj = recipe
                Dim baseBitmap As SKBitmap
                If fromStage Then
                    If HasPendingBakedOperations(recipe) Then outcome.EditsFailed = True
                    baseBitmap = DecodeForAdjustments(inputPath, recipe)
                    ' Das Arbeitsbild ist aus dem Basisbild entwickelt; kam das durch die RAW-Stufe,
                    ' traegt auch das Arbeitsbild deren Knie (ImageAdjustments.SourceFromRawStage).
                    Dim fromRawStage = SourceDevelopsThroughRawStage(loaded.BaseImagePath, LensChoiceFrom(recipe))
                    If recipe.WorkingImageExposure <> 0.0F OrElse fromRawStage Then
                        renderAdj = recipe.Clone()
                        renderAdj.ExposureInSource = recipe.WorkingImageExposure
                        renderAdj.SourceFromRawStage = fromRawStage
                        If fromRawStage Then renderAdj.StartExposureInSource = ImageAdjustments.StartExposurePoints(loaded.BaseImagePath, recipe.ChdkDevelopmentVersion)
                        ' Die Farbtabellen des Kameraprofils brauchen die Datei, aus der das Bild kam.
                        If fromRawStage AndAlso If(recipe.EffectiveProfileTableOrder(), 0) >= 1 Then renderAdj.CameraProfileSourcePath = loaded.BaseImagePath
                        ' Der Drehpunkt des Kontrasts gehoert der RAW-Datei im Buendel, nicht dem
                        ' Arbeitsbild; gebraucht nur in Fassung 1 mit Kontrast.
                        If fromRawStage AndAlso recipe.ContrastPivotVersion >= 1 AndAlso recipe.ContrastPivotMatters() Then
                            renderAdj.ContrastPivotInSource = RawDecodeService.EnsureContrastPivot(loaded.BaseImagePath)
                        End If
                    End If
                    ' Das Arbeitsbild traegt die eingebackene Retusche; das Ursprungsbild einer
                    ' Protokollebene ist das Basisbild daneben im Buendel, ohne Belichtung.
                    If baseBitmap IsNot Nothing AndAlso HasVisibleRestoreLayer(recipe) Then
                        RegisterRestoreOrigin(baseBitmap, DecodeRestoreOrigin(loaded.BaseImagePath, recipe))
                    End If
                Else
                    If applyPendingBaked AndAlso Not PrepareRecipeModelDenoise(inputPath, recipe, cancel) AndAlso
                       Not cancel.IsCancellationRequested Then outcome.DenoiseFailed = True
                    baseBitmap = DecodeForRender(inputPath, recipe, renderAdj)
                    If baseBitmap IsNot Nothing Then
                        Dim request = If(RawPreviewService.IsSupportedRaw(inputPath), denoise, Nothing)
                        Dim edits = ApplyPixelEdits(baseBitmap, inputPath, recipe, request, applyPendingBaked, True, cancel, outcome, Nothing)
                        baseBitmap = edits.Bitmap
                        denoised = request IsNot Nothing OrElse (applyPendingBaked AndAlso HasRunnableDenoiseOperation(recipe))
                        ' Das Rezept des Projekts bleibt, wie es ist: der Vermerk des Auftrags gehoert
                        ' neben eine RAW, nicht zu einem Buendel.
                        outcome.ModelDenoiseStrength = Nothing
                        If edits.Stopped OrElse cancel.IsCancellationRequested Then
                            baseBitmap?.Dispose()
                            Return Nothing
                        End If
                    End If
                End If
                Using baseBitmap
                    If baseBitmap Is Nothing Then Return Nothing
                    ' Vollrenderer, Viewer und Export verwenden dieselbe geteilte Szenen-Komposition
                    ' wie der Editor. Besonders OwnWarp plus Drehung darf nicht durch den alten,
                    ' rein gebackenen Objektweg in einer anderen Reihenfolge gezeichnet werden.
                    Return RenderSceneFullResolution(baseBitmap, renderAdj)
                End Using
            Finally
                If Not String.IsNullOrWhiteSpace(loaded.TempDir) Then
                    Try : Directory.Delete(loaded.TempDir, True) : Catch : End Try
                End If
            End Try
        End Function

        Public Shared Function RenderFpxFullResolutionBitmap(fpxPath As String) As Bitmap
            Using rendered = RenderFpxFullResolution(fpxPath)
                If rendered Is Nothing Then Return Nothing
                Return ToAvaloniaBitmap(rendered)
            End Using
        End Function

        ''' <summary>Nach dem Speichern in eine NEUE Datei: die Angaben, die die Quelle in Infopanel und
        ''' Katalog zeigt, in die Zieldatei. Was in der Quelldatei selbst steht, reist schon mit den
        ''' kopierten Segmenten; was DANEBEN steht, kaeme ohne diesen Schritt nie an. Das ist bei
        ''' einer RAW fast alles: der in der Anwendung gesetzte Aufnahmeort, Titel und Copyright in
        ''' der XMP-Beistelldatei, Werte aus dem Katalog des Referenzprogramms in der .fpxmp.
        '''
        ''' GEZEIGT HEISST: ueber ExifService.ReadExif und ExtractSearchFields, also nach genau der
        ''' Rangfolge, nach der Infopanel und Katalog entscheiden. Eine zweite Regel hier hiesse, dass
        ''' das exportierte Bild etwas anderes traegt, als die Anwendung an der Quelle zeigt.
        '''
        ''' ERST HERAUS, DANN HINEIN. Abgewaehlte Angaben werden aus dem JPEG entfernt (ueber
        ''' CatalogMetadataService.RemoveFromFile, denselben Weg wie "Metadaten entfernen"; in PNG,
        ''' WebP, TIFF und JPEG XL hat SaveImage sie schon vor dem Schreiben weggelassen, siehe
        ''' ImageProcessorUnselectedMetadata.vb), aber nur
        ''' mit <paramref name="removeUnselected"/>: der Dialog hat ausdruecklich gewaehlt, und die
        ''' Aufnahmedaten wurden kopiert (sonst steht ohnehin nichts von der Quelle darin).
        ''' Ein Copyright aus dem Dialog bleibt stehen, auch wenn der Schalter aus ist: dort hat es
        ''' jemand ausdruecklich eingetragen. Unter derselben Bedingung gehen Sterne, Etikett und
        ''' Markierung heraus, die der Anwender weggenommen hat (<see cref="DeliberatelyRemovedFields"/>),
        ''' und einzelne entfernte Stichwoerter (<see cref="RemoveWordsFromSavedFile"/>).
        '''
        ''' Dann je gewaehlter Angabe:
        ''' - Beschreibende Felder in JPEG, PNG und WebP, nur Felder mit Wert, die im Ziel noch anders
        '''   stehen; ein Feld, das der Anwender an der Quelle geleert hat, geht heraus.
        ''' - Bewertung, Etikett und Markierung aus dem Katalog in JPEG, PNG und WebP, nur mit Wert.
        ''' - Copyright nur ins JPEG und nur, wenn der Dialog keinen eigenen Hinweis vorgibt (der
        '''   steht dann schon drin, ApplyCopyright).
        ''' - Aufnahmeort nur ins JPEG und nur, wenn das Ziel keinen traegt: trug die Quelldatei
        '''   einen, ist er mitgekommen, korrigiert oder geloescht, wie die Beistelldatei es sagt
        '''   (ExifService.ReadSidecarPlace).
        ''' Die Stichwoerter macht ApplyCatalogKeywords davor.
        '''
        ''' FEHLT: In TIFF und JPEG XL wird nichts ergaenzt, was nur neben der Quelle steht, in PNG
        ''' und WebP weder Copyright noch Aufnahmeort.
        '''
        ''' Legt nie eine Beistelldatei neben dem Ziel an. Ein Fehlschlag laesst das Speichern nicht
        ''' scheitern, das Bild steht dann schon auf der Platte.</summary>
        Friend Shared Sub CarryShownMetadataIntoSavedFile(sourcePath As String, targetPath As String, dialogCopyright As String,
                                                          parts As SavedMetadataParts, removeUnselected As Boolean)
            Try
                If String.IsNullOrWhiteSpace(sourcePath) OrElse String.IsNullOrWhiteSpace(targetPath) Then Return
                If PathIdentity.AreSame(sourcePath, targetPath) Then Return
                If LibraryService.IsServerPseudoPath(sourcePath) OrElse Not File.Exists(targetPath) Then Return
                Dim hasDialogCopyright = CopyrightService.NormalizeText(dialogCopyright).Length > 0

                If removeUnselected Then
                    Dim removal = UnselectedFields(parts) Or DeliberatelyRemovedFields(sourcePath, parts)
                    If hasDialogCopyright Then removal = removal And Not MetadataRemovalFields.Copyright
                    If removal <> MetadataRemovalFields.None AndAlso Not CatalogMetadataService.RemoveFromFile(targetPath, removal) Then
                        DiagnosticLogService.LogAlways("Save.RemoveMetadata", "nicht vollstaendig entfernt: " & targetPath)
                    End If
                    RemoveWordsFromSavedFile(targetPath, RemovedKeywordsOf(sourcePath, parts))
                End If

                Dim carried = parts And (SavedMetadataParts.Rating Or SavedMetadataParts.ColorLabel Or SavedMetadataParts.PickState Or
                                         SavedMetadataParts.Description Or
                                         SavedMetadataParts.Copyright Or SavedMetadataParts.Place)
                If carried = SavedMetadataParts.None Then Return
                Dim shown = ExifService.ReadExif(sourcePath)
                If shown Is Nothing Then Return
                ' Das Ziel EINMAL vor allen Schreibschritten lesen: jeder fasst einen anderen Teil an.
                ExifService.Invalidate(targetPath)
                Dim target = ExifService.ReadExif(targetPath)

                If (parts And SavedMetadataParts.Description) <> 0 Then
                    ImageDescriptionService.CarryDescriptionIntoSavedFile(
                        shown.Description,
                        If(target Is Nothing, Nothing, ImageDescriptionService.FromEmbeddedTags(target)),
                        targetPath)
                End If

                CarryCatalogMarks(sourcePath, targetPath, parts)

                If Not GeotagService.IsJpegPath(targetPath) Then Return

                Dim copyright = CopyrightService.NormalizeText(shown.Copyright)
                If (parts And SavedMetadataParts.Copyright) <> 0 AndAlso Not hasDialogCopyright AndAlso copyright.Length > 0 AndAlso
                   copyright <> CopyrightService.NormalizeText(If(target?.Copyright, "")) Then
                    Dim written = CopyrightService.WriteCopyright(targetPath, copyright, createSidecarIfMissing:=False)
                    If Not written.Success Then DiagnosticLogService.LogAlways("Save.CarryCopyright", "nicht gesetzt: " & written.FailureReason)
                End If

                If (parts And SavedMetadataParts.Place) <> 0 Then
                    Dim fields = ExifService.ExtractSearchFields(shown, sourcePath)
                    If fields.GpsLatitude.HasValue AndAlso fields.GpsLongitude.HasValue AndAlso
                       String.IsNullOrWhiteSpace(If(target?.GPS, "")) Then
                        Dim written = GeotagService.WriteCoordinates(targetPath, fields.GpsLatitude.Value, fields.GpsLongitude.Value,
                                                                     shown.SidecarAltitude, createSidecarIfMissing:=False)
                        If Not written.Success Then DiagnosticLogService.LogAlways("Save.CarryPlace", "nicht gesetzt: " & written.FailureReason)
                    End If
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.CarryMetadata", ex)
            End Try
        End Sub

        ''' <summary>Bewertung, Etikett und Markierung, wie der Katalog sie fuer die Quelle fuehrt, in das XMP der
        ''' Zieldatei. Nur mit Wert: eine Bewertung 0 im Katalog raeumt hier nichts, das tut davor
        ''' <see cref="DeliberatelyRemovedFields"/> fuer bewusst weggenommene. Nur in Formate
        ''' mit eigenem XMP-Weg (JPEG, PNG, WebP), nie in eine neue Beistelldatei.</summary>
        Private Shared Sub CarryCatalogMarks(sourcePath As String, targetPath As String, parts As SavedMetadataParts)
            If Not CanWriteKeywordsInto(targetPath) Then Return
            Dim values = CatalogMetadataService.ReadCatalog(sourcePath)
            Dim fields = CatalogField.None
            If (parts And SavedMetadataParts.Rating) <> 0 AndAlso values.Rating <> 0 Then fields = fields Or CatalogField.Rating
            If (parts And SavedMetadataParts.ColorLabel) <> 0 AndAlso XmpSidecarService.LabelToXmpWord(values.ColorLabel).Length > 0 Then
                fields = fields Or CatalogField.ColorLabel
            End If
            If (parts And SavedMetadataParts.PickState) <> 0 AndAlso values.PickState <> 0 Then fields = fields Or CatalogField.PickState
            If fields = CatalogField.None Then Return
            If EditXmpInFile(targetPath, createPacket:=True,
                             edit:=Function(descriptions, target) CatalogMetadataService.ApplyToXmp(descriptions, target, values, fields),
                             iptcReplacements:=Nothing) Then
                ExifService.Invalidate(targetPath)
            End If
        End Sub

        ''' <summary>Setzt den Urheberrechtshinweis an die eben geschriebene Datei. Ein leerer Text
        ''' laesst sie unangetastet - so ist das Feld in den Stapelformularen gemeint.
        '''
        ''' Ein Fehlschlag darf das Speichern NICHT scheitern lassen: das Bild steht dann bereits auf
        ''' der Platte, und eine Rueckmeldung "nicht gespeichert" waere schlicht falsch. Er wandert
        ''' ins Diagnoselog.</summary>
        Private Shared Sub ApplyCopyright(targetPath As String, copyrightText As String)
            If String.IsNullOrWhiteSpace(copyrightText) Then Return
            Try
                Dim result = CopyrightService.WriteCopyright(targetPath, copyrightText)
                If Not result.Success Then
                    DiagnosticLogService.LogAlways("Save.Copyright", "nicht gesetzt: " & result.FailureReason)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Save.Copyright", ex)
            End Try
        End Sub

        ''' <summary>Was aus der QUELLE fuer die Uebernahme gebraucht wird, in der Form, die zum
        ''' Zielformat passt. Immer nur eins der drei Felder ist gefuellt.</summary>
        Private NotInheritable Class SourceMetadata
            Public JpegSegments As List(Of Byte()) = Nothing
            Public PngChunks As List(Of Byte()) = Nothing
            Public WebpChunks As List(Of WebpChunk) = Nothing

            Public ReadOnly Property IsEmpty As Boolean
                Get
                    Return (JpegSegments Is Nothing OrElse JpegSegments.Count = 0) AndAlso
                           (PngChunks Is Nothing OrElse PngChunks.Count = 0) AndAlso
                           (WebpChunks Is Nothing OrElse WebpChunks.Count = 0)
                End Get
            End Property
        End Class

        ''' <summary>Die Aufnahmedaten der Quelle einlesen. VOR dem Schreiben, und das ist der ganze
        ''' Grund fuer die Zweiteilung.
        '''
        ''' Beim Speichern UEBER das Original - der normale Weg des Editors bei JPEG, PNG und WEBP -
        ''' sind Quelle und Ziel dieselbe Datei. Wer erst schreibt und danach aus der Quelle liest,
        ''' liest aus der gerade frisch kodierten Datei: sie traegt keine Segmente, die Uebernahme
        ''' fand nichts und kehrte still zurueck. JEDES Speichern in place verlor damit EXIF, XMP und
        ''' IPTC, obwohl die Uebernahme eingeschaltet war (Befund aus der Beta, an 0.9.40-7). Bei
        ''' "Speichern unter" in eine andere Datei war es nie ein Problem.
        '''
        ''' EINGELESEN WIRD IN DEN SPEICHER, nicht in eine Kopie der Quelldatei. Es geht um ein paar
        ''' Kilobyte; eine Sicherungskopie haette bei einem 50-MB-Foto 50 MB kopiert, bei jedem
        ''' Speichern. Welche Form gebraucht wird, entscheidet das ZIELformat - deshalb steht der
        ''' Zielpfad hier schon dabei, obwohl noch nichts geschrieben ist.
        '''
        ''' EIN LESEFEHLER BRICHT DAS SPEICHERN AB, er wird nicht geschluckt. Frueher kam dann Nothing
        ''' zurueck, und es wurde ohne Aufnahmedaten geschrieben: beim Speichern ueber das Original
        ''' war der alte Block weg, und SaveImage meldete Erfolg. Gefragt wird das VORHER und
        ''' getrennt, in ProbeMetadataSource; zu diesem Zeitpunkt ist noch nichts geschrieben. Beim
        ''' Speichern ueber das Original liest SaveImage die Quelle zudem vorher ganz in eine lokale
        ''' Momentaufnahme (SnapshotMetadataSource), und hier wird nur noch diese zerlegt: ein
        ''' Lesefehler NACH der Vorfrage bricht so ebenfalls ab.
        '''
        ''' JEDER FEHLER HIER DRIN IST DAGEGEN EIN ZERLEGEFEHLER. Laesst sich der Block einer
        ''' eigenwillig gebauten Datei nicht zerlegen, koennte er ohnehin nicht mitgenommen werden;
        ''' brache das Speichern dann ab, liesse sich die Datei gar nicht mehr speichern. Sie wird
        ''' ohne Aufnahmedaten geschrieben, und das Protokoll haelt es fest. Nach Ausnahmetyp
        ''' trennen geht NICHT: der Metadatenleser meldet einen Versatz hinter dem Dateiende
        ''' (BufferBoundsException, EndOfStreamException) als IOException, und eine RAW, HEIC oder
        ''' TIFF mit verbogenem Versatz liess sich dann gar nicht mehr exportieren.</summary>
        Private Shared Function ReadSourceMetadata(sourcePath As String, targetPath As String, place As SidecarPlace) As SourceMetadata
            If String.IsNullOrWhiteSpace(sourcePath) OrElse String.IsNullOrWhiteSpace(targetPath) Then Return Nothing
            Try
                Select Case IO.Path.GetExtension(targetPath).ToLowerInvariant()
                    Case ".jpg", ".jpeg"
                        Return New SourceMetadata With {.JpegSegments = ReadJpegSourceSegments(sourcePath, place)}
                    Case ".png"
                        Return New SourceMetadata With {.PngChunks = ReadPngSourceChunks(sourcePath, place)}
                    Case ".webp"
                        Return New SourceMetadata With {.WebpChunks = ReadWebpSourceChunks(sourcePath, place)}
                End Select
            Catch ex As Exception
                DiagnosticLogService.LogException("ImageProcessor.ReadSourceMetadata", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Kann eine Datei dieser Endung an Ort und Stelle neu geschrieben werden? Nur, was
        ''' SaveImage selbst als Ziel kodiert und was ein Bild ist: JPEG, PNG, WebP. TIFF und JPEG XL
        ''' entstehen nur als neue Datei (CanEncodeToTargetExtension).</summary>
        Private Shared Function IsRewritableInPlace(sourcePath As String) As Boolean
            Select Case IO.Path.GetExtension(If(sourcePath, "")).ToLowerInvariant()
                Case ".jpg", ".jpeg", ".png", ".webp"
                    Return True
                Case Else
                    Return False
            End Select
        End Function

        ''' <summary>Darf eine fertig geschriebene Nachbardatei ueber diese Datei gelegt werden? Die
        ''' Frage des Wegs "neue Datei, dann ueber das Original" (Stapel mit Ueberschreiben, Drehen im
        ''' Betrachter), bevor er das Original ersetzt. SaveImage selbst sieht dort nur die
        ''' Nachbardatei als Ziel und kann das Original nicht schuetzen.
        '''
        ''' Ja nur fuer das, was SaveImage an Ort und Stelle schreiben darf (<see cref="IsRewritableInPlace"/>:
        ''' JPEG, PNG, WebP), und nie fuer die Arbeitskopie eines Serverbildes (Immich, Nextcloud): was
        ''' dort landet, geht nicht zum Server und ist beim naechsten Aufraeumen fort. Die Serverwege,
        ''' die das Ergebnis wirklich hochladen, legen es nicht ueber die Arbeitskopie und fragen hier
        ''' deshalb nicht.
        '''
        ''' Und nie fuer ein JPEG mit angehaengtem Film oder Gain Map
        ''' (JpegAttachmentService.LosesAttachment): die Nachbardatei traegt nur das neu kodierte
        ''' Bild, was dahinter haengt, waere nach dem Darueberlegen fort. Die Bearbeitung so einer Datei geht ins Rezept daneben
        ''' (RawSidecarService.SavesRecipeBeside); ein Stapel, der Bildpunkte schreiben muesste,
        ''' laesst sie aus und zaehlt sie als nicht geschrieben.</summary>
        Public Shared Function CanReplaceOriginal(originalPath As String) As Boolean
            If String.IsNullOrWhiteSpace(originalPath) Then Return False
            If LibraryService.IsServerTempPath(originalPath) Then Return False
            If Not IsRewritableInPlace(originalPath) Then Return False
            Return Not JpegAttachmentService.LosesAttachment(originalPath)
        End Function

        ''' <summary>Die letzte Sperre vor dem Darueberlegen: traegt die Datei SELBST einen Film oder
        ''' eine Gain Map? CanReplaceOriginal fragt nach dem Film zuerst den Katalog und oeffnet die Datei nur, wo er nichts
        ''' weiss; fuehrt er ein Motion Photo faelschlich als "ohne Film", ginge der Film verloren.
        ''' Hier antwortet immer die Datei (JpegAttachmentService.LosesAttachmentInFile,
        ''' gemerkt je Pfad mit Laenge und Aenderungszeit), und ein Irrtum des Katalogs wird gleich richtiggestellt.
        ''' Liest die Datei: im Hintergrund rufen.</summary>
        Friend Shared Function OriginalCarriesAttachment(originalPath As String) As Boolean
            If String.IsNullOrWhiteSpace(originalPath) OrElse Not JpegAttachmentService.LosesAttachmentInFile(originalPath) Then Return False
            If MotionPhotoService.HasVideoInFile(originalPath) Then MotionPhotoService.CorrectCatalogIfWrong(originalPath)
            Return True
        End Function

        ''' <summary>Wie lange <see cref="CopyOverOriginal"/> auf einen Leser wartet.</summary>
        Private Const CopyOverOriginalWaitMs As Integer = 3000

        ''' <summary>Legt die fertig geschriebene Nachbardatei ueber das Original, der zweite Schritt
        ''' des Wegs "neue Datei, dann ueber das Original" (Drehen im Betrachter, Stapel mit
        ''' Ueberschreiben).
        '''
        ''' DAS ORIGINAL IST IMMER GANZ ALT ODER GANZ NEU. Die Nachbardatei wird umgehaengt, nicht
        ''' hineinkopiert: ein Kopieren kuerzt das Original zuerst auf null, und bricht es danach ab
        ''' (voller Datentraeger, weggebrochene Freigabe), liegt dort ein Torso, waehrend der
        ''' Aufrufer die gute Nachbardatei wegraeumt. Verweise und Zugriffsrechte wie bei
        ''' <see cref="WriteFileAtomic"/>. Nach dem Gelingen gibt es <paramref name="writtenPath"/>
        ''' in der Regel nicht mehr.
        '''
        ''' WARTET AUF EINEN LESER, statt sofort aufzugeben. Unter Windows laesst sich eine Datei
        ''' nicht ersetzen, die gerade jemand zum Lesen offen haelt. Das sind meist wir selbst: nach dem Oeffnen
        ''' eines Bildes lesen Aufnahmedaten, Vorschau und Markierungen die Datei im Hintergrund,
        ''' jeder fuer Millisekunden. Wer gleich nach dem Oeffnen dreht und speichert, bekam dann
        ''' "Bild konnte nicht gespeichert werden", obwohl ein Augenblick spaeter alles frei war.
        ''' Versucht wird deshalb wiederholt, bis die Frist um ist; danach fliegt der letzte Fehler
        ''' weiter wie bisher, und das Original ist unangetastet. Blockiert so lange den Faden, der
        ''' ruft: nicht vom Oberflaechenfaden aus.
        '''
        ''' NIE UEBER EIN BILD MIT FILM ODER GAIN MAP. Die Aufrufer fragen vorher <see cref="OriginalCarriesAttachment"/>
        ''' und nehmen fuer so ein Bild ihren eigenen Weg; kommt doch eines hier an, fliegt ein
        ''' Fehler, und das Original bleibt unangetastet.</summary>
        Friend Shared Sub CopyOverOriginal(writtenPath As String, originalPath As String)
            If OriginalCarriesAttachment(originalPath) Then
                DiagnosticLogService.LogAlways("ImageProcessor.CopyOverOriginal",
                    $"refused: Bild mit angehaengtem Film oder Gain Map wird nicht ueberschrieben target={IO.Path.GetFileName(originalPath)}")
                Throw New IOException(LocalizationService.T("Bild konnte nicht gespeichert werden"))
            End If
            Dim deadline = Environment.TickCount64 + CopyOverOriginalWaitMs
            While True
                Try
                    KeywordFileWriter.MoveWithRecord(writtenPath, originalPath,
                                                     Sub() ReplaceWithWrittenFile(writtenPath, originalPath))
                    Return
                Catch ex As Exception When (TypeOf ex Is IOException OrElse
                                            (OperatingSystem.IsWindows() AndAlso TypeOf ex Is UnauthorizedAccessException)) AndAlso
                                           Environment.TickCount64 < deadline AndAlso
                                           File.Exists(writtenPath) AndAlso File.Exists(originalPath)
                    ' Beide Dateien sind da, also ist es kein fehlendes Ziel: jemand liest gerade.
                    ' Windows meldet das beim Umhaengen auch als verweigerten Zugriff.
                    Threading.Thread.Sleep(40)
                End Try
            End While
        End Sub

        ''' <summary>Ein Versuch von <see cref="CopyOverOriginal"/>. Liegt die fertige Datei im Ordner
        ''' des Ziels, wird sie selbst umgehaengt. Zeigt das Original als Verweis in einen anderen
        ''' Ordner, entsteht dort zuerst eine eigene Nachbardatei: ein Umhaengen ueber
        ''' Dateisysteme hinweg waere wieder ein Kopieren in das Original hinein.</summary>
        Private Shared Sub ReplaceWithWrittenFile(writtenPath As String, originalPath As String)
            Dim targetPath = ResolveWriteTarget(originalPath)
            If Not String.Equals(IO.Path.GetDirectoryName(IO.Path.GetFullPath(writtenPath)),
                                 IO.Path.GetDirectoryName(IO.Path.GetFullPath(targetPath)), StringComparison.Ordinal) Then
                WriteFileAtomic(originalPath,
                                Sub(fs)
                                    Using source = File.OpenRead(writtenPath)
                                        source.CopyTo(fs)
                                    End Using
                                End Sub)
                Return
            End If
            ' Bis auf die Platte, bevor der Name gilt (siehe WriteFileAtomic).
            Using written = File.Open(writtenPath, FileMode.Open, FileAccess.ReadWrite)
                written.Flush(flushToDisk:=True)
            End Using
            CarryOverFileMode(targetPath, writtenPath)
            MoveOverTarget(writtenPath, targetPath)
            ShareStore.NoteFileWritten(originalPath)
            If Not String.Equals(originalPath, targetPath, StringComparison.Ordinal) Then ShareStore.NoteFileWritten(targetPath)
        End Sub

        ' Je Faden: der Schreiber eines Stapels laeuft synchron auf dem Faden, der ihn ruft.
        <ThreadStatic> Private Shared _replacingSourceDepth As Integer

        ''' <summary>Fuer die Dauer des Using: was SaveImage auf diesem Faden schreibt, ersetzt
        ''' danach seine Quelle (ueber eine Nachbardatei, die der Aufrufer auf das Original kopiert
        ''' oder an den Server gibt). SaveImage liest die Aufnahmedaten dann aus einer vollstaendigen
        ''' Momentaufnahme, siehe dort. Fuer die Stapel-Schreiber, die dieselbe Funktion auch fuer
        ''' neue Dateien benutzen und den Unterschied selbst nicht kennen.</summary>
        Friend Shared Function ReplacingSource() As IDisposable
            _replacingSourceDepth += 1
            Return New ReplacingSourceScope()
        End Function

        Private NotInheritable Class ReplacingSourceScope
            Implements IDisposable

            Private _disposed As Boolean

            Public Sub Dispose() Implements IDisposable.Dispose
                If _disposed Then Return
                _disposed = True
                _replacingSourceDepth -= 1
            End Sub
        End Class

        ' Je Faden, aus demselben Grund wie _replacingSourceDepth.
        <ThreadStatic> Private Shared _replacedImage As ReplacingImageScope

        ''' <summary>Fuer die Dauer des Using: schreibt dieser Faden nach <paramref name="targetPath"/>,
        ''' gehoeren die Bearbeitungen neben <paramref name="recipePaths"/>
        ''' (RawSidecarService.ReplacedRecipePaths) nicht zu den neuen Bildpunkten, und
        ''' <paramref name="baked"/> steckt schon darin. Beides kommt zusammen mit
        ''' dem Ersetzen beiseite oder fort; geht das nicht, scheitert das Schreiben, und das alte Bild bleibt samt
        ''' Bearbeitung (RawSidecarService.ReplaceImageSettingRecipeAside). Das Using gehoert auf den Faden,
        ''' der schreibt.</summary>
        Friend Shared Function ReplacingImage(targetPath As String, recipePaths As IReadOnlyList(Of String),
                                              Optional baked As RawSidecarService.BakedRecipe = Nothing) As IDisposable
            _replacedImage = New ReplacingImageScope(targetPath, recipePaths, baked, _replacedImage)
            Return _replacedImage
        End Function

        Private NotInheritable Class ReplacingImageScope
            Implements IDisposable

            Public ReadOnly TargetPath As String
            Public ReadOnly RecipePaths As IReadOnlyList(Of String)
            Public ReadOnly Baked As RawSidecarService.BakedRecipe
            Private ReadOnly _outer As ReplacingImageScope
            Private _disposed As Boolean

            Public Sub New(targetPath As String, recipePaths As IReadOnlyList(Of String),
                           baked As RawSidecarService.BakedRecipe, outer As ReplacingImageScope)
                Me.TargetPath = targetPath
                Me.RecipePaths = recipePaths
                Me.Baked = baked
                _outer = outer
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                If _disposed Then Return
                _disposed = True
                _replacedImage = _outer
            End Sub
        End Class

        ''' <summary>Kopiert die Quelle vollstaendig in eine lokale Datei im Ordner fuer
        ''' Zwischendateien, mit derselben Endung (die Zerleger waehlen ihren Weg danach). Jeder
        ''' Lesefehler fliegt als Ausnahme weiter und bricht das Speichern ab; siehe den Aufruf in
        ''' SaveImage.</summary>
        Private Shared Function SnapshotMetadataSource(sourcePath As String) As String
            Dim snapshot = IO.Path.Combine(IO.Path.GetTempPath(),
                                           "ferrumpix-source-" & Guid.NewGuid().ToString("N").Substring(0, 8) &
                                           IO.Path.GetExtension(sourcePath))
            Try
                File.Copy(sourcePath, snapshot)
            Catch
                Try
                    If File.Exists(snapshot) Then File.Delete(snapshot)
                Catch
                End Try
                Throw
            End Try
            Return snapshot
        End Function

        ''' <summary>Ist die Quelle zum Lesen der Aufnahmedaten da? Oeffnet sie und schliesst sie
        ''' gleich wieder.
        '''
        ''' False heisst: sie FEHLT (Datei oder Ordner nicht vorhanden). Was dann geschieht,
        ''' entscheidet der Aufrufer ueber MissingSourceMetadata. Jeder andere Fehler beim Oeffnen
        ''' (fehlende Rechte, Netzlaufwerk weg, Ein-/Ausgabefehler) fliegt als Ausnahme weiter und
        ''' bricht das Speichern ab: dann ist die Quelle nicht weg, sondern nicht erreichbar, und
        ''' ohne Aufnahmedaten zu schreiben hiesse, sie still zu verlieren.
        '''
        ''' NICHT File.Exists: das sagt auch bei einem Zugriffsfehler False.</summary>
        Private Shared Function ProbeMetadataSource(sourcePath As String) As Boolean
            Try
                Using New FileStream(sourcePath, FileMode.Open, FileAccess.Read,
                                     FileShare.ReadWrite Or FileShare.Delete, 1)
                End Using
                Return True
            Catch ex As FileNotFoundException
                Return False
            Catch ex As DirectoryNotFoundException
                Return False
            End Try
        End Function

        ''' <summary>Die Aufnahmedaten der Quelle noch einmal, wenn sie seit <paramref name="before"/>
        ''' neu geschrieben wurde; sonst Nothing. Auch Nothing, wenn sie fehlt oder sich gerade nicht
        ''' lesen laesst: dann gilt, was vorher gelesen wurde. Nur unter der Sperre der Quelle rufen.</summary>
        Private Shared Function RefreshSourceMetadata(sourcePath As String, targetPath As String, before As FileStamp,
                                                      place As SidecarPlace) As SourceMetadata
            Dim current = FileStamp.Read(sourcePath)
            If current Is Nothing OrElse Not current.Exists OrElse current.SameAs(before) Then Return Nothing
            Dim fresh = ReadSourceMetadata(sourcePath, targetPath, place)
            ' Leer ist eine gueltige Antwort: wer die Angaben gerade entfernt hat, will sie nicht zurueck.
            If fresh Is Nothing Then Return Nothing
            DiagnosticLogService.LogAlways("ImageProcessor.Save",
                $"Aufnahmedaten waehrend des Speicherns geaendert, neu gelesen source={IO.Path.GetFileName(sourcePath)}")
            Return fresh
        End Function

        ''' <summary>Legt das kodierte Bild ans Ziel, mit den Aufnahmedaten im Stand dieses Augenblicks.
        ''' Ersetzt es seine Quelle selbst, sind Nachlesen und Ersetzen EIN Vorgang unter der Sperre der
        ''' Datei (<see cref="OwnFileWrites.RewriteLockFor"/>): sonst ginge ein Ort oder eine Bewertung
        ''' verloren, die waehrend des Rechnens hineinkam. Bei einer Nachbardatei wird nur das Nachlesen
        ''' gesperrt; zwei Sperren zugleich haelt dieser Weg nie.</summary>
        Private Shared Sub WriteEncodedImage(sourcePath As String, targetPath As String, data As SKData,
                                             metadata As SourceMetadata, refresh As Func(Of SourceMetadata))
            If refresh Is Nothing Then
                WriteEncodedImageCore(targetPath, data, metadata)
                Return
            End If
            Dim sourceLock = OwnFileWrites.RewriteLockFor(sourcePath)
            Dim replacesSource = Object.ReferenceEquals(sourceLock, OwnFileWrites.RewriteLockFor(targetPath))
            SyncLock sourceLock
                metadata = If(refresh(), metadata)
                If replacesSource Then WriteEncodedImageCore(targetPath, data, metadata)
            End SyncLock
            If Not replacesSource Then WriteEncodedImageCore(targetPath, data, metadata)
        End Sub

        Private Shared Sub WriteEncodedImageCore(targetPath As String, data As SKData, metadata As SourceMetadata)
            If metadata IsNot Nothing AndAlso Not metadata.IsEmpty Then
                WriteImageWithMetadataAtomic(targetPath, data.ToArray(), metadata)
            Else
                WriteFileAtomic(targetPath, Sub(fs) data.SaveTo(fs))
            End If
        End Sub

        ''' <summary>Haengt die fertige Nachbardatei ueber das Ziel. Bei Bildern, in die wir auch
        ''' Metadaten schreiben, unter deren Sperre (<see cref="OwnFileWrites.RewriteLockFor"/>): ein
        ''' Schreiber, der gerade die alte Fassung kopiert, legte sie sonst danach zurueck, und die
        ''' gespeicherte Bearbeitung waere fort. <paramref name="targetPath"/> ist schon aufgeloest.
        ''' Liegt neben dem ersetzten Bild eine Bearbeitung (<see cref="ReplacingImage"/>), kommt sie im
        ''' selben Zug beiseite oder fort.</summary>
        Friend Shared Sub MoveOverTarget(writtenPath As String, targetPath As String)
            If Not IsRewritableInPlace(targetPath) Then
                MoveOverTargetCore(writtenPath, targetPath)
                Return
            End If
            SyncLock OwnFileWrites.RewriteLockFor(targetPath)
                MoveOverTargetCore(writtenPath, targetPath)
            End SyncLock
        End Sub

        Private Shared Sub MoveOverTargetCore(writtenPath As String, targetPath As String)
            Dim replaced = _replacedImage
            If replaced Is Nothing OrElse Not PathIdentity.AreSame(ResolveWriteTarget(replaced.TargetPath), targetPath) Then
                File.Move(writtenPath, targetPath, overwrite:=True)
                Return
            End If
            RawSidecarService.ReplaceImageSettingRecipeAside(replaced.RecipePaths,
                                                             Sub() File.Move(writtenPath, targetPath, overwrite:=True),
                                                             replaced.Baked)
        End Sub

        ''' <summary>Schreibt das kodierte Bild MIT den Aufnahmedaten und legt es erst danach ueber
        ''' das Ziel.
        '''
        ''' Frueher kam das Bild zuerst atomar ans Ziel und die Aufnahmedaten danach hinein. Scheiterte
        ''' der zweite Schritt, stand ein Bild ohne EXIF, XMP und IPTC da, beim Speichern ueber das
        ''' Original ohne Rueckweg, und SaveImage meldete trotzdem Erfolg. Jetzt werden die
        ''' Aufnahmedaten im Speicher in das kodierte Bild gesetzt, und erst das fertige Ganze geht in
        ''' EINEM atomaren Schreibvorgang ans Ziel. Scheitert etwas davor, ist am Ziel nichts
        ''' geschehen. Eine Nachbardatei als Zwischenstand schrieb das Bild zweimal und rief dreimal
        ''' fsync, was auf Netzlaufwerken und Speicherkarten spuerbar war.</summary>
        Private Shared Sub WriteImageWithMetadataAtomic(targetPath As String, encoded As Byte(),
                                                        metadata As SourceMetadata)
            Dim bytes = encoded
            If metadata.JpegSegments IsNot Nothing Then
                bytes = WithJpegMetadata(metadata.JpegSegments, bytes)
            ElseIf metadata.PngChunks IsNot Nothing Then
                bytes = WithPngMetadata(metadata.PngChunks, bytes)
            ElseIf metadata.WebpChunks IsNot Nothing Then
                bytes = WithWebpMetadata(metadata.WebpChunks, bytes)
            End If
            WriteAllBytesAtomic(targetPath, bytes)
        End Sub

        ''' <summary>Ersetzt ein Schreiben nach <paramref name="targetPath"/> genau die Datei, die unter
        ''' <paramref name="imagePath"/> offen ist, nur unter einem anderen Namen (Verweis auf die Datei oder
        ''' ihren Ordner, andere Schreibweise)? Dann ist es dasselbe wie ein Schreiben nach
        ''' <paramref name="imagePath"/>.
        '''
        ''' Dieselbe Datei auf der Platte (PathIdentity.IsSameFileOnDisk) allein genuegt nicht: ein zweiter
        ''' fester Name derselben Datei wird beim Umhaengen abgetrennt, das Bild unter
        ''' <paramref name="imagePath"/> bleibt dann das alte und behaelt seine Bearbeitung. Ebenso ein
        ''' Verweis, den <see cref="ResolveWriteTarget"/> nicht durchschreitet. Deshalb muss es auch
        ''' derselbe Name im selben Ordner sein.</summary>
        Friend Shared Function WritesOverFile(targetPath As String, imagePath As String) As Boolean
            If PathIdentity.AreSame(targetPath, imagePath) Then Return True
            If Not PathIdentity.IsSameFileOnDisk(targetPath, imagePath) Then Return False
            Try
                Dim written = IO.Path.GetFullPath(ResolveWriteTarget(targetPath))
                Dim shown = IO.Path.GetFullPath(ResolveWriteTarget(imagePath))
                If PathIdentity.AreSame(written, shown) Then Return True
                Dim folder = IO.Path.GetDirectoryName(written)
                If Not PathIdentity.IsSameFileOnDisk(folder, IO.Path.GetDirectoryName(shown)) Then Return False
                Dim writtenName = IO.Path.GetFileName(written)
                Dim shownName = IO.Path.GetFileName(shown)
                If String.Equals(writtenName, shownName, StringComparison.Ordinal) Then Return True
                If Not String.Equals(writtenName, shownName, StringComparison.OrdinalIgnoreCase) Then Return False
                ' Nur die Schreibweise ist anders. Stehen beide im Ordner, sind es zwei feste Namen; sonst
                ' unterscheidet das Laufwerk Gross und Klein nicht, und es ist derselbe Eintrag.
                Dim names = Directory.EnumerateFiles(folder).Select(Function(p) IO.Path.GetFileName(p)).
                                      Where(Function(n) String.Equals(n, shownName, StringComparison.OrdinalIgnoreCase)).ToList()
                Return Not (names.Contains(writtenName) AndAlso names.Contains(shownName))
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return False
            End Try
        End Function

        ''' <summary>
        ''' Schreibt eine Datei so, dass die alte Fassung bis zum letzten Moment unangetastet bleibt:
        ''' erst in eine Nachbardatei, dann darüberbewegen.
        '''
        ''' `File.Open(..., FileMode.Create)` kürzt das Ziel SOFORT auf 0 Byte. Bricht das Encodieren
        ''' danach ab (voller Datenträger, Encoder-Ausnahme, abgezogenes Netzlaufwerk, Absturz),
        ''' ist das Original weg und an seiner Stelle liegt ein Torso. Beim Speichern ÜBER das
        ''' Original (nicht "Speichern unter") ist das ein Datenverlust ohne Rückweg.
        ''' `FpxService` macht es seit jeher so; hier gilt derselbe Weg für alle Bild-Schreibpfade.
        '''
        ''' Die Nachbardatei liegt bewusst im ZIELVERZEICHNIS: `File.Move` ist nur innerhalb
        ''' desselben Dateisystems ein Umhängen und damit unteilbar; über `Path.GetTempPath` wäre
        ''' es wieder ein Kopieren mit denselben Abbruchstellen.
        '''
        ''' Unter Linux und macOS ist das Umhängen ein rename, und das nimmt vom alten Ziel nichts
        ''' mit. Deshalb wird ein symbolischer Verweis vorher aufgelöst
        ''' (<see cref="ResolveWriteTarget"/>) und die Nachbardatei bekommt vor dem Umhängen die
        ''' Zugriffsrechte des alten Ziels (<see cref="CarryOverFileMode"/>).
        ''' </summary>
        Friend Shared Function WriteFileAtomic(targetPath As String, writer As Action(Of Stream)) As Boolean
            Return WriteFileAtomicCore(targetPath, writer, onlyReplace:=False)
        End Function

        ''' <summary>Wie <see cref="WriteFileAtomic"/>, aber nur ueber eine Datei, die es noch gibt:
        ''' fuer das Neuschreiben von Metadaten in einer vorhandenen Datei. Wurde sie waehrenddessen
        ''' umbenannt oder verschoben, fliegt eine FileNotFoundException, und unter dem alten Namen
        ''' entsteht weder eine zweite Fassung noch der alte Ordner neu.</summary>
        Friend Shared Function ReplaceFileAtomic(targetPath As String, writer As Action(Of Stream)) As Boolean
            Return WriteFileAtomicCore(targetPath, writer, onlyReplace:=True)
        End Function

        Private Shared Sub ThrowIfTargetGone(targetPath As String)
            If Not File.Exists(targetPath) Then Throw New FileNotFoundException("Die Datei liegt nicht mehr an ihrem Ort", targetPath)
        End Sub

        Private Shared Function WriteFileAtomicCore(targetPath As String, writer As Action(Of Stream), onlyReplace As Boolean) As Boolean
            If String.IsNullOrWhiteSpace(targetPath) OrElse writer Is Nothing Then Return False
            Dim requestedPath = targetPath
            targetPath = ResolveWriteTarget(targetPath)
            If onlyReplace Then ThrowIfTargetGone(targetPath)
            Dim targetDirectory = IO.Path.GetDirectoryName(targetPath)
            If Not String.IsNullOrEmpty(targetDirectory) Then Directory.CreateDirectory(targetDirectory)
            ' Jeder Auftrag erhaelt seine eigene Datei, auch bei demselben Ziel im selben Prozess.
            Dim tempPath = AtomicSiblingPath(targetPath)
            Dim created = False
            Try
                Using fs = File.Open(tempPath, FileMode.CreateNew, FileAccess.Write)
                    created = True
                    writer(fs)
                    ' BIS AUF DIE PLATTE, nicht nur bis in den Zwischenspeicher des Systems. Sonst
                    ' kann nach einem Stromausfall das Umbenennen schon gelten, der Inhalt aber noch
                    ' nicht, und am Ziel liegt eine leere oder halbe Datei statt der alten.
                    fs.Flush(flushToDisk:=True)
                End Using
                CarryOverFileMode(targetPath, tempPath)
                If onlyReplace Then ThrowIfTargetGone(targetPath)
                MoveOverTarget(tempPath, targetPath)
                ' Eine Freigabe per Link, die diese Datei zeigt, zeigt sie weiter (ShareStore).
                ShareStore.NoteFileWritten(requestedPath)
                If Not String.Equals(requestedPath, targetPath, StringComparison.Ordinal) Then ShareStore.NoteFileWritten(targetPath)
                Return True
            Catch
                Try
                    If created AndAlso File.Exists(tempPath) Then File.Delete(tempPath)
                Catch
                End Try
                Throw
            End Try
        End Function

        ''' <summary>Der Pfad, an dem ein atomarer Schreibvorgang wirklich ersetzen muss: ist das Ziel
        ''' ein symbolischer Verweis (auch eine Kette davon), die Datei am Ende des Verweises.
        '''
        ''' Ein rename auf den Verweis selbst ersetzte den Verweis durch eine gewöhnliche Datei, und
        ''' die Datei, auf die er zeigt, bliebe alt. Mit dem aufgelösten Pfad entsteht die
        ''' Nachbardatei im Ordner des endgültigen Ziels und wird dort umgehängt; der Verweis bleibt
        ''' Verweis.
        '''
        ''' Ein Verweis ins Leere: geschrieben wird an die Stelle, auf die er zeigt, sofern deren Ordner
        ''' besteht. Danach ist der Verweis wieder gültig. So rechnet auch
        ''' <see cref="FileOperationPolicy.ResolveLinks"/>, nach dem die Dateiarbeit entscheidet, ob
        ''' ein Pfad angefasst werden darf: dort steht für einen leeren Verweis ebenfalls sein Ziel.
        ''' Fehlt der Ordner des Ziels (etwa eine nicht eingehängte Freigabe), wird nichts angelegt
        ''' und nichts ersetzt: das Speichern scheitert mit DirectoryNotFoundException, statt fremde
        ''' Ordner anzulegen oder den Verweis still durch eine Datei zu ersetzen.
        '''
        ''' Ein Ring aus Verweisen lässt sich nicht auflösen, und ein Verweis auf eine Datei mit
        ''' anderer Endung wird nicht aufgelöst (siehe unten); in beiden Fällen bleibt der Pfad, wie er ist.
        ''' Unter Windows bleibt der Pfad immer, wie er ist.</summary>
        Friend Shared Function ResolveWriteTarget(targetPath As String) As String
            If String.IsNullOrWhiteSpace(targetPath) OrElse OperatingSystem.IsWindows() Then Return targetPath
            Dim final As FileSystemInfo
            Try
                Dim info As New FileInfo(targetPath)
                If info.LinkTarget Is Nothing Then Return targetPath
                final = info.ResolveLinkTarget(returnFinalTarget:=True)
            Catch ex As IOException
                Return targetPath
            Catch ex As UnauthorizedAccessException
                Return targetPath
            End Try
            If final Is Nothing Then Return targetPath
            Dim resolved = final.FullName
            If Not IO.Path.IsPathRooted(resolved) Then
                resolved = IO.Path.Combine(If(IO.Path.GetDirectoryName(IO.Path.GetFullPath(targetPath)), ""), resolved)
            End If
            resolved = IO.Path.GetFullPath(resolved)
            ' Nur durch einen Verweis mit derselben Endung: der Schutz der Originale (welche Formate
            ' an Ort und Stelle neu geschrieben werden dürfen) prüft vorher den Namen des Verweises.
            ' Zeigt "foto.jpg" auf "original.cr2", ginge das Schreiben sonst ungeprüft in die RAW.
            ' Dann bleibt es beim Pfad des Verweises, und der Verweis wird ersetzt wie früher.
            If Not String.Equals(IO.Path.GetExtension(resolved), IO.Path.GetExtension(targetPath),
                                 StringComparison.OrdinalIgnoreCase) Then Return targetPath
            Dim folder = IO.Path.GetDirectoryName(resolved)
            If Not String.IsNullOrEmpty(folder) AndAlso Not Directory.Exists(folder) Then
                Throw New DirectoryNotFoundException(String.Format(LocalizationService.T("Der Ordner des Verweisziels fehlt: {0}"), resolved))
            End If
            Return resolved
        End Function

        ''' <summary>Gibt der fertigen Nachbardatei vor dem Umhängen die Zugriffsrechte des Ziels,
        ''' das sie gleich ersetzt (nur Linux und macOS).
        '''
        ''' Die Nachbardatei entsteht mit 0666 abzüglich der umask, meist also 0644. Ohne diesen Schritt wäre
        ''' ein privates Foto mit 0600 nach dem Speichern für alle lesbar, und eine 0664-Datei auf
        ''' einer gemeinsamen Ablage verlöre das Schreibrecht der Gruppe.
        '''
        ''' Scheitert das Übernehmen (ein Dateisystem ohne Unix-Rechte wie exFAT oder eine
        ''' SMB-Freigabe), wird trotzdem gespeichert: die Rechte sind dort ohnehin nicht die der
        ''' Datei. Nur das Diagnoseprotokoll hält es fest.
        '''
        ''' Nicht übernehmbar sind Eigentümer und Gruppe (die Datei gehört danach dem Speichernden,
        ''' ändern dürfte das nur root) und harte Verweise: ein rename setzt einen neuen Dateiknoten
        ''' an den Namen, die übrigen Namen des alten Knotens zeigen weiter auf den alten Inhalt.</summary>
        Friend Shared Sub CarryOverFileMode(existingPath As String, newPath As String)
            If OperatingSystem.IsWindows() Then Return
            Try
                If Not File.Exists(existingPath) Then Return
                File.SetUnixFileMode(newPath, File.GetUnixFileMode(existingPath))
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Save.FileMode",
                    "Zugriffsrechte nicht übernommen (" & ex.GetType().Name & "): " & IO.Path.GetFileName(existingPath))
            End Try
        End Sub

        ''' <summary>Byte-Fassung von <see cref="WriteFileAtomic"/>: für die Metadaten-Nachläufe,
        ''' die die fertige Datei einlesen, umbauen und zurückschreiben.</summary>
        Friend Shared Function WriteAllBytesAtomic(targetPath As String, bytes As Byte()) As Boolean
            If bytes Is Nothing Then Return False
            Return WriteFileAtomic(targetPath, Sub(fs) fs.Write(bytes, 0, bytes.Length))
        End Function

        ''' <summary>Der Name der Nachbardatei fuer einen atomaren Schreibvorgang: im selben Ordner,
        ''' versteckt (Punkt vorn, siehe <see cref="TemporaryNames"/>), mit acht zufaelligen Hexzeichen eindeutig je Auftrag.
        '''
        ''' KURZ, weil die Namen sich stapeln: das Bild mit Aufnahmedaten entsteht in einer
        ''' Nachbardatei, und deren Metadaten-Nachlauf schreibt wieder ueber eine Nachbardatei. Mit
        ''' zwei vollen GUIDs kamen knapp neunzig Zeichen an den Namen, und ein langer Dateiname lief
        ''' ueber die Grenze des Dateisystems (255 Byte in UTF-8): das Speichern scheiterte, obwohl
        ''' das Ziel selbst gueltig war. Reicht es trotzdem nicht, wird der Name hinten gekuerzt; die
        ''' Nachbardatei muss nur eindeutig sein, nicht lesbar.</summary>
        Friend Shared Function AtomicSiblingPath(targetPath As String) As String
            Return SiblingPath(targetPath, ".", ".tmp")
        End Function

        ''' <summary>Ein Nachbarname im selben Ordner: der Anfang aus
        ''' <see cref="TemporaryNames"/> (ein Punkt, unter macOS ein Wort), Name des Ziels, dann
        ''' <paramref name="marker"/>, acht zufaellige Hexzeichen und <paramref name="ending"/>.
        ''' Ueberschreitet das die Grenze des Dateisystems (255 Byte in UTF-8), wird der Name hinten
        ''' gekuerzt, wie bei <see cref="AtomicSiblingPath"/>. <paramref name="reserveBytes"/> haelt
        ''' Platz fuer Endungen frei, die der Aufrufer spaeter noch anhaengt (etwa ".stem.xmp" an
        ''' einen beiseitegelegten Namen). Das Kennzeichen bleibt immer ganz: an ihm erkennen
        ''' Meldungen, Aufraeumer und Pruefungen die Nachbardatei.</summary>
        Friend Shared Function SiblingPath(targetPath As String, marker As String, ending As String,
                                           Optional reserveBytes As Integer = 0) As String
            Const MaxNameBytes As Integer = 255
            Dim folder = IO.Path.GetDirectoryName(targetPath)
            Dim name = TemporaryNames.Stem(IO.Path.GetFileName(targetPath))
            Dim suffix = marker & Guid.NewGuid().ToString("N").Substring(0, 8) & ending
            Dim room = MaxNameBytes - TemporaryNames.Prefix.Length - Text.Encoding.UTF8.GetByteCount(suffix) - reserveBytes
            While name.Length > 0 AndAlso Text.Encoding.UTF8.GetByteCount(name) > room
                ' Nie ein Ersatzzeichenpaar halbieren: es waere danach kein gueltiger Name mehr.
                Dim cut = If(name.Length >= 2 AndAlso Char.IsLowSurrogate(name(name.Length - 1)), 2, 1)
                name = name.Substring(0, name.Length - cut)
            End While
            Dim fileName = TemporaryNames.Prefix & name & suffix
            Return If(String.IsNullOrEmpty(folder), fileName, IO.Path.Combine(folder, fileName))
        End Function

        Private Shared Function IsJpegPath(path As String) As Boolean
            Dim ext = IO.Path.GetExtension(path).ToLowerInvariant()
            Return ext = ".jpg" OrElse ext = ".jpeg"
        End Function

        Private Shared Function ReadJpegSourceSegments(sourcePath As String, place As SidecarPlace) As List(Of Byte())
            Return If(IsJpegPath(sourcePath),
                      ReadJpegMetadataSegments(sourcePath),
                      BuildJpegMetadataSegmentsFromSource(sourcePath, place))
        End Function

        ''' <summary>Das kodierte JPEG mit den Aufnahmedaten der Quelle. Unveraendert zurueck, wenn
        ''' es nichts einzusetzen gibt oder die Datei kein JPEG ist.</summary>
        Private Shared Function WithJpegMetadata(metadataSegments As List(Of Byte()), targetBytes As Byte()) As Byte()
            If metadataSegments Is Nothing OrElse metadataSegments.Count = 0 Then Return targetBytes
            If targetBytes.Length < 4 OrElse targetBytes(0) <> &HFF OrElse targetBytes(1) <> &HD8 Then Return targetBytes

            Dim frame = TryReadJpegFrameSize(targetBytes)
            For Each segment In metadataSegments
                If IsExifSegment(segment) Then PatchExifToWrittenSize(segment, 10, frame.Width, frame.Height)
            Next

            ' Das sRGB-Profil, das der Kodierer selbst geschrieben hat (JpegEncoder), bleibt: es
            ' beschreibt die geschriebenen Punkte. Das Entfernen unten nimmt jedes APP2 mit, es kommt
            ' deshalb hinter den Aufnahmedaten wieder hinein.
            Dim ownProfile = ReadJpegIccSegments(targetBytes)
            Dim stripped = StripJpegMetadataSegments(targetBytes)
            Dim insertAt = FindJpegMetadataInsertOffset(stripped)
            Dim output As New List(Of Byte)(stripped.Length + metadataSegments.Sum(Function(s) s.Length) + ownProfile.Sum(Function(s) s.Length))
            output.AddRange(stripped.Take(insertAt))
            For Each segment In metadataSegments
                output.AddRange(segment)
            Next
            For Each segment In ownProfile
                output.AddRange(segment)
            Next
            output.AddRange(stripped.Skip(insertAt))
            Return output.ToArray()
        End Function

        ''' <summary>Die Metadaten-Segmente eines JPEG, SEQUENZIELL gelesen statt die Datei am Stueck.
        '''
        ''' Sie stehen alle vor dem Bilddatenstrom, und die Schleife bricht an dessen Marke ohnehin
        ''' ab - vorher wurde trotzdem die ganze Datei eingelesen. Bei einem 50-MB-Foto sind das
        ''' 50 MB fuer ein paar Kilobyte Metadaten, und der Weg laeuft bei jedem Speichern und bei
        ''' jeder Uebernahme von Metadaten. Uninteressante Segmente werden jetzt uebersprungen
        ''' (Seek) statt kopiert.</summary>
        Private Shared Function ReadJpegMetadataSegments(path As String) As List(Of Byte())
            Dim result As New List(Of Byte())()
            Try
                ' SequentialScan sagt dem System, dass vorwaerts gelesen wird - es liest dann
                ' vorausschauend und wirft die Seiten hinter uns frueher weg.
                Using stream = New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                              64 * 1024, FileOptions.SequentialScan)
                    Dim header(3) As Byte
                    If Not ReadExactly(stream, header, 0, 2) Then Return result
                    If header(0) <> &HFF OrElse header(1) <> &HD8 Then Return result

                    While True
                        If Not ReadExactly(stream, header, 0, 2) Then Exit While
                        If header(0) <> &HFF Then Exit While
                        Dim marker = header(1)
                        ' Bilddatenstrom und Dateiende: ab hier kommen keine Metadaten mehr.
                        If marker = &HDA OrElse marker = &HD9 Then Exit While
                        ' Marken ohne Laengenfeld.
                        If marker = &H1 OrElse (marker >= &HD0 AndAlso marker <= &HD7) Then Continue While

                        If Not ReadExactly(stream, header, 2, 2) Then Exit While
                        Dim length = (CInt(header(2)) << 8) Or CInt(header(3))
                        If length < 2 Then Exit While
                        Dim totalLength = 2 + length

                        If IsJpegMetadataMarker(marker) Then
                            Dim segment(totalLength - 1) As Byte
                            segment(0) = header(0) : segment(1) = header(1)
                            segment(2) = header(2) : segment(3) = header(3)
                            If length > 2 AndAlso Not ReadExactly(stream, segment, 4, length - 2) Then Exit While
                            If marker = &HE1 AndAlso IsExifSegment(segment) Then
                                PatchExifOrientationToNormal(segment, 10)
                                PatchExifColorSpaceToSrgb(segment, 10)
                            End If
                            segment = WithoutXmpColorFields(segment)
                            ' Das Farbprofil der Quelle bleibt draussen, siehe IsJpegIccSegment,
                            ' ebenso das Verzeichnis angehaengter Bilder, siehe
                            ' IsJpegAttachedImageSegment.
                            If Not IsJpegIccSegment(segment) AndAlso Not IsJpegAttachedImageSegment(segment) Then result.Add(segment)
                        Else
                            If length > 2 Then stream.Seek(length - 2, SeekOrigin.Current)
                        End If
                    End While
                End Using
            Catch ex As Exception
                ' PROTOKOLLIEREN UND WEITERREICHEN, nicht schlucken. Ein halb gelesener Kopf sieht
                ' von aussen aus wie ein Foto ohne Aufnahmedaten: die Datei wuerde mit den Segmenten
                ' geschrieben, die bis zum Fehler zusammengekommen sind, und der Verlust faellt erst
                ' Wochen spaeter auf. Vor dem Umbau auf den Strom flog der Fehler an dieser Stelle
                ' ebenfalls (File.ReadAllBytes); daran soll das schnellere Lesen nichts aendern.
                DiagnosticLogService.LogException("ImageProcessor.ReadJpegMetadataSegments", ex)
                Throw
            End Try

            Return result
        End Function

        ''' <summary>Liest genau so viele Bytes, wie verlangt. Ein FileStream DARF weniger liefern,
        ''' als angefordert wurde - wer das nicht behandelt, bekommt bei grossen Dateien
        ''' gelegentlich ein halb gefuelltes Segment und merkt es nie.</summary>
        Private Shared Function ReadExactly(stream As Stream, buffer As Byte(), offset As Integer, count As Integer) As Boolean
            Dim gelesen = 0
            While gelesen < count
                Dim jetzt = stream.Read(buffer, offset + gelesen, count - gelesen)
                If jetzt <= 0 Then Return False
                gelesen += jetzt
            End While
            Return True
        End Function

        Private Shared Function BuildJpegMetadataSegmentsFromSource(sourcePath As String, place As SidecarPlace) As List(Of Byte())
            Dim result As New List(Of Byte())()
            Dim exif = ExtractExifTiffBytes(sourcePath, place)
            If exif IsNot Nothing AndAlso exif.Length > 0 Then
                result.Add(CreateJpegAppSegment(&HE1, CombineBytes(Text.Encoding.ASCII.GetBytes("Exif" & ChrW(0) & ChrW(0)), exif)))
            End If

            Dim xmp = ExtractXmpBytes(sourcePath, place)
            If xmp IsNot Nothing AndAlso xmp.Length > 0 Then
                result.Add(CreateJpegAppSegment(&HE1, CombineBytes(Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0)), xmp)))
            End If

            Return result.Where(Function(s) s IsNot Nothing).ToList()
        End Function

        Private Shared Function CreateJpegAppSegment(marker As Byte, payload As Byte()) As Byte()
            If payload Is Nothing OrElse payload.Length + 2 > UShort.MaxValue Then Return Nothing
            Dim segment(payload.Length + 3) As Byte
            segment(0) = &HFF
            segment(1) = marker
            Dim length = payload.Length + 2
            segment(2) = CByte((length >> 8) And &HFF)
            segment(3) = CByte(length And &HFF)
            Buffer.BlockCopy(payload, 0, segment, 4, payload.Length)
            Return segment
        End Function

        ''' <summary>Die ICC-Segmente (APP2 mit der Kennung „ICC_PROFILE") eines fertig kodierten JPEG,
        ''' in ihrer Reihenfolge. Ein grosses Profil steht in mehreren Teilen, die zusammen bleiben
        ''' muessen.</summary>
        Friend Shared Function ReadJpegIccSegments(bytes As Byte()) As List(Of Byte())
            Dim result As New List(Of Byte())()
            If bytes Is Nothing OrElse bytes.Length < 4 OrElse bytes(0) <> &HFF OrElse bytes(1) <> &HD8 Then Return result
            Dim offset = 2
            While offset + 4 <= bytes.Length
                If bytes(offset) <> &HFF Then Exit While
                Dim marker = bytes(offset + 1)
                If marker = &HDA OrElse marker = &HD9 Then Exit While
                If marker = &H1 OrElse (marker >= &HD0 AndAlso marker <= &HD7) Then
                    offset += 2
                    Continue While
                End If
                Dim length = ReadUInt16BE(bytes, offset + 2)
                If length < 2 OrElse offset + 2 + length > bytes.Length Then Exit While
                Dim totalLength = 2 + length
                If marker = &HE2 Then
                    Dim segment(totalLength - 1) As Byte
                    Array.Copy(bytes, offset, segment, 0, totalLength)
                    If IsJpegIccSegment(segment) Then result.Add(segment)
                End If
                offset += totalLength
            End While
            Return result
        End Function

        Private Shared Function StripJpegMetadataSegments(bytes As Byte()) As Byte()
            Dim output As New List(Of Byte)(bytes.Length)
            output.Add(bytes(0))
            output.Add(bytes(1))

            Dim offset = 2
            While offset + 4 <= bytes.Length
                If bytes(offset) <> &HFF Then Exit While
                Dim marker = bytes(offset + 1)
                If marker = &HDA OrElse marker = &HD9 Then Exit While
                If marker = &H1 OrElse (marker >= &HD0 AndAlso marker <= &HD7) Then
                    output.Add(bytes(offset))
                    output.Add(bytes(offset + 1))
                    offset += 2
                    Continue While
                End If

                Dim length = ReadUInt16BE(bytes, offset + 2)
                If length < 2 OrElse offset + 2 + length > bytes.Length Then Exit While
                Dim totalLength = 2 + length

                If Not IsJpegMetadataMarker(marker) Then
                    output.AddRange(bytes.Skip(offset).Take(totalLength))
                End If

                offset += totalLength
            End While

            output.AddRange(bytes.Skip(offset))
            Return output.ToArray()
        End Function

        Private Shared Function FindJpegMetadataInsertOffset(bytes As Byte()) As Integer
            Dim offset = 2
            While offset + 4 <= bytes.Length AndAlso bytes(offset) = &HFF
                Dim marker = bytes(offset + 1)
                If marker <> &HE0 AndAlso marker <> &HEE Then Exit While
                Dim length = ReadUInt16BE(bytes, offset + 2)
                If length < 2 OrElse offset + 2 + length > bytes.Length Then Exit While
                offset += 2 + length
            End While
            Return offset
        End Function

        Private Shared Function IsJpegMetadataMarker(marker As Byte) As Boolean
            Return marker = &HE1 OrElse marker = &HED OrElse marker = &HE2
        End Function

        ''' <summary>Ein APP2-Segment, das das ICC-Farbprofil der QUELLE traegt.
        '''
        ''' Es darf NICHT in die Zieldatei: seit dem Farbmanagement (siehe ColorManagementService)
        ''' sind die geschriebenen Bildpunkte immer sRGB. Ein mitgereistes Adobe-RGB-Profil wuerde
        ''' sie ein zweites Mal umdeuten - das Ergebnis waere staerker verschoben als vor dem ganzen
        ''' Umbau. APP2 traegt auch anderes (etwa die Bildreihen mancher Kameras), deshalb wird an
        ''' der Kennung erkannt und nicht am Marker.</summary>
        Private Shared Function IsJpegIccSegment(segment As Byte()) As Boolean
            If segment.Length < 6 + 12 Then Return False
            If segment(1) <> &HE2 Then Return False
            ' Die Kennung steht direkt hinter Marker und Laenge, null-terminiert.
            If segment(4 + 11) <> 0 Then Return False
            Return Text.Encoding.ASCII.GetString(segment, 4, 11) = "ICC_PROFILE"
        End Function

        ''' <summary>Ein APP2-Segment, das Bilder HINTER dem Hauptbild der Quelle beschreibt.
        '''
        ''' Zwei Kennungen: "MPF" (Multi-Picture Format, das Verzeichnis mit Laenge und Versatz
        ''' jedes Bildes der Datei, bei Kameras fuer eine grosse Vorschau, bei Telefonen fuer eine
        ''' Gain Map oder Tiefenkarte) und die Kennung nach ISO 21496-1 (die Kennzahlen einer Gain
        ''' Map). Beides stimmt in einer neu kodierten Datei nicht mehr: das Hauptbild hat eine
        ''' andere Laenge, und hinter seinem Ende steht nichts mehr, denn die angehaengten Bilder
        ''' reisen nie mit. Ein Leser, der dem Verzeichnis folgt, suchte sonst ein Bild an einem
        ''' Versatz hinter dem Dateiende. Erkannt an der Kennung, nicht am Marker, wie beim
        ''' Farbprofil.</summary>
        Private Shared Function IsJpegAttachedImageSegment(segment As Byte()) As Boolean
            If segment Is Nothing OrElse segment.Length < 8 OrElse segment(1) <> &HE2 Then Return False
            For Each identifier In {"MPF" & ChrW(0), "urn:iso:std:iso:ts:21496:-1" & ChrW(0)}
                Dim bytes = Text.Encoding.ASCII.GetBytes(identifier)
                If StartsWithBytes(segment, 4, bytes) Then Return True
            Next
            Return False
        End Function

        Private Shared Function IsExifSegment(segment As Byte()) As Boolean
            Return segment.Length >= 12 AndAlso
                   segment(4) = AscW("E"c) AndAlso segment(5) = AscW("x"c) AndAlso
                   segment(6) = AscW("i"c) AndAlso segment(7) = AscW("f"c) AndAlso
                   segment(8) = 0 AndAlso segment(9) = 0
        End Function

        Private Shared Function IsPngPath(path As String) As Boolean
            Return String.Equals(IO.Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Die Ausrichtung (1 bis 8) aus einem nackten TIFF-Block; 1, wenn keine darin steht
        ''' oder der Block nicht lesbar ist.</summary>
        Private Shared Function ReadExifOrientation(tiff As Byte()) As Integer
            Try
                If tiff Is Nothing OrElse tiff.Length < 8 Then Return 1
                Dim littleEndian = tiff(0) = AscW("I"c) AndAlso tiff(1) = AscW("I"c)
                If Not littleEndian AndAlso Not (tiff(0) = AscW("M"c) AndAlso tiff(1) = AscW("M"c)) Then Return 1
                Dim ifd0 = CInt(ReadUInt32Endian(tiff, 4, littleEndian))
                If ifd0 < 0 OrElse ifd0 + 2 > tiff.Length Then Return 1
                For i = 0 To ReadUInt16Endian(tiff, ifd0, littleEndian) - 1
                    Dim entry = ifd0 + 2 + i * 12
                    If entry + 12 > tiff.Length Then Return 1
                    If ReadUInt16Endian(tiff, entry, littleEndian) <> &H112 Then Continue For
                    If ReadUInt16Endian(tiff, entry + 2, littleEndian) <> 3 Then Return 1
                    Dim value = CInt(ReadUInt16Endian(tiff, entry + 8, littleEndian))
                    Return If(value >= 1 AndAlso value <= 8, value, 1)
                Next
            Catch
            End Try
            Return 1
        End Function

        ''' <summary>Setzt die AUSRICHTUNG der uebernommenen Aufnahmedaten auf "normal".
        '''
        ''' Die geschriebenen Bildpunkte sind bereits gedreht (siehe DecodeOriented). Bleibt die
        ''' Angabe der Quelle stehen, dreht ein Betrachter, der sie auswertet, ein ZWEITES Mal.
        '''
        ''' <paramref name="tiffStart"/>, weil derselbe TIFF-Block in drei Verpackungen vorkommt:
        ''' im JPEG hinter der Kennung "Exif" mit ihren Nullbytes (also ab 10), im PNG-Block eXIf und
        ''' im WEBP-Block EXIF nackt (also ab 0). Der Wert passt in die vier Byte des Eintrags
        ''' selbst, die Laenge des Blocks aendert sich also nicht.</summary>
        Private Shared Sub PatchExifOrientationToNormal(segment As Byte(), tiffStart As Integer)
            Try
                Dim tiff = tiffStart
                If segment.Length < tiff + 8 Then Return
                Dim littleEndian = segment(tiff) = AscW("I"c) AndAlso segment(tiff + 1) = AscW("I"c)
                Dim bigEndian = segment(tiff) = AscW("M"c) AndAlso segment(tiff + 1) = AscW("M"c)
                If Not littleEndian AndAlso Not bigEndian Then Return

                Dim ifd0Offset = ReadUInt32Endian(segment, tiff + 4, littleEndian)
                Dim ifd0 = tiff + CInt(ifd0Offset)
                If ifd0 < 0 OrElse ifd0 + 2 > segment.Length Then Return

                Dim count = ReadUInt16Endian(segment, ifd0, littleEndian)
                Dim entryOffset = ifd0 + 2
                For i = 0 To count - 1
                    Dim entry = entryOffset + i * 12
                    If entry + 12 > segment.Length Then Return
                    Dim tag = ReadUInt16Endian(segment, entry, littleEndian)
                    If tag <> &H112 Then Continue For

                    Dim type = ReadUInt16Endian(segment, entry + 2, littleEndian)
                    Dim itemCount = ReadUInt32Endian(segment, entry + 4, littleEndian)
                    If type <> 3 OrElse itemCount < 1 Then Return

                    WriteUInt16Endian(segment, entry + 8, 1, littleEndian)
                    Return
                Next
            Catch
            End Try
        End Sub

        ''' <summary>Wo in einem nackten EXIF-Block der TIFF-Kopf beginnt. MANCHE ERZEUGER SCHREIBEN
        ''' DEN JPEG-VORSPANN "Exif\0\0" AUCH IN DEN PNG- ODER WEBP-BLOCK. Fest mit 0 gerechnet sucht
        ''' der Fleck den Kopf an der falschen Stelle, findet weder II noch MM und kehrt STILL
        ''' zurueck - die Datei behaelt dann ihren alten Farbraumeintrag, obwohl die Bildpunkte sRGB
        ''' sind und das ICC-Profil entfernt wurde. Genau die Doppeldeutung, die der Fleck
        ''' verhindern soll.</summary>
        Private Shared Function ExifTiffStart(buffer As Byte()) As Integer
            If buffer Is Nothing OrElse buffer.Length < 14 Then Return 0
            If buffer(0) = AscW("E"c) AndAlso buffer(1) = AscW("x"c) AndAlso
               buffer(2) = AscW("i"c) AndAlso buffer(3) = AscW("f"c) AndAlso
               buffer(4) = 0 AndAlso buffer(5) = 0 Then Return 6
            Return 0
        End Function

        ''' <summary>Derselbe Block OHNE den Vorspann. Fuer jeden Weg, der die nackten TIFF-Bytes
        ''' erwartet: der JPEG-Export setzt "Exif\0\0" selbst davor, und ein durchgereichter
        ''' Vorspann stuende dann doppelt in der Datei - ungueltige Aufnahmedaten, die kein Leser
        ''' mehr aufmacht. Ohne Vorspann wird der Puffer unveraendert zurueckgegeben.</summary>
        ''' Der Parameter heisst bewusst NICHT "buffer": der Name verdeckt in VB die Klasse
        ''' System.Buffer, und BlockCopy waere darin kein Member mehr.
        Private Shared Function WithoutExifPreamble(block As Byte()) As Byte()
            Dim start = ExifTiffStart(block)
            If start <= 0 Then Return block
            Dim rest(block.Length - start - 1) As Byte
            Buffer.BlockCopy(block, start, rest, 0, rest.Length)
            Return rest
        End Function

        ''' <summary>Setzt die FARBRAUM-Angabe der uebernommenen Aufnahmedaten auf sRGB.
        '''
        ''' Notwendig geworden mit dem Farbmanagement: die geschriebenen Bildpunkte sind seit dem
        ''' Umbau immer sRGB, und das ICC-Profil der Quelle bleibt beim Kopieren draussen (siehe
        ''' IsJpegIccSegment). Die Aufnahmedaten reisen aber sonst bytegenau mit - stand dort
        ''' "Uncalibrated", behauptete die Zieldatei weiterhin einen anderen Farbraum, als sie hat.
        ''' Ein Bildprogramm, das diese Angabe auswertet, rechnete daraufhin ein zweites Mal um.
        '''
        ''' Zwei Angaben tragen die Aussage, und beide werden gesetzt:
        ''' 0xA001 (ColorSpace) im Exif-Unterverzeichnis auf 1, und 0x0001 (InteropIndex) im
        ''' Kompatibilitaets-Unterverzeichnis von "R03" (Adobe RGB) auf "R98" (sRGB). Beide Werte
        ''' passen in die vier Byte des Eintrags selbst, die Laenge des Blocks aendert sich also
        ''' nicht - genau wie beim Patch der Ausrichtung daneben.
        '''
        ''' GRENZE: XMP bleibt unangetastet. Ein Feld wie photoshop:ICCProfile stuende dort als
        ''' Text, und ein Ersetzen aenderte die Laenge des Blocks. Steht in OFFENE_PUNKTE.md.</summary>
        ''' <param name="tiffStart">Wo der TIFF-Kopf im Puffer beginnt: 10 in einem JPEG-Segment
        ''' (hinter Marker, Laenge und "Exif\0\0"), 0 in einem nackten Block aus PNG oder WebP.</param>
        Private Shared Sub PatchExifColorSpaceToSrgb(buffer As Byte(), tiffStart As Integer)
            Try
                If buffer Is Nothing OrElse buffer.Length < tiffStart + 8 Then Return
                Dim littleEndian = buffer(tiffStart) = AscW("I"c) AndAlso buffer(tiffStart + 1) = AscW("I"c)
                Dim bigEndian = buffer(tiffStart) = AscW("M"c) AndAlso buffer(tiffStart + 1) = AscW("M"c)
                If Not littleEndian AndAlso Not bigEndian Then Return

                Dim ifd0 = tiffStart + CInt(ReadUInt32Endian(buffer, tiffStart + 4, littleEndian))
                Dim exifIfd = FindIfdPointer(buffer, tiffStart, ifd0, &H8769, littleEndian)
                If exifIfd <= 0 Then Return

                ' Der Farbraum selbst.
                Dim colorSpaceEntry = FindIfdEntry(buffer, exifIfd, &HA001, littleEndian)
                If colorSpaceEntry > 0 Then
                    Dim type = ReadUInt16Endian(buffer, colorSpaceEntry + 2, littleEndian)
                    If type = 3 Then WriteUInt16Endian(buffer, colorSpaceEntry + 8, 1, littleEndian)
                End If

                ' Die zweite Angabe liegt ein Verzeichnis tiefer.
                Dim interopIfd = FindIfdPointer(buffer, tiffStart, exifIfd, &HA005, littleEndian)
                If interopIfd <= 0 Then Return
                Dim indexEntry = FindIfdEntry(buffer, interopIfd, &H1, littleEndian)
                If indexEntry <= 0 Then Return

                Dim indexType = ReadUInt16Endian(buffer, indexEntry + 2, littleEndian)
                Dim indexCount = ReadUInt32Endian(buffer, indexEntry + 4, littleEndian)
                ' Nur der Fall, der inline liegt: vier Zeichen wie "R03" samt Abschluss.
                If indexType <> 2 OrElse indexCount <> 4 OrElse indexEntry + 12 > buffer.Length Then Return
                buffer(indexEntry + 8) = AscW("R"c)
                buffer(indexEntry + 9) = AscW("9"c)
                buffer(indexEntry + 10) = AscW("8"c)
                buffer(indexEntry + 11) = 0
            Catch
                ' Die Aufnahmedaten sind Beiwerk: lieber unveraendert weitergeben als den Export
                ' an einem unerwarteten Aufbau scheitern lassen.
            End Try
        End Sub

        ''' <summary>Entfernt die FARBRAUM-Felder aus einem XMP-Block.
        '''
        ''' Derselbe Grund wie bei PatchExifColorSpaceToSrgb: die Bildpunkte sind sRGB, das
        ''' ICC-Profil der Quelle bleibt draussen, und ein XMP, das weiterhin "Adobe RGB (1998)"
        ''' behauptet, brachte ein Programm, das diese Felder auswertet, erneut auf den falschen
        ''' Wert. Entfernt statt umgeschrieben: ein fehlendes Feld heisst schlicht "keine Angabe",
        ''' und ohne Profil gilt sRGB. Ein Wert waere eine zweite Wahrheit, die gepflegt werden
        ''' muesste.
        '''
        ''' Rueckgabe: der neue Block, oder Nothing, wenn nichts zu tun war. Der Aufrufer erkennt
        ''' daran, ob er den umgebenden Block neu bauen muss - die Laenge aendert sich ja.
        '''
        ''' GRENZE: ein KOMPRIMIERT abgelegtes XMP (PNG kann das) bleibt unangetastet. Die Felder
        ''' stehen dort nicht im Klartext, also findet der Ausdruck nichts und die Datei geht
        ''' unveraendert weiter - schlechter als vorher ist sie damit nicht.
        '''
        ''' AN DERSELBEN STELLE ENTFALLEN DIE FELDER EINES ANGEHAENGTEN FILMS (Motion Photo,
        ''' MotionPhotoService.StripMotionFields), aus demselben Grund: was hier durchlaeuft, gehoert
        ''' zu einem neu kodierten Bild, und der Film reist dabei nie mit. Blieben die Felder
        ''' stehen, kuendigte die neue Datei einen Film mit einer Laenge an, zu der es keine Bytes
        ''' gibt. Jeder Weg, der das XMP der Quelle uebernimmt (JPEG, PNG, WebP, JPEG XL, PSD),
        ''' kommt hier vorbei. Ebenso entfallen die Angaben zu einer Gain Map
        ''' (MotionPhotoService.StripGainMapFields): auch sie steht hinter dem Hauptbild der Quelle
        ''' und reist nie mit.</summary>
        Private Shared Function StripXmpColorFields(xmp As Byte()) As Byte()
            If xmp Is Nothing OrElse xmp.Length = 0 Then Return Nothing
            Try
                ' NICHT "text" nennen: der Name verdeckt den Namensraum Text, und die Zeile
                ' darunter kaeme dann nicht mehr an Text.Encoding heran.
                Dim xmpText = Text.Encoding.UTF8.GetString(xmp)

                Dim cleaned = xmpText
                If xmpText.IndexOf("ICCProfile", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   xmpText.IndexOf("ColorSpace", StringComparison.OrdinalIgnoreCase) >= 0 Then
                    For Each field In {"photoshop:ICCProfile", "exif:ColorSpace"}
                        ' Als Attribut, in beiden Anfuehrungsarten, und als eigenes Element.
                        cleaned = Regex.Replace(cleaned, "\s*" & Regex.Escape(field) & "\s*=\s*""[^""]*""", "")
                        cleaned = Regex.Replace(cleaned, "\s*" & Regex.Escape(field) & "\s*=\s*'[^']*'", "")
                        cleaned = Regex.Replace(cleaned, "\s*<" & Regex.Escape(field) & "(\s[^>]*)?/>", "")
                        cleaned = Regex.Replace(cleaned, "\s*<" & Regex.Escape(field) & "(\s[^>]*)?>.*?</" & Regex.Escape(field) & ">", "",
                                                RegexOptions.Singleline)
                    Next
                End If
                cleaned = MotionPhotoService.StripMotionFields(cleaned)
                cleaned = MotionPhotoService.StripGainMapFields(cleaned)

                If String.Equals(cleaned, xmpText, StringComparison.Ordinal) Then Return Nothing
                Return Text.Encoding.UTF8.GetBytes(cleaned)
            Catch
                ' Ein unerwarteter Aufbau darf den Export nicht kosten.
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein PNG-Textblock ohne die XMP-Farbfelder. Traegt er kein XMP oder liegt es
        ''' komprimiert vor, kommt er UNVERAENDERT zurueck.
        '''
        ''' Der Kopf des Blocks (Schluesselwort, die beiden Kompressionsbytes, Sprache und
        ''' uebersetztes Schluesselwort) bleibt Byte fuer Byte stehen; ersetzt wird allein der Text
        ''' dahinter.</summary>
        Private Shared Function WithoutXmpColorFieldsInPngText(chunk As Byte(), length As Integer) As Byte()
            Return WithEditedPngXmp(chunk, length, AddressOf StripXmpColorFields)
        End Function

        ''' <summary>Der PNG-Textblock mit dem XMP, das <paramref name="edit"/> daraus macht; gibt es
        ''' Nothing zurueck, ist nichts zu aendern.</summary>
        Private Shared Function WithEditedPngXmp(chunk As Byte(), length As Integer, edit As Func(Of Byte(), Byte())) As Byte()
            Try
                Dim data(length - 1) As Byte
                Buffer.BlockCopy(chunk, 8, data, 0, length)

                Dim textOffset = XmpTextOffsetInPngItxt(data)
                If textOffset <= 0 Then Return chunk

                Dim xmp(data.Length - textOffset - 1) As Byte
                Buffer.BlockCopy(data, textOffset, xmp, 0, xmp.Length)

                Dim cleaned = edit(xmp)
                If cleaned Is Nothing Then Return chunk

                Dim header(textOffset - 1) As Byte
                Buffer.BlockCopy(data, 0, header, 0, textOffset)
                Return CreatePngChunk("iTXt", CombineBytes(header, cleaned))
            Catch
                Return chunk
            End Try
        End Function

        ''' <summary>Wo im Inhalt eines iTXt-Blocks der eigentliche Text beginnt, wenn es sich um
        ''' UNKOMPRIMIERTES XMP handelt. 0 heisst: Finger weg von diesem Block.
        '''
        ''' Der Aufbau ist Schluesselwort, Null, Kompressionskennzeichen, Kompressionsverfahren,
        ''' Sprachangabe, Null, uebersetztes Schluesselwort, Null, Text. Die beiden mittleren Felder
        ''' DUERFEN leer sein, muessen es aber nicht - ihre Nullzeichen werden deshalb gesucht und
        ''' nicht gezaehlt. Ein fester Versatz stimmte nur fuer den leeren Fall und schnitt sonst
        ''' mitten in die Sprachangabe; beim Neubau des Blocks entstuende daraus eine kaputte
        ''' Datei.</summary>
        Private Shared Function XmpTextOffsetInPngItxt(data As Byte()) As Integer
            Dim keywordEnd = Array.IndexOf(data, CByte(0))
            If keywordEnd <= 0 OrElse keywordEnd + 2 >= data.Length Then Return 0
            If Text.Encoding.ASCII.GetString(data, 0, keywordEnd) <> "XML:com.adobe.xmp" Then Return 0
            ' Nur unkomprimiert: sonst stehen die Felder nicht im Klartext.
            If data(keywordEnd + 1) <> 0 Then Return 0

            Dim languageEnd = Array.IndexOf(data, CByte(0), keywordEnd + 3)
            If languageEnd < 0 Then Return 0
            Dim translatedEnd = Array.IndexOf(data, CByte(0), languageEnd + 1)
            If translatedEnd < 0 OrElse translatedEnd + 1 >= data.Length Then Return 0
            Return translatedEnd + 1
        End Function

        ''' <summary>Ein JPEG-Segment ohne die XMP-Farbfelder. Ist es keines oder war nichts zu
        ''' entfernen, kommt es UNVERAENDERT zurueck. Das Segment wird neu gebaut, weil sich seine
        ''' Laengenangabe mitaendert.</summary>
        Private Shared Function WithoutXmpColorFields(segment As Byte()) As Byte()
            Return WithEditedJpegXmp(segment, AddressOf StripXmpColorFields)
        End Function

        ''' <summary>Das JPEG-Segment mit dem XMP, das <paramref name="edit"/> daraus macht; gibt es
        ''' Nothing zurueck, ist es keins oder passte das Ergebnis nicht mehr in ein Segment, kommt es
        ''' unveraendert zurueck.</summary>
        Private Shared Function WithEditedJpegXmp(segment As Byte(), edit As Func(Of Byte(), Byte())) As Byte()
            If segment Is Nothing Then Return segment
            Dim identifier = Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0))
            If segment.Length <= 4 + identifier.Length Then Return segment
            If segment(1) <> &HE1 OrElse Not StartsWithBytes(segment, 4, identifier) Then Return segment

            Dim xmpLength = segment.Length - 4 - identifier.Length
            Dim xmp(xmpLength - 1) As Byte
            Buffer.BlockCopy(segment, 4 + identifier.Length, xmp, 0, xmpLength)

            Dim cleaned = edit(xmp)
            If cleaned Is Nothing Then Return segment
            Return If(CreateJpegAppSegment(&HE1, CombineBytes(identifier, cleaned)), segment)
        End Function

        ''' <summary>Position eines Eintrags in einem Verzeichnis, oder 0.</summary>
        Private Shared Function FindIfdEntry(buffer As Byte(), ifd As Integer, tag As Integer, littleEndian As Boolean) As Integer
            If ifd <= 0 OrElse ifd + 2 > buffer.Length Then Return 0
            Dim count = ReadUInt16Endian(buffer, ifd, littleEndian)
            For i = 0 To count - 1
                Dim entry = ifd + 2 + i * 12
                If entry + 12 > buffer.Length Then Return 0
                If ReadUInt16Endian(buffer, entry, littleEndian) = tag Then Return entry
            Next
            Return 0
        End Function

        ''' <summary>Folgt einem Verweis auf ein Unterverzeichnis und liefert dessen Position im
        ''' Puffer, oder 0. Der Wert im Eintrag zaehlt ab dem TIFF-Kopf, nicht ab dem Puffer.</summary>
        Private Shared Function FindIfdPointer(buffer As Byte(), tiffStart As Integer, ifd As Integer,
                                               tag As Integer, littleEndian As Boolean) As Integer
            Dim entry = FindIfdEntry(buffer, ifd, tag, littleEndian)
            If entry <= 0 Then Return 0
            If ReadUInt16Endian(buffer, entry + 2, littleEndian) <> 4 Then Return 0
            Dim target = tiffStart + CInt(ReadUInt32Endian(buffer, entry + 8, littleEndian))
            If target <= tiffStart OrElse target + 2 > buffer.Length Then Return 0
            Return target
        End Function

        ''' <summary>ZWEI DINGE, DIE SONST FALSCH MITREISEN. Die Aufnahmedaten werden bytegenau
        ''' uebernommen; nach einem Beschnitt oder einer Groessenaenderung beschreiben ihre Bildmasse
        ''' noch die Quelle, und ihr eingebettetes Vorschaubild zeigt das unbearbeitete Bild.
        '''
        ''' EINE Stelle fuer ALLE drei Zielformate. Sie stand lange nur im JPEG-Schreibweg, und PNG
        ''' und WEBP uebernahmen den Block unveraendert: ihre Zieldateien behaupteten nach jedem
        ''' Beschnitt die alten Masse und trugen die alte Vorschau weiter.</summary>
        Private Shared Sub PatchExifToWrittenSize(tiff As Byte(), tiffStart As Integer,
                                                  width As Integer, height As Integer)
            If tiff Is Nothing Then Return
            If width > 0 AndAlso height > 0 Then PatchExifPixelDimensions(tiff, tiffStart, width, height)
            DetachExifThumbnail(tiff, tiffStart)
        End Sub

        ''' <summary>Setzt die Bildmasse in den Aufnahmedaten auf die Masse der GESCHRIEBENEN
        ''' Datei.
        '''
        ''' Warum ueberhaupt: die Aufnahmedaten reisen sonst bytegenau mit, und 0xA002/0xA003
        ''' (PixelXDimension/PixelYDimension) beschreiben dann noch die Quelle. Nach einem
        ''' Beschnitt oder einer Groessenaenderung behauptet die Zieldatei damit Masse, die sie
        ''' nicht hat - ein Programm, das diese Felder auswertet statt den Rahmenkopf zu lesen,
        ''' rechnet damit falsch.
        '''
        ''' Beide Eintraege liegen inline in ihren vier Wertbytes (Anzahl 1), die Laenge des Blocks
        ''' aendert sich also nicht - wie beim Patch der Ausrichtung. Ein SHORT-Eintrag, in den die
        ''' Zahl nicht passt (Bildkante ueber 65535), bleibt unangetastet: eine falsche kleine Zahl
        ''' waere schlimmer als die alte.</summary>
        Private Shared Sub PatchExifPixelDimensions(buffer As Byte(), tiffStart As Integer,
                                                    width As Integer, height As Integer)
            Try
                If buffer Is Nothing OrElse buffer.Length < tiffStart + 8 Then Return
                If width <= 0 OrElse height <= 0 Then Return
                Dim littleEndian = buffer(tiffStart) = AscW("I"c) AndAlso buffer(tiffStart + 1) = AscW("I"c)
                Dim bigEndian = buffer(tiffStart) = AscW("M"c) AndAlso buffer(tiffStart + 1) = AscW("M"c)
                If Not littleEndian AndAlso Not bigEndian Then Return

                Dim ifd0 = tiffStart + CInt(ReadUInt32Endian(buffer, tiffStart + 4, littleEndian))
                Dim exifIfd = FindIfdPointer(buffer, tiffStart, ifd0, &H8769, littleEndian)
                If exifIfd <= 0 Then Return

                WriteInlineDimension(buffer, FindIfdEntry(buffer, exifIfd, &HA002, littleEndian), width, littleEndian)
                WriteInlineDimension(buffer, FindIfdEntry(buffer, exifIfd, &HA003, littleEndian), height, littleEndian)
            Catch
                ' Aufnahmedaten sind Beiwerk - lieber unveraendert weitergeben.
            End Try
        End Sub

        Private Shared Sub WriteInlineDimension(buffer As Byte(), entry As Integer, value As Integer,
                                                littleEndian As Boolean)
            If entry <= 0 OrElse entry + 12 > buffer.Length Then Return
            Dim type = ReadUInt16Endian(buffer, entry + 2, littleEndian)
            Dim count = ReadUInt32Endian(buffer, entry + 4, littleEndian)
            If count <> 1UI Then Return
            If type = 3 Then
                If value > &HFFFF Then Return
                WriteUInt16Endian(buffer, entry + 8, value, littleEndian)
                ' Die zweite Haelfte der Wertbytes gehoert bei SHORT zum zweiten Element und ist
                ' bei Anzahl 1 Auffuellung; sie wird genullt, damit dort kein Rest steht.
                WriteUInt16Endian(buffer, entry + 10, 0, littleEndian)
            ElseIf type = 4 Then
                WriteUInt32Endian(buffer, entry + 8, CUInt(value), littleEndian)
            End If
        End Sub

        ''' <summary>Haengt das eingebettete Vorschaubild aus den Aufnahmedaten aus.
        '''
        ''' Es steht im ZWEITEN Verzeichnis (IFD1), auf das das erste am Ende verweist. Nach einer
        ''' Bearbeitung zeigt es das UNBEARBEITETE Bild in der alten Groesse; ein Dateimanager, der
        ''' es anzeigt, zeigt damit etwas anderes als die Datei enthaelt.
        '''
        ''' AUSGEHAENGT, NICHT HERAUSGESCHNITTEN: der Verweis am Ende von IFD0 wird auf 0 gesetzt,
        ''' vier Bytes, und damit findet kein Leser das zweite Verzeichnis mehr. Die Bytes des
        ''' Vorschaubildes bleiben als toter Ballast im Block stehen - typisch einige Kilobyte.
        ''' Sie herauszuschneiden hiesse, jeden Verweis im Block umzurechnen, und das an einem
        ''' Aufbau, den wir nicht selbst gebaut haben. Der tote Ballast ist der guenstigere Preis.</summary>
        Private Shared Sub DetachExifThumbnail(buffer As Byte(), tiffStart As Integer)
            Try
                If buffer Is Nothing OrElse buffer.Length < tiffStart + 8 Then Return
                Dim littleEndian = buffer(tiffStart) = AscW("I"c) AndAlso buffer(tiffStart + 1) = AscW("I"c)
                Dim bigEndian = buffer(tiffStart) = AscW("M"c) AndAlso buffer(tiffStart + 1) = AscW("M"c)
                If Not littleEndian AndAlso Not bigEndian Then Return

                Dim ifd0 = tiffStart + CInt(ReadUInt32Endian(buffer, tiffStart + 4, littleEndian))
                If ifd0 <= tiffStart OrElse ifd0 + 2 > buffer.Length Then Return
                Dim count = ReadUInt16Endian(buffer, ifd0, littleEndian)
                Dim nextPointer = ifd0 + 2 + count * 12
                If nextPointer + 4 > buffer.Length Then Return
                WriteUInt32Endian(buffer, nextPointer, 0UI, littleEndian)
            Catch
            End Try
        End Sub

        ''' <summary>Breite und Hoehe aus dem RAHMENKOPF eines JPEG (SOFn). Die einzige Quelle, die
        ''' die tatsaechlich geschriebenen Masse kennt - die Aufnahmedaten sind gerade das, was
        ''' korrigiert werden soll, und ein Decode waere fuer zwei Zahlen zu teuer.</summary>
        Private Shared Function TryReadJpegFrameSize(bytes As Byte()) As (Width As Integer, Height As Integer)
            If bytes Is Nothing OrElse bytes.Length < 4 Then Return (0, 0)
            If bytes(0) <> &HFF OrElse bytes(1) <> &HD8 Then Return (0, 0)
            Dim i = 2
            While i + 4 <= bytes.Length
                If bytes(i) <> &HFF Then Return (0, 0)
                Dim marker = bytes(i + 1)
                ' Marken ohne Laengenfeld.
                If marker = &HD8 OrElse marker = &HD9 OrElse marker = &H1 OrElse
                   (marker >= &HD0 AndAlso marker <= &HD7) Then
                    i += 2
                    Continue While
                End If
                If marker = &HDA Then Return (0, 0)   ' Bilddatenstrom: kein Rahmenkopf mehr davor
                Dim length = (CInt(bytes(i + 2)) << 8) Or CInt(bytes(i + 3))
                If length < 2 OrElse i + 2 + length > bytes.Length Then Return (0, 0)
                ' SOF0 bis SOF15, ohne die drei Marken, die keine Rahmenkoepfe sind.
                If marker >= &HC0 AndAlso marker <= &HCF AndAlso
                   marker <> &HC4 AndAlso marker <> &HC8 AndAlso marker <> &HCC Then
                    If i + 9 > bytes.Length Then Return (0, 0)
                    Dim h = (CInt(bytes(i + 5)) << 8) Or CInt(bytes(i + 6))
                    Dim w = (CInt(bytes(i + 7)) << 8) Or CInt(bytes(i + 8))
                    Return (w, h)
                End If
                i += 2 + length
            End While
            Return (0, 0)
        End Function

        Private Shared Function ReadPngSourceChunks(sourcePath As String, place As SidecarPlace) As List(Of Byte())
            Return If(IO.Path.GetExtension(sourcePath).ToLowerInvariant() = ".png",
                      ReadPngMetadataChunks(sourcePath).Select(Function(c) PngChunkWithSidecarPlace(c, place)).
                                                        Where(Function(c) c IsNot Nothing).ToList(),
                      BuildPngMetadataChunksFromSource(sourcePath, place))
        End Function

        ''' <summary>Das kodierte PNG mit den Aufnahmedaten der Quelle. Unveraendert zurueck, wenn es
        ''' nichts einzusetzen gibt oder die Datei nicht lesbar ist.</summary>
        Private Shared Function WithPngMetadata(metadataChunks As List(Of Byte()), targetBytes As Byte()) As Byte()
            If metadataChunks Is Nothing OrElse metadataChunks.Count = 0 Then Return targetBytes
            If Not IsPngBytes(targetBytes) Then Return targetBytes

            ' Bildmasse und Vorschau am GESCHRIEBENEN Bild ausrichten, siehe PatchExifToWrittenSize.
            ' Der Block wird dafuer neu gebaut statt an Ort und Stelle geaendert: ein PNG-Block
            ' traegt eine Pruefsumme ueber seinen Inhalt, und die waere danach falsch.
            Dim pngSize = TryReadPngSize(targetBytes)
            For i = 0 To metadataChunks.Count - 1
                Dim chunk = metadataChunks(i)
                If chunk.Length < 12 OrElse Text.Encoding.ASCII.GetString(chunk, 4, 4) <> "eXIf" Then Continue For
                Dim payloadLength = ReadInt32BE(chunk, 0)
                If payloadLength <= 0 OrElse 8 + payloadLength > chunk.Length Then Continue For
                Dim data(payloadLength - 1) As Byte
                Buffer.BlockCopy(chunk, 8, data, 0, payloadLength)
                PatchExifToWrittenSize(data, 0, pngSize.Width, pngSize.Height)
                metadataChunks(i) = CreatePngChunk("eXIf", data)
            Next

            Dim output As New List(Of Byte)(targetBytes.Length + metadataChunks.Sum(Function(c) c.Length))
            output.AddRange(targetBytes.Take(8))

            Dim inserted = False
            Dim offset = 8
            While offset + 12 <= targetBytes.Length
                Dim length = ReadInt32BE(targetBytes, offset)
                Dim chunkEnd = offset + 12 + length
                If length < 0 OrElse chunkEnd > targetBytes.Length Then Return targetBytes
                Dim chunkType = Text.Encoding.ASCII.GetString(targetBytes, offset + 4, 4)

                If Not inserted AndAlso chunkType = "IDAT" Then
                    For Each chunk In metadataChunks
                        output.AddRange(chunk)
                    Next
                    inserted = True
                End If

                If Not IsPngMetadataChunk(chunkType) Then
                    output.AddRange(targetBytes.Skip(offset).Take(12 + length))
                End If

                offset = chunkEnd
            End While

            Return output.ToArray()
        End Function

        Private Shared Function ReadPngMetadataChunks(path As String) As List(Of Byte())
            Dim bytes = File.ReadAllBytes(path)
            Dim result As New List(Of Byte())()
            If Not IsPngBytes(bytes) Then Return result

            Dim offset = 8
            While offset + 12 <= bytes.Length
                Dim length = ReadInt32BE(bytes, offset)
                Dim chunkEnd = offset + 12 + length
                If length < 0 OrElse chunkEnd > bytes.Length Then Exit While
                Dim chunkType = Text.Encoding.ASCII.GetString(bytes, offset + 4, 4)

                If IsPngMetadataChunk(chunkType) Then
                    Dim chunk(12 + length - 1) As Byte
                    Buffer.BlockCopy(bytes, offset, chunk, 0, chunk.Length)
                    If chunkType = "eXIf" AndAlso length > 0 Then
                        ' Farbraum-Angabe auf sRGB stellen, siehe PatchExifColorSpaceToSrgb. Der
                        ' Block wird dafuer NEU gebaut und nicht an Ort und Stelle geaendert: ein
                        ' PNG-Block traegt eine Pruefsumme ueber seinen Inhalt, und die waere danach
                        ' falsch. CreatePngChunk rechnet sie mit.
                        Dim data(length - 1) As Byte
                        Buffer.BlockCopy(chunk, 8, data, 0, length)
                        ' Trug die Quelle den JPEG-Vorspann "Exif\0\0" im Block, faellt er hier
                        ' weg: in ein PNG gehoeren die nackten TIFF-Bytes. Der Block wird ohnehin
                        ' neu gebaut, die geaenderte Laenge kostet also nichts.
                        data = WithoutExifPreamble(data)
                        PatchExifColorSpaceToSrgb(data, 0)
                        chunk = CreatePngChunk("eXIf", data)
                    ElseIf chunkType = "iTXt" AndAlso length > 0 Then
                        chunk = WithoutXmpColorFieldsInPngText(chunk, length)
                    End If
                    result.Add(chunk)
                End If

                offset = chunkEnd
            End While

            Return result
        End Function

        Private Shared Function BuildPngMetadataChunksFromSource(sourcePath As String, place As SidecarPlace) As List(Of Byte())
            Dim result As New List(Of Byte())()
            Dim exif = ExtractExifTiffBytes(sourcePath, place)
            If exif IsNot Nothing AndAlso exif.Length > 0 Then result.Add(CreatePngChunk("eXIf", exif))

            Dim xmp = ExtractXmpBytes(sourcePath, place)
            If xmp IsNot Nothing AndAlso xmp.Length > 0 Then
                Dim keyword = Text.Encoding.ASCII.GetBytes("XML:com.adobe.xmp")
                Dim payload As New List(Of Byte)()
                payload.AddRange(keyword)
                payload.Add(0)
                payload.Add(0)
                payload.Add(0)
                payload.Add(0)
                payload.Add(0)
                payload.AddRange(xmp)
                result.Add(CreatePngChunk("iTXt", payload.ToArray()))
            End If

            Return result
        End Function

        ''' <summary>Die Masse eines PNG aus seinem IHDR: er ist der ERSTE Block hinter der
        ''' Signatur, Breite und Hoehe stehen dort als zwei 32-Bit-Zahlen. 0/0, wenn die Datei
        ''' anders aussieht, als sie soll - der Aufrufer laesst die Masse dann in Ruhe.</summary>
        Private Shared Function TryReadPngSize(bytes As Byte()) As (Width As Integer, Height As Integer)
            If Not IsPngBytes(bytes) OrElse bytes.Length < 24 Then Return (0, 0)
            If Text.Encoding.ASCII.GetString(bytes, 12, 4) <> "IHDR" Then Return (0, 0)
            Dim width = ReadInt32BE(bytes, 16)
            Dim height = ReadInt32BE(bytes, 20)
            If width <= 0 OrElse height <= 0 Then Return (0, 0)
            Return (width, height)
        End Function

        Private Shared Function IsPngBytes(bytes As Byte()) As Boolean
            Return bytes.Length >= 8 AndAlso bytes(0) = &H89 AndAlso bytes(1) = &H50 AndAlso bytes(2) = &H4E AndAlso bytes(3) = &H47 AndAlso
                   bytes(4) = &HD AndAlso bytes(5) = &HA AndAlso bytes(6) = &H1A AndAlso bytes(7) = &HA
        End Function

        ''' <summary>Welche PNG-Bloecke aus der Quelle in die Zieldatei uebernommen werden.
        '''
        ''' OHNE "iCCP": das Farbprofil der Quelle passt nach dem Farbmanagement nicht mehr zu den
        ''' geschriebenen Bildpunkten, die immer sRGB sind. Dieselbe Begruendung wie bei
        ''' IsJpegIccSegment.</summary>
        Private Shared Function IsPngMetadataChunk(chunkType As String) As Boolean
            Select Case chunkType
                Case "eXIf", "iTXt", "tEXt", "zTXt"
                    Return True
                Case Else
                    Return False
            End Select
        End Function

        Private Shared Function ReadWebpSourceChunks(sourcePath As String, place As SidecarPlace) As List(Of WebpChunk)
            ' "ICCP" fehlt hier bewusst: das Farbprofil der Quelle gehoert nach dem Farbmanagement
            ' nicht mehr zu den geschriebenen Bildpunkten, siehe IsJpegIccSegment.
            Dim sourceChunks = If(IO.Path.GetExtension(sourcePath).ToLowerInvariant() = ".webp",
                                  ReadWebpChunks(File.ReadAllBytes(sourcePath)).
                                      Where(Function(c) c.Type = "EXIF" OrElse c.Type = "XMP ").
                                      Select(Function(c) WebpChunkWithSidecarPlace(c, place)).
                                      Where(Function(c) c.Data IsNot Nothing).ToList(),
                                  BuildWebpMetadataChunksFromSource(sourcePath, place))

            ' Farbraum-Angabe auf sRGB stellen (siehe PatchExifColorSpaceToSrgb). Ein WebP-Block
            ' traegt keine Pruefsumme, er laesst sich also an Ort und Stelle aendern; die Laenge
            ' steht am Block selbst und wird beim Schreiben aus den Daten genommen. Deshalb darf
            ' hier auch der JPEG-Vorspann "Exif\0\0" wegfallen, den die Quelle mitgebracht haben
            ' kann - in den Block gehoeren die nackten TIFF-Bytes.
            For Each chunk In sourceChunks.Where(Function(c) c.Type = "EXIF")
                chunk.Data = WithoutExifPreamble(chunk.Data)
                ' AUSRICHTUNG WIE BEIM JPEG GERADEZIEHEN. Skia wertet die Angabe eines WEBP beim
                ' Dekodieren aus (gemessen: EncodedOrigin=RightTop), die geschriebenen Bildpunkte
                ' sind also schon gedreht. Blieb die 6 der Quelle stehen, drehte ein Betrachter ein
                ' zweites Mal - aus einem querformatigen Bild wurde ein hochkantes.
                ' NICHT BEI EINEM PNG: seine Angabe wertet Skia nicht aus, die Bildpunkte sind noch
                ' ungedreht und die Angabe gilt weiter, wie beim Export nach JPEG und PNG. Alle
                ' anderen Quellen bringt ExtractExifTiffBytes schon gerade mit.
                If Not IsPngPath(sourcePath) Then PatchExifOrientationToNormal(chunk.Data, 0)
                PatchExifColorSpaceToSrgb(chunk.Data, 0)
            Next
            For Each chunk In sourceChunks.Where(Function(c) c.Type = "XMP ")
                Dim cleaned = StripXmpColorFields(chunk.Data)
                If cleaned IsNot Nothing Then chunk.Data = cleaned
            Next
            Return sourceChunks
        End Function

        ''' <summary>Das kodierte WEBP mit den Aufnahmedaten der Quelle. Unveraendert zurueck, wenn
        ''' es nichts einzusetzen gibt oder die Datei nicht lesbar ist.</summary>
        Private Shared Function WithWebpMetadata(sourceChunks As List(Of WebpChunk), targetBytes As Byte()) As Byte()
            If sourceChunks Is Nothing OrElse sourceChunks.Count = 0 Then Return targetBytes

            Dim targetChunks = ReadWebpChunks(targetBytes)
            If targetChunks.Count = 0 Then Return targetBytes

            Dim vp8x = targetChunks.FirstOrDefault(Function(c) c.Type = "VP8X")
            Dim imageChunk = targetChunks.FirstOrDefault(Function(c) c.Type = "VP8 " OrElse c.Type = "VP8L")
            If vp8x Is Nothing AndAlso imageChunk Is Nothing Then Return targetBytes

            Dim flags As Byte = 0
            Dim width As Integer = 0
            Dim height As Integer = 0
            If vp8x IsNot Nothing AndAlso vp8x.Data.Length >= 10 Then
                flags = vp8x.Data(0)
                width = 1 + CInt(vp8x.Data(4)) + (CInt(vp8x.Data(5)) << 8) + (CInt(vp8x.Data(6)) << 16)
                height = 1 + CInt(vp8x.Data(7)) + (CInt(vp8x.Data(8)) << 8) + (CInt(vp8x.Data(9)) << 16)
            ElseIf imageChunk IsNot Nothing Then
                Dim size = ReadWebpImageSize(imageChunk)
                width = size.Width
                height = size.Height
                If targetChunks.Any(Function(c) c.Type = "ALPH") Then flags = CByte(flags Or &H10)
            End If
            If width <= 0 OrElse height <= 0 Then Return targetBytes

            ' Bildmasse und Vorschau am GESCHRIEBENEN Bild ausrichten, siehe PatchExifToWrittenSize.
            ' Hier ist es ein Patch an Ort und Stelle: ein WEBP-Block traegt keine Pruefsumme, und
            ' die Laenge der beiden Eintraege aendert sich nicht.
            For Each chunk In sourceChunks.Where(Function(c) c.Type = "EXIF")
                PatchExifToWrittenSize(chunk.Data, 0, width, height)
            Next

            ' Das Profil-Flag wird GELOESCHT, weil unten kein ICCP-Block mehr geschrieben wird -
            ' weder aus der Quelle noch aus dem Ziel. Ein gesetztes Flag ohne zugehoerigen Block
            ' waere eine kaputte Datei: die Kopfzeile verspricht etwas, das nicht da ist. Das Flag
            ' kommt aus dem ZIEL und kann dort gesetzt sein, wenn Skia beim Kodieren eines
            ' angehaengt hat.
            flags = CByte(flags And &HDF)
            If sourceChunks.Any(Function(c) c.Type = "EXIF") Then flags = CByte(flags Or &H8)
            If sourceChunks.Any(Function(c) c.Type = "XMP ") Then flags = CByte(flags Or &H4)

            Dim outputChunks As New List(Of WebpChunk)()
            outputChunks.Add(CreateWebpVp8xChunk(flags, width, height))
            For Each chunk In targetChunks
                If chunk.Type = "VP8X" OrElse chunk.Type = "EXIF" OrElse chunk.Type = "XMP " OrElse chunk.Type = "ICCP" Then Continue For
                outputChunks.Add(chunk)
            Next
            For Each chunk In sourceChunks.Where(Function(c) c.Type = "EXIF" OrElse c.Type = "XMP ")
                outputChunks.Add(chunk)
            Next

            Return BuildWebpFile(outputChunks)
        End Function

        Private Class WebpChunk
            Public Property Type As String = ""
            Public Property Data As Byte() = Array.Empty(Of Byte)()
        End Class

        Private Shared Function ReadWebpChunks(bytes As Byte()) As List(Of WebpChunk)
            Dim result As New List(Of WebpChunk)()
            If bytes.Length < 12 OrElse Text.Encoding.ASCII.GetString(bytes, 0, 4) <> "RIFF" OrElse Text.Encoding.ASCII.GetString(bytes, 8, 4) <> "WEBP" Then Return result

            Dim offset = 12
            While offset + 8 <= bytes.Length
                Dim chunkType = Text.Encoding.ASCII.GetString(bytes, offset, 4)
                Dim length = ReadUInt32LE(bytes, offset + 4)
                If length > Integer.MaxValue OrElse offset + 8L + length > bytes.Length Then Exit While

                Dim data As Byte() = Array.Empty(Of Byte)()
                If length > 0 Then data = New Byte(CInt(length) - 1) {}
                If length > 0 Then Buffer.BlockCopy(bytes, offset + 8, data, 0, CInt(length))
                result.Add(New WebpChunk With {.Type = chunkType, .Data = data})

                offset += 8 + CInt(length)
                If (length Mod 2UI) = 1UI Then offset += 1
            End While

            Return result
        End Function

        Private Shared Function ReadWebpImageSize(chunk As WebpChunk) As (Width As Integer, Height As Integer)
            ' Der VP8-Keyframe-Header (verlustbehaftet) speichert die tatsächliche Breite/Höhe in je 14 Bit.
            ' VP8L (verlustfrei) speichert dagegen width-1/height-1 - deshalb nur dort das "1 +".
            ' Ein Off-by-one macht die VP8X-Canvas-Größe inkonsistent zum Bild und libwebp lehnt die Datei ab.
            If chunk.Type = "VP8 " AndAlso chunk.Data.Length >= 10 Then
                Return (Width:=CInt(chunk.Data(6)) Or ((CInt(chunk.Data(7)) And &H3F) << 8),
                        Height:=CInt(chunk.Data(8)) Or ((CInt(chunk.Data(9)) And &H3F) << 8))
            End If
            If chunk.Type = "VP8L" AndAlso chunk.Data.Length >= 5 Then
                Dim b1 = CInt(chunk.Data(1))
                Dim b2 = CInt(chunk.Data(2))
                Dim b3 = CInt(chunk.Data(3))
                Dim b4 = CInt(chunk.Data(4))
                Dim width = 1 + (((b2 And &H3F) << 8) Or b1)
                Dim height = 1 + (((b4 And &HF) << 10) Or (b3 << 2) Or ((b2 And &HC0) >> 6))
                Return (width, height)
            End If
            Return (0, 0)
        End Function

        Private Shared Function CreateWebpVp8xChunk(flags As Byte, width As Integer, height As Integer) As WebpChunk
            Dim data(9) As Byte
            data(0) = flags
            Dim storedWidth = Math.Max(0, width - 1)
            Dim storedHeight = Math.Max(0, height - 1)
            data(4) = CByte(storedWidth And &HFF)
            data(5) = CByte((storedWidth >> 8) And &HFF)
            data(6) = CByte((storedWidth >> 16) And &HFF)
            data(7) = CByte(storedHeight And &HFF)
            data(8) = CByte((storedHeight >> 8) And &HFF)
            data(9) = CByte((storedHeight >> 16) And &HFF)
            Return New WebpChunk With {.Type = "VP8X", .Data = data}
        End Function

        Private Shared Function BuildWebpFile(chunks As List(Of WebpChunk)) As Byte()
            Dim body As New List(Of Byte)()
            For Each chunk In chunks
                body.AddRange(Text.Encoding.ASCII.GetBytes(chunk.Type))
                body.AddRange(BitConverter.GetBytes(CUInt(chunk.Data.Length)))
                body.AddRange(chunk.Data)
                If (chunk.Data.Length Mod 2) = 1 Then body.Add(0)
            Next

            Dim bytes As New List(Of Byte)(12 + body.Count)
            bytes.AddRange(Text.Encoding.ASCII.GetBytes("RIFF"))
            bytes.AddRange(BitConverter.GetBytes(CUInt(4 + body.Count)))
            bytes.AddRange(Text.Encoding.ASCII.GetBytes("WEBP"))
            bytes.AddRange(body)
            Return bytes.ToArray()
        End Function

        Private Shared Function BuildWebpMetadataChunksFromSource(sourcePath As String, place As SidecarPlace) As List(Of WebpChunk)
            Dim result As New List(Of WebpChunk)()
            Dim exif = ExtractExifTiffBytes(sourcePath, place)
            If exif IsNot Nothing AndAlso exif.Length > 0 Then result.Add(New WebpChunk With {.Type = "EXIF", .Data = exif})

            Dim xmp = ExtractXmpBytes(sourcePath, place)
            If xmp IsNot Nothing AndAlso xmp.Length > 0 Then result.Add(New WebpChunk With {.Type = "XMP ", .Data = xmp})

            Return result
        End Function

        ''' <summary>Der TIFF-Block der Aufnahmedaten aus einer Quelldatei.
        '''
        ''' Die Farbraum-Angabe ist hier schon auf sRGB gestellt: das geschieht bei den LESERN der
        ''' Quelle (ReadJpegMetadataSegments und ReadPngMetadataChunks), damit jeder Weg sie
        ''' mitbekommt und nicht nur dieser. Allein WebP wird unten selbst nachgezogen - dort liest
        ''' diese Funktion die Bloecke direkt.
        '''
        ''' <paramref name="place"/> gilt vor der Koordinate der Datei (ExifService.ReadSidecarPlace).</summary>
        Private Shared Function ExtractExifTiffBytes(path As String, place As SidecarPlace) As Byte()
            Dim tiff = ExtractExifTiffBytesCore(path, place)
            ' Ein neu gebauter Block (alles ausser diesen Formaten) traegt den Ort schon.
            Dim copied = IsRewritableInPlace(path) OrElse JxlDecodeService.IsSupportedJxl(path)
            Return If(copied, ExifWithSidecarPlace(tiff, place), tiff)
        End Function

        Private Shared Function ExtractExifTiffBytesCore(path As String, place As SidecarPlace) As Byte()
            Dim ext = IO.Path.GetExtension(path).ToLowerInvariant()
            Try
                Select Case ext
                    Case ".jpg", ".jpeg"
                        For Each segment In ReadJpegMetadataSegments(path)
                            If IsExifSegment(segment) Then
                                Dim tiffLength = segment.Length - 10
                                If tiffLength <= 0 Then Return Nothing
                                Dim tiff(tiffLength - 1) As Byte
                                Buffer.BlockCopy(segment, 10, tiff, 0, tiffLength)
                                Return tiff
                            End If
                        Next
                    Case ".png"
                        For Each chunk In ReadPngMetadataChunks(path)
                            Dim chunkType = Text.Encoding.ASCII.GetString(chunk, 4, 4)
                            If chunkType = "eXIf" Then
                                Dim length = ReadInt32BE(chunk, 0)
                                Dim data(length - 1) As Byte
                                Buffer.BlockCopy(chunk, 8, data, 0, length)
                                ' Auch ein PNG-Block kann den JPEG-Vorspann tragen (siehe
                                ' ExifTiffStart). Hier gehoeren die nackten TIFF-Bytes heraus:
                                ' der JPEG-Export setzt "Exif\0\0" selbst davor.
                                Return WithoutExifPreamble(data)
                            End If
                        Next
                    Case ".webp"
                        Dim chunk = ReadWebpChunks(File.ReadAllBytes(path)).FirstOrDefault(Function(c) c.Type = "EXIF")
                        If chunk IsNot Nothing Then
                            ' Den JPEG-Vorspann "Exif\0\0" abziehen, den manche Erzeuger auch in den
                            ' WEBP-Chunk schreiben (siehe ExifTiffStart): der Aufrufer erwartet hier
                            ' die nackten TIFF-Bytes, nicht den Block mit Vorspann.
                            Dim tiff = WithoutExifPreamble(chunk.Data)
                            ' Die Ausrichtung gerade: Skia hat die Bildpunkte eines WEBP beim
                            ' Dekodieren schon gedreht (siehe ReadWebpSourceChunks). Ein PNG bleibt
                            ' oben aussen vor: seine Angabe wertet Skia nicht aus, die Bildpunkte
                            ' sind dort noch ungedreht und die Angabe gilt weiter.
                            PatchExifOrientationToNormal(tiff, 0)
                            PatchExifColorSpaceToSrgb(tiff, 0)
                            Return tiff
                        End If
                    Case ".jxl"
                        ' JPEG XL traegt den TIFF-Block unveraendert in seiner Box. Die Angaben sind
                        ' dieselben wie in der Datei; Farbraum und Ausrichtung werden hier gerade
                        ' gezogen, weil kein Leser davor es tut. Gedreht hat libjxl die Bildpunkte
                        ' schon selbst, nach der Angabe im Codestream.
                        Dim tiff = JxlDecodeService.ReadMetadataBoxes(path).Exif
                        If tiff IsNot Nothing Then
                            PatchExifOrientationToNormal(tiff, 0)
                            PatchExifColorSpaceToSrgb(tiff, 0)
                        End If
                        Return tiff
                    Case Else
                        ' JEDE ANDERE QUELLE - RAW, HEIC, TIFF, PSD. Ihren Container koennen wir
                        ' nicht aufschneiden, und ihre EXIF-Bytes waeren im Ziel ohnehin unbrauchbar
                        ' (die Adressen darin zeigen in die Quelldatei). Der Block wird deshalb aus
                        ' gelesenen Werten NEU gebaut. Bis hierher kam gar nichts heraus: eine RAW
                        ' als JPEG exportiert verlor Kamera, Zeit und Objektiv restlos, obwohl die
                        ' Uebernahme eingeschaltet war.
                        Return ExifBuilderService.BuildExifTiff(path, place)
                End Select
            Catch ex As Exception
                ' Dieser Block laesst sich nicht mitnehmen. Ob die Quelle ueberhaupt lesbar ist, hat
                ' SaveImage vorher gefragt (ProbeMetadataSource); was hier noch fliegt, gilt als
                ' Zerlegefehler, auch wenn es eine IOException ist (siehe ReadSourceMetadata).
                DiagnosticLogService.LogException("ImageProcessor.ExtractExifTiffBytes", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Das XMP-Paket einer Quelldatei, mit dem Ort aus <paramref name="place"/> wie bei
        ''' <see cref="ExtractExifTiffBytes"/>.</summary>
        Private Shared Function ExtractXmpBytes(path As String, place As SidecarPlace) As Byte()
            Return XmpWithSidecarPlace(ExtractXmpBytesCore(path), place)
        End Function

        Private Shared Function ExtractXmpBytesCore(path As String) As Byte()
            Dim ext = IO.Path.GetExtension(path).ToLowerInvariant()
            Try
                Select Case ext
                    Case ".jpg", ".jpeg"
                        For Each segment In ReadJpegMetadataSegments(path)
                            If segment.Length <= 33 OrElse segment(1) <> &HE1 OrElse IsExifSegment(segment) Then Continue For
                            Dim identifier = Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0))
                            If StartsWithBytes(segment, 4, identifier) Then
                                Dim xmpLength = segment.Length - 4 - identifier.Length
                                Dim xmp(xmpLength - 1) As Byte
                                Buffer.BlockCopy(segment, 4 + identifier.Length, xmp, 0, xmpLength)
                                Return xmp
                            End If
                        Next
                    Case ".png"
                        For Each chunk In ReadPngMetadataChunks(path)
                            Dim chunkType = Text.Encoding.ASCII.GetString(chunk, 4, 4)
                            Dim length = ReadInt32BE(chunk, 0)
                            If chunkType <> "iTXt" OrElse length <= 0 Then Continue For
                            Dim data(length - 1) As Byte
                            Buffer.BlockCopy(chunk, 8, data, 0, length)
                            ' Anfang des Textes suchen statt zaehlen, siehe XmpTextOffsetInPngItxt:
                            ' ein fester Versatz stimmt nur, wenn Sprachangabe und uebersetztes
                            ' Schluesselwort beide leer sind.
                            Dim textOffset = XmpTextOffsetInPngItxt(data)
                            If textOffset <= 0 Then Continue For
                            Dim xmp(data.Length - textOffset - 1) As Byte
                            Buffer.BlockCopy(data, textOffset, xmp, 0, xmp.Length)
                            Return xmp
                        Next
                    Case ".webp"
                        ' Anders als bei JPEG und PNG kommen die Bloecke hier ungereinigt herein -
                        ' die beiden anderen Wege laufen ueber ihre Leser, die das schon erledigen.
                        Dim chunk = ReadWebpChunks(File.ReadAllBytes(path)).FirstOrDefault(Function(c) c.Type = "XMP ")
                        If chunk IsNot Nothing Then Return If(StripXmpColorFields(chunk.Data), chunk.Data)
                    Case ".jxl"
                        Dim xmp = JxlDecodeService.ReadMetadataBoxes(path).Xmp
                        If xmp IsNot Nothing Then Return If(StripXmpColorFields(xmp), xmp)
                End Select
            Catch ex As Exception
                ' Wie bei ExtractExifTiffBytes: die Erreichbarkeit ist vorher gefragt, hier zaehlt
                ' jeder Fehler als Zerlegefehler.
                DiagnosticLogService.LogException("ImageProcessor.ExtractXmpBytes", ex)
            End Try
            Return Nothing
        End Function

        Private Shared Function CreatePngChunk(chunkType As String, data As Byte()) As Byte()
            Dim typeBytes = Text.Encoding.ASCII.GetBytes(chunkType)
            Dim chunk(12 + data.Length - 1) As Byte
            WriteInt32BE(chunk, 0, data.Length)
            Buffer.BlockCopy(typeBytes, 0, chunk, 4, 4)
            If data.Length > 0 Then Buffer.BlockCopy(data, 0, chunk, 8, data.Length)
            Dim crc = Crc32(chunk, 4, 4 + data.Length)
            WriteUInt32BE(chunk, 8 + data.Length, crc)
            Return chunk
        End Function

        Private Shared Function CombineBytes(first As Byte(), second As Byte()) As Byte()
            Dim result(first.Length + second.Length - 1) As Byte
            Buffer.BlockCopy(first, 0, result, 0, first.Length)
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length)
            Return result
        End Function

        Private Shared Function StartsWithBytes(bytes As Byte(), offset As Integer, prefix As Byte()) As Boolean
            If bytes.Length < offset + prefix.Length Then Return False
            For i = 0 To prefix.Length - 1
                If bytes(offset + i) <> prefix(i) Then Return False
            Next
            Return True
        End Function

        ' ACHTUNG: In VB.NET liefert "byteWert << n" wieder einen Byte und maskiert die Schiebeweite
        ' mit 7 (Byte << 8 ist also ein No-Op). Jeder Byte-Operand MUSS vor dem Shift nach Integer
        ' geweitet werden - sonst liest z.B. ReadUInt16BE(&H01, &H2E) 47 statt 302.
        Private Shared Function ReadUInt16BE(bytes As Byte(), offset As Integer) As Integer
            Return (CInt(bytes(offset)) << 8) Or CInt(bytes(offset + 1))
        End Function

        Private Shared Function ReadInt32BE(bytes As Byte(), offset As Integer) As Integer
            Return (CInt(bytes(offset)) << 24) Or (CInt(bytes(offset + 1)) << 16) Or (CInt(bytes(offset + 2)) << 8) Or CInt(bytes(offset + 3))
        End Function

        Private Shared Function ReadUInt16Endian(bytes As Byte(), offset As Integer, littleEndian As Boolean) As Integer
            If littleEndian Then Return CInt(bytes(offset)) Or (CInt(bytes(offset + 1)) << 8)
            Return ReadUInt16BE(bytes, offset)
        End Function

        Private Shared Function ReadUInt32Endian(bytes As Byte(), offset As Integer, littleEndian As Boolean) As UInteger
            If littleEndian Then Return ReadUInt32LE(bytes, offset)
            Return CUInt(CLng(bytes(offset)) << 24) Or CUInt(CLng(bytes(offset + 1)) << 16) Or CUInt(CInt(bytes(offset + 2)) << 8) Or CUInt(bytes(offset + 3))
        End Function

        Private Shared Function ReadUInt32LE(bytes As Byte(), offset As Integer) As UInteger
            Return CUInt(bytes(offset)) Or CUInt(CInt(bytes(offset + 1)) << 8) Or CUInt(CLng(bytes(offset + 2)) << 16) Or CUInt(CLng(bytes(offset + 3)) << 24)
        End Function

        Private Shared Sub WriteInt32BE(bytes As Byte(), offset As Integer, value As Integer)
            bytes(offset) = CByte((value >> 24) And &HFF)
            bytes(offset + 1) = CByte((value >> 16) And &HFF)
            bytes(offset + 2) = CByte((value >> 8) And &HFF)
            bytes(offset + 3) = CByte(value And &HFF)
        End Sub

        Private Shared Sub WriteUInt32BE(bytes As Byte(), offset As Integer, value As UInteger)
            bytes(offset) = CByte((value >> 24) And &HFFUI)
            bytes(offset + 1) = CByte((value >> 16) And &HFFUI)
            bytes(offset + 2) = CByte((value >> 8) And &HFFUI)
            bytes(offset + 3) = CByte(value And &HFFUI)
        End Sub

        Private Shared Function Crc32(bytes As Byte(), offset As Integer, count As Integer) As UInteger
            Dim crc As UInteger = &HFFFFFFFFUI
            For i = offset To offset + count - 1
                crc = crc Xor bytes(i)
                For bit = 0 To 7
                    If (crc And 1UI) <> 0UI Then
                        crc = (crc >> 1) Xor &HEDB88320UI
                    Else
                        crc >>= 1
                    End If
                Next
            Next
            Return Not crc
        End Function

        Private Shared Sub WriteUInt32Endian(bytes As Byte(), offset As Integer, value As UInteger, littleEndian As Boolean)
            If littleEndian Then
                bytes(offset) = CByte(value And &HFFUI)
                bytes(offset + 1) = CByte((value >> 8) And &HFFUI)
                bytes(offset + 2) = CByte((value >> 16) And &HFFUI)
                bytes(offset + 3) = CByte((value >> 24) And &HFFUI)
            Else
                bytes(offset) = CByte((value >> 24) And &HFFUI)
                bytes(offset + 1) = CByte((value >> 16) And &HFFUI)
                bytes(offset + 2) = CByte((value >> 8) And &HFFUI)
                bytes(offset + 3) = CByte(value And &HFFUI)
            End If
        End Sub

        Private Shared Sub WriteUInt16Endian(bytes As Byte(), offset As Integer, value As Integer, littleEndian As Boolean)
            If littleEndian Then
                bytes(offset) = CByte(value And &HFF)
                bytes(offset + 1) = CByte((value >> 8) And &HFF)
            Else
                bytes(offset) = CByte((value >> 8) And &HFF)
                bytes(offset + 1) = CByte(value And &HFF)
            End If
        End Sub

    End Class

End Namespace
