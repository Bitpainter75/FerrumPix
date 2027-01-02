Imports System.ComponentModel
Imports Avalonia
Imports Avalonia.Controls
Imports Avalonia.Controls.Primitives
Imports Avalonia.Controls.Shapes
Imports Avalonia.Input
Imports Avalonia.Input.Platform
Imports Avalonia.Interactivity
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform.Storage
Imports Avalonia.Threading
Imports Avalonia.Vector
Imports Avalonia.VisualTree
Imports Avalonia.LogicalTree
Imports FerrumPix.Controls
Imports FerrumPix.Controls.EditorPanels
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports FerrumPix.ViewModels
Imports System.Threading.Tasks
Imports System.Linq
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.InteropServices
Imports SkiaSharp
Imports Svg.Skia

Namespace Views

    Public Class EditorView
        Inherits UserControl
        Implements IModeView

        ''' <summary>Inhalte aus einem DataTemplate entstehen oft erst NACH dem Sprachdurchlauf
        ''' ueber das Fenster. Jedes neu materialisierte Element uebersetzt deshalb seinen eigenen
        ''' Teilbaum - ueber BEIDE Baeume, siehe
        ''' <see cref="LocalizationService.ApplyToMaterialized"/>.</summary>
        Private Sub OnLocalizedItemAttachedToVisualTree(sender As Object, e As VisualTreeAttachmentEventArgs)
            Dim itemRoot = TryCast(sender, Visual)
            If itemRoot IsNot Nothing Then LocalizationService.ApplyToMaterialized(itemRoot)
        End Sub

        Private _isDraggingSlider As Boolean = False
        Private _sliderPosition As Double = 0.5
        Private _currentVm As EditorViewModel

        ' Für die Pipette dekodierte Fassung des gerade angezeigten Bildes (siehe SampleDisplayedColor).
        Private _pickSampleSource As Bitmap = Nothing
        Private _pickSampleBitmap As SKBitmap = Nothing

        ' Zoom state (0-100 slider maps exponentially to 5%-2000%)
        Private _zoomSliderValue As Double = 50
        Private _zoomInitialized As Boolean
        ' Die Bildgroesse, gegen die zuletzt eingepasst wurde.
        Private _letzteEinpassBreite As Double
        Private _letzteEinpassHoehe As Double = 0
        Private _ignoreSliderChange As Boolean = False

        ' Pan state
        Private _panX As Double = 0
        Private _panY As Double = 0
        ' Masse des zuletzt angezeigten CurrentImage; Nothing nach einem Bildwechsel. Daran
        ' erkennt die Ansicht, dass ein neues CurrentImage nur eine Neuentwicklung desselben
        ' Bildes ist.
        Private _lastCurrentImagePixelSize As PixelSize?
        ' Wo der Zeiger zuletzt ueber der Buehne stand, in Koordinaten der Leinwand. Nothing, sobald
        ' er sie verlassen hat. Die Taste Z springt dort auf 100 Prozent.
        Private _lastCanvasPointer As Avalonia.Point?
        ''' <summary>Letzte Zeigerposition ueber dem Bild, in Koordinaten von PreviewCanvas: dort
        ''' zeichnet der Pinselkreis nach einer Groessenaenderung per Taste oder Rad hin.</summary>
        Private _lastBrushCursorPosition As Avalonia.Point?
        Private _isPanMode As Boolean = False
        Private _spacePanActive As Boolean = False
        Private _isPanDragging As Boolean = False
        ''' <summary>Trackpad-Modus: ein Druck, ueber den erst die Bewegung entscheidet. Bewegt sich
        ''' der Zeiger weiter als <see cref="TrackpadPanThreshold"/>, wird verschoben; endet er ohne
        ''' Zug, wird der Druck beim Loslassen ans Werkzeug nachgereicht.</summary>
        Private _trackpadPendingPress As PointerPressedEventArgs
        Private _trackpadPendingSender As Object
        Private _trackpadPendingStart As Avalonia.Point
        ''' <summary>Waehrend der nachgereichte Druck laeuft: die Trackpad-Regel darf ihn nicht
        ''' noch einmal anhalten.</summary>
        Private _replayingTrackpadClick As Boolean
        Private Const TrackpadPanThreshold As Double = 4.0
        Private _panStartX As Double = 0
        Private _panStartY As Double = 0
        Private _panStartOffsetX As Double = 0
        Private _panStartOffsetY As Double = 0
        Private _isCropDragging As Boolean = False
        ' Der Rahmen im ViewModel beim Beginn eines Zuges, und ob der Zug schon Werte dorthin
        ' geschickt hat (PushCropDragToViewModel). Damit laesst sich ein Zug, der zu klein endet,
        ' genau zuruecknehmen.
        Private _cropDragStartMargins As (Left As Double, Top As Double, Right As Double, Bottom As Double)?
        Private _cropDragPushedLive As Boolean = False
        Private _cropStart As Avalonia.Point
        Private _cropEnd As Avalonia.Point
        Private _cropDragMode As CropDragMode = CropDragMode.None
        Private _cropDragInitialRect As Avalonia.Rect
        Private _cropDragPointerStart As Avalonia.Point
        Private _isTextDragging As Boolean = False
        Private _textDragMode As TextDragMode = TextDragMode.None
        ' Letzter Winkel des laufenden Dreh-Zugs - die Mehrfachauswahl dreht in Differenzen.
        Private _textRotateLastAngle As Double = 0
        Private _textDragInitialRect As Avalonia.Rect
        Private _textDragPointerStart As Avalonia.Point
        Private _textDragAspect As Double = 1.0
        ' Schriftgrad beim Griff der Maus: der Ziehvorgang skaliert IHN, nicht den zuletzt gesetzten -
        ' sonst multiplizierte sich die Skalierung Frame für Frame in sich selbst hinein.
        Private _textDragInitialFontSize As Double = 0
        ' Rand zwischen Rahmen und sichtbaren Glyphen je Seite, als Anteil der Rahmengröße beim
        ' Griff der Maus - 0 für alles, was kein gerader Text ist. Ein Anteil statt fester Punkte,
        ' weil beim Skalieren der Schriftgrad und damit der Rand mitwächst.
        Private _textDragInkLeft As Double = 0
        Private _textDragInkTop As Double = 0
        Private _textDragInkRight As Double = 0
        Private _textDragInkBottom As Double = 0
        Private _textRotateStartAngle As Double
        Private _textRotateStartRotation As Double
        Private _textRotateCenter As Avalonia.Point
        Private _isBrushDrawing As Boolean = False
        Private _hideBrushPreviewAfterBake As Boolean = False
        Private ReadOnly _brushPoints As New List(Of Avalonia.Point)()
        ''' <summary>Stiftdruck je Punkt, parallel zu <see cref="_brushPoints"/> und
        ''' <see cref="_maskBrushPoints"/>. Wird mit jedem Punkt geführt, auch bei der Maus (dann 1),
        ''' damit beide Reihen immer gleich lang sind; ob der Druck gilt, entscheidet erst
        ''' <see cref="PressuresOrNothing"/> beim Weiterreichen.</summary>
        Private ReadOnly _brushPressures As New List(Of Single)()
        Private ReadOnly _maskBrushPressures As New List(Of Single)()
        ''' <summary>Gilt für den laufenden Zug Druck? Einmal beim Aufsetzen entschieden: Stift und
        ''' Einstellung an. Mitten im Zug umzuschalten ergäbe einen Strich aus zwei Regeln.</summary>
        Private _strokeReadsPressure As Boolean
        ''' <summary>Die geglättete Stelle des laufenden Zuges in Bühnenpunkten, Nothing vor dem
        ''' ersten Punkt.</summary>
        Private _smoothedBrushPosition As Avalonia.Point?
        ' Gemeinsamer Ursprung für die temporären Linienhilfen aller Pinselzüge. Die Richtung für
        ' Strg wird erst nach einem kleinen freien Anfangszug festgelegt, damit sie nicht auf eine
        ' zufällige Einpixelbewegung springt.
        Private _brushConstraintStart As Avalonia.Point
        Private _hasBrushConstraintStart As Boolean = False
        Private _brushControlLineUnit As Avalonia.Point? = Nothing
        Private _brushControlWasHeld As Boolean = False
        Private _isRetouching As Boolean = False
        Private _lastRetouchPoint As Avalonia.Point
        Private _isSelectionDragging As Boolean = False
        Private _isGradientDragging As Boolean = False
        ''' Haengt der Zeiger gerade an einem Pfadpunkt oder formt er einen frisch gesetzten?
        Private _isPathPointerActive As Boolean = False
        Private _isWarpDragging As Boolean = False
        ''' <summary>Druckpunkt eines Klicks NEBEN das Bild im Masken-Werkzeug. Beim Loslassen
        ''' entscheidet der zurueckgelegte Weg, ob es ein Klick war (Markierung faellt) oder der
        ''' Anfang einer Zieh-Auswahl, die ausserhalb ansetzt.</summary>
        Private _maskOutsideClickStart As Avalonia.Point? = Nothing
        Private _isEnvelopeDragging As Boolean = False
        Private _isLiquifyStroking As Boolean = False
        Private _isLineDragging As Boolean = False
        Private _isObjectCornerDragging As Boolean = False
        Private _isPerspectiveDragging As Boolean = False
        Private _isPerspectiveGuideDragging As Boolean = False
        Private _isMaskMoveDragging As Boolean = False
        Private _selectionStart As Avalonia.Point
        Private _selectionEnd As Avalonia.Point
        Private _isSelectionMoveDragging As Boolean = False
        Private _selectionMoveLastPoint As Avalonia.Point
        ' Der Zug in der Auswahl bewegt ihren INHALT (Untermodus Verschieben, freie Pixelauswahl).
        ' Herausgehoben wird erst ab der Gestenschwelle, ein Klick ohne Zug laesst alles stehen.
        Private _selectionMoveCarriesContent As Boolean = False
        Private _selectionContentMoveStarted As Boolean = False
        ' Nur wenn DIESER Zug im ViewModel begonnen hat, gehoeren ihm Loslassen und Abbruch.
        Private _selectionContentMoveOwned As Boolean = False
        Private _selectionContentMoveCopies As Boolean = False
        Private _selectionContentMoveStart As Avalonia.Point
        Private _selectionDragReplacesExisting As Boolean = False
        Private _selectionClickOutsideActiveSelection As Boolean = False
        Private _selectionGestureStart As Avalonia.Point
        Private _selectionGestureMoved As Boolean = False
        ' Objektauswahl: derselbe Druck kann ein Klick auf das Objekt oder der Anfang eines Rahmens
        ' darum sein. Entschieden wird beim Loslassen, an derselben Gestenschwelle wie bei den
        ' Auswahlformen. Der Ansatzpunkt steht in Prozent des Bildes, damit ein Zoom oder
        ' Verschieben waehrend des Zugs ihn an seiner Stelle laesst.
        Private _isSubjectDragging As Boolean = False
        Private _subjectDragStartPercent As Avalonia.Point
        Private _subjectDragAdds As Boolean = True
        Private _subjectDragIsMask As Boolean = False
        Private _subjectDragStartedOutside As Boolean = False
        Private _isLassoDrawing As Boolean = False
        Private ReadOnly _lassoPoints As New List(Of Avalonia.Point)()
        Private _lassoMinimumPointDistance As Double = 1.25
        ' Masken-Pinsel: Strichpunkte in DISPLAY-PROZENT (X%, Y%), wie sie CommitMaskBrushStroke erwartet.
        Private _isMaskBrushDrawing As Boolean = False
        Private ReadOnly _maskBrushPoints As New List(Of Avalonia.Point)()
        Private _maskBrushLastScreenPoint As Avalonia.Point

        ' Lineale und Hilfslinien.
        '
        ' Die Hilfslinien liegen im QUELLRAUM (Prozent des unbeschnittenen Bildes), nicht in
        ' Anzeigepixeln. Vorher waren es Anzeigepixel, und dieselbe Zahl bezeichnete nach jedem
        ' Zuschnitt, Drehen oder Verzerren eine andere Stelle - deshalb wurden sie bei jeder
        ' Geometrieaenderung einfach verworfen. Im Quellraum halten sie ihre Stelle im Bild, und die
        ' Anzeige rechnet sie bei jedem Layout-Durchlauf frisch um; Objektivkorrektur, Beschnitt,
        ' Drehung und Verzerrung sind damit von selbst beruecksichtigt.
        '
        ' Eine Hilfslinie bleibt in der ANZEIGE achsenparallel. Bei Begradigung oder Perspektive ist
        ' das eine Naeherung - eine im Quellraum senkrechte Linie laeuft dort schraeg. Bewusst so:
        ' eine Hilfslinie ist zum Ausrichten dessen da, was man auf dem Schirm sieht.
        Private _showRulers As Boolean = False
        Private _showGrid As Boolean = False
        ' Prozent im Quellraum. _guidesX sind Linien konstanter Quell-X (in der Anzeige senkrecht,
        ' bei 90/270 Grad waagerecht), _guidesY entsprechend.
        Private ReadOnly _guidesX As New List(Of Double)()
        Private ReadOnly _guidesY As New List(Of Double)()
        Private _isGuideDragging As Boolean = False
        Private _guideDragIsVertical As Boolean = False
        Private _guideDragIndex As Integer = -1

        Private Const GuideHitTolerance As Double = 4.0
        ''' <summary>Greifweite der Verzerrungs-Ecken in Bildschirmpixeln. EINE Zahl fuer das Tor
        ''' "Klick neben dem Bild durchlassen" und fuer die Trefferpruefung selbst - liefen die
        ''' auseinander, faenden sich Punkte, die das Tor passieren und danach niemanden treffen.</summary>
        Private Const CornerHandleTolerance As Double = 16.0
        Private Shared ReadOnly GuideBrush As IBrush = New SolidColorBrush(Color.Parse("#FF00C8FF"))
        Private Shared ReadOnly GuideCursorVertical As New Cursor(StandardCursorType.SizeWestEast)
        Private Shared ReadOnly GuideCursorHorizontal As New Cursor(StandardCursorType.SizeNorthSouth)

        Private ReadOnly _filmstripController As FilmstripInteractionController

        ' Ein Bild aus dem Filmstreifen auf die Leinwand ziehen (wird dort zur Bildebene). Der Druck
        ' merkt sich das Bild nur; gezogen wird erst ab einer Mindeststrecke, gewechselt erst beim
        ' Loslassen ohne Zug. DIESELBE Strecke trennt beides, sonst gaebe es einen Bereich, in dem
        ' weder gezogen noch gewechselt wird.
        Private Const FilmstripDragThreshold As Double = 6.0
        Private _filmstripDragItem As ImageItem
        Private _filmstripDragStart As Avalonia.Point
        Private _filmstripDragArgs As PointerPressedEventArgs
        Private _filmstripDragActive As Boolean = False

        ''' <summary>Was ein Zug am Rahmen eines Objekts tut. Auch "Wasserzeichen verwalten" bedient
        ''' seinen Rahmen mit diesen Griffen und mit den Rechnungen dazu (WatermarkManagerView).</summary>
        Friend Enum TextDragMode
            None
            Move
            Left
            Top
            Right
            Bottom
            TopLeft
            TopRight
            BottomLeft
            BottomRight
            Rotate
        End Enum

        ''' <summary>Der Regler läuft von 0-100 und bildet logarithmisch auf den Zoombereich ab -
        ''' derselbe Bereich wie im Betrachter, damit dasselbe Bild in
        ''' beiden Ansichten gleich weit auf- und zugezogen werden kann.</summary>
        ' Die Abbildung selbst steht in der gemeinsamen Zoom-Gruppe (Controls/StageZoomBar), die auch
        ' die Arbeitsflaeche zum Zusammenfuegen nimmt.
        Private Function SliderToZoom(s As Double) As Double
            Return StageZoomBar.SliderToZoom(s)
        End Function

        Private Function ZoomToSlider(zoomPct As Double) As Double
            Return StageZoomBar.ZoomToSlider(zoomPct)
        End Function

        ''' <summary>Pfad in die Zwischenablage. Muss in der VIEW liegen: die Zwischenablage
        ''' haengt am TopLevel, das ViewModel kommt nicht daran.</summary>
        Public Async Sub OnCopyPathClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            Try
                Dim vm = TryCast(DataContext, EditorViewModel)
                If vm Is Nothing OrElse String.IsNullOrEmpty(vm.CurrentImagePath) Then Return
                Dim owner = TopLevel.GetTopLevel(Me)
                If owner?.Clipboard IsNot Nothing Then Await owner.Clipboard.SetTextAsync(vm.CurrentImagePath)
            Catch ex As Exception
                ' Eine Ausnahme in einem Async Sub landet sonst beim Dispatcher und beendet den Prozess.
                DiagnosticLogService.LogException("EditorView.OnCopyPathClick", ex)
            End Try
        End Sub

        ''' <summary>Das Fussmenue zeigen. Wie in der Galerie ueber die Schaltflaeche statt ueber
        ''' einen Rechtsklick: ein Rechtsklick ist nicht auf jedem Geraet bequem. Dasselbe Menue
        ''' haengt zusaetzlich als Kontextmenue am Bild.</summary>
        Private Sub OnFooterMenuButtonClick(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            ' Es gibt nur EIN Menue je Ansicht, und es haengt an der Wurzel. Die Schaltflaeche
            ' oeffnet dasselbe wie ein Rechtsklick und meldet nur den Aufrufort.
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim menu = Me.FindControl(Of ContextMenu)("EditorKontextMenu")
            If menu Is Nothing OrElse button Is Nothing OrElse vm Is Nothing Then Return

            vm.ContextSite = MenuSite.EditorFooter
            vm.ContextItems = ContextTarget.Affected(Nothing, Nothing, StageItem(vm))
            PrepareContextActions(vm)

            ' Open(control) besteht darauf, dass control GENAU das Element ist, an dem das Menue
            ' haengt - das ist hier die Fussleiste, nicht die Schaltflaeche. Der parameterlose
            ' Aufruf oeffnet am angehaengten Element; die Lage steuert PlacementTarget.
            menu.PlacementTarget = button
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft
            menu.Open()
            e.Handled = True
        End Sub

        ''' <summary>Menues entstehen erst beim Oeffnen und verpassen den einmaligen
        ''' Fenster-Durchlauf der Lokalisierung - deshalb hier ihren eigenen Unterbaum.</summary>
        Private Sub OnLocalizedMenuOpened(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            Dim menu = TryCast(sender, Avalonia.LogicalTree.ILogical)
            If menu IsNot Nothing Then LocalizationService.ApplyTo(menu)
        End Sub

        ''' <summary>Den Zwischenablage-Haken des ViewModels fuellen. Muss hier passieren: die
        ''' Zwischenablage haengt am TopLevel, das ViewModel kommt nicht daran. Ohne das waere
        ''' "Pfad kopieren" ein Eintrag, den es gibt und der nichts tut.</summary>
        Private Sub SetClipboardHook()
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            vm.CopyPathToClipboard = Async Sub(path)
                                          Try
                                              If String.IsNullOrEmpty(path) Then Return
                                              Dim owner = TopLevel.GetTopLevel(Me)
                                              If owner?.Clipboard IsNot Nothing Then Await owner.Clipboard.SetTextAsync(path)
                                          Catch ex As Exception
                                              DiagnosticLogService.LogException("Editor.CopyPath", ex)
                                          End Try
                                      End Sub
        End Sub




        ''' <summary>Rechtsklick im Editor - NUR im Filmstreifen.
        '''
        ''' AUF DEM BILD KEIN MENUE: dort gehoert die rechte Taste dem Schwenken und, mit dem Rad,
        ''' dem Zoomen. Beides auf derselben Taste hiess dauernd abzuwaegen, ob ein Druck nun ein Zug
        ''' war oder nicht - ein Menue, das nach einem kurzen Schwenk aufspringt, steht im Weg; eines,
        ''' das nach einem langsamen Klick ausbleibt, wirkt kaputt. Was auf der Buehne angeboten
        ''' wurde, steht im Menue der Fusszeile (<see cref="OnFooterMenuButtonClick"/>).
        '''
        ''' IN DEN PANELS AUCH NICHT: Anpassen, Ebenen und Info haengen im selben Wurzelraster wie
        ''' das Menue, ein Rechtsklick dort brachte also die Eintraege der Fusszeile - Aktionen auf
        ''' das ganze Bild, waehrend jemand eine Ebene oder einen Regler im Blick hat. Im Ebenenpanel
        ''' verdraengte es zudem das Menue der Ebenenzeile, das dort das einzig sinnvolle ist.
        ''' Deshalb faellt die Pruefung jetzt umgekehrt aus: alles ausser dem Filmstreifen ist Schluss.
        '''
        ''' IM FILMSTREIFEN BLEIBT ER: dort wird nicht geschwenkt, der Rechtsklick meint eine Kachel,
        ''' und das ist der uebliche Weg. Die betroffenen Elemente kommen wie ueberall aus
        ''' <see cref="ContextTarget"/>.</summary>
        Private Sub OnContextRequested(sender As Object, e As Avalonia.Input.ContextRequestedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim menu = Me.FindControl(Of ContextMenu)("EditorKontextMenu")
            If vm Is Nothing OrElse menu Is Nothing Then Return

            Dim filmstrip = Me.FindControl(Of ListBox)("FilmstripListBox")
            Dim hit = ContextTarget.UnderPointer(e, filmstrip)

            ' Ausserhalb des Filmstreifens ist Schluss - und zwar BEVOR irgendetwas gesetzt wird.
            If hit Is Nothing Then
                e.Handled = True
                Return
            End If

            ' Ein Rechtsklick im Filmstreifen meint DIESES Bild. Die Kommandos des Editors
            ' arbeiten aber alle auf dem geladenen Bild. Frueher wurde die Kachel deshalb beim
            ' Rechtsklick geladen; seit der Streifen nur noch auswaehlt, bekommt eine NICHT
            ' geladene Kachel ein eigenes Menue mit dem, was sie selbst meint: oeffnen und als
            ' Ebene einsetzen (MenuSite.EditorFilmstripOther).
            Dim isStage = Object.ReferenceEquals(hit, StageItem(vm))
            If filmstrip IsNot Nothing Then filmstrip.SelectedItem = hit

            vm.ContextSite = If(isStage, MenuSite.EditorFilmstrip, MenuSite.EditorFilmstripOther)
            vm.ContextItems = ContextTarget.Affected(hit, Nothing, StageItem(vm))
            PrepareContextActions(vm)

            ' NICHT selbst oeffnen und NICHT als behandelt melden: das Menue haengt am selben
            ' Element und oeffnet sich gleich nach diesem Handler von allein - siehe
            ' ContextMenuAttachment. Die Lage muss zurueckgesetzt werden, weil die Schaltflaeche
            ' in der Fusszeile sie vorher auf eine feste Kante gestellt haben kann.
            menu.PlacementTarget = Nothing
            menu.Placement = PlacementMode.Pointer
        End Sub

        ''' <summary>Das geoeffnete Bild als Element - der Rueckfall, wenn keine Kachel getroffen
        ''' wurde.</summary>
        Private Shared Function StageItem(vm As EditorViewModel) As ImageItem
            Dim path = vm?.CurrentImagePath
            If String.IsNullOrWhiteSpace(path) OrElse Not IO.File.Exists(path) Then Return Nothing
            ' Mit der Variante, die geoeffnet ist: das Menue richtet sich danach.
            Return New ImageItem(vm.CurrentItemPath)
        End Function

        ''' <summary>Die Eintraege kommen als Daten und tragen ihre Beschriftung bereits uebersetzt.
        ''' Beim Oeffnen einmal neu lesen lassen, damit ein Sprachwechsel ankommt.</summary>
        Private Sub OnFooterMenuOpened(sender As Object, e As Avalonia.Interactivity.RoutedEventArgs)
            ' Waehrend eines laufenden Vorgangs bleibt das Menue zu. Die Leisten und die Fusszeile
            ' sind ueber IsInteractionAllowed gesperrt, dieses Menue haengt aber am Wurzelraster und
            ' liesse sich per Rechtsklick trotzdem oeffnen - und es traegt dieselben Eintraege wie
            ' die Fusszeile, also auch solche, die dem gerade neu geschriebenen Bild in die Quere
            ' kaemen. Geschlossen statt ausgegraut: ein Menue, in dem nichts geht, ist nur im Weg.
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing AndAlso Not vm.IsInteractionAllowed Then
                TryCast(sender, ContextMenu)?.Close()
            End If
        End Sub

        ''' <summary>Die Eintraege fuer den eben gesetzten Aufrufort bauen, BEVOR das Menue aufgeht.
        ''' In Opened war es zu spaet: das Menue ist dann schon bemessen, und die neue Liste kam in
        ''' ein Fenster der alten Groesse (siehe App.ResizeContextMenusToTheirContent).</summary>
        Private Sub PrepareContextActions(vm As EditorViewModel)
            SetClipboardHook()
            vm.RefreshContextActions()
        End Sub

        Private Sub SetZoom(sliderValue As Double)
            _zoomSliderValue = Math.Max(0, Math.Min(100, sliderValue))
            _ignoreSliderChange = True
            Dim zs = Me.FindControl(Of StageZoomBar)("EditorZoomBar")?.Slider
            If zs IsNot Nothing Then zs.Value = _zoomSliderValue
            _ignoreSliderChange = False
            UpdateSliderLayout()
            UpdateZoomDisplay()
        End Sub

        Private Sub SetZoomAtCanvasPoint(sliderValue As Double, anchor As Avalonia.Point)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing OrElse vm.DisplayImage Is Nothing Then
                SetZoom(sliderValue)
                Return
            End If

            Dim cw = canvas.Bounds.Width
            Dim ch = canvas.Bounds.Height
            If cw <= 0 OrElse ch <= 0 Then
                SetZoom(sliderValue)
                Return
            End If

            Dim effectiveSize = GetEffectiveDisplaySize(vm)
            If effectiveSize.Width <= 0 OrElse effectiveSize.Height <= 0 Then
                SetZoom(sliderValue)
                Return
            End If

            Dim oldScale = SliderToZoom(_zoomSliderValue) / 100.0
            Dim oldW = Math.Round(effectiveSize.Width * oldScale, MidpointRounding.AwayFromZero)
            Dim oldH = Math.Round(effectiveSize.Height * oldScale, MidpointRounding.AwayFromZero)
            Dim oldLeft = Math.Round((cw - oldW) / 2.0 + _panX, MidpointRounding.AwayFromZero)
            Dim oldTop = Math.Round((ch - oldH) / 2.0 + _panY, MidpointRounding.AwayFromZero)
            Dim imageX = (anchor.X - oldLeft) / Math.Max(0.0001, oldScale)
            Dim imageY = (anchor.Y - oldTop) / Math.Max(0.0001, oldScale)

            _zoomSliderValue = Math.Max(0, Math.Min(100, sliderValue))
            Dim newScale = SliderToZoom(_zoomSliderValue) / 100.0
            Dim newW = Math.Round(effectiveSize.Width * newScale, MidpointRounding.AwayFromZero)
            Dim newH = Math.Round(effectiveSize.Height * newScale, MidpointRounding.AwayFromZero)
            _panX = anchor.X - (cw - newW) / 2.0 - imageX * newScale
            _panY = anchor.Y - (ch - newH) / 2.0 - imageY * newScale

            _ignoreSliderChange = True
            Dim zs = Me.FindControl(Of StageZoomBar)("EditorZoomBar")?.Slider
            If zs IsNot Nothing Then zs.Value = _zoomSliderValue
            _ignoreSliderChange = False
            UpdateSliderLayout()
            UpdateZoomDisplay()
        End Sub

        Private Sub UpdateZoomDisplay()
            Dim pct = CInt(Math.Round(SliderToZoom(_zoomSliderValue)))
            Dim txt = Me.FindControl(Of StageZoomBar)("EditorZoomBar")?.PercentText
            If txt IsNot Nothing Then txt.Text = $"{pct}%"
        End Sub

        Public Sub OnZoomOutClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.ActiveZoomPreset = ZoomPresetMode.Manual
            SetZoom(_zoomSliderValue - 8)
        End Sub

        Public Sub OnZoomInClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.ActiveZoomPreset = ZoomPresetMode.Manual
            SetZoom(_zoomSliderValue + 8)
        End Sub

        Public Sub OnZoomFitClick(sender As Object, e As RoutedEventArgs)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing OrElse vm.DisplayImage Is Nothing Then Return
            Dim cw = canvas.Bounds.Width
            Dim ch = canvas.Bounds.Height
            Dim effectiveSize = GetEffectiveDisplaySize(vm)
            Dim imgW = effectiveSize.Width
            Dim imgH = effectiveSize.Height
            If cw <= 0 OrElse ch <= 0 OrElse imgW <= 0 OrElse imgH <= 0 Then Return
            vm.ActiveZoomPreset = ZoomPresetMode.Fit
            _panX = 0
            _panY = 0
            Dim fitPct = EditorViewModel.EinpassenProzent(cw, ch, imgW, imgH, IsOnlyWhenLargerFitBehavior(), FitMarginPoints())
            SetZoom(ZoomToSlider(fitPct))
        End Sub

        Public Sub OnZoomActualClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.ActiveZoomPreset = ZoomPresetMode.Actual
            _panX = 0
            _panY = 0
            SetZoom(ZoomToSlider(100.0))
        End Sub

        ''' <summary>Die Taste Z: zwischen 100 Prozent und Einpassen. Steht der Zeiger über der
        ''' Bühne, landet die Stelle unter ihm auf 100 Prozent - wer schärfen oder entrauschen will,
        ''' zeigt auf die Stelle und drückt Z, statt danach erst hinzuschieben. Ohne Zeiger auf der
        ''' Bühne wie der Knopf: die Bildmitte.</summary>
        Private Sub ToggleActualZoom(vm As EditorViewModel)
            If vm.IsZoomActualActive Then
                OnZoomFitClick(Me, New RoutedEventArgs())
                Return
            End If
            Dim anchor = _lastCanvasPointer
            If anchor.HasValue Then
                vm.ActiveZoomPreset = ZoomPresetMode.Actual
                SetZoomAtCanvasPoint(ZoomToSlider(100.0), anchor.Value)
            Else
                OnZoomActualClick(Me, New RoutedEventArgs())
            End If
        End Sub

        ''' <summary>Ein Achtel der Bühne je Druck, wie im Betrachter. Begrenzt wird in
        ''' UpdateSliderLayout: eingepasst bleibt der Druck folgenlos.</summary>
        Private Const KeyPanStepFraction As Double = 0.125

        Private Sub PanByKeys(direction As Avalonia.Vector)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            ' Die Richtung meint den Blick: PFEIL RECHTS zeigt mehr von rechts, das Bild wandert
            ' also nach links.
            _panX -= direction.X * canvas.Bounds.Width * KeyPanStepFraction
            _panY -= direction.Y * canvas.Bounds.Height * KeyPanStepFraction
            UpdateSliderLayout()
        End Sub

        ''' <summary>Eine Pfeiltaste im Untermodus Verschieben bei freier Pixelauswahl: bewegt ihren
        ''' Inhalt (<see cref="EditorViewModel.NudgeSelectionContent"/>). False heisst: die Taste ist
        ''' hier nicht gemeint und geht ihren bisherigen Weg.</summary>
        Private Shared Function TryNudgeSelectionContent(vm As EditorViewModel, key As Key, coarse As Boolean) As Boolean
            If vm Is Nothing OrElse vm.CurrentTool <> EditorTool.Selection OrElse
               Not String.Equals(vm.SelectionMode, "Move", StringComparison.Ordinal) OrElse
               Not vm.CanMoveSelectionContent Then Return False
            Dim stepPixels = If(coarse, 10, 1)
            Select Case key
                Case Key.Left : Return vm.NudgeSelectionContent(-stepPixels, 0)
                Case Key.Right : Return vm.NudgeSelectionContent(stepPixels, 0)
                Case Key.Up : Return vm.NudgeSelectionContent(0, -stepPixels)
                Case Key.Down : Return vm.NudgeSelectionContent(0, stepPixels)
                Case Else : Return False
            End Select
        End Function

        ''' <summary>Ob SHIFT+Pfeil den Ausschnitt verschieben darf. Nicht, sobald die Pfeile einem
        ''' Objekt oder einem laufenden Vorgang gehören.</summary>
        Private Shared Function CanPanWithKeys(vm As EditorViewModel) As Boolean
            If vm.HasSelectedAnnotation OrElse vm.HasPathDraft OrElse vm.HasOpenWarpTransaction Then Return False
            Return vm.CurrentTool <> EditorTool.Transform AndAlso vm.CurrentTool <> EditorTool.Warp
        End Function

        ''' <summary>Liest die Editor-Einstellung "Einpassen-Verhalten" - "OnlyWhenLarger" verkleinert
        ''' größere Bilder auf die Fläche, skaliert kleinere Bilder aber nicht hoch (100%). Der
        ''' Betrachter hat dafür seine EIGENE Einstellung: dort will man ein kleines Bild oft
        ''' formatfüllend sehen, beim Bearbeiten dagegen in Originalgröße.</summary>
        Private Function IsOnlyWhenLargerFitBehavior() As Boolean
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Return String.Equals(mainVm?.Settings?.EditorFitBehavior, "OnlyWhenLarger", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Der eingestellte Abstand zwischen eingepasstem Bild und Rand der
        ''' Bearbeitungsfläche, in Layout-Punkten - derselben Einheit, in der auch
        ''' <c>Bounds</c> gemessen wird. 0 heisst bündig und ist die Vorgabe.
        '''
        ''' Gelesen wird bei JEDEM Einpassen und nicht einmal gemerkt: sonst wirkte eine Änderung in
        ''' den Einstellungen erst nach erneutem Öffnen des Editors - genau der Fehler, den das
        ''' Einpassen-Verhalten daneben schon einmal hatte.</summary>
        Private Function FitMarginPoints() As Double
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Return If(mainVm?.Settings?.EditorFitMargin, 0)
        End Function

        ''' Endungen, die DrawImageAnnotation wirklich zeichnen kann (SKBitmap.Decode). EINE Quelle
        ''' fuer den Dateidialog und fuer das Ablegen per Drag&amp;Drop, damit die Leinwand nicht
        ''' annimmt, was der Dialog gar nicht erst anbietet (PSD/RAW zeichnen als Objekt nicht).
        ''' Die Liste selbst steht im ViewModel: das Kontextmenue des Filmstreifens fragt dieselbe.
        Private Shared ReadOnly Property InsertableImageExtensions As String()
            Get
                Return EditorViewModel.InsertableImageExtensions
            End Get
        End Property

        ''' <summary>Laesst sich die Datei als Ebene einsetzen? Jedes Bildformat, das FerrumPix zeigt,
        ''' ausser Videos (EditorViewModel.CanInsertAsLayer). Gilt fuer das Ablegen auf der Leinwand,
        ''' das Ziehen aus dem Filmstreifen und Dateien aus der Zwischenablage.</summary>
        Private Shared Function IsInsertableImagePath(path As String) As Boolean
            Return EditorViewModel.CanInsertAsLayer(path)
        End Function

        ''' <paramref name="allImageFormats"/>: jedes Bildformat, das FerrumPix zeigt (ohne Videos) -
        ''' fuer das Oeffnen eines Dokuments und das Einsetzen als Ebene, das RAW, PSD, FPX und die
        ''' uebrigen zu einem Bild rechnet. Ohne den Schalter nur, was sich ueber den Dateipfad
        ''' zeichnen laesst (das Bild-Wasserzeichen); alles andere waere dort ein stiller No-Op.
        Private Async Function PickSingleImagePathAsync(title As String,
                                                        Optional allImageFormats As Boolean = False) As Task(Of String)
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return Nothing
                Dim extensions = If(allImageFormats,
                                    MediaFileTypes.Displayable.Where(Function(ext) Not VideoPreviewService.IsSupportedVideo("x" & ext)),
                                    InsertableImageExtensions.AsEnumerable())
                Dim patterns = extensions.Select(Function(ext) "*" & ext).Distinct().ToList()
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(topLevel,New FilePickerOpenOptions With {
                    .Title = title,
                    .AllowMultiple = False,
                    .FileTypeFilter = New List(Of FilePickerFileType) From {
                        New FilePickerFileType(LocalizationService.T("Bilder")) With {
                            .Patterns = patterns.ToArray()
                        }
                    }
                })
                Return files?.FirstOrDefault()?.Path.LocalPath
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>„Bild öffnen" aus dem Leerzustand. Nutzt denselben Dateidialog wie das Einfügen
        ''' eines Bildobjekts und gibt den Pfad an den regulären Editor-Einstieg weiter.</summary>
        Public Async Sub OnPlaceholderOpenImageClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
                If mainVm Is Nothing Then Return
                Dim path = Await PickSingleImagePathAsync(LocalizationService.T("Bild öffnen"), allImageFormats:=True)
                If String.IsNullOrWhiteSpace(path) Then Return
                Await mainVm.OpenImageInEditor(path)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("EditorView.OnPlaceholderOpenImageClick", ex)
            End Try
        End Sub

        Private Async Sub PlacePendingImageAsync(xPercent As Double, yPercent As Double)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return

            Try
                Dim path = Await PickSingleImagePathAsync(LocalizationService.T("Bild auswählen"), allImageFormats:=True)
                If Not String.IsNullOrWhiteSpace(path) Then
                    Await vm.InsertFileAsLayerAtAsync(path, xPercent, yPercent)
                End If
            Catch
            End Try
        End Sub

        ''' Bilddateien aus einem fremden Dateimanager auf die Leinwand ziehen legt sie als neue
        ''' Bild-Objekte an - derselbe Weg wie das Einfuegen per Werkzeug, nur ohne Dateidialog.
        ' ── Auswahlrechteck für Objekte ───────────────────────────────────────
        ' Ziehen auf freier Fläche (Objekt-Werkzeug, kein Objekttyp scharfgestellt) markiert alle
        ' Objekte, die das Rechteck berührt. Erst ab einer Mindestbewegung gilt es als Zug - ein
        ' reiner Klick bleibt „Auswahl aufheben".
        Private _objectMarqueeActive As Boolean = False
        Private _objectMarqueeStart As Avalonia.Point
        Private _objectMarqueeEnd As Avalonia.Point
        Private Const ObjectMarqueeThreshold As Double = 4.0

        ''' <summary>Geht die Zeiger-Erfassung während des Auswahlrechtecks verloren (Fokuswechsel,
        ''' Popup), wird der Zug wie ein Loslassen abgewickelt - sonst bliebe das Rechteck sichtbar
        ''' stehen und der nächste Klick liefe in einen halb offenen Zug (dieselbe Lehre wie bei den
        ''' Einrast-Hilfslinien).
        '''
        ''' Allgemein gilt: Die Zeigererfassung ist weg - dann ist die Geste vorbei, ob es ein
        ''' Loslassen gab oder nicht.
        '''
        ''' WARUM DAS ZAEHLT: ein Schwenken faengt mit der rechten Maustaste an und endete bisher
        ''' NUR im Loslassen auf dieser Leinwand. Kommt dazwischen etwas, das die Erfassung nimmt -
        ''' ein Kontextmenue, ein Dialog, ein Fensterwechsel -, blieb <c>_isPanDragging</c> stehen.
        ''' Danach schwenkte JEDE Mausbewegung das Bild, ohne dass eine Taste gedrueckt war: der
        ''' Ausschnitt lief unter dem Zeiger weg, und der Pinselkreis schien an seiner Stelle zu
        ''' kleben. Gemeldet aus dem Reparaturpinsel bei 100 Prozent, wo davon am meisten zu sehen
        ''' ist.
        '''
        ''' Aufgeraeumt wird nur, was OHNE Uebernahme endet - Schwenken, Vergleichsregler,
        ''' Objektrechteck. Striche und Auswahlgesten tragen ein Ergebnis und bleiben beim
        ''' Loslassen, das ihre Uebernahme kennt.
        '''
        ''' DER PFAD-ZUG IST DIE AUSNAHME und gehoert trotzdem hierher: er schreibt seinen Stand
        ''' waehrend der Bewegung laufend in das Objekt, es gibt am Ende nichts mehr zu uebernehmen.
        ''' <c>EndPathPointer</c> zieht nur das Objektrechteck nach und frischt die Anzeige auf -
        ''' genau das, was auch das Loslassen tut. Ohne diese Zeilen blieb <c>_isPathPointerActive</c>
        ''' nach einem Fensterwechsel, einem Aufklappfenster oder einem Abbruch am Grafiktablett
        ''' stehen, und der Zug endete erst irgendwann bei der naechsten Zeigerbewegung.</summary>
        Private Sub OnPreviewCanvasCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            If _objectMarqueeActive Then EndObjectMarquee()
            If _isPathPointerActive Then
                TryCast(DataContext, EditorViewModel)?.EndPathPointer()
                _isPathPointerActive = False
                UpdateSliderLayout()
            End If
            _isPanDragging = False
            _isDraggingSlider = False
            _trackpadPendingPress = Nothing
        End Sub

        ''' <summary>In welchen Werkzeugen zieht ein Zug auf freier Fläche ein OBJEKT-Auswahlrechteck?
        ''' Im VERSCHIEBEN-Werkzeug immer (dort sind Objekte das Thema, es wird nichts platziert), in
        ''' den Objekt-Werkzeugen nur, solange KEIN Objekttyp scharfgestellt ist - sonst setzt der
        ''' Klick dort ein neues Objekt. Im Auswahl-Werkzeug gilt er NUR im Untermodus
        ''' "Verschieben": dann markiert der Rahmen Ebenen/Objekte; Rechteck, Ellipse und Lasso
        ''' bleiben die Pixelauswahl.
        '''
        ''' AUCH IN DEN ANPASSUNGS-WERKZEUGEN (Anpassen/Farbe/Details/Effekte/Filter). Dort stand
        ''' einmal das Gegenteil, mit der Begründung, ein Klick ins Leere hebe die Auswahl auf - das
        ''' tut er weiterhin, denn ohne Zug entscheidet die Zugschwelle beim Loslassen genau so.
        ''' Gewonnen ist der Fall davor: in genau diesen Werkzeugen arbeitet man an einer Auswahl von
        ''' Ebenen, und die musste man vorher einzeln anklicken. Der Rahmen darf innerhalb wie
        ''' AUSSERHALB des Bildes ansetzen - Objekte am Bildrand umschließt man sonst nicht, ohne sie
        ''' anzufassen.</summary>
        Private Shared Function AllowsObjectMarquee(vm As EditorViewModel) As Boolean
            If vm Is Nothing Then Return False
            ' Im AUSWAHL-Werkzeug trennt der Untermodus die beiden Auswahlarten klar: Verschieben
            ' markiert Ebenen per Rahmen, die Form-Untermodi markieren Bildpixel. Begin/Update des
            ' Objekt-Rahmens sind reine View-Operationen; das ViewModel wird erst beim Loslassen in
            ' EndObjectMarquee verändert.
            If vm.CurrentTool = EditorTool.Selection Then Return vm.SelectionMode = "Move"
            ' Im MASKEN-Werkzeug gilt dasselbe, sobald dort "Verschieben" gewaehlt ist: dort wird
            ' nicht gemalt, sondern gegriffen.
            If vm.CurrentTool = EditorTool.Mask Then Return vm.IsMaskMoveMode
            Dim erlaubt = vm.CurrentTool = EditorTool.Move OrElse
                          EditorViewModel.IsObjectAdjustTool(vm.CurrentTool) OrElse
                          (String.IsNullOrEmpty(vm.PendingInsertKind) AndAlso
                           (vm.CurrentTool = EditorTool.Text OrElse vm.CurrentTool = EditorTool.Geometry OrElse
                            vm.CurrentTool = EditorTool.Insert))
            Return erlaubt
        End Function

        Private Sub BeginObjectMarquee(start As Avalonia.Point)
            _objectMarqueeActive = True
            _objectMarqueeStart = start
            _objectMarqueeEnd = start
            UpdateObjectMarqueeVisual()
        End Sub

        Private Function ObjectMarqueeRect() As Avalonia.Rect
            Return New Avalonia.Rect(
                Math.Min(_objectMarqueeStart.X, _objectMarqueeEnd.X),
                Math.Min(_objectMarqueeStart.Y, _objectMarqueeEnd.Y),
                Math.Abs(_objectMarqueeEnd.X - _objectMarqueeStart.X),
                Math.Abs(_objectMarqueeEnd.Y - _objectMarqueeStart.Y))
        End Function

        Private Sub UpdateObjectMarqueeVisual()
            Dim marquee = Me.FindControl(Of Border)("ObjectMarquee")
            If marquee Is Nothing Then Return
            Dim rect = ObjectMarqueeRect()
            If Not _objectMarqueeActive OrElse (rect.Width < ObjectMarqueeThreshold AndAlso rect.Height < ObjectMarqueeThreshold) Then
                marquee.IsVisible = False
                Return
            End If
            Avalonia.Controls.Canvas.SetLeft(marquee, rect.X)
            Avalonia.Controls.Canvas.SetTop(marquee, rect.Y)
            marquee.Width = rect.Width
            marquee.Height = rect.Height
            marquee.IsVisible = True
        End Sub

        Private Sub EndObjectMarquee()
            _objectMarqueeActive = False
            Dim marquee = Me.FindControl(Of Border)("ObjectMarquee")
            If marquee IsNot Nothing Then marquee.IsVisible = False

            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return
            Dim rect = ObjectMarqueeRect()
            If rect.Width < ObjectMarqueeThreshold AndAlso rect.Height < ObjectMarqueeThreshold Then
                ' Kein Zug, sondern ein KLICK ins Leere: Objektauswahl weg - und die Pixel-Auswahl bzw.
                ' Maske gleich mit, wenn der Klick ausserhalb von ihr lag (auch ausserhalb des Bildes).
                ' Vorher blieben Laufameisen und rotes Overlay stehen, obwohl man sichtbar daneben
                ' geklickt hatte.
                vm.SelectedAnnotationIndex = -1
                If vm.HasActiveSelection Then
                    Dim displayedRect = GetDisplayedImageRect(canvas, vm)
                    Dim outside = True
                    If displayedRect.Width > 0 AndAlso displayedRect.Height > 0 Then
                        Dim xP = (_objectMarqueeStart.X - displayedRect.Left) / displayedRect.Width * 100.0
                        Dim yP = (_objectMarqueeStart.Y - displayedRect.Top) / displayedRect.Height * 100.0
                        outside = xP < 0 OrElse yP < 0 OrElse xP > 100 OrElse yP > 100 OrElse
                                   Not vm.IsPointInsideSelectionPercent(xP, yP)
                    End If
                    If outside Then
                        vm.ClearSelection()
                        UpdateSelectionOverlayVisibility()
                    End If
                End If
                ActivateObjectSelectionToolIfNothingIsSelected(vm)
                Return
            End If

            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            vm.SelectAnnotationsInRectPercent(
                (rect.X - imageRect.Left) / imageRect.Width * 100.0,
                (rect.Y - imageRect.Top) / imageRect.Height * 100.0,
                rect.Width / imageRect.Width * 100.0,
                rect.Height / imageRect.Height * 100.0)
        End Sub

        ''' <summary>Startet derselbe Druck, der ein Objekt auswählt, auch schon den Zieh-Vorgang?
        ''' Im VERSCHIEBEN-Werkzeug (und im gleichnamigen Untermodus des Auswahl-Werkzeugs) nicht: dort
        ''' ist der Klick primär AUSWAHL, verschoben wird erst, wenn der Druck in einem BEREITS
        ''' markierten Objekt beginnt. Sonst würde jedes Antippen eines
        ''' Objekts es sofort mitziehen, und eine Mehrfachauswahl liesse sich kaum aufbauen.
        ''' In den Objekt-Werkzeugen (Text/Einfügen) bleibt es bei "Auswählen und Ziehen in EINER
        ''' Geste" - dort war genau das ausdrücklich gewünscht.</summary>
        Private Shared Function StartsMoveDragOnSelectPress(vm As EditorViewModel, wasAlreadySelected As Boolean) As Boolean
            If vm Is Nothing Then Return False
            If vm.CurrentTool = EditorTool.Move OrElse
               (vm.CurrentTool = EditorTool.Selection AndAlso vm.SelectionMode = "Move") Then
                Return wasAlreadySelected
            End If
            Return True
        End Function

        ''' <summary>STRG wie SHIFT nehmen eine Ebene zur Auswahl hinzu bzw. wieder heraus. SHIFT
        ''' zusaetzlich, weil das in Programmen dieser Art der gewohnte Griff ist; im Ebenenpanel
        ''' bleibt SHIFT dagegen der Bereich von Zeilen, wie in jeder Liste.</summary>
        Private Shared Function IsAddToSelectionClick(modifiers As KeyModifiers) As Boolean
            Return PlatformShortcutService.HasSelectionModifier(modifiers) OrElse modifiers.HasFlag(KeyModifiers.Shift)
        End Function

        ''' <summary>Trifft ein Druck an dieser Stelle eine Ebene? Dieselbe Fangzone wie die
        ''' Klickpfade auf der Leinwand.</summary>
        Private Function PressHitsAnnotation(vm As EditorViewModel, canvas As Canvas, pos As Avalonia.Point) As Boolean
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return False
            Const hitSlopPixels As Double = 10.0
            Return vm.HitTestAnnotation((pos.X - imageRect.Left) / imageRect.Width * 100.0,
                                        (pos.Y - imageRect.Top) / imageRect.Height * 100.0,
                                        hitSlopPixels / imageRect.Width * 100.0,
                                        hitSlopPixels / imageRect.Height * 100.0) >= 0
        End Function

        ''' <summary>Objektauswahl per Klick auf die Leinwand. Strg oder SHIFT nimmt das Objekt zur bestehenden
        ''' Auswahl hinzu bzw. heraus; ohne Strg wird neu ausgewählt - und trifft der Klick ein
        ''' GRUPPEN-Mitglied, wird die ganze Gruppe markiert.</summary>
        Private Shared Sub SelectAnnotationFromCanvas(vm As EditorViewModel, hitIndex As Integer, modifiers As KeyModifiers)
            If vm Is Nothing Then Return
            If IsAddToSelectionClick(modifiers) Then
                vm.ToggleAnnotationInSelection(hitIndex)
            Else
                vm.SelectAnnotationWithGroup(hitIndex)
            End If
        End Sub

        Private Shared Function GetDroppedImagePaths(e As DragEventArgs) As List(Of String)
            ' Zieht die Anwendung SELBST, kommt die Antwort aus dem eigenen Gedaechtnis: das Lesen
            ' ueber das Fenstersystem blockiert unter X11 genau den Faden, auf dem die Quelle
            ' antworten muesste (siehe DragPayloadCache). Fuer einen fremden Zug bleibt der Weg
            ' darunter - dort antwortet ein anderer Prozess.
            If DragPayloadCache.IsDragging Then
                Return DragPayloadCache.Paths().Where(AddressOf IsInsertableImagePath).ToList()
            End If
            Try
                Dim files = DragTrace.Measure("Dateiliste (Editor)", Function() e.DataTransfer?.TryGetFiles(),
                                              Function(liste) If(liste Is Nothing, 0, liste.Count))
                If files Is Nothing Then Return New List(Of String)()
                Return ClipboardPathService.ToLocalPaths(files).Where(AddressOf IsInsertableImagePath).ToList()
            Catch
                Return New List(Of String)()
            End Try
        End Function

        Public Sub OnPreviewCanvasDragOver(sender As Object, e As DragEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim canvas = TryCast(sender, Canvas)
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            Dim erlaubt = imageRect.Width > 0 AndAlso imageRect.Height > 0 AndAlso GetDroppedImagePaths(e).Count > 0
            e.DragEffects = If(erlaubt, DragDropEffects.Copy, DragDropEffects.None)
            e.Handled = True
        End Sub

        Public Sub OnPreviewCanvasDrop(sender As Object, e As DragEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim canvas = TryCast(sender, Canvas)
            If vm Is Nothing OrElse canvas Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            Dim paths = GetDroppedImagePaths(e)
            If paths.Count = 0 Then Return

            InsertImagesAt(vm, e.GetPosition(canvas), imageRect, paths)
            e.DragEffects = DragDropEffects.Copy
            e.Handled = True
        End Sub

        ''' <summary>Bilder als Ebenen an einer Stelle der Leinwand einsetzen. EIN Weg fuer die Datei
        ''' aus einem fremden Programm und das Bild aus dem Filmstreifen.</summary>
        Private Async Sub InsertImagesAt(vm As EditorViewModel, canvasPoint As Avalonia.Point,
                                          imageRect As Avalonia.Rect, paths As IList(Of String))
            Try
                Dim pos = ClampPointToRect(canvasPoint, imageRect)
                Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0

                ' Mehrere Dateien versetzt stapeln, sonst verdeckt das letzte Objekt alle davor.
                ' NACHEINANDER: eine RAW wird dabei entwickelt, und es laeuft nur ein Decode zur Zeit.
                Const cascadePercent As Double = 3.0
                For i = 0 To paths.Count - 1
                    Await vm.InsertFileAsLayerAtAsync(paths(i), xPct + i * cascadePercent, yPct + i * cascadePercent)
                Next
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher und
                ' beendet den Prozess.
                DiagnosticLogService.LogException("EditorView.InsertImagesAt", ex)
            End Try
        End Sub

        ''' <summary>Fuer das Ablegen im Browser: liegt die Stelle (im Raum von
        ''' <paramref name="relativeTo"/>) auf der Leinwand mit einem offenen Bild, und wo im Bild in
        ''' Prozent? Dieselbe Rechnung wie <see cref="OnPreviewCanvasDrop"/>: irgendwo auf der
        ''' Leinwand zaehlt, die Stelle wird auf das Bild geklemmt.</summary>
        Public Function TryGetLayerDropPercent(relativeTo As Visual, point As Avalonia.Point,
                                               ByRef xPercent As Double, ByRef yPercent As Double) As Boolean
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If vm Is Nothing OrElse canvas Is Nothing OrElse relativeTo Is Nothing OrElse Not canvas.IsEffectivelyVisible Then Return False
            Dim local = relativeTo.TranslatePoint(point, canvas)
            If Not local.HasValue Then Return False
            If local.Value.X < 0 OrElse local.Value.Y < 0 OrElse
               local.Value.X > canvas.Bounds.Width OrElse local.Value.Y > canvas.Bounds.Height Then Return False
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return False
            Dim pos = ClampPointToRect(local.Value, imageRect)
            xPercent = (pos.X - imageRect.Left) / imageRect.Width * 100.0
            yPercent = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
            Return True
        End Function

        Public Async Sub OnWatermarkChooseImageClick(sender As Object, e As RoutedEventArgs)
            Try
                Dim vm = TryCast(DataContext, EditorViewModel)
                If vm Is Nothing Then Return
                Dim path = Await PickSingleImagePathAsync(LocalizationService.T("Wasserzeichen-Bild auswählen"))
                If Not String.IsNullOrWhiteSpace(path) Then vm.SetWatermarkImagePath(path)
            Catch ex As Exception
                ' Absicherung: eine Ausnahme in einem Async Sub landet sonst beim Dispatcher
                ' und beendet den Prozess.
                DiagnosticLogService.LogException("EditorView.OnWatermarkChooseImageClick", ex)
            End Try
        End Sub

        Public Sub OnWatermarkClearImageClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            vm.ClearWatermarkImagePath()
        End Sub

        Public Sub OnWatermarkSavePresetClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            vm.SaveCurrentWatermarkPreset()
        End Sub

        Public Sub OnWatermarkDeletePresetClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            vm.DeleteCurrentWatermarkPreset()
        End Sub

        Public Async Sub OnLoadXmpPresetClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            Try
                Dim topLevel As TopLevel = TopLevel.GetTopLevel(Me)
                If topLevel Is Nothing Then Return
                Dim files = Await FolderRootPickers.OpenFilePickerAsync(topLevel,New FilePickerOpenOptions With {
                    .Title = LocalizationService.T("XMP-Preset laden"),
                    .AllowMultiple = False,
                    .FileTypeFilter = New List(Of FilePickerFileType) From {
                        New FilePickerFileType("XMP-Preset") With {
                            .Patterns = New String() {"*.xmp", "*.XMP"}
                        }
                    }
                })
                Dim file = files?.FirstOrDefault()
                If file Is Nothing Then Return
                vm.SaveXmpPresetToSettings(file.Path.LocalPath)
                vm.ApplyXmpPreset(file.Path.LocalPath)
            Catch
            End Try
        End Sub

        Public Sub OnApplySavedXmpPresetClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim preset = TryCast(TryCast(sender, Control)?.DataContext, FerrumPix.Services.XmpPresetSettings)
            If vm Is Nothing OrElse preset Is Nothing Then Return
            vm.ApplyXmpPreset(preset.Path)
        End Sub

        Public Sub OnRemoveSavedXmpPresetClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim preset = TryCast(TryCast(sender, Control)?.DataContext, FerrumPix.Services.XmpPresetSettings)
            If vm Is Nothing OrElse preset Is Nothing Then Return
            vm.RemoveXmpPresetFromSettings(preset.Path)
            e.Handled = True
        End Sub

        Public Sub OnPanModeToggleClick(sender As Object, e As RoutedEventArgs)
            _isPanMode = Not _isPanMode
            Dim btn = Me.FindControl(Of Button)("PanModeButton")
            If btn IsNot Nothing Then
                If _isPanMode Then btn.Classes.Add("active") Else btn.Classes.Remove("active")
            End If
            ' Der Modus faengt JEDEN Klick auf der Buehne ab, und der hervorgehobene Knopf allein
            ' sagte das nicht: ein Werkzeug, das nicht reagiert, sah wie ein Fehler aus
            ' (Nutzerbefund). Deshalb Hand als Zeiger.
            UpdatePanModeCursor()
            If DiagnosticLogService.IsVerboseEnabled Then
                DiagnosticLogService.LogAlways("Editor.StagePress",
                    $"Knopf Verschieben {If(_isPanMode, "an", "aus")}: zoom={SliderToZoom(_zoomSliderValue):0}% trackpadMode={IsTrackpadMode()}")
            End If
        End Sub

        ''' Die Hand steht, solange der Modus gilt, ob per Knopf oder per LEERTASTE. Die
        ''' Mausbewegung setzt den Zeiger ohnehin bei jedem Schritt; das hier gilt fuer den Moment
        ''' des Umschaltens, in dem sich die Maus noch nicht bewegt hat.
        Private Sub UpdatePanModeCursor()
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            canvas.Cursor = If(_isPanMode, New Cursor(StandardCursorType.Hand), Nothing)
        End Sub

        Public Sub OnRulerModeToggleClick(sender As Object, e As RoutedEventArgs)
            _showRulers = Not _showRulers
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then
                vm.EditorShowRulers = _showRulers
            Else
                AppSettingsService.SaveEditorShowRulers(_showRulers)
            End If
            ApplyRulerState()
            UpdateSliderLayout()
        End Sub

        Public Sub OnGridModeToggleClick(sender As Object, e As RoutedEventArgs)
            _showGrid = Not _showGrid
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then
                vm.EditorShowGrid = _showGrid
            Else
                AppSettingsService.SaveEditorShowGrid(_showGrid)
            End If
            ApplyGridState()
            UpdateGridOverlay()
        End Sub

        ''' <summary>Eine feste Stufe der Rastergroesse aus dem Aufklapper am Rasterknopf; der Wert
        ''' steht im Tag des Knopfs.</summary>
        Public Sub OnGridSizePresetClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim size As Integer
            If vm Is Nothing OrElse Not Integer.TryParse(TryCast(TryCast(sender, Button)?.Tag, String), size) Then Return
            vm.EditorGridSize = size
            ' Die Stufe, die schon eingestellt ist, aendert die Groesse nicht und schaltete das
            ' Raster deshalb nicht ein: der Knopf wirkte bei ausgeschaltetem Raster tot.
            If Not vm.EditorShowGrid Then vm.EditorShowGrid = True
        End Sub

        ''' Für jeden Editor-Besuch wird eine neue EditorView gebaut (siehe HandleDataContextChanged) -
        ''' Lineale und Raster kämen sonst jedes Mal ausgeschaltet zurück.
        Private Sub RestoreRulerAndGridState()
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then
                _showRulers = vm.EditorShowRulers
                _showGrid = vm.EditorShowGrid
            Else
                Dim settings = AppSettingsService.Load()
                _showRulers = settings.EditorShowRulers
                _showGrid = settings.EditorShowGrid
            End If
            ApplyRulerState()
            ApplyGridState()
            UpdateGridOverlay()
        End Sub

        Private Sub ApplyRulerState()
            Dim btn = Me.FindControl(Of Button)("RulerModeButton")
            If btn IsNot Nothing Then
                If _showRulers Then btn.Classes.Add("active") Else btn.Classes.Remove("active")
            End If
            ApplyRulerVisibility()
        End Sub

        Private Sub ApplyGridState()
            Dim btn = Me.FindControl(Of Button)("GridModeButton")
            If btn IsNot Nothing Then
                If _showGrid Then btn.Classes.Add("active") Else btn.Classes.Remove("active")
            End If
            Dim overlay = Me.FindControl(Of PixelGridOverlay)("GridOverlay")
            If overlay IsNot Nothing Then overlay.IsVisible = _showGrid
        End Sub

        Public Sub OnClearGuidesClick(sender As Object, e As RoutedEventArgs)
            ClearGuides()
        End Sub

        Private Sub ApplyRulerVisibility()
            Dim topRuler = Me.FindControl(Of RulerControl)("TopRuler")
            Dim leftRuler = Me.FindControl(Of RulerControl)("LeftRuler")
            Dim corner = Me.FindControl(Of Button)("RulerCornerButton")
            If topRuler IsNot Nothing Then topRuler.IsVisible = _showRulers
            If leftRuler IsNot Nothing Then leftRuler.IsVisible = _showRulers
            If corner IsNot Nothing Then corner.IsVisible = _showRulers
        End Sub

        Private Sub ClearGuides()
            If _guidesX.Count = 0 AndAlso _guidesY.Count = 0 Then Return
            _guidesX.Clear()
            _guidesY.Clear()
            _isGuideDragging = False
            _guideDragIndex = -1
            UpdateGuideLines()
        End Sub

        Public Sub OnToggleFilmstripClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            If mainVm Is Nothing OrElse mainVm.Settings Is Nothing Then Return
            ' Bei einem neuen Bild bleibt der Filmstreifen aus - sonst schriebe der Klick die
            ' Einstellung um, ohne dass sich sichtbar etwas täte (der Knopf ist auch gesperrt).
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing AndAlso Not vm.CanToggleFilmstrip Then Return
            mainVm.Settings.EditorShowFilmstrip = Not mainVm.Settings.EditorShowFilmstrip
        End Sub

        Public Sub OnToggleBeforeAfterClick(sender As Object, e As RoutedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            If Not vm.CanShowBeforeAfter Then
                vm.SetComparisonVisibleFromUser(False)
                UpdateSliderLayout()
                Return
            End If
            vm.SetComparisonVisibleFromUser(Not vm.ShowBeforeImage)
            UpdateSliderLayout()
        End Sub

        ''' <summary>Weg eines Klicks auf einen Pfeil der Werkzeugleiste: eine Zeile, also ein Knopf
        ''' (36) samt Abstand (2).</summary>
        Private Const ToolSidebarScrollStep As Double = 38.0

        ''' <summary>Die Werkzeugleiste hat keine Bildlaufleiste. Feuert bei jeder Änderung von
        ''' Versatz, Inhaltshöhe und Sichthöhe, also auch beim ersten Layout und beim Ändern der
        ''' Fensterhöhe.</summary>
        Private Sub OnToolSidebarScrollChanged(sender As Object, e As ScrollChangedEventArgs)
            UpdateToolSidebarScrollArrows()
        End Sub

        ''' <summary>Ein Pfeil steht nur, solange in seine Richtung mindestens ein halber Punkt zu
        ''' scrollen bleibt. Die Pfeile liegen über der Liste und nehmen ihr keine Höhe, die
        ''' Sichthöhe hängt also nicht davon ab, ob sie stehen.</summary>
        Private Sub UpdateToolSidebarScrollArrows()
            Dim viewer = Me.FindControl(Of ScrollViewer)("ToolSidebarScrollViewer")
            Dim up = Me.FindControl(Of RepeatButton)("ToolSidebarScrollUp")
            Dim down = Me.FindControl(Of RepeatButton)("ToolSidebarScrollDown")
            If viewer Is Nothing OrElse up Is Nothing OrElse down Is Nothing Then Return
            Dim remaining = viewer.Extent.Height - viewer.Viewport.Height - viewer.Offset.Y
            up.IsVisible = viewer.Offset.Y >= 0.5
            down.IsVisible = remaining >= 0.5
        End Sub

        Private Sub OnToolSidebarScrollUpClick(sender As Object, e As RoutedEventArgs)
            ScrollToolSidebarBy(-ToolSidebarScrollStep)
        End Sub

        Private Sub OnToolSidebarScrollDownClick(sender As Object, e As RoutedEventArgs)
            ScrollToolSidebarBy(ToolSidebarScrollStep)
        End Sub

        Private Sub ScrollToolSidebarBy(delta As Double)
            Dim viewer = Me.FindControl(Of ScrollViewer)("ToolSidebarScrollViewer")
            If viewer Is Nothing Then Return
            Dim maximum = Math.Max(0.0, viewer.Extent.Height - viewer.Viewport.Height)
            viewer.Offset = New Vector(viewer.Offset.X, Math.Clamp(viewer.Offset.Y + delta, 0.0, maximum))
        End Sub

        ''' <summary>Ein Flyout entsteht erst beim Oeffnen aus seinem Template und ist beim
        ''' einmaligen Durchlauf ueber das Fenster noch nicht da. Ohne diesen Einstieg bliebe sein
        ''' Inhalt in der Ausgangssprache stehen, waehrend die uebrige Oberflaeche umgeschaltet
        ''' hat.</summary>
        Private Sub OnLocalizedFlyoutOpened(sender As Object, e As EventArgs)
            LocalizeFlyoutContent(sender)
        End Sub

        ''' <summary>Quelle der Vorher-Seite: der eigene Decode. Kein UpdateSliderLayout - der
        ''' Teiler steht, wo er steht, es wechselt nur, was links davon gezeigt wird.</summary>
        Private _stageHeaderFitQueued As Boolean = False

        ''' <summary>Gesammelt nach dem Layoutdurchgang: die Groessenmeldungen kommen mitten aus ihm,
        ''' und eine Sichtbarkeitsaenderung dort loeste den naechsten aus.</summary>
        Private Sub QueueStageHeaderLabelsFit()
            If _stageHeaderFitQueued Then Return
            _stageHeaderFitQueued = True
            Dispatcher.UIThread.Post(Sub()
                                         _stageHeaderFitQueued = False
                                         UpdateStageHeaderLabelsFit()
                                         UpdateFooterStatusFit()
                                     End Sub, DispatcherPriority.Background)
        End Sub

        ''' <summary>Der Status rechts in der Fusszeile darf bis an die mittige Zoom-Gruppe heran.
        ''' Eine feste Hoechstbreite (320) schnitt "RAW entwickelt ..." ab, waehrend daneben reichlich
        ''' Platz war; ohne Grenze liefe ein langer Status ("Gespeichert als ...") unter die Gruppe.
        '''
        ''' Gemessen wird am ersten Stern: der Status steht rechtsbuendig davor, seine rechte Kante
        ''' liegt also fest, gleich wie lang er ist und ob er gerade gezeigt wird. Die Zoom-Gruppe
        ''' liegt als eigenes Element ueber der Fusszeile, verglichen wird in Koordinaten der Ansicht.</summary>
        Private Sub UpdateFooterStatusFit()
            Dim status = Me.FindControl(Of TextBlock)("FooterStatusTextBlock")
            Dim firstStar = Me.FindControl(Of Control)("FooterFirstStarButton")
            Dim zoom = Me.FindControl(Of Control)("StageFooterButtons")
            If status Is Nothing OrElse firstStar Is Nothing OrElse zoom Is Nothing Then Return
            If firstStar.Bounds.Width <= 0 OrElse zoom.Bounds.Width <= 0 Then Return
            Dim starOrigin = Avalonia.VisualExtensions.TranslatePoint(firstStar, New Avalonia.Point(0, 0), Me)
            Dim zoomOrigin = Avalonia.VisualExtensions.TranslatePoint(zoom, New Avalonia.Point(0, 0), Me)
            If Not starOrigin.HasValue OrElse Not zoomOrigin.HasValue Then Return

            Const gap As Double = 16
            Dim parentSpacing = If(TryCast(status.Parent, StackPanel)?.Spacing, 0.0)
            Dim statusRight = starOrigin.Value.X - status.Margin.Right - parentSpacing
            Dim zoomRight = zoomOrigin.Value.X + zoom.Bounds.Width
            ' Liegt die Gruppe gar nicht links davon (Buehne rechts, schmales Fenster), bleibt ein
            ' kleiner Rest statt nichts; der Text wird dann abgeschnitten wie bisher.
            Dim available = Math.Max(80.0, statusRight - zoomRight - gap)
            If Math.Abs(available - status.MaxWidth) < 1.0 Then Return
            status.MaxWidth = available
        End Sub

        ''' <summary>Setzt die mittlere Gruppe der Leiste so, dass sie die linke und die rechte nie
        ''' ueberdeckt. Der Reihe nach: mittig ueber der Buehne, wenn es dort passt; sonst nach rechts
        ''' geschoben, solange rechts noch Platz ist; und erst wenn auch das nicht reicht, ohne
        ''' Beschriftungen. Links waechst die Leiste um die Ausrichten-Knoepfe, sobald eine Ebene
        ''' markiert ist, und rechts steht meist reichlich Luft - die Beschriftungen gleich
        ''' wegzunehmen hiesse, Platz zu verschenken.
        '''
        ''' <para>Gerechnet wird mit BEIDEN Breiten, mit und ohne Beschriftungen, unabhaengig davon,
        ''' was gerade gezeigt wird: aus der gezeigten Breite allein schaltete es hin und her - ohne
        ''' Text passt es, also Text an, mit Text passt es nicht, also wieder aus.</para>
        '''
        ''' <para>Verschoben wird ueber eine RenderTransform. Sie aendert das Layout nicht und kann
        ''' deshalb keinen neuen Durchgang ausloesen, der wieder hierher fuehrt. Die Mitte liegt als
        ''' eigenes Element ueber der Leiste; verglichen wird in Koordinaten der Ansicht.</para></summary>
        Private Sub UpdateStageHeaderLabelsFit()
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim left = Me.FindControl(Of Control)("ToolbarLeftButtons")
            Dim right = Me.FindControl(Of Control)("ToolbarRightButtons")
            Dim middle = Me.FindControl(Of StackPanel)("StageHeaderButtons")
            If vm Is Nothing OrElse left Is Nothing OrElse right Is Nothing OrElse middle Is Nothing Then Return
            If middle.Bounds.Width <= 0 Then Return
            Dim leftOrigin = Avalonia.VisualExtensions.TranslatePoint(left, New Avalonia.Point(0, 0), Me)
            Dim rightOrigin = Avalonia.VisualExtensions.TranslatePoint(right, New Avalonia.Point(0, 0), Me)
            Dim middleOrigin = Avalonia.VisualExtensions.TranslatePoint(middle, New Avalonia.Point(0, 0), Me)
            If Not leftOrigin.HasValue OrElse Not rightOrigin.HasValue OrElse Not middleOrigin.HasValue Then Return

            ' Die Breite aller Beschriftungen samt ihrem Abstand zum Symbol, gemessen an einer
            ' Abschrift - eine ausgeblendete Beschriftung misst sich selbst mit null.
            ' Eine SICHTBARE Beschriftung misst sich selbst - die Abschrift erbt Stil und Schrift
            ' nicht vollstaendig und lag dort deutlich daneben (160 gegen 118 Punkt fuer dieselbe
            ' Gruppe). Nur eine ausgeblendete braucht die Abschrift.
            Dim labelsWidth = 0.0
            For Each label In middle.GetVisualDescendants().OfType(Of TextBlock)().
                                     Where(Function(t) t.Classes.Contains("stage-header-label"))
                Dim labelWidth As Double
                If label.IsVisible AndAlso label.Bounds.Width > 0 Then
                    labelWidth = label.Bounds.Width
                Else
                    Dim probe As New TextBlock With {.Text = label.Text, .FontSize = label.FontSize,
                                                     .FontFamily = label.FontFamily, .FontWeight = label.FontWeight}
                    probe.Measure(Size.Infinity)
                    labelWidth = probe.DesiredSize.Width
                End If
                labelsWidth += labelWidth + If(TryCast(label.Parent, StackPanel)?.Spacing, 0.0)
            Next
            Dim labelsShown = middle.GetVisualDescendants().OfType(Of TextBlock)().
                                     Any(Function(t) t.Classes.Contains("stage-header-label") AndAlso t.IsVisible)
            Dim compactWidth = If(labelsShown, middle.Bounds.Width - labelsWidth, middle.Bounds.Width)
            Dim fullWidth = compactWidth + labelsWidth

            Const gap As Double = 12
            ' Die Mitte OHNE die eigene Verschiebung: TranslatePoint rechnet sie mit ein.
            Dim center = middleOrigin.Value.X - _stageHeaderOffset + middle.Bounds.Width / 2.0
            Dim leftEdge = leftOrigin.Value.X + left.Bounds.Width + gap
            Dim rightEdge = rightOrigin.Value.X - gap

            Dim withLabels = vm.AreToolbarLabelsVisible AndAlso rightEdge - leftEdge >= fullWidth
            vm.StageHeaderLabelsFit = withLabels
            Dim width = If(withLabels, fullWidth, compactWidth)
            Dim naturalLeft = center - width / 2.0
            Dim placedLeft = Math.Max(leftEdge, Math.Min(naturalLeft, rightEdge - width))
            Dim offset = placedLeft - naturalLeft
            If Math.Abs(offset - _stageHeaderOffset) < 0.5 Then Return
            _stageHeaderOffset = offset
            middle.RenderTransform = If(Math.Abs(offset) < 0.5, Nothing, New TranslateTransform(offset, 0))
        End Sub

        Private _stageHeaderOffset As Double = 0

        Public Sub OnCompareSourceOwnClick(sender As Object, e As RoutedEventArgs)
            SetCompareSource(sender, e, cameraJpeg:=False)
        End Sub

        ''' <summary>Quelle der Vorher-Seite: das von der Kamera eingebettete JPEG.</summary>
        Public Sub OnCompareSourceCameraClick(sender As Object, e As RoutedEventArgs)
            SetCompareSource(sender, e, cameraJpeg:=True)
        End Sub

        Private Sub SetCompareSource(sender As Object, e As RoutedEventArgs, cameraJpeg As Boolean)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If button Is Nothing OrElse vm Is Nothing Then Return
            If Not cameraJpeg OrElse vm.CanCompareWithCameraJpeg Then vm.CompareWithCameraJpeg = cameraJpeg
            ' "Eigene Entwicklung" nimmt auch eine gewählte Variante zurück.
            If Not cameraJpeg Then vm.CompareVariantId = Nothing
            ' Der Aufklapper bliebe sonst offen stehen und verdeckte genau das Bild, dessen
            ' Vorher-Seite gerade gewechselt hat.
            FlyoutHelpers.CloseContainingFlyout(button)
            e.Handled = True
        End Sub

        ''' <summary>Quelle der Vorher-Seite: der gespeicherte Stand einer Variante derselben Datei.</summary>
        Public Sub OnCompareSourceVariantClick(sender As Object, e As RoutedEventArgs)
            Dim button = TryCast(sender, Button)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim choice = TryCast(button?.DataContext, EditorViewModel.ComparisonVariantChoice)
            If button Is Nothing OrElse vm Is Nothing OrElse choice Is Nothing Then Return
            vm.CompareVariantId = choice.Id
            FlyoutHelpers.CloseContainingFlyout(button)
            e.Handled = True
        End Sub

        Public Sub OnCanvasWheelZoom(sender As Object, e As PointerWheelEventArgs)
            Dim canvas = TryCast(sender, Canvas)
            If canvas Is Nothing Then Return
            Dim sourceCtrl = TryCast(e.Source, Control)
            If sourceCtrl Is Nothing Then Return
            Dim current = sourceCtrl
            Dim isInsideCanvas As Boolean = False
            While current IsNot Nothing
                If Object.ReferenceEquals(current, canvas) Then
                    isInsideCanvas = True
                    Exit While
                End If
                current = TryCast(current.Parent, Control)
            End While
            If Not isInsideCanvas Then Return
            ' Der Knopf in der Fusszeile: ueber dem Bild tut das Rad nichts, weder Zoomen noch
            ' Blaettern noch Werkzeuggroesse.
            If ImageWheelLock.IsEditorDisabled Then
                e.Handled = True
                Return
            End If
            If IsTrackpadMode() AndAlso Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) AndAlso e.Delta.X <> 0 Then
                Dim navigationVm = TryCast(DataContext, EditorViewModel)
                navigationVm?.NavigateByWheel(e.Delta.X)
                e.Handled = True
                Return
            End If
            If e.Delta.Y = 0 Then Return
            Dim pointerPoint = e.GetCurrentPoint(canvas)
            ' Das Mausrad über dem Bild zoomt IMMER - vorher nur mit gedrückter rechter Maustaste
            ' oder Strg. Die rechte Maustaste bleibt zusätzlich als Zoom-beim-Schwenken unterstützt
            ' (siehe Pan-Neuverankerung unten).
            '
            ' AUSGENOMMEN PINSEL, RADIERER, RETUSCHE UND MASKENPINSEL. Zoomen heisst hier ZOOMEN AUF DEN ZEIGER, und das
            ' verschiebt den sichtbaren Ausschnitt - genau das darf beim Malen nicht passieren. Wer
            ' in einen Ausschnitt hineingezoomt hat und dort arbeitet, verliert sonst mitten im
            ' Strich die Stelle, an der er gerade ist. Verschoben wird bewusst: über den Knopf
            ' "Verschieben", mit der Leertaste oder mit gedrückter rechter Maustaste.
            '
            ' Stattdessen ändert das Rad die WERKZEUGGRÖSSE - dieselbe Wirkung wie die Tasten [ und
            ' ], und die naheliegendste Bedeutung des Rades, solange ein Werkzeug mit Radius aktiv
            ' ist. Mit STRG zoomt es weiterhin, für den Fall, dass man beim Malen doch näher ran will.
            ' NICHT waehrend eines Schwenks: mit gedrueckter rechter Maustaste zoomt das Rad seit
            ' jeher, und genau diese Kombination ist das Werkzeug fuer "naeher ran an genau diese
            ' Stelle". Wer schwenkt, will nicht die Pinselgroesse aendern.
            Dim toolVm = TryCast(DataContext, EditorViewModel)
            If toolVm IsNot Nothing AndAlso Not e.KeyModifiers.HasFlag(KeyModifiers.Control) AndAlso
               Not _isPanDragging AndAlso Not pointerPoint.Properties.IsRightButtonPressed AndAlso
               (toolVm.CurrentTool = EditorTool.Draw OrElse toolVm.CurrentTool = EditorTool.Retouch OrElse
                IsMaskBrushActive(toolVm) OrElse ShowsLiquify(toolVm)) Then
                AdjustActiveToolSize(toolVm, If(e.Delta.Y > 0, 1, -1))
                e.Handled = True
                Return
            End If

            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.ActiveZoomPreset = ZoomPresetMode.Manual
            Dim anchor = e.GetPosition(canvas)
            SetZoomAtCanvasPoint(_zoomSliderValue + If(e.Delta.Y > 0, 6.0, -6.0), anchor)
            ' Rad-Zoom bei GEDRUECKTER rechter Maustaste: das Zoomen hat _panX/_panY (Anker-Korrektur)
            ' veraendert, die beim Pointer-Down gemerkte Pan-Basis ist damit veraltet. Ohne Neu-Verankern
            ' springt die Ansicht beim anschliessenden Ziehen auf den Stand VOR dem Zoomen zurueck
            ' (typisch: Bildmitte). Deshalb die Drag-Basis auf JETZT setzen.
            If _isPanDragging Then
                _panStartX = anchor.X
                _panStartY = anchor.Y
                _panStartOffsetX = _panX
                _panStartOffsetY = _panY
            End If
            e.Handled = True
        End Sub

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
            _filmstripController = New FilmstripInteractionController(Me, New ViewportThumbnailTracker(),
                Function() TryCast(DataContext, EditorViewModel)?.FilmstripItems,
                Function() If(TryCast(DataContext, EditorViewModel) Is Nothing, -1, TryCast(DataContext, EditorViewModel).CurrentFilmstripIndex))
            _filmstripController.KeepSelectionCentered = Function()
                                                             Dim editorVm = TryCast(DataContext, EditorViewModel)
                                                             Return editorVm IsNot Nothing AndAlso editorVm.FilmstripKeepSelectionCentered
                                                         End Function
            AddHandler DataContextChanged, AddressOf HandleDataContextChanged
            ContextMenuAttachment.Attach(Me.FindControl(Of Grid)("EditorRootGrid"), AddressOf OnContextRequested)
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf OnEditorKeyDownTunnel, RoutingStrategies.Tunnel)
            Me.AddHandler(InputElement.KeyUpEvent, AddressOf OnKeyUp, RoutingStrategies.Tunnel)
            ' Kompaktmodus: die Gruppen der Anpassungen klappen einzeln auf (OnCompactGroupExpanding).
            Me.AddHandler(Expander.ExpandingEvent, AddressOf OnCompactGroupExpanding, RoutingStrategies.Bubble)
            Me.AddHandler(Expander.CollapsingEvent, AddressOf OnCompactGroupCollapsing, RoutingStrategies.Bubble)
            ' Jede aufgeklappte Gruppe der Bearbeitungsspalte rueckt ins Bild, auch ohne Kompaktmodus.
            Me.AddHandler(Expander.ExpandingEvent, AddressOf OnAdjustmentGroupExpanding, RoutingStrategies.Bubble)
            Me.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf StopFollowingOpenedGroup, RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerPressedEvent, AddressOf StopFollowingOpenedGroup, RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf StopFollowingOpenedGroup, RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Der eigene Zug aus dem Filmstreifen: die Ansicht haelt den Zeigergriff, also kommen
            ' Bewegung, Griffverlust und ESC hier an.
            Me.AddHandler(InputElement.PointerMovedEvent, AddressOf OnFilmstripCustomDragMoved,
                          RoutingStrategies.Bubble, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerCaptureLostEvent, AddressOf OnFilmstripCustomDragCaptureLost,
                          RoutingStrategies.Bubble, handledEventsToo:=True)
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf OnFilmstripCustomDragKeyDown,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Der Tunnel sieht Pointer auch dann, wenn RoundSlider sie fuer seinen eigenen Zug
            ' behandelt. Der Zoom-Regler ist reine Ansicht und bleibt davon ausgeschlossen.
            Me.AddHandler(InputElement.PointerPressedEvent, AddressOf OnRoundSliderPreviewPressed,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerPressedEvent, AddressOf OnPointerPressedReleaseInputFocus,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            InstallChoiceFocusReturn()
            ' Jeder Druck auf der Buehne merkt den Stand, auf den ESC zurueckfuehrt
            ' (EditorViewGestureCancel.vb).
            Me.AddHandler(InputElement.PointerPressedEvent, AddressOf OnStageGesturePressed,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnStageGestureReleased,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerReleasedEvent, AddressOf OnRoundSliderPreviewReleased,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.PointerCaptureLostEvent, AddressOf OnRoundSliderPreviewCaptureLost,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Der Rechtsklick-Vergleich an einem Regler: gleich das fertige Bild, siehe
            ' EditorViewModel.PresentCompareSwitch.
            Me.AddHandler(RoundSlider.CompareToggledEvent, AddressOf OnRoundSliderCompareToggled,
                          RoutingStrategies.Bubble, handledEventsToo:=True)
            ' RAD UND ZAHLENFELD HABEN KEIN LOSLASSEN. Sie aendern den Wert in kurzer Folge wie ein
            ' Zug, hingen aber an keinem Druecken - und liefen deshalb weiter in voller
            ' Vorschauaufloesung (Nutzerbefund). Beide melden ihren Schritt; beendet wird
            ' der Lauf ueber eine Pause, siehe EditorViewModel.NoteSliderStepPreview.
            Me.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf OnSliderStepWheel,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            Me.AddHandler(InputElement.KeyDownEvent, AddressOf OnSliderStepKeyDown,
                          RoutingStrategies.Tunnel, handledEventsToo:=True)
            ' Tunnel direkt auf dem Text-Overlay-Editor: siehe OnTextOverlayEditorKeyDown.
            Me.FindControl(Of TextBox)("TextOverlayEditor")?.AddHandler(InputElement.KeyDownEvent, AddressOf OnTextOverlayEditorKeyDown, RoutingStrategies.Tunnel)
            ' Ausrichten mit Linie: auf dem HINWEG, damit der Zuschnittrahmen, der im selben Canvas
            ' liegt und jeden Klick fuer sich nimmt, den Zug nicht zuerst bekommt.
            Me.FindControl(Of Canvas)("PreviewCanvas")?.AddHandler(InputElement.PointerPressedEvent, AddressOf OnStraightenLinePointerPressed, RoutingStrategies.Tunnel)
            AddHandler Loaded, Sub(s, e)
                ' Die Symbolgalerie ("Formen und Symbole") enthält mehrere tausend SVGs. Sie werden hier
                ' einmalig im Hintergrund geparst, damit das Aufklappen später nicht ruckelt.
                Dim ignored = SvgIcon.PreloadIconsAsync()
                RestoreRulerAndGridState()
                UpdateSliderLayout()
                UpdateInfoSidebarLayoutState()
                UpdateLayersPanelLayout()
                UpdateAdjustmentsPanelSide()
                ' Das spaete Aufklappen der Leiste haengt am Zeiger. Die Anmeldung kommt hierher und
                ' nicht ins XAML, weil dasselbe Paar auch im Rest der Ansicht so angemeldet wird.
                Dim leiste = Me.FindControl(Of Border)("ToolSelectorBorder")
                If leiste IsNot Nothing Then
                    Const alleWege As RoutingStrategies =
                        RoutingStrategies.Direct Or RoutingStrategies.Tunnel Or RoutingStrategies.Bubble
                    leiste.AddHandler(InputElement.PointerEnteredEvent, AddressOf OnToolSelectorPointerEntered,
                                      alleWege, handledEventsToo:=True)
                    leiste.AddHandler(InputElement.PointerExitedEvent, AddressOf OnToolSelectorPointerExited,
                                      alleWege, handledEventsToo:=True)
                End If
                UpdateCompactGroups(force:=True)
                ' Die mittlere Gruppe der Leiste muss neu pruefen, ob ihre Beschriftungen passen,
                ' sobald sich eine der drei Gruppen oder die Ansicht selbst in der Breite aendert.
                ' Dazu die Zoom-Gruppe der Fusszeile, an der der Status endet.
                For Each groupName In {"ToolbarLeftButtons", "ToolbarRightButtons", "StageHeaderButtons", "PreviewCanvas", "StageFooterButtons"}
                    Dim group = Me.FindControl(Of Control)(groupName)
                    If group IsNot Nothing Then AddHandler group.SizeChanged, Sub(sender, args) QueueStageHeaderLabelsFit()
                Next
                AddHandler Me.SizeChanged, Sub(sender, args) QueueStageHeaderLabelsFit()
                QueueStageHeaderLabelsFit()
                Dim filmstrip = Me.FindControl(Of ListBox)("FilmstripListBox")
                _filmstripController.AttachTo(filmstrip)
                If filmstrip IsNot Nothing Then
                    filmstrip.AddHandler(InputElement.PointerWheelChangedEvent, AddressOf OnFilmstripWheelChanged, Avalonia.Interactivity.RoutingStrategies.Tunnel)
                End If
                _filmstripController.QueueThumbnailRefresh()
                Dispatcher.UIThread.Post(Sub() _filmstripController.RefreshThumbnails(), DispatcherPriority.Background)
                Dim zs = Me.FindControl(Of StageZoomBar)("EditorZoomBar")?.Slider
                If zs IsNot Nothing Then
                    AddHandler zs.PropertyChanged, Sub(sender As Object, args As Avalonia.AvaloniaPropertyChangedEventArgs)
                                                       If _ignoreSliderChange Then Return
                                                       If args.Property = RoundSlider.ValueProperty Then
                                                           Dim sliderVm = TryCast(DataContext, EditorViewModel)
                                                           If sliderVm IsNot Nothing Then sliderVm.ActiveZoomPreset = ZoomPresetMode.Manual
                                                           _zoomSliderValue = zs.Value
                                                           UpdateSliderLayout()
                                                           UpdateZoomDisplay()
                                                       End If
                                                   End Sub
                End If
            End Sub
        End Sub

        ''' <summary>Was dieser Regler fuer die Vorschau bedeutet.</summary>
        Private Enum SliderKind
            ''' Keine Bildkorrektur - Werkzeug- oder Objektregler. Die Live-Vorschau bleibt aus.
            None = 0
            ''' Bildkorrektur, deren Wirkung NICHT am Bildmassstab haengt.
            Adjustment = 1
            ''' Bildkorrektur, die in Bildpunkten rechnet.
            ScaleSensitive = 2
        End Enum

        ''' <summary>Der Wertgeber, zu dem dieses Ereignis gehoert: der Regler selbst oder das
        ''' Zahlenfeld daneben. Ein Rad- oder Tastenereignis kommt aus dessen INNEREN Teilen,
        ''' deshalb wird von der Quelle aufwaerts gesucht - mit harter Grenze, wie jeder Elternpfad
        ''' in diesem Programm.
        '''
        ''' DIE GRENZE IST GEMESSEN UND NICHT GESCHAETZT: unter dem Zeiger liegt beim Zahlenfeld
        ''' nicht das Feld, sondern der Textblock TIEF in seiner Vorlage - dreiundzwanzig Ebenen
        ''' darunter (Zahlenfeld, Drehknopf, Textfeld und deren Bildlauf bringen jeder mehrere mit).
        ''' Eine erste Fassung stand bei zwoelf, und genau daran blieb das Rad ueber dem Zahlenfeld
        ''' zaeh, waehrend es ueber dem Regler schon flott war (Nutzerbefund). Vierundsechzig
        ''' laesst Luft fuer eine tiefere Vorlage und bleibt eine Grenze; der Weg kostet nichts.</summary>
        Private Const SliderValueControlSearchDepth As Integer = 64

        Private Shared Function FindSliderValueControl(source As Object) As Control
            Dim control = TryCast(source, Control)
            If control Is Nothing Then Return Nothing
            If TypeOf control Is RoundSlider OrElse TypeOf control Is SliderValueUpDown Then Return control
            Dim depth = 0
            For Each ancestor In control.GetVisualAncestors()
                depth += 1
                If depth > SliderValueControlSearchDepth Then Exit For
                If TypeOf ancestor Is RoundSlider OrElse TypeOf ancestor Is SliderValueUpDown Then
                    Return TryCast(ancestor, Control)
                End If
            Next
            Return Nothing
        End Function

        ''' <summary>Eine WEISSLISTE der Korrektur-Panels, keine Ausnahme fuer den Zoom-Regler.
        '''
        ''' <para>Vorher galt "jeder RoundSlider ausser dem Zoom", und damit starteten auch reine
        ''' Werkzeug- und Objektregler den Aufbau der verkleinerten Quelle und erzwangen beim
        ''' Loslassen einen vollen Render - die Pinselgroesse der Auswahl, die Griffe des Rahmens,
        ''' die Eigenschaften eines Objekts. Die aendern gar keine Bildkorrektur; die Last war
        ''' umsonst, und waehrend des Zugs konnte die Vorschau kurz weicher werden.</para>
        '''
        ''' <para>Panelweise und nicht reglerweise: eine Liste einzelner Regler wuerde beim
        ''' naechsten neuen Regler still falsch. Wer ein Korrektur-Panel hinzufuegt, traegt es
        ''' hier ein - sonst bleibt seine Vorschau beim alten, langsameren Verhalten, was der
        ''' harmlose Fehler von beiden ist.</para></summary>
        Private Function ClassifySlider(source As Object) As SliderKind
            ' Die Tonwertkurve ist kein RoundSlider, aber dieselbe Sache: sie rechnet je Bildpunkt.
            If TypeOf source Is CurveEditor Then Return SliderKind.Adjustment
            ' Das Zahlenfeld zaehlt mit: es steht neben demselben Regler, aendert denselben Wert und
            ' war ueber Rad und Pfeile genauso zaeh.
            Dim slider = FindSliderValueControl(source)
            If slider Is Nothing Then Return SliderKind.None
            ' MASSSTABSABHAENGIG zuerst, denn ein Panel kann nur eines von beidem sein: Schaerfe,
            ' Rauschen, Klarheit/Struktur/Staub-Kratzer, Koernung, Bokeh und die Objektivkorrektur
            ' rechnen in BILDPUNKTEN. Verkleinert man die Quelle, wirkt derselbe Reglerwert auf
            ' einen anderen Bildausschnitt, und die Vorschau zeigt etwas anderes als das Ergebnis.
            ' Ein groesserer Zwischenwert half nicht, auch 2304 war noch verfaelschend - "gross genug"
            ' gibt es hier nicht, nur die Vorschauaufloesung selbst.
            '
            ' Danach die uebrigen Korrekturen: Licht, Farbe, Farbmischer, Farbgradierung,
            ' Kalibrierung, Kanalmixer, Verlaufsumsetzung, Tontrennung, Schwellenwert, Filmnegativ,
            ' Filter und LUT rechnen je Bildpunkt, ein verkleinertes Bild zeigt dasselbe Ergebnis
            ' mit weniger Punkten. Die Tonwertkurve gehoert dazu, wird aber oben ueber ihren
            ' eigenen Typ erkannt.
            For Each ancestor In slider.GetVisualAncestors()
                If TypeOf ancestor Is SharpnessPanel OrElse TypeOf ancestor Is NoisePanel OrElse
                   TypeOf ancestor Is DetailsPanel OrElse TypeOf ancestor Is EffectsPanel OrElse
                   TypeOf ancestor Is VignettePanel OrElse
                   TypeOf ancestor Is BokehPanel OrElse TypeOf ancestor Is LensCorrectionPanel OrElse
                   TypeOf ancestor Is ExtensionsPanel Then
                    ' DIE ERWEITERUNGEN gehoeren hierher, weil niemand weiss, ob ihr Shader in
                    ' Bildpunkten rechnet (ein Radius in Punkten etwa): dann volle Groesse. Ohne den
                    ' Eintrag liefen sie ganz ohne Zugmodus, der Render wartete auf eine Pause, und
                    ' zwischen Regler und Bild lagen bis zu 2,4 s bei einem Render von 42 ms.
                    Return SliderKind.ScaleSensitive
                End If
                If TypeOf ancestor Is LightPanel OrElse TypeOf ancestor Is ColorPanel OrElse
                   TypeOf ancestor Is HslPanel OrElse TypeOf ancestor Is ColorGradingPanel OrElse
                   TypeOf ancestor Is CalibrationPanel OrElse TypeOf ancestor Is FilmNegativePanel OrElse
                   TypeOf ancestor Is FilterPanel OrElse TypeOf ancestor Is LutPresetPanel OrElse
                   TypeOf ancestor Is ChannelMixerPanel OrElse TypeOf ancestor Is GradientMapPanel OrElse
                   TypeOf ancestor Is PosterizePanel OrElse TypeOf ancestor Is ThresholdPanel OrElse
                   TypeOf ancestor Is RotatePanel Then
                    ' DAS AUSRICHTEN GEHOERT HIERHER, auch wenn es keine Farbkorrektur ist: es dreht
                    ' den Bildinhalt, und ein verkleinertes Bild um denselben Winkel gedreht zeigt
                    ' dasselbe, nur mit weniger Punkten - genau das Merkmal dieser Gruppe. Am
                    ' Bildmassstab haengt daran nichts. Ohne den Eintrag lief JEDER
                    ' 90-Millisekunden-Schritt des Zuges auf der vollen Vorschauaufloesung
                    ' (mindestens 2560, auf grossen Bildschirmen mehr) durch die ganze Kette, und
                    ' der Regler fuehlte sich zaeh an (Nutzerbefund). Das Loslassen zieht
                    ' wie ueberall in voller Vorschauaufloesung nach.
                    Return SliderKind.Adjustment
                End If
            Next
            Return SliderKind.None
        End Function


        ''' <summary>Welche Bedienelemente einen Zug klammern, aus dem GENAU EIN Schritt in der
        ''' Historie wird.
        '''
        ''' Das ist eine andere Frage als die von <see cref="ClassifySlider"/>: dort geht es um die
        ''' Vorschauaufloesung waehrend des Zuges, hier um Rueckgaengig und Historie. Deshalb zaehlen
        ''' hier ALLE Wertgeber des Editors - auch die der Objektpanels, die keine schnellere
        ''' Vorschau brauchen. Wo nichts Sicherbares passiert (Pinselgroesse), entsteht auch kein
        ''' Schritt; der Zug bleibt dann folgenlos.
        '''
        ''' Ausgenommen ist der Zoom-Regler: er ist reine Ansicht.</summary>
        Private Function IsUndoGestureSource(source As Object) As Boolean
            If TypeOf source Is CurveEditor OrElse TypeOf source Is ColorWheel OrElse
               TypeOf source Is ColorGradeWheel Then Return True
            Dim slider = TryCast(source, RoundSlider)
            If slider Is Nothing Then Return False
            Return Not String.Equals(slider.Name, "EditorZoomSlider", StringComparison.Ordinal)
        End Function

        Private Sub OnRoundSliderPreviewPressed(sender As Object, e As PointerPressedEventArgs)
            Dim control = TryCast(e.Source, InputElement)
            If control Is Nothing OrElse Not e.GetCurrentPoint(control).Properties.IsLeftButtonPressed Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            ' EIN ZUG = EIN SCHRITT, und zwar erst beim Loslassen - siehe BeginSliderUndoGesture.
            If IsUndoGestureSource(e.Source) Then vm.BeginSliderUndoGesture()
            Dim art = ClassifySlider(e.Source)
            If art = SliderKind.None Then Return
            vm.BeginSliderPreviewDrag(scaleSensitive:=(art = SliderKind.ScaleSensitive))
        End Sub

        ''' <summary>Ein Radschritt ueber einem Korrekturregler oder seinem Zahlenfeld.</summary>
        Private Sub OnSliderStepWheel(sender As Object, e As PointerWheelEventArgs)
            ' Rollt gerade das Panel, nimmt der Regler den Schritt nicht (WheelScrollLatch), und
            ' eine verkleinerte Vorschau samt vollem Neuaufbau danach waere vergeblich.
            If WheelScrollLatch.PassesThrough(TryCast(e.Source, Visual), e) Then Return
            NoteSliderStep(e.Source)
        End Sub

        ''' <summary>Die Pfeile im Zahlenfeld eines Korrekturreglers. Andere Tasten gehen leer aus:
        ''' die Einteilung kennt nur Wertgeber, und wo keiner unter dem Zeiger liegt, passiert
        ''' nichts.</summary>
        Private Sub OnSliderStepKeyDown(sender As Object, e As KeyEventArgs)
            Select Case e.Key
                Case Key.Up, Key.Down, Key.PageUp, Key.PageDown
                    NoteSliderStep(e.Source)
            End Select
        End Sub

        Private Sub NoteSliderStep(source As Object)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            Dim art = ClassifySlider(source)
            If art = SliderKind.None Then Return
            vm.NoteSliderStepPreview(scaleSensitive:=(art = SliderKind.ScaleSensitive))
        End Sub

        Private Sub OnRoundSliderPreviewReleased(sender As Object, e As PointerReleasedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            If IsUndoGestureSource(e.Source) Then vm.EndSliderUndoGesture()
            If ClassifySlider(e.Source) = SliderKind.None Then Return
            vm.EndSliderPreviewDrag()
        End Sub

        ''' <summary>Ein Regler hat seinen Einzelvergleich umgeschaltet. Steckt der Wert in der
        ''' RAW-Stufe (Belichtung, Lichter), zeigt die Vorschau das fertige Bild in einem Lauf statt
        ''' erst des Vorgriffs; sonst geschieht hier nichts.</summary>
        Private Sub OnRoundSliderCompareToggled(sender As Object, e As RoutedEventArgs)
            TryCast(DataContext, EditorViewModel)?.PresentCompareSwitch()
        End Sub

        Private Sub OnRoundSliderPreviewCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            ' AUCH OHNE LOSLASSEN: geht der Zeigerfang verloren (Stift abgehoben, Aufklappfenster),
            ' ist der Zug zu Ende und sein Schritt gehoert in die Historie.
            If IsUndoGestureSource(e.Source) Then vm.EndSliderUndoGesture()
            If ClassifySlider(e.Source) = SliderKind.None Then Return
            vm.EndSliderPreviewDrag()
        End Sub

        ''' <summary>Fenster-Tunnel: diese Kürzel müssen auch dann noch greifen, wenn zuvor ein
        ''' Overlay-Dialog den Fokus hatte - die View-Kürzel sind danach tot.</summary>
        Private Sub OnEditorKeyDownTunnel(sender As Object, e As KeyEventArgs)
            If e.Handled Then Return
            Dim tunnelVm = TryCast(DataContext, EditorViewModel)

            ' ESC MITTEN IM ZUG verwirft genau diesen Zug, vor jeder anderen Bedeutung der Taste.
            If e.Key = Key.Escape AndAlso CancelGestureOnEscape(tunnelVm) Then
                e.Handled = True
                Return
            End If

            ' "Neues Bild" liegt in dieser Ansicht: seine Tasten gelten keinem angefangenen Pfad, keiner
            ' offenen Verzerrung und keinem Werkzeug dahinter.
            If OpenDialogOverlay IsNot Nothing Then Return

            ' LEERTASTE schwenkt auch, wenn der letzte Klick einem Knopf galt: der Knopf bekaeme sie
            ' sonst und loeste noch einmal aus. Auch die Wiederholungen der gehaltenen Taste gehoeren
            ' nicht ihm, das Loslassen nimmt OnKeyUp im Tunnel.
            If tunnelVm IsNot Nothing AndAlso e.Key = Key.Space AndAlso
               (_spacePanActive OrElse IsButtonFocusedByPointer(e.Source)) Then
                BeginSpacePan()
                e.Handled = True
                Return
            End If

            ' STRG+TAB und STRG+SHIFT+TAB: zum naechsten und vorigen Werkzeug im Kreis der
            ' Wechselleiste (EditorViewModel.SwitcherTools), auch wenn die Leiste selbst aus ist.
            ' IM TUNNEL, weil TAB sonst die Fokussteuerung von Avalonia bekommt, die den Fokus nur
            ' zum naechsten Bedienelement schiebt. Ausserhalb des Kreises bleibt die Taste
            ' unbehandelt. Auf dem Mac ebenfalls mit Control, wie die uebrigen Werkzeugkuerzel.
            If tunnelVm IsNot Nothing AndAlso e.Key = Key.Tab AndAlso
               PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) AndAlso
               Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                If tunnelVm.GoToNeighborSwitcherTool(If(e.KeyModifiers.HasFlag(KeyModifiers.Shift), -1, 1)) Then
                    e.Handled = True
                    Return
                End If
            End If

            ' EIN LAUFENDER PFAD-ENTWURF wird HIER abgeschlossen, nicht erst im Handler der Ansicht:
            ' die Eingabetaste gehoert sonst dem Steuerelement, das gerade den Fokus hat - nach einem
            ' Klick auf einen Knopf im Panel ist das der Knopf, und der schluckt sie. Genau daran
            ' liess sich ein Pfad nicht beenden.
            If tunnelVm IsNot Nothing AndAlso tunnelVm.HasPathDraft AndAlso
               Not TypeOf e.Source Is TextBox Then
                Select Case e.Key
                    Case Key.Enter
                        tunnelVm.FinishPathDraft(keep:=True)
                        UpdateSliderLayout()
                        e.Handled = True
                        Return
                    Case Key.Escape
                        tunnelVm.FinishPathDraft(keep:=False)
                        UpdateSliderLayout()
                        e.Handled = True
                        Return
                    Case Key.Back
                        ' SCHRITTWEISE ZURUECK im Entwurf. Esc verwirft alles - ohne die Ruecktaste
                        ' dazwischen kostete ein einziger verrutschter Punkt die ganze Arbeit.
                        tunnelVm.RemoveLastPathDraftPoint()
                        UpdateSliderLayout()
                        e.Handled = True
                        Return
                End Select
            End If

            ' EINE OFFENE VERZERRUNG wird ebenfalls hier abgeschlossen, und aus demselben Grund wie
            ' der Pfad-Entwurf: nach einem Klick ins Panel gehoert die Eingabetaste einem Knopf, der
            ' sie schluckt. Bis dahin ging Anwenden nur ueber den Knopf, und Escape waehlte
            ' stattdessen das Objekt ab - es schaltete damit still das Wirkziel vom Objekt aufs Bild
            ' um, was aussah wie "der Abbruch hat etwas kaputtgemacht".
            If tunnelVm IsNot Nothing AndAlso tunnelVm.HasOpenWarpTransaction AndAlso
               Not TypeOf e.Source Is TextBox Then
                Select Case e.Key
                    Case Key.Enter
                        tunnelVm.ApplyOpenWarpTransaction()
                        UpdateSliderLayout()
                        e.Handled = True
                        Return
                    Case Key.Escape
                        tunnelVm.DiscardOpenWarpTransaction()
                        UpdateSliderLayout()
                        e.Handled = True
                        Return
                End Select
            End If

            ' EIN AUFGEZOGENER RAHMEN wird mit der Eingabetaste bestaetigt, genau wie ueber den Knopf
            ' "Transformieren anwenden" - und mit ihm die offene Drehung, denn beides haengt
            ' aneinander. Auch das gehoert in den Tunnel: nach einem Klick auf ein
            ' Seitenverhaeltnis im Panel liegt der Fokus auf diesem Knopf, und der schluckt die Taste.
            If tunnelVm IsNot Nothing AndAlso e.Key = Key.Enter AndAlso
               tunnelVm.CurrentTool = EditorTool.Transform AndAlso tunnelVm.CanApplyTransform AndAlso
               Not _isCropDragging AndAlso Not TypeOf e.Source Is TextBox Then
                tunnelVm.ApplyTransformCommand.Execute(Nothing)
                e.Handled = True
                Return
            End If

            If Not PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) Then Return
            Dim vm = tunnelVm
            If vm Is Nothing Then Return

            Select Case e.Key
                Case Key.S
                    If PlatformShortcutService.IsMacOS AndAlso
                       e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                        vm.SaveAsCommand.Execute(Nothing)
                    ElseIf vm.CanSaveInPlace Then
                        vm.SaveCommand.Execute(Nothing)
                    Else
                        vm.SaveAsCommand.Execute(Nothing)
                    End If
                    e.Handled = True
            End Select
        End Sub

        Private _newDocumentDialogOverlay As NewDocumentDialogOverlayView

        ''' <summary>Die Flaeche von "Neues Bild", solange der Dialog offen ist, sonst Nothing.</summary>
        Friend ReadOnly Property OpenDialogOverlay As Control
            Get
                Dim vm = TryCast(DataContext, EditorViewModel)
                Return If(vm IsNot Nothing AndAlso vm.IsNewDocumentDialogOpen, _newDocumentDialogOverlay, Nothing)
            End Get
        End Property

        ''' <summary>Der Dialog fuer ein neues Bild ist nur beim Anlegen eines Dokuments noetig.
        ''' Er wird beim ersten Oeffnen gebaut und danach erhalten, damit seine Bindungen und
        ''' Flyouts nicht bei jedem Aufruf erneut entstehen.</summary>
        Private Sub EnsureNewDocumentDialogOverlay()
            If _newDocumentDialogOverlay IsNot Nothing Then Return
            Dim current = TryCast(DataContext, EditorViewModel)
            If current Is Nothing OrElse Not current.IsNewDocumentDialogOpen Then Return
            _newDocumentDialogOverlay = New NewDocumentDialogOverlayView With {.DataContext = current}
            Me.FindControl(Of ContentControl)("NewDocumentDialogHost").Content = _newDocumentDialogOverlay
            LocalizationService.ApplyTo(_newDocumentDialogOverlay)
        End Sub

        Private Sub HandleDataContextChanged(sender As Object, e As EventArgs)
            If _currentVm IsNot Nothing Then
                RemoveHandler _currentVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
                RemoveHandler _currentVm.ImageGeometryChanged, AddressOf OnEditorImageGeometryChanged
                RemoveHandler _currentVm.FitToViewportRequested, AddressOf OnEditorFitToViewportRequested
                RemoveHandler _currentVm.SceneInvalidated, AddressOf OnSceneInvalidated
                RemoveHandler _currentVm.LeavingDocument, AddressOf OnEditorLeavingDocument
                RemoveHandler _currentVm.InfoPanel.NavigatorPanRequested, AddressOf OnNavigatorPanRequested
            End If
            _currentVm = TryCast(DataContext, EditorViewModel)
            If _currentVm IsNot Nothing Then
                AddHandler _currentVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
                AddHandler _currentVm.ImageGeometryChanged, AddressOf OnEditorImageGeometryChanged
                AddHandler _currentVm.FitToViewportRequested, AddressOf OnEditorFitToViewportRequested
                AddHandler _currentVm.SceneInvalidated, AddressOf OnSceneInvalidated
                AddHandler _currentVm.LeavingDocument, AddressOf OnEditorLeavingDocument
                AddHandler _currentVm.InfoPanel.NavigatorPanRequested, AddressOf OnNavigatorPanRequested
            End If
            EnsureNewDocumentDialogOverlay()
            _filmstripController.Reset()
            ApplyFilmstripPlacement()
            ' Steht das Werkzeug schon beim Anhaengen auf dem Kompaktwerkzeug (erster Aufruf des
            ' Editors mit Starttool "Anpassen"), kam kein Werkzeugwechsel mehr an, und alle Gruppen
            ' blieben offen (Nutzerbefund). Deshalb hier abgleichen, nicht nur beim Wechsel.
            UpdateCompactGroups()
        End Sub

        ''' <summary>Stellt den Filmstreifen an die eingestellte Seite und rueckt die Buehne um ihn
        ''' ein (FilmstripPlacement). Die Spalte des Rahmens setzt UpdateAdjustmentsPanelSide.</summary>
        Private Sub ApplyFilmstripPlacement()
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            Dim position = vm.FilmstripPosition
            FilmstripPlacement.Apply(Me.FindControl(Of ListBox)("FilmstripListBox"),
                                     Me.FindControl(Of Grid)("FilmstripBottomSlot"),
                                     Me.FindControl(Of Border)("FilmstripSideSlot"),
                                     position, vm.ShowFilmstrip)
            _filmstripController.IsVertical = FilmstripPlacement.IsVertical(position)
            ApplyToolSelectorLayout()
            _filmstripController.ScrollToCurrent()
        End Sub

        ''' <summary>Was die Werkzeugleiste aussen am Panel dessen Spalte zuschlaegt; 0 sonst.</summary>
        Private _toolSelectorPanelExtra As Double = 0.0

        ''' <summary>Setzt die Werkzeugleiste an ihren Platz und schirmt das Bild gegen sie ab.
        '''
        ''' Die Leiste liegt UEBER der Bildflaeche, nicht in einer eigenen Spalte des Wurzelrasters -
        ''' genau wie der seitliche Filmstreifen (siehe FilmstripPlacement). Was sie dem Bild wegnimmt,
        ''' ist deshalb eine Randangabe an der Buehne. Die steht nicht im XAML, weil sie von zwei
        ''' Dingen abhaengt: der Seite, die fuer die Leiste gewaehlt ist, und der Breite, die sie
        ''' reserviert. Die Seite der Leiste ist seit der gleichnamigen Einstellung nicht mehr
        ''' automatisch die Seite des Anpassungspanels.
        '''
        ''' Reserviert ist im automatischen Modus nur die schmale Breite. Klappt die Leiste unter dem
        ''' Zeiger auf, aendert sich hier nichts: weder Bildflaeche noch Zoom, Einpassen, Pan-Stand
        ''' oder die Panels rechts. Die Leiste waechst nur ueber das Bild hinaus.
        '''
        ''' Die aeusserste Kante der Leiste steht in beiden Zustaenden still; gewachsen wird nach
        ''' innen, ueber das Bild. Deshalb ruehrt sich kein Symbol, wenn die Leiste klappt.</summary>
        Private Sub ApplyToolSelectorLayout()
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim stage = Me.FindControl(Of Border)("EditorStageBorder")
            If vm Is Nothing OrElse stage Is Nothing Then Return

            Dim film = FilmstripPlacement.ContentInset(vm.FilmstripPosition, vm.ShowFilmstrip)
            Dim onLeft = vm.IsToolSelectorOnLeft
            Dim panelOnLeft = vm.IsAdjustmentsPanelOnLeft

            ' AUSSEN AM PANEL: eine feste Seite, auf der zugleich das Anpassungspanel steht, meint den
            ' Fensterrand und nicht die Kante der Buehne. Links ist das die Lage von frueher - Leiste
            ' ganz links, das Panel direkt daneben -; ohne diesen Fall waere "Links" bei linkem Panel
            ' dasselbe wie "Mit Anpassungen". Die Vorgabe ist "Mit Anpassungen"
            ' (AppSettingsService.ToolSelectorSideDefault). Die Leiste steht dann in der Spalte des
            ' Panels, und das Panel rueckt um ihre Breite nach innen.
            Dim outsidePanel = Not String.Equals(vm.ToolSelectorSide, AppSettingsService.ToolSelectorSideWithAdjustments, StringComparison.Ordinal) AndAlso
                               onLeft = panelOnLeft
            Dim reservedWidth = vm.ToolSelectorReservedWidth
            Dim stageInset = If(outsidePanel, 0.0, reservedWidth)

            Dim panel = Me.FindControl(Of Border)("AdjustmentsPanelBorder")
            If panel IsNot Nothing Then
                panel.Margin = If(Not outsidePanel, New Thickness(0),
                                  If(onLeft, New Thickness(reservedWidth, 0, 0, 0), New Thickness(0, 0, reservedWidth, 0)))
            End If
            ' Die Spalte des Panels waechst um die Leiste: sonst ginge ihre Breite vom Panel ab und
            ' es unterschritte seine Mindestbreite. Der Ziehrand rechnet denselben Zuschlag wieder
            ' heraus (OnAdjustmentsPanelSplitterDragCompleted).
            _toolSelectorPanelExtra = If(outsidePanel, reservedWidth, 0.0)
            Dim root = Me.FindControl(Of Grid)("EditorRootGrid")
            If root IsNot Nothing AndAlso root.ColumnDefinitions.Count >= 2 Then
                Dim panelColumnDefinition = root.ColumnDefinitions(If(panelOnLeft, 0, 1))
                panelColumnDefinition.MinWidth = AdjustmentsPanelWidth + _toolSelectorPanelExtra
                panelColumnDefinition.MaxWidth = EditorViewModel.AdjustmentsPanelMaxWidth + _toolSelectorPanelExtra
                panelColumnDefinition.Width = New GridLength(vm.AdjustmentsPanelWidth + _toolSelectorPanelExtra)
            End If

            Dim toolBar = Me.FindControl(Of Border)("ToolSelectorBorder")
            If toolBar IsNot Nothing Then
                SetGridColumn(toolBar, If(outsidePanel, If(panelOnLeft, 0, 1), If(panelOnLeft, 1, 0)))
                ' Aussen steht sie neben dem Panel und nicht neben dem Filmstreifen der Buehne.
                toolBar.Margin = If(outsidePanel, New Thickness(0), New Thickness(0, film.Top, 0, film.Bottom))
                ' Voll qualifiziert: der Name gehoert hier zugleich der Eigenschaft des Controls,
                ' und VB nimmt sonst die Eigenschaft statt der Aufzaehlung (Warnung BC42025).
                toolBar.HorizontalAlignment = If(onLeft, Avalonia.Layout.HorizontalAlignment.Left,
                                                         Avalonia.Layout.HorizontalAlignment.Right)
                ' Die Trennlinie der Leiste zeigt zum Bild, also an ihre innere Kante.
                toolBar.BorderThickness = If(onLeft, New Thickness(0, 0, 1, 0), New Thickness(1, 0, 0, 0))
            End If

            ' Der seitliche Streifen rueckt von der Leiste weg ans Bild. Ein wagerechter oben braucht
            ' keinen seitlichen Rand: er liegt quer ueber ihr, und die Leiste beginnt unter ihm.
            Dim sideInset = If(onLeft, New Thickness(stageInset, 0, 0, 0), New Thickness(0, 0, stageInset, 0))
            Dim filmstripSlot = Me.FindControl(Of Border)("FilmstripSideSlot")
            If filmstripSlot IsNot Nothing Then
                filmstripSlot.Margin = If(FilmstripPlacement.IsVertical(vm.FilmstripPosition), sideInset, New Thickness(0))
            End If

            ' Kopf- und Fussgruppe stehen mittig zum Bild, nicht zum Fenster, und ruecken mit.
            ' Senkrecht stehen beide wie der Inhalt ihrer Leiste auf der Mitte der Flaeche NEBEN der
            ' Trennlinie: die Gruppe oben laesst unten den Platz der Linie frei (FP.Bar.Line).
            Dim barLine = ThemeThickness("FP.Bar.Line")
            Dim headerButtons = Me.FindControl(Of StackPanel)("StageHeaderButtons")
            If headerButtons IsNot Nothing Then headerButtons.Margin = New Thickness(sideInset.Left, 0, sideInset.Right, barLine.Bottom)
            Dim footerButtons = Me.FindControl(Of StackPanel)("StageFooterButtons")
            If footerButtons IsNot Nothing Then
                ' Unten: die Gruppe ist so hoch wie die Flaeche der Fusszeile unter ihrer Linie
                ' (FP.Footer.Height ohne FP.Footer.Line) und steht am unteren Rand, ihre Knoepfe
                ' also auf derselben Mitte wie die der Bedienzeile. Ein Rand unten hob die Gruppe
                ' aus der Mitte und machte die Auto-Zeile hoeher als die Fusszeile.
                Dim footerHeight As Object = Nothing
                If Me.TryFindResource("FP.Footer.Height", ActualThemeVariant, footerHeight) AndAlso TypeOf footerHeight Is Double Then
                    footerButtons.Height = CDbl(footerHeight) - ThemeThickness("FP.Footer.Line").Top
                End If
                footerButtons.Margin = If(onLeft, New Thickness(stageInset, 0, 0, 0), New Thickness(0, 0, stageInset, 0))
            End If

            stage.Margin = If(onLeft,
                             New Thickness(film.Left + stageInset, film.Top, film.Right, film.Bottom),
                             New Thickness(film.Left, film.Top, film.Right + stageInset, film.Bottom))
        End Sub

        ''' <summary>Eine Dicke aus dem Thema (Trennlinien der Leisten, FP.Bar.Line und
        ''' FP.Footer.Line); fehlt sie, null.</summary>
        Private Function ThemeThickness(key As String) As Thickness
            Dim value As Object = Nothing
            If Me.TryFindResource(key, ActualThemeVariant, value) AndAlso TypeOf value Is Thickness Then Return CType(value, Thickness)
            Return New Thickness(0)
        End Function

        ' Der Zeiger allein, kein Klick und kein Fokus: die Leiste darf keinem Werkzeug die Tastatur
        ' wegnehmen. PointerEntered und PointerExited sind Direct und laufen nicht zu den Knopfchen
        ' hinein - darueber hinwegzufahren hoert sich an, als staende der Zeiger weiter auf der Leiste.
        Private Sub OnToolSelectorPointerEntered(sender As Object, e As PointerEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.BeginToolSelectorHover()
        End Sub

        Private Sub OnToolSelectorPointerExited(sender As Object, e As PointerEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.EndToolSelectorHover()
        End Sub

        ''' STUFE 2: Region-Blits schreiben in DIESELBE WriteableBitmap-Instanz - fuer das Binding
        ''' aendert sich nichts, das Image-Control muss explizit neu zeichnen. Ausserdem ist DIES
        ''' jetzt der "gebackener Stand ist da"-Moment: die Mal-Vorschaulinie wartete frueher auf
        ''' einen DisplayImage-Wechsel, den es mit der persistenten Anzeige nicht mehr gibt.
        Private Sub OnSceneInvalidated(sender As Object, e As EventArgs)
            Me.FindControl(Of Image)("AfterImageControl")?.InvalidateVisual()
            HideBrushPreviewLineAfterBake()
        End Sub

        ''' <summary>Vor jedem Verlassen des Bildes stehen alle Regler wieder auf ihrem eingestellten
        ''' Wert: der Einzelvergleich (Rechtsklick auf Regler oder Zahlenfeld) gilt nur für das
        ''' offene Bild und darf weder in die Speichern-Rückfrage noch ins nächste Bild geraten.</summary>
        Private Sub OnEditorLeavingDocument(sender As Object, e As EventArgs)
            RoundSlider.RestoreAllCompared()
        End Sub

        ''' <summary>Das Einpassen-Verhalten aus den Einstellungen wurde bisher NUR beim ersten Laden
        ''' und beim Druck auf "Einpassen" ausgewertet - beim Umschalten passierte am offenen Bild
        ''' nichts, und der Schalter wirkte wie kaputt. Jetzt zieht die Ansicht sofort nach, aber NUR
        ''' wenn gerade wirklich eingepasst ist: wer hineingezoomt hat, will nicht herausgerissen
        ''' werden.</summary>
        Private Sub OnSettingsPropertyChanged(sender As Object, e As System.ComponentModel.PropertyChangedEventArgs)
            ' Der Rand gehoert aus demselben Grund dazu: er aendert dieselbe Rechnung, und ohne ihn
            ' hier saehe der Regler in den Einstellungen am offenen Bild genauso kaputt aus.
            If e.PropertyName <> NameOf(SettingsViewModel.EditorFitBehavior) AndAlso
               e.PropertyName <> NameOf(SettingsViewModel.EditorFitMargin) Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse vm.ActiveZoomPreset <> ZoomPresetMode.Fit Then Return
            OnZoomFitClick(Nothing, Nothing)
        End Sub

        Private Sub VerbindeEinstellungen()
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            If mainVm?.Settings Is Nothing Then Return
            RemoveHandler mainVm.Settings.PropertyChanged, AddressOf OnSettingsPropertyChanged
            AddHandler mainVm.Settings.PropertyChanged, AddressOf OnSettingsPropertyChanged
        End Sub

        ''' <summary>Der Editor ist wieder der sichtbare Modus. Nur der Fokus und stehengebliebene Pinselkreise: die Anmeldung an die
        ''' Einstellungen gilt weiter, seit die Ansicht behalten statt neu gebaut wird (siehe
        ''' IModeView), und alles am Bild haengt am ViewModel, das ohnehin durchlaeuft.</summary>
        Public Sub OnModeEntered() Implements IModeView.OnModeEntered
            HideStaleBrushCursors(TryCast(DataContext, EditorViewModel))
            Dispatcher.UIThread.Post(Sub() Me.Focus(), DispatcherPriority.Background)
        End Sub

        ''' <summary>Der KeyDown-Handler hängt an dieser UserControl - er sieht eine Taste nur, wenn der
        ''' Tastaturfokus INNERHALB der EditorView liegt. Beim Öffnen des Editors blieb er bisher dort,
        ''' wo er vorher war (Galerie/Viewer), und keins der Editor-Kürzel griff, bis man zufällig einen
        ''' fokussierbaren Regler oder ein Filmstreifen-Bild angeklickt hatte. Galerie und Viewer holen
        ''' sich den Fokus aus demselben Grund beim Anhängen.</summary>
        Protected Overrides Sub OnAttachedToVisualTree(e As Avalonia.VisualTreeAttachmentEventArgs)
            MyBase.OnAttachedToVisualTree(e)
            VerbindeEinstellungen()
            _spacePanWindow = TryCast(TopLevel.GetTopLevel(Me), Window)
            If _spacePanWindow IsNot Nothing Then AddHandler _spacePanWindow.Deactivated, AddressOf OnWindowDeactivatedEndSpacePan
            ' Beim Vorbereiten (MainWindow.PrepareEditorView, Deckkraft 0) nicht: die Galerie
            ' behaelt den Fokus, bis der Editor wirklich erscheint; dann holt OnModeEntered ihn.
            If Opacity > 0 Then Dispatcher.UIThread.Post(Sub() Me.Focus(), DispatcherPriority.Background)
        End Sub

        ''' EditorViewModel lebt für die gesamte App-Laufzeit (eine Instanz, wiederverwendet bei
        ''' jedem Wechsel Galerie/Editor), während für jeden Editor-Aufruf eine neue EditorView
        ''' erzeugt wird (ViewLocator.Build -> Activator.CreateInstance). Ohne dieses Abmelden
        ''' würde die langlebige VM über den PropertyChanged-Delegate jede alte View-Instanz für
        ''' immer am Leben halten (Memory-Leak, wächst mit jedem Galerie<->Editor-Wechsel).
        Protected Overrides Sub OnDetachedFromVisualTree(e As Avalonia.VisualTreeAttachmentEventArgs)
            MyBase.OnDetachedFromVisualTree(e)
            If _spacePanWindow IsNot Nothing Then RemoveHandler _spacePanWindow.Deactivated, AddressOf OnWindowDeactivatedEndSpacePan
            _spacePanWindow = Nothing
            ReleasePickSampleBitmap()
            If _currentVm IsNot Nothing Then
                RemoveHandler _currentVm.PropertyChanged, AddressOf OnViewModelPropertyChanged
                RemoveHandler _currentVm.ImageGeometryChanged, AddressOf OnEditorImageGeometryChanged
                RemoveHandler _currentVm.FitToViewportRequested, AddressOf OnEditorFitToViewportRequested
                RemoveHandler _currentVm.SceneInvalidated, AddressOf OnSceneInvalidated
                RemoveHandler _currentVm.LeavingDocument, AddressOf OnEditorLeavingDocument
                _currentVm = Nothing
            End If
        End Sub

        ''' Das angezeigte Bild hat neue Maße - entweder weil ein anderes geladen wurde oder weil ein
        ''' Beschnitt angewendet wurde. Der Zoom-Modus bleibt dabei erhalten (siehe ActiveZoomPreset):
        ''' bei Fit wird neu eingepasst, bei Actual auf 100% gesprungen, bei Manual bleiben Zoom und
        ''' Schwenk des Nutzers stehen.
        '''
        ''' <paramref name="keepPan"/>: dasselbe Bild in denselben Massen, neu entwickelt (etwa nach
        ''' einem Regler der Objektivkorrektur). Dann bleibt der Schwenk auch bei 100 Prozent stehen:
        ''' wer eine Bildecke angefahren hat, um die Wirkung dort zu sehen, sah sonst nach jedem
        ''' Loslassen die Bildmitte (Nutzerbefund).
        Private Sub ResetZoomForNewGeometry(vm As EditorViewModel, Optional keepPan As Boolean = False)
            Select Case If(vm IsNot Nothing, vm.ActiveZoomPreset, ZoomPresetMode.Fit)
                Case ZoomPresetMode.Fit
                    _zoomInitialized = False
                Case ZoomPresetMode.Actual
                    If Not keepPan Then
                        _panX = 0
                        _panY = 0
                    End If
                    SetZoom(ZoomToSlider(100.0))
                Case Else
                    ' Manual: _zoomSliderValue/_panX/_panY unverändert lassen
            End Select
            ' Die Hilfslinien BLEIBEN: sie liegen im Quellraum und halten ihre Stelle im Bild, auch
            ' nach Zuschnitt, Drehung, Verzerrung oder einer geaenderten Objektivkorrektur. Nur ein
            ' laufender Zug wird abgebrochen - beim Bildwechsel raeumt OnCurrentImagePathChanged.
            _isGuideDragging = False
            _guideDragIndex = -1
            UpdateSliderLayout()
        End Sub

        Private Sub OnEditorImageGeometryChanged(sender As Object, e As EventArgs)
            ResetZoomForNewGeometry(TryCast(sender, EditorViewModel))
        End Sub

        ''' Das Einpassen muss die Groesse der NEUEN Vorschau treffen. Beim Wechsel ins
        ''' Zuschneide-Werkzeug wird sie erst asynchron gerendert (Sidecar-Bilder zeigen dort das
        ''' ganze Bild statt des Ausschnitts) - deshalb einmal sofort und einmal, sobald das neue
        ''' Vorschaubild da ist.
        Private _fitAfterNextDisplayImage As Boolean = False

        Private Sub OnEditorFitToViewportRequested(sender As Object, e As EventArgs)
            FitImageIntoViewport()
            _fitAfterNextDisplayImage = True
        End Sub

        ''' <summary>Passt das Bild in die Flaeche ein. Ob ein Bild, das bereits hineinpasst, dabei
        ''' VERGROESSERT wird, entscheidet die Einstellung "nur verkleinern" - nicht diese Funktion.
        ''' Vorher stand die Regel hier fest verdrahtet auf "nur verkleinern", weshalb ein zugeschnittenes
        ''' Bild trotz eingeschaltetem Einpassen klein stehen blieb.</summary>
        Private Sub FitImageIntoViewport()
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing OrElse vm.DisplayImage Is Nothing Then Return
            Dim size = GetEffectiveDisplaySize(vm)
            Dim fitPct = EditorViewModel.FitTarget(canvas.Bounds.Width, canvas.Bounds.Height,
                                                       size.Width, size.Height,
                                                       IsOnlyWhenLargerFitBehavior(),
                                                       FitMarginPoints())
            If fitPct <= 0 Then Return   ' Zoom des Nutzers nicht anfassen
            vm.ActiveZoomPreset = ZoomPresetMode.Fit
            _panX = 0
            _panY = 0
            SetZoom(ZoomToSlider(fitPct))
        End Sub

        Private Sub OnViewModelPropertyChanged(sender As Object, e As PropertyChangedEventArgs)
            If e.PropertyName = NameOf(EditorViewModel.IsNewDocumentDialogOpen) Then EnsureNewDocumentDialogOverlay()
            Select Case e.PropertyName
                Case NameOf(EditorViewModel.CurrentImagePath)
                    ' Ein ANDERES Bild faengt bei der Einstellung an, nicht beim Zoom des vorigen.
                    ' ResetZoomForNewGeometry laesst einen selbst gesetzten Zoom bewusst stehen -
                    ' richtig bei einem Beschnitt am selben Bild, falsch beim Bildwechsel: dort
                    ' uebersteuerte der Zoom des vorherigen Bildes dauerhaft die Einstellung.
                    Dim neuesVm = TryCast(sender, EditorViewModel)
                    If neuesVm IsNot Nothing Then neuesVm.ActiveZoomPreset = ZoomPresetMode.Fit
                    _zoomInitialized = False
                    _letzteEinpassBreite = 0
                    _letzteEinpassHoehe = 0
                    _panX = 0
                    _panY = 0
                    _lastCurrentImagePixelSize = Nothing
                    ' Ein ANDERES Bild: die Hilfslinien des vorigen bezeichnen dort nichts.
                    ClearGuides()
                Case NameOf(EditorViewModel.CurrentImage)
                    ' Gleiche Masse wie zuvor und kein Bildwechsel dazwischen: dasselbe Bild, nur
                    ' neu entwickelt. Schwenk und Vergleichsteiler bleiben dann, wo sie waren.
                    Dim imageVm = TryCast(sender, EditorViewModel)
                    Dim newSize As PixelSize? = imageVm?.CurrentImage?.PixelSize
                    Dim sameImage = newSize.HasValue AndAlso _lastCurrentImagePixelSize.HasValue AndAlso
                                    newSize.Value = _lastCurrentImagePixelSize.Value
                    _lastCurrentImagePixelSize = newSize
                    If Not sameImage Then _sliderPosition = 0.5
                    ResetZoomForNewGeometry(imageVm, keepPan:=sameImage)
                Case NameOf(EditorViewModel.DisplayImage)
                    If _fitAfterNextDisplayImage Then
                        _fitAfterNextDisplayImage = False
                        FitImageIntoViewport()
                    End If
                    UpdateSliderLayout()
                    HideBrushPreviewLineAfterBake()
                Case NameOf(EditorViewModel.RetouchLivePatchOverlay)
                    UpdateSliderLayout()
                    ' Waehrend eines Zuges bleibt es DIESELBE Bitmap, es aendern sich nur ihre
                    ' Bildpunkte. Die Bindung setzt dann denselben Verweis noch einmal, Avalonia
                    ' sieht keine Aenderung und zeichnet von sich aus nicht neu. Ohne diese Zeile
                    ' haengt die Live-Vorschau daran, dass UpdateSliderLayout nebenbei ein NEUES
                    ' Clip-Objekt setzt - ein Nebeneffekt, den niemand als tragend erkennt und der
                    ' bei der naechsten Aufraeumrunde wegfaellt.
                    Me.FindControl(Of Controls.TiledOverlayControl)("RetouchLivePatchImage")?.InvalidateVisual()
                Case NameOf(EditorViewModel.HasRetouchLivePatch),
                     NameOf(EditorViewModel.RetouchLivePatchLeftPercent),
                     NameOf(EditorViewModel.RetouchLivePatchTopPercent),
                     NameOf(EditorViewModel.RetouchLivePatchWidthPercent),
                     NameOf(EditorViewModel.RetouchLivePatchHeightPercent)
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.ShowBeforeImage)
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.ZoomDetailImage),
                     NameOf(EditorViewModel.ZoomDetailBeforeImage)
                    ' STUFE 3: asynchron gelandeter Detail-Ausschnitt - Overlay (neu) positionieren.
                    ' Terminiert: der Folge-Durchlauf trifft einen passenden Cache und loest nichts aus.
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.ToolPreviewImage)
                    ' Die Gitter-/Verformen-Vorschau wird waehrend eines Zeigerzugs als neue
                    ' Bitmap geliefert. Das Binding allein kann dabei zwar die Quelle tauschen,
                    ' aber nicht verlaesslich den Canvas-Abschnitt und die Sichtbarkeit des Bildes
                    ' darunter neu auswerten. Ohne einen Layout-Durchlauf blieb die Live-Ansicht
                    ' je nach vorherigem Bildstand unsichtbar.
                    ' HasPreview steht NICHT mit hier drin - dafuer gibt es weiter unten schon einen
                    ' Zweig, und ein zweiter Fall mit demselben Namen im selben Select Case waere ab
                    ' dann tot: VB nimmt den ersten Treffer.
                    UpdateSliderLayout()
                    Me.FindControl(Of Image)("ToolPreviewImage")?.InvalidateVisual()
                Case NameOf(EditorViewModel.CurrentTool)
                    If TryCast(sender, EditorViewModel)?.CurrentTool <> EditorTool.Transform Then _fitAfterNextDisplayImage = False
                    UpdateCropOverlayVisibility()
                    UpdateTextOverlayVisibility()
                    UpdateSelectionOverlayVisibility()
                    _hideBrushPreviewAfterBake = False
                    ShowBrushPreviewLine(False)
                    UpdateCompactGroups()
                    ScrollAdjustmentsToTop()
                    HideColorRangeReadoutIfInactive()
                    HideStaleBrushCursors(TryCast(sender, EditorViewModel))
                Case NameOf(EditorViewModel.IsCloneMode),
                     NameOf(EditorViewModel.HasCloneSource)
                    ' Stempel verlassen oder Quelle geloescht: der Ring verschwindet sofort und nicht
                    ' erst, wenn sich die Maus wieder ueber dem Bild bewegt.
                    HideStaleBrushCursors(TryCast(sender, EditorViewModel))
                Case NameOf(EditorViewModel.IsMaskColorRangeMode)
                    HideColorRangeReadoutIfInactive()
                Case NameOf(EditorViewModel.IsSelectionOverlayHidden),
                     NameOf(EditorViewModel.IsMaskGrayscaleView),
                     NameOf(EditorViewModel.IsLiftedSelectionTransforming)
                    ' Derselbe Weg wie beim Werkzeugwechsel; er legt danach das Layout neu an und
                    ' nimmt damit auch Achse und Griffe eines Verlaufs mit.
                    UpdateSelectionOverlayVisibility()
                Case NameOf(EditorViewModel.IsCompactAdjustments)
                    ' Einer der beiden Schalter des Kompaktmodus wurde umgelegt, vielleicht waehrend
                    ' sein Werkzeug offen ist: dann gilt sofort die neue Regel.
                    UpdateCompactGroups(force:=True)
                Case NameOf(EditorViewModel.HidesSelectionFrameForPath)
                    ' Entwurf beginnt oder endet, Punkte werden greifbar oder nicht: der Rahmen
                    ' muss sofort mitziehen, sonst schluckt er den naechsten Klick.
                    UpdateTextOverlayVisibility()
                Case NameOf(EditorViewModel.SelectedAnnotationIndex),
                     NameOf(EditorViewModel.HasSelectedAnnotation),
                     NameOf(EditorViewModel.HasMultiAnnotationSelection),
                     NameOf(EditorViewModel.SelectedAnnotationCount)
                    ' Die Mehrfachauswahl MUSS hier mit stehen: Strg+Klick behält den Anker, ändert also
                    ' weder Index noch HasSelectedAnnotation - ohne diesen Fall bliebe der Rahmen auf dem
                    ' einzelnen Objekt stehen und die Auswahl sähe aus, als hätte sie nicht gegriffen.
                    UpdateTextOverlayVisibility()
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.SelectionMode)
                    ' Der Untermodus entscheidet im Auswahl-Werkzeug, ob der Rahmen der markierten
                    ' Ebene ueberhaupt dasteht (IsLayerPlacementTool): in Verschieben ja, in
                    ' Rechteck, Ellipse, Lasso und Zauberstab nicht - dort schluckte er den Druck,
                    ' mit dem man die Pixelauswahl aufzieht.
                    UpdateTextOverlayVisibility()
                    HideColorRangeReadoutIfInactive()
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.HasActiveSelection),
                     NameOf(EditorViewModel.SelectionXPercent),
                     NameOf(EditorViewModel.SelectionYPercent),
                     NameOf(EditorViewModel.SelectionWidthPercent),
                     NameOf(EditorViewModel.SelectionHeightPercent),
                     NameOf(EditorViewModel.SelectionMaskPreviewImage),
                     NameOf(EditorViewModel.SelectionMaskEdgePointsX),
                     NameOf(EditorViewModel.SelectionMaskEdgePointsY),
                     NameOf(EditorViewModel.SelectionShapeMode),
                     NameOf(EditorViewModel.SelectionShapePointsX),
                     NameOf(EditorViewModel.SelectionShapePointsY),
                     NameOf(EditorViewModel.GradientGeometry)
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.IsPickingColorFromImage)
                    Dim pickCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                    Dim vmForPick = TryCast(DataContext, EditorViewModel)
                    If pickCanvas IsNot Nothing AndAlso vmForPick IsNot Nothing Then
                        pickCanvas.Cursor = If(vmForPick.IsPickingColorFromImage, GetPipetteCursor(), Nothing)
                        ' Der Rahmen eines markierten Objekts liegt darüber und trägt seinen
                        ' eigenen Zeiger; ohne diese Zeile zeigte er bis zur nächsten Mausbewegung
                        ' weiter den Verschiebezeiger.
                        Dim pickOverlay = Me.FindControl(Of Border)("TextOverlay")
                        If pickOverlay IsNot Nothing Then
                            pickOverlay.Cursor = If(vmForPick.IsPickingColorFromImage, GetPipetteCursor(), New Cursor(StandardCursorType.SizeAll))
                        End If
                    End If
                    If vmForPick Is Nothing OrElse Not vmForPick.IsPickingColorFromImage Then
                        ReleasePickSampleBitmap()
                        HidePickColorBadge()
                    End If
                Case NameOf(EditorViewModel.IsStraightenLineActive)
                    ' Sofort umschalten, nicht erst bei der naechsten Mausbewegung: der Knopf liegt
                    ' im Panel, und nach einer Linie steht der Zeiger still auf dem Bild.
                    Dim lineCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                    Dim vmForLine = TryCast(DataContext, EditorViewModel)
                    If lineCanvas IsNot Nothing AndAlso vmForLine IsNot Nothing Then
                        Dim lineActive = vmForLine.IsStraightenLineActive
                        lineCanvas.Cursor = If(lineActive, New Cursor(StandardCursorType.Cross), Nothing)
                        ' Ueber dem Bild liegen Zuschnitt- und Objektrahmen mit EIGENEM Zeiger
                        ' (SizeAll), und der Zeiger des obersten Elements gewinnt: das Fadenkreuz
                        ' erschien nur waehrend des Ziehens, wenn das Canvas den Zeiger gefangen
                        ' hatte (Nutzerbefund). Solange die Linie aktiv ist, nehmen die Rahmen
                        ' deshalb keine Treffer an; den Zug selbst faengt ohnehin das Canvas
                        ' tunnelnd ab (OnStraightenLinePointerPressed).
                        For Each overlayName In {"CropOverlay", "TextOverlay"}
                            Dim overlay = Me.FindControl(Of Control)(overlayName)
                            If overlay IsNot Nothing Then overlay.IsHitTestVisible = Not lineActive
                        Next
                    End If
                Case NameOf(EditorViewModel.CurrentFilmstripIndex)
                    _filmstripController.ScrollToCurrent()
                Case NameOf(EditorViewModel.FilmstripPosition),
                     NameOf(EditorViewModel.ShowFilmstrip),
                     NameOf(EditorViewModel.FilmstripKeepSelectionCentered)
                    ApplyFilmstripPlacement()
                Case NameOf(EditorViewModel.IsInfoSidebarVisible)
                    UpdateInfoSidebarLayoutState()
                Case NameOf(EditorViewModel.IsLayersPanelVisible)
                    UpdateLayersPanelLayout()
                Case NameOf(EditorViewModel.IsAdjustmentsPanelOnLeft),
                     NameOf(EditorViewModel.AdjustmentsPanelWidth)
                    ' Dieselbe Stelle setzt Seite UND Breite: das Panel steht in einer Spalte, und
                    ' beide Angaben beschreiben dieselbe Spalte.
                    UpdateAdjustmentsPanelSide()
                Case NameOf(EditorViewModel.AreToolSidebarLabelsVisible),
                     NameOf(EditorViewModel.ToolSelectorSide)
                    ' Die enge Leiste nimmt dem Bild nichts weg, sie steht darueber. Was sie reserviert,
                    ' ist deshalb eine Randangabe an der Buehne, und die muss nach der Umschaltung neu
                    ' gesetzt werden. Dasselbe gilt fuer die Seite der Leiste selbst: sie ist seit der
                    ' gleichnamigen Einstellung unabhaengig von der Seite des Anpassungspanels.
                    ApplyToolSelectorLayout()
                Case NameOf(EditorViewModel.EditorGridSize)
                    UpdateGridOverlay()
                Case NameOf(EditorViewModel.EditorShowGrid)
                    ' Der Schalter kann auch von aussen umgelegt werden: die Groesse aus dem
                    ' Aufklapper schaltet das Raster ein, und die Einstellungen tragen denselben.
                    Dim gridVm = TryCast(DataContext, EditorViewModel)
                    If gridVm IsNot Nothing AndAlso gridVm.EditorShowGrid <> _showGrid Then
                        _showGrid = gridVm.EditorShowGrid
                        ApplyGridState()
                        UpdateGridOverlay()
                    End If
                Case NameOf(EditorViewModel.LightOverlayVersion), NameOf(EditorViewModel.ShowLightControls)
                    UpdateLightOverlay()
                Case NameOf(EditorViewModel.AnnotationText),
                     NameOf(EditorViewModel.AnnotationFillColor),
                     NameOf(EditorViewModel.AnnotationStrokeColor),
                     NameOf(EditorViewModel.AnnotationFontSize),
                     NameOf(EditorViewModel.AnnotationFontFamily),
                     NameOf(EditorViewModel.AnnotationBold),
                     NameOf(EditorViewModel.AnnotationItalic),
                     NameOf(EditorViewModel.AnnotationAllCaps),
                     NameOf(EditorViewModel.AnnotationTextAlignment),
                     NameOf(EditorViewModel.AnnotationLetterSpacingPercent),
                     NameOf(EditorViewModel.AnnotationLineSpacingPercent),
                     NameOf(EditorViewModel.AnnotationOpacity),
                     NameOf(EditorViewModel.AnnotationRotation),
                     NameOf(EditorViewModel.AnnotationDisplayFlipHorizontal),
                     NameOf(EditorViewModel.AnnotationDisplayFlipVertical),
                     NameOf(EditorViewModel.AnnotationStrokeWidth),
                     NameOf(EditorViewModel.AnnotationFillKind),
                     NameOf(EditorViewModel.AnnotationAnchor),
                     NameOf(EditorViewModel.AnnotationIsVisible),
                     NameOf(EditorViewModel.AnnotationXPercent),
                     NameOf(EditorViewModel.AnnotationYPercent),
                     NameOf(EditorViewModel.AnnotationWidthPercent),
                     NameOf(EditorViewModel.AnnotationHeightPercent),
                     NameOf(EditorViewModel.SelectedAnnotationImagePath)
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.CropLeft),
                     NameOf(EditorViewModel.CropTop),
                     NameOf(EditorViewModel.CropRight),
                     NameOf(EditorViewModel.CropBottom),
                     NameOf(EditorViewModel.CropWidthPixels),
                     NameOf(EditorViewModel.CropHeightPixels)
                    ' Waehrend eines Zuges kommen diese Meldungen bei jeder Mausbewegung, und zwar
                    ' gleich sechsfach (PushCropDragToViewModel). Den Rahmen fuehrt dann die Ansicht
                    ' selbst; das Loslassen legt ohnehin einmal neu an.
                    If Not _isCropDragging Then UpdateSliderLayout()
                ' HasPreview ist dabei: kommt oder geht eine Werkzeug-Vorschau, muss das Bild
                ' darunter aus- bzw. wieder eingeblendet werden - das passiert im Layoutdurchlauf.
                Case NameOf(EditorViewModel.WarpGridValues),
                     NameOf(EditorViewModel.PerspectiveCornerValues),
                     NameOf(EditorViewModel.PerspectiveGuideValues),
                     NameOf(EditorViewModel.IsPerspectiveGuideActive),
                     NameOf(EditorViewModel.LineValues),
                     NameOf(EditorViewModel.ObjectCornerValues),
                     NameOf(EditorViewModel.EnvelopeValues),
                     NameOf(EditorViewModel.PreviewImage),
                     NameOf(EditorViewModel.HasPreview)
                    UpdateSliderLayout()
                Case NameOf(EditorViewModel.PathOverlayValues)
                    RefreshPathOverlayValues()
            End Select
        End Sub

        Private Sub OnPreviewCanvasSizeChanged(sender As Object, e As SizeChangedEventArgs)
            UpdateSliderLayout()
            ' Aendert sich die Flaeche (Fenstergroesse, ein- oder ausgeklapptes Panel), muss bei
            ' aktivem "Einpassen" neu eingepasst werden. Ohne das behauptet der Regler weiter
            ' "Einpassen", waehrend der alte Zoom stehen bleibt - und erst ein erneuter Klick auf
            ' Einpassen brachte es in Ordnung.
            ' Keine Rueckkopplung: der Zoom aendert die Groesse des BILDES, nicht die der Flaeche.
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse vm.ActiveZoomPreset <> ZoomPresetMode.Fit Then Return
            OnZoomFitClick(Nothing, Nothing)
        End Sub

        ''' Für Zoom-Fit/Anzeige wird - wenn das Seitenverhältnis übereinstimmt (also nicht beschnitten/
        ''' geometrisch verändert) - auf die echten Bildmaße zurückgegriffen, damit z.B. "100% Zoom"
        ''' wirklich 1 Bildpixel = 1 Bildschirmpixel bedeutet. GetDisplayedImageRect MUSS dieselbe Größe
        ''' verwenden, da sonst Klick-/Zieh-Koordinaten nicht mehr zur tatsächlich angezeigten Bildgröße
        ''' passen.
        Private Function GetEffectiveDisplaySize(vm As EditorViewModel) As Avalonia.Size
            Dim displayBitmap = vm?.DisplayImage
            If displayBitmap Is Nothing Then Return New Avalonia.Size(0, 0)
            Dim imgW = displayBitmap.Size.Width
            Dim imgH = displayBitmap.Size.Height
            If vm.CurrentImage IsNot Nothing Then
                Dim baseW = vm.CurrentImage.Size.Width
                Dim baseH = vm.CurrentImage.Size.Height
                If baseW > 0 AndAlso baseH > 0 AndAlso imgW > 0 AndAlso imgH > 0 Then
                    Dim previewAspect = imgW / imgH
                    Dim baseAspect = baseW / baseH
                    If Math.Abs(previewAspect - baseAspect) < 0.01 Then
                        Return New Avalonia.Size(baseW, baseH)
                    End If
                End If
            End If
            ' Beschnitten oder gedreht: die Szene selbst gibt die Groesse vor. Waehrend eines
            ' Reglerzugs ist sie aus der verkleinerten Quelle gerechnet und wird auf die gewohnte
            ' Groesse hochgerechnet, sonst schrumpft das Bild bis zum Loslassen.
            Dim sceneScale = vm.SceneDisplayScale
            Return New Avalonia.Size(imgW * sceneScale, imgH * sceneScale)
        End Function

        ' Groesse des Bildes auf der Buehne beim letzten Layout, fuer den Navigator.
        Private _navigatorImageWidth As Double
        Private _navigatorImageHeight As Double

        ''' <summary>Im Navigator des Infopanels gezogen: die Mitte des Ausschnitts dorthin. Der
        ''' Schwenk zaehlt von der Mitte der Buehne aus; geklemmt wird in UpdateSliderLayout.</summary>
        Private Sub OnNavigatorPanRequested(sender As Object, center As Avalonia.Point)
            If _navigatorImageWidth <= 0 OrElse _navigatorImageHeight <= 0 Then Return
            _panX = _navigatorImageWidth * (0.5 - center.X)
            _panY = _navigatorImageHeight * (0.5 - center.Y)
            UpdateSliderLayout()
        End Sub

        Private Sub UpdateSliderLayout()
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim displayBitmap = vm?.DisplayImage
            If canvas Is Nothing OrElse vm Is Nothing OrElse displayBitmap Is Nothing Then Return

            Dim cw = canvas.Bounds.Width
            Dim ch = canvas.Bounds.Height
            If cw <= 0 OrElse ch <= 0 Then Return

            Dim effectiveSize = GetEffectiveDisplaySize(vm)
            Dim imgW = effectiveSize.Width
            Dim imgH = effectiveSize.Height
            Dim showBefore = vm.ShowBeforeImage

            ' Einpassen beim ersten Layout - UND erneut, sobald sich die angezeigte Groesse
            ' aendert. Bei RAW ist das der Wechsel von der kleinen eingebetteten Vorschau auf den
            ' vollen Decode; ohne die zweite Bedingung blieb der Zoom auf dem Wert der Vorschau.
            If EditorViewModel.NeedsRefit(_zoomInitialized, vm.ActiveZoomPreset = ZoomPresetMode.Fit,
                                                _letzteEinpassBreite, _letzteEinpassHoehe, imgW, imgH) Then
                _panX = 0
                _panY = 0
                _letzteEinpassBreite = imgW
                _letzteEinpassHoehe = imgH
                Dim fitPct = EditorViewModel.EinpassenProzent(cw, ch, imgW, imgH, IsOnlyWhenLargerFitBehavior(), FitMarginPoints())
                _zoomSliderValue = ZoomToSlider(fitPct)
                _ignoreSliderChange = True
                Dim zs = Me.FindControl(Of StageZoomBar)("EditorZoomBar")?.Slider
                If zs IsNot Nothing Then zs.Value = _zoomSliderValue
                _ignoreSliderChange = False
                UpdateZoomDisplay()
                _zoomInitialized = True
            End If

            Dim scale = SliderToZoom(_zoomSliderValue) / 100.0
            ' Auf ganze Geräte-Pixel runden: Hintergrund-Border (Schachbrettmuster) und die
            ' Bild-Controls teilen sich zwar dieselben Variablen, aber fraktionale Werte können beim
            ' Rendern trotzdem zu einem ~1-2px durchscheinenden Schachbrett-Rand führen, auch bei
            ' komplett opaken Bildern (siehe analoger Fix in ViewerView.ApplyImageFitMode).
            Dim iw = Math.Round(imgW * scale, MidpointRounding.AwayFromZero)
            Dim ih = Math.Round(imgH * scale, MidpointRounding.AwayFromZero)

            ' Das Schwenken begrenzen, damit ein Teil des Bildes immer sichtbar bleibt.
            Dim maxPanX = Math.Max(0, (iw - cw) / 2.0)
            Dim maxPanY = Math.Max(0, (ih - ch) / 2.0)
            _panX = Math.Max(-maxPanX, Math.Min(maxPanX, _panX))
            _panY = Math.Max(-maxPanY, Math.Min(maxPanY, _panY))

            Dim ix = Math.Round((cw - iw) / 2.0 + _panX, MidpointRounding.AwayFromZero)
            Dim iy = Math.Round((ch - ih) / 2.0 + _panY, MidpointRounding.AwayFromZero)
            ' Ist der Vergleich an, bleibt der Teiler im sichtbaren Bildstreifen. Die geklemmte Lage
            ' wird GESPEICHERT, nicht nur gezeichnet: Beschneidung der Vorher-Seite, Zoom-Detail und
            ' Treffertest lesen alle _sliderPosition und sehen so denselben Teiler, und beim
            ' Herauszoomen springt er nicht an eine Stelle zurueck, die eben nicht zu sehen war.
            If showBefore Then _sliderPosition = ClampComparisonSliderPosition(_sliderPosition, cw, ix, iw)
            Dim sliderX = ix + iw * _sliderPosition
            ' Der Navigator im Infopanel: welcher Teil des Bildes auf der Buehne steht.
            _navigatorImageWidth = iw
            _navigatorImageHeight = ih
            Dim navigatorRect = ViewportNavigator.VisibleRectOnStage(ix, iy, iw, ih, cw, ch)
            vm.InfoPanel.UpdateNavigator(If(ViewportNavigator.HasViewport(navigatorRect), displayBitmap, Nothing),
                                         navigatorRect, If(imgH > 0, imgW / imgH, 1.5))

            Dim backgroundBorder = Me.FindControl(Of Border)("ImageBackgroundBorder")
            If backgroundBorder IsNot Nothing Then
                Avalonia.Controls.Canvas.SetLeft(backgroundBorder, ix)
                Avalonia.Controls.Canvas.SetTop(backgroundBorder, iy)
                backgroundBorder.Width = iw
                backgroundBorder.Height = ih
            End If

            Dim afterImg = Me.FindControl(Of Image)("AfterImageControl")
            If afterImg IsNot Nothing Then
                Avalonia.Controls.Canvas.SetLeft(afterImg, ix)
                Avalonia.Controls.Canvas.SetTop(afterImg, iy)
                afterImg.Width = iw
                afterImg.Height = ih
                ' Liegt eine Werkzeug-Vorschau ueber dem Bild, wird das Bild darunter AUSGEBLENDET.
                ' Die Vorschau deckt dieselbe Flaeche ab und ist das Bild, wie es nach dem Anwenden
                ' aussieht - wo sie durchsichtig ist, ist danach auch das Bild durchsichtig. Blieb
                ' das alte Bild stehen, schien es genau dort durch, und man sah beim Verformen
                ' seinen alten Stand zusaetzlich zum neuen. Beim Raster fiel das nie auf, weil
                ' dessen Randpunkte auf der Kante bleiben und die Vorschau die Flaeche immer voll
                ' ausfuellt.
                afterImg.IsVisible = Not vm.HasPreview
            End If

            Dim beforeImg = Me.FindControl(Of Image)("BeforeImageControl")
            If beforeImg IsNot Nothing Then
                beforeImg.IsVisible = showBefore
                Avalonia.Controls.Canvas.SetLeft(beforeImg, ix)
                Avalonia.Controls.Canvas.SetTop(beforeImg, iy)
                beforeImg.Width = iw
                beforeImg.Height = ih
                If showBefore Then
                    beforeImg.Clip = New RectangleGeometry(New Avalonia.Rect(0, 0, Math.Max(0, iw * _sliderPosition), ih))
                Else
                    beforeImg.Clip = Nothing
                End If
            End If

            PositionRetouchLivePatch(ix, iy, iw, ih, vm)
            UpdateZoomDetailOverlay(ix, iy, iw, ih, cw, ch, vm, displayBitmap, showBefore)

            Dim frame = Me.FindControl(Of Border)("ImageFrameBorder")
            If frame IsNot Nothing Then
                Avalonia.Controls.Canvas.SetLeft(frame, ix)
                Avalonia.Controls.Canvas.SetTop(frame, iy)
                frame.Width = iw
                frame.Height = ih
            End If

            ' Teiler, Griffzone, Griff und Schilder: das gemeinsame Steuerelement (auch die Arbeitsflaeche
            ' zum Zusammenfuegen setzt es so). Es liegt ueber der ganzen Buehne.
            Dim splitter = Me.FindControl(Of CompareSplitter)("ComparisonSplitter")
            If splitter IsNot Nothing Then
                Avalonia.Controls.Canvas.SetLeft(splitter, 0)
                Avalonia.Controls.Canvas.SetTop(splitter, 0)
                splitter.Width = cw
                splitter.Height = ch
                splitter.Place(ix, iy, iw, ih, ch, _sliderPosition, showBefore)
            End If

            If Not _isCropDragging Then
                PositionCropOverlayFromViewModel(ix, iy, iw, ih)
            End If
            ' Während eines Zuges führt normalerweise die VIEW den Rahmen (sie schiebt den Border
            ' direkt mit der Maus) - das ViewModel darf ihn dann nicht überschreiben. Beim DREHEN einer
            ' Mehrfachauswahl gibt es diese Führung aber nicht: die gemeinsame Box hat keine eigene
            ' Drehung, ihre Lage und Größe ergeben sich aus den mitgedrehten Mitgliedern. Ohne diese
            ' Ausnahme blieb der Rahmen während des Drehens einfach stehen.
            ' Während eines Zuges führt die VIEW den Rahmen (sie schiebt bzw. dreht den Border direkt
            ' mit der Maus) - das ViewModel darf ihn dann nicht überschreiben. Beim Drehen einer
            ' Mehrfachauswahl passte ein Neueinpassen aus dem Modell den Rahmen bei JEDEM Winkel neu
            ' an die umschließende Box an; er sprang dadurch größer/kleiner, statt einfach mitzudrehen
            '. Die Box setzt sich beim Loslassen wieder auf das Modell.
            If Not _isTextDragging Then
                PositionTextOverlayFromViewModel(ix, iy, iw, ih, scale)
                ' Selbstheilung: eine ohne aktiven Zug sichtbare Einrast-Hilfslinie ist immer ein
                ' Überbleibsel (verlorenes Release/Capture) - beim nächsten Layout-Durchlauf weg.
                HideTextSnapGuides()
            End If
            If Not _isSelectionDragging Then
                PositionSelectionOverlayFromViewModel(ix, iy, iw, ih)
            End If

            UpdateRulers()
            UpdateGuideLines()
            UpdateGridOverlay()
            UpdateLightOverlay()
        End Sub

        ''' <summary>Legt die Griffe der Lichtquellen ueber die ganze Buehne und sagt ihnen, wo das
        ''' Bild steht. Ihre Werte sind Prozent dieses Bildes.</summary>
        Private Sub UpdateLightOverlay()
            Dim overlay = Me.FindControl(Of LightSourceOverlay)("LightOverlay")
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If overlay Is Nothing OrElse canvas Is Nothing OrElse vm Is Nothing Then Return
            Avalonia.Controls.Canvas.SetLeft(overlay, 0)
            Avalonia.Controls.Canvas.SetTop(overlay, 0)
            overlay.Width = canvas.Bounds.Width
            overlay.Height = canvas.Bounds.Height
            overlay.ImageRect = GetDisplayedImageRect(canvas, vm)
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>STUFE 3 (Zoom-Detail): meldet dem ViewModel den sichtbaren Bildausschnitt und ob
        ''' die Anzeige die Szenen-Aufloesung uebersteigt, und positioniert danach den vom ViewModel
        ''' gelieferten hochaufgeloesten Ausschnitt bildverankert ueber dem AfterImage. Waehrend
        ''' Vorher/Nachher laeuft das Detail zweigleisig: die Nachher-Seite
        ''' wird rechts der Vergleichslinie geclippt, die Vorher-Seite (Original nur mit Geometrie)
        ''' links davon - beide Seiten werden beim Zoomen scharf.</summary>
        Private Sub UpdateZoomDetailOverlay(ix As Double, iy As Double, iw As Double, ih As Double,
                                            cw As Double, ch As Double, vm As EditorViewModel,
                                            displayBitmap As Bitmap, showBefore As Boolean)
            Dim detailImg = Me.FindControl(Of Image)("ZoomDetailImageControl")
            Dim beforeDetailImg = Me.FindControl(Of Image)("ZoomDetailBeforeImageControl")
            If detailImg Is Nothing OrElse vm Is Nothing Then Return

            Dim scenePx = Math.Max(1, If(displayBitmap IsNot Nothing, displayBitmap.PixelSize.Width, 1))
            Dim displayScale = iw / scenePx
            ' Sichtbarer Bildausschnitt in Bildanteilen 0..1 (Canvas-Schnittmenge).
            Dim visL = Math.Max(0.0, Math.Min(1.0, (-ix) / iw))
            Dim visT = Math.Max(0.0, Math.Min(1.0, (-iy) / ih))
            Dim visR = Math.Max(0.0, Math.Min(1.0, (cw - ix) / iw))
            Dim visB = Math.Max(0.0, Math.Min(1.0, (ch - iy) / ih))
            ' Früher aktivieren (0,8 statt 1,02): so ist das hochaufgelöste Detail schon geladen,
            ' BEVOR die Anzeige die Szenen-Auflösung übersteigt - bei hochauflösenden Quellen
            ' (z. B. 5760×8640, Szene auf ~3840 gedeckelt) fing das Nachschärfen sonst spürbar
            ' zu spät an. Unterhalb 1,0 ist das Overlay optisch
            ' identisch zur Szene - der frühe Start ist reines Vorladen.
            ' Waehrend einer Werkzeug-Vorschau bleibt das Zoom-Detail AUS: es traegt den Stand VOR
            ' dem Werkzeug und laege ueber dem Bild, aber unter der Vorschau - also genau dort, wo
            ' eine durchsichtige Stelle der Vorschau den alten Stand wieder hervorholt.
            Dim active = displayScale > 0.8 AndAlso visR > visL AndAlso visB > visT AndAlso
                         Not vm.HasPreview

            vm.UpdateZoomDetailViewport(visL, visT, visR, visB, active, showBefore)

            Dim bmp = vm.ZoomDetailImage
            If bmp Is Nothing OrElse Not active Then
                detailImg.IsVisible = False
                detailImg.Source = Nothing
                detailImg.Clip = Nothing
                If beforeDetailImg IsNot Nothing Then
                    beforeDetailImg.IsVisible = False
                    beforeDetailImg.Source = Nothing
                    beforeDetailImg.Clip = Nothing
                End If
                Return
            End If

            Dim detailLeft = ix + vm.ZoomDetailFracLeft * iw
            Dim detailTop = iy + vm.ZoomDetailFracTop * ih
            Dim detailW = Math.Max(1.0, vm.ZoomDetailFracWidth * iw)
            Dim detailH = Math.Max(1.0, vm.ZoomDetailFracHeight * ih)
            detailImg.Source = DirectCast(Controls.ColorManagedBitmap.Wrap(bmp), IImage)
            Avalonia.Controls.Canvas.SetLeft(detailImg, detailLeft)
            Avalonia.Controls.Canvas.SetTop(detailImg, detailTop)
            detailImg.Width = detailW
            detailImg.Height = detailH

            If showBefore Then
                ' An der Vergleichslinie clippen (in lokalen Koordinaten des Detail-Overlays).
                Dim sliderX = ix + iw * _sliderPosition
                Dim clipX = Math.Max(0.0, Math.Min(detailW, sliderX - detailLeft))
                detailImg.Clip = New RectangleGeometry(New Avalonia.Rect(clipX, 0, Math.Max(0.0, detailW - clipX), detailH))

                Dim beforeBmp = vm.ZoomDetailBeforeImage
                If beforeDetailImg IsNot Nothing AndAlso beforeBmp IsNot Nothing Then
                    beforeDetailImg.Source = DirectCast(Controls.ColorManagedBitmap.Wrap(beforeBmp), IImage)
                    Avalonia.Controls.Canvas.SetLeft(beforeDetailImg, detailLeft)
                    Avalonia.Controls.Canvas.SetTop(beforeDetailImg, detailTop)
                    beforeDetailImg.Width = detailW
                    beforeDetailImg.Height = detailH
                    beforeDetailImg.Clip = New RectangleGeometry(New Avalonia.Rect(0, 0, clipX, detailH))
                    beforeDetailImg.IsVisible = True
                ElseIf beforeDetailImg IsNot Nothing Then
                    beforeDetailImg.IsVisible = False
                    beforeDetailImg.Source = Nothing
                End If
            Else
                detailImg.Clip = Nothing
                If beforeDetailImg IsNot Nothing Then
                    beforeDetailImg.IsVisible = False
                    beforeDetailImg.Source = Nothing
                    beforeDetailImg.Clip = Nothing
                End If
            End If
            detailImg.IsVisible = True
        End Sub

        Private Sub PositionRetouchLivePatch(ix As Double, iy As Double, iw As Double, ih As Double, vm As EditorViewModel)
            Dim patch = Me.FindControl(Of Controls.TiledOverlayControl)("RetouchLivePatchImage")
            If patch Is Nothing OrElse vm Is Nothing Then Return

            patch.IsVisible = vm.HasRetouchLivePatch
            If Not vm.HasRetouchLivePatch Then Return

            Dim left = ix + vm.RetouchLivePatchLeftPercent / 100.0 * iw
            Dim top = iy + vm.RetouchLivePatchTopPercent / 100.0 * ih
            Dim width = Math.Max(1.0, vm.RetouchLivePatchWidthPercent / 100.0 * iw)
            Dim height = Math.Max(1.0, vm.RetouchLivePatchHeightPercent / 100.0 * ih)
            Dim right = left + width
            Dim bottom = top + height
            Dim visibleLeft = Math.Max(ix, left)
            Dim visibleTop = Math.Max(iy, top)
            Dim visibleRight = Math.Min(ix + iw, right)
            Dim visibleBottom = Math.Min(iy + ih, bottom)
            If visibleRight <= visibleLeft OrElse visibleBottom <= visibleTop Then
                patch.IsVisible = False
                patch.Clip = Nothing
                Return
            End If

            Avalonia.Controls.Canvas.SetLeft(patch, left)
            Avalonia.Controls.Canvas.SetTop(patch, top)
            patch.Width = width
            patch.Height = height
            patch.Clip = New RectangleGeometry(New Avalonia.Rect(visibleLeft - left,
                                                                  visibleTop - top,
                                                                  visibleRight - visibleLeft,
                                                                  visibleBottom - visibleTop))
        End Sub

        ' ── Ausrichten mit einer gezogenen Linie (Panel Drehen, Issue #80) ─────────

        Private _isStraightenLineDragging As Boolean
        Private _straightenLineStart As Avalonia.Point

        Private Sub OnStraightenLinePointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim canvas = TryCast(sender, Canvas)
            If vm Is Nothing OrElse canvas Is Nothing OrElse Not vm.IsStraightenLineActive Then Return
            If vm.CurrentTool <> EditorTool.Transform Then Return
            If Not e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed Then Return
            _straightenLineStart = e.GetPosition(canvas)
            _isStraightenLineDragging = True
            ShowStraightenLine(_straightenLineStart, _straightenLineStart)
            e.Pointer.Capture(canvas)
            e.Handled = True
        End Sub

        Private Sub ShowStraightenLine(startPoint As Avalonia.Point, endPoint As Avalonia.Point)
            For Each lineName In {"StraightenLineShadow", "StraightenLine"}
                Dim line = Me.FindControl(Of Line)(lineName)
                If line Is Nothing Then Continue For
                line.StartPoint = startPoint
                line.EndPoint = endPoint
                line.IsVisible = True
            Next
        End Sub

        Private Sub HideStraightenLine()
            For Each lineName In {"StraightenLineShadow", "StraightenLine"}
                Dim line = Me.FindControl(Of Line)(lineName)
                If line IsNot Nothing Then line.IsVisible = False
            Next
        End Sub

        ' Zeitpunkt (Environment.TickCount64) und Stelle der letzten beendeten Pipettenaufnahme.
        ' Long.MinValue heisst: keine, die noch nachwirken koennte.
        Private _pickEndedAtMs As Long = Long.MinValue
        Private _pickEndedPoint As Avalonia.Point

        ''' <summary>Merkt sich, dass eine Pipette gerade mit einem Druck auf der Buehne geendet hat,
        ''' aufgenommen oder abgebrochen.</summary>
        Private Sub NotePickEnded(point As Avalonia.Point)
            _pickEndedAtMs = Environment.TickCount64
            _pickEndedPoint = point
        End Sub

        ''' <summary>Ob ein Druck noch zur eben beendeten Pipettenaufnahme gehoert und deshalb
        ''' verschluckt wird.
        '''
        ''' <para>DIE PIPETTE ENDET MIT DEM DRUCK, der sie bedient. Kommt gleich danach ein zweiter
        ''' Druck an derselben Stelle (ein Doppelklick, ein prellender Stifttipp auf dem Tablett, ein
        ''' Treiber, der Stift und Maus doppelt meldet), traf er bisher das gewoehnliche Werkzeug: in
        ''' Anpassen, Farbe und den uebrigen Reglerwerkzeugen ist das ein Klick ins Leere, und der
        ''' schaltet ins Auswahlwerkzeug; ueber einem markierten Objekt begann er ein Verschieben.
        ''' Zeit und Abstand sind die des Doppelklicks im System, je Zeigerart, denn beim Stift sind
        ''' beide groesser als bei der Maus.</para></summary>
        Private Function IsPressRightAfterPick(e As PointerPressedEventArgs, canvas As Visual) As Boolean
            If _pickEndedAtMs = Long.MinValue OrElse canvas Is Nothing Then Return False
            Dim settings = Application.Current?.PlatformSettings
            Dim maxTime = If(settings?.GetDoubleTapTime(e.Pointer.Type), TimeSpan.FromMilliseconds(500))
            Dim maxSize = If(settings?.GetDoubleTapSize(e.Pointer.Type), New Avalonia.Size(4, 4))
            Dim now = Environment.TickCount64
            If now - _pickEndedAtMs > maxTime.TotalMilliseconds Then
                _pickEndedAtMs = Long.MinValue
                Return False
            End If
            Dim pos = e.GetPosition(canvas)
            If Math.Abs(pos.X - _pickEndedPoint.X) > Math.Max(2.0, maxSize.Width / 2.0) OrElse
               Math.Abs(pos.Y - _pickEndedPoint.Y) > Math.Max(2.0, maxSize.Height / 2.0) Then Return False
            ' Ein dritter Druck derselben Folge gehoert ebenfalls dazu.
            _pickEndedAtMs = now
            Return True
        End Function

        Private Sub OnSliderPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim pointerPoint = e.GetCurrentPoint(Nothing)

            If pointerPoint.Properties.IsRightButtonPressed Then
                TraceStagePress("rechte Taste: Verschieben", e, canvas, vm)
                Dim pos = e.GetPosition(canvas)
                _panStartX = pos.X
                _panStartY = pos.Y
                _panStartOffsetX = _panX
                _panStartOffsetY = _panY
                _isPanDragging = True
                e.Pointer.Capture(canvas)
                e.Handled = True
                Return
            End If

            If Not pointerPoint.Properties.IsLeftButtonPressed Then
                TraceStagePress("weder linke noch rechte Taste: nichts", e, canvas, vm)
                Return
            End If
            TraceStagePress("linke Taste", e, canvas, vm)

            ' Der Nachdruck einer eben beendeten Pipette loest kein Werkzeug aus (siehe
            ' IsPressRightAfterPick).
            If vm IsNot Nothing AndAlso Not vm.IsPickingColorFromImage AndAlso IsPressRightAfterPick(e, canvas) Then
                e.Handled = True
                Return
            End If

            If vm IsNot Nothing AndAlso vm.IsPickingColorFromImage Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                Dim pickPoint = e.GetPosition(canvas)
                Dim sampledColor = SampleDisplayedColor(vm, imageRect, pickPoint)
                If sampledColor.HasValue Then
                    ' Die STELLE geht mit: der Weissabgleich schlaegt den Bildpunkt noch einmal in
                    ' einem Bild ohne Farbbearbeitung nach (siehe SampleWithoutColorEdits).
                    Dim clamped = ClampPointToRect(pickPoint, imageRect)
                    vm.CompleteColorPick(sampledColor.Value,
                                         (clamped.X - imageRect.Left) / imageRect.Width,
                                         (clamped.Y - imageRect.Top) / imageRect.Height)
                Else
                    vm.CancelColorPick()
                End If
                NotePickEnded(pickPoint)
                e.Handled = True
                Return
            End If

            ' Der Knopf Verschieben und die LEERTASTE kommen ZUERST, auch im Trackpad-Modus. Stand
            ' die Trackpad-Regel davor, war der Knopf bei vergroessertem Bild wirkungslos.
            If _isPanMode Then
                TraceStagePress("Knopf Verschieben oder LEERTASTE: Verschieben statt Werkzeug", e, canvas, vm)
                Dim pos = e.GetPosition(canvas)
                _panStartX = pos.X
                _panStartY = pos.Y
                _panStartOffsetX = _panX
                _panStartOffsetY = _panY
                _isPanDragging = True
                e.Pointer.Capture(canvas)
                e.Handled = True
                Return
            End If

            ' Im Trackpad-Modus verschiebt Ziehen ein Bild, das groesser als die Buehne ist - aber
            ' NUR in einem Werkzeug, das auf der Buehne selbst nichts zieht (TrackpadDragPans), und
            ' erst, wenn sich der Zeiger wirklich bewegt. Ein Klick ohne Zug geht an das Werkzeug:
            ' er wird beim Loslassen nachgereicht (OnSliderPointerReleased). Vorher nahm die Regel
            ' JEDEN Druck in JEDEM Werkzeug, und vergroessert liess sich weder auswaehlen noch
            ' abwaehlen noch ein Objekt anlegen (Nutzermeldung mit Protokoll, macOS und Linux).
            ' SHIFT, STRG und ALT lassen den Druck wie bisher sofort zum Werkzeug durch.
            If Not _replayingTrackpadClick AndAlso IsTrackpadMode() AndAlso
               Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
               Not e.KeyModifiers.HasFlag(KeyModifiers.Control) AndAlso
               Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) AndAlso
               vm IsNot Nothing AndAlso TrackpadDragPans(vm) AndAlso CanTrackpadPan(canvas, vm) Then
                TraceStagePress("Trackpad-Modus: Zug verschiebt, Klick geht ans Werkzeug", e, canvas, vm)
                _trackpadPendingPress = e
                _trackpadPendingSender = sender
                _trackpadPendingStart = e.GetPosition(canvas)
                e.Pointer.Capture(canvas)
                e.Handled = True
                Return
            End If

            If vm IsNot Nothing Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width > 0 AndAlso imageRect.Height > 0 AndAlso
                   Not imageRect.Contains(e.GetPosition(canvas)) AndAlso
                   Not BrushCircleTouchesImage(e.GetPosition(canvas), imageRect, vm) Then
                    TraceStagePress("neben dem Bild", e, canvas, vm)
                End If
                If imageRect.Width > 0 AndAlso imageRect.Height > 0 AndAlso
                   Not imageRect.Contains(e.GetPosition(canvas)) AndAlso
                   Not BrushCircleTouchesImage(e.GetPosition(canvas), imageRect, vm) Then
                    ' Anfasser (und Objektteile) koennen AUSSERHALB des Bildes liegen, wenn das Objekt
                    ' am Rand steht: erst pruefen, ob der Klick eine Zone der aktuellen Selektion
                    ' trifft - sonst waere ein solcher Griff nie greifbar, weil der Klick sofort
                    ' deselektierte.
                    If vm.HasSelectedAnnotation Then
                        Dim overlayOutside = Me.FindControl(Of Border)("TextOverlay")
                        If overlayOutside IsNot Nothing AndAlso overlayOutside.IsVisible Then
                            Dim outsideMode = NoHandlesWhileWarping(vm, If(SelectionAcceptsDrag(vm), GetTextDragMode(e.GetPosition(canvas), GetTextOverlayRect(), OverlayHitRotation(vm)), TextDragMode.None))
                            If outsideMode <> TextDragMode.None Then
                                OnTextOverlayPointerPressed(overlayOutside, e)
                                Return
                            End If
                        End If
                    End If
                    ' Im Auswahlwerkzeug darf eine ZIEH-Auswahl (Rechteck/Ellipse/Lasso/Masken-Pinsel)
                    ' AUSSERHALB des Bildes ansetzen und ins Bild hineingezogen werden - SetSelectionRect
                    ' schneidet das Ergebnis ohnehin sauber auf das Bild zu. Dieser Klick darf deshalb hier
                    ' NICHT verschluckt werden: sonst löschte er nur die Auswahl und es entstanden nie
                    ' Laufameisen bzw. gar keine Auswahl. "Verschieben" und
                    ' "Zauberstab" haben außerhalb des Bildes keine Zieh-Geste und räumen weiterhin auf.
                    Dim startsSelectionDragOutside = (vm.CurrentTool = EditorTool.Selection AndAlso
                                                      vm.SelectionMode <> "MagicWand" AndAlso
                                                      vm.SelectionMode <> "ColorRange" AndAlso
                                                      vm.SelectionMode <> "LuminanceRange") OrElse
                                                     vm.CurrentTool = EditorTool.Mask
                    ' Dasselbe für das OBJEKT-Auswahlrechteck: es darf ausserhalb des Bildes ansetzen und
                    ' ins Bild hineingezogen werden - genau so umschliesst man Objekte, die am Bildrand
                    ' liegen, ohne sie anzufassen.
                    ' ZUSCHNEIDEN: der Rahmen liegt anfangs GENAU auf dem Bildrand, seine Anfasser
                    ' ragen also zur Haelfte nach aussen. Ohne diese Ausnahme verschluckte der Zweig
                    ' hier jeden Griff, der von aussen angefasst wurde - und weil der Rahmen im
                    ' Normalfall am Rand steht, war das die AEUSSERE HAELFTE JEDES RANDGRIFFS. Das
                    ' erklaert das Muster "mal geht es, mal nicht": innen liegende Rahmen liessen
                    ' sich greifen, randbuendige nur von innen. Nicht die Griffgroesse war zu klein.
                    Dim startsCropHandleOutside = vm.CurrentTool = EditorTool.Transform AndAlso
                                                  GetCropDragMode(e.GetPosition(canvas)) <> CropDragMode.None
                    ' VERZERREN: dieselbe Falle wie beim Zuschnitt darueber. Die vier Ecken liegen
                    ' bei unbenutztem Werkzeug GENAU auf dem Bildrand, ihre aeussere Haelfte also
                    ' ausserhalb - und eine herausgezogene Ecke liegt ganz draussen, was ja der Sinn
                    ' der Sache ist. Ohne diese Ausnahme verschluckte der Zweig hier jeden Griff von
                    ' aussen, und die Ecken liessen sich nur von innen und nur zur Haelfte fassen.
                    Dim startsPerspectiveCornerOutside = ShowsPerspective(vm) AndAlso
                                                         HitsWarpCorner(vm, canvas, e.GetPosition(canvas))
                    ' Dasselbe fuer die Rasterpunkte: die des RANDES liegen genau auf der Bildkante,
                    ' ihre aeussere Haelfte also draussen. Ohne die Ausnahme liess sich jeder
                    ' Randpunkt nur von innen und nur zur Haelfte fassen - genau das Muster, das
                    ' beim Zuschnitt und bei den Ecken schon zweimal aufgetreten ist.
                    Dim startsGridPointOutside = ShowsGrid(vm) AndAlso
                                                   HitsGridPoint(vm, canvas, e.GetPosition(canvas))
                    ' Dieselbe Ausnahme fuer die Linien: ihre Griffe duerfen ausserhalb des Bildes
                    ' liegen, und dort muss der Druck ankommen statt geschluckt zu werden. Das ist
                    ' jetzt der VIERTE Fall dieser Art - Zuschnittgriffe, Perspektivecken,
                    ' Rasterpunkte, Linienenden.
                    Dim startsLinesOutside = ShowsLines(vm)
                    ' Und dieselbe Ausnahme fuer die Anfasser des Verformens: die vier Ecken liegen
                    ' bei unbenutztem Werkzeug genau auf dem Bildrand, ein gebogener Rand ganz
                    ' draussen.
                    Dim startsEnvelopeOutside = ShowsEnvelope(vm) AndAlso
                                                HitsEnvelopePoint(vm, canvas, e.GetPosition(canvas))
                    ' Auch Pfad-Anfasser duerfen weit ausserhalb der Bildflaeche liegen. Der
                    ' Klick muss deshalb bis zum Pfad-Zweig weiter unten durchgelassen werden;
                    ' andernfalls raeumt dieser Aussenbereich die aktuelle Pfad-Ebene auf, bevor
                    ' TryBeginPathPointer den Griff ueberhaupt pruefen kann.
                    Dim startsPathPointOutside = HitsPathPoint(vm, canvas, e.GetPosition(canvas))
                    ' EIN KLICK NEBEN DAS BILD HEBT DIE MARKIERUNG AUF - auch im Masken-Werkzeug.
                    ' Dort ist der Klick nicht zu verschlucken, weil eine Zieh-Auswahl ausserhalb
                    ' ansetzen und ins Bild gezogen werden darf; unterschieden wird deshalb erst
                    ' beim Loslassen: ohne Weg war es ein Klick, mit Weg ein Zug. Gemerkt wird nur
                    ' der Druckpunkt.
                    If vm.CurrentTool = EditorTool.Mask Then _maskOutsideClickStart = e.GetPosition(canvas)

                    Dim startsObjectMarqueeOutside = AllowsObjectMarquee(vm)
                    If startsObjectMarqueeOutside Then
                        BeginObjectMarquee(e.GetPosition(canvas))
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                    If Not startsSelectionDragOutside AndAlso Not startsCropHandleOutside AndAlso
                       Not startsPerspectiveCornerOutside AndAlso Not startsGridPointOutside AndAlso
                       Not startsLinesOutside AndAlso Not startsEnvelopeOutside AndAlso
                       Not startsPathPointOutside Then
                        TraceStagePress("neben dem Bild: Markierung aufgehoben, Werkzeug bekommt nichts", e, canvas, vm)
                        ClearEditorSelections(vm)
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            ' Eine bereits gesetzte Hilfslinie lässt sich direkt im Bild greifen. Das muss vor allen
            ' Werkzeug-Zweigen passieren, sonst zeichnet der Pinsel darüber statt sie zu verschieben.
            If _showRulers AndAlso vm IsNot Nothing Then
                Dim guideRect = GetDisplayedImageRect(canvas, vm)
                Dim guideIsVertical As Boolean
                Dim guideIndex = HitTestGuide(e.GetPosition(canvas), guideRect, vm, guideIsVertical)
                If guideIndex >= 0 Then
                    BeginGuideDrag(guideIsVertical, guideIndex)
                    e.Pointer.Capture(canvas)
                    e.Handled = True
                    Return
                End If
            End If

            ' Der Griff des Vergleichsreglers liegt als Kind auf diesem Canvas, ein Druck darauf landet
            ' also hier. Ohne diesen Zweig liefe er weiter unten in den Objekt-Hit-Test und würde ein
            ' zufällig darunterliegendes Objekt selektieren (samt Werkzeugwechsel), statt den Regler zu
            ' ziehen. Das Verschieben durch Klick irgendwo aufs Bild bleibt der Rückfall am Ende.
            If vm IsNot Nothing AndAlso vm.ShowBeforeImage AndAlso IsWithinComparisonSlider(e.Source) Then
                _isDraggingSlider = True
                e.Pointer.Capture(canvas)
                MoveSlider(e.GetPosition(canvas).X, canvas)
                e.Handled = True
                Return
            End If

            ' VERZERRUNGSECKEN ZUERST. Sie liegen auf demselben Rechteck wie die Griffe des
            ' Objektrahmens - genau uebereinander. Wer im Verzerren-Werkzeug an einer Ecke zieht,
            ' meint die Verzerrung; das Groessenaendern ist dort ueber die Regler erreichbar, die
            ' Verzerrung nur hier.
            If vm IsNot Nothing AndAlso vm.ShowsObjectCorners Then
                Dim oRect = GetDisplayedImageRect(canvas, vm)
                If oRect.Width > 0 AndAlso oRect.Height > 0 Then
                    Dim oPos = e.GetPosition(canvas)
                    If vm.TryBeginObjectCornerDrag((oPos.X - oRect.Left) / oRect.Width * 100.0,
                                                 (oPos.Y - oRect.Top) / oRect.Height * 100.0,
                                                 CornerHandleTolerance / oRect.Width * 100.0,
                                                 CornerHandleTolerance / oRect.Height * 100.0) Then
                        _isObjectCornerDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            ' Die Resize-/Rotier-Griffe ragen per Margin über die Bounds des TextOverlay-Borders hinaus,
            ' daher landen Klicks genau darauf hier auf dem Canvas statt auf dem Border - Griff-Erkennung
            ' deshalb zusätzlich hier prüfen. Das muss vor den werkzeugspezifischen Zweigen geschehen:
            ' das Verschieben-Werkzeug soll die Griffe greifen, bevor der allgemeine Canvas-Klickpfad
            ' greift.
            ' Bei verstecktem Overlay liefert GetTextOverlayRect ein leeres Rechteck im Canvas-Ursprung,
            ' dessen Griffpunkte ein Klick oben links zufällig träfe - daher die IsVisible-Prüfung.
            If vm IsNot Nothing AndAlso vm.HasSelectedAnnotation Then
                Dim overlayForHandles = Me.FindControl(Of Border)("TextOverlay")
                If overlayForHandles IsNot Nothing AndAlso overlayForHandles.IsVisible Then
                    Dim handleRect = GetTextOverlayRect()
                    Dim handleMode = NoHandlesWhileWarping(vm, If(SelectionAcceptsDrag(vm), GetTextDragMode(e.GetPosition(canvas), handleRect, OverlayHitRotation(vm)), TextDragMode.None))
                    ' Bei einem kleinen Rahmen liegt die Verschiebezone zum Teil AUSSERHALB des Rahmens
                    ' (zwischen den nach aussen gerueckten Griffen, ObjectHandleFrame) und kommt
                    ' deshalb ebenfalls hier an statt am Rahmen.
                    Dim movesOutsideFrame = handleMode = TextDragMode.Move AndAlso
                                            Not handleRect.Contains(RotatePoint(e.GetPosition(canvas), handleRect.Center, -OverlayHitRotation(vm)))
                    If handleMode <> TextDragMode.None AndAlso (handleMode <> TextDragMode.Move OrElse movesOutsideFrame) Then
                        TraceStagePress($"Griff des markierten Objekts ({handleMode})", e, canvas, vm)
                        OnTextOverlayPointerPressed(overlayForHandles, e)
                        Return
                    End If
                End If
            End If

            If vm IsNot Nothing AndAlso vm.CurrentTool = EditorTool.Transform Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                Dim rawPos = e.GetPosition(canvas)
                Dim pos = ClampPointToRect(rawPos, imageRect)
                _cropDragMode = GetCropDragMode(rawPos)
                If _cropDragMode = CropDragMode.None OrElse _cropDragMode = CropDragMode.Move Then
                    ' Die Crop-Flaeche ist nur eine visuelle Überlagerung. Ein Objekt INNERHALB des
                    ' Rahmens muss daher vor dessen Verschieben getroffen werden, sonst verdeckt die
                    ' Box alle Objekte, die sie umschliesst. Kanten und Ecken bleiben absichtlich
                    ' vorrangig: dort erwartet man den jeweiligen Crop-Griff.
                    Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                    Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                    Const hitSlopPixels As Double = 10.0
                    Dim hitSlopXPercent = hitSlopPixels / imageRect.Width * 100.0
                    Dim hitSlopYPercent = hitSlopPixels / imageRect.Height * 100.0
                    Dim hitIndex = vm.HitTestAnnotation(xPct, yPct, hitSlopXPercent, hitSlopYPercent)
                    If hitIndex >= 0 Then
                        If vm.HasActiveSelection AndAlso Not vm.IsPointInsideSelectionPercent(xPct, yPct) Then
                            vm.ClearSelection()
                        End If
                        Dim wasSelectedBefore = hitIndex >= 0 AndAlso hitIndex < vm.TextAnnotations.Count AndAlso
                                                vm.IsAnnotationSelected(vm.TextAnnotations(hitIndex))
                        SelectAnnotationFromCanvas(vm, hitIndex, e.KeyModifiers)
                        If e.ClickCount >= 2 AndAlso vm.HasSelectedAnnotation AndAlso Not vm.HasMultiAnnotationSelection Then
                            vm.OpenSelectedAnnotationTool()
                            e.Handled = True
                            Return
                        End If
                        If vm.CurrentTool = EditorTool.Text Then FocusTextOverlayEditor()
                        ' Auswahl + Ziehen in EINER Geste (siehe gleicher Block im allgemeinen Pfad).
                        Dim overlayAfterSelect = Me.FindControl(Of Border)("TextOverlay")
                        If overlayAfterSelect IsNot Nothing AndAlso overlayAfterSelect.IsVisible AndAlso
                           StartsMoveDragOnSelectPress(vm, wasSelectedBefore) Then
                            OnTextOverlayPointerPressed(overlayAfterSelect, e)
                        End If
                        e.Handled = True
                        Return
                    End If
                    If _cropDragMode = CropDragMode.Move Then
                        _cropDragInitialRect = GetCropOverlayRect()
                        _cropDragPointerStart = rawPos
                        RectToCropPoints(_cropDragInitialRect, _cropStart, _cropEnd)
                    Else
                        ' KEIN Objekt getroffen: die Markierung fällt, und das Werkzeug gehört wieder
                        ' dem Zuschnitt. Ohne diese Zeile blieb der Objektrahmen samt Griffen über dem
                        ' Bild stehen, während darunter schon ein neuer Ausschnitt aufgezogen wurde.
                        If vm.HasSelectedAnnotation Then vm.SelectedAnnotationIndex = -1
                        _cropDragMode = CropDragMode.NewSelection
                        _cropStart = pos
                        _cropEnd = pos
                    End If
                Else
                    _cropDragInitialRect = GetCropOverlayRect()
                    _cropDragPointerStart = rawPos
                    RectToCropPoints(_cropDragInitialRect, _cropStart, _cropEnd)
                End If
                _cropDragStartMargins = vm.GetPendingCropDisplayMargins()
                _cropDragPushedLive = False
                _isCropDragging = True
                e.Pointer.Capture(canvas)
                UpdateCropOverlayFromDrag()
                e.Handled = True
                Return
            End If

            ' GITTERVERZERRUNG: die Rasterpunkte liegen ueber dem Bild und werden mit derselben
            ' Greiftoleranz gefasst wie die Verlaufs-Anfasser. Ohne Treffer faellt der Klick durch,
            ' damit im Transformationswerkzeug weiterhin geschoben und gezoomt werden kann.
            ' PERSPEKTIVLINIEN: liegen sie ueber dem Bild, gehoert ihnen der Druck, und die Ecken
            ' sind ausgeblendet. Ein Endpunkt darf nach dem Entzerren ausserhalb liegen, also NICHT
            ' klemmen; eine neue Linie beginnt nur auf dem Bild (das prueft das ViewModel).
            If ShowsPerspective(vm) AndAlso vm.IsPerspectiveGuideActive Then
                Dim guideRect = GetDisplayedImageRect(canvas, vm)
                If guideRect.Width > 0 AndAlso guideRect.Height > 0 Then
                    Dim guidePos = e.GetPosition(canvas)
                    If vm.TryBeginPerspectiveGuideDrag((guidePos.X - guideRect.Left) / guideRect.Width * 100.0,
                                                       (guidePos.Y - guideRect.Top) / guideRect.Height * 100.0,
                                                       CornerHandleTolerance / guideRect.Width * 100.0,
                                                       CornerHandleTolerance / guideRect.Height * 100.0,
                                                       guideRect.Width, guideRect.Height) Then
                        _isPerspectiveGuideDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            ElseIf ShowsPerspective(vm) Then
                Dim eckRect = GetDisplayedImageRect(canvas, vm)
                If eckRect.Width > 0 AndAlso eckRect.Height > 0 Then
                    ' Die Ecken zuerst: sie duerfen ausserhalb des Bildes liegen, also NICHT auf das
                    ' Bildrechteck klemmen - sonst waere eine herausgezogene Ecke nicht mehr fassbar.
                    Dim eckPos = e.GetPosition(canvas)
                    If vm.TryBeginPerspectiveCornerDrag((eckPos.X - eckRect.Left) / eckRect.Width * 100.0,
                                                        (eckPos.Y - eckRect.Top) / eckRect.Height * 100.0,
                                                        CornerHandleTolerance / eckRect.Width * 100.0,
                                                        CornerHandleTolerance / eckRect.Height * 100.0) Then
                        _isPerspectiveDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            End If
            If ShowsGrid(vm) Then
                Dim gridRect = GetDisplayedImageRect(canvas, vm)
                If gridRect.Width > 0 AndAlso gridRect.Height > 0 Then
                    ' NICHT klemmen: ein Randpunkt sitzt auf der Kante, und die aeussere Haelfte
                    ' seines Fangbereichs liegt daneben.
                    Dim gridPos = e.GetPosition(canvas)
                    ' Dieselbe Greifweite wie bei den Verzerrungs-Ecken. 14 war zu knapp: die
                    ' Randpunkte lassen sich nur LAENGS ihrer Kante bewegen, man zielt also von
                    ' innen auf einen Punkt, der halb ausserhalb liegt - und trifft die aeussere
                    ' Haelfte gar nicht.
                    Const gridSlopPixels As Double = CornerHandleTolerance
                    If vm.TryBeginWarpDrag((gridPos.X - gridRect.Left) / gridRect.Width * 100.0,
                                           (gridPos.Y - gridRect.Top) / gridRect.Height * 100.0,
                                           gridSlopPixels / gridRect.Width * 100.0,
                                           gridSlopPixels / gridRect.Height * 100.0) Then
                        _isWarpDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            ' VERFORMEN: dieselbe Mechanik wie beim Raster, nur sind es zwoelf Anfasser statt eines
            ' Rasters. NICHT klemmen: ein herausgezogener Rand liegt ausserhalb des Bildes.
            If ShowsEnvelope(vm) Then
                Dim envRect = GetDisplayedImageRect(canvas, vm)
                If envRect.Width > 0 AndAlso envRect.Height > 0 Then
                    Dim envPos = e.GetPosition(canvas)
                    If vm.TryBeginEnvelopeDrag((envPos.X - envRect.Left) / envRect.Width * 100.0,
                                               (envPos.Y - envRect.Top) / envRect.Height * 100.0,
                                               CornerHandleTolerance / envRect.Width * 100.0,
                                               CornerHandleTolerance / envRect.Height * 100.0) Then
                        _isEnvelopeDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            ' VERFLUESSIGEN: ein Pinsel, kein Anfasser. Jeder Druck mit der linken Taste aufs Bild
            ' beginnt einen Zug; NICHT klemmen, der Pinselkreis darf am Rand halb daneben liegen.
            If ShowsLiquify(vm) AndAlso e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed Then
                Dim liqRect = GetDisplayedImageRect(canvas, vm)
                If liqRect.Width > 0 AndAlso liqRect.Height > 0 Then
                    Dim liqPos = e.GetPosition(canvas)
                    If BrushCircleTouchesImage(liqPos, liqRect, vm) AndAlso
                       vm.BeginLiquifyStroke((liqPos.X - liqRect.Left) / liqRect.Width * 100.0,
                                             (liqPos.Y - liqRect.Top) / liqRect.Height * 100.0) Then
                        _isLiquifyStroking = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            If ShowsLines(vm) Then
                Dim linesRect = GetDisplayedImageRect(canvas, vm)
                If linesRect.Width > 0 AndAlso linesRect.Height > 0 Then
                    ' NICHT klemmen: eine Linie darf ueber die Bildkante hinaus gezogen werden, und
                    ' ihr Griff liegt dann halb daneben.
                    Dim lPos = e.GetPosition(canvas)
                    Dim lx = (lPos.X - linesRect.Left) / linesRect.Width * 100.0
                    Dim ly = (lPos.Y - linesRect.Top) / linesRect.Height * 100.0
                    Dim slopX = CornerHandleTolerance / linesRect.Width * 100.0
                    Dim slopY = CornerHandleTolerance / linesRect.Height * 100.0
                    ' Erst schauen, ob eine vorhandene Linie gemeint ist - sonst legte jeder Klick
                    ' eine neue an und die bestehende waere nicht mehr zu fassen.
                    If vm.TryBeginLineDrag(lx, ly, slopX, slopY) Then
                        _isLineDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                    ' Auf freier Flaeche eine neue Linie aufziehen.
                    If vm.BeginneNeueLinie(lx, ly) Then
                        _isLineDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            If vm IsNot Nothing AndAlso (vm.CurrentTool = EditorTool.Selection OrElse vm.CurrentTool = EditorTool.Mask) Then
                TraceStagePress("Auswahl oder Maske bekommt den Druck", e, canvas, vm)
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                Dim rawPos = e.GetPosition(canvas)
                Dim pos = ClampPointToRect(rawPos, imageRect)
                ' VERLAUF: erst schauen, ob ein Griff des markierten Verlaufs gemeint ist - sonst
                ' zieht jeder Klick einen neuen auf und der bestehende waere nur ueber die Regler
                ' erreichbar.
                ' OBJEKTAUSWAHL: ein Klick oder ein Rahmen, und das Modell liefert die Maske des
                ' getroffenen Objekts. Vor dem Verlaufszweig, weil dieser jeden Klick als neuen
                ' Verlauf nimmt. Mit Alt wird das Objekt wieder weggenommen - dieselbe Geste wie
                ' ueberall sonst fuer "das gehoert NICHT dazu".
                ' Im Verschieben-Modus wird nichts gezeichnet - der Klick geht an den Objektweg
                ' weiter unten.
                If vm.CurrentTool = EditorTool.Mask AndAlso vm.IsMaskMoveMode Then
                    ' Zuerst die MASKE selbst: liegt der Druckpunkt in ihr, wird sie verschoben.
                    ' Nur wenn nicht, geht der Klick an die Objekte weiter unten - so bleibt beides
                    ' im selben Modus erreichbar, ohne dass man umschalten muss.
                    If vm.TryBeginMaskMove((pos.X - imageRect.Left) / imageRect.Width * 100.0,
                                                   (pos.Y - imageRect.Top) / imageRect.Height * 100.0) Then
                        _isMaskMoveDragging = True
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                ElseIf vm.CurrentTool = EditorTool.Mask AndAlso vm.IsMaskObjectMode Then
                    BeginSubjectDrag(e, canvas, imageRect, isMask:=True)
                    e.Handled = True
                    Return
                ElseIf vm.CurrentTool = EditorTool.Mask AndAlso vm.IsMaskColorRangeMode Then
                    Dim mPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                    Dim nPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                    Dim laeuft = vm.SetSelectionColorRangeMask(mPct, nPct)
                    e.Handled = True
                    Return
                End If
                If TakesGradientDrag(vm) Then
                    Dim gxPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                    Dim gyPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                    ' Die Drehpunkte liegen dort, wo das Overlay sie zeichnet: im sichtbaren Ausschnitt.
                    Dim visibleArea = Me.FindControl(Of GradientMaskOverlayControl)("GradientMaskOverlay")?.VisibleImageArea(inPercent:=True)
                    If Not vm.TryBeginGradientHandleDrag(gxPct, gyPct,
                                                         GradientSlopPixels / imageRect.Width * 100.0,
                                                         GradientSlopPixels / imageRect.Height * 100.0, visibleArea) Then
                        ' Mindestweg eines neuen Verlaufs, ebenfalls in Bildschirmpunkten: darunter war
                        ' es ein Klick.
                        Const minimumDragPixels As Double = 4.0
                        vm.BeginGradientMaskDrag(gxPct, gyPct,
                                                 minimumDragPixels / imageRect.Width * 100.0,
                                                 minimumDragPixels / imageRect.Height * 100.0)
                    End If
                    _isGradientDragging = True
                    e.Pointer.Capture(canvas)
                    e.Handled = True
                    Return
                End If
                If vm.SelectionMode = "Move" Then
                    Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                    Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                    Const hitSlopPixels As Double = 10.0
                    Dim hitSlopXPercent = hitSlopPixels / imageRect.Width * 100.0
                    Dim hitSlopYPercent = hitSlopPixels / imageRect.Height * 100.0
                    ' EIN DRUCK INNERHALB DER LAUFENDEN AUSWAHL MEINT DIE AUSWAHL, auch wenn eine
                    ' Ebene darunter liegt. Sonst fing die getroffene Ebene ihn ab und der Zug
                    ' verschob SIE - auf einer Bild-Ebene war die Auswahl damit gar nicht mehr zu
                    ' bewegen (Nutzerbefund). Der Rahmen der markierten Ebene laesst denselben Druck
                    ' schon durch (vierter Fall in OnTextOverlayPointerPressed); hier stand das
                    ' Gegenstueck noch aus, und die beiden Stellen gehoeren zusammen.
                    Dim pressInsideSelection = vm.HasActiveSelection AndAlso IsPointInsideSelection(rawPos, imageRect, vm)
                    Dim hitIndex = If(pressInsideSelection, -1,
                                      vm.HitTestAnnotation(xPct, yPct, hitSlopXPercent, hitSlopYPercent))
                    ' Trifft der Klick AUSSERHALB eine Ebene, ist die Bildauswahl nicht mehr
                    ' gemeint und wird vor dem Ebenenwechsel abgewählt. Auf FREIER Fläche darf
                    ' derselbe erste Druck dagegen einen neuen Auswahlrahmen anfangen; dort wird
                    ' erst ein Klick ohne Zug beim Loslassen als Abwählen gewertet.
                    TraceStagePress($"Auswahlwerkzeug, Objekttreffer {hitIndex} bei {xPct:0.0} %, {yPct:0.0} % (in Auswahl {pressInsideSelection})", e, canvas, vm)
                    ' IM UNTERMODUS VERSCHIEBEN BEWEGT EIN ZUG IN EINER FREIEN PIXELAUSWAHL IHREN
                    ' INHALT: er wird beim ersten Zug zur Ebene herausgehoben, mit ALT als Kopie
                    ' (EditorViewModel.BeginSelectionContentMove). Die Laufameisen allein verschiebt
                    ' ein Zug in der Auswahl bei Rechteck, Ellipse und Lasso. Eine Maske verschiebt
                    ' sich weiter selbst, darunter im Zweig clickedInsideSelection.
                    If pressInsideSelection AndAlso vm.CurrentTool = EditorTool.Selection AndAlso vm.CanMoveSelectionContent Then
                        TraceStagePress($"in der Auswahl: Inhalt verschieben (ALT {e.KeyModifiers.HasFlag(KeyModifiers.Alt)})", e, canvas, vm)
                        _isSelectionMoveDragging = True
                        _selectionMoveCarriesContent = True
                        _selectionContentMoveStarted = False
                        _selectionContentMoveOwned = False
                        _selectionContentMoveCopies = e.KeyModifiers.HasFlag(KeyModifiers.Alt)
                        _selectionContentMoveStart = rawPos
                        _selectionMoveLastPoint = pos
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                    If hitIndex >= 0 AndAlso vm.HasActiveSelection Then
                        vm.ClearSelection()
                        _selectionClickOutsideActiveSelection = False
                        UpdateSelectionOverlayVisibility()
                    End If
                    If hitIndex >= 0 Then
                        Dim wasSelectedBefore = hitIndex >= 0 AndAlso hitIndex < vm.TextAnnotations.Count AndAlso
                                                vm.IsAnnotationSelected(vm.TextAnnotations(hitIndex))
                        SelectAnnotationFromCanvas(vm, hitIndex, e.KeyModifiers)
                        If e.ClickCount >= 2 AndAlso vm.HasSelectedAnnotation AndAlso Not vm.HasMultiAnnotationSelection Then
                            vm.OpenSelectedAnnotationTool()
                            e.Handled = True
                            Return
                        End If
                        If vm.CurrentTool = EditorTool.Text Then FocusTextOverlayEditor()
                        ' Auswahl + Ziehen in EINER Geste: der Selektions-Setter hat das TextOverlay
                        ' synchron positioniert - den Move-Drag direkt auf DIESEM Press starten, statt
                        ' ein Loslassen und erneutes Anklicken zu verlangen.
                        Dim overlayAfterSelect = Me.FindControl(Of Border)("TextOverlay")
                        If overlayAfterSelect IsNot Nothing AndAlso overlayAfterSelect.IsVisible AndAlso
                           StartsMoveDragOnSelectPress(vm, wasSelectedBefore) Then
                            OnTextOverlayPointerPressed(overlayAfterSelect, e)
                        End If
                        e.Handled = True
                        Return
                    ElseIf AllowsObjectMarquee(vm) AndAlso Not pressInsideSelection Then
                        ' Untermodus "Verschieben": ein Zug auf freier Fläche zieht das OBJEKT-Auswahl-
                        ' rechteck auf und markiert alles, was es berührt. Ein Klick ohne Zug hebt wie
                        ' bisher die Auswahl auf (das entscheidet die Zugschwelle beim Loslassen). Eine
                        ' vorhandene Auswahl hat Vorrang und wird direkt an ihrer Form verschoben.
                        ' Die Bühne verschiebt man hier weiterhin mit der RECHTEN Maustaste.
                        TraceStagePress("Auswahlwerkzeug: Objektrahmen aufziehen", e, canvas, vm)
                        BeginObjectMarquee(e.GetPosition(canvas))
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    ElseIf vm.HasSelectedAnnotation AndAlso Not pressInsideSelection Then
                        ' Ein Druck IN der Auswahl waehlt die Ebene NICHT ab: sie ist das Ziel, aus
                        ' dem als Naechstes ausgeschnitten oder gemalt wird, und der Zug gilt der
                        ' Auswahl, nicht ihr.
                        vm.SelectedAnnotationIndex = -1
                    End If
                    ' Ein Buehnen-Pan stand hier einmal als letzter Zweig. Er war unerreichbar,
                    ' seit der Objekt-Rahmen im Verschieben-Modus gilt (AllowsObjectMarquee faengt
                    ' den Fall darueber ab), und er waere jetzt auch falsch: der Untermodus
                    ' verschiebt die AUSWAHL, und ohne Auswahl gibt es nichts zu verschieben.
                    ' Die Buehne bewegt man mit der rechten Maustaste, der Leertaste oder dem Knopf.
                End If
                ' Die Modi, in denen EIN KLICK die Auswahl bildet. Die Objektauswahl gehoert dazu,
                ' auch wenn sie daneben einen Rahmen kennt: ohne sie begann ein Klick in eine bestehende Auswahl
                ' bei "Neu" ein Verschieben statt das angeklickte Objekt zu waehlen, und ein Klick
                ' daneben stand beim Loslassen als Abwaehlen an, waehrend das Modell noch rechnete.
                Dim rangeClickMode = vm.SelectionMode = "MagicWand" OrElse vm.SelectionMode = "ColorRange" OrElse
                                     vm.SelectionMode = "LuminanceRange" OrElse vm.SelectionMode = "Subject"
                Dim clickedInsideSelection = vm.HasActiveSelection AndAlso Not rangeClickMode AndAlso IsPointInsideSelection(rawPos, imageRect, vm)
                If clickedInsideSelection Then
                    If vm.SelectionMode = "Move" OrElse vm.SelectionCombineMode = "New" Then
                        TraceStagePress($"in der bestehenden Auswahl: Auswahl verschieben (Verknuepfung {vm.SelectionCombineMode})", e, canvas, vm)
                        _isSelectionMoveDragging = True
                        _selectionMoveLastPoint = pos
                        vm.BeginSelectionMoveTransaction()
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    End If
                    ' Add/Subtract/Intersect starten auch innerhalb der bestehenden Auswahl eine neue
                    ' Kandidatenform; nur "Neu" nutzt den Treffer zum Verschieben der Auswahl.
                End If
                ' Ein Klick AUSSERHALB hebt die Auswahl nur auf, wenn ein Klick dort das auch bedeuten soll:
                ' im Verschieben-Modus oder bei "Neu". In Hinzufügen/Abziehen/Schnittmenge beginnt ein Klick
                ' außerhalb eine WEITERE Region und darf die bestehende Auswahl/Maske NIE löschen - sonst
                ' löscht ein Lasso im +-Modus, das außerhalb ansetzt, die vorhandene Auswahl statt sie zu
                ' ergänzen.
                _selectionClickOutsideActiveSelection = vm.HasActiveSelection AndAlso
                                                        Not rangeClickMode AndAlso
                                                        Not clickedInsideSelection AndAlso
                                                        (vm.SelectionMode = "Move" OrElse vm.SelectionCombineMode = "New")
                _selectionGestureStart = rawPos
                _selectionGestureMoved = False
                _selectionDragReplacesExisting = vm.HasActiveSelection AndAlso
                                                 Not rangeClickMode AndAlso
                                                 vm.SelectionCombineMode = "New" AndAlso
                                                 Not clickedInsideSelection
                ' Die alte Auswahl sofort wegnehmen: sie wird durch den beginnenden Zug ersetzt, und
                ' sie noch bis zum ersten Zwischenstand stehen zu lassen sieht aus, als kaeme die
                ' neue zur alten hinzu.
                If _selectionDragReplacesExisting Then HideCurrentSelectionOverlay()
                TraceStagePress($"Auswahlwerkzeug Modus {vm.SelectionMode} (Verknuepfung {vm.SelectionCombineMode}, " &
                                $"daneben={_selectionClickOutsideActiveSelection}, ersetzt={_selectionDragReplacesExisting})", e, canvas, vm)
                Select Case vm.SelectionMode
                    Case "Move"
                        ' Verschieben betrifft nur die vorhandene Auswahl (siehe oben). Auf freier
                        ' Fläche beginnt der ERSTE Zug einen neuen Rechteckrahmen; ohne Bewegung
                        ' entscheidet der Release-Zweig weiterhin "Abwählen".
                        _selectionStart = rawPos
                        _selectionEnd = rawPos
                        _isSelectionDragging = True
                        e.Pointer.Capture(canvas)
                        UpdateSelectionOverlayFromDrag()
                    Case "MagicWand"
                        ' Einzelklick: zusammenhängende Farbfläche wählen (kein Ziehen).
                        Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                        Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                        Dim ignored = vm.SetSelectionMagicWand(xPct, yPct)
                    Case "ColorRange"
                        Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                        Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                        Dim ignored = vm.SetSelectionColorRangeMask(xPct, yPct, isMask:=False)
                    Case "Subject"
                        ' Dasselbe Werkzeug wie im Maskenpanel, nur ist das Ergebnis hier eine
                        ' AUSWAHL. Alt nimmt ein Objekt wieder weg - dieselbe Geste wie dort.
                        BeginSubjectDrag(e, canvas, imageRect, isMask:=False)
                    Case "LuminanceRange"
                        ' Die Auswahl entsteht beim Wechsel in den Modus und wird von den Reglern aktualisiert.
                    Case "Lasso"
                        _lassoPoints.Clear()
                        _lassoPoints.Add(rawPos)
                        _lassoMinimumPointDistance = 1.25
                        _isLassoDrawing = True
                        e.Pointer.Capture(canvas)
                    Case "Brush"
                        ' Masken-Pinsel: Strich in Display-Prozent sammeln, Live-Rot zeigen, auf Release committen.
                        _maskBrushPoints.Clear()
                        _maskBrushPressures.Clear()
                        BeginBrushInput(e)
                        ' Der erste Punkt ist der Zeiger selbst; das Glätten setzt hier nur an. Nicht
                        ' auf den Bildrand geklemmt, sondern bis einen Radius hinaus (ClampToBrushReach).
                        SmoothBrushPosition(rawPos, vm)
                        Dim brushPos = ClampToBrushReach(rawPos, imageRect, vm)
                        _maskBrushPoints.Add(New Avalonia.Point((brushPos.X - imageRect.Left) / imageRect.Width * 100.0,
                                                                (brushPos.Y - imageRect.Top) / imageRect.Height * 100.0))
                        _maskBrushPressures.Add(ReadBrushPressure(e, canvas))
                        _maskBrushLastScreenPoint = brushPos
                        BeginBrushLineConstraint(rawPos)
                        _isMaskBrushDrawing = True
                        e.Pointer.Capture(canvas)
                        RefreshMaskBrushLive(vm)
                        UpdateSelectionBrushOverlay(imageRect, vm)
                    Case Else   ' Rectangle, Ellipse - Rechteck aufziehen
                        _selectionStart = rawPos
                        _selectionEnd = rawPos
                        _isSelectionDragging = True
                        e.Pointer.Capture(canvas)
                        UpdateSelectionOverlayFromDrag()
                End Select
                e.Handled = True
                Return
            End If

            If vm IsNot Nothing AndAlso vm.CurrentTool = EditorTool.Retouch Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                ' NICHT auf den Bildrand klemmen: ein Ansetzen knapp ausserhalb meint den Teil des
                ' Pinselkreises, der ueber dem Bild liegt. AddRetouchSpot begrenzt den Mittelpunkt
                ' auf einen Radius Abstand, das Zeichnen klemmt auf die Bitmapgrenzen.
                Dim pos = e.GetPosition(canvas)
                Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0

                ' Alt+Klick setzt nur die Quelle des Stempels und beginnt keinen Zug - wie in
                ' Bildbearbeitungen ueblich. Beim Verwischen gibt es keine Quelle, dort bleibt der
                ' Modifikator wirkungslos.
                If vm.IsCloneMode AndAlso e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                    vm.SetCloneSource(xPct, yPct)
                    UpdateCloneSourceMarker(pos, imageRect, vm)
                    e.Handled = True
                    Return
                End If

                vm.AddRetouchSpot(xPct, yPct)
                _lastRetouchPoint = New Avalonia.Point(xPct, yPct)
                BeginBrushLineConstraint(pos)
                _isRetouching = True
                e.Pointer.Capture(canvas)
                e.Handled = True
                Return
            End If

            If vm IsNot Nothing AndAlso vm.CurrentTool = EditorTool.Draw AndAlso String.IsNullOrEmpty(vm.PendingInsertKind) Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                ' ROTE AUGEN (Art des Bildpinsels): ein Klick ist ein fertiger Schritt, kein Zug. Kein
                ' Fang, kein Loslassen - der Pinselkreis sagt, wie weit er wirkt. Nicht auf den Bildrand
                ' geklemmt, wie bei der Retusche: ein Ansetzen knapp daneben meint den Teil des Kreises
                ' ueber dem Bild.
                If vm.IsRedEyeMode Then
                    Dim clickPos = e.GetPosition(canvas)
                    vm.RemoveRedEyeAt((clickPos.X - imageRect.Left) / imageRect.Width * 100.0,
                                      (clickPos.Y - imageRect.Top) / imageRect.Height * 100.0)
                    e.Handled = True
                    Return
                End If
                ' MAGISCHER RADIERER (Art des Bildpinsels): ebenfalls ein Klick. Er nimmt die Flaeche
                ' aehnlicher Farbe an der Stelle weg; ein Klick neben das Bild tut nichts.
                If vm.IsMagicEraserMode Then
                    Dim clickPos = e.GetPosition(canvas)
                    If imageRect.Contains(clickPos) Then
                        vm.MagicEraseAt((clickPos.X - imageRect.Left) / imageRect.Width * 100.0,
                                        (clickPos.Y - imageRect.Top) / imageRect.Height * 100.0)
                    End If
                    e.Handled = True
                    Return
                End If
                _hideBrushPreviewAfterBake = False
                _brushPoints.Clear()
                _brushPressures.Clear()
                BeginBrushInput(e)
                Dim brushStart = SmoothBrushPosition(e.GetPosition(canvas), vm)
                BeginBrushLineConstraint(brushStart)
                AddBrushPoint(brushStart, imageRect, ReadBrushPressure(e, canvas))
                _isBrushDrawing = True
                ShowBrushPreviewLine(True)
                UpdateBrushPreviewLine(imageRect, vm)
                e.Pointer.Capture(canvas)
                e.Handled = True
                Return
            End If

            If vm IsNot Nothing Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width > 0 AndAlso imageRect.Height > 0 Then
                    ' Ein fertiger Pfad darf Anfasser weit über die Bildkante hinaus haben. Für
                    ' seine Trefferprüfung darf der Druck deshalb NICHT auf die Bildfläche geklemmt
                    ' werden - sonst wird jeder äußere Griff als nächster Punkt am Bildrand gelesen
                    ' und ist nicht mehr greifbar. Beim freien Pfadentwurf bleibt das bisherige
                    ' Klemmen bestehen; dort setzt ein Klick einen neuen Stützpunkt.
                    Dim rawPos = e.GetPosition(canvas)
                    Dim pos = If(vm.CanEditPathNodes, rawPos, ClampPointToRect(rawPos, imageRect))
                    Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
                    Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
                    Const hitSlopPixels As Double = 10.0
                    Dim hitSlopXPercent = hitSlopPixels / imageRect.Width * 100.0
                    Dim hitSlopYPercent = hitSlopPixels / imageRect.Height * 100.0

                    ' PFAD hat VORRANG vor dem Objekt-Treffer: ein Stuetzpunkt liegt zwangslaeufig auf
                    ' dem Pfad, den er beschreibt. Ginge der Klick zuerst an die Objekte, waere jeder
                    ' Versuch, einen Punkt zu ziehen, ein Verschieben des ganzen Objekts.
                    If vm.IsPathPenActive OrElse vm.CanEditPathNodes Then
                        Const pathSlopPixels As Double = 12.0
                        ' DOPPELKLICK schliesst den Entwurf offen ab - derselbe Abschluss wie die
                        ' Eingabetaste, nur ohne die Hand von der Maus zu nehmen.
                        If vm.HasPathDraft AndAlso e.ClickCount >= 2 Then
                            vm.FinishPathDraft(keep:=True)
                            UpdateSliderLayout()
                            e.Handled = True
                            Return
                        End If
                        If vm.TryBeginPathPointer(xPct, yPct,
                                                  pathSlopPixels / imageRect.Width * 100.0,
                                                  pathSlopPixels / imageRect.Height * 100.0,
                                                  e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                                                  e.KeyModifiers.HasFlag(KeyModifiers.Alt),
                                                  e.ClickCount >= 2,
                                                  e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Then
                            _isPathPointerActive = True
                            e.Pointer.Capture(canvas)
                            e.Handled = True
                            Return
                        End If
                    End If

                    Dim hitIndex = vm.HitTestAnnotation(xPct, yPct, hitSlopXPercent, hitSlopYPercent)

                    ' In Anpassungswerkzeugen (Anpassen/Farbe/Effekte/Rahmen/Filter) UND im
                    ' VERSCHIEBEN-Werkzeug hebt ein Klick in den freien Bereich - kein Objekt getroffen,
                    ' außerhalb der Auswahl/Maske - die Auswahl UND Maske auf (
                    ' fürs Verschieben-Werkzeug nachgezogen: Laufameisen bzw. rotes Overlay
                    ' blieben dort stehen, obwohl man sichtbar daneben geklickt hatte).
                    If hitIndex < 0 AndAlso
                       (EditorViewModel.IsObjectAdjustTool(vm.CurrentTool) OrElse vm.CurrentTool = EditorTool.Move) AndAlso
                       vm.HasActiveSelection AndAlso Not vm.IsPointInsideSelectionPercent(xPct, yPct) Then
                        vm.ClearSelection()
                        UpdateSelectionOverlayVisibility()
                    End If

                    If hitIndex >= 0 Then
                        Dim wasSelectedBefore = hitIndex >= 0 AndAlso hitIndex < vm.TextAnnotations.Count AndAlso
                                                vm.IsAnnotationSelected(vm.TextAnnotations(hitIndex))
                        SelectAnnotationFromCanvas(vm, hitIndex, e.KeyModifiers)
                        If e.ClickCount >= 2 AndAlso vm.HasSelectedAnnotation AndAlso Not vm.HasMultiAnnotationSelection Then
                            vm.OpenSelectedAnnotationTool()
                            e.Handled = True
                            Return
                        End If
                        If vm.CurrentTool = EditorTool.Text Then FocusTextOverlayEditor()
                        ' Auswahl + Ziehen in EINER Geste: der Selektions-Setter hat das TextOverlay
                        ' synchron positioniert - den Move-Drag direkt auf DIESEM Press starten, statt
                        ' ein Loslassen und erneutes Anklicken zu verlangen.
                        Dim overlayAfterSelect = Me.FindControl(Of Border)("TextOverlay")
                        If overlayAfterSelect IsNot Nothing AndAlso overlayAfterSelect.IsVisible AndAlso
                           StartsMoveDragOnSelectPress(vm, wasSelectedBefore) Then
                            OnTextOverlayPointerPressed(overlayAfterSelect, e)
                        End If
                        e.Handled = True
                        Return
                    ElseIf AllowsObjectMarquee(vm) Then
                        ' Freie Flaeche, kein scharfgestellter Objekttyp: ein Zug zieht ein
                        ' AUSWAHLRECHTECK auf und markiert alle Objekte, die es beruehrt.
                        BeginObjectMarquee(e.GetPosition(canvas))
                        e.Pointer.Capture(canvas)
                        e.Handled = True
                        Return
                    ElseIf vm.HasSelectedAnnotation Then
                        vm.SelectedAnnotationIndex = -1
                        If IsLayerPlacementTool(vm.CurrentTool) Then
                            e.Handled = True
                            Return
                        End If
                    ElseIf Not String.IsNullOrEmpty(vm.PendingInsertKind) Then
                        Dim pendingKind = vm.PendingInsertKind
                        If pendingKind = "Image" Then
                            PlacePendingImageAsync(xPct, yPct)
                        Else
                            vm.AddAnnotationAt(pendingKind, xPct, yPct)
                            If vm.CurrentTool = EditorTool.Text Then FocusTextOverlayEditor()
                        End If
                        e.Handled = True
                        Return
                    ElseIf IsLayerPlacementTool(vm.CurrentTool) Then
                        e.Handled = True
                        Return
                    End If
                End If
            End If

            If vm IsNot Nothing AndAlso Not vm.ShowBeforeImage Then
                Return
            End If

            _isDraggingSlider = True
            e.Pointer.Capture(canvas)
            MoveSlider(e.GetPosition(canvas).X, canvas)
            e.Handled = True
        End Sub

        Private Sub ClearEditorSelections(vm As EditorViewModel)
            If vm Is Nothing Then Return

            If _isSelectionDragging OrElse _isLassoDrawing OrElse _isSelectionMoveDragging Then
                CancelSelectionDrag()
            End If
            _isCropDragging = False
            _cropDragMode = CropDragMode.None
            If _isTextDragging Then vm.EndSelectedAnnotationPlacementEdit()
            _isTextDragging = False
            _textDragMode = TextDragMode.None
            HideTextSizeBadge()
            HideTextSnapGuides()

            If vm.HasSelectedAnnotation OrElse Not String.IsNullOrEmpty(vm.PendingInsertKind) Then
                vm.SelectedAnnotationIndex = -1
                vm.PendingInsertKind = ""
            End If
            If vm.HasActiveSelection Then vm.ClearSelection()
            If vm.HasCropChanges Then vm.ClearPendingCrop()

            ' Ein Klick neben das Bild beendet die aktuelle Bearbeitung. Ohne Ziel soll danach
            ' kein platzierendes oder formendes Werkzeug "leer" aktiv bleiben: wie in Photoshop
            ' landet man im universellen Objekt-Auswahlmodus. Der Helfer prüft die Restziele, damit
            ' er nicht etwa eine noch offene Maske oder Auswahl unbemerkt verlässt.
            ActivateObjectSelectionToolIfNothingIsSelected(vm)

            HideSelectionDragOverlay()
            UpdateSelectionOverlayVisibility()
            UpdateSliderLayout()
        End Sub

        ''' <summary>Setzt nach einer echten Komplett-Abwahl den neutralen Standardzustand. Das
        ''' Auswahlwerkzeug ist dabei primär die Objekt-/Ebenenauswahl; "Verschieben" markiert per
        ''' Klick oder Rahmen und verschiebt erst einen schon markierten Treffer.</summary>
        Private Shared Sub ActivateObjectSelectionToolIfNothingIsSelected(vm As EditorViewModel)
            If vm Is Nothing OrElse vm.HasSelectedAnnotation OrElse vm.HasSelectedAdjustmentLayer OrElse
               vm.IsEditingLayerMask OrElse vm.HasActiveSelection OrElse
               Not String.IsNullOrEmpty(vm.PendingInsertKind) Then Return
            ' Diese Werkzeuge bearbeiten das BILD, nicht die gerade markierte Ebene. Ein Klick ins
            ' Leere beendet daher nur die Ebenenauswahl; der Arbeitskontext (Crop/Drehen,
            ' Bildgröße oder Verzerren) muss sichtbar und bedienbar bleiben.
            ' DAS MASKENWERKZEUG GEHOERT DAZU, aus demselben Grund wie im Ebenenpanel: eine Ebene
            ' abzuwaehlen heisst "kein Ziel mehr", nicht "anderes Werkzeug" (Nutzerbefund
            ' 21.09.2026). Die Regel steht in beiden Ansichten gleich.
            If vm.CurrentTool = EditorTool.Transform OrElse vm.CurrentTool = EditorTool.Resize OrElse
               vm.CurrentTool = EditorTool.Warp OrElse vm.CurrentTool = EditorTool.Mask Then Return
            vm.CurrentTool = EditorTool.Selection
            vm.SelectionMode = "Move"
        End Sub

        Private Sub OnSliderPointerMoved(sender As Object, e As PointerEventArgs)
            Dim pointerCanvas = TryCast(sender, Canvas)
            If pointerCanvas IsNot Nothing Then _lastCanvasPointer = e.GetPosition(pointerCanvas)
            ' Trackpad-Modus: erst die Bewegung macht aus dem Druck ein Verschieben.
            If _trackpadPendingPress IsNot Nothing Then
                Dim stage = Me.FindControl(Of Canvas)("PreviewCanvas")
                If stage Is Nothing OrElse Not e.GetCurrentPoint(stage).Properties.IsLeftButtonPressed Then
                    _trackpadPendingPress = Nothing
                    Return
                End If
                Dim now = e.GetPosition(stage)
                If Math.Abs(now.X - _trackpadPendingStart.X) <= TrackpadPanThreshold AndAlso
                   Math.Abs(now.Y - _trackpadPendingStart.Y) <= TrackpadPanThreshold Then
                    e.Handled = True
                    Return
                End If
                _trackpadPendingPress = Nothing
                _panStartX = _trackpadPendingStart.X
                _panStartY = _trackpadPendingStart.Y
                _panStartOffsetX = _panX
                _panStartOffsetY = _panY
                _isPanDragging = True
            End If
            If _isStraightenLineDragging AndAlso pointerCanvas IsNot Nothing Then
                ' Wie bei den anderen Zuegen: ohne gedrueckte Taste ist die Geste vorbei (Stift
                ' abgehoben, Loslassen verloren).
                If Not e.GetCurrentPoint(pointerCanvas).Properties.IsLeftButtonPressed Then
                    FinishStraightenLine(e.GetPosition(pointerCanvas), e.Pointer)
                Else
                    ShowStraightenLine(_straightenLineStart, e.GetPosition(pointerCanvas))
                End If
                e.Handled = True
                Return
            End If
            ' EIN ZUG ENDET NICHT IMMER MIT EINEM LOSLASSEN. Beim Zeichenstift bleibt dieses Ereignis
            ' aus, wenn der Stift vom Tablett abgehoben wird und dessen Naehe verlaesst; der Fang
            ' bleibt dabei bestehen, ein Fangverlust rettet also nichts. Ohne die Pruefung hier malte
            ' der Pinsel danach beim blossen Darueberfahren weiter, und Auswahl- oder Zuschnittzuege
            ' liefen dem Zeiger hinterher. Bewegt sich der Zeiger, ohne dass IRGENDEINE Taste
            ' gedrueckt ist, ist die Geste vorbei: sie wird auf demselben Weg abgeschlossen wie beim
            ' Loslassen, damit der begonnene Strich erhalten bleibt statt verworfen zu werden.
            If HasActivePointerGesture() Then
                Dim buttons = e.GetCurrentPoint(Me).Properties
                If Not buttons.IsLeftButtonPressed AndAlso Not buttons.IsRightButtonPressed AndAlso
                   Not buttons.IsMiddleButtonPressed Then
                    FinishPointerGesture(e)
                    Return
                End If
            End If

            If _objectMarqueeActive Then
                Dim marqueeCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                If marqueeCanvas IsNot Nothing Then
                    _objectMarqueeEnd = e.GetPosition(marqueeCanvas)
                    UpdateObjectMarqueeVisual()
                    e.Handled = True
                    Return
                End If
            End If
            Dim cursorCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim cursorVm = TryCast(DataContext, EditorViewModel)
            If cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing Then
                _lastBrushCursorPosition = e.GetPosition(cursorCanvas)
                UpdateBrushCursorPreview(e.GetPosition(cursorCanvas), GetDisplayedImageRect(cursorCanvas, cursorVm), cursorVm)
                UpdateMousePositionText(e.GetPosition(cursorCanvas), GetDisplayedImageRect(cursorCanvas, cursorVm), cursorVm)
                UpdateRulerMarkers(e.GetPosition(cursorCanvas))
            End If

            Dim guideHoverIsVertical As Boolean = False
            Dim guideHoverIndex As Integer = -1
            If _showRulers AndAlso Not _isGuideDragging AndAlso cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing Then
                guideHoverIndex = HitTestGuide(e.GetPosition(cursorCanvas), GetDisplayedImageRect(cursorCanvas, cursorVm),
                                               cursorVm, guideHoverIsVertical)
            End If

            Dim gradientCursor As Cursor = Nothing
            If cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing Then
                gradientCursor = UpdateGradientHover(cursorCanvas, cursorVm, e)
            End If

            ' Die Ecken der Resize-Griffe und der Rotier-Griff ragen per negativem Margin über die
            ' Bounds des TextOverlay-Borders hinaus (siehe Kommentar in OnSliderPointerPressed) -
            ' Zeigerpositionen dort landen direkt auf diesem Canvas statt auf dem Border, weshalb
            ' der passende Cursor hier zusätzlich zu UpdateTextOverlayHoverCursor gesetzt werden muss.
            If cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing AndAlso cursorVm.IsPickingColorFromImage Then
                ' Muss vor den übrigen Zweigen geprüft werden - sonst überschreibt der ElseIf-Fallback
                ' unten bei jeder Mausbewegung den einmalig in OnViewModelPropertyChanged gesetzten
                ' Pipetten-Cursor sofort wieder mit Nothing.
                cursorCanvas.Cursor = GetPipetteCursor()

                ' Live-Vorschau für den Farbkreis im ColorMixer: nur solange der Zeiger wirklich über dem
                ' Bild steht, sonst zeigt der Kreis wieder die gewählte Farbe.
                Dim pickRect = GetDisplayedImageRect(cursorCanvas, cursorVm)
                Dim pickPoint = e.GetPosition(cursorCanvas)
                If pickRect.Contains(pickPoint) Then
                    cursorVm.ColorPickPreview = SampleDisplayedColor(cursorVm, pickRect, pickPoint)
                Else
                    cursorVm.ColorPickPreview = Nothing
                End If
                ' Die Anzeige an der Pipette nennt, was der Klick übernähme - dieselbe Stelle wie
                ' beim Klick (OnSliderPointerPressed), das ViewModel weiß, woher die Pipette misst.
                Dim pickReadout As Color? = Nothing
                If cursorVm.ColorPickPreview.HasValue AndAlso pickRect.Width > 0 AndAlso pickRect.Height > 0 Then
                    Dim clampedPick = ClampPointToRect(pickPoint, pickRect)
                    pickReadout = cursorVm.ResolveColorPickReadout(cursorVm.ColorPickPreview,
                                                                   (clampedPick.X - pickRect.Left) / pickRect.Width,
                                                                   (clampedPick.Y - pickRect.Top) / pickRect.Height)
                End If
                UpdatePickColorBadge(cursorCanvas, pickPoint, pickReadout)
            ElseIf cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing AndAlso cursorVm.IsStraightenLineActive Then
                ' Linie ziehen: der naechste Zug legt eine Linie, das Fadenkreuz sagt das. Auch hier
                ' vor dem Rueckfall unten, der den Zeiger sonst je Bewegung zuruecksetzte.
                cursorCanvas.Cursor = New Cursor(StandardCursorType.Cross)
            ElseIf _isPanMode AndAlso cursorCanvas IsNot Nothing Then
                ' Verschieben faengt jeden Klick ab (OnSliderPointerPressed) - der Zeiger sagt das.
                cursorCanvas.Cursor = New Cursor(StandardCursorType.Hand)
            ElseIf _isGuideDragging AndAlso cursorCanvas IsNot Nothing Then
                cursorCanvas.Cursor = If(_guideDragIsVertical, GuideCursorVertical, GuideCursorHorizontal)
            ElseIf guideHoverIndex >= 0 AndAlso cursorCanvas IsNot Nothing Then
                cursorCanvas.Cursor = If(guideHoverIsVertical, GuideCursorVertical, GuideCursorHorizontal)
            ElseIf gradientCursor IsNot Nothing Then
                cursorCanvas.Cursor = gradientCursor
            ElseIf Not _isPanDragging AndAlso Not _isCropDragging AndAlso Not _isBrushDrawing AndAlso
               Not _isRetouching AndAlso Not _isTextDragging AndAlso Not _isDraggingSlider AndAlso Not _isSelectionDragging AndAlso Not _isSelectionMoveDragging AndAlso Not _isLassoDrawing AndAlso
               cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing AndAlso
               cursorVm.HasSelectedAnnotation AndAlso IsLayerPlacementTool(cursorVm) Then
                Dim mode = NoHandlesWhileWarping(cursorVm, If(SelectionAcceptsDrag(cursorVm), GetTextDragMode(e.GetPosition(cursorCanvas), GetTextOverlayRect(), OverlayHitRotation(cursorVm)), TextDragMode.None))
                cursorCanvas.Cursor = GetCursorForTextDragMode(mode, IsSelectedAnnotationTextLayer(cursorVm))
            ElseIf cursorCanvas IsNot Nothing Then
                cursorCanvas.Cursor = Nothing
            End If

            ' DIE PIPETTE DES FARBBEREICHS (Maske im Modus Farbe, Auswahl im Modus Farbbereich) ist
            ' ein Werkzeugmodus und keine wartende Aufnahme, zeigt aber dieselbe Anzeige: mit der
            ' Farbe, mit der ein Klick an dieser Stelle den Bereich vergleicht.
            If cursorCanvas IsNot Nothing AndAlso cursorVm IsNot Nothing AndAlso Not cursorVm.IsPickingColorFromImage Then
                Dim rangeActive = cursorVm.IsColorRangePickActive AndAlso Not _isPanMode
                Dim rangeRect = If(rangeActive, GetDisplayedImageRect(cursorCanvas, cursorVm), New Avalonia.Rect())
                Dim rangePoint = e.GetPosition(cursorCanvas)
                If rangeActive AndAlso rangeRect.Width > 0 AndAlso rangeRect.Height > 0 AndAlso rangeRect.Contains(rangePoint) Then
                    Dim rangePos = ClampPointToRect(rangePoint, rangeRect)
                    Dim displayed = SampleDisplayedColor(cursorVm, rangeRect, rangePoint)
                    UpdatePickColorBadge(cursorCanvas, rangePoint,
                                         cursorVm.ResolveColorRangeReadout(displayed,
                                                                           (rangePos.X - rangeRect.Left) / rangeRect.Width * 100.0,
                                                                           (rangePos.Y - rangeRect.Top) / rangeRect.Height * 100.0))
                Else
                    HidePickColorBadge()
                End If
            End If

            If _isGuideDragging Then
                If cursorCanvas Is Nothing Then Return
                UpdateGuideDrag(e.GetPosition(cursorCanvas))
                e.Handled = True
                Return
            End If
            If _isPanDragging Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                If canvas Is Nothing Then Return
                ' OHNE GEDRUECKTE TASTE WIRD NICHT GESCHWENKT - egal, wie die Marke hierher kam.
                ' Sie blieb frueher stehen, wenn die Zeigererfassung mitten im Zug wegfiel (Menue,
                ' Dialog, Fensterwechsel); danach schob jede blosse Mausbewegung das Bild weg. Der
                ' Fall ist an seiner Quelle behoben (OnPreviewCanvasCaptureLost), aber diese Frage
                ' kostet nichts und macht die ganze Fehlerklasse unmoeglich.
                Dim tasten = e.GetCurrentPoint(canvas).Properties
                If Not tasten.IsRightButtonPressed AndAlso Not tasten.IsLeftButtonPressed Then
                    _isPanDragging = False
                    Return
                End If
                Dim pos = e.GetPosition(canvas)
                ' Hier stand einmal die Unterscheidung "Zug oder Klick" - sie hielt das Kontextmenue
                ' nach einem Schwenk zurueck. Im Editor gibt es keines mehr (OnContextRequested),
                ' also entfaellt sie: die rechte Taste tut hier nur noch eines.
                _panX = _panStartOffsetX + (pos.X - _panStartX)
                _panY = _panStartOffsetY + (pos.Y - _panStartY)
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isCropDragging Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                ' Umschalt ODER Strg halten das Seitenverhaeltnis - zwei Tasten fuer dieselbe
                ' Sache, weil beide gelaeufig sind und keine davon hier sonst etwas tut.
                UpdateCropDrag(e.GetPosition(canvas), imageRect,
                               e.KeyModifiers.HasFlag(KeyModifiers.Shift) OrElse
                               e.KeyModifiers.HasFlag(KeyModifiers.Control),
                               vm.CropAspectRatio)
                UpdateCropOverlayFromDrag()
                PushCropDragToViewModel()
                e.Handled = True
                Return
            End If
            If _isBrushDrawing Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                Dim samples = ReadStrokeSamples(e, canvas)
                Dim smoothed = SmoothStrokeSamples(samples, vm)
                LearnBrushLineDirection(smoothed, e.KeyModifiers)
                For i As Integer = 0 To smoothed.Count - 1
                    AddBrushPoint(ConstrainBrushLinePoint(smoothed(i), e.KeyModifiers), imageRect, samples(i).Pressure)
                Next
                UpdateBrushPreviewLine(imageRect, vm)
                e.Handled = True
                Return
            End If
            If _isRetouching Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                ' Der Stempel bleibt absichtlich ausgenommen: Alt+Klick setzt dort weiter die
                ' Quelle, und nur Strg wird künftig separat als Linienhilfe ergänzt.
                Dim usesLineHelp = Not vm.IsCloneMode OrElse e.KeyModifiers.HasFlag(KeyModifiers.Control)
                Dim rawPoints = ReadStrokeSamples(e, canvas).Select(Function(sample) sample.Position).ToList()
                If usesLineHelp Then LearnBrushLineDirection(rawPoints, e.KeyModifiers, allowAxisLocks:=Not vm.IsCloneMode)
                Dim path As New List(Of Avalonia.Point)(rawPoints.Count)
                For Each rawPoint In rawPoints
                    Dim guided = If(usesLineHelp,
                                    ConstrainBrushLinePoint(rawPoint, e.KeyModifiers, allowAxisLocks:=Not vm.IsCloneMode),
                                    rawPoint)
                    ' Wie beim Ansetzen nicht auf den Bildrand: der Kreis darf darueber ragen.
                    Dim pos = ClampToBrushReach(guided, imageRect, vm)
                    path.Add(New Avalonia.Point((pos.X - imageRect.Left) / imageRect.Width * 100.0,
                                                (pos.Y - imageRect.Top) / imageRect.Height * 100.0))
                Next
                If vm.AddRetouchPath(_lastRetouchPoint.X, _lastRetouchPoint.Y, path) Then
                    _lastRetouchPoint = path(path.Count - 1)
                End If
                e.Handled = True
                Return
            End If
            If _isSelectionMoveDragging Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                If _selectionMoveCarriesContent Then
                    ' Der Versatz zaehlt vom Ansetzen, nicht vom letzten Punkt: SHIFT rastet die
                    ' Richtung des GANZEN Zuges ein, und ein Zug darf ueber den Bildrand hinaus.
                    Dim raw = e.GetPosition(canvas)
                    Dim totalDx = raw.X - _selectionContentMoveStart.X
                    Dim totalDy = raw.Y - _selectionContentMoveStart.Y
                    If Not _selectionContentMoveStarted Then
                        If totalDx * totalDx + totalDy * totalDy < 16.0 Then
                            e.Handled = True
                            Return
                        End If
                        _selectionContentMoveStarted = True
                        _selectionContentMoveOwned = vm.BeginSelectionContentMove(_selectionContentMoveCopies)
                    End If
                    If _selectionContentMoveOwned Then
                        vm.MoveSelectionContentTo(totalDx / imageRect.Width * 100.0, totalDy / imageRect.Height * 100.0,
                                                  e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    End If
                    e.Handled = True
                    Return
                End If
                Dim pos = ClampPointToRect(e.GetPosition(canvas), imageRect)
                Dim dxPercent = (pos.X - _selectionMoveLastPoint.X) / imageRect.Width * 100.0
                Dim dyPercent = (pos.Y - _selectionMoveLastPoint.Y) / imageRect.Height * 100.0
                vm.MoveSelection(dxPercent, dyPercent)
                _selectionMoveLastPoint = pos
                e.Handled = True
                Return
            End If
            If _isMaskBrushDrawing Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                Dim raw = e.GetPosition(canvas)
                ' Der Ring bleibt am Zeiger, der Strich folgt geglättet - so sieht man, wohin er zieht.
                ' Beide bis einen Radius ueber den Bildrand hinaus: auf den Rand geklemmt sprang der
                ' Ring dorthin, und der Strich malte einen vollen Kreis um den Randpunkt statt den
                ' Teil des Kreises, der wirklich ueber dem Bild liegt.
                UpdateBrushCursorPreview(ClampToBrushReach(ConstrainBrushLinePoint(raw, e.KeyModifiers), imageRect, vm), imageRect, vm)
                Dim samples = ReadStrokeSamples(e, canvas)
                Dim smoothed = SmoothStrokeSamples(samples, vm)
                LearnBrushLineDirection(smoothed, e.KeyModifiers)
                ' Abstands-Gate: Punkte erst ab ~1/4 Pinseldurchmesser auf dem Schirm sammeln (wie Retusche).
                Dim spacing = Math.Max(2.0, BrushDiameterOnScreen(imageRect, vm) * 0.25)
                Dim added = False
                For i As Integer = 0 To smoothed.Count - 1
                    Dim point = ClampToBrushReach(ConstrainBrushLinePoint(smoothed(i), e.KeyModifiers), imageRect, vm)
                    Dim dxb = point.X - _maskBrushLastScreenPoint.X
                    Dim dyb = point.Y - _maskBrushLastScreenPoint.Y
                    If dxb * dxb + dyb * dyb < spacing * spacing Then Continue For
                    _maskBrushLastScreenPoint = point
                    _maskBrushPoints.Add(New Avalonia.Point((point.X - imageRect.Left) / imageRect.Width * 100.0,
                                                            (point.Y - imageRect.Top) / imageRect.Height * 100.0))
                    _maskBrushPressures.Add(samples(i).Pressure)
                    added = True
                Next
                If Not added Then
                    e.Handled = True
                    Return
                End If
                If _maskBrushPoints.Count >= 12000 Then
                    ' Beide Reihen im selben Takt ausdünnen, sonst gehörte der Druck zum falschen Punkt.
                    For i = _maskBrushPoints.Count - 2 To 1 Step -2
                        _maskBrushPoints.RemoveAt(i)
                        _maskBrushPressures.RemoveAt(i)
                    Next
                End If
                RefreshMaskBrushLive(vm)
                UpdateSelectionBrushOverlay(imageRect, vm)
                e.Handled = True
                Return
            End If
            If _isLassoDrawing Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                Dim added = False
                For Each sample In ReadStrokeSamples(e, canvas)
                    Dim point = ClampPointToRect(sample.Position, imageRect)
                    TrackSelectionGestureMovement(point)
                    If _lassoPoints.Count > 0 Then
                        Dim previous = _lassoPoints(_lassoPoints.Count - 1)
                        Dim dx = point.X - previous.X
                        Dim dy = point.Y - previous.Y
                        If dx * dx + dy * dy < _lassoMinimumPointDistance * _lassoMinimumPointDistance Then Continue For
                    End If
                    _lassoPoints.Add(point)
                    added = True
                Next
                If Not added Then
                    e.Handled = True
                    Return
                End If
                ' Extrem lange Zeichenbewegungen bleiben vollständig repräsentiert, ohne unbegrenzt
                ' Punkte und ein entsprechend teures Polygon anzusammeln. Bei Erreichen der Grenze
                ' wird die bisherige Spur gleichmäßig halbiert und danach gröber weiter abgetastet.
                If _lassoPoints.Count >= 12000 Then
                    For i = _lassoPoints.Count - 2 To 1 Step -2
                        _lassoPoints.RemoveAt(i)
                    Next
                    _lassoMinimumPointDistance *= 2.0
                End If
                UpdateLassoOverlayFromPoints()
                e.Handled = True
                Return
            End If
            If _isMaskMoveDragging Then
                Dim mCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim mVm = TryCast(DataContext, EditorViewModel)
                If mCanvas Is Nothing OrElse mVm Is Nothing Then Return
                Dim mRect = GetDisplayedImageRect(mCanvas, mVm)
                If mRect.Width <= 0 OrElse mRect.Height <= 0 Then Return
                Dim mPos = e.GetPosition(mCanvas)
                mVm.UpdateMaskMove((mPos.X - mRect.Left) / mRect.Width * 100.0,
                                           (mPos.Y - mRect.Top) / mRect.Height * 100.0)
                e.Handled = True
                Return
            End If
            If _isPerspectiveDragging Then
                Dim pCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim pVm = TryCast(DataContext, EditorViewModel)
                If pCanvas Is Nothing OrElse pVm Is Nothing Then Return
                Dim pRect = GetDisplayedImageRect(pCanvas, pVm)
                If pRect.Width <= 0 OrElse pRect.Height <= 0 Then Return
                ' Nicht klemmen: eine Ecke soll sich ueber die Bildkante hinausziehen lassen.
                Dim pPos = e.GetPosition(pCanvas)
                pVm.UpdatePerspectiveCornerDrag((pPos.X - pRect.Left) / pRect.Width * 100.0,
                                                (pPos.Y - pRect.Top) / pRect.Height * 100.0,
                                                e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isPerspectiveGuideDragging Then
                Dim gCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim gVm = TryCast(DataContext, EditorViewModel)
                If gCanvas Is Nothing OrElse gVm Is Nothing Then Return
                Dim gRect = GetDisplayedImageRect(gCanvas, gVm)
                If gRect.Width <= 0 OrElse gRect.Height <= 0 Then Return
                ' Ungeklemmt: ein Endpunkt darf ueber die Bildkante hinaus.
                Dim gPos = e.GetPosition(gCanvas)
                gVm.UpdatePerspectiveGuideDrag((gPos.X - gRect.Left) / gRect.Width * 100.0,
                                               (gPos.Y - gRect.Top) / gRect.Height * 100.0)
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isWarpDragging Then
                Dim wCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim wVm = TryCast(DataContext, EditorViewModel)
                If wCanvas Is Nothing OrElse wVm Is Nothing Then Return
                Dim wRect = GetDisplayedImageRect(wCanvas, wVm)
                If wRect.Width <= 0 OrElse wRect.Height <= 0 Then Return
                ' Ungeklemmt: ein Punkt darf ueber den Bildrand hinaus, die Grenze zieht das
                ' ViewModel (WarpOutsideMarginPercent), wie bei Verformen und Linien.
                Dim wPos = e.GetPosition(wCanvas)
                wVm.UpdateWarpDrag((wPos.X - wRect.Left) / wRect.Width * 100.0,
                                   (wPos.Y - wRect.Top) / wRect.Height * 100.0,
                                   e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isEnvelopeDragging Then
                Dim eCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim eVm = TryCast(DataContext, EditorViewModel)
                If eCanvas Is Nothing OrElse eVm Is Nothing Then Return
                Dim eRect = GetDisplayedImageRect(eCanvas, eVm)
                If eRect.Width <= 0 OrElse eRect.Height <= 0 Then Return
                ' Ungeklemmt: einen Rand ueber die Bildkante hinaus zu biegen ist erlaubt.
                Dim ePos = e.GetPosition(eCanvas)
                eVm.UpdateEnvelopeDrag((ePos.X - eRect.Left) / eRect.Width * 100.0,
                                       (ePos.Y - eRect.Top) / eRect.Height * 100.0,
                                       e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                                       e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isLiquifyStroking Then
                Dim qCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim qVm = TryCast(DataContext, EditorViewModel)
                If qCanvas Is Nothing OrElse qVm Is Nothing Then Return
                Dim qRect = GetDisplayedImageRect(qCanvas, qVm)
                If qRect.Width <= 0 OrElse qRect.Height <= 0 Then Return
                Dim qPos = e.GetPosition(qCanvas)
                _lastBrushCursorPosition = qPos
                UpdateBrushCursorPreview(qPos, qRect, qVm)
                qVm.UpdateLiquifyStroke(ReadStrokeSamples(e, qCanvas).Select(
                    Function(sample) New Avalonia.Point((sample.Position.X - qRect.Left) / qRect.Width * 100.0,
                                                        (sample.Position.Y - qRect.Top) / qRect.Height * 100.0)).ToList())
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isObjectCornerDragging Then
                Dim oCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim oVm = TryCast(DataContext, EditorViewModel)
                If oCanvas Is Nothing OrElse oVm Is Nothing Then Return
                Dim oRect = GetDisplayedImageRect(oCanvas, oVm)
                If oRect.Width <= 0 OrElse oRect.Height <= 0 Then Return
                Dim oPos = e.GetPosition(oCanvas)
                oVm.UpdateObjectCornerDrag((oPos.X - oRect.Left) / oRect.Width * 100.0,
                                         (oPos.Y - oRect.Top) / oRect.Height * 100.0)
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isLineDragging Then
                Dim lCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim lVm = TryCast(DataContext, EditorViewModel)
                If lCanvas Is Nothing OrElse lVm Is Nothing Then Return
                Dim lRect = GetDisplayedImageRect(lCanvas, lVm)
                If lRect.Width <= 0 OrElse lRect.Height <= 0 Then Return
                ' Ungeklemmt: eine Linie ueber die Bildkante zu ziehen ist erlaubt und oft gewollt.
                Dim lPos = e.GetPosition(lCanvas)
                lVm.UpdateLineDrag((lPos.X - lRect.Left) / lRect.Width * 100.0,
                                     (lPos.Y - lRect.Top) / lRect.Height * 100.0)
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If
            If _isGradientDragging Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                Dim gPos = ClampPointToRect(e.GetPosition(canvas), imageRect)
                vm.UpdateGradientHandleDrag((gPos.X - imageRect.Left) / imageRect.Width * 100.0,
                                            (gPos.Y - imageRect.Top) / imageRect.Height * 100.0,
                                            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                                            bothBorders:=e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                e.Handled = True
                Return
            End If
            If _isPathPointerActive Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                ' NICHT auf das Bild geklemmt: ein Griff darf ueber die Bildkante hinausreichen, sonst
                ' liesse sich eine Kurve am Rand nicht aufziehen.
                Dim pPos = e.GetPosition(canvas)
                vm.UpdatePathPointer((pPos.X - imageRect.Left) / imageRect.Width * 100.0,
                                     (pPos.Y - imageRect.Top) / imageRect.Height * 100.0,
                                     e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                                     e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                UpdateSliderLayout()
                e.Handled = True
                Return
            End If

            ' DAS GUMMIBAND: waehrend ein Entwurf laeuft, haengt der kommende Abschnitt am Zeiger -
            ' auch OHNE gedrueckte Taste. Deshalb steht der Zweig hier und nicht oben bei den
            ' Zuegen: dort kommt nur an, was gerade gegriffen ist.
            Dim draftVm = TryCast(DataContext, EditorViewModel)
            If draftVm IsNot Nothing AndAlso draftVm.HasPathDraft Then
                Dim draftCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                If draftCanvas IsNot Nothing Then
                    Dim draftRect = GetDisplayedImageRect(draftCanvas, draftVm)
                    If draftRect.Width > 0 AndAlso draftRect.Height > 0 Then
                        Const pathSlopPixels As Double = 12.0
                        Dim dPos = e.GetPosition(draftCanvas)
                        draftVm.UpdatePathHoverPoint((dPos.X - draftRect.Left) / draftRect.Width * 100.0,
                                                     (dPos.Y - draftRect.Top) / draftRect.Height * 100.0,
                                                     pathSlopPixels / draftRect.Width * 100.0,
                                                     pathSlopPixels / draftRect.Height * 100.0)
                        UpdateSliderLayout()
                    End If
                End If
            End If
            If _isSelectionDragging Then
                Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim vm = TryCast(DataContext, EditorViewModel)
                If canvas Is Nothing OrElse vm Is Nothing Then Return
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
                If _isSubjectDragging Then
                    UpdateSubjectDrag(e.GetPosition(canvas), imageRect)
                    e.Handled = True
                    Return
                End If
                _selectionEnd = ConstrainSelectionDragToSquare(e.GetPosition(canvas), e.KeyModifiers, vm)
                TrackSelectionGestureMovement(_selectionEnd)
                UpdateSelectionOverlayFromDrag()
                e.Handled = True
                Return
            End If
            If Not _isDraggingSlider Then Return
            Dim cv = Me.FindControl(Of Canvas)("PreviewCanvas")
            If cv Is Nothing Then Return
            MoveSlider(e.GetPosition(cv).X, cv)
            e.Handled = True
        End Sub

        Private Sub OnSliderPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            ' Trackpad-Modus: ein Druck ohne Zug war ein Klick und geht jetzt ans Werkzeug, als kaeme
            ' er gerade erst; das Loslassen darunter schliesst ab, was er begonnen hat.
            If _trackpadPendingPress IsNot Nothing Then
                Dim pending = _trackpadPendingPress
                Dim pendingSender = _trackpadPendingSender
                _trackpadPendingPress = Nothing
                _trackpadPendingSender = Nothing
                e.Pointer.Capture(Nothing)
                _replayingTrackpadClick = True
                Try
                    OnSliderPointerPressed(pendingSender, pending)
                Finally
                    _replayingTrackpadClick = False
                End Try
            End If
            Dim releaseCanvas = TryCast(sender, Canvas)
            If _isStraightenLineDragging AndAlso releaseCanvas IsNot Nothing Then
                FinishStraightenLine(e.GetPosition(releaseCanvas), e.Pointer)
                e.Handled = True
                Return
            End If
            FinishPointerGesture(e)
        End Sub

        ''' <summary>Schliesst den Linienzug ab: die Strecke geht in Bildschirmpunkten ans ViewModel,
        ''' das daraus den Winkel rechnet (EditorViewModel.ApplyStraightenFromLine).</summary>
        Private Sub FinishStraightenLine(endPoint As Avalonia.Point, pointer As IPointer)
            _isStraightenLineDragging = False
            HideStraightenLine()
            pointer?.Capture(Nothing)
            Dim vm = TryCast(DataContext, EditorViewModel)
            vm?.ApplyStraightenFromLine(endPoint.X - _straightenLineStart.X, endPoint.Y - _straightenLineStart.Y)
        End Sub

        ''' <summary>Ob auf der Buehne gerade eine Geste laeuft, die mit gedrueckter Taste begonnen
        ''' hat und in FinishPointerGesture ihren Abschluss findet. Aufgezaehlt sind nur solche
        ''' Merker: der Pfad-Entwurf etwa arbeitet zwischen den Klicks ohne gedrueckte Taste weiter
        ''' und gehoert deshalb nicht dazu.</summary>
        Private Function HasActivePointerGesture() As Boolean
            Return _isDraggingSlider OrElse _isPanDragging OrElse _isCropDragging OrElse
                   _isSelectionDragging OrElse _isSelectionMoveDragging OrElse _isLassoDrawing OrElse
                   _isMaskBrushDrawing OrElse _isBrushDrawing OrElse _isRetouching OrElse
                   _isGuideDragging OrElse _objectMarqueeActive OrElse _isMaskMoveDragging OrElse
                   _isPerspectiveDragging OrElse _isPerspectiveGuideDragging OrElse
                   _isWarpDragging OrElse _isEnvelopeDragging OrElse
                   _isLiquifyStroking OrElse
                   _isLineDragging OrElse _isObjectCornerDragging OrElse _isGradientDragging OrElse
                   _isPathPointerActive
        End Function

        ''' <summary>Schliesst die laufende Zeigergeste auf der Buehne ab: Striche werden uebernommen,
        ''' Zuege beendet, alle Zugmerker zurueckgesetzt.
        '''
        ''' Gerufen wird sie aus zwei Richtungen: normal beim Loslassen, und aus der Bewegung heraus,
        ''' wenn dort auffaellt, dass gar keine Taste mehr gedrueckt ist (siehe
        ''' OnSliderPointerMoved). Deshalb nimmt sie die allgemeinen Zeiger-Argumente und nicht die
        ''' des Loslassens - aus ihnen braucht sie nur Position, Umschalttasten und den Zeiger
        ''' selbst.</summary>
        Private Sub FinishPointerGesture(e As PointerEventArgs)
            ' Klick neben das Bild im Masken-Werkzeug: die Markierung der Maskenebene faellt. Erst
            ' hier zu entscheiden ist noetig, weil derselbe Druck auch der Anfang einer Zieh-Auswahl
            ' sein kann, die ausserhalb ansetzt - ohne Weg war es ein Klick.
            Dim maskOutsideStart = _maskOutsideClickStart
            _maskOutsideClickStart = Nothing
            If maskOutsideStart.HasValue Then
                Dim releaseCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                Dim releaseVm = TryCast(DataContext, EditorViewModel)
                If releaseCanvas IsNot Nothing AndAlso releaseVm IsNot Nothing Then
                    Dim moved = e.GetPosition(releaseCanvas) - maskOutsideStart.Value
                    If Math.Abs(moved.X) <= 3 AndAlso Math.Abs(moved.Y) <= 3 Then
                        ' DeselectCurrentTarget allein nahm nur die EBENE aus der Markierung; die
                        ' bearbeitete Maske samt rotem Overlay blieb stehen.
                        releaseVm.DeselectMaskTarget()
                        ActivateObjectSelectionToolIfNothingIsSelected(releaseVm)
                        UpdateSelectionOverlayVisibility()
                        UpdateSliderLayout()
                    End If
                End If
            End If

            If _objectMarqueeActive Then
                EndObjectMarquee()
                e.Handled = True
                Return
            End If
            If _isGuideDragging Then
                Dim guideCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                If guideCanvas IsNot Nothing Then EndGuideDrag(e.GetPosition(guideCanvas))
                e.Pointer.Capture(Nothing)
                e.Handled = True
                Return
            End If

            Dim wasCropDragging = _isCropDragging
            Dim wasSelectionDragging = _isSelectionDragging
            Dim wasLassoDrawing = _isLassoDrawing
            Dim wasMaskBrushDrawing = _isMaskBrushDrawing
            Dim clearSelectionFromOutsideClick = _selectionClickOutsideActiveSelection AndAlso
                                                 Not _selectionGestureMoved
            If _isCropDragging Then
                CommitCropDrag()
            End If
            If _isSubjectDragging Then
                CommitSubjectDrag(e)
            ElseIf _isSelectionDragging Then
                If clearSelectionFromOutsideClick Then
                    TryCast(DataContext, EditorViewModel)?.ClearSelection()
                    HideSelectionDragOverlay()
                Else
                    Dim selectionCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
                    Dim selectionVm = TryCast(DataContext, EditorViewModel)
                    If selectionCanvas IsNot Nothing AndAlso selectionVm IsNot Nothing Then
                        _selectionEnd = ConstrainSelectionDragToSquare(e.GetPosition(selectionCanvas), e.KeyModifiers, selectionVm)
                    End If
                    CommitSelectionDrag()
                End If
            End If
            If _isLassoDrawing Then
                If clearSelectionFromOutsideClick Then
                    TryCast(DataContext, EditorViewModel)?.ClearSelection()
                    HideSelectionDragOverlay()
                Else
                    CommitLassoSelection()
                End If
                _lassoPoints.Clear()
            End If
            If _isMaskBrushDrawing Then
                CatchUpSmoothedStroke(e, TryCast(DataContext, EditorViewModel))
                CommitMaskBrushStroke()
                _maskBrushPoints.Clear()
                _maskBrushPressures.Clear()
            End If
            If _isMaskMoveDragging Then
                TryCast(DataContext, EditorViewModel)?.EndMaskMove()
                _isMaskMoveDragging = False
            End If
            If _isPerspectiveDragging Then
                TryCast(DataContext, EditorViewModel)?.EndPerspectiveCornerDrag()
                _isPerspectiveDragging = False
            End If
            If _isPerspectiveGuideDragging Then
                TryCast(DataContext, EditorViewModel)?.EndPerspectiveGuideDrag()
                _isPerspectiveGuideDragging = False
                UpdateSliderLayout()
            End If
            If _isWarpDragging Then
                TryCast(DataContext, EditorViewModel)?.EndWarpDrag()
                _isWarpDragging = False
            End If
            If _isEnvelopeDragging Then
                TryCast(DataContext, EditorViewModel)?.EndEnvelopeDrag()
                _isEnvelopeDragging = False
                UpdateSliderLayout()
            End If
            If _isLiquifyStroking Then
                TryCast(DataContext, EditorViewModel)?.EndLiquifyStroke()
                _isLiquifyStroking = False
                UpdateSliderLayout()
            End If
            If _isLineDragging Then
                TryCast(DataContext, EditorViewModel)?.EndLineDrag()
                _isLineDragging = False
                UpdateSliderLayout()
            End If
            If _isObjectCornerDragging Then
                TryCast(DataContext, EditorViewModel)?.EndObjectCornerDrag()
                _isObjectCornerDragging = False
                UpdateSliderLayout()
            End If
            If _isGradientDragging Then
                TryCast(DataContext, EditorViewModel)?.EndGradientHandleDrag()
                _isGradientDragging = False
            End If
            If _isPathPointerActive Then
                TryCast(DataContext, EditorViewModel)?.EndPathPointer()
                _isPathPointerActive = False
                UpdateSliderLayout()
            End If
            If _isSelectionMoveDragging Then
                If _selectionMoveCarriesContent Then
                    If _selectionContentMoveOwned Then TryCast(DataContext, EditorViewModel)?.EndSelectionContentMove()
                Else
                    TryCast(DataContext, EditorViewModel)?.CommitSelectionMoveTransaction()
                End If
            End If
            _isDraggingSlider = False
            _isPanDragging = False
            _isCropDragging = False
            _isSelectionDragging = False
            _isSubjectDragging = False
            _isSelectionMoveDragging = False
            _selectionMoveCarriesContent = False
            _selectionContentMoveOwned = False
            _selectionDragReplacesExisting = False
            _selectionClickOutsideActiveSelection = False
            _selectionGestureMoved = False
            _isLassoDrawing = False
            _isMaskBrushDrawing = False
            If wasSelectionDragging OrElse wasLassoDrawing OrElse wasMaskBrushDrawing Then UpdateSelectionOverlayVisibility()
            If _isBrushDrawing Then
                Dim vm = TryCast(DataContext, EditorViewModel)
                CatchUpSmoothedStroke(e, vm)
                Dim shouldWaitForBakedPreview = vm IsNot Nothing AndAlso _brushPoints.Count >= 2
                If vm IsNot Nothing Then vm.AddBrushStroke(_brushPoints, vm.IsEraserMode, PressuresOrNothing(_brushPressures))
                _brushPoints.Clear()
                _brushPressures.Clear()
                _hideBrushPreviewAfterBake = shouldWaitForBakedPreview
                If Not _hideBrushPreviewAfterBake Then ShowBrushPreviewLine(False)
            End If
            _isBrushDrawing = False
            If _isRetouching Then
                Dim vm = TryCast(DataContext, EditorViewModel)
                vm?.CommitRetouchStroke()
            End If
            _isRetouching = False
            ResetBrushLineConstraint()
            _cropDragMode = CropDragMode.None
            e.Pointer.Capture(Nothing)

            ' Ein zu kleiner Zieh-Vorgang (z. B. ein bloßer Klick) wird von CommitCropDrag verworfen,
            ' ohne den ViewModel-Zuschnitt zu ändern - der Overlay muss dann wieder auf den tatsächlichen
            ' Zuschnitt zurückgesetzt werden, sonst bleiben die Anfasspunkte an der kollabierten Vorschau hängen.
            If wasCropDragging Then
                UpdateSliderLayout()
            End If
            If wasSelectionDragging OrElse wasLassoDrawing Then
                HideSelectionDragOverlay()
                UpdateSliderLayout()
            End If
        End Sub

        ''' <summary>Beginnt die Eingabe eines Pinsel- oder Maskenzuges: Glätten von vorn, und die
        ''' Entscheidung, ob der Druck gilt.</summary>
        Private Sub BeginBrushInput(e As PointerEventArgs)
            _smoothedBrushPosition = Nothing
            ' Hier und nicht am Regler: siehe RememberBrushSmoothing.
            TryCast(DataContext, EditorViewModel)?.RememberBrushSmoothing()
            _strokeReadsPressure = e IsNot Nothing AndAlso e.Pointer.Type = PointerType.Pen AndAlso
                                   AppSettingsService.Load().PenPressureSize
        End Sub

        ''' <summary>Der Druck an dieser Stelle des Zuges, 0 bis 1; ohne Stift oder bei
        ''' abgeschalteter Einstellung immer 1.</summary>
        Private Function ReadBrushPressure(e As PointerEventArgs, relativeTo As Visual) As Single
            If Not _strokeReadsPressure OrElse e Is Nothing Then Return 1.0F
            Return StrokeSample.ClampedPressure(e.GetCurrentPoint(relativeTo))
        End Function

        ''' <summary>Alle Zeigerpunkte einer Bewegung, siehe <see cref="StrokeSample.Read"/>; der Druck
        ''' nur, wenn er für diesen Zug gilt.</summary>
        Private Function ReadStrokeSamples(e As PointerEventArgs, relativeTo As Visual) As List(Of StrokeSample)
            Return StrokeSample.Read(e, relativeTo, _strokeReadsPressure)
        End Function

        ''' <summary>Beim Loslassen den Strich bis an den Zeiger fuehren. Der geglaettete Punkt haengt
        ''' dem Zeiger nach (bei der Vorgabe 100 ruckt er je Bewegung nur ein Zehntel auf), und ohne
        ''' diesen letzten Punkt endet jeder Zug sichtbar vor der Stelle, an der man abgesetzt hat -
        ''' bei einem schnellen Zug um ein Drittel der Strecke.
        '''
        ''' NUR beim echten Loslassen: ein verlorener Fang meldet eine Position, an der niemand
        ''' abgesetzt hat. Die Linienhilfen (SHIFT, STRG) gelten auch fuer diesen Punkt, damit eine
        ''' gerade Linie gerade endet. Der Druck ist der letzte gemessene: beim Abheben meldet der
        ''' Stift oft 0, und der Strich liefe sonst in eine Spitze aus.</summary>
        Private Sub CatchUpSmoothedStroke(e As PointerEventArgs, vm As EditorViewModel)
            If vm Is Nothing OrElse TryCast(e, PointerReleasedEventArgs) Is Nothing Then Return
            If Not _smoothedBrushPosition.HasValue Then Return
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            Dim target = ConstrainBrushLinePoint(e.GetPosition(canvas), e.KeyModifiers)
            If _isBrushDrawing Then
                Dim pressure = If(_brushPressures.Count > 0, _brushPressures(_brushPressures.Count - 1), 1.0F)
                AddBrushPoint(target, imageRect, pressure, minimumDistance:=1.0)
            ElseIf _isMaskBrushDrawing Then
                Dim point = ClampToBrushReach(target, imageRect, vm)
                Dim dx = point.X - _maskBrushLastScreenPoint.X
                Dim dy = point.Y - _maskBrushLastScreenPoint.Y
                If dx * dx + dy * dy < 1.0 Then Return
                Dim pressure = If(_maskBrushPressures.Count > 0, _maskBrushPressures(_maskBrushPressures.Count - 1), 1.0F)
                _maskBrushPoints.Add(New Avalonia.Point((point.X - imageRect.Left) / imageRect.Width * 100.0,
                                                        (point.Y - imageRect.Top) / imageRect.Height * 100.0))
                _maskBrushPressures.Add(pressure)
            End If
        End Sub

        ''' <summary>GLÄTTEN WIE AN EINER SCHNUR. Der gezeichnete Punkt folgt dem Zeiger nur um einen
        ''' Anteil des Abstands nach; kleine Zitterer heben sich dabei auf, und eine Kurve wird
        ''' runder. Bei 0 ist der Anteil 1, der Punkt IST der Zeiger - genau das Verhalten von
        ''' vorher. Bei 100 folgt er mit einem Zehntel, das ist stark, aber noch zu führen.
        '''
        ''' Gerechnet wird in BÜHNENPUNKTEN, also vor dem Umrechnen ins Bild: das Zittern der Hand ist
        ''' auf dem Schirm gleich groß, egal wie weit hineingezoomt ist. Und VOR den Linienhilfen
        ''' (STRG, ALT, SHIFT), damit eine gerade Linie gerade bleibt.</summary>
        Private Function SmoothBrushPosition(raw As Avalonia.Point, vm As EditorViewModel) As Avalonia.Point
            Return SmoothBrushPositions({raw}, vm)(0)
        End Function

        ''' <summary>Dasselbe für alle Punkte einer Bewegung. Der letzte liegt da, wo er auch ohne die
        ''' Zwischenpunkte läge, siehe <see cref="StrokeSampling.Smooth"/>.</summary>
        Private Function SmoothBrushPositions(raw As IReadOnlyList(Of Avalonia.Point),
                                              vm As EditorViewModel) As IReadOnlyList(Of Avalonia.Point)
            Dim strength = If(vm Is Nothing, 0.0, Math.Max(0.0, Math.Min(100.0, vm.BrushSmoothing)) / 100.0)
            Dim smoothed = raw
            If strength > 0.0 AndAlso _smoothedBrushPosition.HasValue Then
                smoothed = StrokeSampling.Smooth(_smoothedBrushPosition.Value, raw, 1.0 - 0.9 * strength)
            End If
            _smoothedBrushPosition = smoothed(smoothed.Count - 1)
            Return smoothed
        End Function

        Private Function SmoothStrokeSamples(samples As List(Of StrokeSample),
                                             vm As EditorViewModel) As IReadOnlyList(Of Avalonia.Point)
            Return SmoothBrushPositions(samples.Select(Function(sample) sample.Position).ToList(), vm)
        End Function

        ''' <summary>Die Druckreihe zum Weiterreichen, oder Nothing, wenn sie nichts sagt: ohne Stift,
        ''' bei abgeschalteter Einstellung, und wenn das Gerät gar keinen Druck meldet.
        '''
        ''' "KEIN DRUCK" HEISST: DIE REIHE STEHT. Ein Stift ohne Drucksensor meldet je nach Treiber
        ''' durchgehend 0 oder durchgehend 0,5 - den zweiten Wert setzt Avalonia selbst ein, wenn das
        ''' Geraet keinen liefert. Beides gaebe einen Strich, der fest auf eine kleinere Breite
        ''' geschrumpft ist (bei 0,5 auf 57 Prozent), ohne dass man es abstellen koennte. Eine echte
        ''' Hand haelt den Druck nie ueber einen ganzen Zug auf ein Tausendstel genau.</summary>
        Private Function PressuresOrNothing(pressures As List(Of Single)) As IReadOnlyList(Of Single)
            If Not _strokeReadsPressure OrElse pressures.Count = 0 Then Return Nothing
            If pressures.Max() - pressures.Min() < 0.001F Then Return Nothing
            Return pressures.ToArray()
        End Function

        ''' <summary>Ein Pinselpunkt, begrenzt auf das Bild plus einen Pinselradius. Weiter draussen
        ''' beruehrt der Kreis das Bild nicht mehr; naeher daran darf der Mittelpunkt neben dem Bild
        ''' liegen, damit der Teil des Kreises wirkt, der ueber dem Bild liegt. Fuer Pinsel, Radierer,
        ''' Retusche, Masken- und Auswahlpinsel, und fuer den Ring, der den Kreis zeigt.</summary>
        Private Function ClampToBrushReach(position As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel) As Avalonia.Point
            Dim reach = BrushDiameterOnScreen(imageRect, vm) / 2.0
            Return ClampPointToRect(position, imageRect.Inflate(reach))
        End Function

        ''' <summary>Sammelt einen Punkt des Pinselzugs. Der Mindestabstand zählt auf dem SCHIRM, wie bei
        ''' Maskenpinsel und Lasso: in Prozent des Bildes gemessen lägen bei starker Vergrößerung
        ''' Dutzende Schirmpunkte zwischen zwei Ecken des Wegs. Ein großer Pinsel kommt mit gröberem
        ''' Abstand aus (ein Zwanzigstel seines Durchmessers), kleinere Ecken verschwinden in seiner
        ''' Breite.</summary>
        Private Sub AddBrushPoint(position As Avalonia.Point, imageRect As Avalonia.Rect,
                                  Optional pressure As Single = 1.0F,
                                  Optional minimumDistance As Double = 0.0)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            ' Wie bei der Retusche: bis zu einem Pinselradius ausserhalb zulassen, damit am Bildrand
            ' der sichtbare Teilkreis wirkt statt eines auf den Rand gezogenen Vollkreises.
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim pos = ClampToBrushReach(position, imageRect, vm)
            Dim xPct = (pos.X - imageRect.Left) / imageRect.Width * 100.0
            Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height * 100.0
            If _brushPoints.Count > 0 Then
                Dim last = _brushPoints(_brushPoints.Count - 1)
                Dim dx = (xPct - last.X) / 100.0 * imageRect.Width
                Dim dy = (yPct - last.Y) / 100.0 * imageRect.Height
                Dim spacing = If(minimumDistance > 0.0, minimumDistance,
                                 Math.Max(1.25, BrushDiameterOnScreen(imageRect, vm) * 0.05))
                If dx * dx + dy * dy < spacing * spacing Then Return
            End If
            _brushPoints.Add(New Avalonia.Point(xPct, yPct))
            _brushPressures.Add(pressure)
            If _brushPoints.Count >= 12000 Then
                ' Dieselbe Obergrenze wie beim Maskenpinsel; beide Reihen im selben Takt ausdünnen.
                For i = _brushPoints.Count - 2 To 1 Step -2
                    _brushPoints.RemoveAt(i)
                    _brushPressures.RemoveAt(i)
                Next
            End If
        End Sub

        ''' <summary>Beginnt die gemeinsame Linienhilfe eines Pinselzugs. Der Ursprung liegt im
        ''' Anzeigeraum, damit die Vorschau und alle Werkzeuge dieselbe Geometrie sehen.</summary>
        Private Sub BeginBrushLineConstraint(startPoint As Avalonia.Point)
            _brushConstraintStart = startPoint
            _hasBrushConstraintStart = True
            _brushControlLineUnit = Nothing
            _brushControlWasHeld = False
        End Sub

        Private Sub ResetBrushLineConstraint()
            _hasBrushConstraintStart = False
            _brushControlLineUnit = Nothing
            _brushControlWasHeld = False
        End Sub

        ''' <summary>Führt einen Pinselpunkt relativ zum ersten Druckpunkt. Alt und Umschalt sind
        ''' absichtlich unmittelbar horizontal bzw. vertikal. Strg lernt dagegen nach mindestens
        ''' drei Bildschirmpixeln die freie Richtung des ersten Minizugs und projiziert danach auf
        ''' diese Gerade. Beim Stempel ruft der Aufrufer die Methode mit ausgeschalteten Achsen auf:
        ''' dort bleibt Alt der Quellpunkt-Geste vorbehalten.</summary>
        Private Function ConstrainBrushLinePoint(point As Avalonia.Point, modifiers As KeyModifiers,
                                                 Optional allowAxisLocks As Boolean = True) As Avalonia.Point
            If Not _hasBrushConstraintStart Then Return point

            If allowAxisLocks AndAlso modifiers.HasFlag(KeyModifiers.Alt) Then
                _brushControlLineUnit = Nothing
                _brushControlWasHeld = False
                Return New Avalonia.Point(point.X, _brushConstraintStart.Y)
            End If
            If allowAxisLocks AndAlso modifiers.HasFlag(KeyModifiers.Shift) Then
                _brushControlLineUnit = Nothing
                _brushControlWasHeld = False
                Return New Avalonia.Point(_brushConstraintStart.X, point.Y)
            End If
            If Not modifiers.HasFlag(KeyModifiers.Control) Then
                _brushControlLineUnit = Nothing
                _brushControlWasHeld = False
                Return point
            End If

            If Not _brushControlWasHeld Then
                _brushControlWasHeld = True
                _brushControlLineUnit = Nothing
            End If
            Dim dx = point.X - _brushConstraintStart.X
            Dim dy = point.Y - _brushConstraintStart.Y
            Dim length = Math.Sqrt(dx * dx + dy * dy)
            Const directionThresholdPixels As Double = 3.0
            If Not _brushControlLineUnit.HasValue AndAlso length >= directionThresholdPixels Then
                _brushControlLineUnit = New Avalonia.Point(dx / length, dy / length)
            End If
            If Not _brushControlLineUnit.HasValue Then Return point

            Dim direction = _brushControlLineUnit.Value
            Dim distanceAlongLine = dx * direction.X + dy * direction.Y
            Return New Avalonia.Point(_brushConstraintStart.X + direction.X * distanceAlongLine,
                                      _brushConstraintStart.Y + direction.Y * distanceAlongLine)
        End Function

        ''' <summary>Lässt STRG seine Richtung am JÜNGSTEN Punkt der Bewegung lernen, bevor die früheren
        ''' an die Reihe kommen. Ein Zwischenpunkt drei Schirmpunkte neben dem Ansatz gäbe die Richtung
        ''' viel gröber vor als der letzte, der bei einem schnellen Zug weiter weg liegt.</summary>
        Private Sub LearnBrushLineDirection(points As IReadOnlyList(Of Avalonia.Point), modifiers As KeyModifiers,
                                            Optional allowAxisLocks As Boolean = True)
            If points.Count > 1 Then ConstrainBrushLinePoint(points(points.Count - 1), modifiers, allowAxisLocks)
        End Sub

        Private Sub ShowBrushPreviewLine(visible As Boolean)
            Dim line = Me.FindControl(Of Polyline)("BrushPreviewLine")
            Dim outline = Me.FindControl(Of Polyline)("BrushPreviewOutlineLine")
            If line IsNot Nothing Then
                line.IsVisible = visible
                If Not visible Then line.Points = New Avalonia.Collections.AvaloniaList(Of Avalonia.Point)()
            End If
            If outline IsNot Nothing Then
                outline.IsVisible = False
                If Not visible Then outline.Points = New Avalonia.Collections.AvaloniaList(Of Avalonia.Point)()
            End If
            Dim pressurePath = Me.FindControl(Of Avalonia.Controls.Shapes.Path)("BrushPreviewPressurePath")
            If pressurePath IsNot Nothing AndAlso Not visible Then
                pressurePath.IsVisible = False
                pressurePath.Data = Nothing
            End If
        End Sub

        ''' <summary>Der Umriss eines Zuges mit Stiftdruck als Avalonia-Geometrie, in Bühnenpunkten.
        ''' Dieselbe Form wie ImageProcessor.BuildVariableWidthStrokePath: je Punkt ein Kreis, dazwischen
        ''' ein Viereck, alle gleich herum gedreht und mit der Windungsregel gefüllt. Die Kreise sind
        ''' hier Vielecke, weil eine Ellipsengeometrie ihre Drehrichtung nicht verrät - und eine falsch
        ''' herum laufende Teilform stanzte in einen sich kreuzenden Strich ein Loch.</summary>
        Private Shared Function BuildPressurePreviewGeometry(points As IReadOnlyList(Of Avalonia.Point),
                                                             radii As IReadOnlyList(Of Double)) As Geometry
            Dim geometry = New StreamGeometry()
            Using ctx = geometry.Open()
                ctx.SetFillRule(FillRule.NonZero)
                Const segments As Integer = 20
                For i As Integer = 0 To points.Count - 1
                    Dim c = points(i), r = radii(i)
                    If r > 0.05 Then
                        ctx.BeginFigure(New Avalonia.Point(c.X + r, c.Y), True)
                        For k As Integer = 1 To segments - 1
                            Dim angle = 2.0 * Math.PI * k / segments
                            ctx.LineTo(New Avalonia.Point(c.X + r * Math.Cos(angle), c.Y + r * Math.Sin(angle)))
                        Next
                        ctx.EndFigure(True)
                    End If
                    If i = 0 Then Continue For
                    Dim a = points(i - 1), b = points(i)
                    Dim dx = b.X - a.X, dy = b.Y - a.Y
                    Dim length = Math.Sqrt(dx * dx + dy * dy)
                    If length < 0.001 Then Continue For
                    Dim nx = -dy / length, ny = dx / length
                    Dim quad = {New Avalonia.Point(a.X + nx * radii(i - 1), a.Y + ny * radii(i - 1)),
                                New Avalonia.Point(b.X + nx * radii(i), b.Y + ny * radii(i)),
                                New Avalonia.Point(b.X - nx * radii(i), b.Y - ny * radii(i)),
                                New Avalonia.Point(a.X - nx * radii(i - 1), a.Y - ny * radii(i - 1))}
                    Dim twiceArea = 0.0
                    For k As Integer = 0 To 3
                        Dim p = quad(k), q = quad((k + 1) Mod 4)
                        twiceArea += p.X * q.Y - q.X * p.Y
                    Next
                    If twiceArea < 0 Then Array.Reverse(quad)
                    ctx.BeginFigure(quad(0), True)
                    ctx.LineTo(quad(1))
                    ctx.LineTo(quad(2))
                    ctx.LineTo(quad(3))
                    ctx.EndFigure(True)
                Next
            End Using
            Return geometry
        End Function

        Private Sub HideBrushPreviewLineAfterBake()
            If Not _hideBrushPreviewAfterBake Then Return
            _hideBrushPreviewAfterBake = False
            ShowBrushPreviewLine(False)
        End Sub

        Private Sub UpdateBrushPreviewLine(imageRect As Avalonia.Rect, vm As EditorViewModel)
            If Not _isBrushDrawing Then Return
            Dim line = Me.FindControl(Of Polyline)("BrushPreviewLine")
            Dim outline = Me.FindControl(Of Polyline)("BrushPreviewOutlineLine")
            If line Is Nothing OrElse imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            Dim pts As New Avalonia.Collections.AvaloniaList(Of Avalonia.Point)()
            For Each p In _brushPoints
                pts.Add(New Avalonia.Point(imageRect.Left + p.X / 100.0 * imageRect.Width, imageRect.Top + p.Y / 100.0 * imageRect.Height))
            Next
            ' Eine Polyline mit nur EINEM Punkt zeichnet in Avalonia keine runde Endkappe. Der
            ' Pinsel muss seinen Abdruck aber bereits beim Mouse-Down zeigen, nicht erst nach dem
            ' ersten Move oder beim Loslassen. Ein praktisch deckungsgleicher zweiter Punkt macht
            ' daraus einen winzigen Linienzug mit runder Kappe; die sichtbare Form ist damit exakt
            ' der Pinselkreis und die später gespeicherte Ein-Punkt-Geste bleibt unverändert.
            If pts.Count = 1 Then
                Dim dot = pts(0)
                pts.Add(New Avalonia.Point(dot.X + 0.01, dot.Y))
            End If
            line.Points = pts
            If outline IsNot Nothing Then outline.Points = pts

            Dim isEraser = vm.IsEraserMode
            Dim scale = 1.0
            If vm.DisplayImageWidthPixels > 0 AndAlso vm.DisplayImageHeightPixels > 0 Then
                scale = Math.Min(imageRect.Width / vm.DisplayImageWidthPixels, imageRect.Height / vm.DisplayImageHeightPixels)
            End If
            Dim strokeThickness = Math.Max(1.0, vm.BrushSize * scale)
            line.StrokeThickness = strokeThickness
            If vm.IsToneBrushMode OrElse (isEraser AndAlso vm.EraserFillColorValue.A <= 0) Then
                ' BILDPINSEL (Abwedeln, Nachbelichten, Schwamm, Farbe ersetzen, und der Radierer ohne
                ' Hintergrundfarbe): es wird keine Farbe aufgetragen, das Ergebnis entsteht erst mit
                ' dem Zug. Die Vorschau zeigt nur, WO er wirkt: ein heller Schleier mit dunklem Saum,
                ' damit er auf hellem wie dunklem Grund sichtbar ist. Beim Radierer stand hier ein
                ' Schachbrett; alle Arten zeigen sich jetzt gleich.
                line.Stroke = New SolidColorBrush(Color.Parse("#FFFFFFFF"))
                line.StrokeDashArray = Nothing
                line.Opacity = 0.22
                If outline IsNot Nothing Then
                    outline.IsVisible = True
                    outline.Stroke = New SolidColorBrush(Color.Parse("#CC1A1D24"))
                    outline.StrokeThickness = strokeThickness + 2.0
                    outline.StrokeDashArray = Nothing
                    outline.Opacity = 0.35
                End If
            ElseIf isEraser Then
                ' Radierer MIT Hintergrundfarbe: er malt diese Farbe, die Vorschau zeigt sie.
                line.Stroke = New SolidColorBrush(vm.EraserFillColorValue)
                line.StrokeDashArray = Nothing
                line.Opacity = Math.Max(0.15, Math.Min(1.0, vm.BrushFlow / 100.0))
                If outline IsNot Nothing Then
                    outline.IsVisible = True
                    outline.Stroke = New SolidColorBrush(Color.Parse("#CC1A1D24"))
                    outline.StrokeThickness = strokeThickness + 2.0
                    outline.StrokeDashArray = Nothing
                    outline.Opacity = 0.72
                End If
            Else
                line.Stroke = vm.BrushColorBrush
                line.StrokeDashArray = Nothing
                line.Opacity = Math.Max(0.15, (vm.BrushOpacity / 100.0) * (vm.BrushFlow / 100.0))
                If outline IsNot Nothing Then outline.IsVisible = False
            End If

            ' MIT STIFTDRUCK zeigt der Umriss den Strich, nicht die Linie: sie hätte überall die
            ' volle Dicke, und das Ergebnis wäre beim Loslassen schmaler als die Vorschau. Farbe und
            ' Deckung übernimmt er von der Linie, damit Pinsel und Radierer so aussehen wie ohne Druck.
            Dim pressurePath = Me.FindControl(Of Avalonia.Controls.Shapes.Path)("BrushPreviewPressurePath")
            If pressurePath Is Nothing Then Return
            ' Die gestempelten Pinselarten zeichnen in fester Breite; dort zeigt die Vorschau die
            ' gewoehnliche Linie, sonst waere das Ergebnis beim Loslassen breiter als der Strich davor.
            Dim pressures = If(vm.BrushPresetUsesPressure, PressuresOrNothing(_brushPressures), Nothing)
            If pressures Is Nothing OrElse pressures.Count <> _brushPoints.Count Then
                pressurePath.IsVisible = False
                Return
            End If
            Dim screenPoints = _brushPoints.Select(Function(p) New Avalonia.Point(imageRect.Left + p.X / 100.0 * imageRect.Width,
                                                                                 imageRect.Top + p.Y / 100.0 * imageRect.Height)).ToList()
            Dim radii = pressures.Select(Function(p) strokeThickness / 2.0 * ImageProcessor.PressureWidthFactor(p)).ToList()
            pressurePath.Data = BuildPressurePreviewGeometry(screenPoints, radii)
            pressurePath.Fill = line.Stroke
            pressurePath.Opacity = line.Opacity
            pressurePath.IsVisible = True
            line.IsVisible = False
            If outline IsNot Nothing Then outline.IsVisible = False
        End Sub

        ''' <summary>Durchmesser des Pinsel-/Retuschekreises in BILDSCHIRM-Pixeln - dieselbe Rechnung,
        ''' die auch den angezeigten Cursorring bemisst, damit Ring und Wirkung nie auseinanderlaufen.
        ''' 0, wenn gerade kein Pixelwerkzeug aktiv ist.</summary>
        Private Function IsMaskBrushActive(vm As EditorViewModel) As Boolean
            Return vm IsNot Nothing AndAlso
                   ((vm.CurrentTool = EditorTool.Mask AndAlso vm.IsMaskBrushMode) OrElse
                    (vm.CurrentTool = EditorTool.Selection AndAlso vm.IsBrushSelectionMode))
        End Function

        Private Function BrushDiameterOnScreen(imageRect As Avalonia.Rect, vm As EditorViewModel) As Double
            If vm Is Nothing Then Return 0
            If vm.CurrentTool <> EditorTool.Draw AndAlso vm.CurrentTool <> EditorTool.Retouch AndAlso
               Not IsMaskBrushActive(vm) AndAlso Not ShowsLiquify(vm) Then Return 0
            Dim scale = 1.0
            If vm.DisplayImageWidthPixels > 0 AndAlso vm.DisplayImageHeightPixels > 0 Then
                scale = Math.Min(imageRect.Width / vm.DisplayImageWidthPixels, imageRect.Height / vm.DisplayImageHeightPixels)
            End If
            ' Retusche misst über RetouchRadius, Verflüssigen über LiquifySize; Zeichnen UND
            ' Masken-Pinsel über BrushSize.
            Dim sizePx = If(vm.CurrentTool = EditorTool.Retouch, vm.RetouchRadius * 2.0,
                            If(ShowsLiquify(vm), vm.LiquifySize, vm.BrushSize))
            Return Math.Max(4.0, sizePx * scale)
        End Function

        ''' <summary>Ragt der Pinselkreis noch ins Bild, obwohl der Zeiger daneben steht?
        '''
        ''' Das entscheidet, ob ein Druck am Bildrand ein Strich ist oder ein Klick ins Leere. Vorher
        ''' zaehlte allein die Zeigerposition: wer mit grossem Pinsel bewusst am Rand ansetzte, dessen
        ''' Klick wurde komplett verworfen, obwohl der halbe Kreis ueber dem Bild lag - Pinsel und
        ''' Retusche "machten dann nichts". Alle tieferen Ebenen klemmen
        ''' den Punkt laengst sauber ins Bild (ClampPointToRect, AddRetouchSpot, DrawRetouchSpot);
        ''' sie wurden nur nie erreicht. Ein Klick weit weg vom Bild deselektiert weiterhin.</summary>
        Private Function BrushCircleTouchesImage(position As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel) As Boolean
            Dim radius = BrushDiameterOnScreen(imageRect, vm) / 2.0
            If radius <= 0 Then Return False
            ' Abstand vom Zeiger zum naechsten Punkt des Bildrechtecks.
            Dim dx = Math.Max(imageRect.Left - position.X, Math.Max(0.0, position.X - imageRect.Right))
            Dim dy = Math.Max(imageRect.Top - position.Y, Math.Max(0.0, position.Y - imageRect.Bottom))
            Return (dx * dx + dy * dy) < radius * radius
        End Function

        Private Sub UpdateBrushCursorPreview(position As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel)
            Dim cursor = Me.FindControl(Of Ellipse)("BrushCursorPreview")
            If cursor Is Nothing Then Return

            Dim showCursor = imageRect.Width > 0 AndAlso imageRect.Height > 0 AndAlso
                              (vm.CurrentTool = EditorTool.Draw OrElse vm.CurrentTool = EditorTool.Retouch OrElse
                               IsMaskBrushActive(vm) OrElse ShowsLiquify(vm))
            ' Der magische Radierer arbeitet ohne Pinselkreis: ein Kreis unter dem Zeiger saehe aus,
            ' als begrenze er den Klick.
            If vm.IsMagicEraserMode Then showCursor = False
            cursor.IsVisible = showCursor
            If Not showCursor Then
                ' Der Quellring des Stempels geht mit dem Pinselkreis, sonst blieb er nach dem
                ' Verlassen des Werkzeugs auf dem Bild stehen.
                HideStaleBrushCursors(vm)
                Return
            End If

            Dim diameter = BrushDiameterOnScreen(imageRect, vm)
            cursor.Width = diameter
            cursor.Height = diameter
            Canvas.SetLeft(cursor, position.X - diameter / 2.0)
            Canvas.SetTop(cursor, position.Y - diameter / 2.0)

            UpdateCloneSourceMarker(position, imageRect, vm)
        End Sub

        ''' <summary>Blendet Pinselkreis und Quellring aus, sobald das Werkzeug sie nicht mehr hat.
        ''' Eingeblendet wird hier nichts: das macht erst die naechste Mausbewegung, denn nach einem
        ''' Klick auf einen Knopf steht der Zeiger nicht ueber dem Bild.</summary>
        Private Sub HideStaleBrushCursors(vm As EditorViewModel)
            If vm Is Nothing OrElse Not vm.IsCloneMode OrElse Not vm.HasCloneSource Then
                Dim marker = Me.FindControl(Of Ellipse)("CloneSourceMarker")
                If marker IsNot Nothing Then marker.IsVisible = False
            End If
            If vm Is Nothing OrElse vm.IsMagicEraserMode OrElse BrushDiameterOnScreen(New Avalonia.Rect(), vm) <= 0 Then
                Dim cursor = Me.FindControl(Of Ellipse)("BrushCursorPreview")
                If cursor IsNot Nothing Then cursor.IsVisible = False
            End If
        End Sub

        ' Masken-Pinsel: die gesammelten Display-Prozent-Punkte an die VM reichen (Live bzw. Commit).
        Private Sub MaskBrushPercentArrays(ByRef xs As Double(), ByRef ys As Double())
            xs = New Double(_maskBrushPoints.Count - 1) {}
            ys = New Double(_maskBrushPoints.Count - 1) {}
            For i = 0 To _maskBrushPoints.Count - 1
                xs(i) = _maskBrushPoints(i).X
                ys(i) = _maskBrushPoints(i).Y
            Next
        End Sub

        Private Sub RefreshMaskBrushLive(vm As EditorViewModel)
            If vm Is Nothing OrElse _maskBrushPoints.Count = 0 Then Return
            Dim xs As Double() = Nothing, ys As Double() = Nothing
            MaskBrushPercentArrays(xs, ys)
            vm.RefreshMaskBrushLivePreview(xs, ys, PressuresOrNothing(_maskBrushPressures))
        End Sub

        ''' <summary>Reine View-Vorschau für den Auswahlpinsel. Die echte Auswahl wird erst beim
        ''' Loslassen geschrieben; während des Malens zeigen dieselben Laufameisen wie danach schon
        ''' den Bereich, der daraus entsteht. Masken behalten dagegen ihr rotes Overlay.
        '''
        ''' Vorher stand hier eine einzige geschlossene Hülle: aus dem gerasterten Strich wurde die
        ''' flächengrößte Schleife gelesen und als Polygon gezeichnet. Damit LOG die Vorschau, sobald
        ''' ein Zug sich selbst kreuzte oder einen Bogen schloss - die Linie lief außen herum und
        ''' behauptete eine gefüllte Fläche, wo nur ein Schlauch entsteht (gemessen an einer
        ''' gemalten Schlaufe: 620 gemalte Rasterzellen, 2276 von der Linie umschlossene). Beim
        ''' Loslassen sprang die Auswahl dann auf ihre tatsächliche Form. Jetzt gehen die RÄNDER des
        ''' gemalten Bereichs als Punktwolke ins Overlay - Löcher und getrennte Teile inbegriffen,
        ''' und exakt dieselbe Darstellung, die die fertige Auswahl über ihre Maskenkanten bekommt
        ''' (BuildOverlayMaskEdgePoints). Live-Bild und Ergebnis sind damit dasselbe Bild.</summary>
        Private Sub UpdateSelectionBrushOverlay(imageRect As Avalonia.Rect, vm As EditorViewModel)
            If vm Is Nothing OrElse vm.CurrentTool <> EditorTool.Selection OrElse vm.ActiveSelectionIsMask Then Return

            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionDragOverlay")
            If overlay Is Nothing Then Return
            ' Kein stummes Zurueckkehren mehr: ohne Punkte oder ohne Raender gehoert die Vorschau
            ' WEG. Vorher blieb in beiden Faellen die zuletzt gezeichnete Kontur stehen.
            If _maskBrushPoints.Count = 0 OrElse imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then
                HideSelectionDragOverlay()
                Return
            End If

            Dim radius = SelectionBrushRadiusOnScreen(imageRect, vm)
            Dim centers = _maskBrushPoints.Select(Function(p) New Avalonia.Point(
                imageRect.Left + imageRect.Width * p.X / 100.0,
                imageRect.Top + imageRect.Height * p.Y / 100.0)).ToList()
            Dim edgePoints = BuildBrushStrokeEdgePoints(centers, radius)
            If edgePoints.Count = 0 Then
                HideSelectionDragOverlay()
                Return
            End If

            Dim minX = edgePoints.Min(Function(p) p.X), maxX = edgePoints.Max(Function(p) p.X)
            Dim minY = edgePoints.Min(Function(p) p.Y), maxY = edgePoints.Max(Function(p) p.Y)
            overlay.ShapeMode = "Lasso"
            overlay.CombineMode = vm.SelectionCombineMode
            overlay.Points = Nothing
            overlay.EdgePoints = edgePoints.Select(Function(p) New Avalonia.Point(p.X - minX, p.Y - minY)).ToList()
            overlay.IsVisible = True
            Avalonia.Controls.Canvas.SetLeft(overlay, minX)
            Avalonia.Controls.Canvas.SetTop(overlay, minY)
            overlay.Width = Math.Max(1, maxX - minX)
            overlay.Height = Math.Max(1, maxY - minY)
        End Sub

        ''' <summary>Der Radius des Auswahlpinsels in BILDSCHIRM-Pixeln, gespiegelt von der Rechnung
        ''' des Commits (MaskBrushRadiusDisplay: halbe Pinselgröße im Anzeigebildraum).
        '''
        ''' Bewusst NICHT BrushDiameterOnScreen: dessen Mindestdurchmesser von vier Bildschirmpixeln
        ''' hält den Cursorring auch bei kleinem Pinsel sichtbar, machte die Vorschau beim Auszoomen
        ''' aber breiter als den Strich, der daraus entsteht.</summary>
        Private Function SelectionBrushRadiusOnScreen(imageRect As Avalonia.Rect, vm As EditorViewModel) As Double
            Dim scale = 1.0
            If vm.DisplayImageWidthPixels > 0 AndAlso vm.DisplayImageHeightPixels > 0 Then
                scale = Math.Min(imageRect.Width / vm.DisplayImageWidthPixels, imageRect.Height / vm.DisplayImageHeightPixels)
            End If
            Return Math.Max(0.5, Math.Max(0.5, vm.BrushSize / 2.0) * scale)
        End Function

        ''' <summary>Die Ränder des gemalten Bereichs als Punktwolke, in Bildschirmkoordinaten.
        '''
        ''' Skia malt dafür genau dieselben runden Kapseln wie der Pinsel in ein kleines Raster;
        ''' gesammelt wird danach jede gefüllte Zelle, die an eine freie grenzt. Das trifft ALLE
        ''' Ränder - die äußeren wie die eines Lochs, das ein geschlossener Bogen stehen lässt -,
        ''' und braucht keine Schleifenverfolgung, die an einer diagonalen Berührung zerfallen kann.
        ''' Dass daraus einzelne Punkte statt einer durchgezogenen Linie werden, ist kein Verlust:
        ''' die fertige Auswahl zeigt ihre Maskenkanten seit jeher genauso.</summary>
        Private Function BuildBrushStrokeEdgePoints(centers As List(Of Avalonia.Point), radius As Double) As List(Of Avalonia.Point)
            Dim empty As New List(Of Avalonia.Point)()
            If centers Is Nothing OrElse centers.Count = 0 OrElse radius <= 0 Then Return empty

            Const cellSize As Integer = 2
            Dim margin = radius + cellSize * 2
            Dim minX = centers.Min(Function(p) p.X) - margin
            Dim minY = centers.Min(Function(p) p.Y) - margin
            Dim maxX = centers.Max(Function(p) p.X) + margin
            Dim maxY = centers.Max(Function(p) p.Y) + margin
            Dim width = Math.Max(1, CInt(Math.Ceiling((maxX - minX) / cellSize)))
            Dim height = Math.Max(1, CInt(Math.Ceiling((maxY - minY) / cellSize)))

            ' Eine Vorschau darf keinen riesigen Speicherblock anfordern. Bei sehr großen
            ' Bildschirm-Zooms wird die Rasterauflösung etwas gröber; die Kontur bleibt trotzdem
            ' geschlossen und wesentlich genauer als die bisherigen Kreuzungsschlaufen.
            Const maxCells As Integer = 600_000
            If CLng(width) * height > maxCells Then
                Dim downscale = Math.Sqrt(CLng(width) * height / CDbl(maxCells))
                width = Math.Max(1, CInt(Math.Ceiling(width / downscale)))
                height = Math.Max(1, CInt(Math.Ceiling(height / downscale)))
            End If
            Dim scaleX = (maxX - minX) / width
            Dim scaleY = (maxY - minY) / height
            Dim scale = Math.Max(scaleX, scaleY)
            width = Math.Max(1, CInt(Math.Ceiling((maxX - minX) / scale)))
            height = Math.Max(1, CInt(Math.Ceiling((maxY - minY) / scale)))

            Try
                Using bitmap As New SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)
                    Using canvas As New SKCanvas(bitmap)
                        canvas.Clear(SKColors.Transparent)
                        Using paint As New SKPaint With {
                            .Color = SKColors.White,
                            .Style = SKPaintStyle.Stroke,
                            .StrokeWidth = CSng(radius * 2.0 / scale),
                            .StrokeCap = SKStrokeCap.Round,
                            .StrokeJoin = SKStrokeJoin.Round,
                            .IsAntialias = False
                        }
                            If centers.Count = 1 Then
                                ' Ein MoveTo ohne Segment zeichnet bei Skia nichts. Der erste
                                ' Pinselpunkt ist aber - genau wie beim Commit - ein runder Stempel.
                                paint.Style = SKPaintStyle.Fill
                                canvas.DrawCircle(CSng((centers(0).X - minX) / scale),
                                                  CSng((centers(0).Y - minY) / scale),
                                                  CSng(radius / scale), paint)
                            Else
                                Using path As New SKPath()
                                    path.MoveTo(CSng((centers(0).X - minX) / scale), CSng((centers(0).Y - minY) / scale))
                                    For i = 1 To centers.Count - 1
                                        path.LineTo(CSng((centers(i).X - minX) / scale), CSng((centers(i).Y - minY) / scale))
                                    Next
                                    canvas.DrawPath(path, paint)
                                End Using
                            End If
                        End Using
                    End Using

                    Dim bytes(bitmap.RowBytes * height - 1) As Byte
                    Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length)
                    Return CollectRasterEdgePoints(bytes, bitmap.RowBytes, width, height, scale, minX, minY)
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.BrushOutline", ex)
                Return empty
            End Try
        End Function

        ''' <summary>Höchstzahl der Ameisenpunkte der Vorschau. Derselbe Deckel, den die fertige
        ''' Auswahl für ihre Maskenkanten hat (RefreshSelectionMaskEdgePoints).</summary>
        Private Const SelectionBrushMaxEdgePoints As Integer = 4000

        ''' <summary>Sammelt aus dem gerasterten Strich jede gefüllte Zelle mit mindestens einem
        ''' freien Nachbarn und rechnet sie zurück auf Bildschirmkoordinaten.
        '''
        ''' Ausgedünnt wird mit fester Schrittweite und nicht per Zufallsstichprobe: die Vorschau
        ''' wird bei JEDER Mausbewegung neu gebaut, und eine Stichprobe ließe die Punkte zwischen
        ''' zwei Bewegungen umherspringen.</summary>
        Private Shared Function CollectRasterEdgePoints(bytes As Byte(), stride As Integer, rasterWidth As Integer, rasterHeight As Integer,
                                                        scale As Double, originX As Double, originY As Double) As List(Of Avalonia.Point)
            Dim cells As New List(Of Integer)()
            For y As Integer = 0 To rasterHeight - 1
                Dim row = y * stride
                For x As Integer = 0 To rasterWidth - 1
                    If bytes(row + x * 4 + 3) = 0 Then Continue For
                    Dim isEdge = x = 0 OrElse y = 0 OrElse x = rasterWidth - 1 OrElse y = rasterHeight - 1 OrElse
                                 bytes(row + (x - 1) * 4 + 3) = 0 OrElse
                                 bytes(row + (x + 1) * 4 + 3) = 0 OrElse
                                 bytes(row - stride + x * 4 + 3) = 0 OrElse
                                 bytes(row + stride + x * 4 + 3) = 0
                    If isEdge Then cells.Add(y * rasterWidth + x)
                Next
            Next

            Dim takeEvery = Math.Max(1, CInt(Math.Ceiling(cells.Count / CDbl(SelectionBrushMaxEdgePoints))))
            Dim result As New List(Of Avalonia.Point)(Math.Min(cells.Count, SelectionBrushMaxEdgePoints))
            Dim i As Integer = 0
            While i < cells.Count
                Dim cell = cells(i)
                result.Add(New Avalonia.Point(originX + (cell Mod rasterWidth + 0.5) * scale,
                                              originY + (cell \ rasterWidth + 0.5) * scale))
                i += takeEvery
            End While
            Return result
        End Function

        Private Sub CommitMaskBrushStroke()
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse _maskBrushPoints.Count = 0 Then Return
            Dim xs As Double() = Nothing, ys As Double() = Nothing
            MaskBrushPercentArrays(xs, ys)
            vm.CommitMaskBrushStroke(xs, ys, PressuresOrNothing(_maskBrushPressures))
        End Sub

        ''' Zeichnet den gestrichelten Ring an der Stelle, aus der gerade kopiert wird. Vor dem ersten
        ''' Punkt eines Zuges ist das der per Alt+Klick gesetzte Quellpunkt; danach wandert er im
        ''' gemerkten Versatz mit dem Zeiger mit, damit sichtbar ist, was übertragen wird.
        Private Sub UpdateCloneSourceMarker(position As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel)
            Dim marker = Me.FindControl(Of Ellipse)("CloneSourceMarker")
            If marker Is Nothing Then Return

            If vm Is Nothing OrElse Not vm.IsCloneMode OrElse Not vm.HasCloneSource OrElse
               imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then
                marker.IsVisible = False
                Return
            End If

            Dim xPct = (position.X - imageRect.Left) / imageRect.Width * 100.0
            Dim yPct = (position.Y - imageRect.Top) / imageRect.Height * 100.0
            Dim sample = vm.GetCloneSamplePercent(xPct, yPct)
            If Not sample.IsValid Then
                marker.IsVisible = False
                Return
            End If

            Dim scale = 1.0
            If vm.DisplayImageWidthPixels > 0 AndAlso vm.DisplayImageHeightPixels > 0 Then
                scale = Math.Min(imageRect.Width / vm.DisplayImageWidthPixels, imageRect.Height / vm.DisplayImageHeightPixels)
            End If
            Dim diameter = Math.Max(4.0, vm.RetouchRadius * 2.0 * scale)

            marker.IsVisible = True
            marker.Width = diameter
            marker.Height = diameter
            Canvas.SetLeft(marker, imageRect.Left + sample.X / 100.0 * imageRect.Width - diameter / 2.0)
            Canvas.SetTop(marker, imageRect.Top + sample.Y / 100.0 * imageRect.Height - diameter / 2.0)
        End Sub

        Private Sub UpdateCropOverlayVisibility()
            Dim overlay = Me.FindControl(Of CropFrame)("CropOverlay")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If overlay IsNot Nothing Then overlay.IsVisible = vm IsNot Nothing AndAlso vm.CurrentTool = EditorTool.Transform
            If vm Is Nothing OrElse vm.CurrentTool <> EditorTool.Transform Then
                For Each shadeName As String In {"CropDiscardShadeTop", "CropDiscardShadeBottom", "CropDiscardShadeLeft", "CropDiscardShadeRight"}
                    Dim shade = Me.FindControl(Of Border)(shadeName)
                    If shade IsNot Nothing Then shade.IsVisible = False
                Next
                ' DIE KONTUR DES BESTAETIGTEN AUSSCHNITTS GEHOERT INS WERKZEUG und muss hier mit
                ' verschwinden: PositionCropOverlayFromViewModel steigt ausserhalb des Werkzeugs
                ' sofort aus und kaeme gar nicht mehr dazu, sie auszublenden - sie blieb im
                ' naechsten Werkzeug stehen (Nutzerbefund).
                For Each outlineName As String In {"AppliedCropOutline", "AppliedCropOutlineShadow"}
                    Dim outline = Me.FindControl(Of Avalonia.Controls.Shapes.Polygon)(outlineName)
                    If outline IsNot Nothing Then outline.IsVisible = False
                Next
            End If
            UpdateSliderLayout()
        End Sub

        Private Sub UpdateTextOverlayVisibility()
            Dim overlay = Me.FindControl(Of Border)("TextOverlay")
            Dim vm = TryCast(DataContext, EditorViewModel)
            ' Der Rahmen bekommt KEINEN Auswahlrahmen: sein Rechteck ist das ganze Bild, der Kasten
            ' laege also genau auf der Bildkante und saehe aus wie ein zweiter Rahmen. Anfassen kann
            ' man ihn ohnehin nicht (HitTestAnnotation ueberspringt ihn).
            ' Und keiner, solange Pfadpunkte gemeint sind: der Rahmen laege auf den aeusseren
            ' Stuetzpunkten und finge deren Klicks ab (HidesSelectionFrameForPath).
            If overlay IsNot Nothing Then overlay.IsVisible = vm IsNot Nothing AndAlso
                                                              IsLayerPlacementTool(vm) AndAlso
                                                              vm.HasSelectedAnnotation AndAlso
                                                              Not vm.IsFrameAnnotationSelected AndAlso
                                                              Not vm.HidesSelectionFrameForPath
            UpdateSliderLayout()
        End Sub

        Private Sub UpdateInfoSidebarLayoutState()
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim root = Me.FindControl(Of Grid)("EditorRootGrid")
            Dim sidebar = Me.FindControl(Of Border)("InfoSidebarBorder")
            If root Is Nothing Then Return

            If root.ColumnDefinitions.Count > InfoSidebarColumn Then
                root.ColumnDefinitions(InfoSidebarColumn).Width = If(vm IsNot Nothing AndAlso vm.IsInfoSidebarVisible, New GridLength(InfoSidebarWidth), New GridLength(0))
            End If

            If sidebar IsNot Nothing Then
                sidebar.IsVisible = vm IsNot Nothing AndAlso vm.IsInfoSidebarVisible
            End If
        End Sub

        ''' <summary>Die beiden rechten Spalten von EditorRootGrid: das Ebenenpanel, ganz rechts das
        ''' Infopanel (wie in Galerie und Betrachter). Muss zur Reihenfolge im XAML passen.</summary>
        Private Const LayersPanelColumn As Integer = 2
        Private Const InfoSidebarColumn As Integer = 3
        ''' <summary>Muss die Breite der InfoSidebarView im XAML sein (320). Stand hier 300, ragte
        ''' das Panel zentriert je 10 Pixel aus seiner Spalte und deckte links den Rand und den
        ''' Rollbalken des Ebenenpanels ab.</summary>
        Private Const InfoSidebarWidth As Double = 320

        ' Klappt die Ebenen-Panel-Spalte auf 0 zusammen, wenn das Panel aus ist - wie die
        ' Info-Seitenleiste. Die Border-Sichtbarkeit selbst hängt zusätzlich an der Bindung.
        Private Sub UpdateLayersPanelLayout()
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim root = Me.FindControl(Of Grid)("EditorRootGrid")
            If root Is Nothing Then Return

            If root.ColumnDefinitions.Count > LayersPanelColumn Then
                root.ColumnDefinitions(LayersPanelColumn).Width = If(vm IsNot Nothing AndAlso vm.IsLayersPanelVisible, New GridLength(300), New GridLength(0))
            End If
        End Sub

        ' MINDESTbreite des Anpassungspanels. Sie steht im EditorViewModel, weil auch die Schwelle
        ' fuer die Beschriftungen der Kopfleiste daran haengt - zwei Zahlen an zwei Orten waeren
        ' genau die Art Paar, das irgendwann auseinanderlaeuft.
        Private Const AdjustmentsPanelWidth As Double = EditorViewModel.AdjustmentsPanelMinWidth

        ''' <summary>Ein Radschritt auf dem Ziehrand rollt das Anpassungspanel. Der Ziehrand liegt
        ''' sechs Punkte breit IN der Spalte des Panels und ueber dessen Leiste (ZIndex 10); ohne
        ''' Weitergabe rollte das Rad ueber diesem Streifen nichts. Gerechnet wie Avalonia 12.2.2
        ''' in ScrollContentPresenter.OnPointerWheelChanged (dekompiliert): 50 Punkte je Rastung,
        ''' an die Enden geklemmt. Auf dem Ziehrand liegt kein Wertgeber, die Sperre des Rades
        ''' (WheelScrollLatch) hat hier nichts zu schuetzen.</summary>
        Private Sub OnAdjustmentsPanelSplitterWheel(sender As Object, e As PointerWheelEventArgs)
            Dim scroller = Me.FindControl(Of ScrollViewer)("AdjustmentsScrollViewer")
            If scroller Is Nothing OrElse Not scroller.IsEffectivelyVisible Then Return
            Dim range = scroller.Extent.Height - scroller.Viewport.Height
            If range <= 0 OrElse e.Delta.Y = 0 Then Return
            Dim y = Math.Min(Math.Max(scroller.Offset.Y - e.Delta.Y * 50.0, 0.0), range)
            If y <> scroller.Offset.Y Then scroller.Offset = New Vector(scroller.Offset.X, y)
            e.Handled = True
        End Sub

        ''' <summary>Der Ziehrand ist losgelassen: die neue Breite MERKEN.
        '''
        ''' ERST BEIM LOSLASSEN und nicht waehrend des Zugs: die Einstellungen schreiben ihre Datei,
        ''' und das je Mausbewegung zu tun hiesse hunderte Schreibvorgaenge fuer eine Bewegung.
        '''
        ''' Die Spalte selbst haelt ihre Grenzen ein (MinWidth/MaxWidth stehen dort), gespeichert
        ''' wird trotzdem noch einmal geklemmt: was in der Datei landet, muss auch dann gelten,
        ''' wenn diese Spalte spaeter einmal anders gebaut ist.</summary>
        Private Sub OnAdjustmentsPanelSplitterDragCompleted(sender As Object, e As VectorEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim root = Me.FindControl(Of Grid)("EditorRootGrid")
            If vm Is Nothing OrElse root Is Nothing OrElse root.ColumnDefinitions.Count < 2 Then Return
            Dim panelColumn = If(vm.IsAdjustmentsPanelOnLeft, 0, 1)
            ' Ohne den Zuschlag fuer eine Werkzeugleiste aussen am Panel (ApplyToolSelectorLayout).
            Dim gezogen = root.ColumnDefinitions(panelColumn).ActualWidth - _toolSelectorPanelExtra
            If gezogen <= 0 Then Return
            vm.StoreAdjustmentsPanelWidth(gezogen)
        End Sub

        ''' <summary>Tauscht Bühne und Anpassungspanel zwischen Spalte 0 und 1, je nach Einstellung
        ''' (EditorAdjustmentsPanelOnLeft). Links steht das Panel dann direkt neben der
        ''' Werkzeugleiste, und die Hand wandert beim Werkzeugwechsel nicht mehr quer über den
        ''' Schirm.
        '''
        ''' Die beiden Knopfgruppen in Kopf- und Fußleiste stehen mittig zur BÜHNE, nicht zum
        ''' Fenster - sie wandern deshalb mit ihr, sonst säßen sie über dem Panel.</summary>
        Private Sub UpdateAdjustmentsPanelSide()
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim root = Me.FindControl(Of Grid)("EditorRootGrid")
            If root Is Nothing OrElse root.ColumnDefinitions.Count < 2 Then Return

            Dim onLeft = vm IsNot Nothing AndAlso vm.IsAdjustmentsPanelOnLeft
            Dim panelColumn = If(onLeft, 0, 1)
            Dim stageColumn = If(onLeft, 1, 0)

            ' Die Breite kommt aus den Einstellungen und ist dort geklemmt. Die Grenzen stehen
            ' zusaetzlich an der SPALTE: der Ziehrand verhandelt zwischen zwei Spalten, und ohne
            ' sie liesse sich das Panel bis zum Verschwinden zusammenschieben.
            Dim width = If(vm IsNot Nothing, vm.AdjustmentsPanelWidth, AdjustmentsPanelWidth)
            root.ColumnDefinitions(panelColumn).MinWidth = AdjustmentsPanelWidth
            root.ColumnDefinitions(panelColumn).MaxWidth = EditorViewModel.AdjustmentsPanelMaxWidth
            root.ColumnDefinitions(panelColumn).Width = New GridLength(width)
            root.ColumnDefinitions(stageColumn).MinWidth = 0
            root.ColumnDefinitions(stageColumn).MaxWidth = Double.PositiveInfinity
            root.ColumnDefinitions(stageColumn).Width = GridLength.Star

            ' Der Ziehrand wandert mit und dreht sich um: er klebt immer an der Kante zur Buehne.
            Dim splitter = Me.FindControl(Of GridSplitter)("AdjustmentsPanelSplitter")
            If splitter IsNot Nothing Then
                Grid.SetColumn(splitter, panelColumn)
                ' Voll qualifiziert: der Name gehoert hier zugleich der Eigenschaft des Controls,
                ' und VB nimmt sonst die Eigenschaft statt der Aufzaehlung (Warnung BC42025).
                splitter.HorizontalAlignment = If(onLeft, Avalonia.Layout.HorizontalAlignment.Right,
                                                          Avalonia.Layout.HorizontalAlignment.Left)
                splitter.ResizeBehavior = If(onLeft, GridResizeBehavior.CurrentAndNext, GridResizeBehavior.PreviousAndCurrent)
            End If

            Dim panel = Me.FindControl(Of Border)("AdjustmentsPanelBorder")
            If panel IsNot Nothing Then
                Grid.SetColumn(panel, panelColumn)
                ' Die Trennlinie zeigt immer zur Bühne, also links stehend nach rechts.
                Dim wanted = If(onLeft, "panel-left", "panel-right")
                Dim unwanted = If(onLeft, "panel-right", "panel-left")
                panel.Classes.Remove(unwanted)
                If Not panel.Classes.Contains(wanted) Then panel.Classes.Add(wanted)
            End If

            SetGridColumn(Me.FindControl(Of Border)("EditorStageBorder"), stageColumn)
            SetGridColumn(Me.FindControl(Of Border)("ToolSelectorBorder"), stageColumn)
            SetGridColumn(Me.FindControl(Of Border)("FilmstripSideSlot"), stageColumn)
            SetGridColumn(Me.FindControl(Of StackPanel)("StageHeaderButtons"), stageColumn)
            SetGridColumn(Me.FindControl(Of StackPanel)("StageFooterButtons"), stageColumn)
            ' Die Mitte der Buehne liegt jetzt woanders, ohne dass sich eine Groesse aendert.
            QueueStageHeaderLabelsFit()
            ' Die Seite des Panels entscheidet auch, an welcher Kante die Werkzeugleiste haengt und in
            ' welche Richtung sie waechst. Beides steht erst fest, wenn die Spalten vertauscht sind.
            ApplyToolSelectorLayout()
        End Sub

        ' Grid.SetColumn wirft bei Nothing; gefunden wird hier aber ueber Namen.
        Private Shared Sub SetGridColumn(target As Control, column As Integer)
            If target Is Nothing Then Return
            Grid.SetColumn(target, column)
        End Sub

        ' ── Kompaktmodus der Anpassungen ──────────────────────────────────────────
        '
        ' Im Werkzeug "Anpassungen" (EditorTool.AllAdjustments) klappt das Oeffnen einer Gruppe die
        ' anderen zu, solange die Einstellung EditorCompactAutoCollapse an ist (ab Werk). Ist sie
        ' aus, klappt jede Gruppe nur auf Klick, und ihr Stand geht in EditorCompactExpanderStates.
        ' Die Gruppen sind dieselben Expander wie in den fuenf Einzelwerkzeugen. Damit deren Zustand
        ' nicht leidet, schreibt ExpanderState sie waehrend des Kompaktwerkzeugs nicht in den Stand
        ' der Einzelwerkzeuge (SuspendedKeys), sondern fragt den Modus (CompactStateOf,
        ' CompactSave), und beim Verlassen kommt der Stand der Einzelwerkzeuge zurueck.

        ''' <summary>Die Schluessel der Gruppen, die der Kompaktmodus verwaltet: alle Gruppen der fuenf
        ''' Anpassungswerkzeuge (AppSettingsService.ToolGroups). Das Analysebild darueber gehoert
        ''' nicht dazu, es behaelt seinen eigenen Zustand.</summary>
        Private Shared ReadOnly CompactGroupKeys As HashSet(Of String) = New HashSet(Of String)(
            AppSettingsService.ToolGroups.SelectMany(Function(w) w.Gruppen).
                Concat({ExtensionGroupKeys}), StringComparer.Ordinal)

        ''' <summary>Die Gruppen der Erweiterungen, als ein Eintrag fuer ExpanderState.SuspendedKeys:
        ''' ihre Schluessel ("extension:" und Kennung) entstehen erst zur Laufzeit.</summary>
        Private Const ExtensionGroupKeys As String = "extension:*"

        ''' <summary>Verwaltet der Kompaktmodus diese Gruppe? Die festen Gruppen der fuenf Werkzeuge und
        ''' jede Gruppe einer Erweiterung.</summary>
        Private Shared Function IsCompactGroupKey(key As String) As Boolean
            If String.IsNullOrEmpty(key) Then Return False
            Return CompactGroupKeys.Contains(key) OrElse key.StartsWith("extension:", StringComparison.Ordinal)
        End Function

        Private _compactGroupsActive As Boolean
        ''' <summary>Mit automatischem Zuklappen: die eine offene Gruppe.</summary>
        Private _compactOpenKey As String = ""
        ''' <summary>Klappt das Oeffnen einer Gruppe die anderen zu? Beim Betreten gelesen.</summary>
        Private _compactAutoCollapse As Boolean = True

        ''' <summary>Der Stand einer Gruppe im Kompaktwerkzeug. Mit automatischem Zuklappen offen,
        ''' wenn sie die eine offene ist; ohne der gemerkte Stand, und wo es keinen gibt, dieselbe
        ''' Regel.</summary>
        Private Function CompactStateOf(key As String) As Boolean
            Dim isOpenKey = String.Equals(key, _compactOpenKey, StringComparison.Ordinal)
            If _compactAutoCollapse Then Return isOpenKey
            Dim states = AppSettingsService.Load().EditorCompactExpanderStates
            Dim saved As Boolean
            If states IsNot Nothing AndAlso states.TryGetValue(key, saved) Then Return saved
            Return isOpenKey
        End Function

        Private Function CompactGroupExpanders() As List(Of Expander)
            Dim stack = Me.FindControl(Of Panel)("AdjustmentsStackPanel")
            If stack Is Nothing Then Return New List(Of Expander)()
            Return stack.GetLogicalDescendants().OfType(Of Expander)().
                Where(Function(x) IsCompactGroupKey(ExpanderState.GetKey(x))).ToList()
        End Function

        ''' <summary>Die Reihenfolge der Kinder von AdjustmentsStackPanel, wie das XAML sie anlegt.
        ''' Beim ersten Umsortieren gemerkt; die Einzelwerkzeuge bekommen sie beim Verlassen des
        ''' Kompaktwerkzeugs zurueck.</summary>
        Private _originalAdjustmentOrder As List(Of Control)

        ''' <summary>Zu welchem Block (AppSettingsService.CompactGroupBlocks) gehoert dieses Kind des
        ''' Panels? Kennung des Blocks oder leer: die erste Gruppe darin, sonst sein Tag (der Hinweis
        ''' zur Objektivkorrektur hat keine eigene).</summary>
        Private Shared Function CompactBlockOf(child As Control) As String
            Dim blocks = AppSettingsService.CompactGroupBlocks
            Dim expanders = If(TypeOf child Is Expander, {DirectCast(child, Expander)}.AsEnumerable(),
                               child.GetLogicalDescendants().OfType(Of Expander)())
            For Each candidate In expanders
                Dim key = If(ExpanderState.GetKey(candidate), "")
                Dim block = blocks.FirstOrDefault(Function(b) b.Contains(key))
                If block IsNot Nothing Then Return block(0)
            Next
            Dim tag = TryCast(child.Tag, String)
            If tag IsNot Nothing AndAlso blocks.Any(Function(b) b(0) = tag) Then Return tag
            Return ""
        End Function

        ''' <summary>Im Kompaktwerkzeug die Bloecke nach der Einstellung EditorCompactGroupOrder
        ''' ordnen, sonst die Reihenfolge des XAML. Die Bloecke tauschen nur ihre Plaetze
        ''' untereinander; alles andere im Panel (Analysebild, Werkzeugfelder, Objekteigenschaften)
        ''' bleibt, wo es ist.</summary>
        Private Sub ApplyCompactGroupOrder(active As Boolean)
            Dim stack = Me.FindControl(Of Panel)("AdjustmentsStackPanel")
            If stack Is Nothing Then Return
            If _originalAdjustmentOrder Is Nothing Then
                If Not active Then Return
                _originalAdjustmentOrder = stack.Children.ToList()
            End If
            Dim target = New List(Of Control)(_originalAdjustmentOrder)
            If active Then
                Dim order = AppSettingsService.NormalizeEditorCompactGroupOrder(
                    AppSettingsService.Load().EditorCompactGroupOrder).Split(","c).ToList()
                Dim slots = New List(Of Integer)()
                Dim members = New Dictionary(Of String, List(Of Control))()
                For i = 0 To _originalAdjustmentOrder.Count - 1
                    Dim id = CompactBlockOf(_originalAdjustmentOrder(i))
                    If id.Length = 0 Then Continue For
                    slots.Add(i)
                    If Not members.ContainsKey(id) Then members(id) = New List(Of Control)()
                    members(id).Add(_originalAdjustmentOrder(i))
                Next
                Dim sorted = order.Where(Function(id) members.ContainsKey(id)).SelectMany(Function(id) members(id)).ToList()
                For i = 0 To slots.Count - 1
                    target(slots(i)) = sorted(i)
                Next
            End If
            ' Nur verschieben, was nicht schon an seinem Platz steht.
            For i = 0 To target.Count - 1
                Dim current = stack.Children.IndexOf(target(i))
                If current >= 0 AndAlso current <> i Then stack.Children.Move(current, i)
            Next
        End Sub

        ''' <summary>Beim Werkzeugwechsel: ins Kompaktwerkzeug hinein dessen Stand, heraus wieder der
        ''' der Einzelwerkzeuge.</summary>
        ''' <param name="force">Auch ohne Wechsel neu anwenden: beim Laden der Ansicht, falls die
        ''' Gruppen beim Anhaengen des ViewModels noch nicht zu finden waren, und wenn eine der beiden
        ''' Einstellungen umgeschaltet wird, waehrend das Werkzeug offen ist.</param>
        Private Sub UpdateCompactGroups(Optional force As Boolean = False)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim active = vm IsNot Nothing AndAlso vm.CurrentTool = EditorTool.AllAdjustments
            If active = _compactGroupsActive AndAlso Not force Then Return
            _compactGroupsActive = active
            ApplyCompactGroupOrder(active)
            If active Then
                Dim settings = AppSettingsService.Load()
                _compactOpenKey = If(settings.EditorCompactOpenGroup, "")
                _compactAutoCollapse = settings.EditorCompactAutoCollapse
                ExpanderState.CompactStateOf = AddressOf CompactStateOf
                ' Mit automatischem Zuklappen merkt sich der Modus die eine Gruppe selbst
                ' (OnCompactGroupExpanding), ohne geht jeder Klick in seinen eigenen Stand.
                ExpanderState.CompactSave = If(_compactAutoCollapse, Nothing,
                                               New Action(Of String, Boolean)(AddressOf AppSettingsService.SaveEditorCompactExpanderState))
                ExpanderState.SuspendedKeys.UnionWith(CompactGroupKeys)
                Dim groups = CompactGroupExpanders()
                ' Mit automatischem Zuklappen hoechstens eine offen, auch wenn der gemerkte Stand
                ' ohne es mehrere offen hatte.
                For Each group In groups
                    ExpanderState.ApplyWithoutSaving(group, CompactStateOf(ExpanderState.GetKey(group)))
                Next
            Else
                ExpanderState.SuspendedKeys.ExceptWith(CompactGroupKeys)
                ExpanderState.CompactStateOf = Nothing
                ExpanderState.CompactSave = Nothing
                For Each group In CompactGroupExpanders()
                    ExpanderState.RestoreSaved(group)
                Next
            End If
        End Sub

        ''' <summary>Der Nutzer klappt im Kompaktwerkzeug eine Gruppe auf: mit automatischem
        ''' Zuklappen gehen die anderen zu; ins Bild rueckt die neue wie in jedem Werkzeug
        ''' (<see cref="OnAdjustmentGroupExpanding"/>). Expanding und nicht
        ''' Expanded: Expanded kommt erst spaeter ueber den Dispatcher, auch bei Aenderungen aus dem
        ''' Code, und liesse sich vom Klick nicht mehr unterscheiden.</summary>
        Private Sub OnCompactGroupExpanding(sender As Object, e As CancelRoutedEventArgs)
            If Not _compactGroupsActive OrElse ExpanderState.IsApplying Then Return
            Dim opened = TryCast(e.Source, Expander)
            Dim key = If(opened Is Nothing, "", If(ExpanderState.GetKey(opened), ""))
            If Not IsCompactGroupKey(key) Then Return
            ' Ohne automatisches Zuklappen tut der Klick nur das Seine; gespeichert wird ueber
            ' ExpanderState.CompactSave.
            If Not _compactAutoCollapse Then Return
            For Each group In CompactGroupExpanders()
                If Not Object.ReferenceEquals(group, opened) Then ExpanderState.ApplyWithoutSaving(group, False)
            Next
            _compactOpenKey = key
            AppSettingsService.SaveEditorCompactOpenGroup(key)
        End Sub

        ''' <summary>Die Gruppe, die der Nutzer gerade aufgeklappt hat und die noch waechst; Nothing,
        ''' sobald sie steht oder er selbst weitermacht.</summary>
        Private _followedGroup As Expander
        Private _followedGroupSince As Long
        Private _followedGroupQueued As Boolean

        ''' <summary>So lange nach dem Aufklappen darf nachgebauter Inhalt die Spalte noch einmal ruecken.</summary>
        Private Const FollowOpenedGroupMilliseconds As Long = 1500

        ''' <summary>Der Nutzer klappt in der Bearbeitungsspalte eine Gruppe auf, mit der Maus oder der
        ''' Tastatur: sie rueckt ganz ins Bild; ist sie dafuer zu lang, steht ihr Kopf oben. Beim Anwenden
        ''' gemerkter Staende (<see cref="ExpanderState.IsApplying"/>) bewegt sich nichts.</summary>
        Private Sub OnAdjustmentGroupExpanding(sender As Object, e As CancelRoutedEventArgs)
            If ExpanderState.IsApplying OrElse e.Cancel Then Return
            Dim opened = TryCast(e.Source, Expander)
            Dim scroller = Me.FindControl(Of ScrollViewer)("AdjustmentsScrollViewer")
            If opened Is Nothing OrElse scroller Is Nothing OrElse Not scroller.IsVisualAncestorOf(opened) Then Return
            StopFollowingOpenedGroup(Nothing, Nothing)
            _followedGroup = opened
            _followedGroupSince = Environment.TickCount64
            ' Mancher Inhalt entsteht erst nach dem ersten Layout, dann waechst die Gruppe noch einmal.
            AddHandler opened.SizeChanged, AddressOf OnFollowedGroupSizeChanged
            QueueFollowedGroupIntoView()
        End Sub

        Private Sub OnFollowedGroupSizeChanged(sender As Object, e As SizeChangedEventArgs)
            If Environment.TickCount64 - _followedGroupSince > FollowOpenedGroupMilliseconds Then
                StopFollowingOpenedGroup(Nothing, Nothing)
            Else
                QueueFollowedGroupIntoView()
            End If
        End Sub

        ''' <summary>Erst nach dem Layout ins Bild holen: die Gruppe bekommt ihre Hoehe erst dort, und im
        ''' Kompaktwerkzeug verschiebt das Zuklappen der anderen vorher alles.</summary>
        Private Sub QueueFollowedGroupIntoView()
            If _followedGroupQueued Then Return
            _followedGroupQueued = True
            Dispatcher.UIThread.Post(
                Sub()
                    _followedGroupQueued = False
                    Dim opened = _followedGroup
                    If opened Is Nothing Then Return
                    Dim scroller = opened.FindAncestorOfType(Of ScrollViewer)()
                    If Not opened.IsExpanded OrElse scroller Is Nothing OrElse Not opened.IsEffectivelyVisible Then
                        StopFollowingOpenedGroup(Nothing, Nothing)
                        Return
                    End If
                    ' Der Rahmen der Gruppe liegt um den Expander herum und gehoert dazu. Nie hoeher als
                    ' das Sichtfeld: so steht bei einer zu langen Gruppe genau ihr Kopf oben.
                    Dim height = Math.Min(opened.Bounds.Height + 2 * AdjustmentGroupFrame, scroller.Viewport.Height)
                    opened.BringIntoView(New Rect(0, -AdjustmentGroupFrame, opened.Bounds.Width, height))
                End Sub, DispatcherPriority.Background)
        End Sub

        ''' <summary>Senkrechte Polsterung von Border.adjustment-group im Thema.</summary>
        Private Const AdjustmentGroupFrame As Double = 8

        ''' <summary>Rollt, klickt, zieht oder tippt der Nutzer weiter, gehoert die Spalte ihm: die eben
        ''' aufgeklappte Gruppe rueckt nichts mehr.</summary>
        Private Sub StopFollowingOpenedGroup(sender As Object, e As RoutedEventArgs)
            If _followedGroup Is Nothing Then Return
            RemoveHandler _followedGroup.SizeChanged, AddressOf OnFollowedGroupSizeChanged
            _followedGroup = Nothing
        End Sub

        ''' <summary>Klappt der Nutzer mit automatischem Zuklappen die offene Gruppe zu, ist keine
        ''' mehr offen, und so wird es auch gemerkt.</summary>
        Private Sub OnCompactGroupCollapsing(sender As Object, e As CancelRoutedEventArgs)
            If Not _compactGroupsActive OrElse ExpanderState.IsApplying OrElse Not _compactAutoCollapse Then Return
            Dim closed = TryCast(e.Source, Expander)
            Dim key = If(closed Is Nothing, "", If(ExpanderState.GetKey(closed), ""))
            If Not String.Equals(key, _compactOpenKey, StringComparison.Ordinal) Then Return
            _compactOpenKey = ""
            AppSettingsService.SaveEditorCompactOpenGroup("")
        End Sub

        ''' <summary>Rechnet die Canvas-Zeigerposition in eine Bildpixel-Koordinate um (für die
        ''' Fußleisten-Anzeige) - gleiche Umrechnung wie bei der Pipette: rect-relative Position,
        ''' skaliert auf den aktuell sichtbaren Bildraum.</summary>
        Private Sub UpdateMousePositionText(pointerPos As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel)
            If vm Is Nothing OrElse imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            If Not imageRect.Contains(pointerPos) Then
                vm.MousePositionText = ""
                Return
            End If
            Dim px = CInt(Math.Round((pointerPos.X - imageRect.Left) / imageRect.Width * vm.DisplayImageWidthPixels))
            Dim py = CInt(Math.Round((pointerPos.Y - imageRect.Top) / imageRect.Height * vm.DisplayImageHeightPixels))
            vm.MousePositionText = $"{px}, {py}"
        End Sub

        Private Sub OnPreviewCanvasPointerExited(sender As Object, e As PointerEventArgs)
            _lastCanvasPointer = Nothing
            HidePickColorBadge()
            Dim gradientOverlay = Me.FindControl(Of GradientMaskOverlayControl)("GradientMaskOverlay")
            If gradientOverlay IsNot Nothing AndAlso Not _isGradientDragging Then gradientOverlay.HoveredHandle = MaskGradientHandles.NoHandle
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm IsNot Nothing Then vm.MousePositionText = ""
            ' Das Gummiband gehoert zum Zeiger. Bleibt es stehen, zeigt es auf eine Stelle, an der
            ' der Zeiger nicht mehr ist - und beim naechsten Klick entstuende der Punkt woanders.
            If vm IsNot Nothing Then
                vm.ClearPathHoverPoint()
                UpdateSliderLayout()
            End If
            If Not _isGuideDragging Then HideRulerMarkers()
        End Sub

        Private Sub UpdateRulers()
            Dim topRuler = Me.FindControl(Of RulerControl)("TopRuler")
            Dim leftRuler = Me.FindControl(Of RulerControl)("LeftRuler")
            If topRuler Is Nothing OrElse leftRuler Is Nothing OrElse Not _showRulers Then Return

            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return

            ' Die Skala zählt echte Bildpixel - dieselbe Bezugsgröße wie die Positionsanzeige in
            ' UpdateMousePositionText, damit Lineal und Statuszeile denselben Wert nennen.
            Dim displayWidth = vm.DisplayImageWidthPixels
            Dim displayHeight = vm.DisplayImageHeightPixels
            If displayWidth <= 0 OrElse displayHeight <= 0 Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            topRuler.Origin = imageRect.Left
            topRuler.PixelsPerUnit = imageRect.Width / displayWidth
            topRuler.ImageLength = displayWidth

            leftRuler.Origin = imageRect.Top
            leftRuler.PixelsPerUnit = imageRect.Height / displayHeight
            leftRuler.ImageLength = displayHeight
        End Sub

        Private Sub UpdateGridOverlay()
            Dim overlay = Me.FindControl(Of PixelGridOverlay)("GridOverlay")
            If overlay Is Nothing OrElse Not _showGrid Then Return

            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return

            Dim displayWidth = vm.DisplayImageWidthPixels
            Dim displayHeight = vm.DisplayImageHeightPixels
            If displayWidth <= 0 OrElse displayHeight <= 0 Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            Avalonia.Controls.Canvas.SetLeft(overlay, 0)
            Avalonia.Controls.Canvas.SetTop(overlay, 0)
            overlay.Width = canvas.Bounds.Width
            overlay.Height = canvas.Bounds.Height
            overlay.ImageOrigin = imageRect.TopLeft
            overlay.PixelsPerUnit = imageRect.Width / displayWidth
            overlay.ImageSize = New Avalonia.Size(displayWidth, displayHeight)
            overlay.GridSize = vm.EditorGridSize
        End Sub

        ''' Zeigt auf beiden Linealen, wo der Mauszeiger steht. NaN blendet die Markierung aus.
        Private Sub UpdateRulerMarkers(canvasPosition As Avalonia.Point)
            If Not _showRulers Then Return
            Dim topRuler = Me.FindControl(Of RulerControl)("TopRuler")
            Dim leftRuler = Me.FindControl(Of RulerControl)("LeftRuler")
            If topRuler IsNot Nothing Then topRuler.PointerOffset = canvasPosition.X
            If leftRuler IsNot Nothing Then leftRuler.PointerOffset = canvasPosition.Y
        End Sub

        Private Sub HideRulerMarkers()
            UpdateRulerMarkers(New Avalonia.Point(Double.NaN, Double.NaN))
        End Sub

        ''' <summary>Anzeige-Prozent einer Hilfslinie, oder NaN wenn sie im aktuellen Ausschnitt
        ''' nicht vorkommt (weggeschnitten). Gemessen wird auf der MITTE der jeweils anderen Achse -
        ''' dort liegt die Linie am ehesten im Bild, auch wenn eine Ecke weggeschnitten ist.</summary>
        Private Function GuideDisplayPercent(vm As EditorViewModel, quellProzent As Double,
                                             quellIstSenkrecht As Boolean) As Double
            If vm Is Nothing Then Return Double.NaN
            Dim p = If(quellIstSenkrecht,
                       vm.SourcePercentToDisplayPercent(quellProzent, 50.0),
                       vm.SourcePercentToDisplayPercent(50.0, quellProzent))
            If Not p.HasValue Then
                ' Ausserhalb des Ausschnitts: die Mitte der anderen Achse traegt nicht, also an
                ' mehreren Stellen versuchen, bevor die Linie aufgegeben wird.
                For Each q In New Double() {10.0, 25.0, 75.0, 90.0}
                    p = If(quellIstSenkrecht,
                           vm.SourcePercentToDisplayPercent(quellProzent, q),
                           vm.SourcePercentToDisplayPercent(q, quellProzent))
                    If p.HasValue Then Exit For
                Next
            End If
            If Not p.HasValue Then Return Double.NaN
            Return If(GuideIsVerticalOnScreen(vm, quellIstSenkrecht), p.Value.X, p.Value.Y)
        End Function

        ''' <summary>Steht eine im Quellraum senkrechte Linie auch auf dem Schirm senkrecht? Bei
        ''' einer Vierteldrehung um 90 oder 270 Grad tauschen die Achsen.</summary>
        Private Shared Function GuideIsVerticalOnScreen(vm As EditorViewModel, quellIstSenkrecht As Boolean) As Boolean
            Dim q = ImageGeometryMapper.NormalizeQuarterTurn(If(vm Is Nothing, 0, vm.AppliedRotationDegrees))
            Return If(q = 90 OrElse q = 270, Not quellIstSenkrecht, quellIstSenkrecht)
        End Function

        ''' <summary>Canvas-Koordinate einer Hilfslinie, oder NaN.</summary>
        Private Function GuideCanvasPosition(vm As EditorViewModel, imageRect As Avalonia.Rect,
                                             quellProzent As Double, quellIstSenkrecht As Boolean) As Double
            Dim pct = GuideDisplayPercent(vm, quellProzent, quellIstSenkrecht)
            If Double.IsNaN(pct) Then Return Double.NaN
            Return If(GuideIsVerticalOnScreen(vm, quellIstSenkrecht),
                      imageRect.Left + pct / 100.0 * imageRect.Width,
                      imageRect.Top + pct / 100.0 * imageRect.Height)
        End Function

        Private Sub UpdateGuideLines()
            Dim layer = Me.FindControl(Of Canvas)("GuideLayer")
            If layer Is Nothing Then Return
            layer.Children.Clear()

            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing Then Return
            layer.Width = canvas.Bounds.Width
            layer.Height = canvas.Bounds.Height
            If Not _showRulers OrElse vm Is Nothing Then Return

            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            Dim displayWidth = vm.DisplayImageWidthPixels
            Dim displayHeight = vm.DisplayImageHeightPixels
            If displayWidth <= 0 OrElse displayHeight <= 0 Then Return
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            For Each quellIstSenkrecht In New Boolean() {True, False}
                For Each guide In If(quellIstSenkrecht, _guidesX, _guidesY)
                    Dim pos = GuideCanvasPosition(vm, imageRect, guide, quellIstSenkrecht)
                    ' NaN heisst: die Linie liegt im aktuellen Ausschnitt gar nicht - nicht zeichnen,
                    ' aber auch nicht loeschen. Ein weiter aufgezogener Beschnitt bringt sie zurueck.
                    If Double.IsNaN(pos) Then Continue For
                    If GuideIsVerticalOnScreen(vm, quellIstSenkrecht) Then
                        Dim x = Math.Floor(pos) + 0.5
                        layer.Children.Add(CreateGuideLine(New Avalonia.Point(x, 0), New Avalonia.Point(x, layer.Height)))
                    Else
                        Dim y = Math.Floor(pos) + 0.5
                        layer.Children.Add(CreateGuideLine(New Avalonia.Point(0, y), New Avalonia.Point(layer.Width, y)))
                    End If
                Next
            Next
        End Sub

        Private Shared Function CreateGuideLine(startPoint As Avalonia.Point, endPoint As Avalonia.Point) As Line
            Return New Line With {
                .StartPoint = startPoint,
                .EndPoint = endPoint,
                .Stroke = GuideBrush,
                .StrokeThickness = 1,
                .IsHitTestVisible = False
            }
        End Function

        ''' Wandelt eine Hilfslinie (Bildpixel) in ihre Canvas-Koordinate um.
        Private Shared Function GuideToCanvas(guide As Double, axisStart As Double, axisLength As Double, imageLength As Double) As Double
            If imageLength <= 0 Then Return axisStart
            Return axisStart + guide / imageLength * axisLength
        End Function

        ''' Index der Hilfslinie unter dem Zeiger, oder -1. Senkrechte Linien haben Vorrang, wenn beide
        ''' gleich nah liegen - sonst ließe sich eine Kreuzung nie in beide Richtungen auflösen.
        Private Function HitTestGuide(position As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel,
                                      ByRef isVertical As Boolean) As Integer
            isVertical = False
            If vm Is Nothing Then Return -1
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return -1

            Dim displayWidth = vm.DisplayImageWidthPixels
            Dim displayHeight = vm.DisplayImageHeightPixels
            If displayWidth <= 0 OrElse displayHeight <= 0 Then Return -1
            Dim bestIndex = -1
            Dim bestDistance = GuideHitTolerance

            For i = 0 To _guidesY.Count - 1
                Dim pos = GuideCanvasPosition(vm, imageRect, _guidesY(i), False)
                If Double.IsNaN(pos) Then Continue For
                Dim aufAchse = If(GuideIsVerticalOnScreen(vm, False), position.X, position.Y)
                Dim distance = Math.Abs(aufAchse - pos)
                If distance <= bestDistance Then
                    bestDistance = distance
                    bestIndex = i
                End If
            Next
            For i = 0 To _guidesX.Count - 1
                Dim pos = GuideCanvasPosition(vm, imageRect, _guidesX(i), True)
                If Double.IsNaN(pos) Then Continue For
                Dim aufAchse = If(GuideIsVerticalOnScreen(vm, True), position.X, position.Y)
                Dim distance = Math.Abs(aufAchse - pos)
                If distance <= bestDistance Then
                    bestDistance = distance
                    bestIndex = i
                    isVertical = True
                End If
            Next
            Return bestIndex
        End Function

        Private Sub BeginGuideDrag(isVertical As Boolean, index As Integer)
            _guideDragIsVertical = isVertical
            _guideDragIndex = index
            _isGuideDragging = True
        End Sub

        Private Sub UpdateGuideDrag(canvasPosition As Avalonia.Point)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            Dim aufSchirmSenkrecht = GuideIsVerticalOnScreen(vm, _guideDragIsVertical)
            Dim axisStart = If(aufSchirmSenkrecht, imageRect.Left, imageRect.Top)
            Dim axisLength = If(aufSchirmSenkrecht, imageRect.Width, imageRect.Height)
            Dim pointerOnAxis = If(aufSchirmSenkrecht, canvasPosition.X, canvasPosition.Y)

            ' NICHT auf das Bild klemmen: eine Hilfslinie soll sich auch daneben legen lassen, etwa
            ' um einen Abstand zum Bildrand zu markieren.
            Dim anzeigeProzent = (pointerOnAxis - axisStart) / axisLength * 100.0
            Dim source = If(aufSchirmSenkrecht,
                            vm.DisplayToSourcePercent(anzeigeProzent, 50.0),
                            vm.DisplayToSourcePercent(50.0, anzeigeProzent))
            ' Neben dem Bildinhalt gibt es keinen Quellpunkt. Dann linear weiterrechnen: der
            ' Massstab der Anzeige gilt dort naeherungsweise weiter, und die Linie bleibt greifbar.
            Dim value As Double
            If source.HasValue Then
                value = If(_guideDragIsVertical, CDbl(source.Value.X), CDbl(source.Value.Y))
            Else
                Dim border = If(anzeigeProzent < 50.0, 1.0, 99.0)
                Dim anker = If(aufSchirmSenkrecht,
                               vm.DisplayToSourcePercent(border, 50.0),
                               vm.DisplayToSourcePercent(50.0, border))
                If Not anker.HasValue Then Return
                Dim anchorValue = If(_guideDragIsVertical, CDbl(anker.Value.X), CDbl(anker.Value.Y))
                value = anchorValue + (anzeigeProzent - border)
            End If

            Dim guides = If(_guideDragIsVertical, _guidesX, _guidesY)
            If _guideDragIndex < 0 OrElse _guideDragIndex >= guides.Count Then Return
            guides(_guideDragIndex) = value
            UpdateGuideLines()
        End Sub

        ''' <summary>Geloescht wird NUR, wenn die Linie zurueck auf ihr Lineal gezogen wird - also
        ''' ueber den Rand der Leinwand hinaus, an dem das Lineal sitzt. Neben dem Bild darf sie
        ''' liegen bleiben: eine Hilfslinie, die einen Abstand zum Bildrand markiert, ist genau dort
        ''' richtig. Vorher galt "neben dem Bild" bereits als Loeschen, und damit war das eine nicht
        ''' ohne das andere zu haben.
        '''
        ''' Das ist zugleich der Grund, warum ein blosser Klick aufs Lineal keine Linie erzeugt: er
        ''' beginnt und beendet den Zug an derselben Stelle, naemlich auf dem Lineal.</summary>
        Private Sub EndGuideDrag(canvasPosition As Avalonia.Point)
            If Not _isGuideDragging Then Return
            _isGuideDragging = False

            Dim guides = If(_guideDragIsVertical, _guidesX, _guidesY)
            Dim index = _guideDragIndex
            _guideDragIndex = -1
            If index < 0 OrElse index >= guides.Count Then Return

            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)

            Dim aufSchirmSenkrecht = GuideIsVerticalOnScreen(vm, _guideDragIsVertical)
            Dim pointerOnAxis = If(aufSchirmSenkrecht, canvasPosition.X, canvasPosition.Y)
            Dim canvasLength = If(aufSchirmSenkrecht, canvas.Bounds.Width, canvas.Bounds.Height)

            ' Die Lineale sitzen oben und links, also bei negativen Leinwandkoordinaten. Nur dort
            ' wird geloescht - und der Vollstaendigkeit halber auch weit hinter dem anderen Rand,
            ' wo die Linie ohnehin nicht mehr zu sehen waere.
            Const HinterDemRand As Double = 24.0
            Dim aufDasLinealZurueck = pointerOnAxis < 0 OrElse pointerOnAxis > canvasLength + HinterDemRand
            If aufDasLinealZurueck Then guides.RemoveAt(index)
            UpdateGuideLines()
        End Sub

        Public Sub OnRulerPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not _showRulers Then Return
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            Dim ruler = TryCast(sender, RulerControl)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If ruler Is Nothing OrElse canvas Is Nothing OrElse vm Is Nothing OrElse vm.CurrentImage Is Nothing Then Return

            ' Das obere Lineal liefert waagerechte Hilfslinien, das linke senkrechte.
            Dim isVertical = Not ruler.IsHorizontal
            Dim guides = If(isVertical, _guidesX, _guidesY)
            guides.Add(0.0)
            BeginGuideDrag(isVertical, guides.Count - 1)
            e.Pointer.Capture(ruler)
            UpdateGuideDrag(e.GetPosition(canvas))
            e.Handled = True
        End Sub

        Public Sub OnRulerPointerMoved(sender As Object, e As PointerEventArgs)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            Dim position = e.GetPosition(canvas)
            UpdateRulerMarkers(position)
            If Not _isGuideDragging Then Return
            ' Ohne gedrueckte Taste ist der Zug vorbei: verlaesst ein Stift das Tablett, kommt kein
            ' Loslassen an, und die Linie klebte am Zeiger. Der Fang liegt dann noch beim Lineal.
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then
                EndGuideDrag(position)
                If ReferenceEquals(e.Pointer.Captured, sender) Then e.Pointer.Capture(Nothing)
                e.Handled = True
                Return
            End If
            UpdateGuideDrag(position)
            e.Handled = True
        End Sub

        ''' <summary>Der Fang ging mitten im Zug verloren (Dialog, Fensterwechsel): die Linie bleibt
        ''' dort stehen, wo sie zuletzt lag. Nach einem gewoehnlichen Loslassen ist der Zug hier schon
        ''' beendet.</summary>
        Public Sub OnRulerCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            If Not _isGuideDragging Then Return
            _isGuideDragging = False
            _guideDragIndex = -1
            UpdateGuideLines()
        End Sub

        Public Sub OnRulerPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If Not _isGuideDragging Then Return
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            EndGuideDrag(e.GetPosition(canvas))
            e.Pointer.Capture(Nothing)
            e.Handled = True
        End Sub

        Private Function GetDisplayedImageRect(canvas As Canvas, vm As EditorViewModel) As Avalonia.Rect
            Dim displayBitmap = vm?.DisplayImage
            If canvas Is Nothing OrElse vm Is Nothing OrElse displayBitmap Is Nothing Then Return New Avalonia.Rect()
            Dim effectiveSize = GetEffectiveDisplaySize(vm)
            Dim scale = SliderToZoom(_zoomSliderValue) / 100.0
            ' EXAKT dieselbe Rechnung (inkl. Rundung auf ganze Geraete-Pixel) wie in UpdateSliderLayout,
            ' das die Bild-Controls und die Overlays platziert. Vorher rundete nur die eine Seite: das
            ' Objekt-Overlay bekam seine Groesse aus dem GERUNDETEN Rechteck, der Zieh-Code rechnete sie
            ' gegen das UNGERUNDETE zurueck - pro Verschieben schrumpfte ein Objekt so um bis zu einen
            ' halben Anzeigepixel, bei starker Verkleinerung also um ganze Bildpixel (Befund:
            ' 1000x1000 wurde nach dem Verschieben zu 1000x999).
            Dim iw = Math.Round(effectiveSize.Width * scale, MidpointRounding.AwayFromZero)
            Dim ih = Math.Round(effectiveSize.Height * scale, MidpointRounding.AwayFromZero)
            Dim ix = Math.Round((canvas.Bounds.Width - iw) / 2.0 + _panX, MidpointRounding.AwayFromZero)
            Dim iy = Math.Round((canvas.Bounds.Height - ih) / 2.0 + _panY, MidpointRounding.AwayFromZero)
            Return New Avalonia.Rect(ix, iy, iw, ih)
        End Function

        Private Function ClampPointToRect(point As Avalonia.Point, rect As Avalonia.Rect) As Avalonia.Point
            Return New Avalonia.Point(Math.Max(rect.Left, Math.Min(rect.Right, point.X)),
                                      Math.Max(rect.Top, Math.Min(rect.Bottom, point.Y)))
        End Function

        Private Shared _pipetteCursor As Cursor = Nothing

        ''' Rastert den Pipetten-Mauszeiger einmalig aus dem Outline-SVG-Asset und cached ihn -
        ''' Cursor-Erstellung ist nicht ganz billig und ändert sich nie.
        Private Shared Function GetPipetteCursor() As Cursor
            If _pipetteCursor Is Nothing Then
                Try
                    _pipetteCursor = CreateCursorFromSvgAsset(
                        "avares://FerrumPix/Assets/Icons/phosphor/regular/eyedropper.svg",
                        New PixelPoint(5, 27))
                Catch
                    _pipetteCursor = New Cursor(StandardCursorType.Cross)
                End Try
            End If
            Return _pipetteCursor
        End Function

        Private Shared Function CreateCursorFromSvgAsset(source As String, hotspot As PixelPoint, Optional canvasSize As Integer = 32) As Cursor
            Dim resolvedSource = SvgIcon.ResolveIconSource(source)
            Using stream = Avalonia.Platform.AssetLoader.Open(New Uri(resolvedSource))
                Using svg As New SKSvg()
                    Dim picture = SvgPreviewService.LoadSelfContained(svg, stream)
                    If picture Is Nothing Then Throw New InvalidOperationException("Cursor SVG could not be loaded.")

                    Dim bounds = picture.CullRect
                    If bounds.Width <= 0 OrElse bounds.Height <= 0 Then Throw New InvalidOperationException("Cursor SVG has invalid bounds.")

                    Dim padding = 2.0F
                    Dim scale = Math.Min((canvasSize - padding * 2) / bounds.Width, (canvasSize - padding * 2) / bounds.Height)
                    Dim offsetX = (canvasSize - bounds.Width * scale) / 2.0F - bounds.Left * scale
                    Dim offsetY = (canvasSize - bounds.Height * scale) / 2.0F - bounds.Top * scale

                    ' Gezeichnet wird in ein SKBitmap, das ohne PNG-Rundlauf zum Avalonia-Bild wird.
                    Using target = New SKBitmap(New SKImageInfo(canvasSize, canvasSize, SKColorType.Bgra8888, SKAlphaType.Premul)),
                          canvas = New SKCanvas(target)
                        canvas.Clear(SKColors.Transparent)

                        ' Die Kontur-Icons bestehen aus dünnen dunklen Linien und verschwinden als Mauszeiger
                        ' über dunklem Bildinhalt. Deshalb liegt darunter eine geweitete weiße Silhouette des
                        ' Icons: erst die Zeichnung um HaloRadius aufdicken, dann komplett weiß einfärben.
                        Const haloRadius As Single = 2.0F
                        Using haloPaint As New SKPaint()
                            haloPaint.ImageFilter = SKImageFilter.CreateColorFilter(
                                SKColorFilter.CreateBlendMode(SKColors.White, SKBlendMode.SrcIn),
                                SKImageFilter.CreateDilate(haloRadius, haloRadius))
                            canvas.SaveLayer(haloPaint)
                            canvas.Translate(offsetX, offsetY)
                            canvas.Scale(scale)
                            canvas.DrawPicture(picture)
                            canvas.Restore()
                        End Using

                        canvas.Translate(offsetX, offsetY)
                        canvas.Scale(scale)
                        canvas.DrawPicture(picture)
                        canvas.Flush()

                        Return New Cursor(ImageOrientationService.ToAvaloniaBitmapFast(target), hotspot)
                    End Using
                End Using
            End Using
        End Function

        ''' Pipette: nimmt die Farbe an der Zeigerposition direkt aus dem aktuell angezeigten
        ''' DisplayImage (voll bearbeitete Live-Vorschau inkl. Objekte) - man bekommt also genau die
        ''' Farbe, die man sieht. Avalonia-Bitmaps erlauben keinen direkten Pixelzugriff, daher über PNG-Bytes nach
        ''' SkiaSharp dekodiert - die Live-Vorschau fragt bei jeder Mausbewegung, deshalb hält
        ''' GetPickSampleBitmap das Ergebnis fest, bis eine andere Bildfassung angezeigt wird.
        Private Function SampleDisplayedColor(vm As EditorViewModel, imageRect As Avalonia.Rect, screenPoint As Avalonia.Point) As Color?
            Dim bitmap = vm?.DisplayImage
            If bitmap Is Nothing OrElse imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return Nothing
            Dim decoded = GetPickSampleBitmap(bitmap)
            If decoded Is Nothing Then Return Nothing

            Dim pos = ClampPointToRect(screenPoint, imageRect)
            Dim xPct = (pos.X - imageRect.Left) / imageRect.Width
            Dim yPct = (pos.Y - imageRect.Top) / imageRect.Height
            Dim px = Math.Max(0, Math.Min(decoded.Width - 1, CInt(xPct * decoded.Width)))
            Dim py = Math.Max(0, Math.Min(decoded.Height - 1, CInt(yPct * decoded.Height)))

            ' Der Weissabgleich misst eine FLAECHE, die neutral sein soll, und bittet deshalb um
            ' einen Mittelwert; Malfarbe und Filmtraeger wollen genau den Bildpunkt unter der Lupe.
            ' Welches von beidem gilt, sagt die Pipette beim Start (BeginColorPick).
            Dim radius = If(vm Is Nothing, 0, vm.ColorPickSampleRadius)
            If radius <= 0 Then
                Dim sampled = decoded.GetPixel(px, py)
                Return Color.FromArgb(sampled.Alpha, sampled.Red, sampled.Green, sampled.Blue)
            End If

            Dim sumR As Long = 0, sumG As Long = 0, sumB As Long = 0, sumA As Long = 0, count As Integer = 0
            For sampleY As Integer = Math.Max(0, py - radius) To Math.Min(decoded.Height - 1, py + radius)
                For sampleX As Integer = Math.Max(0, px - radius) To Math.Min(decoded.Width - 1, px + radius)
                    Dim pixel = decoded.GetPixel(sampleX, sampleY)
                    sumR += pixel.Red
                    sumG += pixel.Green
                    sumB += pixel.Blue
                    sumA += pixel.Alpha
                    count += 1
                Next
            Next
            If count = 0 Then Return Nothing
            Return Color.FromArgb(CByte(sumA \ count), CByte(sumR \ count),
                                  CByte(sumG \ count), CByte(sumB \ count))
        End Function

        Private Function GetPickSampleBitmap(bitmap As Bitmap) As SKBitmap
            If _pickSampleBitmap IsNot Nothing AndAlso _pickSampleSource Is bitmap Then Return _pickSampleBitmap
            ReleasePickSampleBitmap()
            Try
                _pickSampleBitmap = ImageOrientationService.ToSkBitmap(bitmap)
            Catch
                _pickSampleBitmap = Nothing
            End Try
            If _pickSampleBitmap IsNot Nothing Then _pickSampleSource = bitmap
            Return _pickSampleBitmap
        End Function

        Private Sub ReleasePickSampleBitmap()
            _pickSampleBitmap?.Dispose()
            _pickSampleBitmap = Nothing
            _pickSampleSource = Nothing
        End Sub

        ''' Die Anzeige an der Pipette (PickColorReadout): Farbfeld und Wert der Farbe, die der
        ''' Klick übernähme, als Hex-Wert, R G B oder beides (Einstellung PickerReadout). Welche
        ''' Farbe das ist, sagt das ViewModel je Pipette (ResolveColorPickReadout,
        ''' ResolveColorRangeReadout); hier wird nur noch gezeigt.
        Private Sub UpdatePickColorBadge(previewCanvas As Canvas, position As Avalonia.Point, color As Color?)
            Me.FindControl(Of PickColorReadout)("PickColorBadge")?.ShowAt(previewCanvas, position, color)
        End Sub

        Private Sub HidePickColorBadge()
            Me.FindControl(Of PickColorReadout)("PickColorBadge")?.HideReadout()
        End Sub

        ''' Verlässt das Werkzeug den Farbbereich, verschwindet dessen Anzeige sofort und nicht erst
        ''' bei der nächsten Bewegung; das für sie dekodierte Anzeigebild wird mit frei.
        Private Sub HideColorRangeReadoutIfInactive()
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse vm.IsPickingColorFromImage OrElse vm.IsColorRangePickActive Then Return
            HidePickColorBadge()
            ReleasePickSampleBitmap()
        End Sub

        Private Sub UpdateSelectionOverlayFromDrag()
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionDragOverlay")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If overlay Is Nothing Then Return

            ' WICHTIG: Dies ist absichtlich ein REINER View-Zwischenstand. Beim Aufziehen darf
            ' weder die Auswahl im ViewModel veraendert noch das Bildlayout neu gerechnet werden:
            ' beides kann Korrektur-/Szenen-Render anstoßen. Die echte Auswahl wird ausschließlich
            ' in CommitSelectionDrag beim Loslassen mit SetSelectionRect/SetSelectionEllipse gesetzt.
            ' Gleichbleibende Styled Properties nicht erneut schreiben; jede davon invalidiert sonst
            ' den Overlay-Render, obwohl sich beim freien Rechteckzug nur dessen Geometrie ändert.
            Dim left = Math.Min(_selectionStart.X, _selectionEnd.X)
            Dim top = Math.Min(_selectionStart.Y, _selectionEnd.Y)
            Dim width = Math.Abs(_selectionEnd.X - _selectionStart.X)
            Dim height = Math.Abs(_selectionEnd.Y - _selectionStart.Y)
            ' Der Rahmen der Objektauswahl ist immer ein Rechteck; im Masken-Werkzeug kann als
            ' Auswahlform noch die Ellipse eingestellt sein.
            Dim shapeMode = If(vm IsNot Nothing AndAlso Not _isSubjectDragging AndAlso vm.SelectionMode = "Ellipse", "Ellipse", "Rectangle")
            Dim combineMode = If(vm Is Nothing, "New", vm.SelectionCombineMode)
            If _isSubjectDragging AndAlso Not _subjectDragAdds Then combineMode = "Subtract"
            If Not String.Equals(overlay.ShapeMode, shapeMode, StringComparison.Ordinal) Then overlay.ShapeMode = shapeMode
            If Not String.Equals(overlay.CombineMode, combineMode, StringComparison.Ordinal) Then overlay.CombineMode = combineMode
            If overlay.Points IsNot Nothing Then overlay.Points = Nothing
            If overlay.EdgePoints IsNot Nothing Then overlay.EdgePoints = Nothing
            If Not overlay.IsVisible Then overlay.IsVisible = True
            Avalonia.Controls.Canvas.SetLeft(overlay, left)
            Avalonia.Controls.Canvas.SetTop(overlay, top)
            overlay.Width = Math.Max(1, width)
            overlay.Height = Math.Max(1, height)
        End Sub

        ''' <summary>STRG hält beim Aufziehen von Rechteck- und Ellipsenauswahl die Seiten gleich.
        ''' Damit entsteht unabhängig von der Zugrichtung ein Quadrat beziehungsweise ein Kreis.</summary>
        Private Function ConstrainSelectionDragToSquare(pointer As Avalonia.Point,
                                                         modifiers As KeyModifiers,
                                                         vm As EditorViewModel) As Avalonia.Point
            If vm Is Nothing OrElse Not modifiers.HasFlag(KeyModifiers.Control) OrElse
               (vm.SelectionMode <> "Rectangle" AndAlso vm.SelectionMode <> "Ellipse") Then
                Return pointer
            End If

            Dim deltaX = pointer.X - _selectionStart.X
            Dim deltaY = pointer.Y - _selectionStart.Y
            Dim length = Math.Max(Math.Abs(deltaX), Math.Abs(deltaY))
            If Math.Abs(deltaX) >= Math.Abs(deltaY) Then
                deltaY = If(deltaY < 0, -length, length)
            Else
                deltaX = If(deltaX < 0, -length, length)
            End If
            Return New Avalonia.Point(_selectionStart.X + deltaX, _selectionStart.Y + deltaY)
        End Function

        ''' Repositioniert das Auswahl-Overlay anhand der im ViewModel gespeicherten Auswahl (Prozent-
        ''' vom-Bild), z.B. nach Zoom/Pan-Änderungen - analog zu PositionCropOverlayFromViewModel.
        Private Sub PositionSelectionOverlayFromViewModel(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionOverlay")
            Dim maskOverlay = Me.FindControl(Of Image)("SelectionMaskOverlay")
            Dim vm = TryCast(DataContext, EditorViewModel)
            ' MASKE = rotes Quick-Mask-Overlay über das ganze Bild, KEINE Laufameisen. Entscheidend ist die
            ' ART der aktiven Auswahl (ActiveSelectionIsMask), NICHT das Werkzeug - so zeigt eine Masken-
            ' Ebene überall rot, eine Auswahl-Ebene überall Ameisen. Das rote Bild deckt den ganzen
            ' Anzeigebereich ab (BuildSelectionRedOverlayBitmap) und wird per Stretch=Fill gestreckt.
            ' Ein Verlauf hat KEINE aktive Auswahl (er ist gerechnet, nicht gemalt) - trotzdem zeigt
            ' er dieselbe rote Deckung. Deshalb reicht hier auch ein markierter Verlauf als Grund.
            PositionPreview(ix, iy, iw, ih)
            PositionPerspectiveOverlay(ix, iy, iw, ih)
            PositionPerspectiveGuideOverlay(ix, iy, iw, ih)
            PositionGridWarpOverlay(ix, iy, iw, ih)
            PositionLineWarpOverlay(ix, iy, iw, ih)
            PositionEnvelopeWarpOverlay(ix, iy, iw, ih)
            PositionGradientOverlay(ix, iy, iw, ih)
            PositionPathOverlay(ix, iy, iw, ih)
            ' ZWEI getrennte Entscheidungen, und das ist der Punkt: ob es eine MASKE ist, entscheidet
            ' allein ueber die Laufameisen - ob gerade ein rotes Bild vorliegt, nur ueber das Rot.
            ' Vorher hing beides an einer Bedingung, und immer wenn das rote Bild fehlte, erschienen
            ' die Ameisen. Es fehlt aber regelmaessig mit Absicht: beim ersten Reglerdreh wird es
            ' ausgeblendet, weil es sonst verdeckt, was man beurteilt. Genau dann sah man bei einer
            ' Maske ploetzlich Ameisen - die es bei einer Maske nie geben darf.
            Dim isMask = vm IsNot Nothing AndAlso EditorViewModel.IsSelectionScopeTool(vm.CurrentTool) AndAlso
                           (vm.ActiveSelectionIsMask OrElse vm.HasSelectedGradientMask OrElse vm.IsMaskGrayscaleView)
            If isMask Then
                If overlay IsNot Nothing Then overlay.IsVisible = False
                If maskOverlay IsNot Nothing Then
                    maskOverlay.IsVisible = vm.SelectionMaskPreviewImage IsNot Nothing AndAlso Not HidesMaskOverlay(vm)
                    Avalonia.Controls.Canvas.SetLeft(maskOverlay, ix)
                    Avalonia.Controls.Canvas.SetTop(maskOverlay, iy)
                    maskOverlay.Width = iw
                    maskOverlay.Height = ih
                End If
                Return
            End If
            If vm Is Nothing OrElse Not EditorViewModel.IsSelectionScopeTool(vm.CurrentTool) OrElse Not vm.HasActiveSelection Then
                HideCurrentSelectionOverlay()
                Return
            End If
            Dim left = ix + iw * vm.SelectionXPercent / 100.0
            Dim top = iy + ih * vm.SelectionYPercent / 100.0
            Dim width = Math.Max(1, iw * vm.SelectionWidthPercent / 100.0)
            Dim height = Math.Max(1, ih * vm.SelectionHeightPercent / 100.0)
            Dim maskEdgePoints = BuildOverlayMaskEdgePoints(vm, width, height)
            Dim hasMaskEdgePoints = maskEdgePoints IsNot Nothing AndAlso maskEdgePoints.Count > 0

            If maskOverlay IsNot Nothing Then
                maskOverlay.IsVisible = False
                Avalonia.Controls.Canvas.SetLeft(maskOverlay, left)
                Avalonia.Controls.Canvas.SetTop(maskOverlay, top)
                maskOverlay.Width = width
                maskOverlay.Height = height
            End If

            If overlay IsNot Nothing Then
                ' Ausgeblendet (STRG+H) wird nur die Sichtbarkeit; Lage und Form laufen weiter mit,
                ' damit die Ameisen beim Einblenden dort stehen, wo die Auswahl inzwischen liegt.
                ' Waehrend eines Rahmenzugs an der herausgehobenen Ebene zeigt allein der Rahmen die
                ' neue Lage; die Auswahl folgt erst beim Loslassen (IsLiftedSelectionTransforming).
                overlay.IsVisible = Not vm.IsSelectionOverlayHidden AndAlso Not vm.IsLiftedSelectionTransforming
                overlay.ShapeMode = vm.SelectionShapeMode
                overlay.CombineMode = "New"
                overlay.EdgePoints = maskEdgePoints
                overlay.Points = If(hasMaskEdgePoints, Nothing, BuildOverlayPoints(vm, ix, iy, iw, ih, left, top))
                Avalonia.Controls.Canvas.SetLeft(overlay, left)
                Avalonia.Controls.Canvas.SetTop(overlay, top)
                overlay.Width = width
                overlay.Height = height
            End If
        End Sub

        ''' <summary>Greifradius der Verlaufs-Anfasser in Bildschirmpixeln. 12 war messbar zu knapp: die
        ''' Linien sind duenn, und der Zeiger muss sie nicht treffen, sondern nur meinen. Liegen sie
        ''' dichter beieinander, teilt der Treffertest den Platz auf (MaskGradientHandles).</summary>
        Private Const GradientSlopPixels As Double = MaskGradientHandles.GripScreenPoints

        ''' <summary>Fasst ein Zug im Bild gerade einen Verlauf an oder zieht er einen neuen auf?</summary>
        Private Shared Function TakesGradientDrag(vm As EditorViewModel) As Boolean
            Return vm.CurrentTool = EditorTool.Mask AndAlso Not vm.IsMaskBrushMode AndAlso
                   Not vm.IsMaskMoveMode AndAlso Not vm.IsMaskObjectMode AndAlso Not vm.IsMaskDepthMode AndAlso
                   Not vm.IsMaskLuminanceRangeMode
        End Function

        ''' <summary>Hebt die Linie des linearen Verlaufs unter dem Zeiger hervor und liefert den
        ''' Mauszeiger dazu; Nothing, wenn dort nichts zu fassen ist.</summary>
        Private Function UpdateGradientHover(canvas As Canvas, vm As EditorViewModel, e As PointerEventArgs) As Cursor
            Dim overlay = Me.FindControl(Of GradientMaskOverlayControl)("GradientMaskOverlay")
            If overlay Is Nothing Then Return Nothing
            If Not _isGradientDragging AndAlso (_isPanMode OrElse _isPanDragging OrElse _isGuideDragging OrElse
               vm.IsPickingColorFromImage OrElse vm.IsMaskColorRangeMode OrElse Not TakesGradientDrag(vm)) Then
                overlay.HoveredHandle = MaskGradientHandles.NoHandle
                Return Nothing
            End If
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            Dim p = e.GetPosition(canvas)
            Return overlay.UpdateHover(New Avalonia.Point(p.X - imageRect.Left, p.Y - imageRect.Top), GradientSlopPixels, _isGradientDragging)
        End Function

        ''' <summary>Legt Linien und Griffe des markierten Verlaufs über das Bild. Die Geometrie kommt
        ''' in Anzeige-Prozent aus dem ViewModel und wird hier auf den dargestellten Bildbereich
        ''' umgerechnet - damit sitzt sie bei jedem Zoom- und Panstand richtig.</summary>
        Private Sub PositionGradientOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of GradientMaskOverlayControl)("GradientMaskOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim geo = If(vm Is Nothing, Nothing, vm.GradientGeometry)
            If vm Is Nothing OrElse vm.CurrentTool <> EditorTool.Mask OrElse geo Is Nothing OrElse
               iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.GeometryValues = Nothing
                Return
            End If
            overlay.GeometryValues = MaskGradientHandles.ToPixels(geo, iw, ih)
            Avalonia.Controls.Canvas.SetLeft(overlay, ix)
            Avalonia.Controls.Canvas.SetTop(overlay, iy)
            overlay.Width = iw
            overlay.Height = ih
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            overlay.VisibleArea = If(canvas Is Nothing, New Avalonia.Rect(), New Avalonia.Rect(-ix, -iy, canvas.Bounds.Width, canvas.Bounds.Height))
            ' Achse und Griffe gehoeren zur Maskenanzeige und verschwinden mit ihr (STRG+H), auch im
            ' Graustufenblick: der zeigt die Maske, nicht ihre Bedienelemente.
            overlay.IsVisible = Not vm.IsSelectionOverlayHidden
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Legt Stuetzpunkte und Griffe des freien Pfades ueber das Bild - den laufenden
        ''' Entwurf oder den markierten fertigen Pfad. Derselbe Weg wie beim Verlaufs-Overlay: die
        ''' Punkte kommen in Anzeige-Prozent und werden auf den dargestellten Bildbereich gerechnet,
        ''' damit sie bei jedem Zoom- und Panstand sitzen.</summary>
        Private Sub PositionPathOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of PathOverlayControl)("PathOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim values = If(vm Is Nothing, Nothing, vm.PathOverlayValues)
            If values Is Nothing OrElse iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.NodeValues = Nothing
                Return
            End If
            overlay.NodeValues = values
            Avalonia.Controls.Canvas.SetLeft(overlay, ix)
            Avalonia.Controls.Canvas.SetTop(overlay, iy)
            overlay.Width = iw
            overlay.Height = ih
            overlay.IsVisible = True
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Die Punkte des sichtbaren Pfads nachziehen, ohne neu anzulegen: ENTF aendert sie
        ''' vom Fenster aus, also ohne dass die Buehne selbst etwas getan haette.</summary>
        Private Sub RefreshPathOverlayValues()
            Dim overlay = Me.FindControl(Of PathOverlayControl)("PathOverlay")
            If overlay Is Nothing OrElse Not overlay.IsVisible Then Return
            Dim values = TryCast(DataContext, EditorViewModel)?.PathOverlayValues
            overlay.NodeValues = values
            If values Is Nothing Then overlay.IsVisible = False
        End Sub

        ''' <summary>Liegt der Zeiger auf einer Ecke des Verzerrungsvierecks? Nur zur Frage, ob ein
        ''' Klick NEBEN dem Bild durchgelassen werden muss - gefasst wird er weiter unten.</summary>
        Private Function HitsWarpCorner(vm As EditorViewModel, canvas As Canvas,
                                               position As Avalonia.Point) As Boolean
            If vm Is Nothing OrElse canvas Is Nothing Then Return False
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            ' Liegen die Perspektivlinien ueber dem Bild, sind deren Endpunkte die Anfasser: auch
            ' sie koennen nach dem Entzerren ausserhalb liegen, und der Druck muss dort ankommen.
            If vm.IsPerspectiveGuideActive Then
                Dim g = vm.PerspectiveGuideValues
                If g Is Nothing OrElse g.Length < 2 Then Return False
                Dim count = CInt(g(0))
                If g.Length < 2 + count * 5 Then Return False
                For i = 0 To count - 1
                    For part = 0 To 1
                        Dim px = g(2 + i * 5 + part * 2), py = g(3 + i * 5 + part * 2)
                        If Double.IsNaN(px) OrElse Double.IsNaN(py) Then Continue For
                        Dim gx = rect.Left + px / 100.0 * rect.Width
                        Dim gy = rect.Top + py / 100.0 * rect.Height
                        If Math.Abs(position.X - gx) <= CornerHandleTolerance AndAlso
                           Math.Abs(position.Y - gy) <= CornerHandleTolerance Then Return True
                    Next
                Next
                Return False
            End If
            ' Bei einer markierten Ebene sind es deren Ecken, nicht die Perspektive des
            ' Gesamtbilds. Die können bewusst weit über die Bildgrenze hinausreichen; mit den
            ' Bildwerten traf die Außenbereich-Prüfung nie und der Canvas räumte die Auswahl vor
            ' dem Start des Zugs ab.
            Dim corners = If(vm.ShowsObjectCorners, vm.ObjectCornerValues, vm.PerspectiveCornerValues)
            If corners Is Nothing OrElse corners.Length < 8 Then Return False
            For i = 0 To 3
                Dim x = rect.Left + corners(i * 2) / 100.0 * rect.Width
                Dim y = rect.Top + corners(i * 2 + 1) / 100.0 * rect.Height
                If Math.Abs(position.X - x) <= CornerHandleTolerance AndAlso
                   Math.Abs(position.Y - y) <= CornerHandleTolerance Then Return True
            Next
            Return False
        End Function

        ''' <summary>Liegt der Zeiger auf einem Stuetzpunkt oder Griff eines Pfades? Gerechnet wird
        ''' im ViewModel, hier wird nur der Zeiger in Bildprozent gebracht - dieselbe Aufteilung wie
        ''' bei den uebrigen Anfassern.</summary>
        Private Function HitsPathPoint(vm As EditorViewModel, canvas As Canvas,
                                       position As Avalonia.Point) As Boolean
            If vm Is Nothing OrElse canvas Is Nothing Then Return False
            If Not vm.CanEditPathNodes AndAlso Not vm.HasPathDraft Then Return False
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            Const pathSlopPixels As Double = 12.0
            Return vm.HitsPathPointPercent((position.X - rect.Left) / rect.Width * 100.0,
                                           (position.Y - rect.Top) / rect.Height * 100.0,
                                           pathSlopPixels / rect.Width * 100.0,
                                           pathSlopPixels / rect.Height * 100.0)
        End Function

        ''' <summary>Liegt der Zeiger auf einem Rasterpunkt? Nur zur Frage, ob ein Klick NEBEN dem
        ''' Bild durchgelassen werden muss - gefasst wird er weiter unten.</summary>
        Private Function HitsGridPoint(vm As EditorViewModel, canvas As Canvas,
                                           position As Avalonia.Point) As Boolean
            If vm Is Nothing OrElse canvas Is Nothing Then Return False
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            Dim g = vm.WarpGridValues
            If g Is Nothing OrElse g.Length < 4 Then Return False
            Dim count = (CInt(g(0)) + 1) * (CInt(g(1)) + 1)
            For i = 0 To count - 1
                Dim px = g(2 + i * 2), py = g(3 + i * 2)
                If Double.IsNaN(px) OrElse Double.IsNaN(py) Then Continue For
                Dim x = rect.Left + px / 100.0 * rect.Width
                Dim y = rect.Top + py / 100.0 * rect.Height
                If Math.Abs(position.X - x) <= CornerHandleTolerance AndAlso
                   Math.Abs(position.Y - y) <= CornerHandleTolerance Then Return True
            Next
            Return False
        End Function

        ''' <summary>Liegt der Zeiger auf einem Endpunkt einer Verzerrungslinie? Nur zur Frage, ob
        ''' ein Klick im Textkasten durchgelassen werden muss - gefasst wird er weiter unten.</summary>
        Private Function HitsLinePoint(vm As EditorViewModel, canvas As Canvas,
                                           position As Avalonia.Point) As Boolean
            If vm Is Nothing OrElse canvas Is Nothing Then Return False
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            Dim g = vm.LineValues
            If g Is Nothing OrElse g.Length < 1 Then Return False
            Dim count = CInt(g(0)) * 4
            If g.Length < 1 + count * 2 Then Return False
            For i = 0 To count - 1
                Dim px = g(1 + i * 2), py = g(2 + i * 2)
                If Double.IsNaN(px) OrElse Double.IsNaN(py) Then Continue For
                Dim x = rect.Left + px / 100.0 * rect.Width
                Dim y = rect.Top + py / 100.0 * rect.Height
                If Math.Abs(position.X - x) <= CornerHandleTolerance AndAlso
                   Math.Abs(position.Y - y) <= CornerHandleTolerance Then Return True
            Next
            Return False
        End Function

        ''' <summary>Liegt der Zeiger auf einem der zwoelf Anfasser des Verformen-Werkzeugs? Nur zur
        ''' Frage, ob ein Klick neben dem Bild oder im Textkasten durchgelassen werden muss -
        ''' gefasst wird er weiter unten.</summary>
        Private Function HitsEnvelopePoint(vm As EditorViewModel, canvas As Canvas,
                                           position As Avalonia.Point) As Boolean
            If vm Is Nothing OrElse canvas Is Nothing Then Return False
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            Dim g = vm.EnvelopeValues
            If g Is Nothing OrElse g.Length < 24 Then Return False
            For i = 0 To 11
                Dim px = g(i * 2), py = g(i * 2 + 1)
                If Double.IsNaN(px) OrElse Double.IsNaN(py) Then Continue For
                Dim x = rect.Left + px / 100.0 * rect.Width
                Dim y = rect.Top + py / 100.0 * rect.Height
                If Math.Abs(position.X - x) <= CornerHandleTolerance AndAlso
                   Math.Abs(position.Y - y) <= CornerHandleTolerance Then Return True
            Next
            Return False
        End Function

        ''' <summary>Zeigt das Werkzeug gerade die Verzerren-Gruppen? Es MUSS dieselbe Bedingung
        ''' sein wie die des Panels (ShowWarpAdjustments), sonst liegen Regler und Anfasser
        ''' nicht zusammen. Genau das war der Fall, als es die Werkzeuge noch getrennt gab: die
        ''' Anfasser hingen am einen Werkzeug, der Knopf in der Leiste schaltete auf das andere -
        ''' das Panel erschien, im Bild war nichts zu sehen.</summary>
        Private Shared Function IsWarpTool(vm As EditorViewModel) As Boolean
            Return vm IsNot Nothing AndAlso vm.ShowWarpAdjustments
        End Function

        ''' <summary>Liegt gerade das Perspektiv-Viereck ueber dem Bild? Nur wenn das Werkzeug offen
        ''' ist UND im Panel die Perspektive gewaehlt wurde. Beide Overlays gleichzeitig waren ein
        ''' Fehler: die Eck-Anfasser und die Rasterpunkte liegen teils uebereinander.</summary>
        Private Shared Function ShowsPerspective(vm As EditorViewModel) As Boolean
            Return IsWarpTool(vm) AndAlso vm.IsWarpPerspective
        End Function

        Private Shared Function ShowsGrid(vm As EditorViewModel) As Boolean
            Return IsWarpTool(vm) AndAlso vm.IsWarpGrid
        End Function

        Private Shared Function ShowsLines(vm As EditorViewModel) As Boolean
            Return IsWarpTool(vm) AndAlso vm.IsWarpLines
        End Function

        Private Shared Function ShowsEnvelope(vm As EditorViewModel) As Boolean
            Return IsWarpTool(vm) AndAlso vm.IsWarpEnvelope
        End Function

        Private Shared Function ShowsLiquify(vm As EditorViewModel) As Boolean
            Return IsWarpTool(vm) AndAlso vm.IsWarpLiquify
        End Function

        ''' <summary>Legt die Live-Vorschau der Gitterverzerrung genau ueber den dargestellten
        ''' Bildbereich. Sie liegt unter den Overlays, damit die Rasterpunkte darauf sichtbar
        ''' bleiben.</summary>
        Private Sub PositionPreview(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim previewImage = Me.FindControl(Of Image)("ToolPreviewImage")
            If previewImage Is Nothing Then Return
            If iw <= 0 OrElse ih <= 0 Then Return
            ' Beim erweiterten Gitter reicht die Vorschau ueber den Bildrahmen hinaus
            ' (ToolPreviewMarginPercent je Seite) und zeigt dort, was hinausgezogen ist.
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim margin = If(vm Is Nothing, 0.0, vm.ToolPreviewMarginPercent / 100.0)
            Avalonia.Controls.Canvas.SetLeft(previewImage, ix - margin * iw)
            Avalonia.Controls.Canvas.SetTop(previewImage, iy - margin * ih)
            previewImage.Width = iw * (1 + 2 * margin)
            previewImage.Height = ih * (1 + 2 * margin)
        End Sub

        ''' <summary>Legt das Verzerrungsviereck ueber das Bild. Die Ecken kommen in Anzeige-Prozent
        ''' und beziehen sich auf denselben dargestellten Bildbereich wie alle anderen Overlays -
        ''' damit sitzen sie bei jedem Zoom- und Panstand richtig. Anfasser duerfen dabei AUSSERHALB
        ''' des Bildes liegen: eine ueber die Kante gezogene Ecke ist genau der Sinn der Sache. Das
        ''' Steuerelement bekommt deshalb Platz ueber den Bildrand hinaus.</summary>
        Private Sub PositionPerspectiveOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of PerspectiveOverlayControl)("PerspectiveOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            ' Ist ein Objekt markiert, gehoeren die Ecken IHM: dann liegen sie auf dem
            ' Objektrechteck, nicht auf dem Bild.
            If vm IsNot Nothing AndAlso vm.ShowsObjectCorners AndAlso iw > 0 AndAlso ih > 0 Then
                Dim ov = vm.ObjectCornerValues
                If ov IsNot Nothing AndAlso ov.Length = 8 Then
                    ' Genau wie beim Bild-Perspektivwerkzeug Platz ringsum lassen: ein
                    ' Objekt-Anfasser darf über den Bildrand hinausgezogen werden und muss dort
                    ' sichtbar sowie hit-testbar bleiben.
                    Const objectBorder As Double = 400.0
                    Dim ow(7) As Double
                    For i = 0 To 3
                        ow(i * 2) = ov(i * 2) / 100.0 * iw + objectBorder
                        ow(i * 2 + 1) = ov(i * 2 + 1) / 100.0 * ih + objectBorder
                    Next
                    overlay.CornerValues = ow
                    Avalonia.Controls.Canvas.SetLeft(overlay, ix - objectBorder)
                    Avalonia.Controls.Canvas.SetTop(overlay, iy - objectBorder)
                    overlay.Width = iw + objectBorder * 2
                    overlay.Height = ih + objectBorder * 2
                    overlay.IsVisible = True
                    overlay.InvalidateVisual()
                    Return
                End If
            End If
            ' Liegen die Perspektivlinien ueber dem Bild, verschwinden die Eckanfasser: zwei
            ' Werkzeuge an denselben Stellen hiessen, dass ein Druck je nach Pixel das eine oder
            ' das andere meint.
            If vm Is Nothing OrElse Not ShowsPerspective(vm) OrElse vm.IsPerspectiveGuideActive OrElse
               iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.CornerValues = Nothing
                Return
            End If
            Dim e = vm.PerspectiveCornerValues
            If e Is Nothing OrElse e.Length < 8 Then
                overlay.IsVisible = False
                Return
            End If
            ' Rand ringsum, damit eine nach aussen gezogene Ecke nicht abgeschnitten wird.
            Const border As Double = 400.0
            Dim values(7) As Double
            For i = 0 To 3
                values(i * 2) = e(i * 2) / 100.0 * iw + border
                values(i * 2 + 1) = e(i * 2 + 1) / 100.0 * ih + border
            Next
            overlay.CornerValues = values
            Avalonia.Controls.Canvas.SetLeft(overlay, ix - border)
            Avalonia.Controls.Canvas.SetTop(overlay, iy - border)
            overlay.Width = iw + border * 2
            overlay.Height = ih + border * 2
            overlay.IsVisible = True
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Legt die Perspektivlinien ueber das Bild. Wie bei den Ecken bekommt das
        ''' Steuerelement Platz ueber den Bildrand hinaus: nach dem Entzerren kann ein Endpunkt
        ''' draussen liegen und muss dort sichtbar und greifbar bleiben.</summary>
        Private Sub PositionPerspectiveGuideOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of PerspectiveGuideOverlayControl)("PerspectiveGuideOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse Not ShowsPerspective(vm) OrElse Not vm.IsPerspectiveGuideActive OrElse
               iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.GuideValues = Nothing
                Return
            End If
            Dim g = vm.PerspectiveGuideValues
            If g Is Nothing OrElse g.Length < 2 Then
                overlay.IsVisible = False
                Return
            End If
            Const border As Double = 400.0
            Dim values(g.Length - 1) As Double
            values(0) = g(0) : values(1) = g(1)
            Dim count = CInt(g(0))
            For i = 0 To count - 1
                Dim b = 2 + i * 5
                values(b) = g(b) / 100.0 * iw + border
                values(b + 1) = g(b + 1) / 100.0 * ih + border
                values(b + 2) = g(b + 2) / 100.0 * iw + border
                values(b + 3) = g(b + 3) / 100.0 * ih + border
                values(b + 4) = g(b + 4)
            Next
            overlay.GuideValues = values
            Avalonia.Controls.Canvas.SetLeft(overlay, ix - border)
            Avalonia.Controls.Canvas.SetTop(overlay, iy - border)
            overlay.Width = iw + border * 2
            overlay.Height = ih + border * 2
            overlay.IsVisible = True
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Legt das Stuetzpunktraster der Gitterverzerrung ueber das Bild. Wie beim
        ''' Verlaufs-Overlay kommen die Punkte in Prozent und werden hier auf den dargestellten
        ''' Bildbereich gerechnet - damit sitzen sie bei jedem Zoom- und Panstand richtig.</summary>
        Private Sub PositionGridWarpOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of GridWarpOverlayControl)("GridWarpOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse Not ShowsGrid(vm) OrElse iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.GridValues = Nothing
                Return
            End If
            Dim g = vm.WarpGridValues
            If g Is Nothing OrElse g.Length < 4 Then
                overlay.IsVisible = False
                Return
            End If
            ' Knoten folgen bei einer gedrehten bzw. verzerrten Ebene dem Bildraum und können
            ' außerhalb des sichtbaren Bildrechtecks landen. Der Overlay-Rand darf sie nicht
            ' abschneiden; die Koordinaten bleiben dabei weiterhin auf den Bildursprung bezogen.
            Const border As Double = 400.0
            Dim values(g.Length - 1) As Double
            values(0) = g(0) : values(1) = g(1)
            For i = 2 To g.Length - 2 Step 2
                values(i) = g(i) / 100.0 * iw + border
                values(i + 1) = g(i + 1) / 100.0 * ih + border
            Next
            overlay.GridValues = values
            Avalonia.Controls.Canvas.SetLeft(overlay, ix - border)
            Avalonia.Controls.Canvas.SetTop(overlay, iy - border)
            overlay.Width = iw + border * 2
            overlay.Height = ih + border * 2
            overlay.IsVisible = True
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Legt die Linien der Linienverzerrung ueber das Bild. Die Griffe duerfen dabei
        ''' AUSSERHALB des Bildes liegen - eine ueber die Kante gezogene Linie ist erlaubt -, deshalb
        ''' bekommt das Steuerelement dieselbe Flaeche wie das Bild und zeichnet ungeklemmt.</summary>
        Private Sub PositionLineWarpOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of LineWarpOverlayControl)("LineWarpOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse Not ShowsLines(vm) OrElse iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.LineValues = Nothing
                Return
            End If
            Dim g = vm.LineValues
            If g Is Nothing OrElse g.Length < 1 Then
                overlay.IsVisible = False
                Return
            End If
            Const border As Double = 400.0
            Dim values(g.Length - 1) As Double
            values(0) = g(0)
            For i = 1 To g.Length - 2 Step 2
                values(i) = g(i) / 100.0 * iw + border
                values(i + 1) = g(i + 1) / 100.0 * ih + border
            Next
            overlay.LineValues = values
            Avalonia.Controls.Canvas.SetLeft(overlay, ix - border)
            Avalonia.Controls.Canvas.SetTop(overlay, iy - border)
            overlay.Width = iw + border * 2
            overlay.Height = ih + border * 2
            overlay.IsVisible = True
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Legt das Viereck des Verformen-Werkzeugs ueber das Bild. Wie bei der Perspektive
        ''' duerfen seine Anfasser AUSSERHALB des Bildes liegen - ein ueber die Kante gebogener Rand
        ''' ist genau der Sinn der Sache -, deshalb bekommt das Steuerelement Platz ueber den
        ''' Bildrand hinaus.</summary>
        Private Sub PositionEnvelopeWarpOverlay(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of EnvelopeWarpOverlayControl)("EnvelopeWarpOverlay")
            If overlay Is Nothing Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse Not ShowsEnvelope(vm) OrElse iw <= 0 OrElse ih <= 0 Then
                overlay.IsVisible = False
                overlay.PointValues = Nothing
                overlay.MeshValues = Nothing
                Return
            End If
            Dim e = vm.EnvelopeValues
            If e Is Nothing OrElse e.Length < 24 Then
                overlay.IsVisible = False
                Return
            End If
            ' Rand ringsum, damit ein nach aussen gezogener Anfasser nicht abgeschnitten wird -
            ' dieselbe Zugabe wie beim Perspektivviereck.
            Const border As Double = 400.0
            Dim values(e.Length - 1) As Double
            For i = 0 To e.Length - 2 Step 2
                values(i) = e(i) / 100.0 * iw + border
                values(i + 1) = e(i + 1) / 100.0 * ih + border
            Next
            overlay.PointValues = values
            Dim m = vm.EnvelopeMeshValues
            If m IsNot Nothing AndAlso m.Length >= 4 Then
                Dim mesh(m.Length - 1) As Double
                mesh(0) = m(0) : mesh(1) = m(1)
                For i = 2 To m.Length - 2 Step 2
                    mesh(i) = m(i) / 100.0 * iw + border
                    mesh(i + 1) = m(i + 1) / 100.0 * ih + border
                Next
                overlay.MeshValues = mesh
            Else
                overlay.MeshValues = Nothing
            End If
            Avalonia.Controls.Canvas.SetLeft(overlay, ix - border)
            Avalonia.Controls.Canvas.SetTop(overlay, iy - border)
            overlay.Width = iw + border * 2
            overlay.Height = ih + border * 2
            overlay.IsVisible = True
            overlay.InvalidateVisual()
        End Sub

        ''' <summary>Bleibt das Maskenbild wegen STRG+H weg? Nicht im Graustufenblick: das Bild ist
        ''' dort die gewaehlte Ansicht der Maske selbst und kein Schleier ueber dem Foto.</summary>
        Private Shared Function HidesMaskOverlay(vm As EditorViewModel) As Boolean
            Return vm IsNot Nothing AndAlso vm.IsSelectionOverlayHidden AndAlso Not vm.IsMaskGrayscaleView
        End Function

        Private Sub UpdateSelectionOverlayVisibility()
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionOverlay")
            Dim maskOverlay = Me.FindControl(Of Image)("SelectionMaskOverlay")
            Dim dragOverlay = Me.FindControl(Of SelectionOverlayControl)("SelectionDragOverlay")
            Dim vm = TryCast(DataContext, EditorViewModel)
            ' DIESELBE Trennung wie in PositionSelectionOverlayFromViewModel, und aus demselben
            ' Grund: die ART entscheidet ueber die Laufameisen, das Vorhandensein des roten Bildes
            ' nur ueber das Rot. Hier stand nur die zweite Haelfte, und der Weg laeuft bei JEDEM
            ' Werkzeugwechsel - also genau dann, wenn "Ebenenmaske bearbeiten" ins Masken-Werkzeug
            ' springt. Er schaltete dort das rote Bild aus und die Ameisen ein, und ob es wieder
            ' auftauchte, hing daran, ob gleich danach noch ein Layout-Durchlauf kam.
            Dim isMask = vm IsNot Nothing AndAlso EditorViewModel.IsSelectionScopeTool(vm.CurrentTool) AndAlso
                         (vm.ActiveSelectionIsMask OrElse vm.HasSelectedGradientMask OrElse vm.IsMaskGrayscaleView)
            Dim showSelection = vm IsNot Nothing AndAlso EditorViewModel.IsSelectionScopeTool(vm.CurrentTool) AndAlso
                                (vm.HasActiveSelection OrElse vm.HasSelectedGradientMask)
            ' STRG+H nimmt nur die Sichtbarkeit weg und laesst die Zweige sonst, wie sie sind: ein
            ' Gang ueber HideCurrentSelectionOverlay loeschte die Punkte, und beim Einblenden stuenden
            ' die Ameisen bis zum naechsten Layout-Durchlauf als leeres Rechteck da.
            If isMask Then
                If overlay IsNot Nothing Then overlay.IsVisible = False
                If maskOverlay IsNot Nothing Then maskOverlay.IsVisible = vm.SelectionMaskPreviewImage IsNot Nothing AndAlso
                                                                         Not HidesMaskOverlay(vm)
            ElseIf showSelection Then
                If maskOverlay IsNot Nothing Then maskOverlay.IsVisible = False
                If overlay IsNot Nothing Then overlay.IsVisible = Not vm.IsSelectionOverlayHidden AndAlso
                                                                 Not vm.IsLiftedSelectionTransforming
            Else
                HideCurrentSelectionOverlay()
            End If
            ' Der PINSEL muss hier mit stehen: sein Strich fuehrt dasselbe Zieh-Overlay wie Rechteck
            ' und Lasso, und dieser Weg laeuft auch waehrend eines Zuges (jedes Abwaehlen, jeder
            ' Wechsel der Ansicht ruft ihn). Ohne ihn knipste er die laufende Vorschau aus, und ob
            ' sie wiederkam, hing daran, ob gleich danach noch eine Mausbewegung kam.
            If dragOverlay IsNot Nothing AndAlso Not _isSelectionDragging AndAlso Not _isLassoDrawing AndAlso
               Not _isMaskBrushDrawing Then dragOverlay.IsVisible = False
            UpdateSliderLayout()
        End Sub

        Private Sub HideCurrentSelectionOverlay()
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionOverlay")
            Dim maskOverlay = Me.FindControl(Of Image)("SelectionMaskOverlay")
            Dim gradientOverlay = Me.FindControl(Of GradientMaskOverlayControl)("GradientMaskOverlay")
            If gradientOverlay IsNot Nothing Then gradientOverlay.IsVisible = False
            If maskOverlay IsNot Nothing Then
                maskOverlay.IsVisible = False
            End If
            If overlay Is Nothing Then Return
            overlay.IsVisible = False
            overlay.Points = Nothing
            overlay.EdgePoints = Nothing
            overlay.CombineMode = "New"
            overlay.Width = 0
            overlay.Height = 0
        End Sub

        ''' <summary>Trennt einen einzelnen Klick von einer beabsichtigten neuen Auswahlgeste.
        ''' Kleine Pointer-Unruhe bis vier Bildschirmpixel zählt weiterhin als Klick.</summary>
        Private Sub TrackSelectionGestureMovement(point As Avalonia.Point)
            If _selectionGestureMoved Then Return
            Dim dx = point.X - _selectionGestureStart.X
            Dim dy = point.Y - _selectionGestureStart.Y
            If dx * dx + dy * dy >= 16.0 Then _selectionGestureMoved = True
        End Sub

        ''' <summary>Bricht ein laufendes Aufziehen/Lasso/Verschieben ab, ohne es zu übernehmen: die
        ''' Kandidatenform wird verworfen und die bestehende Auswahl steht wieder da, wie sie war. Ein
        ''' Verschieben ist zu diesem Zeitpunkt schon im ViewModel angekommen - dafür ist Rückgängig da.</summary>
        Private Sub CancelSelectionDrag()
            If _isSelectionMoveDragging Then
                If _selectionMoveCarriesContent Then
                    If _selectionContentMoveOwned Then TryCast(DataContext, EditorViewModel)?.CancelSelectionContentMove()
                Else
                    TryCast(DataContext, EditorViewModel)?.CancelSelectionMoveTransaction()
                End If
            End If
            _isSelectionDragging = False
            _isSubjectDragging = False
            _isLassoDrawing = False
            _isSelectionMoveDragging = False
            _selectionMoveCarriesContent = False
            _selectionContentMoveOwned = False
            _selectionDragReplacesExisting = False
            _selectionClickOutsideActiveSelection = False
            _selectionGestureMoved = False
            _lassoPoints.Clear()
            HideSelectionDragOverlay()
            UpdateSelectionOverlayVisibility()
        End Sub

        ''' <summary>Druck in der Objektauswahl: merkt die Stelle, ohne schon etwas auszuwaehlen. Ob
        ''' daraus ein Klick oder ein Rahmen wird, entscheidet <see cref="CommitSubjectDrag"/>. ALT
        ''' zaehlt beim Druck.</summary>
        Private Sub BeginSubjectDrag(e As PointerPressedEventArgs, canvas As Canvas, imageRect As Avalonia.Rect, isMask As Boolean)
            Dim rawPos = e.GetPosition(canvas)
            StartSubjectDrag(rawPos, imageRect, Not e.KeyModifiers.HasFlag(KeyModifiers.Alt), isMask)
            e.Pointer.Capture(canvas)
        End Sub

        Private Sub StartSubjectDrag(rawPos As Avalonia.Point, imageRect As Avalonia.Rect, adds As Boolean, isMask As Boolean)
            Dim pos = ClampPointToRect(rawPos, imageRect)
            _subjectDragStartPercent = PointToImagePercent(pos, imageRect)
            _subjectDragAdds = adds
            _subjectDragIsMask = isMask
            _subjectDragStartedOutside = Not imageRect.Contains(rawPos)
            _selectionStart = pos
            _selectionEnd = pos
            _selectionGestureStart = rawPos
            _selectionGestureMoved = False
            _selectionClickOutsideActiveSelection = False
            _selectionDragReplacesExisting = False
            _isSubjectDragging = True
            _isSelectionDragging = True
        End Sub

        Private Shared Function PointToImagePercent(pos As Avalonia.Point, imageRect As Avalonia.Rect) As Avalonia.Point
            Return New Avalonia.Point((pos.X - imageRect.Left) / imageRect.Width * 100.0,
                                      (pos.Y - imageRect.Top) / imageRect.Height * 100.0)
        End Function

        ''' <summary>Fuehrt den Rahmen der Objektauswahl nach. Er endet am Bildrand; sichtbar wird er
        ''' erst ab der Gestenschwelle, ein Klick laesst nichts aufblitzen.</summary>
        Private Sub UpdateSubjectDrag(rawPos As Avalonia.Point, imageRect As Avalonia.Rect)
            _selectionStart = New Avalonia.Point(imageRect.Left + imageRect.Width * _subjectDragStartPercent.X / 100.0,
                                                 imageRect.Top + imageRect.Height * _subjectDragStartPercent.Y / 100.0)
            _selectionEnd = ClampPointToRect(rawPos, imageRect)
            TrackSelectionGestureMovement(rawPos)
            If _selectionGestureMoved Then UpdateSelectionOverlayFromDrag()
        End Sub

        ''' <summary>Loslassen in der Objektauswahl: ohne Weg der Klick auf die Druckstelle, mit Weg der
        ''' Rahmen. Hat sich Werkzeug oder Modus unterdessen geaendert, geschieht nichts.</summary>
        Private Sub CommitSubjectDrag(e As PointerEventArgs)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            HideSelectionDragOverlay()
            If canvas Is Nothing OrElse vm Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            FinishSubjectDrag(vm, e.GetPosition(canvas), imageRect)
        End Sub

        Private Sub FinishSubjectDrag(vm As EditorViewModel, rawPos As Avalonia.Point, imageRect As Avalonia.Rect)
            Dim stillActive = If(_subjectDragIsMask,
                                 vm.CurrentTool = EditorTool.Mask AndAlso vm.IsMaskObjectMode,
                                 vm.CurrentTool = EditorTool.Selection AndAlso vm.IsSubjectSelectionMode)
            If Not stillActive Then Return
            TrackSelectionGestureMovement(rawPos)
            Dim startPercent = _subjectDragStartPercent
            If Not _selectionGestureMoved Then
                ' Ein Klick NEBEN das Bild hebt im Masken-Werkzeug die Markierung auf (siehe
                ' _maskOutsideClickStart) und waehlt nicht zugleich das Objekt am Bildrand.
                If _subjectDragIsMask AndAlso _subjectDragStartedOutside Then Return
                Dim clickRun = vm.SetSelectionSubjectMask(startPercent.X, startPercent.Y, _subjectDragAdds, _subjectDragIsMask)
                Return
            End If
            Dim endPercent = PointToImagePercent(ClampPointToRect(rawPos, imageRect), imageRect)
            ' Ganz neben dem Bild gezogen: der auf das Bild begrenzte Rahmen hat keine Flaeche.
            If startPercent.X = endPercent.X OrElse startPercent.Y = endPercent.Y Then Return
            Dim boxRun = vm.SetSelectionSubjectBox(startPercent.X, startPercent.Y, endPercent.X, endPercent.Y,
                                                   _subjectDragAdds, _subjectDragIsMask)
        End Sub

        Private Sub CommitSelectionDrag()
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then
                HideSelectionDragOverlay()
                Return
            End If
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then
                HideSelectionDragOverlay()
                Return
            End If
            Dim leftPx = Math.Min(_selectionStart.X, _selectionEnd.X)
            Dim topPx = Math.Min(_selectionStart.Y, _selectionEnd.Y)
            Dim rightPx = Math.Max(_selectionStart.X, _selectionEnd.X)
            Dim bottomPx = Math.Max(_selectionStart.Y, _selectionEnd.Y)
            ' Klick oder Zug entscheidet allein die Gestenschwelle (TrackSelectionGestureMovement),
            ' nicht die Groesse des Rahmens. Hier stand eine Mindestkante von acht Anzeigepunkten:
            ' bei 50 Prozent Zoom waren das 16 Bildpunkte, und kleinere Auswahlen verschwanden
            ' beim Loslassen. Untergrenze ist jetzt ein Bildpunkt je Seite, auch fuer einen Zug
            ' genau senkrecht oder waagerecht (1xN) und fuer einen Zug unter einem Bildpunkt bei
            ' kleinem Zoom.
            If Not _selectionGestureMoved Then
                HideSelectionDragOverlay()
                Return
            End If
            Dim imageSize = GetEffectiveDisplaySize(vm)
            If imageSize.Width <= 0 OrElse imageSize.Height <= 0 Then
                HideSelectionDragOverlay()
                Return
            End If

            Dim xPercent = (leftPx - rect.Left) / rect.Width * 100.0
            Dim yPercent = (topPx - rect.Top) / rect.Height * 100.0
            Dim widthPercent = Math.Max((rightPx - leftPx) / rect.Width * 100.0, 100.0 / imageSize.Width)
            Dim heightPercent = Math.Max((bottomPx - topPx) / rect.Height * 100.0, 100.0 / imageSize.Height)
            If vm.SelectionMode = "Ellipse" Then
                vm.SetSelectionEllipse(xPercent, yPercent, widthPercent, heightPercent)
            Else
                vm.SetSelectionRect(xPercent, yPercent, widthPercent, heightPercent)
            End If
            _selectionDragReplacesExisting = False
            HideSelectionDragOverlay()
        End Sub

        ' Zeigt während des Lasso-Zeichnens den tatsächlichen Freihand-Pfad statt nur dessen Bounding-Box.
        Private Sub UpdateLassoOverlayFromPoints()
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionDragOverlay")
            If overlay Is Nothing OrElse _lassoPoints.Count = 0 Then Return
            Dim minX = Double.MaxValue, minY = Double.MaxValue, maxX = Double.MinValue, maxY = Double.MinValue
            For Each p In _lassoPoints
                minX = Math.Min(minX, p.X) : minY = Math.Min(minY, p.Y)
                maxX = Math.Max(maxX, p.X) : maxY = Math.Max(maxY, p.Y)
            Next
            overlay.ShapeMode = "Lasso"
            overlay.CombineMode = If(TryCast(DataContext, EditorViewModel)?.SelectionCombineMode, "New")
            overlay.EdgePoints = Nothing
            overlay.Points = _lassoPoints.Select(Function(p) New Avalonia.Point(p.X - minX, p.Y - minY)).ToList()
            overlay.IsVisible = True
            Avalonia.Controls.Canvas.SetLeft(overlay, minX)
            Avalonia.Controls.Canvas.SetTop(overlay, minY)
            overlay.Width = Math.Max(1, maxX - minX)
            overlay.Height = Math.Max(1, maxY - minY)
        End Sub

        Private Sub HideSelectionDragOverlay()
            Dim overlay = Me.FindControl(Of SelectionOverlayControl)("SelectionDragOverlay")
            If overlay Is Nothing Then Return
            overlay.IsVisible = False
            overlay.Points = Nothing
            overlay.EdgePoints = Nothing
            overlay.CombineMode = "New"
        End Sub

        Private Shared Function BuildOverlayPoints(vm As EditorViewModel,
                                                   imageLeft As Double,
                                                   imageTop As Double,
                                                   imageWidth As Double,
                                                   imageHeight As Double,
                                                   overlayLeft As Double,
                                                   overlayTop As Double) As IList(Of Avalonia.Point)
            Dim xs = vm.SelectionShapePointsX
            Dim ys = vm.SelectionShapePointsY
            If xs Is Nothing OrElse ys Is Nothing OrElse xs.Length < 3 OrElse xs.Length <> ys.Length Then Return Nothing

            Dim result As New List(Of Avalonia.Point)(xs.Length)
            For i = 0 To xs.Length - 1
                result.Add(New Avalonia.Point(
                    imageLeft + imageWidth * xs(i) / 100.0 - overlayLeft,
                    imageTop + imageHeight * ys(i) / 100.0 - overlayTop))
            Next
            Return result
        End Function

        Private Shared Function BuildOverlayMaskEdgePoints(vm As EditorViewModel,
                                                           overlayWidth As Double,
                                                           overlayHeight As Double) As IList(Of Avalonia.Point)
            Dim xs = vm.SelectionMaskEdgePointsX
            Dim ys = vm.SelectionMaskEdgePointsY
            If xs Is Nothing OrElse ys Is Nothing OrElse xs.Length = 0 OrElse xs.Length <> ys.Length Then Return Nothing

            Dim result As New List(Of Avalonia.Point)(xs.Length)
            For i = 0 To xs.Length - 1
                result.Add(New Avalonia.Point(overlayWidth * xs(i) / 100.0,
                                              overlayHeight * ys(i) / 100.0))
            Next
            Return result
        End Function

        Private Shared Function IsPointInsideSelection(point As Avalonia.Point, imageRect As Avalonia.Rect, vm As EditorViewModel) As Boolean
            Dim left = imageRect.Left + imageRect.Width * vm.SelectionXPercent / 100.0
            Dim top = imageRect.Top + imageRect.Height * vm.SelectionYPercent / 100.0
            Dim width = imageRect.Width * vm.SelectionWidthPercent / 100.0
            Dim height = imageRect.Height * vm.SelectionHeightPercent / 100.0
            If width <= 0 OrElse height <= 0 Then Return False
            Dim bounds = New Avalonia.Rect(left, top, width, height)
            If Not bounds.Contains(point) Then Return False

            If vm.HasSelectionMask Then
                Dim xPercent = (point.X - imageRect.Left) / imageRect.Width * 100.0
                Dim yPercent = (point.Y - imageRect.Top) / imageRect.Height * 100.0
                Return vm.IsPointInsideSelectionPercent(xPercent, yPercent)
            End If

            Select Case vm.SelectionShapeMode
                Case "Ellipse"
                    Dim cx = left + width / 2.0
                    Dim cy = top + height / 2.0
                    Dim rx = width / 2.0
                    Dim ry = height / 2.0
                    If rx <= 0 OrElse ry <= 0 Then Return False
                    Dim nx = (point.X - cx) / rx
                    Dim ny = (point.Y - cy) / ry
                    Return nx * nx + ny * ny <= 1.0
                Case "Lasso", "MagicWand"
                    Dim xs = vm.SelectionShapePointsX
                    Dim ys = vm.SelectionShapePointsY
                    If xs Is Nothing OrElse ys Is Nothing OrElse xs.Length < 3 OrElse xs.Length <> ys.Length Then Return False
                    Dim polygon As New List(Of Avalonia.Point)(xs.Length)
                    For i = 0 To xs.Length - 1
                        polygon.Add(New Avalonia.Point(imageRect.Left + imageRect.Width * xs(i) / 100.0,
                                                       imageRect.Top + imageRect.Height * ys(i) / 100.0))
                    Next
                    Return IsPointInPolygon(point, polygon)
                Case Else
                    Return True
            End Select
        End Function

        Private Shared Function IsPointInPolygon(point As Avalonia.Point, polygon As IList(Of Avalonia.Point)) As Boolean
            Dim inside = False
            Dim j = polygon.Count - 1
            For i = 0 To polygon.Count - 1
                Dim pi = polygon(i)
                Dim pj = polygon(j)
                If ((pi.Y > point.Y) <> (pj.Y > point.Y)) AndAlso
                   (point.X < (pj.X - pi.X) * (point.Y - pi.Y) / Math.Max(0.000001, pj.Y - pi.Y) + pi.X) Then
                    inside = Not inside
                End If
                j = i
            Next
            Return inside
        End Function

        Private Sub CommitLassoSelection()
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing OrElse _lassoPoints.Count < 3 Then
                HideSelectionDragOverlay()
                Return
            End If
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then
                HideSelectionDragOverlay()
                Return
            End If
            Dim xs(_lassoPoints.Count - 1) As Double
            Dim ys(_lassoPoints.Count - 1) As Double
            For i = 0 To _lassoPoints.Count - 1
                xs(i) = (_lassoPoints(i).X - rect.Left) / rect.Width * 100.0
                ys(i) = (_lassoPoints(i).Y - rect.Top) / rect.Height * 100.0
            Next
            vm.SetSelectionLasso(xs, ys)
            _selectionDragReplacesExisting = False
            HideSelectionDragOverlay()
        End Sub

        Private Sub UpdateCropOverlayFromDrag()
            Dim overlay = Me.FindControl(Of CropFrame)("CropOverlay")
            If overlay Is Nothing Then Return
            Dim left = Math.Min(_cropStart.X, _cropEnd.X)
            Dim top = Math.Min(_cropStart.Y, _cropEnd.Y)
            Dim width = Math.Abs(_cropEnd.X - _cropStart.X)
            Dim height = Math.Abs(_cropEnd.Y - _cropStart.Y)
            overlay.IsVisible = True
            Avalonia.Controls.Canvas.SetLeft(overlay, left)
            Avalonia.Controls.Canvas.SetTop(overlay, top)
            overlay.Width = Math.Max(1, width)
            overlay.Height = Math.Max(1, height)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas IsNot Nothing AndAlso vm IsNot Nothing Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                Dim cropRect = New Avalonia.Rect(left, top, width, height)
                UpdateCropDiscardShade(imageRect, cropRect, vm)
                UpdateCropSizeBadge(cropRect, imageRect, vm)
            End If
        End Sub

        Private Sub PositionCropOverlayFromViewModel(ix As Double, iy As Double, iw As Double, ih As Double)
            Dim overlay = Me.FindControl(Of CropFrame)("CropOverlay")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If overlay Is Nothing OrElse vm Is Nothing OrElse vm.CurrentTool <> EditorTool.Transform Then Return
            ' Der Rahmen liegt in Prozent des ANGEZEIGTEN Bildes - genau so wird er auch gehalten.
            Dim margins = vm.GetPendingCropDisplayMargins()
            Dim left = ix + iw * margins.Left / 100.0
            Dim top = iy + ih * margins.Top / 100.0
            Dim right = ix + iw * (1.0 - margins.Right / 100.0)
            Dim bottom = iy + ih * (1.0 - margins.Bottom / 100.0)
            overlay.IsVisible = True
            Avalonia.Controls.Canvas.SetLeft(overlay, left)
            Avalonia.Controls.Canvas.SetTop(overlay, top)
            overlay.Width = Math.Max(1, right - left)
            overlay.Height = Math.Max(1, bottom - top)
            Dim imageRect = New Avalonia.Rect(ix, iy, iw, ih)
            Dim cropRect = New Avalonia.Rect(left, top, right - left, bottom - top)
            UpdateCropDiscardShade(imageRect, cropRect, vm)
            UpdateCropSizeBadge(cropRect, imageRect, vm)
            UpdateAppliedCropOutline(imageRect, cropRect, vm)
        End Sub

        ''' <summary>Zeichnet die Kontur des BESTAETIGTEN Ausschnitts auf das Anzeigebild.
        '''
        ''' Im Werkzeug ist das ganze Bild zu sehen; sobald der Rahmen gezogen wird, waere sonst
        ''' nicht mehr zu erkennen, was das Bild gerade IST. Ein Viereck, kein Rechteck: steht der
        ''' Zuschnitt in der Kette vor einer Drehung, liegt er im Anzeigebild gekippt.
        '''
        ''' DECKT SIE SICH MIT DEM RAHMEN, bleibt sie weg - dann waere sie nur eine zweite Linie auf
        ''' derselben Kante, und das ist beim Betreten des Werkzeugs der Normalfall.</summary>
        Private Sub UpdateAppliedCropOutline(imageRect As Avalonia.Rect, cropRect As Avalonia.Rect, vm As EditorViewModel)
            Dim shape = Me.FindControl(Of Avalonia.Controls.Shapes.Polygon)("AppliedCropOutline")
            Dim shadow = Me.FindControl(Of Avalonia.Controls.Shapes.Polygon)("AppliedCropOutlineShadow")
            If shape Is Nothing Then Return

            Dim outline As Double() = Nothing
            If vm IsNot Nothing AndAlso vm.CurrentTool = EditorTool.Transform AndAlso
               imageRect.Width > 0 AndAlso imageRect.Height > 0 Then
                outline = vm.AppliedCropDisplayOutline()
            End If
            If outline Is Nothing OrElse outline.Length < 8 Then
                shape.IsVisible = False
                If shadow IsNot Nothing Then shadow.IsVisible = False
                Return
            End If

            Dim points As New List(Of Avalonia.Point)()
            Dim minX = Double.MaxValue, minY = Double.MaxValue
            Dim maxX = Double.MinValue, maxY = Double.MinValue
            For index = 0 To 3
                Dim px = imageRect.Left + imageRect.Width * outline(index * 2) / 100.0
                Dim py = imageRect.Top + imageRect.Height * outline(index * 2 + 1) / 100.0
                points.Add(New Avalonia.Point(px, py))
                minX = Math.Min(minX, px) : maxX = Math.Max(maxX, px)
                minY = Math.Min(minY, py) : maxY = Math.Max(maxY, py)
            Next

            ' Eine halbe Linienbreite Toleranz: darunter liegt sie ohnehin unter dem Rahmen.
            If Math.Abs(minX - cropRect.Left) < 1.0 AndAlso Math.Abs(minY - cropRect.Top) < 1.0 AndAlso
               Math.Abs(maxX - cropRect.Right) < 1.0 AndAlso Math.Abs(maxY - cropRect.Bottom) < 1.0 Then
                shape.IsVisible = False
                If shadow IsNot Nothing Then shadow.IsVisible = False
                Return
            End If

            shape.Points = points
            shape.IsVisible = True
            If shadow IsNot Nothing Then
                shadow.Points = New List(Of Avalonia.Point)(points)
                shadow.IsVisible = True
            End If
        End Sub

        ''' <summary>Legt eine deutliche, aber klickdurchlässige Abdunklung über die Bildteile, die
        ''' außerhalb des aktuellen Crop-Rahmens liegen und beim Anwenden verworfen werden.</summary>
        Private Sub UpdateCropDiscardShade(imageRect As Avalonia.Rect, cropRect As Avalonia.Rect, vm As EditorViewModel)
            Dim names = {"CropDiscardShadeTop", "CropDiscardShadeBottom", "CropDiscardShadeLeft", "CropDiscardShadeRight"}
            Dim shades = names.Select(Function(name) Me.FindControl(Of Border)(name)).ToArray()
            If vm Is Nothing OrElse vm.CurrentTool <> EditorTool.Transform OrElse
               imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then
                For Each shade In shades
                    If shade IsNot Nothing Then shade.IsVisible = False
                Next
                Return
            End If

            Dim rectangles = CropFrameDrag.ShadeRects(imageRect, cropRect)
            For index = 0 To shades.Length - 1
                Dim shade = shades(index)
                If shade Is Nothing Then Continue For
                Dim rectangle = rectangles(index)
                shade.IsVisible = rectangle.Width > 0.5 AndAlso rectangle.Height > 0.5
                Avalonia.Controls.Canvas.SetLeft(shade, rectangle.Left)
                Avalonia.Controls.Canvas.SetTop(shade, rectangle.Top)
                shade.Width = rectangle.Width
                shade.Height = rectangle.Height
            Next
        End Sub

        Private Sub UpdateCropSizeBadge(cropRect As Avalonia.Rect, imageRect As Avalonia.Rect, vm As EditorViewModel)
            Dim badge = Me.FindControl(Of CropFrame)("CropOverlay")
            If badge Is Nothing OrElse vm Is Nothing OrElse vm.CurrentImage Is Nothing Then Return
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then
                badge.BadgeText = ""
                Return
            End If

            ' Bezugsgröße ist das angezeigte, also bereits beschnittene Bild - nicht das Original,
            ' sonst zeigte die Plakette nach einem Beschnitt zu große Maße an. Entlang der ANZEIGE-
            ' Achsen (bei 90°/270° getauscht), weil das Rechteck am Bildschirm gemessen wird.
            Dim width = CInt(Math.Round(Math.Max(1, cropRect.Width / imageRect.Width * vm.EffectiveDisplayImageWidthPixels)))
            Dim height = CInt(Math.Round(Math.Max(1, cropRect.Height / imageRect.Height * vm.EffectiveDisplayImageHeightPixels)))
            badge.BadgeText = $"{width} × {height} px"
        End Sub

        Private Function GetCropOverlayRect() As Avalonia.Rect
            Dim overlay = Me.FindControl(Of CropFrame)("CropOverlay")
            If overlay Is Nothing OrElse Not overlay.IsVisible Then Return New Avalonia.Rect()
            Dim left = Avalonia.Controls.Canvas.GetLeft(overlay)
            Dim top = Avalonia.Controls.Canvas.GetTop(overlay)
            If Double.IsNaN(left) Then left = 0
            If Double.IsNaN(top) Then top = 0
            ' Ausserhalb eines Zuges liegt der Rahmen GENAU dort, wo das ViewModel ihn hat - dieselbe
            ' Rechnung wie PositionCropOverlayFromViewModel, aber ohne dessen Mindestgroesse von
            ' einem Anzeigepunkt fuers Zeichnen. Bounds taugte dafuer nicht: das Layout rundet Lage
            ' und Groesse auf ganze Geraetepunkte, bei einer Lage wie 80,9999 stand Bounds einen Punkt
            ' breiter da, und jeder Griff begann an einem groesseren Rahmen als dem gezeigten - bei
            ' einem Rahmen von einem Bildpunkt um ein Mehrfaches.
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If Not _isCropDragging AndAlso canvas IsNot Nothing AndAlso vm IsNot Nothing Then
                Dim imageRect = GetDisplayedImageRect(canvas, vm)
                If imageRect.Width > 0 AndAlso imageRect.Height > 0 Then
                    Dim margins = vm.GetPendingCropDisplayMargins()
                    Dim frameLeft = imageRect.Left + imageRect.Width * margins.Left / 100.0
                    Dim frameTop = imageRect.Top + imageRect.Height * margins.Top / 100.0
                    Dim frameRight = imageRect.Left + imageRect.Width * (1.0 - margins.Right / 100.0)
                    Dim frameBottom = imageRect.Top + imageRect.Height * (1.0 - margins.Bottom / 100.0)
                    Return New Avalonia.Rect(frameLeft, frameTop,
                                             Math.Max(0, frameRight - frameLeft), Math.Max(0, frameBottom - frameTop))
                End If
            End If
            Dim width = If(Double.IsNaN(overlay.Width), overlay.Bounds.Width, overlay.Width)
            Dim height = If(Double.IsNaN(overlay.Height), overlay.Bounds.Height, overlay.Height)
            Return New Avalonia.Rect(left, top, Math.Max(0, width), Math.Max(0, height))
        End Function

        Private Sub RectToCropPoints(rect As Avalonia.Rect, ByRef startPoint As Avalonia.Point, ByRef endPoint As Avalonia.Point)
            startPoint = New Avalonia.Point(rect.Left, rect.Top)
            endPoint = New Avalonia.Point(rect.Right, rect.Bottom)
        End Sub

        Private Function GetCropDragMode(point As Avalonia.Point) As CropDragMode
            Return CropFrameDrag.HitTest(GetCropOverlayRect(), point)
        End Function

        ''' <param name="lockedRatio">Das Verhaeltnis der gewaehlten Vorgabe im Panel
        ''' (EditorViewModel.CropAspectRatio), 0 fuer frei. Es gilt fuer JEDEN Zug, auch ohne Taste
        ''' und auch fuer einen neu aufgezogenen Rahmen.</param>
        Private Sub UpdateCropDrag(pointerPosition As Avalonia.Point, imageRect As Avalonia.Rect,
                                   Optional keepAspect As Boolean = False,
                                   Optional lockedRatio As Double = 0)
            If _cropDragMode = CropDragMode.NewSelection Then
                _cropEnd = ClampPointToRect(pointerPosition, imageRect)
                If lockedRatio > 0 Then
                    ' Der Startpunkt ist die feste Ecke; welche Ecke gezogen wird, sagt die Richtung.
                    Dim towardsRight = _cropEnd.X >= _cropStart.X
                    Dim towardsBottom = _cropEnd.Y >= _cropStart.Y
                    Dim mode = If(towardsBottom,
                                  If(towardsRight, CropDragMode.BottomRight, CropDragMode.BottomLeft),
                                  If(towardsRight, CropDragMode.TopRight, CropDragMode.TopLeft))
                    Dim newLeft = Math.Min(_cropStart.X, _cropEnd.X)
                    Dim newTop = Math.Min(_cropStart.Y, _cropEnd.Y)
                    Dim newRight = Math.Max(_cropStart.X, _cropEnd.X)
                    Dim newBottom = Math.Max(_cropStart.Y, _cropEnd.Y)
                    CropFrameDrag.KeepAspectRatio(mode, New Avalonia.Rect(_cropStart, _cropStart), imageRect, lockedRatio,
                                                  newLeft, newTop, newRight, newBottom)
                    _cropEnd = New Avalonia.Point(If(towardsRight, newRight, newLeft),
                                                  If(towardsBottom, newBottom, newTop))
                End If
                Return
            End If

            ' Kante, Ecke oder ganzer Rahmen samt gehaltenem Verhaeltnis: dieselbe Rechnung wie der
            ' Zuschnitt der Arbeitsflaeche zum Zusammenfuegen (Controls/CropFrameDrag). Ein Griff
            ' laesst mindestens einen Bildpunkt stehen, in Anzeigepunkten umgerechnet.
            Dim dragged = CropFrameDrag.DragRect(_cropDragMode, _cropDragInitialRect,
                                                 pointerPosition.X - _cropDragPointerStart.X,
                                                 pointerPosition.Y - _cropDragPointerStart.Y,
                                                 imageRect, OneImagePixelOnScreen(imageRect), keepAspect, lockedRatio)
            _cropStart = New Avalonia.Point(dragged.Left, dragged.Top)
            _cropEnd = New Avalonia.Point(dragged.Right, dragged.Bottom)
        End Sub

        Private Sub CommitCropDrag()
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            If Not PushCropDragToViewModel() AndAlso _cropDragPushedLive AndAlso _cropDragStartMargins.HasValue Then
                ' Zu klein geworden (etwa hin und wieder zurueck): der Zug gilt als nicht
                ' geschehen. Die Werte waren aber schon unterwegs ins Panel gegangen - zurueck auf
                ' den Stand vom Anfang, ungerundet, sonst galte ein unberuehrter Rahmen danach als
                ' veraendert.
                Dim m = _cropDragStartMargins.Value
                vm.RestorePendingCropDisplayMargins(m.Left, m.Top, m.Right, m.Bottom)
            End If
            _cropDragPushedLive = False
            _cropDragStartMargins = Nothing
        End Sub

        ''' <summary>Ein Bildpunkt des angezeigten Bildes in Anzeigepunkten, je Achse. Bezug ist
        ''' dieselbe Groesse wie bei der Plakette (EffectiveDisplayImage*Pixels). Die Untergrenze von
        ''' Zuschneiderahmen und Ebenenrahmen an den Griffen.</summary>
        Private Function OneImagePixelOnScreen(imageRect As Avalonia.Rect) As Avalonia.Size
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim pixelsX = If(vm Is Nothing, 0, vm.EffectiveDisplayImageWidthPixels)
            Dim pixelsY = If(vm Is Nothing, 0, vm.EffectiveDisplayImageHeightPixels)
            Return CropFrameDrag.OnePixelOnScreen(imageRect, pixelsX, pixelsY)
        End Function

        ''' <summary>Den gezogenen Rahmen ins ViewModel geben - bei jeder Bewegung, nicht erst beim
        ''' Loslassen. Sonst liefen Links, Oben, Breite und Hoehe im Panel dem Rahmen hinterher und
        ''' sprangen erst am Ende (Nutzerbefund). Den Rahmen selbst zeichnet waehrend des Zuges
        ''' weiter die Ansicht (UpdateSliderLayout laesst ihn dann in Ruhe).
        '''
        ''' False, wenn der Rahmen zu klein ist, um als Zug zu gelten; dann bleibt das ViewModel,
        ''' wie es ist.</summary>
        Private Function PushCropDragToViewModel() As Boolean
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return False
            Dim rect = GetDisplayedImageRect(canvas, vm)
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return False
            Dim leftPx = Math.Min(_cropStart.X, _cropEnd.X)
            Dim topPx = Math.Min(_cropStart.Y, _cropEnd.Y)
            Dim rightPx = Math.Max(_cropStart.X, _cropEnd.X)
            Dim bottomPx = Math.Max(_cropStart.Y, _cropEnd.Y)
            ' Ein NEU aufgezogener Rahmen gilt erst ab derselben Gestenschwelle wie bei der Auswahl
            ' (vier Anzeigepunkte Weg): ein Klick ohne Zug laesst den Rahmen, wie er war. Danach ist
            ' die Untergrenze ein Bildpunkt je Seite, nicht mehr acht Anzeigepunkte.
            If _cropDragMode = CropDragMode.NewSelection Then
                Dim moveX = _cropEnd.X - _cropStart.X
                Dim moveY = _cropEnd.Y - _cropStart.Y
                If moveX * moveX + moveY * moveY < 16.0 Then Return False
            End If
            Dim onePixel = OneImagePixelOnScreen(rect)
            If rightPx - leftPx < onePixel.Width Then
                rightPx = Math.Min(rect.Right, leftPx + onePixel.Width)
                leftPx = rightPx - onePixel.Width
            End If
            If bottomPx - topPx < onePixel.Height Then
                bottomPx = Math.Min(rect.Bottom, topPx + onePixel.Height)
                topPx = bottomPx - onePixel.Height
            End If

            Dim left = (leftPx - rect.Left) / rect.Width * 100.0
            Dim top = (topPx - rect.Top) / rect.Height * 100.0
            Dim right = (rect.Right - rightPx) / rect.Width * 100.0
            Dim bottom = (rect.Bottom - bottomPx) / rect.Height * 100.0
            ' Der Rahmen liegt im ANZEIGE-Raum (per Rezept gedreht/gespiegelt) - das VM übersetzt in
            ' den Source-Raum der Pipeline. Vorher gingen die Anzeige-Prozente ungemappt in die
            ' Source-Ränder, und auf gedrehten Bildern fiel die falsche Region.
            vm.SetCropPercentagesFromDisplay(left, top, right, bottom)
            _cropDragPushedLive = True
            Return True
        End Function


        ''' <summary>Neue Zeile NUR per Strg+Enter oder Umschalt+Enter (
        ''' Umschalt-Variante nachgereicht): der Renderer bricht
        ''' Text-Objekte nie automatisch um, ein unbedachtes Enter erzeugte sonst Zeilen, deren Box
        ''' beim Verschieben Geist-Fragmente hinterliess. Sitzt als TUNNEL direkt auf der TextBox -
        ''' er feuert damit vor deren eigener Enter-Behandlung, ein Bubble-Handler kam nie an.</summary>
        Private Sub OnTextOverlayEditorKeyDown(sender As Object, e As KeyEventArgs)
            If e.Key <> Key.Enter Then Return
            Dim box = TryCast(sender, TextBox)
            If box Is Nothing Then Return
            If e.KeyModifiers.HasFlag(KeyModifiers.Control) OrElse e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                Dim text = If(box.Text, "")
                Dim selStart = Math.Min(box.SelectionStart, box.SelectionEnd)
                Dim selEnd = Math.Max(box.SelectionStart, box.SelectionEnd)
                Dim caret = If(selEnd > selStart, selStart, Math.Max(0, Math.Min(box.CaretIndex, text.Length)))
                If selEnd > selStart Then text = text.Remove(selStart, selEnd - selStart)
                box.Text = text.Insert(caret, vbLf)
                box.SelectionStart = caret + 1
                box.SelectionEnd = caret + 1
                box.CaretIndex = caret + 1
            End If
            ' In BEIDEN Faellen erledigt: Enter allein darf keine Zeile einfuegen (AcceptsReturn
            ' ist nur fuer die mehrzeilige ANZEIGE an), Strg+Enter hat sie schon eingefuegt.
            e.Handled = True
        End Sub

        ''' <param name="caretIndex">Wohin die Schreibmarke soll; unter 0 ans Ende.</param>
        Private Sub FocusTextOverlayEditor(Optional caretIndex As Integer = -1)
            Dispatcher.UIThread.Post(Sub()
                                          Dim editor = Me.FindControl(Of TextBox)("TextOverlayEditor")
                                          If editor IsNot Nothing AndAlso editor.IsVisible Then
                                              editor.Focus()
                                              Dim length = If(editor.Text, "").Length
                                              Dim index = If(caretIndex < 0, length, Math.Min(caretIndex, length))
                                              editor.SelectionStart = index
                                              editor.SelectionEnd = index
                                              editor.CaretIndex = index
                                          End If
                                      End Sub, DispatcherPriority.Background)
        End Sub

        ''' <summary>Die Zeichenstelle unter dem Zeiger in der Textbox über dem Text, oder -1.
        '''
        ''' Die Textbox nimmt selbst keine Klicks an (IsHitTestVisible aus): sonst schluckte sie
        ''' jeden Druck, und der Text liesse sich nicht mehr verschieben. Gerechnet wird deshalb
        ''' hier, an den geformten Positionen des Bildrenderers, mit demselben Satz wie die
        ''' Schreibmarke (TextOverlayCaret). GetPosition beruecksichtigt die Drehung des Rahmens.</summary>
        Private Function TextOverlayCaretIndexAt(e As PointerEventArgs) As Integer
            Dim editor = Me.FindControl(Of TextBox)("TextOverlayEditor")
            Dim caret = Me.FindControl(Of TextOverlayCaret)("TextOverlayCaret")
            If editor Is Nothing OrElse Not editor.IsVisible OrElse caret Is Nothing Then Return -1
            Return caret.IndexAt(e.GetPosition(caret))
        End Function

        ''' <summary>Die Lage des Auswahlrahmens: NUR die Drehung.
        '''
        ''' DIE SPIEGELUNG GEHOERT AUSDRUECKLICH NICHT HINEIN, und das ist gemessen: der Rahmen ist
        ''' ein achsenparalleles Rechteck, eine Spiegelung um seine eigene Mitte laesst ihn also
        ''' unveraendert. Alles, was sie bewegt, sind seine GRIFFE - und da sitzt der Dreh-Anfasser
        ''' als einziger unsymmetrisch, oben ueber der Mitte. Ein gespiegelter Rahmen klappte ihn
        ''' nach unten, waehrend die Trefferpruefung (GetTextDragMode) ihn weiter oben suchte: er
        ''' war zu sehen und nicht zu fassen (Befund an einem Textobjekt mit eigener senkrechter
        ''' Spiegelung).
        '''
        ''' Wer das aendern will, muss GetTextDragMode mitaendern - und dabei bedenken, dass die
        ''' Groessengriffe NICHT mitgespiegelt werden duerfen: das Rechteck liegt im Anzeigeraum,
        ''' wer seine sichtbar obere Kante zieht, meint dort auch die obere.</summary>
        Private Shared Function BuildSelectionFrameTransform(rotationDegrees As Double) As Transform
            Return New RotateTransform(rotationDegrees)
        End Function

        ''' <summary>Wie weit die linke obere Ecke des Auswahlrahmens eines Textes von der des
        ''' gespeicherten Kastens entfernt liegt, beides ungedreht und in Bildschirmpunkten.
        '''
        ''' Der Rahmen fasst nur die Glyphen (ink, relativ zum Kasten), der Kasten traegt dazu Ober-
        ''' und Unterlaenge der Schrift. Gezeichnet wird der Text um die Mitte des KASTENS gedreht
        ''' (OverlaySceneRenderer), der Rahmen aber um seine eigene Mitte. Liegen die Glyphen nicht
        ''' mittig im Kasten, muss die Rahmenmitte deshalb mit um die Kastenmitte gedreht werden,
        ''' sonst stuende der gedrehte Rahmen neben dem gedrehten Text. Ungedreht ist das Ergebnis
        ''' einfach die Lage der Glyphen im Kasten.</summary>
        Friend Shared Function TextFrameOffset(boxWidth As Double, boxHeight As Double, ink As Avalonia.Rect,
                                                rotationDegrees As Double) As Avalonia.Point
            Dim fromBoxCenter = New Avalonia.Point(ink.X + ink.Width / 2.0 - boxWidth / 2.0,
                                                   ink.Y + ink.Height / 2.0 - boxHeight / 2.0)
            Dim rotated = RotatePoint(fromBoxCenter, New Avalonia.Point(0, 0), rotationDegrees)
            Return New Avalonia.Point(boxWidth / 2.0 + rotated.X - ink.Width / 2.0,
                                      boxHeight / 2.0 + rotated.Y - ink.Height / 2.0)
        End Function

        Friend Shared Function InkPercentToPixels(ink As Avalonia.Rect, imageWidth As Double, imageHeight As Double) As Avalonia.Rect
            Return New Avalonia.Rect(imageWidth * ink.X / 100.0, imageHeight * ink.Y / 100.0,
                                     imageWidth * ink.Width / 100.0, imageHeight * ink.Height / 100.0)
        End Function

        ''' <summary>Der Punkt, um den das markierte Objekt gedreht wird: die Mitte seines
        ''' gespeicherten Kastens, in Canvas-Punkten. Beim Text ist das NICHT die Mitte des
        ''' Auswahlrahmens (siehe TextFrameOffset).</summary>
        Private Function SelectedAnnotationPivot(vm As EditorViewModel, imageRect As Avalonia.Rect) As Avalonia.Point
            Dim box = vm.GetSelectedAnnotationDisplayRectPercent()
            Return New Avalonia.Point(imageRect.Left + imageRect.Width * (box.X + box.Width / 2.0) / 100.0,
                                      imageRect.Top + imageRect.Height * (box.Y + box.Height / 2.0) / 100.0)
        End Function

        Private Sub PositionTextOverlayFromViewModel(ix As Double, iy As Double, iw As Double, ih As Double, scale As Double)
            Dim overlay = Me.FindControl(Of Border)("TextOverlay")
            Dim editor = Me.FindControl(Of TextBox)("TextOverlayEditor")
            Dim frame = Me.FindControl(Of Rectangle)("TextOverlayFrame")
            Dim vm = TryCast(DataContext, EditorViewModel)
            ' Der Rahmen MUSS hier mit abgefangen werden, nicht nur in UpdateTextOverlayVisibility:
            ' diese Routine setzt IsVisible am Ende unbedingt auf True und haette die Abschaltung
            ' dort sonst gleich wieder aufgehoben. Sein Rechteck ist das ganze Bild, der Auswahl-
            ' rahmen laege also genau auf der Bildkante und saehe aus wie ein zweiter Rahmen.
            '
            ' DASSELBE GILT FUER PFADPUNKTE, und genau daran ist es aufgefallen (Nutzerbefund:
            ' "die gestrichelte Linie der Box verhindert, dass man die Anfasser anfassen
            ' kann", und zwar erst beim ERNEUTEN Markieren). UpdateTextOverlayVisibility blendete den
            ' Rahmen richtig aus, der naechste Layout-Durchlauf holte ihn zurueck - und der laeuft bei
            ' jeder Zeigerbewegung. Wer eine Abschaltung dort ergaenzt, muss sie IMMER auch hier
            ' ergaenzen; die beiden Bedingungen gehoeren zusammen.
            If overlay Is Nothing OrElse vm Is Nothing OrElse Not IsLayerPlacementTool(vm) OrElse
               Not vm.HasSelectedAnnotation OrElse vm.IsFrameAnnotationSelected OrElse
               vm.HidesSelectionFrameForPath Then
                If overlay IsNot Nothing Then overlay.IsVisible = False
                Return
            End If

            ' Bei einer Mehrfachauswahl umschliesst der Rahmen ALLE markierten Objekte.
            Dim rectPercent = If(vm.HasMultiAnnotationSelection,
                                 vm.GetSelectionBoxDisplayRectPercent(),
                                 vm.GetSelectedAnnotationDisplayRectPercent())
            ' Das gespeicherte Rechteck eines geraden Textes beginnt am Zeichnungsursprung. Zwischen
            ' ihm und den sichtbaren Glyphen liegen Oberlänge und Seitenvorbreite; der sichtbare
            ' Auswahlrahmen soll aber den Text selbst fassen, nicht diese Schriftmetrik-Luft.
            ' Beim Zurückschreiben eines Zuges wird der Glyphenrahmen in UpdateTextPixels wieder in
            ' den gespeicherten Zeichnungsursprung zurückgerechnet.
            Dim width = iw * rectPercent.Width / 100.0
            Dim height = ih * rectPercent.Height / 100.0
            Dim left = ix + iw * rectPercent.X / 100.0
            Dim top = iy + ih * rectPercent.Y / 100.0
            ' Der Kasten des Textes in Rahmenpunkten, wenn der Rahmen nur die Glyphen fasst: die
            ' Textbox gehoert auf den KASTEN, nicht auf den Rahmen (siehe unten).
            Dim editorBox As Avalonia.Rect? = Nothing
            If Not vm.HasMultiAnnotationSelection AndAlso IsSelectedAnnotationTextLayer(vm) Then
                Dim ink = vm.GetSelectedTextInkPercent()
                If ink.HasValue Then
                    Dim inkPixels = InkPercentToPixels(ink.Value, iw, ih)
                    Dim offset = TextFrameOffset(width, height, inkPixels, vm.AnnotationRotation)
                    editorBox = New Avalonia.Rect(-inkPixels.X, -inkPixels.Y, width, height)
                    left += offset.X
                    top += offset.Y
                    width = inkPixels.Width
                    height = inkPixels.Height
                End If
            End If

            Avalonia.Controls.Canvas.SetLeft(overlay, left)
            Avalonia.Controls.Canvas.SetTop(overlay, top)
            overlay.Width = width
            overlay.Height = height
            PlaceObjectFrameHandles(width, height)
            overlay.RenderTransformOrigin = New RelativePoint(0.5, 0.5, RelativeUnit.Relative)
            overlay.RenderTransform = BuildSelectionFrameTransform(If(vm.HasMultiAnnotationSelection, 0.0, vm.AnnotationRotation))
            overlay.IsVisible = True
            ' Der Selektionsrahmen folgt bewusst der Objekt-Konturfarbe (
            ' "so wie frueher darstellen", nicht Akzentfarbe). Genau deshalb braucht er einen
            ' Gegenstrich in den Luecken: ein schwarz konturiertes Objekt auf dunklem Bild war sonst
            ' gar nicht zu sehen (Nachtaufnahme).
            If frame IsNot Nothing Then
                Dim frameColor = ParseAvaloniaColor(vm.AnnotationStrokeColor, Colors.White)
                frame.Stroke = New SolidColorBrush(frameColor)
                Dim gegen = Me.FindControl(Of Rectangle)("TextOverlayFrameCounter")
                If gegen IsNot Nothing Then gegen.Stroke = New SolidColorBrush(ContrastPartner(frameColor))
            End If
            Dim selectedKind = If(vm.SelectedAnnotationKind, "")
            Dim isTextLayer = selectedKind.Equals("Text", StringComparison.OrdinalIgnoreCase) OrElse
                              (selectedKind.Equals("Watermark", StringComparison.OrdinalIgnoreCase) AndAlso vm.ShowTextContentControls)
            overlay.Cursor = If(isTextLayer, New Cursor(StandardCursorType.IBeam), New Cursor(StandardCursorType.SizeAll))

            If editor IsNot Nothing Then
                editor.IsVisible = (vm.CurrentTool = EditorTool.Text OrElse vm.CurrentTool = EditorTool.Insert) AndAlso
                                   vm.ShowTextContentControls AndAlso
                                   Not selectedKind.Equals("QR", StringComparison.OrdinalIgnoreCase)
                UpdateTextOverlayEditorLayout(editor, vm, iw, ih, scale, editorBox, width)
            End If
        End Sub

        ''' <summary>Textbox und Schreibmarke im Rahmen: Schrift, Lage gegen den Rahmen, Satz.
        '''
        ''' Eigene Routine, weil sie AUCH WAEHREND EINES GRIFFZUGS laufen muss. Dann fuehrt die
        ''' Ansicht den Rahmen, und PositionTextOverlayFromViewModel bleibt aus; die Schrift waechst
        ''' aber schon mit, und die Schreibmarke stand sonst bis zum Loslassen in alter Groesse an
        ''' alter Stelle.</summary>
        ''' <param name="editorBox">Der Textkasten gegen den Rahmen, wenn der Rahmen nur die Glyphen
        ''' fasst; sonst Nothing, und Kasten und Rahmen fallen zusammen.</param>
        ''' <param name="frameWidth">Breite des Rahmens, gilt nur ohne editorBox.</param>
        Private Sub UpdateTextOverlayEditorLayout(editor As TextBox, vm As EditorViewModel, iw As Double, ih As Double,
                                                  scale As Double, editorBox As Avalonia.Rect?, frameWidth As Double)
            If editor IsNot Nothing Then
                ' Die Schriftgröße ist in Basisbild-Pixeln gespeichert; das gebackene Bild skaliert sie
                ' uniform auf die Zielauflösung (ImageProcessor.ScaleAnnotationForSource). Die Live-Textbox
                ' muss exakt dieselbe Umrechnung machen - sonst weicht der Text im Editor deutlich von der
                ' gebackenen Größe ab. Die Größe darf insbesondere NICHT aus der Objekt-Box abgeleitet
                ' werden: die Box ist der gemessene Textkasten (EstimateTextAnnotationSizePercent); beim
                ' Ziehen an den Griffen skaliert die View den Schriftgrad (ScaleSelectedTextFontFromDrag)
                ' und die Box folgt der Schrift, nie umgekehrt.
                Dim displayScale = ComputeBasePixelToDisplayScale(vm, iw, ih, scale)
                Dim bakedFontSize = Math.Max(8.0, vm.GetSelectedTextDisplayFontSize())
                Dim displayFontSize = Math.Max(1.0, bakedFontSize * displayScale)
                editor.FontSize = displayFontSize

                ' Fasst der Rahmen nur die Glyphen, ist er kleiner als der Kasten, ab dem der Text
                ' gezeichnet wird, und gegen ihn versetzt. Die Textbox darin war damit niedriger als
                ' eine Zeile und um Seitenvorbreite und Oberlaenge verschoben: die Schreibmarke
                ' erschien abgeschnitten und stand neben den Zeichen. Sie liegt deshalb mit
                ' negativem Rand auf dem Kasten, so breit wie er (die Ausrichtung haengt an der
                ' Breite) und eine Zeile hoeher, damit die Marke der untersten Zeile nicht
                ' abgeschnitten wird.
                If editorBox.HasValue Then
                    Dim box = editorBox.Value
                    editor.HorizontalAlignment = Layout.HorizontalAlignment.Left
                    editor.VerticalAlignment = Layout.VerticalAlignment.Top
                    editor.Margin = New Thickness(box.X, box.Y, 0, 0)
                    editor.Width = box.Width
                    editor.Height = box.Height + displayFontSize
                Else
                    editor.HorizontalAlignment = Layout.HorizontalAlignment.Stretch
                    editor.VerticalAlignment = Layout.VerticalAlignment.Stretch
                    editor.Margin = New Thickness(0)
                    editor.Width = Double.NaN
                    editor.Height = Double.NaN
                End If
                ' Kein LineHeight setzen: DrawWrappedText benutzt inzwischen denselben Zeilenabstand aus
                ' den Schriftmetriken, den Avalonia von sich aus nimmt. Ein gesetztes LineHeight schöbe
                ' die erste Zeile um die zusätzliche Durchschusshöhe nach unten - sichtbar als Sprung von
                ' ein bis zwei Pixeln beim Selektieren und zurück beim Abwählen.
                ' Avalonia setzt Text über HarfBuzz, mit Kerning und Ligaturen. Das gebackene Bild
                ' formt über Services.TextShaper ebenfalls mit HarfBuzz und denselben Merkmalen. Ein
                ' gesetzter Zeichenabstand schaltet dort die Ligaturen ab; die Textbox muss das
                ' mitmachen, sonst steht "fi" beim Tippen als Ligatur und im Ergebnis getrennt.
                If vm.AnnotationLetterSpacingPercent <> 0 Then
                    editor.FontFeatures = New FontFeatureCollection() From {
                        New FontFeature With {.Tag = "liga", .Value = 0},
                        New FontFeature With {.Tag = "clig", .Value = 0}
                    }
                Else
                    editor.FontFeatures = Nothing
                End If
                ' Eine eigene Schrift aus dem Ordner Fonts kennt Avalonia nur ueber ihre Sammlung
                ' (FontLibraryUiCollection); ohne den Vorsatz setzte die Textbox in der Vorgabeschrift,
                ' und Klicks in den Text traefen die falsche Stelle.
                editor.FontFamily = New FontFamily(FontLibraryService.UiFamilyName(vm.AnnotationFontFamily))
                editor.FontWeight = If(vm.AnnotationBold, FontWeight.Bold, FontWeight.Normal)
                editor.FontStyle = If(vm.AnnotationItalic, FontStyle.Italic, FontStyle.Normal)
                editor.LetterSpacing = displayFontSize * vm.AnnotationLetterSpacingPercent / 100.0
                editor.TextAlignment = If(String.Equals(vm.AnnotationTextAlignment, "Center", StringComparison.OrdinalIgnoreCase), TextAlignment.Center,
                                      If(String.Equals(vm.AnnotationTextAlignment, "Right", StringComparison.OrdinalIgnoreCase), TextAlignment.Right,
                                      If(String.Equals(vm.AnnotationTextAlignment, "Justify", StringComparison.OrdinalIgnoreCase), TextAlignment.Justify,
                                         TextAlignment.Left)))
                ' Kontur und Verlaufsfüllung kann die TextBox nicht: solche Objekte zeichnet das
                ' Overlay darunter vollständig, die Textbox bleibt nur noch für Eingabe und Schreibmarke da.
                editor.Foreground = Brushes.Transparent
                editor.CaretBrush = Brushes.Transparent
                ' Mit "Alle Großbuchstaben" zeichnet die Schreibmarke auch die Auswahl: die der
                ' Textbox stünde an der kleingeschriebenen, schmaleren Fassung. Ebenso bei
                ' eingestelltem Zeilenabstand: die Textbox setzt ihre Zeilen im Abstand der Schrift
                ' (siehe oben), ihre Auswahl läge ab der zweiten Zeile neben dem Text.
                Dim ownSelection = vm.AnnotationAllCaps OrElse Not vm.AnnotationLineSpacingIsAutomatic
                editor.Classes.Set("all-caps", ownSelection)
                Dim caret = Me.FindControl(Of TextOverlayCaret)("TextOverlayCaret")
                If caret IsNot Nothing Then
                    caret.Editor = editor
                    ' Ursprung und Breite aus den Rechenwerten, nicht aus der Textbox: deren Layout
                    ' ist gerundet und haelt die Mindestbreite des Themas ein (siehe TextOverlayCaret).
                    Dim caretBox = If(editorBox.HasValue, editorBox.Value, New Avalonia.Rect(0, 0, frameWidth, 0))
                    caret.SetLayout(caretBox.TopLeft, caretBox.Width, vm.AnnotationFontFamily, displayFontSize,
                                    editor.LetterSpacing, vm.AnnotationBold, vm.AnnotationItalic,
                                    If(vm.AnnotationTextAlignment, "Left").Trim(), vm.AnnotationAllCaps,
                                    If(vm.AnnotationLineSpacingIsAutomatic, 0.0, vm.AnnotationLineSpacingPercent), ownSelection)
                End If
                ' Skia hängt die erste Zeile an der Grundlinie unter der Oberkante auf, Avalonia an der
                ' Glyphen-Oberkante - ohne diesen Versatz säße der Live-Text über dem gebackenen.
                editor.RenderTransform = New TranslateTransform(0, ImageProcessor.GetBakedTextTopOffset(vm.AnnotationFontFamily, CSng(displayFontSize), ImageAnnotation.ApplyCaps(vm.AnnotationText, vm.AnnotationAllCaps), vm.AnnotationBold, vm.AnnotationItalic))
            End If
        End Sub

        ''' <summary>Die Gegenfarbe für den Gegenstrich des Selektionsrahmens: zu einer hellen
        ''' Rahmenfarbe fast Schwarz, zu einer dunklen Weiß. Damit ist IMMER eine der beiden Hälften
        ''' des Strichmusters vom Untergrund unterscheidbar - egal, welche Konturfarbe das Objekt
        ''' hat und wie hell das Bild darunter ist. Rec.601-Helligkeit als Schwelle.</summary>
        Friend Shared Function ContrastPartner(color As Color) As Color
            Dim luma = (299 * CInt(color.R) + 587 * CInt(color.G) + 114 * CInt(color.B)) \ 1000
            Return If(luma >= 128, Color.FromArgb(220, 0, 0, 0), Color.FromArgb(230, 255, 255, 255))
        End Function

        ''' Umrechnungsfaktor von Basisbild-Pixeln (Speichereinheit der Annotationen) in Display-Pixel.
        ''' Uniform (Wurzel aus x*y), genau wie ImageProcessor.ScaleAnnotationForSource beim Backen.
        Private Shared Function ComputeBasePixelToDisplayScale(vm As EditorViewModel, iw As Double, ih As Double, fallbackScale As Double) As Double
            If vm Is Nothing Then Return fallbackScale
            Dim displayWidth = CDbl(vm.DisplayImageWidthPixels)
            Dim displayHeight = CDbl(vm.DisplayImageHeightPixels)
            If displayWidth <= 0 OrElse displayHeight <= 0 OrElse iw <= 0 OrElse ih <= 0 Then Return fallbackScale
            Return Math.Sqrt((iw / displayWidth) * (ih / displayHeight))
        End Function

        ''' <summary>Werkzeuge, in denen der Objektrahmen samt Griffen sichtbar ist. Verschieben ist der
        ''' explizite Objekt-Auswahlmodus; das Drehen-Werkzeug gehört ebenfalls dazu, weil seine Knöpfe
        ''' auf das markierte Objekt wirken.</summary>
        Private Shared Function IsLayerPlacementTool(tool As EditorTool) As Boolean
            Return tool = EditorTool.Text OrElse tool = EditorTool.Geometry OrElse tool = EditorTool.Insert OrElse
                   tool = EditorTool.Move OrElse EditorViewModel.IsObjectScopeTool(tool)
        End Function

        ''' <summary>Dieselbe Frage, aber mit Blick auf den Untermodus: zeigt das Werkzeug den
        ''' Auswahlrahmen einer markierten Ebene, und darf ein Zug darin sie verschieben?
        '''
        ''' Das AUSWAHL-Werkzeug gehört seit dem 2026-08-07 dazu, aber NUR im Untermodus
        ''' VERSCHIEBEN. In Rechteck, Ellipse, Lasso und Zauberstab liegt der Rahmen über der Bühne
        ''' und schluckte jeden Druck - dort zieht man die PIXELauswahl auf, und die braucht ihn.
        ''' Aus genau demselben Grund fehlt das Zeichnen-Werkzeug ganz: dort malt man auf der
        ''' markierten Ebene, und welche gemeint ist, sagt ihre Zeile im Ebenenpanel.</summary>
        Private Shared Function IsLayerPlacementTool(vm As EditorViewModel) As Boolean
            If vm Is Nothing Then Return False
            If vm.CurrentTool = EditorTool.Selection Then Return vm.SelectionMode = "Move"
            Return IsLayerPlacementTool(vm.CurrentTool)
        End Function


        Private Shared Function ParseAvaloniaColor(value As String, fallback As Color) As Color
            If String.IsNullOrWhiteSpace(value) Then Return fallback
            Try
                Return Color.Parse(value)
            Catch
                Return fallback
            End Try
        End Function

        ' Feste Anrast-Ziele: Ränder und Mitte. Der Sicherheitsabstand (früher fest 4/96) kommt
        ' seit 17.07. aus den Einstellungen (EditorSnapMarginPercent, 0 = aus) - siehe
        ' GetSnapTargets; eingelesen je Zug-Start in OnTextOverlayPointerPressed.
        Private Shared ReadOnly TextSnapPercents As Double() = {0, 50, 100}
        Private _snapMarginPercent As Integer = 4
        Private Const OverlayMinVisiblePixels As Double = 24.0

        Friend Shared Function ClampOverlayOriginToReachable(origin As Double, size As Double, axisStart As Double, axisLength As Double) As Double
            If size <= 0 OrElse axisLength <= 0 Then Return origin
            Dim minVisible = Math.Min(OverlayMinVisiblePixels, Math.Max(1.0, Math.Min(size, axisLength)))
            Dim minOrigin = axisStart + minVisible - size
            Dim maxOrigin = axisStart + axisLength - minVisible
            If minOrigin > maxOrigin Then Return axisStart + (axisLength - size) / 2.0
            Return Math.Max(minOrigin, Math.Min(maxOrigin, origin))
        End Function

        Friend Shared Function ClampOverlayRectToReachable(rect As Avalonia.Rect, imageRect As Avalonia.Rect) As Avalonia.Rect
            Dim left = ClampOverlayOriginToReachable(rect.Left, rect.Width, imageRect.Left, imageRect.Width)
            Dim top = ClampOverlayOriginToReachable(rect.Top, rect.Height, imageRect.Top, imageRect.Height)
            Return New Avalonia.Rect(left, top, rect.Width, rect.Height)
        End Function

        Public Sub OnTextOverlayPointerPressed(sender As Object, e As PointerPressedEventArgs)
            Dim pointerPoint = e.GetCurrentPoint(Nothing)
            TraceStagePress($"Rahmen des markierten Objekts (rechts={pointerPoint.Properties.IsRightButtonPressed})", e,
                            Me.FindControl(Of Canvas)("PreviewCanvas"), TryCast(DataContext, EditorViewModel))
            If pointerPoint.Properties.IsRightButtonPressed Then
                ClearEditorSelections(TryCast(DataContext, EditorViewModel))
                e.Handled = True
                Return
            End If
            If Not pointerPoint.Properties.IsLeftButtonPressed Then Return
            Dim overlay = TryCast(sender, Border)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If overlay Is Nothing OrElse canvas Is Nothing OrElse vm Is Nothing Then Return
            ' WARTET EINE PIPETTE, gehört der Klick ihr. Der Rahmen eines markierten Objekts liegt
            ' über der Bühne und nahm ihn sonst als Beginn eines Verschiebens; die Pipette kam nie
            ' an. Unbehandelt steigt das Ereignis zur Bühne auf (OnSliderPointerPressed), und die
            ' nimmt die Farbe dort auf, wo geklickt wurde.
            If vm.IsPickingColorFromImage Then Return
            ' MIT DEM KNOPF VERSCHIEBEN ODER DER LEERTASTE gehört der Zug dem Ausschnitt, auch auf
            ' dem markierten Objekt. Der Rahmen nahm ihn sonst als Verschieben des Objekts, und
            ' vergrößert, wo das Objekt den Ausschnitt oft ganz füllt, änderte der Knopf damit
            ' scheinbar nichts (Nutzerbefund). Unbehandelt steigt der Druck zur Bühne auf, deren
            ' Zweig für den Knopf ihn als Verschieben des Ausschnitts nimmt.
            If _isPanMode Then Return
            ' Ebenso der Nachdruck einer eben beendeten Pipette: er begaenne sonst ein Verschieben.
            If IsPressRightAfterPick(e, canvas) Then
                e.Handled = True
                Return
            End If
            Dim pos = e.GetPosition(canvas)

            ' Beim Vergleich liegt der TextOverlay-Border (transparent, hit-test-sichtbar) in der
            ' Z-Ordnung ÜBER dem Regler-Griff. Ein Druck auf den Regler landet daher hier statt im
            ' Canvas-Zweig (OnSliderPointerPressed, Regler-Vorrang bei ShowBeforeImage) und würde das
            ' Objekt verschieben. Denselben Vorrang deshalb hier spiegeln: trifft der Zeiger die
            ' Greifzone des Reglers, den Regler ziehen statt des Objekts. Die e.Source-Prüfung greift
            ' hier nicht, weil die Quelle der oben liegende TextOverlay ist - deshalb geometrisch.
            If vm.ShowBeforeImage AndAlso PointHitsComparisonSlider(pos, canvas, vm) Then
                _isDraggingSlider = True
                e.Pointer.Capture(canvas)
                MoveSlider(pos.X, canvas)
                e.Handled = True
                Return
            End If

            ' Dieselbe Falle, zweiter Fall: beim Verzerren eines OBJEKTS liegen die Rasterpunkte,
            ' die Perspektiv-Ecken bzw. die Linien-Endpunkte ueber dem Objekt - und der TextOverlay-Border liegt
            ' darueber. Ein Druck genau auf einen Anfasser landete deshalb hier statt im
            ' Canvas-Zweig, und bei Text-Objekten liess sich das Gitter gar nicht fassen: seine
            ' Punkte sitzen fast alle INNERHALB des Textkastens.
            '
            ' Nicht behandeln heisst durchlassen: der Border liegt im PreviewCanvas, ohne
            ' e.Handled steigt der Druck dorthin auf und der Gitter-Zweig greift. Geprueft wird
            ' geometrisch, weil e.Source hier immer der oben liegende Border ist.
            If ShowsGrid(vm) AndAlso HitsGridPoint(vm, canvas, pos) Then Return
            If ShowsPerspective(vm) AndAlso HitsWarpCorner(vm, canvas, pos) Then Return
            If ShowsLines(vm) AndAlso HitsLinePoint(vm, canvas, pos) Then Return
            If ShowsEnvelope(vm) AndAlso HitsEnvelopePoint(vm, canvas, pos) Then Return
            ' Dritter Fall derselben Falle: die Stuetzpunkte eines Pfades liegen IM Objektrechteck,
            ' und der Border liegt darueber. Ohne das Durchlassen kaeme kein Druck je bei ihnen an.
            If HitsPathPoint(vm, canvas, pos) Then Return
            Dim rect = GetTextOverlayRect()
            Dim mode = NoHandlesWhileWarping(vm, If(SelectionAcceptsDrag(vm), GetTextDragMode(pos, rect, OverlayHitRotation(vm)), TextDragMode.None))
            ' Vierter Fall, seit der Rahmen auch im AUSWAHL-Werkzeug steht: liegt der Druck INNERHALB
            ' einer laufenden Pixelauswahl, ist sie gemeint und nicht die Ebene darunter - dafuer ist
            ' der Untermodus Verschieben da (siehe MASKEN_EBENEN_AUSWAHL.md). Durchlassen statt
            ' behandeln: der Canvas-Zweig startet dann die Verschiebe-Transaktion.
            ' Das gilt nur fuer die VERSCHIEBEZONE. Ein Griff gehoert dem Rahmen, auch wenn er in der
            ' Auswahl liegt: nach dem Herausheben deckt sich die Ebene mit der Auswahl, die innere
            ' Haelfte jedes Griffs lag darin, und ein Zug dort schob den Inhalt, statt die Ebene
            ' schmaler zu machen.
            If mode = TextDragMode.Move AndAlso vm.CurrentTool = EditorTool.Selection AndAlso vm.HasActiveSelection Then
                Dim selectionRect = GetDisplayedImageRect(canvas, vm)
                If selectionRect.Width > 0 AndAlso selectionRect.Height > 0 AndAlso
                   IsPointInsideSelection(pos, selectionRect, vm) Then Return
            End If
            If mode = TextDragMode.None Then Return
            ' Fuenfter Fall: STRG oder SHIFT auf einer Ebene INNERHALB des Rahmens meint die Auswahl,
            ' nicht das Verschieben. Sonst liesse sich eine Ebene, die im Rahmen der bisherigen
            ' Auswahl liegt, nie dazunehmen. Nur im Inneren: an den Anfassern haelt SHIFT weiter das
            ' Seitenverhaeltnis. Durchlassen, der Canvas-Zweig waehlt dann aus.
            If mode = TextDragMode.Move AndAlso IsAddToSelectionClick(e.KeyModifiers) AndAlso
               PressHitsAnnotation(vm, canvas, pos) Then Return

            ' Doppelklick auf den Drehgriff stellt die Lage wieder gerade.
            ' Muss VOR dem Zug-Start stehen: sonst begänne der zweite Druck einen neuen Rotier-Zug,
            ' der die soeben zurückgesetzte Drehung beim ersten Wackeln wieder überschriebe.
            If mode = TextDragMode.Rotate AndAlso e.ClickCount >= 2 Then
                ResetSelectionRotation(vm)
                e.Handled = True
                Return
            End If

            ' Doppelklick auf den Objektkörper öffnet dessen Werkzeug. Einzelklick bleibt beim
            ' aktiven Werkzeug (z. B. Anpassungen), und Anfasser behalten ihre jeweilige Funktion.
            If mode = TextDragMode.Move AndAlso e.ClickCount >= 2 AndAlso
               PressHitsAnnotation(vm, canvas, pos) AndAlso vm.HasSelectedAnnotation AndAlso
               Not vm.HasMultiAnnotationSelection Then
                _isTextDragging = False
                _textDragMode = TextDragMode.None
                _textDragPlacementStarted = False
                e.Pointer.Capture(Nothing)
                vm.OpenSelectedAnnotationTool()
                e.Handled = True
                Return
            End If

            _textDragMode = mode
            _textDragInitialRect = rect
            _textDragPointerStart = pos
            _textDragAspect = If(rect.Height > 0, rect.Width / rect.Height, 1.0)
            _textDragInitialFontSize = vm.AnnotationFontSize
            _isTextDragging = True
            ' Placement-Edit NICHT hier starten, sondern erst bei echter Bewegung in
            ' OnTextOverlayPointerMoved: der reine Auswahl-Klick ("Auswahl + Ziehen in einer
            ' Geste") legte sonst bei jedem Maus-Selektieren einen Undo-Schnappschuss an.
            _textDragPlacementStarted = False
            ' Smart Guides: Anrast-Ziele der ANDEREN Objekte einmal beim Zug-Start einsammeln
            ' (stabil und billig; die Objekte bewegen sich während des Zugs nicht). Der
            ' Rand-Sicherheitsabstand kommt je Zug frisch aus den Einstellungen.
            If mode <> TextDragMode.Rotate Then
                _snapMarginPercent = Math.Max(0, Math.Min(20, AppSettingsService.Load().EditorSnapMarginPercent))
                CollectObjectSnapTargets(vm, canvas)
                CaptureTextDragInk(vm, canvas, rect)
            Else
                _objectSnapTargetsX.Clear()
                _objectSnapTargetsY.Clear()
            End If
            e.Pointer.Capture(overlay)
            If mode = TextDragMode.Rotate Then
                _textRotateCenter = New Avalonia.Point(rect.Left + rect.Width / 2.0, rect.Top + rect.Height / 2.0)
                ' Ein Text dreht um die Mitte seines Kastens, nicht um die seines Glyphenrahmens.
                If Not vm.HasMultiAnnotationSelection Then
                    Dim pivotImageRect = GetDisplayedImageRect(canvas, vm)
                    If pivotImageRect.Width > 0 AndAlso pivotImageRect.Height > 0 Then
                        _textRotateCenter = SelectedAnnotationPivot(vm, pivotImageRect)
                    End If
                End If
                _textRotateStartAngle = Math.Atan2(pos.Y - _textRotateCenter.Y, pos.X - _textRotateCenter.X) * 180.0 / Math.PI
                _textRotateStartRotation = vm.AnnotationRotation
                _textRotateLastAngle = vm.AnnotationRotation
            ElseIf mode = TextDragMode.Move AndAlso (vm.CurrentTool = EditorTool.Text OrElse vm.CurrentTool = EditorTool.Insert) Then
                ' Die Schreibmarke an die angeklickte Stelle. Wird daraus ein Zug, verschiebt er
                ' den Text, und die Stelle ist ohne Belang.
                FocusTextOverlayEditor(TextOverlayCaretIndexAt(e))
            End If
            e.Handled = True
        End Sub

        ''' True, sobald der laufende Overlay-Drag den Placement-Edit tatsächlich gestartet hat
        ''' (erst ab ~3 px Bewegung) - ein reiner Auswahl-Klick bleibt dadurch flackerfrei.
        Private _textDragPlacementStarted As Boolean = False
        ' Sichtbare Drehung des Auswahlrahmens bei einer Mehrfachauswahl (nur Anzeige, das Modell
        ' rechnet in den Mitgliedern).
        Private _textRotateBoxAngle As Double = 0

        Friend Const RotateHandleDistance As Double = 28
        Private Const RotateHandleHitRadius As Double = 12

        ''' <summary>Doppelklick auf den Drehgriff: die Drehung des Markierten geht auf 0 zurück.
        ''' Den Rahmen stellt UpdateSliderLayout aus dem ViewModel wieder gerade (die
        ''' Rotations-Eigenschaft löst es aus) - hier bleibt nur der Zug-Zustand aufzuräumen, damit
        ''' kein Restwinkel aus dem vorherigen Rotier-Zug hängen bleibt.</summary>
        Private Sub ResetSelectionRotation(vm As EditorViewModel)
            If vm Is Nothing Then Return
            If Not vm.ResetSelectedAnnotationRotation() Then Return
            _isTextDragging = False
            _textDragMode = TextDragMode.None
            _textDragPlacementStarted = False
            _textRotateBoxAngle = 0
            _textRotateLastAngle = 0
            _textRotateStartRotation = 0
        End Sub

        ''' <summary>Dreht einen Punkt um <paramref name="center"/>. Positive Winkel drehen im
        ''' Uhrzeigersinn - dieselbe Richtung wie die RotateTransform des Overlays.</summary>
        Friend Shared Function RotatePoint(point As Avalonia.Point, center As Avalonia.Point, degrees As Double) As Avalonia.Point
            If degrees = 0 Then Return point
            Dim rad = degrees * Math.PI / 180.0
            Dim cosR = Math.Cos(rad)
            Dim sinR = Math.Sin(rad)
            Dim dx = point.X - center.X
            Dim dy = point.Y - center.Y
            Return New Avalonia.Point(center.X + dx * cosR - dy * sinR,
                                      center.Y + dx * sinR + dy * cosR)
        End Function

        ''' <summary>Eine GESPERRTE Auswahl bekommt keine Zug-Modi: kein Anfasser, kein Verschieben,
        ''' kein Drehen. Der Rahmen bleibt sichtbar (man soll sehen, was markiert ist, und die Ebene
        ''' im Panel wieder entsperren können).</summary>
        Private Shared Function SelectionAcceptsDrag(vm As EditorViewModel) As Boolean
            Return vm IsNot Nothing AndAlso Not vm.IsSelectionGeometryLocked
        End Function

        ''' <summary>Beim Verzerren am Objekt verstummen die GRIFFE des Auswahlrahmens.
        '''
        ''' Verzerrungsecken und Rahmengriffe sitzen auf DEMSELBEN Rechteck. Blieben beide aktiv,
        ''' entschiede das getroffene Pixel darueber, ob man das Objekt groesser macht oder es
        ''' verzerrt. Das VERSCHIEBEN bleibt: es hat keinen Griff, mit dem es sich streiten koennte,
        ''' und ein Objekt aus dem Weg zu schieben, ohne das Werkzeug zu verlassen, ist genau das,
        ''' was man beim Verzerren tut.
        '''
        ''' Bewusst NICHT in GetTextDragMode: die Trefferzonen dort sind reine Geometrie und werden
        ''' auch ohne Ansicht geprueft - ein Zugriff auf den DataContext waere dort ein Fremdkoerper.</summary>
        Private Shared Function NoHandlesWhileWarping(vm As EditorViewModel, mode As TextDragMode) As TextDragMode
            If mode = TextDragMode.None OrElse mode = TextDragMode.Move Then Return mode
            If vm IsNot Nothing AndAlso vm.WarpsTheObject Then Return TextDragMode.None
            Return mode
        End Function

        ''' <summary>
        ''' Die Drehung, mit der die Trefferprüfung des Auswahlrahmens rechnen MUSS.
        '''
        ''' Bei einer Mehrfachauswahl wird der Rahmen ungedreht gezeichnet (die gemeinsame Box hat
        ''' keine eigene Drehung, siehe PositionTextOverlayFromViewModel) - die Prüfung darf dann auch
        ''' nicht mit der Drehung des ANKER-Objekts rechnen. Sonst sucht sie die Anfasser an
        ''' verdrehten Stellen, der Griff geht ins Leere und der Druck gilt als Klick neben die
        ''' Auswahl: das Aufziehen beginnt und die Auswahl ist beim Loslassen weg
        ''' („Anfasser nicht anfassbar, Selektionsbox verschwindet"). Genau nach einer
        ''' Gruppendrehung trat das zuverlässig auf, weil danach jedes Mitglied gedreht ist.
        ''' </summary>
        Private Shared Function OverlayHitRotation(vm As EditorViewModel) As Double
            If vm Is Nothing Then Return 0
            Return If(vm.HasMultiAnnotationSelection, 0.0, vm.AnnotationRotation)
        End Function

        ''' <summary>
        ''' Ordnet einer Zeigerposition die Anfasser-Zone des Objekts zu. Das Overlay wird per
        ''' RenderTransform um seinen Mittelpunkt gedreht, während Canvas.Left/Top und Width/Height
        ''' ungedreht bleiben - <paramref name="rect"/> ist also das ungedrehte Rechteck. Der Zeiger
        ''' wird deshalb um denselben Winkel zurückgedreht; danach liegen alle Zonen wieder
        ''' achsenparallel und die Prüfung stimmt mit dem überein, was auf dem Bild zu sehen ist.
        ''' </summary>
        Private Function GetTextDragMode(point As Avalonia.Point, rect As Avalonia.Rect, rotationDegrees As Double) As TextDragMode
            Return HitObjectFrame(point, rect, rotationDegrees)
        End Function

        ''' <summary>Die Trefferrechnung dahinter: reine Geometrie, ohne Ansicht.</summary>
        Friend Shared Function HitObjectFrame(point As Avalonia.Point, rect As Avalonia.Rect, rotationDegrees As Double) As TextDragMode
            ' Keine Mindestgroesse am Schirm: ein Rahmen von einem Bildpunkt behaelt seine Griffe,
            ' sie sitzen dann an ObjectHandleFrame statt am Rahmen (siehe dort).
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return TextDragMode.None

            Dim center = rect.Center
            Dim local = RotatePoint(point, center, -rotationDegrees)
            ' Alle Zonen sitzen am Griffrahmen. Er ist bei einem gewoehnlichen Rahmen der Rahmen
            ' selbst und hat denselben Mittelpunkt, die Rueckdrehung bleibt also dieselbe.
            Dim frame = ObjectHandleFrame(rect)

            Dim rotateHandle = New Avalonia.Point(center.X, frame.Top - RotateHandleDistance)
            Dim rdx = local.X - rotateHandle.X
            Dim rdy = local.Y - rotateHandle.Y
            If Math.Sqrt(rdx * rdx + rdy * rdy) <= RotateHandleHitRadius Then Return TextDragMode.Rotate

            Dim hitRect = frame.Inflate(ObjectHandleHitSlop)
            If Not hitRect.Contains(local) Then Return TextDragMode.None

            ' Die Zone ist ABSICHTLICH unsymmetrisch: nach aussen bleibt sie gross (bis hitSlop - dort
            ' liegen die gezeichneten Griffe, die per Margin ueber den Rahmen hinausragen), nach INNEN
            ' reicht sie nur so weit wie der Griff selbst zu sehen ist (Kreise 12-14 px, Margin -7/-8,
            ' also gut 6 px ins Objekt). Frueher waren es 16 px nach innen: beim Greifen zum Verschieben
            ' landete man dadurch staendig im Skalieren. Zusaetzlich auf einen
            ' Anteil der Kantenlaenge gedeckelt, damit kleine Objekte eine greifbare Mitte behalten.
            ' Bei einem kleinen Rahmen rechnet das alles am Griffrahmen: die Griffe liegen dann
            ' ausserhalb des Rahmens, und der Rahmen selbst liegt ganz in der Verschiebezone.
            Const handleInward As Double = 8
            Dim inwardX = Math.Min(handleInward, frame.Width * 0.25)
            Dim inwardY = Math.Min(handleInward, frame.Height * 0.25)
            Dim nearLeft = local.X <= frame.Left + inwardX
            Dim nearRight = local.X >= frame.Right - inwardX
            Dim nearTop = local.Y <= frame.Top + inwardY
            Dim nearBottom = local.Y >= frame.Bottom - inwardY

            If nearLeft AndAlso nearTop Then Return TextDragMode.TopLeft
            If nearRight AndAlso nearTop Then Return TextDragMode.TopRight
            If nearLeft AndAlso nearBottom Then Return TextDragMode.BottomLeft
            If nearRight AndAlso nearBottom Then Return TextDragMode.BottomRight
            If nearLeft Then Return TextDragMode.Left
            If nearRight Then Return TextDragMode.Right
            If nearTop Then Return TextDragMode.Top
            If nearBottom Then Return TextDragMode.Bottom
            If Not frame.Contains(local) Then Return TextDragMode.None
            Return TextDragMode.Move
        End Function

        ''' <summary>Fangweite der Ebenengriffe nach aussen, ab der Kante des Griffrahmens. Dort liegen
        ''' die gezeichneten Kreise, die per Margin ueber den Rahmen hinausragen.</summary>
        Private Const ObjectHandleHitSlop As Double = 14

        ''' <summary>Kuerzeste Seite, bei der die Ebenengriffe noch an den Kanten des Rahmens sitzen:
        ''' drei Griffbreiten. Darunter liegen Eck-, Kanten- und Mittelgriffe sonst uebereinander
        ''' (ein schmaler Rahmen zeigte beide Kantengriffe Seite an Seite), und zwischen ihnen
        ''' bliebe keine Verschiebezone.</summary>
        Private Const ObjectHandleMinimumSide As Double = ObjectHandleHitSlop * 3.0

        ''' <summary>Das Rechteck, an dessen Kanten die Griffe des Ebenenrahmens sitzen, getroffen wie
        ''' gezeichnet. Dieselbe Rechnung wie beim Zuschneiderahmen (<see cref="CropFrameDrag.HandleFrameAround"/>):
        ''' ist eine Seite am Schirm kuerzer als <see cref="ObjectHandleMinimumSide"/>, ruecken die
        ''' Griffe dieser Achse symmetrisch nach aussen; der Rahmen selbst bleibt genau, auch bei einem
        ''' Bildpunkt. Rechteck im ungedrehten Raum des Rahmens.</summary>
        Friend Shared Function ObjectHandleFrame(rect As Avalonia.Rect) As Avalonia.Rect
            Return CropFrameDrag.HandleFrameAround(rect, ObjectHandleMinimumSide)
        End Function

        ''' <summary>Legt die gezeichneten Griffe auf <see cref="ObjectHandleFrame"/>: die Flaeche der
        ''' Griffe bekommt einen negativen Rand um genau das, was der Griffrahmen ueber den Rahmen
        ''' hinausreicht. Bei einem gewoehnlichen Rahmen ist der Rand null. Muss bei JEDER Groesse
        ''' laufen, die der Rahmen bekommt: im Layout aus dem Modell und waehrend eines Griffzugs.</summary>
        Private Sub PlaceObjectFrameHandles(width As Double, height As Double)
            Dim handlePanel = Me.FindControl(Of Panel)("TextOverlayHandles")
            If handlePanel Is Nothing Then Return
            Dim frame = ObjectHandleFrame(New Avalonia.Rect(0, 0, Math.Max(0, width), Math.Max(0, height)))
            Dim extraX = -frame.Left
            Dim extraY = -frame.Top
            handlePanel.Margin = New Thickness(-extraX, -extraY, -extraX, -extraY)
        End Sub

        ''' <summary>Der Rahmen nach einem Zug an einem Griff, im ungedrehten Raum des Rahmens: die
        ''' angefasste Kante oder Ecke folgt dem Zeigerweg <paramref name="localDelta"/>, die
        ''' gegenueberliegende bleibt. Je Achse bleibt mindestens <paramref name="minWidth"/> bzw.
        ''' <paramref name="minHeight"/> stehen (ein Bildpunkt in Anzeigepunkten). Reine Rechnung;
        ''' Einrasten und Seitenverhaeltnis kommen danach.</summary>
        Friend Shared Function ResizeFrameAtHandle(mode As TextDragMode, initialRect As Avalonia.Rect,
                                                    localDelta As Avalonia.Point,
                                                    minWidth As Double, minHeight As Double) As Avalonia.Rect
            Dim left = initialRect.Left
            Dim top = initialRect.Top
            Dim right = initialRect.Right
            Dim bottom = initialRect.Bottom
            Select Case mode
                Case TextDragMode.Left, TextDragMode.TopLeft, TextDragMode.BottomLeft
                    left = Math.Min(right - minWidth, left + localDelta.X)
                Case TextDragMode.Right, TextDragMode.TopRight, TextDragMode.BottomRight
                    right = Math.Max(left + minWidth, right + localDelta.X)
            End Select
            Select Case mode
                Case TextDragMode.Top, TextDragMode.TopLeft, TextDragMode.TopRight
                    top = Math.Min(bottom - minHeight, top + localDelta.Y)
                Case TextDragMode.Bottom, TextDragMode.BottomLeft, TextDragMode.BottomRight
                    bottom = Math.Max(top + minHeight, bottom + localDelta.Y)
            End Select
            Return New Avalonia.Rect(left, top, right - left, bottom - top)
        End Function

        ''' <summary>Der gezogene Rahmen mit festem Seitenverhaeltnis: an einer Ecke folgt die Hoehe der
        ''' Breite und die gegenueberliegende Ecke bleibt, an einer Kante waechst die andere Achse um
        ''' ihre Mitte.</summary>
        Friend Shared Function FrameWithAspect(mode As TextDragMode, frame As Avalonia.Rect, aspect As Double,
                                               minWidth As Double, minHeight As Double) As Avalonia.Rect
            Select Case mode
                Case TextDragMode.TopLeft, TextDragMode.TopRight, TextDragMode.BottomLeft, TextDragMode.BottomRight
                    Dim cornerHeight = Math.Max(minHeight, frame.Width / aspect)
                    Dim fromTop = mode = TextDragMode.BottomLeft OrElse mode = TextDragMode.BottomRight
                    Return New Avalonia.Rect(frame.Left, If(fromTop, frame.Top, frame.Bottom - cornerHeight), frame.Width, cornerHeight)
                Case TextDragMode.Left, TextDragMode.Right
                    Dim edgeHeight = Math.Max(minHeight, frame.Width / aspect)
                    Return New Avalonia.Rect(frame.Left, frame.Center.Y - edgeHeight / 2.0, frame.Width, edgeHeight)
                Case TextDragMode.Top, TextDragMode.Bottom
                    Dim edgeWidth = Math.Max(minWidth, frame.Height * aspect)
                    Return New Avalonia.Rect(frame.Center.X - edgeWidth / 2.0, frame.Top, edgeWidth, frame.Height)
            End Select
            Return frame
        End Function

        ''' <summary>Gedreht wird um den Mittelpunkt des Rechtecks. Wächst es an einer Kante, wandert der
        ''' Mittelpunkt, und mit ihm erscheint die gegenüberliegende, im Rechteck unveränderte Kante an
        ''' einer neuen Stelle auf dem Bild. Das Rechteck wird deshalb um genau den Betrag
        ''' nachgeschoben, den diese Mittelpunktsverschiebung durch die Drehung erzeugt:
        ''' t = (C_alt - C_neu) - Rot(C_alt - C_neu). Ohne Drehung ist t null.</summary>
        Friend Shared Function KeepOppositeEdgeInPlace(initial As Avalonia.Rect, frame As Avalonia.Rect, rotationDegrees As Double) As Avalonia.Rect
            If rotationDegrees = 0 Then Return frame
            Dim shift = New Avalonia.Point(initial.Center.X - frame.Center.X, initial.Center.Y - frame.Center.Y)
            Dim rotatedShift = RotatePoint(shift, New Avalonia.Point(0, 0), rotationDegrees)
            Return New Avalonia.Rect(frame.Left + shift.X - rotatedShift.X, frame.Top + shift.Y - rotatedShift.Y, frame.Width, frame.Height)
        End Function

        ''' <summary>Um welchen Faktor ein Zug am Griff die Schrift skaliert, aus dem Rahmen bei
        ''' Zugbeginn und dem gezogenen. 0, wenn sich daraus nichts sagen laesst.</summary>
        Friend Shared Function TextScaleFromDrag(mode As TextDragMode, initialRect As Avalonia.Rect, textRect As Avalonia.Rect) As Double
            If mode = TextDragMode.Move OrElse mode = TextDragMode.Rotate OrElse mode = TextDragMode.None Then Return 0
            If initialRect.Width <= 0 OrElse initialRect.Height <= 0 Then Return 0
            Dim widthScale = textRect.Width / initialRect.Width
            Dim heightScale = textRect.Height / initialRect.Height
            Dim scale As Double
            Select Case mode
                Case TextDragMode.Left, TextDragMode.Right
                    scale = widthScale
                Case TextDragMode.Top, TextDragMode.Bottom
                    scale = heightScale
                Case Else
                    ' Eckgriff ohne Seitenverhältnis-Zwang: die Schrift soll in das gezogene Rechteck
                    ' passen, nicht darüber hinausschießen - also die kleinere der beiden Skalen.
                    scale = Math.Min(widthScale, heightScale)
            End Select
            Return If(Double.IsNaN(scale) OrElse Double.IsInfinity(scale) OrElse scale <= 0, 0, scale)
        End Function

        Private Shared Function IsTextCornerMode(mode As TextDragMode) As Boolean
            Return mode = TextDragMode.TopLeft OrElse mode = TextDragMode.TopRight OrElse
                   mode = TextDragMode.BottomLeft OrElse mode = TextDragMode.BottomRight
        End Function

        ''' Ordnet einer erkannten Anfasser-Zone (Ecke/Kante/Drehen/Verschieben) den passenden
        ''' Maus-Cursor zu - TopLeftCorner/TopSide/etc. sind dieselben StandardCursorType-Werte,
        ''' die bereits für die Fenster-Resize-Ränder in MainWindow.axaml verwendet werden. Für
        ''' den Rotier-Griff gibt es in Avalonia keinen dedizierten Cursor, Hand ist die gängige
        ''' Annäherung dafür.
        Friend Shared Function GetCursorForTextDragMode(mode As TextDragMode, isTextLayer As Boolean) As Cursor
            Select Case mode
                Case TextDragMode.TopLeft : Return New Cursor(StandardCursorType.TopLeftCorner)
                Case TextDragMode.TopRight : Return New Cursor(StandardCursorType.TopRightCorner)
                Case TextDragMode.BottomLeft : Return New Cursor(StandardCursorType.BottomLeftCorner)
                Case TextDragMode.BottomRight : Return New Cursor(StandardCursorType.BottomRightCorner)
                Case TextDragMode.Left : Return New Cursor(StandardCursorType.LeftSide)
                Case TextDragMode.Right : Return New Cursor(StandardCursorType.RightSide)
                Case TextDragMode.Top : Return New Cursor(StandardCursorType.TopSide)
                Case TextDragMode.Bottom : Return New Cursor(StandardCursorType.BottomSide)
                Case TextDragMode.Rotate : Return New Cursor(StandardCursorType.Hand)
                Case TextDragMode.Move : Return New Cursor(If(isTextLayer, StandardCursorType.IBeam, StandardCursorType.SizeAll))
                Case Else : Return Nothing
            End Select
        End Function

        Private Function IsSelectedAnnotationTextLayer(vm As EditorViewModel) As Boolean
            Dim selectedKind = If(vm.SelectedAnnotationKind, "")
            Return selectedKind.Equals("Text", StringComparison.OrdinalIgnoreCase) OrElse
                   (selectedKind.Equals("Watermark", StringComparison.OrdinalIgnoreCase) AndAlso vm.ShowTextContentControls)
        End Function

        ''' Aktualisiert den Cursor des TextOverlay-Borders anhand der Anfasser-Zone unter dem
        ''' Zeiger, solange nur gehovert (nicht gezogen) wird. Deckt den Bereich innerhalb der
        ''' Border-Bounds ab (Verschieben-Zone sowie die Innenhälfte der Kanten-/Eckenzonen) -
        ''' der außerhalb der Bounds überhängende Teil der Ecken- und der Rotier-Griff werden
        ''' separat in OnSliderPointerMoved behandelt, da Zeigerpositionen dort gar nicht erst
        ''' auf diesem Border landen (siehe Kommentar bei OnSliderPointerPressed).
        Private Sub UpdateTextOverlayHoverCursor(overlay As Border, e As PointerEventArgs)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing Then Return
            ' Mit wartender Pipette zeigt auch der Objektrahmen die Pipette, nicht den Verschiebe-
            ' oder Griffzeiger: der Klick geht an sie (OnTextOverlayPointerPressed).
            If vm.IsPickingColorFromImage Then
                overlay.Cursor = GetPipetteCursor()
                Return
            End If
            ' Mit dem Knopf Verschieben oder der LEERTASTE verschiebt auch ein Zug auf dem Objekt
            ' den Ausschnitt (OnTextOverlayPointerPressed), der Zeiger sagt das wie auf der Buehne.
            If _isPanMode Then
                overlay.Cursor = New Cursor(StandardCursorType.Hand)
                Return
            End If
            Dim mode = NoHandlesWhileWarping(vm, If(SelectionAcceptsDrag(vm), GetTextDragMode(e.GetPosition(canvas), GetTextOverlayRect(), OverlayHitRotation(vm)), TextDragMode.None))
            overlay.Cursor = GetCursorForTextDragMode(mode, IsSelectedAnnotationTextLayer(vm))
        End Sub

        Public Sub OnTextOverlayPointerMoved(sender As Object, e As PointerEventArgs)
            If Not _isTextDragging Then
                Dim hoverOverlay = TryCast(sender, Border)
                If hoverOverlay IsNot Nothing Then UpdateTextOverlayHoverCursor(hoverOverlay, e)
                Return
            End If

            ' Wie auf der Buehne (siehe OnSliderPointerMoved): bleibt das Loslassen aus, weil der
            ' Zeichenstift das Tablett verlaesst, klebte das Objekt danach am Zeiger. Ohne gedrueckte
            ' Taste ist der Zug vorbei und wird auf demselben Weg abgewickelt wie bei einem
            ' Fangverlust - mit Uebernahme der zuletzt gezogenen Stelle.
            Dim textButtons = e.GetCurrentPoint(Me).Properties
            If Not textButtons.IsLeftButtonPressed AndAlso Not textButtons.IsRightButtonPressed AndAlso
               Not textButtons.IsMiddleButtonPressed Then
                EndTextOverlayDrag(e.Pointer)
                Return
            End If

            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim overlay = Me.FindControl(Of Border)("TextOverlay")
            If canvas Is Nothing OrElse vm Is Nothing OrElse overlay Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            Dim pos = e.GetPosition(canvas)

            If Not _textDragPlacementStarted Then
                ' Erst ab echter Bewegung wird aus dem Klick ein Zug (siehe PointerPressed).
                If Math.Abs(pos.X - _textDragPointerStart.X) < 3 AndAlso
                   Math.Abs(pos.Y - _textDragPointerStart.Y) < 3 Then Return
                _textDragPlacementStarted = True
                ' Der angefasste Griff benennt den Schritt in der Historie.
                vm.BeginSelectedAnnotationPlacementEdit(
                    If(_textDragMode = TextDragMode.Rotate, "Drehung",
                       If(_textDragMode = TextDragMode.Move, "Position", "Größe")))
                If _textDragMode <> TextDragMode.Rotate Then ShowTextSizeBadge()
            End If

            If _textDragMode = TextDragMode.Rotate Then
                Dim currentAngle = Math.Atan2(pos.Y - _textRotateCenter.Y, pos.X - _textRotateCenter.X) * 180.0 / Math.PI
                Dim newRotation = _textRotateStartRotation + (currentAngle - _textRotateStartAngle)
                newRotation = ((newRotation + 180.0) Mod 360.0 + 360.0) Mod 360.0 - 180.0
                If e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then newRotation = Math.Round(newRotation / 15.0) * 15.0
                If vm.HasMultiAnnotationSelection Then
                    ' Mehrfachauswahl: die Differenz zum letzten Frame um die Mitte der gemeinsamen Box.
                    vm.RotateSelectionBy(newRotation - _textRotateLastAngle)
                    _textRotateLastAngle = newRotation
                    ' Der Rahmen dreht SICHTBAR mit (die gemeinsame Box selbst kennt keine Drehung -
                    ' sie wird beim Loslassen aus den gedrehten Mitgliedern neu eingepasst).
                    _textRotateBoxAngle = newRotation - _textRotateStartRotation
                    overlay.RenderTransformOrigin = New RelativePoint(0.5, 0.5, RelativeUnit.Relative)
                    overlay.RenderTransform = BuildSelectionFrameTransform(_textRotateBoxAngle)
                    e.Handled = True
                    Return
                End If
                vm.AnnotationRotation = newRotation
                ' Der Glyphenrahmen eines Textes kreist um die Kastenmitte (siehe TextFrameOffset);
                ' ohne Nachfuehren stuende er waehrend des Drehens neben dem Text und spraenge beim
                ' Loslassen an seinen Platz.
                If IsSelectedAnnotationTextLayer(vm) Then
                    Dim ink = vm.GetSelectedTextInkPercent()
                    If ink.HasValue Then
                        Dim box = vm.GetSelectedAnnotationDisplayRectPercent()
                        Dim inkPixels = InkPercentToPixels(ink.Value, imageRect.Width, imageRect.Height)
                        Dim offset = TextFrameOffset(imageRect.Width * box.Width / 100.0, imageRect.Height * box.Height / 100.0,
                                                     inkPixels, newRotation)
                        Avalonia.Controls.Canvas.SetLeft(overlay, imageRect.Left + imageRect.Width * box.X / 100.0 + offset.X)
                        Avalonia.Controls.Canvas.SetTop(overlay, imageRect.Top + imageRect.Height * box.Y / 100.0 + offset.Y)
                    End If
                End If
                overlay.RenderTransformOrigin = New RelativePoint(0.5, 0.5, RelativeUnit.Relative)
                ' Dieselbe Lage wie im Layoutdurchlauf - sonst verloere der Rahmen waehrend des
                ' Drehens seine Spiegelung und bekaeme sie beim Loslassen wieder.
                overlay.RenderTransform = BuildSelectionFrameTransform(newRotation)
                e.Handled = True
                Return
            End If

            Dim dx = pos.X - _textDragPointerStart.X
            Dim dy = pos.Y - _textDragPointerStart.Y
            Dim left = _textDragInitialRect.Left
            Dim top = _textDragInitialRect.Top
            Dim right = _textDragInitialRect.Right
            Dim bottom = _textDragInitialRect.Bottom
            ' Ein Griff laesst je Achse mindestens einen Bildpunkt stehen, in Anzeigepunkten
            ' umgerechnet, wie beim Zuschneiderahmen. Eine feste Grenze am Schirm hing am Zoom und
            ' war herausgezoomt die eigentliche Bremse. Dass die Griffe bei einem so kleinen Rahmen
            ' nicht uebereinanderrutschen, regelt ObjectHandleFrame, nicht die Groesse des Rahmens.
            Dim onePixel = OneImagePixelOnScreen(imageRect)
            Dim minWidth = onePixel.Width
            Dim minHeight = onePixel.Height

            If _textDragMode = TextDragMode.Move Then
                Dim width = _textDragInitialRect.Width
                Dim height = _textDragInitialRect.Height
                left = ClampOverlayOriginToReachable(left + dx, width, imageRect.Left, imageRect.Width)
                top = ClampOverlayOriginToReachable(top + dy, height, imageRect.Top, imageRect.Height)
                If e.KeyModifiers.HasFlag(KeyModifiers.Control) OrElse e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                    ' Strg = frei verschieben ohne Einrasten und ohne Smart Guides. Alt bleibt
                    ' aus Kompatibilitätsgründen derselbe alternative Freihand-Modifikator.
                    HideTextSnapGuides()
                Else
                    ' Eingerastet werden Kanten und Mitte der sichtbaren Glyphen (bei allem anderen
                    ' sind die Ränder 0, es bleibt also der Rahmen).
                    Dim inkLeft = _textDragInkLeft * width
                    Dim inkTop = _textDragInkTop * height
                    Dim inkWidth = width * (1.0 - _textDragInkLeft - _textDragInkRight)
                    Dim inkHeight = height * (1.0 - _textDragInkTop - _textDragInkBottom)
                    left = ApplyTextSnap(left + inkLeft, inkWidth, imageRect.Left, imageRect.Width, True) - inkLeft
                    top = ApplyTextSnap(top + inkTop, inkHeight, imageRect.Top, imageRect.Height, False) - inkTop
                End If
                left = ClampOverlayOriginToReachable(left, width, imageRect.Left, imageRect.Width)
                top = ClampOverlayOriginToReachable(top, height, imageRect.Top, imageRect.Height)
                right = left + width
                bottom = top + height
            Else
                ' EINE MEHRFACHAUSWAHL IST EIN GERADES RECHTECK. Ihre Box ist die achsenparallele Huelle
                ' der Mitglieder (GetSelectionBoxDisplayRectPercent) und kennt weder Drehung noch die
                ' Sonderregeln der fuehrenden Ebene. Galten die hier, wurde die Box einer Reihe von
                ' QR-Codes beim ersten Ziehen auf 1:1 gezwungen und damit viel zu hoch, und die
                ' Drehung der fuehrenden Ebene verzog die Zugrichtung (Nutzerbefund).
                Dim multi = vm.HasMultiAnnotationSelection
                Dim rotation = If(multi, 0.0, vm.AnnotationRotation)
                ' Die Kanten des Rechtecks liegen im ungedrehten Raum, die Zeigerbewegung kommt aus dem
                ' Canvas. Ohne Rückdrehung schöbe das Ziehen am rechten Rand eines gekippten Objekts
                ' dessen Kante schräg - siehe GetTextDragMode.
                Dim localDelta = RotatePoint(New Avalonia.Point(dx, dy), New Avalonia.Point(0, 0), -rotation)
                Dim resized = ResizeFrameAtHandle(_textDragMode, _textDragInitialRect, localDelta, minWidth, minHeight)
                left = resized.Left
                top = resized.Top
                right = resized.Right
                bottom = resized.Bottom

                If e.KeyModifiers.HasFlag(KeyModifiers.Control) OrElse e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                    ' STRG oder ALT = frei skalieren ohne Einrasten (wie beim Verschieben).
                    HideTextSnapGuides()
                Else
                    ApplyTextResizeSnap(left, top, right, bottom, imageRect, minWidth, minHeight)
                End If

                Dim isQr = Not multi AndAlso String.Equals(vm.EffectiveAnnotationKind, "QR", StringComparison.OrdinalIgnoreCase)
                ' "Seitenverhältnis beibehalten": pro Objekt schaltbar (Checkbox im Panel) fuer
                ' Bild-Objekte und Wasserzeichen-Bilder - frueher war es fuer Bilder hart verdrahtet
                ' und Wasserzeichen-Bilder fehlten ganz. Shift erzwingt weiterhin, QR bleibt hart 1:1.
                ' Bei einer Mehrfachauswahl: gesperrt, sobald EINE markierte Ebene ihr Verhaeltnis
                ' halten muss - und dann mit dem Verhaeltnis der Box, nie mit 1:1.
                Dim isAspectLockedKind = If(multi, vm.SelectionNeedsProportionalScale,
                                            (String.Equals(vm.EffectiveAnnotationKind, "Image", StringComparison.OrdinalIgnoreCase) OrElse
                                             vm.IsWatermarkImageSource) AndAlso vm.AnnotationLockAspect)
                ' Text auf einem KREISPFAD verhaelt sich wie QR: hart 1:1. Der Kreisradius ist
                ' min(Breite, Hoehe) - eine nicht-quadratische Box liesse den Selektionsrahmen weit
                ' um den Text herum stehen.
                Dim isCircleText = Not multi AndAlso EditorViewModel.IsCircleTextPath(vm.AnnotationTextPathKind)
                Dim keepAspect = (e.KeyModifiers.HasFlag(KeyModifiers.Shift) OrElse
                                  isAspectLockedKind OrElse
                                  isQr OrElse isCircleText) AndAlso
                                 _textDragAspect > 0 AndAlso IsTextCornerMode(_textDragMode)
                Dim shaped = New Avalonia.Rect(left, top, right - left, bottom - top)
                If keepAspect Then
                    shaped = FrameWithAspect(_textDragMode, shaped, If(isQr OrElse isCircleText, 1.0, _textDragAspect), minWidth, minHeight)
                End If
                ' Auch Kanten-Anfasser skalieren bei aktivem Lock proportional - sonst bliebe das
                ' Verzerren durch die Hintertuer moeglich. Ein QR-Code bleibt dabei quadratisch.
                If Not IsTextCornerMode(_textDragMode) Then
                    If isAspectLockedKind AndAlso _textDragAspect > 0 Then shaped = FrameWithAspect(_textDragMode, shaped, _textDragAspect, minWidth, minHeight)
                    If isQr Then shaped = FrameWithAspect(_textDragMode, shaped, 1.0, minWidth, minHeight)
                End If
                shaped = KeepOppositeEdgeInPlace(_textDragInitialRect, shaped, rotation)
                left = shaped.Left
                top = shaped.Top
                right = shaped.Right
                bottom = shaped.Bottom
            End If

            Dim finalRect = ClampOverlayRectToReachable(New Avalonia.Rect(Math.Min(left, right), Math.Min(top, bottom), Math.Abs(right - left), Math.Abs(bottom - top)), imageRect)
            Avalonia.Controls.Canvas.SetLeft(overlay, finalRect.Left)
            Avalonia.Controls.Canvas.SetTop(overlay, finalRect.Top)
            overlay.Width = finalRect.Width
            overlay.Height = finalRect.Height
            PlaceObjectFrameHandles(finalRect.Width, finalRect.Height)
            UpdateTextPixels(finalRect, imageRect, vm)
            UpdateTextOverlayEditorDuringDrag(vm, imageRect)
            UpdateTextSizeBadge(finalRect, imageRect, vm)
            e.Handled = True
        End Sub

        ''' <summary>Fuehrt Textbox und Schreibmarke beim Ziehen an einem Griff mit der Schrift mit.
        ''' Der Rahmen bleibt dabei, wie die Ansicht ihn gezogen hat; UpdateTextPixels hat das Objekt
        ''' so gelegt, dass seine Glyphen an dessen Ecke beginnen. Der Kasten liegt deshalb um die
        ''' frisch gemessene Glyphenlage versetzt, wie in PositionTextOverlayFromViewModel.</summary>
        Private Sub UpdateTextOverlayEditorDuringDrag(vm As EditorViewModel, imageRect As Avalonia.Rect)
            If _textDragMode = TextDragMode.Move OrElse _textDragMode = TextDragMode.Rotate Then Return
            If vm.HasMultiAnnotationSelection OrElse Not IsSelectedAnnotationTextLayer(vm) Then Return
            Dim editor = Me.FindControl(Of TextBox)("TextOverlayEditor")
            If editor Is Nothing OrElse Not editor.IsVisible Then Return
            Dim ink = vm.GetSelectedTextInkPercent()
            If Not ink.HasValue Then Return
            Dim box = vm.GetSelectedAnnotationDisplayRectPercent()
            Dim inkPixels = InkPercentToPixels(ink.Value, imageRect.Width, imageRect.Height)
            Dim editorBox = New Avalonia.Rect(-inkPixels.X, -inkPixels.Y,
                                              imageRect.Width * box.Width / 100.0, imageRect.Height * box.Height / 100.0)
            UpdateTextOverlayEditorLayout(editor, vm, imageRect.Width, imageRect.Height,
                                          SliderToZoom(_zoomSliderValue) / 100.0, editorBox, editorBox.Width)
        End Sub

        ''' Prüft, ob left/left+width/2/left+width nahe an einem Snap-Ziel (Hilfslinie, Bildkante, Mitte,
        ''' Sicherheitsabstand) liegt und rastet ggf. ein.
        Private Function ApplyTextSnap(value As Double, size As Double, axisStart As Double, axisLength As Double, isVerticalLine As Boolean) As Double
            Const tolerance As Double = 7.0
            For Each target In GetSnapTargets(axisStart, axisLength, isVerticalLine)
                If Math.Abs(value - target) <= tolerance Then
                    ShowTextSnapGuide(target, isVerticalLine)
                    Return target
                End If
                If Math.Abs(value + size / 2.0 - target) <= tolerance Then
                    ShowTextSnapGuide(target, isVerticalLine)
                    Return target - size / 2.0
                End If
                If Math.Abs(value + size - target) <= tolerance Then
                    ShowTextSnapGuide(target, isVerticalLine)
                    Return target - size
                End If
            Next
            HideTextSnapGuide(isVerticalLine)
            Return value
        End Function

        ''' Beim Skalieren ueber Objekt-Anfasser sollen dieselben Smart Guides sichtbar sein wie
        ''' beim Verschieben: die gezogene Kante und die neue Mitte koennen an Kanten/Mitten anderer
        ''' Objekte, Hilfslinien sowie Bildraster-Zielen einrasten. Die gegenueberliegende Kante
        ''' bleibt dabei der Anker des jeweiligen Anfassers.
        Private Sub ApplyTextResizeSnap(ByRef left As Double, ByRef top As Double,
                                        ByRef right As Double, ByRef bottom As Double,
                                        imageRect As Avalonia.Rect, minWidth As Double, minHeight As Double)
            Dim snappedX = False
            Dim snappedY = False

            Select Case _textDragMode
                Case TextDragMode.Left, TextDragMode.TopLeft, TextDragMode.BottomLeft
                    snappedX = ApplyTextResizeSnapAxis(left, right, True, imageRect.Left, imageRect.Width, True, minWidth,
                                                       _textDragInkLeft, _textDragInkRight)
                Case TextDragMode.Right, TextDragMode.TopRight, TextDragMode.BottomRight
                    snappedX = ApplyTextResizeSnapAxis(right, left, False, imageRect.Left, imageRect.Width, True, minWidth,
                                                       _textDragInkLeft, _textDragInkRight)
            End Select

            Select Case _textDragMode
                Case TextDragMode.Top, TextDragMode.TopLeft, TextDragMode.TopRight
                    snappedY = ApplyTextResizeSnapAxis(top, bottom, True, imageRect.Top, imageRect.Height, False, minHeight,
                                                       _textDragInkTop, _textDragInkBottom)
                Case TextDragMode.Bottom, TextDragMode.BottomLeft, TextDragMode.BottomRight
                    snappedY = ApplyTextResizeSnapAxis(bottom, top, False, imageRect.Top, imageRect.Height, False, minHeight,
                                                       _textDragInkTop, _textDragInkBottom)
            End Select

            If Not snappedX Then HideTextSnapGuide(True)
            If Not snappedY Then HideTextSnapGuide(False)
        End Sub

        Private Function ApplyTextResizeSnapAxis(ByRef draggedEdge As Double,
                                                 fixedEdge As Double,
                                                 draggedIsStart As Boolean,
                                                 axisStart As Double,
                                                 axisLength As Double,
                                                 isVerticalLine As Boolean,
                                                 minSize As Double,
                                                 Optional inkStart As Double = 0,
                                                 Optional inkEnd As Double = 0) As Boolean
            Const tolerance As Double = 7.0
            ' Die Glyphen wachsen mit dem Rahmen: ihre Kante und ihre Mitte liegen je bei einem
            ' festen Anteil zwischen fester und gezogener Kante, Lage = gezogen*a + fest*(1-a).
            ' Ohne Glyphenrand (alles außer geradem Text) ist a an der Kante 1 und in der Mitte 0,5 -
            ' genau das bisherige Einrasten am Rahmen.
            Dim edgeShare = If(draggedIsStart, 1.0 - inkStart, 1.0 - inkEnd)
            Dim inkCenterFromStart = (1.0 + inkStart - inkEnd) / 2.0
            Dim centerShare = If(draggedIsStart, 1.0 - inkCenterFromStart, inkCenterFromStart)
            If edgeShare < 0.05 OrElse centerShare < 0.05 Then
                edgeShare = 1.0
                centerShare = 0.5
            End If
            ' Die HILFSLINIE zeigt an, WO ausgerichtet würde - sie hängt deshalb an der Nähe, nicht am
            ' Erfolg des Einrastens. Vorher blieb sie weg, sobald der Kandidat verworfen wurde
            ' (Mindestgröße, gleich danach die Seitenverhältnis-Sperre) - beim Skalieren also fast
            ' immer, obwohl man sichtbar an der Kante eines anderen Objekts stand
            '.
            Dim guideTarget As Double = 0
            Dim guideFound = False
            For Each target In GetSnapTargets(axisStart, axisLength, isVerticalLine)
                Dim edge = draggedEdge * edgeShare + fixedEdge * (1.0 - edgeShare)
                Dim center = draggedEdge * centerShare + fixedEdge * (1.0 - centerShare)
                Dim nearEdge = Math.Abs(edge - target) <= tolerance
                Dim nearCenter = Math.Abs(center - target) <= tolerance
                If Not nearEdge AndAlso Not nearCenter Then Continue For

                If Not guideFound Then
                    guideTarget = target
                    guideFound = True
                End If

                If nearEdge Then
                    Dim edgeCandidate = (target - fixedEdge * (1.0 - edgeShare)) / edgeShare
                    If IsValidResizeEdge(edgeCandidate, fixedEdge, draggedIsStart, minSize) Then
                        draggedEdge = edgeCandidate
                        ShowTextSnapGuide(target, isVerticalLine)
                        Return True
                    End If
                End If
                If nearCenter Then
                    Dim candidate = (target - fixedEdge * (1.0 - centerShare)) / centerShare
                    If IsValidResizeEdge(candidate, fixedEdge, draggedIsStart, minSize) Then
                        draggedEdge = candidate
                        ShowTextSnapGuide(target, isVerticalLine)
                        Return True
                    End If
                End If
            Next
            If guideFound Then
                ' In Reichweite, aber nicht einrastbar: Linie trotzdem zeigen (reine Anzeige).
                ShowTextSnapGuide(guideTarget, isVerticalLine)
                Return True
            End If
            Return False
        End Function

        Private Shared Function IsValidResizeEdge(candidate As Double,
                                                  fixedEdge As Double,
                                                  draggedIsStart As Boolean,
                                                  minSize As Double) As Boolean
            If draggedIsStart Then Return candidate <= fixedEdge - minSize
            Return candidate >= fixedEdge + minSize
        End Function

        ''' Canvas-Koordinaten, an denen ein Objekt einrastet. Reihenfolge = Priorität: die vom
        ''' Nutzer gesetzten Hilfslinien zuerst, dann die Kanten/Mitten der ANDEREN Objekte
        ''' (Smart Guides - Objekte passgenau aneinander ausrichten), zuletzt die festen
        ''' Prozentziele des Bildes (Ränder/Mitte).
        Private Iterator Function GetSnapTargets(axisStart As Double, axisLength As Double, isVerticalLine As Boolean) As IEnumerable(Of Double)
            If _showRulers Then
                Dim vm = TryCast(DataContext, EditorViewModel)
                If vm IsNot Nothing Then
                    ' Beide Sorten durchgehen: bei 90/270 Grad steht eine im Quellraum senkrechte
                    ' Linie auf dem Schirm waagerecht und rastet dann auf der anderen Achse ein.
                    For Each quellIstSenkrecht In New Boolean() {True, False}
                        If GuideIsVerticalOnScreen(vm, quellIstSenkrecht) <> isVerticalLine Then Continue For
                        For Each guide In If(quellIstSenkrecht, _guidesX, _guidesY)
                            Dim pct = GuideDisplayPercent(vm, guide, quellIstSenkrecht)
                            If Double.IsNaN(pct) Then Continue For
                            Yield axisStart + pct / 100.0 * axisLength
                        Next
                    Next
                End If
            End If
            For Each target In If(isVerticalLine, _objectSnapTargetsX, _objectSnapTargetsY)
                Yield target
            Next
            For Each pct In TextSnapPercents
                Yield axisStart + axisLength * pct / 100.0
            Next
            ' Sicherheitsabstand zu den Rändern (die pinken Einrast-Linien nahe der Kante) -
            ' einstellbar und abschaltbar (präzisiert: DIESE Linien
            ' waren gemeint, nicht das Zuschneiden-Werkzeug).
            If _snapMarginPercent > 0 Then
                Yield axisStart + axisLength * _snapMarginPercent / 100.0
                Yield axisStart + axisLength * (100 - _snapMarginPercent) / 100.0
            End If
        End Function

        ''' Anrast-Ziele aus den ANDEREN sichtbaren Objekten (linke Kante, Mitte, rechte Kante bzw.
        ''' oben/Mitte/unten), einmal beim Zug-Start in Canvas-Koordinaten eingesammelt.
        Private ReadOnly _objectSnapTargetsX As New List(Of Double)()
        Private ReadOnly _objectSnapTargetsY As New List(Of Double)()

        Private Sub CollectObjectSnapTargets(vm As EditorViewModel, canvas As Canvas)
            _objectSnapTargetsX.Clear()
            _objectSnapTargetsY.Clear()
            If vm Is Nothing OrElse canvas Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            For Each rectPct In vm.GetAnnotationSnapRectsPercent()
                Dim left = imageRect.Left + imageRect.Width * rectPct.X / 100.0
                Dim top = imageRect.Top + imageRect.Height * rectPct.Y / 100.0
                Dim width = imageRect.Width * rectPct.Width / 100.0
                Dim height = imageRect.Height * rectPct.Height / 100.0
                _objectSnapTargetsX.Add(left)
                _objectSnapTargetsX.Add(left + width / 2.0)
                _objectSnapTargetsX.Add(left + width)
                _objectSnapTargetsY.Add(top)
                _objectSnapTargetsY.Add(top + height / 2.0)
                _objectSnapTargetsY.Add(top + height)
            Next
        End Sub

        ''' Merkt sich beim Zug-Start, wie weit die sichtbaren Glyphen des markierten Textes vom
        ''' Rahmen entfernt stehen. Eingerastet wird dann an den Glyphen: die Luft zwischen Rahmen
        ''' und Buchstabe gehört zur Schrift, nicht zum Text, der auf der Linie stehen soll.
        Private Sub CaptureTextDragInk(vm As EditorViewModel, canvas As Canvas, rect As Avalonia.Rect)
            _textDragInkLeft = 0 : _textDragInkTop = 0 : _textDragInkRight = 0 : _textDragInkBottom = 0
            If vm Is Nothing OrElse canvas Is Nothing OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return
            ' Die Box einer Mehrfachauswahl hat keine Schriftmetrik - die der fuehrenden Ebene darauf
            ' anzuwenden, verschoebe ihre Einrastkanten.
            If vm.HasMultiAnnotationSelection Then Return
            ' Der sichtbare Text-Rahmen liegt bereits auf den Glyphenkanten (siehe
            ' PositionTextOverlayFromViewModel); für das Einrasten gibt es daher keine
            ' Schriftmetrik-Luft mehr abzuziehen.
            If IsSelectedAnnotationTextLayer(vm) Then Return
            Dim ink = vm.GetSelectedTextInkPercent()
            If Not ink.HasValue Then Return
            Dim imageRect = GetDisplayedImageRect(canvas, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            Dim inkLeft = imageRect.Width * ink.Value.X / 100.0
            Dim inkTop = imageRect.Height * ink.Value.Y / 100.0
            Dim inkWidth = imageRect.Width * ink.Value.Width / 100.0
            Dim inkHeight = imageRect.Height * ink.Value.Height / 100.0
            _textDragInkLeft = inkLeft / rect.Width
            _textDragInkTop = inkTop / rect.Height
            _textDragInkRight = (rect.Width - inkLeft - inkWidth) / rect.Width
            _textDragInkBottom = (rect.Height - inkTop - inkHeight) / rect.Height
        End Sub

        Private Sub ShowTextSnapGuide(position As Double, isVerticalLine As Boolean)
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If canvas Is Nothing Then Return
            Dim line = Me.FindControl(Of Line)(If(isVerticalLine, "SnapGuideV", "SnapGuideH"))
            If line Is Nothing Then Return
            If isVerticalLine Then
                line.StartPoint = New Avalonia.Point(position, 0)
                line.EndPoint = New Avalonia.Point(position, canvas.Bounds.Height)
            Else
                line.StartPoint = New Avalonia.Point(0, position)
                line.EndPoint = New Avalonia.Point(canvas.Bounds.Width, position)
            End If
            line.IsVisible = True
        End Sub

        Private Sub HideTextSnapGuide(isVerticalLine As Boolean)
            Dim line = Me.FindControl(Of Line)(If(isVerticalLine, "SnapGuideV", "SnapGuideH"))
            If line IsNot Nothing Then line.IsVisible = False
        End Sub

        Private Sub HideTextSnapGuides()
            HideTextSnapGuide(True)
            HideTextSnapGuide(False)
        End Sub

        Private Sub ShowTextSizeBadge()
            Dim badge = Me.FindControl(Of Border)("TextSizeBadge")
            If badge IsNot Nothing Then badge.IsVisible = True
        End Sub

        Private Sub UpdateTextSizeBadge(rect As Avalonia.Rect, imageRect As Avalonia.Rect, vm As EditorViewModel)
            Dim badge = Me.FindControl(Of Border)("TextSizeBadge")
            Dim badgeText = Me.FindControl(Of TextBlock)("TextSizeBadgeText")
            If badgeText Is Nothing OrElse vm Is Nothing OrElse imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            If badge IsNot Nothing Then
                badge.RenderTransformOrigin = New RelativePoint(0.5, 0.5, RelativeUnit.Relative)
                ' Die Anzeige liegt IM Rahmen und traegt dessen Drehung mit; sie nimmt sie zurueck,
                ' damit die Zahl aufrecht steht.
                badge.RenderTransform = New RotateTransform(-vm.AnnotationRotation)
            End If
            Dim visualBounds = RotatedBoundsSize(rect.Width, rect.Height, vm.AnnotationRotation)
            Dim visualRect = New Avalonia.Rect(rect.Center.X - visualBounds.Width / 2.0,
                                               rect.Center.Y - visualBounds.Height / 2.0,
                                               visualBounds.Width,
                                               visualBounds.Height)
            Dim pxW = CInt(Math.Round(visualBounds.Width / imageRect.Width * vm.DisplayImageWidthPixels))
            Dim pxH = CInt(Math.Round(visualBounds.Height / imageRect.Height * vm.DisplayImageHeightPixels))
            Dim pxX = CInt(Math.Round((visualRect.Left - imageRect.Left) / imageRect.Width * vm.DisplayImageWidthPixels))
            Dim pxY = CInt(Math.Round((visualRect.Top - imageRect.Top) / imageRect.Height * vm.DisplayImageHeightPixels))
            badgeText.Text = $"{pxW} × {pxH} px  ·  X {pxX}, Y {pxY}"
        End Sub

        Private Shared Function RotatedBoundsSize(width As Double, height As Double, rotationDegrees As Double) As Avalonia.Size
            Dim radians = rotationDegrees * Math.PI / 180.0
            Dim cosA = Math.Abs(Math.Cos(radians))
            Dim sinA = Math.Abs(Math.Sin(radians))
            Return New Avalonia.Size(width * cosA + height * sinA,
                                     width * sinA + height * cosA)
        End Function

        Private Sub HideTextSizeBadge()
            Dim badge = Me.FindControl(Of Border)("TextSizeBadge")
            If badge IsNot Nothing Then badge.IsVisible = False
        End Sub

        Public Sub OnTextOverlayPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If Not _isTextDragging Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            _isTextDragging = False
            _textDragMode = TextDragMode.None
            HideTextSizeBadge()
            HideTextSnapGuides()
            ' Ohne echte Bewegung war es nur ein Auswahl-Klick: es gab keinen Placement-Edit,
            ' also auch nichts zu beenden oder in die Szene zu backen (kein Flackern).
            If _textDragPlacementStarted Then
                _textDragPlacementStarted = False
                vm?.EndSelectedAnnotationPlacementEdit()
                vm?.CommitSelectedAnnotationPlacementEdit()
            End If
            ' Rahmen und Live-Textbox wieder AUS DEM MODELL setzen: waehrend des Zuges fuehrt die
            ' View den Border direkt mit der Maus (siehe UpdateSliderLayout), das Modell kommt dabei
            ' nicht zum Zug. Danach stand der Rahmen auf der gezogenen Groesse statt auf dem
            ' eingepassten Textkasten, und die Schriftgroesse der Textbox blieb auf dem Wert von VOR
            ' dem Zug stehen - sichtbar an einem viel zu kleinen Schreibcursor (Nutzer-Screenshot).
            UpdateSliderLayout()
            e.Pointer.Capture(Nothing)
            e.Handled = True
        End Sub

        ''' Capture-Verlust während eines Objekt-Zugs (Fokuswechsel, Popup, Fenster verliert die
        ''' Maus): das Release-Event kommt dann NIE an - ohne dieses Aufräumen blieb u. a. die
        ''' pinke Einrast-Hilfslinie dauerhaft im Bild stehen (Nutzer-Screenshot 17.07.).
        ''' Gleiche Abwicklung wie OnTextOverlayPointerReleased.
        Public Sub OnTextOverlayCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            EndTextOverlayDrag(e.Pointer)
        End Sub

        ''' <summary>Wickelt einen Objekt-Zug ohne eigenes Loslass-Ereignis ab - bei Fangverlust und
        ''' bei einer Bewegung ohne gedrueckte Taste.
        '''
        ''' DER FANG MUSS MIT WEG. Beim Fangverlust ist er ohnehin schon fort, bei der Bewegung ohne
        ''' Taste aber nicht: der Druck hat ihn auf das Overlay gelegt (siehe
        ''' OnTextOverlayPointerPressed), und ohne Freigabe blieben danach ALLE Zeigerereignisse an
        ''' ihm haengen, obwohl der Zug beendet ist. Freigegeben wird nur, was noch beim Overlay
        ''' liegt - nach einem Fangverlust gehoert er schon jemand anderem.</summary>
        Private Sub EndTextOverlayDrag(pointer As IPointer)
            If pointer IsNot Nothing AndAlso pointer.Captured Is Me.FindControl(Of Border)("TextOverlay") Then
                pointer.Capture(Nothing)
            End If
            If Not _isTextDragging Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            _isTextDragging = False
            _textDragMode = TextDragMode.None
            HideTextSizeBadge()
            HideTextSnapGuides()
            If _textDragPlacementStarted Then
                _textDragPlacementStarted = False
                vm?.EndSelectedAnnotationPlacementEdit()
                vm?.CommitSelectedAnnotationPlacementEdit()
            End If
            ' Wie beim Loslassen: Rahmen und Textbox zurueck auf den Modellstand.
            UpdateSliderLayout()
        End Sub

        ''' <summary>Beim Werkzeugwechsel das Anpassungspanel wieder ganz nach oben stellen: die
        ''' Gruppen des neuen Werkzeugs beginnen oben, und ein stehengebliebener Scrollstand des
        ''' vorigen zeigte mitten in die Liste - die ersten Regler waren dann nicht zu sehen.
        ''' Verzoegert, weil die Gruppen des neuen Werkzeugs erst nach diesem Durchlauf
        ''' eingeblendet werden und der Inhalt bis dahin die alte Hoehe hat.
        '''
        ''' Der aeussere Scrollbereich allein genuegt dafuer NICHT: Zeichnen und Einfuegen bringen
        ''' einen eigenen mit (die Formenliste ist ueber 20 000 Punkte hoch), und weil die Panels
        ''' beim Wechsel nur aus- und wieder eingeblendet werden, behalten die ihre Position ueber
        ''' den Wechsel hinweg. Gemessen: aussen 0, innen 21 075 - man kam zurueck und stand mitten
        ''' in der Formenliste, waehrend die Bildlaufleiste ganz oben zu stehen schien.</summary>
        Private Sub ScrollAdjustmentsToTop()
            Dispatcher.UIThread.Post(Sub()
                                         Dim outer = Me.FindControl(Of ScrollViewer)("AdjustmentsScrollViewer")
                                         If outer Is Nothing Then Return
                                         outer.ScrollToHome()
                                         For Each inner In outer.GetVisualDescendants().OfType(Of ScrollViewer)()
                                             inner.ScrollToHome()
                                         Next
                                     End Sub, DispatcherPriority.Background)
        End Sub

        Private Function GetTextOverlayRect() As Avalonia.Rect
            Dim overlay = Me.FindControl(Of Border)("TextOverlay")
            If overlay Is Nothing OrElse Not overlay.IsVisible Then Return New Avalonia.Rect()
            Dim left = Avalonia.Controls.Canvas.GetLeft(overlay)
            Dim top = Avalonia.Controls.Canvas.GetTop(overlay)
            If Double.IsNaN(left) Then left = 0
            If Double.IsNaN(top) Then top = 0
            ' Width/Height-PROPERTIES lesen, nicht Bounds: PositionTextOverlayFromViewModel setzt
            ' die Properties synchron, Bounds folgt erst im nächsten Layout-Pass. Beim
            ' "Auswahl + Ziehen in EINER Geste" startete der Drag sonst mit der Größe der
            ' VORHERIGEN Selektion und schrieb sie beim ersten Move ins neue Objekt
            ' (Bild sprang auf QR-Code-Größe).
            Dim width = If(Double.IsNaN(overlay.Width), overlay.Bounds.Width, overlay.Width)
            Dim height = If(Double.IsNaN(overlay.Height), overlay.Bounds.Height, overlay.Height)
            Return New Avalonia.Rect(left, top, Math.Max(0, width), Math.Max(0, height))
        End Function

        Private Sub UpdateTextPixels(textRect As Avalonia.Rect, imageRect As Avalonia.Rect, vm As EditorViewModel)
            If vm Is Nothing OrElse imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return

            ' Beim Textobjekt zuerst die Schrift skalieren: das Rechteck ist bei ihm kein freier Rahmen,
            ' sondern der gemessene Textkasten - das ViewModel setzt es aus der Schrift neu. Beim
            ' Verschieben bleibt die Schrift unangetastet (siehe ScaleSelectedTextFontFromDrag).
            If Not vm.HasMultiAnnotationSelection AndAlso IsSelectedAnnotationTextLayer(vm) Then ScaleSelectedTextFontFromDrag(textRect, vm)

            ' Der sichtbare Rahmen eines Textes umschließt die Glyphen, das Modellrechteck beginnt
            ' dagegen am Zeichnungsursprung. Nach einer Größenänderung erst den neuen Schriftgrad
            ' schreiben (oben), dann dessen frische Metrik abziehen. Ohne diese Gegenrichtung wird
            ' die Luft über der Oberlänge als Objektlage gespeichert: nach Undo oder beim nächsten
            ' Griffzug laufen Text und Rahmen zwangsläufig auseinander.
            If Not vm.HasMultiAnnotationSelection AndAlso IsSelectedAnnotationTextLayer(vm) Then
                ' Gedreht liegt der Rahmen nicht einfach um die Glyphenlage versetzt, sondern um die
                ' Kastenmitte mitgedreht - dieselbe Rechnung wie beim Anlegen (TextFrameOffset).
                Dim ink = vm.GetSelectedTextInkPercent()
                Dim frameLeft = textRect.Left
                Dim frameTop = textRect.Top
                If ink.HasValue Then
                    Dim offset = TextFrameOffset(imageRect.Width * vm.AnnotationWidthPercent / 100.0,
                                                 imageRect.Height * vm.AnnotationHeightPercent / 100.0,
                                                 InkPercentToPixels(ink.Value, imageRect.Width, imageRect.Height),
                                                 vm.AnnotationRotation)
                    frameLeft -= offset.X
                    frameTop -= offset.Y
                End If
                Dim rawX = (frameLeft - imageRect.Left) / imageRect.Width * 100.0
                Dim rawY = (frameTop - imageRect.Top) / imageRect.Height * 100.0
                vm.SetSelectedAnnotationRect(rawX, rawY, vm.AnnotationWidthPercent, vm.AnnotationHeightPercent)
                Return
            End If

            ' Verschieben und Drehen aendern die GROESSE nicht - dann die Werte des ViewModels
            ' unveraendert durchreichen, statt sie aus dem Bildschirm-Rechteck zurueckzurechnen. Jede
            ' Rueckrechnung ueber die Anzeigegroesse rundet, und bei stark verkleinerter Anzeige kostet
            ' das pro Geste ganze Bildpixel.
            Dim keepsSize = _textDragMode = TextDragMode.Move OrElse _textDragMode = TextDragMode.Rotate
            Dim widthPercent = If(keepsSize, vm.AnnotationWidthPercent, textRect.Width / imageRect.Width * 100.0)
            Dim heightPercent = If(keepsSize, vm.AnnotationHeightPercent, textRect.Height / imageRect.Height * 100.0)

            If vm.HasMultiAnnotationSelection Then
                ' Mehrfachauswahl: die gezogene Box beschreibt ALLE markierten Objekte.
                ' Beim VERSCHIEBEN die Boxgroesse des ViewModels durchreichen statt sie aus
                ' Bildschirm-Pixeln zurueckzurechnen (dasselbe Prinzip wie beim Einzelobjekt oben):
                ' weicht das angezeigte Bild gerade vom Rezept ab - etwa solange nach einem
                ' Geometriewechsel der neue Vollrender noch aussteht -, machte die Rueckrechnung
                ' aus der reinen Verschiebung eine Skalierung, und die Objekte wurden bei jedem
                ' Zug dauerhaft kleiner geschrieben.
                Dim vmBox = vm.GetSelectionBoxDisplayRectPercent()
                Dim boxWidth = If(keepsSize, vmBox.Width, widthPercent)
                Dim boxHeight = If(keepsSize, vmBox.Height, heightPercent)
                vm.SetSelectionBoxRect(
                    (textRect.Left - imageRect.Left) / imageRect.Width * 100.0,
                    (textRect.Top - imageRect.Top) / imageRect.Height * 100.0,
                    boxWidth,
                    boxHeight)
                Return
            End If
            vm.SetSelectedAnnotationRect(
                (textRect.Left - imageRect.Left) / imageRect.Width * 100.0,
                (textRect.Top - imageRect.Top) / imageRect.Height * 100.0,
                widthPercent,
                heightPercent)
        End Sub

        ''' <summary>Skaliert den Schriftgrad eines Textobjekts aus dem gezogenen Griff - gleichmäßig aus
        ''' dem Wert bei Zieh-Beginn und dem Verhältnis zum Rechteck bei Zieh-Beginn.
        ''' Beim VERSCHIEBEN passiert nichts: früher wurde die Schriftgröße bei jedem Frame aus dem
        ''' Rechteck geschätzt (Höhe · 0,68 bzw. Breite / Zeichenzahl), auch wenn sich das Rechteck gar
        ''' nicht änderte. Solange die Box deutlich größer war als der Text, fiel das kaum auf; seit sie
        ''' den Text eng umschließt, liefert die Schätzung einen kleineren Wert als den echten Schriftgrad
        ''' - und der Text wurde bei jedem Verschieben ein Stück kleiner.</summary>
        Private Sub ScaleSelectedTextFontFromDrag(textRect As Avalonia.Rect, vm As EditorViewModel)
            If _textDragInitialFontSize <= 0 Then Return
            Dim scale = TextScaleFromDrag(_textDragMode, _textDragInitialRect, textRect)
            If scale <= 0 Then Return

            vm.AnnotationFontSizePixels = CInt(Math.Round(Math.Max(8.0, _textDragInitialFontSize * scale)))
        End Sub

        ''' True, wenn der Zeiger auf dem Griff oder der Trennlinie des Vergleichsreglers steht. Geprüft
        ''' wird der Vorfahrenpfad, weil der Druck auf dem Pfeil-Path im Griff ankommt, nicht auf dem Border.
        Private Shared Function IsWithinComparisonSlider(source As Object) As Boolean
            Return CompareSplitter.IsWithin(source)
        End Function

        ''' <summary>True, wenn ein Canvas-Punkt die Greifzone des Vergleichsreglers trifft (breite
        ''' Trennlinien-Zone über die ganze Bildhöhe ODER der runde Griff). Geometrischer Ersatz für
        ''' IsWithinComparisonSlider, wenn ein darüberliegender, hit-test-sichtbarer Border (TextOverlay)
        ''' den Griff in der Z-Ordnung verdeckt und so das e.Source-basierte Erkennen aushebelt. Die
        ''' Maße spiegeln UpdateSliderLayout: Trennlinien-Zone 14 px breit (±7), Griff 36 px (±18).</summary>
        Private Function PointHitsComparisonSlider(point As Avalonia.Point, canvas As Canvas, vm As EditorViewModel) As Boolean
            If canvas Is Nothing OrElse vm Is Nothing Then Return False
            Dim cw = canvas.Bounds.Width
            Dim ch = canvas.Bounds.Height
            If cw <= 0 OrElse ch <= 0 Then Return False

            Dim effectiveSize = GetEffectiveDisplaySize(vm)
            Dim scale = SliderToZoom(_zoomSliderValue) / 100.0
            Dim iw = Math.Round(effectiveSize.Width * scale, MidpointRounding.AwayFromZero)
            Dim ih = Math.Round(effectiveSize.Height * scale, MidpointRounding.AwayFromZero)
            If iw <= 0 OrElse ih <= 0 Then Return False

            Dim ix = Math.Round((cw - iw) / 2.0 + _panX, MidpointRounding.AwayFromZero)
            Dim iy = Math.Round((ch - ih) / 2.0 + _panY, MidpointRounding.AwayFromZero)
            Return CompareSplitter.Hits(point.X, point.Y, ix, iy, iw, ih, ch, _sliderPosition)
        End Function

        ''' <summary>MITTLERE MAUSTASTE auf den Knopf "Vergleich": holt den Teiler in die Mitte des
        ''' sichtbaren Ausschnitts, ohne den Vergleich umzuschalten. Der Knopf laesst nicht-linke
        ''' Tasten unbehandelt durch, deshalb reicht ein PointerPressed an ihm.</summary>
        Public Sub OnBeforeAfterPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not e.GetCurrentPoint(Nothing).Properties.IsMiddleButtonPressed Then Return
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse Not vm.ShowBeforeImage Then Return
            CenterComparisonSliderInView()
            e.Handled = True
        End Sub

        ''' <summary>Linksklick auf den Ziel-Chip der Fußzeile: zurück zum gesamten Bild als
        ''' Wirkziel, nach derselben Regel wie der Klick ins Leere des Ebenenpanels. Steht das Ziel
        ''' schon auf dem Bild, geschieht nichts. Das Werkzeug wechselt hier bewusst NICHT (anders
        ''' als im Panel, das bei Komplett-Abwahl nach Auswahl/Verschieben springt): der Chip nennt
        ''' das Ziel, nicht das Werkzeug.</summary>
        Public Sub OnTargetChipPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            e.Handled = True
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse vm.IsWholeImageTarget Then Return
            vm.ReturnToWholeImageTarget()
        End Sub

        ''' <summary>Klick auf den Hinweis „Auswahlrand und Maske ausgeblendet": wieder einblenden,
        ''' derselbe Schalter wie STRG+H.</summary>
        Public Sub OnSelectionOverlayHintPointerPressed(sender As Object, e As PointerPressedEventArgs)
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            e.Handled = True
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing Then Return
            vm.IsSelectionOverlayHidden = False
        End Sub

        ''' <summary>Legt den Vergleichsteiler in die Mitte des SICHTBAREN Bildausschnitts. Das ist
        ''' bei eingepasstem Bild die Bildmitte und beim Hineinzoomen die Mitte dessen, was gerade auf
        ''' der Buehne steht. Aus dem Bild faellt der Teiler nie (das klemmt UpdateSliderLayout an den
        ''' Rand des sichtbaren Streifens); die Taste holt ihn von dort bewusst in die Mitte.</summary>
        Private Sub CenterComparisonSliderInView()
            Dim canvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            If canvas Is Nothing OrElse vm Is Nothing OrElse vm.DisplayImage Is Nothing Then Return

            Dim cw = canvas.Bounds.Width
            If cw <= 0 Then Return
            Dim scale = SliderToZoom(_zoomSliderValue) / 100.0
            Dim iw = GetEffectiveDisplaySize(vm).Width * scale
            If iw <= 0 Then Return
            Dim ix = (cw - iw) / 2.0 + _panX

            ' Sichtbarer Streifen des Bildes = Schnittmenge aus Bild und Buehne.
            Dim visibleLeft = Math.Max(ix, 0.0)
            Dim visibleRight = Math.Min(ix + iw, cw)
            If visibleRight <= visibleLeft Then Return

            MoveSlider((visibleLeft + visibleRight) / 2.0, canvas)
        End Sub

        ''' <summary>Abstand in Punkten, den der Vergleichsteiler zu einem BUEHNENrand haelt, der das
        ''' Bild abschneidet: der halbe Griff (18) und etwas Luft, damit er dort ganz zu sehen und
        ''' zu greifen bleibt.</summary>
        Public Const ComparisonSliderEdgeMargin As Double = CompareSplitter.EdgeMargin

        ''' <summary>Klemmt die Lage des Vergleichsteilers (Anteil der Bildbreite, 0 bis 1) in den
        ''' sichtbaren Bildstreifen, also den Schnitt aus Bild (<paramref name="imageLeft"/>,
        ''' <paramref name="imageWidth"/> in Buehnenpunkten) und Buehne (0 bis
        ''' <paramref name="stageWidth"/>).
        '''
        ''' Regel: Liegt der Teiler im Streifen, bleibt er unveraendert. Liegt er draussen, kommt er an
        ''' den NAECHSTEN Rand, nicht in die Mitte: er wandert beim Zoomen und Schwenken so wenig wie
        ''' moeglich, und die Seite, die er vorher zeigte, bleibt die groessere. An einem Rand, den
        ''' die Buehne zieht, haelt er <see cref="ComparisonSliderEdgeMargin"/> Abstand; an einem
        ''' Bildrand, der selbst zu sehen ist, darf er bis an die Kante (ganz Vorher, ganz Nachher).
        ''' Ist der Streifen schmaler als beide Abstaende zusammen, steht er in seiner Mitte.</summary>
        Public Shared Function ClampComparisonSliderPosition(position As Double, stageWidth As Double,
                                                             imageLeft As Double, imageWidth As Double) As Double
            Return CompareSplitter.ClampPosition(position, stageWidth, imageLeft, imageWidth)
        End Function

        ''' <summary>Senkrechte Mitte des sichtbaren Bildstreifens (Schnitt aus Bild und Buehne), dort
        ''' steht der runde Griff des Vergleichs. Bei eingepasstem Bild ist das die Bildmitte.
        ''' Zeichnung (UpdateSliderLayout) und Treffertest (PointHitsComparisonSlider) nehmen beide
        ''' diese Funktion, damit sie deckungsgleich bleiben.</summary>
        Public Shared Function ComparisonHandleCenterY(stageHeight As Double, imageTop As Double, imageHeight As Double) As Double
            Return CompareSplitter.HandleCenterY(stageHeight, imageTop, imageHeight)
        End Function

        Private Sub MoveSlider(mouseX As Double, canvas As Canvas)
            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim displayBitmap = vm?.DisplayImage
            If vm Is Nothing OrElse displayBitmap Is Nothing Then Return

            Dim cw = canvas.Bounds.Width
            Dim ch = canvas.Bounds.Height
            If cw <= 0 OrElse ch <= 0 Then Return

            Dim imgW = GetEffectiveDisplaySize(vm).Width
            Dim scale = SliderToZoom(_zoomSliderValue) / 100.0
            Dim iw = imgW * scale
            Dim ix = (cw - iw) / 2.0 + _panX

            _sliderPosition = Math.Max(0.0, Math.Min(1.0, (mouseX - ix) / iw))
            UpdateSliderLayout()
        End Sub

        ''' <summary>Das Rad ROLLT den Streifen, es wechselt nicht mehr das Bild: der Streifen dient
        ''' zum Blaettern und Suchen, geoeffnet wird mit Doppelklick. Eine Rastung schiebt um eine
        ''' Kachel; ein seitlicher Zug auf dem Touchpad rollt entsprechend.</summary>
        Private Sub OnFilmstripWheelChanged(sender As Object, e As PointerWheelEventArgs)
            Dim list = TryCast(sender, ListBox)
            Dim viewer = list?.GetVisualDescendants().OfType(Of ScrollViewer)().FirstOrDefault()
            If viewer Is Nothing Then Return
            Const tileStep As Double = 156.0
            Dim delta = If(Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y), e.Delta.X, e.Delta.Y)
            If delta = 0 Then Return
            ' Der Streifen liegt je nach Einstellung waagerecht (oben, unten) oder senkrecht (links,
            ' rechts). Gerollt wird in der Richtung, in der er Platz zum Rollen hat; nur waagerecht
            ' zu rollen liess das Rad am senkrechten Streifen wirkungslos.
            Dim maxX = Math.Max(0.0, viewer.Extent.Width - viewer.Viewport.Width)
            Dim maxY = Math.Max(0.0, viewer.Extent.Height - viewer.Viewport.Height)
            If maxY > maxX Then
                Dim y = Math.Max(0.0, Math.Min(maxY, viewer.Offset.Y - delta * tileStep))
                viewer.Offset = New Avalonia.Vector(viewer.Offset.X, y)
            Else
                Dim x = Math.Max(0.0, Math.Min(maxX, viewer.Offset.X - delta * tileStep))
                viewer.Offset = New Avalonia.Vector(x, viewer.Offset.Y)
            End If
            e.Handled = True
        End Sub

        Private Function IsTrackpadMode() As Boolean
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            Return mainVm IsNot Nothing AndAlso mainVm.Settings IsNot Nothing AndAlso mainVm.Settings.TrackpadMode
        End Function

        ''' <summary>Diagnosepunkt fuer einen Druck auf die Buehne: welcher Zweig ihn bekommt und unter
        ''' welchen Bedingungen (Werkzeug und Modus, Zoom, Trackpad-Modus, Verschieben-Knopf,
        ''' Modifikatoren, Geraet). Nur bei eingeschaltetem Diagnoseprotokoll, Marker
        ''' Editor.StagePress. Gedacht fuer Meldungen, nach denen ein Klick im vergroesserten Bild
        ''' nicht beim Werkzeug ankommt.</summary>
        Private Sub TraceStagePress(stepName As String, e As PointerEventArgs, canvas As Canvas, vm As EditorViewModel)
            If Not DiagnosticLogService.IsVerboseEnabled Then Return
            Try
                Dim tool = If(vm Is Nothing, "-", vm.CurrentTool.ToString())
                Dim mode = If(vm Is Nothing, "-", $"selection={vm.SelectionMode} maskMove={vm.IsMaskMoveMode} maskObject={vm.IsMaskObjectMode}")
                Dim trackpadPan = vm IsNot Nothing AndAlso canvas IsNot Nothing AndAlso CanTrackpadPan(canvas, vm)
                Dim pos = If(canvas Is Nothing, New Point(), e.GetPosition(canvas))
                Dim imageRect = If(vm Is Nothing OrElse canvas Is Nothing, New Rect(), GetDisplayedImageRect(canvas, vm))
                DiagnosticLogService.LogAlways("Editor.StagePress",
                    $"{stepName}: tool={tool} {mode} zoom={SliderToZoom(_zoomSliderValue):0}% " &
                    $"trackpadMode={IsTrackpadMode()} trackpadPan={trackpadPan} panButton={_isPanMode} spacePan={_spacePanActive} " &
                    $"mods={e.KeyModifiers} device={e.Pointer.Type} pos={pos.X:0},{pos.Y:0} " &
                    $"image={imageRect.X:0},{imageRect.Y:0},{imageRect.Width:0}x{imageRect.Height:0} " &
                    $"canvas={If(canvas Is Nothing, "-", $"{canvas.Bounds.Width:0}x{canvas.Bounds.Height:0}")} " &
                    $"annotation={If(vm IsNot Nothing AndAlso vm.HasSelectedAnnotation, "markiert", "keine")}")
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.StagePress", ex)
            End Try
        End Sub

        ''' <summary>Verschiebt im Trackpad-Modus ein ZUG in diesem Werkzeug den Ausschnitt? Nur in
        ''' den reinen Anpassungswerkzeugen (EditorViewModel.IsObjectAdjustTool): dort zieht ein
        ''' Druck auf der Buehne sonst nichts auf. Auswahl, Maske, Text und Objekte, Pinsel,
        ''' Retusche, Transformieren, Verzerren, Beleuchtung und die uebrigen haben eigene Zuege und
        ''' behalten sie; verschoben wird dort mit dem Knopf, der LEERTASTE oder der rechten Taste.
        ''' Ein Maskenpinsel in einem Anpassungswerkzeug zieht ebenfalls selbst.</summary>
        Friend Shared Function TrackpadDragPansIn(tool As EditorTool, maskBrushActive As Boolean) As Boolean
            Return EditorViewModel.IsObjectAdjustTool(tool) AndAlso Not maskBrushActive
        End Function

        Private Function TrackpadDragPans(vm As EditorViewModel) As Boolean
            Return TrackpadDragPansIn(vm.CurrentTool, IsMaskBrushActive(vm))
        End Function

        Private Function CanTrackpadPan(canvas As Canvas, vm As EditorViewModel) As Boolean
            Dim displaySize = GetEffectiveDisplaySize(vm)
            Dim scale = SliderToZoom(_zoomSliderValue) / 100.0
            Return displaySize.Width * scale > canvas.Bounds.Width + 1 OrElse
                   displaySize.Height * scale > canvas.Bounds.Height + 1
        End Function

        ''' <summary>Wie im Viewer: beim Oeffnen des Tooltips die Katalogwerte fuer genau dieses
        ''' Bild holen.</summary>
        Public Sub OnFilmstripItemToolTipOpening(sender As Object, e As CancelRoutedEventArgs)
            TryCast(TryCast(sender, Control)?.DataContext, ImageItem)?.EnsureCatalogCaptionLoaded()
        End Sub

        ''' <summary>Die Liste steht auf einer Ordner-Ueberschrift (PFEIL HOCH und RUNTER, ein
        ''' getippter Buchstabe): das ViewModel hat stattdessen die naechste Anpassung gewaehlt,
        ''' und die Liste bekommt diese Zeile. Eine zweiseitige Bindung allein laesst die Liste
        ''' auf dem abgelehnten Eintrag stehen.</summary>
        Public Sub OnPresetChoiceSelectionChanged(sender As Object, e As SelectionChangedEventArgs)
            Dim box = TryCast(sender, ComboBox)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If box Is Nothing OrElse vm Is Nothing Then Return
            Dim shown = TryCast(box.SelectedItem, AdjustmentPresetChoiceRow)
            If shown Is Nothing OrElse Not shown.IsHeader Then Return
            ' Die Richtung kommt aus dem Eintrag, den die Liste gerade verlassen hat: so gilt
            ' dasselbe, ob die Bindung das ViewModel schon erreicht hat oder nicht.
            Dim previous = If(e.RemovedItems IsNot Nothing AndAlso e.RemovedItems.Count > 0,
                              TryCast(e.RemovedItems(0), AdjustmentPresetChoiceRow), Nothing)
            Dim target = AdjustmentPresetChoiceRow.Resolve(vm.AdjustmentPresetChoiceRows, shown, previous)
            If target IsNot Nothing Then vm.SelectedAdjustmentPresetRow = target
            box.SelectedItem = vm.SelectedAdjustmentPresetRow
        End Sub

        ''' <summary>Wie im Viewer: verlaesst die Maus das Bild, geht sein Tooltip sofort zu.</summary>
        Public Sub OnFilmstripItemPointerExited(sender As Object, e As PointerEventArgs)
            Dim control = TryCast(sender, Control)
            If control IsNot Nothing Then ToolTip.SetIsOpen(control, False)
        End Sub

        Public Sub OnFilmstripItemPressed(sender As Object, e As PointerPressedEventArgs)
            Dim border = TryCast(sender, Border)
            If border Is Nothing Then Return
            Dim item = TryCast(border.DataContext, ImageItem)
            If item Is Nothing Then Return
            If e.GetCurrentPoint(Nothing).Properties.IsMiddleButtonPressed Then
                _filmstripController.ShowPreview(item)
                e.Handled = True
                Return
            End If
            If Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            ' Der Druck merkt sich das Bild fuer einen moeglichen Zug auf die Leinwand. Geoeffnet
            ' wird hier nichts mehr: ein Klick waehlt nur aus (das macht die Liste selbst), geoeffnet
            ' wird mit Doppelklick, EINGABE oder dem Kontextmenue.
            _filmstripDragItem = item
            _filmstripDragStart = e.GetPosition(Me)
            _filmstripDragArgs = e
            ' Der Fokus geht an die LISTE, nicht an die Ansicht: nur dann blaettern die Pfeiltasten
            ' im Streifen, statt ein markiertes Objekt auf dem Bild zu verschieben.
            Dim list = Me.FindControl(Of ListBox)("FilmstripListBox")
            If list IsNot Nothing Then list.Focus() Else Me.Focus()
        End Sub

        ''' <summary>Loslassen im Streifen: der gemerkte Druck ist verbraucht. Geoeffnet wird beim
        ''' Loslassen nichts mehr, siehe OnFilmstripItemPressed.</summary>
        Public Sub OnFilmstripPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            _filmstripDragItem = Nothing
            _filmstripDragArgs = Nothing
        End Sub

        ''' <summary>Doppelklick oeffnet das Bild im Editor.</summary>
        Public Sub OnFilmstripItemDoubleTapped(sender As Object, e As TappedEventArgs)
            Dim item = TryCast(TryCast(sender, Control)?.DataContext, ImageItem)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If item Is Nothing OrElse vm Is Nothing Then Return
            vm.NavigateToFilmstripItem(item)
            e.Handled = True
        End Sub

        ''' <summary>EINGABE oeffnet das ausgewaehlte Bild - der Weg mit der Tastatur zum
        ''' Doppelklick. Die Pfeiltasten blaettern (das macht die Liste selbst).</summary>
        Public Sub OnFilmstripKeyDown(sender As Object, e As KeyEventArgs)
            If e.Key <> Key.Enter Then Return
            Dim list = TryCast(sender, ListBox)
            Dim item = TryCast(list?.SelectedItem, ImageItem)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If item Is Nothing OrElse vm Is Nothing Then Return
            vm.NavigateToFilmstripItem(item)
            e.Handled = True
        End Sub

        ''' <summary>Zieht ein Bild des Filmstreifens auf die Leinwand und legt es dort als Ebene ab.
        '''
        ''' EIN EIGENER ZUG WIE IN DER GALERIE, nicht das native Drag and Drop. Unter X11 zeigt der
        ''' native Zug bei einem Ziel in der eigenen Anwendung oft den Verbotszeiger, und ob und wo
        ''' abgelegt wird, war nicht zu erkennen. Der eigene Zug behaelt den normalen Zeiger; ueber
        ''' dem Bild bekommt es einen Rahmen, und am Zeiger haengt "Als Ebene einfuegen". Verlaesst
        ''' der Zeiger das Fenster, uebernimmt der native Zug, damit das Bild auch in ein anderes
        ''' Programm gezogen werden kann (HandOverFilmstripDragToNative).
        '''
        ''' Gezogen wird nur, was DrawImageAnnotation auch zeichnen kann: eine oertliche Datei in
        ''' einem der einfuegbaren Formate. Ein Serverbild traegt statt eines Dateipfades seine
        ''' Kennung, ein RAW dekodiert SKBitmap nicht - beides waere eine leere Ebene.</summary>
        Public Sub OnFilmstripPointerMoved(sender As Object, e As PointerEventArgs)
            ' Kein zweiter Zug, solange einer laeuft (Begruendung in DragPayloadCache).
            If _filmstripDragActive OrElse _filmstripCustomDragActive Then Return
            If _filmstripDragItem Is Nothing OrElse Not e.GetCurrentPoint(Nothing).Properties.IsLeftButtonPressed Then Return
            ' Mit dem Finger geschoben wird der Streifen GEROLLT. Ein Zug daraus naehme dem Rollen
            ' die Berichte, und der Streifen liesse sich am Bildschirm nicht mehr bewegen.
            If e.Pointer.Type = PointerType.Touch Then Return
            Dim delta = e.GetPosition(Me) - _filmstripDragStart
            If Math.Abs(delta.X) < FilmstripDragThreshold AndAlso Math.Abs(delta.Y) < FilmstripDragThreshold Then Return

            Dim item = _filmstripDragItem
            Dim pressedArgs = _filmstripDragArgs
            _filmstripDragItem = Nothing
            _filmstripDragArgs = Nothing
            If item Is Nothing OrElse pressedArgs Is Nothing Then Return
            If item.IsRemoteAsset Then Return
            Dim path = item.FilePath
            If Not IsInsertableImagePath(path) Then Return

            _filmstripCustomDragPath = path
            _filmstripCustomDragPressArgs = pressedArgs
            _filmstripCustomDragOutside = False
            _filmstripCustomDragActive = True
            DragTrace.Begin("Filmstreifen", 1, False)
            ' Der Griff geht an die ganze Ansicht: so kommen alle weiteren Bewegungen hier an, und
            ' die Werkzeuge auf der Leinwand bekommen von dem Zug nichts mit.
            e.Pointer.Capture(Me)
            UpdateFilmstripDropFeedback(e)
            e.Handled = True
        End Sub

        ' ── Eigener Zug aus dem Filmstreifen ────────────────────────────────────────────────

        Private _filmstripCustomDragActive As Boolean = False
        Private _filmstripCustomDragPath As String = Nothing
        Private _filmstripCustomDragPressArgs As PointerPressedEventArgs = Nothing
        Private _filmstripCustomDragOutside As Boolean = False
        Private _filmstripDropAllowed As Boolean = False
        Private _filmstripNativeHandoverPending As Boolean = False

        ''' <summary>Jede Bewegung waehrend des eigenen Zugs. Registriert auf der Ansicht selbst, die
        ''' den Griff haelt (siehe New).</summary>
        Private Sub OnFilmstripCustomDragMoved(sender As Object, e As PointerEventArgs)
            If Not _filmstripCustomDragActive Then Return
            ' Ohne gedrueckte Taste ist der Zug vorbei: das Loslassen kam woanders an.
            If Not e.GetCurrentPoint(Me).Properties.IsLeftButtonPressed Then
                FinishFilmstripCustomDrag(e.Pointer, Nothing, drop:=False)
                Return
            End If
            _filmstripCustomDragOutside = IsPointerOutsideWindow(e)
            UpdateFilmstripDropFeedback(e)
            If _filmstripCustomDragOutside Then HandOverFilmstripDragToNative()
            e.Handled = True
        End Sub

        Private Function IsPointerOutsideWindow(e As PointerEventArgs) As Boolean
            Dim top = TopLevel.GetTopLevel(Me)
            If top Is Nothing Then Return False
            Dim p = e.GetPosition(top)
            Return p.X < 0 OrElse p.Y < 0 OrElse p.X >= top.Bounds.Width OrElse p.Y >= top.Bounds.Height
        End Function

        ''' <summary>Rahmen und Abzeichen nachfuehren. Erlaubt ist das Ablegen nur ueber dem
        ''' angezeigten Bild; daneben verschwindet beides, und ein Loslassen tut nichts.</summary>
        Private Sub UpdateFilmstripDropFeedback(e As PointerEventArgs)
            Dim feedback = Me.FindControl(Of Canvas)("FilmstripDropFeedbackCanvas")
            Dim frame = Me.FindControl(Of Border)("FilmstripDropTargetFrame")
            Dim badge = Me.FindControl(Of Border)("FilmstripDropBadge")
            Dim preview = Me.FindControl(Of Canvas)("PreviewCanvas")
            Dim vm = TryCast(DataContext, EditorViewModel)
            _filmstripDropAllowed = False
            If feedback Is Nothing OrElse frame Is Nothing OrElse badge Is Nothing OrElse preview Is Nothing OrElse vm Is Nothing Then Return

            Dim imageRect = GetDisplayedImageRect(preview, vm)
            ' Nur der sichtbare Teil des Bildes: hineingezoomt reicht es ueber die Leinwand hinaus.
            Dim visible = imageRect.Intersect(New Avalonia.Rect(preview.Bounds.Size))
            Dim onPreview = e.GetPosition(preview)
            _filmstripDropAllowed = Not _filmstripCustomDragOutside AndAlso
                                    visible.Width > 0 AndAlso visible.Height > 0 AndAlso visible.Contains(onPreview)
            If Not _filmstripDropAllowed Then
                feedback.IsVisible = False
                Return
            End If

            Dim topLeft = preview.TranslatePoint(visible.TopLeft, feedback)
            If topLeft.HasValue Then
                Canvas.SetLeft(frame, topLeft.Value.X)
                Canvas.SetTop(frame, topLeft.Value.Y)
                frame.Width = visible.Width
                frame.Height = visible.Height
            End If
            Dim point = e.GetPosition(feedback)
            Dim badgeWidth = If(badge.Bounds.Width > 0, badge.Bounds.Width, 190.0)
            Dim maxLeft = Math.Max(4, feedback.Bounds.Width - badgeWidth - 4)
            Dim maxTop = Math.Max(4, feedback.Bounds.Height - badge.Height - 4)
            Canvas.SetLeft(badge, Math.Min(Math.Max(4, point.X + 18), maxLeft))
            Canvas.SetTop(badge, Math.Min(Math.Max(4, point.Y + 18), maxTop))
            feedback.IsVisible = True
        End Sub

        ''' <summary>Ende des eigenen Zugs. Mit <paramref name="drop"/> und erlaubtem Ziel wird das
        ''' Bild dort als Ebene eingesetzt, wo losgelassen wurde.</summary>
        Private Sub FinishFilmstripCustomDrag(pointer As IPointer, releaseArgs As PointerEventArgs, drop As Boolean)
            If Not _filmstripCustomDragActive Then Return
            Dim path = _filmstripCustomDragPath
            Dim allowed = _filmstripDropAllowed
            _filmstripCustomDragActive = False
            _filmstripCustomDragPath = Nothing
            _filmstripCustomDragPressArgs = Nothing
            _filmstripCustomDragOutside = False
            _filmstripDropAllowed = False
            Dim feedback = Me.FindControl(Of Canvas)("FilmstripDropFeedbackCanvas")
            If feedback IsNot Nothing Then feedback.IsVisible = False
            pointer?.Capture(Nothing)
            DragTrace.Finish(If(drop AndAlso allowed, "abgelegt", "Geste beendet"))
            ' Die Auswahl der Liste BLEIBT auf dem gezogenen Bild. Frueher sprang sie auf das
            ' geoeffnete zurueck; seit der Streifen nur auswaehlt, ist das gezogene Bild das, bei
            ' dem man weiterblaettern oder das man ein zweites Mal ziehen will.
            If Not drop OrElse Not allowed OrElse releaseArgs Is Nothing OrElse String.IsNullOrEmpty(path) Then Return

            Dim vm = TryCast(DataContext, EditorViewModel)
            Dim preview = Me.FindControl(Of Canvas)("PreviewCanvas")
            If vm Is Nothing OrElse preview Is Nothing Then Return
            Dim imageRect = GetDisplayedImageRect(preview, vm)
            If imageRect.Width <= 0 OrElse imageRect.Height <= 0 Then Return
            InsertImagesAt(vm, releaseArgs.GetPosition(preview), imageRect, New List(Of String) From {path})
        End Sub

        Private Sub OnFilmstripCustomDragCaptureLost(sender As Object, e As PointerCaptureLostEventArgs)
            ' Das eigene Freigeben in FinishFilmstripCustomDrag landet ebenfalls hier; dann ist der
            ' Zug schon beendet und es passiert nichts.
            If Not _filmstripCustomDragActive OrElse _filmstripNativeHandoverPending Then Return
            ' Nur der Griff der ANSICHT zaehlt. Beim Uebernehmen verliert das gedrueckte Element des
            ' Streifens seinen Griff, und das Ereignis laeuft bis hierher hoch - ohne diese Frage
            ' braeche der Zug im selben Augenblick ab, in dem er beginnt.
            If Not Object.ReferenceEquals(e.Source, Me) Then Return
            FinishFilmstripCustomDrag(Nothing, Nothing, drop:=False)
        End Sub

        Private Sub OnFilmstripCustomDragKeyDown(sender As Object, e As KeyEventArgs)
            If Not _filmstripCustomDragActive OrElse e.Key <> Key.Escape Then Return
            FinishFilmstripCustomDrag(Nothing, Nothing, drop:=False)
            e.Handled = True
        End Sub

        ''' <summary>Uebergibt den eigenen Zug an einen nativen, sobald der Zeiger das Fenster
        ''' verlaesst - wie in der Galerie. Draussen gibt es keine eigenen Ziele; ein Dateimanager
        ''' oder ein anderes Programm braucht die Datei. Kommt der Zug zurueck, legt ihn
        ''' OnPreviewCanvasDrop ab.</summary>
        Private Async Sub HandOverFilmstripDragToNative()
            If _filmstripNativeHandoverPending Then Return
            Dim pressedArgs = _filmstripCustomDragPressArgs
            Dim path = _filmstripCustomDragPath
            Dim storageProvider = TopLevel.GetTopLevel(Me)?.StorageProvider
            If pressedArgs Is Nothing OrElse String.IsNullOrEmpty(path) OrElse storageProvider Is Nothing Then Return
            _filmstripNativeHandoverPending = True
            Try
                Dim data = Await ClipboardPathService.BuildFileTransferAsync(storageProvider, New String() {path})
                If data Is Nothing OrElse data.Items.Count = 0 Then Return
                ' Waehrend die Dateiliste entstand, kann der Zug geendet haben oder der Zeiger ins
                ' Fenster zurueckgekehrt sein. Dann bleibt es beim eigenen Zug.
                If Not _filmstripCustomDragActive OrElse Not _filmstripCustomDragOutside OrElse
                   TopLevel.GetTopLevel(Me) Is Nothing Then
                    DirectCast(data, IDisposable).Dispose()
                    Return
                End If

                FinishFilmstripCustomDrag(pressedArgs.Pointer, Nothing, drop:=False)
                ' RoutedEventArgs.Source ueberlebt das Ende der Druck-Route nicht zuverlaessig, der
                ' X11-Ruecken ermittelt daraus aber das Quellfenster und wirft sonst "Invalid drag
                ' source". Die Ansicht selbst ist die stabile Quelle (wie in der Galerie).
                pressedArgs.Source = Me
                _filmstripDragActive = True
                ' Die Ziehlast IM PROZESS merken: kommt der Zug zurueck, liest der Drop auf der
                ' Leinwand sie von dort, statt das Fenstersystem nach den eigenen Daten zu fragen.
                DragPayloadCache.BeginDrag(New String() {path})
                DragTrace.Begin("Filmstreifen, aus dem Fenster", 1, True)
                Try
                    Await DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Copy)
                Catch ex As ArgumentOutOfRangeException When String.Equals(ex.ParamName, "triggerEvent", StringComparison.Ordinal)
                    DiagnosticLogService.LogException("Editor.Filmstrip.DragDrop.InvalidSource", ex)
                Finally
                    DragTrace.Finish("Geste beendet")
                    DragPayloadCache.EndDrag()
                    _filmstripDragActive = False
                End Try
            Catch ex As Exception
                ' Async Sub: eine Ausnahme beendete sonst die Anwendung.
                DiagnosticLogService.LogException("Editor.Filmstrip.DragDrop.Handover", ex)
            Finally
                _filmstripNativeHandoverPending = False
            End Try
        End Sub

        Public Sub OnGlobalPointerReleased(sender As Object, e As PointerReleasedEventArgs)
            If _filmstripCustomDragActive AndAlso e.InitialPressMouseButton = MouseButton.Left Then
                ' Async-frei: das Einsetzen der Ebene ist ein gewoehnlicher Aufruf am ViewModel.
                Try
                    FinishFilmstripCustomDrag(e.Pointer, e, drop:=True)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Editor.Filmstrip.Drop", ex)
                End Try
                e.Handled = True
                _filmstripDragItem = Nothing
                _filmstripDragArgs = Nothing
                Return
            End If
            If e.InitialPressMouseButton = MouseButton.Middle Then
                _filmstripController.HidePreview()
            End If
            ' Losgelassen ausserhalb des Filmstreifens: der gemerkte Druck darf nicht liegen
            ' bleiben, sonst wechselte das naechste Loslassen zum falschen Bild.
            _filmstripDragItem = Nothing
            _filmstripDragArgs = Nothing
        End Sub

        ' Avalonias ComboBox-Popup richtet seine Breite standardmäßig am Inhalt aus, nicht an der
        ' ComboBox selbst - hier wird die Popup-Breite beim Öffnen explizit an die ComboBox angeglichen.
        Public Sub OnMatchWidthDropDownOpened(sender As Object, e As EventArgs)
            Dim comboBox = TryCast(sender, ComboBox)
            If comboBox Is Nothing Then Return
            Dim popup = comboBox.GetVisualDescendants().OfType(Of Popup)().FirstOrDefault()
            If popup IsNot Nothing Then
                popup.Width = comboBox.Bounds.Width
            End If
        End Sub

        Public Sub OnSettingsClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.OpenSettings()
            e.Handled = True
        End Sub

        ''' <summary>Das Kartensymbol in der Fusszeile fuehrt zum Schalter der Grafikkarte.</summary>
        Public Sub OnGpuIndicatorClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.OpenSettingsAt(EditorViewModel.GpuIndicatorSetting)
            e.Handled = True
        End Sub

        ''' <summary>EIN DRUCK NEBEN EIN EINGABEFELD NIMMT IHM DIE TASTATUR, AUCH MIT DEM STIFT.
        ''' Die runden Regler und die Bildflaeche nehmen selbst keinen Fokus an. Bei der Maus holt
        ''' Avalonia ihn schon beim Druecken zur naechsten Ansicht, die ihn annimmt (hier der
        ''' Editor) - bei Stift und Beruehrung aber erst beim ABHEBEN (FocusManager.CanPointerFocus).
        ''' Kommt das Abheben nicht an, wie bei manchen Zeichentabletts, blieb die Tastatur im
        ''' Zahlenfeld, und dort galten die Editorkuerzel nicht: blanke Buchstaben wie J gehoeren
        ''' einem Eingabefeld, und ESC verwarf nur dessen Eingabe (Nutzerbefund). Das
        ''' Feld uebernimmt seinen Wert dabei wie bei jedem Verlassen.
        '''
        ''' Nicht, wenn der Klick selbst einem Eingabefeld gilt (auch der aufgeklappten Liste einer
        ''' Auswahl), und nicht fuer das Textfeld auf der Buehne: das holt sich seinen Fokus selbst
        ''' und entscheidet ueber sein Ende an anderer Stelle.</summary>
        Private Sub OnPointerPressedReleaseInputFocus(sender As Object, e As PointerPressedEventArgs)
            Dim focused = TryCast(TopLevel.GetTopLevel(Me)?.FocusManager?.GetFocusedElement(), Control)
            If focused Is Nothing OrElse Not IsEditorInputControl(focused) Then Return
            If IsEditorInputControl(TryCast(e.Source, Control)) Then Return
            Dim overlayEditor = Me.FindControl(Of TextBox)("TextOverlayEditor")
            If overlayEditor IsNot Nothing AndAlso
               (Object.ReferenceEquals(focused, overlayEditor) OrElse
                Object.ReferenceEquals(TryCast(e.Source, Control), overlayEditor)) Then Return
            Me.Focus()
        End Sub

        Private Function IsEditorInputControlFocused(source As Object) As Boolean
            Return IsEditorInputControl(TryCast(source, Control)) OrElse
                   IsEditorInputControl(TryCast(TopLevel.GetTopLevel(Me)?.FocusManager?.GetFocusedElement(), Control))
        End Function

        Private Shared Function IsEditorInputControl(control As Control) As Boolean
            Dim current = control
            While current IsNot Nothing
                If TypeOf current Is TextBox OrElse
                   TypeOf current Is ComboBox OrElse
                   TypeOf current Is NumericUpDown OrElse
                   TypeOf current Is Slider Then
                    Return True
                End If
                current = TryCast(current.Parent, Control)
            End While
            Return False
        End Function

        Public Sub OnFullscreenClick(sender As Object, e As RoutedEventArgs)
            Dim mainVm = TryCast(TopLevel.GetTopLevel(Me)?.DataContext, MainWindowViewModel)
            mainVm?.EnterFullscreen()
            e.Handled = True
        End Sub

        ''' <summary>Das laufende Schreiben in die System-Zwischenablage. Kopieren rechnet im
        ''' Hintergrund und legt erst danach etwas ab; ein schnelles Strg+V laese bis dahin noch den
        ''' Inhalt von VORHER, etwa Pfade aus dem Dateimanager, und fuegte das Falsche ein. Deshalb
        ''' wartet das Einfuegen hierauf. Der Auftrag scheitert nie nach aussen (siehe
        ''' PublishClipboardCopyAsync), das Warten also auch nicht.</summary>
        Private _clipboardWritePending As Task = Task.CompletedTask

        Private Sub CopySelectionToSystemClipboardAsync(vm As EditorViewModel)
            If vm Is Nothing Then Return
            _clipboardWritePending = PublishClipboardCopyAsync(vm, vm.CopySelectionToClipboardAsync(), "EditorView.CopySelection")
        End Sub

        ''' <summary>Schneidet die Auswahl aus dem Bild und legt sie in die System-Zwischenablage -
        ''' dieselbe Datei, die auch die eigene Auswahl-Ablage merkt. Die Reihenfolge macht das
        ''' ViewModel: erst festhalten, dann löschen, dann im Hintergrund rechnen.</summary>
        Private Sub CutSelectionToSystemClipboardAsync(vm As EditorViewModel)
            If vm Is Nothing Then Return
            _clipboardWritePending = PublishClipboardCopyAsync(vm, vm.CutSelectionToClipboardAsync(), "EditorView.CutSelection")
        End Sub

        ''' <summary>Kopiert das zusammengesetzte Dokument, nicht die gezoomte Bildschirmansicht.
        ''' Die View stellt lediglich die Datei in die System-Zwischenablage; der ViewModel-Renderweg
        ''' erzeugt sie vorher in der vollen Quellauflösung.</summary>
        Private Sub CopyCurrentImageToSystemClipboardAsync(vm As EditorViewModel)
            If vm Is Nothing Then Return
            _clipboardWritePending = PublishClipboardCopyAsync(vm, vm.CopyCurrentImageToClipboardFileAsync(), "EditorView.CopyCurrentImage")
        End Sub

        ''' <summary>Wartet auf die fertige Datei und legt sie samt Bilddaten in die System-Zwischenablage.
        ''' Haelt dabei die Warteanzeige des Editors: die Kopie selbst gibt ihren Anteil ab, sobald die
        ''' Datei steht, das Lesen der Bilddaten fuer die Ablage kommt danach.</summary>
        Private Async Function PublishClipboardCopyAsync(vm As EditorViewModel, copy As Task(Of String), logName As String) As Task
            Using vm.BeginClipboardWork()
                Try
                    Dim tempPath = Await copy
                    If String.IsNullOrWhiteSpace(tempPath) Then Return
                    Dim owner = TopLevel.GetTopLevel(Me)
                    Await ClipboardPathService.CopyPathsAsync(owner?.Clipboard, owner?.StorageProvider, {tempPath}, cut:=False,
                                                              includeImage:=True)
                Catch ex As Exception
                    DiagnosticLogService.LogException(logName, ex)
                End Try
            End Using
        End Function

        ''' <summary>Fügt fremden Zwischenablageinhalt als OBJEKT ein. Ein Dateimanager liefert
        ''' Bildpfade, ein Textprogramm Text. Das unterscheidet sich bewusst von der internen
        ''' Ebenen- und Pixelauswahl-Zwischenablage: eine fremde Bilddatei wird immer ein Bildobjekt;
        ''' freier Text wird nur im Textwerkzeug zu einem neuen Textobjekt.</summary>
        Private Async Function PasteExternalClipboardAsync(vm As EditorViewModel) As Task
            If vm Is Nothing Then Return
            ' Die Warteanzeige steht, bis die Ebene steht: auch waehrend STRG+V auf eine noch
            ' rechnende Kopie wartet. Ohne eigenen Text, eine laufende Kopie behaelt ihr Wort.
            Using vm.BeginClipboardWork()
                ' Erst fertig kopieren, dann einfuegen (siehe _clipboardWritePending).
                Await _clipboardWritePending
                Await PasteExternalClipboardCoreAsync(vm)
            End Using
        End Function

        Private Async Function PasteExternalClipboardCoreAsync(vm As EditorViewModel) As Task
            Try
                Dim owner = TopLevel.GetTopLevel(Me)
                Dim clipboard = owner?.Clipboard
                If clipboard Is Nothing Then
                    vm.PasteSelectionClipboardIfAny()
                    Return
                End If

                ' Dateiformat zuerst: manche Dateimanager bieten zusätzlich ihren Pfad als Text an.
                ' Der darf im Textwerkzeug nicht als Textobjekt landen, sondern bleibt ein Bildobjekt.
                Dim fileData = Await ClipboardPathService.ReadPathDataAsync(clipboard)
                Dim imagePaths = fileData.Paths.Where(AddressOf IsInsertableImagePath).ToList()
                ' UNSER EIGENER Ausschnitt kommt über die System-Zwischenablage als Datei zurück.
                ' Dann gilt der eigene Weg: er kennt Lage, Größe und einen lesbaren Namen, während
                ' der Weg für fremde Dateien eine Ebene anlegte, die nach der Zwischendatei heisst.
                If imagePaths.Count = 1 AndAlso vm.IsOwnSelectionClipboardFile(imagePaths(0)) Then
                    vm.PasteSelectionClipboardIfAny()
                    Return
                End If
                ' Ebenso die eigene Kopie des GANZEN Bildes: deckungsgleich statt versetzt.
                If imagePaths.Count = 1 AndAlso vm.PasteFullImageClipboard(imagePaths(0)) Then Return
                If imagePaths.Count > 0 Then
                    ' Ohne Zeigerposition ist die Bildmitte der verlässlichste Einfügeort. Mehrere
                    ' Dateien bleiben durch den kleinen Versatz einzeln greifbar.
                    Const startPercent As Double = 30.0
                    Const cascadePercent As Double = 3.0
                    For i = 0 To imagePaths.Count - 1
                        Await vm.InsertFileAsLayerAtAsync(imagePaths(i), startPercent + i * cascadePercent,
                                                          startPercent + i * cascadePercent)
                    Next
                    Return
                End If

                ' BILDDATEN OHNE DATEI (Bildschirmfoto, "Bild kopieren" im Browser). Im Textwerkzeug
                ' erst nach dem Text: manche Programme legen zu einem Text zusätzlich ein Bild von ihm
                ' ab, und wer dort einfügt, meint den Text.
                If vm.CurrentTool <> EditorTool.Text AndAlso Await TryPasteClipboardBitmapAsync(vm, clipboard) Then Return

                ' Einmal lesen, zweimal gebraucht: fürs Textwerkzeug und für die Meldung am Ende.
                Dim text = Await clipboard.TryGetTextAsync()
                ' Eine reine Datei-Adresse ist ein Verweis, kein Text. Hier kommt sie nur an, wenn
                ' die Datei fehlt - sonst hätte sie der Dateiweg oben schon eingefügt.
                Dim textIsFileReference = ClipboardPathService.IsFileReferenceText(text)

                If vm.CurrentTool = EditorTool.Text Then
                    If Not String.IsNullOrWhiteSpace(text) AndAlso Not textIsFileReference Then
                        ' Erst die bisherige Ebene lösen: AnnotationText synchronisiert sonst in
                        ' genau diese hinein und würde sie vor dem Anlegen überschreiben.
                        vm.SelectedAnnotationIndex = -1
                        ' Eingefügter Text ist neuer INHALT, keine Fortsetzung der zuletzt benutzten
                        ' Form. Eine transparente Altfüllung ließe ihn unsichtbar entstehen.
                        vm.AnnotationFillColor = "#FFFFFFFF"
                        vm.AnnotationText = text
                        vm.AddAnnotationAt("Text", 35, 42)
                        FocusTextOverlayEditor()
                        Return
                    End If
                    If Await TryPasteClipboardBitmapAsync(vm, clipboard) Then Return
                End If

                ' Kein fremdes, passend einfügbares Format: dann der zuletzt kopierte oder
                ' ausgeschnittene Auswahl-Ausschnitt, und zwar aus JEDEM Werkzeug heraus. Er wird zu
                ' einer neuen Bild-Ebene - vorher ging das nur im Auswahl-Werkzeug, und anderswo tat
                ' Strg+V gar nichts.
                If vm.PasteSelectionClipboardIfAny() Then Return
                ' Sonst nicht stillschweigend nichts tun, wenn der Grund bekannt ist: die kopierte
                ' Zwischendatei gibt es nicht mehr (Bildwechsel, Neustart), und ein Verlauf der
                ' Zwischenablage hat nur ihre Adresse behalten.
                If textIsFileReference Then
                    vm.StatusText = LocalizationService.T("Die kopierte Datei gibt es nicht mehr")
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("EditorView.PasteExternalClipboard", ex)
            End Try
        End Function

        ''' <summary>Liegen Bilddaten in der Zwischenablage, werden sie eine neue Bild-Ebene. Das
        ''' X11-Backend von Avalonia bietet "image/png" und "image/jpeg" als DataFormat.Bitmap an.</summary>
        Private Shared Async Function TryPasteClipboardBitmapAsync(vm As EditorViewModel, clipboard As IClipboard) As Task(Of Boolean)
            ' Die EIGENEN Bilddaten liegen unter Linux als PNG-Bytes in der Ablage, nicht als Bitmap
            ' (siehe ClipboardPathService.PngBytesFormat); die findet die Abfrage darunter nicht.
            Using own = Await ClipboardPathService.TryReadOwnPngBitmapAsync(clipboard)
                If own IsNot Nothing Then Return vm.PasteClipboardBitmap(own)
            End Using
            Dim formats = Await clipboard.GetDataFormatsAsync()
            If formats Is Nothing OrElse Not formats.Contains(DataFormat.Bitmap) Then Return False
            Using bitmap = Await clipboard.TryGetBitmapAsync()
                Return vm.PasteClipboardBitmap(bitmap)
            End Using
        End Function

        Public Shadows Async Sub OnKeyDown(sender As Object, e As KeyEventArgs)
            Dim vm = TryCast(DataContext, EditorViewModel)
            If vm Is Nothing OrElse OpenDialogOverlay IsNot Nothing Then Return
            Dim isTextInputFocused = TypeOf e.Source Is TextBox
            Dim isInputControlFocused = IsEditorInputControlFocused(e.Source)

            If PlatformShortcutService.IsUndoShortcut(e.Key, e.KeyModifiers) Then
                vm.UndoCommand.Execute(Nothing)
                e.Handled = True
                Return
            ElseIf PlatformShortcutService.IsRedoShortcut(e.Key, e.KeyModifiers) Then
                vm.RedoCommand.Execute(Nothing)
                e.Handled = True
                Return
            End If

            If PlatformShortcutService.HasPrimaryModifier(e.KeyModifiers) Then
                Select Case e.Key
                    Case Key.R
                        If PlatformShortcutService.IsMacOS Then
                            If e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                                vm.RotateRightCommand.Execute(Nothing)
                            Else
                                vm.RotateLeftCommand.Execute(Nothing)
                            End If
                            e.Handled = True
                        End If
                    Case Key.I
                        If PlatformShortcutService.IsMacOS AndAlso Not isTextInputFocused Then
                            vm.ToggleInfoSidebarCommand.Execute(Nothing)
                            e.Handled = True
                        End If
                    Case Key.N
                        vm.ShowNewDocumentDialogCommand.Execute(Nothing)
                        e.Handled = True
                    Case Key.S
                        ' Ist Speichern gesperrt (RAW-Datei, oder Immich-Bild ohne "Vorhandene Assets
                        ' aktualisieren"), soll das Plattformkürzel nicht wirkungslos verpuffen, sondern das anbieten,
                        ' was hier möglich ist: Speichern unter.
                        If PlatformShortcutService.IsMacOS AndAlso
                           e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                            vm.SaveAsCommand.Execute(Nothing)
                        ElseIf vm.CanSaveInPlace Then
                            vm.SaveCommand.Execute(Nothing)
                        Else
                            vm.SaveAsCommand.Execute(Nothing)
                        End If
                        e.Handled = True
                    Case Key.A
                        ' Das plattformübliche Alles-auswählen-Kürzel wählt das ganze Bild aus, aus
                        ' JEDEM Werkzeug heraus: wer alles auswählt, will etwas damit tun, und in
                        ' einem Werkzeug ohne Ameisenlinie wechselt das ViewModel dafür ins
                        ' Auswahl-Werkzeug. In einem Textfeld bleibt es das gewohnte
                        ' „alles markieren".
                        If Not isTextInputFocused Then
                            vm.SelectAllForCurrentTarget()
                            e.Handled = True
                        End If
                    Case Key.D
                        ' Belegt bleibt „Objekt duplizieren", solange eines markiert ist; sonst hebt das Kürzel
                        ' die Auswahl auf (wie in den üblichen Bildbearbeitungen).
                        If vm.HasSelectedPanelLayer Then
                            vm.DuplicateSelectedAnnotationCommand.Execute(Nothing)
                            e.Handled = True
                        ElseIf Not isTextInputFocused AndAlso vm.HasActiveSelection Then
                            vm.ClearSelection()
                            e.Handled = True
                        End If
                    Case Key.G
                        If Not isTextInputFocused Then
                            If e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                                If vm.CanUngroupSelectedAnnotations Then
                                    vm.UngroupSelectedAnnotationsCommand.Execute(Nothing)
                                    e.Handled = True
                                End If
                            ElseIf vm.CanGroupSelectedAnnotations Then
                                vm.GroupSelectedAnnotationsCommand.Execute(Nothing)
                                e.Handled = True
                            End If
                        End If
                    Case Key.C
                        ' MIT SHIFT: die Anpassungen des Bildes in die Ablage, derselbe Befehl wie
                        ' im Menü. Vor allem anderen, weil er weder Auswahl noch Ebene meint.
                        If Not isTextInputFocused AndAlso e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                            vm.CopyCurrentAdjustments()
                            e.Handled = True
                            Return
                        End If
                        If Not isTextInputFocused AndAlso vm.IsFrameAnnotationSelected Then
                            e.Handled = True
                            Return
                        End If
                        ' EINE LAUFENDE PIXELAUSWAHL KOMMT VOR DER MARKIERTEN EBENE - dieselbe
                        ' Reihenfolge wie bei Entf (ApplyDeleteShortcut) und bei Strg+X darunter.
                        ' Wer eine Ebene markiert und darauf eine Auswahl aufzieht, meint diesen
                        ' Ausschnitt; er kommt dann auch aus dieser Ebene
                        ' (AdjustmentsForSelectionPixels). Ohne den Vorrang kopierte Strg+C die
                        ' ganze Ebene, waehrend Strg+X den Ausschnitt ausschnitt - zwei Bedeutungen
                        ' derselben Geste.
                        If Not isTextInputFocused AndAlso vm.HasPixelSelectionScope Then
                            CopySelectionToSystemClipboardAsync(vm)
                            e.Handled = True
                        ElseIf Not isTextInputFocused AndAlso vm.CopySelectedLayerToClipboard() Then
                            ' Ohne Auswahl meint eine markierte Ebene bei Strg+C/V die Ebene selbst,
                            ' wie in einer Ebenenpalette üblich.
                            e.Handled = True
                        ElseIf Not isTextInputFocused AndAlso vm.HasActiveSelection Then
                            ' Eine stehende Auswahl meint IHREN Ausschnitt, gleich in welchem
                            ' Werkzeug - vorher galt das nur im Auswahl-Werkzeug, und anderswo kopierte
                            ' Strg+C stillschweigend das ganze Bild.
                            CopySelectionToSystemClipboardAsync(vm)
                            e.Handled = True
                        ElseIf Not isTextInputFocused Then
                            ' Ohne Ebenen- oder Auswahlziel ist Strg+C das ganze Bild. Der Renderweg
                            ' arbeitet aus der Quellauflösung, also unabhängig von Zoom und Vorschaugröße.
                            e.Handled = True
                            CopyCurrentImageToSystemClipboardAsync(vm)
                        End If
                    Case Key.X
                        ' AUSSCHNEIDEN gibt es nur für die Auswahl im Bild: erst in die
                        ' Zwischenablage, dann aus dem Bild. Eine markierte EBENE OHNE Auswahl bleibt
                        ' außen vor - sie wird gelöscht, nicht ausgeschnitten, und dafür gibt es Entf.
                        '
                        ' Liegt die Auswahl dagegen AUF der markierten Ebene, ist sie gemeint: der
                        ' Ausschnitt kommt aus dieser Ebene und wird auch dort gelöscht (beides über
                        ' SelectionPixelSourceAnnotation). Die alte Bedingung sperrte jede markierte
                        ' Ebene aus, und damit tat Strg+X auf einer Bild-Ebene gar nichts
                        ' (Nutzerbefund). Gefragt wird nach demselben Zustand wie bei Entf und
                        ' Strg+C: eine freie Pixelauswahl, keine Maske.
                        If Not isTextInputFocused AndAlso vm.HasPixelSelectionScope Then
                            e.Handled = True
                            CutSelectionToSystemClipboardAsync(vm)
                        End If
                    Case Key.V
                        ' MIT SHIFT: die kopierten Anpassungen auf dieses Bild, siehe Key.C.
                        If Not isTextInputFocused AndAlso e.KeyModifiers.HasFlag(KeyModifiers.Shift) Then
                            vm.PasteCopiedAdjustments()
                            e.Handled = True
                            Return
                        End If
                        If Not isTextInputFocused AndAlso vm.IsFrameAnnotationSelected Then
                            e.Handled = True
                            Return
                        End If
                        If Not isTextInputFocused AndAlso vm.PasteLayerClipboard() Then
                            e.Handled = True
                        ElseIf Not isTextInputFocused Then
                            ' VOR dem Await behandeln: der KeyDown läuft in der Blasenphase und
                            ' dürfte sonst in ein darunterliegendes Textfeld oder Steuerelement
                            ' weiterlaufen, während die Zwischenablage noch gelesen wird.
                            e.Handled = True
                            Await PasteExternalClipboardAsync(vm)
                        End If
                End Select
                If e.Handled Then Return
            End If

            ' Strg+Pfeil dreht - dieselben Kuerzel wie im Betrachter. Ohne Strg verschieben die
            ' Pfeile weiterhin das Objekt, das Drehen gibt es deshalb NUR mit Zusatztaste.
            If PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) AndAlso Not isInputControlFocused Then
                Select Case e.Key
                    Case Key.Left
                        vm.RotateLeftCommand.Execute(Nothing)
                        e.Handled = True
                    Case Key.Right
                        vm.RotateRightCommand.Execute(Nothing)
                        e.Handled = True
                    Case Key.E
                        ' STRG+E: mit der Ebene darunter zusammenlegen, in jedem Werkzeug. Der
                        ' Radierer im Zeichnen-Werkzeug bleibt auf dem blanken E.
                        If Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                           Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                            vm.MergeWithLayerBelow()
                            e.Handled = True
                        End If
                    Case Key.H
                        ' STRG+H: Auswahlrand und Maske aus- und einblenden, ohne sie aufzuheben.
                        ' Auch auf macOS mit Control: Command+H blendet dort das Programm aus.
                        If Not e.KeyModifiers.HasFlag(KeyModifiers.Shift) AndAlso
                           Not e.KeyModifiers.HasFlag(KeyModifiers.Alt) Then
                            vm.ToggleSelectionOverlayHidden()
                            e.Handled = True
                        End If
                End Select
                If e.Handled Then Return
            End If

            ' WERKZEUGKÜRZEL GIBT ES DOPPELT: mit Strg und als BLANKER Buchstabe. Der blanke Weg ist
            ' der schnellere, wenn man ohnehin am Bild arbeitet; der Weg mit Strg bleibt, weil er
            ' seit jeher in den Kürzellisten steht und weil er auch dann noch trägt, wenn eine
            ' Ansicht einmal einen blanken Buchstaben für sich belegt.
            '
            ' Beide gelten NUR ausserhalb von Eingabefeldern, und dafuer reicht die Abfrage auf eine
            ' TextBox nicht: gemeint sind auch die ZAHLENFELDER neben den Reglern und die
            ' Auswahllisten. `IsEditorInputControlFocused` deckt beides ab und fragt zusaetzlich das
            ' fokussierte Element ab - sonst kaeme ein blankes B aus einem Zahlenfeld heraus, dessen
            ' Tastenereignis das Feld gar nicht als Quelle traegt.
            '
            ' Werkzeug- und Bildbefehle sind FerrumPix-spezifisch. Sie bleiben auf
            ' macOS bei Control, damit Command+Q/W/R/I usw. ihre üblichen
            ' System- und Anwendungsbedeutungen behalten.
            Dim isToolShortcut = Not isInputControlFocused AndAlso
                                 (PlatformShortcutService.HasApplicationModifier(e.KeyModifiers) OrElse
                                  e.KeyModifiers = KeyModifiers.None)
            If isToolShortcut Then
                Select Case e.Key
                    Case Key.R
                        ' R ist überall „Bildgröße": in Galerie und Betrachter der Overlay-Dialog,
                        ' hier das Werkzeug mit seinem Panel. Gedreht wird
                        ' mit Strg+Pfeil, das Drehen-Werkzeug braucht das Kürzel also nicht mehr.
                        ' Über den Befehl wie der Knopf: er fragt nach einem offenen Schritt.
                        vm.SetToolCommand.Execute("Resize")
                        e.Handled = True
                    Case Key.T
                        ' SetToolCommand stellt das Werkzeug samt Platzierungsart scharf (derselbe Weg
                        ' wie die Knoepfe) - eine nackte CurrentTool-Zuweisung liesse PendingInsertKind leer.
                        vm.SetToolCommand.Execute("Text")
                        e.Handled = True
                    Case Key.B
                        vm.SetToolCommand.Execute("Brush")
                        e.Handled = True
                    Case Key.M
                        ' „Werkzeug: Einfügen" (Objekte platzieren) - vorher auf Strg+G, das jetzt dem
                        ' Gruppieren gehört.
                        vm.SetToolCommand.Execute("Insert")
                        e.Handled = True
                    Case Key.I
                        ' Bild- und QR-Objekt sind keine eigenen Werkzeuge, sondern Platzierungsarten:
                        ' SetToolCommand stellt dafür das Objekt-Werkzeug samt Art scharf (derselbe Weg
                        ' wie die Knöpfe in der Werkzeugleiste).
                        vm.SetToolCommand.Execute("Image")
                        e.Handled = True
                    Case Key.K
                        ' QR-Code auf K: Q ist in ALLEN Ansichten der Favorit (Fenster-Tunnel),
                        ' und K war das nächstliegende freie Kürzel.
                        vm.SetToolCommand.Execute("QR")
                        e.Handled = True
                    Case Key.E
                        If vm.CurrentTool = EditorTool.Draw Then
                            vm.IsEraserMode = Not vm.IsEraserMode
                            e.Handled = True
                        End If
                    ' Z und F wie im Betrachter, und nur als BLANKE Taste: STRG+Z ist Rueckgaengig.
                    Case Key.Z
                        If e.KeyModifiers = KeyModifiers.None Then
                            ToggleActualZoom(vm)
                            e.Handled = True
                        End If
                    Case Key.F
                        If e.KeyModifiers = KeyModifiers.None Then
                            OnZoomFitClick(Me, New RoutedEventArgs())
                            e.Handled = True
                        End If
                    ' J schaltet die Clipping-Warnung, wie man es aus anderen Entwicklern kennt -
                    ' aber nur dort, wo auch ihr Schalter zu sehen ist (siehe
                    ' IsClippingWarningAvailable). Sonst ginge sie an, ohne dass man sieht, womit
                    ' man sie wieder los wird.
                    Case Key.J
                        If e.KeyModifiers = KeyModifiers.None AndAlso vm.IsClippingWarningAvailable Then
                            vm.ShowClippingWarning = Not vm.ShowClippingWarning
                            e.Handled = True
                        End If
                End Select
                If e.Handled Then Return
            End If

            ' PFEILTASTEN MIT LAUFENDER PIXELAUSWAHL im Untermodus Verschieben: sie bewegen den
            ' INHALT der Auswahl, 1 Bildpunkt, mit SHIFT 10 - derselbe Weg wie ein Zug in der
            ' Auswahl. Vor dem Verschieben des Ausschnitts mit SHIFT+Pfeil, das sonst greifen wuerde,
            ' weil noch keine Ebene markiert ist.
            If (e.KeyModifiers = KeyModifiers.None OrElse e.KeyModifiers = KeyModifiers.Shift) AndAlso
               Not isInputControlFocused AndAlso
               TryNudgeSelectionContent(vm, e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Then
                e.Handled = True
                Return
            End If

            ' SHIFT+PFEIL verschiebt den Ausschnitt, wie im Betrachter - aber nur, wenn nichts
            ' anderes die Pfeile braucht. Ein markiertes Objekt schiebt SHIFT+Pfeil um zehn Pixel
            ' (weiter unten), und dabei bleibt es; ebenso bei Pfad-Entwurf, offener Verzerrung,
            ' Zuschnitt und in Eingabefeldern.
            If e.KeyModifiers = KeyModifiers.Shift AndAlso Not isInputControlFocused AndAlso CanPanWithKeys(vm) Then
                Dim panDirection = ViewerView.PanDirection(e.Key, e.KeyModifiers)
                If panDirection.HasValue Then
                    PanByKeys(panDirection.Value)
                    e.Handled = True
                    Return
                End If
            End If

            ' Ein nicht behandeltes Command/Control-Kürzel darf nicht zusätzlich
            ' als nackte Pfeil- oder Löschtaste wirken.
            If e.KeyModifiers.HasFlag(KeyModifiers.Meta) OrElse
               e.KeyModifiers.HasFlag(KeyModifiers.Control) Then Return

            Select Case e.Key
                    ' Pfeiltasten schieben in BILDPIXELN: 1 Pixel fein, mit Umschalt 10.
                    Case Key.Left
                        If vm.HasSelectedAnnotation AndAlso Not isInputControlFocused Then
                            vm.NudgeSelectedAnnotationPixels(-If(e.KeyModifiers.HasFlag(KeyModifiers.Shift), 10.0, 1.0), 0)
                            e.Handled = True
                        End If
                    Case Key.Right
                        If vm.HasSelectedAnnotation AndAlso Not isInputControlFocused Then
                            vm.NudgeSelectedAnnotationPixels(If(e.KeyModifiers.HasFlag(KeyModifiers.Shift), 10.0, 1.0), 0)
                            e.Handled = True
                        End If
                    Case Key.Up
                        If vm.HasSelectedAnnotation AndAlso Not isInputControlFocused Then
                            vm.NudgeSelectedAnnotationPixels(0, -If(e.KeyModifiers.HasFlag(KeyModifiers.Shift), 10.0, 1.0))
                            e.Handled = True
                        End If
                    Case Key.Down
                        If vm.HasSelectedAnnotation AndAlso Not isInputControlFocused Then
                            vm.NudgeSelectedAnnotationPixels(0, If(e.KeyModifiers.HasFlag(KeyModifiers.Shift), 10.0, 1.0))
                            e.Handled = True
                        End If
                    ' ENTF steht hier nicht: sie haengt am Fenster-Tunnel (MainWindowDeleteKey.vb), und
                    ' was sie trifft, entscheidet ApplyDeleteShortcut im ViewModel.
                    Case Key.Enter, Key.Return
                        ' Eingabe schliesst einen laufenden Pfad-Entwurf OFFEN ab. Geschlossen wird
                        ' er stattdessen mit einem Klick auf seinen ersten Punkt. In einem
                        ' Eingabefeld gehoert die Taste dem Feld.
                        If vm.HasPathDraft AndAlso Not isInputControlFocused Then
                            vm.FinishPathDraft(keep:=True)
                            UpdateSliderLayout()
                            e.Handled = True
                        End If
                    Case Key.Escape
                        ' EIN LAUFENDER MODELLDURCHLAUF und DIE PIPETTE werden hier NICHT behandelt,
                        ' und das ist kein Versehen: beide haengen am Esc-Zweig im Fenster-Tunnel
                        ' (MainWindow.axaml.vb). Der Tunnel feuert vor jedem Handler der Ansicht und
                        ' meldet die Taste als behandelt - hier stuende also toter Code, den der
                        ' naechste Leser fuer die zustaendige Stelle haelt.
                        If vm.HasPathDraft Then
                            ' Ein halb gesetzter Pfad ist Arbeit: Esc verwirft ihn, verlässt aber
                            ' nicht gleich den Editor. Übernommen wird er mit Eingabe.
                            vm.FinishPathDraft(keep:=False)
                            UpdateSliderLayout()
                        ElseIf vm.IsMaskTargetOpen Then
                            ' Eine geöffnete Ebenenmaske besteht aus Zeile PLUS Arbeitsmaske. Nur
                            ' die Zeile abzuwählen ließe das rote Overlay ohne Ziel stehen; Esc
                            ' schließt deshalb beides in einem Schritt.
                            vm.DeselectMaskTarget()
                        ElseIf vm.HasDeselectableTarget Then
                            ' Erst abwaehlen, dann - beim naechsten Esc - verlassen. Vorher fragte
                            ' Esc bei einer frisch gezogenen Maske sofort nach dem Speichern.
                            vm.DeselectCurrentTarget()
                        ElseIf EditorViewModel.IsSelectionScopeTool(vm.CurrentTool) AndAlso vm.HasActiveSelection Then
                            vm.ClearSelection()
                        Else
                            vm.BackToViewerCommand.Execute(Nothing)
                        End If
                        e.Handled = True
                    Case Key.Space
                        If Not isTextInputFocused AndAlso Not _isPanMode Then
                            BeginSpacePan()
                            e.Handled = True
                        End If
                    Case Key.OemOpenBrackets
                        If Not isTextInputFocused Then
                            AdjustActiveToolSize(vm, -1)
                            e.Handled = True
                        End If
                    Case Key.OemCloseBrackets
                        If Not isTextInputFocused Then
                            AdjustActiveToolSize(vm, 1)
                            e.Handled = True
                        End If
            End Select
        End Sub

        Public Shadows Sub OnKeyUp(sender As Object, e As KeyEventArgs)
            If e.Key = Key.Escape Then _escapeCancelledGesture = False
            If e.Key = Key.Space AndAlso _spacePanActive Then
                EndSpacePan()
                e.Handled = True
            End If
        End Sub

        Private Sub BeginSpacePan()
            If _isPanMode Then Return
            _isPanMode = True
            _spacePanActive = True
            Dim btn = Me.FindControl(Of Button)("PanModeButton")
            If btn IsNot Nothing Then btn.Classes.Add("active")
            UpdatePanModeCursor()
        End Sub

        ''' <summary>Ein Knopf der Editoransicht, der den Fokus nur vom Anklicken hat. Mit TAB oder
        ''' den Pfeiltasten erreicht (Avalonia setzt dann :focus-visible) behaelt er die LEERTASTE,
        ''' ebenso in Aufklappern und im Dialog fuer ein neues Bild.</summary>
        Private Function IsButtonFocusedByPointer(source As Object) As Boolean
            Dim button = TryCast(source, Button)
            If button Is Nothing OrElse button.Classes.Contains(":focus-visible") Then Return False
            If TopLevel.GetTopLevel(button) IsNot TopLevel.GetTopLevel(Me) Then Return False
            Return button.FindAncestorOfType(Of NewDocumentDialogOverlayView)() Is Nothing
        End Function

        Private Sub EndSpacePan()
            If Not _spacePanActive Then Return
            _spacePanActive = False
            _isPanMode = False
            Dim btn = Me.FindControl(Of Button)("PanModeButton")
            If btn IsNot Nothing Then btn.Classes.Remove("active")
            UpdatePanModeCursor()
        End Sub

        ''' <summary>Das Fenster, an dessen Deaktivieren der Editor haengt.</summary>
        Private _spacePanWindow As Window

        ''' <summary>Wer mit gehaltener LEERTASTE das Fenster wechselt, laesst sie anderswo los: das
        ''' Hochkommen der Taste kommt hier nie an, und das Verschieben bliebe an.</summary>
        Private Sub OnWindowDeactivatedEndSpacePan(sender As Object, e As EventArgs)
            EndSpacePan()
        End Sub

        ''' <summary>Tasten [ und ] und das Mausrad ueber dem Bild: die Werkzeuggroesse einen Schritt
        ''' groesser oder kleiner.
        '''
        ''' DER SCHRITT WAECHST MIT DER GROESSE, rund zehn Prozent. Mit einem festen Bildpunkt je
        ''' Schritt brauchte der Weg von 20 auf 200 hundertachtzig Tastendruecke oder Rasten
        ''' (Nutzerbefund 0.9.53-1). Unter 5 Bildpunkten bleibt der feine Schritt von 0,2.
        '''
        ''' DER KREIS UNTER DEM ZEIGER ZIEHT SOFORT NACH. Er wurde nur bei einer Mausbewegung neu
        ''' bemessen; beim Tippen stand er still, und die Groesse schien sich nicht zu aendern.</summary>
        Private Sub AdjustActiveToolSize(vm As EditorViewModel, direction As Integer)
            ' Der magische Radierer hat keine Groesse: sein Klick nimmt die ganze Flaeche. Rad und
            ' Tasten stellen dort nichts, sonst wuerde unbemerkt die Groesse der anderen Arten
            ' verstellt.
            If vm.IsMagicEraserMode Then Return
            If vm.CurrentTool = EditorTool.Draw OrElse IsMaskBrushActive(vm) Then
                vm.BrushSize = vm.BrushSize + direction * SizeStep(vm.BrushSize, direction)
            ElseIf vm.CurrentTool = EditorTool.Retouch Then
                vm.RetouchRadius = vm.RetouchRadius + direction * SizeStep(vm.RetouchRadius, direction)
            ElseIf ShowsLiquify(vm) Then
                vm.LiquifySize = vm.LiquifySize + direction * SizeStep(vm.LiquifySize, direction)
            Else
                Return
            End If
            Dim cursorCanvas = Me.FindControl(Of Canvas)("PreviewCanvas")
            If cursorCanvas IsNot Nothing AndAlso _lastBrushCursorPosition.HasValue Then
                UpdateBrushCursorPreview(_lastBrushCursorPosition.Value, GetDisplayedImageRect(cursorCanvas, vm), vm)
            End If
        End Sub

        ''' <summary>Schrittweite der Werkzeuggroesse: zehn Prozent, mindestens ein Bildpunkt, unter 5
        ''' der feine Schritt. Beim Verkleinern zaehlt die Groesse NACH dem Schritt, sonst kaeme man
        ''' auf einem anderen Weg zurueck, als man hinaufgegangen ist.</summary>
        Friend Shared Function SizeStep(size As Double, direction As Integer) As Double
            Dim basis = If(direction < 0, size / 1.1, size)
            If basis < 5 Then Return 0.2
            Return Math.Max(1.0, Math.Round(basis * 0.1))
        End Function

    End Class

End Namespace
