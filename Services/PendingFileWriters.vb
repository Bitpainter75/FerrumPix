Imports System
Imports System.Linq

Namespace Services

    ''' <summary>
    ''' Wartet beim Beenden auf Angaben an vielen Bildern (<see cref="CatalogFileBatch"/>) und auf die
    ''' beiden Schreiber, die Angaben im Hintergrund in die Bilddateien nachziehen: Stichwoerter
    ''' (<see cref="KeywordFileWriter"/>) sowie Bewertung, Farbetikett und Markierung
    ''' (<see cref="CatalogMarkFileWriter"/>). Ohne diese Frage fiele mit dem Prozess weg,
    ''' was noch in ihren Schlangen steht: im Katalog waere die Angabe da, in der Datei nicht.
    ''' </summary>
    Public NotInheritable Class PendingFileWriters

        ''' <summary>So lange haelt das Beenden hoechstens an, beide Schreiber zusammen. Ein
        ''' haengendes Netzlaufwerk darf es nicht festhalten. Fuer die Begleitdateien
        ''' (<see cref="CatalogFileBatch"/>) gibt es keine Grenze: aus einer alten .fpxmp kaeme beim
        ''' naechsten Einlesen der Stand von vor der Angabe.</summary>
        Private Const ExitWaitMs As Integer = 10000

        Private Shared _filesWritten As Long

        ''' <summary>Zaehlt jede Datei, mit der einer der Schreiber fertig ist, auch eine gescheiterte. Nur zum
        ''' Vergleichen: bleibt die Zahl stehen, geht es nicht voran.</summary>
        Friend Shared ReadOnly Property FilesWritten As Long
            Get
                Return Threading.Interlocked.Read(_filesWritten)
            End Get
        End Property

        Friend Shared Sub NoteFileDone()
            Threading.Interlocked.Increment(_filesWritten)
        End Sub

        Private Sub New()
        End Sub

        ''' <summary>True, wenn beide Schlangen in der Frist leer geworden sind. Sonst steht es im
        ''' Diagnoseprotokoll.</summary>
        Public Shared Function FlushOnExit(Optional timeoutMs As Integer = ExitWaitMs) As Boolean
            CatalogFileBatch.WaitIdle()
            Dim deadline = Environment.TickCount64 + timeoutMs
            Dim keywordsDone = KeywordFileWriter.WaitIdle(timeoutMs)
            Dim marksDone = CatalogMarkFileWriter.WaitIdle(CInt(Math.Max(0, deadline - Environment.TickCount64)))
            If keywordsDone AndAlso marksDone Then Return True
            DiagnosticLogService.LogAlways("FileWriters.Exit",
                $"beim Beenden nicht rechtzeitig geschrieben: Stichwoerter fertig={keywordsDone}, Bewertungen fertig={marksDone}")
            Return False
        End Function

        Friend Shared ReadOnly Property IsIdle As Boolean
            Get
                Return Not CatalogFileBatch.IsRunning AndAlso KeywordFileWriter.WaitIdle(0) AndAlso CatalogMarkFileWriter.WaitIdle(0)
            End Get
        End Property

        ''' <summary>Wartet ohne Grenze. Fuer ein Beenden mit sichtbarem Fortschritt; nicht auf dem
        ''' Oberflaechenfaden.</summary>
        Friend Shared Sub WaitUntilWritten()
            CatalogFileBatch.WaitIdle()
            KeywordFileWriter.WaitIdle(Integer.MaxValue)
            CatalogMarkFileWriter.WaitIdle(Integer.MaxValue)
        End Sub

        ''' <summary>Haelt beide Schreiber an, bis das Ergebnis freigegeben wird, und wartet auf die
        ''' Dateien, die gerade geschrieben werden (<see cref="PendingFileQueue.Hold"/>).</summary>
        Friend Shared Function Hold() As IDisposable
            Return New WriterHold({CatalogFileBatch.Hold()}.Concat(KeywordFileWriter.Hold()).Append(CatalogMarkFileWriter.Hold()).ToArray())
        End Function

        Private NotInheritable Class WriterHold
            Implements IDisposable

            Private ReadOnly _holds As IDisposable()

            Friend Sub New(holds As IDisposable())
                _holds = holds
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                For Each held In _holds
                    held.Dispose()
                Next
            End Sub
        End Class

    End Class

End Namespace
