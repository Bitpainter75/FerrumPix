Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports FerrumPix.Services
Imports ReactiveUI
Imports SkiaSharp

Namespace ViewModels

    ''' <summary>VERSCHIEBEN MIT LAUFENDER AUSWAHL: der Inhalt wird zur Ebene und wandert.
    '''
    ''' Im Untermodus Verschieben des Auswahl-Werkzeugs meint ein Zug INNERHALB einer freien
    ''' Pixelauswahl ihren INHALT, nicht ihre Laufameisen. Beim ersten Zug über die Gestenschwelle
    ''' wird der Inhalt herausgehoben: dieselbe Rechnung wie beim Ausschneiden mit STRG+X
    ''' (<see cref="PrepareSelectionCrop"/>, Bildpunkte aus <see cref="SelectionPixelSourceAnnotation"/>),
    ''' das Ergebnis wird eine neue Bild-Ebene an genau der Stelle, und an der alten Stelle bleibt ein
    ''' Loch. Mit ALT beim Ansetzen bleibt das Original stehen, und es wandert eine Kopie.
    '''
    ''' Das Loch ist immer durchsichtig, im Basisbild wie im Bild einer Ebene, genau wie beim
    ''' Ausschneiden mit STRG+X (derselbe Weg, <see cref="EraseSelectionCore"/>). Die
    ''' Hintergrundfarbe des Radiergummis füllt es nicht.
    '''
    ''' Die Auswahl wandert mit dem Inhalt und bleibt danach stehen. Ein weiterer Zug in ihr
    ''' verschiebt dieselbe Ebene weiter, solange Auswahl und Ebene noch so zueinander liegen wie beim
    ''' Herausheben (<see cref="LiftedLayerForNextMove"/>); sonst würde jeder Zug eine neue Ebene aus
    ''' der vorigen heben.
    '''
    ''' Wird die herausgehobene Ebene danach am Rahmen oder über die Zahlenfelder verschoben,
    ''' skaliert, gedreht oder gespiegelt, FOLGT ihr die Auswahl: dieselbe Abbildung, auf die Form beim
    ''' Herausheben angewandt (<see cref="ApplyLiftedSelectionFollow"/>).
    '''
    ''' JE ZUG EIN SCHRITT. Herausheben und Verschieben bilden zusammen einen Schritt; ein Rückgängig
    ''' nimmt die Ebene weg, füllt das Loch wieder auf (der Pixel-Patch des Arbeitsbilds bzw. der
    ''' vorige Pfad der Ebene hängt an demselben Schritt) und setzt die Auswahl an ihre alte Stelle.
    '''
    ''' Gerechnet wird der Ausschnitt im Hintergrund, wie beim Kopieren. Bis er da ist, wandern nur
    ''' die Laufameisen; die Ebene erscheint dann an der Stelle, an der die Auswahl gerade steht. Ein
    ''' Loslassen davor beendet den Zug erst, wenn die Ebene angekommen ist.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Ein laufender Zug am Inhalt der Auswahl.</summary>
        Private NotInheritable Class SelectionContentMove
            Public Entry As UndoEntry
            ''' <summary>True: dieser Zug hebt den Inhalt erst heraus. False: er verschiebt eine
            ''' schon herausgehobene Ebene weiter.</summary>
            Public Lifts As Boolean
            ''' <summary>True: das Original bleibt stehen, es gibt kein Loch.</summary>
            Public Copies As Boolean
            Public StartSelectionX As Double
            Public StartSelectionY As Double
            ''' <summary>Leer, solange der Ausschnitt noch gerechnet wird.</summary>
            Public LayerId As String = ""
            Public LayerStartX As Double
            Public LayerStartY As Double
            ''' <summary>Der Versatz seit Zugbeginn, in ganzen Bildpunkten der Anzeige.</summary>
            Public OffsetX As Integer
            Public OffsetY As Integer
            Public Released As Boolean
        End Class

        Private _contentMove As SelectionContentMove = Nothing
        ''' <summary>Die zuletzt herausgehobene Ebene und jede Lage, in der Auswahl und Ebene seither
        ''' zusammengehört haben (<see cref="CurrentLiftRelation"/>): nach dem Herausheben, nach jedem
        ''' weiteren Zug und nach jedem Mitwandern der Auswahl. Eine MENGE, weil Rückgängig und
        ''' Wiederherstellen jeden dieser Stände zurückholen können; nach einer Größenänderung
        ''' liegen Auswahl und Ebene anders zueinander als vorher, und beide Stände gelten.</summary>
        Private _liftedLayerId As String = ""
        Private ReadOnly _liftedRelations As New HashSet(Of String)(StringComparer.Ordinal)

        ''' <summary>Lage einer Ebene in Bildpunkten der Anzeige: das ungedrehte Rechteck, die
        ''' Drehung um seine Mitte in Grad (wie die Ansicht sie zeigt) und die Spiegelung um die
        ''' Mitte nach der Drehung, wie der Renderer zeichnet.</summary>
        Friend Structure LiftedLayerFrame
            Public Left As Double
            Public Top As Double
            Public Width As Double
            Public Height As Double
            Public Rotation As Double
            Public FlipH As Boolean
            Public FlipV As Boolean
        End Structure

        ''' <summary>Die Auswahl, wie sie beim Herausheben auf der Ebene lag, und die Lage der Ebene
        ''' dazu. Jedes Mitwandern rechnet von HIER aus, nicht vom vorigen Stand: sonst würde die
        ''' Form bei jedem Zug neu abgetastet und verlöre mit jedem Schritt an Schärfe (verkleinern
        ''' und wieder vergrößern ergäbe eine verwaschene Kante).</summary>
        Private NotInheritable Class LiftedSelectionAnchor
            Implements IDisposable

            Public LayerId As String = ""
            Public Frame As LiftedLayerFrame
            ''' <summary>Alpha8 in der Größe von <see cref="Rect"/>, Nothing bei einem Rechteck.</summary>
            Public Mask As SKBitmap
            Public Rect As SKRectI
            Public ShapeMode As String = "Rectangle"
            Public Feather As Double
            Public SoftBaked As Boolean
            ''' <summary>Kennt die Maske nur 0 und 255? Dann bleibt sie auch nach dem Abtasten hart.</summary>
            Public Binary As Boolean

            Public Sub Dispose() Implements IDisposable.Dispose
                Mask?.Dispose()
                Mask = Nothing
            End Sub
        End Class

        Private _liftAnchor As LiftedSelectionAnchor = Nothing
        ''' <summary>Gesetzt zwischen Beginn und Ende eines Rahmenzugs, dem die Auswahl folgt: die
        ''' Lage der Ebene beim Beginn.</summary>
        Private _liftFollowDragStart As LiftedLayerFrame? = Nothing

        ''' <summary>Darf ein Zug in der Auswahl ihren Inhalt bewegen? Nur bei einer freien
        ''' Pixelauswahl (Laufameisen), wie beim Ausschneiden. Eine Maske, eine geöffnete Ebenenmaske
        ''' und eine Auswahl- oder Maskenebene verschieben weiter sich selbst
        ''' (<see cref="BeginSelectionMoveTransaction"/>, <see cref="TryBeginMaskMove"/>): dort ist
        ''' die Form das Ding, mit dem gearbeitet wird, und Bildpunkte werden keine kopiert.</summary>
        Public ReadOnly Property CanMoveSelectionContent As Boolean
            Get
                Return HasPixelSelectionScope AndAlso CanUsePixelTools AndAlso
                       Not String.IsNullOrWhiteSpace(_currentImagePath)
            End Get
        End Property

        ''' <summary>Läuft gerade ein Zug am Inhalt, auch einer, dessen Ebene noch gerechnet wird?</summary>
        Public ReadOnly Property IsSelectionContentMoving As Boolean
            Get
                Return _contentMove IsNot Nothing
            End Get
        End Property

        ''' <summary>Beginnt den Zug. <paramref name="copies"/>: ALT beim Ansetzen, das Original
        ''' bleibt stehen. False heißt: es gibt nichts zu bewegen, oder ein voriger Zug wartet noch auf
        ''' seine Ebene.</summary>
        Public Function BeginSelectionContentMove(copies As Boolean) As Boolean
            If _contentMove IsNot Nothing OrElse Not CanMoveSelectionContent Then Return False
            Dim move = New SelectionContentMove With {
                .StartSelectionX = _selectionXPercent,
                .StartSelectionY = _selectionYPercent
            }

            Dim lifted = If(copies, Nothing, LiftedLayerForNextMove())
            If lifted IsNot Nothing Then
                move.Entry = PrepareUndo(LocalizationService.T("Ausschnitt verschoben"))
                move.LayerId = lifted.Id
                move.LayerStartX = AnnotationXPercent
                move.LayerStartY = AnnotationYPercent
                _contentMove = move
                Return True
            End If

            Dim entry = PrepareUndo(If(copies, LocalizationService.T("Ausschnitt kopiert und verschoben"),
                                       LocalizationService.T("Ausschnitt verschoben")))
            ' Festgehalten wird VOR dem Löschen: der Auftrag nimmt seine eigene Kopie des
            ' Arbeitsbilds mit, das Loch trifft sie nicht (wie bei STRG+X). Kommt der Inhalt aus
            ' einer skalierten oder gedrehten Bildebene, wird in IHREM Raster geschnitten.
            Dim layerCut = PrepareLayerContentCut()
            Dim job As SelectionCropJob = Nothing
            If layerCut Is Nothing Then
                job = PrepareSelectionCrop()
                If job Is Nothing Then Return False
            End If
            move.Entry = entry
            move.Lifts = True
            move.Copies = copies
            _contentMove = move
            CommitPreparedUndo(entry)
            _historyStepNamed = True
            ' Der Schnitt reiht sich VOR dem Loch in die Warteschlange der Ebene: beide lesen
            ' denselben Stand, und das Loch schreibt eine neue Datei, statt ihn zu ändern.
            Dim cutTask = If(layerCut Is Nothing, Nothing, EnqueueLayerContentCut(layerCut))
            If Not copies Then EraseSelectionCore(entry)
            _hasChanges = True
            RaiseResetButtonStateChanged()
            ' Bis die Ebene da ist, wartet der Verlauf: ein Rückgängig dazwischen nähme den Schritt
            ' ohne Ebene zurück, das Ergebnis verfiele, und Wiederherstellen brächte das Loch ohne
            ' den Inhalt zurück.
            ChangePendingHistoryBoundEdits(1)
            Dim ignored = FinishSelectionContentLiftAsync(job, layerCut, cutTask, move, _currentImagePath)
            Return True
        End Function

        ''' <summary>Rechnet den Ausschnitt im Hintergrund und setzt ihn als Ebene dorthin, wo die
        ''' Auswahl inzwischen steht. Ist der Schritt inzwischen zurückgenommen oder das Bild
        ''' gewechselt, gehört das Ergebnis nirgendwohin. Gibt den Verlauf in jedem Fall wieder
        ''' frei (<see cref="ChangePendingHistoryBoundEdits"/>).
        '''
        ''' Scheitert der Ausschnitt, wird der ganze Schritt zurückgenommen: das Loch allein wäre ein
        ''' Verlust, den niemand bestellt hat.</summary>
        Private Async Function FinishSelectionContentLiftAsync(job As SelectionCropJob, layerCut As LayerContentCut,
                                                               cutTask As Task(Of Boolean), move As SelectionContentMove,
                                                               document As String) As Task
            Dim failed As Boolean
            Try
                failed = Not Await PlaceLiftedSelectionContentAsync(job, layerCut, cutTask, move, document)
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.SelectionContentMove", ex)
                If Object.ReferenceEquals(_contentMove, move) Then _contentMove = Nothing
                failed = True
            End Try
            If Not failed Then
                ChangePendingHistoryBoundEdits(-1)
                Return
            End If

            ' Erst die Rücknahme anmelden, dann den Verlauf freigeben: ein wartendes Speichern sähe
            ' sonst dazwischen einen fertigen Stand mit Loch.
            _pendingLiftRollbacks += 1
            _failedLiftCount += 1
            ChangePendingHistoryBoundEdits(-1)
            Try
                ' Das Loch selbst kann noch in Arbeit sein; erst danach lässt es sich zurücknehmen.
                While HistoryWaitsForPendingWork() AndAlso String.Equals(document, _currentImagePath, StringComparison.Ordinal)
                    Await Task.Delay(10)
                End While
                RollBackFailedLift(move, document)
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.SelectionContentMove", ex)
                _unfilledLiftEntry = move.Entry
            Finally
                _pendingLiftRollbacks = Math.Max(0, _pendingLiftRollbacks - 1)
            End Try
        End Function

        ''' <summary>Wie viele gescheiterte Züge gerade noch zurückgenommen werden. Das Speichern
        ''' wartet darauf (<see cref="WaitForDocumentWorkAsync"/>).</summary>
        Private _pendingLiftRollbacks As Integer = 0
        Private _failedLiftCount As Integer = 0
        ''' <summary>Der Schritt eines gescheiterten Zuges, dessen Loch stehen blieb, weil schon
        ''' andere Schritte darüber lagen. Rückgängig holt den Inhalt weiter zurück.</summary>
        Private _unfilledLiftEntry As UndoEntry = Nothing

        ''' <summary>Nimmt den Schritt eines gescheiterten Zuges zurück und streicht ihn auch aus dem
        ''' Wiederholen: dort brächte er das Loch ohne den Inhalt zurück.</summary>
        Private Sub RollBackFailedLift(move As SelectionContentMove, document As String)
            If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then Return
            ' Ein offener Reglerzug wird sonst erst in UndoAction zum Schritt und läge dann obenauf.
            EndSliderUndoGesture()
            If _undoStack.Count > 0 AndAlso Object.ReferenceEquals(_undoStack.Peek(), move.Entry) Then
                UndoAction()
                If Not _undoStack.Contains(move.Entry) Then
                    ClearRedoStack()
                    RebuildHistorySteps()
                    Me.RaisePropertyChanged(NameOf(CanRedo))
                End If
            End If
            If Not move.Copies AndAlso _undoStack.Contains(move.Entry) Then _unfilledLiftEntry = move.Entry
            StatusText = LocalizationService.T("Auswahl kopieren fehlgeschlagen")
        End Sub

        ''' <summary>Genau einer der beiden Wege ist gesetzt: <paramref name="job"/> rechnet den
        ''' Ausschnitt aus dem fertigen Bild, <paramref name="layerCut"/> schneidet im Raster einer
        ''' Bildebene (<see cref="PrepareLayerContentCut"/>). False heißt: der Ausschnitt ist
        ''' gescheitert; ein inzwischen verfallener Zug zählt nicht als Fehler.</summary>
        Private Async Function PlaceLiftedSelectionContentAsync(job As SelectionCropJob, layerCut As LayerContentCut,
                                                                cutTask As Task(Of Boolean), move As SelectionContentMove,
                                                                document As String) As Task(Of Boolean)
            Dim placement = If(job Is Nothing, SKRectI.Empty, job.Placement)
            Dim targetPath = If(layerCut Is Nothing, job.TargetPath, layerCut.TargetPath)
            StatusText = LocalizationService.T("Auswahl wird kopiert...")
            Dim ok As Boolean
            If cutTask IsNot Nothing Then
                ok = Await cutTask
            Else
                ok = Await Task.Run(Function() RenderSelectionCrop(job))
            End If
            If Not Object.ReferenceEquals(_contentMove, move) OrElse
               Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) OrElse
               Not _undoStack.Contains(move.Entry) Then
                If Object.ReferenceEquals(_contentMove, move) Then _contentMove = Nothing
                Return True
            End If
            If Not ok Then
                _contentMove = Nothing
                Return False
            End If

            Dim p = PixelRectToPercent(placement)
            ' Das Anlegen setzt Objektpuffer, und jeder Setzer sicherte sonst einen eigenen
            ' Schritt: der Zug ist aber schon EIN Schritt, er liegt seit dem Herausheben oben.
            Dim suppressedBefore = _suppressUndoCapture
            _suppressUndoCapture = True
            Try
                AddSelectionImageAnnotationAt(targetPath, p.X, p.Y, p.W, p.H, liftsSelection:=True,
                                              storedPlacement:=layerCut?.Placement)
            Finally
                _suppressUndoCapture = suppressedBefore
            End Try
            Dim layer = _annotations(_annotations.Count - 1)
            move.LayerId = layer.Id
            move.LayerStartX = AnnotationXPercent
            move.LayerStartY = AnnotationYPercent
            ApplyContentMoveOffsetToLayer(move)
            StatusText = move.Entry.Label
            If move.Released Then FinishSelectionContentMove(move)
            Return True
        End Function

        ''' <summary>Ein Herausheben aus dem eigenen Raster einer Bildebene: welche Datei, welcher
        ''' Ausschnitt des Rasters, die Deckung der Auswahl darin und die Lage der neuen Ebene.</summary>
        Private NotInheritable Class LayerContentCut
            Public SourcePath As String = ""
            Public TargetPath As String = ""
            ''' <summary>Ausschnitt in Punkten des Rasters der Quellebene.</summary>
            Public Region As SKRectI
            ''' <summary>Alpha8 in der Größe von <see cref="Region"/>; gehört dem Schnitt.</summary>
            Public Coverage As SKBitmap
            ''' <summary>Lage der neuen Ebene im Quellraum: der Ausschnitt mit derselben Skalierung,
            ''' Drehung und Spiegelung wie die Quellebene.</summary>
            Public Placement As AnnotationPlacement
        End Class

        ''' <summary>DER INHALT EINER SKALIERTEN ODER GEDREHTEN EBENE BEHÄLT SEINE BILDPUNKTE.
        '''
        ''' BEFUND: das Herausheben rechnete den Ausschnitt immer aus dem fertigen Bild
        ''' (<see cref="PrepareSelectionCrop"/>), also aus der Ebene in ihrer jetzigen Lage. War die
        ''' Ebene verkleinert, trug die neue Ebene nur noch so viele Punkte, wie sie gerade zeigte, und
        ''' wurde beim Vergrößern unscharf; die alte Ebene verlor zugleich ihren Inhalt ans Loch. So
        ''' geht es etwa, wenn nach dem Verkleinern eine neue Auswahl über die Ebene gelegt und darin
        ''' gezogen wird, oder bei einer Kopie mit ALT.
        '''
        ''' Hier wird stattdessen im Raster der Ebene geschnitten, mit derselben Deckung, mit der das
        ''' Loch gestanzt wird (<see cref="TryEraseSelectionFromImageAnnotation"/>): die Punkte bleiben
        ''' unverändert, und die neue Ebene bekommt dieselbe Skalierung, Drehung und Spiegelung wie die
        ''' alte (<see cref="ComputeTrimmedPlacement"/>, wie beim Trimmen). Gerendert wird jede
        ''' Lage weiter aus dieser Datei.
        '''
        ''' Nothing heißt: der bisherige Weg. So bei einer Ebene, deren Bild nicht allein ihre Punkte
        ''' sind (eigene Anpassungen, Ebenenmaske, Verzerrung, Kontur, Schatten oder Schein,
        ''' Korrekturebenen im Objektstapel); der Ausschnitt aus dem fertigen Bild nimmt das mit, ein
        ''' Schnitt im Raster nicht. Und bei einer Ebene, die Punkt für Punkt auf dem Bild liegt: dort
        ''' sind beide Wege gleich, und es bleibt beim bisherigen.</summary>
        Private Function PrepareLayerContentCut() As LayerContentCut
            Dim target = SelectionPixelSourceAnnotation()
            If target Is Nothing Then Return Nothing
            Select Case NormalizeAnnotationKind(target.Kind)
                Case "Image", "SelectionImage"
                Case Else
                    Return Nothing
            End Select
            If Not String.IsNullOrEmpty(target.MaskId) Then Return Nothing
            If target.Adjustments IsNot Nothing AndAlso Not target.AdjustmentsHidden AndAlso
               target.Adjustments.HasPixelAdjustments() Then Return Nothing
            If (target.Warp IsNot Nothing AndAlso Not target.Warp.IsEmpty) OrElse
               (target.OwnWarp IsNot Nothing AndAlso Not target.OwnWarp.IsEmpty) Then Return Nothing
            If target.StrokeWidth > 0 OrElse target.ShadowEnabled OrElse target.GlowEnabled Then Return Nothing
            If _maskedAdjustmentLayers.Any(Function(l) l IsNot Nothing AndAlso
                                                       Not String.IsNullOrEmpty(l.StackAboveAnnotationId)) Then Return Nothing

            Dim sourcePath = ""
            If Not BeginObjectImageEdit(target, sourcePath) Then Return Nothing
            Dim width = _objectPaintSize.Width
            Dim height = _objectPaintSize.Height
            Dim placement = BuildAnnotationImagePlacement(target, width, height)
            If placement Is Nothing OrElse IsWholePixelPlacement(placement) Then Return Nothing

            Dim region = New SKRectI(0, 0, width, height)
            Dim anyCoverage = False
            Dim coverage = BuildSelectionCoverage(region,
                                                  Function(px, py) CType(placement.ImageToDisplay(px, py), SKPoint?),
                                                  Function(dx, dy) CType(placement.DisplayToImage(dx, dy), SKPoint?),
                                                  anyCoverage)
            If coverage Is Nothing OrElse Not anyCoverage OrElse region.Width <= 0 OrElse region.Height <= 0 OrElse
               coverage.Width <> region.Width OrElse coverage.Height <> region.Height Then
                coverage?.Dispose()
                Return Nothing
            End If

            Dim rect = ComputeTrimmedPlacement(target, width, height, region)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then
                coverage.Dispose()
                Return Nothing
            End If
            Return New LayerContentCut With {
                .SourcePath = sourcePath,
                .TargetPath = CreateSelectionAssetTempPath("selection"),
                .Region = region,
                .Coverage = coverage,
                .Placement = New AnnotationPlacement With {
                    .XPixels = rect.X, .YPixels = rect.Y, .WidthPixels = rect.Width, .HeightPixels = rect.Height,
                    .RotationDegrees = target.RotationDegrees,
                    .FlipHorizontal = target.FlipHorizontal, .FlipVertical = target.FlipVertical}
            }
        End Function

        ''' <summary>Liegt jeder Punkt des Rasters genau auf einem Bildpunkt der Anzeige (gleiche
        ''' Größe, ganzzahlige Lage, nicht gedreht, nicht gespiegelt)? Dieselbe Regel wie
        ''' ImageProcessor.ImageSamplingFor.</summary>
        Private Shared Function IsWholePixelPlacement(placement As AnnotationImagePlacement) As Boolean
            Const tolerance As Double = 0.001
            If Math.Abs(placement.RotationDegrees) > tolerance OrElse placement.FlipHorizontal OrElse placement.FlipVertical Then Return False
            If Math.Abs(placement.FitRect.Width - placement.ImageWidth) > tolerance OrElse
               Math.Abs(placement.FitRect.Height - placement.ImageHeight) > tolerance Then Return False
            Return Math.Abs(placement.FitRect.Left - Math.Round(placement.FitRect.Left)) <= tolerance AndAlso
                   Math.Abs(placement.FitRect.Top - Math.Round(placement.FitRect.Top)) <= tolerance
        End Function

        ''' <summary>Reiht den Schnitt in die Warteschlange der Ebene ein (<c>_objectPaintChain</c>):
        ''' ein noch laufender Pinselzug schreibt erst die Datei, aus der hier gelesen wird, und das
        ''' Loch kommt danach.</summary>
        Private Function EnqueueLayerContentCut(cut As LayerContentCut) As Task(Of Boolean)
            Dim work = _objectPaintChain.ContinueWith(Function(previous) RenderLayerContentCut(cut),
                                                      TaskScheduler.Default)
            _objectPaintChain = work
            Return work
        End Function

        ''' <summary>Der schwere Teil, im Hintergrund: Raster lesen, den Ausschnitt Punkt für Punkt
        ''' übernehmen, mit der Deckung der Auswahl malnehmen und schreiben. Verbraucht die Deckung.</summary>
        Private Shared Function RenderLayerContentCut(cut As LayerContentCut) As Boolean
            Try
                Using decoded = ObjectImageMemory.DecodeOrCopy(cut.SourcePath)
                    If decoded Is Nothing OrElse decoded.Width <= 0 OrElse decoded.Height <= 0 Then Return False
                    Dim region = cut.Region
                    If region.Left < 0 OrElse region.Top < 0 OrElse
                       region.Right > decoded.Width OrElse region.Bottom > decoded.Height Then Return False
                    Using result = New SKBitmap(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Premul)
                        Using canvas = New SKCanvas(result)
                            canvas.Clear(SKColors.Transparent)
                            ' Quelle verbatim, ohne Skalierung und ohne Mischen, wie beim Trimmen.
                            Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                                canvas.DrawBitmap(decoded, SKRect.Create(region.Left, region.Top, region.Width, region.Height),
                                                  SKRect.Create(0, 0, region.Width, region.Height), paint)
                            End Using
                            ' DstIn behält nur, was die Deckung abdeckt; ihre weiche Kante kommt mit.
                            Using paint = New SKPaint With {.BlendMode = SKBlendMode.DstIn}
                                canvas.DrawBitmap(cut.Coverage, 0, 0, paint)
                            End Using
                        End Using
                        Return WriteObjectPaintFile(result, cut.TargetPath)
                    End Using
                End Using
            Catch ex As Exception
                ' Etwa ein Dokumentwechsel mittendrin: der Zwischenordner ist dann schon weg.
                DiagnosticLogService.LogException("Editor.SelectionLayerCut", ex)
                Return False
            Finally
                cut.Coverage?.Dispose()
                cut.Coverage = Nothing
            End Try
        End Function

        ''' <summary>Stellt den Versatz seit Zugbeginn ein, in Prozent der Anzeige.
        ''' <paramref name="constrain"/>: SHIFT, nur waagerecht, senkrecht oder unter 45 Grad.
        ''' Gerechnet wird in ganzen Bildpunkten, damit die Ebene ihre Punkte ohne neues Abtasten
        ''' behält; die Auswahl bleibt im Bild wie beim Verschieben der Laufameisen, und die Ebene
        ''' folgt dem Versatz, den die Auswahl wirklich bekommen hat.</summary>
        Public Sub MoveSelectionContentTo(dxPercent As Double, dyPercent As Double, constrain As Boolean)
            Dim move = _contentMove
            If move Is Nothing OrElse move.Released Then Return
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return
            Dim dx = dxPercent / 100.0 * size.Width
            Dim dy = dyPercent / 100.0 * size.Height
            If constrain Then ConstrainToAxisOrDiagonal(dx, dy)
            Dim targetX = move.StartSelectionX + Math.Round(dx) * 100.0 / size.Width
            Dim targetY = move.StartSelectionY + Math.Round(dy) * 100.0 / size.Height
            MoveSelection(targetX - _selectionXPercent, targetY - _selectionYPercent)
            move.OffsetX = CInt(Math.Round((_selectionXPercent - move.StartSelectionX) / 100.0 * size.Width))
            move.OffsetY = CInt(Math.Round((_selectionYPercent - move.StartSelectionY) / 100.0 * size.Height))
            ApplyContentMoveOffsetToLayer(move)
        End Sub

        ''' <summary>Die Pfeiltasten: ein ganzer Zug um <paramref name="dxPixels"/>,
        ''' <paramref name="dyPixels"/> Bildpunkte, mit eigenem Schritt. Der erste hebt den Inhalt
        ''' heraus, die folgenden schieben dieselbe Ebene weiter.</summary>
        Public Function NudgeSelectionContent(dxPixels As Integer, dyPixels As Integer) As Boolean
            ' Wartet ein voriger Zug noch auf seine Ebene, wird die Taste geschluckt: sonst schoebe
            ' sie die Ebene darunter oder den Ausschnitt.
            If _contentMove IsNot Nothing Then Return True
            If Not BeginSelectionContentMove(copies:=False) Then Return False
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width > 0 AndAlso size.Height > 0 Then
                MoveSelectionContentTo(dxPixels * 100.0 / size.Width, dyPixels * 100.0 / size.Height, constrain:=False)
            End If
            EndSelectionContentMove()
            Return True
        End Function

        ''' <summary>Rastet einen Versatz auf waagerecht, senkrecht oder eine der Diagonalen ein, je
        ''' nachdem, welcher Richtung er am nächsten liegt. Die Diagonale nimmt das Mittel beider
        ''' Beträge, damit sie genau 45 Grad hat.</summary>
        Friend Shared Sub ConstrainToAxisOrDiagonal(ByRef dx As Double, ByRef dy As Double)
            Dim ax = Math.Abs(dx), ay = Math.Abs(dy)
            If ax = 0 AndAlso ay = 0 Then Return
            ' tan(22,5 Grad): darunter liegt die Richtung naeher an der Achse als an der Diagonale.
            Const axisLimit As Double = 0.41421356237309503
            If ay <= ax * axisLimit Then
                dy = 0
            ElseIf ax <= ay * axisLimit Then
                dx = 0
            Else
                Dim length = (ax + ay) / 2.0
                dx = Math.Sign(dx) * length
                dy = Math.Sign(dy) * length
            End If
        End Sub

        Private Sub ApplyContentMoveOffsetToLayer(move As SelectionContentMove)
            If move Is Nothing OrElse String.IsNullOrEmpty(move.LayerId) Then Return
            If _selectedAnnotationIndex < 0 OrElse _selectedAnnotationIndex >= _annotations.Count Then Return
            Dim selected = _annotations(_selectedAnnotationIndex)
            If selected Is Nothing OrElse selected.Id <> move.LayerId Then Return
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return
            ' Ueber dieselben Setzer wie jeder Zug an einer Ebene, aber ohne deren eigenen Schritt:
            ' der Zug hat seinen Schritt schon (move.Entry).
            Dim suppressedBefore = _suppressUndoCapture
            _suppressUndoCapture = True
            Try
                AnnotationXPercent = move.LayerStartX + move.OffsetX * 100.0 / size.Width
                AnnotationYPercent = move.LayerStartY + move.OffsetY * 100.0 / size.Height
            Finally
                _suppressUndoCapture = suppressedBefore
            End Try
        End Sub

        ''' <summary>Loslassen. Wartet der Zug noch auf seine Ebene, endet er, sobald sie da ist.</summary>
        Public Sub EndSelectionContentMove()
            Dim move = _contentMove
            If move Is Nothing Then Return
            move.Released = True
            If move.Lifts AndAlso String.IsNullOrEmpty(move.LayerId) Then Return
            FinishSelectionContentMove(move)
        End Sub

        ''' <summary>ESC oder verlorener Zeiger: Ebene und Auswahl gehen an den Anfang des Zuges
        ''' zurück. Ein schon herausgehobener Inhalt bleibt als Ebene an seiner alten Stelle stehen,
        ''' der Schritt dafür bleibt; Rückgängig nimmt ihn zurück.</summary>
        Public Sub CancelSelectionContentMove()
            Dim move = _contentMove
            If move Is Nothing Then Return
            If Not move.Released Then
                MoveSelection(move.StartSelectionX - _selectionXPercent, move.StartSelectionY - _selectionYPercent)
                move.OffsetX = 0
                move.OffsetY = 0
                ApplyContentMoveOffsetToLayer(move)
            End If
            EndSelectionContentMove()
        End Sub

        Private Sub FinishSelectionContentMove(move As SelectionContentMove)
            If Object.ReferenceEquals(_contentMove, move) Then _contentMove = Nothing
            If Not move.Lifts Then
                ' Ein Zug an einer schon herausgehobenen Ebene ist erst ein Schritt, wenn er etwas
                ' bewegt hat.
                If move.OffsetX = 0 AndAlso move.OffsetY = 0 Then Return
                CommitPreparedUndo(move.Entry)
                _historyStepNamed = True
                _hasChanges = True
                RaiseResetButtonStateChanged()
            End If
            If move.Lifts OrElse Not String.Equals(_liftedLayerId, move.LayerId, StringComparison.Ordinal) Then
                _liftedRelations.Clear()
                RecordLiftedSelectionAnchor(move.LayerId)
            End If
            _liftedLayerId = move.LayerId
            _liftedRelations.Add(CurrentLiftRelation())
            SchedulePreviewUpdate()
        End Sub

        ''' <summary>Hält die Auswahl und die Lage der Ebene fest, wie sie nach dem Herausheben
        ''' zusammenliegen: der Ausgangspunkt jedes späteren Mitwanderns.</summary>
        Private Sub RecordLiftedSelectionAnchor(layerId As String)
            _liftAnchor?.Dispose()
            _liftAnchor = Nothing
            Dim frame = CurrentLiftedLayerFrame()
            If Not frame.HasValue OrElse Not _hasActiveSelection Then Return
            Dim anchor = New LiftedSelectionAnchor With {
                .LayerId = layerId,
                .Frame = frame.Value,
                .ShapeMode = _selectionShapeMode,
                .Feather = _selectionFeather,
                .SoftBaked = _selectionMaskSoftBaked,
                .Binary = True
            }
            If _selectionMask IsNot Nothing Then
                anchor.Mask = ImageProcessor.CopyBitmap(_selectionMask)
                anchor.Rect = _selectionMaskRect
                anchor.Binary = IsBinaryMask(anchor.Mask)
            Else
                anchor.Rect = SelectionRectPixels()
            End If
            If anchor.Rect.Width <= 0 OrElse anchor.Rect.Height <= 0 Then
                anchor.Dispose()
                Return
            End If
            _liftAnchor = anchor
        End Sub

        ''' <summary>Kennt die Maske nur ganz und gar nicht gedeckte Punkte?</summary>
        Private Shared Function IsBinaryMask(mask As SKBitmap) As Boolean
            If mask Is Nothing Then Return True
            Dim span = mask.GetPixelSpan()
            For i = 0 To span.Length - 1
                Dim b = span(i)
                If b <> 0 AndAlso b <> 255 Then Return False
            Next
            Return True
        End Function

        ''' <summary>Die zuletzt herausgehobene Ebene, wenn der nächste Zug sie weiterschieben soll:
        ''' sie ist allein markiert, und die Auswahl liegt noch so zu ihr wie nach einem früheren Zug
        ''' oder Mitwandern. Nach einem Rückgängig oder Wiederherstellen stehen beide wieder in einem
        ''' dieser Stände, die Lage zueinander stimmt dann weiter. Jede andere Auswahl oder eine
        ''' andere Ebene hebt neu heraus.</summary>
        Private Function LiftedLayerForNextMove() As ImageAnnotation
            Dim selected = SelectedLiftedLayer()
            If selected Is Nothing Then Return Nothing
            If Not _liftedRelations.Contains(CurrentLiftRelation()) Then Return Nothing
            Return selected
        End Function

        ''' <summary>Die markierte Ebene, wenn sie allein markiert und die zuletzt herausgehobene ist.</summary>
        Private Function SelectedLiftedLayer() As ImageAnnotation
            If String.IsNullOrEmpty(_liftedLayerId) Then Return Nothing
            If _selectedAnnotationIndex < 0 OrElse _selectedAnnotationIndex >= _annotations.Count Then Return Nothing
            If HasMultiAnnotationSelection Then Return Nothing
            Dim selected = _annotations(_selectedAnnotationIndex)
            If selected Is Nothing OrElse selected.Id <> _liftedLayerId Then Return Nothing
            Return selected
        End Function

        ''' <summary>Folgt die Auswahl gerade der herausgehobenen Ebene? Dann blendet die Ansicht
        ''' während eines Rahmenzugs ihre Laufameisen aus: sie stehen noch in der alten Lage, der
        ''' Rahmen zeigt die neue, und umgerechnet wird erst beim Loslassen.</summary>
        Public ReadOnly Property IsLiftedSelectionTransforming As Boolean
            Get
                Return _liftFollowDragStart.HasValue
            End Get
        End Property

        ''' <summary>Ein Zug am RAHMEN der herausgehobenen Ebene beginnt (Griff, Drehgriff oder
        ''' Verschieben am Rahmen). Liegt die Auswahl noch auf ihr, folgt sie dem Zug: die Lage der
        ''' Ebene wird gemerkt, und beim Loslassen wird die Auswahl umgerechnet
        ''' (<see cref="FinishLiftedSelectionFollowForFrameEdit"/>). Läuft nach dem Schnappschuss des
        ''' Zuges, der Schritt trägt also die Auswahl von vorher.</summary>
        Private Sub ArmLiftedSelectionFollowForFrameEdit()
            _liftFollowDragStart = Nothing
            If _contentMove IsNot Nothing OrElse Not HasPixelSelectionScope Then Return
            If _liftAnchor Is Nothing OrElse LiftedLayerForNextMove() Is Nothing Then Return
            If Not String.Equals(_liftAnchor.LayerId, _liftedLayerId, StringComparison.Ordinal) Then Return
            _liftFollowDragStart = CurrentLiftedLayerFrame()
            If _liftFollowDragStart.HasValue Then Me.RaisePropertyChanged(NameOf(IsLiftedSelectionTransforming))
        End Sub

        ''' <summary>Loslassen nach einem Rahmenzug: hat sich die Ebene bewegt, folgt ihr die
        ''' Auswahl. Ein Zug, der die Ebene dort lässt, wo sie war, ändert an der Auswahl nichts.</summary>
        Private Sub FinishLiftedSelectionFollowForFrameEdit()
            Dim start = _liftFollowDragStart
            If Not start.HasValue Then Return
            _liftFollowDragStart = Nothing
            Try
                Dim now = CurrentLiftedLayerFrame()
                If now.HasValue AndAlso Not SameFrame(start.Value, now.Value) Then ApplyLiftedSelectionFollow()
            Finally
                Me.RaisePropertyChanged(NameOf(IsLiftedSelectionTransforming))
            End Try
        End Sub

        ''' <summary>Für <see cref="SyncSelectedAnnotation"/>, VOR dem Zurückschreiben: die Lage,
        ''' die die Ebene bisher hatte, wenn die Auswahl in ihr noch auf ihr liegt. Nothing, wenn
        ''' nichts zu folgen hat - auch während eines Rahmenzugs (dort folgt die Auswahl beim
        ''' Loslassen) und während eines Zugs am Inhalt (dort wandern beide ohnehin zusammen).</summary>
        Private Function LiftedSelectionFollowStart(layer As ImageAnnotation) As LiftedLayerFrame?
            If _annotationPlacementEditActive OrElse _contentMove IsNot Nothing Then Return Nothing
            If _liftAnchor Is Nothing OrElse Not HasPixelSelectionScope Then Return Nothing
            If layer Is Nothing OrElse SelectedLiftedLayer() IsNot layer Then Return Nothing
            If Not String.Equals(_liftAnchor.LayerId, layer.Id, StringComparison.Ordinal) Then Return Nothing
            Dim before = StoredLiftedLayerFrame(layer)
            If Not before.HasValue Then Return Nothing
            If Not _liftedRelations.Contains(CurrentLiftRelation(before.Value)) Then Return Nothing
            Return before
        End Function

        ''' <summary>Nach dem Zurückschreiben in <see cref="SyncSelectedAnnotation"/>: hat ein
        ''' Zahlenfeld (Lage, Größe, Drehung, Spiegelung) die Ebene bewegt, folgt ihr die Auswahl.
        ''' Ohne eigenen Schritt, der des Feldes liegt schon und trägt die Auswahl von vorher.</summary>
        Private Sub FollowLiftedSelectionAfterPanelEdit(before As LiftedLayerFrame)
            Dim now = CurrentLiftedLayerFrame()
            If Not now.HasValue OrElse SameFrame(before, now.Value) Then Return
            ApplyLiftedSelectionFollow()
        End Sub

        ''' <summary>Gleiche Lage in dem Raster, in dem die Lage zueinander verglichen wird.</summary>
        Private Shared Function SameFrame(a As LiftedLayerFrame, b As LiftedLayerFrame) As Boolean
            Return String.Equals(FrameKey(a), FrameKey(b), StringComparison.Ordinal) AndAlso
                   Math.Abs(a.Left - b.Left) < 0.001 AndAlso Math.Abs(a.Top - b.Top) < 0.001 AndAlso
                   Math.Abs(a.Width - b.Width) < 0.001 AndAlso Math.Abs(a.Height - b.Height) < 0.001
        End Function

        ''' <summary>DIE AUSWAHL FOLGT DER EBENE: die Form beim Herausheben (<see cref="_liftAnchor"/>)
        ''' wird mit derselben Abbildung umgerechnet, die die Ebene von ihrer Lage damals in ihre
        ''' jetzige bringt (<see cref="LiftedFrameMapping"/>), und als Auswahl eingesetzt.
        '''
        ''' Abgetastet wie die Ebene selbst: liegt jeder Punkt wieder auf einem ganzen Bildpunkt
        ''' (reine Verschiebung um ganze Punkte), wird kopiert, sonst mit Mitchell. Eine harte Maske
        ''' bleibt hart (Schwelle bei halber Deckung), eine weiche behält ihre Abstufung, und die
        ''' weiche Kante der Auswahl wächst und schrumpft mit dem Maßstab. Was danach außerhalb des
        ''' Bildes läge, fällt weg wie bei jeder Auswahl; liegt gar nichts mehr im Bild, wird die
        ''' Auswahl aufgehoben.
        '''
        ''' Ohne eigenen Schritt und bei stillem Aufzeichnen: der Schritt des Zuges oder Feldes trägt
        ''' den Stand davor, Rückgängig holt Ebene und Auswahl zusammen zurück.</summary>
        Private Sub ApplyLiftedSelectionFollow()
            Dim anchor = _liftAnchor
            If anchor Is Nothing Then Return
            Dim frame = CurrentLiftedLayerFrame()
            Dim size = GetAnnotationDisplayPixelSize()
            If Not frame.HasValue OrElse size.Width <= 0 OrElse size.Height <= 0 Then Return
            Dim mapping = LiftedFrameMapping(anchor.Frame, frame.Value)

            Dim suppressedBefore = _suppressUndoCapture
            _suppressUndoCapture = True
            Try
                InvalidateSelectionLayerLink()
                Dim axisAligned = Math.Abs(mapping.SkewX) < 0.000001 AndAlso Math.Abs(mapping.SkewY) < 0.000001
                If anchor.Mask Is Nothing AndAlso axisAligned Then
                    ' Ein Rechteck bleibt ohne Drehung ein Rechteck, ohne Maske.
                    Dim rect = MapRectAxisAligned(anchor.Rect, mapping, size.Width, size.Height)
                    If rect.Width <= 0 OrElse rect.Height <= 0 Then
                        ClearSelection(captureUndo:=False)
                        Return
                    End If
                    ClearSelectionMask()
                    SetSelectionBoundsFromPixels(rect)
                    SetSelectionShape("Rectangle", Nothing, Nothing)
                Else
                    Dim result = TransformSelectionMask(anchor.Mask, anchor.Rect, mapping, size.Width, size.Height,
                                                        keepBinary:=anchor.Binary)
                    If Not result.HasValue Then
                        ClearSelection(captureUndo:=False)
                        Return
                    End If
                    ClearSelectionMask()
                    SetSelectionBoundsFromPixels(result.Value.Rect)
                    ' Eine umgerechnete Form ist eine freie Maske: Rechteck, Ellipse oder Lassopunkte
                    ' beschreiben sie nicht mehr, die Laufameisen folgen ihren Rändern.
                    SetSelectionShape("MagicWand", Nothing, Nothing)
                    SetSelectionMaskData(result.Value.Mask, result.Value.Rect)
                    _selectionMaskSoftBaked = anchor.SoftBaked
                End If
                ' Die weiche Kante wächst und schrumpft mit dem Maßstab (geometrisches Mittel der
                ' beiden Achsen), wie die weiche Kante, die schon im Inhalt der Ebene steckt.
                If anchor.Feather > 0 Then
                    Dim scale = Math.Sqrt(Math.Abs(mapping.ScaleX * mapping.ScaleY - mapping.SkewX * mapping.SkewY))
                    Dim feather = Math.Max(0.0, Math.Min(200.0, anchor.Feather * scale))
                    If Math.Abs(feather - _selectionFeather) > 0.0001 Then
                        _selectionFeather = feather
                        Me.RaisePropertyChanged(NameOf(SelectionFeather))
                    End If
                End If
                _liftedRelations.Add(CurrentLiftRelation())
                SchedulePreviewUpdate()
            Finally
                _suppressUndoCapture = suppressedBefore
            End Try
        End Sub

        ''' <summary>Die Abbildung von einer Lage der Ebene in eine andere, in Bildpunkten der
        ''' Anzeige: ein Punkt des Inhalts landet in beiden Lagen an derselben Stelle der Ebene.
        ''' Zurück aus der ersten Lage (Mitte abziehen, Drehung zurück, Spiegelung, durch die Größe
        ''' teilen), hinein in die zweite (mit der Größe malnehmen, Spiegelung, Drehung, Mitte
        ''' dazu). Drehung im Uhrzeigersinn bei y nach unten, wie Ansicht und Renderer.</summary>
        Friend Shared Function LiftedFrameMapping(fromFrame As LiftedLayerFrame, toFrame As LiftedLayerFrame) As SKMatrix
            Dim w0 = Math.Max(0.000001, fromFrame.Width), h0 = Math.Max(0.000001, fromFrame.Height)
            Dim sx = toFrame.Width / w0 * If(fromFrame.FlipH, -1.0, 1.0) * If(toFrame.FlipH, -1.0, 1.0)
            Dim sy = toFrame.Height / h0 * If(fromFrame.FlipV, -1.0, 1.0) * If(toFrame.FlipV, -1.0, 1.0)
            Dim r0 = fromFrame.Rotation * Math.PI / 180.0
            Dim r1 = toFrame.Rotation * Math.PI / 180.0
            Dim c0 = Math.Cos(r0), s0 = Math.Sin(r0)
            Dim c1 = Math.Cos(r1), s1 = Math.Sin(r1)
            ' R(r1) * diag(sx, sy) * R(-r0), mit R(t) = [[cos, -sin], [sin, cos]].
            Dim m11 = c1 * sx * c0 + s1 * sy * s0
            Dim m12 = c1 * sx * s0 - s1 * sy * c0
            Dim m21 = s1 * sx * c0 - c1 * sy * s0
            Dim m22 = s1 * sx * s0 + c1 * sy * c0
            Dim cx0 = fromFrame.Left + fromFrame.Width / 2.0, cy0 = fromFrame.Top + fromFrame.Height / 2.0
            Dim cx1 = toFrame.Left + toFrame.Width / 2.0, cy1 = toFrame.Top + toFrame.Height / 2.0
            Dim tx = cx1 - (m11 * cx0 + m12 * cy0)
            Dim ty = cy1 - (m21 * cx0 + m22 * cy0)
            Return New SKMatrix(CSng(m11), CSng(m12), CSng(tx), CSng(m21), CSng(m22), CSng(ty), 0, 0, 1)
        End Function

        ''' <summary>Ein Rechteck unter einer Abbildung ohne Drehung: die Kanten auf ganze Bildpunkte
        ''' gerundet und auf das Bild beschnitten.</summary>
        Friend Shared Function MapRectAxisAligned(rect As SKRectI, mapping As SKMatrix,
                                                  imageWidth As Integer, imageHeight As Integer) As SKRectI
            Dim a = mapping.MapPoint(rect.Left, rect.Top)
            Dim b = mapping.MapPoint(rect.Right, rect.Bottom)
            Dim left = CInt(Math.Round(Math.Min(a.X, b.X)))
            Dim top = CInt(Math.Round(Math.Min(a.Y, b.Y)))
            Dim right = CInt(Math.Round(Math.Max(a.X, b.X)))
            Dim bottom = CInt(Math.Round(Math.Max(a.Y, b.Y)))
            ' Mindestens ein Bildpunkt, wie die Ebene selbst.
            If right <= left Then right = left + 1
            If bottom <= top Then bottom = top + 1
            left = Math.Max(0, left) : top = Math.Max(0, top)
            right = Math.Min(imageWidth, right) : bottom = Math.Min(imageHeight, bottom)
            If right <= left OrElse bottom <= top Then Return SKRectI.Empty
            Return New SKRectI(left, top, right, bottom)
        End Function

        ''' <summary>Bildet eine Auswahlmaske (Alpha8 in <paramref name="rect"/>, Nothing für ein
        ''' volles Rechteck) mit <paramref name="mapping"/> ab, im Raum der Anzeige. Das Ergebnis
        ''' liegt im umschließenden Rechteck des Bildes der Maske, beschnitten auf das Bild.
        '''
        ''' Abtastung wie bei einem Bildobjekt (ImageProcessor.ImageSamplingFor): eine reine
        ''' Verschiebung um ganze Bildpunkte kopiert, alles andere tastet mit Mitchell und
        ''' Kantenglättung ab. <paramref name="keepBinary"/>: danach wieder nur 0 und 255, Schwelle
        ''' bei halber Deckung, damit eine harte Auswahl hart bleibt und ihr Rand dort liegt, wo der
        ''' abgebildete Rand verläuft. Nothing, wenn im Bild nichts übrig bleibt.</summary>
        Friend Shared Function TransformSelectionMask(mask As SKBitmap, rect As SKRectI, mapping As SKMatrix,
                                                      imageWidth As Integer, imageHeight As Integer,
                                                      keepBinary As Boolean) As (Mask As SKBitmap, Rect As SKRectI)?
            If rect.Width <= 0 OrElse rect.Height <= 0 OrElse imageWidth <= 0 OrElse imageHeight <= 0 Then Return Nothing
            Dim minX = Double.MaxValue, minY = Double.MaxValue, maxX = Double.MinValue, maxY = Double.MinValue
            For Each corner In {New SKPoint(rect.Left, rect.Top), New SKPoint(rect.Right, rect.Top),
                                New SKPoint(rect.Right, rect.Bottom), New SKPoint(rect.Left, rect.Bottom)}
                Dim p = mapping.MapPoint(corner)
                minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
            Next
            ' Ein Hauch Spielraum gegen Rundungsrauschen: eine Kante bei 120,00001 soll nicht einen
            ' ganzen leeren Bildpunkt anhängen.
            Const slack As Double = 0.0001
            Dim left = Math.Max(0, CInt(Math.Floor(minX + slack)))
            Dim top = Math.Max(0, CInt(Math.Floor(minY + slack)))
            Dim right = Math.Min(imageWidth, CInt(Math.Ceiling(maxX - slack)))
            Dim bottom = Math.Min(imageHeight, CInt(Math.Ceiling(maxY - slack)))
            If right <= left OrElse bottom <= top Then Return Nothing
            Dim target = New SKRectI(left, top, right, bottom)

            Const tolerance As Double = 0.000001
            Dim integerShift = Math.Abs(mapping.ScaleX - 1.0F) < tolerance AndAlso Math.Abs(mapping.ScaleY - 1.0F) < tolerance AndAlso
                               Math.Abs(mapping.SkewX) < tolerance AndAlso Math.Abs(mapping.SkewY) < tolerance AndAlso
                               Math.Abs(mapping.TransX - Math.Round(mapping.TransX)) < 0.001 AndAlso
                               Math.Abs(mapping.TransY - Math.Round(mapping.TransY)) < 0.001
            Dim source = If(mask, CreateSolidMask(rect.Width, rect.Height))
            Dim result = New SKBitmap(target.Width, target.Height, SKColorType.Alpha8, SKAlphaType.Premul)
            Try
                Using canvas = New SKCanvas(result)
                    canvas.Clear(SKColors.Transparent)
                    If integerShift Then
                        canvas.Translate(CSng(Math.Round(mapping.TransX) - left), CSng(Math.Round(mapping.TransY) - top))
                        ImageProcessor.DrawBitmapShared(canvas, source, rect.Left, rect.Top)
                    Else
                        canvas.SetMatrix(New SKMatrix(mapping.ScaleX, mapping.SkewX, mapping.TransX - left,
                                                      mapping.SkewY, mapping.ScaleY, mapping.TransY - top, 0, 0, 1))
                        Using paint = New SKPaint With {.IsAntialias = True}
                            ImageProcessor.DrawBitmapSampled(canvas, source,
                                                             New SKRect(0, 0, rect.Width, rect.Height),
                                                             New SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom),
                                                             ImageProcessor.SamplingHigh, paint)
                        End Using
                    End If
                End Using
            Finally
                If mask Is Nothing Then source.Dispose()
            End Try

            Dim any = False
            Dim pixels = ReadMaskBytes(result)
            For i = 0 To pixels.Length - 1
                If keepBinary Then pixels(i) = If(pixels(i) >= 128, CByte(255), CByte(0))
                If pixels(i) <> 0 Then any = True
            Next
            If keepBinary Then Marshal.Copy(pixels, 0, result.GetPixels(), pixels.Length)
            If Not any Then
                result.Dispose()
                Return Nothing
            End If
            Return (result, target)
        End Function

        ''' <summary>Die Lage der markierten Ebene aus den Feldern des Editors, in Bildpunkten der
        ''' Anzeige. Nothing ohne Bild.</summary>
        Private Function CurrentLiftedLayerFrame() As LiftedLayerFrame?
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return Nothing
            Return New LiftedLayerFrame With {
                .Left = _annotationXPercent / 100.0 * size.Width,
                .Top = _annotationYPercent / 100.0 * size.Height,
                .Width = _annotationWidthPercent / 100.0 * size.Width,
                .Height = _annotationHeightPercent / 100.0 * size.Height,
                .Rotation = _annotationRotation,
                .FlipH = _annotationFlipH,
                .FlipV = _annotationFlipV
            }
        End Function

        ''' <summary>Dieselbe Lage, aber aus dem, was an der Ebene gespeichert ist - der Stand VOR
        ''' einer Änderung, die in den Feldern des Editors schon steht.</summary>
        Private Function StoredLiftedLayerFrame(layer As ImageAnnotation) As LiftedLayerFrame?
            Dim size = GetAnnotationDisplayPixelSize()
            If layer Is Nothing OrElse size.Width <= 0 OrElse size.Height <= 0 Then Return Nothing
            Dim r = StoredAnnotationRectToDisplayPercent(layer)
            Return New LiftedLayerFrame With {
                .Left = r.X / 100.0 * size.Width,
                .Top = r.Y / 100.0 * size.Height,
                .Width = r.Width / 100.0 * size.Width,
                .Height = r.Height / 100.0 * size.Height,
                .Rotation = StoredAnnotationRotationToDisplay(layer),
                .FlipH = layer.FlipHorizontal,
                .FlipV = layer.FlipVertical
            }
        End Function

        ''' <summary>Größe, Drehung und Spiegelung einer Lage in ganzen Bildpunkten bzw. Zehntelgrad.</summary>
        Private Shared Function FrameKey(frame As LiftedLayerFrame) As String
            Dim rotation = Math.Round(((frame.Rotation Mod 360.0) + 360.0) Mod 360.0, 1)
            If rotation >= 360.0 Then rotation = 0
            Return String.Join("|", CInt(Math.Round(frame.Width)).ToString(CultureInfo.InvariantCulture),
                               CInt(Math.Round(frame.Height)).ToString(CultureInfo.InvariantCulture),
                               rotation.ToString("0.0", CultureInfo.InvariantCulture),
                               If(frame.FlipH, "h", "-"), If(frame.FlipV, "v", "-"))
        End Function

        ''' <summary>Wie die Auswahl zur markierten Ebene liegt, in ganzen Bildpunkten der Anzeige:
        ''' Abstand der linken oberen Ecken, Größe der Auswahl und ihrer Maske, dazu Größe, Drehung
        ''' und Spiegelung der Ebene. Ohne Angabe die Lage aus den Feldern des Editors.</summary>
        Private Function CurrentLiftRelation(Optional frame As LiftedLayerFrame? = Nothing) As String
            If Not _hasActiveSelection Then Return ""
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return ""
            Dim layer = If(frame, CurrentLiftedLayerFrame())
            If Not layer.HasValue Then Return ""
            Dim selLeft = CInt(Math.Round(_selectionXPercent / 100.0 * size.Width))
            Dim selTop = CInt(Math.Round(_selectionYPercent / 100.0 * size.Height))
            Dim selWidth = CInt(Math.Round(_selectionWidthPercent / 100.0 * size.Width))
            Dim selHeight = CInt(Math.Round(_selectionHeightPercent / 100.0 * size.Height))
            Dim layerLeft = CInt(Math.Round(layer.Value.Left))
            Dim layerTop = CInt(Math.Round(layer.Value.Top))
            Dim maskSize = If(_selectionMask Is Nothing, "-", $"{_selectionMask.Width}x{_selectionMask.Height}")
            Return String.Join("|", (selLeft - layerLeft).ToString(CultureInfo.InvariantCulture),
                               (selTop - layerTop).ToString(CultureInfo.InvariantCulture),
                               selWidth.ToString(CultureInfo.InvariantCulture),
                               selHeight.ToString(CultureInfo.InvariantCulture), maskSize, FrameKey(layer.Value))
        End Function

    End Class

End Namespace
