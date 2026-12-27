Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports FerrumPix.Models
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ' Titelbilder auf Ordnerkacheln: der Schalter und die Stellen, an denen sich eines aendern kann.
    ' Gesucht, geladen und freigegeben wird in Models/ImageItemFolderCover.vb.
    Partial Public Class GalleryViewModel

        Private _showFolderThumbnails As Boolean = False

        Public Property ShowFolderThumbnails As Boolean
            Get
                Return _showFolderThumbnails
            End Get
            Set(value As Boolean)
                If _showFolderThumbnails = value Then Return
                Me.RaiseAndSetIfChanged(_showFolderThumbnails, value)
                ImageItem.FolderCoversEnabled = value
                For Each folder In FolderTiles()
                    If value Then folder.RequestFolderCover() Else folder.ReleaseThumbnail()
                Next
                SaveFileBrowserSettings()
            End Set
        End Property

        Private Function FolderTiles() As List(Of ImageItem)
            Return _allItems.Where(Function(i) i IsNot Nothing AndAlso i.IsFolder AndAlso Not i.IsParentFolderEntry).ToList()
        End Function

        ''' <summary>Nach einem Abgleich mit der Platte: jeder gezeigte Ordner sucht sein Titelbild neu,
        ''' die uebrigen beim naechsten Zeigen.</summary>
        Private Sub RecheckFolderCovers()
            If Not _showFolderThumbnails Then Return
            For Each folder In FolderTiles()
                folder.RecheckFolderCover()
            Next
        End Sub

        ''' <summary>Diese Dateien haben sich geaendert (Drehung, Bearbeitung, Verwerfen): die Ordner
        ''' darueber ziehen nach. Ist eine davon das gezeigte Titelbild, wird es in jedem Fall neu
        ''' geladen, denn ohne Kachelspeicher ist ihm die Aenderung nicht anzusehen.</summary>
        Private Sub RefreshFolderCoversFor(paths As IEnumerable(Of String))
            If Not _showFolderThumbnails OrElse paths Is Nothing Then Return
            Dim files = paths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).
                Select(Function(p) VariantKey.FileOf(p)).ToHashSet(PathIdentity.Comparer)
            If files.Count = 0 Then Return
            Dim parents = files.Select(Function(f) IO.Path.GetDirectoryName(f)).
                Where(Function(p) Not String.IsNullOrEmpty(p)).Distinct(PathIdentity.Comparer).ToList()
            For Each folder In FolderTiles()
                Dim cover = folder.FolderCoverPath
                If cover IsNot Nothing AndAlso files.Contains(cover) Then
                    folder.ReloadThumbnail()
                ElseIf parents.Any(Function(p) PathIdentity.IsAncestorOrSelf(folder.FilePath, p)) Then
                    folder.RecheckFolderCover()
                End If
            Next
        End Sub

    End Class

End Namespace
