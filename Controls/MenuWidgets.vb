Imports System.Collections.Generic
Imports System.Windows.Input
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Shapes
Imports Avalonia.Layout
Imports Avalonia.Media
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports FerrumPix.ViewModels

Namespace Controls

    ''' <summary>
    ''' Zeilen fuer das Kontextmenue, die keine Eintraege sind, sondern kleine Bedienelemente:
    ''' die Bewertungssterne mit Herz und die bunten Kreise der Farbetiketten.
    '''
    ''' Warum nicht als Untermenue: fuenf Sterne und neun Farben nebeneinander sind mit einem Blick
    ''' zu erfassen und mit einem Klick gesetzt. Als Untermenue braucht dasselbe zwei Klicks, und
    ''' aus den Farben werden Textzeilen, die man lesen muss statt sie zu sehen.
    '''
    ''' Ein Menue nimmt Objekte aus seiner Liste, die bereits Bedienelemente SIND, unveraendert als
    ''' eigene Zeile - genauso wie einen Trenner. Deshalb entstehen die Zeilen hier fertig.
    ''' </summary>
    Public NotInheritable Class MenuWidgets

        ' Dieselben Farben wie die Akzentauswahl in den Einstellungen und wie das Filtermenue.
        Private Shared ReadOnly LabelColors As (Name As String, Hex As String)() = {
            ("Orange", "#F08A1A"), ("Rot", "#E74C3C"), ("Pink", "#F03B88"),
            ("Lila", "#8B5CF6"), ("Blau", "#3B82F6"), ("Cyan", "#0891B2"),
            ("Türkis", "#0F766E"), ("Grün", "#22C55E"), ("Gelb", "#FACC15")}

        ''' <summary>Dieselben neun Farben, nur die Werte - in derselben Reihenfolge, in der sie im
        ''' Menue stehen. Die Tastenkuerzel ALT+1 bis ALT+9 belegen genau diese Reihenfolge und
        ''' lesen sie HIER, damit Menue und Tastatur nicht auseinanderlaufen koennen.</summary>
        Public Shared ReadOnly Property LabelColorValues As IReadOnlyList(Of String) =
            Array.ConvertAll(LabelColors, Function(color) color.Hex)

        ''' <summary>Dieselben neun Farben mit ihrem Namen (unuebersetzt, Schluessel fuer
        ''' LocalizationService.T), in derselben Reihenfolge. Die mobile Seite im Browser bietet
        ''' genau diese an.</summary>
        Friend Shared ReadOnly Property LabelColorEntries As IReadOnlyList(Of (Name As String, Hex As String)) = LabelColors

        Private Sub New()
        End Sub

        ''' <summary>Sterne, Favorit und, wo angeboten, Behalten und Verwerfen
        ''' in einer Zeile.
        '''
        ''' Die Zeile fuehrt sich SELBST nach. Ein Klick landet auf der Schaltflaeche und nicht auf
        ''' dem Menueeintrag darum - das Menue bleibt also offen. Waere die Anzeige nur beim Bauen
        ''' gesetzt, saehe man seine eigene Bewertung erst beim naechsten Oeffnen.
        '''
        ''' Der Zaehler daneben spiegelt dieselbe Regel wie die Kommandos: derselbe Stern noch
        ''' einmal setzt auf keine Bewertung zurueck.</summary>
        Public Shared Function RatingRow(rating As Integer, isFavorite As Boolean,
                                         setRating As ICommand, toggleFavorite As ICommand,
                                         Optional pickState As Integer = 0,
                                         Optional setPickState As ICommand = Nothing,
                                         Optional shownPickState As Func(Of Integer?) = Nothing) As Control
            If setRating Is Nothing AndAlso toggleFavorite Is Nothing AndAlso setPickState Is Nothing Then Return Nothing

            Dim row = NewRow()
            Dim current = rating
            Dim stars As New List(Of Button)()

            Dim showRating As Action =
                Sub()
                    For index = 0 To stars.Count - 1
                        Dim shouldBeActive = current >= index + 1
                        If shouldBeActive AndAlso Not stars(index).Classes.Contains("active") Then
                            stars(index).Classes.Add("active")
                        ElseIf Not shouldBeActive Then
                            stars(index).Classes.Remove("active")
                        End If
                    Next
                End Sub

            If setRating IsNot Nothing Then
                For star = 1 To 5
                    Dim wanted = star
                    Dim button As New Button With {
                        .Background = Brushes.Transparent,
                        .BorderThickness = New Thickness(0),
                        .Padding = New Thickness(0),
                        .Width = ButtonSize,
                        .Height = ButtonSize,
                        .Command = New DelegateCommand(
                            Sub()
                                setRating.Execute(wanted.ToString())
                                current = If(current = wanted, 0, wanted)
                                showRating()
                            End Sub)
                    }
                    button.Classes.Add("star-btn")
                    button.Classes.Add("compact")

                    Dim icon As New SvgIcon With {
                        .Source = "avares://FerrumPix/Assets/Icons/phosphor/bold/star-bold.svg",
                        .Width = 18,
                        .Height = 18
                    }
                    icon.Classes.Add("rating-star")
                    button.Content = icon
                    stars.Add(button)
                    row.Children.Add(button)
                Next
                showRating()
            End If

            If toggleFavorite IsNot Nothing Then
                Dim isSet = isFavorite
                Dim icon As New SvgIcon With {
                    .Source = "avares://FerrumPix/Assets/Icons/phosphor/bold/heart-bold.svg",
                    .Width = 18,
                    .Height = 18
                }
                icon.Classes.Add("fav-heart")
                If isSet Then icon.Classes.Add("active")

                Dim heart As New Button With {
                    .Background = Brushes.Transparent,
                    .BorderThickness = New Thickness(0),
                    .Padding = New Thickness(0),
                    .Width = ButtonSize,
                    .Height = ButtonSize,
                    .Margin = New Thickness(6, 0, 0, 0),
                    .Content = icon,
                    .Command = New DelegateCommand(
                        Sub()
                            toggleFavorite.Execute(Nothing)
                            isSet = Not isSet
                            If isSet Then
                                icon.Classes.Add("active")
                            Else
                                icon.Classes.Remove("active")
                            End If
                        End Sub)
                }
                heart.Classes.Add("favorite-btn")
                ' Ungesetzt in Farbe und Deckkraft der Sterne daneben (Stil im Thema).
                heart.Classes.Add("beside-stars")
                ToolTip.SetTip(heart, LocalizationService.T("Favorit"))
                row.Children.Add(heart)
            End If

            If setPickState IsNot Nothing Then AddPickButtons(row, pickState, setPickState, shownPickState)

            Return AsMenuRow(row)
        End Function

        ''' <summary>Behalten und Verwerfen, wie in der Info-Leiste: gesetzt gruen bzw. rot, ohne
        ''' Rahmen (Stil pick-btn im Thema). Derselbe Knopf noch einmal nimmt die Markierung zurueck;
        ''' die Zeile fuehrt sich selbst nach, das Menue bleibt offen.</summary>
        Private Shared Sub AddPickButtons(row As StackPanel, pickState As Integer, setPickState As ICommand,
                                          shownPickState As Func(Of Integer?))
            Dim current = pickState
            ' Der Betrachter kann bei offenem Menue weitergeblaettert sein; dann gilt dessen Bild.
            Dim followShown As Action =
                Sub()
                    Dim shown As Integer? = Nothing
                    If shownPickState IsNot Nothing Then shown = shownPickState()
                    If shown.HasValue Then current = shown.Value
                End Sub
            Dim buttons As New List(Of (Button As Button, State As Integer))()
            Dim showPick As Action =
                Sub()
                    For Each entry In buttons
                        If current = entry.State Then
                            If Not entry.Button.Classes.Contains("active") Then entry.Button.Classes.Add("active")
                        Else
                            entry.Button.Classes.Remove("active")
                        End If
                    Next
                End Sub
            For Each spec In {(State:=1, Icon:="thumbs-up", StyleClass:="pick-keep", Tip:="Als behalten markieren (erneut nimmt es zurück)"),
                              (State:=-1, Icon:="thumbs-down", StyleClass:="pick-reject", Tip:="Als verworfen markieren (erneut nimmt es zurück)")}
                Dim wanted = spec.State
                Dim button As New Button With {
                    .Width = ButtonSize,
                    .Height = ButtonSize,
                    .Padding = New Thickness(0),
                    .Margin = New Thickness(If(wanted = 1, 4, 0), 0, 0, 0),
                    .Content = New SvgIcon With {
                        .Source = "avares://FerrumPix/Assets/Icons/phosphor/bold/" & spec.Icon & "-bold.svg",
                        .Width = 18,
                        .Height = 18
                    },
                    .Command = New DelegateCommand(
                        Sub()
                            followShown()
                            Dim target = If(current = wanted, 0, wanted)
                            setPickState.Execute(target.ToString(Globalization.CultureInfo.InvariantCulture))
                            current = target
                            followShown()
                            showPick()
                        End Sub)
                }
                button.Classes.Add("icon-btn")
                button.Classes.Add("pick-btn")
                button.Classes.Add(spec.StyleClass)
                button.Classes.Add("beside-stars")
                ToolTip.SetTip(button, LocalizationService.T(spec.Tip))
                buttons.Add((button, wanted))
                row.Children.Add(button)
            Next
            showPick()
        End Sub

        ''' <summary>Die Farbetiketten als Kreise; dieselbe Farbe noch einmal entfernt das Etikett.
        ''' Das gesetzte Etikett traegt einen schwarz-weissen Doppelring, und der wandert beim Klick sofort mit - wie bei den Sternen
        ''' bleibt das Menue dabei offen.</summary>
        Public Shared Function ColorLabelRow(currentLabel As String, setLabel As ICommand) As Control
            If setLabel Is Nothing Then Return Nothing

            Dim row = NewRow()
            Dim current = If(currentLabel, "")
            Dim marks As New Dictionary(Of String, Panel)(StringComparer.OrdinalIgnoreCase)

            Dim showLabel As Action =
                Sub()
                    For Each pair In marks
                        pair.Value.IsVisible = String.Equals(pair.Key, current, StringComparison.OrdinalIgnoreCase)
                    Next
                End Sub

            For Each entry In LabelColors
                Dim hex = entry.Hex
                ' Der Doppelring bleibt bei jeder Etikettfarbe und in jedem Erscheinungsbild sichtbar:
                ' Schwarz trennt ihn vom hellen Untergrund, Weiss vom dunklen. Beide liegen AUSSEN
                ' um den Farbkreis, damit die Farbe selbst unverfaelscht bleibt.
                Dim blackMark As New Ellipse With {
                    .Width = ButtonSize,
                    .Height = ButtonSize,
                    .Fill = Brushes.Black
                }
                Dim whiteMark As New Ellipse With {
                    .Width = ButtonSize - 4,
                    .Height = ButtonSize - 4,
                    .Fill = Brushes.White
                }
                Dim selectionMark As New Panel With {.IsVisible = False}
                selectionMark.Children.Add(blackMark)
                selectionMark.Children.Add(whiteMark)
                marks(hex) = selectionMark

                Dim stack As New Panel()
                stack.Children.Add(selectionMark)
                stack.Children.Add(New Ellipse With {
                    .Width = 16,
                    .Height = 16,
                    .Fill = New SolidColorBrush(Color.Parse(hex))
                })

                Dim button As New Button With {
                    .Padding = New Thickness(0),
                    .Width = ButtonSize,
                    .Height = ButtonSize,
                    .CornerRadius = New CornerRadius(ButtonSize / 2),
                    .Content = stack,
                    .Command = New DelegateCommand(
                        Sub()
                            setLabel.Execute(hex)
                            ' Dieselbe Farbe noch einmal nimmt das Etikett weg - genau wie die
                            ' Kommandos dahinter es handhaben.
                            current = If(String.Equals(current, hex, StringComparison.OrdinalIgnoreCase), "", hex)
                            showLabel()
                        End Sub)
                }
                button.Classes.Add("ghost")
                ' Derselbe Etikettknopf wie in Info-Leiste und Vollbild (Stil label-chip im Thema).
                ' Die Masse stehen hier trotzdem selbst: der Doppelring rechnet mit ButtonSize, und
                ' Knopf und Ring muessen gleich gross bleiben, auch wenn ButtonSize sich aendert.
                button.Classes.Add("label-chip")
                ToolTip.SetTip(button, LocalizationService.T(entry.Name))
                row.Children.Add(button)
            Next
            showLabel()
            Return AsMenuRow(row)
        End Function

        ''' <summary>Die Zeile als Menueeintrag verpacken.
        '''
        ''' Ein Menue verpackt jedes Element, das selbst KEIN Menueeintrag ist, in einen. Damit
        ''' greift auch die Vorlage des Menues: sie setzt Beschriftung, Kommando und Untereintraege
        ''' aus Eigenschaften, die es hier nicht gibt. Erst blieb die Zeile dadurch leer, danach
        ''' liess sich nichts anklicken.
        '''
        ''' Deshalb die Klasse "widget": die Vorlage im Menue nimmt sie ausdruecklich aus. Was hier
        ''' steht, steht damit allein hier - der Menueeintrag ist nur noch der Rahmen darum.</summary>
        Private Shared Function AsMenuRow(content As Control) As MenuItem
            Dim row As New MenuItem With {
                .Header = content,
                .Padding = New Thickness(0),
                .MinWidth = 0
            }
            row.Classes.Add("widget")
            Return row
        End Function

        ''' <summary>Die Zeile mit den neun Farbkreisen ist das BREITESTE im ganzen Menue und
        ''' bestimmt damit dessen Breite - eine Mindestbreite an den Eintraegen aendert daran
        ''' nichts. Wer das Menue schmaler haben will, aendert deshalb hier: Knopfgroesse und
        ''' Abstand. Neun mal <see cref="ButtonSize"/> plus acht mal Abstand plus Rand. Ein
        ''' Kreuz zum Zuruecksetzen gibt es in keiner der beiden Zeilen: derselbe Stern, dieselbe Farbe
        ''' noch einmal nimmt zurueck.</summary>
        Private Const ButtonSize As Integer = 24
        Private Const RowSpacing As Integer = 4

        ''' <summary>Seitlich KEIN eigener Rand. Der Kopfbereich eines Menueeintrags polstert schon
        ''' 14 Punkt, und genau dort beginnen auch die Symbole der uebrigen Eintraege - ein
        ''' zusaetzlicher Rand rueckte die Zeilen sichtbar gegen sie ein.</summary>
        Private Shared Function NewRow() As StackPanel
            Return New StackPanel With {
                .Orientation = Orientation.Horizontal,
                .Spacing = RowSpacing,
                .Margin = New Thickness(0, 4, 0, 4)
            }
        End Function

    End Class

End Namespace
