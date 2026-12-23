Namespace ViewModels

    ''' <summary>Wer das Formular "Entrauschen" (Views/DenoiseFormView) traegt: die Stapeldialoge
    ''' (MainWindowViewModel) und die Ansichten zum Zusammenfuegen (MergeStageViewModel). Beide bieten
    ''' dieselben Eigenschaften DialogBatchDenoise* an; die Knoepfe des Formulars setzen den Modus hier.</summary>
    Public Interface IDenoiseFormHost
        ''' <summary>"Off", "Fixed" oder "Auto" (MainWindowViewModel.BatchDenoise*).</summary>
        Sub SetDialogBatchDenoiseMode(mode As String)
    End Interface

End Namespace
