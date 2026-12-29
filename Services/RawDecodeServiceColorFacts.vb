Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Threading.Tasks

Namespace Services

    ' ── Die entpackten Farbfakten: unter der Schleuse, gemerkt, im Hintergrund vorbereitet ──────
    '
    ' ReadCameraColorFacts liest im Regelfall nach open_file (unter 1 ms, ohne Schleuse). Nur wenn
    ' dort keine brauchbaren Multiplikatoren stehen, wird entpackt: in der Ablage 69 von 1993 RAWs
    ' (CRW, X3F, Monochrom- und Scanner-DNG, einige aeltere Formate), allein 10 bis 650 ms. Dieses
    ' Entpacken ist eine LibRaw-Arbeit wie ein Decode und laeuft deshalb unter DecodeGate; in der
    ' Anwendung laeuft nie mehr als eine zugleich. Dafuer kann es hinter einem laufenden Decode
    ' warten, und darauf darf der Anzeigefaden nicht warten.
    '
    ' DESHALB ZWEI TEILE:
    ' - Das Ergebnis des Entpackens wird je Datei gemerkt (Laenge, Schreibzeit und der Schalter der
    '   zwei Kameramatrizen als Stempel). Ein zweiter Aufruf fuer dieselbe Datei liest nur open_file
    '   und nimmt dann das Gemerkte, ohne Schleuse und ohne Warten. Gemerkt wird auch ein leeres
    '   Ergebnis (eine fertig gerenderte DNG hat keinen Aufnahme-Weissabgleich): es aendert sich fuer
    '   dieselbe Datei nicht.
    ' - PrepareCameraColorFactsAsync fuer den Anzeigefaden: liest open_file, und braucht die Datei
    '   das Entpacken, laeuft es im Hintergrund unter der Schleuse; die Aufgabe ist fertig, sobald das
    '   Ergebnis gemerkt ist. Der Editor wartet beim Oeffnen mit Await darauf, bevor er Startwerte
    '   und Aufnahme-Anker liest; alle spaeteren Aufrufe am offenen Bild (Zuruecksetzen, Negativ,
    '   Presets) treffen das Gemerkte. Die zuletzt vorbereitete Datei faellt nie aus dem Speicher.
    '
    ' Der Weg aus dem Decode heraus (die Fakten am Handle eines ohnehin laufenden Decodes ablesen)
    ' ist nicht gegangen: ein Decode entpackt nicht immer (16-Bit-Zwischenspeicher aus dem
    ' Vorwaermen, 8-Bit-Speicher, DNG ueber open_buffer), und der Editor braucht die Fakten vor dem
    ' ersten Bild mit Rezept; ein eigener Rueckfall waere ohnehin noetig gewesen.
    Partial Public NotInheritable Class RawDecodeService

        ''' <summary>Wie viele entpackte Farbfakten gemerkt bleiben. Ein Eintrag ist ein paar hundert
        ''' Byte; die Zahl deckt eine Sitzung mit vielen alten Kompaktkameras.</summary>
        Private Const RememberedColorFactsCapacity As Integer = 256

        Private NotInheritable Class RememberedColorFacts
            Public Stamp As String
            Public Facts As CameraColorFacts
        End Class

        Private Shared ReadOnly _colorFactsLock As New Object()
        Private Shared ReadOnly _rememberedColorFacts As New Dictionary(Of String, RememberedColorFacts)(PathIdentity.Comparer)
        ''' In der Reihenfolge des Merkens; der aelteste Eintrag geht zuerst.
        Private Shared ReadOnly _rememberedColorFactsOrder As New Queue(Of String)()
        ''' Laufende Vorbereitungen je Datei, damit dieselbe Datei nicht zweimal entpackt wird.
        Private Shared ReadOnly _pendingColorFacts As New Dictionary(Of String, Task)(PathIdentity.Comparer)
        ''' Die zuletzt vorbereitete Datei (das offene Bild im Editor); sie wird nie verdraengt.
        Private Shared _preparedColorFactsPath As String

        ''' <summary>Fuer den Anzeigefaden: sorgt dafuer, dass <see cref="ReadCameraColorFacts"/> fuer
        ''' <paramref name="path"/> danach ohne Warten antwortet. Liest selbst nur open_file (unter
        ''' 1 ms, wie bisher auf dem Anzeigefaden). Braucht die Datei das Entpacken und ist es noch
        ''' nicht gemerkt, laeuft es im Hintergrund unter <see cref="DecodeGate"/>; die Aufgabe endet,
        ''' wenn das Ergebnis gemerkt ist. Sonst kommt eine erledigte Aufgabe zurueck. Wirft nicht.</summary>
        Public Shared Function PrepareCameraColorFactsAsync(path As String) As Task
            Try
                If Not CanReadCameraColorFacts(path) Then Return Task.CompletedTask
                ' Ohne reentrante Bibliothek nimmt schon open_file _nativeLock, den ein laufender
                ' Decode die ganze Zeit haelt. Dann liest auch der schnelle Weg im Hintergrund, und
                ' ReadCameraColorFacts merkt sich in diesem Fall auch die schnelle Antwort.
                If _reentrant Then
                    Dim quick = ReadCameraColorFactsQuick(path, ImageAdjustments.CurrentChdkDevelopmentVersion)
                    If Not quick.NeedsUnpack Then Return Task.CompletedTask
                End If
                Dim stamp = ColorFactsStamp(path, ImageAdjustments.CurrentChdkDevelopmentVersion)
                SyncLock _colorFactsLock
                    _preparedColorFactsPath = path
                    Dim remembered As RememberedColorFacts = Nothing
                    If stamp IsNot Nothing AndAlso _rememberedColorFacts.TryGetValue(path, remembered) AndAlso
                       String.Equals(remembered.Stamp, stamp, StringComparison.Ordinal) Then
                        Return Task.CompletedTask
                    End If
                    Dim pending As Task = Nothing
                    If _pendingColorFacts.TryGetValue(path, pending) Then Return pending
                    ' Das Entfernen am Ende wartet auf _colorFactsLock, steht also sicher nach dem
                    ' Eintragen hier.
                    pending = Task.Run(Sub()
                                           Try
                                               ReadCameraColorFacts(path)
                                           Catch ex As Exception
                                               DiagnosticLogService.LogException("RawDecodeService.PrepareCameraColorFacts", ex)
                                           Finally
                                               SyncLock _colorFactsLock
                                                   _pendingColorFacts.Remove(path)
                                               End SyncLock
                                           End Try
                                       End Sub)
                    _pendingColorFacts(path) = pending
                    Return pending
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("RawDecodeService.PrepareCameraColorFacts", ex)
                Return Task.CompletedTask
            End Try
        End Function

        ''' <summary>NUR FUER MESSPROGRAMME UND DEN PRUEFSTAND (per Reflexion): vergisst alle
        ''' gemerkten Farbfakten, damit der naechste Aufruf wieder entpackt.</summary>
        Friend Shared Sub ForgetRememberedColorFacts()
            SyncLock _colorFactsLock
                _rememberedColorFacts.Clear()
                _rememberedColorFactsOrder.Clear()
                _preparedColorFactsPath = Nothing
            End SyncLock
        End Sub

        ''' <summary>Laenge, Schreibzeit und der Schalter, von dem der Farbort abhaengt
        ''' (IlluminantMatricesEnabled), bei einer umgewandelten linearen DNG und einer Schwarzweisskamera auch die Fassung. Nothing, wenn die Datei nicht lesbar ist; dann wird nichts
        ''' gemerkt.</summary>
        Private Shared Function ColorFactsStamp(path As String, chdkVersion As Integer) As String
            Try
                Dim info As New FileInfo(path)
                If Not info.Exists Then Return Nothing
                Return info.Length.ToString(CultureInfo.InvariantCulture) & "|" &
                       info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) & "|" &
                       If(IlluminantMatricesEnabled, "1", "0") &
                       If(chdkVersion < ImageAdjustments.CurrentChdkDevelopmentVersion AndAlso (IsConvertedLinearDngFile(path) OrElse IsMonochromeRawFile(path)), "|0", "")
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function TryGetRememberedColorFacts(path As String, stamp As String,
                                                           ByRef facts As CameraColorFacts) As Boolean
            facts = Nothing
            If stamp Is Nothing Then Return False
            SyncLock _colorFactsLock
                Dim remembered As RememberedColorFacts = Nothing
                If Not _rememberedColorFacts.TryGetValue(path, remembered) Then Return False
                If Not String.Equals(remembered.Stamp, stamp, StringComparison.Ordinal) Then Return False
                facts = remembered.Facts
                Return True
            End SyncLock
        End Function

        Private Shared Sub RememberColorFacts(path As String, stamp As String, facts As CameraColorFacts)
            If stamp Is Nothing Then Return
            SyncLock _colorFactsLock
                If Not _rememberedColorFacts.ContainsKey(path) Then _rememberedColorFactsOrder.Enqueue(path)
                _rememberedColorFacts(path) = New RememberedColorFacts With {.Stamp = stamp, .Facts = facts}
                ' Den aeltesten verdraengen, nie die zuletzt vorbereitete Datei. Es gibt hoechstens
                ' eine solche, die Schleife endet also.
                Do While _rememberedColorFacts.Count > RememberedColorFactsCapacity AndAlso _rememberedColorFactsOrder.Count > 0
                    Dim oldest = _rememberedColorFactsOrder.Dequeue()
                    If _preparedColorFactsPath IsNot Nothing AndAlso
                       String.Equals(oldest, _preparedColorFactsPath, PathIdentity.Comparison) Then
                        _rememberedColorFactsOrder.Enqueue(oldest)
                        Continue Do
                    End If
                    _rememberedColorFacts.Remove(oldest)
                Loop
            End SyncLock
        End Sub

    End Class

End Namespace
