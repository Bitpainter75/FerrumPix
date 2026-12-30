Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Der Einstieg "Importieren" in der Galerie: Dialog und Lauf stehen im
    ' Hauptfenster (MainWindowViewModelImport), hier nur der Knopf und was danach passiert.
    Partial Public Class GalleryViewModel

        Private _importCommand As ICommand
        Public ReadOnly Property ImportCommand As ICommand
            Get
                If _importCommand Is Nothing Then
                    _importCommand = ReactiveCommand.CreateFromTask(AddressOf ImportAsync)
                End If
                Return _importCommand
            End Get
        End Property

        ''' <summary>Dialog, Lauf, Meldung. Danach zeigt die Galerie das Eingelesene, damit man gleich
        ''' mit dem Sichten anfangen kann (<see cref="ShowImportResultAsync"/>).</summary>
        Public Async Function ImportAsync() As Task
            If _mainVm Is Nothing Then Return
            Dim suggested = If(CurrentFolder IsNot Nothing AndAlso IO.Directory.Exists(CurrentFolder), CurrentFolder, "")
            Dim request = Await _mainVm.ShowImportDialogAsync(suggested)
            If request Is Nothing Then Return
            Dim result = Await _mainVm.RunImportAsync(request)
            If result Is Nothing Then Return

            Dim outcome = DescribeImport(result)
            StatusText = outcome.Status
            If outcome.Message.Length > 0 Then Await _mainVm.ShowMessageAsync(outcome.Title, outcome.Message)
            Await ShowImportResultAsync(result, request.ShowOnlyImported)
        End Function

        ''' <summary>Was die Galerie nach einem Lauf zeigt: mit dem Schalter des Dialogs alles neu
        ''' Angelegte zusammen ("Letzter Import"), gleich in wie vielen Ordnern es liegt, sonst den
        ''' Ordner der ersten Aufnahme.
        '''
        ''' Auch mit dem Schalter bleibt es beim Ordner, wenn die Liste leer waere oder einen aelteren
        ''' Lauf zeigte: nichts Neues, nichts festgehalten, oder nichts davon zeigt die Trefferliste
        ''' (etwa ein Ziel in einem versteckten Ordner).</summary>
        Private Async Function ShowImportResultAsync(result As ImportResult, showOnlyImported As Boolean) As Task
            Dim showList = False
            ' Fragt die Platte, deshalb nicht auf dem Anzeigefaden.
            If showOnlyImported AndAlso result.Recorded Then showList = Await Task.Run(Function() result.NewFiles.Any(AddressOf IsShownImportFile))
            If showList Then
                ShowLastImportAfterRun(result.FirstTargetFolder)
            ElseIf Not String.IsNullOrEmpty(result.FirstTargetFolder) AndAlso IO.Directory.Exists(result.FirstTargetFolder) Then
                Await NavigateToFolderAsync(result.FirstTargetFolder)
            End If
        End Function

        ''' <summary>Statuszeile und Meldung nach einem Lauf. Ohne Meldung (leer), wenn alles ankam oder
        ''' der Anwender selbst abbrach. Hat der Lauf angehalten, steht der Grund vorn, darunter die
        ''' Zahlen und dass ein erneuter Import weitermacht.</summary>
        Friend Shared Function DescribeImport(result As ImportResult) As (Status As String, Title As String, Message As String)
            Dim text = String.Format(LocalizationService.T("Importiert: {0} neu, {1} schon vorhanden"), result.Copied, result.AlreadyPresent)
            If result.Failed.Count > 0 Then
                text &= ", " & String.Format(LocalizationService.T("{0} fehlgeschlagen"), result.Failed.Count)
            End If
            Dim stopped = result.StopReason <> ImportStopReason.None
            If stopped Then text &= ", " & String.Format(LocalizationService.T("{0} noch ausstehend"), result.Remaining)
            If result.Cancelled Then text &= ". " & LocalizationService.T("Abgebrochen")

            Dim lines As New List(Of String)()
            If stopped Then lines.Add(ImportStopText(result))
            If stopped OrElse result.Failed.Count > 0 Then lines.Add(text)
            If result.Failed.Count > 0 Then lines.Add(String.Join(", ", result.Failed))
            If stopped Then lines.Add(LocalizationService.T("Ein erneuter Import macht mit den übrigen Dateien weiter."))
            Return (text, If(stopped, LocalizationService.T("Import angehalten"), LocalizationService.T("Nicht alles importiert")),
                    String.Join(Environment.NewLine, lines))
        End Function

        Private Shared Function ImportStopText(result As ImportResult) As String
            Dim template As String
            Select Case result.StopReason
                Case ImportStopReason.SourceGone : template = LocalizationService.T("Die Quelle {0} ist nicht mehr erreichbar.")
                Case ImportStopReason.TargetGone : template = LocalizationService.T("Das Ziel {0} ist nicht mehr erreichbar.")
                Case ImportStopReason.TargetFull : template = LocalizationService.T("Am Ziel {0} ist kein Platz mehr frei.")
                Case ImportStopReason.BackupGone : template = LocalizationService.T("Der Sicherungsordner {0} ist nicht mehr erreichbar.")
                Case Else : template = LocalizationService.T("Im Sicherungsordner {0} ist kein Platz mehr frei.")
            End Select
            Return String.Format(template, result.StoppedAt)
        End Function

    End Class

End Namespace
