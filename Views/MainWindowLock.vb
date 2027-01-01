Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Primitives
Imports Avalonia.Input
Imports Avalonia.Interactivity
Imports Avalonia.Threading
Imports Avalonia.VisualTree
Imports FerrumPix.Controls
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Views

    ''' <summary>
    ''' Das Anmeldefenster im Fenster: zeigen, Eingaben sperren, die Zeit ohne Eingabe messen.
    '''
    ''' <para>GESPERRT IST: jede Taste ausser denen im Anmeldefenster (der Tunnel des Fensters
    ''' laesst nur sie durch, <see cref="HandleLockedKey"/>), jede Maus und jedes Ablegen (der deckende
    ''' Grund des Anmeldefensters liegt ueber allem ausser der Fensterleiste und nimmt nichts an;
    ''' die Leiste bietet gesperrt nur Ziehen, Doppelklick und die Fensterknoepfe,
    ''' <see cref="ApplyLockChrome"/>), Kontextmenue und offene
    ''' Aufklappfenster (beim Sperren geschlossen), Dialoge (sie liegen darunter und warten). Was im
    ''' Hintergrund laeuft, laeuft weiter.</para>
    '''
    ''' <para>DIE ZEIT OHNE EINGABE zaehlt jede Taste, jeden Mausdruck, jede Bewegung und jedes Rad
    ''' am Fenster, auch schon behandelte. Im Browser kommen dieselben Eingaben ueber die Bruecke
    ''' herein und zaehlen ebenso.</para>
    ''' </summary>
    Partial Public Class MainWindow

        Private _lockScreenView As LockScreenView
        Private _lockIdleTimer As DispatcherTimer

        ''' <summary>Die nativen Videoflaechen, die beim Sperren verborgen wurden, mit ihrem Stand
        ''' davor. Eine native Flaeche laege sonst ueber dem Anmeldefenster.</summary>
        Private ReadOnly _videoHiddenByLock As New List(Of Control)

        ''' <summary>Meldet die Eingaben fuer die Zeit ohne Eingabe an und startet die Uhr. Aus dem
        ''' Konstruktor.</summary>
        Private Sub InstallAppLockHooks()
            Me.AddHandler(InputElement.KeyDownEvent, New EventHandler(Of KeyEventArgs)(Sub(s, e) AppLockService.NoteActivity()),
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerPressedEvent, New EventHandler(Of PointerPressedEventArgs)(Sub(s, e) AppLockService.NoteActivity()),
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerMovedEvent, New EventHandler(Of PointerEventArgs)(Sub(s, e) AppLockService.NoteActivity()),
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerWheelChangedEvent, New EventHandler(Of PointerWheelEventArgs)(Sub(s, e) AppLockService.NoteActivity()),
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Gesperrt behaelt das Kennwortfeld den Fokus: holt ihn sich etwas anderes (eine Ansicht
            ' fragt nach dem Betreten mit Hintergrundvorrang nach ihm, ein Dialog darunter beim
            ' Oeffnen), geht er sofort zurueck.
            Me.AddHandler(InputElement.GotFocusEvent, New EventHandler(Of FocusChangedEventArgs)(AddressOf OnFocusWhileLocked),
                          RoutingStrategies.Bubble, handledEventsToo:=True)
            ' Alle zehn Sekunden reicht: die kuerzeste Zeit sind fuenf Minuten.
            _lockIdleTimer = New DispatcherTimer With {.Interval = TimeSpan.FromSeconds(10)}
            AddHandler _lockIdleTimer.Tick, Sub(s, e) AppLockService.CheckIdle()
            _lockIdleTimer.Start()
            InstallWindowLockButtonPlacement()
            InstallWindowBreadcrumbPlacement()
        End Sub

        ''' <summary>Abstand des Knopfs "Sperren" zum Logo, wenn das rechts in der Leiste steht, in
        ''' Punkten. Beide liegen im selben Gitter der Leiste, der Innenrand der Leiste wirkt auf
        ''' beide gleich.</summary>
        Friend Const WindowLockButtonGap As Double = 8.0

        ''' <summary>Sichtbarer Abstand des Knopfs "Sperren" zu den eigenen Fensterknoepfen bzw. zur
        ''' rechten Fensterkante, in Punkten. Knoepfe und Kante liegen ausserhalb der Leiste; der
        ''' Innenrand der Leiste (Border.toolbar) wird deshalb vom Rand des Knopfs abgezogen.</summary>
        Friend Const WindowLockButtonEdgeGap As Double = 18.0

        ''' <summary>Der Knopf "Sperren" oben rechts in der Fensterleiste (WindowLockButton) steht
        ''' links neben dem, was die rechte Kante belegt: die eigenen Fensterknoepfe, wenn sie
        ''' rechts sitzen; das Logo, wenn es dort steht (Knoepfe links, oder macOS mit den nativen
        ''' Knoepfen links); sonst, etwa im Browser ohne Fensterknoepfe, die Kante selbst. Beides
        ''' kann sich verschieben (Einstellung der Knopfseite, Aktualisierungshinweis am Logo,
        ''' Sprache), deshalb folgt der Knopf ihren Massen statt einer festen Zahl.</summary>
        Private Sub InstallWindowLockButtonPlacement()
            Dim host = Me.FindControl(Of Border)("CustomWindowControlsHost")
            Dim logo = Me.FindControl(Of StackPanel)("WindowLogoPanel")
            Dim follow = Sub(s As Object, e As AvaloniaPropertyChangedEventArgs)
                             If e.Property Is BoundsProperty OrElse e.Property Is IsVisibleProperty OrElse
                                e.Property Is MarginProperty OrElse e.Property Is HorizontalAlignmentProperty OrElse
                                e.Property Is Grid.ColumnProperty Then
                                 PlaceWindowLockButton()
                             End If
                         End Sub
            Dim bar = Me.FindControl(Of Border)("TopWindowDragArea")
            If host IsNot Nothing Then AddHandler host.PropertyChanged, follow
            If logo IsNot Nothing Then AddHandler logo.PropertyChanged, follow
            If bar IsNot Nothing Then
                AddHandler bar.PropertyChanged,
                    Sub(s As Object, e As AvaloniaPropertyChangedEventArgs)
                        If e.Property Is Border.PaddingProperty Then PlaceWindowLockButton()
                    End Sub
            End If
            PlaceWindowLockButton()
        End Sub

        ''' <summary>Setzt den rechten Rand des Knopfs "Sperren" nach der Regel in
        ''' <see cref="InstallWindowLockButtonPlacement"/>.</summary>
        Friend Sub PlaceWindowLockButton()
            Dim button = Me.FindControl(Of Button)("WindowLockButton")
            If button Is Nothing Then Return
            Dim host = Me.FindControl(Of Border)("CustomWindowControlsHost")
            Dim logo = Me.FindControl(Of StackPanel)("WindowLogoPanel")
            ' Der Knopf steht im Gitter der Leiste, also innerhalb ihres Innenrands; Fensterknoepfe
            ' und Fensterkante messen von aussen. Der Innenrand kommt aus dem Stil der Leiste.
            Dim bar = Me.FindControl(Of Border)("TopWindowDragArea")
            Dim barPadding = If(bar IsNot Nothing, bar.Padding.Right, 0.0)
            Dim inset = Math.Max(0.0, WindowLockButtonEdgeGap - barPadding)
            If host IsNot Nothing AndAlso host.IsVisible AndAlso
               host.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right Then
                inset = Math.Max(0.0, host.Margin.Right + host.Bounds.Width + WindowLockButtonEdgeGap - barPadding)
            ElseIf logo IsNot Nothing AndAlso Grid.GetColumn(logo) = 2 Then
                inset = logo.Margin.Right + logo.Bounds.Width + WindowLockButtonGap
            End If
            Dim wanted = New Thickness(0, 0, inset, 0)
            If button.Margin <> wanted Then button.Margin = wanted
        End Sub

        ''' <summary>So breit soll der Pfad mindestens werden koennen, bevor er die Fenstermitte
        ''' verlaesst, in Punkten.</summary>
        Private Const WindowBreadcrumbCenteredWidth As Double = 320.0

        ''' <summary>Abstand des Pfads zu Logo, Hinweis und Knoepfen, in Punkten.</summary>
        Private Const WindowBreadcrumbGap As Double = 16.0

        ''' <summary>So breit wird der Dateiname hoechstens, solange keine Aufnahmedaten gewaehlt sind,
        ''' in Punkten.</summary>
        Private Const WindowTitleNameWidth As Double = 420.0

        ''' <summary>Der Pfad der Galerie und der Titel mit Aufnahmedaten folgen der Breite der Leiste und
        ''' allem, was links und rechts darin steht: Logo mit Aktualisierungshinweis, "Sperren" und
        ''' Fensterknoepfe.</summary>
        Private Sub InstallWindowBreadcrumbPlacement()
            Dim follow = Sub(s As Object, e As AvaloniaPropertyChangedEventArgs)
                             If e.Property Is BoundsProperty OrElse e.Property Is IsVisibleProperty Then
                                 PlaceWindowBreadcrumb()
                             End If
                         End Sub
            For Each partName In {"TopWindowDragArea", "WindowBreadcrumbHost", "WindowLogoPanel", "WindowLockButton",
                              "CustomWindowControlsHost", "WindowTitleFactList"}
                Dim part = Me.FindControl(Of Control)(partName)
                If part IsNot Nothing Then AddHandler part.PropertyChanged, follow
            Next
            PlaceWindowBreadcrumb()
        End Sub

        ''' <summary>Setzt die Raender des Pfads auf das, was links und rechts belegt ist. Beide
        ''' gleich gross, damit er in der Fenstermitte steht; bleibt dabei zu wenig Platz (kleines
        ''' Fenster mit Aktualisierungshinweis), steht er in der Mitte der freien Flaeche. Derselbe
        ''' Platz gilt fuer Dateiname und Aufnahmedaten, sobald welche gewaehlt sind; ohne sie steht
        ''' der Name ohne Raender in der Fenstermitte.</summary>
        Friend Sub PlaceWindowBreadcrumb()
            Dim host = Me.FindControl(Of Panel)("WindowBreadcrumbHost")
            Dim bar = Me.FindControl(Of Border)("TopWindowDragArea")
            Dim grid = TryCast(host?.Parent, Grid)
            If grid Is Nothing OrElse bar Is Nothing OrElse bar.Bounds.Width <= 0 Then Return
            Dim width = bar.Bounds.Width - bar.Padding.Left - bar.Padding.Right
            ' Auf macOS stehen die Knoepfe des Systems links, ohne Element im Fenster.
            Dim left = If(_usesNativeMacWindowChrome, 80.0, 0.0)
            Dim right = 0.0
            For Each partName In {"WindowLogoPanel", "WindowLockButton", "CustomWindowControlsHost"}
                Dim part = Me.FindControl(Of Control)(partName)
                If part Is Nothing OrElse Not part.IsVisible OrElse part.Bounds.Width <= 0 Then Continue For
                Dim origin = part.TranslatePoint(New Point(0, 0), grid)
                If Not origin.HasValue Then Continue For
                Dim partLeft = origin.Value.X
                Dim partRight = partLeft + part.Bounds.Width
                If (partLeft + partRight) / 2 < width / 2 Then
                    left = Math.Max(left, partRight)
                Else
                    right = Math.Max(right, width - partLeft)
                End If
            Next
            left += WindowBreadcrumbGap
            right += WindowBreadcrumbGap
            Dim side = Math.Max(left, right)
            If width - 2 * side >= WindowBreadcrumbCenteredWidth Then
                left = side
                right = side
            End If
            Dim wanted = New Thickness(left, 0, right, 0)
            If host.Margin <> wanted Then host.Margin = wanted

            Dim title = Me.FindControl(Of DockPanel)("WindowTitleHost")
            Dim titleName = Me.FindControl(Of TextBlock)("WindowTitleName")
            Dim facts = Me.FindControl(Of ItemsControl)("WindowTitleFactList")
            If title Is Nothing OrElse titleName Is Nothing OrElse facts Is Nothing Then Return
            Dim titleMargin = If(facts.IsVisible, wanted, New Thickness(0))
            If title.Margin <> titleMargin Then title.Margin = titleMargin
            ' Mit Aufnahmedaten begrenzt der freie Platz den Namen: er wird erst gekuerzt, wenn keine
            ' Angabe mehr dahinter steht.
            titleName.MaxWidth = If(facts.IsVisible, Double.PositiveInfinity, WindowTitleNameWidth)
        End Sub

        ''' <summary>Zeigt oder verbirgt das Anmeldefenster nach dem Stand des ViewModels. Die Ansicht
        ''' entsteht beim ersten Sperren und bleibt danach.</summary>
        Private Sub UpdateLockScreenView(vm As MainWindowViewModel)
            Dim host = Me.FindControl(Of ContentControl)("LockScreenHost")
            If host Is Nothing Then Return
            Dim lockScreen = vm?.LockScreen
            If lockScreen Is Nothing Then
                host.IsVisible = False
                host.Content = Nothing
                ApplyLockChrome(False)
                RestoreVideoAfterLock()
                ' Ein Dialog, der waehrend der Sperre aufging, bekommt jetzt den Fokus, den ihm das
                ' Kennwortfeld bis dahin genommen hat.
                If vm IsNot Nothing AndAlso vm.IsDialogOpen Then FocusDialog()
                Return
            End If
            If _lockScreenView Is Nothing Then
                _lockScreenView = New LockScreenView()
                LocalizationService.ApplyTo(_lockScreenView)
            End If
            _lockScreenView.DataContext = lockScreen
            host.Content = _lockScreenView
            host.IsVisible = True
            ApplyLockChrome(True)
            ClosePopupsForLock()
            HideVideoForLock()
            _lockScreenView.FocusPassword()
        End Sub

        ''' <summary>Gesperrt liegt die Fensterleiste ueber den Dialogen und unter dem
        ''' Anmeldefenster (das darunter beginnt), Fensterknoepfe und Raender ueber allem.</summary>
        Friend Const LockedTitleBarZIndex As Integer = 899
        Friend Const LockedWindowChromeZIndex As Integer = 901

        Private Shared ReadOnly ResizeBorderNames As String() =
            {"ResizeTop", "ResizeBottom", "ResizeLeft", "ResizeRight",
             "ResizeTopLeft", "ResizeTopRight", "ResizeBottomLeft", "ResizeBottomRight"}

        ''' <summary>Die Fensterleiste waehrend der Sperre. Ohne sie liess sich das gesperrte
        ''' Fenster weder verschieben noch minimieren, maximieren oder schliessen.
        '''
        ''' GESPERRT: das Anmeldefenster beginnt unter der Leiste (oberer Rand in ihrer Hoehe). Die
        ''' Leiste selbst (das Gitter TitleBar, das auch den Inhalt traegt) rueckt ueber die Dialoge
        ''' und Anzeigen (496 bis 500), damit dort keine Rueckfrage, kein Fortschritt mit Dateinamen
        ''' und kein Abdunkeln hineinragt; ihr Inhalt darunter bleibt vom Anmeldefenster verdeckt.
        ''' Fensterknoepfe und die Raender zur Groessenaenderung ruecken ueber das Anmeldefenster,
        ''' in derselben Reihenfolge untereinander wie ungesperrt. Was die Leiste sonst traegt,
        ''' verbirgt das ViewModel gesperrt: Dateiname, Pfad und Farbetikett, den Hinweis auf eine neue
        ''' Fassung und "Sperren". Auf macOS gehoeren Knoepfe und Raender dem System; dort zaehlt
        ''' nur, dass die Leiste (Rolle TitleBar) wieder erreichbar ist.
        '''
        ''' OHNE Leiste (Vollbild) und im Browser bleibt das Anmeldefenster ueber dem ganzen
        ''' Fenster wie bisher: im Vollbild gibt es keine Leiste, im Browser gehoert das Fenster
        ''' dem Tab und die Sperre zeigt dort ihre eigene Seite.</summary>
        Private Sub ApplyLockChrome(locked As Boolean)
            Dim host = Me.FindControl(Of ContentControl)("LockScreenHost")
            Dim titleBar = Me.FindControl(Of Grid)("TitleBar")
            Dim topArea = Me.FindControl(Of Border)("TopWindowDragArea")
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            Dim keepBar = locked AndAlso Not BrowserBridge.IsActive AndAlso
                          (vm Is Nothing OrElse vm.IsWindowChromeVisible) AndAlso topArea IsNot Nothing
            Dim inset = 0.0
            If keepBar Then inset = If(Double.IsNaN(topArea.Height), topArea.Bounds.Height, topArea.Height)
            If host IsNot Nothing Then host.Margin = New Thickness(0, inset, 0, 0)
            If titleBar IsNot Nothing Then titleBar.ZIndex = If(keepBar, LockedTitleBarZIndex, 0)
            Dim chromeZ = If(keepBar, LockedWindowChromeZIndex, 0)
            Dim controlsHost = Me.FindControl(Of Border)("CustomWindowControlsHost")
            If controlsHost IsNot Nothing Then controlsHost.ZIndex = chromeZ
            For Each borderName In ResizeBorderNames
                Dim border = Me.FindControl(Of Border)(borderName)
                If border IsNot Nothing Then border.ZIndex = chromeZ
            Next
        End Sub

        ''' <summary>Das Fenster soll gesperrt schliessen, und dabei waere zurueckzufragen (Editor mit
        ''' ungespeicherten Aenderungen, Betrachter mit ungespeicherter Drehung, laufender Stapel oder Import, siehe
        ''' <see cref="MainWindowViewModel.ClosingNeedsQuestion"/>). Die Rueckfrage
        ''' nennt den Dateinamen und laege ohnehin unter dem Anmeldefenster, das Schliessen wartete
        ''' unsichtbar. Ohne Rueckfrage zu schliessen verwuerfe die Aenderungen still. Deshalb:
        ''' NICHT schliessen, und das Anmeldefenster sagt, dass erst entsperrt werden muss. True,
        ''' wenn das Schliessen damit abgelehnt ist.</summary>
        Private Function RefuseCloseWhileLocked(vm As MainWindowViewModel) As Boolean
            If vm Is Nothing OrElse Not vm.IsAppLocked OrElse Not vm.ClosingNeedsQuestion Then Return False
            vm.LockScreen?.ShowCloseNeedsUnlock()
            Return True
        End Function

        ''' <summary>Gesperrt: Tasten erreichen nur das Anmeldefenster. True, wenn die Taste damit
        ''' erledigt ist und der Tunnel des Fensters aufhoeren soll.</summary>
        Private Function HandleLockedKey(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If Not vm.IsAppLocked Then Return False
            ' Steht der Fokus nicht im Anmeldefenster (etwa gleich nach dem Sperren), holt ihn die
            ' Taste dorthin und geht selbst verloren.
            If Not IsInsideLockScreen(e.Source) Then
                e.Handled = True
                _lockScreenView?.FocusPassword()
            End If
            Return True
        End Function

        ''' <summary>STRG+L (am Mac CMD+L) sperrt, in jedem Modus, auch hinter einem Dialog.</summary>
        Private Function HandleLockShortcut(vm As MainWindowViewModel, e As KeyEventArgs) As Boolean
            If e.Key <> Key.L OrElse Not vm.CanLockApp Then Return False
            Dim primary = If(PlatformShortcutService.IsMacOS, KeyModifiers.Meta, KeyModifiers.Control)
            If e.KeyModifiers <> primary Then Return False
            vm.LockApp()
            e.Handled = True
            Return True
        End Function

        Private Sub OnFocusWhileLocked(sender As Object, e As FocusChangedEventArgs)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm Is Nothing OrElse Not vm.IsAppLocked OrElse _lockScreenView Is Nothing Then Return
            If IsInsideLockScreen(e.Source) Then Return
            _lockScreenView.FocusPassword()
        End Sub

        Private Function IsInsideLockScreen(source As Object) As Boolean
            Dim visual = TryCast(source, Visual)
            If visual Is Nothing OrElse _lockScreenView Is Nothing Then Return False
            Return visual Is _lockScreenView OrElse _lockScreenView.IsVisualAncestorOf(visual)
        End Function

        ''' <summary>Schliesst, was beim Sperren aufgeklappt ist: Kontextmenues, Flyouts und
        ''' Aufklapplisten. Am Rechner sind das eigene Fenster des Systems und laegen sonst ueber dem
        ''' Anmeldefenster.</summary>
        Private Sub ClosePopupsForLock()
            Try
                For Each control In Me.GetVisualDescendants().OfType(Of Control)().ToList()
                    If control.ContextMenu IsNot Nothing AndAlso control.ContextMenu.IsOpen Then control.ContextMenu.Close()
                    If control.ContextFlyout IsNot Nothing AndAlso control.ContextFlyout.IsOpen Then control.ContextFlyout.Hide()
                    Dim button = TryCast(control, Button)
                    If button?.Flyout IsNot Nothing AndAlso button.Flyout.IsOpen Then button.Flyout.Hide()
                    Dim popup = TryCast(control, Popup)
                    If popup IsNot Nothing AndAlso popup.IsOpen Then popup.IsOpen = False
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("MainWindow.ClosePopupsForLock", ex)
            End Try
        End Sub

        Private Sub HideVideoForLock()
            For Each video In Me.GetVisualDescendants().OfType(Of MpvVideoView)().ToList()
                If Not video.IsVisible Then Continue For
                video.IsVisible = False
                _videoHiddenByLock.Add(video)
            Next
        End Sub

        Private Sub RestoreVideoAfterLock()
            For Each video In _videoHiddenByLock
                video.IsVisible = True
            Next
            _videoHiddenByLock.Clear()
        End Sub

    End Class

End Namespace
