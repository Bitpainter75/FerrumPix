Imports System
Imports System.Threading.Tasks
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Das Vorentwickeln fuer den Editor, fuer Betrachter und Galerie derselbe Weg: bleibt
    ''' eine RAW stehen (im Betrachter gezeigt, in der Galerie markiert), entsteht im Hintergrund,
    ''' was der Editor beim Oeffnen braucht, in zwei Teilen:
    ''' 1. die linearen Daten im 16-Bit-Zwischenspeicher (RawDecodeService.WarmRawCache), sie
    '''    ersparen den LibRaw-Lauf;
    ''' 2. das fertige Arbeitsbild samt Messung der Farbsaeume (<see cref="FinishForOpening"/>), mit
    '''    genau den Angaben, die der Editor nimmt. Das Oeffnen ist dann eine Kopie.
    '''
    ''' Als Arbeit, die weicht (DecodeGate.RunYielding): sie bringt keinen Vorlauf zum Abbruch und
    ''' zaehlt beim Warten an der Schleuse nicht mit. Ein Decode zur Zeit gilt auch hier, denn beide
    ''' Teile gehen durch die Schleuse.
    '''
    ''' Ueberholt ist ein Auftrag, wenn <c>stillWanted</c> False liefert; gefragt wird nach der
    ''' Wartezeit, unter der Schleuse, in LibRaws Fortschrittsrueckruf und zwischen den Baendern des
    ''' Umsetzens (RawDecodeService.RunWhileWanted), ein laufender Lauf bricht also mittendrin ab.
    ''' Wartet ein echter Auftrag (DecodeGate.WaitingCount), gibt er die Schleuse ebenso frei und
    ''' setzt danach neu an (<see cref="RunRetryingAsync"/>): das Analysebild der Info-Leiste kommt
    ''' kurz nach jeder Markierung und beendete das Vorentwickeln sonst fuer dieses Bild ganz.
    ''' Ausgenommen ist der Editor, der gerade genau diese Datei oeffnet
    ''' (EditorViewModel.IsDecodingSourceFor): er wartet auf genau dieses Ergebnis, ein Abbruch
    ''' warfe nur die halbe Arbeit weg und liesse ihn von vorn beginnen.</summary>
    Friend NotInheritable Class EditorRawWarm

        Private Sub New()
        End Sub

        ''' <summary>So oft setzt ein Teil hoechstens neu an, nachdem er einem anderen Auftrag gewichen
        ''' ist. Eine Grenze, damit ein Bild, neben dem staendig entwickelt wird, nicht endlos halbe
        ''' Laeufe kostet.</summary>
        Private Const MaxAttempts As Integer = 5
        Private Const WaitPollMs As Integer = 25
        ''' <summary>In diesem Abstand sieht ein gewichener Auftrag nach, ob die Schleuse frei ist.</summary>
        Private Const RetryPollMs As Integer = 100
        ''' <summary>Freier Arbeitsspeicher je Bildpunkt, ab dem das fertige Bild vorab entsteht. Es
        ''' belegt mit seinen Zwischenstaenden rund 20 Byte je Bildpunkt; das Fuenffache laesst
        ''' anderen Programmen Platz. 40 Megapixel verlangen 4 GB.</summary>
        Private Const FreeBytesPerPixel As Long = 100

        ''' <summary>Wartet <paramref name="dwellMs"/>, fragt dann <paramref name="stillWanted"/> und
        ''' <paramref name="mayStart"/> und waermt vor. Jeder Ausgang steht unter
        ''' <paramref name="logSource"/> im Protokoll, mit <paramref name="describe"/> als Zusatz.
        ''' Liefert True, wenn die Daten danach im Zwischenspeicher liegen. Wirft nicht.</summary>
        ''' <param name="mayStart">Nur vor dem Start gefragt, nicht waehrend des Laufs (die Galerie
        ''' beginnt nichts mehr, wenn sie nicht mehr vorne steht, laesst einen laufenden Auftrag
        ''' aber zu Ende rechnen: der Wechsel in den Editor ist ja der Anlass).</param>
        ''' <param name="waitFor">Solange True, wird nach der Wartezeit weiter gewartet, hoechstens bis
        ''' <paramref name="maxDwellMs"/> nach dem Planen: Arbeit, die vorgeht.</param>
        ''' <param name="finishPicture">Aus fuer eine Variante: sie oeffnet mit ihrem eigenen Rezept, die
        ''' linearen Daten der Datei gelten fuer sie trotzdem.</param>
        Friend Shared Async Function WarmAfterDwellAsync(path As String, dwellMs As Integer,
                                                       stillWanted As Func(Of Boolean),
                                                       yieldToWaiting As Boolean,
                                                       logSource As String,
                                                       Optional describe As Func(Of String) = Nothing,
                                                       Optional mayStart As Func(Of Boolean) = Nothing,
                                                       Optional waitFor As Func(Of Boolean) = Nothing,
                                                       Optional maxDwellMs As Integer = 0,
                                                       Optional finishPicture As Boolean = True) As Task(Of Boolean)
            Dim name = IO.Path.GetFileName(path)
            Dim detail = Function() If(describe Is Nothing, "", "; " & describe())
            Try
                ' Jeder Ausgang meldet sich: stumm liess sich nicht erkennen, ob das Vorwaermen
                ' ueberholt wurde, nie lief oder zwar lief, aber nichts ablegte.
                DiagnosticLogService.LogAlways(logSource, $"geplant file={name}{detail()}")
                Dim planned = Diagnostics.Stopwatch.StartNew()
                If dwellMs > 0 Then Await Task.Delay(dwellMs)
                While waitFor IsNot Nothing AndAlso planned.ElapsedMilliseconds < maxDwellMs AndAlso stillWanted() AndAlso waitFor()
                    Await Task.Delay(WaitPollMs)
                End While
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
                Dim filled = Await RunRetryingAsync(path, stillWanted, mayStart, yieldToWaiting,
                    Function(wanted) RawDecodeService.WarmRawCache(path, wanted))
                DiagnosticLogService.LogAlways(logSource, $"{If(filled, "abgelegt", "nichts abgelegt")} file={name}{detail()}")
                If Not filled OrElse Not finishPicture OrElse Not stillWanted() OrElse (mayStart IsNot Nothing AndAlso Not mayStart()) Then Return filled
                ' Der zweite Teil weicht immer: mit ihm haelt das Vorentwickeln die Schleuse laenger.
                Dim outcome = "ueberholt"
                Await RunRetryingAsync(path, stillWanted, mayStart, True,
                    Function(wanted) As Boolean
                        outcome = FinishForOpening(path, wanted)
                        Return outcome <> "ueberholt"
                    End Function)
                DiagnosticLogService.LogAlways(logSource, $"Arbeitsbild {outcome} file={name}{detail()}")
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException(logSource, ex)
                Return False
            End Try
        End Function

        ''' <summary>Fuehrt <paramref name="work"/> hinter der Schleuse aus. Liefert es False, weil es
        ''' einem wartenden Auftrag gewichen ist, setzt es neu an, sobald die Schleuse frei ist.
        ''' <paramref name="work"/> bekommt die Frage, ob es noch gebraucht wird; einmal mit Nein
        ''' beantwortet, bleibt es fuer diesen Versuch dabei.</summary>
        Private Shared Async Function RunRetryingAsync(path As String, stillWanted As Func(Of Boolean),
                                                       mayStart As Func(Of Boolean), yieldToWaiting As Boolean,
                                                       work As Func(Of Func(Of Boolean), Boolean)) As Task(Of Boolean)
            For attempt = 1 To MaxAttempts
                Dim gaveWay = 0
                Dim wanted = Function() As Boolean
                                 If Threading.Volatile.Read(gaveWay) <> 0 OrElse Not stillWanted() Then Return False
                                 If yieldToWaiting AndAlso DecodeGate.WaitingCount > 0 AndAlso
                                    Not EditorViewModel.IsDecodingSourceFor(path) Then
                                     Threading.Volatile.Write(gaveWay, 1)
                                     Return False
                                 End If
                                 Return True
                             End Function
                If Await Task.Run(Function() DecodeGate.RunYielding(Function() work(wanted))) Then Return True
                If Threading.Volatile.Read(gaveWay) = 0 Then Return False
                Do
                    Await Task.Delay(RetryPollMs)
                    If Not stillWanted() OrElse (mayStart IsNot Nothing AndAlso Not mayStart()) Then Return False
                Loop While DecodeGate.IsBusy OrElse DecodeGate.WaitingCount > 0
            Next
            Return False
        End Function

        ''' <summary>Das fertige Arbeitsbild in die Zwischenspeicher des RAW-Decodes, mit den Angaben,
        ''' mit denen der Editor die Datei oeffnet (LoadImageAsync, TakeDecodeFieldsFrom,
        ''' DecodeMeasuringChromaticAberration): Rezept der Begleitdatei oder Startwerte, Messung der
        ''' Farbsaeume, Aufbau mit deren Werten. Passten sie einmal nicht, entschiede der Schluessel
        ''' der Zwischenspeicher, und der Editor entwickelte selbst; ein falsches Bild kann daraus
        ''' nicht werden. Haelt die Schleuse. Die Rueckgabe steht im Protokoll.</summary>
        Friend Shared Function FinishForOpening(path As String, wanted As Func(Of Boolean)) As String
            Return RawDecodeService.RunWhileWanted(wanted,
                Function() As String
                    If Not wanted() Then Return "ueberholt"
                    ' Eine Variante oeffnet mit ihrem eigenen Rezept.
                    If VariantKey.IsVariant(path) Then Return "ausgelassen (Variante)"
                    ' Die Masse der linearen Daten aus dem ersten Teil; ohne sie nichts. Vor dem
                    ' Rezept gefragt: mit grossen Masken belegt schon dessen Lesen viel Speicher.
                    Dim pixels = RawDecodeService.RawCachePixelsFor(path)
                    If pixels <= 0 Then Return "ausgelassen (keine linearen Daten)"
                    If AvailableMemoryService.AvailableBytes() < pixels * FreeBytesPerPixel Then Return "ausgelassen (zu wenig freier Speicher)"
                    Dim recipe As ImageAdjustments = Nothing
                    If RawSidecarService.HasRecipeBeside(path) Then RawSidecarService.ReadRecipe(path, recipe)
                    If recipe Is Nothing Then recipe = ImageAdjustments.ForUneditedRaw(path)
                    ' Mit dem Entrauschen des Modells laedt der Editor erst dessen Ergebnis.
                    If recipe.RawModelDenoise Then Return "ausgelassen (Entrauschen)"
                    Dim choice = ImageProcessor.LensChoiceFrom(recipe)
                    If Not ImageProcessor.DevelopsWithLibRaw(path, developRaw:=True) OrElse
                       Not RawDecodeService.DevelopsThroughRawStageFor(path, choice) Then Return "ausgelassen (nicht ueber die RAW-Stufe)"

                    Dim recover = recipe.RawHighlightRecovery
                    Dim knee = recipe.RawHighlightKnee()
                    Dim exposureEv = recipe.RawExposureEv()
                    If ChromaticAberrationAutomatic.AppliesTo(path, recipe, ChromaticAberrationAutomatic.IsUneditedFile(path)) Then
                        Dim estimate = ChromaticAberrationAutomatic.Measure(path, choice, recover, knee, exposureEv, allowDecode:=False)
                        If estimate Is Nothing AndAlso RawDecodeService.FillDecodeCache(path, choice, recover, knee, exposureEv) AndAlso wanted() Then
                            estimate = ChromaticAberrationAutomatic.Measure(path, choice, recover, knee, exposureEv, allowDecode:=False)
                        End If
                        If Not wanted() Then Return "ueberholt"
                        If estimate IsNot Nothing Then
                            choice.ChromaticAberrationRed = estimate.SliderRed
                            choice.ChromaticAberrationBlue = estimate.SliderBlue
                        End If
                    End If
                    Using developed = RawDecodeService.TryDecode(path, choice, recover, knee, exposureEv)
                        If developed IsNot Nothing Then Return "fertig"
                    End Using
                    Return If(wanted(), "gescheitert", "ueberholt")
                End Function)
        End Function

    End Class

End Namespace
