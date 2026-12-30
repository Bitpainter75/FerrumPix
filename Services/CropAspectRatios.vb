Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Globalization
Imports System.Linq

Namespace Services

    ''' <summary>Die Seitenverhaeltnisse des Zuschneiderahmens: die festen Knoepfe und die eigenen des
    ''' Nutzers. Editor und Betrachter zeigen dieselbe Liste.
    '''
    ''' <para>EIN VERHAELTNIS IST SEIN NAME, "65:24" oder "2.39:1", immer mit Punkt: so steht es in den
    ''' Einstellungen, unabhaengig von Sprache und Region. Das Komma kommt erst in der Anzeige dazu
    ''' (<see cref="DisplayName"/>).</para>
    '''
    ''' <para>In den Einstellungen wird nie aufgeraeumt: ein Eintrag, den diese Fassung nicht lesen kann,
    ''' erscheint nicht als Knopf und bleibt in der Datei stehen.</para></summary>
    Public NotInheritable Class CropAspectRatios

        Private Sub New()
        End Sub

        ''' <summary>Die festen Knoepfe, in ihrer Reihenfolge.</summary>
        Public Shared ReadOnly FixedNames As IReadOnlyList(Of String) =
            {"1:1", "4:3", "3:2", "5:4", "16:9", "3:4", "2:3", "4:5", "9:16"}

        ''' <summary>Hoechstens so viel laenger ist die eine Seite. Darueber bliebe von einem Bild nur ein
        ''' Strich.</summary>
        Public Const MaxRatio As Decimal = 20D
        Private Const MaxNumber As Decimal = 99999D
        Private Const DecimalPlaces As Integer = 4

        ' ── Lesen und Schreiben eines Verhaeltnisses ──────────────────────────────

        ''' <summary>Eine Seite, wie sie im Feld steht: mit Komma oder Punkt, groesser als 0.</summary>
        Public Shared Function TryParseSide(text As String, ByRef value As Decimal) As Boolean
            value = 0D
            Dim normalized = If(text, "").Trim().Replace(","c, "."c)
            Dim parsed As Decimal
            If Not Decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, parsed) Then Return False
            parsed = Math.Round(parsed, DecimalPlaces)
            If parsed <= 0D OrElse parsed > MaxNumber Then Return False
            value = parsed
            Return True
        End Function

        ''' <summary>Der Name zu zwei Seiten, Nothing, wenn daraus kein brauchbares Verhaeltnis wird.</summary>
        Public Shared Function NameFrom(widthText As String, heightText As String) As String
            Dim width, height As Decimal
            If Not TryParseSide(widthText, width) OrElse Not TryParseSide(heightText, height) Then Return Nothing
            If width > height * MaxRatio OrElse height > width * MaxRatio Then Return Nothing
            Return FormatSide(width) & ":" & FormatSide(height)
        End Function

        Private Shared Function FormatSide(value As Decimal) As String
            Return value.ToString("0.####", CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Der Name in seiner einheitlichen Form, Nothing bei allem, was keiner ist.</summary>
        Public Shared Function Normalize(name As String) As String
            Dim parts = If(name, "").Split(":"c)
            If parts.Length <> 2 Then Return Nothing
            Return NameFrom(parts(0), parts(1))
        End Function

        ''' <summary>Breite zu Hoehe, 0 bei allem, was kein Verhaeltnis ist ("Original", leer).</summary>
        Public Shared Function RatioOf(name As String) As Double
            Dim normalized = Normalize(name)
            If normalized Is Nothing Then Return 0
            Dim parts = normalized.Split(":"c)
            Return CDbl(Decimal.Parse(parts(0), CultureInfo.InvariantCulture)) / CDbl(Decimal.Parse(parts(1), CultureInfo.InvariantCulture))
        End Function

        ''' <summary>Meinen beide Namen dasselbe Verhaeltnis? "32:20" ist "16:10".</summary>
        Public Shared Function AreSame(first As String, second As String) As Boolean
            Dim a = Normalize(first), b = Normalize(second)
            If a Is Nothing OrElse b Is Nothing Then Return False
            Dim p = a.Split(":"c), q = b.Split(":"c)
            Return Decimal.Parse(p(0), CultureInfo.InvariantCulture) * Decimal.Parse(q(1), CultureInfo.InvariantCulture) =
                   Decimal.Parse(p(1), CultureInfo.InvariantCulture) * Decimal.Parse(q(0), CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Der Name mit der langen Seite vorn: aus "9:16" wird "16:9".</summary>
        Public Shared Function LongSideFirst(name As String) As String
            Dim normalized = Normalize(name)
            If normalized Is Nothing OrElse RatioOf(normalized) >= 1 Then Return normalized
            Return Turned(normalized)
        End Function

        ''' <summary>Der Name mit vertauschten Seiten: aus "3:2" wird "2:3". Nothing bei allem, was kein
        ''' Verhaeltnis ist.</summary>
        Public Shared Function Turned(name As String) As String
            Dim normalized = Normalize(name)
            If normalized Is Nothing Then Return Nothing
            Dim parts = normalized.Split(":"c)
            Return parts(1) & ":" & parts(0)
        End Function

        ''' <summary>Die Verhaeltnisse fuer eine Auswahl, bei der hoch oder quer nicht im Namen steckt
        ''' (Export: folgt dem Bild, Collage: eigener Schalter): lange Seite vorn, jedes einmal, die
        ''' eigenen hinter den <paramref name="fixedOnes"/>.</summary>
        Public Shared Function WithoutOrientation(fixedOnes As IEnumerable(Of String), customOnes As IEnumerable(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            For Each entry In fixedOnes.Concat(customOnes)
                Dim name = If(LongSideFirst(entry), entry)
                If Not result.Any(Function(known) known = name OrElse AreSame(known, name)) Then result.Add(name)
            Next
            Return result
        End Function

        ''' <summary>Bringt die Liste eines Auswahlfelds auf <see cref="WithoutOrientation"/>, ohne sie zu
        ''' leeren: ein Auswahlfeld verliert beim Leeren seine Auswahl und nimmt denselben Wert danach
        ''' nicht wieder an. Vorher einen festen Eintrag waehlen, der eigene kann wegfallen.</summary>
        Public Shared Sub SyncChoices(choices As ObservableCollection(Of String), fixedOnes As IEnumerable(Of String))
            Reload()
            Dim wanted = WithoutOrientation(fixedOnes, _entries)
            For i = choices.Count - 1 To 0 Step -1
                If Not wanted.Contains(choices(i)) Then choices.RemoveAt(i)
            Next
            For i = 0 To wanted.Count - 1
                Dim position = choices.IndexOf(wanted(i))
                If position < 0 Then
                    choices.Insert(i, wanted(i))
                ElseIf position <> i Then
                    choices.Move(position, i)
                End If
            Next
        End Sub

        ''' <summary>Der groesste Ausschnitt dieses Verhaeltnisses aus der Mitte eines Bilds. Hoch oder quer
        ''' folgt dem Bild, bei einem quadratischen quer. Leer, wenn der Name kein Verhaeltnis ist.</summary>
        Public Shared Function CenteredCrop(width As Integer, height As Integer, name As String) As SkiaSharp.SKRectI
            Dim ratio = RatioOf(LongSideFirst(name))
            If ratio <= 0 OrElse width <= 0 OrElse height <= 0 Then Return SkiaSharp.SKRectI.Empty
            If height > width Then ratio = 1 / ratio
            Dim cropWidth = width, cropHeight = height
            ' Auf ganze Punkte gerundet ist es schon dieses Verhaeltnis, etwa nach dem Zuschneiden im Editor:
            ' dann bleibt das Bild ganz, statt noch einen Punkt zu verlieren.
            If width = CInt(Math.Round(height * ratio)) OrElse height = CInt(Math.Round(width / ratio)) Then
                Return SkiaSharp.SKRectI.Create(width, height)
            End If
            If width > height * ratio Then
                cropWidth = Math.Max(1, Math.Min(width, CInt(Math.Round(height * ratio))))
            Else
                cropHeight = Math.Max(1, Math.Min(height, CInt(Math.Round(width / ratio))))
            End If
            Return SkiaSharp.SKRectI.Create((width - cropWidth) \ 2, (height - cropHeight) \ 2, cropWidth, cropHeight)
        End Function

        ''' <summary>Die Aufschrift des Knopfs: mit dem Dezimalzeichen der Region, wie in den Zahlenfeldern.</summary>
        Public Shared Function DisplayName(name As String) As String
            Return If(name, "").Replace(".", CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator)
        End Function

        ' ── Die eigenen Verhaeltnisse ─────────────────────────────────────────────

        ''' Eine Liste fuer die ganze Anwendung, nur auf dem Oberflaechen-Thread angefasst. Die Knopfreihen
        ''' beider Ansichten hoeren auf sie.
        Private Shared ReadOnly _entries As New ObservableCollection(Of String)()

        Public Shared ReadOnly Property Custom As ReadOnlyObservableCollection(Of String) = New ReadOnlyObservableCollection(Of String)(_entries)

        ''' <summary>Die lesbaren Eintraege, jedes Verhaeltnis einmal und keines der festen.</summary>
        Public Shared Function ReadableEntries(stored As IEnumerable(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            For Each entry In If(stored, Array.Empty(Of String)())
                Dim name = Normalize(entry)
                If name Is Nothing OrElse FixedNames.Concat(result).Any(Function(known) AreSame(known, name)) Then Continue For
                result.Add(name)
            Next
            Return result
        End Function

        ''' <summary>Gleicht die Liste mit den Einstellungen ab.</summary>
        Public Shared Sub Reload()
            Dim wanted = ReadableEntries(AppSettingsService.Load().CustomCropAspects)
            If wanted.SequenceEqual(_entries) Then Return
            _entries.Clear()
            For Each name In wanted
                _entries.Add(name)
            Next
        End Sub

        ''' <summary>Nimmt ein Verhaeltnis auf und merkt es. Gibt es dasselbe schon, fest oder eigen, entsteht
        ''' kein zweiter Knopf.</summary>
        ''' <returns>Der Name des Knopfs, der dafuer steht; Nothing, wenn es kein Verhaeltnis ist.</returns>
        Public Shared Function Add(name As String) As String
            Dim normalized = Normalize(name)
            If normalized Is Nothing Then Return Nothing
            Reload()
            Dim existing = FixedNames.Concat(_entries).FirstOrDefault(Function(known) AreSame(known, normalized))
            If existing IsNot Nothing Then Return existing
            AppSettingsService.Update(Sub(s)
                                          If s.CustomCropAspects Is Nothing Then s.CustomCropAspects = New List(Of String)()
                                          s.CustomCropAspects.Add(normalized)
                                      End Sub)
            _entries.Add(normalized)
            Return normalized
        End Function

        ''' <summary>Nimmt ein eigenes Verhaeltnis weg. Unlesbare Eintraege der Einstellungen bleiben.</summary>
        Public Shared Sub Remove(name As String)
            If Normalize(name) Is Nothing Then Return
            AppSettingsService.Update(Sub(s) s.CustomCropAspects?.RemoveAll(Function(entry) AreSame(entry, name)))
            For i = _entries.Count - 1 To 0 Step -1
                If AreSame(_entries(i), name) Then _entries.RemoveAt(i)
            Next
        End Sub

        ''' <summary>Steht fuer diesen Namen ein Knopf in der Reihe?</summary>
        Public Shared Function IsKnown(name As String) As Boolean
            Return FixedNames.Contains(name) OrElse _entries.Contains(name)
        End Function

    End Class

End Namespace
