Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Security.Cryptography
Imports System.Text

Namespace Services

    ''' <summary>Ein Kameraprofil, wie es in einer DCP-Datei oder im ersten Verzeichnis einer DNG
    ''' steht. Matrizen zeilenweise 3x3, Tabellen als Folge von je drei Werten (Farbtonverschiebung
    ''' in Grad, Faktor der Saettigung, Faktor des Werts) in der Reihenfolge, die die Zeugen nennen:
    ''' Wert aussen, Farbton in der Mitte, Saettigung innen.
    '''
    ''' Nach dem Lesen nie mehr veraendert; der Decode und die Liste lesen ohne Schloss.</summary>
    Public NotInheritable Class DcpProfile
        Public Property ProfileName As String = ""
        Public Property UniqueCameraModel As String = ""
        Public Property Illuminant1 As Integer
        Public Property Illuminant2 As Integer
        Public Property ColorMatrix1 As Double()
        Public Property ColorMatrix2 As Double()
        Public Property ForwardMatrix1 As Double()
        Public Property ForwardMatrix2 As Double()
        ''' <summary>Teilungen der HueSatMap: Farbton, Saettigung, Wert. Nothing ohne Tabelle.</summary>
        Public Property HueSatMapDims As Integer()
        Public Property HueSatMapData1 As Single()
        Public Property HueSatMapData2 As Single()
        ''' <summary>0 linear, 1 sRGB-Gamma; gilt nur der Wertachse.</summary>
        Public Property HueSatMapEncoding As Integer
        Public Property LookTableDims As Integer()
        Public Property LookTableData As Single()
        Public Property LookTableEncoding As Integer
        ''' <summary>Punkte der Profiltonkurve als Folge von x, y, beide 0 bis 1. Nothing ohne Kurve.</summary>
        Public Property ToneCurve As Single()
        Public Property BaselineExposureOffset As Double
        ''' <summary>ProfileEmbedPolicy, -1 wenn nicht angegeben.</summary>
        Public Property EmbedPolicy As Integer = -1
        Public Property Copyright As String = ""
        Public Property CalibrationSignature As String = ""
        ''' <summary>Nur der Kopf gelesen (Name, Kamera, Lichtarten, welche Tabellen da sind), die
        ''' Matrizen und Tabellen fehlen. Fuer die Liste.</summary>
        Public Property HeaderOnly As Boolean
        Public Property HasHueSatMap As Boolean
        Public Property HasLookTable As Boolean
        Public Property HasToneCurve As Boolean
        ''' <summary>Was beim Lesen allein wegfiel (Feld und Grund); das Profil ist trotzdem brauchbar.</summary>
        Public Property Dropped As New List(Of String)()
        ''' <summary>Fingerabdruck ueber die rechnenden Daten (DcpProfileReader.ContentDigest).
        ''' Leer, wenn nur der Kopf gelesen wurde.</summary>
        Public Property Digest As String = ""
    End Class

    ''' <summary>Ein Profil, das sich nicht lesen laesst, mit Datei und Feld im Text.</summary>
    Public NotInheritable Class DcpProfileException
        Inherits Exception

        Public ReadOnly Property Field As String

        Public Sub New(message As String, Optional field As String = "")
            MyBase.New(message)
            Me.Field = If(field, "")
        End Sub
    End Class

    ''' <summary>DER LESER FUER KAMERAPROFILE (DCP).
    '''
    ''' HERKUNFT DER REGELN: Feldnummern und -namen wie in der Feldtabelle von exiftool; Aufbau der
    ''' Datei, Reihenfolge der Tabellen und die Bedeutung der Felder so, wie die gelesenen Zeugen sie
    ''' beschreiben (Plan DCP_PROFILE.md). Der Text der DNG-Spezifikation lag beim Bau nicht vor; was
    ''' darauf beruht, ist nicht an ihm belegt, sondern an eingebetteten Profilen echter DNGs geprueft
    ''' (Pruefstand, Kameraprofil-Pruefungen).
    '''
    ''' Eine DCP-Datei ist aufgebaut wie ein TIFF, traegt aber statt der Kennung 42 die Kennung
    ''' 0x4352 und genau ein flaches Verzeichnis mit den Profilfeldern einer DNG. Derselbe Leser liest
    ''' dieselben Felder aus dem ersten Verzeichnis einer DNG (<see cref="ReadDngIfd0"/>).
    '''
    ''' GEPRUEFT WIRD JEDER WERT: jeder Versatz gegen die Dateilaenge, jede Achse einer Tabelle auf 1
    ''' bis 1024 Knoten, jeder Zahlenwert auf endlich und hoechstens 1e6 im Betrag (ein Wert von 1e30
    ''' machte Bildpunkte zu NaN). Eine Matrix, die sich nicht umkehren laesst, eine Lichtart, die
    ''' nicht bekannt ist, oder eine Tabelle mit ungueltigem Wert faellt allein weg (steht in
    ''' <see cref="DcpProfile.Dropped"/>); ohne brauchbare ColorMatrix ist das Profil unbrauchbar.
    '''
    ''' FELDER DER FASSUNG 1.6 UND NEUER (dritte Lichtart, IlluminantData, RGBTables,
    ''' ProfileGainTableMap) werden noch nicht gerechnet. Ein Profil mit einem davon wird mit dem
    ''' Namen des Felds abgelehnt, statt es still ohne das Feld anders zu entwickeln.</summary>
    Public NotInheritable Class DcpProfileReader

        Private Sub New()
        End Sub

        Friend Const DcpMagic As Integer = &H4352
        Friend Const TiffMagic As Integer = 42
        ''' <summary>Groesster Betrag eines Zahlenwerts; alles darueber gilt als kaputt.</summary>
        Friend Const MaxMagnitude As Double = 1000000.0
        ''' <summary>Hoechstens so viele Knoten je Achse einer Tabelle.</summary>
        Friend Const MaxDivisions As Integer = 1024
        ''' <summary>Eine DCP-Datei ist selten groesser als ein Megabyte; alles ueber 64 MB ist keine.</summary>
        Friend Const MaxFileBytes As Long = 64L * 1024L * 1024L
        Private Const MaxEntries As Integer = 4096
        ''' <summary>Hoechstens so viele Werte je Feld; die groesste uebliche Tabelle hat einige
        ''' zehntausend. Begrenzt den Speicher, den eine kaputte Datei anfordern kann.</summary>
        Private Const MaxValuesPerField As Long = 8000000L

        Friend Const TagUniqueCameraModel As Integer = 50708
        Friend Const TagColorMatrix1 As Integer = 50721
        Friend Const TagColorMatrix2 As Integer = 50722
        Friend Const TagCalibrationIlluminant1 As Integer = 50778
        Friend Const TagCalibrationIlluminant2 As Integer = 50779
        Friend Const TagProfileCalibrationSignature As Integer = 50932
        Friend Const TagProfileName As Integer = 50936
        Friend Const TagProfileHueSatMapDims As Integer = 50937
        Friend Const TagProfileHueSatMapData1 As Integer = 50938
        Friend Const TagProfileHueSatMapData2 As Integer = 50939
        Friend Const TagProfileToneCurve As Integer = 50940
        Friend Const TagProfileEmbedPolicy As Integer = 50941
        Friend Const TagProfileCopyright As Integer = 50942
        Friend Const TagForwardMatrix1 As Integer = 50964
        Friend Const TagForwardMatrix2 As Integer = 50965
        Friend Const TagProfileLookTableDims As Integer = 50981
        Friend Const TagProfileLookTableData As Integer = 50982
        Friend Const TagProfileHueSatMapEncoding As Integer = 51107
        Friend Const TagProfileLookTableEncoding As Integer = 51108
        Friend Const TagBaselineExposureOffset As Integer = 51109

        ''' <summary>Felder, die ein Profil vorerst unbrauchbar machen, mit ihrem Namen.</summary>
        Friend Shared ReadOnly RejectedTags As New Dictionary(Of Integer, String) From {
            {52525, "ProfileGainTableMap"},
            {52529, "CalibrationIlluminant3"},
            {52531, "ColorMatrix3"},
            {52532, "ForwardMatrix3"},
            {52533, "IlluminantData1"},
            {52534, "IlluminantData2"},
            {52535, "IlluminantData3"},
            {52537, "ProfileHueSatMapData3"},
            {52543, "RGBTables"},
            {52544, "ProfileGainTableMap2"}}

        ''' <summary>Ein Eintrag des Verzeichnisses.</summary>
        Private Structure Entry
            Public Tag As Integer
            Public Type As Integer
            Public Count As Long
            ''' Lage der Werte in der Datei.
            Public Offset As Long
            Public Bytes As Long
        End Structure

        ''' <summary>Liest eine DCP-Datei ganz, samt Fingerabdruck. Wirft DcpProfileException.</summary>
        Public Shared Function ReadFile(path As String) As DcpProfile
            Dim bytes As Byte()
            Try
                Dim info As New FileInfo(path)
                If Not info.Exists Then Throw New DcpProfileException($"{IO.Path.GetFileName(path)}: Datei fehlt")
                If info.Length > MaxFileBytes Then Throw New DcpProfileException($"{IO.Path.GetFileName(path)}: zu gross fuer ein Profil")
                bytes = File.ReadAllBytes(path)
            Catch ex As DcpProfileException
                Throw
            Catch ex As Exception
                Throw New DcpProfileException($"{IO.Path.GetFileName(path)}: nicht lesbar ({ex.Message})")
            End Try
            Return ReadBytes(bytes, IO.Path.GetFileName(path), headerOnly:=False)
        End Function

        ''' <summary>Liest nur den Kopf einer DCP-Datei (Name, Kamera, Lichtarten, vorhandene
        ''' Tabellen), ohne die Tabellen zu laden. Wirft DcpProfileException.</summary>
        Public Shared Function ReadHeader(path As String) As DcpProfile
            Try
                Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess)
                    If stream.Length > MaxFileBytes Then Throw New DcpProfileException($"{IO.Path.GetFileName(path)}: zu gross fuer ein Profil")
                    Return ReadStream(stream, IO.Path.GetFileName(path), headerOnly:=True, expectDng:=False)
                End Using
            Catch ex As DcpProfileException
                Throw
            Catch ex As Exception
                Throw New DcpProfileException($"{IO.Path.GetFileName(path)}: nicht lesbar ({ex.Message})")
            End Try
        End Function

        ''' <summary>Liest ein Profil aus Bytes. <paramref name="name"/> steht in Fehlermeldungen.</summary>
        Public Shared Function ReadBytes(bytes As Byte(), name As String, Optional headerOnly As Boolean = False) As DcpProfile
            If bytes Is Nothing Then Throw New DcpProfileException($"{name}: leer")
            Using stream As New MemoryStream(bytes, writable:=False)
                Return ReadStream(stream, name, headerOnly, expectDng:=False)
            End Using
        End Function

        ''' <summary>Das Profil aus dem ersten Verzeichnis einer DNG (dieselben Felder), oder
        ''' Nothing, wenn die Datei keines traegt (keine ColorMatrix). Wirft DcpProfileException, wenn
        ''' die Datei kein TIFF ist oder ein Feld abgelehnt wird.</summary>
        Public Shared Function ReadDngIfd0(path As String) As DcpProfile
            Try
                Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess)
                    Return ReadStream(stream, IO.Path.GetFileName(path), headerOnly:=False, expectDng:=True)
                End Using
            Catch ex As DcpProfileException
                Throw
            Catch ex As Exception
                Throw New DcpProfileException($"{IO.Path.GetFileName(path)}: nicht lesbar ({ex.Message})")
            End Try
        End Function

        ''' <summary>Der Fingerabdruck eines ganz gelesenen Profils: SHA-256, klein in Hex, NUR ueber
        ''' die Daten, die rechnen (Lichtarten, Matrizen, Tabellen samt Teilung und Kodierung,
        ''' Tonkurve, BaselineExposureOffset), in fester Folge. Name, Kamera, Urheber und Lage der
        ''' Felder in der Datei zaehlen nicht: ein bloss umbenanntes oder neu geschriebenes Profil
        ''' bleibt dasselbe, ein Profil mit anderen Zahlen ist ein anderes.</summary>
        Friend Shared Function ContentDigest(profile As DcpProfile) As String
            Using buffer As New MemoryStream()
                Using w As New BinaryWriter(buffer, Encoding.UTF8, leaveOpen:=True)
                    w.Write("dcp-content-1")
                    w.Write(profile.Illuminant1)
                    w.Write(profile.Illuminant2)
                    For Each m In {profile.ColorMatrix1, profile.ColorMatrix2, profile.ForwardMatrix1, profile.ForwardMatrix2}
                        WriteDoubles(w, m)
                    Next
                    WriteInts(w, profile.HueSatMapDims)
                    w.Write(profile.HueSatMapEncoding)
                    WriteSingles(w, profile.HueSatMapData1)
                    WriteSingles(w, profile.HueSatMapData2)
                    WriteInts(w, profile.LookTableDims)
                    w.Write(profile.LookTableEncoding)
                    WriteSingles(w, profile.LookTableData)
                    WriteSingles(w, profile.ToneCurve)
                    w.Write(profile.BaselineExposureOffset)
                End Using
                Return Convert.ToHexString(SHA256.HashData(buffer.ToArray())).ToLowerInvariant()
            End Using
        End Function

        Private Shared Sub WriteDoubles(w As BinaryWriter, values As Double())
            If values Is Nothing Then
                w.Write(-1)
                Return
            End If
            w.Write(values.Length)
            For Each v In values
                w.Write(v)
            Next
        End Sub

        Private Shared Sub WriteSingles(w As BinaryWriter, values As Single())
            If values Is Nothing Then
                w.Write(-1)
                Return
            End If
            w.Write(values.Length)
            For Each v In values
                w.Write(v)
            Next
        End Sub

        Private Shared Sub WriteInts(w As BinaryWriter, values As Integer())
            If values Is Nothing Then
                w.Write(-1)
                Return
            End If
            w.Write(values.Length)
            For Each v In values
                w.Write(v)
            Next
        End Sub

        Private Shared Function ReadStream(stream As Stream, name As String, headerOnly As Boolean, expectDng As Boolean) As DcpProfile
            Dim length = stream.Length
            If length < 8 Then Throw New DcpProfileException($"{name}: keine Profildatei (zu kurz)")
            Dim head = ReadAt(stream, 0, 8, name, "Kopf")
            Dim little As Boolean
            If head(0) = &H49 AndAlso head(1) = &H49 Then
                little = True
            ElseIf head(0) = &H4D AndAlso head(1) = &H4D Then
                little = False
            Else
                Throw New DcpProfileException($"{name}: keine Profildatei (Byte-Reihenfolge unbekannt)")
            End If
            Dim magic = ReadUInt16(head, 2, little)
            If expectDng Then
                If magic <> TiffMagic Then Throw New DcpProfileException($"{name}: kein TIFF (Kennung {magic})")
            ElseIf magic = TiffMagic Then
                Throw New DcpProfileException($"{name}: keine DCP-Datei (Kennung 42, ein TIFF oder eine DNG)")
            ElseIf magic <> DcpMagic Then
                Throw New DcpProfileException($"{name}: keine DCP-Datei (Kennung {magic})")
            End If
            Dim ifdOffset = ReadUInt32(head, 4, little)
            If ifdOffset < 8 OrElse ifdOffset + 2 > length Then Throw New DcpProfileException($"{name}: Verzeichnis hinter dem Dateiende", "IFD")
            Dim countBytes = ReadAt(stream, ifdOffset, 2, name, "IFD")
            Dim count = ReadUInt16(countBytes, 0, little)
            If count = 0 OrElse count > MaxEntries Then Throw New DcpProfileException($"{name}: Verzeichnis mit {count} Eintraegen", "IFD")
            If ifdOffset + 2 + CLng(count) * 12L > length Then Throw New DcpProfileException($"{name}: Verzeichnis hinter dem Dateiende", "IFD")
            Dim raw = ReadAt(stream, ifdOffset + 2, count * 12, name, "IFD")

            Dim entries As New Dictionary(Of Integer, Entry)()
            For i = 0 To count - 1
                Dim p = i * 12
                Dim e As New Entry With {
                    .Tag = ReadUInt16(raw, p, little),
                    .Type = ReadUInt16(raw, p + 2, little),
                    .Count = ReadUInt32(raw, p + 4, little)}
                Dim size = TypeSize(e.Type)
                If size = 0 Then Continue For
                e.Bytes = e.Count * size
                If e.Bytes <= 4 Then
                    e.Offset = ifdOffset + 2 + p + 8
                Else
                    e.Offset = ReadUInt32(raw, p + 8, little)
                End If
                ' Gegen die Dateilaenge, bevor irgendetwas gelesen wird. Ein Feld, das hinter dem
                ' Ende liegt, ist kaputt; brauchte das Profil es, faellt es unten auf.
                If e.Offset < 0 OrElse e.Bytes < 0 OrElse e.Offset + e.Bytes > length Then
                    If RejectedTags.ContainsKey(e.Tag) OrElse IsProfileTag(e.Tag) Then
                        Throw New DcpProfileException($"{name}: Feld {TagName(e.Tag)} liegt hinter dem Dateiende", TagName(e.Tag))
                    End If
                    Continue For
                End If
                entries(e.Tag) = e
            Next

            For Each pair In RejectedTags
                If entries.ContainsKey(pair.Key) Then
                    Throw New DcpProfileException($"{name}: Feld {pair.Value} wird noch nicht unterstuetzt", pair.Value)
                End If
            Next

            Dim profile As New DcpProfile With {.HeaderOnly = headerOnly}
            profile.ProfileName = ReadText(stream, entries, TagProfileName, little, name)
            profile.UniqueCameraModel = ReadText(stream, entries, TagUniqueCameraModel, little, name)
            profile.Illuminant1 = ReadInteger(stream, entries, TagCalibrationIlluminant1, little, name, 0)
            profile.Illuminant2 = ReadInteger(stream, entries, TagCalibrationIlluminant2, little, name, 0)
            profile.EmbedPolicy = ReadInteger(stream, entries, TagProfileEmbedPolicy, little, name, -1)
            profile.HasHueSatMap = entries.ContainsKey(TagProfileHueSatMapData1) AndAlso entries.ContainsKey(TagProfileHueSatMapDims)
            profile.HasLookTable = entries.ContainsKey(TagProfileLookTableData) AndAlso entries.ContainsKey(TagProfileLookTableDims)
            profile.HasToneCurve = entries.ContainsKey(TagProfileToneCurve)
            If Not entries.ContainsKey(TagColorMatrix1) AndAlso Not entries.ContainsKey(TagColorMatrix2) Then
                If expectDng Then Return Nothing
                Throw New DcpProfileException($"{name}: Feld ColorMatrix1 fehlt", "ColorMatrix1")
            End If
            For Each tag In {TagColorMatrix1, TagColorMatrix2}
                Dim cm As Entry
                If entries.TryGetValue(tag, cm) AndAlso cm.Count = 12 Then
                    Throw New DcpProfileException($"{name}: Feld {TagName(tag)} fuer einen Vierfarbsensor (4x3) wird nicht unterstuetzt", TagName(tag))
                End If
            Next
            If headerOnly Then Return profile

            profile.Copyright = ReadText(stream, entries, TagProfileCopyright, little, name)
            profile.CalibrationSignature = ReadText(stream, entries, TagProfileCalibrationSignature, little, name)
            Dim offset = ReadNumbers(stream, entries, TagBaselineExposureOffset, little, name)
            If offset IsNot Nothing AndAlso offset.Length >= 1 Then
                If IsValidNumber(offset(0)) AndAlso Math.Abs(offset(0)) <= 10.0 Then
                    profile.BaselineExposureOffset = offset(0)
                Else
                    profile.Dropped.Add("BaselineExposureOffset: ungueltiger Wert")
                End If
            End If

            ' Die Matrizen: eine ungueltige faellt allein weg.
            Dim cm1 = ReadMatrix(stream, entries, TagColorMatrix1, little, name, profile, "ColorMatrix1", needsInverse:=True)
            Dim cm2 = ReadMatrix(stream, entries, TagColorMatrix2, little, name, profile, "ColorMatrix2", needsInverse:=True)
            Dim fm1 = ReadMatrix(stream, entries, TagForwardMatrix1, little, name, profile, "ForwardMatrix1", needsInverse:=True)
            Dim fm2 = ReadMatrix(stream, entries, TagForwardMatrix2, little, name, profile, "ForwardMatrix2", needsInverse:=True)
            Dim hsmDims = ReadDims(stream, entries, TagProfileHueSatMapDims, little, name, profile, "ProfileHueSatMapDims")
            Dim hsm1 = ReadTable(stream, entries, TagProfileHueSatMapData1, hsmDims, little, name, profile, "ProfileHueSatMapData1")
            Dim hsm2 = ReadTable(stream, entries, TagProfileHueSatMapData2, hsmDims, little, name, profile, "ProfileHueSatMapData2")

            ' Eine Lichtart, die nicht bekannt ist, nimmt ihre Matrizen und Tabelle mit, sobald es
            ' zwei gibt; mit nur einer Matrix gilt diese fuer jedes Licht, die Lichtart zaehlt nicht.
            If cm1 IsNot Nothing AndAlso cm2 IsNot Nothing Then
                Dim t1 = CameraIlluminantMatrixTable.IlluminantTemperature(profile.Illuminant1)
                Dim t2 = CameraIlluminantMatrixTable.IlluminantTemperature(profile.Illuminant2)
                If Double.IsNaN(t2) OrElse t1 = t2 Then
                    profile.Dropped.Add($"ColorMatrix2: Lichtart {profile.Illuminant2} unbekannt oder gleich der ersten")
                    cm2 = Nothing : fm2 = Nothing : hsm2 = Nothing
                ElseIf Double.IsNaN(t1) Then
                    profile.Dropped.Add($"ColorMatrix1: Lichtart {profile.Illuminant1} unbekannt")
                    cm1 = cm2 : fm1 = fm2 : hsm1 = hsm2
                    profile.Illuminant1 = profile.Illuminant2
                    cm2 = Nothing : fm2 = Nothing : hsm2 = Nothing
                End If
            ElseIf cm1 Is Nothing AndAlso cm2 IsNot Nothing Then
                cm1 = cm2 : fm1 = fm2 : hsm1 = hsm2
                profile.Illuminant1 = profile.Illuminant2
                cm2 = Nothing : fm2 = Nothing : hsm2 = Nothing
            End If
            If cm1 Is Nothing Then Throw New DcpProfileException($"{name}: keine brauchbare ColorMatrix", "ColorMatrix1")
            ' ForwardMatrix gilt nur paarweise wie die ColorMatrix: fehlt eine, die die andere
            ' Lichtart braucht, rechnet das Profil ohne beide.
            If (cm2 IsNot Nothing AndAlso (fm1 Is Nothing) <> (fm2 Is Nothing)) OrElse (cm2 Is Nothing AndAlso fm1 Is Nothing) Then
                If fm1 IsNot Nothing OrElse fm2 IsNot Nothing Then profile.Dropped.Add("ForwardMatrix: nur fuer eine Lichtart, beide weggelassen")
                fm1 = Nothing : fm2 = Nothing
            End If
            If cm2 Is Nothing Then
                fm2 = Nothing
                hsm2 = Nothing
            End If
            If hsm1 Is Nothing Then hsm2 = Nothing
            profile.ColorMatrix1 = cm1 : profile.ColorMatrix2 = cm2
            If cm2 Is Nothing Then profile.Illuminant2 = 0
            profile.ForwardMatrix1 = fm1 : profile.ForwardMatrix2 = fm2
            If hsm1 IsNot Nothing Then
                profile.HueSatMapDims = hsmDims
                profile.HueSatMapData1 = hsm1
                profile.HueSatMapData2 = hsm2
                profile.HueSatMapEncoding = ReadEncoding(stream, entries, TagProfileHueSatMapEncoding, little, name, profile, "ProfileHueSatMapEncoding")
            End If
            profile.HasHueSatMap = hsm1 IsNot Nothing

            Dim lookDims = ReadDims(stream, entries, TagProfileLookTableDims, little, name, profile, "ProfileLookTableDims")
            Dim look = ReadTable(stream, entries, TagProfileLookTableData, lookDims, little, name, profile, "ProfileLookTableData")
            If look IsNot Nothing Then
                profile.LookTableDims = lookDims
                profile.LookTableData = look
                profile.LookTableEncoding = ReadEncoding(stream, entries, TagProfileLookTableEncoding, little, name, profile, "ProfileLookTableEncoding")
            End If
            profile.HasLookTable = look IsNot Nothing

            profile.ToneCurve = ReadToneCurve(stream, entries, little, name, profile)
            profile.HasToneCurve = profile.ToneCurve IsNot Nothing
            profile.Digest = ContentDigest(profile)
            Return profile
        End Function

        ''' <summary>Gehoert das Feld zum Profil (fuer die Meldung bei einem Versatz hinter dem Ende)?</summary>
        Private Shared Function IsProfileTag(tag As Integer) As Boolean
            Select Case tag
                Case TagUniqueCameraModel, TagColorMatrix1, TagColorMatrix2, TagCalibrationIlluminant1, TagCalibrationIlluminant2,
                     TagProfileName, TagProfileHueSatMapDims, TagProfileHueSatMapData1, TagProfileHueSatMapData2, TagProfileToneCurve,
                     TagForwardMatrix1, TagForwardMatrix2, TagProfileLookTableDims, TagProfileLookTableData,
                     TagBaselineExposureOffset, TagProfileHueSatMapEncoding, TagProfileLookTableEncoding
                    ' Auch die Felder, die mitrechnen, ohne eine Tabelle zu sein: ein Versatz oder eine
                    ' Kodierung hinter dem Dateiende hiesse sonst still 0.
                    Return True
            End Select
            Return False
        End Function

        Friend Shared Function TagName(tag As Integer) As String
            Dim rejected As String = Nothing
            If RejectedTags.TryGetValue(tag, rejected) Then Return rejected
            Select Case tag
                Case TagUniqueCameraModel : Return "UniqueCameraModel"
                Case TagColorMatrix1 : Return "ColorMatrix1"
                Case TagColorMatrix2 : Return "ColorMatrix2"
                Case TagCalibrationIlluminant1 : Return "CalibrationIlluminant1"
                Case TagCalibrationIlluminant2 : Return "CalibrationIlluminant2"
                Case TagProfileName : Return "ProfileName"
                Case TagProfileHueSatMapDims : Return "ProfileHueSatMapDims"
                Case TagProfileHueSatMapData1 : Return "ProfileHueSatMapData1"
                Case TagProfileHueSatMapData2 : Return "ProfileHueSatMapData2"
                Case TagProfileToneCurve : Return "ProfileToneCurve"
                Case TagForwardMatrix1 : Return "ForwardMatrix1"
                Case TagForwardMatrix2 : Return "ForwardMatrix2"
                Case TagProfileLookTableDims : Return "ProfileLookTableDims"
                Case TagProfileLookTableData : Return "ProfileLookTableData"
                Case TagBaselineExposureOffset : Return "BaselineExposureOffset"
                Case TagProfileHueSatMapEncoding : Return "ProfileHueSatMapEncoding"
                Case TagProfileLookTableEncoding : Return "ProfileLookTableEncoding"
            End Select
            Return tag.ToString(Globalization.CultureInfo.InvariantCulture)
        End Function

        Private Shared Function TypeSize(type As Integer) As Integer
            Select Case type
                Case 1, 2, 6, 7 : Return 1
                Case 3, 8 : Return 2
                Case 4, 9, 11 : Return 4
                Case 5, 10, 12 : Return 8
            End Select
            Return 0
        End Function

        Private Shared Function ReadAt(stream As Stream, offset As Long, count As Integer, name As String, field As String) As Byte()
            If offset < 0 OrElse count < 0 OrElse offset + count > stream.Length Then
                Throw New DcpProfileException($"{name}: Feld {field} liegt hinter dem Dateiende", field)
            End If
            Dim buffer(count - 1) As Byte
            stream.Position = offset
            Dim read = 0
            While read < count
                Dim n = stream.Read(buffer, read, count - read)
                If n <= 0 Then Throw New DcpProfileException($"{name}: Feld {field} liegt hinter dem Dateiende", field)
                read += n
            End While
            Return buffer
        End Function

        Private Shared Function ReadUInt16(b As Byte(), p As Integer, little As Boolean) As Integer
            If little Then Return CInt(b(p)) Or (CInt(b(p + 1)) << 8)
            Return (CInt(b(p)) << 8) Or CInt(b(p + 1))
        End Function

        Private Shared Function ReadUInt32(b As Byte(), p As Integer, little As Boolean) As Long
            If little Then
                Return CLng(b(p)) Or (CLng(b(p + 1)) << 8) Or (CLng(b(p + 2)) << 16) Or (CLng(b(p + 3)) << 24)
            End If
            Return (CLng(b(p)) << 24) Or (CLng(b(p + 1)) << 16) Or (CLng(b(p + 2)) << 8) Or CLng(b(p + 3))
        End Function

        Private Shared Function ReadInt32(b As Byte(), p As Integer, little As Boolean) As Long
            Dim u = ReadUInt32(b, p, little)
            Return If(u >= &H80000000L, u - &H100000000L, u)
        End Function

        Private Shared Function ReadBytesOf(stream As Stream, e As Entry, name As String) As Byte()
            If e.Bytes > Integer.MaxValue Then Throw New DcpProfileException($"{name}: Feld {TagName(e.Tag)} zu gross", TagName(e.Tag))
            Return ReadAt(stream, e.Offset, CInt(e.Bytes), name, TagName(e.Tag))
        End Function

        ''' <summary>Text (ASCII oder BYTE, als UTF-8), ohne abschliessende Nullen.</summary>
        Private Shared Function ReadText(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer,
                                         little As Boolean, name As String) As String
            Dim e As Entry
            If Not entries.TryGetValue(tag, e) Then Return ""
            If e.Type <> 1 AndAlso e.Type <> 2 AndAlso e.Type <> 7 Then Return ""
            If e.Bytes > 65536 Then Return ""
            Dim b = ReadBytesOf(stream, e, name)
            Dim len = b.Length
            While len > 0 AndAlso b(len - 1) = 0
                len -= 1
            End While
            ' Eine Null mitten im Text beendet ihn wie in C.
            Dim nul = Array.IndexOf(b, CByte(0), 0, len)
            If nul >= 0 Then len = nul
            Return Encoding.UTF8.GetString(b, 0, len).Trim()
        End Function

        ''' <summary>Die Werte eines Zahlenfelds als Double, oder Nothing, wenn es fehlt oder keine
        ''' Zahlen traegt.</summary>
        Private Shared Function ReadNumbers(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer,
                                            little As Boolean, name As String) As Double()
            Dim e As Entry
            If Not entries.TryGetValue(tag, e) Then Return Nothing
            If e.Count <= 0 OrElse e.Type = 2 OrElse e.Type = 7 Then Return Nothing
            If e.Count > MaxValuesPerField Then Throw New DcpProfileException($"{name}: Feld {TagName(e.Tag)} mit {e.Count} Werten", TagName(e.Tag))
            Dim b = ReadBytesOf(stream, e, name)
            Dim n = CInt(e.Count)
            Dim result(n - 1) As Double
            For i = 0 To n - 1
                Select Case e.Type
                    Case 1 : result(i) = b(i)
                    Case 6 : result(i) = If(b(i) > 127, CInt(b(i)) - 256, CInt(b(i)))
                    Case 3 : result(i) = ReadUInt16(b, i * 2, little)
                    Case 8
                        Dim u = ReadUInt16(b, i * 2, little)
                        result(i) = If(u > 32767, u - 65536, u)
                    Case 4 : result(i) = ReadUInt32(b, i * 4, little)
                    Case 9 : result(i) = ReadInt32(b, i * 4, little)
                    Case 5
                        Dim num = ReadUInt32(b, i * 8, little)
                        Dim den = ReadUInt32(b, i * 8 + 4, little)
                        result(i) = If(den = 0, Double.NaN, num / CDbl(den))
                    Case 10
                        Dim num = ReadInt32(b, i * 8, little)
                        Dim den = ReadInt32(b, i * 8 + 4, little)
                        result(i) = If(den = 0, Double.NaN, num / CDbl(den))
                    Case 11
                        Dim bits = CInt(ReadInt32(b, i * 4, little))
                        result(i) = BitConverter.Int32BitsToSingle(bits)
                    Case 12
                        Dim lo = ReadUInt32(b, i * 8, little)
                        Dim hi = ReadUInt32(b, i * 8 + 4, little)
                        Dim bits = If(little, (hi << 32) Or lo, (lo << 32) Or hi)
                        result(i) = BitConverter.Int64BitsToDouble(bits)
                    Case Else : result(i) = Double.NaN
                End Select
            Next
            Return result
        End Function

        Private Shared Function ReadInteger(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer,
                                            little As Boolean, name As String, fallback As Integer) As Integer
            Dim values = ReadNumbers(stream, entries, tag, little, name)
            If values Is Nothing OrElse values.Length < 1 OrElse Not IsValidNumber(values(0)) Then Return fallback
            If values(0) < 0 OrElse values(0) > 65535 Then Return fallback
            Return CInt(values(0))
        End Function

        Friend Shared Function IsValidNumber(v As Double) As Boolean
            Return Double.IsFinite(v) AndAlso Math.Abs(v) <= MaxMagnitude
        End Function

        Private Shared Function ReadMatrix(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer,
                                           little As Boolean, name As String, profile As DcpProfile, field As String,
                                           needsInverse As Boolean) As Double()
            If Not entries.ContainsKey(tag) Then Return Nothing
            Dim values = ReadNumbers(stream, entries, tag, little, name)
            ' Ein Vierfarbsensor traegt 4x3-Matrizen; die Rechnung kennt nur drei Kamerakanaele.
            ' Benannt abgelehnt statt still mit einer anderen Matrix entwickelt.
            If values IsNot Nothing AndAlso values.Length = 12 Then
                Throw New DcpProfileException($"{name}: Feld {field} fuer einen Vierfarbsensor (4x3) wird nicht unterstuetzt", field)
            End If
            If values Is Nothing OrElse values.Length <> 9 Then
                profile.Dropped.Add($"{field}: nicht 3x3")
                Return Nothing
            End If
            For Each v In values
                If Not IsValidNumber(v) Then
                    profile.Dropped.Add($"{field}: ungueltiger Wert")
                    Return Nothing
                End If
            Next
            If needsInverse AndAlso Not IsInvertible(values) Then
                profile.Dropped.Add($"{field}: nicht umkehrbar")
                Return Nothing
            End If
            Return values
        End Function

        Friend Shared Function IsInvertible(m As Double()) As Boolean
            Dim det = m(0) * (m(4) * m(8) - m(5) * m(7)) - m(1) * (m(3) * m(8) - m(5) * m(6)) + m(2) * (m(3) * m(7) - m(4) * m(6))
            Return Double.IsFinite(det) AndAlso Math.Abs(det) >= 0.000000001
        End Function

        ''' <summary>Die Teilungen einer Tabelle (Farbton, Saettigung, Wert), oder Nothing.</summary>
        Private Shared Function ReadDims(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer,
                                         little As Boolean, name As String, profile As DcpProfile, field As String) As Integer()
            If Not entries.ContainsKey(tag) Then Return Nothing
            Dim values = ReadNumbers(stream, entries, tag, little, name)
            If values Is Nothing OrElse (values.Length <> 2 AndAlso values.Length <> 3) Then
                profile.Dropped.Add($"{field}: nicht zwei oder drei Achsen")
                Return Nothing
            End If
            Dim dims(2) As Integer
            dims(2) = 1
            For i = 0 To values.Length - 1
                Dim v = values(i)
                If Not Double.IsFinite(v) OrElse v < 1 OrElse v > MaxDivisions OrElse v <> Math.Floor(v) Then
                    profile.Dropped.Add($"{field}: Achse mit {v} Knoten")
                    Return Nothing
                End If
                dims(i) = CInt(v)
            Next
            ' Die Saettigung braucht zwei Knoten (0 und 1), sonst gibt es nichts zu verteilen.
            If dims(1) < 2 Then
                profile.Dropped.Add($"{field}: Saettigung mit {dims(1)} Knoten")
                Return Nothing
            End If
            Return dims
        End Function

        ''' <summary>Eine Tabelle zu den Teilungen, oder Nothing, wenn sie fehlt oder nicht passt.</summary>
        Private Shared Function ReadTable(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer, dims As Integer(),
                                          little As Boolean, name As String, profile As DcpProfile, field As String) As Single()
            Dim e As Entry
            If Not entries.TryGetValue(tag, e) Then Return Nothing
            If dims Is Nothing Then
                profile.Dropped.Add($"{field}: ohne gueltige Teilungen")
                Return Nothing
            End If
            Dim expected = CLng(dims(0)) * CLng(dims(1)) * CLng(dims(2)) * 3L
            If e.Count <> expected OrElse e.Type <> 11 Then
                profile.Dropped.Add($"{field}: {e.Count} Werte statt {expected}")
                Return Nothing
            End If
            Dim values = ReadNumbers(stream, entries, tag, little, name)
            Dim table(values.Length - 1) As Single
            For i = 0 To values.Length - 1
                Dim v = values(i)
                If Not IsValidNumber(v) Then
                    profile.Dropped.Add($"{field}: ungueltiger Wert")
                    Return Nothing
                End If
                ' Die Faktoren duerfen nicht negativ sein; ein negativer Faktor kehrte Farben um.
                If i Mod 3 <> 0 AndAlso v < 0.0 Then
                    profile.Dropped.Add($"{field}: negativer Faktor")
                    Return Nothing
                End If
                table(i) = CSng(v)
            Next
            Return table
        End Function

        Private Shared Function ReadEncoding(stream As Stream, entries As Dictionary(Of Integer, Entry), tag As Integer,
                                             little As Boolean, name As String, profile As DcpProfile, field As String) As Integer
            Dim value = ReadInteger(stream, entries, tag, little, name, 0)
            If value <> 0 AndAlso value <> 1 Then
                profile.Dropped.Add($"{field}: unbekannte Kodierung {value}, linear angenommen")
                Return 0
            End If
            Return value
        End Function

        ''' <summary>Die Profiltonkurve: Punkte in 0 bis 1, x streng steigend, mindestens zwei.</summary>
        Private Shared Function ReadToneCurve(stream As Stream, entries As Dictionary(Of Integer, Entry),
                                              little As Boolean, name As String, profile As DcpProfile) As Single()
            If Not entries.ContainsKey(TagProfileToneCurve) Then Return Nothing
            Dim values = ReadNumbers(stream, entries, TagProfileToneCurve, little, name)
            If values Is Nothing OrElse values.Length < 4 OrElse values.Length Mod 2 <> 0 OrElse values.Length > 2 * 8192 Then
                profile.Dropped.Add("ProfileToneCurve: Punktzahl ungueltig")
                Return Nothing
            End If
            Dim curve(values.Length - 1) As Single
            Dim lastX = -1.0
            For i = 0 To values.Length - 1 Step 2
                Dim x = values(i), y = values(i + 1)
                If Not Double.IsFinite(x) OrElse Not Double.IsFinite(y) OrElse x < 0.0 OrElse x > 1.0 OrElse y < 0.0 OrElse y > 1.0 OrElse x <= lastX Then
                    profile.Dropped.Add("ProfileToneCurve: Punkt ausserhalb oder nicht steigend")
                    Return Nothing
                End If
                lastX = x
                curve(i) = CSng(x) : curve(i + 1) = CSng(y)
            Next
            Return curve
        End Function

    End Class

End Namespace
