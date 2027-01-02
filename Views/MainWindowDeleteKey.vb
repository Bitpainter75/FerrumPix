Imports System
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports FerrumPix.Controls
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>
    ''' ENTF im Editor: am Fenster-Tunnel, damit sie unabhaengig vom Fokus wirkt. WAS sie trifft,
    ''' entscheidet <c>EditorViewModel.ApplyDeleteShortcut</c>; hier steht nur, wem die Taste gehoert
    ''' und dass eine GEHALTENE Taste hoechstens einmal loescht. Sonst fielen nacheinander Licht,
    ''' Ebene und Datei, und nach der Datei ginge es in der Galerie weiter. Dort und im Betrachter gilt
    ''' dasselbe: ohne Rueckfrage fiele sonst ein Bild nach dem anderen.
    ''' </summary>
    Partial Public Class MainWindow

        ''' <summary>Folgt ein Druck so schnell auf das Loslassen, ist es die Wiederholung einer
        ''' gehaltenen Taste: manche X11-Server melden zwischen zwei Wiederholungen ein Loslassen.</summary>
        Private Const DeleteRepeatPairMs As Long = 50

        Private _deleteKeyHeld As Boolean
        ''' Wann ENTF losgelassen wurde, 0 solange sie unten ist.
        Private _deleteReleasedTick As Long
        ''' Hat dieser Druck im Pfad-Entwurf begonnen? Dann nimmt die gehaltene Taste Punkt fuer Punkt.
        Private _deleteHoldRemovesDraftPoints As Boolean

        Private Sub InstallDeleteKeyHooks()
            Me.AddHandler(InputElement.KeyUpEvent, AddressOf OnDeleteKeyUp, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Das Loslassen in einem anderen Fenster kommt hier nicht an.
            AddHandler Deactivated, Sub(s, e) ReleaseDeleteKey()
        End Sub

        Private Sub OnDeleteKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key = Key.Delete AndAlso _deleteKeyHeld Then _deleteReleasedTick = Math.Max(1L, Environment.TickCount64)
        End Sub

        Private Sub ReleaseDeleteKey()
            _deleteKeyHeld = False
            _deleteReleasedTick = 0
            _deleteHoldRemovesDraftPoints = False
        End Sub

        ''' <summary>Die Wiederholung einer gehaltenen ENTF-Taste. True heisst: verbraucht,
        ''' in jedem Modus, denn nach dem Loeschen der Datei steht die Galerie da. Ein Textfeld
        ''' behaelt seine Wiederholungen.</summary>
        Private Function SwallowsHeldDelete(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.Delete OrElse Not _deleteKeyHeld Then Return False
            If _deleteReleasedTick <> 0 AndAlso Environment.TickCount64 - _deleteReleasedTick > DeleteRepeatPairMs Then
                ReleaseDeleteKey()
                Return False
            End If
            _deleteReleasedTick = 0
            If PlatformShortcutService.IsTextFieldSource(e.Source) Then Return False
            If _deleteHoldRemovesDraftPoints Then
                If vm.CurrentMode = AppMode.Editor AndAlso Not vm.IsDialogOpen AndAlso
                   vm.Editor IsNot Nothing AndAlso vm.Editor.HasPathDraft Then
                    vm.Editor.RemoveLastPathDraftPoint()
                Else
                    _deleteHoldRemovesDraftPoints = False
                End If
            End If
            e.Handled = True
            Return True
        End Function

        ''' <summary>Der erste Druck auf ENTF in Galerie oder Betrachter: merkt ihn sich, damit die
        ''' Wiederholungen nichts Weiteres loeschen. Was er trifft, entscheidet die Ansicht.</summary>
        Private Sub NoteDeleteKey(vm As MainWindowViewModel, e As KeyEventArgs)
            If e.Key <> Key.Delete OrElse PlatformShortcutService.IsTextFieldSource(e.Source) Then Return
            If vm.CurrentMode <> AppMode.Gallery AndAlso vm.CurrentMode <> AppMode.Viewer Then Return
            _deleteKeyHeld = True
            _deleteReleasedTick = 0
            _deleteHoldRemovesDraftPoints = False
        End Sub

        ''' <summary>Der erste Druck auf ENTF im Editor. False heisst: die Taste geht an das Element
        ''' mit dem Fokus. Ein Textfeld loescht Zeichen, die Verlaufsleiste ihren markierten Farbstopp.
        ''' In einer Auswahlliste trifft ENTF nur, was auf der Buehne markiert ist, nie Ebene oder
        ''' Datei.</summary>
        Private Function HandleEditorDelete(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.Delete OrElse vm.CurrentMode <> AppMode.Editor OrElse vm.Editor Is Nothing Then Return False
            _deleteKeyHeld = True
            _deleteReleasedTick = 0
            _deleteHoldRemovesDraftPoints = False
            If TypeOf e.Source Is GradientStopEditor Then Return False
            If PlatformShortcutService.IsTextFieldSource(e.Source) Then Return False
            _deleteHoldRemovesDraftPoints = vm.Editor.HasPathDraft
            If PlatformShortcutService.IsInputFieldSource(e.Source) Then
                If Not vm.Editor.TryDeleteStageTarget() Then Return False
            Else
                vm.Editor.ApplyDeleteShortcut()
            End If
            e.Handled = True
            Return True
        End Function
    End Class
End Namespace
