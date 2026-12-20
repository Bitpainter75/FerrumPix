Imports System
Imports System.IO

Namespace Services

    ' Die eigenen linearen DNGs (LinearDngWriterService) im Decode: erkannt am Herkunftsfeld, und nur
    ' sie. Fremde LinearRaw-DNGs bleiben, wie sie waren (IsFinishedRgb).
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Je DNG der Kopfraum aus dem Herkunftsfeld, mit der Aenderungszeit, unter der er galt.
        ''' Gefragt wird bei jedem Decode; ein Metadatenlauf je Frage waere zu teuer.</summary>
        Private Shared ReadOnly _ownHeadroomByPath As New Concurrent.ConcurrentDictionary(Of String, (WriteTime As DateTime, Stops As Integer))(StringComparer.Ordinal)

        ''' <summary>Der Kopfraum einer eigenen linearen DNG in Blendenstufen, 0 bei jeder anderen Datei
        ''' (LinearDngWriterService.HeadroomStopsOf).</summary>
        Public Shared Function OwnLinearDngHeadroomStops(path As String) As Integer
            If String.IsNullOrEmpty(path) OrElse Not path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase) Then Return 0
            Dim writeTime As DateTime
            Try
                writeTime = File.GetLastWriteTimeUtc(path)
            Catch
                Return 0
            End Try
            Dim known As (WriteTime As DateTime, Stops As Integer)
            If _ownHeadroomByPath.TryGetValue(path, known) AndAlso known.WriteTime = writeTime Then Return known.Stops
            Dim stops = 0
            Try
                stops = LinearDngWriterService.HeadroomStopsOf(ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False))
            Catch
                stops = 0
            End Try
            _ownHeadroomByPath(path) = (writeTime, stops)
            Return stops
        End Function

    End Class

End Namespace
