Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml

Namespace Views

    ''' <summary>Der Dialog "Aufnahmeort setzen": ein Feld für Koordinate ODER Ortsname, darunter
    ''' die Treffer der lokalen Ortstabelle, auf Wunsch die Karte mit der Stecknadel und die
    ''' Vorschau dessen, was geschrieben wird.</summary>
    Public Class SetPlaceDialogView
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            AddHandler Me.FindControl(Of ListBox)("SetPlaceMatchesList").PropertyChanged,
                Sub(sender As Object, e As AvaloniaPropertyChangedEventArgs)
                    If e.Property Is IsVisibleProperty Then UpdateMapHeight()
                End Sub
        End Sub

        Private _topLevel As TopLevel

        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            _topLevel = TopLevel.GetTopLevel(Me)
            If _topLevel IsNot Nothing Then AddHandler _topLevel.SizeChanged, AddressOf OnTopLevelSizeChanged
            UpdateMapHeight()
        End Sub

        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            If _topLevel IsNot Nothing Then RemoveHandler _topLevel.SizeChanged, AddressOf OnTopLevelSizeChanged
            _topLevel = Nothing
            MyBase.OnDetachedFromVisualTree(e)
        End Sub

        Private Sub OnTopLevelSizeChanged(sender As Object, e As SizeChangedEventArgs)
            UpdateMapHeight()
        End Sub

        ''' <summary>Was der Dialog ausser der Karte an Hoehe braucht, und was die Trefferliste dazu
        ''' nimmt. Die Karte bekommt den Rest des Fensters, damit auch in einem kleinen alles ohne
        ''' Rollen zu sehen ist.</summary>
        Private Const HeightWithoutMap As Double = 430
        Private Const MatchesHeight As Double = 210
        Public Const MinMapHeight As Double = 170
        Public Const MaxMapHeight As Double = 340

        Private Sub UpdateMapHeight()
            Dim host = Me.FindControl(Of ContentControl)("SetPlaceMapHost")
            Dim matches = Me.FindControl(Of ListBox)("SetPlaceMatchesList")
            If host Is Nothing OrElse matches Is Nothing OrElse _topLevel Is Nothing Then Return
            Dim available = _topLevel.Bounds.Height - HeightWithoutMap - If(matches.IsVisible, MatchesHeight, 0)
            host.Height = Math.Max(MinMapHeight, Math.Min(MaxMapHeight, available))
        End Sub

        ''' Der Fokus gehört ins Eingabefeld: der Dialog hat genau eines, und wer ihn öffnet, will
        ''' tippen oder einfügen.
        Public Sub FocusQueryField()
            Dim box = Me.FindControl(Of TextBox)("SetPlaceQueryTextBox")
            If box Is Nothing Then Return
            box.Focus()
            box.SelectAll()
        End Sub

    End Class

End Namespace
