Imports System
Imports System.Collections.Generic
Imports Avalonia.Media.Imaging
Imports FerrumPix.Services

Namespace Models

    ''' <summary>Ein Vorschaubild, das niemand zeigt und das beim Zurueckkehren in seinen Ordner wieder
    ''' gebraucht wird.</summary>
    Friend NotInheritable Class RetainedThumbnail
        ''' Pfad oder Schluessel der Variante (ImageItem.ItemPath).
        Public Property Key As String
        ''' Die Datei dahinter in der Form von PathIdentity.Normalize, fuer RemoveUnder.
        Public Property NormalizedFile As String
        ''' Name der Kachel im Kachelspeicher: er IST der Gueltigkeitsvergleich
        ''' (ThumbnailCacheService.BuildCacheFileName).
        Public Property TileName As String
        Public Property Image As Bitmap
        Public Property Bytes As Long
    End Class

    ''' <summary>Die behaltenen Vorschaubilder verlassener Ordner, aeltestes zuerst.
    '''
    ''' Nur die Datenhaltung. OHNE eigenes Schloss: ImageItem ruft alles unter _thumbnailQueueLock, denn
    ''' das Umhaengen zwischen Element und Bestand muss in einem Zug geschehen, sonst gehoerte ein Bitmap
    ''' kurz zweien oder niemandem. Aus demselben Grund gibt diese Klasse nie ein Bitmap frei: was
    ''' herausfaellt, geht an den Aufrufer (ImageItem.DisposeEvictedThumbnails).</summary>
    Friend NotInheritable Class RetainedThumbnails

        Private Const UpperLimitBytes As Long = 2L * 1024 * 1024 * 1024
        Private Const LimitWithUnknownMemory As Long = 512L * 1024 * 1024

        Private ReadOnly _order As New LinkedList(Of RetainedThumbnail)()
        Private ReadOnly _byKey As New Dictionary(Of String, LinkedListNode(Of RetainedThumbnail))(PathIdentity.Comparer)
        Private _bytes As Long = 0

        ''' <summary>Obergrenze in Byte, gerechnet als Breite x Hoehe x 4: 2 GB, auf einem Rechner mit
        ''' wenig Speicher hoechstens ein Achtel davon. Der Pruefstand setzt sie klein.</summary>
        Public Property MaxBytes As Long = LimitFor(AvailableMemoryService.TotalBytes())

        Friend Shared Function LimitFor(totalMemory As Long) As Long
            If totalMemory <= 0 Then Return LimitWithUnknownMemory
            Return Math.Min(UpperLimitBytes, totalMemory \ 8)
        End Function

        Public ReadOnly Property Count As Integer
            Get
                Return _order.Count
            End Get
        End Property

        Public ReadOnly Property Bytes As Long
            Get
                Return _bytes
            End Get
        End Property

        ''' <summary>Nimmt ein Bild als juengstes auf; ein schon behaltenes desselben Schluessels faellt
        ''' dabei heraus. Kuerzen muss der Aufrufer danach selbst.</summary>
        Public Sub Add(key As String, tileName As String, image As Bitmap, dropped As List(Of Bitmap))
            Remove(key, dropped)
            Dim size = image.PixelSize
            Dim entry As New RetainedThumbnail With {
                .Key = key, .NormalizedFile = PathIdentity.Normalize(VariantKey.FileOf(key)), .TileName = tileName, .Image = image, .Bytes = CLng(size.Width) * size.Height * 4L}
            _byKey(key) = _order.AddLast(entry)
            _bytes += entry.Bytes
        End Sub

        ''' <summary>Gibt das behaltene Bild samt Besitz heraus, wenn es noch den gewuenschten Stand
        ''' zeigt. Zeigt es einen anderen, faellt es heraus.</summary>
        Public Function Take(key As String, tileName As String, dropped As List(Of Bitmap)) As Bitmap
            Dim node As LinkedListNode(Of RetainedThumbnail) = Nothing
            If Not _byKey.TryGetValue(key, node) Then Return Nothing
            Detach(node)
            If String.Equals(node.Value.TileName, tileName, StringComparison.Ordinal) Then Return node.Value.Image
            dropped.Add(node.Value.Image)
            Return Nothing
        End Function

        Public Function Contains(key As String) As Boolean
            Return _byKey.ContainsKey(key)
        End Function

        Public Sub Remove(key As String, dropped As List(Of Bitmap))
            Dim node As LinkedListNode(Of RetainedThumbnail) = Nothing
            If Not _byKey.TryGetValue(key, node) Then Return
            Detach(node)
            dropped.Add(node.Value.Image)
        End Sub

        ''' <summary>Alles zu diesem Pfad: die Datei samt ihren Varianten, bei einem Ordner alles
        ''' darunter.</summary>
        Public Sub RemoveUnder(path As String, dropped As List(Of Bitmap))
            Dim wanted = PathIdentity.Normalize(path)
            If wanted.Length = 0 Then Return
            Dim below = wanted & IO.Path.DirectorySeparatorChar
            Dim node = _order.First
            While node IsNot Nothing
                Dim nextNode = node.Next
                Dim file = node.Value.NormalizedFile
                If String.Equals(file, wanted, StringComparison.Ordinal) OrElse file.StartsWith(below, StringComparison.Ordinal) Then
                    Detach(node)
                    dropped.Add(node.Value.Image)
                End If
                node = nextNode
            End While
        End Sub

        Public Sub Clear(dropped As List(Of Bitmap))
            For Each entry In _order
                dropped.Add(entry.Image)
            Next
            _order.Clear()
            _byKey.Clear()
            _bytes = 0
        End Sub

        ''' <summary>Wirft die aeltesten hinaus, bis Anzahl und Bytes passen.</summary>
        Public Sub Trim(maxCount As Integer, dropped As List(Of Bitmap))
            While _order.Count > 0 AndAlso (_order.Count > maxCount OrElse _bytes > MaxBytes)
                Dim oldest = _order.First
                Detach(oldest)
                dropped.Add(oldest.Value.Image)
            End While
        End Sub

        Private Sub Detach(node As LinkedListNode(Of RetainedThumbnail))
            _order.Remove(node)
            _byKey.Remove(node.Value.Key)
            _bytes -= node.Value.Bytes
        End Sub

    End Class

End Namespace
