Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>
    ''' Ein Text ohne festen Rahmen aus einer Affinity-Datei (Klasse "TxtA"): liest Wortlaut, Schrift
    ''' und Satz, entscheidet, ob ein Textobjekt ihn treu traegt, und setzt ihn sonst selbst als Bild.
    ''' Anders als eine Photoshop-Datei traegt die Datei KEIN Bild der Textebene.
    '''
    ''' OB WIR GLEICH SETZEN, LAESST SICH NACHRECHNEN: die Datei nennt die Breite der laengsten Zeile
    ''' und die Hoehe aller Zeilen (Rahmen "FrmB"), so wie das Programm sie gesetzt hat. Treffen
    ''' unsere Masse sie, sind Schrift, Laufweite und Zeilenabstand dieselben. Treffen sie sie nicht
    ''' (Ersatzschrift, unbekanntes Merkmal), kommt der Text als Bild und wird als unsicher gezaehlt.
    '''
    ''' Zeilenabstand: der groesste Grad der Zeile mal Faktor des Absatzes; steht der Absatz auf
    ''' "Vorgabe" (Art 0), kommt die Zeilenluecke der Schrift (Tabelle hhea) dazu. An Arial, Arial
    ''' Black, Segoe Print und Segoe UI auf unter ein Promille nachgerechnet.
    ''' </summary>
    Friend NotInheritable Class AffinityTextLayer

        Private Const ParagraphEnd As Char = ChrW(&H2029)
        Private Const LineEnd As Char = ChrW(&H2028)
        Private Const MaxCharacters As Integer = 200_000

        ''' <summary>Ein Lauf gleicher Zeichenattribute.</summary>
        Private NotInheritable Class CharacterStyle
            Public Family As String = ""
            Public Weight As Integer
            Public Italic As Boolean
            Public Size As Double
            ''' <summary>Laufweite als Anteil des Grads.</summary>
            Public Tracking As Double
            Public StretchX As Double = 1
            Public StretchY As Double = 1
            ''' <summary>Nothing: Verlauf oder keine Fuellung.</summary>
            Public Color As SKColor?
            ''' <summary>Ein Attribut, dessen Wirkung nicht bekannt ist, oder eine Kontur.</summary>
            Public HasUnknown As Boolean
            Public HasStroke As Boolean
            Public FixedLeading As Double
            Public Typeface As SKTypeface
            Public IsFontMissing As Boolean

            Public Function WithTypeface(replacement As SKTypeface) As CharacterStyle
                Dim copy = DirectCast(MemberwiseClone(), CharacterStyle)
                If replacement IsNot Nothing Then copy.Typeface = replacement
                Return copy
            End Function

            Public Function LooksLike(other As CharacterStyle) As Boolean
                Return Family = other.Family AndAlso Weight = other.Weight AndAlso Italic = other.Italic AndAlso
                       Math.Abs(Size - other.Size) < 0.01 AndAlso Math.Abs(Tracking - other.Tracking) < 0.0001 AndAlso
                       Math.Abs(StretchX - other.StretchX) < 0.001 AndAlso Math.Abs(StretchY - other.StretchY) < 0.001 AndAlso
                       Nullable.Equals(Color, other.Color)
            End Function
        End Class

        Private NotInheritable Class ParagraphStyle
            Public Alignment As Integer
            Public LineFactor As Double = 1
            Public IsFactorExact As Boolean
            Public SpaceBefore As Double
            Public SpaceAfter As Double
            ''' <summary>Einzug der ersten Zeile; der der uebrigen ist nicht belegt.</summary>
            Public FirstIndent As Double
            Public OtherIndent As Double
            Public HasUnknown As Boolean
        End Class

        Private NotInheritable Class TextLine
            Public ReadOnly Pieces As New List(Of (Text As String, Style As CharacterStyle))()
            Public Paragraph As ParagraphStyle
            Public Leading As Double
            ''' <summary>Grundlinie unter der ersten.</summary>
            Public Baseline As Double
            ''' <summary>Samt Einzug.</summary>
            Public Width As Double
            Public Indent As Double
            Public TallestStyle As CharacterStyle
        End Class

        Private ReadOnly _lines As New List(Of TextLine)()
        Private ReadOnly _frame As Double()
        Private ReadOnly _ascent As Double
        Private ReadOnly _content As String

        ''' <summary>Nichts zu zeichnen (nur Leerraum).</summary>
        Public ReadOnly Property IsBlank As Boolean
        ''' <summary>Der Satz weicht womoeglich ab, siehe oben.</summary>
        Public ReadOnly Property IsUncertain As Boolean
            Get
                Return UncertainReason.Length > 0
            End Get
        End Property
        ''' <summary>Der erste Grund dafuer, fuers Protokoll. Nennt nie den Wortlaut.</summary>
        Public Property UncertainReason As String = ""

        Private Sub MarkUncertain(reason As String)
            If UncertainReason.Length = 0 Then UncertainReason = reason
        End Sub

        ''' <summary>Ein Teil laesst sich nicht zeichnen (Verlauf im Text, Kontur).</summary>
        Public Property HasUnsupportedLook As Boolean
        Public ReadOnly Property HasMissingFont As Boolean
            Get
                Return UsedStyles().Any(Function(s) s.IsFontMissing)
            End Get
        End Property

        Private Function UsedStyles() As IEnumerable(Of CharacterStyle)
            Return _lines.SelectMany(Function(l) l.Pieces).Where(Function(p) Not String.IsNullOrWhiteSpace(p.Text)).Select(Function(p) p.Style)
        End Function

        ''' <param name="readColor">Die Farbe aus einem Farbobjekt; wirft, wenn sie unbekannt ist.</param>
        Public Sub New(node As AffinityObject, readColor As Func(Of AffinityObject, SKColor))
            Dim blocks = node.Child("StSt")?.Children("Blok")
            Dim frameNode = node.Child("TxtH")
            If blocks Is Nothing OrElse blocks.Count <> 1 OrElse frameNode Is Nothing Then Throw Missing("text structure")
            _frame = frameNode.Vector("FrmB", 4)
            _ascent = frameNode.Number("ArtV", Double.NaN)
            Dim raw = blocks(0).Child("Glyp")?.Value(Of String)("Utf8")
            Dim characterRuns = blocks(0).Child("GAtt")?.Children("Runs")
            Dim paragraphRuns = blocks(0).Child("PAtt")?.Children("Runs")
            If _frame Is Nothing OrElse Not Double.IsFinite(_ascent) OrElse raw Is Nothing OrElse
               characterRuns Is Nothing OrElse paragraphRuns Is Nothing Then Throw Missing("text structure")
            If raw.Length > MaxCharacters Then Throw AffinityContainer.TooLarge("text length")

            ' Die Laeufe zaehlen Zeichen des ganzen Wortlauts, samt der Null am Ende. Ab der zweiten
            ' Ebene des Zeichensatzes ist nicht belegt, ob ein Zeichen einfach oder doppelt zaehlt.
            If raw.Any(Function(c) Char.IsSurrogate(c)) Then MarkUncertain("surrogates")
            Dim text = raw.TrimEnd(ChrW(0))
            Dim styles = ExpandRuns(characterRuns, raw.Length, Function(item) ReadCharacterStyle(item, readColor))
            Dim paragraphs = ExpandRuns(paragraphRuns, raw.Length, AddressOf ReadParagraphStyle)
            BuildLines(text, styles, paragraphs)
            IsBlank = Not UsedStyles().Any()
            If IsBlank Then Return
            _content = String.Join(vbLf, _lines.Select(Function(l) String.Concat(l.Pieces.Select(Function(p) p.Text)))).TrimEnd(vbLf(0))
            MeasureLines()
            CheckAgainstFrame()
            If UsedStyles().Any(Function(s) s.HasStroke OrElse Not s.Color.HasValue) Then HasUnsupportedLook = True
        End Sub

        Private Shared Function Missing(message As String) As AffinityUnsupportedException
            Return New AffinityUnsupportedException(AffinityGap.MissingLayer, message)
        End Function

        ''' <summary>Legt die Laeufe auf die einzelnen Zeichen um. Ein Lauf nennt nur sein Ende.</summary>
        Private Shared Function ExpandRuns(Of T)(runs As List(Of AffinityObject), length As Integer, read As Func(Of AffinityObject, T)) As T()
            Dim result(Math.Max(0, length - 1)) As T
            Dim position = 0
            For Each run In runs
                Dim item = run.Child("Item")
                Dim endIndex = run.Number("Indx", -1)
                If item Is Nothing OrElse endIndex < position Then Throw Missing("text run")
                Dim style = read(item)
                While position < endIndex AndAlso position < length
                    result(position) = style
                    position += 1
                End While
            Next
            If position < length OrElse length = 0 Then Throw Missing("text run")
            Return result
        End Function

        Private Shared Function NumberAt(values As List(Of Object), index As Integer, Optional fallback As Double = 0) As Double
            If values Is Nothing OrElse index >= values.Count Then Return fallback
            If TypeOf values(index) Is Double Then Return CDbl(values(index))
            If TypeOf values(index) Is Long Then Return CDbl(CLng(values(index)))
            Return fallback
        End Function

        Private Shared Function ReadCharacterStyle(item As AffinityObject, readColor As Func(Of AffinityObject, SKColor)) As CharacterStyle
            Dim numbers = item.Value(Of List(Of Object))("Doub")
            Dim integers = item.Value(Of List(Of Object))("Ints")
            Dim fontNode = item.Child("DFnt")
            Dim looks = item.Children("Objs")
            If numbers Is Nothing OrElse fontNode Is Nothing OrElse looks.Count = 0 Then Throw Missing("text style")
            Dim style As New CharacterStyle With {
                .Family = If(fontNode.Value(Of String)("Famy"), ""),
                .Weight = CInt(Math.Clamp(fontNode.Number("Wegt", 400), 1, 1000)),
                .Italic = fontNode.Flag("Ital", False),
                .Size = NumberAt(numbers, 0),
                .Tracking = NumberAt(numbers, 4),
                .StretchX = NumberAt(numbers, 10, 1),
                .StretchY = NumberAt(numbers, 11, 1),
                .FixedLeading = If(NumberAt(integers, 4) = 1, NumberAt(numbers, 13), 0)}
            If Not (style.Size > 0 AndAlso style.Size < 1_000_000 AndAlso style.StretchX > 0.001 AndAlso style.StretchX < 1000 AndAlso
                    style.StretchY > 0.001 AndAlso style.StretchY < 1000 AndAlso Math.Abs(style.Tracking) < 100) Then Throw Missing("text size")
            ' Attribute, die nur mit ihrer Vorgabe gesehen sind: ein anderer Wert hiesse raten.
            For Each index In {1, 2, 3, 5, 7, 8, 9, 12}
                If NumberAt(numbers, index) <> 0 Then style.HasUnknown = True
            Next
            For Each index In {0, 1, 2, 3, 7, 8}
                If NumberAt(integers, index) <> 0 Then style.HasUnknown = True
            Next
            For Each index In {5, 6}
                If NumberAt(integers, index, -1) <> -1 Then style.HasUnknown = True
            Next
            If NumberAt(integers, 4) <> 0 AndAlso NumberAt(integers, 4) <> 1 Then style.HasUnknown = True

            Dim fill = looks(0).Child("FDeF")
            If fill IsNot Nothing AndAlso fill.Kind = "FilS" Then style.Color = readColor(fill.Child("Colr"))
            ' Danach die Farbe der Kontur und ihre Linie, dann Hintergrund und Unterstreichung.
            Dim line = looks.FirstOrDefault(Function(l) l.Kind = "LDsc")?.Child("LDeL")
            For i = 1 To looks.Count - 1
                Dim other = looks(i).Child("FDeF")
                If other Is Nothing OrElse other.Kind = "FilN" Then Continue For
                If i = 1 AndAlso Not AffinityShapeLayer.IsVisibleLine(line) Then Continue For
                style.HasStroke = True
            Next
            ResolveTypeface(style)
            Return style
        End Function

        Private Shared Function ReadParagraphStyle(item As AffinityObject) As ParagraphStyle
            Dim numbers = item.Value(Of List(Of Object))("Doub")
            Dim integers = item.Value(Of List(Of Object))("Ints")
            If numbers Is Nothing OrElse integers Is Nothing Then Throw Missing("paragraph style")
            Dim style As New ParagraphStyle With {
                .Alignment = CInt(Math.Clamp(NumberAt(integers, 0), 0, 99)),
                .LineFactor = NumberAt(numbers, 0, 1),
                .IsFactorExact = NumberAt(integers, 1) = 1,
                .SpaceBefore = NumberAt(numbers, 5),
                .SpaceAfter = NumberAt(numbers, 6),
                .FirstIndent = NumberAt(numbers, 4),
                .OtherIndent = NumberAt(numbers, 2)}
            For Each index In {1, 3, 5}
                If NumberAt(numbers, index) <> 0 Then style.HasUnknown = True
            Next
            If NumberAt(integers, 1) > 1 OrElse style.Alignment > 2 OrElse Not (style.LineFactor > 0 AndAlso style.LineFactor < 100) Then style.HasUnknown = True
            Return style
        End Function

        ''' <summary>Der Schnitt auf diesem Rechner. Als fehlend gilt nur die ganze Familie. Ob es
        ''' der richtige Schnitt ist, sagt nicht seine Staerke (Arial Black nennt sich hier 400 und in
        ''' der Schrift 900), sondern seine Breite, siehe <see cref="CheckAgainstFrame"/>.</summary>
        Private Shared Sub ResolveTypeface(style As CharacterStyle)
            style.IsFontMissing = PsdImportService.FindInstalledFamily(style.Family, isPostScriptName:=False) Is Nothing
            style.Typeface = ImageProcessor.ResolveTypeface(style.Family, style.Weight >= 600, style.Italic)
            If style.IsFontMissing OrElse FontLibraryService.Contains(style.Family) OrElse style.Weight = 400 OrElse style.Weight = 700 Then Return
            Dim exact = SKFontManager.Default.MatchFamily(style.Family, New SKFontStyle(style.Weight, CInt(SKFontStyleWidth.Normal), If(style.Italic, SKFontStyleSlant.Italic, SKFontStyleSlant.Upright)))
            If exact IsNot Nothing AndAlso Math.Abs(exact.FontWeight - style.Weight) <= 20 Then style.Typeface = exact
        End Sub

        Private Sub BuildLines(text As String, styles As CharacterStyle(), paragraphs As ParagraphStyle())
            Dim start = 0
            For i = 0 To text.Length
                Dim atEnd = i = text.Length
                If Not atEnd AndAlso text(i) <> ParagraphEnd AndAlso text(i) <> LineEnd AndAlso text(i) <> vbLf(0) Then Continue For
                Dim terminator = Math.Min(i, styles.Length - 1)
                Dim line As New TextLine With {.Paragraph = paragraphs(Math.Min(start, paragraphs.Length - 1))}
                Dim position = start
                While position < i
                    Dim pieceStart = position
                    Dim style = styles(position)
                    While position < i AndAlso styles(position) Is style
                        position += 1
                    End While
                    Dim piece = text.Substring(pieceStart, position - pieceStart)
                    ' Tabulatoren haben eigene Stellen, die hier niemand liest.
                    If piece.Any(Function(c) Char.IsControl(c)) Then
                        MarkUncertain("control characters")
                        piece = String.Concat(piece.Select(Function(c) If(Char.IsControl(c), " "c, c)))
                    End If
                    AddPieces(line, piece, style)
                    If line.TallestStyle Is Nothing OrElse style.Size * style.StretchY > line.TallestStyle.Size * line.TallestStyle.StretchY Then line.TallestStyle = style
                End While
                ' Der Zeilenwechsel zaehlt nur in einer sonst leeren Zeile.
                If line.TallestStyle Is Nothing Then line.TallestStyle = styles(terminator)
                Dim closesParagraph = Not atEnd AndAlso text(i) = ParagraphEnd
                AppendLine(line, closesParagraph)
                start = i + 1
            Next
        End Sub

        ''' <summary>Teilt einen Lauf dort, wo seiner Schrift Zeichen fehlen, und setzt diese mit der
        ''' Ersatzschrift des Systems. Welche das Programm genommen hat, steht nirgends.</summary>
        Private Sub AddPieces(line As TextLine, piece As String, style As CharacterStyle)
            If style.Typeface Is Nothing OrElse piece.Any(Function(c) Char.IsSurrogate(c)) Then
                line.Pieces.Add((piece, style))
                Return
            End If
            Dim start = 0
            Dim isCovered = Function(c As Char) Char.IsWhiteSpace(c) OrElse style.Typeface.ContainsGlyph(AscW(c))
            While start < piece.Length
                Dim covered = isCovered(piece(start))
                Dim finish = start + 1
                While finish < piece.Length AndAlso isCovered(piece(finish)) = covered
                    finish += 1
                End While
                Dim used = style
                If Not covered Then
                    MarkUncertain("glyph missing")
                    used = style.WithTypeface(SKFontManager.Default.MatchCharacter(AscW(piece(start))))
                End If
                line.Pieces.Add((piece.Substring(start, finish - start), used))
                start = finish
            End While
        End Sub

        Private _spaceAfterLast As Double
        Private _opensParagraph As Boolean = True

        Private Sub AppendLine(line As TextLine, closesParagraph As Boolean)
            Dim tallest = line.TallestStyle
            Dim size = tallest.Size * tallest.StretchY
            Dim fixedLeading = line.Pieces.Select(Function(p) p.Style.FixedLeading).Append(tallest.FixedLeading).Max()
            line.Leading = If(fixedLeading > 0, fixedLeading,
                              size * line.Paragraph.LineFactor * If(line.Paragraph.IsFactorExact, 1.0, 1.0 + ReadLineGap(tallest.Typeface)))
            If _lines.Count > 0 Then
                line.Baseline = _lines(_lines.Count - 1).Baseline + line.Leading
                If _opensParagraph Then line.Baseline += _spaceAfterLast + line.Paragraph.SpaceBefore
            End If
            If _opensParagraph Then
                line.Indent = line.Paragraph.FirstIndent
            ElseIf line.Paragraph.OtherIndent <> 0 OrElse line.Paragraph.FirstIndent <> 0 Then
                MarkUncertain("indent")
            End If
            ' Rechts und mittig ist ein Einzug nicht belegt.
            If line.Indent <> 0 AndAlso line.Paragraph.Alignment <> 0 Then MarkUncertain("indent")
            line.Width = line.Indent
            _opensParagraph = closesParagraph
            _spaceAfterLast = If(closesParagraph, line.Paragraph.SpaceAfter, 0)
            _lines.Add(line)
        End Sub

        ''' <summary>Die Zeilenluecke der Schrift als Anteil des Grads, aus der Tabelle hhea. Nicht
        ''' aus den Massen von Skia: die folgen je nach System einer anderen Tabelle.</summary>
        Private Shared Function ReadLineGap(typeface As SKTypeface) As Double
            Return Math.Max(0.0, ReadHheaValue(typeface, 8))
        End Function

        Private Shared Function ReadDescent(typeface As SKTypeface) As Double
            Return -ReadHheaValue(typeface, 6)
        End Function

        Private Shared Function ReadHheaValue(typeface As SKTypeface, offset As Integer) As Double
            Dim table As Byte() = Nothing
            If typeface Is Nothing OrElse typeface.UnitsPerEm <= 0 OrElse Not typeface.TryGetTableData(&H68686561UI, table) OrElse
               table Is Nothing OrElse table.Length < 10 Then Return 0
            Dim value = (CInt(table(offset)) << 8) Or CInt(table(offset + 1))
            If value > 32767 Then value -= 65536
            Return value / CDbl(typeface.UnitsPerEm)
        End Function

        Private Shared Function CreateFont(style As CharacterStyle) As SKFont
            Return New SKFont(style.Typeface, CSng(style.Size)) With {.LinearMetrics = True, .Subpixel = True, .Hinting = SKFontHinting.None}
        End Function

        Private Sub MeasureLines()
            For Each line In _lines
                For Each piece In line.Pieces
                    Using font = CreateFont(piece.Style)
                        line.Width += TextShaper.MeasureWidth(font, piece.Text, CSng(piece.Style.Tracking * piece.Style.Size)) * piece.Style.StretchX
                    End Using
                    If piece.Style.HasUnknown Then MarkUncertain("character attribute")
                Next
                If line.Paragraph.HasUnknown Then MarkUncertain("paragraph attribute")
            Next
        End Sub

        ''' <summary>Vergleicht unsere Masse mit denen, die das Programm gespeichert hat. Die Hoehe
        ''' schliesst bei manchen Schriften die Unterlaenge der letzten Zeile ein, bei anderen nicht;
        ''' beides gilt als getroffen.</summary>
        Private Sub CheckAgainstFrame()
            If HasMissingFont Then
                MarkUncertain("font missing")
                Return
            End If
            Dim size = _lines.Max(Function(l) l.TallestStyle.Size * l.TallestStyle.StretchY)
            Dim stated = _frame(2) - _frame(0)
            Dim widest = _lines.Max(Function(l) l.Width)
            If Math.Abs(widest - stated) > 0.006 * Math.Max(stated, size) Then MarkUncertain($"width {widest:F1} stated {stated:F1}")
            Dim last = _lines(_lines.Count - 1)
            Dim rest = _frame(3) - _frame(1) - _ascent - last.Baseline
            Dim descent = ReadDescent(last.TallestStyle.Typeface) * last.TallestStyle.Size * last.TallestStyle.StretchY
            Dim tolerance = 0.02 * size * Math.Max(1.0, Math.Sqrt(_lines.Count))
            If Math.Abs(rest) > tolerance AndAlso Math.Abs(rest - descent) > tolerance Then MarkUncertain($"height rest {rest:F1} descent {descent:F1} size {size:F1}")
        End Sub

        ''' <summary>Der Text als Textobjekt, oder Nothing, wenn eines ihn nicht treu traegt: dafuer
        ''' muessen Schrift, Grad, Farbe, Laufweite und Ausrichtung durchgehend gleich sein, der
        ''' Zeilenabstand ebenso, und die Abbildung darf nur verschieben, drehen und gleichmaessig
        ''' skalieren. Eine FEHLENDE Schrift allein hindert nicht: dann bleibt der Wortlaut aenderbar,
        ''' das Objekt behaelt den Namen seiner Schrift, und das Oeffnen nennt sie.</summary>
        Public Function ToTextObject(world As AffinityMatrix) As ImageAnnotation
            Dim styles = UsedStyles().ToList()
            Dim first = styles(0)
            If HasUnsupportedLook OrElse (IsUncertain AndAlso Not HasMissingFont) Then Return Nothing
            If _lines.SelectMany(Function(l) l.Pieces).Any(Function(p) Not p.Style.LooksLike(first)) Then Return Nothing
            If styles.Any(Function(s) s.HasUnknown) OrElse _lines.Any(Function(l) l.Paragraph.HasUnknown) Then Return Nothing
            If first.Weight <> 400 AndAlso first.Weight <> 700 Then Return Nothing
            Dim bold = first.Weight = 700
            If _lines.Any(Function(l) l.Paragraph.Alignment <> _lines(0).Paragraph.Alignment OrElse l.Indent <> 0) Then Return Nothing

            If Not world.IsRightAngled OrElse world.Determinant <= 0 Then Return Nothing
            Dim scaleX = world.ScaleX * first.StretchX, scaleY = world.ScaleY * first.StretchY
            If Math.Abs(scaleX / scaleY - 1.0) > 0.01 Then Return Nothing
            ' Kleinere Schrift zeichnet ein Textobjekt nicht (DrawAnnotationOnCanvas).
            Dim fontSize = first.Size * scaleY
            If fontSize < 8 OrElse fontSize > 100_000 Then Return Nothing

            Dim drawn = _lines.Take(_content.Count(Function(c) c = vbLf(0)) + 1).ToList()
            Dim leading = 0.0
            If drawn.Count > 1 Then
                leading = drawn(1).Baseline
                For i = 2 To drawn.Count - 1
                    If Math.Abs(drawn(i).Baseline - drawn(i - 1).Baseline - leading) > 0.005 * first.Size Then Return Nothing
                Next
            End If
            Dim leadingPercent = leading / (first.Size * first.StretchY) * 100.0
            If drawn.Count > 1 AndAlso (leadingPercent < 50 OrElse leadingPercent > 300) Then Return Nothing

            Dim annotation As New ImageAnnotation With {
                .Kind = "Text",
                .Text = _content,
                .FontFamily = first.Family,
                .Bold = bold,
                .Italic = first.Italic,
                .FontSizePixels = CSng(fontSize),
                .FillColor = first.Color.Value.ToString(),
                .LetterSpacingPercent = CSng(first.Tracking * 100.0),
                .LineSpacingPercent = If(drawn.Count > 1, CSng(leadingPercent), 0.0F),
                .TextAlignment = AlignmentName(_lines(0).Paragraph.Alignment),
                .LockAspect = False}
            ' Die erste Grundlinie liegt um "ArtV" unter der Oberkante des Rahmens; das Textobjekt
            ' setzt sie einen Grad unter seine eigene.
            Dim height = first.Size * first.StretchY
            Dim baseline = _frame(1) + _ascent
            world.Place(annotation, _frame(0), baseline - height, Math.Max(_frame(2), _frame(0) + 0.01),
                        baseline + height * 0.25 + drawn(drawn.Count - 1).Baseline)
            Return annotation
        End Function

        Private Shared Function AlignmentName(alignment As Integer) As String
            Select Case alignment
                Case 1 : Return "Center"
                Case 2 : Return "Right"
                Case Else : Return "Left"
            End Select
        End Function

        ''' <summary>Setzt den Text auf die Leinwand, die schon durch die Abbildung des Knotens
        ''' gelegt ist. Laeufe ohne einfarbige Fuellung bleiben weg (<see cref="HasUnsupportedLook"/>).</summary>
        Public Sub Draw(canvas As SKCanvas)
            Dim firstBaseline = _frame(1) + _ascent
            For Each line In _lines
                Dim x = _frame(0) + line.Indent
                If line.Paragraph.Alignment = 1 Then x = (_frame(0) + _frame(2) - line.Width) / 2.0
                If line.Paragraph.Alignment = 2 Then x = _frame(2) - line.Width
                For Each piece In line.Pieces
                    Dim style = piece.Style
                    Using font = CreateFont(style)
                        Dim spacing = CSng(style.Tracking * style.Size)
                        If style.Color.HasValue Then
                            Using paint As New SKPaint With {.Color = style.Color.Value, .IsAntialias = True}
                                canvas.Save()
                                canvas.Translate(CSng(x), CSng(firstBaseline + line.Baseline))
                                canvas.Scale(CSng(style.StretchX), CSng(style.StretchY))
                                TextShaper.DrawText(canvas, piece.Text, 0, 0, font, paint, spacing)
                                canvas.Restore()
                            End Using
                        End If
                        x += TextShaper.MeasureWidth(font, piece.Text, spacing) * style.StretchX
                    End Using
                Next
            Next
        End Sub

        ''' <summary>Das Rechteck, in dem die Zeichen sicher liegen, im Raum des Textes.</summary>
        Public Function InkBounds() As (Left As Double, Top As Double, Right As Double, Bottom As Double)
            Dim reach = 2.0 * _lines.Max(Function(l) l.TallestStyle.Size * Math.Max(l.TallestStyle.StretchX, l.TallestStyle.StretchY))
            Dim widest = Math.Max(_lines.Max(Function(l) l.Width), _frame(2) - _frame(0))
            Dim middle = (_frame(0) + _frame(2)) / 2.0
            Return (middle - widest - reach, _frame(1) + _ascent - reach, middle + widest + reach,
                    _frame(1) + _ascent + _lines(_lines.Count - 1).Baseline + reach)
        End Function

    End Class

End Namespace
