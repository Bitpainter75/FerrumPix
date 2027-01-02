Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports FerrumPix.Models

Namespace Services

    ''' <summary>Eine Aufnahme: eine Datei, ein RAW mit dem JPEG, das die Kamera daneben
    ''' geschrieben hat, oder das Bild eines Live Photos mit seinem Film. Die erste Datei fuehrt
    ''' (beim Paar das RAW, beim Live Photo das Bild).</summary>
    Public NotInheritable Class StackShot
        Public ReadOnly Property Files As New List(Of ImageItem)()

        Public ReadOnly Property Primary As ImageItem
            Get
                Return Files(0)
            End Get
        End Property

        Public ReadOnly Property TakenAt As DateTime?
            Get
                Return Primary.ExifDateTaken
            End Get
        End Property

        Public ReadOnly Property IsPair As Boolean
            Get
                Return Files.Count > 1
            End Get
        End Property
    End Class

    ''' <summary>Ein Stapel: eine Serie aus mehreren Aufnahmen, ein RAW+JPEG-Paar, oder beides.
    ''' Wird bei jedem Filterlauf neu gebildet; was ueber einen Lauf hinaus gilt (aufgeklappt oder
    ''' nicht), haengt am Schluessel.</summary>
    Public NotInheritable Class ImageStack
        ''' <summary>Pfad der ersten Datei der ersten Aufnahme. Bleibt stehen, solange die Serie
        ''' vorn nicht waechst - genug, um den Aufklappzustand ueber einen Filterlauf zu tragen.</summary>
        Public Property Key As String = ""
        Public ReadOnly Property Shots As New List(Of StackShot)()
        Public Property LeadShot As StackShot

        ''' <summary>Die Belichtungsreihen in dieser Serie, jede nach der Belichtung geordnet
        ''' (ExposureBracketService). Meist keine.</summary>
        Public Property Brackets As IReadOnlyList(Of List(Of StackShot)) = Array.Empty(Of List(Of StackShot))()

        ''' <summary>Steckt in der Serie eine Belichtungsreihe?</summary>
        Public ReadOnly Property HasExposureBracket As Boolean
            Get
                Return Brackets.Count > 0
            End Get
        End Property

        ''' <summary>Besteht die Serie nur aus Belichtungsreihen?</summary>
        Public ReadOnly Property IsExposureBracket As Boolean
            Get
                Return Brackets.Count > 0 AndAlso Brackets.Sum(Function(b) b.Count) = Shots.Count
            End Get
        End Property

        Public ReadOnly Property IsBurst As Boolean
            Get
                Return Shots.Count > 1
            End Get
        End Property

        Public ReadOnly Property HasPair As Boolean
            Get
                Return Shots.Any(Function(s) s.IsPair)
            End Get
        End Property

        Public ReadOnly Property FileCount As Integer
            Get
                Return Shots.Sum(Function(s) s.Files.Count)
            End Get
        End Property

        Public Iterator Function AllFiles() As IEnumerable(Of ImageItem)
            For Each shot In Shots
                For Each file In shot.Files
                    Yield file
                Next
            Next
        End Function

        Public Function ShotOf(item As ImageItem) As StackShot
            Return Shots.FirstOrDefault(Function(s) s.Files.Contains(item))
        End Function
    End Class

    ''' <summary>Bildet Stapel aus einer Bildliste: zuerst RAW+JPEG-Paare, dann Serien aus
    ''' Aufnahmen, die kurz hintereinander entstanden sind.
    '''
    ''' Gearbeitet wird nur mit dem, was am Element schon steht (Pfad, Aufnahmezeit, Kamera); kein
    ''' Dateizugriff. Fehlt die Aufnahmezeit, bildet die Datei keinen Stapel - sie kommt beim
    ''' Ordnerwechsel oft erst mit dem Hintergrundabgleich, und die Galerie rechnet danach neu.</summary>
    Public NotInheritable Class ImageStackService

        ''' <summary>Hoechster Abstand zweier aufeinanderfolgender Aufnahmen einer Serie. EXIF
        ''' fuehrt die Zeit in ganzen Sekunden; 1 heisst also: dieselbe oder die naechste Sekunde.</summary>
        Public Const BurstGapSeconds As Double = 1.0

        ''' <summary>Hoechster Abstand der Aufnahmezeit zwischen RAW und JPEG eines Paars. Die Kamera
        ''' schreibt beiden dieselbe Zeit; ein von Hand exportiertes JPEG traegt meist dieselbe
        ''' Aufnahmezeit auch, deshalb zaehlt zusaetzlich die Kamera.</summary>
        Public Const PairGapSeconds As Double = 2.0

        Private Shared ReadOnly CompanionExtensions As New HashSet(Of String)(
            {".jpg", ".jpeg", ".heic", ".heif", ".hif"}, StringComparer.OrdinalIgnoreCase)

        ''' <summary>Kann diese Datei der Endung nach die Begleitdatei einer RAW sein (JPEG oder
        ''' HEIF)? Ob sie es ist, entscheidet <see cref="IsCompanion"/>; die Zaehlung der Personen
        ''' braucht nur die Endung (siehe LibraryService.CountPhotos).</summary>
        Public Shared Function IsCompanionFormat(filePath As String) As Boolean
            Return Not String.IsNullOrEmpty(filePath) AndAlso CompanionExtensions.Contains(Path.GetExtension(filePath))
        End Function

        Private Sub New()
        End Sub

        ''' <summary>Darf die Datei in einen Stapel? Nur lokale Bilder; Serverelemente haben keinen
        ''' Ordner, in dem ein Nachbar liegen koennte, und Videos sind keine Aufnahmen einer Serie.</summary>
        Public Shared Function IsStackable(item As ImageItem) As Boolean
            Return item IsNot Nothing AndAlso item.IsImage AndAlso Not item.IsRemoteAsset AndAlso
                   Not item.IsTrashed AndAlso Not item.IsVideoFile AndAlso
                   Not String.IsNullOrEmpty(item.FilePath)
        End Function

        ''' <summary>Ist die Datei ein Ergebnis aus HDR, Fokusstapel oder Panorama
        ''' (<see cref="CaptureMode.Merged"/>) und damit keine eigene Aufnahme? Serien und die Ansicht
        ''' "Aehnliche Bilder" lassen es aus. Bekannt ist das, sobald die Metadaten der Datei gelesen sind.</summary>
        Public Shared Function IsMergedResult(item As ImageItem) As Boolean
            Return item IsNot Nothing AndAlso item.CaptureMode = CaptureMode.Merged
        End Function

        ''' <summary>Der Film eines Live Photos: die einzige Videodatei, die in einen Stapel darf,
        ''' und nur HINTER ihr Bild (<see cref="AttachLiveVideos"/>). Eine Aufnahme fuer sich ist
        ''' sie nie, also auch kein Glied einer Serie.</summary>
        Private Shared Function IsLiveVideo(item As ImageItem) As Boolean
            Return item IsNot Nothing AndAlso item.IsVideoFile AndAlso item.MotionKind = MotionKind.LivePhotoVideo AndAlso
                   LivePhotoService.IsPairCandidate(item)
        End Function

        ''' <summary>Haengt jeden Film eines Live Photos hinter die Aufnahme seines Bildes: gleicher
        ''' Ordner, gleicher Stamm, gleiche Kennung (LivePhotoService.PairItems). Das Bild fuehrt,
        ''' der Film liegt dahinter, bei RAW+JPEG mit Film als dritte Datei. Ein Film ohne Bild
        ''' bleibt, was er war: eine eigene Videokachel ausserhalb aller Stapel.</summary>
        Private Shared Sub AttachLiveVideos(items As IEnumerable(Of ImageItem), shots As List(Of StackShot))
            Dim videos = items.Where(AddressOf IsLiveVideo).ToList()
            If videos.Count = 0 Then Return
            Dim partners = LivePhotoService.PairItems(items)
            If partners.Count = 0 Then Return
            Dim shotOf As New Dictionary(Of ImageItem, StackShot)()
            For Each shot In shots
                For Each file In shot.Files
                    shotOf(file) = shot
                Next
            Next
            For Each video In videos
                Dim image As ImageItem = Nothing
                Dim target As StackShot = Nothing
                If Not partners.TryGetValue(video, image) OrElse Not shotOf.TryGetValue(image, target) Then Continue For
                target.Files.Add(video)
            Next
        End Sub

        ''' <summary>Die Stapel einer Liste. Mit <paramref name="acrossFolders"/> zeigt die Liste
        ''' einen Ordner samt allem darunter: Serien und Paare entstehen dann auch aus Dateien
        ''' verschiedener Ordner. Eine Kopie derselben Aufnahme (gleicher Dateiname, gleiche
        ''' Groesse) ist dabei keine zweite Ausloesung und kommt nicht in die Serie ihres
        ''' Originals.</summary>
        Public Shared Function Build(items As IEnumerable(Of ImageItem), Optional acrossFolders As Boolean = False) As List(Of ImageStack)
            Dim all = items.ToList()
            Dim candidates = all.Where(AddressOf IsStackable).ToList()
            Dim standalone As New HashSet(Of StackShot)()
            Dim shots = BuildShots(candidates, standalone, acrossFolders)
            ' Live Photo: der Film kommt hinter sein Bild, bevor Serien und Paare gebildet werden.
            ' Eine Aufnahme mit Film zaehlt damit als Paar und in einer Serie als EINE Aufnahme.
            AttachLiveVideos(all, shots)
            Dim stacks As New List(Of ImageStack)()

            ' Serien je Ordner und Kamera; zwei Gehaeuse, die in derselben Sekunde ausloesen, sind
            ' zwei Serien und keine. OHNE Kamera keine Serie: alle Bilder eines Ordners ohne Angabe
            ' teilten sonst denselben leeren Schluessel, und unabhaengige Bilder (Scans, Exporte,
            ' Bildschirmfotos) verschwaenden hinter einer Kachel, nur weil ihre Zeiten nah liegen.
            ' Auch keine Serie aus einer uebrigen Begleitdatei (RAW+JPG+HEIC): sie traegt denselben
            ' Namen und dieselbe Zeit wie das Paar, ist aber keine zweite Ausloesung. Sie steht
            ' einzeln im Raster.
            ' Ebenso ein zusammengefuegtes Ergebnis (IsMergedResult): es traegt Zeit, Kamera und
            ' Belichtung seiner Bezugsaufnahme, fiele mitten in deren Reihe und zerteilte sie, weil eine
            ' wiederholte Belichtung dort eine Reihe beendet (ExposureBracketService).
            Dim timed = shots.Where(Function(s) s.TakenAt.HasValue AndAlso Not standalone.Contains(s) AndAlso
                                                Not IsMergedResult(s.Primary) AndAlso
                                                Not String.IsNullOrWhiteSpace(s.Primary.ExifCamera)).
                GroupBy(Function(s) If(acrossFolders, If(s.Primary.ExifCamera, ""), SeriesKey(s.Primary)), StringComparer.OrdinalIgnoreCase)
            Dim inBurst As New HashSet(Of StackShot)()
            For Each group In timed
                ' Nach dem Pfad zuletzt: bei Kopien mit gleicher Zeit und gleichem Namen steht so
                ' in jedem Lauf dieselbe vorn, und die Aufnahmen eines Ordners bleiben beisammen.
                Dim pending = group.OrderBy(Function(s) s.TakenAt.Value).
                    ThenBy(Function(s) s.Primary.FileName, StringComparer.OrdinalIgnoreCase).
                    ThenBy(Function(s) s.Primary.FilePath, StringComparer.OrdinalIgnoreCase).ToList()
                ' Ueber Ordner hinweg in mehreren Durchgaengen: was als Kopie einer schon
                ' eingereihten Aufnahme uebrig bleibt, bildet im naechsten Durchgang seine eigene
                ' Serie. Ohne Kopien, und immer innerhalb eines Ordners, ist es genau einer.
                While pending.Count > 0
                    Dim copies As New List(Of StackShot)()
                    Dim run As New List(Of StackShot)()
                    For Each shot In pending
                        Dim candidate = shot
                        If acrossFolders AndAlso run.Any(Function(r) IsCopyOf(r.Primary, candidate.Primary)) Then
                            copies.Add(shot)
                            Continue For
                        End If
                        If run.Count > 0 AndAlso
                           ((shot.TakenAt.Value - run(run.Count - 1).TakenAt.Value).TotalSeconds > BurstGapSeconds OrElse
                            BothSingleShots(run(run.Count - 1), shot)) Then
                            If run.Count > 1 Then stacks.Add(NewStack(run)) : inBurst.UnionWith(run)
                            run = New List(Of StackShot)()
                        End If
                        run.Add(shot)
                    Next
                    If run.Count > 1 Then stacks.Add(NewStack(run)) : inBurst.UnionWith(run)
                    pending = copies
                End While
            Next

            ' Ein Paar ausserhalb einer Serie ist ein Stapel fuer sich.
            For Each shot In shots
                If shot.IsPair AndAlso Not inBurst.Contains(shot) Then stacks.Add(NewStack({shot}))
            Next
            Return stacks
        End Function

        ''' <summary>Die RAW+JPEG-Paare einer Liste, je Datei ihr Partner (in beide Richtungen).
        ''' Dieselbe Paarregel wie <see cref="Build"/>, ohne Serien: wer vor dem Stapeln filtert,
        ''' muss ein Paar als die EINE Kachel beurteilen, die es danach ist.</summary>
        Public Shared Function PairPartners(items As IEnumerable(Of ImageItem), Optional acrossFolders As Boolean = False) As Dictionary(Of ImageItem, ImageItem)
            Dim result As New Dictionary(Of ImageItem, ImageItem)()
            Dim all = items.ToList()
            Dim candidates = all.Where(AddressOf IsStackable).ToList()
            Dim shots = BuildShots(candidates, New HashSet(Of StackShot)(), acrossFolders)
            ' Bild und Film eines Live Photos sind ebenso EINE Kachel. Liegt der Film hinter einem
            ' RAW+JPEG-Paar, bleibt es hier beim Paar: die Liste kennt je Datei einen Partner.
            AttachLiveVideos(all, shots)
            For Each shot In shots
                If Not shot.IsPair Then Continue For
                result(shot.Files(0)) = shot.Files(1)
                result(shot.Files(1)) = shot.Files(0)
            Next
            Return result
        End Function

        ''' <summary>Der Name, den die andere Datei eines RAW+JPEG-Paares bekommt, wenn ihre Datei
        ''' umbenannt wird: der neue Stamm und die eigene Endung, kleingeschrieben wie bei jedem neu
        ''' vergebenen Namen. Sie bleibt in IHREM Ordner: mit einbezogenen Unterordnern liegen die
        ''' beiden nicht immer im selben.</summary>
        Public Shared Function PairTargetFor(partnerPath As String, newPath As String) As String
            Return IO.Path.Combine(FolderOf(partnerPath),
                                   IO.Path.GetFileNameWithoutExtension(newPath) & IO.Path.GetExtension(partnerPath).ToLowerInvariant())
        End Function

        ''' <summary>Sagt die Kamera bei beiden Aufnahmen "Einzelbild", sind sie keine Serie, auch
        ''' wenn sie in derselben Sekunde entstanden: zwei schnelle Einzelausloesungen sind zwei
        ''' Motive, die nicht hinter einer Kachel verschwinden sollen. Fehlt die Angabe bei einer
        ''' der beiden (Telefone, Bearbeitungen), entscheidet wie bisher allein die Zeit.</summary>
        Private Shared Function BothSingleShots(previous As StackShot, current As StackShot) As Boolean
            Return previous.Primary.CaptureMode = CaptureMode.SingleShot AndAlso
                   current.Primary.CaptureMode = CaptureMode.SingleShot
        End Function

        Private Shared Function NewStack(shots As IEnumerable(Of StackShot)) As ImageStack
            Dim stack As New ImageStack()
            stack.Shots.AddRange(shots)
            stack.Key = stack.Shots(0).Primary.FilePath
            stack.LeadShot = stack.Shots(0)
            stack.Brackets = ExposureBracketService.FindBrackets(stack.Shots)
            Return stack
        End Function

        Private Shared Function SeriesKey(item As ImageItem) As String
            Return FolderOf(item.FilePath) & "|" & If(item.ExifCamera, "")
        End Function

        Private Shared Function FolderOf(path As String) As String
            Return If(IO.Path.GetDirectoryName(path), "")
        End Function

        ''' <summary>Fasst RAW und JPEG derselben Aufnahme zusammen: gleicher Ordner, gleicher Name
        ''' ohne Endung, genau ein RAW, Aufnahmezeit bei beiden bekannt und hoechstens
        ''' <see cref="PairGapSeconds"/> auseinander, und, wo beide sie nennen, dieselbe Kamera.
        ''' Was davon abweicht, bleibt eine eigene Aufnahme - lieber ein Paar zu wenig als ein
        ''' fremdes JPEG, das hinter dem RAW verschwindet.</summary>
        Private Shared Function BuildShots(items As List(Of ImageItem), standalone As HashSet(Of StackShot),
                                           Optional acrossFolders As Boolean = False) As List(Of StackShot)
            Dim result As New List(Of StackShot)()
            Dim byName = items.GroupBy(Function(i) Path.Combine(FolderOf(i.FilePath), Path.GetFileNameWithoutExtension(i.FilePath)),
                                       StringComparer.OrdinalIgnoreCase)
            For Each group In byName
                Dim files = group.ToList()
                Dim raws = files.Where(Function(f) f.IsRawFile).ToList()
                If files.Count < 2 OrElse raws.Count <> 1 Then
                    For Each file In files
                        result.Add(SingleShot(file))
                    Next
                    Continue For
                End If

                ' Genau EINE Begleitdatei: die Kamera schreibt zu einem RAW ein JPEG oder ein HEIF,
                ' nicht beides. Liegen mehrere passende daneben (RAW+JPG+HEIC), ist mindestens eine
                ' davon nicht das Kamerabild - sie bleibt sichtbar als eigene Aufnahme, statt hinter
                ' dem RAW zu verschwinden. JPEG geht vor HEIF, bei Gleichstand die naehere Zeit.
                Dim raw = raws(0)
                Dim shot = SingleShot(raw)
                Dim companion = files.Where(Function(f) f IsNot raw AndAlso IsCompanion(raw, f)).
                    OrderBy(Function(f) CompanionRank(f)).
                    ThenBy(Function(f) Math.Abs((f.ExifDateTaken.Value - raw.ExifDateTaken.Value).TotalSeconds)).
                    ThenBy(Function(f) f.FilePath, StringComparer.OrdinalIgnoreCase).
                    FirstOrDefault()
                If companion IsNot Nothing Then shot.Files.Add(companion)
                For Each file In files
                    If file Is raw OrElse file Is companion Then Continue For
                    Dim leftover = SingleShot(file)
                    standalone.Add(leftover)
                    result.Add(leftover)
                Next
                result.Add(shot)
            Next
            If acrossFolders Then PairAcrossFolders(result, standalone)
            Return result
        End Function

        ''' <summary>Dieselbe Datei an zwei Orten: gleicher Dateiname und gleiche Groesse.</summary>
        Private Shared Function IsCopyOf(first As ImageItem, second As ImageItem) As Boolean
            Return first.FileSize = second.FileSize AndAlso
                   String.Equals(first.FileName, second.FileName, StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Paart ein RAW mit dem JPEG gleichen Namens aus einem ANDEREN Ordner, wenn im
        ''' eigenen Ordner keines lag (RAW oben, JPEG im Unterordner oder umgekehrt). Dieselbe
        ''' Paarregel wie im Ordner (Zeit, Kamera). Nur wenn es EINDEUTIG ist: genau eine passende
        ''' Begleitdatei fuer das RAW und genau ein passendes RAW fuer sie. Mehrere Kandidaten
        ''' sind Kopien oder fremde Bilder gleichen Namens, und dann bleibt jede Datei fuer sich.
        ''' Eine uebrige Begleitdatei neben einem schon vollstaendigen Paar kommt nicht in Frage.</summary>
        Private Shared Sub PairAcrossFolders(shots As List(Of StackShot), standalone As HashSet(Of StackShot))
            Dim open = shots.Where(Function(s) Not s.IsPair AndAlso Not standalone.Contains(s)).
                GroupBy(Function(s) Path.GetFileNameWithoutExtension(s.Primary.FilePath), StringComparer.OrdinalIgnoreCase).
                ToList()
            For Each group In open
                Dim raws = group.Where(Function(s) s.Primary.IsRawFile).ToList()
                Dim others = group.Where(Function(s) Not s.Primary.IsRawFile).ToList()
                If raws.Count = 0 OrElse others.Count = 0 Then Continue For
                For Each raw In raws
                    Dim current = raw
                    Dim matches = others.Where(Function(o) IsCompanion(current.Primary, o.Primary)).ToList()
                    If matches.Count <> 1 Then Continue For
                    Dim companion = matches(0)
                    If raws.Where(Function(r) IsCompanion(r.Primary, companion.Primary)).Count() <> 1 Then Continue For
                    raw.Files.Add(companion.Primary)
                    shots.Remove(companion)
                Next
            Next
        End Sub

        Private Shared Function SingleShot(item As ImageItem) As StackShot
            Dim shot As New StackShot()
            shot.Files.Add(item)
            Return shot
        End Function

        Private Shared Function CompanionRank(item As ImageItem) As Integer
            Select Case Path.GetExtension(item.FilePath).ToLowerInvariant()
                Case ".jpg", ".jpeg" : Return 0
                Case Else : Return 1
            End Select
        End Function

        Friend Shared Function IsCompanion(raw As ImageItem, other As ImageItem) As Boolean
            If Not CompanionExtensions.Contains(Path.GetExtension(other.FilePath)) Then Return False
            If Not raw.ExifDateTaken.HasValue OrElse Not other.ExifDateTaken.HasValue Then Return False
            If Math.Abs((raw.ExifDateTaken.Value - other.ExifDateTaken.Value).TotalSeconds) > PairGapSeconds Then Return False
            Dim rawCamera = If(raw.ExifCamera, "")
            Dim otherCamera = If(other.ExifCamera, "")
            If rawCamera.Length > 0 AndAlso otherCamera.Length > 0 AndAlso
               Not String.Equals(rawCamera, otherCamera, StringComparison.OrdinalIgnoreCase) Then Return False
            Return True
        End Function

        ''' <summary>Der Rang der Markierung einer Aufnahme: 2 behalten, 1 unmarkiert, 0 verworfen. Beim
        ''' Paar reicht die Markierung an einer der Dateien, Behalten geht vor Verwerfen.</summary>
        Private Shared Function MarkRank(shot As StackShot) As Integer
            If shot.Files.Any(Function(f) f.IsPicked) Then Return 2
            If shot.Files.Any(Function(f) f.IsRejected) Then Return 0
            Return 1
        End Function

        ''' <summary>Die Aufnahme, die fuer eine Belichtungsreihe vorn steht: die mittlere Stufe, und
        ''' ist sie verworfen, die naechstliegende nicht verworfene (bei gleichem Abstand die fruehere
        ''' in der Reihenfolge der Belichtung). Stecken mehrere Reihen in der Serie, zaehlt die erste,
        ''' die noch eine solche Stufe hat. Ist alles verworfen, bleibt die mittlere der ersten.</summary>
        Private Shared Function BracketLead(brackets As IReadOnlyList(Of List(Of StackShot))) As StackShot
            For Each bracket In brackets
                Dim steps = bracket
                Dim middle = steps.Count \ 2
                Dim usable = Enumerable.Range(0, steps.Count).
                    Where(Function(i) MarkRank(steps(i)) > 0).
                    OrderBy(Function(i) Math.Abs(i - middle)).ToList()
                If usable.Count > 0 Then Return steps(usable(0))
            Next
            Return brackets(0)(brackets(0).Count \ 2)
        End Function

        ''' <summary>Legt die fuehrende Aufnahme fest. Zuerst zaehlt die Markierung: Behaltenes vor
        ''' Unmarkiertem vor Verworfenem. In der besten Gruppe steht die schaerfste vorn, sobald fuer
        ''' jede ihrer Aufnahmen ein Wert vorliegt, sonst die erste. Solange nur ein Teil gemessen ist,
        ''' bleibt die erste vorn - sonst sprange die Kachel mit jedem fertigen Messwert.
        '''
        ''' Bei einer Belichtungsreihe steht die mittlere Stufe vorn (<see cref="BracketLead"/>): die
        ''' schaerfste waere dort eine beliebige, oft die dunkelste.</summary>
        ''' <param name="eyesClosed">Je Aufnahme der Serie (Reihenfolge von Shots), ob jemand die Augen
        ''' zu hat; solche kommen nur nach vorn, wenn es keine andere gibt. Nothing heisst: nicht
        ''' bekannt, es zaehlt allein die Schaerfe.</param>
        Public Shared Sub ChooseLead(stack As ImageStack, scoreOf As Func(Of ImageItem, Double?),
                                     Optional eyesClosed As Boolean() = Nothing)
            If stack Is Nothing OrElse stack.Shots.Count = 0 Then Return
            stack.LeadShot = stack.Shots(0)
            If Not stack.IsBurst Then Return
            If stack.IsExposureBracket Then
                stack.LeadShot = BracketLead(stack.Brackets)
                Return
            End If
            Dim ranks = stack.Shots.Select(Function(s) MarkRank(s)).ToList()
            Dim topRank = ranks.Max()
            Dim group = Enumerable.Range(0, ranks.Count).Where(Function(n) ranks(n) = topRank).ToList()
            Dim best = group(0)
            stack.LeadShot = stack.Shots(best)
            Dim scores = stack.Shots.Select(Function(s) scoreOf(s.Primary)).ToList()
            If group.Any(Function(n) Not scores(n).HasValue) Then Return
            For Each i In group.Skip(1)
                If eyesClosed IsNot Nothing AndAlso eyesClosed(i) <> eyesClosed(best) Then
                    If eyesClosed(best) Then best = i
                ElseIf scores(i).Value > scores(best).Value Then
                    best = i
                End If
            Next
            stack.LeadShot = stack.Shots(best)
        End Sub
    End Class

End Namespace
