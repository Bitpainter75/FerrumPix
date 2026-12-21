Imports System.Collections
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Markup.Xaml

Namespace Controls

    ''' <summary>Die Liste der Bestandteile einer Maske (Auge, Verknuepfung, Art, nach oben und unten,
    ''' entfernen). Gemeinsam fuer das Maskenpanel des Editors und die Masken je Aufnahme der
    ''' Arbeitsflaeche zum Zusammenfuegen; die Zeilen sind <see cref="ViewModels.MaskComponentRow"/>.
    ''' Die Knoepfe rufen Befehle am DataContext auf: ToggleMaskComponentVisibleCommand,
    ''' CycleMaskComponentModeCommand, SelectMaskComponentCommand, MoveMaskComponentUpCommand,
    ''' MoveMaskComponentDownCommand und RemoveMaskComponentCommand, jeweils mit dem Index.</summary>
    Public Class MaskComponentList
        Inherits UserControl

        Public Shared ReadOnly RowsProperty As StyledProperty(Of IEnumerable) =
            AvaloniaProperty.Register(Of MaskComponentList, IEnumerable)(NameOf(Rows))

        Public Property Rows As IEnumerable
            Get
                Return GetValue(RowsProperty)
            End Get
            Set(value As IEnumerable)
                SetValue(RowsProperty, value)
            End Set
        End Property

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub

        Protected Overrides Sub OnPropertyChanged(change As AvaloniaPropertyChangedEventArgs)
            MyBase.OnPropertyChanged(change)
            If change.Property Is RowsProperty Then
                Dim items = Me.FindControl(Of ItemsControl)("ComponentItems")
                If items IsNot Nothing Then items.ItemsSource = Rows
            End If
        End Sub

        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Visual)
            If itemRoot IsNot Nothing Then FerrumPix.Services.LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub
    End Class

End Namespace
