Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading

Namespace Services

    ''' <summary>Was beim Start mit den Orten schiefging und sichtbar gesagt werden muss.</summary>
    Public Enum FolderStartupNoticeKind
        ''' <summary>Der gewaehlte Datenordner ist nicht erreichbar.</summary>
        DataFolderUnreachable
        ''' <summary>Der vorgemerkte Umzug scheiterte am Platz.</summary>
        MoveTargetFull
        ''' <summary>Der vorgemerkte Umzug oder Wechsel scheiterte anders.</summary>
        MoveFailed
        ''' <summary>Der einmalige Umzug von 0.9.92 ist nicht vollstaendig.</summary>
        LayoutIncomplete
    End Enum

    ''' <summary>Eine Meldung des Starts; der Text entsteht erst beim Zeigen, in der dann
    ''' geltenden Sprache.</summary>
    Public NotInheritable Class FolderStartupNotice
        Public Property Kind As FolderStartupNoticeKind
        ''' <summary>Der Ort, um den es geht.</summary>
        Public Property Folder As String = ""
    End Class

    Partial Public NotInheritable Class AppFolders

        Private Const StartupLogFileName As String = "data-folder.log"

        Private Shared _prepared As Integer
        Private Shared ReadOnly _notices As New List(Of FolderStartupNotice)()

        ''' <summary>Der Start, vor allem anderen, was einen Ort benutzt (Program.Main): erst der
        ''' einmalige Umzug von 0.9.92, dann ein vorgemerkter Wechsel des Datenordners, dann die
        ''' Sperre des Katalogs. Was dabei geschieht, steht in data-folder.log im Protokollordner
        ''' (immer, nicht nur mit eingeschaltetem Protokoll); sichtbar wird nur ein Fehler
        ''' (<see cref="TakeStartupNotices"/>).</summary>
        Public Shared Sub PrepareAtStartup()
            If Interlocked.Exchange(_prepared, 1) = 1 Then Return
            Dim log As New List(Of String)()
            ' Vor dem Riegel: der legt den Ordner der Einstellungen sonst mit den Rechten der umask an.
            ProtectOwnFolders(log)
            Using gate = EnterStartupGate(StartupGatePath, Sub() log.Add("another FerrumPix is preparing the data folder, waiting for it"))
                ' Erst hinter dem Riegel lesen: hat ein anderer Start eben umgezogen, steht in
                ' settings.json schon der neue Ort, und der hier vor dem Riegel bestimmte
                ' Datenordner (PlanStartupMove) waere der alte. Dasselbe gilt fuer den gemerkten Stand
                ' der Einstellungen: mit dem Fenster des Umzugs liest die Oberflaeche sie vor dem
                ' Riegel, und das naechste Update schriebe den alten Eintrag ueber den neuen.
                If Not AppSettingsService.ReloadFromDiskIfNothingPending() Then
                    log.Add("settings changed before the startup gate could not be reloaded, kept as they are")
                End If
                SyncLock _gate
                    ResolveDataRoot()
                End SyncLock
                PrepareBehindGate(log)
            End Using
        End Sub

        ''' <summary>Unter Linux und macOS: der Ordner der Einstellungen und der Datenordner ab Werk
        ''' nur fuer den eigenen Benutzer (0700), neu angelegt wie vorhanden, dazu settings.json, ihre
        ''' beiseitegelegte Fassung und die Ablage der Freigaben (0600), falls eine fruehere Fassung
        ''' sie mit den Rechten der umask geschrieben hat. Unter Windows nichts.
        '''
        ''' <para>NUR DIE EIGENEN ORDNER: beide tragen den Namen <see cref="AppFolderName"/>, und nur
        ''' dann werden sie angefasst. Ein GEWAEHLTER Datenordner bleibt, wie er ist: er kann auf
        ''' einer Freigabe liegen, die mehrere Rechner mit verschiedenen Benutzerkennungen teilen,
        ''' und 0700 sperrte die anderen aus. Seine Ablage der Freigaben bekommt beim naechsten
        ''' Speichern trotzdem 0600 (JsonStoreService). Fotoordner fasst das nie an.
        '''
        ''' <para>Was geaendert wurde oder scheiterte, kommt in <paramref name="log"/> (data-folder.log),
        ''' nicht ins Diagnoseprotokoll: das fragt nach dem Datenordner, und der steht hier noch nicht
        ''' fest.</para></summary>
        Friend Shared Sub ProtectOwnFolders(log As List(Of String))
            Dim notes As New List(Of String)()
            For Each folder In {ConfigRoot, DefaultDataRoot}
                If String.Equals(Path.GetFileName(folder), AppFolderName, StringComparison.Ordinal) Then notes.Add(PrivateFiles.TightenFolder(folder))
            Next
            notes.Add(PrivateFiles.TightenFile(SettingsPath))
            ' Alle Sicherungen der Einstellungen, auch die mit Datum im Namen (JsonStoreService.FreeBackupPath).
            Try
                If Directory.Exists(ConfigRoot) Then
                    For Each backup In Directory.EnumerateFiles(ConfigRoot, SettingsFileName & ".corrupt*")
                        notes.Add(PrivateFiles.TightenFile(backup))
                    Next
                End If
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                notes.Add("settings backups not restricted to their owner: " & ex.Message)
            End Try
            notes.Add(PrivateFiles.TightenFile(Path.Combine(DataRoot, ShareStore.StoreFileName)))
            log?.AddRange(notes.Where(Function(n) n IsNot Nothing))
        End Sub

        ''' <summary>Der Riegel des Starts im Ordner der Einstellungen (siehe
        ''' <see cref="EnterStartupGate"/>).</summary>
        Friend Const StartupGateFileName As String = "startup.lock"

        Friend Shared ReadOnly Property StartupGatePath As String
            Get
                Return Path.Combine(ConfigRoot, StartupGateFileName)
            End Get
        End Property

        ''' <summary>Wie lange zwischen zwei Versuchen am Riegel gewartet wird.</summary>
        Private Const StartupGatePollMs As Integer = 200

        ''' <summary>Nur EIN Start zur Zeit bereitet die Orte vor: der einmalige Umzug, ein
        ''' vorgemerkter Wechsel, die Katalogsperre. Mehrere Fenster sind erlaubt, und ein Bild,
        ''' das im Dateimanager geoeffnet wird, startet einen zweiten Prozess. Liefe der waehrend
        ''' eines minutenlangen Umzugs mit derselben Vormerkung los, zaehlte er die Kopien des
        ''' ersten als schon am Ziel, beide schrieben dieselben Zwischendateien, und einer loeschte
        ''' am alten Ort, was der andere noch braucht.
        '''
        ''' WIE: eine Datei im Ordner der Einstellungen, offen gehalten mit FileShare.None (wie
        ''' BackgroundRunLock); das Betriebssystem gibt sie auch nach einem Absturz frei. Der
        ''' Ordner der Einstellungen und nicht der Datenordner, weil es genau um die Frage geht,
        ''' welcher Datenordner gilt. Ein zweiter Start wartet, bis der erste fertig ist, und liest
        ''' danach die Orte neu; mit Fenster zeigt er dabei das Fenster des Umzugs (er sieht
        ''' dieselbe Vormerkung). Laesst sich der Riegel aus einem anderen Grund nicht anlegen
        ''' (schreibgeschuetzt), geht es ohne ihn weiter wie bisher.</summary>
        ''' <param name="onWait">Laeuft einmal, wenn gewartet werden muss.</param>
        Friend Shared Function EnterStartupGate(gatePath As String, onWait As Action) As IDisposable
            Dim waited = False
            Do
                Try
                    Directory.CreateDirectory(Path.GetDirectoryName(gatePath))
                    Return New FileStream(gatePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
                Catch ex As IOException When IsSharingViolation(ex)
                    If Not waited Then
                        waited = True
                        onWait?.Invoke()
                    End If
                    Thread.Sleep(StartupGatePollMs)
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                    DiagnosticLogService.LogException("AppFolders.StartupGate", ex)
                    Return Nothing
                End Try
            Loop
        End Function

        ''' <summary>Belegt, nicht kaputt: EWOULDBLOCK der Dateisperre unter Linux (11) und macOS
        ''' (35), ERROR_SHARING_VIOLATION und ERROR_LOCK_VIOLATION unter Windows.</summary>
        Private Shared Function IsSharingViolation(ex As IOException) As Boolean
            Dim code = ex.HResult And &HFFFF
            Return code = 11 OrElse code = 35 OrElse code = 32 OrElse code = 33
        End Function

        Private Shared Sub PrepareBehindGate(log As List(Of String))
            Dim saved = ReadFolderSettings(SettingsPath)
            Try
                If saved.LayoutVersion < FolderLayoutMigration.LayoutVersion AndAlso Not IsDataRootFallback Then
                    RunLayoutMigration(saved, log)
                End If
            Catch ex As Exception
                log.Add("startup failed: " & ex.Message)
                DiagnosticLogService.LogException("AppFolders.Startup", ex)
            End Try
            ' Eigener Versuch: scheitert der Umzug von 0.9.92, soll ein vorgemerkter Wechsel trotzdem
            ' laufen oder sich melden, statt still bis zum naechsten Start zu warten.
            Try
                If saved.PendingFolder.Length > 0 Then RunPendingChange(saved, log)
            Catch ex As Exception
                ' Etwa ein Ordner im Datenordner, den FerrumPix nicht lesen darf. Bis dahin ist am
                ' alten Ort nichts geloescht; die Vormerkung faellt weg und es meldet sich, statt bei
                ' jedem Start erneut still zu scheitern.
                log.Add("pending data folder change failed: " & ex.Message)
                DiagnosticLogService.LogException("AppFolders.PendingChange", ex)
                ClearPending()
                AddNotice(FolderStartupNoticeKind.MoveFailed, saved.PendingFolder)
            End Try
            If IsDataRootFallback Then
                log.Add($"chosen data folder not reachable, using {DataRoot}: {ConfiguredDataFolder}")
                AddNotice(FolderStartupNoticeKind.DataFolderUnreachable, ConfiguredDataFolder)
            End If
            ' Erst hier, wenn der Datenordner dieses Laufs feststeht, und vor allem, was eine Marke
            ' liest oder schreibt: NativeStartGuard und GpuModelBlockService greifen erst beim ersten
            ' Gebrauch der Laufzeit oder der Karte zu, lange nach Program.Main.
            Try
                MigrateGermanGuardNames(DataRoot, OwnGuardNameTags(), log)
            Catch ex As Exception
                log.Add("start guard names not migrated: " & ex.Message)
                DiagnosticLogService.LogException("AppFolders.GuardNames", ex)
            End Try
            ' Ebenso vor dem ersten Lesen der Anpassungen: deren Ordner hiess bis 0.9.91 "presets".
            Try
                MigratePresetsFolderName(DataRoot, log)
            Catch ex As Exception
                log.Add("presets folder not renamed: " & ex.Message)
                DiagnosticLogService.LogException("AppFolders.PresetsFolderName", ex)
            End Try
            CompleteDataMarkers(log)
            WriteStartupLog(log)
            CatalogLock.Acquire()
        End Sub

        ''' <summary>Ein gewaehlter Datenordner frueherer Fassungen traegt nur die Marke mit Punkt;
        ''' hier bekommt er die zweite dazu (<see cref="VisibleDataMarkerFileName"/>). Nur im
        ''' geltenden, also schon anerkannten Ordner, nie im Rueckfall und nie am Ort ab Werk.
        ''' Scheitert es, gilt der Ordner weiter wie bisher.</summary>
        Private Shared Sub CompleteDataMarkers(log As List(Of String))
            If IsDataRootFallback OrElse Not UsesChosenDataFolder Then Return
            Try
                WriteDataMarker(DataRoot)
            Catch ex As Exception
                log.Add("data folder markers not completed: " & ex.Message)
            End Try
        End Sub

        Private Shared Sub RunLayoutMigration(saved As FolderSettings, log As List(Of String))
            Dim result = FolderLayoutMigration.Run(ConfigRoot, DataRoot, saved.LegacyPresetFolder, log)
            SetLegacy(LegacyPart.Extensions, Not result.ExtensionsDone)
            SetLegacy(LegacyPart.Favorites, Not result.FavoritesDone)
            SetLegacy(LegacyPart.SearchLists, Not result.SearchListsDone)
            If result.PresetsDone AndAlso saved.LegacyPresetFolder.Length > 0 Then
                AppSettingsService.Update(Sub(s) s.AdjustmentPresetFolder = "")
            End If
            If result.Complete Then
                AppSettingsService.Update(Sub(s) s.FolderLayoutVersion = FolderLayoutMigration.LayoutVersion)
            Else
                AddNotice(FolderStartupNoticeKind.LayoutIncomplete, DataRoot)
            End If
        End Sub

        ''' <summary>Die Rechnerteile der Namen, die dieser Rechner umbenennt: "" (der Name ab Werk)
        ''' und in einem gewaehlten Datenordner zusaetzlich der eigene Rechnername. Die Fassungen
        ''' ANDERER Rechner bleiben, bis deren naechster Start sie umbenennt: ihre Marken tragen
        ''' Prozessnummern, die nur dort etwas bedeuten, und ein dort laufendes FerrumPix schriebe
        ''' noch in den alten Ordner.</summary>
        Private Shared Function OwnGuardNameTags() As String()
            If Not UsesChosenDataFolder Then Return {""}
            Return {"", MachineTag}
        End Function

        ''' <summary>Benennt die deutschen Namen frueherer Fassungen um: den Ordner des Startschutzes
        ''' (<see cref="LegacyStartGuardFolderName"/> wird <see cref="StartGuardFolderName"/>), darin
        ''' die Merkdateien (Endung und Teilname englisch) und die Sperrdatei der Karte
        ''' (<see cref="LegacyGpuBlockFileName"/> wird <see cref="GpuBlockFileName"/>), je mit dem
        ''' Rechnerteil aus <paramref name="machineTags"/>.
        '''
        ''' WARUM UEBERHAUPT: eine Merkdatei ist die Spur eines Absturzes, die Sperrdatei eine
        ''' dauerhafte Entscheidung. Unter dem alten Namen saehe sie keiner mehr, und der heikle Teil
        ''' liefe beim naechsten Gebrauch wieder in denselben Absturz.
        '''
        ''' EIN VORHANDENES ZIEL BLEIBT. Eine Merkdatei gleichen Namens am Ziel ist dieselbe Spur
        ''' (gleicher Teil, gleiche Prozessnummer), die alte faellt dann weg. Eine abweichende
        ''' Sperrdatei kommt als "&lt;name&gt;.old.json" daneben (FolderLayoutMigration.MoveFileMerging).
        ''' Ein danach leerer alter Ordner wird entfernt.
        '''
        ''' OHNE ALTES kostet es je Rechnerteil zwei Abfragen, ob es Ordner und Datei gibt.</summary>
        Friend Shared Sub MigrateGermanGuardNames(dataRoot As String, machineTags As IEnumerable(Of String), log As List(Of String))
            For Each tag In machineTags.Distinct(StringComparer.Ordinal)
                Dim suffix = If(String.IsNullOrEmpty(tag), "", "." & tag)
                Dim oldFolder = Path.Combine(dataRoot, LegacyStartGuardFolderName & suffix)
                If Directory.Exists(oldFolder) Then
                    MigrateGuardFolder(oldFolder, Path.Combine(dataRoot, StartGuardFolderName & suffix), log)
                End If
                Dim oldBlock = Path.Combine(dataRoot, LegacyGpuBlockFileName & suffix & ".json")
                If File.Exists(oldBlock) Then
                    FolderLayoutMigration.MoveFileMerging(oldBlock, Path.Combine(dataRoot, GpuBlockFileName & suffix & ".json"), log)
                End If
            Next
        End Sub

        ''' <summary>Der Zwischenname beim Umbenennen des Ordners der Anpassungen
        ''' (<see cref="MigratePresetsFolderName"/>).</summary>
        Friend Const PresetsRenamingName As String = "Presets.renaming"

        ''' <summary>Gibt dem Ordner der Anpassungen seinen neuen Namen: aus
        ''' <see cref="LegacyPresetsFolderName"/> (bis 0.9.91) wird <see cref="PresetsFolderName"/>,
        ''' passend zu Models, Extensions und Fonts.
        '''
        ''' NUR DIE SCHREIBWEISE AENDERT SICH. Unter Windows und macOS trennt das Dateisystem Gross
        ''' und Klein meist nicht: dort sind "presets" und "Presets" derselbe Ordner, und ein
        ''' Umbenennen nur in der Schreibweise geht je nach System nicht oder laeuft ins Leere.
        ''' Deshalb zuerst unter einen Zwischennamen (<see cref="PresetsRenamingName"/>), dann unter
        ''' den neuen. Welcher Name wirklich auf der Platte steht, sagt nur die Aufzaehlung des
        ''' Datenordners; Directory.Exists findet dort beide Schreibweisen.
        '''
        ''' LIEGEN BEIDE VOR (nur wo das Dateisystem Gross und Klein trennt, etwa weil der Umzug beim
        ''' Start die Anpassungen eines eigenen Ordners schon in den neuen kopiert hat), wird der alte
        ''' in den neuen gefuehrt, ohne etwas zu ueberschreiben: was fehlt, kommt dazu, eine gleiche
        ''' Datei faellt weg, eine andere kommt als ".old" daneben
        ''' (FolderLayoutMigration.MigrateFolderMerging). Der dann leere alte Ordner faellt weg.
        '''
        ''' BRICHT ES AB, steht womoeglich nur der Zwischenname da; der naechste Start bringt ihn
        ''' zu Ende. OHNE ALTES kostet es zwei Abfragen, ob es die Ordner gibt.</summary>
        Friend Shared Sub MigratePresetsFolderName(dataRoot As String, log As List(Of String))
            Dim newFolder = Path.Combine(dataRoot, PresetsFolderName)
            Dim parked = Path.Combine(dataRoot, PresetsRenamingName)
            If Directory.Exists(parked) Then
                If HasEntryNamed(dataRoot, PresetsFolderName) Then
                    Dim merged = FolderLayoutMigration.MigrateFolderMerging(parked, newFolder, log, Array.Empty(Of String)())
                    log.Add($"presets: interrupted rename finished by merging {parked} into {newFolder}" &
                            If(merged, "", ", not everything moved"))
                Else
                    Directory.Move(parked, newFolder)
                    log.Add($"presets: interrupted rename finished, {parked} to {newFolder}")
                End If
            End If
            Dim oldFolder = Path.Combine(dataRoot, LegacyPresetsFolderName)
            If Not Directory.Exists(oldFolder) OrElse Not HasEntryNamed(dataRoot, LegacyPresetsFolderName) Then Return
            If HasEntryNamed(dataRoot, PresetsFolderName) Then
                Dim merged = FolderLayoutMigration.MigrateFolderMerging(oldFolder, newFolder, log, Array.Empty(Of String)())
                log.Add($"presets: merged {oldFolder} into {newFolder}" &
                        If(merged, ", old folder removed", ", old folder kept (not everything moved)"))
                Return
            End If
            Directory.Move(oldFolder, parked)
            Directory.Move(parked, newFolder)
            log.Add($"presets: renamed {oldFolder} to {newFolder}")
        End Sub

        ''' <summary>Steht im Ordner ein Eintrag mit genau diesem Namen, in dieser Schreibweise?
        ''' Die Suche nach dem Namen ist unter Windows und macOS blind fuer Gross und Klein, der
        ''' Vergleich danach nicht.</summary>
        Private Shared Function HasEntryNamed(folder As String, name As String) As Boolean
            For Each entry In Directory.EnumerateFileSystemEntries(folder, name)
                If String.Equals(Path.GetFileName(entry), name, StringComparison.Ordinal) Then Return True
            Next
            Return False
        End Function

        Private Shared Sub MigrateGuardFolder(oldFolder As String, newFolder As String, log As List(Of String))
            Directory.CreateDirectory(newFolder)
            Dim moved = 0
            Dim dropped = 0
            For Each source In Directory.GetFiles(oldFolder)
                Dim target = Path.Combine(newFolder, EnglishGuardMarkerName(Path.GetFileName(source)))
                Try
                    If File.Exists(target) Then
                        File.Delete(source)
                        dropped += 1
                    Else
                        File.Move(source, target)
                        moved += 1
                    End If
                Catch ex As Exception
                    log.Add($"start guard: {source} not moved - {ex.Message}")
                End Try
            Next
            Dim removed = False
            Try
                If FolderRelocation.IsEmptyDirectory(oldFolder) Then
                    Directory.Delete(oldFolder)
                    removed = True
                End If
            Catch
            End Try
            log.Add($"start guard: {oldFolder} to {newFolder}, {moved} markers moved, {dropped} already there" &
                    If(removed, ", old folder removed", ", old folder kept (not empty)"))
        End Sub

        ''' <summary>Der englische Name einer Merkdatei frueherer Fassungen: Endung ".marke" wird ".marker",
        ''' die Teilnamen des Startschutzes und der Anfang der Laufmarken der Karte werden englisch.
        ''' Ein Name, der nicht so aussieht, bleibt, wie er ist.</summary>
        Friend Shared Function EnglishGuardMarkerName(name As String) As String
            If Not name.EndsWith(LegacyGuardMarkerExtension, StringComparison.Ordinal) Then Return name
            Dim stem = name.Substring(0, name.Length - LegacyGuardMarkerExtension.Length)
            For Each part In NativeStartGuard.LegacyPartNames
                If stem.StartsWith(part.OldName & ".", StringComparison.Ordinal) Then
                    stem = part.NewName & stem.Substring(part.OldName.Length)
                    Return stem & GuardMarkerExtension
                End If
            Next
            If stem.StartsWith(GpuModelBlockService.LegacyMarkerPrefix, StringComparison.Ordinal) Then
                stem = GpuModelBlockService.MarkerPrefix & stem.Substring(GpuModelBlockService.LegacyMarkerPrefix.Length)
            End If
            Return stem & GuardMarkerExtension
        End Function

        ''' <summary>Ein vorgemerkter Wechsel. Gelingt er, gilt ab sofort der neue Ort. Scheitert
        ''' er, bleibt alles am alten Ort, die Vormerkung faellt weg und es meldet sich einmal.
        ''' Bricht der Prozess mittendrin ab, bleibt die Vormerkung stehen, und der naechste Start
        ''' setzt fort.
        '''
        ''' DER ALTE ORT GILT, BIS DER NEUE VOLLSTAENDIG IST. Die Marke wird nicht mitkopiert: erst
        ''' wenn alles am Ziel liegt, bekommt es die Marke und settings.json den neuen Ort
        ''' (<see cref="CommitDataFolder"/>), und erst danach wird am alten Ort geloescht, zuerst
        ''' dessen Marke. Ein Abbruch davor laesst den alten Ort vollstaendig und das Ziel ohne Marke
        ''' (der naechste Start setzt fort, und eine halbe Kopie laesst sich nicht als vorhandener
        ''' Datenordner uebernehmen); einer danach laesst den neuen gelten und am alten hoechstens
        ''' Reste ohne Marke, die nichts mehr liest.
        '''
        ''' FEHLT DER ALTE ORT beim naechsten Start und traegt das Ziel schon die Marke, ist der
        ''' Umzug fertig geworden, nur der Eintrag fehlte noch (ein Umbenennen des ganzen Ordners
        ''' nimmt die Marke mit): dann gilt das Ziel. Wartete der Wechsel hier auf den alten Ort,
        ''' kaeme der nie wieder, und FerrumPix bliebe bei jedem Start im Rueckfall ohne Katalog.
        ''' Ohne Marke am Ziel wartet er dagegen, bis der alte Ort wieder erreichbar ist (eine
        ''' abgezogene Platte); das Hauptfenster meldet ihn als nicht erreichbar.</summary>
        Private Shared Sub RunPendingChange(saved As FolderSettings, log As List(Of String))
            Dim target As String
            Try
                target = Path.GetFullPath(saved.PendingFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            Catch ex As Exception
                log.Add("pending data folder not usable: " & saved.PendingFolder)
                ClearPending()
                Return
            End Try
            Dim setting = NormalizeDataFolderSetting(target, DefaultDataRoot)
            If IsDataRootFallback Then
                ' Ein vorhandener Datenordner braucht den alten Ort nicht, und ein Ziel mit Marke
                ' ist ein fertiger Umzug.
                If IsUsableDataFolder(target) Then
                    CommitDataFolder(target, setting, Nothing)
                    ApplyDataRoot(target, setting, False)
                    log.Add($"data folder switched to {target}; the previous one is not reachable, the move had finished")
                    ' Den Rueckfall gibt es nur fuer einen gewaehlten Ort: der alte war gewaehlt.
                    If Not saved.PendingAdopt Then AlignMachineSpecificNames(target, True, setting.Length > 0, log)
                Else
                    log.Add("pending change waits, current data folder not reachable")
                End If
                Return
            End If
            Dim source = DataRoot
            If PathIdentity.AreSame(source, target) Then
                ClearPending()
                Return
            End If
            If saved.PendingAdopt Then
                If IsUsableDataFolder(target) Then
                    CommitDataFolder(target, setting, Nothing)
                    ApplyDataRoot(target, setting, False)
                    log.Add($"data folder switched to existing {target}, previous data stays in {source}")
                Else
                    log.Add($"pending data folder {target} carries no FerrumPix data, nothing changed")
                    ClearPending()
                    AddNotice(FolderStartupNoticeKind.MoveFailed, target)
                End If
                Return
            End If
            Dim holder = CatalogLock.ForeignHolderAt(source)
            If holder IsNot Nothing Then
                log.Add($"data folder not moved, catalog in use by {holder.Machine} (process {holder.ProcessId})")
                ClearPending()
                AddNotice(FolderStartupNoticeKind.MoveFailed, target)
                Return
            End If
            ' Gewaehlt wurde das Ziel leer oder als Unterordner, aber das kann Tage her sein: ist
            ' es inzwischen ein Datenordner (ein anderer Rechner hat dorthin umgezogen oder ihn
            ' uebernommen) oder haelt dort jemand den Katalog, ueberschriebe der Umzug dessen
            ' Katalog mit diesem. Die Marke traegt ein Ziel dieses Umzugs erst, wenn settings.json
            ' ihn schon eingetragen hat (CommitDataFolder schreibt den Eintrag, bevor am alten Ort
            ' etwas geloescht wird); bis auf den Augenblick dazwischen ist sie also fremd, und auch
            ' dann liegt am alten Ort noch alles.
            Dim targetHolder = CatalogLock.ForeignHolderAt(target)
            ' Traegt das Ziel die Marke und liegt am alten Ort kein Katalog, ist der Umzug schon
            ' gelaufen: ein zweiter, gleichzeitig gestarteter Prozess hatte danach seinen alten Stand
            ' der Einstellungen zurueckgeschrieben (Eintrag leer, Vormerkung noch da). Ablehnen hiesse
            ' hier, mit dem geleerten alten Ort ohne Katalog weiterzuarbeiten und zu melden, alles
            ' liege noch dort. Ueberschrieben wird dabei nichts, das Ziel gilt wie ein uebernommener
            ' Datenordner.
            If targetHolder Is Nothing AndAlso IsUsableDataFolder(target) AndAlso
               Not File.Exists(Path.Combine(source, CatalogFileName)) Then
                CommitDataFolder(target, setting, Nothing)
                ApplyDataRoot(target, setting, False)
                log.Add($"data folder switched to {target}; it already holds the moved data and {source} has no catalog")
                Return
            End If
            If IsUsableDataFolder(target) OrElse targetHolder IsNot Nothing Then
                log.Add($"data folder not moved, {target} is meanwhile a FerrumPix data folder" &
                        If(targetHolder Is Nothing, "", $" in use by {targetHolder.Machine} (process {targetHolder.ProcessId})"))
                ClearPending()
                AddNotice(FolderStartupNoticeKind.MoveFailed, target)
                Return
            End If
            Dim sourceChosen = Not PathIdentity.AreSame(source, DefaultDataRoot)
            Dim moved = MoveDataFolder(source, target, ConfigRoot, Nothing, Sub() CommitDataFolder(target, setting, source),
                                       Volatile.Read(_startupProgress))
            log.Add($"data folder move {source} to {target}: {moved.Outcome}, {moved.MovedFiles} files, copied={moved.Copied} {moved.Detail}")
            Select Case moved.Outcome
                Case FolderRelocationOutcome.Moved
                    Try
                        ' Nach dem Kopieren schon geschehen und dann ohne Wirkung; nach dem
                        ' Umbenennen des ganzen Ordners steht es hier zum ersten Mal an.
                        CommitDataFolder(target, setting, source)
                        ApplyDataRoot(target, setting, False)
                        AlignMachineSpecificNames(target, sourceChosen, setting.Length > 0, log)
                    Catch ex As Exception
                        ' Nur nach dem Umbenennen moeglich: die Daten liegen am Ziel, die Marke liess
                        ' sich nicht schreiben. Diese Sitzung arbeitet dort, die Vormerkung bleibt,
                        ' und der naechste Start versucht den Eintrag erneut.
                        log.Add("marker: " & ex.Message)
                        If Not Directory.Exists(source) Then ApplyDataRoot(target, setting, False)
                        AddNotice(FolderStartupNoticeKind.MoveFailed, target)
                    End Try
                Case FolderRelocationOutcome.TargetFull
                    ClearPending()
                    AddNotice(FolderStartupNoticeKind.MoveTargetFull, target)
                Case Else
                    ClearPending()
                    AddNotice(FolderStartupNoticeKind.MoveFailed, target)
            End Select
        End Sub

        ''' <summary>Zieht den ganzen Datenordner um, ueber FolderRelocation: auf derselben Platte
        ''' ein Umbenennen, sonst Kopieren mit Pruefung, und erst am Ende wird am alten Ort
        ''' geloescht. Teilt sich der Datenordner den Ort mit den Einstellungen (macOS ab Werk),
        ''' bleiben settings.json und der alte Modellordner zurueck.
        '''
        ''' Die Marke kopiert der Umzug NICHT mit: eine halbe Kopie darf nicht wie ein Datenordner
        ''' aussehen. Am alten Ort wird sie wie der Rest entfernt; das Umbenennen des ganzen Ordners
        ''' nimmt sie dagegen mit, dort gibt es keinen halben Zustand.</summary>
        ''' <param name="beforeRemovingSource">Laeuft, wenn alles kopiert ist und bevor am alten Ort
        ''' etwas geloescht wird (nur beim Kopieren). Eine Ausnahme darin baut das Ziel zurueck.</param>
        Friend Shared Function MoveDataFolder(source As String, target As String, configRootFolder As String,
                                              freeSpaceProbe As Func(Of String, Long),
                                              beforeRemovingSource As Action) As FolderRelocationResult
            Return MoveDataFolder(source, target, configRootFolder, freeSpaceProbe, beforeRemovingSource, Nothing)
        End Function

        ''' <summary>Wie oben, mit dem Stand je Datei fuer das Fenster beim Start.</summary>
        Friend Shared Function MoveDataFolder(source As String, target As String, configRootFolder As String,
                                              freeSpaceProbe As Func(Of String, Long),
                                              beforeRemovingSource As Action,
                                              detailProgress As IProgress(Of FolderMoveProgress)) As FolderRelocationResult
            Dim options As New FolderRelocationOptions With {.RequireSameTimestamp = True, .FreeSpaceProbe = freeSpaceProbe,
                                                             .DetailProgress = detailProgress}
            If PathIdentity.AreSame(source, configRootFolder) Then
                options.IncludeEntry = Function(name) Not BelongsToConfig(name)
            End If
            options.CallerHandledFiles.UnionWith(DataMarkerFileNames)
            If beforeRemovingSource IsNot Nothing Then options.CompleteCopy = Sub(oldRoot, newRoot) beforeRemovingSource()
            Return FolderRelocation.MoveContents(source, target, options)
        End Function

        ''' <summary>Macht das Ziel zum Datenordner: erst die Marke dort (am Ort ab Werk keine),
        ''' dann der Eintrag in settings.json, dann fort mit der Marke am alten Ort, damit dort
        ''' zurueckbleibende Reste nicht mehr als Datenordner gelten. Darf mehrfach laufen. Wirft
        ''' nur, wenn die Marke am Ziel nicht entsteht; dann ist nichts eingetragen.</summary>
        ''' <param name="previousRoot">Der alte Ort, Nothing, wenn er bleiben soll, wie er ist
        ''' (ein uebernommener Datenordner, ein nicht erreichbarer).</param>
        Private Shared Sub CommitDataFolder(target As String, setting As String, previousRoot As String)
            Dim existingMarkers = DataMarkerFileNames.Where(Function(name) File.Exists(Path.Combine(target, name))).ToList()
            If setting.Length > 0 Then
                WriteDataMarker(target)
            Else
                ' Zurueck am Ort ab Werk braucht es keine Marke.
                RemoveDataMarkers(target)
            End If
            Dim before As AppSettings = Nothing
            UpdateFolderSettings(Sub(s)
                                     before = New AppSettings With {.DataFolder = s.DataFolder, .DataFolderPending = s.DataFolderPending,
                                                                    .DataFolderPendingAdopt = s.DataFolderPendingAdopt}
                                     s.DataFolder = setting
                                     s.DataFolderPending = ""
                                     s.DataFolderPendingAdopt = False
                                 End Sub)
            ' DER EINTRAG MUSS AUF DER PLATTE STEHEN, bevor am alten Ort etwas geloescht wird.
            ' AppSettingsService schreibt sonst erst anderthalb Sekunden spaeter; endet der Prozess
            ' dazwischen, zeigt settings.json auf einen geleerten Ort. Gelingt das Schreiben nicht,
            ' gilt der Wechsel als gescheitert: Eintrag und Vormerkung wie vorher, eine eben
            ' geschriebene Marke am Ziel wieder weg, und die Ausnahme baut das Ziel zurueck.
            If Not FlushFolderSettings() Then
                If before IsNot Nothing Then
                    UpdateFolderSettings(Sub(s)
                                             s.DataFolder = before.DataFolder
                                             s.DataFolderPending = before.DataFolderPending
                                             s.DataFolderPendingAdopt = before.DataFolderPendingAdopt
                                         End Sub)
                End If
                If setting.Length > 0 Then RemoveDataMarkers(target, keep:=existingMarkers)
                Throw New IOException("settings.json could not be written, data folder change not committed")
            End If
            If previousRoot Is Nothing Then Return
            RemoveDataMarkers(previousRoot)
        End Sub

        ''' <summary>Fuer den Pruefstand: schreibt statt AppSettingsService, damit ein Wechsel in
        ''' einem Wegwerf-Heim nachgestellt werden kann.</summary>
        Friend Shared FolderSettingsWriterOverride As Action(Of Action(Of AppSettings))

        Private Shared Sub UpdateFolderSettings(mutate As Action(Of AppSettings))
            Dim writer = FolderSettingsWriterOverride
            If writer IsNot Nothing Then
                writer(mutate)
            Else
                AppSettingsService.Update(mutate)
            End If
        End Sub

        ''' <summary>Fuer den Pruefstand: ersetzt das sofortige Schreiben von settings.json, etwa
        ''' um eine volle Platte nachzustellen. False heisst: nicht geschrieben.</summary>
        Friend Shared FolderSettingsFlushOverride As Func(Of Boolean)

        ''' <summary>Schreibt den Stand sofort. Mit dem Ersatz des Pruefstands steht er schon
        ''' in der Datei.</summary>
        Private Shared Function FlushFolderSettings() As Boolean
            Dim flush = FolderSettingsFlushOverride
            If flush IsNot Nothing Then Return flush()
            If FolderSettingsWriterOverride IsNot Nothing Then Return True
            Return AppSettingsService.FlushNow()
        End Function

        ''' <summary>Gleicht nach einem Wechsel die Namen an, die nur in einem gewaehlten
        ''' Datenordner den Rechnernamen tragen (<see cref="MachineSpecificName"/>): die Sperrdatei
        ''' der Karte, die Marke der laufenden Karte und den Ordner des Startschutzes. Ohne das
        ''' laegen sie nach dem Umzug vom Ort ab Werk in einen gewaehlten (oder zurueck) unter dem
        ''' anderen Namen, und die Entscheidung, Karte oder Modell zu sperren, waere vergessen.
        ''' Nur die Namen dieses Rechners; die anderer Rechner bleiben, wie sie sind. Ein
        ''' vorhandenes Ziel bleibt wie beim Umzug der deutschen Namen.</summary>
        Friend Shared Sub AlignMachineSpecificNames(dataRoot As String, fromChosen As Boolean, toChosen As Boolean, log As List(Of String))
            If fromChosen = toChosen Then Return
            Dim fromSuffix = If(fromChosen, "." & MachineTag, "")
            Dim toSuffix = If(toChosen, "." & MachineTag, "")
            Try
                Dim oldGuard = Path.Combine(dataRoot, StartGuardFolderName & fromSuffix)
                If Directory.Exists(oldGuard) Then
                    MigrateGuardFolder(oldGuard, Path.Combine(dataRoot, StartGuardFolderName & toSuffix), log)
                End If
                For Each name In {(GpuBlockFileName, ".json"), (GpuBusyMarkerName, ".marker")}
                    Dim oldFile = Path.Combine(dataRoot, name.Item1 & fromSuffix & name.Item2)
                    If File.Exists(oldFile) Then
                        FolderLayoutMigration.MoveFileMerging(oldFile, Path.Combine(dataRoot, name.Item1 & toSuffix & name.Item2), log)
                    End If
                Next
            Catch ex As Exception
                log.Add("machine specific names not aligned: " & ex.Message)
            End Try
        End Sub

        ''' <summary>Gehoert ein Eintrag zum Ordner der Einstellungen und nicht zu den Daten?</summary>
        Friend Shared Function BelongsToConfig(name As String) As Boolean
            ' Der Riegel des Starts ist waehrend des Umzugs offen und gehoert zu den Einstellungen.
            Return name.StartsWith(SettingsFileName, StringComparison.Ordinal) OrElse
                   String.Equals(name, LegacyModelsFolderName, StringComparison.Ordinal) OrElse
                   String.Equals(name, StartupGateFileName, StringComparison.Ordinal)
        End Function

        Private Shared Sub ClearPending()
            UpdateFolderSettings(Sub(s)
                                     s.DataFolderPending = ""
                                     s.DataFolderPendingAdopt = False
                                 End Sub)
        End Sub

        Private Shared Sub AddNotice(kind As FolderStartupNoticeKind, folder As String)
            SyncLock _notices
                _notices.Add(New FolderStartupNotice With {.Kind = kind, .Folder = If(folder, "")})
            End SyncLock
        End Sub

        ''' <summary>Die Meldungen des Starts, genau einmal: wer sie nimmt, zeigt sie.</summary>
        Public Shared Function TakeStartupNotices() As List(Of FolderStartupNotice)
            SyncLock _notices
                Dim taken = _notices.ToList()
                _notices.Clear()
                Return taken
            End SyncLock
        End Function

        Private Shared Sub WriteStartupLog(log As List(Of String))
            If log.Count = 0 Then Return
            For Each line In log
                DiagnosticLogService.LogAlways("AppFolders", line)
            Next
            Try
                Dim folder = LogsFolder
                Directory.CreateDirectory(folder)
                Dim stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Globalization.CultureInfo.InvariantCulture)
                File.AppendAllLines(Path.Combine(folder, StartupLogFileName), log.Select(Function(l) stamp & " " & l))
            Catch ex As Exception
                DiagnosticLogService.LogException("AppFolders.StartupLog", ex)
            End Try
        End Sub

        ' --- Fuer die Einstellungen ------------------------------------------------------

        ''' <summary>Der vorgemerkte Datenordner, "" wenn keiner.</summary>
        Public Shared ReadOnly Property PendingDataFolder As String
            Get
                Return If(AppSettingsService.Load().DataFolderPending, "")
            End Get
        End Property

        Public Shared ReadOnly Property PendingDataFolderIsAdopt As Boolean
            Get
                Return AppSettingsService.Load().DataFolderPendingAdopt
            End Get
        End Property

        ''' <summary>Merkt einen Wechsel fuer den naechsten Start vor (der Ort aus
        ''' <see cref="ValidateNewDataFolder"/>).</summary>
        Public Shared Sub RequestDataFolderChange(target As String, adopt As Boolean)
            AppSettingsService.Update(Sub(s)
                                          s.DataFolderPending = If(target, "")
                                          s.DataFolderPendingAdopt = adopt
                                      End Sub)
        End Sub

        ''' <summary>Gibt einen gewaehlten Datenordner auf, der nicht erreichbar ist: ab dem naechsten
        ''' Start gilt wieder der ab Werk, ohne Umzug (vom fehlenden Ort laesst sich nichts holen).
        ''' Am gewaehlten Ort wird nichts angefasst.</summary>
        Public Shared Sub ForgetUnreachableDataFolder()
            AppSettingsService.Update(Sub(s)
                                          s.DataFolder = ""
                                          s.DataFolderPending = ""
                                          s.DataFolderPendingAdopt = False
                                      End Sub)
        End Sub

        ''' <summary>Nimmt einen vorgemerkten Wechsel zurueck.</summary>
        Public Shared Sub CancelDataFolderChange()
            ClearPending()
        End Sub

    End Class

End Namespace
