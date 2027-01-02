Imports System
Imports System.Collections
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Warum Dateiarbeit an einem Pfad nicht erlaubt ist. Gedacht fuer die Meldung an den
    ''' Nutzer; entschieden wird weiter ueber die Can-Funktionen von
    ''' <see cref="FileOperationPolicy"/>.</summary>
    Public Enum FileOperationDenial
        ''' <summary>Erlaubt.</summary>
        None
        ''' <summary>Leerer Pfad oder eine Datei, die es nicht (mehr) gibt.</summary>
        Missing
        ''' <summary>Das Laufwerk oder die Netzfreigabe ist gerade nicht erreichbar.</summary>
        UnreachableVolume
        ''' <summary>Ein versteckter Ordner, darunter jeder Papierkorb.</summary>
        HiddenOrTrash
        ''' <summary>Ein Ordner des Systems; gesperrt auch mit <see cref="FileOperationPolicy.AllowOutsidePersonalFolder"/>.</summary>
        SystemFolder
        ''' <summary>Ausserhalb des Benutzerordners, und der Schalter dafuer ist aus.</summary>
        OutsidePersonalFolder
        ''' <summary>Ein geschuetzter Ordner selbst (Benutzerordner, Bilder, Laufwerk, Freigabe), siehe
        ''' <see cref="FileOperationPolicy.IsProtectedFolder"/>.</summary>
        ProtectedFolder
        ''' <summary>Ausserhalb der festen Fotoordner (<see cref="FolderRoots"/>).</summary>
        OutsideFolderRoots
    End Enum

    Public NotInheritable Class FileOperationPolicy
        Private Sub New()
        End Sub

        Public Shared ReadOnly Property PersonalFolder As String =
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)

        ''' <summary>
        ''' Darf Dateiarbeit einem Verweis folgen, der aus dem Benutzerordner hinausfuehrt?
        '''
        ''' Standard AUS. Ein Verweis kann irgendwohin zeigen, und dann greifen Loeschen oder
        ''' Verschieben ausserhalb dessen zu, was der Nutzer als seinen Bestand ansieht. Wer den
        ''' Bilderordner aber bewusst auf eine andere Platte legt, braucht genau das - deshalb ist
        ''' es eine Einstellung und keine feste Regel.
        '''
        ''' Gesetzt wird der Wert beim Start und bei jeder Aenderung aus den Einstellungen.
        ''' </summary>
        Public Shared Property FollowLinkedFolders As Boolean = False

        ''' <summary>
        ''' Darf Dateiarbeit auch AUSSERHALB des Benutzerordners stattfinden - auf einer zweiten
        ''' Platte, einem eingehaengten Laufwerk, einem Netzordner?
        '''
        ''' Standard AUS. Eingeschaltet bleibt trotzdem gesperrt, was
        ''' das System traegt (<see cref="IsSystemPath"/>), dazu die Wurzel jedes Laufwerks und die
        ''' Sammelordner wie /home oder /media selbst (<see cref="IsProtectedFolder"/>).
        ''' </summary>
        Public Shared Property AllowOutsidePersonalFolder As Boolean = False

        ''' <summary>Liegt der Pfad dort, wo Dateiarbeit erlaubt ist? Ab Werk der Benutzerordner,
        ''' mit <see cref="AllowOutsidePersonalFolder"/> alles ausser den Systemordnern.
        '''
        ''' <para>MIT FESTEN FOTOORDNERN (<see cref="FolderRoots"/>) genau diese, statt des
        ''' Benutzerordners und ohne den Schalter: im Behaelter ist der Benutzerordner /data/home,
        ''' und die Fotos unter /photos laegen sonst immer ausserhalb. Systemordner bleiben auch
        ''' dann gesperrt, beide Schreibweisen wie unten.</para></summary>
        Public Shared Function IsInAllowedArea(path As String) As Boolean
            If FolderRoots.IsActive Then
                If String.IsNullOrEmpty(path) OrElse Not FolderRoots.Allows(path) Then Return False
                Return Not IsSystemPath(path) AndAlso Not IsSystemPath(ResolveLinks(path))
            End If
            If IsInPersonalFolder(path) Then Return True
            If Not AllowOutsidePersonalFolder OrElse String.IsNullOrEmpty(path) Then Return False
            ' Beide Schreibweisen: ein Verweis aus einem harmlosen Ordner ins System waere sonst ein
            ' Ausbruch, genau wie beim Benutzerordner.
            Return Not IsSystemPath(path) AndAlso Not IsSystemPath(ResolveLinks(path))
        End Function

        ''' <summary>Ordner, die das System traegt und in denen FerrumPix nie Dateien anfasst, auch
        ''' nicht mit <see cref="AllowOutsidePersonalFolder"/>. Unter Linux und macOS feste Pfade,
        ''' unter Windows die Sonderordner des Systems.</summary>
        Friend Shared Function IsSystemPath(path As String) As Boolean
            Dim full As String
            Try
                full = IO.Path.GetFullPath(path)
            Catch
                Return True
            End Try
            Dim root = IO.Path.GetPathRoot(full)
            If String.IsNullOrEmpty(root) OrElse PathIdentity.Comparer.Equals(NormalizePath(full), NormalizePath(root)) Then Return True
            ' /run gehoert dem System, aber unter /run/media haengt Linux die Laufwerke ein.
            If Not OperatingSystem.IsWindows() AndAlso IsAncestorOrSelf("/run/media", full) Then Return False
            If IsInDocumentPortal(full) Then Return False
            If IsInGvfsShare(full) Then Return False
            Return SystemFolders().Any(Function(s) IsAncestorOrSelf(s, full))
        End Function

        ''' <summary>Wo gvfs die Netzfreigaben einhaengt: $XDG_RUNTIME_DIR/gvfs, also
        ''' /run/user/UID/gvfs/NAME. Das gilt innerhalb wie ausserhalb des Flatpak; ohne
        ''' XDG_RUNTIME_DIR (und unter Windows und macOS) leer, und leer heisst: keine Ausnahme.
        '''
        ''' Eine Freigabe ist fuer den Nutzer ein Laufwerk wie jedes andere und mit
        ''' <see cref="AllowOutsidePersonalFolder"/> erlaubt. Sie liegt aber unter /run, das sonst ganz
        ''' dem System gehoert; ohne diese Ausnahme blieb jede Freigabe auch mit Schalter gesperrt.
        ''' Der Sammelordner gvfs selbst bleibt Systempfad, die Freigabe-Ebene darunter ein
        ''' geschuetzter Ordner (<see cref="IsProtectedFolder"/>).</summary>
        Public Shared Property GvfsRoot As String = FindGvfsRoot()

        Private Shared Function FindGvfsRoot() As String
            If OperatingSystem.IsWindows() OrElse OperatingSystem.IsMacOS() Then Return ""
            Dim runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")
            If String.IsNullOrEmpty(runtimeDir) Then Return ""
            Return IO.Path.Combine(runtimeDir, "gvfs")
        End Function

        ''' <summary>Liegt der Pfad in einer gvfs-Freigabe oder IST er eine, also gvfs/NAME und
        ''' darunter? Wie beim Portal unter beiden Schreibweisen der Wurzel, buchstaeblich und
        ''' aufgeloest. Ein Verweis IN der Freigabe, der ins System zeigt, wird weiter mit seinem
        ''' Ziel geprueft und bleibt gesperrt.</summary>
        Private Shared Function IsInGvfsShare(full As String) As Boolean
            Dim root = GvfsRoot
            If String.IsNullOrEmpty(root) Then Return False
            Return IsLevelsBelow(root, full, 1) OrElse IsLevelsBelow(ResolveLinks(root), full, 1)
        End Function

        ''' <summary>Ist der Pfad der Sammelordner gvfs selbst oder eine Freigabe-Ebene darunter
        ''' (gvfs/NAME)? Die verwaltet gvfs; umbenennen oder loeschen geht dort nie.</summary>
        Private Shared Function IsGvfsRootOrShare(path As String) As Boolean
            Dim root = GvfsRoot
            If String.IsNullOrEmpty(root) Then Return False
            For Each candidate In {root, ResolveLinks(root)}
                If String.IsNullOrEmpty(candidate) OrElse Not IsAncestorOrSelf(candidate, path) Then Continue For
                Dim relative = IO.Path.GetRelativePath(NormalizePath(candidate), NormalizePath(path))
                If relative = "." OrElse relative.Split(IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length <= 1 Then Return True
            Next
            Return False
        End Function

        ''' <summary>Wo das Dokument-Portal im Flatpak die Ordner einhaengt, die der Nutzer ueber den
        ''' Dialog des Systems freigegeben hat: $XDG_RUNTIME_DIR/doc, also /run/user/UID/doc.
        '''
        ''' NUR IM FLATPAK gesetzt, erkannt an FLATPAK_ID wie beim Update-Check. Die Sandbox sieht ab
        ''' Werk nur Bilder, Downloads und die Laufwerke; jeder andere Ordner kommt ueber das Portal
        ''' und liegt dann unter /run, das sonst ganz dem System gehoert. Ausserhalb des Flatpak bleibt
        ''' /run/user gesperrt wie bisher. Leer heisst: keine Ausnahme.</summary>
        Public Shared Property DocumentPortalRoot As String = FindDocumentPortalRoot()

        Private Shared Function FindDocumentPortalRoot() As String
            If OperatingSystem.IsWindows() OrElse
               String.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLATPAK_ID")) Then Return ""
            Dim runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")
            If String.IsNullOrEmpty(runtimeDir) Then Return ""
            Return IO.Path.Combine(runtimeDir, "doc")
        End Function

        ''' <summary>Liegt der Pfad IN einer Freigabe des Dokument-Portals? Das heisst mindestens zwei
        ''' Ebenen unter dem Portal: doc/KENNUNG/ORDNER. Das Portal selbst und die Kennungsordner
        ''' darunter verwaltet das Portal; die bleiben Systempfade und damit gesperrt.
        '''
        ''' Das Portal gilt unter BEIDEN Schreibweisen: so, wie es in XDG_RUNTIME_DIR steht, und mit
        ''' aufgeloesten Verweisen. In der Sandbox ist /run/user/UID/doc kein Ordner, sondern ein
        ''' Verweis auf /run/flatpak/doc. <see cref="IsInAllowedArea"/> prueft den Pfad aber auch
        ''' aufgeloest, und der aufgeloeste lag dann unter /run und damit im System: jede Freigabe
        ''' blieb gesperrt, obwohl die buchstaebliche Pruefung sie zuliess. Aufgeloest wird nur die
        ''' Wurzel des Portals; ein Verweis IN einer Freigabe, der ins System zeigt, wird weiter mit
        ''' seinem Ziel geprueft und bleibt gesperrt.</summary>
        Private Shared Function IsInDocumentPortal(full As String) As Boolean
            Dim root = DocumentPortalRoot
            If String.IsNullOrEmpty(root) Then Return False
            Return IsTwoLevelsBelow(root, full) OrElse IsTwoLevelsBelow(ResolveLinks(root), full)
        End Function

        ''' <summary>Liegt der Pfad mindestens zwei Ebenen unter der Wurzel (KENNUNG/ORDNER)?</summary>
        Private Shared Function IsTwoLevelsBelow(root As String, full As String) As Boolean
            Return IsLevelsBelow(root, full, 2)
        End Function

        ''' <summary>Liegt der Pfad mindestens <paramref name="minLevels"/> Ebenen unter der Wurzel?</summary>
        Private Shared Function IsLevelsBelow(root As String, full As String, minLevels As Integer) As Boolean
            If String.IsNullOrEmpty(root) OrElse Not IsAncestorOrSelf(root, full) Then Return False
            Dim relative = IO.Path.GetRelativePath(NormalizePath(root), NormalizePath(full))
            If relative = "." Then Return False
            Return relative.Split(IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length >= minLevels
        End Function

        Private Shared ReadOnly _unixSystemFolders As String() = {
            "/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/opt", "/proc",
            "/root", "/run", "/sbin", "/srv", "/sys", "/usr", "/var", "/snap", "/efi",
            "/System", "/Library", "/Applications", "/private", "/cores"
        }

        Private Shared Function SystemFolders() As IEnumerable(Of String)
            If Not OperatingSystem.IsWindows() Then Return _unixSystemFolders
            Return {Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)}.
                Where(Function(p) Not String.IsNullOrEmpty(p))
        End Function

        ''' <summary>
        ''' Liegt der Pfad im Benutzerordner? Geprueft wird ZWEIMAL: einmal so, wie er geschrieben
        ''' steht, und einmal mit aufgeloesten Verweisen.
        '''
        ''' Der zweite Durchgang ist der eigentliche Schutz. `Path.GetFullPath` loest ".." auf,
        ''' aber KEINE Symlinks und Junctions. Ein Verweis im Bilderordner, der nach draussen zeigt,
        ''' bestand die rein buchstaebliche Pruefung - und Kopieren, Verschieben oder Loeschen
        ''' griffen dann ausserhalb des Benutzerordners zu.
        '''
        ''' Aufgeloest wird erst NACH der buchstaeblichen Pruefung: was schon dem Namen nach
        ''' draussen liegt, ist ohnehin abgelehnt, und der Weg ueber das Dateisystem kostet Zeit.
        ''' </summary>
        Public Shared Function IsInPersonalFolder(path As String) As Boolean
            If Not IsAncestorOrSelf(PersonalFolder, path) Then Return False
            If FollowLinkedFolders Then Return True
            Return IsAncestorOrSelf(ResolveLinks(PersonalFolder), ResolveLinks(path))
        End Function

        ''' <summary>Kurzlebiger Zwischenspeicher fuer <see cref="ResolveLinks"/>.
        '''
        ''' Der Aufloeser geht je Pfadabschnitt einmal aufs Dateisystem, und die
        ''' CanFileOperation-Eigenschaften rufen ihn bei JEDEM Kontextmenue fuer JEDES markierte
        ''' Element. Lokal faellt das nicht auf, auf einem Netzlaufwerk haengt das Menue dadurch.
        '''
        ''' Bewusst nur kurz gueltig: das Ergebnis entscheidet mit, ob eine Datei angefasst werden
        ''' darf. Ein Verweis, der sich aendert, muss sich schnell durchsetzen - zwei Sekunden decken
        ''' den Ausbruch eines Menueaufbaus ab und nicht mehr.</summary>
        Private Const LinkCacheMs As Long = 2000
        Private Shared ReadOnly _linkCache As New Concurrent.ConcurrentDictionary(Of String, (Stamp As Long, Value As String))(StringComparer.Ordinal)

        ''' <summary>
        ''' Loest Verweise auf, auch solche MITTEN im Pfad: jeder Abschnitt wird einzeln geprueft,
        ''' von der Wurzel her. Ein Verweis nur auf den letzten Abschnitt zu pruefen reichte nicht -
        ''' der Ausbruch kann schon eine Ebene darueber sitzen.
        '''
        ''' Ringe aus Verweisen fangen wir nicht selbst ab; `ResolveLinkTarget` wirft dabei, und der
        ''' Abschnitt bleibt dann unaufgeloest stehen. Das ist die sichere Richtung: im Zweifel
        ''' bleibt der Pfad, wie er ist, und die buchstaebliche Pruefung entscheidet.
        ''' </summary>
        Friend Shared Function ResolveLinks(path As String) As String
            If String.IsNullOrEmpty(path) Then Return ""
            Dim full As String
            Try
                full = IO.Path.GetFullPath(path)
            Catch
                Return path
            End Try

            Dim now = Environment.TickCount64
            Dim cached As (Stamp As Long, Value As String) = Nothing
            If _linkCache.TryGetValue(full, cached) AndAlso now - cached.Stamp < LinkCacheMs Then
                Return cached.Value
            End If
            ' Nicht unbegrenzt wachsen lassen: der Zwischenspeicher lebt ohnehin nur Sekunden.
            If _linkCache.Count > 4096 Then _linkCache.Clear()

            Dim resolved = ResolveLinksUncached(full)
            _linkCache(full) = (now, resolved)
            Return resolved
        End Function

        Private Shared Function ResolveLinksUncached(full As String) As String
            Dim parent = IO.Path.GetDirectoryName(full)
            If String.IsNullOrEmpty(parent) Then Return full   ' Wurzel erreicht

            Dim basis = ResolveLinks(parent)
            Dim candidate = IO.Path.Combine(basis, IO.Path.GetFileName(full))
            Try
                Dim info As FileSystemInfo =
                    If(Directory.Exists(candidate),
                       CType(New DirectoryInfo(candidate), FileSystemInfo),
                       New FileInfo(candidate))
                Dim target = info.ResolveLinkTarget(returnFinalTarget:=True)
                If target IsNot Nothing Then Return IO.Path.GetFullPath(target.FullName)
            Catch
            End Try
            Return candidate
        End Function

        ''' <summary>Auf einem nicht erreichbaren Laufwerk gibt es keine Dateiarbeit. Diese Frage
        ''' steht in jeder der Pruefungen hier VORN: alles danach blickt auf die Platte, und auf
        ''' einer haengenden Freigabe dauert schon das Sekunden (siehe OfflineVolumes).</summary>
        Private Shared Function IsOnUnreachableVolume(path As String) As Boolean
            Return Not String.IsNullOrEmpty(path) AndAlso OfflineVolumes.IsUnreachable(path)
        End Function

        Public Shared Function CanCopy(path As String) As Boolean
            Return Not IsOnUnreachableVolume(path) AndAlso IsInAllowedArea(path) AndAlso Not IsHiddenPath(path)
        End Function

        ''' <summary>Darf die Datei im Browser heruntergeladen werden? Herunterladen LIEST nur und
        ''' haengt deshalb nicht an der Erlaubnis fuer Dateiarbeit (Benutzerordner, Schalter): was
        ''' die Anwendung zeigt, darf auch auf das Geraet. Gesperrt bleiben, wie beim Kopieren,
        ''' versteckte Ordner samt Papierkorb und die Ordner des Systems, dazu mit festen
        ''' Fotoordnern alles ausserhalb von ihnen.</summary>
        Public Shared Function CanDownload(path As String) As Boolean
            If String.IsNullOrEmpty(path) OrElse IsOnUnreachableVolume(path) Then Return False
            If FolderRoots.IsActive AndAlso Not FolderRoots.Allows(path) Then Return False
            Return Not IsHiddenPath(path) AndAlso Not IsSystemPath(path) AndAlso Not IsSystemPath(ResolveLinks(path))
        End Function

        ''' <summary>Darf in den Ordner kopiert, verschoben oder ein Ordner darin angelegt werden?
        ''' Im Flatpak dazu nur, wenn die Sandbox ihn dauerhaft beschreiben kann
        ''' (<see cref="FlatpakSandbox"/>): der persoenliche Ordner ist dort ohne Freigabe ein
        ''' leeres Dateisystem im Speicher, und was dorthin verschoben wird, ist nach dem Beenden
        ''' weg, samt der Quelle (GitHub #166).</summary>
        Public Shared Function CanPasteInto(folderPath As String) As Boolean
            Return Not String.IsNullOrEmpty(folderPath) AndAlso
                   Not OfflineVolumes.IsFolderUnreachable(folderPath) AndAlso
                   Directory.Exists(folderPath) AndAlso
                   IsInAllowedArea(folderPath) AndAlso
                   Not IsHiddenPath(folderPath) AndAlso
                   FlatpakSandbox.IsPersistentWriteTarget(folderPath)
        End Function

        Public Shared Function CanRename(path As String) As Boolean
            Return CanModify(path) AndAlso Not IsProtectedFolder(path)
        End Function

        Public Shared Function CanDelete(path As String) As Boolean
            Return CanModify(path) AndAlso Not IsProtectedFolder(path)
        End Function

        Public Shared Function CanMove(path As String, targetFolder As String) As Boolean
            Return CanModify(path) AndAlso
                   CanPasteInto(targetFolder) AndAlso
                   Not IsProtectedFolder(path) AndAlso
                   Not IsAncestorOrSelf(path, targetFolder)
        End Function

        Public Shared Function CanDuplicate(path As String, targetFolder As String) As Boolean
            Return CanCopy(path) AndAlso CanPasteInto(targetFolder)
        End Function

        ''' <summary>Warum <see cref="CanDelete"/> den Pfad ablehnt, oder None, wenn Loeschen erlaubt
        ''' ist. Die Entscheidung selbst bleibt bei CanDelete; diese Funktion sortiert nur fuer die
        ''' Meldung, damit sie nicht "ausserhalb des persoenlichen Ordners" sagt, wo der Schalter
        ''' gar nicht hilft.
        '''
        ''' Reihenfolge: zuerst, was an keiner Einstellung haengt (Laufwerk weg, versteckt, System),
        ''' dann der Schalter, zuletzt der geschuetzte Ordner selbst.</summary>
        Public Shared Function GetDeleteDenial(path As String) As FileOperationDenial
            If String.IsNullOrEmpty(path) Then Return FileOperationDenial.Missing
            ' Vor jedem Blick auf die Platte, siehe IsOnUnreachableVolume.
            If IsOnUnreachableVolume(path) Then Return FileOperationDenial.UnreachableVolume
            If CanDelete(path) Then Return FileOperationDenial.None
            If Not (File.Exists(path) OrElse Directory.Exists(path)) Then Return FileOperationDenial.Missing
            If IsHiddenPath(path) Then Return FileOperationDenial.HiddenOrTrash
            If Not IsInAllowedArea(path) Then
                If FolderRoots.IsActive AndAlso Not FolderRoots.Allows(path) Then Return FileOperationDenial.OutsideFolderRoots
                If FolderRoots.IsActive OrElse AllowOutsidePersonalFolder OrElse IsSystemPath(path) OrElse IsSystemPath(ResolveLinks(path)) Then
                    Return FileOperationDenial.SystemFolder
                End If
                Return FileOperationDenial.OutsidePersonalFolder
            End If
            If IsProtectedFolder(path) Then Return FileOperationDenial.ProtectedFolder
            ' Zwischen den Pruefungen geaendert (gerade entstanden oder verschwunden).
            Return FileOperationDenial.Missing
        End Function

        Private Shared Function CanModify(path As String) As Boolean
            Return Not String.IsNullOrEmpty(path) AndAlso
                   Not IsOnUnreachableVolume(path) AndAlso
                   (File.Exists(path) OrElse Directory.Exists(path)) AndAlso
                   IsInAllowedArea(path) AndAlso
                   Not IsHiddenPath(path)
        End Function

        Public Shared Function IsProtectedFolder(path As String) As Boolean
            If String.IsNullOrEmpty(path) OrElse Not Directory.Exists(path) Then Return False
            If IsHiddenPath(path) Then Return True
            ' Eine gvfs-Freigabe selbst: was darin liegt, ist mit dem Schalter erlaubt, sie selbst
            ' umzubenennen oder zu loeschen nie, wie bei einem Laufwerk unter /media.
            If IsGvfsRootOrShare(path) Then Return True
            ' Ein fester Fotoordner selbst (im Behaelter /photos): was darin liegt, ist Bestand,
            ' er selbst ist der Einhaengepunkt und wird nie umbenannt oder geloescht.
            If FolderRoots.IsRoot(path) Then Return True

            Dim protectedFolders = GetProtectedFolders()
            Dim normalized = NormalizePath(path)
            Return protectedFolders.Any(Function(p) String.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase))
        End Function

        Private Shared Function GetProtectedFolders() As IEnumerable(Of String)
            Dim home = PersonalFolder
            Dim folders As New List(Of String) From {
                home,
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Path.Combine(home, "Desktop"),
                Path.Combine(home, "Schreibtisch"),
                Path.Combine(home, "Documents"),
                Path.Combine(home, "Dokumente"),
                Path.Combine(home, "Pictures"),
                Path.Combine(home, "Bilder"),
                Path.Combine(home, "Downloads")
            }
            ' Die Sammelordner, unter denen Benutzer und Laufwerke haengen. Was DARIN liegt, ist mit
            ' AllowOutsidePersonalFolder erlaubt; sie selbst umzubenennen oder zu loeschen nie.
            If Not OperatingSystem.IsWindows() Then
                Dim user = Environment.UserName
                folders.AddRange({"/home", "/Users", "/mnt", "/media", "/Volumes", "/run/media",
                                  "/media/" & user, "/run/media/" & user})
            End If

            Return folders.Where(Function(p) Not String.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase)
        End Function

        ''' <summary>Die Ordner, die ein NAS oder ein Betriebssystem fuer sich selbst anlegt, genau
        ''' mit Namen, ohne Ruecksicht auf Gross und Klein. Synology legt "@eaDir" (Vorschauen und
        ''' Metadaten seiner Fotodienste) in JEDEN Ordner, dazu "#recycle" und "#snapshot" in jede
        ''' Freigabe; QNAP ".@__thumb", "@Recycle" und "@Recently-Snapshot"; Windows "$RECYCLE.BIN",
        ''' "RECYCLER" und "System Volume Information"; macOS auf fremden Laufwerken ".Trashes",
        ''' ".Spotlight-V100", ".fseventsd" und ".TemporaryItems"; Linux "lost+found".
        '''
        ''' NUR DIE BEKANNTEN NAMEN, nicht alles mit "#" oder "@" vorn: beide Zeichen sind in
        ''' Ordnernamen von Benutzern ueblich ("#1 Urlaub", "@Familie"), und Synology selbst legt mit
        ''' "#" nur Papierkorb und Schnappschuesse an.</summary>
        Private Shared ReadOnly SystemFolderNames As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {
            "@eaDir", "#recycle", "#snapshot",
            ".@__thumb", "@__thumb", "@Recycle", "@Recently-Snapshot",
            "$RECYCLE.BIN", "RECYCLER", "System Volume Information",
            ".Trashes", ".Spotlight-V100", ".fseventsd", ".TemporaryItems",
            "lost+found"
        }

        ''' <summary>So enden die Vorschauordner eines Katalogs des Referenzprogramms ("Urlaub
        ''' Previews.lrdata", "Urlaub Smart Previews.lrdata"; davor steht der Name des Katalogs). Die
        ''' Smart Previews sind verkleinerte DNG-Kopien und staenden sonst als eigene Fotos im Katalog.
        ''' NICHT jeder Ordner auf ".lrdata": "Mobile Downloads.lrdata" traegt Originale vom Telefon.</summary>
        Private Const CatalogPreviewFolderEnding As String = " Previews.lrdata"

        ''' <summary>So enden die Mediatheken von macOS (Fotos und seine Vorgaenger). Im Finder sind sie
        ''' EINE Datei, im Dateisystem ein Ordner voller Vorschauen, Datenbanken und Originale unter
        ''' kryptischen Namen; darin umzubenennen oder zu loeschen beschaedigt die Mediathek.</summary>
        Private Shared ReadOnly PhotoLibraryEndings As String() = {
            ".photoslibrary", ".photolibrary", ".migratedphotolibrary", ".aplibrary", ".migratedaplibrary"
        }

        ''' <summary>True fuer den NAMEN eines Systemordners (siehe <see cref="SystemFolderNames"/>),
        ''' dazu der Papierkorb je Datentraeger unter Linux (".Trash", ".Trash-1000"), die
        ''' Vorschauordner fremder Kataloge (<see cref="CatalogPreviewFolderEnding"/>) und die
        ''' Mediatheken von macOS (<see cref="PhotoLibraryEndings"/>). Die EINE Regel
        ''' fuer jede Aufzaehlung von Ordnern: Ordnerbaum, Ordnerkacheln, Katalogindex, Suche, mobile
        ''' Seite, ZIP, Freigaben, Import und der Waehler im Browser. Ein Pfad, der selbst in so
        ''' einen Ordner zeigt (eingetippt), bleibt offen; nur aufgezaehlt wird er nicht.</summary>
        Public Shared Function IsSystemFolderName(name As String) As Boolean
            If String.IsNullOrEmpty(name) Then Return False
            If SystemFolderNames.Contains(name) Then Return True
            If name.EndsWith(CatalogPreviewFolderEnding, StringComparison.OrdinalIgnoreCase) Then Return True
            If IsPhotoLibraryName(name) Then Return True
            Return String.Equals(name, ".Trash", StringComparison.OrdinalIgnoreCase) OrElse
                   name.StartsWith(".Trash-", StringComparison.OrdinalIgnoreCase)
        End Function

        Private Shared Function IsPhotoLibraryName(name As String) As Boolean
            Return PhotoLibraryEndings.Any(Function(ending) name.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>True, wenn der Pfad durch eine Mediathek von macOS fuehrt. Anders als in den
        ''' uebrigen Systemordnern liegen dort Originale, die Katalogzeilen koennen also Handarbeit
        ''' tragen und werden nie ohne Ansage entfernt.</summary>
        Public Shared Function IsInPhotoLibrary(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Return path.Split(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar).Any(AddressOf IsPhotoLibraryName)
        End Function

        ''' <summary>True, wenn irgendein Stueck des Pfads ein Systemordner ist
        ''' (<see cref="IsSystemFolderName"/>). Reine Zeichenkettenarbeit, fuer Katalogzeilen und
        ''' gemerkte Treffer, die nicht aus einem Ordnerlauf kommen.</summary>
        Public Shared Function IsInSystemFolder(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            For Each segment In path.Split(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                If IsSystemFolderName(segment) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Papierkorb (<see cref="IsTrashFolder"/>) oder Systemordner
        ''' (<see cref="IsInSystemFolder"/>): was in keine Trefferliste, keinen Katalog und keine
        ''' Ordnerliste gehoert.</summary>
        Public Shared Function IsTrashOrSystemFolder(path As String) As Boolean
            Return IsTrashFolder(path) OrElse IsInSystemFolder(path) OrElse IsInDataFolder(path)
        End Function

        ''' <summary>Liegt der Pfad im Datenordner von FerrumPix (AppFolders.DataRoot) oder im
        ''' Speicher der Vorschaubilder (ThumbnailCacheService.CurrentCacheRoot)? Dann ist er nie ein
        ''' Foto: nie im Ordnerbaum, in keiner Trefferliste, in keinem Katalog, auch nicht mit
        ''' "Versteckte Ordner anzeigen".
        '''
        ''' WARUM: liegt der Datenordner in einem Ordner, den die Galerie mit "Bilder aus Unterordnern
        ''' zeigen" oder der Katalogindex durchlaeuft (ein selbst gewaehlter Ort auf D:\, unter Windows
        ''' bis 0.9.98-2 auch AppData), wuerden die Kacheln selbst als Bilder gelistet und bekaemen
        ''' eigene Kacheln, in einem neuen Unterordner des Speichers, der beim naechsten Durchgang
        ''' wieder gelistet wird. Der Speicher wuechse mit jedem Durchgang.
        '''
        ''' Reine Zeichenkettenarbeit gegen zwei feste Orte. Ein Datenordner ist bei der Wahl leer
        ''' oder schon einer (AppFolders.ValidateNewDataFolder), Fotos liegen darin also nicht.</summary>
        Public Shared Function IsInDataFolder(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) OrElse path.Contains("://", StringComparison.Ordinal) Then Return False
            Try
                Dim dataRoot = AppFolders.DataRoot
                If Not String.IsNullOrEmpty(dataRoot) AndAlso PathIdentity.IsAncestorOrSelf(dataRoot, path) Then Return True
                Dim cacheRoot = ThumbnailCacheService.CurrentCacheRoot
                If Not String.IsNullOrEmpty(cacheRoot) AndAlso PathIdentity.IsAncestorOrSelf(cacheRoot, path) Then Return True
            Catch
            End Try
            Return False
        End Function

        ''' <summary>True fuer einen Papierkorb des Systems - den je Datentraeger (".Trash-1000",
        ''' ".Trash") ebenso wie den des Benutzers (~/.local/share/Trash).
        '''
        ''' Was dort liegt, hat jemand bewusst weggeworfen. Es gehoert in keine Trefferliste, und
        ''' anfassen laesst es sich ohnehin nicht: Loeschen und Verschieben sind fuer versteckte
        ''' Pfade gesperrt.</summary>
        Public Shared Function IsTrashFolder(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Try
                Dim segments = NormalizePath(path).Split(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                For Each segment In segments
                    If String.Equals(segment, "Trash", StringComparison.OrdinalIgnoreCase) Then Return True
                    If segment.StartsWith(".Trash", StringComparison.OrdinalIgnoreCase) Then Return True
                    ' Der Papierkorb von Windows, damit die Regel auf jedem System dasselbe meint.
                    If String.Equals(segment, "$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) Then Return True
                    If String.Equals(segment, "RECYCLER", StringComparison.OrdinalIgnoreCase) Then Return True
                    ' Die Papierkoerbe der NAS (Synology "#recycle", QNAP "@Recycle") und von macOS
                    ' auf fremden Laufwerken (".Trashes"). Sie sind zugleich Systemordner
                    ' (IsSystemFolderName); als Papierkorb behalten ihre Katalogzeilen aber die
                    ' Regel "geloescht wird nur ueber Datenbank bereinigen".
                    If String.Equals(segment, "#recycle", StringComparison.OrdinalIgnoreCase) Then Return True
                    If String.Equals(segment, "@Recycle", StringComparison.OrdinalIgnoreCase) Then Return True
                Next
            Catch
            End Try
            Return False
        End Function

        ''' <summary>True, wenn irgendein ORDNER im Pfad mit einem Punkt beginnt.
        '''
        ''' Der sparsame Bruder von <see cref="IsHiddenPath"/>: reine Zeichenkettenarbeit, kein
        ''' Griff auf die Platte, und der Dateiname selbst bleibt aussen vor. Gedacht fuer
        ''' Durchlaeufe ueber tausende Katalogeintraege, wo ein zusaetzliches File.GetAttributes je
        ''' Eintrag spuerbar waere.</summary>
        Public Shared Function IsInHiddenFolder(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Try
                Dim normalized = NormalizePath(path)
                Dim home = NormalizePath(PersonalFolder)
                Dim relative = If(IsAncestorOrSelf(home, normalized),
                                  normalized.Substring(home.Length).TrimStart(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar),
                                  normalized)
                Dim segments = relative.Split(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
                ' Das letzte Stueck ist der Dateiname - eine Datei ".xmp" macht keinen Ordner versteckt.
                For i = 0 To segments.Length - 2
                    If segments(i).StartsWith(".", StringComparison.Ordinal) Then Return True
                Next
            Catch
            End Try
            Return False
        End Function

        Public Shared Function IsHiddenPath(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Try
                Dim normalized = NormalizePath(path)
                Dim home = NormalizePath(PersonalFolder)
                Dim relative = If(IsAncestorOrSelf(home, normalized),
                                  normalized.Substring(home.Length).TrimStart(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar),
                                  normalized)
                If relative.Split(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar).
                    Any(Function(part) part.StartsWith(".", StringComparison.Ordinal)) Then Return True

                If File.Exists(path) OrElse Directory.Exists(path) Then
                    Return (File.GetAttributes(path) And FileAttributes.Hidden) = FileAttributes.Hidden
                End If
            Catch
            End Try
            Return False
        End Function

        ''' <summary>Ist dieser EINE Ordner versteckt? Ein Punkt am Anfang des Namens oder das
        ''' Merkmal "versteckt" des Dateisystems. Unter Windows sind das AppData und die alten
        ''' Verknuepfungen im Benutzerordner ("Application Data", "Cookies"), unter macOS die Ordner
        ''' mit dem Finder-Merkmal.
        '''
        ''' BEWUSST NICHT das Merkmal "System": der Explorer zeigt solche Ordner, und Windows setzt es
        ''' auch an gewoehnliche Ordner mit eigenem Symbol. Ein Fotoordner verschwaende sonst.
        '''
        ''' <paramref name="attributes"/> kommt aus einem Ordnerlauf (DirectoryInfo), der die
        ''' Merkmale ohnehin mitliefert. Ein ungueltiger Wert (-1, der Ordner fehlt) zaehlt nur den
        ''' Namen.</summary>
        Public Shared Function IsHiddenFolderEntry(name As String, attributes As FileAttributes) As Boolean
            If String.IsNullOrEmpty(name) Then Return False
            If name.StartsWith("."c) Then Return True
            If CInt(attributes) = -1 Then Return False
            Return (attributes And FileAttributes.Hidden) = FileAttributes.Hidden
        End Function

        ''' <summary>Dasselbe mit dem ganzen Pfad. Unter macOS traegt /Volumes das Merkmal "versteckt"
        ''' und haelt jedes externe Laufwerk; am Merkmal allein fehlte es im Ordnerbaum, und keine
        ''' externe Platte war zu erreichen.</summary>
        Public Shared Function IsHiddenFolderAt(folderPath As String, attributes As FileAttributes, isMacOS As Boolean) As Boolean
            Dim trimmed = If(folderPath, "").TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            If isMacOS AndAlso String.Equals(trimmed, MacVolumesFolder, StringComparison.OrdinalIgnoreCase) Then Return False
            Return IsHiddenFolderEntry(IO.Path.GetFileName(trimmed), attributes)
        End Function

        ''' <summary>Der Ordner, in dem macOS die Laufwerke einhaengt.</summary>
        Private Const MacVolumesFolder As String = "/Volumes"

        ''' <summary>Gemerkte Merkmale je Ordner fuer <see cref="IsHiddenFolder"/>. Der Katalog
        ''' fragt je Bild, und ein Ordner hat viele Bilder; das Merkmal aendert sich praktisch nie.</summary>
        Private Shared ReadOnly _hiddenFolderCache As New ConcurrentDictionary(Of String, Boolean)(PathIdentity.Comparer)

        ''' <summary>Ist dieser EINE Ordner versteckt (<see cref="IsHiddenFolderEntry"/>)? Liest die
        ''' Merkmale von der Platte und merkt sie sich. Ein fehlender Ordner zaehlt nur mit seinem
        ''' Namen, die Wurzel eines Laufwerks nie: Windows fuehrt sie selbst als versteckt.</summary>
        Public Shared Function IsHiddenFolder(folderPath As String) As Boolean
            If String.IsNullOrEmpty(folderPath) Then Return False
            Dim trimmed = folderPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Dim name = IO.Path.GetFileName(trimmed)
            If String.IsNullOrEmpty(name) Then Return False
            If name.StartsWith("."c) Then Return True
            Dim known As Boolean
            If _hiddenFolderCache.TryGetValue(trimmed, known) Then Return known
            ' Gemerkt wird nur, was sich lesen liess. Ein Ordner, der beim ersten Fragen fehlt und
            ' spaeter versteckt angelegt wird, bliebe sonst fuer die ganze Sitzung sichtbar.
            ' DirectoryInfo statt File.GetAttributes: ein fehlender Ordner gibt -1 statt einer
            ' Ausnahme, und der Katalog fragt je Bild, auch nach Bildern laengst geloeschter Ordner.
            Dim attributes As FileAttributes
            Try
                attributes = New DirectoryInfo(trimmed).Attributes
            Catch
                Return False
            End Try
            If CInt(attributes) = -1 Then Return False
            Dim hidden = IsHiddenFolderAt(trimmed, attributes, OperatingSystem.IsMacOS())
            _hiddenFolderCache(trimmed) = hidden
            Return hidden
        End Function

        ''' <summary>Vergisst die gemerkten Merkmale. Fuer den Pruefstand und fuer das Aufraeumen
        ''' beim Start, das mit frischen Merkmalen arbeiten soll.</summary>
        Public Shared Sub ClearHiddenFolderCache()
            _hiddenFolderCache.Clear()
        End Sub

        ''' <summary>Liegt die Datei in einem versteckten Ordner, mit den Merkmalen der Platte
        ''' (<see cref="IsHiddenFolder"/>)? Gezaehlt werden nur die Ordner UNTERHALB einer Grenze:
        ''' eines ueberwachten Ordners, eines festen Fotoordners, des persoenlichen Ordners und der
        ''' Wurzel des Laufwerks. Was der Nutzer ausdruecklich eingetragen hat, ist nie versteckt,
        ''' auch wenn es selbst oder ein Ordner darueber das Merkmal traegt.
        '''
        ''' Server- und Pseudopfade ("immich://") liegen in keinem Ordner.</summary>
        Public Shared Function IsInHiddenFolderOnDisk(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) OrElse filePath.Contains("://", StringComparison.Ordinal) Then Return False
            Dim folder As String
            Try
                folder = IO.Path.GetDirectoryName(VariantKey.FileOf(filePath))
            Catch
                Return False
            End Try
            Return IsHiddenFolderChain(folder)
        End Function

        ''' <summary>Ist der Ordner selbst oder einer ueber ihm versteckt, bis zur naechsten Grenze
        ''' (siehe <see cref="IsInHiddenFolderOnDisk"/>)?</summary>
        Public Shared Function IsHiddenFolderChain(folderPath As String) As Boolean
            Return IsHiddenFolderChainWithin(folderPath, HiddenCheckBoundaries())
        End Function

        ''' <summary>Der Gang nach oben fuer <see cref="IsHiddenFolderChain"/>, mit den Grenzen als
        ''' Angabe, damit der Pruefstand die von macOS auf jedem System pruefen kann.</summary>
        Public Shared Function IsHiddenFolderChainWithin(folderPath As String, boundaries As IReadOnlyList(Of String)) As Boolean
            If String.IsNullOrWhiteSpace(folderPath) OrElse folderPath.Contains("://", StringComparison.Ordinal) Then Return False
            Dim current = folderPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            While Not String.IsNullOrEmpty(current)
                If boundaries.Any(Function(b) PathIdentity.AreSame(b, current)) Then Return False
                Dim parent As String
                Try
                    parent = IO.Path.GetDirectoryName(current)
                Catch
                    Return False
                End Try
                ' Die Wurzel des Laufwerks: ihr Merkmal zaehlt nicht.
                If String.IsNullOrEmpty(parent) Then Return False
                If IsHiddenFolder(current) Then Return True
                current = parent
            End While
            Return False
        End Function

        ''' <summary>Ordner, die macOS nur im Finder ausblendet, deren INHALT er aber zeigt:
        ''' /Volumes traegt das Merkmal "versteckt" und haelt jedes externe Laufwerk, und in der
        ''' ebenfalls versteckten Library liegen iCloud Drive ("Mobile Documents") und die Ordner
        ''' anderer Cloudspeicher ("CloudStorage"). Ohne sie als Grenze galt jedes Bild dort als
        ''' versteckt und kam nie in den Katalog: kein Ort auf der Karte, und Bewertung, Favorit und
        ''' Stichwoerter gingen verloren.</summary>
        Public Shared Function MacVisibleRoots(personalFolder As String) As IReadOnlyList(Of String)
            Dim result As New List(Of String) From {MacVolumesFolder}
            If Not String.IsNullOrEmpty(personalFolder) Then
                Dim library = IO.Path.Combine(personalFolder, "Library")
                result.Add(IO.Path.Combine(library, "Mobile Documents"))
                result.Add(IO.Path.Combine(library, "CloudStorage"))
            End If
            Return result
        End Function

        ''' <summary>Der Ordner, unter dem macOS die Cloudspeicher anderer Anbieter ablegt, je Konto ein
        ''' Unterordner "Anbieter-Konto".</summary>
        Public Shared Function MacCloudStorageFolder(personalFolder As String) As String
            Return IO.Path.Combine(personalFolder, "Library", "CloudStorage")
        End Function

        ''' <summary>Die Cloudspeicher, die unter macOS als eigene Eintraege im Ordnerbaum stehen: iCloud
        ''' Drive und die Unterordner von <see cref="MacCloudStorageFolder"/>. Sie liegen in der
        ''' ausgeblendeten Library und waeren sonst nicht zu erreichen. Der Name ist der Anbieter, der
        ''' Teil vor dem ersten Bindestrich; nur wenn ein Anbieter mehrfach vorkommt, steht das Konto
        ''' dabei. Ob es die Ordner gibt, prueft der Aufrufer. Ausserhalb von macOS leer.</summary>
        ''' <param name="cloudStorageNames">Die Namen der Unterordner von CloudStorage.</param>
        Public Shared Function MacCloudRoots(personalFolder As String, cloudStorageNames As IEnumerable(Of String),
                                             isMacOS As Boolean) As List(Of (Name As String, Path As String))
            Dim result As New List(Of (Name As String, Path As String))()
            If Not isMacOS OrElse String.IsNullOrEmpty(personalFolder) Then Return result
            result.Add(("iCloud Drive", IO.Path.Combine(personalFolder, "Library", "Mobile Documents", "com~apple~CloudDocs")))

            Dim accounts = If(cloudStorageNames, Enumerable.Empty(Of String)()).
                Where(Function(n) Not String.IsNullOrWhiteSpace(n) AndAlso Not n.StartsWith("."c)).
                OrderBy(Function(n) n, StringComparer.OrdinalIgnoreCase).
                Select(Function(n)
                           Dim dash = n.IndexOf("-"c)
                           Return (Folder:=n, Provider:=If(dash > 0, n.Substring(0, dash), n), Account:=If(dash > 0, n.Substring(dash + 1), ""))
                       End Function).ToList()
            For Each entry In accounts
                Dim several = accounts.Where(Function(a) String.Equals(a.Provider, entry.Provider, StringComparison.OrdinalIgnoreCase)).Count() > 1
                result.Add((If(several AndAlso entry.Account.Length > 0, $"{entry.Provider} ({entry.Account})", entry.Provider),
                            IO.Path.Combine(MacCloudStorageFolder(personalFolder), entry.Folder)))
            Next
            Return result
        End Function

        ''' <summary>Die Ordner, an denen <see cref="IsHiddenFolderChain"/> aufhoert: die
        ''' ueberwachten Ordner, die festen Fotoordner, der persoenliche Ordner und unter macOS die
        ''' Orte aus <see cref="MacVisibleRoots"/>.</summary>
        Private Shared Function HiddenCheckBoundaries() As List(Of String)
            Dim result As New List(Of String)()
            If OperatingSystem.IsMacOS() Then result.AddRange(MacVisibleRoots(PersonalFolder))
            If Not String.IsNullOrEmpty(PersonalFolder) Then result.Add(PersonalFolder.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar))
            Try
                Dim watched = AppSettingsService.Load().CatalogWatchFolders
                If watched IsNot Nothing Then
                    For Each folder In watched
                        If Not String.IsNullOrWhiteSpace(folder) Then result.Add(folder.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar))
                    Next
                End If
            Catch
            End Try
            If FolderRoots.IsActive Then
                For Each root In FolderRoots.Roots
                    If Not String.IsNullOrWhiteSpace(root) Then result.Add(root.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar))
                Next
            End If
            Return result
        End Function

        Private Shared Function IsAncestorOrSelf(parentPath As String, childPath As String) As Boolean
            Dim parent = NormalizePath(parentPath)
            Dim child = NormalizePath(childPath)
            If String.IsNullOrEmpty(parent) OrElse String.IsNullOrEmpty(child) Then Return False
            Return child.Equals(parent, StringComparison.OrdinalIgnoreCase) OrElse
                   child.StartsWith(AppendDirectorySeparator(parent), StringComparison.OrdinalIgnoreCase)
        End Function

        Private Shared Function NormalizePath(path As String) As String
            If String.IsNullOrEmpty(path) Then Return ""
            Try
                Dim fullPath = IO.Path.GetFullPath(path)
                Dim root = IO.Path.GetPathRoot(fullPath)
                If String.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase) Then Return fullPath
                Return fullPath.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Catch
                Return path.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            End Try
        End Function

        Private Shared Function AppendDirectorySeparator(path As String) As String
            If path.EndsWith(IO.Path.DirectorySeparatorChar) OrElse path.EndsWith(IO.Path.AltDirectorySeparatorChar) Then Return path
            Return path & IO.Path.DirectorySeparatorChar
        End Function
    End Class

End Namespace
