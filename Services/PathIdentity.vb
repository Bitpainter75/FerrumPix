Imports System
Imports System.Collections.Generic
Imports System.IO

Namespace Services

    ''' <summary>
    ''' Identitaet eines LOKALEN DATEIPFADS - eine Stelle, an der entschieden wird, ob zwei Pfade
    ''' dieselbe Datei meinen.
    '''
    ''' Der Punkt: unter Windows sind Pfade case-insensitiv, unter Linux nicht. `RAW.jpg` und
    ''' `raw.jpg` koennen im selben Ordner ZWEI verschiedene Dateien sein. Die App hat Pfade lange
    ''' ueberall mit `OrdinalIgnoreCase` verglichen und in `ToUpperInvariant`-Schluessel gesteckt;
    ''' auf Linux fasste das verschiedene Dateien zu einer zusammen - mit der Folge, dass
    ''' Thumbnail-, EXIF- und Transparenz-Caches Daten vermischen konnten und eine von zwei Dateien
    ''' aus Auswahl, Zwischenablage oder Drag-Nutzlast verschwand.
    '''
    ''' WICHTIG - das gilt NUR fuer echte lokale Dateipfade. Weiterhin case-insensitiv verglichen
    ''' werden (und das ist dort richtig):
    '''   * Dateiendungen und Formatnamen (".JPG" ist dasselbe Format wie ".jpg"),
    '''   * Tags, Suchbegriffe, Kameramodelle, Labels,
    '''   * technische Kennungen und Immich-Pseudopfade (die kommen vom Server, nicht vom
    '''     Dateisystem, und sind dort eindeutig).
    ''' Deshalb ist dieser Helfer bewusst NICHT als globales Suchen-und-Ersetzen gedacht.
    '''
    ''' macOS: HFS+/APFS sind standardmaessig case-INsensitiv, koennen aber case-sensitiv
    ''' formatiert sein. Wir behandeln macOS wie Unix (case-sensitiv). Das ist die sichere Richtung:
    ''' zwei Pfade faelschlich getrennt zu halten kostet hoechstens einen doppelten Cache-Eintrag,
    ''' sie faelschlich zu verschmelzen vermischt dagegen die Daten zweier Dateien.
    ''' </summary>
    Public NotInheritable Class PathIdentity

        Private Sub New()
        End Sub

        ''' <summary>True, wenn das Dateisystem der Plattform Gross-/Kleinschreibung ignoriert.</summary>
        Public Shared ReadOnly Property IgnoresCase As Boolean
            Get
                If _ignoresCaseOverride.HasValue Then Return _ignoresCaseOverride.Value
                Return OperatingSystem.IsWindows()
            End Get
        End Property

        ''' <summary>NUR fuer den Pruefstand: spielt die Windows-Regel unter Linux durch. Ohne sie
        ''' waere jeder Weg, der Pfade unter Windows vereinheitlicht, hier gar nicht pruefbar - eine
        ''' vergessene Stelle fiele unter Linux nie auf, weil dort der Pfad sein eigener Schluessel
        ''' ist. Die Anwendung setzt sie nirgends.</summary>
        Private Shared _ignoresCaseOverride As Boolean?

        ''' <summary>Vergleicher fuer lokale Dateipfade - fuer Dictionary, HashSet, Distinct, Contains.</summary>
        Public Shared ReadOnly Property Comparer As StringComparer
            Get
                Return If(IgnoresCase, StringComparer.OrdinalIgnoreCase, StringComparer.Ordinal)
            End Get
        End Property

        ''' <summary>Vergleichsart fuer String.Equals/StartsWith auf lokalen Dateipfaden.</summary>
        Public Shared ReadOnly Property Comparison As StringComparison
            Get
                Return If(IgnoresCase, StringComparison.OrdinalIgnoreCase, StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Kanonische Form eines Pfads fuer Schluessel und Hashes: absoluter Pfad, ohne
        ''' abschliessenden Trenner, und nur unter Windows in einheitlicher Schreibweise.
        ''' Beide Trennzeichen werden abgeschnitten - unter Windows ist AltDirectorySeparatorChar der
        ''' Schraegstrich, und ein von Hand eingetragener Pfad kann auf jedem von beiden enden.</summary>
        Public Shared Function Normalize(path As String) As String
            If String.IsNullOrEmpty(path) Then Return ""
            Dim result As String
            Try
                result = IO.Path.GetFullPath(path)
            Catch
                result = path.Trim()
            End Try
            result = result.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            Return If(IgnoresCase, result.ToUpperInvariant(), result)
        End Function

        ''' <summary>Ist das die WURZEL eines Dateisystems - "/" unter Unix, "C:\" oder eine
        ''' UNC-Freigabe unter Windows?
        '''
        ''' WOFÜR: Ein Weg, der über einen Pfad-PRÄFIX arbeitet, fasst bei der Wurzel den gesamten
        ''' Datenträger. Beim Umzug der Katalogeinträge war das kein theoretischer Fall: das
        ''' abschließende Trennzeichen fällt beim Normalisieren weg, aus "/" wird eine LEERE
        ''' Zeichenkette, und der Bereich "ab / bis 0" erfasst danach jeden absoluten Unix-Pfad im
        ''' Katalog - jeder Eintrag wäre unter den neuen Ordner gehängt worden. Solche Wege weisen
        ''' die Wurzel deshalb ausdrücklich ab, statt sich auf eine Leerprüfung zu verlassen.</summary>
        Public Shared Function IsFilesystemRoot(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            ' Nach dem Abschneiden des Trennzeichens bleibt von einer Wurzel NICHTS uebrig ("/") oder
            ' nur die Laufwerksangabe ("C:"). Beides zaehlt.
            Dim trimmed = path.Trim().TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar)
            If trimmed.Length = 0 Then Return True
            Try
                Dim full = IO.Path.GetFullPath(path)
                Dim root = IO.Path.GetPathRoot(full)
                If Not String.IsNullOrEmpty(root) AndAlso
                   String.Equals(full.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar),
                                 root.TrimEnd(IO.Path.DirectorySeparatorChar, IO.Path.AltDirectorySeparatorChar),
                                 Comparison) Then
                    Return True
                End If
            Catch
            End Try
            Return False
        End Function

        ''' <summary>Meinen die beiden Pfade dieselbe Datei?</summary>
        Public Shared Function AreSame(a As String, b As String) As Boolean
            Return String.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal)
        End Function

        ''' <summary>Meinen die beiden Pfade denselben Eintrag AUF DER PLATTE? Anders als
        ''' <see cref="AreSame"/> fragt das Dateisystem (Geraet und Inode, unter Windows die
        ''' Datei-ID, siehe FileSystemIdentity): so ist dieselbe Datei auch ueber einen Verweis auf
        ''' ihren Ordner, einen Bind-Pfad, einen harten Link oder eine andere Schreibweise auf einem
        ''' Laufwerk ohne Unterscheidung der Gross- und Kleinschreibung erkannt. Gebraucht vor jedem
        ''' Schritt, der ein vorhandenes Ziel ersetzt: ist das Ziel die Quelle, loeschte das Ersetzen
        ''' die Quelle oder ihre Begleitdateien.
        '''
        ''' Laesst sich die Kennung eines der beiden nicht lesen, entscheidet der Pfad mit
        ''' aufgeloesten Verweisen. Ein Pfad, der nicht existiert, ist nie dieselbe Datei wie ein
        ''' anderer.</summary>
        Public Shared Function IsSameFileOnDisk(a As String, b As String) As Boolean
            If String.IsNullOrEmpty(a) OrElse String.IsNullOrEmpty(b) Then Return False
            Dim aExists = File.Exists(a) OrElse Directory.Exists(a)
            Dim bExists = File.Exists(b) OrElse Directory.Exists(b)
            If Not aExists OrElse Not bExists Then Return False
            If AreSame(a, b) Then Return True
            Dim aId = FileSystemIdentity.TryGet(a)
            Dim bId = FileSystemIdentity.TryGet(b)
            ' Nur Kennungen derselben Herkunft vergleichen (unter Windows 128 oder 64 Bit, siehe
            ' FileSystemIdentity.TryGet); sonst entscheidet der Pfad.
            If aId.HasValue AndAlso bId.HasValue AndAlso aId.Value.Wide = bId.Value.Wide Then Return aId.Value.Equals(bId.Value)
            Return String.Equals(Normalize(FileOperationPolicy.ResolveLinks(a)), Normalize(FileOperationPolicy.ResolveLinks(b)),
                                 StringComparison.Ordinal)
        End Function

        ''' <summary>Liegt <paramref name="candidate"/> in <paramref name="folder"/> oder ist er es,
        ''' nach Pfad samt aufgeloesten Verweisen ODER nach der Kennung im Dateisystem? Fuer den
        ''' zweiten Weg wird von <paramref name="candidate"/> aufwaerts jeder vorhandene Ordner mit
        ''' <paramref name="folder"/> verglichen; ein noch nicht angelegter Abschnitt am Ende
        ''' aendert daran nichts, er entsteht im vorhandenen darueber.</summary>
        Public Shared Function IsWithinOnDisk(candidate As String, folder As String) As Boolean
            If String.IsNullOrWhiteSpace(candidate) OrElse String.IsNullOrWhiteSpace(folder) Then Return False
            If IsAncestorOrSelf(folder, candidate) Then Return True
            If IsAncestorOrSelf(FileOperationPolicy.ResolveLinks(folder), FileOperationPolicy.ResolveLinks(candidate)) Then Return True
            If Not Directory.Exists(folder) Then Return False
            Dim current As String
            Try
                current = IO.Path.GetFullPath(candidate)
            Catch
                Return False
            End Try
            While Not String.IsNullOrEmpty(current)
                If Directory.Exists(current) AndAlso IsSameFileOnDisk(current, folder) Then Return True
                current = IO.Path.GetDirectoryName(current)
            End While
            Return False
        End Function

        ''' <summary>Liegt <paramref name="path"/> in <paramref name="folder"/> oder IST es der
        ''' Ordner? Vergleicht auf Trennzeichen-Grenze, damit "/a/bc" nicht als Kind von "/a/b"
        ''' gilt.</summary>
        Public Shared Function IsAncestorOrSelf(folder As String, candidate As String) As Boolean
            Dim f = Normalize(folder)
            Dim p = Normalize(candidate)
            If f.Length = 0 OrElse p.Length = 0 Then Return False
            If String.Equals(f, p, StringComparison.Ordinal) Then Return True
            Return p.StartsWith(f + IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)
        End Function

        ''' <summary>Dubletten aus einer Pfadliste entfernen, Reihenfolge bleibt erhalten.</summary>
        Public Shared Function Distinct(paths As IEnumerable(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            Dim seen As New HashSet(Of String)(StringComparer.Ordinal)
            For Each p In If(paths, Array.Empty(Of String)())
                If String.IsNullOrWhiteSpace(p) Then Continue For
                If seen.Add(Normalize(p)) Then result.Add(p)
            Next
            Return result
        End Function

    End Class

End Namespace
