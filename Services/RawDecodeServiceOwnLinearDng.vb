Imports System
Imports System.IO

Namespace Services

    ' Die eigenen linearen DNGs (LinearDngWriterService) im Decode: erkannt am Herkunftsfeld, und nur
    ' sie. Fremde LinearRaw-DNGs bleiben, wie sie waren (IsFinishedRgb).
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Was das Herkunftsfeld einer eigenen linearen DNG sagt; bei jeder anderen Datei
        ''' Kopfraum 0 und nichts eingerechnet.</summary>
        Private Structure OwnLinearDngInfo
            Public HeadroomStops As Integer
            Public LensCorrected As Boolean
            Public Denoised As Boolean
            ''' <summary>Grundbelichtung der Bezugsaufnahme gegen den festen Wert; nur mit
            ''' <see cref="HasCameraBaseOffset"/>.</summary>
            Public CameraBaseOffset As Double
            Public HasCameraBaseOffset As Boolean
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
            Dim known As (WriteTime As DateTime, Info As OwnLinearDngInfo)
            If _ownLinearDngByPath.TryGetValue(path, known) AndAlso known.WriteTime = writeTime Then Return known.Info
            Dim info As New OwnLinearDngInfo()
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False)
                info.HeadroomStops = LinearDngWriterService.HeadroomStopsOf(directories)
                Dim baked = LinearDngWriterService.BakedStepsOf(directories)
                info.LensCorrected = baked.LensCorrected
                info.Denoised = baked.Denoised
                Dim offset = LinearDngWriterService.CameraBaseOffsetOf(directories)
                info.HasCameraBaseOffset = Double.IsFinite(offset)
                info.IsHalfFloat = LinearDngWriterService.IsHalfFloat(directories)
                info.CameraBaseOffset = If(info.HasCameraBaseOffset, offset, 0.0)
            Catch
                info = New OwnLinearDngInfo()
            End Try
            _ownLinearDngByPath(path) = (writeTime, info)
            Return info
        End Function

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
