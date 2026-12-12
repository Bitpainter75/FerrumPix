Imports System
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Threading
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Was die Buehne zeigt, solange ALT ueber einem Regler gilt (Controls.AltPreview): statt
    ''' des Fotos die Stellen, an denen der Regler wirkt oder anschlaegt.
    '''
    ''' NUR ANSICHT. Alles laeuft ueber den Werkzeugkanal (<see cref="ToolPreviewImage"/>) und liest
    ''' die fertige Szene oder rechnet ein eigenes Bild; Rezept, Verlauf, Szene, Histogramm und jeder
    ''' Ausgabeweg sehen davon nichts.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Der Name dieses Halters im Vorschaukanal (<see cref="_vorschauQuelle"/>).</summary>
        Private Const AltPreviewHolder As String = "AltVorschau"

        ''' <summary>Das Maskieren der Schaerfe hat seinen eigenen Halter und seine eigene Kantenkarte
        ''' (<see cref="BeginSharpenMaskPreview"/>), aber dieselbe Geste.</summary>
        Private Const SharpenMaskTarget As String = NameOf(SharpenMasking)

        ''' <summary>Der Regler, dessen Ansicht gewuenscht ist, sonst leer. Gewuenscht heisst nicht
        ''' gezeigt: eine Rechnung im Hintergrund prueft damit, ob ihr Ergebnis noch jemand will.</summary>
        Private _altPreviewTarget As String = ""

        ''' <summary>Ist die Ansicht dieses Reglers gewuenscht? So und nicht "steht sie": wer ALT
        ''' loslaesst, waehrend noch gerechnet wird, will sie auch dann nicht mehr.</summary>
        Public Function IsAltPreviewWanted(target As String) As Boolean
            If String.Equals(target, SharpenMaskTarget, StringComparison.Ordinal) Then Return _sharpenMaskPreviewWanted
            Return _altPreviewTarget.Length > 0 AndAlso String.Equals(_altPreviewTarget, target, StringComparison.Ordinal)
        End Function

        ''' <summary>Zeigt die Ansicht zu einem Regler. <paramref name="target"/> ist der Name aus dem
        ''' XAML (AltPreview.Target). Belichtung, Lichter und Weiss zeigen, was oben beschnitten ist,
        ''' Tiefen und Schwarz, was unten, wie im Referenzprogramm
        ''' (<see cref="ImageProcessor.RenderClippingView"/>). Farbmischer, Farbgradierung und Mitteltoene zeigen ihr
        ''' Gewicht je Bildpunkt (<see cref="ImageProcessor.RenderSliderInfluence"/>). Mehrfach aufzurufen
        ''' ist harmlos.</summary>
        Public Sub BeginAltPreview(target As String)
            If String.IsNullOrEmpty(target) OrElse IsAltPreviewWanted(target) Then Return
            EndAltPreview()
            If String.Equals(target, SharpenMaskTarget, StringComparison.Ordinal) Then
                BeginSharpenMaskPreview()
                Return
            End If
            If _isDocumentLoading OrElse _documentLoadDepth > 0 OrElse _sceneSk Is Nothing Then Return
            ' Bedienen die Regler ein Objekt, steht dessen Bild nicht in der Szene (es zeichnet der
            ' Kompositor darueber), und die Gewichte waeren die des Fotos. Bedienen sie eine
            ' Korrekturebene, gilt das Zweite auch; ihr Anschlag steht dagegen in der Szene.
            If IsObjectAdjustModeActive() Then Return
            If IsSelectionAdjustModeActive() AndAlso ImageProcessor.SliderInfluenceFor(target, _selectedHslBand) IsNot Nothing Then Return
            ' Ein Kanal, ein Halter: was ein anderes Werkzeug zeigt, bleibt stehen.
            If Not String.IsNullOrEmpty(_vorschauQuelle) Then Return
            _altPreviewTarget = target
            ' Zeichnet gerade die Karte des Fensters den Zug, ist die Szene der Stand VOR dem Zug. Ab
            ' hier rechnet er auf dem Szenenweg weiter, und der ausstehende Wert holt sie nach.
            If _gpuDragDisplayActive Then
                StopGpuDragDisplay("Ansicht unter ALT")
                MarkPreviewPending()
                RestartPreviewTimer(1.0)
            End If
            RefreshAltPreview()
        End Sub

        ''' <summary>Beendet jede Ansicht unter ALT, auch die des Maskierens, und gibt die Buehne frei.</summary>
        Public Sub EndAltPreview()
            If Not Dispatcher.UIThread.CheckAccess() Then
                Dispatcher.UIThread.Post(AddressOf EndAltPreview)
                Return
            End If
            If _sharpenMaskPreviewWanted Then EndSharpenMaskPreview()
            _altPreviewTarget = ""
            _influenceShownKey = ""
            If Not String.Equals(_vorschauQuelle, AltPreviewHolder, StringComparison.Ordinal) Then Return
            ToolPreviewImage = Nothing
            _vorschauQuelle = ""
        End Sub

        ''' <summary>Bringt die Ansicht auf den Stand der Szene. Gerufen beim Einschalten und nach jedem
        ''' Bild, das in der Szene landet; ohne gewuenschte Ansicht kommt niemand hierher.</summary>
        Private Sub RefreshAltPreview()
            Select Case _altPreviewTarget
                Case NameOf(Exposure), NameOf(Highlights), NameOf(Whites)
                    ShowAltPreview(ImageProcessor.RenderClippingView(_sceneSk, lowEnd:=False))
                Case NameOf(ShadowsLevel), NameOf(Blacks)
                    ShowAltPreview(ImageProcessor.RenderClippingView(_sceneSk, lowEnd:=True))
                Case Else
                    RequestSliderInfluence()
            End Select
        End Sub

        ''' <summary>Name der Gewichte, die gerade stehen (<see cref="ImageProcessor.SliderInfluenceKey"/>).</summary>
        Private _influenceShownKey As String = ""
        Private _influenceRunning As Boolean = False

        ''' <summary>Rechnet die Gewichte des Reglers im Hintergrund und zeigt sie. Steht schon die
        ''' gueltige Ansicht, geschieht nichts: der gezogene Regler selbst aendert seine Gewichte nicht.</summary>
        Private Sub RequestSliderInfluence()
            If _influenceRunning Then Return
            Dim target = _altPreviewTarget
            Dim influence = ImageProcessor.SliderInfluenceFor(target, _selectedHslBand)
            Dim source = GetPreviewSource()
            If influence Is Nothing OrElse source Is Nothing Then Return
            Dim adj = GetSceneAdjustments()
            Dim version = _mixerVersion
            Dim key = ImageProcessor.SliderInfluenceKey(source, adj, influence, version)
            If String.Equals(_influenceShownKey, key, StringComparison.Ordinal) Then Return

            _influenceRunning = True
            ' Haelt die Quelle fest wie ein Vorschaulauf (TryDisposeStalePreviewSources), ohne einen
            ' laufenden abzubrechen.
            Interlocked.Increment(_activePreviewRenders)
            Dim work = Task.Run(Function() ImageProcessor.RenderSliderInfluence(source, adj, influence, version))
            work.ContinueWith(Sub(finished)
                                  _influenceRunning = False
                                  RegisterPreviewRenderEnd()
                                  If finished.IsFaulted Then
                                      DiagnosticLogService.LogException("Editor.AltVorschau", finished.Exception)
                                      Return
                                  End If
                                  If Not String.Equals(_altPreviewTarget, target, StringComparison.Ordinal) Then
                                      ' Losgelassen oder schon beim naechsten Regler.
                                      finished.Result?.Dispose()
                                      If _altPreviewTarget.Length > 0 Then RefreshAltPreview()
                                      Return
                                  End If
                                  ' Auch ohne Bild gemerkt: ein zweiter Versuch braechte wieder keines.
                                  _influenceShownKey = key
                                  ShowAltPreview(finished.Result)
                                  ' Hat sich waehrend der Rechnung etwas anderes geaendert, zieht sie nach.
                                  RequestSliderInfluence()
                              End Sub, CancellationToken.None, TaskContinuationOptions.None,
                              TaskScheduler.FromCurrentSynchronizationContext())
        End Sub

        ''' <summary>Legt ein Bild in den Werkzeugkanal und uebernimmt es dabei.</summary>
        Private Sub ShowAltPreview(view As SkiaSharp.SKBitmap)
            If view Is Nothing Then Return
            Using view
                If Not String.IsNullOrEmpty(_vorschauQuelle) AndAlso
                   Not String.Equals(_vorschauQuelle, AltPreviewHolder, StringComparison.Ordinal) Then Return
                ToolPreviewImage = ImageOrientationService.ToAvaloniaBitmapFast(view)
                _vorschauQuelle = AltPreviewHolder
            End Using
        End Sub

    End Class

End Namespace
