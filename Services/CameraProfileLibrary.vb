Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Reflection
Imports System.Text
Imports System.Text.Json
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Ein Kameraprofil im Ordner, wie die Liste es braucht: nur der Kopf.</summary>
    Public NotInheritable Class CameraProfileEntry
        ''' <summary>Pfad unter dem Profilordner, mit "/" getrennt. So steht er im Rezept.</summary>
        Public Property RelativePath As String = ""
        Public Property FullPath As String = ""
        Public Property ProfileName As String = ""
        Public Property UniqueCameraModel As String = ""
        ''' <summary>Der gefaltete Kameraname (<see cref="CameraProfileLibrary.Fold"/>).</summary>
        Public Property CameraKey As String = ""
        ''' <summary>Was die Liste zeigt: der ProfileName, bei gleichem Namen mit anderem Inhalt
        ''' derselben Kamera mit dem Dateinamen in Klammern.</summary>
        Public Property DisplayName As String = ""
        Public Property Length As Long
        Public Property WriteTimeUtc As DateTime
        Public Property HasHueSatMap As Boolean
        Public Property HasLookTable As Boolean
        Public Property HasToneCurve As Boolean
    End Class

    ''' <summary>DIE KAMERAPROFILE DES NUTZERS: der Ordner CameraProfiles im Datenordner und ein frei
    ''' waehlbarer weiterer (AppSettings.CameraProfileFolder), beide mit Unterordnern, sodass ein
    ''' ganzer kopierter oder verlinkter Profilordner gelesen wird.
    '''
    ''' DAS EINLESEN liest je Datei nur den Kopf (<see cref="DcpProfileReader.ReadHeader"/>) und merkt
    ''' ihn nach Laenge und Schreibzeit; ein zweiter Lauf liest nur, was sich geaendert hat. Breitensuche
    ''' mit Grenzen (8 Ebenen, 50000 Eintraege, 20000 Profile); Verweise werden verfolgt, jeder Ordner
    ''' nur einmal ueber seinen aufgeloesten Pfad, versteckte Ordner bleiben aussen vor. Einmal beim
    ''' Start im Hintergrund (<see cref="StartLoading"/>), danach auf "Neu einlesen" oder nach einem
    ''' Wechsel der Ordner.
    '''
    ''' ZUSAMMENGELEGT wird nur innerhalb derselben Kamera: zwei Dateien mit gleichen rechnenden Daten, gleichem
    ''' Kameranamen und ProfileName sind ein Eintrag. Gleicher Name mit anderem Inhalt bekommt den
    ''' Dateinamen in Klammern. Schwestermodelle teilen oft gleiche Profile unter verschiedenem
    ''' Kameranamen; die bleiben getrennt, jedes bei seiner Kamera.
    '''
    ''' DIE ZUORDNUNG zu einer Datei vergleicht gefaltete Namen (nur Kleinbuchstaben und Ziffern) auf
    ''' GLEICHHEIT, nie als Anfang: eine EOS R bekommt nie das Profil einer EOS R5. Verglichen wird
    ''' gegen Marke plus Modell und Modell allein, aus LibRaws vereinheitlichtem Namen und aus der
    ''' Schreibweise der Datei, dazu andere Verkaufsnamen desselben Gehaeuses
    ''' (Resources/CameraProfileAliases.json).</summary>
    Public NotInheritable Class CameraProfileLibrary

        Private Sub New()
        End Sub

        Friend Const MaxDepth As Integer = 8
        Friend Const MaxEntries As Integer = 50000
        Friend Const MaxProfiles As Integer = 20000

        ''' <summary>Der Wert von ImageAdjustments.CameraProfile fuer das Profil, das eine DNG selbst
        ''' traegt (RawDecodeService.FileCameraProfile). Kein Pfad: ein Pfad unter dem Profilordner
        ''' beginnt nie mit einem Doppelpunkt.</summary>
        Public Const FileProfileKey As String = ":file"

        Public Shared Function IsFileProfileKey(value As String) As Boolean
            Return String.Equals(value, FileProfileKey, StringComparison.Ordinal)
        End Function

        ''' <summary>Der Wert von ImageAdjustments.CameraProfile fuer ein Profil, das nur mit seinem
        ''' Namen bekannt ist (crs:CameraProfile einer XMP): gesucht wird es bei jedem Entwickeln nach
        ''' ImageAdjustments.CameraProfileName unter den Profilen der Kamera (ResolveByName).</summary>
        Public Const NameProfileKey As String = ":name"

        Public Shared Function IsNameProfileKey(value As String) As Boolean
            Return String.Equals(value, NameProfileKey, StringComparison.Ordinal)
        End Function

        ''' <summary>Steht dieser Profilname fuer die Entwicklung ohne Profil (Resources/
        ''' CameraProfileAliases.json, defaultProfileNames)? Fehlt ein Profil dieses Namens, bleibt
        ''' es beim Standard ohne Hinweis.</summary>
        Public Shared Function IsDefaultReferenceName(name As String) As Boolean
            If String.IsNullOrWhiteSpace(name) Then Return False
            Return Aliases.DefaultNames.Any(Function(n) String.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Das Profil dieses Namens fuer die Kamera der Datei, oder Nothing.</summary>
        Public Shared Function ResolveByName(name As String, path As String) As CameraProfileEntry
            If String.IsNullOrWhiteSpace(name) OrElse String.IsNullOrWhiteSpace(path) Then Return Nothing
            Return FindByName(name, CameraKeysForFile(path))
        End Function

        ''' <summary>Wie <see cref="ResolveByName"/>, aber nur, wenn genau ein Profil dieses Namens
        ''' fuer die Kamera da ist (gleicher Name mit anderem Inhalt: Nothing).</summary>
        Public Shared Function ResolveByNameUnique(name As String, path As String) As CameraProfileEntry
            If String.IsNullOrWhiteSpace(name) OrElse String.IsNullOrWhiteSpace(path) Then Return Nothing
            Dim matches = ProfilesFor(CameraKeysForFile(path)).
                Where(Function(e) String.Equals(e.ProfileName, name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList()
            Return If(matches.Count = 1, matches(0), Nothing)
        End Function

        ''' <summary>Ein eingelesener Stand; wird als Ganzes ersetzt, nie veraendert.</summary>
        Private NotInheritable Class Snapshot
            Friend Folders As String() = Array.Empty(Of String)()
            Friend Entries As New List(Of CameraProfileEntry)()
            Friend ByCamera As New Dictionary(Of String, List(Of CameraProfileEntry))(StringComparer.Ordinal)
            Friend ByRelativePath As New Dictionary(Of String, CameraProfileEntry)(StringComparer.Ordinal)
            Friend Unusable As Integer
            ''' Ergebnisse von Resolve fuer umgezogene oder fehlende Profile, unter _memoLock.
            Friend Resolved As New Dictionary(Of String, CameraProfileEntry)(StringComparer.Ordinal)
            Friend LimitReached As Boolean
        End Class

        ''' <summary>Der gemerkte Kopf einer Datei, nach Laenge und Schreibzeit.</summary>
        Private NotInheritable Class HeaderMemo
            Friend Length As Long
            Friend WriteTimeUtc As DateTime
            Friend Header As DcpProfile
            Friend [Error] As String
        End Class

        Private Shared _snapshot As Snapshot
        Private Shared _loadTask As Task
        Private Shared _foldersOverride As String()
        Private Shared ReadOnly _loadGate As New Object()
        Private Shared ReadOnly _reloadGate As New Object()
        Private Shared ReadOnly _headers As New Dictionary(Of String, HeaderMemo)(StringComparer.Ordinal)
        Private Shared ReadOnly _digests As New Dictionary(Of String, (Length As Long, Time As DateTime, Digest As String))(StringComparer.Ordinal)
        Private Shared ReadOnly _full As New Dictionary(Of String, DcpProfile)(StringComparer.Ordinal)
        Private Shared ReadOnly _fullOrder As New LinkedList(Of String)()
        Private Const FullLimit As Integer = 16
        Private Shared ReadOnly _memoLock As New Object()

        ''' <summary>Zaehlt jedes Verwerfen der Merker (ForgetMemos), unter _memoLock. Ein Lesen,
        ''' das vor dem Verwerfen begann, traegt sein Ergebnis danach nicht mehr ein: es koennte die
        ''' alte Datei gelesen haben, und unter gleicher Laenge und Schreibzeit gaelte es sonst
        ''' weiter, obwohl "Neu einlesen" genau das verwerfen sollte.</summary>
        Private Shared _memoGeneration As Integer

        ''' <summary>Nach jedem Einlesen, auf dem Faden des Einlesens.</summary>
        Public Shared Event Changed As EventHandler

        ''' <summary>Die Ordner, aus denen gelesen wird: zuerst der im Datenordner, dann der gewaehlte.</summary>
        Public Shared ReadOnly Property Folders As String()
            Get
                Dim forced = Volatile.Read(_foldersOverride)
                If forced IsNot Nothing Then Return forced
                Dim list As New List(Of String) From {AppFolders.CameraProfilesFolder}
                Dim extra = AppSettingsService.Load().CameraProfileFolder
                If Not String.IsNullOrWhiteSpace(extra) Then
                    Try
                        Dim full = Path.GetFullPath(extra)
                        If Not list.Contains(full, StringComparer.Ordinal) Then list.Add(full)
                    Catch
                    End Try
                End If
                Return list.ToArray()
            End Get
        End Property

        ''' <summary>Nur fuer den Pruefstand: liest aus diesen Ordnern statt aus den eingestellten.
        ''' Nothing kehrt zu den eingestellten zurueck. Liest sofort neu.</summary>
        Friend Shared Sub UseFolders(folderPaths As String())
            Volatile.Write(_foldersOverride, folderPaths)
            Reload()
        End Sub

        Public Shared Sub StartLoading()
            SyncLock _loadGate
                If _loadTask IsNot Nothing OrElse _snapshot IsNot Nothing Then Return
                _loadTask = Task.Run(Sub() Reload())
            End SyncLock
        End Sub

        ''' <summary>Liest ausdruecklich neu ein ("Neu einlesen" in den Einstellungen) und verwirft
        ''' dabei alle Merker nach Laenge und Schreibzeit (Koepfe, Fingerabdruecke, ganze Profile,
        ''' Profile der DNGs): ein Profil, das durch eine gleich grosse Datei mit beibehaltener Zeit
        ''' ersetzt wurde (Entpacken eines Archivs), wird danach neu gelesen. Gehasht wird dabei nicht
        ''' bei jedem Zugriff, nur hier.</summary>
        Public Shared Function ReloadAsync() As Task
            Dim run = Task.Run(Sub()
                                   ForgetMemos()
                                   Reload()
                               End Sub)
            SyncLock _loadGate
                _loadTask = run
            End SyncLock
            Return run
        End Function

        ''' <summary>Wartet ein laufendes Einlesen ab und liest beim ersten Mal oder nach einem
        ''' Wechsel der Ordner selbst.</summary>
        Public Shared Sub EnsureLoaded()
            Dim running As Task
            SyncLock _loadGate
                running = _loadTask
            End SyncLock
            If running IsNot Nothing AndAlso Not running.IsCompleted Then
                Try
                    running.Wait()
                Catch ex As Exception
                    DiagnosticLogService.LogException("CameraProfileLibrary.Wait", ex)
                End Try
            End If
            Dim current = Volatile.Read(_snapshot)
            If current Is Nothing OrElse Not current.Folders.SequenceEqual(Folders, StringComparer.Ordinal) Then Reload()
        End Sub

        ''' <summary>Zahl der brauchbaren Profile, -1 solange nichts eingelesen ist.</summary>
        Public Shared ReadOnly Property ProfileCount As Integer
            Get
                Dim current = Volatile.Read(_snapshot)
                Return If(current Is Nothing, -1, current.Entries.Count)
            End Get
        End Property

        ''' <summary>Zahl der Kameras mit mindestens einem Profil.</summary>
        Public Shared ReadOnly Property CameraCount As Integer
            Get
                Dim current = Volatile.Read(_snapshot)
                Return If(current Is Nothing, 0, current.ByCamera.Count)
            End Get
        End Property

        ''' <summary>Zahl der Dateien, die sich nicht als Profil lesen liessen.</summary>
        Public Shared ReadOnly Property UnusableCount As Integer
            Get
                Dim current = Volatile.Read(_snapshot)
                Return If(current Is Nothing, 0, current.Unusable)
            End Get
        End Property

        Friend Shared Sub ForgetMemos()
            SyncLock _memoLock
                _memoGeneration += 1
                _headers.Clear()
                _digests.Clear()
                _full.Clear()
                _fullOrder.Clear()
            End SyncLock
            RawDecodeService.ForgetCameraProfileMemos()
        End Sub

        Private Shared Sub Reload()
            SyncLock _reloadGate
                Dim wanted = Folders
                Dim built = Scan(wanted)
                Volatile.Write(_snapshot, built)
                DiagnosticLogService.LogAlways("CameraProfileLibrary",
                    $"{built.Entries.Count} Profile fuer {built.ByCamera.Count} Kameras, {built.Unusable} unbrauchbar" &
                    If(built.LimitReached, ", Grenze der Suche erreicht", ""))
            End SyncLock
            Try
                RaiseEvent Changed(Nothing, EventArgs.Empty)
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileLibrary.Changed", ex)
            End Try
        End Sub

        ''' <summary>Die Breitensuche ueber die Ordner. Friend fuer den Pruefstand.</summary>
        Friend Shared Function ScanFiles(folders As String(), ByRef limitReached As Boolean) As List(Of (Root As String, File As String))
            Dim result As New List(Of (Root As String, File As String))()
            Dim visited As New HashSet(Of String)(StringComparer.Ordinal)
            Dim seen = 0
            limitReached = False
            For Each root In folders
                If String.IsNullOrWhiteSpace(root) OrElse Not Directory.Exists(root) Then Continue For
                Dim queue As New Queue(Of (Dir As String, Depth As Integer))()
                queue.Enqueue((root, 0))
                While queue.Count > 0
                    Dim item = queue.Dequeue()
                    Dim canonical = CanonicalDirectory(item.Dir)
                    If canonical Is Nothing OrElse Not visited.Add(canonical) Then Continue While
                    Dim children As IEnumerable(Of String)
                    Try
                        children = Directory.EnumerateFileSystemEntries(item.Dir).OrderBy(Function(p) p, StringComparer.Ordinal).ToList()
                    Catch
                        Continue While
                    End Try
                    For Each child In children
                        seen += 1
                        If seen > MaxEntries OrElse result.Count >= MaxProfiles Then
                            limitReached = True
                            Return result
                        End If
                        Dim name = Path.GetFileName(child)
                        If name.StartsWith(".", StringComparison.Ordinal) Then Continue For
                        If Directory.Exists(child) Then
                            If item.Depth < MaxDepth Then queue.Enqueue((child, item.Depth + 1)) Else limitReached = True
                        ElseIf name.EndsWith(".dcp", StringComparison.OrdinalIgnoreCase) Then
                            result.Add((root, child))
                        End If
                    Next
                End While
            Next
            Return result
        End Function

        ''' <summary>Der Ordner mit aufgeloesten Verweisen, oder Nothing.</summary>
        Private Shared Function CanonicalDirectory(path As String) As String
            Try
                Dim info As New DirectoryInfo(path)
                Dim target = info.ResolveLinkTarget(returnFinalTarget:=True)
                Dim full = If(target IsNot Nothing, target.FullName, info.FullName)
                ' Auch ein Verweis weiter oben im Pfad: der echte Pfad entscheidet.
                Dim real = IO.Path.GetFullPath(full)
                Return real.TrimEnd(IO.Path.DirectorySeparatorChar)
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function Scan(folders As String()) As Snapshot
            Dim snap As New Snapshot With {.Folders = folders}
            Dim limit As Boolean
            Dim files = ScanFiles(folders, limit)
            snap.LimitReached = limit
            Dim candidates As New List(Of CameraProfileEntry)()
            For Each item In files
                Dim header = HeaderFor(item.File)
                If header Is Nothing Then
                    snap.Unusable += 1
                    Continue For
                End If
                Dim info As New FileInfo(item.File)
                Dim relative = IO.Path.GetRelativePath(item.Root, item.File).Replace(IO.Path.DirectorySeparatorChar, "/"c)
                candidates.Add(New CameraProfileEntry With {
                    .RelativePath = relative,
                    .FullPath = item.File,
                    .ProfileName = If(String.IsNullOrWhiteSpace(header.ProfileName), IO.Path.GetFileNameWithoutExtension(item.File), header.ProfileName),
                    .UniqueCameraModel = header.UniqueCameraModel,
                    .CameraKey = Fold(header.UniqueCameraModel),
                    .Length = info.Length,
                    .WriteTimeUtc = info.LastWriteTimeUtc,
                    .HasHueSatMap = header.HasHueSatMap,
                    .HasLookTable = header.HasLookTable,
                    .HasToneCurve = header.HasToneCurve})
            Next

            ' Inhaltsgleiche Profile (gleiche rechnende Daten, DcpProfileReader.ContentDigest) derselben
            ' Kamera und desselben Namens zusammenlegen; gelesen wird nur, wo Kamera und Name gleich sind.
            Dim kept As New List(Of CameraProfileEntry)()
            For Each group In candidates.GroupBy(Function(c) c.CameraKey & vbTab & c.ProfileName.ToLowerInvariant())
                Dim members = group.ToList()
                If members.Count = 1 Then
                    kept.Add(members(0))
                    Continue For
                End If
                Dim digests As New HashSet(Of String)(StringComparer.Ordinal)
                For Each member In members
                    Dim digest = DigestFor(member)
                    If digest.Length = 0 OrElse digests.Add(digest) Then kept.Add(member)
                Next
            Next

            ' Gleicher Name, anderer Inhalt, gleiche Kamera: der Dateiname in Klammern.
            For Each group In kept.GroupBy(Function(c) c.CameraKey & vbTab & c.ProfileName.ToLowerInvariant())
                Dim members = group.ToList()
                For Each member In members
                    member.DisplayName = If(members.Count > 1,
                                            $"{member.ProfileName} ({IO.Path.GetFileName(member.FullPath)})",
                                            member.ProfileName)
                Next
            Next

            For Each entry In kept.OrderBy(Function(e) e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                snap.Entries.Add(entry)
                ' Bei gleichem Pfad unter zwei Ordnern gilt der erste (der im Datenordner).
                If Not snap.ByRelativePath.ContainsKey(entry.RelativePath) Then snap.ByRelativePath(entry.RelativePath) = entry
                If entry.CameraKey.Length = 0 Then Continue For
                Dim list As List(Of CameraProfileEntry) = Nothing
                If Not snap.ByCamera.TryGetValue(entry.CameraKey, list) Then
                    list = New List(Of CameraProfileEntry)()
                    snap.ByCamera(entry.CameraKey) = list
                End If
                list.Add(entry)
            Next
            Return snap
        End Function

        ''' <summary>Der Kopf einer Datei aus dem Gedaechtnis, wenn Laenge und Schreibzeit gleich sind,
        ''' sonst frisch gelesen. Nothing fuer eine Datei, die kein brauchbares Profil ist.</summary>
        Private Shared Function HeaderFor(file As String) As DcpProfile
            Dim info As FileInfo
            Try
                info = New FileInfo(file)
                If Not info.Exists Then Return Nothing
            Catch
                Return Nothing
            End Try
            Dim generation As Integer
            SyncLock _memoLock
                generation = _memoGeneration
                Dim memo As HeaderMemo = Nothing
                If _headers.TryGetValue(file, memo) AndAlso memo.Length = info.Length AndAlso memo.WriteTimeUtc = info.LastWriteTimeUtc Then
                    Return memo.Header
                End If
            End SyncLock
            Dim fresh As New HeaderMemo With {.Length = info.Length, .WriteTimeUtc = info.LastWriteTimeUtc}
            Try
                fresh.Header = DcpProfileReader.ReadHeader(file)
            Catch ex As DcpProfileException
                fresh.Error = ex.Message
                DiagnosticLogService.LogAlways("CameraProfileLibrary", ex.Message)
            End Try
            SyncLock _memoLock
                If generation = _memoGeneration Then _headers(file) = fresh
            End SyncLock
            Return fresh.Header
        End Function

        ''' <summary>Der Fingerabdruck eines Eintrags ueber die rechnenden Daten (DcpProfileReader.ContentDigest), gemerkt nach Laenge und
        ''' Schreibzeit. "" wenn sie sich nicht lesen laesst.</summary>
        Public Shared Function DigestFor(entry As CameraProfileEntry) As String
            If entry Is Nothing Then Return ""
            Dim info As FileInfo
            Try
                info = New FileInfo(entry.FullPath)
                If Not info.Exists Then Return ""
            Catch
                Return ""
            End Try
            Dim generation As Integer
            SyncLock _memoLock
                generation = _memoGeneration
                Dim memo As (Length As Long, Time As DateTime, Digest As String) = Nothing
                If _digests.TryGetValue(entry.FullPath, memo) AndAlso memo.Length = info.Length AndAlso memo.Time = info.LastWriteTimeUtc Then
                    Return memo.Digest
                End If
            End SyncLock
            Dim digest = ""
            Try
                digest = DcpProfileReader.ReadFile(entry.FullPath).Digest
            Catch ex As DcpProfileException
                DiagnosticLogService.LogAlways("CameraProfileLibrary", ex.Message)
            End Try
            SyncLock _memoLock
                If generation = _memoGeneration Then _digests(entry.FullPath) = (info.Length, info.LastWriteTimeUtc, digest)
            End SyncLock
            Return digest
        End Function

        ''' <summary>Das ganze Profil eines Eintrags, gemerkt nach Fingerabdruck (die letzten
        ''' sechzehn). Nothing, wenn es sich nicht lesen laesst.</summary>
        Public Shared Function LoadFull(entry As CameraProfileEntry) As DcpProfile
            If entry Is Nothing Then Return Nothing
            Dim digest = DigestFor(entry)
            If digest.Length = 0 Then Return Nothing
            SyncLock _memoLock
                Dim known As DcpProfile = Nothing
                If _full.TryGetValue(digest, known) Then
                    _fullOrder.Remove(digest)
                    _fullOrder.AddFirst(digest)
                    Return known
                End If
            End SyncLock
            Dim profile As DcpProfile
            Try
                profile = DcpProfileReader.ReadFile(entry.FullPath)
            Catch ex As DcpProfileException
                DiagnosticLogService.LogAlways("CameraProfileLibrary", ex.Message)
                Return Nothing
            End Try
            ' Zwischen Fingerabdruck und Lesen geaendert: der Inhalt zaehlt.
            If Not String.Equals(profile.Digest, digest, StringComparison.Ordinal) Then Return Nothing
            SyncLock _memoLock
                _full(digest) = profile
                _fullOrder.Remove(digest)
                _fullOrder.AddFirst(digest)
                While _fullOrder.Count > FullLimit
                    _full.Remove(_fullOrder.Last.Value)
                    _fullOrder.RemoveLast()
                End While
            End SyncLock
            Return profile
        End Function

        ''' <summary>Das Profil eines Rezepts: der Eintrag unter dem Pfad, wenn sein Inhalt noch der
        ''' gespeicherte ist; sonst ein anderer Eintrag mit genau diesem Inhalt (umbenannt oder
        ''' verschoben). Nothing, wenn es fehlt oder sich geaendert hat; dann entwickelt das Bild im
        ''' Standard, mit Hinweis. Ohne gespeicherten Fingerabdruck zaehlt der Pfad allein.</summary>
        Public Shared Function Resolve(relativePath As String, digest As String, Optional profileName As String = "") As CameraProfileEntry
            If String.IsNullOrWhiteSpace(relativePath) Then Return Nothing
            EnsureLoaded()
            Dim current = Volatile.Read(_snapshot)
            If current Is Nothing Then Return Nothing
            Dim entry As CameraProfileEntry = Nothing
            If current.ByRelativePath.TryGetValue(relativePath, entry) Then
                If String.IsNullOrEmpty(digest) OrElse String.Equals(DigestFor(entry), digest, StringComparison.OrdinalIgnoreCase) Then Return entry
            End If
            If String.IsNullOrEmpty(digest) Then Return Nothing
            ' Umgezogen: derselbe Inhalt unter einem anderen Pfad. Gesucht wird nur unter Dateien
            ' gleichen Namens oder Profilen gleichen ProfileNames, sonst hiesse jedes fehlende
            ' Profil, den ganzen Ordner zu hashen; das Ergebnis gilt bis zum naechsten Einlesen.
            Dim memoKey = relativePath & vbTab & digest
            SyncLock _memoLock
                Dim known As CameraProfileEntry = Nothing
                If current.Resolved.TryGetValue(memoKey, known) Then Return known
            End SyncLock
            Dim fileName = relativePath.Substring(relativePath.LastIndexOf("/"c) + 1)
            Dim found As CameraProfileEntry = Nothing
            For Each candidate In current.Entries
                Dim sameFile = String.Equals(IO.Path.GetFileName(candidate.FullPath), fileName, StringComparison.OrdinalIgnoreCase)
                Dim sameName = Not String.IsNullOrWhiteSpace(profileName) AndAlso
                               String.Equals(candidate.ProfileName, profileName.Trim(), StringComparison.OrdinalIgnoreCase)
                If Not sameFile AndAlso Not sameName Then Continue For
                If String.Equals(DigestFor(candidate), digest, StringComparison.OrdinalIgnoreCase) Then
                    found = candidate
                    Exit For
                End If
            Next
            SyncLock _memoLock
                current.Resolved(memoKey) = found
            End SyncLock
            Return found
        End Function

        ''' <summary>Die Profile, die zu einer Kamera passen, nach Anzeigenamen sortiert.</summary>
        Public Shared Function ProfilesFor(cameraKeys As IEnumerable(Of String)) As List(Of CameraProfileEntry)
            EnsureLoaded()
            Dim current = Volatile.Read(_snapshot)
            Dim result As New List(Of CameraProfileEntry)()
            If current Is Nothing OrElse cameraKeys Is Nothing Then Return result
            Dim seen As New HashSet(Of CameraProfileEntry)()
            For Each key In cameraKeys
                Dim list As List(Of CameraProfileEntry) = Nothing
                If current.ByCamera.TryGetValue(key, list) Then
                    For Each e In list
                        If seen.Add(e) Then result.Add(e)
                    Next
                End If
            Next
            result.Sort(Function(a, b) StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName))
            Return result
        End Function

        ''' <summary>Das Profil gleichen Namens fuer eine Kamera (Kopieren, Vorlagen, Stapel), oder
        ''' Nothing. Gleicher ProfileName ohne Ruecksicht auf Gross und Klein.</summary>
        Public Shared Function FindByName(profileName As String, cameraKeys As IEnumerable(Of String)) As CameraProfileEntry
            If String.IsNullOrWhiteSpace(profileName) Then Return Nothing
            Return ProfilesFor(cameraKeys).FirstOrDefault(Function(e) String.Equals(e.ProfileName, profileName.Trim(), StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Die gefalteten Namen einer Datei, unter denen ein Profil passt: aus LibRaws
        ''' vereinheitlichtem Namen und aus der Datei, je Marke plus Modell, Modell allein und erstes
        ''' Wort der Marke plus Modell, dazu andere Verkaufsnamen desselben Gehaeuses und
        ''' gleichbedeutende Marken.</summary>
        Public Shared Function CameraKeysFor(make As String, model As String,
                                             normalizedMake As String, normalizedModel As String) As List(Of String)
            Dim keys As New List(Of String)()
            Dim AddKey As Action(Of String) = Sub(text As String)
                                                  Dim k = Fold(text)
                                                  If k.Length > 0 AndAlso Not keys.Contains(k) Then keys.Add(k)
                                              End Sub
            For Each pair In {(normalizedMake, normalizedModel), (make, model)}
                Dim mk = If(pair.Item1, "").Trim()
                Dim md = If(pair.Item2, "").Trim()
                If md.Length = 0 Then Continue For
                AddKey(mk & md)
                AddKey(md)
                Dim firstWord = mk.Split({" "c, ","c}, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                If firstWord IsNot Nothing Then AddKey(firstWord & md)
                ' Gleichbedeutende Marken: dasselbe Modell unter der anderen.
                For Each group In Aliases.Makers
                    If group.Any(Function(g) Fold(g) = Fold(mk) OrElse (firstWord IsNot Nothing AndAlso Fold(g) = Fold(firstWord))) Then
                        For Each other In group
                            AddKey(other & md)
                        Next
                    End If
                Next
            Next
            ' Andere Verkaufsnamen: jede Gruppe, die einen der Schluessel traegt, bringt alle ihre.
            For Each group In Aliases.Models
                If group.Any(Function(g) keys.Contains(Fold(g))) Then
                    For Each other In group
                        AddKey(other)
                    Next
                End If
            Next
            Return keys
        End Function

        ''' <summary>Die Schluessel der Kamera einer Datei, aus LibRaws Kopfdaten. Liest die Datei, gehoert
        ''' also nicht auf den Anzeigefaden. Leer, wenn die Datei keine Kamera nennt.</summary>
        Public Shared Function CameraKeysForFile(path As String) As List(Of String)
            Try
                Dim meta = RawDecodeService.ReadFileMetadata(path)
                If meta Is Nothing Then Return New List(Of String)()
                Return CameraKeysFor(meta.Make, meta.Model, meta.NormalizedMake, meta.NormalizedModel)
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileLibrary.CameraKeysForFile", ex)
                Return New List(Of String)()
            End Try
        End Function

        ''' <summary>Gefaltet: nur Buchstaben und Ziffern, klein.</summary>
        Public Shared Function Fold(text As String) As String
            If String.IsNullOrEmpty(text) Then Return ""
            Dim sb As New StringBuilder(text.Length)
            For Each c In text
                If Char.IsLetterOrDigit(c) Then sb.Append(Char.ToLowerInvariant(c))
            Next
            Return sb.ToString()
        End Function

        ''' <summary>Die Verkaufsnamen aus Resources/CameraProfileAliases.json.</summary>
        Private NotInheritable Class AliasTable
            Friend Makers As New List(Of String())()
            Friend DefaultNames As New List(Of String)()
            Friend Models As New List(Of String())()
        End Class

        Private Shared ReadOnly _aliases As New Lazy(Of AliasTable)(AddressOf LoadAliases)

        Private Shared ReadOnly Property Aliases As AliasTable
            Get
                Return _aliases.Value
            End Get
        End Property

        Private Shared Function LoadAliases() As AliasTable
            Dim table As New AliasTable()
            Try
                Dim assembly = GetType(CameraProfileLibrary).GetTypeInfo().Assembly
                Dim resourceName = assembly.GetManifestResourceNames().
                    FirstOrDefault(Function(n) n.EndsWith("CameraProfileAliases.json", StringComparison.OrdinalIgnoreCase))
                If resourceName Is Nothing Then Return table
                Using stream = assembly.GetManifestResourceStream(resourceName)
                    Using document = JsonDocument.Parse(stream)
                        Dim defaults As JsonElement
                        If document.RootElement.TryGetProperty("defaultProfileNames", defaults) Then
                            table.DefaultNames.AddRange(defaults.EnumerateArray().Select(Function(v) v.GetString()))
                        End If
                        For Each group In document.RootElement.GetProperty("makers").EnumerateArray()
                            table.Makers.Add(group.EnumerateArray().Select(Function(v) v.GetString()).ToArray())
                        Next
                        For Each group In document.RootElement.GetProperty("models").EnumerateArray()
                            table.Models.Add(group.EnumerateArray().Select(Function(v) v.GetString()).ToArray())
                        Next
                    End Using
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileLibrary.LoadAliases", ex)
            End Try
            Return table
        End Function

    End Class

End Namespace
