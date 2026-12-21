Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml
Imports FerrumPix.Services

Namespace Controls

    ''' <summary>Der Vorher/Nachher-Teiler der Buehne: Linie (2 Punkte), Griffzone (14 Punkte, ueber die
    ''' ganze Bildhoehe), runder Griff (36 Punkte) in der Mitte des sichtbaren Bildstreifens, dazu die
    ''' Schilder "Vorher" und "Nachher". Gemeinsam fuer den Editor und die Arbeitsflaeche zum
    ''' Zusammenfuegen: beide setzen ihn ueber <see cref="Place"/> und fragen <see cref="Hits"/>; die
    ''' Lage klemmt <see cref="ClampPosition"/>, damit der Griff im sichtbaren Streifen bleibt.
    '''
    ''' Das Steuerelement liegt ueber der ganzen Buehne (Ursprung 0, 0, Groesse der Buehne) und hat
    ''' keinen Hintergrund: Zeiger treffen nur seine Teile.</summary>
    Public Class CompareSplitter
        Inherits UserControl

        ''' <summary>Abstand in Punkten, den der Teiler zu einem BUEHNENrand haelt, der das Bild
        ''' abschneidet: der halbe Griff (18) und etwas Luft.</summary>
        Public Const EdgeMargin As Double = 24.0

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        ''' <summary>Setzt die Schilder (fertig uebersetzt); ohne Aufruf bleiben "Vorher" und "Nachher"
        ''' wie im Editor. Die Arbeitsflaeche zum Zusammenfuegen nennt sie "Aufnahme" und "Ergebnis".
        ''' Die Texte tragen danach die Klasse no-translate, damit der Baumdurchlauf der Sprache sie
        ''' nicht wieder ueberschreibt.</summary>
        Public Sub SetLabels(beforeText As String, afterText As String)
            For Each pair In {("BeforeLabel", beforeText), ("AfterLabel", afterText)}
                Dim label = Me.FindControl(Of Border)(pair.Item1)
                Dim text = TryCast(label?.Child, TextBlock)
                If text Is Nothing Then Continue For
                If Not text.Classes.Contains(FerrumPix.Services.LocalizationService.KeineUebersetzung) Then text.Classes.Add(FerrumPix.Services.LocalizationService.KeineUebersetzung)
                text.Text = If(pair.Item2, "")
            Next
        End Sub

        ''' <summary>Setzt Linie, Griffzone, Griff und Schilder fuer ein Bild an
        ''' (<paramref name="imageLeft"/>, <paramref name="imageTop"/>) mit der Groesse
        ''' <paramref name="imageWidth"/> mal <paramref name="imageHeight"/> auf einer Buehne der Hoehe
        ''' <paramref name="stageHeight"/>; <paramref name="position"/> ist der Anteil der Bildbreite.
        ''' Unsichtbar mit <paramref name="show"/> False.</summary>
        Public Sub Place(imageLeft As Double, imageTop As Double, imageWidth As Double, imageHeight As Double,
                         stageHeight As Double, position As Double, show As Boolean)
            Dim sliderX = imageLeft + imageWidth * position
            Dim divider = Me.FindControl(Of Border)("SliderDivider")
            If divider IsNot Nothing Then
                divider.IsVisible = show
                Canvas.SetLeft(divider, sliderX - 1)
                Canvas.SetTop(divider, imageTop)
                divider.Height = imageHeight
            End If
            ' Breite Griffzone deckungsgleich ueber der Trennlinie (Linie ziehen + Cursor).
            Dim dividerHit = Me.FindControl(Of Border)("SliderDividerHit")
            If dividerHit IsNot Nothing Then
                dividerHit.IsVisible = show
                Canvas.SetLeft(dividerHit, sliderX - 7)
                Canvas.SetTop(dividerHit, imageTop)
                dividerHit.Height = imageHeight
            End If
            Dim handle = Me.FindControl(Of Border)("SliderHandleCircle")
            If handle IsNot Nothing Then
                handle.IsVisible = show
                Canvas.SetLeft(handle, sliderX - 18)
                Canvas.SetTop(handle, HandleCenterY(stageHeight, imageTop, imageHeight) - 18)
            End If
            Dim beforeLabel = Me.FindControl(Of Border)("BeforeLabel")
            If beforeLabel IsNot Nothing Then
                beforeLabel.IsVisible = show
                Canvas.SetLeft(beforeLabel, imageLeft + 12)
                Canvas.SetTop(beforeLabel, imageTop + 8)
            End If
            Dim afterLabel = Me.FindControl(Of Border)("AfterLabel")
            If afterLabel IsNot Nothing Then
                afterLabel.IsVisible = show
                Canvas.SetLeft(afterLabel, imageLeft + imageWidth - 90)
                Canvas.SetTop(afterLabel, imageTop + 8)
            End If
        End Sub

        ''' <summary>Trifft ein Buehnenpunkt die Greifzone (Trennlinie +-7 ueber die Bildhoehe oder der
        ''' runde Griff +-18)? Dieselben Masse wie <see cref="Place"/>.</summary>
        Public Shared Function Hits(pointX As Double, pointY As Double, imageLeft As Double, imageTop As Double,
                                    imageWidth As Double, imageHeight As Double, stageHeight As Double, position As Double) As Boolean
            If imageWidth <= 0 OrElse imageHeight <= 0 Then Return False
            Dim sliderX = imageLeft + imageWidth * position
            If Math.Abs(pointX - sliderX) <= 7.0 AndAlso pointY >= imageTop AndAlso pointY <= imageTop + imageHeight Then Return True
            Dim centerY = HandleCenterY(stageHeight, imageTop, imageHeight)
            Return Math.Abs(pointX - sliderX) <= 18.0 AndAlso Math.Abs(pointY - centerY) <= 18.0
        End Function

        ''' <summary>True, wenn der Zeiger auf einem Teil des Teilers steht. Geprueft wird der
        ''' Vorfahrenpfad, weil der Druck auf dem Zeichen im Griff ankommt, nicht auf dem Rahmen.</summary>
        Public Shared Function IsWithin(source As Object) As Boolean
            Dim current = TryCast(source, Control)
            While current IsNot Nothing
                If String.Equals(current.Name, "SliderHandleCircle", StringComparison.Ordinal) OrElse
                   String.Equals(current.Name, "SliderDivider", StringComparison.Ordinal) OrElse
                   String.Equals(current.Name, "SliderDividerHit", StringComparison.Ordinal) Then
                    Return True
                End If
                current = TryCast(current.Parent, Control)
            End While
            Return False
        End Function

        ''' <summary>Klemmt die Lage des Teilers (Anteil der Bildbreite, 0 bis 1) in den sichtbaren
        ''' Bildstreifen (Schnitt aus Bild und Buehne). Liegt er darin, bleibt er; sonst kommt er an
        ''' den NAECHSTEN Rand. An einem Rand, den die Buehne zieht, haelt er <see cref="EdgeMargin"/>
        ''' Abstand; an einem sichtbaren Bildrand darf er bis an die Kante.</summary>
        Public Shared Function ClampPosition(position As Double, stageWidth As Double,
                                             imageLeft As Double, imageWidth As Double) As Double
            Dim p = If(Double.IsNaN(position), 0.5, Math.Max(0.0, Math.Min(1.0, position)))
            If imageWidth <= 0 OrElse stageWidth <= 0 Then Return p
            Dim imageRight = imageLeft + imageWidth
            Dim visibleLeft = Math.Max(imageLeft, 0.0)
            Dim visibleRight = Math.Min(imageRight, stageWidth)
            If visibleRight <= visibleLeft Then Return p
            Dim low = If(imageLeft < 0.0, EdgeMargin, imageLeft)
            Dim high = If(imageRight > stageWidth, stageWidth - EdgeMargin, imageRight)
            If high < low Then
                low = (visibleLeft + visibleRight) / 2.0
                high = low
            End If
            Dim x = imageLeft + imageWidth * p
            If x >= low AndAlso x <= high Then Return p
            x = If(x < low, low, high)
            Return Math.Max(0.0, Math.Min(1.0, (x - imageLeft) / imageWidth))
        End Function

        ''' <summary>Senkrechte Mitte des sichtbaren Bildstreifens; dort steht der runde Griff.</summary>
        Public Shared Function HandleCenterY(stageHeight As Double, imageTop As Double, imageHeight As Double) As Double
            Dim visibleTop = Math.Max(imageTop, 0.0)
            Dim visibleBottom = Math.Min(imageTop + imageHeight, stageHeight)
            If visibleBottom <= visibleTop Then Return imageTop + imageHeight / 2.0
            Return (visibleTop + visibleBottom) / 2.0
        End Function
    End Class

End Namespace
