Imports System
Imports System.Globalization
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services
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
        ''' <summary>Die zuletzt herausgehobene Ebene und wie die Auswahl zu ihr lag (Abstand der
        ''' linken oberen Ecken und Größe der Auswahl, in Bildpunkten der Anzeige).</summary>
        Private _liftedLayerId As String = ""
        Private _liftedRelation As String = ""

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
            ' Arbeitsbilds mit, das Loch trifft sie nicht (wie bei STRG+X).
            Dim job = PrepareSelectionCrop()
            If job Is Nothing Then Return False
            move.Entry = entry
            move.Lifts = True
            _contentMove = move
            CommitPreparedUndo(entry)
            _historyStepNamed = True
            If Not copies Then EraseSelectionCore(entry)
            _hasChanges = True
            RaiseResetButtonStateChanged()
            Dim ignored = FinishSelectionContentLiftAsync(job, move, _currentImagePath)
            Return True
        End Function

        ''' <summary>Rechnet den Ausschnitt im Hintergrund und setzt ihn als Ebene dorthin, wo die
        ''' Auswahl inzwischen steht. Ist der Schritt inzwischen zurückgenommen oder das Bild
        ''' gewechselt, gehört das Ergebnis nirgendwohin.</summary>
        Private Async Function FinishSelectionContentLiftAsync(job As SelectionCropJob, move As SelectionContentMove,
                                                               document As String) As Task
            Dim placement = job.Placement
            Dim targetPath = job.TargetPath
            StatusText = LocalizationService.T("Auswahl wird kopiert...")
            Dim ok = Await Task.Run(Function() RenderSelectionCrop(job))
            If Not Object.ReferenceEquals(_contentMove, move) OrElse
               Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) OrElse
               Not _undoStack.Contains(move.Entry) Then
                If Object.ReferenceEquals(_contentMove, move) Then _contentMove = Nothing
                Return
            End If
            If Not ok Then
                ' Das Loch bleibt wie bei STRG+X; Rückgängig holt es zurück.
                StatusText = LocalizationService.T("Auswahl kopieren fehlgeschlagen")
                _contentMove = Nothing
                Return
            End If

            Dim p = PixelRectToPercent(placement)
            ' Das Anlegen setzt Objektpuffer, und jeder Setzer sicherte sonst einen eigenen
            ' Schritt: der Zug ist aber schon EIN Schritt, er liegt seit dem Herausheben oben.
            Dim suppressedBefore = _suppressUndoCapture
            _suppressUndoCapture = True
            Try
                AddSelectionImageAnnotationAt(targetPath, p.X, p.Y, p.W, p.H, liftsSelection:=True)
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
            _liftedLayerId = move.LayerId
            _liftedRelation = CurrentLiftRelation()
            SchedulePreviewUpdate()
        End Sub

        ''' <summary>Die zuletzt herausgehobene Ebene, wenn der nächste Zug sie weiterschieben soll:
        ''' sie ist allein markiert, und die Auswahl liegt noch so zu ihr wie nach dem letzten Zug.
        ''' Nach einem Rückgängig stehen beide wieder an derselben alten Stelle, die Lage zueinander
        ''' stimmt dann weiter. Jede andere Auswahl oder eine andere Ebene hebt neu heraus.</summary>
        Private Function LiftedLayerForNextMove() As ImageAnnotation
            If String.IsNullOrEmpty(_liftedLayerId) Then Return Nothing
            If _selectedAnnotationIndex < 0 OrElse _selectedAnnotationIndex >= _annotations.Count Then Return Nothing
            If HasMultiAnnotationSelection Then Return Nothing
            Dim selected = _annotations(_selectedAnnotationIndex)
            If selected Is Nothing OrElse selected.Id <> _liftedLayerId Then Return Nothing
            If Not String.Equals(_liftedRelation, CurrentLiftRelation(), StringComparison.Ordinal) Then Return Nothing
            Return selected
        End Function

        ''' <summary>Ein Zug am RAHMEN der herausgehobenen Ebene (Griff, Drehgriff oder Verschieben
        ''' am Rahmen) beginnt: die Auswahl, die noch auf ihr liegt, wird aufgehoben.
        '''
        ''' Sie beschreibt die Form des Inhalts beim Herausheben. Wird die Ebene groesser, schmaler
        ''' oder gedreht, passt sie nicht mehr dazu; stehen blieben dann zwei Umrisse, die
        ''' Laufameisen in alter Groesse neben dem Rahmen der Ebene. Danach zeigt allein der Rahmen
        ''' die Ebene, und ein Zug darin bewegt sie als Ebene.
        '''
        ''' Ohne eigenen Schritt: der Aufrufer hat den Schritt des Zuges gerade abgelegt, und sein
        ''' Rezept traegt die Auswahl. Ein Rueckgaengig holt Groesse und Auswahl zusammen zurueck,
        ''' und weil die Auswahl dann wieder so zur Ebene liegt wie nach dem Herausheben, schiebt der
        ''' naechste Zug darin dieselbe Ebene weiter (<see cref="LiftedLayerForNextMove"/>).
        ''' Wiederherstellen setzt den Stand ohne Auswahl.</summary>
        Private Sub DropSelectionOfLiftedLayerForFrameEdit()
            If _contentMove IsNot Nothing Then Return
            If Not _hasActiveSelection OrElse Not HasPixelSelectionScope Then Return
            If LiftedLayerForNextMove() Is Nothing Then Return
            ClearSelection(captureUndo:=False)
        End Sub

        ''' <summary>Wie die Auswahl zur markierten Ebene liegt, in ganzen Bildpunkten der Anzeige:
        ''' Abstand der linken oberen Ecken, Größe der Auswahl und ihrer Maske.</summary>
        Private Function CurrentLiftRelation() As String
            If Not _hasActiveSelection Then Return ""
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return ""
            Dim selLeft = CInt(Math.Round(_selectionXPercent / 100.0 * size.Width))
            Dim selTop = CInt(Math.Round(_selectionYPercent / 100.0 * size.Height))
            Dim selWidth = CInt(Math.Round(_selectionWidthPercent / 100.0 * size.Width))
            Dim selHeight = CInt(Math.Round(_selectionHeightPercent / 100.0 * size.Height))
            Dim layerLeft = CInt(Math.Round(AnnotationXPercent / 100.0 * size.Width))
            Dim layerTop = CInt(Math.Round(AnnotationYPercent / 100.0 * size.Height))
            Dim maskSize = If(_selectionMask Is Nothing, "-", $"{_selectionMask.Width}x{_selectionMask.Height}")
            Return String.Join("|", (selLeft - layerLeft).ToString(CultureInfo.InvariantCulture),
                               (selTop - layerTop).ToString(CultureInfo.InvariantCulture),
                               selWidth.ToString(CultureInfo.InvariantCulture),
                               selHeight.ToString(CultureInfo.InvariantCulture), maskSize)
        End Function

    End Class

End Namespace
