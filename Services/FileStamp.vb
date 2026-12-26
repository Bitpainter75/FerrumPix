Imports System.IO

Namespace Services

    ''' <summary>Groesse und Aenderungszeit einer Datei zu einem Zeitpunkt. Der Editor merkt sich so
    ''' den Stand der geoeffneten Datei und erkennt vor dem Speichern an Ort und Stelle, ob ein anderes
    ''' Programm sie inzwischen geaendert hat.
    '''
    ''' Bewusst nur Groesse und Zeit, nicht der Inhalt: ein Bild kann gross sein und auf einer
    ''' Freigabe liegen, und das Oeffnen soll es nicht ein zweites Mal ganz lesen. Eine Aenderung, die
    ''' Groesse und Zeit erhaelt (grob aufloesende Dateisysteme wie FAT oder SMB, oder ein Programm,
    ''' das die Zeit zuruecksetzt), bleibt damit unentdeckt.</summary>
    Public NotInheritable Class FileStamp

        ''' <summary>Lag die Datei da? Eine fehlende Datei ist auch ein Stand: wird sie nach dem
        ''' Oeffnen geloescht, ist das eine Aenderung.</summary>
        Public ReadOnly Property Exists As Boolean
        Public ReadOnly Property Length As Long
        Public ReadOnly Property WriteUtc As DateTime

        Private Sub New(exists As Boolean, length As Long, writeUtc As DateTime)
            Me.Exists = exists
            Me.Length = length
            Me.WriteUtc = writeUtc
        End Sub

        ''' <summary>Der Stand der Datei jetzt; Nothing, wenn er sich nicht lesen laesst (kein Pfad,
        ''' Fehler beim Zugriff).</summary>
        Public Shared Function Read(path As String) As FileStamp
            If String.IsNullOrWhiteSpace(path) Then Return Nothing
            Try
                Dim info As New FileInfo(path)
                If Not info.Exists Then Return New FileStamp(False, 0L, DateTime.MinValue)
                Return New FileStamp(True, info.Length, info.LastWriteTimeUtc)
            Catch ex As Exception
                DiagnosticLogService.LogException("FileStamp.Read", ex)
                Return Nothing
            End Try
        End Function

        Public Function SameAs(other As FileStamp) As Boolean
            If other Is Nothing Then Return False
            If Exists <> other.Exists Then Return False
            If Not Exists Then Return True
            Return Length = other.Length AndAlso WriteUtc = other.WriteUtc
        End Function

        Public Overrides Function ToString() As String
            If Not Exists Then Return "missing"
            Return $"{Length} bytes, {WriteUtc:O}"
        End Function

    End Class

    ''' <summary>Was FerrumPix selbst an einer Bilddatei neu geschrieben hat, ohne ihre Bildpunkte
    ''' anzufassen (siehe <see cref="OwnFileWrites.MetadataRewritten"/>).</summary>
    Public NotInheritable Class OwnMetadataRewriteEventArgs
        Inherits EventArgs

        Public ReadOnly Property Path As String
        ''' <summary>Der Stand unmittelbar vor dem Schreiben.</summary>
        Public ReadOnly Property Before As FileStamp
        ''' <summary>Der Stand unmittelbar danach.</summary>
        Public ReadOnly Property After As FileStamp

        Public Sub New(path As String, before As FileStamp, after As FileStamp)
            Me.Path = path
            Me.Before = before
            Me.After = after
        End Sub
    End Class

    ''' <summary>Meldet, wenn FerrumPix selbst die Metadaten IN einer Bilddatei neu geschrieben hat
    ''' (Stichwoerter, Titel und Beschreibung, Ort, Aufnahmezeit, Urheberrechtshinweis). Die
    ''' Bildpunkte bleiben dabei, wie sie sind.
    '''
    ''' Gebraucht vom Editor: er merkt sich den Stand der geoeffneten Datei und fragt vor dem
    ''' Speichern an Ort und Stelle, wenn sie sich geaendert hat. Ein Stichwort, das waehrend der
    ''' Bearbeitung in dieselbe Datei geht, ist keine fremde Aenderung; sein Speichern uebernimmt die
    ''' Metadaten ohnehin aus der Datei. Die Meldung traegt den Stand VOR dem Schreiben mit: nur wenn
    ''' er der gemerkte war, gilt der neue als eigener. Stand davor schon eine fremde Fassung da,
    ''' bleibt sie erkannt.
    '''
    ''' Kann auf einem Hintergrundfaden kommen (der Schreiber der Stichwoerter laeuft dort).</summary>
    Public NotInheritable Class OwnFileWrites

        Private Sub New()
        End Sub

        Public Shared Event MetadataRewritten As EventHandler(Of OwnMetadataRewriteEventArgs)

        Private Shared ReadOnly _rewriteLocks As Object() = Enumerable.Range(0, 64).Select(Function(i) New Object()).ToArray()

        ''' <summary>Die Sperre fuer Lesen, Aendern und Ersetzen einer Bilddatei als EIN Vorgang.
        ''' Stichwoerter, Bewertungen, Ort und Beschreibung kommen von verschiedenen Faeden; laesen zwei
        ''' davon denselben Stand, ginge die Aenderung des ersten beim Ersetzen durch den zweiten verloren.
        ''' Unter der Sperre wird nie eine zweite Datei gesperrt: zwei Dateien koennen sich eine teilen.</summary>
        Friend Shared Function RewriteLockFor(path As String) As Object
            Dim target = path
            Try
                target = IO.Path.GetFullPath(ImageProcessor.ResolveWriteTarget(path))
            Catch
                ' Ein nicht aufloesbarer Pfad scheitert gleich beim Lesen selbst.
            End Try
            Return _rewriteLocks((StringComparer.OrdinalIgnoreCase.GetHashCode(If(target, "")) And Integer.MaxValue) Mod _rewriteLocks.Length)
        End Function

        ''' <summary>Schreibt die Datei atomar neu (<see cref="ImageProcessor.ReplaceFileAtomic"/>) und
        ''' meldet danach <see cref="MetadataRewritten"/>. Nur fuer Wege, die die Bildpunkte
        ''' unveraendert aus der Datei uebernehmen. Wurde die Datei inzwischen umbenannt oder
        ''' verschoben, wirft es, statt sie unter dem alten Namen neu anzulegen.</summary>
        Public Shared Function RewriteMetadata(path As String, writer As Action(Of Stream)) As Boolean
            Dim before = FileStamp.Read(path)
            Dim written = ImageProcessor.ReplaceFileAtomic(path, writer)
            If written Then NoteMetadataRewritten(path, before)
            Return written
        End Function

        Private Shared Sub NoteMetadataRewritten(path As String, before As FileStamp)
            Try
                RaiseEvent MetadataRewritten(Nothing, New OwnMetadataRewriteEventArgs(path, before, FileStamp.Read(path)))
            Catch ex As Exception
                ' Ein Empfaenger, der scheitert, darf das schon geschriebene Ergebnis nicht zum
                ' Fehlschlag machen.
                DiagnosticLogService.LogException("OwnFileWrites.MetadataRewritten", ex)
            End Try
        End Sub

    End Class

End Namespace
