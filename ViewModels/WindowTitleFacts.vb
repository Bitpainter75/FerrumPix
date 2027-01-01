Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>
    ''' Die Aufnahmedaten hinter dem Dateinamen in der Fensterleiste, in Betrachter und Editor:
    ''' welche gewaehlt sind und wie sie lauten. Ab Werk keine.
    '''
    ''' <para>Statisch aus demselben Grund wie <see cref="InfoPanelRowSettings"/>: gefragt wird bei
    ''' jedem Bildwechsel, und die Einstellungsdatei dafuer jedes Mal zu lesen waere zu teuer. Die
    ''' WERTE kommen aus <see cref="InfoPanelViewModel.ExifInfo"/> der Ansicht, also aus dem, was fuer
    ''' die Info-Leiste ohnehin geladen ist, und stehen in derselben Schreibweise da.</para>
    ''' </summary>
    Public NotInheritable Class WindowTitleFacts

        Private Sub New()
        End Sub

        ''' <summary>Was zwischen zwei Angaben steht, wie in der Fusszeile des Betrachters.</summary>
        Private Const Separator As String = "  •  "

        Private Shared ReadOnly _visible As New HashSet(Of InfoPanelRow)()

        ''' <summary>Die Wahl hat sich geaendert.</summary>
        Public Shared Event Changed()

        ''' <summary>Die waehlbaren Angaben in der Reihenfolge, in der sie in der Leiste stehen.</summary>
        Public Shared ReadOnly Property AllRows As IReadOnlyList(Of InfoPanelRow) =
            New InfoPanelRow() {InfoPanelRow.Camera, InfoPanelRow.Lens, InfoPanelRow.FocalLength,
                                InfoPanelRow.Aperture, InfoPanelRow.ShutterSpeed, InfoPanelRow.Iso,
                                InfoPanelRow.ExposureCompensation}

        Shared Sub New()
            Dim settings = AppSettingsService.Load()
            If settings Is Nothing Then Return
            If settings.WindowTitleShowCamera Then _visible.Add(InfoPanelRow.Camera)
            If settings.WindowTitleShowLens Then _visible.Add(InfoPanelRow.Lens)
            If settings.WindowTitleShowFocalLength Then _visible.Add(InfoPanelRow.FocalLength)
            If settings.WindowTitleShowAperture Then _visible.Add(InfoPanelRow.Aperture)
            If settings.WindowTitleShowShutterSpeed Then _visible.Add(InfoPanelRow.ShutterSpeed)
            If settings.WindowTitleShowIso Then _visible.Add(InfoPanelRow.Iso)
            If settings.WindowTitleShowExposureCompensation Then _visible.Add(InfoPanelRow.ExposureCompensation)
        End Sub

        Public Shared Function IsVisible(row As InfoPanelRow) As Boolean
            Return _visible.Contains(row)
        End Function

        ''' <summary>Ist ueberhaupt etwas gewaehlt? Sonst bleibt die Leiste, wie sie ohne diese
        ''' Funktion waere.</summary>
        Public Shared ReadOnly Property IsAnyVisible As Boolean
            Get
                Return _visible.Count > 0
            End Get
        End Property

        ''' <summary>Uebernimmt eine Wahl aus dem Einstellungsdialog: erst schreiben, dann melden.</summary>
        Public Shared Sub SetVisible(row As InfoPanelRow, visible As Boolean)
            If Not AllRows.Contains(row) OrElse IsVisible(row) = visible Then Return
            If visible Then _visible.Add(row) Else _visible.Remove(row)
            AppSettingsService.Update(Sub(s) WriteTo(s, row, visible))
            RaiseEvent Changed()
        End Sub

        Private Shared Sub WriteTo(settings As AppSettings, row As InfoPanelRow, visible As Boolean)
            Select Case row
                Case InfoPanelRow.Camera : settings.WindowTitleShowCamera = visible
                Case InfoPanelRow.Lens : settings.WindowTitleShowLens = visible
                Case InfoPanelRow.FocalLength : settings.WindowTitleShowFocalLength = visible
                Case InfoPanelRow.Aperture : settings.WindowTitleShowAperture = visible
                Case InfoPanelRow.ShutterSpeed : settings.WindowTitleShowShutterSpeed = visible
                Case InfoPanelRow.Iso : settings.WindowTitleShowIso = visible
                Case InfoPanelRow.ExposureCompensation : settings.WindowTitleShowExposureCompensation = visible
            End Select
        End Sub

        ''' <summary>Die gewaehlten Angaben zu einem Bild, jede ab der zweiten mit ihrem Trenner davor:
        ''' so faellt in der Leiste mit einer Angabe auch ihr Trenner weg. Was das Bild nicht hergibt,
        ''' fehlt.</summary>
        Public Shared Function Build(data As ExifData) As IReadOnlyList(Of String)
            If data Is Nothing OrElse Not IsAnyVisible Then Return Array.Empty(Of String)()
            Dim values = AllRows.Where(Function(row) IsVisible(row)).
                                 Select(Function(row) ValueOf(data, row)).
                                 Where(Function(value) value.Length > 0).ToList()
            Return values.Select(Function(value, index) If(index = 0, value, Separator & value)).ToList()
        End Function

        ''' <summary>Der Wert wie in der Info-Leiste (InfoSidebarView.axaml). Nur die ISO-Zahl bekommt
        ''' ihr Kuerzel davor, weil hier keine Beschriftung daneben steht.</summary>
        Private Shared Function ValueOf(data As ExifData, row As InfoPanelRow) As String
            Dim value As String = Nothing
            Select Case row
                Case InfoPanelRow.Camera : value = data.DisplayCamera
                Case InfoPanelRow.Lens : value = data.Lens
                Case InfoPanelRow.FocalLength : value = data.FocalLength
                Case InfoPanelRow.Aperture : value = data.Aperture
                Case InfoPanelRow.ShutterSpeed : value = data.ShutterSpeed
                Case InfoPanelRow.Iso : value = data.ISO
                Case InfoPanelRow.ExposureCompensation : value = data.ExposureCompensation
            End Select
            value = If(value, "").Trim()
            If row = InfoPanelRow.Iso AndAlso value.Length > 0 Then value = "ISO " & value
            Return value
        End Function

    End Class

End Namespace
