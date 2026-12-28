Imports System.Windows.Input
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Input
Imports Avalonia.Markup.Xaml
Imports Avalonia.VisualTree
Imports FerrumPix.Services

Namespace Controls

    ''' <summary>
    ''' Die Eingabe eines eigenen Seitenverhaeltnisses beim Zuschneiden. Hinzufuegen merkt es
    ''' (<see cref="CropAspectRatios"/>), die Knopfreihe darueber zeigt es, und es rastet gleich ein. Gibt es
    ''' dasselbe Verhaeltnis schon, rastet dessen Knopf ein.
    '''
    ''' <para>TASTEN: ENTER fuegt hinzu und gehoert damit dem Feld, nicht dem Zuschnitt dahinter. Die
    ''' Tastatur bleibt danach im Feld: ein gehaltenes ENTER uebernaehme sonst den Zuschnitt. ESC gibt sie
    ''' an die Ansicht zurueck, erst das naechste ESC meint den Rahmen.</para>
    ''' </summary>
    Public Class CropAspectEntry
        Inherits UserControl

        Public Shared ReadOnly CommandProperty As StyledProperty(Of ICommand) =
            AvaloniaProperty.Register(Of CropAspectEntry, ICommand)(NameOf(Command))

        ''' <summary>Rastet ein Verhaeltnis ein, dasselbe Kommando wie an der Knopfreihe.</summary>
        Public Property Command As ICommand
            Get
                Return GetValue(CommandProperty)
            End Get
            Set(value As ICommand)
                SetValue(CommandProperty, value)
            End Set
        End Property

        Private ReadOnly _widthField As TextBox
        Private ReadOnly _heightField As TextBox
        Private ReadOnly _addButton As Button

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            _widthField = Me.FindControl(Of TextBox)("WidthField")
            _heightField = Me.FindControl(Of TextBox)("HeightField")
            _addButton = Me.FindControl(Of Button)("AddButton")
            AddHandler _widthField.TextChanged, Sub(s, e) UpdateAddButton()
            AddHandler _heightField.TextChanged, Sub(s, e) UpdateAddButton()
            AddHandler _addButton.Click, Sub(s, e) AddRatio()
            AddHandler Me.FindControl(Of Button)("SwapButton").Click, Sub(s, e) SwapSides()
            AddHandler _widthField.KeyDown, AddressOf OnFieldKeyDown
            AddHandler _heightField.KeyDown, AddressOf OnFieldKeyDown
        End Sub

        ''' <summary>Liegt dieses Element in einem Feld der Eingabe?</summary>
        Public Shared Function IsField(source As Object) As Boolean
            Dim element = TryCast(source, Visual)
            Return element IsNot Nothing AndAlso element.FindAncestorOfType(Of TextBox)(includeSelf:=True) IsNot Nothing AndAlso
                   element.FindAncestorOfType(Of CropAspectEntry)() IsNot Nothing
        End Function

        Private Sub UpdateAddButton()
            _addButton.IsEnabled = CropAspectRatios.NameFrom(_widthField.Text, _heightField.Text) IsNot Nothing
        End Sub

        Private Sub SwapSides()
            Dim width = _widthField.Text
            _widthField.Text = _heightField.Text
            _heightField.Text = width
        End Sub

        Private Sub AddRatio()
            If Not IsEffectivelyEnabled Then Return
            Dim name = CropAspectRatios.Add(CropAspectRatios.NameFrom(_widthField.Text, _heightField.Text))
            If name IsNot Nothing AndAlso Command IsNot Nothing AndAlso Command.CanExecute(name) Then Command.Execute(name)
        End Sub

        Private Sub OnFieldKeyDown(sender As Object, e As KeyEventArgs)
            Select Case e.Key
                Case Key.Enter, Key.Return
                    AddRatio()
                    e.Handled = True
                Case Key.Escape
                    ReleaseKeyboardToView()
                    e.Handled = True
            End Select
        End Sub

        ''' Gibt die Tastatur an die naechste Ansicht darueber ab, wie SliderValueUpDown.
        Private Sub ReleaseKeyboardToView()
            For Each ancestor In Me.GetVisualAncestors()
                Dim view = TryCast(ancestor, UserControl)
                If view IsNot Nothing AndAlso view.Focusable AndAlso view.IsEffectivelyVisible Then
                    view.Focus()
                    Return
                End If
            Next
        End Sub

    End Class

End Namespace
