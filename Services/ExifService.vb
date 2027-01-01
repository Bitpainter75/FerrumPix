Imports System
Imports System.Collections.Generic
Imports System.Collections
Imports System.Globalization
Imports System.Linq
Imports System.Reflection
Imports System.IO
Imports System.IO.Compression
Imports System.Text.RegularExpressions
Imports System.Text
Imports System.Xml.Linq
Imports MetadataExtractor
Imports MetadataExtractor.Formats.Exif
Imports MetadataExtractor.Formats.Exif.Makernotes
Imports MetadataExtractor.Formats.Iptc
Imports MetadataExtractor.Formats.QuickTime

Namespace Services

    ''' <summary>Wie die Kamera ausgeloest hat, soweit der Herstellerteil es sagt. Die Werte
    ''' stehen so im Katalog; nicht umnummerieren.</summary>
    Public Enum CaptureMode
        ''' Keine Angabe (Telefone, Bearbeitungen, Hersteller ohne lesbares Feld).
        Unknown = 0
        ''' Einzelbild, auch mit Selbstausloeser oder Fernausloeser.
        SingleShot = 1
        ''' Serienbild oder Belichtungsreihe.
        Series = 2
        ''' Aus mehreren Aufnahmen zusammengefuegt (HdrMergeService), kein Glied einer Serie: es traegt
        ''' Zeit und Kamera seiner Bezugsaufnahme und fiele sonst mitten in deren Reihe.
        Merged = 3
    End Enum

    ' Typisierte, für die Datenbank/Suche geeignete Teilmenge der EXIF-Daten - abgeleitet aus den
    ' bereits von ReadExif erzeugten formatierten Anzeige-Strings (kein zweites Einlesen der Datei).
    Public Class ExifSearchFields
        ''' <summary>Der Stand der Datei, bevor sie gelesen wurde (ExifData.Origin); Nothing ohne Datei.</summary>
        Friend Property Origin As FileOrigin
        Public Property DateTaken As String = ""       ' EXIF-Rohformat "YYYY:MM:DD HH:MM:SS" - sortiert korrekt als Text
        ''' <summary>Die Zone der Aufnahmezeit, leer ohne (siehe ExifData.DateTakenOffset).</summary>
        Public Property DateTakenOffset As String = ""
        Public Property DateModifiedExif As String = ""
        Public Property Camera As String = ""
        Public Property Lens As String = ""
        Public Property Aperture As Double?
        Public Property FocalLengthMm As Double?
        Public Property Iso As Integer?
        Public Property ShutterSpeed As String = ""
        Public Property GpsLatitude As Double?
        Public Property GpsLongitude As Double?
        Public Property ImageWidth As Integer?
        Public Property ImageHeight As Integer?
        ''' Ortsangabe aus IPTC bzw. XMP, falls die Datei eine traegt.
        Public Property City As String = ""
        Public Property Country As String = ""

        ''' <summary>Laenderkuerzel nach ISO 3166, sofern der Ort aus der Ortstabelle kam. Es ist der
        ''' Schluessel zur Uebersetzung des Landesnamens - der Name selbst steht englisch in der
        ''' Tabelle.</summary>
        Public Property CountryCode As String = ""

        ''' <summary>Einzelbild oder Serie laut Kamera; trennt in den Stapeln zwei Einzelbilder
        ''' derselben Sekunde von einer Serie.</summary>
        Public Property CaptureMode As CaptureMode

        ''' <summary>Motion Photo, Bild oder Film eines Live Photos, sonst keins (siehe
        ''' LivePhotoService.Identify).</summary>
        Public Property MotionKind As MotionKind

        ''' <summary>Die Kennung eines Live Photos, an der Bild und Film zusammengehoeren; leer bei
        ''' allem anderen.</summary>
        Public Property MotionId As String = ""

        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe, wie sie an der
        ''' Datei gelten (siehe ImageDescriptionService). Sie stehen im Katalog, damit Suche und
        ''' Suchlisten sie finden.</summary>
        Public Property Description As New ImageDescription()

        ''' <summary>Der Urheberrechtshinweis, wie er gilt (Beistelldatei vor EXIF, siehe
        ''' ExifService.WithSidecarOverrides). Im Katalog nur fuer die Suche; angezeigt und
        ''' geschrieben wird er weiter aus der Datei.</summary>
        Public Property Copyright As String = ""

        ''' <summary>Die Bewertung IN der Datei (ExifData.XmpRating), Nothing ohne. Keine
        ''' Katalogspalte: <see cref="LibraryService.SyncExifData"/> uebernimmt sie nach der Regel des
        ''' Katalogs, wenn es den Frische-Stempel schreibt.</summary>
        Public Property EmbeddedRating As Integer?

        ''' <summary>Das Farbetikett aus dem XMP IN der Datei (ExifData.XmpColorLabel), leer ohne. Fuer
        ''' dieselbe Uebernahme wie <see cref="EmbeddedRating"/>.</summary>
        Public Property EmbeddedColorLabel As String = ""

        ''' <summary>Die Markierung aus dem XMP IN der Datei (ExifData.XmpPickState), Nothing ohne. Fuer
        ''' dieselbe Uebernahme wie <see cref="EmbeddedRating"/>.</summary>
        Public Property EmbeddedPickState As Integer?

        ''' <summary>Die Stichwoerter IN der Datei (ExifData.EmbeddedKeywords), fuer dieselbe
        ''' Uebernahme wie <see cref="EmbeddedRating"/>.</summary>
        Public Property EmbeddedKeywords As New List(Of String)()

        ''' <summary>Was die Volltextsuche aus den Aufnahmedaten ueber den Ort hinaus durchsucht:
        ''' die beschreibenden Felder und der Urheberrechtshinweis. EINE Stelle mit
        ''' LibraryImageMeta.CatalogSearchText, sonst faende die Suche je nach Weg etwas anderes.</summary>
        Public ReadOnly Property CatalogSearchText As String
            Get
                Dim d = If(Description, New ImageDescription())
                Return ImageDescriptionService.JoinForSearch(d.Title, d.Headline, d.Description, d.Creator, d.Credit, Copyright)
            End Get
        End Property
    End Class

    Public Class ExifTag
        Public Property Name As String
        Public Property Value As String
        Public Sub New(name As String, value As String)
            Me.Name = name
            Me.Value = value
        End Sub
    End Class

    ''' Katalog-Flags/Zusammenfassungen, die LibraryService.SyncExifData zusätzlich zu den
    ''' durchsuchbaren Feldern (ExifSearchFields) braucht - gebündelt, damit nicht jeder Aufrufer
    ''' (Viewer/Editor/Gallery) dieselbe Auswertung von ExifTags/IptcTags/XmpTags dupliziert.
    Public Class ExifCatalogSummary
        Public Property HasExifMetadata As Boolean
        Public Property HasIptcMetadata As Boolean
        Public Property HasXmpMetadata As Boolean
        Public Property HasIccProfile As Boolean
        Public Property ExifSummary As String = ""
        Public Property IptcSummary As String = ""
        Public Property XmpSummary As String = ""
        Public Property IccSummary As String = ""
        ''' <summary>Format+Sprache, in denen die Summary-Texte erzeugt wurden (siehe
        ''' ExifService.CurrentSummaryFormat) - der Katalog erkennt daran veraltete Einträge.</summary>
        Public Property SummaryFormat As String = ""
    End Class

    Public Class ExifData
        ''' <summary>Der Stand der Datei, bevor sie gelesen wurde: nur solange sie so daliegt, gehoeren diese Angaben in
        ''' ihre Katalogzeile.</summary>
        Friend Property Origin As FileOrigin
        Public Property FileName As String = ""
        ''' <summary>Der ORDNER, in dem die Datei liegt - nicht der volle Pfad. Der Dateiname
        ''' steht in der Info-Leiste direkt darueber, beides zusammen waere er zweimal.
        '''
        ''' Leer, wo es keinen Dateipfad gibt: ein Immich-Asset traegt nur einen Pseudo-Pfad,
        ''' der auf keinem Datentraeger existiert, und den als Ordner auszugeben waere eine
        ''' Auskunft, die niemand nachpruefen kann. Die Zeile blendet sich dann aus.</summary>
        Public Property FolderPath As String = ""
        Public Property FileType As String = ""
        Public Property FileSize As String = ""
        ''' <summary>Erstell-/Änderungsdatum der DATEI (nicht aus EXIF), im selben Rohformat wie
        ''' DateTaken: "yyyy:MM:dd HH:mm:ss". Roh gehalten, weil ExifData zwischengespeichert wird -
        ''' eine hier schon fertig formatierte Zeichenkette bliebe nach einem Sprachwechsel stehen.</summary>
        Public Property FileCreated As String = ""
        Public Property FileModified As String = ""
        Public Property DateTaken As String = ""
        ''' <summary>DateTaken ist keine Aufnahmezeit, sondern ersatzweise das Aenderungsdatum aus
        ''' IFD0, weil die Datei keine traegt (etwa ein Scan). Dann gilt eine im Katalog des
        ''' Referenzprogramms gesetzte Zeit (siehe ForeignCatalogService.EditedCaptureTime).</summary>
        Public Property DateTakenIsFallback As Boolean
        ''' <summary>Die Zone der Aufnahmezeit ("+02:00", "-04:00", "+00:00"), leer, wenn keine bekannt
        ''' ist. DateTaken bleibt die Uhrzeit vor Ort; umgerechnet wird nur fuer die Anzeige
        ''' (<see cref="DateTakenDisplay"/>, ExifService.ToDisplayTime).</summary>
        Public Property DateTakenOffset As String = ""
        ''' <summary>Die Aufnahmezeit, wie sie angezeigt wird, im selben Rohformat wie DateTaken: je
        ''' nach Einstellung in die Zone des Rechners umgerechnet oder die Uhrzeit vor Ort.</summary>
        Public ReadOnly Property DateTakenDisplay As String
            Get
                Return ExifService.ToDisplayTime(DateTaken, DateTakenOffset)
            End Get
        End Property
        ''' <summary>Ort und Land aus dem Katalog des Referenzprogramms (.fpxmp-Block oder der
        ''' Katalog selbst). Sie fuellen die Ortsfelder nach der Datei und vor der Ortstabelle
        ''' (ExifService.FillPlaceNames).</summary>
        Public Property ImportedCity As String = ""
        Public Property ImportedCountry As String = ""
        Public Property DateModifiedExif As String = ""
        Public Property Camera As String = ""
        ''' <summary>Hersteller und Modell einzeln, wie die Datei sie fuehrt (IFD0 Make und Model,
        ''' bei Videos aus dem Container). Fuer die Platzhalter {make} und {model}; Camera bleibt die
        ''' Verbindung beider fuer Katalog, Suche und Filter.</summary>
        Public Property CameraMake As String = ""
        Public Property CameraModel As String = ""
        ''' <summary>Der Kameraname fuer die Anzeige, ohne doppelte Marke; siehe
        ''' ImageInfoService.DisplayCameraName. Camera selbst bleibt die Schreibweise der Datei.</summary>
        Public ReadOnly Property DisplayCamera As String
            Get
                Return ImageInfoService.DisplayCameraName(Camera)
            End Get
        End Property
        Public Property Lens As String = ""
        Public Property CaptureMode As CaptureMode
        ''' Motion Photo, Bild oder Film eines Live Photos (siehe LivePhotoService.Identify).
        Public Property MotionKind As MotionKind
        ''' Die Kennung eines Live Photos; leer bei allem anderen.
        Public Property MotionId As String = ""
        Public Property FocalLength As String = ""
        ''' Kleinbild-Äquivalent (EXIF-Tag "FocalLengthIn35mmFilm"). Bei Handykameras ist die echte
        ''' Brennweite (4,2 mm) für sich genommen nichtssagend - erst der Äquivalentwert (28 mm) ist
        ''' mit dem eines Objektivs vergleichbar.
        Public Property FocalLength35mm As String = ""
        Public Property Aperture As String = ""
        Public Property ShutterSpeed As String = ""
        Public Property ISO As String = ""
        ''' <summary>EXIF ExposureBiasValue, als vom Kameraformatierer gelieferter EV-Text.</summary>
        Public Property ExposureCompensation As String = ""
        Public Property ImageWidth As String = ""
        Public Property ImageHeight As String = ""
        ''' <summary>Die Masse als EIN Text fuer die Info-Leiste, "4928 x 3264". Nur die Zahlen: der
        ''' Metadatenleser liefert Breite und Hoehe mancher Formate als "6000 pixels", und
        ''' "6000 pixels x 4000 pixels" war doppelt so breit wie noetig.</summary>
        Public ReadOnly Property DimensionsText As String
            Get
                Dim width = LeadingNumber(ImageWidth)
                Dim height = LeadingNumber(ImageHeight)
                If width.Length = 0 OrElse height.Length = 0 Then Return ""
                Return width & " x " & height
            End Get
        End Property

        Private Shared Function LeadingNumber(text As String) As String
            Dim value = If(text, "").Trim()
            Dim length = 0
            While length < value.Length AndAlso Char.IsDigit(value(length))
                length += 1
            End While
            Return value.Substring(0, length)
        End Function

        Public Property Megapixels As String = ""
        Public Property AspectRatio As String = ""
        Public Property ColorSpace As String = ""
        Public Property GPS As String = ""
        ''' Die Koordinate zu <see cref="GPS"/> als Zahl. Der Text ist nur zur Anzeige: er folgt der
        ''' Sprache des Rechners, und dort ist das Minus nicht ueberall das Zeichen "-".
        Public Property GpsLatitude As Double?
        Public Property GpsLongitude As Double?
        ''' Die Koordinate aus dem eingebetteten XMP oder dem Container eines Videos, nur wenn das
        ''' EXIF keine traegt. Getrennt gefuehrt, weil sie HINTER der Beistelldatei steht
        ''' (ExtractSearchFields): dort liegt bei PNG, HEIC, TIFF und Video der von Hand gesetzte Ort.
        Public Property EmbeddedLatitude As Double?
        Public Property EmbeddedLongitude As Double?
        ''' <summary>Woher die Koordinate in diesen Daten kommt (ExifService.ApplySidecarPlace).</summary>
        Public Property PlaceOrigin As PlaceOrigin = PlaceOrigin.Image
        ''' <summary>Die Hoehe in Metern aus der Beistelldatei, nur wenn die Koordinate von dort kommt.</summary>
        Public Property SidecarAltitude As Double?
        ''' <summary>Ort und Land im Bild gehoeren zu einer Koordinate, die in der Beistelldatei
        ''' korrigiert ist, und gelten deshalb nicht mehr.</summary>
        Public Property PlaceNamesOutdated As Boolean
        Public Property Copyright As String = ""
        Public Property Software As String = ""
        ''' <summary>Die Bewertung IN der Datei: aus dem XMP, bei einer RAF ohne XMP-Bewertung aus dem
        ''' Herstellerblock (FujifilmMakernoteRating). Nothing ohne Angabe.</summary>
        Public Property XmpRating As Integer?
        ''' <summary>Das Farbetikett aus dem XMP der Datei als Hex-Wert der Palette, leer ohne oder bei
        ''' einer Beschriftung, die keine unserer Farben nennt.</summary>
        Public Property XmpColorLabel As String = ""
        ''' <summary>Behalten (1) oder verworfen (-1) aus dem XMP der Datei, Nothing ohne Angabe.</summary>
        Public Property XmpPickState As Integer?
        Public Property ExifTags As New List(Of ExifTag)()
        Public Property IptcTags As New List(Of ExifTag)()
        Public Property XmpTags As New List(Of ExifTag)()
        ''' <summary>Die Tags des eingebetteten ICC-Profils, zusätzlich zu ihrem Auftritt im
        ''' EXIF-Tag-Baum - für die Zusammenfassung am ICC-Badge (Profilname, Farbraum, Rendering
        ''' Intent), die sonst zwischen den EXIF-Einträgen untergehen würde.</summary>
        Public Property IccTags As New List(Of ExifTag)()
        ''' <summary>True, wenn die Datei ein eingebettetes ICC-Farbprofil trägt (MetadataExtractor
        ''' IccDirectory). Steuert das ICC-Badge in der Galerie - analog zu den EXIF/IPTC/XMP-Badges.</summary>
        Public Property HasIccProfile As Boolean

        ''' <summary>Die Stichwörter, die IN der Datei stehen: IPTC 2:25 Keywords, dc:subject und
        ''' lr:hierarchicalSubject. Flach, entdoppelt und schon auf die Schreibweise der Tags-Spalte
        ''' gebracht (siehe LibraryService.NormalizeKeyword).
        '''
        ''' Sie stehen NEBEN IptcTags/XmpTags und nicht darin: dort liegt der Anzeigetext, bei IPTC
        ''' sogar als eine mit Semikolon zusammengefügte Zeile (MetadataExtractor
        ''' IptcDescriptor.GetKeywordsDescription). Ein Stichwort darf selbst ein Semikolon tragen,
        ''' und aus dieser Zeile wäre es nicht mehr herauszutrennen - deshalb die Einzelwerte aus
        ''' IptcDirectory.GetKeywords().</summary>
        Public Property EmbeddedKeywords As New List(Of String)()
        ''' <summary>Interne Stichwoerter von darktable, nicht in <see cref="EmbeddedKeywords"/>
        ''' (<see cref="KeywordXmpFields.KeywordReading"/>).</summary>
        Public Property InternalKeywords As New List(Of String)()

        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe, wie sie gelten
        ''' (Beistelldatei vor XMP vor IPTC, siehe ImageDescriptionService). Gesetzt in
        ''' ExifService.WithSidecarOverrides, also erst NACH dem Zwischenspeicher: die Beistelldatei
        ''' kann sich aendern, ohne dass die Bilddatei es tut. Fuer das Infopanel.</summary>
        Public Property Description As New ImageDescription()
    End Class

    ''' <summary>Wer ueber den Aufnahmeort entscheidet.</summary>
    Public Enum PlaceOrigin
        ''' Die Bilddatei: die Beistelldatei nennt keinen Ort oder denselben.
        Image
        ''' Eine andere Koordinate in der Beistelldatei.
        Sidecar
        ''' Der Vermerk in der Beistelldatei: der Anwender hat den Ort geloescht.
        Removed
    End Enum

    ''' <summary>Was die Beistelldatei ueber den Aufnahmeort eines Bilds sagt, fuer die Ausgabe
    ''' (<see cref="ExifService.ReadSidecarPlace"/>). Die Zahlen gelten nur bei
    ''' <see cref="PlaceOrigin.Sidecar"/>.</summary>
    Friend Structure SidecarPlace
        Public Origin As PlaceOrigin
        Public Latitude As Double
        Public Longitude As Double
        Public Altitude As Double?
        Public NamesOutdated As Boolean
    End Structure

    Public Class ExifService

        Private Class ExifCacheEntry
            Public Property LastWriteUtc As DateTime
            Public Property Size As Long
            Public Property Data As ExifData
            ''' <summary>Der Umzugsstand vor dem Lesen: nach einem Tausch kann unter dem Pfad ein anderes Bild mit
            ''' gleicher Zeit und Groesse liegen.</summary>
            Public Property Epoch As Long
            ''' <summary>Die Stelle in <see cref="_cacheOrder"/>, damit ein Treffer sie ohne Suche
            ''' nach vorn holt.</summary>
            Public Property OrderNode As LinkedListNode(Of String)
        End Class

        ''' <summary>Hoechstens so viele Dateien bleiben im Speicher, die zuletzt benutzten.
        '''
        ''' OHNE GRENZE wuchs er mit jeder gelesenen Datei bis zum Ende der Sitzung: der Katalogindex
        ''' und die Ordnerlaeufe der Galerie lesen jede Datei hierueber, und jeder Eintrag traegt die
        ''' vollstaendigen Tag-Listen, bei einer RAW samt MakerNote einige hundert. Ueber einen grossen
        ''' Bestand waren das Hunderte Megabyte, die niemand mehr brauchte - deren Ergebnis steht
        ''' ohnehin im Katalog. Gebraucht wird der Speicher beim Blaettern in Betrachter und Editor,
        ''' und dafuer genuegt die Nachbarschaft des gerade gezeigten Bildes.</summary>
        Private Const MaxCacheEntries As Integer = 1024

        ''' <summary>Die Pfade des Speichers, zuletzt benutzt vorn. Nur unter <see cref="_cacheLock"/>.</summary>
        Private Shared ReadOnly _cacheOrder As New LinkedList(Of String)()

        Private Shared ReadOnly _cacheLock As New Object()
        ' XMP-Sidecars gehören oft FREMDEN Programmen. Deshalb atomar schreiben
        ' (temp + Move) und serialisiert, damit ein Abbruch mitten im Schreiben die fremde Datei nicht
        ' abgeschnitten/unlesbar zurücklässt und zwei Schreiber sich nicht überholen. Friend, weil
        ' die Gesichtsregionen (XmpFaceRegionService.WriteRegions) dieselbe Datei unter derselben
        ' Sperre schreiben.
        Friend Shared ReadOnly _sidecarWriteLock As New Object()

        ''' <summary>Haelt dieser Faden die Schreibsperre der XMP-Beistelldateien? (CatalogFileBatch)</summary>
        Friend Shared ReadOnly Property HoldsSidecarWriteLock As Boolean
            Get
                Return Threading.Monitor.IsEntered(_sidecarWriteLock)
            End Get
        End Property
        ' Pfad-Schluessel: PathIdentity.Comparer statt OrdinalIgnoreCase. Auf Linux sind
        ' /Bilder/RAW.jpg und /Bilder/raw.jpg zwei Dateien - vorher teilten sie sich den
        ' EXIF-Eintrag, die zweite Datei bekam also die Aufnahmedaten der ersten angezeigt.
        Private Shared ReadOnly _cache As New Dictionary(Of String, ExifCacheEntry)(PathIdentity.Comparer)

        ''' <summary>Was aus der Beistelldatei den eingebetteten Wert schlaegt - Urheberrechtshinweis
        ''' und Aufnahmezeit -, gemerkt an DEREN Zeitstempel und Groesse, nicht an denen der Bilddatei.
        '''
        ''' Warum ein eigener Zwischenspeicher: der Blick in die Beistelldatei liegt bewusst
        ''' AUSSERHALB des EXIF-Zwischenspeichers (siehe WithSidecarOverrides), damit ein frisch
        ''' geschriebener Wert sofort ankommt. Ohne diesen zweiten Speicher hiesse das aber, dass
        ''' JEDER Aufruf die Datei neu einliest und als XML zergliedert - auch der, den der
        ''' EXIF-Speicher gerade aus dem Aermel geschuettelt hat. Der Katalogindex geht ueber
        ''' Tausende Dateien, und in einem RAW-Bestand liegt neben fast jeder eine Beistelldatei.
        '''
        ''' Geprueft wird weiterhin bei jedem Aufruf, OB eine danebenliegt und ob sie sich geaendert
        ''' hat - das sind zwei Dateiabfragen und keine Zergliederung.
        '''
        ''' Die beiden Zeiten stehen im EXIF-Rohformat ("yyyy:MM:dd HH:mm:ss"), weil sie genau die
        ''' Felder ersetzen, die der Leser aus der Bilddatei in diesem Format liefert.</summary>
        Private Class SidecarOverrideEntry
            Public Property SidecarPath As String
            ''' <summary>Wie ExifCacheEntry.Epoch.</summary>
            Public Property Epoch As Long
            Public Property LastWriteUtc As DateTime
            Public Property Size As Long
            Public Property Copyright As String = ""
            Public Property CaptureDate As String = ""
            ''' <summary>Die Zone der Aufnahmezeit, wenn die Beistelldatei eine nennt, sonst leer.</summary>
            Public Property CaptureOffset As String = ""
            Public Property ModifyDate As String = ""
            ''' <summary>Titel, Beschreibung und die uebrigen beschreibenden Felder (siehe
            ''' ImageDescriptionService). Liegen hier, damit der Katalog sie beim Einlesen nicht
            ''' jedes Mal aus der Beistelldatei neu zergliedert.</summary>
            Public Property Description As New ImageDescription()
            ''' <summary>Die Koordinate, nur wenn beide Werte dastehen und sie ein Ort sein kann.</summary>
            Public Property Latitude As Double?
            Public Property Longitude As Double?
            Public Property Altitude As Double?
            ''' <summary>Der Vermerk <see cref="PlaceRemovedName"/>.</summary>
            Public Property PlaceRemoved As Boolean
        End Class

        Private Shared ReadOnly _sidecarOverrideCache As New Concurrent.ConcurrentDictionary(Of String, SidecarOverrideEntry)(PathIdentity.Comparer)

        ''' <summary>
        ''' EXIF ändert sich nach der Aufnahme normalerweise nicht mehr nachträglich - ein
        ''' In-Memory-Cache (pro Datei über LastWriteTimeUtc+Größe validiert, analog zum
        ''' Frische-Muster in ThumbnailCacheService) erspart das erneute Einlesen+Parsen, wenn
        ''' Viewer/Editor beim Navigieren wiederholt auf dasselbe Bild treffen. Liefert stets eine
        ''' frische Kopie zurück, da BuildImageInfo (ViewerViewModel/EditorViewModel) einzelne
        ''' Felder des Ergebnisses direkt nachträglich setzt (Megapixel, Seitenverhältnis etc.) -
        ''' ein geteiltes Cache-Objekt dürfte dadurch nicht verändert werden.
        ''' </summary>
        Public Shared Function ReadExif(imagePath As String) As ExifData
            Dim origin As FileOrigin = Nothing
            Dim data = ReadImageExif(imagePath, origin)
            If data Is Nothing Then Return New ExifData With {.Origin = origin}
            Return WithSidecarOverrides(imagePath, data, origin)
        End Function

        ''' <summary>Was die Bilddatei allein traegt, ohne Beistelldatei und Kataloge, als eigene Kopie aus
        ''' dem Zwischenspeicher. Nothing ohne Pfad oder Datei.</summary>
        Private Shared Function ReadImageExif(imagePath As String, ByRef origin As FileOrigin) As ExifData
            If String.IsNullOrWhiteSpace(imagePath) Then Return Nothing

            ' Vor dem ersten Blick auf die Datei.
            Dim epoch = MovedPaths.Epoch
            Dim fileInfo = New System.IO.FileInfo(imagePath)
            origin = FileOrigin.Take(imagePath, fileInfo)
            If Not fileInfo.Exists Then Return Nothing
            Dim lastWriteUtc = fileInfo.LastWriteTimeUtc
            Dim size = fileInfo.Length

            SyncLock _cacheLock
                Dim entry As ExifCacheEntry = Nothing
                If _cache.TryGetValue(imagePath, entry) AndAlso entry.LastWriteUtc = lastWriteUtc AndAlso entry.Size = size AndAlso
                   Not MovedPaths.InvolvedSince(imagePath, entry.Epoch) Then
                    _cacheOrder.Remove(entry.OrderNode)
                    _cacheOrder.AddFirst(entry.OrderNode)
                    Return CloneExifData(entry.Data)
                End If
            End SyncLock

            Dim freshData = ReadExifCore(imagePath, fileInfo)

            SyncLock _cacheLock
                RemoveCacheEntry(imagePath)
                Dim node = _cacheOrder.AddFirst(imagePath)
                _cache(imagePath) = New ExifCacheEntry With {.Epoch = epoch, .LastWriteUtc = lastWriteUtc, .Size = size, .Data = freshData, .OrderNode = node}
                While _cache.Count > MaxCacheEntries AndAlso _cacheOrder.Last IsNot Nothing
                    RemoveCacheEntry(_cacheOrder.Last.Value)
                End While
            End SyncLock

            Return CloneExifData(freshData)
        End Function

        ''' <summary>Legt Urheberrechtshinweis, Aufnahmezeit und Aufnahmeort aus der Beistelldatei ueber die
        ''' eingebetteten Werte. XMP geht vor - das ist die Leseregel des Standards fuer diese Felder
        ''' (XMP vor IPTC vor EXIF), und es ist zugleich die einzige Reihenfolge, die hier
        ''' funktioniert: an alles, was wir nicht selbst beschreiben (RAW, PSD, HEIC, PNG), schreibt
        ''' FerrumPix sie NUR daneben.
        '''
        ''' ZEIT UND ORT MUESSEN VORGEHEN, NICHT NUR EINSPRINGEN. Eine Aufnahmezeit steht fast immer
        ''' im Bild, bei Telefon, Drohne und mancher Kamera auch eine Koordinate, und beim Korrigieren
        ''' ist genau der Wert im Bild der ueberholte. Eine Regel "nur wenn leer" liesse ihn gewinnen,
        ''' und der naechste Kataloglauf schriebe ihn zurueck. Der Ort hat eigene Regeln fuer das
        ''' Loeschen, siehe <see cref="ApplySidecarPlace"/>.
        '''
        ''' WARUM HIER UND NICHT IN ReadExifCore - zwei Gruende, jeder fuer sich ausreichend:
        '''
        ''' 1. Der ZWISCHENSPEICHER haengt an Zeitstempel und Groesse der BILDDATEI. Eine
        '''    Beistelldatei zu schreiben aendert daran nichts, der Eintrag bliebe also gueltig und
        '''    gaebe den alten (leeren) Hinweis zurueck - unmittelbar nach dem Setzen. Aufgesetzt
        '''    wird deshalb NACH dem Zwischenspeicher, auf der Kopie; gespeichert bleibt der
        '''    eingebettete Wert, sonst ueberlebte ein geloeschter Hinweis in der Ablage.
        ''' 2. Der Kern steigt bei einer Datei, die sich nicht auswerten laesst, VORZEITIG aus. Eine
        '''    RAW-Datei, mit der der Leser nichts anfangen kann, haette dann keinen Hinweis, obwohl
        '''    einer danebenliegt.
        '''
        ''' Nur EINE Vorrangregel im ganzen Programm: `CopyrightService.ReadCopyright` liest ueber
        ''' genau diesen Weg. Zwei Regeln fuer dasselbe Feld hiessen, dass die Info-Leiste den einen
        ''' und der Dialog den anderen Wert zeigt, sobald eine Datei beides traegt.</summary>
        Private Shared Function WithSidecarOverrides(imagePath As String, data As ExifData, origin As FileOrigin) As ExifData
            If data Is Nothing Then Return data
            data.Origin = origin
            ' Die beschreibenden Felder aus derselben Rangfolge wie Dialog und Katalog; hier, weil
            ' auch sie aus der Beistelldatei kommen koennen (Grund 1 unten).
            Try
                data.Description = ImageDescriptionService.FromExifData(data, imagePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.Beschreibung", ex)
            End Try
            Dim fromSidecar = ReadSidecarOverrides(imagePath)
            If fromSidecar IsNot Nothing Then
                If Not String.IsNullOrWhiteSpace(fromSidecar.Copyright) Then data.Copyright = fromSidecar.Copyright
                If Not String.IsNullOrWhiteSpace(fromSidecar.CaptureDate) Then
                    data.DateTaken = fromSidecar.CaptureDate
                    data.DateTakenIsFallback = False
                    ' Ohne eigene Zone behaelt die Zeit die der Datei: so schreibt FerrumPix eine
                    ' korrigierte Zeit (ohne Zone), und das Referenzprogramm behaelt sie ebenso bei.
                    If fromSidecar.CaptureOffset.Length > 0 Then data.DateTakenOffset = fromSidecar.CaptureOffset
                End If
                If Not String.IsNullOrWhiteSpace(fromSidecar.ModifyDate) Then data.DateModifiedExif = fromSidecar.ModifyDate
                ApplySidecarPlace(imagePath, data, fromSidecar)
            End If
            ApplyImportedMetadata(imagePath, data)
            Return data
        End Function

        ''' <summary>Bis hierher (in Grad, rund zwei Meter) gelten zwei Koordinaten als dieselbe: das XMP traegt
        ''' Minuten mit Nachkommastellen, das EXIF Brueche, und gelesen wird auf fuenf Stellen.</summary>
        Friend Const SamePlaceDegrees As Double = 0.00002

        ''' <summary>Ab hier (in Grad, rund hundert Meter) gehoeren Ort und Land im Bild nicht mehr zur
        ''' korrigierten Koordinate.</summary>
        Friend Const OtherPlaceDegrees As Double = 0.001

        ''' <summary>Legt den Aufnahmeort der Beistelldatei ueber den des Bilds, nur bei Formaten, in die
        ''' FerrumPix den Ort nicht oder nur ersetzend schreibt. Im JPEG steht das Setzen in der Datei selbst,
        ''' und die Beistelldatei springt nur ein (ExtractSearchFields). PNG und WebP bekommen einen Ort nur
        ''' in die Datei, wenn dort schon einer steht; die Beistelldatei zieht dann mit.
        '''
        ''' - Nennt sie eine andere Koordinate, gilt diese.
        ''' - Traegt sie den Vermerk <see cref="PlaceRemovedName"/>, gilt keiner. Die Koordinate des Bilds
        '''   neben dem Vermerk hebt ihn nicht auf: andere Programme schreiben sie beim Sichern aus dem Bild
        '''   in die Beistelldatei ab, ohne dass jemand einen Ort gesetzt haette.
        ''' - Sonst bleibt der Ort des Bilds.</summary>
        Private Shared Sub ApplySidecarPlace(imagePath As String, data As ExifData, fromSidecar As SidecarOverrideEntry)
            If GeotagService.IsJpegPath(imagePath) Then Return
            Dim latitude = If(data.GpsLatitude, data.EmbeddedLatitude)
            Dim longitude = If(data.GpsLongitude, data.EmbeddedLongitude)
            Dim inImage = latitude.HasValue AndAlso longitude.HasValue
            Dim inSidecar = fromSidecar.Latitude.HasValue AndAlso fromSidecar.Longitude.HasValue
            Dim apart = If(inImage AndAlso inSidecar,
                           Math.Max(Math.Abs(latitude.Value - fromSidecar.Latitude.Value),
                                    Math.Abs(longitude.Value - fromSidecar.Longitude.Value)), 0.0)
            Dim isNew = inSidecar AndAlso (Not inImage OrElse apart > SamePlaceDegrees)

            If isNew Then
                data.PlaceOrigin = PlaceOrigin.Sidecar
                data.GpsLatitude = fromSidecar.Latitude
                data.GpsLongitude = fromSidecar.Longitude
                data.GPS = $"{fromSidecar.Latitude.Value:F5}°, {fromSidecar.Longitude.Value:F5}°"
                data.SidecarAltitude = fromSidecar.Altitude
                data.PlaceNamesOutdated = inImage AndAlso apart > OtherPlaceDegrees
            ElseIf fromSidecar.PlaceRemoved Then
                data.PlaceOrigin = PlaceOrigin.Removed
                data.GpsLatitude = Nothing
                data.GpsLongitude = Nothing
                data.GPS = ""
            Else
                Return
            End If
            data.EmbeddedLatitude = Nothing
            data.EmbeddedLongitude = Nothing
        End Sub

        ''' <summary>Was die Beistelldatei ueber den Aufnahmeort sagt, fuer die Wege, die Aufnahmedaten in
        ''' eine neue Datei uebernehmen: sie lesen die Bilddatei selbst und braechten einen korrigierten
        ''' oder geloeschten Ort sonst mit.</summary>
        Friend Shared Function ReadSidecarPlace(imagePath As String) As SidecarPlace
            If String.IsNullOrWhiteSpace(imagePath) OrElse GeotagService.IsJpegPath(imagePath) OrElse
               String.IsNullOrEmpty(XmpSidecarService.FindSidecar(imagePath)) Then Return New SidecarPlace()
            Dim data = ReadExif(imagePath)
            Dim result As New SidecarPlace With {.Origin = data.PlaceOrigin}
            If data.PlaceOrigin = PlaceOrigin.Sidecar Then
                result.Latitude = data.GpsLatitude.Value
                result.Longitude = data.GpsLongitude.Value
                result.Altitude = data.SidecarAltitude
                result.NamesOutdated = data.PlaceNamesOutdated
            End If
            Return result
        End Function

        ''' <summary>Nennt das Bild ohne seine Beistelldatei einen Ort, als Koordinate oder Namen, selbst oder
        ''' ueber einen uebernommenen Katalog? Dann kaeme ein geloeschter Ort ohne Vermerk zurueck.</summary>
        Friend Shared Function HasPlaceWithoutSidecar(imagePath As String) As Boolean
            Dim origin As FileOrigin = Nothing
            Dim data = ReadImageExif(imagePath, origin)
            If data Is Nothing Then Return False
            If data.GpsLatitude.HasValue OrElse data.EmbeddedLatitude.HasValue OrElse
               CityInImage(data).Length > 0 OrElse CountryInImage(data).Length > 0 Then Return True
            ApplyImportedMetadata(imagePath, data)
            Return Not String.IsNullOrEmpty(data.GPS) OrElse Not String.IsNullOrWhiteSpace(data.ImportedCity) OrElse
                   Not String.IsNullOrWhiteSpace(data.ImportedCountry)
        End Function

        ''' <summary>Was aus dem Katalog des Referenzprogramms uebernommen wird
        ''' (ForeignCatalogService.ImportedMetadata), NACH der Beistelldatei und aus demselben Grund
        ''' hinter dem Zwischenspeicher: der Katalog aendert sich, ohne dass die Bilddatei es tut.
        ''' Quelle ist bei RAW und PSD der Block in der .fpxmp (bleibt, auch wenn der Katalog weg ist),
        ''' sonst und solange es keinen Block gibt der Katalog selbst, nur bei eingeschaltetem Schalter.
        ''' Danach, am selben Schalter, die .rrdata eines anderen Entwicklers
        ''' (RrdataSidecarService.ReadImported) fuer jedes Format: sie liegt neben dem Foto und wandert
        ''' mit, eine Abschrift in die .fpxmp braucht es fuer sie nicht. Geschrieben wird hier nichts.
        '''
        ''' - Die AUFNAHMEZEIT gilt nach ForeignCatalogService.EditedCaptureTime: solange die Datei
        '''   noch die Zeit von vor der Aenderung traegt oder gar keine. Ihre Zone nur, wenn der
        '''   Katalog eine kennt, sonst bleibt die der Datei.
        ''' - COPYRIGHT, KOORDINATE, ORT UND LAND nur, wo Datei und XMP-Beistelldatei schweigen: was
        '''   dort steht, hat jemand an der Datei selbst gesetzt, auch in FerrumPix. Die Koordinate
        '''   geht nach data.GPS, aber nur, wenn auch die Beistelldatei keine traegt: ExtractSearchFields
        '''   nimmt data.GPS vor der Beistelldatei, eine dort von Hand gesetzte Koordinate verloere
        '''   sonst gegen die fremde. Ein geloeschter Ort (PlaceOrigin.Removed) kommt auch von hier nicht zurueck.
        '''
        ''' AUF DEM OBERFLAECHENFADEN NUR DER SCHON GELESENE STAND. Das erste Einlesen eines grossen
        ''' Katalogs dauert Sekunden; Ordnerlauf und Katalogindex laufen im Hintergrund und warten es ab.</summary>
        Private Shared Sub ApplyImportedMetadata(imagePath As String, data As ExifData)
            Try
                Dim imported = RawSidecarService.TryReadImported(imagePath)
                If imported Is Nothing AndAlso ForeignCatalogService.IsEnabled Then
                    Dim entry = If(Avalonia.Threading.Dispatcher.UIThread.CheckAccess(),
                                   ForeignCatalogService.LookupIfLoaded(imagePath),
                                   ForeignCatalogService.Lookup(imagePath))
                    imported = ForeignCatalogService.ImportedMetadataFor(entry)
                End If
                ' Die .rrdata eines anderen Entwicklers kommt als letzte Quelle, wie bei Bewertung und
                ' Stichwoertern (Pp3SidecarService.Read): sie fuellt je Feld nur, was der Katalog
                ' offen laesst. Eine Aufnahmezeit traegt sie nicht.
                Dim fromRrdata = RrdataSidecarService.ReadImported(imagePath)
                If imported Is Nothing AndAlso fromRrdata Is Nothing Then Return
                If imported IsNot Nothing Then
                    Dim edited = ForeignCatalogService.EditedCaptureTime(imported, data.DateTaken, data.DateTakenIsFallback)
                    If edited.Length > 0 Then
                        data.DateTaken = edited
                        data.DateTakenIsFallback = False
                        If imported.CaptureOffset.Length > 0 Then data.DateTakenOffset = imported.CaptureOffset
                    End If
                End If
                Dim city = ""
                Dim country = ""
                For Each source In {imported, fromRrdata}
                    If source Is Nothing Then Continue For
                    If String.IsNullOrWhiteSpace(data.Copyright) AndAlso source.Copyright.Length > 0 Then data.Copyright = source.Copyright
                    If data.PlaceOrigin = PlaceOrigin.Removed Then Continue For
                    If String.IsNullOrWhiteSpace(data.GPS) AndAlso Not data.EmbeddedLatitude.HasValue AndAlso source.HasCoordinates Then
                        Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
                        Dim sidecar = If(String.IsNullOrEmpty(sidecarPath), Nothing, XmpSidecarService.ReadSidecar(sidecarPath))
                        If sidecar Is Nothing OrElse Not sidecar.GpsLatitude.HasValue Then
                            data.GPS = $"{source.Latitude.Value.ToString("F5", CultureInfo.InvariantCulture)}°, {source.Longitude.Value.ToString("F5", CultureInfo.InvariantCulture)}°"
                        End If
                    End If
                    If city.Length = 0 Then city = source.City
                    If country.Length = 0 Then country = source.Country
                Next
                data.ImportedCity = city
                data.ImportedCountry = country
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.ImportedMetadata", ex)
            End Try
        End Sub

        ''' <summary>Die Aufnahmezeit aus dem XMP-Paket IN der Datei, im EXIF-Rohformat, und ihre Zone,
        ''' beides leer, wenn keine dasteht oder keine gegen das EXIF ankommt.
        '''
        ''' Dieselbe Reihenfolge wie bei der Beistelldatei (ParseSidecarOverrides): exif:DateTimeOriginal,
        ''' dann xmp:CreateDate (die XMP-Fassung von DateTimeDigitized, in aelteren Dateien und bei
        ''' manchen Bildverwaltungen allein), dann photoshop:DateCreated (die IPTC-Entsprechung, oft nur
        ''' ein Datum). Jedes Feld hat einen Rang wie die EXIF-Zeit, gegen die es antritt
        ''' (<paramref name="exifRank"/>: 4 Aufnahmezeit, 3 Digitalisierungszeit, 1 Aenderungsdatum,
        ''' 0 keine): exif:DateTimeOriginal 4, xmp:CreateDate 3, photoshop:DateCreated 2. Ein Feld
        ''' zaehlt, wenn sein Rang hoeher ist, bei <paramref name="xmpWinsTie"/> auch bei gleichem Rang.
        ''' So bleibt photoshop:DateCreated beim alten Zuschnitt: nur, wenn die Datei sonst keine
        ''' Aufnahmezeit traegt.
        '''
        ''' GESPEICHERT WIRD DIE UHRZEIT VOR ORT, die Zone daneben (ParseXmpClock). Konverter schreiben
        ''' die Zone der Kamera dazu ("2018-06-24T12:14:49-04:00"), und im EXIF daneben steht 12:14:49
        ''' ohne Zone. Umgerechnet in die Zone des Rechners wird erst fuer die Anzeige
        ''' (ToDisplayTime); Sortierung und Suche bleiben bei der Uhrzeit, wie im Referenzprogramm.</summary>
        Private Shared Function EmbeddedXmpCaptureDate(directories As IReadOnlyList(Of MetadataExtractor.Directory),
                                                       exifRank As Integer,
                                                       xmpWinsTie As Boolean) As (Clock As String, Offset As String)
            If directories Is Nothing Then Return ("", "")
            Dim candidates As (Ns As String, Name As String, Rank As Integer)() = {
                ("http://ns.adobe.com/exif/1.0/", "DateTimeOriginal", 4),
                ("http://ns.adobe.com/xap/1.0/", "CreateDate", 3),
                ("http://ns.adobe.com/photoshop/1.0/", "DateCreated", 2)}
            Dim fields = candidates.Where(Function(c) c.Rank > exifRank OrElse (xmpWinsTie AndAlso c.Rank = exifRank)).ToList()
            If fields.Count = 0 Then Return ("", "")
            For Each xmpDirectory In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                Dim meta = xmpDirectory.XmpMeta
                If meta Is Nothing Then Continue For
                For Each field In fields
                    Dim raw As String = Nothing
                    Try
                        ' Der Rohwert: GetPropertyString liest eine Zeit als Datum und gibt sie in
                        ' der Zone dieses Rechners zurueck, also genau die Umrechnung, die hier nicht
                        ' sein soll.
                        raw = meta.GetProperty(field.Ns, field.Name)?.Value
                    Catch
                        ' Ein kaputter Eintrag ist wie keiner.
                    End Try
                    Dim parsed = ParseXmpClock(raw)
                    If parsed.Clock.HasValue Then
                        Return (parsed.Clock.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture), parsed.Offset)
                    End If
                Next
            Next
            Return ("", "")
        End Function

        ''' <summary>Die Koordinate, die eine Datei OHNE GPS im EXIF selbst traegt: aus dem
        ''' eingebetteten XMP (manche Programme zum Verorten schreiben nur dorthin) oder aus den
        ''' Metadaten eines Videos (ISO 6709, so schreiben es Telefone). Nothing, wenn keine dasteht
        ''' oder sie nicht sicher zu lesen ist; 0/0 zaehlt wie beim EXIF als keine.</summary>
        Private Shared Function EmbeddedCoordinates(directories As IReadOnlyList(Of MetadataExtractor.Directory)) As (Latitude As Double, Longitude As Double)?
            If directories Is Nothing Then Return Nothing
            For Each xmpDirectory In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                Dim embedded = XmpCoordinates(xmpDirectory)
                If embedded.HasValue Then Return embedded
            Next
            For Each header In directories.OfType(Of QuickTimeMetadataHeaderDirectory)()
                Dim parsed = ParseIso6709(header.GetDescription(QuickTimeMetadataHeaderDirectory.TagGpsLocation))
                If parsed.HasValue Then Return parsed
            Next
            Return Nothing
        End Function

        Private Shared Function XmpCoordinates(directory As MetadataExtractor.Formats.Xmp.XmpDirectory) As (Latitude As Double, Longitude As Double)?
            Dim meta = directory.XmpMeta
            If meta Is Nothing Then Return Nothing
            Try
                Dim latitude = XmpSidecarService.ParseCoordinate(meta.GetProperty("http://ns.adobe.com/exif/1.0/", "GPSLatitude")?.Value)
                Dim longitude = XmpSidecarService.ParseCoordinate(meta.GetProperty("http://ns.adobe.com/exif/1.0/", "GPSLongitude")?.Value)
                If latitude.HasValue AndAlso longitude.HasValue AndAlso IsUsableCoordinate(latitude.Value, longitude.Value) Then
                    Return (latitude.Value, longitude.Value)
                End If
            Catch
                ' Ein kaputter Eintrag ist wie keiner.
            End Try
            Return Nothing
        End Function

        ''' <summary>Alle Koordinaten, die eine JPEG-, PNG- oder WebP-Datei selbst traegt, aus EXIF und XMP. Sie
        ''' koennen sich widersprechen, wenn ein Programm nur eine der Stellen nachgezogen hat.</summary>
        Friend Shared Function PlacesInFile(imagePath As String) As List(Of (Latitude As Double, Longitude As Double))
            Dim result As New List(Of (Latitude As Double, Longitude As Double))()
            Try
                Dim directories = ReadMetadataDirectories(imagePath)
                For Each gps In directories.OfType(Of GpsDirectory)()
                    Dim location = gps.GetGeoLocation()
                    If location.HasValue AndAlso Not location.Value.IsZero Then result.Add((location.Value.Latitude, location.Value.Longitude))
                Next
                For Each xmpDirectory In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                    Dim embedded = XmpCoordinates(xmpDirectory)
                    If embedded.HasValue Then result.Add(embedded.Value)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.PlacesInFile", ex)
            End Try
            Return result
        End Function

        ''' <summary>Traegt einer der Knoten exif:GPSLatitude?</summary>
        Friend Shared Function CarriesXmpCoordinates(descriptions As IEnumerable(Of XElement)) As Boolean
            Dim name = XName.Get("GPSLatitude", "http://ns.adobe.com/exif/1.0/")
            Return descriptions.Any(Function(d) ReadSidecarValue(d, name).Length > 0)
        End Function

        ''' <summary>Zieht die Beistelldatei neben einer Datei nach, in der der Ort gerade gesetzt wurde. Nur, was
        ''' schon dasteht: angelegt wird nichts, und ohne Ort darin bleibt sie Byte fuer Byte. Liegt ihre
        ''' eigene Koordinate weit weg, gehen auch ihre Ortsnamen heraus.</summary>
        Friend Shared Sub UpdateSidecarPlace(imagePath As String, change As PlaceChange)
            If String.IsNullOrEmpty(XmpSidecarService.FindSidecar(imagePath)) Then Return
            Dim written = EditXmpSidecar(imagePath, createIfMissing:=False,
                edit:=Function(descriptions, target)
                          Dim all = descriptions.ToList()
                          Dim own = Function(name As String) all.
                              Select(Function(d) XmpSidecarService.ParseCoordinate(ReadSidecarValue(d, XName.Get(name, "http://ns.adobe.com/exif/1.0/")))).
                              FirstOrDefault(Function(v) v.HasValue)
                          Dim latitude = own("GPSLatitude"), longitude = own("GPSLongitude")
                          Dim apart = latitude.HasValue AndAlso longitude.HasValue AndAlso
                              Math.Max(Math.Abs(latitude.Value - change.Latitude.Value), Math.Abs(longitude.Value - change.Longitude.Value)) > OtherPlaceDegrees
                          Return ImageProcessor.ChangePlaceInXmp(all, target, New PlaceChange With {
                              .Latitude = change.Latitude, .Longitude = change.Longitude, .Altitude = change.Altitude,
                              .RemoveNames = change.RemoveNames OrElse apart})
                      End Function)
            If String.IsNullOrEmpty(written) Then DiagnosticLogService.LogAlways("Exif.UpdateSidecarPlace", "Beistelldatei nicht nachgezogen")
        End Sub

        ''' <summary>Eine Koordinate nach ISO 6709 in Dezimalgrad ("+48.8577+002.2950+035.0/"). Die
        ''' Formen mit Minuten oder Sekunden (vier oder sechs Stellen vor dem Punkt) werden nicht
        ''' angenommen, statt sie falsch zu verstehen.</summary>
        Friend Shared Function ParseIso6709(text As String) As (Latitude As Double, Longitude As Double)?
            Dim m = Regex.Match(If(text, "").Trim(), "^([+-][0-9]{1,2}(?:\.[0-9]+)?)([+-][0-9]{1,3}(?:\.[0-9]+)?)(?=[+-]|/|CRS|$)")
            If Not m.Success Then Return Nothing
            Dim latitude = Double.Parse(m.Groups(1).Value, NumberStyles.Float, CultureInfo.InvariantCulture)
            Dim longitude = Double.Parse(m.Groups(2).Value, NumberStyles.Float, CultureInfo.InvariantCulture)
            If Not IsUsableCoordinate(latitude, longitude) Then Return Nothing
            Return (latitude, longitude)
        End Function

        Private Shared Function IsUsableCoordinate(latitude As Double, longitude As Double) As Boolean
            Return GeotagService.IsValidCoordinate(latitude, longitude) AndAlso Not (latitude = 0.0 AndAlso longitude = 0.0)
        End Function

        Public Shared Sub Invalidate(imagePath As String)
            If String.IsNullOrWhiteSpace(imagePath) Then Return
            SyncLock _cacheLock
                RemoveCacheEntry(imagePath)
            End SyncLock
        End Sub

        ''' <summary>Nimmt einen Pfad aus dem Speicher UND aus der Reihenfolge. Nur unter
        ''' <see cref="_cacheLock"/>.</summary>
        Private Shared Sub RemoveCacheEntry(imagePath As String)
            Dim entry As ExifCacheEntry = Nothing
            If Not _cache.TryGetValue(imagePath, entry) Then Return
            _cache.Remove(imagePath)
            If entry.OrderNode?.List IsNot Nothing Then _cacheOrder.Remove(entry.OrderNode)
        End Sub

        ''' <summary>Trägt Größe und Erstell-/Änderungsdatum der Datei nach - für Aufrufer, die ihre
        ''' ExifData nicht aus der angezeigten Datei selbst gelesen haben (Katalog-Provisorium im
        ''' Viewer, .fpx/RAW im Editor, wo der Renderpfad in den Temp-Ordner zeigt).</summary>
        Public Shared Sub FillFileFacts(data As ExifData, imagePath As String)
            If data Is Nothing OrElse String.IsNullOrWhiteSpace(imagePath) Then Return
            If ImmichService.IsImmichPseudoPath(imagePath) Then Return
            Try
                Dim info = New System.IO.FileInfo(imagePath)
                If Not info.Exists Then Return
                data.FileSize = FormatFileSize(info.Length)
                data.FileCreated = FormatFileDate(info.CreationTime)
                data.FileModified = FormatFileDate(info.LastWriteTime)
            Catch
                ' Zugriffsfehler: Felder bleiben leer statt das Infopanel scheitern zu lassen.
            End Try
        End Sub

        Private Shared Function FormatFileSize(bytes As Long) As String
            Dim kb = bytes / 1024.0
            Return If(kb < 1024, $"{kb:F0} KB", $"{kb / 1024:F1} MB")
        End Function

        ''' <summary>Auf Linux liefern Dateisysteme ohne Geburtszeitstempel für CreationTime die
        ''' Unix-Epoche - so ein Scheindatum wäre schlimmer als gar keine Zeile, deshalb fällt alles
        ''' vor 1980 raus (die Zeile blendet sich dann aus).</summary>
        Private Shared Function FormatFileDate(value As DateTime) As String
            If value.Year < 1980 Then Return ""
            Return value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)
        End Function

        Private Shared Function CloneExifData(source As ExifData) As ExifData
            Return New ExifData With {
                .FileName = source.FileName,
                .FolderPath = source.FolderPath,
                .FileType = source.FileType,
                .FileSize = source.FileSize,
                .FileCreated = source.FileCreated,
                .FileModified = source.FileModified,
                .DateTaken = source.DateTaken,
                .DateTakenIsFallback = source.DateTakenIsFallback,
                .DateTakenOffset = source.DateTakenOffset,
                .ImportedCity = source.ImportedCity,
                .ImportedCountry = source.ImportedCountry,
                .DateModifiedExif = source.DateModifiedExif,
                .Camera = source.Camera,
                .CameraMake = source.CameraMake,
                .CameraModel = source.CameraModel,
                .Lens = source.Lens,
                .CaptureMode = source.CaptureMode,
                .MotionKind = source.MotionKind,
                .MotionId = source.MotionId,
                .FocalLength = source.FocalLength,
                .FocalLength35mm = source.FocalLength35mm,
                .Aperture = source.Aperture,
                .ShutterSpeed = source.ShutterSpeed,
                .ISO = source.ISO,
                .ExposureCompensation = source.ExposureCompensation,
                .ImageWidth = source.ImageWidth,
                .ImageHeight = source.ImageHeight,
                .Megapixels = source.Megapixels,
                .AspectRatio = source.AspectRatio,
                .ColorSpace = source.ColorSpace,
                .GPS = source.GPS,
                .GpsLatitude = source.GpsLatitude,
                .GpsLongitude = source.GpsLongitude,
                .EmbeddedLatitude = source.EmbeddedLatitude,
                .EmbeddedLongitude = source.EmbeddedLongitude,
                .Copyright = source.Copyright,
                .Software = source.Software,
                .XmpRating = source.XmpRating,
                .XmpColorLabel = source.XmpColorLabel,
                .XmpPickState = source.XmpPickState,
                .ExifTags = source.ExifTags,
                .IptcTags = source.IptcTags,
                .XmpTags = source.XmpTags,
                .IccTags = source.IccTags,
                .HasIccProfile = source.HasIccProfile,
                .EmbeddedKeywords = source.EmbeddedKeywords,
                .InternalKeywords = source.InternalKeywords
            }
        End Function

        Private Shared Function ReadExifCore(imagePath As String, info As System.IO.FileInfo) As ExifData
            Dim data = New ExifData()

            data.FileName = System.IO.Path.GetFileName(imagePath)
            data.FolderPath = If(System.IO.Path.GetDirectoryName(imagePath), "")
            data.FileType = System.IO.Path.GetExtension(imagePath).TrimStart("."c).ToUpperInvariant()
            data.FileSize = FormatFileSize(info.Length)
            data.FileCreated = FormatFileDate(info.CreationTime)
            data.FileModified = FormatFileDate(info.LastWriteTime)

            Try
                ' FPX ist ein Hybrid: allgemeine/technische Bilddaten beschreiben das gespeicherte
                ' composite.png; saemtliche Metadaten-Kategorien EXIF/IPTC/XMP/ICC werden aus base.*
                ' (Ursprungsbild) uebernommen. Bei normalen Bildern sind beide Quellen dieselbe Datei.
                Dim isFpx = FpxService.IsFpx(imagePath)
                ' JPEG XL kennt MetadataExtractor nicht; die Verzeichnisse kommen dort aus den Boxen
                ' der Datei, in derselben Form (siehe JxlDecodeService.ReadMetadataDirectories).
                Dim metaDirectories = If(isFpx,
                                         ReadFpxCompositeMetadata(imagePath),
                                         If(JxlDecodeService.IsSupportedJxl(imagePath),
                                            JxlDecodeService.ReadMetadataDirectories(imagePath),
                                            ReadMetadataDirectories(imagePath)))
                Dim captureDirectories = If(isFpx, ReadFpxBaseMetadata(imagePath), metaDirectories)

                If isFpx Then
                    CollectMetadataTags(captureDirectories, data, includeExif:=True, includeIptc:=True,
                                        includeXmp:=True, includeIcc:=True)
                Else
                    CollectMetadataTags(metaDirectories, data, includeExif:=True, includeIptc:=True,
                                        includeXmp:=True, includeIcc:=True)
                End If
                ' Nur bei einer RAF, die wir nie beschreiben. In ein JPEG schreibt die Anwendung ihre
                ' Bewertung selbst, und "keine" heisst dort, dass das Feld fehlt: ein dort entfernter
                ' Stern kaeme sonst beim naechsten Einlesen aus dem Herstellerblock zurueck.
                If Not data.XmpRating.HasValue AndAlso
                   String.Equals(Path.GetExtension(imagePath), ".raf", StringComparison.OrdinalIgnoreCase) Then
                    data.XmpRating = FujifilmMakernoteRating(metaDirectories)
                End If

                data.DateTaken = ReadableTimeAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.TagDateTimeOriginal)
                ' Eine Angabe, die keine Zeit ist, zaehlt ueberall hier als fehlend (ReadableTimeAcross).
                ' Rang der Zeit, die das EXIF liefert, fuer den Abgleich mit dem XMP unten (siehe
                ' EmbeddedXmpCaptureDate): 4 Aufnahmezeit, 3 Digitalisierungszeit, 1 nur das
                ' Aenderungsdatum, 0 gar keine.
                Dim exifDateRank = 0
                ' Die Zone der Aufnahmezeit (OffsetTimeOriginal, 0x9011, seit EXIF 2.31), nur mit einer
                ' Aufnahmezeit: sie gehoert zu genau diesem Feld.
                If data.DateTaken.Length > 0 Then
                    exifDateRank = 4
                    data.DateTakenOffset = NormalizeOffset(GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, &H9011))
                Else
                    ' Ohne Aufnahmezeit die Digitalisierungszeit (DateTimeDigitized, 0x9004) mit ihrer
                    ' Zone (OffsetTimeDigitized, 0x9012), wie im Referenzprogramm. Bei einer Kamera
                    ' ist sie dieselbe Zeit, bei einem Scan die des Scans; beides ist naeher an der
                    ' Aufnahme als das Aenderungsdatum, das sonst einspringt.
                    data.DateTaken = ReadableTimeAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.TagDateTimeDigitized)
                    If data.DateTaken.Length > 0 Then
                        exifDateRank = 3
                        data.DateTakenOffset = NormalizeOffset(GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, &H9012))
                    End If
                End If
                data.FocalLength = GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.TagFocalLength)
                data.FocalLength35mm = GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.Tag35MMFilmEquivFocalLength)
                data.Aperture = GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.TagFNumber)
                data.ShutterSpeed = GetShutterAcross(captureDirectories)
                data.ISO = GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.TagIsoEquivalent)
                If String.IsNullOrWhiteSpace(data.ISO) Then data.ISO = ReadFallbackIso(captureDirectories)
                If IsIsoAtFieldLimit(data.ISO) Then
                    Dim extended = ReadExtendedIso(captureDirectories)
                    If extended.Value > 0 Then data.ISO = extended.Value.ToString(CultureInfo.InvariantCulture)
                End If
                data.ExposureCompensation = GetTagDescAcross(Of ExifSubIfdDirectory)(captureDirectories, ExifSubIfdDirectory.TagExposureBias)
                ' Abmessungen und Farbraum gehoeren zum Composite, nicht zum Ursprungsbild.
                data.ImageWidth = GetTagDescAcross(Of ExifSubIfdDirectory)(metaDirectories, ExifSubIfdDirectory.TagExifImageWidth)
                data.ImageHeight = GetTagDescAcross(Of ExifSubIfdDirectory)(metaDirectories, ExifSubIfdDirectory.TagExifImageHeight)
                ' PNG/WebP und manche RAW-Container haben keine EXIF-Pixeldimensionen, melden ihre
                ' Groesse aber in einem formatspezifischen Verzeichnis. Das groesste passende Paar
                ' ist das Hauptbild (nicht ein eingebettetes Thumbnail) und gehoert ebenfalls in
                ' den Katalog.
                If String.IsNullOrWhiteSpace(data.ImageWidth) Then
                    Dim width = GetLargestImageDimension(metaDirectories, "Width")
                    If width.HasValue Then data.ImageWidth = width.Value.ToString(CultureInfo.InvariantCulture)
                End If
                If String.IsNullOrWhiteSpace(data.ImageHeight) Then
                    Dim height = GetLargestImageDimension(metaDirectories, "Height")
                    If height.HasValue Then data.ImageHeight = height.Value.ToString(CultureInfo.InvariantCulture)
                End If
                data.ColorSpace = GetTagDescAcross(Of ExifSubIfdDirectory)(metaDirectories, ExifSubIfdDirectory.TagColorSpace)
                data.Lens = GetLensDescription(captureDirectories)
                data.CaptureMode = If(LinearDngWriterService.IsMergedResult(metaDirectories), CaptureMode.Merged,
                                      GetCaptureMode(captureDirectories))
                ' Bewegtbild: Motion Photo, Bild oder Film eines Live Photos. Aus denselben
                ' Verzeichnissen; nur bei einem JPEG, dessen XMP einen Film behauptet, kommen ein
                ' Sprung und zwoelf Bytes dazu. Ein Projektbuendel ist keins von beiden.
                If Not isFpx Then
                    Dim motion = LivePhotoService.Identify(imagePath, metaDirectories)
                    data.MotionKind = motion.Kind
                    data.MotionId = motion.Id
                End If
                Dim make = GetTagDescAcross(Of ExifIfd0Directory)(captureDirectories, ExifIfd0Directory.TagMake)
                Dim model = GetTagDescAcross(Of ExifIfd0Directory)(captureDirectories, ExifIfd0Directory.TagModel)
                ' Ein Video traegt kein IFD0; Telefone und manche Kameras schreiben Hersteller und
                ' Modell in die Metadaten des QuickTime-Containers (MOV, MP4), Android das Modell
                ' unter eigenem Schluessel. Jeder der beiden Werte wird fuer sich ergaenzt: eine Datei,
                ' die nur das Modell nennt, bekommt den Hersteller trotzdem von dort.
                If String.IsNullOrWhiteSpace(make) Then
                    make = GetTagDescAcross(Of QuickTimeMetadataHeaderDirectory)(metaDirectories, QuickTimeMetadataHeaderDirectory.TagMake)
                End If
                If String.IsNullOrWhiteSpace(model) Then
                    model = GetTagDescAcross(Of QuickTimeMetadataHeaderDirectory)(metaDirectories, QuickTimeMetadataHeaderDirectory.TagModel)
                End If
                If String.IsNullOrWhiteSpace(model) Then
                    model = GetTagDescAcross(Of QuickTimeMetadataHeaderDirectory)(metaDirectories, QuickTimeMetadataHeaderDirectory.TagAndroidModel)
                End If
                data.CameraMake = make.Trim()
                data.CameraModel = model.Trim()
                data.Camera = ComposeCameraName(make, model)
                data.Software = GetTagDescAcross(Of ExifIfd0Directory)(captureDirectories, ExifIfd0Directory.TagSoftware)
                ' NUR der eingebettete Wert. Der aus der Beistelldatei kommt in ReadExif obendrauf,
                ' NACH dem Zwischenspeicher - siehe WithSidecarCopyright, dort steht auch warum.
                data.Copyright = GetTagDescAcross(Of ExifIfd0Directory)(captureDirectories, ExifIfd0Directory.TagCopyright)
                data.DateModifiedExif = ReadableTimeAcross(Of ExifIfd0Directory)(captureDirectories, ExifIfd0Directory.TagDateTime)
                If String.IsNullOrEmpty(data.DateTaken) Then
                    data.DateTaken = data.DateModifiedExif
                    data.DateTakenIsFallback = data.DateTaken.Length > 0
                    If data.DateTakenIsFallback Then exifDateRank = 1
                End If
                ' Die Zeit im EINGEBETTETEN XMP geht der im EXIF vor, wie bei der Beistelldatei und
                ' wie beim Referenzprogramm, das bei Widerspruch die XMP-Zeit nimmt. In DNG und TIFF
                ' schreibt es eine dort geaenderte Aufnahmezeit nur ins XMP der Datei.
                ' BEI JPEG NUR, WO DAS EXIF NICHTS GLEICHWERTIGES TRAEGT: dort schreibt FerrumPix eine
                ' korrigierte Zeit ins EXIF und laesst das XMP stehen (CaptureDateService.Write);
                ' eine alte XMP-Zeit nahme die Korrektur sofort zurueck. Ein JPEG ganz ohne EXIF-Zeit
                ' (manche Bildverwaltungen schreiben nur XMP) bekommt seine Zeit dagegen aus dem XMP,
                ' sonst stuende das Aenderungsdatum der Datei als Aufnahmedatum da.
                If Not isFpx Then
                    Dim fromXmp = EmbeddedXmpCaptureDate(metaDirectories, exifDateRank,
                                                         Not GeotagService.IsJpegPath(imagePath))
                    If fromXmp.Clock.Length > 0 Then
                        data.DateTaken = fromXmp.Clock
                        data.DateTakenIsFallback = False
                        If fromXmp.Offset.Length > 0 Then data.DateTakenOffset = fromXmp.Offset
                    End If
                End If

                For Each gpsDir In captureDirectories.OfType(Of GpsDirectory)()
                    Dim geoLoc = gpsDir.GetGeoLocation()
                    ' 0/0 schreiben manche Kameras ohne Empfang. Als Ort genommen verdeckte es den von
                    ' Hand gesetzten in der Beistelldatei (ExtractSearchFields).
                    If geoLoc IsNot Nothing AndAlso Not geoLoc.Value.IsZero Then
                        ' GetGeoLocation liefert seit MetadataExtractor 2.9 einen Nullable-Struct
                        ' statt einer Klasse: der Zugriff geht jetzt ueber Value.
                        data.GPS = $"{geoLoc.Value.Latitude:F5}°, {geoLoc.Value.Longitude:F5}°"
                        ' Auf fuenf Stellen wie der Text, sonst schriebe der Katalog jede Zeile neu.
                        data.GpsLatitude = Math.Round(geoLoc.Value.Latitude, 5, MidpointRounding.AwayFromZero)
                        data.GpsLongitude = Math.Round(geoLoc.Value.Longitude, 5, MidpointRounding.AwayFromZero)
                        Exit For
                    End If
                Next
                If Not data.GpsLatitude.HasValue Then
                    Dim embedded = EmbeddedCoordinates(captureDirectories)
                    If embedded.HasValue Then
                        data.EmbeddedLatitude = embedded.Value.Latitude
                        data.EmbeddedLongitude = embedded.Value.Longitude
                    End If
                End If

            Catch
                ' Kein EXIF oder Lesefehler
            End Try

            FillGapsFromRawFile(imagePath, data)
            Return data
        End Function

        ''' <summary>Was der Metadatenleser nicht gefunden hat, aus der RAW-Datei selbst nachtragen -
        ''' ueber LibRaw, das beim Oeffnen ohnehin alles davon liest.
        '''
        ''' WOFUER: fuenf Containerarten bringen dem Leser gar nichts bei, weil er keinen Leser
        ''' dafuer hat - CIFF von Canon (.crw), Minoltas .mrw, die alten .raw von Leica, Panasonic
        ''' und Kodak sowie .mos von Leaf. Er erkennt die Datei sauber als Typ und liefert dann null
        ''' Angaben. Gemessen an einem Bestand von 464 RAW-Dateien sind das 71 Dateien ohne Kamera,
        ''' ohne Aufnahmezeit und ohne Bildmasse - sie fallen damit aus Zeitleiste, Sortierung,
        ''' Gruppierung und jedem Filter heraus.
        '''
        ''' NUR LUECKEN FUELLEN, nie ueberschreiben. Der eingebettete Wert ist der genauere: er
        ''' traegt Sekundenbruchteile, Zeitzonen und die Schreibweise des Herstellers. Und die Regel
        ''' haelt den Preis bei null - bei einer Datei, deren Angaben vollstaendig sind, wird LibRaw
        ''' gar nicht erst gefragt.
        '''
        ''' Ein Aufruf kostet ein open_file, also unter einer Millisekunde, und faellt damit auch
        ''' beim Kataloglauf ueber einen grossen Bestand nicht auf. Der Decode-Zwischenspeicher
        ''' bleibt unberuehrt.</summary>
        Private Shared Sub FillGapsFromRawFile(imagePath As String, data As ExifData)
            If data Is Nothing OrElse String.IsNullOrWhiteSpace(imagePath) Then Return
            If Not RawPreviewService.IsSupportedRaw(imagePath) Then Return

            ' Die Frage lohnt nur, wenn wirklich etwas fehlt - und dann fuer ALLE Felder, die von
            ' dort kommen koennen. Sonst haengt es am Zufall: eine Nikon-NEF, die ihre Empfindlichkeit
            ' nur im Herstellerblock fuehrt, hat Kamera und Zeit, und die ISO-Zeile blieb leer,
            ' obwohl LibRaw sie kennt.
            ' Hersteller und Modell EINZELN, aus demselben Grund wie Breite und Hoehe: eine Datei,
            ' die nur das Modell nennt, liess {make} sonst leer.
            Dim needsCamera = String.IsNullOrWhiteSpace(data.Camera)
            Dim needsMake = String.IsNullOrWhiteSpace(data.CameraMake)
            Dim needsModel = String.IsNullOrWhiteSpace(data.CameraModel)
            Dim needsTaken = String.IsNullOrWhiteSpace(data.DateTaken)
            ' Breite und Hoehe EINZELN: eine Datei, die nur eine der beiden Angaben traegt, darf die
            ' vorhandene nicht verlieren. Ein gemeinsames Kennzeichen hatte genau das getan.
            Dim needsWidth = String.IsNullOrWhiteSpace(data.ImageWidth)
            Dim needsHeight = String.IsNullOrWhiteSpace(data.ImageHeight)
            Dim needsIso = String.IsNullOrWhiteSpace(data.ISO) OrElse IsIsoAtFieldLimit(data.ISO)
            Dim needsAperture = String.IsNullOrWhiteSpace(data.Aperture)
            Dim needsShutter = String.IsNullOrWhiteSpace(data.ShutterSpeed)
            Dim needsFocal = String.IsNullOrWhiteSpace(data.FocalLength)
            If Not (needsCamera OrElse needsMake OrElse needsModel OrElse needsTaken OrElse needsWidth OrElse needsHeight OrElse
                    needsIso OrElse needsAperture OrElse needsShutter OrElse needsFocal) Then Return

            Try
                Dim fromFile = RawDecodeService.ReadFileMetadata(imagePath)
                If fromFile Is Nothing Then Return

                If needsMake Then data.CameraMake = If(fromFile.Make, "").Trim()
                If needsModel Then data.CameraModel = If(fromFile.Model, "").Trim()
                ' Camera nur, wenn es leer war: der Wert steht in Katalog, Suche und Filtern, und eine
                ' geaenderte Schreibweise stuende dort neben der alten, bis jede Datei neu gelesen ist.
                If needsCamera Then data.Camera = ComposeCameraName(data.CameraMake, data.CameraModel)
                If needsTaken AndAlso fromFile.Taken.HasValue Then
                    ' Dasselbe Rohformat wie im EXIF - der Katalog liest die Zeichenkette so.
                    data.DateTaken = fromFile.Taken.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)
                End If
                If needsWidth AndAlso fromFile.Width > 1 Then
                    data.ImageWidth = fromFile.Width.ToString(CultureInfo.InvariantCulture)
                End If
                If needsHeight AndAlso fromFile.Height > 1 Then
                    data.ImageHeight = fromFile.Height.ToString(CultureInfo.InvariantCulture)
                End If
                ' Die Aufnahmeeinstellungen in der Schreibweise, die der Metadatenleser fuer die
                ' anderen Formate liefert - das Infopanel und die typisierten Suchfelder lesen sie
                ' beide ueber dieselbe Zahlenerkennung.
                If needsIso AndAlso fromFile.Iso > 0 AndAlso (String.IsNullOrWhiteSpace(data.ISO) OrElse fromFile.Iso > IsoFieldLimit) Then
                    data.ISO = fromFile.Iso.ToString("0", CultureInfo.InvariantCulture)
                End If
                If needsAperture AndAlso fromFile.Aperture > 0 Then
                    data.Aperture = "f/" & fromFile.Aperture.ToString("0.0", CultureInfo.InvariantCulture)
                End If
                If needsShutter AndAlso fromFile.ShutterSeconds > 0 Then
                    data.ShutterSpeed = FormatShutter(fromFile.ShutterSeconds)
                End If
                If needsFocal AndAlso fromFile.FocalLengthMm > 0 Then
                    data.FocalLength = fromFile.FocalLengthMm.ToString("0.#", CultureInfo.InvariantCulture) & " mm"
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("ExifService.FillGapsFromRawFile", ex)
            End Try
        End Sub

        ''' <summary>Belichtungszeit wie im EXIF gelesen: unter einer Sekunde als Stammbruch, darueber
        ''' als Dezimalzahl. Eine Zeit unter einer Sekunde, die kein Stammbruch ist (0.3 oder 0.8 sec),
        ''' bleibt dezimal; auf 1/3 gerundet staende dort eine Zeit, die die Kamera nicht belichtet hat.</summary>
        Friend Shared Function FormatShutter(seconds As Double) As String
            If seconds <= 0 OrElse Double.IsNaN(seconds) OrElse Double.IsInfinity(seconds) Then Return ""
            If seconds >= 1.0 Then Return seconds.ToString("0.#", CultureInfo.InvariantCulture) & " sec"
            Dim reciprocal = 1.0 / seconds
            Dim whole = Math.Round(reciprocal)
            If Math.Abs(reciprocal - whole) > whole * 0.02 Then
                Return seconds.ToString("0.0##", CultureInfo.InvariantCulture) & " sec"
            End If
            Return "1/" & whole.ToString("0", CultureInfo.InvariantCulture) & " sec"
        End Function

        ''' <summary>Belichtungszeit aus dem rationalen EXIF-Wert, nicht aus der Beschreibung von
        ''' MetadataExtractor: die kuerzt jeden Bruch, dessen Dezimalform hoechstens vier Zeichen hat,
        ''' zur Dezimalzahl in der Kultur des Rechners. Aus 1/20, 1/50 und 1/100 wurden so "0,05",
        ''' "0,02" und "0,01 sec", waehrend 1/60 ein Bruch blieb. Steht der Wert nicht als Zahl da,
        ''' bleibt die Beschreibung.</summary>
        Private Shared Function GetShutterAcross(metaDirectories As IEnumerable(Of MetadataExtractor.Directory)) As String
            For Each metaDir In metaDirectories.OfType(Of ExifSubIfdDirectory)()
                Dim value As Rational
                If metaDir.TryGetRational(ExifSubIfdDirectory.TagExposureTime, value) AndAlso value.Denominator <> 0 Then
                    Dim formatted = FormatShutter(value.ToDouble())
                    If formatted.Length > 0 Then Return formatted
                End If
            Next
            Return GetTagDescAcross(Of ExifSubIfdDirectory)(metaDirectories, ExifSubIfdDirectory.TagExposureTime)
        End Function

        ''' <summary>Liest die Metadaten direkt aus base.* im FPX-Buendel. Der Eintrag wird nicht in
        ''' einen weiteren Temp-Ordner entpackt; dadurch funktioniert derselbe Weg auch beim
        ''' Hintergrundscan der Galerie und bei bereits vorhandenen FPX-Dateien.</summary>
        Private Shared Function ReadFpxBaseMetadata(fpxPath As String) As IReadOnlyList(Of MetadataExtractor.Directory)
            Return ReadFpxEntryMetadata(fpxPath,
                Function(entry) entry.FullName.IndexOf("/"c) < 0 AndAlso
                                entry.Name.StartsWith("base.", StringComparison.OrdinalIgnoreCase))
        End Function

        Private Shared Function ReadFpxCompositeMetadata(fpxPath As String) As IReadOnlyList(Of MetadataExtractor.Directory)
            Return ReadFpxEntryMetadata(fpxPath,
                Function(entry) String.Equals(entry.FullName, "composite.png", StringComparison.OrdinalIgnoreCase))
        End Function

        Private Shared Function ReadFpxEntryMetadata(
                fpxPath As String,
                predicate As Func(Of ZipArchiveEntry, Boolean)) As IReadOnlyList(Of MetadataExtractor.Directory)
            Try
                Using zip = ZipFile.OpenRead(fpxPath)
                    Dim imageEntry = zip.Entries.FirstOrDefault(
                        Function(entry) Not String.IsNullOrEmpty(entry.Name) AndAlso predicate(entry))
                    If imageEntry Is Nothing Then Return Array.Empty(Of MetadataExtractor.Directory)()

                    ' ZipArchiveEntry.Open liefert auch fuer unkomprimierte Eintraege einen
                    ' NICHT seekbaren Stream. MetadataExtractor startet mit FileTypeDetector,
                    ' der nach dem Lesen der Signatur zum Anfang zurueckspringt und deshalb sonst
                    ' ArgumentException wirft. ReadExifCore fing diese Ausnahme fuer den gesamten
                    ' FPX-Zweig ab: Composite-Masse UND EXIF/IPTC/XMP/ICC blieben gemeinsam leer.
                    ' Die Speicher-Kopie ist seekbar und wird nach dem Parsen sofort freigegeben.
                    Using source = imageEntry.Open()
                        Using seekable As New MemoryStream()
                            source.CopyTo(seekable)
                            seekable.Position = 0
                            Return ImageMetadataReader.ReadMetadata(seekable)
                        End Using
                    End Using
                End Using
            Catch
                ' Composite und Basis werden getrennt gelesen. Ein fehlender oder defekter Eintrag
                ' darf daher nur seine eigene Datenquelle leeren, nicht das komplette Infopanel.
                Return Array.Empty(Of MetadataExtractor.Directory)()
            End Try
        End Function

        Private Shared Sub CollectMetadataTags(metaDirectories As IEnumerable(Of MetadataExtractor.Directory),
                                               data As ExifData,
                                               includeExif As Boolean,
                                               includeIptc As Boolean,
                                               includeXmp As Boolean,
                                               includeIcc As Boolean)
            Dim keywords As New KeywordXmpFields.KeywordReading()
            For Each metaDir In If(metaDirectories, Enumerable.Empty(Of MetadataExtractor.Directory)())
                Dim dirType = metaDir.GetType().FullName
                Dim isIcc = String.Equals(dirType, "MetadataExtractor.Formats.Icc.IccDirectory", StringComparison.Ordinal)
                Dim isIptc = String.Equals(dirType, "MetadataExtractor.Formats.Iptc.IptcDirectory", StringComparison.Ordinal)
                Dim isXmp = String.Equals(dirType, "MetadataExtractor.Formats.Xmp.XmpDirectory", StringComparison.Ordinal)

                If isIcc Then
                    If includeIcc Then
                        data.HasIccProfile = True
                        For Each metaTag In metaDir.Tags
                            If Not String.IsNullOrWhiteSpace(metaTag.Description) Then
                                data.IccTags.Add(New ExifTag(metaTag.Name, CleanIccDescription(metaTag.Description)))
                            End If
                        Next
                    End If
                    ' ICC bleibt wie bisher zusaetzlich im technischen EXIF-Baum sichtbar.
                    If Not (includeExif AndAlso includeIcc) Then Continue For
                ElseIf isIptc Then
                    If includeIptc Then
                        For Each metaTag In metaDir.Tags
                            If Not String.IsNullOrWhiteSpace(metaTag.Description) Then
                                data.IptcTags.Add(New ExifTag(metaTag.Name, metaTag.Description))
                            End If
                        Next
                        CollectIptcKeywords(metaDir, keywords)
                    End If
                    Continue For
                ElseIf isXmp Then
                    If includeXmp Then CollectXmpTags(metaDir, data, keywords)
                    Continue For
                End If

                If includeExif Then
                    For Each metaTag In metaDir.Tags
                        If Not String.IsNullOrWhiteSpace(metaTag.Description) Then
                            data.ExifTags.Add(New ExifTag(metaDir.Name & " › " & metaTag.Name, metaTag.Description))
                        End If
                    Next
                End If
            Next
            keywords.Finish()
            data.EmbeddedKeywords = keywords.Keywords
            data.InternalKeywords = keywords.InternalWords
            If includeXmp Then
                data.XmpRating = EmbeddedXmpRating(metaDirectories)
                data.XmpColorLabel = EmbeddedXmpColorLabel(metaDirectories)
                data.XmpPickState = EmbeddedXmpPickState(metaDirectories)
            End If
        End Sub

        ''' <summary>Die IPTC-Stichwoerter als EINZELWERTE.
        '''
        ''' Ueber GetKeywords() und nicht ueber den Anzeigetext des Tags: 2:25 ist ein WIEDERHOLBARES
        ''' Feld, und MetadataExtractor fuegt die Werte fuer die Anzeige mit Semikolon zu einer Zeile
        ''' zusammen (IptcDescriptor.GetKeywordsDescription). Ein Stichwort darf ein Semikolon
        ''' enthalten - aus der Zeile liesse es sich dann nicht mehr sicher zurueckgewinnen.</summary>
        Private Shared Sub CollectIptcKeywords(metaDir As MetadataExtractor.Directory, keywords As KeywordXmpFields.KeywordReading)
            Try
                Dim iptc = TryCast(metaDir, IptcDirectory)
                If iptc Is Nothing Then Return
                For Each keyword In If(iptc.GetKeywords(), CType(New List(Of String)(), IList(Of String)))
                    keywords.Add(keyword, isSubject:=False)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.IptcStichwoerter", ex)
            End Try
        End Sub

        ''' <summary>Fallback fuer Container ohne EXIF-Pixeldimensionen. Es werden nur Tags wie
        ''' "Image Width"/"Raw Image Full Width" akzeptiert; Aufloesungs-, Crop- und Offsetwerte
        ''' geraten dadurch nicht versehentlich in die Katalogspalten.</summary>
        Private Shared Function GetLargestImageDimension(metaDirectories As IEnumerable(Of MetadataExtractor.Directory),
                                                         dimensionName As String) As Integer?
            Dim largest As Integer? = Nothing
            For Each metaDir In If(metaDirectories, Enumerable.Empty(Of MetadataExtractor.Directory)())
                For Each metaTag In metaDir.Tags
                    Dim name = If(metaTag.Name, "").Trim()
                    If Not name.EndsWith("Image " & dimensionName, StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim value = ParseLeadingInt(metaTag.Description)
                    If value.HasValue AndAlso value.Value > 0 AndAlso
                       (Not largest.HasValue OrElse value.Value > largest.Value) Then
                        largest = value
                    End If
                Next
            Next
            Return largest
        End Function

        ' Leitet durchsuchbare typisierte Felder aus den bereits geparsten Anzeige-Strings ab.
        ' Jedes Feld fällt bei einem Parse-Fehler einzeln auf Nothing/"" zurück statt die ganze
        ' Funktion abzubrechen - die formatierten Strings variieren je nach Kamera/Locale.
        ''' <summary>
        ''' imagePath ist optional, aber empfohlen: Breite/Höhe kommen bevorzugt direkt aus den
        ''' echten Pixel-Maßen der Datei (SKCodec, liest nur den Header, kein Volldecode) statt aus
        ''' dem optionalen, oft fehlenden EXIF-Bildgrößen-Tag - so bleiben sie auch nach externem
        ''' Zuschnitt/Resize (ohne EXIF-Update) korrekt.
        ''' </summary>
        Public Shared Function ExtractSearchFields(data As ExifData, Optional imagePath As String = Nothing) As ExifSearchFields
            Dim result As New ExifSearchFields()
            If data Is Nothing Then Return result
            Dim placeRemoved = data.PlaceOrigin = PlaceOrigin.Removed

            result.Origin = data.Origin
            result.DateTaken = data.DateTaken
            result.DateTakenOffset = data.DateTakenOffset
            result.DateModifiedExif = data.DateModifiedExif
            result.Camera = data.Camera
            result.Lens = data.Lens
            result.CaptureMode = data.CaptureMode
            result.MotionKind = data.MotionKind
            result.MotionId = If(data.MotionId, "")
            result.ShutterSpeed = data.ShutterSpeed
            result.Aperture = ParseLeadingDouble(data.Aperture)
            ' Die Kachel, der Katalog und die Brennweiten-Suche meinen die tatsaechliche
            ' Objektivbrennweite. Das Kleinbild-Aequivalent ist eine ZWEITE Information, keine
            ' Ersatzbrennweite: Ein 50-mm-Objektiv an DX bleibt ein 50er und darf nicht als 75 mm
            ' unter dem Vorschaubild stehen. Fehlt der echte Wert (typisch bei einzelnen
            ' Telefonbildern), bleibt das Aequivalent ein sinnvoller Rueckfall.
            result.FocalLengthMm = ParseLeadingDouble(data.FocalLength)
            If Not result.FocalLengthMm.HasValue Then
                result.FocalLengthMm = ParseLeadingDouble(data.FocalLength35mm)
            End If
            result.Iso = ParseLeadingInt(data.ISO)

            If data.GpsLatitude.HasValue AndAlso data.GpsLongitude.HasValue Then
                result.GpsLatitude = data.GpsLatitude
                result.GpsLongitude = data.GpsLongitude
            ElseIf Not String.IsNullOrWhiteSpace(data.GPS) Then
                Dim m = Regex.Match(data.GPS, "(-?\d+(?:[.,]\d+)?)°?\s*,\s*(-?\d+(?:[.,]\d+)?)°?")
                If m.Success Then
                    result.GpsLatitude = ParseInvariantDouble(m.Groups(1).Value)
                    result.GpsLongitude = ParseInvariantDouble(m.Groups(2).Value)
                End If
            End If

            ' Steht im BILD keine Koordinate, kann eine in der Beistelldatei stehen, beim JPEG
            ' nur hier. Bei allen anderen Formaten ist sie schon eingerechnet, wenn die Daten aus
            ' ReadExif kommen (ApplySidecarPlace).
            If Not result.GpsLatitude.HasValue AndAlso Not placeRemoved AndAlso Not String.IsNullOrWhiteSpace(imagePath) Then
                Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
                If Not String.IsNullOrEmpty(sidecarPath) Then
                    Dim sidecar = XmpSidecarService.ReadSidecar(sidecarPath)
                    If sidecar IsNot Nothing AndAlso sidecar.GpsLatitude.HasValue Then
                        result.GpsLatitude = sidecar.GpsLatitude
                        result.GpsLongitude = sidecar.GpsLongitude
                    End If
                End If
            End If
            If Not result.GpsLatitude.HasValue AndAlso data.EmbeddedLatitude.HasValue AndAlso data.EmbeddedLongitude.HasValue Then
                result.GpsLatitude = data.EmbeddedLatitude
                result.GpsLongitude = data.EmbeddedLongitude
            End If

            Dim dimensions = If(Not String.IsNullOrWhiteSpace(imagePath), ReadImageDimensions(imagePath), (Width:=CType(Nothing, Integer?), Height:=CType(Nothing, Integer?)))
            result.ImageWidth = If(dimensions.Width, ParseLeadingInt(data.ImageWidth))
            result.ImageHeight = If(dimensions.Height, ParseLeadingInt(data.ImageHeight))

            If Not placeRemoved Then FillPlaceNames(result, data)

            Try
                result.Description = ImageDescriptionService.FromExifData(data, imagePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.Beschreibung", ex)
            End Try
            ' Schon mit der Beistelldatei ueberlagert, wenn die Daten aus ReadExif kommen.
            result.Copyright = CopyrightService.NormalizeText(data.Copyright)
            result.EmbeddedRating = data.XmpRating
            result.EmbeddedColorLabel = data.XmpColorLabel
            result.EmbeddedPickState = data.XmpPickState
            If data.EmbeddedKeywords IsNot Nothing Then result.EmbeddedKeywords = New List(Of String)(data.EmbeddedKeywords)

            Return result
        End Function

        ''' <summary>Erhöhen, sobald sich Auswahl oder Formatierung der Summary-Texte ändert. Zusammen mit
        ''' der Anzeigesprache bildet die Zahl den in der Bibliothek mitgeschriebenen Formatstempel
        ''' (siehe CurrentSummaryFormat): Katalogeinträge aus einer älteren App-Version oder aus einer
        ''' anderen Sprache werden daran erkannt und einmalig neu erzeugt - sonst blieben die alten
        ''' Texte kleben, weil unveränderte Dateien nie erneut eingelesen werden.</summary>
        ' Version 3 invalidiert auch bereits als "leer" gecachte FPX-Eintraege: seit dieser Version
        ' kommen ihre technischen Daten aus composite.png und EXIF/IPTC/XMP/ICC aus base.*.
        ' Version 4 holt die eingebetteten Stichwoerter nach. Sie sind kein Summary-Text, haengen aber
        ' an genau demselben Stempel: ohne die Erhoehung gilt jede schon eingelesene Datei weiter als
        ' unveraendert, und ein bestehender Katalog bekaeme die Stichwoerter NIE - nur neue Fotos.
        ' Version 5 holt die Aufnahmedaten der Container ohne eigenen Leser nach (CRW, MRW, die alten
        ' .raw, MOS - siehe FillGapsFromRawFile). Dasselbe Muster wie bei den Stichwoertern: die
        ' Dateien liegen laengst im Katalog, ihre Zeit- und Kameraspalten sind leer, und ohne die
        ' Erhoehung blieben sie es. Gemessen an einem Bestand von 464 RAW-Dateien betrifft das 71.
        ' Version 6 schreibt die Belichtungszeit neu: 1/20, 1/50 und 1/100 standen als "0,05",
        ' "0,02" und "0,01 sec" im Katalog (siehe GetShutterAcross). Und sie holt die Masse der RAWs
        ' nach: dort stand die Angabe der Aufnahmedaten, bei manchen Kameras der ganze Sensorrahmen,
        ' oder was der Betrachter zuletzt aus der eingebetteten Vorschau gemessen hatte. Dazu stehen
        ' die Masse aller Formate jetzt GEDREHT wie angezeigt (siehe ReadImageDimensions).
        ' 7 trennt die gespeicherte echte Brennweite vom Kleinbild-Aequivalent. Der Wechsel sorgt
        ' dafuer, dass bestehende Katalogzeilen beim naechsten Ordnerbesuch einmal neu gelesen
        ' werden; andernfalls blieben etwa 50-mm-Nikon-Aufnahmen dauerhaft als 75 mm sichtbar.
        ' 8 liest den Objektivnamen auch aus dem Herstellerteil (Canon, Olympus, Panasonic, Sony A,
        ' Pentax); ohne die Erhoehung blieben die Katalogzeilen dieser Gehaeuse ohne Objektiv.
        ' 9 liest die ISO auch dort, wo das gewohnte EXIF-Feld fehlt (ReadFallbackIso, Nikon in
        ' den Hi-Stufen); ohne die Erhoehung blieben solche JPGs im Katalog ohne ISO.
        ' 10 holt Titel, Ueberschrift, Beschreibung, Urheber, Quellenangabe (ImageDescriptionService)
        ' und den Urheberrechtshinweis in den Katalog; ohne die Erhoehung faende die Suche sie nur in
        ' neuen Fotos.
        ' 11 fuehrt die Zone der Aufnahmezeit mit (Spalte DateTakenOffset) und speichert eine Zeit
        ' mit Zone aus der Beistelldatei als Uhrzeit vor Ort statt umgerechnet; ohne die Erhoehung
        ' blieben bestehende Zeilen ohne Zone und solche Zeiten verschoben.
        ' 12 liest die Aufnahmezeit auch aus der Digitalisierungszeit des EXIF und aus xmp:CreateDate
        ' im eingebetteten XMP, im JPEG ohne EXIF-Zeit auch das XMP ueberhaupt, und die Bewertung
        ' bevorzugt xmp:Rating vor einer Angabe in Prozent. Ohne die Erhoehung bliebe bei solchen
        ' Dateien das Aenderungsdatum als Aufnahmedatum im Katalog, und eine eingebettete Bewertung
        ' kaeme nie an, weil unveraenderte Dateien nicht neu gelesen werden.
        ' Bewusst NICHT erhoeht: das Lesen der Bewertung ueber den Namensraum (EmbeddedXmpRating)
        ' und die Uebernahme von Bewertung, Etikett, Markierung und Stichwoertern auf jedem Weg,
        ' der den Frische-Stempel schreibt (LibraryService.SyncExifData), auch die von Etikett und
        ' Markierung aus dem XMP der Bilddatei. Ein Neulesen des ganzen
        ' Bestands war das nicht wert; Zeilen, die Betrachter oder Editor frueher ohne diese
        ' Angaben gestempelt haben, bekommen sie erst, wenn sich Datei oder Beistelldatei aendern.
        ' Betrifft eine Aenderung nur EIN Format, gehoert sie nicht hierher, sondern in
        ' ReaderVersions: dann liest der Katalog nur dieses Format neu.
        Public Const SummaryFormatVersion As Integer = 12

        Public Shared ReadOnly Property CurrentSummaryFormat As String
            Get
                ' Der Stand der Objektivtabellen gehoert mit hinein: der Objektivname einer Zeile
                ' haengt an ihnen, nicht nur an der Datei (siehe NikonLensIdService.TableStamp).
                Dim stamp = $"{SummaryFormatVersion}:{LocalizationService.EffectiveLanguage}:{MakerLensIdService.TableStamp}:{NikonLensIdService.TableStamp}"
                ' Wo das Minus des Rechners nicht "-" ist (Schwedisch, Norwegisch, Finnisch und
                ' andere) oder das Komma keines der beiden ueblichen, stand die Koordinate gespiegelt
                ' oder gar nicht im Katalog. Nur dort liest der Zusatz die Zeilen einmal neu.
                Dim numbers = CultureInfo.CurrentCulture.NumberFormat
                If numbers.NegativeSign <> "-" OrElse (numbers.NumberDecimalSeparator <> "." AndAlso numbers.NumberDecimalSeparator <> ",") Then
                    stamp &= ":geo1"
                End If
                Return stamp
            End Get
        End Property

        ''' <summary>Lesefassung je Formatfamilie, Endung auf Familie und Nummer. Wird der Leser EINES
        ''' Formats besser (ein neues Feld, ein Rueckweg fuer Dateien, an denen er scheiterte), wird hier
        ''' dessen Nummer erhoeht statt <see cref="SummaryFormatVersion"/>: dann liest der Katalog nur
        ''' die Dateien dieses Formats einmal neu, nicht den ganzen Bestand. Eine Familie ohne Eintrag
        ''' laesst den Stempel, wie er war.
        '''
        ''' heif 1: EXIF aus dem Container, wenn MetadataExtractor an einem fremden Eintrag scheitert
        ''' (Huawei, <see cref="ReadHeifMetadataDirectories"/>). Ohne die Erhoehung blieb die Kamera
        ''' unter der Kachel leer, waehrend das Infopanel sie frisch las (#100).
        '''
        ''' heif 2, jpeg 1, mov 1: Art und Kennung eines Bewegtbilds (Spalten MotionKind und
        ''' MotionId, <see cref="LivePhotoService.Identify"/>). Nur diese drei Familien koennen eines
        ''' sein; ohne die Erhoehung bliebe ein schon eingelesenes Live Photo oder Motion Photo
        ''' ohne Abzeichen, und Bild und Film faenden nicht zusammen.
        '''
        ''' heif 3: ein HEIC mit angehaengtem Film gilt nicht mehr als Motion Photo, weil nur ein
        ''' JPEG abgespielt werden kann. Ohne die Erhoehung behielte eine schon eingelesene Zeile
        ''' Abzeichen und Abspielknopf.
        '''
        ''' heif 4, avif 2, jpeg 2, mov 2 und die uebrigen mit 1: die Koordinate aus dem eingebetteten
        ''' XMP und aus dem Video (<see cref="EmbeddedCoordinates"/>). Ohne die Erhoehung fehlten
        ''' schon eingelesene Dateien weiter auf der Karte. Die RAW-Formate der Hersteller bleiben
        ''' aus: dorthin schreibt kaum ein Programm XMP, und ihr Neulesen ist das teuerste.
        '''
        ''' raf 2: die in der Kamera vergebenen Sterne, aelterer Gehaeuse aus dem Herstellerblock
        ''' (<see cref="FujifilmMakernoteRating"/>) und neuerer aus XMP mit Nullbyte am Ende
        ''' (<see cref="WithRepairedXmp"/>). Ohne die Erhoehung bekaemen sie nur neue Fotos.</summary>
        Private Shared ReadOnly ReaderVersions As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {
            {".heic", "heif4"}, {".heif", "heif4"}, {".hif", "heif4"}, {".avif", "heif2"},
            {".jpg", "jpeg2"}, {".jpeg", "jpeg2"}, {".jpe", "jpeg2"}, {".jfif", "jpeg2"},
            {".mov", "mov2"}, {".mp4", "mp41"}, {".m4v", "mp41"},
            {".png", "png1"}, {".webp", "webp1"}, {".tif", "tiff1"}, {".tiff", "tiff1"},
            {".dng", "dng1"}, {".jxl", "jxl1"}, {".psd", "psd1"}, {".psb", "psd1"},
            {".raf", "raf2"}
        }

        ''' <summary>Der Formatstempel fuer eine bestimmte Datei: <see cref="CurrentSummaryFormat"/>,
        ''' dazu die Lesefassung ihrer Formatfamilie (<see cref="ReaderVersions"/>). So schreibt ihn
        ''' der Katalog, und so vergleichen Galerie und Katalogindex.</summary>
        Public Shared Function CurrentSummaryFormatFor(filePath As String) As String
            Dim reader As String = Nothing
            If Not String.IsNullOrEmpty(filePath) AndAlso ReaderVersions.TryGetValue(Path.GetExtension(filePath), reader) Then
                Return CurrentSummaryFormat & ":" & reader
            End If
            Return CurrentSummaryFormat
        End Function

        Private Const MaxSummaryLines As Integer = 10
        Private Const MaxSummaryValueLength As Integer = 80

        ''' <summary>Die Reihenfolge, in der MetadataExtractor die Tags liefert, ist technisch und nicht
        ''' inhaltlich sortiert - die ersten Einträge sind bei JPEGs Kompression/Datenpräzision und bei
        ''' XMP-Presets dutzende crs:*-Reglerwerte, während Autor, Stichwörter oder Copyright weit
        ''' hinten stehen. Deshalb bestimmt eine Prioritätsliste je Kategorie, was ins Badge-Overlay
        ''' kommt; erst wenn davon nichts zutrifft, fällt die Zusammenfassung auf die Rohreihenfolge
        ''' zurück, damit exotische Dateien nicht mit leerem Overlay dastehen.</summary>
        Private Shared ReadOnly IptcPriorityNames As String() = {
            "Object Name", "Headline", "Caption/Abstract", "Keywords", "By-line", "By-line Title",
            "Credit", "Source", "Copyright Notice", "City", "Sub-location", "Province/State",
            "Country/Primary Location Name", "Date Created", "Special Instructions"
        }

        Private Shared ReadOnly XmpPriorityNames As String() = {
            "xmp:Rating", "xmp:Label", "dc:title", "dc:description", "dc:creator", "dc:subject",
            "lr:hierarchicalSubject", "dc:rights", "photoshop:Headline", "photoshop:City",
            "photoshop:Country", "photoshop:DateCreated", "xmp:CreatorTool", "xmp:ModifyDate"
        }

        ''' Das Nützliche am ICC-Profil ist der Profilname (sagt "Adobe RGB (1998)" statt nur
        ''' "Farbprofil vorhanden") plus Farbraum und Rendering Intent - der Rest sind Kurven und
        ''' Matrizen ohne Aussagewert für die Galerie.
        ' "Primary Platform" steht bewusst NICHT darin: das Feld nennt die Plattform, fuer die das
        ' Profil gedacht ist (Apple, Microsoft), und die Farbbibliothek traegt es je nach Bau ein. Am
        ' Badge las es sich wie der Urheber des Profils (Forum: ein Profil von RawTherapee "von
        ' Apple"). Wer es angelegt hat, sagt "Profile Creator".
        Private Shared ReadOnly IccPriorityNames As String() = {
            "Profile Description", "Class", "Color space", "Profile Connection Space",
            "Rendering Intent", "Profile Creator", "Device manufacturer", "Device model",
            "Profile Date/Time", "Version", "Copyright"
        }

        ''' <summary>Die Zusammenfassung fuer den Katalog, IMMER in der Sprache der Anwendung.
        '''
        ''' Der Stempel (<see cref="CurrentSummaryFormat"/>) nennt die Sprache der Anwendung, die
        ''' Texte kaemen ueber T() aber aus der Sprache des laufenden Ablaufs - und die ist im Browser
        ''' die des Benutzers, der gerade anfragt (LocalizationService.TextCulture). Ohne den Riegel
        ''' stuende nach dem Hochladen eines Benutzers mit anderer Sprache eine fremdsprachige Zeile
        ''' unter dem Stempel der Anwendung im Katalog, fuer alle sichtbar und als frisch
        ''' geltend.</summary>
        Public Shared Function BuildCatalogSummary(data As ExifData, Optional fields As ExifSearchFields = Nothing) As ExifCatalogSummary
            If Not LocalizationService.HasRequestCulture Then Return BuildCatalogSummaryCore(data, fields)
            Using LocalizationService.UseRequestCulture(Nothing)
                Return BuildCatalogSummaryCore(data, fields)
            End Using
        End Function

        Private Shared Function BuildCatalogSummaryCore(data As ExifData, fields As ExifSearchFields) As ExifCatalogSummary
            Return New ExifCatalogSummary With {
                .HasExifMetadata = data IsNot Nothing AndAlso data.ExifTags IsNot Nothing AndAlso data.ExifTags.Count > 0,
                .HasIptcMetadata = data IsNot Nothing AndAlso data.IptcTags IsNot Nothing AndAlso data.IptcTags.Count > 0,
                .HasXmpMetadata = data IsNot Nothing AndAlso data.XmpTags IsNot Nothing AndAlso data.XmpTags.Count > 0,
                .HasIccProfile = data IsNot Nothing AndAlso data.HasIccProfile,
                .ExifSummary = BuildExifSummary(data, fields),
                .IptcSummary = BuildTagSummary(If(data?.IptcTags, Nothing), IptcPriorityNames),
                .XmpSummary = BuildTagSummary(If(data?.XmpTags, Nothing), XmpPriorityNames),
                .IccSummary = BuildTagSummary(If(data?.IccTags, Nothing), IccPriorityNames),
                .SummaryFormat = CurrentSummaryFormat
            }
        End Function

        ''' <summary>Die EXIF-Zeilen sind bewusst genau die Felder, die auch in der Bibliothek als eigene
        ''' Spalten liegen und auf die Suche, Filter und Sortierung zugreifen (ExifSearchFields) - was
        ''' das Overlay zeigt, ist damit auch das, wonach man suchen kann. Die Werte stammen aus den
        ''' bereits formatierten Anzeige-Strings ("f/2,8", "1/250 s"), die Maße bevorzugt aus den
        ''' echten Pixelmaßen der Suchfelder statt aus dem oft fehlenden EXIF-Größentag.</summary>
        Public Shared Function BuildExifSummary(data As ExifData, Optional fields As ExifSearchFields = Nothing) As String
            If data Is Nothing Then Return ""

            Dim lines As New List(Of String)()
            AppendSummaryLine(lines, LocalizationService.T("Kamera"), data.Camera)
            AppendSummaryLine(lines, LocalizationService.T("Objektiv"), data.Lens)
            AppendSummaryLine(lines, LocalizationService.T("Brennweite"), FormatFocalLength(data))
            AppendSummaryLine(lines, LocalizationService.T("Blende"), data.Aperture)
            AppendSummaryLine(lines, LocalizationService.T("Belichtungszeit"), data.ShutterSpeed)
            AppendSummaryLine(lines, "ISO", data.ISO)
            AppendSummaryLine(lines, LocalizationService.T("Belichtungskorrektur"), data.ExposureCompensation)
            AppendSummaryLine(lines, LocalizationService.T("Aufnahmedatum"), FormatExifDate(data.DateTakenDisplay))
            AppendSummaryLine(lines, LocalizationService.T("Abmessungen"), FormatDimensions(data, fields))
            AppendSummaryLine(lines, "GPS", data.GPS)
            AppendSummaryLine(lines, LocalizationService.T("Software"), data.Software)
            AppendSummaryLine(lines, LocalizationService.T("Copyright"), data.Copyright)

            If lines.Count > 0 Then Return String.Join(Environment.NewLine, lines)

            ' Kein einziges Aufnahmefeld gefüllt (z.B. gescanntes PNG): lieber die technischen Rohtags
            ' zeigen als ein leeres Overlay unter einem Badge, das "EXIF vorhanden" meldet.
            Return BuildMetadataSummary(data.ExifTags, MaxSummaryLines)
        End Function

        Private Shared Function FormatFocalLength(data As ExifData) As String
            Dim equivalent = If(data.FocalLength35mm, "").Trim()
            Dim actual = If(data.FocalLength, "").Trim()
            If Not ParseLeadingDouble(equivalent).HasValue Then Return actual
            If actual.Length = 0 OrElse String.Equals(equivalent, actual, StringComparison.OrdinalIgnoreCase) Then Return equivalent
            ' Handykameras melden 4,2 mm - erst das Kleinbild-Äquivalent (28 mm) ist einordenbar, deshalb
            ' steht es vorn; die echte Brennweite bleibt dahinter sichtbar.
            Return $"{equivalent} ({LocalizationService.T("Kleinbild")}) · {actual}"
        End Function

        ''' <summary>Rohdatum ("yyyy:MM:dd HH:mm:ss") in die Anzeigeform der AKTUELLEN Sprache. Public,
        ''' weil der ExifDateConverter das Infopanel damit versorgt - dort muss die Formatierung beim
        ''' Rendern passieren, nicht beim Einlesen (zwischengespeicherte ExifData, Sprachwechsel).</summary>
        Public Shared Function FormatExifDate(raw As String) As String
            Dim parsed = ParseExifDateTime(raw)
            If Not parsed.HasValue Then Return If(raw, "")
            Return LocalizationService.FormatDateTime(parsed.Value)
        End Function

        Private Shared Function FormatDimensions(data As ExifData, fields As ExifSearchFields) As String
            Dim width = If(fields?.ImageWidth, ParseLeadingInt(data.ImageWidth))
            Dim height = If(fields?.ImageHeight, ParseLeadingInt(data.ImageHeight))
            If Not width.HasValue OrElse Not height.HasValue Then Return ""
            Return $"{width.Value} × {height.Value}"
        End Function

        Private Shared Sub AppendSummaryLine(lines As List(Of String), label As String, value As String)
            If lines.Count >= MaxSummaryLines Then Return
            If String.IsNullOrWhiteSpace(value) Then Return
            lines.Add($"{label}: {TrimSummaryValue(value)}")
        End Sub

        ''' <summary>Wählt aus einer Tag-Liste die inhaltlich tragenden Einträge in der Reihenfolge der
        ''' Prioritätsliste aus. Mehrfach indizierte XMP-Werte (dc:subject[1], dc:subject[2], ...) werden
        ''' dabei zu einer Zeile zusammengefasst, sonst würde eine einzige Stichwortliste das ganze
        ''' Overlay füllen.</summary>
        Private Shared Function BuildTagSummary(tags As IEnumerable(Of ExifTag), priorityNames As String()) As String
            Dim grouped = GroupTags(tags)
            If grouped.Count = 0 Then Return ""

            Dim lines As New List(Of String)()
            Dim used As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

            For Each wanted In priorityNames
                If lines.Count >= MaxSummaryLines Then Exit For
                For Each tag In grouped
                    If Not String.Equals(tag.Name, wanted, StringComparison.OrdinalIgnoreCase) Then Continue For
                    If Not used.Add(tag.Name) Then Continue For
                    lines.Add($"{tag.Name}: {TrimSummaryValue(tag.Value)}")
                    Exit For
                Next
            Next

            If lines.Count = 0 Then
                Return BuildMetadataSummary(grouped, MaxSummaryLines)
            End If

            Return String.Join(Environment.NewLine, lines)
        End Function

        Private Shared Function GroupTags(tags As IEnumerable(Of ExifTag)) As List(Of ExifTag)
            Dim result As New List(Of ExifTag)()
            Dim byName As New Dictionary(Of String, ExifTag)(StringComparer.OrdinalIgnoreCase)

            For Each tag In If(tags, Enumerable.Empty(Of ExifTag)())
                If tag Is Nothing OrElse String.IsNullOrWhiteSpace(tag.Name) OrElse String.IsNullOrWhiteSpace(tag.Value) Then Continue For
                Dim name = Regex.Replace(tag.Name.Trim(), "\[\d+\]$", "")
                Dim value = tag.Value.Trim()
                Dim existing As ExifTag = Nothing
                If byName.TryGetValue(name, existing) Then
                    existing.Value &= ", " & value
                Else
                    Dim entry = New ExifTag(name, value)
                    byName(name) = entry
                    result.Add(entry)
                End If
            Next

            Return result
        End Function

        Private Shared Function TrimSummaryValue(value As String) As String
            Dim trimmed = If(value, "").Trim()
            If trimmed.Length > MaxSummaryValueLength Then trimmed = trimmed.Substring(0, MaxSummaryValueLength) & "..."
            Return trimmed
        End Function

        Public Shared Function BuildMetadataSummary(tags As IEnumerable(Of ExifTag), maxItems As Integer) As String
            Dim entries = If(tags, Enumerable.Empty(Of ExifTag)()).
                Where(Function(t) t IsNot Nothing AndAlso
                                  Not String.IsNullOrWhiteSpace(t.Name) AndAlso
                                  Not String.IsNullOrWhiteSpace(t.Value)).
                Take(Math.Max(1, maxItems)).
                Select(Function(t) $"{t.Name.Trim()}: {TrimSummaryValue(t.Value)}").
                ToList()
            Return String.Join(Environment.NewLine, entries)
        End Function

        Public Shared Function GetXmpRating(data As ExifData) As Integer?
            If data Is Nothing Then Return Nothing
            Return data.XmpRating
        End Function

        ''' Liest nur den Bild-Header (SKCodec.Create öffnet die Datei, dekodiert aber keine
        ''' Pixel) - deutlich billiger als ein Volldecode, nur für die Maße gebraucht.
        Public Shared Function ReadImageDimensions(imagePath As String) As (Width As Integer?, Height As Integer?)
            Try
                If Not System.IO.File.Exists(imagePath) Then Return (Nothing, Nothing)
                ' Ein RAW kann SKCodec nicht oeffnen; ohne diesen Weg kam die Angabe aus den
                ' Aufnahmedaten, und die traegt bei manchen Kameras den ganzen Sensorrahmen. LibRaw
                ' nennt die Masse, die der Decode ausgibt, ohne ihn laufen zu lassen - dieselben, die
                ' Infopanel und Betrachter zeigen (siehe ImageProcessor.GetOrientedImageSize).
                If RawPreviewService.IsSupportedRaw(imagePath) Then
                    Dim facts = RawDecodeService.ReadFileMetadata(imagePath)
                    If facts Is Nothing OrElse facts.OrientedWidth <= 0 Then Return (Nothing, Nothing)
                    Return (facts.OrientedWidth, facts.OrientedHeight)
                End If
                ' Auch die anderen Formate, die SKCodec nicht kennt, fragen ihren eigenen Kopf.
                ' Ohne das kam die Angabe aus den Aufnahmedaten, und die ist ungedreht.
                Dim header As (Width As Integer, Height As Integer) = (0, 0)
                If JxlDecodeService.IsSupportedJxl(imagePath) Then
                    header = JxlDecodeService.TryGetSize(imagePath)
                ElseIf HeifDecodeService.IsSupportedHeif(imagePath) Then
                    ' libheif nennt die Masse nach Drehung und Spiegelung, wie der Decode sie ausgibt.
                    header = HeifDecodeService.TryGetSize(imagePath)
                ElseIf TiffPreviewService.IsSupportedTiff(imagePath) Then
                    ' Der TIFF-Leser legt die Ausrichtung selbst auf und nennt die Masse so, wie sein
                    ' Decode sie ausgibt.
                    header = TiffPreviewService.TryGetSize(imagePath)
                ElseIf PsdPreviewService.IsSupportedPsd(imagePath) Then
                    header = PsdPreviewService.TryGetSize(imagePath)
                ElseIf Jpeg2000DecodeService.IsSupportedJpeg2000(imagePath) Then
                    ' JPEG 2000 dreht nicht; die Masse aus dem Kopf (ihdr oder SIZ).
                    header = Jpeg2000DecodeService.TryGetSize(imagePath)
                ElseIf LayeredArchivePreviewService.IsSupportedLayeredArchive(imagePath) Then
                    ' .kra und .ora drehen nicht; die Masse des Gesamtbilds im Behaelter.
                    header = LayeredArchivePreviewService.TryGetSize(imagePath)
                Else
                    Using codec = SkiaSharp.SKCodec.Create(imagePath)
                        If codec Is Nothing Then Return (Nothing, Nothing)
                        ' GEDREHT wie angezeigt: ein Hochformat vom Handy liegt als Querformat in
                        ' der Datei und steht nur ueber das EXIF-Feld aufrecht. Der Katalog trug es
                        ' sonst als Querformat ein, waehrend RAWs gedreht drinstehen.
                        Select Case codec.EncodedOrigin
                            Case SkiaSharp.SKEncodedOrigin.LeftTop, SkiaSharp.SKEncodedOrigin.RightTop,
                                 SkiaSharp.SKEncodedOrigin.RightBottom, SkiaSharp.SKEncodedOrigin.LeftBottom
                                Return (codec.Info.Height, codec.Info.Width)
                            Case Else
                                Return (codec.Info.Width, codec.Info.Height)
                        End Select
                    End Using
                End If
                If header.Width <= 0 OrElse header.Height <= 0 Then Return (Nothing, Nothing)
                Return (header.Width, header.Height)
            Catch
                Return (Nothing, Nothing)
            End Try
        End Function

        ''' <summary>Der Kameraname aus Marke und Modell, EINE Stelle fuer Katalog, Filter, Suche und
        ''' Anzeige. Beide Werte ohne Rand und mit nur einem Leerzeichen zwischen Woertern: Olympus
        ''' und OM System fuellen die Marke mit Leerzeichen auf ("OLYMPUS IMAGING CORP.  "), und ein
        ''' Weg, der das stehen liess, legte dieselbe Kamera ein zweites Mal in die Filterliste.
        ''' Beginnt das Modell mit dem ersten Wort der Marke (Canon "Canon EOS R5", HTC, Nikon
        ''' "NIKON D850"), steht nur das Modell da, sonst doppelt sich die Marke. Ein ganzes Wort
        ''' muss es sein: "OM-1" von "OM Digital Solutions" behaelt die Marke.</summary>
        Public Shared Function ComposeCameraName(make As String, model As String) As String
            Dim cleanMake = CollapseSpaces(make)
            Dim cleanModel = CollapseSpaces(model)
            If cleanModel.Length = 0 Then Return cleanMake
            If cleanMake.Length = 0 Then Return cleanModel
            Dim brand = cleanMake.Split(" "c)(0)
            If String.Equals(cleanModel, brand, StringComparison.OrdinalIgnoreCase) OrElse
               cleanModel.StartsWith(brand & " ", StringComparison.OrdinalIgnoreCase) Then Return cleanModel
            Return cleanMake & " " & cleanModel
        End Function

        ''' <summary>Ein schon gespeicherter Kameraname in der Form von <see cref="ComposeCameraName"/>,
        ''' ohne Marke und Modell getrennt zu kennen: Leerzeichen zusammengefasst, und kehrt das erste
        ''' Wort spaeter als ganzes Wort wieder, beginnt dort das Modell ("NIKON CORPORATION NIKON
        ''' D850" wird "NIKON D850"). Fuer das einmalige Umschreiben des Katalogs.</summary>
        Public Shared Function NormalizeStoredCameraName(name As String) As String
            Dim clean = CollapseSpaces(name)
            Dim words = clean.Split(" "c)
            For i = 1 To words.Length - 1
                If String.Equals(words(i), words(0), StringComparison.OrdinalIgnoreCase) Then
                    Return String.Join(" ", words.Skip(i))
                End If
            Next
            Return clean
        End Function

        ''' <summary>Ohne Rand, Nullzeichen und mehrfache Leerzeichen.</summary>
        Private Shared Function CollapseSpaces(text As String) As String
            If String.IsNullOrEmpty(text) Then Return ""
            Return Regex.Replace(text.Replace(ChrW(0), " "c), "\s+", " ").Trim()
        End Function

        ''' <summary>Die erste Zahl (mit optionaler Nachkommastelle) aus einem formatierten
        ''' EXIF-Anzeigetext ("1920 pixels" wird "1920", "f/2.8" wird "2.8"), fuer die Platzhalter
        ''' {iso}, {aperture}, {focal}, {width} und {height}. EINE Stelle fuer Stapel-Umbenennen und
        ''' Einlesen von der Karte, damit beide denselben Namen bilden.</summary>
        Public Shared Function LeadingNumberText(text As String) As String
            If String.IsNullOrWhiteSpace(text) Then Return ""
            Dim m = Regex.Match(text, "\d+(?:[.,]\d+)?")
            Return If(m.Success, m.Value, "")
        End Function

        ''' <summary>Die Brennweite fuer Dateinamen, mit der sich Bilder verschiedener Kameras
        ''' vergleichen lassen: das Kleinbild-Äquivalent, falls die Kamera es liefert, sonst die
        ''' echte Brennweite. Katalog, Kachel und Suche verwenden dagegen die echte Brennweite -
        ''' siehe <see cref="ExtractSearchFields"/>.</summary>
        Public Shared Function GetComparableFocalLength(data As ExifData) As String
            If data Is Nothing Then Return ""
            ' Nicht auf "nicht leer" prüfen: Steht der Tag zwar im Bild, ist aber unbrauchbar belegt,
            ' liefert MetadataExtractor den Text "Unknown". Der gewann hier gegen die echte Brennweite,
            ' und da aus ihm keine Zahl zu holen ist, blieb FocalLengthMm im Katalog leer - solche Bilder
            ' fielen aus jedem Brennweiten-Filter heraus, obwohl der Wert in der Datei steht.
            If ParseLeadingDouble(data.FocalLength35mm).HasValue Then Return data.FocalLength35mm
            Return data.FocalLength
        End Function

        Private Shared Function ParseLeadingDouble(text As String) As Double?
            If String.IsNullOrWhiteSpace(text) Then Return Nothing
            Dim m = Regex.Match(text, "-?\d+(?:[.,]\d+)?")
            If Not m.Success Then Return Nothing
            Return ParseInvariantDouble(m.Value)
        End Function

        Private Shared Function ParseLeadingInt(text As String) As Integer?
            If String.IsNullOrWhiteSpace(text) Then Return Nothing
            Dim m = Regex.Match(text, "-?\d+")
            If Not m.Success Then Return Nothing
            Dim value As Integer
            If Integer.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, value) Then Return value
            Return Nothing
        End Function

        Private Shared Function ParseInvariantDouble(text As String) As Double?
            Dim normalized = text.Replace(","c, "."c)
            Dim value As Double
            If Double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, value) Then Return value
            Return Nothing
        End Function

        ''' <summary>Parst das EXIF-Rohdatumsformat ("yyyy:MM:dd HH:mm:ss") aus DateTaken/DateModifiedExif
        ''' in ein DateTime für Anzeige/Sortierung. Liefert Nothing, wenn das Feld leer/nicht parsbar ist.</summary>
        Public Shared Function ParseExifDateTime(raw As String) As DateTime?
            If String.IsNullOrWhiteSpace(raw) Then Return Nothing
            Dim result As DateTime
            If DateTime.TryParseExact(raw, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, result) Then Return result
            Return Nothing
        End Function

        ''' <summary>Die Dateitypen, die MetadataExtractor mit seinem TIFF-Leser liest (siehe
        ''' ImageMetadataReader: TIFF und die meisten RAW-Formate samt DNG).</summary>
        Private Shared ReadOnly TiffFamily As New HashSet(Of MetadataExtractor.Util.FileType) From {
            MetadataExtractor.Util.FileType.Tiff, MetadataExtractor.Util.FileType.Dng,
            MetadataExtractor.Util.FileType.Arw, MetadataExtractor.Util.FileType.Cr2,
            MetadataExtractor.Util.FileType.Nef, MetadataExtractor.Util.FileType.Orf,
            MetadataExtractor.Util.FileType.Pef, MetadataExtractor.Util.FileType.Rw2,
            MetadataExtractor.Util.FileType.Srw, MetadataExtractor.Util.FileType.Kdc,
            MetadataExtractor.Util.FileType.ThreeFR, MetadataExtractor.Util.FileType.GoPro}

        ''' <summary>Die Metadaten einer Datei, wie <c>ImageMetadataReader.ReadMetadata(Pfad)</c> sie
        ''' liefert - aber ohne die ganze Datei zu lesen.
        '''
        ''' DER GRUND: MetadataExtractor gibt eine TIFF-artige Datei an
        ''' <c>TiffMetadataReader.ReadMetadata(Stream)</c> weiter, und diese Fassung sammelt alle Bytes
        ''' bis zur gesuchten Stelle ein (IndexedCapturingReader). Liegen die Verzeichnisse hinter den
        ''' Bilddaten, wie bei Scans als TIFF oder DNG, ist das die ganze Datei. Gemessen: 144 MB fuer
        ''' eine 144-MB-TIFF, 141 MB fuer einen Filmscan als DNG; der Katalogindex las sie danach fuer
        ''' die Kachel ein zweites Mal, ueber eine Netzfreigabe also doppelt (Nutzerbefund: 17000 Scans
        ''' in sechseinhalb Stunden). Die Fassung mit Pfad springt gezielt (IndexedSeekingReader) und
        ''' liest dieselbe Datei mit unter 0,1 MB.
        '''
        ''' Das Ergebnis ist dasselbe, Verzeichnis fuer Verzeichnis und in derselben Reihenfolge:
        ''' dieselbe Typerkennung, derselbe TIFF-Leser, dazu wie im Original "File Type" und "File".
        ''' Jeder Weg, der Metadaten aus einem Pfad liest, geht hierueber.
        '''
        ''' <paramref name="retryWithoutEmptyXmp"/> falsch laesst den zweiten Versuch ueber
        ''' <see cref="EmptyXmpTolerantTiffReader"/> weg; die Datei wirft dann wie vor dem Rueckweg. Seit
        ''' MetadataExtractor 2.10 stolpert der Leser selbst nicht mehr ueber einen leeren XMP-Eintrag,
        ''' deshalb wird hier ausdruecklich danach gesehen und geworfen: sonst kippte die Leica M
        ''' Monochrom (Typ 246) aus der Basisstufe und saehe anders aus als bisher.
        ''' Das braucht nur eine Entscheidung, die das Aussehen bestimmt und bisher am Wurf hing
        ''' (RawDecodeService.IsFinishedRgb).
        '''
        ''' WIRFT BEI EINER KAPUTTEN DATEI, und zwar nicht nur Lese- und Formatfehler: die Bibliothek
        ''' laesst bei veraenderten CR3 und CR2 auch ArgumentException (Kodierungsname aus der Datei),
        ''' IndexOutOfRangeException und OverflowException heraus. Deshalb faengt hier nichts zentral
        ''' (IsFinishedRgb haengt am Wurf), und jeder Aufrufer braucht ein Catch fuer jede Ausnahme.</summary>
        Public Shared Function ReadMetadataDirectories(path As String, Optional retryWithoutEmptyXmp As Boolean = True) As IReadOnlyList(Of MetadataExtractor.Directory)
            ' Sigma X3F kennt MetadataExtractor nicht; die Angaben kommen aus dem eingebetteten JPEG
            ' oder dem Kopfdatenblock der Datei (siehe X3fPreviewService.ReadMetadataDirectories).
            If X3fPreviewService.IsSupportedX3f(path) Then Return X3fPreviewService.ReadMetadataDirectories(path)
            Dim fileType As MetadataExtractor.Util.FileType
            Using stream = New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                fileType = MetadataExtractor.Util.FileTypeDetector.DetectFileType(stream, path)
            End Using
            If fileType = MetadataExtractor.Util.FileType.Heif Then Return ReadHeifMetadataDirectories(path, fileType)
            If Not TiffFamily.Contains(fileType) Then Return WithRepairedXmp(path, fileType, ImageMetadataReader.ReadMetadata(path))

            ' Der TIFF-Leser mit Pfad haengt "File" schon selbst an, als letztes Verzeichnis. Das
            ' Original liefert [TIFF-Verzeichnisse, File Type, File]; "File Type" gehoert also VOR
            ' das vorhandene "File", und ein zweites "File" darf nicht dazukommen - sonst stuenden
            ' Dateiname, Groesse und Aenderungszeit doppelt in den technischen Angaben.
            ' Scheitert der Leser, versucht es EmptyXmpTolerantTiffReader ohne leere XMP-Eintraege;
            ' traegt die Datei keinen, bleibt es beim urspruenglichen Fehler.
            If Not retryWithoutEmptyXmp AndAlso EmptyXmpTolerantTiffReader.HasEmptyXmpEntry(path) Then
                Throw New InvalidDataException("leerer XMP-Eintrag in " & IO.Path.GetFileName(path))
            End If
            Dim tiffDirectories As IReadOnlyList(Of MetadataExtractor.Directory)
            Try
                tiffDirectories = MetadataExtractor.Formats.Tiff.TiffMetadataReader.ReadMetadata(path)
            Catch When retryWithoutEmptyXmp
                tiffDirectories = EmptyXmpTolerantTiffReader.TryReadMetadata(path)
                If tiffDirectories Is Nothing Then Throw
            End Try
            Dim result As New List(Of MetadataExtractor.Directory)(tiffDirectories)
            Dim fileDirectory = result.FindLastIndex(Function(d) TypeOf d Is MetadataExtractor.Formats.FileSystem.FileMetadataDirectory)
            result.Insert(If(fileDirectory < 0, result.Count, fileDirectory),
                          New MetadataExtractor.Formats.FileType.FileTypeDirectory(fileType))
            Return result
        End Function

        Private Shared ReadOnly JpegXmpPreamble As Byte() = System.Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/" & ChrW(0))

        ''' <summary>Liest die XMP-Bloecke einer JPEG oder der Vorschau einer RAF noch einmal, wenn
        ''' MetadataExtractor an ihnen scheiterte. Einige Fujifilm-Gehaeuse schliessen den Block mit
        ''' einfachen Anfuehrungszeichen (end='w') und haengen ein Nullbyte an; dann reicht er das Nullbyte
        ''' an den XML-Leser weiter, und Bewertung und Etikett der Kamera fehlen.</summary>
        Private Shared Function WithRepairedXmp(path As String, fileType As MetadataExtractor.Util.FileType,
                                                directories As IReadOnlyList(Of MetadataExtractor.Directory)) As IReadOnlyList(Of MetadataExtractor.Directory)
            If fileType <> MetadataExtractor.Util.FileType.Jpeg AndAlso fileType <> MetadataExtractor.Util.FileType.Raf Then Return directories
            If Not directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)().Any(Function(d) d.HasError) Then Return directories
            Try
                Dim blocks As New List(Of Byte())()
                Using stream = New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                    If fileType = MetadataExtractor.Util.FileType.Raf Then
                        ' Der Kopf einer RAF nennt bei 84 die Lage ihrer JPEG-Vorschau (hoechstes Byte zuerst).
                        Dim offset(3) As Byte
                        stream.Position = 84
                        stream.ReadExactly(offset, 0, 4)
                        stream.Position = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(offset)
                    End If
                    For Each segment In MetadataExtractor.Formats.Jpeg.JpegSegmentReader.ReadSegments(
                            New MetadataExtractor.IO.SequentialStreamReader(stream), {MetadataExtractor.Formats.Jpeg.JpegSegmentType.App1})
                        If segment.Bytes.AsSpan().StartsWith(JpegXmpPreamble) Then blocks.Add(segment.Bytes)
                    Next
                End Using
                ' MetadataExtractor liefert je Block ein Verzeichnis, in der Reihenfolge der Datei.
                Dim result As New List(Of MetadataExtractor.Directory)(directories)
                Dim places = Enumerable.Range(0, result.Count).
                    Where(Function(i) TypeOf result(i) Is MetadataExtractor.Formats.Xmp.XmpDirectory).ToList()
                For k = 0 To Math.Min(blocks.Count, places.Count) - 1
                    If Not result(places(k)).HasError Then Continue For
                    Dim length = blocks(k).Length
                    While length > JpegXmpPreamble.Length AndAlso blocks(k)(length - 1) = 0
                        length -= 1
                    End While
                    Dim repaired = New MetadataExtractor.Formats.Xmp.XmpReader().Extract(blocks(k), JpegXmpPreamble.Length, length - JpegXmpPreamble.Length)
                    If Not repaired.HasError Then result(places(k)) = repaired
                Next
                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.RepairedXmp", ex)
                Return directories
            End Try
        End Function

        Private Shared _heifFallbackLogged As Integer

        ''' <summary>Eine HEIF liest MetadataExtractor nur ganz oder gar nicht: stoesst er auf einen
        ''' Eintrag, den er nicht versteht (bei Huawei ein eigener Datenblock, den er fuer XMP haelt),
        ''' wirft er, und auch der intakte EXIF-Block ist verloren. Dann kommt EXIF direkt aus dem
        ''' Container (<see cref="HeifExifReader"/>), dazu wie im Original "File Type" und "File".
        ''' XMP, IPTC und ICC fehlen auf diesem Weg; die Aufnahmedaten sind das, was zaehlt.</summary>
        Private Shared Function ReadHeifMetadataDirectories(path As String, fileType As MetadataExtractor.Util.FileType) As IReadOnlyList(Of MetadataExtractor.Directory)
            Try
                Return ImageMetadataReader.ReadMetadata(path)
            Catch ex As Exception When Not TypeOf ex Is IOException
                If Threading.Interlocked.Exchange(_heifFallbackLogged, 1) = 0 Then
                    DiagnosticLogService.LogAlways("HEIF",
                        $"Metadaten nicht vollstaendig lesbar ({ex.GetType().Name}: {ex.Message}) - EXIF wird direkt aus dem Container gelesen")
                End If
            End Try
            Dim result As New List(Of MetadataExtractor.Directory)(HeifExifReader.ReadExifDirectories(path))
            result.Add(New MetadataExtractor.Formats.FileType.FileTypeDirectory(fileType))
            result.Add(New MetadataExtractor.Formats.FileSystem.FileMetadataReader().Read(path))
            Return result
        End Function

        ''' <summary>Der groesste Wert des gewohnten ISO-Felds (0x8827, zwei Byte). Steht er dort, heisst
        ''' das "so hoch oder hoeher"; die Zahl selbst fuehrt EXIF 2.3 in einem der vier Byte breiten
        ''' Felder (<see cref="ReadExtendedIso"/>).</summary>
        Friend Const IsoFieldLimit As Integer = UShort.MaxValue

        Friend Const TagSensitivityType As Integer = &H8830
        Friend Const TagStandardOutputSensitivity As Integer = &H8831
        Friend Const TagRecommendedExposureIndex As Integer = &H8832
        Friend Const TagIsoSpeedLong As Integer = &H8833

        Private Shared Function IsIsoAtFieldLimit(iso As String) As Boolean
            Dim value = ParseLeadingInt(iso)
            Return value.HasValue AndAlso value.Value = IsoFieldLimit
        End Function

        ''' <summary>Die Empfindlichkeit ueber 65535 aus den Feldern von EXIF 2.3 und das Feld, in dem sie
        ''' steht; 0, wenn keines eine nennt. SensitivityType sagt, welches gilt (1 bis 3 genau eines, ab
        ''' 4 mehrere mit demselben Wert); fehlt es oder ist sein Feld leer, gilt das erste belegte. Ein
        ''' Wert bis 65535 zaehlt nicht: er haette in das gewohnte Feld gepasst.</summary>
        Friend Shared Function ReadExtendedIso(directories As IEnumerable(Of MetadataExtractor.Directory)) As (Tag As Integer, Value As Integer)
            For Each metaDir In directories.OfType(Of ExifSubIfdDirectory)()
                Dim sensitivityType As Integer
                If Not metaDir.TryGetInt32(TagSensitivityType, sensitivityType) Then sensitivityType = 0
                Dim declared = If(sensitivityType = 1, TagStandardOutputSensitivity,
                                  If(sensitivityType = 3 OrElse sensitivityType = 5, TagIsoSpeedLong, TagRecommendedExposureIndex))
                For Each tag In {declared, TagRecommendedExposureIndex, TagIsoSpeedLong, TagStandardOutputSensitivity}
                    Dim value As Long
                    If metaDir.TryGetInt64(tag, value) AndAlso value > IsoFieldLimit AndAlso value <= HighestPlausibleIso Then Return (tag, CInt(value))
                Next
            Next
            Return (0, 0)
        End Function

        ''' <summary>Dieselbe Grenze wie bei der ISO aus der RAW (RawDecodeService.ReadFileMetadata).</summary>
        Private Const HighestPlausibleIso As Integer = 10000000

        ''' <summary>Die Empfindlichkeit, wenn das gewohnte EXIF-Feld (0x8827) fehlt.
        '''
        ''' Das tut es bei Nikon in den erweiterten Stufen ueber dem Nennbereich (Hi 0,3 bis Hi 2):
        ''' die Kamera nennt nur die Art der Angabe (0x8830, Recommended Exposure Index), schreibt
        ''' aber weder diesen Wert noch das gewohnte Feld. Die Zahl steht dann allein im
        ''' Herstellerblock, als Paar "1 12800" - die 1 kennzeichnet die Hi-Stufe. Bei einer NEF
        ''' fiel das nie auf, weil der RAW-Decoder die ISO nachliefert (siehe unten,
        ''' ReadFileMetadata); bei einem JPG derselben Kamera blieb die Angabe leer, in der Galerie
        ''' fehlte die ISO an jedem Bild ueber 6400 (Nutzerbefund, D7000).
        '''
        ''' Reihenfolge: erst die beiden anderen EXIF-Felder, die eine Empfindlichkeit tragen
        ''' koennen (0x8832 Recommended Exposure Index, 0x8831 Standard Output Sensitivity), dann
        ''' die beiden ISO-Felder des Nikon-Herstellerblocks (0x0002 gemessen, 0x0013 eingestellt),
        ''' jeweils der letzte Wert des Paars.</summary>
        Private Shared Function ReadFallbackIso(directories As IEnumerable(Of MetadataExtractor.Directory)) As String
            For Each tag In {&H8832, &H8831}
                For Each metaDir In directories.OfType(Of ExifSubIfdDirectory)()
                    Dim value As Long
                    If metaDir.TryGetInt64(tag, value) AndAlso value > 0 Then Return value.ToString(CultureInfo.InvariantCulture)
                Next
            Next
            For Each tag In {&H2, &H13}
                For Each metaDir In directories.OfType(Of MetadataExtractor.Formats.Exif.Makernotes.NikonType2MakernoteDirectory)()
                    Dim values = TryCast(metaDir.GetObject(tag), Array)
                    If values Is Nothing OrElse values.Length = 0 Then Continue For
                    Dim last = values.GetValue(values.Length - 1)
                    Dim iso As Long
                    If last IsNot Nothing AndAlso Long.TryParse(Convert.ToString(last, CultureInfo.InvariantCulture), iso) AndAlso iso > 0 Then
                        Return iso.ToString(CultureInfo.InvariantCulture)
                    End If
                Next
            Next
            Return ""
        End Function

        ''' <summary>Sucht einen Tag über ALLE Verzeichnisse des angegebenen Typs und liefert den ersten
        ''' belegten Wert. RAW-Dateien (DNG/ARW/NEF) bringen mehrere "Exif SubIFD"-Verzeichnisse mit - neben
        ''' dem der Aufnahme noch je eines für Vorschaubild- und Rohbild-Ebene. Das zuvor verwendete
        ''' FirstOrDefault erwischte davon regelmäßig ein Ebenen-Verzeichnis ohne Aufnahmedaten, weshalb
        ''' Blende, ISO, Belichtungszeit und Objektiv bei RAWs leer blieben - und zwar nicht nur in der
        ''' Anzeige, sondern auch in Suche, Filter und Sortierung, die auf denselben Feldern arbeiten.
        '''
        ''' Friend, weil die Objektivkorrektur dieselben Felder aus derselben Datei liest. Solange sie
        ''' das mit einer EIGENEN Kopie dieser Suche tat, konnten beide Seiten auseinanderlaufen - genau
        ''' das war zu sehen: die Anzeige nannte das Objektiv, die Korrektur fand es nicht.</summary>
        Friend Shared Function GetTagDescAcross(Of TDirectory As MetadataExtractor.Directory)(
                metaDirectories As IEnumerable(Of MetadataExtractor.Directory), tagType As Integer) As String
            For Each metaDir In metaDirectories.OfType(Of TDirectory)()
                Dim desc = metaDir.GetDescription(tagType)
                If Not String.IsNullOrWhiteSpace(desc) Then Return desc
            Next
            Return ""
        End Function

        ''' <summary>Frueher hat niemand fotografiert: eine Zeit davor ist der Nullwert einer Uhr oder eines
        ''' Programms (0001:01:01).</summary>
        Private Const FirstCaptureYear As Integer = 1800

        ''' <summary>Die erste LESBARE Zeit dieses Tags im EXIF-Rohformat "yyyy:MM:dd HH:mm:ss", oder leer. Eine
        ''' Kamera mit nie gestellter Uhr schreibt "0000:00:00 00:00:00", andere fuellen das Feld mit
        ''' Leerzeichen; beides ist keine Angabe, ebenso ein Tag, den es nicht gibt. Der Aufrufer nimmt dann
        ''' die naechste Quelle. Andere Schreibweisen derselben Zeit ("2012-05-03 10:20") werden umgesetzt.</summary>
        Private Shared Function ReadableTimeAcross(Of TDirectory As MetadataExtractor.Directory)(
                metaDirectories As IEnumerable(Of MetadataExtractor.Directory), tagType As Integer) As String
            For Each metaDir In metaDirectories.OfType(Of TDirectory)()
                Dim raw = If(metaDir.GetDescription(tagType), "").Trim(" "c, ChrW(0))
                Dim clock = ParseExifDateTime(raw)
                If Not clock.HasValue Then
                    Dim other As DateTime
                    If raw.Length > 0 AndAlso metaDir.TryGetDateTime(tagType, other) Then clock = other
                End If
                If clock.HasValue AndAlso clock.Value.Year >= FirstCaptureYear Then
                    Return clock.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)
                End If
            Next
            Return ""
        End Function

        ''' <summary>Der normale EXIF-Tag <c>LensModel</c> gilt, solange keine Nikon-ID aufgelöst
        ''' ist (siehe unten). Manche Nikon-NEFs - unter anderem aus der D5300/D7500 - schreiben ihn aber
        ''' nicht. Die Brennweite und die Lichtstärke stehen trotzdem als Nikon-MakerNote bereit.
        ''' Das ist kein voller, eindeutiger Handelsname; er bleibt der letzte Rückfall.
        '''
        ''' MetadataExtractor dekodiert die proprietäre Nikon-Lens-ID nicht zu einem Namen; das
        ''' übernimmt <see cref="NikonLensIdService"/>.</summary>
        Friend Shared Function GetLensDescription(metaDirectories As IEnumerable(Of MetadataExtractor.Directory)) As String
            ' Eine bekannte Nikon-ID geht vor das EXIF-LensModel: neuere Nikon-Gehaeuse (D6, D780,
            ' Z mit Adapter) schreiben dort fuer ein Fremdobjektiv den Namen eines eigenen, etwa
            ' "50mm f/1.4G" fuer ein Sigma 50mm Art, und fuer Nikons eigene Objektive oft nur eine
            ' Kurzform ("VR 24-120mm f/4G"). Eine unbekannte oder mehrdeutige ID liefert nichts.
            Dim nikonLens = NikonLensIdService.TryGetLensName(metaDirectories)
            If Not String.IsNullOrWhiteSpace(nikonLens) Then Return nikonLens

            Dim lens = GetTagDescAcross(Of ExifSubIfdDirectory)(metaDirectories, ExifSubIfdDirectory.TagLensModel)
            ' Neuere Canons schreiben bei einem Fremdobjektiv nur die Brennweite ins LensModel
            ' ("24-70mm"), genau wie aeltere in ihren Herstellerteil. Dann sagt die Objektivnummer
            ' mehr; loest sie nichts auf, bleibt die Brennweite als Anzeige stehen (Issue #92).
            If IsFocalLengthOnly(lens) Then
                Dim canonLens = MakerLensIdService.TryGetCanonLensName(metaDirectories)
                If canonLens.Length > 0 Then Return canonLens
            End If
            If Not String.IsNullOrWhiteSpace(lens) Then Return lens

            lens = GetMakerNoteLensName(metaDirectories)
            If Not String.IsNullOrWhiteSpace(lens) Then Return lens

            Return GetTagDescAcross(Of NikonType2MakernoteDirectory)(metaDirectories,
                                                                       NikonType2MakernoteDirectory.TagLens)
        End Function

        ' MetadataExtractor kennt das Fujifilm-Feld DriveSettings nicht unter einem Namen.
        Private Const FujifilmDriveSettingsTag As Integer = &H1103

        ''' <summary>Einzelbild oder Serie laut Herstellerteil. Belichtungs- und Weissabgleichsreihen
        ''' zaehlen als Serie: auch sie sind mehrere Ausloesungen eines Motivs. Gelesen werden die
        ''' Rohwerte: Canon ContinuousDrive (0, 6, 9 Einzelbild; 1, 3, 4, 5, 8, 10 Serie; 2 Film),
        ''' Nikon ShootingMode (Bit 0 Serie, Bit 4, 6 und 8 Reihen), Sony ReleaseMode (0 normal,
        ''' 2 Serie, 5, 6, 8 Reihen), Olympus DriveMode (erster Wert 0 Einzelbild, 1 bis 4 Serie
        ''' oder Reihe), Panasonic BurstMode (0 aus, alles andere Serie oder Reihe; am Bestand
        ''' traegt jede Datei mit einem Wert ungleich 0 eine Seriennummer ab 1), Fujifilm
        ''' DriveSettings oder ersatzweise die Seriennummer.</summary>
        Friend Shared Function GetCaptureMode(metaDirectories As IEnumerable(Of MetadataExtractor.Directory)) As CaptureMode
            Dim value As Integer
            ' Eine Fokus- oder Belichtungsreihe der Kamera ist eine Serie, auch wenn die Kamera dafuer
            ' "Einzelbild" als Ausloesung meldet (Canon); sonst zerfiele sie in einzelne Kacheln.
            If CameraBracketService.KindOf(metaDirectories) <> CameraBracketKind.None Then Return CaptureMode.Series
            For Each canon In metaDirectories.OfType(Of CanonMakernoteDirectory)()
                If Not canon.TryGetInt32(CanonMakernoteDirectory.CameraSettings.TagContinuousDriveMode, value) Then Continue For
                Select Case value
                    Case 0, 6, 9 : Return CaptureMode.SingleShot
                    Case 1, 3, 4, 5, 8, 10 : Return CaptureMode.Series
                End Select
            Next
            For Each nikon In metaDirectories.OfType(Of NikonType2MakernoteDirectory)()
                If Not nikon.TryGetInt32(NikonType2MakernoteDirectory.TagShootingMode, value) Then Continue For
                Return If((value And (&H1 Or &H10 Or &H40 Or &H100)) <> 0, CaptureMode.Series, CaptureMode.SingleShot)
            Next
            For Each sony In metaDirectories.OfType(Of SonyType1MakernoteDirectory)()
                If Not sony.TryGetInt32(SonyType1MakernoteDirectory.TagReleaseMode, value) Then Continue For
                Select Case value
                    Case 0 : Return CaptureMode.SingleShot
                    Case 2, 5, 6, 8 : Return CaptureMode.Series
                End Select
            Next
            For Each olympus In metaDirectories.OfType(Of OlympusCameraSettingsMakernoteDirectory)()
                If Not olympus.ContainsTag(OlympusCameraSettingsMakernoteDirectory.TagDriveMode) Then Continue For
                Dim values = TryGetIntArray(olympus.GetObject(OlympusCameraSettingsMakernoteDirectory.TagDriveMode))
                If values Is Nothing OrElse values.Length = 0 Then Continue For
                Select Case values(0)
                    Case 0 : Return CaptureMode.SingleShot
                    Case 1, 2, 3, 4 : Return CaptureMode.Series
                End Select
            Next
            For Each panasonic In metaDirectories.OfType(Of PanasonicMakernoteDirectory)()
                If Not panasonic.TryGetInt32(PanasonicMakernoteDirectory.TagBurstMode, value) Then Continue For
                Return If(value = 0, CaptureMode.SingleShot, CaptureMode.Series)
            Next
            For Each fujifilm In metaDirectories.OfType(Of FujifilmMakernoteDirectory)()
                ' DriveSettings (0x1103, neuere Gehaeuse): unteres Byte 0 Einzelbild, 1 und 2 Serie.
                ' Sonst die Seriennummer (0x1101): 0 Einzelbild, ab 1 die wievielte einer Serie oder
                ' Reihe. Am Bestand stimmen beide und die Belichtungsreihe in jeder Datei ueberein.
                If fujifilm.TryGetInt32(FujifilmDriveSettingsTag, value) Then
                    Select Case value And &HFF
                        Case 0 : Return CaptureMode.SingleShot
                        Case 1, 2 : Return CaptureMode.Series
                    End Select
                End If
                If fujifilm.TryGetInt32(FujifilmMakernoteDirectory.TagSequenceNumber, value) Then
                    Return If(value = 0, CaptureMode.SingleShot, CaptureMode.Series)
                End If
            Next
            Return CaptureMode.Unknown
        End Function

        Private Shared Function TryGetIntArray(value As Object) As Integer()
            Select Case True
                Case TypeOf value Is UShort() : Return DirectCast(value, UShort()).Select(Function(v) CInt(v)).ToArray()
                Case TypeOf value Is Short() : Return DirectCast(value, Short()).Select(Function(v) CInt(v)).ToArray()
                Case TypeOf value Is Integer() : Return DirectCast(value, Integer())
                Case TypeOf value Is UShort : Return {CInt(DirectCast(value, UShort))}
                Case TypeOf value Is Integer : Return {DirectCast(value, Integer)}
                Case Else : Return Nothing
            End Select
        End Function

        ''' <summary>Der Fokusabstand der Aufnahme in Metern, 0 wenn unbekannt; 1000 steht fuer
        ''' unendlich, wie in den Objektivdaten. Gebraucht fuer die Vignettierung, die bei vielen
        ''' Objektiven von der Entfernung abhaengt. Quellen in dieser Reihenfolge: Nikons
        ''' LensData-Block, Canons Fokusabstand oben und unten (Zentimeter, 65535 unendlich, das
        ''' geometrische Mittel beider), Olympus und das EXIF-Feld SubjectDistance.</summary>
        Public Shared Function GetFocusDistanceMeters(metaDirectories As IEnumerable(Of MetadataExtractor.Directory)) As Double
            Const Infinity As Double = 1000.0
            Dim nikon = NikonLensIdService.TryGetFocusDistance(metaDirectories)
            If nikon > 0 Then Return Math.Min(nikon, Infinity)

            For Each canon In metaDirectories.OfType(Of CanonMakernoteDirectory)()
                Dim upper, lower As Integer
                If Not canon.TryGetInt32(CanonMakernoteDirectory.ShotInfo.TagFocusDistanceUpper, upper) OrElse
                   Not canon.TryGetInt32(CanonMakernoteDirectory.ShotInfo.TagFocusDistanceLower, lower) Then Continue For
                Dim known = {upper, lower}.Where(Function(v) v > 0 AndAlso v < 65535).Select(Function(v) v / 100.0).ToList()
                If known.Count = 0 Then
                    If upper = 65535 OrElse lower = 65535 Then Return Infinity
                    Continue For
                End If
                Return Math.Min(Math.Sqrt(known.First() * known.Last()), Infinity)
            Next

            Dim olympus = MetersFromDescription(GetTagDescAcross(Of OlympusFocusInfoMakernoteDirectory)(
                metaDirectories, OlympusFocusInfoMakernoteDirectory.TagFocusDistance))
            If olympus > 0 Then Return Math.Min(olympus, Infinity)

            Dim subject = GetTagDescAcross(Of ExifSubIfdDirectory)(metaDirectories, ExifDirectoryBase.TagSubjectDistance)
            If subject.StartsWith("Infinity", StringComparison.OrdinalIgnoreCase) Then Return Infinity
            Return Math.Min(MetersFromDescription(subject), Infinity)
        End Function

        ''' <summary>Die Zahl vor "m" oder "metres" aus einer Beschreibung; die Beschreibungen sind
        ''' in der Anzeigesprache formatiert, Komma und Punkt zaehlen deshalb beide.</summary>
        Private Shared Function MetersFromDescription(description As String) As Double
            If String.IsNullOrWhiteSpace(description) Then Return 0
            If description.StartsWith("inf", StringComparison.OrdinalIgnoreCase) Then Return 1000.0
            Dim m = Regex.Match(description, "^\s*(\d+(?:[.,]\d+)?)\s*m", RegexOptions.IgnoreCase)
            If Not m.Success Then Return 0
            Dim value As Double
            If Not Double.TryParse(m.Groups(1).Value.Replace(","c, "."c), NumberStyles.Float, CultureInfo.InvariantCulture, value) Then Return 0
            Return value
        End Function

        ''' <summary>Ist der Objektivname nur eine Brennweite ("100mm", "28-70mm")? Canon traegt das
        ''' bei Fremdobjektiven ein; ein Name, an dem man ein Profil festmachen koennte, ist es nicht.</summary>
        Friend Shared Function IsFocalLengthOnly(name As String) As Boolean
            If String.IsNullOrWhiteSpace(name) Then Return False
            Return Regex.IsMatch(name.Trim(), "^\d+(?:[.,]\d+)?(?:\s*-\s*\d+(?:[.,]\d+)?)?\s*mm$", RegexOptions.IgnoreCase)
        End Function

        ''' <summary>Der Objektivname aus dem Herstellerteil, fuer Gehaeuse, die das EXIF-Feld
        ''' <c>LensModel</c> leer lassen: aeltere Canon EOS, Olympus Four Thirds, Panasonic G bis
        ''' etwa 2016, Samsung NX. Alle tragen den Namen dort, MetadataExtractor liest ihn schon
        ''' (bei Samsung aus der Objektivnummer). Panasonic meldet ein Objektiv ohne Kontakte als
        ''' "NO-LENS", Samsung als "Built-in or Manual Lens", MetadataExtractor eine unbekannte
        ''' Olympus-Kennung als "Unknown (...)", Canon ein fehlendes als "None"; das ist kein Name.
        ''' Ebenso wenig die blosse Brennweite ("100mm", "28-70mm"), die Canon bei
        ''' Fremdobjektiven eintraegt: aus ihr raet der Abgleich ein Canon-Objektiv derselben
        ''' Brennweite, also womoeglich das falsche. Dann lieber kein Profil.</summary>
        Private Shared Function GetMakerNoteLensName(metaDirectories As IEnumerable(Of MetadataExtractor.Directory)) As String
            Dim candidates = {
                GetTagDescAcross(Of CanonMakernoteDirectory)(metaDirectories, CanonMakernoteDirectory.TagLensModel),
                GetTagDescAcross(Of OlympusEquipmentMakernoteDirectory)(metaDirectories, OlympusEquipmentMakernoteDirectory.TagLensModel),
                GetTagDescAcross(Of OlympusEquipmentMakernoteDirectory)(metaDirectories, OlympusEquipmentMakernoteDirectory.TagLensType),
                GetTagDescAcross(Of PanasonicMakernoteDirectory)(metaDirectories, PanasonicMakernoteDirectory.TagLensType),
                GetTagDescAcross(Of SamsungType2MakernoteDirectory)(metaDirectories, SamsungType2MakernoteDirectory.TagLensType)
            }
            For Each candidate In candidates
                Dim name = If(candidate, "").Trim()
                If name.Length = 0 Then Continue For
                If name.Equals("NO-LENS", StringComparison.OrdinalIgnoreCase) Then Continue For
                If name.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) Then Continue For
                If name.Equals("N/A", StringComparison.OrdinalIgnoreCase) Then Continue For
                If name.Equals("None", StringComparison.OrdinalIgnoreCase) Then Continue For
                If name.StartsWith("Built-in or Manual", StringComparison.OrdinalIgnoreCase) Then Continue For
                If IsFocalLengthOnly(name) Then Continue For
                Return name
            Next
            ' Sony A und Pentax schreiben keinen Namen, nur eine Kennung.
            Return MakerLensIdService.TryGetLensName(metaDirectories)
        End Function

        ''' <summary>ICC-v4-Profile hinterlegen ihren Namen mehrsprachig; MetadataExtractor gibt das roh als
        ''' "1 enUS(sRGB IEC61966-2.1)" aus. Da der Profilname der eigentlich interessante Wert am
        ''' ICC-Badge ist, wird die Sprachverpackung entfernt - passt das Muster nicht, bleibt der Text
        ''' unangetastet.</summary>
        Private Shared Function CleanIccDescription(description As String) As String
            Dim match = Regex.Match(If(description, "").Trim(), "^\d+\s+\w+\((.+)\)$")
            If match.Success Then Return match.Groups(1).Value.Trim()
            Return If(description, "").Trim()
        End Function

        Private Shared Sub CollectXmpTags(metaDir As MetadataExtractor.Directory, data As ExifData, keywords As KeywordXmpFields.KeywordReading)
            Try
                Dim method = metaDir.GetType().GetMethod("GetXmpProperties", BindingFlags.Public Or BindingFlags.Instance)
                If method Is Nothing Then Return

                Dim result = method.Invoke(metaDir, Nothing)
                If result Is Nothing Then Return

                If TypeOf result Is IDictionary Then
                    For Each entry As DictionaryEntry In DirectCast(result, IDictionary)
                        AddXmpTag(data, entry.Key, entry.Value, keywords)
                    Next
                    Return
                End If

                If TypeOf result Is IEnumerable Then
                    For Each item In DirectCast(result, IEnumerable)
                        AddXmpTag(data, TryGetMemberValue(item, "Key"), TryGetMemberValue(item, "Value"), keywords)
                    Next
                End If
            Catch
            End Try
        End Sub

        Private Shared Sub AddXmpTag(data As ExifData, name As Object, value As Object, keywords As KeywordXmpFields.KeywordReading)
            Dim tagName = If(name, "").ToString().Trim()
            Dim tagValue = If(value, "").ToString().Trim()
            If String.IsNullOrWhiteSpace(tagName) OrElse String.IsNullOrWhiteSpace(tagValue) Then Return
            data.XmpTags.Add(New ExifTag(tagName, tagValue))
            ' Die Bewertung liest nicht diese Liste, sondern EmbeddedXmpRating ueber den Namensraum:
            ' das Kuerzel vor dem Doppelpunkt ist nicht fest (siehe dort).

            ' Die beiden Stichwortfelder des Schemas. Beide sind rdf:Bag, und GetXmpProperties liefert
            ' je Eintrag eine eigene Zeile mit laufender Nummer im Namen ("dc:subject[1]") - deshalb
            ' die Nummer abschneiden, wie es GroupTags fuer die Zusammenfassung auch tut.
            Dim bareName = Regex.Replace(tagName, "\[\d+\]$", "")
            Dim isSubject = IsXmpField(bareName, "http://purl.org/dc/elements/1.1/", "subject")
            If isSubject OrElse IsXmpField(bareName, "http://ns.adobe.com/lightroom/1.0/", "hierarchicalSubject") Then
                keywords.Add(tagValue, isSubject)
            End If
        End Sub

        ''' <summary>Ist ein Name aus GetXmpProperties dieses Feld des Namensraums? Der XMP-Leser setzt
        ''' davor das Kuerzel, unter dem der Namensraum im Prozess zuerst ankam, gleich was in der Datei
        ''' steht (siehe <see cref="EmbeddedXmpRating"/>); gefragt wird deshalb seine Tabelle. Ueber den
        ''' Namen statt je Feld einzeln, damit die Reihenfolge der Datei bleibt.</summary>
        Private Shared Function IsXmpField(name As String, ns As String, field As String) As Boolean
            ' Mit Doppelpunkt am Ende; Nothing, wenn noch keine Datei den Namensraum trug.
            Dim prefix = XmpCore.XmpMetaFactory.SchemaRegistry.GetNamespacePrefix(ns)
            Return Not String.IsNullOrEmpty(prefix) AndAlso String.Equals(name, prefix & field, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Die Bewertung aus dem XMP-Paket IN der Datei, gelesen ueber den NAMENSRAUM, nie
        ''' ueber das Kuerzel. Nothing, wenn keine dasteht.
        '''
        ''' Zuerst xmp:Rating (http://ns.adobe.com/xap/1.0/), die Sternzahl; eine negative Zahl
        ''' (-1 heisst "abgelehnt") zaehlt als 0, ein Bruch wird abgeschnitten, alles ueber 5 ist 5.
        ''' Nur ohne sie die Bewertung der Bildverwaltung unter Windows
        ''' (http://ns.microsoft.com/photo/1.0/, auch ohne Schraegstrich am Ende), die in Prozent
        ''' steht: 1, 25, 50, 75, 99 fuer einen bis fuenf Sterne.
        '''
        ''' Das Kuerzel taugt nicht als Erkennung: die Kuerzeltabelle des XMP-Lesers gilt fuer den
        ''' ganzen Prozess, und das erste Kuerzel eines Namensraums gewinnt. Kam der Namensraum der
        ''' Bildverwaltung vorher unter "ns1" oder "MP" an, heisst das Feld in jeder spaeteren Datei
        ''' so, und als Sternzahl gelesen wurden aus drei Sternen (50) fuenf.</summary>
        Private Shared Function EmbeddedXmpRating(directories As IEnumerable(Of MetadataExtractor.Directory)) As Integer?
            If directories Is Nothing Then Return Nothing
            Dim xmpDirectories = directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)().ToList()
            ' Die Sternzahl schlaegt die Prozentangabe, auch wenn sie in einem spaeteren Paket steht.
            For Each xmpDirectory In xmpDirectories
                Dim stars = ParseXmpNumber(ReadXmpProperty(xmpDirectory, "http://ns.adobe.com/xap/1.0/", "Rating"))
                If stars.HasValue Then Return CInt(Math.Max(0, Math.Min(5, Math.Truncate(stars.Value))))
            Next
            For Each xmpDirectory In xmpDirectories
                For Each ns In {"http://ns.microsoft.com/photo/1.0/", "http://ns.microsoft.com/photo/1.0"}
                    Dim percent = ParseXmpNumber(ReadXmpProperty(xmpDirectory, ns, "Rating"))
                    If percent.HasValue Then Return StarsFromPercent(percent.Value)
                Next
            Next
            Return Nothing
        End Function

        ''' <summary>Rating im Herstellerblock von Fujifilm, 0 bis 5.</summary>
        Private Const TagFujifilmRating As Integer = &H1431

        ''' <summary>Die in der Kamera vergebenen Sterne aus dem Herstellerblock einer RAF. Aeltere
        ''' Gehaeuse fuehren sie nur dort, neuere schreiben stattdessen xmp:Rating in das eingebettete
        ''' JPEG. Das Feld steht auch in jedem unbewerteten Foto, mit 0: das heisst keine Angabe, ebenso
        ''' jeder Wert ueber 5.</summary>
        Private Shared Function FujifilmMakernoteRating(directories As IEnumerable(Of MetadataExtractor.Directory)) As Integer?
            If directories Is Nothing Then Return Nothing
            For Each makernote In directories.OfType(Of FujifilmMakernoteDirectory)()
                Dim stars As Integer
                If makernote.TryGetInt32(TagFujifilmRating, stars) AndAlso stars >= 1 AndAlso stars <= 5 Then Return stars
            Next
            Return Nothing
        End Function

        ''' <summary>Das Farbetikett aus dem XMP-Paket IN der Datei (xmp:Label), als Hex-Wert der
        ''' Palette. Ueber den Namensraum wie die Bewertung (<see cref="EmbeddedXmpRating"/>). Eine
        ''' Beschriftung, die keine unserer Farben nennt, gilt wie keine.
        '''
        ''' NUR das Standardfeld, nicht die eigenen Felder anderer Programme, die die Beistelldatei
        ''' mitliest: unser Schreiber (CatalogMetadataService.ApplyToXmp) raeumt sie nicht, und ein
        ''' hier entferntes Etikett kaeme beim naechsten Einlesen aus ihnen zurueck.</summary>
        Private Shared Function EmbeddedXmpColorLabel(directories As IEnumerable(Of MetadataExtractor.Directory)) As String
            If directories Is Nothing Then Return ""
            For Each xmpDirectory In directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)()
                Dim label = XmpSidecarService.MapLabel(ReadXmpProperty(xmpDirectory, "http://ns.adobe.com/xap/1.0/", "Label"))
                If label.Length > 0 Then Return label
            Next
            Return ""
        End Function

        ''' <summary>Behalten oder verworfen aus dem XMP-Paket IN der Datei, in der Reihenfolge der
        ''' Beistelldatei (XmpSidecarService.ReadSidecar): xmpDM:good, dann xmpDM:pick, dann eine
        ''' Bewertung unter 0, mit der andere Programme "abgelehnt" schreiben. Nothing ohne Angabe;
        ''' zu den eigenen Feldern anderer Programme siehe <see cref="EmbeddedXmpColorLabel"/>.</summary>
        Private Shared Function EmbeddedXmpPickState(directories As IEnumerable(Of MetadataExtractor.Directory)) As Integer?
            If directories Is Nothing Then Return Nothing
            Const dynamicMedia As String = "http://ns.adobe.com/xmp/1.0/DynamicMedia/"
            Dim xmpDirectories = directories.OfType(Of MetadataExtractor.Formats.Xmp.XmpDirectory)().ToList()
            For Each xmpDirectory In xmpDirectories
                Dim good = ReadXmpProperty(xmpDirectory, dynamicMedia, "good").Trim()
                If String.Equals(good, "True", StringComparison.OrdinalIgnoreCase) Then Return 1
                If String.Equals(good, "False", StringComparison.OrdinalIgnoreCase) Then Return -1
            Next
            For Each xmpDirectory In xmpDirectories
                Dim pick = XmpSidecarService.PickFromXmpDmPick(ReadXmpProperty(xmpDirectory, dynamicMedia, "pick"))
                If pick <> 0 Then Return pick
            Next
            For Each xmpDirectory In xmpDirectories
                Dim stars = ParseXmpNumber(ReadXmpProperty(xmpDirectory, "http://ns.adobe.com/xap/1.0/", "Rating"))
                If stars.HasValue AndAlso Math.Round(stars.Value) < 0 Then Return -1
            Next
            Return Nothing
        End Function

        ''' <summary>Die Prozentbewertung der Bildverwaltung unter Windows in Sternen.</summary>
        Private Shared Function StarsFromPercent(percent As Double) As Integer
            If percent <= 0 Then Return 0
            If percent < 25 Then Return 1
            If percent < 50 Then Return 2
            If percent < 75 Then Return 3
            If percent < 99 Then Return 4
            Return 5
        End Function

        ''' <summary>Der Rohwert eines einfachen Felds, leer ohne. Ein Namensraum, den der XMP-Leser in
        ''' diesem Prozess nie gesehen hat, wirft dort; das ist wie kein Feld.</summary>
        Private Shared Function ReadXmpProperty(xmpDirectory As MetadataExtractor.Formats.Xmp.XmpDirectory,
                                                ns As String, name As String) As String
            Try
                Return If(xmpDirectory?.XmpMeta?.GetProperty(ns, name)?.Value, "")
            Catch
                Return ""
            End Try
        End Function

        Private Shared Function ParseXmpNumber(raw As String) As Double?
            Dim parsed As Double
            If Double.TryParse(If(raw, "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, parsed) AndAlso
               Not Double.IsNaN(parsed) AndAlso Not Double.IsInfinity(parsed) Then
                Return parsed
            End If
            Return Nothing
        End Function

        Public Shared Function WriteXmpRatingSidecar(imagePath As String, rating As Integer, createIfMissing As Boolean) As Boolean
            If String.IsNullOrWhiteSpace(imagePath) Then Return False

            ' Eine VORHANDENE Sidecar unter beiden Namenskonventionen suchen ("foto.cr2.xmp" wie
            ' angehängt, "foto.xmp" ersetzt). Vorher stand hier nur ChangeExtension - eine
            ' angehängte Beistelldatei wurde deshalb nie gefunden und die Bewertung lief ins Leere.
            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                ' Neu anlegen (nur wenn ausdrücklich erlaubt) in der Adobe-Form.
                If Not createIfMissing Then Return False
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
                If String.IsNullOrWhiteSpace(sidecarPath) Then Return False
            End If

            Dim xmpNamespace As XNamespace = "http://ns.adobe.com/xap/1.0/"
            Dim safeRating = Math.Max(0, Math.Min(5, rating)).ToString(CultureInfo.InvariantCulture)

            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    If doc Is Nothing Then Return False
                    Dim description = GetOrCreateSidecarDescription(doc)
                    If description Is Nothing Then Return False

                    description.SetAttributeValue(XNamespace.Xmlns + "xmp", xmpNamespace.NamespaceName)
                    CatalogMetadataService.RemoveEverywhere(SidecarDescriptions(doc), xmpNamespace + "Rating")
                    description.SetAttributeValue(xmpNamespace + "Rating", safeRating)

                    Return WriteXmpSidecarAtomic(sidecarPath, doc)
                End SyncLock
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Der Stand einer Beistelldatei in dem Augenblick, in dem ein Schreiber sie
        ''' gelesen hat. Haengt als Anmerkung am gelesenen Dokument, damit der Schreibschritt weiss,
        ''' worauf seine Aenderung aufsetzt.</summary>
        Friend NotInheritable Class SidecarSnapshot
            ''' <summary>Der Inhalt Byte fuer Byte; Nothing, wenn es die Datei beim Lesen nicht gab.</summary>
            Public Property Bytes As Byte()
        End Class

        ''' <summary>Der Inhalt einer Beistelldatei fuer einen Schreiber, oder Nothing, wenn es sie
        ''' nicht gibt. Jeder andere Fehler (keine Rechte, Freigabe weg) fliegt weiter: daraus darf
        ''' kein "gibt es nicht" werden, sonst entstuende eine neue Datei ueber einer vorhandenen.</summary>
        Friend Shared Function ReadSidecarSnapshot(sidecarPath As String) As SidecarSnapshot
            Try
                Return New SidecarSnapshot With {.Bytes = System.IO.File.ReadAllBytes(sidecarPath)}
            Catch ex As System.IO.FileNotFoundException
                Return New SidecarSnapshot()
            Catch ex As System.IO.DirectoryNotFoundException
                Return New SidecarSnapshot()
            End Try
        End Function

        ''' <summary>Schreibt das Dokument einer Beistelldatei atomar (temp-Datei + Move) und
        ''' serialisiert über <see cref="_sidecarWriteLock"/>. Schützt fremde XMP-Beistelldateien vor
        ''' Abschneiden bei Abbruch/voller Platte und vor verschränkten Schreibern. Das Dokument
        ''' muss aus <see cref="OpenOrCreateSidecarDocument"/> stammen: von dort traegt es den
        ''' gelesenen Stand, gegen den <see cref="ReplaceSidecarIfUnchanged"/> prueft.</summary>
        Private Shared Function WriteXmpSidecarAtomic(sidecarPath As String, doc As XDocument, Optional written As SidecarEdit = Nothing) As Boolean
            Dim before = doc.Annotation(Of SidecarSnapshot)()
            If before Is Nothing Then Return False
            SyncLock _sidecarWriteLock
                Dim tempPath As String = Nothing
                Try
                    ' Ein symbolischer Verweis wird durchschritten: Nachbardatei und Umhaengen im
                    ' Ordner der Datei, auf die er zeigt (ImageProcessor.ResolveWriteTarget).
                    Dim finalPath = ImageProcessor.ResolveWriteTarget(sidecarPath)
                    ' Eine eigene, neu angelegte Nachbardatei je Auftrag: die Sperre oben gilt nur in
                    ' diesem Prozess, und ein fester Name teilten sich ein zweiter Prozess oder ein
                    ' zweiter Verweis auf dieselbe Beistelldatei. Erst nach dem Anlegen gemerkt, damit
                    ' das Aufraeumen nie eine fremde Datei trifft.
                    Dim candidate = ImageProcessor.AtomicSiblingPath(finalPath)
                    Dim bytes = New UTF8Encoding(False).GetBytes(doc.ToString(SaveOptions.DisableFormatting))
                    Using fs As New System.IO.FileStream(candidate, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write)
                        tempPath = candidate
                        fs.Write(bytes, 0, bytes.Length)
                    End Using
                    ' Die Zeit des gelesenen Stands, bevor er ersetzt wird: sie braucht der Abgleich
                    ' von Bewertung, Etikett und Markierung, falls darin eine fremde Aenderung stand.
                    Dim beforeWriteUtc = If(before.Bytes Is Nothing, DateTime.MinValue, System.IO.File.GetLastWriteTimeUtc(finalPath))
                    If Not ReplaceSidecarIfUnchanged(tempPath, finalPath, before) Then Return False
                    LibraryService.NoteOwnXmpSidecarWrite(sidecarPath, before.Bytes, bytes, beforeWriteUtc)
                    If written IsNot Nothing Then
                        written.SidecarPath = finalPath
                        written.LinkPath = sidecarPath
                        written.Before = before.Bytes
                        written.After = bytes
                    End If
                    Return True
                Catch ex As Exception
                    PendingFileQueue.NoteFailure(ex)
                    Try
                        If System.IO.File.Exists(tempPath) Then System.IO.File.Delete(tempPath)
                    Catch
                    End Try
                    Return False
                End Try
            End SyncLock
        End Function

        ''' <summary>Setzt die fertig geschriebene Nachbardatei an die Stelle der Beistelldatei,
        ''' aber nur, wenn diese noch so dasteht, wie der Schreiber sie gelesen hat.
        '''
        ''' Eine XMP-Beistelldatei gehoert oft einem ANDEREN Programm, das zur selben Zeit laeuft
        ''' (ein Entwickler, eine Bildverwaltung, ein Abgleich mit einem Server). Zwischen unserem
        ''' Lesen und unserem Schreiben kann es sie geaendert haben; wer dann einfach ersetzt, nimmt
        ''' dessen Aenderung zurueck, ohne dass es jemand merkt. Deshalb wird unmittelbar vor dem
        ''' Ersetzen noch einmal gelesen und Byte fuer Byte verglichen. Weicht der Inhalt ab, ist die
        ''' Datei inzwischen verschwunden oder ist dort, wo keine lag, eine entstanden, bleibt alles
        ''' liegen, wie es ist, und der Schreibvorgang meldet sich als gescheitert. Die Nachbardatei
        ''' wird in jedem Fall verbraucht oder geloescht.
        '''
        ''' Ein Rest bleibt: zwischen dem Vergleich und dem Umbenennen liegt noch ein Augenblick.
        ''' Eine neue Datei entsteht dagegen ueber ein Umbenennen, das kein vorhandenes Ziel
        ''' ersetzt, dort gibt es diesen Rest nicht.</summary>
        Friend Shared Function ReplaceSidecarIfUnchanged(tempPath As String, sidecarPath As String,
                                                         before As SidecarSnapshot) As Boolean
            SyncLock _sidecarWriteLock
                Try
                    If before Is Nothing Then Throw New ArgumentNullException(NameOf(before))
                    If before.Bytes Is Nothing Then
                        Try
                            System.IO.File.Move(tempPath, sidecarPath, overwrite:=False)
                            Return True
                        Catch ex As System.IO.IOException When System.IO.File.Exists(sidecarPath)
                            DiagnosticLogService.LogAlways("Xmp.SidecarChanged",
                                "Beistelldatei ist inzwischen entstanden, nicht ueberschrieben: " & IO.Path.GetFileName(sidecarPath))
                            Return False
                        End Try
                    End If

                    Dim current = ReadSidecarSnapshot(sidecarPath).Bytes
                    If current Is Nothing OrElse Not current.SequenceEqual(before.Bytes) Then
                        DiagnosticLogService.LogAlways("Xmp.SidecarChanged",
                            If(current Is Nothing, "Beistelldatei ist inzwischen verschwunden, nicht neu angelegt: ",
                               "Beistelldatei wurde inzwischen von aussen geaendert, nicht ueberschrieben: ") &
                            IO.Path.GetFileName(sidecarPath))
                        Return False
                    End If
                    ImageProcessor.CarryOverFileMode(sidecarPath, tempPath)
                    System.IO.File.Move(tempPath, sidecarPath, overwrite:=True)
                    Return True
                Finally
                    Try
                        If System.IO.File.Exists(tempPath) Then System.IO.File.Delete(tempPath)
                    Catch
                    End Try
                End Try
            End SyncLock
        End Function

        ''' <summary>Ein Schreibvorgang an einer Beistelldatei; ohne Pfad hat sich nichts geaendert.</summary>
        Public NotInheritable Class SidecarEdit
            Public SidecarPath As String
            ''' <summary>Der Name neben dem Bild; SidecarPath ist das Ziel, falls er ein Verweis ist.</summary>
            Public LinkPath As String
            ''' <summary>Nothing, wenn die Datei dabei entstand.</summary>
            Public Before As Byte()
            Public After As Byte()
        End Class

        ''' <summary>Nimmt einen Schreibvorgang zurueck: der alte Inhalt kommt wieder, eine dabei entstandene
        ''' Datei verschwindet. Hat inzwischen jemand anderes sie geaendert, bleibt sie, wie sie ist (False).</summary>
        Friend Shared Function RevertXmpSidecar(written As SidecarEdit) As Boolean
            If String.IsNullOrEmpty(written?.SidecarPath) Then Return True
            SyncLock _sidecarWriteLock
                Dim tempPath As String = Nothing
                Try
                    If written.Before Is Nothing Then
                        Dim current = ReadSidecarSnapshot(written.SidecarPath).Bytes
                        If current Is Nothing Then Return True
                        If Not current.SequenceEqual(written.After) Then Return False
                        System.IO.File.Delete(written.SidecarPath)
                        Return True
                    End If
                    Dim candidate = ImageProcessor.AtomicSiblingPath(written.SidecarPath)
                    Using fs As New System.IO.FileStream(candidate, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write)
                        tempPath = candidate
                        fs.Write(written.Before, 0, written.Before.Length)
                    End Using
                    If Not ReplaceSidecarIfUnchanged(tempPath, written.SidecarPath, New SidecarSnapshot With {.Bytes = written.After}) Then Return False
                    ' Auch das ist ein eigenes Schreiben: der alte Stand gaelte sonst als fremde Aenderung von jetzt.
                    LibraryService.NoteOwnXmpSidecarWrite(written.LinkPath, written.After, written.Before, DateTime.UtcNow)
                    Return True
                Catch ex As Exception
                    DiagnosticLogService.LogException("Exif.RevertXmpSidecar", ex)
                    Try
                        If tempPath IsNot Nothing Then System.IO.File.Delete(tempPath)
                    Catch
                    End Try
                    Return False
                End Try
            End SyncLock
        End Function

        ''' <summary>Schreibt Katalogdaten (Bewertung, Farb-Label, Stichworte) in ein Adobe-XMP-Sidecar -
        ''' die Verallgemeinerung von <see cref="WriteXmpRatingSidecar"/>. Vorhandene fremde Knoten
        ''' bleiben erhalten (nur die betroffenen werden gesetzt/ersetzt). <paramref name="colorLabelWord"/>
        ''' ist das englische englische Farbwort (siehe XmpSidecarService.LabelToXmpWord); leer entfernt
        ''' xmp:Label. Leere Stichwortliste entfernt dc:subject. Legt nur bei
        ''' <paramref name="createIfMissing"/> eine neue Datei an. Gegated wird über die Einstellung im
        ''' Aufrufer (LibraryService), NICHT hier.</summary>
        ''' <param name="rating">Nothing laesst eine vorhandene Bewertung unangetastet.</param>
        ''' <param name="pickState">Markierung beim Aussortieren als xmpDM:good (1 True, -1 False)
        ''' und xmpDM:pick (1, -1); 0 entfernt beide. Nothing laesst vorhandene Felder unangetastet,
        ''' fuer Aufrufer, die nur Stichwoerter oder Sterne nachziehen. Eine vorhandene Bewertung -1
        ''' bleibt bei Bewertung 0 stehen, solange die Markierung nicht ausdruecklich etwas anderes
        ''' als verworfen sagt.</param>
        ''' <param name="removedKeywords">Vom Anwender entfernte Stichwoerter. Sie fallen auch aus den
        ''' uebrigen Stichwortfeldern (<see cref="KeywordXmpFields"/>), ausser sie stehen in
        ''' <paramref name="keywords"/>; alle anderen Eintraege dort bleiben.</param>
        ''' <param name="labelScope">Welches vorhandene Etikett dabei wegfallen darf, als Attribut wie als
        ''' Element (<see cref="LibraryService.XmpLabelScopeOf"/>).</param>
        ''' <param name="ownKeywords">Die eigenen unter den Stichwoertern, wenn KI-Woerter dabei sind; Nothing:
        ''' alle. Nur sie gehen auch in die Stufen (<see cref="KeywordXmpFields.WritePaths"/>).</param>
        ''' <param name="formerKeywords">Was der letzte Abgleich geschrieben hat, wenn nicht bekannt ist, was der
        ''' Anwender entfernt hat (<see cref="KeywordXmpFields.RemoveWrittenPaths"/>).</param>
        Public Shared Function WriteXmpCatalogSidecar(imagePath As String, rating As Integer?, colorLabelWord As String,
                                                      keywords As IEnumerable(Of String), createIfMissing As Boolean,
                                                      Optional pickState As Integer? = Nothing,
                                                      Optional removedKeywords As IEnumerable(Of String) = Nothing,
                                                      Optional labelScope As XmpLabelScope = XmpLabelScope.None,
                                                      Optional ownKeywords As IEnumerable(Of String) = Nothing,
                                                      Optional formerKeywords As IEnumerable(Of String) = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(imagePath) Then Return False

            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                If Not createIfMissing Then Return False
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
                If String.IsNullOrWhiteSpace(sidecarPath) Then Return False
            End If

            Dim rdfNamespace As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
            Dim xmpNamespace As XNamespace = "http://ns.adobe.com/xap/1.0/"
            Dim dcNamespace As XNamespace = "http://purl.org/dc/elements/1.1/"
            Dim safeRating = Math.Max(0, Math.Min(5, rating.GetValueOrDefault())).ToString(CultureInfo.InvariantCulture)

            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    If doc Is Nothing Then Return False
                    Dim description = GetOrCreateSidecarDescription(doc)
                    If description Is Nothing Then Return False

                    description.SetAttributeValue(XNamespace.Xmlns + "xmp", xmpNamespace.NamespaceName)
                    ' Eine 0 nur dort, wo schon eine Bewertung stand, die sie zuruecknimmt. Ohne Sterne im
                    ' Katalog (oft nur: noch nicht eingelesen) bekaeme eine neue Beistelldatei sonst eine
                    ' 0, die fuer andere Programme den Sternen der Bilddatei widerspricht.
                    Dim descriptions = SidecarDescriptions(doc)
                    Dim hadRating = descriptions.Attributes(xmpNamespace + "Rating").Any() OrElse
                                    descriptions.Elements(xmpNamespace + "Rating").Any()
                    ' Eine Bewertung -1 ist die Ablehnung eines anderen Programms. Sie bleibt stehen,
                    ' solange keine Sterne kommen und die Markierung verworfen bleibt (oder der Aufrufer
                    ' sie gar nicht kennt); sonst saehe jenes Programm das Bild nach dem naechsten
                    ' Abgleich nicht mehr als verworfen.
                    Dim keepsReject = safeRating = "0" AndAlso XmpSidecarService.CarriesRejectRating(doc) AndAlso
                                      (Not pickState.HasValue OrElse LibraryService.NormalizePickState(pickState.Value) = -1)
                    If rating.HasValue AndAlso Not keepsReject AndAlso (safeRating <> "0" OrElse hadRating) Then
                        CatalogMetadataService.RemoveEverywhere(descriptions, xmpNamespace + "Rating")
                        description.SetAttributeValue(xmpNamespace + "Rating", safeRating)
                    ElseIf rating.HasValue AndAlso keepsReject Then
                        CatalogMetadataService.KeepOnlyRejectRating(descriptions)
                    End If

                    CatalogMetadataService.ApplyLabel(descriptions, description, colorLabelWord, labelScope)

                    If pickState.HasValue Then
                        Dim xmpDmNamespace As XNamespace = "http://ns.adobe.com/xmp/1.0/DynamicMedia/"
                        ' Beide Felder der Markierung: xmpDM:good (True/False) und xmpDM:pick (1/-1),
                        ' das zweite liest und schreibt das Referenzprogramm.
                        For Each name In {xmpDmNamespace + "good", xmpDmNamespace + "pick"}
                            CatalogMetadataService.RemoveEverywhere(descriptions, name)
                        Next
                        Select Case LibraryService.NormalizePickState(pickState.Value)
                            Case 1
                                description.SetAttributeValue(XNamespace.Xmlns + "xmpDM", xmpDmNamespace.NamespaceName)
                                description.SetAttributeValue(xmpDmNamespace + "good", "True")
                                description.SetAttributeValue(xmpDmNamespace + "pick", "1")
                            Case -1
                                description.SetAttributeValue(XNamespace.Xmlns + "xmpDM", xmpDmNamespace.NamespaceName)
                                description.SetAttributeValue(xmpDmNamespace + "good", "False")
                                description.SetAttributeValue(xmpDmNamespace + "pick", "-1")
                        End Select
                    End If

                    Dim hadPathField = KeywordXmpFields.HasPathField(descriptions)
                    Dim internalWords = KeywordXmpFields.ReadWords(descriptions, KeywordXmpFields.SidecarReadFields).InternalSubjects
                    If removedKeywords IsNot Nothing Then
                        KeywordXmpFields.RemoveWords(descriptions, removedKeywords.Except(If(keywords, Enumerable.Empty(Of String)()), StringComparer.OrdinalIgnoreCase))
                    End If
                    If formerKeywords IsNot Nothing Then
                        KeywordXmpFields.RemoveWrittenPaths(descriptions, formerKeywords.Except(If(keywords, Enumerable.Empty(Of String)()), StringComparer.OrdinalIgnoreCase))
                    End If

                    ' dc:subject als rdf:Bag neu aufbauen; leere Liste entfernt es. Aus ALLEN Knoten, auch als
                    ' Attribut: ein Rest in einem anderen Knoten braechte entfernte Woerter zurueck.
                    CatalogMetadataService.RemoveEverywhere(descriptions, dcNamespace + "subject")
                    Dim tagList = If(keywords, Enumerable.Empty(Of String)()).
                        Select(Function(k) If(k, "").Trim()).Where(Function(k) k.Length > 0).
                        Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    Dim ownList = If(ownKeywords, tagList)
                    tagList = tagList.Concat(internalWords).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    If tagList.Count > 0 Then
                        description.SetAttributeValue(XNamespace.Xmlns + "dc", dcNamespace.NamespaceName)
                        Dim bag = New XElement(rdfNamespace + "Bag")
                        For Each tag In tagList
                            bag.Add(New XElement(rdfNamespace + "li", tag))
                        Next
                        description.Add(New XElement(dcNamespace + "subject", bag))
                    End If
                    KeywordXmpFields.WritePaths(descriptions, description, ownList, hadPathField)

                    Return WriteXmpSidecarAtomic(sidecarPath, doc)
                End SyncLock
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Den Urheberrechtshinweis in eine XMP-Beistelldatei - derselbe Weg wie bei den
        ''' Koordinaten, fuer alles, was keine JPEG-Datei ist.
        '''
        ''' Geschrieben wird `dc:rights`, und zwar als SPRACHALTERNATIVE (`rdf:Alt` mit einem
        ''' `rdf:li xml:lang="x-default"`) und NICHT als Attribut. Der Aufbau verlangt das fuer
        ''' dieses Feld: es ist ein Lang-Alt-Wert, und die Kurzform als Attribut lesen etliche
        ''' Programme gar nicht erst. Vorhandene fremde Knoten bleiben unangetastet.</summary>
        ''' <returns>Der Pfad der geschriebenen Datei, oder "" wenn nichts geschrieben wurde.</returns>
        Public Shared Function WriteXmpCopyrightSidecar(imagePath As String, copyrightText As String,
                                                        createIfMissing As Boolean) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return ""
            Dim text = If(copyrightText, "").Trim()
            If text.Length = 0 Then Return ""

            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                If Not createIfMissing Then Return ""
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
                If String.IsNullOrWhiteSpace(sidecarPath) Then Return ""
            End If

            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    If doc Is Nothing Then Return ""
                    Dim description = GetOrCreateSidecarDescription(doc)
                    If description Is Nothing Then Return ""

                    SetXmpRights(description, text)

                    If Not WriteXmpSidecarAtomic(sidecarPath, doc) Then Return ""
                    Return sidecarPath
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.WriteXmpCopyrightSidecar", ex)
                Return ""
            End Try
        End Function

        ''' <summary>Setzt <c>dc:rights</c> an einem Description-Knoten, wie bei
        ''' <see cref="WriteXmpCopyrightSidecar"/> beschrieben.</summary>
        Friend Shared Sub SetXmpRights(description As XElement, text As String)
            Dim rdfNamespace As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
            Dim dcNamespace As XNamespace = "http://purl.org/dc/elements/1.1/"
            description.SetAttributeValue(XNamespace.Xmlns + "dc", dcNamespace.NamespaceName)
            ' Beide Schreibweisen des alten Wertes weg, bevor der neue kommt: als Element UND
            ' als Attribut. Bliebe eines davon stehen, laese ein Programm je nach Vorliebe den
            ' alten Hinweis - derselbe Fehler, den es bei den Koordinaten schon gab.
            description.SetAttributeValue(dcNamespace + "rights", Nothing)
            For Each stale In description.Elements(dcNamespace + "rights").ToList()
                stale.Remove()
            Next
            description.Add(New XElement(dcNamespace + "rights",
                                         New XElement(rdfNamespace + "Alt",
                                                      New XElement(rdfNamespace + "li",
                                                                   New XAttribute(XNamespace.Xml + "lang", "x-default"),
                                                                   text))))
        End Sub

        ''' <summary>Schreibt die Aufnahmezeit in ein XMP-Sidecar. RAW-Dateien bleiben dabei stets
        ''' unveraendert; bei JPEG synchronisiert der Aufrufer nur ein bereits vorhandenes Sidecar.</summary>
        Public Shared Function WriteXmpCaptureDateSidecar(imagePath As String, capturedAt As DateTime,
                                                          createIfMissing As Boolean) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return ""
            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                If Not createIfMissing Then Return ""
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
            End If
            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    Dim description = GetOrCreateSidecarDescription(doc)
                    If description Is Nothing Then Return ""
                    Dim exifNs As XNamespace = "http://ns.adobe.com/exif/1.0/"
                    Dim xmpNs As XNamespace = "http://ns.adobe.com/xap/1.0/"
                    Dim iso = capturedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
                    description.SetAttributeValue(XNamespace.Xmlns + "exif", exifNs.NamespaceName)
                    description.SetAttributeValue(XNamespace.Xmlns + "xmp", xmpNs.NamespaceName)
                    description.SetAttributeValue(exifNs + "DateTimeOriginal", iso)
                    description.SetAttributeValue(exifNs + "DateTimeDigitized", iso)
                    description.SetAttributeValue(xmpNs + "CreateDate", iso)
                    ' "Geaendert am" traegt DENSELBEN Wert. Wer eine falsch gestellte Kamerauhr
                    ' nachzieht, will das Bild danach an einer Stelle in der Zeit haben, nicht an zwei -
                    ' und die Galerie kann nach beiden sortieren.
                    description.SetAttributeValue(xmpNs + "ModifyDate", iso)
                    If Not WriteXmpSidecarAtomic(sidecarPath, doc) Then Return ""
                    Return sidecarPath
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.WriteXmpCaptureDateSidecar", ex)
                Return ""
            End Try
        End Function

        ''' <summary>Liest den Urheberrechtshinweis aus einer vorhandenen Beistelldatei. Leer, wenn
        ''' keine da ist oder keiner darin steht.
        '''
        ''' BEIDE Schreibweisen werden gelesen: die Sprachalternative (`rdf:Alt` mit `rdf:li`), die
        ''' wir selbst schreiben, UND die Kurzform als Attribut, die andere Programme benutzen. Wer
        ''' nur eine davon liest, findet den Hinweis fremder Dateien nicht.</summary>
        Public Shared Function ReadXmpCopyrightSidecar(imagePath As String) As String
            ' NICHT "overrides" nennen: das ist ein VB-Schluesselwort und der Bauvorgang bricht ab.
            Dim fromSidecar = ReadSidecarOverrides(imagePath)
            Return If(fromSidecar Is Nothing, "", fromSidecar.Copyright)
        End Function

        ''' <summary>Titel, Beschreibung und die uebrigen beschreibenden Felder aus der
        ''' Beistelldatei, ueber denselben Zwischenspeicher wie Hinweis und Zeiten. Immer eine
        ''' eigene Kopie: der Aufrufer ergaenzt sie um die eingebetteten Werte.</summary>
        Public Shared Function ReadSidecarDescription(imagePath As String) As ImageDescription
            Dim result As New ImageDescription()
            Dim fromSidecar = ReadSidecarOverrides(imagePath)
            If fromSidecar Is Nothing OrElse fromSidecar.Description Is Nothing Then Return result
            For Each field In ImageDescription.AllFields
                result.SetValue(field, fromSidecar.Description.GetValue(field))
                result.SetCleared(field, fromSidecar.Description.IsCleared(field))
            Next
            Return result
        End Function

        ''' <summary>Titel, Beschreibung und die uebrigen beschreibenden Felder in eine
        ''' XMP-Beistelldatei. Ein leerer Wert entfernt das Feld; fremde Knoten bleiben unangetastet.
        ''' Wie die Felder im XMP stehen, steht an EINER Stelle: ImageDescriptionService.ApplyToXmp,
        ''' denselben Weg nimmt das XMP in der Bilddatei.</summary>
        ''' <returns>Der Pfad der geschriebenen Datei, oder "" wenn nichts geschrieben wurde.</returns>
        Public Shared Function WriteXmpDescriptionSidecar(imagePath As String,
                                                          changes As IReadOnlyDictionary(Of ImageDescriptionField, String),
                                                          createIfMissing As Boolean) As String
            If String.IsNullOrWhiteSpace(imagePath) OrElse changes Is Nothing OrElse changes.Count = 0 Then Return ""
            Return EditXmpSidecar(imagePath, createIfMissing,
                                  Function(descriptions, target) ImageDescriptionService.ApplyToXmp(descriptions, target, changes))
        End Function

        ''' <summary>Der allgemeine Schreibweg fuer eine XMP-Beistelldatei: vorhandene Datei lesen
        ''' (oder ein leeres Geruest, wenn <paramref name="createIfMissing"/>), die Aenderung an den
        ''' rdf:Description-Knoten vornehmen, atomar zurueckschreiben. Fremde Knoten bleiben
        ''' unangetastet. Die Aenderung bekommt ALLE Description-Knoten und den, in den neue Werte
        ''' gehoeren.
        '''
        ''' Meldet die Aenderung "nichts geaendert" (False), wird nichts geschrieben und der Pfad
        ''' trotzdem zurueckgegeben: es gab nichts zu tun, und das ist kein Fehler.</summary>
        ''' <param name="written">Bekommt den Stand davor und danach, fuer <see cref="RevertXmpSidecar"/>.</param>
        ''' <returns>Der Pfad der Beistelldatei, oder "" wenn nichts geschrieben werden konnte oder
        ''' keine da ist und keine angelegt werden soll.</returns>
        Friend Shared Function EditXmpSidecar(imagePath As String, createIfMissing As Boolean,
                                              edit As Func(Of IEnumerable(Of XElement), XElement, Boolean),
                                              Optional written As SidecarEdit = Nothing) As String
            If String.IsNullOrWhiteSpace(imagePath) OrElse edit Is Nothing Then Return ""

            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            Dim existed = Not String.IsNullOrEmpty(sidecarPath)
            If Not existed Then
                If Not createIfMissing Then Return ""
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
                If String.IsNullOrWhiteSpace(sidecarPath) Then Return ""
            End If

            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    If doc Is Nothing Then Return ""
                    Dim target = GetOrCreateSidecarDescription(doc)
                    If target Is Nothing Then Return ""
                    Dim rdfNamespace As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
                    Dim changed = edit(doc.Descendants(rdfNamespace + "Description").ToList(), target)
                    ' Eine vorhandene Datei, an der sich nichts aendert, bleibt Byte fuer Byte liegen;
                    ' eine neue wird nur angelegt, wenn wirklich etwas hineinkommt.
                    If Not changed Then Return If(existed, sidecarPath, "")
                    If Not WriteXmpSidecarAtomic(sidecarPath, doc, written) Then Return ""
                    Return sidecarPath
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.EditXmpSidecar", ex)
                Return ""
            End Try
        End Function

        ''' <summary>Alles, was die Beistelldatei ueber die Bilddatei stellt, in EINEM Zug gelesen:
        ''' Hinweis und Zeiten. Ein zweiter Weg fuer jedes Feld hiesse, dieselbe Datei mehrfach zu
        ''' zergliedern - und zwei Zwischenspeicher, die auseinanderlaufen koennen.</summary>
        Private Shared Function ReadSidecarOverrides(imagePath As String) As SidecarOverrideEntry
            If String.IsNullOrWhiteSpace(imagePath) Then Return Nothing
            Dim epoch = MovedPaths.Epoch
            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                ' Keine Beistelldatei mehr da - ein gemerkter Wert waere ab jetzt falsch.
                Dim removed As SidecarOverrideEntry = Nothing
                _sidecarOverrideCache.TryRemove(imagePath, removed)
                Return Nothing
            End If

            Dim info As IO.FileInfo
            Try
                info = New IO.FileInfo(sidecarPath)
                If Not info.Exists Then Return Nothing
            Catch
                Return Nothing
            End Try

            Dim cached As SidecarOverrideEntry = Nothing
            If _sidecarOverrideCache.TryGetValue(imagePath, cached) AndAlso
               cached IsNot Nothing AndAlso
               String.Equals(cached.SidecarPath, sidecarPath, StringComparison.Ordinal) AndAlso
               cached.LastWriteUtc = info.LastWriteTimeUtc AndAlso
               cached.Size = info.Length AndAlso
               Not MovedPaths.InvolvedSince(imagePath, cached.Epoch) Then
                Return cached
            End If

            Dim parsed = ParseSidecarOverrides(sidecarPath)
            parsed.SidecarPath = sidecarPath
            parsed.Epoch = epoch
            parsed.LastWriteUtc = info.LastWriteTimeUtc
            parsed.Size = info.Length
            _sidecarOverrideCache(imagePath) = parsed
            Return parsed
        End Function

        ''' <summary>Das eigentliche Zergliedern. Getrennt, damit der Zwischenspeicher darueber die
        ''' einzige Stelle ist, die entscheidet, WANN gelesen wird.</summary>
        Private Shared Function ParseSidecarOverrides(sidecarPath As String) As SidecarOverrideEntry
            Dim result As New SidecarOverrideEntry()
            Dim dcNamespace As XNamespace = "http://purl.org/dc/elements/1.1/"
            Dim exifNamespace As XNamespace = "http://ns.adobe.com/exif/1.0/"
            Dim xmpNamespace As XNamespace = "http://ns.adobe.com/xap/1.0/"
            Dim photoshopNamespace As XNamespace = "http://ns.adobe.com/photoshop/1.0/"
            Try
                Dim doc = XDocument.Load(sidecarPath)
                Dim descriptions = doc.Descendants().Where(Function(e) e.Name.LocalName = "Description").ToList()
                result.Description = ImageDescriptionService.FromXmpDescriptions(descriptions)
                For Each description In descriptions
                    If String.IsNullOrEmpty(result.Copyright) Then
                        result.Copyright = ReadSidecarCopyright(description, dcNamespace)
                    End If
                    ' Reihenfolge nach Aussagekraft: DateTimeOriginal ist die Aufnahmezeit, CreateDate
                    ' meint dasselbe und steht in aelteren Dateien allein da, photoshop:DateCreated ist
                    ' die IPTC-Entsprechung. Der erste belegte Wert gewinnt.
                    If String.IsNullOrEmpty(result.CaptureDate) Then
                        Dim captured = FirstSidecarDate(description,
                                                        exifNamespace + "DateTimeOriginal",
                                                        xmpNamespace + "CreateDate",
                                                        photoshopNamespace + "DateCreated")
                        result.CaptureDate = captured.Clock
                        result.CaptureOffset = captured.Offset
                    End If
                    If String.IsNullOrEmpty(result.ModifyDate) Then
                        result.ModifyDate = FirstSidecarDate(description, xmpNamespace + "ModifyDate").Clock
                    End If
                    ReadSidecarPlaceFields(description, exifNamespace, result)
                Next
                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.ReadSidecarOverrides", ex)
                Return result
            End Try
        End Function

        ''' <summary>Koordinate, Hoehe und der Vermerk des geloeschten Orts aus EINEM rdf:Description. Die erste
        ''' vollstaendige Koordinate gewinnt; 0/0 ist keine, wie im Bild.</summary>
        Private Shared Sub ReadSidecarPlaceFields(description As XElement, exifNamespace As XNamespace, result As SidecarOverrideEntry)
            If String.Equals(ReadSidecarValue(description, PlaceRemovedName), "True", StringComparison.OrdinalIgnoreCase) Then result.PlaceRemoved = True
            If result.Latitude.HasValue Then Return
            Dim latitude = XmpSidecarService.ParseCoordinate(ReadSidecarValue(description, exifNamespace + "GPSLatitude"))
            Dim longitude = XmpSidecarService.ParseCoordinate(ReadSidecarValue(description, exifNamespace + "GPSLongitude"))
            If Not latitude.HasValue OrElse Not longitude.HasValue OrElse Not IsUsableCoordinate(latitude.Value, longitude.Value) Then Return
            result.Latitude = latitude
            result.Longitude = longitude
            Dim altitude = ParseXmpRational(ReadSidecarValue(description, exifNamespace + "GPSAltitude"))
            If altitude.HasValue AndAlso ReadSidecarValue(description, exifNamespace + "GPSAltitudeRef") = "1" Then altitude = -altitude.Value
            result.Altitude = altitude
        End Sub

        ''' <summary>Eine XMP-Zahl als Bruch ("12345/100") oder Dezimalzahl; Nothing, wenn sie keine ist.</summary>
        Private Shared Function ParseXmpRational(text As String) As Double?
            Dim parts = If(text, "").Split("/"c)
            Dim numerator, denominator As Double
            If parts.Length > 2 OrElse Not Double.TryParse(parts(0), NumberStyles.Float, CultureInfo.InvariantCulture, numerator) Then Return Nothing
            denominator = 1.0
            If parts.Length = 2 AndAlso Not Double.TryParse(parts(1), NumberStyles.Float, CultureInfo.InvariantCulture, denominator) Then Return Nothing
            Dim value = numerator / denominator
            Return If(Double.IsFinite(value), CType(value, Double?), Nothing)
        End Function

        ''' <summary>Der Hinweis aus EINEM rdf:Description - als Sprachalternative wie als Attribut.</summary>
        Private Shared Function ReadSidecarCopyright(description As XElement, dcNamespace As XNamespace) As String
            Dim element = description.Elements(dcNamespace + "rights").FirstOrDefault()
            If element IsNot Nothing Then
                ' Bevorzugt x-default, sonst der erste Eintrag - eine Sprachalternative ohne
                ' x-default ist selten, aber sie ist erlaubt.
                Dim items = element.Descendants().Where(Function(e) e.Name.LocalName = "li").ToList()
                Dim chosen = items.FirstOrDefault(Function(e) e.Attributes().Any(
                                Function(a) a.Name.LocalName = "lang" AndAlso a.Value = "x-default"))
                If chosen Is Nothing Then chosen = items.FirstOrDefault()
                Dim text = If(chosen IsNot Nothing, chosen.Value, element.Value)
                If Not String.IsNullOrWhiteSpace(text) Then Return text.Trim()
            End If
            Dim attribute = description.Attribute(dcNamespace + "rights")
            If attribute IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(attribute.Value) Then
                Return attribute.Value.Trim()
            End If
            Return ""
        End Function

        ''' <summary>Die erste lesbare Zeit aus den genannten Feldern, im EXIF-Rohformat.</summary>
        Private Shared Function FirstSidecarDate(description As XElement, ParamArray names As XName()) As (Clock As String, Offset As String)
            For Each name In names
                Dim parsed = ParseXmpClock(ReadSidecarValue(description, name))
                If parsed.Clock.HasValue Then Return (parsed.Clock.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture), parsed.Offset)
            Next
            Return ("", "")
        End Function

        ''' <summary>Attribut ODER Kindelement - derselbe Wert steht je nach Erzeuger in der einen oder
        ''' der anderen Form; wer nur eine liest, verliert die halbe Welt (wie in XmpSidecarService).</summary>
        Private Shared Function ReadSidecarValue(description As XElement, name As XName) As String
            Dim attribute = description.Attribute(name)
            If attribute IsNot Nothing Then Return attribute.Value.Trim()
            Dim child = description.Element(name)
            If child Is Nothing Then Return ""
            Dim item = child.Descendants().FirstOrDefault(Function(e) e.Name.LocalName = "li")
            Return If(item IsNot Nothing, item.Value.Trim(), child.Value.Trim())
        End Function

        Private Shared ReadOnly XmpZonePattern As New Regex("(Z|[+-]\d{2}:?\d{2})$", RegexOptions.CultureInvariant)

        ''' <summary>Eine XMP-Zeit als UHRZEIT VOR ORT und ihre Zone getrennt.
        '''
        ''' Das Schema laesst die Zone weg, wo die Kamera keine kennt, und genau so schreibt FerrumPix
        ''' sie auch; Konverter und Telefone schreiben sie dazu ("2019-07-04T21:03:47+02:00").
        ''' Gespeichert, sortiert und gesucht wird die Uhrzeit, wie sie in der Kamera stand: die
        ''' EXIF-Felder daneben tragen sie ebenso, und zwei Zeiten derselben Datei liefen sonst um die
        ''' Zone auseinander. Die Zone kommt getrennt zurueck ("+02:00", "Z" als "+00:00", leer ohne)
        ''' und dient nur der Anzeige (ToDisplayTime). Zugelassen sind auch die Kurzformen ("2019",
        ''' "2019-07", "2019-07-14"); eine Zone gibt es nur hinter einer Uhrzeit.</summary>
        Public Shared Function ParseXmpClock(raw As String) As (Clock As DateTime?, Offset As String)
            If String.IsNullOrWhiteSpace(raw) Then Return (Nothing, "")
            Dim text = raw.Trim()
            Dim offset = ""
            If text.Contains("T"c) Then
                Dim zone = XmpZonePattern.Match(text)
                If zone.Success Then
                    offset = NormalizeOffset(zone.Value)
                    text = text.Substring(0, zone.Index)
                End If
            End If
            Dim plain As DateTime
            If DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, plain) Then Return (plain, offset)
            Return (Nothing, "")
        End Function

        ''' <summary>Eine Zone in der einen Schreibweise "+hh:mm"; leer bei allem, was keine ist oder
        ''' ausserhalb von -12:00 bis +14:00 liegt. "Z" ist "+00:00", "+0200" wird "+02:00".</summary>
        Public Shared Function NormalizeOffset(raw As String) As String
            If String.IsNullOrWhiteSpace(raw) Then Return ""
            Dim text = raw.Trim()
            If String.Equals(text, "Z", StringComparison.OrdinalIgnoreCase) Then Return "+00:00"
            Dim m = Regex.Match(text, "^([+-])(\d{2}):?(\d{2})$")
            If Not m.Success Then Return ""
            Dim hours = Integer.Parse(m.Groups(2).Value, CultureInfo.InvariantCulture)
            Dim minutes = Integer.Parse(m.Groups(3).Value, CultureInfo.InvariantCulture)
            If minutes > 59 Then Return ""
            Dim total = (hours * 60 + minutes) * If(m.Groups(1).Value = "-", -1, 1)
            If total < -12 * 60 OrElse total > 14 * 60 Then Return ""
            Return $"{m.Groups(1).Value}{hours:00}:{minutes:00}"
        End Function

        ''' <summary>Die Aufnahmezeit fuer die Anzeige, im EXIF-Rohformat. Gespeichert ist die Uhrzeit
        ''' vor Ort; ist ihre Zone bekannt und die Einstellung "in meiner Zeitzone"
        ''' (AppSettings.ShowCaptureTimeInLocalZone) an, kommt die Zeit in der Zone dieses Rechners
        ''' zurueck, sonst die Uhrzeit, wie sie ist. Umgerechnet wird mit der Regel, die am
        ''' Aufnahmetag galt: ein Sommerfoto mit +02:00 zeigt in Berlin auch im Winter seine Uhrzeit.
        ''' Wer in derselben Zone fotografiert und betrachtet, sieht also keinen Unterschied.</summary>
        Public Shared Function ToDisplayTime(raw As String, offset As String) As String
            If String.IsNullOrWhiteSpace(raw) OrElse String.IsNullOrWhiteSpace(offset) Then Return If(raw, "")
            If Not ShowCaptureTimeInLocalZone Then Return raw
            Dim clock = ParseExifDateTime(raw)
            If Not clock.HasValue Then Return raw
            Dim converted = ToLocalZone(clock.Value, offset)
            Return If(converted.HasValue, converted.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture), raw)
        End Function

        ''' <summary>Wie <see cref="ToDisplayTime"/>, fuer eine schon gelesene Zeit (Kacheln, Vergleich).</summary>
        Public Shared Function ToDisplayTime(clock As DateTime, offset As String) As DateTime
            If String.IsNullOrWhiteSpace(offset) OrElse Not ShowCaptureTimeInLocalZone Then Return clock
            Return If(ToLocalZone(clock, offset), clock)
        End Function

        ''' <summary>Eine Uhrzeit mit Zone in der Zone dieses Rechners; Nothing, wenn die Zone keine ist
        ''' oder das Ergebnis ausserhalb des darstellbaren Bereichs laege.</summary>
        Public Shared Function ToLocalZone(clock As DateTime, offset As String) As DateTime?
            Dim normalized = NormalizeOffset(offset)
            If normalized.Length = 0 Then Return Nothing
            Dim minutes = CInt(normalized.Substring(1, 2)) * 60 + CInt(normalized.Substring(4, 2))
            If normalized(0) = "-"c Then minutes = -minutes
            Try
                Dim moment = New DateTimeOffset(DateTime.SpecifyKind(clock, DateTimeKind.Unspecified), TimeSpan.FromMinutes(minutes))
                Return moment.ToLocalTime().DateTime
            Catch ex As ArgumentOutOfRangeException
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Einstellung "Aufnahmezeit in meiner Zeitzone anzeigen"; an, wenn sie sich nicht
        ''' lesen laesst.</summary>
        Private Shared ReadOnly Property ShowCaptureTimeInLocalZone As Boolean
            Get
                Try
                    Return AppSettingsService.Load().ShowCaptureTimeInLocalZone
                Catch
                    Return True
                End Try
            End Get
        End Property

        ''' <summary>Nimmt den Urheberrechtshinweis aus einer vorhandenen Beistelldatei - als
        ''' Element wie als Attribut. Eine NEUE Datei wird dafuer nie angelegt.</summary>
        ''' <returns>True, wenn wirklich etwas entfernt wurde.</returns>
        Public Shared Function RemoveXmpCopyrightSidecar(imagePath As String) As Boolean
            If String.IsNullOrWhiteSpace(imagePath) Then Return False
            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then Return False

            Dim dcNamespace As XNamespace = "http://purl.org/dc/elements/1.1/"
            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    If doc Is Nothing Then Return False

                    Dim removed = False
                    For Each description In doc.Descendants().Where(Function(e) e.Name.LocalName = "Description").ToList()
                        If description.Attribute(dcNamespace + "rights") IsNot Nothing Then
                            description.SetAttributeValue(dcNamespace + "rights", Nothing)
                            removed = True
                        End If
                        For Each child In description.Elements(dcNamespace + "rights").ToList()
                            child.Remove()
                            removed = True
                        Next
                    Next
                    If Not removed Then Return False
                    Return WriteXmpSidecarAtomic(sidecarPath, doc)
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.RemoveXmpCopyrightSidecar", ex)
                Return False
            End Try
        End Function

        ''' <summary>Koordinaten in eine XMP-Beistelldatei - der Weg fuer alles, was keine JPEG-Datei
        ''' ist. An eine RAW-Datei gehen wir nicht heran, und ein PSD oder HEIC waere ein eigener
        ''' Schreiber; die Beistelldatei erreicht dagegen jedes Format und wird von den verbreiteten
        ''' Verwaltungsprogrammen gelesen.
        '''
        ''' Geschrieben wird das exif-Schema, also dieselben Feldnamen wie im Bild, nur in XML-Form.
        ''' Vorhandene fremde Knoten bleiben unangetastet. Ohne Hoehenangabe werden die beiden
        ''' Hoehenfelder ENTFERNT statt auf null gesetzt - eine alte Hoehe zu einer neuen Koordinate
        ''' waere schlechter als keine.</summary>
        ''' <returns>Der Pfad der geschriebenen Datei, oder "" wenn nichts geschrieben wurde.</returns>
        Public Shared Function WriteXmpGpsSidecar(imagePath As String, latitude As Double, longitude As Double,
                                                  altitudeMeters As Double?, createIfMissing As Boolean) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return ""

            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                If Not createIfMissing Then Return ""
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
                If String.IsNullOrWhiteSpace(sidecarPath) Then Return ""
            End If

            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    If doc Is Nothing Then Return ""
                    Dim description = GetOrCreateSidecarDescription(doc)
                    If description Is Nothing Then Return ""

                    SetXmpCoordinates(description, latitude, longitude, altitudeMeters)
                    CatalogMetadataService.RemoveEverywhere(SidecarDescriptions(doc), PlaceRemovedName)

                    If Not WriteXmpSidecarAtomic(sidecarPath, doc) Then Return ""
                    Return sidecarPath
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.WriteXmpGpsSidecar", ex)
                Return ""
            End Try
        End Function

        ''' <summary>Setzt die Koordinate an einem Description-Knoten, wie bei
        ''' <see cref="WriteXmpGpsSidecar"/> beschrieben.</summary>
        Friend Shared Sub SetXmpCoordinates(description As XElement, latitude As Double, longitude As Double,
                                            altitudeMeters As Double?)
            Dim exifNamespace As XNamespace = "http://ns.adobe.com/exif/1.0/"
            description.SetAttributeValue(XNamespace.Xmlns + "exif", exifNamespace.NamespaceName)
            description.SetAttributeValue(exifNamespace + "GPSVersionID", "2.3.0.0")
            description.SetAttributeValue(exifNamespace + "GPSLatitude", FormatXmpCoordinate(latitude, "N", "S"))
            description.SetAttributeValue(exifNamespace + "GPSLongitude", FormatXmpCoordinate(longitude, "E", "W"))
            description.SetAttributeValue(exifNamespace + "GPSMapDatum", "WGS-84")

            If altitudeMeters.HasValue AndAlso Not Double.IsNaN(altitudeMeters.Value) AndAlso
               Not Double.IsInfinity(altitudeMeters.Value) Then
                ' Unter dem Meeresspiegel sagt das Vorzeichenfeld, der Betrag bleibt positiv.
                Dim centimeters = CLng(Math.Round(Math.Abs(altitudeMeters.Value) * 100.0))
                description.SetAttributeValue(exifNamespace + "GPSAltitudeRef", If(altitudeMeters.Value < 0.0, "1", "0"))
                description.SetAttributeValue(exifNamespace + "GPSAltitude",
                                              centimeters.ToString(CultureInfo.InvariantCulture) & "/100")
            Else
                description.SetAttributeValue(exifNamespace + "GPSAltitudeRef", Nothing)
                description.SetAttributeValue(exifNamespace + "GPSAltitude", Nothing)
            End If

            ' Dieselben Felder koennen als KINDELEMENT dastehen (so schreibt exiftool). Blieben
            ' sie stehen, laese ein Programm je nach Vorliebe den alten Wert.
            For Each name In {"GPSVersionID", "GPSLatitude", "GPSLongitude", "GPSMapDatum", "GPSAltitude", "GPSAltitudeRef"}
                For Each stale In description.Elements(exifNamespace + name).ToList()
                    stale.Remove()
                Next
            Next
        End Sub

        ''' <summary>Der Vermerk "der Aufnahmeort ist geloescht" in der XMP-Beistelldatei, fuer Bilder, in die
        ''' FerrumPix nicht schreibt: ihre Koordinate steht weiter in der Datei und kaeme beim naechsten
        ''' Einlesen zurueck. Ein eigenes Feld wie bei den geleerten Textfeldern (ImageDescriptionService),
        ''' weil eine fehlende Koordinate nichts sagt: sie fehlt auch, wenn nie jemand den Ort angefasst hat.</summary>
        Private Shared ReadOnly PlaceRemovedName As XName =
            XName.Get("PlaceRemoved", "https://github.com/Bitpainter75/FerrumPix/ns/place/1.0")

        ''' <summary>Setzt den Vermerk <see cref="PlaceRemovedName"/>.</summary>
        ''' <returns>True, wenn er noch nicht dastand.</returns>
        Friend Shared Function NotePlaceRemoved(descriptions As IEnumerable(Of XElement), target As XElement) As Boolean
            If descriptions.Any(Function(d) String.Equals(ReadSidecarValue(d, PlaceRemovedName), "True", StringComparison.OrdinalIgnoreCase)) Then Return False
            If target.GetPrefixOfNamespace(PlaceRemovedName.Namespace) Is Nothing Then
                target.SetAttributeValue(XNamespace.Xmlns + "ferrumpixPlace", PlaceRemovedName.NamespaceName)
            End If
            target.SetAttributeValue(PlaceRemovedName, "True")
            Return True
        End Function

        ''' <summary>Nimmt die Koordinate aus der Beistelldatei - als Attribut wie als Kindelement. Traegt ein
        ''' Bild, in das FerrumPix nicht schreibt, selbst noch einen Ort, kommt der Vermerk
        ''' <see cref="PlaceRemovedName"/> dazu, und nur dafuer entsteht auch eine neue Beistelldatei. Neben
        ''' JPEG, PNG und WebP gehen auch die Ortsnamen heraus, wie aus der Datei selbst.</summary>
        ''' <returns>True, wenn wirklich etwas entfernt oder vermerkt wurde.</returns>
        Public Shared Function RemoveXmpGpsSidecar(imagePath As String) As Boolean
            If String.IsNullOrWhiteSpace(imagePath) Then Return False
            Dim imageKeepsPlace = Not ImageDescriptionService.CanWriteIntoFile(imagePath) AndAlso HasPlaceWithoutSidecar(imagePath)
            Dim sidecarPath = XmpSidecarService.FindSidecar(imagePath)
            If String.IsNullOrEmpty(sidecarPath) Then
                If Not imageKeepsPlace Then Return False
                sidecarPath = XmpSidecarService.SidecarPathToCreate(imagePath)
            End If

            Dim exifNamespace As XNamespace = "http://ns.adobe.com/exif/1.0/"
            Dim names = {"GPSVersionID", "GPSLatitude", "GPSLongitude", "GPSMapDatum",
                         "GPSAltitude", "GPSAltitudeRef", "GPSTimeStamp", "GPSDateStamp"}
            Try
                SyncLock _sidecarWriteLock
                    Dim doc = OpenOrCreateSidecarDocument(sidecarPath)
                    Dim removed = False
                    For Each description In doc.Descendants().Where(Function(e) e.Name.LocalName = "Description").ToList()
                        For Each name In names
                            If description.Attribute(exifNamespace + name) IsNot Nothing Then
                                description.SetAttributeValue(exifNamespace + name, Nothing)
                                removed = True
                            End If
                            For Each child In description.Elements(exifNamespace + name).ToList()
                                child.Remove()
                                removed = True
                            Next
                        Next
                    Next
                    If ImageDescriptionService.CanWriteIntoFile(imagePath) Then
                        removed = CatalogMetadataService.RemoveFromXmp(SidecarDescriptions(doc), MetadataRemovalFields.Place) OrElse removed
                    End If
                    If imageKeepsPlace Then
                        Dim target = GetOrCreateSidecarDescription(doc)
                        If target Is Nothing Then Throw New IOException("Beistelldatei ohne Inhalt")
                        removed = NotePlaceRemoved(SidecarDescriptions(doc), target) OrElse removed
                    End If

                    If Not removed Then Return False
                    If Not WriteXmpSidecarAtomic(sidecarPath, doc) Then Throw New IOException("Beistelldatei nicht geschrieben")
                    Return True
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.RemoveXmpGpsSidecar", ex)
                Throw
            End Try
        End Function

        ''' <summary>Eine Koordinate in der Schreibweise des XMP-Schemas: Grad, Komma, Minuten mit
        ''' Nachkommastellen, dahinter die Himmelsrichtung ("51,30.1234N"). Das Schema kennt kein
        ''' Vorzeichen - die Richtung steckt allein im Buchstaben.</summary>
        Public Shared Function FormatXmpCoordinate(value As Double, positiveRef As String, negativeRef As String) As String
            Dim reference = If(value >= 0.0, positiveRef, negativeRef)
            ' In Minuten runden, bevor Grad und Minuten getrennt werden: sonst kann aus 59,99999
            ' Minuten eine 60 werden, und ein Uebertrag auf die Grad traegt niemand nach.
            Dim totalMinutes = Math.Round(Math.Abs(value) * 60.0, 4)
            Dim degrees = CInt(Math.Floor(totalMinutes / 60.0))
            Dim minutes = totalMinutes - degrees * 60.0
            Return degrees.ToString(CultureInfo.InvariantCulture) & "," &
                   minutes.ToString("0.0###", CultureInfo.InvariantCulture) & reference
        End Function

        ''' <summary>Das XMP-Dokument einer Beistelldatei: das vorhandene einlesen, sonst ein leeres
        ''' Geruest. Nothing, wenn eine vorhandene Datei kein lesbares XML ist - die wird dann NICHT
        ''' ueberschrieben, sondern in Ruhe gelassen.
        '''
        ''' Das Dokument traegt den gelesenen Stand als <see cref="SidecarSnapshot"/> mit sich; der
        ''' Schreibschritt ersetzt die Datei nur, wenn sie dann noch genau so dasteht. Gelesen wird
        ''' deshalb EINMAL als Bytes und daraus der Text, nicht zweimal von der Platte.</summary>
        Private Shared Function OpenOrCreateSidecarDocument(sidecarPath As String) As XDocument
            Dim xNamespace As XNamespace = "adobe:ns:meta/"
            Dim rdfNamespace As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
            Dim xmpNamespace As XNamespace = "http://ns.adobe.com/xap/1.0/"

            Dim before = ReadSidecarSnapshot(sidecarPath)
            Dim doc As XDocument
            If before.Bytes IsNot Nothing Then
                ' Wie File.ReadAllText mit UTF-8 als Vorgabe: eine Bytereihenfolge-Marke geht vor.
                Using reader As New System.IO.StreamReader(New System.IO.MemoryStream(before.Bytes), Encoding.UTF8,
                                                           detectEncodingFromByteOrderMarks:=True)
                    doc = XDocument.Parse(reader.ReadToEnd(), LoadOptions.PreserveWhitespace)
                End Using
            Else
                doc = New XDocument(
                    New XDeclaration("1.0", "utf-8", "yes"),
                    New XElement(xNamespace + "xmpmeta",
                        New XAttribute(XNamespace.Xmlns + "x", xNamespace.NamespaceName),
                        New XElement(rdfNamespace + "RDF",
                            New XAttribute(XNamespace.Xmlns + "rdf", rdfNamespace.NamespaceName),
                            New XElement(rdfNamespace + "Description",
                                New XAttribute(XNamespace.Xmlns + "xmp", xmpNamespace.NamespaceName)))))
            End If
            doc.AddAnnotation(before)
            Return doc
        End Function

        ''' <summary>Alle Knoten, aus denen der Leser der Beistelldatei Werte nimmt. Ein Feld darf in jedem
        ''' davon stehen; wer es ersetzt, raeumt deshalb alle, sonst stuende der alte Wert neben dem
        ''' neuen.</summary>
        Private Shared Function SidecarDescriptions(doc As XDocument) As List(Of XElement)
            Dim rdfNamespace As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
            Return doc.Descendants(rdfNamespace + "Description").ToList()
        End Function

        ''' <summary>Der rdf:Description-Knoten, in den die Werte gehoeren; fehlende Ebenen werden
        ''' angelegt. Nothing nur, wenn das Dokument nicht einmal eine Wurzel hat.</summary>
        Private Shared Function GetOrCreateSidecarDescription(doc As XDocument) As XElement
            Dim rdfNamespace As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
            Dim description = doc.Descendants(rdfNamespace + "Description").FirstOrDefault()
            If description IsNot Nothing Then Return description

            Dim rdfRoot = doc.Descendants(rdfNamespace + "RDF").FirstOrDefault()
            If rdfRoot Is Nothing Then
                Dim root = doc.Root
                If root Is Nothing Then Return Nothing
                rdfRoot = New XElement(rdfNamespace + "RDF", New XAttribute(XNamespace.Xmlns + "rdf", rdfNamespace.NamespaceName))
                root.Add(rdfRoot)
            End If
            description = New XElement(rdfNamespace + "Description")
            rdfRoot.Add(description)
            Return description
        End Function

        Private Shared Function TryGetMemberValue(item As Object, memberName As String) As Object
            If item Is Nothing Then Return Nothing
            Dim prop = item.GetType().GetProperty(memberName, BindingFlags.Public Or BindingFlags.Instance)
            If prop IsNot Nothing Then Return prop.GetValue(item)
            Return Nothing
        End Function

        ''' <summary>Ortsname und Land aus den Koordinaten bestimmen.
        '''
        ''' Gefuellt wird ueber die Ortstabelle, und nur wenn Koordinaten vorliegen. Das deckt den
        ''' Normalfall ab: eine Kamera schreibt Koordinaten, aber keine Namen. Liegt kein Ort nah
        ''' genug, bleibt das Feld leer (PlaceLookupService.MaxDistanceKm) - ein falscher Ortsname
        ''' waere schlechter als keiner.
        '''
        ''' WAS IN DER DATEI STEHT, HAT VORRANG. IPTC "City" und XMP "photoshop:City" hat jemand
        ''' bewusst gesetzt; sie sind genauer als der naechstgelegene Ort ab tausend Einwohnern und
        ''' benennen oft etwas, das in keiner Tabelle steht (ein Gehoeft, einen Strandabschnitt).
        ''' Die Ortstabelle fuellt deshalb nur, wo die Datei schweigt. Ist die Koordinate des Bilds in der
        ''' Beistelldatei korrigiert, gehoeren die Namen zur alten und zaehlen nicht (PlaceNamesOutdated).
        '''
        ''' Ohne Ortstabelle passiert schlicht nichts weiter - sie ist Beigabe, kein Bestandteil.</summary>
        Private Shared Sub FillPlaceNames(result As ExifSearchFields, data As ExifData)
            Try
                If Not data.PlaceNamesOutdated Then
                    If result.City.Length = 0 Then result.City = CityInImage(data)
                    If result.Country.Length = 0 Then result.Country = CountryInImage(data)
                    ' Danach, was im Katalog des Referenzprogramms steht: auch das hat jemand bewusst
                    ' gesetzt und geht der Ortstabelle vor.
                    If result.City.Length = 0 Then result.City = If(data.ImportedCity, "").Trim()
                    If result.Country.Length = 0 Then result.Country = If(data.ImportedCountry, "").Trim()
                End If

                ' Steht der Ort in der Datei, ist die Tabelle nicht mehr gefragt. Das Laenderkuerzel
                ' bleibt dann leer: es gehoert zur Tabelle, und aus einem frei geschriebenen
                ' Landesnamen laesst es sich nicht sicher ableiten (siehe LibraryImageMeta).
                If result.City.Length > 0 Then Return
                If Not result.GpsLatitude.HasValue OrElse Not result.GpsLongitude.HasValue Then Return
                If Not PlaceLookupService.Enabled Then Return

                Dim hit = PlaceLookupService.Nearest(result.GpsLatitude.Value, result.GpsLongitude.Value)
                If hit Is Nothing Then Return
                result.City = hit.Name
                If result.Country.Length = 0 Then result.Country = hit.Country
                result.CountryCode = hit.CountryCode
            Catch ex As Exception
                DiagnosticLogService.LogException("Exif.Ortsnamen", ex)
            End Try
        End Sub

        Private Shared Function CityInImage(data As ExifData) As String
            Return ReadPlaceFieldFromFile(data, "City", "photoshop:City")
        End Function

        Private Shared Function CountryInImage(data As ExifData) As String
            Return ReadPlaceFieldFromFile(data, "Country/Primary Location Name", "photoshop:Country")
        End Function

        ''' <summary>Ein Ortsfeld, wie es IN der Datei steht - erst IPTC, dann XMP.
        '''
        ''' IPTC zuerst, weil es das aeltere und engere Feld ist: was dort steht, hat ein Programm
        ''' bewusst dorthin geschrieben. XMP traegt denselben Wert oft mit, aber auch mal einen
        ''' generierten. Gross- und Kleinschreibung des Tag-Namens bleibt aussen vor, die Schreibung
        ''' unterscheidet sich zwischen den Lesern.</summary>
        Private Shared Function ReadPlaceFieldFromFile(data As ExifData, iptcName As String, xmpName As String) As String
            If data Is Nothing Then Return ""
            For Each source In {(Tags:=data.IptcTags, Name:=iptcName), (Tags:=data.XmpTags, Name:=xmpName)}
                If source.Tags Is Nothing Then Continue For
                For Each tag In source.Tags
                    If tag Is Nothing OrElse tag.Name Is Nothing Then Continue For
                    If Not String.Equals(tag.Name.Trim(), source.Name, StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim value = If(tag.Value, "").Trim()
                    If value.Length > 0 Then Return value
                Next
            Next
            Return ""
        End Function
    End Class

End Namespace
