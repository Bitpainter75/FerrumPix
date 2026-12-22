Imports System
Imports System.Threading

Namespace Services

    ''' <summary>Wie gross die Vorschau des Editors ist, je nachdem, wo die Kette rechnet.
    '''
    ''' AUF DEM PROZESSOR wie seit jeher: die laengste Kante des groessten Bildschirms, mindestens
    ''' 2560 (EditorViewModel.PreviewMaxDimension). Daran aendert sich nichts, auch kein Byte.
    '''
    ''' MIT DER KARTE (nur wenn die Kette dort wirklich rechnet: Schalter an, Kontext steht,
    ''' Selbstpruefung bestanden) wird das Bild in den Bildschirm eingepasst, nie groesser und nie
    ''' kleiner als die Kante des Prozessorwegs. Die Vorschau mit Karte ist also nie groeber als
    ''' auf dem Prozessor; ein Hochkant-Bild am Querbildschirm bekommt dieselbe lange Kante wie dort.
    ''' Weil die eingepasste Kante die des Prozessorwegs nie uebersteigt, ist sie damit stets die
    ''' des Prozessorwegs; die fruehere Ersparnis des Einpassens (3:2 an 3840x2160 auf 3240x2160,
    ''' gemessen 20 bis 35 Prozent, Plan GRAFIKKARTE_UND_PROZESSOR.md) entfaellt.
    '''
    ''' VOLLE GROESSE mit der Karte und mindestens 4 GB eigenem Speicher fuer Bilder bis rund 25 MP
    ''' (<see cref="FullSizeMaxPixels"/>): dann rechnet die Vorschau im Massstab des Exports, und
    ''' Schaerfe, Rauschminderung und Korn sehen in der Vorschau so aus wie im fertigen Bild. Groessere
    ''' Bilder kosten auf der Karte zu viel (40 MP schwer kalt 1,5 s) und werden eingepasst. Der
    ''' Speicher der Karte folgt gemessen grob 0,3 GB plus 60 bis 65 Byte je Bildpunkt; verlangt ist
    ''' das Doppelte davon, weil Oberflaeche und andere Programme auf derselben Karte liegen (an der
    ''' Messkarte belegte der uebrige Desktop rund 3 von 8 GB). Ohne sichere Angabe des Speichers
    ''' (kein Vulkan, Karte nicht eindeutig, Grafik im Prozessor) gilt die Karte als klein.</summary>
    Public NotInheritable Class PreviewSizePolicy

        Private Sub New()
        End Sub

        ''' <summary>Woher die Groesse der Vorschau kommt.</summary>
        Public Enum PreviewSizeKind
            ''' <summary>Prozessor: laengste Bildschirmkante wie bisher.</summary>
            Processor
            ''' <summary>Karte: in den Bildschirm eingepasst, mindestens die Kante des Prozessorwegs.</summary>
            CardFitted
            ''' <summary>Karte mit genug Speicher: volle Groesse des Bildes.</summary>
            CardFull
        End Enum

        Public Structure PreviewSizeChoice
            ''' <summary>Die laengste Kante, die an CreatePreviewWorkingBitmap geht.</summary>
            Public MaxDimension As Integer
            Public Kind As PreviewSizeKind
        End Structure

        ''' <summary>Untergrenze der Kante, wie auf dem Prozessorweg.</summary>
        Public Const MinimumEdge As Integer = 2560
        ''' <summary>Bis zu dieser Flaeche zeigt die Karte das Bild in voller Groesse: 6144x4096, so
        ''' gross wie das Zoom-Detail, also Bilder bis 24 MP mit Reserve.</summary>
        Public Const FullSizeMaxPixels As Long = 6144L * 4096L
        ''' <summary>Ab so viel eigenem Speicher gilt eine Karte als "4 GB". Treiber melden etwas
        ''' weniger als aufgedruckt (8 GB als 8151 MiB), daher die Grenze knapp darunter.</summary>
        Public Const FullSizeMinimumMiB As Integer = 3840
        ''' <summary>Grundbedarf der Karte unabhaengig von der Bildgroesse (Kontext, Skias eigener
        ''' Zwischenspeicher, Shader), gemessen rund 0,3 GB.</summary>
        Public Const CardBaseMiB As Integer = 300
        ''' <summary>Bedarf der Karte je Bildpunkt der Vorschau, gemessen 60 bis 65 Byte.</summary>
        Public Const CardBytesPerPixel As Integer = 65
        ''' <summary>So viel mehr Speicher als geschaetzt muss die Karte haben.</summary>
        Public Const CardMemoryReserveFactor As Integer = 2

        ''' <summary>Nur fuer den Pruefstand: ersetzt die Frage, ob die Kette auf der Karte rechnet.</summary>
        Friend Shared ChainOnCardForChecks As Boolean? = Nothing
        ''' <summary>Nur fuer den Pruefstand: ersetzt den ermittelten Speicher der Karte (MiB).</summary>
        Friend Shared CardMemoryMiBForChecks As Integer? = Nothing

        Private Shared ReadOnly _memoryLock As New Object()
        Private Shared _memoryRenderer As String
        Private Shared _memoryMiB As Integer

        ''' <summary>Die Wahl selbst, ohne den Zustand der Anwendung zu fragen.</summary>
        ''' <param name="processorEdge">Die Kante des Prozessorwegs (laengste Bildschirmkante).</param>
        ''' <param name="cardMemoryMiB">Eigener Speicher der Karte, 0 unbekannt.</param>
        ''' <param name="screenWidth">Breite des Bildschirms in Bildpunkten, 0 unbekannt.</param>
        Public Shared Function Choose(fullWidth As Integer, fullHeight As Integer, processorEdge As Integer,
                                      chainOnCard As Boolean, cardMemoryMiB As Integer,
                                      screenWidth As Integer, screenHeight As Integer) As PreviewSizeChoice
            Dim processor As New PreviewSizeChoice With {.MaxDimension = processorEdge, .Kind = PreviewSizeKind.Processor}
            If Not chainOnCard OrElse fullWidth <= 0 OrElse fullHeight <= 0 Then Return processor
            Dim longest = Math.Max(fullWidth, fullHeight)
            Dim pixels = CLng(fullWidth) * fullHeight
            If FullSizeFits(pixels, cardMemoryMiB) Then
                Return New PreviewSizeChoice With {.MaxDimension = longest, .Kind = PreviewSizeKind.CardFull}
            End If
            ' Ohne bekannten Bildschirm gibt es nichts einzupassen: dann wie der Prozessor.
            If screenWidth <= 0 OrElse screenHeight <= 0 Then Return processor
            Dim scale = Math.Min(screenWidth / CDbl(fullWidth), screenHeight / CDbl(fullHeight))
            Dim fitted = CInt(Math.Round(longest * scale))
            ' Nie groesser als auf dem Prozessor: dessen Kante ist die laengste aller Bildschirme.
            Dim edge = Math.Min(Math.Max(MinimumEdge, fitted), Math.Max(MinimumEdge, processorEdge))
            ' Und nie kleiner: die Kante des Prozessorwegs ist auch die Untergrenze. Sonst bekam ein
            ' Hochkant-Bild ueber 25 MP am Querbildschirm nur die kurze Bildschirmkante (X-T5 an
            ' 3840x2160 Kante 2560, Faktor 3,0 statt 2,0 auf dem Prozessor). Da die eingepasste Kante
            ' die des Prozessorwegs nie uebersteigt, ist die Kante hier stets die des Prozessorwegs.
            edge = Math.Max(edge, processorEdge)
            Return New PreviewSizeChoice With {.MaxDimension = edge, .Kind = PreviewSizeKind.CardFitted}
        End Function

        ''' <summary>Traegt die Karte das Bild in voller Groesse?</summary>
        Public Shared Function FullSizeFits(pixels As Long, cardMemoryMiB As Integer) As Boolean
            If pixels <= 0 OrElse pixels > FullSizeMaxPixels Then Return False
            If cardMemoryMiB < FullSizeMinimumMiB Then Return False
            Return EstimatedCardMiB(pixels) * CardMemoryReserveFactor <= cardMemoryMiB
        End Function

        ''' <summary>Geschaetzter Bedarf der Karte fuer eine Vorschau dieser Flaeche, in MiB.</summary>
        Public Shared Function EstimatedCardMiB(pixels As Long) As Long
            Return CardBaseMiB + (Math.Max(0L, pixels) * CardBytesPerPixel + (1024L * 1024L - 1)) \ (1024L * 1024L)
        End Function

        ''' <summary>Rechnet die Kette jetzt auf der Karte? Schalter an, Kontext steht, Selbstpruefung
        ''' bestanden. Startet den Faden der Karte NICHT und darf deshalb vom Anzeigefaden kommen.</summary>
        Public Shared Function ChainOnCard() As Boolean
            Dim forced = ChainOnCardForChecks
            If forced.HasValue Then Return forced.Value
            If Not GpuImageService.Enabled OrElse Not GpuImageService.IsRunning Then Return False
            Return ImageProcessor.LastGpuCheck.State = ImageProcessor.GpuCheckState.Works
        End Function

        ''' <summary>Wie <see cref="ChainOnCard"/>, aber steht die Selbstpruefung noch aus, wird sie
        ''' angestossen (ImageProcessor.EnsureGpuChecked). In der Anwendung wartet das nicht: bis sie
        ''' durch ist, gilt der Prozessorweg, und GpuCheckChanged laesst den Editor die Vorschau danach
        ''' abgleichen. Im Pruefstand laeuft sie hier. Nur im Hintergrund rufen: beim Oeffnen eines
        ''' Bildes.</summary>
        Public Shared Function ChainOnCardCheckingFirst() As Boolean
            Dim forced = ChainOnCardForChecks
            If forced.HasValue Then Return forced.Value
            If Not GpuImageService.Enabled Then Return False
            Try
                ImageProcessor.EnsureGpuChecked()
            Catch ex As Exception
                DiagnosticLogService.LogException("PreviewSize", ex)
            End Try
            Return ChainOnCard()
        End Function

        ''' <summary>Der eigene Speicher der Karte, auf der die Bildbearbeitung rechnet, in MiB; 0
        ''' heisst unbekannt. Zugeordnet ueber den Namen, den der Kontext meldet
        ''' (<see cref="VulkanMemoryService.DedicatedMiBForRenderer"/>); je Karte einmal gefragt. Die
        ''' erste Frage legt eine Vulkan-Instanz an und gehoert deshalb nicht auf den Anzeigefaden.</summary>
        Public Shared Function CardMemoryMiB() As Integer
            Dim forced = CardMemoryMiBForChecks
            If forced.HasValue Then Return forced.Value
            Dim renderer = GpuImageService.Renderer
            If String.IsNullOrWhiteSpace(renderer) Then Return 0
            SyncLock _memoryLock
                If String.Equals(_memoryRenderer, renderer, StringComparison.Ordinal) Then Return _memoryMiB
            End SyncLock
            Dim found = 0
            Try
                found = VulkanMemoryService.DedicatedMiBForRenderer(renderer)
            Catch ex As Exception
                DiagnosticLogService.LogException("PreviewSize", ex)
                found = 0
            End Try
            SyncLock _memoryLock
                _memoryRenderer = renderer
                _memoryMiB = found
            End SyncLock
            DiagnosticLogService.LogAlways("PreviewSize", $"Speicher der Karte '{renderer}': {If(found > 0, found & " MiB", "unbekannt")}")
            Return found
        End Function

    End Class

End Namespace
