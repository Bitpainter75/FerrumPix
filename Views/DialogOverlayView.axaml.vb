Imports Avalonia.Controls
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Platform.Storage
Imports FerrumPix.Services
Imports FerrumPix.ViewModels
Imports System.Linq

Namespace Views

    Public Class DialogOverlayView
        Inherits UserControl

        ''' <summary>Ein Flyout entsteht erst beim Oeffnen aus seinem Template und ist beim
        ''' einmaligen Durchlauf ueber das Fenster noch nicht da. Ohne diesen Einstieg bleibt sein
        ''' Inhalt in der Ausgangssprache stehen, waehrend die uebrige Oberflaeche umgeschaltet
        ''' hat.</summary>
        Private Sub OnLocalizedFlyoutOpened(sender As Object, e As EventArgs)
            LocalizeFlyoutContent(sender)
        End Sub

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            ' Ausklappliste nie schmaler als der Knopf (siehe FlyoutHelpers).
            MatchFlyoutWidthToButton(Me.FindControl(Of Button)("DialogFormatDropDownButton"))
            AddHandler SizeChanged, Sub(s, e) TryCast(DataContext, MainWindowViewModel)?.NoteDialogAreaWidth(e.NewSize.Width)
            AddHandler DataContextChanged, Sub(s, e) TryCast(DataContext, MainWindowViewModel)?.NoteDialogAreaWidth(Bounds.Width)
        End Sub

        Private Sub OnDialogFormatOptionClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If button Is Nothing OrElse vm Is Nothing Then Return
            Dim selected = TryCast(button.DataContext, String)
            If Not String.IsNullOrEmpty(selected) Then
                vm.DialogSelectedFormat = selected
            End If
            FlyoutHelpers.CloseContainingFlyout(button)
            e.Handled = True
        End Sub

        Private Sub OnDialogSaveTargetClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If button Is Nothing OrElse vm Is Nothing Then Return
            vm.SetDialogSaveAsTarget(TryCast(button.Tag, String))
            e.Handled = True
        End Sub

        ''' Die beiden Knoepfe der Farbtiefe; im Tag steht 8 oder 16.
        Private Sub OnDialogBitDepthClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If button Is Nothing OrElse vm Is Nothing Then Return
            vm.SetDialogBitDepth(If(String.Equals(TryCast(button.Tag, String), "16", StringComparison.Ordinal), 16, 8))
            e.Handled = True
        End Sub

        ''' Platzhalter des Zieldateinamens an der Cursorposition einfuegen, wie im
        ''' Stapel-Umbenennen-Dialog.
        Private Sub OnInsertNamePlaceholder(sender As Object, e As RoutedEventArgs)
            Dim chip = TryCast(sender, Button)
            Dim box = Me.FindControl(Of TextBox)("TargetNamePatternTextBox")
            If chip Is Nothing OrElse box Is Nothing Then Return
            Dim placeholder = TryCast(chip.Tag, String)
            If String.IsNullOrEmpty(placeholder) Then Return

            Dim text = If(box.Text, "")
            Dim caret = Math.Max(0, Math.Min(box.CaretIndex, text.Length))
            box.Text = text.Substring(0, caret) & placeholder & text.Substring(caret)
            box.CaretIndex = caret + placeholder.Length
            box.Focus()
            e.Handled = True
        End Sub

        ''' Schnellwahl des Zielordners: aktueller Ordner oder zuletzt gespeicherter.
        Private Sub OnTargetFolderChoiceClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If button Is Nothing OrElse vm Is Nothing Then Return
            vm.SetDialogTargetFolderChoice(TryCast(button.Tag, String))
            e.Handled = True
        End Sub

        ''' Einzeloption „Katalog-Metadaten übernehmen" umschalten (Akzent = aktiv).
        Private Sub OnDialogMetaCopyToggleClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If button Is Nothing OrElse vm Is Nothing Then Return
            vm.ToggleDialogSaveAsMetaOption(TryCast(button.Tag, String))
            e.Handled = True
        End Sub

        Private Async Sub OnBrowseSaveTargetFolderClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, MainWindowViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim folders = Await FolderRootPickers.OpenFolderPickerAsync(topLevel,New FolderPickerOpenOptions With {
                    .Title = LocalizationService.T("Zielordner wählen"),
                    .AllowMultiple = False,
                    .SuggestedStartLocation = Await FolderPickerStart.ForPathAsync(topLevel, vm.DialogSaveAsTargetFolder)
                })
                Dim folder = folders?.FirstOrDefault()
                If folder IsNot Nothing Then
                    Dim path = folder.Path.LocalPath
                    If Not String.IsNullOrWhiteSpace(path) Then vm.DialogSaveAsTargetFolder = path
                End If
            Catch
            End Try
            e.Handled = True
        End Sub

    End Class

End Namespace
