Imports System
Imports System.IO
Imports System.Runtime.InteropServices

Namespace Services

    ' Die eigenen linearen DNGs (LinearDngWriterService) im Decode: erkannt am Herkunftsfeld, und nur
    ' sie. Fremde LinearRaw-DNGs bleiben, wie sie waren (IsFinishedRgb).
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Was das Herkunftsfeld einer eigenen linearen DNG sagt; bei jeder anderen Datei
        ''' Kopfraum 0 und nichts eingerechnet.</summary>
        Private Structure OwnLinearDngInfo
            Public IsOwn As Boolean
            ''' <summary>"Marke|Modell" der Bezugsaufnahme (LinearDngImage.CameraName); Nothing ohne.</summary>
            Public CameraName As String
            Public HeadroomStops As Integer
            Public LensCorrected As Boolean
            Public Denoised As Boolean
            ''' <summary>Grundbelichtung der Bezugsaufnahme gegen den festen Wert; nur mit
            ''' <see cref="HasCameraBaseOffset"/>.</summary>
            Public CameraBaseOffset As Double
            Public HasCameraBaseOffset As Boolean
            ''' <summary>Der Pegelabgleich der Bezugsaufnahme in Stufen (LinearDngImage.SourceLevelEv); 0 ohne.</summary>
            Public SourceLevelEv As Double
            ''' <summary>Halbe Gleitkommazahlen laut Herkunftsfeld; dann liest der eigene Leser
            ''' (<see cref="TryReadOwnFloat"/>).</summary>
            Public IsHalfFloat As Boolean
        End Structure

        ''' <summary>Je DNG das Herkunftsfeld, mit der Aenderungszeit, unter der es galt. Gefragt wird
        ''' bei jedem Decode; ein Metadatenlauf je Frage waere zu teuer.</summary>
        Private Shared ReadOnly _ownLinearDngByPath As New Concurrent.ConcurrentDictionary(Of String, (WriteTime As DateTime, Info As OwnLinearDngInfo))(StringComparer.Ordinal)

        Private Shared Function OwnLinearDngInfoOf(path As String) As OwnLinearDngInfo
            If String.IsNullOrEmpty(path) OrElse Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim writeTime As DateTime
            Try
                writeTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return Nothing
            End Try
            Dim known As (WriteTime As DateTime, Info As OwnLinearDngInfo) = Nothing
            If _ownLinearDngByPath.TryGetValue(path, known) AndAlso known.WriteTime = writeTime Then Return known.Info
            Dim info As New OwnLinearDngInfo()
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False)
                info.IsOwn = LinearDngWriterService.IsOwnLinearDng(directories)
                info.CameraName = LinearDngWriterService.CameraNameOf(directories)
                info.HeadroomStops = LinearDngWriterService.HeadroomStopsOf(directories)
                Dim baked = LinearDngWriterService.BakedStepsOf(directories)
                info.LensCorrected = baked.LensCorrected
                info.Denoised = baked.Denoised
                Dim offset = LinearDngWriterService.CameraBaseOffsetOf(directories)
                info.HasCameraBaseOffset = Double.IsFinite(offset)
                info.IsHalfFloat = LinearDngWriterService.IsHalfFloat(directories)
                info.CameraBaseOffset = If(info.HasCameraBaseOffset, offset, 0.0)
                info.SourceLevelEv = LinearDngWriterService.SourceLevelEvOf(directories)
            Catch
                info = New OwnLinearDngInfo()
            End Try
            _ownLinearDngByPath(path) = (writeTime, info)
            Return info
        End Function

        ''' <summary>Die Kurznamen, unter denen Canon-Kameras in den Aufnahmedaten stehen, und ihr
        ''' vereinheitlichter Name: fuer eigene DNGs, die das Feld mit dem Kameranamen noch nicht tragen.</summary>
        Private Shared ReadOnly OwnLinearDngCanonNames As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {
            {"EOS R6m2", "EOS R6 Mark II"}, {"EOS R5m2", "EOS R5 Mark II"}, {"EOS M50m2", "EOS M50 Mark II"}}

        ''' <summary>Setzt in einer eigenen linearen DNG den vereinheitlichten Kameranamen der
        ''' Bezugsaufnahme ein, gleich nach dem Oeffnen und bevor eine Tabelle danach gefragt wird.
        ''' LibRaw kommt aus dem Modellnamen allein nicht immer darauf, und die DNG bekaeme dann andere
        ''' Farben als ihre Quelle. Jede andere Datei bleibt, wie LibRaw sie liest.</summary>
        Private Shared Sub ApplyOwnLinearDngCamera(handle As IntPtr, path As String)
            If handle = IntPtr.Zero OrElse _getIparams Is Nothing Then Return
            Dim info = OwnLinearDngInfoOf(path)
            If Not info.IsOwn Then Return
            Dim iparams = _getIparams(handle)
            If iparams = IntPtr.Zero Then Return
            Dim make = FixedText(iparams, IparamsNormalizedMakeOffset)
            Dim model = FixedText(iparams, IparamsNormalizedModelOffset)
            ' Passt der Aufbau der Struktur nicht, wird nichts hineingeschrieben.
            If Not IsPlausibleText(make) Then Return
            Dim wantedMake = make, wantedModel = model
            If String.IsNullOrEmpty(info.CameraName) Then
                If Not String.Equals(make, "Canon", StringComparison.OrdinalIgnoreCase) OrElse
                   Not OwnLinearDngCanonNames.TryGetValue(model, wantedModel) Then Return
            Else
                Dim parts = info.CameraName.Split("|"c)
                If parts.Length <> 2 OrElse Not IsPlausibleText(parts(0)) OrElse Not IsPlausibleText(parts(1)) Then Return
                wantedMake = parts(0) : wantedModel = parts(1)
            End If
            If Not String.Equals(make, wantedMake, StringComparison.Ordinal) Then WriteFixedText(iparams, IparamsNormalizedMakeOffset, wantedMake)
            If Not String.Equals(model, wantedModel, StringComparison.Ordinal) Then WriteFixedText(iparams, IparamsNormalizedModelOffset, wantedModel)
        End Sub

        ''' <summary>Schreibt einen Text in eines der festen Felder zu 64 Byte, den Rest mit Nullen;
        ''' ein zu langer bleibt draussen.</summary>
        Private Shared Sub WriteFixedText(structPtr As IntPtr, offset As Integer, value As String)
            Dim bytes = Text.Encoding.UTF8.GetBytes(value)
            If bytes.Length >= IparamsTextLength Then Return
            Dim field(IparamsTextLength - 1) As Byte
            Array.Copy(bytes, field, bytes.Length)
            Marshal.Copy(field, 0, IntPtr.Add(structPtr, offset), field.Length)
        End Sub

        ''' <summary>Der Kopfraum einer eigenen linearen DNG in Blendenstufen, 0 bei jeder anderen Datei
        ''' (LinearDngWriterService.HeadroomStopsOf).</summary>
        Public Shared Function OwnLinearDngHeadroomStops(path As String) As Integer
            Return OwnLinearDngInfoOf(path).HeadroomStops
        End Function

        ''' <summary>Steckt in dieser eigenen linearen DNG die Objektivkorrektur schon in den
        ''' Bildpunkten? Dann gilt fuer sie kein Profil mehr (<see cref="LensCorrectionForFile"/>).</summary>
        Public Shared Function OwnLinearDngLensCorrected(path As String) As Boolean
            Return OwnLinearDngInfoOf(path).LensCorrected
        End Function

        ''' <summary>Steckt in dieser eigenen linearen DNG ein Entrauschen mit Modell? Dann bietet die
        ''' Anwendung es nicht noch einmal an (DenoiseModelService.SupportsFileForDevelopment).</summary>
        Public Shared Function OwnLinearDngDenoised(path As String) As Boolean
            Return OwnLinearDngInfoOf(path).Denoised
        End Function

    End Class

End Namespace
