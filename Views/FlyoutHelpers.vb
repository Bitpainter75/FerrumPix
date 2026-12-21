Imports Avalonia.Controls
Imports Avalonia.Controls.Primitives
Imports Avalonia.LogicalTree

Namespace Views

    ''' <summary>Die Auswahlfelder der App sind keine ComboBox, sondern ein Button mit Flyout und
    ''' darin je Eintrag ein weiterer Button (Klassen „dropdown-btn"/„dropdown-item"). Ein Klick auf
    ''' einen Eintrag setzt zwar den Wert, schließt das Flyout aber NICHT von selbst - anders als bei
    ''' einer echten ComboBox. In den Overlay-Dialogen blieb die Liste dadurch offen über dem Feld
    ''' stehen; der neue Wert war verdeckt, und der Dialog wirkte, als ließe sich nichts auswählen
    ''' („bei Speichern unter kann ich PDF nicht auswählen").
    ''' Deshalb ein gemeinsamer Helfer statt drei Einzellösungen.</summary>
    Friend Module FlyoutHelpers

        ''' <summary>Uebersetzt den Inhalt eines Flyouts beim Oeffnen: er entsteht erst dann und war beim
        ''' einmaligen Durchlauf ueber das Fenster noch nicht da. Fuer das Ereignis Opened.</summary>
        Friend Sub LocalizeFlyoutContent(sender As Object)
            Dim content = TryCast(TryCast(sender, Flyout)?.Content, ILogical)
            If content IsNot Nothing Then FerrumPix.Services.LocalizationService.ApplyTo(content)
        End Sub

        ''' <summary>Schließt das Flyout, in dem das geklickte Bedienelement liegt. Tut nichts, wenn
        ''' der Aufrufer gar nicht in einem Flyout sitzt - dann ist auch nichts zu schließen.</summary>
        Friend Sub CloseContainingFlyout(source As Object)
            Dim control = TryCast(source, Control)
            If control Is Nothing Then Return

            ' Der logische Baum bleibt über die Flyout-Grenze hinweg verbunden, der visuelle nicht:
            ' das Flyout rendert in einer eigenen Popup-Wurzel. Deshalb LOGISCH nach oben suchen.
            Dim popup = control.FindLogicalAncestorOfType(Of Popup)()
            If popup IsNot Nothing Then
                popup.IsOpen = False
                Return
            End If

            ' Rückfall für Flyouts, die als eigener Overlay-Host gehostet werden.
            Dim presenter = control.FindLogicalAncestorOfType(Of FlyoutPresenter)()
            Dim host = TryCast(presenter?.Parent, Popup)
            If host IsNot Nothing Then host.IsOpen = False
        End Sub

        ''' <summary>Sorgt dafuer, dass die Ausklappliste eines Button+Flyout-Auswahlfelds NIE
        ''' schmaler ist als der Knopf selbst (wie bei echten ComboBoxen
        ''' ueber den Theme-Stil). Eine $parent-Bindung traegt hier nicht zuverlaessig ueber die
        ''' Flyout-Grenze - deshalb wird die Breite beim OEFFNEN gesetzt, wenn der Knopf fertig
        ''' vermessen ist.
        '''
        ''' <para>Der Rahmen des Flyouts ist ab Werk hoechstens 456 breit. In den breiten Dialogen
        ''' (Konvertieren nach, Speichern unter, Suche) ist der Knopf deutlich breiter; die Liste
        ''' bekam dann einen Inhalt von Knopfbreite in einem Rahmen von 456 und zeigte eine
        ''' waagerechte Leiste, obwohl jeder Eintrag nur ein kurzes Wort ist. Deshalb wird der
        ''' Deckel des Rahmens beim Oeffnen so weit angehoben, dass der Inhalt hineinpasst. Der
        ''' Rahmen steht zu diesem Zeitpunkt schon (Avalonia baut ihn vor Opening).</para></summary>
        Friend Sub MatchFlyoutWidthToButton(button As Button)
            Dim flyout = TryCast(button?.Flyout, Flyout)
            If flyout Is Nothing Then Return
            AddHandler flyout.Opening, Sub()
                                           Dim content = TryCast(flyout.Content, Control)
                                           If content Is Nothing OrElse button.Bounds.Width <= 0 Then Return
                                           content.MinWidth = button.Bounds.Width
                                           Dim presenter = TryCast(flyout.Popup.Child, FlyoutPresenter)
                                           If presenter Is Nothing Then Return
                                           ' Erst den Wert aus dem Stil lesen, dann nur anheben, nie senken.
                                           presenter.ClearValue(Avalonia.Layout.Layoutable.MaxWidthProperty)
                                           ' Plus 2: bei gebrochener Skalierung rundet das Layout den
                                           ' Rahmen auf ganze Bildpunkte auf (1 wird bei 150 % zu 1,33).
                                           ' Der Deckel begrenzt nur, breiter wird die Liste dadurch nicht.
                                           Dim frame = presenter.Padding.Left + presenter.Padding.Right +
                                                       presenter.BorderThickness.Left + presenter.BorderThickness.Right + 2
                                           Dim needed = content.MinWidth + frame
                                           If needed > presenter.MaxWidth Then presenter.MaxWidth = needed
                                       End Sub
        End Sub

    End Module

End Namespace
