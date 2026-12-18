Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace Services

    ''' <summary>Was von einer Affinity-Datei nicht oder nicht genau ankommt. Gezaehlt wird je
    ''' sichtbarer Ebene, der Editor nennt es beim Oeffnen.</summary>
    Public Enum AffinityGap
        ''' <summary>Schatten, Schein, Kontur und andere Ebeneneffekte.</summary>
        Effect
        ''' <summary>Korrekturebenen und Filter, auch an einer Ebene angehaengte.</summary>
        Adjustment
        ''' <summary>Eine Ebene, die ganz fehlt: unbekannte Art, Form, Fuellung oder Farbart.</summary>
        MissingLayer
        ''' <summary>Ein Text, der als Bild ankommt und in Schrift oder Lage abweichen kann.</summary>
        UncertainText
        ''' <summary>Eine Mischmethode oder Eigenschaft ohne Gegenstueck; die Ebene kommt ohne sie.</summary>
        IgnoredProperty
        ''' <summary>Ein eingebettetes Dokument, von dem nur eine verkleinerte Fassung in der Datei liegt.</summary>
        ReducedEmbed
    End Enum

    ''' <summary>
    ''' Oeffnet eine Affinity-Datei als Ebenenstapel. Das Gegenstueck zu <see cref="PsdImportService"/>:
    ''' heraus kommt dasselbe Gespann aus Grundbild und Bearbeitung mit Objekten darueber, und
    ''' Grundbild, Masken und Schriften gehen durch dessen Helfer. NUR LESEND.
    '''
    ''' DREI ERGEBNISSE. Was nicht sicher lesbar ist (Pruefsumme, Formatfassung, Grenzen), ergibt gar
    ''' keine Ebenen, und <see cref="AffinityImportResult.Failure"/> sagt, warum; der Editor bleibt
    ''' bei der eingebetteten Vorschau. Was lesbar ist, aber kein Gegenstueck hat, wird als Luecke
    ''' gezaehlt. Und am Ende vergleicht der Import sein Ergebnis mit der Vorschau in der Datei: weicht
    ''' es ab, ohne dass eine Luecke bekannt ist, haben wir etwas uebersehen, und auch das wird gesagt.
    '''
    ''' WAS BEARBEITBAR ANKOMMT: Pixelebenen und eingesetzte Bilder als Bildobjekte, Text und Pfade
    ''' als Objekte, wo eines sie treu traegt (<see cref="AffinityTextLayer.ToTextObject"/>,
    ''' <see cref="AffinityShapeLayer.ToShapeObject"/>), sonst als Bild; Gruppen und Masken als solche.
    '''
    ''' Gelesen wird nur die erste Seite und nur der juengste Speicherstand. Die Datei kann Pfade,
    ''' Namen und fruehere Staende enthalten: nichts davon kommt ins Protokoll oder ins Projekt.
    ''' </summary>
    Public NotInheritable Class AffinityImportService

        Private Sub New()
        End Sub

        ''' <summary>Summe der Ebenenflaechen und groesste Dokumentflaeche, wie bei einer PSD.</summary>
        Private Const MaxTotalPixels As Long = 400_000_000L
        Private Const MaxDocumentSide As Integer = 30_000
        Private Const MaxLayers As Integer = 8000
        Private Const MaxNesting As Integer = 64
        ''' <summary>Eingebettete Dokumente in eingebetteten Dokumenten.</summary>
        Private Const MaxEmbedDepth As Integer = 4
        ''' <summary>Was neben den Kacheln entpackt wird: Dokumentbaeume, eingebettete Dokumente und
        ''' Originalbilder. Ein Satz darf in beliebig vielen Ebenen stehen, und jede entpackt ihn neu;
        ''' ohne Summe hielte eine kleine Datei den Rechner stundenlang fest.</summary>
        Private Const MaxUnpackedBytes As Long = 16_000_000_000L
        ''' <summary>Was die Ebenen in ihren Listen nennen (Masken, Effekte, Kurvenpunkte), je Ebene gezaehlt:
        ''' auch dieselbe Liste darf in beliebig vielen Ebenen stehen.</summary>
        Private Const MaxListEntries As Long = 20_000_000L

        ''' <summary>Ab dieser mittleren Abweichung eines Felds (1/32 der Bildkante, in Stufen von 255)
        ''' gilt das Ergebnis als anders als die Vorschau. An eigenen Dateien lagen richtige Ergebnisse
        ''' unter 18, und eine weggelassene Ebene fiel fast immer mit ueber 40 auf.</summary>
        Friend Const PreviewTolerance As Double = 25

        Public Class AffinityImportResult
            Public Property BaseImagePath As String = ""
            Public Property Adjustments As ImageAdjustments
            ''' Der Temp-Ordner mit Grundbild und Ebenendateien; gehoert nach dem Laden dem Editor.
            Public Property TempDir As String = ""
            Public Property Width As Integer
            Public Property Height As Integer
            Public Property LayerCount As Integer
            ''' <summary>Je Art die Zahl der sichtbaren Ebenen, die sie trifft.</summary>
            Public Property Gaps As New Dictionary(Of AffinityGap, Integer)()
            Public Property MissingFonts As New List(Of PsdImportService.MissingFont)()
            Public Property PageCount As Integer = 1
            ''' <summary>CMYK oder ein anderes Farbprofil als sRGB: die Farben koennen abweichen.</summary>
            Public Property HasForeignColors As Boolean
            ''' <summary>Die Datei traegt keine Vorschau, mit der sich vergleichen liesse.</summary>
            Public Property HasNoPreview As Boolean
            Public Property DiffersFromPreview As Boolean
            ''' <summary>Die groesste Abweichung eines Felds von der Vorschau; NaN ohne Vergleich.</summary>
            Public Property PreviewDifference As Double = Double.NaN
            ''' <summary>Gesetzt, wenn es KEINE Ebenen gibt.</summary>
            Public Property Failure As AffinityFormatException.FailureReason?

            Public ReadOnly Property IsIncomplete As Boolean
                Get
                    Return Gaps.Count > 0 OrElse MissingFonts.Count > 0 OrElse DiffersFromPreview
                End Get
            End Property

            ''' <summary>Fehlen nur Ebeneneffekte (Schatten, Schein, Kontur, Relief), und liegt das Ergebnis
            ''' trotzdem unter der Grenze nahe an der Vorschau: eine kleine Luecke, die der Editor ohne
            ''' Frage oeffnet und nur in der Statuszeile nennt. Ohne Vorschau gibt es keinen Beleg dafuer,
            ''' dann bleibt es bei der Frage, ebenso bei jeder anderen Luecke und bei fehlenden Schriften.</summary>
            Public ReadOnly Property LacksOnlyMinorEffects As Boolean
                Get
                    Return Gaps.Count = 1 AndAlso Gaps.ContainsKey(AffinityGap.Effect) AndAlso MissingFonts.Count = 0 AndAlso
                           Not HasNoPreview AndAlso Not Double.IsNaN(PreviewDifference) AndAlso PreviewDifference < PreviewTolerance
                End Get
            End Property
        End Class

        ''' <summary>Liest die Datei als Ebenenstapel. Das Ergebnis ist nie Nothing; ohne Ebenen ist
        ''' <see cref="AffinityImportResult.Failure"/> gesetzt und kein Temp-Ordner da. Bei Abbruch
        ''' wirft es <see cref="OperationCanceledException"/>.</summary>
        Public Shared Function Import(filePath As String, Optional cancellation As CancellationToken = Nothing) As AffinityImportResult
            ' Durch die Schleuse wie PsdImportService.Import: alle Ebenen werden entpackt und geschrieben.
            Return DecodeGate.Run(Function() ImportIntern(filePath, cancellation))
        End Function

        Private Shared Function ImportIntern(filePath As String, cancellation As CancellationToken) As AffinityImportResult
            Dim tempDir = Path.Combine(Path.GetTempPath(), "FerrumPix", "affinity", Guid.NewGuid().ToString("N"))
            Dim success = False
            Try
                Directory.CreateDirectory(tempDir)
                Dim result As AffinityImportResult
                Using container As New AffinityContainer(filePath)
                    result = New Builder(container, tempDir, New WorkBudget(), cancellation, 0).Build()
                End Using
                result.TempDir = tempDir
                result.MissingFonts = PsdImportService.FindMissingFonts(
                    result.Adjustments.Annotations.Where(Function(a) result.Adjustments.IsAnnotationRenderVisible(a)))
                ' Schreiben laeuft neben dem Lesen; hier ist alles auf der Platte.
                cancellation.ThrowIfCancellationRequested()
                CompareWithPreview(filePath, result)
                success = True
                Return result
            Catch ex As AffinityFormatException
                DiagnosticLogService.LogAlways("Affinity.Import", $"noLayers reason={ex.Reason} detail={ex.Message}")
                Return New AffinityImportResult With {.Failure = ex.Reason}
            Catch ex As Exception When TypeOf ex IsNot OperationCanceledException
                DiagnosticLogService.LogException("Affinity.Import", ex)
                Return New AffinityImportResult With {
                    .Failure = If(TypeOf ex Is OutOfMemoryException, AffinityFormatException.FailureReason.TooLarge, AffinityFormatException.FailureReason.Damaged)}
            Finally
                If Not success Then
                    Try
                        Directory.Delete(tempDir, True)
                    Catch
                    End Try
                End If
            End Try
        End Function

        ''' <summary>Was ueber eingebettete Dokumente hinweg zusammenzaehlt.</summary>
        Private NotInheritable Class WorkBudget
            Public Pixels As Long
            Public Layers As Integer
            Public AssetIndex As Integer
            Private _unpackedBytes As Long
            Private _listEntries As Long

            ''' <summary>Zaehlt die Listen eines Knotens, bevor jemand sie durchgeht.</summary>
            Public Sub AddLists(node As AffinityObject)
                If node Is Nothing Then Return
                For Each entry In node.Fields.Values
                    Dim list = TryCast(entry, List(Of Object))
                    If list IsNot Nothing Then _listEntries += list.Count
                Next
                If _listEntries > MaxListEntries Then Throw AffinityContainer.TooLarge("total list entries")
            End Sub

            Public Sub AddUnpacked(bytes As Long)
                _unpackedBytes += bytes
                If _unpackedBytes > MaxUnpackedBytes Then Throw AffinityContainer.TooLarge("total unpacked size")
            End Sub

            Public Sub AddPixels(width As Long, height As Long)
                Pixels += width * height
                If Pixels > MaxTotalPixels Then Throw AffinityContainer.TooLarge("total layer area")
            End Sub
        End Class

        ''' <summary>Zaehlt, was einer Ebene fehlt, je Art einmal.</summary>
        Private NotInheritable Class LayerNotes
            Public ReadOnly Gaps As New HashSet(Of AffinityGap)()
            ''' <summary>Die Gruende fuers Protokoll. Nie Namen oder Wortlaut aus der Datei.</summary>
            Public ReadOnly Reasons As New List(Of String)()

            Public Sub Add(gap As AffinityGap, reason As String)
                Gaps.Add(gap)
                If Reasons.Count < 20 Then Reasons.Add(gap.ToString() & ":" & reason)
            End Sub
        End Class

        ''' <summary>Baut EIN Dokument: das der Datei oder ein darin eingebettetes.</summary>
        Private NotInheritable Class Builder
            Private ReadOnly _container As AffinityContainer
            Private ReadOnly _tempDir As String
            Private ReadOnly _budget As WorkBudget
            Private ReadOnly _cancellation As CancellationToken
            Private ReadOnly _embedDepth As Integer
            Private ReadOnly _result As New AffinityImportResult With {.Adjustments = New ImageAdjustments()}
            Private _profile As SKColorSpace
            Private ReadOnly _writes As New List(Of Task)()

            Public Sub New(container As AffinityContainer, tempDir As String, budget As WorkBudget,
                           cancellation As CancellationToken, embedDepth As Integer)
                _container = container
                _tempDir = tempDir
                _budget = budget
                _cancellation = cancellation
                _embedDepth = embedDepth
            End Sub

            Public Function Build() As AffinityImportResult
                Dim tree = _container.Read("doc.dat")
                _budget.AddUnpacked(tree.Length)
                Dim root = AffinityTreeReader.Read(tree)
                Dim document = root.Child("DocR")
                Dim pages = document?.Children("Chld")
                If pages Is Nothing OrElse pages.Count = 0 OrElse pages(0).Kind <> "Sprd" Then Throw AffinityContainer.Damaged("no page")
                Dim page = pages(0)
                _result.PageCount = pages.Count
                _profile = ReadProfile(root.Child("RGBP")?.Value(Of Byte())("Data"))
                Try
                    Dim frame = If(page.Vector("SprB", 4), If(page.Child("SpMd")?.Children("PagR").FirstOrDefault()?.Vector("rctp", 4), PageFromSize(document)))
                    If frame Is Nothing Then Throw AffinityContainer.Damaged("page size")
                    Dim wide = Math.Ceiling(frame(2) - frame(0) - 0.000001), high = Math.Ceiling(frame(3) - frame(1) - 0.000001)
                    If Not (wide >= 1 AndAlso high >= 1) Then Throw AffinityContainer.Damaged("page size")
                    If wide > MaxDocumentSide OrElse high > MaxDocumentSide OrElse wide * high > MaxTotalPixels Then Throw AffinityContainer.TooLarge("page size")
                    _result.Width = CInt(wide)
                    _result.Height = CInt(high)

                    Dim paper = SKColors.Transparent
                    If Not page.Flag("SprT", False) Then paper = ReadPaperColor(page.Child("BgrC"))
                    _budget.AddLists(page)
                    CountEffects(page, Nothing)
                    If page.Children("AdCh").Any(Function(m) m.Flag("Visi", True)) Then Count(AffinityGap.IgnoredProperty)

                    AddChildren(page, New AffinityMatrix(1, 0, -frame(0), 0, 1, -frame(1)), "", True, 0)
                    Task.WaitAll(_writes.ToArray(), _cancellation)
                    ChooseBase(paper)
                    _result.LayerCount = _result.Adjustments.Annotations.Count
                    Return _result
                Finally
                    Try
                        Task.WaitAll(_writes.ToArray())
                    Catch
                        ' Der eigentliche Grund ist schon unterwegs; hier nur nichts weiterlaufen lassen.
                    End Try
                    _profile?.Dispose()
                End Try
            End Function

            Private Shared Function PageFromSize(document As AffinityObject) As Double()
                Dim size = document.Vector("DfSz", 2)
                Return If(size Is Nothing, Nothing, New Double() {0, 0, size(0), size(1)})
            End Function

            Private Function ReadProfile(bytes As Byte()) As SKColorSpace
                If bytes Is Nothing Then Return Nothing
                Dim profile = SKColorSpace.CreateIcc(bytes)
                If profile IsNot Nothing AndAlso profile.IsSrgb Then
                    profile.Dispose()
                    Return Nothing
                End If
                ' Auch ein Profil, das Skia nicht lesen kann, ist eines: dann bleiben die Werte, wie
                ' sie sind, und das Oeffnen sagt, dass die Farben abweichen koennen.
                _result.HasForeignColors = True
                Return profile
            End Function

            Private Function ReadPaperColor(node As AffinityObject) As SKColor
                Try
                    Return ReadColor(node)
                Catch ex As AffinityUnsupportedException
                    Count(AffinityGap.IgnoredProperty)
                    Return SKColors.White
                End Try
            End Function

            Private Sub Count(gap As AffinityGap, Optional amount As Integer = 1)
                Dim current = 0
                _result.Gaps.TryGetValue(gap, current)
                _result.Gaps(gap) = current + amount
            End Sub

            ''' <summary>Die Kinder eines Knotens, von unten nach oben.</summary>
            Private Sub AddChildren(parent As AffinityObject, world As AffinityMatrix, groupId As String, visible As Boolean, depth As Integer)
                If depth > MaxNesting Then Throw AffinityContainer.TooLarge("layer nesting")
                For Each child In parent.Children("Chld")
                    _cancellation.ThrowIfCancellationRequested()
                    _budget.Layers += 1
                    If _budget.Layers > MaxLayers Then Throw AffinityContainer.TooLarge("layer count")
                    Dim notes As New LayerNotes()
                    _budget.AddLists(child)
                    _budget.AddLists(child.Child("Crvs")?.Child("Data"))
                    _budget.AddLists(child.Child("Bitm"))
                    ' Mit Deckkraft 0 zeichnet eine Ebene nichts, auch ihre Effekte nicht.
                    Dim shown = visible AndAlso child.Flag("Visi", True) AndAlso child.Number("Opac", 1) > 0
                    Try
                        AddLayer(child, world, groupId, shown, depth, notes)
                    Catch ex As AffinityUnsupportedException
                        notes.Add(ex.Gap, ex.Message)
                    End Try
                    If notes.Reasons.Count > 0 Then
                        DiagnosticLogService.LogAlways("Affinity.Import", $"gap kind={child.Kind} visible={If(shown, 1, 0)} {String.Join("; ", notes.Reasons)}")
                    End If
                    ' Was ohnehin ausgeblendet ist, fehlt im Bild nicht.
                    If Not shown Then Continue For
                    For Each gap In notes.Gaps
                        Count(gap)
                    Next
                Next
            End Sub

            Private Sub AddLayer(node As AffinityObject, parentWorld As AffinityMatrix, groupId As String, visible As Boolean, depth As Integer, notes As LayerNotes)
                If node.Classes.Contains("AdjR") Then Throw New AffinityUnsupportedException(AffinityGap.Adjustment, "adjustment layer")
                Dim world = AffinityMatrix.FromNode(node).Then(parentWorld)
                CountEffects(node, notes)
                If node.Number("FOpc", 1) <> 1 Then notes.Add(AffinityGap.IgnoredProperty, "fill opacity")
                CheckDefaults(node, 0, notes)
                Dim blendMode = ReadBlendMode(node, notes)
                Dim opacity = Math.Clamp(node.Number("Opac", 1), 0, 1) * 100.0

                If node.Kind = "Grup" OrElse node.Kind = "Scop" Then
                    AddGroup(node, world, groupId, visible, depth, blendMode, opacity, notes)
                    Return
                End If

                Dim annotation As ImageAnnotation
                Select Case node.Kind
                    Case "Rstr", "ImgN" : annotation = CreatePixelLayer(node, world)
                    Case "PCrv", "ShpN" : annotation = CreateShapeLayer(node, world)
                    Case "TxtA" : annotation = CreateTextLayer(node, world, notes)
                    Case "EmbN" : annotation = CreateEmbeddedLayer(node, world, notes)
                    Case "MPIN"
                        ' Eine Musterseite ohne Inhalt zeigt nichts.
                        Dim master = node.Child("SLnk")?.Children("ILOb").FirstOrDefault()
                        If master Is Nothing OrElse master.Children("Chld").Count > 0 Then Throw Missing("master page")
                        Return
                    Case Else : Throw Missing("layer kind")
                End Select

                ' Kinder einer Ebene sind an ihr beschnitten oder wirken auf sie.
                For Each clipped In node.Children("Chld").Where(Function(c) c.Flag("Visi", True))
                    notes.Add(If(clipped.Classes.Contains("AdjR"), AffinityGap.Adjustment, AffinityGap.MissingLayer), "clipped " & clipped.Kind)
                Next
                If annotation Is Nothing Then Return

                annotation.CustomName = LayerName(node)
                annotation.IsVisible = node.Flag("Visi", True)
                annotation.IsLocked = Not node.Flag("Edtb", True)
                annotation.Opacity = CSng(opacity)
                annotation.BlendMode = blendMode
                annotation.GroupId = groupId
                annotation.MaskId = CreateMask(node, world, BoundsOf(annotation), notes)
                If IsOffPage(node, annotation) Then
                    notes.Gaps.ExceptWith({AffinityGap.Effect, AffinityGap.IgnoredProperty, AffinityGap.ReducedEmbed})
                End If
                _result.Adjustments.Annotations.Add(annotation)
            End Sub

            Private Shared Function Missing(message As String) As AffinityUnsupportedException
                Return New AffinityUnsupportedException(AffinityGap.MissingLayer, message)
            End Function

            Private Shared Function LayerName(node As AffinityObject) As String
                Dim name = If(node.Value(Of String)("Desc"), "").Trim()
                Return If(name.Length > 200, name.Substring(0, 200), name)
            End Function

            Private Sub AddGroup(node As AffinityObject, world As AffinityMatrix, parentId As String, visible As Boolean, depth As Integer,
                                 blendMode As String, opacity As Double, notes As LayerNotes)
                Dim name = LayerName(node)
                Dim group As New AnnotationGroup With {
                    .Name = If(name.Length > 0, name, LocalizationService.T("Gruppe")),
                    .IsVisible = node.Flag("Visi", True),
                    .IsLocked = Not node.Flag("Edtb", True),
                    .Opacity = opacity,
                    .BlendMode = blendMode,
                    .ParentGroupId = parentId}
                group.MaskId = CreateMask(node, world, New SKRectI(0, 0, _result.Width, _result.Height), notes)
                ' Ohne eigene Angabe greift eine Gruppe durch, wie bei uns. Eine gekapselte mit
                ' besonders gemischten Mitgliedern ist nicht nachgerechnet.
                If (group.IsRenderStep() OrElse node.Fields.ContainsKey("Blnd")) AndAlso HasBlendedMember(node, New HashSet(Of AffinityObject)(), 0) Then notes.Add(AffinityGap.IgnoredProperty, "isolated group")
                Dim before = _result.Adjustments.Annotations.Count
                AddChildren(node, world, group.Id, visible, depth + 1)
                If _result.Adjustments.Annotations.Count > before Then _result.Adjustments.AnnotationGroups.Add(group)
            End Sub

            ''' <summary>Jede Gruppe nur einmal: der Baum darf dasselbe Objekt an vielen Stellen nennen,
            ''' und je Stufe verdoppelt liefe der Durchgang sonst nie zu Ende. Auch die Tiefe hat eine
            ''' Grenze: ueber Verweise wird eine Kette beliebig tief, ohne dass es beim Lesen auffaellt.</summary>
            Private Shared Function HasBlendedMember(node As AffinityObject, visited As HashSet(Of AffinityObject), depth As Integer) As Boolean
                If Not visited.Add(node) Then Return False
                If depth > MaxNesting OrElse visited.Count > MaxLayers Then Return True
                Return node.Children("Chld").Any(
                    Function(c)
                        Dim mode = c.Value(Of Object)("Blnd")
                        If TypeOf mode Is AffinityChoice AndAlso (DirectCast(mode, AffinityChoice).Number <> 0 OrElse DirectCast(mode, AffinityChoice).Revision <> 0) Then Return True
                        Return (c.Kind = "Grup" OrElse c.Kind = "Scop") AndAlso HasBlendedMember(c, visited, depth + 1)
                    End Function)
            End Function

            Private Sub CountEffects(node As AffinityObject, notes As LayerNotes)
                If Not node.Children("FiEf").Any(AddressOf IsEffective) Then Return
                If notes Is Nothing Then Count(AffinityGap.Effect) Else notes.Add(AffinityGap.Effect, "effect")
            End Sub

            ''' <summary>Kann dieser Effekt etwas zeichnen? Nein, wenn er ausgeschaltet ist, seine Deckkraft 0 ist
            ''' oder die Kontur keine Breite hat. Nur fuer die Arten, deren Felder gesehen sind; ein Relief
            ''' traegt fuer seine Schatten eigene. Ein Radius 0 allein genuegt nicht: Schatten und Schein
            ''' bleiben dann hart stehen.</summary>
            Private Shared Function IsEffective(effect As AffinityObject) As Boolean
                If Not effect.Flag("Enab", True) Then Return False
                Select Case effect.Kind
                    Case "Shad", "InnS", "OutG", "InnG", "ColO" : Return effect.Number("Opac", 1) <> 0
                    Case "Strk" : Return effect.Number("Opac", 1) <> 0 AndAlso effect.Number("Radi", 1) <> 0
                    Case Else : Return True
                End Select
            End Function

            ''' <summary>Liegt die Ebene ganz neben der Seite? Dann aendert nichts an ihr das Bild, ausser einem
            ''' Effekt, der ueber ihren Rand hinausreicht. Nur fuer Bilder und Einbettungen: ihr Rechteck steht
            ''' fest, das eines Textes haengt an der Schrift.</summary>
            Private Function IsOffPage(node As AffinityObject, annotation As ImageAnnotation) As Boolean
                If node.Kind <> "Rstr" AndAlso node.Kind <> "ImgN" AndAlso node.Kind <> "EmbN" Then Return False
                If SKRectI.Intersect(BoundsOf(annotation), New SKRectI(0, 0, _result.Width, _result.Height)).Width > 0 Then Return False
                Return Not node.Children("FiEf").Any(
                    Function(e) IsEffective(e) AndAlso e.Kind <> "InnS" AndAlso e.Kind <> "InnG" AndAlso e.Kind <> "ColO")
            End Function

            ''' <summary>Felder, die das Aussehen aendern und nur mit ihrer Vorgabe gesehen sind.</summary>
            Private Shared Sub CheckDefaults(node As AffinityObject, clipNumber As Integer, notes As LayerNotes)
                Dim ranges = node.Child("BlRa")
                If ranges IsNot Nothing AndAlso ranges.Fields.Keys.Any(Function(k) k <> "BGam" AndAlso k <> "Vers") Then notes.Add(AffinityGap.IgnoredProperty, "blend ranges")
                If Not IsChoice(node, "CLiT", clipNumber) OrElse Not IsChoice(node, "ProT", 0) Then notes.Add(AffinityGap.IgnoredProperty, "clip or projection")
                If node.Number("CMsk", 31) <> 31 Then notes.Add(AffinityGap.IgnoredProperty, "channel mask")
                If node.Kind = "PCrv" OrElse node.Kind = "ShpN" Then Return
                ' Eine Fuellung oder Kontur an einer Ebene, die selbst keine Form ist.
                If node.Children("BFFl").Any(Function(f) f.Child("FDeF") IsNot Nothing AndAlso f.Child("FDeF").Kind <> "FilN") AndAlso node.Kind <> "TxtA" Then notes.Add(AffinityGap.IgnoredProperty, "layer fill")
                Dim lines = node.Children("LILn"), fills = node.Children("LIFl")
                For i = 0 To Math.Min(lines.Count, fills.Count) - 1
                    Dim fill = fills(i).Child("FDeF")
                    If fill IsNot Nothing AndAlso fill.Kind <> "FilN" AndAlso AffinityShapeLayer.IsVisibleLine(lines(i).Child("LDeL")) Then notes.Add(AffinityGap.IgnoredProperty, "layer stroke")
                Next
            End Sub

            Private Shared Function IsChoice(node As AffinityObject, field As String, number As Integer) As Boolean
                Dim raw As Object = Nothing
                If Not node.Fields.TryGetValue(field, raw) Then Return True
                Return TypeOf raw Is AffinityChoice AndAlso DirectCast(raw, AffinityChoice).Number = number AndAlso DirectCast(raw, AffinityChoice).Revision = 0
            End Function

            ''' <summary>Nachgerechnet sind Ineinanderkopieren, Weiches Licht und Hellere Farbe; die
            ''' uebrigen Nummern stammen aus der Beschreibung des Formats, und der Vergleich mit der
            ''' Vorschau sichert sie ab. Eine unbekannte Nummer mischt normal und zaehlt als Luecke.</summary>
            Private Shared ReadOnly BlendModes As New Dictionary(Of (Number As Integer, Revision As Integer), String) From {
                {(0, 0), "Normal"}, {(1, 0), "Darken"}, {(2, 0), "Multiply"}, {(3, 0), "ColorBurn"}, {(4, 0), "Lighten"},
                {(5, 0), "Screen"}, {(6, 0), "ColorDodge"}, {(7, 0), "Plus"}, {(8, 0), "Overlay"}, {(9, 0), "SoftLight"},
                {(10, 0), "HardLight"}, {(11, 0), "VividLight"}, {(12, 0), "PinLight"}, {(13, 0), "HardMix"},
                {(14, 0), "Difference"}, {(15, 0), "Exclusion"}, {(16, 0), "Subtract"}, {(17, 0), "Hue"},
                {(18, 0), "Saturation"}, {(19, 0), "Luminosity"}, {(20, 0), "Color"},
                {(2, 1), "DarkerColor"}, {(6, 1), "LighterColor"}, {(15, 1), "LinearLight"}, {(5, 3), "LinearBurn"}, {(21, 4), "Divide"}}

            Private Shared Function ReadBlendMode(node As AffinityObject, notes As LayerNotes) As String
                Dim raw As Object = Nothing
                If Not node.Fields.TryGetValue("Blnd", raw) OrElse raw Is Nothing Then Return "Normal"
                Dim name As String = Nothing
                If TypeOf raw Is AffinityChoice Then
                    Dim choice = DirectCast(raw, AffinityChoice)
                    If BlendModes.TryGetValue((choice.Number, choice.Revision), name) Then Return name
                End If
                notes.Add(AffinityGap.IgnoredProperty, "blend mode")
                Return "Normal"
            End Function

            ''' <summary>Das achsparallele Rechteck um ein Objekt, in ganzen Bildpunkten.</summary>
            Private Shared Function BoundsOf(annotation As ImageAnnotation) As SKRectI
                Dim angle = annotation.RotationDegrees * Math.PI / 180.0
                Dim halfWidth = annotation.WidthPixels / 2.0, halfHeight = annotation.HeightPixels / 2.0
                Dim reachX = Math.Abs(Math.Cos(angle)) * halfWidth + Math.Abs(Math.Sin(angle)) * halfHeight
                Dim reachY = Math.Abs(Math.Sin(angle)) * halfWidth + Math.Abs(Math.Cos(angle)) * halfHeight
                Dim centerX = annotation.XPixels + halfWidth, centerY = annotation.YPixels + halfHeight
                Return ToPixelRect(centerX - reachX - 1, centerY - reachY - 1, centerX + reachX + 1, centerY + reachY + 1)
            End Function

            Private Shared Function ToPixelRect(left As Double, top As Double, right As Double, bottom As Double) As SKRectI
                Const Limit = 1_000_000.0
                Return New SKRectI(CInt(Math.Floor(Math.Clamp(left, -Limit, Limit))), CInt(Math.Floor(Math.Clamp(top, -Limit, Limit))),
                                   CInt(Math.Ceiling(Math.Clamp(right, -Limit, Limit))), CInt(Math.Ceiling(Math.Clamp(bottom, -Limit, Limit))))
            End Function

            Private Function CreatePixelLayer(node As AffinityObject, world As AffinityMatrix) As ImageAnnotation
                Dim reader As New AffinityBitmapReader(_container, node.Child("Bitm"))
                If reader.IsMask Then Throw Missing("mask as layer")
                Dim area = reader.OccupiedRect(node.Vector("BitR", 4))
                If area.IsEmpty Then Return Nothing
                Return PlaceBitmap(reader, area, world)
            End Function

            ''' <summary>Dekodiert das belegte Rechteck und setzt es als Bildobjekt. Geschert traegt ein
            ''' Objekt es nicht; dann wird es in der Groesse des Dokuments gezeichnet.</summary>
            Private Function PlaceBitmap(reader As AffinityBitmapReader, area As SKRectI, world As AffinityMatrix) As ImageAnnotation
                _budget.AddPixels(area.Width, area.Height)
                If reader.NeedsOriginal(area) Then
                    Dim originalPixels = CLng(reader.Width) * reader.Height
                    If originalPixels > MaxTotalPixels Then Throw AffinityContainer.TooLarge("original image")
                    _budget.AddUnpacked(originalPixels * 4L)
                End If
                If reader.IsCmyk Then _result.HasForeignColors = True
                Dim pixels = reader.Decode(area, _cancellation)
                Dim ownProfile = ReadProfile(reader.ProfileBytes)
                If Not world.IsRightAngled Then
                    ownProfile?.Dispose()
                    Using image = ToImage(pixels), drawn = New SKPaint With {.IsAntialias = True}
                        Dim target = world.MapBounds(area.Left, area.Top, area.Right, area.Bottom)
                        Return DrawLayer(target.Left, target.Top, target.Right, target.Bottom,
                            Sub(canvas)
                                canvas.Concat(world.ToSkia())
                                canvas.DrawImage(image, New SKRect(area.Left, area.Top, area.Right, area.Bottom), New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), drawn)
                            End Sub)
                    End Using
                End If
                Dim annotation = NewImageObject(pixels, ownProfile)
                world.Place(annotation, area.Left, area.Top, area.Right, area.Bottom)
                Return annotation
            End Function

            ''' <summary>Zum Zeichnen: Skia verlangt dafuer vormultipliziertes Alpha. Gibt die Quelle frei.</summary>
            Private Shared Function ToImage(pixels As SKBitmap) As SKImage
                Using pixels
                    Using premultiplied As New SKBitmap(New SKImageInfo(pixels.Width, pixels.Height, SKColorType.Rgba8888, SKAlphaType.Premul))
                        Using source = pixels.PeekPixels()
                            source.ReadPixels(premultiplied.Info, premultiplied.GetPixels(), premultiplied.RowBytes)
                        End Using
                        premultiplied.SetImmutable()
                        Return SKImage.FromBitmap(premultiplied)
                    End Using
                End Using
            End Function

            ''' <summary>Schreibt die Bildpunkte als Ebenendatei. Das Packen laeuft nebenher, hoechstens
            ''' drei Ebenen zugleich, damit nicht alle im Speicher stehen; das Bitmap gehoert danach der
            ''' Aufgabe.</summary>
            Private Function NewImageObject(pixels As SKBitmap, ownProfile As SKColorSpace) As ImageAnnotation
                Dim target = Path.Combine(_tempDir, "layer" & _budget.AssetIndex.ToString(Globalization.CultureInfo.InvariantCulture) & ".png")
                _budget.AssetIndex += 1
                While _writes.Where(Function(w) Not w.IsCompleted).Count() >= 3
                    Task.WaitAny(_writes.Where(Function(w) Not w.IsCompleted).ToArray(), _cancellation)
                End While
                Dim profile = If(ownProfile, _profile)
                _writes.Add(Task.Run(
                    Sub()
                        Try
                            If Not PsdImportService.WritePng(pixels, target, profile) Then Throw New IOException("layer file")
                        Finally
                            pixels.Dispose()
                            ownProfile?.Dispose()
                        End Try
                    End Sub))
                Return New ImageAnnotation With {.Kind = "Image", .ImagePath = target, .SourceFileName = "Layer", .LockAspect = False}
            End Function

            ''' <summary>Zeichnet eine Ebene selbst, in Dokumentkoordinaten und auf die Seite
            ''' beschnitten. Nothing, wenn nichts davon auf der Seite liegt.</summary>
            Private Function DrawLayer(left As Double, top As Double, right As Double, bottom As Double, draw As Action(Of SKCanvas)) As ImageAnnotation
                Dim area = SKRectI.Intersect(ToPixelRect(left, top, right, bottom), New SKRectI(0, 0, _result.Width, _result.Height))
                If area.Width < 1 OrElse area.Height < 1 Then Return Nothing
                _budget.AddPixels(area.Width, area.Height)
                Dim pixels As New SKBitmap(New SKImageInfo(area.Width, area.Height, SKColorType.Rgba8888, SKAlphaType.Premul))
                Using canvas As New SKCanvas(pixels)
                    canvas.Clear(SKColors.Transparent)
                    canvas.Translate(-area.Left, -area.Top)
                    draw(canvas)
                End Using
                Dim annotation = NewImageObject(pixels, Nothing)
                annotation.XPixels = area.Left
                annotation.YPixels = area.Top
                annotation.WidthPixels = area.Width
                annotation.HeightPixels = area.Height
                Return annotation
            End Function

            Private Function CreateShapeLayer(node As AffinityObject, world As AffinityMatrix) As ImageAnnotation
                If node.Value(Of List(Of Object))("DrwO") IsNot Nothing AndAlso
                   node.Value(Of List(Of Object))("DrwO").Select(Function(o) If(TypeOf o Is AffinityChoice, DirectCast(o, AffinityChoice).Number, -1)).SequenceEqual({0, 1}) = False Then Throw Missing("draw order")
                Using shape As New AffinityShapeLayer(node, AddressOf ReadColor)
                    If shape.IsInvisible Then Return Nothing
                    Dim placed = shape.ToShapeObject(world)
                    If placed IsNot Nothing Then Return placed
                    Dim area = shape.InkBounds(world)
                    Return DrawLayer(area.Left, area.Top, area.Right, area.Bottom, Sub(canvas) shape.Draw(canvas, world))
                End Using
            End Function

            Private Function CreateTextLayer(node As AffinityObject, world As AffinityMatrix, notes As LayerNotes) As ImageAnnotation
                Dim text As New AffinityTextLayer(node, AddressOf ReadColor)
                If text.IsBlank Then Return Nothing
                Dim placed = text.ToTextObject(world)
                If placed IsNot Nothing Then Return placed
                If text.IsUncertain Then notes.Add(AffinityGap.UncertainText, text.UncertainReason)
                If text.HasUnsupportedLook Then notes.Add(AffinityGap.IgnoredProperty, "text paint")
                Dim ink = text.InkBounds()
                Dim area = world.MapBounds(ink.Left, ink.Top, ink.Right, ink.Bottom)
                Return DrawLayer(area.Left, area.Top, area.Right, area.Bottom,
                    Sub(canvas)
                        canvas.Concat(world.ToSkia())
                        text.Draw(canvas)
                    End Sub)
            End Function

            ''' <summary>Ein eingebettetes Dokument als ein Bild. Vorgezogen wird das Dokument selbst;
            ''' liegt nur die Ablage des Programms da, ist sie oft verkleinert. Die Abbildung des
            ''' Knotens geht von der MITTE des Inhalts aus.</summary>
            Private Function CreateEmbeddedLayer(node As AffinityObject, world As AffinityMatrix, notes As LayerNotes) As ImageAnnotation
                Dim embed = node.Child("Bitm")
                If embed Is Nothing OrElse embed.Kind <> "EmbR" Then Throw Missing("embedded document")
                If Not IsChoice(embed, "PBBx", 2) AndAlso Not IsChoice(embed, "PBBx", 0) Then notes.Add(AffinityGap.IgnoredProperty, "embedded page box")
                Dim contentName = EmbeddedContentName(embed)
                If _container.Contains(contentName) AndAlso _embedDepth < MaxEmbedDepth Then Return CreateFromDocument(contentName, world, notes)
                Dim cache = embed.Child("Cach")
                Dim frame = embed.Vector("ChBB", 4)
                If cache Is Nothing OrElse frame Is Nothing OrElse Not (frame(2) > frame(0) AndAlso frame(3) > frame(1)) Then Throw Missing("embedded document")
                Dim reader As New AffinityBitmapReader(_container, cache)
                If reader.IsMask Then Throw Missing("embedded document")
                Dim area = reader.OccupiedRect(Nothing)
                If area.IsEmpty Then Return Nothing
                Dim wide = frame(2) - frame(0), high = frame(3) - frame(1)
                Dim placed = New AffinityMatrix(wide / reader.Width, 0, -wide / 2.0, 0, high / reader.Height, -high / 2.0).Then(world)
                If Math.Max(placed.ScaleX, placed.ScaleY) > 1.05 Then notes.Add(AffinityGap.ReducedEmbed, "cached")
                Return PlaceBitmap(reader, area, placed)
            End Function

            Private Shared Function EmbeddedContentName(embed As AffinityObject) As String
                Dim content = embed.Child("EmCn")
                If content Is Nothing Then Return Nothing
                Return If(content.Value(Of AffinityReference)("EmbC")?.Name, content.Value(Of String)("EmbC"))
            End Function

            Private Function CreateFromDocument(contentName As String, world As AffinityMatrix, notes As LayerNotes) As ImageAnnotation
                Dim content = _container.Read(contentName)
                _budget.AddUnpacked(content.Length)
                ' Vor dem Dokument koennen acht Byte stehen.
                If content.Length > 12 AndAlso BitConverter.ToUInt32(content, 0) <> &H414BFF00UI Then content = content.AsSpan(8).ToArray()
                Dim folder = Path.Combine(_tempDir, "embed" & _budget.AssetIndex.ToString(Globalization.CultureInfo.InvariantCulture))
                _budget.AssetIndex += 1
                Directory.CreateDirectory(folder)
                Try
                    Dim inner As AffinityImportResult
                    Using container As New AffinityContainer(content)
                        inner = New Builder(container, folder, _budget, _cancellation, _embedDepth + 1).Build()
                    End Using
                    For Each gap In inner.Gaps.Keys
                        notes.Add(gap, "embedded document")
                    Next
                    ' Der Text darin ist fest; fehlt seine Schrift, ist er unsicher.
                    If PsdImportService.FindMissingFonts(inner.Adjustments.Annotations).Count > 0 Then notes.Add(AffinityGap.UncertainText, "embedded font missing")
                    If inner.HasForeignColors Then _result.HasForeignColors = True
                    _budget.AddPixels(inner.Width, inner.Height)
                    Dim pixels = RenderFlat(inner)
                    If pixels Is Nothing Then Throw Missing("embedded document")
                    Dim placed = New AffinityMatrix(1, 0, -inner.Width / 2.0, 0, 1, -inner.Height / 2.0).Then(world)
                    If Not placed.IsRightAngled Then
                        pixels.Dispose()
                        Throw Missing("skewed document")
                    End If
                    ' Das innere Dokument ist schon nach sRGB gewandelt; das Profil des aeusseren gilt ihm nicht.
                    Dim annotation = NewImageObject(pixels, SKColorSpace.CreateSrgb())
                    placed.Place(annotation, 0, 0, inner.Width, inner.Height)
                    Return annotation
                Finally
                    Try
                        Directory.Delete(folder, True)
                    Catch
                    End Try
                End Try
            End Function

            ''' <summary>Die angehaengten Masken einer Ebene als eine Ebenenmaske, oder "". Ihre
            ''' Abbildung haengt an der der Ebene; ausserhalb ihres Bilds deckt eine Maske nicht.</summary>
            Private Function CreateMask(node As AffinityObject, world As AffinityMatrix, bounds As SKRectI, notes As LayerNotes) As String
                Dim combined As SKBitmap = Nothing
                Try
                    For Each mask In node.Children("AdCh")
                        If Not mask.Flag("Visi", True) Then Continue For
                        If mask.Kind <> "MRst" Then
                            notes.Add(If(mask.Classes.Contains("AdjR"), AffinityGap.Adjustment, AffinityGap.IgnoredProperty), "attached " & mask.Kind)
                            Continue For
                        End If
                        CheckDefaults(mask, 1, notes)
                        If mask.Number("Opac", 1) <> 1 OrElse mask.Number("FOpc", 1) <> 1 OrElse mask.Fields.ContainsKey("Blnd") OrElse
                           mask.Children("Chld").Count > 0 OrElse mask.Children("AdCh").Count > 0 Then notes.Add(AffinityGap.IgnoredProperty, "mask property")
                        CountEffects(mask, notes)
                        _budget.AddLists(mask.Child("Bitm"))
                        ' Eine unbekannte Maskenart (16 Bit etwa) kostet nur die Maske: sonst verschwaende mit ihr
                        ' die Ebene, und bei einer Gruppe ihr ganzer Inhalt.
                        Dim reader As AffinityBitmapReader = Nothing
                        Try
                            reader = New AffinityBitmapReader(_container, mask.Child("Bitm"))
                        Catch ex As AffinityUnsupportedException
                        End Try
                        If reader Is Nothing OrElse Not reader.IsMask OrElse reader.NeedsOriginal(New SKRectI(0, 0, reader.Width, reader.Height)) Then
                            notes.Add(AffinityGap.IgnoredProperty, "mask format")
                            Continue For
                        End If
                        _budget.AddPixels(bounds.Width, bounds.Height)
                        _budget.AddPixels(reader.Width, reader.Height)
                        ' Auch eine Maske von einem Punkt entpackt eine ganze Kachel.
                        _budget.AddUnpacked(65536)
                        Dim drawn As New SKBitmap(New SKImageInfo(bounds.Width, bounds.Height, SKColorType.Alpha8, SKAlphaType.Premul))
                        Using pixels = reader.Decode(New SKRectI(0, 0, reader.Width, reader.Height), _cancellation), canvas As New SKCanvas(drawn)
                            canvas.Clear(SKColors.Transparent)
                            canvas.Translate(-bounds.Left, -bounds.Top)
                            canvas.Concat(AffinityMatrix.FromNode(mask).Then(world).ToSkia())
                            Using image = SKImage.FromBitmap(pixels)
                                canvas.DrawImage(image, 0, 0, New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                            End Using
                        End Using
                        If combined Is Nothing Then
                            combined = drawn
                        Else
                            Using overlay = New SKCanvas(combined), paint = New SKPaint With {.BlendMode = SKBlendMode.DstIn}
                                overlay.DrawBitmap(drawn, 0, 0, paint)
                            End Using
                            drawn.Dispose()
                        End If
                    Next
                    If combined Is Nothing Then Return ""
                    Return PsdImportService.AddLayerMask(_result.Adjustments, New PsdLayerReader.PsdLayerInfo With {
                        .Name = LayerName(node), .MaskPixels = combined, .MaskLeft = bounds.Left, .MaskTop = bounds.Top,
                        .MaskWidth = bounds.Width, .MaskHeight = bounds.Height}, _result.Width, _result.Height)
                Finally
                    combined?.Dispose()
                End Try
            End Function

            Private Function ReadColor(node As AffinityObject) As SKColor
                Dim raw = node?.Value(Of Byte())("_col")
                If raw Is Nothing OrElse raw.Length Mod 4 <> 0 Then Throw Missing("color")
                Dim parts(raw.Length \ 4 - 1) As Double
                For i = 0 To parts.Length - 1
                    parts(i) = Math.Clamp(BitConverter.ToSingle(raw, i * 4), 0.0F, 1.0F)
                    If Double.IsNaN(parts(i)) Then Throw Missing("color")
                Next
                Dim toByte = Function(value As Double) CByte(Math.Round(Math.Clamp(value, 0, 1) * 255.0))
                Select Case node.Kind
                    Case "RGBA"
                        If parts.Length = 4 Then Return New SKColor(toByte(parts(0)), toByte(parts(1)), toByte(parts(2)), toByte(parts(3)))
                    Case "HSLA"
                        If parts.Length = 4 Then Return SKColor.FromHsl(CSng((parts(0) Mod 1.0) * 360.0), CSng(parts(1) * 100.0), CSng(parts(2) * 100.0), toByte(parts(3)))
                    Case "CMYK"
                        If parts.Length = 5 Then
                            _result.HasForeignColors = True
                            Return New SKColor(toByte((1 - parts(0)) * (1 - parts(3))), toByte((1 - parts(1)) * (1 - parts(3))),
                                               toByte((1 - parts(2)) * (1 - parts(3))), toByte(parts(4)))
                        End If
                    Case "GRAY"
                        If parts.Length = 2 Then Return New SKColor(toByte(parts(0)), toByte(parts(0)), toByte(parts(0)), toByte(parts(1)))
                End Select
                Throw Missing("color")
            End Function

            ''' <summary>Das Grundbild: die unterste Ebene, wenn sie genau auf dem Dokument liegt und
            ''' nichts darunter durchscheinen kann, sonst eine Flaeche in der Farbe des Papiers.
            ''' Dieselbe Ueberlegung wie PsdImportService.IsUsableAsBackground.</summary>
            Private Sub ChooseBase(paper As SKColor)
                _result.BaseImagePath = Path.Combine(_tempDir, "base.png")
                Dim lowest = _result.Adjustments.Annotations.FirstOrDefault()
                If lowest IsNot Nothing AndAlso lowest.Kind = "Image" AndAlso lowest.IsVisible AndAlso lowest.GroupId.Length = 0 AndAlso
                   lowest.MaskId.Length = 0 AndAlso lowest.Opacity >= 99.9F AndAlso lowest.BlendMode = "Normal" AndAlso
                   lowest.XPixels = 0 AndAlso lowest.YPixels = 0 AndAlso lowest.WidthPixels = _result.Width AndAlso lowest.HeightPixels = _result.Height AndAlso
                   lowest.RotationDegrees = 0 AndAlso Not lowest.FlipHorizontal AndAlso Not lowest.FlipVertical AndAlso
                   HasExactSize(lowest.ImagePath, _result.Width, _result.Height) AndAlso (paper.Alpha = 0 OrElse IsOpaque(lowest.ImagePath)) Then
                    File.Move(lowest.ImagePath, _result.BaseImagePath)
                    _result.Adjustments.Annotations.RemoveAt(0)
                    _result.Adjustments.BaseLayerLockPosition = lowest.IsLocked
                    Return
                End If
                Using pixels As New SKBitmap(New SKImageInfo(_result.Width, _result.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul))
                    pixels.Erase(paper)
                    If Not PsdImportService.WritePng(pixels, _result.BaseImagePath) Then Throw New IOException("base image")
                End Using
            End Sub

            Private Shared Function HasExactSize(imagePath As String, width As Integer, height As Integer) As Boolean
                Using codec = SKCodec.Create(imagePath)
                    Return codec IsNot Nothing AndAlso codec.Info.Width = width AndAlso codec.Info.Height = height
                End Using
            End Function

            Private Shared Function IsOpaque(imagePath As String) As Boolean
                Using pixels = SKBitmap.Decode(imagePath)
                    If pixels Is Nothing Then Return False
                    If pixels.AlphaType = SKAlphaType.Opaque Then Return True
                    Dim line(pixels.Width * 4 - 1) As Byte
                    If pixels.BytesPerPixel <> 4 Then Return False
                    For y = 0 To pixels.Height - 1
                        Runtime.InteropServices.Marshal.Copy(IntPtr.Add(pixels.GetPixels(), y * pixels.RowBytes), line, 0, line.Length)
                        For x = 3 To line.Length - 1 Step 4
                            If line(x) <> 255 Then Return False
                        Next
                    Next
                    Return True
                End Using
            End Function

        End Class

        ''' <summary>Grundbild und Objekte zusammen, in voller Groesse, so wie der Editor sie zeichnet.
        ''' Besitz beim Aufrufer.</summary>
        Friend Shared Function RenderFlat(source As AffinityImportResult) As SKBitmap
            Dim base = SKBitmap.Decode(source.BaseImagePath)
            If base Is Nothing Then Return Nothing
            Dim drawn = ImageProcessor.ApplyAnnotationsForPreview(base, source.Adjustments)
            If Not Object.ReferenceEquals(drawn, base) Then base.Dispose()
            Return drawn
        End Function

        ''' <summary>Haelt das Ergebnis gegen die Vorschau in der Datei. Verglichen werden Felder von
        ''' 1/32 der Bildkante, gemittelt MIT Vorzeichen: der Unterschied der Verkleinerungsfilter hebt
        ''' sich darin auf, eine fehlende oder verschobene Ebene nicht. Bei fremden Farben zaehlt nur
        ''' die Deckung.</summary>
        Private Shared Sub CompareWithPreview(filePath As String, result As AffinityImportResult)
            Using preview = AffinityPreviewService.TryDecode(filePath)
                If preview Is Nothing Then
                    result.HasNoPreview = True
                    Return
                End If
                Using drawn = RenderFlat(result)
                    If drawn Is Nothing Then Throw New IOException("rendering")
                    result.PreviewDifference = LargestFieldDifference(drawn, preview, alphaOnly:=result.HasForeignColors)
                End Using
                result.DiffersFromPreview = result.PreviewDifference > PreviewTolerance
            End Using
        End Sub

        Friend Shared Function LargestFieldDifference(full As SKBitmap, preview As SKBitmap, alphaOnly As Boolean) As Double
            Dim cell = Math.Max(8, Math.Max(preview.Width, preview.Height) \ 32)
            Dim columns = (preview.Width + cell - 1) \ cell, rows = (preview.Height + cell - 1) \ cell
            Dim large = AverageFields(full, columns, rows, cell / CDbl(preview.Width), cell / CDbl(preview.Height))
            Dim small = AverageFields(preview, columns, rows, cell / CDbl(preview.Width), cell / CDbl(preview.Height))
            Dim worst = 0.0
            For i = 0 To large.Length - 1
                If alphaOnly AndAlso i Mod 4 <> 3 Then Continue For
                worst = Math.Max(worst, Math.Abs(large(i) - small(i)))
            Next
            Return worst
        End Function

        ''' <summary>Je Feld Rot, Gruen, Blau ueber Weiss und die Deckung, in Stufen von 255.</summary>
        Private Shared Function AverageFields(pixels As SKBitmap, columns As Integer, rows As Integer, shareX As Double, shareY As Double) As Double()
            Dim result(columns * rows * 4 - 1) As Double
            Dim info As New SKImageInfo(pixels.Width, 1, SKColorType.Rgba8888, SKAlphaType.Premul)
            Dim width = pixels.Width, height = pixels.Height
            Dim edges = Enumerable.Range(0, columns + 1).Select(Function(c) CInt(Math.Min(width, Math.Round(c * shareX * width)))).ToArray()
            Using pixmap = pixels.PeekPixels()
                Dim source = pixmap
                Parallel.For(0, rows,
                    Sub(row)
                        Dim y0 = CInt(Math.Min(height, Math.Round(row * shareY * height))), y1 = CInt(Math.Min(height, Math.Round((row + 1) * shareY * height)))
                        Dim line(width * 4 - 1) As Byte
                        Dim handle = Runtime.InteropServices.GCHandle.Alloc(line, Runtime.InteropServices.GCHandleType.Pinned)
                        Try
                            For y = y0 To y1 - 1
                                source.ReadPixels(info, handle.AddrOfPinnedObject(), info.RowBytes, 0, y)
                                For column = 0 To columns - 1
                                    Dim red = 0L, green = 0L, blue = 0L, alpha = 0L
                                    For x = edges(column) * 4 To edges(column + 1) * 4 - 1 Step 4
                                        Dim coverage = CInt(line(x + 3))
                                        red += CInt(line(x)) + 255 - coverage
                                        green += CInt(line(x + 1)) + 255 - coverage
                                        blue += CInt(line(x + 2)) + 255 - coverage
                                        alpha += coverage
                                    Next
                                    Dim field = (row * columns + column) * 4
                                    result(field) += red
                                    result(field + 1) += green
                                    result(field + 2) += blue
                                    result(field + 3) += alpha
                                Next
                            Next
                        Finally
                            handle.Free()
                        End Try
                        For column = 0 To columns - 1
                            Dim count = CLng(edges(column + 1) - edges(column)) * (y1 - y0)
                            For channel = 0 To 3
                                If count > 0 Then result((row * columns + column) * 4 + channel) /= count
                            Next
                        Next
                    End Sub)
            End Using
            Return result
        End Function

    End Class

End Namespace
