Imports System.Collections.Generic
Imports System.IO

Namespace Services

    ''' <summary>
    ''' Wohin Dateien und Ordner in dieser Sitzung umgezogen sind. Eine Kachel traegt nach dem Umzug der
    ''' Katalogzeilen noch kurz den alten Pfad: eine Angabe, die dann gesetzt wird, gehoert der Datei am
    ''' neuen Ort und legt am alten weder Zeile noch Begleitdatei an.
    ''' </summary>
    Friend NotInheritable Class MovedPaths

        ''' <summary>Es geht um Augenblicke nach dem Umzug; die aeltesten fallen weg.</summary>
        Private Const MaximumEntries As Integer = 50000
        Private Const MaximumSteps As Integer = 16

        Private Shared ReadOnly _gate As New Object()
        Private Shared ReadOnly _newByOld As New Dictionary(Of String, String)(PathIdentity.Comparer)
        Private Shared ReadOnly _order As New Queue(Of String)()

        Private Sub New()
        End Sub

        Friend Shared Sub Note(oldPath As String, newPath As String)
            If String.IsNullOrWhiteSpace(oldPath) OrElse String.IsNullOrWhiteSpace(newPath) OrElse PathIdentity.AreSame(oldPath, newPath) Then Return
            Dim source = Path.TrimEndingDirectorySeparator(oldPath)
            SyncLock _gate
                If Not _newByOld.ContainsKey(source) Then _order.Enqueue(source)
                _newByOld(source) = Path.TrimEndingDirectorySeparator(newPath)
                If _order.Count > MaximumEntries Then _newByOld.Remove(_order.Dequeue())
            End SyncLock
        End Sub

        ''' <summary>Der Schluessel, unter dem das Bild jetzt liegt. Unveraendert, solange am genannten Pfad eine
        ''' Datei liegt oder am neuen keine.</summary>
        Friend Shared Function Current(itemPath As String) As String
            If String.IsNullOrWhiteSpace(itemPath) Then Return itemPath
            Dim variantId As String = Nothing
            Dim filePath = VariantKey.Split(itemPath, variantId)
            Dim moved = NextPath(filePath)
            If moved Is Nothing OrElse File.Exists(filePath) Then Return itemPath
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
