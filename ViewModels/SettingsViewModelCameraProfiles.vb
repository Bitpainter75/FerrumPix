Imports System
Imports System.Globalization
Imports System.IO
Imports System.Windows.Input
Imports ReactiveUI
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Die Zeile "Kameraprofile" auf der Seite RAW-Entwicklung: der Ordner CameraProfiles
    ''' im Datenordner, ein frei waehlbarer weiterer Ordner, die Zahl gefundener Profile und Kameras,
    ''' dazu "Ordner öffnen", "Weiteren Ordner wählen" und "Neu einlesen" (CameraProfileLibrary).</summary>
    Partial Public Class SettingsViewModel

        Private _cameraProfileLibraryHooked As Boolean
        Private _cameraProfileReloading As Boolean

        ''' <summary>Der Ordner im Datenordner.</summary>
        Public ReadOnly Property CameraProfilesFolderText As String
            Get
                HookCameraProfileLibrary()
                Return AppFolders.CameraProfilesFolder
            End Get
        End Property

        ''' <summary>Der weitere Ordner, leer wenn keiner gewaehlt ist.</summary>
        Public ReadOnly Property CameraProfileExtraFolderText As String
            Get
                Return If(AppSettingsService.Load().CameraProfileFolder, "")
            End Get
        End Property

        Public ReadOnly Property HasCameraProfileExtraFolder As Boolean
            Get
                Return Not String.IsNullOrWhiteSpace(CameraProfileExtraFolderText)
            End Get
        End Property

        ''' <summary>Wie viele Profile fuer wie viele Kameras gefunden wurden, oder dass gerade
        ''' gelesen wird.</summary>
        Public ReadOnly Property CameraProfileCountText As String
            Get
                HookCameraProfileLibrary()
                Dim count = CameraProfileLibrary.ProfileCount
                If _cameraProfileReloading OrElse count < 0 Then Return LocalizationService.T("Kameraprofile werden eingelesen ...")
                Dim text As String
                If count = 0 Then
                    text = LocalizationService.T("Noch keine Kameraprofile gefunden.")
                Else
                    text = String.Format(CultureInfo.CurrentCulture, LocalizationService.T("Gefundene Kameraprofile: {0} für {1} Kameras"),
                                         count, CameraProfileLibrary.CameraCount)
                End If
                Dim unusable = CameraProfileLibrary.UnusableCount
                If unusable > 0 Then
                    text &= " " & String.Format(CultureInfo.CurrentCulture, LocalizationService.T("Nicht lesbar: {0}"), unusable)
                End If
                Return text
            End Get
        End Property

        Public ReadOnly Property CanOpenCameraProfilesFolder As Boolean
            Get
                Return Not BrowserBridge.IsActive
            End Get
        End Property

        Public ReadOnly Property OpenCameraProfilesFolderCommand As ICommand =
            ReactiveCommand.Create(Sub() OpenCameraProfilesFolder())

        Public ReadOnly Property ReloadCameraProfilesCommand As ICommand =
            ReactiveCommand.CreateFromTask(Function() ReloadCameraProfilesAsync())

        Public ReadOnly Property ClearCameraProfileExtraFolderCommand As ICommand =
            ReactiveCommand.CreateFromTask(Function() SetCameraProfileExtraFolderAsync(""))

        ''' <summary>Setzt den weiteren Ordner (leer fuer keinen) und liest neu ein. Fuer den
        ''' Ordnerwaehler der Seite.</summary>
        Public Async Function SetCameraProfileExtraFolderAsync(folder As String) As Threading.Tasks.Task
            AppSettingsService.Update(Sub(s) s.CameraProfileFolder = If(folder, ""))
            Me.RaisePropertyChanged(NameOf(CameraProfileExtraFolderText))
            Me.RaisePropertyChanged(NameOf(HasCameraProfileExtraFolder))
            Await ReloadCameraProfilesAsync()
        End Function

        Private Shared Sub OpenCameraProfilesFolder()
            Dim folder = AppFolders.CameraProfilesFolder
            Try
                Directory.CreateDirectory(folder)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.CameraProfilesFolder", ex)
            End Try
            ShellOpenService.Open(folder, "Settings.CameraProfilesFolder")
        End Sub

        Private Async Function ReloadCameraProfilesAsync() As Threading.Tasks.Task
            _cameraProfileReloading = True
            Me.RaisePropertyChanged(NameOf(CameraProfileCountText))
            Try
                Await CameraProfileLibrary.ReloadAsync()
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.ReloadCameraProfiles", ex)
            Finally
                _cameraProfileReloading = False
                Me.RaisePropertyChanged(NameOf(CameraProfileCountText))
            End Try
        End Function

        ''' <summary>Meldet sich einmal fuer das Ende des Einlesens an. Schwach gehalten.</summary>
        Private Sub HookCameraProfileLibrary()
            If _cameraProfileLibraryHooked Then Return
            _cameraProfileLibraryHooked = True
            Dim weakSelf As New WeakReference(Of SettingsViewModel)(Me)
            Dim handler As EventHandler = Nothing
            handler = Sub(sender, e)
                          Dim alive As SettingsViewModel = Nothing
                          If Not weakSelf.TryGetTarget(alive) Then
                              RemoveHandler CameraProfileLibrary.Changed, handler
                              Return
                          End If
                          Try
                              Avalonia.Threading.Dispatcher.UIThread.Post(Sub() alive.RaisePropertyChanged(NameOf(CameraProfileCountText)))
                          Catch ex As Exception
                              DiagnosticLogService.LogException("Settings.CameraProfilesChanged", ex)
                          End Try
                      End Sub
            AddHandler CameraProfileLibrary.Changed, handler
        End Sub

    End Class

End Namespace
