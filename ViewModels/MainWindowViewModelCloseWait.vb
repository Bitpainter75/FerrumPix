Imports System
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ' Das Schliessen wartet auf Dateien, die noch geschrieben oder verschoben werden. Antwortet ein Laufwerk
    ' nicht mehr (Freigabe weg), kehrt der Dateiaufruf nicht zurueck, und das Fenster bliebe fuer immer offen.

    Partial Public Class MainWindowViewModel

        ''' <summary>So lange darf keine Datei fertig werden, bis gefragt wird. Eine grosse Datei ueber ein
        ''' langsames Netz braucht so lange auch ohne Fehler; der Text behauptet deshalb keinen.</summary>
        Friend Shared Property CloseWaitBeforeQuestion As TimeSpan = TimeSpan.FromSeconds(15)

        ''' <summary>Dasselbe nach "Weiterwarten".</summary>
        Friend Shared Property CloseWaitBeforeNextQuestion As TimeSpan = TimeSpan.FromMinutes(1)

        ''' <summary>Wartet beim Schliessen auf <paramref name="work"/> und zeigt dabei die Warteanzeige. Geht
        ''' lange nichts voran, kann der Nutzer trotzdem beenden. Wird die Arbeit fertig, waehrend die Frage
        ''' offen ist, ist sie hinfaellig.</summary>
        ''' <param name="busyText">Der Text der Warteanzeige, bei jedem Zeigen neu gefragt.</param>
        ''' <returns>False: der Nutzer beendet trotzdem, die Arbeit haengt noch.</returns>
        Friend Async Function WaitOrQuitAnywayAsync(work As Task, busyText As Func(Of String)) As Task(Of Boolean)
            Dim patience = CloseWaitBeforeQuestion
            BeginBusyOverlay(busyText())
            Try
                Do
                    Dim written = PendingFileWriters.FilesWritten
                    Await Task.WhenAny(work, Task.Delay(patience))
                    If work.IsCompleted Then Exit Do
                    If PendingFileWriters.FilesWritten <> written Then Continue Do

                    DiagnosticLogService.LogAlways("App.Exit", $"seit {patience.TotalSeconds:0} s keine Datei fertig, der Nutzer wird gefragt")
                    EndBusyOverlay()
                    If Await AskQuitAnywayAsync(work) Then Return False
                    If work.IsCompleted Then Exit Do
                    patience = CloseWaitBeforeNextQuestion
                    BeginBusyOverlay(busyText())
                Loop
                Await work
                Return True
            Finally
                EndBusyOverlay()
            End Try
        End Function

        ''' <summary>Das zugestimmte Schliessen ist gescheitert, das Fenster bleibt offen: Dialoge gelten nicht
        ''' mehr als abgebrochen, es darf wieder verschoben werden, und ein Lauf daneben bekommt seine Anzeige
        ''' zurueck.</summary>
        Friend Sub NoteCloseFailed()
            Dim questions = _closeQuestions
            _closeQuestions = Nothing
            questions?.TrySetResult(False)
            Gallery?.AllowMovesAgain()
            ResumeBusyOverlay()
        End Sub

        Private Async Function AskQuitAnywayAsync(work As Task) As Task(Of Boolean)
            Dim ask = Function() ShowQuitAnywayAsync(work)
            If _closeQuestions Is Nothing Then Return Await AskOverOpenDialogAsync(ask)
            ' Nach den Rueckfragen vor dem Schliessen gelten Dialoge als abgebrochen; dieser gehoert noch dazu.
            _askingFlow.Value = _closeQuestions
            Return Await ask()
        End Function

        ''' <summary>"Weiterwarten" ist die Hauptaktion und ESC dasselbe: beides darf nichts kosten.</summary>
        Private Async Function ShowQuitAnywayAsync(work As Task) As Task(Of Boolean)
            Dim lines = {LocalizationService.T("FerrumPix schreibt noch Dateien, aber seit einer Weile geht es nicht voran. Vielleicht antwortet ein Laufwerk nicht. Sobald alles geschrieben ist, schließt FerrumPix von selbst."),
                         LocalizationService.T("Wenn du trotzdem beendest, können Angaben verloren gehen, die noch nicht geschrieben sind, zum Beispiel Bewertungen und Stichwörter.")}
            Dim answer = ShowDialogAsync(AppDialogKind.Message, LocalizationService.T("Schließen"), String.Join(ControlChars.Lf & ControlChars.Lf, lines), "",
                                         LocalizationService.T("Weiterwarten"), "", LocalizationService.T("Trotzdem beenden"))
            Dim shown = _dialogCompletion
            If Await Task.WhenAny(work, answer) Is work AndAlso Not answer.IsCompleted AndAlso _dialogCompletion Is shown Then CompleteDialog(Nothing)
            Return String.Equals(Await answer, "Secondary", StringComparison.Ordinal)
        End Function

    End Class

End Namespace
