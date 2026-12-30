Imports System.IO
Imports SkiaSharp

Namespace Services

    ''' <summary>Woran ein Speichern scheiterte, soweit es die Meldung an den Anwender unterscheidet
    ''' (ImageProcessor.SaveOutcome.Failure).</summary>
    Public Enum SaveFailureKind
        ''' Gelungen, oder vom Nutzer abgebrochen.
        None = 0
        ''' Ordner, Datei oder Datentraeger laesst kein Schreiben zu.
        AccessDenied = 1
        ''' Kein Platz mehr, oder das Kontingent ist erschoepft.
        DiskFull = 2
        OutOfMemory = 3
        ''' Alles andere; der Grund steht im Protokoll.
        Other = 4
        ''' Die Bearbeitung des Bildes, das ersetzt werden sollte, liess sich nicht beiseitelegen.
        ReplacedRecipeLocked = 5
    End Enum

    ''' <summary>Die Bearbeitung neben einem Bild, das ein anderes ersetzen sollte, ist gesperrt oder
    ''' laesst sich nicht umbenennen. Geschrieben wurde nichts
    ''' (RawSidecarService.ReplaceImageSettingRecipeAside).</summary>
    Friend NotInheritable Class ReplacedRecipeException
        Inherits IOException

        Public Sub New(sidecarPath As String)
            MyBase.New("Die Bearbeitung des zu ersetzenden Bildes liess sich nicht beiseitelegen: " & Path.GetFileName(sidecarPath))
        End Sub
    End Class

    ''' <summary>
    ''' Uebersetzt die Ausnahme eines gescheiterten Speicherns in eine <see cref="SaveFailureKind"/>
    ''' und diese in Text. Erkannt wird am Typ und am HResult, nie am Wortlaut: der ist je nach System
    ''' und Sprache ein anderer.
    '''
    ''' HRESULT EINER IOException. Unter Linux und macOS steht dort die rohe errno, unter Windows
    ''' 0x8007 mit dem Win32-Fehler dahinter. Deshalb getrennt: dieselbe Zahl heisst je nach System
    ''' etwas anderes (122 ist unter Linux das erschoepfte Kontingent, unter Windows ein zu kleiner
    ''' Puffer).
    ''' </summary>
    Friend NotInheritable Class SaveFailures

        Private Sub New()
        End Sub

        ''' <summary>Die Fehlerart einer Ausnahme, auch wenn sie in einer anderen steckt (parallele
        ''' Schleifen buendeln). Ein Abbruch ist kein Fehler: None.</summary>
        Friend Shared Function KindOf(ex As Exception) As SaveFailureKind
            If ex Is Nothing OrElse TypeOf ex Is OperationCanceledException Then Return SaveFailureKind.None
            Dim bundle = TryCast(ex, AggregateException)
            If bundle IsNot Nothing Then
                Dim result = SaveFailureKind.None
                For Each inner In bundle.InnerExceptions
                    Dim kind = KindOf(inner)
                    If kind <> SaveFailureKind.None AndAlso kind <> SaveFailureKind.Other Then Return kind
                    If kind = SaveFailureKind.Other Then result = kind
                Next
                Return result
            End If
            If TypeOf ex Is ReplacedRecipeException Then Return SaveFailureKind.ReplacedRecipeLocked
            If TypeOf ex Is UnauthorizedAccessException Then Return SaveFailureKind.AccessDenied
            If TypeOf ex Is OutOfMemoryException OrElse IsBitmapAllocationFailure(ex) Then Return SaveFailureKind.OutOfMemory
            If TypeOf ex Is IOException Then
                Dim kind = If(OperatingSystem.IsWindows(), KindOfWindowsError(ex.HResult),
                              KindOfErrno(ex.HResult, OperatingSystem.IsMacOS()))
                If kind <> SaveFailureKind.Other Then Return kind
            End If
            If ex.InnerException IsNot Nothing Then
                Dim kind = KindOf(ex.InnerException)
                If kind <> SaveFailureKind.None Then Return kind
            End If
            Return SaveFailureKind.Other
        End Function

        ''' <summary>Hat die Ausnahme einen Grund, den die Meldung beim Namen nennt (Rechte, Platz,
        ''' Speicher, gesperrte Bearbeitung)?</summary>
        Friend Shared Function HasNamedReason(ex As Exception) As Boolean
            Dim kind = KindOf(ex)
            Return kind <> SaveFailureKind.None AndAlso kind <> SaveFailureKind.Other
        End Function

        ''' <summary>EROFS, ENOSPC und ENOMEM tragen unter Linux und macOS dieselbe Zahl, EDQUOT nicht.
        ''' EACCES und EPERM kommen von .NET schon als UnauthorizedAccessException.</summary>
        Friend Shared Function KindOfErrno(errno As Integer, macOS As Boolean) As SaveFailureKind
            Select Case errno
                Case 1, 13, 30 : Return SaveFailureKind.AccessDenied
                Case 28 : Return SaveFailureKind.DiskFull
                Case 12 : Return SaveFailureKind.OutOfMemory
            End Select
            If errno = If(macOS, 69, 122) Then Return SaveFailureKind.DiskFull
            Return SaveFailureKind.Other
        End Function

        ''' <summary>Der Win32-Fehler in einem HRESULT der Form 0x8007xxxx.</summary>
        Friend Shared Function KindOfWindowsError(hresult As Integer) As SaveFailureKind
            If (hresult And &HFFFF0000) <> &H80070000 Then Return SaveFailureKind.Other
            Select Case hresult And &HFFFF
                Case 5, 19 : Return SaveFailureKind.AccessDenied        ' ACCESS_DENIED, WRITE_PROTECT
                Case 39, 112, 1295 : Return SaveFailureKind.DiskFull    ' HANDLE_DISK_FULL, DISK_FULL, DISK_QUOTA_EXCEEDED
                Case 8, 14 : Return SaveFailureKind.OutOfMemory         ' NOT_ENOUGH_MEMORY, OUTOFMEMORY
            End Select
            Return SaveFailureKind.Other
        End Function

        ''' <summary>Bekommt SKBitmap seinen Speicher nicht, wirft sein Konstruktor eine blanke
        ''' Exception ohne eigenen Typ. Erkannt wird sie deshalb an der Stelle, die sie wirft: aus einem
        ''' Konstruktor von SKBitmap kommt keine andere.</summary>
        Private Shared Function IsBitmapAllocationFailure(ex As Exception) As Boolean
            If ex.GetType() IsNot GetType(Exception) Then Return False
            Dim site = ex.TargetSite
            Return site IsNot Nothing AndAlso site.IsConstructor AndAlso site.DeclaringType Is GetType(SKBitmap)
        End Function

        ''' <summary>Laesst sich die Datei lesen? Ein verweigerter Zugriff auf die QUELLE ist kein
        ''' fehlendes Schreibrecht.</summary>
        Friend Shared Function CanRead(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return True
            Try
                Using New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete, 1)
                End Using
                Return True
            Catch ex As UnauthorizedAccessException
                Return False
            Catch ex As Exception
                Return True
            End Try
        End Function

        ''' <summary>Der Grund in wenigen Worten, fuer Statuszeile und Stapelmeldung.</summary>
        Friend Shared Function ShortText(kind As SaveFailureKind) As String
            Select Case kind
                Case SaveFailureKind.AccessDenied : Return LocalizationService.T("kein Schreibrecht")
                Case SaveFailureKind.DiskFull : Return LocalizationService.T("Datenträger voll")
                Case SaveFailureKind.OutOfMemory : Return LocalizationService.T("zu wenig Arbeitsspeicher")
                Case SaveFailureKind.ReplacedRecipeLocked : Return LocalizationService.T("die Bearbeitung daneben ist gesperrt")
                Case Else : Return LocalizationService.T("Grund steht im Protokoll")
            End Select
        End Function

        ''' <summary>Die Statuszeile nach einem gescheiterten Speichern.</summary>
        Friend Shared Function StatusText(kind As SaveFailureKind) As String
            Return String.Format(LocalizationService.T("Speichern fehlgeschlagen: {0}"), ShortText(kind))
        End Function

        ''' <summary>Der Satz fuer den Dialog.</summary>
        Friend Shared Function DialogText(kind As SaveFailureKind) As String
            Select Case kind
                Case SaveFailureKind.AccessDenied
                    Return LocalizationService.T("FerrumPix darf dort nicht schreiben. Prüfe die Zugriffsrechte von Ordner und Datei oder wähle einen anderen Ordner.")
                Case SaveFailureKind.DiskFull
                    Return LocalizationService.T("Der Datenträger ist voll. Gib Platz frei oder wähle einen anderen Ordner.")
                Case SaveFailureKind.OutOfMemory
                    Return LocalizationService.T("Der Arbeitsspeicher reicht zum Speichern nicht aus. Schließe andere Programme und versuche es noch einmal.")
                Case SaveFailureKind.ReplacedRecipeLocked
                    Return LocalizationService.T("Neben dem vorhandenen Bild liegt eine Bearbeitung, die gerade gesperrt ist. Damit sie nicht auf das neue Bild gerät, wurde nichts überschrieben. Versuche es noch einmal oder wähle einen anderen Namen.")
                Case Else
                    Return LocalizationService.T("Die Datei konnte nicht gespeichert werden. Details stehen in der Statuszeile bzw. im Diagnoseprotokoll.")
            End Select
        End Function

        ''' <summary>Der Zusatz einer Stapelmeldung: wie viele Dateien scheiterten und woran. Bei
        ''' mehreren Gruenden steht hinter jedem seine Zahl, der haeufigste zuerst. Leer ohne
        ''' Fehlschlag.</summary>
        Friend Shared Function BatchNote(failures As IEnumerable(Of SaveFailureKind)) As String
            Dim groups = failures.Where(Function(k) k <> SaveFailureKind.None).
                                  GroupBy(Function(k) k).
                                  OrderByDescending(Function(g) g.Count()).ThenBy(Function(g) g.Key).ToList()
            If groups.Count = 0 Then Return ""
            Dim reasons = If(groups.Count = 1, ShortText(groups(0).Key),
                             String.Join(", ", groups.Select(Function(g) $"{ShortText(g.Key)} ({g.Count()})")))
            Return String.Format(LocalizationService.T("{0} Datei(en) fehlgeschlagen: {1}."), groups.Sum(Function(g) g.Count()), reasons)
        End Function

    End Class

End Namespace
