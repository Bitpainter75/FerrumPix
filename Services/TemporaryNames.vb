Imports System
Imports System.IO
Imports System.Text.RegularExpressions

Namespace Services

    ''' <summary>Der Anfang des Namens jeder Zwischendatei, die neben ihrem Ziel entsteht und danach
    ''' zu ihm umbenannt wird.
    '''
    ''' Ueberall ein Punkt, damit Dateimanager und Freigaben die halbe Datei nicht zeigen. NICHT
    ''' unter macOS: iCloud Drive setzt einer Datei mit Punkt am Anfang kurz nach dem Entstehen das
    ''' Merkmal "versteckt", und das bleibt beim Umbenennen an ihr haengen. Das fertige Bild waere
    ''' im Finder unsichtbar. Dort beginnt der Name deshalb mit "ferrumpix-", und unsere eigenen
    ''' Listen erkennen die Zwischendatei an <see cref="IsOwn"/>.
    '''
    ''' Ein Wort davor und nicht nur der Punkt weg: "foto.jpg.a1b2c3d4.tmp" faende jede Suche nach
    ''' den Begleitern von "foto.*".</summary>
    Public NotInheritable Class TemporaryNames

        Private Const PlainPrefix As String = "ferrumpix-"

        ''' Was hinter dem Namen des Ziels steht, je Schreibweg. Bewusst genau: eine Datei des
        ''' Nutzers, die nur mit "ferrumpix-" beginnt, bleibt ueberall sichtbar.
        Private Shared ReadOnly OwnEnding As New Regex(
            "\.(?:[0-9a-f]{8}\.tmp" &
            "|ferrumpix-(?:part-[0-9]+-|new-|old-)[0-9a-f]{8}(?:\..+)?" &
            "|[0-9]+\.[0-9a-f]{8}\.ferrumpix-import" &
            "|[0-9a-f]{12}\.part" &
            "|zip\.part" &
            "|ferrumpix-(?:crop-|rotate-)?[0-9a-f]{32}(?:\.[^.]+)?" &
            "|fpconvert-[0-9a-f]{8}\.dng)$",
            RegexOptions.CultureInvariant Or RegexOptions.Compiled)

        Private Sub New()
        End Sub

        ''' <summary>Ohne Punkt vorn? Von selbst nur unter macOS; der Pruefstand stellt es um.</summary>
        Public Shared Property WithoutDot As Boolean = OperatingSystem.IsMacOS()

        ''' <summary>Der Anfang jedes Zwischennamens auf diesem System.</summary>
        Public Shared ReadOnly Property Prefix As String
            Get
                Return If(WithoutDot, PlainPrefix, ".")
            End Get
        End Property

        ''' <summary>Der Anfang des Zwischennamens fuer <paramref name="fileName"/>; der Aufrufer
        ''' haengt sein Kennzeichen an.</summary>
        Public Shared Function StartFor(fileName As String) As String
            Return Prefix & Stem(fileName)
        End Function

        ''' <summary>Der Dateiname, wie er hinter den Anfang passt: ohne Punkte vorn (schon
        ''' versteckt, eine Nachbardatei der zweiten Stufe) und ohne Unterstriche vorn. Aus
        ''' "_DSC1234.NEF" wuerde sonst "._DSC1234.NEF...", und "._" ist auf Netzfreigaben den
        ''' Begleitdateien von macOS vorbehalten: manche Freigabe lehnt solche Namen ab oder blendet
        ''' sie aus. Eine Zwischendatei der zweiten Stufe traegt den Anfang nur einmal.</summary>
        Friend Shared Function Stem(fileName As String) As String
            If IsOwn(fileName) Then fileName = fileName.Substring(PlainPrefix.Length)
            Return fileName.TrimStart("."c, "_"c)
        End Function

        ''' <summary>Ist das eine unserer Zwischendateien ohne Punkt? Fuer die Listen, die halbe
        ''' Dateien nicht zeigen sollen. Auf den anderen Systemen immer False, dort haelt sie der
        ''' Punkt heraus.</summary>
        Public Shared Function IsOwn(filePath As String) As Boolean
            If Not WithoutDot OrElse String.IsNullOrEmpty(filePath) Then Return False
            Dim name = Path.GetFileName(filePath)
            Return name.StartsWith(PlainPrefix, StringComparison.Ordinal) AndAlso OwnEnding.IsMatch(name, PlainPrefix.Length)
        End Function

    End Class

End Namespace
