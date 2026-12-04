Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text

Namespace Services

    ''' <summary>
    ''' Ein Starter der Arbeitsflaeche als Programm fuer "Oeffnen mit": eine .desktop-Datei (etwa unter
    ''' ~/.local/share/applications) oder eine Aktion des Dateimanagers Nemo (.nemo_action). Beide
    ''' sind kein Programm, sondern eine Textdatei mit einer Exec-Zeile; Process.Start scheiterte an
    ''' ihnen. Hier wird die Zeile gelesen, die Platzhalter werden eingesetzt und die Zeile danach in
    ''' Programm und Werte zerlegt, so wie die Arbeitsflaechen es tun, die solche Starter oeffnen.
    '''
    ''' <para>ZERLEGEN nach den Regeln der Shell, ohne Shell: Leerzeichen trennen, einfache
    ''' Anfuehrungszeichen fassen woertlich zusammen, doppelte ebenso, nur steht darin vor ", `, $
    ''' und \ ein Rueckstrich; ausserhalb von Anfuehrungszeichen macht ein Rueckstrich das naechste
    ''' Zeichen woertlich, und ein # am Anfang eines Worts beginnt einen Kommentar. Die Spezifikation
    ''' selbst kennt nur doppelte Anfuehrungszeichen; die Arbeitsflaechen behandeln aber auch
    ''' einfache wie die Shell, und Starter verlassen sich darauf (Exec=wine '/pfad mit
    ''' leerzeichen/app.exe' %F). Frueher zerfiel so ein Pfad an jedem Leerzeichen und behielt die
    ''' Anfuehrungszeichen im Wert; das Programm startete und fand seine Datei nicht.</para>
    '''
    ''' <para>PLATZHALTER in einer .desktop-Datei werden VOR dem Zerlegen eingesetzt, jeder Wert so
    ''' gequotet, dass er genau ein Wert bleibt, auch mitten in Anfuehrungszeichen. Jeder
    ''' Platzhalter fuer Dateien nimmt die Dateien, die noch uebrig sind: %F und %U alle (%U als
    ''' file-Adressen), %f und %u die naechste. Bleiben nach einer Zeile Dateien uebrig, startet das
    ''' Programm noch einmal mit den uebrigen; mit nur %f also je Datei einmal, mit "%F %f" einmal
    ''' mit allen Dateien, und %f bleibt leer. %k wird der Pfad des Starters, %c sein Name, %i das
    ''' Symbol mit "--icon" davor, %% ein Prozentzeichen; die veralteten (%d %D %n %N %v %m) und
    ''' unbekannte fallen weg. Steht gar kein Platzhalter fuer Dateien in der Zeile, werden alle
    ''' Dateien in EINEM Aufruf angehaengt, wie es "Oeffnen mit" auch sonst tut.</para>
    '''
    ''' <para>Eine NEMO-AKTION hat eigene Platzhalter und startet immer genau einmal: %F alle Pfade,
    ''' %U alle Adressen, %f und %N der Dateiname der ersten Datei, %e derselbe ohne Endung, %P und
    ''' %R ihr Ordner als Pfad und Adresse, %p der Name des Ordners, %% ein Prozentzeichen. %D (das
    ''' Geraet) und %X (das Fenster des Dateimanagers) gibt es hier nicht, sie bleiben leer;
    ''' andere Zeichen nach % bleiben stehen. Die Pfade werden nach Quote= (single, double,
    ''' backtick) eingefasst und sonst mit Rueckstrichen geschuetzt, mehrere trennt Separator=.</para>
    '''
    ''' <para>NICHT gestartet wird ein Starter ohne Exec (DBusActivatable allein) und einer, dessen
    ''' Zeile sich nicht zerlegen laesst (ein Anfuehrungszeichen ohne Gegenstueck); er meldet einen
    ''' leeren Befehl, und der Aufrufer behandelt ihn wie einen fehlgeschlagenen Start. Terminal=true
    ''' wird nicht nachgebildet: welches Terminal es waere, sagt die Datei nicht.</para>
    ''' </summary>
    Friend NotInheritable Class DesktopEntryLauncher

        Private Sub New()
        End Sub

        ''' <summary>Was aus einem Starter gelesen wird.</summary>
        Friend NotInheritable Class Entry
            Public Property Exec As String = ""
            Public Property Name As String = ""
            Public Property Icon As String = ""
            Public Property WorkingDirectory As String = ""
            Public Property FilePath As String = ""
            Public Property IsNemoAction As Boolean
            ''' <summary>Nur Nemo: wie Pfade eingefasst werden (single, double, backtick, sonst keine).</summary>
            Public Property Quote As String = ""
            ''' <summary>Nur Nemo: was zwischen mehreren Pfaden steht; leer heisst ein Leerzeichen.</summary>
            Public Property Separator As String = ""
        End Class

        ''' <summary>Ein Aufruf: Programm, Werte und Arbeitsordner (leer: der von FerrumPix).</summary>
        Friend NotInheritable Class LaunchCommand
            Public Property FileName As String = ""
            Public Property Arguments As New List(Of String)()
            Public Property WorkingDirectory As String = ""
        End Class

        ''' <summary>Ist der Eintrag im Programmfeld ein Starter? Nur eine vorhandene Datei mit der
        ''' Endung .desktop oder .nemo_action; eine Befehlszeile oder ein Programm sind es nie.</summary>
        Friend Shared Function IsLauncherFile(programField As String) As Boolean
            Dim path = If(programField, "").Trim()
            If path.Length = 0 Then Return False
            If Not (path.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase) OrElse
                    path.EndsWith(".nemo_action", StringComparison.OrdinalIgnoreCase)) Then Return False
            Try
                Return File.Exists(path)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Liest den Abschnitt [Desktop Entry] bzw. [Nemo Action]. Nothing, wenn die Datei
        ''' sich nicht lesen laesst oder den Abschnitt nicht hat.</summary>
        Friend Shared Function Read(path As String) As Entry
            Dim lines As String()
            Try
                lines = File.ReadAllLines(path)
            Catch
                Return Nothing
            End Try
            Return Parse(lines, path)
        End Function

        ''' <summary>Der Kern von <see cref="Read"/> ohne Plattenzugriff: Zeilen der Datei und ihr Pfad.</summary>
        Friend Shared Function Parse(lines As IEnumerable(Of String), path As String) As Entry
            Dim isNemo = If(path, "").EndsWith(".nemo_action", StringComparison.OrdinalIgnoreCase)
            Dim wanted = If(isNemo, "[Nemo Action]", "[Desktop Entry]")
            Dim inSection = False
            Dim found = False
            Dim values As New Dictionary(Of String, String)(StringComparer.Ordinal)
            For Each raw In If(lines, Enumerable.Empty(Of String)())
                Dim line = If(raw, "").Trim()
                If line.Length = 0 OrElse line.StartsWith("#"c) Then Continue For
                If line.StartsWith("["c) Then
                    inSection = String.Equals(line, wanted, StringComparison.Ordinal)
                    If inSection Then found = True
                    Continue For
                End If
                If Not inSection Then Continue For
                Dim eq = line.IndexOf("="c)
                If eq <= 0 Then Continue For
                Dim key = line.Substring(0, eq).Trim()
                ' Der erste Eintrag gilt; ein zweiter gleichen Namens ist in der Spezifikation ein Fehler.
                If Not values.ContainsKey(key) Then values(key) = line.Substring(eq + 1).Trim()
            Next
            If Not found Then Return Nothing
            Dim entry As New Entry With {.FilePath = If(path, ""), .IsNemoAction = isNemo}
            entry.Exec = UnescapeValue(ValueOr(values, "Exec"))
            entry.Name = UnescapeValue(LocalizedValue(values, "Name"))
            entry.Icon = UnescapeValue(ValueOr(values, "Icon"))
            entry.WorkingDirectory = UnescapeValue(ValueOr(values, "Path"))
            If isNemo Then
                entry.Quote = UnescapeValue(ValueOr(values, "Quote"))
                entry.Separator = UnescapeValue(ValueOr(values, "Separator"))
            End If
            Return entry
        End Function

        Private Shared Function ValueOr(values As Dictionary(Of String, String), key As String) As String
            Dim value As String = Nothing
            Return If(values.TryGetValue(key, value), value, "")
        End Function

        ''' <summary>Der Wert in der Sprache der Anwendung (Name[de], sonst Name[de_DE] gekuerzt
        ''' gesucht), sonst der ohne Sprache.</summary>
        Private Shared Function LocalizedValue(values As Dictionary(Of String, String), key As String) As String
            Dim culture = CultureInfo.CurrentUICulture
            For Each tag In {culture.Name.Replace("-"c, "_"c), culture.TwoLetterISOLanguageName}
                If String.IsNullOrEmpty(tag) Then Continue For
                Dim value As String = Nothing
                If values.TryGetValue(key & "[" & tag & "]", value) AndAlso value.Length > 0 Then Return value
            Next
            Return ValueOr(values, key)
        End Function

        ''' <summary>Die Zeichenfolgen der Schluesseldatei: \s, \n, \t, \r und \\. Alles andere
        ''' bleibt, auch der Rueckstrich vor einem anderen Zeichen; den braucht danach die Zerlegung
        ''' der Exec-Zeile.</summary>
        Friend Shared Function UnescapeValue(value As String) As String
            If String.IsNullOrEmpty(value) OrElse Not value.Contains("\"c) Then Return If(value, "")
            Dim sb As New StringBuilder(value.Length)
            Dim i = 0
            While i < value.Length
                Dim c = value(i)
                If c = "\"c AndAlso i + 1 < value.Length Then
                    Select Case value(i + 1)
                        Case "s"c : sb.Append(" "c) : i += 2 : Continue While
                        Case "n"c : sb.Append(ChrW(10)) : i += 2 : Continue While
                        Case "t"c : sb.Append(ChrW(9)) : i += 2 : Continue While
                        Case "r"c : sb.Append(ChrW(13)) : i += 2 : Continue While
                        Case "\"c : sb.Append("\"c) : i += 2 : Continue While
                    End Select
                End If
                sb.Append(c)
                i += 1
            End While
            Return sb.ToString()
        End Function

        ''' <summary>Zerlegt eine Befehlszeile nach den Regeln der Shell in Werte, ohne etwas
        ''' auszufuehren oder einzusetzen (keine Variablen, keine Muster). Nothing, wenn die Zeile
        ''' mitten in Anfuehrungszeichen oder nach einem Rueckstrich endet.
        '''
        ''' Ausserhalb von Anfuehrungszeichen trennen Leerzeichen, Tabulator und Zeilenumbruch; ein
        ''' Rueckstrich nimmt das naechste Zeichen woertlich (vor einem Zeilenumbruch faellt er samt
        ''' Umbruch weg); ein # am Zeilenanfang oder nach Leerzeichen oder Umbruch beginnt einen
        ''' Kommentar bis zum Zeilenende. In einfachen Anfuehrungszeichen gilt alles woertlich, in
        ''' doppelten nur nicht ein Rueckstrich vor ", \, `, $ oder Zeilenumbruch. '' ergibt einen
        ''' leeren Wert.</summary>
        Friend Shared Function SplitShellWords(commandLine As String) As List(Of String)
            Dim result As New List(Of String)()
            If String.IsNullOrEmpty(commandLine) Then Return result
            Dim current As New StringBuilder()
            Dim inToken = False
            Dim i = 0
            While i < commandLine.Length
                Dim c = commandLine(i)
                Select Case c
                    Case " "c, ChrW(9), ChrW(10)
                        If inToken Then
                            result.Add(current.ToString())
                            current.Clear()
                            inToken = False
                        End If
                        i += 1
                    Case "\"c
                        If i + 1 >= commandLine.Length Then Return Nothing
                        If commandLine(i + 1) <> ChrW(10) Then
                            current.Append(commandLine(i + 1))
                            inToken = True
                        End If
                        i += 2
                    Case "'"c
                        Dim close = commandLine.IndexOf("'"c, i + 1)
                        If close < 0 Then Return Nothing
                        current.Append(commandLine, i + 1, close - i - 1)
                        inToken = True
                        i = close + 1
                    Case """"c
                        inToken = True
                        i += 1
                        Dim closed = False
                        While i < commandLine.Length
                            Dim d = commandLine(i)
                            If d = """"c Then
                                closed = True
                                i += 1
                                Exit While
                            End If
                            If d = "\"c AndAlso i + 1 < commandLine.Length AndAlso
                               ("""\`$" & ChrW(10)).IndexOf(commandLine(i + 1)) >= 0 Then
                                current.Append(commandLine(i + 1))
                                i += 2
                                Continue While
                            End If
                            current.Append(d)
                            i += 1
                        End While
                        If Not closed Then Return Nothing
                    Case "#"c
                        ' Ein Kommentar nur nach Zeilenanfang, Leerzeichen oder Umbruch; mitten im Wort
                        ' ist # ein Zeichen.
                        If i = 0 OrElse commandLine(i - 1) = " "c OrElse commandLine(i - 1) = ChrW(10) Then
                            Dim lineEnd = commandLine.IndexOf(ChrW(10), i)
                            ' Der Umbruch gehoert zum Kommentar und trennt hier nicht.
                            i = If(lineEnd < 0, commandLine.Length, lineEnd + 1)
                        Else
                            current.Append(c)
                            inToken = True
                            i += 1
                        End If
                    Case Else
                        current.Append(c)
                        inToken = True
                        i += 1
                End Select
            End While
            If inToken Then result.Add(current.ToString())
            Return result
        End Function

        ''' <summary>Ein Wert in einfachen Anfuehrungszeichen, ein ' darin als '\''. So bleibt er
        ''' beim Zerlegen genau ein Wert, was immer er enthaelt.</summary>
        Friend Shared Function ShellQuote(value As String) As String
            Return "'" & If(value, "").Replace("'", "'\''") & "'"
        End Function

        ''' <summary>Die Aufrufe fuer die Dateien: einer, oder mehrere, wenn die Platzhalter der Zeile
        ''' nicht alle Dateien aufnehmen (siehe die Klasse). Leer, wenn der Starter keine Exec-Zeile
        ''' hat oder sie sich nicht zerlegen laesst.</summary>
        Friend Shared Function BuildCommands(entry As Entry, files As IList(Of String)) As List(Of LaunchCommand)
            Dim result As New List(Of LaunchCommand)()
            If entry Is Nothing Then Return result
            Dim exec = If(entry.Exec, "").Trim()
            ' Nemo schreibt ein Skript neben der Aktion als <skript.sh %F>; ohne Pfad liegt es im
            ' Ordner der Aktion.
            Dim relativeFolder = ""
            If entry.IsNemoAction AndAlso exec.StartsWith("<"c) AndAlso exec.EndsWith(">"c) Then
                exec = exec.Substring(1, exec.Length - 2).Trim()
                relativeFolder = If(IO.Path.GetDirectoryName(entry.FilePath), "")
            End If
            If exec.Length = 0 Then Return result

            Dim fileList = If(files, New List(Of String)())
            Dim lines = If(entry.IsNemoAction,
                           New List(Of String) From {ExpandNemoAction(exec, fileList, entry)},
                           ExpandDesktopEntry(exec, fileList, entry))
            Dim workingDirectory = If(Not String.IsNullOrWhiteSpace(entry.WorkingDirectory) AndAlso Directory.Exists(entry.WorkingDirectory),
                                      entry.WorkingDirectory, "")
            For Each line In lines
                Dim args = SplitShellWords(line)
                ' Eine Zeile, die sich nicht zerlegen laesst, startet gar nicht, auch nicht teilweise.
                If args Is Nothing Then Return New List(Of LaunchCommand)()
                If args.Count = 0 Then Continue For
                If relativeFolder.Length > 0 AndAlso Not IO.Path.IsPathRooted(args(0)) Then
                    args(0) = IO.Path.Combine(relativeFolder, args(0))
                End If
                result.Add(New LaunchCommand With {.FileName = args(0), .Arguments = args.Skip(1).ToList(), .WorkingDirectory = workingDirectory})
            Next
            Return result
        End Function

        ''' <summary>Die Zeilen einer .desktop-Datei mit eingesetzten Platzhaltern, eine je Start.
        ''' Jede Runde nimmt, was die Platzhalter von den uebrigen Dateien verbrauchen; was bleibt,
        ''' geht in die naechste Runde. Verbraucht die Zeile gar nichts, haengen alle Dateien hinten
        ''' an (die Arbeitsflaechen starten hier je Datei einmal, "Oeffnen mit" gibt eine Auswahl in
        ''' einem Aufruf weiter, wie ohne Starter).</summary>
        Private Shared Function ExpandDesktopEntry(exec As String, files As IList(Of String), entry As Entry) As List(Of String)
            Dim lines As New List(Of String)()
            Dim remaining As New Queue(Of String)(files)
            Do
                Dim before = remaining.Count
                Dim sb As New StringBuilder(exec.Length + 64)
                Dim i = 0
                While i < exec.Length
                    If exec(i) = "%"c AndAlso i + 1 < exec.Length Then
                        AppendFieldCode(sb, exec(i + 1), remaining, entry)
                        i += 2
                    Else
                        sb.Append(exec(i))
                        i += 1
                    End If
                End While
                If remaining.Count = before AndAlso remaining.Count > 0 Then
                    sb.Append(" "c)
                    AppendFieldCode(sb, "F"c, remaining, entry)
                End If
                lines.Add(sb.ToString())
            Loop While remaining.Count > 0
            Return lines
        End Function

        ''' <summary>Setzt einen Platzhalter einer .desktop-Zeile ein. Der Wert wird so gequotet, wie
        ''' es die Stelle verlangt, an der er steht (siehe <see cref="AppendQuotedValue"/>).</summary>
        Private Shared Sub AppendFieldCode(sb As StringBuilder, code As Char, remaining As Queue(Of String), entry As Entry)
            Dim quoting = ShellQuotingAtEnd(sb.ToString())
            Select Case code
                Case "f"c
                    If remaining.Count > 0 Then AppendQuotedValue(sb, remaining.Dequeue(), quoting)
                Case "u"c
                    If remaining.Count > 0 Then AppendQuotedValue(sb, FileUri(remaining.Dequeue()), quoting)
                Case "F"c, "U"c
                    While remaining.Count > 0
                        Dim file = remaining.Dequeue()
                        AppendQuotedValue(sb, If(code = "U"c, FileUri(file), file), quoting)
                        If remaining.Count > 0 Then sb.Append(" "c)
                    End While
                Case "i"c
                    If Not String.IsNullOrWhiteSpace(entry.Icon) Then
                        sb.Append("--icon ")
                        AppendQuotedValue(sb, entry.Icon, quoting)
                    End If
                Case "c"c
                    If entry.Name.Length > 0 Then AppendQuotedValue(sb, entry.Name, quoting)
                Case "k"c
                    If entry.FilePath.Length > 0 Then AppendQuotedValue(sb, entry.FilePath, quoting)
                Case "%"c
                    sb.Append("%"c)
                Case Else
                    ' Veraltete und unbekannte Codes fallen weg.
            End Select
        End Sub

        ''' <summary>In welcher Einfassung die Zerlegung am Ende des Texts steht: ChrW(0) keine,
        ''' ' oder " in Anfuehrungszeichen, \ direkt nach einem Rueckstrich, # in einem Kommentar.
        ''' Dieselben Regeln wie <see cref="SplitShellWords"/>.</summary>
        Private Shared Function ShellQuotingAtEnd(text As String) As Char
            Dim quoting = ChrW(0)
            Dim escaped = False
            For p = 0 To text.Length - 1
                Dim c = text(p)
                If quoting = "\"c Then
                    quoting = ChrW(0)
                ElseIf quoting = "#"c Then
                    If c = ChrW(10) Then quoting = ChrW(0)
                ElseIf quoting <> ChrW(0) Then
                    If c = quoting AndAlso Not (quoting = """"c AndAlso escaped) Then quoting = ChrW(0)
                ElseIf c = "'"c OrElse c = """"c OrElse c = "\"c Then
                    quoting = c
                ElseIf c = "#"c AndAlso (p = 0 OrElse text(p - 1) = " "c OrElse text(p - 1) = ChrW(10)) Then
                    quoting = "#"c
                End If
                ' Rueckstriche paarweise zaehlen: nur ein ungerader schuetzt ein folgendes ".
                escaped = If(c = "\"c, Not escaped, False)
            Next
            Return quoting
        End Function

        ''' <summary>Haengt einen Wert an, so dass er an dieser Stelle der Zeile die Zerlegung nicht
        ''' veraendert, welche Zeichen er auch enthaelt. In einfachen Anfuehrungszeichen der Wert
        ''' selbst (ein ' darin schliesst, setzt \' und oeffnet wieder); in doppelten der gequotete
        ''' Wert mit Rueckstrichen davor, damit etwa sh -c "programm %f" ihn als ein Wort bekommt;
        ''' sonst gequotet. Die Spezifikation laesst Platzhalter in Anfuehrungszeichen offen; so
        ''' halten es die Arbeitsflaechen.</summary>
        Private Shared Sub AppendQuotedValue(sb As StringBuilder, value As String, quoting As Char)
            Select Case quoting
                Case "#"c
                    ' Der Kommentar reicht bis zum naechsten Umbruch; der Wert darf keinen mitbringen.
                    sb.Append(ShellQuote(value).Replace(ChrW(10), ""))
                Case "'"c
                    sb.Append(value.Replace("'", "'\''"))
                Case """"c
                    For Each c In ShellQuote(value)
                        If c = """"c OrElse c = "\"c OrElse c = "$"c OrElse c = "`"c Then sb.Append("\"c)
                        sb.Append(c)
                    Next
                Case "\"c
                    ' Der Rueckstrich wuerde das oeffnende Anfuehrungszeichen schuetzen; mit einem
                    ' Umbruch dahinter faellt er weg.
                    sb.Append(ChrW(10))
                    sb.Append(ShellQuote(value))
                Case Else
                    sb.Append(ShellQuote(value))
            End Select
        End Sub

        ''' <summary>Die Zeile einer Nemo-Aktion mit eingesetzten Platzhaltern (siehe die Klasse).
        ''' Der Ordner ist der der ersten Datei. Ohne Platzhalter fuer Dateien haengen die Pfade
        ''' hinten an, wie sonst bei "Oeffnen mit".</summary>
        Private Shared Function ExpandNemoAction(exec As String, files As IList(Of String), entry As Entry) As String
            Dim first = If(files.Count > 0, files(0), "")
            Dim folder = If(first.Length > 0, If(IO.Path.GetDirectoryName(first), ""), "")
            Dim quote = NemoQuoteCharacter(entry.Quote)
            Dim separator = If(String.IsNullOrEmpty(entry.Separator), " ", entry.Separator)
            Dim quoted = Function(text As String) quote & text & quote

            Dim sb As New StringBuilder(exec.Length + 64)
            Dim placedFiles = False
            Dim i = 0
            While i < exec.Length
                If exec(i) = "%"c AndAlso i + 1 < exec.Length AndAlso "FUfNePRpDX%".IndexOf(exec(i + 1)) >= 0 Then
                    Dim code = exec(i + 1)
                    i += 2
                    Select Case code
                        Case "F"c
                            sb.Append(String.Join(separator, files.Select(Function(f) quoted(NemoEscape(f, entry.Quote)))))
                            placedFiles = True
                        Case "U"c
                            sb.Append(String.Join(separator, files.Select(Function(f) quoted(FileUri(f)))))
                            placedFiles = True
                        Case "f"c, "N"c
                            sb.Append(If(first.Length > 0, IO.Path.GetFileName(first), ""))
                            placedFiles = True
                        Case "e"c
                            sb.Append(If(first.Length > 0, IO.Path.GetFileNameWithoutExtension(first), ""))
                            placedFiles = True
                        Case "P"c
                            If folder.Length > 0 Then sb.Append(quoted(NemoEscape(folder, entry.Quote)))
                        Case "R"c
                            If folder.Length > 0 Then sb.Append(quoted(FileUri(folder)))
                        Case "p"c
                            If folder.Length > 0 Then sb.Append(quoted(IO.Path.GetFileName(folder)))
                        Case "%"c
                            sb.Append("%"c)
                        Case Else
                            ' %D (Geraet) und %X (Fenster des Dateimanagers) gibt es hier nicht.
                    End Select
                    Continue While
                End If
                sb.Append(exec(i))
                i += 1
            End While
            If Not placedFiles AndAlso files.Count > 0 Then
                sb.Append(" "c)
                sb.Append(String.Join(separator, files.Select(Function(f) quoted(NemoEscape(f, entry.Quote)))))
            End If
            Return sb.ToString()
        End Function

        ''' <summary>Das Zeichen, mit dem eine Nemo-Aktion Pfade einfasst (Quote=), sonst leer.</summary>
        Private Shared Function NemoQuoteCharacter(quoteType As String) As String
            Select Case If(quoteType, "")
                Case "single" : Return "'"
                Case "double" : Return """"
                Case "backtick" : Return "`"
                Case Else : Return ""
            End Select
        End Function

        ''' <summary>Ein Pfad fuer eine Nemo-Aktion, geschuetzt fuer ihre Einfassung: in einfachen
        ''' Anfuehrungszeichen ' als '\'', in doppelten " und \ mit Rueckstrich, sonst Leerzeichen,
        ''' Tabulator, Anfuehrungszeichen, \ und # mit Rueckstrich und ein Umbruch in '...'.</summary>
        Private Shared Function NemoEscape(path As String, quoteType As String) As String
            Select Case If(quoteType, "")
                Case "single"
                    Return path.Replace("'", "'\''")
                Case "double"
                    Return path.Replace("\", "\\").Replace("""", "\""")
            End Select
            Dim sb As New StringBuilder(path.Length + 8)
            For Each c In path
                Select Case c
                    Case ChrW(10)
                        sb.Append("'"c).Append(c).Append("'"c)
                    Case " "c, ChrW(9), "'"c, """"c, "\"c, "#"c
                        sb.Append("\"c).Append(c)
                    Case Else
                        sb.Append(c)
                End Select
            Next
            Return sb.ToString()
        End Function

        ''' <summary>Eine Datei als file-Adresse, wie %u und %U sie verlangen.</summary>
        Friend Shared Function FileUri(path As String) As String
            Try
                Return New Uri(IO.Path.GetFullPath(path)).AbsoluteUri
            Catch
                Return path
            End Try
        End Function

        ''' <summary>Die Befehlszeile des Starters ohne Platzhalter, fuer Fragen an das Programm selbst
        ''' (etwa, ob es ein Snap ist). Leer, wenn der Starter keine Exec-Zeile hat.</summary>
        Friend Shared Function CommandLineOf(path As String) As String
            Dim commands = BuildCommands(Read(path), New List(Of String)())
            If commands.Count = 0 Then Return ""
            Dim first = commands(0)
            Return String.Join(" ", {first.FileName}.Concat(first.Arguments).Select(Function(a) If(a.Contains(" "c), """" & a & """", a)))
        End Function

    End Class

End Namespace
