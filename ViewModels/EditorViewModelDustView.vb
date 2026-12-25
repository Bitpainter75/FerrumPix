Imports System
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Services
Imports ReactiveUI
Imports SkiaSharp

Namespace ViewModels

    ''' <summary>Flecken anzeigen beim Reparaturpinsel und beim Stempel: statt des Fotos steht die graue
    ''' Ansicht aus <see cref="DustViewService"/> auf der Buehne, der Pinsel arbeitet darunter normal.
    '''
    ''' NUR ANSICHT, wie die Ansichten unter ALT: sie liegt im Werkzeugkanal
    ''' (<see cref="ToolPreviewImage"/>) und liest eine Kopie der Szene. Rezept, Verlauf, Szene,
    ''' Histogramm und jeder Ausgabeweg sehen davon nichts. Gerechnet wird auf der Szene samt Retusche;
    ''' was der Kompositor darueberlegt (Texte, Formen, Bildebenen), fehlt darin.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Der Name dieses Halters im Vorschaukanal (<see cref="_vorschauQuelle"/>).</summary>
        Private Const DustViewHolder As String = "Flecken"

        Private _showDustView As Boolean = False
        Private _dustSensitivity As Double = Math.Max(0, Math.Min(100, AppSettingsService.Load().EditorDustSensitivity))

        ''' <summary>Die Karte zum Szenenstand <see cref="_dustMapVersion"/>. Sie bleibt liegen, solange
        ''' die Ansicht an ist, damit der Regler nur neu verstaerkt.</summary>
        Private _dustMap As DustViewService.DustMap
        Private _dustMapVersion As Long = -1

        ''' <summary>Was gerade auf der Buehne steht.</summary>
        Private _dustShownVersion As Long = -1
        Private _dustShownSensitivity As Double = -1

        Private _dustRunning As Boolean = False

        ''' <summary>Steigt, wenn ein laufendes Ergebnis nicht mehr gezeigt werden darf: Ansicht aus oder
        ''' anderes Bild.</summary>
        Private _dustGeneration As Integer = 0

        ''' <summary>Den Schalter gibt es beim Reparaturpinsel und beim Stempel, nicht beim Verwischen.</summary>
        Public ReadOnly Property IsDustViewAvailable As Boolean
            Get
                Return IsRepairMode OrElse IsCloneMode
            End Get
        End Property

        ''' <summary>Ist die Ansicht eingeschaltet? Sie bleibt es ueber einen Bildwechsel hinweg und geht
        ''' beim Verlassen des Werkzeugs aus. Weder im Bild noch in den Einstellungen gemerkt.</summary>
        Public Property ShowDustView As Boolean
            Get
                Return _showDustView
            End Get
            Set(value As Boolean)
                If value AndAlso Not IsDustViewAvailable Then value = False
                If _showDustView = value Then Return
                _showDustView = value
                Me.RaisePropertyChanged(NameOf(ShowDustView))
                If value Then
                    RefreshDustView()
                Else
                    ClearDustView()
                    RememberDustSensitivity()
                End If
            End Set
        End Property

        ''' <summary>Empfindlichkeit der Ansicht, 0 bis 100. Hoeher zeigt schwaechere Flecken.</summary>
        Public Property DustSensitivity As Double
            Get
                Return _dustSensitivity
            End Get
            Set(value As Double)
                Dim clamped = Math.Round(Math.Max(0, Math.Min(100, value)))
                If _dustSensitivity = clamped Then Return
                Me.RaiseAndSetIfChanged(_dustSensitivity, clamped)
                RefreshDustView()
            End Set
        End Property

        ''' <summary>Merkt die Empfindlichkeit. Beim Ausschalten, beim Bildwechsel und beim Beenden, nicht
        ''' im Setter: der laeuft bei jedem Schritt des Reglers, und jeder waere ein Schreiben der
        ''' Einstellungsdatei.</summary>
        Private Sub RememberDustSensitivity()
            Dim value = _dustSensitivity
            If AppSettingsService.Load().EditorDustSensitivity = value Then Return
            AppSettingsService.Update(Sub(s) s.EditorDustSensitivity = value)
        End Sub

        ''' <summary>Werkzeug oder Malmodus haben gewechselt: ausserhalb von Reparaturpinsel und Stempel
        ''' ist der Schalter nicht zu sehen, also geht die Ansicht mit aus.</summary>
        Private Sub UpdateDustViewAvailability()
            If Not IsDustViewAvailable Then ShowDustView = False
            Me.RaisePropertyChanged(NameOf(IsDustViewAvailable))
        End Sub

        ''' <summary>Ein anderes Bild kommt oder das jetzige wird geschlossen: die Ansicht des alten geht
        ''' weg, der Schalter bleibt an.</summary>
        Private Sub SuspendDustView()
            If Not _showDustView Then Return
            ClearDustView()
            RememberDustSensitivity()
        End Sub

        Private Sub ClearDustView()
            _dustGeneration += 1
            _dustMap = Nothing
            _dustMapVersion = -1
            _dustShownVersion = -1
            _dustShownSensitivity = -1
            If Not String.Equals(_vorschauQuelle, DustViewHolder, StringComparison.Ordinal) Then Return
            ToolPreviewImage = Nothing
            _vorschauQuelle = ""
        End Sub

        ''' <summary>Bringt die Ansicht auf den Stand der Szene und des Reglers. Gerufen nach jedem Bild,
        ''' das in der Szene landet, und nach jedem Schritt des Reglers; steht schon das Richtige,
        ''' geschieht nichts. Es rechnet hoechstens EIN Lauf, der naechste holt den letzten Stand.</summary>
        Private Sub RefreshDustView()
            If Not _showDustView OrElse _dustRunning Then Return
            If _isDocumentLoading OrElse _documentLoadDepth > 0 OrElse _sceneSk Is Nothing Then Return
            ' Ein Kanal, ein Halter: was ein anderes Werkzeug zeigt, bleibt stehen.
            Dim holdsChannel = String.Equals(_vorschauQuelle, DustViewHolder, StringComparison.Ordinal)
            If Not holdsChannel AndAlso Not String.IsNullOrEmpty(_vorschauQuelle) Then Return

            Dim version = _sceneContentVersion
            Dim sensitivity = _dustSensitivity
            If holdsChannel AndAlso _dustShownVersion = version AndAlso _dustShownSensitivity = sensitivity Then Return

            Dim generation = _dustGeneration
            Dim map = If(_dustMapVersion = version, _dustMap, Nothing)
            ' Eine Kopie: die Szene wird auf diesem Faden ersetzt und freigegeben, waehrend gerechnet wird.
            Dim scene = If(map Is Nothing, ImageProcessor.CopyBitmap(_sceneSk, SKColorType.Bgra8888), Nothing)
            If map Is Nothing AndAlso scene Is Nothing Then Return

            _dustRunning = True
            Dim work = Task.Run(Function()
                                    Dim used = map
                                    If used Is Nothing Then
                                        Using scene
                                            used = DustViewService.BuildMap(scene)
                                        End Using
                                    End If
                                    Return (Map:=used, View:=DustViewService.Render(used, sensitivity))
                                End Function)
            work.ContinueWith(Sub(finished)
                                  _dustRunning = False
                                  If finished.IsFaulted Then
                                      DiagnosticLogService.LogException("Editor.FleckenAnzeigen", finished.Exception)
                                      Return
                                  End If
                                  Dim view = finished.Result.View
                                  If view Is Nothing Then Return
                                  Using view
                                      ' Ein neuerer Szenenstand oder ein anderes Bild macht das Ergebnis
                                      ' wertlos. Ein weitergezogener Regler nicht: sonst staende die
                                      ' Ansicht waehrend des ganzen Zugs still.
                                      If generation = _dustGeneration AndAlso version = _sceneContentVersion Then
                                          _dustMap = finished.Result.Map
                                          _dustMapVersion = version
                                          ShowDustViewImage(view, version, sensitivity)
                                      End If
                                  End Using
                                  RefreshDustView()
                              End Sub, CancellationToken.None, TaskContinuationOptions.None,
                              TaskScheduler.FromCurrentSynchronizationContext())
        End Sub

        Private Sub ShowDustViewImage(view As SKBitmap, version As Long, sensitivity As Double)
            If Not String.IsNullOrEmpty(_vorschauQuelle) AndAlso
               Not String.Equals(_vorschauQuelle, DustViewHolder, StringComparison.Ordinal) Then Return
            ToolPreviewImage = ImageOrientationService.ToAvaloniaBitmapFast(view)
            _vorschauQuelle = DustViewHolder
            _dustShownVersion = version
            _dustShownSensitivity = sensitivity
        End Sub

    End Class

End Namespace
