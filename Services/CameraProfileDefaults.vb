Imports System
Imports System.Collections.Generic
Imports System.Linq

Namespace Services

    ''' <summary>KAMERAPROFIL ALS VORGABE JE KAMERAMODELL: ein Profil aus dem Profilordner, mit dem
    ''' jede RAW dieses Modells ohne gespeicherte Bearbeitung beginnt (ImageAdjustments.ForUneditedRaw).
    ''' Gesetzt und entfernt im Editor unter der Profilwahl (EditorViewModelCameraProfile.vb),
    ''' gespeichert in AppSettings.CameraProfileDefaults.
    '''
    ''' NUR DER STARTZUSTAND: ein Rezept traegt sein Profil (oder Standard) selbst und bleibt, wie es
    ''' ist, auch wenn die Vorgabe sich aendert oder wegfaellt. Ohne Vorgabe rechnet alles wie
    ''' vorher.
    '''
    ''' DER SCHLUESSEL ist der gefaltete Name aus LibRaws vereinheitlichter Marke und Modell (der
    ''' erste Schluessel von CameraProfileLibrary.CameraKeysForFile). Beim Nachschlagen zaehlt jeder
    ''' Schluessel der Datei, auch die anderen Verkaufsnamen desselben Gehaeuses.
    '''
    ''' DAS PROFIL wird beim Nachschlagen nicht aufgeloest: Pfad, Name und Fingerabdruck gehen wie
    ''' bei einer eigenen Wahl ins Rezept, und die Entwicklung loest sie auf. Fehlt das Profil
    ''' inzwischen, entwickelt das Bild im Standard, und der Editor zeigt den Hinweis.</summary>
    Public NotInheritable Class CameraProfileDefaults

        Private Sub New()
        End Sub

        ''' <summary>Schluessel und Anzeigename der Kamera einer Datei, oder Nothing, wenn sie keine
        ''' Kamera nennt. Liest die Kopfdaten der Datei, gehoert nicht auf den Anzeigefaden.</summary>
        Public Shared Function CameraOf(path As String) As (Key As String, Name As String)?
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Try
                Dim meta = RawDecodeService.ReadFileMetadata(path)
                If meta Is Nothing Then Return Nothing
                Dim keys = CameraProfileLibrary.CameraKeysFor(meta.Make, meta.Model, meta.NormalizedMake, meta.NormalizedModel)
                If keys.Count = 0 Then Return Nothing
                Dim make = If(String.IsNullOrWhiteSpace(meta.NormalizedModel), meta.Make, meta.NormalizedMake)
                Dim model = If(String.IsNullOrWhiteSpace(meta.NormalizedModel), meta.Model, meta.NormalizedModel)
                Dim name = (If(make, "").Trim() & " " & If(model, "").Trim()).Trim()
                Return (keys(0), name)
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.CameraOf", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Vorgabe fuer die Kamera einer Datei, oder Nothing. Liest die Kopfdaten nur,
        ''' wenn ueberhaupt eine Vorgabe gespeichert ist.</summary>
        Public Shared Function ForFile(path As String, Optional settings As AppSettings = Nothing) As CameraProfileDefault
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Dim defaults = If(settings, AppSettingsService.Load()).CameraProfileDefaults
            If defaults Is Nothing OrElse defaults.Count = 0 Then Return Nothing
            Try
                Dim meta = RawDecodeService.ReadFileMetadata(path)
                If meta Is Nothing Then Return Nothing
                For Each key In CameraProfileLibrary.CameraKeysFor(meta.Make, meta.Model, meta.NormalizedMake, meta.NormalizedModel)
                    Dim found As CameraProfileDefault = Nothing
                    If defaults.TryGetValue(key, found) AndAlso found IsNot Nothing AndAlso
                       Not String.IsNullOrWhiteSpace(found.Profile) Then Return found
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.ForFile", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Legt das Profil der Vorgabe auf ein Rezept: dieselben Felder wie eine Wahl im
        ''' Editor.</summary>
        Friend Shared Sub ApplyTo(values As ImageAdjustments, chosen As CameraProfileDefault)
            If values Is Nothing OrElse chosen Is Nothing Then Return
            values.CameraProfile = chosen.Profile
            values.CameraProfileName = If(chosen.ProfileName, "")
            values.CameraProfileDigest = If(chosen.Digest, "")
        End Sub

        ''' <summary>Speichert <paramref name="entry"/> als Vorgabe fuer die Kamera der Datei
        ''' <paramref name="path"/>. Ersetzt eine vorhandene fuer dieselbe Kamera, auch unter einem
        ''' anderen ihrer Schluessel; alle anderen Einstellungen bleiben, wie sie in der Datei stehen.
        ''' True, wenn gespeichert.</summary>
        Public Shared Function SetDefaultFor(path As String, entry As CameraProfileEntry) As Boolean
            If String.IsNullOrWhiteSpace(path) OrElse entry Is Nothing OrElse String.IsNullOrWhiteSpace(entry.RelativePath) Then Return False
            Try
                Dim meta = RawDecodeService.ReadFileMetadata(path)
                If meta Is Nothing Then Return False
                Dim keys = CameraProfileLibrary.CameraKeysFor(meta.Make, meta.Model, meta.NormalizedMake, meta.NormalizedModel)
                Dim camera = CameraOf(path)
                If keys.Count = 0 OrElse Not camera.HasValue Then Return False
                Dim value As New CameraProfileDefault With {
                    .CameraName = camera.Value.Name, .Profile = entry.RelativePath,
                    .ProfileName = If(entry.ProfileName, ""), .Digest = If(CameraProfileLibrary.DigestFor(entry), "")}
                AppSettingsService.Update(
                    Sub(s)
                        If s.CameraProfileDefaults Is Nothing Then s.CameraProfileDefaults = New Dictionary(Of String, CameraProfileDefault)(StringComparer.Ordinal)
                        For Each key In keys
                            s.CameraProfileDefaults.Remove(key)
                        Next
                        s.CameraProfileDefaults(keys(0)) = value
                    End Sub)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.SetDefaultFor", ex)
                Return False
            End Try
        End Function

        ''' <summary>Entfernt die Vorgabe der Kamera der Datei <paramref name="path"/>, unter jedem
        ''' ihrer Schluessel (auch unter einem anderen Verkaufsnamen gespeichert).</summary>
        Public Shared Sub RemoveDefaultFor(path As String)
            If String.IsNullOrWhiteSpace(path) Then Return
            Try
                Dim meta = RawDecodeService.ReadFileMetadata(path)
                If meta Is Nothing Then Return
                Dim keys = CameraProfileLibrary.CameraKeysFor(meta.Make, meta.Model, meta.NormalizedMake, meta.NormalizedModel)
                Dim stored = AppSettingsService.Load().CameraProfileDefaults
                If stored Is Nothing OrElse Not keys.Any(Function(k) stored.ContainsKey(k)) Then Return
                AppSettingsService.Update(
                    Sub(s)
                        If s.CameraProfileDefaults Is Nothing Then Return
                        For Each key In keys
                            s.CameraProfileDefaults.Remove(key)
                        Next
                    End Sub)
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.RemoveDefaultFor", ex)
            End Try
        End Sub

    End Class

End Namespace
