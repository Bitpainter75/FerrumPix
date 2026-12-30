Imports Avalonia
Imports Avalonia.Controls

Namespace Controls

    ''' <summary>Wo ein Teil der Fusszeile steht.</summary>
    Public Enum FooterSide
        Left
        Center
        Right
    End Enum

    ''' <summary>Die Bedienzeile der Fusszeile im Betrachter: eine Gruppe links, eine in der Mitte, eine
    ''' rechts. In einem breiten Fenster steht die mittlere genau in der Mitte.
    '''
    ''' WIRD ES ENG, liegt nichts uebereinander. Zuerst rueckt die mittlere Gruppe zur Seite, wie in der
    ''' Leiste oben. Reicht auch das nicht, geben die TEXTE nach, in der Reihenfolge ihrer
    ''' <see cref="YieldOrderProperty"/>: einer wird gekuerzt und zeigt seinen ganzen Wortlaut als
    ''' Kurzhinweis, oder er faellt weg, wenn von ihm nichts Lesbares bliebe. Bedienelemente haben keine
    ''' Reihenfolge und bleiben immer ganz stehen.
    '''
    ''' Alles faellt in EINEM Layoutlauf: die Breiten der Kinder werden ungekuerzt gemessen, nichts
    ''' stoesst sich danach selbst wieder an.</summary>
    Public Class FooterPartsPanel
        Inherits Panel

        ''' <summary>Mindestabstand zwischen zwei Gruppen.</summary>
        Private Const GroupGap As Double = 16

        ''' <summary>Schmaler als das wird kein Text gekuerzt, er faellt dann weg.</summary>
        Private Const MinTrimmedWidth As Double = 40

        Public Shared ReadOnly SideProperty As AttachedProperty(Of FooterSide) =
            AvaloniaProperty.RegisterAttached(Of FooterPartsPanel, Control, FooterSide)("Side", FooterSide.Left)

        Public Shared Function GetSide(target As Control) As FooterSide
            Return target.GetValue(SideProperty)
        End Function

        Public Shared Sub SetSide(target As Control, value As FooterSide)
            target.SetValue(SideProperty, value)
        End Sub

        ''' <summary>Der wievielte Text gibt bei Platzmangel nach? 0: nie.</summary>
        Public Shared ReadOnly YieldOrderProperty As AttachedProperty(Of Integer) =
            AvaloniaProperty.RegisterAttached(Of FooterPartsPanel, Control, Integer)("YieldOrder", 0)

        Public Shared Function GetYieldOrder(target As Control) As Integer
            Return target.GetValue(YieldOrderProperty)
        End Function

        Public Shared Sub SetYieldOrder(target As Control, value As Integer)
            target.SetValue(YieldOrderProperty, value)
        End Sub

        ''' <summary>Faellt der Text gleich ganz weg, statt gekuerzt zu werden? Fuer Zahlen, die
        ''' abgeschnitten etwas Falsches sagten.</summary>
        Public Shared ReadOnly WholeOrNothingProperty As AttachedProperty(Of Boolean) =
            AvaloniaProperty.RegisterAttached(Of FooterPartsPanel, Control, Boolean)("WholeOrNothing", False)

        Public Shared Function GetWholeOrNothing(target As Control) As Boolean
            Return target.GetValue(WholeOrNothingProperty)
        End Function

        Public Shared Sub SetWholeOrNothing(target As Control, value As Boolean)
            target.SetValue(WholeOrNothingProperty, value)
        End Sub

        Shared Sub New()
            AffectsParentMeasure(Of FooterPartsPanel)(SideProperty, YieldOrderProperty, WholeOrNothingProperty)
            ' Ein gekuerzter oder weggefallener Text meldet eine neue Fassung nicht immer an die Zeile:
            ' in seiner engen Vorgabe kann er so breit bleiben wie zuvor.
            TextBlock.TextProperty.Changed.AddClassHandler(Of TextBlock)(
                Sub(block, e) TryCast(block.Parent, FooterPartsPanel)?.InvalidateMeasure())
        End Sub

        ''' <summary>Die Breite je Kind aus dem letzten Messen, Aussenabstand eingeschlossen; 0: weggefallen.</summary>
        Private ReadOnly _widths As New Dictionary(Of Control, Double)()

        ''' <summary>Die Texte, die das letzte Messen gekuerzt hat.</summary>
        Private ReadOnly _trimmed As New HashSet(Of Control)()

        ''' <summary>Die Texte, denen die Zeile ihren Wortlaut als Kurzhinweis gegeben hat.</summary>
        Private ReadOnly _fullTextTips As New HashSet(Of Control)()

        Private Function SideWidth(side As FooterSide) As Double
            Return Children.Where(Function(c) GetSide(c) = side).Sum(Function(c) _widths(c))
        End Function

        Protected Overrides Function MeasureOverride(availableSize As Size) As Size
            _widths.Clear()
            _trimmed.Clear()
            For Each child In Children
                child.Measure(New Size(Double.PositiveInfinity, availableSize.Height))
                _widths(child) = child.DesiredSize.Width
            Next
            Dim gaps = If(SideWidth(FooterSide.Center) > 0, 2 * GroupGap, GroupGap)
            Dim missing = _widths.Values.Sum() + gaps - availableSize.Width
            If missing > 0 Then
                For Each child In Children.Where(Function(c) GetYieldOrder(c) > 0 AndAlso _widths(c) > 0).OrderBy(Function(c) GetYieldOrder(c)).ToList()
                    Dim full = _widths(child)
                    Dim margin = child.Margin.Left + child.Margin.Right
                    Dim remaining = full - missing
                    If GetWholeOrNothing(child) OrElse remaining - margin < MinTrimmedWidth Then remaining = 0
                    child.Measure(New Size(remaining, availableSize.Height))
                    ' Gekuerzt wird an einer Zeichengrenze, der Text ist oft etwas schmaler als erlaubt.
                    _widths(child) = If(remaining > 0, child.DesiredSize.Width, 0)
                    If remaining > 0 Then _trimmed.Add(child)
                    missing -= full - _widths(child)
                    If missing <= 0 Then Exit For
                Next
            End If
            Dim tallest = If(Children.Count = 0, 0.0, Children.Max(Function(c) c.DesiredSize.Height))
            Dim width = If(Double.IsInfinity(availableSize.Width), _widths.Values.Sum() + gaps, availableSize.Width)
            Return New Size(width, tallest)
        End Function

        Protected Overrides Function ArrangeOverride(finalSize As Size) As Size
            Dim left = SideWidth(FooterSide.Left)
            Dim center = SideWidth(FooterSide.Center)
            Dim right = SideWidth(FooterSide.Right)
            Dim centerX = (finalSize.Width - center) / 2.0
            ' Erst weg von der rechten Gruppe, dann von der linken.
            centerX = Math.Min(centerX, finalSize.Width - right - GroupGap - center)
            If left > 0 Then centerX = Math.Max(centerX, left + GroupGap)
            ArrangeSide(FooterSide.Left, 0, finalSize.Height)
            ArrangeSide(FooterSide.Center, centerX, finalSize.Height)
            ArrangeSide(FooterSide.Right, finalSize.Width - right, finalSize.Height)
            Return finalSize
        End Function

        Private Sub ArrangeSide(side As FooterSide, start As Double, height As Double)
            Dim x = start
            For Each child In Children
                If GetSide(child) <> side Then Continue For
                Dim width = _widths(child)
                ' Ein weggefallener Text ist null breit, malte ohne Beschnitt aber trotzdem.
                If GetYieldOrder(child) > 0 Then
                    child.ClipToBounds = width <= 0
                    ShowFullTextTip(TryCast(child, TextBlock), _trimmed.Contains(child))
                End If
                child.Arrange(New Rect(x, 0, width, height))
                x += width
            Next
        End Sub

        ''' <summary>Der ganze Wortlaut als Kurzhinweis, solange der Text gekuerzt dasteht. Ein eigener
        ''' Hinweis des Textes geht vor.</summary>
        Private Sub ShowFullTextTip(block As TextBlock, isTrimmed As Boolean)
            If block Is Nothing Then Return
            If isTrimmed Then
                If _fullTextTips.Contains(block) OrElse ToolTip.GetTip(block) Is Nothing Then
                    _fullTextTips.Add(block)
                    ToolTip.SetTip(block, block.Text)
                End If
            ElseIf _fullTextTips.Remove(block) Then
                block.ClearValue(ToolTip.TipProperty)
            End If
        End Sub

    End Class

End Namespace
