Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Threading
Imports SkiaSharp

Namespace Services

    ' DIE ANZEIGE IM REGLERZUG AUF DER KARTE DES FENSTERS.
    '
    ' Waehrend eines Zugs an einem Regler der Punktkette (Licht, Farbe, Kurve, Farbmischer ...)
    ' zeichnet das Fenster das Bild selbst: Ausgangsbild ist der Stand nach Geometrie und
    ' Farbrauschen, einmal je Zug auf die Karte gelegt. Je Schritt entstehen auf dem Prozessor nur
    ' Kette und Tabellen (DisplayFrame); Punktkette und raeumliche Stufen rechnet der Renderfaden
    ' mit dem Kontext des Fensters, ohne Zuruecklesen, ohne Szenenkopie, ohne Blit und ohne das
    ' Hochladen der Anzeige durch Avalonia.
    '
    ' DIE SZENE BLEIBT DIE WAHRHEIT. Nichts hier schreibt in die Szene des Editors, in den
    ' Zwischenspeicher der Basis, in eine Datei oder in den Export. Nach dem Loslassen rechnet die
    ' Vorschau wie bisher, und erst wenn ihr Bild steht, zeigt das Fenster wieder die Szene.
    '
    ' WAS DER WEG KANN, steht in DisplayFrameEligibility und BuildDisplayStages: die ganze
    ' Punktkette und die raeumlichen Stufen, deren Shader nichts zuruecklesen; den Dunst
    ' schaetzt der Rahmenbau vorher (ImageProcessorGpuDisplayHaze.vb). Alles andere
    ' (Farbflecken, manche Maskenebenen, Objekte, Auswahl-Skopus, Lichtquellen) laesst den
    ' Zug auf dem bisherigen Weg. Jedes Feld des Rezepts ist in DisplayFrameRecipeFields
    ' eingeordnet; ein neues Feld ohne Einordnung meldet der Pruefstand.
    Partial Public Class ImageProcessor

        ''' <summary>Was der Anzeigefaden ablegt und der Renderfaden liest. Wer daraus rechnet, sichert es
        ''' sich vorher (<see cref="TryUse"/>) und gibt es danach zurueck (<see cref="EndUse"/>); wer es
        ''' nicht mehr braucht, meldet es ab (<see cref="Retire"/>). Frei wird es mit dem letzten der
        ''' beiden, auf dessen Faden. So wartet der Anzeigefaden nie auf ein laufendes Rechnen.
        ''' Gehalten wird nur Speicher des Prozessors, keine Textur.</summary>
        Friend MustInherit Class DisplayObject
            Implements IDisposable

            Private ReadOnly _useLock As New Object()
            Private _uses As Integer
            Private _retired As Boolean
            Private _released As Boolean

            ''' <summary>False, wenn es schon abgemeldet ist; dann darf niemand mehr daraus lesen.</summary>
            Public Function TryUse() As Boolean
                SyncLock _useLock
                    If _retired Then Return False
                    _uses += 1
                    Return True
                End SyncLock
            End Function

            Public Sub EndUse()
                SyncLock _useLock
                    _uses -= 1
                    If Not _retired OrElse _uses > 0 OrElse _released Then Return
                    _released = True
                End SyncLock
                Release()
            End Sub

            ''' <summary>Kein neuer Leser mehr; freigegeben jetzt oder mit dem letzten, der noch liest.</summary>
            Public Sub Retire()
                SyncLock _useLock
                    _retired = True
                    If _uses > 0 OrElse _released Then Return
                    _released = True
                End SyncLock
                Release()
            End Sub

            ''' <summary>Dasselbe wie <see cref="Retire"/>, fuer Using und Aufraeumen.</summary>
            Public Sub Dispose() Implements IDisposable.Dispose
                Retire()
            End Sub

            Protected MustOverride Sub Release()
        End Class

        ''' <summary>Der Stand nach Geometrie und Farbrauschen fuer die Kartenanzeige, mit seinem
        ''' Namen. Gehoert dem Editor.</summary>
        Friend NotInheritable Class DisplayBase
            Inherits DisplayObject

            Public Property Bitmap As SKBitmap
            ''' <summary>Quelle, Groesse, Stempel und Rezept bis zum Farbrauschen, wie der Name der
            ''' gemerkten Textur der Punktkette.</summary>
            Public Property Key As String = ""
            ''' <summary>Nur der Rezeptteil (ComputeColorNoiseCacheKey).</summary>
            Public Property RecipeKey As String = ""
            Public Property SourceIdentityValue As Long
            Public Property SourceStamp As Long
            ''' <summary>Massstab der Ausgabe fuer die Schaerfe (DisplayOutputScale der Quelle).</summary>
            Public Property SourceWidth As Integer
            Public Property SourceHeight As Integer

            ''' <summary>Tonstatistik und Raster der oertlichen Basis (ImageProcessorGpuDisplayState.vb).</summary>
            Public ReadOnly Property ToneState As New DisplayToneState()

            ''' <summary>Hat der Vorlauf des Dunsts fuer dieses Bild Texturen im Bilddienst angelegt
            ''' (ImageProcessorGpuDisplayHaze.vb)?</summary>
            Public Property HazePreludeUsed As Boolean

            Private _toneCellMeans As LocalToneCellMeans
            Private ReadOnly _toneCellMeansLock As New Object()

            ''' <summary>Die Farbmittel je Rasterfeld der oertlichen Basis, einmal je Ausgangsbild
            ''' gerechnet (siehe <see cref="LocalToneCellMeans"/>).</summary>
            Public Function ToneCellMeans() As LocalToneCellMeans
                SyncLock _toneCellMeansLock
                    If _toneCellMeans Is Nothing AndAlso Bitmap IsNot Nothing Then _toneCellMeans = BuildLocalToneCellMeans(Bitmap)
                    Return _toneCellMeans
                End SyncLock
            End Function

            Private _opaque As Boolean?

            ''' <summary>Ist das Ausgangsbild deckend (IsFullyOpaque)? Einmal je Ausgangsbild gerechnet;
            ''' die Stufen der Anzeige aendern Alpha nicht, die Zwischenbilder sind es dann auch.</summary>
            Public Function IsOpaque() As Boolean
                SyncLock _toneCellMeansLock
                    If Not _opaque.HasValue Then _opaque = Bitmap IsNot Nothing AndAlso IsFullyOpaque(Bitmap)
                    Return _opaque.Value
                End SyncLock
            End Function

            Private _transparentFillArea As TransparentEdgeArea?

            ''' <summary>Die gedeckte Flaeche, auf der die Stufen am Rand zur Transparenz rechnen
            ''' (MeasureTransparentEdgeArea), einmal je Ausgangsbild gerechnet.</summary>
            Public Function TransparentFillArea() As TransparentEdgeArea
                If IsOpaque() Then Return Nothing
                SyncLock _toneCellMeansLock
                    If Not _transparentFillArea.HasValue Then _transparentFillArea = MeasureTransparentEdgeArea(Bitmap, TransparentEdgeFillArea(Bitmap))
                    Return _transparentFillArea.Value
                End SyncLock
            End Function

            Protected Overrides Sub Release()
                Bitmap?.Dispose()
                Bitmap = Nothing
                If HazePreludeUsed Then ReleaseHazePrelude(Me)
            End Sub
        End Class

        ''' <summary>DAS TEURE AN DER OERTLICHEN BASIS, VOR DER KETTE: je Rasterfeld das Farbmittel des
        ''' Bilds samt Deckung, wie in BuildLocalToneGrid. Es haengt nur an den Bildpunkten des
        ''' Ausgangsbilds (Quelle, Geometrie, Farbrauschen), nicht an einem Regler der Kette; erst
        ''' danach schickt BuildLocalToneGrid jedes Feld durch die Stufen vor den Tonzonen
        ''' (Belichtung, Weissabgleich, RAW-Stufe ...). Im Zug bleibt das Ausgangsbild dasselbe, also
        ''' auch diese Mittel: gemessen kostete das Mitteln im Fenster 24,7 ms je Rahmen. Der Schluessel
        ''' ist damit das Ausgangsbild selbst; ein neues (andere Quelle, Geometrie, Farbrauschen)
        ''' rechnet sie neu. Das Raster daraus ist Wert fuer Wert dasselbe wie aus
        ''' BuildLocalToneGridFor (Pruefung "Kartenanzeige: oertliche Basis aus dem Zwischenstand").</summary>
        Friend NotInheritable Class LocalToneCellMeans
            Public R As Single()
            Public G As Single()
            Public B As Single()
            Public HasValue As Boolean()
            Public Coverage As Single()
            Public Width As Integer
            Public Height As Integer
            Public StepSize As Integer
            Public OriginX As Integer
            Public OriginY As Integer
            Public VisibleEdge As Integer
        End Class

        ''' <summary>Wie oft Farbmittel gerechnet wurden; fuer den Pruefstand.</summary>
        Friend Shared DisplayToneMeansBuilt As Integer

        ''' <summary>Das Mitteln aus BuildLocalToneGrid, ohne die Stufen der Kette. Muss Schritt fuer
        ''' Schritt so rechnen wie dort, damit das Raster dasselbe bleibt. Nothing ohne 8-Bit-Format.</summary>
        Friend Shared Function BuildLocalToneCellMeans(source As SKBitmap) As LocalToneCellMeans
            Dim srcBuf As Byte() = Nothing
            Dim length, stride, ri, gi, bi, ai As Integer
            If Not TryRentRgbaLikeBuffer(source, srcBuf, length, stride, ri, gi, bi, ai) Then Return Nothing
            Interlocked.Increment(DisplayToneMeansBuilt)
            Try
                Dim width = source.Width, height = source.Height
                Dim srcPremul = source.AlphaType = SKAlphaType.Premul
                Dim bounds = VisibleBounds(srcBuf, stride, width, height, ai)
                If bounds.Width <= 0 OrElse bounds.Height <= 0 Then bounds = New SKRectI(0, 0, width, height)
                Dim originX = bounds.Left, originY = bounds.Top
                Dim boundsRight = bounds.Right, boundsBottom = bounds.Bottom
                Dim visibleEdge = Math.Max(bounds.Width, bounds.Height)
                Dim stepSize = LocalToneGridStep(visibleEdge)
                Dim gw = (bounds.Width + stepSize - 1) \ stepSize
                Dim gh = (bounds.Height + stepSize - 1) \ stepSize
                Dim means As New LocalToneCellMeans With {
                    .R = New Single(gw * gh - 1) {}, .G = New Single(gw * gh - 1) {}, .B = New Single(gw * gh - 1) {},
                    .HasValue = New Boolean(gw * gh - 1) {}, .Coverage = New Single(gw * gh - 1) {},
                    .Width = gw, .Height = gh, .StepSize = stepSize, .OriginX = originX, .OriginY = originY,
                    .VisibleEdge = visibleEdge}
                Dim buffer = srcBuf
                PerformanceTraceService.Measure("Kartenanzeige: oertliche Basis, Raster mitteln", Sub()
                ForEachRow(gw, gh,
                    Sub(gy)
                        Dim yStart = originY + gy * stepSize
                        Dim yEnd = Math.Min(boundsBottom, yStart + stepSize)
                        For gx = 0 To gw - 1
                            Dim xStart = originX + gx * stepSize
                            Dim xEnd = Math.Min(boundsRight, xStart + stepSize)
                            Dim sumR = 0.0F, sumG = 0.0F, sumB = 0.0F
                            Dim totalAlpha = 0.0F
                            For y = yStart To yEnd - 1
                                Dim row = y * stride
                                For x = xStart To xEnd - 1
                                    Dim o = row + x * 4
                                    Dim a = buffer(o + ai)
                                    If a = 0 Then Continue For
                                    Dim weight = a / 255.0F
                                    If a = 255 OrElse Not srcPremul Then
                                        sumR += buffer(o + ri) / 255.0F * weight
                                        sumG += buffer(o + gi) / 255.0F * weight
                                        sumB += buffer(o + bi) / 255.0F * weight
                                    Else
                                        Dim inv = 1.0F / a
                                        sumR += Math.Min(1.0F, buffer(o + ri) * inv) * weight
                                        sumG += Math.Min(1.0F, buffer(o + gi) * inv) * weight
                                        sumB += Math.Min(1.0F, buffer(o + bi) * inv) * weight
                                    End If
                                    totalAlpha += weight
                                Next
                            Next
                            Dim i = gy * gw + gx
                            If totalAlpha > 0 Then
                                means.R(i) = sumR / totalAlpha
                                means.G(i) = sumG / totalAlpha
                                means.B(i) = sumB / totalAlpha
                                means.HasValue(i) = True
                            End If
                            means.Coverage(i) = totalAlpha / ((xEnd - xStart) * (yEnd - yStart))
                        Next
                    End Sub)
                End Sub)
                Return means
            Finally
                ReturnPooledBuffer(srcBuf)
            End Try
        End Function

        ''' <summary>Das Raster der oertlichen Basis aus den gemerkten Farbmitteln: je Feld die Stufen
        ''' vor den Tonzonen und der Grauwert, Radien wie in BuildLocalToneGrid.</summary>
        Friend Shared Function LocalToneGridFromMeans(means As LocalToneCellMeans, chain As PointOpChain,
                                                      referenceEdge As Double) As LocalToneGrid
            If means Is Nothing Then Return Nothing
            EnsureGammaTables()
            Dim toLinear = _srgbToLinearTable
            Dim toGamma = _linearToSrgbTable
            Dim gw = means.Width, gh = means.Height
            Dim gray = New Single(gw * gh - 1) {}
            Dim withColor = chain.LocalShadowGain IsNot Nothing AndAlso chain.LocalShadowGainParameters.Surround > 0.0
            Dim colorR = If(withColor, New Single(gw * gh - 1) {}, Nothing)
            Dim colorG = If(withColor, New Single(gw * gh - 1) {}, Nothing)
            Dim colorB = If(withColor, New Single(gw * gh - 1) {}, Nothing)
            Dim restoreR As Single() = Nothing, restoreG As Single() = Nothing, restoreB As Single() = Nothing
            NewRestoreColorArrays(chain, gw * gh, colorR, colorG, colorB, restoreR, restoreG, restoreB)
            Dim withRestore = restoreR IsNot Nothing
            PerformanceTraceService.Measure("Kartenanzeige: oertliche Basis aus dem Zwischenstand", Sub()
            ForEachRow(gw, gh,
                Sub(gy)
                    For gx = 0 To gw - 1
                        Dim i = gy * gw + gx
                        If Not means.HasValue(i) Then Continue For
                        Dim rr = means.R(i), gg = means.G(i), bb = means.B(i)
                        If withRestore Then
                            ' Die Farbe fuer den Restore vor der Tonwertkurve, wie BuildLocalToneGrid.
                            ApplyStagesBeforeTone(rr, gg, bb, chain, toLinear, toGamma)
                            restoreR(i) = rr : restoreG(i) = gg : restoreB(i) = bb
                            ApplyToneBefore(rr, gg, bb, chain)
                        Else
                            ApplyStagesBeforeToneZones(rr, gg, bb, chain, toLinear, toGamma)
                        End If
                        gray(i) = LocalToneGray(rr, gg, bb, toLinear, toGamma)
                        If withColor Then colorR(i) = rr : colorG(i) = gg : colorB(i) = bb
                    Next
                End Sub)
            End Sub)
            Dim stepSize = means.StepSize
            Dim radii = LocalToneGridRadii(stepSize, means.VisibleEdge, referenceEdge)
            Return New LocalToneGrid With {
                .Gray = gray, .Coverage = CType(means.Coverage.Clone(), Single()), .Width = gw, .Height = gh, .StepSize = stepSize,
                .OriginX = means.OriginX, .OriginY = means.OriginY, .Radius = radii.Radius, .SmoothRadius = radii.SmoothRadius,
                .ColorR = colorR, .ColorG = colorG, .ColorB = colorB,
                .RestoreR = restoreR, .RestoreG = restoreG, .RestoreB = restoreB}
        End Function

        ''' <summary>Ein Bild der Kartenanzeige, unveraenderlich nach dem Bau: die Kette, ihre
        ''' Tabellen als Bilder im Speicher und die raeumlichen Stufen als Fabriken. Gerechnet wird
        ''' es erst auf dem Renderfaden (<see cref="RenderDisplayFrame"/>).</summary>
        Friend NotInheritable Class DisplayFrame
            Inherits DisplayObject

            Public Property Base As DisplayBase
            ''' <summary>Nothing, wenn die Kette nichts tut; dann laeuft das Ausgangsbild unveraendert
            ''' in die Stufen, wie auf dem Prozessor.</summary>
            Public Property Chain As PointOpChain
            Public Property Table As SKImage
            Public Property Dither As SKImage
            Public Property CubeA As SKImage
            Public Property CubeB As SKImage
            Public Property Guide As SKImage
            Public Property LocalBaseImage As SKImage
            Public Property LocalBase As LocalToneBase
            ''' <summary>Raster der oertlichen Basis, das erst auf der Karte geglaettet wird.</summary>
            Public Property GpuGrid As LocalToneGrid
            ''' <summary>Die oertliche Basis, die ganz auf der Karte entsteht, aus der Textur des
            ''' Ausgangsbilds; dann gibt es kein <see cref="GpuGrid"/>.</summary>
            Public Property CardBase As DisplayCardBase
            Public Property Stages As New List(Of (Name As String, Gpu As Func(Of GRContext, SKImage, SKSurface)))()
            Public Property Width As Integer
            Public Property Height As Integer
            Public Property Premul As Boolean
            Public Property Sequence As Long
            ''' <summary>Fassung 1 der Rauschschwelle: Schwelle mal Faktor fuer die Maske, die
            ''' RenderDisplayFrame aus dem Ausgangsbild (dem Bild vor der Kette) baut; 0 ohne.</summary>
            Public Property NoiseMaskLimit As Single
            ''' <summary>Die Maske dieses Renders fuer die Stufe Schaerfe; das Bild gehoert der Ablage.</summary>
            Public Property NoiseMaskHolder As New Runtime.CompilerServices.StrongBox(Of SKImage)()
            ''' <summary>Die Rauschfelder der Ablage, in der dieser Rahmen gerade gerechnet wird; fuer die
            ''' Koernung.</summary>
            Public Property NoiseFieldsHolder As New Runtime.CompilerServices.StrongBox(Of NoiseFieldStore)()
            ''' <summary>Masken und Tabellen der Korrekturebenen (BuildDisplayLayers).</summary>
            Public ReadOnly Property Owned As New List(Of IDisposable)()

            ''' <summary>Sichert den Rahmen samt seinem Ausgangsbild fuer ein Rechnen.</summary>
            Public Function TryUseWithBase() As Boolean
                If Not TryUse() Then Return False
                If Base.TryUse() Then Return True
                EndUse()
                Return False
            End Function

            Public Sub EndUseWithBase()
                Base.EndUse()
                EndUse()
            End Sub

            Protected Overrides Sub Release()
                For Each item In Owned
                    item.Dispose()
                Next
                Owned.Clear()
                Table?.Dispose() : Table = Nothing
                Dither?.Dispose() : Dither = Nothing
                CubeA?.Dispose() : CubeA = Nothing
                CubeB?.Dispose() : CubeB = Nothing
                Guide?.Dispose() : Guide = Nothing
                LocalBaseImage?.Dispose() : LocalBaseImage = Nothing
            End Sub
        End Class

        ''' <summary>Was je Kontext auf der Karte liegt: die Textur des Ausgangsbilds und die
        ''' Flaechen des letzten Bilds. Nur auf dem Renderfaden angefasst. Freigegeben wird erst im
        ''' naechsten Render, solange derselbe Kontext gilt; Objekte eines verlorenen Kontexts werden
        ''' nur vergessen (Falle: Freigabe ohne gueltigen Kontext stuerzt in libGLdispatch ab).
        ''' Die statischen Ablagen des Bilddiensts (gemerkte Texturen, Rauschfelder) gelten nur fuer
        ''' dessen eigenen Kontext und werden hier nie benutzt.</summary>
        Friend NotInheritable Class DisplayResidency
            Private _context As GRContext
            Private _contextKnown As Boolean
            Private _baseKey As String
            Private _baseTexture As SKImage
            Private ReadOnly _retired As New List(Of IDisposable)()
            ''' <summary>Das zuletzt gerechnete Bild und der Rahmen dazu: Avalonia zeichnet dieselbe
            ''' Operation mehrmals (Ueberdeckung, Fensterwechsel), gerechnet wird sie nur einmal.</summary>
            Private _lastFrame As DisplayFrame
            Private _lastImage As SKImage
            Public Property Uploads As Integer
            ''' <summary>Die Rauschfelder der Koernung in diesem Kontext.</summary>
            Public ReadOnly Property NoiseFields As New NoiseFieldStore(AddressOf Retire)

            ''' <summary>Vor jedem Render: ein anderer Kontext laesst alles Alte fallen, ohne es
            ''' freizugeben; sonst geht frei, was der vorige Render liegen liess.</summary>
            Public Sub BeginRender(gr As GRContext)
                If Not _contextKnown OrElse Not Object.ReferenceEquals(_context, gr) Then
                    _context = gr
                    _contextKnown = True
                    _baseKey = Nothing
                    _baseTexture = Nothing
                    _retired.Clear()
                    _lastFrame = Nothing
                    _lastImage = Nothing
                    _smoothedGrid = Nothing
                    _smoothedCardBase = Nothing
                    _smoothedImage = Nothing
                    _noiseMaskImage = Nothing
                    NoiseFields.Forget()
                    Return
                End If
                ReleaseRetired()
            End Sub

            Private Sub ReleaseRetired()
                For Each item In _retired
                    Try
                        item.Dispose()
                    Catch ex As Exception
                        DiagnosticLogService.LogException("GpuDragDisplay", ex)
                    End Try
                Next
                _retired.Clear()
            End Sub

            Public Sub Retire(item As IDisposable)
                If item IsNot Nothing Then _retired.Add(item)
            End Sub

            Private _smoothedGrid As LocalToneGrid
            Private _smoothedCardBase As DisplayCardBase
            Private _smoothedImage As SKImage
            Private _noiseMaskImage As SKImage
            Private _noiseMaskLimit As Single
            ''' <summary>Wie oft geglaettet und wie oft eine Rauschmaske gerechnet wurde; fuer den Pruefstand.</summary>
            Public Property BasesSmoothed As Integer
            Public Property NoiseMasksBuilt As Integer

            ''' <summary>Die auf der Karte geglaettete Basis dieses Rasters, gerechnet nur bei neuen
            ''' Feldern. Gehoert der Ablage. Nothing, wenn die Karte sie nicht glaetten kann.</summary>
            Public Function SmoothedBaseFor(gr As GRContext, grid As LocalToneGrid) As SKImage
                If _smoothedImage IsNot Nothing AndAlso _smoothedGrid IsNot Nothing AndAlso _smoothedGrid.SharesFieldsWith(grid) AndAlso
                   Object.ReferenceEquals(_smoothedGrid.Midtones, grid.Midtones) Then Return _smoothedImage
                ForgetSmoothedBase()
                _smoothedImage = SmoothLocalToneBaseOnGpu(gr, grid)
                _smoothedGrid = If(_smoothedImage Is Nothing, Nothing, grid)
                BasesSmoothed += 1
                Return _smoothedImage
            End Function

            ''' <summary>Die Basis dieses Rahmens, ganz auf der Karte gerechnet; dieselbe, solange sich
            ''' vor den Tonzonen nichts aendert. Gehoert der Ablage. <paramref name="build"/> wirft,
            ''' wenn die Karte es nicht kann.</summary>
            Public Function CardBaseFor(cardBase As DisplayCardBase, build As Func(Of SKImage)) As SKImage
                If _smoothedImage IsNot Nothing AndAlso cardBase.SameAs(_smoothedCardBase) Then Return _smoothedImage
                ForgetSmoothedBase()
                _smoothedImage = build()
                _smoothedCardBase = cardBase
                BasesSmoothed += 1
                Return _smoothedImage
            End Function

            Private Sub ForgetSmoothedBase()
                Retire(_smoothedImage)
                _smoothedImage = Nothing
                _smoothedGrid = Nothing
                _smoothedCardBase = Nothing
            End Sub

            ''' <summary>Die Rauschmaske der Schaerfe zum Ausgangsbild auf der Karte und dieser Schwelle.
            ''' Gehoert der Ablage; wechselt das Ausgangsbild, faellt sie mit ihm (BaseImageFor).</summary>
            Public Function NoiseMaskFor(gr As GRContext, baseImage As SKImage, limit As Single) As SKImage
                If _noiseMaskImage IsNot Nothing AndAlso _noiseMaskLimit = limit Then Return _noiseMaskImage
                Retire(_noiseMaskImage)
                _noiseMaskImage = Nothing
                Dim surface = SharpenNoiseMaskOnGpu(gr, baseImage, limit)
                If surface Is Nothing Then Return Nothing
                Retire(surface)
                _noiseMaskImage = surface.Snapshot()
                _noiseMaskLimit = limit
                NoiseMasksBuilt += 1
                Return _noiseMaskImage
            End Function

            ''' <summary>Das gemerkte Bild, wenn genau dieser Rahmen zuletzt gerechnet wurde.</summary>
            Public Function CachedImage(frame As DisplayFrame) As SKImage
                If _lastImage IsNot Nothing AndAlso Object.ReferenceEquals(_lastFrame, frame) Then Return _lastImage
                Return Nothing
            End Function

            ''' <summary>Uebernimmt das Ergebnis eines Rahmens. Das vorige geht erst im naechsten
            ''' Render frei; die Textur des Ausgangsbilds (Rahmen ohne Kette und Stufen) bleibt der
            ''' Ablage und wird hier nie freigegeben.</summary>
            Public Sub RememberImage(frame As DisplayFrame, image As SKImage)
                If _lastImage IsNot Nothing AndAlso Not Object.ReferenceEquals(_lastImage, image) AndAlso
                   Not Object.ReferenceEquals(_lastImage, _baseTexture) Then _retired.Add(_lastImage)
                _lastFrame = frame
                _lastImage = image
            End Sub

            ''' <summary>Das Ausgangsbild auf der Karte; hochgeladen nur, wenn sein Name wechselt.
            ''' Ohne Kontext (Pruefmodus) ein Bild im Speicher.</summary>
            Public Function BaseImageFor(gr As GRContext, base As DisplayBase) As SKImage
                If _baseTexture IsNot Nothing AndAlso String.Equals(_baseKey, base.Key, StringComparison.Ordinal) Then Return _baseTexture
                ' Die alte Textur geht frei; war sie zugleich das gemerkte Ergebnis, gilt das nicht mehr.
                If _baseTexture IsNot Nothing Then
                    If Object.ReferenceEquals(_lastImage, _baseTexture) Then
                        _lastImage = Nothing
                        _lastFrame = Nothing
                    End If
                    _retired.Add(_baseTexture)
                End If
                _baseTexture = Nothing
                Retire(_noiseMaskImage)
                _noiseMaskImage = Nothing
                Dim bitmap = base.Bitmap
                Dim made As SKImage
                If gr Is Nothing Then
                    made = SKImage.FromPixelCopy(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes)
                Else
                    made = PerformanceTraceService.Measure("Kartenanzeige: Basis hochladen",
                        Function()
                            Using raster = SKImage.FromPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes)
                                Return raster.ToTextureImage(gr)
                            End Using
                        End Function)
                End If
                If made Is Nothing Then Throw New InvalidOperationException("Ausgangsbild der Kartenanzeige nicht anlegbar.")
                _baseTexture = made
                _baseKey = base.Key
                Uploads += 1
                Return made
            End Function

            ''' <summary>Gibt alles frei; nur auf dem Renderfaden mit gueltigem Kontext.</summary>
            Public Sub ReleaseAll()
                If _baseTexture IsNot Nothing Then _retired.Add(_baseTexture)
                If _lastImage IsNot Nothing AndAlso Not Object.ReferenceEquals(_lastImage, _baseTexture) Then _retired.Add(_lastImage)
                ForgetSmoothedBase()
                Retire(_noiseMaskImage)
                ' Zweimal: der erste Aufruf nimmt nur weg, was seit dem vorigen Rahmen ungenutzt blieb.
                NoiseFields.DropUnused()
                NoiseFields.DropUnused()
                _baseTexture = Nothing
                _baseKey = Nothing
                _lastImage = Nothing
                _lastFrame = Nothing
                _noiseMaskImage = Nothing
                ReleaseRetired()
            End Sub
        End Class

        ''' <summary>Schloss um jedes Rechnen eines Rahmens; nur der Renderfaden nimmt es. Der
        ''' Anzeigefaden wartet NIE darauf: ein Rechnen dauert bis zu einigen Zehntelsekunden, und der
        ''' Griff am Regler stuende so lange. Was beide teilen, haelt GpuDragDisplay unter seinem eigenen,
        ''' kurzen Schloss, und Rahmen und Ausgangsbild sichert sich der Renderfaden
        ''' (<see cref="DisplayObject"/>).</summary>
        Friend Shared ReadOnly DisplayRenderLock As New Object()

        ''' <summary>Meldet einen Rahmen oder ein Ausgangsbild ab, ohne auf ein laufendes Rechnen zu
        ''' warten.</summary>
        Friend Shared Sub RetireDisplayObject(item As DisplayObject)
            item?.Retire()
        End Sub

        Private Shared _displayFrameSequence As Long

        ' ── Einordnung der Rezeptfelder ─────────────────────────────────────────

        ''' <summary>Klassen der Einordnung, siehe <see cref="DisplayFrameRecipeFields"/>.</summary>
        Friend Const DisplayFieldBase As String = "Basis"
        Friend Const DisplayFieldChain As String = "Kette"
        Friend Const DisplayFieldStage As String = "Stufe"
        Friend Const DisplayFieldRejected As String = "Abgelehnt"
        Friend Const DisplayFieldNoPixels As String = "Ohne Wirkung"
        Friend Const DisplayFieldSource As String = "Quelle"

        ''' <summary>JEDES FELD DES REZEPTS, eingeordnet fuer die Kartenanzeige:
        ''' Basis - steckt im Ausgangsbild und im Schluessel des Farbrauschens; aendert es sich im
        ''' Zug, faellt der Zug auf den bisherigen Weg zurueck. Kette - rechnet die Punktkette
        ''' (BuildPointOpChain), also auch auf der Karte. Stufe - liest BuildDisplayStages je
        ''' Schritt. Abgelehnt - ist es wirksam, bleibt der Zug auf dem bisherigen Weg
        ''' (DisplayFrameEligibility). Ohne Wirkung - aendert die Szene nicht.
        ''' Der Pruefstand haelt fest, dass kein Feld fehlt, dass jedes Kettenfeld ausserhalb und
        ''' jedes einfache Basisfeld innerhalb des Schluessels liegt.</summary>
        Friend Shared ReadOnly Property DisplayFrameRecipeFields As IReadOnlyDictionary(Of String, String)
            Get
                Return _displayFrameRecipeFields.Value
            End Get
        End Property

        Private Shared ReadOnly _displayFrameRecipeFields As New Lazy(Of Dictionary(Of String, String))(AddressOf BuildDisplayFrameRecipeFields)

        Private Shared Function BuildDisplayFrameRecipeFields() As Dictionary(Of String, String)
            Dim result As New Dictionary(Of String, String)(StringComparer.Ordinal)
            Dim add = Sub(kind As String, names As String)
                          For Each name In names.Split({","c, " "c, ControlChars.Lf, ControlChars.Cr}, StringSplitOptions.RemoveEmptyEntries)
                              result(name) = kind
                          Next
                      End Sub
            add(DisplayFieldChain,
                "Exposure,Brightness,Contrast,ContrastPivotVersion,Saturation,SaturationVersion,Vibrance,Highlights,ToneRuleVersion,HighlightsShapeVersion,HighlightsChromaVersion,ShadowsLevel,ShadowsGainVersion,Midtones,MidtonesVersion,Whites,WhitesShapeVersion,Blacks,BlacksShapeVersion,ExposureShapeVersion,ToneRestoreVersion," &
                "Temperature,Tint,WhiteBalanceModel,WhiteBalanceAnchorX,WhiteBalanceAnchorY,WhiteBalanceCamera,WhiteBalanceBakedGains," &
                "WhiteBalanceKelvin,WhiteBalanceKelvinTint,ProfileTableOrderVersion," &
                "CalibrationRedHue,CalibrationRedSaturation,CalibrationGreenHue,CalibrationGreenSaturation," &
                "CalibrationBlueHue,CalibrationBlueSaturation,CalibrationShadowTint," &
                "ChannelMixerRedRed,ChannelMixerRedGreen,ChannelMixerRedBlue,ChannelMixerRedConstant," &
                "ChannelMixerGreenRed,ChannelMixerGreenGreen,ChannelMixerGreenBlue,ChannelMixerGreenConstant," &
                "ChannelMixerBlueRed,ChannelMixerBlueGreen,ChannelMixerBlueBlue,ChannelMixerBlueConstant," &
                "ChannelMixerMonochrome,ChannelMixerGrayRed,ChannelMixerGrayGreen,ChannelMixerGrayBlue,ChannelMixerGrayConstant," &
                "GradientMapShadowColor,GradientMapHighlightColor,GradientMapAmount,PosterizeLevels,ThresholdLevel," &
                "CurveRgbPoints,CurveRedPoints,CurveGreenPoints,CurveBluePoints,CurveLuminancePoints," &
                "RedHue,RedSaturation,RedLuminance,OrangeHue,OrangeSaturation,OrangeLuminance," &
                "YellowHue,YellowSaturation,YellowLuminance,GreenHue,GreenSaturation,GreenLuminance," &
                "AquaHue,AquaSaturation,AquaLuminance,BlueHue,BlueSaturation,BlueLuminance," &
                "PurpleHue,PurpleSaturation,PurpleLuminance,MagentaHue,MagentaSaturation,MagentaLuminance,MixerVersion," &
                "PointColors," &
                "ColorGradeShadowHue,ColorGradeShadowSaturation,ColorGradeShadowLuminance," &
                "ColorGradeMidtoneHue,ColorGradeMidtoneSaturation,ColorGradeMidtoneLuminance," &
                "ColorGradeHighlightHue,ColorGradeHighlightSaturation,ColorGradeHighlightLuminance," &
                "ColorGradeGlobalHue,ColorGradeGlobalSaturation,ColorGradeGlobalLuminance,ColorGradeBalance,ColorGradeBlending," &
                "NegativeEnabled,NegativeMonochrome,NegativeBaseColor,NegativeDensityColor,NegativeGamma,NegativeModel,NegativeGrayBalance," &
                "FilterPreset,FilterStrength,LutPath,LutStrength")
            add(DisplayFieldStage,
                "Clarity,Structure,StructureVersion,Haze,HazeModel,Grain,GrainSize,GrainFrequency,GrainColor,GrainModel," &
                "Sharpness,SharpenRadius,SharpenDetail,SharpenMasking,SharpenMethod,SharpenNoiseThreshold,SharpenNoiseThresholdModel,SharpenDeconvolutionModel,SharpnessAtOutputScale,TransparentEdgeModel," &
                "NoiseReduction,NoiseReductionMethod,NoiseReductionDetail,Blur,Glow,AddNoise," &
                "Vignette,VignetteTransition,VignetteRoundness,VignetteFeather,VignetteCenterX,VignetteCenterY,VignetteStyle," &
                "TiltShiftAmount,TiltShiftCenterX,TiltShiftCenterY,TiltShiftAngle,TiltShiftFocus,TiltShiftTransition," &
                "SourceWidthPixels,SourceHeightPixels")
            add(DisplayFieldRejected,
                "FarbrauschGrob,ColorNoiseCoarseScale,ColorNoiseAdd,DustScratches," &
                "ExtensionSettings," &
                "LightSources,LightAmbient,LightDepthToken," &
                "Annotations,AnnotationGroups,Masks,MaskedAdjustmentLayers,GlobalAdjustmentsHidden," &
                "SelectionScopeEnabled,HasActiveSelection,ActiveSelectionIsMask,SelectionXPercent,SelectionYPercent," &
                "SelectionWidthPercent,SelectionHeightPercent,SelectionShapeMode,SelectionShapePointsX,SelectionShapePointsY," &
                "SelectionMaskLeft,SelectionMaskTop,SelectionMaskRight,SelectionMaskBottom,SelectionMaskPngBase64," &
                "SelectionMaskRaster,SelectionFeatherPixels,SelectionMaskSoftBaked")
            add(DisplayFieldNoPixels,
                "UnknownFields,LockResizeAspect,LockCanvasAspect,BaseLayerLockPosition,BaseLayerLockTransparency,RecipeCoordinateVersion," &
                "LensTcaAuto,ForeignMasksSkipped," &
                "StartValueFields,ExposureOnStartValue,KelvinHasRelativeForm,SetsWhiteBalance")
            add(DisplayFieldBase,
                "GeometryOperations,ExposureInSource,SourceFollowsRawExposure,RampBlackShareInSource," &
                "ShadowSaturationInSource,KneeInSource,SourceFromRawStage,ContrastPivotInSource,StartExposureInSource,ColorNoiseReduction,ColorNoiseModel," &
                "DefringePurple,RotationDegrees,PerspectiveHorizontal,PerspectiveVertical," &
                "PerspectiveAspect,PerspectiveScale,PerspectiveCorner0X,PerspectiveCorner0Y,PerspectiveCorner1X," &
                "PerspectiveCorner1Y,PerspectiveCorner2X,PerspectiveCorner2Y,PerspectiveCorner3X,PerspectiveCorner3Y," &
                "ImageWarp,StraightenDegrees,StraightenExpandCanvas,StraightenAutoCrop,FlipHorizontal,FlipVertical," &
                "CropLeftPercent,CropTopPercent,CropRightPercent,CropBottomPercent,ResizeWidth,ResizeHeight," &
                "ResizeFitInsideBox,ResizeRotateBox,ResizeScalePercent,NoResizeUpscale,ResizeInterpolation," &
                "CanvasWidth,CanvasHeight,CanvasAnchor,CanvasBackgroundColor," &
                "RetouchSpots,RasterPaintStrokes,WorkingImageVersion,BakedOperations")
            ' Wirkt schon auf die Quelle (RAW-Stufe, Objektiv beim Entwickeln, Arbeitsbild, gebackene
            ' Vorgaenge): eine Aenderung liefert eine andere Quelle mit anderem Namen oder Stempel, und
            ' das Ausgangsbild passt nicht mehr (DisplayBaseMatches). WhiteBalanceMode ist nur die
            ' Beschriftung der Auswahl; die Werte stehen in den Kettenfeldern.
            add(DisplayFieldSource,
                "WhiteBalanceMode,LensDistortion,LensTca,LensVignetting,LensModel,LensDistortionAmount,LensTcaAmount," &
                "LensVignettingAmount,LensTcaRed,LensTcaBlue,RawHighlightRecovery,RawModelDenoise,RawModelDenoiseStrength,RawModelDenoiseMethod,RawModelDenoiseNetwork," &
                "RawSensorEdgeCrop,RawCameraAspectCrop,ChdkDevelopmentVersion,HighlightColorVersion,CameraVignettingVersion,HdrStillVersion," &
                "CameraProfile,CameraProfileName,CameraProfileDigest,CameraProfileToneCurve,CameraProfileXmpDigest,CameraProfileSourcePath,UpscaleModel,WorkingImageHasTransparency,WorkingImageExposure," &
                "BakedOperationsApplied,PixelLayerHidden")
            add(DisplayFieldRejected, "BackgroundHidden")
            Return result
        End Function

        ' ── Eignung ──────────────────────────────────────────────────────────────

        ''' <summary>Kann die Kartenanzeige dieses Rezept zeigen? Prueft nur das Rezept; ob die
        ''' raeumlichen Stufen einen Shader haben, sagt erst <see cref="BuildDisplayStages"/>.
        ''' Der Grund ist fuer das Diagnoseprotokoll.</summary>
        Friend Shared Function DisplayFrameEligibility(adj As ImageAdjustments) As (Ok As Boolean, Reason As String)
            If adj Is Nothing Then Return (False, "kein Rezept")
            If adj.GlobalAdjustmentsHidden Then Return (False, "Anpassungen ausgeblendet")
            If adj.BackgroundHidden Then Return (False, "Hintergrund ausgeblendet")
            If adj.Annotations IsNot Nothing AndAlso adj.Annotations.Any(Function(a) a IsNot Nothing AndAlso a.IsVisible) Then
                Return (False, "Objekte")
            End If
            Dim layerReason = DisplayLayersRejection(adj)
            If layerReason IsNot Nothing Then Return (False, layerReason)
            If SelectionScopeIsEnabled(adj) Then Return (False, "Auswahl-Skopus")
            If HasActiveLightSources(adj) Then Return (False, "Lichtquellen")
            If Not String.IsNullOrEmpty(adj.ExtensionSettings) AndAlso
               (ExtensionRunOrder(adj, ExtensionStages.BeforeGrain).Any() OrElse
                ExtensionRunOrder(adj, ExtensionStages.AfterGrain).Any()) Then Return (False, "Erweiterungen")
            If adj.NoiseReduction > 0 AndAlso adj.NoiseReductionMethod = NoiseReductionMethod.AdaptiveGuided Then
                Return (False, "Rauschminderung mit Statistik")
            End If
            If adj.FarbrauschGrob > 0 Then Return (False, "Farbrauschen grob")
            If adj.ColorNoiseAdd > 0 Then Return (False, "Farbflecken")
            If adj.DustScratches <> 0 Then Return (False, "Staub und Kratzer")
            If adj.AddNoise > 0 Then Return (False, "Rauschen hinzufuegen")
            Return (True, "")
        End Function

        ' ── Korrekturebenen ──────────────────────────────────────────────────────
        '
        ' Eine Korrekturebene, die nur aus der Punktkette besteht, rechnet die Karte wie im Bilddienst
        ' (LayerOnGpu): Kette der Ebene ueber dem Bild, gemischt durch ihre Maske. Die Maske haengt an
        ' Maske, Geometrie, Massen und Deckkraft, nicht am Bild, und kommt aus dem Speicher der
        ' Maskenraster; die Kette der Ebene liest das Bild nicht (keine Lichter, Tiefen oder Weiss mit
        ' Messung). Alles, was das Bild unter der Ebene liest oder ueber Skia zeichnet, laesst den Zug
        ' auf dem bisherigen Weg: Kante verfeinern, Fuellung, Kontur, Schatten und Gluehen, die
        ' Protokollebene, Ebenen im Objektstapel und Ebenen, die ihre Anpassung mit anderen der Gruppe
        ' teilen.

        ''' <summary>Warum die Ebenen dieses Rezepts nicht auf die Karte koennen, oder Nothing.</summary>
        Friend Shared Function DisplayLayersRejection(adj As ImageAdjustments) As String
            If adj.MaskedAdjustmentLayers Is Nothing Then Return Nothing
            Dim masksById = If(adj.Masks, New List(Of ImageMask)()).
                Where(Function(m) m IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(m.Id)).
                GroupBy(Function(m) m.Id, StringComparer.Ordinal).
                ToDictionary(Function(g) g.Key, Function(g) g.First(), StringComparer.Ordinal)
            For Each layer In adj.MaskedAdjustmentLayers
                If layer Is Nothing OrElse Not adj.IsMaskedLayerRenderVisible(layer) Then Continue For
                If Not String.IsNullOrEmpty(layer.StackAboveAnnotationId) Then Return "Maskenebene im Objektstapel"
                If layer.RestoresOriginal Then Return "Protokollebene"
                If layer.HasFill() OrElse (layer.HasStroke() AndAlso Not layer.IsMaskLayer) OrElse
                   (layer.HasEffects() AndAlso Not layer.IsMaskLayer) Then Return "Maskenebene mit Fuellung, Kontur oder Effekten"
                If layer.Adjustments Is Nothing OrElse Not layer.Adjustments.HasPixelAdjustments() Then Continue For
                Dim maskData As ImageMask = Nothing
                If Not masksById.TryGetValue(If(layer.MaskId, ""), maskData) Then Continue For
                If maskData.EdgeRefineRadius > 0 Then Return "Maskenebene mit verfeinerter Kante"
                ' Eine Gruppe mit gemeinsamer Anpassung geht: ihre Masken vereint BuildDisplayLayers.
                ' Jedes Geschwister kommt in dieser Schleife selbst vorbei, eine verfeinerte Kante an
                ' einem von ihnen lehnt also schon die Zeile darueber ab.
                Dim pixels = PrepareLayerPixelAdjustments(layer, adj)
                If pixels.ReadsImageStatistics() Then Return "Maskenebene misst das Bild"
                ' Der Restore der Tonstufe in Fassung 1 geht: seine Basis baut die Karte aus dem Bild
                ' unter der Ebene (BuildDisplayLayers, ImageProcessorGpuLayerBase.vb).
                If pixels.NegativeEnabled OrElse pixels.ColorNoiseReduction > 0 OrElse HasActiveLightSources(pixels) OrElse
                   pixels.UsesLocalToneZones() Then Return "Maskenebene mit Stufe ohne Shader"
                If Not String.Equals(ComputeToneCacheKey(pixels), ComputeBaseKeyBeforeMasks(pixels), StringComparison.Ordinal) Then
                    Return "Maskenebene mit raeumlicher Stufe"
                End If
            Next
            Return Nothing
        End Function

        ''' <summary>Die Ebenen als Stufen nach den Detailstufen, in der Reihenfolge der Kette. Masken
        ''' und Tabellen landen in <paramref name="owned"/> (sie gehoeren dem Rahmen). Nothing samt
        ''' Grund, wenn eine Ebene nicht auf die Karte kann. <paramref name="baseOpaque"/>: ist das
        ''' Ausgangsbild deckend (DisplayBase.IsOpaque)? Nur dann baut die Karte eine oertliche Basis
        ''' fuer eine Ebene.</summary>
        Friend Shared Function BuildDisplayLayers(bitmap As SKBitmap, source As SKBitmap, adj As ImageAdjustments,
                                                  owned As List(Of IDisposable), ByRef reason As String,
                                                  Optional baseOpaque As Boolean = False) As List(Of (Name As String, Gpu As Func(Of GRContext, SKImage, SKSurface)))
            reason = ""
            Dim stages As New List(Of (Name As String, Gpu As Func(Of GRContext, SKImage, SKSurface)))()
            If adj.MaskedAdjustmentLayers Is Nothing OrElse adj.Masks Is Nothing Then Return stages
            Dim rejection = DisplayLayersRejection(adj)
            If rejection IsNot Nothing Then reason = rejection : Return Nothing
            Dim masksById = adj.Masks.Where(Function(m) m IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(m.Id)).
                                     GroupBy(Function(m) m.Id, StringComparer.Ordinal).
                                     ToDictionary(Function(g) g.Key, Function(g) g.First(), StringComparer.Ordinal)
            ' Ebenen einer Gruppe mit derselben Anpassung wirken gemeinsam, einmal ueber die
            ' Vereinigung ihrer Masken an der Stelle der ersten (wie ApplyMaskedAdjustmentLayersCore).
            Dim sharedGroups = adj.MaskedAdjustmentLayers.
                Where(Function(l) l IsNot Nothing AndAlso Not String.IsNullOrEmpty(l.GroupId) AndAlso
                                  l.Adjustments IsNot Nothing AndAlso l.Adjustments.HasPixelAdjustments()).
                GroupBy(Function(l) l.GroupId & "|" & PixelAdjustmentsFingerprint(l.Adjustments), StringComparer.Ordinal).
                Where(Function(g) g.Count() > 1).
                ToDictionary(Function(g) g.Key, Function(g) g.ToList(), StringComparer.Ordinal)
            Dim groupsDone As New HashSet(Of String)(StringComparer.Ordinal)
            For Each layer In adj.MaskedAdjustmentLayers
                If layer Is Nothing OrElse Not adj.IsMaskedLayerRenderVisible(layer) Then Continue For
                If layer.Adjustments Is Nothing OrElse Not layer.Adjustments.HasPixelAdjustments() Then Continue For
                Dim maskData As ImageMask = Nothing
                If Not masksById.TryGetValue(If(layer.MaskId, ""), maskData) Then Continue For
                Dim siblings As List(Of MaskedAdjustmentLayer) = Nothing
                If Not String.IsNullOrEmpty(layer.GroupId) Then
                    Dim groupKey = layer.GroupId & "|" & PixelAdjustmentsFingerprint(layer.Adjustments)
                    If sharedGroups.TryGetValue(groupKey, siblings) Then
                        If groupsDone.Contains(groupKey) Then Continue For
                        groupsDone.Add(groupKey)
                    End If
                End If
                Dim pixels = PrepareLayerPixelAdjustments(layer, adj)
                Dim chain = PerformanceTraceService.Measure("Kartenanzeige: Kette einer Ebene bauen",
                                                            Function() BuildPointOpChain(pixels, bitmap, Nothing))
                If chain.IsIdentity Then Continue For
                ' Die Basis des Restores der Tonstufe in Fassung 1 baut die Karte aus dem Zwischenbild
                ' unter der Ebene; es ist deckend, wenn das Ausgangsbild es ist (keine Stufe aendert Alpha).
                Dim localPlan = If(ChainNeedsLocalBase(chain),
                                   PlanLayerLocalBase(chain, bitmap.Width, bitmap.Height, _localToneReferenceEdge, baseOpaque),
                                   Nothing)
                If Not LayerRunsAsGpuStage(pixels, chain, bitmap, localPlan) Then reason = "Maskenebene ohne Shader" : Return Nothing
                Dim mask = PerformanceTraceService.Measure("Kartenanzeige: Maske einer Ebene",
                    Function() BuildLayerMaskForOutput(maskData, adj, source.Width, source.Height, bitmap.Width, bitmap.Height,
                                                       layer.Opacity, Nothing, Nothing))
                If mask Is Nothing Then Continue For
                If siblings IsNot Nothing Then
                    Dim firstMask = mask
                    Dim merged = PerformanceTraceService.Measure("Kartenanzeige: Masken einer Gruppe vereinen",
                        Function() MergeEffectMasks(siblings, layer, firstMask, adj, masksById, source.Width, source.Height,
                                                    bitmap.Width, bitmap.Height, Nothing))
                    If merged IsNot Nothing Then
                        mask.Dispose()
                        mask = merged
                    End If
                End If
                Dim maskImage As SKImage
                Using mask
                    maskImage = SKImage.FromPixelCopy(mask.Info, mask.GetPixels(), mask.RowBytes)
                End Using
                owned.Add(maskImage)
                Dim table = BuildShaderTables(chain)
                owned.Add(table)
                Dim cubeA = BuildCubeImage(chain, 0)
                owned.Add(cubeA)
                Dim cubeB = BuildCubeImage(chain, 1)
                owned.Add(cubeB)
                stages.Add(("Ebene", DisplayLayerOnGpu(chain, table, cubeA, cubeB, maskImage, localPlan)))
            Next
            Return stages
        End Function

        ''' <summary>Die raeumlichen Stufen nach der Kette, in der Reihenfolge von
        ''' ApplyDetailAdjustmentStagesCore, als Shader ohne Zuruecklesen. Nothing samt Grund, wenn
        ''' eine wirksame Stufe keinen solchen Shader hat. <paramref name="noiseLimit"/>: die
        ''' Rauschschwelle der Schaerfe ohne den Faktor des Rezepts (SceneNoiseLimitFor), Nothing
        ''' wenn keine gemessen ist; braucht das Rezept sie, kann der Weg dann nicht. In Fassung 1
        ''' (SharpenNoiseThresholdModel) die Schwelle des Ausgangsbilds selbst
        ''' (NoiseBeforeChainLimitFor), und <paramref name="noiseMask"/> liefert die Maske, die
        ''' RenderDisplayFrame daraus baut; ohne sie kann der Weg die Fassung 1 nicht.
        ''' <paramref name="noiseFields"/>: die Rauschfelder des Kontexts, in dem der Rahmen gerechnet
        ''' wird; die des Bilddiensts gelten dort nicht. <paramref name="haze"/>: der Dunst, den der
        ''' Rahmenbau danach schaetzt (PrepareDisplayHaze). <paramref name="fillArea"/>: nicht leer,
        ''' wenn das Ausgangsbild Transparenz und das Rezept die Fassung 1 der Raender hat
        ''' (ImageProcessorTransparentEdge.vb).</summary>
        Friend Shared Function BuildDisplayStages(base As SKBitmap, adj As ImageAdjustments, outputScale As Double,
                                                  ByRef reason As String,
                                                  Optional noiseLimit As Single? = Nothing,
                                                  Optional noiseMask As Func(Of GRContext, SKImage) = Nothing,
                                                  Optional noiseFields As Func(Of NoiseFieldStore) = Nothing,
                                                  Optional haze As DisplayHaze = Nothing,
                                                  Optional fillArea As TransparentEdgeArea = Nothing,
                                                  Optional sourceScale As Double = 1.0) As List(Of (Name As String, Gpu As Func(Of GRContext, SKImage, SKSurface)))
            reason = ""
            Dim stages As New List(Of (Name As String, Gpu As Func(Of GRContext, SKImage, SKSurface)))()
            Dim failed As String = Nothing
            Dim addStage = Sub(name As String, gpu As Func(Of GRContext, SKImage, SKSurface))
                               If failed IsNot Nothing Then Return
                               If gpu Is Nothing Then
                                   failed = name & " ohne Shader"
                               Else
                                   stages.Add((name, gpu))
                               End If
                           End Sub
            ' Fuer die Stufen, die ApplyDetailAdjustmentStagesCore ueber RunSurroundStage fuehrt.
            Dim addSurroundStage = Sub(name As String, gpu As Func(Of GRContext, SKImage, SKSurface))
                                       addStage(name, If(fillArea.IsEmpty, gpu,
                                                         OnCropGpu(OnFilledGpu(gpu, fillArea.OnOwnCrop().Bounds), fillArea.Bounds)))
                                   End Sub
            If String.Equals(If(adj.FilterPreset, "").Trim(), "weich", StringComparison.OrdinalIgnoreCase) Then
                addStage("Filter weich", SoftFocusOnGpu(Clamp(adj.FilterStrength / 100.0F, 0, 1)))
            End If
            ' Die Klarheit mit den Geraden auf der Karte (ClarityOnGpuWithoutReadback): der Bilddienst
            ' rechnet sie auf dem Prozessor und liest dafuer ein kleines Feld zurueck, das darf der
            ' Renderfaden nicht.
            If adj.Clarity <> 0 Then addSurroundStage("Klarheit", ClarityOnGpuWithoutReadback(
                If(fillArea.IsEmpty, base.Width, fillArea.Bounds.Width), If(fillArea.IsEmpty, base.Height, fillArea.Bounds.Height),
                adj.Clarity / 100.0F, fillArea.ShortEdge))
            If adj.[Structure] <> 0 Then addSurroundStage("Struktur", StructureStageOnGpu(adj, sourceScale))
            If Math.Abs(DisplayHazeAmount(adj)) > 0.001F Then
                If haze Is Nothing Then
                    If failed Is Nothing Then failed = "Dunst: Schaetzung fehlt"
                ElseIf adj.Haze > 0 AndAlso Not GpuStageAllowed(GpuStageHaze) Then
                    If failed Is Nothing Then failed = "Dunst ohne Shader"
                Else
                    addStage(DisplayHazeStage, Function(gr, image) haze.Draw(gr, image))
                End If
            End If
            If adj.NoiseReduction > 0 Then
                If adj.NoiseReductionMethod = NoiseReductionMethod.Median Then
                    addSurroundStage("Rauschen (Median)", MedianOnGpu(base, adj.NoiseReduction / 100.0F))
                ElseIf adj.NoiseReductionMethod = NoiseReductionMethod.Guided Then
                    addSurroundStage("Rauschen (Fuehrung)", GuidedNoiseReductionOnGpu(adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F,
                                                                             adaptive:=False, multiScale:=False))
                Else
                    addStage("Rauschen", NoiseReductionOnGpu(adj.NoiseReduction / 100.0F, adj.NoiseReductionDetail / 100.0F))
                End If
            End If
            If adj.Blur > 0 Then
                addStage("Weichzeichnen", ImageBlurOnGpu(base, adj.Blur / 100.0F))
                fillArea = AreaAfterBlur(fillArea, adj, base.Width, base.Height)
            End If
            If adj.Glow <> 0 Then addStage("Gluehen", GlowOnGpu(adj.Glow / 100.0F))
            If adj.Sharpness > 0 Then
                Dim sharpAmount = adj.Sharpness / 100.0F *
                                  SharpnessDisplayFactor(outputScale, adj.SharpenMethod, adj.SharpenRadius / 100.0F)
                ' Die Rauschschwelle misst die Kartenanzeige nicht selbst (sie liest nichts zurueck),
                ' sie nimmt die Zahl der letzten Szene auf demselben Ausgangsbild.
                Dim limit = 0.0F
                Dim mask As Func(Of GRContext, SKImage) = Nothing
                If SharpenNoiseThresholdApplies(adj) Then
                    If noiseLimit Is Nothing Then
                        If failed Is Nothing Then failed = "Schaerfe: Rauschschwelle der Szene noch nicht gemessen"
                    Else
                        limit = noiseLimit.Value * SharpenNoiseThresholdFactor(adj)
                    End If
                    ' Fassung 1: die Maske kommt vom Ausgangsbild, nicht vom Eingang der Stufe.
                    If SharpenNoiseBeforeChainApplies(adj) AndAlso limit > 0 Then
                        If noiseMask Is Nothing Then
                            If failed Is Nothing Then failed = "Schaerfe: Maske vor der Kette fehlt"
                        Else
                            mask = noiseMask
                        End If
                    End If
                End If
                ' Nicht auf dem Ausschnitt: die Maske hat die Groesse des Bilds.
                Dim sharpen = SharpnessOnGpu(sharpAmount, adj.SharpenRadius / 100.0F, adj.SharpenDetail / 100.0F,
                                             adj.SharpenMasking / 100.0F, adj.SharpenMethod, limit, mask)
                addStage("Schaerfe", If(fillArea.IsEmpty, sharpen, OnFilledGpu(sharpen, fillArea.Bounds)))
            End If
            If adj.TiltShiftAmount > 0 Then
                addStage("Tilt-Shift", TiltShiftOnGpu(base, adj.TiltShiftAmount / 100.0F, adj.TiltShiftCenterX, adj.TiltShiftCenterY,
                                                      adj.TiltShiftAngle, adj.TiltShiftFocus, adj.TiltShiftTransition))
            End If
            If adj.Vignette <> 0 Then
                Dim vignetteAmount = adj.Vignette / 100.0F
                vignetteAmount *= If(vignetteAmount > 0, 0.59F, 0.85F)
                addStage("Vignette", VignetteOnGpu(base, vignetteAmount, adj.VignetteTransition, adj.VignetteRoundness, adj.VignetteFeather,
                                                   adj.VignetteCenterX, adj.VignetteCenterY, adj.VignetteStyle))
            End If
            If adj.Grain > 0 Then
                If noiseFields Is Nothing Then
                    If failed Is Nothing Then failed = "Koernung: Rauschfelder des Kontexts fehlen"
                Else
                    addStage("Koernung", GrainFilmOnGpu(adj.Grain / 100.0F, adj.GrainSize / 100.0F, adj.GrainFrequency / 100.0F, adj.GrainColor / 100.0F, noiseFields))
                End If
            End If
            If adj.AddNoise < 0 Then addStage("Rauschen hinzufuegen", NoiseReductionOnGpu(-adj.AddNoise / 100.0F))
            If failed IsNot Nothing Then
                reason = failed
                Return Nothing
            End If
            Return stages
        End Function

        ' ── Ausgangsbild und Rahmen ─────────────────────────────────────────────

        ''' <summary>Der Rezeptteil des Namens: alles bis zum Farbrauschen.</summary>
        Friend Shared Function DisplayBaseRecipeKey(adj As ImageAdjustments) As String
            Return ComputeColorNoiseCacheKey(adj)
        End Function

        ''' <summary>Passt das Ausgangsbild noch zu Quelle und Rezept? Aendert sich im Zug etwas vor
        ''' der Kette (Geometrie, Farbrauschen, Objektiv), ist es ein anderes.</summary>
        Friend Shared Function DisplayBaseMatches(base As DisplayBase, source As SKBitmap, adj As ImageAdjustments) As Boolean
            If base Is Nothing OrElse base.Bitmap Is Nothing OrElse source Is Nothing Then Return False
            If base.SourceIdentityValue <> SourceIdentity(source) Then Return False
            If base.SourceStamp <> Interlocked.Read(_baseSourceStamp) Then Return False
            Return String.Equals(base.RecipeKey, DisplayBaseRecipeKey(adj), StringComparison.Ordinal)
        End Function

        ''' <summary>Das Bild, auf dem die Punktkette rechnet: nach Farbsaum, Geometrie, Hintergrund und
        ''' Farbrauschen, mit demselben Zwischenspeicher wie die Szene (TakeColorNoiseState). Gehoert
        ''' dem Aufrufer.</summary>
        Private Shared Function RenderBeforePointChain(source As SKBitmap, adj As ImageAdjustments,
                                                       stampAtStart As Long, recipeKey As String) As SKBitmap
            Dim processed As SKBitmap = source
            Dim owned = False
            Dim fromCache = False
            Dim useCache = ColorNoiseCacheApplies(adj)
            If useCache Then
                Dim hit = PerformanceTraceService.Measure("Pixel: Farbrauschen (Zwischenspeicher)",
                                                          Function() TakeColorNoiseState(source, stampAtStart, recipeKey))
                If hit IsNot Nothing Then
                    processed = hit
                    owned = True
                    fromCache = True
                End If
            End If
            If Not fromCache Then
                processed = ApplyDefringeStageOwned(processed, adj, owned)
                processed = ApplyGeometryPipelineOwned(processed, adj, owned)
                processed = ReplaceBitmapOwned(processed, RunStepWithDeep(processed, Function(b) ApplyDocumentBackground(b, adj)), owned)
                processed = ApplyColorNoiseStageCore(processed, adj, owned)
                If useCache Then RememberColorNoiseState(source, stampAtStart, recipeKey, processed)
            End If
            Return TakeOwnership(processed, owned)
        End Function

        ''' <summary>Der Stand nach Farbsaum, Geometrie, Hintergrund und Farbrauschen, genau wie am
        ''' Anfang von ProcessBitmapBaseBeforeMaskedLayers und mit demselben Zwischenspeicher
        ''' (TakeColorNoiseState). Nothing, wenn das Rezept fuer die Kartenanzeige nicht taugt.</summary>
        Friend Shared Function PrepareDisplayBase(source As SKBitmap, adj As ImageAdjustments) As DisplayBase
            If source Is Nothing OrElse adj Is Nothing Then Return Nothing
            If Not DisplayFrameEligibility(adj).Ok Then Return Nothing
            Dim stampAtStart = Interlocked.Read(_baseSourceStamp)
            Dim recipeKey = DisplayBaseRecipeKey(adj)
            Dim bitmap = RenderBeforePointChain(source, adj, stampAtStart, recipeKey)
            If bitmap Is Nothing Then Return Nothing
            If DeepOf(bitmap) IsNot Nothing OrElse
               (bitmap.ColorType <> SKColorType.Bgra8888 AndAlso bitmap.ColorType <> SKColorType.Rgba8888) OrElse
               bitmap.AlphaType = SKAlphaType.Unpremul Then
                DropDeep(bitmap)
                bitmap.Dispose()
                Return Nothing
            End If
            Return New DisplayBase With {
                .Bitmap = bitmap, .RecipeKey = recipeKey, .SourceStamp = stampAtStart,
                .SourceIdentityValue = SourceIdentity(source),
                .SourceWidth = source.Width, .SourceHeight = source.Height,
                .Key = $"{SourceIdentity(source)}|{bitmap.Width}x{bitmap.Height}|{stampAtStart}|{recipeKey}"}
        End Function

        ''' <summary>Baut einen Rahmen auf dem rufenden Faden: Kette, Tabellen, oertliche Basis und
        ''' die Stufen. Nothing samt Grund, wenn der Weg dieses Rezept nicht kann.</summary>
        ''' <param name="source">Die Quelle, aus der das Ausgangsbild entstand (fuer den Massstab der
        ''' Schaerfe, wie DisplayOutputScale in der Szene).</param>
        ''' <param name="smoothOnGpu">Darf das Raster der oertlichen Basis erst auf der Karte
        ''' geglaettet werden? Im Pruefmodus nicht: der Prozessor glaettet genauer.</param>
        Friend Shared Function BuildDisplayFrame(base As DisplayBase, source As SKBitmap, adj As ImageAdjustments,
                                                 smoothOnGpu As Boolean, ByRef reason As String) As DisplayFrame
            reason = ""
            If base Is Nothing OrElse base.Bitmap Is Nothing Then reason = "kein Ausgangsbild" : Return Nothing
            Dim check = DisplayFrameEligibility(adj)
            If Not check.Ok Then reason = check.Reason : Return Nothing
            If Not DisplayBaseMatches(base, source, adj) Then reason = "Ausgangsbild veraltet" : Return Nothing
            Return BuildDisplayFrameOn(base, source, adj, smoothOnGpu, reason)
        End Function

        ''' <summary>Der Rahmen zu einem Ausgangsbild, das feststeht: fuer die Anzeige nach den
        ''' Pruefungen von <see cref="BuildDisplayFrame"/>, fuer die Selbstpruefung direkt.</summary>
        Private Shared Function BuildDisplayFrameOn(base As DisplayBase, source As SKBitmap, adj As ImageAdjustments,
                                                    smoothOnGpu As Boolean, ByRef reason As String) As DisplayFrame
            reason = ""
            If adj.Haze <> 0 AndAlso smoothOnGpu AndAlso Not DisplayHazeReady() Then
                reason = "Dunst ohne Grafikkarte fuer die Bildbearbeitung"
                Return Nothing
            End If
            ' Vor der Kette gebildet: wechselt eine LUT waehrend des Baus, traegt der Stand den alten Namen.
            Dim hazeKey = If(adj.Haze <> 0, DisplayHazeKey(adj, smoothOnGpu), Nothing)
            Dim bitmap = base.Bitmap
            Dim stageReason As String = Nothing
            ' Fassung 1 der Rauschschwelle: das Ausgangsbild IST das Bild vor der Kette; seine Schwelle
            ' gilt, die Maske baut RenderDisplayFrame daraus. Sonst die Zahl der letzten Szene.
            Dim beforeChain = adj.Sharpness > 0 AndAlso SharpenNoiseBeforeChainApplies(adj)
            Dim sceneLimit = If(beforeChain, NoiseBeforeChainLimitFor(base.Key, bitmap),
                                SceneNoiseLimitFor(base.SourceIdentityValue, bitmap.Width, bitmap.Height, base.SourceStamp))
            Dim maskHolder As New Runtime.CompilerServices.StrongBox(Of SKImage)()
            Dim maskOfFrame As Func(Of GRContext, SKImage) = If(beforeChain, Function(gr As GRContext) maskHolder.Value, Nothing)
            Dim fieldsHolder As New Runtime.CompilerServices.StrongBox(Of NoiseFieldStore)()
            Dim haze As New DisplayHaze()
            Dim stages = PerformanceTraceService.Measure("Kartenanzeige: Stufen bauen",
                Function() BuildDisplayStages(bitmap, adj, DisplayOutputScale(source, adj), stageReason, sceneLimit, maskOfFrame,
                                              Function() fieldsHolder.Value, haze,
                                              fillArea:=If(adj.UsesTransparentEdgeModel1(), base.TransparentFillArea(), Nothing),
                                              sourceScale:=StructureScaleFor(source.Width, source.Height, adj)))
            If stages Is Nothing Then reason = stageReason : Return Nothing
            Dim frame As New DisplayFrame With {
                .Base = base, .Width = bitmap.Width, .Height = bitmap.Height,
                .Premul = bitmap.AlphaType = SKAlphaType.Premul, .Stages = stages,
                .Sequence = Interlocked.Increment(_displayFrameSequence),
                .NoiseMaskLimit = If(beforeChain AndAlso sceneLimit.HasValue, sceneLimit.Value * SharpenNoiseThresholdFactor(adj), 0.0F)}
            frame.NoiseMaskHolder = maskHolder
            frame.NoiseFieldsHolder = fieldsHolder
            ' Die Korrekturebenen nach den Detailstufen, wie in der Kette.
            Dim layerReason As String = Nothing
            Dim layers As List(Of (Name As String, Gpu As Func(Of GRContext, SKImage, SKSurface)))
            Try
                layers = BuildDisplayLayers(bitmap, source, adj, frame.Owned, layerReason, base.IsOpaque())
            Catch
                frame.Dispose()
                Throw
            End Try
            If layers Is Nothing Then
                frame.Dispose()
                reason = layerReason
                Return Nothing
            End If
            stages.AddRange(layers)
            Dim chain = PerformanceTraceService.Measure("Kartenanzeige: Kette bauen", Function() BuildPointOpChain(adj, bitmap, base.ToneState.ToneReferenceFor(bitmap, adj)))
            If chain.IsIdentity Then Return WithDisplayHaze(frame, adj, haze, hazeKey, smoothOnGpu, reason)
            Dim chainReason As String = Nothing
            If Not CanRunPointOpChainShader(bitmap, chain, chainReason) Then
                frame.Dispose()
                reason = "Kette: " & chainReason
                Return Nothing
            End If
            Try
                frame.Chain = chain
                frame.Table = PerformanceTraceService.Measure("Kartenanzeige: Tabellen", Function() BuildShaderTables(chain))
                frame.Dither = BuildDitherImage()
                frame.CubeA = BuildCubeImage(chain, 0)
                frame.CubeB = BuildCubeImage(chain, 1)
                If chain.Hsl IsNot Nothing Then
                    Using image = SKImage.FromPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes)
                        frame.Guide = BuildGuideImage(image, chain)
                    End Using
                Else
                    frame.Guide = BuildGuideImage(Nothing, chain)
                End If
                ' Die oertliche Basis zuerst ganz auf der Karte (DisplayCardBase), wo das geht. Sonst wie
                ' in TryRunPointOpChainOnGpu: aus dem Zwischenspeicher, sonst erst auf der Karte
                ' geglaettet, und nur wo die nicht kann, auf dem Prozessor.
                If ChainNeedsLocalBase(chain) AndAlso smoothOnGpu Then frame.CardBase = DisplayCardBaseFor(base, chain, _localToneReferenceEdge)
                If frame.CardBase IsNot Nothing Then
                    frame.LocalBase = LayerLocalBaseStubFor(frame.CardBase.Plan)
                ElseIf ChainNeedsLocalBase(chain) Then
                    Dim edge = _localToneReferenceEdge
                    ' Die Farbmittel je Feld haengen nur am Ausgangsbild und bleiben im Zug liegen;
                    ' je Schritt laufen nur die Stufen der Kette ueber das kleine Raster.
                    ' Aendert der Zug keine Stufe vor den Tonzonen, bleibt auch das Raster.
                    Dim grid = DisplayGridFor(base, chain, edge)
                    If grid IsNot Nothing Then
                        Dim localBase = LocalToneBaseFromGrid(grid, allowSmoothing:=False)
                        If localBase Is Nothing AndAlso smoothOnGpu AndAlso LocalBaseFitsGpu(grid) Then
                            frame.GpuGrid = grid
                            localBase = LocalToneBaseStubFor(grid)
                        ElseIf localBase Is Nothing Then
                            localBase = PerformanceTraceService.Measure("Pixel: Punktkette, oertliche Basis",
                                                                        Function() LocalToneBaseFromGrid(grid, allowSmoothing:=True))
                        End If
                        ' Die Fuehrungsebene der Mitteltoene wie in TryRunPointOpChainOnGpu.
                        AttachMidtonesGuide(chain, grid, localBase)
                        base.ToneState.RememberMidtones(grid)
                        frame.LocalBase = localBase
                    End If
                End If
                If frame.CardBase IsNot Nothing Then
                    ' Der Platzhalter: der Shader der Felder braucht an dieser Stelle ein Kind.
                    frame.LocalBaseImage = BuildLocalBaseImage(Nothing)
                ElseIf frame.GpuGrid Is Nothing Then
                    frame.LocalBaseImage = BuildLocalBaseImage(frame.LocalBase)
                End If
            Catch
                frame.Dispose()
                Throw
            End Try
            Return WithDisplayHaze(frame, adj, haze, hazeKey, smoothOnGpu, reason)
        End Function

        ''' <summary>Das Raster der oertlichen Basis zum Ausgangsbild und dieser Kette, vom Prozessor.
        ''' Die Farbmittel je Feld haengen nur am Ausgangsbild und bleiben im Zug liegen; je Schritt
        ''' laufen nur die Stufen der Kette ueber das kleine Raster. Aendert der Zug keine Stufe vor
        ''' den Tonzonen, bleibt auch das Raster.</summary>
        Private Shared Function DisplayGridFor(base As DisplayBase, chain As PointOpChain, edge As Double) As LocalToneGrid
            Dim means = base.ToneCellMeans()
            Return PerformanceTraceService.Measure("Pixel: Punktkette, oertliche Basis",
                Function() base.ToneState.GridFor(chain, edge,
                    Function() If(means Is Nothing, BuildLocalToneGridFor(base.Bitmap, chain, edge), LocalToneGridFromMeans(means, chain, edge))))
        End Function

        ''' <summary>Hochladen eines kleinen Bilds; ohne Kontext (Pruefmodus) das Bild selbst.</summary>
        Private Shared Function DisplayTexture(gr As GRContext, image As SKImage, residency As DisplayResidency) As SKImage
            If image Is Nothing Then Return Nothing
            If gr Is Nothing Then Return image
            Dim texture = image.ToTextureImage(gr)
            If texture Is Nothing Then Throw New InvalidOperationException("Tabelle der Kartenanzeige nicht anlegbar.")
            residency.Retire(texture)
            Return texture
        End Function

        ''' <summary>Rechnet einen Rahmen: Punktkette ueber dem Ausgangsbild, dann die Stufen.
        ''' Mit <paramref name="gr"/> auf der Karte (Renderfaden, ohne Warten und ohne Zuruecklesen),
        ''' ohne ueber Skia auf dem Prozessor (Pruefstand). Das Ergebnis gehoert der Ablage
        ''' (<paramref name="residency"/>) und lebt bis zum naechsten Render.</summary>
        Friend Shared Function RenderDisplayFrame(gr As GRContext, frame As DisplayFrame, residency As DisplayResidency) As SKImage
            Dim cached = residency.CachedImage(frame)
            If cached IsNot Nothing Then Return cached
            Dim baseImage = residency.BaseImageFor(gr, frame.Base)
            Dim current = baseImage
            If frame.Chain IsNot Nothing Then
                Dim table = DisplayTexture(gr, frame.Table, residency)
                Dim dither = DisplayTexture(gr, frame.Dither, residency)
                Dim cubeA = DisplayTexture(gr, frame.CubeA, residency)
                Dim cubeB = DisplayTexture(gr, frame.CubeB, residency)
                Dim guide = DisplayTexture(gr, frame.Guide, residency)
                Dim smoothed As SKImage = Nothing
                Dim localBase = frame.LocalBase
                Dim grid = frame.GpuGrid
                If frame.CardBase IsNot Nothing Then
                    smoothed = CardBaseOrNothing(gr, frame, residency, baseImage, table, dither, cubeA, cubeB, guide)
                    ' Kann die Karte es nicht, das Raster vom Prozessor wie sonst auch.
                    If smoothed Is Nothing Then grid = DisplayGridFor(frame.Base, frame.Chain, frame.CardBase.ReferenceEdge)
                End If
                If smoothed IsNot Nothing Then
                    ' Die Basis steht.
                ElseIf grid IsNot Nothing Then
                    smoothed = residency.SmoothedBaseFor(gr, grid)
                    If smoothed Is Nothing Then
                        localBase = SmoothLocalToneGrid(grid)
                        Dim fallbackImage = BuildLocalBaseImage(localBase)
                        residency.Retire(fallbackImage)
                        smoothed = DisplayTexture(gr, fallbackImage, residency)
                    End If
                Else
                    smoothed = DisplayTexture(gr, frame.LocalBaseImage, residency)
                End If
                Dim surface = NewStageSurface(gr, frame.Width, frame.Height)
                If surface Is Nothing Then Throw New InvalidOperationException("Zielflaeche der Kartenanzeige nicht anlegbar.")
                residency.Retire(surface)
                Using shader = PointOpShader(PointOpEffect(), frame.Chain, current, table, dither, smoothed, cubeA, cubeB, guide,
                                             localBase, frame.Premul)
                    Using paint = New SKPaint With {.Shader = shader, .BlendMode = SKBlendMode.Src}
                        surface.Canvas.DrawRect(0, 0, frame.Width, frame.Height, paint)
                    End Using
                End Using
                current = surface.Snapshot()
            End If
            ' Fassung 1 der Rauschschwelle: die Maske aus dem Ausgangsbild, also vor der Kette.
            frame.NoiseMaskHolder.Value = Nothing
            Try
            If frame.NoiseMaskLimit > 0 Then
                Dim maskImage = residency.NoiseMaskFor(gr, baseImage, frame.NoiseMaskLimit)
                If maskImage Is Nothing Then Throw New InvalidOperationException("Maske der Rauschschwelle der Kartenanzeige nicht anlegbar.")
                frame.NoiseMaskHolder.Value = maskImage
            End If
            frame.NoiseFieldsHolder.Value = residency.NoiseFields
            For Each stage In frame.Stages
                Dim nextSurface = stage.Gpu(gr, current)
                If nextSurface Is Nothing Then Throw New InvalidOperationException($"Stufe {stage.Name} der Kartenanzeige gescheitert.")
                residency.Retire(nextSurface)
                ' Das Zwischenbild davor geht im naechsten Render frei, das Ausgangsbild nie hier.
                If Not Object.ReferenceEquals(current, baseImage) Then residency.Retire(current)
                current = nextSurface.Snapshot()
            Next
            Catch
                ' Das Zwischenbild geht mit den uebrigen frei, nicht irgendwann ohne Kontext.
                If Not Object.ReferenceEquals(current, baseImage) Then residency.Retire(current)
                Throw
            End Try
            ' Felder einer Koernung, die der Zug nicht mehr zeigt, gehen mit dem naechsten Render frei.
            residency.NoiseFields.DropUnused()
            ' Das Ergebnis lebt, bis ein anderes es ersetzt (Avalonia zeichnet dieselbe Operation oft
            ' mehrmals). Ohne Kette und ohne Stufen ist es das Ausgangsbild selbst; das bleibt der Ablage.
            residency.RememberImage(frame, current)
            Return current
        End Function

        ''' <summary>Fuer den Pruefstand: ein Rahmen ueber Skia auf dem Prozessor, als Bitmap im
        ''' Format der Szene (Rgba8888, vormultipliziert).</summary>
        Friend Shared Function RenderDisplayFrameOnCpu(frame As DisplayFrame) As SKBitmap
            Dim residency As New DisplayResidency()
            residency.BeginRender(Nothing)
            Try
                Dim image = RenderDisplayFrame(Nothing, frame, residency)
                Dim result As New SKBitmap(New SKImageInfo(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Premul))
                If Not image.ReadPixels(result.Info, result.GetPixels(), result.RowBytes, 0, 0) Then
                    result.Dispose()
                    Throw New InvalidOperationException("Rahmen der Kartenanzeige nicht lesbar.")
                End If
                Return result
            Finally
                residency.ReleaseAll()
            End Try
        End Function

        ''' <summary>Die vorbereitete Selbstpruefung der Kartenanzeige: der Pruefrahmen und sein Gegenbild
        ''' vom Prozessor. Haengt an keinem Kontext und gilt deshalb fuer jeden weiteren mit; alles liegt
        ''' im Speicher des Prozessors.</summary>
        Friend NotInheritable Class DisplayCheck
            Inherits DisplayObject

            Public Property Base As DisplayBase
            Public Property Frame As DisplayFrame
            Public Property Expected As SKBitmap
            Public Property FrameMilliseconds As Double
            Public Property ExpectedMilliseconds As Double

            Protected Overrides Sub Release()
                Expected?.Dispose() : Expected = Nothing
                Frame?.Dispose() : Frame = Nothing
                Base?.Dispose() : Base = Nothing
            End Sub
        End Class

        ''' <summary>Groesser als 0, solange <see cref="PrepareDisplayCheck"/> rechnet: der
        ''' Tempovergleich wartet das ab (IsOtherImageWorkRunning).</summary>
        Private Shared _displayChecksPreparing As Integer

        ''' <summary>Die Pruefflaeche der Kartenanzeige: wie die des Bilddiensts (BuildGpuCheckImage)
        ''' mit jedem dritten Bildpunkt, also derselbe Farbkreis, dieselben vier Helligkeiten samt
        ''' halbtransparentem Teil und dieselben Kanten je Zeile. Das Gegenbild kostet auf dem
        ''' Prozessor je Bildpunkt; auf dieser Flaeche ist es ein Neuntel.</summary>
        Private Shared Function BuildDisplayCheckImage() As SKBitmap
            Const Skip = 3
            Using full = BuildGpuCheckImage()
                Dim bmp As New SKBitmap(New SKImageInfo(full.Width \ Skip, full.Height \ Skip, full.ColorType, full.AlphaType))
                For y = 0 To bmp.Height - 1
                    For x = 0 To bmp.Width - 1
                        bmp.SetPixel(x, y, full.GetPixel(x * Skip, y * Skip))
                    Next
                Next
                Return bmp
            End Using
        End Function

        ''' <summary>Der teure Teil der Selbstpruefung, ohne Kontext und ohne Schloss: die Pruefflaeche
        ''' mit dem ersten Rezept der Selbstpruefung des Bilddiensts (GpuCheckPictureRecipe) samt
        ''' Schaerfe mit Rauschschwelle und Vignette als Rahmen, alles in den aktuellen Fassungen,
        ''' dazu derselbe Rahmen ueber Skia auf dem Prozessor. Nothing samt Grund, wenn das Rezept
        ''' keinen Rahmen ergibt.</summary>
        Friend Shared Function PrepareDisplayCheck(ByRef detail As String) As DisplayCheck
            detail = ""
            Interlocked.Increment(_displayChecksPreparing)
            Dim check As New DisplayCheck()
            Dim complete = False
            Try
                Dim clock = Diagnostics.Stopwatch.StartNew()
                Dim adj = GpuCheckPictureRecipe()
                adj.Sharpness = 100
                adj.SharpenNoiseThreshold = ImageAdjustments.UneditedRawSharpenNoiseThreshold
                adj.Vignette = 30
                adj.AdoptCurrentVersions()
                Dim base As New DisplayBase With {
                    .Bitmap = BuildDisplayCheckImage(), .RecipeKey = "", .Key = "selbstpruefung|" & Guid.NewGuid().ToString("N")}
                check.Base = base
                Dim frame = BuildDisplayFrameOn(base, base.Bitmap, adj, smoothOnGpu:=False, reason:=detail)
                If frame Is Nothing Then Return Nothing
                check.Frame = frame
                check.FrameMilliseconds = clock.Elapsed.TotalMilliseconds
                check.Expected = RenderDisplayFrameOnCpu(frame)
                check.ExpectedMilliseconds = clock.Elapsed.TotalMilliseconds - check.FrameMilliseconds
                complete = True
                Return check
            Finally
                If Not complete Then check.Dispose()
                Interlocked.Decrement(_displayChecksPreparing)
            End Try
        End Function

        ''' <summary>Der kurze Teil der Selbstpruefung im Kontext des Fensters: den vorbereiteten Rahmen
        ''' auf der Karte rechnen, zuruecklesen und vergleichen. Liefert die groesste Abweichung in
        ''' Tonstufen, oder -1, wenn das Bild nicht zurueckkommt.</summary>
        Friend Shared Function RunDisplayCheck(gr As GRContext, check As DisplayCheck, ByRef detail As String) As Integer
            detail = ""
            Dim expected = check.Expected
            Dim residency As New DisplayResidency()
            residency.BeginRender(gr)
            Try
                Dim image = RenderDisplayFrame(gr, check.Frame, residency)
                Using actual As New SKBitmap(expected.Info)
                    If Not image.ReadPixels(actual.Info, actual.GetPixels(), actual.RowBytes, 0, 0) Then
                        detail = "Zuruecklesen gescheitert"
                        Return -1
                    End If
                    Dim a = expected.GetPixelSpan()
                    Dim b = actual.GetPixelSpan()
                    Dim worst = 0
                    For i = 0 To a.Length - 1
                        Dim d = Math.Abs(CInt(a(i)) - CInt(b(i)))
                        If d > worst Then worst = d
                    Next
                    Return worst
                End Using
            Finally
                residency.ReleaseAll()
            End Try
        End Function

        ''' <summary>Beide Teile der Selbstpruefung hintereinander, fuer Pruefstand und Messprogramme.
        ''' -1, wenn der Rahmen nicht entsteht.</summary>
        Friend Shared Function DisplaySelfCheck(gr As GRContext, ByRef detail As String) As Integer
            Using check = PrepareDisplayCheck(detail)
                If check Is Nothing Then Return -1
                Return RunDisplayCheck(gr, check, detail)
            End Using
        End Function

        ''' <summary>Hoechste Abweichung der Selbstpruefung gegen den Prozessor, die der Weg noch
        ''' zulaesst. Gesunde Karten kommen auf 3: die Schaerfe verstaerkt die eine Stufe, um die die
        ''' Kette verschieden rundet.</summary>
        Friend Const DisplaySelfCheckTolerance As Integer = 6

    End Class

End Namespace
