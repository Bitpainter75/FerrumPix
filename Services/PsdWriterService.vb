Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Schreibt Photoshop-Dateien (.psd) MIT Ebenen. Das Gegenstueck zu PsdPreviewService, der nur
    ''' liest, und die Bruecke aus dem eigenen Projektformat hinaus: was in einer .fpx als Ebenenstapel
    ''' liegt, laesst sich damit an Photoshop, Affinity oder GIMP weiterreichen.
    '''
    ''' Aufbau der Datei, in dieser Reihenfolge:
    '''   Kopf (8BPS, Version 1, Kanaele, Hoehe, Breite, 8 Bit, Farbmodus RGB)
    '''   Farbmodus-Daten   - leer, RGB braucht keine Tabelle
    '''   Bildressourcen    - Aufloesung (1005), IPTC (1028), Farbprofil (1039, ab Werk sRGB), XMP (1060), eigener Rezeptblock
    '''   Ebenen-Sektion    - Ebenenverzeichnis und danach die Kanaldaten je Ebene
    '''   Bilddaten         - das fertige Gesamtbild, planar je Kanal
    '''
    ''' Mitgeschrieben werden EBENENMASKEN (als eigener Kanal, siehe PsdLayerInput.MaskPixels) und
    ''' GRUPPEN (als Klammer aus zwei Datensaetzen ohne Bildpunkte, siehe
    ''' PsdLayerInput.SectionType). Beides bleibt damit im Ziel anfassbar, statt in den Bildpunkten
    ''' festzustecken.
    '''
    ''' Das Gesamtbild am Ende ist NICHT verzichtbar. Photoshop nennt es "Maximale Kompatibilitaet",
    ''' und praktisch jedes fremde Programm zeigt genau dieses Bild an, statt die Ebenen selbst
    ''' zusammenzurechnen - der eigene Leser eingeschlossen. Ohne den Block bliebe die Datei fuer die
    ''' meisten Betrachter leer.
    '''
    ''' Bewusst nicht abgedeckt: Korrekturebenen, Textebenen und Effekte als solche. Photoshop legt
    ''' die je Art in einem eigenen, kaum dokumentierten Datensatz ab. Sie kommen deshalb als
    ''' Bildpunkte heraus - in der .fpx bleiben sie weiterhin veraenderbar, im PSD sind sie fest.
    ''' </summary>
    Public NotInheritable Class PsdWriterService

        Private Sub New()
        End Sub

        ''' Photoshop laesst je Seite 30000 Bildpunkte zu; darueber verlangt es das PSB-Format.
        Private Const MaxSide As Integer = 30_000

        ''' <summary>Eine Ebene, wie sie in die Datei soll. Die Bildpunkte liegen als eigenes Bitmap
        ''' vor, <see cref="Left"/>/<see cref="Top"/> sagen, wo es im Dokument sitzt.</summary>
        Public Class PsdLayerInput
            Public Property Name As String = ""
            Public Property Pixels As SKBitmap
            ''' <summary>Dieselben Bildpunkte mit 16 Bit je Kanal (Rgba16161616, Masse wie
            ''' <see cref="Pixels"/>), wenn es sie gibt. Gelesen nur in einer Datei mit 16 Bit;
            ''' fehlt es dort, werden die 8-Bit-Bildpunkte auf 16 Bit gespreizt.</summary>
            Public Property DeepPixels As SKBitmap
            Public Property Left As Integer
            Public Property Top As Integer
            Public Property OpacityPercent As Single = 100
            ''' Mischmethode in der Schreibweise von FerrumPix ("Normal", "Multiply" …).
            Public Property BlendMode As String = "Normal"
            Public Property ClipToLayerBelow As Boolean = False
            Public Property IsVisible As Boolean = True

            ''' <summary>Die Ebenenmaske als Alpha8-Raster, oder Nothing. 255 zeigt die Ebene, 0
            ''' versteckt sie - dieselbe Leserichtung wie in Photoshop, es wird nichts umgekehrt.
            '''
            ''' Sie geht als eigener Kanal in die Datei und bleibt dort ANFASSBAR. Die Alternative
            ''' waere, sie in die Bildpunkte zu rechnen: das Bild saehe genauso aus, liesse sich in
            ''' Photoshop aber nicht mehr zurueckdrehen - und genau das ist der Grund, warum jemand
            ''' eine Maske benutzt statt zu radieren.</summary>
            Public Property MaskPixels As SKBitmap
            ''' Lage der Maske im Dokument. Ihr Rechteck ist ein eigenes, unabhaengig vom Ebenenrechteck.
            Public Property MaskLeft As Integer
            Public Property MaskTop As Integer
            ''' Die Maske liegt bei, wirkt aber nicht - Photoshop zeigt sie dann durchgestrichen.
            Public Property MaskDisabled As Boolean = False

            Public ReadOnly Property HasMask As Boolean
                Get
                    Return MaskPixels IsNot Nothing AndAlso MaskPixels.Width > 0 AndAlso MaskPixels.Height > 0
                End Get
            End Property

            ''' <summary>0 für eine gewoehnliche Ebene, 1 fuer die Zeile einer offenen Gruppe, 2 fuer
            ''' eine zugeklappte, 3 fuer das untere Ende einer Gruppe.
            '''
            ''' Eine Gruppe ist im Format kein Behaelter, sondern eine KLAMMER aus zwei Datensaetzen
            ''' ohne Bildpunkte: unten die 3, oben die 1 oder 2 mit Namen, Deckkraft und
            ''' Mischmethode. Der Aufrufer legt sie in dieser Reihenfolge in die Liste, hier wird
            ''' nur geschrieben, was er anordnet.</summary>
            Public Property SectionType As Integer = 0

            ''' <summary>Der fertige Block "TySh" einer Textebene (siehe <see cref="PsdTextLayerWriter"/>),
            ''' oder Nothing für eine Bildebene. Die Bildpunkte gehen trotzdem mit: ein Leser ohne
            ''' Textmaschine zeigt sie.</summary>
            Public Property TextBlock As Byte()

            ''' <summary>Die Sperren, die Photoshop ebenso kennt: die Lage (bei FerrumPix
            ''' <c>IsLocked</c>, keine geometrische Änderung) und die transparenten Bildpunkte
            ''' (<c>LockTransparentPixels</c>). Sie gehen als Block "lspf" in die Datei, die
            ''' Transparenzsperre zusätzlich als Bit 0 der Ebenenmerkmale, wie Photoshop sie
            ''' schreibt.</summary>
            Public Property LockPosition As Boolean
            Public Property LockTransparency As Boolean

            ''' <summary>Eine Ebene ohne sichtbaren Inhalt, die trotzdem in die Datei gehört - ein
            ''' Text in durchsichtiger Farbe etwa, der als Textebene weiter bearbeitbar sein soll.
            ''' Sie bekommt wie eine Gruppenmarke ein leeres Rechteck und leere Kanäle; Pixels bleibt
            ''' Nothing. Ohne diese Angabe wird eine Ebene ohne Bildpunkte übergangen.</summary>
            Public Property IsEmptyContent As Boolean

            Public ReadOnly Property IsGroupMarker As Boolean
                Get
                    Return SectionType <> 0
                End Get
            End Property

            ''' Gruppenmarke oder leere Ebene: kein Rechteck, keine Bildpunkte.
            Friend ReadOnly Property HasNoPixels As Boolean
                Get
                    Return IsGroupMarker OrElse IsEmptyContent
                End Get
            End Property
        End Class

        ''' <summary>Schneidet eine Ebene eng um ihren sichtbaren Inhalt zu und liefert den Versatz
        ''' dazu. Nothing, wenn nichts darauf liegt.
        '''
        ''' In einer PSD ist das Rechteck einer Ebene so gross wie ihr Inhalt, nicht so gross wie das
        ''' Dokument. Wird eine volle Leinwand geschrieben, sieht das Bild zwar richtig aus - die
        ''' Bildpunkte sitzen ja an der richtigen Stelle -, aber jedes Programm, das die Ebene
        ''' anfasst, haelt sie fuer bildgross: Auswahlrahmen, Anfasser und Miniaturbild ziehen sich
        ''' ueber das ganze Bild. Beim Zurueckladen in FerrumPix war das sofort zu sehen.</summary>
        ''' <param name="outcome">Was geschehen ist. Nur bei <see cref="CropOutcome.Cropped"/>
        ''' kommt ein neues Bitmap zurück, sonst Nothing - und der Aufrufer muss die drei übrigen
        ''' Fälle unterscheiden: einmal ist das Original richtig, einmal gibt es nichts zu zeigen,
        ''' einmal ließ es sich nicht lesen. Früher kam für alle drei dasselbe Nothing, und jedes Mal
        ''' wurde die bildgroße Leinwand geschrieben.</param>
        Friend Shared Function CropToContent(source As SKBitmap, ByRef offsetX As Integer, ByRef offsetY As Integer,
                                             ByRef outcome As CropOutcome) As SKBitmap
            outcome = CropOutcome.Failed
            If source Is Nothing OrElse source.Width < 1 OrElse source.Height < 1 Then Return Nothing

            Dim width = source.Width
            Dim height = source.Height
            Dim buffer = ReadRgbaUnpremul(source)
            If buffer Is Nothing Then Return Nothing

            Dim minX = width, minY = height, maxX = -1, maxY = -1
            For y = 0 To height - 1
                Dim rowStart = y * width * 4
                For x = 0 To width - 1
                    If buffer(rowStart + x * 4 + 3) <> 0 Then
                        If x < minX Then minX = x
                        If x > maxX Then maxX = x
                        If y < minY Then minY = y
                        If y > maxY Then maxY = y
                    End If
                Next
            Next

            ' Vollstaendig durchsichtig: es gibt nichts zu schreiben.
            If maxX < minX OrElse maxY < minY Then
                outcome = CropOutcome.Empty
                Return Nothing
            End If

            Dim cropWidth = maxX - minX + 1
            Dim cropHeight = maxY - minY + 1
            If cropWidth = width AndAlso cropHeight = height Then
                offsetX = 0
                offsetY = 0
                outcome = CropOutcome.Unchanged
                Return Nothing  ' nichts zuzuschneiden, der Aufrufer nimmt das Original
            End If

            Dim cropped = New SKBitmap(New SKImageInfo(cropWidth, cropHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul))
            Dim target(cropWidth * cropHeight * 4 - 1) As Byte
            For y = 0 To cropHeight - 1
                Array.Copy(buffer, ((minY + y) * width + minX) * 4, target, y * cropWidth * 4, cropWidth * 4)
            Next
            Runtime.InteropServices.Marshal.Copy(target, 0, cropped.GetPixels(), target.Length)

            offsetX = minX
            offsetY = minY
            outcome = CropOutcome.Cropped
            Return cropped
        End Function

        ''' <summary>Ergebnis von <see cref="CropToContent"/>.</summary>
        Friend Enum CropOutcome
            ''' Zugeschnitten; das neue Bitmap gehört dem Aufrufer.
            Cropped
            ''' Der Inhalt reicht an alle vier Ränder, das Original ist schon richtig.
            Unchanged
            ''' Kein einziger sichtbarer Bildpunkt.
            Empty
            ''' Die Bildpunkte ließen sich nicht lesen.
            Failed
        End Enum

        ''' <summary>Die Bildpunkte als RGBA ohne vormultiplizierte Deckung, vier Byte je Punkt,
        ''' oder Nothing, wenn sie sich nicht lesen lassen.
        '''
        ''' Über eine einheitliche Zielform gehen, statt auf das Eingangsformat zu vertrauen: die
        ''' Ebenen kommen aus verschiedenen Ecken der Pipeline, mal Rgba, mal Bgra. Gelingt der
        ''' direkte Weg nicht, wird über eine Kopie in Rgba8888 gewandelt; erst wenn auch das
        ''' scheitert, ist es ein Fehler, und der wird protokolliert statt verschluckt.</summary>
        Private Shared Function ReadRgbaUnpremul(bmp As SKBitmap) As Byte()
            Dim width = bmp.Width
            Dim height = bmp.Height
            Dim buffer(width * height * 4 - 1) As Byte
            Dim info = New SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul)
            If TryReadPixels(bmp, info, buffer) Then Return buffer
            Using copy = ImageProcessor.CopyBitmap(bmp, SKColorType.Rgba8888)
                If copy IsNot Nothing AndAlso TryReadPixels(copy, info, buffer) Then Return buffer
            End Using
            DiagnosticLogService.LogAlways("PsdWriter.ReadPixels",
                                           $"Bildpunkte nicht lesbar: {width}x{height}, {bmp.ColorType}, {bmp.AlphaType}")
            Return Nothing
        End Function

        Private Shared Function TryReadPixels(bmp As SKBitmap, info As SKImageInfo, buffer As Byte()) As Boolean
            Dim handle = Runtime.InteropServices.GCHandle.Alloc(buffer, Runtime.InteropServices.GCHandleType.Pinned)
            Try
                Using pixmap = bmp.PeekPixels()
                    If pixmap Is Nothing Then Return False
                    Return pixmap.ReadPixels(info, handle.AddrOfPinnedObject(), info.Width * 4)
                End Using
            Finally
                handle.Free()
            End Try
        End Function

        ''' <summary>Uebersetzt die Mischmethoden von FerrumPix in die Vierzeichenschluessel von
        ''' Photoshop. Was hier fehlt, wird als "norm" geschrieben - die Bildpunkte der Ebene stimmen
        ''' dann trotzdem, nur das Zusammenrechnen weicht ab. Deshalb traegt das Gesamtbild am Ende
        ''' der Datei immer das Ergebnis, das FerrumPix selbst gerechnet hat.</summary>
        Private Shared ReadOnly BlendKeys As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {
            {"Normal", "norm"}, {"Multiply", "mul "}, {"Screen", "scrn"}, {"Overlay", "over"},
            {"Darken", "dark"}, {"Lighten", "lite"}, {"ColorDodge", "div "}, {"ColorBurn", "idiv"},
            {"HardLight", "hLit"}, {"SoftLight", "sLit"}, {"PsdSoftLight", "sLit"}, {"Difference", "diff"}, {"Exclusion", "smud"},
            {"Hue", "hue "}, {"Saturation", "sat "}, {"Color", "colr"}, {"Luminosity", "lum "},
            {"LinearDodge", "lddg"}, {"LinearBurn", "lbrn"}, {"VividLight", "vLit"}, {"LinearLight", "lLit"},
            {"PinLight", "pLit"}, {"HardMix", "hMix"}, {"Subtract", "fsub"}, {"Divide", "fdiv"},
            {"LighterColor", "lgCl"}, {"DarkerColor", "dkCl"},
            {"Add", "lddg"}, {"Plus", "lddg"}
        }

        ''' <summary>Schreibt Gesamtbild und Ebenen als .psd. Liefert False, wenn die Masse ausserhalb
        ''' dessen liegen, was das Format zulaesst, oder das Schreiben fehlschlaegt.
        ''' <paramref name="layers"/> darf leer sein - dann entsteht eine Datei mit einer einzigen
        ''' Hintergrundebene aus dem Gesamtbild.</summary>
        ''' <param name="recipe">Der eigene Zusatzblock aus PsdRecipeService: die vollstaendige
        ''' Bearbeitung, damit FerrumPix seine eigene Datei spaeter wieder mit Text als Text oeffnen
        ''' kann. Fremde Programme ueberspringen ihn. Nothing = keinen schreiben.</param>
        ''' <param name="resolutionDpi">Die Aufloesung in Punkten je Zoll, 0 = keine schreiben (dann
        ''' nimmt jedes Programm seine Vorgabe, Photoshop 72).</param>
        ''' <param name="xmp">Das XMP-Paket der Quelle, Nothing = keins schreiben.</param>
        ''' <param name="deepComposite">Das Gesamtbild mit 16 Bit je Kanal (Rgba16161616, Masse wie
        ''' <paramref name="composite"/>). Damit entsteht eine Datei mit 16 Bit: Kopf, Gesamtbild
        ''' und jede Ebene tragen dann 16 Bit, die Ebenen stehen im Zusatzblock "Lr16" und sind mit
        ''' ZIP und Vorhersage gepackt, so wie Photoshop solche Dateien selbst schreibt.</param>
        ''' <param name="iccProfile">Das Farbprofil, in dem die Punkte stehen (Ressource 1039);
        ''' Nothing: sRGB.</param>
        ''' <param name="layerBlock">Die Ebenen schon gepackt (<see cref="LayerBlock"/>); dann bleibt
        ''' <paramref name="layers"/> unbeachtet.</param>
        ''' <param name="iptc">Der IPTC-Block der Quelle, Nothing = keinen schreiben.</param>
        ''' <param name="outcome">Nimmt die Art des Fehlers auf, wenn das Schreiben scheitert.</param>
        Public Shared Function Save(filePath As String, composite As SKBitmap,
                                    layers As IList(Of PsdLayerInput),
                                    Optional recipe As Byte() = Nothing,
                                    Optional resolutionDpi As Double = 0,
                                    Optional xmp As Byte() = Nothing,
                                    Optional deepComposite As SKBitmap = Nothing,
                                    Optional iccProfile As Byte() = Nothing,
                                    Optional layerBlock As LayerBlock = Nothing,
                                    Optional iptc As Byte() = Nothing,
                                    Optional outcome As ImageProcessor.SaveOutcome = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(filePath) OrElse composite Is Nothing Then Return False
            If composite.Width < 1 OrElse composite.Height < 1 Then Return False
            If composite.Width > MaxSide OrElse composite.Height > MaxSide Then Return False
            If deepComposite IsNot Nothing Then
                If deepComposite.ColorType <> SKColorType.Rgba16161616 OrElse
                   deepComposite.Width <> composite.Width OrElse deepComposite.Height <> composite.Height Then Return False
                Return SaveDeep(filePath, deepComposite, layers, recipe, resolutionDpi, xmp, iccProfile, layerBlock, iptc, outcome)
            End If

            Dim usable As New List(Of PsdLayerInput)()
            If layers IsNot Nothing Then
                For Each layer In layers
                    If layer Is Nothing Then Continue For
                    ' Eine Gruppenmarke hat von sich aus keine Bildpunkte und geht trotzdem mit -
                    ' ohne sie waere die Gruppe im Ziel nur eine Reihe loser Ebenen.
                    If Not layer.HasNoPixels Then
                        If layer.Pixels Is Nothing Then Continue For
                        If layer.Pixels.Width < 1 OrElse layer.Pixels.Height < 1 Then Continue For
                    End If
                    usable.Add(layer)
                Next
            End If

            ' Erst vollstaendig in den Arbeitsspeicher, dann in einem Zug auf die Platte: die Laengen
            ' der Ebenen-Sektion stehen VOR ihrem Inhalt und sind erst bekannt, wenn er gebaut ist.
            Try
                ' Der Ebenenblock steht VOR dem Gesamtbild und braucht trotzdem schon dessen
                ' Alpha-Markierung. Die Kanaele werden deshalb hier einmal zerlegt und beim
                ' Schreiben des Gesamtbilds weiterverwendet, statt das Bild zweimal umzurechnen.
                ' Der Preis dafuer: sie stehen waehrend des ganzen Ebenenblocks im Speicher,
                ' also vier Byte je Bildpunkt zusaetzlich zu dessen eigenem Puffer.
                Dim compositePlanes = ExtractPlanes(composite)
                ' Wie jedes atomare Schreiben (ImageProcessor.WriteFileAtomic): durch einen
                ' symbolischen Verweis hindurch, die Zugriffsrechte der alten Datei behalten, und
                ' eine EIGENE Nachbardatei je Auftrag. Ein fester Name ("ziel.psd.tmp") teilten sich
                ' zwei gleichzeitige Speicherungen derselben Datei, auch über zwei Verweise darauf:
                ' die eine schriebe in die halbe Datei der anderen oder nähme sie ihr weg.
                ImageProcessor.WriteFileAtomic(filePath,
                    Sub(fs)
                        WriteHeader(fs, composite.Width, composite.Height, 8)
                        WriteU32(fs, 0)  ' Farbmodus-Daten: keine
                        WriteImageResources(fs, recipe, resolutionDpi, xmp, iptc, iccProfile)
                        If layerBlock IsNot Nothing Then
                            WriteLayerSection(fs, layerBlock, HasTransparentPixels(compositePlanes))
                        Else
                            WriteLayerSection(fs, usable, HasTransparentPixels(compositePlanes))
                        End If
                        WriteMergedImage(fs, composite.Width, composite.Height, compositePlanes)
                    End Sub)
                Return True
            Catch ex As Exception
                ' Die Nachbardatei räumt WriteFileAtomic im Fehlerfall selbst weg.
                DiagnosticLogService.LogException("PsdWriter.Save", ex)
                outcome?.NoteFailure(ex)
                Return False
            End Try
        End Function

        ' ── Kopf ─────────────────────────────────────────────────────────────────

        Private Shared Sub WriteHeader(fs As Stream, width As Integer, height As Integer, depth As Integer)
            fs.Write(Encoding.ASCII.GetBytes("8BPS"), 0, 4)
            WriteU16(fs, 1)          ' Version 1 = PSD
            For i = 1 To 6           ' sechs Nullbytes, vom Format so verlangt
                fs.WriteByte(0)
            Next
            WriteU16(fs, 4)          ' Kanaele: R, G, B und Transparenz
            WriteU32(fs, height)
            WriteU32(fs, width)
            WriteU16(fs, depth)      ' Bit je Kanal: 8 oder 16
            WriteU16(fs, 3)          ' Farbmodus RGB
        End Sub

        ''' <summary>Kennung der Bildressource fuer das ICC-Farbprofil des Dokuments.</summary>
        Private Const ResolutionResourceId As Integer = 1005
        Private Const IptcResourceId As Integer = 1028
        Private Const IccProfileResourceId As Integer = 1039
        Private Const VersionInfoResourceId As Integer = 1057
        Private Const XmpResourceId As Integer = 1060

        ''' <summary>Ressource 1057, die Versionsangabe: Version 1, ob das Gesamtbild echt ist (hier
        ''' immer, es wird stets das fertige Bild eingebettet), Name des schreibenden und des
        ''' lesenden Programms, Dateiversion 1. Ein Leser, der das Gesamtbild nur nimmt, wenn es so
        ''' gekennzeichnet ist, findet die Kennzeichnung damit vor, statt raten zu müssen.</summary>
        Friend Shared Function BuildVersionInfo() As Byte()
            Using ms As New MemoryStream()
                WriteU32(ms, 1)
                ms.WriteByte(1)
                For Each name In {"FerrumPix", "FerrumPix"}
                    WriteU32(ms, name.Length)
                    For Each ch In name
                        WriteU16(ms, AscW(ch))
                    Next
                Next
                WriteU32(ms, 1)
                Return ms.ToArray()
            End Using
        End Function

        ''' <summary>Die Bildressourcen: IMMER ein Farbprofil (1039), dazu der eigene Block, wenn es
        ''' einen gibt.
        '''
        ''' DAS PROFIL, WEIL DIE PUNKTE IN IHM STEHEN: ohne <paramref name="iccProfile"/> ist alles, was
        ''' hier geschrieben wird, vorher nach sRGB gebracht. Ohne Profil nimmt Photoshop den
        ''' eingestellten Arbeitsfarbraum an, und wer dort Adobe RGB eingestellt hat, sah jede
        ''' exportierte Datei zu kraeftig. Das sRGB-Profil baut SrgbIccProfile; FerrumPix erkennt es beim
        ''' Wiederoeffnen als sRGB und rechnet nichts um. Mit <paramref name="iccProfile"/> (Punkte in
        ''' einem anderen Farbraum, etwa die Ebenenausgabe der Arbeitsflaeche) kommt dieses Profil in die
        ''' Ressource; laut Spezifikation (Adobe Photoshop File Formats, Image Resource IDs) enthaelt
        ''' 1039 "the raw bytes of an ICC format profile".</summary>
        Private Shared Sub WriteImageResources(fs As Stream, recipe As Byte(), resolutionDpi As Double, xmp As Byte(),
                                               iptc As Byte(), iccProfile As Byte())
            ' Aufsteigend nach Nummer, wie Photoshop selbst sie ablegt.
            Dim blocks As New List(Of (Id As Integer, Data As Byte()))()
            If resolutionDpi > 0 Then blocks.Add((ResolutionResourceId, BuildResolutionInfo(resolutionDpi)))
            If iptc IsNot Nothing AndAlso iptc.Length > 0 Then blocks.Add((IptcResourceId, iptc))
            blocks.Add((IccProfileResourceId, If(iccProfile, SrgbIccProfile.Bytes())))
            blocks.Add((VersionInfoResourceId, BuildVersionInfo()))
            If xmp IsNot Nothing AndAlso xmp.Length > 0 Then blocks.Add((XmpResourceId, xmp))
            If recipe IsNot Nothing AndAlso recipe.Length > 0 Then blocks.Add((PsdRecipeService.ResourceId, recipe))

            ' Je Block: Signatur, Kennung, leerer Name (auf gerade Laenge gefuellt), Laenge, Daten.
            ' Die Daten selbst werden ebenfalls auf gerade Laenge aufgefuellt.
            Dim total = 0L
            For Each block In blocks
                total += 4 + 2 + 2 + 4 + block.Data.Length + (block.Data.Length And 1)
            Next
            WriteU32(fs, total)
            For Each block In blocks
                fs.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
                WriteU16(fs, block.Id)
                fs.WriteByte(0)  ' Namenslaenge 0 …
                fs.WriteByte(0)  ' … und das Fuellbyte auf gerade Laenge
                WriteU32(fs, block.Data.Length)
                fs.Write(block.Data, 0, block.Data.Length)
                If (block.Data.Length And 1) <> 0 Then fs.WriteByte(0)
            Next
        End Sub

        ''' <summary>Ressource 1005, 16 Byte: waagerecht die Aufloesung als Festkomma 16.16, ihre
        ''' Einheit (1 = Punkte je Zoll) und die Einheit fuer die Breite (1 = Zoll), dann dasselbe
        ''' senkrecht. Beide Richtungen gleich, die Quelle kennt hier ohnehin nur eine.</summary>
        Friend Shared Function BuildResolutionInfo(dpi As Double) As Byte()
            Dim fixedValue = CInt(Math.Round(Math.Min(Math.Max(dpi, 1.0), 30000.0) * 65536.0))
            Using ms As New MemoryStream()
                For direction = 0 To 1
                    WriteU32(ms, fixedValue)
                    WriteU16(ms, 1)
                    WriteU16(ms, 1)
                Next
                Return ms.ToArray()
            End Using
        End Function

        ' ── Ebenen-Sektion ───────────────────────────────────────────────────────

        ''' <summary>Baut das Ebenenverzeichnis samt Kanaldaten und schreibt es mit den beiden
        ''' vorangestellten Laengen. Ohne Ebenen bleibt die Sektion leer - eine Laenge 0 ist gueltig
        ''' und heisst "nur ein Gesamtbild".</summary>
        Private Shared Sub WriteLayerSection(fs As Stream, layers As IList(Of PsdLayerInput),
                                             mergedImageHasTransparency As Boolean,
                                             Optional deep As Boolean = False)
            If layers.Count = 0 Then
                WriteU32(fs, 0)
                Return
            End If
            Using block = BuildLayerBlock(layers, deep)
                WriteLayerSection(fs, block, mergedImageHasTransparency)
            End Using
        End Sub

        ''' <summary>Wie oben mit einem fertigen Block; die Tiefe gibt der Block vor. Was nicht in die
        ''' Laengenfelder einer PSD (32 Bit) passt, wirft (das waere eine PSB).</summary>
        Private Shared Sub WriteLayerSection(fs As Stream, block As LayerBlock, mergedImageHasTransparency As Boolean)
            Dim padded = block.InfoLength
            If padded + 4 + 4 + 12 > UInteger.MaxValue Then Throw New InvalidDataException("Ebenen zu gross fuer eine PSD")
            If block.Deep Then
                ' Bei 16 Bit bleibt die Ebenen-Info am Standardplatz LEER, und die Ebenen
                ' stehen mit demselben Aufbau im Zusatzblock "Lr16" hinter der globalen
                ' Maske. So schreibt Photoshop es selbst, und so sucht der eigene Leser
                ' (PsdLayerReader.SeekLayerCount).
                WriteU32(fs, 4 + 4 + 12 + padded)
                WriteU32(fs, 0)  ' Ebenen-Info: leer
                WriteU32(fs, 0)  ' globale Ebenenmaske: keine
                fs.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
                fs.Write(Encoding.ASCII.GetBytes("Lr16"), 0, 4)
                WriteU32(fs, padded)
                block.WriteInfo(fs, mergedImageHasTransparency)
                Return
            End If
            WriteU32(fs, padded + 4 + 4)
            WriteU32(fs, padded)
            block.WriteInfo(fs, mergedImageHasTransparency)
            WriteU32(fs, 0)  ' globale Ebenenmaske: keine
        End Sub

        ''' <summary>Das Ebenenverzeichnis samt Kanaldaten im Speicher.</summary>
        Private Shared Function BuildLayerBlock(layers As IList(Of PsdLayerInput), deep As Boolean) As LayerBlock
            Dim block As New LayerBlock(deep)
            For Each layer In layers
                block.Add(layer)
            Next
            Return block
        End Function

        ''' <summary>
        ''' Das Ebenenverzeichnis, Ebene fuer Ebene aufgebaut: <see cref="Add"/> packt die Kanaele einer
        ''' Ebene sofort und haelt danach nur noch ihren Verzeichniseintrag und die gepackten Daten; die
        ''' Bildpunkte der Ebene darf der Aufrufer gleich danach freigeben. Mit
        ''' <c>spoolToDisk</c> liegen die gepackten Daten in einer Zwischendatei, die mit dem Block
        ''' verschwindet; dann haengt der Speicher nicht an der Zahl der Ebenen (Ebenenausgabe der
        ''' Arbeitsflaeche, Plan ZUSAMMENFUEGEN.md Punkt 11).
        '''
        ''' Geschrieben wird genau, was frueher in einem Stueck entstand: Ebenenzahl, alle
        ''' Verzeichniseintraege, alle Kanaldaten in derselben Reihenfolge, auf vier Bytes aufgefuellt.
        ''' </summary>
        Public NotInheritable Class LayerBlock
            Implements IDisposable

            Private ReadOnly _records As New MemoryStream()
            Private ReadOnly _channels As Stream

            ''' <param name="littleEndian">Fuer den Block eines TIFF mit der Bytefolge "II": alle Zahlen
            ''' und Kennungen liegen dort umgekehrt wie in einer PSD, denn Photoshop liest den Block in der
            ''' Bytefolge der TIFF-Datei; nur die Bildwerte bleiben wie in der PSD. Nur mit 16 Bit je Kanal.</param>
            Public Sub New(deep As Boolean, Optional spoolToDisk As Boolean = False, Optional littleEndian As Boolean = False)
                If littleEndian AndAlso Not deep Then Throw New NotSupportedException("TIFF-Ebenen nur mit 16 Bit")
                Me.Deep = deep
                Me.LittleEndian = littleEndian
                If spoolToDisk Then
                    _channels = New FileStream(IO.Path.Combine(IO.Path.GetTempPath(), "ferrumpix-layers-" & Guid.NewGuid().ToString("N") & ".tmp"),
                                               FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose)
                Else
                    _channels = New MemoryStream()
                End If
            End Sub

            ''' <summary>Ob die Ebenen 16 Bit je Kanal tragen.</summary>
            Public ReadOnly Property Deep As Boolean

            ''' <summary>Ob der Block fuer ein TIFF in der Bytefolge "II" gebaut ist.</summary>
            Public ReadOnly Property LittleEndian As Boolean

            Public Property Count As Integer

            ''' <summary>Packt die Kanaele der Ebene und haengt Eintrag und Daten an. Je Ebene vier
            ''' Bloecke in der Reihenfolge Transparenz, Rot, Gruen, Blau, und ein fuenfter mit Maske.</summary>
            Public Sub Add(layer As PsdLayerInput)
                Dim packed = If(Deep, PackLayerChannelsDeep(layer, LittleEndian), PackLayerChannels(layer))
                If LittleEndian Then
                    Using record As New MemoryStream()
                        WriteLayerRecord(record, layer, packed)
                        Dim swapped = SwapLayerRecord(record.ToArray())
                        _records.Write(swapped, 0, swapped.Length)
                    End Using
                Else
                    WriteLayerRecord(_records, layer, packed)
                End If
                For Each channel In packed
                    _channels.Write(channel, 0, channel.Length)
                Next
                Count += 1
            End Sub

            ''' <summary>Laenge des Verzeichnisses samt Ebenenzahl, auf ein Vielfaches von vier
            ''' aufgefuellt (die Fuellbytes zaehlen mit).</summary>
            Public ReadOnly Property InfoLength As Long
                Get
                    Return (2L + _records.Length + _channels.Length + 3L) And Not 3L
                End Get
            End Property

            ''' <summary>Schreibt das Verzeichnis nach <paramref name="target"/>.</summary>
            Public Sub WriteInfo(target As Stream, mergedImageHasTransparency As Boolean)
                ' Das Vorzeichen gehoert NICHT in den Dateikopf: dort ist die Kanalzahl immer
                ' positiv. Im Ebenen-Info-Block bedeutet eine negative Ebenenzahl dagegen, dass
                ' der erste Alpha-Kanal des Gesamtbilds dessen Transparenz enthaelt (PSD-Spez.).
                ' Ohne die Kennzeichnung deuten Programme, die nur das Composite lesen, ihn als
                ' gewoehnlichen Zusatzkanal statt als Transparenz.
                Dim signedCount = If(mergedImageHasTransparency, -Count, Count)
                If LittleEndian Then
                    target.WriteByte(CByte(signedCount And &HFF))
                    target.WriteByte(CByte((signedCount >> 8) And &HFF))
                Else
                    WriteU16(target, signedCount)
                End If
                _records.Position = 0
                _records.CopyTo(target)
                _channels.Position = 0
                _channels.CopyTo(target)
                _channels.Position = _channels.Length
                ' Das Verzeichnis wird auf ein Vielfaches von vier aufgefuellt, die Fuellbytes
                ' zaehlen zur Laenge. Die Spezifikation verlangt nur eine gerade Laenge, Photoshop
                ' haelt in seinen eigenen Dateien aber die Viererteilung, und manche Leser gehen in
                ' Viererschritten weiter.
                For i = 2L + _records.Length + _channels.Length + 1L To InfoLength
                    target.WriteByte(0)
                Next
            End Sub

            ''' <summary>Laenge des Ebenenblocks fuer Tag 37724 (<see cref="WriteTiffImageSourceData"/>).</summary>
            Public ReadOnly Property TiffImageSourceDataLength As Long
                Get
                    Return TiffSignature.Length + 1 + 4 + 4 + 4 + InfoLength
                End Get
            End Property

            ''' <summary>Der Ebenenblock einer TIFF-Datei (Tag 37724, ImageSourceData; Adobe Photoshop TIFF
            ''' Technical Notes, 2002): die Kennung "Adobe Photoshop Document Data Block" mit Nullbyte,
            ''' danach ein Block "8BIM", Art, Laenge (auf vier Bytes aufgefuellt) mit demselben
            ''' Ebenenverzeichnis wie in der PSD, alles in der Bytefolge der TIFF-Datei ("II", also
            ''' "MIB8" und so weiter). Die Art ist "Layr" bei 8 Bit und "Lr16" bei 16 Bit; so
            ''' unterscheiden Leser die Tiefe der Ebenen (der PSD-Leser von GIMP nimmt fuer "Layr" 8 Bit,
            ''' fuer "Lr16" 16 Bit). Das sichtbare Bild des TIFF ist davon unabhaengig.</summary>
            Public Sub WriteTiffImageSourceData(target As Stream)
                If Not LittleEndian Then Throw New InvalidOperationException("Ebenenblock nicht in der Bytefolge des TIFF")
                Dim signature = Encoding.ASCII.GetBytes(TiffSignature)
                target.Write(signature, 0, signature.Length)
                target.WriteByte(0)
                Using head As New MemoryStream()
                    head.Write(Encoding.ASCII.GetBytes("8BIM" & If(Deep, "Lr16", "Layr")), 0, 8)
                    WriteU32(head, InfoLength)
                    Dim words = head.ToArray()
                    For i = 0 To words.Length - 4 Step 4
                        Array.Reverse(words, i, 4)
                    Next
                    target.Write(words, 0, words.Length)
                End Using
                WriteInfo(target, False)
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                _records.Dispose()
                _channels.Dispose()
            End Sub
        End Class

        Private Const TiffSignature As String = "Adobe Photoshop Document Data Block"

        ''' <summary>Dreht einen Verzeichniseintrag aus <see cref="WriteLayerRecord"/> in die Bytefolge
        ''' "II": jede Zahl und jede vierstellige Kennung fuer sich, einzelne Bytes und der alte Name
        ''' bleiben. Ein Zusatzblock, dessen Aufbau hier nicht bekannt ist, wirft, statt falsch
        ''' geschrieben zu werden.</summary>
        Private Shared Function SwapLayerRecord(record As Byte()) As Byte()
            Dim pos = 0
            Dim swap = Sub(length As Integer)
                           Array.Reverse(record, pos, length)
                           pos += length
                       End Sub
            Dim number = Function(offset As Integer) As Integer
                             Return CInt((CLng(record(offset)) << 24) Or (CLng(record(offset + 1)) << 16) Or
                                         (CLng(record(offset + 2)) << 8) Or CLng(record(offset + 3)))
                         End Function
            For i = 1 To 4   ' Rechteck
                swap(4)
            Next
            Dim channelCount = (CInt(record(pos)) << 8) Or CInt(record(pos + 1))
            swap(2)
            For c = 1 To channelCount
                swap(2)
                swap(4)
            Next
            swap(4)          ' Kennung
            swap(4)          ' Mischmethode
            pos += 4         ' Deckkraft, Schnitt, Merkmale, Fuellbyte
            swap(4)          ' Laenge der Zusatzdaten
            Dim maskLength = number(pos)
            swap(4)
            If maskLength > 0 Then
                For i = 1 To 4
                    swap(4)
                Next
                pos += maskLength - 16
            End If
            Dim rangesLength = number(pos)
            swap(4)
            If rangesLength > 0 Then Throw New NotSupportedException("Mischbereiche im TIFF")
            pos += (1 + CInt(record(pos)) + 3) And Not 3
            While pos < record.Length
                Dim key = Encoding.ASCII.GetString(record, pos + 4, 4)
                Dim length = number(pos + 8)
                For i = 1 To 3
                    swap(4)
                Next
                Dim blockEnd = pos + length
                Select Case key
                    Case "luni"
                        swap(4)
                        While pos < blockEnd
                            swap(2)
                        End While
                    Case "lsct", "lspf"
                        While pos < blockEnd
                            swap(4)
                        End While
                    Case Else
                        Throw New NotSupportedException("Zusatzblock " & key & " im TIFF")
                End Select
            End While
            Return record
        End Function

        ''' <summary>Der Verzeichniseintrag einer Ebene zu ihren gepackten Kanaelen.</summary>
        Private Shared Sub WriteLayerRecord(info As Stream, layer As PsdLayerInput, packed As Byte()())
            Dim bmp = layer.Pixels
            ' Eine Gruppenmarke bekommt ein leeres Rechteck. Genau daran erkennt jedes
            ' lesende Programm, dass hier keine Bildpunkte zu erwarten sind.
            Dim top = If(layer.HasNoPixels, 0, layer.Top)
            Dim left = If(layer.HasNoPixels, 0, layer.Left)
            WriteU32(info, top)
            WriteU32(info, left)
            WriteU32(info, If(layer.HasNoPixels, 0, top + bmp.Height))
            WriteU32(info, If(layer.HasNoPixels, 0, left + bmp.Width))

            ' Kanalkennungen: -1 ist die Transparenz, danach Rot, Gruen, Blau, und -2 waere
            ' die Ebenenmaske. Zu jeder Laenge zaehlen die zwei Bytes der Kompressionsmarke,
            ' die im Datenblock selbst stehen.
            Dim ids = If(packed.Length = 5,
                         New Integer() {-1, 0, 1, 2, -2},
                         New Integer() {-1, 0, 1, 2})
            WriteU16(info, ids.Length)
            For c = 0 To ids.Length - 1
                WriteU16(info, ids(c))
                WriteU32(info, packed(c).Length)
            Next

            info.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
            info.Write(Encoding.ASCII.GetBytes(ResolveBlendKey(layer.BlendMode)), 0, 4)

            Dim opacity = CInt(Math.Round(Math.Max(0.0F, Math.Min(100.0F, layer.OpacityPercent)) * 255.0F / 100.0F))
            info.WriteByte(CByte(Math.Max(0, Math.Min(255, opacity))))
            info.WriteByte(If(layer.ClipToLayerBelow, CByte(1), CByte(0)))
            ' Kennzeichen: Bit 1 bedeutet AUSGEBLENDET, nicht sichtbar. Andersherum gelesen
            ' waere jede sichtbare Ebene in Photoshop unsichtbar.
            ' Bit 0 schützt die transparenten Bildpunkte.
            info.WriteByte(CByte(If(layer.IsVisible, 0, 2) Or If(layer.LockTransparency, 1, 0)))
            info.WriteByte(0)  ' Fuellbyte

            ' Zusatzdaten: Maske, Mischbereiche, Name, bei einer Gruppe die Abschnittsmarke.
            ' Die Laenge davor.
            Using extra As New MemoryStream()
                WriteMaskBlock(extra, layer, packed.Length = 5)
                WriteU32(extra, 0)   ' keine Mischbereiche
                WritePascalName(extra, layer.Name)
                WriteUnicodeName(extra, layer.Name)
                If layer.IsGroupMarker Then WriteSectionBlock(extra, layer)
                If Not layer.IsGroupMarker AndAlso layer.TextBlock IsNot Nothing Then WriteTaggedBlock(extra, "TySh", layer.TextBlock)
                If layer.LockPosition OrElse layer.LockTransparency Then
                    ' Sperren: Bit 0 Transparenz, Bit 2 Position.
                    Dim protection = If(layer.LockTransparency, 1, 0) Or If(layer.LockPosition, 4, 0)
                    WriteTaggedBlock(extra, "lspf", New Byte() {0, 0, 0, CByte(protection)})
                End If
                WriteU32(info, CInt(extra.Length))
                extra.Position = 0
                extra.CopyTo(info)
            End Using
        End Sub

        ' ── 16 Bit je Kanal ──────────────────────────────────────────────────────
        '
        ' Eine Datei mit 16 Bit traegt ALLES in 16 Bit: Gesamtbild, jede Ebene, jede Maske. Was
        ' nur mit 8 Bit vorliegt (Objektebenen, Masken), wird gespreizt (Wert mal 257); der
        ' Hintergrund und das Gesamtbild kommen aus dem tiefen Bild der Kette.

        ''' <summary>Die Fassung von <see cref="Save"/> fuer 16 Bit je Kanal.</summary>
        Private Shared Function SaveDeep(filePath As String, deepComposite As SKBitmap,
                                         layers As IList(Of PsdLayerInput), recipe As Byte(),
                                         resolutionDpi As Double, xmp As Byte(), iccProfile As Byte(),
                                         layerBlock As LayerBlock, iptc As Byte(),
                                         outcome As ImageProcessor.SaveOutcome) As Boolean
            Dim usable As New List(Of PsdLayerInput)()
            If layers IsNot Nothing Then
                For Each layer In layers
                    If layer Is Nothing Then Continue For
                    If Not layer.HasNoPixels Then
                        If layer.Pixels Is Nothing Then Continue For
                        If layer.Pixels.Width < 1 OrElse layer.Pixels.Height < 1 Then Continue For
                    End If
                    usable.Add(layer)
                Next
            End If

            Try
                Dim compositePlanes = ExtractPlanesDeep(deepComposite)
                If compositePlanes Is Nothing Then Return False
                Dim transparent = False
                For Each alpha In compositePlanes(3)
                    If alpha <> UShort.MaxValue Then
                        transparent = True
                        Exit For
                    End If
                Next
                ' Eigene Nachbardatei je Auftrag wie in Save (ImageProcessor.WriteFileAtomic).
                ImageProcessor.WriteFileAtomic(filePath,
                    Sub(fs)
                        WriteHeader(fs, deepComposite.Width, deepComposite.Height, 16)
                        WriteU32(fs, 0)  ' Farbmodus-Daten: keine
                        WriteImageResources(fs, recipe, resolutionDpi, xmp, iptc, iccProfile)
                        If layerBlock IsNot Nothing Then
                            WriteLayerSection(fs, layerBlock, transparent)
                        Else
                            WriteLayerSection(fs, usable, transparent, deep:=True)
                        End If
                        WriteMergedImageDeep(fs, deepComposite.Width, deepComposite.Height, compositePlanes)
                    End Sub)
                Return True
            Catch ex As Exception
                ' Die Nachbardatei räumt WriteFileAtomic im Fehlerfall selbst weg.
                DiagnosticLogService.LogException("PsdWriter.SaveDeep", ex)
                outcome?.NoteFailure(ex)
                Return False
            End Try
        End Function

        ''' <summary>Zerlegt ein Bild mit 16 Bit je Kanal in vier Kanal-Ebenen (R, G, B, A), gerade
        ''' statt vormultipliziert. Nothing, wenn sich die Bildpunkte nicht lesen lassen.</summary>
        Private Shared Function ExtractPlanesDeep(deep As SKBitmap) As UShort()()
            If deep Is Nothing OrElse deep.ColorType <> SKColorType.Rgba16161616 Then Return Nothing
            Dim width = deep.Width
            Dim height = deep.Height
            Dim pixels = deep.GetPixels()
            If pixels = IntPtr.Zero Then Return Nothing
            Dim count = width * height
            Dim r(count - 1) As UShort
            Dim g(count - 1) As UShort
            Dim b(count - 1) As UShort
            Dim a(count - 1) As UShort
            Dim premultiplied = deep.AlphaType = SKAlphaType.Premul
            Dim stride = deep.RowBytes
            Threading.Tasks.Parallel.For(0, height,
                Sub(y)
                    Dim row(width * 4 - 1) As Short
                    Runtime.InteropServices.Marshal.Copy(IntPtr.Add(pixels, y * stride), row, 0, width * 4)
                    Dim o = y * width
                    For x = 0 To width - 1
                        Dim red = row(x * 4) And &HFFFF
                        Dim green = row(x * 4 + 1) And &HFFFF
                        Dim blue = row(x * 4 + 2) And &HFFFF
                        Dim alpha = row(x * 4 + 3) And &HFFFF
                        If premultiplied AndAlso alpha > 0 AndAlso alpha < 65535 Then
                            red = Math.Min(65535, CInt((CLng(red) * 65535L + alpha \ 2) \ alpha))
                            green = Math.Min(65535, CInt((CLng(green) * 65535L + alpha \ 2) \ alpha))
                            blue = Math.Min(65535, CInt((CLng(blue) * 65535L + alpha \ 2) \ alpha))
                        End If
                        r(o + x) = CUShort(red)
                        g(o + x) = CUShort(green)
                        b(o + x) = CUShort(blue)
                        a(o + x) = CUShort(alpha)
                    Next
                End Sub)
            Return New UShort()() {r, g, b, a}
        End Function

        ''' <summary>Ein Kanal mit 8 Bit, gespreizt auf 16: 255 wird 65535.</summary>
        Private Shared Function WidenPlane(plane As Byte()) As UShort()
            Dim wide(plane.Length - 1) As UShort
            For i = 0 To plane.Length - 1
                wide(i) = CUShort(CInt(plane(i)) * 257)
            Next
            Return wide
        End Function

        ''' <summary>Wie <see cref="PackLayerChannels"/>, fuer eine Datei mit 16 Bit: Transparenz,
        ''' Rot, Gruen, Blau und gegebenenfalls die Maske, jeder Kanal mit ZIP und Vorhersage.</summary>
        Private Shared Function PackLayerChannelsDeep(layer As PsdLayerInput, Optional littleEndian As Boolean = False) As Byte()()
            Dim maskPlane As Byte() = Nothing
            If layer.HasMask Then maskPlane = ExtractMaskPlane(layer.MaskPixels)
            Dim result As Byte()() = New Byte(If(maskPlane Is Nothing, 3, 4))() {}
            If layer.HasNoPixels Then
                For c = 0 To 3
                    result(c) = New Byte() {0, 0}
                Next
            Else
                Dim bmp = layer.Pixels
                Dim planes As UShort()() = Nothing
                If layer.DeepPixels IsNot Nothing AndAlso layer.DeepPixels.Width = bmp.Width AndAlso
                   layer.DeepPixels.Height = bmp.Height Then
                    planes = ExtractPlanesDeep(layer.DeepPixels)
                End If
                If planes Is Nothing Then
                    Dim narrow = ExtractPlanes(bmp)
                    planes = New UShort()() {WidenPlane(narrow(0)), WidenPlane(narrow(1)), WidenPlane(narrow(2)), WidenPlane(narrow(3))}
                End If
                ' ExtractPlanes liefert R, G, B, A - hier wird auf A, R, G, B umsortiert.
                Dim order = New Integer() {3, 0, 1, 2}
                For c = 0 To 3
                    result(c) = PackPlaneZipDeep(planes(order(c)), bmp.Width, bmp.Height, littleEndian)
                Next
            End If
            If maskPlane IsNot Nothing Then
                result(4) = PackPlaneZipDeep(WidenPlane(maskPlane), layer.MaskPixels.Width, layer.MaskPixels.Height, littleEndian)
            End If
            Return result
        End Function

        ''' <summary>Packt einen Kanal mit 16 Bit: Kompressionsmarke 3 (ZIP mit Vorhersage), danach
        ''' EIN zlib-Strom ueber alle Zeilen. In jeder Zeile steht statt des Werts die Differenz zum
        ''' linken Nachbarn, als ganzes Wort mit dem oberen Byte zuerst; der erste Wert der Zeile
        ''' steht selbst da. Das Gegenstueck im Leser ist PsdPreviewService.UndoPrediction.
        ''' Mit <paramref name="littleEndian"/> (Ebenen im TIFF) steht
        ''' nur die Kompressionsmarke umgekehrt, die Bildwerte bleiben auch dort mit dem oberen Byte zuerst.</summary>
        Private Shared Function PackPlaneZipDeep(plane As UShort(), width As Integer, height As Integer,
                                                 Optional littleEndian As Boolean = False) As Byte()
            Dim raw(width * height * 2 - 1) As Byte
            Threading.Tasks.Parallel.For(0, height,
                Sub(row)
                    Dim source = row * width
                    Dim target = row * width * 2
                    Dim before = 0
                    For x = 0 To width - 1
                        Dim value = CInt(plane(source + x))
                        Dim delta = (value - before) And &HFFFF
                        raw(target + x * 2) = CByte((delta >> 8) And &HFF)
                        raw(target + x * 2 + 1) = CByte(delta And &HFF)
                        before = value
                    Next
                End Sub)
            Using packed As New MemoryStream()
                packed.WriteByte(If(littleEndian, CByte(3), CByte(0)))
                packed.WriteByte(If(littleEndian, CByte(0), CByte(3)))
                Using zip As New Compression.ZLibStream(packed, Compression.CompressionLevel.Optimal, leaveOpen:=True)
                    zip.Write(raw, 0, raw.Length)
                End Using
                Return packed.ToArray()
            End Using
        End Function

        ''' <summary>Das Gesamtbild mit 16 Bit: wie <see cref="WriteMergedImage"/> gegen Weiss
        ''' verrechnet und zeilenweise mit PackBits gepackt, hier ueber die Bytes der Worte (oberes
        ''' Byte zuerst). ZIP kennt das Gesamtbild nicht.</summary>
        Private Shared Sub WriteMergedImageDeep(fs As Stream, width As Integer, height As Integer,
                                                planes As UShort()())
            Dim alpha = planes(3)
            For i = 0 To alpha.Length - 1
                Dim a = CLng(alpha(i))
                If a = 65535 Then Continue For
                For c = 0 To 2
                    planes(c)(i) = CUShort((CLng(planes(c)(i)) * a + 65535L * (65535L - a) + 32767L) \ 65535L)
                Next
            Next

            WriteU16(fs, 1)  ' Kompression: RLE/PackBits

            Dim rows As Byte()()() = New Byte(3)()() {}
            For c = 0 To 3
                Dim channel = planes(c)
                Dim packedRows(height - 1)() As Byte
                Threading.Tasks.Parallel.For(0, height,
                    Sub(row)
                        Dim line(width * 2 - 1) As Byte
                        Dim source = row * width
                        For x = 0 To width - 1
                            Dim value = CInt(channel(source + x))
                            line(x * 2) = CByte((value >> 8) And &HFF)
                            line(x * 2 + 1) = CByte(value And &HFF)
                        Next
                        packedRows(row) = PackBits(line, 0, line.Length)
                    End Sub)
                rows(c) = packedRows
            Next

            For c = 0 To 3
                For row = 0 To height - 1
                    WriteU16(fs, rows(c)(row).Length)
                Next
            Next
            For c = 0 To 3
                For row = 0 To height - 1
                    fs.Write(rows(c)(row), 0, rows(c)(row).Length)
                Next
            Next
        End Sub

        ''' <summary>Die Abschnittsmarke einer Gruppe: der Zusatzblock "lsct" mit ihrer Art und, bei
        ''' der Gruppenzeile selbst, ihrer Mischmethode.
        '''
        ''' Die Mischmethode steht hier NOCH EINMAL, obwohl sie schon im Ebenendatensatz steht, und
        ''' das ist kein Versehen des Formats: eine Gruppe kann DURCHGREIFEN, und dafuer gibt es den
        ''' eigenen Schluessel "pass", den ein Ebenendatensatz gar nicht kennt. Ohne diesen Block
        ''' waere jede exportierte Gruppe gekapselt, und eine Korrektur darin hoerte an der
        ''' Gruppengrenze auf zu wirken.</summary>
        Private Shared Sub WriteSectionBlock(extra As Stream, layer As PsdLayerInput)
            extra.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
            extra.Write(Encoding.ASCII.GetBytes("lsct"), 0, 4)

            ' Das untere Ende traegt nur seine Art, die Gruppenzeile zusaetzlich die Mischmethode.
            If layer.SectionType = 3 Then
                WriteU32(extra, 4)
                WriteU32(extra, 3)
                Return
            End If

            WriteU32(extra, 12)
            WriteU32(extra, layer.SectionType)
            extra.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
            ' Deckkraft 100 und Normal heissen hier wie dort DURCHGRIFF - dieselbe Regel, nach der
            ' der eigene Renderer entscheidet, ob eine Gruppe ein eigener Schritt ist.
            Dim passthrough = layer.OpacityPercent >= 99.5F AndAlso
                              String.Equals(ResolveBlendKey(layer.BlendMode), "norm", StringComparison.Ordinal)
            extra.Write(Encoding.ASCII.GetBytes(If(passthrough, "pass", ResolveBlendKey(layer.BlendMode))), 0, 4)
        End Sub

        ''' <summary>Der Maskenteil der Zusatzdaten einer Ebene: Rechteck, Vorgabewert ausserhalb
        ''' davon, Merkmale. Ohne Maske bleibt er leer, und das ist eine Laenge 0 - kein leerer Block.
        '''
        ''' Der Vorgabewert ist hier immer 0 ("ausserhalb versteckt"), weil die geschriebene Maske
        ''' das ganze Rechteck der Ebene abdeckt. Die Wahlmoeglichkeit gibt es nur beim LESEN, wo
        ''' fremde Dateien beides mitbringen.</summary>
        Private Shared Sub WriteMaskBlock(extra As Stream, layer As PsdLayerInput, hasMask As Boolean)
            If Not hasMask Then
                WriteU32(extra, 0)
                Return
            End If

            Dim bmp = layer.MaskPixels
            WriteU32(extra, 20)
            WriteU32(extra, layer.MaskTop)
            WriteU32(extra, layer.MaskLeft)
            WriteU32(extra, layer.MaskTop + bmp.Height)
            WriteU32(extra, layer.MaskLeft + bmp.Width)
            extra.WriteByte(0)   ' Vorgabewert ausserhalb des Rechtecks
            ' Merkmale: Bit 1 schaltet die Maske ab. Bit 0 waere "Rechteck relativ zur Ebene" - hier
            ' stehen absolute Dokumentkoordinaten, also bleibt es aus.
            extra.WriteByte(If(layer.MaskDisabled, CByte(2), CByte(0)))
            extra.WriteByte(0)   ' zwei Fuellbytes auf die Blocklaenge 20
            extra.WriteByte(0)
        End Sub

        ''' <summary>Packt die Kanaele einer Ebene, jeder mit seiner eigenen Kompressionsmarke
        ''' vorneweg. Reihenfolge wie im Verzeichnis: Transparenz, Rot, Gruen, Blau, und als
        ''' fuenften die Maske, wenn eine da ist.</summary>
        Private Shared Function PackLayerChannels(layer As PsdLayerInput) As Byte()()
            ' Eine Gruppenmarke (ebenso eine leere Ebene, IsEmptyContent) hat ein leeres Rechteck und damit vier LEERE Kanaele: nur die
            ' Kompressionsmarke, keine Bildpunkte. Sie ganz wegzulassen geht nicht - das Verzeichnis
            ' nennt fuer jede Ebene eine Kanalzahl, und Photoshop erwartet dort dieselben vier wie
            ' ueberall.
            '
            ' Ihre MASKE gehoert trotzdem dazu, wenn sie eine traegt. Sie ist die Maske der ganzen
            ' Gruppe und hat ihr eigenes Rechteck - das leere Ebenenrechteck der Marke steht dem
            ' nicht im Weg, der Maskenblock traegt seine Masse selbst.
            If layer.HasNoPixels Then
                Dim groupMask As Byte() = Nothing
                If layer.HasMask Then groupMask = ExtractMaskPlane(layer.MaskPixels)
                Dim empty As Byte()() = New Byte(If(groupMask Is Nothing, 3, 4))() {}
                For c = 0 To 3
                    empty(c) = New Byte() {0, 0}
                Next
                If groupMask IsNot Nothing Then
                    empty(4) = PackPlaneRle(groupMask, layer.MaskPixels.Width, layer.MaskPixels.Height)
                End If
                Return empty
            End If

            Dim bmp = layer.Pixels
            Dim width = bmp.Width
            Dim height = bmp.Height
            Dim planes = ExtractPlanes(bmp)
            Dim maskPlane As Byte() = Nothing
            If layer.HasMask Then maskPlane = ExtractMaskPlane(layer.MaskPixels)

            Dim result As Byte()() = New Byte(If(maskPlane Is Nothing, 3, 4))() {}
            ' ExtractPlanes liefert R, G, B, A - hier wird auf A, R, G, B umsortiert.
            Dim order = New Integer() {3, 0, 1, 2}
            For c = 0 To 3
                result(c) = PackPlaneRle(planes(order(c)), width, height)
            Next
            If maskPlane IsNot Nothing Then
                result(4) = PackPlaneRle(maskPlane, layer.MaskPixels.Width, layer.MaskPixels.Height)
            End If
            Return result
        End Function

        ''' <summary>Die Deckungswerte einer Maske als ein Byte je Bildpunkt. Nothing, wenn sich das
        ''' Raster nicht lesen laesst - dann faellt die Maske weg und die Ebene bleibt vollstaendig,
        ''' was allemal besser ist als eine Datei, die Photoshop als beschaedigt meldet.</summary>
        Private Shared Function ExtractMaskPlane(mask As SKBitmap) As Byte()
            If mask Is Nothing OrElse mask.Width < 1 OrElse mask.Height < 1 Then Return Nothing
            Dim width = mask.Width
            Dim height = mask.Height
            Dim plane(width * height - 1) As Byte
            Dim info = New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul)
            Dim handle = Runtime.InteropServices.GCHandle.Alloc(plane, Runtime.InteropServices.GCHandleType.Pinned)
            Try
                Using pixmap = mask.PeekPixels()
                    If pixmap Is Nothing Then Return Nothing
                    ' Ueber eine feste Zielform gehen: die Maske kann als Alpha8 vorliegen oder aus
                    ' einer anderen Ecke der Pipeline mit vollem Farbtyp kommen.
                    If Not pixmap.ReadPixels(info, handle.AddrOfPinnedObject(), width) Then Return Nothing
                End Using
            Finally
                handle.Free()
            End Try
            Return plane
        End Function

        ' ── Gesamtbild ───────────────────────────────────────────────────────────

        ''' <summary>Schreibt das fertige Bild planar je Kanal. Anders als bei den Ebenen stehen hier
        ''' die Zeilenlaengen ALLER Kanaele gesammelt vor den Daten - genau so, wie der eigene Leser
        ''' sie erwartet.
        '''
        ''' Halbdurchsichtige Punkte werden dabei GEGEN WEISS verrechnet: Farbe mal Deckung plus
        ''' Weiss mal Rest. So legt Photoshop das Gesamtbild ab, und so rechnen die Leser es
        ''' zurueck, der eigene eingeschlossen (PsdPreviewService). Gerade geschrieben bekaeme jede
        ''' weiche Kante beim Lesen einen dunklen Saum. Die Ebenen bleiben gerade. Die Kanaele
        ''' werden dafuer an Ort und Stelle geaendert; danach braucht sie niemand mehr.</summary>
        Private Shared Sub WriteMergedImage(fs As Stream, width As Integer, height As Integer,
                                            planes As Byte()())

            Dim alpha = planes(3)
            For i = 0 To alpha.Length - 1
                Dim a = CInt(alpha(i))
                If a = 255 Then Continue For
                For c = 0 To 2
                    planes(c)(i) = CByte((CInt(planes(c)(i)) * a + 255 * (255 - a) + 127) \ 255)
                Next
            Next

            WriteU16(fs, 1)  ' Kompression: RLE/PackBits

            Dim rows As Byte()()() = New Byte(3)()() {}
            For c = 0 To 3
                rows(c) = PackPlaneRows(planes(c), width, height)
            Next

            For c = 0 To 3
                For row = 0 To height - 1
                    WriteU16(fs, rows(c)(row).Length)
                Next
            Next
            For c = 0 To 3
                For row = 0 To height - 1
                    fs.Write(rows(c)(row), 0, rows(c)(row).Length)
                Next
            Next
        End Sub

        ' ── Bildpunkte und Packen ────────────────────────────────────────────────

        ''' <summary>Zerlegt ein Bitmap in vier Kanal-Ebenen (R, G, B, A), je ein Byte pro Bildpunkt.
        ''' Vormultipliziertes Alpha wird dabei zurueckgerechnet: Photoshop erwartet geradliniges
        ''' Alpha, sonst saeumen halbdurchsichtige Kanten dunkel.</summary>
        Private Shared Function ExtractPlanes(bmp As SKBitmap) As Byte()()
            Dim width = bmp.Width
            Dim height = bmp.Height
            Dim count = width * height
            Dim r(count - 1) As Byte
            Dim g(count - 1) As Byte
            Dim b(count - 1) As Byte
            Dim a(count - 1) As Byte

            ' Schlaegt das Lesen auch ueber die Kopie fehl, bleibt ein durchsichtiges Ergebnis -
            ' besser als zufaellige Bytes aus einem ungefuellten Puffer. Protokolliert ist es dann
            ' schon (ReadRgbaUnpremul).
            Dim buffer = ReadRgbaUnpremul(bmp)
            If buffer Is Nothing Then
                Dim empty(count * 4 - 1) As Byte
                buffer = empty
            End If

            For i = 0 To count - 1
                r(i) = buffer(i * 4)
                g(i) = buffer(i * 4 + 1)
                b(i) = buffer(i * 4 + 2)
                a(i) = buffer(i * 4 + 3)
            Next

            Return New Byte()() {r, g, b, a}
        End Function

        ''' <summary>Ob das Gesamtbild mindestens einen durchsichtigen Bildpunkt traegt. Der
        ''' PSD-Ebenenblock braucht diese Information fuer das Vorzeichen der Ebenenzahl; die
        ''' Kanalzahl im Dateikopf bleibt davon unberuehrt.</summary>
        Private Shared Function HasTransparentPixels(planes As Byte()()) As Boolean
            If planes Is Nothing OrElse planes.Length < 4 OrElse planes(3) Is Nothing Then Return False
            For Each alpha In planes(3)
                If alpha <> 255 Then Return True
            Next
            Return False
        End Function

        ''' <summary>Packt eine Kanal-Ebene zeilenweise und stellt die Kompressionsmarke voran.</summary>
        Private Shared Function PackPlaneRle(plane As Byte(), width As Integer, height As Integer) As Byte()
            Dim rows = PackPlaneRows(plane, width, height)
            Dim total = 2 + height * 2
            For row = 0 To height - 1
                total += rows(row).Length
            Next

            Dim result(total - 1) As Byte
            Dim pos = 0
            result(pos) = 0 : result(pos + 1) = 1 : pos += 2   ' Kompression 1 = RLE
            For row = 0 To height - 1
                Dim len = rows(row).Length
                result(pos) = CByte((len >> 8) And &HFF)
                result(pos + 1) = CByte(len And &HFF)
                pos += 2
            Next
            For row = 0 To height - 1
                Array.Copy(rows(row), 0, result, pos, rows(row).Length)
                pos += rows(row).Length
            Next
            Return result
        End Function

        Private Shared Function PackPlaneRows(plane As Byte(), width As Integer, height As Integer) As Byte()()
            Dim rows(height - 1)() As Byte
            For row = 0 To height - 1
                rows(row) = PackBits(plane, row * width, width)
            Next
            Return rows
        End Function

        ''' <summary>PackBits, das Gegenstueck zu UnpackBits im Leser: gleiche Bytes werden zu einem
        ''' Wiederholungslauf zusammengezogen, alles andere woertlich uebernommen. Ein Lauf fasst
        ''' hoechstens 128 Bytes, ein woertlicher Block ebenso.</summary>
        Private Shared Function PackBits(source As Byte(), offset As Integer, length As Integer) As Byte()
            ' Schlimmstfall: je 127 woertliche Bytes ein Markierungsbyte, plus Sicherheitsrand.
            Dim out(length + length \ 127 + 2) As Byte
            Dim outPos = 0
            Dim i = 0

            While i < length
                ' Wie viele gleiche Bytes folgen?
                Dim runLen = 1
                While i + runLen < length AndAlso runLen < 128 AndAlso
                      source(offset + i + runLen) = source(offset + i)
                    runLen += 1
                End While

                If runLen >= 2 Then
                    ' Wiederholung: Laengenbyte als negative Zahl, danach der Wert einmal.
                    ' Kein CSByte - das wirft ab 128 (VB prueft die Wandlung), deshalb von Hand.
                    Dim marker = 257 - runLen
                    out(outPos) = CByte(marker And &HFF)
                    out(outPos + 1) = source(offset + i)
                    outPos += 2
                    i += runLen
                Else
                    ' Woertlich, bis wieder zwei gleiche Bytes hintereinander kommen.
                    Dim start = i
                    Dim literal = 0
                    While i < length AndAlso literal < 128
                        Dim sameNext = i + 1 < length AndAlso source(offset + i + 1) = source(offset + i)
                        Dim sameAfter = i + 2 < length AndAlso source(offset + i + 2) = source(offset + i)
                        If sameNext AndAlso sameAfter Then Exit While
                        i += 1
                        literal += 1
                    End While
                    out(outPos) = CByte(literal - 1)
                    outPos += 1
                    Array.Copy(source, offset + start, out, outPos, literal)
                    outPos += literal
                End If
            End While

            Dim result(outPos - 1) As Byte
            Array.Copy(out, 0, result, 0, outPos)
            Return result
        End Function

        ' ── Namen ────────────────────────────────────────────────────────────────

        ''' <summary>Der alte Name: ein Laengenbyte und der Text, das ganze Feld auf ein Vielfaches
        ''' von vier aufgefuellt. Photoshop liest ihn nur, wenn kein Unicode-Name daneben steht,
        ''' aeltere Programme dagegen ausschliesslich ihn.</summary>
        Private Shared Sub WritePascalName(ms As Stream, name As String)
            Dim text = If(name, "")
            Dim bytes = Encoding.GetEncoding(28591).GetBytes(text)
            If bytes.Length > 255 Then ReDim Preserve bytes(254)
            ms.WriteByte(CByte(bytes.Length))
            ms.Write(bytes, 0, bytes.Length)
            Dim written = 1 + bytes.Length
            While written Mod 4 <> 0
                ms.WriteByte(0)
                written += 1
            End While
        End Sub

        ''' <summary>Der Name noch einmal als Unicode, im Zusatzblock "luni". Ohne ihn verlieren
        ''' Umlaute und alles jenseits von Latin-1 ihre Zeichen.</summary>
        Private Shared Sub WriteUnicodeName(ms As Stream, name As String)
            Dim text = If(name, "")
            ms.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
            ms.Write(Encoding.ASCII.GetBytes("luni"), 0, 4)

            ' Laenge in Zeichen, danach der Text als UTF-16 Big-Endian mit abschliessender Null.
            ' Aufgefuellt auf ein Vielfaches von vier innerhalb der Laenge wie bei
            ' WriteTaggedBlock; bei einem Namen gerader Laenge fehlten sonst zwei Bytes.
            Dim payloadLen = 4 + (text.Length + 1) * 2
            Dim padded = (payloadLen + 3) And Not 3
            WriteU32(ms, padded)
            WriteU32(ms, text.Length)
            For Each ch In text
                Dim code = AscW(ch)
                ms.WriteByte(CByte((code >> 8) And &HFF))
                ms.WriteByte(CByte(code And &HFF))
            Next
            ms.WriteByte(0)
            ms.WriteByte(0)
            For i = payloadLen + 1 To padded
                ms.WriteByte(0)
            Next
        End Sub

        ''' <summary>Ein Zusatzblock der Ebene: Signatur, Schlüssel, Länge, Daten. Aufgefüllt auf
        ''' ein Vielfaches von vier INNERHALB der Länge, wie Photoshop es in seinen eigenen Dateien
        ''' hält; ein Leser, der hinter einer ungeraden Länge kein Füllbyte überspringt, käme sonst
        ''' beim nächsten Block aus dem Tritt.</summary>
        Private Shared Sub WriteTaggedBlock(ms As Stream, key As String, data As Byte())
            ms.Write(Encoding.ASCII.GetBytes("8BIM"), 0, 4)
            ms.Write(Encoding.ASCII.GetBytes(key), 0, 4)
            Dim padded = (data.Length + 3) And Not 3
            WriteU32(ms, padded)
            ms.Write(data, 0, data.Length)
            For i = data.Length + 1 To padded
                ms.WriteByte(0)
            Next
        End Sub

        Private Shared Function ResolveBlendKey(blendMode As String) As String
            Dim key As String = Nothing
            If Not String.IsNullOrWhiteSpace(blendMode) AndAlso BlendKeys.TryGetValue(blendMode.Trim(), key) Then
                Return key
            End If
            Return "norm"
        End Function

        ' ── Schreib-Helfer ───────────────────────────────────────────────────────

        ' Alle Zahlen im Format liegen Big-Endian. Vor dem Schieben weiten, sonst bliebe der Ausdruck
        ' in VB ein Byte und lieferte still 0 (dieselbe Falle wie im Leser).
        Private Shared Sub WriteU16(fs As Stream, value As Integer)
            fs.WriteByte(CByte((value >> 8) And &HFF))
            fs.WriteByte(CByte(value And &HFF))
        End Sub

        Private Shared Sub WriteU32(fs As Stream, value As Long)
            fs.WriteByte(CByte((value >> 24) And &HFF))
            fs.WriteByte(CByte((value >> 16) And &HFF))
            fs.WriteByte(CByte((value >> 8) And &HFF))
            fs.WriteByte(CByte(value And &HFF))
        End Sub

    End Class

End Namespace
