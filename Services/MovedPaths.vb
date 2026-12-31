Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Wohin Dateien und Ordner in dieser Sitzung umgezogen sind. Eine Kachel traegt nach dem Umzug der
    ''' Katalogzeilen noch kurz den alten Pfad: eine Angabe, die dann gesetzt wird, gehoert der Datei am
    ''' neuen Ort und legt am alten weder Zeile noch Begleitdatei an. Was ein Lauf im Hintergrund noch aus der
    ''' alten Datei gelesen hat, faellt weg (<see cref="HasLeft"/>).
    ''' </summary>
    Friend NotInheritable Class MovedPaths

        ''' <summary>Es geht um Augenblicke nach dem Umzug; die aeltesten fallen weg.</summary>
        Private Const MaximumEntries As Integer = 50000
        Private Const MaximumSteps As Integer = 16

        Private Shared ReadOnly _gate As New Object()
        Private Shared ReadOnly _newByOld As New Dictionary(Of String, String)(PathIdentity.Comparer)
        ''' <summary>Dasselbe schon ab dem Umschreiben der Katalogzeilen, fuer <see cref="HasLeft"/>.</summary>
        Private Shared ReadOnly _leftByOld As New Dictionary(Of String, String)(PathIdentity.Comparer)
        Private Shared ReadOnly _order As New Queue(Of String)()

        ''' <summary>Zaehlt die Umzuege. Wer einen Stand davon hat, kann fragen, ob ein Pfad seither beteiligt war,
        ''' als alter oder als neuer.</summary>
        Private Shared _epoch As Long
        Private Shared ReadOnly _involved As New Dictionary(Of String, Long)(PathIdentity.Comparer)
        Private Shared ReadOnly _involvedOrder As New Queue(Of (Path As String, Epoch As Long))()
        ''' <summary>Was bis hierher geschah, ist vergessen: wer frueher gelesen hat, gilt als betroffen.</summary>
        Private Shared _forgottenEpoch As Long
        ''' <summary>Pfade eines laufenden Stapels, je mit der Zahl der Stapel (<see cref="BeginMoving"/>).</summary>
        Private Shared ReadOnly _inMotion As New Dictionary(Of String, Integer)(PathIdentity.Comparer)

        Private Sub New()
        End Sub

        Friend Shared Sub Note(oldPath As String, newPath As String)
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) OrElse PathIdentity.AreSame(oldPath, newPath) Then Return
            SyncLock _gate
                NoteLeaving(oldPath, newPath)
                _newByOld(Path.TrimEndingDirectorySeparator(oldPath)) = Path.TrimEndingDirectorySeparator(newPath)
            End SyncLock
        End Sub

        ''' <summary>Vor dem Umschreiben der Katalogzeilen, in dessen Transaktion: <see cref="Current"/> nennt den
        ''' neuen Pfad erst danach (<see cref="Note"/>), <see cref="HasLeft"/> gilt schon.</summary>
        Friend Shared Sub NoteLeaving(oldPath As String, newPath As String)
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) Then Return
            Dim source = Path.TrimEndingDirectorySeparator(oldPath)
            SyncLock _gate
                If Not _leftByOld.ContainsKey(source) Then _order.Enqueue(source)
                _leftByOld(source) = Path.TrimEndingDirectorySeparator(newPath)
                Involve({source, Path.TrimEndingDirectorySeparator(newPath)})
                If _order.Count > MaximumEntries Then
                    Dim oldest = _order.Dequeue()
                    _leftByOld.Remove(oldest)
                    _newByOld.Remove(oldest)
                End If
            End SyncLock
        End Sub

        ''' <summary>Nur unter der Sperre.</summary>
        Private Shared Sub Involve(paths As IEnumerable(Of String))
            _epoch += 1
            For Each part In paths
                _involved(part) = _epoch
                _involvedOrder.Enqueue((part, _epoch))
            Next
            While _involvedOrder.Count > 2 * MaximumEntries
                Dim oldest = _involvedOrder.Dequeue()
                Dim latest As Long
                If _involved.TryGetValue(oldest.Path, latest) AndAlso latest = oldest.Epoch Then _involved.Remove(oldest.Path)
                _forgottenEpoch = oldest.Epoch
            End While
        End Sub

        Friend Shared ReadOnly Property Epoch As Long
            Get
                SyncLock _gate
                    Return _epoch
                End SyncLock
            End Get
        End Property

        ''' <summary>War die Datei oder einer ihrer Ordner seit <paramref name="since"/> alter oder neuer Pfad eines
        ''' Umzugs, oder ist sie es gerade? Ohne Dateizugriff.</summary>
        Friend Shared Function InvolvedSince(filePath As String, since As Long) As Boolean
            SyncLock _gate
                If _epoch = since AndAlso _inMotion.Count = 0 Then Return False
                If since < _forgottenEpoch Then Return True
                Dim part = filePath
                While Not String.IsNullOrEmpty(part)
                    Dim latest As Long
                    If _inMotion.ContainsKey(part) OrElse (_involved.TryGetValue(part, latest) AndAlso latest > since) Then Return True
                    part = Path.GetDirectoryName(part)
                End While
                Return False
            End SyncLock
        End Function

        ''' <summary>Fuer einen Stapel, in dem Dateien die Namen anderer bekommen: vom ersten Umbenennen bis hinter die
        ''' Katalogzeilen (Dispose) ist an diesen Pfaden offen, welche Zeile zu welcher Datei gehoert. Wer dazwischen
        ''' liest, traegt nichts ein, auch danach nicht.</summary>
        Friend Shared Function BeginMoving(paths As IEnumerable(Of String)) As IDisposable
            Dim held = paths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).Select(Function(p) Path.TrimEndingDirectorySeparator(p)).
                Distinct(PathIdentity.Comparer).ToList()
            SyncLock _gate
                Involve(held)
                For Each part In held
                    Dim count As Integer
                    _inMotion.TryGetValue(part, count)
                    _inMotion(part) = count + 1
                Next
            End SyncLock
            Return New Motion(held)
        End Function

        Private NotInheritable Class Motion
            Implements IDisposable

            Private _paths As List(Of String)

            Public Sub New(paths As List(Of String))
                _paths = paths
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                SyncLock _gate
                    If _paths Is Nothing Then Return
                    Involve(_paths)
                    For Each part In _paths
                        If _inMotion(part) > 1 Then _inMotion(part) -= 1 Else _inMotion.Remove(part)
                    Next
                    _paths = Nothing
                End SyncLock
            End Sub
        End Class

        ''' <summary>Ist das Bild von hier umgezogen, und liegt hier kein neues? Wer in den Katalog schreibt, was
        ''' er vorher aus der Datei gelesen hat, fragt das IN seiner Transaktion: die Zeilen ziehen selbst in
        ''' einer um, geschrieben wird also davor (und die Zeile zieht mit) oder gar nicht. Am neuen Ort liest
        ''' der naechste Lauf. Aendert sich nur die Schreibweise und unterscheidet das Laufwerk sie nicht, fuehrt
        ''' der alte Pfad weiter zur Datei: dann entscheidet die Liste des Ordners.</summary>
        Friend Shared Function HasLeft(itemPath As String) As Boolean
            If String.IsNullOrWhiteSpace(itemPath) Then Return False
            Dim filePath = VariantKey.FileOf(itemPath)
            Dim part = filePath
            Dim target As String = Nothing
            SyncLock _gate
                While Not String.IsNullOrEmpty(part) AndAlso Not _leftByOld.TryGetValue(part, target)
                    part = Path.GetDirectoryName(part)
                End While
            End SyncLock
            If target Is Nothing Then Return False
            Return Not File.Exists(filePath) OrElse Not CaseOnlyRename.HasOldName(part, target)
        End Function

        ''' <summary>Der Schluessel, unter dem das Bild jetzt liegt. Unveraendert, solange am genannten Pfad eine
        ''' Datei liegt oder am neuen keine.</summary>
        Friend Shared Function Current(itemPath As String) As String
            If String.IsNullOrWhiteSpace(itemPath) Then Return itemPath
            Dim variantId As String = Nothing
            Dim filePath = VariantKey.Split(itemPath, variantId)
            Dim moved = NextPath(filePath)
            If moved Is Nothing OrElse Not HasLeft(filePath) Then Return itemPath
            For i = 1 To MaximumSteps
                If File.Exists(moved) Then Return VariantKey.Make(moved, variantId)
                moved = NextPath(moved)
                If moved Is Nothing Then Exit For
            Next
            Return itemPath
        End Function

        ''' <summary>Der naechste Ort der Datei, selbst umgezogen oder mit einem ihrer Ordner.</summary>
        Private Shared Function NextPath(filePath As String) As String
            SyncLock _gate
                If _newByOld.Count = 0 Then Return Nothing
                Dim part = filePath
                While Not String.IsNullOrEmpty(part)
                    Dim target As String = Nothing
                    If _newByOld.TryGetValue(part, target) Then Return target & filePath.Substring(part.Length)
                    part = Path.GetDirectoryName(part)
                End While
                Return Nothing
            End SyncLock
        End Function

    End Class

End Namespace
