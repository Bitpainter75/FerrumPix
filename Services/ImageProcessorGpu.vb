Imports System
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ' Die Punktkette als Skia-Shader (SKRuntimeEffect).
    '
    ' Der Shader laeuft auf der Grafikkarte (GpuImageService) und rechnet dieselben Formeln wie
    ' RunPointOpChain, mit denselben Tabellen (als Textur, eine Zeile je Tabelle, linear abgetastet
    ' wie SampleTable) und demselben 8x8-Dithering. Was ueber den Farbkreis geht (die Baender des
    ' Farbmischers, die Dynamik je Farbton), wird auf dem Prozessor einmal als Tabelle ueber den
    ' Farbton vorgerechnet; der Shader liest dort nur ab. Gemessen an einem Foto mit 20 MP:
    ' hoechstens eine Tonstufe Abweichung, im Mittel unter 0,03.
    '
    ' DER RUECKFALL IST RunPointOpChain, NICHT DIESER SHADER AUF DEM PROZESSOR: ueber Skia auf dem
    ' Prozessor laeuft er gemessen rund zehnmal langsamer als die Kette (20 MP, alle Kerne: 6,6 s
    ' gegen 0,6 s). Er dient dort nur der Vergleichspruefung, die ohne Karte laufen muss.
    '
    ' UMFANG, Stand 2026-10-22: die ganze Kette. Oertliche Lichter und Tiefen: ihre Basisschicht
    ' entsteht wie bisher auf dem Prozessor (ein Raster von hoechstens 1024 Punkten), der Shader liest
    ' sie als kleine Textur. Farbgradierung: die vier Zonentabellen sind vorab zu drei Tabellen
    ' zusammengefasst. Punktfarbe: bis acht Farbfelder (PointColorSwatch.MaxSwatches) als
    ' Uniform-Felder. Cube-LUT: als Bild size*size x size. Den Prozessor nimmt die Kette nur noch fuer
    ' Quellen, die nicht 8 Bit und vormultipliziert sind (CanRunPointOpChainShader nennt den Grund).
    '
    ' FALLE, gemessen: Skias Prozessor-Weg fuer Laufzeit-Shader rechnet einen Kind-Aufruf als
    ' Argument eines zweiten falsch (tab(5.0, tab(1.0, x)) wurde viel zu hell), die Karte richtig.
    ' Solche Aufrufe deshalb immer ueber einen Zwischenwert; sonst faellt es nur in der
    ' Vergleichspruefung auf, die genau diesen Weg nimmt.
    '
    ' UEBERGABE: die Zielflaeche bleibt auf der Karte liegen (_pointOpHandoverSurface), und die
    ' Umgebungsstufen uebernehmen sie, wenn sie mit genau diesem Ergebnisbild beginnen. In der Kette
    ' der Szene, des Zoom-Details und des Exports liest die Punktkette seit Schritt 2 des Plans
    ' GRAFIKKARTE_UND_PROZESSOR.md nicht mehr zurueck: sie liefert ein ausstehendes Bild, und gelesen
    ' wird erst, wenn eine Stufe es auf dem Prozessor braucht (ImageProcessorGpuChain.vb). Der
    ' Tonspeicher ist auf diesem Weg die gemerkte Textur der Detailstufen. Das Ergebnis des
    ' Farbrauschens nimmt die Kette ohne neues Hochladen (TakeColorNoiseHandover).
    '
    ' AN- UND ABSCHALTEN: GpuImageService.Enabled (Einstellung, ab Werk aus). Vor dem ersten Bild
    ' laeuft die Selbstpruefung (CheckGpuImageProcessing); erst wenn sie besteht, rechnet die Karte.
    Partial Public Class ImageProcessor

        ''' <summary>Ergebnis der Selbstpruefung des GPU-Wegs (<see cref="CheckGpuImageProcessing"/>).</summary>
        Friend Enum GpuCheckState
            Untested
            Works
            ''' <summary>Keine Karte, kein Kontext, Fehler beim Rechnen; der Grund steht in Detail.</summary>
            Unavailable
            ''' <summary>Die Karte rechnet, aber weiter vom Prozessor entfernt als erlaubt.</summary>
            Deviates
            ''' <summary>Die Karte rechnet richtig, aber langsamer als der Prozessor (schwache
            ''' Grafik im Prozessor, gemessen von <see cref="MeasureGpuSpeed"/>).</summary>
            Slower
        End Enum

        Friend Structure GpuCheckResult
            Public State As GpuCheckState
            Public Renderer As String
            Public Detail As String
            ''' <summary>Bei Unavailable die Art des Fehlschlags, fuer die uebersetzte Anzeige.
            ''' Detail ist der deutsche Text fuer die Fehlerdatei und gehoert nicht in die Oberflaeche.</summary>
            Public Failure As GpuImageService.GpuFailure
            Public MaxDeviation As Integer
            ''' <summary>Aus dem Tempovergleich, 0 solange er nicht gelaufen ist.</summary>
            Public GpuMilliseconds As Integer
            Public CpuMilliseconds As Integer
            ''' <summary>Bei Works: die Umgebungsstufen, die auf dieser Karte nicht liefen und deshalb
            ''' auf dem Prozessor rechnen (Namen wie GpuStageClarity). Nothing oder leer: keine.</summary>
            Public StagesOnCpu As String()
        End Structure

        ''' <summary>Meldet, dass sich <see cref="LastGpuCheck"/> geaendert hat; der Tempovergleich
        ''' laeuft nach der Selbstpruefung im Hintergrund und kommt spaeter. Kommt auf einem
        ''' beliebigen Faden.</summary>
        Friend Shared Event GpuCheckChanged As EventHandler

        ''' <summary>Unter dieser Bildgroesse rechnet der Prozessor: Hoch- und Zurueckladen und
        ''' die Schlange des einen GPU-Fadens kosten mehr, als die Karte gewinnt. Betrifft vor
        ''' allem bearbeitete Miniaturen (480 Punkte breit, rund 0,15 MP), die sonst alle
        ''' nacheinander ueber den GPU-Faden liefen. Die Schwelle liegt bewusst knapp darueber, damit
        ''' Ausschnitte des Editors auf der Karte bleiben. Der Pruefstand setzt den Wert fuer seine
        ''' kleinen Pruefflaechen auf 0.</summary>
        Friend Shared GpuMinimumPixels As Integer = 400000

        ''' <summary>Fuer den Tempovergleich: auf diesem Faden die Prozessorkette erzwingen, auch
        ''' wenn der Schalter an ist.</summary>
        <ThreadStatic> Private Shared _gpuForcedOffOnThisThread As Boolean

        Private Shared Function WorthGpu(source As SKBitmap) As Boolean
            Return CLng(source.Width) * source.Height >= GpuMinimumPixels
        End Function

        ''' <summary>So viel langsamer als der Prozessor darf die Karte sein, bevor sie nicht genommen
        ''' wird. Etwas Spielraum, weil der Vergleich auf einem Probebild laeuft und der Prozessor
        ''' daneben noch anderes tut.</summary>
        Private Const GpuSlowerFactor As Double = 1.25

        ''' <summary>Hoechste Abweichung eines Kanals in Tonstufen, die die Selbstpruefung an der
        ''' Punktkette noch annimmt. Gesunde Karten kommen an der Pruefflaeche auf eine, mit OpenGL ES
        ''' vereinzelt auf zwei (Diagnostics/Kartenselbsttest); der Abstand faengt eine Karte, die an
        ''' einzelnen Punkten anders rundet. Rechnet ein Zweig falsch, faellt er am Anteil auf.</summary>
        Private Const GpuCheckMaxTolerance As Integer = 6
        ''' <summary>So viel Prozent der Werte duerfen in der Punktkette um mehr als
        ''' <see cref="GpuStageCheckStepLimit"/> abweichen; gesunde Karten haben dort keinen.</summary>
        Private Const GpuCheckShareTolerance As Double = 0.05

        ''' <summary>Der veroeffentlichte Stand der Selbstpruefung, als unveraenderliche Huelle: Lesen
        ''' geht ohne Sperre (Volatile.Read) und wartet nie auf eine laufende Pruefung. Geschrieben
        ''' wird nur unter <see cref="_gpuCheckLock"/>, immer als neue Huelle.</summary>
        Private NotInheritable Class PublishedGpuCheck
            Public ReadOnly Value As GpuCheckResult
            Public Sub New(value As GpuCheckResult)
                Me.Value = value
            End Sub
        End Class

        Private Shared _gpuCheck As New PublishedGpuCheck(New GpuCheckResult With {.State = GpuCheckState.Untested, .Renderer = "", .Detail = ""})
        ''' <summary>Haelt die Pruefung selbst und jedes Schreiben des Ergebnisses zusammen, damit
        ''' nicht zwei Pruefungen gleichzeitig laufen. Lesen nimmt sie nicht.</summary>
        Private Shared ReadOnly _gpuCheckLock As New Object()

        Private Shared Sub PublishGpuCheck(value As GpuCheckResult)
            Threading.Volatile.Write(_gpuCheck, New PublishedGpuCheck(value))
        End Sub

        ''' <summary>Der letzte Stand der Selbstpruefung, fuer die Einstellungen. Wartet nicht auf
        ''' eine laufende Pruefung (der Anzeigefaden liest ihn, PreviewSizePolicy.ChainOnCard);
        ''' waehrenddessen gilt der vorige Stand.</summary>
        Friend Shared ReadOnly Property LastGpuCheck As GpuCheckResult
            Get
                Return Threading.Volatile.Read(_gpuCheck).Value
            End Get
        End Property

        ''' <summary>Rechnet eine Pruefflaeche (Farbkreis mal Helligkeit, ein Teil halbtransparent)
        ''' mit den Rezepten aus <see cref="GpuCheckRecipes"/> je einmal auf der Karte und einmal mit
        ''' RunPointOpChain und vergleicht, danach die Umgebungsstufen
        ''' (<see cref="MeasureGpuStageDeviations"/>); alle Regler in den Fassungen, die eine neue
        ''' Bearbeitung bekommt. Laeuft beim ersten Einsatz nach dem Einschalten von selbst und ueber
        ''' "Pruefen" in den Einstellungen. Weicht die Karte ab, sperrt sie den Weg fuer diese
        ''' Sitzung: eine Karte, die anders rechnet, ist schlechter als keine. Das Ergebnis steht
        ''' immer im Diagnoseprotokoll, ein Fehlschlag zusaetzlich in der Fehlerdatei.</summary>
        ''' <param name="measureSpeed">Den Tempovergleich auch dann rechnen, wenn er fuer diese Karte und
        ''' Version schon gemerkt ist: so beim "Pruefen" in den Einstellungen. Beim ersten Einsatz in
        ''' einer Sitzung gilt der gemerkte Stand (<see cref="GpuSpeedKey"/>).</param>
        Friend Shared Function CheckGpuImageProcessing(Optional measureSpeed As Boolean = False) As GpuCheckResult
            Return RunGpuCheckLocked(measureSpeed, onlyIfUntested:=False)
        End Function

        ''' <summary>Fuer die Rechenfaeden, die das Ergebnis brauchen, bevor sie die Karte nehmen.
        '''
        ''' <para>In der Anwendung (<see cref="UseBackgroundGpuCheck"/>) WARTET DAS NICHT: steht die
        ''' Pruefung noch aus, wird sie im Hintergrund angestossen, und der Aufrufer rechnet dieses
        ''' Mal auf dem Prozessor (der Zustand ist dann noch Untested). Die Pruefung uebersetzt den
        ''' grossen Shader der Punktkette; ohne Treffer im Shader-Speicher des Treibers dauert das
        ''' auf einer RTX 5060 rund 5 s, und so lange stand das erste Oeffnen des Editors.</para>
        '''
        ''' <para>Sonst (Pruefstand, Messprogramme) laeuft die Pruefung hier, und eine laufende wird
        ''' abgewartet; zwei solche Faeden pruefen nicht zweimal hintereinander.</para></summary>
        Friend Shared Sub EnsureGpuChecked()
            If LastGpuCheck.State <> GpuCheckState.Untested Then Return
            If Threading.Volatile.Read(_gpuCheckInBackground) Then
                StartGpuCheckInBackground()
                Return
            End If
            RunGpuCheckLocked(measureSpeed:=False, onlyIfUntested:=True)
        End Sub

        ''' <summary>Gesetzt von der Anwendung beim Start: die Selbstpruefung laeuft im Hintergrund,
        ''' niemand wartet auf sie (<see cref="EnsureGpuChecked"/>).</summary>
        Private Shared _gpuCheckInBackground As Boolean

        ''' <summary>1, solange eine Pruefung aus <see cref="StartGpuCheckInBackground"/> laeuft.</summary>
        Private Shared _backgroundGpuCheckRunning As Integer

        ''' <summary>Laufen die Selbstpruefungen im Hintergrund, also in der Anwendung?</summary>
        Friend Shared ReadOnly Property GpuChecksInBackground As Boolean
            Get
                Return Threading.Volatile.Read(_gpuCheckInBackground)
            End Get
        End Property

        ''' <summary>Schaltet <see cref="EnsureGpuChecked"/> auf "nicht warten". Nur die Anwendung
        ''' selbst ruft das (App.StartMainWindow), der Pruefstand nicht.</summary>
        Friend Shared Sub UseBackgroundGpuCheck()
            Threading.Volatile.Write(_gpuCheckInBackground, True)
        End Sub

        ''' <summary>Stoesst die Selbstpruefung im Hintergrund an, wenn sie aussteht, die Karte
        ''' eingeschaltet ist und nicht schon eine laeuft. Kehrt sofort zurueck; darf vom
        ''' Anzeigefaden kommen. Das Ergebnis meldet <see cref="GpuCheckChanged"/>, worauf der Editor
        ''' seine Vorschau abgleicht.</summary>
        Friend Shared Sub StartGpuCheckInBackground()
            If LastGpuCheck.State <> GpuCheckState.Untested Then Return
            If Not GpuImageService.Enabled Then Return
            If Threading.Interlocked.CompareExchange(_backgroundGpuCheckRunning, 1, 0) <> 0 Then Return
            Dim ignored = Task.Run(Sub()
                                       Try
                                           RunGpuCheckLocked(measureSpeed:=False, onlyIfUntested:=True)
                                       Catch ex As Exception
                                           DiagnosticLogService.LogException("GpuImage", ex)
                                       Finally
                                           Threading.Volatile.Write(_backgroundGpuCheckRunning, 0)
                                       End Try
                                   End Sub)
        End Sub

        Private Shared Function RunGpuCheckLocked(measureSpeed As Boolean, onlyIfUntested As Boolean) As GpuCheckResult
            Dim result As GpuCheckResult
            Dim remembered = False
            SyncLock _gpuCheckLock
                result = LastGpuCheck
                ' Ein anderer Faden hat inzwischen geprueft: sein Ergebnis gilt.
                If onlyIfUntested AndAlso result.State <> GpuCheckState.Untested Then Return result
                Try
                    result = RunGpuCheck()
                Catch ex As Exception
                    ' Ein Fehler in der Pruefung selbst (etwa im Prozessor-Gegenstueck) zaehlt wie
                    ' eine Karte, die nicht pruefbar ist: protokolliert, und der Zustand verlaesst
                    ' Untested, sonst begaenne die Pruefung bei jedem Bild von vorn.
                    DiagnosticLogService.LogException("GpuImage", ex)
                    result = New GpuCheckResult With {
                        .State = GpuCheckState.Unavailable, .Renderer = If(GpuImageService.Renderer, ""),
                        .Detail = "Die Selbstpruefung der Grafikkarte ist gescheitert: " & ex.Message,
                        .Failure = GpuImageService.GpuFailure.Unusable}
                    DiagnosticLogService.LogAlways("GpuImage", $"Selbstpruefung: {result.Detail}")
                End Try
                If result.State = GpuCheckState.Works AndAlso Not measureSpeed Then
                    remembered = ApplyRememberedGpuSpeed(result)
                End If
                PublishGpuCheck(result)
            End SyncLock
            RaiseEvent GpuCheckChanged(Nothing, EventArgs.Empty)
            If result.State = GpuCheckState.Works AndAlso Not remembered Then
                If Threading.Volatile.Read(_gpuCheckInBackground) AndAlso Not measureSpeed Then
                    MeasureGpuSpeedWhenQuiet()
                Else
                    Dim checkedWith = result
                    Dim ignored = Task.Run(Sub() MeasureGpuSpeed(checkedWith, onlyUndisturbed:=False))
                End If
            End If
            Return result
        End Function

        ''' <summary>1, solange <see cref="MeasureGpuSpeedWhenQuiet"/> wartet oder misst.</summary>
        Private Shared _gpuSpeedWaiting As Integer

        ''' <summary>So lange wird die eigene Rechenzeit vor dem Tempovergleich beobachtet.</summary>
        Private Const GpuSpeedQuietProbeMs As Integer = 1000
        ''' <summary>Pause bis zum naechsten Versuch, solange noch gearbeitet wird.</summary>
        Private Const GpuSpeedRetryMs As Integer = 4000
        ''' <summary>So viele Kerne darf die Anwendung waehrend der Beobachtung belegen und gilt noch
        ''' als ruhig. Ein einzelner rechnender Faden liegt darueber.</summary>
        Private Const GpuSpeedQuietCores As Double = 0.5

        ''' <summary>Der Tempovergleich nach dem Start: erst, wenn die Anwendung ruht.
        '''
        ''' Die Selbstpruefung beginnt kurz nach dem Oeffnen des Fensters, und dann laedt die Galerie
        ''' meist noch Vorschaubilder auf mehreren Kernen. Der Prozessorweg des Vergleichs braucht
        ''' alle Kerne und wuerde davon staerker gebremst als die Karte; eine langsame Karte saehe
        ''' schneller aus als der Prozessor, und das Ergebnis bliebe fuer diese Karte und Version
        ''' gemerkt. Gewartet wird im Hintergrund, bis dahin rechnet die Karte. Kommt die Anwendung in
        ''' dieser Sitzung nicht zur Ruhe, bleibt der Vergleich aus, und die naechste holt ihn
        ''' nach.</summary>
        Private Shared Sub MeasureGpuSpeedWhenQuiet()
            If Threading.Interlocked.CompareExchange(_gpuSpeedWaiting, 1, 0) <> 0 Then Return
            Dim ignored = Task.Run(
                Async Function() As Task
                    Try
                        Do
                            Dim quiet = Await IsApplicationQuietAsync()
                            ' Der Stand kann sich beim Warten geaendert haben: ausgeschaltet, neu
                            ' geprueft oder ueber "Pruefen" schon gemessen.
                            Dim check = LastGpuCheck
                            If check.State <> GpuCheckState.Works OrElse check.CpuMilliseconds > 0 OrElse
                               Not GpuImageService.Enabled Then Return
                            If quiet AndAlso MeasureGpuSpeed(check, onlyUndisturbed:=True) Then Return
                            Await Task.Delay(GpuSpeedRetryMs)
                        Loop
                    Catch ex As Exception
                        DiagnosticLogService.LogException("GpuImage", ex)
                    Finally
                        Threading.Volatile.Write(_gpuSpeedWaiting, 0)
                    End Try
                End Function)
        End Sub

        ''' <summary>Rechnet die Anwendung gerade etwas, das den Tempovergleich verfaelscht? Billig
        ''' genug, um es zwischen den Laeufen des Vergleichs zu fragen.</summary>
        Private Shared Function IsOtherImageWorkRunning() As Boolean
            Return Models.ImageItem.PendingThumbnails > 0 OrElse DecodeGate.IsBusy OrElse DecodeGate.WaitingCount > 0 OrElse
                   Threading.Volatile.Read(_displayChecksPreparing) > 0
        End Function

        ''' <summary>Ruht die Anwendung? Keine Vorschaubilder und kein Decode, und ueber eine Sekunde
        ''' kaum eigene Rechenzeit; das faengt auch Indizierung, Modelle und die Vorschau des Editors,
        ''' ohne dass jeder dieser Wege sich melden muss.</summary>
        Friend Shared Async Function IsApplicationQuietAsync() As Task(Of Boolean)
            If IsOtherImageWorkRunning() Then Return False
            Dim cpuBefore = OwnProcessorTime()
            Dim clock = Diagnostics.Stopwatch.StartNew()
            Await Task.Delay(GpuSpeedQuietProbeMs)
            Dim used = (OwnProcessorTime() - cpuBefore).TotalMilliseconds
            Return used < clock.Elapsed.TotalMilliseconds * GpuSpeedQuietCores AndAlso Not IsOtherImageWorkRunning()
        End Function

        Private Shared Function OwnProcessorTime() As TimeSpan
            Using current = Diagnostics.Process.GetCurrentProcess()
                Return current.TotalProcessorTime
            End Using
        End Function

        ''' <summary>Unter welchem Schluessel der Tempovergleich gemerkt wird: die Karte, wie der
        ''' Treiber sie nennt, und die Version von FerrumPix. Eine neue Version misst neu, weil sich
        ''' die Kette und damit die Kosten aendern koennen.</summary>
        Friend Shared Function GpuSpeedKey(renderer As String) As String
            Dim version = If(Reflection.CustomAttributeExtensions.GetCustomAttribute(Of Reflection.AssemblyInformationalVersionAttribute)(
                Reflection.Assembly.GetExecutingAssembly())?.InformationalVersion, "")
            Return If(renderer, "") & "|" & version
        End Function

        ''' <summary>Uebernimmt einen gemerkten Tempovergleich in das Ergebnis der Selbstpruefung,
        ''' samt der Entscheidung "langsamer als der Prozessor". False, wenn keiner vorliegt.</summary>
        Private Shared Function ApplyRememberedGpuSpeed(ByRef check As GpuCheckResult) As Boolean
            Dim stored As String = Nothing
            Try
                Dim all = AppSettingsService.Load().GpuSpeedResults
                If all Is Nothing OrElse Not all.TryGetValue(GpuSpeedKey(check.Renderer), stored) Then Return False
            Catch
                Return False
            End Try
            Dim parts = If(stored, "").Split(","c)
            Dim gpuMs, cpuMs As Integer
            If parts.Length <> 2 OrElse Not Integer.TryParse(parts(0), gpuMs) OrElse Not Integer.TryParse(parts(1), cpuMs) OrElse
               gpuMs <= 0 OrElse cpuMs <= 0 Then Return False
            check.GpuMilliseconds = gpuMs
            check.CpuMilliseconds = cpuMs
            If gpuMs > cpuMs * GpuSlowerFactor Then
                check.State = GpuCheckState.Slower
                check.Detail = $"{check.Renderer} rechnet richtig, aber langsamer als der Prozessor ({gpuMs} gegen {cpuMs} ms am Probebild)."
            End If
            DiagnosticLogService.LogAlways("GpuImage", $"Tempovergleich gemerkt: Grafikkarte {gpuMs} ms, Prozessor {cpuMs} ms")
            Return True
        End Function

        ''' <summary>Vergleicht nach bestandener Selbstpruefung das Tempo: ein Probebild von rund 3 MP
        ''' (so gross wie die Vorschau beim Ziehen) mit einem ueblichen Rezept aus Ton, Klarheit,
        ''' Rauschminderung und Schaerfe, einmal ueber die Karte samt Hoch- und Zurueckladen,
        ''' einmal auf dem Prozessor, je das bessere von zwei Laeufen nach einem Aufwaermlauf. Im
        ''' Hintergrund, damit das erste Bild nicht darauf wartet; bis dahin rechnet die Karte.
        ''' Anderswo gemessen: integrierte Grafik kann deutlich langsamer sein als der Prozessor
        ''' (Intel GT1 15 s gegen 3 s, Radeon 780M 3,6 s gegen 1,9 s fuer denselben Export).
        '''
        ''' Gemerkt wird nur ein ungestoerter Vergleich. Liefen dabei Vorschaubilder oder ein Decode,
        ''' gilt er bei "Pruefen" fuer diese Sitzung und wird nicht gespeichert.</summary>
        ''' <param name="onlyUndisturbed">Beim ersten Anzeichen anderer Bildarbeit abbrechen, ohne
        ''' Ergebnis (nach dem Start). Sonst zu Ende messen.</param>
        ''' <returns>False, wenn der Vergleich gestoert abbrach und spaeter noch einmal laufen soll.</returns>
        Private Shared Function MeasureGpuSpeed(checkedWith As GpuCheckResult, onlyUndisturbed As Boolean) As Boolean
            Try
                Const W = 2048, H = 1365
                Using src = New SKBitmap(New SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul))
                    Dim pixels = src.GetPixelSpan()
                    Dim buffer(pixels.Length - 1) As Byte
                    Dim rnd As New Random(5)
                    For y = 0 To H - 1
                        For x = 0 To W - 1
                            Dim o = (y * W + x) * 4
                            Dim baseValue = 40 + (x * 150) \ W + (y * 40) \ H
                            buffer(o) = CByte(Math.Min(255, baseValue + rnd.Next(12)))
                            buffer(o + 1) = CByte(Math.Min(255, baseValue \ 2 + 60 + rnd.Next(12)))
                            buffer(o + 2) = CByte(Math.Min(255, 220 - baseValue \ 2 + rnd.Next(12)))
                            buffer(o + 3) = 255
                        Next
                    Next
                    Marshal.Copy(buffer, 0, src.GetPixels(), buffer.Length)
                    Dim adj As New ImageAdjustments With {
                        .Exposure = 0.3F, .Contrast = 15, .Highlights = -40, .ShadowsLevel = 30, .Vibrance = 20,
                        .Clarity = 20, .NoiseReduction = 30, .Sharpness = 40}
                    Dim run = Function(cpu As Boolean) As Long
                                  _gpuForcedOffOnThisThread = cpu
                                  Try
                                      Dim clock = Diagnostics.Stopwatch.StartNew()
                                      Using result = ApplyPixelAdjustmentStages(src, adj)
                                      End Using
                                      Return clock.ElapsedMilliseconds
                                  Finally
                                      _gpuForcedOffOnThisThread = False
                                  End Try
                              End Function
                    Dim jobsBefore = GpuImageService.CompletedJobs
                    Dim gpuMs = Long.MaxValue, cpuMs = Long.MaxValue
                    Dim disturbed = IsOtherImageWorkRunning()
                    ' Zuerst je ein Aufwaermlauf, dann je zwei gezaehlte.
                    For Each pass In {(Cpu:=False, Counts:=False), (Cpu:=True, Counts:=False),
                                      (Cpu:=False, Counts:=True), (Cpu:=False, Counts:=True),
                                      (Cpu:=True, Counts:=True), (Cpu:=True, Counts:=True)}
                        If disturbed AndAlso onlyUndisturbed Then Return False
                        Dim elapsed = run(pass.Cpu)
                        disturbed = disturbed OrElse IsOtherImageWorkRunning()
                        If Not pass.Counts Then Continue For
                        If pass.Cpu Then cpuMs = Math.Min(cpuMs, elapsed) Else gpuMs = Math.Min(gpuMs, elapsed)
                    Next
                    If disturbed AndAlso onlyUndisturbed Then Return False
                    ' Lief der Kartenweg gar nicht ueber die Karte (Rueckfall), sagt der Vergleich nichts.
                    If GpuImageService.CompletedJobs = jobsBefore Then Return True
                    Dim slower = gpuMs > cpuMs * GpuSlowerFactor
                    SyncLock _gpuCheckLock
                        ' Inzwischen neu geprueft: dieses Ergebnis gehoert zu einem alten Stand.
                        Dim current = LastGpuCheck
                        If current.State <> GpuCheckState.Works OrElse
                           Not String.Equals(current.Renderer, checkedWith.Renderer, StringComparison.Ordinal) Then Return True
                        current.GpuMilliseconds = CInt(gpuMs)
                        current.CpuMilliseconds = CInt(cpuMs)
                        If slower Then
                            current.State = GpuCheckState.Slower
                            current.Detail = $"{current.Renderer} rechnet richtig, aber langsamer als der Prozessor ({gpuMs} gegen {cpuMs} ms am Probebild)."
                        End If
                        PublishGpuCheck(current)
                    End SyncLock
                    If Not disturbed Then AppSettingsService.SaveGpuSpeedResult(GpuSpeedKey(checkedWith.Renderer), $"{gpuMs},{cpuMs}")
                    DiagnosticLogService.LogAlways("GpuImage",
                        $"Tempovergleich am Probebild {W}x{H}: Grafikkarte {gpuMs} ms, Prozessor {cpuMs} ms" &
                        If(slower, "; die Karte ist langsamer, die Bildbearbeitung rechnet auf dem Prozessor", "") &
                        If(disturbed, "; daneben lief andere Bildarbeit, das Ergebnis gilt nur fuer diese Sitzung", ""))
                    RaiseEvent GpuCheckChanged(Nothing, EventArgs.Empty)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("GpuImage", ex)
            End Try
            Return True
        End Function

        Private Shared Function RunGpuCheck() As GpuCheckResult
            Dim result As New GpuCheckResult With {.Renderer = "", .Detail = ""}
            If Not GpuImageService.IsAvailable Then
                result.State = GpuCheckState.Unavailable
                result.Detail = GpuImageService.FailureReason
                result.Failure = GpuImageService.Failure
                Return result
            End If
            result.Renderer = GpuImageService.Renderer
            Dim clock = Diagnostics.Stopwatch.StartNew()
            Dim chainSummary As New List(Of String)()
            Dim chainDeviates = False
            For Each recipe In GpuCheckRecipes()
                Using src = GpuCheckImageFor(recipe.Name)
                    Dim chain = BuildPointOpChain(recipe.Adjustments, src)
                    Dim cardChain = chain
                    If GpuCheckCardFaultForCheck IsNot Nothing Then cardChain = BuildPointOpChain(CardRecipeForCheck(recipe.Adjustments), src)
                    Dim localBase = BuildLocalToneBaseFor(src, cardChain)
                    Dim onGpu As SKBitmap = Nothing
                    Dim snapshot = SnapshotForGpu(src)
                    If Not GpuImageService.TryRun(Function(gr) RenderPointOpShaderOnGpu(gr, snapshot, cardChain, localBase), onGpu, snapshot) OrElse onGpu Is Nothing Then
                        result.State = GpuCheckState.Unavailable
                        result.Detail = If(String.IsNullOrEmpty(GpuImageService.FailureReason),
                                           "Der Shader laesst sich auf der Grafikkarte nicht ausfuehren.", GpuImageService.FailureReason)
                        result.Failure = GpuImageService.Failure
                        Return result
                    End If
                    Dim compared As (Worst As Integer, ShareOverLimit As Double)
                    Using onGpu
                        Using onCpu = RunPointOpChain(src, chain)
                            compared = CompareForGpuCheck(onCpu, onGpu)
                        End Using
                    End Using
                    chainSummary.Add($"{recipe.Name} {compared.Worst}/{compared.ShareOverLimit:0.###} %")
                    result.MaxDeviation = Math.Max(result.MaxDeviation, compared.Worst)
                    chainDeviates = compared.Worst > GpuCheckMaxTolerance OrElse compared.ShareOverLimit > GpuCheckShareTolerance
                End Using
                If chainDeviates Then Exit For
            Next
            If chainDeviates Then
                result.State = GpuCheckState.Deviates
                result.Detail = $"Die Grafikkarte {result.Renderer} weicht in der Selbstpruefung um {result.MaxDeviation} Tonstufen vom Prozessor ab."
                DiagnosticLogService.LogAlways("GpuImage", $"Selbstpruefung der Punktkette nicht bestanden: {String.Join(", ", chainSummary)}")
                GpuImageService.MarkUnusable(result.Detail)
                Return result
            End If
            ' Dann die Umgebungsstufen, jede fuer sich gegen ihr Prozessor-Gegenstueck. Ging dabei
            ' die Karte selbst verloren (Geraet weg, Treiber haengt), ist sie nicht nutzbar. Laeuft
            ' nur eine Stufe auf dieser Karte nicht (keine Flaeche fuer Zwischenwerte, Shader
            ' uebersetzt nicht), rechnet allein diese Stufe auf dem Prozessor (StagesOnCpu; ihre
            ' Fabrik liefert dann Nothing wie jede Stufe ohne Shader), die Karte bleibt fuer den
            ' Rest. Weicht eine Stufe ab, die lief, wird der Weg gesperrt wie bei der Punktkette.
            Dim stages = MeasureGpuStageDeviations()
            Dim stageSummary = String.Join(", ", stages.Select(Function(s) If(s.Ran, $"{s.Name} {s.MaxDeviation}/{s.ShareOverLimit:0.###} %",
                                                                                     $"{s.Name} auf dem Prozessor")))
            If Not GpuImageService.IsRunning Then
                Dim failedStage = stages.FirstOrDefault(Function(s) Not s.Ran).Name
                result.State = GpuCheckState.Unavailable
                result.Detail = If(String.IsNullOrEmpty(GpuImageService.FailureReason),
                                   $"Die Stufe {failedStage} laesst sich auf der Grafikkarte nicht ausfuehren.", GpuImageService.FailureReason)
                result.Failure = GpuImageService.Failure
                DiagnosticLogService.LogAlways("GpuImage", $"Selbstpruefung: {result.Detail}")
                Return result
            End If
            result.StagesOnCpu = stages.Where(Function(s) Not s.Ran).Select(Function(s) s.Name).ToArray()
            For Each stage In stages
                If stage.Deviates Then
                    result.State = GpuCheckState.Deviates
                    result.MaxDeviation = stage.MaxDeviation
                    result.Detail = $"Die Grafikkarte {result.Renderer} weicht in der Selbstpruefung in der Stufe {stage.Name} vom Prozessor ab " &
                                    $"(hoechstens {stage.MaxDeviation} Tonstufen, {stage.ShareOverLimit:0.###} % der Werte um mehr als {GpuStageCheckStepLimit})."
                    DiagnosticLogService.LogAlways("GpuImage", $"Selbstpruefung der Umgebungsstufen nicht bestanden: {stageSummary}")
                    GpuImageService.MarkUnusable(result.Detail)
                    Return result
                End If
            Next
            result.State = GpuCheckState.Works
            DiagnosticLogService.LogAlways("GpuImage",
                $"Selbstpruefung bestanden: {result.Renderer}, Punktkette {String.Join(", ", chainSummary)}, " &
                $"Umgebungsstufen {stageSummary} (je hoechstens/Anteil ueber {GpuStageCheckStepLimit}), {clock.ElapsedMilliseconds} ms" &
                If(result.StagesOnCpu.Length > 0, $"; auf dem Prozessor bleibt: {String.Join(", ", result.StagesOnCpu)}", ""))
            Return result
        End Function

        ''' <summary>Die Namen der Umgebungsstufen in der Selbstpruefung und in
        ''' <see cref="GpuCheckResult.StagesOnCpu"/>.</summary>
        Friend Const GpuStageClarity As String = "Klarheit"
        Friend Const GpuStageSharpness As String = "Schaerfe"
        Friend Const GpuStageNoiseReduction As String = "Rauschminderung"
        Friend Const GpuStageColorNoise As String = "Farbrauschen"
        Friend Const GpuStageStructure As String = "Struktur"
        Friend Const GpuStageDeconvolution As String = "Zurueckrechnen"
        Friend Const GpuStageColorBlotches As String = "Farbflecken"
        Friend Const GpuStageHaze As String = "Dunst"
        Friend Const GpuStageGrain As String = "Koernung"

        ''' <summary>Buch ueber eine Umgebungsstufe, die MeasureGpuStageDeviations gerade auf der Karte
        ''' rechnet: lief sie dort wirklich, oder fiel die Kette auf den Prozessor zurueck?</summary>
        Private NotInheritable Class GpuStageCheckRun
            ''' <summary>So viele Stufen liefen auf der Karte.</summary>
            Public StagesRun As Integer
            ''' <summary>Eine Stufe oder das Zuruecklesen scheiterte; das Ergebnis kommt dann ganz oder
            ''' teilweise vom Prozessor.</summary>
            Public Failed As Boolean
            ''' <summary>Pruefschalter: jede Stufe liefert keine Flaeche
            ''' (<see cref="GpuStageCheckNotRunningForCheck"/>).</summary>
            Public StageFails As Boolean
        End Class

        ''' <summary>Nicht Nothing, waehrend MeasureGpuStageDeviations eine Stufe auf der Karte rechnet.
        ''' Die Sitzung der Detailstufen entsteht dann auch ohne bestandene Pruefung, denn die laeuft
        ''' gerade, und fuer die kleine Pruefflaeche (GpuDetailSession.TryCreate); und die Fabriken
        ''' liefern ihren Shader auch fuer eine Stufe, die die vorige Pruefung auf den Prozessor gelegt
        ''' hat, denn genau das wird neu geprueft.</summary>
        <ThreadStatic> Private Shared _stageCheckOnThisThread As GpuStageCheckRun

        ''' <summary>Darf diese Umgebungsstufe auf der Karte rechnen? False, wenn die Selbstpruefung
        ''' sie dort nicht ausfuehren konnte; ihre Fabrik liefert dann Nothing, und die Stufe
        ''' rechnet auf dem Prozessor (RunDetailStage, BuildDisplayStages, TryColorNoiseReductionOnGpu).</summary>
        Private Shared Function GpuStageAllowed(name As String) As Boolean
            If _stageCheckOnThisThread IsNot Nothing Then Return True
            Dim onCpu = LastGpuCheck.StagesOnCpu
            Return onCpu Is Nothing OrElse Array.IndexOf(onCpu, name) < 0
        End Function

        ''' <summary>Ergebnis einer Umgebungsstufe in der Selbstpruefung.</summary>
        Friend Structure GpuStageDeviation
            Public Name As String
            ''' <summary>False, wenn die Stufe auf der Karte nicht lief (Fehler, Karte verloren).</summary>
            Public Ran As Boolean
            Public MaxDeviation As Integer
            ''' <summary>Anteil der Kanalwerte in Prozent, die um mehr als
            ''' <see cref="GpuStageCheckStepLimit"/> Stufen abweichen.</summary>
            Public ShareOverLimit As Double
            Public ReadOnly Property Deviates As Boolean
                Get
                    Return MaxDeviation > GpuStageCheckMaxTolerance OrElse ShareOverLimit > GpuStageCheckShareTolerance
                End Get
            End Property
        End Structure

        ''' <summary>Hoechste Abweichung eines Kanals in einer Umgebungsstufe, die die Selbstpruefung
        ''' noch annimmt. Die Stufen rechnen auf Bytes wie ihr Prozessor-Gegenstueck, aber mehrere
        ''' Durchgaenge hintereinander (Weichzeichner, Fuehrung, Pyramide); eine Rundung an einer
        ''' Stelle kann sich dabei an einer harten Kante auf einige Stufen aufschaukeln. Ein Fehler im
        ''' Treiber (falsches Element eines Felds, falscher Kern) liegt weit darueber.</summary>
        Private Const GpuStageCheckMaxTolerance As Integer = 12
        ''' <summary>Ab welcher Abweichung ein Wert als auffaellig zaehlt.</summary>
        Private Const GpuStageCheckStepLimit As Integer = 2
        ''' <summary>So viel Prozent der Werte duerfen um mehr als <see cref="GpuStageCheckStepLimit"/>
        ''' abweichen. Gesunde Karten haben in keiner Stufe einen solchen Wert
        ''' (Diagnostics/Kartenselbsttest).</summary>
        Private Const GpuStageCheckShareTolerance As Double = 0.25

        ''' <summary>Die Rezepte der Selbstpruefung fuer die Punktkette. Zusammen erreichen sie jeden
        ''' Regler der Kette, der eine Fassung traegt, in der Fassung, die eine neue Bearbeitung bekommt
        ''' (<see cref="ImageAdjustments.AdoptCurrentVersions"/>); steigt dort eine Fassung, prueft die
        ''' Selbstpruefung sie von selbst. Mehrere Rezepte, weil sich die Zweige ausschliessen: an einem
        ''' fertigen Bild rechnet die Kette die Belichtung selbst, an einer RAW greift sie der
        ''' RAW-Stufe vor, die Regler rechnen ueber und unter null verschieden, und die Umkehr eines
        ''' Filmnegativs laesst Weissabgleich und Belichtung der RAW-Stufe aus. Das dunkle Bild hat eine
        ''' eigene Pruefflaeche (<see cref="GpuCheckImageFor"/>). Der Shader ist fuer
        ''' alle derselbe und wird nur einmal uebersetzt.</summary>
        Friend Shared Function GpuCheckRecipes() As List(Of (Name As String, Adjustments As ImageAdjustments))
            Dim recipes As New List(Of (Name As String, Adjustments As ImageAdjustments)) From {
                ("Bild", GpuCheckPictureRecipe()),
                ("Gegenrichtung", New ImageAdjustments With {
                    .Exposure = -20, .Contrast = -25, .Whites = -25, .Blacks = 20, .Midtones = -1.0, .Highlights = 50,
                    .ShadowsLevel = -40, .Temperature = 15, .Tint = -10, .Saturation = -15, .Vibrance = -25,
                    .RedHue = -20, .GreenSaturation = 25, .BlueLuminance = -20}),
                ("RAW", New ImageAdjustments With {
                    .SourceFromRawStage = True, .SourceFollowsRawExposure = True, .RampBlackShareInSource = 0.0042,
                    .ContrastPivotInSource = 0.4, .WhiteBalanceAnchorX = 0.3324, .WhiteBalanceAnchorY = 0.3474,
                    .Exposure = 45, .Contrast = 20, .Highlights = -90, .ShadowsLevel = 80, .Temperature = 20, .Tint = 10, .Saturation = 30}),
                ("Negativ", New ImageAdjustments With {
                    .NegativeEnabled = True, .NegativeGamma = 20, .NegativeGrayBalance = "0,0.42,1|0,0.6,1", .Contrast = 15, .Saturation = 10}),
                (GpuCheckDarkPicture, New ImageAdjustments With {.Highlights = -100, .ShadowsLevel = 60})}
            For Each recipe In recipes
                recipe.Adjustments.AdoptCurrentVersions()
            Next
            Return recipes
        End Function

        Private Const GpuCheckDarkPicture As String = "Dunkles Bild"

        ''' <summary>Die Pruefflaeche zu einem Rezept aus <see cref="GpuCheckRecipes"/>.</summary>
        Friend Shared Function GpuCheckImageFor(name As String) As SKBitmap
            Return If(String.Equals(name, GpuCheckDarkPicture, StringComparison.Ordinal), BuildDarkGpuCheckImage(), BuildGpuCheckImage())
        End Function

        ''' <summary>Das erste Rezept der Selbstpruefung, ein fertiges Bild: auch das der Kartenanzeige
        ''' (<see cref="PrepareDisplayCheck"/>), dort mit Schaerfe und Vignette. Die Fassungen setzt der
        ''' Aufrufer.</summary>
        Private Shared Function GpuCheckPictureRecipe() As ImageAdjustments
            Return New ImageAdjustments With {
                .Exposure = 15, .Contrast = 20, .Whites = 20, .Blacks = -20, .Midtones = 1.0, .Highlights = -70,
                .ShadowsLevel = 70, .Temperature = -10, .Saturation = 10, .Vibrance = 30, .RedHue = 15,
                .OrangeLuminance = 20, .BlueSaturation = -20, .CalibrationShadowTint = 40, .ChannelMixerRedGreen = 10}
        End Function

        ''' <summary>Die Umgebungsstufen der Selbstpruefung, je Stufe ein Rezept mit nur ihrem Regler,
        ''' ebenfalls in den aktuellen Fassungen.</summary>
        Friend Shared Function GpuStageCheckRecipes() As List(Of (Name As String, Adjustments As ImageAdjustments))
            Dim recipes As New List(Of (Name As String, Adjustments As ImageAdjustments)) From {
                (GpuStageClarity, New ImageAdjustments With {.Clarity = 50}),
                (GpuStageStructure, New ImageAdjustments With {.[Structure] = 50}),
                (GpuStageSharpness, New ImageAdjustments With {
                    .Sharpness = 60, .SharpenRadius = 50, .SharpenDetail = 30, .SharpenMethod = SharpenMethod.UnsharpMask,
                    .SharpenNoiseThreshold = ImageAdjustments.UneditedRawSharpenNoiseThreshold}),
                (GpuStageDeconvolution, New ImageAdjustments With {
                    .Sharpness = 60, .SharpenRadius = 50, .SharpenDetail = 30, .SharpenMethod = SharpenMethod.Deconvolution,
                    .SharpenNoiseThreshold = ImageAdjustments.UneditedRawSharpenNoiseThreshold}),
                (GpuStageNoiseReduction, New ImageAdjustments With {.NoiseReduction = 60, .NoiseReductionDetail = 30}),
                (GpuStageColorNoise, New ImageAdjustments With {.ColorNoiseReduction = 50}),
                (GpuStageColorBlotches, New ImageAdjustments With {.FarbrauschGrob = 50}),
                (GpuStageHaze, New ImageAdjustments With {.Haze = 40}),
                (GpuStageGrain, New ImageAdjustments With {.Grain = 100, .GrainSize = 60, .GrainColor = 80})}
            For Each recipe In recipes
                recipe.Adjustments.AdoptCurrentVersions()
            Next
            Return recipes
        End Function

        ''' <summary>Rechnet die Pruefflaeche der Umgebungsstufen (<see cref="BuildGpuStageCheckImage"/>)
        ''' durch jedes Rezept aus <see cref="GpuStageCheckRecipes"/>, einmal auf der Karte und einmal auf
        ''' dem Prozessor, und vergleicht. Beide Male laeuft die Pixelkette der Anwendung
        ''' (<see cref="ApplyPixelAdjustmentStages"/>), nicht eine Stufe von Hand: was eine Fassung in
        ''' der Kette dazubringt (Schwelle und Maske vor der Punktkette etwa), ist damit geprueft. Die
        ''' Flaeche ist klein, damit die Pruefung den Start kaum verlaengert.</summary>
        Friend Shared Function MeasureGpuStageDeviations() As List(Of GpuStageDeviation)
            Dim results As New List(Of GpuStageDeviation)()
            Using src = BuildGpuStageCheckImage()
                For Each recipe In GpuStageCheckRecipes()
                    Dim entry As New GpuStageDeviation With {.Name = recipe.Name}
                    Dim onCpu As SKBitmap = Nothing
                    Dim onGpu As SKBitmap = Nothing
                    Try
                        ' Das Prozessor-Gegenstueck gehoert mit in den Schutz: wirft es, laesst sich
                        ' die Stufe nicht vergleichen und gilt als nicht gelaufen (sie rechnet dann
                        ' auf dem Prozessor), statt die ganze Pruefung abzubrechen.
                        If String.Equals(GpuStageCheckCpuFaultForCheck, entry.Name, StringComparison.Ordinal) Then
                            Throw New InvalidOperationException($"Pruefschalter: Prozessor-Gegenstueck {entry.Name} scheitert.")
                        End If
                        Dim forcedOff = _gpuForcedOffOnThisThread
                        _gpuForcedOffOnThisThread = True
                        Try
                            onCpu = ApplyPixelAdjustmentStages(src, recipe.Adjustments)
                        Finally
                            _gpuForcedOffOnThisThread = forcedOff
                        End Try
                        Dim run As New GpuStageCheckRun With {
                            .StageFails = String.Equals(GpuStageCheckNotRunningForCheck, entry.Name, StringComparison.Ordinal)}
                        _stageCheckOnThisThread = run
                        Try
                            onGpu = ApplyPixelAdjustmentStages(src, CardRecipeForCheck(recipe.Adjustments))
                        Finally
                            _stageCheckOnThisThread = Nothing
                        End Try
                        entry.Ran = run.StagesRun > 0 AndAlso Not run.Failed AndAlso
                                    onGpu.Width = onCpu.Width AndAlso onGpu.Height = onCpu.Height
                        If entry.Ran Then
                            If String.Equals(GpuStageCheckFaultForCheck, entry.Name, StringComparison.Ordinal) Then ShiftPixelsForCheck(onGpu)
                            Dim compared = CompareForGpuCheck(onCpu, onGpu)
                            entry.MaxDeviation = compared.Worst
                            entry.ShareOverLimit = compared.ShareOverLimit
                        End If
                    Catch ex As Exception
                        DiagnosticLogService.LogException("GpuImage", ex)
                        DiagnosticLogService.LogAlways("GpuImage", $"Selbstpruefung: Stufe {entry.Name} nicht vergleichbar, sie rechnet auf dem Prozessor")
                        entry.Ran = False
                        entry.MaxDeviation = 0
                        entry.ShareOverLimit = 0
                    Finally
                        If onCpu IsNot Nothing AndAlso onCpu IsNot src Then onCpu.Dispose()
                        If onGpu IsNot Nothing AndAlso onGpu IsNot src Then onGpu.Dispose()
                    End Try
                    results.Add(entry)
                    ' Ist die Karte selbst fort, sagen die uebrigen Stufen nichts mehr.
                    If Not entry.Ran AndAlso Not GpuImageService.IsRunning Then Exit For
                Next
            End Using
            Return results
        End Function

        ''' <summary>Die groesste Abweichung zweier gleich grosser Bilder in Tonstufen und der Anteil der
        ''' Kanalwerte in Prozent, die um mehr als <see cref="GpuStageCheckStepLimit"/> abweichen.</summary>
        Private Shared Function CompareForGpuCheck(expected As SKBitmap, actual As SKBitmap) As (Worst As Integer, ShareOverLimit As Double)
            Dim a = expected.GetPixelSpan()
            Dim b = actual.GetPixelSpan()
            Dim worst = 0
            Dim over As Long = 0
            For i = 0 To a.Length - 1
                Dim d = Math.Abs(CInt(a(i)) - CInt(b(i)))
                If d > worst Then worst = d
                If d > GpuStageCheckStepLimit Then over += 1
            Next
            Return (worst, If(a.Length = 0, 0.0, over * 100.0 / a.Length))
        End Function

        ''' <summary>Das Rezept, mit dem die Karte in der Selbstpruefung rechnet: dasselbe wie der
        ''' Prozessor, ausser unter <see cref="GpuCheckCardFaultForCheck"/>.</summary>
        Private Shared Function CardRecipeForCheck(adj As ImageAdjustments) As ImageAdjustments
            Dim fault = GpuCheckCardFaultForCheck
            If fault Is Nothing Then Return adj
            Dim copy = adj.Clone()
            fault(copy)
            Return copy
        End Function

        ''' <summary>Pruefschalter: verstellt das Rezept nur fuer die Karte, in Punktkette und
        ''' Umgebungsstufen, als rechnete ein Treiber einen Regler oder eine Fassung falsch. So laesst
        ''' sich je Regler pruefen, dass die Selbstpruefung ihn wirklich sieht. Im Betrieb
        ''' Nothing.</summary>
        Friend Shared GpuCheckCardFaultForCheck As Action(Of ImageAdjustments) = Nothing

        ''' <summary>Pruefschalter fuer den Pruefstand: das Kartenergebnis der Umgebungsstufe mit
        ''' diesem Namen wird in der Selbstpruefung um einen Bildpunkt verschoben, als laese ein
        ''' fehlerhafter Treiber an der falschen Stelle. So laesst sich pruefen, dass die Anwendung
        ''' den Weg dann sperrt. Im Betrieb Nothing.</summary>
        Friend Shared GpuStageCheckFaultForCheck As String = Nothing

        ''' <summary>Pruefschalter: die Umgebungsstufe mit diesem Namen laeuft in der Selbstpruefung
        ''' auf der Karte nicht (ihr Shader liefert keine Flaeche), als fehlte der Karte etwas, das
        ''' nur diese Stufe braucht. Die Karte muss dann nutzbar bleiben und nur diese Stufe auf dem
        ''' Prozessor rechnen. Im Betrieb Nothing.</summary>
        Friend Shared GpuStageCheckNotRunningForCheck As String = Nothing

        ''' <summary>Pruefschalter: das Prozessor-Gegenstueck der Umgebungsstufe mit diesem Namen
        ''' wirft in der Selbstpruefung. Im Betrieb Nothing.</summary>
        Friend Shared GpuStageCheckCpuFaultForCheck As String = Nothing

        Private Shared Sub ShiftPixelsForCheck(bitmap As SKBitmap)
            Dim bytes(bitmap.ByteCount - 1) As Byte
            Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length)
            Dim shifted(bytes.Length - 1) As Byte
            Array.Copy(bytes, 0, shifted, bitmap.BytesPerPixel, bytes.Length - bitmap.BytesPerPixel)
            Marshal.Copy(shifted, 0, bitmap.GetPixels(), shifted.Length)
        End Sub

        ''' <summary>Die Pruefflaeche der Umgebungsstufen: Farbverlauf mit Helligkeitsstufen, harte
        ''' Kanten (Balken und ein Gitter), ein Feld in sattem Blau, festes Rauschen fuer Rauschminderung und Schaerfe und
        ''' unten ein halbdurchsichtiger Streifen fuer die Vormultiplikation, darin ein ganz
        ''' durchsichtiges Feld (Raender zur Transparenz).</summary>
        Private Shared Function BuildGpuStageCheckImage() As SKBitmap
            Const W = 256, H = 160
            Dim bmp As New SKBitmap(New SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul))
            Dim pixels(W * H - 1) As SKColor
            Dim rnd As New Random(17)
            For y = 0 To H - 1
                For x = 0 To W - 1
                    ' In der Mitte kraeftiges Farbrauschen, wie es die Rauschminderungen vorfinden.
                    Dim noisy = y >= 48 AndAlso y < 112
                    Dim light = 10 + (y \ 32) * 18 + If(((x \ 16) + (y \ 16)) Mod 2 = 0, 0, 8) + rnd.Next(6)
                    Dim c = SKColor.FromHsl(x * 360.0F / W, 20 + (y Mod 32) * 2.0F, Math.Min(95, light))
                    If (x \ 32) Mod 4 = 3 AndAlso y < 128 Then c = If(y Mod 2 = 0, New SKColor(250, 248, 240), New SKColor(12, 14, 20))
                    If noisy AndAlso x < 48 Then c = New SKColor(20, 30, 190)
                    If noisy Then
                        c = New SKColor(CByte(Math.Max(0, Math.Min(255, CInt(c.Red) + rnd.Next(-25, 26)))),
                                        CByte(Math.Max(0, Math.Min(255, CInt(c.Green) + rnd.Next(-15, 16)))),
                                        CByte(Math.Max(0, Math.Min(255, CInt(c.Blue) + rnd.Next(-25, 26)))))
                    End If
                    Dim alpha = If(y >= 128, CByte(60 + (x Mod 180)), CByte(255))
                    If y >= 140 AndAlso x >= 200 Then alpha = 0
                    pixels(y * W + x) = c.WithAlpha(alpha)
                Next
            Next
            bmp.Pixels = pixels
            Return bmp
        End Function

        ''' <summary>Ein dunkles Bild mit hellen Baendern in Orange, Haut und Blau: nur dort senken die
        ''' Lichter weit genug, dass die Buntheit abgesenkter warmer Toene
        ''' (<see cref="ImageAdjustments.HighlightsChromaVersion"/>) rechnet, und nur grosse fast
        ''' schwarze Flaechen heben die Tiefen als Verstaerkung.</summary>
        Private Shared Function BuildDarkGpuCheckImage() As SKBitmap
            Const W = 240, H = 160, BandRows = 16
            Dim tints = {(R:=1.0, G:=0.72, B:=0.42), (R:=1.0, G:=0.8, B:=0.68), (R:=0.62, G:=0.78, B:=1.0)}
            Dim bmp As New SKBitmap(New SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul))
            Dim pixels(W * H - 1) As SKColor
            For y = 0 To H - 1
                For x = 0 To W - 1
                    Dim dark = y \ BandRows >= tints.Length
                    Dim tint = If(dark, (R:=1.0, G:=0.9, B:=0.8), tints(Math.Min(tints.Length - 1, y \ BandRows)))
                    Dim v = If(dark, 4 + (x * 7 + y * 13) Mod 24, 20 + 235.0 * x / (W - 1))
                    pixels(y * W + x) = New SKColor(CByte(v * tint.R), CByte(v * tint.G), CByte(v * tint.B))
                Next
            Next
            bmp.Pixels = pixels
            Return bmp
        End Function

        Private Shared Function BuildGpuCheckImage() As SKBitmap
            Const W = 360, H = 200
            Dim bmp As New SKBitmap(New SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul))
            Dim pixels(W * H - 1) As SKColor
            For y = 0 To H - 1
                For x = 0 To W - 1
                    Dim light = 4 + (y \ 50) * 22 + (y Mod 7)
                    ' Eine fast schwarze Flaeche fuer die gehobenen Tiefen.
                    If y < 50 AndAlso x >= 240 Then light = 1 + (y Mod 4)
                    Dim c = SKColor.FromHsl(x, 15 + (y Mod 50) * 1.7F, light)
                    Dim alpha = If(y >= 150, CByte(40 + (x Mod 200)), CByte(255))
                    pixels(y * W + x) = c.WithAlpha(alpha)
                Next
            Next
            bmp.Pixels = pixels
            Return bmp
        End Function

        Private Const ShaderTableWidth As Integer = PointOpTableSize ' 4097
        Private Const RowToLinear As Integer = 0
        Private Const RowToGamma As Integer = 1
        Private Const RowNegR As Integer = 2
        Private Const RowNegG As Integer = 3
        Private Const RowNegB As Integer = 4
        Private Const RowScalarR As Integer = 5
        Private Const RowScalarG As Integer = 6
        Private Const RowScalarB As Integer = 7
        Private Const RowToneBefore As Integer = 8
        Private Const RowToneZones As Integer = 9
        Private Const RowLumCurve As Integer = 10
        Private Const RowHslHue As Integer = 11
        Private Const RowHslSat As Integer = 12
        Private Const RowHslLum As Integer = 13
        Private Const RowVibranceHue As Integer = 14
        Private Const RowLocalZones As Integer = 15
        Private Const RowLocalDetail As Integer = 16
        Private Const RowLocalColor As Integer = 17
        Private Const RowRawStageTone As Integer = 18
        Private Const RowRawShadow As Integer = 19
        Private Const RowToneChroma As Integer = 20
        ' Nur mit dem Farbmischer im ProPhoto-HSV (chain.HslReference gesetzt): die Entsaettigung der
        ' Baender auf dem alten Weg. Die Zeilen 11 und 12 tragen dann Farbton und Saettigung ueber dem
        ' Farbton im ProPhoto-HSV, Zeile 13 die Luminanz des alten Wegs.
        Private Const RowHslDownSat As Integer = 21
        ' Weissabgleich auf der Rampe (chain.WhiteBalanceRampIn und RampOut, ab Modell 4 bei RAW).
        Private Const RowWbRampIn As Integer = 22
        Private Const RowWbRampOut As Integer = 23
        ' Die Hauptkurve nach der RGBTone-Regel (chain.MelissaMaster), nur mit useMaster.
        Private Const RowMelissaMaster As Integer = 24
        ' Der oertliche Hub der Lichter allein (chain.LocalHighlightShift), nur mit useLocalHighlight.
        Private Const RowLocalHighlight As Integer = 25
        ' Gehobene Tiefen als Verstaerkung (chain.LocalShadowGain und LocalShadowGainWeight), nur mit useShadowGain.
        Private Const RowShadowGain As Integer = 26
        Private Const RowShadowGainWeight As Integer = 27
        ' Vorgriff in der Fassung 1 der Farbe heller Flaechen (chain.RawStageJointTables), nur mit useJoint.
        Private Const RowJointLow As Integer = 28
        Private Const RowJointGain As Integer = 29
        Private Const RowJointTone As Integer = 30
        ' Der Hub der Lichter allein fuer die Mitteltoene (chain.MidtonesHighlightLift), nur mit useMidtones.
        Private Const RowMidHighlightLift As Integer = 31
        ' Saettigung vor der Tonkurve (ImageProcessorSaturation.vb), nur mit useSat: zurueck vor die Kurve und wieder hindurch.
        Private Const RowSaturationIn As Integer = 32
        Private Const RowSaturationOut As Integer = 33
        Private Const ShaderTableRows As Integer = 34

        Private Shared _pointOpEffect As SKRuntimeEffect
        Private Shared ReadOnly _pointOpEffectLock As New Object()
        Private Shared _lastGpuFallbackReason As String = ""

        ''' <summary>Kann der Shader diese Kette rechnen? Liefert sonst den Grund (fuer das
        ''' Diagnoseprotokoll).</summary>
        Friend Shared Function CanRunPointOpChainShader(source As SKBitmap, chain As PointOpChain, ByRef reason As String) As Boolean
            reason = ""
            If source Is Nothing Then reason = "keine Quelle" : Return False
            If source.ColorType <> SKColorType.Bgra8888 AndAlso source.ColorType <> SKColorType.Rgba8888 Then
                reason = $"Pixelformat {source.ColorType}" : Return False
            End If
            If source.AlphaType = SKAlphaType.Unpremul Then reason = "nicht vormultiplizierte Quelle" : Return False
            If chain.PointColors IsNot Nothing AndAlso chain.PointColors.Length > PointColorSwatch.MaxSwatches Then
                reason = "mehr Farbfelder der Punktfarbe als der Shader kennt" : Return False
            End If
            If chain.CubeTable IsNot Nothing AndAlso chain.CubeSize * chain.CubeSize > 16384 Then
                reason = $"Cube-LUT mit {chain.CubeSize} Stufen" : Return False
            End If
            If chain.HslReference IsNot Nothing AndAlso (MixerProPhotoEncoding <> 0 OrElse Not MixerProPhotoLumFromHsl) Then
                reason = "Farbmischer im ProPhoto-HSV mit Messschalter ohne Shader" : Return False
            End If
            Return True
        End Function

        ''' <summary>Die Punktkette auf der Grafikkarte, wenn die Einstellung an ist, die Karte
        ''' bereitsteht, die Selbstpruefung bestanden ist und der Shader die Kette kann. Sonst
        ''' Nothing, und der Aufrufer rechnet auf dem Prozessor.</summary>
        Private Shared Function TryRunPointOpChainOnGpu(source As SKBitmap, chain As PointOpChain) As SKBitmap
            ' Darf das Ergebnis auf der Karte bleiben (ImageProcessorGpuChain.vb)? Nur fuer genau
            ' diesen Aufruf; eine Punktkette weiter innen liest wie bisher zurueck.
            Dim mayDefer = _pointChainMayDefer AndAlso Not DetailStageShadersOnRaster
            _pointChainMayDefer = False
            ' Das Ergebnis des Farbrauschens auf der Karte, wenn es genau diese Quelle ist.
            Dim noiseTexture = TakeColorNoiseHandover(source)
            Try
                Return TryRunPointOpChainOnGpuCore(source, chain, mayDefer, noiseTexture)
            Finally
                If noiseTexture IsNot Nothing Then DisposeImageOnGpu(noiseTexture)
            End Try
        End Function

        Private Shared Function TryRunPointOpChainOnGpuCore(source As SKBitmap, chain As PointOpChain, mayDefer As Boolean,
                                                            ByRef noiseTexture As SKImage) As SKBitmap
            If Not GpuImageService.Enabled OrElse _gpuForcedOffOnThisThread Then Return Nothing
            If Not WorthGpu(source) Then Return Nothing
            Dim reason As String = Nothing
            If Not CanRunPointOpChainShader(source, chain, reason) Then
                NoteGpuFallback("Punktkette, Stufe ohne Shader: " & reason)
                Return Nothing
            End If
            If Not GpuImageService.IsAvailable Then
                NoteGpuFallback("Punktkette, Grafikkarte nicht bereit: " & GpuImageService.FailureReason)
                Return Nothing
            End If
            ' Vor dem ersten echten Bild einmal gegen den Prozessor rechnen. In der Anwendung wartet
            ' das nicht: bis die Pruefung im Hintergrund durch ist, rechnet der Prozessor.
            EnsureGpuChecked()
            If LastGpuCheck.State <> GpuCheckState.Works Then
                NoteGpuFallback(GpuCheckFallbackReason("Punktkette"))
                Return Nothing
            End If
            ' Die oertliche Basis auf DIESEM Faden: ihr Bezug (_localToneReferenceEdge) ist je
            ' Faden gesetzt, auf dem GPU-Faden stuende er auf 0.
            ' Das Raster entsteht hier; geglaettet wird aus dem Zwischenspeicher, sonst auf der Karte
            ' (SmoothLocalToneBaseOnGpu), und nur wo die nicht kann, auf dem Prozessor. Die Basis fuer
            ' die Karte traegt dann nur Lage und Groesse; ihre Werte entstehen im Auftrag.
            Dim localBase As LocalToneBase = Nothing
            Dim gpuGrid As LocalToneGrid = Nothing
            If ChainNeedsLocalBase(chain) Then
                Dim edge = _localToneReferenceEdge
                Dim grid = PerformanceTraceService.Measure("Pixel: Punktkette, oertliche Basis",
                                                           Function() BuildLocalToneGridFor(source, chain, edge))
                If grid IsNot Nothing Then
                    localBase = LocalToneBaseFromGrid(grid, allowSmoothing:=False)
                    If localBase Is Nothing AndAlso LocalBaseFitsGpu(grid) Then
                        gpuGrid = grid
                        localBase = LocalToneBaseStubFor(grid)
                    ElseIf localBase Is Nothing Then
                        localBase = PerformanceTraceService.Measure("Pixel: Punktkette, oertliche Basis",
                                                                    Function() LocalToneBaseFromGrid(grid, allowSmoothing:=True))
                    End If
                    ' Die Fuehrungsebene der Mitteltoene aus demselben Raster, an der Basis oder am
                    ' Platzhalter; das Glaetten auf der Karte nimmt sie vom Raster mit.
                    AttachMidtonesGuide(chain, grid, localBase)
                End If
            End If
            ReleasePointOpHandover()
            ' Bild und zurueckgehaltene Flaeche kommen ZUSAMMEN als Ergebnis zurueck: kehrt der
            ' Auftrag erst nach Ablauf der Frist zurueck, gibt der Dienst beide auf dem GPU-Faden frei.
            Dim rendered As (Bitmap As SKBitmap, Surface As SKSurface, NeedsUpload As Boolean) = Nothing
            ' DAS AUSGANGSBILD BLEIBT AUF DER KARTE (Weg 4), solange sein Inhalt derselbe ist: der
            ' Schluessel kommt aus dem Zwischenspeicher nach Geometrie und Farbrauschen
            ' (_pointChainSourceKey, gesetzt in ProcessBitmapBaseBeforeMaskedLayers). Gemessen kostete
            ' ein Render der Punktkette 57 ms, davon Kopie 13 und Hochladen 18, das Rechnen 4.
            ' Beim Ziehen an Belichtung oder Farbe aendert sich das Ausgangsbild nicht; dann
            ' entfallen Hochladen und, ohne Fuehrung des Farbmischers, auch die Kopie.
            Dim key = _pointChainSourceKey
            Dim needsGuide = chain.Hsl IsNot Nothing
            Dim tryResident = key IsNot Nothing AndAlso ResidentPointSourceMatches(key)
            ' Liegt das Ergebnis des Farbrauschens noch auf der Karte, rechnet die Kette darauf: kein
            ' Hochladen, keine Kopie (ausser fuer die Fuehrung des Farbmischers). Mit Namen wird es
            ' zugleich die gemerkte Textur der Punktkette.
            Dim fromNoise = noiseTexture IsNot Nothing AndAlso Not tryResident
            Dim snapshot As SKImage = Nothing
            If (Not tryResident AndAlso Not fromNoise) OrElse needsGuide Then
                snapshot = PerformanceTraceService.Measure("Pixel: Punktkette, Kopie fuer die Karte", Function() SnapshotForGpu(source))
            End If
            Dim info = source.Info
            Dim handed = If(fromNoise, noiseTexture, Nothing)
            If fromNoise Then noiseTexture = Nothing
            Dim ran = PerformanceTraceService.Measure("Pixel: Punktkette (Grafikkarte)",
                Function() RunPointChainOnGpu(snapshot, info, chain, localBase, gpuGrid, key, tryResident, rendered, Not mayDefer, handed))
            If ran AndAlso rendered.NeedsUpload Then
                ' Die gemerkte Textur war inzwischen eine andere: noch einmal mit Kopie.
                snapshot = SnapshotForGpu(source)
                ran = RunPointChainOnGpu(snapshot, info, chain, localBase, gpuGrid, key, False, rendered, Not mayDefer, Nothing)
            End If
            If Not ran Then
                NoteGpuFallback("Punktkette, Lauf auf der Grafikkarte gescheitert (Fehlerdatei)")
                Return Nothing
            End If
            Dim result = rendered.Bitmap
            Dim kept = rendered.Surface
            If mayDefer AndAlso result Is Nothing AndAlso kept IsNot Nothing Then
                ' DAS ERGEBNIS BLEIBT AUF DER KARTE: zurueck geht ein ausstehendes Bild, gelesen wird
                ' erst, wenn eine Stufe es auf dem Prozessor braucht (ImageProcessorGpuChain.vb).
                ' Geprueft wird das Ergebnis beim Zuruecklesen gegen die Stichproben dieses Eingangs.
                Dim placeholder = NewGpuPending(info, SampleForGpuResult(source), Nothing)
                _pointOpHandoverBitmap = placeholder
                _pointOpHandoverSurface = kept
                Return placeholder
            End If
            If Not AcceptGpuResult(JudgeGpuResult(SampleForGpuResult(source), result), "Punktkette") Then
                result?.Dispose()
                If kept IsNot Nothing Then DisposeOnGpu(kept)
                Return Nothing
            End If
            ' Die Flaeche bleibt fuer die Umgebungsstufen liegen, die meist gleich danach mit genau
            ' diesem Bild beginnen: das Hochladen dort faellt dann weg.
            _pointOpHandoverBitmap = result
            _pointOpHandoverSurface = kept
            Return result
        End Function

        ''' <summary>Die Basisschicht fuer oertliche Lichter und Tiefen, gebaut wie in
        ''' RunPointOpChain auf dem Prozessor. Sie ist ein Raster von hoechstens
        ''' LocalToneGridEdge Punkten an der langen Kante; der Shader liest es als kleine Textur.
        ''' Nothing ohne oertliche Zonen.</summary>
        Private Shared Function BuildLocalToneBaseFor(source As SKBitmap, chain As PointOpChain) As LocalToneBase
            If Not ChainNeedsLocalBase(chain) Then Return Nothing
            Dim srcBuf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            If Not TryRentRgbaLikeBuffer(source, srcBuf, length, stride, ri, gi, bi, ai) Then Return Nothing
            Try
                Dim edge = _localToneReferenceEdge
                Return PerformanceTraceService.Measure("Pixel: Punktkette, oertliche Basis",
                    Function() BuildLocalToneBase(srcBuf, stride, source.Width, source.Height, ri, gi, bi, ai,
                                                  source.AlphaType = SKAlphaType.Premul, chain, edge))
            Finally
                ReturnPooledBuffer(srcBuf)
            End Try
        End Function

        ''' <summary>Die Fuehrung des Farbmischers als Bild fuer den Shader (BuildMixerGuide), sonst ein
        ''' einzelner durchsichtiger Punkt: der Shader braucht immer ein Kind, und an der Groesse
        ''' erkennt PointOpShader, ob es eine Fuehrung ist.</summary>
        Private Shared Function BuildGuideImage(source As SKImage, chain As PointOpChain) As SKImage
            Using guide = BuildMixerGuide(source, chain)
                If guide IsNot Nothing Then Return SKImage.FromBitmap(guide)
            End Using
            Using placeholder = New SKBitmap(New SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul))
                placeholder.Erase(SKColors.Transparent)
                Return SKImage.FromBitmap(placeholder)
            End Using
        End Function

        ''' <summary>Das Raster der Basis als Bild: drei Bloecke uebereinander (A, B, geglaettetes
        ''' Grau), je Wert zwei Kanaele wie bei den Tabellen. Ohne Basis ein Bildpunkt, damit der
        ''' Shader immer ein Kind hat.</summary>
        Private Shared Function BuildLocalBaseImage(localBase As LocalToneBase) As SKImage
            Dim w = If(localBase Is Nothing, 1, localBase.Width)
            Dim h = If(localBase Is Nothing, 1, localBase.Height)
            ' Die Wandlung in halbe Gleitkomma kostete gemessen rund 30 ms je Bild (Raster mit 1024
            ' Feldern lange Kante). Die Basis bleibt beim Ziehen vieler Regler dieselbe
            ' (FindLocalToneBase), deshalb liegen die Werte an ihr und werden nur einmal gewandelt.
            Dim data = If(localBase Is Nothing, EncodeLocalBase(1, 1, Nothing),
                          PerformanceTraceService.Measure("Pixel: local base as half floats for the GPU",
                                                          Function() localBase.ShaderValues(AddressOf EncodeLocalBase)))
            Dim blockCount = data.Length \ Math.Max(1, w * h * 4)
            Using bitmap = New SKBitmap(New SKImageInfo(w, h * blockCount, SKColorType.RgbaF16, SKAlphaType.Premul))
                Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ''' <summary>Laengster ganzer Radius, den die Kastenmittel auf der Karte koennen. Beim Raster
        ''' mit 1024 Feldern liegt der Radius der Basis bei rund 10, der der Glaettung darunter.</summary>
        Private Const LocalBaseGpuMaxRadius As Integer = 32

        ''' <summary>Kann die Karte dieses Raster glaetten? Nur deckend (sonst mitteln die
        ''' Kastenmittel nach Deckung gewichtet) und mit Radien im Rahmen der Shader-Schleife.</summary>
        Friend Shared Function LocalBaseFitsGpu(grid As LocalToneGrid) As Boolean
            If grid Is Nothing OrElse grid.Width <= 0 OrElse grid.Height <= 0 Then Return False
            ' Die Farbe der Umgebung (gehobene Tiefen) glaettet die Karte seit Schritt 2 des Plans
            ' GRAFIKKARTE_UND_PROZESSOR.md mit: auf dem Prozessor kostete sie im Rahmen der
            ' Kartenanzeige gemessen rund 56 ms je Schritt (Kante 2048), fast den ganzen Rahmenbau.
            If Math.Floor(grid.Radius) > LocalBaseGpuMaxRadius OrElse Math.Floor(grid.SmoothRadius) > LocalBaseGpuMaxRadius Then Return False
            Return grid.IsOpaque
        End Function

        ''' <summary>Der Platzhalter der Basis fuer die Karte, wenn erst der Auftrag glaettet: nur Lage,
        ''' Groesse und ob die Farbe der Umgebung mitkommt.</summary>
        Friend Shared Function LocalToneBaseStubFor(grid As LocalToneGrid) As LocalToneBase
            Return New LocalToneBase With {
                .Width = grid.Width, .Height = grid.Height, .StepSize = grid.StepSize,
                .OriginX = grid.OriginX, .OriginY = grid.OriginY, .SurroundOnGpu = grid.ColorR IsNot Nothing,
                .RestoreOnGpu = grid.RestoreR IsNot Nothing,
                .RestoreBlock = If(grid.RestoreR Is Nothing, -1, LocalToneBase.RestoreBlockFor(grid.ColorR IsNot Nothing, grid.RestoreSharesColor))}
        End Function

        ''' <summary>Das Glaetten der Basis (SmoothLocalToneBase) auf der Karte, und gleich im Format,
        ''' das der Shader der Punktkette liest: drei Bloecke untereinander (A, B, geglaettetes Grau),
        ''' je Wert grob und Rest in Rot und Gruen. Auf dem Prozessor kosteten die sieben Kastenmittel
        ''' bei 2048 Punkten rund 24 ms, das Wandeln in halbe Gleitkomma 4 ms und das Hochladen der
        ''' drei Bloecke noch einmal einige; hier geht nur das Raster hinauf.
        '''
        ''' Jeder Zwischenwert steht als grob plus Rest in zwei Kanaelen einer Flaeche in halber
        ''' Gleitkomma: Skia liefert ein Kind als half4, und auf Karten, die half wirklich mit 16 Bit
        ''' rechnen (Apple), bliebe von einem einzelnen Kanal zu wenig. So traegt jeder Wert rund
        ''' 21 Bit. Gerechnet wird in Gleitkomma statt Double; die Kastenmittel folgen derselben
        ''' Randregel (FractionalWindowMean): ueber die vorhandenen Punkte gemittelt, die Bruchteil-
        ''' Punkte zaehlen nur, wenn sie im Raster liegen. Ohne GRContext (Pruefmodus) dieselben
        ''' Shader ueber Skia auf dem Prozessor. Nothing, wenn eine Flaeche nicht anlegbar ist; der
        ''' Aufrufer glaettet dann auf dem Prozessor.</summary>
        Friend Shared Function SmoothLocalToneBaseOnGpu(gr As GRContext, grid As LocalToneGrid) As SKImage
            If Not LocalBaseFitsGpu(grid) Then Return Nothing
            Dim w = grid.Width, h = grid.Height
            Dim made As New List(Of IDisposable)()
            Try
                ' Die Farbe der Umgebung (gehobene Tiefen) und dahinter die Farbe des Restores der
                ' Tonstufe, wenn sie eigene Felder hat; teilt sie die der gehobenen Tiefen, liest der
                ' Shader deren Bloecke (LocalToneBase.RestoreBlock).
                Dim fields As New List(Of Single()) From {grid.Gray}
                If grid.ColorR IsNot Nothing Then fields.AddRange({grid.ColorR, grid.ColorG, grid.ColorB})
                If grid.RestoreR IsNot Nothing AndAlso Not grid.RestoreSharesColor Then fields.AddRange({grid.RestoreR, grid.RestoreG, grid.RestoreB})
                Dim channelCount = fields.Count - 1
                ' Die Fuehrungsebene der Mitteltoene entsteht auf dem Prozessor aus demselben Raster
                ' (AttachMidtonesGuide) und geht ungeglaettet als letzter Block mit hinauf.
                If grid.Midtones IsNot Nothing Then fields.Add(grid.Midtones.Plane)
                Dim images = UploadHalfPairs(gr, fields, w, h, made)
                If images Is Nothing Then Return Nothing
                Return SmoothLocalBaseImages(gr, w, h, grid.Radius, grid.SmoothRadius, images(0), images.GetRange(1, channelCount),
                                             If(grid.Midtones IsNot Nothing, images(images.Count - 1), Nothing))
            Finally
                For Each item In made
                    item.Dispose()
                Next
            End Try
        End Function

        ''' <summary>Das Glaetten der Basis aus Feldern, die schon auf der Karte liegen (grob plus Rest
        ''' wie EncodeHalfPairs): <paramref name="grayImage"/> das Grau, <paramref name="channelImages"/>
        ''' die Farbkanaele in der Reihenfolge ihrer Bloecke. Ohne Grau (Nothing) bleiben die Bloecke A,
        ''' B und geglaettetes Grau leer: die Kette liest sie nur mit oertlichen Tonzonen, der Restore der
        ''' Tonstufe allein nur seine Farbe. Die Eingaben gehoeren dem Aufrufer.</summary>
        Private Shared Function SmoothLocalBaseImages(gr As GRContext, w As Integer, h As Integer, gridRadius As Double,
                                                      smoothRadius As Double, grayImage As SKImage,
                                                      channelImages As IList(Of SKImage),
                                                      Optional midtonesImage As SKImage = Nothing) As SKImage
            Dim made As New List(Of IDisposable)()
            Try
                Dim box = StageEffect("LocalBaseBox", LocalBaseShaderCommon & LocalBaseBoxShader)
                Dim coef = StageEffect("LocalBaseCoef", LocalBaseShaderCommon & LocalBaseCoefShader)

                Dim draw = Function(effect As SKRuntimeEffect, uniforms As SKRuntimeEffectUniforms, width As Integer, height As Integer,
                                    children As (Name As String, Image As SKImage)()) As SKImage
                               Dim surface = NewHalfFloatSurface(gr, width, height)
                               If surface Is Nothing Then Return Nothing
                               made.Add(surface)
                               Dim parts = New List(Of SKShader)()
                               Try
                                   Dim childSet = New SKRuntimeEffectChildren(effect)
                                   For Each child In children
                                       Dim part = child.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                                                                       New SKSamplingOptions(SKFilterMode.Nearest))
                                       parts.Add(part)
                                       childSet(child.Name) = part
                                   Next
                                   Using shader = effect.ToShader(uniforms, childSet),
                                         paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                       surface.Canvas.DrawRect(0, 0, width, height, paint)
                                   End Using
                               Finally
                                   For Each part In parts
                                       part.Dispose()
                                   Next
                               End Try
                               Dim snapshot = surface.Snapshot()
                               made.Add(snapshot)
                               Return snapshot
                           End Function
                Dim boxPass = Function(source As SKImage, horizontal As Boolean, radius As Double, square As Boolean) As SKImage
                                  If source Is Nothing Then Return Nothing
                                  Dim whole = Math.Floor(Math.Max(0.0, radius))
                                  Dim u = New SKRuntimeEffectUniforms(box)
                                  u("horizontal") = If(horizontal, 1.0F, 0.0F)
                                  u("whole") = CSng(whole)
                                  u("part") = CSng(Math.Max(0.0, radius) - whole)
                                  u("count") = CSng(If(horizontal, w, h))
                                  u("squareIn") = If(square, 1.0F, 0.0F)
                                  Return draw(box, u, w, h, {("src", source)})
                              End Function
                ' Zeilen, dann Spalten, wie FractionalBoxMean.
                Dim boxMean = Function(source As SKImage, radius As Double, square As Boolean) As SKImage
                                  Return boxPass(boxPass(source, True, radius, square), False, radius, False)
                              End Function
                Dim coefficient = Function(meanImage As SKImage, meanSquareImage As SKImage, wantB As Boolean) As SKImage
                                      If meanImage Is Nothing OrElse meanSquareImage Is Nothing Then Return Nothing
                                      Dim u = New SKRuntimeEffectUniforms(coef)
                                      u("epsilon") = LocalToneEpsilon
                                      u("wantB") = If(wantB, 1.0F, 0.0F)
                                      Return draw(coef, u, w, h, {("meanTex", meanImage), ("meanSqTex", meanSquareImage)})
                                  End Function

                Dim smoothThrice = Function(values As SKImage) As SKImage
                                       Dim s = values
                                       For pass = 1 To 3
                                           s = boxMean(s, smoothRadius, False)
                                       Next
                                       Return s
                                   End Function
                Dim meanA As SKImage = Nothing, meanB As SKImage = Nothing, smooth As SKImage = Nothing
                If grayImage IsNot Nothing Then
                    Dim mean = boxMean(grayImage, gridRadius, False)
                    Dim meanSquare = boxMean(grayImage, gridRadius, True)
                    meanA = boxMean(coefficient(mean, meanSquare, False), gridRadius, False)
                    meanB = boxMean(coefficient(mean, meanSquare, True), gridRadius, False)
                    smooth = smoothThrice(grayImage)
                    If meanA Is Nothing OrElse meanB Is Nothing OrElse smooth Is Nothing Then Return Nothing
                End If

                ' Die Farben (gehobene Tiefen, Restore der Tonstufe): je Kanal dieselbe Glaettung wie
                ' das Grau, wie SmoothSurroundColor; je drei Bloecke mehr.
                Dim colorBlocks As New List(Of SKImage)()
                For Each channelImage In channelImages
                    Dim smoothed = smoothThrice(channelImage)
                    If smoothed Is Nothing Then Return Nothing
                    colorBlocks.Add(smoothed)
                Next

                ' Die Bloecke untereinander, Wert fuer Wert kopiert.
                ' Die Fuehrungsebene der Mitteltoene ungeglaettet als letzter Block (MidtonesBlock).
                Dim blockCount = 3 + colorBlocks.Count + If(midtonesImage IsNot Nothing, 1, 0)
                Dim result = NewHalfFloatSurface(gr, w, h * blockCount)
                If result Is Nothing Then Return Nothing
                made.Add(result)
                Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                    If grayImage Is Nothing Then
                        result.Canvas.Clear(SKColors.Transparent)
                    Else
                        result.Canvas.DrawImage(meanA, 0, 0, paint)
                        result.Canvas.DrawImage(meanB, 0, h, paint)
                        result.Canvas.DrawImage(smooth, 0, 2 * h, paint)
                    End If
                    For i = 0 To colorBlocks.Count - 1
                        result.Canvas.DrawImage(colorBlocks(i), 0, (3 + i) * h, paint)
                    Next
                    If midtonesImage IsNot Nothing Then result.Canvas.DrawImage(midtonesImage, 0, (3 + colorBlocks.Count) * h, paint)
                End Using
                Return result.Snapshot()
            Finally
                For Each item In made
                    item.Dispose()
                Next
            End Try
        End Function

        Private Shared Function NewHalfFloatSurface(gr As GRContext, width As Integer, height As Integer) As SKSurface
            Dim info = New SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul)
            Return If(gr Is Nothing, SKSurface.Create(info), SKSurface.Create(gr, False, info))
        End Function

        ''' <summary>Fuer den Pruefstand: die Felder immer mit vier Kanaelen hinaufgeben, wie auf einer
        ''' Karte ohne das schmale Format.</summary>
        Friend Shared LocalBaseWideUploadOnly As Boolean

        ''' <summary>Felder des Rasters als grob plus Rest in halber Gleitkomma (Rot und Gruen): auf der
        ''' Karte Texturen, ohne Kontext (Pruefmodus) Bilder im Speicher, in der Reihenfolge der Felder.
        ''' Sie kommen in <paramref name="made"/> und gehoeren dem Aufrufer. Nothing, wenn eine nicht
        ''' anlegbar ist.
        '''
        ''' Hinauf geht nur, was der Shader liest: zwei Kanaele. Kann die Karte dieses Format nicht,
        ''' gehen vier hinauf, mit denselben Werten; Skia wandelte sonst still in 8 Bit je Kanal, das
        ''' faengt auch der Blick auf die fertige Textur ab. Gewandelt wird in gemieteten Puffern, die
        ''' bis zur Rueckgabe nur dieser Aufruf hat (Renderfaden und Bilddienst rechnen gleichzeitig),
        ''' und Skia liest direkt daraus. Zurueck gehen sie erst, wenn ToTextureImage zurueckgekehrt ist:
        ''' mit einem Kontext legt es die Textur sofort an und uebergibt dem Treiber die Bildpunkte
        ''' dabei; danach liest die Karte nicht mehr aus diesem Speicher.</summary>
        Private Shared Function UploadHalfPairs(gr As GRContext, fields As IReadOnlyList(Of Single()), w As Integer, h As Integer,
                                                made As List(Of IDisposable)) As List(Of SKImage)
            If gr IsNot Nothing AndAlso Not LocalBaseWideUploadOnly AndAlso gr.GetMaxSurfaceSampleCount(SKColorType.RgF16) > 0 Then
                Dim narrow = UploadHalfPairsAs(gr, fields, New SKImageInfo(w, h, SKColorType.RgF16, SKAlphaType.Opaque), 2, made)
                If narrow IsNot Nothing Then Return narrow
            End If
            Return UploadHalfPairsAs(gr, fields, New SKImageInfo(w, h, SKColorType.RgbaF16, SKAlphaType.Premul), 4, made)
        End Function

        ''' <summary>Alle Felder in einem Format; Nothing, wenn die Karte es nicht annimmt.</summary>
        Private Shared Function UploadHalfPairsAs(gr As GRContext, fields As IReadOnlyList(Of Single()), info As SKImageInfo,
                                                  channels As Integer, made As List(Of IDisposable)) As List(Of SKImage)
            Dim buffers = New Short(fields.Count - 1)() {}
            Try
                For i = 0 To fields.Count - 1
                    buffers(i) = PlanePool(Of Short).Rent(info.Width * info.Height * channels)
                Next
                EncodeHalfPairs(fields, buffers, info.Width, info.Height, channels)
                Dim images As New List(Of SKImage)()
                For Each buffer In buffers
                    Dim image As SKImage
                    Dim pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned)
                    Try
                        If gr Is Nothing Then
                            image = SKImage.FromPixelCopy(info, pinned.AddrOfPinnedObject(), info.RowBytes)
                        Else
                            Using raster = SKImage.FromPixels(info, pinned.AddrOfPinnedObject(), info.RowBytes)
                                image = raster?.ToTextureImage(gr)
                            End Using
                        End If
                    Finally
                        pinned.Free()
                    End Try
                    If image Is Nothing Then Return Nothing
                    made.Add(image)
                    If image.ColorType <> info.ColorType Then Return Nothing
                    images.Add(image)
                Next
                Return images
            Finally
                For Each buffer In buffers
                    PlanePool(Of Short).Return(buffer)
                Next
            End Try
        End Function

        ''' <summary>Werte als grob plus Rest in halber Gleitkomma (Rot und Gruen), auf die naechste halbe
        ''' Gleitkommazahl gerundet wie EncodeLocalBase (siehe encodeValue). Mit vier Kanaelen kommen
        ''' Blau 0 und Alpha 1 dazu. Die Puffer sind gemietet und nicht leer, also wird jeder Kanal
        ''' geschrieben. Alle Felder in einem Durchgang: je Feld einer kostete durch das Anlaufen der
        ''' Faeden gemessen rund die Haelfte mehr.</summary>
        Private Shared Sub EncodeHalfPairs(fields As IReadOnlyList(Of Single()), buffers As Short()(), w As Integer, h As Integer,
                                           channels As Integer)
            Dim one = BitConverter.HalfToInt16Bits(CType(1.0F, Half))
            Parallel.For(0, fields.Count * h,
                Sub(fieldRow)
                    Dim values = fields(fieldRow \ h)
                    Dim data = buffers(fieldRow \ h)
                    Dim first = (fieldRow Mod h) * w
                    For i = first To first + w - 1
                        Dim v = values(i)
                        Dim hi = CType(v, Half)
                        Dim o = i * channels
                        data(o) = BitConverter.HalfToInt16Bits(hi)
                        data(o + 1) = BitConverter.HalfToInt16Bits(CType(v - CSng(hi), Half))
                        If channels = 4 Then
                            data(o + 2) = 0
                            data(o + 3) = one
                        End If
                    Next
                End Sub)
        End Sub

        ''' <summary>Lesen und Schreiben eines Werts als grob plus Rest. Grob wird auf eine Zahl
        ''' gerundet, die halbe Gleitkomma genau traegt (11 Bit Mantisse), damit der Rest auch dann
        ''' stimmt, wenn die Karte half wie float rechnet und erst die Flaeche auf 16 Bit rundet.
        ''' Auf die NAECHSTE Zahl, nicht abgerundet: gemessen wich mit Abrunden das Endbild in 0,13 %
        ''' der Werte um mehr als eine Stufe ab statt in 0,001 %, bei gleich genauen Basiswerten (der
        ''' grosse Rest leidet unter dem bilinearen Lesen in halber Gleitkomma im Shader).</summary>
        Private Const LocalBaseShaderCommon As String = "
float decodeValue(half4 t) {
    return float(t.r) + float(t.g);
}
half4 encodeValue(float v) {
    float a = abs(v);
    float hi = 0.0;
    if (a > 0.0) {
        float e = floor(log2(a));
        if (a / exp2(e) >= 2.0) e += 1.0;
        if (a / exp2(e) < 1.0) e -= 1.0;
        float s = max(exp2(e - 10.0), exp2(-24.0));
        hi = floor(v / s + 0.5) * s;
    }
    return half4(half(hi), half(v - hi), 0.0, 1.0);
}
"

        ''' <summary>Ein gebrochenes Kastenmittel in einer Richtung, wie FractionalWindowMean.</summary>
        Private Const LocalBaseBoxShader As String = "
uniform shader src;
uniform float horizontal;
uniform float whole;
uniform float part;
uniform float count;
uniform float squareIn;
float valueAt(float2 p, float idx) {
    float2 q = horizontal > 0.5 ? float2(idx + 0.5, p.y) : float2(p.x, idx + 0.5);
    float v = decodeValue(src.eval(q));
    return squareIn > 0.5 ? v * v : v;
}
half4 main(float2 p) {
    float c = floor(horizontal > 0.5 ? p.x : p.y);
    float sum = 0.0;
    float weight = 0.0;
    // Von -whole bis +whole in dieser Reihenfolge, wie zuvor die Schleife ueber -32 bis 32 mit
    // Bedingung; sie endet jetzt hinter dem Fenster statt immer 65 Punkte zu laufen.
    for (int k = 0; k <= 64; k++) {
        float i = float(k) - whole;
        if (i > whole) break;
        float idx = c + i;
        if (idx >= 0.0 && idx <= count - 1.0) {
            sum += valueAt(p, idx);
            weight += 1.0;
        }
    }
    if (part > 0.0) {
        float before = c - whole - 1.0;
        if (before >= 0.0) {
            sum += part * valueAt(p, before);
            weight += part;
        }
        float after = c + whole + 1.0;
        if (after <= count - 1.0) {
            sum += part * valueAt(p, after);
            weight += part;
        }
    }
    return encodeValue(sum / weight);
}
"

        ''' <summary>Die Koeffizienten des Fuehrungsfilters, wie SmoothLocalToneBase.</summary>
        Private Const LocalBaseCoefShader As String = "
uniform shader meanTex;
uniform shader meanSqTex;
uniform float epsilon;
uniform float wantB;
half4 main(float2 p) {
    float m = decodeValue(meanTex.eval(p));
    float ms = decodeValue(meanSqTex.eval(p));
    float variance = max(0.0, ms - m * m);
    float a = variance / (variance + epsilon);
    return encodeValue(wantB > 0.5 ? m - a * m : a);
}
"

        ''' <summary>Die drei Bloecke der Basis (A, B, geglaettetes Grau) als halbe Gleitkomma, je
        ''' Wert zwei Kanaele (grob und Rest). Zeilenweise parallel.</summary>
        Private Shared Function EncodeLocalBase(w As Integer, h As Integer, localBase As LocalToneBase) As Short()
            ' Mit der Farbe der Umgebung (gehobene Tiefen) drei Bloecke mehr: Rot, Gruen, Blau.
            Dim blockList As New List(Of Single()) From {localBase?.MeanA, localBase?.MeanB, localBase?.Smooth}
            If localBase IsNot Nothing AndAlso localBase.SmoothR IsNot Nothing Then
                blockList.AddRange({localBase.SmoothR, localBase.SmoothG, localBase.SmoothB})
            End If
            ' Ebenso die Farbe des Restores der Tonstufe, wenn sie eigene Felder hat (RestoreBlock).
            If localBase IsNot Nothing AndAlso localBase.RestoreR IsNot Nothing AndAlso localBase.RestoreBlock = blockList.Count Then
                blockList.AddRange({localBase.RestoreR, localBase.RestoreG, localBase.RestoreB})
            End If
            ' Zuletzt die Fuehrungsebene der Mitteltoene (LocalToneBase.MidtonesBlock).
            Dim midGuide = localBase?.Midtones
            If midGuide IsNot Nothing AndAlso localBase.MidtonesBlock = blockList.Count Then blockList.Add(midGuide.Plane)
            Dim blocks = blockList.ToArray()
            Dim data(w * h * blocks.Length * 4 - 1) As Short
            Dim one = BitConverter.HalfToInt16Bits(CType(1.0F, Half))
            Parallel.For(0, blocks.Length * h,
                Sub(blockRow)
                    Dim block = blockRow \ h
                    Dim values = blocks(block)
                    Dim first = (blockRow Mod h) * w
                    For i = first To first + w - 1
                        Dim o = (block * w * h + i) * 4
                        Dim v = If(values Is Nothing, 0.0F, values(i))
                        Dim hi = CType(v, Half)
                        data(o) = BitConverter.HalfToInt16Bits(hi)
                        data(o + 1) = BitConverter.HalfToInt16Bits(CType(v - CSng(hi), Half))
                        data(o + 3) = one
                    Next
                End Sub)
            Return data
        End Function

        ''' <summary>Der Grund fuer das Protokoll, wenn die Selbstpruefung eine Stufe auf den Prozessor
        ''' legt: noch nicht durch (sie laeuft im Hintergrund) oder nicht bestanden.</summary>
        Friend Shared Function GpuCheckFallbackReason(stage As String) As String
            Dim check = LastGpuCheck
            If check.State = GpuCheckState.Untested Then Return stage & ", Selbstpruefung laeuft noch"
            Return stage & ", Selbstpruefung nicht bestanden: " & If(check.Detail, "")
        End Function

        ''' <summary>Schreibt einen Rueckfall ins Diagnoseprotokoll, aber nur bei neuem Grund - beim
        ''' Ziehen eines Reglers liefe sonst je Bild eine Zeile.</summary>
        Private Shared Sub NoteGpuFallback(reason As String)
            If String.Equals(reason, _lastGpuFallbackReason, StringComparison.Ordinal) Then Return
            _lastGpuFallbackReason = reason
            DiagnosticLogService.LogAlways("GpuImage", "Auf dem Prozessor: " & reason)
        End Sub

        ''' <summary>Wie ein Ergebnis der Karte aussieht, gemessen an Stichproben aus dem Bild, das
        ''' hinaufging.</summary>
        Friend Enum GpuResultVerdict
            Plausible
            ''' <summary>Deckende Bildpunkte kamen durchsichtig zurueck: die Karte hat nicht oder
            ''' nicht ganz geschrieben. Der Weg bleibt fuer die Sitzung zu.</summary>
            Incomplete
            ''' <summary>Alles schwarz, obwohl das Bild es nicht war. Dieser Durchgang rechnet auf dem
            ''' Prozessor; ist das Bild wirklich schwarz, kostet das nur Zeit.</summary>
            Black
        End Enum

        ''' <summary>Stichproben eines Bildes auf einem Raster von etwa 64 mal 64 Punkten: Deckung
        ''' und ob der Punkt Farbe traegt. Anderswo belegt: ein Treiber, der lange Arbeit
        ''' zuruecksetzt, liefert gueltige, aber leere Bilder, ohne einen Fehler zu melden.</summary>
        Friend NotInheritable Class GpuResultSample
            Public Width As Integer
            Public Height As Integer
            Public StepX As Integer
            Public StepY As Integer
            Public Alpha As Byte()
            Public Lit As Boolean()
        End Class

        Private Const GpuResultGrid As Integer = 64

        ''' <summary>Nothing fuer Formate, die nicht vier Bytes je Punkt haben; dann wird nicht
        ''' geprueft.</summary>
        Friend Shared Function SampleForGpuResult(bitmap As SKBitmap) As GpuResultSample
            If bitmap Is Nothing OrElse bitmap.BytesPerPixel <> 4 Then Return Nothing
            If bitmap.ColorType <> SKColorType.Bgra8888 AndAlso bitmap.ColorType <> SKColorType.Rgba8888 Then Return Nothing
            Dim sample As New GpuResultSample With {
                .Width = bitmap.Width, .Height = bitmap.Height,
                .StepX = Math.Max(1, bitmap.Width \ GpuResultGrid), .StepY = Math.Max(1, bitmap.Height \ GpuResultGrid)}
            Dim count = ((sample.Width - 1) \ sample.StepX + 1) * ((sample.Height - 1) \ sample.StepY + 1)
            ReDim sample.Alpha(count - 1)
            ReDim sample.Lit(count - 1)
            ReadGpuResultSamples(bitmap, sample, sample.Alpha, sample.Lit)
            Return sample
        End Function

        Private Shared Sub ReadGpuResultSamples(bitmap As SKBitmap, sample As GpuResultSample, alpha As Byte(), lit As Boolean())
            Dim pixels = bitmap.GetPixelSpan()
            Dim rowBytes = bitmap.RowBytes
            Dim i = 0
            For y = 0 To sample.Height - 1 Step sample.StepY
                For x = 0 To sample.Width - 1 Step sample.StepX
                    Dim o = y * rowBytes + x * 4
                    ' Rot und Blau stehen je nach Format vertauscht; fuer "traegt Farbe" ist das gleich.
                    alpha(i) = pixels(o + 3)
                    lit(i) = pixels(o) <> 0 OrElse pixels(o + 1) <> 0 OrElse pixels(o + 2) <> 0
                    i += 1
                Next
            Next
        End Sub

        ''' <summary>Vergleicht ein zurueckgelesenes Ergebnis mit den Stichproben seines Eingangs.
        ''' Die Schwellen lassen jeder Stufe ihre Wirkung: ein Weichzeichner darf Deckung an einer
        ''' Kante verschieben, aber nicht die Haelfte aller deckenden Punkte leeren.</summary>
        Friend Shared Function JudgeGpuResult(sample As GpuResultSample, result As SKBitmap) As GpuResultVerdict
            If sample Is Nothing OrElse result Is Nothing Then Return GpuResultVerdict.Plausible
            If result.Width <> sample.Width OrElse result.Height <> sample.Height OrElse result.BytesPerPixel <> 4 Then Return GpuResultVerdict.Plausible
            Dim alpha(sample.Alpha.Length - 1) As Byte
            Dim lit(sample.Lit.Length - 1) As Boolean
            ReadGpuResultSamples(result, sample, alpha, lit)
            Dim opaque = 0, emptied = 0, colored = 0, blackened = 0
            For i = 0 To alpha.Length - 1
                If sample.Alpha(i) <> 255 Then Continue For
                opaque += 1
                If alpha(i) = 0 Then emptied += 1
                If sample.Lit(i) Then
                    colored += 1
                    If alpha(i) = 255 AndAlso Not lit(i) Then blackened += 1
                End If
            Next
            If opaque >= 16 AndAlso emptied * 2 >= opaque Then Return GpuResultVerdict.Incomplete
            If colored >= 16 AndAlso blackened = colored Then Return GpuResultVerdict.Black
            Return GpuResultVerdict.Plausible
        End Function

        ''' <summary>Folgt aus dem Urteil: bei Incomplete den Weg fuer die Sitzung schliessen. True,
        ''' wenn das Ergebnis taugt.</summary>
        Friend Shared Function AcceptGpuResult(verdict As GpuResultVerdict, what As String) As Boolean
            Select Case verdict
                Case GpuResultVerdict.Incomplete
                    GpuImageService.MarkUnusable($"{what}: die Grafikkarte lieferte ein unvollstaendiges Bild (deckende Punkte kamen leer zurueck).")
                    Return False
                Case GpuResultVerdict.Black
                    NoteGpuFallback($"{what}: die Grafikkarte lieferte ein schwarzes Bild, dieser Durchgang rechnet auf dem Prozessor")
                    Return False
                Case Else
                    Return True
            End Select
        End Function

        ''' <summary>Derselbe Shader ueber Skia auf dem Prozessor, in Streifen parallel. Nur fuer die
        ''' Vergleichspruefung im Pruefstand (sie braucht keine Karte); als Rueckfall zu langsam,
        ''' siehe Kopf der Datei. Nothing, wenn der Shader die Kette nicht kann.</summary>
        Friend Shared Function RunPointOpChainShaderOnCpu(source As SKBitmap, chain As PointOpChain) As SKBitmap
            Dim reason As String = Nothing
            If Not CanRunPointOpChainShader(source, chain, reason) Then Return Nothing
            Dim effect = PointOpEffect()
            Dim info = New SKImageInfo(source.Width, source.Height, source.ColorType, source.AlphaType)
            Dim result = New SKBitmap(info)
            Dim localBase = BuildLocalToneBaseFor(source, chain)
            Using table = BuildShaderTables(chain), dither = BuildDitherImage(), image = SKImage.FromBitmap(source),
                  baseImage = BuildLocalBaseImage(localBase),
                  cubeA = BuildCubeImage(chain, 0), cubeB = BuildCubeImage(chain, 1),
                  guide = BuildGuideImage(image, chain)
                Const BandRows = 128
                Dim bands = (source.Height + BandRows - 1) \ BandRows
                Dim basePtr = result.GetPixels()
                Dim rowBytes = result.RowBytes
                Parallel.For(0, bands,
                    Sub(band As Integer)
                        Dim y0 = band * BandRows
                        Dim rows = Math.Min(BandRows, source.Height - y0)
                        Dim bandInfo = New SKImageInfo(source.Width, rows, source.ColorType, source.AlphaType)
                        Using surface = SKSurface.Create(bandInfo, basePtr + y0 * rowBytes, rowBytes)
                            Using shader = PointOpShader(effect, chain, image, table, dither, baseImage, cubeA, cubeB, guide, localBase,
                                                         source.AlphaType = SKAlphaType.Premul)
                                Using paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                    surface.Canvas.Translate(0, -y0)
                                    surface.Canvas.DrawRect(0, y0, source.Width, rows, paint)
                                End Using
                            End Using
                        End Using
                    End Sub)
            End Using
            Return result
        End Function

        ''' <summary>Die Flaeche der letzten Punktkette auf der Karte, fuer die Umgebungsstufen danach
        ''' (siehe GpuDetailSession.TryApply). Je Faden, weil Bildrender und Kompositor gleichzeitig
        ''' rechnen; die Flaeche selbst wird nur auf dem GPU-Faden angefasst.</summary>
        <ThreadStatic> Private Shared _pointOpHandoverBitmap As SKBitmap
        <ThreadStatic> Private Shared _pointOpHandoverSurface As SKSurface

        ''' <summary>Uebernimmt die Flaeche der Punktkette, wenn <paramref name="current"/> genau deren
        ''' Ergebnis ist; sonst Nothing. Eine nicht passende Flaeche wird freigegeben.</summary>
        Private Shared Function TakePointOpHandover(current As SKBitmap) As SKSurface
            Dim surface = _pointOpHandoverSurface
            Dim matches = surface IsNot Nothing AndAlso Object.ReferenceEquals(current, _pointOpHandoverBitmap)
            _pointOpHandoverSurface = Nothing
            _pointOpHandoverBitmap = Nothing
            If matches Then Return surface
            If surface IsNot Nothing Then DisposeOnGpu(surface)
            Return Nothing
        End Function

        ''' <summary>Gibt eine liegengebliebene Uebergabe frei.</summary>
        Private Shared Sub ReleasePointOpHandover()
            Dim surface = _pointOpHandoverSurface
            _pointOpHandoverSurface = Nothing
            _pointOpHandoverBitmap = Nothing
            If surface IsNot Nothing Then DisposeOnGpu(surface)
        End Sub

        Private Shared Sub DisposeOnGpu(surface As SKSurface)
            Dim ignored As Boolean
            GpuImageService.TryRun(Function(gr)
                                       surface.Dispose()
                                       Return True
                                   End Function, ignored)
        End Sub

        ''' <summary>Der Inhalt des Ausgangsbilds der Punktkette, wenn er sich benennen laesst: Quelle,
        ''' Zeitstempel und Rezept bis zum Farbrauschen. Gesetzt fuer die Dauer EINES Durchlaufs auf
        ''' dem rechnenden Faden; Nothing heisst: nicht benennbar, also jedes Mal hochladen.</summary>
        <ThreadStatic> Friend Shared _pointChainSourceKey As String

        ''' <summary>Die auf der Karte liegende Textur des letzten Ausgangsbilds, ihr Schluessel und der
        ''' Kontext, in dem sie entstand. Angefasst wird die Textur nur auf dem GPU-Faden.</summary>
        Private Shared _residentPointSource As SKImage
        Private Shared _residentPointKey As String
        Private Shared _residentPointContext As GRContext
        Private Shared ReadOnly _residentPointLock As New Object()

        Private Shared Function ResidentPointSourceMatches(key As String) As Boolean
            SyncLock _residentPointLock
                Return _residentPointSource IsNot Nothing AndAlso String.Equals(_residentPointKey, key, StringComparison.Ordinal)
            End SyncLock
        End Function

        ''' <summary>Ein Lauf der Punktkette auf der Karte, mit gemerkter oder frisch hochgeladener
        ''' Textur. NeedsUpload im Ergebnis: die gemerkte Textur passte nicht mehr, der Aufrufer
        ''' ruft mit Kopie noch einmal. Ein leeres Bild darf hier nie herauskommen, das sperrte die
        ''' Karte (JudgeGpuResult).</summary>
        Private Shared Function RunPointChainOnGpu(snapshot As SKImage, info As SKImageInfo, chain As PointOpChain,
                                                   localBase As LocalToneBase, gpuGrid As LocalToneGrid, key As String,
                                                   useResident As Boolean,
                                                   ByRef rendered As (Bitmap As SKBitmap, Surface As SKSurface, NeedsUpload As Boolean),
                                                   Optional readBack As Boolean = True,
                                                   Optional handed As SKImage = Nothing) As Boolean
            ' <handed>: das Ergebnis des Farbrauschens als Textur; der Auftrag uebernimmt es (merkt es
            ' unter dem Namen oder gibt es frei), auch wenn er scheitert.
            Dim pendingHanded = handed
            Dim ran = GpuImageService.TryRun(
                Function(gr)
                    Dim texture As SKImage = Nothing
                    Dim ownsTexture = False
                    If pendingHanded IsNot Nothing Then
                        texture = pendingHanded
                        pendingHanded = Nothing
                        If key IsNot Nothing Then
                            StoreResidentPointSource(gr, key, texture)
                        Else
                            ownsTexture = True
                        End If
                    ElseIf useResident Then
                        SyncLock _residentPointLock
                            If _residentPointSource IsNot Nothing AndAlso Object.ReferenceEquals(_residentPointContext, gr) AndAlso
                               String.Equals(_residentPointKey, key, StringComparison.Ordinal) Then texture = _residentPointSource
                        End SyncLock
                        If texture Is Nothing Then Return (Bitmap:=CType(Nothing, SKBitmap), Surface:=CType(Nothing, SKSurface), NeedsUpload:=True)
                    Else
                        texture = PerformanceTraceService.Measure("Pixel: Punktkette, Hochladen", Function() snapshot.ToTextureImage(gr))
                        If texture Is Nothing Then Throw New InvalidOperationException("Textur auf der Grafikkarte nicht anlegbar.")
                        CountGpuUpload()
                        If key IsNot Nothing Then
                            StoreResidentPointSource(gr, key, texture)
                        Else
                            ownsTexture = True
                        End If
                    End If
                    Try
                        Dim surface As SKSurface = Nothing
                        Dim bitmap = RenderPointOpShaderOnGpu(gr, snapshot, chain, localBase, True, surface, gpuGrid, texture, info, readBack)
                        Return (Bitmap:=bitmap, Surface:=surface, NeedsUpload:=False)
                    Finally
                        If ownsTexture Then texture.Dispose()
                    End Try
                End Function, rendered, snapshot,
                Sub(late)
                    late.Bitmap?.Dispose()
                    late.Surface?.Dispose()
                End Sub)
            ' Kam der Auftrag nicht an, liegt die uebergebene Textur noch hier.
            If pendingHanded IsNot Nothing Then DisposeImageOnGpu(pendingHanded)
            Return ran
        End Function

        ''' <summary>Merkt die Textur; die vorige geht weg, wenn sie im selben Kontext entstand. Eine
        ''' aus einem verlorenen Kontext wird nur vergessen, nicht freigegeben.</summary>
        Private Shared Sub StoreResidentPointSource(gr As GRContext, key As String, texture As SKImage)
            Dim previous As SKImage = Nothing
            SyncLock _residentPointLock
                If _residentPointSource IsNot Nothing AndAlso Object.ReferenceEquals(_residentPointContext, gr) Then previous = _residentPointSource
                _residentPointSource = texture
                _residentPointKey = key
                _residentPointContext = gr
            End SyncLock
            previous?.Dispose()
        End Sub

        ''' <summary>Eine eigene Kopie der Bildpunkte fuer einen Auftrag der Karte, angelegt auf dem
        ''' rufenden Faden. Sie geht als <c>owned</c> an <see cref="GpuImageService.TryRun"/>, das sie
        ''' freigibt, wenn der Auftrag endet: kehrt TryRun nach Ablauf der Frist zurueck, darf der
        ''' Aufrufer sein Bitmap freigeben, waehrend der haengende Auftrag noch liest.</summary>
        Friend Shared Function SnapshotForGpu(bitmap As SKBitmap) As SKImage
            Return SKImage.FromPixelCopy(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes)
        End Function

        Private Shared Function RenderPointOpShaderOnGpu(gr As GRContext, source As SKImage, chain As PointOpChain,
                                                         localBase As LocalToneBase) As SKBitmap
            Dim kept As SKSurface = Nothing
            Return RenderPointOpShaderOnGpu(gr, source, chain, localBase, False, kept)
        End Function

        ''' <summary>Mit <paramref name="keepSurface"/> bleibt die Zielflaeche auf der Karte und kommt
        ''' in <paramref name="kept"/> zurueck, fuer die Umgebungsstufen danach. <paramref name="source"/>
        ''' ist die Kopie aus <see cref="SnapshotForGpu"/>; freigegeben wird sie vom Dienst.</summary>
        Private Shared Function RenderPointOpShaderOnGpu(gr As GRContext, source As SKImage, chain As PointOpChain,
                                                         localBase As LocalToneBase, keepSurface As Boolean,
                                                         ByRef kept As SKSurface,
                                                         Optional gpuGrid As LocalToneGrid = Nothing,
                                                         Optional sourceTexture As SKImage = Nothing,
                                                         Optional sourceInfo As SKImageInfo? = Nothing,
                                                         Optional readBack As Boolean = True) As SKBitmap
            ' Ohne <readBack> (nur mit keepSurface): kein Warten auf die Karte und kein Zuruecklesen;
            ' zurueck kommt Nothing, das Ergebnis liegt in <kept> (ImageProcessorGpuChain.vb).
            kept = Nothing
            Dim effect = PointOpEffect()
            ' Mit gemerkter Textur kann die Kopie fehlen (source Nothing): Masse und Format kommen
            ' dann aus sourceInfo, die Textur liegt schon auf der Karte und gehoert dem Aufrufer.
            Dim srcInfo = If(sourceInfo, source.Info)
            Dim gpuInfo = New SKImageInfo(srcInfo.Width, srcInfo.Height, SKColorType.Rgba8888, SKAlphaType.Premul)
            ' Die Basis von der Karte, wenn ein Raster mitkam; kann sie das nicht, glaettet der
            ' Prozessor hier dasselbe Raster.
            Dim smoothedOnGpu = If(gpuGrid Is Nothing, Nothing,
                                   PerformanceTraceService.Measure("Pixel: local base smoothed on the GPU",
                                                                   Function() SmoothLocalToneBaseOnGpu(gr, gpuGrid)))
            If gpuGrid IsNot Nothing AndAlso smoothedOnGpu Is Nothing Then localBase = SmoothLocalToneGrid(gpuGrid)
            Using table = BuildShaderTables(chain), dither = BuildDitherImage(),
                  baseImage = If(smoothedOnGpu, BuildLocalBaseImage(localBase)),
                  cubeA = BuildCubeImage(chain, 0), cubeB = BuildCubeImage(chain, 1),
                  guide = BuildGuideImage(source, chain)
                Dim uploaded As SKImage = If(sourceTexture Is Nothing,
                    PerformanceTraceService.Measure("Pixel: Punktkette, Hochladen", Function() source.ToTextureImage(gr)), Nothing)
                Dim image = If(sourceTexture, uploaded)
                If uploaded IsNot Nothing Then CountGpuUpload()
                Using uploadedOwner As SKImage = uploaded, gpuTable = table.ToTextureImage(gr), gpuDither = dither.ToTextureImage(gr),
                      gpuBase = baseImage.ToTextureImage(gr),
                      gpuCubeA = cubeA.ToTextureImage(gr), gpuCubeB = cubeB.ToTextureImage(gr),
                      gpuGuide = guide.ToTextureImage(gr)
                    Dim surface = SKSurface.Create(gr, False, gpuInfo)
                    Try
                        If image Is Nothing OrElse gpuTable Is Nothing OrElse gpuDither Is Nothing OrElse
                           gpuBase Is Nothing OrElse gpuCubeA Is Nothing OrElse gpuCubeB Is Nothing OrElse
                           gpuGuide Is Nothing OrElse surface Is Nothing Then
                            Throw New InvalidOperationException("Textur oder Zielflaeche auf der Grafikkarte nicht anlegbar.")
                        End If
                        PerformanceTraceService.Measure("Pixel: Punktkette, Rechnen auf der Karte",
                            Sub()
                                Using shader = PointOpShader(effect, chain, image, gpuTable, gpuDither, gpuBase, gpuCubeA, gpuCubeB, gpuGuide, localBase,
                                                             srcInfo.AlphaType = SKAlphaType.Premul)
                                    Using paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                                        surface.Canvas.DrawRect(0, 0, srcInfo.Width, srcInfo.Height, paint)
                                    End Using
                                End Using
                                If keepSurface AndAlso Not readBack Then
                                    gr.Flush()
                                Else
                                    gr.Flush()
                                    gr.Submit(True)
                                End If
                            End Sub)
                        If keepSurface AndAlso Not readBack Then
                            kept = surface
                            surface = Nothing
                            Return Nothing
                        End If
                        Dim result = New SKBitmap(New SKImageInfo(srcInfo.Width, srcInfo.Height, srcInfo.ColorType, srcInfo.AlphaType))
                        Dim drawn = surface
                        If Not PerformanceTraceService.Measure("Pixel: Punktkette, Zuruecklesen",
                                Function() drawn.ReadPixels(result.Info, result.GetPixels(), result.RowBytes, 0, 0)) Then
                            result.Dispose()
                            Throw New InvalidOperationException("Zuruecklesen von der Grafikkarte gescheitert.")
                        End If
                        CountGpuReadback()
                        If keepSurface Then
                            kept = surface
                            surface = Nothing
                        End If
                        Return result
                    Finally
                        surface?.Dispose()
                    End Try
                End Using
            End Using
        End Function

        Private Shared Function PointOpEffect() As SKRuntimeEffect
            SyncLock _pointOpEffectLock
                If _pointOpEffect Is Nothing Then
                    Dim errors As String = Nothing
                    _pointOpEffect = SKRuntimeEffect.CreateShader(PointOpShaderSource, errors)
                    If _pointOpEffect Is Nothing Then
                        Throw New InvalidOperationException("Shader der Punktkette uebersetzt nicht: " & errors)
                    End If
                End If
                Return _pointOpEffect
            End SyncLock
        End Function

        Private Shared Function PointOpShader(effect As SKRuntimeEffect, chain As PointOpChain, image As SKImage,
                                              table As SKImage, dither As SKImage, baseImage As SKImage,
                                              cubeA As SKImage, cubeB As SKImage, guide As SKImage,
                                              localBase As LocalToneBase, premul As Boolean,
                                              Optional extraUniforms As Action(Of SKRuntimeEffectUniforms) = Nothing) As SKShader
            Dim u = New SKRuntimeEffectUniforms(effect)
            u("premulIn") = If(premul, 1.0F, 0.0F)
            ' Ohne Fuehrung liegt dort ein einzelner Platzhalterpunkt (BuildGuideImage).
            u("useGuide") = If(chain.Hsl IsNot Nothing AndAlso guide.Width = image.Width AndAlso guide.Height = image.Height, 1.0F, 0.0F)
            ' Die Basis kann auch allein fuer den Restore der Tonstufe da sein (ChainNeedsLocalBase);
            ' die oertlichen Tonzonen rechnen nur mit ihrer Tabelle.
            u("useLocal") = If(localBase IsNot Nothing AndAlso chain.LocalToneZones IsNot Nothing, 1.0F, 0.0F)
            ' Restore der Tonstufe in Fassung 1 (AddSurroundRestore): die Farbe der Umgebung ab
            ' RestoreBlock des Rasterbilds; ohne sie der Bildpunkt selbst, wie auf dem Prozessor.
            Dim restoreFromGrid = localBase IsNot Nothing AndAlso localBase.RestoreBlock >= 0 AndAlso
                                  (localBase.RestoreR IsNot Nothing OrElse localBase.RestoreOnGpu)
            u("useRestoreSurround") = If(chain.ToneRestoreFromSurround, 1.0F, 0.0F)
            u("restoreFromGrid") = If(chain.ToneRestoreFromSurround AndAlso restoreFromGrid, 1.0F, 0.0F)
            u("restoreBlock") = If(restoreFromGrid, CSng(localBase.RestoreBlock), 3.0F)
            u("restoreFloor") = CSng(ToneRestoreChromaFloorV1())
            u("useLocalDetail") = If(chain.LocalDetailGain IsNot Nothing, 1.0F, 0.0F)
            u("useLocalColor") = If(chain.LocalColorGain IsNot Nothing, 1.0F, 0.0F)
            u("useLocalHighlight") = If(localBase IsNot Nothing AndAlso chain.LocalHighlightShift IsNot Nothing, 1.0F, 0.0F)
            u("highlightChromaByGain") = If(chain.LocalHighlightChromaVersion >= 1, 1.0F, 0.0F)
            u("useShadowGain") = If(localBase IsNot Nothing AndAlso chain.LocalShadowGain IsNot Nothing, 1.0F, 0.0F)
            ' Die Werte der Fassung, mit denen die Tabellen gebaut sind; ohne Tabellen ungenutzt.
            Dim gainParameters = If(chain.LocalShadowGainParameters, ShadowsGainParameters.Version1)
            u("shadowGainDetail") = CSng(gainParameters.Detail)
            u("shadowGainChroma") = CSng(gainParameters.Chroma)
            u("shadowGainFine") = CSng(gainParameters.Fine)
            u("shadowGainSurround") = If(localBase IsNot Nothing AndAlso (localBase.SmoothR IsNot Nothing OrElse localBase.SurroundOnGpu) AndAlso
                                         chain.LocalShadowGain IsNot Nothing,
                                         CSng(gainParameters.Surround), 0.0F)
            ' Mitteltoene: nur mit ihrer Fuehrungsebene an der Basis (LocalToneBase.Midtones), die
            ' im Rasterbild als eigener Block hinter den anderen steht (MidtonesBlock), wie auf dem
            ' Prozessor (PreMixerStages).
            Dim midGuide = If(localBase IsNot Nothing AndAlso chain.LocalToneZones IsNot Nothing AndAlso chain.MidtonesStops <> 0.0,
                              localBase.Midtones, Nothing)
            If midGuide IsNot Nothing AndAlso Not Object.ReferenceEquals(midGuide.Parameters, chain.MidtonesParameters) Then midGuide = Nothing
            Dim midParameters = If(chain.MidtonesParameters, MidtonesParameters.Version1)
            u("useMidtones") = If(midGuide IsNot Nothing, 1.0F, 0.0F)
            u("midStops") = If(midGuide IsNot Nothing, CSng(chain.MidtonesStops), 0.0F)
            u("midCenter") = If(midGuide IsNot Nothing, CSng(midGuide.Center), 0.0F)
            u("midPeak") = CSng(midParameters.Peak)
            u("midReach") = CSng(midParameters.Reach)
            u("midBlock") = If(midGuide IsNot Nothing, CSng(localBase.MidtonesBlock), 0.0F)
            u("baseSize") = If(localBase IsNot Nothing, New Single() {localBase.Width, localBase.Height}, New Single() {1, 1})
            u("baseOrigin") = If(localBase IsNot Nothing, New Single() {localBase.OriginX, localBase.OriginY}, New Single() {0, 0})
            u("baseStep") = If(localBase IsNot Nothing, CSng(localBase.StepSize), 1.0F)
            u("useRawStage") = If(chain.RawStageTone IsNot Nothing, 1.0F, 0.0F)
            u("useRawShadow") = If(chain.RawStageTone IsNot Nothing AndAlso chain.RawStageShadowSaturation IsNot Nothing, 1.0F, 0.0F)
            u("rawPro") = If(chain.RawStageTone IsNot Nothing AndAlso chain.RawStageInProPhoto, 1.0F, 0.0F)
            Dim joint = If(chain.RawStageTone IsNot Nothing AndAlso chain.RawStageInProPhoto, chain.RawStageJointTables, Nothing)
            u("useJoint") = If(joint IsNot Nothing, 1.0F, 0.0F)
            u("jointW") = If(joint IsNot Nothing, joint.Weight, 0.0F)
            u("useNeg") = If(chain.NegR IsNot Nothing, 1.0F, 0.0F)
            u("negMono") = If(chain.NegMonochrome, 1.0F, 0.0F)
            SetMatrixRows(u, "wb", chain.WhiteBalanceMatrix, 3, 0)
            u("useWb") = If(chain.WhiteBalanceMatrix IsNot Nothing, 1.0F, 0.0F)
            u("wbRamp") = If(chain.WhiteBalanceMatrix IsNot Nothing AndAlso chain.WhiteBalanceRampIn IsNot Nothing, 1.0F, 0.0F)
            u("wbRampPro") = If(chain.WhiteBalanceRampProPhoto, 1.0F, 0.0F)
            u("useSat") = If(chain.SaturationFactor.HasValue, 1.0F, 0.0F)
            u("satFactor") = If(chain.SaturationFactor.HasValue, chain.SaturationFactor.Value, 1.0F)
            u("satLuma") = SaturationLuminance
            SetMatrixRows(u, "cm", chain.ColorMatrix, 5, 4)
            u("useCm") = If(chain.ColorMatrix IsNot Nothing, 1.0F, 0.0F)
            u("useScalar") = If(chain.ScalarR IsNot Nothing, 1.0F, 0.0F)
            u("useToneBefore") = If(chain.ToneBefore IsNot Nothing, 1.0F, 0.0F)
            u("toneBeforeExtremes") = If(chain.ToneBefore IsNot Nothing AndAlso chain.ToneBeforeByExtremes, 1.0F, 0.0F)
            u("useToneZones") = If(chain.ToneZones IsNot Nothing, 1.0F, 0.0F)
            u("useToneChroma") = If(chain.ToneChroma IsNot Nothing, 1.0F, 0.0F)
            u("useLum") = If(chain.LuminanceCurve IsNot Nothing, 1.0F, 0.0F)
            u("useHsl") = If(chain.Hsl IsNot Nothing, 1.0F, 0.0F)
            u("mixerProPhoto") = If(chain.Hsl IsNot Nothing AndAlso chain.HslReference IsNot Nothing, 1.0F, 0.0F)
            u("ppGate") = CSng(MixerProPhotoGate)
            u("ppChromaGate") = If(MixerProPhotoChromaGate, CSng(MixerProPhotoChromaGateFull), 0.0F)
            ' Wie hslBlockAktiv in RunPointOpChain: auch Farbgradierung und Punktfarbe gehen durch
            ' den HSL-Hin- und Rueckweg.
            Dim hslActive = chain.LuminanceCurve IsNot Nothing OrElse chain.Hsl IsNot Nothing OrElse chain.Vibrance <> 0.0F OrElse
                            chain.SplitToning IsNot Nothing OrElse chain.PointColors IsNot Nothing
            u("hslActive") = If(hslActive, 1.0F, 0.0F)
            ' Das Tor der Bandluminanz in der Fassung des Farbmischers (ImageAdjustments.MixerVersion),
            ' die Werte der Fassung 1 aus MixerVersion1 wie auf dem Prozessor.
            u("mixVersion") = If(chain.Hsl IsNot Nothing AndAlso chain.Hsl.MixerVersion >= 1, 1.0F, 0.0F)
            u("mixGateFull") = CSng(MixerVersion1.GateChromaFull)
            u("mixGateLumExp") = CSng(MixerVersion1.GateLumExponent)
            u("useMelissa") = If(chain.CurvesInMelissa, 1.0F, 0.0F)
            u("useMaster") = If(chain.CurvesInMelissa AndAlso chain.MelissaMaster IsNot Nothing, 1.0F, 0.0F)
            u("deferCurves") = If(CurvesAfterMixer(chain), 1.0F, 0.0F)
            SetColorGradeUniforms(u, chain)
            SetPointColorUniforms(u, chain.PointColors)
            u("useCube") = If(chain.CubeTable IsNot Nothing, 1.0F, 0.0F)
            u("cubeSize") = CSng(Math.Max(1, chain.CubeSize))
            u("cubeStrength") = chain.CubeStrength
            ' Der Wuerfel der Profiltabellen liegt im selben Bild unter der Cube-LUT (BuildCubeImage).
            u("useProfileCube") = If(chain.WhiteBalanceMatrix IsNot Nothing AndAlso chain.ProfileCube IsNot Nothing, 1.0F, 0.0F)
            u("profileCubeSize") = CSng(Math.Max(2, chain.ProfileCubeSize))
            u("profileCubeTop") = CSng(If(chain.CubeTable Is Nothing, 0, chain.CubeSize))
            u("vibMode") = If(chain.VibranceExponential, 1.0F, If(chain.VibranceByHue IsNot Nothing, 2.0F, If(chain.Vibrance <> 0.0F, 3.0F, 0.0F)))
            u("vibrance") = chain.Vibrance
            u("shadowTint") = chain.ShadowTint
            u("shadowTintDark") = chain.ShadowTintDark
            Dim tint = ShadowTintParameters()
            u("shadowTintK") = tint.Strength
            u("shadowTintRB") = New Single() {tint.Red, tint.Blue}
            u("stw0") = New Single() {tint.Weights(0), tint.Weights(1), tint.Weights(2), tint.Weights(3)}
            u("stw1") = New Single() {tint.Weights(4), tint.Weights(5), tint.Weights(6), tint.Weights(7)}
            SetMatrixRows(u, "mix", chain.Mixer, 4, 3)
            u("useMixer") = If(chain.Mixer IsNot Nothing, 1.0F, 0.0F)
            u("useMap") = If(chain.MapShadow IsNot Nothing, 1.0F, 0.0F)
            u("mapS") = If(chain.MapShadow IsNot Nothing, New Single() {chain.MapShadow(0), chain.MapShadow(1), chain.MapShadow(2)}, New Single() {0, 0, 0})
            u("mapH") = If(chain.MapHighlight IsNot Nothing, New Single() {chain.MapHighlight(0), chain.MapHighlight(1), chain.MapHighlight(2)}, New Single() {0, 0, 0})
            u("mapAmount") = chain.MapAmount
            SetMatrixRows(u, "pm", chain.PresetMatrix, 5, 4)
            u("usePreset") = If(chain.PresetMatrix IsNot Nothing, 1.0F, 0.0F)
            u("presetStrength") = chain.PresetStrength
            u("posterize") = CSng(chain.PosterizeLevels)
            u("threshold") = CSng(chain.ThresholdLevel)
            ' Die eigenen Werte eines Shaders auf demselben Text (das Raster der Ebenen auf der Karte).
            extraUniforms?.Invoke(u)

            ' Die Teil-Shader SOFORT wieder freigeben; der fertige Shader haelt eigene Verweise.
            ' Blieben sie dem Speicherbereiniger, gaebe dessen Faden irgendwann die letzte Referenz
            ' auf eine Textur der Karte frei - ohne OpenGL-Kontext, gemessen ein
            ' Speicherzugriffsfehler in libGLdispatch. So endet alles mit dem fertigen Shader, und
            ' den gibt der Aufrufer auf dem GPU-Faden frei.
            Dim parts = {
                image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest)),
                table.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest)),
                dither.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, New SKSamplingOptions(SKFilterMode.Nearest)),
                baseImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest)),
                cubeA.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest)),
                cubeB.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest)),
                guide.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest))}
            Try
                Dim children = New SKRuntimeEffectChildren(effect)
                children("src") = parts(0)
                children("tables") = parts(1)
                children("dither") = parts(2)
                children("baseGrid") = parts(3)
                children("cubeA") = parts(4)
                children("cubeB") = parts(5)
                children("guide") = parts(6)
                Return effect.ToShader(u, children)
            Finally
                For Each part In parts
                    part.Dispose()
                Next
            End Try
        End Function

        ''' <summary>Die Farbgradierung fuer den Shader: die vier Zonentabellen (je 20 Stufen) mal
        ''' ihre Versaetze, schon addiert. SampleGradeWeight tastet alle an derselben Stelle ab, und
        ''' lineare Abtastung vertraegt das Zusammenfassen vorher.</summary>
        Private Shared Sub SetColorGradeUniforms(u As SKRuntimeEffectUniforms, chain As PointOpChain)
            Dim dY = New Single(19) {}, dCb = New Single(19) {}, dCr = New Single(19) {}
            Dim active = chain.SplitToning IsNot Nothing
            If active Then
                Dim o = chain.SplitOffsets
                For k = 0 To 19
                    Dim wS = chain.SplitShadowTable(k), wM = GradeMid(k), wH = chain.SplitHighTable(k), wG = GradeGlobal(k)
                    dY(k) = wS * o(0) + wM * o(3) + wH * o(6) + wG * o(9) + chain.SplitLumTable(k)
                    dCb(k) = wS * o(1) + wM * o(4) + wH * o(7) + wG * o(10)
                    dCr(k) = wS * o(2) + wM * o(5) + wH * o(8) + wG * o(11)
                Next
            End If
            u("useGrade") = If(active, 1.0F, 0.0F)
            u("gradeAfterPreset") = If(chain.ToneAfterPreset, 1.0F, 0.0F)
            u("gradeY") = dY
            u("gradeCb") = dCb
            u("gradeCr") = dCr
        End Sub

        ''' <summary>Die Farbfelder der Punktfarbe (PointColorMath.Prepared) als Uniform-Felder, je
        ''' Groesse ein Feld mit acht Plaetzen, dazu die Matrizen nach ProPhoto und zurueck.</summary>
        Private Shared Sub SetPointColorUniforms(u As SKRuntimeEffectUniforms, swatches As PointColorMath.Prepared())
            Dim count = If(swatches Is Nothing, 0, swatches.Length)
            Dim field = Function(getter As Func(Of PointColorMath.Prepared, Double)) As Single()
                            Dim values = New Single(7) {}
                            For i = 0 To Math.Min(count, 8) - 1
                                values(i) = CSng(getter(swatches(i)))
                            Next
                            Return values
                        End Function
            u("pointCount") = CSng(count)
            u("pcHue") = field(Function(p) p.Hue)
            u("pcSat") = field(Function(p) p.Saturation)
            u("pcLum") = field(Function(p) p.Luminance)
            u("pcScale0") = field(Function(p) p.Scale(0))
            u("pcScale1") = field(Function(p) p.Scale(1))
            u("pcScale2") = field(Function(p) p.Scale(2))
            For k = 0 To 3
                Dim index = k
                u("pcH" & k) = field(Function(p) p.HuePoints(index))
                u("pcS" & k) = field(Function(p) p.SaturationPoints(index))
                u("pcL" & k) = field(Function(p) p.LuminancePoints(index))
            Next
            u("pcTurn") = field(Function(p) p.HueTurn)
            u("pcLogS") = field(Function(p) p.LogSaturation)
            u("pcLogV") = field(Function(p) p.LogValue)
            u("pcVar") = field(Function(p) p.Variance)
            u("pcVis") = field(Function(p) If(p.Visualize, 1.0, 0.0))
            Dim rows = Sub(prefix As String, m As Double())
                           For r = 0 To 2
                               u(prefix & r) = New Single() {CSng(m(r * 3)), CSng(m(r * 3 + 1)), CSng(m(r * 3 + 2))}
                           Next
                       End Sub
            rows("toPro", PointColorMath.SrgbToProPhoto)
            rows("fromPro", PointColorMath.ProPhotoToSrgb)
        End Sub

        ''' <summary>Die Cube-LUT als Bild size*size x size in halber Gleitkomma, je Wert zwei Kanaele:
        ''' <paramref name="part"/> 0 Rot und Gruen, 1 Blau. Ohne LUT ein Bildpunkt. Darunter der
        ''' Wuerfel der Profiltabellen (PointOpChain.ProfileCube), wenn die Kette einen hat.</summary>
        Private Shared Function BuildCubeImage(chain As PointOpChain, part As Integer) As SKImage
            Dim size = If(chain.CubeTable Is Nothing, 0, chain.CubeSize)
            Dim profileSize = If(chain.ProfileCube Is Nothing, 0, chain.ProfileCubeSize)
            Dim w = Math.Max(1, Math.Max(size * size, profileSize * profileSize)), h = Math.Max(1, size + profileSize)
            Dim data(w * h * 4 - 1) As Short
            If size > 0 Then PutCube(data, w, 0, chain.CubeTable, size, part)
            If profileSize > 0 Then PutCube(data, w, size, chain.ProfileCube, profileSize, part)
            Using bitmap = New SKBitmap(New SKImageInfo(w, h, SKColorType.RgbaF16, SKAlphaType.Premul))
                Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ''' <summary>Schreibt einen Wuerfel ab der Zeile <paramref name="top"/> in das Bild von
        ''' <see cref="BuildCubeImage"/>.</summary>
        Private Shared Sub PutCube(data As Short(), w As Integer, top As Integer, table As Single(), size As Integer, part As Integer)
            For b = 0 To size - 1
                For g = 0 To size - 1
                    For r = 0 To size - 1
                        Dim src = (b * size * size + g * size + r) * 3
                        Dim o = ((top + g) * w + r + b * size) * 4
                        For c = 0 To If(part = 0, 1, 0)
                            Dim v = table(src + If(part = 0, c, 2))
                            Dim hi = CType(v, Half)
                            data(o + c * 2) = BitConverter.HalfToInt16Bits(hi)
                            data(o + c * 2 + 1) = BitConverter.HalfToInt16Bits(CType(v - CSng(hi), Half))
                        Next
                    Next
                Next
            Next
        End Sub

        ''' <summary>Setzt drei Zeilen einer Matrix als float3 (name0, name1, name2) und den
        ''' Versatz (nameOff), Einheitsmatrix ohne Matrix. <paramref name="stride"/> ist die Breite
        ''' einer Zeile im Feld, <paramref name="offsetColumn"/> die Spalte des Versatzes (0 = keiner).</summary>
        Private Shared Sub SetMatrixRows(u As SKRuntimeEffectUniforms, name As String, m As Single(),
                                         stride As Integer, offsetColumn As Integer)
            For row = 0 To 2
                Dim values = New Single(2) {}
                For c = 0 To 2
                    values(c) = If(m IsNot Nothing, m(row * stride + c), If(row = c, 1.0F, 0.0F))
                Next
                u(name & row.ToString()) = values
            Next
            If offsetColumn > 0 Then
                u(name & "Off") = If(m IsNot Nothing,
                                     New Single() {m(offsetColumn), m(stride + offsetColumn), m(2 * stride + offsetColumn)},
                                     New Single() {0, 0, 0})
            End If
        End Sub

        ''' <summary>Alle Tabellen der Kette als EIN Bild in halber Gleitkomma, eine Zeile je Tabelle,
        ''' 4097 Punkte breit wie die Tabellen selbst. Fehlt eine Tabelle, bleibt ihre Zeile leer -
        ''' der Shader fragt sie dann nicht. Die Farbtonzeilen gehen ueber 0 bis 360 Grad.
        '''
        ''' ZWEI KANAELE JE WERT: Rot traegt den Wert in halber Gleitkomma (11 Bit Mantisse, nahe 1
        ''' also ein Achtel Tonstufe), Gruen den Rest bis zum vollen Wert. Der Shader addiert beide;
        ''' weil die lineare Abtastung linear ist, gilt das auch zwischen den Punkten. Zusammen rund
        ''' 22 Bit, ohne auf Gleitkommatexturen mit 32 Bit angewiesen zu sein.</summary>
        Private Shared Function BuildShaderTables(chain As PointOpChain) As SKImage
            EnsureGammaTables()
            Dim data(ShaderTableWidth * ShaderTableRows * 4 - 1) As Short
            Dim one = BitConverter.HalfToInt16Bits(CType(1.0F, Half))
            For row = 0 To ShaderTableRows - 1
                For i = 0 To ShaderTableWidth - 1
                    data((row * ShaderTableWidth + i) * 4 + 3) = one
                Next
            Next
            Dim put = Sub(row As Integer, table As Single())
                          If table Is Nothing Then Return
                          For i = 0 To ShaderTableWidth - 1
                              Dim hi = CType(table(i), Half)
                              data((row * ShaderTableWidth + i) * 4) = BitConverter.HalfToInt16Bits(hi)
                              data((row * ShaderTableWidth + i) * 4 + 1) = BitConverter.HalfToInt16Bits(CType(table(i) - CSng(hi), Half))
                          Next
                      End Sub
            put(RowToLinear, _srgbToLinearTable)
            put(RowToGamma, _linearToSrgbTable)
            put(RowNegR, chain.NegR)
            put(RowNegG, chain.NegG)
            put(RowNegB, chain.NegB)
            put(RowScalarR, chain.ScalarR)
            put(RowScalarG, chain.ScalarG)
            put(RowScalarB, chain.ScalarB)
            put(RowToneBefore, chain.ToneBefore)
            put(RowToneZones, chain.ToneZones)
            put(RowToneChroma, chain.ToneChroma)
            put(RowLumCurve, chain.LuminanceCurve)
            put(RowLocalZones, chain.LocalToneZones)
            put(RowLocalDetail, chain.LocalDetailGain)
            put(RowLocalColor, chain.LocalColorGain)
            put(RowRawStageTone, chain.RawStageTone)
            put(RowWbRampIn, chain.WhiteBalanceRampIn)
            put(RowWbRampOut, chain.WhiteBalanceRampOut)
            put(RowMelissaMaster, chain.MelissaMaster)
            put(RowLocalHighlight, chain.LocalHighlightShift)
            put(RowShadowGain, chain.LocalShadowGain)
            put(RowShadowGainWeight, chain.LocalShadowGainWeight)
            put(RowMidHighlightLift, chain.MidtonesHighlightLift)
            If chain.SaturationFactor.HasValue Then
                put(RowSaturationIn, _saturationBeforeCurve)
                put(RowSaturationOut, _saturationThroughCurve)
            End If
            If chain.RawStageJointTables IsNot Nothing Then
                put(RowJointLow, chain.RawStageJointTables.Low)
                put(RowJointGain, chain.RawStageJointTables.Gain)
                put(RowJointTone, chain.RawStageJointTables.Tone)
            End If
            If chain.RawStageShadowSaturation IsNot Nothing Then
                ' Ueber die lineare Helligkeit wie im Prozessor (ScaleShadowSaturation).
                Dim shadow = chain.RawStageShadowSaturation
                Dim row(ShaderTableWidth - 1) As Single
                For i = 0 To ShaderTableWidth - 1
                    row(i) = shadow(Math.Min(shadow.Length - 1, CInt(i / CDbl(ShaderTableWidth - 1) * (shadow.Length - 1))))
                Next
                put(RowRawShadow, row)
            End If
            If chain.Hsl IsNot Nothing OrElse chain.VibranceByHue IsNot Nothing Then
                Dim hue(ShaderTableWidth - 1) As Single, sat(ShaderTableWidth - 1) As Single
                Dim lum(ShaderTableWidth - 1) As Single, vib(ShaderTableWidth - 1) As Single
                Dim down(ShaderTableWidth - 1) As Single
                For i = 0 To ShaderTableWidth - 1
                    Dim h = i * 360.0 / (ShaderTableWidth - 1)
                    If h >= 360.0 Then h -= 360.0
                    If chain.Hsl IsNot Nothing AndAlso chain.HslReference IsNot Nothing Then
                        ' Farbmischer im ProPhoto-HSV (ApplyMixerInProPhoto): Farbton und Saettigung
                        ' ueber dem Farbton der Fuehrung in DIESEM Raum, Staerke und Richtung schon
                        ' eingerechnet; die Luminanz ueber der Bandlage des alten Wegs.
                        Dim hs As Single = 0, ss As Single = 0, ls As Single = 0
                        GetBandAdjustmentsAt(h, MixerProPhotoCenters, chain.Hsl, hs, ss, ls)
                        hue(i) = CSng(hs * MixerProPhotoHueGain / 360.0)
                        sat(i) = CSng(ss * If(ss < 0, MixerProPhotoSatDown, MixerProPhotoSatUp) / 100.0)
                        GetHslBandAdjustments(ReferenceBandHue(h), chain.HslReference, hs, ss, ls)
                        lum(i) = ls / 100.0F
                        If chain.HslDownReference IsNot Nothing Then
                            GetHslBandAdjustments(ReferenceBandHue(h), chain.HslDownReference, hs, ss, ls)
                            down(i) = ss / 100.0F
                        End If
                    ElseIf chain.Hsl IsNot Nothing Then
                        ' Die Spalte ist hier der Farbton im ProPhoto-HSV (proPhotoHue im Shader),
                        ' das Band dazu wie im Prozessor (ProPhotoBandHue).
                        Dim hs As Single = 0, ss As Single = 0, ls As Single = 0
                        GetHslBandAdjustments(WarpCircular(h, ProPhotoBandFrom, HslBandCenters), chain.Hsl, hs, ss, ls)
                        ' Normiert, damit halbe Gleitkomma genau genug bleibt: Grad durch 360,
                        ' Reglerwerte durch 100.
                        hue(i) = hs / 360.0F : sat(i) = ss / 100.0F : lum(i) = ls / 100.0F
                    End If
                    If chain.VibranceByHue IsNot Nothing Then vib(i) = CSng(SampleVibranceByHue(chain.VibranceByHue, h))
                Next
                put(RowHslHue, hue) : put(RowHslSat, sat) : put(RowHslLum, lum) : put(RowVibranceHue, vib)
                put(RowHslDownSat, down)
            End If
            Dim info = New SKImageInfo(ShaderTableWidth, ShaderTableRows, SKColorType.RgbaF16, SKAlphaType.Premul)
            Using bitmap = New SKBitmap(info)
                Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ''' <summary>Die 8x8-Bayer-Matrix als Bild, im Shader mit Wiederholung abgetastet.</summary>
        Private Shared Function BuildDitherImage() As SKImage
            Dim data(8 * 8 * 4 - 1) As Short
            Dim one = BitConverter.HalfToInt16Bits(CType(1.0F, Half))
            For i = 0 To 63
                data(i * 4) = BitConverter.HalfToInt16Bits(CType(DitherMatrix(i), Half))
                data(i * 4 + 3) = one
            Next
            Using bitmap = New SKBitmap(New SKImageInfo(8, 8, SKColorType.RgbaF16, SKAlphaType.Premul))
                Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length)
                Return SKImage.FromBitmap(bitmap)
            End Using
        End Function

        ' Der Shader. Jede Stufe steht in derselben Reihenfolge und mit denselben Formeln wie in
        ' RunPointOpChain; die Kommentare dort gelten hier mit.
        Private Const PointOpShaderSource As String = "
uniform shader src;
uniform shader tables;
uniform shader dither;
uniform shader baseGrid;
uniform shader guide;
uniform float useGuide;
uniform float premulIn;
uniform float useLocal; uniform float useLocalDetail; uniform float useLocalColor; uniform float useLocalHighlight;
uniform float highlightChromaByGain;
uniform float useShadowGain; uniform float shadowGainDetail; uniform float shadowGainChroma; uniform float shadowGainFine;
uniform float shadowGainSurround;
uniform float useMidtones; uniform float midStops; uniform float midCenter; uniform float midPeak; uniform float midReach;
uniform float midBlock;
uniform float useRestoreSurround; uniform float restoreFromGrid; uniform float restoreBlock; uniform float restoreFloor;
uniform float2 baseSize; uniform float2 baseOrigin; uniform float baseStep;
uniform float useRawStage; uniform float useRawShadow; uniform float rawPro;
uniform float useJoint; uniform float jointW;
uniform float useNeg; uniform float negMono;
uniform float useWb; uniform float3 wb0; uniform float3 wb1; uniform float3 wb2;
uniform float wbRamp; uniform float wbRampPro;
uniform float useSat; uniform float satFactor; uniform float3 satLuma;
uniform float useCm; uniform float3 cm0; uniform float3 cm1; uniform float3 cm2; uniform float3 cmOff;
uniform float useScalar; uniform float useToneBefore; uniform float toneBeforeExtremes; uniform float useToneZones; uniform float useToneChroma;
uniform float hslActive; uniform float useLum; uniform float useHsl;
uniform float mixVersion; uniform float mixGateFull; uniform float mixGateLumExp;
uniform float mixerProPhoto; uniform float ppGate; uniform float ppChromaGate;
uniform float vibMode; uniform float vibrance;
uniform float shadowTint;
uniform float shadowTintK;
uniform float shadowTintDark;
uniform float2 shadowTintRB;
uniform float4 stw0;
uniform float4 stw1;
uniform float useMixer; uniform float3 mix0; uniform float3 mix1; uniform float3 mix2; uniform float3 mixOff;
uniform float useMap; uniform float3 mapS; uniform float3 mapH; uniform float mapAmount;
uniform float usePreset; uniform float3 pm0; uniform float3 pm1; uniform float3 pm2; uniform float3 pmOff; uniform float presetStrength;
uniform float posterize; uniform float threshold;
uniform float useMelissa; uniform float deferCurves; uniform float useMaster;
uniform float useGrade; uniform float gradeAfterPreset;
uniform float gradeY[20]; uniform float gradeCb[20]; uniform float gradeCr[20];
uniform shader cubeA; uniform shader cubeB;
uniform float useCube; uniform float cubeSize; uniform float cubeStrength;
uniform float useProfileCube; uniform float profileCubeSize; uniform float profileCubeTop;
uniform float pointCount;
uniform float3 toPro0; uniform float3 toPro1; uniform float3 toPro2;
uniform float3 fromPro0; uniform float3 fromPro1; uniform float3 fromPro2;
uniform float pcHue[8]; uniform float pcSat[8]; uniform float pcLum[8];
uniform float pcScale0[8]; uniform float pcScale1[8]; uniform float pcScale2[8];
uniform float pcH0[8]; uniform float pcH1[8]; uniform float pcH2[8]; uniform float pcH3[8];
uniform float pcS0[8]; uniform float pcS1[8]; uniform float pcS2[8]; uniform float pcS3[8];
uniform float pcL0[8]; uniform float pcL1[8]; uniform float pcL2[8]; uniform float pcL3[8];
uniform float pcTurn[8]; uniform float pcLogS[8]; uniform float pcLogV[8]; uniform float pcVar[8]; uniform float pcVis[8];

// Die Tabellen werden mit naechstem Nachbarn abgetastet und hier in einfacher Gleitkomma
// zwischen zwei Eintraegen gemischt, wie SampleTable im Prozessor. Ueber die lineare Abtastung
// der Karte kippten gemessen (RTX 5060) rund drei Prozent der Werte der Kette um eine Stufe gegen
// den Prozessor, ueber Skia auf dem Prozessor nicht; die Schaerfe danach machte daraus bis 5
// Stufen. Vermutet: die Karte mischt mit grob gestuften Gewichten oder in geringerer Genauigkeit.
float tableEntry(float row, float x) {
    half4 t = tables.eval(float2(x + 0.5, row + 0.5));
    return float(t.r) + float(t.g);
}
float tableAt(float row, float x) {
    float x0 = floor(x);
    float f = x - x0;
    float a = tableEntry(row, x0);
    if (f <= 0.0) return a;
    return a + (tableEntry(row, min(x0 + 1.0, 4096.0)) - a) * f;
}
float tab(float row, float v) {
    v = clamp(v, 0.0, 1.0);
    return tableAt(row, v * 4096.0);
}
// L* eines Grauwerts (GrayVToLightness im Prozessor), linear ueber die Tabelle der Zeile 0.
float lstarOf(float v) {
    float y = tab(0.0, clamp(v, 0.0, 1.0));
    return y > 0.008856 ? 116.0 * pow(y, 1.0 / 3.0) - 16.0 : 903.3 * y;
}
// HighlightLiftChromaExcess: Buntheit je Bildpunkt aus dem Hub der Lichter, Faktor minus 1. Mit
// highlightChromaByGain (Fassung 1) gehen warme Farben mit dem Abdunkeln zur Verstaerkung ueber.
float hlChromaExcess(float gray, float shift, float detailShift, float warmth) {
    if (shift >= 0.0) return 0.0;
    float l = lstarOf(gray);
    float down = l - lstarOf(gray + shift + detailShift);
    float dark = down > 3.5 ? max(0.75, exp(-0.022 * (down - 3.5))) : 1.0;
    float bright = down > 4.0 ? min(1.07, exp(0.009 * (down - 4.0))) : 1.0;
    float w = clamp((l - 50.0) / 20.0, 0.0, 1.0);
    w = w * w * (3.0 - 2.0 * w);
    float excess = dark + (bright - dark) * w - 1.0;
    if (highlightChromaByGain < 0.5) return excess;
    float asGain = (clamp(gray + shift + detailShift, 0.0, 1.0) - gray) / (gray + 0.055);
    float t = clamp((down - 12.0) / 22.0, 0.0, 1.0);
    t = t * t * (3.0 - 2.0 * t);
    float share = t * clamp((90.0 - l) / 25.0, 0.0, 1.0) * warmth;
    return excess + share * (asGain - excess);
}
// GainZoneValue: ein Kanal unter der Verstaerkung der gehobenen Tiefen (Fassung 1). Die Tabellen
// ueber Zwischenwerte, nie als Argument eines zweiten Aufrufs (siehe FALLE oben).
float gainZone(float v, float gain) {
    float pixel = clamp(tab(9.0, v), 0.0, 1.0);
    float lin = tab(0.0, pixel) * gain;
    return lin >= 1.0 ? 1.0 : tab(1.0, lin);
}
float hueTab(float row, float h) {
    return tableAt(row, clamp(h / 360.0 * 4096.0, 0.0, 4096.0));
}
// Ein Wert des Basisrasters, bilinear; g ist schon geklemmt und auf die Punktmitte verschoben,
// bleibt also innerhalb seines Blocks. Gemischt wird wie bei den Tabellen hier in einfacher
// Gleitkomma aus vier Eintraegen mit naechstem Nachbarn, nicht ueber die lineare Abtastung der Karte.
float gridEntry(float2 c, float block) {
    half4 t = baseGrid.eval(float2(c.x + 0.5, c.y + 0.5 + block * baseSize.y));
    return float(t.r) + float(t.g);
}
float gridValue(float2 g, float block) {
    float2 u = g - 0.5;
    float2 c0 = floor(u);
    float2 f = u - c0;
    float2 c1 = min(c0 + 1.0, baseSize - 1.0);
    float v00 = gridEntry(c0, block);
    float v01 = gridEntry(float2(c1.x, c0.y), block);
    float v10 = gridEntry(float2(c0.x, c1.y), block);
    float v11 = gridEntry(c1, block);
    float top = v00 + (v01 - v00) * f.x;
    float bottom = v10 + (v11 - v10) * f.x;
    return top + (bottom - top) * f.y;
}
float3 rgbToHsl(float3 c) {
    float mx = max(c.r, max(c.g, c.b));
    float mn = min(c.r, min(c.g, c.b));
    float l = (mx + mn) / 2.0;
    if (abs(mx - mn) < 0.00001) return float3(0.0, 0.0, l);
    float d = mx - mn;
    float s = l > 0.5 ? d / (2.0 - mx - mn) : d / (mx + mn);
    float h;
    if (mx == c.r) { h = (c.g - c.b) / d + (c.g < c.b ? 6.0 : 0.0); }
    else if (mx == c.g) { h = (c.b - c.r) / d + 2.0; }
    else { h = (c.r - c.g) / d + 4.0; }
    return float3(h * 60.0, s, l);
}
float hueToRgb(float p, float q, float t) {
    if (t < 0.0) t += 1.0;
    if (t > 1.0) t -= 1.0;
    if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
    if (t < 0.5) return q;
    if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
    return p;
}
float3 hslToRgb(float h, float s, float l) {
    if (s <= 0.0) return float3(l);
    float q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
    float p = 2.0 * l - q;
    float hk = h / 360.0;
    return float3(hueToRgb(p, q, hk + 1.0 / 3.0), hueToRgb(p, q, hk), hueToRgb(p, q, hk - 1.0 / 3.0));
}
float satGain(float v, float a) {
    a = clamp(a, -1.0, 1.0);
    if (a == 0.0) return v;
    if (a < 0.0) return v * (1.0 + a);
    if (v <= 0.0) return 0.0;
    if (v >= 1.0) return 1.0;
    return 1.0 - (1.0 - v) * exp(-a * v / (1.0 - v));
}
// RestoreHueGate: der Restore der Tiefen nur, solange die Kurven den Farbton hoechstens 30 Grad
// gedreht haben, auslaufend bis 60 Grad.
float restoreHueGate(float3 c0, float3 c1) {
    float a0 = c0.r - 0.5 * (c0.g + c0.b); float k0 = 0.8660254 * (c0.g - c0.b);
    float a1 = c1.r - 0.5 * (c1.g + c1.b); float k1 = 0.8660254 * (c1.g - c1.b);
    float lengths = sqrt((a0 * a0 + k0 * k0) * (a1 * a1 + k1 * k1));
    if (lengths < 0.0000001) return 0.0;
    float t = clamp(((a0 * a1 + k0 * k1) / lengths - 0.5) / (0.8660254 - 0.5), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}
float bandGain(float v, float a) {
    a = clamp(a, -1.0, 1.0);
    if (a >= 0.0) return v * (1.0 + a * (1.0 - v));
    return v * (1.0 + a);
}
float quant(float v, float d) {
    float s = v * 255.0 + 0.5 + d;
    if (s <= 0.0) return 0.0;
    if (s >= 255.0) return 255.0;
    return floor(s);
}
// Rundet wie Math.Round: genau auf der Mitte zur geraden Zahl. Die Tontrennung trifft die Mitte
// wirklich, bei halbtransparenten Bildpunkten (Byte durch Alpha). roundEven selbst ist in
// Laufzeit-Shadern nicht freigegeben.
float roundHalfEven(float x) {
    float r = floor(x + 0.5);
    if (r - x == 0.5 && mod(r, 2.0) == 1.0) r -= 1.0;
    return r;
}
float stepRound(float v, float steps) {
    return roundHalfEven(roundHalfEven(clamp(v, 0.0, 1.0) * steps) / steps * 255.0) / 255.0;
}

// ApplyColorGrade. Die vier Zonentabellen sind auf dem Prozessor schon mit ihren Versaetzen zu
// drei Tabellen zusammengefasst; die Abtastung ist SampleGradeWeight.
float3 colorGrade(float3 c) {
    float y = 0.299 * c.r + 0.587 * c.g + 0.114 * c.b;
    float pos = y * 20.0 - 0.5;
    float i0 = clamp(floor(pos), 0.0, 19.0);
    float i1 = min(19.0, i0 + 1.0);
    float f = clamp(pos - i0, 0.0, 1.0);
    if (pos <= 0.0) { i0 = 0.0; i1 = 0.0; f = 0.0; }
    if (pos >= 19.0) { i0 = 19.0; i1 = 19.0; f = 0.0; }
    float3 a = float3(0.0); float3 b = float3(0.0);
    for (int k = 0; k < 20; k++) {
        float3 v = float3(gradeY[k], gradeCb[k], gradeCr[k]);
        if (float(k) == i0) a = v;
        if (float(k) == i1) b = v;
    }
    float3 d = a + (b - a) * f;
    float dR = d.x + d.z / 0.713;
    float dB = d.x + d.y / 0.564;
    float dG = d.x - (0.299 * d.z / 0.713 + 0.114 * d.y / 0.564) / 0.587;
    return clamp(c + float3(dR, dG, dB), 0.0, 1.0);
}

// SampleCubeLutF: trilinear, wie TrilinearChannel. Die Tabelle liegt als Bild size*size x size
// (x = r + b * size, y = g), Rot und Gruen in cubeA, Blau in cubeB, je Wert zwei Kanaele.
float3 cubeAt(float r, float g, float b) {
    float2 q = float2(r + b * cubeSize + 0.5, g + 0.5);
    half4 ta = cubeA.eval(q);
    half4 tb = cubeB.eval(q);
    return float3(float(ta.x) + float(ta.y), float(ta.z) + float(ta.w), float(tb.x) + float(tb.y));
}
float3 sampleCube(float3 c) {
    float maxIndex = cubeSize - 1.0;
    float3 fc = clamp(c, 0.0, 1.0) * maxIndex;
    float3 c0 = floor(fc);
    float3 c1 = min(float3(maxIndex), c0 + 1.0);
    float3 t = fc - c0;
    float3 c000 = cubeAt(c0.r, c0.g, c0.b); float3 c100 = cubeAt(c1.r, c0.g, c0.b);
    float3 c010 = cubeAt(c0.r, c1.g, c0.b); float3 c110 = cubeAt(c1.r, c1.g, c0.b);
    float3 c001 = cubeAt(c0.r, c0.g, c1.b); float3 c101 = cubeAt(c1.r, c0.g, c1.b);
    float3 c011 = cubeAt(c0.r, c1.g, c1.b); float3 c111 = cubeAt(c1.r, c1.g, c1.b);
    float3 c00 = c000 + (c100 - c000) * t.r;
    float3 c10 = c010 + (c110 - c010) * t.r;
    float3 c01 = c001 + (c101 - c001) * t.r;
    float3 c11 = c011 + (c111 - c011) * t.r;
    float3 cc0 = c00 + (c10 - c00) * t.g;
    float3 cc1 = c01 + (c11 - c01) * t.g;
    return cc0 + (cc1 - cc0) * t.b;
}

// PointColorMath, in Gleitkomma statt Double. VB-Mod behaelt das Vorzeichen des Dividenden.
const float TWO_PI = 6.283185307179586;
float vbMod(float x, float m) {
    float q = x / m;
    return x - m * (q < 0.0 ? -floor(-q) : floor(q));
}
float srgbEncode(float v) {
    if (v <= 0.0031308) return 12.92 * v;
    return 1.055 * pow(v, 1.0 / 2.4) - 0.055;
}
float srgbDecode(float v) {
    if (v <= 0.04045) return v / 12.92;
    return pow((v + 0.055) / 1.055, 2.4);
}
// ProPhotoHue: HSV-Farbton (Grad) einer sRGB-Farbe in linearem ProPhoto, fuer die Bandsuche des
// Farbmischers (ProPhotoBandHue). Die feste sRGB-Kurve, weil Zeile 0 der Tabelle nicht immer
// gefuellt ist. Ohne Buntheit 0 wie im Prozessor.
float proPhotoHue(float3 c) {
    float lr = srgbDecode(clamp(c.r, 0.0, 1.0));
    float lg = srgbDecode(clamp(c.g, 0.0, 1.0));
    float lb = srgbDecode(clamp(c.b, 0.0, 1.0));
    float pr = 0.529214 * lr + 0.330063 * lg + 0.140723 * lb;
    float pg = 0.098324 * lr + 0.873625 * lg + 0.028051 * lb;
    float pb = 0.016879 * lr + 0.117714 * lg + 0.865407 * lb;
    float mx = max(pr, max(pg, pb));
    float d = mx - min(pr, min(pg, pb));
    if (d <= 0.0000000001) return 0.0;
    float hh;
    if (mx == pr) { hh = (pg - pb) / d; if (hh < 0.0) hh += 6.0; }
    else if (mx == pg) { hh = (pb - pr) / d + 2.0; }
    else { hh = (pr - pg) / d + 4.0; }
    return hh * 60.0;
}
// Dreht den HSV-Farbton einer sRGB-Farbe in linearem ProPhoto um deg Grad; HSV-Saettigung und
// Wert bleiben (ApplyHueInProPhotoHsv im Prozessor).
float3 rotateHueProPhoto(float3 c, float deg) {
    float lr = srgbDecode(clamp(c.r, 0.0, 1.0));
    float lg = srgbDecode(clamp(c.g, 0.0, 1.0));
    float lb = srgbDecode(clamp(c.b, 0.0, 1.0));
    float pr = 0.529214 * lr + 0.330063 * lg + 0.140723 * lb;
    float pg = 0.098324 * lr + 0.873625 * lg + 0.028051 * lb;
    float pb = 0.016879 * lr + 0.117714 * lg + 0.865407 * lb;
    float mx = max(pr, max(pg, pb));
    float mn = min(pr, min(pg, pb));
    if (mx <= 0.0000001 || mx - mn <= 0.0000001) return c;
    float hp = vbMod(vbMod(proPhotoHue(c) + deg, 360.0) + 360.0, 360.0) / 60.0;
    float sector = vbMod(floor(hp), 6.0);
    float f = hp - floor(hp);
    float rising = mn + (mx - mn) * f;
    float falling = mx - (mx - mn) * f;
    if (sector == 0.0) { pr = mx; pg = rising; pb = mn; }
    else if (sector == 1.0) { pr = falling; pg = mx; pb = mn; }
    else if (sector == 2.0) { pr = mn; pg = mx; pb = rising; }
    else if (sector == 3.0) { pr = mn; pg = falling; pb = mx; }
    else if (sector == 4.0) { pr = rising; pg = mn; pb = mx; }
    else { pr = mx; pg = mn; pb = falling; }
    float nr = 2.034515 * pr - 0.727257 * pg - 0.307258 * pb;
    float ng = -0.228704 * pr + 1.23143 * pg - 0.002726 * pb;
    float nb = -0.008573 * pr - 0.153316 * pg + 1.161889 * pb;
    return float3(srgbEncode(clamp(nr, 0.0, 1.0)), srgbEncode(clamp(ng, 0.0, 1.0)), srgbEncode(clamp(nb, 0.0, 1.0)));
}
// x: Farbton, y: Saettigung, z: Wert; w: 0, wenn der Bildpunkt zu dunkel ist.
float4 toHsv(float3 c) {
    float mx = max(c.r, max(c.g, c.b));
    float mn = min(c.r, min(c.g, c.b));
    if (mx <= 0.000001) return float4(0.0, 0.0, mx, 0.0);
    float ch = mx - mn;
    float s = ch / mx;
    float h;
    if (ch <= 0.0) h = 0.0;
    else if (mx == c.r) h = vbMod((c.g - c.b) / ch, 6.0);
    else if (mx == c.g) h = (c.b - c.r) / ch + 2.0;
    else h = (c.r - c.g) / ch + 4.0;
    h = h / 6.0 * TWO_PI;
    if (h < 0.0) h += TWO_PI;
    return float4(h, s, mx, 1.0);
}
float3 fromHsv(float h, float s, float v) {
    float hh = vbMod(h / TWO_PI * 6.0, 6.0);
    if (hh < 0.0) hh += 6.0;
    float c = v * s;
    float x = c * (1.0 - abs(vbMod(hh, 2.0) - 1.0));
    float m = v - c;
    float sector = floor(hh);
    float3 o;
    if (sector == 0.0) o = float3(c, x, 0.0);
    else if (sector == 1.0) o = float3(x, c, 0.0);
    else if (sector == 2.0) o = float3(0.0, c, x);
    else if (sector == 3.0) o = float3(0.0, x, c);
    else if (sector == 4.0) o = float3(x, 0.0, c);
    else o = float3(c, 0.0, x);
    return o + m;
}
// Der Farbmischer im HSV von linearem ProPhoto (ApplyMixerInProPhoto): c ist der Bildpunkt, q die
// Fuehrung, beide in sRGB mit Gamma. Zeile 11 und 12 tragen Farbton und Saettigung ueber dem
// Farbton der Fuehrung in Grad.
float3 toProPhotoLinear(float3 c) {
    float3 l = float3(srgbDecode(clamp(c.r, 0.0, 1.0)), srgbDecode(clamp(c.g, 0.0, 1.0)), srgbDecode(clamp(c.b, 0.0, 1.0)));
    return max(float3(dot(toPro0, l), dot(toPro1, l), dot(toPro2, l)), float3(0.0));
}
float3 mixerProPhotoPixel(float3 c, float3 q) {
    float4 hsv = toHsv(toProPhotoLinear(c));
    if (hsv.w < 0.5) return c;
    float4 g = toHsv(toProPhotoLinear(q));
    if (g.w < 0.5) return c;
    float gate = min(1.0, g.y / ppGate);
    gate = gate * gate * (3.0 - 2.0 * gate);
    if (ppChromaGate > 0.0) {
        float chroma = max(q.r, max(q.g, q.b)) - min(q.r, min(q.g, q.b));
        float cg = min(1.0, max(0.0, chroma) / ppChromaGate);
        gate *= cg * cg * (3.0 - 2.0 * cg);
    }
    if (gate <= 0.0) return c;
    float gh = g.x * 360.0 / TWO_PI;
    float h = hsv.x + hueTab(11.0, gh) * 360.0 * gate * TWO_PI / 360.0;
    float s = satGain(hsv.y, hueTab(12.0, gh) * gate);
    float3 o = max(fromHsv(h, s, hsv.z), float3(0.0));
    o = float3(dot(fromPro0, o), dot(fromPro1, o), dot(fromPro2, o));
    return float3(srgbEncode(clamp(o.r, 0.0, 1.0)), srgbEncode(clamp(o.g, 0.0, 1.0)), srgbEncode(clamp(o.b, 0.0, 1.0)));
}
float wrapAngle(float d) {
    float r = vbMod(d + 3.141592653589793, TWO_PI);
    if (r < 0.0) r += TWO_PI;
    return r - 3.141592653589793;
}
float smoothedRamp(float x, float p0, float p1, float p2, float p3, float riseExp, float fallExp) {
    float rise;
    if (x >= p1) rise = 1.0;
    else if (x <= p0) rise = 0.0;
    else { float t = (x - p0) / (p1 - p0); rise = pow(t * t * (3.0 - 2.0 * t), riseExp); }
    float fall;
    if (x <= p2) fall = 1.0;
    else if (x >= p3) fall = 0.0;
    else { float t = (p3 - x) / (p3 - p2); fall = pow(t * t * (3.0 - 2.0 * t), fallExp); }
    return min(rise, fall);
}
// Die Felder eines Farbfelds, ausgelesen in der Schleife: SkSL erlaubt Feldzugriffe nur mit
// Schleifenindex oder Konstanten, nicht mit einem Funktionsparameter.
float selectionWeight(float s, float ev, float d, float pSat, float pLum, float3 scale,
                      float4 hp, float4 sp, float4 lp) {
    return smoothedRamp(d * scale.x, hp.x, hp.y, hp.z, hp.w, 1.0282, 1.0282) *
           smoothedRamp(pSat + (s - pSat) * scale.y, sp.x, sp.y, sp.z, sp.w, 1.8348, 0.9897) *
           smoothedRamp(pLum + (ev - pLum) * scale.z, lp.x, lp.y, lp.z, lp.w, 2.7765, 1.1354) *
           min(1.0, s / 0.0578);
}
// PointColorMath.Apply: alle Farbfelder nacheinander; Rueckgabe das Gewicht des angezeigten.
float applyPointColors(inout float3 c) {
    float shown = -1.0;
    for (int i = 0; i < 8; i++) {
        if (float(i) >= pointCount) break;
        float pHue = pcHue[i]; float pSat = pcSat[i]; float pLum = pcLum[i]; float pVar = pcVar[i];
        float3 scale = float3(pcScale0[i], pcScale1[i], pcScale2[i]);
        float4 hp = float4(pcH0[i], pcH1[i], pcH2[i], pcH3[i]);
        float4 sp = float4(pcS0[i], pcS1[i], pcS2[i], pcS3[i]);
        float4 lp = float4(pcL0[i], pcL1[i], pcL2[i], pcL3[i]);
        float3 q = max(c, float3(0.0));
        float4 hsv = toHsv(q);
        if (pcVis[i] > 0.5) {
            shown = hsv.w > 0.5 ? selectionWeight(hsv.y, srgbEncode(min(1.0, hsv.z)), wrapAngle(hsv.x - pHue), pSat, pLum, scale, hp, sp, lp) : 0.0;
        }
        if (hsv.w < 0.5) continue;
        float ev = srgbEncode(min(1.0, hsv.z));
        float d = wrapAngle(hsv.x - pHue);
        float w = selectionWeight(hsv.y, ev, d, pSat, pLum, scale, hp, sp, lp);
        if (w <= 0.0) continue;
        float turn = w * (pcTurn[i] + pVar * d);
        float logS = w * pcLogS[i];
        float logV = w * pcLogV[i];
        if (pVar != 0.0) {
            float s2 = max(0.0001, min(1.0, pSat + (hsv.y - pSat) * exp2(0.7904 * pVar)));
            float e2 = max(0.0001, min(1.0, pLum + (ev - pLum) * exp2(0.2123 * pVar)));
            logS += w * log2(s2 / max(0.0001, hsv.y));
            logV += w * log2(srgbDecode(e2) / max(0.000001, srgbDecode(ev)));
        }
        float3 n = fromHsv(hsv.x + turn, clamp(hsv.y * exp2(logS), 0.0, 1.0), hsv.z * exp2(logV));
        c = min(n, max(q, float3(1.0))) + (c - q);
    }
    return shown;
}

// Aus dem Byte gerechnet wie im Prozessor (Byte / 255, vormultipliziert Byte * (1 / Alpha)),
// damit Werte auf einer Stufengrenze auf derselben Seite landen.
float3 decodePixel(half4 pix, float a255) {
    float3 c = floor(float3(pix.rgb) * 255.0 + 0.5);
    if (a255 < 255.0 && premulIn > 0.5) {
        c = min(c * (1.0 / a255), float3(1.0));
    } else {
        c = c / 255.0;
    }
    return c;
}

// ApplyRawStageToneCore: die Tabelle der Zeile row auf hellstem und dunkelstem Kanal, der mittlere
// linear dazwischen. Zeile 18 ist der Vorgriff auf die RAW-Stufe, Zeile 8 die Tonwertkurve davor
// (ToneBeforeByExtremes, Belichtung an fertigen Bildern in der Fassung 1).
float3 extremesTone(float3 c, float row) {
    float rr = c.r; float gg = c.g; float bb = c.b;
    float hi = max(rr, max(gg, bb)); float lo = min(rr, min(gg, bb));
    float hiOut = tab(row, hi);
    float hiLin = tab(0.0, hi); float loLin = tab(0.0, lo);
    float span = hiLin - loLin;
    if (hi - lo < 0.000001 || span < 0.0000001) {
        rr = hiOut; gg = hiOut; bb = hiOut;
    } else {
        // Jeder Tabellenzugriff fuer sich, nie tab im Argument von tab: verschachtelt lieferte
        // Skia auf dem Raster-Weg der Pruefung falsche Werte (gemessen, Ergebnis fast schwarz).
        float loOut = tab(row, lo);
        float loOutLin = tab(0.0, loOut);
        float hiOutLin = tab(0.0, hiOut);
        float s = (hiOutLin - loOutLin) / span;
        float rLin = tab(0.0, rr); float gLin = tab(0.0, gg); float bLin = tab(0.0, bb);
        float rOut = clamp(loOutLin + (rLin - loLin) * s, 0.0, 1.0);
        float gOut = clamp(loOutLin + (gLin - loLin) * s, 0.0, 1.0);
        float bOut = clamp(loOutLin + (bLin - loLin) * s, 0.0, 1.0);
        rr = tab(1.0, rOut); gg = tab(1.0, gOut); bb = tab(1.0, bOut);
    }
    return float3(rr, gg, bb);
}

// ApplyRawStageToneProPhoto: der Vorgriff in linearem ProPhoto, wie die RAW-Stufe mit WideToneStage.
float3 rawTonePro(float3 c) {
    float rr = c.r; float gg = c.g; float bb = c.b;
    float3 l = float3(tab(0.0, rr), tab(0.0, gg), tab(0.0, bb));
    float3 q = max(float3(dot(toPro0, l), dot(toPro1, l), dot(toPro2, l)), float3(0.0));
    float hi = max(q.r, max(q.g, q.b)); float lo = min(q.r, min(q.g, q.b));
    // Jeder Tabellenzugriff fuer sich, nie tab im Argument von tab (siehe unten).
    float hiG = tab(1.0, clamp(hi, 0.0, 1.0));
    float hiT = tab(18.0, hiG);
    float hiOut = tab(0.0, hiT);
    float3 o = float3(hiOut);
    if (hi - lo >= 0.0000001) {
        float loG = tab(1.0, clamp(lo, 0.0, 1.0));
        float loT = tab(18.0, loG);
        float loOut = tab(0.0, loT);
        float k = (hiOut - loOut) / (hi - lo);
        o = float3(loOut) + (q - float3(lo)) * k;
        // SpreadAroundLuminance: Fassung 1 der Farbe heller Flaechen, die Buntheit waechst um die
        // Helligkeit wie mit der gemeinsamen Schulter, gedeckelt an sRGB. Jeder Tabellenzugriff fuer sich.
        if (useJoint > 0.5) {
            float jl = tab(28.0, loG);
            float jg = tab(29.0, hiG);
            float jlv = clamp(jl * jg, 0.0, 1.0);
            float jt = tab(30.0, jlv);
            float loJ = loOut + (jt - loOut) * jointW;
            float spread0 = hiOut - loOut;
            if (spread0 > 0.0000001) {
                float gain = (hiOut - loJ) / spread0;
                if (gain > 1.0) {
                    float y = 0.2880402 * o.r + 0.7118741 * o.g + 0.0000857 * o.b;
                    float3 d = o - float3(y);
                    float a0 = y * (fromPro0.x + fromPro0.y + fromPro0.z); float b0 = dot(fromPro0, d);
                    float a1 = y * (fromPro1.x + fromPro1.y + fromPro1.z); float b1 = dot(fromPro1, d);
                    float a2 = y * (fromPro2.x + fromPro2.y + fromPro2.z); float b2 = dot(fromPro2, d);
                    if (b0 > 0.0000001) gain = min(gain, (1.0 - a0) / b0); else if (b0 < -0.0000001) gain = min(gain, -a0 / b0);
                    if (b1 > 0.0000001) gain = min(gain, (1.0 - a1) / b1); else if (b1 < -0.0000001) gain = min(gain, -a1 / b1);
                    if (b2 > 0.0000001) gain = min(gain, (1.0 - a2) / b2); else if (b2 < -0.0000001) gain = min(gain, -a2 / b2);
                    if (gain > 1.0) o = float3(y) + gain * d;
                }
            }
        }
    }
    float3 sl = clamp(float3(dot(fromPro0, o), dot(fromPro1, o), dot(fromPro2, o)), 0.0, 1.0);
    rr = tab(1.0, sl.r); gg = tab(1.0, sl.g); bb = tab(1.0, sl.b);
    return float3(rr, gg, bb);
}

// ToneByExtremes: hellster und dunkelster Kanal (linear) durch die Tabellenzeile, abgetastet am
// Gammawert, der mittlere an derselben Stelle zwischen beiden. Jeder Tabellenzugriff fuer sich.
float3 toneByExtremes(float3 q, float row) {
    float hi = max(q.r, max(q.g, q.b)); float lo = min(q.r, min(q.g, q.b));
    float hiG = tab(1.0, clamp(hi, 0.0, 1.0));
    float hiOut = tab(row, hiG);
    float3 o = float3(hiOut);
    if (hi - lo >= 0.0000001) {
        float loG = tab(1.0, clamp(lo, 0.0, 1.0));
        float loOut = tab(row, loG);
        float k = (hiOut - loOut) / (hi - lo);
        o = float3(loOut) + (q - float3(lo)) * k;
    }
    return o;
}

// ApplyWhiteBalanceStage mit Rampe: zurueck vor die ACR3-Kurve, Matrix, wieder durch die Kurve.
float3 whiteBalanceOnRamp(float3 lin) {
    float3 q = lin;
    if (wbRampPro > 0.5) q = max(float3(dot(toPro0, lin), dot(toPro1, lin), dot(toPro2, lin)), float3(0.0));
    float3 s = toneByExtremes(q, 22.0);
    float3 a = clamp(float3(dot(wb0, s), dot(wb1, s), dot(wb2, s)), 0.0, 1.0);
    float3 o = toneByExtremes(a, 23.0);
    if (wbRampPro > 0.5) o = float3(dot(fromPro0, o), dot(fromPro1, o), dot(fromPro2, o));
    return clamp(o, 0.0, 1.0);
}

// ApplySaturationBeforeCurve: vor die ACR3-Kurve, Abstand von der Leuchtdichte mal Faktor, zurueck.
float3 saturateBeforeCurve(float3 c) {
    float3 lin = float3(tab(0.0, c.r), tab(0.0, c.g), tab(0.0, c.b));
    float3 q = max(float3(dot(toPro0, lin), dot(toPro1, lin), dot(toPro2, lin)), float3(0.0));
    float3 s = toneByExtremes(q, 32.0);
    float y = dot(satLuma, s);
    float3 reach = float3(1.0) - satLuma;
    float3 o = toneByExtremes(clamp(float3(y) + clamp((s - float3(y)) * satFactor, -reach, reach), 0.0, 1.0), 33.0);
    o = clamp(float3(dot(fromPro0, o), dot(fromPro1, o), dot(fromPro2, o)), 0.0, 1.0);
    return float3(tab(1.0, o.r), tab(1.0, o.g), tab(1.0, o.b));
}

// ScaleShadowSaturation: die Daempfung der Tiefen der RAW-Stufe, linear um die Helligkeit.
float3 scaleShadow(float3 c, float undo) {
    float3 l = float3(tab(0.0, c.r), tab(0.0, c.g), tab(0.0, c.b));
    float yl = 0.2126 * l.r + 0.7152 * l.g + 0.0722 * l.b;
    float f = tab(19.0, yl);
    if (undo > 0.5) f = 1.0 / max(f, 0.05);
    float3 o = clamp(float3(yl) + f * (l - float3(yl)), 0.0, 1.0);
    return float3(tab(1.0, o.r), tab(1.0, o.g), tab(1.0, o.b));
}

// PreMixerStages: die Stufen bis vor den HSL-Block, fuer den Bildpunkt und fuer seine
// Fuehrungsfarbe. Rueckgabe: Farbe und die Saettigung vor der Tonstufe.
// ApplyCurvesInMelissa: Kurven in ProPhoto-Primaerfarben mit sRGB-Gammakurve. Vor dem Farbmischer
// (preMixer) oder dahinter (main, deferCurves), wie CurvesAfterMixer im Prozessor.
float3 curvesMelissa(float3 c) {
    float3 l = float3(tab(0.0, c.r), tab(0.0, c.g), tab(0.0, c.b));
    float3 pp = float3(0.529214 * l.r + 0.330063 * l.g + 0.140723 * l.b,
                       0.098324 * l.r + 0.873625 * l.g + 0.028051 * l.b,
                       0.016879 * l.r + 0.117714 * l.g + 0.865407 * l.b);
    // Ohne verschachtelte Tabellenzugriffe: Skias Prozessor-Weg fuer Laufzeit-Shader rechnete
    // tab(5.0, tab(1.0, x)) gemessen falsch (viel zu hell), die Karte richtig.
    float gr0 = tab(1.0, clamp(pp.r, 0.0, 1.0));
    float gg0 = tab(1.0, clamp(pp.g, 0.0, 1.0));
    float gb0 = tab(1.0, clamp(pp.b, 0.0, 1.0));
    // Die Hauptkurve nach der RGBTone-Regel (MasterCurveByExtremes im Prozessor).
    if (useMaster > 0.5) {
        float hiM = max(gr0, max(gg0, gb0));
        float loM = min(gr0, min(gg0, gb0));
        float hiOutM = tab(24.0, hiM);
        if (hiM - loM < 0.0000001) {
            gr0 = hiOutM; gg0 = hiOutM; gb0 = hiOutM;
        } else {
            float loOutM = tab(24.0, loM);
            float kM = (hiOutM - loOutM) / (hiM - loM);
            gr0 = loOutM + (gr0 - loM) * kM;
            gg0 = loOutM + (gg0 - loM) * kM;
            gb0 = loOutM + (gb0 - loM) * kM;
        }
    }
    float cr0 = tab(5.0, gr0);
    float cg0 = tab(6.0, gg0);
    float cb0 = tab(7.0, gb0);
    pp = float3(tab(0.0, cr0), tab(0.0, cg0), tab(0.0, cb0));
    float3 nn = float3(2.034515 * pp.r - 0.727257 * pp.g - 0.307258 * pp.b,
                       -0.228704 * pp.r + 1.23143 * pp.g - 0.002726 * pp.b,
                       -0.008573 * pp.r - 0.153316 * pp.g + 1.161889 * pp.b);
    return float3(tab(1.0, clamp(nn.r, 0.0, 1.0)), tab(1.0, clamp(nn.g, 0.0, 1.0)), tab(1.0, clamp(nn.b, 0.0, 1.0)));
}

// AddProfileCube: der Abstand der Profiltabellen nach dem Weissabgleich, trilinear, gelesen an der
// Farbe vor der Stufe. Liegt im Bild der Cube-LUT ab der Zeile profileCubeTop.
float3 profileAt(float r, float g, float b) {
    float2 q = float2(r + b * profileCubeSize + 0.5, profileCubeTop + g + 0.5);
    half4 ta = cubeA.eval(q);
    half4 tb = cubeB.eval(q);
    return float3(float(ta.r) + float(ta.g), float(ta.b) + float(ta.a), float(tb.r) + float(tb.g));
}
float3 profileCube(float3 c) {
    float3 p = clamp(c, 0.0, 1.0) * (profileCubeSize - 1.0);
    float3 lo = min(floor(p), float3(profileCubeSize - 2.0));
    float3 f = p - lo;
    float3 hi = lo + float3(1.0);
    float3 l0 = mix(mix(profileAt(lo.r, lo.g, lo.b), profileAt(hi.r, lo.g, lo.b), f.r),
                    mix(profileAt(lo.r, hi.g, lo.b), profileAt(hi.r, hi.g, lo.b), f.r), f.g);
    float3 l1 = mix(mix(profileAt(lo.r, lo.g, hi.b), profileAt(hi.r, lo.g, hi.b), f.r),
                    mix(profileAt(lo.r, hi.g, hi.b), profileAt(hi.r, hi.g, hi.b), f.r), f.g);
    return mix(l0, l1, f.b);
}

// Die Stufen 0 bis 2 (PreMixerStages.ApplyBeforeTone): Vorgriff, Filmnegativ, Weissabgleich, Farbmatrix.
float3 preTone(float3 c) {
    float rr = c.r; float gg = c.g; float bb = c.b;

    if (useRawStage > 0.5 && useRawShadow > 0.5) {
        float3 u0 = scaleShadow(float3(rr, gg, bb), 1.0);
        rr = u0.r; gg = u0.g; bb = u0.b;
    }
    if (useRawStage > 0.5) {
        float3 c0 = float3(rr, gg, bb);
        float3 t = extremesTone(c0, 18.0);
        if (rawPro > 0.5) {
            // RawStageProPhotoWeight: am unteren Anschlag von sRGB der sRGB-Weg, weich ueber 12 Tonwerte.
            float w = clamp((min(c0.r, min(c0.g, c0.b)) - 2.0 / 255.0) / (12.0 / 255.0), 0.0, 1.0);
            if (w > 0.0) t = mix(t, rawTonePro(c0), w);
        }
        rr = t.r; gg = t.g; bb = t.b;
    }
    if (useRawStage > 0.5 && useRawShadow > 0.5) {
        float3 u1 = scaleShadow(float3(rr, gg, bb), 0.0);
        rr = u1.r; gg = u1.g; bb = u1.b;
    }

    if (useNeg > 0.5) {
        rr = tab(2.0, rr); gg = tab(3.0, gg); bb = tab(4.0, bb);
        if (negMono > 0.5) { float gray = 0.299 * rr + 0.587 * gg + 0.114 * bb; rr = gray; gg = gray; bb = gray; }
    }
    if (useWb > 0.5) {
        float3 lin = float3(tab(0.0, rr), tab(0.0, gg), tab(0.0, bb));
        float3 ad = wbRamp > 0.5 ? whiteBalanceOnRamp(lin) : float3(dot(wb0, lin), dot(wb1, lin), dot(wb2, lin));
        float3 before = float3(rr, gg, bb);
        rr = tab(1.0, clamp(ad.r, 0.0, 1.0)); gg = tab(1.0, clamp(ad.g, 0.0, 1.0)); bb = tab(1.0, clamp(ad.b, 0.0, 1.0));
        if (useProfileCube > 0.5) {
            float3 shifted = clamp(float3(rr, gg, bb) + profileCube(before), 0.0, 1.0);
            rr = shifted.r; gg = shifted.g; bb = shifted.b;
        }
    }
    if (useSat > 0.5) {
        float3 sat = saturateBeforeCurve(float3(rr, gg, bb));
        rr = sat.r; gg = sat.g; bb = sat.b;
    }
    if (useCm > 0.5) {
        float3 v = float3(rr, gg, bb);
        float3 n = float3(dot(cm0, v), dot(cm1, v), dot(cm2, v)) + cmOff;
        rr = clamp(n.r, 0.0, 1.0); gg = clamp(n.g, 0.0, 1.0); bb = clamp(n.b, 0.0, 1.0);
    }
    return float3(rr, gg, bb);
}

// Stufe 3, die Tonstufe (PreMixerStages.ApplyTone), auf eine Farbe nach den Stufen 0 bis 2.
// Rueckgabe: Farbe und die Saettigung vor der Tonstufe. surround > 0.5: das Chroma-Tor der
// Fassung 1 des Restores an der Farbe der Umgebung (restoreFloor, voll ab dem Dreifachen).
float4 toneStage(float3 c, float2 p, float surround) {
    float rr = c.r; float gg = c.g; float bb = c.b;
    float satVorTon = 0.0;
    float3 vorTon = float3(rr, gg, bb);
    if (useScalar > 0.5) {
        float vMax = max(rr, max(gg, bb));
        float vMin = min(rr, min(gg, bb));
        float lVor = (vMax + vMin) / 2.0;
        float chromaVor = vMax - vMin;
        if (surround < 0.5) {
            if (lVor < 0.25 && chromaVor > 0.02) {
                float nenner = 1.0 - abs(2.0 * lVor - 1.0);
                if (nenner > 0.00001) {
                    satVorTon = chromaVor / nenner;
                    float torC = min(1.0, (chromaVor - 0.02) / 0.04);
                    torC = torC * torC * (3.0 - 2.0 * torC);
                    float tFade = 1.0;
                    if (lVor > 0.1) { tFade = 1.0 - (lVor - 0.1) / 0.15; tFade = tFade * tFade * (3.0 - 2.0 * tFade); }
                    satVorTon *= torC * tFade;
                }
            }
        } else if (lVor < 0.25 && chromaVor > restoreFloor) {
            float nenner = 1.0 - abs(2.0 * lVor - 1.0);
            if (nenner > 0.00001) {
                satVorTon = chromaVor / nenner;
                float torC = min(1.0, (chromaVor - restoreFloor) / (2.0 * restoreFloor));
                torC = torC * torC * (3.0 - 2.0 * torC);
                float tFade = 1.0;
                if (lVor > 0.1) { tFade = 1.0 - (lVor - 0.1) / 0.15; tFade = tFade * tFade * (3.0 - 2.0 * tFade); }
                satVorTon *= torC * tFade;
            }
        }
        if (toneBeforeExtremes > 0.5) {
            // ToneBefore farbtonerhaltend (ToneBeforeByExtremes), auch ohne Tonzonen und Kurven.
            float3 tb = extremesTone(float3(rr, gg, bb), 8.0);
            rr = tb.r; gg = tb.g; bb = tb.b;
        } else if (useToneZones > 0.5 || useLocal > 0.5 || useMelissa > 0.5) {
            if (useToneBefore > 0.5) { rr = tab(8.0, rr); gg = tab(8.0, gg); bb = tab(8.0, bb); }
        }
        // Helligkeit vor den Tonzonen, fuer die Buntheit von Weiss und Schwarz (ApplyToneChroma).
        float lightnessBefore = 0.299 * rr + 0.587 * gg + 0.114 * bb;
        if (useLocal > 0.5) {
            // LocalToneGray, LocalToneBase.Sample und ApplyLocalToneZones.
            float yl = 0.2126 * tab(0.0, rr) + 0.7152 * tab(0.0, gg) + 0.0722 * tab(0.0, bb);
            float gray = tab(1.0, clamp(yl, 0.0, 1.0));
            float2 g = clamp((p - baseOrigin) / baseStep - 0.5, float2(0.0), baseSize - 1.0) + 0.5;
            float baseA = gridValue(g, 0.0);
            float baseB = gridValue(g, 1.0);
            float smoothValue = gridValue(g, 2.0);
            float baseValue = baseA * gray + baseB;
            float smoothAt = clamp(smoothValue, 0.0, 1.0);
            float detailShift = useLocalDetail > 0.5 ? tab(16.0, smoothAt) * (gray - smoothValue) : 0.0;
            float colorExcess = useLocalColor > 0.5 ? tab(17.0, smoothAt) : 0.0;
            float at = clamp(baseValue, 0.0, 1.0);
            if (useLocalHighlight > 0.5) {
                // HighlightChromaWarmth.
                float hlHi = max(rr, max(gg, bb));
                float hlLo = min(rr, min(gg, bb));
                float warmth = hlHi - hlLo < 0.000001 ? 1.0 : 1.0 - clamp((bb - min(rr, gg)) / (hlHi - hlLo), 0.0, 1.0);
                colorExcess += hlChromaExcess(gray, tab(25.0, at), detailShift, warmth);
            }
            // Mitteltoene (MidtonesGainAt, MidtonesHighlightShift): die Lage der groben Ebene nach dem echten Weg der Tiefen (ein
            // Grau durch die Tonzonen samt Verstaerkung der gehobenen Tiefen, ohne die Lichter), daran
            // die Glocke; die Lichter lesen danach die Basis mal der Verstaerkung.
            float midGain = 1.0;
            float midShift = 0.0;
            if (useMidtones > 0.5) {
                float mPlane = gridValue(g, midBlock);
                float mLin = clamp(0.18 * exp2(mPlane), 0.0, 1.0);
                float mAt = tab(1.0, mLin);
                float mLocal = tab(15.0, mAt);
                float mHigh = tab(31.0, mAt);
                float mShift = mLocal - mAt + 0.0 + (0.0 - mHigh);
                float mZone = tab(9.0, mAt);
                float mT = clamp(mZone + mShift, 0.0, 1.0);
                float mW = useShadowGain > 0.5 ? tab(27.0, mAt) : 0.0;
                if (mW > 0.0) {
                    float mG = tab(26.0, mAt);
                    float mGained = clamp(gainZone(mAt, mG), 0.0, 1.0);
                    mT += mW * (mGained - mT);
                }
                mT = clamp(mT, 0.0, 1.0);
                float mY = tab(0.0, mT);
                float level = log2(max(mY, 0.18 * 0.000244140625) / 0.18);
                float reach = min(1.0, abs(level - midCenter) / midReach);
                float bell = midPeak * (1.0 - reach * reach * (3.0 - 2.0 * reach));
                midGain = exp2(midStops * bell);
                float bLin = tab(0.0, at);
                float moved = tab(1.0, clamp(bLin * midGain, 0.0, 1.0));
                float hMoved = tab(31.0, moved);
                float hAt = tab(31.0, at);
                midShift = hMoved - hAt;
            }
            float shift = tab(15.0, at) - at + detailShift + midShift;
            float lMax = max(rr, max(gg, bb));
            float lMin = min(rr, min(gg, bb));
            float nMax = clamp(tab(9.0, lMax) + shift + colorExcess * (lMax - gray), 0.0, 1.0);
            float nMin = lMax - lMin < 0.000001 ? nMax : clamp(tab(9.0, lMin) + shift + colorExcess * (lMin - gray), 0.0, 1.0);
            // BlendShadowsGain: gehobene Tiefen als Verstaerkung (Fassung 1).
            float gainW = useShadowGain > 0.5 ? tab(27.0, at) : 0.0;
            if (gainW > 0.0) {
                float gain = tab(26.0, at);
                float gd = shadowGainDetail * detailShift;
                if (shadowGainFine < 1.0) {
                    float fineExcess = gainZone(gray, gain) - gainZone(clamp(smoothValue, 0.0, 1.0), gain) - (gray - smoothValue);
                    gd -= (1.0 - shadowGainFine) * fineExcess;
                }
                float gMax = gainZone(lMax, gain) + gd;
                float gMin = (lMax - lMin < 0.000001 ? gMax - gd : gainZone(lMin, gain)) + gd;
                float gMid = (gMax + gMin) * 0.5;
                float spread = shadowGainChroma * (gMax - gMin) + (1.0 - shadowGainChroma) * (nMax - nMin);
                gMax = clamp(gMid + spread * 0.5, 0.0, 1.0);
                gMin = clamp(gMid - spread * 0.5, 0.0, 1.0);
                nMax += gainW * (gMax - nMax);
                nMin += gainW * (gMin - nMin);
            }
            if (lMax - lMin < 0.000001) { rr = nMax; gg = nMax; bb = nMax; }
            else {
                if (nMax < nMin) { float mid = (nMax + nMin) * 0.5; rr = mid; gg = mid; bb = mid; }
                else {
                    float sc = (nMax - nMin) / (lMax - lMin);
                    rr = nMin + (rr - lMin) * sc; gg = nMin + (gg - lMin) * sc; bb = nMin + (bb - lMin) * sc;
                }
            }
            // AddSurroundGainChroma: die Buntheit der geglaetteten Umgebung unter der Verstaerkung.
            if (shadowGainSurround > 0.0 && gainW > 0.0) {
                float sR = gridValue(g, 3.0);
                float sG = gridValue(g, 4.0);
                float sB = gridValue(g, 5.0);
                float lR = tab(0.0, sR);
                float lG = tab(0.0, sG);
                float lB = tab(0.0, sB);
                float sY = clamp(0.2126 * lR + 0.7152 * lG + 0.0722 * lB, 0.0, 1.0);
                float sGray = tab(1.0, sY);
                float sGain = tab(26.0, at);
                float lifted = gainZone(sGray, sGain);
                float shifted = tab(9.0, sGray);
                float k = shadowGainSurround * gainW;
                float zR = tab(9.0, sR);
                float zG = tab(9.0, sG);
                float zB = tab(9.0, sB);
                rr = clamp(rr + k * ((gainZone(sR, sGain) - lifted) - (zR - shifted)), 0.0, 1.0);
                gg = clamp(gg + k * ((gainZone(sG, sGain) - lifted) - (zG - shifted)), 0.0, 1.0);
                bb = clamp(bb + k * ((gainZone(sB, sGain) - lifted) - (zB - shifted)), 0.0, 1.0);
            }
            if (midGain != 1.0) {
                float mr = tab(0.0, rr);
                float mg = tab(0.0, gg);
                float mb = tab(0.0, bb);
                rr = tab(1.0, clamp(mr * midGain, 0.0, 1.0));
                gg = tab(1.0, clamp(mg * midGain, 0.0, 1.0));
                bb = tab(1.0, clamp(mb * midGain, 0.0, 1.0));
            }
        } else if (useToneZones > 0.5) {
            float zMax = max(rr, max(gg, bb));
            float zMin = min(rr, min(gg, bb));
            float newMax = tab(9.0, zMax);
            float newMin = tab(9.0, zMin);
            if (zMax - zMin < 0.000001) { rr = newMax; gg = newMax; bb = newMax; }
            else {
                float sc = (newMax - newMin) / (zMax - zMin);
                rr = newMin + (rr - zMin) * sc; gg = newMin + (gg - zMin) * sc; bb = newMin + (bb - zMin) * sc;
            }
        }
        if (useToneChroma > 0.5) {
            float tf = tab(20.0, clamp(lightnessBefore, 0.0, 1.0));
            float tg = 0.299 * rr + 0.587 * gg + 0.114 * bb;
            rr = clamp(tg + (rr - tg) * tf, 0.0, 1.0);
            gg = clamp(tg + (gg - tg) * tf, 0.0, 1.0);
            bb = clamp(tg + (bb - tg) * tf, 0.0, 1.0);
        }
        if (useMelissa > 0.5) {
            // Hinter dem Farbmischer (deferCurves) kommen die Kurven erst in main.
            if (deferCurves < 0.5) {
                float3 cv = curvesMelissa(float3(rr, gg, bb));
                rr = cv.r; gg = cv.g; bb = cv.b;
            }
        } else {
            rr = tab(5.0, rr); gg = tab(6.0, gg); bb = tab(7.0, bb);
        }
        if (satVorTon > 0.0) satVorTon *= restoreHueGate(vorTon, float3(rr, gg, bb));
    }
    return float4(rr, gg, bb, satVorTon);
}

float4 preMixer(float3 c, float2 p) {
    return toneStage(preTone(c), p, 0.0);
}

// RestoreHeldLuminance und AddSurroundRestore: der Restore der Tonstufe in Fassung 1. px ist der
// Bildpunkt nach der Tonstufe, pre derselbe nach den Stufen 0 bis 2 (die Umgebung ohne Raster). Die
// Farbe der Umgebung vor der Tonwertkurve geht durch dieselbe Tonstufe; was ihr Restore an Farbe
// gibt (Saettigung gehoben, Leuchtdichte gehalten), kommt je Kanal im Linearlicht dazu. Jeder
// Tabellenzugriff fuer sich (siehe oben).
float3 surroundRestore(float3 px, float3 pre, float2 p) {
    float3 q = pre;
    if (restoreFromGrid > 0.5) {
        float2 g = clamp((p - baseOrigin) / baseStep - 0.5, float2(0.0), baseSize - 1.0) + 0.5;
        float qR = gridValue(g, restoreBlock);
        float qG = gridValue(g, restoreBlock + 1.0);
        float qB = gridValue(g, restoreBlock + 2.0);
        q = float3(qR, qG, qB);
    }
    float4 t = toneStage(q, p, 1.0);
    float satS = t.a;
    if (satS <= 0.0) return px;
    float3 hs = rgbToHsl(t.rgb);
    if (satS <= hs.y) return px;
    float3 c0 = hslToRgb(hs.x, hs.y, hs.z);
    float y0 = 0.2126 * srgbDecode(clamp(c0.r, 0.0, 1.0)) + 0.7152 * srgbDecode(clamp(c0.g, 0.0, 1.0)) +
               0.0722 * srgbDecode(clamp(c0.b, 0.0, 1.0));
    float3 c1 = hslToRgb(hs.x, satS, hs.z);
    float3 l1 = float3(srgbDecode(clamp(c1.r, 0.0, 1.0)), srgbDecode(clamp(c1.g, 0.0, 1.0)), srgbDecode(clamp(c1.b, 0.0, 1.0)));
    float y1 = 0.2126 * l1.r + 0.7152 * l1.g + 0.0722 * l1.b;
    if (y1 > 0.0000001) {
        float k = y0 / y1;
        c1 = float3(srgbEncode(clamp(l1.r * k, 0.0, 1.0)), srgbEncode(clamp(l1.g * k, 0.0, 1.0)), srgbEncode(clamp(l1.b * k, 0.0, 1.0)));
    }
    float3 back = rgbToHsl(c1);
    float3 w = hslToRgb(back.x, back.y, back.z);
    float dR = srgbDecode(clamp(w.r, 0.0, 1.0)) - srgbDecode(clamp(t.r, 0.0, 1.0));
    float dG = srgbDecode(clamp(w.g, 0.0, 1.0)) - srgbDecode(clamp(t.g, 0.0, 1.0));
    float dB = srgbDecode(clamp(w.b, 0.0, 1.0)) - srgbDecode(clamp(t.b, 0.0, 1.0));
    return float3(srgbEncode(clamp(srgbDecode(clamp(px.r, 0.0, 1.0)) + dR, 0.0, 1.0)),
                  srgbEncode(clamp(srgbDecode(clamp(px.g, 0.0, 1.0)) + dG, 0.0, 1.0)),
                  srgbEncode(clamp(srgbDecode(clamp(px.b, 0.0, 1.0)) + dB, 0.0, 1.0)));
}

half4 main(float2 p) {
    half4 pix = src.eval(p);
    float a = float(pix.a);
    float a255 = floor(a * 255.0 + 0.5);
    if (a255 <= 0.0) return half4(0.0);
    float3 beforeTone = preTone(decodePixel(pix, a255));
    float4 pre = toneStage(beforeTone, p, 0.0);
    float rr = pre.r; float gg = pre.g; float bb = pre.b;
    float satVorTon = pre.a;
    if (useRestoreSurround > 0.5) {
        // Restore in Fassung 1: die Farbe aus der Umgebung, der Bildpunkt selbst danach ohne.
        float3 rs = surroundRestore(pre.rgb, beforeTone, p);
        rr = rs.r; gg = rs.g; bb = rs.b;
        satVorTon = 0.0;
    }

    // Die Fuehrungsfarbe des Farbmischers (MixerGuideSigma): dieselbe Stelle des geglaetteten
    // Bilds durch dieselben Stufen, dann nach HSL und durch die Luminanzkurve.
    float3 guideHsl = float3(-1.0);
    float3 guideRgb = float3(0.0);
    if (useGuide > 0.5) {
        half4 gpix = guide.eval(p);
        float ga255 = floor(float(gpix.a) * 255.0 + 0.5);
        if (ga255 > 0.0) {
            float4 gpre = preMixer(decodePixel(gpix, ga255), p);
            guideRgb = gpre.rgb;
            guideHsl = rgbToHsl(gpre.rgb);
            if (useLum > 0.5) guideHsl.z = tab(10.0, clamp(guideHsl.z, 0.0, 1.0));
        }
    }

    float pointShown = -1.0;
    if (hslActive > 0.5) {
        float3 hsl = rgbToHsl(float3(rr, gg, bb));
        float h = hsl.x; float sat = hsl.y; float lum = hsl.z;
        if (sat < satVorTon) sat = satVorTon;
        if (useLum > 0.5) lum = tab(10.0, clamp(lum, 0.0, 1.0));
        if (vibMode == 1.0) {
            sat = sat * exp(vibrance * (1.0 - sat));
        } else if (vibMode == 2.0) {
            float v = hueTab(14.0, h);
            float satNew = clamp(sat * (1.0 + v * (1.0 - sat)), 0.0, 1.0);
            if (satNew != sat) {
                float3 a0 = hslToRgb(h, sat, lum);
                float3 b0 = hslToRgb(h, satNew, lum);
                float3 lb = float3(tab(0.0, b0.r), tab(0.0, b0.g), tab(0.0, b0.b));
                float y0 = 0.2126 * tab(0.0, a0.r) + 0.7152 * tab(0.0, a0.g) + 0.0722 * tab(0.0, a0.b);
                float y1 = 0.2126 * lb.r + 0.7152 * lb.g + 0.0722 * lb.b;
                if (y1 > 0.000001) {
                    float k = y0 / y1;
                    b0 = float3(tab(1.0, clamp(lb.r * k, 0.0, 1.0)), tab(1.0, clamp(lb.g * k, 0.0, 1.0)), tab(1.0, clamp(lb.b * k, 0.0, 1.0)));
                }
                float3 back = rgbToHsl(b0);
                h = back.x; sat = back.y; lum = back.z;
            }
        } else if (vibMode == 3.0) {
            sat = clamp(sat * (1.0 + vibrance * (1.0 - sat)), 0.0, 1.0);
        }
        if (useHsl > 0.5 && mixerProPhoto > 0.5) {
            // Wie im Prozessor: nach sRGB, dort im ProPhoto-HSV mischen, zurueck nach HSL; dann die
            // Luminanz und die Entsaettigung einzelner Baender auf dem alten Weg (Zeilen 13 und 21).
            bool hasGuide = guideHsl.x >= 0.0;
            float3 m = hslToRgb(h, sat, lum);
            m = mixerProPhotoPixel(m, hasGuide ? guideRgb : m);
            float3 back = rgbToHsl(m);
            h = back.x; sat = back.y; lum = back.z;
            float bandHue = hasGuide ? guideHsl.x : h;
            float gateSat = hasGuide ? guideHsl.y : sat;
            float gateLum = hasGuide ? guideHsl.z : lum;
            float chromaC = gateSat * (1.0 - abs(2.0 * gateLum - 1.0));
            float chromaW = min(1.0, (gateLum > 0.5 ? chromaC : gateSat) / 0.1);
            chromaW = chromaW * chromaW * (3.0 - 2.0 * chromaW);
            if (gateLum <= 0.5) {
                float darkGate = min(1.0, chromaC / 0.1);
                chromaW *= darkGate * darkGate * (3.0 - 2.0 * darkGate);
            }
            lum = bandGain(lum, hueTab(13.0, bandHue) * chromaW);
            float downSat = hueTab(21.0, bandHue);
            if (downSat < 0.0) {
                float gateCs = min(1.0, chromaC / 0.2);
                gateCs = gateCs * gateCs * (3.0 - 2.0 * gateCs);
                sat = satGain(sat, downSat * gateCs);
            }
        } else if (useHsl > 0.5) {
            bool hasGuide = guideHsl.x >= 0.0;
            float bandHue = proPhotoHue(hasGuide ? guideRgb : hslToRgb(h, sat, lum));
            float gateSat = hasGuide ? guideHsl.y : sat;
            float gateLum = hasGuide ? guideHsl.z : lum;
            float hueShift = hueTab(11.0, bandHue) * 360.0;
            float satShift = hueTab(12.0, bandHue) * 100.0;
            float lumShift = hueTab(13.0, bandHue) * 100.0;
            float chromaC = gateSat * (1.0 - abs(2.0 * gateLum - 1.0));
            float gateCs = min(1.0, chromaC / 0.2);
            gateCs = gateCs * gateCs * (3.0 - 2.0 * gateCs);
            float chromaW = min(1.0, (gateLum > 0.5 ? chromaC : gateSat) / 0.1);
            chromaW = chromaW * chromaW * (3.0 - 2.0 * chromaW);
            if (mixVersion > 0.5) {
                // Fassung 1 des Farbmischers (MixerVersion1.LuminanceGate): linear in der Buntheit mal
                // einem Faktor der Helligkeit, ohne Sprung an L 0,5.
                chromaW = min(1.0, chromaC / mixGateFull) * min(1.0, pow(max(0.0, gateLum) / 0.5, mixGateLumExp));
            } else if (gateLum <= 0.5) {
                float darkGate = min(1.0, chromaC / 0.1);
                chromaW *= darkGate * darkGate * (3.0 - 2.0 * darkGate);
            }
            // Die Drehung im HSV von linearem ProPhoto, wie auf dem Prozessor (MixerHueInProPhotoHsv).
            if (hueShift != 0.0) {
                float3 turned = rgbToHsl(rotateHueProPhoto(hslToRgb(h, sat, lum), hueShift * gateCs));
                h = turned.x; sat = turned.y; lum = turned.z;
            }
            // Entsaettigen ohne Tor, wie auf dem Prozessor.
            sat = satGain(sat, satShift * (satShift < 0.0 ? 1.0 : gateCs) / 100.0);
            lum = bandGain(lum, lumShift * chromaW / 100.0);
        }
        float3 o = hslToRgb(h, sat, lum);
        if (pointCount > 0.0) {
            // Punktfarbe im HSV von linearem ProPhoto, wie dort.
            float3 lin = float3(srgbDecode(clamp(o.r, 0.0, 1.0)), srgbDecode(clamp(o.g, 0.0, 1.0)), srgbDecode(clamp(o.b, 0.0, 1.0)));
            lin = float3(dot(toPro0, lin), dot(toPro1, lin), dot(toPro2, lin));
            pointShown = applyPointColors(lin);
            lin = float3(dot(fromPro0, lin), dot(fromPro1, lin), dot(fromPro2, lin));
            o = float3(srgbEncode(clamp(lin.r, 0.0, 1.0)), srgbEncode(clamp(lin.g, 0.0, 1.0)), srgbEncode(clamp(lin.b, 0.0, 1.0)));
        }
        rr = o.r; gg = o.g; bb = o.b;
        // Die Kurven hinter Farbmischer und Punktfarbe (CurvesAfterMixer).
        if (deferCurves > 0.5) {
            float3 cv = curvesMelissa(float3(rr, gg, bb));
            rr = cv.r; gg = cv.g; bb = cv.b;
        }
        if (useGrade > 0.5 && gradeAfterPreset < 0.5) {
            float3 gr = colorGrade(float3(rr, gg, bb));
            rr = gr.r; gg = gr.g; bb = gr.b;
        }
    } else if (useScalar > 0.5 && satVorTon > 0.0) {
        float3 hn = rgbToHsl(float3(rr, gg, bb));
        if (hn.y < satVorTon) { float3 w = hslToRgb(hn.x, satVorTon, hn.z); rr = w.r; gg = w.g; bb = w.b; }
    }

    if (shadowTint != 0.0) {
        // ShadowTintWeight: stueckweise linear ueber 0, .05, .15, .27, .42, .6, .85, 1.
        float y = clamp(0.299 * rr + 0.587 * gg + 0.114 * bb, 0.0, 1.0);
        float w = y < 0.05 ? mix(stw0.x, stw0.y, y / 0.05)
                : y < 0.15 ? mix(stw0.y, stw0.z, (y - 0.05) / 0.10)
                : y < 0.27 ? mix(stw0.z, stw0.w, (y - 0.15) / 0.12)
                : y < 0.42 ? mix(stw0.w, stw1.x, (y - 0.27) / 0.15)
                : y < 0.60 ? mix(stw1.x, stw1.y, (y - 0.42) / 0.18)
                : y < 0.85 ? mix(stw1.y, stw1.z, (y - 0.60) / 0.25)
                : mix(stw1.z, stw1.w, (y - 0.85) / 0.15);
        float strength = shadowTint / 100.0 * shadowTintK * w;
        float dr = shadowTintRB.x * strength;
        float db = shadowTintRB.y * strength;
        float dark = shadowTintDark * shadowTintK * w;
        rr = clamp(rr + dr - dark, 0.0, 1.0);
        bb = clamp(bb + db - dark, 0.0, 1.0);
        gg = clamp(gg - (0.299 * dr + 0.114 * db) / 0.587 - dark, 0.0, 1.0);
    }
    if (useMixer > 0.5) {
        float3 v = float3(rr, gg, bb);
        float3 n = float3(dot(mix0, v), dot(mix1, v), dot(mix2, v)) + mixOff;
        rr = clamp(n.r, 0.0, 1.0); gg = clamp(n.g, 0.0, 1.0); bb = clamp(n.b, 0.0, 1.0);
    }
    if (useMap > 0.5) {
        float lumMap = clamp(0.299 * rr + 0.587 * gg + 0.114 * bb, 0.0, 1.0);
        float3 t = mapS + (mapH - mapS) * lumMap;
        rr += (t.r - rr) * mapAmount; gg += (t.g - gg) * mapAmount; bb += (t.b - bb) * mapAmount;
    }
    if (usePreset > 0.5) {
        float3 v = float3(rr, gg, bb);
        float3 f = clamp(float3(dot(pm0, v), dot(pm1, v), dot(pm2, v)) + pmOff, 0.0, 1.0);
        rr += (f.r - rr) * presetStrength; gg += (f.g - gg) * presetStrength; bb += (f.b - bb) * presetStrength;
        if (useGrade > 0.5 && gradeAfterPreset > 0.5) {
            float3 gr = colorGrade(float3(rr, gg, bb));
            rr = gr.r; gg = gr.g; bb = gr.b;
        }
    }
    if (useCube > 0.5) {
        float3 l = sampleCube(float3(rr, gg, bb));
        if (cubeStrength >= 0.999) { rr = l.r; gg = l.g; bb = l.b; }
        else { rr += (l.r - rr) * cubeStrength; gg += (l.g - gg) * cubeStrength; bb += (l.b - bb) * cubeStrength; }
    }
    if (posterize >= 2.0) {
        float steps = posterize - 1.0;
        rr = stepRound(rr, steps); gg = stepRound(gg, steps); bb = stepRound(bb, steps);
    }
    if (threshold >= 1.0) {
        float lumT = (0.299 * rr + 0.587 * gg + 0.114 * bb) * 255.0;
        float t = lumT >= threshold - 0.0001 ? 1.0 : 0.0;
        rr = t; gg = t; bb = t;
    }
    if (pointShown >= 0.0) {
        // PointColorMath.Visualize
        float yv = 0.2126 * srgbDecode(clamp(rr, 0.0, 1.0)) + 0.7152 * srgbDecode(clamp(gg, 0.0, 1.0)) +
                   0.0722 * srgbDecode(clamp(bb, 0.0, 1.0));
        float grayV = srgbEncode(yv);
        rr = grayV + (rr - grayV) * pointShown; gg = grayV + (gg - grayV) * pointShown; bb = grayV + (bb - grayV) * pointShown;
    }

    float d = float(dither.eval(p).r);
    float3 q = float3(quant(rr, d), quant(gg, d), quant(bb, d));
    if (a255 < 255.0 && premulIn > 0.5) {
        float af = a255 / 255.0;
        q = min(float3(a255), floor(q * af + 0.5));
    }
    return half4(half3(q / 255.0), half(a255 / 255.0));
}
"

    End Class

End Namespace
