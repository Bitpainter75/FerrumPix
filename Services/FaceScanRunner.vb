Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Was ein Durchlauf gebracht hat.</summary>
    Public Class FaceScanResult
        Public Property Scanned As Integer
        Public Property Skipped As Integer
        Public Property FacesFound As Integer
        Public Property Failed As Integer
        Public Property Cancelled As Boolean
        ''' <summary>Wie viele Personen-Stichworte nach Immich zurueckgeschrieben wurden.</summary>
        Public Property TagsWritten As Integer

        ''' <summary>Der Durchlauf hat gar nicht erst begonnen, weil schon einer laeuft.
        '''
        ''' Muss vom leeren Ergebnis unterscheidbar sein: der Anrufer haelt sonst seinen
        ''' Anzeigezustand fuer beendet und setzt ihn zurueck, waehrend der ERSTE Lauf
        ''' weiterarbeitet - Stopp-Knopf und Fortschritt verschwinden dann mitten im Lauf.</summary>
        Public Property NotStarted As Boolean

        ''' <summary>Nicht begonnen, weil ein ANDERES FENSTER gerade schreibt (siehe
        ''' BackgroundRunLock). Getrennt gemeldet, weil im eigenen Fenster warten nicht hilft.</summary>
        Public Property BlockedByOtherWindow As Boolean
    End Class

    ''' <summary>Sucht Gesichter in einer Liste von Bildern und schreibt sie in die Bibliothek.
    '''
    ''' ORDNERWEISE AUSGELOEST, GLOBAL VERGLICHEN. Der Durchlauf bekommt genau die Bilder, die der
    ''' Benutzer gerade sieht - aber die Zuordnung zu einer Person geschieht gegen den GANZEN
    ''' Bestand (siehe LibraryService.SaveFaces). Sonst waere dieselbe Person je Ordner eine andere,
    ''' und weil bewusst ordnerweise ausgeloest wird, waere das der Regelfall statt der Ausnahme.
    '''
    ''' EINFAEDIG, nicht parallel ueber Bilder. Zwei Gruende: die Modelle nutzen ihre Kerne bereits
    ''' selbst (halbe Kernzahl je Sitzung), und die Zuordnung muss der Reihe nach laufen - zwei
    ''' Bilder mit derselben unbekannten Person gleichzeitig wuerden zwei Gruppen anlegen statt einer.
    '''
    ''' Gemessen rund 135 ms je Gesicht plus etwa 60 ms Suche je Bild. Ein Ordner mit 500 Fotos
    ''' laeuft damit in gut einer Minute durch; das ist eine Hintergrundarbeit mit Fortschritt und
    ''' kein Klick, der sofort fertig ist.</summary>
    Public NotInheritable Class FaceScanRunner

        Private Sub New()
        End Sub

        ''' <summary>Kennung der Scan-FASSUNG. Sie steht in jedem Vermerk mit drin.
        '''
        ''' Die Buchfuehrung in ScannedImage haelt fest, WOMIT ein Bild zuletzt durchsucht wurde -
        ''' bisher allein die Aenderungszeit der Datei. Aendert sich aber der Scan selbst, passen die
        ''' alten Zeilen nicht mehr zu dem, was heute herauskaeme, und der Vermerk verhindert genau
        ''' den Lauf, der das richtigstellen wuerde. Steht die Kennung im Vermerk, faellt der ganze
        ''' Altbestand beim naechsten Vergleich durch und wird von selbst neu durchsucht.
        '''
        ''' Wer den Scan wieder aendert, zaehlt hier hoch und schreibt den Grund dazu:
        ''' fs2 - gesucht wird im EXIF-GEDREHTEN Bild, die gespeicherten Boxen liegen damit im
        ''' gedrehten Raum. Vermerke aus der Zeit davor meinen den ungedrehten und sind wertlos.</summary>
        Public Const ScanVersion As String = "fs2"

        ' LAUFZUSTAND.
        ' Es laeuft hoechstens EIN Durchlauf, und andere Teile der Anwendung muessen ihn anhalten
        ' koennen: wer die Personenerkennung abschaltet, wirft die Tabellen weg (siehe
        ' LibraryService.ClearAllFaces), und ein Lauf, der davon nichts mitbekommt, schreibt danach
        ' munter weiter - die Merkmale waeren wieder da, obwohl der Benutzer sie gerade loswerden
        ' wollte. Deshalb der oeffentliche Weg RequestCancel/IsRunning/RequestStopAndWait.
        Private Shared ReadOnly _runLock As New Object()
        Private Shared _stopSource As CancellationTokenSource
        Private Shared _running As Boolean

        ''' <summary>Laeuft gerade ein Durchlauf? Fuer alles, was nicht mitten hinein darf.</summary>
        Public Shared ReadOnly Property IsRunning As Boolean
            Get
                SyncLock _runLock
                    Return _running
                End SyncLock
            End Get
        End Property

        ''' <summary>Bittet einen laufenden Durchlauf aufzuhoeren. Kehrt sofort zurueck; was bis
        ''' dahin gespeichert wurde, bleibt stehen. Ohne laufenden Durchlauf passiert nichts.</summary>
        Public Shared Sub RequestCancel()
            SyncLock _runLock
                ' Innerhalb der Sperre: draussen koennte die Quelle zwischen Lesen und Cancel
                ' bereits freigegeben sein.
                If _stopSource IsNot Nothing Then
                    Try
                        _stopSource.Cancel()
                    Catch ex As ObjectDisposedException
                        ' Der Lauf war in derselben Sekunde von selbst fertig - dann ist nichts
                        ' mehr abzubrechen.
                    End Try
                End If
            End SyncLock
        End Sub

        ''' <summary>Bittet um Abbruch und wartet, bis der Durchlauf wirklich steht.
        '''
        ''' Gebraucht von jedem, der die Personentabellen leeren will: geschieht das mitten in einem
        ''' Lauf, schreibt der danach weiter, und die Tabellen sind hinterher nicht leer, sondern
        ''' halb gefuellt. Der Lauf endet nach dem Bild, an dem er gerade sitzt - laenger als ein
        ''' paar Sekunden dauert das nicht.</summary>
        ''' <returns>True, wenn nichts mehr laeuft. False nur, wenn die Wartezeit nicht reichte -
        ''' dann sollte der Aufrufer die Tabellen NICHT anfassen.</returns>
        Public Shared Function RequestStopAndWait(Optional timeoutMilliseconds As Integer = 10000) As Boolean
            RequestCancel()
            Dim waited = 0
            While IsRunning AndAlso waited < timeoutMilliseconds
                Thread.Sleep(50)
                waited += 50
            End While
            Return Not IsRunning
        End Function

        ''' <summary>Legt die EXIF-Drehung auf und gibt die ungedrehte Fassung frei.
        '''
        ''' HIER und nicht bei jedem Aufrufer einzeln, weil die Gesichtsboxen in genau dem Raum
        ''' liegen, den diese Funktion herstellt. Wer Ausschnitte daraus schneidet
        ''' (<see cref="FacePanelService"/>), muss durch dieselbe Tuer - sonst sitzt der Ausschnitt
        ''' quer zum gespeicherten Rechteck.</summary>
        Friend Shared Function ApplyOrientationOwned(source As SKBitmap, origin As SKEncodedOrigin) As SKBitmap
            If source Is Nothing Then Return Nothing
            Dim corrected = ImageOrientationService.ApplyOrientation(source, origin)
            ' ApplyOrientation gibt bei TopLeft DIESELBE Instanz zurueck - dann gibt es nichts
            ' freizugeben, sonst waere gerade das Ergebnis weggeworfen.
            If Not Object.ReferenceEquals(corrected, source) Then source.Dispose()
            Return corrected
        End Function

        ''' <summary>Laeuft ueber die Bilder und meldet nach jedem, wie weit er ist.
        ''' <paramref name="progress"/> bekommt (fertig, gesamt, Dateiname).</summary>
        ''' <param name="force">Auch Bilder erneut durchsuchen, die schon einmal dran waren.
        ''' Gebraucht, wenn der Benutzer AUSDRUECKLICH neu suchen laesst, obwohl sich nichts geaendert
        ''' hat - etwa nach einem umgestellten Mindestmass. Eine geaenderte Erkennung braucht das
        ''' nicht mehr: dafuer steht die Fassung im Vermerk (siehe <see cref="ScanVersion"/>), und der
        ''' Altbestand faellt von selbst durch. Von Hand gesetzte Zuordnungen bleiben in beiden
        ''' Faellen stehen (siehe LibraryService.SaveFaces).</param>
        ''' <param name="token">Bricht den Lauf ab. Was bis dahin gespeichert wurde, bleibt stehen.
        ''' Zusaetzlich haelt <see cref="RequestCancel"/> denselben Lauf von aussen an.</param>
        Public Shared Async Function RunAsync(paths As IReadOnlyList(Of String),
                                              Optional progress As IProgress(Of (Done As Integer, Total As Integer, File As String)) = Nothing,
                                              Optional token As CancellationToken = Nothing,
                                              Optional force As Boolean = False) As Task(Of FaceScanResult)
            Dim result As New FaceScanResult()
            If paths Is Nothing OrElse paths.Count = 0 Then Return result
            If Not FaceDetectionService.Enabled Then Return result

            ' HOECHSTENS EIN DURCHLAUF. Ein zweiter waere nicht nur doppelte Arbeit: die Zuordnung zu
            ' Gruppen muss der Reihe nach laufen (siehe Klassenkommentar), zwei Laeufe legten
            ' dieselbe unbekannte Person zweimal an.
            Dim stopSource As CancellationTokenSource = Nothing
            SyncLock _runLock
                If _running Then
                    ' Abgewiesen, und das wird GEMELDET - siehe FaceScanResult.NotStarted.
                    result.NotStarted = True
                    Return result
                End If
                stopSource = New CancellationTokenSource()
                _stopSource = stopSource
                _running = True
            End SyncLock

            ' NUR EIN FENSTER SCHREIBT - dieselbe Sperre wie beim Katalogindex. Beide schreiben in
            ' den Katalog und in das Ordnerverzeichnis des Vorschau-Zwischenspeichers; zwei Fenster
            ' nebeneinander sind erlaubt, zwei Schreiblaeufe nicht (siehe BackgroundRunLock).
            Dim crossProcess = BackgroundRunLock.TryAcquire()
            If crossProcess Is Nothing Then
                SyncLock _runLock
                    _running = False
                    _stopSource = Nothing
                    stopSource.Dispose()
                End SyncLock
                result.NotStarted = True
                result.BlockedByOtherWindow = True
                Return result
            End If
            Dim awake = SleepInhibitService.Acquire(LocalizationService.T("Gesichter werden gesucht"))

            Try
                ' Der eigene Abbruchweg (RequestCancel) und der des Aufrufers zusammengefuehrt:
                ' aufgehoert wird, sobald EINER von beiden es verlangt.
                Using linked = CancellationTokenSource.CreateLinkedTokenSource(token, stopSource.Token)
                    Dim runToken = linked.Token
                    Await Task.Run(Sub() ScanLoop(paths, result, progress, runToken, force), runToken).ConfigureAwait(False)

                    ' Die erkannten Personen zurueck nach Immich, sobald sie einen Namen haben. Das
                    ' laeuft NACH dem Durchlauf und nicht darin: benannt wird von Hand, und beim
                    ' ersten Durchgang heisst noch keine Gruppe irgendwie. Wer spaeter benennt,
                    ' stoesst es erneut an.
                    If Not result.Cancelled Then
                        result.TagsWritten = Await WritePeopleBackToImmichAsync(paths, runToken).ConfigureAwait(False)
                    End If
                End Using
            Catch ex As OperationCanceledException
                ' Task.Run wirft das, wenn der Abbruch schon vor dem Start kam. Was bis dahin
                ' gespeichert wurde, bleibt stehen - genau das ist mit Abbruch gemeint.
                result.Cancelled = True
            Finally
                awake.Dispose()
                crossProcess.Dispose()
                SyncLock _runLock
                    _running = False
                    _stopSource = Nothing
                    stopSource.Dispose()
                End SyncLock
            End Try

            DiagnosticLogService.LogAlways("Gesichter.Durchlauf",
                $"{result.Scanned} gescannt, {result.Skipped} uebersprungen, " &
                $"{result.FacesFound} Gesichter, {result.Failed} fehlgeschlagen" &
                If(result.Cancelled, ", abgebrochen", ""))
            Return result
        End Function

        ''' <summary>Bilder (Pfad und Vermerk), fuer die das Vergleichsmodell in dieser Sitzung auch auf
        ''' dem Prozessor nichts Brauchbares geliefert hat. Sie gelten NICHT als durchsucht, ein
        ''' Durchlauf ueber mehrere Bilder ueberspringt sie aber bis zum Programmende. Wer das Bild
        ''' einzeln oder ausdruecklich neu durchsuchen laesst, bekommt einen neuen Versuch. Nur der eine
        ''' laufende Durchlauf greift darauf zu.</summary>
        Private Shared ReadOnly _unusableThisSession As New HashSet(Of String)(StringComparer.Ordinal)

        ''' <summary>Der eigentliche Gang ueber die Bilder. Eigene Methode und keine lange Lambda,
        ''' damit der Rahmen darueber - nur ein Lauf, Abbruch, Rueckschreiben nach Immich - auf einen
        ''' Blick lesbar bleibt.</summary>
        Private Shared Sub ScanLoop(paths As IReadOnlyList(Of String),
                                    result As FaceScanResult,
                                    progress As IProgress(Of (Done As Integer, Total As Integer, File As String)),
                                    token As CancellationToken,
                                    force As Boolean)
            Dim library = LibraryService.Instance
            Dim index = 0
            For Each filePath In paths
                index += 1
                If token.IsCancellationRequested Then
                    result.Cancelled = True
                    Return
                End If

                ' DER SCHALTER KANN WAEHREND DES LAUFS FALLEN. Wer die Personenerkennung abschaltet,
                ' wirft die Tabellen weg - ein Lauf, der davon nichts mitbekommt, fuellt sie danach
                ' wieder, und der Benutzer haette die Merkmale nicht los. Deshalb VOR jedem Bild
                ' erneut gefragt; die Einstellung liegt gepuffert und kostet nichts.
                If Not FaceDetectionService.Enabled Then
                    result.Cancelled = True
                    Return
                End If

                Try
                    If String.IsNullOrWhiteSpace(filePath) Then
                        result.Skipped += 1
                        Continue For
                    End If

                    ' Immich-Elemente tragen einen Pseudo-Pfad und liegen nicht im Dateisystem. Sie
                    ' werden trotzdem durchsucht - ueber die VORSCHAU vom Server, denn die Erkennung
                    ' rechnet ohnehin auf 640 Punkten und das Original zu holen braechte nichts
                    ' ausser Wartezeit. Als Stempel dient die Asset-Id: eine Aenderungszeit gibt es
                    ' hier nicht, und ein Asset in Immich wird ersetzt statt geaendert.
                    Dim isImmich = filePath.StartsWith("immich://", StringComparison.OrdinalIgnoreCase)
                    ' Ohne eingerichteten Server ist ein Immich-Element nicht erreichbar - das ist
                    ' kein FEHLER, sondern schlicht nichts zu tun. Als Fehlschlag gezaehlt saehe es
                    ' aus, als waere etwas kaputt.
                    If isImmich AndAlso Not ImmichService.IsConfigured Then
                        result.Skipped += 1
                        Continue For
                    End If
                    If Not isImmich AndAlso Not File.Exists(filePath) Then
                        result.Skipped += 1
                        Continue For
                    End If

                    Dim origin = If(isImmich, Nothing, FileOrigin.Take(filePath))
                    Dim stamp = ScanStamp(filePath, isImmich)
                    If Not force AndAlso Not library.NeedsFaceScan(filePath, stamp) Then
                        result.Skipped += 1
                        Continue For
                    End If
                    Dim attemptKey = filePath & "|" & stamp
                    If Not force AndAlso paths.Count > 1 AndAlso _unusableThisSession.Contains(attemptKey) Then
                        result.Skipped += 1
                        Continue For
                    End If

                    ' Erst hier: ein schon durchsuchtes Bild kostet keinen weiteren Dateizugriff.
                    origin?.Remember(New FileInfo(filePath))

                    ' DURCH DIE DECODE-SCHLEUSE, und nur der Decode. Es laeuft immer nur einer in der
                    ' ganzen Anwendung (siehe DecodeGate); ohne die Schleuse liefe hier einer neben
                    ' dem Bild im Betrachter und neben den Kacheln. Die Suche selbst bleibt DRAUSSEN:
                    ' ein Ordner braucht Minuten, und solange stuende sonst jede andere Anzeige.
                    Using recording = FileOrigin.Recording(origin), bitmap = DecodeGate.Run(Function() DecodeForScan(filePath, isImmich))
                        If bitmap Is Nothing Then
                            ' Eine nicht lesbare DATEI trotzdem als gescannt vermerken, sonst versucht es
                            ' jeder weitere Lauf erneut. Bei Immich steckt dahinter meist der Server, der
                            ' gerade nicht antwortet, und der naechste Lauf soll es wieder versuchen. Die
                            ' schon bekannten Gesichter bleiben in beiden Faellen.
                            If Not isImmich Then library.MarkFaceScanUnreadable(filePath, stamp)
                            result.Failed += 1
                            Continue For
                        End If

                        Dim found As List(Of DetectedFace) = Nothing
                        Try
                            found = FaceDetectionService.Detect(bitmap)
                        Catch ex As UnusableModelResultException
                            ' Nichts speichern, nichts vermerken; die bekannten Gesichter bleiben.
                            If _unusableThisSession.Add(attemptKey) Then DiagnosticLogService.LogException("Gesichter.Durchlauf", ex)
                        End Try
                        If found Is Nothing Then
                            ' Das Modell ist gescheitert, ueber das Bild sagt das nichts.
                            result.Failed += 1
                            Continue For
                        End If
                        Dim faces = FilterBySize(found, bitmap)
                        library.SaveFaces(filePath, stamp, faces)
                        result.Scanned += 1
                        result.FacesFound += faces.Count
                    End Using
                Catch ex As Exception
                    DiagnosticLogService.LogException("Gesichter.Durchlauf", ex)
                    result.Failed += 1
                Finally
                    progress?.Report((index, paths.Count, Path.GetFileName(If(filePath, ""))))
                End Try
            Next
        End Sub

        ''' <summary>Traegt ein Gesicht ein, das der Benutzer selbst um ein Gesicht gezogen hat.
        '''
        ''' DIESELBE BILDQUELLE WIE DIE SUCHE (<see cref="DecodeUprightForFaces"/>), durch dieselbe
        ''' Decode-Schleuse: der Kasten liegt in ihren Bildpunkten, und nur in genau diesem Bild
        ''' passen Merkmale, Ausschnitt in der Leiste und Region in der Beistelldatei zusammen.
        ''' Liest sich die Datei nicht, wird das Gesicht ohne Merkmale eingetragen - der Name
        ''' traegt dann trotzdem, nur Vorschlaege fuer andere Bilder macht es keine.</summary>
        ''' <param name="box">Der Kasten in Bildpunkten der Suchquelle (FaceFrameLayout.UnmapBox).</param>
        ''' <param name="referenceWidth">Breite der Suchquelle, in der <paramref name="box"/> gemessen
        ''' ist (XmpFaceRegionService.ReadOrientedPixelSize).</param>
        Public Shared Function AddMarkedFace(filePath As String,
                                             box As (X As Double, Y As Double, Width As Double, Height As Double),
                                             referenceWidth As Integer, referenceHeight As Integer,
                                             name As String) As (Outcome As LibraryService.MarkedFaceOutcome, FaceId As String, HasEmbedding As Boolean)
            If String.IsNullOrWhiteSpace(filePath) OrElse box.Width < 1 OrElse box.Height < 1 Then
                Return (LibraryService.MarkedFaceOutcome.Invalid, Nothing, False)
            End If
            Dim x = box.X, y = box.Y, w = box.Width, h = box.Height
            Dim embedding As Single() = Nothing
            Try
                Using bitmap = DecodeGate.Run(Function() DecodeUprightForFaces(filePath))
                    If bitmap IsNot Nothing AndAlso referenceWidth > 0 AndAlso referenceHeight > 0 Then
                        ' Gleich gross ist der Normalfall; weicht es ab, wird umgerechnet statt an
                        ' der falschen Stelle gesucht.
                        Dim sx = bitmap.Width / CDbl(referenceWidth), sy = bitmap.Height / CDbl(referenceHeight)
                        Dim face = FaceDetectionService.DescribeMarkedFace(bitmap,
                            New SKRect(CSng(x * sx), CSng(y * sy), CSng((x + w) * sx), CSng((y + h) * sy)))
                        If face IsNot Nothing Then
                            x = face.X / sx : y = face.Y / sy
                            w = face.Width / sx : h = face.Height / sy
                            embedding = face.Embedding
                        End If
                    End If
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Gesichter.Markieren", ex)
            End Try
            Dim result = LibraryService.Instance.AddMarkedFace(filePath, x, y, w, h, embedding, name)
            Return (result.Outcome, result.FaceId, embedding IsNot Nothing AndAlso embedding.Length > 0)
        End Function

        ''' <summary>Der Vermerk, unter dem ein Bild als durchsucht gilt. Die Scan-Fassung gehoert
        ''' MIT hinein, sonst gilt ein Bild als erledigt, das eine aeltere Fassung anders gesehen
        ''' hat - siehe <see cref="ScanVersion"/>. Eigene Funktion, damit der Durchlauf und
        ''' <see cref="NeedsScan"/> nie verschiedene Stempel vergleichen.</summary>
        Private Shared Function ScanStamp(filePath As String, isImmich As Boolean) As String
            Dim version = If(Not isImmich AndAlso UsesConvertedSource(filePath),
                             ScanVersion & "+" & ConvertedSourceVersion, ScanVersion)
            Return version & "|" &
                   If(isImmich, "immich",
                      File.GetLastWriteTimeUtc(filePath).ToString("o", CultureInfo.InvariantCulture))
        End Function

        ''' <summary>Wurde dieses eine Bild noch nicht (oder vor seiner letzten Aenderung) nach
        ''' Gesichtern durchsucht? Fuer die Infoleiste: "niemand erkannt" ist nur wahr, wenn
        ''' auch jemand gesucht hat.
        '''
        ''' False fuer alles, was ein Durchlauf ohnehin ueberspringen wuerde (fehlende Datei,
        ''' Serverbild ohne eingerichteten Server) - ein Knopf dafuer taete nichts.</summary>
        Public Shared Function NeedsScan(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Dim isImmich = filePath.StartsWith("immich://", StringComparison.OrdinalIgnoreCase)
            If isImmich AndAlso Not ImmichService.IsConfigured Then Return False
            If Not isImmich AndAlso Not File.Exists(filePath) Then Return False
            Try
                Return LibraryService.Instance.NeedsFaceScan(filePath, ScanStamp(filePath, isImmich))
            Catch ex As Exception
                DiagnosticLogService.LogException("Gesichter.NeedsScan", ex)
                Return False
            End Try
        End Function

        ''' <summary>Dekodiert ein Bild fuer die Suche - AUFRECHT.
        '''
        ''' SKBitmap.Decode liefert die Bildpunkte so, wie sie in der Datei liegen, und laesst das
        ''' EXIF-Feld fuer die Drehung unbeachtet. Ein Hochformat vom Handy wurde damit LIEGEND
        ''' durchsucht; die Erkennung sucht aufrecht stehende Gesichter und fand darauf schlicht
        ''' keine - ohne Fehler, ohne Meldung, das Bild galt danach als erledigt. Deshalb dieselbe
        ''' Korrektur wie ueberall sonst in der Anwendung (ImageOrientationService).
        '''
        ''' Folge: die gespeicherten Boxen liegen im GEDREHTEN Bild. Wer sie wieder benutzt, muss
        ''' genauso dekodieren (siehe FacePanelService), und Vermerke aelterer Laeufe sind wertlos
        ''' geworden - dafuer steht die Fassung im Stempel (siehe ScanVersion).</summary>
        Private Shared Function DecodeForScan(filePath As String, isImmich As Boolean) As SKBitmap
            If isImmich Then Return DecodeImmichPreview(filePath)
            Return DecodeUprightForFaces(filePath)
        End Function

        ''' <summary>Fassung der Bildquelle fuer Formate, die Skia nicht selbst liest (RAW, HEIF,
        ''' JPEG XL, TIFF, PSD, ICO). Sie steht mit im Vermerk, und zwar NUR bei diesen Formaten:
        ''' bis zu ihr gingen sie durch SKBitmap.Decode, scheiterten und galten trotzdem als
        ''' durchsucht. Mit der Fassung im Vermerk kommen genau sie einmal neu dran, die uebrigen
        ''' Bilder nicht. Faellt eine Bibliothek weg oder kommt dazu (HEIF, JPEG XL), wechselt der
        ''' Vermerk mit und das Bild wird ebenfalls neu durchsucht.</summary>
        Private Const ConvertedSourceVersion As String = "src1"

        ''' <summary>Liest die Suche dieses Bild ueber einen Umweg statt direkt mit Skia? Dann gilt
        ''' fuer Suche, Ausschnitte und Bildgroesse dieselbe Quelle, siehe
        ''' <see cref="DecodeUprightForFaces"/>.</summary>
        Public Shared Function UsesConvertedSource(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Return RawPreviewService.IsSupportedRaw(filePath) OrElse ForeignImageDecoder.CanDecode(filePath)
        End Function

        ''' <summary>Das Bild, in dem Gesichter gesucht werden und in dessen Bildpunkten ihre
        ''' Kaesten liegen - AUFRECHT. EINE Stelle fuer Suche, Ausschnitte (FacePanelService) und
        ''' Bildgroesse der XMP-Regionen (<see cref="ReadConvertedSourceSize"/>): weichen sie
        ''' voneinander ab, sitzt jeder Kasten neben seinem Gesicht.
        '''
        ''' RAW ueber die GROESSTE EINGEBETTETE VORSCHAU, also das Bild, das die Kamera selbst daraus
        ''' gerechnet hat. Entwickelt wird nicht: das kostete je Bild fast eine Sekunde in der
        ''' Decode-Schleuse, und die Erkennung rechnet ohnehin auf 640 Punkten. Eine RAW ganz ohne
        ''' Vorschau bleibt damit unlesbar. Die Drehung kommt wie bei den Kacheln aus der RAW, wenn
        ''' die Vorschau selbst keine traegt (ImageOrientationService.RawPreviewOrigin).
        '''
        ''' HEIF, JPEG XL, TIFF, PSD und ICO ueber ihre eigenen Leser, die schon aufrecht liefern;
        ''' alles andere wie bisher direkt mit Skia samt EXIF-Drehung.</summary>
        Public Shared Function DecodeUprightForFaces(filePath As String) As SKBitmap
            If String.IsNullOrWhiteSpace(filePath) Then Return Nothing
            If RawPreviewService.IsSupportedRaw(filePath) Then
                Using stream = OpenRawFaceSource(filePath)
                    If stream Is Nothing Then Return Nothing
                    ' NICHT SKCodec.Create(Stream): der schliesst den Strom (siehe
                    ' ThumbnailCacheService.IsBigEnoughForTile).
                    Using data = SKData.CreateCopy(stream.ToArray())
                        Using codec = SKCodec.Create(data)
                            If codec Is Nothing Then Return Nothing
                            Dim origin = ImageOrientationService.RawPreviewOrigin(filePath, codec.EncodedOrigin,
                                                                                  codec.Info.Width, codec.Info.Height)
                            Return ApplyOrientationOwned(SKBitmap.Decode(codec), origin)
                        End Using
                    End Using
                End Using
            End If
            If ForeignImageDecoder.CanDecode(filePath) Then Return ForeignImageDecoder.TryDecode(filePath)
            Dim decoded = SKBitmap.Decode(filePath)
            If decoded Is Nothing Then Return Nothing
            Return ApplyOrientationOwned(decoded, ImageOrientationService.ReadOrigin(filePath))
        End Function

        ''' <summary>Wie <see cref="DecodeUprightForFaces"/> fuer eine RAW, aber gleich im Decoder
        ''' verkleinert: hoechstens auf <paramref name="wantedScale"/> der eingebetteten Vorschau,
        ''' nie darunter (ImageProcessor.DecodeCodecReduced). Fuer den Ausschnitt eines Gesichts, das
        ''' nur 88 Punkte gross gezeigt wird. <paramref name="scale"/> meldet den wirklichen Massstab,
        ''' denn die Kaesten liegen in Bildpunkten der ganzen Vorschau; 1, wenn keine kleinere Stufe
        ''' reicht oder der Codec keine kennt. Mit <paramref name="longEdge"/> gilt statt des
        ''' Massstabs diese lange Kante.</summary>
        Friend Shared Function DecodeRawUprightForFacesReduced(filePath As String, wantedScale As Double, ByRef scale As Double,
                                                               Optional longEdge As Integer = 0) As SKBitmap
            scale = 1
            If String.IsNullOrWhiteSpace(filePath) Then Return Nothing
            Using stream = OpenRawFaceSource(filePath)
                If stream Is Nothing Then Return Nothing
                ' NICHT SKCodec.Create(Stream), siehe DecodeUprightForFaces.
                Using data = SKData.CreateCopy(stream.ToArray())
                    Using codec = SKCodec.Create(data)
                        If codec Is Nothing Then Return Nothing
                        Dim info = codec.Info
                        Dim origin = ImageOrientationService.RawPreviewOrigin(filePath, codec.EncodedOrigin, info.Width, info.Height)
                        Dim minLongEdge = CInt(Math.Ceiling(Math.Max(info.Width, info.Height) * Math.Min(1.0, Math.Max(0.0, wantedScale))))
                        If longEdge > 0 Then minLongEdge = longEdge
                        Dim decoded = ImageProcessor.DecodeCodecReduced(codec, minLongEdge)
                        If decoded IsNot Nothing Then
                            ' Gleich in beiden Richtungen bis auf die Rundung der Achtelstufe; die
                            ' Drehung danach aendert ihn nicht.
                            scale = decoded.Width / CDbl(info.Width)
                        Else
                            decoded = SKBitmap.Decode(codec)
                        End If
                        Return ApplyOrientationOwned(decoded, origin)
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Die gedrehte Groesse des Bildes aus <see cref="DecodeUprightForFaces"/>, ohne es
        ''' zu dekodieren - fuer Formate, die Skia nicht selbst oeffnet. (0, 0), wo das ohne Decode
        ''' nicht geht (TIFF, PSD, ICO): dort entstehen dann keine XMP-Regionen, wie bisher.
        '''
        ''' Kein Weg durch die Decode-Schleuse: gelesen werden nur Kopfdaten und bei RAW die
        ''' eingebettete Vorschau, und gefragt wird auch beim Benennen aus der Oberflaeche.</summary>
        Public Shared Function ReadConvertedSourceSize(filePath As String) As (Width As Integer, Height As Integer)
            If String.IsNullOrWhiteSpace(filePath) Then Return (0, 0)
            Try
                If RawPreviewService.IsSupportedRaw(filePath) Then
                    Using stream = OpenRawFaceSource(filePath)
                        If stream Is Nothing Then Return (0, 0)
                        Using data = SKData.CreateCopy(stream.ToArray())
                            Using codec = SKCodec.Create(data)
                                If codec Is Nothing Then Return (0, 0)
                                Dim w = codec.Info.Width
                                Dim h = codec.Info.Height
                                Select Case ImageOrientationService.RawPreviewOrigin(filePath, codec.EncodedOrigin, w, h)
                                    Case SKEncodedOrigin.LeftTop, SKEncodedOrigin.RightTop,
                                         SKEncodedOrigin.RightBottom, SKEncodedOrigin.LeftBottom
                                        Return (h, w)
                                End Select
                                Return (w, h)
                            End Using
                        End Using
                    End Using
                End If
                If HeifDecodeService.IsSupportedHeif(filePath) AndAlso HeifDecodeService.CanRead(filePath) Then
                    Return HeifDecodeService.TryGetSize(filePath)
                End If
                If JxlDecodeService.IsSupportedJxl(filePath) AndAlso JxlDecodeService.IsAvailable Then
                    Return JxlDecodeService.TryGetSize(filePath)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Gesichter.Bildgroesse", ex)
            End Try
            Return (0, 0)
        End Function

        ''' <summary>Die Ausrichtung, die aus den GESPEICHERTEN Bildpunkten der Datei das aufrechte
        ''' Bild macht, fuer Bereiche anderer Programme, die sich auf die gespeicherten beziehen.
        ''' Bei einer RAW zaehlt der Container und nicht die Vorschau: die kann schon gedreht sein,
        ''' waehrend die Bereiche fuer den Sensor gelten. HEIF und JPEG XL: TopLeft, dort wird nicht
        ''' umgerechnet.</summary>
        Friend Shared Function ReadStoredOrigin(filePath As String) As SKEncodedOrigin
            If String.IsNullOrWhiteSpace(filePath) Then Return SKEncodedOrigin.TopLeft
            If Not RawPreviewService.IsSupportedRaw(filePath) Then
                Return If(UsesConvertedSource(filePath), SKEncodedOrigin.TopLeft, ImageOrientationService.ReadOrigin(filePath))
            End If
            Dim container = ImageOrientationService.RawContainerOrigin(filePath)
            If container <> SKEncodedOrigin.TopLeft Then Return container
            Using stream = OpenRawFaceSource(filePath)
                If stream Is Nothing Then Return SKEncodedOrigin.TopLeft
                Using data = SKData.CreateCopy(stream.ToArray())
                    Using codec = SKCodec.Create(data)
                        Return If(codec Is Nothing, SKEncodedOrigin.TopLeft, codec.EncodedOrigin)
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Die groesste eingebettete Vorschau einer RAW, ohne zu entwickeln.
        '''
        ''' Alle Wege werden gefragt und das groesste Bild genommen, nicht das erste brauchbare: so
        ''' kommt bei jedem Aufruf dieselbe Vorschau heraus, ganz gleich, wer fragt. Das ist die
        ''' Bedingung dafuer, dass die gespeicherten Kaesten zum Ausschnitt passen. Die Wege sind
        ''' dieselben wie bei der grossen Anzeige (RawPreviewService.ExtractPreviewWithFallback),
        ''' nur ohne dessen letzte Stufe, das Entwickeln.</summary>
        Private Shared Function OpenRawFaceSource(filePath As String) As MemoryStream
            Dim sources As New List(Of Func(Of MemoryStream)) From {
                Function() RawPreviewService.ExtractPreview(filePath),
                Function() RawDecodeService.TryExtractThumbnail(filePath)
            }
            ' DNG 1.7 traegt die grosse Vorschau als JPEG XL, die finden die beiden oben nicht.
            If String.Equals(Path.GetExtension(filePath), ".dng", StringComparison.OrdinalIgnoreCase) Then
                sources.Add(Function() DngJxlPreviewService.TryExtract(filePath))
            End If

            Dim best As MemoryStream = Nothing
            Dim bestArea As Long = 0
            For Each source In sources
                Dim candidate As MemoryStream = Nothing
                Try
                    candidate = source()
                Catch ex As Exception
                    DiagnosticLogService.LogException("Gesichter.RawVorschau", ex)
                End Try
                If candidate Is Nothing Then Continue For
                Dim area = PixelArea(candidate)
                If area > bestArea Then
                    best?.Dispose()
                    best = candidate
                    bestArea = area
                Else
                    candidate.Dispose()
                End If
            Next
            If best IsNot Nothing Then best.Position = 0
            Return best
        End Function

        ''' <summary>Breite mal Hoehe aus dem Kopf eines Bildstroms, 0 wenn er nicht lesbar ist.</summary>
        Private Shared Function PixelArea(stream As MemoryStream) As Long
            If stream Is Nothing OrElse stream.Length = 0 Then Return 0
            Try
                Using data = SKData.CreateCopy(stream.ToArray())
                    Using codec = SKCodec.Create(data)
                        If codec Is Nothing Then Return 0
                        Return CLng(codec.Info.Width) * codec.Info.Height
                    End Using
                End Using
            Catch
                Return 0
            Finally
                stream.Position = 0
            End Try
        End Function

        ''' <summary>Wirft zu kleine Gesichter weg, bevor sie ueberhaupt in die Bibliothek kommen.
        '''
        ''' Gemessen wird an der KUERZEREN Bildkante, nicht in Bildpunkten: 80 Punkte sind auf einem
        ''' 24-Megapixel-Foto ein Kopf in der dritten Reihe und auf einem Handyschnappschuss ein
        ''' Portraet. Die Prozentzahl meint auf jedem Bild dasselbe.
        '''
        ''' WARUM HIER und nicht in der Erkennung: <see cref="FaceDetectionService.Detect"/> soll
        ''' sagen, was im Bild IST. Was davon in die Bibliothek gehoert, ist eine Frage des
        ''' Geschmacks - wer auf einem Stadtfest die Umstehenden nicht in seiner Personenliste haben
        ''' will, stellt das ein, und die Erkennung bleibt davon unberuehrt.
        '''
        ''' Ab Werk 3 (gemessen, siehe AppSettingsService). Auf 0 gestellt bleibt alles, was die
        ''' Erkennung findet.</summary>
        Private Shared Function FilterBySize(faces As List(Of DetectedFace), source As SKBitmap) As List(Of DetectedFace)
            If faces Is Nothing OrElse faces.Count = 0 Then Return faces
            Dim prozent = AppSettingsService.Load().FaceMinimumSizePercent
            If prozent <= 0 OrElse source Is Nothing Then Return faces

            Dim kante = Math.Min(source.Width, source.Height)
            Dim grenze = kante * prozent / 100.0
            If grenze <= 0 Then Return faces
            Return faces.Where(Function(f) Math.Max(f.Width, f.Height) >= grenze).ToList()
        End Function

        ''' <summary>Holt die Vorschau eines Immich-Assets und dekodiert sie. Nothing, wenn der
        ''' Server nichts liefert; das Asset gilt dann NICHT als gescannt, der naechste Lauf fragt
        ''' wieder.</summary>
        Private Shared Function DecodeImmichPreview(pseudoPath As String) As SKBitmap
            Try
                Dim assetId As String = Nothing, fileName As String = Nothing
                If Not ImmichService.TryParsePseudoPath(pseudoPath, assetId, fileName) Then Return Nothing
                Dim bytes = ImmichService.GetPreviewBytesAsync(assetId).GetAwaiter().GetResult()
                If bytes Is Nothing OrElse bytes.Length = 0 Then Return Nothing
                ' Auch die Vorschau vom Server kann ein Drehfeld tragen, und dann liegen ihre
                ' Bildpunkte quer - dieselbe Falle wie bei einer Datei von der Platte.
                Dim origin As SKEncodedOrigin
                Using probe As New MemoryStream(bytes)
                    origin = ImageOrientationService.ReadOrigin(probe)
                End Using
                Return ApplyOrientationOwned(SKBitmap.Decode(bytes), origin)
            Catch ex As Exception
                DiagnosticLogService.LogException("Gesichter.ImmichVorschau", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Schreibt die BENANNTEN Personen der behandelten Immich-Assets als Stichworte
        ''' zurueck. Unbenannte Gruppen bleiben draussen - "Person 7" waere fuer niemanden ein
        ''' brauchbares Stichwort, und einmal geschrieben liesse es sich nur von Hand wieder los.
        '''
        ''' NUR AUF ANSAGE (Einstellung "Erkannte Personen nach Immich schreiben", ab Werk aus).
        ''' Der Server gehoert dem Benutzer: dort etwas hinzuschreiben aendert Daten ausserhalb
        ''' dieses Programms, und wer wen auf einem Foto erkannt hat, soll nicht als Nebenwirkung
        ''' eines Suchlaufs den Rechner verlassen.</summary>
        Private Shared Async Function WritePeopleBackToImmichAsync(paths As IReadOnlyList(Of String),
                                                                   token As CancellationToken) As Task(Of Integer)
            If Not ImmichService.IsConfigured Then Return 0
            If Not AppSettingsService.Load().ImmichWritePeopleTags Then Return 0
            Dim written = 0
            Try
                Dim library = LibraryService.Instance
                For Each filePath In paths
                    If token.IsCancellationRequested Then Exit For
                    If String.IsNullOrWhiteSpace(filePath) Then Continue For
                    If Not filePath.StartsWith("immich://", StringComparison.OrdinalIgnoreCase) Then Continue For

                    Dim assetId As String = Nothing, fileName As String = Nothing
                    If Not ImmichService.TryParsePseudoPath(filePath, assetId, fileName) Then Continue For

                    Dim names = library.GetPeopleForImage(filePath).
                                Where(Function(p) p.IsNamed).
                                Select(Function(p) p.Name).ToList()
                    If names.Count = 0 Then Continue For

                    written += Await ImmichService.WritePeopleAsTagsAsync(assetId, names, token).ConfigureAwait(False)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Gesichter.NachImmich", ex)
            End Try
            Return written
        End Function

    End Class

End Namespace
