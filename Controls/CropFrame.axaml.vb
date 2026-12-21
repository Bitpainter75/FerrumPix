Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml

Namespace Controls

    ''' <summary>Der Zuschnitt-Rahmen mit Drittellinien, acht Griffen und der Plakette mit der Groesse.
    ''' Gemeinsam fuer das Werkzeug Zuschneiden des Editors und den Zuschnitt der Arbeitsflaeche zum
    ''' Zusammenfuegen; den Zug rechnet <see cref="CropFrameDrag"/>.</summary>
    Public Class CropFrame
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        ''' <summary>Der Text der Plakette oben links (Groesse in Punkten); leer blendet nur den Text aus.</summary>
        Public Property BadgeText As String
            Get
                Return If(Me.FindControl(Of TextBlock)("CropSizeBadgeText")?.Text, "")
            End Get
            Set(value As String)
                Dim badge = Me.FindControl(Of TextBlock)("CropSizeBadgeText")
                If badge IsNot Nothing Then badge.Text = If(value, "")
            End Set
        End Property

        ''' <summary>Griffe zeigen (Rahmen zum Ziehen) oder nur die Kante (Rahmen zur Ansicht).</summary>
        Public Property ShowsHandles As Boolean
            Get
                Return If(Me.FindControl(Of Control)("CropHandles")?.IsVisible, True)
            End Get
            Set(value As Boolean)
                Dim handleLayer = Me.FindControl(Of Control)("CropHandles")
                If handleLayer IsNot Nothing Then handleLayer.IsVisible = value
            End Set
        End Property

    End Class

End Namespace
