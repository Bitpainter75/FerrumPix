Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Erkennt einen Aufruf, bei dem eine Shell den Dateinamen als Teil eines Befehls liest, etwa
    ''' sh -c "programm %f" oder cmd /c skript.bat %f. Ein Dateiname mit ; oder &amp; fuehrt dann aus, was
    ''' dahinter steht. Kein Treffer ist ein Skript (bash skript.sh %f) und ein Befehlstext, der die Datei
    ''' nur als eigenen Wert bekommt (sh -c 'programm "$1"' sh %f).
    ''' </summary>
    Friend NotInheritable Class ShellCommandText

        Private Sub New()
        End Sub

        Private Shared ReadOnly PosixShells As New HashSet(Of String)(StringComparer.Ordinal) From {
            "sh", "bash", "rbash", "dash", "ash", "zsh", "ksh", "mksh", "csh", "tcsh"}

        ''' <summary>Der Name der Shell, die den Dateinamen als Befehlstext liest, sonst leer.
        ''' MissesFileSwitch: es liegt nur daran, dass vor einem Skript der Schalter -File fehlt.</summary>
        ''' <param name="tokens">Die Werte hinter dem Programm, noch mit dem Platzhalter.</param>
        Friend Shared Function ShellReadingFileName(program As String, tokens As IEnumerable(Of String)) As (Shell As String, MissesFileSwitch As Boolean)
            Dim values = tokens.ToList()
            ' Ohne Platzhalter haengt der Start die Dateien hinten an.
            If Not values.Any(AddressOf NamesFile) Then values.Add(OpenWithService.FilePlaceholder)
            If BaseNameOf(program) = "env" Then
                values = CommandBehindEnv(values)
                If values.Count = 0 Then Return ("", False)
                program = values(0)
                values.RemoveAt(0)
            End If

            Dim shell = BaseNameOf(program)
            Dim isRead = False
            Dim missesFileSwitch = False
            Select Case shell
                Case "cmd" : isRead = CmdReadsFileName(values)
                Case "powershell", "pwsh" : isRead = PowerShellReadsFileName(values, shell = "powershell", missesFileSwitch)
                Case "fish" : isRead = FishReadsFileName(values)
                Case Else : isRead = PosixShells.Contains(shell) AndAlso PosixReadsFileName(values)
            End Select
            Return (If(isRead, shell, ""), missesFileSwitch)
        End Function

        Private Shared Function NamesFile(value As String) As Boolean
            Return value.Contains(OpenWithService.FilePlaceholder)
        End Function

        Private Shared Function BaseNameOf(program As String) As String
            Dim name = If(program, "").Trim().Trim(""""c, "'"c)
            name = name.Substring(name.LastIndexOfAny({"/"c, "\"c}) + 1).ToLowerInvariant()
            Return If(name.EndsWith(".exe", StringComparison.Ordinal), name.Substring(0, name.Length - 4), name)
        End Function

        ''' <summary>Was env startet: ohne seine Schalter und die Zuweisungen NAME=WERT.</summary>
        Private Shared Function CommandBehindEnv(values As List(Of String)) As List(Of String)
            Dim index = 0
            While index < values.Count
                Dim value = values(index)
                If value = "-S" OrElse value = "--split-string" Then
                    ' Der naechste Wert ist selbst eine Befehlszeile.
                    Return CommandBehindEnv(OpenWithService.SplitArguments(values.ElementAtOrDefault(index + 1)).
                                            Concat(values.Skip(index + 2)).ToList())
                ElseIf {"-u", "--unset", "-C", "--chdir", "-a", "--argv0"}.Contains(value) Then
                    index += 2
                ElseIf value.StartsWith("-"c) OrElse value.Contains("="c) Then
                    index += 1
                Else
                    Exit While
                End If
            End While
            Return values.Skip(index).ToList()
        End Function

        ''' <summary>sh und Verwandte: -c steht einzeln oder mit anderen Schaltern zusammen (-lc). Der
        ''' Befehlstext ist der erste Wert hinter allen Schaltern, was danach kommt, sind $0, $1 und so
        ''' weiter.</summary>
        Private Shared Function PosixReadsFileName(values As List(Of String)) As Boolean
            Dim takesCommand = False
            Dim index = 0
            While index < values.Count
                Dim value = values(index)
                If value = "--" OrElse value = "-" Then
                    index += 1
                    Exit While
                ElseIf value.StartsWith("--", StringComparison.Ordinal) Then
                    If value = "--rcfile" OrElse value = "--init-file" Then index += 1
                ElseIf value.Length > 1 AndAlso (value(0) = "-"c OrElse value(0) = "+"c) Then
                    If value(0) = "-"c AndAlso value.Contains("c"c) Then takesCommand = True
                    ' -o und -O tragen den Namen der Einstellung im naechsten Wert.
                    If value.EndsWith("o"c) OrElse value.EndsWith("O"c) Then index += 1
                Else
                    Exit While
                End If
                index += 1
            End While
            Return takesCommand AndAlso index < values.Count AndAlso NamesFile(values(index))
        End Function

        ''' <summary>fish: der Befehlstext steht unmittelbar hinter -c oder -C, auch angehaengt.</summary>
        Private Shared Function FishReadsFileName(values As List(Of String)) As Boolean
            For index = 0 To values.Count - 1
                Dim value = values(index)
                If Not value.StartsWith("-"c) OrElse value = "--" Then Return False
                Dim commandText As String = Nothing
                If value.StartsWith("--", StringComparison.Ordinal) Then
                    Dim parts = value.Split("="c, 2)
                    If parts(0) = "--command" OrElse parts(0) = "--init-command" Then commandText = If(parts.Length > 1, parts(1), "")
                Else
                    Dim position = value.IndexOfAny({"c"c, "C"c})
                    If position > 0 Then commandText = value.Substring(position + 1)
                End If
                If commandText Is Nothing Then Continue For
                If commandText.Length = 0 Then
                    index += 1
                    commandText = If(values.ElementAtOrDefault(index), "")
                End If
                If NamesFile(commandText) Then Return True
            Next
            Return False
        End Function

        ''' <summary>cmd liest alles hinter /c, /k oder /r als eine Befehlszeile. Der Schalter darf an
        ''' anderen haengen (/d/c) und den Befehl gleich angehaengt tragen.</summary>
        Private Shared Function CmdReadsFileName(values As List(Of String)) As Boolean
            For index = 0 To values.Count - 1
                If Not values(index).StartsWith("/"c) Then Return False
                Dim switches = values(index).Split("/"c, StringSplitOptions.RemoveEmptyEntries)
                If switches.Any(Function(s) "ckr".Contains(Char.ToLowerInvariant(s(0)))) Then Return values.Skip(index).Any(AddressOf NamesFile)
            Next
            Return False
        End Function

        ''' <summary>PowerShell liest hinter -Command (abgekuerzt bis -c) alles als Befehl, hinter
        ''' -CommandWithArgs nur den naechsten Wert. Ein Skript hinter -File bekommt die Datei als eigenen
        ''' Wert. Den ersten Wert ohne Schalter liest pwsh wie hinter -File, Windows PowerShell
        ''' (powershell.exe) dagegen samt allem dahinter wie hinter -Command.</summary>
        Private Shared Function PowerShellReadsFileName(values As List(Of String), isWindowsPowerShell As Boolean,
                                                        ByRef missesFileSwitch As Boolean) As Boolean
            Dim mayBeValue = False
            For index = 0 To values.Count - 1
                Dim value = values(index)
                If Not value.StartsWith("-"c) AndAlso Not value.StartsWith("/"c) Then
                    If Not mayBeValue Then
                        If Not isWindowsPowerShell OrElse Not values.Skip(index).Any(AddressOf NamesFile) Then Return False
                        missesFileSwitch = value.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
                        Return True
                    End If
                    mayBeValue = False
                    Continue For
                End If
                Dim name = value.Substring(If(value.StartsWith("--", StringComparison.Ordinal), 2, 1)).ToLowerInvariant()
                If name.Length = 0 Then Return False
                If "command".StartsWith(name, StringComparison.Ordinal) Then Return values.Skip(index + 1).Any(AddressOf NamesFile)
                If name = "cwa" OrElse name = "commandwithargs" Then Return NamesFile(If(values.ElementAtOrDefault(index + 1), ""))
                If "file".StartsWith(name, StringComparison.Ordinal) Then Return False
                ' Hinter -EncodedCommand ist ein weiterer Befehl ein Fehler, es laeuft nichts.
                If name = "ec" OrElse "encodedcommand".StartsWith(name, StringComparison.Ordinal) Then Return False
                ' -NoProfile, -NonInteractive, -Login und dergleichen tragen keinen Wert. -i heisst nur bei
                ' pwsh -Interactive, bei Windows PowerShell -InputFormat.
                mayBeValue = Not (name.StartsWith("no", StringComparison.Ordinal) OrElse {"s", "sta", "mta", "l", "login", "interactive"}.Contains(name) OrElse
                                  (name = "i" AndAlso Not isWindowsPowerShell))
            Next
            Return False
        End Function

    End Class

End Namespace
