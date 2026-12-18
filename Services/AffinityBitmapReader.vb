Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Etwas in einer Affinity-Datei, das der Leser erkennt und nicht uebernimmt. Anders als
    ''' <see cref="AffinityFormatException"/> kostet es nur diese eine Ebene, und die wird gezaehlt.</summary>
    Friend NotInheritable Class AffinityUnsupportedException
        Inherits Exception

        Public ReadOnly Property Gap As AffinityGap

        Public Sub New(gap As AffinityGap, message As String)
            MyBase.New(message)
            Me.Gap = gap
        End Sub
    End Class

    ''' <summary>
    ''' Setzt die Bildpunkte einer Pixelebene aus ihren Kacheln zusammen (Klasse "DyBm"). NUR LESEND.
    '''
    ''' Je Kanal ein Gitter aus Kacheln von 256 BYTE mal 256 Zeilen; bei 16 Bit ist eine Kachel also
    ''' 128 Punkte breit. "Sta" nennt je Kachel 0 oder 1 leer, 2 voll, 4 gespeichert (der naechste
    ''' Block aus "Idx"), 5 aus der eingesetzten Originaldatei ("Bckg"). Ab Fassung 12 steht das Gitter
    ''' eigens da ("TWi", "THi") und darf GROESSER sein als das Bild: wer die Spalten aus der Breite
    ''' rechnet, verschiebt jede Zeile.
    '''
    ''' Gelesen wird nur das belegte Rechteck. Ebenen von mehreren hundert Megapixeln, von denen ein
    ''' Bruchteil belegt ist, kommen vor. Farbart, Kachelart und Kachelzahl muessen bekannt sein und
    ''' zusammenpassen; was nicht passt, wird nie geraten.
    ''' </summary>
    Friend NotInheritable Class AffinityBitmapReader

        Private Const TileSize As Integer = 256
        Private Const TileBytes As Integer = TileSize * TileSize
        ''' <summary>Ein gespeicherter Block: die rohe Kachel oder ein kleiner Baum um sie herum.</summary>
        Private Const MaxBlockBytes As Integer = TileBytes + 4096
        Friend Const MaxSide As Integer = 300_000

        Private Enum PixelModel
            Rgb
            Cmyk
            Mask
        End Enum

        Private NotInheritable Class ChannelGrid
            Public Columns As Integer
            Public Rows As Integer
            ''' <summary>Nothing heisst: jede Kachel kommt aus dem Original.</summary>
            Public Kinds As Byte()
            Public BlockNames As String()

            Public Function KindAt(column As Integer, row As Integer) As Integer
                Return If(Kinds Is Nothing, 5, Kinds(row * Columns + column))
            End Function
        End Class

        Private ReadOnly _container As AffinityContainer
        Private ReadOnly _bitmap As AffinityObject
        Private ReadOnly _model As PixelModel
        Private ReadOnly _sampleBytes As Integer
        Private ReadOnly _grids As ChannelGrid()
        Public ReadOnly Property Width As Integer
        Public ReadOnly Property Height As Integer

        Public ReadOnly Property IsCmyk As Boolean
            Get
                Return _model = PixelModel.Cmyk
            End Get
        End Property

        Public ReadOnly Property IsMask As Boolean
            Get
                Return _model = PixelModel.Mask
            End Get
        End Property

        ''' <summary>Ein Farbprofil an der Ebene selbst, sonst Nothing.</summary>
        Public ReadOnly Property ProfileBytes As Byte()
            Get
                If _model <> PixelModel.Rgb Then Return Nothing
                Return _bitmap.Child("Prof")?.Child("RGBP")?.Value(Of Byte())("Data")
            End Get
        End Property

        ''' <param name="bitmap">Das Objekt der Klasse "DyBm".</param>
        Public Sub New(container As AffinityContainer, bitmap As AffinityObject)
            If bitmap Is Nothing OrElse bitmap.Kind <> "DyBm" Then Throw Unsupported("bitmap class")
            _container = container
            _bitmap = bitmap
            Width = ReadSide("BmpW")
            Height = ReadSide("BmpH")
            Dim channelCount As Integer
            Dim format = bitmap.Value(Of Object)("Frmt")
            If TypeOf format IsNot AffinityChoice OrElse DirectCast(format, AffinityChoice).Revision <> 0 Then Throw Unsupported("pixel format")
            ' Nur was an Dateien nachgerechnet ist. Es gibt weitere (Grau, Lab, 32 Bit, Maske mit 16).
            Select Case DirectCast(format, AffinityChoice).Number
                Case 0 : channelCount = 4 : _sampleBytes = 1 : _model = PixelModel.Rgb
                Case 1 : channelCount = 4 : _sampleBytes = 2 : _model = PixelModel.Rgb
                Case 4 : channelCount = 5 : _sampleBytes = 1 : _model = PixelModel.Cmyk
                Case 6 : channelCount = 1 : _sampleBytes = 1 : _model = PixelModel.Mask
                Case Else : Throw Unsupported("pixel format")
            End Select
            ReDim _grids(channelCount - 1)
            For channel = 0 To channelCount - 1
                _grids(channel) = ReadGrid((channel + 1).ToString(Globalization.CultureInfo.InvariantCulture))
            Next
        End Sub

        Private Shared Function Unsupported(message As String) As AffinityUnsupportedException
            Return New AffinityUnsupportedException(AffinityGap.MissingLayer, message)
        End Function

        Private Function ReadSide(name As String) As Integer
            Dim side = _bitmap.Number(name, 0)
            If side < 1 Then Throw Unsupported("bitmap without area")
            If side > MaxSide Then Throw AffinityContainer.TooLarge("bitmap side")
            Return CInt(side)
        End Function

        Private Function ReadGrid(channel As String) As ChannelGrid
            Dim grid As New ChannelGrid()
            Dim neededColumns = CInt((CLng(Width) * _sampleBytes + TileSize - 1) \ TileSize)
            Dim neededRows = (Height + TileSize - 1) \ TileSize
            Dim columns = _bitmap.Number("TWi" & channel, neededColumns)
            Dim rows = _bitmap.Number("THi" & channel, neededRows)
            If columns < neededColumns OrElse rows < neededRows Then Throw AffinityContainer.Damaged("tile grid")
            If columns > 100_000 OrElse rows > 100_000 OrElse columns * rows > 16_000_000 Then Throw AffinityContainer.TooLarge("tile grid")
            grid.Columns = CInt(columns)
            grid.Rows = CInt(rows)

            Dim blocks = _bitmap.Value(Of List(Of Object))("Idx" & channel)
            Dim kinds = _bitmap.Value(Of List(Of Object))("Sta" & channel)
            If kinds Is Nothing Then
                If blocks IsNot Nothing AndAlso blocks.Count > 0 Then Throw AffinityContainer.Damaged("tiles without state")
                Return grid
            End If
            If kinds.Count <> grid.Columns * grid.Rows Then Throw AffinityContainer.Damaged("tile count")
            ReDim grid.Kinds(kinds.Count - 1)
            ReDim grid.BlockNames(kinds.Count - 1)
            Dim nextBlock = 0
            For i = 0 To kinds.Count - 1
                Dim kind = If(TypeOf kinds(i) Is Long, CLng(kinds(i)), -1L)
                Select Case kind
                    Case 0, 1, 2, 5
                    Case 4
                        Dim block = If(blocks IsNot Nothing AndAlso nextBlock < blocks.Count, TryCast(blocks(nextBlock), AffinityObject), Nothing)
                        Dim reference = block?.Value(Of AffinityReference)("Data")
                        If reference Is Nothing Then Throw AffinityContainer.Damaged("tile block")
                        grid.BlockNames(i) = reference.Name
                        nextBlock += 1
                    Case Else
                        Throw New AffinityFormatException(AffinityFormatException.FailureReason.UnknownVersion, "tile state")
                End Select
                grid.Kinds(i) = CByte(kind)
            Next
            If blocks IsNot Nothing AndAlso nextBlock <> blocks.Count Then Throw AffinityContainer.Damaged("tiles left over")
            Return grid
        End Function

        ''' <summary>Das belegte Rechteck: was die Datei nennt (<paramref name="stated"/>, links,
        ''' oben, rechts, unten), geschnitten mit den Kacheln, die ueberhaupt Deckung tragen. Leer,
        ''' wenn es nichts zu sehen gibt.</summary>
        Public Function OccupiedRect(stated As Double()) As SKRectI
            Dim alpha = _grids(_grids.Length - 1)
            Dim tileWidth = TileSize \ _sampleBytes
            Dim left = Integer.MaxValue, top = Integer.MaxValue, right = -1, bottom = -1
            For row = 0 To alpha.Rows - 1
                For column = 0 To alpha.Columns - 1
                    If alpha.KindAt(column, row) <= 1 Then Continue For
                    left = Math.Min(left, column)
                    right = Math.Max(right, column)
                    top = Math.Min(top, row)
                    bottom = Math.Max(bottom, row)
                Next
            Next
            If right < 0 Then Return SKRectI.Empty
            Dim x0 = CLng(left) * tileWidth, y0 = CLng(top) * TileSize
            Dim x1 = Math.Min(CLng(Width), (CLng(right) + 1) * tileWidth), y1 = Math.Min(CLng(Height), (CLng(bottom) + 1) * TileSize)
            If stated IsNot Nothing Then
                x0 = Math.Max(x0, CLng(Math.Floor(stated(0))))
                y0 = Math.Max(y0, CLng(Math.Floor(stated(1))))
                x1 = Math.Min(x1, CLng(Math.Ceiling(stated(2))))
                y1 = Math.Min(y1, CLng(Math.Ceiling(stated(3))))
            End If
            If x1 <= x0 OrElse y1 <= y0 Then Return SKRectI.Empty
            Return New SKRectI(CInt(x0), CInt(y0), CInt(x1), CInt(y1))
        End Function

        ''' <summary>Die Bildpunkte in diesem Rechteck: Rgba8888 mit geradem Alpha, eine Maske als
        ''' Alpha8. Besitz beim Aufrufer. 16 Bit werden auf 8 gebracht, wie bei einer Photoshop-Datei;
        ''' CMYK wird ebenso ohne Profil gemischt.</summary>
        Public Function Decode(area As SKRectI, cancellation As CancellationToken) As SKBitmap
            Dim original As SKBitmap = Nothing
            Dim result As New SKBitmap(New SKImageInfo(area.Width, area.Height,
                                                       If(IsMask, SKColorType.Alpha8, SKColorType.Rgba8888),
                                                       If(IsMask, SKAlphaType.Premul, SKAlphaType.Unpremul)))
            Try
                If result.GetPixels() = IntPtr.Zero Then Throw AffinityContainer.TooLarge("bitmap memory")
                If NeedsOriginal(area) Then original = DecodeOriginal()
                Dim tileWidth = TileSize \ _sampleBytes
                Dim firstColumn = area.Left \ tileWidth, lastColumn = (area.Right - 1) \ tileWidth
                Dim firstRow = area.Top \ TileSize, lastRow = (area.Bottom - 1) \ TileSize
                Dim columns = lastColumn - firstColumn + 1
                Dim target = result, source = original
                Try
                    Parallel.For(0, columns * (lastRow - firstRow + 1), New ParallelOptions With {.CancellationToken = cancellation},
                        Sub(index)
                            DecodeTile(firstColumn + index Mod columns, firstRow + index \ columns, area, target, source)
                        End Sub)
                Catch ex As AggregateException
                    ' Der erste Grund genuegt; die uebrigen Kacheln scheitern meist am selben.
                    Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions(0)).Throw()
                End Try
                Dim finished = result
                result = Nothing
                Return finished
            Finally
                original?.Dispose()
                result?.Dispose()
            End Try
        End Function

        ''' <summary>Kommt eine Kachel dieses Rechtecks aus dem eingesetzten Original? Dann dekodiert
        ''' <see cref="Decode"/> das Original GANZ, gleich wie klein das Rechteck ist.</summary>
        Friend Function NeedsOriginal(area As SKRectI) As Boolean
            Dim tileWidth = TileSize \ _sampleBytes
            For Each grid In _grids
                For row = area.Top \ TileSize To (area.Bottom - 1) \ TileSize
                    For column = area.Left \ tileWidth To (area.Right - 1) \ tileWidth
                        If grid.KindAt(column, row) = 5 Then Return True
                    Next
                Next
            Next
            Return False
        End Function

        ''' <summary>Das eingesetzte Originalbild in gerader RGBA-Form, ohne Farbwandlung. Nur fuer
        ''' RGB mit 8 Bit und nur in den Massen der Ebene; eine gedrehte Aufnahme ist nicht belegt.</summary>
        Private Function DecodeOriginal() As SKBitmap
            Dim reference = _bitmap.Value(Of AffinityReference)("Bckg")
            If reference Is Nothing OrElse _model <> PixelModel.Rgb OrElse _sampleBytes <> 1 OrElse
               Not _container.Contains(reference.Name) Then Throw Unsupported("original missing")
            Dim content = AffinityTreeReader.Read(_container.Read(reference.Name)).Value(Of Byte())("Data")
            If content Is Nothing Then Throw Unsupported("original missing")
            Using data = SKData.CreateCopy(content), codec = SKCodec.Create(data)
                If codec Is Nothing OrElse codec.Info.Width <> Width OrElse codec.Info.Height <> Height OrElse
                   codec.EncodedOrigin <> SKEncodedOrigin.TopLeft Then Throw Unsupported("original format")
                Dim decoded As New SKBitmap(New SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul))
                If decoded.GetPixels() = IntPtr.Zero OrElse codec.GetPixels(decoded.Info, decoded.GetPixels()) <> SKCodecResult.Success Then
                    decoded.Dispose()
                    Throw Unsupported("original format")
                End If
                Return decoded
            End Using
        End Function

        Private Sub DecodeTile(column As Integer, row As Integer, area As SKRectI, target As SKBitmap, original As SKBitmap)
            Dim tileWidth = TileSize \ _sampleBytes
            Dim tileLeft = column * tileWidth, tileTop = row * TileSize
            Dim planes(_grids.Length - 1)() As Byte
            Dim anyContent = False
            For channel = 0 To _grids.Length - 1
                planes(channel) = ReadPlane(_grids(channel), channel, column, row, tileLeft, tileTop, original)
                If channel = _grids.Length - 1 Then anyContent = planes(channel) IsNot Nothing
            Next
            ' Ohne Deckung bleibt die Kachel durchsichtig, auch wenn die Farbkanaele etwas tragen.
            If Not anyContent Then Return

            Dim x0 = Math.Max(area.Left, tileLeft), x1 = Math.Min(area.Right, tileLeft + tileWidth)
            Dim y0 = Math.Max(area.Top, tileTop), y1 = Math.Min(area.Bottom, tileTop + TileSize)
            Dim pixelBytes = If(IsMask, 1, 4)
            Dim line((x1 - x0) * pixelBytes - 1) As Byte
            Dim first = target.GetPixels()
            For y = y0 To y1 - 1
                Dim offset = (y - tileTop) * TileSize + (x0 - tileLeft) * _sampleBytes
                Select Case _model
                    Case PixelModel.Mask
                        Array.Copy(planes(0), offset, line, 0, line.Length)
                    Case PixelModel.Cmyk
                        FillCmykLine(planes, offset, line)
                    Case Else
                        For channel = 0 To 3
                            Dim plane = planes(channel)
                            If plane Is Nothing Then
                                For i = channel To line.Length - 1 Step 4
                                    line(i) = 0
                                Next
                            ElseIf _sampleBytes = 1 Then
                                For i = 0 To x1 - x0 - 1
                                    line(i * 4 + channel) = plane(offset + i)
                                Next
                            Else
                                For i = 0 To x1 - x0 - 1
                                    Dim sample = CInt(plane(offset + i * 2)) + (CInt(plane(offset + i * 2 + 1)) << 8)
                                    line(i * 4 + channel) = CByte((sample + 128) \ 257)
                                Next
                            End If
                        Next
                End Select
                Runtime.InteropServices.Marshal.Copy(line, 0, IntPtr.Add(first, (y - area.Top) * target.RowBytes + (x0 - area.Left) * pixelBytes), line.Length)
            Next
        End Sub

        ''' <summary>CMYK liegt hier gerade (255 = voller Farbauftrag).</summary>
        Private Shared Sub FillCmykLine(planes As Byte()(), offset As Integer, line As Byte())
            For i = 0 To line.Length \ 4 - 1
                Dim key = 255 - If(planes(3) Is Nothing, 0, planes(3)(offset + i))
                For channel = 0 To 2
                    Dim ink = If(planes(channel) Is Nothing, 0, planes(channel)(offset + i))
                    line(i * 4 + channel) = CByte((255 - ink) * key \ 255)
                Next
                line(i * 4 + 3) = planes(4)(offset + i)
            Next
        End Sub

        ''' <summary>Eine Kachel eines Kanals, 256 x 256 Byte; Nothing fuer eine leere.</summary>
        Private Function ReadPlane(grid As ChannelGrid, channel As Integer, column As Integer, row As Integer,
                                   tileLeft As Integer, tileTop As Integer, original As SKBitmap) As Byte()
            Select Case grid.KindAt(column, row)
                Case 0, 1
                    Return Nothing
                Case 2
                    Dim full(TileBytes - 1) As Byte
                    Array.Fill(full, CByte(255))
                    Return full
                Case 4
                    Dim content = _container.Read(grid.BlockNames(row * grid.Columns + column), MaxBlockBytes)
                    If content.Length <> TileBytes AndAlso AffinityTreeReader.IsTree(content) Then
                        For Each entry In AffinityTreeReader.Read(content).Fields.Values
                            content = TryCast(entry, Byte())
                            If content IsNot Nothing Then Exit For
                        Next
                    End If
                    If content Is Nothing OrElse content.Length <> TileBytes Then Throw AffinityContainer.Damaged("tile size")
                    Return content
                Case Else
                    Dim plane(TileBytes - 1) As Byte
                    Dim bytes = Math.Min(TileSize, Width - tileLeft)
                    If bytes <= 0 Then Return plane
                    Dim line(bytes * 4 - 1) As Byte
                    For y = 0 To Math.Min(TileSize, Height - tileTop) - 1
                        Runtime.InteropServices.Marshal.Copy(IntPtr.Add(original.GetPixels(), (tileTop + y) * original.RowBytes + tileLeft * 4), line, 0, line.Length)
                        For x = 0 To bytes - 1
                            plane(y * TileSize + x) = line(x * 4 + channel)
                        Next
                    Next
                    Return plane
            End Select
        End Function

    End Class

End Namespace
