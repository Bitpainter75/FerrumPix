Imports System
Imports Avalonia

Namespace Controls

    ''' <summary>Was ein Zug am Zuschnitt-Rahmen bewegt: nichts, einen neuen Rahmen, den ganzen Rahmen,
    ''' eine Kante oder eine Ecke.</summary>
    Public Enum CropDragMode
        None
        NewSelection
        Move
        Left
        Top
        Right
        Bottom
        TopLeft
        TopRight
        BottomLeft
        BottomRight
    End Enum

    ''' <summary>
    ''' Die Rechnung des Zuschnitt-Rahmens (Controls/CropFrame): Treffer an Griffen und Kanten, der Zug
    ''' an Kante, Ecke oder ganzem Rahmen samt gehaltenem Seitenverhaeltnis und die vier abgedunkelten
    ''' Flaechen ausserhalb. Alles in Punkten der Flaeche, auf der Rahmen und Bild liegen. Geteilt vom
    ''' Werkzeug Zuschneiden des Editors und vom Zuschnitt der Arbeitsflaeche zum Zusammenfuegen, damit
    ''' sich beide Rahmen gleich anfassen.
    ''' </summary>
    Public NotInheritable Class CropFrameDrag

        Private Sub New()
        End Sub

        ''' <summary>Fangbreite eines Zuschneidegriffs in Anzeigepunkten, gemessen ab der Kante, an der
        ''' er sitzt, nach BEIDEN Seiten. Fest am Bildschirm, unabhaengig von Zoom und Rahmengroesse.</summary>
        Public Const HandleReach As Double = 20

        ''' <summary>Das Rechteck, an dessen Kanten die Griffe des Zuschneiderahmens sitzen. Bei einem
        ''' normalen Rahmen ist es der Rahmen selbst. Ist eine Seite am Bildschirm kuerzer als drei
        ''' Griffbreiten, ruecken die beiden Griffe dieser Achse um den fehlenden Rest symmetrisch nach
        ''' aussen: der Rahmen bleibt genau (auch bei einem Bildpunkt), die Griffe ueberlappen weder
        ''' einander noch den Rahmen, und dazwischen bleibt eine Griffbreite als Verschiebezone, die
        ''' den Rahmen umschliesst. Die Griffe sind unsichtbare Fangzonen; wer ihre Lage braucht
        ''' (Trefferpruefung, kuenftig eine Zeichnung), nimmt diese eine Funktion.</summary>
        Public Shared Function HandleFrame(rect As Rect) As Rect
            Return HandleFrameAround(rect, HandleReach * 3.0)
        End Function

        ''' <summary>Die gemeinsame Rechnung hinter <see cref="HandleFrame"/> und dem Griffrahmen der
        ''' Objekte im Editor: ist eine Seite kuerzer als <paramref name="minimumSide"/>, wird das
        ''' Rechteck auf dieser Achse symmetrisch um den Mittelpunkt auf genau diese Laenge erweitert,
        ''' sonst bleibt es, wie es ist. Der Rahmen selbst bleibt dabei genau; nur die Griffe, die an
        ''' den Kanten des Ergebnisses sitzen, ruecken nach aussen.</summary>
        Public Shared Function HandleFrameAround(rect As Rect, minimumSide As Double) As Rect
            Dim extraX = Math.Max(0, minimumSide - rect.Width) / 2.0
            Dim extraY = Math.Max(0, minimumSide - rect.Height) / 2.0
            Return New Rect(rect.Left - extraX, rect.Top - extraY,
                            rect.Width + extraX * 2.0, rect.Height + extraY * 2.0)
        End Function

        ''' <summary>Was ein Druck an <paramref name="point"/> am Rahmen <paramref name="rect"/> fasst.
        ''' Reine Rechnung auf <see cref="HandleFrame"/>; gezogen wird danach immer an der ECHTEN Kante,
        ''' um den Weg des Zeigers (<see cref="DragRect"/>), so dass ein nach aussen gerueckter Griff
        ''' dieselbe Kante bewegt.</summary>
        Public Shared Function HitTest(rect As Rect, point As Point) As CropDragMode
            If rect.Width <= 0 OrElse rect.Height <= 0 Then Return CropDragMode.None
            Dim frame = HandleFrame(rect)
            ' Das Vorab-Tor muss mindestens so weit reichen wie die Griffzone selbst, sonst schneidet
            ' es sie an: mit 18 gegen 20 war ein Punkt 19 px ausserhalb einer Ecke bereits draussen,
            ' obwohl die Eckpruefung darunter ihn angenommen haette.
            Dim hitRect = frame.Inflate(HandleReach)
            If Not hitRect.Contains(point) Then Return CropDragMode.None

            Dim nearLeft = Math.Abs(point.X - frame.Left) <= HandleReach
            Dim nearRight = Math.Abs(point.X - frame.Right) <= HandleReach
            Dim nearTop = Math.Abs(point.Y - frame.Top) <= HandleReach
            Dim nearBottom = Math.Abs(point.Y - frame.Bottom) <= HandleReach

            If nearLeft AndAlso nearTop Then Return CropDragMode.TopLeft
            If nearRight AndAlso nearTop Then Return CropDragMode.TopRight
            If nearLeft AndAlso nearBottom Then Return CropDragMode.BottomLeft
            If nearRight AndAlso nearBottom Then Return CropDragMode.BottomRight
            If nearLeft Then Return CropDragMode.Left
            If nearRight Then Return CropDragMode.Right
            If nearTop Then Return CropDragMode.Top
            If nearBottom Then Return CropDragMode.Bottom
            If Not frame.Contains(point) Then Return CropDragMode.None
            Return CropDragMode.Move
        End Function

        ''' <summary>Ein Bildpunkt des angezeigten Bildes in Punkten der Flaeche, je Achse:
        ''' <paramref name="imageRect"/> zeigt ein Bild von <paramref name="pixelsX"/> mal
        ''' <paramref name="pixelsY"/> Bildpunkten. Ohne bekannte Groesse ein Punkt. Die Untergrenze des
        ''' Rahmens an den Griffen.</summary>
        Public Shared Function OnePixelOnScreen(imageRect As Rect, pixelsX As Integer, pixelsY As Integer) As Size
            Return New Size(If(pixelsX > 0, imageRect.Width / pixelsX, 1.0),
                            If(pixelsY > 0, imageRect.Height / pixelsY, 1.0))
        End Function

        ''' <summary>Der Rahmen nach einem Zug um <paramref name="dx"/>, <paramref name="dy"/> an
        ''' <paramref name="mode"/>, ausgehend von <paramref name="initial"/> und begrenzt auf
        ''' <paramref name="imageRect"/>. Ein Griff laesst mindestens <paramref name="onePixel"/> stehen,
        ''' einen Bildpunkt in Punkten der Flaeche (<see cref="OnePixelOnScreen"/>), keine feste Zahl von
        ''' Anzeigepunkten. Mit <paramref name="keepAspect"/> (SHIFT oder STRG) bleibt das
        ''' Seitenverhaeltnis des Ausgangsrechtecks, mit <paramref name="lockedRatio"/> &gt; 0 gilt dieses
        ''' Verhaeltnis fuer jeden Zug. Nicht fuer <see cref="CropDragMode.NewSelection"/>.</summary>
        Public Shared Function DragRect(mode As CropDragMode, initial As Rect, dx As Double, dy As Double, imageRect As Rect,
                                        onePixel As Size,
                                        Optional keepAspect As Boolean = False, Optional lockedRatio As Double = 0) As Rect
            Dim minWidth = onePixel.Width
            Dim minHeight = onePixel.Height
            Dim left = initial.Left
            Dim top = initial.Top
            Dim right = initial.Right
            Dim bottom = initial.Bottom

            Select Case mode
                Case CropDragMode.Move
                    Dim width = initial.Width
                    Dim height = initial.Height
                    left = Math.Max(imageRect.Left, Math.Min(imageRect.Right - width, left + dx))
                    top = Math.Max(imageRect.Top, Math.Min(imageRect.Bottom - height, top + dy))
                    right = left + width
                    bottom = top + height
                Case CropDragMode.Left, CropDragMode.TopLeft, CropDragMode.BottomLeft
                    left = Math.Max(imageRect.Left, Math.Min(right - minWidth, left + dx))
                Case CropDragMode.Right, CropDragMode.TopRight, CropDragMode.BottomRight
                    right = Math.Min(imageRect.Right, Math.Max(left + minWidth, right + dx))
            End Select

            Select Case mode
                Case CropDragMode.Top, CropDragMode.TopLeft, CropDragMode.TopRight
                    top = Math.Max(imageRect.Top, Math.Min(bottom - minHeight, top + dy))
                Case CropDragMode.Bottom, CropDragMode.BottomLeft, CropDragMode.BottomRight
                    bottom = Math.Min(imageRect.Bottom, Math.Max(top + minHeight, bottom + dy))
            End Select

            ' Umschalt oder Strg: das Seitenverhaeltnis des Ausgangsrechtecks halten. Erst hier,
            ' nach dem gewoehnlichen Klemmen - so gilt die Bildkante weiter, nur eben ohne das
            ' Verhaeltnis zu verziehen. Eine eingerastete Vorgabe gilt auch ohne Taste und geht
            ' vor dem Verhaeltnis des Ausgangsrechtecks.
            If mode <> CropDragMode.Move AndAlso (keepAspect OrElse lockedRatio > 0) Then
                KeepAspectRatio(mode, initial, imageRect, lockedRatio, left, top, right, bottom)
            End If
            Return New Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top))
        End Function

        ''' <summary>Zieht ein Zuschnitt-Rechteck auf das Seitenverhaeltnis des Ausgangsrechtecks
        ''' zurueck - fuer das Ziehen mit gedrueckter Umschalt- oder Strg-Taste.
        '''
        ''' Fest bleibt die Stelle, an der man NICHT zieht: bei einer Ecke die gegenueberliegende,
        ''' bei einer Kante die gegenueberliegende Kante samt Mitte der anderen Achse. Nur so folgt
        ''' das Rechteck dem Zeiger, statt unter ihm wegzuwandern.
        '''
        ''' Passt das Ergebnis nicht mehr ins Bild, wird es um den festen Punkt herum verkleinert,
        ''' bis es passt - abschneiden wuerde das Seitenverhaeltnis wieder zerstoeren, und genau das
        ''' sollte die Taste ja verhindern.</summary>
        ''' <param name="target">Das Verhaeltnis Breite zu Hoehe, das gelten soll. 0 heisst: das des
        ''' Ausgangsrechtecks (SHIFT oder STRG ohne eingerastete Vorgabe).</param>
        Public Shared Sub KeepAspectRatio(mode As CropDragMode, initial As Rect,
                                          imageRect As Rect, target As Double,
                                          ByRef left As Double, ByRef top As Double,
                                          ByRef right As Double, ByRef bottom As Double)
            If target <= 0 Then
                If initial.Width <= 0 OrElse initial.Height <= 0 Then Return
                target = initial.Width / initial.Height
            End If
            If target <= 0 Then Return

            Dim width = right - left, height = bottom - top
            If width <= 0 OrElse height <= 0 Then Return

            ' Welche Achse fuehrt? Bei einer Kante die, an der gezogen wird; bei einer Ecke die mit
            ' der groesseren Aenderung - sonst sprang das Rechteck, sobald man schraeg zieht.
            Dim widthLeads As Boolean
            Select Case mode
                Case CropDragMode.Left, CropDragMode.Right
                    widthLeads = True
                Case CropDragMode.Top, CropDragMode.Bottom
                    widthLeads = False
                Case Else
                    widthLeads = Math.Abs(width - initial.Width) >= Math.Abs(height - initial.Height)
            End Select

            If widthLeads Then
                height = width / target
            Else
                width = height * target
            End If

            ' Der feste Punkt.
            Dim anchorX As Double, anchorY As Double
            Select Case mode
                Case CropDragMode.Left, CropDragMode.TopLeft, CropDragMode.BottomLeft
                    anchorX = initial.Right
                Case CropDragMode.Right, CropDragMode.TopRight, CropDragMode.BottomRight
                    anchorX = initial.Left
                Case Else
                    anchorX = initial.Left + initial.Width / 2.0
            End Select
            Select Case mode
                Case CropDragMode.Top, CropDragMode.TopLeft, CropDragMode.TopRight
                    anchorY = initial.Bottom
                Case CropDragMode.Bottom, CropDragMode.BottomLeft, CropDragMode.BottomRight
                    anchorY = initial.Top
                Case Else
                    anchorY = initial.Top + initial.Height / 2.0
            End Select

            Dim toLeft = (mode = CropDragMode.Left OrElse mode = CropDragMode.TopLeft OrElse
                          mode = CropDragMode.BottomLeft)
            Dim toRight = (mode = CropDragMode.Right OrElse mode = CropDragMode.TopRight OrElse
                           mode = CropDragMode.BottomRight)
            Dim toTop = (mode = CropDragMode.Top OrElse mode = CropDragMode.TopLeft OrElse
                         mode = CropDragMode.TopRight)
            Dim toBottom = (mode = CropDragMode.Bottom OrElse mode = CropDragMode.BottomLeft OrElse
                            mode = CropDragMode.BottomRight)

            ' Wie weit reicht das Rechteck vom festen Punkt aus hoechstens ins Bild?
            Dim roomX = If(toLeft, anchorX - imageRect.Left,
                        If(toRight, imageRect.Right - anchorX,
                           Math.Min(anchorX - imageRect.Left, imageRect.Right - anchorX) * 2.0))
            Dim roomY = If(toTop, anchorY - imageRect.Top,
                        If(toBottom, imageRect.Bottom - anchorY,
                           Math.Min(anchorY - imageRect.Top, imageRect.Bottom - anchorY) * 2.0))
            If roomX > 0 AndAlso width > roomX Then
                width = roomX
                height = width / target
            End If
            If roomY > 0 AndAlso height > roomY Then
                height = roomY
                width = height * target
            End If
            ' Keine feste Mindestgroesse in Anzeigepunkten: die Untergrenze von einem Bildpunkt
            ' ziehen DragRect, die Uebergabe ans ViewModel und das ViewModel.
            If width <= 0 OrElse height <= 0 Then Return

            If toLeft Then
                right = anchorX : left = anchorX - width
            ElseIf toRight Then
                left = anchorX : right = anchorX + width
            Else
                left = anchorX - width / 2.0 : right = anchorX + width / 2.0
            End If
            If toTop Then
                bottom = anchorY : top = anchorY - height
            ElseIf toBottom Then
                top = anchorY : bottom = anchorY + height
            Else
                top = anchorY - height / 2.0 : bottom = anchorY + height / 2.0
            End If
        End Sub

        ''' <summary>Die vier Flaechen ausserhalb des Rahmens innerhalb des Bildes, in der Reihenfolge
        ''' oben, unten, links, rechts; sie fallen beim Zuschneiden weg und werden abgedunkelt.</summary>
        Public Shared Function ShadeRects(imageRect As Rect, cropRect As Rect) As Rect()
            Dim left = Math.Max(imageRect.Left, Math.Min(imageRect.Right, cropRect.Left))
            Dim top = Math.Max(imageRect.Top, Math.Min(imageRect.Bottom, cropRect.Top))
            Dim right = Math.Max(left, Math.Min(imageRect.Right, cropRect.Right))
            Dim bottom = Math.Max(top, Math.Min(imageRect.Bottom, cropRect.Bottom))
            Return {
                New Rect(imageRect.Left, imageRect.Top, imageRect.Width, Math.Max(0, top - imageRect.Top)),
                New Rect(imageRect.Left, bottom, imageRect.Width, Math.Max(0, imageRect.Bottom - bottom)),
                New Rect(imageRect.Left, top, Math.Max(0, left - imageRect.Left), Math.Max(0, bottom - top)),
                New Rect(right, top, Math.Max(0, imageRect.Right - right), Math.Max(0, bottom - top))}
        End Function

    End Class

End Namespace
