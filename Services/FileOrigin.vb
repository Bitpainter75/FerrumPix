Imports System.IO

Namespace Services

    ''' <summary>
    ''' Der Stand einer Datei, bevor jemand sie liest, um ihren Inhalt spaeter in den Katalog einzutragen. Eingetragen
    ''' wird nur, wenn am Pfad noch DIESELBE Datei liegt: nach einem Namenstausch traegt der Pfad sonst die Angaben
    ''' des anderen Bildes, und die Zeile gilt als frisch.
    '''
    ''' ZWEI FRAGEN. War der Pfad seit dem Lesen an einem Umzug beteiligt (<see cref="MovedPaths.InvolvedSince"/>)?
    ''' Das kostet keinen Dateizugriff, gilt auch bei gleicher Zeit und Groesse und wird IN der Transaktion gefragt.
    ''' Traegt die Datei noch Zeit und Groesse von damals? Das deckt andere Programme ab und wird unmittelbar davor
    ''' gefragt: ein Laufwerk, das nicht antwortet, hielte in der Transaktion den ganzen Katalog an.
    '''
    ''' DEN WEG NIMMT DER FADEN: die Aufnahmedaten tragen den Stand selbst (<see cref="ExifData.Origin"/>), fuer alles
    ''' andere gilt der des Rahmens (<see cref="Recording"/>), in dem es eingetragen wird. Ohne Rahmen wird nur gefragt,
    ''' ob das Bild fort ist.
    ''' </summary>
    Friend NotInheritable Class FileOrigin

        Private ReadOnly _filePath As String
        Private ReadOnly _epoch As Long
        ''' <summary>False, wenn der Leser die Datei nicht befragt hat; dann zaehlt nur der Umzug.</summary>
        Private _isKnown As Boolean
        Private _exists As Boolean
        Private _writeTicks As Long
        Private _size As Long

        <ThreadStatic>
        Private Shared _current As FileOrigin
        ''' <summary>In diesem Rahmen schon nach Zeit und Groesse gefragt und unveraendert gefunden: Stichwoerter und
        ''' Marken eines Bildes kosten zusammen nur einen Dateizugriff.</summary>
        <ThreadStatic>
        Private Shared _isConfirmed As Boolean

        Private Sub New(filePath As String)
            _filePath = filePath
            _epoch = MovedPaths.Epoch
        End Sub

        ''' <summary>VOR dem Lesen zu rufen, und bevor <paramref name="info"/> die Datei befragt hat.</summary>
        Friend Shared Function Take(itemPath As String, Optional info As FileInfo = Nothing) As FileOrigin
            Dim result As New FileOrigin(VariantKey.FileOf(itemPath))
            If info IsNot Nothing Then result.Remember(info)
            Return result
        End Function

        ''' <summary>Zeit und Groesse, ebenfalls vor dem Lesen des Inhalts.</summary>
        Friend Sub Remember(info As FileInfo)
            Try
                _exists = info.Exists
                If _exists Then
                    _writeTicks = info.LastWriteTimeUtc.Ticks
                    _size = info.Length
                End If
                _isKnown = True
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                _isKnown = False
            End Try
        End Sub

        Private Function IsFor(itemPath As String) As Boolean
            Return PathIdentity.AreSame(_filePath, VariantKey.FileOf(itemPath))
        End Function

        Private ReadOnly Property HasMoved As Boolean
            Get
                Return MovedPaths.InvolvedSince(_filePath, _epoch)
            End Get
        End Property

        ''' <summary>Liegt am Pfad inzwischen eine andere oder eine geaenderte Datei?</summary>
        ''' <param name="info">Die Datei, wie sie jetzt ist.</param>
        Friend Function HasChanged(info As FileInfo) As Boolean
            If HasMoved Then Return True
            If Not _isKnown Then Return False
            Try
                If info.Exists <> _exists Then Return True
                Return _exists AndAlso (info.Length <> _size OrElse Not FileTimeStamp.SameTicks(_writeTicks, info.LastWriteTimeUtc.Ticks))
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return True
            End Try
        End Function

        ''' <summary>Bis zum Ende des Using gilt <paramref name="origin"/> auf diesem Faden fuer alles, was eingetragen
        ''' wird. Nicht ueber ein Await hinweg.</summary>
        Friend Shared Function Recording(origin As FileOrigin) As IDisposable
            If origin Is Nothing Then Return Nothing
            Dim result As New Scope(_current)
            _current = origin
            _isConfirmed = False
            Return result
        End Function

        ''' <summary>Fuer einen Leser, der gleich selbst liest: der aeussere Rahmen, sonst einer ab jetzt.</summary>
        Friend Shared Function RecordingFromNow(itemPath As String) As IDisposable
            If String.IsNullOrWhiteSpace(itemPath) OrElse (_current IsNot Nothing AndAlso _current.IsFor(itemPath)) Then Return Nothing
            Return Recording(Take(itemPath))
        End Function

        ''' <summary>Darf das Gelesene nicht mehr in die Zeile von <paramref name="itemPath"/>? In der Transaktion zu
        ''' fragen, die es eintraegt.</summary>
        Friend Shared Function Blocks(itemPath As String, Optional origin As FileOrigin = Nothing) As Boolean
            Dim read = If(origin, _current)
            Return MovedPaths.HasLeft(itemPath) OrElse (read IsNot Nothing AndAlso read.IsFor(itemPath) AndAlso read.HasMoved)
        End Function

        ''' <summary>Dasselbe unmittelbar vor der Transaktion, samt Zeit und Groesse der Datei. Nur wer wirklich etwas
        ''' eintraegt, fragt: es kostet einen Dateizugriff je Rahmen.</summary>
        Friend Shared Function IsStale(itemPath As String) As Boolean
            Dim read = _current
            If read Is Nothing OrElse Not read.IsFor(itemPath) Then Return False
            If read.HasMoved Then Return True
            If _isConfirmed OrElse Not read._isKnown Then Return False
            _isConfirmed = Not read.HasChanged(New FileInfo(read._filePath))
            Return Not _isConfirmed
        End Function

        Private NotInheritable Class Scope
            Implements IDisposable

            Private ReadOnly _outer As FileOrigin

            Public Sub New(outer As FileOrigin)
                _outer = outer
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                _current = _outer
                _isConfirmed = False
            End Sub
        End Class

    End Class

End Namespace
