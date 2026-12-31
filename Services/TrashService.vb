Imports System.Diagnostics
Imports System.IO
Imports System.Runtime.InteropServices

Namespace Services

    ''' <summary>Verschiebt Dateien/Ordner in den Papierkorb des Betriebssystems statt sie dauerhaft zu
    ''' löschen. Linux: <c>gio trash</c> (glib, auf Desktop-Systemen vorhanden). macOS: Finder-Papierkorb
    ''' über AppleScript. Windows: Papierkorb der Shell (SHFileOperation). Liefert False, wenn kein
    ''' Papierkorb verfügbar ist oder die Verschiebung scheitert. Still dauerhaft gelöscht wird nie:
    ''' der Aufrufer zeigt den Grund und fragt, ob er stattdessen endgültig löschen soll; unter
    ''' Windows fragt bei einem Laufwerk ohne Papierkorb schon das System.</summary>
    Public NotInheritable Class TrashService
        Private Sub New()
        End Sub

        Public Shared Function MoveToTrash(path As String) As Boolean
            Dim reason As String = Nothing
            Return MoveToTrash(path, reason)
        End Function

        ''' <summary>Wie oben, nennt bei einem Fehlschlag aber den Grund, den das System angibt
        ''' (die Fehlerausgabe von <c>gio</c> oder <c>osascript</c>, unter Windows der Fehlerwert).
        ''' Leer, wenn das System nichts sagt. Der Wortlaut kommt vom System und steht deshalb in
        ''' dessen Sprache, nicht in der der Anwendung.</summary>
        Public Shared Function MoveToTrash(path As String, ByRef reason As String) As Boolean
            CatalogFileBatch.SettleUnder(path)
            If Not MoveToTrashCore(path, reason) Then Return False
            ' Geloescht heisst auch: keine Freigabe per Link zeigt den Pfad mehr, auch nicht, wenn
            ' spaeter eine andere Datei dort liegt (ShareStore).
            ShareStore.ForgetPath(path)
            LibraryService.Instance.ForgetImportPath(path)
            Models.ImageItem.ForgetRetainedThumbnails(path)
            Return True
        End Function

        Private Shared Function MoveToTrashCore(path As String, ByRef reason As String) As Boolean
            reason = ""
            If String.IsNullOrEmpty(path) Then Return False
            If Not (File.Exists(path) OrElse Directory.Exists(path)) Then Return False
            Try
                If OperatingSystem.IsWindows() Then
                    Return MoveToTrashWindows(path, reason)
                ElseIf OperatingSystem.IsMacOS() Then
                    Return RunTrashTool(MacOsCommand(path), reason)
                Else
                    If RunTrashTool(GioCommand(path), reason) Then Return True
                    Return MoveToVolumeTrash(path, reason)
                End If
            Catch ex As Exception
                ' Auch ein fehlendes Programm (gio nicht installiert) landet hier und ist ein Grund.
                reason = If(ex.Message, "").Trim()
                If OperatingSystem.IsLinux() Then Return MoveToVolumeTrash(path, reason)
                Return False
            End Try
        End Function

        ''' <summary>Der Rueckfall unter Linux, wenn das Papierkorb-Programm ablehnt: der Papierkorb
        ''' des Laufwerks, von FerrumPix selbst bedient (siehe <see cref="VolumeTrash"/>). Gilt er
        ''' hier nicht oder scheitert er ebenfalls, bleibt der Grund des Systems stehen: der ist
        ''' es, den der Nutzer in seinem System wiederfindet.</summary>
        Private Shared Function MoveToVolumeTrash(path As String, ByRef reason As String) As Boolean
            Dim ownReason As String = Nothing
            If Not VolumeTrash.TryMove(path, ownReason) Then
                If Not String.IsNullOrEmpty(ownReason) Then
                    DiagnosticLogService.LogAlways("Trash.Volume", "own trash folder not usable: " & ownReason)
                End If
                Return False
            End If
            DiagnosticLogService.LogAlways("Trash.Volume", "system trash refused (" & reason & "), moved into the trash folder of the drive")
            reason = ""
            Return True
        End Function

        ''' <summary>Startet das Papierkorb-Programm und liest seine Fehlerausgabe. Beide Ströme
        ''' werden nebenher gelesen: ein voller Puffer hielte das Programm sonst an, und die Wartezeit
        ''' liefe ab, obwohl es längst fertig sein könnte.</summary>
        Private Shared Function RunTrashTool(psi As ProcessStartInfo, ByRef reason As String) As Boolean
            Using proc = Process.Start(psi)
                If proc Is Nothing Then Return False
                Dim errorText = proc.StandardError.ReadToEndAsync()
                Dim outputText = proc.StandardOutput.ReadToEndAsync()
                If Not proc.WaitForExit(15000) Then
                    Try : proc.Kill(True) : Catch : End Try
                    Return False
                End If
                If proc.ExitCode = 0 Then Return True
                Dim text = ""
                Try
                    If errorText.Wait(2000) Then text = errorText.Result
                    If String.IsNullOrWhiteSpace(text) AndAlso outputText.Wait(2000) Then text = outputText.Result
                Catch
                End Try
                reason = ReasonFromOutput(text)
                Return False
            End Using
        End Function

        ''' <summary>Der Grund aus der Fehlerausgabe: die letzte nicht leere Zeile, ohne den
        ''' Programmnamen und ohne die Adresse der Datei davor. <c>gio</c> schreibt
        ''' <c>gio: file:///pfad/bild.jpg: Grund</c>; der Dateiname steht in der Meldung der
        ''' Anwendung schon daneben.</summary>
        Friend Shared Function ReasonFromOutput(output As String) As String
            If String.IsNullOrWhiteSpace(output) Then Return ""
            Dim line = output.Split({vbCr, vbLf}, StringSplitOptions.RemoveEmptyEntries).
                Select(Function(l) l.Trim()).
                LastOrDefault(Function(l) l.Length > 0)
            If String.IsNullOrEmpty(line) Then Return ""
            If line.StartsWith("gio: ", StringComparison.Ordinal) Then line = line.Substring(5).TrimStart()
            If line.StartsWith("file://", StringComparison.Ordinal) Then
                Dim cut = line.IndexOf(": ", StringComparison.Ordinal)
                If cut >= 0 AndAlso cut + 2 < line.Length Then line = line.Substring(cut + 2).Trim()
            End If
            Return line
        End Function

        Private Const FileOperationDelete As UInteger = 3UI            ' FO_DELETE
        Private Const FlagSilent As UShort = &H4US                     ' FOF_SILENT: keine Fortschrittsanzeige
        Private Const FlagNoConfirmation As UShort = &H10US            ' FOF_NOCONFIRMATION
        Private Const FlagAllowUndo As UShort = &H40US                 ' FOF_ALLOWUNDO: in den Papierkorb
        Private Const FlagNoConnectedElements As UShort = &H2000US     ' FOF_NO_CONNECTED_ELEMENTS
        Private Const FlagWarnBeforePermanentDelete As UShort = &H4000US ' FOF_WANTNUKEWARNING

        ''' <summary>ERROR_CANCELLED: jemand hat in der Rückfrage der Shell abgebrochen.</summary>
        Private Const ErrorCancelled As Integer = 1223

        ''' <summary>Die Schalter für den Papierkorb unter Windows. FOF_ALLOWUNDO heißt nur "wenn
        ''' möglich": auf einem Laufwerk ohne Papierkorb (Netzlaufwerk, viele Wechselmedien) oder
        ''' bei einer zu großen Datei löscht Windows endgültig, und FOF_NOCONFIRMATION beantwortet
        ''' die Warnung davor mit Ja. FOF_WANTNUKEWARNING nimmt genau diese Warnung davon aus, und
        ''' deshalb darf der Schalter hier nie fehlen.</summary>
        Friend Const RecycleFlags As UShort = FlagSilent Or FlagNoConfirmation Or FlagAllowUndo Or
                                              FlagNoConnectedElements Or FlagWarnBeforePermanentDelete

        ' SHFILEOPSTRUCTW. Die übliche Ausrichtung stimmt für 64 Bit; unter 32 Bit wäre sie gepackt,
        ' dafür wird die Anwendung nicht gebaut.
        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)>
        Private Structure ShellFileOperation
            Public Owner As IntPtr
            Public Operation As UInteger
            <MarshalAs(UnmanagedType.LPWStr)> Public FromPaths As String
            <MarshalAs(UnmanagedType.LPWStr)> Public ToPaths As String
            Public Flags As UShort
            Public AnyAborted As Integer
            Public NameMappings As IntPtr
            <MarshalAs(UnmanagedType.LPWStr)> Public ProgressTitle As String
        End Structure

        <DllImport("shell32.dll", EntryPoint:="SHFileOperationW", CharSet:=CharSet.Unicode, ExactSpelling:=True)>
        Private Shared Function SHFileOperation(ByRef operation As ShellFileOperation) As Integer
        End Function

        <DllImport("user32.dll", ExactSpelling:=True)>
        Private Shared Function GetActiveWindow() As IntPtr
        End Function

        ''' <summary>Der Papierkorb unter Windows. Kann das Laufwerk keinen bieten, fragt Windows
        ''' selbst, ob endgültig gelöscht werden soll; ein Nein liefert False. Erfolg heißt hier
        ''' immer: der Pfad ist weg.</summary>
        Private Shared Function MoveToTrashWindows(path As String, ByRef reason As String) As Boolean
            ' Die Liste der Pfade endet mit zwei Nullzeichen: eines steht hier, das andere setzt die
            ' Übergabe. Ein Trenner am Ende eines Ordners gehört nicht hinein.
            Dim fullPath = IO.Path.TrimEndingDirectorySeparator(IO.Path.GetFullPath(path))
            Dim operation As New ShellFileOperation With {
                .Owner = GetActiveWindow(),
                .Operation = FileOperationDelete,
                .FromPaths = fullPath & vbNullChar,
                .Flags = RecycleFlags
            }
            Dim result = SHFileOperation(operation)
            If result = ErrorCancelled Then Return False
            If result <> 0 Then
                reason = ShellErrorText(result)
                Return False
            End If
            If operation.AnyAborted <> 0 Then Return False
            Return Not (File.Exists(fullPath) OrElse Directory.Exists(fullPath))
        End Function

        ''' <summary>Der Grund zu einem Fehlerwert der Shell. Die Werte 0x71 bis 0x88 und ab 0x402
        ''' sind ihre eigenen und bedeuten nicht, was die Fehlertabelle des Systems dazu sagt; dort
        ''' steht nur die Nummer.</summary>
        Friend Shared Function ShellErrorText(code As Integer) As String
            If (code >= &H71 AndAlso code <= &H88) OrElse code >= &H402 OrElse code < 0 Then Return "0x" & code.ToString("X")
            Return New System.ComponentModel.Win32Exception(code).Message
        End Function

        Private Shared Function GioCommand(path As String) As ProcessStartInfo
            Dim psi As New ProcessStartInfo("gio") With {
                .UseShellExecute = False,
                .RedirectStandardOutput = True,
                .RedirectStandardError = True,
                .CreateNoWindow = True
            }
            psi.ArgumentList.Add("trash")
            psi.ArgumentList.Add("--")
            psi.ArgumentList.Add(path)
            Return psi
        End Function

        ''' <summary>Ueber den Finder, weil dort "Zuruecklegen" im Papierkorb zuverlaessig angeboten wird. Der Pfad
        ''' wird VOR dem Aufruf an den Finder zur Dateiangabe: innerhalb fragt AppleScript den Finder nach
        ''' einem Objekt "POSIX file ...", das er nicht kennt (Fehler -1728).</summary>
        Private Shared Function MacOsCommand(path As String) As ProcessStartInfo
            Dim psi As New ProcessStartInfo("osascript") With {
                .UseShellExecute = False,
                .RedirectStandardOutput = True,
                .RedirectStandardError = True,
                .CreateNoWindow = True
            }
            psi.ArgumentList.Add("-e")
            psi.ArgumentList.Add("on run argv")
            psi.ArgumentList.Add("-e")
            psi.ArgumentList.Add("set targetFile to POSIX file (item 1 of argv)")
            psi.ArgumentList.Add("-e")
            psi.ArgumentList.Add("tell application ""Finder"" to delete targetFile")
            psi.ArgumentList.Add("-e")
            psi.ArgumentList.Add("end run")
            psi.ArgumentList.Add(path)
            Return psi
        End Function
    End Class

End Namespace
