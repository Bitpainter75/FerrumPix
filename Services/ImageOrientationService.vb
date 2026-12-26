Imports System.IO
Imports System.Runtime.InteropServices
Imports Avalonia
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform
Imports SkiaSharp

Namespace Services

    ' Liest und korrigiert das EXIF-Orientation-Tag (Werte 1-8), das Kameras/Handys setzen,
    ' wenn Bildpixel physisch anders gespeichert werden als sie angezeigt werden sollen.
    Public NotInheritable Class ImageOrientationService
        Private Sub New()
        End Sub

        ' SKCodec.Create liest nur den Datei-Header (keine Pixel-Decodierung) - günstig genug,
        ' um bei jeder Thumbnail-Erzeugung/jedem Bildladen aufgerufen zu werden.
        Public Shared Function ReadOrigin(stream As Stream) As SKEncodedOrigin
            Try
                Using codec = SKCodec.Create(stream)
                    If codec Is Nothing Then Return SKEncodedOrigin.TopLeft
                    Return codec.EncodedOrigin
                End Using
            Catch
                Return SKEncodedOrigin.TopLeft
            End Try
        End Function

        Public Shared Function ReadOrigin(filePath As String) As SKEncodedOrigin
            Try
                Using stream = File.OpenRead(filePath)
                    Return ReadOrigin(stream)
                End Using
            Catch
                Return SKEncodedOrigin.TopLeft
            End Try
        End Function

        ' Liefert bei TopLeft dieselbe Instanz zurück (kein Alloc, kein Draw). Andernfalls ein
        ' neues SKBitmap mit der EXIF-Korrektur gebacken (Breite/Höhe bei 5/6/7/8 vertauscht).
        ' Aufrufer müssen das Ergebnis nur disposen, wenn es NICHT dieselbe Referenz wie "source" ist.
        Public Shared Function ApplyOrientation(source As SKBitmap, origin As SKEncodedOrigin) As SKBitmap
            If source Is Nothing OrElse origin = SKEncodedOrigin.TopLeft Then Return source

            Dim sw = source.Width
            Dim sh = source.Height
            Dim swapped = origin = SKEncodedOrigin.LeftTop OrElse origin = SKEncodedOrigin.RightTop OrElse
                          origin = SKEncodedOrigin.RightBottom OrElse origin = SKEncodedOrigin.LeftBottom
            Dim resultWidth = If(swapped, sh, sw)
            Dim resultHeight = If(swapped, sw, sh)

            Dim result = New SKBitmap(resultWidth, resultHeight, source.ColorType, source.AlphaType)
            Using canvas = New SKCanvas(result)
                canvas.Clear(SKColors.Transparent)
                Select Case origin
                    Case SKEncodedOrigin.TopRight            ' 2: horizontal spiegeln
                        canvas.Translate(sw, 0)
                        canvas.Scale(-1, 1)
                    Case SKEncodedOrigin.BottomRight          ' 3: 180 Grad drehen
                        canvas.Translate(sw, sh)
                        canvas.RotateDegrees(180)
                    Case SKEncodedOrigin.BottomLeft           ' 4: vertikal spiegeln
                        canvas.Translate(0, sh)
                        canvas.Scale(1, -1)
                    Case SKEncodedOrigin.LeftTop              ' 5: transponieren
                        canvas.RotateDegrees(90)
                        canvas.Scale(1, -1)
                    Case SKEncodedOrigin.RightTop             ' 6: 90 Grad im Uhrzeigersinn
                        canvas.Translate(sh, 0)
                        canvas.RotateDegrees(90)
                    Case SKEncodedOrigin.RightBottom          ' 7: transversal spiegeln
                        canvas.Translate(sh, sw)
                        canvas.RotateDegrees(270)
                        canvas.Scale(1, -1)
                    Case SKEncodedOrigin.LeftBottom           ' 8: 270 Grad im Uhrzeigersinn
                        canvas.Translate(0, sw)
                        canvas.RotateDegrees(270)
                End Select
                canvas.DrawBitmap(source, 0, 0)
            End Using
            Return result
        End Function

        ' Kompletter Decode-und-Korrektur-Vorgang für Stellen, die eine Avalonia-Bitmap brauchen.
        ' Der weit überwiegende Teil der Bilder braucht KEINE Korrektur (TopLeft) - für die wird
        ' sofort auf den nativen, schnellen Avalonia-Decoder zurückgefallen (New Bitmap(stream)),
        ' exakt wie vor der EXIF-Korrektur. Nur Bilder mit tatsächlich abweichender Orientierung
        ' nehmen den langsameren SKCodec-Pfad, und selbst der kopiert die Pixel direkt statt sie
        ' (wie in einer früheren Version) über einen PNG-Encode/Decode-Umweg zu schicken.
        ''' <paramref name="extraRotationDegrees"/>: zusaetzliche Viertel-Drehung NACH der
        ''' EXIF-Korrektur - fuer RAW-Dateien, deren Drehung im Sidecar steht statt in den Pixeln.
        ''' <paramref name="rawContainerPath"/>: Pfad der RAW-Datei, aus der dieser Strom stammt.
        ''' Traegt die eingebettete Vorschau kein eigenes Orientation-Tag, wird das des Containers
        ''' herangezogen (siehe RawPreviewOrigin) - sonst steht die Anzeige quer zur Entwicklung.
        ''' <paramref name="previewGeometry"/>: Geometrie aus RawPreviewGeometry.ForFile. Zeigt die
        ''' Vorschau denselben Ausschnitt wie die Entwicklung, tritt sie an die Stelle der Drehung.
        Public Shared Function LoadOrientedAvaloniaBitmap(stream As Stream, Optional extraRotationDegrees As Integer = 0,
                                                          Optional rawContainerPath As String = Nothing,
                                                          Optional previewGeometry As ImageAdjustments = Nothing) As Bitmap
            ' Den Inhalt EINMAL puffern und alle Decode-Wege daraus bedienen.
            ' Grund: SKCodec.Create(Stream) uebernimmt den Strom, und manche Codecs - allen voran
            ' WebP - schliessen ihn dabei sofort. Das spaetere stream.Seek fuer den Rueckfall warf
            ' dann ObjectDisposedException ("Cannot access a closed file"), womit sich WebP-Dateien
            ' im Editor gar nicht anzeigen liessen (gefunden durch die neue Pruefung
            ' "Anzeigebild aus dem Arbeitsbild stimmt mit dem separaten Decode ueberein").
            ' ImageProcessor.DecodeOriented hatte dieselbe Falle und loest sie genauso - der
            ' Anzeigeweg war nur nie nachgezogen worden.
            Dim data As SKData
            Try
                data = SKData.Create(stream)
            Catch
                data = Nothing
            End Try
            If data Is Nothing Then Return Nothing

            Using data
                Using codec = SKCodec.Create(data)
                    ' Ein JPEG mit unmoeglich grossem Rahmen nicht anlegen, auch nicht ueber den
                    ' Avalonia-Weg darunter (ImageProcessor.IsImplausibleJpegFrame).
                    If ImageProcessor.IsImplausibleJpegFrame(codec, data.Size) Then Return Nothing
                    If codec Is Nothing Then Return BitmapFromData(data)

                    Dim origin = codec.EncodedOrigin
                    If Not String.IsNullOrWhiteSpace(rawContainerPath) Then
                        origin = RawPreviewOrigin(rawContainerPath, origin, codec.Info.Width, codec.Info.Height)
                    End If
                    ' Ein abweichendes Farbprofil zwingt auf den Skia-Weg: Avalonias Decoder
                    ' (BitmapFromData) kennt kein Farbmanagement und zeigte ein Adobe-RGB- oder
                    ' Display-P3-Bild flau und farbverschoben. Der schnelle Weg bleibt fuer alles
                    ' andere unangetastet, und das ist die weit ueberwiegende Mehrheit.
                    Dim sourceProfile = ColorManagementService.EffectivePreviewProfile(codec.Info.ColorSpace, data, rawContainerPath)
                    Dim needsColorConversion = ColorManagementService.NeedsConversion(sourceProfile)
                    If origin = SKEncodedOrigin.TopLeft AndAlso NormalizeQuarterTurn(extraRotationDegrees) = 0 AndAlso
                       previewGeometry Is Nothing AndAlso Not needsColorConversion Then
                        Return BitmapFromData(data)
                    End If

                    Dim info = codec.Info
                    Dim decodeInfo = New SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                    Using original = New SKBitmap(decodeInfo)
                        Dim decodeResult = codec.GetPixels(decodeInfo, original.GetPixels())
                        If decodeResult <> SKCodecResult.Success AndAlso decodeResult <> SKCodecResult.IncompleteInput Then
                            Return BitmapFromData(data)
                        End If

                        Dim corrected = ApplyOrientation(original, origin)
                        Try
                            Dim fitsGeometry = previewGeometry IsNot Nothing AndAlso
                                RawPreviewGeometry.SameShape(corrected.Width, corrected.Height,
                                                             previewGeometry.SourceWidthPixels, previewGeometry.SourceHeightPixels)
                            Dim rotated = If(fitsGeometry, ImageProcessor.ApplyRecipeGeometry(corrected, previewGeometry),
                                             ApplyQuarterRotation(corrected, extraRotationDegrees))
                            Try
                                ' Nach der Geometrie, nicht davor: die Wandlung ist eine reine
                                ' Punktoperation, und nach dem Drehen liegt genau ein Puffer an.
                                Dim managed = ColorManagementService.ToSrgb(rotated, sourceProfile)
                                Try
                                    Dim shown = ToAvaloniaBitmapFast(managed)
                                    If fitsGeometry Then RawPreviewGeometry.NoteApplied(shown, previewGeometry)
                                    Return shown
                                Finally
                                    If Not Object.ReferenceEquals(managed, rotated) Then managed.Dispose()
                                End Try
                            Finally
                                If Not Object.ReferenceEquals(rotated, corrected) Then rotated.Dispose()
                            End Try
                        Finally
                            If Not Object.ReferenceEquals(corrected, original) Then corrected.Dispose()
                        End Try
                    End Using
                End Using
            End Using
        End Function

        ' ── Orientierung einer RAW-Datei aus ihrem TIFF-Kopf ──────────────────────
        ' Hintergrund (belegt an PENTAX .PEF und Sony .ARW): die in eine
        ' RAW-Datei eingebettete JPEG-Vorschau traegt haeufig KEIN eigenes Orientation-Tag - sie
        ' liegt so quer da, wie der Sensor sie aufgenommen hat. libraw dreht die Entwicklung
        ' dagegen selbst anhand des Tags im RAW-CONTAINER. Ergebnis: der Editor zeigte das Bild
        ' hochkant, Viewer und Kacheln quer - bei derselben Datei, ohne jedes Zutun des Nutzers.
        '
        ' Deshalb wird die Orientierung des Containers gelesen und auf die Vorschau angewandt.
        ' Die meisten RAW-Formate (PEF, ARW, NEF, CR2, DNG, RW2, ORF) sind TIFF-basiert; alles
        ' andere liefert schlicht TopLeft, also das bisherige Verhalten.

        Private Structure RawContainerInfo
            Public Origin As SKEncodedOrigin
            Public SensorWidth As Integer
            Public SensorHeight As Integer
        End Structure

        ''' <summary>Effektive Orientierung fuer eine aus einer RAW-Datei extrahierte Vorschau.
        '''
        ''' Reihenfolge: bringt die Vorschau ein eigenes Tag mit, gilt das (die Kamera hat sie dann
        ''' bewusst so beschriftet). Sonst zaehlt das Tag des Containers - aber nur, wenn die
        ''' Vorschau auch wirklich noch ungedreht ist. Manche Kameras betten eine BEREITS aufrecht
        ''' stehende Vorschau ohne Tag ein; die wuerde ein blindes Anwenden ein zweites Mal drehen.
        ''' Erkannt wird das am Seitenverhaeltnis: liegt die Vorschau so herum wie der ungedrehte
        ''' Sensor, muss noch gedreht werden - steht sie schon anders, ist es bereits geschehen.</summary>
        Public Shared Function RawPreviewOrigin(rawPath As String, previewOrigin As SKEncodedOrigin,
                                                previewWidth As Integer, previewHeight As Integer) As SKEncodedOrigin
            If previewOrigin <> SKEncodedOrigin.TopLeft Then Return previewOrigin
            If String.IsNullOrWhiteSpace(rawPath) OrElse previewWidth <= 0 OrElse previewHeight <= 0 Then Return previewOrigin

            Dim container = ReadRawContainerInfo(rawPath)
            If container.Origin = SKEncodedOrigin.TopLeft Then Return previewOrigin

            Dim tauscht = container.Origin = SKEncodedOrigin.LeftTop OrElse container.Origin = SKEncodedOrigin.RightTop OrElse
                          container.Origin = SKEncodedOrigin.RightBottom OrElse container.Origin = SKEncodedOrigin.LeftBottom
            If tauscht AndAlso container.SensorWidth > 0 AndAlso container.SensorHeight > 0 Then
                Dim sensorQuer = container.SensorWidth >= container.SensorHeight
                Dim previewLandscape = previewWidth >= previewHeight
                ' Vorschau steht schon anders herum als der Sensor -> sie wurde bereits gedreht.
                If sensorQuer <> previewLandscape Then Return previewOrigin
            End If
            Return container.Origin
        End Function

        ''' <summary>Die Ausrichtung, die der Container einer RAW selbst nennt, ohne Blick auf die
        ''' Vorschau; TopLeft, wenn er keine nennt.</summary>
        Friend Shared Function RawContainerOrigin(rawPath As String) As SKEncodedOrigin
            Return ReadRawContainerInfo(rawPath).Origin
        End Function

        ''' <summary>Der EXIF-Wert 1 bis 8, den die Datei selbst nennt; 0, wenn sie keinen traegt oder
        ''' sich nicht lesen laesst.</summary>
        Friend Shared Function ReadExifOrientation(path As String) As Integer
            Try
                For Each directory In ExifService.ReadMetadataDirectories(path).
                                          OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)()
                    Dim value As Integer
                    If MetadataExtractor.DirectoryExtensions.TryGetInt32(directory, &H112, value) AndAlso
                       value >= 1 AndAlso value <= 8 Then Return value
                Next
            Catch
            End Try
            Return 0
        End Function

        ''' <summary>Orientation (0x0112) und Sensormasse (0x0100/0x0101) aus der ersten IFD eines
        ''' TIFF-basierten RAW. Bei allem, was kein TIFF ist oder unterwegs nicht aufgeht: TopLeft.</summary>
        Private Shared Function ReadRawContainerInfo(path As String) As RawContainerInfo
            Dim result As RawContainerInfo
            result.Origin = SKEncodedOrigin.TopLeft
            Try
                Using fs = File.OpenRead(path)
                    Dim header(7) As Byte
                    If fs.Read(header, 0, 8) <> 8 Then Return result
                    Dim littleEndian As Boolean
                    If header(0) = &H49 AndAlso header(1) = &H49 Then
                        littleEndian = True
                    ElseIf header(0) = &H4D AndAlso header(1) = &H4D Then
                        littleEndian = False
                    ElseIf header(4) = &H66 AndAlso header(5) = &H74 AndAlso header(6) = &H79 AndAlso header(7) = &H70 Then
                        ' "ftyp": ein ISO-Media-Container, so baut Canon die CR3. Er hat keinen
                        ' TIFF-Kopf, die Drehung steht in einer eingebetteten EXIF-IFD0. Ohne diesen
                        ' Zweig galt jede CR3 als ungedreht, und die quer liegende eingebettete
                        ' Vorschau einer HOCHKANT aufgenommenen stand im Viewer quer (Nutzerbefund
                        ' an einer R6 Mark III, Issue #66).
                        fs.Close()
                        Return ReadIsoMediaContainerInfo(path)
                    Else
                        Return result
                    End If
                    ' 42 kennzeichnet TIFF. Manche Formate nutzen andere Magic-Werte (etwa 0x55 bei
                    ' Panasonic RW2) - deren IFD-Aufbau ist derselbe, deshalb nicht darauf bestehen.
                    Dim ifdOffset = CLng(ToU32(header, 4, littleEndian))
                    If ifdOffset <= 0 OrElse ifdOffset >= fs.Length Then Return result

                    fs.Position = ifdOffset
                    Dim countBuf(1) As Byte
                    If fs.Read(countBuf, 0, 2) <> 2 Then Return result
                    Dim entries = ToU16(countBuf, 0, littleEndian)
                    ' Ein Kopf mit tausenden Eintraegen ist kaputt oder kein TIFF - nicht weiterlesen.
                    If entries <= 0 OrElse entries > 512 Then Return result

                    Dim entry(11) As Byte
                    For i = 0 To entries - 1
                        If fs.Read(entry, 0, 12) <> 12 Then Exit For
                        Dim tag = ToU16(entry, 0, littleEndian)
                        Dim fieldType = ToU16(entry, 2, littleEndian)
                        ' Der Wert steht im Eintrag selbst, solange er in vier Bytes passt (SHORT/LONG).
                        Dim value As Long
                        If fieldType = 3 Then          ' SHORT
                            value = ToU16(entry, 8, littleEndian)
                        ElseIf fieldType = 4 Then      ' LONG
                            value = CLng(ToU32(entry, 8, littleEndian))
                        Else
                            Continue For
                        End If
                        Select Case tag
                            Case &H112 : result.Origin = ToEncodedOrigin(CInt(value))
                            Case &H100 : result.SensorWidth = CInt(Math.Min(value, Integer.MaxValue))
                            Case &H101 : result.SensorHeight = CInt(Math.Min(value, Integer.MaxValue))
                        End Select
                    Next
                End Using
            Catch
                result.Origin = SKEncodedOrigin.TopLeft
            End Try
            Return result
        End Function

        ''' <summary>Drehung und Sensormasse aus der EXIF-IFD0 eines ISO-Media-RAW (CR3), ueber den
        ''' Metadatenleser. Der kennt die Canon-Kisten, in denen sie steckt; selbst nachbauen hiesse,
        ''' die Kistenstruktur zu parsen. Bei allem, was nicht aufgeht: TopLeft, wie bisher.</summary>
        Private Shared Function ReadIsoMediaContainerInfo(path As String) As RawContainerInfo
            Dim result As RawContainerInfo
            result.Origin = SKEncodedOrigin.TopLeft
            Try
                For Each directory In ExifService.ReadMetadataDirectories(path).
                                          OfType(Of MetadataExtractor.Formats.Exif.ExifIfd0Directory)()
                    Dim orientation As Integer
                    If Not MetadataExtractor.DirectoryExtensions.TryGetInt32(directory, &H112, orientation) Then Continue For
                    result.Origin = ToEncodedOrigin(orientation)
                    Dim value As Integer
                    If MetadataExtractor.DirectoryExtensions.TryGetInt32(directory, &H100, value) Then result.SensorWidth = value
                    If MetadataExtractor.DirectoryExtensions.TryGetInt32(directory, &H101, value) Then result.SensorHeight = value
                    Exit For
                Next
            Catch
                result.Origin = SKEncodedOrigin.TopLeft
            End Try
            Return result
        End Function

        ' ACHTUNG: die Zwischenwerte MUESSEN Integer sein. In VB.NET ist "Byte << 8" ein No-Op
        ' (das Ergebnis bleibt ein Byte), was hier still falsche Zahlen liefern wuerde - dieselbe
        ' Falle hat schon die Metadatenkopie und die RAW-Vorschau zerlegt.
        Private Shared Function ToU16(buffer As Byte(), offset As Integer, littleEndian As Boolean) As Integer
            Dim a = CInt(buffer(offset))
            Dim b = CInt(buffer(offset + 1))
            Return If(littleEndian, (b << 8) Or a, (a << 8) Or b)
        End Function

        Private Shared Function ToU32(buffer As Byte(), offset As Integer, littleEndian As Boolean) As UInteger
            Dim a = CUInt(buffer(offset))
            Dim b = CUInt(buffer(offset + 1))
            Dim c = CUInt(buffer(offset + 2))
            Dim d = CUInt(buffer(offset + 3))
            Return If(littleEndian,
                      (d << 24) Or (c << 16) Or (b << 8) Or a,
                      (a << 24) Or (b << 16) Or (c << 8) Or d)
        End Function

        Private Shared Function ToEncodedOrigin(exifValue As Integer) As SKEncodedOrigin
            Select Case exifValue
                Case 1 : Return SKEncodedOrigin.TopLeft
                Case 2 : Return SKEncodedOrigin.TopRight
                Case 3 : Return SKEncodedOrigin.BottomRight
                Case 4 : Return SKEncodedOrigin.BottomLeft
                Case 5 : Return SKEncodedOrigin.LeftTop
                Case 6 : Return SKEncodedOrigin.RightTop
                Case 7 : Return SKEncodedOrigin.RightBottom
                Case 8 : Return SKEncodedOrigin.LeftBottom
                Case Else : Return SKEncodedOrigin.TopLeft
            End Select
        End Function

        ''' <summary>Winkel auf 0/90/180/270 normieren - alles andere kann eine Viertel-Drehung nicht
        ''' darstellen und gilt als "keine Drehung".</summary>
        Public Shared Function NormalizeQuarterTurn(degrees As Integer) As Integer
            Dim normalized = ((degrees Mod 360) + 360) Mod 360
            Return If(normalized = 90 OrElse normalized = 180 OrElse normalized = 270, normalized, 0)
        End Function

        ''' <summary>Dreht um ein Vielfaches von 90 Grad. Bei 0 kommt DIESELBE Instanz zurueck (kein
        ''' Alloc) - Aufrufer duerfen das Ergebnis nur disposen, wenn es eine andere Referenz ist.
        ''' Wird fuer die Drehung aus dem RAW-Sidecar gebraucht, die beim Anzeigen ueber die
        ''' EXIF-Korrektur gelegt wird (siehe RawSidecarService.ReadRotationDegrees).</summary>
        Public Shared Function ApplyQuarterRotation(source As SKBitmap, degrees As Integer) As SKBitmap
            If source Is Nothing Then Return source
            Dim normalized = NormalizeQuarterTurn(degrees)
            If normalized = 0 Then Return source

            Dim swapped = normalized = 90 OrElse normalized = 270
            Dim rw = If(swapped, source.Height, source.Width)
            Dim rh = If(swapped, source.Width, source.Height)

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
                canvas.DrawBitmap(source, 0, 0)
            End Using
            Return rotated
        End Function

        ''' <summary>Avalonia-Bitmap aus gepufferten Bilddaten - der Rueckfall, wenn keine
        ''' Orientierungskorrektur noetig oder moeglich ist. Eigener Strom je Aufruf, damit der
        ''' Puffer wiederverwendbar bleibt.</summary>
        Private Shared Function BitmapFromData(data As SKData) As Bitmap
            Using ms As New MemoryStream(data.ToArray())
                Return New Bitmap(ms)
            End Using
        End Function

        Public Shared Function LoadOrientedAvaloniaBitmap(filePath As String) As Bitmap
            Using stream = File.OpenRead(filePath)
                Return LoadOrientedAvaloniaBitmap(stream)
            End Using
        End Function

        ''' Wie LoadOrientedAvaloniaBitmap(filePath), erkennt aber Formate, die SkiaSharp nicht
        ''' selbst dekodiert, und reicht stattdessen deren aufbereiteten Strom herein: RAW über
        ''' RawPreviewService.ExtractPreviewWithFallback, PSD/PSB über PsdPreviewService,
        ''' HEIC/HEIF/AVIF über HeifDecodeService. Liefert Nothing, wenn daraus nichts zu holen war.
        '''
        ''' Zur Einordnung der drei RAW-Wege - sie sind bewusst verschieden:
        '''   * ANZEIGE (hier): schnelle eingebettete Vorschau; findet der Scanner nichts, stößt
        '''     ExtractPreviewWithFallback doch noch libraw an (etwa bei Leica-RAWs).
        '''   * RENDER/ARBEITSBILD (ImageProcessor.DecodeOriented): echte Entwicklung über libraw,
        '''     erst danach der Vorschau-Rückfall.
        '''   * SPEICHERN: die RAW-Datei ist nie Ziel - Export in eine neue Datei, Reglerstände ins
        '''     .fpxmp-Sidecar.
        ''' WICHTIG: das ist der ANZEIGE-Pfad des Editors (CurrentImage) - er ist von
        ''' ImageProcessor.OpenSourceStream (Render/Export) getrennt, beide muessen dieselben
        ''' Sonderformate kennen. Genau das fehlte fuer PSD: die Render-Pipeline konnte es,
        ''' der Editor zeigte trotzdem nichts.
        ''' <paramref name="applySidecarRotation"/>: legt bei RAW die Drehung aus dem .fpxmp-Sidecar
        ''' oben drauf. Richtig fuer jeden Weg, der das Bild EINFACH ANZEIGT (Filmstreifen,
        ''' Konfliktvorschau). FALSCH fuer den Editor: der laedt dasselbe Sidecar als Rezept und
        ''' dreht in seiner Render-Pipeline - beides zusammen ergaebe eine doppelte Drehung.
        Public Shared Function LoadOrientedAvaloniaBitmapAuto(filePath As String, Optional applySidecarRotation As Boolean = True) As Bitmap
            If FpxService.IsFpx(filePath) Then
                ' Ein Buendel ist kein dekodierbares Bild - das eingebettete Komposit zeigt den
                ' bearbeiteten Stand (derselbe Weg wie Thumbnail und Betrachter).
                Using stream = FpxService.ExtractComposite(filePath)
                    If stream Is Nothing Then Return Nothing
                    Return LoadOrientedAvaloniaBitmap(stream, 0)
                End Using
            End If
            If RawPreviewService.IsSupportedRaw(filePath) Then
                Using stream = RawPreviewService.ExtractPreviewWithFallback(filePath)
                    If stream Is Nothing Then Return Nothing
                    ' Eine im Viewer gedrehte RAW steckt ihre Drehung ins Sidecar, nicht in die Pixel.
                    Dim rotation = If(applySidecarRotation, RawSidecarService.ReadRotationDegrees(filePath), 0)
                    Return LoadOrientedAvaloniaBitmap(stream, rotation, rawContainerPath:=filePath)
                End Using
            End If
            If PsdPreviewService.IsSupportedPsd(filePath) Then
                ' PSD fuehrt als einziges dieser Formate eine Beistelldatei mit Drehung.
                Dim psdRotation = If(applySidecarRotation, RawSidecarService.ReadRotationDegrees(filePath), 0)
                Return ForeignToAvaloniaBitmap(filePath, psdRotation)
            End If
            ' HEIC/AVIF, JPEG XL, TIFF und ICO kennt Skia nicht. Ohne diese Zweige landeten sie beim
            ' Skia-Rueckfall unten - im Filmstreifen, in der Schnellvorschau der Galerie (Leertaste),
            ' im Konfliktdialog und im Editor blieb die Flaeche leer, waehrend die Kachel daneben
            ' ein Bild zeigte. Die Leser legen die Drehung aus der Datei selbst auf; also keine
            ' weitere Drehung. Ein Rezept daneben (RawSidecarService.HasRecipeBeside) rechnet nicht
            ' dieser Weg ein, sondern der Betrachter und die Kachel ueber die ganze Kette.
            If HeifDecodeService.IsSupportedHeif(filePath) OrElse JxlDecodeService.IsSupportedJxl(filePath) OrElse
               TiffPreviewService.IsSupportedTiff(filePath) OrElse IcoPreviewService.IsSupportedIco(filePath) Then
                Return ForeignToAvaloniaBitmap(filePath, 0)
            End If
            ' JPEG 2000 ebenso (Jpeg2000DecodeService).
            If Jpeg2000DecodeService.IsSupportedJpeg2000(filePath) Then Return ForeignToAvaloniaBitmap(filePath, 0)
            ' .kra und .ora: nur das Gesamtbild; fehlt es, bleibt die Flaeche leer statt die kleine
            ' Vorschau als volles Bild zu zeigen (LayeredArchivePreviewService).
            If LayeredArchivePreviewService.IsSupportedLayeredArchive(filePath) Then Return ForeignToAvaloniaBitmap(filePath, 0)
            ' Affinity: die eingebettete kleine Vorschau, mehr ist nicht lesbar.
            If AffinityPreviewService.IsSupportedAffinity(filePath) Then Return AffinityToAvaloniaBitmap(filePath)
            If SvgPreviewService.IsSupportedSvg(filePath) Then
                Using stream = SvgPreviewService.ExtractPreview(filePath)
                    Return If(stream IsNot Nothing, New Bitmap(stream), Nothing)
                End Using
            End If
            Return LoadOrientedAvaloniaBitmap(filePath)
        End Function

        ''' <summary>Ein Format mit eigenem Leser als Anzeigebild, direkt aus dem Bitmap statt ueber
        ''' einen PNG-Strom (siehe ForeignImageDecoder). Dieselben Pixel wie vorher: das Bitmap hat
        ''' genau die Form, die ToAvaloniaBitmapFast erwartet. Nothing, wenn der Leser nichts
        ''' liefert.</summary>
        Friend Shared Function ForeignToAvaloniaBitmap(filePath As String, extraRotationDegrees As Integer) As Bitmap
            Using decoded = ForeignImageDecoder.TryDecode(filePath)
                If decoded Is Nothing Then Return Nothing
                Dim rotated = ApplyQuarterRotation(decoded, extraRotationDegrees)
                Try
                    Return ToAvaloniaBitmapFast(rotated)
                Finally
                    If Not Object.ReferenceEquals(rotated, decoded) Then rotated.Dispose()
                End Try
            End Using
        End Function

        ''' <summary>Die eingebettete Vorschau einer Affinity-Datei als Anzeigebild, oder Nothing. Ein
        ''' eigener Weg, weil das Format mit Absicht nicht in ForeignImageDecoder steht (siehe
        ''' AffinityPreviewService).</summary>
        Friend Shared Function AffinityToAvaloniaBitmap(filePath As String) As Bitmap
            Using decoded = ForeignImageDecoder.ToDecodedFormOrNothing(AffinityPreviewService.TryDecode(filePath))
                Return If(decoded Is Nothing, Nothing, ToAvaloniaBitmapFast(decoded))
            End Using
        End Function

        ' Kopiert die dekodierten Pixel direkt in eine WriteableBitmap (Bgra8888/Premul passt
        ' exakt zum Decode-Format oben) - kein Kompressions-Umweg über PNG wie zuvor, deutlich
        ' schneller, da hier nur pro Zeile eine reine Speicherkopie stattfindet.
        Friend Shared Function ToAvaloniaBitmapFast(skBitmap As SKBitmap) As Bitmap
            Dim width = skBitmap.Width
            Dim height = skBitmap.Height
            Dim wb = New WriteableBitmap(New PixelSize(width, height), New Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul)
            Using fb = wb.Lock()
                ' Skia kopiert direkt in den Puffer, ohne Umweg ueber ein verwaltetes Feld. Ziel
                ' ist dasselbe Format wie die Quelle (Farbtyp, Alpha-Art, Farbraum), damit Skia
                ' nichts rechnet, sondern nur kopiert - genau wie die Schleife darunter.
                If skBitmap.ColorType = SKColorType.Bgra8888 Then
                    Using source = skBitmap.PeekPixels()
                        Dim target = New SKImageInfo(width, height, SKColorType.Bgra8888, skBitmap.AlphaType, skBitmap.ColorSpace)
                        If source IsNot Nothing AndAlso source.ReadPixels(target, fb.Address, fb.RowBytes) Then Return wb
                    End Using
                End If
                Dim srcStride = skBitmap.RowBytes
                Dim dstStride = fb.RowBytes
                Dim rowBytes = Math.Min(srcStride, dstStride)
                Dim srcBase = skBitmap.GetPixels()
                Dim buffer(rowBytes - 1) As Byte
                For y = 0 To height - 1
                    Marshal.Copy(IntPtr.Add(srcBase, y * srcStride), buffer, 0, rowBytes)
                    Marshal.Copy(buffer, 0, IntPtr.Add(fb.Address, y * dstStride), rowBytes)
                Next
            End Using
            Return wb
        End Function

        ''' <summary>Die Gegenrichtung: die Pixel einer Avalonia-Bitmap als Skia-Bitmap, Bgra8888
        ''' vormultipliziert mit Farbraum sRGB (Besitz beim Aufrufer), oder Nothing.
        '''
        ''' Frueher holten sich Pipette, Verzerren-Vorschau, Vollbild-Momentaufnahme, Anzeigebild im
        ''' Buendel und Einfuegen die Pixel, indem sie die Bitmap als PNG speicherten und mit Skia
        ''' wieder lasen - mit Avalonias voller Packstufe. Jetzt schreibt Avalonia direkt in das
        ''' Skia-Bitmap (Bitmap.CopyPixels mit einem Zielpuffer). Diese Fassung wandelt das
        ''' Pixelformat selbst um und zeichnet eine nicht lesbare Bitmap ueber ein Render-Ziel, deckt
        ''' also auch die Bitmaps ab, an denen unter Linux schon das Skalieren scheitert. Hat die
        ''' Quelle breitere Zeilen als der Puffer, wirft sie, statt falsch zu schreiben (dekompiliert
        ''' an 12.1: Bitmap.CopyPixelsCore prueft die Puffergroesse) - dann der alte Weg.
        '''
        ''' Das Ergebnis ist Byte fuer Byte dasselbe wie ueber PNG, auch bei halbtransparenten
        ''' Punkten (Pruefung "Avalonia-Bitmap zu Skia"). An einem Anzeigebild von 3072 x 2050
        ''' kostete der PNG-Weg rund 1,5 s, bei jeder der Stellen oben.
        '''
        ''' <paramref name="straightAlpha"/>: geradliniges statt vormultipliziertes Alpha, fuer ein
        ''' Bild, das gleich als PNG in eine Datei geht (PNG speichert geradlinig). Sonst ginge bei
        ''' fast durchsichtigen Punkten Farbe verloren, die die Quelle noch hatte.</summary>
        Friend Shared Function ToSkBitmap(source As Bitmap, Optional straightAlpha As Boolean = False) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim size = source.PixelSize
            If size.Width <= 0 OrElse size.Height <= 0 Then Return Nothing
            Dim result = New SKBitmap(New SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888,
                                                      If(straightAlpha, SKAlphaType.Unpremul, SKAlphaType.Premul),
                                                      SKColorSpace.CreateSrgb()))
            Try
                source.CopyPixels(New SkiaFramebuffer(result, source.Dpi, straightAlpha))
                Return result
            Catch ex As Exception
                result.Dispose()
                DiagnosticLogService.LogAlways("ToSkBitmap", $"CopyPixels abgelehnt ({ex.GetType().Name}), Rueckfall ueber PNG")
            End Try
            Try
                Using ms As New MemoryStream()
                    source.Save(ms, PngBitmapEncoderOptions.Default)
                    ms.Position = 0
                    Return SKBitmap.Decode(ms)
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Ein Skia-Bitmap als Zielpuffer fuer Bitmap.CopyPixels. Gesperrt werden muss
        ''' nichts: das Bitmap gehoert dem Aufrufer, und niemand sonst schreibt hinein.</summary>
        Private NotInheritable Class SkiaFramebuffer
            Implements ILockedFramebuffer

            Private ReadOnly _bitmap As SKBitmap
            Private ReadOnly _dpi As Vector
            Private ReadOnly _straightAlpha As Boolean

            Public Sub New(bitmap As SKBitmap, dpi As Vector, straightAlpha As Boolean)
                _bitmap = bitmap
                _dpi = dpi
                _straightAlpha = straightAlpha
            End Sub

            Public ReadOnly Property Address As IntPtr Implements ILockedFramebuffer.Address
                Get
                    Return _bitmap.GetPixels()
                End Get
            End Property

            Public ReadOnly Property Size As PixelSize Implements ILockedFramebuffer.Size
                Get
                    Return New PixelSize(_bitmap.Width, _bitmap.Height)
                End Get
            End Property

            Public ReadOnly Property RowBytes As Integer Implements ILockedFramebuffer.RowBytes
                Get
                    Return _bitmap.RowBytes
                End Get
            End Property

            Public ReadOnly Property Dpi As Vector Implements ILockedFramebuffer.Dpi
                Get
                    Return _dpi
                End Get
            End Property

            Public ReadOnly Property Format As PixelFormat Implements ILockedFramebuffer.Format
                Get
                    Return PixelFormat.Bgra8888
                End Get
            End Property

            Public ReadOnly Property AlphaFormat As AlphaFormat Implements ILockedFramebuffer.AlphaFormat
                Get
                    Return If(_straightAlpha, AlphaFormat.Unpremul, AlphaFormat.Premul)
                End Get
            End Property

            Public Sub Dispose() Implements IDisposable.Dispose
            End Sub
        End Class
    End Class

End Namespace
