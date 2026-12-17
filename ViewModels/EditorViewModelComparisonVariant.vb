Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports ReactiveUI
Imports SkiaSharp

Namespace ViewModels

    Partial Public Class EditorViewModel

        ''' <summary>Ein Eintrag der Variantenwahl im Aufklapper am Vergleich.</summary>
        Public NotInheritable Class ComparisonVariantChoice
            Public Sub New(id As String, label As String, isSelected As Boolean)
                Me.Id = id
                Me.Label = label
                Me.IsSelected = isSelected
            End Sub

            ''' <summary>Leer für die Standardvariante, sonst die Kennung der Variante.</summary>
            Public ReadOnly Property Id As String
            Public ReadOnly Property Label As String
            Public ReadOnly Property IsSelected As Boolean
        End Class

        ''' <summary>Hat die geöffnete RAW Varianten, deren gespeicherten Stand die Vorher-Seite
        ''' zeigen kann? Nur dann stehen sie im Aufklapper; eine Datei ohne zusätzliche Variante hat
        ''' nur sich selbst, und das ist schon die eigene Entwicklung.</summary>
        Public ReadOnly Property HasComparisonVariants As Boolean
            Get
                If Not CanShowVariants Then Return False
                Return RawSidecarService.ReadVariants(_currentImagePath).Count > 0
            End Get
        End Property

        ''' <summary>Gibt es für die Vorher-Seite überhaupt etwas zu wählen? Sonst bleibt der
        ''' Aufklapper am Vergleich weg.</summary>
        Public ReadOnly Property CanChooseComparisonSource As Boolean
            Get
                Return CanCompareWithCameraJpeg OrElse HasComparisonVariants
            End Get
        End Property

        ''' <summary>Steht auf der Vorher-Seite etwas anderes als die eigene Entwicklung?</summary>
        Public ReadOnly Property IsComparisonSourceChanged As Boolean
            Get
                Return _compareWithCameraJpeg OrElse _compareVariantId IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property IsComparingOwnDevelopment As Boolean
            Get
                Return Not IsComparisonSourceChanged
            End Get
        End Property

        ''' <summary>Alle Varianten der Datei für den Aufklapper: "Standard" und jede zusätzliche,
        ''' auch die gerade geöffnete. Gewählt zeigt jede ihren zuletzt GESPEICHERTEN Stand aus der
        ''' Begleitdatei, die geöffnete also den Stand vor den ungespeicherten Änderungen.</summary>
        Public ReadOnly Property ComparisonVariantChoices As IReadOnlyList(Of ComparisonVariantChoice)
            Get
                Dim result As New List(Of ComparisonVariantChoice)()
                If Not HasComparisonVariants Then Return result
                Try
                    Dim openId = VariantKey.IdOf(CurrentItemPath)
                    result.Add(New ComparisonVariantChoice("", ComparisonVariantLabel(GalleryViewModel.DefaultVariantName(), openId.Length = 0),
                                                           String.Equals(_compareVariantId, "", StringComparison.Ordinal)))
                    For Each sidecarVariant In RawSidecarService.ReadVariants(_currentImagePath)
                        result.Add(New ComparisonVariantChoice(sidecarVariant.Id,
                                                               ComparisonVariantLabel(sidecarVariant.Name, String.Equals(sidecarVariant.Id, openId, StringComparison.OrdinalIgnoreCase)),
                                                               String.Equals(sidecarVariant.Id, _compareVariantId, StringComparison.OrdinalIgnoreCase)))
                    Next
                Catch ex As Exception
                    DiagnosticLogService.LogException("Editor.ComparisonVariant", ex)
                End Try
                Return result
            End Get
        End Property

        ''' <summary>Die geöffnete Variante ist in der Liste gekennzeichnet: gewählt zeigt sie links
        ''' ihren gespeicherten Stand, rechts den jetzigen.</summary>
        Private Shared Function ComparisonVariantLabel(name As String, isOpen As Boolean) As String
            If Not isOpen Then Return name
            Return String.Format(LocalizationService.T("{0} (geöffnet)"), name)
        End Function

        ''' <summary>Die Variante, deren gespeicherter Stand auf der Vorher-Seite steht: Nothing für
        ''' keine, leer für die Standardvariante, sonst ihre Kennung.
        '''
        ''' <para>Wie die Kamera-Wahl NICHT gemerkt: jedes Bild und jeder Wechsel der Variante
        ''' beginnt bei der eigenen Entwicklung (RefreshCameraJpegComparisonState). Eine Kennung, die
        ''' die Datei nicht trägt, prallt ab, statt eine Wahl zu setzen, die still nichts täte.</para></summary>
        Public Property CompareVariantId As String
            Get
                Return _compareVariantId
            End Get
            Set(value As String)
                Dim known = If(value Is Nothing, Nothing, FindComparisonVariant(value))
                If String.Equals(_compareVariantId, known, StringComparison.Ordinal) Then Return
                _compareVariantId = known
                _compareVariantName = If(known Is Nothing, "", ComparisonVariantName(known))
                ' Die Vorher-Seite hat genau EINE Quelle: eine Variante löst das Kamerabild ab.
                If known IsNot Nothing AndAlso _compareWithCameraJpeg Then
                    _compareWithCameraJpeg = False
                    Me.RaisePropertyChanged(NameOf(CompareWithCameraJpeg))
                End If
                Me.RaisePropertyChanged(NameOf(CompareVariantId))
                RaiseComparisonSourceState()
                ' Wie beim Kamerabild: die Vorher-Seite ist gerechnet, also neu rendern; eine
                ' Anzeigewahl ist keine Bearbeitung.
                If _showBeforeImage Then SchedulePreviewUpdate(markDirty:=False)
                InvalidateZoomDetailBefore()
            End Set
        End Property

        ''' <summary>Die Kennung, wie die Datei sie führt, oder Nothing, wenn sie dort nicht steht.
        ''' Leer heisst Standardvariante und gilt, sobald die Datei überhaupt Varianten hat.</summary>
        Private Function FindComparisonVariant(variantId As String) As String
            If Not HasComparisonVariants Then Return Nothing
            If variantId.Length = 0 Then Return ""
            Dim found = RawSidecarService.ReadVariants(_currentImagePath).
                FirstOrDefault(Function(v) String.Equals(v.Id, variantId, StringComparison.OrdinalIgnoreCase))
            Return found?.Id
        End Function

        ''' <summary>Der Name einer zusätzlichen Variante; leer für die Standardvariante, deren Name
        ''' nur die Übersetzung von "Standard" ist und an keinem Umbenennen hängt.</summary>
        Private Function ComparisonVariantName(variantId As String) As String
            If String.IsNullOrEmpty(variantId) Then Return ""
            Return RawSidecarService.VariantName(VariantKey.Make(_currentImagePath, variantId))
        End Function

        ''' <summary>Setzt die Wahl still zurück, ohne Meldung und ohne Render: für den Bildwechsel,
        ''' der beides ohnehin selbst anstösst.</summary>
        Private Sub ClearComparisonVariant()
            _compareVariantId = Nothing
            _compareVariantName = ""
        End Sub

        ''' <summary>Gibt es die gewählte Variante noch, und heisst sie noch so? Gelöscht oder
        ''' umbenannt fällt die Vorher-Seite auf die eigene Entwicklung zurück. Umbenannt auch: die
        ''' Wahl galt der Variante unter dem Namen, den man gesehen hat, und ein Eintrag, der unter
        ''' der Hand anders heisst, wäre genau der Vergleich, der etwas anderes sagt, als man glaubt.</summary>
        Private Sub ValidateComparisonVariant()
            If _compareVariantId Is Nothing Then Return
            Dim stillThere = FindComparisonVariant(_compareVariantId) IsNot Nothing AndAlso
                             String.Equals(ComparisonVariantName(_compareVariantId), _compareVariantName, StringComparison.Ordinal)
            If stillThere Then Return
            ClearComparisonVariant()
            Me.RaisePropertyChanged(NameOf(CompareVariantId))
            RaiseComparisonSourceState()
            ' Mitten im Laden eines Bildes rendert dessen eigener Ablauf; hier nur ausserhalb davon.
            If _documentLoadDepth = 0 Then
                If _showBeforeImage Then SchedulePreviewUpdate(markDirty:=False)
                InvalidateZoomDetailBefore()
            End If
        End Sub

        Private Sub RaiseComparisonSourceState()
            Me.RaisePropertyChanged(NameOf(CompareVariantId))
            Me.RaisePropertyChanged(NameOf(HasComparisonVariants))
            Me.RaisePropertyChanged(NameOf(CanChooseComparisonSource))
            Me.RaisePropertyChanged(NameOf(IsComparisonSourceChanged))
            Me.RaisePropertyChanged(NameOf(IsComparingOwnDevelopment))
            Me.RaisePropertyChanged(NameOf(ComparisonVariantChoices))
        End Sub

        ''' <summary>Nach dem Speichern in die Begleitdatei: zeigt die Vorher-Seite einen gespeicherten
        ''' Stand, kann es eben dieser gewesen sein. Der Schlüssel trägt den Stand der Datei, der neue
        ''' Render holt also den neuen.</summary>
        Private Sub RefreshComparisonVariantAfterSave()
            If _compareVariantId Is Nothing Then Return
            ValidateComparisonVariant()
            If _compareVariantId Is Nothing Then Return
            If _showBeforeImage Then SchedulePreviewUpdate(markDirty:=False)
            InvalidateZoomDetailBefore()
        End Sub

        ''' <summary>Kennung der gewählten Variante und Stand der Begleitdatei, für die Schlüssel der
        ''' Vorher-Seite. Mit dem Stand, weil die geöffnete Variante gewählt sein kann: nach dem
        ''' Speichern ist ihr gespeicherter Stand ein anderer.</summary>
        Private Shared Function ComparisonVariantStamp(path As String, variantId As String) As String
            Dim ticks As Long = 0
            Try
                Dim sidecar = RawSidecarService.SidecarPathFor(path)
                If File.Exists(sidecar) Then ticks = File.GetLastWriteTimeUtc(sidecar).Ticks
            Catch
                ' Ohne lesbaren Stand bleibt 0; das Rezept selbst liest der Render.
            End Try
            Return If(variantId, "") & "|" & ticks.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Liefert (und cached) die gewählte Variante als Vorher-Quelle der Bühne, auf die
        ''' Kante <paramref name="edge"/> wie der Datei-Decode. Nothing, wenn sie sich nicht
        ''' entwickeln lässt; der Aufrufer nimmt dann die eigene Entwicklung. Läuft im
        ''' Hintergrund-Render, der Tausch geht wie bei den anderen Vorher-Quellen über die
        ''' Stale-Liste.</summary>
        Private Function GetVariantComparisonSource(edge As Integer) As SKBitmap
            Dim path = _currentImagePath
            Dim variantId = _compareVariantId
            If variantId Is Nothing OrElse String.IsNullOrWhiteSpace(path) Then Return Nothing
            Dim key = OriginalDecodeKey(path) & "|variante|" & ComparisonVariantStamp(path, variantId) & "|" &
                      edge.ToString(Globalization.CultureInfo.InvariantCulture)
            SyncLock _previewSync
                If _variantComparisonSource IsNot Nothing AndAlso
                   String.Equals(_variantComparisonKey, key, StringComparison.Ordinal) Then
                    Return _variantComparisonSource
                End If
            End SyncLock
            Dim developed = DevelopComparisonVariant(path, variantId, edge)
            If developed Is Nothing Then
                ' Meist ist die Variante inzwischen fort: dann auch die Wahl zurücknehmen, damit
                ' der Aufklapper nicht weiter eine Quelle anhakt, die nicht zu sehen ist.
                Dispatcher.UIThread.Post(AddressOf ValidateComparisonVariant)
                Return Nothing
            End If
            SyncLock _previewSync
                If _variantComparisonSource IsNot Nothing Then _stalePreviewSources.Add(_variantComparisonSource)
                _variantComparisonSource = developed
                _variantComparisonKey = key
            End SyncLock
            Return developed
        End Function

        ''' <summary>Entwickelt den GESPEICHERTEN Stand einer Variante der Datei als Vorher-Quelle.
        ''' Gelesen wird nur; in die Begleitdatei schreibt hier nichts.
        '''
        ''' <para>Mit IHREM Rezept, wie der Betrachter sie im Vergleich entwickelt: Licht, Farbe,
        ''' Details, Masken, Objektiv, Rauschminderung und Belichtung in der RAW-Stufe. Zwei Dinge
        ''' kommen dagegen aus dem geöffneten Dokument, und beide aus demselben Grund: der
        ''' Vergleichsregler legt Vorher und Nachher deckungsgleich übereinander, und die
        ''' Vorher-Seite bekommt danach die Geometrie des geöffneten Rezepts, genau wie die eigene
        ''' Entwicklung ohne Anpassungen.</para>
        '''
        ''' <para>- Die GEOMETRIE der Variante (Zuschnitt, Drehung, Spiegeln, Begradigen,
        ''' Perspektive, Verformen, Größe, Leinwand) fällt weg. Bliebe sie, käme die Geometrie
        ''' zweimal auf das Bild, und eine Variante mit anderem Zuschnitt oder hochkant gedreht
        ''' würde in den Rahmen der anderen gestreckt.</para>
        ''' <para>- Die BESCHNITTE des Decodes (Sensorrand, Format der Kamera) sind die des
        ''' geöffneten Dokuments, wie in OriginalDecodeChoice: sie bestimmen Masse und Ausschnitt der
        ''' Quelle, auf die die Geometrie danach passen muss.</para></summary>
        Private Function DevelopComparisonVariant(path As String, variantId As String, maxDimension As Integer) As SKBitmap
            If String.IsNullOrWhiteSpace(path) OrElse variantId Is Nothing Then Return Nothing
            Try
                Dim key = VariantKey.Make(path, variantId)
                If Not RawSidecarService.VariantExists(key) Then Return Nothing
                Dim recipe = RawSidecarService.TryRead(key)
                If recipe Is Nothing Then Return Nothing
                Dim renderRecipe = recipe.Clone()
                renderRecipe.GeometryOperations = New List(Of GeometryOperation)()
                renderRecipe.RawSensorEdgeCrop = _rawSensorEdgeCrop
                renderRecipe.RawCameraAspectCrop = _rawCameraAspectCrop
                Return ImageProcessor.RenderPreviewBitmap(path, renderRecipe, maxDimension)
            Catch ex As Exception
                DiagnosticLogService.LogException("Editor.ComparisonVariant", ex)
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
