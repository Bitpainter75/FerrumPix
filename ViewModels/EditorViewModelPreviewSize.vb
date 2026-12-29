Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Threading.Tasks
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports SkiaSharp

Namespace ViewModels

    ''' <summary>Die Groesse der Vorschau je nach Weg der Kette (Services.PreviewSizePolicy).
    '''
    ''' Auf dem Prozessor bleibt alles wie bisher (<see cref="PreviewMaxDimension"/>). Mit der Karte
    ''' wird die Vorschau in den Bildschirm eingepasst, mit genug Speicher der Karte zeigt sie Bilder
    ''' bis rund 25 MP in voller Groesse und damit im Massstab des Exports.
    '''
    ''' WECHSEL OHNE DECODE. Faellt die Karte aus (Geraeteverlust, haengender Treiber, Selbstpruefung
    ''' nicht bestanden) oder wird der Schalter umgelegt, entsteht die Vorschau in der neuen Groesse
    ''' aus dem vollen Arbeitsbild, das ohnehin im Speicher liegt (WorkingImageService.RebuildPreview).
    ''' Die Datei wird dafuer nicht noch einmal gelesen. Bis die neue Vorschau gerechnet ist, bleibt
    ''' das alte Bild stehen; in der eingepassten Ansicht sehen beide gleich aus. Waehrend eines Zugs,
    ''' Strichs oder Platzierens wartet der Wechsel, bis die Hand los ist.
    '''
    ''' DER ZUG. Zeichnet die Karte des Fensters den Zug (EditorViewModelGpuDisplay.vb) und rechnet die
    ''' Kette auf der Karte, ist die Vorschau selbst die Quelle statt der Kante 2048: ein Rahmen kostet
    ''' dort an der Vorschau kaum mehr (gemessen bauen 10 bis 23 ms, rechnen 14 bis 27 ms bis Kante
    ''' 3840, an 24 MP rund 36 ms), und nichts springt zwischen klein und gross. Ohne Anzeige (Dunst,
    ''' Farbsaum und andere Rezepte, die sie ablehnt) rechnet jeder Schritt die Szene, und die waechst
    ''' mit der Flaeche; dort bleibt die Kante 2048.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Die Kante, mit der die Vorschau des offenen Bildes entstand; 0 ohne Bild.</summary>
        Private _previewEdgeLimit As Integer
        ''' <summary>Laeuft der Zug auf der Vorschau selbst, weil die Karte des Fensters ihn zeichnet?</summary>
        Private _sliderDragOnDisplay As Boolean
        Private _previewSizeReconcileRunning As Boolean
        Private _previewSizeReconcileAgain As Boolean
        ''' <summary>Ein Wechsel der Groesse steht an, wartet aber auf das Ende eines Zugs oder Strichs.</summary>
        Private _previewSizeReconcileDeferred As Boolean
        Private _previewSizeRetryTimer As DispatcherTimer
        Private _previewSizeRegistered As Boolean

        ''' <summary>Alle Editoren, die eine Vorschau halten, schwach gehalten: die Meldungen der Karte
        ''' sind statisch und duerfen keinen Editor am Leben halten.</summary>
        Private Shared ReadOnly _previewSizeEditors As New List(Of WeakReference(Of EditorViewModel))()
        Private Shared _previewSizeEventsHooked As Boolean

        ''' <summary>So lange wartet ein aufgeschobener Wechsel, bevor er es erneut versucht.</summary>
        Private Const PreviewSizeRetryMs As Double = 500.0

        ''' <summary>Die Kante der Vorschau des offenen Bildes; ohne Bild die des Prozessorwegs.</summary>
        Private ReadOnly Property CurrentPreviewMaxDimension As Integer
            Get
                Dim edge = _previewEdgeLimit
                Return If(edge > 0, edge, PreviewMaxDimension)
            End Get
        End Property

        ''' <summary>Die Groesse der Vorschau fuer ein Bild dieser Masse. Faedenneutral, sofern
        ''' <see cref="PreviewMaxDimension"/> vorher auf dem Anzeigefaden gelesen wurde (es legt die
        ''' Masse des Bildschirms ab).</summary>
        ''' <param name="processorEdge">Die Kante des Prozessorwegs.</param>
        ''' <param name="checkGpuFirst">Eine ausstehende Selbstpruefung der Karte anstossen (in der
        ''' Anwendung ohne zu warten, PreviewSizePolicy.ChainOnCardCheckingFirst); nur im Hintergrund.</param>
        Private Shared Function ResolvePreviewSize(fullWidth As Integer, fullHeight As Integer, processorEdge As Integer,
                                                   checkGpuFirst As Boolean) As PreviewSizePolicy.PreviewSizeChoice
            Dim onCard = If(checkGpuFirst, PreviewSizePolicy.ChainOnCardCheckingFirst(), PreviewSizePolicy.ChainOnCard())
            ' Den Speicher der Karte nur fragen, wenn er etwas entscheiden kann.
            Dim memory = 0
            If onCard AndAlso CLng(fullWidth) * fullHeight <= PreviewSizePolicy.FullSizeMaxPixels Then memory = PreviewSizePolicy.CardMemoryMiB()
            Return PreviewSizePolicy.Choose(fullWidth, fullHeight, processorEdge, onCard, memory,
                                            _previewScreenWidth, _previewScreenHeight)
        End Function

        ''' <summary>Die Kante, mit der der Editor ein Bild dieser Masse oeffnen wuerde, fuer die Automatik
        ''' im Stapel (ImageProcessor.ApplyAutoAdjustmentsTo). Aus dem Hintergrund: den Bildschirm fragt
        ''' sie nicht selbst, das macht <see cref="ReadScreenForPreviewSize"/> beim Oeffnen des Fensters.</summary>
        Friend Shared Function AutoMeasureEdge(fullWidth As Integer, fullHeight As Integer) As Integer
            Dim processorEdge = If(_previewMaxDimensionResolved > 0, _previewMaxDimensionResolved, PreviewMaxDimensionWithoutScreen)
            Return ResolvePreviewSize(fullWidth, fullHeight, processorEdge, checkGpuFirst:=True).MaxDimension
        End Function

        ''' <summary>Liest die Masse des Bildschirms fuer die Groesse der Vorschau; auf dem Anzeigefaden,
        ''' sobald das Fenster offen ist.</summary>
        Friend Shared Sub ReadScreenForPreviewSize()
            Dim ignored = PreviewMaxDimension
        End Sub

        ''' <summary>Die laengste Kante, die CreatePreviewWorkingBitmap aus einem Bild dieser Masse mit
        ''' dieser Kante macht. Zwei Kanten mit demselben Ergebnis ergeben dieselbe Vorschau.</summary>
        Private Shared Function EffectivePreviewEdge(fullWidth As Integer, fullHeight As Integer, maxDimension As Integer) As Integer
            Dim longest = Math.Max(fullWidth, fullHeight)
            If maxDimension <= 0 Then Return longest
            Return Math.Min(longest, Math.Max(256, maxDimension))
        End Function

        ''' <summary>Eine Vorschau mit dieser Kante ist eingesetzt: Kante merken, die Rahmen der
        ''' Zwischenspeicher anpassen und den Editor fuer die Meldungen der Karte eintragen.</summary>
        Private Sub NotePreviewSizeAdopted(edge As Integer, source As SKBitmap)
            _previewEdgeLimit = edge
            UpdatePreviewBudgetHint(source)
            RegisterForPreviewSizeChanges()
        End Sub

        ''' <summary>Ist die Vorschau groesser als auf dem Prozessorweg, wachsen die Rahmen der
        ''' Zwischenspeicher mit ihr (ImageProcessor.PreviewBudgetPixels); sonst bleiben sie wie
        ''' bisher.</summary>
        Private Sub UpdatePreviewBudgetHint(source As SKBitmap)
            Dim pixels = 0L
            If source IsNot Nothing AndAlso _workingImage.IsInitialized Then
                Dim fw = _workingImage.FullWidth, fh = _workingImage.FullHeight
                If EffectivePreviewEdge(fw, fh, _previewEdgeLimit) > EffectivePreviewEdge(fw, fh, PreviewMaxDimension) Then
                    pixels = CLng(source.Width) * source.Height
                End If
            End If
            ImageProcessor.PreviewBudgetPixels = pixels
        End Sub

        ''' <summary>Ohne Bild: keine Kante, Rahmen wie bisher. Aus ClearPreviewSource.</summary>
        Private Sub ForgetPreviewSize()
            _previewEdgeLimit = 0
            _previewSizeReconcileDeferred = False
            _previewSizeRetryTimer?.Stop()
            ImageProcessor.PreviewBudgetPixels = 0
        End Sub

        Private Sub RegisterForPreviewSizeChanges()
            If _previewSizeRegistered Then Return
            _previewSizeRegistered = True
            SyncLock _previewSizeEditors
                _previewSizeEditors.RemoveAll(Function(w)
                                                  Dim alive As EditorViewModel = Nothing
                                                  Return Not w.TryGetTarget(alive)
                                              End Function)
                _previewSizeEditors.Add(New WeakReference(Of EditorViewModel)(Me))
                If Not _previewSizeEventsHooked Then
                    _previewSizeEventsHooked = True
                    AddHandler GpuImageService.AvailabilityChanged, AddressOf OnCardStateChanged
                    AddHandler ImageProcessor.GpuCheckChanged, AddressOf OnCardStateChanged
                    AddHandler LocalizationService.LanguageChanged, AddressOf OnLanguageChangedRefreshGpuIndicator
                End If
            End SyncLock
            ' Was sich vor der Anmeldung geaendert hat, meldet niemand nach.
            RefreshGpuIndicator()
        End Sub

        ''' <summary>Die angemeldeten Editoren, die es noch gibt.</summary>
        Private Shared Function RegisteredPreviewSizeEditors() As List(Of EditorViewModel)
            Dim editors As New List(Of EditorViewModel)()
            SyncLock _previewSizeEditors
                For i = _previewSizeEditors.Count - 1 To 0 Step -1
                    Dim editor As EditorViewModel = Nothing
                    If _previewSizeEditors(i).TryGetTarget(editor) Then
                        editors.Add(editor)
                    Else
                        _previewSizeEditors.RemoveAt(i)
                    End If
                Next
            End SyncLock
            Return editors
        End Function

        ''' <summary>Schalter, Zustand oder Selbstpruefung der Karte haben sich geaendert; kommt auf
        ''' einem beliebigen Faden. Jeder Editor prueft auf dem Anzeigefaden seine Vorschau und zeigt den
        ''' Stand in der Fusszeile (EditorViewModelGpuIndicator.vb).</summary>
        Private Shared Sub OnCardStateChanged(sender As Object, e As EventArgs)
            For Each editor In RegisteredPreviewSizeEditors()
                Dim target = editor
                Dispatcher.UIThread.Post(Sub()
                                             target.RefreshGpuIndicator()
                                             target.RequestPreviewSizeReconcile()
                                         End Sub)
            Next
        End Sub

        ''' <summary>Prueft, ob die Vorschau des offenen Bildes die Groesse hat, die der Weg der Kette
        ''' jetzt verlangt, und tauscht sie sonst aus. Anzeigefaden.</summary>
        Private Sub RequestPreviewSizeReconcile()
            If _previewSizeReconcileRunning Then
                _previewSizeReconcileAgain = True
                Return
            End If
            Dim ignored = ReconcilePreviewSizeAsync()
        End Sub

        Private Async Function ReconcilePreviewSizeAsync() As Task
            _previewSizeReconcileRunning = True
            Try
                Do
                    _previewSizeReconcileAgain = False
                    Await ReconcilePreviewSizeOnceAsync()
                Loop While _previewSizeReconcileAgain
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.PreviewSize", ex)
            Finally
                _previewSizeReconcileRunning = False
            End Try
        End Function

        Private Async Function ReconcilePreviewSizeOnceAsync() As Task
            _previewSizeReconcileDeferred = False
            ' Ohne Arbeitsbild oder waehrend ein Decode laeuft: das Einsetzen prueft danach selbst.
            If Not _workingImage.IsInitialized OrElse _workingImagePending OrElse _asyncSourceSwapToken <> 0 Then Return
            Dim current As SKBitmap
            SyncLock _previewSync
                current = _previewSource
            End SyncLock
            If current Is Nothing Then Return
            Dim stamp = _workingImage.InitStamp
            Dim fw = _workingImage.FullWidth, fh = _workingImage.FullHeight
            Dim processorEdge = PreviewMaxDimension
            ' Im Hintergrund: die erste Frage nach dem Speicher der Karte legt eine Vulkan-Instanz an.
            Dim choice = Await Task.Run(Function() ResolvePreviewSize(fw, fh, processorEdge, checkGpuFirst:=False))
            If stamp <> _workingImage.InitStamp Then Return
            Dim oldEdge = CurrentPreviewMaxDimension
            If EffectivePreviewEdge(fw, fh, choice.MaxDimension) = EffectivePreviewEdge(fw, fh, oldEdge) Then Return
            If PreviewSizeSwapMustWait() Then
                _previewSizeReconcileDeferred = True
                StartPreviewSizeRetryTimer()
                Return
            End If
            Dim built = Await Task.Run(Function() _workingImage.RebuildPreview(choice.MaxDimension, stamp))
            If built Is Nothing Then Return
            If stamp <> _workingImage.InitStamp Then
                ' Inzwischen ein anderes Bild: die neue Vorschau gehoert niemandem mehr.
                SyncLock _previewSync
                    _stalePreviewSources.Add(built)
                End SyncLock
                TryDisposeStalePreviewSources()
                Return
            End If
            SwapPreviewSourceSize(built, choice, oldEdge)
        End Function

        ''' <summary>Haelt die Hand gerade etwas, das an der Vorschau haengt? Dann wartet der Wechsel.</summary>
        Private Function PreviewSizeSwapMustWait() As Boolean
            Return _sliderDragActive OrElse _retouchStrokeActive OrElse _annotationPlacementEditActive OrElse
                   HasRetouchLivePatch OrElse _rawExposureRebuildRunning
        End Function

        Private Sub StartPreviewSizeRetryTimer()
            If _previewSizeRetryTimer Is Nothing Then
                _previewSizeRetryTimer = New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(PreviewSizeRetryMs)}
                AddHandler _previewSizeRetryTimer.Tick, Sub()
                                                            _previewSizeRetryTimer.Stop()
                                                            If _previewSizeReconcileDeferred Then RequestPreviewSizeReconcile()
                                                        End Sub
            End If
            _previewSizeRetryTimer.Stop()
            _previewSizeRetryTimer.Start()
        End Sub

        ''' <summary>Die Vorschau in neuer Groesse einsetzen: wie beim Einsetzen eines Arbeitsbilds
        ''' (AdoptPreparedWorkingImage), nur ohne neues Anzeigebild, denn das volle Bild bleibt
        ''' dasselbe. Die alte Szene bleibt stehen, bis die neue gerechnet ist; ein Zoom-Detail
        ''' bleibt gueltig, es rechnet aus dem vollen Bild.</summary>
        Private Sub SwapPreviewSourceSize(built As SKBitmap, choice As PreviewSizePolicy.PreviewSizeChoice, oldEdge As Integer)
            Dim oldSource As SKBitmap = Nothing
            SyncLock _previewSync
                oldSource = _previewSource
                _previewSource = built
                If oldSource IsNot Nothing Then _stalePreviewSources.Add(oldSource)
            End SyncLock
            ' Die Masse der alten Vorschau fuer das Protokoll jetzt lesen: sie wird unten freigegeben.
            Dim oldWidth = If(oldSource Is Nothing, 0, oldSource.Width)
            Dim oldHeight = If(oldSource Is Nothing, 0, oldSource.Height)
            oldSource = Nothing
            NotePreviewSizeAdopted(choice.MaxDimension, built)
            ' Dirty-Rechtecke zaehlen in Punkten der alten Vorschau; der volle Render unten deckt alles.
            _annotationDirtyRect = SKRectI.Empty
            _sceneRegionPendingRect = SKRectI.Empty
            ' Die Vorher-Seite und die ungebackene Quelle haben die Masse der alten Vorschau.
            ReleaseComparisonOriginalSource()
            PerformanceTraceService.Measure("Editor: Basis-Cache leeren", Sub() ImageProcessor.ClearBaseCache())
            TryDisposeStalePreviewSources()
            DiagnosticLogService.LogAlways("Editor.PreviewSize", String.Format(CultureInfo.InvariantCulture,
                "Vorschau {0}x{1} -> {2}x{3} ({4}); Kante {5} -> {6}",
                oldWidth, oldHeight, built.Width, built.Height, choice.Kind, oldEdge, choice.MaxDimension))
            ScheduleToolPreviewUpdate()
        End Sub

        ''' <summary>Aus BeginSliderPreviewDrag: zeichnet die Karte des Fensters den Zug und rechnet die
        ''' Kette auf der Karte, laeuft der Zug auf der Vorschau selbst. True, wenn das gilt.</summary>
        Private Function BeginSliderDragOnDisplay() As Boolean
            If Not _gpuDragDisplayActive OrElse Not PreviewSizePolicy.ChainOnCard() Then
                _sliderDragOnDisplay = False
                Return False
            End If
            _sliderDragOnDisplay = True
            _sliderDragReducible = False
            _sliderDragRefined = False
            _sliderRefineTimer?.Stop()
            _sliderPreviewDragActive = False
            _sliderPreviewRequestedMaxDimension = 0
            Return True
        End Function

        ''' <summary>Aus StopGpuDragDisplay: die Karte des Fensters zeichnet den Zug nicht mehr. Lief er
        ''' auf der Vorschau selbst, rechnet er ab jetzt wieder auf der kleinen Quelle, wie jeder Zug
        ''' ohne Anzeige.</summary>
        Private Sub ContinueSliderDragReduced()
            If Not _sliderDragOnDisplay Then Return
            _sliderDragOnDisplay = False
            If Not _sliderDragActive Then Return
            _sliderDragReducible = True
            _sliderDragRefined = False
            _sliderPreviewDragActive = True
            _sliderPreviewRequestedMaxDimension = SliderPreviewMaxDimension
            EnsureSliderPreviewSource()
        End Sub

    End Class

End Namespace
