Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports MetadataExtractor
Imports MetadataExtractor.Formats.Exif.Makernotes

Namespace Services

    ''' <summary>Welche Reihe die Kamera laut Herstellerteil aufgenommen hat.</summary>
    Public Enum CameraBracketKind
        ''' Keine Angabe oder keine Reihe.
        None = 0
        ''' Fokusreihe (Fokus-Bracketing, Fokusverschiebung).
        Focus = 1
        ''' Belichtungsreihe (AEB).
        Exposure = 2
    End Enum

    ''' <summary>
    ''' Erkennt an der MakerNote, ob eine Aufnahme Teil einer Fokus- oder Belichtungsreihe der Kamera
    ''' ist. Die Galerie bietet damit "Zu Fokusstapel zusammenfuegen" bzw. "Zu HDR zusammenfuegen" an
    ''' der Kachel einer Serie an (Plan ZUSAMMENFUEGEN.md). Die Felder sind aus den Tabellen von ExifTool
    ''' (Canon.pm, Olympus.pm, Panasonic.pm) belegt und an der Ablage geprueft, nicht geraten:
    ''' <list type="bullet">
    ''' <item>Canon CameraSettings (0x0001) Eintrag 50 FocusBracketing, 1 an (EOS R); FocusBracketingInfo
    ''' (0x4053, int32, Eintrag 1) 1 an; ShotInfo (0x0004) Eintrag 16 AutoExposureBracketing, ungleich 0
    ''' an.</item>
    ''' <item>Olympus und OM System CameraSettings DriveMode (0x0600): erster Wert 5 heisst Reihe, der
    ''' dritte traegt die Art als Bits: 0 AE, 5 AE Auto, 6 Fokus.</item>
    ''' <item>Panasonic BurstMode (0x002a): 2 Belichtungsreihe, 3 Fokusreihe.</item>
    ''' </list>
    ''' Fujifilm, Nikon und Sony sagen es nicht lesbar (Fujifilm ohne belegten Wert, Nikon in der
    ''' verschluesselten ShotInfo); dort bleibt es bei der Erkennung an den Belichtungswerten
    ''' (ExposureBracketService) und dem Markieren von Hand.
    ''' </summary>
    Public NotInheritable Class CameraBracketService

        ''' <summary>Canon CameraSettings, Eintrag 50 (FocusBracketing). Die Eintraege liegen in einem
        ''' Block ab einem festen Anfang, ContinuousDrive ist Eintrag 5.</summary>
        Private Const CanonFocusBracketingTag As Integer = CanonMakernoteDirectory.CameraSettings.TagContinuousDriveMode - 5 + 50

        ''' <summary>Canon FocusBracketingInfo.</summary>
        Private Const CanonFocusBracketingInfoTag As Integer = &H4053

        ''' <summary>Panasonic BurstMode: Belichtungsreihe.</summary>
        Private Const PanasonicExposureBracket As Integer = 2

        ''' <summary>Panasonic BurstMode: Fokusreihe.</summary>
        Private Const PanasonicFocusBracket As Integer = 3

        ''' <summary>Olympus DriveMode, erster Wert: Reihe.</summary>
        Private Const OlympusBracketMode As Integer = 5

        ''' <summary>Gelesene Dateien, nach Pfad, Groesse und Aenderungszeit.</summary>
        Private Shared ReadOnly _cache As New ConcurrentDictionary(Of String, CameraBracketKind)(StringComparer.Ordinal)

        Private Sub New()
        End Sub

        ''' <summary>Die Art der Reihe dieser Datei; None, wenn sie sich nicht lesen laesst.</summary>
        Public Shared Function KindOf(path As String) As CameraBracketKind
            If String.IsNullOrEmpty(path) Then Return CameraBracketKind.None
            Dim info As FileInfo
            Try
                info = New FileInfo(path)
                If Not info.Exists Then Return CameraBracketKind.None
            Catch
                Return CameraBracketKind.None
            End Try
            Dim key = path & "|" & info.Length.ToString() & "|" & info.LastWriteTimeUtc.Ticks.ToString()
            Return _cache.GetOrAdd(key,
                Function(k)
                    Try
                        Return KindOf(ExifService.ReadMetadataDirectories(path))
                    Catch
                        Return CameraBracketKind.None
                    End Try
                End Function)
        End Function

        ''' <summary>Die Art der Reihe aus den gelesenen Verzeichnissen.</summary>
        Public Shared Function KindOf(directories As IEnumerable(Of MetadataExtractor.Directory)) As CameraBracketKind
            If directories Is Nothing Then Return CameraBracketKind.None
            Dim value As Integer
            For Each canon In directories.OfType(Of CanonMakernoteDirectory)()
                If canon.TryGetInt32(CanonFocusBracketingTag, value) AndAlso value = 1 Then Return CameraBracketKind.Focus
                Dim info = IntValues(canon.GetObject(CanonFocusBracketingInfoTag))
                If info IsNot Nothing AndAlso info.Length > 1 AndAlso info(1) = 1 Then Return CameraBracketKind.Focus
                If canon.TryGetInt32(CanonMakernoteDirectory.ShotInfo.TagAutoExposureBracketing, value) AndAlso value <> 0 Then
                    Return CameraBracketKind.Exposure
                End If
            Next
            For Each olympus In directories.OfType(Of OlympusCameraSettingsMakernoteDirectory)()
                Dim drive = IntValues(olympus.GetObject(OlympusCameraSettingsMakernoteDirectory.TagDriveMode))
                If drive Is Nothing OrElse drive.Length < 3 OrElse drive(0) <> OlympusBracketMode Then Continue For
                If (drive(2) And &H40) <> 0 Then Return CameraBracketKind.Focus
                If (drive(2) And (&H1 Or &H20)) <> 0 Then Return CameraBracketKind.Exposure
            Next
            For Each panasonic In directories.OfType(Of PanasonicMakernoteDirectory)()
                If Not panasonic.TryGetInt32(PanasonicMakernoteDirectory.TagBurstMode, value) Then Continue For
                If value = PanasonicFocusBracket Then Return CameraBracketKind.Focus
                If value = PanasonicExposureBracket Then Return CameraBracketKind.Exposure
            Next
            Return CameraBracketKind.None
        End Function

        ''' <summary>Ein Feld aus mehreren Zahlen als Integer-Feld, Nothing bei anderem Inhalt.</summary>
        Private Shared Function IntValues(value As Object) As Integer()
            Select Case True
                Case TypeOf value Is UShort() : Return DirectCast(value, UShort()).Select(Function(v) CInt(v)).ToArray()
                Case TypeOf value Is Short() : Return DirectCast(value, Short()).Select(Function(v) CInt(v)).ToArray()
                Case TypeOf value Is Integer() : Return DirectCast(value, Integer())
                Case TypeOf value Is UInteger() : Return DirectCast(value, UInteger()).Select(Function(v) CInt(Math.Min(v, CUInt(Integer.MaxValue)))).ToArray()
                Case TypeOf value Is Byte()
                    ' Unbekannte Felder liegen manchmal als Bytes vor: dann als int32 in der Reihenfolge der
                    ' Datei lesen geht nicht sicher, also nichts.
                    Return Nothing
            End Select
            Return Nothing
        End Function

    End Class

End Namespace
