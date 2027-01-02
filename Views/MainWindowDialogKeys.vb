Imports System
Imports System.Linq
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.VisualTree
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>
    ''' WEM EINE TASTE GEHOERT, SOLANGE EIN DIALOG OFFEN IST: dem Element im Dialog, das den Fokus hat,
    ''' sonst niemandem. Der Fokus liegt oft noch auf der Ansicht dahinter, und ohne diese Grenze
    ''' blaetterte, loeschte oder bearbeitete sie weiter, waehrend vorne der Dialog steht.
    ''' </summary>
    Partial Public Class MainWindow

        ''' <summary>Liegt das Element in dieser Dialogflaeche, auch in ihren Aufklapplisten und
        ''' Kontextmenues? Die stehen in einem eigenen Fenster und haengen nur logisch darunter.</summary>
        Friend Shared Function IsWithinOverlay(overlay As Control, source As Object) As Boolean
            If overlay Is Nothing Then Return False
            Dim current = TryCast(source, Visual)
            ' Nur bis zum Fenster: ueber ihm steht im sichtbaren Baum ein Element, das logisch wieder unter
            ' ihm haengt, der Weg liefe im Kreis.
            While current IsNot Nothing AndAlso TypeOf current IsNot Window
                If current Is overlay Then Return True
                current = If(TypeOf current Is Primitives.PopupRoot OrElse TypeOf current Is Primitives.OverlayPopupHost,
                             TryCast(DirectCast(current, StyledElement).Parent, Visual),
                             If(current.GetVisualParent(), TryCast(DirectCast(current, StyledElement).Parent, Visual)))
            End While
            Return False
        End Function

        ''' <summary>Kommt die Taste nicht aus dem offenen Dialog? Dann ginge sie an die Ansicht dahinter und
        ''' ist verbraucht. CMD+Q und CMD+W bleiben dem System.</summary>
        Private Function IsKeptFromView(e As KeyEventArgs) As Boolean
            Return Not IsWithinOverlay(_dialogOverlay, e.Source) AndAlso
                   Not PlatformShortcutService.IsMacCloseShortcut(e.Key, e.KeyModifiers)
        End Function

        ''' <summary>TAB bleibt im Dialog. KeyboardNavigation.TabNavigation="Cycle" allein reicht nicht,
        ''' weil sich die fokussierbaren Elemente ueber mehrere verschachtelte UserControls
        ''' (BatchResizeDialogView usw.) verteilen und Avalonia die Suche dann in die Ansicht dahinter
        ''' eskalieren laesst.</summary>
        Private Shared Sub CycleFocusWithin(overlay As Control, backwards As Boolean)
            If overlay Is Nothing Then Return

            Dim focusables = overlay.GetVisualDescendants().
                OfType(Of Control)().
                Where(Function(c) c.Focusable AndAlso c.IsEffectivelyEnabled AndAlso c.IsEffectivelyVisible).
                ToList()
            If focusables.Count = 0 Then Return

            Dim current = TryCast(TopLevel.GetTopLevel(overlay)?.FocusManager?.GetFocusedElement(), Control)
            Dim index = If(current IsNot Nothing, focusables.IndexOf(current), -1)

            Dim nextIndex As Integer
            If index < 0 Then
                nextIndex = If(backwards, focusables.Count - 1, 0)
            Else
                nextIndex = index + If(backwards, -1, 1)
                If nextIndex < 0 Then nextIndex = focusables.Count - 1
                If nextIndex >= focusables.Count Then nextIndex = 0
            End If

            focusables(nextIndex).Focus()
        End Sub

        ''' <summary>Solange die Ladeanzeige zu sehen ist, wirkt keine Taste; ESC bricht ab, wo die Anzeige
        ''' das X dafuer hat. Gefragt wird ihr sichtbarer Zustand selbst, eine eigene Sperre koennte nach
        ''' einem Fehler stehen bleiben. Ein Dialog liegt davor und behaelt seine Tasten. Die
        ''' Wiederholungen eines hier begonnenen Drucks gelten auch nach dem Ende nicht.</summary>
        Private Function SwallowsKeyWhileBusy(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If Not IsBusyOverlayInFront(vm) OrElse PlatformShortcutService.IsMacCloseShortcut(e.Key, e.KeyModifiers) Then Return False
            Select Case e.Key
                Case Key.Escape
                    _escapePressUsed = True
                    If vm.CanCancelBusyOverlay Then vm.RequestBusyOverlayCancel()
                Case Key.Delete
                    _deleteKeyHeld = True
                    _deleteReleasedTick = 0
                    _deleteHoldRemovesDraftPoints = False
                Case Else
                    RememberMarkKey(e.Key)
            End Select
            e.Handled = True
            Return True
        End Function

        Private Shared Function IsBusyOverlayInFront(vm As MainWindowViewModel) As Boolean
            Return vm.ShowsDocumentOpen AndAlso Not vm.IsDialogOpen AndAlso Not vm.IsPrintDialogOpen
        End Function

        ''' <summary>Die Dialoge, die in einer Ansicht liegen statt im Fenster: Collage und Stichwoerter
        ''' verwalten in der Galerie, Neues Bild im Editor. ESC schliesst wie Abbrechen, TAB bleibt im Dialog, alles andere
        ''' bekommt nur ein Element des Dialogs. True heisst: hier ist Schluss.</summary>
        Private Function HandleViewDialogKey(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            Dim close As Action = Nothing
            Dim overlay = OpenViewDialog(vm, close)
            If close Is Nothing OrElse PlatformShortcutService.IsMacCloseShortcut(e.Key, e.KeyModifiers) Then Return False

            Dim inside = IsWithinOverlay(overlay, e.Source)
            Select Case e.Key
                Case Key.Escape
                    ' Eine aufgeklappte Liste schliesst ihr ESC selbst.
                    If inside AndAlso IsInOpenDropDown(e.Source) Then Return True
                    ' Die Wiederholungen dieses Drucks gaelten sonst der Ansicht dahinter.
                    _escapePressUsed = True
                    close()
                    e.Handled = True
                Case Key.Tab
                    CycleFocusWithin(overlay, e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    e.Handled = True
                Case Else
                    e.Handled = Not inside
            End Select
            Return True
        End Function

        ''' <summary>Die Flaeche des offenen Dialogs der sichtbaren Ansicht und wie er schliesst.
        ''' <paramref name="close"/> bleibt Nothing, wenn keiner offen ist.</summary>
        Private Function OpenViewDialog(vm As MainWindowViewModel, ByRef close As Action) As Control
            Dim view As Control = Nothing
            If vm.CurrentMode = AppMode.Gallery AndAlso vm.Gallery IsNot Nothing Then
                Dim gallery = vm.Gallery
                If gallery.IsCollageDialogOpen Then
                    close = AddressOf gallery.CloseCollageDialog
                ElseIf gallery.IsKeywordManagerOpen Then
                    close = AddressOf gallery.KeywordManager.Close
                Else
                    Return Nothing
                End If
                _modeViews.TryGetValue(gallery, view)
                Return TryCast(view, GalleryView)?.OpenDialogOverlay
            End If
            If vm.CurrentMode = AppMode.Editor AndAlso vm.Editor IsNot Nothing AndAlso vm.Editor.IsNewDocumentDialogOpen Then
                close = AddressOf vm.Editor.CloseNewDocumentDialog
                _modeViews.TryGetValue(vm.Editor, view)
                Return TryCast(view, EditorView)?.OpenDialogOverlay
            End If
            Return Nothing
        End Function
    End Class
End Namespace
