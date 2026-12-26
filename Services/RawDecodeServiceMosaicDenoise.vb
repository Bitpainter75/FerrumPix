Imports System
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading

Namespace Services

    ' Der Weg des Entrauschens auf dem Mosaik durch LibRaw (RawDenoiseMethod.Mosaic fuer Bayer, .MosaicXTrans
    ' fuer Fujis 6x6-Muster). Das Netz selbst steht in DenoiseModelServiceMosaic.vb, der Speicher fuer das Ergebnis und die
    ' Datei daneben in RawDecodeServiceModelDenoise.vb, gemeinsam mit TreeNet.
    '
    ' Welches der beiden Netze rechnet, folgt aus dem Mosaik (SensorMosaic.IsXTrans); dass es zum
    ' Verfahren im Rezept passt, prueft PrepareModelDenoise vorher (DenoiseModelService.MosaicNetworkFits).
    '
    ' DREI SCHRITTE:
    ' 1. Unter der Schleuse oeffnen und auspacken, wie jeder Decode (Fehlpixel, Pegel der Anwendung und
    '    Abschattung einer DNG eingeschlossen), und das Mosaik samt Pegeln kopieren. LibRaw schliesst.
    ' 2. OHNE die Schleuse das Netz ueber die Kopie. Es dauert Sekunden, auf dem Prozessor laenger; so
    '    lange soll keine Kachel und kein Betrachter warten.
    ' 3. Wieder unter der Schleuse oeffnen und auspacken, das Mosaik durch das entrauschte ersetzen und
    '    entwickeln lassen. Das Ergebnis geht NICHT in den Zwischenspeicher der linearen Daten: dort
    '    stehen die verrauschten, mit denen die Staerke mischt.
    '
    ' Das zweite Auspacken kostet bei 24 Megapixeln Bruchteile einer Sekunde. Das Handle ueber das Netz
    ' hinweg offen zu halten, sparte sie, hielte aber LibRaws ganzen Speicher fest.

    Partial Public NotInheritable Class RawDecodeService

        ' Hinter der Kopie von iparams in libraw_rawdata_t (FindRawImage) folgen die Masse, die internen
        ' Ausgabewerte und die Farbdaten. Versaetze ab dem Anfang der Kopie, aus libraw_types.h des
        ' Snapshots; bis zu den gelesenen Feldern steht kein long, sie gelten also auf allen Plattformen.
        ' Verglichen wird trotzdem: die Masse mit denen im Handle, der Weisspunkt mit LibRaws Getter.
        Private Const RawdataSizesOffset As Integer = 440
        Private Const RawdataFujiWidthOffset As Integer = 638
        Private Const RawdataColorOffset As Integer = 640
        Private Const ColorCblackOffset As Integer = 131072
        Private Const ColorBlackOffset As Integer = 147488
        Private Const ColorMaximumOffset As Integer = 147496
        ''' Groesstes Schwarzmuster, das LibRaws Feld fasst.
        Private Const BlackPatternCapacity As Integer = 4098

        ''' <summary>Traegt die Datei ein gewoehnliches Bayer-Mosaik, auf dem das Netz rechnen kann? Nur
        ''' ueber open_file, wie <see cref="ReadSensorPattern"/>. Nicht darunter fallen:
        ''' Vierfach-Bayer und Sondermuster (SensorMosaic.TryBayerPhase), vier Farben, um 45 Grad
        ''' gedrehte Fuji-Sensoren (das sichtbare Bild ist dort nicht das Mosaik) und die Rueckteile von
        ''' Phase One (LibRaw zieht deren Schwarz je Zeile erst beim Entwickeln ab).</summary>
        Public Shared Function HasPlainBayerMosaic(path As String) As Boolean
            If ReadSensorPattern(path) <> SensorPattern.Bayer Then Return False
            If Not _reentrant Then
                SyncLock _nativeLock
                    Return HasPlainBayerMosaicCore(path)
                End SyncLock
            End If
            Return HasPlainBayerMosaicCore(path)
        End Function

        Private Shared Function HasPlainBayerMosaicCore(path As String) As Boolean
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return False
            Dim pathPtr As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return False
                Dim iparams = _getIparams(handle)
                If iparams = IntPtr.Zero Then Return False
                Dim redRow = 0, redColumn = 0
                If Not SensorMosaic.TryBayerPhase(ReadUInt32(iparams, IparamsFiltersOffset), redRow, redColumn) Then Return False
                ' LibRaw legt das gedrehte Fuji-Bild in ein Quadrat, dessen Hoehe um eins unter der
                ' Breite liegt; sein Kennzeichen dafuer ist vor dem Auspacken nicht zu lesen.
                If String.Equals(FixedText(iparams, IparamsNormalizedMakeOffset).Trim(), "Fujifilm", StringComparison.OrdinalIgnoreCase) AndAlso
                   ReadUInt16(handle, SizesHeightOffset) = ReadUInt16(handle, SizesWidthOffset) - 1 Then Return False
                If LevelDecoderName(handle).StartsWith("phase_one", StringComparison.OrdinalIgnoreCase) Then Return False
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.PlainBayer", ex)
                Return False
            Finally
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>Traegt die Datei ein X-Trans-Mosaik, auf dem das Netz fuer X-Trans rechnen kann? Nur
        ''' ueber open_file. Das 6x6-Muster muss das bekannte sein (SensorMosaic.TryXTransPhase), in
        ''' irgendeiner Lage; drei Farben. Ein gedrehter Sensor (fuji_width) faellt erst beim Auspacken
        ''' auf (MosaicStage), bei X-Trans gibt es keinen.</summary>
        Public Shared Function HasXTransMosaic(path As String) As Boolean
            If ReadSensorPattern(path) <> SensorPattern.XTrans Then Return False
            If Not _reentrant Then
                SyncLock _nativeLock
                    Return HasXTransMosaicCore(path)
                End SyncLock
            End If
            Return HasXTransMosaicCore(path)
        End Function

        Private Shared Function HasXTransMosaicCore(path As String) As Boolean
            Dim handle = InitHandle(path)
            If handle = IntPtr.Zero Then Return False
            Dim pathPtr As IntPtr = IntPtr.Zero
            Try
                pathPtr = StringToUtf8(path)
                If _openFile(handle, pathPtr) <> 0 Then Return False
                Dim iparams = _getIparams(handle)
                If iparams = IntPtr.Zero Then Return False
                If ReadUInt32(iparams, IparamsFiltersOffset) <> 9UI OrElse Marshal.ReadInt32(iparams, IparamsColorsOffset) <> 3 Then Return False
                Dim row = 0, column = 0
                Return SensorMosaic.TryXTransPhase(ReadXTransPattern(iparams), row, column)
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.XTransMosaic", ex)
                Return False
            Finally
                CloseHandle(handle)
                If pathPtr <> IntPtr.Zero Then Marshal.FreeCoTaskMem(pathPtr)
            End Try
        End Function

        ''' <summary>LibRaws 6x6-Muster (iparams.xtrans, 36 Zeichen gleich hinter filters), je Stelle die
        ''' Farbe 0 bis 2 fuer den sichtbaren Bereich. <paramref name="iparams"/> ist der Anfang von
        ''' libraw_iparams_t oder seiner Kopie in libraw_rawdata_t.</summary>
        Private Shared Function ReadXTransPattern(iparams As IntPtr) As Integer()
            Dim bytes(35) As Byte
            Marshal.Copy(IntPtr.Add(iparams, IparamsFiltersOffset + 4), bytes, 0, 36)
            Dim colors(35) As Integer
            For i = 0 To 35
                colors(i) = If(bytes(i) > 127, CInt(bytes(i)) - 256, CInt(bytes(i)))
            Next
            Return colors
        End Function

        Private Shared Function ReadUInt16(base As IntPtr, offset As Integer) As Integer
            Return Marshal.ReadInt16(base, offset) And &HFFFF
        End Function

        Private Shared Function ReadUInt32(base As IntPtr, offset As Integer) As UInteger
            Return CUInt(Marshal.ReadInt32(base, offset) And &HFFFFFFFFL)
        End Function

        ''' <summary>Was ein Durchgang durch <see cref="DecodeCore"/> fuer das Entrauschen auf dem Mosaik
        ''' anders macht: lesen und aufhoeren (<see cref="Replacement"/> Nothing) oder ersetzen und das
        ''' entwickelte Ergebnis hier abliefern statt im Zwischenspeicher.</summary>
        Private NotInheritable Class MosaicStage
            ''' <summary>Die entrauschten Rohwerte fuer den zweiten Durchgang.</summary>
            Public Replacement As UShort()
            ''' <summary>Das gelesene Mosaik des ersten Durchgangs.</summary>
            Public Mosaic As SensorMosaic
            ''' <summary>Die entwickelten linearen Daten des zweiten.</summary>
            Public Linear As Byte()
            Public Width As Integer
            Public Height As Integer
            Public Normalization As Double
            Public Reason As String = ""

            ' Die Pegel, die die Anwendung LibRaw vorgibt (TryApplyLevelOverride).
            Private _userBlack As Integer = -1
            Private ReadOnly _userCblack As Integer() = {-1000001, -1000001, -1000001, -1000001}
            Private _userRange As Integer = -1

            ''' <summary>Die Pegelvorgaben lesen. GLEICH nach TryApplyLevelOverride zu rufen:
            ''' FindParamsBase stellt danach Ausgabefarbraum und Lichtermodus auf ihre Grundwerte, spaeter
            ''' gerufen naehme es dem Decode den Kameraraum. Ohne gefundene Parameter hat auch
            ''' TryApplyLevelOverride nichts geschrieben.</summary>
            Public Sub ReadUserLevels(handle As IntPtr)
                Dim base = FindParamsBase(handle)
                If base < 0 Then Return
                _userBlack = Marshal.ReadInt32(handle, base + UserBlackOffset)
                For i = 0 To 3
                    _userCblack(i) = Marshal.ReadInt32(handle, base + UserCblackOffset + 4 * i)
                Next
                _userRange = Marshal.ReadInt32(handle, base + UserSatOffset)
            End Sub

            ''' <summary>Unmittelbar vor LibRaws Entwicklung. True heisst weiter entwickeln.</summary>
            Public Function Exchange(handle As IntPtr) As Boolean
                Dim copyOffset = 0
                Dim rawImage = FindRawImage(handle, copyOffset)
                If rawImage = IntPtr.Zero Then
                    Reason = "Rohdaten nicht gefunden"
                    Return False
                End If
                Dim width = ReadUInt16(handle, SizesWidthOffset), height = ReadUInt16(handle, SizesHeightOffset)
                Dim top = ReadUInt16(handle, SizesTopMarginOffset), left = ReadUInt16(handle, SizesLeftMarginOffset)
                Dim pitch = Marshal.ReadInt32(handle, SizesRawPitchOffset)
                If width <= 0 OrElse height <= 0 OrElse pitch < (left + width) * 2 OrElse
                   top + height > ReadUInt16(handle, SizesRawHeightOffset) Then
                    Reason = $"Masse unbrauchbar ({width}x{height}, Rand {left},{top}, Zeile {pitch})"
                    Return False
                End If
                If Replacement Is Nothing Then
                    ReadMosaic(handle, IntPtr.Add(handle, copyOffset), rawImage, width, height, top, left, pitch)
                    Return False
                End If
                If Replacement.Length <> width * height Then
                    Reason = "das entrauschte Mosaik hat eine andere Groesse"
                    Return False
                End If
                CopyVisible(rawImage, Replacement, width, height, top, left, pitch, toNative:=True)
                Return True
            End Function

            Private Sub ReadMosaic(handle As IntPtr, copy As IntPtr, rawImage As IntPtr, width As Integer, height As Integer,
                                   top As Integer, left As Integer, pitch As Integer)
                ' Stimmt der Aufbau bis hierher? Acht Masse zu zwei Byte und die Zeilenlaenge.
                For offset = 0 To 16 Step 4
                    If Marshal.ReadInt32(copy, RawdataSizesOffset + offset) <> Marshal.ReadInt32(handle, SizesRawHeightOffset + offset) Then
                        Reason = "Aufbau der Rohdaten unbekannt (Masse)"
                        Return
                    End If
                Next
                If ReadUInt16(copy, RawdataFujiWidthOffset) <> 0 Then
                    Reason = "gedrehter Sensor"
                    Return
                End If
                If Marshal.ReadInt32(copy, IparamsColorsOffset) <> 3 Then
                    Reason = "nicht drei Farben"
                    Return
                End If
                Dim color = IntPtr.Add(copy, RawdataColorOffset)
                Dim white = Marshal.ReadInt32(color, ColorMaximumOffset)
                If _getColorMaximum Is Nothing OrElse white <> _getColorMaximum(handle) Then
                    Reason = "Aufbau der Rohdaten unbekannt (Weisspunkt)"
                    Return
                End If
                ' Schwarz wie in LibRaws dcraw_process: eine Vorgabe ersetzt die Werte der Datei, und das
                ' Muster je Stelle gilt dann nicht mehr.
                Dim black = If(_userBlack >= 0, _userBlack, Marshal.ReadInt32(color, ColorBlackOffset))
                Dim given = _userBlack >= 0
                Dim perColor(3) As Integer
                For i = 0 To 3
                    If _userCblack(i) > -1000000 Then
                        perColor(i) = _userCblack(i)
                        given = True
                    Else
                        perColor(i) = Marshal.ReadInt32(color, ColorCblackOffset + 4 * i)
                    End If
                Next
                Dim rows = 0, columns = 0
                Dim pattern As Integer() = Nothing
                If Not given Then
                    rows = Marshal.ReadInt32(color, ColorCblackOffset + 16)
                    columns = Marshal.ReadInt32(color, ColorCblackOffset + 20)
                    If rows > 0 AndAlso columns > 0 Then
                        If CLng(rows) * columns > BlackPatternCapacity Then
                            Reason = $"Schwarzmuster {rows}x{columns} unbrauchbar"
                            Return
                        End If
                        pattern = New Integer(rows * columns - 1) {}
                        Marshal.Copy(IntPtr.Add(color, ColorCblackOffset + 24), pattern, 0, pattern.Length)
                    End If
                End If
                Dim samples(width * height - 1) As UShort
                CopyVisible(rawImage, samples, width, height, top, left, pitch, toNative:=False)
                Dim filters = ReadUInt32(copy, IparamsFiltersOffset)
                If filters = 9UI Then
                    Mosaic = SensorMosaic.CreateXTrans(width, height, samples, ReadXTransPattern(copy),
                                                       Marshal.ReadInt32(handle, SizesFlipOffset), black, perColor,
                                                       pattern, rows, columns, white, Math.Max(0, _userRange), Reason)
                Else
                    Mosaic = SensorMosaic.Create(width, height, samples, filters,
                                                 Marshal.ReadInt32(handle, SizesFlipOffset), black, perColor,
                                                 pattern, rows, columns, white, Math.Max(0, _userRange), Reason)
                End If
            End Sub

            ''' <summary>Der sichtbare Bereich zwischen LibRaws Puffer und einem eigenen Feld. Der
            ''' Sensorrand bleibt unberuehrt.</summary>
            Private Shared Sub CopyVisible(rawImage As IntPtr, samples As UShort(), width As Integer, height As Integer,
                                           top As Integer, left As Integer, pitch As Integer, toNative As Boolean)
                ' Marshal.Copy kennt kein UShort; die Laufzeit nimmt dasselbe Feld als Short.
                Dim words = DirectCast(DirectCast(samples, Object), Short())
                For y = 0 To height - 1
                    Dim row = New IntPtr(rawImage.ToInt64() + CLng(top + y) * pitch + left * 2L)
                    If toNative Then
                        Marshal.Copy(words, y * width, row, width)
                    Else
                        Marshal.Copy(row, words, y * width, width)
                    End If
                Next
            End Sub

            ''' <summary>Die linearen Daten des zweiten Durchgangs uebernehmen.</summary>
            Public Sub TakeLinear(pixels As IntPtr, width As Integer, height As Integer, normalization As Double)
                Dim data(width * height * 6 - 1) As Byte
                Marshal.Copy(pixels, data, 0, data.Length)
                Me.Width = width
                Me.Height = height
                Me.Normalization = normalization
                Linear = data
            End Sub
        End Class

        ''' <summary>Einen Durchgang rechnen, durch die Schleuse und abbrechbar wie das Vorwaermen.</summary>
        Private Shared Sub RunMosaicStage(path As String, stage As MosaicStage, cancel As CancellationToken)
            DecodeGate.Run(
                Function() As Boolean
                    RunWhileWanted(Function() Not cancel.IsCancellationRequested,
                        Function() As Boolean
                            If _reentrant Then
                                DecodeCore(path, 0.0, Nothing, warmOnly:=True, mosaicStage:=stage)
                            Else
                                SyncLock _nativeLock
                                    DecodeCore(path, 0.0, Nothing, warmOnly:=True, mosaicStage:=stage)
                                End SyncLock
                            End If
                            Return True
                        End Function)
                    Return True
                End Function)
        End Sub

        ''' <summary>Das Netz auf dem Mosaik ueber diese Datei laufen lassen; die fertigen linearen Daten,
        ''' oder Nothing bei Abbruch und Fehlschlag. <paramref name="noisy"/> und die drei Angaben
        ''' dahinter sind die verrauschten Daten des Zwischenspeichers.</summary>
        Private Shared Function DenoiseOnMosaic(path As String, noisy As Byte(), width As Integer, height As Integer,
                                                normalization As Double, toneMatrix As Single(),
                                                processing As MosaicProcessing, cancel As CancellationToken) As Byte()
            Dim name = IO.Path.GetFileName(path)
            Dim clock = Diagnostics.Stopwatch.StartNew()
            Try
                Dim stage As New MosaicStage()
                RunMosaicStage(path, stage, cancel)
                If cancel.IsCancellationRequested Then Return Nothing
                If stage.Mosaic Is Nothing Then
                    DiagnosticLogService.LogAlways("Entrauschen", $"{name}: kein Mosaik fuer das Netz - {If(stage.Reason.Length > 0, stage.Reason, "Decode gescheitert")}")
                    Return Nothing
                End If
                Dim readMs = clock.ElapsedMilliseconds
                Dim cells = stage.Mosaic.CollectCells()
                Dim cleaned As DenoiseModelService.MosaicDenoiseResult
                Dim waited As Long
                Using ModelTurn.Enter(cancel)
                    If cancel.IsCancellationRequested Then Return Nothing
                    ' Das Warten auf das Modell zaehlt nicht zum Netz.
                    waited = clock.ElapsedMilliseconds - readMs
                    cleaned = DenoiseModelService.DenoiseMosaic(stage.Mosaic, processing, cancel)
                End Using
                If cleaned Is Nothing OrElse cancel.IsCancellationRequested Then Return Nothing
                Dim networkMs = clock.ElapsedMilliseconds
                stage.Mosaic = Nothing
                stage.Replacement = cleaned.Samples
                RunMosaicStage(path, stage, cancel)
                If cancel.IsCancellationRequested Then Return Nothing
                If stage.Linear Is Nothing Then
                    DiagnosticLogService.LogAlways("Entrauschen", $"{name}: das entrauschte Mosaik liess sich nicht entwickeln - {stage.Reason}")
                    Return Nothing
                End If
                ' Beide Durchgaenge rechnen mit denselben Einstellungen; wurde dazwischen eine umgelegt,
                ' passen die Daten nicht zu den verrauschten.
                If stage.Width <> width OrElse stage.Height <> height OrElse stage.Normalization <> normalization Then
                    DiagnosticLogService.LogAlways("Entrauschen", $"{name}: entrauschte und verrauschte Daten passen nicht zusammen - Lauf faellt aus")
                    Return Nothing
                End If
                stage.Replacement = Nothing
                Dim developMs = clock.ElapsedMilliseconds
                Dim result = DenoiseModelService.FinishMosaicLevels(noisy, stage.Linear, width, height, normalization, toneMatrix, cells, cleaned.Noise, processing)
                MergeRunTrace.Record("Mosaik auspacken", readMs)
                MergeRunTrace.Record("Netz", networkMs - readMs - waited)
                MergeRunTrace.Record("entrauschtes Mosaik entwickeln", developMs - networkMs)
                MergeRunTrace.Record("Tiefen", clock.ElapsedMilliseconds - developMs)
                DenoiseModelService.LastReport = String.Format(
                    LocalizationService.T("Bild {0}x{1}, {2} Kacheln, {3} s"),
                    width, height, cleaned.Tiles, clock.Elapsed.TotalSeconds.ToString("F0"))
                DiagnosticLogService.LogAlways("Entrauschen",
                    $"{name}: Netz auf dem Mosaik, {cleaned.Tiles} Kacheln auf {cleaned.DeviceLabel}, {cleaned.RecomputedTiles} auf dem Prozessor nachgerechnet, " &
                    $"{cleaned.KeptTiles} im Original; lesen {readMs} ms, Netz {networkMs - readMs - waited} ms, entwickeln {developMs - networkMs} ms, " &
                    $"Tiefen {clock.ElapsedMilliseconds - developMs} ms")
                Return result
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.DenoiseOnMosaic", ex)
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
