Imports System
Imports System.Buffers
Imports System.Runtime.CompilerServices
Imports System.Runtime.InteropServices
Imports System.Runtime.Intrinsics
Imports System.Threading.Tasks
Imports SkiaSharp
Imports FloatLanes = System.Runtime.Intrinsics.Vector256(Of Single)

Namespace Services
    ''' <summary>Die Mischmethoden aus <see cref="PsdBlendModes"/> als Schleife mit Vektorbefehlen,
    ''' acht Bildpunkte je Schritt. Skia fuehrt dieselben Formeln auf dem Prozessor als Folge vieler
    ''' kleiner Stufen aus und braucht dafuer das Zehn- bis Vierzigfache.
    '''
    ''' DIE REIHENFOLGE DER RECHENSCHRITTE IST TEIL DES ERGEBNISSES. Sie entspricht dem Shader in
    ''' PsdBlendModes, damit das Bild Byte fuer Byte gleich bleibt: laden als Zahl mal 1/255, durch die
    ''' Deckung teilen, mischen, zusammensetzen, begrenzen, runden. Nur das Skalarprodukt der
    ''' Helligkeit rundet Skia je nach Befehlssatz verschieden (<see cref="SkiaFusesLuma"/>). Wer eine
    ''' Formel aendert, aendert beide Fassungen.</summary>
    Friend NotInheritable Class PsdBlendLoop
        Private Sub New()
        End Sub

        Private Enum Method
            LinearBurn
            VividLight
            LinearLight
            PinLight
            HardMix
            Subtract
            Divide
            LighterColor
            DarkerColor
        End Enum

        ''' <summary>Schaltet die Schleife ab; dann mischt wieder Skia. Nur fuer Pruefungen und
        ''' Messungen, die beide Fassungen vergleichen.</summary>
        Friend Shared Property Disabled As Boolean

        ''' <summary>Zeilen je Aufgabe beim Verteilen auf die Kerne.</summary>
        Private Const BandRows As Integer = 32

        ''' <summary>Darunter lohnt das Verteilen auf die Kerne nicht.</summary>
        Private Const ParallelMinimumPixels As Long = 65536

        Private Const Lanes As Integer = 8

        Private Shared Function TryResolveMethod(name As String, ByRef method As Method) As Boolean
            Select Case name
                Case "linearburn" : method = Method.LinearBurn
                Case "vividlight" : method = Method.VividLight
                Case "linearlight" : method = Method.LinearLight
                Case "pinlight" : method = Method.PinLight
                Case "hardmix" : method = Method.HardMix
                Case "subtract" : method = Method.Subtract
                Case "divide" : method = Method.Divide
                Case "lightercolor" : method = Method.LighterColor
                Case "darkercolor" : method = Method.DarkerColor
                Case Else : Return False
            End Select
            Return True
        End Function

        ''' <summary>Mischt <paramref name="layer"/> an ganzzahliger Stelle in das Ziel. Liefert False,
        ''' ohne etwas geaendert zu haben, wenn Methode, Format oder Farbraum hier nicht vorgesehen
        ''' sind; dann mischt der Aufrufer mit Skia.</summary>
        ''' <param name="methodName">Name wie in <see cref="PsdBlendModes.NameOfBlender"/>, klein geschrieben.</param>
        ''' <param name="opacity">Deckkraft des Stifts, 0 bis 1.</param>
        ''' <param name="clip">Bereich des Ziels, in den gezeichnet werden darf.</param>
        Friend Shared Function TryBlend(target As SKPixmap, layer As SKPixmap, methodName As String, opacity As Single,
                                        offsetX As Integer, offsetY As Integer, clip As SKRectI) As Boolean
            If Disabled OrElse target Is Nothing OrElse layer Is Nothing Then Return False
            ' Ohne Vektorbefehle waere die Schleife langsamer als Skia.
            If Not Vector128.IsHardwareAccelerated Then Return False
            Dim method As Method
            If Not TryResolveMethod(methodName, method) Then Return False
            If target.AlphaType <> SKAlphaType.Premul OrElse layer.AlphaType <> SKAlphaType.Premul Then Return False
            ' Mit Farbraum rechnet Skia beim Zeichnen um. Die Objektebenen tragen keinen.
            If target.ColorSpace IsNot Nothing OrElse layer.ColorSpace IsNot Nothing Then Return False
            Dim layerSwapped = layer.ColorType = SKColorType.Bgra8888
            If Not layerSwapped AndAlso layer.ColorType <> SKColorType.Rgba8888 Then Return False
            Dim targetSwapped = target.ColorType = SKColorType.Bgra8888
            Dim deep = target.ColorType = SKColorType.Rgba16161616
            If Not deep AndAlso Not targetSwapped AndAlso target.ColorType <> SKColorType.Rgba8888 Then Return False
            Dim targetPixels = target.GetPixels(), layerPixels = layer.GetPixels()
            If targetPixels = IntPtr.Zero OrElse layerPixels = IntPtr.Zero Then Return False

            Dim left = Math.Max(Math.Max(0, clip.Left), offsetX)
            Dim top = Math.Max(Math.Max(0, clip.Top), offsetY)
            Dim right = Math.Min(Math.Min(target.Width, clip.Right), offsetX + layer.Width)
            Dim bottom = Math.Min(Math.Min(target.Height, clip.Bottom), offsetY + layer.Height)
            If right <= left OrElse bottom <= top Then Return True

            Dim fusedLuma = (method = Method.LighterColor OrElse method = Method.DarkerColor) AndAlso SkiaFusesLuma()

            Dim count = right - left
            Dim targetStride = target.RowBytes, layerStride = layer.RowBytes
            Dim bands = (bottom - top + BandRows - 1) \ BandRows
            Dim blendBand =
                Sub(band As Integer)
                    ' Die Zeilen laufen ueber gemietete Felder, auf volle acht Punkte aufgerundet; die
                    ' Punkte dahinter sind leer und werden nicht zurueckgeschrieben.
                    Dim padded = ((count + Lanes - 1) \ Lanes) * Lanes
                    Dim layerRow As Integer() = Nothing, targetRow As Integer() = Nothing
                    Dim deepRow As Long() = Nothing
                    Try
                        layerRow = ArrayPool(Of Integer).Shared.Rent(padded)
                        If deep Then deepRow = ArrayPool(Of Long).Shared.Rent(padded) Else targetRow = ArrayPool(Of Integer).Shared.Rent(padded)
                        Array.Clear(layerRow, count, padded - count)
                        If deep Then Array.Clear(deepRow, count, padded - count) Else Array.Clear(targetRow, count, padded - count)
                        Dim firstRow = top + band * BandRows
                        For y = firstRow To Math.Min(bottom, firstRow + BandRows) - 1
                            Marshal.Copy(PixelAddress(layerPixels, y - offsetY, layerStride, left - offsetX, 4), layerRow, 0, count)
                            If deep Then
                                Dim address = PixelAddress(targetPixels, y, targetStride, left, 8)
                                Marshal.Copy(address, deepRow, 0, count)
                                If BlendDeepRow(layerRow, deepRow, count, method, fusedLuma, opacity, layerSwapped) Then
                                    Marshal.Copy(deepRow, 0, address, count)
                                End If
                            Else
                                Dim address = PixelAddress(targetPixels, y, targetStride, left, 4)
                                Marshal.Copy(address, targetRow, 0, count)
                                If BlendRow(layerRow, targetRow, count, method, fusedLuma, opacity, layerSwapped, targetSwapped) Then
                                    Marshal.Copy(targetRow, 0, address, count)
                                End If
                            End If
                        Next
                    Finally
                        If layerRow IsNot Nothing Then ArrayPool(Of Integer).Shared.Return(layerRow)
                        If targetRow IsNot Nothing Then ArrayPool(Of Integer).Shared.Return(targetRow)
                        If deepRow IsNot Nothing Then ArrayPool(Of Long).Shared.Return(deepRow)
                    End Try
                End Sub
            If bands > 1 AndAlso CLng(count) * (bottom - top) >= ParallelMinimumPixels Then
                Parallel.For(0, bands, blendBand)
            Else
                For band = 0 To bands - 1
                    blendBand(band)
                Next
            End If
            Return True
        End Function

        Private Shared Function PixelAddress(pixels As IntPtr, row As Integer, stride As Integer, column As Integer,
                                             bytesPerPixel As Integer) As IntPtr
            Return New IntPtr(pixels.ToInt64() + CLng(row) * stride + CLng(column) * bytesPerPixel)
        End Function

        ''' <summary>Eine Zeile mit 8 Bit je Kanal. Liefert False, wenn die Ebene dort leer ist und
        ''' sich nichts geaendert hat.</summary>
        Private Shared Function BlendRow(layerRow As Integer(), targetRow As Integer(), count As Integer, method As Method, fusedLuma As Boolean,
                                         opacity As Single, layerSwapped As Boolean, targetSwapped As Boolean) As Boolean
            Dim alphaMask = Vector256.Create(&HFF000000)
            Dim byteMask = Vector256.Create(255)
            Dim toUnit = Vector256.Create(1.0F / 255.0F)
            Dim fromUnit = Vector256.Create(255.0F)
            Dim scale = Vector256.Create(opacity)
            Dim scaled = opacity <> 1.0F
            Dim layerRed = If(layerSwapped, 16, 0), layerBlue = 16 - layerRed
            Dim targetRed = If(targetSwapped, 16, 0), targetBlue = 16 - targetRed
            Dim changed = False
            For x = 0 To count - 1 Step Lanes
                Dim s = Vector256.LoadUnsafe(layerRow(x))
                If Vector256.EqualsAll(Vector256.BitwiseAnd(s, alphaMask), Vector256(Of Integer).Zero) Then Continue For
                changed = True
                Dim sr = ByteLane(s, layerRed, byteMask, toUnit), sg = ByteLane(s, 8, byteMask, toUnit)
                Dim sb = ByteLane(s, layerBlue, byteMask, toUnit), sa = ByteLane(s, 24, byteMask, toUnit)
                If scaled Then
                    sr *= scale : sg *= scale : sb *= scale : sa *= scale
                End If
                Dim d = Vector256.LoadUnsafe(targetRow(x))
                Dim dr = ByteLane(d, targetRed, byteMask, toUnit), dg = ByteLane(d, 8, byteMask, toUnit)
                Dim db = ByteLane(d, targetBlue, byteMask, toUnit), da = ByteLane(d, 24, byteMask, toUnit)
                BlendLanes(method, fusedLuma, sr, sg, sb, sa, dr, dg, db, da)
                Dim result = Vector256.BitwiseOr(
                    Vector256.BitwiseOr(Vector256.ShiftLeft(Quantize(dr, fromUnit), targetRed), Vector256.ShiftLeft(Quantize(dg, fromUnit), 8)),
                    Vector256.BitwiseOr(Vector256.ShiftLeft(Quantize(db, fromUnit), targetBlue), Vector256.ShiftLeft(Quantize(da, fromUnit), 24)))
                Vector256.StoreUnsafe(result, targetRow(x))
            Next
            Return changed
        End Function

        ''' <summary>Eine Zeile auf ein Ziel mit 16 Bit je Kanal (Rot unten, Deckung oben).</summary>
        Private Shared Function BlendDeepRow(layerRow As Integer(), targetRow As Long(), count As Integer, method As Method, fusedLuma As Boolean,
                                             opacity As Single, layerSwapped As Boolean) As Boolean
            Dim alphaMask = Vector256.Create(&HFF000000)
            Dim byteMask = Vector256.Create(255)
            Dim toUnit = Vector256.Create(1.0F / 255.0F)
            Dim wordMask = Vector256.Create(65535L)
            Dim deepToUnit = Vector256.Create(1.0F / 65535.0F)
            Dim fromUnit = Vector256.Create(65535.0F)
            Dim scale = Vector256.Create(opacity)
            Dim scaled = opacity <> 1.0F
            Dim layerRed = If(layerSwapped, 16, 0), layerBlue = 16 - layerRed
            Dim changed = False
            For x = 0 To count - 1 Step Lanes
                Dim s = Vector256.LoadUnsafe(layerRow(x))
                If Vector256.EqualsAll(Vector256.BitwiseAnd(s, alphaMask), Vector256(Of Integer).Zero) Then Continue For
                changed = True
                Dim sr = ByteLane(s, layerRed, byteMask, toUnit), sg = ByteLane(s, 8, byteMask, toUnit)
                Dim sb = ByteLane(s, layerBlue, byteMask, toUnit), sa = ByteLane(s, 24, byteMask, toUnit)
                If scaled Then
                    sr *= scale : sg *= scale : sb *= scale : sa *= scale
                End If
                Dim low = Vector256.LoadUnsafe(targetRow(x)), high = Vector256.LoadUnsafe(targetRow(x + 4))
                Dim dr = WordLane(low, high, 0, wordMask, deepToUnit), dg = WordLane(low, high, 16, wordMask, deepToUnit)
                Dim db = WordLane(low, high, 32, wordMask, deepToUnit), da = WordLane(low, high, 48, wordMask, deepToUnit)
                BlendLanes(method, fusedLuma, sr, sg, sb, sa, dr, dg, db, da)
                Dim r = Quantize(dr, fromUnit), g = Quantize(dg, fromUnit), b = Quantize(db, fromUnit), a = Quantize(da, fromUnit)
                ' Rot und Gruen, Blau und Deckung je in ein 32-Bit-Wort, dann beide Haelften verweben.
                Dim rg = Vector256.BitwiseOr(r, Vector256.ShiftLeft(g, 16))
                Dim ba = Vector256.BitwiseOr(b, Vector256.ShiftLeft(a, 16))
                Dim rgMask = Vector256.Create(&HFFFFFFFFL)
                Vector256.StoreUnsafe(Vector256.BitwiseOr(Vector256.BitwiseAnd(Vector256.WidenLower(rg), rgMask),
                                                          Vector256.ShiftLeft(Vector256.WidenLower(ba), 32)), targetRow(x))
                Vector256.StoreUnsafe(Vector256.BitwiseOr(Vector256.BitwiseAnd(Vector256.WidenUpper(rg), rgMask),
                                                          Vector256.ShiftLeft(Vector256.WidenUpper(ba), 32)), targetRow(x + 4))
            Next
            Return changed
        End Function

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function ByteLane(pixels As Vector256(Of Integer), shift As Integer, mask As Vector256(Of Integer),
                                         toUnit As FloatLanes) As FloatLanes
            Return Vector256.ConvertToSingle(Vector256.BitwiseAnd(Vector256.ShiftRightLogical(pixels, shift), mask)) * toUnit
        End Function

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function WordLane(low As Vector256(Of Long), high As Vector256(Of Long), shift As Integer, mask As Vector256(Of Long),
                                         toUnit As FloatLanes) As FloatLanes
            Return Vector256.ConvertToSingle(Vector256.Narrow(Vector256.BitwiseAnd(Vector256.ShiftRightLogical(low, shift), mask),
                                                              Vector256.BitwiseAnd(Vector256.ShiftRightLogical(high, shift), mask))) * toUnit
        End Function

        ''' <summary>Begrenzt auf 0 bis 1 und rundet zur naechsten ganzen Stufe.</summary>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function Quantize(value As FloatLanes, fromUnit As FloatLanes) As Vector256(Of Integer)
            Return Vector256.ConvertToInt32(Vector256.Round(
                Vector256.Min(Vector256.Max(value, FloatLanes.Zero), FloatLanes.One) * fromUnit))
        End Function

        ''' <summary>Mischt acht Punkte; das Ziel kommt vormultipliziert herein und geht so hinaus.</summary>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Sub BlendLanes(method As Method, fusedLuma As Boolean, sr As FloatLanes, sg As FloatLanes, sb As FloatLanes, sa As FloatLanes,
                                      ByRef dr As FloatLanes, ByRef dg As FloatLanes, ByRef db As FloatLanes, ByRef da As FloatLanes)
            Dim zero = FloatLanes.Zero, one = FloatLanes.One
            Dim layerCovers = Vector256.GreaterThan(sa, zero), targetCovers = Vector256.GreaterThan(da, zero)
            Dim s0 = Vector256.ConditionalSelect(layerCovers, sr / sa, zero)
            Dim s1 = Vector256.ConditionalSelect(layerCovers, sg / sa, zero)
            Dim s2 = Vector256.ConditionalSelect(layerCovers, sb / sa, zero)
            Dim b0 = Vector256.ConditionalSelect(targetCovers, dr / da, zero)
            Dim b1 = Vector256.ConditionalSelect(targetCovers, dg / da, zero)
            Dim b2 = Vector256.ConditionalSelect(targetCovers, db / da, zero)
            Dim c0, c1, c2 As FloatLanes
            If method = Method.LighterColor OrElse method = Method.DarkerColor Then
                Dim layerLuma = Luma(s0, s1, s2, fusedLuma), targetLuma = Luma(b0, b1, b2, fusedLuma)
                Dim takeLayer = If(method = Method.LighterColor, Vector256.GreaterThan(layerLuma, targetLuma),
                                                                 Vector256.LessThan(layerLuma, targetLuma))
                c0 = Vector256.ConditionalSelect(takeLayer, s0, b0)
                c1 = Vector256.ConditionalSelect(takeLayer, s1, b1)
                c2 = Vector256.ConditionalSelect(takeLayer, s2, b2)
            Else
                c0 = BlendChannel(method, b0, s0)
                c1 = BlendChannel(method, b1, s1)
                c2 = BlendChannel(method, b2, s2)
            End If
            Dim layerOpen = one - sa, targetOpen = one - da
            dr = sr * targetOpen + dr * layerOpen + c0 * sa * da
            dg = sg * targetOpen + dg * layerOpen + c1 * sa * da
            db = sb * targetOpen + db * layerOpen + c2 * sa * da
            da = sa + da * layerOpen
        End Sub

        ''' <summary>Von hinten geklammert: bei zwei fast gleich hellen Farben entscheidet die letzte
        ''' Stelle, welche gewinnt.</summary>
        ''' <param name="fused">Produkt und Summe mit einmaligem Runden, siehe <see cref="SkiaFusesLuma"/>.</param>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function Luma(r As FloatLanes, g As FloatLanes, b As FloatLanes, fused As Boolean) As FloatLanes
            Dim blue = b * Vector256.Create(0.11F)
            If fused Then
                Return Vector256.FusedMultiplyAdd(r, Vector256.Create(0.3F), Vector256.FusedMultiplyAdd(g, Vector256.Create(0.59F), blue))
            End If
            Return r * Vector256.Create(0.3F) + (g * Vector256.Create(0.59F) + blue)
        End Function

        ''' <summary>Zieht Skia im Skalarprodukt Multiplikation und Addition gerade zusammen? Das haengt am
        ''' Prozessor und daran, ob Skia seine schnellen Befehle schon freigeschaltet hat; dieser Zustand
        ''' kann sich waehrend der Laufzeit aendern und laesst sich nicht abfragen. Deshalb mischt Skia vor
        ''' jeder Ebene einen einzelnen Punkt, bei dem beide Rundungen verschieden entscheiden: mit
        ''' einmaligem Runden gewinnt die gruene Ebene, sonst der blaue Grund.</summary>
        Private Shared Function SkiaFusesLuma() As Boolean
            Using target = New SKBitmap(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul),
                  layer = New SKBitmap(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul)
                target.Erase(New SKColor(0, 15, 255))
                layer.Erase(New SKColor(5, 60, 0))
                Using canvas = New SKCanvas(target), paint = New SKPaint With {.Blender = PsdBlendModes.GetBlender("lightercolor")}
                    canvas.DrawBitmap(layer, 0, 0, paint)
                End Using
                Return target.GetPixel(0, 0).Green = 60
            End Using
        End Function

        ''' <summary>Die Mischfunktion je Kanal auf geraden Farben: b der Grund, s die Ebene.</summary>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Private Shared Function BlendChannel(method As Method, b As FloatLanes, s As FloatLanes) As FloatLanes
            Dim zero = FloatLanes.Zero, one = FloatLanes.One
            Select Case method
                Case Method.LinearBurn
                    Return Vector256.Max(zero, b + s - one)
                Case Method.VividLight
                    Dim two = Vector256.Create(2.0F)
                    Dim burn = one - Vector256.Min(one, (one - b) / (two * s))
                    Dim dodge = Vector256.Min(one, b / (two * (one - s)))
                    Dim inner = Vector256.ConditionalSelect(Vector256.LessThan(s, Vector256.Create(0.5F)), burn, dodge)
                    Return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(s, zero), zero,
                                                       Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(s, one), one, inner))
                Case Method.LinearLight
                    Return Vector256.Min(Vector256.Max(b + Vector256.Create(2.0F) * s - one, zero), one)
                Case Method.PinLight
                    Dim doubled = Vector256.Create(2.0F) * s
                    Return Vector256.ConditionalSelect(Vector256.LessThan(s, Vector256.Create(0.5F)),
                                                       Vector256.Min(b, doubled), Vector256.Max(b, doubled - one))
                Case Method.HardMix
                    Dim inner = Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(b + s, one), one, zero)
                    Return Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(b, one), one,
                                                       Vector256.ConditionalSelect(Vector256.LessThanOrEqual(b, zero), zero, inner))
                Case Method.Subtract
                    Return Vector256.Max(zero, b - s)
                Case Else
                    Return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(s, zero), one, Vector256.Min(one, b / s))
            End Select
        End Function
    End Class
End Namespace
