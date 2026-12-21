Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports MetadataExtractor
Imports MetadataExtractor.Formats.Exif

Namespace Services

    ''' <summary>Wonach eine Auswahl in Reihen geteilt wird.</summary>
    Public Enum MergeSeriesSplitMode
        ''' <summary>Eine neue Reihe beginnt nach einer Pause, die laenger ist als der Abstand.</summary>
        TimeGap
        ''' <summary>Je eine feste Anzahl Aufnahmen.</summary>
        Count
        ''' <summary>Eine neue Reihe beginnt, sobald sich eine Belichtung wiederholt (HDR).</summary>
        ExposurePattern
    End Enum

    ''' <summary>Eine Aufnahme mit dem, was das Teilen braucht: Aufnahmezeit samt Bruchteilen der Sekunde
    ''' und der Lichtwert. Gelesen wird nur der Kopf der Datei.</summary>
    Public NotInheritable Class MergeSeriesShot
        Public Property Path As String = ""
        ''' <summary>Aufnahmezeit, Nothing ohne Angabe in der Datei.</summary>
        Public Property Taken As DateTime?
        Public Property ExposureSeconds As Double
        Public Property Aperture As Double
        Public Property Iso As Double

        ''' <summary>Liest Zeit und Belichtung aus dem EXIF der Datei; fehlt dort etwas, aus dem Kopf der
        ''' RAW (ohne Bruchteile der Sekunde). Eine Datei ohne lesbare Angaben bleibt ohne Zeit.</summary>
        Public Shared Function Read(path As String) As MergeSeriesShot
            Dim shot As New MergeSeriesShot With {.Path = If(path, "")}
            Try
                Dim directories = ExifService.ReadMetadataDirectories(path, retryWithoutEmptyXmp:=False)
                For Each directory In directories.OfType(Of ExifSubIfdDirectory)()
                    If Not shot.Taken.HasValue Then
                        Dim taken = ExifService.ParseExifDateTime(directory.GetString(ExifSubIfdDirectory.TagDateTimeOriginal))
                        If taken.HasValue Then
                            Dim fraction = If(directory.GetString(ExifSubIfdDirectory.TagSubsecondTimeOriginal), "").Trim()
                            Dim digits = New String(fraction.TakeWhile(AddressOf Char.IsDigit).ToArray())
                            Dim value As Double
                            If digits.Length > 0 AndAlso Double.TryParse("0." & digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, value) Then
                                taken = taken.Value.AddSeconds(value)
                            End If
                            shot.Taken = taken
                        End If
                    End If
                    Dim rational As Rational
                    If shot.ExposureSeconds <= 0 AndAlso directory.TryGetRational(ExifSubIfdDirectory.TagExposureTime, rational) AndAlso rational.Denominator <> 0 Then
                        shot.ExposureSeconds = rational.ToDouble()
                    End If
                    If shot.Aperture <= 0 AndAlso directory.TryGetRational(ExifSubIfdDirectory.TagFNumber, rational) AndAlso rational.Denominator <> 0 Then
                        shot.Aperture = rational.ToDouble()
                    End If
                    Dim iso As Integer
                    If shot.Iso <= 0 AndAlso directory.TryGetInt32(ExifSubIfdDirectory.TagIsoEquivalent, iso) Then shot.Iso = iso
                Next
            Catch ex As Exception
                DiagnosticLogService.LogAlways("MergeSeries", $"EXIF nicht lesbar: {IO.Path.GetFileName(path)}: {ex.Message}")
            End Try
            If (Not shot.Taken.HasValue OrElse shot.ExposureSeconds <= 0) AndAlso RawPreviewService.IsCameraRaw(path) Then
                Dim meta = RawDecodeService.ReadFileMetadata(path)
                If meta IsNot Nothing Then
                    If Not shot.Taken.HasValue Then shot.Taken = meta.Taken
                    If shot.ExposureSeconds <= 0 Then shot.ExposureSeconds = meta.ShutterSeconds
                    If shot.Aperture <= 0 Then shot.Aperture = meta.Aperture
                    If shot.Iso <= 0 Then shot.Iso = meta.Iso
                End If
            End If
            Return shot
        End Function
    End Class

    ''' <summary>
    ''' Teilt eine Auswahl in Reihen zum Zusammenfuegen (Plan ZUSAMMENFUEGEN.md, Fahrplan Punkt 10): nach
    ''' dem Zeitabstand, nach einer festen Anzahl oder nach dem Belichtungsmuster. Das Ergebnis ist je
    ''' Aufnahme ein Merker "beginnt eine Reihe"; so laesst sich die Teilung in der Vorschau Aufnahme fuer
    ''' Aufnahme nachstellen (Merker aus heisst mit der vorigen Reihe zusammenlegen, an heisst teilen).
    '''
    ''' WARUM 10 SEKUNDEN AB WERK: gemessen an echten Reihen (Plan, Punkt 10). Innerhalb einer Reihe lagen
    ''' hoechstens 4 Sekunden zwischen zwei Aufnahmen (Fokusreihe Saemling; Belichtungsreihen 2 Sekunden),
    ''' zwischen zwei Reihen derselben Kamera mindestens 21 Sekunden (52 Fokusreihen eines Datensatzes;
    ''' Belichtungsreihen 117 Sekunden). Der Wert liegt dazwischen, mit Luft nach beiden Seiten.
    '''
    ''' DAS BELICHTUNGSMUSTER IST NICHT DIE VORGABE: es trennt nur Reihen, die ohne Pause mit denselben
    ''' Stufen aufeinander folgen. Aendert sich das Licht zwischen zwei Reihen, liegt die neue Reihe um
    ''' Bruchteile einer Blende anders, und die erste Wiederholung faellt mitten in sie (gemessen: X-T2,
    ''' sieben Reihen zu sieben Aufnahmen, keine genau getroffen).
    ''' </summary>
    Public NotInheritable Class MergeSeriesSplitter

        ''' <summary>Der Zeitabstand ab Werk in Sekunden (gemessen, siehe oben).</summary>
        Public Const DefaultGapSeconds As Double = 10.0
        ''' <summary>Die Anzahl ab Werk beim Teilen nach Anzahl: die haeufigste Belichtungsreihe.</summary>
        Public Const DefaultCount As Integer = 3

        Private Sub New()
        End Sub

        ''' <summary>Die Aufnahmen in der Reihenfolge der Aufnahme: Zeit, bei gleicher Zeit der Name mit
        ''' Zahlen nach ihrem Wert (wie der Fokusstapel der Galerie). Ohne Zeit nach dem Namen ans Ende.</summary>
        Public Shared Function InShootingOrder(shots As IEnumerable(Of MergeSeriesShot)) As List(Of MergeSeriesShot)
            Return If(shots, Enumerable.Empty(Of MergeSeriesShot)()).Where(Function(s) s IsNot Nothing).
                OrderBy(Function(s) If(s.Taken.HasValue, 0, 1)).
                ThenBy(Function(s) If(s.Taken, DateTime.MinValue)).
                ThenBy(Function(s) ViewModels.GalleryViewModel.NaturalFileKey(IO.Path.GetFileName(s.Path)), StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Je Aufnahme (in der gegebenen Reihenfolge), ob mit ihr eine neue Reihe beginnt; die
        ''' erste beginnt immer eine. Nach dem Zeitabstand bleibt eine Aufnahme ohne Zeit bei ihrer
        ''' Vorgaengerin. Nach dem Belichtungsmuster endet eine Reihe, sobald sich eine Belichtung
        ''' wiederholt (dieselbe Regel wie die Erkennung der Belichtungsreihen in der Galerie); eine
        ''' Aufnahme ohne Belichtungszeit beginnt eine neue.</summary>
        Public Shared Function SeriesStarts(shots As IReadOnlyList(Of MergeSeriesShot), mode As MergeSeriesSplitMode,
                                            Optional gapSeconds As Double = DefaultGapSeconds,
                                            Optional count As Integer = DefaultCount) As Boolean()
            Dim n = If(shots Is Nothing, 0, shots.Count)
            Dim starts(Math.Max(0, n) - 1) As Boolean
            If n = 0 Then Return starts
            starts(0) = True
            Select Case mode
                Case MergeSeriesSplitMode.Count
                    Dim size = Math.Max(1, count)
                    For i = 1 To n - 1
                        starts(i) = i Mod size = 0
                    Next
                Case MergeSeriesSplitMode.ExposurePattern
                    Dim useAperture = shots.All(Function(s) s.Aperture > 0)
                    Dim useIso = shots.All(Function(s) s.Iso > 0)
                    Dim current As New List(Of Double)()
                    For i = 0 To n - 1
                        Dim value = ExposureBracketService.ExposureValue(shots(i).ExposureSeconds, shots(i).Aperture, shots(i).Iso, useAperture, useIso)
                        If Not value.HasValue Then
                            starts(i) = True
                            current.Clear()
                            Continue For
                        End If
                        If i > 0 AndAlso current.Any(Function(c) Math.Abs(c - value.Value) < ExposureBracketService.SameExposure) Then
                            starts(i) = True
                            current.Clear()
                        End If
                        current.Add(value.Value)
                    Next
                Case Else
                    For i = 1 To n - 1
                        Dim previous = shots(i - 1).Taken
                        Dim this = shots(i).Taken
                        starts(i) = previous.HasValue AndAlso this.HasValue AndAlso (this.Value - previous.Value).TotalSeconds > gapSeconds
                    Next
            End Select
            Return starts
        End Function

        ''' <summary>Die Reihen aus den Merkern von <see cref="SeriesStarts"/>; die erste Aufnahme beginnt
        ''' immer eine Reihe, auch wenn ihr Merker aus ist.</summary>
        Public Shared Function Group(Of T)(items As IReadOnlyList(Of T), starts As IReadOnlyList(Of Boolean)) As List(Of List(Of T))
            Dim result As New List(Of List(Of T))()
            If items Is Nothing Then Return result
            For i = 0 To items.Count - 1
                If result.Count = 0 OrElse (starts IsNot Nothing AndAlso i < starts.Count AndAlso starts(i)) Then result.Add(New List(Of T)())
                result(result.Count - 1).Add(items(i))
            Next
            Return result
        End Function

    End Class

End Namespace
