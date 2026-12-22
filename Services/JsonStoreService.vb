Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports System.Text.RegularExpressions

Namespace Services

    ''' <summary>
    ''' Die Handgriffe, die eine JSON-Ablage mit Nutzerdaten braucht, an EINER Stelle.
    '''
    ''' Warum das ueberhaupt eigene Routinen sind: Favoriten und Suchlisten haben frueher mit
    ''' File.WriteAllText direkt in die Zieldatei geschrieben und jeden Fehler mit einem leeren
    ''' Catch geschluckt. Das Lesen fing Parserfehler ebenso ab und lieferte eine LEERE Liste.
    ''' Weil Aendern aus Lesen und Zurueckschreiben besteht, ersetzte der naechste gesetzte
    ''' Favorit den gesamten Bestand durch eine Datei mit genau diesem einen Eintrag - ohne
    ''' jede Meldung. Favoriten und Suchlisten sind Handarbeit und nicht wiederherstellbar.
    '''
    ''' AppSettingsService haelt Zwischenspeicher und Fehlerbehandlung selbst, schreibt aber ueber
    ''' <see cref="WriteAtomicOrThrow"/> hier. So gibt es die Regel nur einmal.
    ''' </summary>
    Public NotInheritable Class JsonStoreService

        Private Sub New()
        End Sub

        ''' <summary>So lange wartet ein Schreiben hoechstens auf einen anderen Prozess. Kurz, weil auch
        ''' das Beenden hier durchgeht.</summary>
        Private Const CrossProcessLockTimeoutMs As Integer = 3000

        ''' <summary>Klammert "Datei lesen, eigene Aenderungen eintragen, zurueckschreiben" ueber alle
        ''' Prozesse, je Datei. Ist die Sperre nicht zu haben oder laeuft die Frist ab, kommt Nothing
        ''' (in einem Using erlaubt): dann wird ohne sie geschrieben, denn eine nicht gespeicherte
        ''' Einstellung waere der sichere Verlust, ein Zusammentreffen nur der moegliche.</summary>
        Friend Shared Function LockAcrossProcesses(targetFile As String, area As String) As IDisposable
            Dim mutex As Threading.Mutex = Nothing
            Try
                Dim name = "FerrumPix.JsonStore." &
                           Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(PathIdentity.Normalize(targetFile)))).Substring(0, 40)
                mutex = New Threading.Mutex(False, name)
                If Not mutex.WaitOne(CrossProcessLockTimeoutMs) Then
                    mutex.Dispose()
                    DiagnosticLogService.LogAlways(area & ".CrossProcessLock", "belegt, ohne Sperre geschrieben")
                    Return Nothing
                End If
            Catch ex As Threading.AbandonedMutexException
                ' Ein anderer Prozess endete, waehrend er sie hielt: sie gehoert jetzt uns, und die
                ' Datei ist dank des atomaren Schreibens trotzdem ganz.
            Catch ex As Exception
                mutex?.Dispose()
                DiagnosticLogService.LogException(area & ".CrossProcessLock", ex)
                Return Nothing
            End Try
            Return New HeldMutex(mutex, area)
        End Function

        Private NotInheritable Class HeldMutex
            Implements IDisposable

            Private _mutex As Threading.Mutex
            Private ReadOnly _area As String

            Public Sub New(mutex As Threading.Mutex, area As String)
                _mutex = mutex
                _area = area
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                Dim held = _mutex
                _mutex = Nothing
                If held Is Nothing Then Return
                Try
                    held.ReleaseMutex()
                Catch ex As Exception
                    DiagnosticLogService.LogException(_area & ".CrossProcessLock", ex)
                End Try
                held.Dispose()
            End Sub
        End Class

        ''' <summary>
        ''' Schreibt ueber eine Nachbardatei und benennt dann um. NIE direkt in die Zieldatei:
        ''' FileMode.Create kuerzt sie sofort auf 0 Byte, und bricht das Schreiben danach ab
        ''' (volle Platte, Absturz, Stromausfall), ist der alte Inhalt bereits verloren.
        '''
        ''' Liefert False, wenn nichts geschrieben wurde. Der Aufrufer darf das nicht
        ''' stillschweigend uebergehen.
        ''' </summary>
        ''' Der Parameter heisst bewusst NICHT "path": VB unterscheidet keine Gross- und
        ''' Kleinschreibung, "Path.GetDirectoryName" loeste dann auf den Parameter auf.
        ''' Mit <paramref name="privateFile"/> ist die Datei unter Linux und macOS nur fuer den eigenen
        ''' Benutzer lesbar (siehe <see cref="WriteAtomicOrThrow"/>).
        Public Shared Function WriteAtomic(targetFile As String, json As String, area As String,
                                           Optional privateFile As Boolean = False) As Boolean
            Try
                WriteAtomicOrThrow(targetFile, json, privateFile)
                Return True
            Catch ex As Exception
                ' Volle Platte, fehlende Rechte: frueher fiel das lautlos unter den Tisch und der
                ' Nutzer glaubte, seine Aenderung sei gespeichert.
                DiagnosticLogService.LogException(area & ".Save", ex)
                Return False
            End Try
        End Function

        ''' <summary>Dasselbe wie <see cref="WriteAtomic"/>, aber ein Fehler kommt als Ausnahme beim
        ''' Aufrufer an. Fuer AppSettingsService: es protokolliert selbst und haelt den Stand dann
        ''' vorgemerkt.
        '''
        ''' <para>NUR FUER DEN EIGENEN BENUTZER (<paramref name="privateFile"/>, unter Linux und
        ''' macOS): die Nachbardatei entsteht gleich mit 0600, bevor ein Byte darin steht, und das
        ''' Umbenennen gibt der Zieldatei genau diese Rechte. Ein fehlender Ordner entsteht mit 0700.
        ''' Fuer Einstellungen und Freigaben (Kennwort-Hashes, Geheimnisse, Tokens). NICHT fuer Dateien,
        ''' die der Nutzer selbst ablegt (Ausfuhr von LUT und Vorlage): die gehoeren ihm und sollen
        ''' bleiben, wie sein System sie anlegt.</para></summary>
        Public Shared Sub WriteAtomicOrThrow(targetFile As String, json As String, Optional privateFile As Boolean = False)
            Dim folder = Path.GetDirectoryName(targetFile)
            If Not String.IsNullOrEmpty(folder) Then
                If privateFile Then
                    PrivateFiles.CreateFolder(folder)
                Else
                    Directory.CreateDirectory(folder)
                End If
            End If

            ' Eine Nachbardatei JE SCHREIBVORGANG. Mit einer festen ".tmp" schrieben zwei
            ' Vorgaenge auf dieselbe Datei in dieselbe Nachbardatei: der eine scheiterte, oder der
            ' eine haengte die halbe Datei des anderen um. Das Muster des Namens kennt
            ' RemoveStaleTemps; wer es aendert, aendert es dort mit.
            Dim tempPath = targetFile & "." & Guid.NewGuid().ToString("N").Substring(0, 8) & ".tmp"
            Try
                Using fs = New FileStream(tempPath, PrivateFiles.CreateNewOptions(privateFile))
                    Using writer = New StreamWriter(fs, New UTF8Encoding(encoderShouldEmitUTF8Identifier:=False), 4096, leaveOpen:=True)
                        writer.Write(json)
                    End Using
                    ' Bis auf die Platte, bevor umbenannt wird: sonst kann nach einem Stromausfall
                    ' der neue Name gelten und der Inhalt fehlen, und die Datei ist leer.
                    fs.Flush(flushToDisk:=True)
                End Using
                File.Move(tempPath, targetFile, overwrite:=True)
            Catch
                Try
                    If File.Exists(tempPath) Then File.Delete(tempPath)
                Catch
                End Try
                Throw
            End Try
        End Sub

        ''' <summary>
        ''' Legt eine unlesbare Datei zur Seite, statt sie beim naechsten Speichern ueberschreiben
        ''' zu lassen. Das ist der wichtigste der Handgriffe: er unterbricht die Kette aus
        ''' leerem Lesen und Zurueckschreiben und macht den Bestand von Hand rettbar.
        '''
        ''' KEINE SICHERUNG ERSETZT EINE AELTERE: wer den ersten Vorfall nicht bemerkt hat, verloere
        ''' beim zweiten sonst den Bestand endgueltig. Die erste heisst "datei.corrupt", jede weitere
        ''' bekommt Datum und Uhrzeit dazu (<see cref="FreeBackupPath"/>).
        ''' </summary>
        ''' <returns>Der Ort der Sicherung, Nothing wenn nichts verschoben wurde.</returns>
        Public Shared Function BackupUnreadable(targetFile As String, area As String,
                                                Optional privateFile As Boolean = False) As String
            Try
                If Not File.Exists(targetFile) Then Return Nothing
                Dim backup = FreeBackupPath(targetFile)
                File.Move(targetFile, backup, overwrite:=False)
                If privateFile Then PrivateFiles.TightenFile(backup)
                DiagnosticLogService.LogAlways(area & ".Load",
                    "Datei war unlesbar und wurde nach " & Path.GetFileName(backup) & " gesichert")
                Return backup
            Catch ex As Exception
                DiagnosticLogService.LogException(area & ".Backup", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Legt eine KOPIE der Datei als Sicherung ab und laesst das Original stehen. Fuer
        ''' eine Datei, die gleich ersetzt wird, obwohl ihr Inhalt nicht vollstaendig gelesen werden
        ''' konnte: so bleibt der alte Stand von Hand rettbar. Wirft, wenn die Kopie nicht gelingt;
        ''' der Aufrufer darf das Original dann nicht ersetzen.</summary>
        ''' <returns>Der Ort der Sicherung, Nothing wenn es die Datei nicht gibt.</returns>
        Public Shared Function PreserveCopy(targetFile As String, area As String,
                                            Optional privateFile As Boolean = False) As String
            If Not File.Exists(targetFile) Then Return Nothing
            Dim backup = FreeBackupPath(targetFile)
            File.Copy(targetFile, backup, overwrite:=False)
            If privateFile Then PrivateFiles.TightenFile(backup)
            DiagnosticLogService.LogAlways(area & ".Backup",
                "Datei vor dem Ersetzen nach " & Path.GetFileName(backup) & " gesichert")
            Return backup
        End Function

        ''' <summary>Ein freier Name fuer eine Sicherung neben der Datei: "datei.corrupt", wenn es
        ''' den noch nicht gibt, sonst "datei.corrupt-JJJJMMTT-HHMMSS" und bei Gleichstand eine
        ''' laufende Nummer dahinter. Nie ein Name, unter dem schon etwas liegt.</summary>
        Friend Shared Function FreeBackupPath(targetFile As String) As String
            Dim first = targetFile & ".corrupt"
            If Not File.Exists(first) AndAlso Not Directory.Exists(first) Then Return first
            Dim stamped = first & "-" & DateTime.Now.ToString("yyyyMMdd-HHmmss", Globalization.CultureInfo.InvariantCulture)
            Dim candidate = stamped
            Dim number = 2
            While File.Exists(candidate) OrElse Directory.Exists(candidate)
                candidate = stamped & "-" & number.ToString(Globalization.CultureInfo.InvariantCulture)
                number += 1
            End While
            Return candidate
        End Function

        Private Shared ReadOnly _cleanedTargets As New HashSet(Of String)(PathIdentity.Comparer)
        Private Shared ReadOnly _cleanedTargetsLock As New Object()

        ''' <summary>
        ''' Raeumt liegengebliebene Nachbardateien von WriteAtomic weg: die mit dem Namensmuster
        ''' "ziel.json.xxxxxxxx.tmp" (acht Hexzeichen) und die feste "ziel.json.tmp" frueherer
        ''' Fassungen, beide nur neben DIESER Zieldatei und nur, wenn sie aelter als eine Stunde
        ''' sind. Ein Absturz zwischen Schreiben und Umbenennen laesst sie liegen, und weil der Name
        ''' je Vorgang zufaellig ist, ueberschreibt sie auch kein spaeterer Lauf mehr.
        '''
        ''' Die Stunde schuetzt einen Schreibvorgang, der gerade in einer zweiten Instanz laeuft.
        ''' Einmal je Zieldatei und Prozess: die Ablage wird beim Aendern immer wieder gelesen.
        '''
        ''' NUR HIER, im eigenen Einstellungsordner. Beiseitegelegte Fassungen in Fotoordnern
        ''' (".ferrumpix-old-") raeumt nichts automatisch: eine davon kann die einzige verbliebene
        ''' Kopie sein, und die Meldung des gescheiterten Vorgangs hat dem Nutzer genau diesen Ort
        ''' genannt.
        ''' </summary>
        Public Shared Sub RemoveStaleTemps(targetFile As String, area As String)
            If String.IsNullOrWhiteSpace(targetFile) Then Return
            SyncLock _cleanedTargetsLock
                If Not _cleanedTargets.Add(targetFile) Then Return
            End SyncLock
            Try
                Dim folder = Path.GetDirectoryName(targetFile)
                If String.IsNullOrEmpty(folder) OrElse Not Directory.Exists(folder) Then Return
                Dim name = Path.GetFileName(targetFile)
                Dim pattern = New Regex("^" & Regex.Escape(name) & "(\.[0-9a-f]{8})?\.tmp$",
                                        If(OperatingSystem.IsWindows(), RegexOptions.IgnoreCase, RegexOptions.None))
                Dim cutoff = DateTime.UtcNow.AddHours(-1)
                For Each candidate In Directory.EnumerateFiles(folder, name & "*.tmp")
                    If Not pattern.IsMatch(Path.GetFileName(candidate)) Then Continue For
                    Try
                        If File.GetLastWriteTimeUtc(candidate) > cutoff Then Continue For
                        File.Delete(candidate)
                        DiagnosticLogService.LogAlways(area & ".Load",
                            "Liegengebliebene Nachbardatei entfernt: " & Path.GetFileName(candidate))
                    Catch ex As Exception
                        DiagnosticLogService.LogException(area & ".RemoveStaleTemps", ex)
                    End Try
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException(area & ".RemoveStaleTemps", ex)
            End Try
        End Sub

    End Class

End Namespace
