Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Eine Affinity-Datei im Editor oeffnen: mit ihren Ebenen oder mit der eingebetteten
    ''' Vorschau, samt der Frage dazu. Eigener Zustand ist nur, wie die offene Datei aufging. Gelesen
    ''' wird in <see cref="AffinityImportService"/>.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Wie die offene Affinity-Datei aufging. Gilt nur zusammen mit
        ''' <see cref="_affinityOpenPath"/>: das Neuladen desselben Dokuments (nach den Einstellungen)
        ''' fragt nicht noch einmal, sondern nimmt diese Wahl.</summary>
        Private Enum AffinityOpenMode
            PreviewOnly
            Layers
            IncompleteLayers
            ''' <summary>Mit Ebenen, ohne Frage: es fehlen nur Effekte, und das Bild liegt nahe an der
            ''' Vorschau. Die Statuszeile nennt, wie viele Ebenen ohne ihre Effekte kamen.</summary>
            LayersWithoutEffects
        End Enum

        Private _affinityOpenMode As AffinityOpenMode = AffinityOpenMode.PreviewOnly
        Private _affinityOpenPath As String = ""
        Private _affinityMissingEffects As Integer

        Private Sub RememberAffinityOpenMode(filePath As String, mode As AffinityOpenMode, Optional missingEffects As Integer = 0)
            _affinityOpenPath = If(filePath, "")
            _affinityOpenMode = mode
            _affinityMissingEffects = missingEffects
        End Sub

        ''' <summary>Was beim Oeffnen einer Affinity-Datei herauskommt. <see cref="Cancelled"/>: der
        ''' Anwender hat abgebrochen, oder es gibt nichts zu zeigen; das bisherige Dokument bleibt.</summary>
        Private NotInheritable Class AffinityDocumentLoad
            Public Property Adjustments As ImageAdjustments
            Public Property BaseImagePath As String = ""
            Public Property TempDir As String = ""
            Public Property Mode As AffinityOpenMode
            ''' <summary>Bei <see cref="AffinityOpenMode.LayersWithoutEffects"/> die Zahl der Ebenen ohne
            ''' ihre Effekte.</summary>
            Public Property MissingEffects As Integer
            Public Property Cancelled As Boolean
        End Class

        ''' <summary>Oeffnet eine Affinity-Datei fuer die Bearbeitung: mit ihren Ebenen, wenn sie sich
        ''' sicher lesen lassen, sonst mit der eingebetteten kleinen Vorschau.
        '''
        ''' Kommt alles an, oeffnet das Dokument ohne Frage, ebenso, wenn nur Effekte fehlen und das Bild
        ''' nahe an der Vorschau bleibt (die Statuszeile nennt sie). Fehlt etwas, nennt die Frage es und laesst
        ''' die Wahl zwischen den Ebenen, der Vorschau und Abbrechen; was nur die Farben oder weitere
        ''' Seiten betrifft, steht als Hinweis da. Nur beim Oeffnen: beim Blaettern
        ''' (LoadImageContentCore) bleibt es ohne Frage bei der Vorschau.
        '''
        ''' Beide Wege liefern ein Grundbild in einem eigenen Ordner, wie bei einer Photoshop-Datei mit
        ''' Ebenen: ein gespeichertes .fpx traegt dieses Bild und nicht die Affinity-Datei.</summary>
        ''' <param name="isReload">Der Editor laedt dasselbe Dokument nur neu. Dann gilt die Wahl von
        ''' vorhin, und es kommt kein Fenster.</param>
        Private Async Function LoadAffinityDocumentAsync(affinitySource As String, isReload As Boolean) As Task(Of AffinityDocumentLoad)
            If isReload AndAlso _affinityOpenMode = AffinityOpenMode.PreviewOnly AndAlso
               String.Equals(_affinityOpenPath, affinitySource, PathIdentity.Comparison) Then
                Return Await LoadAffinityPreviewAsync(affinitySource, Nothing, True)
            End If

            Dim imported = Await Task.Run(Function() AffinityImportService.Import(affinitySource))
            ' Auch beim Neuladen mit Fenster: hierher kommt es nur, wenn die Ebenen offen waren, und statt ihrer
            ' stuende sonst ohne ein Wort das kleine Bild da.
            If imported.Failure.HasValue Then Return Await LoadAffinityPreviewAsync(affinitySource, imported.Failure, isSilent:=False)
            DiagnosticLogService.LogAlways("Editor.AffinityImport",
                $"layers={imported.LayerCount} size={imported.Width}x{imported.Height} gaps={String.Join(",", imported.Gaps.Select(Function(g) g.Key.ToString() & "=" & g.Value.ToString()))} fonts={imported.MissingFonts.Count} pages={imported.PageCount} preview={imported.PreviewDifference:F1}")

            Dim withLayers As New AffinityDocumentLoad With {
                .Adjustments = imported.Adjustments, .BaseImagePath = imported.BaseImagePath, .TempDir = imported.TempDir,
                .Mode = If(imported.IsIncomplete, AffinityOpenMode.IncompleteLayers, AffinityOpenMode.Layers)}
            If imported.LacksOnlyMinorEffects Then
                withLayers.Mode = AffinityOpenMode.LayersWithoutEffects
                withLayers.MissingEffects = imported.Gaps(AffinityGap.Effect)
            End If
            If isReload Then Return withLayers

            ' Fehlen nur Effekte und bleibt das Bild nahe an der Vorschau, gibt es keine Frage: die Effekte
            ' nennt die Statuszeile, Farben und Seiten wie bei einer vollstaendigen Datei ein Hinweis.
            If withLayers.Mode = AffinityOpenMode.LayersWithoutEffects Then
                Dim documentNotes = AffinityDocumentNotes(imported)
                If documentNotes.Count > 0 Then
                    Await _mainVm.ShowMessageAsync(LocalizationService.T("Hinweis zur Affinity-Datei"), String.Join(" ", documentNotes))
                End If
                Return withLayers
            End If

            Dim notes = AffinityImportNotes(imported)
            If Not imported.IsIncomplete Then
                If notes.Count > 0 Then
                    Await _mainVm.ShowMessageAsync(LocalizationService.T("Hinweis zur Affinity-Datei"), String.Join(" ", notes))
                End If
                Return withLayers
            End If

            Dim previewSize = Await Task.Run(Function() AffinityPreviewService.TryGetPreviewSize(affinitySource))
            Dim choice As AffinityOpenChoice
            If previewSize.Width > 0 Then
                notes.Add(String.Format(LocalizationService.T("Die Vorschau in der Datei zeigt alles, hat aber nur {0} x {1} Pixel; das Dokument hat {2} x {3}. Die Affinity-Datei bleibt in jedem Fall unverändert."),
                                        previewSize.Width, previewSize.Height, imported.Width, imported.Height))
                choice = Await _mainVm.ShowAffinityOpenAsync(String.Join(" ", notes))
            Else
                Dim accepted = Await _mainVm.ShowConfirmAsync(LocalizationService.T("Nicht alles lässt sich als Ebene übernehmen"), String.Join(" ", notes),
                                                              LocalizationService.T("Mit Ebenen öffnen"), LocalizationService.T("Abbrechen"))
                choice = If(accepted, AffinityOpenChoice.WithLayers, AffinityOpenChoice.Cancelled)
            End If
            If choice = AffinityOpenChoice.WithLayers Then Return withLayers
            Try
                Directory.Delete(imported.TempDir, True)
            Catch
            End Try
            If choice = AffinityOpenChoice.Cancelled Then Return New AffinityDocumentLoad With {.Cancelled = True}
            ' Ausdruecklich gewaehlt: kein zweites Fenster.
            Return Await LoadAffinityPreviewAsync(affinitySource, Nothing, True)
        End Function

        ''' <summary>Die Saetze zu dem, was fehlt oder abweicht, und zu Farben und Seiten. Leer, wenn
        ''' es nichts zu sagen gibt.</summary>
        Private Shared Function AffinityImportNotes(imported As AffinityImportService.AffinityImportResult) As List(Of String)
            Dim notes As New List(Of String)()
            Dim amountOf = Function(gap As AffinityGap) As Integer
                               Dim amount = 0
                               imported.Gaps.TryGetValue(gap, amount)
                               Return amount
                           End Function
            Dim effects = amountOf(AffinityGap.Effect), adjustmentLayers = amountOf(AffinityGap.Adjustment)
            Dim missing = amountOf(AffinityGap.MissingLayer), uncertainTexts = amountOf(AffinityGap.UncertainText)
            Dim ignored = amountOf(AffinityGap.IgnoredProperty), reduced = amountOf(AffinityGap.ReducedEmbed)
            If missing > 0 Then notes.Add(String.Format(LocalizationService.T("Ebenen, die FerrumPix nicht lesen kann und die fehlen: {0}."), missing))
            If effects > 0 Then notes.Add(String.Format(LocalizationService.T("Ebenen ohne ihre Effekte wie Schatten, Schein oder Kontur: {0}."), effects))
            If adjustmentLayers > 0 Then notes.Add(String.Format(LocalizationService.T("Anpassungsebenen und Filter, die fehlen: {0}."), adjustmentLayers))
            If ignored > 0 Then notes.Add(String.Format(LocalizationService.T("Ebenen mit einer Mischmethode oder Eigenschaft, die FerrumPix nicht kennt: {0}."), ignored))
            If uncertainTexts > 0 Then notes.Add(String.Format(LocalizationService.T("Texte, die als Bild kommen und in Schrift oder Lage abweichen können: {0}."), uncertainTexts))
            If reduced > 0 Then notes.Add(String.Format(LocalizationService.T("Eingebettete Dokumente, die in der Datei nur verkleinert liegen und unscharf sind: {0}."), reduced))
            Dim fonts = PsdImportService.MissingFontsNotice(imported.MissingFonts)
            If fonts.Length > 0 Then notes.Add(fonts)
            If imported.DiffersFromPreview Then
                notes.Add(If(imported.Gaps.Count > 0 OrElse imported.MissingFonts.Count > 0,
                             LocalizationService.T("Das Ergebnis weicht sichtbar von der Vorschau in der Datei ab."),
                             LocalizationService.T("Das Ergebnis weicht sichtbar von der Vorschau in der Datei ab, ohne dass FerrumPix den Grund erkennt.")))
            End If
            notes.AddRange(AffinityDocumentNotes(imported))
            If imported.HasNoPreview Then notes.Add(LocalizationService.T("Die Datei enthält keine Vorschau, das Ergebnis ließ sich deshalb nicht vergleichen."))
            Return notes
        End Function

        ''' <summary>Die Saetze zum Dokument selbst, nicht zu dem, was fehlt: Farben und Seiten.</summary>
        Private Shared Function AffinityDocumentNotes(imported As AffinityImportService.AffinityImportResult) As List(Of String)
            Dim notes As New List(Of String)()
            If imported.HasForeignColors Then notes.Add(LocalizationService.T("Das Dokument ist in CMYK oder mit einem eigenen Farbprofil angelegt, die Farben können sichtbar abweichen."))
            If imported.PageCount > 1 Then notes.Add(String.Format(LocalizationService.T("Die Datei hat {0} Seiten, geöffnet wird die erste."), imported.PageCount))
            Return notes
        End Function

        ''' <summary>Die eingebettete Vorschau als flaches Grundbild. Das Fenster dazu nennt ihre Groesse:
        ''' wer das uebersieht, gibt ein Bild mit 512 Punkten fuer das Dokument aus.</summary>
        ''' <param name="failure">Warum es keine Ebenen gibt; Nothing, wenn die Vorschau gewaehlt ist.</param>
        ''' <param name="isSilent">Kein Fenster: neu geladen oder eben erst gewaehlt.</param>
        Private Async Function LoadAffinityPreviewAsync(affinitySource As String, failure As AffinityFormatException.FailureReason?,
                                                        isSilent As Boolean) As Task(Of AffinityDocumentLoad)
            Dim preview = Await Task.Run(Function() AffinityPreviewService.TryExtractToTempFile(affinitySource))
            If preview.BaseImagePath.Length = 0 Then
                Await _mainVm.ShowMessageAsync(LocalizationService.T("Öffnen fehlgeschlagen"),
                    LocalizationService.T("Aus dieser Affinity-Datei kann FerrumPix weder die Ebenen noch eine Vorschau lesen. Zum Bearbeiten das Dokument in Affinity als PSD oder TIFF exportieren und diese Datei öffnen."))
                Return New AffinityDocumentLoad With {.Cancelled = True}
            End If
            If Not isSilent Then
                Dim reason As String
                Select Case If(failure, AffinityFormatException.FailureReason.Damaged)
                    Case AffinityFormatException.FailureReason.UnknownVersion
                        reason = LocalizationService.T("Die Datei stammt aus einer Fassung von Affinity, deren Ebenen FerrumPix nicht lesen kann.")
                    Case AffinityFormatException.FailureReason.TooLarge
                        reason = LocalizationService.T("Das Dokument ist zu groß, um es mit seinen Ebenen zu öffnen.")
                    Case Else
                        reason = LocalizationService.T("Die Ebenen dieser Datei sind beschädigt und lassen sich nicht sicher lesen.")
                End Select
                Dim size = String.Format(LocalizationService.T("Geöffnet wird die eingebettete Vorschau mit {0} x {1} Pixeln, gleich wie groß das Dokument ist. Gespeichert wird immer eine neue Datei, die Affinity-Datei bleibt unverändert. Für die volle Auflösung das Dokument in Affinity als PSD oder TIFF exportieren und diese Datei öffnen."),
                                         preview.Width, preview.Height)
                Await _mainVm.ShowMessageAsync(LocalizationService.T("Nur eingebettete Vorschau"), reason & " " & size)
            End If
            Return New AffinityDocumentLoad With {.BaseImagePath = preview.BaseImagePath, .TempDir = preview.TempDir, .Mode = AffinityOpenMode.PreviewOnly}
        End Function

        ''' <summary>Der Zusatz in der Statuszeile bei einer Affinity-Datei: ob ihre Vorschau offen ist
        ''' oder ein Ebenenstapel, dem etwas fehlt. Beim Blaettern ist das der einzige Hinweis.</summary>
        Private Function AffinityStatusSuffix() As String
            If Not AffinityPreviewService.IsSupportedAffinity(_currentImagePath) Then Return ""
            If String.Equals(_affinityOpenPath, _currentImagePath, PathIdentity.Comparison) Then
                If _affinityOpenMode = AffinityOpenMode.Layers Then Return ""
                If _affinityOpenMode = AffinityOpenMode.IncompleteLayers Then Return "  •  " & LocalizationService.T("Ebenen unvollständig übernommen")
                If _affinityOpenMode = AffinityOpenMode.LayersWithoutEffects Then
                    Return "  •  " & String.Format(LocalizationService.T("Ebenen ohne ihre Effekte wie Schatten, Schein oder Kontur: {0}."), _affinityMissingEffects)
                End If
            End If
            Return "  •  " & LocalizationService.T("Nur eingebettete Vorschau")
        End Function

    End Class

End Namespace
