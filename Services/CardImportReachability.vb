Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Warum ein Import vor dem Ende angehalten hat.</summary>
    Public Enum ImportStopReason
        None = 0
        SourceGone = 1
        TargetGone = 2
        TargetFull = 3
        BackupGone = 4
        BackupFull = 5
    End Enum

    ''' <summary>
    ''' Unterscheidet waehrend eines Imports die einzelne Datei, die sich nicht lesen oder schreiben
    ''' laesst, von einer Quelle oder einem Ziel, das ganz weg oder voll ist. Nur das zweite haelt den
    ''' Lauf an (<see cref="CardImportService.Run"/>).
    '''
    ''' Gefragt wird nach dem Verhalten und nicht nach Fehlernummern: eine gezogene Karte meldet sich je
    ''' nach System, Dateisystem und Einhaengeweg verschieden. Ihr Ordner fehlt, der Einhaengeort steht
    ''' leer da, oder er scheint noch da zu sein und jedes Lesen scheitert. Allein der volle
    ''' Datentraeger steht im Fehler selbst (<see cref="SaveFailures"/>).
    ''' </summary>
    Friend NotInheritable Class CardImportReachability

        ''' Ohne eigenen Fehler des Ordners gilt die Quelle erst als weg, wenn mindestens so viele
        ''' weitere Dateien unlesbar sind: zwei kaputte Aufnahmen am Ende einer Karte sind keine gezogene Karte.
        Private Const MinUnreadableOthers As Integer = 3
        Private Const MaxProbedOthers As Integer = 6
        Private Const ProbeBytes As Integer = 4096

        Private NotInheritable Class RootState
            Public FixedRoot As String = ""
            ''' Gab es den festen Anfang schon? Dann ist sein Fehlen ein Verschwinden.
            Public Seen As Boolean
            ''' Die zuletzt hier abgelegte Datei und das Geraet, auf dem der feste Anfang dabei lag.
            Public LastFile As String = ""
            Public Device As ULong?
        End Class

        Private ReadOnly _candidates As IList(Of ImportCandidate)
        Private ReadOnly _sourceRoot As String
        Private ReadOnly _roots As List(Of RootState)

        Public Sub New(candidates As IList(Of ImportCandidate), sourceRoot As String, roots As IEnumerable(Of String))
            _candidates = candidates
            _sourceRoot = If(sourceRoot, "").Trim()
            _roots = roots.Select(Function(r)
                                      Dim fixedRoot = CardImportService.FixedRootOf(r)
                                      Return New RootState With {.FixedRoot = fixedRoot, .Seen = Directory.Exists(fixedRoot)}
                                  End Function).ToList()
        End Sub

        Public Function FixedRootAt(rootIndex As Integer) As String
            Return _roots(rootIndex).FixedRoot
        End Function

        ''' <summary>Der feste Anfang steht (eben angelegt oder schon da).</summary>
        Public Sub NoteFolder(rootIndex As Integer)
            _roots(rootIndex).Seen = True
        End Sub

        ''' <summary>Eine Datei liegt unter diesem Ziel, neu oder schon vorhanden.</summary>
        Public Sub NoteFile(rootIndex As Integer, filePath As String)
            Dim root = _roots(rootIndex)
            root.Seen = True
            root.LastFile = filePath
            root.Device = DeviceOf(root.FixedRoot)
        End Sub

        ''' <summary>Ist ein Ziel, das es in diesem Lauf schon gab, nicht mehr da? Vor jedem Anlegen
        ''' eines Ordners zu fragen: sonst entstuende der verschwundene Ordner unter dem leeren
        ''' Einhaengeort neu, und der Rest des Imports laege still auf der falschen Platte.</summary>
        Public Function IsTargetVanished(rootIndex As Integer) As Boolean
            Dim root = _roots(rootIndex)
            If Not root.Seen Then Return False
            If Not Directory.Exists(root.FixedRoot) Then Return True
            ' Ist das Ziel selbst der Einhaengeort, bleibt sein Ordner stehen, nur auf einem anderen
            ' Geraet. Das Geraet allein genuegt nicht: ein Netzlaufwerk kann es beim Neuverbinden
            ' wechseln. Erst wenn auch die letzte Datei fehlt, ist es ein anderer Ort.
            If Not root.Device.HasValue OrElse root.LastFile.Length = 0 Then Return False
            Dim device = DeviceOf(root.FixedRoot)
            Return device.HasValue AndAlso device.Value <> root.Device.Value AndAlso Not File.Exists(root.LastFile)
        End Function

        ''' <summary>Der Grund am Ziel, nachdem eine Datei scheiterte; None, wenn sich dort weiter
        ''' schreiben laesst oder nur der Ordner dieser einen Datei nicht mitspielt.</summary>
        Public Function TargetReasonAfter(rootIndex As Integer, failure As Exception) As ImportStopReason
            If SaveFailures.KindOf(failure) = SaveFailureKind.DiskFull Then Return FullReason(rootIndex)
            Dim root = _roots(rootIndex)
            If IsTargetVanished(rootIndex) OrElse Not Directory.Exists(root.FixedRoot) Then Return GoneReason(rootIndex)
            Dim lastFolder = If(root.LastFile.Length > 0, Path.GetDirectoryName(root.LastFile), "")
            Dim folder = If(lastFolder.Length > 0 AndAlso Directory.Exists(lastFolder), lastFolder, root.FixedRoot)
            Try
                CardImportService.ProbeWrite(folder)
                Return ImportStopReason.None
            Catch ex As Exception
                DiagnosticLogService.LogException("Import.ProbeTarget", ex)
                Select Case SaveFailures.KindOf(ex)
                    Case SaveFailureKind.DiskFull
                        Return FullReason(rootIndex)
                    Case SaveFailureKind.AccessDenied
                        ' Fehlende Rechte von Anfang an treffen den festen Anfang, nicht unbedingt die
                        ' Ordner darin. Wo der Lauf schon geschrieben hat, sind sie ein Ausfall: ein
                        ' Dateisystem mit Fehlern haengt das System nur noch lesend ein.
                        Return If(folder = lastFolder, GoneReason(rootIndex), ImportStopReason.None)
                    Case Else
                        Return GoneReason(rootIndex)
                End Select
            End Try
        End Function

        ''' <summary>Passt eine Datei dieser Groesse nicht mehr auf das Ziel? Fuer das Holen vom
        ''' Geraet hinter kmtpd: der Dienst schreibt selbst und meldet nur eine Zahl ohne Grund.</summary>
        Public Function IsTooSmallFor(rootIndex As Integer, size As Long) As Boolean
            Dim free = CardImportService.FreeSpace(_roots(rootIndex).FixedRoot)
            Return free >= 0 AndAlso free < size
        End Function

        Public Shared Function GoneReason(rootIndex As Integer) As ImportStopReason
            Return If(rootIndex = 0, ImportStopReason.TargetGone, ImportStopReason.BackupGone)
        End Function

        Public Shared Function FullReason(rootIndex As Integer) As ImportStopReason
            Return If(rootIndex = 0, ImportStopReason.TargetFull, ImportStopReason.BackupFull)
        End Function

        ''' <summary>Ist die ganze Quelle weg, nachdem die Datei <paramref name="index"/>
        ''' scheiterte?</summary>
        Public Function IsSourceGone(index As Integer) As Boolean
            Dim failed = _candidates(index)
            If failed.MtpStorage IsNot Nothing Then Return IsMtpStorageGone(failed.MtpStorage)
            If _sourceRoot.Length > 0 Then
                If Not Directory.Exists(_sourceRoot) Then Return True
                Try
                    ' Leer, obwohl die Dateien des Laufs von hier stammen: der Einhaengeort ohne Karte.
                    If Not Directory.EnumerateFileSystemEntries(_sourceRoot).Any() Then Return True
                Catch ex As UnauthorizedAccessException
                Catch ex As IOException
                    Return True
                End Try
            End If
            If Not IsUnreadable(failed) Then Return False
            ' Der Ordner steht noch (oft nur im Zwischenspeicher des Systems): andere Dateien fragen, die
            ' noch nicht an der Reihe waren, ueber den Rest verteilt.
            Dim others = Enumerable.Range(index + 1, _candidates.Count - index - 1).
                Select(Function(i) _candidates(i)).Where(Function(c) c.MtpStorage Is Nothing AndAlso c.Size > 0).ToList()
            If others.Count < MinUnreadableOthers Then Return False
            Dim probes = Math.Min(MaxProbedOthers, others.Count)
            For probe = 0 To probes - 1
                If Not IsUnreadable(others(CInt(CLng(probe) * (others.Count - 1) \ (probes - 1)))) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Scheitert das Lesen der Datei? Gelesen wird ihr Ende: den Anfang mit den EXIF-Daten
        ''' haelt das System oft noch im Zwischenspeicher, auch wenn die Karte schon fort ist. Fehlende
        ''' Rechte gehoeren zur Datei und sagen nichts ueber die Quelle.</summary>
        Private Shared Function IsUnreadable(candidate As ImportCandidate) As Boolean
            Try
                Using handle = File.OpenHandle(candidate.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete)
                    Dim buffer(ProbeBytes - 1) As Byte
                    RandomAccess.Read(handle, buffer.AsSpan(), Math.Max(0, candidate.Size - ProbeBytes))
                End Using
                Return False
            Catch ex As UnauthorizedAccessException
                Return False
            Catch ex As IOException
                Return True
            End Try
        End Function

        ''' <summary>Fragt kmtpd in einer eigenen Sitzung, ob es den Speicher noch gibt und ob er
        ''' antwortet. Abgezogen fehlt er in der Liste, nach dem Wiederanstecken kann er unter einem
        ''' anderen Pfad stehen, und ein gesperrtes Telefon zeigt nichts darauf.</summary>
        Private Shared Function IsMtpStorageGone(storage As MtpStorage) As Boolean
            Try
                Using session = MtpSession.TryOpen()
                    If session Is Nothing Then Return True
                    Dim current As MtpStorage = Nothing
                    Dim storagePath = ""
                    If Not session.TryResolve(storage.Address, current, storagePath) Then Return True
                    If current.ObjectPath <> storage.ObjectPath Then Return True
                    Dim entries = session.ListFolder(current, "/", quick:=True)
                    Return entries Is Nothing OrElse entries.Count = 0
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Import.ProbeMtp", ex)
                Return True
            End Try
        End Function

        Private Shared Function DeviceOf(folder As String) As ULong?
            Dim identity = FileSystemIdentity.TryGet(folder)
            If Not identity.HasValue Then Return Nothing
            Return identity.Value.Device
        End Function

    End Class

End Namespace
