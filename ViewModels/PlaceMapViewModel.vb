Imports System.Windows.Input
Imports ReactiveUI
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Die Karte im Dialog "Aufnahmeort setzen". Es gibt sie nur, solange der Dialog offen
    ''' und die Kartenansicht freigegeben ist: die Ansicht baut ihr Kartensteuerelement aus diesem
    ''' Objekt, ohne Objekt gibt es keines, und damit auch keine Anfrage an den Kachelserver.</summary>
    Public Class PlaceMapViewModel
        Inherits ReactiveObject

        Private _pin As MapCoordinate
        Private _zoom As Double = 2

        Public Sub New(tileUrl As String, startPlace As MapCoordinate, pinPlaced As Action(Of MapCoordinate))
            Me.TileUrl = tileUrl
            Me.StartPlace = startPlace
            PlacePinCommand = ReactiveCommand.Create(pinPlaced)
            ZoomInCommand = ReactiveCommand.Create(Sub() Zoom = Math.Round(Zoom) + 1)
            ZoomOutCommand = ReactiveCommand.Create(Sub() Zoom = Math.Round(Zoom) - 1)
        End Sub

        Public ReadOnly Property TileUrl As String
        Public ReadOnly Property StartPlace As MapCoordinate
        Public ReadOnly Property PlacePinCommand As ICommand
        Public ReadOnly Property ZoomInCommand As ICommand
        Public ReadOnly Property ZoomOutCommand As ICommand

        ''' <summary>Die erkannte Stelle aus dem Feld, Nothing solange dort keine steht.</summary>
        Public Property Pin As MapCoordinate
            Get
                Return _pin
            End Get
            Set(value As MapCoordinate)
                Me.RaiseAndSetIfChanged(_pin, value)
            End Set
        End Property

        Public Property Zoom As Double
            Get
                Return _zoom
            End Get
            Set(value As Double)
                Me.RaiseAndSetIfChanged(_zoom, Math.Max(Controls.PhotoMapControl.MinZoom, Math.Min(MapTileService.MaxZoom, value)))
            End Set
        End Property

        Public ReadOnly Property FailureText As String
            Get
                Return LocalizationService.T("Kartenkacheln konnten nicht geladen werden.")
            End Get
        End Property

    End Class

End Namespace
