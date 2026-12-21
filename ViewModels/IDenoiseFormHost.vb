Namespace ViewModels

    ''' <summary>Wer das Formular "Entrauschen" (Views/DenoiseFormView) traegt: die Stapeldialoge
    ''' (MainWindowViewModel) und die Arbeitsflaeche zum Zusammenfuegen (MergeViewModel). Beide bieten
    ''' dieselben Eigenschaften DialogBatchDenoise* an; die Knoepfe des Formulars setzen den Modus hier.</summary>
    Public Interface IDenoiseFormHost
        ''' <summary>"Off", "Fixed" oder "Auto" (MainWindowViewModel.BatchDenoise*).</summary>
        Sub SetDialogBatchDenoiseMode(mode As String)
    End Interface

End Namespace
