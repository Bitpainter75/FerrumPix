Imports System
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Das Vorwaermen fuer den Editor, fuer Betrachter und Galerie derselbe Weg: bleibt
    ''' eine RAW stehen (im Betrachter gezeigt, in der Galerie markiert), fuellt ein Decode im
    ''' Hintergrund den 16-Bit-Zwischenspeicher (RawDecodeService.WarmRawCache). Der Editor findet
    ''' beim Oeffnen die linearen Daten dann vor und spart den LibRaw-Lauf.
    '''
    ''' Als Arbeit, die weicht (DecodeGate.RunYielding): sie bringt keinen Vorlauf zum Abbruch und
    ''' zaehlt beim Warten an der Schleuse nicht mit. Ein Decode zur Zeit gilt auch hier, denn
    ''' WarmRawCache geht selbst durch die Schleuse.
    '''
    ''' Ueberholt ist ein Auftrag, wenn <c>stillWanted</c> False liefert; gefragt wird nach der
    ''' Wartezeit, noch einmal unter der Schleuse und in LibRaws Fortschrittsrueckruf
    ''' (RawDecodeService.RunWhileWanted), ein laufender Lauf bricht also mittendrin ab. Mit
    ''' <c>yieldToWaiting</c> gibt er die Schleuse ausserdem frei, sobald ein echter Auftrag wartet
    ''' (DecodeGate.WaitingCount). Ausgenommen ist der Editor, der gerade genau diese Datei oeffnet
    ''' (EditorViewModel.IsDecodingSourceFor): er wartet auf genau dieses Ergebnis, ein Abbruch
    ''' warfe nur die halbe Arbeit weg und liesse ihn von vorn beginnen.</summary>
    Friend NotInheritable Class EditorRawWarm

        Private Sub New()
        End Sub

        ''' <summary>Wartet <paramref name="dwellMs"/>, fragt dann <paramref name="stillWanted"/> und
        ''' <paramref name="mayStart"/> und waermt vor. Jeder Ausgang steht unter
        ''' <paramref name="logSource"/> im Protokoll, mit <paramref name="describe"/> als Zusatz.
        ''' Liefert True, wenn die Daten danach im Zwischenspeicher liegen. Wirft nicht.</summary>
        ''' <param name="mayStart">Nur vor dem Start gefragt, nicht waehrend des Laufs (die Galerie
        ''' beginnt nichts mehr, wenn sie nicht mehr vorne steht, laesst einen laufenden Auftrag
        ''' aber zu Ende rechnen: der Wechsel in den Editor ist ja der Anlass).</param>
        Friend Shared Async Function WarmAfterDwellAsync(path As String, dwellMs As Integer,
                                                       stillWanted As Func(Of Boolean),
                                                       yieldToWaiting As Boolean,
                                                       logSource As String,
                                                       Optional describe As Func(Of String) = Nothing,
                                                       Optional mayStart As Func(Of Boolean) = Nothing) As Task(Of Boolean)
            Dim name = IO.Path.GetFileName(path)
            Dim detail = Function() If(describe Is Nothing, "", "; " & describe())
            Try
                ' Jeder Ausgang meldet sich: stumm liess sich nicht erkennen, ob das Vorwaermen
                ' ueberholt wurde, nie lief oder zwar lief, aber nichts ablegte.
                DiagnosticLogService.LogAlways(logSource, $"geplant file={name}{detail()}")
                If dwellMs > 0 Then Await Task.Delay(dwellMs)
                If Not stillWanted() Then
                    DiagnosticLogService.LogAlways(logSource, $"ueberholt vor dem Start file={name}{detail()}")
                    Return False
                End If
                If mayStart IsNot Nothing AndAlso Not mayStart() Then
                    DiagnosticLogService.LogAlways(logSource, $"nicht mehr gefragt vor dem Start file={name}{detail()}")
                    Return False
                End If
                If Not RawDecodeService.CanDevelop(path) Then
                    DiagnosticLogService.LogAlways(logSource, $"nicht entwickelbar (LibRaw oder Leser fehlt) file={name}")
                    Return False
                End If
                Dim wanted = stillWanted
                If yieldToWaiting Then
                    wanted = Function() stillWanted() AndAlso
                                        (DecodeGate.WaitingCount = 0 OrElse EditorViewModel.IsDecodingSourceFor(path))
                End If
                Dim filled = Await Task.Run(Function() DecodeGate.RunYielding(Function() RawDecodeService.WarmRawCache(path, wanted)))
                DiagnosticLogService.LogAlways(logSource, $"{If(filled, "abgelegt", "nichts abgelegt")} file={name}{detail()}")
                Return filled
            Catch ex As Exception
                DiagnosticLogService.LogException(logSource, ex)
                Return False
            End Try
        End Function

    End Class

End Namespace
