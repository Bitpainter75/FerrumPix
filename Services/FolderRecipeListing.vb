Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Beantwortet fuer die Kacheln eines Ordners aus EINER Auflistung, dass neben einem Bild
    ''' keine .fpxmp liegt, statt je Bild danach zu fragen.
    '''
    ''' <para>NUR ZUM ANZEIGEN DER KACHELN, und nur das Nein: liegt eine Begleitdatei da oder ist etwas
    ''' unklar, heisst die Antwort "nicht bekannt", und der Aufrufer fragt die Platte. Jeder Schreibweg
    ''' fragt ohnehin selbst.</para>
    '''
    ''' <para>EINE AUFLISTUNG GILT NUR KURZ und wird danach geprueft: entsteht waehrenddessen eine
    ''' Begleitdatei (anderes Programm, Freigabe ohne Meldungen), waere das Nein falsch gewesen, das eine
    ''' Einzelfrage richtig beantwortet haette. Am Ende der Frist wird deshalb einmal neu aufgelistet und
    ''' fuer jedes Bild, das ein Nein bekam und inzwischen eine Begleitdatei hat, die mitgegebene
    ''' Nachpruefung gerufen. Ohne weitere Fragen ist danach Ruhe.</para></summary>
    Friend NotInheritable Class FolderRecipeListing

        ''' So viele Fragen je Ordner gehen erst an die Platte: fuer wenige Bilder lohnt keine Auflistung.
        Private Const ProbesBeforeListing As Integer = 8
        Private Const MaxFolders As Integer = 64
        Private Const ShortestWindowMs As Long = 3000
        Private Const LongestWindowMs As Long = 60000

        ''' Versteckte Dateien gehoeren dazu, und ein Ordner ohne Leserecht muss einen Fehler geben statt
        ''' einer leeren Liste.
        Private Shared ReadOnly ListingOptions As New EnumerationOptions With {
            .RecurseSubdirectories = False,
            .MatchCasing = MatchCasing.CaseInsensitive,
            .AttributesToSkip = 0,
            .IgnoreInaccessible = False
        }

        Private NotInheritable Class FolderState
            Public ReadOnly Folder As String
            Public Probes As Integer = 0
            Public Listing As Boolean = False
            ''' Nothing: keine gueltige Auflistung.
            Public Names As HashSet(Of String) = Nothing
            ''' Zaehlt jedes Verwerfen; eine Auflistung, die davor begann, gilt nicht mehr.
            Public Version As Integer = 0
            ''' Beendet die laufende Frist vorzeitig; Nothing, solange keine laeuft.
            Public Wake As TaskCompletionSource = Nothing
            ''' Die Bilder, die ein Nein bekamen, mit ihrer Nachpruefung.
            Public ReadOnly Answered As New Dictionary(Of String, Action)(StringComparer.Ordinal)

            Public Sub New(folder As String)
                Me.Folder = folder
            End Sub
        End Class

        Private Shared ReadOnly _lock As New Object()
        Private Shared ReadOnly _folders As New Dictionary(Of String, FolderState)(PathIdentity.Comparer)

        ''' <summary>Ersetzt fuer die Pruefung die kuerzeste Frist.</summary>
        Friend Shared WindowMsForChecks As Long = 0
        ''' <summary>Wie oft aufgelistet wurde, fuer die Pruefung.</summary>
        Friend Shared ListingCount As Integer = 0

        Private Sub New()
        End Sub

        ''' <summary>True: neben dieser Datei liegt sicher keine .fpxmp. False: nicht bekannt, die
        ''' Platte fragen. <paramref name="recheck"/> laeuft auf einem Hintergrundfaden, falls das Nein
        ''' sich als ueberholt herausstellt.</summary>
        Public Shared Function KnownWithoutRecipe(filePath As String, recheck As Action) As Boolean
            If String.IsNullOrEmpty(filePath) Then Return False
            Dim folder = Path.GetDirectoryName(filePath)
            If String.IsNullOrEmpty(folder) Then Return False
            SyncLock _lock
                Dim state As FolderState = Nothing
                If Not _folders.TryGetValue(folder, state) Then
                    ' Wer viele Ordner durchblaettert, soll keine Namen ansammeln. Ein Ordner mit
                    ' offener Nachpruefung bleibt.
                    If _folders.Count >= MaxFolders Then DropIdleFoldersLocked()
                    If _folders.Count >= MaxFolders Then Return False
                    state = New FolderState(folder)
                    _folders(folder) = state
                End If
                If state.Names Is Nothing Then
                    state.Probes += 1
                    If state.Probes >= ProbesBeforeListing Then
                        ' Laeuft noch die Frist einer verworfenen Auflistung, folgt die neue sofort.
                        If state.Listing Then state.Wake?.TrySetResult() Else StartListingLocked(state)
                    End If
                    Return False
                End If
                If state.Names.Contains(NameKey(Path.GetFileName(RawSidecarService.SidecarPathFor(filePath)))) Then Return False
                state.Answered(filePath) = recheck
                Return True
            End SyncLock
        End Function

        ''' <summary>In diesem Ordner hat sich eine Begleitdatei geaendert: bis zur naechsten Auflistung
        ''' geht jede Frage an die Platte.</summary>
        Public Shared Sub Discard(folder As String)
            If String.IsNullOrEmpty(folder) Then Return
            SyncLock _lock
                Dim state As FolderState = Nothing
                If Not _folders.TryGetValue(folder, state) Then Return
                state.Names = Nothing
                state.Version += 1
            End SyncLock
        End Sub

        ''' <summary>Die Galerie wechselt den Ordner: jeder Besuch beginnt mit einer frischen
        ''' Auflistung, sonst galte beim schnellen Zurueckkehren die des letzten.</summary>
        Public Shared Sub DiscardAll()
            SyncLock _lock
                For Each state In _folders.Values
                    state.Names = Nothing
                    state.Version += 1
                Next
            End SyncLock
        End Sub

        Private Shared Sub DropIdleFoldersLocked()
            Dim idle As New List(Of String)()
            For Each entry In _folders
                If Not entry.Value.Listing AndAlso entry.Value.Answered.Count = 0 Then idle.Add(entry.Key)
            Next
            For Each folder In idle
                _folders.Remove(folder)
            Next
        End Sub

        Private Shared Sub StartListingLocked(state As FolderState)
            state.Listing = True
            Task.Run(Function() ListWhileAskedAsync(state))
        End Sub

        ''' <summary>Listet auf, wartet die Frist ab und prueft nach, solange in der Frist gefragt
        ''' wurde. Die Auflistung zum Nachpruefen ist zugleich die der naechsten Frist.</summary>
        Private Shared Async Function ListWhileAskedAsync(state As FolderState) As Task
            While True
                Dim version As Integer
                Dim open As List(Of KeyValuePair(Of String, Action))
                SyncLock _lock
                    version = state.Version
                    open = New List(Of KeyValuePair(Of String, Action))(state.Answered)
                    state.Answered.Clear()
                    ' Waehrend der Auflistung geht jede Frage an die Platte.
                    state.Names = Nothing
                End SyncLock

                Dim watch = Stopwatch.StartNew()
                Dim names = ReadNames(state.Folder)
                Dim windowMs = Math.Max(If(WindowMsForChecks > 0, WindowMsForChecks, ShortestWindowMs),
                                        Math.Min(LongestWindowMs, watch.ElapsedMilliseconds * 20))

                SyncLock _lock
                    ' Inzwischen verworfen: diese Auflistung kennt die Aenderung vielleicht nicht.
                    If names Is Nothing Then
                        state.Listing = False
                    ElseIf state.Version = version Then
                        state.Names = names
                    End If
                    state.Probes = 0
                End SyncLock

                For Each entry In open
                    If StillWithout(entry.Key, names) Then Continue For
                    Try
                        entry.Value?.Invoke()
                    Catch ex As Exception
                        DiagnosticLogService.LogException("FolderRecipeListing.Recheck", ex)
                    End Try
                Next

                If names Is Nothing Then Return
                Dim wake As New TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                SyncLock _lock
                    state.Wake = wake
                End SyncLock
                Await Task.WhenAny(Task.Delay(CInt(windowMs)), wake.Task).ConfigureAwait(False)
                SyncLock _lock
                    state.Wake = Nothing
                    If state.Answered.Count = 0 AndAlso state.Probes < ProbesBeforeListing Then
                        state.Names = Nothing
                        state.Listing = False
                        state.Probes = 0
                        Return
                    End If
                End SyncLock
            End While
        End Function

        Private Shared Function StillWithout(filePath As String, names As HashSet(Of String)) As Boolean
            Dim sidecar = RawSidecarService.SidecarPathFor(filePath)
            ' Auflistung gescheitert: einzeln nachsehen.
            If names Is Nothing Then Return Not File.Exists(sidecar)
            Return Not names.Contains(NameKey(Path.GetFileName(sidecar)))
        End Function

        ''' <summary>Die Namen aller .fpxmp des Ordners, Nothing wenn er sich nicht lesen laesst.</summary>
        Private Shared Function ReadNames(folder As String) As HashSet(Of String)
            Interlocked.Increment(ListingCount)
            Try
                Dim names As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                For Each file In Directory.EnumerateFiles(folder, "*" & RawSidecarService.Extension, ListingOptions)
                    names.Add(NameKey(Path.GetFileName(file)))
                Next
                Return names
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Verglichen wird grosszuegig (Gross/klein, zerlegte Umlaute): zu viele Treffer kosten
        ''' nur eine Einzelfrage, ein verfehlter waere ein falsches Nein.</summary>
        Private Shared Function NameKey(name As String) As String
            Try
                Return name.Normalize(NormalizationForm.FormC)
            Catch
                Return name
            End Try
        End Function

    End Class

End Namespace
