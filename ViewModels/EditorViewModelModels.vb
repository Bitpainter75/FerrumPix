Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.IO
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Input
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumPix.Controls
Imports SkiaSharp
Imports ReactiveUI
Imports FerrumPix.Services
Imports FerrumPix.Models

Namespace ViewModels

    ''' <summary>Die modellgestuetzten Werkzeuge: Tiefen-Unschaerfe, Maske nach Tiefe und
    ''' Objektauswahl. Sie teilen dieselbe Bauform - das Modell laeuft EINMAL je Bild, sein Ergebnis
    ''' wird gemerkt, und die Regler rechnen daraus nur noch die Maske nach.
    '''
    ''' Vierte Scheibe der Dateiaufteilung (2026-08-04), Regeln wie in
    ''' <c>ViewModels/EditorViewModelMask.vb</c>. Hier war die Lambda-Falle besonders dicht: die
    ''' Modellwege rufen ihre Arbeit ueber mehrzeilige Sub- und Function-Ausdruecke auf, deren Ende
    ''' beim Zaehlen wie das Ende der Methode aussieht. Blockgrenzen kommen deshalb aus der
    ''' EINRUECKUNG der Klassenebene, nicht aus dem ersten passenden End.</summary>
    Partial Public Class EditorViewModel

        ' ── Bestand der Modelle ─────────────────────────────────────────────────

        ''' <summary>Meldet ALLE Eigenschaften neu, die davon abhaengen, ob eine Modelldatei
        ''' vorliegt. Angemeldet am Bestandsereignis des Modelldienstes, siehe dort.
        '''
        ''' Der Grund fuer die Sammelmethode: die Verfuegbarkeiten sind reine Nur-Lese-Sichten auf
        ''' den Dateibestand und haben kein eigenes Feld, das sich beim Setzen meldet. Wird ein
        ''' Modell im laufenden Programm geladen, aendert sich ihr Wert also, ohne dass es jemand
        ''' erfaehrt - die Regler blieben grau, bis das Programm neu startete. Sie stehen ALLE hier,
        ''' und nicht je Werkzeug verstreut: wer ein Modell hinzufuegt, uebersieht sonst genau die
        ''' eine Zeile, die den Knopf wieder aufweckt.
        '''
        ''' Die Hinweise gehoeren mit dazu. Sie kippen am selben Bestand von "dafuer fehlt eine
        ''' Modelldatei" auf die Beschreibung der Funktion; ohne Meldung stuende am nun bedienbaren
        ''' Regler weiter der Satz, die Datei fehle.</summary>
        Public Sub RefreshModelAvailability()
            ' Das Ereignis kommt aus dem Hintergrund - der Download laeuft dort.
            If Not Dispatcher.UIThread.CheckAccess() Then
                Dispatcher.UIThread.Post(Sub() RefreshModelAvailability())
                Return
            End If
            For Each name In {NameOf(IsBokehAvailable), NameOf(BokehHint), NameOf(FogHint),
                              NameOf(IsDepthMaskAvailable), NameOf(DepthMaskHint),
                              NameOf(IsSubjectMaskAvailable), NameOf(SubjectMaskHint),
                              NameOf(IsSalientSubjectAvailable), NameOf(CanUseFineObjectEdge), NameOf(FineObjectEdgeHint),
                              NameOf(IsObjectRemovalAvailable), NameOf(CanRemoveObject), NameOf(RemoveObjectHint),
                              NameOf(CanRequestModels), NameOf(CanRequestObjectRemoval),
                              NameOf(CanDenoiseWithModel), NameOf(DenoiseWithModelHint),
                              NameOf(IsModelDenoiseOffered), NameOf(ModelDenoiseUnavailableText),
                              NameOf(IsUpscaleWithModelAvailable), NameOf(UpscaleModelOptions),
                              NameOf(UpscaleModelLabel), NameOf(UpscaleModelHint),
                              NameOf(UpscaleTargetText), NameOf(CanUpscaleWithModel),
                              NameOf(UpscaleWithModelHint)}
                Me.RaisePropertyChanged(name)
            Next
        End Sub

        ' ── Tiefen-Unschaerfe ───────────────────────────────────────────────────
        '
        ' Wird GEBACKEN, wie die Gitterverzerrung und aus demselben Grund: sie braucht die
        ' Tiefenkarte, und die ist eine Modellausgabe, kein Rezeptwert. Sie in die Kette zu haengen
        ' hiesse, bei jedem Render das Modell zu fragen. Bis zum Anwenden ist sie eine Vorschau.

        Private _bokehVon As Double = 70.0
        Private _bokehBis As Double = 100.0
        ' Start 0 wie beim Zuruecksetzen (ResetBokeh) und beim Doppelklick: mit 40 galt das
        ' Werkzeug schon beim Oeffnen als geaendert, und "Anwenden" war bereit, ohne dass man
        ' etwas getan hatte.
        Private _bokehStaerke As Double = 0.0
        Private _bokehUebergang As Double = 25.0
        Private _bokehLichter As Double = 60.0

        Public ReadOnly Property IsBokehAvailable As Boolean
            Get
                Return DepthMapService.Available
            End Get
        End Property

        ''' <summary>Untere Grenze des scharfen Bandes. 0 ist am weitesten weg.
        '''
        ''' Zwei Grenzen statt einer Ebene mit Breite: eine echte Schaerfentiefe reicht nach hinten
        ''' weiter als nach vorn, und das laesst sich nur so einstellen.</summary>
        Public Property BokehFrom As Double
            Get
                Return _bokehVon
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_bokehVon - v) < 0.0001 Then Return
                _bokehVon = v
                ' Die Grenzen schieben einander, statt sich zu kreuzen - eine untere Grenze ueber
                ' der oberen ist kein Band, sondern ein Zustand, den man nicht meinen kann.
                If _bokehVon > _bokehBis Then
                    _bokehBis = _bokehVon
                    Me.RaisePropertyChanged(NameOf(BokehTo))
                End If
                Me.RaisePropertyChanged(NameOf(BokehFrom))
                ScheduleBokehPreview()
            End Set
        End Property

        ''' <summary>Obere Grenze des scharfen Bandes. 100 ist am naechsten.</summary>
        Public Property BokehTo As Double
            Get
                Return _bokehBis
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_bokehBis - v) < 0.0001 Then Return
                _bokehBis = v
                If _bokehBis < _bokehVon Then
                    _bokehVon = _bokehBis
                    Me.RaisePropertyChanged(NameOf(BokehFrom))
                End If
                Me.RaisePropertyChanged(NameOf(BokehTo))
                ScheduleBokehPreview()
            End Set
        End Property

        ''' <summary>Wie stark die Unschaerfe am fernsten Punkt wird.</summary>
        Public Property BokehStrength As Double
            Get
                Return _bokehStaerke
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_bokehStaerke - v) < 0.0001 Then Return
                _bokehStaerke = v
                Me.RaisePropertyChanged(NameOf(BokehStrength))
                Me.RaisePropertyChanged(NameOf(HasBokehChanges))
                ScheduleBokehPreview()
            End Set
        End Property

        ''' <summary>Wie breit die Schaerfeebene ist: klein ergibt einen schmalen scharfen Bereich,
        ''' gross einen breiten.</summary>
        Public Property BokehTransition As Double
            Get
                Return _bokehUebergang
            End Get
            Set(value As Double)
                Dim v = Math.Max(1.0, Math.Min(100.0, value))
                If Math.Abs(_bokehUebergang - v) < 0.0001 Then Return
                _bokehUebergang = v
                Me.RaisePropertyChanged(NameOf(BokehTransition))
                ScheduleBokehPreview()
            End Set
        End Property

        ''' <summary>Wie stark Lichtpunkte als leuchtende Scheiben erhalten bleiben, statt sich
        ''' zu einem matten Fleck zu mitteln.</summary>
        Public Property BokehHighlights As Double
            Get
                Return _bokehLichter
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_bokehLichter - v) < 0.0001 Then Return
                _bokehLichter = v
                Me.RaisePropertyChanged(NameOf(BokehHighlights))
                ScheduleBokehPreview()
            End Set
        End Property

        Public ReadOnly Property HasBokehChanges As Boolean
            Get
                Return _bokehStaerke > 0.01
            End Get
        End Property

        ''' <summary>Die Gruppe auf ihren Ausgangsstand zurueck. Das Backen kann das nicht
        ''' zuruecknehmen - dafuer ist der Schritt zurueck da.</summary>
        Public Sub ResetBokeh()
            _bokehVon = 70.0
            _bokehBis = 100.0
            _bokehStaerke = 0.0
            _bokehUebergang = 25.0
            _bokehLichter = 60.0
            DisposeBokehPreview()
            For Each n In {NameOf(BokehFrom), NameOf(BokehTo), NameOf(BokehStrength), NameOf(BokehTransition),
                           NameOf(BokehHighlights), NameOf(HasBokehChanges)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        ' ── Live-Vorschau der Tiefen-Unschaerfe ─────────────────────────────────
        '
        ' Gleiche Bauform wie bei der Gitterverzerrung und aus demselben Grund: die Wirkung wird erst
        ' beim Anwenden in die Pixel gerechnet, aber ohne Vorschau stellt man drei Regler blind ein.
        '
        ' Gerechnet wird auf einer VERKLEINERTEN Kopie des Anzeigebildes ohne Objekte. Die Unschaerfe
        ' faltet je Stufe ueber die ganze Flaeche; in voller Groesse waere das je Reglerschritt zu
        ' teuer, und fuer die Beurteilung von Lage und Staerke reicht die kleine Fassung. Die Anzeige
        ' zieht sie ohnehin auf den Bildbereich.

        ''' <summary>Laengste Kante der Vorschaukopie.</summary>
        Private Const BokehPreviewEdge As Integer = 900

        Private _bokehVorschauBasis As SKBitmap
        ''' <summary>Dasselbe Bild wie <see cref="_bokehVorschauBasis"/>, aber in Buehnengroesse. Der
        ''' Nebel rechnet seine Vorschau darauf (eine Mischung je Punkt, auch in voller Groesse nur
        ''' wenige Dutzend Millisekunden), die Tiefen-Unschaerfe ihre Nachrechnung nach der Pause.
        ''' Mit 900 Punkten auf die Buehne gezogen wirkte die Vorschau auf einem grossen Schirm
        ''' sofort matschig. Haengt am selben Schluessel wie die kleine Kopie.</summary>
        Private _depthPreviewFull As SKBitmap
        Private _bokehVorschauSchluessel As String = ""
        Private _bokehVorschauLauf As Integer = 0
        ''' <summary>Bricht die Nachrechnung der Tiefen-Unschaerfe in voller Groesse ab, sobald der
        ''' Regler sich wieder bewegt oder die Vorschau verschwindet.</summary>
        Private _bokehRefineCancel As CancellationTokenSource
        ''' Wie lange nach der letzten Reglerbewegung die Tiefen-Unschaerfe in voller Groesse
        ''' nachgerechnet wird. Die kleine Vorschau steht dann schon; die volle kostet am Buehnenbild
        ''' einige hundert Millisekunden und soll nicht zwischen zwei Reglerschritte fallen.
        Private Const BokehRefineDelayMs As Integer = 500

        Public Sub DisposeBokehPreview()
            If String.Equals(_vorschauQuelle, "Bokeh", StringComparison.Ordinal) Then
                ToolPreviewImage = Nothing
                _vorschauQuelle = ""
            End If
            CancelBokehRefine()
            _bokehVorschauBasis?.Dispose()
            _bokehVorschauBasis = Nothing
            _depthPreviewFull?.Dispose()
            _depthPreviewFull = Nothing
            _bokehVorschauSchluessel = ""
            ' Ein noch laufender Anlauf darf sein Ergebnis nicht mehr einhaengen.
            _bokehVorschauLauf += 1
        End Sub

        Private Sub CancelBokehRefine()
            _bokehRefineCancel?.Cancel()
            _bokehRefineCancel?.Dispose()
            _bokehRefineCancel = Nothing
        End Sub

        ''' <summary>Legt die Ebenen ueber eine Vorschau von Nebel oder Tiefen-Unschaerfe. Beide
        ''' rechnen auf dem Foto OHNE Ebenen (die Tiefe gehoert dem Foto, siehe
        ''' RecipeWithoutObjects), und beim Anwenden wirken sie auch nur aufs Foto: die Ebenen liegen
        ''' danach unveraendert darueber. Ohne sie verschwanden Text und Bilder, solange die
        ''' Vorschau stand. Gibt das Ergebnis zurueck und raeumt <paramref name="photo"/> weg, wenn
        ''' ein neues Bild entsteht.</summary>
        Private Shared Function WithObjectsOnTop(photo As SKBitmap, objectRecipe As ImageAdjustments) As SKBitmap
            If photo Is Nothing OrElse objectRecipe Is Nothing Then Return photo
            Dim composed = ImageProcessor.ApplyAnnotationsForPreview(photo, objectRecipe)
            If composed Is Nothing Then Return photo
            If Not Object.ReferenceEquals(composed, photo) Then photo.Dispose()
            Return composed
        End Function

        ''' <summary>Nach einer Reglerbewegung eine neue Vorschau anstossen.
        '''
        ''' Mit Wartezeit: waehrend man am Regler zieht, kommen Dutzende Aenderungen, und jede eine
        ''' Faltung ueber das ganze Bild zu starten hiesse, dass die Anzeige immer der Maus
        ''' hinterherhinkt. Es zaehlt nur der zuletzt angestossene Lauf.</summary>
        Private Sub ScheduleBokehPreview()
            If Not IsBokehAvailable Then
                RequestDepthForPreview(LocalizationService.T("Tiefen-Unschärfe"), AddressOf ResetBokeh, AddressOf ScheduleBokehPreview)
                Return
            End If
            CancelBokehRefine()
            _bokehVorschauLauf += 1
            Dim pass = _bokehVorschauLauf
            Dim ignoriert = RedrawBokehPreview(pass)
        End Sub

        Private Async Function RedrawBokehPreview(pass As Integer) As Task
            Await Task.Delay(220)
            If pass <> _bokehVorschauLauf Then Return
            If Not IsBokehAvailable OrElse String.IsNullOrWhiteSpace(_currentImagePath) Then Return

            If Not HasBokehChanges Then
                DisposeBokehPreview()
                Return
            End If

            Await _depthGate.WaitAsync()
            Try
                If pass <> _bokehVorschauLauf Then Return
                If Not Await PrepareBokehBase() Then Return
                If pass <> _bokehVorschauLauf Then Return

                Dim basis = _bokehVorschauBasis
                Dim map = _depthMap
                If basis Is Nothing OrElse map Is Nothing Then Return
                Dim from = _bokehVon, bis = _bokehBis
                Dim strength = _bokehStaerke, uebergang = _bokehUebergang
                Dim lichter = _bokehLichter
                Dim objectRecipe = GetCurrentAdjustments()

                SetPreviewBusy(True)
                Dim blurredPreview As Bitmap
                Try
                    blurredPreview = Await Task.Run(
                    Function() As Bitmap
                        ' Null Ecken: die Scheibe ist immer rund, eine Wahl der Form gibt es nicht.
                        Dim unscharf = DepthMapService.DepthBlur(basis, map, from, bis,
                                                                 strength, uebergang, 0, lichter)
                        If unscharf Is Nothing Then Return Nothing
                        ' Nur die Vorschau: direkte Zeilenkopie statt PNG-Rundlauf.
                        ' Ohne Kopie: WithObjectsOnTop und NormalizePreviewBase geben ihr Eingangsbild
                        ' selbst frei, wenn sie ein neues liefern; der eine Using gibt das letzte frei.
                        Using norm = NormalizePreviewBase(WithObjectsOnTop(unscharf, objectRecipe))
                            Return ImageOrientationService.ToAvaloniaBitmapFast(norm)
                        End Using
                    End Function)
                Finally
                    SetPreviewBusy(False)
                End Try

                If blurredPreview Is Nothing Then Return
                If pass <> _bokehVorschauLauf Then
                    blurredPreview.Dispose()
                    Return
                End If
                ToolPreviewImage = blurredPreview
                _vorschauQuelle = "Bokeh"
            Catch ex As Exception
                DiagnosticLogService.LogAlways("BokehVorschau", ex.Message)
                DisposeBokehPreview()
                Return
            Finally
                _depthGate.Release()
            End Try
            Dim ignoriert = RefineBokehPreview(pass)
        End Function

        ''' <summary>Die Tiefen-Unschaerfe nach der Pause in Buehnengroesse nachrechnen und die kleine
        ''' Vorschau damit ersetzen. Die 900-Punkte-Fassung bleibt fuer das Ziehen am Regler, weil
        ''' die Unschaerfe teuer ist; ohne Nachrechnung blieb sie bis zum Anwenden stehen und wirkte
        ''' auf einem grossen Schirm matschig. Eine neue Reglerbewegung bricht die Rechnung ab
        ''' (_bokehRefineCancel) und verwirft ihr Ergebnis (der Lauf ist dann ein anderer).</summary>
        Private Async Function RefineBokehPreview(pass As Integer) As Task
            CancelBokehRefine()
            Dim cts As New CancellationTokenSource()
            _bokehRefineCancel = cts
            Dim token = cts.Token
            Try
                Await Task.Delay(BokehRefineDelayMs, token)
            Catch ex As OperationCanceledException
                Return
            End Try
            If pass <> _bokehVorschauLauf OrElse token.IsCancellationRequested Then Return

            Await _depthGate.WaitAsync()
            Try
                If pass <> _bokehVorschauLauf OrElse token.IsCancellationRequested Then Return
                If _depthPreviewFull Is Nothing OrElse _depthMap Is Nothing Then Return
                ' Eigene Kopien: ein Aufraeumen der Vorschau wartet nicht auf das Gate.
                Dim basis = ImageProcessor.CopyBitmap(_depthPreviewFull)
                Dim map = ImageProcessor.CopyBitmap(_depthMap)
                Dim from = _bokehVon, bis = _bokehBis
                Dim strength = _bokehStaerke, uebergang = _bokehUebergang
                Dim lichter = _bokehLichter
                Dim objectRecipe = GetCurrentAdjustments()

                SetPreviewBusy(True)
                Dim fullPreview As Bitmap = Nothing
                Try
                    fullPreview = Await Task.Run(
                    Function() As Bitmap
                        Try
                            Dim unscharf = DepthMapService.DepthBlur(basis, map, from, bis,
                                                                     strength, uebergang, 0, lichter, token)
                            If unscharf Is Nothing Then Return Nothing
                            Using norm = NormalizePreviewBase(WithObjectsOnTop(unscharf, objectRecipe))
                                Return ImageOrientationService.ToAvaloniaBitmapFast(norm)
                            End Using
                        Finally
                            basis.Dispose()
                            map.Dispose()
                        End Try
                    End Function)
                Catch ex As OperationCanceledException
                    Return
                Finally
                    SetPreviewBusy(False)
                End Try

                If fullPreview Is Nothing Then Return
                If pass <> _bokehVorschauLauf OrElse token.IsCancellationRequested OrElse
                   Not String.Equals(_vorschauQuelle, "Bokeh", StringComparison.Ordinal) Then
                    fullPreview.Dispose()
                    Return
                End If
                ToolPreviewImage = fullPreview
            Catch ex As Exception
                DiagnosticLogService.LogAlways("BokehVorschau", "volle Groesse: " & ex.Message)
            Finally
                _depthGate.Release()
            End Try
        End Function

        ''' <summary>Die verkleinerte Kopie und die Tiefenkarte fuer den aktuellen Bildstand.
        ''' Beide haengen am selben Schluessel: aendert sich das Rezept, gelten beide nicht mehr.
        ''' Der Aufrufer haelt <c>_depthGate</c>.</summary>
        Private Async Function PrepareBokehBase() As Task(Of Boolean)
            Dim size = GetAnnotationDisplayPixelSize()
            If size.Width <= 0 OrElse size.Height <= 0 Then Return False
            Dim rezept = RecipeWithoutObjects()
            If rezept Is Nothing Then Return False
            Dim key = String.Join("|", _currentImagePath, size.Width, size.Height,
                                         ImageProcessor.ComputeBaseKey(rezept))
            If _bokehVorschauBasis IsNot Nothing AndAlso _depthPreviewFull IsNot Nothing AndAlso _depthMap IsNot Nothing AndAlso
               String.Equals(_bokehVorschauSchluessel, key, StringComparison.Ordinal) AndAlso
               String.Equals(_depthKey, key, StringComparison.Ordinal) Then
                Return True
            End If
            ' Die volle Kopie in Buehnengroesse: so gross wie die Szene, die sie auf der Buehne ersetzt.
            Dim scene = GetCurrentScenePixelSize()
            Dim fullEdge = Math.Max(BokehPreviewEdge, Math.Max(scene.Width, scene.Height))

            _depthRunning = True
            Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
            StatusText = LocalizationService.T("Tiefe wird berechnet…")
                SetBusyReason(LocalizationService.T("Tiefe wird berechnet"))
            Dim sourcePath = RenderSourcePath
            Dim workingImage = CloneWorkingFullForRender()
            Dim needsMap = _depthMap Is Nothing OrElse
                               Not String.Equals(_depthKey, key, StringComparison.Ordinal)
            Dim paar As Tuple(Of SKBitmap, SKBitmap, SKBitmap) = Nothing
            Try
                paar = Await Task.Run(
                    Function()
                        Using fertig = ImageProcessor.RenderDisplayImage(sourcePath, rezept, workingImage)
                            If fertig Is Nothing Then Return Nothing
                            ' EIN Render fuer alles: die Tiefenkarte und die Vorschaukopien kommen aus
                            ' demselben Bild, sonst passten sie im Zweifel nicht zusammen.
                            Dim k As SKBitmap = Nothing
                            If needsMap Then k = DepthMapService.Compute(fertig)
                            Return Tuple.Create(ScaledDownCopy(fertig, BokehPreviewEdge), k, ScaledDownCopy(fertig, fullEdge))
                        End Using
                    End Function)
            Finally
                _depthRunning = False
                Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
            End Try

            If paar Is Nothing OrElse paar.Item1 Is Nothing OrElse paar.Item3 Is Nothing Then
                paar?.Item1?.Dispose()
                paar?.Item2?.Dispose()
                paar?.Item3?.Dispose()
                StatusText = LocalizationService.T("Tiefe konnte nicht berechnet werden")
                Return False
            End If
            If needsMap Then
                If paar.Item2 Is Nothing Then
                    paar.Item1.Dispose()
                    paar.Item3.Dispose()
                    StatusText = LocalizationService.T("Tiefe konnte nicht berechnet werden")
                    Return False
                End If
                _depthMap?.Dispose()
                _depthMap = paar.Item2
                _depthKey = key
            End If
            _bokehVorschauBasis?.Dispose()
            _bokehVorschauBasis = paar.Item1
            _depthPreviewFull?.Dispose()
            _depthPreviewFull = paar.Item3
            _bokehVorschauSchluessel = key
            StatusText = ""
            Return True
        End Function

        ''' <summary>Begrenzt eine bildgroße Maske auf die Ebene des Bauplans. Ohne Bauplan bleibt sie
        ''' unverändert und True; False heißt, auf der Ebene bleibt nichts. Läuft im Worker (hier
        ''' wird das Ebenenbild dekodiert), <paramref name="bounds"/> ist danach die neue Hülle.</summary>
        Private Shared Function ConfineToPlan(mask As SKBitmap, plan As AnnotationConfinePlan,
                                              ByRef bounds As SKRectI) As Boolean
            If mask Is Nothing Then Return False
            If plan Is Nothing Then Return True
            Using confine = BuildAnnotationConfineMask(plan)
                Return ImageProcessor.ConfineMaskToCoverage(mask, plan.Rect, confine, bounds)
            End Using
        End Function

        ''' <summary>Das aktuelle Rezept OHNE die eingefuegten Ebenen.
        '''
        ''' Fuer alles, was mit Tiefe zu tun hat, ist das die richtige Vorlage. Ein aufgeklebtes
        ''' Objekt hat keine Entfernung - das Modell wuerde ihm eine andichten, und die Unschaerfe
        ''' liefe darum herum, statt es zu treffen. In der Vorschau kommt hinzu: die Objekte werden
        ''' beim Anwenden ohnehin nicht mitgerechnet, und scharf ueber einem verwischten Hintergrund
        ''' zeigten sie etwas, das nachher anders aussieht.</summary>
        Private Function RecipeWithoutObjects() As ImageAdjustments
            Dim rezept = GetCurrentAdjustments()
            If rezept Is Nothing Then Return Nothing
            rezept.Annotations = New List(Of ImageAnnotation)()
            Return rezept
        End Function

        ''' <summary>Eine Kopie, deren laengste Kante hoechstens <paramref name="edge"/> misst.
        ''' Ist das Bild schon kleiner, wird es nur kopiert, nicht hochgezogen.</summary>
        Private Shared Function ScaledDownCopy(source As SKBitmap, edge As Integer) As SKBitmap
            If source Is Nothing OrElse source.Width <= 0 OrElse source.Height <= 0 Then Return Nothing
            Dim f = Math.Min(1.0, edge / CDbl(Math.Max(source.Width, source.Height)))
            Dim w = Math.Max(1, CInt(Math.Round(source.Width * f)))
            Dim h = Math.Max(1, CInt(Math.Round(source.Height * f)))
            Dim target = New SKBitmap(w, h, source.ColorType, source.AlphaType)
            If Not ImageProcessor.ScalePixelsFast(source, target, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) Then
                target.Dispose()
                Return Nothing
            End If
            Return target
        End Function

        ''' <summary>Die Tiefen-Unschaerfe ins Arbeitsbild backen. Ab hier ist sie Teil der Pixel.</summary>
        Public Async Function ApplyBokeh() As Task
            If Not DepthMapService.Available OrElse Not HasBokehChanges Then Return
            If _workingImage Is Nothing OrElse Not _workingImage.IsInitialized Then Return

            Await _depthGate.WaitAsync()
            ' Sobald der Commit unterwegs ist, gehoeren Abbruchkreuz und Gate IHM - siehe unten.
            Dim commitEnqueued = False
            Try
                ' Dieselbe Abbruchmarke wie Entrauschen und Objektentfernen: die Tiefenkarte kann
                ' zwar einen laufenden ONNX-Aufruf nicht mitten darin unterbrechen, aber danach
                ' und in jedem Blur-Schritt wird sie gelesen. Ein abgebrochener Lauf darf nie
                ' auch nur einen Teil ins Arbeitsbild schreiben.
                Dim cancel = BeginCancellableBusy()
                _depthRunning = True
                Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
                StatusText = LocalizationService.T("Tiefe wird berechnet…")
                SetBusyReason(LocalizationService.T("Tiefe wird berechnet"))
                Dim sourcePath = RenderSourcePath
                Dim rezept = RecipeWithoutObjects()
                Dim workingImage = CloneWorkingFullForRender()
                Dim map As SKBitmap = Nothing
                Try
                    map = Await Task.Run(
                        Function()
                            Using fertig = ImageProcessor.RenderDisplayImage(sourcePath, rezept, workingImage)
                                If fertig Is Nothing Then Return Nothing
                                Return DepthMapService.Compute(fertig, cancel)
                            End Using
                        End Function)
                Finally
                    _depthRunning = False
                    Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
                End Try
                If map Is Nothing Then
                    Dim cancelled = BusyWasCancelled()
                    EndCancellableBusy()
                    StatusText = LocalizationService.T(If(cancelled,
                                                          "Tiefenunschärfe abgebrochen - das Bild ist unverändert",
                                                          "Tiefe konnte nicht berechnet werden"))
                    Return
                End If

                If cancel.IsCancellationRequested Then
                    map.Dispose()
                    EndCancellableBusy()
                    StatusText = LocalizationService.T("Tiefenunschärfe abgebrochen - das Bild ist unverändert")
                    Return
                End If

                Dim from = _bokehVon, bis = _bokehBis
                Dim strength = _bokehStaerke, uebergang = _bokehUebergang
                Dim lichter = _bokehLichter
                PushUndo(LocalizationService.T("Bokeh"))
                ' Der Schritt zurueck merkt sich nur das Rezept - der Flicken traegt die PIXEL.
                Dim undoItem = _lastPushedUndoEntry
                Dim bokehApplied = False
                StatusText = LocalizationService.T("Unschärfe wird angewendet…")
                SetBusyReason(LocalizationService.T("Unschärfe wird angewendet"))
                EnqueueWorkingCommit(
                    Function()
                        Return _workingImage.CommitRegion(New SKRectI(0, 0, _workingImage.FullWidth, _workingImage.FullHeight),
                            Sub(full)
                                Using unscharf = DepthMapService.DepthBlur(full, map, from, bis,
                                                                                    strength, uebergang, 0, lichter, cancel)
                                    If unscharf Is Nothing Then
                                        cancel.ThrowIfCancellationRequested()
                                        Return
                                    End If
                                    cancel.ThrowIfCancellationRequested()
                                    Using canvas = New SKCanvas(full)
                                        canvas.Clear(SKColors.Transparent)
                                        Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                                            canvas.DrawBitmap(unscharf, 0, 0, paint)
                                        End Using
                                        ' Erst NACH dem Zeichnen: nur dann stehen die Pixel wirklich
                                        ' im Arbeitsbild, und nur dann darf der Abschluss unten den
                                        ' Vorgang als gelungen melden.
                                        bokehApplied = True
                                    End Using
                                End Using
                            End Sub)
                    End Function,
                    Sub(patch)
                        map.Dispose()
                        Dim cancelled = BusyWasCancelled()
                        EndCancellableBusy()
                        If cancelled Then
                            StatusText = LocalizationService.T("Tiefenunschärfe abgebrochen - das Bild ist unverändert")
                            Return
                        End If
                        If patch Is Nothing OrElse Not bokehApplied Then
                            StatusText = LocalizationService.T("Unschärfe fehlgeschlagen")
                            Return
                        End If
                        If undoItem IsNot Nothing Then undoItem.Patch = patch
                        BokehStrength = 0
                        DisposeBokehPreview()
                        StatusText = LocalizationService.T("Unschärfe angewendet")
                        SchedulePreviewUpdate()
                    End Sub,
                    onAlwaysUi:=Sub()
                                    ' ERST HIER, nicht beim Einreihen. EnqueueWorkingCommit kehrt
                                    ' sofort zurueck, der Blur laeuft danach noch. Lag das Aufraeumen
                                    ' im Finally unten, verschwand das Abbruchkreuz sofort, der Token
                                    ' war ueber RequestBusyCancel nicht mehr erreichbar, und
                                    ' BusyWasCancelled im Abschluss lieferte zwangslaeufig False -
                                    ' die Tiefenunschaerfe war waehrend ihres teuersten Teils gar
                                    ' nicht mehr abbrechbar (Reviewbefund 2026-08-28). Das Gate wurde
                                    ' aus demselben Grund zu frueh frei, und zwar schon vorher.
                                    ' onAlwaysUi laeuft auch, wenn der Commit verfaellt - sonst
                                    ' bliebe die Sperre fuer immer zu.
                                    EndCancellableBusy()
                                    _depthGate.Release()
                                End Sub)
                commitEnqueued = True
            Catch ex As OperationCanceledException
                ' Ein Abbruch ist kein Fehler und soll auch nicht als einer aus dieser Methode
                ' herausfliegen: sie laeuft als Task, und dort wuerde niemand ihn lesen.
                StatusText = LocalizationService.T("Tiefenunschärfe abgebrochen - das Bild ist unverändert")
            Finally
                ' NUR wenn der Commit gar nicht erst eingereiht wurde. Ist er unterwegs, gehoert das
                ' Aufraeumen ihm - siehe onAlwaysUi oben. Ohne diese Weiche liefe beides doppelt:
                ' EndCancellableBusy vertraegt das, ein zweites Release des Gates aber nicht.
                If Not commitEnqueued Then
                    EndCancellableBusy()
                    _depthGate.Release()
                End If
            End Try
        End Function

        ' ── Nebel nach Tiefe ────────────────────────────────────────────────────
        '
        ' Bauform wie die Tiefen-Unschaerfe darueber, aus demselben Grund gebacken: er braucht die
        ' Tiefenkarte. Vorschau und Tiefenkarte teilen beide Werkzeuge (PrepareBokehBase), die
        ' Begruendungen fuer Gate, Abbruch und Aufraeumen stehen bei ApplyBokeh.

        Private Const FogDefaultColor As String = "#FFD5DCE3"
        Private _fogDensity As Double = 0.0
        Private _fogNear As Double = 100.0
        Private _fogFar As Double = 0.0
        Private _fogForeground As Double = 0.0
        Private _fogColor As String = FogDefaultColor
        Private _fogPreviewPass As Integer = 0
        Private _applyFogCommand As ICommand
        Private _resetFogCommand As ICommand

        ''' <summary>Wie dicht der Nebel am fernsten Punkt wird. 0 ist aus.</summary>
        Public Property FogDensity As Double
            Get
                Return _fogDensity
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_fogDensity - v) < 0.0001 Then Return
                _fogDensity = v
                Me.RaisePropertyChanged(NameOf(FogDensity))
                Me.RaisePropertyChanged(NameOf(HasFogChanges))
                ScheduleFogPreview()
            End Set
        End Property

        ''' <summary>Wie viel Nebel schon am naechsten Punkt liegt, als Anteil der Dichte. 0 laesst
        ''' den Vordergrund klar; der Anstieg zwischen Beginn und voller Dichte laeuft darueber
        ''' (DepthMapService.DepthFog).</summary>
        Public Property FogForeground As Double
            Get
                Return _fogForeground
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_fogForeground - v) < 0.0001 Then Return
                _fogForeground = v
                Me.RaisePropertyChanged(NameOf(FogForeground))
                ScheduleFogPreview()
            End Set
        End Property

        ''' <summary>Ab dieser Entfernung beginnt der Nebel, gezaehlt zwischen naechstem (100) und
        ''' fernstem Punkt (0) der Tiefenkarte. Ab Werk 100: der Nebel waechst gleich hinter dem
        ''' naechsten Punkt mit der Entfernung, der naechste Punkt selbst bleibt klar; was vor ihm
        ''' liegen soll, stellt FogForeground ein (DepthMapService.DepthFog).</summary>
        Public Property FogNear As Double
            Get
                Return _fogNear
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_fogNear - v) < 0.0001 Then Return
                _fogNear = v
                ' Die Grenzen schieben einander wie bei der Tiefen-Unschaerfe.
                If _fogFar > _fogNear Then
                    _fogFar = _fogNear
                    Me.RaisePropertyChanged(NameOf(FogFar))
                End If
                Me.RaisePropertyChanged(NameOf(FogNear))
                ScheduleFogPreview()
            End Set
        End Property

        ''' <summary>Ab dieser Entfernung liegt die volle Dichte. 0 ist am weitesten weg.</summary>
        Public Property FogFar As Double
            Get
                Return _fogFar
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_fogFar - v) < 0.0001 Then Return
                _fogFar = v
                If _fogNear < _fogFar Then
                    _fogNear = _fogFar
                    Me.RaisePropertyChanged(NameOf(FogNear))
                End If
                Me.RaisePropertyChanged(NameOf(FogFar))
                ScheduleFogPreview()
            End Set
        End Property

        Public Property FogColorValue As Avalonia.Media.Color
            Get
                Return ParseAvaloniaColorOrDefault(_fogColor, Avalonia.Media.Color.Parse(FogDefaultColor))
            End Get
            Set(value As Avalonia.Media.Color)
                Dim text = ColorToHex(value)
                If String.Equals(_fogColor, text, StringComparison.OrdinalIgnoreCase) Then Return
                _fogColor = text
                Me.RaisePropertyChanged(NameOf(FogColorValue))
                ScheduleFogPreview()
            End Set
        End Property

        Public ReadOnly Property HasFogChanges As Boolean
            Get
                Return _fogDensity > 0.01
            End Get
        End Property

        Public ReadOnly Property FogHint As String
            Get
                If Not DepthMapService.Available Then Return MissingModelHint
                Return LocalizationService.T("Der Nebel kommt je Bildpunkt aus seiner Entfernung.")
            End Get
        End Property

        Public ReadOnly Property ApplyFogCommand As ICommand
            Get
                If _applyFogCommand Is Nothing Then
                    _applyFogCommand = ReactiveCommand.Create(Sub()
                                                                  Dim ignoriert = ApplyFogWithModelAsync()
                                                              End Sub)
                End If
                Return _applyFogCommand
            End Get
        End Property

        Public ReadOnly Property ResetFogCommand As ICommand
            Get
                If _resetFogCommand Is Nothing Then _resetFogCommand = ReactiveCommand.Create(Sub() ResetFog())
                Return _resetFogCommand
            End Get
        End Property

        ''' <summary>Die Gruppe auf ihren Ausgangsstand. Ein gebackener Nebel bleibt, dafuer ist der
        ''' Schritt zurueck da.</summary>
        Public Sub ResetFog()
            _fogDensity = 0.0
            _fogNear = 100.0
            _fogFar = 0.0
            _fogForeground = 0.0
            _fogColor = FogDefaultColor
            DisposeFogPreview()
            For Each n In {NameOf(FogDensity), NameOf(FogNear), NameOf(FogFar), NameOf(FogForeground), NameOf(FogColorValue), NameOf(HasFogChanges)}
                Me.RaisePropertyChanged(n)
            Next
        End Sub

        Public Sub DisposeFogPreview()
            If String.Equals(_vorschauQuelle, "Fog", StringComparison.Ordinal) Then
                ToolPreviewImage = Nothing
                _vorschauQuelle = ""
            End If
            _fogPreviewPass += 1
        End Sub

        Private Sub ScheduleFogPreview()
            If Not DepthMapService.Available Then
                RequestDepthForPreview(LocalizationService.T("Nebel nach Tiefe"), AddressOf ResetFog, AddressOf ScheduleFogPreview)
                Return
            End If
            _fogPreviewPass += 1
            Dim pass = _fogPreviewPass
            Dim ignoriert = RedrawFogPreview(pass)
        End Sub

        Private Async Function RedrawFogPreview(pass As Integer) As Task
            Await Task.Delay(220)
            If pass <> _fogPreviewPass Then Return
            If Not DepthMapService.Available OrElse String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            If Not HasFogChanges Then
                DisposeFogPreview()
                Return
            End If

            Await _depthGate.WaitAsync()
            Try
                If pass <> _fogPreviewPass Then Return
                If Not Await PrepareBokehBase() Then Return
                If pass <> _fogPreviewPass Then Return
                If _depthPreviewFull Is Nothing OrElse _depthMap Is Nothing Then Return
                ' EIGENE Kopien: die gemeinsamen Vorschaukopien gehoeren auch der Tiefen-Unschaerfe,
                ' und deren Aufraeumen wartet nicht auf das Gate. In BUEHNENGROESSE, nicht die
                ' 900-Punkte-Kopie der Unschaerfe: der Nebel ist eine Mischung je Punkt und kostet
                ' auch in voller Groesse nur wenig.
                Dim basis = ImageProcessor.CopyBitmap(_depthPreviewFull)
                Dim map = ImageProcessor.CopyBitmap(_depthMap)
                Dim objectRecipe = GetCurrentAdjustments()
                Dim density = _fogDensity, near = _fogNear, far = _fogFar, foreground = _fogForeground
                Dim color = FogSkColor()

                SetPreviewBusy(True)
                Dim fogPreview As Bitmap
                Try
                    fogPreview = Await Task.Run(
                    Function() As Bitmap
                        Try
                            Dim fog = DepthMapService.DepthFog(basis, map, density, near, far, color,
                                                               foregroundPct:=foreground)
                            If fog Is Nothing Then Return Nothing
                            Using norm = NormalizePreviewBase(WithObjectsOnTop(fog, objectRecipe))
                                Return ImageOrientationService.ToAvaloniaBitmapFast(norm)
                            End Using
                        Finally
                            basis.Dispose()
                            map.Dispose()
                        End Try
                    End Function)
                Finally
                    SetPreviewBusy(False)
                End Try

                If fogPreview Is Nothing Then Return
                If pass <> _fogPreviewPass Then
                    fogPreview.Dispose()
                    Return
                End If
                ToolPreviewImage = fogPreview
                _vorschauQuelle = "Fog"
            Catch ex As Exception
                DiagnosticLogService.LogAlways("NebelVorschau", ex.Message)
                DisposeFogPreview()
            Finally
                _depthGate.Release()
            End Try
        End Function

        Private Function FogSkColor() As SKColor
            Dim c = FogColorValue
            Return New SKColor(c.R, c.G, c.B, 255)
        End Function

        ''' <summary>Den Nebel ins Arbeitsbild backen. Ablauf wie ApplyBokeh.</summary>
        Public Async Function ApplyFog() As Task
            If Not DepthMapService.Available OrElse Not HasFogChanges Then Return
            If _workingImage Is Nothing OrElse Not _workingImage.IsInitialized Then Return

            Await _depthGate.WaitAsync()
            Dim commitEnqueued = False
            Try
                Dim cancel = BeginCancellableBusy()
                _depthRunning = True
                Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                RefreshBusyState()
                StatusText = LocalizationService.T("Tiefe wird berechnet…")
                SetBusyReason(LocalizationService.T("Tiefe wird berechnet"))
                Dim sourcePath = RenderSourcePath
                Dim rezept = RecipeWithoutObjects()
                Dim workingImage = CloneWorkingFullForRender()
                Dim map As SKBitmap = Nothing
                Try
                    map = Await Task.Run(
                        Function()
                            Using fertig = ImageProcessor.RenderDisplayImage(sourcePath, rezept, workingImage)
                                If fertig Is Nothing Then Return Nothing
                                Return DepthMapService.Compute(fertig, cancel)
                            End Using
                        End Function)
                Finally
                    _depthRunning = False
                    Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
                End Try
                If map Is Nothing OrElse cancel.IsCancellationRequested Then
                    Dim cancelled = BusyWasCancelled() OrElse cancel.IsCancellationRequested
                    map?.Dispose()
                    EndCancellableBusy()
                    StatusText = LocalizationService.T(If(cancelled,
                                                          "Nebel abgebrochen, das Bild ist unverändert",
                                                          "Tiefe konnte nicht berechnet werden"))
                    Return
                End If

                Dim density = _fogDensity, near = _fogNear, far = _fogFar, foreground = _fogForeground
                Dim color = FogSkColor()
                PushUndo(LocalizationService.T("Nebel nach Tiefe"))
                Dim undoItem = _lastPushedUndoEntry
                Dim fogApplied = False
                StatusText = LocalizationService.T("Nebel wird angewendet…")
                SetBusyReason(LocalizationService.T("Nebel wird angewendet"))
                EnqueueWorkingCommit(
                    Function()
                        Return _workingImage.CommitRegion(New SKRectI(0, 0, _workingImage.FullWidth, _workingImage.FullHeight),
                            Sub(full)
                                Using fog = DepthMapService.DepthFog(full, map, density, near, far, color, cancel, foreground)
                                    cancel.ThrowIfCancellationRequested()
                                    If fog Is Nothing Then Return
                                    Using canvas = New SKCanvas(full)
                                        canvas.Clear(SKColors.Transparent)
                                        Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                                            canvas.DrawBitmap(fog, 0, 0, paint)
                                        End Using
                                        fogApplied = True
                                    End Using
                                End Using
                            End Sub)
                    End Function,
                    Sub(patch)
                        map.Dispose()
                        Dim cancelled = BusyWasCancelled()
                        EndCancellableBusy()
                        If cancelled Then
                            StatusText = LocalizationService.T("Nebel abgebrochen, das Bild ist unverändert")
                            Return
                        End If
                        If patch Is Nothing OrElse Not fogApplied Then
                            StatusText = LocalizationService.T("Nebel fehlgeschlagen")
                            Return
                        End If
                        If undoItem IsNot Nothing Then undoItem.Patch = patch
                        FogDensity = 0
                        DisposeFogPreview()
                        StatusText = LocalizationService.T("Nebel angewendet")
                        SchedulePreviewUpdate()
                    End Sub,
                    onAlwaysUi:=Sub()
                                    EndCancellableBusy()
                                    _depthGate.Release()
                                End Sub)
                commitEnqueued = True
            Catch ex As OperationCanceledException
                StatusText = LocalizationService.T("Nebel abgebrochen, das Bild ist unverändert")
            Finally
                If Not commitEnqueued Then
                    EndCancellableBusy()
                    _depthGate.Release()
                End If
            End Try
        End Function
        ' ── Maske nach Tiefe ────────────────────────────────────────────────────
        '
        ' Dieselbe Bauform wie bei der Objektauswahl: das Modell laeuft EINMAL je Bild, die
        ' Tiefenkarte wird gemerkt, und die Regler rechnen nur noch die Maske daraus neu. Der Zusatz
        ' ist, dass das Modell hier keinen Klick braucht - ein Bild rein, eine Karte raus. Der
        ' Klick der Pipette weiter unten liest nur aus der fertigen Karte.

        Private _depthMap As SKBitmap
        Private _depthKey As String = ""
        ''' <summary>Werkseinstellungen der Maske nach Tiefe, ebenso fuer die Arbeitsflaeche.</summary>
        Friend Const DefaultDepthFrom As Double = 60.0
        Friend Const DefaultDepthTo As Double = 100.0
        Friend Const DefaultDepthFeather As Double = 8.0
        Private _depthFrom As Double = DefaultDepthFrom
        Private _depthTo As Double = DefaultDepthTo
        Private _depthFeather As Double = DefaultDepthFeather
        Private _depthRunning As Boolean = False
        Private ReadOnly _depthGate As New SemaphoreSlim(1, 1)

        Public ReadOnly Property IsDepthMaskAvailable As Boolean
            Get
                Return DepthMapService.Available
            End Get
        End Property

        Public ReadOnly Property IsMaskDepthMode As Boolean
            Get
                Return String.Equals(_maskMode, "Tiefe", StringComparison.Ordinal)
            End Get
        End Property

        Public ReadOnly Property IsDepthMaskRunning As Boolean
            Get
                Return _depthRunning
            End Get
        End Property

        ''' <summary>Der nahe Rand des gewaehlten Bereichs, 0 bis 100. 100 ist am naechsten.</summary>
        Public Property DepthFrom As Double
            Get
                Return _depthFrom
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_depthFrom - v) < 0.0001 Then Return
                _depthFrom = v
                Me.RaisePropertyChanged(NameOf(DepthFrom))
                Dim ignoriert = RedrawDepthMask()
            End Set
        End Property

        Public Property DepthTo As Double
            Get
                Return _depthTo
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_depthTo - v) < 0.0001 Then Return
                _depthTo = v
                Me.RaisePropertyChanged(NameOf(DepthTo))
                Dim ignoriert = RedrawDepthMask()
            End Set
        End Property

        ''' <summary>Wie weit die Maske an beiden Grenzen auslaeuft. Ohne das entstuende an jeder
        ''' Tiefenstufe eine sichtbare Kante quer durchs Bild - eine Tiefenkarte ist stetig, eine
        ''' harte Schwelle darin sieht man immer.</summary>
        Public Property DepthFeather As Double
            Get
                Return _depthFeather
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(50.0, value))
                If Math.Abs(_depthFeather - v) < 0.0001 Then Return
                _depthFeather = v
                Me.RaisePropertyChanged(NameOf(DepthFeather))
                Dim ignoriert = RedrawDepthMask()
            End Set
        End Property

        Public Sub ForgetDepthMap()
            _depthMap?.Dispose()
            _depthMap = Nothing
            _depthKey = ""
        End Sub

        ' ── Tiefe per Klick auf das Motiv ───────────────────────────────────────
        '
        ' Die Grenzen beider Werkzeuge stehen ab Werk auf "das Motiv ist das Naechste im Bild".
        ' Liegt echter Vordergrund davor, greifen sie daneben, und an den Reglern laesst sich die
        ' Tiefe eines Motivs nur raten. Die Pipette liest sie an der angeklickten Stelle.
        '
        ' Sie laeuft ueber DENSELBEN Zustand wie jede andere Pipette (BeginColorPickAt): Mauszeiger,
        ' der Klick von der Buehne, ESC und der verschluckte Nachdruck gelten damit ohne eigenen
        ' Weg in der Ansicht. Von der Aufnahme wird nur die STELLE gebraucht, die Farbe nicht.

        Private Const DepthPickBokeh As String = "Bokeh"
        Private Const DepthPickMask As String = "Mask"

        ''' <summary>Fuer welches Werkzeug die Pipette gerade auf einen Klick wartet, leer ohne.</summary>
        Private _depthPickTarget As String = ""
        Private _pickBokehDepthCommand As ICommand
        Private _pickMaskDepthCommand As ICommand

        ''' <summary>Ob die Pipette der Tiefen-Unschaerfe auf einen Klick ins Bild wartet.</summary>
        Public ReadOnly Property IsBokehDepthPickActive As Boolean
            Get
                Return String.Equals(_depthPickTarget, DepthPickBokeh, StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Ob die Pipette der Maske nach Tiefe auf einen Klick ins Bild wartet.</summary>
        Public ReadOnly Property IsMaskDepthPickActive As Boolean
            Get
                Return String.Equals(_depthPickTarget, DepthPickMask, StringComparison.Ordinal)
            End Get
        End Property

        Public ReadOnly Property PickBokehDepthCommand As ICommand
            Get
                If _pickBokehDepthCommand Is Nothing Then
                    _pickBokehDepthCommand = ReactiveCommand.Create(Sub()
                                                                        Dim ignored = ToggleDepthPickAsync(DepthPickBokeh)
                                                                    End Sub)
                End If
                Return _pickBokehDepthCommand
            End Get
        End Property

        Public ReadOnly Property PickMaskDepthCommand As ICommand
            Get
                If _pickMaskDepthCommand Is Nothing Then
                    _pickMaskDepthCommand = ReactiveCommand.Create(Sub()
                                                                       Dim ignored = ToggleDepthPickAsync(DepthPickMask)
                                                                   End Sub)
                End If
                Return _pickMaskDepthCommand
            End Get
        End Property

        ''' <summary>Der Knopf der Pipette: schaltet sie ein, ein zweiter Druck wieder aus.
        '''
        ''' Fehlt das Tiefenmodell, gilt dieselbe Rueckfrage wie beim Anwenden. Ohne Download
        ''' geschieht nichts: die Pipette hat bis dahin keinen Wert angefasst, es gibt also auch
        ''' nichts zurueckzusetzen.</summary>
        Public Async Function ToggleDepthPickAsync(target As String) As Task
            If String.Equals(_depthPickTarget, target, StringComparison.Ordinal) Then
                CancelColorPick()
                Return
            End If
            If Not DepthMapService.Available Then
                Dim feature = If(String.Equals(target, DepthPickBokeh, StringComparison.Ordinal),
                                 LocalizationService.T("Tiefen-Unschärfe"), LocalizationService.T("Maske nach Tiefe"))
                ' Der Download dauert: wer inzwischen das Werkzeug, den Maskenmodus oder das Bild
                ' gewechselt hat, bekommt danach keine Pipette mehr eingeschaltet, deren Knopf er
                ' nicht mehr sieht und die dem neuen Werkzeug den naechsten Klick naehme.
                Dim run = _depthPickRun
                Dim document = _currentImagePath
                If Not Await EnsureModelsAsync(feature, DepthMapService.ModelFile) Then Return
                If run <> _depthPickRun OrElse Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then Return
            End If
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            BeginColorPickAt(Sub(unusedColor, xFraction, yFraction)
                                 Dim ignored = SetDepthRangeFromPickAsync(target, xFraction, yFraction)
                             End Sub)
            ' Erst NACH dem Start: BeginColorPickAt beendet eine Tiefen-Pipette, die noch wartet.
            _depthPickTarget = target
            RaiseDepthPickChanged()
        End Function

        ''' <summary>Die Tiefen-Pipette wartet nicht mehr. Gerufen von jedem Ende einer Aufnahme
        ''' (Klick, Abbruch, eine andere Pipette, ein anderes Bild), damit der Knopf im Panel
        ''' wieder aus ist.</summary>
        Private Sub ClearDepthPickTarget()
            If _depthPickTarget = "" Then Return
            _depthPickTarget = ""
            RaiseDepthPickChanged()
        End Sub

        Private Sub RaiseDepthPickChanged()
            Me.RaisePropertyChanged(NameOf(IsBokehDepthPickActive))
            Me.RaisePropertyChanged(NameOf(IsMaskDepthPickActive))
        End Sub

        ''' <summary>Bricht eine wartende Tiefen-Pipette ab, und nur sie. Fuer den Wechsel des
        ''' Werkzeugs oder des Maskenmodus: der Knopf, zu dem sie gehoert, ist dann nicht mehr zu
        ''' sehen, und ein Klick ins Bild soll wieder dem Werkzeug gehoeren.</summary>
        Private Sub CancelDepthPick()
            ' Auch ein schon angenommener Klick gilt nicht mehr: seine Rechnung laeuft noch, wenn
            ' die Karte erst entsteht, und schriebe sonst nach dem Werkzeugwechsel die Grenzen und
            ' haengte die Vorschau der Unschaerfe ueber das neue Werkzeug.
            _depthPickRun += 1
            If _depthPickTarget <> "" Then CancelColorPick()
        End Sub

        ''' <summary>Zaehlt die Abbrueche der Tiefen-Pipette (Werkzeugwechsel, Wechsel des
        ''' Maskenmodus). Ein Klick merkt sich den Stand und schreibt nur, wenn er noch gilt.</summary>
        Private _depthPickRun As Integer

        ''' <summary>Der Klick der Pipette: liest die Tiefe an der Stelle (Anteile 0 bis 1 des
        ''' angezeigten Bildes) und legt den Bereich des Werkzeugs darum.
        '''
        ''' <para>DIE STELLE gilt ohne Umrechnung: die Tiefenkarte ist so gross wie das gerenderte
        ''' Bild, das auf der Buehne steht (dieselbe Geometrie, derselbe Zuschnitt), und Anteile
        ''' davon sind Anteile der Karte. So schlagen auch die messenden Farbpipetten ihre Stelle
        ''' nach.</para>
        '''
        ''' <para>FEHLT DIE KARTE NOCH, rechnet sie derselbe Weg wie die Vorschau des Werkzeugs,
        ''' mit dessen Statustext: bei der Tiefen-Unschaerfe <see cref="PrepareBokehBase"/>, bei der
        ''' Maske <see cref="RedrawDepthMask"/> (das die Karte bei markierter Ebene aus der Szene
        ''' MIT den Objekten rechnet, was hier nicht nachgebaut werden soll).</para>
        '''
        ''' <para>KEIN SCHRITT IN DER HISTORIE aus dem Klick selbst, wie beim Ziehen der Regler: die
        ''' Tiefen-Unschaerfe ist bis zum Anwenden eine Vorschau, und bei der Maske schreibt das
        ''' Neuzeichnen, was es auch nach einer Reglerbewegung schreibt.</para></summary>
        Public Async Function SetDepthRangeFromPickAsync(target As String,
                                                         xFraction As Double, yFraction As Double) As Task
            If Not DepthMapService.Available OrElse String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            Dim document = _currentImagePath
            ' Ungueltig macht einen angenommenen Klick nur, was sein Panel verschwinden laesst
            ' (Werkzeug, Maskenmodus) oder das Bild wechselt. Eine ANDERE Pipette, die danach
            ' gestartet wird, laesst ihn stehen: der Klick war gewollt, sein Werkzeug ist noch da,
            ' und sein Ergebnis kommt nur spaeter, weil die Karte erst entsteht. Deshalb zaehlt
            ' ClearDepthPickTarget den Lauf nicht weiter.
            Dim run = _depthPickRun
            Dim forMask = String.Equals(target, DepthPickMask, StringComparison.Ordinal)
            If forMask Then Await RedrawDepthMask()
            If run <> _depthPickRun Then Return

            Dim range As (Low As Double, High As Double)? = Nothing
            Await _depthGate.WaitAsync()
            Try
                If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then Return
                If run <> _depthPickRun Then Return
                If Not forMask AndAlso Not Await PrepareBokehBase() Then Return
                If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then Return
                If run <> _depthPickRun Then Return
                ' Die Maske waehlt eine Entfernung und bekommt das enge Band; die Unschaerfe soll
                ' das ganze Motiv scharf lassen und bekommt den Bereich bis in die Luecke hinter ihm.
                range = If(forMask,
                           DepthMapService.RangeAroundPoint(_depthMap, xFraction, yFraction),
                           DepthMapService.FocusRangeAroundPoint(_depthMap, xFraction, yFraction))
            Finally
                _depthGate.Release()
            End Try
            If Not ApplyDepthPickRange(target, range) Then
                StatusText = LocalizationService.T("Diese Stelle lässt sich nicht messen")
                Return
            End If
            If forMask Then
                Await RedrawDepthMask()
            Else
                ScheduleBokehPreview()
                StatusText = LocalizationService.T("Scharfer Bereich auf die angeklickte Tiefe gelegt")
            End If
        End Function

        ''' <summary>Traegt den gemessenen Bereich in die Grenzen des Werkzeugs ein und meldet sie.
        ''' False ohne Bereich. Die Felder direkt und beide zusammen: ueber die Eigenschaften
        ''' schoebe die erste Grenze die zweite vor sich her, und jede stiesse ihr eigenes
        ''' Neuzeichnen an. Das Neuzeichnen stoesst der Aufrufer einmal an.</summary>
        Friend Function ApplyDepthPickRange(target As String, range As (Low As Double, High As Double)?) As Boolean
            If Not range.HasValue Then Return False
            Dim low = Math.Max(0.0, Math.Min(100.0, Math.Min(range.Value.Low, range.Value.High)))
            Dim high = Math.Max(0.0, Math.Min(100.0, Math.Max(range.Value.Low, range.Value.High)))
            If String.Equals(target, DepthPickMask, StringComparison.Ordinal) Then
                _depthFrom = low
                _depthTo = high
                Me.RaisePropertyChanged(NameOf(DepthFrom))
                Me.RaisePropertyChanged(NameOf(DepthTo))
            ElseIf String.Equals(target, DepthPickBokeh, StringComparison.Ordinal) Then
                _bokehVon = low
                _bokehBis = high
                Me.RaisePropertyChanged(NameOf(BokehFrom))
                Me.RaisePropertyChanged(NameOf(BokehTo))
            Else
                Return False
            End If
            Return True
        End Function

        ''' <summary>Die Maske aus dem gewaehlten Tiefenbereich. Rechnet die Tiefenkarte, falls sie
        ''' fuer diesen Bildstand noch fehlt.</summary>
        Public Async Function RedrawDepthMask() As Task
            If Not DepthMapService.Available Then Return
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return

            ' Bild und Maskenmodus, fuer die dieser Lauf gilt. Die Karte braucht Sekunden; wer
            ' inzwischen weiterblaettert oder den Modus wechselt, bekaeme sonst die Karte des
            ' vorigen Bildes abgelegt und dessen Maske auf das neue Bild gesetzt.
            Dim document = _currentImagePath
            Dim mode = _maskMode
            Await _depthGate.WaitAsync()
            Try
                If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then Return
                Dim size = GetAnnotationDisplayPixelSize()
                If size.Width <= 0 OrElse size.Height <= 0 Then Return
                ' DASSELBE Rezept wie die Vorschau: ohne Objekte. Zwei verschiedene Vorlagen unter
                ' einem Schluessel waeren zwei verschiedene Tiefenkarten, je nachdem wer zuerst
                ' gerechnet hat.
                ' AUSNAHME: ist genau EINE Ebene markiert, ist SIE das Ziel. Dann zaehlt die Szene
                ' mit den Objekten - die Tiefe des Fotos UNTER der Ebene sagte ueber ihren Inhalt
                ' nichts -, und die Maske wird auf die Ebene begrenzt. Der Schluessel traegt das
                ' als eigene Vorlage, und die Unschaerfe-Vorschau rechnet danach ihre eigene Karte.
                Dim confinePlan = BuildSelectedAnnotationConfinePlan()
                Dim rezept = If(confinePlan Is Nothing, RecipeWithoutObjects(), GetCurrentAdjustments())
                If rezept Is Nothing Then Return
                Dim key = String.Join("|", _currentImagePath, size.Width, size.Height,
                                             ImageProcessor.ComputeBaseKey(rezept))
                If confinePlan IsNot Nothing Then
                    key &= "|scene|" & FpxService.SerializeAdjustments(rezept).GetHashCode().ToString(Globalization.CultureInfo.InvariantCulture)
                End If
                If _depthMap Is Nothing OrElse Not String.Equals(_depthKey, key, StringComparison.Ordinal) Then
                    _depthRunning = True
                    Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
                    StatusText = LocalizationService.T("Tiefe wird berechnet…")
                SetBusyReason(LocalizationService.T("Tiefe wird berechnet"))
                    Dim sourcePath = RenderSourcePath
                    Dim workingImage = CloneWorkingFullForRender()
                    Dim neu As SKBitmap = Nothing
                    Try
                        neu = Await Task.Run(
                            Function()
                                Using fertig = ImageProcessor.RenderDisplayImage(sourcePath, rezept, workingImage)
                                    If fertig Is Nothing Then Return Nothing
                                    Return DepthMapService.Compute(fertig)
                                End Using
                            End Function)
                    Finally
                        _depthRunning = False
                        Me.RaisePropertyChanged(NameOf(IsDepthMaskRunning))
                    RefreshBusyState()
                    End Try
                    If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then
                        ' Ein anderes Bild: die Karte gehoert nirgendwohin mehr.
                        neu?.Dispose()
                        Return
                    End If
                    If neu Is Nothing Then
                        StatusText = LocalizationService.T("Tiefe konnte nicht berechnet werden")
                        Return
                    End If
                    _depthMap?.Dispose()
                    _depthMap = neu
                    _depthKey = key
                End If
                ' Die Karte bleibt fuer dieses Bild liegen; die Maske setzt nur, wer noch im
                ' selben Modus steht.
                If Not String.Equals(mode, _maskMode, StringComparison.Ordinal) Then Return

                Dim map = _depthMap
                Dim from = _depthFrom, bis = _depthTo, weich = _depthFeather
                Dim editingMaskId = _editingLayerMaskId
                Dim mask = Await Task.Run(Function()
                                              Dim depthMask = DepthMapService.MaskFromDepth(map, from, bis, weich)
                                              Dim ignored As SKRectI
                                              If depthMask IsNot Nothing AndAlso Not ConfineToPlan(depthMask, confinePlan, ignored) Then
                                                  depthMask.Dispose()
                                                  Return Nothing
                                              End If
                                              Return depthMask
                                          End Function)
                If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) OrElse
                   Not String.Equals(mode, _maskMode, StringComparison.Ordinal) Then
                    mask?.Dispose()
                    Return
                End If
                If mask Is Nothing Then
                    If confinePlan IsNot Nothing Then StatusText = LocalizationService.T("In diesem Tiefenbereich liegt nichts")
                    Return
                End If
                Using mask
                    Dim rect = MaskRect(mask)
                    If rect.Width <= 0 OrElse rect.Height <= 0 Then
                        StatusText = LocalizationService.T("In diesem Tiefenbereich liegt nichts")
                        Return
                    End If
                    Using ausschnitt = ExtractMaskRegion(mask, rect)
                        If ausschnitt Is Nothing Then Return
                        _pendingRangeKind = "Depth" : _pendingRangeSampleX = 0 : _pendingRangeSampleY = 0
                        ApplySelectionCandidate(ausschnitt, rect, "MagicWand", Nothing, Nothing,
                                                isMask:=True, forceNew:=True)
                        If editingMaskId <> "" Then _editingLayerMaskId = editingMaskId
                    End Using
                    PersistRangeMaskIfEditing()
                    StatusText = LocalizationService.T("Maske nach Tiefe gesetzt")
                End Using
            Finally
                _depthGate.Release()
            End Try
        End Function

        ''' <summary>Breite des weichen Uebergangs der Objektmaske, in BILDPUNKTEN. Aendert nur die
        ''' Umrechnung der Modellausgabe in Deckung, nicht die Erkennung - das Modell wird deshalb
        ''' NICHT erneut gefragt, die Maske entsteht in Millisekunden neu.</summary>
        Public Property SubjectMaskEdge As Double
            Get
                Return _subjectEdgePixels
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(SubjectMaskService.MaxEdgePixels, value))
                If Math.Abs(_subjectEdgePixels - v) < 0.0001 Then Return
                _subjectEdgePixels = v
                Me.RaisePropertyChanged(NameOf(SubjectMaskEdge))
                Dim ignoriert = RedrawSubjectMask()
            End Set
        End Property

        ''' <summary>Umfang der Objektmaske in BILDPUNKTEN: so weit waechst sie um ihre Kante herum,
        ''' negativ schrumpft sie.</summary>
        Public Property SubjectMaskExtent As Double
            Get
                Return _subjectExtentPixels
            End Get
            Set(value As Double)
                Dim v = Math.Max(-SubjectMaskService.MaxExtentPixels,
                                 Math.Min(SubjectMaskService.MaxExtentPixels, value))
                If Math.Abs(_subjectExtentPixels - v) < 0.0001 Then Return
                _subjectExtentPixels = v
                Me.RaisePropertyChanged(NameOf(SubjectMaskExtent))
                Dim ignoriert = RedrawSubjectMask()
            End Set
        End Property

        ' Die Vorgaben stehen beim Dienst, nicht hier: dort werden sie gebraucht, wenn jemand die
        ' Maske ohne die Oberflaeche rechnet, und zwei Orte fuer dieselbe Zahl laufen auseinander.
        Private _subjectEdgePixels As Double = SubjectMaskService.DefaultEdgePixels
        Private _subjectExtentPixels As Double = SubjectMaskService.DefaultExtentPixels
        ' AUTOMATISCH als Vorgabe: das Modell bewertet seine Vorschlaege selbst, und die bessere
        ' Note von Mittel und Grob trifft das ganze Objekt deutlich haeufiger als eine feste Stufe.
        ' Fest Mittel liess oft Teile weg, fest Grob nahm oft Umgebung mit.
        Private _motivKoernung As Integer = SubjectMaskService.AutomaticGrain

        Private _fineObjectEdge As Boolean = AppSettingsService.Load().EditorFineObjectEdge

        ''' <summary>Nimmt ein gezogener Rahmen seine Kante aus dem Motivmodell? Ein Schalter fuer Maske und
        ''' Auswahl, gemerkt in den Einstellungen (EditorFineObjectEdge). Gilt ab dem naechsten Rahmen: jeder
        ''' Gegenstand merkt sich, wie er entstanden ist.</summary>
        Public Property FineObjectEdge As Boolean
            Get
                Return _fineObjectEdge
            End Get
            Set(value As Boolean)
                If _fineObjectEdge = value Then Return
                Me.RaiseAndSetIfChanged(_fineObjectEdge, value)
                AppSettingsService.Update(Sub(s) s.EditorFineObjectEdge = value)
            End Set
        End Property

        ''' <summary>Nur mit der aktuellen Fassung des Modells, siehe
        ''' <see cref="SalientSubjectService.CurrentVersionAvailable"/>.</summary>
        Public ReadOnly Property CanUseFineObjectEdge As Boolean
            Get
                Return SalientSubjectService.CurrentVersionAvailable
            End Get
        End Property

        Public ReadOnly Property FineObjectEdgeHint As String
            Get
                If Not AiModelService.RuntimeAvailable Then Return MissingRuntimeHint
                If Not CanUseFineObjectEdge Then Return LocalizationService.T("Dafür fehlt die aktuelle Fassung des Modells Motiv auswählen. Laden kannst du sie in den Einstellungen unter Modelle")
                Return LocalizationService.T("Holt die Kante genauer, vor allem an Fell und an unruhigen Rändern. Wirkt nur, wenn du einen Rahmen ziehst, nicht beim Klick. Dauert länger und belegt beim Rechnen rund 3 GB Arbeitsspeicher. Hat dein Rechner nur 8 GB, schließe vorher andere große Programme")
            End Get
        End Property

        ''' <summary>Welche Koernung gewaehlt ist: 0 fein, 1 mittel, 2 grob, 3 automatisch. Ein Klick ist
        ''' mehrdeutig - meint man die Jacke, die Person oder die Gruppe? Das Modell beantwortet
        ''' alle drei auf einmal, und die Wahl kostet keinen neuen Klick und keine Modellabfrage.</summary>
        Public Property SubjectMaskGrain As Integer
            Get
                Return _motivKoernung
            End Get
            Set(value As Integer)
                Dim v = Math.Max(0, Math.Min(SubjectMaskService.AutomaticGrain, value))
                If _motivKoernung = v Then Return
                _motivKoernung = v
                For Each n In {NameOf(SubjectMaskGrain), NameOf(IsGrainFine),
                               NameOf(IsGrainMedium), NameOf(IsGrainCoarse), NameOf(IsGrainAutomatic)}
                    Me.RaisePropertyChanged(n)
                Next
                Dim ignoriert = RedrawSubjectMask()
            End Set
        End Property

        Public ReadOnly Property IsGrainAutomatic As Boolean
            Get
                Return _motivKoernung = SubjectMaskService.AutomaticGrain
            End Get
        End Property

        Public ReadOnly Property IsGrainFine As Boolean
            Get
                Return _motivKoernung = 0
            End Get
        End Property

        Public ReadOnly Property IsGrainMedium As Boolean
            Get
                Return _motivKoernung = 1
            End Get
        End Property

        Public ReadOnly Property IsGrainCoarse As Boolean
            Get
                Return _motivKoernung = 2
            End Get
        End Property

        ''' <summary>Die Maske aus den bereits gesammelten Klicks neu zeichnen. Ohne das Modell
        ''' erneut zu fragen: die Einbettung und die Punkte stehen, nur die Umrechnung aendert sich.
        ''' Einmal neu kodiert wird nur, wenn das Verlassen des Editors die Einbettung freigegeben hat
        ''' und noch dasselbe Bild dasteht.</summary>
        Private Async Function RedrawSubjectMask() As Task
            If _motivObjekte.Count = 0 Then Return
            Dim requestGeneration = _selectionGeneration
            Dim releaseCount = _subjectReleaseCount
            Await _motivTor.WaitAsync()
            Try
                Dim content As WorkingImageService.ContentState = Nothing
                If _motivEinbettung Is Nothing Then content = Await ReadWorkingContentAsync()
                ' Hat sich die Auswahl waehrend des Wartens von anderer Seite geaendert, gilt der
                ' Reglerzug ihr nicht mehr.
                If _motivObjekte.Count = 0 OrElse Not IsSubjectRequestCurrent(requestGeneration) Then Return
                ' Seit dem Reglerzug freigegeben: hier nicht wieder anlegen.
                If releaseCount <> _subjectReleaseCount Then Return
                If _motivEinbettung Is Nothing Then
                    Dim size = GetAnnotationDisplayPixelSize()
                    Dim recipe = GetCurrentAdjustments()
                    Dim key = SubjectImageKey(size.Width, size.Height, recipe, content)
                    If Not IsSubjectImage(key) OrElse Not Await EncodeSubjectImageAsync(key, recipe, content) Then Return
                End If
                Await RebuildSubjectSelectionAsync(_subjectAsMask, _motivObjekte.ToList(), requestGeneration)
            Finally
                DropResultsWithoutSubjectEmbedding()
                _motivTor.Release()
            End Try
        End Function

        ' ── Wartende Auftraege der Objektauswahl gegen den Stand der Auswahl ────
        '
        ' Die Klicks laufen nacheinander durch _motivTor, und der erste rechnet die Einbettung, das
        ' dauert Sekunden. Wer in der Zeit weiterklickte und danach die Auswahl umkehrte, bekam die
        ' Umkehrung von jedem wartenden Klick wieder ueberschrieben: jeder setzte seine vollstaendige
        ' Maske ein, und die Auswahl sprang mehrmals hin und her (Nutzerbefund). Deshalb zaehlt jede
        ' Aenderung der Auswahl hoch, und ein Auftrag, der VOR einer fremden Aenderung angestossen
        ' wurde, wird verworfen. Eine Aenderung allein durch einen vorigen Klick zaehlt nicht:
        ' aufeinanderfolgende Klicks bleiben gueltig.

        ''' <summary>Zaehlt jede Aenderung der Auswahlmaske, gleich woher: Setzen und Leeren der
        ''' Maske (<c>SetSelectionMaskData</c>, <c>ClearSelectionMask</c>) und jeder Schritt in der
        ''' Historie.</summary>
        Private _selectionGeneration As Long
        ''' <summary>Der Zaehlerstand direkt nach dem letzten Einsetzen der Objektauswahl. Ein Auftrag
        ''' aus der Zeit davor bleibt gueltig, solange seitdem nur die Objektauswahl selbst etwas
        ''' geaendert hat.</summary>
        Private _subjectAppliedGeneration As Long = -1
        ''' <summary>Bis zu welchem Zaehlerstand die Auswahl noch genau aus den gesammelten
        ''' Gegenstaenden folgt: nach dem Einsetzen und nach einem Umkehren, das als Schritt in die
        ''' Liste ging. Nur daran entscheidet das Umkehren, ob es sich die Umkehrung merkt.</summary>
        Private _subjectOwnedGeneration As Long = -1

        ''' <summary>Der Schritt "Umkehren" in der Liste der Gegenstaende (als Kombinationsmodus).</summary>
        Private Const SubjectInvertStep As String = "Invert"

        ''' <summary>Nur fuer den Pruefstand: ersetzen Kodierer und Dekodierer des Modells, damit sich
        ''' wartende Klicks ohne Modelldateien pruefen lassen. In der Anwendung immer leer.</summary>
        Friend Property SubjectEncodeForTests As Func(Of SKBitmap, SubjectMaskService.Einbettung)
        Friend Property SubjectMaskForTests As Func(Of IList(Of SubjectMaskService.Point), SKBitmap)
        ''' <summary>Nur fuer den Pruefstand: ersetzt den Dekodierer beim Rahmen.</summary>
        Friend Property SubjectBoxMaskForTests As Func(Of SubjectMaskService.Box, SKBitmap)
        ''' <summary>Nur fuer den Pruefstand: ersetzt den Lauf des Motivmodells fuer die feine Kante.</summary>
        Friend Property SubjectFineCoverForTests As Func(Of SubjectMaskService.Box, SubjectFineCover)

        Private Sub BumpSelectionGeneration()
            _selectionGeneration += 1
        End Sub

        ''' <summary>Gilt ein Auftrag noch, der beim Zaehlerstand <paramref name="requestGeneration"/>
        ''' angestossen wurde? Ja, wenn sich seitdem nichts geaendert hat oder nur die Objektauswahl
        ''' selbst.</summary>
        Private Function IsSubjectRequestCurrent(requestGeneration As Long) As Boolean
            Return _selectionGeneration = requestGeneration OrElse _selectionGeneration = _subjectAppliedGeneration
        End Function

        ''' <summary>Stammt die laufende Auswahl noch genau aus den gesammelten Gegenstaenden? Nicht
        ''' bei einer geoeffneten Ebenenmaske: deren Umkehrung gehoert der Ebene (Zurueckschreiben
        ''' oder <c>InvertResult</c>), nicht der Liste.</summary>
        Private Function SelectionComesFromSubjectObjects() As Boolean
            Return _motivObjekte.Count > 0 AndAlso _editingLayerMaskId = "" AndAlso
                   _selectionGeneration = _subjectOwnedGeneration
        End Function

        ''' <summary>Nach dem Umkehren einer Auswahl aus der Objektauswahl: die Umkehrung als Schritt
        ''' in die Liste, damit jeder spaetere Neuaufbau (Koernung, Kante, Umfang, naechster Klick)
        ''' sie wieder mitnimmt. Vorher ging sie dabei still verloren. Zweimal umkehren hebt sich
        ''' auf, der Schritt kommt dann wieder heraus.</summary>
        Private Sub RecordSubjectInversion()
            Dim last = _motivObjekte.Count - 1
            If last >= 0 AndAlso String.Equals(_motivObjekte(last).CombineMode, SubjectInvertStep, StringComparison.Ordinal) Then
                _motivObjekte.RemoveAt(last)
            Else
                _motivObjekte.Add(New SubjectSelectionObject With {.CombineMode = SubjectInvertStep})
            End If
            _subjectOwnedGeneration = _selectionGeneration
        End Sub

        ''' <summary>Der bisherige Stand umgekehrt gegen die volle Bildflaeche, wie
        ''' <c>InvertSelection</c>. Kein Stand heisst: alles. Nothing, wenn der Stand alles deckte.</summary>
        Private Shared Function InvertSubjectCoverage(current As SKBitmap, currentRect As SKRectI,
                                                      width As Integer, height As Integer) As SKBitmap
            Dim fullRect = New SKRectI(0, 0, width, height)
            Dim full = CreateSolidMask(width, height)
            If current Is Nothing OrElse currentRect.Width <= 0 OrElse currentRect.Height <= 0 Then Return full
            Using full
                Return CombineSelectionMasks(full, fullRect, current, currentRect, fullRect, "Subtract")
            End Using
        End Function

        ''' <summary>Was ein Neuaufbau der Objektauswahl ergeben hat.</summary>
        Private Enum SubjectRebuildOutcome
            ''' <summary>Der zuletzt hinzugefuegte Gegenstand hat etwas ergeben.</summary>
            Applied
            ''' <summary>An der Stelle des letzten Gegenstands war nichts.</summary>
            NothingFound
            ''' <summary>Die Auswahl wurde inzwischen von anderer Seite geaendert; nichts eingesetzt.</summary>
            Stale
        End Enum

        ''' <summary>Was ein Klick in der Objektauswahl mit dem angeklickten Gegenstand macht.
        '''
        ''' <para>"New" faengt von vorn an, "Add" legt ihn dazu, "Subtract" nimmt ihn weg,
        ''' "Intersect" behaelt die Schnittmenge. Eine LEERE Antwort heisst: dieser Klick ergibt
        ''' nichts, weil es nichts gibt, wovon man abziehen oder was man schneiden koennte.</para>
        '''
        ''' <para>ZWEI REGELN, die man leicht uebersieht: die Alt-Taste (<paramref name="dazu"/> ist
        ''' False) bedeutet IMMER Abziehen, gleich welcher Modus eingestellt ist. Und der ERSTE
        ''' Gegenstand ist immer ein Anfang - "Hinzufuegen" ohne Bestand ist kein Fehler, sondern
        ''' derselbe erste Klick.</para></summary>
        Public Shared Function SubjectClickCombineMode(currentMode As String, dazu As Boolean,
                                                       hasObjects As Boolean) As String
            Dim modus = If(dazu, If(currentMode, "New"), "Subtract")
            If Not hasObjects Then
                If String.Equals(modus, "Subtract", StringComparison.Ordinal) OrElse
                   String.Equals(modus, "Intersect", StringComparison.Ordinal) Then Return ""
                Return "New"
            End If
            Return modus
        End Function

        ''' <summary>Die Auswahl aus den gesammelten Gegenstaenden neu aufbauen: je Gegenstand eine
        ''' Maske aus dem Modell, in der angeklickten Reihenfolge verrechnet.
        '''
        ''' <para>DER ERSTE ERSETZT, DIE UEBRIGEN WERDEN VERRECHNET. Jeder Gegenstand traegt den
        ''' Modus, mit dem er angeklickt wurde - deshalb liegt er bei ihm und nicht im ViewModel:
        ''' wer zuerst zwei Objekte hinzufuegt und dann den Modus auf Abziehen stellt, soll die
        ''' beiden ersten nicht nachtraeglich verlieren.</para>
        '''
        ''' <para>Die Einbettung ist gemerkt; je Gegenstand laeuft nur der billige Teil des Modells.
        ''' Deshalb ist der vollstaendige Neuaufbau auch beim Zug am Koernungsregler vertretbar - er
        ''' ist die einzige Art, bei der jedes Objekt mit derselben Koernung entsteht.</para>
        '''
        ''' <para>DIE AUSWAHL WIRD DABEI NUR EINMAL ANGEFASST. Die Gegenstaende werden ABSEITS
        ''' verrechnet und erst das Ergebnis eingesetzt. Vorher lief je Gegenstand ein eigener Griff
        ''' durch die Auswahlmaschinerie: bei jedem Klick baute sich die ganze Auswahl vor den Augen
        ''' noch einmal Stueck fuer Stueck auf, als waere jeder Gegenstand eine eigene Maske
        ''' (Nutzerbefund 21.09.2026). Am Ende steht EINE Maske, und genau eine Ebene wird daraus.</para>
        '''
        ''' <para>Gibt zurueck, ob der ZULETZT hinzugefuegte Gegenstand etwas ergeben hat. Daran
        ''' erkennt der Aufrufer, dass an dieser Stelle kein Objekt war - und weil bis zum Einsetzen
        ''' nichts geschehen ist, kann er den Rueckgaengig-Punkt genau dann setzen, wenn es wirklich
        ''' einen Schritt gibt.</para>
        '''
        ''' <para>DIE LISTE KOMMT ALS ENTWURF (<paramref name="objekte"/>) und wird erst beim
        ''' Einsetzen zur gemerkten. Hat sich die Auswahl unterdessen von anderer Seite geaendert
        ''' (<paramref name="requestGeneration"/>), bleibt alles, wie es ist, auch die gemerkte Liste
        ''' samt einer inzwischen eingetragenen Umkehrung.</para>
        '''
        ''' <para>Ein Schritt "Umkehren" in der Liste kehrt den bis dahin verrechneten Stand gegen
        ''' die volle Bildflaeche um; was danach kommt, wird mit dem umgekehrten Stand verrechnet.</para></summary>
        Private Async Function RebuildSubjectSelectionAsync(isMask As Boolean,
                                                           objekte As List(Of SubjectSelectionObject),
                                                           requestGeneration As Long,
                                                           Optional undoLabel As String = Nothing) As Task(Of SubjectRebuildOutcome)
            Dim einbettung = _motivEinbettung
            If einbettung Is Nothing OrElse objekte Is Nothing OrElse objekte.Count = 0 Then Return SubjectRebuildOutcome.NothingFound
            Dim edge = _subjectEdgePixels, umfang = _subjectExtentPixels, koernung = _motivKoernung
            Dim maskSource = SubjectMaskForTests
            Dim boxMaskSource = SubjectBoxMaskForTests
            Dim fineSource = SubjectFineCoverForTests
            ' Gilt der Auftrag unterwegs nicht mehr, hoert die Kantenrechnung auf.
            Dim isStale As Func(Of Boolean) = Function() Not IsSubjectRequestCurrent(requestGeneration)
            Dim fullSize = GetAnnotationDisplayPixelSize()
            Dim fullW = fullSize.Width, fullH = fullSize.Height
            ' Mit genau einer markierten Ebene zaehlt nur, was auf ihr liegt: das Modell sieht die
            ' ganze Szene, die Auswahl entsteht aber auf der Ebene, wie beim Zauberstab. Ein Klick
            ' daneben findet dann nichts.
            Dim confinePlan = BuildSelectedAnnotationConfinePlan()
            Dim confine As SKBitmap = Nothing
            If confinePlan IsNot Nothing Then
                ' Ist das Ebenenbild nicht lesbar, bleibt confine leer und die HUELLE der Ebene die
                ' Grenze - derselbe Rueckfall wie bei den Bereichsmasken. Den Bauplan deshalb zu
                ' verwerfen hiesse, die Auswahl ueber die ganze Szene laufen zu lassen.
                confine = Await Task.Run(Function() BuildAnnotationConfineMask(confinePlan))
            End If

            Dim combined As SKBitmap = Nothing
            Dim combinedRect As SKRectI = SKRectI.Empty
            ' ZWEI ZUSTAENDE, die man leicht in einen wirft: "es gibt noch keinen Stand" und "der
            ' Stand ist leer". Ohne diesen Merker galt ein leer gewordener Stand als Anfang, und ein
            ' folgendes Abziehen oder Schneiden baute daraus wieder eine Auswahl auf - obwohl beide
            ' aus nichts nichts machen koennen.
            Dim hatStand = False
            Dim letzterHatEtwas = False
            Try
                For i = 0 To objekte.Count - 1
                    If String.Equals(objekte(i).CombineMode, SubjectInvertStep, StringComparison.Ordinal) Then
                        ' Umkehren als Schritt: der Stand bis hierher, gegen die volle Bildflaeche.
                        ' Ein spaeteres Hinzufuegen legt also zur UMGEKEHRTEN Auswahl dazu, wie es
                        ' das Auswahlwerkzeug nach "Umkehren" auch tut.
                        If fullW <= 0 OrElse fullH <= 0 Then Continue For
                        If i = objekte.Count - 1 Then letzterHatEtwas = True
                        Dim previous = combined, previousRect = combinedRect
                        combined = Await Task.Run(Function() InvertSubjectCoverage(previous, previousRect, fullW, fullH))
                        previous?.Dispose()
                        combinedRect = If(combined Is Nothing, SKRectI.Empty, New SKRectI(0, 0, fullW, fullH))
                        hatStand = True
                        Continue For
                    End If
                    Dim subject = objekte(i)
                    Dim points = subject.Points.ToList()
                    Dim box = subject.Box
                    Dim mask = Await Task.Run(Function()
                                                  Dim subjectMask As SKBitmap = Nothing
                                                  ' Einmal je Rahmen, vor der Maske: die Regler rechnen spaeter mit derselben
                                                  ' Deckung weiter. Laeuft das Modell nicht, bleibt die gewoehnliche Kante.
                                                  If box.HasValue AndAlso subject.WantsFineEdge AndAlso subject.FineCoverFor(einbettung) Is Nothing Then
                                                      Dim cover = If(fineSource IsNot Nothing, fineSource(box.Value),
                                                                     SubjectFineCover.FromFrame(einbettung, box.Value, isStale))
                                                      If isStale() Then Return Nothing
                                                      subject.SetFineCover(cover, einbettung)
                                                  End If
                                                  If maskSource Is Nothing AndAlso boxMaskSource Is Nothing Then
                                                      subjectMask = subject.RememberedMask(einbettung, edge, umfang, koernung)
                                                  End If
                                                  If subjectMask IsNot Nothing Then
                                                      ' Schon gerechnet: beim naechsten Gegenstand muss kein frueherer noch einmal laufen.
                                                  ElseIf box.HasValue Then
                                                      subjectMask = If(boxMaskSource IsNot Nothing, boxMaskSource(box.Value),
                                                                       SubjectMaskService.MaskForBox(einbettung, box.Value, edge, umfang, koernung, isStale,
                                                                                                     subject.FineCoverFor(einbettung)))
                                                  Else
                                                      subjectMask = If(maskSource IsNot Nothing, maskSource(points),
                                                                       SubjectMaskService.MaskFor(einbettung, points, edge, umfang, koernung, isStale))
                                                  End If
                                                  If maskSource Is Nothing AndAlso boxMaskSource Is Nothing Then
                                                      subject.Remember(subjectMask, einbettung, edge, umfang, koernung)
                                                  End If
                                                  If subjectMask Is Nothing OrElse confinePlan Is Nothing Then Return subjectMask
                                                  Dim ignored As SKRectI
                                                  If Not ImageProcessor.ConfineMaskToCoverage(subjectMask, confinePlan.Rect, confine, ignored) Then
                                                      subjectMask.Dispose()
                                                      Return Nothing
                                                  End If
                                                  Return subjectMask
                                              End Function)
                    If mask Is Nothing Then Continue For
                    Using mask
                        Dim rect = MaskRect(mask)
                        If rect.Width <= 0 OrElse rect.Height <= 0 Then Continue For
                        If i = objekte.Count - 1 Then letzterHatEtwas = True
                        ' Die Auswahlmaschinerie erwartet das Raster in der Groesse des RECHTECKS,
                        ' nicht des Bildes - so liefert es auch der Maskenpinsel. Ein bildgrosses
                        ' Raster mit einem kleineren Rechteck daneben wird als dessen Inhalt gelesen
                        ' und sitzt dann skaliert und versetzt.
                        Using ausschnitt = ExtractMaskRegion(mask, rect)
                            If ausschnitt Is Nothing Then Continue For
                            Dim modus = objekte(i).CombineMode
                            If Not hatStand OrElse String.Equals(modus, "New", StringComparison.Ordinal) Then
                                combined?.Dispose()
                                combined = ImageProcessor.CopyBitmap(ausschnitt)
                                combinedRect = rect
                                hatStand = True
                                Continue For
                            End If

                            If combined Is Nothing Then
                                ' Der Stand ist LEER. Hinzufuegen macht daraus den Gegenstand,
                                ' abziehen und schneiden aendern an nichts nichts.
                                If String.Equals(modus, "Add", StringComparison.Ordinal) Then
                                    combined = ImageProcessor.CopyBitmap(ausschnitt)
                                    combinedRect = rect
                                End If
                                Continue For
                            End If

                            Dim targetRect = CombinedSubjectRect(combinedRect, rect, modus)
                            If targetRect.Width <= 0 OrElse targetRect.Height <= 0 Then
                                ' Eine leere Schnittmenge ist ein Ergebnis, kein Fehler. Der Stand
                                ' bleibt bestehen, er ist nur leer.
                                combined.Dispose()
                                combined = Nothing
                                combinedRect = SKRectI.Empty
                                Continue For
                            End If
                            ' DERSELBE Rechner wie im Auswahlwerkzeug - es gibt keinen zweiten.
                            Dim verrechnet = CombineSelectionMasks(combined, combinedRect, ausschnitt, rect,
                                                                   targetRect, objekte(i).CombineMode)
                            combined.Dispose()
                            combined = verrechnet
                            combinedRect = If(verrechnet Is Nothing, SKRectI.Empty, targetRect)
                        End Using
                    End Using
                Next

                ' Waehrend des Rechnens hat jemand anderes die Auswahl geaendert (Umkehren, Aufheben,
                ' Pinsel, Rueckgaengig ...): dann gilt dieser Auftrag nicht mehr. Eine veraltete
                ' Maske einzusetzen hiesse, die Aenderung still zu ueberschreiben.
                If Not IsSubjectRequestCurrent(requestGeneration) Then Return SubjectRebuildOutcome.Stale
                Dim outcome = If(letzterHatEtwas, SubjectRebuildOutcome.Applied, SubjectRebuildOutcome.NothingFound)
                ' Der Entwurf wird zur gemerkten Liste. Ein ClearSelection unten leert sie wieder,
                ' wie bisher.
                If Not Object.ReferenceEquals(objekte, _motivObjekte) Then
                    _motivObjekte.Clear()
                    _motivObjekte.AddRange(objekte)
                End If

                ' ERST HIER aendert sich etwas. Der Rueckgaengig-Punkt gehoert deshalb genau hierhin:
                ' ein Klick ins Leere hat bis zu dieser Zeile nichts angefasst und soll auch keinen
                ' Schritt hinterlassen.
                If undoLabel IsNot Nothing AndAlso letzterHatEtwas Then PushUndo(undoLabel)

                If combined Is Nothing OrElse Not MaskHasVisiblePixels(combined) Then
                    ' Alles wieder weggenommen: dann gibt es auch keine Auswahl mehr.
                    If letzterHatEtwas AndAlso _hasActiveSelection Then
                        ClearSelection(captureUndo:=False)
                        MarkSubjectSelectionApplied()
                    End If
                    Return outcome
                End If

                ' Die Kante ist hier schon an das Bild angelegt, je Gegenstand und vor dem Verrechnen
                ' (SubjectMaskEdges), auf Wunsch mit der Deckung des Motivmodells. Fuer einzelne Haare
                ' bleibt "Kante verfeinern".
                ApplySelectionCandidate(combined, combinedRect, "MagicWand", Nothing, Nothing,
                                        isMask:=isMask, forceNew:=True)
                MarkSubjectSelectionApplied()
                Return outcome
            Finally
                combined?.Dispose()
                confine?.Dispose()
            End Try
        End Function

        ''' <summary>Nach dem Einsetzen: dieser Zaehlerstand gehoert der Objektauswahl. Nur wenn sich
        ''' wirklich etwas geaendert hat - sonst wuerde ein Auftrag von vor einer fremden Aenderung
        ''' wieder gueltig.</summary>
        Private Sub MarkSubjectSelectionApplied()
            _subjectAppliedGeneration = _selectionGeneration
            _subjectOwnedGeneration = _selectionGeneration
        End Sub

        ''' <summary>Das Rechteck, in dem das Ergebnis zweier Masken liegt. Dieselbe Rechnung wie in
        ''' <c>ApplySelectionCandidate</c>: beim Hinzufuegen die Vereinigung, beim Abziehen das
        ''' bisherige (mehr kann es nicht werden), beim Schneiden die Ueberschneidung.</summary>
        Private Shared Function CombinedSubjectRect(bisher As SKRectI, neu As SKRectI, modus As String) As SKRectI
            Select Case modus
                Case "Intersect"
                    Return New SKRectI(Math.Max(bisher.Left, neu.Left), Math.Max(bisher.Top, neu.Top),
                                       Math.Min(bisher.Right, neu.Right), Math.Min(bisher.Bottom, neu.Bottom))
                Case "Subtract"
                    Return bisher
                Case Else
                    Return New SKRectI(Math.Min(bisher.Left, neu.Left), Math.Min(bisher.Top, neu.Top),
                                       Math.Max(bisher.Right, neu.Right), Math.Max(bisher.Bottom, neu.Bottom))
            End Select
        End Function

        ''' <summary>Ein Klick ins Bild: die Maske des getroffenen Objekts.
        '''
        ''' <paramref name="dazu"/> False heisst "gehoert ausdruecklich nicht dazu" - damit schneidet
        ''' man eine zu gross geratene Maske zurecht, ohne von vorn anzufangen. Die Punkte sammeln
        ''' sich, bis der Modus verlassen oder die Auswahl geleert wird.</summary>
        Public Function SetSelectionSubjectMask(xPercent As Double, yPercent As Double,
                                                dazu As Boolean,
                                                Optional isMask As Boolean = True) As Task
            Return SelectSubjectAsync(xPercent, yPercent, xPercent, yPercent, False, dazu, isMask)
        End Function

        ''' <summary>Ein Rahmen um das Objekt: die Maske dessen, was er umschliesst. Die beiden Ecken
        ''' in Prozent des angezeigten Bildes, in beliebiger Reihenfolge; was ueber den Bildrand
        ''' hinausragt, faellt weg. Sonst alles wie beim Klick (<see cref="SetSelectionSubjectMask"/>).</summary>
        Public Function SetSelectionSubjectBox(x1Percent As Double, y1Percent As Double,
                                               x2Percent As Double, y2Percent As Double,
                                               dazu As Boolean,
                                               Optional isMask As Boolean = True) As Task
            Return SelectSubjectAsync(x1Percent, y1Percent, x2Percent, y2Percent, True, dazu, isMask)
        End Function

        ''' <summary>Der gemeinsame Weg fuer Klick und Rahmen. Beim Klick zaehlt nur die erste
        ''' Stelle.</summary>
        Private Async Function SelectSubjectAsync(x1Percent As Double, y1Percent As Double,
                                                  x2Percent As Double, y2Percent As Double,
                                                  isBox As Boolean, dazu As Boolean, isMask As Boolean) As Task
            Dim encodeSource = SubjectEncodeForTests
            Dim discardedText = If(isBox,
                                   LocalizationService.T("Rahmen verworfen, die Auswahl wurde inzwischen geändert"),
                                   LocalizationService.T("Klick verworfen, die Auswahl wurde inzwischen geändert"))
            Dim nothingFoundText = If(isBox,
                                      LocalizationService.T("Im Rahmen wurde kein Objekt gefunden"),
                                      LocalizationService.T("An dieser Stelle wurde kein Objekt gefunden"))
            If Not SubjectMaskService.Available AndAlso (encodeSource Is Nothing OrElse SubjectMaskForTests Is Nothing) Then Return
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return

            ' Der Stand der Auswahl beim KLICK, nicht erst beim Drankommen: ein Klick, der hinter
            ' einem anderen wartet, gilt der Auswahl, die er gesehen hat.
            Dim requestGeneration = _selectionGeneration
            Dim releaseCount = _subjectReleaseCount
            ' Auch die Kante gilt so, wie sie beim Ziehen des Rahmens stand.
            Dim wantsFineEdge = _fineObjectEdge AndAlso (CanUseFineObjectEdge OrElse SubjectFineCoverForTests IsNot Nothing)
            Await _motivTor.WaitAsync()
            Try
                Dim content = Await ReadWorkingContentAsync()
                If Not IsSubjectRequestCurrent(requestGeneration) Then
                    ShowStandingNotice(discardedText)
                    Return
                End If
                ' Editor verlassen oder anderes Bild, waehrend der Auftrag wartete: nichts neu einlesen.
                If releaseCount <> _subjectReleaseCount Then Return
                Dim size = GetAnnotationDisplayPixelSize()
                Dim bw = size.Width, bh = size.Height
                If bw <= 0 OrElse bh <= 0 Then Return

                Dim rezept = GetCurrentAdjustments()
                Dim key = SubjectImageKey(bw, bh, rezept, content)
                Dim isSameImage = IsSubjectImage(key)
                If Not isSameImage Then _motivObjekte.Clear()
                If Not isSameImage OrElse _motivEinbettung Is Nothing Then
                    If Not Await EncodeSubjectImageAsync(key, rezept, content) Then Return
                End If

                ' JEDER KLICK IST EIN EIGENER GEGENSTAND, und der Modus sagt, was mit ihm geschieht -
                ' dieselben drei Knoepfe wie beim Maskenpinsel: "Neu" faengt von vorn an,
                ' "Hinzufuegen" legt den angeklickten Gegenstand dazu, "Abziehen" nimmt ihn weg. Die
                ' Alt-Taste bleibt die Abkuerzung fuer Abziehen, ohne den Modus zu wechseln.
                '
                ' FRUEHER LANDETEN ALLE KLICKS IN EINER PUNKTLISTE, aus der das Modell EINE Maske
                ' rechnete. Das beschreibt EINEN Gegenstand genauer und sammelt nicht mehrere: der
                ' zweite Klick auf ein anderes Objekt ergab den gemeinsamen Nenner beider, also
                ' weniger statt mehr (Nutzerbefund 21.09.2026).
                ' Gearbeitet wird an einem ENTWURF der Liste; gemerkt wird er erst beim Einsetzen.
                ' Wird der Klick unterwegs verworfen, bleibt die gemerkte Liste so, wie sie ist -
                ' samt einer Umkehrung, die in der Zwischenzeit dazugekommen ist.
                Dim draft = _motivObjekte.ToList()
                If String.Equals(_selectionCombineMode, "New", StringComparison.Ordinal) AndAlso dazu Then
                    draft.Clear()
                End If
                Dim modus = SubjectClickCombineMode(_selectionCombineMode, dazu, draft.Count > 0)
                If modus.Length = 0 Then
                    ' Abziehen oder schneiden ohne etwas, woran man das tun koennte, ergibt nichts.
                    ShowStandingNotice(nothingFoundText)
                    Return
                End If
                If String.Equals(modus, "New", StringComparison.Ordinal) Then draft.Clear()

                Dim newSubject As New SubjectSelectionObject With {.CombineMode = modus}
                If isBox Then
                    Dim clampPercent = Function(value As Double) Math.Max(0.0, Math.Min(100.0, value))
                    Dim box = New SubjectMaskService.Box(
                        bw * clampPercent(x1Percent) / 100.0, bh * clampPercent(y1Percent) / 100.0,
                        bw * clampPercent(x2Percent) / 100.0, bh * clampPercent(y2Percent) / 100.0)
                    newSubject.Box = box
                    newSubject.WantsFineEdge = wantsFineEdge
                    Dim source = _motivEinbettung
                    If newSubject.WantsFineEdge AndAlso source.Guide Is Nothing AndAlso source.SourceWidth > 0 AndAlso
                       Not SubjectEdgeGuide.SuitsSize(source.SourceWidth, source.SourceHeight) Then
                        newSubject.WantsFineEdge = False
                        newSubject.FineEdgeUnsuitedSize = True
                    End If
                Else
                    newSubject.Points.Add(New SubjectMaskService.Point(
                        bw * x1Percent / 100.0, bh * y1Percent / 100.0, True))
                    RememberSamplePoint(x1Percent, y1Percent)
                End If
                draft.Add(newSubject)

                ' Der Rueckgaengig-Punkt entsteht IM Neuaufbau, und nur wenn wirklich etwas
                ' gefunden wurde - ein Klick ins Leere soll keinen Schritt hinterlassen.
                Dim outcome = Await RebuildSubjectSelectionAsync(isMask, draft, requestGeneration,
                                                                 LocalizationService.T("Motiv ausgewählt"))
                If outcome = SubjectRebuildOutcome.Stale Then
                    ShowStandingNotice(discardedText)
                    Return
                End If
                _subjectAsMask = isMask
                If outcome = SubjectRebuildOutcome.Applied Then
                    If newSubject.FineEdgeUnsuitedSize Then
                        ShowStandingNotice(LocalizationService.T("Objekt ausgewählt, aber ohne feine Kante, weil das Bild dafür zu klein oder zu groß ist."))
                    ElseIf newSubject.FineEdgeFailed Then
                        ShowStandingNotice(LocalizationService.T("Objekt ausgewählt, aber ohne feine Kante, weil das Modell nicht durchgelaufen ist. Reicht der Arbeitsspeicher nicht, hilft es, andere Programme zu schließen."))
                    Else
                        StatusText = LocalizationService.T("Objekt ausgewählt")
                    End If
                Else
                    ' An dieser Stelle war nichts. Der Gegenstand kommt wieder weg, der Stand davor
                    ' steht ohnehin schon - er hat zur Auswahl nichts beigetragen.
                    _motivObjekte.Remove(newSubject)
                    ShowStandingNotice(nothingFoundText)
                End If
            Finally
                DropResultsWithoutSubjectEmbedding()
                _motivTor.Release()
            End Try
        End Function

        ''' <summary>Alles, was das gerenderte Anzeigebild einer Datei bestimmt. Die Datei selbst steht in
        ''' <c>_subjectImagePath</c>: nach dem Umbenennen gilt die Einbettung weiter.
        '''
        ''' <para>Fuer das Arbeitsbild stehen seine Bildpunkte im Schluessel, nicht seine Version: die
        ''' steigt auch beim Neuladen desselben Bildes und mit jeder neuen Vorschaugroesse, und die
        ''' Einbettung verfiele ohne Grund. Laesst sich der Inhalt nicht sicher benennen (kein
        ''' Arbeitsbild, Pixel-Ebene ausgeblendet, seit dem Rechnen geaendert), gilt der Schluessel nur
        ''' fuer den jetzigen Stand.</para>
        '''
        ''' <para>Das Modell sieht das Bild, wie es auf der Buehne steht, samt eingefuegten Ebenen
        ''' (<see cref="ImageProcessor.RenderDisplayImage"/>). Deshalb gehoert ihr Stapel dazu.</para></summary>
        Private Function SubjectImageKey(width As Integer, height As Integer, recipe As ImageAdjustments,
                                         content As WorkingImageService.ContentState) As String
            Dim version = _workingImage.ContentVersion
            Dim pixels = If(content IsNot Nothing AndAlso content.Version = version AndAlso Not _pixelLayerHidden,
                            content.Fingerprint, $"{version}:{_pixelLayerHidden}")
            Dim settings = recipe.Clone()
            settings.WorkingImageVersion = 0
            Return String.Join("|", width, height, pixels, ImageProcessor.ComputeObjectStackKey(settings),
                               ImageProcessor.ComputeBaseKey(settings))
        End Function

        ''' <summary>Der Inhalt des Arbeitsbilds fuer <see cref="SubjectImageKey"/>. Je Stand einmal im
        ''' Hintergrund gerechnet, danach sofort da.</summary>
        Private Function ReadWorkingContentAsync() As Task(Of WorkingImageService.ContentState)
            Dim known = _workingImage.KnownContent
            If known IsNot Nothing Then Return Task.FromResult(known)
            Return Task.Run(Function() _workingImage.ReadContent())
        End Function

        ''' <summary>Gehoeren Einbettung und Gegenstaende zu genau dem Bild, das jetzt dasteht?</summary>
        Private Function IsSubjectImage(key As String) As Boolean
            Return PathIdentity.AreSame(_subjectImagePath, _currentImagePath) AndAlso
                   String.Equals(_motivSchluessel, key, StringComparison.Ordinal)
        End Function

        ''' <summary>Kodiert das Anzeigebild und legt die Einbettung ab; der Aufrufer haelt das Tor. False, wenn
        ''' nichts abgelegt wurde: das Modell lief nicht, oder die Einbettung wurde inzwischen freigegeben
        ''' (anderes Bild, Editor verlassen). Dann gehoerte sie zum alten Bild und bliebe bei jedem
        ''' weiteren liegen.</summary>
        Private Async Function EncodeSubjectImageAsync(key As String, recipe As ImageAdjustments,
                                                       content As WorkingImageService.ContentState) As Task(Of Boolean)
            Dim encodeSource = SubjectEncodeForTests
            Dim document = _currentImagePath
            Dim releaseCount = _subjectReleaseCount
            Dim encoded As SubjectMaskService.Einbettung = Nothing
            _motivEinbettung = Nothing
            _subjectRunning = True
            Me.RaisePropertyChanged(NameOf(IsSubjectMaskRunning))
            RefreshBusyState()
            Dim readingText = LocalizationService.T("Bild wird für die Objektauswahl gelesen…")
            StatusText = readingText
            SetBusyReason(LocalizationService.T("Bild wird gelesen"))
            Dim sourcePath = RenderSourcePath
            Dim workingImage = CloneWorkingFullForRender()
            ' Kam bis zur Kopie noch ein Zug aus der Warteschlange dazu, nennt der Schluessel nicht mehr
            ' die gelesenen Bildpunkte. Ein leerer passt nie: der naechste Klick liest neu.
            If content IsNot Nothing AndAlso content.Version <> _workingImage.ContentVersion Then key = ""
            Try
                encoded = Await Task.Run(
                    Function()
                        Using rendered = ImageProcessor.RenderDisplayImage(sourcePath, recipe, workingImage)
                            If rendered Is Nothing Then Return Nothing
                            If encodeSource IsNot Nothing Then Return encodeSource(rendered)
                            Return SubjectMaskService.Kodiere(rendered, alignEdges:=True)
                        End Using
                    End Function)
            Finally
                _subjectRunning = False
                Me.RaisePropertyChanged(NameOf(IsSubjectMaskRunning))
                RefreshBusyState()
            End Try
            If String.Equals(StatusText, readingText, StringComparison.Ordinal) Then StatusText = ""
            If releaseCount <> _subjectReleaseCount OrElse Not PathIdentity.AreSame(document, _currentImagePath) Then Return False
            If encoded Is Nothing Then
                ShowStandingNotice(LocalizationService.T("Objektauswahl nicht möglich"))
                Return False
            End If
            _motivEinbettung = encoded
            _motivSchluessel = key
            _subjectImagePath = document
            Return True
        End Function

        ''' <summary>Wurde die Einbettung waehrend einer Rechnung freigegeben, halten deren Ergebnisse an den
        ''' Gegenstaenden sie sonst weiter fest.</summary>
        Private Sub DropResultsWithoutSubjectEmbedding()
            If _motivEinbettung IsNot Nothing Then Return
            For Each subject In _motivObjekte
                subject.ReleaseResults()
            Next
        End Sub

        ' ── Motiv auswaehlen ────────────────────────────────────────────────────
        '
        ' Ein Knopf statt eines Klicks ins Bild: das Modell sucht das Hauptmotiv selbst und liefert
        ' eine weiche Matte (SalientSubjectService). "Hintergrund" ist dieselbe Matte umgekehrt, und
        ' weil die Matte je Bild gemerkt wird, kostet der zweite Knopf nach dem ersten nichts mehr.
        '
        ' Im MASKEN-Werkzeug entsteht daraus sofort eine neue Korrekturebene, wie beim Einfuegen
        ' einer abgelegten Form; im AUSWAHL-Werkzeug eine Auswahl, die mit dem eingestellten Modus
        ' (Neu, Hinzufuegen, Abziehen, Schneiden) verrechnet wird.

        Private ReadOnly _salientGate As New SemaphoreSlim(1, 1)
        ''' <summary>Die fertig angelegte Motivmaske des aktuellen Bildes in voller Groesse (Alpha8)
        ''' und wofuer sie gilt. Zugriff nur unter <c>_salientGate</c>.</summary>
        Private _salientMask As SKBitmap
        Private _salientKey As String = ""
        Private _salientRunning As Boolean
        Private _selectSalientSubjectCommand As ICommand

        ''' <summary>Laeuft gerade die Suche nach dem Motiv? Sie dauert auf dem Prozessor Sekunden.</summary>
        Public ReadOnly Property IsSalientSubjectRunning As Boolean
            Get
                Return _salientRunning
            End Get
        End Property

        ''' <summary>Steht "Motiv auswaehlen" bereit, ohne nachzufragen? Die Knoepfe selbst bleiben
        ''' auch ohne Modelldatei bedienbar und fragen dann nach (siehe EnsureModelsAsync).</summary>
        Public ReadOnly Property IsSalientSubjectAvailable As Boolean
            Get
                Return SalientSubjectService.Available
            End Get
        End Property

        ''' <summary>Die Knoepfe "Motiv" und "Hintergrund" in Masken- und Auswahl-Werkzeug.
        ''' Parameter "Subject" oder "Background"; das Werkzeug entscheidet, ob Maske oder Auswahl.</summary>
        Public ReadOnly Property SelectSalientSubjectCommand As ICommand
            Get
                If _selectSalientSubjectCommand Is Nothing Then
                    _selectSalientSubjectCommand = ReactiveCommand.Create(Of String)(
                        Sub(kind)
                            Dim ignoriert = SelectSalientSubjectAsync(
                                String.Equals(kind, "Background", StringComparison.Ordinal),
                                CurrentTool <> EditorTool.Selection)
                        End Sub)
                End If
                Return _selectSalientSubjectCommand
            End Get
        End Property

        ''' <summary>Gibt die gemerkte Motivmaske frei, unter ihrem Tor, denn ein laufender Aufbau
        ''' rechnet auf ihr.</summary>
        Private Async Sub ReleaseModelMaskImages()
            If _salientMask IsNot Nothing Then
                Await _salientGate.WaitAsync()
                Try
                    _salientMask?.Dispose()
                    _salientMask = Nothing
                    _salientKey = ""
                Finally
                    _salientGate.Release()
                End Try
            End If
        End Sub

        ''' <summary>Das Motiv (oder mit <paramref name="background"/> den Hintergrund) als Maske
        ''' bzw. Auswahl setzen. Fragt nach dem Modell, wenn es fehlt.</summary>
        ''' <param name="asMask">True im Masken-Werkzeug: es entsteht eine neue Korrekturebene.
        ''' False im Auswahl-Werkzeug: eine Auswahl nach dem eingestellten Modus.</param>
        Public Async Function SelectSalientSubjectAsync(background As Boolean, asMask As Boolean) As Task
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            If Not Await EnsureModelsAsync(LocalizationService.T("Motiv auswählen"), SalientSubjectService.ModelFile) Then Return
            Await ApplySalientSubjectAsync(background, asMask)
        End Function

        ''' <summary>Der Teil hinter der Rueckfrage nach dem Modell: Matte holen (gemerkt oder neu
        ''' gerechnet) und als Maske bzw. Auswahl einsetzen. Eigene Methode, damit der Pruefstand
        ''' den Weg mit einer vorgelegten Matte messen kann, ohne Modelldatei.</summary>
        Private Async Function ApplySalientSubjectAsync(background As Boolean, asMask As Boolean) As Task
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            Dim document = _currentImagePath
            Dim label = If(background, LocalizationService.T("Hintergrund ausgewählt"),
                                       LocalizationService.T("Motiv ausgewählt"))

            Await _salientGate.WaitAsync()
            Try
                If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then Return
                Dim size = GetAnnotationDisplayPixelSize()
                If size.Width <= 0 OrElse size.Height <= 0 Then Return
                ' Das Motiv des FOTOS, ohne die Objekte darauf: ein Textfeld oder eine Form ist nie
                ' das Motiv, und das Modell saehe sie sonst als Vordergrund.
                Dim rezept = RecipeWithoutObjects()
                If rezept Is Nothing Then Return
                Dim key = SalientSubjectKey(size.Width, size.Height, rezept)
                If _salientMask Is Nothing OrElse Not String.Equals(_salientKey, key, StringComparison.Ordinal) Then
                    _salientRunning = True
                    Me.RaisePropertyChanged(NameOf(IsSalientSubjectRunning))
                    RefreshBusyState()
                    StatusText = LocalizationService.T("Motiv wird gesucht…")
                    SetBusyReason(LocalizationService.T("Motiv wird gesucht"))
                    Dim sourcePath = RenderSourcePath
                    Dim workingImage = CloneWorkingFullForRender()
                    Dim width = size.Width, height = size.Height
                    Dim neu As SKBitmap = Nothing
                    Try
                        neu = Await Task.Run(
                            Function() As SKBitmap
                                Using fertig = ImageProcessor.RenderDisplayImage(sourcePath, rezept, workingImage)
                                    If fertig Is Nothing Then Return Nothing
                                    Dim mask = SalientSubjectService.SubjectMask(fertig)
                                    If mask Is Nothing OrElse (mask.Width = width AndAlso mask.Height = height) Then Return mask
                                    ' Das gerenderte Bild hat nicht die Groesse der Auswahl: dann auf
                                    ' sie bringen, sonst saesse die Maske versetzt.
                                    Dim scaled = New SKBitmap(New SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul))
                                    mask.ScalePixels(scaled, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None))
                                    mask.Dispose()
                                    Return scaled
                                End Using
                            End Function)
                    Finally
                        _salientRunning = False
                        Me.RaisePropertyChanged(NameOf(IsSalientSubjectRunning))
                        RefreshBusyState()
                    End Try
                    If Not String.Equals(document, _currentImagePath, StringComparison.Ordinal) Then
                        neu?.Dispose()
                        Return
                    End If
                    If neu Is Nothing Then
                        StatusText = LocalizationService.T("Kein Motiv gefunden")
                        Return
                    End If
                    _salientMask?.Dispose()
                    _salientMask = neu
                    _salientKey = key
                End If

                Using full = If(background, InvertedMask(_salientMask), ImageProcessor.CopyBitmap(_salientMask))
                    Dim rect = MaskRect(full)
                    If rect.Width <= 0 OrElse rect.Height <= 0 Then
                        StatusText = LocalizationService.T("Kein Motiv gefunden")
                        Return
                    End If
                    Using region = ExtractMaskRegion(full, rect)
                        If region Is Nothing Then Return
                        PushUndo(label)
                        ApplySelectionCandidate(region, rect, "MagicWand", Nothing, Nothing,
                                                isMask:=asMask, forceNew:=asMask)
                    End Using
                End Using
                If asMask Then
                    Dim layer = Await CreateAdjustmentLayerFromSelectionAsync(captureUndo:=False)
                    If layer IsNot Nothing Then NameHistoryStep(label)
                End If
                StatusText = label
            Finally
                _salientGate.Release()
            End Try
        End Function

        ''' <summary>Wofuer eine gemerkte Motivmaske gilt: Bild, Groesse der Auswahl und der Stand der
        ''' Basis ohne Objekte, samt ausgeblendetem Hintergrund und ausgeblendeter Pixel-Ebene. Aendert
        ''' sich einer davon, wird das Motiv neu gesucht.</summary>
        Private Function SalientSubjectKey(width As Integer, height As Integer, recipe As ImageAdjustments) As String
            Return String.Join("|", _currentImagePath, width, height, recipe.BackgroundHidden, _pixelLayerHidden,
                               ImageProcessor.ComputeBaseKey(recipe))
        End Function

        ''' <summary>Die Maske umgekehrt, als neues Alpha8 derselben Groesse.</summary>
        Friend Shared Function InvertedMask(mask As SKBitmap) As SKBitmap
            If mask Is Nothing Then Return Nothing
            Dim result = ImageProcessor.CopyBitmap(mask, SKColorType.Alpha8)
            Dim length = result.RowBytes * result.Height
            Dim buffer(length - 1) As Byte
            Marshal.Copy(result.GetPixels(), buffer, 0, length)
            For i = 0 To length - 1
                buffer(i) = CByte(255 - buffer(i))
            Next
            Marshal.Copy(buffer, 0, result.GetPixels(), length)
            Return result
        End Function

        ' ── Bereichsmasken ──────────────────────────────────────────────────────
        '
        ' Farbe und Luminanz laufen absichtlich durch dieselbe Auswahl-Pipeline wie Pinsel,
        ' Tiefe und Objekt. Dadurch lassen sie sich sofort addieren, abziehen, schneiden und mit
        ' dem Pinsel nacharbeiten, bevor sie als lokale Anpassungsebene gespeichert werden.
        Private ReadOnly _rangeMaskGate As New SemaphoreSlim(1, 1)
        ''' <summary>Laufende Nummer des juengsten Bereichsmasken-Auftrags. Ein Reglerzug erzeugt
        ''' Dutzende Auftraege, und jeder rechnet einen VOLLEN Renderlauf - ohne diese Nummer stehen
        ''' sie alle in der Schlange und werden auch nach dem Loslassen noch abgearbeitet.</summary>
        Private _rangeMaskGeneration As Integer

        ''' <summary>Das Bild, aus dem die Bereichsmaske gebildet wird, und wofuer es gilt.
        '''
        ''' WARUM ES DEN ZWISCHENSPEICHER GIBT: jeder Klick und jeder Reglerzug rechnete das ganze
        ''' Bild in voller Aufloesung neu, samt Klonen des Arbeitsbilds - gemessen an einem 24-MP-RAW
        ''' rund 550 ms, die Maske selbst nur 50 bis 100 ms (Prüfstand, "MESSUNG Bereichsmaske").
        ''' Toleranz, Uebergang und die Helligkeitsgrenzen aendern aber nur die Maske, nicht das Bild.
        '''
        ''' DIE BEARBEITETE EBENE GEHT NICHT MIT EIN (RangeSampleAdjustments): ihre Maske wird nach
        ''' jedem Zug in sie geschrieben, das Bild haette sich also mit jedem Zug geaendert, und der
        ''' Speicher haette nie getroffen. Vor allem aber mass die Maske sonst die Farben, die ihre
        ''' eigene Korrektur eben erst veraendert hatte - der naechste Zug sah ein anderes Bild als
        ''' der vorige. Gemessen wird jetzt das Bild UNTER der Ebene.
        '''
        ''' Zugriff nur unter _rangeMaskGate; freigegeben beim Bild- und Werkzeugwechsel.</summary>
        Private _rangeSampleImage As SKBitmap
        Private _rangeSampleKey As String = ""

        ''' <summary>Das Rezept fuer das Messbild: ohne die Korrekturebene(n), deren Maske gerade
        ''' bearbeitet wird, und ohne diese Maske. Wird keine Ebenenmaske bearbeitet (frische Auswahl),
        ''' bleibt es das Rezept selbst.</summary>
        Private Function RangeSampleAdjustments(adjustments As ImageAdjustments) As ImageAdjustments
            Dim maskId = _editingLayerMaskId
            If String.IsNullOrEmpty(maskId) OrElse adjustments?.MaskedAdjustmentLayers Is Nothing OrElse
               Not adjustments.MaskedAdjustmentLayers.Any(Function(l) l IsNot Nothing AndAlso l.MaskId = maskId) Then
                Return adjustments
            End If
            Dim copy = adjustments.Clone()
            copy.MaskedAdjustmentLayers.RemoveAll(Function(l) l IsNot Nothing AndAlso l.MaskId = maskId)
            copy.Masks?.RemoveAll(Function(m) m IsNot Nothing AndAlso m.Id = maskId)
            Return copy
        End Function

        ''' <summary>Schluessel des Messbilds: Quelle, Stand des Arbeitsbilds und Rezept. Die Masken
        ''' ueber ihren eigenen Fingerabdruck, weil ihre Pixel auch nur im Speicher stehen koennen
        ''' und dann im serialisierten Rezept fehlen.</summary>
        Private Function RangeSampleKey(sourcePath As String, sampleAdjustments As ImageAdjustments) As String
            Try
                Dim withoutMasks = sampleAdjustments.Clone()
                withoutMasks.Masks = New List(Of ImageMask)()
                ' DIE AUSWAHL IST HIER BEDIENZUSTAND: auf die Pixel wirkt sie nur mit dem alten
                ' SelectionScopeEnabled (siehe ImageProcessor.ComputeBaseKeyCore). Und sie ist genau
                ' das, was jeder Zug der Bereichsmaske neu setzt - im Schluessel liesse sie den
                ' Speicher nie treffen.
                If Not withoutMasks.SelectionScopeEnabled Then
                    withoutMasks.HasActiveSelection = False
                    withoutMasks.ActiveSelectionIsMask = False
                    withoutMasks.SelectionXPercent = 0 : withoutMasks.SelectionYPercent = 0
                    withoutMasks.SelectionWidthPercent = 0 : withoutMasks.SelectionHeightPercent = 0
                    withoutMasks.SelectionShapeMode = ""
                    withoutMasks.SelectionShapePointsX = Nothing : withoutMasks.SelectionShapePointsY = Nothing
                    withoutMasks.SelectionMaskLeft = 0 : withoutMasks.SelectionMaskTop = 0
                    withoutMasks.SelectionMaskRight = 0 : withoutMasks.SelectionMaskBottom = 0
                    withoutMasks.SelectionMaskPngBase64 = Nothing
                    withoutMasks.SelectionMaskRaster = Nothing
                    withoutMasks.SelectionFeatherPixels = 0
                    withoutMasks.SelectionMaskSoftBaked = False
                End If
                Dim material = FpxService.SerializeAdjustments(withoutMasks) & "|" &
                           String.Join(";", If(sampleAdjustments.Masks, New List(Of ImageMask)()).
                                                Where(Function(m) m IsNot Nothing).
                                                Select(AddressOf ImageProcessor.MaskFingerprint))
                Using sha = System.Security.Cryptography.SHA256.Create()
                    Dim hash = Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(material)))
                    Return $"{sourcePath}|{_workingImage.Version}|{hash}"
                End Using
            Catch ex As Exception
                ' Nicht zu fassen: dann nie treffen, also jedes Mal neu rechnen wie bisher.
                Return Guid.NewGuid().ToString("N")
            End Try
        End Function

        ''' <summary>Das Messbild holen, aus dem Speicher oder neu gerechnet. Nur unter
        ''' _rangeMaskGate aufrufen; das Ergebnis gehoert dem Speicher und wird NICHT freigegeben.</summary>
        Private Async Function GetRangeSampleImageAsync(sourcePath As String, adjustments As ImageAdjustments) As Task(Of SKBitmap)
            Dim sampleAdjustments = RangeSampleAdjustments(adjustments)
            Dim key = RangeSampleKey(sourcePath, sampleAdjustments)
            If _rangeSampleImage IsNot Nothing AndAlso key = _rangeSampleKey Then
                PerformanceTraceService.Record("Bereichsmaske: Bild aus dem Speicher", 0)
                Return _rangeSampleImage
            End If
            ' Das Arbeitsbild erst hier klonen: bei einem Treffer kostet es nichts.
            Dim working = CloneWorkingFullForRender()
            Dim rendered = Await Task.Run(Function() PerformanceTraceService.Measure("Bereichsmaske: Bild rechnen",
                                                     Function() ImageProcessor.RenderDisplayImage(sourcePath, sampleAdjustments, working)))
            _rangeSampleImage?.Dispose()
            _rangeSampleImage = rendered
            _rangeSampleKey = If(rendered Is Nothing, "", key)
            Return rendered
        End Function

        ''' <summary>Das Messbild freigeben (Bild- oder Werkzeugwechsel): bei 24 MP rund 100 MB, die
        ''' sonst bis zur naechsten Bereichsmaske liegen blieben. Wartet auf einen laufenden Auftrag,
        ''' der das Bild gerade liest.</summary>
        Private Async Sub ReleaseRangeSampleImage()
            If _rangeSampleImage Is Nothing Then Return
            Await _rangeMaskGate.WaitAsync()
            Try
                _rangeSampleImage?.Dispose()
                _rangeSampleImage = Nothing
                _rangeSampleKey = ""
                ' Die verkleinerte Fuehrung des Overlays gehoert zum selben Bild.
                _refineOverlayGuide?.Dispose()
                _refineOverlayGuide = Nothing
                _refineOverlayGuideKey = ""
            Finally
                _rangeMaskGate.Release()
            End Try
        End Sub

        ' Die Anzeige an der Pipette des Farbbereichs (siehe ResolveColorRangeReadout).
        Private _rangeReadoutCheckedAt As Long = 0
        Private _rangeReadoutFresh As Boolean = False
        Private _rangeReadoutPrefetching As Boolean = False
        Private Const RangeReadoutRecheckMilliseconds As Integer = 400

        ''' <summary>Ob gerade ein Klick ins Bild einen Farbbereich bildet: Maske im Modus Farbe
        ''' oder Auswahl im Modus Farbbereich. Dann zeigt die Ansicht die Anzeige an der Pipette.</summary>
        Public ReadOnly Property IsColorRangePickActive As Boolean
            Get
                Return (_currentTool = EditorTool.Mask AndAlso IsMaskColorRangeMode) OrElse
                       (_currentTool = EditorTool.Selection AndAlso SelectionMode = "ColorRange")
            End Get
        End Property

        ''' <summary>Die Farbe für die Anzeige an der Pipette des Farbbereichs: GENAU der Bildpunkt,
        ''' mit dem ein Klick an dieser Stelle den Bereich vergleicht
        ''' (<see cref="SetSelectionColorRangeMask"/>), also aus dem Messbild ohne die bearbeitete
        ''' Ebene, an derselben gerundeten Stelle. Verglichen wird die gerade Farbe ohne ihre Deckung,
        ''' Alpha nennt die Anzeige hier deshalb nie.
        '''
        ''' <para>DAS MESSBILD IST TEUER (ein voller Render). Ob es zum jetzigen Rezept passt, wird
        ''' deshalb höchstens alle 400 ms geprüft und nicht bei jeder Bewegung; passt es nicht, wird
        ''' es im Hintergrund vorbereitet - der Klick findet es dann schon im Speicher. Bis es da ist
        ''' oder solange ein Auftrag es gerade liest, nennt die Anzeige die angezeigte Farbe.</para>
        ''' </summary>
        ''' <param name="displayed">Die angezeigte Farbe an der Stelle; Nothing neben dem Bild.</param>
        ''' <param name="xPercent">Stelle in Prozent der Bildbreite, wie beim Klick.</param>
        ''' <param name="yPercent">Stelle in Prozent der Bildhöhe, wie beim Klick.</param>
        Public Function ResolveColorRangeReadout(displayed As Avalonia.Media.Color?,
                                                 xPercent As Double, yPercent As Double) As Avalonia.Media.Color?
            If Not displayed.HasValue Then Return Nothing
            Dim fallback = Avalonia.Media.Color.FromRgb(displayed.Value.R, displayed.Value.G, displayed.Value.B)
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return fallback

            Dim now = Environment.TickCount64
            If now - _rangeReadoutCheckedAt >= RangeReadoutRecheckMilliseconds Then
                _rangeReadoutCheckedAt = now
                _rangeReadoutFresh = IsRangeSampleImageCurrent()
                If Not _rangeReadoutFresh Then PrefetchRangeSampleImage()
            End If
            If Not _rangeReadoutFresh Then Return fallback

            If Not _rangeMaskGate.Wait(0) Then Return fallback
            Try
                Dim rendered = _rangeSampleImage
                If rendered Is Nothing Then Return fallback
                Dim size = GetAnnotationDisplayPixelSize()
                If size.Width <= 0 OrElse size.Height <= 0 Then Return fallback
                Dim x = Math.Max(0, Math.Min(size.Width - 1, CInt(Math.Round(xPercent / 100.0 * size.Width))))
                Dim y = Math.Max(0, Math.Min(size.Height - 1, CInt(Math.Round(yPercent / 100.0 * size.Height))))
                If x >= rendered.Width OrElse y >= rendered.Height Then Return fallback
                Dim pixel = rendered.GetPixel(x, y)
                Return Avalonia.Media.Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue)
            Finally
                _rangeMaskGate.Release()
            End Try
        End Function

        ''' <summary>Passt das gespeicherte Messbild zum jetzigen Rezept? Dieselbe Frage wie in
        ''' <see cref="GetRangeSampleImageAsync"/>.</summary>
        Private Function IsRangeSampleImageCurrent() As Boolean
            If _rangeSampleImage Is Nothing Then Return False
            Dim adjustments = GetCurrentAdjustments()
            If adjustments Is Nothing Then Return False
            Return String.Equals(RangeSampleKey(RenderSourcePath, RangeSampleAdjustments(adjustments)),
                                 _rangeSampleKey, StringComparison.Ordinal)
        End Function

        ''' <summary>Bereitet das Messbild im Hintergrund vor, höchstens ein Auftrag zur Zeit.</summary>
        Private Async Sub PrefetchRangeSampleImage()
            If _rangeReadoutPrefetching Then Return
            _rangeReadoutPrefetching = True
            Try
                Await _rangeMaskGate.WaitAsync()
                Try
                    Dim adjustments = GetCurrentAdjustments()
                    If adjustments IsNot Nothing Then Await GetRangeSampleImageAsync(RenderSourcePath, adjustments)
                Finally
                    _rangeMaskGate.Release()
                End Try
                ' Die nächste Bewegung prüft sofort wieder und nimmt dann das fertige Bild.
                _rangeReadoutCheckedAt = 0
                ' Ein Overlay mit "Kante verfeinern" wartete auf dieses Bild als Fuehrung.
                RepublishOverlayAfterRefineGuide()
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.ColorRangeReadout", ex)
            Finally
                _rangeReadoutPrefetching = False
            End Try
        End Sub
        ' Beim Oeffnen einer gespeicherten Bereichsmaske werden nur Modus und Regler angezeigt.
        ' Der gespeicherte Raster ist bereits die verbindliche Form und darf nicht durch einen
        ' nebenlaeufig gestarteten Neuaufbau ersetzt werden.
        Private _suppressMaskModeRangeBuildDepth As Integer
        ''' <summary>Werkseinstellungen der Bereichsmasken; auch die Arbeitsflaeche zum Zusammenfuegen
        ''' nimmt sie, damit dieselbe Geste dasselbe ergibt.</summary>
        Friend Const DefaultColorRangeTolerance As Double = 18.0
        Friend Const DefaultColorRangeFeather As Double = 14.0
        Friend Const DefaultLuminanceRangeFeather As Double = 12.0
        Private _colorRangeTolerance As Double = DefaultColorRangeTolerance
        Private _colorRangeFeather As Double = DefaultColorRangeFeather
        Private _colorRangeContiguous As Boolean = False
        Private _luminanceRangeFrom As Double = 0.0
        Private _luminanceRangeTo As Double = 100.0
        Private _luminanceRangeFeather As Double = DefaultLuminanceRangeFeather
        Private _pendingRangeKind As String = ""
        Private _pendingRangeSampleX As Double
        Private _pendingRangeSampleY As Double

        ''' <summary>Verwirft laufende Bereichsberechnungen. Ein Wechsel des Werkzeugs oder das
        ''' Aufheben der Auswahl ist auch dann endgültig, wenn ein voller Renderlauf im Hintergrund
        ''' gerade noch seine Maske fertigstellt.
        '''
        ''' Dazu gehört auch die noch nicht abgelegte Bereichs-Angabe: sie beschreibt die
        ''' angeklickte Stelle und die Regler des VERLASSENEN Vorgangs. Bleibt sie stehen, bekommt
        ''' die nächste, von Hand gezeichnete Ebene beim Anlegen eine Bereichs-Art samt fremder
        ''' Klickstelle aufgeprägt - und der erste Reglerzug daran ersetzt die gezeichnete Form
        ''' durch eine Bereichsmaske an dieser fremden Stelle.</summary>
        Private Sub InvalidatePendingRangeMask()
            Interlocked.Increment(_rangeMaskGeneration)
            _pendingRangeKind = ""
        End Sub

        ''' <summary>Gilt der Auftrag noch für das Werkzeug, das ihn gestartet hat? Der Dokument-
        ''' und Generationscheck allein reicht nicht: derselbe Bildpfad bleibt beim Wechsel auf
        ''' Pinsel oder Verschieben natürlich erhalten.</summary>
        Private Function IsExpectedRangeMaskMode(kind As String, isMask As Boolean) As Boolean
            If isMask Then
                If _currentTool <> EditorTool.Mask Then Return False
                Return If(String.Equals(kind, "Color", StringComparison.Ordinal),
                          IsMaskColorRangeMode, IsMaskLuminanceRangeMode)
            End If
            If _currentTool <> EditorTool.Selection Then Return False
            Return If(String.Equals(kind, "Color", StringComparison.Ordinal),
                      IsColorRangeSelectionMode, IsLuminanceRangeSelectionMode)
        End Function

        ''' <summary>DIE ZULETZT ANGEKLICKTE STELLE, unabhaengig davon, ob daraus eine Maskenebene
        ''' oder eine Auswahl wurde. Eine Maskenebene traegt ihre Stelle selbst mit sich
        ''' (RangeSampleXPercent); eine AUSWAHL hat kein solches Gedaechtnis, und ohne dieses Feld
        ''' taten die Regler danach nichts - man musste erneut ins Bild klicken, um eine geaenderte
        ''' Toleranz zu sehen. Gilt fuer Pipette und Objektauswahl gleichermassen.</summary>
        Private _lastSampleXPercent As Double
        Private _lastSampleYPercent As Double
        Private _hasLastSample As Boolean = False

        ''' <summary>Merkt die angeklickte Stelle. Ein Wechsel des Bildes oder ein Leeren der Auswahl
        ''' setzt sie zurueck - eine Stelle aus dem vorigen Bild waere schlimmer als keine.
        '''
        ''' OB daraus eine Maske oder eine Auswahl wird, steht hier bewusst nicht: das entscheidet
        ''' beim Nachziehen das Werkzeug, in dem gerade gearbeitet wird (RedrawColorRangeFromLastSample).</summary>
        Public Sub RememberSamplePoint(xPercent As Double, yPercent As Double)
            _lastSampleXPercent = xPercent
            _lastSampleYPercent = yPercent
            _hasLastSample = True
        End Sub

        Public Sub ForgetSamplePoint()
            _hasLastSample = False
        End Sub

        ''' <summary>Zieht die Farbbereichsmaske an der GEMERKTEN Stelle nach. Gilt fuer beide
        ''' Ergebnisse: die bearbeitete Maskenebene traegt ihre Stelle selbst, eine reine Auswahl
        ''' nimmt die zuletzt angeklickte. Ohne das taten die Regler in der Auswahl nichts, und man
        ''' musste fuer jede geaenderte Toleranz erneut ins Bild klicken.</summary>
        Private Sub RedrawColorRangeFromLastSample()
            ' DAS WERKZEUG ENTSCHEIDET, nicht der gemerkte Modus. Masken- und Auswahlwerkzeug fuehren
            ' ihre Moduswahl getrennt und behalten sie beim Wechsel: wer im Maskenwerkzeug einmal
            ' "Farbe" gewaehlt hat, traegt _maskMode="Farbe" auch dann noch, wenn er laengst im
            ' Auswahlwerkzeug arbeitet. Auf den Modus allein geprueft ginge von dort ein
            ' MASKEN-Auftrag los, den IsExpectedRangeMaskMode gleich wieder verwirft - die Regler
            ' taeten dann gar nichts.
            Dim asMask = _currentTool = EditorTool.Mask
            If Not ((asMask AndAlso IsMaskColorRangeMode) OrElse
                    (_currentTool = EditorTool.Selection AndAlso IsColorRangeSelectionMode)) Then Return

            Dim mask = EditedLayerMask()
            If asMask AndAlso mask IsNot Nothing AndAlso mask.RangeKind = "Color" Then
                ' Eine BEARBEITETE Maskenebene traegt ihre Stelle selbst mit sich.
                Dim ignored = SetSelectionColorRangeMask(mask.RangeSampleXPercent, mask.RangeSampleYPercent, captureUndo:=False)
            ElseIf _hasLastSample AndAlso HasActiveSelection Then
                ' Frisch geklickt und noch keine Ebene daraus gemacht - das ist im Maskenwerkzeug der
                ' Normalfall, und dort tat der Regler bisher gar nichts.
                Dim ignored = SetSelectionColorRangeMask(_lastSampleXPercent, _lastSampleYPercent,
                                                         isMask:=asMask, captureUndo:=False)
            End If
        End Sub

        ''' <summary>Zieht die Luminanzbereichsmaske fuer das Werkzeug nach, in dem gerade gearbeitet
        ''' wird. Aus demselben Grund wie beim Farbbereich steht das Werkzeug aussen: der Modus des
        ''' jeweils anderen Werkzeugs bleibt erhalten und darf hier nicht entscheiden.</summary>
        Private Sub RedrawLuminanceRangeForCurrentTool()
            If _currentTool = EditorTool.Mask AndAlso IsMaskLuminanceRangeMode Then
                Dim ignored = RedrawLuminanceRangeMask()
            ElseIf _currentTool = EditorTool.Selection AndAlso IsLuminanceRangeSelectionMode Then
                Dim ignored = RedrawLuminanceRangeMask(isMask:=False)
            End If
        End Sub

        ''' <summary>Überträgt die gerade erzeugte Bereichsauswahl auf eine bereits geöffnete
        ''' Maskenebene. Das verhindert, dass ein Reglerzug eine neue Ebene anlegt, und bewahrt
        ''' zugleich die Parameter für das nächste Öffnen.</summary>
        Private Sub PersistRangeMaskIfEditing()
            Dim target = EditedLayerMask()
            If target Is Nothing OrElse String.IsNullOrWhiteSpace(_pendingRangeKind) Then Return
            Dim fresh = ImageProcessor.CreateSourceMaskFromSelection(BuildAdjustmentsFromFields(), target.Name)
            If fresh Is Nothing Then Return
            target.Left = fresh.Left : target.Top = fresh.Top : target.Right = fresh.Right : target.Bottom = fresh.Bottom
            target.CopyPixelDataFrom(fresh) : target.FeatherPixels = fresh.FeatherPixels
            target.RangeKind = _pendingRangeKind
            target.RangeTolerance = _colorRangeTolerance
            target.RangeFeather = If(_pendingRangeKind = "Luminance", _luminanceRangeFeather,
                                     If(_pendingRangeKind = "Depth", _depthFeather, _colorRangeFeather))
            target.RangeFrom = If(_pendingRangeKind = "Depth", _depthFrom, _luminanceRangeFrom)
            target.RangeTo = If(_pendingRangeKind = "Depth", _depthTo, _luminanceRangeTo)
            target.RangeSampleXPercent = _pendingRangeSampleX : target.RangeSampleYPercent = _pendingRangeSampleY
            target.RangeContiguous = _colorRangeContiguous
            ' Uebertragen heisst verbraucht: die Angabe steht jetzt in der Ebene. Bliebe sie stehen,
            ' truege sie die naechste Ebene ein zweites Mal.
            _pendingRangeKind = ""
            _hasChanges = True
            SchedulePreviewUpdate()
        End Sub

        ''' <summary>Wird beim erstmaligen Anlegen einer Bereichsmaske aufgerufen, nachdem die
        ''' Auswahl zu einer Ebene promotet wurde.</summary>
        Private Sub ApplyPendingRangeMetadata(mask As ImageMask)
            If mask Is Nothing OrElse String.IsNullOrWhiteSpace(_pendingRangeKind) Then Return
            mask.RangeKind = _pendingRangeKind
            mask.RangeTolerance = _colorRangeTolerance
            mask.RangeFeather = If(_pendingRangeKind = "Luminance", _luminanceRangeFeather,
                                   If(_pendingRangeKind = "Depth", _depthFeather, _colorRangeFeather))
            mask.RangeFrom = If(_pendingRangeKind = "Depth", _depthFrom, _luminanceRangeFrom)
            mask.RangeTo = If(_pendingRangeKind = "Depth", _depthTo, _luminanceRangeTo)
            mask.RangeSampleXPercent = _pendingRangeSampleX : mask.RangeSampleYPercent = _pendingRangeSampleY
            mask.RangeContiguous = _colorRangeContiguous
            _pendingRangeKind = ""
        End Sub

        Public Property ColorRangeTolerance As Double
            Get
                Return _colorRangeTolerance
            End Get
            Set(value As Double)
                ' UNVERAENDERT HEISST NICHTS TUN. Das Feld haengt an zwei Bedienelementen (Regler und
                ' Zahlenfeld), die sich gegenseitig zurueckschreiben; ohne diesen Waechter loest
                ' jedes Zurueckschreiben einen weiteren vollen Renderlauf aus.
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_colorRangeTolerance - v) < 0.0001 Then Return
                _colorRangeTolerance = v
                Me.RaisePropertyChanged(NameOf(ColorRangeTolerance))
                RedrawColorRangeFromLastSample()
            End Set
        End Property

        Public Property ColorRangeFeather As Double
            Get
                Return _colorRangeFeather
            End Get
            Set(value As Double)
                Dim v = Math.Max(1.0, Math.Min(100.0, value))
                If Math.Abs(_colorRangeFeather - v) < 0.0001 Then Return
                _colorRangeFeather = v
                Me.RaisePropertyChanged(NameOf(ColorRangeFeather))
                RedrawColorRangeFromLastSample()
            End Set
        End Property

        Public Property ColorRangeContiguous As Boolean
            Get
                Return _colorRangeContiguous
            End Get
            Set(value As Boolean)
                If _colorRangeContiguous = value Then Return
                _colorRangeContiguous = value
                Me.RaisePropertyChanged(NameOf(ColorRangeContiguous))
                RedrawColorRangeFromLastSample()
            End Set
        End Property

        Public Property LuminanceRangeFrom As Double
            Get
                Return _luminanceRangeFrom
            End Get
            Set(value As Double)
                ' Der Waechter ist hier besonders wichtig: die beiden Grenzen melden sich
                ' GEGENSEITIG, und beide haengen an Regler und Zahlenfeld zugleich. Ohne ihn traegt
                ' jeder Zug die Meldung in den anderen Setter und von dort zurueck.
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_luminanceRangeFrom - v) < 0.0001 Then Return
                _luminanceRangeFrom = v
                If _luminanceRangeFrom > _luminanceRangeTo Then _luminanceRangeTo = _luminanceRangeFrom
                Me.RaisePropertyChanged(NameOf(LuminanceRangeFrom))
                Me.RaisePropertyChanged(NameOf(LuminanceRangeTo))
                RedrawLuminanceRangeForCurrentTool()
            End Set
        End Property

        Public Property LuminanceRangeTo As Double
            Get
                Return _luminanceRangeTo
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(100.0, value))
                If Math.Abs(_luminanceRangeTo - v) < 0.0001 Then Return
                _luminanceRangeTo = v
                If _luminanceRangeTo < _luminanceRangeFrom Then _luminanceRangeFrom = _luminanceRangeTo
                Me.RaisePropertyChanged(NameOf(LuminanceRangeTo))
                Me.RaisePropertyChanged(NameOf(LuminanceRangeFrom))
                RedrawLuminanceRangeForCurrentTool()
            End Set
        End Property

        Public Property LuminanceRangeFeather As Double
            Get
                Return _luminanceRangeFeather
            End Get
            Set(value As Double)
                Dim v = Math.Max(0.0, Math.Min(50.0, value))
                If Math.Abs(_luminanceRangeFeather - v) < 0.0001 Then Return
                _luminanceRangeFeather = v
                Me.RaisePropertyChanged(NameOf(LuminanceRangeFeather))
                RedrawLuminanceRangeForCurrentTool()
            End Set
        End Property

        ''' <summary>Farbbereichsmaske am Klickpunkt. <paramref name="captureUndo"/> steht nur beim
        ''' ERZEUGEN auf True: die Regler ziehen dieselbe Maske nach, und ein Rueckgaengig-Schritt je
        ''' Reglerschritt fuellt den Stapel und die Verlaufsliste mit Dutzenden Zwischenstaenden.</summary>
        Public Async Function SetSelectionColorRangeMask(xPercent As Double, yPercent As Double,
                                                         Optional isMask As Boolean = True,
                                                         Optional captureUndo As Boolean = True) As Task
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            Dim generation = Interlocked.Increment(_rangeMaskGeneration)
            Dim requestedDocument = _currentImagePath
            Await _rangeMaskGate.WaitAsync()
            Try
                ' Waehrend ein frueherer Auftrag noch rechnet, zaehlt nur der juengste - und er gilt
                ' nur fuer das Bild, das ihn ausgeloest hat. Ohne diese beiden Abbrueche laegen nach
                ' einem Bildwechsel die Maske und die Masse des ALTEN Bildes auf dem neuen.
                If generation <> Volatile.Read(_rangeMaskGeneration) OrElse
                   Not String.Equals(requestedDocument, _currentImagePath, PathIdentity.Comparison) OrElse
                   Not IsExpectedRangeMaskMode("Color", isMask) Then Return

                Dim size = GetAnnotationDisplayPixelSize()
                If size.Width <= 0 OrElse size.Height <= 0 Then Return
                Dim x = Math.Max(0, Math.Min(size.Width - 1, CInt(Math.Round(xPercent / 100.0 * size.Width))))
                Dim y = Math.Max(0, Math.Min(size.Height - 1, CInt(Math.Round(yPercent / 100.0 * size.Height))))
                RememberSamplePoint(xPercent, yPercent)
                Dim tolerance = _colorRangeTolerance, feather = _colorRangeFeather, contiguous = _colorRangeContiguous
                Dim editingMaskId = _editingLayerMaskId
                ' Das Messbild kommt aus dem Speicher, solange sich Quelle, Arbeitsbild und Rezept
                ' (ohne die bearbeitete Ebene) nicht geaendert haben, siehe _rangeSampleImage. Es
                ' gehoert dem Speicher und wird hier nicht freigegeben.
                Dim rendered = Await GetRangeSampleImageAsync(RenderSourcePath, GetCurrentAdjustments())
                ' Ist genau EINE Ebene markiert, entsteht die Auswahl nur auf ihr, wie beim
                ' Zauberstab. Gemessen wird weiter die fertige Szene - das ist die Farbe, die man
                ' anklickt.
                Dim confinePlan = BuildSelectedAnnotationConfinePlan()
                Dim confineRect = If(confinePlan Is Nothing, SKRectI.Empty, confinePlan.Rect)
                Dim result = Await Task.Run(Function()
                                                    If rendered Is Nothing Then Return (Mask:=DirectCast(Nothing, SKBitmap), Bounds:=SKRectI.Empty)
                                                    Dim bounds As SKRectI
                                                    ' EIN Rechenweg fuer beide Faelle. Frueher lief
                                                    ' "Benachbart" ueber den Zauberstab, und der
                                                    ' misst anders: groesster Kanalabstand gegen
                                                    ' Prozent von 255 statt Abstand im Farbraum
                                                    ' gegen Prozent der Raumdiagonale. Derselbe
                                                    ' Reglerwert traf damit etwas anderes, sobald
                                                    ' die Farbe nur in EINEM Kanal abwich, und der
                                                    ' Uebergang blieb dort ganz wirkungslos
                                                    ' (Nutzerbefund).
                                                    Dim uhr = Diagnostics.Stopwatch.StartNew()
                                                    Using confine = BuildAnnotationConfineMask(confinePlan)
                                                        Dim mask = ImageProcessor.BuildColorRangeMask(
                                                            rendered, x, y, tolerance, feather, bounds, contiguous,
                                                            confineRect:=confineRect, confine:=confine)
                                                        PerformanceTraceService.Record("Bereichsmaske: Farbe bilden", uhr.Elapsed.TotalMilliseconds)
                                                        Return (Mask:=mask, Bounds:=bounds)
                                                    End Using
                                            End Function)
                If generation <> Volatile.Read(_rangeMaskGeneration) OrElse
                   Not String.Equals(requestedDocument, _currentImagePath, PathIdentity.Comparison) OrElse
                   Not IsExpectedRangeMaskMode("Color", isMask) Then
                    result.Mask?.Dispose()
                    Return
                End If
                Using mask = result.Mask
                    If mask Is Nothing Then Return
                    Using cut = ExtractMaskRegion(mask, result.Bounds)
                        If cut Is Nothing Then Return
                        If isMask Then _pendingRangeKind = "Color" : _pendingRangeSampleX = xPercent : _pendingRangeSampleY = yPercent
                        If captureUndo Then PushUndo(LocalizationService.T("Farbbereich ausgewählt"))
                        ' captureUndo=False heisst: der Auftrag kommt von einem REGLERZUG und zeichnet
                        ' dieselbe Probe nach. Er ist keine neue Geste, sein Ergebnis ersetzt also die
                        ' bisherige Auswahl. Stuende der Kombinationsmodus auf "Hinzufuegen" (der
                        ' Maskenpinsel stellt ihn selbst darauf), waere jeder Zug die Vereinigung aus
                        ' alt und neu - die Auswahl koennte nur noch wachsen.
                        ApplySelectionCandidate(cut, result.Bounds, "MagicWand", Nothing, Nothing,
                                                isMask:=isMask, forceNew:=isMask OrElse Not captureUndo)
                        If editingMaskId <> "" Then _editingLayerMaskId = editingMaskId
                    End Using
                End Using
                If isMask Then PersistRangeMaskIfEditing()
                StatusText = LocalizationService.T("Farbbereichsmaske gesetzt")
            Finally
                _rangeMaskGate.Release()
            End Try
        End Function

        ''' <summary>Luminanzbereichsmaske aus den beiden Grenzreglern. <paramref name="captureUndo"/>
        ''' steht nur beim ERZEUGEN auf True, aus demselben Grund wie beim Farbbereich.</summary>
        Public Async Function RedrawLuminanceRangeMask(Optional isMask As Boolean = True,
                                                       Optional captureUndo As Boolean = False) As Task
            If String.IsNullOrWhiteSpace(_currentImagePath) Then Return
            Dim generation = Interlocked.Increment(_rangeMaskGeneration)
            Dim requestedDocument = _currentImagePath
            Await _rangeMaskGate.WaitAsync()
            Try
                If generation <> Volatile.Read(_rangeMaskGeneration) OrElse
                   Not String.Equals(requestedDocument, _currentImagePath, PathIdentity.Comparison) OrElse
                   Not IsExpectedRangeMaskMode("Luminance", isMask) Then Return

                Dim from = _luminanceRangeFrom, [to] = _luminanceRangeTo, feather = _luminanceRangeFeather
                Dim editingMaskId = _editingLayerMaskId
                ' Wie beim Farbbereich: das Messbild aus dem Speicher, siehe _rangeSampleImage.
                Dim rendered = Await GetRangeSampleImageAsync(RenderSourcePath, GetCurrentAdjustments())
                ' Wie beim Farbbereich: mit genau einer markierten Ebene nur auf ihr.
                Dim confinePlan = BuildSelectedAnnotationConfinePlan()
                Dim result = Await Task.Run(Function()
                                                    If rendered Is Nothing Then Return (Mask:=DirectCast(Nothing, SKBitmap), Bounds:=SKRectI.Empty)
                                                    Dim bounds As SKRectI
                                                    Dim uhr = Diagnostics.Stopwatch.StartNew()
                                                    Dim mask = ImageProcessor.BuildLuminanceRangeMask(rendered, from, [to], feather, bounds)
                                                    PerformanceTraceService.Record("Bereichsmaske: Helligkeit bilden", uhr.Elapsed.TotalMilliseconds)
                                                    If Not ConfineToPlan(mask, confinePlan, bounds) Then
                                                        mask?.Dispose()
                                                        Return (Mask:=DirectCast(Nothing, SKBitmap), Bounds:=SKRectI.Empty)
                                                    End If
                                                    Return (Mask:=mask, Bounds:=bounds)
                                            End Function)
                If generation <> Volatile.Read(_rangeMaskGeneration) OrElse
                   Not String.Equals(requestedDocument, _currentImagePath, PathIdentity.Comparison) OrElse
                   Not IsExpectedRangeMaskMode("Luminance", isMask) Then
                    result.Mask?.Dispose()
                    Return
                End If
                Using mask = result.Mask
                    If mask Is Nothing Then Return
                    Using cut = ExtractMaskRegion(mask, result.Bounds)
                        If cut Is Nothing Then Return
                        If isMask Then _pendingRangeKind = "Luminance" : _pendingRangeSampleX = 0 : _pendingRangeSampleY = 0
                        If captureUndo Then PushUndo(LocalizationService.T("Helligkeitsbereich ausgewählt"))
                        ' Wie beim Farbbereich: ein Reglerzug (captureUndo=False) zeichnet nach und
                        ' ersetzt, statt sich mit der vorigen Auswahl zu vereinigen.
                        ApplySelectionCandidate(cut, result.Bounds, "MagicWand", Nothing, Nothing,
                                                isMask:=isMask, forceNew:=isMask OrElse Not captureUndo)
                        If editingMaskId <> "" Then _editingLayerMaskId = editingMaskId
                    End Using
                End Using
                If isMask Then PersistRangeMaskIfEditing()
                StatusText = LocalizationService.T("Luminanzbereichsmaske gesetzt")
            Finally
                _rangeMaskGate.Release()
            End Try
        End Function
    End Class

End Namespace
