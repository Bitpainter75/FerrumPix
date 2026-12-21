Imports Avalonia.Controls
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml

Namespace Controls

    ''' <summary>Die Zoom-Gruppe unter der Buehne (Verkleinern, Regler, Vergroessern, 100 Prozent,
    ''' Einpassen). Gemeinsam fuer den Editor und die Arbeitsflaeche zum Zusammenfuegen; die Ansicht
    ''' haelt den Zoom selbst und hoert auf die Ereignisse und den Regler.
    '''
    ''' Der Regler laeuft von 0 bis 100 und bildet logarithmisch auf <see cref="MinPercent"/> bis
    ''' <see cref="MaxPercent"/> ab - derselbe Bereich wie im Betrachter.</summary>
    Public Class StageZoomBar
        Inherits UserControl

        Public Const MinPercent As Double = 5.0
        Public Const MaxPercent As Double = 2000.0

        ''' <summary>Schritt eines Klicks auf Verkleinern oder Vergroessern, in Reglerpunkten.</summary>
        Public Const ButtonStep As Double = 8.0

        ''' <summary>Schritt einer Rastung des Mausrads, in Reglerpunkten.</summary>
        Public Const WheelStep As Double = 6.0

        Public Event ZoomOutRequested As EventHandler(Of RoutedEventArgs)
        Public Event ZoomInRequested As EventHandler(Of RoutedEventArgs)
        Public Event ActualRequested As EventHandler(Of RoutedEventArgs)
        Public Event FitRequested As EventHandler(Of RoutedEventArgs)

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        ''' <summary>Der Regler (0 bis 100).</summary>
        Public ReadOnly Property Slider As RoundSlider
            Get
                Return Me.FindControl(Of RoundSlider)("EditorZoomSlider")
            End Get
        End Property

        ''' <summary>Die Anzeige in Prozent auf dem Knopf 100 Prozent.</summary>
        Public ReadOnly Property PercentText As TextBlock
            Get
                Return Me.FindControl(Of TextBlock)("ZoomPercentText")
            End Get
        End Property

        Public Shared Function SliderToZoom(s As Double) As Double
            Return MinPercent * Math.Pow(MaxPercent / MinPercent, s / 100.0)
        End Function

        Public Shared Function ZoomToSlider(zoomPct As Double) As Double
            Dim clamped = Math.Max(MinPercent, Math.Min(MaxPercent, zoomPct))
            Return Math.Max(0, Math.Min(100, Math.Log(clamped / MinPercent) / Math.Log(MaxPercent / MinPercent) * 100.0))
        End Function

        Private Sub OnZoomOut(sender As Object, e As RoutedEventArgs)
            RaiseEvent ZoomOutRequested(Me, e)
        End Sub

        Private Sub OnZoomIn(sender As Object, e As RoutedEventArgs)
            RaiseEvent ZoomInRequested(Me, e)
        End Sub

        Private Sub OnZoomActual(sender As Object, e As RoutedEventArgs)
            RaiseEvent ActualRequested(Me, e)
        End Sub

        Private Sub OnZoomFit(sender As Object, e As RoutedEventArgs)
            RaiseEvent FitRequested(Me, e)
        End Sub
    End Class

End Namespace
