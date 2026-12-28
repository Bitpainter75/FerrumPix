Imports System
Imports System.Collections.Specialized
Imports System.Linq
Imports System.Windows.Input
Imports Avalonia
Imports Avalonia.Controls
Imports FerrumPix.Services

Namespace Controls

    ''' <summary>
    ''' Die Knopfreihe der Seitenverhaeltnisse beim Zuschneiden, im Editor und im Betrachter. Die festen
    ''' Knoepfe stehen im XAML; hinter den letzten davon setzt die Reihe fuer jedes eigene Verhaeltnis
    ''' (<see cref="CropAspectRatios.Custom"/>) einen gleichen Knopf und bricht mit ihnen um. Ein Rechtsklick
    ''' auf einen eigenen Knopf bietet Entfernen an.
    ''' </summary>
    Public Class CropAspectButtons
        Inherits WrapPanel

        Public Shared ReadOnly CommandProperty As StyledProperty(Of ICommand) =
            AvaloniaProperty.Register(Of CropAspectButtons, ICommand)(NameOf(Command))

        Public Shared ReadOnly ActiveNameProperty As StyledProperty(Of String) =
            AvaloniaProperty.Register(Of CropAspectButtons, String)(NameOf(ActiveName), "")

        Public Shared ReadOnly CanChooseProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of CropAspectButtons, Boolean)(NameOf(CanChoose), True)

        Public Shared ReadOnly ButtonMarginProperty As StyledProperty(Of Thickness) =
            AvaloniaProperty.Register(Of CropAspectButtons, Thickness)(NameOf(ButtonMargin))

        ''' <summary>Rastet ein Verhaeltnis ein; bekommt seinen Namen, "Frei" loest es.</summary>
        Public Property Command As ICommand
            Get
                Return GetValue(CommandProperty)
            End Get
            Set(value As ICommand)
                SetValue(CommandProperty, value)
            End Set
        End Property

        ''' <summary>Der Name des eingerasteten Verhaeltnisses, leer fuer frei.</summary>
        Public Property ActiveName As String
            Get
                Return GetValue(ActiveNameProperty)
            End Get
            Set(value As String)
                SetValue(ActiveNameProperty, value)
            End Set
        End Property

        ''' <summary>Falsch, solange der Betrachter speichert.</summary>
        Public Property CanChoose As Boolean
            Get
                Return GetValue(CanChooseProperty)
            End Get
            Set(value As Boolean)
                SetValue(CanChooseProperty, value)
            End Set
        End Property

        ''' <summary>Der Aussenabstand der eigenen Knoepfe, derselbe wie an den festen daneben.</summary>
        Public Property ButtonMargin As Thickness
            Get
                Return GetValue(ButtonMarginProperty)
            End Get
            Set(value As Thickness)
                SetValue(ButtonMarginProperty, value)
            End Set
        End Property

        Private ReadOnly _customButtons As New System.Collections.Generic.List(Of Button)()

        Protected Overrides Sub OnAttachedToVisualTree(e As VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            AddHandler DirectCast(CropAspectRatios.Custom, INotifyCollectionChanged).CollectionChanged, AddressOf OnCustomChanged
            CropAspectRatios.Reload()
            RebuildCustomButtons()
            ReleaseRemovedRatio()
        End Sub

        Protected Overrides Sub OnDetachedFromVisualTree(e As VisualTreeAttachmentEventArgs)
            RemoveHandler DirectCast(CropAspectRatios.Custom, INotifyCollectionChanged).CollectionChanged, AddressOf OnCustomChanged
            MyBase.OnDetachedFromVisualTree(e)
        End Sub

        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is ActiveNameProperty Then
                For Each entry In _customButtons
                    MarkActive(entry)
                Next
            ElseIf change.Property Is CanChooseProperty Then
                For Each entry In _customButtons
                    entry.IsEnabled = CanChoose
                Next
            End If
        End Sub

        Private Sub OnCustomChanged(sender As Object, e As NotifyCollectionChangedEventArgs)
            RebuildCustomButtons()
            If e.Action = NotifyCollectionChangedAction.Remove Then ReleaseRemovedRatio()
        End Sub

        ''' <summary>Der Knopf des eingerasteten Verhaeltnisses wurde entfernt, hier oder in der anderen
        ''' Ansicht: dann gilt Frei, sonst hielte eine Sperre, die nirgends mehr zu sehen ist.</summary>
        Private Sub ReleaseRemovedRatio()
            If CropAspectRatios.Normalize(ActiveName) Is Nothing OrElse CropAspectRatios.IsKnown(ActiveName) Then Return
            If Command IsNot Nothing AndAlso Command.CanExecute("Frei") Then Command.Execute("Frei")
        End Sub

        Private Sub RebuildCustomButtons()
            For Each entry In _customButtons
                Children.Remove(entry)
            Next
            _customButtons.Clear()

            Dim position = 0
            For i = 0 To Children.Count - 1
                Dim fixedButton = TryCast(Children(i), Button)
                If fixedButton IsNot Nothing AndAlso CropAspectRatios.FixedNames.Contains(TryCast(fixedButton.CommandParameter, String)) Then position = i + 1
            Next
            For Each ratioName In CropAspectRatios.Custom
                Dim entry = CreateButton(ratioName)
                _customButtons.Add(entry)
                Children.Insert(position, entry)
                position += 1
            Next
        End Sub

        Private Function CreateButton(ratioName As String) As Button
            Dim label As New TextBlock With {.Text = CropAspectRatios.DisplayName(ratioName)}
            label.Classes.Add(LocalizationService.KeineUebersetzung)
            label.Bind(TextBlock.FontSizeProperty, label.GetResourceObservable("FP.Font.Small"))
            Dim entry As New Button With {
                .Content = label, .CommandParameter = ratioName, .Padding = New Thickness(8, 5),
                .Margin = ButtonMargin, .IsEnabled = CanChoose}
            entry.Classes.Add("ghost")
            AddHandler entry.Click, Sub(s, e)
                                        If Command IsNot Nothing AndAlso Command.CanExecute(ratioName) Then Command.Execute(ratioName)
                                    End Sub

            Dim removeItem As New MenuItem With {.Header = LocalizationService.T("Entfernen")}
            removeItem.Classes.Add(LocalizationService.KeineUebersetzung)
            AddHandler removeItem.Click, Sub(s, e) CropAspectRatios.Remove(ratioName)
            Dim menu As New ContextMenu With {.ItemsSource = {removeItem}}
            ' Die Sprache kann seit dem Bau des Knopfs gewechselt haben.
            AddHandler menu.Opening, Sub(s, e) removeItem.Header = LocalizationService.T("Entfernen")
            entry.ContextMenu = menu
            MarkActive(entry)
            Return entry
        End Function

        Private Sub MarkActive(entry As Button)
            entry.Classes.Set("active", String.Equals(TryCast(entry.CommandParameter, String), ActiveName, StringComparison.Ordinal))
        End Sub

    End Class

End Namespace
