Imports System

Namespace Services

    ''' <summary>
    ''' Wartet beim Beenden auf die beiden Schreiber, die Angaben im Hintergrund in die Bilddateien
    ''' nachziehen: Stichwoerter (<see cref="KeywordFileWriter"/>) sowie Bewertung, Farbetikett und
    ''' Markierung (<see cref="CatalogMarkFileWriter"/>). Ohne diese Frage fiele mit dem Prozess weg,
    ''' was noch in ihren Schlangen steht: im Katalog waere die Angabe da, in der Datei nicht.
    ''' </summary>
    Public NotInheritable Class PendingFileWriters

        ''' <summary>So lange haelt das Beenden hoechstens an, beide Schreiber zusammen. Ein
        ''' haengendes Netzlaufwerk darf es nicht festhalten.</summary>
        Private Const ExitWaitMs As Integer = 10000

        Private Sub New()
        End Sub

        ''' <summary>True, wenn beide Schlangen in der Frist leer geworden sind. Sonst steht es im
        ''' Diagnoseprotokoll.</summary>
        Public Shared Function FlushOnExit(Optional timeoutMs As Integer = ExitWaitMs) As Boolean
            Dim deadline = Environment.TickCount64 + timeoutMs
            Dim keywordsDone = KeywordFileWriter.WaitIdle(timeoutMs)
            Dim marksDone = CatalogMarkFileWriter.WaitIdle(CInt(Math.Max(0, deadline - Environment.TickCount64)))
            If keywordsDone AndAlso marksDone Then Return True
            DiagnosticLogService.LogAlways("FileWriters.Exit",
                $"beim Beenden nicht rechtzeitig geschrieben: Stichwoerter fertig={keywordsDone}, Bewertungen fertig={marksDone}")
            Return False
        End Function

    End Class

End Namespace
