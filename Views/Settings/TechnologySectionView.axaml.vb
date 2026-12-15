Imports Avalonia.Controls
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml

Namespace Views.Settings

    ''' <summary>Abschnitt „Technologie" der Einstellungen, siehe <see cref="SettingsSectionView"/>.</summary>
    Public Class TechnologySectionView
        Inherits SettingsSectionView

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            ' Bei jedem Anzeigen neu: die Sprache kann sich seit dem Aufbau geaendert haben, und
            ' der Text traegt die Klasse no-translate, weil er aus dem Code kommt.
            AddHandler AttachedToVisualTree, Sub() UpdateLibheifStatus()
        End Sub

        ''' <summary>Ob eine libheif des Systems gefunden wurde und ob sie HEVC kann. FerrumPix
        ''' liefert keine mit (Patentlage von HEVC); dieselbe Auskunft wie im Hinweis beim Oeffnen
        ''' einer HEIC.</summary>
        Private Sub UpdateLibheifStatus()
            Dim target = Me.FindControl(Of TextBlock)("LibheifStatusText")
            If target Is Nothing Then Return
            target.Text = LibheifStatus()
        End Sub

        Friend Shared Function LibheifStatus() As String
            If Services.MacImageIoService.IsAvailable Then
                Return Services.LocalizationService.T("Nicht mitgeliefert. macOS liest HEIC selbst")
            End If
            If Not Services.HeifDecodeService.LibheifDecodesHevc AndAlso Services.WindowsImagingService.IsAvailable Then
                Return Services.LocalizationService.T("Nicht mitgeliefert. Windows liest HEIC selbst")
            End If
            If Not Services.HeifDecodeService.IsAvailable Then
                Return Services.LocalizationService.T("Nicht mitgeliefert und auf diesem System nicht gefunden")
            End If
            Dim name = Services.HeifDecodeService.LoadedLibraryName
            If Services.HeifDecodeService.LibheifDecodesHevc Then
                Return String.Format(Services.LocalizationService.T("Nicht mitgeliefert. Gefunden: {0}, mit HEVC-Decoder"), name)
            End If
            Return String.Format(Services.LocalizationService.T("Nicht mitgeliefert. Gefunden: {0}, ohne HEVC-Decoder"), name)
        End Function

        Private Sub OnLicenseLinkClick(sender As Object, e As RoutedEventArgs)
            Owner?.OnLicenseLinkClick(sender, e)
        End Sub
    End Class

End Namespace
