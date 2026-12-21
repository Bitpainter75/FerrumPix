Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Die Beistelldateien der Duplikate aus darktable: welche zu einem Bild gehoeren und
    ''' wie sie unter einem neuen Namen des Bildes heissen.
    '''
    ''' WARUM: darktable legt fuer ein Duplikat keine zweite Bilddatei an, sondern nur eine
    ''' nummerierte XMP neben dem Original. Neben "foto.cr2" und "foto.cr2.xmp" (Version 0) liegen
    ''' "foto_01.cr2.xmp", "foto_02.cr2.xmp" und so weiter; die Nummer steht zwischen Stamm und
    ''' Endung, mit mindestens zwei Ziffern ("_%02d"), ab 100 mit mehr. Seit darktable 5.8 kann je
    ''' Version eine ".dtdata" dazukommen (ein Zip mit Masken und Pinselebenen), benannt wie die XMP
    ''' ohne deren Endung: "foto.cr2.dtdata" und "foto_01.cr2.dtdata". Ohne das Bild sind beide
    ''' nutzlos; ohne die .dtdata zeigen die Verweise der XMP ins Leere.
    '''
    ''' DIE REGEL (wie darktable sie beim Einlesen anwendet): Stamm des Bildes, "_", nur Ziffern,
    ''' mindestens zwei, dann die volle Endung des Bildes und ".xmp" beziehungsweise ".dtdata". Der
    ''' Stamm zaehlt wie jeder Pfad (PathIdentity), Endung und ".xmp" in jeder Schreibweise wie bei
    ''' den uebrigen Begleitdateien. "_00" schreibt darktable nie (Version 0 hat keine Nummer) und
    ''' zaehlt nicht. Liegt ein echtes Bild "foto_01.cr2" daneben, gehoert "foto_01.cr2.xmp" diesem
    ''' und nicht als Duplikat zu "foto.cr2". Ein Bild ohne Endung hat keine Duplikate: die
    ''' nummerierte Form waere dann nicht von der Stamm-XMP eines anderen Bildes zu unterscheiden.
    '''
    ''' Die XMP der Version 0 ("foto.cr2.xmp") ist die angehaengte Form und gehoert nicht hierher
    ''' (RawSidecarService.CarryXmpCompanions); die .dtdata der Version 0 schon. Gelesen wird keine
    ''' der Dateien, bewegt werden sie bytegleich (RawSidecarService.AccompanyMove und
    ''' Geschwister).</summary>
    Public NotInheritable Class DarktableDuplicateService

        Public Const DataExtension As String = ".dtdata"
        Private Const XmpExtension As String = ".xmp"

        Private Sub New()
        End Sub

        ''' <summary>Der Teil zwischen Stamm und Endung, an dem die Datei als Begleiter dieses Bildes
        ''' erkannt wird: "_01" fuer ein Duplikat, "" fuer die .dtdata der Version 0. Nothing, wenn
        ''' die Datei nach dem Namen nicht dazugehoert. Ob ein echtes Bild dieses Namens daneben liegt,
        ''' prueft erst <see cref="ExistingFor"/>.</summary>
        Public Shared Function VersionPart(filePath As String, imagePath As String) As String
            If String.IsNullOrEmpty(filePath) OrElse String.IsNullOrWhiteSpace(imagePath) Then Return Nothing
            If Not String.Equals(Path.GetDirectoryName(filePath), Path.GetDirectoryName(imagePath), PathIdentity.Comparison) Then Return Nothing
            Dim imageStem = Path.GetFileNameWithoutExtension(imagePath)
            Dim imageExtension = Path.GetExtension(imagePath)
            If String.IsNullOrEmpty(imageStem) OrElse imageExtension.Length < 2 Then Return Nothing
            Dim name = Path.GetFileName(filePath)
            Dim isData = name.EndsWith(DataExtension, StringComparison.OrdinalIgnoreCase)
            If Not isData AndAlso Not name.EndsWith(XmpExtension, StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim body = name.Substring(0, name.Length - If(isData, DataExtension.Length, XmpExtension.Length))
            If body.Length < imageStem.Length + imageExtension.Length Then Return Nothing
            If Not body.StartsWith(imageStem, PathIdentity.Comparison) OrElse
               Not body.EndsWith(imageExtension, StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim middle = body.Substring(imageStem.Length, body.Length - imageStem.Length - imageExtension.Length)
            If middle.Length = 0 Then Return If(isData, "", Nothing)
            If middle.Length < 3 OrElse middle(0) <> "_"c Then Return Nothing
            Dim digits = middle.Substring(1)
            ' Nur ASCII-Ziffern: Char.IsDigit liesse auch andere Schriften durch.
            If Not digits.All(Function(c) c >= "0"c AndAlso c <= "9"c) Then Return Nothing
            If digits.All(Function(c) c = "0"c) Then Return Nothing
            Return middle
        End Function

        ''' <summary>Die Dateien aus <paramref name="folderFiles"/> (dem Ordner des Bildes), die zu ihm
        ''' gehoeren: die .dtdata der Version 0 und jede nummerierte XMP oder .dtdata, zu der kein
        ''' echtes Bild gleichen Namens daneben liegt. Kuerzere Namen zuerst.</summary>
        Public Shared Function ExistingFor(imagePath As String, folderFiles As IEnumerable(Of String)) As List(Of String)
            If folderFiles Is Nothing Then Return New List(Of String)()
            Dim files = folderFiles.ToList()
            Dim result As New List(Of String)()
            For Each candidate In files
                Dim middle = VersionPart(candidate, imagePath)
                If middle Is Nothing Then Continue For
                If middle.Length > 0 Then
                    Dim realImage = Path.GetFileNameWithoutExtension(imagePath) & middle & Path.GetExtension(imagePath)
                    If files.Any(Function(f) IsSameImageName(Path.GetFileName(f), realImage)) Then Continue For
                End If
                result.Add(candidate)
            Next
            Return result.OrderBy(Function(f) f.Length).ThenBy(Function(f) f, StringComparer.Ordinal).ToList()
        End Function

        ''' <summary>Der Name, den die Datei neben dem Bild unter seinem neuen Pfad traegt: neuer
        ''' Stamm, dieselbe Nummer, die Endung des neuen Bildes (unter ihr sucht darktable) und die
        ''' Endung der Datei in ihrer Schreibweise. Aus "foto_01.cr2.xmp" wird bei "neu.cr2"
        ''' "neu_01.cr2.xmp". Nothing, wenn die Datei nicht dazugehoert oder das neue Bild keine
        ''' Endung hat.</summary>
        Public Shared Function RenamedFor(companionPath As String, imagePath As String, newImagePath As String) As String
            Dim middle = VersionPart(companionPath, imagePath)
            If middle Is Nothing OrElse String.IsNullOrWhiteSpace(newImagePath) Then Return Nothing
            Dim newExtension = Path.GetExtension(newImagePath)
            If newExtension.Length < 2 Then Return Nothing
            Dim name = Path.GetFileName(companionPath)
            Dim suffixLength = If(name.EndsWith(DataExtension, StringComparison.OrdinalIgnoreCase), DataExtension.Length, XmpExtension.Length)
            Dim newName = Path.GetFileNameWithoutExtension(newImagePath) & middle & newExtension & name.Substring(name.Length - suffixLength)
            Return Path.Combine(If(Path.GetDirectoryName(newImagePath), ""), newName)
        End Function

        ''' <summary>Das Bild, dem die Datei unter <paramref name="companionPath"/> nach ihrem Namen
        ''' als eigene Beistelldatei gehoerte ("ordner/neu_01.cr2" zu "ordner/neu_01.cr2.xmp"), oder
        ''' Nothing fuer eine .dtdata der Version 0.</summary>
        Public Shared Function RealImageFor(companionPath As String, imagePath As String) As String
            Dim middle = VersionPart(companionPath, imagePath)
            If String.IsNullOrEmpty(middle) Then Return Nothing
            Return Path.Combine(If(Path.GetDirectoryName(imagePath), ""),
                                Path.GetFileNameWithoutExtension(imagePath) & middle & Path.GetExtension(imagePath))
        End Function

        ''' <summary>Liegt ein Bild dieses Namens im Ordner, die Endung in beliebiger Schreibweise?
        ''' Dann gehoert eine nummerierte XMP dieses Namens ihm und darf kein Duplikat dorthin.
        ''' Fehlt der Ordner, liegt dort keines; jeder andere Fehler fliegt weiter.</summary>
        Public Shared Function ImageExists(imagePath As String) As Boolean
            If String.IsNullOrWhiteSpace(imagePath) Then Return False
            If File.Exists(imagePath) Then Return True
            Dim folder = Path.GetDirectoryName(imagePath)
            If String.IsNullOrEmpty(folder) OrElse Not Directory.Exists(folder) Then Return False
            Dim name = Path.GetFileName(imagePath)
            Return Directory.EnumerateFiles(folder, Path.GetFileNameWithoutExtension(imagePath) & ".*").
                Any(Function(f) IsSameImageName(Path.GetFileName(f), name))
        End Function

        ''' <summary>Gleicher Stamm (PathIdentity) und gleiche Endung in beliebiger Schreibweise.</summary>
        Private Shared Function IsSameImageName(fileName As String, imageName As String) As Boolean
            Return String.Equals(Path.GetFileNameWithoutExtension(fileName), Path.GetFileNameWithoutExtension(imageName), PathIdentity.Comparison) AndAlso
                   String.Equals(Path.GetExtension(fileName), Path.GetExtension(imageName), StringComparison.OrdinalIgnoreCase)
        End Function

    End Class

End Namespace
