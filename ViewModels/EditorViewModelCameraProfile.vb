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
        ''' <summary>Das Profil, das eine DNG selbst traegt (CameraProfileLibrary.FileProfileKey).</summary>
        Public Property IsFileProfile As Boolean
        Public Property FileProfileName As String = ""
        Public Property FileProfileDigest As String = ""
        ''' <summary>Traegt das Profil eine eigene Tonkurve? Dann bietet der Editor den Schalter an.</summary>
        Public Property HasToneCurve As Boolean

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
        Private _cameraProfileXmpDigest As String = ""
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
                Dim newPath = If(value.IsFileProfile, CameraProfileLibrary.FileProfileKey, If(value.Entry Is Nothing, "", value.Entry.RelativePath))
                ' Nichts zu tun nur bei gleichem Pfad UND gleichem Inhalt: zwei Suchordner koennen
                ' denselben relativen Pfad tragen, dann unterscheidet erst der Fingerabdruck.
                Dim newDigest = If(value.IsFileProfile, value.FileProfileDigest,
                                   If(value.Entry Is Nothing, "", CameraProfileLibrary.DigestFor(value.Entry)))
                If String.Equals(newPath, _cameraProfile, StringComparison.Ordinal) AndAlso
                   String.Equals(newDigest, _cameraProfileDigest, StringComparison.OrdinalIgnoreCase) AndAlso
                   Not _cameraProfileMissing Then Return
                CaptureUndoState(NameOf(SelectedCameraProfileOption))
                Dim calibrationBefore = CalibrationStartValues()
                If value.Entry Is Nothing AndAlso Not value.IsFileProfile Then
                    ClearCameraProfileFields()
                ElseIf value.IsFileProfile Then
                    _cameraProfile = CameraProfileLibrary.FileProfileKey
                    _cameraProfileName = value.FileProfileName
                    _cameraProfileDigest = value.FileProfileDigest
                    _cameraProfileToneCurve = False
                Else
                    _cameraProfile = value.Entry.RelativePath
                    _cameraProfileName = value.Entry.ProfileName
                    _cameraProfileDigest = CameraProfileLibrary.DigestFor(value.Entry)
                    ' Die Vorgabe der Kamera bringt ihren Schalter mit, jedes andere Profil beginnt ohne.
                    _cameraProfileToneCurve = CameraProfileIsDefault AndAlso _cameraProfileDefault.ToneCurve
                End If
                _cameraProfileMissing = False
                ' Der Fingerabdruck des Referenzprogramms gilt nur fuer das Profil, mit dem er gelesen wurde.
                _cameraProfileXmpDigest = ""
                ' Die Startwerte der Kalibrierung folgen dem Profil; was auf ihnen stand, geht mit.
                MoveCalibrationStart(calibrationBefore)
                ' Das Aufnahmeweiss aus den Matrizen, mit denen jetzt entwickelt wird.
                UpdateWhiteBalanceAnchorForProfile()
                Me.RaisePropertyChanged(NameOf(CameraProfileToneCurveAvailable))
                Me.RaisePropertyChanged(NameOf(CameraProfileToneCurveEnabled))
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
            _cameraProfileXmpDigest = If(adj.CameraProfileXmpDigest, "")
            ' Wirkt die Fassung seiner Tabellen im Rezept, gilt dessen; sonst bleibt die der Sitzung.
            Dim tableOrder = adj.EffectiveProfileTableOrder()
            If tableOrder.HasValue Then _profileTableOrderVersion = tableOrder.Value
            RefreshCameraProfileOptions()
        End Sub

        ''' <summary>Zurueck auf Standard, ohne Schritt und ohne Neuaufbau.</summary>
        Private Sub ClearCameraProfileFields()
            _cameraProfile = ""
            _cameraProfileName = ""
            _cameraProfileDigest = ""
            _cameraProfileToneCurve = False
            _cameraProfileXmpDigest = ""
            _cameraProfileMissing = False
        End Sub

        ''' <summary>Das Kameraprofil eines Looks (XMP-Preset) auf dieses Bild, wie beim Einfuegen; ein
        ''' Look, der nichts ueber das Profil sagt, laesst es stehen.</summary>
        Private Sub ApplyCameraProfileFromLook(look As ImageAdjustments)
            If look Is Nothing OrElse Not look.CameraProfileKnown Then Return
            Dim target = GetCurrentAdjustments()
            Dim result = target.ApplyTransferredCameraProfileFrom(look, RenderSourcePath)
            If result = ImageAdjustments.CameraProfileTransfer.None Then Return
            ApplyAdjustments(target, scheduleRender:=False)
            NoteCameraProfileTransfer(result, look)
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
            Me.RaisePropertyChanged(NameOf(CameraProfileToneCurveAvailable))
            Me.RaisePropertyChanged(NameOf(CameraProfileToneCurveEnabled))
            Me.RaisePropertyChanged(NameOf(CameraProfileDefaultAvailable))
            Me.RaisePropertyChanged(NameOf(CameraProfileIsDefault))
            Me.RaisePropertyChanged(NameOf(CameraProfileDefaultLabel))
            Me.RaisePropertyChanged(NameOf(CameraProfileDefaultHint))
            Me.RaisePropertyChanged(NameOf(HasCameraProfileDefaultHint))
        End Sub

        ' ---------------------------------------------------------------- Vorgabe je Kamera

        ''' Der Name der Kamera des Bildes und ihre gespeicherte Vorgabe (CameraProfileDefaults),
        ''' beide aus RefreshCameraProfileOptions.
        Private _cameraProfileCameraName As String = ""
        Private _cameraProfileDefault As CameraProfileDefault
        ''' Das Speichern der Vorgabe, eins nach dem anderen: schnelles Umlegen des Schalters endet
        ''' sonst womoeglich mit dem vorletzten Stand.
        Private _cameraProfileDefaultSave As Task = Task.CompletedTask

        ''' <summary>Ist der gewaehlte Eintrag ein Profil aus dem Profilordner? Nur das laesst sich
        ''' als Vorgabe speichern.</summary>
        Private ReadOnly Property SelectedFolderProfile As CameraProfileEntry
            Get
                Dim selected = _selectedCameraProfileOption
                If selected Is Nothing OrElse selected.IsMissing OrElse selected.IsFileProfile Then Return Nothing
                Return selected.Entry
            End Get
        End Property

        ''' <summary>Der Schalter "Als Vorgabe fuer ..." steht da, wenn ein Profil aus dem Ordner
        ''' gewaehlt ist und die Kamera einen Namen hat.</summary>
        Public ReadOnly Property CameraProfileDefaultAvailable As Boolean
            Get
                Return CameraProfileAvailable AndAlso _cameraProfileCameraName.Length > 0 AndAlso SelectedFolderProfile IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property CameraProfileDefaultLabel As String
            Get
                Return String.Format(LocalizationService.T("Als Vorgabe für {0}"), _cameraProfileCameraName)
            End Get
        End Property

        ''' <summary>Ist das gewaehlte Profil die Vorgabe dieser Kamera? Setzen speichert es als
        ''' Vorgabe oder entfernt die Vorgabe. Das Bild selbst aendert sich dabei nicht: die Vorgabe
        ''' gilt nur fuer RAWs dieser Kamera ohne gespeicherte Bearbeitung.</summary>
        Public Property CameraProfileIsDefault As Boolean
            Get
                Dim entry = SelectedFolderProfile
                If entry Is Nothing OrElse _cameraProfileDefault Is Nothing Then Return False
                Return String.Equals(_cameraProfileDefault.Profile, entry.RelativePath, StringComparison.Ordinal) AndAlso
                       (String.IsNullOrEmpty(_cameraProfileDefault.Digest) OrElse
                        String.Equals(_cameraProfileDefault.Digest, CameraProfileLibrary.DigestFor(entry), StringComparison.OrdinalIgnoreCase))
            End Get
            Set(value As Boolean)
                If value = CameraProfileIsDefault Then Return
                Dim entry = SelectedFolderProfile
                If value AndAlso entry Is Nothing Then Return
                StoreCameraProfileDefault(If(value, entry, Nothing))
            End Set
        End Property

        ''' <summary>Speichert <paramref name="entry"/> samt dem Schalter der Tonkurve als Vorgabe der
        ''' Kamera dieses Bildes, Nothing entfernt sie. Im Hintergrund, in der Reihenfolge der
        ''' Aufrufe.</summary>
        Private Sub StoreCameraProfileDefault(entry As CameraProfileEntry)
            Dim path = RenderSourcePath
            Dim toneCurve = _cameraProfileToneCurve
            _cameraProfileDefaultSave = _cameraProfileDefaultSave.ContinueWith(
                Sub(previous)
                    Try
                        If entry IsNot Nothing Then
                            CameraProfileDefaults.SetDefaultFor(path, entry, toneCurve)
                        Else
                            CameraProfileDefaults.RemoveDefaultFor(path)
                        End If
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Editor.CameraProfileDefault", ex)
                    End Try
                    Avalonia.Threading.Dispatcher.UIThread.Post(Sub() RefreshCameraProfileOptions())
                End Sub, TaskScheduler.Default)
        End Sub

        ''' <summary>Steht fuer die Kamera eine andere Vorgabe als das gewaehlte Profil, nennt der
        ''' Hinweis sie; sonst leer.</summary>
        Public ReadOnly Property CameraProfileDefaultHint As String
            Get
                If Not HasCameraProfileDefaultHint Then Return ""
                Dim name = If(String.IsNullOrWhiteSpace(_cameraProfileDefault.ProfileName), _cameraProfileDefault.Profile, _cameraProfileDefault.ProfileName)
                Return String.Format(LocalizationService.T("Vorgabe für diese Kamera: {0}"), name)
            End Get
        End Property

        Public ReadOnly Property HasCameraProfileDefaultHint As Boolean
            Get
                Return CameraProfileAvailable AndAlso _cameraProfileDefault IsNot Nothing AndAlso Not CameraProfileIsDefault
            End Get
        End Property

        ''' <summary>Baut die Auswahl fuer das aktuelle Bild neu: die Kameranamen, die Profile und
        ''' das Profil einer DNG im Hintergrund (liest Kopfdaten und den Profilordner), die Liste auf
        ''' dem Anzeigefaden. Ein spaeterer Aufruf ueberholt einen laufenden.</summary>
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
                    Dim fileProfile As DcpProfile = Nothing
                    Dim cameraName As String = ""
                    Dim cameraDefault As CameraProfileDefault = Nothing
                    Try
                        If Not String.IsNullOrEmpty(path) AndAlso RawPreviewService.IsSupportedRaw(path) AndAlso
                           Not RawDecodeService.IsLinearLightSource(path) Then
                            profiles = CameraProfileLibrary.ProfilesFor(CameraProfileLibrary.CameraKeysForFile(path))
                            fileProfile = RawDecodeService.FileCameraProfile(path)
                            Dim camera = CameraProfileDefaults.CameraOf(path)
                            If camera.HasValue Then cameraName = camera.Value.Name
                            cameraDefault = CameraProfileDefaults.ForFile(path)
                        End If
                        If CameraProfileLibrary.IsNameProfileKey(profilePath) Then
                            resolved = CameraProfileLibrary.ResolveByName(name, path)
                        ElseIf profilePath.Length > 0 AndAlso Not CameraProfileLibrary.IsFileProfileKey(profilePath) Then
                            resolved = CameraProfileLibrary.Resolve(profilePath, digest, name)
                        End If
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Editor.CameraProfile", ex)
                    End Try
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        Sub()
                            If token <> Threading.Interlocked.Read(_cameraProfileRefreshToken) Then Return
                            _cameraProfileCameraName = cameraName
                            _cameraProfileDefault = cameraDefault
                            FillCameraProfileOptions(If(profiles, New List(Of CameraProfileEntry)()), resolved, fileProfile, profilePath)
                        End Sub)
                End Sub)
        End Sub

        Private Sub FillCameraProfileOptions(profiles As List(Of CameraProfileEntry), resolved As CameraProfileEntry,
                                             fileProfile As DcpProfile, profilePath As String)
            _suppressCameraProfileSelection = True
            Try
                _cameraProfileOptions.Clear()
                Dim standard As New CameraProfileOption With {.Label = LocalizationService.T("Standard"), .IsStandard = True}
                _cameraProfileOptions.Add(standard)
                Dim selected = standard
                Dim fileOption As CameraProfileOption = Nothing
                If fileProfile IsNot Nothing Then
                    fileOption = New CameraProfileOption With {
                        .Label = If(String.IsNullOrWhiteSpace(fileProfile.ProfileName), LocalizationService.T("Profil der Datei"),
                                    String.Format(LocalizationService.T("Profil der Datei ({0})"), fileProfile.ProfileName)),
                        .IsFileProfile = True, .FileProfileName = fileProfile.ProfileName, .FileProfileDigest = fileProfile.Digest,
                        .HasToneCurve = fileProfile.HasToneCurve}
                    _cameraProfileOptions.Add(fileOption)
                End If
                For Each entry In profiles
                    Dim item As New CameraProfileOption With {.Label = entry.DisplayName, .Entry = entry, .HasToneCurve = entry.HasToneCurve}
                    _cameraProfileOptions.Add(item)
                    If resolved IsNot Nothing AndAlso entry Is resolved Then selected = item
                Next
                _cameraProfileMissing = False
                If String.Equals(profilePath, _cameraProfile, StringComparison.Ordinal) AndAlso _cameraProfile.Length > 0 Then
                    Dim isFile = CameraProfileLibrary.IsFileProfileKey(_cameraProfile)
                    If isFile AndAlso fileOption IsNot Nothing AndAlso
                       (_cameraProfileDigest.Length = 0 OrElse String.Equals(_cameraProfileDigest, fileOption.FileProfileDigest, StringComparison.OrdinalIgnoreCase)) Then
                        selected = fileOption
                    ElseIf resolved Is Nothing AndAlso CameraProfileLibrary.IsNameProfileKey(_cameraProfile) AndAlso
                           CameraProfileLibrary.IsDefaultReferenceName(_cameraProfileName) Then
                        ' Ein Name, der fuer den Standard steht, ohne Profil im Ordner: Standard, ohne Hinweis.
                        selected = standard
                    ElseIf isFile OrElse resolved Is Nothing Then
                        _cameraProfileMissing = True
                        Dim missing As New CameraProfileOption With {
                            .Label = String.Format(LocalizationService.T("{0} (fehlt)"), If(_cameraProfileName.Length > 0, _cameraProfileName, _cameraProfile)),
                            .IsMissing = True}
                        _cameraProfileOptions.Add(missing)
                        selected = missing
                    ElseIf Not _cameraProfileOptions.Any(Function(o) o.Entry Is resolved) Then
                        ' Gespeichert, aber nicht unter dieser Kamera eingeordnet (anderer Name im
                        ' Profil): trotzdem waehlbar und gewaehlt.
                        Dim own As New CameraProfileOption With {.Label = resolved.DisplayName, .Entry = resolved, .HasToneCurve = resolved.HasToneCurve}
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

        ''' <summary>Traegt das gewaehlte Profil eine eigene Tonkurve? Nur dann steht der Schalter da.</summary>
        Public ReadOnly Property CameraProfileToneCurveAvailable As Boolean
            Get
                Return CameraProfileAvailable AndAlso _selectedCameraProfileOption IsNot Nothing AndAlso
                       Not _selectedCameraProfileOption.IsMissing AndAlso _selectedCameraProfileOption.HasToneCurve
            End Get
        End Property

        ''' <summary>Die Tonkurve des Profils statt der eigenen (ImageAdjustments.CameraProfileToneCurve),
        ''' ab Werk aus. Sitzt im Decode wie das Profil. Ist das Profil die Vorgabe der Kamera, merkt
        ''' sie sich den Schalter: neue Bearbeitungen beginnen dann mit ihm.</summary>
        Public Property CameraProfileToneCurveEnabled As Boolean
            Get
                Return _cameraProfileToneCurve
            End Get
            Set(value As Boolean)
                If _cameraProfileToneCurve = value Then Return
                CaptureUndoState(NameOf(CameraProfileToneCurveEnabled))
                _cameraProfileToneCurve = value
                Me.RaisePropertyChanged(NameOf(CameraProfileToneCurveEnabled))
                If CameraProfileIsDefault Then StoreCameraProfileDefault(SelectedFolderProfile)
                RaiseResetButtonStateChanged()
                RebuildWorkingImageForLens()
            End Set
        End Property

        ''' <summary>Setzt die sieben Regler der Kalibrierung eines Rezepts auf 0.</summary>
        Friend Shared Sub ClearCalibration(adj As ImageAdjustments)
            If adj Is Nothing Then Return
            adj.CalibrationRedHue = 0 : adj.CalibrationRedSaturation = 0
            adj.CalibrationGreenHue = 0 : adj.CalibrationGreenSaturation = 0
            adj.CalibrationBlueHue = 0 : adj.CalibrationBlueSaturation = 0
            adj.CalibrationShadowTint = 0
        End Sub

        ''' <summary>Nach einem Wechsel des Profils: jeder Regler der Kalibrierung, der auf dem alten
        ''' Startwert stand, geht auf den neuen (mit Profil 0, ohne die Kalibrierung je Modell). Was
        ''' von Hand verstellt war, bleibt.</summary>
        Private Sub MoveCalibrationStart(before As ImageAdjustments)
            Dim after = CalibrationStartValues()
            Dim Move = Function(current As Double, oldStart As Single, newStart As Single) As Double
                           Return If(Math.Abs(current - oldStart) < 0.0001, CDbl(newStart), current)
                       End Function
            _calibrationRedHue = Move(_calibrationRedHue, before.CalibrationRedHue, after.CalibrationRedHue)
            _calibrationRedSaturation = Move(_calibrationRedSaturation, before.CalibrationRedSaturation, after.CalibrationRedSaturation)
            _calibrationGreenHue = Move(_calibrationGreenHue, before.CalibrationGreenHue, after.CalibrationGreenHue)
            _calibrationGreenSaturation = Move(_calibrationGreenSaturation, before.CalibrationGreenSaturation, after.CalibrationGreenSaturation)
            _calibrationBlueHue = Move(_calibrationBlueHue, before.CalibrationBlueHue, after.CalibrationBlueHue)
            _calibrationBlueSaturation = Move(_calibrationBlueSaturation, before.CalibrationBlueSaturation, after.CalibrationBlueSaturation)
            _calibrationShadowTint = Move(_calibrationShadowTint, before.CalibrationShadowTint, after.CalibrationShadowTint)
            For Each n In {NameOf(CalibrationRedHue), NameOf(CalibrationRedSaturation), NameOf(CalibrationGreenHue),
                           NameOf(CalibrationGreenSaturation), NameOf(CalibrationBlueHue), NameOf(CalibrationBlueSaturation),
                           NameOf(CalibrationShadowTint)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        ''' <summary>Setzt das Aufnahmeweiss (Anker des Weissabgleichs) auf das, das die Matrizen
        ''' liefern, mit denen jetzt entwickelt wird: die des Profils oder ohne Profil die der eigenen
        ''' Tabelle. Nur wenn es einen Anker gibt; ein Kelvinwert von Hand bleibt das behauptete Licht.</summary>
        Private Sub UpdateWhiteBalanceAnchorForProfile()
            If Not (_whiteBalanceAnchorX > 0.0 AndAlso _whiteBalanceAnchorY > 0.0) Then Return
            Dim white = RawDecodeService.CameraProfileAnchorFor(RenderSourcePath, LensChoiceFromFields())
            If white Is Nothing Then Return
            _whiteBalanceAnchorX = white(0)
            _whiteBalanceAnchorY = white(1)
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
