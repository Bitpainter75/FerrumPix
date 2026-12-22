Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Data
Imports Avalonia.Layout
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media

Namespace Controls

    ''' <summary>
    ''' Die Kanalwerte einer Farbe als Eingabefelder: Rot, Gruen, Blau und Alpha von 0 bis 255. Steht
    ''' im Aufklapper des Farbknopfs (<see cref="ColorEditor"/>) und im <see cref="ColorMixer"/> und
    ''' ist dort ueber <see cref="Color"/> an dieselbe Farbe gebunden wie Rad, Deckkraft und Hex-Feld.
    '''
    ''' <para>Ein Kanalfeld aendert nur seinen Kanal. Das Feld A ist dieselbe Deckung wie der
    ''' Deckkraftregler des Besitzers, nur in 0 bis 255 statt in Prozent; beide gehen ueber
    ''' <see cref="Color"/>, widersprechen sich also nie. Wo die Farbe keine Deckung kennt
    ''' (<see cref="ShowAlpha"/> aus), faellt das Feld A samt Spalte weg.</para>
    '''
    ''' <para><see cref="Orientation"/> legt die Anordnung fest: waagrecht (Vorgabe) stehen die vier
    ''' Felder in einer Zeile, so im Aufklapper; senkrecht untereinander mit gemeinsamer rechter
    ''' Kante, so im Farbmischer neben dem Rad. Alle Felder sind gleich gross, die Zahlen stehen
    ''' rechtsbuendig.</para>
    '''
    ''' <para>Getipptes gilt erst beim Verlassen des Feldes oder mit der Eingabetaste
    ''' (<see cref="SliderValueUpDown.DeferTextCommit"/>): wer 200 tippt, faerbt nicht erst auf 2 und
    ''' 20 um. Werte ausserhalb 0 bis 255 begrenzt das Feld selbst auf den Rand.</para>
    ''' </summary>
    Public Class ColorChannelFields
        Inherits UserControl

        Public Shared ReadOnly ColorProperty As StyledProperty(Of Color) =
            AvaloniaProperty.Register(Of ColorChannelFields, Color)(NameOf(Color), Colors.White, defaultBindingMode:=BindingMode.TwoWay)

        Public Shared ReadOnly ShowAlphaProperty As StyledProperty(Of Boolean) =
            AvaloniaProperty.Register(Of ColorChannelFields, Boolean)(NameOf(ShowAlpha), True)

        Public Shared ReadOnly OrientationProperty As StyledProperty(Of Orientation) =
            AvaloniaProperty.Register(Of ColorChannelFields, Orientation)(NameOf(Orientation), Orientation.Horizontal)

        Private Shared ReadOnly FieldNames As String() = {"RedValue", "GreenValue", "BlueValue", "AlphaChannelValue"}
        Private Shared ReadOnly CellNames As String() = {"RedCell", "GreenCell", "BlueCell", "AlphaCell"}

        ' Waagrecht: 38 breit, damit vier Zellen samt Buchstaben in den 220 breiten Aufklapper
        ' passen (44 wie neben den Reglern braeuchte 24 mehr). Senkrecht: 44 wie das Wertefeld der
        ' Deckkraft darunter, mit dem die Spalte rechts buendig steht. Die Hoehe gibt die Klasse
        ' slider-value vor (24).
        Friend Const HorizontalFieldWidth As Double = 38
        Friend Const VerticalFieldWidth As Double = 44
        ' Senkrecht 12 zwischen zwei Feldern, also ein Raster von 36 je Kanal.
        Friend Const VerticalRowGap As Double = 12
        Private Const HorizontalCellGap As Double = 4
        Private Const HorizontalLetterGap As Double = 2
        Private Const VerticalLetterGap As Double = 8

        Private _suppressSync As Boolean

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            ' Gleich breite Ziffern wie an der Anzeige der Pipette: die Zahlen stehen rechtsbuendig
            ' und springen beim Durchziehen des Rads nicht hin und her.
            For Each fieldName In FieldNames
                Dim field = Me.FindControl(Of SliderValueUpDown)(fieldName)
                If field Is Nothing Then Continue For
                field.FontFeatures = New FontFeatureCollection() From {
                    New FontFeature With {.Tag = "tnum", .Value = 1}
                }
                AddHandler field.PropertyChanged, AddressOf OnFieldPropertyChanged
            Next
            UpdateArrangement()
            UpdateFields()
        End Sub

        Public Property Color As Color
            Get
                Return GetValue(ColorProperty)
            End Get
            Set(value As Color)
                SetValue(ColorProperty, value)
            End Set
        End Property

        Public Property ShowAlpha As Boolean
            Get
                Return GetValue(ShowAlphaProperty)
            End Get
            Set(value As Boolean)
                SetValue(ShowAlphaProperty, value)
            End Set
        End Property

        Public Property Orientation As Orientation
            Get
                Return GetValue(OrientationProperty)
            End Get
            Set(value As Orientation)
                SetValue(OrientationProperty, value)
            End Set
        End Property

        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is ColorProperty Then
                UpdateFields()
            ElseIf change.Property Is ShowAlphaProperty OrElse change.Property Is OrientationProperty Then
                UpdateArrangement()
            End If
        End Sub

        ''' Stellt die vier Zellen nach Orientation auf. Waagrecht steht Zelle i in Spalte i, die
        ''' Spalten teilen sich die Breite; senkrecht steht Zelle i in Zeile i der ersten Spalte, die
        ''' Spalte misst so breit wie die breiteste Zelle, und jede Zelle liegt rechts, damit die
        ''' Felder eine gemeinsame Kante haben. Die Abstaende sind Raender der Zellen statt
        ''' ColumnSpacing und RowSpacing: leere Spalten und Zeilen trugen sonst ihren Abstand mit.
        '''
        ''' Ohne Deckung verschwindet nicht nur das Feld A, sondern auch die Breite seiner Spalte:
        ''' sie geht auf Auto und misst mit der ausgeblendeten Zelle null, R, G und B teilen sich den
        ''' Rest. Senkrecht faellt die vierte Zeile weg, die Spalte bleibt buendig. Spalten und
        ''' Zeilen bleiben immer vier; eine neue, kuerzere Liste wirft im Grid beim naechsten Messen
        ''' einen Indexfehler.
        Private Sub UpdateArrangement()
            Dim vertical = Orientation = Orientation.Vertical
            Dim grid = Me.FindControl(Of Grid)("ChannelGrid")
            If grid Is Nothing OrElse grid.ColumnDefinitions.Count < 4 Then Return

            For i = 0 To 3
                Dim cell = Me.FindControl(Of Grid)(CellNames(i))
                Dim field = Me.FindControl(Of SliderValueUpDown)(FieldNames(i))
                If cell Is Nothing OrElse field Is Nothing Then Continue For
                If vertical Then
                    Grid.SetColumn(cell, 0)
                    Grid.SetRow(cell, i)
                    cell.Margin = New Thickness(0, If(i > 0, VerticalRowGap, 0), 0, 0)
                    cell.HorizontalAlignment = HorizontalAlignment.Right
                    cell.ColumnSpacing = VerticalLetterGap
                Else
                    Grid.SetColumn(cell, i)
                    Grid.SetRow(cell, 0)
                    cell.Margin = New Thickness(If(i > 0, HorizontalCellGap, 0), 0, 0, 0)
                    cell.HorizontalAlignment = HorizontalAlignment.Left
                    cell.ColumnSpacing = HorizontalLetterGap
                End If
                Dim width = If(vertical, VerticalFieldWidth, HorizontalFieldWidth)
                field.Width = width
                field.MinWidth = width
            Next

            Dim alphaCell = Me.FindControl(Of Control)("AlphaCell")
            If alphaCell IsNot Nothing Then alphaCell.IsVisible = ShowAlpha

            Dim star = New GridLength(1, GridUnitType.Star)
            For c = 0 To 3
                If vertical Then
                    grid.ColumnDefinitions(c).Width = GridLength.Auto
                ElseIf c = 3 Then
                    grid.ColumnDefinitions(c).Width = If(ShowAlpha, star, GridLength.Auto)
                Else
                    grid.ColumnDefinitions(c).Width = star
                End If
            Next
        End Sub

        Private Sub UpdateFields()
            If _suppressSync Then Return
            _suppressSync = True
            Try
                Dim c = Color
                SetField("RedValue", c.R)
                SetField("GreenValue", c.G)
                SetField("BlueValue", c.B)
                SetField("AlphaChannelValue", c.A)
            Finally
                _suppressSync = False
            End Try
        End Sub

        Private Sub SetField(fieldName As String, channel As Byte)
            Dim field = Me.FindControl(Of SliderValueUpDown)(fieldName)
            If field Is Nothing Then Return
            Dim target = CDec(channel)
            If field.Value.HasValue AndAlso field.Value.Value = target Then Return
            field.Value = target
        End Sub

        Private Sub OnFieldPropertyChanged(sender As Object, e As AvaloniaPropertyChangedEventArgs)
            If _suppressSync OrElse e.Property IsNot NumericUpDown.ValueProperty Then Return
            Dim field = TryCast(sender, SliderValueUpDown)
            If field Is Nothing OrElse Not field.Value.HasValue Then Return

            ' Begrenzt wird hier noch einmal, auch wenn das Feld selbst schon klemmt: ein Wert, der
            ' von aussen an Value vorbei ankaeme, darf beim Umwandeln in ein Byte nicht werfen.
            Dim channel = CByte(Math.Max(0D, Math.Min(255D, Math.Round(field.Value.Value))))
            Dim c = Color
            Dim updated As Color
            Select Case field.Name
                Case "RedValue" : updated = Avalonia.Media.Color.FromArgb(c.A, channel, c.G, c.B)
                Case "GreenValue" : updated = Avalonia.Media.Color.FromArgb(c.A, c.R, channel, c.B)
                Case "BlueValue" : updated = Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, channel)
                Case "AlphaChannelValue" : updated = Avalonia.Media.Color.FromArgb(channel, c.R, c.G, c.B)
                Case Else : Return
            End Select
            If updated = c Then Return
            Color = updated
        End Sub

    End Class

End Namespace
