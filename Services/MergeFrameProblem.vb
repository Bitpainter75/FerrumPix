Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>Was beim Lesen einer Aufnahme fuer das Zusammenfuegen schiefging.</summary>
    Public Enum MergeFrameProblemKind
        ''' <summary>Die Aufnahme liess sich nicht lesen.</summary>
        Unreadable = 0
        ''' <summary>Gelesen, aber mit anderen Massen als die Bezugsaufnahme.</summary>
        DifferentSize = 1
    End Enum

    ''' <summary>Die Aufnahme, an der ein Lauf scheiterte, und der Grund. Der Text dazu entsteht in der
    ''' Arbeitsflaeche (MergeViewModel.RunFailureText).</summary>
    Public NotInheritable Class MergeFrameProblem
        Public ReadOnly Property Path As String
        Public ReadOnly Property Kind As MergeFrameProblemKind

        Public Sub New(path As String, kind As MergeFrameProblemKind)
            Me.Path = path
            Me.Kind = kind
        End Sub
    End Class

    ''' <summary>Merkt sich beim Lesen, welche Aufnahme fehlt oder andere Masse hat. Die Rechenkerne von
    ''' Fokusstapel und HDR geben in beiden Faellen nur Nothing zurueck; FocusStackService.Run und
    ''' HdrMergeService.Run legen diese Wache um ihre Leser und nennen danach die Aufnahme. Gehalten
    ''' werden nur Masse, nie Bildpunkte.</summary>
    Friend NotInheritable Class MergeFrameWatch
        Private ReadOnly _referencePath As String
        Private ReadOnly _lock As New Object()
        Private ReadOnly _sizes As New List(Of (Path As String, Width As Integer, Height As Integer))()
        Private _unreadablePath As String

        Public Sub New(referencePath As String)
            _referencePath = referencePath
        End Sub

        ''' <summary>Derselbe Leser, nur beobachtet. Seine Ausnahmen gehen unveraendert durch.</summary>
        Public Function Watch(path As String, load As Func(Of LinearDngImage)) As Func(Of LinearDngImage)
            Return Function()
                       Dim image = load()
                       SyncLock _lock
                           If image Is Nothing OrElse image.Pixels Is Nothing Then
                               If _unreadablePath Is Nothing Then _unreadablePath = path
                           Else
                               _sizes.Add((path, image.Width, image.Height))
                           End If
                       End SyncLock
                       Return image
                   End Function
        End Function

        ''' <summary>Die erste Aufnahme, die sich nicht lesen liess, sonst die erste mit anderen Massen als
        ''' die Bezugsaufnahme; Nothing, wenn der Lauf an etwas anderem scheiterte.</summary>
        Public Function Problem() As MergeFrameProblem
            SyncLock _lock
                If _unreadablePath IsNot Nothing Then Return New MergeFrameProblem(_unreadablePath, MergeFrameProblemKind.Unreadable)
                Dim reference = _sizes.FindIndex(Function(s) String.Equals(s.Path, _referencePath, StringComparison.Ordinal))
                If reference < 0 Then Return Nothing
                Dim expected = _sizes(reference)
                Dim other = _sizes.FindIndex(Function(s) s.Width <> expected.Width OrElse s.Height <> expected.Height)
                If other < 0 Then Return Nothing
                Return New MergeFrameProblem(_sizes(other).Path, MergeFrameProblemKind.DifferentSize)
            End SyncLock
        End Function
    End Class

End Namespace
