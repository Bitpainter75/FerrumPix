Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>
    ''' Der Kameraname einer eigenen linearen DNG im Feld UniqueCameraModel. Andere Programme suchen damit
    ''' ihr Farbprofil der Kamera; gross und klein zaehlt dabei nicht, sonst muss der Name genau stimmen.
    ''' Ohne Treffer nehmen sie die Matrix der Datei, und die Farben weichen von denen der Quelle ab.
    '''
    ''' GENOMMEN WIRD der Name, unter dem LibRaw die Kamera fuehrt (LinearDngImage.CameraName). Er stimmt
    ''' fast immer; die uebrigen stehen in <see cref="Exceptions"/>, abgeglichen mit den Kameranamen in
    ''' den Farbprofilen. Marke und Modell aus den Aufnahmedaten taugen dafuer schlechter: manche Kamera
    ''' nennt die Marke dort zweimal, den Firmennamen oder ein Kuerzel ("EOS R6m2").
    '''
    ''' DER EIGENE LESER fragt das Feld nicht: Grundbelichtung und Farbtabellen haengen am Herkunftsfeld
    ''' (LinearDngWriterService.CameraNameOf).
    ''' </summary>
    Friend NotInheritable Class DngCameraModelName

        Private Sub New()
        End Sub

        ''' <summary>Der Name ohne jede Angabe zur Kamera.</summary>
        Friend Const Unknown As String = "FerrumPix"

        ''' <summary>"Marke|Modell" nach LibRaw und der Name, unter dem die Farbprofile die Kamera fuehren.</summary>
        Friend Shared ReadOnly Exceptions As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {
            {"Canon|PowerShot S100V", "Canon PowerShot S100"},
            {"Fujifilm|E550", "Fujifilm FinePix E550"},
            {"Fujifilm|E900", "Fujifilm FinePix E900"},
            {"Fujifilm|F550EXR", "Fujifilm FinePix F550EXR"},
            {"Fujifilm|F600EXR", "Fujifilm FinePix F600EXR"},
            {"Fujifilm|F700", "Fujifilm FinePix F700"},
            {"Fujifilm|F710", "Fujifilm FinePix F710"},
            {"Fujifilm|F770EXR", "Fujifilm FinePix F770EXR"},
            {"Fujifilm|F800EXR", "Fujifilm FinePix F800EXR"},
            {"Fujifilm|F810", "Fujifilm FinePix F810"},
            {"Fujifilm|F900EXR", "Fujifilm FinePix F900EXR"},
            {"Fujifilm|HS10", "Fujifilm FinePix HS10 HS11"},
            {"Fujifilm|HS20EXR", "Fujifilm FinePix HS20EXR"},
            {"Fujifilm|HS30EXR", "Fujifilm FinePix HS30EXR"},
            {"Fujifilm|HS50EXR", "Fujifilm FinePix HS50EXR"},
            {"Fujifilm|S1", "Fujifilm FinePix S1"},
            {"Fujifilm|S100FS", "Fujifilm FinePix S100FS"},
            {"Fujifilm|S200EXR", "Fujifilm FinePix S200EXR"},
            {"Fujifilm|S20Pro", "Fujifilm FinePix S20Pro"},
            {"Fujifilm|S2Pro", "Fujifilm FinePix S2Pro"},
            {"Fujifilm|S3Pro", "Fujifilm FinePix S3Pro"},
            {"Fujifilm|S5000", "Fujifilm FinePix S5000"},
            {"Fujifilm|S5100", "Fujifilm FinePix S5100"},
            {"Fujifilm|S5200", "Fujifilm FinePix S5200"},
            {"Fujifilm|S5Pro", "Fujifilm FinePix S5Pro"},
            {"Fujifilm|S6000fd", "Fujifilm FinePix S6000fd"},
            {"Fujifilm|S7000", "Fujifilm FinePix S7000"},
            {"Fujifilm|S9000", "Fujifilm FinePix S9000"},
            {"Fujifilm|S9100", "Fujifilm FinePix S9100"},
            {"Fujifilm|SL1000", "Fujifilm FinePix SL1000"},
            {"Fujifilm|X10", "Fujifilm FinePix X10"},
            {"Fujifilm|X100", "Fujifilm FinePix X100"},
            {"Hasselblad|50-15-Coated5-II", "Hasselblad 50-15-Coated5"},
            {"Minolta|DG-5D", "Konica Minolta Maxxum 5D"},
            {"Minolta|DG-7D", "Konica Minolta Maxxum 7D"},
            {"Minolta|DiMAGE A2", "Konica Minolta DiMAGE A2"},
            {"Minolta|DiMAGE A200", "Konica Minolta DiMAGE A200"},
            {"Nikon|Z 6_2", "Nikon Z 6 2"},
            {"Nikon|Z 7_2", "Nikon Z 7 2"},
            {"Nikon|Z5_2", "Nikon Z 5 2"},
            {"Nikon|Z5_2C", "Nikon Z 5 2C"},
            {"Nikon|Z50_2", "Nikon Z 50 2"},
            {"Nikon|Z6_3", "Nikon Z 6 3"},
            {"Olympus|E-600", "Olympus E-620"},
            {"Olympus|E-M10MarkIIIS", "Olympus E-M10 Mark III"},
            {"Olympus|OM-1", "OM Digital Solutions OM-1"},
            {"Olympus|OM-1 Mark II", "OM Digital Solutions OM-1 Mark II"},
            {"Olympus|OM-3", "OM Digital Solutions OM-3"},
            {"Olympus|OM-3 Astro", "OM Digital Solutions OM-3 Astro"},
            {"Olympus|OM-5", "OM Digital Solutions OM-5"},
            {"Olympus|OM-5 Mark II", "OM Digital Solutions OM-5 Mark II"},
            {"Olympus|TG-7", "OM Digital Solutions TG-7"},
            {"Samsung|NX300M", "Samsung NX300"},
            {"Sony|SLT-A55", "Sony SLT-A55V"},
            {"Sony|SLT-A99", "Sony SLT-A99V"},
            {"Sony|ZV-1", "Sony DCZV1B"}}

        ''' <summary>Der Name fuer eine Kamera nach <paramref name="cameraName"/> ("Marke|Modell"); ohne ihn aus
        ''' <paramref name="make"/> und <paramref name="model"/> der Aufnahmedaten, die Marke nur einmal.</summary>
        Friend Shared Function [For](cameraName As String, make As String, model As String) As String
            Dim parts = If(cameraName, "").Split("|"c)
            If parts.Length = 2 AndAlso parts(1).Trim().Length > 0 Then
                Dim brand = parts(0).Trim()
                Dim name = parts(1).Trim()
                If brand.Equals("Hasselblad", StringComparison.OrdinalIgnoreCase) Then name = WithoutFileKind(name)
                Dim known As String = Nothing
                If Exceptions.TryGetValue(brand & "|" & name, known) Then Return known
                Return (brand & " " & name).Trim()
            End If
            Dim maker = If(make, "").Trim()
            Dim body = If(model, "").Trim()
            Dim combined = If(StartsWithBrand(body, maker), body, (maker & " " & body).Trim())
            Return If(combined.Length = 0, Unknown, combined)
        End Function

        ''' <summary>Hasselblad-Modelle heissen bei LibRaw nach Sensor und Art der Datei; die Profile kennen
        ''' nur den Sensor.</summary>
        Private Shared Function WithoutFileKind(name As String) As String
            For Each kind In {"-3FR", "-FFF"}
                If name.EndsWith(kind, StringComparison.OrdinalIgnoreCase) Then Return name.Substring(0, name.Length - kind.Length)
            Next
            Return name
        End Function

        ''' <summary>Beginnt das Modell schon mit der Marke? Gefragt wird ihr erstes Wort: die Marke steht
        ''' oft als Firmenname in der Datei ("NIKON CORPORATION", Modell "NIKON D70").</summary>
        Private Shared Function StartsWithBrand(model As String, make As String) As Boolean
            Dim brand = make.Split(" "c)(0)
            Return brand.Length > 0 AndAlso model.StartsWith(brand & " ", StringComparison.OrdinalIgnoreCase)
        End Function

    End Class

End Namespace
