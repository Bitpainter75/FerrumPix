Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Xml.Linq

Namespace Services

    ''' <summary>Liest die Katalogdaten aus einer XMP-Beistelldatei: Bewertung, Farbetikett, Stichworte.
    '''
    ''' Warum das nötig ist: <see cref="ExifService"/> kommt nur an XMP heran, das IM Bild steckt. RAW-
    ''' Dateien tragen praktisch nie eingebettetes XMP - die verbreiteten Verwaltungsprogramme legen alles in
    ''' eine Nachbardatei. Ohne diesen Dienst ist eine über Jahre gepflegte Sammlung für uns unsichtbar.
    '''
    ''' Bewusst NUR lesend: geschrieben wird weiterhin allein die Bewertung, und nur in eine bereits
    ''' vorhandene Datei (<see cref="ExifService.WriteXmpRatingSidecar"/>).</summary>
    Public Class XmpSidecarService

        Private Shared ReadOnly RdfNs As XNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
        Private Shared ReadOnly XmpNs As XNamespace = "http://ns.adobe.com/xap/1.0/"
        Private Shared ReadOnly DcNs As XNamespace = "http://purl.org/dc/elements/1.1/"
        Private Shared ReadOnly LrNs As XNamespace = "http://ns.adobe.com/lightroom/1.0/"
        Private Shared ReadOnly ExifNs As XNamespace = "http://ns.adobe.com/exif/1.0/"
        Private Shared ReadOnly XmpDmNs As XNamespace = "http://ns.adobe.com/xmp/1.0/DynamicMedia/"
        ' Die eigenen Felder zweier Fotoprogramme, die ihre Beistelldatei als Standard-XMP schreiben,
        ' Etikett und Markierung aber (auch) in eigenen Feldern ablegen.
        Private Shared ReadOnly DarktableNs As XNamespace = "http://darktable.sf.net/"
        Private Shared ReadOnly DigikamNs As XNamespace = "http://www.digikam.org/ns/1.0/"

        Public Class XmpSidecarData
            Public Property Rating As Integer?
            Public Property ColorLabel As String = ""
            Public Property Keywords As New List(Of String)()
            ''' Nur gefuellt, wenn beide Werte dastehen - eine halbe Koordinate ist keine.
            Public Property GpsLatitude As Double?
            Public Property GpsLongitude As Double?
            ''' Markierung beim Aussortieren: aus xmpDM:good (True 1, False -1), sonst aus xmpDM:pick
            ''' (1, -1), sonst -1 aus einer Bewertung von -1 (so schreiben Bridge und darktable
            ''' "abgelehnt"), sonst aus digiKam:PickLabel. Nothing = keine Angabe.
            Public Property PickState As Integer?
            ''' <summary>Die Markierung -1 kommt allein aus einer Bewertung von -1, keine
            ''' ausdrueckliche Angabe (xmpDM:good, xmpDM:pick, digiKam:PickLabel) nennt sie. Vergibt
            ''' dasselbe Programm spaeter Sterne, ist die Ablehnung damit aufgehoben
            ''' (LibraryService.ReconcileXmpMarks).</summary>
            Public Property RejectFromRating As Boolean

            Public ReadOnly Property IsEmpty As Boolean
                Get
                    Return Not Rating.HasValue AndAlso String.IsNullOrEmpty(ColorLabel) AndAlso
                           Keywords.Count = 0 AndAlso Not GpsLatitude.HasValue AndAlso Not PickState.HasValue
                End Get
            End Property
        End Class

        ''' <summary>Der Pfad der Beistelldatei zu <paramref name="imagePath"/>, oder Nothing.
        '''
        ''' Zwei Konventionen sind im Umlauf und beide sind verbreitet: Adobe ERSETZT die Endung
        ''' ("foto.cr2" -> "foto.xmp"), andere HÄNGEN AN ("foto.cr2.xmp"). Wer nur
        ''' <c>Path.ChangeExtension</c> benutzt, findet die halbe Welt nicht. Angehängt wird zuerst
        ''' geprüft, weil diese Form eindeutig zur Bilddatei gehört - "foto.xmp" könnte daneben auch zu
        ''' "foto.jpg" gehören, wenn beide im selben Ordner liegen. "foto.xmp" hat deshalb genau einen
        ''' Eigentümer (RawSidecarService.ReplacedXmpBelongsToSibling): die proprietäre RAW vor der
        ''' DNG, eine RAW vor jedem anderen Bild, und zwei andere Bilder gleichen Stamms (foto.jpg
        ''' neben foto.png) bekommen sie beide nicht. Wer sie nicht besitzt, bekommt nur die
        ''' angehängte Form, sonst mischten sich Bewertung und Stichwörter beider Dateien.
        '''
        ''' Die Endung zählt in jeder Schreibweise ("foto.cr2.XMP", "foto.Xmp", siehe
        ''' <see cref="ExistingXmpPath"/>); geliefert wird der Name, wie er auf der Platte steht.
        ''' Wer danach schreibt, schreibt in diese Datei und legt keine zweite an.</summary>
        Public Shared Function FindSidecar(imagePath As String) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return Nothing
            Try
                Dim appended = ExistingXmpPath(imagePath & ".xmp", strict:=False)
                If appended IsNot Nothing Then Return appended
                Dim replaced = Path.ChangeExtension(imagePath, ".xmp")
                If Not String.IsNullOrEmpty(replaced) Then
                    replaced = ExistingXmpPath(replaced, strict:=False)
                    ' Gehoert die ersetzte Form einer anderen Datei desselben Stamms, bleibt sie
                    ' hier unberuecksichtigt (RawSidecarService.ReplacedXmpBelongsToSibling).
                    If replaced IsNot Nothing AndAlso Not RawSidecarService.ReplacedXmpBelongsToSibling(imagePath) Then Return replaced
                End If
            Catch
            End Try
            Return Nothing
        End Function

        ''' <summary>Der Name fuer eine NEUE XMP zu <paramref name="imagePath"/>, wenn
        ''' <see cref="FindSidecar"/> keine liefert: die ersetzte Form "foto.xmp", ausser sie gehoert
        ''' einer anderen Datei desselben Stamms (vorhanden oder nicht, siehe
        ''' RawSidecarService.ReplacedXmpBelongsToSibling). Dann bekommt das Bild die angehaengte
        ''' Form "foto.jpg.xmp" bzw. "foto.dng.xmp".</summary>
        Public Shared Function SidecarPathToCreate(imagePath As String) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return Nothing
            If RawSidecarService.ReplacedXmpBelongsToSibling(imagePath) Then Return imagePath & ".xmp"
            Return Path.ChangeExtension(imagePath, ".xmp")
        End Function

        ' ── Die Endung in jeder Schreibweise ─────────────────────────────────────
        ' Kameras und Programme unter Windows schreiben "IMG_1.XMP" oder "IMG_1.CR3.XMP". Unter
        ' Windows und meist unter macOS ist das Dateisystem dabei gleichgültig gegen Groß und Klein,
        ' unter Linux nicht: dort fand die Suche nach "IMG_1.xmp" die Datei nicht, sie wurde nicht
        ' gelesen, eine zweite kleingeschriebene entstand daneben, und beim Verschieben, Kopieren
        ' und Löschen blieb sie zurück.
        '
        ' Nur die ENDUNG ".xmp" gilt in jeder Schreibweise, der Name davor muss zeichengleich sein.
        ' "FOTO.xmp" gehört unter Linux nicht zu "foto.cr2": zwei Dateien, die sich nur in Groß und
        ' Klein unterscheiden, sind dort zwei Dateien (siehe PathIdentity), und ihre Beistelldateien
        ' dürfen sich nicht vermischen.
        '
        ' Geprüft wird zuerst der kleingeschriebene Name (eine Abfrage, der Normalfall). Erst wenn er
        ' fehlt, schlägt die Liste der anders geschriebenen XMP des Ordners nach. Sie wird je Ordner
        ' einmal gelesen und gilt, solange sich die Änderungszeit des Ordners nicht rührt: ohne sie
        ' zählte jedes Bild ohne Beistelldatei den ganzen Ordner auf. Anlegen, Löschen und
        ' Umbenennen darin setzen diese Zeit. Die Uhr des Dateisystems geht aber in groben Takten:
        ' fällt eine Änderung in denselben Takt wie das Lesen, verrät die Zeit sie nicht. Die
        ' eigenen Dateioperationen, die eine XMP mit anders geschriebener Endung ablegen, vergessen
        ' die Liste deshalb ausdrücklich (ForgetFolderListing); von außen bleibt dieser eine Takt
        ' offen. Zusätzlich gilt sie höchstens eine halbe Minute. Was sie nennt, wird vor der
        ' Rückgabe auf der Platte bestätigt, ein veralteter Eintrag liefert also nie eine Datei,
        ' die es nicht mehr gibt.

        ''' <summary>Die vorhandene XMP unter <paramref name="xmpPath"/> (ein Name auf ".xmp") in der
        ''' Schreibweise, in der sie auf der Platte liegt, oder Nothing. Liegen mehrere Schreibweisen
        ''' nebeneinander, gilt die kleingeschriebene, sonst die erste in Ordnungsfolge.
        '''
        ''' <paramref name="strict"/>: Fehler, die nicht "fehlt" bedeuten (Freigabe weg, keine Rechte),
        ''' fliegen als Ausnahme weiter, wie bei den Begleitdateien der Dateioperationen; sonst gelten
        ''' sie als "fehlt".</summary>
        Public Shared Function ExistingXmpPath(xmpPath As String, strict As Boolean) As String
            If String.IsNullOrWhiteSpace(xmpPath) Then Return Nothing
            If ExistsAsFile(xmpPath, strict) Then Return xmpPath
            If PathIdentity.IgnoresCase Then Return Nothing
            Dim name = Path.GetFileName(xmpPath)
            If name.Length <= XmpSuffix.Length OrElse Not name.EndsWith(XmpSuffix, StringComparison.OrdinalIgnoreCase) Then Return Nothing
            ' Gefragt nach "foto.XMP" (das Ziel einer wandernden XMP): die kleingeschriebene steht
            ' nicht in der Liste, sie wird hier abgefragt.
            If Not name.EndsWith(XmpSuffix, StringComparison.Ordinal) Then
                Dim lower = xmpPath.Substring(0, xmpPath.Length - XmpSuffix.Length) & XmpSuffix
                If ExistsAsFile(lower, strict) Then Return lower
            End If
            Dim folder = Path.GetDirectoryName(xmpPath)
            If String.IsNullOrEmpty(folder) Then Return Nothing
            Dim listing As OtherCasingListing
            Try
                listing = OtherCasingListing.ForFolder(folder)
            Catch ex As DirectoryNotFoundException
                Return Nothing
            Catch
                If strict Then Throw
                Return Nothing
            End Try
            For Each candidate In listing.WithPrefix(name.Substring(0, name.Length - XmpSuffix.Length))
                If ExistsAsFile(candidate, strict) Then Return candidate
            Next
            Return Nothing
        End Function

        Private Const XmpSuffix As String = ".xmp"

        ''' <summary>Vergisst die gemerkte Liste eines Ordners. Fuer die eigenen Dateioperationen,
        ''' die dort eben eine XMP mit anders geschriebener Endung abgelegt haben: die Aenderungszeit
        ''' des Ordners kann im selben Takt der Uhr des Dateisystems liegen wie beim Lesen der Liste
        ''' und verriete die neue Datei dann nicht.</summary>
        Public Shared Sub ForgetFolderListing(folder As String)
            If String.IsNullOrEmpty(folder) Then Return
            OtherCasingListing.Forget(folder)
        End Sub

        ''' <summary>Eine Datei (kein Ordner) unter genau diesem Namen? Streng: nur "fehlt" ist
        ''' False, jeder andere Fehler fliegt weiter.</summary>
        Private Shared Function ExistsAsFile(filePath As String, strict As Boolean) As Boolean
            If File.Exists(filePath) Then Return True
            If Not strict Then Return False
            Try
                Return (File.GetAttributes(filePath) And FileAttributes.Directory) = 0
            Catch ex As FileNotFoundException
                Return False
            Catch ex As DirectoryNotFoundException
                Return False
            End Try
        End Function

        ''' <summary>Die XMP eines Ordners, deren Endung nicht kleingeschrieben ist, nach dem Namen
        ''' davor geordnet. Meist leer.</summary>
        Private NotInheritable Class OtherCasingListing
            Private Const MaxAgeSeconds As Double = 30.0
            Private Const MaxFolders As Integer = 64

            Private Shared ReadOnly Cache As New ConcurrentDictionary(Of String, OtherCasingListing)(PathIdentity.Comparer)

            ''' IgnoreInaccessible AUS: ein Ordner ohne Leserecht soll werfen statt still leer zu sein.
            ''' AttributesToSkip leer: unter Unix gilt ein Name mit Punkt vorn als versteckt.
            Private Shared ReadOnly SearchOptions As New EnumerationOptions With {
                .RecurseSubdirectories = False,
                .MatchCasing = MatchCasing.CaseInsensitive,
                .IgnoreInaccessible = False,
                .AttributesToSkip = 0
            }

            Private ReadOnly _byPrefix As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            Private _readUtc As DateTime
            ''' Die Änderungszeit des Ordners VOR dem Lesen: was währenddessen dazukam, setzt sie
            ''' neu, und die nächste Abfrage liest den Ordner dann noch einmal.
            Private _folderWriteUtc As DateTime

            Friend Function WithPrefix(prefix As String) As IReadOnlyList(Of String)
                Dim paths As List(Of String) = Nothing
                If _byPrefix.TryGetValue(prefix, paths) Then Return paths
                Return Array.Empty(Of String)()
            End Function

            Friend Shared Function ForFolder(folder As String) As OtherCasingListing
                Dim folderWriteUtc = Directory.GetLastWriteTimeUtc(folder)
                Dim listing As OtherCasingListing = Nothing
                If Cache.TryGetValue(folder, listing) AndAlso listing._folderWriteUtc = folderWriteUtc AndAlso
                   (DateTime.UtcNow - listing._readUtc).TotalSeconds <= MaxAgeSeconds Then Return listing
                listing = Read(folder, folderWriteUtc)
                If Cache.Count >= MaxFolders Then Cache.Clear()
                Cache(folder) = listing
                Return listing
            End Function

            Friend Shared Sub Forget(folder As String)
                Dim removed As OtherCasingListing = Nothing
                Cache.TryRemove(folder, removed)
            End Sub

            Private Shared Function Read(folder As String, folderWriteUtc As DateTime) As OtherCasingListing
                Dim listing As New OtherCasingListing With {._readUtc = DateTime.UtcNow, ._folderWriteUtc = folderWriteUtc}
                For Each filePath In Directory.EnumerateFiles(folder, "*" & XmpSuffix, SearchOptions)
                    Dim name = Path.GetFileName(filePath)
                    If name.Length <= XmpSuffix.Length OrElse Not name.EndsWith(XmpSuffix, StringComparison.OrdinalIgnoreCase) Then Continue For
                    ' Die kleingeschriebene findet schon die erste Abfrage.
                    If name.EndsWith(XmpSuffix, StringComparison.Ordinal) Then Continue For
                    Dim prefix = name.Substring(0, name.Length - XmpSuffix.Length)
                    Dim paths As List(Of String) = Nothing
                    If Not listing._byPrefix.TryGetValue(prefix, paths) Then
                        paths = New List(Of String)()
                        listing._byPrefix(prefix) = paths
                    End If
                    paths.Add(filePath)
                Next
                ' Feste Reihenfolge, wenn "foto.XMP" und "foto.Xmp" nebeneinander liegen.
                For Each paths In listing._byPrefix.Values
                    paths.Sort(StringComparer.Ordinal)
                Next
                Return listing
            End Function
        End Class

        ''' <summary>Beide Namensformen als Kandidaten - für den Abgleich gegen eine bereits eingelesene
        ''' Ordnerliste, ohne je Datei zweimal auf die Platte zu greifen (siehe GalleryViewModel).</summary>
        Public Shared Function SidecarCandidates(imagePath As String) As String()
            If String.IsNullOrWhiteSpace(imagePath) Then Return Array.Empty(Of String)()
            Try
                Dim replaced = Path.ChangeExtension(imagePath, ".xmp")
                If String.IsNullOrEmpty(replaced) Then Return {imagePath & ".xmp"}
                Return {imagePath & ".xmp", replaced}
            Catch
                Return Array.Empty(Of String)()
            End Try
        End Function

        ''' <summary>Nothing, wenn die Datei fehlt oder kein lesbares XMP ist. Ein kaputtes Sidecar darf
        ''' den Scan nicht aufhalten - es gibt in freier Wildbahn abgeschnittene und doppelt geschriebene
        ''' Dateien.</summary>
        Public Shared Function ReadSidecar(sidecarPath As String) As XmpSidecarData
            If String.IsNullOrWhiteSpace(sidecarPath) OrElse Not File.Exists(sidecarPath) Then Return Nothing
            Try
                Using stream = File.OpenRead(sidecarPath)
                    Return ReadSidecarStream(stream)
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Dasselbe fuer einen Inhalt, der schon im Speicher liegt (der gelesene Stand
        ''' eines Schreibers, siehe LibraryService.NoteOwnXmpSidecarWrite). Nothing bei leerem oder
        ''' unlesbarem Inhalt.</summary>
        Friend Shared Function ReadSidecarBytes(content As Byte()) As XmpSidecarData
            If content Is Nothing OrElse content.Length = 0 Then Return Nothing
            Try
                Using stream As New MemoryStream(content, writable:=False)
                    Return ReadSidecarStream(stream)
                End Using
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function ReadSidecarStream(stream As Stream) As XmpSidecarData
            Dim doc As XDocument
            Try
                Dim settings As New Xml.XmlReaderSettings With {
                    .DtdProcessing = Xml.DtdProcessing.Ignore,
                    .XmlResolver = Nothing
                }
                Using reader = Xml.XmlReader.Create(stream, settings)
                    doc = XDocument.Load(reader, LoadOptions.None)
                End Using
            Catch
                Return Nothing
            End Try

            Dim result As New XmpSidecarData()
            Dim explicitGood = False
            ' Stammt die Markierung -1 allein aus einer Bewertung von -1 (XmpSidecarData.RejectFromRating)?
            Dim pickFromRating = False
            Try
                For Each description In doc.Descendants(RdfNs + "Description")
                    ' Beide Schreibweisen abdecken: derselbe Wert steht je nach Erzeuger als ATTRIBUT
                    ' am rdf:Description oder als KINDELEMENT darunter. Die Erzeuger bevorzugen Attribute,
                    ' exiftool schreibt Elemente - wer nur eine Form liest, verliert die halbe Welt.
                    If Not result.Rating.HasValue Then
                        Dim parsed As Double
                        If TryParseRating(ReadValue(description, XmpNs + "Rating"), parsed) Then
                            ' Das Schema kennt "abgelehnt" als Bewertung -1; unsere Skala geht bei 0 los.
                            ' Die -1 ist deshalb keine Bewertung, sondern die Markierung "verworfen".
                            result.Rating = CInt(Math.Max(0, Math.Min(5, Math.Round(parsed))))
                            If Math.Round(parsed) < 0 AndAlso Not result.PickState.HasValue Then
                                result.PickState = -1
                                pickFromRating = True
                            End If
                        End If
                    End If

                    ' xmpDM:good geht vor einer Bewertung von -1: es ist die ausdrueckliche Angabe.
                    Dim good = ReadValue(description, XmpDmNs + "good")
                    If String.Equals(good, "True", StringComparison.OrdinalIgnoreCase) Then
                        result.PickState = 1
                        explicitGood = True
                        pickFromRating = False
                    ElseIf String.Equals(good, "False", StringComparison.OrdinalIgnoreCase) Then
                        result.PickState = -1
                        explicitGood = True
                        pickFromRating = False
                    End If

                    ' xmpDM:pick (1, -1, 0 keine) schreibt das Referenzprogramm mit. Es ist ebenfalls
                    ' ausdruecklich und geht deshalb vor einer Bewertung -1, aber NACH xmpDM:good:
                    ' fruehere Fassungen von FerrumPix schrieben nur dieses Feld, ein abweichendes
                    ' pick daneben ist dann der aeltere Stand.
                    If Not explicitGood Then
                        Select Case PickFromXmpDmPick(ReadValue(description, XmpDmNs + "pick"))
                            Case 1
                                result.PickState = 1
                                pickFromRating = False
                            Case -1
                                result.PickState = -1
                                pickFromRating = False
                        End Select
                    End If

                    ' Die eigene Markierung des einen Programms (1 verworfen, 2 offen, 3 angenommen),
                    ' nur wenn keine Standardangabe vorliegt.
                    If Not result.PickState.HasValue Then
                        Select Case ReadValue(description, DigikamNs + "PickLabel")?.Trim()
                            Case "1" : result.PickState = -1
                            Case "3" : result.PickState = 1
                        End Select
                    End If

                    If String.IsNullOrEmpty(result.ColorLabel) Then
                        result.ColorLabel = MapLabel(ReadValue(description, XmpNs + "Label"))
                    End If
                    ' Ohne xmp:Label die eigenen Felder: erst die Zahl des einen Programms (1 rot,
                    ' 2 orange, 3 gelb, 4 gruen, 5 blau, 6 magenta; grau, schwarz und weiss kennt
                    ' unsere Palette nicht), dann die Liste des anderen (0 rot bis 4 lila, ein Bild kann
                    ' mehrere tragen, es zaehlt das erste).
                    If String.IsNullOrEmpty(result.ColorLabel) Then
                        result.ColorLabel = MapLabel(DigikamColorWord(ReadValue(description, DigikamNs + "ColorLabel")))
                    End If
                    If String.IsNullOrEmpty(result.ColorLabel) Then
                        Dim first = description.Element(DarktableNs + "colorlabels")?.Descendants(RdfNs + "li").FirstOrDefault()
                        If first IsNot Nothing Then result.ColorLabel = MapLabel(DarktableColorWord(first.Value))
                    End If

                    CollectKeywords(description, DcNs + "subject", result.Keywords)
                    CollectKeywords(description, LrNs + "hierarchicalSubject", result.Keywords)
                    ' Die Stichwortpfade des einen Programms ("Orte/Niederlande/Amsterdam"): meist
                    ' stehen dieselben Blaetter schon in dc:subject, hier fuer den Fall, dass es nur
                    ' noch dieses Feld schreibt.
                    Dim tagsList = description.Element(DigikamNs + "TagsList")
                    If tagsList IsNot Nothing Then
                        For Each li In tagsList.Descendants(RdfNs + "li")
                            Dim leaf = LibraryService.NormalizeKeyword(li.Value.Split("/"c).Last())
                            If leaf.Length > 0 AndAlso Not result.Keywords.Any(Function(t) String.Equals(t, leaf, StringComparison.OrdinalIgnoreCase)) Then
                                result.Keywords.Add(leaf)
                            End If
                        Next
                    End If

                    ' Koordinaten: fuer RAW, PSD und alles andere, was wir nicht selbst beschreiben,
                    ' ist die Beistelldatei der einzige Ort, an dem sie ueberdauern. Ohne diesen
                    ' Rueckweg wuerde das naechste Einlesen die selbst gesetzte Koordinate wieder
                    ' mit dem leeren Stand aus der Bilddatei ueberschreiben.
                    If Not result.GpsLatitude.HasValue Then
                        Dim latitude = ParseCoordinate(ReadValue(description, ExifNs + "GPSLatitude"))
                        Dim longitude = ParseCoordinate(ReadValue(description, ExifNs + "GPSLongitude"))
                        If latitude.HasValue AndAlso longitude.HasValue Then
                            result.GpsLatitude = latitude
                            result.GpsLongitude = longitude
                        End If
                    End If
                Next
            Catch
                Return Nothing
            End Try

            result.RejectFromRating = pickFromRating AndAlso result.PickState.HasValue AndAlso result.PickState.Value = -1
            Return If(result.IsEmpty, Nothing, result)
        End Function

        ''' <summary>Der Wert von xmpDM:pick als Markierung: 1 behalten, -1 verworfen, 0 fuer
        ''' "keine" wie fuer leer oder unlesbar.</summary>
        Friend Shared Function PickFromXmpDmPick(value As String) As Integer
            Dim parsed As Integer
            If Not Integer.TryParse(If(value, "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, parsed) Then Return 0
            Return Math.Sign(parsed)
        End Function

        ''' <summary>Ob irgendwo im Dokument eine Bewertung unter 0 steht, als Attribut oder als
        ''' Element: die Ablehnung, wie andere Programme sie in xmp:Rating ablegen.</summary>
        Friend Shared Function CarriesRejectRating(doc As XDocument) As Boolean
            Return doc IsNot Nothing AndAlso CarriesRejectRating(doc.Descendants())
        End Function

        ''' <summary>Dasselbe fuer eine Menge von Knoten; jeder wird selbst geprueft, nicht seine
        ''' Kinder.</summary>
        Friend Shared Function CarriesRejectRating(elements As IEnumerable(Of XElement)) As Boolean
            For Each element In If(elements, Enumerable.Empty(Of XElement)())
                If IsRejectRating(element.Attribute(XmpNs + "Rating")?.Value) Then Return True
                If element.Name = XmpNs + "Rating" AndAlso IsRejectRating(element.Value) Then Return True
            Next
            Return False
        End Function

        Private Shared Function IsRejectRating(value As String) As Boolean
            Dim parsed As Double
            Return TryParseRating(value, parsed) AndAlso Math.Round(parsed) < 0
        End Function

        ''' <summary>Eine Bewertung als Zahl. Nur eine endliche Zahl zaehlt, wie in den uebrigen
        ''' XMP-Lesern: "NaN" und "1E+400" (unendlich) liess Double.TryParse durch, und das CInt
        ''' danach warf einen Ueberlauf, der die ganze Beistelldatei verwarf, samt Stichworten,
        ''' Bezeichnung und Markierung. So faellt nur die Bewertung weg.</summary>
        Private Shared Function TryParseRating(text As String, ByRef value As Double) As Boolean
            value = 0
            If String.IsNullOrWhiteSpace(text) Then Return False
            If Not Double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, value) Then Return False
            If Double.IsFinite(value) Then Return True
            value = 0
            Return False
        End Function

        Private Shared Function ReadValue(description As XElement, name As XName) As String
            Dim attr = description.Attribute(name)
            If attr IsNot Nothing Then Return attr.Value.Trim()
            Dim child = description.Element(name)
            If child Is Nothing Then Return ""
            ' Auch ein Einzelwert kann in eine rdf:Alt/rdf:Seq verpackt sein (Sprachvarianten).
            Dim li = child.Descendants(RdfNs + "li").FirstOrDefault()
            Return If(li IsNot Nothing, li.Value.Trim(), child.Value.Trim())
        End Function

        ''' <summary>Eine Koordinate aus dem exif-Schema als Dezimalgrad.
        '''
        ''' Zwei Schreibweisen sind zugelassen und beide kommen vor: "51,30.1234N" mit
        ''' Dezimalminuten und "51,30,7N" mit Sekunden. Ein Vorzeichen kennt das Schema nicht, die
        ''' Richtung steckt im Buchstaben am Ende. Nothing bei allem, was nicht sicher zu lesen ist -
        ''' eine falsch verstandene Koordinate zeigt auf einen anderen Erdteil.</summary>
        Public Shared Function ParseCoordinate(value As String) As Double?
            If String.IsNullOrWhiteSpace(value) Then Return Nothing
            Dim text = value.Trim()

            Dim sign = 1.0
            Dim last = Char.ToUpperInvariant(text(text.Length - 1))
            If last = "N"c OrElse last = "S"c OrElse last = "E"c OrElse last = "W"c Then
                If last = "S"c OrElse last = "W"c Then sign = -1.0
                text = text.Substring(0, text.Length - 1).Trim()
            ElseIf Not Char.IsDigit(last) Then
                Return Nothing
            End If

            Dim parts = text.Split(","c)
            If parts.Length < 2 OrElse parts.Length > 3 Then Return Nothing

            Dim total = 0.0
            Dim scale = 1.0
            For Each part In parts
                Dim number As Double
                If Not Double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, number) Then Return Nothing
                If number < 0 Then Return Nothing
                total += number * scale
                scale /= 60.0
            Next

            Dim result = sign * total
            If Double.IsNaN(result) OrElse Math.Abs(result) > 180.0 Then Return Nothing
            Return result
        End Function

        ''' Stichworte liegen als rdf:Bag/rdf:Seq aus rdf:li vor, nie als einfacher Text.
        Private Shared Function DigikamColorWord(value As String) As String
            Select Case If(value, "").Trim()
                Case "1" : Return "red"
                Case "2" : Return "orange"
                Case "3" : Return "yellow"
                Case "4" : Return "green"
                Case "5" : Return "blue"
                Case "6" : Return "purple"
                Case Else : Return ""
            End Select
        End Function

        Private Shared Function DarktableColorWord(value As String) As String
            Select Case If(value, "").Trim()
                Case "0" : Return "red"
                Case "1" : Return "yellow"
                Case "2" : Return "green"
                Case "3" : Return "blue"
                Case "4" : Return "purple"
                Case Else : Return ""
            End Select
        End Function

        Private Shared Sub CollectKeywords(description As XElement, name As XName, target As List(Of String))
            Dim container = description.Element(name)
            If container Is Nothing Then Return
            For Each li In container.Descendants(RdfNs + "li")
                ' Hierarchie zum Blatt, Komma raus - beides steht in LibraryService.NormalizeKeyword,
                ' weil dieselben Regeln auch für die eingebetteten Stichwörter gelten.
                Dim leaf = LibraryService.NormalizeKeyword(li.Value)
                If leaf.Length = 0 Then Continue For
                ' Die Stufen darueber gehen nicht mehr verloren: sie werden zur Ordnung der
                ' Stichwoerter, am Bild steht weiter das Blatt.
                LibraryService.Instance.LearnKeywordPath(li.Value)

                If Not target.Any(Function(t) String.Equals(t, leaf, StringComparison.OrdinalIgnoreCase)) Then
                    target.Add(leaf)
                End If
            Next
        End Sub

        ''' <summary>xmp:Label führt einen freien Text; Die meisten Programme schreiben dort
        ''' Farbwörter. Unsere ColorLabel-Spalte hält dagegen Hex-Werte aus der Akzentfarben-Palette
        ''' (siehe AppSettingsService.NormalizeAccentColor), und der Galerie-Filter vergleicht sie
        ''' ORDINAL - die Großschreibung hier ist deshalb Teil der Zusicherung, nicht Kosmetik.
        ''' Unbekannte Beschriftungen werden verworfen statt geraten.</summary>
        Public Shared Function MapLabel(label As String) As String
            If String.IsNullOrWhiteSpace(label) Then Return ""
            Select Case label.Trim().ToLowerInvariant()
                Case "red", "rot", "rojo", "roja", "rouge", "rosso", "rossa" : Return "#E74C3C"
                Case "yellow", "gelb", "amarillo", "amarilla", "jaune", "giallo", "gialla" : Return "#FACC15"
                Case "green", "grün", "gruen", "verde", "vert" : Return "#22C55E"
                Case "blue", "blau", "azul", "bleu", "blu" : Return "#3B82F6"
                Case "purple", "lila", "violett", "morado", "púrpura", "violet", "viola" : Return "#8B5CF6"
                Case "orange", "naranja" : Return "#F08A1A"
                Case "pink", "rosa", "rose" : Return "#F03B88"
                Case Else : Return ""
            End Select
        End Function

        ''' <summary>Umkehrung von <see cref="MapLabel"/> für den Schreibweg: unser Hex-Akzent → das
        ''' englische englische Farbwort (das andere Programme in xmp:Label erwarten). Round-Trip-sicher:
        ''' das zurückgegebene Wort ergibt über MapLabel wieder exakt denselben Hex. Leer, wenn der Hex
        ''' kein Palettenwert ist (dann wird kein xmp:Label geschrieben, statt zu raten). Vergleich über
        ''' die 6 RGB-Hexstellen, groß-/kleinschreib- und Alpha-tolerant.</summary>
        Public Shared Function LabelToXmpWord(colorHex As String) As String
            If String.IsNullOrWhiteSpace(colorHex) Then Return ""
            Dim hex = colorHex.Trim().TrimStart("#"c).ToUpperInvariant()
            If hex.Length = 8 Then hex = hex.Substring(2) ' AARRGGBB → RRGGBB
            If hex.Length <> 6 Then Return ""
            Select Case hex
                Case "E74C3C" : Return "Red"
                Case "FACC15" : Return "Yellow"
                Case "22C55E" : Return "Green"
                Case "3B82F6" : Return "Blue"
                Case "8B5CF6" : Return "Purple"
                Case "F08A1A" : Return "Orange"
                Case "F03B88" : Return "Pink"
                Case Else : Return ""
            End Select
        End Function

    End Class

End Namespace
