Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Eine Datei oder ein Ordner auf dem Weg vom alten zum neuen Namen, ueber einen
    ''' versteckten Zwischennamen im selben Ordner. Oeffentliche Eigenschaften, weil der Schritt so im
    ''' Journal steht (<see cref="BatchRenameJournal"/>).</summary>
    Friend NotInheritable Class BatchRenameStep
        Public Property Source As String = ""
        Public Property Via As String = ""
        Public Property Target As String = ""
        Public Property IsFolder As Boolean
        ''' <summary>Groesse (Ordner: -1) und Aenderungszeit vor dem ersten Schritt. Ein Umbenennen
        ''' laesst beides, wie es ist; nach einem Absturz laesst sich daran erkennen, welche von zwei
        ''' getauschten Dateien unter einem Namen liegt.</summary>
        Public Property Length As Long
        Public Property WriteTicks As Long
        ''' <summary>Beim Zuruecknehmen liess sich die Datei nicht vom neuen Namen loesen.</summary>
        Public Property Stuck As Boolean
    End Class

    ''' <summary>Eine geteilte Begleitdatei ("foto.xmp" fuer foto.cr2 und foto.jpg), die an ihrem Ort
    ''' bleibt und am neuen Namen eine Kopie bekommt. Die einzige Kopie des ganzen Ablaufs, nie ein
    ''' Bild; sie entsteht, wenn alle Dateien ihren neuen Namen haben.</summary>
    Friend NotInheritable Class BatchRenameCopy
        ''' <summary>Wo die Vorlage NACH dem Umbenennen liegt.</summary>
        Public Property Source As String = ""
        Public Property Via As String = ""
        Public Property Target As String = ""
        ''' <summary>In diesem Lauf angelegt; steht nur im Speicher.</summary>
        <Text.Json.Serialization.JsonIgnore>
        Public Property Created As Boolean
    End Class

    ''' <summary>Ein gewaehltes Bild oder ein Ordner: was in Katalog, Vorschaubildern und Freigaben
    ''' vom alten auf den neuen Pfad umzieht.</summary>
    Friend NotInheritable Class BatchRenameMove
        Public Property OldPath As String = ""
        Public Property ViaPath As String = ""
        Public Property NewPath As String = ""
        Public Property IsFolder As Boolean
        ''' <summary>Der alte Pfad ist zugleich das Ziel eines anderen: die Eintraege gehen erst auf
        ''' den Zwischennamen, sonst ueberschriebe ein Tausch die des anderen.</summary>
        Public Property Detour As Boolean
    End Class

    ''' <summary>Der Stapel laesst sich so nicht umbenennen; es ist noch nichts geschehen.</summary>
    Friend NotInheritable Class BatchRenameConflictException
        Inherits IOException

        Public ReadOnly Property Lines As IReadOnlyList(Of String)

        Public Sub New(lines As IReadOnlyList(Of String))
            MyBase.New(String.Join(Environment.NewLine, lines))
            Me.Lines = lines
        End Sub
    End Class

    ''' <summary>
    ''' Der Plan eines Stapel-Umbenennens: ALLE Dateien, die ihren Namen aendern, samt Begleitdateien.
    ''' Er entsteht aus einer frisch gelesenen Liste jedes Ordners, bevor etwas geschieht, und
    ''' veraendert nichts.
    '''
    ''' GERECHNET WIRD MIT DEM STAND AM ENDE: ein Name, den der Stapel selbst frei macht, ist frei, in
    ''' welcher Reihenfolge auch immer. So geht ein Tausch (A wird B, B wird A) ebenso wie eine
    ''' Verschiebung um eine Nummer. Belegt ist, was danach noch daliegt, und was zwei Dateien des
    ''' Stapels zugleich wollen.
    '''
    ''' WELCHE BEGLEITER DAZUGEHOEREN, sagen dieselben Regeln wie beim einzelnen Umbenennen
    ''' (RawSidecarService.AccompanyMove): .fpxmp samt aufgehobenen Fassungen, .fpdnz, die angehaengte
    ''' XMP, .rrdata und .rrhistory, die Duplikate aus darktable. Was sich mehrere Dateien eines Stamms
    ''' teilen ("foto.xmp", .AAE, .acr), zieht um, wenn keine von ihnen am alten Stamm bleibt, sonst
    ''' bekommt das Ziel eine Kopie. Laege am Ziel danach noch ein anderes Bild desselben Stamms,
    ''' bekommt die XMP den eindeutigen Namen ("neu.cr2.xmp").
    '''
    ''' Ein Begleiter, der am Ziel keinen Platz hat, haelt den Stapel auf wie ein Bild.
    ''' </summary>
    Friend NotInheritable Class BatchRenamePlan

        Friend ReadOnly Steps As New List(Of BatchRenameStep)()
        Friend ReadOnly Copies As New List(Of BatchRenameCopy)()
        Friend ReadOnly Moves As New List(Of BatchRenameMove)()

        Private ReadOnly _conflicts As New List(Of String)()

        Private Sub New()
        End Sub

        ''' <summary>Plant den Stapel. Wirft <see cref="BatchRenameConflictException"/>, wenn etwas
        ''' entgegensteht, und den Fehler des Dateisystems, wenn sich ein Ordner nicht lesen laesst.</summary>
        Friend Shared Function Build(renames As IEnumerable(Of (Source As String, Target As String))) As BatchRenamePlan
            Dim plan As New BatchRenamePlan()
            Dim wanted As New List(Of (Source As String, Target As String))()
            For Each pair In renames
                If String.IsNullOrEmpty(pair.Source) OrElse String.IsNullOrEmpty(pair.Target) Then Continue For
                Dim source = Trimmed(pair.Source), target = Trimmed(pair.Target)
                ' Nur die Schreibweise zu aendern ist eine echte Umbenennung; derselbe Name nicht.
                If String.Equals(source, target, StringComparison.Ordinal) Then Continue For
                If Not PathIdentity.AreSame(Path.GetDirectoryName(source), Path.GetDirectoryName(target)) Then
                    Throw New InvalidOperationException("Stapel-Umbenennen bleibt im Ordner: " & target)
                End If
                wanted.Add((source, Path.Combine(Path.GetDirectoryName(source), Path.GetFileName(target))))
            Next
            For Each folderGroup In wanted.GroupBy(Function(r) Path.GetDirectoryName(r.Source), StringComparer.Ordinal)
                Dim folder As New FolderPlan(plan, folderGroup.Key)
                folder.Add(folderGroup.ToList())
            Next
            plan.RejectNested()
            If plan._conflicts.Count > 0 Then Throw New BatchRenameConflictException(plan._conflicts.Distinct().ToList())
            plan.MarkDetours()
            Return plan
        End Function

        ''' <summary>Ein Ordner und etwas darin: nach dem ersten Umbenennen stimmte der Pfad des
        ''' zweiten nicht mehr.</summary>
        Private Sub RejectNested()
            For Each outer In Moves.Where(Function(m) m.IsFolder)
                If Moves.Any(Function(inner) inner IsNot outer AndAlso PathIdentity.IsAncestorOrSelf(outer.OldPath, inner.OldPath)) Then
                    _conflicts.Add(Path.GetFileName(outer.OldPath) & ": " &
                                   LocalizationService.T("Ein Ordner und Dateien darin lassen sich nicht zusammen umbenennen."))
                End If
            Next
        End Sub

        ''' <summary>Verglichen wird ohne Endung: der Vermerk zur Stamm-XMP haengt nur am Stamm.</summary>
        Private Sub MarkDetours()
            Dim keyOf = Function(value As String, isFolder As Boolean) If(isFolder, value, Path.ChangeExtension(value, Nothing))
            Dim byTarget = Moves.ToLookup(Function(m) keyOf(m.NewPath, m.IsFolder), PathIdentity.Comparer)
            For Each move In Moves
                Dim current = move
                move.Detour = byTarget(keyOf(move.OldPath, move.IsFolder)).Any(Function(m) m IsNot current)
            Next
        End Sub

        Private Shared Function Trimmed(value As String) As String
            Return value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        End Function

        ''' <summary>Ein Bild des Stapels in seinem Ordner, nur mit Namen.</summary>
        Private NotInheritable Class Item
            Friend Source As String
            Friend Target As String
            Friend OldStem As String
            Friend NewStem As String
            Friend HasOwnXmp As Boolean
            Friend HasStemXmp As Boolean
        End Class

        ''' <summary>Die Arbeit an einem Ordner. Verglichen wird, wie das LAUFWERK vergleicht: eine
        ''' Windows-Freigabe unterscheidet Gross und Klein auch unter Linux nicht.</summary>
        Private NotInheritable Class FolderPlan
            Private ReadOnly _plan As BatchRenamePlan
            Private ReadOnly _folder As String
            Private ReadOnly _files As New List(Of String)()
            Private ReadOnly _folders As New HashSet(Of String)(StringComparer.Ordinal)
            Private _comparer As StringComparer = StringComparer.Ordinal
            Private _comparison As StringComparison = StringComparison.Ordinal
            ''' <summary>Alles im Ordner nach Namen, in der Schreibweise, in der es daliegt.</summary>
            Private _names As Dictionary(Of String, String)
            Private _byStem As Dictionary(Of String, List(Of String))
            Private _rrdata As Dictionary(Of String, List(Of String))
            Private _duplicates As Dictionary(Of String, List(Of String))
            ''' <summary>Alter Name zu neuem Namen, fuer alles, was umzieht.</summary>
            Private _leaving As Dictionary(Of String, String)
            Private _arriving As Dictionary(Of String, String)
            ''' <summary>Geteilte Begleiter, deren Stamm ganz umzieht.</summary>
            Private _sharedLeaving As HashSet(Of String)

            Friend Sub New(plan As BatchRenamePlan, folder As String)
                _plan = plan
                _folder = folder
            End Sub

            Friend Sub Add(renames As List(Of (Source As String, Target As String)))
                ' Wirft, wenn sich der Ordner nicht lesen laesst: ob etwas im Weg liegt, liesse sich
                ' dann nicht sagen.
                _files.AddRange(Directory.EnumerateFiles(_folder).Select(Function(f) Path.GetFileName(f)))
                For Each entry In Directory.EnumerateDirectories(_folder)
                    _folders.Add(Path.GetFileName(entry))
                Next
                If IgnoresCase(renames) Then
                    _comparer = StringComparer.OrdinalIgnoreCase
                    _comparison = StringComparison.OrdinalIgnoreCase
                End If
                BuildIndexes()

                Dim items As New List(Of Item)()
                For Each pair In renames
                    Dim oldName = Path.GetFileName(pair.Source), newName = Path.GetFileName(pair.Target)
                    Dim listed As String = Nothing
                    If Not _names.TryGetValue(oldName, listed) Then
                        Conflict(oldName & ": " & LocalizationService.T("Datei nicht gefunden"))
                        Continue For
                    End If
                    Dim isFolder = _folders.Contains(listed)
                    Dim renameStep = AddStep(listed, newName, isFolder)
                    If renameStep Is Nothing Then Continue For
                    _plan.Moves.Add(New BatchRenameMove With {
                        .OldPath = pair.Source, .ViaPath = renameStep.Via, .NewPath = renameStep.Target, .IsFolder = isFolder})
                    If Not isFolder Then
                        items.Add(New Item With {
                            .Source = oldName, .Target = newName,
                            .OldStem = Path.GetFileNameWithoutExtension(oldName),
                            .NewStem = Path.GetFileNameWithoutExtension(newName)})
                    End If
                Next
                For Each entry In items
                    AddOwnCompanions(entry)
                Next
                ' Erst fuer alle Staemme klaeren, was geht, dann die neuen Namen vergeben: bei einem
                ' Tausch ist "b.xmp" frei, auch wenn der Stamm b erst nach dem Stamm a an der Reihe ist.
                Dim groups = items.GroupBy(Function(i) i.OldStem, _comparer).
                    Select(Function(g) SharedOf(g.Key, g.ToList())).Where(Function(g) g IsNot Nothing).ToList()
                For Each stemGroup In groups.Where(Function(g) Not g.Remains)
                    _sharedLeaving.UnionWith(stemGroup.Companions)
                Next
                For Each stemGroup In groups
                    PlaceSharedCompanions(stemGroup, items)
                Next
                For Each entry In items
                    RejectOrphans(entry)
                Next
                For Each taken In _arriving.Keys
                    If StaysHere(taken) Then ConflictTaken(taken)
                Next
            End Sub

            Private Sub BuildIndexes()
                _names = New Dictionary(Of String, String)(_comparer)
                _byStem = New Dictionary(Of String, List(Of String))(_comparer)
                _rrdata = New Dictionary(Of String, List(Of String))(_comparer)
                _duplicates = New Dictionary(Of String, List(Of String))(_comparer)
                _leaving = New Dictionary(Of String, String)(_comparer)
                _arriving = New Dictionary(Of String, String)(_comparer)
                _sharedLeaving = New HashSet(Of String)(_comparer)
                For Each name In _files.Concat(_folders)
                    _names(name) = name
                Next
                For Each name In _files
                    AddTo(_byStem, Path.GetFileNameWithoutExtension(name), name)
                    For Each image In RrdataSidecarService.ImageNamesFor(name)
                        AddTo(_rrdata, image, name)
                    Next
                    For Each stem In DarktableDuplicateService.ImageStemsFor(name)
                        AddTo(_duplicates, stem, name)
                    Next
                Next
            End Sub

            Private Shared Sub AddTo(index As Dictionary(Of String, List(Of String)), key As String, name As String)
                Dim entries As List(Of String) = Nothing
                If Not index.TryGetValue(key, entries) Then
                    entries = New List(Of String)()
                    index(key) = entries
                End If
                entries.Add(name)
            End Sub

            Private Shared Function Entries(index As Dictionary(Of String, List(Of String)), key As String) As List(Of String)
                Dim found As List(Of String) = Nothing
                Return If(index.TryGetValue(key, found), found, New List(Of String)())
            End Function

            ''' <summary>Fuehrt ein Name in vertauschter Schreibweise zu einem Eintrag, der so nicht in
            ''' der Liste steht? Dann unterscheidet das Laufwerk Gross und Klein nicht.</summary>
            Private Function IgnoresCase(renames As List(Of (Source As String, Target As String))) As Boolean
                If PathIdentity.IgnoresCase Then Return True
                Dim listed As New HashSet(Of String)(_files.Concat(_folders), StringComparer.Ordinal)
                For Each pair In renames
                    Dim name = Path.GetFileName(pair.Source)
                    Dim swapped = New String(name.Select(Function(c) If(Char.IsUpper(c), Char.ToLowerInvariant(c), Char.ToUpperInvariant(c))).ToArray())
                    If String.Equals(swapped, name, StringComparison.Ordinal) OrElse
                       Not listed.Contains(name) OrElse listed.Contains(swapped) Then Continue For
                    Dim probe = Path.Combine(_folder, swapped)
                    Return File.Exists(probe) OrElse Directory.Exists(probe)
                Next
                Return False
            End Function

            Private Sub Conflict(line As String)
                _plan._conflicts.Add(line)
            End Sub

            Private Sub ConflictTaken(name As String)
                Conflict(name & ": " & LocalizationService.T("Ein Element mit diesem Namen existiert bereits."))
            End Sub

            ''' <summary>Liegt unter diesem Namen auch nach dem Stapel noch, was jetzt dort liegt?</summary>
            Private Function StaysHere(name As String) As Boolean
                Dim listed As String = Nothing
                Return _names.TryGetValue(name, listed) AndAlso Not _leaving.ContainsKey(listed)
            End Function

            ''' <summary>Nimmt eine Datei in den Plan. Nothing, wenn sie schon darin steht oder zwei
            ''' denselben neuen Namen wollen (dann ist der Konflikt vermerkt).</summary>
            Private Function AddStep(oldName As String, newName As String, isFolder As Boolean) As BatchRenameStep
                If String.Equals(oldName, newName, StringComparison.Ordinal) OrElse _leaving.ContainsKey(oldName) Then Return Nothing
                If Not Claim(newName) Then Return Nothing
                _leaving(oldName) = newName
                Dim source = Path.Combine(_folder, oldName), target = Path.Combine(_folder, newName)
                Dim info As FileSystemInfo = If(isFolder, CType(New DirectoryInfo(source), FileSystemInfo), New FileInfo(source))
                Dim result As New BatchRenameStep With {
                    .Source = source, .Target = target, .Via = FreeVia(target), .IsFolder = isFolder,
                    .Length = If(isFolder OrElse Not info.Exists, -1L, CType(info, FileInfo).Length),
                    .WriteTicks = info.LastWriteTimeUtc.Ticks}
                _plan.Steps.Add(result)
                Return result
            End Function

            ''' <summary>Belegt einen neuen Namen. False, wenn ihn schon eine andere Datei des Stapels
            ''' bekommt.</summary>
            Private Function Claim(newName As String) As Boolean
                If _arriving.ContainsKey(newName) Then
                    ConflictTaken(newName)
                    Return False
                End If
                _arriving(newName) = newName
                Return True
            End Function

            Private Function FreeVia(target As String) As String
                Dim via As String
                Do
                    via = StagedFileTransfer.StagingPathFor(target)
                Loop While _names.ContainsKey(Path.GetFileName(via))
                Return via
            End Function

            ''' <summary>Der Name mit dem Anfang so geschrieben wie das Bild: die Regeln der einzelnen
            ''' Begleiter vergleichen ausserhalb von Windows zeichengenau.</summary>
            Private Function AsWrittenFor(image As String, name As String) As String
                Dim prefix = If(name.StartsWith(image, _comparison), image, Path.GetFileNameWithoutExtension(image))
                Return If(name.StartsWith(prefix, _comparison), prefix & name.Substring(prefix.Length), name)
            End Function

            ''' <summary>Die Begleiter, die eindeutig diesem einen Bild gehoeren.</summary>
            Private Sub AddOwnCompanions(entry As Item)
                Dim source = Path.Combine(_folder, entry.Source), target = Path.Combine(_folder, entry.Target)
                Dim fixedSources As New List(Of String) From {RawSidecarService.SidecarPathFor(source)}
                Dim fixedTargets As New List(Of String) From {RawSidecarService.SidecarPathFor(target)}
                fixedSources.AddRange(RawSidecarService.OtherVersionPaths(source))
                fixedTargets.AddRange(RawSidecarService.OtherVersionPaths(target))
                fixedSources.AddRange(ModelDenoiseFileService.AllPathsFor(source))
                fixedTargets.AddRange(ModelDenoiseFileService.AllPathsFor(target))
                For index = 0 To fixedSources.Count - 1
                    AddCompanion(Path.GetFileName(fixedSources(index)), Path.GetFileName(fixedTargets(index)))
                Next
                ' Die angehaengte XMP in jeder Schreibweise ihrer Endung; sie behaelt sie.
                For Each xmp In Entries(_byStem, entry.Source).Where(Function(n) IsXmp(n)).ToList()
                    entry.HasOwnXmp = True
                    AddCompanion(xmp, entry.Target & Path.GetExtension(xmp))
                Next
                For Each companion In Entries(_rrdata, entry.Source).Distinct(StringComparer.Ordinal).ToList()
                    Dim known = Path.Combine(_folder, AsWrittenFor(entry.Source, companion))
                    If RrdataSidecarService.BelongsTo(known, source) Then
                        AddCompanion(companion, Path.GetFileName(RrdataSidecarService.RenamedFor(known, source, target)))
                    End If
                Next
                For Each companion In Entries(_duplicates, entry.OldStem).Distinct(StringComparer.Ordinal).ToList()
                    Dim known = Path.Combine(_folder, AsWrittenFor(entry.Source, companion))
                    If DarktableDuplicateService.VersionPart(known, source) Is Nothing Then Continue For
                    Dim realImage = DarktableDuplicateService.RealImageFor(known, source)
                    If realImage IsNot Nothing AndAlso HasImageNamed(Path.GetFileName(realImage), atEnd:=False) Then Continue For
                    Dim renamed = DarktableDuplicateService.RenamedFor(known, source, target)
                    If renamed Is Nothing Then
                        ' Das neue Bild hat keine Endung, der Begleiter keinen Namen.
                        Conflict(companion & ": " & LocalizationService.T("Begleitdatei konnte nicht geschrieben werden"))
                        Continue For
                    End If
                    Dim realTarget = DarktableDuplicateService.RealImageFor(renamed, target)
                    If realTarget IsNot Nothing AndAlso HasImageNamed(Path.GetFileName(realTarget), atEnd:=True) Then
                        ConflictTaken(Path.GetFileName(realTarget))
                        Continue For
                    End If
                    AddCompanion(companion, Path.GetFileName(renamed))
                Next
            End Sub

            Private Sub AddCompanion(oldName As String, newName As String)
                Dim listed As String = Nothing
                If Not _names.TryGetValue(oldName, listed) OrElse _folders.Contains(listed) Then Return
                AddStep(listed, newName, isFolder:=False)
            End Sub

            Private Shared Function IsXmp(name As String) As Boolean
                Return String.Equals(Path.GetExtension(name), ".xmp", StringComparison.OrdinalIgnoreCase)
            End Function

            ''' <summary>Liegt ein Bild dieses Namens im Ordner, die Endung in jeder Schreibweise? Jetzt
            ''' oder am Ende des Stapels.</summary>
            Private Function HasImageNamed(name As String, atEnd As Boolean) As Boolean
                Dim stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name)
                Dim matches = Function(candidate As String) String.Equals(Path.GetExtension(candidate), extension, StringComparison.OrdinalIgnoreCase)
                If Not atEnd Then Return Entries(_byStem, stem).Any(matches)
                Return Entries(_byStem, stem).Any(Function(c) matches(c) AndAlso StaysHere(c)) OrElse
                       _arriving.Keys.Any(Function(c) _comparer.Equals(Path.GetFileNameWithoutExtension(c), stem) AndAlso matches(c))
            End Function

            ''' <summary>Was sich die Bilder eines Stamms teilen.</summary>
            Private NotInheritable Class StemShare
                Friend OldStem As String
                Friend Companions As List(Of String)
                ''' <summary>Alle Bilder des Stapels mit diesem Stamm, auch die, die ihn behalten.</summary>
                Friend Members As List(Of Item)
                Friend Moving As List(Of Item)
                ''' <summary>Eine Datei bleibt am alten Stamm und braucht die Begleiter weiter.</summary>
                Friend Remains As Boolean
            End Class

            ''' <summary>Die Dateien, die sich ein Stamm teilt (Stamm-XMP, Bearbeitungsliste, Masken),
            ''' oder Nothing, wenn es keine gibt oder kein Bild den Stamm verlaesst.</summary>
            Private Function SharedOf(oldStem As String, group As List(Of Item)) As StemShare
                Dim companions = Entries(_byStem, oldStem).
                    Where(Function(n) RawSidecarService.IsStemCompanion(n) AndAlso
                                      Not String.Equals(Path.GetExtension(n), RawSidecarService.Extension, StringComparison.OrdinalIgnoreCase) AndAlso
                                      Not _leaving.ContainsKey(n)).
                    OrderBy(Function(n) n, StringComparer.Ordinal).ToList()
                If companions.Count = 0 Then Return Nothing
                ' Ein Bild ohne Endung traegt "foto.xmp" als eigene, angehaengte Form (oben erledigt).
                Dim members = group.Where(Function(i) Path.GetExtension(i.Source).Length > 0).ToList()
                Dim moving = members.Where(Function(i) Not String.Equals(i.OldStem, i.NewStem, StringComparison.Ordinal)).ToList()
                If companions.Any(AddressOf IsXmp) Then
                    For Each member In members
                        member.HasStemXmp = True
                    Next
                End If
                If moving.Count = 0 Then Return Nothing
                ' Auch eine Datei, die genau wie der Stamm heisst, haelt die XMP: ihr gehoert sie als
                ' angehaengte.
                Dim remains = moving.Count < members.Count OrElse
                              (StaysHere(oldStem) AndAlso Not _folders.Contains(_names(oldStem))) OrElse
                              Entries(_byStem, oldStem).Any(Function(n) Not RawSidecarService.IsStemCompanion(n) AndAlso StaysHere(n))
                Return New StemShare With {.OldStem = oldStem, .Companions = companions, .Members = members, .Moving = moving, .Remains = remains}
            End Function

            Private Sub PlaceSharedCompanions(share As StemShare, all As List(Of Item))
                For Each companion In share.Companions
                    Dim targets As New List(Of String)()
                    For Each stemGroup In share.Moving.GroupBy(Function(i) i.NewStem, _comparer)
                        Dim newStem = stemGroup.First().NewStem
                        ' Nur die Schreibweise, und der alte Name muss bleiben: beide fuehren zu ihr.
                        If share.Remains AndAlso _comparer.Equals(newStem, share.OldStem) Then Continue For
                        If IsXmp(companion) AndAlso SharesTargetStem(newStem, share, all) Then
                            Dim takers = stemGroup.Where(Function(i) Not i.HasOwnXmp).ToList()
                            ' Kein freier Platz: der eindeutige Name ist ueberall schon belegt.
                            If takers.Count = 0 Then ConflictTaken(newStem & Path.GetExtension(companion))
                            targets.AddRange(takers.Select(Function(i) i.Target & Path.GetExtension(companion)))
                        Else
                            targets.Add(newStem & Path.GetExtension(companion))
                        End If
                    Next
                    PlaceShared(companion, targets, share.Remains)
                Next
            End Sub

            ''' <summary>Liegt unter diesem Stamm am Ende noch etwas, das nicht aus derselben Gruppe
            ''' kommt: ein anderes Bild oder eine fremde Stamm-XMP? Dann bekaeme es unsere XMP
            ''' zugeordnet.</summary>
            Private Function SharesTargetStem(newStem As String, share As StemShare, all As List(Of Item)) As Boolean
                If Not _comparer.Equals(newStem, share.OldStem) AndAlso
                   Entries(_byStem, newStem).Any(Function(n) StaysHere(n) AndAlso Not _sharedLeaving.Contains(n) AndAlso
                                                     (IsXmp(n) OrElse Not RawSidecarService.IsStemCompanion(n))) Then Return True
                Return all.Any(Function(i) Not share.Members.Contains(i) AndAlso _comparer.Equals(i.NewStem, newStem))
            End Function

            ''' <summary>Der erste neue Name bekommt die Datei selbst, wenn sie gehen darf, jeder weitere
            ''' eine Kopie.</summary>
            Private Sub PlaceShared(companion As String, targets As List(Of String), remains As Boolean)
                Dim original = companion
                For Each target In targets
                    If Not remains AndAlso String.Equals(original, companion, StringComparison.Ordinal) Then
                        Dim moved = AddStep(companion, target, isFolder:=False)
                        If moved IsNot Nothing Then original = target
                        Continue For
                    End If
                    If Not Claim(target) Then Continue For
                    Dim targetPath = Path.Combine(_folder, target)
                    _plan.Copies.Add(New BatchRenameCopy With {
                        .Source = Path.Combine(_folder, original), .Target = targetPath, .Via = FreeVia(targetPath)})
                Next
            End Sub

            ''' <summary>Ein verwaister Begleiter am Ziel, der danach dem neuen Bild zugeordnet wuerde
            ''' (RawSidecarService.UnrelatedTargetSidecar). Was der Stapel selbst wegnimmt, zaehlt
            ''' nicht.</summary>
            Private Sub RejectOrphans(entry As Item)
                Dim target = Path.Combine(_folder, entry.Target)
                Dim orphans As New List(Of String) From {
                    Path.GetFileName(RawSidecarService.SidecarPathFor(target)), Path.GetFileName(RrdataSidecarService.PathFor(target))}
                orphans.AddRange(Entries(_byStem, entry.Target).Where(AddressOf IsXmp))
                orphans.AddRange(Entries(_duplicates, entry.NewStem).Where(
                    Function(n)
                        Dim known = Path.Combine(_folder, AsWrittenFor(entry.Target, n))
                        If DarktableDuplicateService.VersionPart(known, target) Is Nothing Then Return False
                        Dim realImage = DarktableDuplicateService.RealImageFor(known, target)
                        Return realImage Is Nothing OrElse Not HasImageNamed(Path.GetFileName(realImage), atEnd:=True)
                    End Function))
                For Each orphan In orphans
                    If StaysHere(orphan) Then ConflictTaken(orphan)
                Next
                If entry.HasOwnXmp OrElse entry.HasStemXmp OrElse Path.GetExtension(entry.Target).Length = 0 OrElse
                   _comparer.Equals(entry.OldStem, entry.NewStem) Then Return
                Dim foreign = Entries(_byStem, entry.NewStem).FirstOrDefault(Function(n) IsXmp(n) AndAlso StaysHere(n))
                If foreign Is Nothing Then Return
                Conflict(String.Format(
                    LocalizationService.T("Am Ziel liegt schon die Begleitdatei {0}. Sie gehört zu einem anderen Bild mit demselben Namen und würde sonst auch diesem Bild zugeordnet."),
                    Path.Combine(_folder, foreign)))
            End Sub
        End Class

    End Class

End Namespace
