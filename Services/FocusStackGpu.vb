Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Der Rechenblock je Aufnahme des Fokusstapels auf der Grafikkarte: Umrechnen auf die Lage, Helligkeit,
    ''' Wurzelbereich, Schaerfemass, Gewichte, Pyramiden, Mischen und das Mitfuehren fuer die Nachstufen, dazu aus
    ''' dem Ausrichten die grobe Suche des Verschiebungsfelds (<see cref="GridProducts"/>). Lesen, das uebrige
    ''' Ausrichten und der Schluss nach der letzten Aufnahme bleiben auf dem Prozessor
    ''' (<see cref="FocusStackService"/>). Gerechnet wird dasselbe wie dort, aber nicht bitgleich: Skia legt nur
    ''' Zielflaechen mit halber Gleitkomma an (11 Bit, 6e-5 bis 65504).
    '''
    ''' KODIERUNG, damit das reicht:
    ''' - Zwischenbild: Wurzelbereich, Gruen mit Rest im vierten Kanal (es entscheidet ueber das Schaerfemass);
    '''   Rot -1 heisst ungedeckt.
    ''' - Schaerfemass: Wurzel mal 4096.
    ''' - Gewicht (1e-32 bis 1e32): Exponent zur Basis 2 und Mantisse in zwei Kanaelen.
    ''' - Mischung: je Stufe das laufende gewichtete Mittel statt der Summe, grob und Rest auf zwei Flaechen;
    '''   deren vierter Kanal traegt Exponent und Mantisse der Gewichtssumme.
    ''' - Beim Schreiben schneiden Karten ab, statt zu runden (OpenGL laesst beides zu); jeder Wert wird deshalb im
    '''   Programm selbst gerundet, sonst wird das Bild im Mittel dunkler.
    '''
    ''' DIE KARTE GEHOERT NICHT NUR DIESEM LAUF: jede Aufnahme besteht aus mehreren kurzen Auftraegen an
    ''' <see cref="GpuImageService"/>, dazwischen kommen Anzeige und Entwicklung dran, und jeder Durchgang geht in
    ''' Baendern hinaus. Die Flaechen liegen waehrend des ganzen Laufs auf der Karte; gerechnet wird dort nur, wenn
    ''' danach noch <see cref="ReserveMiB"/> frei bleiben.
    '''
    ''' STREIFEN: Zwischenergebnisse, die nur wenige Zeilen weit sehen (Schaerfemass, Gewicht, neuer Stand der
    ''' Mischung), entstehen in Streifen ueber die ganze Breite (<see cref="StripLayout"/>) und nicht in eigenen Flaechen
    ''' voller Groesse. Die Werte sind dieselben wie in einem Stueck.
    '''
    ''' KEINE KACHELN: gut die Haelfte des Bedarfs ist der Stand der Mischung, der von Aufnahme zu Aufnahme
    ''' bleibt. Kacheln muessten ihn je Aufnahme hin und her tragen oder jede Aufnahme je Kachel neu lesen, und die
    ''' groben Stufen reichen ueber jede Kachel hinaus. Reicht der Speicher nicht, rechnet der Prozessor.
    '''
    ''' FEHLER werfen <see cref="FailedException"/>; der Lauf beginnt dann auf dem Prozessor neu.
    ''' </summary>
    Friend NotInheritable Class FocusStackGpu
        Implements IDisposable

        ''' <summary>Die Karte ist mitten im Lauf ausgefallen. Der Stand auf ihr ist verloren.</summary>
        Friend NotInheritable Class FailedException
            Inherits Exception
            Public Sub New(message As String, Optional inner As Exception = Nothing)
                MyBase.New(message, inner)
            End Sub
        End Class

        ''' <summary>Bedarf auf der Karte in Byte je Punkt: 9,33 Flaechen zu 8 Byte und hoechstens 4 fuer die grobe
        ''' Suche des Verschiebungsfelds. Dazu kommen die Streifen (<see cref="NeededMiB"/>).</summary>
        Friend Const BytesPerPixel As Long = 79

        ''' <summary>So viele Streifen sind angelegt (<see cref="CreateSurfaces"/>).</summary>
        Private Const StripSurfaces As Integer = 5

        ''' <summary>Rund so viele Zeilen hat ein Streifen ohne seinen Rand.</summary>
        Private Const StripInnerRows As Integer = 432

        ''' <summary>So viele Zeilen rechnet ein Streifen darueber und darunter mit und verwirft sie: so weit sehen die
        ''' Mittel ueber die Hoehe (dreimal 2, zweimal 16) samt dem Laplace-Filter davor.</summary>
        Private Const StripMargin As Integer = 40

        ''' <summary>So viel muss neben dem Bedarf frei bleiben: eine Vorschau der Bildbearbeitung braucht rund
        ''' 0,8 GB (<see cref="PreviewSizePolicy.EstimatedCardMiB"/>), und die Anzeige laeuft auf derselben Karte.
        ''' Gemessen belegt ein Lauf 200 bis 500 MiB mehr als gerechnet (Skias Zwischenspeicher, Treiber); so viel
        ''' geht davon ab.</summary>
        Friend Const ReserveMiB As Integer = 768

        ''' <summary>Was das groessere der beiden Netze auf dem Mosaik beim Rechnen belegt (gemessen, siehe
        ''' <see cref="GpuMemoryBudget"/>).</summary>
        Private Const DenoisingMiB As Integer = 470

        ''' <summary>Darunter rechnet der Prozessor: der Gewinn ist klein, und die Vorschaulaeufe der
        ''' Arbeitsflaeche sollen die Karte nicht belegen.</summary>
        Friend Const MinimumPixels As Long = 4000000

        ''' <summary>Groesste Kante einer Flaeche. OpenGL ES 3 und Direct3D 11 tragen 16384.</summary>
        Private Const MaximumSide As Integer = 16384

        ''' <summary>So viele Aufnahmen zaehlt halbe Gleitkomma genau (2048).</summary>
        Private Const MaximumFrames As Integer = 2000

        ''' <summary>Ein Durchgang geht in Baendern von hoechstens so vielen Punkten an den Treiber: auf einer
        ''' langsamen Karte hielte ein Durchgang ueber das ganze Bild sonst die Oberflaeche an.</summary>
        Private Const BandPixels As Integer = 8000000

        ''' <summary>Hochgeladen wird in Streifen von so vielen Zeilen.</summary>
        Private Const UploadRows As Integer = 1024

        ''' <summary>So viele Streifen gehen in einem Auftrag an die Karte.</summary>
        Private Const StripsPerJob As Integer = 4

        ' Nur fuer Pruefungen: kleinere Bilder zulassen, freien Speicher vorgeben, in der n-ten eingemischten
        ' Aufnahme scheitern.
        Friend Shared MinimumPixelsForChecks As Long?
        Friend Shared FreeMiBForChecks As Integer?
        Friend Shared FailAtFrameForChecks As Integer
        ''' <summary>Verfaelscht die Produkte der groben Suche, als rechnete der Treiber falsch.</summary>
        Friend Shared WrongProductsForChecks As Boolean

        ''' <summary>So oft darf das Stapeln je Sitzung am Speicher der Karte scheitern, danach bleibt es auf dem
        ''' Prozessor: jeder Versuch kostet bis zu einen halben Lauf.</summary>
        Private Const MemoryFailureLimit As Integer = 3

        ' Ein sicher erkannter Speichermangel: merkt NewSurface oder Draw, wertet Block aus.
        Private Shared _shortOfMemory As Boolean
        Private Shared _memoryFailures As Integer
        ''' <summary>Was bei der letzten Zusage neben dem Bedarf frei war.</summary>
        Private Shared _grantedSpareMiB As Integer
        ''' <summary>Was nach einem Speichermangel neben dem Bedarf frei sein muss, mindestens
        ''' <see cref="ReserveMiB"/>.</summary>
        Private Shared _requiredSpareMiB As Integer = ReserveMiB

        ''' <summary>Warum die Karte in dieser Sitzung nicht mehr stapelt; leer, solange nichts war.</summary>
        Private Shared _blockedReason As String = ""

        ''' <summary>Hat <see cref="SelfTest"/> in dieser Sitzung bestanden?</summary>
        Private Shared _verified As Boolean

        ''' <summary>Grenzen der Selbstpruefung: mittlere Abweichung in Stufen von 255 (Wurzelbereich; gemessen
        ''' 0,0115, ohne das eigene Runden 0,030) und Anteil der Werte ueber einer Stufe (gemessen hoechstens
        ''' 0,00002). Die
        ''' groesste Abweichung taugt nicht als Grenze: der Schutz vor Saeumen (<see cref="FocusStackFinish"/>)
        ''' entscheidet an einer Schwelle, dort kippt vereinzelt ein Punkt um mehrere Stufen.</summary>
        Friend Const SelfTestMean As Double = 0.025
        Friend Const SelfTestShare As Double = 0.0002

        Private ReadOnly _width As Integer
        Private ReadOnly _height As Integer
        Private ReadOnly _levels As Integer
        Private ReadOnly _noiseFloor As Single
        Private ReadOnly _wideFloor As Single
        Private ReadOnly _fieldSize As Integer
        Private ReadOnly _cellSize As Integer
        Private ReadOnly _cancellation As CancellationToken
        Private ReadOnly _effects As New Dictionary(Of String, SKRuntimeEffect)(StringComparer.Ordinal)
        Private ReadOnly _surfaces As New List(Of SKSurface)()
        ''' <summary>Mittleres Gruen der Bezugsaufnahme je Feld der Helligkeit: daran prueft <see cref="Place"/> mit
        ''' jeder Aufnahme, ob die Karte ueber das ganze Bild noch richtig liest und rechnet.</summary>
        Private ReadOnly _referenceFields As Double()
        Private _upload As Half()
        Private _merged As Integer
        Private _disposed As Boolean

        ''' <summary>Nach dem Gewicht liegt in <see cref="_placed"/> dieses, die feinste Stufe von
        ''' <see cref="_weights"/>: die gelegte Aufnahme wird dann nicht mehr gebraucht.</summary>
        Private _reference, _placed, _plain, _sharpness, _range, _columns, _fields, _cells As SKSurface
        Private _images, _weights, _means, _rests As SKSurface()
        Private _stripA, _stripB, _stripEnergy, _stripWeights, _stripWeightsBefore As SKSurface
        Private ReadOnly _strips As (Count As Integer, Inner As Integer, Rows As Integer)

        ''' <summary>Ein Streifen als Quelle: seine erste Zeile ist die Zeile <see cref="Top"/> des Bildes.</summary>
        Private NotInheritable Class Strip
            Public ReadOnly Surface As SKSurface
            Public ReadOnly Top As Integer
            Public Sub New(surface As SKSurface, top As Integer)
                Me.Surface = surface
                Me.Top = top
            End Sub
        End Class
        Private _searchReference, _searchFrame, _searchLines, _searchSums As SKSurface
        ''' <summary>Das Bild, das in <see cref="_searchReference"/> liegt: es bleibt den ganzen Lauf dasselbe.</summary>
        Private _searchedReference As AlignmentFieldEstimator.Plane

        ''' <summary>Warum dieser Lauf nicht auf die Karte kann, oder Nothing. Legt beim ersten Mal den Kontext an
        ''' und fragt Vulkan, gehoert also nicht auf den Anzeigefaden. <paramref name="claim"/> ist bei Nothing die Zusage
        ''' ueber den Speicher: der Aufrufer gibt sie frei, sobald die Flaechen liegen.</summary>
        Friend Shared Function Refusal(width As Integer, height As Integer, frameCount As Integer, checkingItself As Boolean,
                                        cancellation As CancellationToken, ByRef device As FocusStackDevice, ByRef claim As IDisposable) As String
            claim = Nothing
            device = FocusStackDevice.ProcessorByDesign
            If OperatingSystem.IsMacOS() Then Return "unter macOS nicht vorgesehen"
            If Not GpuImageService.Enabled Then Return "Grafikkarte ausgeschaltet"
            device = FocusStackDevice.ProcessorCardUnusable
            If _blockedReason.Length > 0 Then Return _blockedReason
            Dim pixels = CLng(width) * height
            ' Vor der Groesse gefragt: in der Anwendung laeuft die Selbstpruefung im Hintergrund, und schon ein kleiner
            ' Vorschaulauf stoesst sie an. Bis zum vollen Lauf ist sie dann durch.
            Dim ready = PreviewSizePolicy.ChainOnCardCheckingFirst()
            device = FocusStackDevice.ProcessorByDesign
            If Not checkingItself AndAlso pixels < If(MinimumPixelsForChecks, MinimumPixels) Then Return "Aufnahmen zu klein"
            If Math.Max(width, height) > MaximumSide Then Return "Aufnahmen zu gross fuer eine Flaeche der Karte"
            If Math.Min(width, height) < 64 Then Return "Aufnahmen zu klein"
            If frameCount > MaximumFrames Then Return "zu viele Aufnahmen"
            device = FocusStackDevice.ProcessorCardUnusable
            If Not ready Then
                Return "Grafikkarte nicht bereit" & If(GpuImageService.FailureReason.Length > 0, ": " & GpuImageService.FailureReason, "")
            End If
            Dim needed = NeededMiB(width, height)
            Dim reserve = Volatile.Read(_requiredSpareMiB)
            Dim free = 0
            Dim granted = GpuMemoryBudget.ClaimForImage(needed, reserve, AddressOf FreeMiBNow, free)
            device = FocusStackDevice.ProcessorNoCardMemory
            If free <= 0 Then Return "freier Speicher der Karte unbekannt"
            device = FocusStackDevice.ProcessorCardFull
            If granted Is Nothing Then Return $"Speicher der Karte: {free} MiB frei, {needed} MiB und {reserve} MiB Reserve noetig"
            If Not checkingItself AndAlso Not _verified Then
                ' Die Probe fragt selbst nach Speicher; die Zusage fuer den Lauf zaehlte dort mit.
                granted.Dispose()
                device = FocusStackDevice.ProcessorCardUnusable
                Dim deviation = SelfTest(cancellation)
                If deviation IsNot Nothing Then
                    Block(deviation)
                    Return deviation
                End If
                _verified = True
                granted = GpuMemoryBudget.ClaimForImage(needed, reserve, AddressOf FreeMiBNow, free)
                device = FocusStackDevice.ProcessorCardFull
                If granted Is Nothing Then Return $"Speicher der Karte: nach der Selbstpruefung nur {free} MiB frei, {needed} MiB und {reserve} MiB Reserve noetig"
            End If
            Volatile.Write(_grantedSpareMiB, free - needed)
            claim = granted
            device = FocusStackDevice.Card
            Return Nothing
        End Function

        ''' <summary>Kommt die Karte zum Mischen infrage? Nur was vor dem Lesen und ohne Frage an die Karte feststeht;
        ''' die ganze Antwort gibt <see cref="Refusal"/>. Unbekannte Masse (0) schliessen nichts aus.</summary>
        Friend Shared Function MayMerge(width As Integer, height As Integer, frameCount As Integer) As Boolean
            If OperatingSystem.IsMacOS() OrElse Not GpuImageService.Enabled OrElse _blockedReason.Length > 0 Then Return False
            If frameCount > MaximumFrames Then Return False
            If width <= 0 OrElse height <= 0 Then Return True
            Return CLng(width) * height >= If(MinimumPixelsForChecks, MinimumPixels) AndAlso
                   Math.Max(width, height) <= MaximumSide AndAlso Math.Min(width, height) >= 64
        End Function

        ''' <summary>Vor einem Lauf mit Entrauschen, bei dem die Karte mischen darf (<see cref="MayMerge"/>): solange noch kein Netz rechnet, lassen sich andere Modelle von der
        ''' Karte nehmen, falls Netz und Mischen zusammen sonst keinen Platz haben.</summary>
        Friend Shared Sub MakeRoomBeforeDenoising(width As Integer, height As Integer)
            If width <= 0 OrElse height <= 0 OrElse Not GpuMemoryBudget.HoldsMoreThanDenoising() Then Return
            Dim free = FreeMiBNow()
            If free > 0 AndAlso free < NeededMiB(width, height) + DenoisingMiB + Volatile.Read(_requiredSpareMiB) Then GpuMemoryBudget.ReleaseIdle()
        End Sub

        ''' <summary>Stapelt einmal je Sitzung eine kleine gerechnete Reihe auf beiden Wegen und vergleicht: die
        ''' Selbstpruefung der Bildbearbeitung kennt diese Programme nicht, und ein Treiber, der sie annimmt, aber
        ''' anders rechnet, darf kein Ergebnis liefern. Die Reihe hat scharfe und unscharfe Teile, schwarzen Grund,
        ''' ausgefressene Stellen, anderes Licht, eine Lage mit Perspektive, vorgegebene Verschiebungsfelder
        ''' und ein gesuchtes; sie ist hoeher als ein Streifen beim Hochladen. Nothing, wenn beide uebereinstimmen, sonst der Grund.</summary>
        Private Shared Function SelfTest(cancellation As CancellationToken) As String
            Dim clock = Stopwatch.StartNew()
            Dim measured = CompareOnSample(cancellation)
            If measured.Failure IsNot Nothing Then Return measured.Failure
            Dim numbers = $"im Mittel {measured.Mean:0.0000} Stufen von 255, {measured.Share * 100:0.0000} % ueber einer Stufe"
            If Not (measured.Share <= SelfTestShare AndAlso measured.Mean <= SelfTestMean) Then Return "Selbstpruefung des Stapelns weicht ab: " & numbers
            DiagnosticLogService.LogAlways("FocusStack", $"Selbstpruefung der Karte bestanden: {numbers}, {clock.ElapsedMilliseconds} ms")
            Return Nothing
        End Function

        ''' <summary>Der Vergleich hinter <see cref="SelfTest"/>: Anteil der Werte mit mehr als einer Stufe von 255
        ''' Abweichung im Wurzelbereich und die mittlere.</summary>
        Friend Shared Function CompareOnSample(cancellation As CancellationToken) As (Share As Double, Mean As Double, Failure As String)
            Try
                Dim onCard = StackSample(True, cancellation)
                If onCard Is Nothing OrElse Not onCard.ComputedOnCard Then Return (0, 0, "Die Selbstpruefung des Stapelns lief nicht auf der Karte.")
                Dim onProcessor = StackSample(False, cancellation)
                Dim above = 0, sum = 0.0
                Dim a = onCard.Image.Pixels, b = onProcessor.Image.Pixels
                For i = 0 To a.Length - 1
                    Dim d = 255.0 * Math.Abs(FocusStackService.FusionValue(Math.Min(1.0F, a(i))) - FocusStackService.FusionValue(Math.Min(1.0F, b(i))))
                    If Not (d <= 1.0) Then above += 1
                    sum += d
                Next
                Return (above / CDbl(a.Length), sum / a.Length, Nothing)
            Catch ex As OperationCanceledException
                Throw
            Catch ex As Exception
                ' Auch ein eigener Fehler in der Probe darf den Lauf des Nutzers nicht beenden.
                Return (0, 0, "Die Selbstpruefung des Stapelns ist gescheitert: " & ex.Message)
            End Try
        End Function

        ''' <summary>Die gerechnete Reihe der Selbstpruefung auf einem vorgegebenen Weg.</summary>
        Friend Shared Function StackSample(onCard As Boolean, cancellation As CancellationToken) As FocusStackResult
            Const width As Integer = 480, height As Integer = 1100, count As Integer = 5, middle As Integer = 2
            Dim frames = Enumerable.Range(0, count).Select(
                Function(i) New HdrMergeFrame With {.Path = "sample" & i, .Load = Function() SampleFrame(i, count, width, height)}).ToList()
            ' Die Lagen sind vorgegeben, beide Wege rechnen mit denselben. Nur das Verschiebungsfeld der letzten
            ' Aufnahme wird gesucht: so laeuft auch die grobe Suche der Karte mit.
            Dim pairs As New Dictionary(Of String, FocusStackPair)(StringComparer.Ordinal)
            For Each i In {3, 4, 1, 0}
                Dim previous = If(i > middle, i - 1, i + 1)
                Dim transform = {1.003, 0.0008, 2.37 - i, -0.0006, 1.0025, 1.61 * i - 3.2, 0.0000008, -0.0000005, 1.0}
                Dim chained = If(previous = middle, transform, ImageAlignmentService.Compose(pairs("" & previous).FieldTransform, transform))
                Dim divisor = chained(8)
                chained = chained.Select(Function(v) v / divisor).ToArray()
                Dim nodes(6 * 12 * 2 - 1) As Short
                For n = 0 To nodes.Length - 1
                    nodes(n) = CShort((n * 37 + i * 11) Mod 61 - 30)
                Next
                Dim pair As New FocusStackPair With {.Transform = transform, .FieldTransform = chained,
                    .Field = If(i = 3 OrElse i = 0, New AlignmentField(6, 12, 8, 8, 96, AlignmentField.Quantum, nodes), Nothing)}
                pairs("" & i) = pair
                pairs(FocusStackService.PairKey("sample" & previous, "sample" & i)) =
                    If(i = count - 1, New FocusStackPair With {.Transform = transform}, pair)
            Next
            Dim finish As New FocusStackFinish With {.HaloRadius = 1, .SmoothFeatureless = 0.3}
            Return FocusStackService.StackSample(frames, middle, onCard, pairs, finish, cancellation)
        End Function

        Private Shared Function SampleFrame(index As Integer, count As Integer, width As Integer, height As Integer) As LinearDngImage
            Dim pixels(width * height * 3 - 1) As Single
            Dim light = 1.0 + 0.03 * (index - 2)
            Parallel.For(0, height,
                Sub(y)
                    For x = 0 To width - 1
                        ' Scharf ist je Aufnahme ein Streifen; daneben verliert das Muster seinen Kontrast.
                        Dim contrast = Math.Exp(-((x * count / CDbl(width) - index - 0.5) ^ 2))
                        Dim detail = Math.Sin(x * 0.9 + y * 0.23) * Math.Sin(y * 0.7 - x * 0.11) + 0.4 * Math.Sin(x * 0.05) * Math.Sin(y * 0.041)
                        Dim grain = ((CLng(x) * 7919 + CLng(y) * 104729 + index * 15485863L) Mod 1009) / 1009.0 - 0.5
                        Dim v = 0.22 + 0.16 * contrast * detail + 0.004 * grain
                        If y > 760 Then v = Math.Max(0.0, 0.00002 * grain) ' schwarzer Grund
                        If (x - 90) * (x - 90) + (y - 200) * (y - 200) < 900 Then v = 1.3
                        Dim o = (y * width + x) * 3
                        pixels(o) = CSng(Math.Min(1.0, v * light * 0.7))
                        pixels(o + 1) = CSng(Math.Min(1.0, v * light))
                        pixels(o + 2) = CSng(Math.Min(1.0, v * light * 0.55))
                    Next
                End Sub)
            Return New LinearDngImage With {.Width = width, .Height = height, .Pixels = pixels}
        End Function

        ''' <summary>Bedarf auf der Karte in MiB.</summary>
        Friend Shared Function NeededMiB(width As Integer, height As Integer) As Integer
            Dim bytes = CLng(width) * height * BytesPerPixel +
                        CLng(width) * 8 * (StripSurfaces * StripLayout(height).Rows + Math.Min(UploadRows, height))
            Return CInt((bytes + 1048575L) \ 1048576L)
        End Function

        ''' <summary>Die Einteilung in Streifen: Anzahl, Zeilen ohne Rand (der letzte kann kuerzer sein) und Zeilen
        ''' einer Flaeche samt Rand oben und unten.</summary>
        Friend Shared Function StripLayout(height As Integer) As (Count As Integer, Inner As Integer, Rows As Integer)
            Dim count = Math.Max(1, height \ StripInnerRows)
            Dim inner = (height + count - 1) \ count
            Return (count, inner, Math.Min(height, inner + 2 * StripMargin))
        End Function

        ''' <summary>Der freie Speicher der Karte abzueglich dessen, was laufende Modelle dort noch belegen
        ''' werden; 0 heisst unbekannt.</summary>
        Private Shared Function FreeMiBNow() As Integer
            If FreeMiBForChecks.HasValue Then Return FreeMiBForChecks.Value
            Dim free = VulkanMemoryService.AvailableMiBForRenderer(GpuImageService.Renderer)
            If free <= 0 Then Return 0
            Return Math.Max(1, free - GpuMemoryBudget.PendingMiB())
        End Function

        ''' <summary>Ab jetzt stapelt diese Sitzung auf dem Prozessor. Ein zweiter Versuch kostete sonst jedes Mal
        ''' einen halben Lauf. War es sicher nur fehlender Speicher, darf der naechste Lauf wieder auf die Karte,
        ''' wenn dort deutlich mehr frei ist als diesmal.</summary>
        Friend Shared Sub Block(reason As String)
            If Volatile.Read(_shortOfMemory) Then
                Volatile.Write(_shortOfMemory, False)
                If Interlocked.Increment(_memoryFailures) < MemoryFailureLimit Then
                    Volatile.Write(_requiredSpareMiB, Math.Max(ReserveMiB, Volatile.Read(_grantedSpareMiB) + GpuMemoryBudget.RetryGainMiB))
                    DiagnosticLogService.LogAlways("FocusStack", $"Speicher der Karte ging aus, der naechste Lauf braucht {_requiredSpareMiB} MiB Reserve")
                    Return
                End If
            End If
            _blockedReason = reason
        End Sub

        Friend Shared Sub UnblockForChecks()
            _blockedReason = ""
            _verified = False
            _shortOfMemory = False
            _memoryFailures = 0
            _requiredSpareMiB = ReserveMiB
        End Sub

        ''' <summary>Skia nennt keinen Grund, wenn es eine Flaeche nicht anlegt. Als Speichermangel gilt das nur,
        ''' wenn die Karte in diesem Augenblick nachweislich keinen Platz dafuer hat; sonst bleibt der Fehler
        ''' unklar und sperrt.</summary>
        Private Shared Sub NoteIfShortOfMemory(width As Integer, height As Integer)
            Dim free = If(FreeMiBForChecks, VulkanMemoryService.AvailableMiBForRenderer(GpuImageService.Renderer))
            If IsShortOfMemory(free, width, height) Then Volatile.Write(_shortOfMemory, True)
        End Sub

        ''' <summary>Die Entscheidung dahinter; 0 MiB heisst unbekannt.</summary>
        Friend Shared Function IsShortOfMemory(freeMiB As Integer, width As Integer, height As Integer) As Boolean
            Return freeMiB > 0 AndAlso freeMiB < CLng(width) * height * 8 \ 1048576L + 1
        End Function

        ''' <summary>Legt die Flaechen an und laedt die Bezugsaufnahme und ihr weites Schaerfemass hoch.</summary>
        Friend Sub New(width As Integer, height As Integer, levels As Integer, refPixels As Single(), refWide As Single(),
                       noiseFloor As Double, wideFloor As Double, cellSize As Integer, cancellation As CancellationToken)
            _width = width
            _height = height
            _levels = levels
            _strips = StripLayout(height)
            _noiseFloor = CSng(noiseFloor)
            _wideFloor = CSng(wideFloor)
            _fieldSize = FocusStackService.BrightnessFieldSize(width, height)
            _cellSize = Math.Max(1, cellSize)
            _cancellation = cancellation
            Volatile.Write(_shortOfMemory, False)
            _upload = New Half(width * 4 * Math.Min(UploadRows, height) - 1) {}
            Dim columns = width \ _fieldSize, rows = height \ _fieldSize
            Dim fields(columns * rows - 1) As Double
            Dim size = _fieldSize
            Parallel.For(0, rows,
                Sub(row)
                    For column = 0 To columns - 1
                        Dim sum = 0.0
                        For y = row * size To (row + 1) * size - 1
                            For p = y * width + column * size To y * width + (column + 1) * size - 1
                                sum += refPixels(p * 3 + 1)
                            Next
                        Next
                        fields(row * columns + column) = sum / (size * size)
                    Next
                End Sub)
            _referenceFields = fields
            Try
                RunJob(Sub(gr) CreateSurfaces(gr))
                Upload(_reference,
                       Sub(p, target, o)
                           target(o) = CType(refPixels(p * 3), Half)
                           target(o + 1) = CType(refPixels(p * 3 + 1), Half)
                           target(o + 2) = CType(refPixels(p * 3 + 2), Half)
                           target(o + 3) = CType(CSng(Math.Sqrt(Math.Max(0.0F, refWide(p)))) * 4096.0F, Half)
                       End Sub)
            Catch
                Dispose()
                Throw
            End Try
        End Sub

        Private Sub CreateSurfaces(gr As GRContext)
            _reference = NewSurface(gr, _width, _height)
            _placed = NewSurface(gr, _width, _height)
            _stripA = NewSurface(gr, _width, _strips.Rows)
            _stripB = NewSurface(gr, _width, _strips.Rows)
            _stripEnergy = NewSurface(gr, _width, _strips.Rows)
            _stripWeights = NewSurface(gr, _width, _strips.Rows)
            _stripWeightsBefore = NewSurface(gr, _width, _strips.Rows)
            _plain = NewSurface(gr, _width, _height)
            _sharpness = NewSurface(gr, _width, _height)
            _range = NewSurface(gr, _width, _height)
            _columns = NewSurface(gr, _width, _height \ _fieldSize)
            _fields = NewSurface(gr, _width \ _fieldSize, _height \ _fieldSize)
            _cells = NewSurface(gr, (_width + _cellSize - 1) \ _cellSize, (_height + _cellSize - 1) \ _cellSize)
            _images = New SKSurface(_levels - 1) {}
            _weights = New SKSurface(_levels - 1) {}
            _means = New SKSurface(_levels - 1) {}
            _rests = New SKSurface(_levels - 1) {}
            Dim w = _width, h = _height
            For l = 0 To _levels - 1
                _images(l) = NewSurface(gr, w, h)
                _weights(l) = If(l = 0, _placed, NewSurface(gr, w, h))
                _means(l) = NewSurface(gr, w, h)
                _rests(l) = NewSurface(gr, w, h)
                _means(l).Canvas.Clear(SKColors.Transparent)
                _rests(l).Canvas.Clear(SKColors.Transparent)
                w = (w + 1) \ 2
                h = (h + 1) \ 2
            Next
            _plain.Canvas.Clear(SKColors.Transparent)
            ' Deckung 1 im vierten Kanal: mit 0 machte Skia beim Loeschen auch die anderen Kanaele zu 0.
            _sharpness.Canvas.Clear(New SKColorF(0, 0, 1, 1))
            _range.Canvas.Clear(New SKColorF(3, -3, 0, 1)) ' jenseits jeder Helligkeit
        End Sub

        Private Function NewSurface(gr As GRContext, width As Integer, height As Integer) As SKSurface
            Dim surface = SKSurface.Create(gr, False, New SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul))
            If surface Is Nothing Then
                NoteIfShortOfMemory(width, height)
                Throw New FailedException($"Die Karte legt keine Flaeche mit {width} x {height} Punkten an.")
            End If
            SyncLock _surfaces
                If Not _disposed Then
                    _surfaces.Add(surface)
                    Return surface
                End If
            End SyncLock
            ' Der Auftrag kam erst nach Ablauf der Frist zurueck, der Aufrufer hat schon aufgeraeumt: hier,
            ' auf dem Faden der Karte, darf die Flaeche noch freigegeben werden.
            surface.Dispose()
            Throw New FailedException("Der Auftrag kam erst nach Ablauf der Frist zurueck.")
        End Function

        ''' <summary>Ein Auftrag an den Faden der Karte. Er kehrt erst zurueck, wenn die Karte fertig ist: sonst
        ''' staute sich Arbeit im Treiber, und die Anzeige wartete dahinter.</summary>
        Private Sub RunJob(work As Action(Of GRContext))
            _cancellation.ThrowIfCancellationRequested()
            Dim done As Boolean
            Dim inner As Exception = Nothing
            Dim queued = Diagnostics.Stopwatch.GetTimestamp(), waited = 0.0
            Dim ran = GpuImageService.TryRun(
                Function(gr)
                    waited = Diagnostics.Stopwatch.GetElapsedTime(queued).TotalMilliseconds
                    Try
                        work(gr)
                        gr.Flush()
                        gr.Submit(True)
                        If gr.IsAbandoned Then Throw New FailedException("Das Grafikgeraet ist verloren gegangen.")
                    Catch ex As Exception
                        inner = ex
                        Throw
                    End Try
                    Return True
                End Function, done)
            MergeRunTrace.Record("Warten auf den Faden der Karte", waited)
            If Not ran OrElse Not done Then
                Throw New FailedException(If(inner?.Message, If(GpuImageService.FailureReason.Length > 0, GpuImageService.FailureReason, "Der Auftrag lief nicht.")), inner)
            End If
        End Sub

        ''' <summary>Fuellt <paramref name="target"/> Streifen fuer Streifen; <paramref name="pack"/> legt den Punkt p
        ''' ab der Stelle o ab.</summary>
        Private Sub Upload(target As SKSurface, pack As Action(Of Integer, Half(), Integer))
            Dim uploading = MergeRunTrace.Section("Hochladen")
            Dim buffer = _upload
            For first = 0 To _height - 1 Step UploadRows
                Dim start = first
                Dim rows = Math.Min(UploadRows, _height - start)
                Parallel.For(0, rows,
                    Sub(y)
                        Dim p = (start + y) * _width, o = y * _width * 4
                        For x = 0 To _width - 1
                            pack(p + x, buffer, o + x * 4)
                        Next
                    End Sub)
                RunJob(Sub(gr) Draw(gr, target, buffer, _width, rows, start))
            Next
            uploading?.Dispose()
        End Sub

        Private Function Read(surface As SKSurface, width As Integer, height As Integer) As Half()
            Dim values = GC.AllocateUninitializedArray(Of Half)(width * height * 4)
            Dim pin = GCHandle.Alloc(values, GCHandleType.Pinned)
            Try
                If Not surface.ReadPixels(New SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul), pin.AddrOfPinnedObject(), width * 8, 0, 0) Then
                    Throw New FailedException("Das Zuruecklesen ist gescheitert.")
                End If
            Finally
                pin.Free()
            End Try
            Return values
        End Function

        ''' <summary>Legt eine Aufnahme und misst ihre Felder fuer die Helligkeit. Gibt die Summen je Feld zurueck
        ''' (Bezugsaufnahme und diese; 0, wo das Feld nicht zaehlt), wie sie
        ''' <see cref="FocusStackService.FactorFromFields"/> braucht. Nothing als Abbildung heisst: wie die Bezugsaufnahme.</summary>
        Friend Function Place(pixels As Single(), transform As Double(), field As AlignmentField) As (Reference As Double(), Frame As Double())
            If FailAtFrameForChecks > 0 AndAlso _merged >= FailAtFrameForChecks Then
                RunJob(Sub(gr) Throw New FailedException("Fehler fuer die Pruefung."))
            End If
            ' Gruen mit Rest: eine RAW hat mehr als 11 Bit. Die feinste Stufe des Bildes entsteht erst nach dem Legen.
            Upload(_images(0),
                   Sub(p, target, o)
                       Dim green = pixels(p * 3 + 1)
                       Dim coarse = CType(green, Half)
                       target(o) = CType(pixels(p * 3), Half)
                       target(o + 1) = coarse
                       target(o + 2) = CType(pixels(p * 3 + 2), Half)
                       target(o + 3) = CType(green - CType(coarse, Single), Half)
                   End Sub)
            Dim columns = _width \ _fieldSize, rows = _height \ _fieldSize
            Dim values As Half() = Nothing
            RunJob(Sub(gr)
                       Warp(gr, If(transform, ImageAlignmentService.IdentityTransform()), field)
                       Pass(gr, _columns, _width, rows, "fieldColumns", {("source", _placed), ("reference", _reference)})
                       Pass(gr, _fields, columns, rows, "fieldRows", {("source", _columns)})
                       values = Read(_fields, columns, rows)
                   End Sub)
            Dim area = CDbl(_fieldSize) * _fieldSize
            Dim refSums(Math.Max(0, columns * rows - 1)) As Double, sums(refSums.Length - 1) As Double
            For i = 0 To columns * rows - 1
                Dim a = CDbl(CType(values(i * 4), Single)), b = CDbl(CType(values(i * 4 + 1), Single))
                If Not (Math.Abs(a - _referenceFields(i)) <= 0.002 + 0.01 * Math.Abs(_referenceFields(i))) Then
                    Throw New FailedException($"Die Karte liefert falsche Werte ({a:0.0000} statt {_referenceFields(i):0.0000}).")
                End If
                If CType(values(i * 4 + 2), Single) < 0.5F OrElse a <= FocusStackService.BrightnessFloor OrElse b <= FocusStackService.BrightnessFloor Then Continue For
                refSums(i) = a * area
                sums(i) = b * area
            Next
            Return (refSums, sums)
        End Function

        Private Sub Warp(gr As GRContext, t As Double(), field As AlignmentField)
            Dim fieldImage As SKImage = Nothing
            Try
                Dim node = {0.0F, 0.0F, 1.0F, 0.0F}, grid = {0.0F, 0.0F, 0.0F, 0.0F}
                If field IsNot Nothing Then
                    ' Ganze Zahlen mit 16 Bit: je zwei Kanaele, Vielfache von 16 und Rest.
                    Dim nodes(field.Columns * field.Rows * 4 - 1) As Half
                    For i = 0 To field.Columns * field.Rows - 1
                        For c = 0 To 1
                            Dim v = CInt(field.Values(i * 2 + c))
                            Dim high = CInt(Math.Floor(v / 16.0))
                            nodes(i * 4 + c) = CType(CSng(high), Half)
                            nodes(i * 4 + 2 + c) = CType(CSng(v - high * 16), Half)
                        Next
                    Next
                    Dim pin = GCHandle.Alloc(nodes, GCHandleType.Pinned)
                    Try
                        fieldImage = SKImage.FromPixelCopy(New SKImageInfo(field.Columns, field.Rows, SKColorType.RgbaF16, SKAlphaType.Premul), pin.AddrOfPinnedObject(), field.Columns * 8)
                    Finally
                        pin.Free()
                    End Try
                    node = {CSng(field.OriginX), CSng(field.OriginY), CSng(field.StepSize), 0.0F}
                    grid = {CSng(field.Columns), CSng(field.Rows), CSng(field.Unit), 1.0F}
                End If
                ' Uebergeben wird der Unterschied zur Abbildung ohne Bewegung: in Single bliebe von der Stelle
                ' selbst bei 8000 Punkten nur ein halbes Tausendstel genau.
                Dim n = t(8)
                Pass(gr, _placed, _width, _height, "place",
                     {("source", CObj(_images(0))), ("field", If(CObj(fieldImage), _images(0)))},
                     ("rowX", {CSng(t(0) / n - 1), CSng(t(1) / n), CSng(t(2) / n), 0.0F}),
                     ("rowY", {CSng(t(3) / n), CSng(t(4) / n - 1), CSng(t(5) / n), 0.0F}),
                     ("rowW", {CSng(t(6) / n), CSng(t(7) / n)}), ("node", node), ("grid", grid))
            Finally
                fieldImage?.Dispose()
            End Try
        End Sub

        ''' <summary>Mischt die mit <see cref="Place"/> gelegte Aufnahme ein und gibt ihre Gewichte der feinsten
        ''' Stufe an den Mitten der Zellen der Herkunftskarte zurueck.</summary>
        Friend Function Merge(brightness As Double) As Single()
            RunJob(Sub(gr)
                       Pass(gr, _images(0), _width, _height, "encode", {("source", _placed), ("reference", _reference)},
                            ("gain", {CSng(Math.Pow(brightness, 1.0 / FocusStackService.FusionGamma))}))
                   End Sub)
            For first = 0 To _strips.Count - 1 Step StripsPerJob
                Dim start = first
                RunJob(Sub(gr)
                           For i = start To Math.Min(_strips.Count, start + StripsPerJob) - 1
                               WeighStrip(gr, i)
                           Next
                       End Sub)
            Next
            RunJob(Sub(gr)
                       For l = 1 To _levels - 1
                           Dim w = LevelWidth(l), h = LevelHeight(l)
                           Pass(gr, _weights(l), w, h, "reduceWeight", {("source", _weights(l - 1))})
                           Pass(gr, _images(l), w, h, "reduceImage", {("source", _images(l - 1))})
                       Next
                   End Sub)
            Dim cellColumns = (_width + _cellSize - 1) \ _cellSize, cellRows = (_height + _cellSize - 1) \ _cellSize
            Dim values As Half() = Nothing
            RunJob(Sub(gr)
                       For l = 0 To _levels - 1
                           Blend(gr, l)
                       Next
                       Update(gr, _range, "range", {("image", _images(0)), ("weight", _weights(0)), ("before", _range)})
                       Update(gr, _sharpness, "sharpness", {("weight", _weights(0)), ("before", _sharpness), ("plain", _plain)})
                       Update(gr, _plain, "plain",
                              {("fine", _images(0)), ("coarse", _images(Math.Min(1, _levels - 1))), ("weight", _weights(0)), ("before", _plain)}, ("last", {If(_levels = 1, 1.0F, 0.0F)}))
                       Pass(gr, _cells, cellColumns, cellRows, "cells", {("weight", _weights(0))})
                       values = Read(_cells, cellColumns, cellRows)
                   End Sub)
            _merged += 1
            Dim result(cellColumns * cellRows - 1) As Single
            For i = 0 To result.Length - 1
                result(i) = WeightOf(values(i * 4), values(i * 4 + 1))
            Next
            Return result
        End Function

        ''' <summary>Das Gewicht eines Streifens, vom Schaerfemass bis zum Eintragen. Es kommt an die Stelle der gelegten
        ''' Aufnahme; der naechste Streifen liest aber noch Zeilen von ihr, die zu diesem gehoeren. Eingetragen wird
        ''' deshalb immer erst der Streifen davor, nach dem letzten auch dieser.</summary>
        Private Sub WeighStrip(gr As GRContext, index As Integer)
            Dim top = Math.Max(0, Math.Min(_height - _strips.Rows, index * _strips.Inner - StripMargin))
            Dim a As New Strip(_stripA, top), b As New Strip(_stripB, top), energy As New Strip(_stripEnergy, top)
            PassStrip(gr, a, "laplace", {("image", _images(0)), ("source", _placed)})
            For i = 1 To 3
                PassStrip(gr, b, "box2x", {("source", a)})
                PassStrip(gr, a, "box2y", {("source", b)})
            Next
            PassStrip(gr, energy, "inside", {("source", a), ("placed", _placed)})
            PassStrip(gr, b, "box16x", {("source", energy)})
            PassStrip(gr, a, "box16y", {("source", b)})
            PassStrip(gr, b, "box16x", {("source", a)})
            PassStrip(gr, a, "box16y", {("source", b)})
            PassStrip(gr, New Strip(_stripWeights, top), "weight",
                      {("energy", energy), ("wide", a), ("reference", _reference), ("placed", _placed)},
                      ("noiseFloor", {_noiseFloor}), ("wideFloor", {_wideFloor}))
            If index > 0 Then
                Dim before = index - 1
                StoreWeights(gr, New Strip(_stripWeightsBefore, Math.Max(0, Math.Min(_height - _strips.Rows, before * _strips.Inner - StripMargin))), before)
            End If
            If index = _strips.Count - 1 Then StoreWeights(gr, New Strip(_stripWeights, top), index)
            Swap(_stripWeights, _stripWeightsBefore)
            gr.Flush()
            gr.Submit(False)
        End Sub

        Private Sub StoreWeights(gr As GRContext, source As Strip, index As Integer)
            Dim first = index * _strips.Inner
            PassRows(gr, New Strip(_weights(0), 0), _width, first, Math.Min(_strips.Inner, _height - first), "copy", {("source", source)})
        End Sub

        Private Sub PassStrip(gr As GRContext, target As Strip, name As String, children As (Name As String, Source As Object)(),
                              ParamArray uniforms As (Name As String, Values As Single())())
            PassRows(gr, target, _width, target.Top, _strips.Rows, name, children, uniforms)
        End Sub

        ''' <summary>Rechnet eine Flaeche voller Groesse neu, deren Programm vom alten Stand nur den Punkt selbst liest:
        ''' Streifen fuer Streifen ueber eine Arbeitsflaeche, denn Quelle kann nicht zugleich Ziel sein.</summary>
        Private Sub Update(gr As GRContext, target As SKSurface, name As String, children As (Name As String, Source As Object)(),
                           ParamArray uniforms As (Name As String, Values As Single())())
            For first = 0 To _height - 1 Step _strips.Rows
                Dim rows = Math.Min(_strips.Rows, _height - first)
                Dim work As New Strip(_stripA, first)
                PassRows(gr, work, _width, first, rows, name, children, uniforms)
                PassRows(gr, New Strip(target, 0), _width, first, rows, "copy", {("source", work)})
                gr.Flush()
                gr.Submit(False)
            Next
        End Sub

        ' Wie genau GridProducts rechnet. Halbe Gleitkomma hat 11 gueltige Stellen, und die Karte schneidet ab: je
        ' Zeilensumme und fuer die Summe ueber die Hoehe hoechstens ein Tausendstel, zusammen hoechstens 0,002 der
        ' Wurzel aus beiden Quadratsummen (Cauchy-Schwarz), etwas Luft fuer die Summen in einfacher Gleitkomma.
        ' Dazu kommt, was unter die kleinste volle Zahl der halben Gleitkomma faellt; manche Karte macht daraus null.
        Private Const SearchValueLimit As Double = 32768.0
        Private Const SearchLineLimit As Double = 60000.0
        Private Const SmallestLargest As Double = 0.000000000001
        Private Const SmallestHalf As Double = 0.000061035
        ''' <summary>Fehler einer Summe, bezogen auf die Wurzel aus beiden Quadratsummen der Kachel.</summary>
        Friend Const GridRelativeError As Double = 0.0025
        ''' <summary>Fehler eines hochgeladenen Werts, bezogen auf den groessten Betrag des Bildes.</summary>
        Friend Const GridValueError As Double = 2.0 * SmallestHalf / SearchValueLimit

        ''' <summary>Was in einer Zeilensumme von <see cref="GridProducts"/> einer Eins entspricht.</summary>
        Private Shared Function SearchStep(reference As AlignmentFieldEstimator.Plane, frame As AlignmentFieldEstimator.Plane, half As Integer) As Double
            Return (2 * half + 1) * Math.Max(SmallestLargest, reference.Largest()) * Math.Max(SmallestLargest, frame.Largest()) / SearchLineLimit
        End Function

        ''' <summary>Fester Fehler einer Summe von <see cref="GridProducts"/>: was Zeilensummen und Gesamtsumme unter
        ''' der kleinsten vollen Zahl verlieren.</summary>
        Friend Shared Function GridProductError(reference As AlignmentFieldEstimator.Plane, frame As AlignmentFieldEstimator.Plane, half As Integer) As Double
            Return (2 * half + 1 + 32) * SmallestHalf * SearchStep(reference, frame, half)
        End Function

        ''' <summary>Fuer die grobe Suche des Verschiebungsfelds: je Knoten eines Rasters und je Verschiebung bis
        ''' <paramref name="range"/> Punkte die Summe der Produkte beider Bilder ueber die Kachel, was ausserhalb liegt
        ''' zaehlt null. Zurueck kommen alle Knoten der ersten Verschiebung, dann die der naechsten (zeilenweise).
        ''' Laeuft als ein Auftrag und darf sich mit <see cref="Place"/> und <see cref="Merge"/> einer anderen Aufnahme
        ''' abwechseln.</summary>
        Friend Function GridProducts(reference As AlignmentFieldEstimator.Plane, frame As AlignmentFieldEstimator.Plane, columns As Integer, rows As Integer,
                                     nodeDistance As Integer, half As Integer, range As Integer) As Double()
            ' Rundum null, so weit eine Kachel samt Verschiebung reicht: dann braucht das Programm keine Grenzen.
            Dim border = half + range + 1
            Dim width = reference.Width + 2 * border, height = reference.Height + 2 * border
            Dim side = 2 * range + 1, perRow = (side + 3) \ 4, draws = side * perRow
            ' Hochgeladen auf den groessten Betrag gestreckt, und die Zeilensumme so, dass sie die halbe Gleitkomma
            ' ausnutzt und nicht ueberlaeuft.
            Dim gain = SearchLineLimit / ((2 * half + 1) * SearchValueLimit * SearchValueLimit)
            Dim referenceValues = If(_searchedReference Is reference, Nothing, WithBorder(reference, border))
            Dim frameValues = WithBorder(frame, border)
            Dim sums As Half() = Nothing
            RunJob(Sub(gr)
                       If _searchReference Is Nothing Then
                           _searchReference = NewSurface(gr, width, height)
                           _searchFrame = NewSurface(gr, width, height)
                           _searchLines = NewSurface(gr, columns, reference.Height)
                           _searchSums = NewSurface(gr, columns, rows * draws)
                       End If
                       If referenceValues IsNot Nothing Then Draw(gr, _searchReference, referenceValues, width, height)
                       Draw(gr, _searchFrame, frameValues, width, height)
                       For i = 0 To draws - 1
                           Dim first = (i Mod perRow) * 4 - range
                           Pass(gr, _searchLines, columns, reference.Height, "searchLines", {("reference", _searchReference), ("frame", _searchFrame)},
                                ("place", {CSng(nodeDistance), CSng(border), CSng(first), CSng(i \ perRow - range)}), ("gain", {CSng(gain)}))
                           _searchSums.Canvas.Save()
                           _searchSums.Canvas.Translate(0, i * rows)
                           Pass(gr, _searchSums, columns, rows, "searchSums", {("lines", _searchLines)}, ("place", {CSng(nodeDistance), CSng(reference.Height)}))
                           _searchSums.Canvas.Restore()
                       Next
                       sums = Read(_searchSums, columns, rows * draws)
                   End Sub)
            _searchedReference = reference
            Dim result(side * side * columns * rows - 1) As Double
            Dim back = 32.0 * SearchStep(reference, frame, half) * If(WrongProductsForChecks, 0.9, 1.0)
            Parallel.For(0, side * side,
                Sub(shift)
                    Dim right = shift Mod side, i = (shift \ side) * perRow + right \ 4, channel = right Mod 4
                    For n = 0 To columns * rows - 1
                        result(shift * columns * rows + n) = CDbl(CType(sums((i * columns * rows + n) * 4 + channel), Single)) * back
                    Next
                End Sub)
            Return result
        End Function

        Private Shared Function WithBorder(plane As AlignmentFieldEstimator.Plane, border As Integer) As Half()
            Dim width = plane.Width + 2 * border
            Dim stretch = CSng(SearchValueLimit / Math.Max(SmallestLargest, plane.Largest()))
            Dim result(width * (plane.Height + 2 * border) * 4 - 1) As Half
            Parallel.For(0, plane.Height,
                Sub(y)
                    For x = 0 To plane.Width - 1
                        Dim v = plane.Values(y * plane.Width + x) * stretch
                        Dim coarse = CType(v, Half)
                        Dim o = ((y + border) * width + x + border) * 4
                        result(o) = coarse
                        result(o + 1) = CType(v - CType(coarse, Single), Half)
                    Next
                End Sub)
            Return result
        End Function

        ''' <summary>Legt fertige Werte ab der linken oberen Ecke in eine Flaeche; nur auf dem Faden der Karte.</summary>
        Private Shared Sub Draw(gr As GRContext, target As SKSurface, values As Half(), width As Integer, rows As Integer, Optional top As Integer = 0)
            Dim pin = GCHandle.Alloc(values, GCHandleType.Pinned)
            Try
                Using raster = SKImage.FromPixels(New SKImageInfo(width, rows, SKColorType.RgbaF16, SKAlphaType.Premul), pin.AddrOfPinnedObject(), width * 8),
                      texture = raster.ToTextureImage(gr, False, True),
                      paint As New SKPaint With {.BlendMode = SKBlendMode.Src}
                    If texture Is Nothing Then
                        NoteIfShortOfMemory(width, rows)
                        Throw New FailedException("Das Hochladen ist gescheitert.")
                    End If
                    target.Canvas.DrawImage(texture, 0, top, paint)
                    gr.Flush()
                    gr.Submit(True)
                End Using
            Finally
                pin.Free()
            End Try
        End Sub

        Private Shared Function WeightOf(exponent As Half, mantissa As Half) As Single
            Dim m = CType(mantissa, Single)
            Return If(m > 0, CSng(m * Math.Pow(2.0, CType(exponent, Single))), 0.0F)
        End Function

        Private Shared Sub Swap(ByRef a As SKSurface, ByRef b As SKSurface)
            Dim t = a
            a = b
            b = t
        End Sub

        ''' <summary>Rechnet eine Stufe der Aufnahme in das laufende Mittel, Streifen fuer Streifen ueber die
        ''' Arbeitsflaechen und zurueck: Quelle kann nicht zugleich Ziel sein, und vom alten Stand zaehlt nur der Punkt
        ''' selbst.</summary>
        Private Sub Blend(gr As GRContext, l As Integer)
            Dim w = LevelWidth(l), h = LevelHeight(l)
            Dim last = {If(l = _levels - 1, 1.0F, 0.0F)}
            Dim children = {("fine", CObj(_images(l))), ("coarse", _images(Math.Min(l + 1, _levels - 1))), ("weight", _weights(l)), ("mean", _means(l)), ("rest", _rests(l))}
            For first = 0 To h - 1 Step _strips.Rows
                Dim rows = Math.Min(_strips.Rows, h - first)
                Dim mean As New Strip(_stripA, first), rest As New Strip(_stripB, first)
                PassRows(gr, mean, w, first, rows, "blend", children, ("last", last), ("writeRest", {0.0F}))
                PassRows(gr, rest, w, first, rows, "blend", children, ("last", last), ("writeRest", {1.0F}))
                PassRows(gr, New Strip(_means(l), 0), w, first, rows, "copy", {("source", mean)})
                PassRows(gr, New Strip(_rests(l), 0), w, first, rows, "copy", {("source", rest)})
                gr.Flush()
                gr.Submit(False)
            Next
        End Sub

        Private Function LevelWidth(level As Integer) As Integer
            Return ((_width - 1) >> level) + 1
        End Function

        Private Function LevelHeight(level As Integer) As Integer
            Return ((_height - 1) >> level) + 1
        End Function

        ''' <summary>Der Stand der Mischung ab der ersten Stufe mit hoechstens <paramref name="longSide"/> Punkten,
        ''' als Mittel mit Gewicht 1 fuer <see cref="MergeBuildPreview.FromPyramid"/>.</summary>
        Friend Function ReadCoarseLevels(longSide As Integer) As (Bands As List(Of PyramidLevel), Weights As List(Of PyramidLevel))
            Dim first = 0
            While first < _levels - 1 AndAlso Math.Max(LevelWidth(first), LevelHeight(first)) > longSide
                first += 1
            End While
            Dim bands = ReadLevels(first)
            Dim weights = bands.Select(Function(b)
                                           Dim one = PyramidLevel.Create(b.Width, b.Height, 1)
                                           Array.Fill(one.Values, 1.0F)
                                           Return one
                                       End Function).ToList()
            Return (bands, weights)
        End Function

        ''' <summary>Die gemischte Laplace-Pyramide ab der Stufe <paramref name="first"/>, schon durch die Gewichte
        ''' geteilt.</summary>
        Private Function ReadLevels(first As Integer) As List(Of PyramidLevel)
            Dim result As New List(Of PyramidLevel)()
            Dim invalid = 0
            Dim allMeans(_levels - 1)() As Half, allRests(_levels - 1)() As Half
            Dim coarse = first
            If first = 0 Then
                ' Die feinste Stufe allein: sie ist drei Viertel der Menge.
                RunJob(Sub(gr) allMeans(0) = Read(_means(0), _width, _height))
                RunJob(Sub(gr) allRests(0) = Read(_rests(0), _width, _height))
                coarse = 1
            End If
            RunJob(Sub(gr)
                       For i = coarse To _levels - 1
                           allMeans(i) = Read(_means(i), LevelWidth(i), LevelHeight(i))
                           allRests(i) = Read(_rests(i), LevelWidth(i), LevelHeight(i))
                       Next
                   End Sub)
            For l = first To _levels - 1
                Dim w = LevelWidth(l), h = LevelHeight(l)
                Dim means = allMeans(l), rests = allRests(l)
                allMeans(l) = Nothing
                allRests(l) = Nothing
                Dim band = PyramidLevel.Create(w, h, 3)
                Dim values = band.Values
                Parallel.For(0, h,
                    Sub(y)
                        For p = y * w To (y + 1) * w - 1
                            For c = 0 To 2
                                values(p * 3 + c) = CType(means(p * 4 + c), Single) + CType(rests(p * 4 + c), Single)
                            Next
                            ' Die Bezugsaufnahme deckt jeden Punkt; ohne Gewicht ist etwas verloren gegangen.
                            If Not (CType(rests(p * 4 + 3), Single) >= 1.0F) OrElse Not Single.IsFinite(values(p * 3) + values(p * 3 + 1) + values(p * 3 + 2)) Then Volatile.Write(invalid, 1)
                        Next
                    End Sub)
                result.Add(band)
            Next
            If invalid <> 0 Then Throw New FailedException("Der Stand auf der Karte ist unvollstaendig.")
            Return result
        End Function

        ''' <summary>Was nach der letzten Aufnahme zurueck auf den Prozessor geht, in der Form, in der er es selbst
        ''' mitfuehrt; die Baender sind schon durch die Gewichte geteilt.</summary>
        Friend NotInheritable Class FinalState
            Public Bands As List(Of PyramidLevel)
            Public Common As Byte()
            Public RangeMin, RangeMax As Single()
            Public EnergySum, EnergyMax, Contributors, PlainSum As Single()
        End Class

        Friend Function ReadFinal(withRange As Boolean, withSmoothing As Boolean) As FinalState
            Dim count = _width * _height
            Dim state As New FinalState With {.Bands = ReadLevels(0), .Common = New Byte(count - 1) {}}
            Dim values As Half() = Nothing
            If withRange Then
                RunJob(Sub(gr) values = Read(_range, _width, _height))
                Dim range = values
                state.RangeMin = New Single(count - 1) {}
                state.RangeMax = New Single(count - 1) {}
                ForPixels(Sub(p)
                              state.RangeMin(p) = CType(range(p * 4), Single) + CType(range(p * 4 + 2), Single)
                              state.RangeMax(p) = CType(range(p * 4 + 1), Single) + CType(range(p * 4 + 3), Single)
                          End Sub)
            End If
            RunJob(Sub(gr) values = Read(_sharpness, _width, _height))
            Dim sharpness = values
            ForPixels(Sub(p) state.Common(p) = If(CType(sharpness(p * 4 + 2), Single) > 0.5F, CByte(1), CByte(0)))
            If withSmoothing Then
                RunJob(Sub(gr) values = Read(_plain, _width, _height))
                Dim plain = values
                state.EnergySum = New Single(count - 1) {}
                state.EnergyMax = New Single(count - 1) {}
                state.Contributors = New Single(count - 1) {}
                state.PlainSum = New Single(count * 3 - 1) {}
                ForPixels(Sub(p)
                              Dim n = CType(plain(p * 4 + 3), Single)
                              Dim mean = CType(sharpness(p * 4), Single) / 4096.0F, largest = CType(sharpness(p * 4 + 1), Single) / 4096.0F
                              state.Contributors(p) = n
                              state.EnergySum(p) = mean * mean * n
                              state.EnergyMax(p) = largest * largest
                              For c = 0 To 2
                                  state.PlainSum(p * 3 + c) = CType(plain(p * 4 + c), Single) * n
                              Next
                          End Sub)
            End If
            Return state
        End Function

        Private Sub ForPixels(work As Action(Of Integer))
            Parallel.For(0, _height,
                Sub(y)
                    For p = y * _width To (y + 1) * _width - 1
                        work(p)
                    Next
                End Sub)
        End Sub

        ''' <summary>Rechnet ein Programm ueber die linke obere Ecke von <paramref name="target"/>.</summary>
        Private Sub Pass(gr As GRContext, target As SKSurface, width As Integer, height As Integer, name As String,
                         children As (Name As String, Source As Object)(), ParamArray uniforms As (Name As String, Values As Single())())
            PassRows(gr, New Strip(target, 0), width, 0, height, name, children, uniforms)
        End Sub

        ''' <summary>Rechnet <paramref name="rowCount"/> Zeilen ab der Zeile <paramref name="first"/>, gezaehlt im Bild und
        ''' nicht im Streifen: die Programme merken von den Streifen nichts.</summary>
        Private Sub PassRows(gr As GRContext, target As Strip, width As Integer, first As Integer, rowCount As Integer, name As String,
                             children As (Name As String, Source As Object)(), ParamArray uniforms As (Name As String, Values As Single())())
            Dim effect = EffectFor(name)
            Dim owned As New List(Of IDisposable)()
            Try
                Using childSet As New SKRuntimeEffectChildren(effect), uniformSet As New SKRuntimeEffectUniforms(effect)
                    For Each child In children
                        Dim image = TryCast(child.Source, SKImage)
                        Dim strip = TryCast(child.Source, Strip)
                        If image Is Nothing Then
                            image = If(strip?.Surface, TryCast(child.Source, SKSurface)).Snapshot()
                            owned.Add(image)
                        End If
                        Dim part = image.ToRawShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, New SKSamplingOptions(SKFilterMode.Nearest),
                                                     SKMatrix.CreateTranslation(0, If(strip Is Nothing, 0, strip.Top)))
                        owned.Add(part)
                        childSet(child.Name) = part
                    Next
                    For Each uniform In uniforms
                        If uniform.Values.Length = 1 Then uniformSet(uniform.Name) = uniform.Values(0) Else uniformSet(uniform.Name) = uniform.Values
                    Next
                    Using shader = effect.ToShader(uniformSet, childSet), paint As New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                        Dim rows = Math.Max(1, BandPixels \ width), canvas = target.Surface.Canvas
                        canvas.Save()
                        canvas.Translate(0, -target.Top)
                        For top = first To first + rowCount - 1 Step rows
                            canvas.DrawRect(0, top, width, Math.Min(rows, first + rowCount - top), paint)
                            If rowCount > rows Then
                                gr.Flush()
                                gr.Submit(False)
                            End If
                        Next
                        canvas.Restore()
                    End Using
                End Using
            Finally
                ' Vor dem naechsten Zeichnen in dieselbe Flaeche frei, sonst legte Skia eine Kopie an.
                For Each item In owned
                    item.Dispose()
                Next
            End Try
        End Sub

        Private Function EffectFor(name As String) As SKRuntimeEffect
            Dim effect As SKRuntimeEffect = Nothing
            If _effects.TryGetValue(name, effect) Then Return effect
            Dim source = ProgramText(name).Replace("@W@", _width.ToString()).Replace("@H@", _height.ToString()).
                Replace("@T@", AlignmentFieldEstimator.CoarseHalfTile.ToString()).Replace("@F@", _fieldSize.ToString()).Replace("@F2@", (_fieldSize + HdrMergeService.SaturationGrow).ToString()).
                Replace("@G@", HdrMergeService.SaturationGrow.ToString()).Replace("@C@", _cellSize.ToString()).Replace("@C2@", (_cellSize \ 2).ToString())
            Dim errors As String = Nothing
            effect = SKRuntimeEffect.CreateShader(CommonText & source & vbLf & "float4 main(float2 p){ return " & If(name = "copy", "body(p)", "rounded(body(p))") & "; }", errors)
            If effect Is Nothing Then Throw New FailedException($"Das Programm '{name}' laesst sich nicht uebersetzen: {errors}")
            _effects(name) = effect
            Return effect
        End Function

        ''' <summary>Gibt alle Flaechen frei, auf dem Faden der Karte. Ist der Weg zu, geht das nicht mehr: dann
        ''' duerfen auch die Finalizer sie nicht auf einem fremden Faden anfassen.</summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then Return
            Dim surfaces As SKSurface()
            SyncLock _surfaces
                _disposed = True
                surfaces = _surfaces.ToArray()
            End SyncLock
            _upload = Nothing
            If surfaces.Length = 0 AndAlso _effects.Count = 0 Then Return
            Dim done As Boolean
            Dim effects = _effects.Values.ToArray()
            GpuImageService.TryRun(Function(gr)
                                       For Each surface In surfaces
                                           surface.Dispose()
                                       Next
                                       For Each effect In effects
                                           effect.Dispose()
                                       Next
                                       gr.PurgeUnlockedResources(True)
                                       gr.Flush()
                                       gr.Submit(True)
                                       Return True
                                   End Function, done)
            If done Then Return
            For Each surface In surfaces
                GC.SuppressFinalize(surface)
            Next
        End Sub

        ' ---- Die Programme (SkSL). SkSL kennt keine Bitoperationen, und ein Kind laesst sich nicht uebergeben.

        Private Const CommonText As String = "
float2 center(float2 p){ return floor(p) + 0.5; }
float4 rounded(float4 v){ float4 s = exp2(max(floor(log2(max(abs(v), float4(1e-9)))) - 10.0, float4(-24.0))); return floor(v / s + 0.5) * s; }
float3 coarsePart(float3 v){ float3 s = exp2(floor(log2(max(abs(v), float3(1e-9)))) - 9.0); return floor(v / s + 0.5) * s; }
float3 colorOf(float4 v){ return float3(v.r, v.g + v.a, v.b); }
float4 store(float3 v){ float g = coarsePart(v).g; return float4(v.r, g, v.b, v.g - g); }
float pack(float e){ return sqrt(max(e, 0.0)) * 4096.0; }
float unpack(float s){ float t = s / 4096.0; return t * t; }
void add(inout float E, inout float S, float e, float m){ if (m > 0.0) { if (e > E) { S *= exp2(E - e); E = e; } S += m * exp2(e - E); } }
void normal(inout float E, inout float S){ if (S > 0.0) { float k = floor(log2(S)); E += k; S *= exp2(-k); } else { E = 0.0; } }
"

        ''' <summary>Das Band einer Stufe: sie selbst minus die vergroesserte naechste (<see cref="ImagePyramid.Expand"/>).</summary>
        Private Const BandText As String = "
uniform shader fine; uniform shader coarse; uniform float last;
float3 band(float2 p){ float2 c = center(p); float3 x = colorOf(fine.eval(c)); if (last > 0.5) return x;
 float2 i = floor(c / 2.0); float2 odd = floor(c) - 2.0 * i; float3 u = float3(0.0);
 for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) {
  float2 k = mix(float2(z == 0 ? 0.75 : 0.125, y == 0 ? 0.75 : 0.125), float2(z == -1 ? 0.0 : 0.5, y == -1 ? 0.0 : 0.5), odd);
  if (k.x * k.y > 0.0) u += k.x * k.y * colorOf(coarse.eval(i + float2(float(z), float(y)) + 0.5)); }
 return x - u; }
"

        Private Shared Function ProgramText(name As String) As String
            Select Case name
                Case "copy"
                    Return "uniform shader source;
float4 body(float2 p){ return float4(source.eval(center(p))); }"
                Case "place" ' ImageAlignmentService.Warp samt AlignmentField.Offset, Ergebnis im Wurzelbereich
                    Return "uniform shader source; uniform shader field; uniform float4 rowX; uniform float4 rowY; uniform float2 rowW; uniform float4 node; uniform float4 grid;
float lanczos(float t){ if (abs(t) < 1e-4) return 1.0; if (abs(t) >= 3.0) return 0.0; float v = 3.14159265 * t; return 3.0 * sin(v) * sin(v / 3.0) / (v * v); }
float2 nodeAt(float2 k){ float4 v = float4(field.eval(k + 0.5)); return v.xy * 16.0 + v.zw; }
float4 body(float2 p){ float2 o = floor(p); float2 d = float2(0.0);
 if (grid.w > 0.5) { float2 k = clamp((o - node.xy) / node.z, float2(0.0), grid.xy - 1.0); float2 k0 = min(grid.xy - 2.0, floor(k)); float2 f = k - k0;
  d = mix(mix(nodeAt(k0), nodeAt(k0 + float2(1.0, 0.0)), f.x), mix(nodeAt(k0 + float2(0.0, 1.0)), nodeAt(k0 + 1.0), f.x), f.y) * grid.z; }
 float2 q = o + d; float n = rowW.x * q.x + rowW.y * q.y;
 float2 v = d + float2(rowX.x * q.x + rowX.y * q.y + rowX.z - n * q.x, rowY.x * q.x + rowY.y * q.y + rowY.z - n * q.y) / (n + 1.0);
 float2 z = o + v; if (!(z.x >= 0.0 && z.y >= 0.0 && z.x <= @W@.0 - 1.0 && z.y <= @H@.0 - 1.0)) return float4(-1.0, 0.0, 0.0, 0.0);
 float2 g = floor(v); float2 f = v - g; float2 c = o + g + 0.5; float sx = 0.0; float sy = 0.0; float3 u = float3(0.0);
 for (int i = -2; i <= 3; i++) sx += lanczos(f.x - float(i));
 for (int j = -2; j <= 3; j++) { float wy = lanczos(f.y - float(j)); sy += wy; float3 r = float3(0.0);
  for (int i = -2; i <= 3; i++) r += lanczos(f.x - float(i)) * colorOf(source.eval(c + float2(float(i), float(j))));
  u += wy * r; }
 float s = sx * sy; if (abs(s) < 1e-6) s = 1.0; return store(pow(max(u / s, float3(0.0)), float3(0.45454545))); }"
                Case "fieldColumns" ' Felder der Helligkeit, erst die Spalten: mit einer Doppelschleife lehnt SkSL das Programm als zu gross ab
                    Return "uniform shader source; uniform shader reference;
float4 body(float2 p){ float2 o = float2(floor(p.x) + 0.5, floor(p.y) * @F@.0 + 0.5); float a = 0.0; float b = 0.0; float usable = 1.0; float inside = 1.0;
 for (int y = -@G@; y < @F2@; y++) { float2 c = o + float2(0.0, float(y)); if (c.y > 0.0 && c.y < @H@.0) {
  float3 u = colorOf(source.eval(c)); float3 v = float4(reference.eval(c)).rgb;
  if (max(max(u.r, u.g), u.b) >= 0.976955 || max(max(v.r, v.g), v.b) >= 0.95) usable = 0.0;
  if (y >= 0 && y < @F@) { a += v.g; if (u.r < -0.5) inside = 0.0; else b += pow(max(u.g, 0.0), 2.2); } } }
 return float4(a / @F@.0, b / @F@.0, usable, inside); }"
                Case "fieldRows"
                    Return "uniform shader source;
float4 body(float2 p){ float2 o = float2(floor(p.x) * @F@.0 + 0.5, floor(p.y) + 0.5); float a = 0.0; float b = 0.0; float usable = 1.0;
 for (int x = -@G@; x < @F2@; x++) { float2 c = o + float2(float(x), 0.0); if (c.x > 0.0 && c.x < @W@.0) {
  float4 u = float4(source.eval(c)); usable = min(usable, u.z); if (x >= 0 && x < @F@) { a += u.x; b += u.y; usable = min(usable, u.w); } } }
 return float4(a / @F@.0, b / @F@.0, usable, 1.0); }"
                Case "encode" ' Helligkeit; ungedeckte Punkte bekommen die Bezugsaufnahme (FillUncovered)
                    Return "uniform shader source; uniform shader reference; uniform float gain;
float4 body(float2 p){ float2 c = center(p); float4 u = float4(source.eval(c));
 return store(u.r > -0.5 ? colorOf(u) * gain : pow(max(float4(reference.eval(c)).rgb, float3(0.0)), float3(0.45454545))); }"
                Case "laplace" ' LaplaceSquared und ClearAtCoverageEdge; zweiter Kanal: zaehlt der Punkt?
                    Return "uniform shader image; uniform shader source;
float green(float2 c){ float u = 0.0; for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { float4 v = float4(image.eval(c + float2(float(x), float(y)))); u += (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0) * (v.g + v.a); } return u / 16.0; }
float4 body(float2 p){ float2 c = center(p); float2 e = float2(@W@.0, @H@.0) - 0.5;
 float l = 4.0 * green(c) - green(max(c - float2(1.0, 0.0), 0.5)) - green(min(c + float2(1.0, 0.0), e)) - green(max(c - float2(0.0, 1.0), 0.5)) - green(min(c + float2(0.0, 1.0), e));
 float d = 1.0; for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) d = min(d, float4(source.eval(c + float2(float(x), float(y)))).r);
 return d > -0.5 ? float4(pack(l * l), 1.0, 0.0, 1.0) : float4(0.0, 0.0, 0.0, 1.0); }"
                Case "box2x" : Return BoxText(2, True)
                Case "box2y" : Return BoxText(2, False)
                Case "box16x" : Return BoxText(FocusStackService.WideRadius, True)
                Case "box16y" : Return BoxText(FocusStackService.WideRadius, False)
                Case "inside" ' DivideByShare; ungedeckte Punkte zaehlen fuer das weite Mass nicht
                    Return "uniform shader source; uniform shader placed;
float4 body(float2 p){ float2 c = center(p); float2 t = float4(source.eval(c)).xy; if (float4(placed.eval(c)).r < -0.5) return float4(0.0, 0.0, 0.0, 1.0);
 float e = unpack(t.x); if (t.y < 0.01) e = 0.0; else if (t.y < 0.9999) e /= t.y; return float4(pack(e), 1.0, 0.0, 1.0); }"
                Case "weight" ' Gewicht wie im Prozessor-Weg, im Zweierlogarithmus; vierter Kanal: das Schaerfemass
                    Return ("uniform shader energy; uniform shader wide; uniform shader reference; uniform shader placed; uniform float noiseFloor; uniform float wideFloor;
float4 body(float2 p){ float2 c = center(p); if (float4(placed.eval(c)).r < -0.5) return float4(0.0);
 float sharp = float4(energy.eval(c)).x; float2 t = float4(wide.eval(c)).xy; float w = unpack(t.x);
 if (t.y < 0.01) w = 0.0; else if (t.y < 0.9999) w /= t.y;
 float ex = max(0.0, unpack(float4(reference.eval(c)).a) - wideFloor);
 float q = (max(0.0, unpack(sharp) - noiseFloor) + @S@ * noiseFloor) / (ex + @S@ * noiseFloor); float k = (max(0.0, w - wideFloor) + @S@ * wideFloor) / (ex + @S@ * wideFloor);
 float l = clamp(@E1@ * log2(q) + @E2@ * log2(k), -@M@, @M@); float x = floor(l); return float4(x, exp2(l - x), 0.0, sharp); }").
                        Replace("@S@", Number(FocusStackService.FloorShare)).Replace("@E1@", Number(FocusStackService.WeightExponent)).
                        Replace("@E2@", Number(FocusStackService.WideExponent)).Replace("@M@", Number(FocusStackService.MaxLogWeight / Math.Log(2.0)))
                Case "reduceWeight"
                    Return "uniform shader source;
float4 body(float2 p){ float2 c = 2.0 * floor(p) + 0.5; float E = -1000.0; float S = 0.0;" & vbLf &
                        ForKernel(Function(x, y, k) $" {{ float2 t = float4(source.eval(c + float2({Whole(x)}.0, {Whole(y)}.0))).xy; add(E, S, t.x, t.y * {k}.0); }}") &
                        " normal(E, S); return float4(S > 0.0 ? E - 8.0 : 0.0, S, 0.0, 1.0); }"
                Case "reduceImage"
                    Return "uniform shader source;
float4 body(float2 p){ float2 c = 2.0 * floor(p) + 0.5; float3 u = float3(0.0);" & vbLf &
                        ForKernel(Function(x, y, k) $" u += {k}.0 * colorOf(source.eval(c + float2({Whole(x)}.0, {Whole(y)}.0)));") &
                        " return store(u / 256.0); }"
                Case "blend"
                    Return BandText & "uniform shader weight; uniform shader mean; uniform shader rest; uniform float writeRest;
float4 body(float2 p){ float2 c = center(p); float2 t = float4(weight.eval(c)).xy; float4 u = float4(mean.eval(c)); float4 v = float4(rest.eval(c));
 float3 m = u.rgb + v.rgb; float E = -1000.0; float S = 0.0; add(E, S, u.a, v.a); add(E, S, t.x, t.y);
 if (t.y > 0.0) { float k = t.y * exp2(t.x - E) / S; m += k * (band(p) - m); }
 normal(E, S); float3 h = coarsePart(m); return writeRest > 0.5 ? float4(m - h, S) : float4(h, E); }"
                Case "range" ' FocusStackFinish.ObserveRange, grob und Rest
                    Return "uniform shader image; uniform shader weight; uniform shader before;
float4 body(float2 p){ float2 c = center(p); float4 u = float4(before.eval(c)); if (float4(weight.eval(c)).y <= 0.0) return u;
 float l = dot(colorOf(image.eval(c)), float3(0.299, 0.587, 0.114)); float2 t = float2(min(u.x + u.z, l), max(u.y + u.w, l)); float2 g = coarsePart(float3(t, 0.0)).xy; return float4(g, t - g); }"
                Case "sharpness" ' FocusStackFinish.ObserveFlat: mittleres und groesstes Schaerfemass; dritter Kanal: von allen gedeckt
                    Return "uniform shader weight; uniform shader before; uniform shader plain;
float4 body(float2 p){ float2 c = center(p); float4 u = float4(before.eval(c)); float4 t = float4(weight.eval(c)); if (t.y <= 0.0) u.z = 0.0;
 float n = float4(plain.eval(c)).a;
 if (t.y > 0.0) { u.x = pack((unpack(u.x) * n + unpack(t.a)) / (n + 1.0)); u.y = max(u.y, t.a); }
 return u; }"
                Case "plain" ' ObserveFlat: ungewichtetes Mittel der feinsten Stufe und Zahl der Aufnahmen
                    Return BandText & "uniform shader weight; uniform shader before;
float4 body(float2 p){ float2 c = center(p); float4 u = float4(before.eval(c)); if (float4(weight.eval(c)).y <= 0.0) return u; float n = u.a + 1.0;
 return float4(u.rgb + (band(p) - u.rgb) / n, n); }"
                Case "searchLines" ' grobe Suche (GridProducts): je Knotenspalte und Bildzeile das Produkt ueber die Breite der Kachel, vier Verschiebungen
                    Return "uniform shader reference; uniform shader frame; uniform float4 place; uniform float gain;
float one(float2 c){ float2 v = float4(frame.eval(c)).xy; return v.x + v.y; }
float4 body(float2 p){ float2 o = float2(floor(p.x) * place.x, floor(p.y)) + place.y + 0.5; float4 s = float4(0.0);
 for (int i = -@T@; i <= @T@; i++) { float2 c = o + float2(float(i), 0.0); float2 u = float4(reference.eval(c)).xy; float2 d = c + place.zw;
  s += (u.x + u.y) * float4(one(d), one(d + float2(1.0, 0.0)), one(d + float2(2.0, 0.0)), one(d + float2(3.0, 0.0))); }
 return s * gain; }"
                Case "searchSums" ' dann ueber die Hoehe
                    Return "uniform shader lines; uniform float2 place;
float4 body(float2 p){ float2 o = float2(floor(p.x), floor(p.y) * place.x) + 0.5; float4 s = float4(0.0);
 for (int i = -@T@; i <= @T@; i++) { float y = o.y + float(i); if (y > 0.0 && y < place.y) s += float4(lines.eval(float2(o.x, y))); }
 return s / 32.0; }"
                Case "cells" ' Mitten der Zellen der Herkunftskarte (MergeOriginMap.Observe)
                    Return "uniform shader weight;
float4 body(float2 p){ return float4(float4(weight.eval(min(floor(p) * @C@.0 + @C2@.5, float2(@W@.0, @H@.0) - 0.5))).xy, 0.0, 1.0); }"
            End Select
            Throw New ArgumentException(name)
        End Function

        Private Shared Function BoxText(radius As Integer, horizontal As Boolean) As String
            Return "uniform shader source;
float4 body(float2 p){ float2 c = center(p); float2 u = float2(0.0);
 for (int i = -@R@; i <= @R@; i++) { float2 t = float4(source.eval(c + @D@)).xy; u += float2(unpack(t.x), t.y); }
 u /= @N@.0; return float4(pack(u.x), u.y, 0.0, 1.0); }".
                Replace("@R@", radius.ToString()).Replace("@N@", (2 * radius + 1).ToString()).
                Replace("@D@", If(horizontal, "float2(float(i), 0.0)", "float2(0.0, float(i))"))
        End Function

        ''' <summary>Die 25 Gewichte von <see cref="ImagePyramid.Reduce"/> (zusammen 256).</summary>
        Private Shared Function ForKernel(line As Func(Of Integer, Integer, Integer, String)) As String
            Dim kernel = {1, 4, 6, 4, 1}
            Dim text As New StringBuilder()
            For y = 0 To 4
                For x = 0 To 4
                    text.Append(line(x - 2, y - 2, kernel(x) * kernel(y))).Append(vbLf)
                Next
            Next
            Return text.ToString()
        End Function

        ''' <summary>Eine ganze Zahl im Programmtext. Ohne feste Kultur schriebe ein schwedisches oder
        ''' norwegisches System das Minus als U+2212, und das Programm liesse sich nicht uebersetzen.</summary>
        Private Shared Function Whole(value As Integer) As String
            Return value.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        Private Shared Function Number(value As Double) As String
            Return value.ToString("0.0######", Globalization.CultureInfo.InvariantCulture)
        End Function

    End Class

End Namespace
