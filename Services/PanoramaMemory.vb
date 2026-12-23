Imports System
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Fehlender Arbeitsspeicher beim Panorama. Er zeigt sich auf zwei Wegen: als OutOfMemoryException, und
    ''' unter Linux oft gar nicht, weil das System mehr verspricht, als es hat, und den Prozess spaeter beendet.
    ''' Vor jeder Aufnahme fragt der Lauf deshalb selbst nach dem freien Speicher.
    ''' </summary>
    Friend NotInheritable Class PanoramaMemory

        Private Sub New()
        End Sub

        ''' <summary>Byte je Punkt beim Lesen einer RAW, hoechster Stand (gemessen).</summary>
        Public Const ReadBytes As Double = 35.0

        ''' <summary>Wirft eine OutOfMemoryException, wenn der freie Speicher zum Lesen einer Aufnahme dieser
        ''' Groesse nicht reicht; ohne Angabe des Systems nie.</summary>
        Public Shared Sub RequireForReading(width As Integer, height As Integer)
            Dim needed = CLng(ReadBytes * width * height)
            If IsFree(needed) Then Return
            ' Vielleicht haelt die Laufzeit nur noch Seiten frueherer Aufnahmen.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, True, True)
            If Not IsFree(needed) Then Throw New OutOfMemoryException("Panorama: zu wenig freier Speicher zum Lesen einer Aufnahme")
        End Sub

        Private Shared Function IsFree(needed As Long) As Boolean
            Dim available = AvailableMemoryService.AvailableBytes()
            Return available <= 0 OrElse available >= needed
        End Function

        ''' <summary>Fehlte Speicher? Auch, wenn die Ausnahme aus mehreren Faeden gesammelt kommt.</summary>
        Public Shared Function IsShortage(ex As Exception) As Boolean
            If TypeOf ex Is OutOfMemoryException Then Return True
            Dim several = TryCast(ex, AggregateException)
            Return several IsNot Nothing AndAlso several.Flatten().InnerExceptions.Any(Function(inner) TypeOf inner Is OutOfMemoryException)
        End Function
    End Class

End Namespace
