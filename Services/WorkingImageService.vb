Imports SkiaSharp

Namespace Services

    ''' <summary>Regionaler VORHER-Ausschnitt eines Commits für das Undo (Tausch-Schema: beim
    ''' Rückgängig wird die aktuelle Region als Wiederholen-Inhalt in denselben Patch getauscht).
    ''' Nach Budget-Verdrängung ist <see cref="IsAlive"/> False - die Pixel dieses Zugs sind dann
    ''' endgültig, das zugehörige Undo stellt nur noch die Regler/Objekte wieder her.</summary>
    Public NotInheritable Class WorkingImagePatch
        Friend Sub New(rect As SKRectI, pixels As SKBitmap)
            Me.Rect = rect
            Me.Pixels = pixels
        End Sub

        Public ReadOnly Property Rect As SKRectI
        Friend Property Pixels As SKBitmap
        Public Property IsAlive As Boolean = True
        ''' <summary>True, solange der Zug im Arbeitsbild steht; Rueckgaengig und Wiederholen
        ''' schalten es um. Daraus ergibt sich, ob noch etwas eingebacken ist.</summary>
        Friend Property IsApplied As Boolean = True
        ''' <summary>Der Zug steht zugleich als Vermerk im Rezept (Entrauschen, Objektentfernen).</summary>
        Friend Property RecordedInRecipe As Boolean

        Friend ReadOnly Property SizeBytes As Long
            Get
                Return If(Pixels Is Nothing, 0L, CLng(Pixels.RowBytes) * Pixels.Height)
            End Get
        End Property

        Friend Sub Kill()
            Pixels?.Dispose()
            Pixels = Nothing
            IsAlive = False
        End Sub
    End Class

    ''' <summary>
    ''' Das ARBEITSBILD des Editors: das voll aufgelöste Bild, in das Retusche,
    ''' Pinsel-/Radiererstriche und gerasterte Ebenen einmalig REGIONAL eingebacken werden,
    ''' statt sie bei jedem Render aus dem Rezept neu abzuspielen. Die Editor-Vorschau ist
    ''' eine Herunterskalierung dieses Bildes; Export/Zoom-Detail lesen es direkt.
    '''
    ''' Besitzverhältnisse: der Service besitzt das VOLL-Bitmap. Das VORSCHAU-Bitmap geht bei
    ''' Init in den Besitz des EditorViewModels über (dessen _previewSource-/Stale-Mechanik
    ''' entsorgt es beim Bildwechsel); der Service behält nur eine Referenz, um die
    ''' Commit-Regionen darin nachzuziehen.
    ''' </summary>
    Public NotInheritable Class WorkingImageService
        Implements IDisposable

        ''' RAM-Deckel für Undo-Patches (Vorher-Ausschnitte). Beim Überschreiten fliegt der
        ''' ÄLTESTE Patch - dessen Zug ist dann pixel-final (bewusste Abwägung:
        ''' Undo-Tiefe gegen Speicher, wie die Verlaufsgrenze in gängigen Bildbearbeitungen).
        ''' Feld statt Konstante: die Diagnose senkt den Deckel per Reflexion, um die
        ''' Verdrängung ohne Riesen-Bitmaps zu prüfen.
        Friend Shared _patchBudgetBytes As Long = 384L * 1024L * 1024L

        Private Shared ReadOnly PreviewSampling As New SKSamplingOptions(SKCubicResampler.Mitchell)

        Private ReadOnly _lock As New Object()
        ' Die Kennzahlen unten (_version, _initStamp, die Flags, ob _full gesetzt ist) werden NUR
        ' unter _lock geschrieben, aber OHNE ihn gelesen. Der Anzeigefaden fragt sie bei jeder
        ' Reglerbewegung ab, und unter _lock laufen auch Arbeiten ueber das ganze Bild: das
        ' Verkleinern fuer die Zugquelle hielt ihn bei einem 33-MP-Bild rund 850 ms, und so lange
        ' stand die Oberflaeche beim ersten Griff an einen Regler. Ein Leser sieht waehrend eines
        ' laufenden Commits den Stand davor - dasselbe, als haette er einen Augenblick frueher
        ' gefragt. Die Bildpunkte selbst liest weiterhin nur, wer _lock haelt.
        Private _full As SKBitmap
        ''' Wie viele RenderDownscale gerade ausserhalb der Sperre in _full lesen, und was Init oder
        ''' Clear in der Zeit ersetzt haben; freigegeben wird es, sobald der letzte Leser fertig ist.
        Private _fullReaders As Integer
        Private ReadOnly _retiredFull As New List(Of SKBitmap)()
        Private _preview As SKBitmap
        Private _version As Long
        ''' Zählt Init/Clear: ein Commit aus der Hintergrund-Queue, der ein ANDERES Arbeitsbild
        ''' meinte (Bildwechsel dazwischen), erkennt das am veränderten Stempel und verfällt.
        Private _initStamp As Long
        ''' Steigt nur, wenn sich die Bildpunkte des VOLLEN Bildes geaendert haben koennen: Init, Clear,
        ''' Zug, Rueckgaengig und Wiederholen. Anders als _version nicht, wenn bloss die Vorschau in
        ''' anderer Groesse neu entsteht.
        Private _contentVersion As Long
        Private _contentState As ContentState
        Private _hasBakedContent As Boolean
        ''' <summary>Meldet, wenn <see cref="HasBakedContent"/> kippt. Kann aus der
        ''' Hintergrund-Queue kommen; der Empfaenger wechselt selbst auf den UI-Thread.</summary>
        Public Event BakedContentChanged As EventHandler
        ''' <summary>Meldet JEDE Aenderung von <see cref="Version"/> oder <see cref="InitStamp"/>:
        ''' neues Bild, Zug, Rueckgaengig, Leeren. Wer eine Aussage an einen Stand des Arbeitsbilds
        ''' bindet (die Rauschmessung im Editor), erfaehrt so, dass sie nicht mehr gilt. Kann aus der
        ''' Hintergrund-Queue kommen; der Empfaenger wechselt selbst auf den UI-Thread.</summary>
        Public Event ContentChanged As EventHandler
        Private _hasUnrecordedBakedContent As Boolean
        ''' <summary>Was NICHT an einem lebenden Patch haengt und deshalb kein Rueckgaengig mehr
        ''' zuruecknehmen kann: eine geladene retouch.png und Zuege, deren Vorher-Pixel verworfen
        ''' wurden (Speicherdeckel, geleerter Verlauf). Die beiden Flags oben ergeben sich aus
        ''' diesen und den gerade angewendeten Patches, siehe RecomputeBakedLocked.</summary>
        Private _permanentBaked As Boolean
        Private _permanentUnrecorded As Boolean
        Private _hasAlphaHoles As Boolean
        ''' Einfüge-Reihenfolge = Alter; vorne der älteste (Budget-Verdrängungskandidat).
        Private ReadOnly _patches As New List(Of WorkingImagePatch)()

        ''' <summary>Übernimmt das voll aufgelöste Bitmap (Besitz wechselt zum Service, auch im
        ''' Fehlerfall) und erzeugt die Vorschau-Ableitung mit exakt derselben Skalierung wie
        ''' ImageProcessor.CreatePreviewWorkingBitmap. Liefert das Vorschau-Bitmap (Besitz beim
        ''' Aufrufer, siehe Klassenkommentar) oder Nothing bei Fehler.</summary>
        Public Function Init(fullBitmap As SKBitmap, previewMaxDimension As Integer,
                             Optional hasBakedContent As Boolean = False,
                             Optional hasAlphaHoles As Boolean = False) As SKBitmap
            Return InitPrepared(Prepare(fullBitmap, previewMaxDimension), hasBakedContent, hasAlphaHoles)
        End Function

        ''' <summary>Ein vorbereitetes Arbeitsbild: das volle Bild in der Form, die das Arbeitsbild
        ''' braucht, und seine Vorschau-Ableitung. Beide im Besitz dessen, der es haelt.</summary>
        Public NotInheritable Class PreparedImage
            Public Property Full As SKBitmap
            Public Property Preview As SKBitmap
            ''' <summary>Die Kante, mit der die Vorschau verkleinert wurde (an Prepare uebergeben).</summary>
            Public Property PreviewMaxDimension As Integer

            Public Sub DisposeAll()
                Full?.Dispose()
                Preview?.Dispose()
                Full = Nothing
                Preview = Nothing
            End Sub
        End Class

        ''' <summary>Der TEURE Teil von <see cref="Init"/>, ohne den Zustand des Service anzufassen:
        ''' auf vormultipliziert bringen und die Vorschau verkleinern. Beides geht ueber das ganze
        ''' Bild und darf deshalb im Hintergrund laufen; auf dem Anzeigefaden kostete es bei einem
        ''' 12-MP-Bild rund 400 ms Stillstand beim Oeffnen im Editor (Nutzerbefund, Messpunkt
        ''' "Editor oeffnen: Arbeitsbild uebernehmen"). Uebernimmt den Besitz von
        ''' <paramref name="fullBitmap"/>, auch im Fehlerfall; Nothing bei Fehler.</summary>
        Public Shared Function Prepare(fullBitmap As SKBitmap, previewMaxDimension As Integer) As PreparedImage
            If fullBitmap Is Nothing Then Return Nothing
            ' JPEG & Co. dekodieren als AlphaType.Opaque. Der Radierer schreibt in so ein Bitmap
            ' zwar Alpha-Bytes (Anzeige und Composite-Render stimmen deshalb), aber der direkte
            ' PNG-Encode in EncodeFullPng verwirft sie wieder - die retouch.png der .fpx verlor
            ' so die Radierer-Transparenz (nur bei JPG-Basisbild).
            ' Das Arbeitsbild muss jederzeit Löcher können: hier einmalig auf Premul normalisieren.
            If fullBitmap.AlphaType = SKAlphaType.Opaque Then
                ' Den FARBTYP erhalten und nur den Alphatyp normalisieren. Vorher stand hier hart
                ' Bgra8888 - damit wurde ein Rgba8888-Bild (Objekt-Ebenen) ohne Not umkopiert, und
                ' ein Bitmap mit hoeherer Tiefe waere STILL auf 8 Bit zurueckgedreht worden, ohne
                ' jede Fehlermeldung.
                ' Unbekannte Farbtypen (Gray8, Alpha8 ...) laufen weiterhin nach Bgra8888: der Rest
                ' der Pipeline kennt nur die hier aufgezaehlten.
                Dim targetType = fullBitmap.ColorType
                Select Case targetType
                    Case SKColorType.Bgra8888, SKColorType.Rgba8888
                        ' beibehalten
                    Case Else
                        targetType = SKColorType.Bgra8888
                End Select
                ' Traegt jeder Punkt Alpha 255 (so kommt eine RAW aus dem Decode), ist vormultipliziert
                ' dasselbe Byte: dann nur den Alphatyp setzen, ohne Umzeichnen und ohne zweites Bild
                ' (ImageProcessor.RelabelOpaqueAsPremul). Das Umzeichnen kostete bei 20 bis 61 MP
                ' 20 bis 125 ms auf einem Kern.
                Dim relabeled = If(targetType = fullBitmap.ColorType, ImageProcessor.RelabelOpaqueAsPremul(fullBitmap), Nothing)
                If relabeled IsNot Nothing Then
                    fullBitmap = relabeled
                Else
                    Dim converted As SKBitmap = Nothing
                    Try
                        converted = New SKBitmap(New SKImageInfo(fullBitmap.Width, fullBitmap.Height,
                                                                 targetType, SKAlphaType.Premul))
                        Using cv As New SKCanvas(converted)
                            ImageProcessor.DrawBitmapShared(cv, fullBitmap, 0, 0)
                        End Using
                    Catch
                        converted?.Dispose()
                        converted = Nothing
                    End Try
                    If converted Is Nothing Then
                        fullBitmap.Dispose()
                        Return Nothing
                    End If
                    fullBitmap.Dispose()
                    fullBitmap = converted
                End If
            End If
            Dim preview As SKBitmap = Nothing
            Try
                preview = ImageProcessor.CreatePreviewWorkingBitmap(fullBitmap, previewMaxDimension)
            Catch
                preview = Nothing
            End Try
            If preview Is Nothing Then
                fullBitmap.Dispose()
                Return Nothing
            End If
            ' Kleines Bild: CreatePreviewWorkingBitmap liefert die QUELLE selbst zurück - Voll und
            ' Vorschau wären dieselbe Instanz und würden doppelt disposed. Dann echte Kopie ziehen.
            If Object.ReferenceEquals(preview, fullBitmap) Then
                preview = ImageProcessor.CopyBitmap(fullBitmap)
                If preview Is Nothing Then
                    fullBitmap.Dispose()
                    Return Nothing
                End If
            End If
            Return New PreparedImage With {.Full = fullBitmap, .Preview = preview, .PreviewMaxDimension = previewMaxDimension}
        End Function

        ''' <summary>Die Vorschau-Ableitung in einer anderen Groesse neu aus dem vollen Bild, ohne
        ''' Decode: fuer den Wechsel zwischen Karte und Prozessor (PreviewSizePolicy). Dieselbe
        ''' Verkleinerung wie in <see cref="Prepare"/>. Laeuft unter der Sperre, damit kein Commit
        ''' dazwischen nur in der alten Vorschau landet; volles Bild, Patches, Version des Inhalts
        ''' und Stempel bleiben, nur die Version zaehlt weiter (Zwischenspeicher, die an ihr haengen,
        ''' verfallen). Liefert die neue Vorschau (Besitz beim Aufrufer wie bei Init; die alte gibt
        ''' der Aufrufer ueber seine Stale-Mechanik frei) oder Nothing ohne Arbeitsbild oder wenn der
        ''' Stempel nicht mehr <paramref name="expectedInitStamp"/> ist.</summary>
        Public Function RebuildPreview(previewMaxDimension As Integer, expectedInitStamp As Long) As SKBitmap
            Dim scaled As SKBitmap = Nothing
            SyncLock _lock
                If _full Is Nothing OrElse _initStamp <> expectedInitStamp Then Return Nothing
                Try
                    scaled = ImageProcessor.CreatePreviewWorkingBitmap(_full, previewMaxDimension)
                    If scaled IsNot Nothing AndAlso Object.ReferenceEquals(scaled, _full) Then scaled = ImageProcessor.CopyBitmap(_full)
                Catch
                    scaled = Nothing
                End Try
                If scaled Is Nothing Then Return Nothing
                _preview = scaled
                _version += 1
            End SyncLock
            RaiseEvent ContentChanged(Me, EventArgs.Empty)
            Return scaled
        End Function

        ''' <summary>Der billige Teil von <see cref="Init"/>: ein vorbereitetes Bild als Arbeitsbild
        ''' einsetzen. Uebernimmt das volle Bild; die Vorschau geht als Rueckgabe an den Aufrufer
        ''' (siehe Klassenkommentar). Nothing, wenn nichts vorbereitet ist.</summary>
        Public Function InitPrepared(prepared As PreparedImage,
                                     Optional hasBakedContent As Boolean = False,
                                     Optional hasAlphaHoles As Boolean = False,
                                     Optional recordedInRecipe As Boolean = False) As SKBitmap
            If prepared Is Nothing OrElse prepared.Full Is Nothing OrElse prepared.Preview Is Nothing Then
                prepared?.DisposeAll()
                Return Nothing
            End If
            Dim fullBitmap = prepared.Full
            Dim preview = prepared.Preview
            Dim bakedChanged As Boolean
            SyncLock _lock
                For Each p In _patches
                    p.Kill()
                Next
                _patches.Clear()
                RetireFullLocked()
                _full = fullBitmap
                _preview = preview
                _version += 1
                _contentVersion += 1
                _initStamp += 1
                ' hasBakedContent=True beim Laden einer .fpx, deren retouch.png bereits das fertige
                ' Arbeitsbild ist (Striche/Retusche eingebacken); hasAlphaHoles aus dem Rezept-Flag.
                _permanentBaked = hasBakedContent
                ' Was aus einer retouch.png kommt, sind PIXEL und kein Rezept - es liesse sich aus
                ' einer Begleitdatei nicht wiederherstellen. Anders ein Bild, in das nur Vorgaenge
                ' des Rezepts gerechnet wurden (recordedInRecipe).
                _permanentUnrecorded = hasBakedContent AndAlso Not recordedInRecipe
                bakedChanged = RecomputeBakedLocked()
                _hasAlphaHoles = hasAlphaHoles
            End SyncLock
            If bakedChanged Then RaiseEvent BakedContentChanged(Me, EventArgs.Empty)
            RaiseEvent ContentChanged(Me, EventArgs.Empty)
            Return preview
        End Function

        ''' <summary>Identität des aktuellen Arbeitsbilds (wechselt mit Init/Clear) - Commits aus
        ''' der Hintergrund-Queue prüfen damit, ob sie noch dasselbe Bild meinen.</summary>
        Public ReadOnly Property InitStamp As Long
            Get
                Return Threading.Interlocked.Read(_initStamp)
            End Get
        End Property

        ''' <summary>PNG des vollen Arbeitsbilds (retouch.png der .fpx), verlustfrei und schnell
        ''' gepackt (PngEncoder, Zweck Stored). Nothing ohne Init.</summary>
        Public Function EncodeFullPng() As IO.MemoryStream
            Dim clone = CloneFull()
            If clone Is Nothing Then Return Nothing
            Try
                ' Ungewoehnliche Farbtypen vor dem Encode auf 8 Bit bringen. Frueher lief der Weg
                ' ueber SKImage.FromBitmap, das fuer manche (etwa Rgba16161616) Nothing lieferte -
                ' das Sichern einer .fpx haette die gebackene Retusche VERLOREN, ohne Fehlermeldung.
                ' Der Pixmap-Weg schriebe solche Bilder als 16-Bit-PNG; 8 Bit ist hier aber
                ' inhaltlich richtig: die retouch.png traegt Pinselstriche und Retusche, keine
                ' Tonwertreserve.
                If clone.ColorType <> SKColorType.Bgra8888 AndAlso clone.ColorType <> SKColorType.Rgba8888 Then
                    Dim acht = New SKBitmap(New SKImageInfo(clone.Width, clone.Height,
                                                            SKColorType.Bgra8888, SKAlphaType.Premul))
                    Using cv As New SKCanvas(acht)
                        cv.Clear(SKColors.Transparent)
                        ImageProcessor.DrawBitmapShared(cv, clone, 0, 0)
                    End Using
                    clone.Dispose()
                    clone = acht
                End If

                Return PngEncoder.EncodeToStream(clone, PngPurpose.Stored)
            Finally
                clone.Dispose()
            End Try
        End Function

        Public ReadOnly Property IsInitialized As Boolean
            Get
                Return Threading.Volatile.Read(_full) IsNot Nothing
            End Get
        End Property

        ''' <summary>Zähler je Init (später je Commit) - wandert als WorkingImageVersion in den
        ''' Base-Cache-Key und verwirft damit veraltete Pipeline-Caches.</summary>
        Public ReadOnly Property Version As Long
            Get
                Return Threading.Interlocked.Read(_version)
            End Get
        End Property

        ''' <summary>Der Inhalt des vollen Bildes zu einem Stand: die Pruefsumme seiner Bildpunkte und
        ''' die <see cref="ContentVersion"/>, zu der sie gehoert.</summary>
        Public NotInheritable Class ContentState
            Friend Sub New(version As Long, fingerprint As String)
                Me.Version = version
                Me.Fingerprint = fingerprint
            End Sub

            Public ReadOnly Property Version As Long
            Public ReadOnly Property Fingerprint As String
        End Class

        ''' <summary>Zaehlt, sooft sich die Bildpunkte des vollen Bildes geaendert haben koennen. Eine neue
        ''' Vorschaugroesse zaehlt hier nicht, in <see cref="Version"/> schon.</summary>
        Public ReadOnly Property ContentVersion As Long
            Get
                Return Threading.Interlocked.Read(_contentVersion)
            End Get
        End Property

        ''' <summary>Der schon gerechnete Inhalt des jetzigen Stands oder Nothing.</summary>
        Public ReadOnly Property KnownContent As ContentState
            Get
                Dim known = Threading.Volatile.Read(_contentState)
                Return If(known IsNot Nothing AndAlso known.Version = ContentVersion, known, Nothing)
            End Get
        End Property

        ''' <summary>Rechnet die Pruefsumme des vollen Bildes, je Stand einmal. Fuer Ergebnisse, die ein
        ''' Neuladen ueberleben sollen: die Zaehler steigen dabei immer, gleiche Bildpunkte bleiben
        ''' gleich, und jede eingebackene Aenderung, andere Entwicklung oder auf der Platte geaenderte
        ''' Datei faellt auf. Laeuft ueber das ganze Bild und unter der Sperre, gehoert also in den
        ''' Hintergrund. Nothing ohne Arbeitsbild.</summary>
        Public Function ReadContent() As ContentState
            SyncLock _lock
                Dim known = KnownContent
                If known IsNot Nothing Then Return known
                If _full Is Nothing Then Return Nothing
                Dim hash = Convert.ToHexString(Security.Cryptography.SHA256.HashData(_full.GetPixelSpan()))
                known = New ContentState(_contentVersion,
                                         $"{_full.Width}x{_full.Height}:{CInt(_full.ColorType)}:{CInt(_full.AlphaType)}:{hash}")
                Threading.Volatile.Write(_contentState, known)
                Return known
            End SyncLock
        End Function

        ''' <summary>True, sobald Retusche/Striche/gerasterte Ebenen eingebacken wurden (ab Stufe D)
        ''' oder das Arbeitsbild aus einer .fpx-retouch.png geladen wurde.</summary>
        Public ReadOnly Property HasBakedContent As Boolean
            Get
                Return Threading.Volatile.Read(_hasBakedContent)
            End Get
        End Property

        ''' <summary>True, sobald etwas eingebacken wurde, das KEIN Rezept beschreiben kann:
        ''' Retusche, Striche, gerasterte Ebenen, Verzerren, Bokeh.
        '''
        ''' Der Unterschied zu <see cref="HasBakedContent"/> entscheidet, ob bei einem RAW oder PSD
        ''' die Begleitdatei allein reicht. Entrauschen und Objektentfernen stehen als Vermerk im
        ''' Rezept und werden beim naechsten Oeffnen neu gerechnet - die Pixel daneben sind
        ''' verzichtbar. Ein Pinselstrich ist es nicht: er steht nirgends ausser im Arbeitsbild,
        ''' und eine Begleitdatei wuerde ihn stillschweigend verlieren.</summary>
        Public ReadOnly Property HasUnrecordedBakedContent As Boolean
            Get
                Return Threading.Volatile.Read(_hasUnrecordedBakedContent)
            End Get
        End Property

        ''' <summary>True, sobald der Radierer (oder transparentes Rastern) Alpha-Löcher ins
        ''' Arbeitsbild gestanzt hat - steuert Schachbrett und Transparenz beim Speichern.</summary>
        Public ReadOnly Property HasAlphaHoles As Boolean
            Get
                Return Threading.Volatile.Read(_hasAlphaHoles)
            End Get
        End Property

        Public ReadOnly Property FullWidth As Integer
            Get
                SyncLock _lock
                    Return If(_full?.Width, 0)
                End SyncLock
            End Get
        End Property

        Public ReadOnly Property FullHeight As Integer
            Get
                SyncLock _lock
                    Return If(_full?.Height, 0)
                End SyncLock
            End Get
        End Property

        ''' <summary>Kopie des vollen Arbeitsbilds (für Export/FPX-Speichern). Nothing ohne Init.</summary>
        Public Function CloneFull() As SKBitmap
            SyncLock _lock
                Return ImageProcessor.CopyBitmap(_full)
            End SyncLock
        End Function

        ''' <summary>Fuehrt <paramref name="fn"/> unter dem Service-Lock auf dem VOLL-Bitmap aus und
        ''' gibt dessen Ergebnis zurueck; Nothing ohne Init.
        '''
        ''' Gedacht fuer Aufrufer, die aus dem Arbeitsbild etwas ABLEITEN wollen, ohne es zu kopieren -
        ''' etwa das Anzeige-Bitmap des Editors. CloneFull waere dafuer zu teuer (bei 45 MP rund
        ''' 180 MB nur, um sie gleich wieder wegzuwerfen).
        '''
        ''' Der Callback darf das Bitmap NUR LESEN und die Referenz nicht ueber den Aufruf hinaus
        ''' behalten - sie gehoert dem Service und kann danach ersetzt oder disposed werden. Er laeuft
        ''' unter dem Lock, blockiert also Commits: kurz halten.</summary>
        Public Function WithFull(Of T)(fn As Func(Of SKBitmap, T)) As T
            If fn Is Nothing Then Return Nothing
            SyncLock _lock
                If _full Is Nothing Then Return Nothing
                Return fn(_full)
            End SyncLock
        End Function

        ''' <summary>Wie <see cref="WithFull"/>, aber OHNE ZU WARTEN: haelt gerade ein Commit die
        ''' Sperre, kommt sofort False zurueck. Fuer Leser auf dem Anzeigefaden, die bei jeder
        ''' Mausbewegung fragen (die Anzeige an der Pipette) und lieber einen Schritt auslassen, als
        ''' die Oberflaeche fuer die Dauer eines Commits anzuhalten.</summary>
        Public Function TryWithFull(Of T)(fn As Func(Of SKBitmap, T), ByRef result As T) As Boolean
            If fn Is Nothing Then Return False
            Dim taken = False
            Threading.Monitor.TryEnter(_lock, taken)
            If Not taken Then Return False
            Try
                If _full Is Nothing Then Return False
                result = fn(_full)
                Return True
            Finally
                Threading.Monitor.Exit(_lock)
            End Try
        End Function

        ''' <summary>Herunterskalierte Kopie des Arbeitsbilds (z.B. Zoom-Detail-Quelle), gleiche
        ''' Skalierung wie die Vorschau-Ableitung. Nothing ohne Init.
        '''
        ''' <para>Das Verkleinern laeuft AUSSERHALB der Sperre: bei 33 MP dauert es rund 900 ms, und so
        ''' lange wartete sonst jeder Commit und jede Uebernahme eines neuen Arbeitsbilds, auch auf
        ''' dem Anzeigefaden (gemessen beim Uebernehmen eines RAW-Neuaufbaus). Unter der Sperre wird
        ''' nur das Bitmap festgehalten; ersetzt Init oder Clear es inzwischen, wird es erst nach dem
        ''' letzten Leser freigegeben (<see cref="RetireFullLocked"/>). Ein Commit waehrenddessen
        ''' schreibt in denselben Speicher, das Ergebnis kann dann halb alt, halb neu sein. Das ist
        ''' hier unschaedlich: beide Aufrufer binden es an die Version, die sie VOR dem Aufruf
        ''' gelesen haben, und der Commit zaehlt sie weiter - es wird also nie als aktuell
        ''' genommen.</para></summary>
        Public Function RenderDownscale(maxDimension As Integer) As SKBitmap
            Dim full As SKBitmap
            SyncLock _lock
                If _full Is Nothing Then Return Nothing
                full = _full
                _fullReaders += 1
            End SyncLock
            Try
                Dim scaled = ImageProcessor.CreatePreviewWorkingBitmap(full, maxDimension)
                If scaled Is Nothing Then Return Nothing
                If Object.ReferenceEquals(scaled, full) Then Return ImageProcessor.CopyBitmap(full)
                Return scaled
            Finally
                SyncLock _lock
                    _fullReaders -= 1
                    If _fullReaders = 0 Then
                        For Each retired In _retiredFull
                            retired.Dispose()
                        Next
                        _retiredFull.Clear()
                    End If
                End SyncLock
            End Try
        End Function

        ''' <summary>Gibt das bisherige VOLL-Bitmap frei, oder merkt es vor, solange
        ''' <see cref="RenderDownscale"/> noch ausserhalb der Sperre darin liest.</summary>
        Private Sub RetireFullLocked()
            If _full Is Nothing Then Return
            If _fullReaders > 0 Then
                _retiredFull.Add(_full)
            Else
                _full.Dispose()
            End If
        End Sub

        ' ── Commits + Undo-Patches (Infrastruktur Stufe B, genutzt ab Stufe D) ──────────

        ''' <summary>Backt eine Region ins Arbeitsbild: sichert den VORHER-Ausschnitt als Patch,
        ''' ruft <paramref name="draw"/> mit dem VOLL-Bitmap auf (der Callback darf nur innerhalb
        ''' von <paramref name="rect"/> SCHREIBEN, lesen aus der Umgebung ist erlaubt - z.B.
        ''' Heal-Kandidatensuche), zieht die Vorschau-Region nach und erhöht die Version.
        ''' Läuft komplett unter dem Service-Lock - Commits sind dadurch strikt seriell, und
        ''' CloneFull (Export) wartet automatisch auf einen laufenden Commit.
        ''' Nothing bei leerer Region oder ohne Init.
        ''' <paramref name="recordedInRecipe"/> setzt, wer den Vorgang zugleich als Vermerk ins
        ''' Rezept schreibt (Entrauschen, Objektentfernen) - siehe
        ''' <see cref="HasUnrecordedBakedContent"/>. Die Vorgabe ist bewusst falsch: wer es
        ''' vergisst, sperrt hoechstens einen Knopf, statt eine Bearbeitung zu verlieren.</summary>
        Public Function CommitRegion(rect As SKRectI, draw As Action(Of SKBitmap),
                                     Optional punchesAlpha As Boolean = False,
                                     Optional recordedInRecipe As Boolean = False) As WorkingImagePatch
            If draw Is Nothing Then Return Nothing
            Dim becameBaked As Boolean
            Dim patch As WorkingImagePatch
            SyncLock _lock
                If _full Is Nothing Then Return Nothing
                Dim clamped = ClampToFullLocked(rect)
                If clamped.Width <= 0 OrElse clamped.Height <= 0 Then Return Nothing

                Dim before = ExtractRegionLocked(clamped)
                If before Is Nothing Then Return Nothing

                Try
                    draw(_full)
                Catch
                    ' Wirft der Callback, war das Arbeitsbild vorher TEILWEISE
                    ' beschrieben, ohne dass Version/Vorschau nachzogen - Anzeige und Arbeitsbild
                    ' liefen still auseinander, und der Vorher-Patch leckte. Deshalb: Region aus
                    ' dem Vorher-Ausschnitt exakt zurücksetzen (Src-Blend inkl. Alpha), Patch
                    ' freigeben und den Fehler WEITERREICHEN - die Commit-Queue loggt ihn.
                    Using canvas = New SKCanvas(_full)
                        Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                            ImageProcessor.DrawBitmapShared(canvas, before, clamped.Left, clamped.Top, paint)
                        End Using
                    End Using
                    before.Dispose()
                    ' Die Bildpunkte sind wieder die alten, die Version zaehlt trotzdem weiter:
                    ' RenderDownscale liest ausserhalb der Sperre und kann den halb geschriebenen
                    ' Stand gesehen haben. Seine Aufrufer erkennen das nur an einer neuen Version.
                    _version += 1
                    _contentVersion += 1
                    Throw
                End Try

                UpdatePreviewRegionLocked(clamped)
                _version += 1
                _contentVersion += 1
                If punchesAlpha Then _hasAlphaHoles = True

                patch = New WorkingImagePatch(clamped, before) With {.RecordedInRecipe = recordedInRecipe}
                _patches.Add(patch)
                EnforcePatchBudgetLocked()
                becameBaked = RecomputeBakedLocked()
            End SyncLock
            ' Ausserhalb der Sperre: der Empfaenger fragt den Zustand gleich wieder ab.
            If becameBaked Then RaiseEvent BakedContentChanged(Me, EventArgs.Empty)
            RaiseEvent ContentChanged(Me, EventArgs.Empty)
            Return patch
        End Function

        ''' <summary>Rückgängig: tauscht den gespeicherten Regioninhalt mit dem aktuellen Stand
        ''' (der Patch hält danach die WIEDERHOLEN-Pixel). False, wenn der Patch dem Budget zum
        ''' Opfer fiel - der Zug ist dann pixel-final.</summary>
        Public Function RevertPatch(patch As WorkingImagePatch) As Boolean
            Return SwapPatch(patch)
        End Function

        ''' <summary>Wiederholen: identische Tauschoperation wie <see cref="RevertPatch"/> -
        ''' der Patch pendelt zwischen Vorher- und Nachher-Inhalt.</summary>
        Public Function ReapplyPatch(patch As WorkingImagePatch) As Boolean
            Return SwapPatch(patch)
        End Function

        Private Function SwapPatch(patch As WorkingImagePatch) As Boolean
            If patch Is Nothing Then Return False
            Dim bakedChanged As Boolean
            SyncLock _lock
                If _full Is Nothing OrElse Not patch.IsAlive OrElse patch.Pixels Is Nothing Then Return False
                Dim current = ExtractRegionLocked(patch.Rect)
                If current Is Nothing Then Return False
                Using canvas = New SKCanvas(_full)
                    ' Src-Blend ersetzt die Region exakt (inkl. Alpha) statt darüberzumischen.
                    Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                        ImageProcessor.DrawBitmapShared(canvas, patch.Pixels, patch.Rect.Left, patch.Rect.Top, paint)
                    End Using
                End Using
                patch.Pixels.Dispose()
                patch.Pixels = current
                ' Ein zurueckgenommener Pinselstrich ist nicht mehr eingebacken. Ohne das blieb ein
                ' RAW nach Retusche und Rueckgaengig fuer immer "fertig", obwohl seine Pixel wieder
                ' dem RAW-Stand entsprachen.
                patch.IsApplied = Not patch.IsApplied
                UpdatePreviewRegionLocked(patch.Rect)
                _version += 1
                _contentVersion += 1
                bakedChanged = RecomputeBakedLocked()
            End SyncLock
            If bakedChanged Then RaiseEvent BakedContentChanged(Me, EventArgs.Empty)
            RaiseEvent ContentChanged(Me, EventArgs.Empty)
            Return True
        End Function

        ''' <summary>Entsorgt einen Patch endgültig (z.B. wenn der Redo-Stapel nach einer neuen
        ''' Aktion geleert wird). Tote Patches sind ein No-Op.</summary>
        Public Sub DiscardPatch(patch As WorkingImagePatch)
            If patch Is Nothing Then Return
            SyncLock _lock
                If _patches.Remove(patch) Then MakePermanentLocked(patch)
                patch.Kill()
            End SyncLock
        End Sub

        ''' <summary>Ein Patch verschwindet. Stand sein Zug im Bild, ist er ab jetzt
        ''' unwiderruflich eingebacken; ein zurueckgenommener hinterlaesst nichts.</summary>
        Private Sub MakePermanentLocked(patch As WorkingImagePatch)
            If Not patch.IsApplied Then Return
            _permanentBaked = True
            If Not patch.RecordedInRecipe Then _permanentUnrecorded = True
        End Sub

        ''' <summary>Leitet die beiden Flags aus dem Dauerhaften und den angewendeten Patches ab.
        ''' True, wenn <see cref="HasBakedContent"/> dabei gekippt ist.</summary>
        Private Function RecomputeBakedLocked() As Boolean
            Dim baked = _permanentBaked
            Dim unrecorded = _permanentUnrecorded
            For Each p In _patches
                If Not p.IsAlive OrElse Not p.IsApplied Then Continue For
                baked = True
                If Not p.RecordedInRecipe Then unrecorded = True
            Next
            Dim changed = baked <> _hasBakedContent
            _hasBakedContent = baked
            _hasUnrecordedBakedContent = unrecorded
            Return changed
        End Function

        Private Sub EnforcePatchBudgetLocked()
            Dim total As Long = 0
            For Each p In _patches
                total += p.SizeBytes
            Next
            While total > _patchBudgetBytes AndAlso _patches.Count > 1
                Dim oldest = _patches(0)
                _patches.RemoveAt(0)
                total -= oldest.SizeBytes
                MakePermanentLocked(oldest)
                oldest.Kill()
            End While
        End Sub

        Private Function ClampToFullLocked(rect As SKRectI) As SKRectI
            Return SKRectI.Intersect(rect, New SKRectI(0, 0, _full.Width, _full.Height))
        End Function

        ''' Kopiert einen Regionsausschnitt des VOLL-Bitmaps in ein eigenes Bitmap.
        Private Function ExtractRegionLocked(rect As SKRectI) As SKBitmap
            Dim region As New SKBitmap(rect.Width, rect.Height, _full.ColorType, _full.AlphaType)
            Using canvas = New SKCanvas(region)
                canvas.Clear(SKColors.Transparent)
                ImageProcessor.DrawBitmapShared(canvas, _full, rect, New SKRect(0, 0, rect.Width, rect.Height))
            End Using
            Return region
        End Function

        ''' <summary>Zieht die betroffene Region der VORSCHAU nach: derselbe Voll→Vorschau-Transform
        ''' wie bei Init (fixer Faktor, gleiche Abtastung), nur auf den Clip beschränkt - dadurch
        ''' pixelidentisch zum kompletten Neu-Downscale, ohne Nähte. SKImage.FromPixels wrappt die
        ''' Voll-Pixel ohne Kopie (FromBitmap würde ~200 MB je Commit kopieren).</summary>
        Private Sub UpdatePreviewRegionLocked(rect As SKRectI)
            ' DIE VORSCHAUQUELLE BLEIBT DIESELBE BITMAP und aendert nur ihre Bildpunkte. Wer sie
            ' zwischenspeichert, kann das an nichts erkennen - deshalb wird es hier gemeldet, an der
            ' EINEN Stelle, durch die jede solche Aenderung geht (Backen einer Region ebenso wie
            ' Rueckgaengig und Wiederholen). Ohne die Meldung komponierten die schnellen Renderwege
            ' weiter auf dem Bild von vorhin (siehe ImageProcessor.MarkBaseSourceChanged).
            ImageProcessor.MarkBaseSourceChanged()
            If _preview Is Nothing OrElse _full Is Nothing Then Return
            If _preview.Width = _full.Width AndAlso _preview.Height = _full.Height Then
                ' Unskalierte Vorschau (kleines Bild): Region 1:1 ersetzen (Src-Blend, inkl. Alpha).
                Using canvas = New SKCanvas(_preview)
                    Using paint = New SKPaint With {.BlendMode = SKBlendMode.Src}
                        ImageProcessor.DrawBitmapShared(canvas, _full, rect, SKRect.Create(rect.Left, rect.Top, rect.Width, rect.Height), paint)
                    End Using
                End Using
                Return
            End If

            Dim scaleX = _preview.Width / CDbl(_full.Width)
            Dim scaleY = _preview.Height / CDbl(_full.Height)
            Dim previewRect = New SKRectI(
                Math.Max(0, CInt(Math.Floor(rect.Left * scaleX)) - 2),
                Math.Max(0, CInt(Math.Floor(rect.Top * scaleY)) - 2),
                Math.Min(_preview.Width, CInt(Math.Ceiling(rect.Right * scaleX)) + 2),
                Math.Min(_preview.Height, CInt(Math.Ceiling(rect.Bottom * scaleY)) + 2))
            If previewRect.Width <= 0 OrElse previewRect.Height <= 0 Then Return

            Using canvas = New SKCanvas(_preview)
                canvas.ClipRect(SKRect.Create(previewRect.Left, previewRect.Top, previewRect.Width, previewRect.Height))
                canvas.Clear(SKColors.Transparent)
                Using image = SKImage.FromPixels(_full.Info, _full.GetPixels(), _full.RowBytes)
                    Using paint = New SKPaint With {.IsAntialias = True}
                        canvas.DrawImage(image,
                                         New SKRect(0, 0, _full.Width, _full.Height),
                                         New SKRect(0, 0, _preview.Width, _preview.Height),
                                         PreviewSampling, paint)
                    End Using
                End Using
            End Using
        End Sub

        ''' <summary>Gibt das VOLL-Bitmap und alle Undo-Patches frei und vergisst die
        ''' Vorschau-Referenz (deren Besitz liegt beim EditorViewModel). Beim Bildwechsel und
        ''' Editor-Verlassen aufrufen.</summary>
        Public Sub Clear()
            Dim bakedChanged As Boolean
            SyncLock _lock
                For Each p In _patches
                    p.Kill()
                Next
                _patches.Clear()
                RetireFullLocked()
                _full = Nothing
                _preview = Nothing
                _contentVersion += 1
                _contentState = Nothing
                _initStamp += 1
                _permanentBaked = False
                _permanentUnrecorded = False
                bakedChanged = RecomputeBakedLocked()
                _hasAlphaHoles = False
            End SyncLock
            If bakedChanged Then RaiseEvent BakedContentChanged(Me, EventArgs.Empty)
            RaiseEvent ContentChanged(Me, EventArgs.Empty)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            Clear()
        End Sub

    End Class

End Namespace
