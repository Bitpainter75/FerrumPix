Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports FerrumPix.Models

Namespace Services

    ''' <summary>Die Sortierung "Ordner" der Galerie: aus welchem Ordner ein Bild stammt, in welcher
    ''' Reihenfolge die Ordner stehen und wie sie in der Gruppenansicht heissen.
    '''
    ''' Rechnet nur mit dem Text des Pfads und fragt nie das Dateisystem: die Liste kann zehntausende
    ''' Treffer aus dem ganzen Katalog tragen, auch von Laufwerken, die gerade fehlen.</summary>
    Public NotInheritable Class FolderOrder

        Private Sub New()
        End Sub

        Private Const ImmichKey As String = "immich://"
        Private Const NextcloudKey As String = "nextcloud://"

        Private Shared ReadOnly Separators As Char() = {Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar}

        ''' <summary>Der Ordner, in dem das Bild liegt, so geschrieben wie im Pfad. Leer bei einem
        ''' Serverbild: dessen Pseudopfad nennt eine Kennung je Bild und keinen Ordner.</summary>
        Public Shared Function FolderOf(item As ImageItem) As String
            If item Is Nothing OrElse item.IsRemoteAsset OrElse String.IsNullOrEmpty(item.FilePath) Then Return ""
            Try
                Return If(Path.GetDirectoryName(item.FilePath), "")
            Catch ex As ArgumentException
                Return ""
            End Try
        End Function

        ''' <summary>Der Schluessel des Ordners: gleich fuer alle Bilder desselben Ordners, unter
        ''' Windows ohne Ruecksicht auf Gross und Klein. Bilder eines Servers haben je Server einen
        ''' gemeinsamen Schluessel.</summary>
        Public Shared Function KeyOf(item As ImageItem) As String
            If item IsNot Nothing AndAlso item.IsImmichAsset Then Return ImmichKey
            If item IsNot Nothing AndAlso item.IsNextcloudAsset Then Return NextcloudKey
            Dim folder = FolderOf(item)
            Return If(PathIdentity.IgnoresCase, folder.ToUpperInvariant(), folder)
        End Function

        ''' <summary>Zu jedem Eintrag die Stelle seines Ordners in der Reihenfolge der Ordner. Verglichen
        ''' werden nur die VERSCHIEDENEN Ordner, einmal je Lauf; das Sortieren der Bilder vergleicht
        ''' danach Zahlen.</summary>
        Public Shared Function RanksFor(items As IReadOnlyList(Of ImageItem), names As IComparer(Of String)) As Dictionary(Of ImageItem, Integer)
            Dim keys(Math.Max(0, items.Count - 1)) As String
            Dim distinctKeys As New HashSet(Of String)(StringComparer.Ordinal)
            For i = 0 To items.Count - 1
                keys(i) = KeyOf(items(i))
                distinctKeys.Add(keys(i))
            Next

            Dim folders = distinctKeys.Select(Function(k) (Key:=k, Segments:=SegmentsOf(k))).ToList()
            folders.Sort(Function(a, b) CompareFolders(a.Key, a.Segments, b.Key, b.Segments, names))
            Dim rankOfKey As New Dictionary(Of String, Integer)(StringComparer.Ordinal)
            For i = 0 To folders.Count - 1
                rankOfKey(folders(i).Key) = i
            Next

            Dim ranks As New Dictionary(Of ImageItem, Integer)(items.Count)
            For i = 0 To items.Count - 1
                ranks(items(i)) = rankOfKey(keys(i))
            Next
            Return ranks
        End Function

        ''' <summary>Abschnitt fuer Abschnitt, damit ein Ordner vor seinen Unterordnern steht und diese
        ''' vor dem naechsten Ordner: als ganzer Text verglichen schoebe sich "Urlaub 2" zwischen
        ''' "Urlaub" und "Urlaub/Meer". Server stehen hinter allen Ordnern.</summary>
        Private Shared Function CompareFolders(keyA As String, a As String(), keyB As String, b As String(), names As IComparer(Of String)) As Integer
            Dim serverA = IsServerKey(keyA), serverB = IsServerKey(keyB)
            If serverA <> serverB Then Return If(serverA, 1, -1)
            For i = 0 To Math.Min(a.Length, b.Length) - 1
                Dim result = names.Compare(a(i), b(i))
                If result <> 0 Then Return result
            Next
            If a.Length <> b.Length Then Return a.Length.CompareTo(b.Length)
            Return String.CompareOrdinal(keyA, keyB)
        End Function

        Private Shared Function IsServerKey(key As String) As Boolean
            Return key = ImmichKey OrElse key = NextcloudKey
        End Function

        Private Shared Function SegmentsOf(folder As String) As String()
            Return folder.Split(Separators, StringSplitOptions.RemoveEmptyEntries)
        End Function

        ''' <summary>Die Ueberschrift: der Name des Ordners, an der Wurzel eines Laufwerks der Pfad
        ''' selbst, bei Serverbildern der Name des Dienstes.</summary>
        Public Shared Function TitleOf(item As ImageItem) As String
            If item IsNot Nothing AndAlso item.IsImmichAsset Then Return "Immich"
            If item IsNot Nothing AndAlso item.IsNextcloudAsset Then Return "Nextcloud"
            Dim folder = FolderOf(item)
            Dim name = Path.GetFileName(folder)
            Return If(String.IsNullOrEmpty(name), folder, name)
        End Function

        ''' <summary>Der Pfad neben der Ueberschrift: unterhalb von <paramref name="rootFolder"/> ab
        ''' dort, sonst ganz. Leer, wo er nur die Ueberschrift wiederholte (der geoeffnete Ordner
        ''' selbst, seine direkten Unterordner, die Wurzel eines Laufwerks).</summary>
        Public Shared Function DisplayPathOf(item As ImageItem, rootFolder As String) As String
            Dim folder = FolderOf(item)
            Dim title = TitleOf(item)
            If folder.Length = 0 OrElse folder = title Then Return ""
            If String.IsNullOrEmpty(rootFolder) Then Return folder
            Dim root = rootFolder.TrimEnd(Separators)
            If String.Equals(folder.TrimEnd(Separators), root, PathIdentity.Comparison) Then Return ""
            If folder.Length <= root.Length OrElse Not folder.StartsWith(root, PathIdentity.Comparison) OrElse
               Array.IndexOf(Separators, folder(root.Length)) < 0 Then Return folder
            Dim relative = folder.Substring(root.Length).TrimStart(Separators)
            Return If(relative = title, "", relative)
        End Function

    End Class

End Namespace
