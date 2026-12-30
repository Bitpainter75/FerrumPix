Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text

Namespace Services

    ''' <summary>
    ''' Sagt fuer einen Pfad, ob der Datentraeger, auf dem er liegt, gerade erreichbar ist.
    '''
    ''' WOZU: eine Datei, die fehlt, weil ihre Platte nicht eingehaengt ist, sieht fuer
    ''' <c>File.Exists</c> genauso aus wie eine geloeschte. Wer dann "Datenbank bereinigen" drueckt,
    ''' verliert Bewertungen, Stichwoerter und Personen eines ganzen Laufwerks. Mit dieser Auskunft
    ''' bleiben solche Eintraege stehen, bis der Nutzer ausdruecklich anders entscheidet.
    '''
    ''' WIE, je System:
    ''' <list type="bullet">
    ''' <item>Linux: Ein Pfad unter einem Einhaengeort fuer Wechseldatentraeger
    ''' (<c>/run/media/BENUTZER/NAME</c>, <c>/media/BENUTZER/NAME</c>, <c>/media/NAME</c>,
    ''' <c>/mnt/NAME</c>) oder unter einem Eintrag aus <c>/etc/fstab</c> verlangt, dass genau dieser
    ''' Ort in <c>/proc/self/mountinfo</c> steht. Ein leerer Ordner an der Stelle genuegt nicht:
    ''' unter <c>/mnt</c> bleibt er nach dem Aushaengen stehen. Eine Freigabe ueber GVFS
    ''' (<c>/run/user/UID/gvfs/NAME</c>) gilt als erreichbar, solange ihr Ordner da ist.</item>
    ''' <item>macOS: <c>/Volumes/NAME</c> muss da sein; der Ordner verschwindet beim Auswerfen.</item>
    ''' <item>Windows: das Laufwerk muss bereit sein, eine Freigabe (\\server\name) erreichbar.</item>
    ''' </list>
    ''' Alles andere (der Benutzerordner, die Systemplatte) gilt als erreichbar.
    '''
    ''' Die Liste der Einhaengeorte wird EINMAL je Auskunftsobjekt gelesen (<see cref="Snapshot"/>),
    ''' nicht je Pfad: ein Katalog hat Zehntausende Zeilen.
    ''' </summary>
    Public NotInheritable Class VolumePresence

        Private ReadOnly _mounted As HashSet(Of String)
        Private ReadOnly _fstabRoots As List(Of String)
        Private ReadOnly _verdicts As New Dictionary(Of String, String)(StringComparer.Ordinal)
        Private ReadOnly _storageMounts As List(Of String)
        ''' Je Ordner einer fehlenden Datei: "" oder der Ort, wegen dem ihr Fehlen nicht feststeht.
        Private ReadOnly _unprovenFolders As New Dictionary(Of String, String)(StringComparer.Ordinal)

        Private Sub New(mounted As HashSet(Of String), fstabRoots As List(Of String), Optional storageMounts As List(Of String) = Nothing)
            _mounted = mounted
            _fstabRoots = fstabRoots
            _storageMounts = If(storageMounts, New List(Of String)())
        End Sub

        ''' <summary>Linux: die eingehaengten Orte, an denen Fotos liegen koennen, ohne "/" und ohne die
        ''' Orte des Systems. Der Katalog merkt sie sich (LibraryService.RememberMounts), damit ein
        ''' Laufwerk auch dann als ausgehaengt erkannt wird, wenn sein Ort keiner der ueblichen ist.</summary>
        Public ReadOnly Property StorageMounts As IReadOnlyList(Of String)
            Get
                Return _storageMounts
            End Get
        End Property

        ''' <summary>Liest den Stand der Einhaengeorte jetzt.</summary>
        Public Shared Function Snapshot() As VolumePresence
            Dim mounted As New HashSet(Of String)(StringComparer.Ordinal)
            Dim fstab As New List(Of String)()
            Dim storage As New List(Of String)()
            If OperatingSystem.IsLinux() Then
                Try
                    For Each line In File.ReadLines("/proc/self/mountinfo")
                        Dim fields = line.Split(" "c)
                        If fields.Length <= 4 Then Continue For
                        Dim mountPoint = Unescape(fields(4))
                        mounted.Add(mountPoint)
                        ' Der Typ steht hinter dem Trennstrich, davor beliebig viele Zusatzfelder.
                        Dim separator = Array.IndexOf(fields, "-", 5)
                        Dim fileSystem = If(separator >= 0 AndAlso separator + 1 < fields.Length, fields(separator + 1), "")
                        If IsStorageMount(mountPoint, fileSystem) Then storage.Add(mountPoint)
                    Next
                Catch ex As Exception
                    DiagnosticLogService.LogException("VolumePresence.Mountinfo", ex)
                End Try
                Try
                    If File.Exists("/etc/fstab") Then
                        For Each raw In File.ReadLines("/etc/fstab")
                            Dim line = raw.Trim()
                            If line.Length = 0 OrElse line.StartsWith("#"c) Then Continue For
                            Dim fields = line.Split({" "c, ControlChars.Tab}, StringSplitOptions.RemoveEmptyEntries)
                            If fields.Length < 2 Then Continue For
                            Dim root = Unescape(fields(1))
                            If root.StartsWith("/"c) AndAlso root <> "/" Then fstab.Add(root.TrimEnd("/"c))
                        Next
                    End If
                Catch ex As Exception
                    DiagnosticLogService.LogException("VolumePresence.Fstab", ex)
                End Try
            End If
            Return New VolumePresence(mounted, fstab, storage)
        End Function

        ''' "autofs" steht auch dann in mountinfo, wenn das Laufwerk dahinter fehlt.
        Private Shared Function IsStorageMount(mountPoint As String, fileSystem As String) As Boolean
            If mountPoint = "/" Then Return False
            If fileSystem = "autofs" OrElse fileSystem = "overlay" OrElse fileSystem = "squashfs" OrElse fileSystem = "nsfs" Then Return False
            Return Not {"/proc", "/sys", "/dev", "/run", "/boot", "/efi", "/var/lib/docker", "/var/lib/containers", "/snap"}.
                Any(Function(place) mountPoint = place OrElse mountPoint.StartsWith(place & "/", StringComparison.Ordinal))
        End Function

        ''' <summary>Fuer den Pruefstand: ein Stand mit vorgegebenen Einhaengeorten.</summary>
        Friend Shared Function ForTest(mounted As IEnumerable(Of String), fstabRoots As IEnumerable(Of String)) As VolumePresence
            Return New VolumePresence(New HashSet(Of String)(mounted, StringComparer.Ordinal), fstabRoots.ToList())
        End Function

        ''' <summary>Leer, wenn der Datentraeger des Pfads erreichbar ist; sonst sein Einhaengeort
        ''' (etwa <c>/run/media/BENUTZER/T7</c>), der in einer Rueckfrage genannt werden kann.</summary>
        Public Function UnreachableRootOf(path As String) As String
            If String.IsNullOrWhiteSpace(path) Then Return ""
            Dim root = ExpectedRoot(path)
            If root.Length = 0 Then Return ""
            Dim verdict As String = Nothing
            If _verdicts.TryGetValue(root, verdict) Then Return verdict
            verdict = If(IsRootReachable(root), "", root)
            _verdicts(root) = verdict
            Return verdict
        End Function

        ''' <summary>Fuer eine Datei, die File.Exists nicht findet: "", wenn sie nachweislich fehlt, sonst
        ''' der Ort, wegen dem das nicht feststeht. Nur fuer Wege, die danach Katalogdaten loeschen.
        '''
        ''' Nicht bewiesen ist das Fehlen, wenn
        ''' <list type="bullet">
        ''' <item>ihr Datentraeger nicht erreichbar ist (<see cref="UnreachableRootOf"/>),</item>
        ''' <item>der Zugriff mit etwas anderem als "gibt es nicht" scheitert (kein Leserecht am
        ''' Ordner, Lesefehler, abgerissene Freigabe); File.Exists sagt dann ebenfalls Nein,</item>
        ''' <item>sie unter einem Ort lag, der frueher eingehaengt war und es jetzt nicht ist
        ''' (<paramref name="rememberedMounts"/>),</item>
        ''' <item>der naechste vorhandene Ordner ueber ihr ganz leer ist: so sieht ein Einhaengeort
        ''' ohne sein Laufwerk aus. Ein leer geraeumter Ordner sieht genauso aus, deshalb
        ''' entscheidet auch dort die Rueckfrage.</item>
        ''' </list></summary>
        ''' <param name="askForEmptyFolder">False fuer blosses Zaehlen: der leere Ordner gilt dann als
        ''' geleert.</param>
        Public Function UnprovenRootOf(path As String, rememberedMounts As IReadOnlyCollection(Of String),
                                       Optional askForEmptyFolder As Boolean = True) As String
            Dim known = UnreachableRootOf(path)
            If known.Length > 0 Then Return known
            Dim folder = IO.Path.GetDirectoryName(path)
            If String.IsNullOrEmpty(folder) Then Return ""

            ' Die Datei selbst wird immer gefragt: ihr Fehler kann ein anderer sein als der des Ordners.
            Dim failure = AccessFailure(path)
            If failure IsNot Nothing Then Return FailingPlace(path, failure)

            Dim verdict As String = Nothing
            If _unprovenFolders.TryGetValue(folder, verdict) Then Return verdict
            verdict = ""
            If rememberedMounts IsNot Nothing Then
                For Each mountPoint In rememberedMounts
                    If _mounted.Count = 0 OrElse _mounted.Contains(mountPoint) OrElse mountPoint.Length <= verdict.Length Then Continue For
                    If path.StartsWith(mountPoint & "/", StringComparison.Ordinal) Then verdict = mountPoint
                Next
            End If
            If verdict.Length = 0 AndAlso askForEmptyFolder Then
                Dim existing = folder
                While Not String.IsNullOrEmpty(existing) AndAlso Not Directory.Exists(existing)
                    existing = IO.Path.GetDirectoryName(existing)
                End While
                If Not String.IsNullOrEmpty(existing) Then
                    Try
                        If Not Directory.EnumerateFileSystemEntries(existing).Any() Then verdict = existing
                    Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                        ' Betretbar, aber nicht auflistbar: das Fehlen der Datei selbst steht oben schon fest.
                    End Try
                End If
            End If
            _unprovenFolders(folder) = verdict
            Return verdict
        End Function

        ''' Nothing, wenn der Pfad da ist oder nachweislich fehlt; sonst der Fehler des Zugriffs.
        Private Shared Function AccessFailure(path As String) As Exception
            Try
                Dim ignored = File.GetAttributes(path)
                Return Nothing
            Catch ex As FileNotFoundException
                Return Nothing
            Catch ex As DirectoryNotFoundException
                Return Nothing
            Catch ex As Exception
                Return ex
            End Try
        End Function

        ''' Der Ort fuer die Rueckfrage: bei fehlendem Recht der Ordner, der den Zugriff verwehrt, sonst
        ''' der Datentraeger.
        Private Function FailingPlace(path As String, failure As Exception) As String
            If TypeOf failure IsNot UnauthorizedAccessException Then
                Dim mountPoint = MountPointOf(path)
                If mountPoint.Length > 1 Then Return mountPoint
            End If
            Dim place = IO.Path.GetDirectoryName(path)
            While Not String.IsNullOrEmpty(place) AndAlso AccessFailure(place) IsNot Nothing
                place = IO.Path.GetDirectoryName(place)
            End While
            Return If(String.IsNullOrEmpty(place), path, place)
        End Function

        ''' <summary>Linux: der laengste eingehaengte Ort aus <c>mountinfo</c>, unter dem der Pfad
        ''' liegt, also die Wurzel seines Datentraegers. Dort liegt dessen eigener Papierkorb
        ''' (TrashedFolders). Reine Zeichenkettenarbeit, der Pfad muss nicht existieren. "/" ohne
        ''' lesbare mountinfo, "" ausserhalb von Linux.</summary>
        Public Function MountPointOf(path As String) As String
            If Not OperatingSystem.IsLinux() OrElse String.IsNullOrEmpty(path) OrElse Not path.StartsWith("/"c) Then Return ""
            Dim best = "/"
            For Each mountPoint In _mounted
                If mountPoint.Length <= best.Length Then Continue For
                If path = mountPoint OrElse path.StartsWith(mountPoint & "/", StringComparison.Ordinal) Then best = mountPoint
            Next
            Return best
        End Function

        ''' <summary>Der Einhaengeort, auf den es fuer diesen Pfad ankommt, oder "", wenn keiner
        ''' gesondert zu pruefen ist.</summary>
        Private Function ExpectedRoot(path As String) As String
            If OperatingSystem.IsWindows() Then
                Try
                    Return If(IO.Path.GetPathRoot(path), "")
                Catch
                    Return ""
                End Try
            End If

            Dim parts = path.Split("/"c, StringSplitOptions.RemoveEmptyEntries)
            If OperatingSystem.IsMacOS() Then
                If parts.Length >= 3 AndAlso parts(0) = "Volumes" Then Return "/Volumes/" & parts(1)
                Return ""
            End If

            ' Ein Eintrag aus fstab geht vor: er ist ausdruecklich als eigener Datentraeger gedacht.
            ' Der laengste passende gewinnt (/mnt/nas/fotos vor /mnt/nas).
            Dim best = ""
            For Each fstabRoot In _fstabRoots
                If (path = fstabRoot OrElse path.StartsWith(fstabRoot & "/", StringComparison.Ordinal)) AndAlso
                   fstabRoot.Length > best.Length Then best = fstabRoot
            Next
            If best.Length > 0 Then Return best

            If parts.Length >= 5 AndAlso parts(0) = "run" AndAlso parts(1) = "media" Then Return "/run/media/" & parts(2) & "/" & parts(3)
            If parts.Length >= 5 AndAlso parts(0) = "run" AndAlso parts(1) = "user" AndAlso parts(3) = "gvfs" Then
                Return "/run/user/" & parts(2) & "/gvfs/" & parts(4)
            End If
            If parts.Length >= 3 AndAlso parts(0) = "media" Then
                ' /media/BENUTZER ist der Sammelordner der Datentraeger dieses Benutzers und selbst
                ' keiner; eine Datei direkt darin liegt auf der Systemplatte.
                If parts(1) = Environment.UserName Then Return If(parts.Length >= 4, "/media/" & parts(1) & "/" & parts(2), "")
                Return "/media/" & parts(1)
            End If
            If parts.Length >= 3 AndAlso parts(0) = "mnt" Then Return "/mnt/" & parts(1)
            Return ""
        End Function

        Private Function IsRootReachable(root As String) As Boolean
            Try
                If OperatingSystem.IsWindows() Then
                    If root.StartsWith("\\", StringComparison.Ordinal) Then Return Directory.Exists(root)
                    Return New DriveInfo(root).IsReady
                End If
                If OperatingSystem.IsMacOS() Then Return Directory.Exists(root)
                If root.Contains("/gvfs/") Then Return Directory.Exists(root)
                ' Ohne lesbare mountinfo laesst sich nichts sagen; dann lieber "erreichbar" und das
                ' alte Verhalten als jede Datei auf jeder Platte festzuhalten.
                If _mounted.Count = 0 Then Return True
                Return _mounted.Contains(root)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>mountinfo und fstab schreiben Leerzeichen und Tabulatoren als Oktalfolge
        ''' (\040, \011).</summary>
        Private Shared Function Unescape(value As String) As String
            If value.IndexOf("\"c) < 0 Then Return value
            Dim result As New StringBuilder(value.Length)
            Dim i = 0
            While i < value.Length
                If value(i) = "\"c AndAlso i + 3 < value.Length AndAlso
                   Char.IsDigit(value(i + 1)) AndAlso Char.IsDigit(value(i + 2)) AndAlso Char.IsDigit(value(i + 3)) Then
                    result.Append(ChrW(Convert.ToInt32(value.Substring(i + 1, 3), 8)))
                    i += 4
                Else
                    result.Append(value(i))
                    i += 1
                End If
            End While
            Return result.ToString()
        End Function

    End Class

End Namespace
