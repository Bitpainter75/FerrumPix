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
    ''' ihnen. Hier wird die Zeile gelesen und nach der Desktop Entry Specification (Abschnitt "The
    ''' Exec key") in Programm und Werte zerlegt, mit den Dateien an der Stelle der Platzhalter.
    '''
    ''' <para>PLATZHALTER. %F setzt alle Dateien als eigene Werte ein, %U alle als file-Adressen. %f
    ''' und %u stehen fuer EINE Datei: bei mehreren startet das Programm je Datei einmal, so verlangt
    ''' es die Spezifikation, und ein Programm mit %f nimmt oft nur eine. %k wird der Pfad des
    ''' Starters, %c sein Name, %i das Symbol mit "--icon" davor, %% ein Prozentzeichen. Die
    ''' veralteten (%d %D %n %N %v %m) und die eigenen Nemos (%P %p %e und weitere) fallen weg. Steht
    ''' gar kein Platzhalter fuer Dateien in der Zeile, werden die Dateien angehaengt, wie es
    ''' "Oeffnen mit" auch sonst tut.</para>
    '''
    ''' <para>NICHT gestartet wird ein Starter ohne Exec (DBusActivatable allein); er meldet einen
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

        ''' <summary>Zerlegt eine Exec-Zeile in Werte. Leerzeichen trennen; doppelte
        ''' Anfuehrungszeichen fassen zusammen, darin steht vor ", `, $ und \ ein Rueckstrich.
        ''' Einfache Anfuehrungszeichen haben keine Sonderbedeutung (Spezifikation).</summary>
        Friend Shared Function SplitExec(exec As String) As List(Of String)
            Dim result As New List(Of String)()
            If String.IsNullOrWhiteSpace(exec) Then Return result
            Dim current As New StringBuilder()
            Dim inToken = False
            Dim inQuote = False
            Dim i = 0
            While i < exec.Length
                Dim c = exec(i)
                If inQuote Then
                    If c = "\"c AndAlso i + 1 < exec.Length AndAlso """`$\".IndexOf(exec(i + 1)) >= 0 Then
                        current.Append(exec(i + 1))
                        i += 2
                        Continue While
                    End If
                    If c = """"c Then
                        inQuote = False
                    Else
                        current.Append(c)
                    End If
                ElseIf c = """"c Then
                    inQuote = True
                    inToken = True
                ElseIf c = " "c OrElse c = ChrW(9) Then
                    If inToken Then
                        result.Add(current.ToString())
                        current.Clear()
                        inToken = False
                    End If
                Else
                    current.Append(c)
                    inToken = True
                End If
                i += 1
            End While
            If inToken Then result.Add(current.ToString())
            Return result
        End Function

        ''' <summary>Die Aufrufe fuer die Dateien: einer, oder bei %f und %u einer je Datei. Leer, wenn
        ''' der Starter keine Exec-Zeile hat.</summary>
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
            Dim tokens = SplitExec(exec)
            If tokens.Count = 0 Then Return result
            If relativeFolder.Length > 0 AndAlso Not IO.Path.IsPathRooted(tokens(0)) Then
                tokens(0) = IO.Path.Combine(relativeFolder, tokens(0))
            End If

            Dim fileList = If(files, New List(Of String)())
            Dim perFile = tokens.Any(Function(t) t.Contains("%f") OrElse t.Contains("%u"))
            Dim anyFileCode = perFile OrElse tokens.Any(Function(t) t = "%F" OrElse t = "%U")
            Dim groups As IEnumerable(Of IList(Of String))
            If perFile AndAlso fileList.Count > 1 Then
                groups = fileList.Select(Function(f) CType(New List(Of String) From {f}, IList(Of String)))
            Else
                groups = {fileList}
            End If
            Dim workingDirectory = If(Not String.IsNullOrWhiteSpace(entry.WorkingDirectory) AndAlso Directory.Exists(entry.WorkingDirectory),
                                      entry.WorkingDirectory, "")
            For Each group In groups
                Dim args = ExpandFieldCodes(tokens, group, entry)
                If args.Count = 0 Then Continue For
                If Not anyFileCode Then args.AddRange(group)
                result.Add(New LaunchCommand With {.FileName = args(0), .Arguments = args.Skip(1).ToList(), .WorkingDirectory = workingDirectory})
            Next
            Return result
        End Function

        ''' <summary>Setzt die Platzhalter einer Zeile fuer die Dateien einer Gruppe ein.</summary>
        Private Shared Function ExpandFieldCodes(tokens As IList(Of String), files As IList(Of String), entry As Entry) As List(Of String)
            Dim result As New List(Of String)()
            For Each token In tokens
                Select Case token
                    Case "%F"
                        result.AddRange(files)
                        Continue For
                    Case "%U"
                        result.AddRange(files.Select(AddressOf FileUri))
                        Continue For
                    Case "%i"
                        If Not String.IsNullOrWhiteSpace(entry.Icon) Then
                            result.Add("--icon")
                            result.Add(entry.Icon)
                        End If
                        Continue For
                End Select
                Dim expanded = ExpandInline(token, files, entry)
                ' Ein Wert, der nur aus einem weggefallenen Platzhalter bestand, faellt mit weg.
                If expanded.Length > 0 OrElse token.Length = 0 Then result.Add(expanded)
            Next
            Return result
        End Function

        ''' <summary>Platzhalter innerhalb eines Werts. %f und %u nehmen die erste (und bei ihnen
        ''' einzige) Datei der Gruppe.</summary>
        Private Shared Function ExpandInline(token As String, files As IList(Of String), entry As Entry) As String
            If Not token.Contains("%"c) Then Return token
            Dim first = If(files.Count > 0, files(0), "")
            Dim sb As New StringBuilder(token.Length)
            Dim i = 0
            While i < token.Length
                Dim c = token(i)
                If c = "%"c AndAlso i + 1 < token.Length Then
                    Dim code = token(i + 1)
                    i += 2
                    Select Case code
                        Case "%"c : sb.Append("%"c)
                        Case "f"c : sb.Append(first)
                        Case "u"c : If first.Length > 0 Then sb.Append(FileUri(first))
                        Case "F"c : sb.Append(String.Join(" ", files))
                        Case "U"c : sb.Append(String.Join(" ", files.Select(AddressOf FileUri)))
                        Case "c"c : sb.Append(entry.Name)
                        Case "k"c : sb.Append(entry.FilePath)
                        Case Else
                            ' Veraltete und unbekannte Codes fallen weg.
                    End Select
                    Continue While
                End If
                sb.Append(c)
                i += 1
            End While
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
