Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports SkiaSharp

Namespace Services

    ' ── Zwischenstaende vor dem Farbrauschen ─────────────────────────────────────
    '
    ' Der Speicher nach Geometrie und Farbrauschen (ColorNoiseState) trifft nur, solange Farbsaum,
    ' Geometrie UND Farbrauschen gleich bleiben. Ein Zug am Farbrauschen rechnete deshalb bei jedem
    ' Schritt Farbsaum und Geometrie neu, ein Zug an der Geometrie den Farbsaum, obwohl ihre Eingabe
    ' gleich blieb (Bestandsaufnahme 2026-12-05 an der Vorschau 3840: Farbsaum rund 145 ms, Geometrie
    ' rund 45 ms auf dem Prozessor; die Karte hat fuer beide keinen Shader). Zwei Staende davor:
    '
    ' - NACH DEM FARBSAUM: haengt nur an der Quelle und am Massstab des Farbsaums
    '   (DefringeScaleFor). Der Schluessel nennt genau diese Groessen, mehr liest die Stufe nicht.
    ' - NACH GEOMETRIE UND HINTERGRUND: der Schluessel des Speichers nach dem Farbrauschen, darin
    '   zusaetzlich das Farbrauschen auf den Ausgangswert gesetzt. Wie dort ist die Richtung des
    '   Irrtums gutartig: ein Feld, das nicht neutralisiert wird, kostet nur einen Treffer.
    '
    ' Gueltig wie ColorNoiseState nur fuer dieselbe Quelle (Identitaet, schwach gehalten) mit
    ' demselben Aenderungsstempel und nur, wo der Aufrufer eine gleichbleibende Quelle zusagt
    ' (useColorNoiseCache). Nie mit tiefem Bild an der Quelle: dort rechnen die Stufen das tiefe Bild,
    ' und der Speicher haelt nur 8 Bit.
    Partial Public Class ImageProcessor

        ''' <summary>Ein gemerkter Stand vor dem Farbrauschen.</summary>
        Private NotInheritable Class PreNoiseState
            Public Source As WeakReference(Of SKBitmap)
            Public Stamp As Long
            ''' Welcher Stand: nach dem Farbsaum oder nach der Geometrie.
            Public Stage As PreNoiseStage
            Public Key As String
            Public Bitmap As SKBitmap
        End Class

        Private Enum PreNoiseStage
            AfterDefringe = 1
            AfterGeometry = 2
        End Enum

        ''' <summary>Je Quelle hoechstens ein Stand jeder Art; Vorschau und Zugvorschau wechseln
        ''' sich ab, das Zoom-Detail bleibt wegen seiner Groesse draussen (PreNoiseStateMaxBytes).</summary>
        Private Const PreNoiseStateCount As Integer = 4
        ''' <summary>Hoechstens so viel Speicher fuer alle Staende zusammen.</summary>
        Private Const PreNoiseStateBudgetBytes As Long = 160L * 1024 * 1024
        ''' <summary>Ein einzelner Stand darf hoechstens so gross sein: eine Vorschau mit 3840 Punkten
        ''' Kante belegt rund 39 MB, ein Zoom-Detail mit 6144 bis 100 MB und verdraengte alles andere.
        ''' Zeigt die Karte die Vorschau in voller Groesse, wachsen beide Rahmen mit ihr
        ''' (PreviewScaledBudget); ein Zoom-Detail gibt es dann nicht.</summary>
        Private Const PreNoiseStateMaxBytes As Long = 64L * 1024 * 1024
        Private Shared ReadOnly _preNoiseStates As New List(Of PreNoiseState)()
        Private Shared ReadOnly _preNoiseStatesLock As New Object()

        ''' <summary>Die Schluessel beider Staende fuer diese Quelle und dieses Rezept; Nothing fuer einen
        ''' Stand, der nicht gemerkt wird. Nach dem Farbsaum nur, wenn danach noch Geometrie folgt
        ''' (sonst ist er derselbe wie der Stand nach der Geometrie); nach der Geometrie nur mit
        ''' Farbrauschen (ohne haelt ColorNoiseState denselben Stand).</summary>
        Private Shared Sub PreNoiseStateKeys(source As SKBitmap, adj As ImageAdjustments,
                                             ByRef defringeKey As String, ByRef geometryKey As String)
            defringeKey = Nothing
            geometryKey = Nothing
            If source Is Nothing OrElse adj Is Nothing OrElse adj.GlobalAdjustmentsHidden OrElse
               SelectionScopeIsEnabled(adj) OrElse DeepOf(source) IsNot Nothing Then Return
            If adj.DefringePurple AndAlso GeometrySteps(adj, source.Width, source.Height).Count > 0 Then
                ' Genau, was ApplyDefringeStageOwned liest: Schalter und Massstab. Die Quelle selbst
                ' traegt der Eintrag (Identitaet und Stempel).
                defringeKey = String.Format(CultureInfo.InvariantCulture, "defringe|{0}x{1}|{2:R}",
                                            source.Width, source.Height, DefringeScaleFor(source, adj))
            End If
            If adj.ColorNoiseReduction > 0 Then geometryKey = ComputePreNoiseGeometryKey(adj)
        End Sub

        ''' <summary>Schluessel des Stands nach Geometrie und Hintergrund: der Schluessel nach dem
        ''' Farbrauschen, darin auch das Farbrauschen neutralisiert.</summary>
        Private Shared Function ComputePreNoiseGeometryKey(adj As ImageAdjustments) As String
            Dim state = adj.Clone()
            Dim neutral = New ImageAdjustments()
            state.ColorNoiseReduction = neutral.ColorNoiseReduction
            state.ColorNoiseModel = neutral.ColorNoiseModel
            Return "geometry|" & ComputeColorNoiseCacheKey(state)
        End Function

        ''' <summary>Eine Abschrift des gemerkten Stands dieser Art fuer genau diese Quelle, diesen
        ''' Stempel und diesen Schluessel, oder Nothing. Die Abschrift gehoert dem Aufrufer.</summary>
        Private Shared Function TakePreNoiseState(source As SKBitmap, stamp As Long, stage As PreNoiseStage,
                                                  key As String) As SKBitmap
            If key Is Nothing Then Return Nothing
            SyncLock _preNoiseStatesLock
                For i = 0 To _preNoiseStates.Count - 1
                    Dim entry = _preNoiseStates(i)
                    Dim target As SKBitmap = Nothing
                    If entry.Stage <> stage OrElse Not entry.Source.TryGetTarget(target) OrElse
                       Not Object.ReferenceEquals(target, source) Then Continue For
                    If entry.Stamp <> stamp OrElse Not String.Equals(entry.Key, key, StringComparison.Ordinal) Then Return Nothing
                    _preNoiseStates.RemoveAt(i)
                    _preNoiseStates.Insert(0, entry)
                    Return CopyBitmap(entry.Bitmap)
                Next
            End SyncLock
            Return Nothing
        End Function

        ''' <summary>Merkt eine Abschrift von <paramref name="state"/>. Ein Eintrag derselben Quelle und
        ''' Art wird ersetzt; danach faellt, was ueber Zahl oder Speicherrahmen hinausgeht, ab dem am
        ''' laengsten nicht benutzten. Ist <paramref name="state"/> die Quelle selbst (keine Stufe hat
        ''' etwas getan), gibt es nichts zu sparen.</summary>
        Private Shared Sub RememberPreNoiseState(source As SKBitmap, stamp As Long, stage As PreNoiseStage,
                                                 key As String, state As SKBitmap)
            If key Is Nothing OrElse source Is Nothing OrElse state Is Nothing OrElse
               Object.ReferenceEquals(state, source) Then Return
            If CLng(state.RowBytes) * state.Height > PreviewScaledBudget(PreNoiseStateMaxBytes) Then Return
            Dim copy = CopyBitmap(state)
            If copy Is Nothing Then Return
            SyncLock _preNoiseStatesLock
                For i = _preNoiseStates.Count - 1 To 0 Step -1
                    Dim target As SKBitmap = Nothing
                    Dim entry = _preNoiseStates(i)
                    ' Dieselbe Quelle und Art oder eine Quelle, die es nicht mehr gibt: weg damit.
                    If Not entry.Source.TryGetTarget(target) OrElse
                       (entry.Stage = stage AndAlso Object.ReferenceEquals(target, source)) Then
                        entry.Bitmap.Dispose()
                        _preNoiseStates.RemoveAt(i)
                    End If
                Next
                _preNoiseStates.Insert(0, New PreNoiseState With {
                    .Source = New WeakReference(Of SKBitmap)(source), .Stamp = stamp, .Stage = stage,
                    .Key = key, .Bitmap = copy})
                Dim total = 0L
                For i = 0 To _preNoiseStates.Count - 1
                    total += CLng(_preNoiseStates(i).Bitmap.RowBytes) * _preNoiseStates(i).Bitmap.Height
                    If i >= PreNoiseStateCount OrElse total > PreviewScaledBudget(PreNoiseStateBudgetBytes) Then
                        For j = _preNoiseStates.Count - 1 To i Step -1
                            _preNoiseStates(j).Bitmap.Dispose()
                            _preNoiseStates.RemoveAt(j)
                        Next
                        Exit For
                    End If
                Next
            End SyncLock
        End Sub

        ''' <summary>Entsorgt alle Staende; gerufen mit dem Leeren des Basis-Caches.</summary>
        Private Shared Sub ClearPreNoiseStates()
            SyncLock _preNoiseStatesLock
                For Each entry In _preNoiseStates
                    entry.Bitmap.Dispose()
                Next
                _preNoiseStates.Clear()
            End SyncLock
        End Sub

        ''' <summary>Farbsaum, Geometrie und Hintergrund, mit den beiden Zwischenstaenden davor. Ohne
        ''' Schluessel (Aufrufer ohne gleichbleibende Quelle, tiefes Bild, Auswahl-Skopus) genau die
        ''' Stufen wie bisher.</summary>
        ''' <param name="geometryDeferred">True: die Geometrie steht noch aus und rechnet in der
        ''' Sitzung des Farbrauschens auf der Karte (ApplyColorNoiseStageCore).</param>
        Private Shared Function ApplyStagesBeforeColorNoise(processed As SKBitmap, source As SKBitmap,
                                                            adj As ImageAdjustments, ByRef owned As Boolean,
                                                            useStates As Boolean, stamp As Long,
                                                            ByRef geometryDeferred As Boolean) As SKBitmap
            geometryDeferred = False
            Dim defringeKey As String = Nothing, geometryKey As String = Nothing
            If useStates AndAlso Object.ReferenceEquals(processed, source) Then PreNoiseStateKeys(source, adj, defringeKey, geometryKey)

            ' Zuerst der spaetere Stand: er spart beide Stufen.
            Dim fromGeometry = If(geometryKey Is Nothing, Nothing,
                PerformanceTraceService.Measure("Pixel: Stand nach der Geometrie (Zwischenspeicher)",
                                                Function() TakePreNoiseState(source, stamp, PreNoiseStage.AfterGeometry, geometryKey)))
            If fromGeometry IsNot Nothing Then
                owned = True
                Return fromGeometry
            End If
            Dim fromDefringe = If(defringeKey Is Nothing, Nothing,
                PerformanceTraceService.Measure("Pixel: Stand nach dem Farbsaum (Zwischenspeicher)",
                                                Function() TakePreNoiseState(source, stamp, PreNoiseStage.AfterDefringe, defringeKey)))
            If fromDefringe IsNot Nothing Then
                processed = fromDefringe
                owned = True
            Else
                ' FARBSAUM ENTFERNEN VOR DER GEOMETRIE (ImageProcessorDefringe.vb): seine Fenster
                ' stehen in Punkten der Quelle, und er gehoert wie die Objektivkorrektur dem Bild.
                ' Er steht damit im Zwischenspeicher nach dem Farbrauschen und im Tonspeicher, deren
                ' Schluessel ihn ueber ComputeBaseKeyCore tragen. Aus laesst die Quelle unberuehrt.
                processed = ApplyDefringeStageOwned(processed, adj, owned)
                RememberPreNoiseState(source, stamp, PreNoiseStage.AfterDefringe, defringeKey, processed)
            End If
            ' Auf dem Kartenweg rechnet die Geometrie in der Sitzung des Farbrauschens
            ' (ImageProcessorGpuGeometry.vb); der Stand danach liegt dann nur auf der Karte und wird
            ' hier nicht gemerkt.
            If GeometryJoinsColorNoiseOnGpu(processed, adj) Then
                geometryDeferred = True
                Return processed
            End If
            processed = ApplyGeometryWithBackgroundOwned(processed, adj, owned)
            RememberPreNoiseState(source, stamp, PreNoiseStage.AfterGeometry, geometryKey, processed)
            Return processed
        End Function

        ''' <summary>Geometrie und Hintergrund auf dem Prozessor, mit dem Messpunkt der Geometrie.</summary>
        Private Shared Function ApplyGeometryWithBackgroundOwned(processed As SKBitmap, adj As ImageAdjustments,
                                                                 ByRef owned As Boolean) As SKBitmap
            ' Der Lambda darf den ByRef-Parameter nicht fassen: Besitz ueber eine lokale Kopie.
            Dim stageOwned = owned
            Dim staged = processed
            PerformanceTraceService.Measure("Pixel: Geometrie",
                Sub()
                    staged = ApplyGeometryPipelineOwned(staged, adj, stageOwned)
                    staged = ReplaceBitmapOwned(staged, RunStepWithDeep(staged, Function(b) ApplyDocumentBackground(b, adj)), stageOwned)
                End Sub)
            owned = stageOwned
            Return staged
        End Function

    End Class

End Namespace
