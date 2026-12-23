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
    ''' DAS PROFIL: Pfad, Name und Fingerabdruck gehen wie bei einer eigenen Wahl ins Rezept, und die
    ''' Entwicklung loest sie auf. Fehlt das Profil inzwischen (oder hat es sich geaendert), gilt die
    ''' Vorgabe fuer den Startzustand nicht (<see cref="UsableForFile"/>): das Bild entwickelt wie
    ''' ohne Vorgabe, im Standard mit der Kalibrierung je Modell.
    '''
    ''' ZWEI FRAGEN, ZWEI WEGE: der Startzustand des unbearbeiteten Bildes
    ''' (ImageAdjustments.ForUneditedRaw, Zuruecksetzen aller Bearbeitungen) traegt die Vorgabe; der
    ''' Startwert der Kalibrierung fuer ein gegebenes Profil (Zuruecksetzen der Kalibrierung,
    ''' Profilwechsel, Filterklick, Einfuegen) und der Vergleich aelterer Beistelldateien ohne
    ''' Vermerk "bearbeitet" nicht (ForUneditedRaw mit withCameraProfileDefault False). Wer
    ''' ausdruecklich Standard waehlt, bekommt die Kalibrierung je Modell wie ohne Vorgabe.
    '''
    ''' DIE KAMERA einer Datei wird gemerkt (CameraFactsOf): ohne gespeicherte Vorgabe wird gar
    ''' nicht nachgesehen, mit einer nur einmal je Datei und Schreibzeit.</summary>
    Public NotInheritable Class CameraProfileDefaults

        Private Sub New()
        End Sub

        ''' <summary>Was von der Kamera einer Datei gebraucht wird: ihre Schluessel und der
        ''' Anzeigename. Gemerkt nach Pfad, Laenge und Schreibzeit (<see cref="CameraFactsOf"/>).</summary>
        Private NotInheritable Class CameraFacts
            Public Length As Long
            Public WriteTimeUtc As DateTime
            Public Keys As List(Of String)
            Public Name As String = ""
        End Class

        ''' <summary>Die gemerkten Kameras, hoechstens <see cref="CameraFactsLimit"/>; voll, beginnt
        ''' der Merker von vorn.</summary>
        Private Shared ReadOnly _cameraFacts As New System.Collections.Concurrent.ConcurrentDictionary(Of String, CameraFacts)(StringComparer.Ordinal)
        Private Const CameraFactsLimit As Integer = 4096

        ''' <summary>Die Kamera einer Datei aus LibRaws Kopfdaten, GEMERKT: ForUneditedRaw fragt bei
        ''' jeder RAW ohne Rezept danach (Betrachter, Galerie, Editor, Lesen der Beistelldateien),
        ''' sobald irgendeine Vorgabe gespeichert ist, und das Oeffnen mit LibRaw laeuft unter dessen
        ''' Schloss. Die Kamera einer Datei aendert sich nicht, solange Laenge und Schreibzeit
        ''' bleiben; nur das prueft ein Aufruf nach dem ersten. Nothing, wenn die Datei fehlt oder
        ''' keine Kamera nennt.</summary>
        Private Shared Function CameraFactsOf(path As String) As CameraFacts
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Dim info As IO.FileInfo
            Try
                info = New IO.FileInfo(path)
                If Not info.Exists Then Return Nothing
            Catch
                Return Nothing
            End Try
            Dim known As CameraFacts = Nothing
            If _cameraFacts.TryGetValue(path, known) AndAlso known.Length = info.Length AndAlso
               known.WriteTimeUtc = info.LastWriteTimeUtc Then
                Return If(known.Keys.Count = 0, Nothing, known)
            End If
            Dim fresh As New CameraFacts With {.Length = info.Length, .WriteTimeUtc = info.LastWriteTimeUtc, .Keys = New List(Of String)()}
            Dim meta = RawDecodeService.ReadFileMetadata(path)
            If meta IsNot Nothing Then
                fresh.Keys = CameraProfileLibrary.CameraKeysFor(meta.Make, meta.Model, meta.NormalizedMake, meta.NormalizedModel)
                Dim make = If(String.IsNullOrWhiteSpace(meta.NormalizedModel), meta.Make, meta.NormalizedMake)
                Dim model = If(String.IsNullOrWhiteSpace(meta.NormalizedModel), meta.Model, meta.NormalizedModel)
                fresh.Name = (If(make, "").Trim() & " " & If(model, "").Trim()).Trim()
            End If
            If _cameraFacts.Count >= CameraFactsLimit Then _cameraFacts.Clear()
            _cameraFacts(path) = fresh
            Return If(fresh.Keys.Count = 0, Nothing, fresh)
        End Function

        ''' <summary>Nur fuer den Pruefstand: wie viele Kameras gemerkt sind.</summary>
        Friend Shared ReadOnly Property CachedCameraCount As Integer
            Get
                Return _cameraFacts.Count
            End Get
        End Property

        ''' <summary>Schluessel und Anzeigename der Kamera einer Datei, oder Nothing, wenn sie keine
        ''' Kamera nennt. Liest beim ersten Mal die Kopfdaten der Datei, gehoert nicht auf den
        ''' Anzeigefaden.</summary>
        Public Shared Function CameraOf(path As String) As (Key As String, Name As String)?
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Try
                Dim facts = CameraFactsOf(path)
                If facts Is Nothing Then Return Nothing
                Return (facts.Keys(0), facts.Name)
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.CameraOf", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Die Vorgabe fuer die Kamera einer Datei, oder Nothing. Fragt nach der Kamera nur,
        ''' wenn ueberhaupt eine Vorgabe gespeichert ist, und dann aus dem Merker
        ''' (<see cref="CameraFactsOf"/>).</summary>
        Public Shared Function ForFile(path As String, Optional settings As AppSettings = Nothing) As CameraProfileDefault
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Dim defaults = If(settings, AppSettingsService.Load()).CameraProfileDefaults
            If defaults Is Nothing OrElse defaults.Count = 0 Then Return Nothing
            Try
                Dim facts = CameraFactsOf(path)
                If facts Is Nothing Then Return Nothing
                For Each key In facts.Keys
                    Dim found As CameraProfileDefault = Nothing
                    If defaults.TryGetValue(key, found) AndAlso found IsNot Nothing AndAlso
                       Not String.IsNullOrWhiteSpace(found.Profile) Then Return found
                Next
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.ForFile", ex)
            End Try
            Return Nothing
        End Function

        ''' <summary>Die Vorgabe fuer die Kamera einer Datei, aber nur, wenn ihr Profil sich noch
        ''' aufloesen laesst (CameraProfileLibrary.Resolve, wie bei der Entwicklung). Fehlt es oder
        ''' hat es sich geaendert, Nothing: dann startet das Bild wie ohne Vorgabe, im Standard MIT
        ''' der Kalibrierung je Modell. Truege das Rezept die Vorgabe trotzdem, entwickelte es im
        ''' Standard OHNE Kalibrierung, also anders als ein Bild ohne Vorgabe. Der Hinweis im Editor
        ''' nennt die Vorgabe weiter (<see cref="ForFile"/>).</summary>
        Public Shared Function UsableForFile(path As String, Optional settings As AppSettings = Nothing) As CameraProfileDefault
            Dim found = ForFile(path, settings)
            If found Is Nothing Then Return Nothing
            Try
                If CameraProfileLibrary.Resolve(found.Profile, found.Digest, found.ProfileName) Is Nothing Then Return Nothing
            Catch ex As Exception
                DiagnosticLogService.LogException("CameraProfileDefaults.UsableForFile", ex)
                Return Nothing
            End Try
            Return found
        End Function

        ''' <summary>Legt das Profil der Vorgabe auf ein Rezept: dieselben Felder wie eine Wahl im
        ''' Editor.</summary>
        Friend Shared Sub ApplyTo(values As ImageAdjustments, chosen As CameraProfileDefault)
            If values Is Nothing OrElse chosen Is Nothing Then Return
            values.CameraProfile = chosen.Profile
            values.CameraProfileName = If(chosen.ProfileName, "")
            values.CameraProfileDigest = If(chosen.Digest, "")
            values.CameraProfileToneCurve = chosen.ToneCurve
        End Sub

        ''' <summary>Speichert <paramref name="entry"/> als Vorgabe fuer die Kamera der Datei
        ''' <paramref name="path"/>. Ersetzt eine vorhandene fuer dieselbe Kamera, auch unter einem
        ''' anderen ihrer Schluessel; alle anderen Einstellungen bleiben, wie sie in der Datei stehen.
        ''' <paramref name="toneCurve"/>: neue Bearbeitungen beginnen auch mit der Tonkurve des Profils,
        ''' sofern es eine traegt. True, wenn gespeichert.</summary>
        Public Shared Function SetDefaultFor(path As String, entry As CameraProfileEntry, Optional toneCurve As Boolean = False) As Boolean
            If String.IsNullOrWhiteSpace(path) OrElse entry Is Nothing OrElse String.IsNullOrWhiteSpace(entry.RelativePath) Then Return False
            Try
                Dim facts = CameraFactsOf(path)
                If facts Is Nothing Then Return False
                Dim keys = facts.Keys
                Dim value As New CameraProfileDefault With {
                    .CameraName = facts.Name, .Profile = entry.RelativePath,
                    .ProfileName = If(entry.ProfileName, ""), .Digest = If(CameraProfileLibrary.DigestFor(entry), ""),
                    .ToneCurve = toneCurve AndAlso entry.HasToneCurve}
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
                Dim facts = CameraFactsOf(path)
                If facts Is Nothing Then Return
                Dim keys = facts.Keys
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
