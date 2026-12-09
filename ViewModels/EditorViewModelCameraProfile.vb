Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Ein Eintrag der Auswahl "Profil" in der Gruppe Kalibrierung: Standard, ein Profil
    ''' der Kamera oder das gespeicherte, das fehlt.</summary>
    Public NotInheritable Class CameraProfileOption
        ''' <summary>Was die Auswahl zeigt, schon in der Sprache der Oberflaeche.</summary>
        Public Property Label As String = ""
        ''' <summary>Das Profil, Nothing fuer Standard und fuer ein fehlendes.</summary>
        Public Property Entry As CameraProfileEntry
        Public Property IsStandard As Boolean
        Public Property IsMissing As Boolean

        Public Overrides Function ToString() As String
            Return Label
        End Function
    End Class

    ''' <summary>DAS KAMERAPROFIL IM EDITOR (Plan DCP_PROFILE.md): die Auswahl "Profil" oben in der
    ''' Gruppe Kalibrierung. "Standard" ist die Entwicklung ohne Profil, darunter die Profile dieser
    ''' Kamera aus dem Profilordner (CameraProfileLibrary). Ein gespeichertes Profil, das fehlt oder
    ''' sich geaendert hat, steht als "(fehlt)" in der Liste, darunter ein Hinweis; das Bild entwickelt
    ''' dann im Standard.
    '''
    ''' Das Profil sitzt im Decode wie die Objektivkorrektur: die Wahl baut das Arbeitsbild neu
    ''' (RebuildWorkingImageForLens), aus dem 16-Bit-Zwischenspeicher ohne neuen LibRaw-Lauf.</summary>
    Partial Public Class EditorViewModel

        ''' Das Kameraprofil (ImageAdjustments.CameraProfile und folgende). Im Decode.
        Private _cameraProfile As String = ""
        Private _cameraProfileName As String = ""
        Private _cameraProfileDigest As String = ""
        Private _cameraProfileToneCurve As Boolean
        Private ReadOnly _cameraProfileOptions As New ObservableCollection(Of CameraProfileOption)()
        Private _selectedCameraProfileOption As CameraProfileOption
        Private _suppressCameraProfileSelection As Boolean
        Private _cameraProfileMissing As Boolean
        Private _cameraProfileRefreshToken As Long
        Private _cameraProfileLibraryHooked As Boolean

        ''' <summary>Die Eintraege der Auswahl.</summary>
        Public ReadOnly Property CameraProfileOptions As ObservableCollection(Of CameraProfileOption)
            Get
                Return _cameraProfileOptions
            End Get
        End Property

        ''' <summary>Die Auswahl nur, wenn das Arbeitsbild eine RAW aus LibRaw ist und es fuer die
        ''' Kamera Profile gibt oder eines gespeichert ist.</summary>
        Public ReadOnly Property CameraProfileAvailable As Boolean
            Get
                If Not IsRawDeveloped OrElse RawDecodeService.IsLinearLightSource(RenderSourcePath) Then Return False
                Return _cameraProfileOptions.Count > 1 OrElse _cameraProfile.Length > 0
            End Get
        End Property

        ''' <summary>Der Hinweis unter der Auswahl, wenn das gespeicherte Profil fehlt; sonst leer.</summary>
        Public ReadOnly Property CameraProfileHint As String
            Get
                If Not _cameraProfileMissing Then Return ""
                Return String.Format(LocalizationService.T("Das Kameraprofil {0} fehlt oder wurde geändert. Das Bild wird im Standard entwickelt."),
                                     If(_cameraProfileName.Length > 0, _cameraProfileName, _cameraProfile))
            End Get
        End Property

        Public ReadOnly Property HasCameraProfileHint As Boolean
            Get
                Return _cameraProfileMissing
            End Get
        End Property

        ''' <summary>Der gewaehlte Eintrag. Setzen waehlt das Profil als Bearbeitungsschritt.</summary>
        Public Property SelectedCameraProfileOption As CameraProfileOption
            Get
                Return _selectedCameraProfileOption
            End Get
            Set(value As CameraProfileOption)
                If value Is _selectedCameraProfileOption Then Return
                _selectedCameraProfileOption = value
                Me.RaisePropertyChanged(NameOf(SelectedCameraProfileOption))
                If _suppressCameraProfileSelection OrElse value Is Nothing OrElse value.IsMissing Then Return
                Dim newPath = If(value.Entry Is Nothing, "", value.Entry.RelativePath)
                If String.Equals(newPath, _cameraProfile, StringComparison.Ordinal) AndAlso Not _cameraProfileMissing Then Return
                CaptureUndoState(NameOf(SelectedCameraProfileOption))
                If value.Entry Is Nothing Then
                    ClearCameraProfileFields()
                Else
                    _cameraProfile = value.Entry.RelativePath
                    _cameraProfileName = value.Entry.ProfileName
                    _cameraProfileDigest = CameraProfileLibrary.DigestFor(value.Entry)
                    _cameraProfileToneCurve = False
                End If
                _cameraProfileMissing = False
                RaiseCameraProfileChanged()
                RaiseResetButtonStateChanged()
                RebuildWorkingImageForLens()
                RefreshCameraProfileOptions()
            End Set
        End Property

        ''' <summary>Die Felder aus einem Rezept, wie TakeDecodeFieldsFrom und das Laden eines Stands.</summary>
        Private Sub TakeCameraProfileFrom(adj As ImageAdjustments)
            If adj Is Nothing Then Return
            _cameraProfile = If(adj.CameraProfile, "")
            _cameraProfileName = If(adj.CameraProfileName, "")
            _cameraProfileDigest = If(adj.CameraProfileDigest, "")
            _cameraProfileToneCurve = adj.CameraProfileToneCurve
            RefreshCameraProfileOptions()
        End Sub

        ''' <summary>Zurueck auf Standard, ohne Schritt und ohne Neuaufbau.</summary>
        Private Sub ClearCameraProfileFields()
            _cameraProfile = ""
            _cameraProfileName = ""
            _cameraProfileDigest = ""
            _cameraProfileToneCurve = False
            _cameraProfileMissing = False
        End Sub

        ''' <summary>Nach dem Einfuegen: fehlte fuer diese Kamera ein Profil gleichen Namens, sagt die
        ''' Statuszeile es.</summary>
        Private Sub NoteCameraProfileTransfer(result As ImageAdjustments.CameraProfileTransfer, source As ImageAdjustments)
            If result <> ImageAdjustments.CameraProfileTransfer.Missing Then Return
            StatusText = String.Format(LocalizationService.T("Für diese Kamera gibt es kein Kameraprofil {0}. Das Bild wird im Standard entwickelt."),
                                       If(source?.CameraProfileName, ""))
        End Sub

        Private Sub RaiseCameraProfileChanged()
            Me.RaisePropertyChanged(NameOf(CameraProfileAvailable))
            Me.RaisePropertyChanged(NameOf(CameraProfileHint))
            Me.RaisePropertyChanged(NameOf(HasCameraProfileHint))
        End Sub

        ''' <summary>Baut die Auswahl fuer das aktuelle Bild neu: die Kameranamen und die Profile im
        ''' Hintergrund (liest Kopfdaten und den Profilordner), die Liste auf dem Anzeigefaden. Ein
        ''' spaeterer Aufruf ueberholt einen laufenden.</summary>
        Private Sub RefreshCameraProfileOptions()
            HookCameraProfileLibrary()
            Dim token = Threading.Interlocked.Increment(_cameraProfileRefreshToken)
            Dim path = RenderSourcePath
            Dim profilePath = _cameraProfile
            Dim digest = _cameraProfileDigest
            Dim name = _cameraProfileName
            Task.Run(
                Sub()
                    Dim profiles As List(Of CameraProfileEntry) = Nothing
                    Dim resolved As CameraProfileEntry = Nothing
                    Try
                        If Not String.IsNullOrEmpty(path) AndAlso RawPreviewService.IsSupportedRaw(path) AndAlso
                           Not RawDecodeService.IsLinearLightSource(path) Then
                            profiles = CameraProfileLibrary.ProfilesFor(CameraProfileLibrary.CameraKeysForFile(path))
                        End If
                        If profilePath.Length > 0 Then resolved = CameraProfileLibrary.Resolve(profilePath, digest, name)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Editor.CameraProfile", ex)
                    End Try
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        Sub()
                            If token <> Threading.Interlocked.Read(_cameraProfileRefreshToken) Then Return
                            FillCameraProfileOptions(If(profiles, New List(Of CameraProfileEntry)()), resolved, profilePath)
                        End Sub)
                End Sub)
        End Sub

        Private Sub FillCameraProfileOptions(profiles As List(Of CameraProfileEntry), resolved As CameraProfileEntry, profilePath As String)
            _suppressCameraProfileSelection = True
            Try
                _cameraProfileOptions.Clear()
                Dim standard As New CameraProfileOption With {.Label = LocalizationService.T("Standard"), .IsStandard = True}
                _cameraProfileOptions.Add(standard)
                Dim selected = standard
                For Each entry In profiles
                    Dim item As New CameraProfileOption With {.Label = entry.DisplayName, .Entry = entry}
                    _cameraProfileOptions.Add(item)
                    If resolved IsNot Nothing AndAlso entry Is resolved Then selected = item
                Next
                _cameraProfileMissing = False
                If String.Equals(profilePath, _cameraProfile, StringComparison.Ordinal) AndAlso _cameraProfile.Length > 0 Then
                    If resolved Is Nothing Then
                        _cameraProfileMissing = True
                        Dim missing As New CameraProfileOption With {
                            .Label = String.Format(LocalizationService.T("{0} (fehlt)"), If(_cameraProfileName.Length > 0, _cameraProfileName, _cameraProfile)),
                            .IsMissing = True}
                        _cameraProfileOptions.Add(missing)
                        selected = missing
                    ElseIf Not _cameraProfileOptions.Any(Function(o) o.Entry Is resolved) Then
                        ' Gespeichert, aber nicht unter dieser Kamera eingeordnet (anderer Name im
                        ' Profil): trotzdem waehlbar und gewaehlt.
                        Dim own As New CameraProfileOption With {.Label = resolved.DisplayName, .Entry = resolved}
                        _cameraProfileOptions.Add(own)
                        selected = own
                    End If
                End If
                _selectedCameraProfileOption = selected
                Me.RaisePropertyChanged(NameOf(SelectedCameraProfileOption))
            Finally
                _suppressCameraProfileSelection = False
            End Try
            RaiseCameraProfileChanged()
        End Sub

        ''' <summary>Meldet sich einmal fuer das Ende des Einlesens des Profilordners an, damit die
        ''' Liste nach dem Start und nach "Neu einlesen" nachkommt. Schwach gehalten.</summary>
        Private Sub HookCameraProfileLibrary()
            If _cameraProfileLibraryHooked Then Return
            _cameraProfileLibraryHooked = True
            Dim weakSelf As New WeakReference(Of EditorViewModel)(Me)
            Dim handler As EventHandler = Nothing
            handler = Sub(sender, e)
                          Dim alive As EditorViewModel = Nothing
                          If Not weakSelf.TryGetTarget(alive) Then
                              RemoveHandler CameraProfileLibrary.Changed, handler
                              Return
                          End If
                          Avalonia.Threading.Dispatcher.UIThread.Post(Sub() alive.RefreshCameraProfileOptions())
                      End Sub
            AddHandler CameraProfileLibrary.Changed, handler
        End Sub

    End Class

End Namespace
