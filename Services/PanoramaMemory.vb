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
            Require(CLng(ReadBytes * width * height), "zum Lesen einer Aufnahme")
        End Sub

        ''' <summary>Dasselbe fuer das tiefe Bild, aus dem das TIFF geschrieben wird: 8 Byte je Punkt neben dem
        ''' Ergebnis.</summary>
        Public Shared Sub RequireForTiff(width As Integer, height As Integer)
            Require(8L * width * height, "zum Schreiben")
        End Sub

        Private Shared Sub Require(needed As Long, purpose As String)
            If IsFree(needed) Then Return
            ' Vielleicht haelt die Laufzeit nur noch Seiten frueherer Aufnahmen.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, True, True)
            If Not IsFree(needed) Then Throw New OutOfMemoryException("Panorama: zu wenig freier Speicher " & purpose)
        End Sub

        ''' <summary>Was ein Lauf mit dieser Leinwand und diesen Aufnahmen ungefaehr braucht, fuer die Anzeige vor dem Lauf:
        ''' in einem Stueck, wenn <paramref name="available"/> dafuer reicht (oder unbekannt ist), sonst in schmalen
        ''' Streifen. Dieselben Groessen je Punkt wie <see cref="PanoramaBlender.StripsFor"/>, das im Lauf entscheidet.</summary>
        Public Shared Function EstimatedBytes(canvasPixels As Long, framePixels As Long, available As Long) As Long
            Dim result = PanoramaBlender.ResultBytes * canvasPixels
            Dim reading = Math.Max(ReadBytes, PanoramaBlender.ResultBytes + PanoramaBlender.RegionBytes) * framePixels
            Dim sums = PanoramaBlender.SumBytes * canvasPixels
            Dim whole = PanoramaBlender.MemoryReserve * Math.Max(sums + reading, sums + result)
            If available <= 0 OrElse whole <= available Then Return CLng(whole)
            ' Schmaler als eine Aufnahme wird ein Streifen selten; ihre Flaeche steht fuer die Summen.
            Return CLng(Math.Min(whole, PanoramaBlender.MemoryReserve * (result + reading + PanoramaBlender.SumBytes * framePixels)))
        End Function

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

        ''' <summary>Der Text, mit dem SKBitmap meldet, dass es seine Bildpunkte nicht anlegen konnte. Es wirft
        ''' dafuer eine einfache Exception ohne eigenen Typ.</summary>
        Private Const NoBitmapMessage As String = "Unable to allocate pixels for the bitmap."

        ''' <summary>Wie <see cref="IsShortage"/>, dazu ein Bitmap, fuer das Skia keinen Speicher bekam. Fuer
        ''' HDR, Belichtungsverschmelzung und Fokusstapel samt dem Leser ihrer fertigen Bilder.</summary>
        Public Shared Function IsShortageOrNoBitmap(ex As Exception) As Boolean
            Return IsShortage(ex) OrElse (ex IsNot Nothing AndAlso ex.GetType() Is GetType(Exception) AndAlso
                                          String.Equals(ex.Message, NoBitmapMessage, StringComparison.Ordinal))
        End Function

        ''' <summary>Nach einem Lauf, dem der Speicher fehlte: gibt seine Puffer zurueck, bevor der naechste
        ''' beginnt, auch die nativen, die erst mit dem Finalisierer gehen, und die zuletzt gelesene RAW.</summary>
        Public Shared Sub ReleaseAfterShortage()
            RawDecodeService.ClearCache()
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking:=True, compacting:=False)
            GC.WaitForPendingFinalizers()
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking:=True, compacting:=True)
            NativeHeap.TrimSoon()
        End Sub
    End Class

End Namespace
