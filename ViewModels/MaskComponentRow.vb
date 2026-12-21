Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Eine Zeile der Bestandteilliste einer Maske. Reine Anzeige: der Zustand liegt in der
    ''' <see cref="ImageMask"/>, hier steht nur, was das Panel zeichnen muss. Die Liste wird bei jeder
    ''' Änderung neu gebaut - sie ist kurz, und ein Abgleich Zeile für Zeile wäre mehr Buchhaltung als
    ''' Gewinn.</summary>
    Public NotInheritable Class MaskComponentRow

        Public ReadOnly Property Index As Integer
        Public ReadOnly Property KindLabel As String
        Public ReadOnly Property ModeLabel As String
        ''' <summary>Das Bildzeichen für die Verknüpfung. Die drei Mengenoperationen sind als
        ''' Zeichen in einer schmalen Zeile zu ähnlich; besonders "Schnitt" wurde dort zu "Sch…".
        ''' Das Symbol zeigt die Flächenbeziehung unmittelbar.</summary>
        Public ReadOnly Property ModeIconSource As String
        Public ReadOnly Property ModeHint As String
        Public ReadOnly Property IsActive As Boolean
        Public ReadOnly Property IconSource As String

        ''' <summary>Zaehlt dieser Bestandteil mit? Das Auge daneben schaltet ihn ab, ohne ihn zu
        ''' entfernen - zum Nachsehen, was er beitraegt.</summary>
        Public ReadOnly Property IsComponentVisible As Boolean

        ''' <summary>Lässt sich der Bestandteil in der Reihe bewegen? Die Reihenfolge ändert das Bild -
        ''' der erste setzt das Ergebnis, jeder weitere wird darauf verrechnet.</summary>
        Public ReadOnly Property CanMoveUp As Boolean
        Public ReadOnly Property CanMoveDown As Boolean

        ''' <summary>Trägt dieser Bestandteil überhaupt einen Modus? Der erste nicht - er setzt das
        ''' Ergebnis, und ein Modus stünde dort ohne Gegenüber.</summary>
        Public ReadOnly Property HasMode As Boolean

        Public Sub New(index As Integer, component As MaskComponent, isActive As Boolean, count As Integer)
            Me.Index = index
            Me.IsActive = isActive
            Me.CanMoveUp = index > 0
            Me.CanMoveDown = index < count - 1
            Me.HasMode = index > 0
            ' Dasselbe Auge wie an einer Ebenenzeile, also auch derselbe Umschalter: gezeigt wird es
            ' ueber die Klasse layer-eye, abgeblendet wenn nicht gesetzt.
            Me.IsComponentVisible = component Is Nothing OrElse component.IsVisible
            Const base As String = "avares://FerrumPix/Assets/Icons/phosphor/regular/"
            If component Is Nothing Then
                KindLabel = LocalizationService.T("Gemalt")
                IconSource = base & "paint-brush.svg"
            ElseIf component.IsRadialGradient Then
                KindLabel = LocalizationService.T("Radialer Verlauf")
                IconSource = base & "circle.svg"
            ElseIf component.IsLinearGradient Then
                KindLabel = LocalizationService.T("Linearer Verlauf")
                IconSource = base & "line-segment.svg"
            ElseIf component.Kind = MaskComponentKinds.Rectangle Then
                ' Die folgenden Arten legt nur die Arbeitsflaeche zum Zusammenfuegen an: gerechnete
                ' Raster, die wie Gemaltes verrechnet werden, aber sagen sollen, woher sie stammen.
                KindLabel = LocalizationService.T("Rechteck")
                IconSource = base & "rectangle-dashed.svg"
            ElseIf component.Kind = MaskComponentKinds.Lasso Then
                KindLabel = LocalizationService.T("Lasso")
                IconSource = base & "lasso.svg"
            ElseIf component.Kind = MaskComponentKinds.Color Then
                KindLabel = LocalizationService.T("Farbe")
                IconSource = base & "eyedropper-sample.svg"
            ElseIf component.Kind = MaskComponentKinds.Object Then
                KindLabel = LocalizationService.T("Objekt")
                IconSource = base & "cursor-click.svg"
            ElseIf component.Kind = MaskComponentKinds.Subject Then
                KindLabel = LocalizationService.T("Motiv")
                IconSource = base & "user-focus.svg"
            ElseIf component.Kind = MaskComponentKinds.Background Then
                KindLabel = LocalizationService.T("Hintergrund")
                IconSource = base & "mountains.svg"
            ElseIf component.Kind = MaskComponentKinds.Luminance Then
                KindLabel = LocalizationService.T("Helligkeit")
                IconSource = base & "sun.svg"
            ElseIf component.Kind = MaskComponentKinds.Depth Then
                KindLabel = LocalizationService.T("Tiefe")
                IconSource = base & "stack.svg"
            Else
                KindLabel = LocalizationService.T("Gemalt")
                IconSource = base & "paint-brush.svg"
            End If

            ' Der ERSTE Bestandteil setzt das Ergebnis - sein Modus stünde da und hieße nichts.
            ' Ab dem zweiten steht das Zeichen IMMER, auch beim Normalfall Hinzufügen: es ist seit
            ' dem Umschalter kein blosses Etikett mehr, sondern der Knopf, mit dem man die
            ' Verknüpfung wechselt, und ein Knopf ohne Aufschrift ist nicht zu finden.
            ' Abziehen traegt den gewoehnlichen Bindestrich. Schneiden trug frueher das
            ' Multiplikationszeichen - ein Sonderzeichen im sichtbaren Text, und in einer schmalen
            ' Spalte war es ausserdem von einem Schliessen-Kreuz nicht zu unterscheiden. Ein kurzes
            ' Wort sagt dasselbe und traegt in der Spalte.
            ModeLabel = ""
            ModeIconSource = ""
            ModeHint = ""
            If index > 0 AndAlso component IsNot Nothing Then
                Select Case If(component.Mode, "").Trim().ToLowerInvariant()
                    Case "subtract"
                        ModeLabel = "-"
                        ModeIconSource = base & "subtract.svg"
                        ModeHint = LocalizationService.T("Von der Maske abziehen")
                    Case "intersect"
                        ModeLabel = LocalizationService.T("Schnitt")
                        ModeIconSource = base & "intersect.svg"
                        ModeHint = LocalizationService.T("Nur die Überschneidung behalten")
                    Case Else
                        ModeLabel = "+"
                        ModeIconSource = base & "unite.svg"
                        ModeHint = LocalizationService.T("Zur Maske hinzufügen")
                End Select
            End If
        End Sub
    End Class

    ''' <summary>Die Arten gerechneter Raster-Bestandteile, die die Arbeitsflaeche zum Zusammenfuegen
    ''' anlegt. Der Rasterweg (<c>ImageProcessor.BuildCombinedMaskRaster</c>) behandelt jede Art, die
    ''' kein Verlauf ist, als Raster; die Art steht nur fuer die Liste der Bestandteile.</summary>
    Public NotInheritable Class MaskComponentKinds
        Private Sub New()
        End Sub

        Public Const Rectangle As String = "Rectangle"
        Public Const Lasso As String = "Lasso"
        Public Const Color As String = "Color"
        Public Const Subject As String = "Subject"
        Public Const [Object] As String = "Object"
        Public Const Background As String = "Background"
        Public Const Luminance As String = "Luminance"
        Public Const Depth As String = "Depth"
    End Class

End Namespace
