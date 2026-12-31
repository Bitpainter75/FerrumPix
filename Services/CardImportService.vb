Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Threading
Imports ReactiveUI

Namespace Services

    ''' <summary>Eine Quelle zum Einlesen: ein Wechseldatentraeger (Speicherkarte, Kamera als
    ''' Laufwerk) oder ein beliebiger Ordner.</summary>
    Public Class ImportSource
        Public Property Path As String = ""
        Public Property Label As String = ""

        Public Overrides Function ToString() As String
            Return Label
        End Function
    End Class

    ''' <summary>Eine Datei der Quelle mit allem, was die Planung braucht.</summary>
    Public Class ImportCandidate
        Public Property SourcePath As String = ""
        Public Property Size As Long
        Public Property CapturedAt As DateTime
        Public Property IsRaw As Boolean
        ''' <summary>Das JPEG oder HEIF neben einer RAW mit demselben Namen im selben Ordner.</summary>
        Public Property IsRawPartner As Boolean
        ''' <summary>Kamera aus den EXIF-Daten, fuer den Platzhalter {camera}.</summary>
        Public Property Camera As String = ""
        ''' <summary>Aenderungszeit der Datei, fuer den Platzhalter {date:...}.</summary>
        Public Property ModifiedAt As DateTime
        ''' <summary>Liegt die Datei auf einem MTP-Geraet hinter kmtpd, dessen Speicher; sonst
        ''' Nothing. <see cref="SourcePath"/> ist dann die Adresse "mtp:/...".</summary>
        Public Property MtpStorage As MtpStorage
        ''' <summary>Der Pfad auf dem Speicher ("/DCIM/Camera/IMG_0001.jpg").</summary>
        Public Property MtpPath As String = ""
        ''' <summary>Stehen <see cref="CapturedAt"/> und <see cref="Camera"/> schon aus den EXIF-Daten
        ''' fest? Ein schnelles Lesen der Quelle setzt zunaechst nur die Aenderungszeit ein, siehe
        ''' <see cref="CardImportService.ResolveCaptureData"/>.</summary>
        Public Property CaptureResolved As Boolean
        ''' <summary>Hersteller und Modell einzeln aus den EXIF-Daten, fuer {make} und {model}.</summary>
        Public Property CameraMake As String = ""
        Public Property CameraModel As String = ""
        ''' <summary>Die Zahlen fuer {iso}, {aperture}, {focal}, {width} und {height}, wie beim
        ''' Stapel-Umbenennen (ExifService.LeadingNumberText); leer, wenn die Datei sie nicht traegt.</summary>
        Public Property Iso As String = ""
        Public Property Aperture As String = ""
        Public Property Focal As String = ""
        Public Property Width As String = ""
        Public Property Height As String = ""

        ''' <summary>Setzt nachgelesene Aufnahmedaten ein.</summary>
        Public Sub ApplyCaptureData(data As ImportCaptureData)
            If data Is Nothing Then Return
            CapturedAt = data.CapturedAt
            Camera = data.Camera
            CameraMake = data.Make
            CameraModel = data.Model
            Iso = data.Iso
            Aperture = data.Aperture
            Focal = data.Focal
            Width = data.Width
            Height = data.Height
            CaptureResolved = True
        End Sub
    End Class

    ''' <summary>Was aus den EXIF-Daten einer Datei fuer den Import zaehlt.</summary>
    Public NotInheritable Class ImportCaptureData
        Public Property CapturedAt As DateTime
        Public Property Camera As String = ""
        Public Property Make As String = ""
        Public Property Model As String = ""
        Public Property Iso As String = ""
        Public Property Aperture As String = ""
        Public Property Focal As String = ""
        Public Property Width As String = ""
        Public Property Height As String = ""
    End Class

    ''' <summary>Ein Aufnahmetag der Quelle; im Dialog an- und abwaehlbar.</summary>
    Public Class ImportDay
        Inherits ReactiveObject

        Public Property Day As Date
        Public Property Count As Integer
        Public Property Bytes As Long
        Public Property OnSelectionChanged As Action

        Private _isSelected As Boolean = True
        Public Property IsSelected As Boolean
            Get
                Return _isSelected
            End Get
            Set(value As Boolean)
                If _isSelected = value Then Return
                Me.RaiseAndSetIfChanged(_isSelected, value)
                OnSelectionChanged?.Invoke()
            End Set
        End Property

        ''' <summary>Setzt den Haken, OHNE den Rueckruf auszuloesen: fuer "Alle", "Keine" und "Nur der
        ''' letzte Tag", die viele Tage auf einmal umstellen und die Zusammenfassung danach EINMAL
        ''' neu rechnen lassen.</summary>
        Public Sub SetSelectedQuietly(value As Boolean)
            If _isSelected = value Then Return
            Me.RaiseAndSetIfChanged(_isSelected, value, NameOf(IsSelected))
        End Sub

        ''' <summary>Neue Zahlen, wenn die EXIF-Daten Dateien auf einen anderen Tag verschieben. Der
        ''' Haken bleibt, wie er ist.</summary>
        Public Sub UpdateTotals(newCount As Integer, newBytes As Long)
            If Count = newCount AndAlso Bytes = newBytes Then Return
            Count = newCount
            Bytes = newBytes
            Me.RaisePropertyChanged(NameOf(Label))
        End Sub

        Public ReadOnly Property Label As String
            Get
                Return String.Format(CultureInfo.CurrentCulture, LocalizationService.T("{0}: {1} Dateien, {2}"),
                                     Day.ToString("D", CultureInfo.CurrentUICulture), Count, CardImportService.FormatBytes(Bytes))
            End Get
        End Property
    End Class

    ''' <summary>Ein Ziel zur Auswahl im Import-Dialog: Anzeige und Vorlage.</summary>
    Public Class ImportTargetChoice
        Public Property Pattern As String = ""
        Public Property Label As String = ""
        ''' <summary>Leer fuer eine Vorlage; "Current" und "LastSaved" fuer die beiden Ordner, die
        ''' Speichern unter und die Stapelfunktionen schon vorher als Knoepfe kannten.</summary>
        Public Property Kind As String = ""

        Public Overrides Function ToString() As String
            Return Label
        End Function
    End Class

    ''' <summary>Was beim Einlesen herauskam.</summary>
    Public Class ImportResult
        Public Property Copied As Integer
        ''' <summary>Lag schon bytegleich im Ziel und wurde nicht noch einmal kopiert.</summary>
        Public Property AlreadyPresent As Integer
        Public Property Failed As New List(Of String)()
        Public Property Cancelled As Boolean
        ''' <summary>Der Ordner der ersten kopierten (oder vorhandenen) Datei, zum Hinspringen.</summary>
        Public Property FirstTargetFolder As String = ""
        ''' <summary>Die Dateien, die der Lauf am Hauptziel NEU angelegt hat, mit ihrem Pfad dort.
        ''' Schon Vorhandenes und die Kopien der Sicherung stehen nicht darin; was vor einem Abbruch
        ''' ankam, schon.</summary>
        Public Property NewFiles As New List(Of String)()
        ''' <summary>Steht der Lauf als letzter Import im Katalog? Siehe
        ''' <see cref="CardImportService.RunAndRecord"/>.</summary>
        Public Property Recorded As Boolean
        ''' <summary>Warum der Lauf vor dem Ende angehalten hat; None, wenn er durchlief oder
        ''' abgebrochen wurde.</summary>
        Public Property StopReason As ImportStopReason
        ''' <summary>Der Ordner zu <see cref="StopReason"/>: Quelle, Ziel oder Sicherung.</summary>
        Public Property StoppedAt As String = ""
        ''' <summary>Was beim Anhalten noch ausstand, samt der Datei, an der es sich zeigte.</summary>
        Public Property Remaining As Integer

        Friend Sub StopRun(reason As ImportStopReason, folder As String, pending As Integer)
            StopReason = reason
            StoppedAt = folder
            Remaining = pending
            DiagnosticLogService.LogAlways("Import.Stopped", $"{reason}: {folder}, {pending} offen")
        End Sub
    End Class

    ''' <summary>
    ''' Liest Bilder von einer Speicherkarte oder einem Ordner in den Bestand ein.
    '''
    ''' DIE ZUSAGEN, in dieser Reihenfolge:
    ''' <list type="number">
    ''' <item>Die Quelle wird nur gelesen. Es wird dort nichts geloescht, umbenannt oder
    ''' angelegt.</item>
    ''' <item>Im Ziel wird NIE eine vorhandene Datei ersetzt. Liegt dort schon dieselbe Datei
    ''' (gleiche Groesse und gleiche Pruefsumme), zaehlt sie als vorhanden; liegt dort eine andere mit
    ''' demselben Namen, bekommt die neue einen Zusatz (_1, _2, ...). Den Zusatz bekommen die
    ''' Dateien einer Gruppe gemeinsam (gleicher Ordner der Quelle, gleicher Name ohne Endung, und
    ''' im Ziel gleicher Ordner und gleicher erzeugter Name): eine RAW und ihr JPEG bleiben so ein
    ''' Paar, auch wenn nur einer der beiden Namen belegt ist, siehe
    ''' <see cref="GroupSuffixPlanner"/>.</item>
    ''' <item>Unter ihrem Namen erscheint eine Datei erst, wenn sie vollstaendig und geprueft ist.
    ''' Kopiert wird in eine versteckte Zwischendatei daneben, auf die Platte gezwungen, dann noch
    ''' einmal gelesen, wo es geht vom Datentraeger statt aus dem Zwischenspeicher des Systems
    ''' (<see cref="DiskReadback"/>), und mit der Pruefsumme (SHA-256) der Quelle verglichen, die beim Lesen
    ''' gerechnet wurde. Erst danach bekommt sie ihren Namen, und zwar ohne Ueberschreiben. Bricht der
    ''' Lauf ab, auch durch das Beenden der Anwendung, bleibt hoechstens eine Zwischendatei liegen, nie eine
    ''' halbe Datei unter echtem Namen; uebrig gebliebene raeumt der naechste Lauf in den Zielordnern weg.</item>
    ''' <item>Vor dem Kopieren wird der freie Platz geprueft.</item>
    ''' <item>Ist Quelle, Ziel oder Sicherung unterwegs weg oder voll, haelt der Lauf an und nennt den
    ''' Grund (<see cref="ImportResult.StopReason"/>). Eine einzelne Datei, die scheitert, zaehlt als
    ''' fehlgeschlagen, und es geht weiter, siehe <see cref="CardImportReachability"/>.</item>
    ''' </list>
    '''
    ''' Die Aenderungszeit der Kopie ist die der Quelle, damit Sortierung und Katalog die Aufnahme
    ''' so sehen wie auf der Karte. Die Aufnahmezeit fuer die Unterordner kommt aus den EXIF-Daten,
    ''' ersatzweise aus der Aenderungszeit.
    '''
    ''' Das Lesen der Quelle geht in zwei Stufen, damit Tage und Optionen auch bei einer grossen
    ''' Karte sofort dastehen: zuerst nur die Ordnerliste (Name, Groesse, Aenderungszeit, die eine
    ''' Kamera beim Fotografieren setzt), dann die EXIF-Daten Datei fuer Datei. Der Lauf liest sie fuer
    ''' jede Datei nach, die noch keine hat, bevor er ihren Zielordner bestimmt.
    ''' </summary>
    Public NotInheritable Class CardImportService

        ''' Endung der Zwischendateien; der Name beginnt mit einem Punkt und ist damit versteckt.
        Private Const PartSuffix As String = ".ferrumpix-import"

        ''' Zwischendateien, die aelter sind, gelten als Rest eines abgebrochenen Laufs.
        Private Shared ReadOnly StalePartAge As TimeSpan = TimeSpan.FromHours(1)

        Private Sub New()
        End Sub

        ''' <summary>Eingehaengte Wechseldatentraeger und angeschlossene Geraete. Unter Linux die
        ''' Einhaengeorte unter /run/media und /media des Benutzers, dazu die Telefone und Kameras, die
        ''' gvfs einhaengt (MTP und PTP), und die Speicher der Geraete, die kmtpd unter KDE haelt
        ''' (<see cref="MtpSession"/>). Unter macOS /Volumes ohne das Systemlaufwerk, unter Windows die
        ''' Laufwerke vom Typ "Wechseldatentraeger". Datentraeger mit einem DCIM-Ordner stehen vorn und
        ''' zeigen gleich auf ihn. Ein traeges Geraet braucht dafuer Sekunden, der Aufruf gehoert also
        ''' nicht auf den UI-Faden.</summary>
        Public Shared Function DetectSources() As List(Of ImportSource)
            Dim roots As New List(Of (Path As String, Name As String))()
            Try
                If OperatingSystem.IsWindows() Then
                    For Each drive In DriveInfo.GetDrives()
                        If drive.DriveType = DriveType.Removable AndAlso drive.IsReady Then roots.Add((drive.RootDirectory.FullName, ""))
                    Next
                ElseIf OperatingSystem.IsMacOS() Then
                    If Directory.Exists("/Volumes") Then
                        For Each volume In Directory.GetDirectories("/Volumes")
                            If Not IsMacSystemVolume(volume) Then roots.Add((volume, ""))
                        Next
                    End If
                Else
                    Dim user = Environment.UserName
                    For Each parent In {"/run/media/" & user, "/media/" & user, "/media"}
                        If Not Directory.Exists(parent) Then Continue For
                        For Each volume In Directory.GetDirectories(parent)
                            If String.Equals(volume, "/media/" & user, StringComparison.Ordinal) Then Continue For
                            If Not roots.Any(Function(r) r.Path = volume) Then roots.Add((volume, ""))
                        Next
                    Next
                    roots.AddRange(GvfsDeviceRoots(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")))
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Import.DetectSources", ex)
            End Try

            Dim result As New List(Of ImportSource)()
            For Each root In roots
                Dim dcim = Path.Combine(root.Path, "DCIM")
                Dim hasDcim = Directory.Exists(dcim)
                Dim name = root.Name
                If String.IsNullOrEmpty(name) Then name = Path.GetFileName(root.Path.TrimEnd(Path.DirectorySeparatorChar))
                If String.IsNullOrEmpty(name) Then name = root.Path
                result.Add(New ImportSource With {
                    .Path = If(hasDcim, dcim, root.Path),
                    .Label = If(hasDcim, name & "  (DCIM)", name)})
            Next
            If OperatingSystem.IsLinux() Then result.AddRange(MtpSources())
            Return result.OrderByDescending(Function(s) s.Path.EndsWith("DCIM", StringComparison.OrdinalIgnoreCase)).ToList()
        End Function

        ''' <summary>Was gvfs unter <c>$XDG_RUNTIME_DIR/gvfs</c> an Geraeten einhaengt. Ein MTP-Geraet
        ''' ("mtp:host=...") traegt seine Speicher als Unterordner, und jeder Speicher wird eine eigene
        ''' Quelle; eine Kamera ueber PTP ("gphoto2:host=...") ist selbst die Quelle. Der Name kommt aus
        ''' dem Teil nach "host=", mit Leerzeichen statt Unterstrichen.</summary>
        Public Shared Function GvfsDeviceRoots(runtimeDir As String) As List(Of (Path As String, Name As String))
            Dim result As New List(Of (Path As String, Name As String))()
            If String.IsNullOrEmpty(runtimeDir) Then Return result
            Dim gvfs = Path.Combine(runtimeDir, "gvfs")
            Try
                If Not Directory.Exists(gvfs) Then Return result
                For Each mount In Directory.GetDirectories(gvfs).OrderBy(Function(d) d, StringComparer.Ordinal)
                    Dim mountName = Path.GetFileName(mount)
                    Dim isMtp = mountName.StartsWith("mtp:", StringComparison.OrdinalIgnoreCase)
                    Dim isPtp = mountName.StartsWith("gphoto2:", StringComparison.OrdinalIgnoreCase)
                    If Not isMtp AndAlso Not isPtp Then Continue For
                    Dim host = mountName.IndexOf("host=", StringComparison.OrdinalIgnoreCase)
                    Dim deviceName = If(host >= 0, mountName.Substring(host + 5), mountName).Replace("_"c, " "c).Trim()
                    If isPtp Then
                        result.Add((mount, deviceName))
                        Continue For
                    End If
                    For Each storage In Directory.GetDirectories(mount).OrderBy(Function(d) d, StringComparer.Ordinal)
                        result.Add((storage, deviceName & " / " & Path.GetFileName(storage)))
                    Next
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Import.GvfsDevices", ex)
            End Try
            Return result
        End Function

        ''' <summary>Die Speicher der Geraete, die kmtpd haelt, je als Quelle "mtp:/Geraet/Speicher",
        ''' mit DCIM, wenn es den Ordner gibt. Nach DCIM wird nur mit dem kurzen Zeitlimit gefragt;
        ''' antwortet ein Speicher nicht rechtzeitig, steht er ohne DCIM da.</summary>
        Private Shared Function MtpSources() As List(Of ImportSource)
            Dim result As New List(Of ImportSource)()
            Try
                Using session = MtpSession.TryOpen()
                    If session Is Nothing Then Return result
                    For Each storage In session.ListStorages()
                        Dim top As List(Of MtpEntry) = Nothing
                        Try
                            top = session.ListFolder(storage, "/", quick:=True)
                        Catch ex As Exception
                            DiagnosticLogService.LogException("Import.MtpSources", ex)
                        End Try
                        Dim hasDcim = top IsNot Nothing AndAlso top.Any(Function(e) e.IsFolder AndAlso e.Name = "DCIM")
                        Dim label = storage.DeviceName & " / " & storage.StorageName
                        result.Add(New ImportSource With {
                            .Path = If(hasDcim, storage.Address & "/DCIM", storage.Address),
                            .Label = If(hasDcim, label & "  (DCIM)", label)})
                    Next
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Import.MtpSources", ex)
            End Try
            Return result
        End Function

        Private Shared Function IsMacSystemVolume(volume As String) As Boolean
            Try
                Dim info = New DirectoryInfo(volume)
                ' Das Startlaufwerk steht als Verweis auf "/" in /Volumes.
                If info.LinkTarget IsNot Nothing AndAlso info.LinkTarget = "/" Then Return True
                Return String.Equals(info.Name, "Macintosh HD", StringComparison.OrdinalIgnoreCase)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Alle Medien unter <paramref name="root"/>, ohne versteckte Ordner und ohne die
        ''' Systemordner von NAS und Betriebssystem (FileOperationPolicy.IsSystemFolderName); mit
        ''' <paramref name="includeSubfolders"/> auch in allen Unterordnern (ab Werk, eine Karte legt ihre
        ''' Bilder in DCIM/100XXXXX ab). Liest je Datei nur die Aufnahmedaten, und mit
        ''' <paramref name="readCaptureData"/> = False nicht einmal die: dann steht die Aenderungszeit
        ''' als Aufnahmezeit, und <see cref="ResolveCaptureData"/> liest die EXIF-Daten nach.</summary>
        Public Shared Function Scan(root As String, token As CancellationToken, Optional includeSubfolders As Boolean = True,
                                    Optional readCaptureData As Boolean = True) As List(Of ImportCandidate)
            If MtpSession.IsAddress(root) Then Return ScanMtp(root, token, includeSubfolders)
            Dim result As New List(Of ImportCandidate)()
            If String.IsNullOrWhiteSpace(root) OrElse Not Directory.Exists(root) Then Return result
            Dim pending As New Stack(Of String)()
            pending.Push(root)
            While pending.Count > 0
                token.ThrowIfCancellationRequested()
                Dim folder = pending.Pop()
                Try
                    If includeSubfolders Then
                        For Each subfolder In Directory.EnumerateDirectories(folder)
                            Dim subfolderName = Path.GetFileName(subfolder)
                            ' Versteckte und die Systemordner von NAS und Betriebssystem ("@eaDir"
                            ' mit den Vorschauen des NAS, "#snapshot") gehen nicht mit.
                            If subfolderName.StartsWith("."c) OrElse FileOperationPolicy.IsSystemFolderName(subfolderName) Then Continue For
                            pending.Push(subfolder)
                        Next
                    End If
                    For Each file In Directory.EnumerateFiles(folder)
                        token.ThrowIfCancellationRequested()
                        If Path.GetFileName(file).StartsWith("."c) OrElse Not MediaFileTypes.IsDisplayable(file) Then Continue For
                        Dim info As New FileInfo(file)
                        Dim candidate As New ImportCandidate With {
                            .SourcePath = file,
                            .Size = info.Length,
                            .CapturedAt = info.LastWriteTime,
                            .ModifiedAt = info.LastWriteTime,
                            .IsRaw = RawPreviewService.IsCameraRaw(file)}
                        If readCaptureData Then candidate.ApplyCaptureData(CaptureDataOf(file, info))
                        result.Add(candidate)
                    Next
                Catch ex As OperationCanceledException
                    Throw
                Catch ex As Exception
                    DiagnosticLogService.LogException("Import.Scan", ex)
                End Try
            End While
            Return Ordered(MarkRawPartners(result))
        End Function

        ''' <summary>Wie <see cref="Scan"/>, aber auf einem Geraet hinter kmtpd. Gelesen wird nur die
        ''' Ordnerliste: Name, Groesse und Aenderungszeit, ohne die Dateien selbst. Die Aufnahmezeit
        ''' ist hier deshalb die Aenderungszeit, die ein Telefon beim Fotografieren setzt; die EXIF-Daten
        ''' liest erst der Lauf aus der geholten Datei (siehe <see cref="Run"/>).</summary>
        Private Shared Function ScanMtp(address As String, token As CancellationToken, includeSubfolders As Boolean) As List(Of ImportCandidate)
            Dim result As New List(Of ImportCandidate)()
            Using session = MtpSession.TryOpen()
                If session Is Nothing Then Return result
                Dim storage As MtpStorage = Nothing
                Dim rootPath = ""
                If Not session.TryResolve(address, storage, rootPath) Then Return result
                Dim pending As New Stack(Of String)()
                pending.Push(rootPath)
                While pending.Count > 0
                    token.ThrowIfCancellationRequested()
                    Dim folder = pending.Pop()
                    Dim entries As List(Of MtpEntry)
                    Try
                        entries = session.ListFolder(storage, folder)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Import.ScanMtp", ex)
                        Continue While
                    End Try
                    If entries Is Nothing Then Continue While
                    For Each entry In entries
                        If entry.Name.StartsWith("."c) Then Continue For
                        Dim entryPath = folder.TrimEnd("/"c) & "/" & entry.Name
                        If entry.IsFolder Then
                            If includeSubfolders AndAlso Not FileOperationPolicy.IsSystemFolderName(entry.Name) Then pending.Push(entryPath)
                            Continue For
                        End If
                        If Not MediaFileTypes.IsDisplayable(entry.Name) Then Continue For
                        result.Add(New ImportCandidate With {
                            .SourcePath = storage.Address & entryPath,
                            .Size = entry.Size,
                            .CapturedAt = entry.ModifiedAt,
                            .ModifiedAt = entry.ModifiedAt,
                            .IsRaw = RawPreviewService.IsCameraRaw(entry.Name),
                            .MtpStorage = storage,
                            .MtpPath = entryPath,
                            .CaptureResolved = True})
                    Next
                End While
            End Using
            Return Ordered(MarkRawPartners(result))
        End Function

        Private Shared Function Ordered(candidates As List(Of ImportCandidate)) As List(Of ImportCandidate)
            Return candidates.OrderBy(Function(c) c.CapturedAt).ThenBy(Function(c) c.SourcePath, StringComparer.Ordinal).ToList()
        End Function

        ''' <summary>Die Begleitdatei einer RAW: gleicher Ordner, gleicher Name, JPEG oder HEIF.</summary>
        Private Shared Function MarkRawPartners(result As List(Of ImportCandidate)) As List(Of ImportCandidate)
            Dim rawStems As New HashSet(Of String)(PathIdentity.Comparer)
            For Each candidate In result.Where(Function(c) c.IsRaw)
                rawStems.Add(StemOf(candidate.SourcePath))
            Next
            For Each candidate In result
                If candidate.IsRaw Then Continue For
                Dim ext = Path.GetExtension(candidate.SourcePath).ToLowerInvariant()
                If (ext = ".jpg" OrElse ext = ".jpeg" OrElse ext = ".heic" OrElse ext = ".heif" OrElse ext = ".hif") AndAlso
                   rawStems.Contains(StemOf(candidate.SourcePath)) Then candidate.IsRawPartner = True
            Next
            Return result
        End Function

        Private Shared Function StemOf(filePath As String) As String
            Return Path.Combine(If(Path.GetDirectoryName(filePath), ""), Path.GetFileNameWithoutExtension(filePath))
        End Function

        ''' <summary>Aufnahmezeit (ersatzweise Aenderungszeit), Kamera, Hersteller und Modell.</summary>
        Private Shared Function CaptureDataOf(file As String, info As FileInfo) As ImportCaptureData
            Dim data As New ImportCaptureData With {.CapturedAt = info.LastWriteTime}
            Try
                Dim exif = ExifService.ReadExif(file)
                data.Camera = If(exif?.Camera, "").Trim()
                data.Make = If(exif?.CameraMake, "").Trim()
                data.Model = If(exif?.CameraModel, "").Trim()
                ' Wie beim Stapel-Umbenennen: die reine Zahl, die Brennweite als Kleinbild-Aequivalent.
                data.Iso = ExifService.LeadingNumberText(exif?.ISO)
                data.Aperture = ExifService.LeadingNumberText(exif?.Aperture)
                data.Focal = ExifService.LeadingNumberText(ExifService.GetComparableFocalLength(exif))
                data.Width = ExifService.LeadingNumberText(exif?.ImageWidth)
                data.Height = ExifService.LeadingNumberText(exif?.ImageHeight)
                Dim taken = ExifService.ParseExifDateTime(exif?.DateTaken)
                If taken.HasValue Then data.CapturedAt = taken.Value
            Catch
            End Try
            Return data
        End Function

        ''' <summary>Der Zielordner einer Aufnahme nach dem Muster.</summary>
        Public Shared Function TargetFolderFor(targetRoot As String, pattern As String, capturedAt As DateTime) As String
            If String.IsNullOrWhiteSpace(pattern) Then Return targetRoot
            Dim parts = pattern.Split("/"c).Where(Function(p) p.Length > 0).
                Select(Function(p) capturedAt.ToString(p, LocalizationService.NameCulture)).ToArray()
            Return Path.Combine({targetRoot}.Concat(parts).ToArray())
        End Function

        ''' <summary>Der Zielordner einer Aufnahme. Traegt das Ziel Platzhalter, legt die Vorlage den
        ''' ganzen Weg fest und das Muster der Unterordner gilt nicht; ein schlichter Ordner bekommt
        ''' die Unterordner nach dem Muster.</summary>
        Public Shared Function TargetFolderFor(target As String, pattern As String, candidate As ImportCandidate,
                                               Optional job As String = "") As String
            If HasPlaceholders(target) Then Return ExpandTargetTemplate(target, candidate, job)
            Return TargetFolderFor(target, pattern, candidate.CapturedAt)
        End Function

        ''' <summary>Der Name, unter dem eine Aufnahme im Ziel erscheint. Eine leere Vorlage behaelt
        ''' den Namen der Quelle. Sonst dieselben Platzhalter wie fuer den Ordner, dazu {name} (Name
        ''' der Quelle ohne Endung) und ### als Zaehler mit so vielen Stellen, wie Rauten dastehen,
        ''' wie beim Stapel-Umbenennen. Die Endung der Quelle bleibt immer, sonst erkennte kein
        ''' Programm die Datei mehr. Ergibt die Vorlage nichts, gilt ebenfalls der Name der Quelle.</summary>
        ''' <param name="number">Die laufende Nummer fuer ###, siehe <see cref="NumbersByStem"/>.</param>
        Public Shared Function TargetFileNameFor(nameTemplate As String, candidate As ImportCandidate,
                                                 Optional job As String = "", Optional number As Integer = 1) As String
            Dim original = Path.GetFileName(If(candidate?.SourcePath, ""))
            If MtpSession.IsAddress(If(candidate?.SourcePath, "")) Then original = Path.GetFileName(If(candidate.MtpPath, original))
            Dim template = If(nameTemplate, "").Trim()
            If template.Length = 0 Then Return original
            Dim text = System.Text.RegularExpressions.Regex.Replace(template, "#+",
                Function(m) number.ToString(New String("0"c, m.Length), CultureInfo.InvariantCulture))
            text = text.Replace("{name}", Path.GetFileNameWithoutExtension(original))
            text = SafeSegment(ExpandCommon(text, candidate, job))
            If text.Length = 0 Then Return original
            Return text & Path.GetExtension(original)
        End Function

        ''' <summary>Die laufenden Nummern fuer ### in der Reihenfolge der Aufnahmen. Eine RAW und ihr
        ''' JPEG mit demselben Namen im selben Ordner bekommen dieselbe Nummer und bleiben so auch
        ''' im Ziel ein Paar.</summary>
        Public Shared Function NumbersByStem(candidates As IEnumerable(Of ImportCandidate)) As Dictionary(Of String, Integer)
            Dim numbers As New Dictionary(Of String, Integer)(PathIdentity.Comparer)
            For Each candidate In candidates
                Dim stem = StemOf(candidate.SourcePath)
                If Not numbers.ContainsKey(stem) Then numbers(stem) = numbers.Count + 1
            Next
            Return numbers
        End Function

        Private Shared Function NumberOf(numbers As Dictionary(Of String, Integer), candidate As ImportCandidate) As Integer
            Dim number As Integer
            If numbers IsNot Nothing AndAlso numbers.TryGetValue(StemOf(candidate.SourcePath), number) Then Return number
            Return 1
        End Function

        ''' <summary>Liest Aufnahmezeit und Kamera aus den EXIF-Daten, wenn ein schnelles Lesen der
        ''' Quelle sie offen gelassen hat. Eine Datei auf einem MTP-Geraet bekommt sie erst nach dem
        ''' Holen (siehe <see cref="FetchFromMtp"/>).</summary>
        Public Shared Function ReadCaptureData(candidate As ImportCandidate) As ImportCaptureData
            Return CaptureDataOf(candidate.SourcePath, New FileInfo(candidate.SourcePath))
        End Function

        ''' <summary>Setzt die EXIF-Daten einer Datei ein, die sie noch nicht hat.</summary>
        Public Shared Sub ResolveCaptureData(candidate As ImportCandidate)
            If candidate Is Nothing OrElse candidate.CaptureResolved OrElse candidate.MtpStorage IsNot Nothing Then Return
            candidate.ApplyCaptureData(ReadCaptureData(candidate))
        End Sub

        Public Shared Function HasPlaceholders(target As String) As Boolean
            Return If(target, "").Contains("{"c)
        End Function

        ''' <summary>Loest eine Vorlage fuer eine Aufnahme auf. Dieselben Namen wie beim
        ''' Stapel-Umbenennen, damit es nur einen Dialekt gibt: {datetaken:FORMAT} (Aufnahmezeit,
        ''' ersatzweise Aenderungszeit), {date:FORMAT} (Aenderungszeit), {camera}, {make}, {model},
        ''' {iso}, {aperture}, {focal}, {width} und {height}; dazu fuer Ordner
        ''' {pictures} (Bilder-Ordner des Benutzers) und {home}, sowie {job}, der Auftrag aus dem
        ''' Dialog. Ein Wert, der selbst einen Schraegstrich traegt (eine Kamera "A/B"), wird dabei
        ''' entschaerft, damit er keine Ordnerebene erfindet. Ein unbekannter Platzhalter bleibt
        ''' stehen, damit er auffaellt.</summary>
        Public Shared Function ExpandTargetTemplate(template As String, candidate As ImportCandidate,
                                                    Optional job As String = "") As String
            Dim text = If(template, "").Trim()
            text = text.Replace("{pictures}", FolderRoots.PicturesFolder()).
                        Replace("{home}", FolderRoots.HomeFolder())
            text = ExpandCommon(text, candidate, job)
            ' Ein leerer Auftrag kann eine Ordnerebene leer lassen ("2026//"); sie faellt weg.
            Return System.Text.RegularExpressions.Regex.Replace(text, "(?<=.)/{2,}", "/")
        End Function

        ''' <summary>Die Platzhalter, die Ordner und Dateiname gemeinsam haben. Ein leerer Auftrag
        ''' nimmt das Trennzeichen davor (oder, am Anfang, danach) mit, damit aus
        ''' "{datetaken:yyyy-MM-dd}_{job}" kein Name mit haengendem Unterstrich wird.</summary>
        Private Shared Function ExpandCommon(text As String, candidate As ImportCandidate, job As String) As String
            Dim jobText = SafeSegment(If(job, ""))
            If jobText.Length > 0 Then
                text = text.Replace("{job}", jobText)
            Else
                text = System.Text.RegularExpressions.Regex.Replace(text, "[ _-]+\{job\}|\{job\}[ _-]*", "")
            End If
            ' {camera} ohne doppelten Hersteller ("Canon Canon EOS R5" wird "Canon EOS R5"), {make}
            ' und {model} einzeln; was leer bleibt, bekommt denselben Ersatz.
            Dim missing = ImageInfoService.MissingCameraText(If(candidate?.SourcePath, ""))
            Dim orMissing = Function(value As String) As String
                                Dim cleaned = SafeSegment(value)
                                Return If(cleaned.Length = 0, missing, cleaned)
                            End Function
            text = text.Replace("{camera}", orMissing(ImageInfoService.DisplayCameraName(If(candidate?.Camera, "")))).
                        Replace("{make}", orMissing(ImageInfoService.MakeForPlaceholder(If(candidate?.CameraMake, "")))).
                        Replace("{model}", orMissing(If(candidate?.CameraModel, "")))
            ' Die Zahlen wie beim Stapel-Umbenennen; fehlt eine, bleibt die Stelle leer wie dort.
            text = text.Replace("{iso}", SafeSegment(If(candidate?.Iso, ""))).
                        Replace("{aperture}", SafeSegment(If(candidate?.Aperture, ""))).
                        Replace("{focal}", SafeSegment(If(candidate?.Focal, ""))).
                        Replace("{width}", SafeSegment(If(candidate?.Width, ""))).
                        Replace("{height}", SafeSegment(If(candidate?.Height, "")))
            Dim taken = If(candidate Is Nothing, DateTime.Now, candidate.CapturedAt)
            Dim modified = If(candidate Is Nothing OrElse candidate.ModifiedAt = DateTime.MinValue, taken, candidate.ModifiedAt)
            text = System.Text.RegularExpressions.Regex.Replace(text, "\{datetaken:([^}]+)\}", Function(m) FormatSafe(taken, m.Groups(1).Value))
            text = System.Text.RegularExpressions.Regex.Replace(text, "\{date:([^}]+)\}", Function(m) FormatSafe(modified, m.Groups(1).Value))
            Return text
        End Function

        ''' <summary>Monats- und Tagesnamen in der Sprache der Region (LocalizationService.NameCulture),
        ''' mit dem gregorianischen Kalender; vorher immer englisch.</summary>
        Private Shared Function FormatSafe(value As DateTime, format As String) As String
            Try
                Return SafeSegment(value.ToString(format, LocalizationService.NameCulture))
            Catch
                Return ""
            End Try
        End Function

        Private Shared Function SafeSegment(value As String) As String
            Dim invalid = Path.GetInvalidFileNameChars()
            Return New String(value.Select(Function(c) If(invalid.Contains(c) OrElse c = "/"c OrElse c = "\"c, "_"c, c)).ToArray()).Trim()
        End Function

        ''' <summary>Der feste Anfang eines Ziels: der Ordner vor dem ersten Platzhalter, mit
        ''' {pictures} und {home} aufgeloest. An ihm werden Platz und Dateiregel geprueft.</summary>
        Public Shared Function FixedRootOf(target As String) As String
            Dim text = If(target, "").Trim().
                Replace("{pictures}", FolderRoots.PicturesFolder()).
                Replace("{home}", FolderRoots.HomeFolder())
            Dim brace = text.IndexOf("{"c)
            If brace < 0 Then Return text
            Dim prefix = text.Substring(0, brace)
            Dim cut = prefix.LastIndexOfAny({"/"c, "\"c})
            If cut <= 0 Then Return If(cut = 0, prefix.Substring(0, 1), "")
            Return prefix.Substring(0, cut)
        End Function

        ''' <summary>Wie viele der Dateien schon im Ziel zu liegen scheinen (gleicher Name, gleiche
        ''' Groesse). Nur fuer den Hinweis im Dialog; das Einlesen prueft es genau.</summary>
        Public Shared Function CountProbablyPresent(candidates As IEnumerable(Of ImportCandidate), targetRoot As String, pattern As String,
                                                    Optional job As String = "", Optional nameTemplate As String = "") As Integer
            If String.IsNullOrWhiteSpace(targetRoot) Then Return 0
            Return ProbablyPresent(candidates.ToList(), targetRoot, pattern, job, nameTemplate).Count
        End Function

        ''' <summary>Wie viel Platz der Import am Ziel braucht: die Dateien, die dort noch fehlen, dazu
        ''' die groesste schon vorhandene, denn auch sie laeuft durch eine Zwischendatei, bevor sie als
        ''' vorhanden gilt. So kommt der Rest eines angehaltenen Imports auch dann nach, wenn am Ziel
        ''' nicht mehr Platz fuer die ganze Auswahl ist.</summary>
        Public Shared Function BytesNeeded(candidates As IEnumerable(Of ImportCandidate), targetRoot As String, pattern As String,
                                           Optional job As String = "", Optional nameTemplate As String = "") As Long
            Dim list = candidates.ToList()
            Dim present = ProbablyPresent(list, targetRoot, pattern, job, nameTemplate)
            Return list.Where(Function(c) Not present.Contains(c)).Sum(Function(c) c.Size) +
                   present.Select(Function(c) c.Size).DefaultIfEmpty(0L).Max()
        End Function

        Private Shared Function ProbablyPresent(candidates As List(Of ImportCandidate), targetRoot As String, pattern As String,
                                                job As String, nameTemplate As String) As HashSet(Of ImportCandidate)
            Dim numbers = NumbersByStem(candidates)
            Dim present As New HashSet(Of ImportCandidate)()
            For Each candidate In candidates
                Try
                    Dim target = Path.Combine(TargetFolderFor(targetRoot, pattern, candidate, job),
                                              TargetFileNameFor(nameTemplate, candidate, job, NumberOf(numbers, candidate)))
                    Dim info As New FileInfo(target)
                    If info.Exists AndAlso info.Length = candidate.Size Then present.Add(candidate)
                Catch
                End Try
            Next
            Return present
        End Function

        ''' <summary>Freier Platz am Ziel in Byte, oder -1, wenn er sich nicht bestimmen laesst.</summary>
        Public Shared Function FreeSpace(targetRoot As String) As Long
            Try
                ' Bei einer Vorlage zaehlt ihr fester Anfang; ein schlichter Ordner ist es selbst.
                Dim existing = FixedRootOf(targetRoot)
                While Not String.IsNullOrEmpty(existing) AndAlso Not Directory.Exists(existing)
                    existing = Path.GetDirectoryName(existing)
                End While
                If String.IsNullOrEmpty(existing) Then Return -1
                Return New DriveInfo(existing).AvailableFreeSpace
            Catch
                Return -1
            End Try
        End Function

        ''' <summary>Liegt <paramref name="folder"/> in <paramref name="root"/> oder ist er es selbst?
        ''' Verglichen werden volle Pfade mit Trennzeichen am Ende, damit "/fotos2" nicht als Teil von
        ''' "/fotos" gilt.</summary>
        Public Shared Function IsWithin(folder As String, root As String) As Boolean
            If String.IsNullOrWhiteSpace(folder) OrElse String.IsNullOrWhiteSpace(root) Then Return False
            ' Ein Geraet hinter kmtpd hat keinen Ordner im Dateisystem, in dem ein Ziel liegen koennte.
            If MtpSession.IsAddress(root) Then Return False
            ' Wörtlich UND mit aufgelösten Verweisen: zeigt das Ziel über einen symbolischen Verweis
            ' in die Quelle (oder die Quelle über einen auf einen anderen Ort), folgen Anlegen und
            ' Kopieren dem Verweis, und der wörtliche Vergleich allein sähe das nicht.
            If IsWithinLiteral(folder, root) Then Return True
            Return IsWithinLiteral(FileOperationPolicy.ResolveLinks(folder), FileOperationPolicy.ResolveLinks(root))
        End Function

        Private Shared Function IsWithinLiteral(folder As String, root As String) As Boolean
            If String.IsNullOrWhiteSpace(folder) OrElse String.IsNullOrWhiteSpace(root) Then Return False
            Try
                Dim f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) & Path.DirectorySeparatorChar
                Dim r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) & Path.DirectorySeparatorChar
                Dim comparison = If(PathIdentity.IgnoresCase, StringComparison.OrdinalIgnoreCase, StringComparison.Ordinal)
                Return f.StartsWith(r, comparison)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Ist die Sicherung das Ziel selbst, liegt sie darin oder enthaelt sie es? Dann
        ''' entstuende keine zweite Kopie: im ersten Fall findet die Sicherung die eben kopierte
        ''' Datei vor, sonst liegt die eine Kopie im Baum der anderen. Verglichen nach Pfad samt
        ''' Verweisen und nach der Kennung im Dateisystem (PathIdentity.IsWithinOnDisk), in beide
        ''' Richtungen.</summary>
        Public Shared Function BackupOverlapsTarget(backupFolder As String, targetFolder As String) As Boolean
            If String.IsNullOrWhiteSpace(backupFolder) OrElse String.IsNullOrWhiteSpace(targetFolder) Then Return False
            Return PathIdentity.IsWithinOnDisk(backupFolder, targetFolder) OrElse PathIdentity.IsWithinOnDisk(targetFolder, backupFolder)
        End Function

        ''' <summary>Der ueberwachte Ordner des Katalogs, in dem <paramref name="folder"/> liegt,
        ''' oder Nothing. Eine Sicherung dort braechte jedes Bild ein zweites Mal in den Katalog.</summary>
        Public Shared Function WatchedFolderHolding(folder As String, watchedFolders As IEnumerable(Of String)) As String
            If String.IsNullOrWhiteSpace(folder) OrElse watchedFolders Is Nothing Then Return Nothing
            Return watchedFolders.FirstOrDefault(Function(w) Not String.IsNullOrWhiteSpace(w) AndAlso PathIdentity.IsWithinOnDisk(folder, w))
        End Function

        ''' <summary><see cref="Run"/>, und danach steht der Lauf als letzter Import im Katalog, auch
        ''' nach einem Abbruch. Ein Lauf ohne neue Datei wird nicht festgehalten, und scheitert das
        ''' Festhalten, gilt der Import trotzdem (LibraryService.RecordImport).
        '''
        ''' Das Beenden der Anwendung wartet begrenzt, bis das geschehen ist (<see cref="GpuShutdownService"/>):
        ''' der abgebrochene Lauf raeumt seine Zwischendatei noch weg, und das Fertige steht im Katalog.</summary>
        Public Shared Function RunAndRecord(candidates As IList(Of ImportCandidate), targetRoot As String, pattern As String,
                                            backupRoot As String, token As CancellationToken,
                                            progress As Action(Of Integer, Integer),
                                            Optional sourceRoot As String = "",
                                            Optional job As String = "", Optional nameTemplate As String = "") As ImportResult
            Using GpuShutdownService.TryEnter()
                Dim result = Run(candidates, targetRoot, pattern, backupRoot, token, progress, sourceRoot, job, nameTemplate)
                result.Recorded = LibraryService.Instance.RecordImport(result.NewFiles)
                Return result
            End Using
        End Function

        ''' <summary>Liest die Dateien ein, siehe Klassenbeschreibung. <paramref name="backupRoot"/>
        ''' leer heisst: kein zweites Ziel. Meldet nach jeder Datei den Stand.</summary>
        ''' <param name="sourceRoot">Die Quelle. Ein Zielordner darin wird nie beschrieben: die Datei
        ''' zaehlt dann als fehlgeschlagen. Der Dialog laesst das gar nicht erst zu; das hier ist die
        ''' letzte Absicherung der Zusage, dass auf der Quelle nichts veraendert wird.</param>
        Public Shared Function Run(candidates As IList(Of ImportCandidate), targetRoot As String, pattern As String,
                                   backupRoot As String, token As CancellationToken,
                                   progress As Action(Of Integer, Integer),
                                   Optional sourceRoot As String = "",
                                   Optional job As String = "", Optional nameTemplate As String = "") As ImportResult
            Dim result As New ImportResult()
            ' Die Nummern fuer ### aus der ganzen Auswahl, vor dem ersten Kopieren: sonst haengt die
            ' Nummer einer Datei davon ab, welche vor ihr fehlschlug.
            Dim numbers = NumbersByStem(candidates)
            Dim planner As New GroupSuffixPlanner(candidates, numbers, pattern, job, nameTemplate)
            Dim roots ={targetRoot, backupRoot}.Where(Function(r) Not String.IsNullOrWhiteSpace(r)).ToList()
            ' Im Flatpak ein Ziel, das die Sandbox nicht dauerhaft beschreiben kann: nichts anlegen,
            ' nichts kopieren, jede Datei zaehlt als fehlgeschlagen. Der Dialog sagt das vorher,
            ' der Lauf prueft es trotzdem selbst (GitHub #166).
            Dim notShared = roots.FirstOrDefault(Function(r) Not FlatpakSandbox.IsPersistentWriteTarget(FixedRootOf(r)))
            If notShared IsNot Nothing Then
                DiagnosticLogService.LogAlways("Import.TargetNotShared", notShared)
                For Each candidate In candidates
                    result.Failed.Add(Path.GetFileName(candidate.SourcePath))
                Next
                Return result
            End If
            ' Die ueberwachten Ordner, gegen die eine Sicherung geprueft wird (BackupRefused).
            Dim watched As List(Of String) = Nothing
            If Not String.IsNullOrWhiteSpace(backupRoot) Then
                watched = If(AppSettingsService.Load().CatalogWatchFolders, New List(Of String)())
            End If
            Dim cleaned As New HashSet(Of String)(PathIdentity.Comparer)
            Dim reach As New CardImportReachability(candidates, sourceRoot, roots)
            Dim mtp As MtpSession = Nothing
            Try
                For index = 0 To candidates.Count - 1
                    If token.IsCancellationRequested Then
                        result.Cancelled = True
                        Exit For
                    End If
                    Dim candidate = candidates(index)
                    Dim ok = True
                    Dim present = False
                    Dim fileName = Path.GetFileName(candidate.SourcePath)
                    Dim pending = candidates.Count - index
                    ' Die Datei fehlt: ist es die ganze Quelle, haelt der Lauf an. Vor allem anderen,
                    ' denn ohne Datei gaebe es auch keine Aufnahmezeit, und am Ziel entstuende ein
                    ' Ordner fuer das Jahr 1601.
                    If candidate.MtpStorage Is Nothing AndAlso Not File.Exists(candidate.SourcePath) Then
                        If reach.IsSourceGone(index) Then
                            result.StopRun(ImportStopReason.SourceGone, sourceRoot, pending)
                            Exit For
                        End If
                        DiagnosticLogService.LogAlways("Import.SourceMissing", candidate.SourcePath)
                        result.Failed.Add(fileName)
                        progress?.Invoke(index + 1, candidates.Count)
                        Continue For
                    End If
                    ' Hat das schnelle Lesen der Quelle die EXIF-Daten offen gelassen, kommen sie
                    ' jetzt: Ordner und Name haengen an der Aufnahmezeit.
                    ResolveCaptureData(candidate)
                    ' Eine Sicherung im Ziel, gleich ihm, um es herum oder in einem ueberwachten
                    ' Ordner: weder Ziel noch Sicherung werden beschrieben, die Datei zaehlt als
                    ' fehlgeschlagen. Der Dialog und RunImportAsync lassen das nicht zu; das hier ist
                    ' die letzte Absicherung, je Aufnahme, weil Vorlagen je Datum andere Ordner ergeben.
                    If watched IsNot Nothing Then
                        Dim backupFolder = TargetFolderFor(backupRoot, pattern, candidate, job)
                        If BackupOverlapsTarget(backupFolder, TargetFolderFor(targetRoot, pattern, candidate, job)) OrElse
                           WatchedFolderHolding(backupFolder, watched) IsNot Nothing Then
                            DiagnosticLogService.LogAlways("Import.BackupRefused", backupFolder)
                            result.Failed.Add(fileName)
                            progress?.Invoke(index + 1, candidates.Count)
                            Continue For
                        End If
                    End If
                    ' Vom Geraet hinter kmtpd erst in eine Zwischendatei; sie ist dann die Quelle der
                    ' gewohnten geprueften Kopie.
                    Dim fetched = ""
                    If candidate.MtpStorage IsNot Nothing Then
                        If reach.IsTargetVanished(0) Then
                            result.StopRun(ImportStopReason.TargetGone, reach.FixedRootAt(0), pending)
                            Exit For
                        End If
                        Try
                            If mtp Is Nothing Then mtp = MtpSession.TryOpen()
                            If mtp Is Nothing Then Throw New IOException("Kein Zugang zu kmtpd")
                            fetched = FetchFromMtp(mtp, candidate, FixedRootOf(roots(0)), cleaned, token)
                        Catch ex As OperationCanceledException
                            result.Cancelled = True
                            Exit For
                        Catch ex As Exception
                            DiagnosticLogService.LogException("Import.MtpFetch", ex)
                            ok = False
                            Dim reason = If(reach.IsTooSmallFor(0, candidate.Size), ImportStopReason.TargetFull,
                                            reach.TargetReasonAfter(0, ex))
                            If reason <> ImportStopReason.None Then
                                result.StopRun(reason, reach.FixedRootAt(0), pending)
                                Exit For
                            End If
                            If reach.IsSourceGone(index) Then
                                result.StopRun(ImportStopReason.SourceGone, sourceRoot, pending)
                                Exit For
                            End If
                        End Try
                    End If
                    Try
                        For rootIndex = 0 To roots.Count - 1
                            If Not ok AndAlso candidate.MtpStorage IsNot Nothing Then Exit For
                            If reach.IsTargetVanished(rootIndex) Then
                                result.StopRun(CardImportReachability.GoneReason(rootIndex), reach.FixedRootAt(rootIndex), pending)
                                Exit For
                            End If
                            Dim folder = TargetFolderFor(roots(rootIndex), pattern, candidate, job)
                            If IsWithin(folder, sourceRoot) Then
                                DiagnosticLogService.LogAlways("Import.TargetInSource", folder)
                                ok = False
                                Continue For
                            End If
                            ' Je Ordner noch einmal: ein Verweis unter dem festen Anfang kann aus der
                            ' Freigabe hinaus in den leeren persoenlichen Ordner der Sandbox fuehren.
                            If Not FlatpakSandbox.IsPersistentWriteTarget(folder) Then
                                DiagnosticLogService.LogAlways("Import.TargetNotShared", folder)
                                ok = False
                                Continue For
                            End If
                            Try
                                Directory.CreateDirectory(folder)
                                reach.NoteFolder(rootIndex)
                                If cleaned.Add(folder) Then RemoveStaleParts(folder)
                                Dim source = If(fetched.Length > 0, fetched, candidate.SourcePath)
                                Dim targetName = TargetFileNameFor(nameTemplate, candidate, job, NumberOf(numbers, candidate))
                                ' Der Zusatz gilt fuer die ganze Gruppe; findet keiner fuer alle
                                ' zugleich Platz, sucht die Datei fuer sich ab dem Namen selbst.
                                Dim suffix = planner.SuffixFor(candidate, source, roots(rootIndex), folder, targetName, token)
                                Dim outcome = CopyVerified(source, targetName, folder, Math.Max(0, suffix), token)
                                ' Gleich hier und nicht erst nach der Sicherung: scheitert die oder
                                ' wird sie abgebrochen, liegt die Datei trotzdem neu im Ziel.
                                If rootIndex = 0 AndAlso Not outcome.Present Then result.NewFiles.Add(outcome.FinalPath)
                                reach.NoteFile(rootIndex, outcome.FinalPath)
                                ' Vorhanden zaehlt nur am Hauptziel; die Sicherung darf es schon haben.
                                If rootIndex = 0 AndAlso outcome.Present Then present = True
                                If rootIndex = 0 AndAlso String.IsNullOrEmpty(result.FirstTargetFolder) Then result.FirstTargetFolder = folder
                            Catch ex As OperationCanceledException
                                result.Cancelled = True
                                ok = False
                                Exit For
                            Catch ex As Exception
                                DiagnosticLogService.LogException("Import.Copy", ex)
                                ok = False
                                Dim reason = reach.TargetReasonAfter(rootIndex, ex)
                                If reason <> ImportStopReason.None Then
                                    result.StopRun(reason, reach.FixedRootAt(rootIndex), pending)
                                    Exit For
                                End If
                                If reach.IsSourceGone(index) Then
                                    result.StopRun(ImportStopReason.SourceGone, sourceRoot, pending)
                                    Exit For
                                End If
                            End Try
                        Next
                    Finally
                        If fetched.Length > 0 Then
                            Try
                                File.Delete(fetched)
                            Catch ex As Exception
                                DiagnosticLogService.LogException("Import.MtpCleanup", ex)
                            End Try
                        End If
                    End Try
                    If result.Cancelled OrElse result.StopReason <> ImportStopReason.None Then Exit For
                    If Not ok Then
                        result.Failed.Add(fileName)
                    ElseIf present Then
                        result.AlreadyPresent += 1
                    Else
                        result.Copied += 1
                    End If
                    progress?.Invoke(index + 1, candidates.Count)
                Next
            Finally
                mtp?.Dispose()
            End Try
            Return result
        End Function

        ''' <summary>Holt eine Datei vom Geraet in eine versteckte Zwischendatei im festen Anfang des
        ''' Ziels, mit demselben Namensschema wie die Zwischendateien der Kopie, damit ein
        ''' abgebrochener Lauf sie ebenso wegraeumt. Danach stimmt die Groesse mit der Ordnerliste
        ''' ueberein, die Aenderungszeit ist die des Geraets, und Aufnahmezeit und Kamera kommen aus
        ''' den EXIF-Daten der geholten Datei.
        '''
        ''' Eine Pruefsumme der Quelle gibt es hier nicht: MTP liefert keine. Geprueft wird die
        ''' Uebertragung vom Geraet deshalb an Groesse und Rueckmeldung von kmtpd; von der
        ''' Zwischendatei ins Ziel dann wie sonst mit SHA-256.</summary>
        Private Shared Function FetchFromMtp(session As MtpSession, candidate As ImportCandidate, stagingFolder As String,
                                             cleaned As HashSet(Of String), token As CancellationToken) As String
            If String.IsNullOrWhiteSpace(stagingFolder) Then Throw New IOException("Kein Ordner fuer die Zwischendatei")
            Directory.CreateDirectory(stagingFolder)
            If cleaned.Add(stagingFolder) Then RemoveStaleParts(stagingFolder)
            Dim staged = PartPathFor(stagingFolder, Path.GetFileName(candidate.SourcePath))
            Try
                session.FetchFile(candidate.MtpStorage, candidate.MtpPath, staged, token)
                Dim info As New FileInfo(staged)
                If info.Length <> candidate.Size Then
                    Throw New IOException("Vom Geraet kamen " & info.Length.ToString(CultureInfo.InvariantCulture) & " statt " &
                                          candidate.Size.ToString(CultureInfo.InvariantCulture) & " Byte: " & candidate.MtpPath)
                End If
                File.SetLastWriteTime(staged, candidate.ModifiedAt)
                info.Refresh()
                candidate.ApplyCaptureData(CaptureDataOf(staged, info))
                Return staged
            Catch
                Try
                    If File.Exists(staged) Then File.Delete(staged)
                Catch
                End Try
                Throw
            End Try
        End Function

        ''' <summary>Schreibt eine kleine Zwischendatei in den Ordner und nimmt sie wieder weg. Wirft,
        ''' wenn sich dort nicht schreiben laesst.</summary>
        Friend Shared Sub ProbeWrite(folder As String)
            Dim probe = PartPathFor(folder, "probe")
            Try
                Using output As New FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                    output.WriteByte(0)
                    output.Flush(flushToDisk:=True)
                End Using
            Finally
                Try
                    File.Delete(probe)
                Catch
                End Try
            End Try
        End Sub

        Private Shared Function PartPathFor(folder As String, fileName As String) As String
            Return Path.Combine(folder, TemporaryNames.StartFor(fileName) & "." & DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) &
                                        "." & Guid.NewGuid().ToString("N").Substring(0, 8) & PartSuffix)
        End Function

        ''' <summary>Eine Datei in einen Ordner, geprueft und ohne Ersetzen, unter
        ''' <paramref name="fileName"/>. Present = True: dieselbe Datei lag schon dort.</summary>
        ''' <param name="firstSuffix">Der Zusatz, mit dem die Suche nach einem Namen beginnt: der
        ''' gemeinsame der Gruppe (<see cref="GroupSuffixPlanner"/>), 0 fuer den Namen selbst. Ist
        ''' der Name inzwischen von einer anderen Datei belegt, geht es mit dem naechsten weiter.</param>
        Private Shared Function CopyVerified(source As String, fileName As String, folder As String, firstSuffix As Integer,
                                             token As CancellationToken) As (Present As Boolean, FinalPath As String)
            Dim partPath = PartPathFor(folder, fileName)
            Dim sourceHash As Byte()
            Dim sourceInfo As New FileInfo(source)
            Try
                Using input As New FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan),
                      output As New FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024),
                      hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                    Dim buffer(1024 * 1024 - 1) As Byte
                    While True
                        token.ThrowIfCancellationRequested()
                        Dim read = input.Read(buffer, 0, buffer.Length)
                        If read <= 0 Then Exit While
                        hasher.AppendData(buffer, 0, read)
                        output.Write(buffer, 0, read)
                    End While
                    output.Flush(flushToDisk:=True)
                    sourceHash = hasher.GetHashAndReset()
                End Using
                If Not HashOfFreshCopy(partPath, token).AsSpan().SequenceEqual(sourceHash) Then
                    Throw New IOException("Die Kopie weicht von der Quelle ab: " & fileName)
                End If
                File.SetLastWriteTimeUtc(partPath, sourceInfo.LastWriteTimeUtc)

                ' Unter dem Namen veroeffentlichen, ohne Ersetzen. Liegt dort schon dieselbe Datei,
                ' ist die Kopie ueberfluessig; liegt dort eine andere, kommt ein Zusatz dran.
                For attempt = firstSuffix To 999
                    Dim finalPath = Path.Combine(folder, SuffixedName(fileName, attempt))
                    If File.Exists(finalPath) Then
                        If New FileInfo(finalPath).Length = sourceInfo.Length AndAlso
                           HashOf(finalPath, token).AsSpan().SequenceEqual(sourceHash) Then
                            File.Delete(partPath)
                            Return (True, finalPath)
                        End If
                        Continue For
                    End If
                    Try
                        File.Move(partPath, finalPath, overwrite:=False)
                        Return (False, finalPath)
                    Catch ex As IOException When File.Exists(finalPath)
                        ' Dazwischen angelegt: der naechste Name.
                    End Try
                Next
                Throw New IOException("Kein freier Name fuer " & fileName)
            Catch
                Try
                    If File.Exists(partPath) Then File.Delete(partPath)
                Catch
                End Try
                Throw
            End Try
        End Function

        ''' <summary>Der Name mit Zusatz: 0 ist der Name selbst, sonst "_1", "_2" ... vor der
        ''' Endung.</summary>
        Private Shared Function SuffixedName(fileName As String, suffix As Integer) As String
            If suffix <= 0 Then Return fileName
            Return Path.GetFileNameWithoutExtension(fileName) & "_" & suffix.ToString(CultureInfo.InvariantCulture) & Path.GetExtension(fileName)
        End Function

        ''' <summary>
        ''' Vergibt den Zusatz fuer einen belegten Namen je GRUPPE statt je Datei, fuer einen Lauf.
        '''
        ''' Eine Gruppe sind die Dateien der Auswahl aus demselben Ordner der Quelle mit demselben
        ''' Namen ohne Endung (eine RAW mit ihrem JPEG oder HEIF, ein Live Photo mit seinem Film),
        ''' die im Ziel im selben Ordner unter demselben erzeugten Namen ohne Endung ankommen; mit
        ''' einer Vorlage fuer den Dateinamen haengt die Gruppe also am erzeugten Namen. Je Datei
        ''' vergeben, zerfiel ein Paar still, sobald nur einer der beiden Namen im Ziel belegt war:
        ''' die RAW kam unter ihrem Namen an, das JPEG mit "_1".
        '''
        ''' Gewaehlt wird der kleinste Zusatz, unter dem JEDE Datei der Gruppe Platz hat: der Name ist
        ''' frei, oder dort liegt schon dieselbe Datei (gleiche Groesse, gleiche SHA-256; sie zaehlt
        ''' beim Kopieren dann als vorhanden). Liegt also das JPEG schon bytegleich unter dem
        ''' Grundnamen und fehlt die RAW, kommt die RAW unter dem Grundnamen an. Liegt dagegen unter
        ''' dem Grundnamen eine fremde Datei, ziehen alle zum naechsten gemeinsamen Zusatz, auch ein
        ''' Mitglied, das unter dem Grundnamen schon vorhanden waere: es wird dort neben der neuen
        ''' Gruppe ein zweites Mal abgelegt, damit das Paar zusammenbleibt.
        '''
        ''' Eine Datei vom Geraet hinter kmtpd, die noch nicht geholt ist, wird hier nur an der
        ''' Groesse gemessen; die Pruefsumme vergleicht danach das Kopieren selbst. Ein Name, den eine
        ''' andere Gruppe dieses Laufs schon vorgemerkt, aber noch nicht geschrieben hat, gilt als
        ''' belegt. Die Zusagen der Klasse aendert das alles nicht: <see cref="CopyVerified"/>
        ''' prueft jeden Namen beim Schreiben noch einmal und ersetzt nie.
        ''' </summary>
        Private NotInheritable Class GroupSuffixPlanner
            Private ReadOnly _groups As New Dictionary(Of String, List(Of ImportCandidate))(PathIdentity.Comparer)
            Private ReadOnly _numbers As Dictionary(Of String, Integer)
            Private ReadOnly _pattern As String
            Private ReadOnly _job As String
            Private ReadOnly _nameTemplate As String
            ''' Der Zusatz je Gruppe und Ziel; -1 heisst: keiner bis 999 fuer alle zugleich frei.
            Private ReadOnly _decided As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            ''' Vorgemerkte Namen im Ziel und die Gruppe, der sie gehoeren.
            Private ReadOnly _reserved As New Dictionary(Of String, String)(PathIdentity.Comparer)
            ''' Pruefsummen der Quellen, damit eine Datei beim Planen nur einmal gelesen wird.
            Private ReadOnly _sourceHashes As New Dictionary(Of String, Byte())(PathIdentity.Comparer)

            Public Sub New(candidates As IEnumerable(Of ImportCandidate), numbers As Dictionary(Of String, Integer),
                           pattern As String, job As String, nameTemplate As String)
                _numbers = numbers
                _pattern = pattern
                _job = job
                _nameTemplate = nameTemplate
                For Each member In candidates
                    Dim stem = StemOf(member.SourcePath)
                    Dim bucket As List(Of ImportCandidate) = Nothing
                    If Not _groups.TryGetValue(stem, bucket) Then
                        bucket = New List(Of ImportCandidate)()
                        _groups(stem) = bucket
                    End If
                    bucket.Add(member)
                Next
            End Sub

            ''' <summary>Der Zusatz fuer <paramref name="candidate"/> unter <paramref name="root"/>,
            ''' beim ersten Mitglied der Gruppe fuer alle bestimmt und vorgemerkt.</summary>
            ''' <param name="source">Die Datei, die kopiert wird: die Quelle selbst oder die vom Geraet
            ''' geholte Zwischendatei.</param>
            ''' <param name="folder">Der Zielordner dieser Datei unter <paramref name="root"/>.</param>
            ''' <param name="fileName">Der erzeugte Name dieser Datei, noch ohne Zusatz.</param>
            Public Function SuffixFor(candidate As ImportCandidate, source As String, root As String, folder As String,
                                      fileName As String, token As CancellationToken) As Integer
                Dim sourceStem = StemOf(candidate.SourcePath)
                Dim targetStem = Path.GetFileNameWithoutExtension(fileName)
                Dim key = String.Join(ChrW(0), root, sourceStem, folder, targetStem)
                Dim known As Integer
                If _decided.TryGetValue(key, known) Then Return known

                Dim members As New List(Of (FileName As String, Size As Long, Source As String)) From {
                    (fileName, New FileInfo(source).Length, source)}
                Dim siblings As List(Of ImportCandidate) = Nothing
                If _groups.TryGetValue(sourceStem, siblings) Then
                    For Each sibling In siblings
                        If sibling Is candidate Then Continue For
                        ' Ordner und Name haengen an der Aufnahmezeit; der Lauf liest sie fuer
                        ' diese Datei ohnehin nach, hier nur frueher.
                        ResolveCaptureData(sibling)
                        If Not String.Equals(TargetFolderFor(root, _pattern, sibling, _job), folder, StringComparison.Ordinal) Then Continue For
                        Dim siblingName = TargetFileNameFor(_nameTemplate, sibling, _job, NumberOf(_numbers, sibling))
                        If Not String.Equals(Path.GetFileNameWithoutExtension(siblingName), targetStem, StringComparison.Ordinal) Then Continue For
                        Dim siblingSource = If(sibling.MtpStorage Is Nothing, sibling.SourcePath, "")
                        Dim siblingSize = If(siblingSource.Length > 0, New FileInfo(siblingSource).Length, sibling.Size)
                        members.Add((siblingName, siblingSize, siblingSource))
                    Next
                End If

                Dim chosen = -1
                For attempt = 0 To 999
                    Dim allFit = True
                    For Each member In members
                        If Not NameFits(Path.Combine(folder, SuffixedName(member.FileName, attempt)), member.Size, member.Source, key, token) Then
                            allFit = False
                            Exit For
                        End If
                    Next
                    If allFit Then
                        chosen = attempt
                        Exit For
                    End If
                Next
                If chosen >= 0 Then
                    For Each member In members
                        Dim reservedPath = Path.Combine(folder, SuffixedName(member.FileName, chosen))
                        If Not _reserved.ContainsKey(reservedPath) Then _reserved(reservedPath) = key
                    Next
                End If
                _decided(key) = chosen
                Return chosen
            End Function

            ''' <summary>Hat eine Datei der Gruppe unter <paramref name="finalPath"/> Platz? Frei
            ''' und von keiner anderen Gruppe vorgemerkt, oder dort liegt schon dieselbe Datei.</summary>
            ''' <param name="source">Leer fuer eine Datei vom Geraet, die noch nicht geholt ist: dann
            ''' entscheidet die Groesse allein.</param>
            Private Function NameFits(finalPath As String, size As Long, source As String, key As String, token As CancellationToken) As Boolean
                If Not File.Exists(finalPath) Then
                    Dim owner As String = Nothing
                    Return Not (_reserved.TryGetValue(finalPath, owner) AndAlso Not String.Equals(owner, key, StringComparison.Ordinal))
                End If
                If New FileInfo(finalPath).Length <> size Then Return False
                If source.Length = 0 Then Return True
                Dim sourceHash As Byte() = Nothing
                If Not _sourceHashes.TryGetValue(source, sourceHash) Then
                    sourceHash = HashOf(source, token)
                    _sourceHashes(source) = sourceHash
                End If
                Return HashOf(finalPath, token).AsSpan().SequenceEqual(sourceHash)
            End Function
        End Class

        ''' <summary>Die Pruefsumme der gerade geschriebenen Zwischendatei, vom Datentraeger gelesen
        ''' statt aus dem Zwischenspeicher des Systems, siehe <see cref="DiskReadback"/>. Wo das nicht
        ''' geht, wird auf dem normalen Weg gelesen. Die Datei muss schon auf die Platte gezwungen
        ''' sein.</summary>
        Private Shared Function HashOfFreshCopy(filePath As String, token As CancellationToken) As Byte()
            If OperatingSystem.IsWindows() Then
                Dim unbuffered = DiskReadback.TryHashUnbuffered(filePath, token)
                If unbuffered IsNot Nothing Then Return unbuffered
            Else
                DiskReadback.TryDiscardCache(filePath)
            End If
            Return HashOf(filePath, token)
        End Function

        Private Shared Function HashOf(filePath As String, token As CancellationToken) As Byte()
            Using stream As New FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan),
                  hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                Dim buffer(1024 * 1024 - 1) As Byte
                While True
                    token.ThrowIfCancellationRequested()
                    Dim read = stream.Read(buffer, 0, buffer.Length)
                    If read <= 0 Then Exit While
                    hasher.AppendData(buffer, 0, read)
                End While
                Return hasher.GetHashAndReset()
            End Using
        End Function

        ''' <summary>Raeumt Zwischendateien abgebrochener Laeufe aus einem Zielordner, nicht rekursiv.
        ''' Das Alter steht im Namen (Sekunden seit 1970): die Aenderungszeit taugt dafuer nicht, weil
        ''' sie auf die der Quelle gesetzt wird, und exFAT kennt keine echte Erstellzeit.</summary>
        Private Shared Sub RemoveStaleParts(folder As String)
            Try
                ' Auch mit Punkt vorn, wo der Name heute ohne ihn beginnt: so hiessen sie in frueheren Fassungen.
                For Each part In {TemporaryNames.Prefix, "."}.Distinct().SelectMany(Function(p) Directory.EnumerateFiles(folder, p & "*" & PartSuffix))
                    Dim name = Path.GetFileName(part)
                    Dim pieces = name.Substring(0, name.Length - PartSuffix.Length).Split("."c)
                    If pieces.Length < 3 Then Continue For
                    Dim seconds As Long
                    If Not Long.TryParse(pieces(pieces.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, seconds) Then Continue For
                    If DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(seconds) > StalePartAge Then File.Delete(part)
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("Import.RemoveStaleParts", ex)
            End Try
        End Sub

        Public Shared Function FormatBytes(bytes As Long) As String
            Dim culture = CultureInfo.CurrentCulture
            If bytes >= 1024L * 1024 * 1024 Then Return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", culture) & " GB"
            If bytes >= 1024L * 1024 Then Return (bytes / (1024.0 * 1024)).ToString("0", culture) & " MB"
            Return (bytes / 1024.0).ToString("0", culture) & " KB"
        End Function

    End Class

End Namespace
