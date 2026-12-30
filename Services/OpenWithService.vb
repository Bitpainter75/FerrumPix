Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Models

Namespace Services

    ''' <summary>
    ''' "Öffnen mit": gibt die ORIGINALDATEI an ein Programm, das der Nutzer in den Einstellungen
    ''' eingetragen hat. Ohne Bearbeitungen und ohne Rueckweg (entschieden 2026-09-11) - es wird
    ''' nichts gerendert, es entsteht keine Datei, und FerrumPix wartet auf nichts. Wer seine
    ''' Bearbeitung weitergeben will, speichert oder exportiert vorher bewusst.
    '''
    ''' Warum nicht ueber <see cref="ShellOpenService"/>: der kennt nur die Systemvorgabe fuer den
    ''' Dateityp, und die ist bei RAW oft FerrumPix selbst. Hier wird ein bestimmtes Programm mit
    ''' eigenen Parametern gestartet - als einzelne Werte und ohne Shell, damit Leerzeichen und
    ''' Sonderzeichen im Pfad nichts anrichten. Das Aktivierungs-Token fuer Wayland geht genauso
    ''' mit wie dort, sonst bliebe das neue Fenster hinten.
    ''' </summary>
    Public NotInheritable Class OpenWithService

        Private Sub New()
        End Sub

        ''' <summary>Steht fuer den Dateipfad. Bei mehreren Dateien wird jeder Parameter, der ihn
        ''' enthaelt, je Datei wiederholt.</summary>
        Public Const FilePlaceholder As String = "%f"

        ''' <summary>Die eingetragenen Programme, die sich starten lassen - ein Eintrag ohne
        ''' Programm steht zwar in den Einstellungen (er wird gerade ausgefuellt), aber nicht im
        ''' Menue.</summary>
        Public Shared Function ConfiguredPrograms() As IReadOnlyList(Of OpenWithProgramSettings)
            Dim programs = AppSettingsService.Load()?.OpenWithPrograms
            If programs Is Nothing Then Return New List(Of OpenWithProgramSettings)()
            Return programs.Where(Function(p) p IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(p.ProgramPath)).ToList()
        End Function

        Public Shared Function FindProgram(id As String) As OpenWithProgramSettings
            If String.IsNullOrWhiteSpace(id) Then Return Nothing
            Return ConfiguredPrograms().FirstOrDefault(Function(p) String.Equals(p.Id, id, StringComparison.Ordinal))
        End Function

        ''' <summary>Was im Menue steht: der eingetragene Name, sonst der Dateiname des Programms -
        ''' bei einer Befehlszeile im Programmfeld der des ersten Stuecks. Der Name stammt vom Nutzer
        ''' und wird nicht uebersetzt.</summary>
        Public Shared Function DisplayName(program As OpenWithProgramSettings) As String
            If program Is Nothing Then Return ""
            Dim name = If(program.Name, "").Trim()
            If name.Length > 0 Then Return name
            ' Ein Starter traegt seinen Namen selbst.
            If DesktopEntryLauncher.IsLauncherFile(program.ProgramPath) Then
                Dim launcherName = If(DesktopEntryLauncher.Read(program.ProgramPath.Trim())?.Name, "").Trim()
                If launcherName.Length > 0 Then Return launcherName
            End If
            Dim path = SplitProgramField(program.ProgramPath).Program.TrimEnd("/"c, "\"c)
            Dim fileName = IO.Path.GetFileNameWithoutExtension(path)
            Return If(String.IsNullOrWhiteSpace(fileName), path, fileName)
        End Function

        ''' <summary>Kann dieses Element weitergegeben werden? Nur eine LOKALE Datei: ein Serverbild
        ''' traegt einen Pseudo-Pfad, den kein fremdes Programm oeffnen kann, und ein Ordner ist
        ''' kein Bild.</summary>
        Public Shared Function IsOpenable(item As ImageItem) As Boolean
            If item Is Nothing Then Return False
            If item.IsFolder OrElse item.IsParentFolderEntry OrElse item.IsRemoteAsset OrElse item.IsTrashed Then Return False
            Return Not String.IsNullOrWhiteSpace(item.FilePath)
        End Function

        ''' <summary>Zerlegt die Parameterzeile in einzelne Werte. Doppelte und einfache
        ''' Anfuehrungszeichen fassen zusammen, was Leerzeichen enthaelt; sie selbst gehoeren nicht
        ''' zum Wert. Ein Rueckstrich hat keine Sonderbedeutung - er kommt in Windows-Pfaden vor.
        '''
        ''' Fehlt das schliessende Anfuehrungszeichen, wird der Rest der Zeile EIN Wert. Gestartet wird
        ''' so etwas nicht, siehe <see cref="UnclosedQuoteFieldOf"/>.</summary>
        Public Shared Function SplitArguments(text As String) As List(Of String)
            Dim hasUnclosedQuote = False
            Return SplitArguments(text, hasUnclosedQuote)
        End Function

        Private Shared Function SplitArguments(text As String, ByRef hasUnclosedQuote As Boolean) As List(Of String)
            Dim result As New List(Of String)()
            hasUnclosedQuote = False
            If String.IsNullOrWhiteSpace(text) Then Return result
            Dim current As New StringBuilder()
            Dim inToken = False
            Dim quote As Char = ChrW(0)
            For Each c In text
                If quote <> ChrW(0) Then
                    If c = quote Then
                        quote = ChrW(0)
                    Else
                        current.Append(c)
                    End If
                ElseIf c = """"c OrElse c = "'"c Then
                    quote = c
                    inToken = True
                ElseIf Char.IsWhiteSpace(c) Then
                    If inToken Then
                        result.Add(current.ToString())
                        current.Clear()
                        inToken = False
                    End If
                Else
                    current.Append(c)
                    inToken = True
                End If
            Next
            If inToken Then result.Add(current.ToString())
            hasUnclosedQuote = quote <> ChrW(0)
            Return result
        End Function

        ''' <summary>In welchem Feld ein Anfuehrungszeichen ohne Gegenstueck steht, mit der
        ''' uebersetzten Beschriftung des Felds; leer, wenn alles geschlossen ist. Gefragt wird nur nach
        ''' Zeilen, die der Start wirklich zerlegt: ein vorhandener Programmpfad darf einen Apostroph
        ''' tragen, und bei einem Starter gelten die Parameter nicht.</summary>
        Friend Shared Function UnclosedQuoteFieldOf(programField As String, arguments As String) As String
            If (If(programField, "") & arguments).IndexOfAny({""""c, "'"c}) < 0 Then Return ""
            If DesktopEntryLauncher.IsLauncherFile(programField) Then Return ""
            Dim hasUnclosedQuote = False
            If IsCommandLine(If(programField, "").Trim()) Then
                SplitArguments(programField, hasUnclosedQuote)
                If hasUnclosedQuote Then Return LocalizationService.T("Programm")
            End If
            SplitArguments(arguments, hasUnclosedQuote)
            Return If(hasUnclosedQuote, LocalizationService.T("Parameter"), "")
        End Function

        ''' <summary>Der Hinweis unter dem Eintrag in den Einstellungen, sonst leer.</summary>
        Public Shared Function EntryProblem(programField As String, arguments As String) As String
            Dim field = UnclosedQuoteFieldOf(programField, arguments)
            If field.Length = 0 Then Return ""
            Return String.Format(LocalizationService.T("Im Feld {0} fehlt das schließende Anführungszeichen. So startet das Programm nicht."), field)
        End Function

        ''' <summary>Der Hinweis unter dem Eintrag, wenn eine Shell im Programmfeld den Dateinamen als Teil
        ''' eines Befehls liest, sonst leer. Er warnt nur: der Eintrag startet, wie er dasteht.</summary>
        Public Shared Function EntryShellHint(programField As String, arguments As String) As String
            ' Bei einem Starter gelten seine eigene Zeile und nicht die Parameter.
            If DesktopEntryLauncher.IsLauncherFile(programField) Then Return ""
            Dim split = SplitProgramField(programField)
            Dim found = ShellCommandText.ShellReadingFileName(split.Program, split.Leading.Concat(SplitArguments(arguments)))
            If found.Shell.Length = 0 Then Return ""
            If found.MissesFileSwitch Then
                Return String.Format(LocalizationService.T("Achtung: {0} liest den Dateinamen als Teil eines Befehls. Zeichen wie & oder ; darin können etwas anderes ausführen. Setze besser den Schalter -File vor das Skript."), found.Shell)
            End If
            Return String.Format(LocalizationService.T("Achtung: {0} liest den Dateinamen als Teil eines Befehls. Zeichen wie & oder ; darin können etwas anderes ausführen. Trage besser das Programm oder eine Skriptdatei direkt ein."), found.Shell)
        End Function

        ''' <summary>Die Meldung, wenn <see cref="Launch"/> nicht gelang: ein Fehler im Eintrag, den der
        ''' Anwender selbst beheben kann, sonst nur, dass es nicht ging.</summary>
        Public Shared Function LaunchFailureMessage(program As OpenWithProgramSettings) As String
            Dim field = UnclosedQuoteFieldOf(program?.ProgramPath, program?.Arguments)
            If field.Length > 0 Then
                Return String.Format(LocalizationService.T("{0} nicht gestartet: In den Einstellungen fehlt im Feld {1} das schließende Anführungszeichen"),
                                     DisplayName(program), field)
            End If
            Return String.Format(LocalizationService.T("{0} konnte nicht gestartet werden"), DisplayName(program))
        End Function

        ''' <summary>Die Werte fuer den Aufruf: jeder Parameter mit %f einmal je Datei, und ohne %f
        ''' die Dateien hinten angehaengt. So bekommt ein Programm eine ganze Auswahl in EINEM
        ''' Aufruf, statt fuer jedes Bild eine eigene Instanz zu starten.</summary>
        Public Shared Function BuildArguments(arguments As String, filePaths As IList(Of String)) As List(Of String)
            Return ExpandPlaceholders(SplitArguments(arguments), filePaths)
        End Function

        Private Shared Function ExpandPlaceholders(tokens As IEnumerable(Of String), filePaths As IList(Of String)) As List(Of String)
            Dim files = If(filePaths, New List(Of String)())
            Dim result As New List(Of String)()
            Dim placed = False
            For Each token In tokens
                If token.Contains(FilePlaceholder) Then
                    For Each file In files
                        result.Add(token.Replace(FilePlaceholder, file))
                    Next
                    placed = True
                Else
                    result.Add(token)
                End If
            Next
            If Not placed Then result.AddRange(files)
            Return result
        End Function

        ''' <summary>Das Programmfeld, zerlegt in Programm und vorangestellte Werte.
        '''
        ''' Im Feld darf eine ganze Befehlszeile stehen, etwa env "WINEPREFIX=/home/name/.wine" wine
        ''' fuer ein Windows-Programm unter Wine: ist der Eintrag keine vorhandene Datei und enthaelt er
        ''' Leerzeichen, wird er wie die Parameter zerlegt, das erste Stueck ist das Programm. Ein
        ''' VORHANDENER Pfad mit Leerzeichen bleibt ein Pfad - sonst liefe "/opt/Mein Programm/app"
        ''' als Programm "/opt/Mein" los.</summary>
        Private Shared Function SplitProgramField(programField As String) As (Program As String, Leading As List(Of String))
            Dim program = If(programField, "").Trim()
            Dim leading As New List(Of String)()
            If Not IsCommandLine(program) Then Return (program, leading)
            Dim parts = SplitArguments(program)
            If parts.Count = 0 Then Return (program, leading)
            leading.AddRange(parts.Skip(1))
            Return (parts(0), leading)
        End Function

        Private Shared Function IsCommandLine(programField As String) As Boolean
            If programField.Length = 0 OrElse Not programField.Any(AddressOf Char.IsWhiteSpace) OrElse File.Exists(programField) Then Return False
            ' Ein Buendel auf dem Mac ist ein Ordner und geht als Ganzes an open.
            Return Not IsMacBundle(programField)
        End Function

        Private Shared Function IsMacBundle(programField As String) As Boolean
            Return OperatingSystem.IsMacOS() AndAlso programField.TrimEnd("/"c).EndsWith(".app", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Programm und Werte fuer den Start ausserhalb eines Mac-Buendels. Die Werte aus
        ''' dem Programmfeld stehen vor den Parametern, und %f wirkt in beiden - wer die ganze Zeile
        ''' samt %f ins Programmfeld schreibt, bekommt dasselbe wie mit getrennten Feldern.</summary>
        Friend Shared Function BuildCommand(programField As String, arguments As String,
                                            files As IList(Of String)) As (FileName As String, Arguments As List(Of String))
            Dim split = SplitProgramField(programField)
            Dim tokens = split.Leading.Concat(SplitArguments(arguments))
            Return (split.Program, ExpandPlaceholders(tokens, files))
        End Function

        ''' <summary>So lange nach dem Start zaehlt ein Ende mit Fehlercode als gescheiterter Start.
        ''' Ein Programm, das seine Datei nicht findet oder seine Werte nicht versteht, beendet sich
        ''' in dieser Zeit; eines, das an ein schon laufendes uebergibt, endet mit 0.</summary>
        Friend Shared ReadOnly EarlyExitWindow As TimeSpan = TimeSpan.FromSeconds(10)

        ''' <summary>Startet das Programm mit den Dateien. True, wenn der Start gelang - was das
        ''' Programm danach tut, liegt ausserhalb.
        '''
        ''' Endet ein gestartetes Programm innerhalb von <see cref="EarlyExitWindow"/> mit einem
        ''' Fehlercode, ruft das <paramref name="onEarlyExit"/> mit dem Code auf, auf einem Faden
        ''' des Pools. Ohne das bliebe es still: der Start selbst gelang, und was das Programm auf
        ''' seine Fehlerausgabe schreibt, sieht niemand.</summary>
        Public Shared Function Launch(program As OpenWithProgramSettings, filePaths As IEnumerable(Of String),
                                      source As String, Optional onEarlyExit As Action(Of Integer) = Nothing) As Boolean
            If program Is Nothing OrElse String.IsNullOrWhiteSpace(program.ProgramPath) Then Return False
            Dim files = If(filePaths, Enumerable.Empty(Of String)()).
                        Where(Function(p) Not String.IsNullOrWhiteSpace(p) AndAlso File.Exists(p)).
                        ToList()
            If files.Count = 0 Then Return False
            If UnclosedQuoteFieldOf(program.ProgramPath, program.Arguments).Length > 0 Then
                DiagnosticLogService.LogAlways("OpenWith", $"offenes Anfuehrungszeichen, nicht gestartet: {program.ProgramPath} {program.Arguments}")
                Return False
            End If

            Try
                Dim infos = CreateStartInfos(program.ProgramPath.Trim(), program.Arguments, files)
                If infos.Count = 0 Then
                    DiagnosticLogService.LogAlways("OpenWith", $"kein Befehl aus {program.ProgramPath.Trim()} (Starter ohne Exec-Zeile?)")
                    Return False
                End If
                Dim snap = SnapNameOf(program.ProgramPath)
                For Each info In infos
                    ' Die Befehlszeile ins Protokoll: was das Programm danach mit der Datei tut, sieht
                    ' FerrumPix nicht, und ohne diese Zeile laesst sich eine Meldung wie "das Programm
                    ' nimmt die Datei nicht an" nicht von einem falschen Aufruf unterscheiden.
                    DiagnosticLogService.LogAlways("OpenWith",
                        $"{info.FileName} {info.Arguments}{String.Join(" ", info.ArgumentList.Select(Function(a) """" & a & """"))}" &
                        If(String.IsNullOrEmpty(snap), "", $" (Snap {snap})"))
                    If OperatingSystem.IsLinux() Then
                        Dim resolved = FindExecutable(info.FileName, info.WorkingDirectory)
                        If resolved Is Nothing Then
                            DiagnosticLogService.LogAlways("OpenWith", $"{info.FileName} nicht gefunden (Suchpfad: {Environment.GetEnvironmentVariable("PATH")})")
                            Return False
                        End If
                        info.FileName = resolved
                    End If
                    ShellOpenService.PassActivationToken(info)
                    WatchEarlyExit(Process.Start(info), info.FileName, onEarlyExit)
                Next
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException(source, ex)
                Return False
            End Try
        End Function

        ''' <summary>Gibt den Prozess frei, sobald er endet oder das Zeitfenster vorbei ist; endet er
        ''' darin mit einem Fehlercode, steht das im Protokoll und geht an den Aufrufer.</summary>
        Private Shared Sub WatchEarlyExit(started As Process, fileName As String, onEarlyExit As Action(Of Integer))
            If started Is Nothing Then Return
            Task.Run(Async Function()
                         Using started
                             Using timeout As New CancellationTokenSource(EarlyExitWindow)
                                 Try
                                     Await started.WaitForExitAsync(timeout.Token).ConfigureAwait(False)
                                 Catch ex As OperationCanceledException
                                     ' Laeuft noch: der Start gilt als gelungen.
                                     Return
                                 End Try
                             End Using
                             Dim code = started.ExitCode
                             If code = 0 Then Return
                             DiagnosticLogService.LogAlways("OpenWith", $"{fileName} gleich nach dem Start beendet, Fehlercode {code}")
                             onEarlyExit?.Invoke(code)
                         End Using
                     End Function)
        End Sub

        ''' <summary>Das Programm, wie die Shell es startet: ein Name ohne / wird nur im Suchpfad
        ''' gesucht, ein Pfad gilt vom Arbeitsordner aus (leer: der von FerrumPix). Nothing, wenn es
        ''' dort keine ausfuehrbare Datei gibt.
        '''
        ''' Process.Start saehe vor dem Suchpfad noch im Ordner von FerrumPix und im aktuellen Ordner
        ''' nach; eine Datei gleichen Namens dort startete dann statt des Programms. Die
        ''' Arbeitsflaechen tun das nicht, und ein Starter soll unter FerrumPix dasselbe tun wie
        ''' dort.</summary>
        Friend Shared Function FindExecutable(program As String, Optional workingDirectory As String = Nothing) As String
            If String.IsNullOrEmpty(program) Then Return Nothing
            If program.Contains("/"c) Then
                Dim baseFolder = If(String.IsNullOrEmpty(workingDirectory), Environment.CurrentDirectory, workingDirectory)
                Dim full = If(IO.Path.IsPathRooted(program), program, IO.Path.GetFullPath(IO.Path.Combine(baseFolder, program)))
                Return If(IsExecutableFile(full), full, Nothing)
            End If
            For Each folder In If(Environment.GetEnvironmentVariable("PATH"), "").Split(IO.Path.PathSeparator)
                ' Ein leerer Eintrag im Suchpfad steht fuer den aktuellen Ordner.
                Dim candidate = IO.Path.Combine(If(folder.Length = 0, Environment.CurrentDirectory, folder), program)
                If IsExecutableFile(candidate) Then Return candidate
            Next
            Return Nothing
        End Function

        Private Shared Function IsExecutableFile(path As String) As Boolean
            Try
                If Not File.Exists(path) Then Return False
                Const anyExecute = UnixFileMode.UserExecute Or UnixFileMode.GroupExecute Or UnixFileMode.OtherExecute
                Return OperatingSystem.IsWindows() OrElse (File.GetUnixFileMode(path) And anyExecute) <> 0
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Der Name des Snaps, wenn das Programm unter Linux als Snap laeuft, sonst leer.
        '''
        ''' Ein Snap liest ausserhalb des Benutzerordners nur, was ihm freigegeben ist; Speicherkarten
        ''' und USB-Laufwerke (/media, /run/media, /mnt) erst nach "snap connect NAME:removable-media".
        ''' Ueber den eigenen Dateidialog geht es trotzdem, weil der ueber das Portal laeuft und die
        ''' gewaehlte Datei einzeln freigibt. Ein Pfad als Startparameter bekommt diese Freigabe nicht:
        ''' das Programm startet, oeffnet die Datei aber nicht.
        '''
        ''' Erkannt wird ein Snap an seinem Starter: /snap/bin/NAME oder NAME.APP, ein Verweis auf
        ''' /usr/bin/snap, oder ausdruecklich "snap run NAME" im Programmfeld.</summary>
        Friend Shared Function SnapNameOf(programField As String) As String
            If Not OperatingSystem.IsLinux() Then Return ""
            ' Bei einem Starter zaehlt das Programm aus seiner Exec-Zeile.
            If DesktopEntryLauncher.IsLauncherFile(programField) Then programField = DesktopEntryLauncher.CommandLineOf(programField.Trim())
            Dim split = SplitProgramField(programField)
            Dim program = split.Program
            If String.IsNullOrWhiteSpace(program) Then Return ""
            If String.Equals(IO.Path.GetFileName(program), "snap", StringComparison.Ordinal) Then
                If split.Leading.Count >= 2 AndAlso split.Leading(0) = "run" Then Return SnapBaseName(split.Leading(1))
                Return ""
            End If
            Dim resolved = ResolveOnPath(program)
            If resolved Is Nothing Then Return ""
            If String.Equals(IO.Path.GetDirectoryName(resolved), "/snap/bin", StringComparison.Ordinal) Then
                Return SnapBaseName(IO.Path.GetFileName(resolved))
            End If
            Try
                Dim target = File.ResolveLinkTarget(resolved, returnFinalTarget:=True)
                If target IsNot Nothing AndAlso String.Equals(target.FullName, "/usr/bin/snap", StringComparison.Ordinal) Then
                    Return SnapBaseName(IO.Path.GetFileName(resolved))
                End If
            Catch
                ' Ein Verweis, der sich nicht aufloesen laesst, ist kein Snap-Starter.
            End Try
            Return ""
        End Function

        ''' <summary>Aus "gimp" oder "gimp.gimp" der Name des Snaps.</summary>
        Private Shared Function SnapBaseName(launcher As String) As String
            Dim name = If(launcher, "")
            Dim dot = name.IndexOf("."c)
            Return If(dot > 0, name.Substring(0, dot), name)
        End Function

        ''' <summary>Ein Programmname wie die Shell ihn findet: ein Pfad bleibt ein Pfad, ein blosser
        ''' Name wird im Suchpfad gesucht. Nothing, wenn es ihn nicht gibt.</summary>
        Private Shared Function ResolveOnPath(program As String) As String
            If program.Contains("/"c) Then Return If(File.Exists(program) OrElse New FileInfo(program).LinkTarget IsNot Nothing, program, Nothing)
            For Each folder In If(Environment.GetEnvironmentVariable("PATH"), "").Split(IO.Path.PathSeparator)
                If String.IsNullOrWhiteSpace(folder) Then Continue For
                Dim candidate = IO.Path.Combine(folder, program)
                If File.Exists(candidate) Then Return candidate
            Next
            Return Nothing
        End Function

        ''' <summary>Liegt die Datei dort, wo ein Snap mit der Standardfreigabe "home" sie lesen kann:
        ''' im Benutzerordner und nicht in einem versteckten Ordner darin?</summary>
        Friend Shared Function IsReadableForSnap(filePath As String, Optional homeFolder As String = Nothing) As Boolean
            Dim home = If(homeFolder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            If String.IsNullOrEmpty(home) OrElse String.IsNullOrEmpty(filePath) Then Return False
            Dim full = IO.Path.GetFullPath(filePath)
            Dim root = home.TrimEnd("/"c) & "/"
            If Not full.StartsWith(root, StringComparison.Ordinal) Then Return False
            Return Not full.Substring(root.Length).Split("/"c).Any(Function(part) part.StartsWith("."c))
        End Function

        ''' <summary>Der Hinweis nach dem Start, wenn das Programm ein Snap ist und eine der Dateien
        ''' ausserhalb dessen liegt, was es ohne weitere Freigabe lesen darf; sonst leer. Der Start
        ''' selbst gelingt in diesem Fall, nur bekommt das Programm die Datei nicht zu lesen, und
        ''' ohne den Hinweis sieht das aus, als lehne es das Format ab.</summary>
        Public Shared Function AccessHint(program As OpenWithProgramSettings, filePaths As IEnumerable(Of String)) As String
            If program Is Nothing OrElse filePaths Is Nothing Then Return ""
            Dim snap = SnapNameOf(program.ProgramPath)
            If snap.Length = 0 Then Return ""
            If filePaths.All(Function(p) IsReadableForSnap(p)) Then Return ""
            Return String.Format(
                LocalizationService.T("{0} läuft als Snap und darf Dateien außerhalb des Benutzerordners nur nach Freigabe lesen. Für Speicherkarten und USB-Laufwerke: snap connect {1}:removable-media"),
                DisplayName(program), snap)
        End Function

        ''' <summary>Die Meldung, wenn das Programm sich gleich nach dem Start mit einem Fehlercode
        ''' beendet hat (siehe <see cref="Launch"/>).</summary>
        Public Shared Function EarlyExitMessage(program As OpenWithProgramSettings, exitCode As Integer) As String
            Return String.Format(LocalizationService.T("{0} hat sich gleich nach dem Start mit dem Fehlercode {1} beendet"),
                                 DisplayName(program), exitCode)
        End Function

        ''' <summary>Die Werte fuer "open", wenn das Programm auf dem Mac ein .app-Buendel ist.
        '''
        ''' OHNE %f gehen die Dateien an open selbst: so oeffnet der Mac Dokumente, auch in einem
        ''' schon laufenden Programm. Eigene Parameter stehen dahinter nach "--args".
        '''
        ''' MIT %f steht der Pfad IN einem Parameter, und der erreicht das Programm nur ueber
        ''' "--args". Diese Werte liest ein Programm aber nur beim Start; laeuft es schon, verwirft
        ''' open sie still. Deshalb dann "-n" fuer eine neue Instanz - sonst ginge genau das
        ''' eingetragene Argument verloren, und das Programm oeffnete sich ohne Datei. Frueher fielen
        ''' Parameter mit %f hier ganz weg.</summary>
        Friend Shared Function BuildMacOpenArguments(programPath As String, arguments As String,
                                                    files As IList(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            Dim fileList = If(files, New List(Of String)())
            If SplitArguments(arguments).Any(Function(t) t.Contains(FilePlaceholder)) Then
                result.Add("-n")
                result.Add("-a")
                result.Add(programPath)
                result.Add("--args")
                result.AddRange(BuildArguments(arguments, fileList))
                Return result
            End If

            result.Add("-a")
            result.Add(programPath)
            result.AddRange(fileList)
            Dim own = SplitArguments(arguments)
            If own.Count > 0 Then
                result.Add("--args")
                result.AddRange(own)
            End If
            Return result
        End Function

        ''' <summary>Die Aufrufe fuer die Dateien, meist genau einer.
        '''
        ''' Auf dem Mac ist ein Programm meist ein .app-Buendel und kein ausfuehrbarer Pfad; es startet
        ''' ueber "open -a", siehe <see cref="BuildMacOpenArguments"/>. Ein Starter der Arbeitsflaeche
        ''' (.desktop, .nemo_action) bestimmt seinen Aufruf selbst mit seiner Exec-Zeile, siehe
        ''' <see cref="DesktopEntryLauncher"/>; die Parameter der Einstellung gelten dann nicht, und
        ''' mit %f oder %u darin startet das Programm je Datei einmal. Alles andere ueber
        ''' <see cref="BuildCommand"/>.</summary>
        Friend Shared Function CreateStartInfos(programPath As String, arguments As String,
                                                files As List(Of String)) As List(Of ProcessStartInfo)
            Dim result As New List(Of ProcessStartInfo)()
            If IsMacBundle(programPath) Then
                Dim info = New ProcessStartInfo("open")
                For Each token In BuildMacOpenArguments(programPath, arguments, files)
                    info.ArgumentList.Add(token)
                Next
                result.Add(info)
            ElseIf DesktopEntryLauncher.IsLauncherFile(programPath) Then
                For Each launcherCall In DesktopEntryLauncher.BuildCommands(DesktopEntryLauncher.Read(programPath.Trim()), files)
                    Dim info = New ProcessStartInfo(launcherCall.FileName)
                    For Each token In launcherCall.Arguments
                        info.ArgumentList.Add(token)
                    Next
                    If launcherCall.WorkingDirectory.Length > 0 Then info.WorkingDirectory = launcherCall.WorkingDirectory
                    result.Add(info)
                Next
            Else
                Dim command = BuildCommand(programPath, arguments, files)
                Dim info = New ProcessStartInfo(command.FileName)
                For Each token In command.Arguments
                    info.ArgumentList.Add(token)
                Next
                result.Add(info)
            End If
            For Each info In result
                info.UseShellExecute = False
                If OperatingSystem.IsWindows() AndAlso IsBatchFile(info.FileName) Then RunThroughCommandInterpreter(info)
            Next
            Return result
        End Function

        ''' <summary>Eine Stapeldatei von Windows? Leerzeichen und Punkte am Ende laesst Windows beim
        ''' Oeffnen weg, "x.bat." startet also auch x.bat.</summary>
        Friend Shared Function IsBatchFile(program As String) As Boolean
            Dim name = If(program, "").Trim().Trim(""""c).TrimEnd(" "c, "."c)
            Return name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) OrElse name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Stellt den Aufruf einer Stapeldatei auf cmd.exe mit eigener Maskierung um.
        '''
        ''' Eine .bat oder .cmd startet Windows immer ueber cmd.exe, auch wenn sie als Programm
        ''' angegeben ist. .NET fasst einen Wert aber nur in Anfuehrungszeichen, wenn er Leerraum oder
        ''' ein Anfuehrungszeichen enthaelt (die Regeln eines gewoehnlichen Programms); aus dem Bild
        ''' "a&amp;b.jpg" wuerde ohne sie der zweite Befehl b.jpg.</summary>
        Private Shared Sub RunThroughCommandInterpreter(info As ProcessStartInfo)
            Dim script = FindBatchFile(info.FileName.Trim().Trim(""""c))
            If script Is Nothing Then Throw New FileNotFoundException("Stapeldatei nicht gefunden", info.FileName)
            info.Arguments = BuildBatchArguments(script, info.ArgumentList)
            info.ArgumentList.Clear()
            info.FileName = IO.Path.Combine(Environment.SystemDirectory, "cmd.exe")
        End Sub

        ''' <summary>Die Stapeldatei, wo Windows sie sucht: ein Pfad vom aktuellen Ordner aus, ein
        ''' blosser Name im Ordner der Anwendung, im aktuellen und im Suchpfad. Nothing, wenn es sie nicht
        ''' gibt: cmd.exe selbst startete trotzdem, und der Fehler bliebe eine Zeile, die niemand
        ''' sieht.</summary>
        Private Shared Function FindBatchFile(program As String) As String
            If program.IndexOfAny({"\"c, "/"c, ":"c}) >= 0 Then
                Dim full = IO.Path.GetFullPath(program)
                Return If(File.Exists(full), full, Nothing)
            End If
            Dim folders = {AppContext.BaseDirectory, Environment.CurrentDirectory}.
                Concat(If(Environment.GetEnvironmentVariable("PATH"), "").Split(IO.Path.PathSeparator).Select(Function(f) f.Trim(""""c)))
            Return folders.Where(Function(f) f.Length > 0).Select(Function(f) IO.Path.Combine(f, program)).FirstOrDefault(AddressOf File.Exists)
        End Function

        ''' <summary>Die Zeile hinter cmd.exe fuer eine Stapeldatei. Jeder Wert kommt woertlich als ein
        ''' Wert an, welche Zeichen er auch traegt:
        ''' <list type="bullet">
        ''' <item>In Anfuehrungszeichen verlieren &amp; | &lt; &gt; ^ ( ) und die Trennzeichen , ; = ihre
        ''' Bedeutung. Gequotet wird nur, was es braucht, damit ein schlichter Wert im Skript bleibt, wie
        ''' er war.</item>
        ''' <item>Ein % gilt auch in Anfuehrungszeichen. "%%cd:~,%" setzt ein einzelnes % und dahinter
        ''' einen leeren Ausschnitt des aktuellen Ordners, sodass kein Name einer Variable uebrig
        ''' bleibt; dafuer braucht es die Befehlserweiterungen (/e:ON).</item>
        ''' <item>/v:OFF schaltet die Ersetzung ueber ! aus, /d das AutoRun aus der Registrierung.</item>
        ''' <item>Das aeussere Paar Anfuehrungszeichen nimmt cmd.exe bei /c selbst weg.</item>
        ''' </list>
        ''' Ein Zeilenumbruch laesst sich nicht maskieren und wird abgelehnt; in Dateinamen gibt es ihn
        ''' unter Windows nicht. Was das Skript mit seinen Werten anstellt, liegt ausserhalb.</summary>
        Friend Shared Function BuildBatchArguments(script As String, arguments As IEnumerable(Of String)) As String
            Dim line As New StringBuilder("/e:ON /v:OFF /d /c """)
            AppendBatchValue(line, script, forceQuotes:=True)
            For Each argument In arguments
                line.Append(" "c)
                AppendBatchValue(line, argument, forceQuotes:=False)
            Next
            Return line.Append(""""c).ToString()
        End Function

        Private Shared Sub AppendBatchValue(line As StringBuilder, value As String, forceQuotes As Boolean)
            If value.IndexOfAny({ChrW(0), ChrW(10), ChrW(13)}) >= 0 Then Throw New ArgumentException("Zeilenumbruch im Wert fuer eine Stapeldatei")
            ' Ein Rueckstrich am Ende verlangt sie auch: im Skript steht der Wert oft als "%~1", und
            ' dort schuetzte er sonst das schliessende Zeichen.
            Dim needsQuotes = forceQuotes OrElse value.Length = 0 OrElse value.EndsWith("\"c) OrElse
                value.Any(Function(c) Char.IsControl(c) OrElse Char.IsWhiteSpace(c) OrElse
                                      (Char.IsAscii(c) AndAlso Not Char.IsAsciiLetterOrDigit(c) AndAlso Not "#$*+-./:?@\_".Contains(c)))
            If needsQuotes Then line.Append(""""c)
            Dim backslashes = 0
            For Each c In value
                If c = "\"c Then
                    backslashes += 1
                Else
                    If c = """"c Then
                        ' Rueckstriche davor verdoppeln, das Zeichen selbst auch.
                        line.Append("\"c, backslashes).Append(""""c)
                    ElseIf c = "%"c Then
                        line.Append("%%cd:~,")
                    End If
                    backslashes = 0
                End If
                line.Append(c)
            Next
            If needsQuotes Then line.Append("\"c, backslashes).Append(""""c)
        End Sub

    End Class

End Namespace
