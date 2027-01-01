Imports System
Imports System.Buffers
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.IO
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks
Imports SkiaSharp
Imports Avalonia.Media.Imaging
Imports Avalonia.Platform
Imports System.Text.RegularExpressions
Imports System.Text.Json.Serialization
Imports System.Runtime.InteropServices
Imports QRCoder

' Die Datenmodelle der Objekte auf der Editor-Buehne: Pinselzuege, Retuschestellen, gemalte
' Striche, die Objektverzerrung, das Objekt selbst und seine Gruppe, dazu die Layout-Helfer.
' Sie lagen bis 2026-08-06 im Kopf von ImageProcessor.vb und sind reine Modelle - sie teilen
' keinen Zustand mit dem Prozessor und sind deshalb eine eigene Datei, keine Partial-Scheibe.
' Verwandte Modelle: ImageMaskModels.vb (Masken) und ImageAdjustmentsModels.vb (Rezept).
Namespace Services

    Public Structure StrokePoint
        Public ReadOnly X As Single
        Public ReadOnly Y As Single

        <JsonConstructor>
        Public Sub New(x As Single, y As Single)
            Me.X = x
            Me.Y = y
        End Sub

        ''' <summary>Felder einer neueren Fassung an diesem Punkt (siehe RecipeUnknownFields).
        ''' Ein Punkt, der beim Verschieben oder Skalieren neu entsteht, bekommt sie mit
        ''' (<see cref="WithPosition"/>); einer, der beim Malen neu gezeichnet wird, hat keine.</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        ''' <summary>Derselbe Punkt an anderer Stelle, mit seinen unbekannten Feldern.</summary>
        Public Function WithPosition(x As Single, y As Single) As StrokePoint
            Return New StrokePoint(x, y) With {.UnknownFields = UnknownFields}
        End Function
    End Structure

    ''' <summary>
    ''' Ein zusammenhängender Pinsel- oder Radiergummi-Zug in Bildpixeln.
    '''
    ''' Bewusst unveränderlich: ein einmal gezeichneter Zug ändert sich nie mehr. Dadurch dürfen
    ''' Undo-Schnappschüsse und ImageAnnotation.Clone dieselbe Instanz weiterreichen, statt die Punkte
    ''' zu kopieren - vorher lag jeder Strich als Zeichenkette im Text-Feld der Ebene und landete
    ''' vollständig in jedem nachfolgenden Undo-Eintrag.
    ''' </summary>
    Public NotInheritable Class BrushStroke
        Private ReadOnly _points As StrokePoint()
        Private ReadOnly _pressures As Single()

        ' Parametername und -typ müssen exakt zur Points-Eigenschaft passen, damit System.Text.Json den
        ' Zug konstruktorbasiert wiederherstellen kann (VB kann keine JsonConverter schreiben, siehe FpxService).
        <JsonConstructor>
        Public Sub New(points As IReadOnlyList(Of StrokePoint),
                       Optional pressures As IReadOnlyList(Of Single) = Nothing)
            _points = If(points, CType(Array.Empty(Of StrokePoint)(), IReadOnlyList(Of StrokePoint))).ToArray()
            ' Nur eine Reihe, die zu den Punkten passt UND irgendwo unter vollem Druck liegt, ist eine.
            ' Alles andere zeichnet wie ein Strich ohne Druck - mit genau dem Weg, den es vorher gab.
            If pressures IsNot Nothing AndAlso pressures.Count = _points.Length AndAlso
               pressures.Any(Function(p) p < 0.999F) Then
                _pressures = pressures.Select(Function(p) Math.Max(0.0F, Math.Min(1.0F, p))).ToArray()
            End If
        End Sub

        Public ReadOnly Property Points As IReadOnlyList(Of StrokePoint)
            Get
                Return _points
            End Get
        End Property

        ''' <summary>Der STIFTDRUCK je Punkt, 0 bis 1, oder Nothing. Nothing heißt: überall voller
        ''' Druck - so kommt jeder Strich der Maus an, und so steht er in der Datei (das Feld fehlt).
        ''' Eine eigene Reihe und kein Feld an <see cref="StrokePoint"/>: dort stünde der Wert bei
        ''' jedem Punkt jedes gespeicherten Strichs, auch bei der Maus.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingNull)>
        Public ReadOnly Property Pressures As IReadOnlyList(Of Single)
            Get
                Return _pressures
            End Get
        End Property

        Public ReadOnly Property HasPressure As Boolean
            Get
                Return _pressures IsNot Nothing
            End Get
        End Property

        ''' <summary>Derselbe Zug an anderen Punkten, der Druck geht mit. Für alles, was Striche
        ''' verschiebt, dreht oder beschneidet: ein neuer BrushStroke nur aus den Punkten verlöre ihn
        ''' still, und der Strich würde nach dem Zuschneiden plötzlich überall gleich breit.</summary>
        Public Function WithPoints(points As IReadOnlyList(Of StrokePoint)) As BrushStroke
            Return New BrushStroke(points, _pressures) With {.UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields)}
        End Function

        Public Function Scale(scaleX As Single, scaleY As Single) As BrushStroke
            Return WithPoints(_points.Select(Function(p) p.WithPosition(p.X * scaleX, p.Y * scaleY)).ToList())
        End Function

        ''' <summary>Felder einer neueren Fassung an diesem Strich (siehe RecipeUnknownFields).
        ''' Gesetzt nur beim Lesen; danach unveraendert wie der Strich selbst. Undo-Schnappschuesse
        ''' und Clone teilen die Instanz und damit auch diese Felder.</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)
    End Class

    Public Class RetouchSpot
        Public Property XPixels As Single
        Public Property YPixels As Single
        Public Property RadiusPixels As Single
        Public Property StrengthPercent As Single = 100
        Public Property OpacityPercent As Single = 100
        Public Property FlowPercent As Single = 100
        ' Haerte der Kante: bis hierhin (Prozent des Radius) voll deckend, danach auslaufend. 55
        ' ist die fruehere feste Kante (ImageProcessor.DefaultRetouchHardnessPercent).
        Public Property HardnessPercent As Single = 55
        ''' <summary>"Blur", "Heal" oder <see cref="CloneMode"/>. Stempelpunkte der Fassung 0 stehen als
        ''' "Blur" mit Quellpunkt in der Datei.</summary>
        Public Property Mode As String = "Blur"
        Public Property StrokeId As Integer = 0

        ''' <summary>Art eines Stempelpunkts ab Fassung 1. Sie sagt selbst, dass der Punkt eine Quelle hat:
        ''' die Quelle darf dann auch neben dem Bild liegen, also negativ sein.</summary>
        Public Const CloneMode As String = "Clone"

        ''' <summary>Die Fassung, mit der ein neuer Stempel- oder Verwischpunkt rechnet
        ''' (<see cref="CalculationVersion"/>).</summary>
        Public Const CurrentCalculation As Integer = 1

        ''' <summary>Fassung der Rechnung von Stempel und Verwischen. 0: der Stempel zieht am Bildrand die
        ''' Randfarbe weiter, das Verwischen legt sein Ergebnis ueber das Bild, womit halb durchsichtige
        ''' Stellen dichter werden. 1: wo die Quelle des Stempels neben dem Bild liegt, bleibt das Ziel
        ''' stehen, und das Verwischen mischt samt Deckung. Gesetzt wird sie, wenn der Punkt entsteht; ein
        ''' gespeicherter behaelt seine. Der Reparaturpinsel kennt keinen Unterschied und traegt 0.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property CalculationVersion As Integer = 0

        ''' Klonquelle in Bildpixeln: von hier wird die Textur kopiert. In Fassung 0 heisst ein negativer
        ''' Wert "kein Quellpunkt gesetzt", der Punkt verwischt dann.
        Public Property SourceXPixels As Single = -1
        Public Property SourceYPixels As Single = -1

        Public ReadOnly Property HasCloneSource As Boolean
            Get
                Return (CalculationVersion >= CurrentCalculation AndAlso String.Equals(Mode, CloneMode, StringComparison.OrdinalIgnoreCase)) OrElse
                       (SourceXPixels >= 0 AndAlso SourceYPixels >= 0)
            End Get
        End Property

        Public Function Clone() As RetouchSpot
            Return New RetouchSpot With {
                .XPixels = XPixels, .YPixels = YPixels, .RadiusPixels = RadiusPixels,
                .StrengthPercent = StrengthPercent, .OpacityPercent = OpacityPercent,
                .FlowPercent = FlowPercent, .HardnessPercent = HardnessPercent,
                .Mode = If(String.IsNullOrWhiteSpace(Mode), "Blur", Mode),
                .StrokeId = StrokeId,
                .CalculationVersion = CalculationVersion,
                .SourceXPixels = SourceXPixels, .SourceYPixels = SourceYPixels,
                .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields)
            }
        End Function

        ''' <summary>Felder einer neueren Fassung (siehe RecipeUnknownFields).</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)
    End Class

    Public Class PixelPaintStroke
        Public Property Kind As String = "Brush"
        Public Property XPixels As Single = 0
        Public Property YPixels As Single = 0
        Public Property WidthPixels As Single = 1
        Public Property HeightPixels As Single = 1
        Public Property StrokeColor As String = "#FF000000"
        Public Property EraserFillColor As String = ""
        Public Property StrokeWidth As Single = 24
        Public Property Opacity As Single = 100
        Public Property BlendMode As String = "Normal"
        Public Property FlowPercent As Single = 100
        Public Property HardnessPercent As Single = 100
        Public Property BrushPreset As String = "soft"
        Public Property ShadowEnabled As Boolean = False
        Public Property ShadowOffsetXPercent As Single = 4
        Public Property ShadowOffsetYPercent As Single = 4
        Public Property ShadowBlur As Single = 6
        Public Property ShadowStrength As Single = 100
        Public Property ShadowColor As String = "#80000000"
        Public Property ShadowSizePercent As Single = 100
        Public Property GlowEnabled As Boolean = False
        Public Property GlowBlur As Single = 5
        Public Property GlowStrength As Single = 100
        Public Property GlowColor As String = "#FFFFFF00"
        ''' <summary>Lage von Schatten und Gluehen wie am Objekt (ImageAnnotation.ShadowPlacement).</summary>
        Public Property ShadowPlacement As String = ""
        Public Property GlowPlacement As String = ""
        Public Property Strokes As New List(Of BrushStroke)()

        ''' <summary>Felder einer neueren Fassung (siehe RecipeUnknownFields). Nicht in
        ''' <see cref="ToRenderAnnotation"/>: das ist nur die Form zum Zeichnen.</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        Public Function Clone() As PixelPaintStroke
            Return New PixelPaintStroke With {
                .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields),
                .Kind = If(String.IsNullOrWhiteSpace(Kind), "Brush", Kind),
                .XPixels = XPixels,
                .YPixels = YPixels,
                .WidthPixels = WidthPixels,
                .HeightPixels = HeightPixels,
                .StrokeColor = If(StrokeColor, "#FF000000"),
                .EraserFillColor = If(EraserFillColor, ""),
                .StrokeWidth = StrokeWidth,
                .Opacity = Opacity,
                .BlendMode = If(String.IsNullOrWhiteSpace(BlendMode), "Normal", BlendMode),
                .FlowPercent = FlowPercent,
                .HardnessPercent = HardnessPercent,
                .BrushPreset = If(String.IsNullOrWhiteSpace(BrushPreset), "soft", BrushPreset),
                .ShadowEnabled = ShadowEnabled,
                .ShadowOffsetXPercent = ShadowOffsetXPercent,
                .ShadowOffsetYPercent = ShadowOffsetYPercent,
                .ShadowBlur = ShadowBlur,
                .ShadowStrength = ShadowStrength,
                .ShadowColor = If(ShadowColor, "#80000000"),
                .ShadowSizePercent = ShadowSizePercent,
                .GlowEnabled = GlowEnabled,
                .GlowBlur = GlowBlur,
                .GlowStrength = GlowStrength,
                .GlowColor = If(GlowColor, "#FFFFFF00"),
                .ShadowPlacement = If(ShadowPlacement, ""),
                .GlowPlacement = If(GlowPlacement, ""),
                .Strokes = New List(Of BrushStroke)(Strokes)
            }
        End Function

        Friend Function ToRenderAnnotation() As ImageAnnotation
            Return New ImageAnnotation With {
                .Kind = If(String.IsNullOrWhiteSpace(Kind), "Brush", Kind),
                .XPixels = XPixels,
                .YPixels = YPixels,
                .WidthPixels = WidthPixels,
                .HeightPixels = HeightPixels,
                .StrokeColor = If(StrokeColor, "#FF000000"),
                .EraserFillColor = If(EraserFillColor, ""),
                .StrokeWidth = StrokeWidth,
                .Opacity = Opacity,
                .BlendMode = If(String.IsNullOrWhiteSpace(BlendMode), "Normal", BlendMode),
                .FlowPercent = FlowPercent,
                .HardnessPercent = HardnessPercent,
                .BrushPreset = If(String.IsNullOrWhiteSpace(BrushPreset), "soft", BrushPreset),
                .ShadowEnabled = ShadowEnabled,
                .ShadowOffsetXPercent = ShadowOffsetXPercent,
                .ShadowOffsetYPercent = ShadowOffsetYPercent,
                .ShadowBlur = ShadowBlur,
                .ShadowStrength = ShadowStrength,
                .ShadowColor = If(ShadowColor, "#80000000"),
                .ShadowSizePercent = ShadowSizePercent,
                .GlowEnabled = GlowEnabled,
                .GlowBlur = GlowBlur,
                .GlowStrength = GlowStrength,
                .GlowColor = If(GlowColor, "#FFFFFF00"),
                .ShadowPlacement = If(ShadowPlacement, ""),
                .GlowPlacement = If(GlowPlacement, ""),
                .Strokes = New List(Of BrushStroke)(Strokes)
            }
        End Function
    End Class

    ''' <summary>Wie ein Objekt mitverzerrt wird. Alle Angaben in Prozent des BILDES, nicht des
    ''' Objekts: die Verzerrung wird ja am Bild eingestellt, und ein Objekt, das man danach
    ''' verschiebt, soll dorthin passen, wo es dann liegt.</summary>
    Public Class ObjectWarp
        ''' <summary>"Perspektive", "Gitter" oder "Linien". Leer heisst: keine.</summary>
        Public Property Kind As String = ""

        ''' <summary>Perspektive: die vier Ecken des Bildes nach der Verzerrung, in Bildprozent,
        ''' als x0,y0,x1,y1,x2,y2,x3,y3 (links oben, rechts oben, rechts unten, links unten).</summary>
        Public Property Corners As Double() = New Double() {}

        ''' <summary>Gitter: Spalten und Zeilen, dann je Knoten x,y in Bildprozent.</summary>
        Public Property Columns As Integer = 0
        Public Property Rows As Integer = 0
        Public Property Nodes As Double() = New Double() {}

        ''' <summary>Fassung der örtlichen Verfeinerung (siehe <see cref="RefinedWarpMesh"/>). 0 heißt:
        ''' keine, das Gitter ist allein <see cref="Nodes"/> und rechnet wie in jeder früheren
        ''' Fassung. 1: einzelne Maschen tragen ein feineres Raster, beschrieben durch
        ''' <see cref="RefinedCells"/>, <see cref="RefinedSubdivisions"/> und <see cref="RefinedNodes"/>.
        ''' Das Verflüssigen legt sie für kleine Pinsel an; ohne sie fiele ein Tupfer, der kleiner ist
        ''' als eine Masche, zwischen die Knoten und wirkte je nach Lage gar nicht.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingDefault)>
        Public Property RefinementVersion As Integer = 0

        ''' <summary>Die verfeinerten Maschen, je Masche Zeile mal Spalten plus Spalte, aufsteigend.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingNull)>
        Public Property RefinedCells As Integer() = Nothing

        ''' <summary>Je verfeinerte Masche die Teilung je Richtung (2, 4, 8, 16 oder 32).</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingNull)>
        Public Property RefinedSubdivisions As Integer() = Nothing

        ''' <summary>Je verfeinerte Masche (Teilung + 1) zum Quadrat Knoten, zeilenweise, je Knoten x
        ''' und y: der Versatz in Bildprozent GEGENÜBER der Masche ohne Verfeinerung (ihre zwei
        ''' Dreiecke an dieser Stelle ausgewertet). Was nicht bewegt ist, steht also als 0.</summary>
        <JsonIgnore(Condition:=JsonIgnoreCondition.WhenWritingNull)>
        Public Property RefinedNodes As Double() = Nothing

        ''' <summary>Die zwölf Kontrollpunkte einer mit dem Verformen-Werkzeug erstellten
        ''' Hüllkurve. Das Raster bleibt die maßgebliche Renderdarstellung; diese Werte bewahren
        ''' zusätzlich die editierbaren Ecken und Bézier-Anfasser.</summary>
        Public Property EnvelopePoints As Double() = New Double() {}

        ''' <summary>Linien: je Linie QuelleAx, QuelleAy, QuelleBx, QuelleBy und dasselbe fuer das
        ''' Ziel, alles in Bildprozent.</summary>
        Public Property LineSource As Double() = New Double() {}
        Public Property LineTarget As Double() = New Double() {}

        Public ReadOnly Property IsEmpty As Boolean
            Get
                Select Case Kind
                    Case "Perspektive" : Return Corners Is Nothing OrElse Corners.Length <> 8
                    Case "Gitter" : Return Nodes Is Nothing OrElse Columns < 1 OrElse Rows < 1 OrElse
                                           Nodes.Length <> (Columns + 1) * (Rows + 1) * 2
                    Case "Linien" : Return LineSource Is Nothing OrElse LineTarget Is Nothing OrElse
                                           LineSource.Length < 4 OrElse LineSource.Length <> LineTarget.Length
                    Case Else : Return True
                End Select
            End Get
        End Property

        Public Function Clone() As ObjectWarp
            Return New ObjectWarp With {
                .Kind = Kind,
                .Corners = If(Corners Is Nothing, New Double() {}, CType(Corners.Clone(), Double())),
                .Columns = Columns, .Rows = Rows,
                .Nodes = If(Nodes Is Nothing, New Double() {}, CType(Nodes.Clone(), Double())),
                .RefinementVersion = RefinementVersion,
                .RefinedCells = If(RefinedCells Is Nothing, Nothing, CType(RefinedCells.Clone(), Integer())),
                .RefinedSubdivisions = If(RefinedSubdivisions Is Nothing, Nothing, CType(RefinedSubdivisions.Clone(), Integer())),
                .RefinedNodes = If(RefinedNodes Is Nothing, Nothing, CType(RefinedNodes.Clone(), Double())),
                .EnvelopePoints = If(EnvelopePoints Is Nothing, New Double() {}, CType(EnvelopePoints.Clone(), Double())),
                .LineSource = If(LineSource Is Nothing, New Double() {}, CType(LineSource.Clone(), Double())),
                .LineTarget = If(LineTarget Is Nothing, New Double() {}, CType(LineTarget.Clone(), Double())),
                .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields)}
        End Function

        ''' <summary>Felder einer neueren Fassung (siehe RecipeUnknownFields). Wird die Verzerrung
        ''' im Editor neu gezogen, entsteht ein neues Objekt ohne sie: was die neuere Fassung zur
        ''' alten Verzerrung ablegte, passt nicht zu einer anderen.</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)
    End Class

    ''' <summary>Die Lage einer Ebene: Rechteck, Drehung und Spiegelung im Quellraum. Merkt, wo eine
    ''' Ebene zu Beginn eines Zuges stand (siehe <see cref="ImageAnnotation.MaskAnchor"/>).</summary>
    Public NotInheritable Class AnnotationPlacement
        Public Property XPixels As Single
        Public Property YPixels As Single
        Public Property WidthPixels As Single
        Public Property HeightPixels As Single
        Public Property RotationDegrees As Single
        Public Property FlipHorizontal As Boolean
        Public Property FlipVertical As Boolean

        Public Shared Function FromAnnotation(annotation As ImageAnnotation) As AnnotationPlacement
            If annotation Is Nothing Then Return Nothing
            Return New AnnotationPlacement With {
                .XPixels = annotation.XPixels, .YPixels = annotation.YPixels,
                .WidthPixels = annotation.WidthPixels, .HeightPixels = annotation.HeightPixels,
                .RotationDegrees = annotation.RotationDegrees,
                .FlipHorizontal = annotation.FlipHorizontal, .FlipVertical = annotation.FlipVertical}
        End Function

        ''' <summary>Steht die Ebene noch genau hier? Eine Toleranz von einem Tausendstel fängt die
        ''' Rundung beim Umrechnen ab.</summary>
        Public Function Matches(annotation As ImageAnnotation) As Boolean
            If annotation Is Nothing Then Return False
            Return Math.Abs(XPixels - annotation.XPixels) < 0.001F AndAlso
                   Math.Abs(YPixels - annotation.YPixels) < 0.001F AndAlso
                   Math.Abs(WidthPixels - annotation.WidthPixels) < 0.001F AndAlso
                   Math.Abs(HeightPixels - annotation.HeightPixels) < 0.001F AndAlso
                   Math.Abs(RotationDegrees - annotation.RotationDegrees) < 0.001F AndAlso
                   FlipHorizontal = annotation.FlipHorizontal AndAlso
                   FlipVertical = annotation.FlipVertical
        End Function

        Public Sub ApplyTo(annotation As ImageAnnotation)
            If annotation Is Nothing Then Return
            annotation.XPixels = XPixels : annotation.YPixels = YPixels
            annotation.WidthPixels = WidthPixels : annotation.HeightPixels = HeightPixels
            annotation.RotationDegrees = RotationDegrees
            annotation.FlipHorizontal = FlipHorizontal : annotation.FlipVertical = FlipVertical
        End Sub

        Public Function Clone() As AnnotationPlacement
            Return DirectCast(MemberwiseClone(), AnnotationPlacement)
        End Function
    End Class

    Public Class ImageAnnotation
        Implements INotifyPropertyChanged

        Private _kind As String = "Text"
        Private _text As String = ""
        Private _imagePath As String = ""
        Private _sourceFileName As String = ""
        Private _xPixels As Single = 0
        Private _yPixels As Single = 0
        Private _widthPixels As Single = 480
        Private _heightPixels As Single = 180
        Private _fillColor As String = "#FFFFFFFF"
        Private _strokeColor As String = "#FF000000"
        Private _eraserFillColor As String = ""
        Private _strokeWidth As Single = 0
        Private _frameSizePercent As Single = 0
        Private _frameCornerRadiusPercent As Single = 0
        Private _frameEffect As String = "Einfach"
        Private _frameSymbol As String = ""
        Private _frameSymbolSpacingPercent As Single = 50
        Private _frameMarginPercent As Single = 0
        Private _frameSymbolRotate As Boolean = False
        Private _frameKeylineColor As String = ""
        Private _frameKeylineWidthPercent As Single = 0.25F
        Private _frameKeylineInsetPercent As Single = 0
        Private _frameFilmOrientation As String = "Automatisch"
        Private _fontSizePixels As Single = 48
        Private _fontFamily As String = "Arial"
        Private _opacity As Single = 100
        Private _blendMode As String = "Normal"
        ''' Gehoert die Kontur zum gemischten Teil des Objekts? True = wie bisher, das ganze Objekt geht
        ''' durch den Mischmodus. False = nur die Fuellung mischt sich mit dem Untergrund, die Kontur
        ''' liegt unveraendert (Normal) darueber - so bleibt z.B. ein Rahmen sichtbar, waehrend die
        ''' Flaeche multipliziert oder aufgehellt wird.
        Private _blendIncludesStroke As Boolean = True
        Private _flowPercent As Single = 100
        Private _rotationDegrees As Single = 0
        ' Spiegelung des Objekts um seine eigene Mitte (nicht um die Bildmitte): das Drehen-Werkzeug
        ' wirkt mit seinen vier Knöpfen auf das markierte Objekt, und Spiegeln können die Anfasser nicht.
        Private _flipHorizontal As Boolean = False
        Private _lockAspect As Boolean = True
        Private _flipVertical As Boolean = False
        Private _anchor As String = ""
        ' Wächst das Objekt mit dem Bild mit? Objekte leben im Pixelraum der QUELLE und werden auf die
        ' Ausgabemaße umgerechnet - beim Verkleinern schrumpft ein Wasserzeichen deshalb mit. False
        ' heißt: die Maße gelten für das AUSGEGEBENE Bild, das Wasserzeichen bleibt gleich groß.
        Private _scaleWithImage As Boolean = True
        Private _isVisible As Boolean = True
        Private _isLocked As Boolean = False
        ' Vom Nutzer im Ebenen-Panel vergebener Name. Leer = automatische Beschriftung aus Art/Text/Datei.
        Private _customName As String = ""
        ' Zugehörigkeit zu einer Objekt-Gruppe (leer = keine). Siehe GroupId.
        Private _groupId As String = ""
        ' Ebenenmaske des Objekts (leer = keine). Siehe MaskId.
        Private _maskId As String = ""
        ' Lage der Ebene bei Zugbeginn, nur waehrend eines Zuges gesetzt. Siehe MaskAnchor.
        Private _maskAnchor As AnnotationPlacement = Nothing
        ' Auf die Deckung der Ebene darunter beschränkt? Siehe ClipToLayerBelow.
        Private _clipToLayerBelow As Boolean = False
        ' Stützpunkte eines freien Pfades (leer = keiner). Siehe PathPoints.
        Private _pathPoints As String = ""
        Private _pathClosed As Boolean = False
        Private _id As String = ""
        ' Vorlagenname, aus dem ein Wasserzeichen entstanden ist. Leer = frei angelegt.
        Private _watermarkPresetName As String = ""
        ' Reiner UI-Zustand: gerade wird der Name inline bearbeitet (nicht persistiert, nicht geklont).
        Private _isRenaming As Boolean = False
        Private _hardnessPercent As Single = 100
        Private _brushPreset As String = "soft"
        Private _fillKind As String = "Solid"
        ' Text an Pfaden (nur Kind "Text"): "" = gerade, sonst "Arc"/"Circle"/"Wave" oder
        ' "Free". Die Seite der Grundlinie steht separat in TextPathInverted. Der Pfad wird
        ' aus dem Objektrechteck abgeleitet - Selektion/Anfasser/Verschieben bleiben unveraendert.
        Private _textPathKind As String = ""
        Private _textPathInverted As Boolean
        Private _textPathBend As Single = 50
        Private _textPathStartOffset As Single
        Private _textAlignment As String = "Left"
        Private _letterSpacingPercent As Single
        Private _lineSpacingPercent As Single
        Private _bold As Boolean
        Private _italic As Boolean = False
        Private _allCaps As Boolean = False
        Private _fillColor2 As String = "#FFFFFFFF"
        Private _gradientAngleDegrees As Single = 0
        Private _gradientInverted As Boolean = False
        Private _gradientStops As String = ""
        Private _gradientScalePercent As Single = 100
        Private _gradientOffsetXPercent As Single
        Private _gradientOffsetYPercent As Single
        Private _gradientRepeat As String = ""
        Private _shadowEnabled As Boolean = False
        Private _shadowOffsetXPercent As Single = 4
        Private _shadowOffsetYPercent As Single = 4
        Private _shadowBlur As Single = 6
        Private _shadowStrength As Single = 100
        Private _shadowColor As String = "#80000000"
        Private _shadowRounded As Boolean = False
        Private _shadowCornerRadiusPercent As Single = 20
        Private _shadowSizePercent As Single = 100
        Private _glowEnabled As Boolean = False
        Private _glowBlur As Single = 5
        Private _glowStrength As Single = 100
        Private _glowColor As String = "#FFFFFF00"
        Private _shadowPlacement As String = ""
        Private _glowPlacement As String = ""

        ''' <summary>Eigene Pixel-Anpassungen dieses Objekts (Belichtung, Farbe, Details, Effekte, Filter …).
        ''' Nothing = keine. Ist ein Objekt markiert, bedienen die Regler der Werkzeuge Anpassen/Farbe/Details/
        ''' Effekte/Filter genau diesen Satz statt den des Bildes; ohne Markierung wirken sie wie immer aufs
        ''' ganze Bild. Enthält NUR Pixel-Anpassungen - Geometrie, Auswahl, Objekte bleiben leer (siehe
        ''' ImageAdjustments.PixelAdjustmentProperties).</summary>
        Public Property Adjustments As ImageAdjustments = Nothing

        ''' <summary>Die eigenen Anpassungen dieser Ebene sind AUSGESCHALTET. Sie bleiben vollständig
        ''' erhalten und werden beim Rendern nur übersprungen - dasselbe, was das Auge der Zeile
        ''' „Bildanpassungen" fürs ganze Bild tut. Genau dafür schaltet man sie ab: um zu sehen, wie
        ''' die Ebene ohne sie aussieht.</summary>
        Public Property AdjustmentsHidden As Boolean = False

        ''' Nur bei Kind "Brush"/"Eraser" befüllt. Kein PropertyChanged: die Liste wächst ausschließlich
        ''' beim Malen, und die Vorschau wird dabei ohnehin explizit angestoßen.
        Public Property Strokes As New List(Of BrushStroke)()

        ''' <summary>Felder einer neueren Fassung an diesem Objekt (siehe RecipeUnknownFields). Kein
        ''' PropertyChanged: niemand bearbeitet sie, sie werden nur gelesen und zurueckgeschrieben.</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        Public Event PropertyChanged As PropertyChangedEventHandler Implements INotifyPropertyChanged.PropertyChanged

        Public Property Kind As String
            Get
                Return _kind
            End Get
            Set(value As String)
                SetField(_kind, If(value, "Text"))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(LayerLabel)))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(IconSource)))
            End Set
        End Property

        Public Property Text As String
            Get
                Return _text
            End Get
            Set(value As String)
                SetField(_text, If(value, ""))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(LayerLabel)))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(IconSource)))
            End Set
        End Property

        Public Property ImagePath As String
            Get
                Return _imagePath
            End Get
            Set(value As String)
                SetField(_imagePath, If(value, ""))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(LayerLabel)))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(IconSource)))
            End Set
        End Property

        ''' <summary>Ursprünglicher Dateiname der eingefügten Bild-/SVG-Datei (nur für die Beschriftung).
        ''' Beim .fpx-Speichern wird ImagePath auf den bündel-internen Asset-Namen (assets/aN.ext)
        ''' umgeschrieben - ohne diesen Merker hießen alle Bild-Ebenen nach dem Wiederöffnen „Bild: a0.png".</summary>
        Public Property SourceFileName As String
            Get
                Return _sourceFileName
            End Get
            Set(value As String)
                SetField(_sourceFileName, If(value, ""))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(LayerLabel)))
            End Set
        End Property

        ''' <summary>Diese Ebene ist eine leere MALEBENE: ein durchsichtiges Raster in Bildgröße, das
        ''' erst durch Pinsel, Radierer und Retusche etwas zeigt. Technisch ist sie eine Bild-Ebene wie
        ''' jede andere - der Merker sagt nur, wie sie ENTSTANDEN ist, und daran hängen zwei Dinge: sie
        ''' fängt auf der Leinwand keine Klicks (ihr Rechteck deckt das ganze Bild, und durchsichtig
        ''' wäre nicht zu sehen, was man da greift), und ein Klick auf ihre Zeile führt ins
        ''' Zeichnen-Werkzeug statt ins Verschieben.</summary>
        Public Property IsPaintLayer As Boolean = False

        ''' <summary>TRANSPARENTE PUNKTE SIND GESPERRT: ein Strich, eine Retusche oder ein Entfernen
        ''' bleibt in der Form, die die Ebene schon hat, und kann sie nicht vergrößern. Umgesetzt als
        ''' Nachnahme über den vorhandenen Alphakanal - wo die Ebene durchsichtig ist, wird der
        ''' Vorher-Stand wieder eingeblendet. Der Radiergummi bleibt davon unberührt: er nimmt Deckung
        ''' weg, und das ist keine Vergrößerung.</summary>
        Public Property LockTransparentPixels As Boolean = False

        ''' <summary>Vom Nutzer vergebener Ebenenname; leer = automatische Beschriftung. Ändert LayerLabel.</summary>
        Public Property CustomName As String
            Get
                Return _customName
            End Get
            Set(value As String)
                SetField(_customName, If(value, ""))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(LayerLabel)))
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(EditableName)))
            End Set
        End Property

        ''' <summary>Stabile Kennung des Objekts. Nur intern gebraucht: eine Korrekturebene kann sich
        ''' über <see cref="MaskedAdjustmentLayer.StackAboveAnnotationId"/> darauf beziehen und damit
        ''' IN den Objektstapel einsortiert werden.</summary>
        Public Property Id As String
            Get
                If String.IsNullOrEmpty(_id) Then _id = Guid.NewGuid().ToString("N")
                Return _id
            End Get
            Set(value As String)
                _id = If(value, "")
            End Set
        End Property

        ''' <summary>Zugehörigkeit zu einer Objekt-Gruppe (leer = keine Gruppe). Die Gruppe selbst steht in
        ''' <see cref="ImageAdjustments.AnnotationGroups"/> und trägt Name, Sichtbarkeit und Klappzustand.
        ''' Mitglieder einer Gruppe liegen ZUSAMMENHÄNGEND in der Objektliste - die Gruppe ist damit auch
        ''' ein Z-Order-Block und lässt sich als Ganzes umsortieren.</summary>
        Public Property GroupId As String
            Get
                Return _groupId
            End Get
            Set(value As String)
                SetField(_groupId, If(value, ""))
            End Set
        End Property

        ''' <summary>Ebenenmaske DIESES Objekts: verweist auf eine <see cref="ImageMask"/> in
        ''' <see cref="ImageAdjustments.Masks"/>, genau wie eine Korrekturebene. Leer = keine Maske.
        '''
        ''' Sie begrenzt die Deckung des FERTIG gezeichneten Objekts (nach eigener Verzerrung und
        ''' eigenen Anpassungen) und wird dabei nicht gebacken - das Objekt bleibt unveraendert
        ''' aenderbar, und dieselbe Maske laesst sich mit dem Masken-Pinsel weiter bearbeiten.
        ''' Mehrere Ebenen duerfen sich eine Maske teilen; geloescht wird eine Maske erst, wenn
        ''' weder eine Korrekturebene noch ein Objekt mehr auf sie zeigt.</summary>
        Public Property MaskId As String
            Get
                Return _maskId
            End Get
            Set(value As String)
                SetField(_maskId, If(value, ""))
            End Set
        End Property

        ''' <summary>Wo die Ebene zu Beginn des laufenden ZUGES stand. Nothing außerhalb eines Zuges -
        ''' der Vermerk lebt nur zwischen Anfassen und Loslassen und wird nicht gespeichert.
        '''
        ''' Die Maskendaten wandern erst beim Loslassen mit (EditorViewModelMaskFollow), denn
        ''' ein gemaltes Raster je Mausbewegung neu zu rastern wäre zu teuer. Bis dahin überträgt der
        ''' Renderer die Deckung von dieser Lage auf die aktuelle (<c>ImageProcessor.TryMaskFollowMatrix</c>).
        ''' Vorher blieb eine gemalte Maske während des Zuges stehen und stanzte ihr Loch in alles,
        ''' was man darüberzog (Nutzerbefund).</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property MaskAnchor As AnnotationPlacement
            Get
                Return _maskAnchor
            End Get
            Set(value As AnnotationPlacement)
                SetField(_maskAnchor, value)
            End Set
        End Property

        ''' <summary>Freier Pfad: die Stützpunkte in PROZENT DES OBJEKTRECHTECKS, je Punkt sechs Zahlen
        ''' „ax,ay,einX,einY,ausX,ausY" (Stützpunkt, eingehender Griff, ausgehender Griff), Punkte durch
        ''' Semikolon getrennt. Ein ECKpunkt hat beide Griffe auf seinem Stützpunkt.
        '''
        ''' Prozent DES OBJEKTS und nicht des Bildes: damit machen Verschieben, Skalieren, Drehen,
        ''' Spiegeln und die eigene Verzerrung den Pfad ohne Zutun mit, genau wie bei jeder anderen
        ''' Form. Neu ist allein die Punktliste; am Objekt selbst ändert sich nichts.
        '''
        ''' Genutzt von der Objektart „Path" als Form UND von einem Textobjekt mit
        ''' <see cref="TextPathKind"/> = „Free" als Grundlinie.</summary>
        Public Property PathPoints As String
            Get
                Return _pathPoints
            End Get
            Set(value As String)
                SetField(_pathPoints, If(value, ""))
            End Set
        End Property

        ''' <summary>Ist der freie Pfad geschlossen? Offen wird er trotzdem gefüllt (Skia schließt zum
        ''' Füllen gedanklich) - der Unterschied liegt in der KONTUR, und die ist bei einem Pfad meist
        ''' das Sichtbare.</summary>
        Public Property PathClosed As Boolean
            Get
                Return _pathClosed
            End Get
            Set(value As Boolean)
                SetField(_pathClosed, value)
            End Set
        End Property

        ''' <summary>Schnittmaske: das Objekt erscheint nur dort, wo die Ebene DARUNTER deckt.
        '''
        ''' Basis ist das naechste sichtbare Objekt unter ihm, das nicht selbst beschraenkt ist -
        ''' mehrere beschraenkte Objekte uebereinander teilen sich also dieselbe Basis, wie in einer
        ''' Schnittmasken-Gruppe ueblich. Ohne Basis (das Objekt liegt ganz unten) bleibt der
        ''' Schalter wirkungslos, statt das Objekt verschwinden zu lassen.</summary>
        Public Property ClipToLayerBelow As Boolean
            Get
                Return _clipToLayerBelow
            End Get
            Set(value As Boolean)
                SetField(_clipToLayerBelow, value)
            End Set
        End Property

        ''' <summary>Name der Wasserzeichen-Vorlage, aus der dieses Objekt entstanden ist (leer = keine).
        ''' Damit füllt das Eigenschaften-Panel das Namensfeld wieder vor, wenn das Objekt erneut markiert
        ''' wird - erneutes Speichern überschreibt dann dieselbe Vorlage, statt eine zweite anzulegen.</summary>
        Public Property WatermarkPresetName As String
            Get
                Return _watermarkPresetName
            End Get
            Set(value As String)
                SetField(_watermarkPresetName, If(value, ""))
            End Set
        End Property

        ''' <summary>Reiner UI-Zustand: die Ebene wird im Panel gerade inline umbenannt (steuert die
        ''' Sichtbarkeit von Beschriftung vs. Eingabefeld). Wird nicht gespeichert oder geklont.</summary>
        Public Property IsRenaming As Boolean
            Get
                Return _isRenaming
            End Get
            Set(value As Boolean)
                SetField(_isRenaming, value)
            End Set
        End Property

        ''' <summary>Der bearbeitbare Rohname (= CustomName). BeginLayerRename füllt ihn beim Start mit der
        ''' aktuellen Beschriftung vor, damit das Eingabefeld sich wie ein normales Textfeld verhält. Leert
        ''' der Nutzer das Feld, fällt die Ebene auf die automatische Beschriftung zurück.</summary>
        Public Property EditableName As String
            Get
                Return _customName
            End Get
            Set(value As String)
                CustomName = If(value, "")
            End Set
        End Property

        Public ReadOnly Property LayerLabel As String
            Get
                If Not String.IsNullOrWhiteSpace(_customName) Then Return _customName
                ' Der TYP-Name wird uebersetzt, ein selbst gegebener Name nicht - der steht oben und
                ' kehrt vorher zurueck. So heisst eine Ebene in jeder Sprache nach ihrer Art, waehrend
                ' eine umbenannte Ebene ihren Namen behaelt.
                Dim baseLabel = LocalizationService.T(GermanKindLabel(_kind))
                Dim isSelectionKind = _kind IsNot Nothing AndAlso
                    (_kind.Equals("SelectionFill", StringComparison.OrdinalIgnoreCase) OrElse _kind.Equals("SelectionImage", StringComparison.OrdinalIgnoreCase))
                If isSelectionKind Then
                    ' "Auswahl 3" und "Eingefügtes Bild" stehen im Grundwortlaut im Text.
                    Return If(String.IsNullOrWhiteSpace(_text), baseLabel, GeneratedLayerNames.Display(_text))
                End If
                Dim isTextual = _kind IsNot Nothing AndAlso
                    (_kind.Equals("Text", StringComparison.OrdinalIgnoreCase) OrElse _kind.Equals("Watermark", StringComparison.OrdinalIgnoreCase))
                If isTextual AndAlso Not String.IsNullOrWhiteSpace(_text) Then
                    Dim preview = _text.Trim()
                    If preview.Length > 18 Then preview = preview.Substring(0, 18) & "…"
                    Return $"{baseLabel}: {preview}"
                End If
                If _kind IsNot Nothing AndAlso _kind.Equals("Image", StringComparison.OrdinalIgnoreCase) AndAlso Not String.IsNullOrWhiteSpace(_imagePath) Then
                    Return $"{baseLabel}: {If(String.IsNullOrWhiteSpace(_sourceFileName), IO.Path.GetFileName(_imagePath), _sourceFileName)}"
                End If
                If _kind IsNot Nothing AndAlso _kind.Equals("Svg", StringComparison.OrdinalIgnoreCase) AndAlso Not String.IsNullOrWhiteSpace(_imagePath) Then
                    Return GetSvgLayerLabel(If(String.IsNullOrWhiteSpace(_sourceFileName), _imagePath, _sourceFileName))
                End If
                Return baseLabel
            End Get
        End Property

        Private Shared Function GetSvgLayerLabel(imagePath As String) As String
            Dim sourceName = FormatIconDisplayName(imagePath)
            Dim tag = LocalizationService.Tag(sourceName)
            Return If(String.IsNullOrWhiteSpace(tag), sourceName, tag)
        End Function

        Private Shared Function FormatIconDisplayName(assetPath As String) As String
            Dim fileName = IO.Path.GetFileNameWithoutExtension(assetPath)
            Dim m = Regex.Match(fileName, "^\d+_(?<rest>.+)$")
            Dim name = If(m.Success, m.Groups("rest").Value, fileName)
            Return name.Replace("_", " ").Replace("-", " ")
        End Function

        Public ReadOnly Property IconSource As String
            Get
                Const base As String = "avares://FerrumPix/Assets/Icons/"
                If _kind IsNot Nothing AndAlso _kind.Equals("Svg", StringComparison.OrdinalIgnoreCase) Then
                    Return If(String.IsNullOrWhiteSpace(_imagePath), base & "phosphor/regular/rectangle.svg", _imagePath)
                End If
                If _kind IsNot Nothing AndAlso _kind.Equals("Symbol", StringComparison.OrdinalIgnoreCase) Then
                    Select Case _text
                        Case "♥" : Return base & "phosphor/regular/heart.svg"
                        Case "✓" : Return base & "phosphor/regular/check.svg"
                        Case Else : Return base & "phosphor/regular/star.svg"
                    End Select
                End If
                Select Case If(_kind, "").Trim().ToLowerInvariant()
                    Case "text" : Return base & "phosphor/regular/text-t.svg"
                    Case "watermark" : Return "avares://FerrumPix/Assets/Icons/phosphor/regular/stamp.svg"
                    Case "image", "selectionimage" : Return base & "phosphor/regular/image.svg"
                    Case "qr", "qrcode", "qr-code" : Return base & "phosphor/regular/qr-code.svg"
                    Case "rectangle", "rect", "selectionfill" : Return base & "phosphor/regular/rectangle.svg"
                    Case "roundedrectangle", "rounded-rectangle" : Return base & "phosphor/regular/square.svg"
                    Case "square" : Return base & "phosphor/regular/square.svg"
                    Case "triangle" : Return base & "phosphor/regular/triangle.svg"
                    Case "ellipse", "circle" : Return base & "phosphor/regular/circle.svg"
                    Case "cone" : Return base & "custom/cone.svg"
                    Case "pyramid" : Return base & "phosphor/regular/diamond.svg"
                    Case "trapezoid" : Return base & "custom/trapezoid.svg"
                    Case "diamond" : Return base & "phosphor/regular/diamond.svg"
                    Case "polygon" : Return base & "phosphor/regular/hexagon.svg"
                    Case "star" : Return base & "phosphor/regular/star.svg"
                    Case "doublestar", "double-star" : Return base & "custom/eight-point-star.svg"
                    Case "spiral" : Return base & "phosphor/regular/spiral.svg"
                    Case "droplet" : Return base & "phosphor/regular/drop.svg"
                    Case "ellipsespeechbubble", "ellipse-speech-bubble" : Return base & "phosphor/regular/chat-circle.svg"
                    Case "rectspeechbubble", "rect-speech-bubble" : Return base & "phosphor/regular/chat-centered.svg"
                    Case "speechbubble", "speech-bubble", "sprechblase", "bubble" : Return base & "phosphor/regular/chat.svg"
                    Case "heart" : Return base & "phosphor/regular/heart.svg"
                    Case "cloud" : Return base & "phosphor/regular/cloud.svg"
                    Case "path" : Return base & "phosphor/regular/bezier-curve.svg"
                    Case "line" : Return base & "phosphor/regular/line-segment.svg"
                    Case "arrow" : Return base & "phosphor/regular/arrow-right.svg"
                    Case "frame" : Return base & "phosphor/regular/frame-corners.svg"
                    Case "brush" : Return base & "phosphor/regular/paint-brush.svg"
                    Case "eraser" : Return "avares://FerrumPix/Assets/Icons/phosphor/regular/eraser.svg"
                    Case Else : Return base & "phosphor/regular/rectangle.svg"
                End Select
            End Get
        End Property

        Friend Shared Function GermanKindLabel(kind As String) As String
            Select Case If(kind, "").Trim().ToLowerInvariant()
                Case "text" : Return "Text"
                Case "watermark" : Return "Wasserzeichen"
                Case "image" : Return "Bild"
                Case "rectangle", "rect" : Return "Rechteck"
                Case "roundedrectangle", "rounded-rectangle" : Return "Abgerundetes Rechteck"
                Case "selectionfill", "selectionimage" : Return "Auswahl"
                Case "ellipse", "circle" : Return "Ellipse"
                Case "square" : Return "Quadrat"
                Case "triangle" : Return "Dreieck"
                Case "cone" : Return "Kegel"
                Case "pyramid" : Return "Pyramide"
                Case "trapezoid" : Return "Trapez"
                Case "diamond" : Return "Raute"
                Case "polygon" : Return "Polygon"
                Case "star" : Return "Stern"
                Case "doublestar", "double-star" : Return "Doppelstern"
                Case "spiral" : Return "Spirale"
                Case "droplet" : Return "Tropfen"
                Case "ellipsespeechbubble", "ellipse-speech-bubble" : Return "Ellipse Sprechblase"
                Case "rectspeechbubble", "rect-speech-bubble" : Return "Rechteck Sprechblase"
                Case "speechbubble", "speech-bubble", "sprechblase", "bubble" : Return "Sprechblase"
                Case "heart" : Return "Herz"
                Case "cloud" : Return "Wolke"
                Case "frame" : Return "Rahmen"
                Case "path" : Return "Pfad"
                Case "line" : Return "Linie"
                Case "arrow" : Return "Pfeil"
                Case "brush" : Return "Pinsel"
                Case "eraser" : Return "Radiergummi"
                Case "symbol" : Return "Symbol"
                Case "qr", "qrcode", "qr-code" : Return "QR-Code"
                Case Else : Return If(String.IsNullOrWhiteSpace(kind), "Ebene", kind)
            End Select
        End Function

        Public Property XPixels As Single
            Get
                Return _xPixels
            End Get
            Set(value As Single)
                SetField(_xPixels, value)
            End Set
        End Property

        Public Property YPixels As Single
            Get
                Return _yPixels
            End Get
            Set(value As Single)
                SetField(_yPixels, value)
            End Set
        End Property

        Public Property WidthPixels As Single
            Get
                Return _widthPixels
            End Get
            Set(value As Single)
                SetField(_widthPixels, value)
            End Set
        End Property

        Public Property HeightPixels As Single
            Get
                Return _heightPixels
            End Get
            Set(value As Single)
                SetField(_heightPixels, value)
            End Set
        End Property

        Public Property FillColor As String
            Get
                Return _fillColor
            End Get
            Set(value As String)
                SetField(_fillColor, If(value, "#FFFFFFFF"))
            End Set
        End Property

        Public Property StrokeColor As String
            Get
                Return _strokeColor
            End Get
            Set(value As String)
                SetField(_strokeColor, If(value, "#FF000000"))
            End Set
        End Property

        ''' Farbe, in die der Radiergummi radiert. Leer = altes Verhalten: transparent ausstanzen.
        Public Property EraserFillColor As String
            Get
                Return _eraserFillColor
            End Get
            Set(value As String)
                SetField(_eraserFillColor, If(value, ""))
            End Set
        End Property

        Public Property StrokeWidth As Single
            Get
                Return _strokeWidth
            End Get
            Set(value As Single)
                SetField(_strokeWidth, value)
            End Set
        End Property

        ''' <summary>Staerke des Rahmens in Prozent der kuerzeren Bildkante (0 bis 25). Nur fuer
        ''' Objekte der Art "Frame". Der Rahmen ist ein Objekt wie Text und Form und kein Schritt
        ''' der Pixelkette mehr: nur so steht er in der Ebenenliste, laesst sich abschalten und
        ''' verschwindet nicht mit den ausgeblendeten Globalkorrekturen.</summary>
        Public Property FrameSizePercent As Single
            Get
                Return _frameSizePercent
            End Get
            Set(value As Single)
                SetField(_frameSizePercent, value)
            End Set
        End Property

        ''' <summary>Eckenrundung des Rahmens in Prozent (0 bis 100).</summary>
        Public Property FrameCornerRadiusPercent As Single
            Get
                Return _frameCornerRadiusPercent
            End Get
            Set(value As Single)
                SetField(_frameCornerRadiusPercent, value)
            End Set
        End Property

        ''' <summary>Art des Rahmens: "Einfach", "Doppelt", "Gestrichelt", "Punktiert", "Gezackt",
        ''' "Wellig", "Keyline" oder "Kleinbildfilm".</summary>
        Public Property FrameEffect As String
            Get
                Return _frameEffect
            End Get
            Set(value As String)
                SetField(_frameEffect, If(value, "Einfach"))
            End Set
        End Property

        ''' <summary>Statt einer Linie ein SYMBOL entlang des Rahmens stempeln. Leer heisst: Linie
        ''' wie bisher. Der Wert ist eine der Formen, die es als Objekt auch gibt ("Star", "Heart",
        ''' …) - gezeichnet wird sie mit derselben Routine, es gibt also kein zweites Aussehen.
        '''
        ''' Die Rahmenart bleibt dabei der PFAD: "Einfach" reiht die Symbole gerade auf, "Wellig"
        ''' auf einer Welle, "Doppelt" in zwei Reihen.</summary>
        Public Property FrameSymbol As String
            Get
                Return _frameSymbol
            End Get
            Set(value As String)
                SetField(_frameSymbol, If(value, ""))
            End Set
        End Property

        ''' <summary>Abstand des Rahmens zur Bildkante, in Prozent der kuerzeren Bildseite wie die
        ''' Staerke. 0 heisst: er liegt an der Kante, wie in alten Dateien.</summary>
        Public Property FrameMarginPercent As Single
            Get
                Return _frameMarginPercent
            End Get
            Set(value As Single)
                SetField(_frameMarginPercent, Math.Max(0.0F, Math.Min(40.0F, value)))
            End Set
        End Property

        ''' <summary>Abstand der Symbole in Prozent ihrer Groesse. 0 heisst: sie beruehren sich.</summary>
        Public Property FrameSymbolSpacingPercent As Single
            Get
                Return _frameSymbolSpacingPercent
            End Get
            Set(value As Single)
                SetField(_frameSymbolSpacingPercent, value)
            End Set
        End Property

        ''' <summary>Dreht jedes Symbol in die Laufrichtung des Rahmens. Aus heisst: alle stehen
        ''' aufrecht - bei Herzen und Sternen meist das Gewollte.</summary>
        Public Property FrameSymbolRotate As Boolean
            Get
                Return _frameSymbolRotate
            End Get
            Set(value As Boolean)
                SetField(_frameSymbolRotate, value)
            End Set
        End Property

        ''' <summary>Farbe der feinen Linie beim Rahmen "Keyline", als #AARRGGBB. Leer heisst: im
        ''' Kontrast zur Rahmenfarbe (Schwarz auf hellem, Weiss auf dunklem Rahmen).</summary>
        Public Property FrameKeylineColor As String
            Get
                Return _frameKeylineColor
            End Get
            Set(value As String)
                SetField(_frameKeylineColor, If(value, ""))
            End Set
        End Property

        ''' <summary>Laufrichtung des Filmstreifens beim Rahmen "Kleinbildfilm": "Querformat" setzt die
        ''' Lochreihen oben und unten, "Hochformat" links und rechts, "Automatisch" an die langen Seiten.</summary>
        Public Property FrameFilmOrientation As String
            Get
                Return _frameFilmOrientation
            End Get
            Set(value As String)
                SetField(_frameFilmOrientation, If(String.IsNullOrWhiteSpace(value), "Automatisch", value))
            End Set
        End Property

        ''' <summary>Breite der feinen Linie beim Rahmen "Keyline", in Prozent der kuerzeren Bildseite
        ''' wie Staerke und Randabstand. Unabhaengig von der Staerke: die bestimmt nur den Rand.
        ''' 0 heisst: keine Linie.</summary>
        Public Property FrameKeylineWidthPercent As Single
            Get
                Return _frameKeylineWidthPercent
            End Get
            Set(value As Single)
                SetField(_frameKeylineWidthPercent, Math.Max(0.0F, Math.Min(2.0F, value)))
            End Set
        End Property

        ''' <summary>Lage der feinen Linie beim Rahmen "Keyline": Abstand von der Bildkante in den
        ''' Rand hinein, in Prozent des Platzes, den der Rand neben der Linie frei laesst. 0 heisst:
        ''' an der Innenkante wie in alten Dateien, 100: buendig mit der Aussenkante. Bezogen auf den
        ''' Rand statt auf die Bildseite, damit die Linie bei keiner Staerke aus ihm herausfaellt.</summary>
        Public Property FrameKeylineInsetPercent As Single
            Get
                Return _frameKeylineInsetPercent
            End Get
            Set(value As Single)
                SetField(_frameKeylineInsetPercent, Math.Max(0.0F, Math.Min(100.0F, value)))
            End Set
        End Property

        Public Property FontSizePixels As Single
            Get
                Return _fontSizePixels
            End Get
            Set(value As Single)
                SetField(_fontSizePixels, value)
            End Set
        End Property

        Public Property FontFamily As String
            Get
                Return _fontFamily
            End Get
            Set(value As String)
                SetField(_fontFamily, If(value, "Arial"))
            End Set
        End Property

        Public Property Opacity As Single
            Get
                Return _opacity
            End Get
            Set(value As Single)
                SetField(_opacity, value)
            End Set
        End Property

        Public Property BlendMode As String
            Get
                Return _blendMode
            End Get
            Set(value As String)
                SetField(_blendMode, If(String.IsNullOrWhiteSpace(value), "Normal", value))
            End Set
        End Property

        ''' <summary>Die Verzerrung, die dieses Objekt mitmacht - oder Nothing.
        '''
        ''' Sie gehoert ins REZEPT und nicht in die Pixel. Beim Bild wird eine Gitter- oder
        ''' Linienverzerrung gebacken, weil dort jeder Bildpunkt einzeln wandert und sich das nicht
        ''' als Zahl aufheben laesst. Ein Objekt dagegen wird bei jedem Render neu gezeichnet - es
        ''' kann seine Verzerrung als Angabe behalten und bleibt damit aenderbar: Text laesst sich
        ''' weiter tippen, ein Bildobjekt weiter austauschen.</summary>
        Public Property Warp As ObjectWarp

        ''' <summary>Die EIGENE Verzerrung dieses Objekts - unabhaengig vom Bild.
        '''
        ''' Der Unterschied zu <see cref="Verzerrung"/> ist der Bezug: die dort ist in BILDprozent
        ''' und kommt vom Verzerren des Bildes, das Objekt macht sie nur mit. Diese hier ist in
        ''' Prozent des OBJEKTS und gehoert ihm allein - verschiebt man das Objekt, wandert sie mit,
        ''' statt sich zu aendern. Deshalb zwei Felder und nicht eines: sie beantworten verschiedene
        ''' Fragen und muessen verschieden mitwandern.</summary>
        Public Property OwnWarp As ObjectWarp

        ''' <summary>Wird die Kontur mitgemischt? Siehe _blendIncludesStroke.</summary>
        Public Property BlendIncludesStroke As Boolean
            Get
                Return _blendIncludesStroke
            End Get
            Set(value As Boolean)
                SetField(_blendIncludesStroke, value)
            End Set
        End Property

        ''' <summary>Wo die Kontur zur Objektkante liegt: "Inside", "Center" oder "Outside". Leer heisst
        ''' mittig, so wie jedes Objekt aus der Zeit vor dieser Einstellung (siehe
        ''' ImageProcessor.DrawAnnotationShape).</summary>
        Public Property StrokePosition As String = ""

        ''' <summary>0 bis 100. Bei 100 eine harte Kontur wie bisher, darunter laufen ihre Raender weich aus.</summary>
        Public Property StrokeHardness As Single = 100.0F

        ''' <summary>"Round" oder "Square". Leer heisst: wie die Objektart es schon immer zeichnete
        ''' (Rechteck spitz, Stern und Wolke rund) - alte Dokumente sehen damit unveraendert aus.</summary>
        Public Property StrokeCorners As String = ""

        Public Property FlowPercent As Single
            Get
                Return _flowPercent
            End Get
            Set(value As Single)
                SetField(_flowPercent, value)
            End Set
        End Property

        Public Property RotationDegrees As Single
            Get
                Return _rotationDegrees
            End Get
            Set(value As Single)
                SetField(_rotationDegrees, value)
            End Set
        End Property

        Public Property FlipHorizontal As Boolean
            Get
                Return _flipHorizontal
            End Get
            Set(value As Boolean)
                SetField(_flipHorizontal, value)
            End Set
        End Property

        ''' Seitenverhältnis beim Grössenziehen beibehalten - relevant für Bild-Objekte und
        ''' Wasserzeichen-Bilder (wie "Seitenverhältnis beibehalten" bei Bildgrösse). Standard AN:
        ''' ein verzerrtes Foto ist praktisch nie gewollt; abschalten bleibt jederzeit möglich.
        Public Property LockAspect As Boolean
            Get
                Return _lockAspect
            End Get
            Set(value As Boolean)
                SetField(_lockAspect, value)
            End Set
        End Property

        Public Property FlipVertical As Boolean
            Get
                Return _flipVertical
            End Get
            Set(value As Boolean)
                SetField(_flipVertical, value)
            End Set
        End Property

        Public Property Anchor As String
            Get
                Return _anchor
            End Get
            Set(value As String)
                SetField(_anchor, If(value, ""))
            End Set
        End Property

        ''' <summary>Nur für verankerte Wasserzeichen ausgewertet: True (Vorgabe) rechnet Größe,
        ''' Schriftgröße und Randabstand wie bei jedem Objekt von der Quellauflösung auf die
        ''' Ausgabegröße um - beim Verkleinern schrumpft das Wasserzeichen mit. False lässt sie
        ''' unverändert, die Zahlen gelten dann für das fertige Bild.</summary>
        Public Property ScaleWithImage As Boolean
            Get
                Return _scaleWithImage
            End Get
            Set(value As Boolean)
                SetField(_scaleWithImage, value)
            End Set
        End Property

        ''' <summary>GESPERRT: keine geometrischen Änderungen mehr an diesem Objekt - kein Verschieben,
        ''' Skalieren, Drehen oder Spiegeln, weder per Maus noch über die Regler, und auch nicht als
        ''' Teil einer Gruppen-Transformation. Auswählen, Sichtbarkeit und Aussehen bleiben möglich;
        ''' der Renderer kennt die Sperre gar nicht.</summary>
        Public Property IsLocked As Boolean
            Get
                Return _isLocked
            End Get
            Set(value As Boolean)
                SetField(_isLocked, value)
            End Set
        End Property

        Public Property IsVisible As Boolean
            Get
                Return _isVisible
            End Get
            Set(value As Boolean)
                SetField(_isVisible, value)
            End Set
        End Property

        Public Property HardnessPercent As Single
            Get
                Return _hardnessPercent
            End Get
            Set(value As Single)
                SetField(_hardnessPercent, value)
            End Set
        End Property

        ' Pinsel-Variante nur für Kind="Brush": "soft" (weicher Rundpinsel, Standard) plus die
        ' texturierten Stufe-2-Presets "acrylic"/"sandpaper"/"pencil" (Korn-Textur) und "marker"
        ' (harte, halbtransparente Chisel-Kante). Siehe DrawBrushStroke. Radiergummi ignoriert das.
        Public Property BrushPreset As String
            Get
                Return _brushPreset
            End Get
            Set(value As String)
                SetField(_brushPreset, If(String.IsNullOrWhiteSpace(value), "soft", value.Trim().ToLowerInvariant()))
            End Set
        End Property

        ' "Solid" oder eine Verlaufsform (GradientFillSpec.KindLinear, KindRadial, KindAngle,
        ' KindReflected, KindDiamond); siehe GradientFillSpec und CreateFillGradientShader.
        Public Property FillKind As String
            Get
                Return _fillKind
            End Get
            Set(value As String)
                SetField(_fillKind, If(String.IsNullOrWhiteSpace(value), "Solid", value))
            End Set
        End Property

        ''' <summary>Pfadform fuer Text: "" (gerade), "Arc", "Circle", "Wave" oder "Free" -
        ''' siehe BuildTextPath.</summary>
        Public Property TextPathKind As String
            Get
                Return _textPathKind
            End Get
            Set(value As String)
                SetField(_textPathKind, If(value, ""))
            End Set
        End Property

        ''' <summary>Kehrt die Laufrichtung eines Textpfads um.</summary>
        Public Property TextPathInverted As Boolean
            Get
                Return _textPathInverted
            End Get
            Set(value As Boolean)
                SetField(_textPathInverted, value)
            End Set
        End Property

        ''' <summary>Kruemmung -100..100: bei Bogen/Welle Staerke und Richtung der Biegung,
        ''' beim Kreis die Laufrichtung (negativ = innen/gegen den Uhrzeigersinn).</summary>
        Public Property TextPathBend As Single
            Get
                Return _textPathBend
            End Get
            Set(value As Single)
                SetField(_textPathBend, Math.Max(-100.0F, Math.Min(100.0F, value)))
            End Set
        End Property

        ''' <summary>Startversatz auf dem Pfad in Prozent (0-100): beim Kreis der Startwinkel,
        ''' bei Bogen/Welle die Verschiebung entlang des Pfades.</summary>
        Public Property TextPathStartOffset As Single
            Get
                Return _textPathStartOffset
            End Get
            Set(value As Single)
                SetField(_textPathStartOffset, Math.Max(0.0F, Math.Min(100.0F, value)))
            End Set
        End Property

        ''' <summary>Ausrichtung gerader, mehrzeiliger Texte: Left, Center, Right oder Justify.
        ''' Pfadtext bleibt davon bewusst unberührt, weil dort keine gemeinsame Zeilenkante existiert.</summary>
        Public Property TextAlignment As String
            Get
                Return _textAlignment
            End Get
            Set(value As String)
                Dim normalized = If(value, "Left").Trim()
                If Not String.Equals(normalized, "Center", StringComparison.OrdinalIgnoreCase) AndAlso
                   Not String.Equals(normalized, "Right", StringComparison.OrdinalIgnoreCase) AndAlso
                   Not String.Equals(normalized, "Justify", StringComparison.OrdinalIgnoreCase) Then normalized = "Left"
                SetField(_textAlignment, normalized)
            End Set
        End Property

        ''' <summary>Zeichenabstand in PROZENT DER SCHRIFTGROESSE (-20 bis 200). Prozent statt
        ''' Pixel, damit der Abstand beim Skalieren des Objekts mitwaechst - sonst risse der Text
        ''' bei grosser Schrift auseinander und klebte bei kleiner zusammen.
        ''' Achtung: bei einem Wert ungleich 0 werden die Zeichen EINZELN gesetzt; Kerning und
        ''' Ligaturen entfallen dann. Das ist bei Zeichenabstand ueblich und gewollt.</summary>
        Public Property LetterSpacingPercent As Single
            Get
                Return _letterSpacingPercent
            End Get
            Set(value As Single)
                SetField(_letterSpacingPercent, Math.Max(-20.0F, Math.Min(200.0F, value)))
            End Set
        End Property

        ''' <summary>Zeilenabstand in PROZENT DES GRADS (50 bis 300), gemessen von Grundlinie zu
        ''' Grundlinie, wie der Zeilenabstand in Satzprogrammen. 0 heisst automatisch: der Abstand,
        ''' den die Schrift selbst mitbringt (Oberlaenge, Unterlaenge und Durchschuss aus ihren
        ''' Metriken). Das ist die Vorgabe, und Rezepte ohne dieses Feld setzen damit genau wie
        ''' frueher. Prozent statt Pixel aus demselben Grund wie beim Zeichenabstand.</summary>
        Public Property LineSpacingPercent As Single
            Get
                Return _lineSpacingPercent
            End Get
            Set(value As Single)
                SetField(_lineSpacingPercent, NormalizeLineSpacingPercent(value))
            End Set
        End Property

        ''' <summary>Bringt einen Zeilenabstand in den gueltigen Bereich: 0 und alles, was keine
        ''' Zahl oder nicht positiv ist, bleibt automatisch, sonst 50 bis 300 Prozent.</summary>
        Public Shared Function NormalizeLineSpacingPercent(value As Double) As Single
            If Not Double.IsFinite(value) OrElse value <= 0 Then Return 0.0F
            Return CSng(Math.Max(50.0, Math.Min(300.0, value)))
        End Function

        ''' <summary>Fetter Schriftschnitt. Wirkt nur, wenn die Familie einen hat - Skia stellt
        ''' keinen synthetischen her.</summary>
        Public Property Bold As Boolean
            Get
                Return _bold
            End Get
            Set(value As Boolean)
                SetField(_bold, value)
            End Set
        End Property

        ''' <summary>Kursiver Schriftschnitt. Gilt dieselbe Einschraenkung wie bei Bold.</summary>
        Public Property Italic As Boolean
            Get
                Return _italic
            End Get
            Set(value As Boolean)
                SetField(_italic, value)
            End Set
        End Property

        ''' <summary>Text in Großbuchstaben zeigen, ohne den Wortlaut zu ändern (in Photoshop
        ''' „Alle Großbuchstaben", dort <c>FontCaps</c> 2). Gespeichert bleibt die eingegebene
        ''' Schreibung; gezeichnet und gemessen wird <see cref="DisplayText"/>.</summary>
        Public Property AllCaps As Boolean
            Get
                Return _allCaps
            End Get
            Set(value As Boolean)
                SetField(_allCaps, value)
            End Set
        End Property

        ''' <summary>Der Wortlaut, wie er gezeichnet wird: mit <see cref="AllCaps"/> in
        ''' Großbuchstaben. Eine Funktion und keine Eigenschaft, damit er nicht ins Rezept
        ''' serialisiert wird.</summary>
        Public Function DisplayText() As String
            Return ApplyCaps(Text, AllCaps)
        End Function

        ''' <summary>Großbuchstaben unabhängig von der Spracheinstellung, damit jeder Rechner gleich
        ''' zeichnet. Die Länge bleibt gleich (.NET bildet Zeichen für Zeichen ab, „ß" bleibt „ß"),
        ''' Schreibmarke und Auswahl gelten deshalb für beide Fassungen.</summary>
        Public Shared Function ApplyCaps(text As String, allCaps As Boolean) As String
            If Not allCaps OrElse String.IsNullOrEmpty(text) Then Return text
            Return text.ToUpperInvariant()
        End Function

        Public Property FillColor2 As String
            Get
                Return _fillColor2
            End Get
            Set(value As String)
                SetField(_fillColor2, If(value, "#FFFFFFFF"))
            End Set
        End Property

        Public Property GradientAngleDegrees As Single
            Get
                Return _gradientAngleDegrees
            End Get
            Set(value As Single)
                SetField(_gradientAngleDegrees, value)
            End Set
        End Property

        Public Property GradientInverted As Boolean
            Get
                Return _gradientInverted
            End Get
            Set(value As Boolean)
                SetField(_gradientInverted, value)
            End Set
        End Property

        ''' <summary>Farbstopps des Verlaufs, "#AARRGGBB@Prozent;...". Leer: zwei Stopps aus
        ''' FillColor und FillColor2 (so lesen sich Dateien von vor den Stopps). Siehe
        ''' GradientFillSpec.</summary>
        Public Property GradientStops As String
            Get
                Return _gradientStops
            End Get
            Set(value As String)
                SetField(_gradientStops, If(value, ""))
            End Set
        End Property

        ''' <summary>Groesse des Verlaufs in Prozent des Objekts, 100 spannt ihn genau darueber.</summary>
        Public Property GradientScalePercent As Single
            Get
                Return _gradientScalePercent
            End Get
            Set(value As Single)
                SetField(_gradientScalePercent, GradientFillSpec.ClampScale(value))
            End Set
        End Property

        ''' <summary>Verschiebung der Verlaufsmitte in Prozent der halben Objektbreite.</summary>
        Public Property GradientOffsetXPercent As Single
            Get
                Return _gradientOffsetXPercent
            End Get
            Set(value As Single)
                SetField(_gradientOffsetXPercent, GradientFillSpec.ClampOffset(value))
            End Set
        End Property

        ''' <summary>Verschiebung der Verlaufsmitte in Prozent der halben Objekthoehe.</summary>
        Public Property GradientOffsetYPercent As Single
            Get
                Return _gradientOffsetYPercent
            End Get
            Set(value As Single)
                SetField(_gradientOffsetYPercent, GradientFillSpec.ClampOffset(value))
            End Set
        End Property

        ''' <summary>"" haelt die Randfarbe, "Repeat" wiederholt, "Mirror" wiederholt gespiegelt.</summary>
        Public Property GradientRepeat As String
            Get
                Return _gradientRepeat
            End Get
            Set(value As String)
                SetField(_gradientRepeat, GradientFillSpec.NormalizeRepeat(value))
            End Set
        End Property

        Public Property ShadowEnabled As Boolean
            Get
                Return _shadowEnabled
            End Get
            Set(value As Boolean)
                SetField(_shadowEnabled, value)
            End Set
        End Property

        Public Property ShadowOffsetXPercent As Single
            Get
                Return _shadowOffsetXPercent
            End Get
            Set(value As Single)
                SetField(_shadowOffsetXPercent, value)
            End Set
        End Property

        Public Property ShadowOffsetYPercent As Single
            Get
                Return _shadowOffsetYPercent
            End Get
            Set(value As Single)
                SetField(_shadowOffsetYPercent, value)
            End Set
        End Property

        Public Property ShadowBlur As Single
            Get
                Return _shadowBlur
            End Get
            Set(value As Single)
                SetField(_shadowBlur, value)
            End Set
        End Property

        Public Property ShadowStrength As Single
            Get
                Return _shadowStrength
            End Get
            Set(value As Single)
                SetField(_shadowStrength, value)
            End Set
        End Property

        Public Property ShadowColor As String
            Get
                Return _shadowColor
            End Get
            Set(value As String)
                SetField(_shadowColor, If(value, "#80000000"))
            End Set
        End Property

        Public Property ShadowRounded As Boolean
            Get
                Return _shadowRounded
            End Get
            Set(value As Boolean)
                SetField(_shadowRounded, value)
            End Set
        End Property

        Public Property ShadowCornerRadiusPercent As Single
            Get
                Return _shadowCornerRadiusPercent
            End Get
            Set(value As Single)
                SetField(_shadowCornerRadiusPercent, value)
            End Set
        End Property

        ''' Größe des Schattens in Prozent der Objektgröße. 100 = genau Objektgröße, >100 lässt den
        ''' Schatten (um seine Mitte skaliert) über das Objekt hinauswachsen, <100 verkleinert ihn.
        Public Property ShadowSizePercent As Single
            Get
                Return _shadowSizePercent
            End Get
            Set(value As Single)
                SetField(_shadowSizePercent, value)
            End Set
        End Property

        Public Property GlowEnabled As Boolean
            Get
                Return _glowEnabled
            End Get
            Set(value As Boolean)
                SetField(_glowEnabled, value)
            End Set
        End Property

        Public Property GlowBlur As Single
            Get
                Return _glowBlur
            End Get
            Set(value As Single)
                SetField(_glowBlur, value)
            End Set
        End Property

        Public Property GlowStrength As Single
            Get
                Return _glowStrength
            End Get
            Set(value As Single)
                SetField(_glowStrength, value)
            End Set
        End Property

        Public Property GlowColor As String
            Get
                Return _glowColor
            End Get
            Set(value As String)
                SetField(_glowColor, If(value, "#FFFFFF00"))
            End Set
        End Property

        ''' <summary>Lage des Schattens: "" aussen (unter dem Objekt, wie schon immer), "Inside" innen
        ''' (auf der Flaeche, an der dem Licht zugewandten Kante), "Both" beides mit denselben Werten.
        ''' Siehe ImageProcessor.DrawInnerSilhouetteEffects.</summary>
        Public Property ShadowPlacement As String
            Get
                Return _shadowPlacement
            End Get
            Set(value As String)
                SetField(_shadowPlacement, NormalizeEffectPlacement(value))
            End Set
        End Property

        ''' <summary>Lage des Gluehens, wie <see cref="ShadowPlacement"/>: innen leuchtet die Kante nach
        ''' innen in die Flaeche.</summary>
        Public Property GlowPlacement As String
            Get
                Return _glowPlacement
            End Get
            Set(value As String)
                SetField(_glowPlacement, NormalizeEffectPlacement(value))
            End Set
        End Property

        ''' <summary>"" (aussen), "Inside" oder "Both"; alles andere ist aussen.</summary>
        Public Shared Function NormalizeEffectPlacement(value As String) As String
            Select Case If(value, "").Trim().ToLowerInvariant()
                Case "inside" : Return "Inside"
                Case "both" : Return "Both"
                Case Else : Return ""
            End Select
        End Function

        Public Shared Function EffectDrawsOutside(placement As String) As Boolean
            Return NormalizeEffectPlacement(placement) <> "Inside"
        End Function

        Public Shared Function EffectDrawsInside(placement As String) As Boolean
            Return NormalizeEffectPlacement(placement) <> ""
        End Function

        ''' <summary>Schatten oder Gluehen UNTER dem Objekt (vor ihm gezeichnet).</summary>
        Public Function HasOuterEffects() As Boolean
            Return (ShadowEnabled AndAlso EffectDrawsOutside(ShadowPlacement)) OrElse
                   (GlowEnabled AndAlso EffectDrawsOutside(GlowPlacement))
        End Function

        ''' <summary>Schatten oder Gluehen AUF dem Objekt (nach ihm gezeichnet, auf seine Flaeche beschnitten).</summary>
        Public Function HasInnerEffects() As Boolean
            Return (ShadowEnabled AndAlso EffectDrawsInside(ShadowPlacement)) OrElse
                   (GlowEnabled AndAlso EffectDrawsInside(GlowPlacement))
        End Function

        ''' Strokes wird flach kopiert: die Liste ist neu, die Striche darin werden geteilt. Das ist
        ''' zulässig, weil BrushStroke unveränderlich ist, und hält Undo-Schnappschüsse klein.
        Public Function Clone() As ImageAnnotation
            Return New ImageAnnotation With {
                .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields),
                .Kind = Kind,
                .Text = Text,
                .CustomName = CustomName,
                .Id = Id,
                .GroupId = GroupId,
                .MaskId = MaskId,
                .MaskAnchor = MaskAnchor?.Clone(),
                .ClipToLayerBelow = ClipToLayerBelow,
                .PathPoints = PathPoints,
                .PathClosed = PathClosed,
                .WatermarkPresetName = WatermarkPresetName,
                .FrameSizePercent = FrameSizePercent,
                .FrameCornerRadiusPercent = FrameCornerRadiusPercent,
                .FrameEffect = FrameEffect,
                .FrameSymbol = FrameSymbol,
                .FrameSymbolSpacingPercent = FrameSymbolSpacingPercent,
                .FrameMarginPercent = FrameMarginPercent,
                .FrameSymbolRotate = FrameSymbolRotate,
                .FrameKeylineColor = FrameKeylineColor,
                .FrameKeylineWidthPercent = FrameKeylineWidthPercent,
                .FrameKeylineInsetPercent = FrameKeylineInsetPercent,
                .FrameFilmOrientation = FrameFilmOrientation,
                .Warp = Warp?.Clone(),
                .OwnWarp = OwnWarp?.Clone(),
                .ImagePath = ImagePath,
                .SourceFileName = SourceFileName,
                .IsPaintLayer = IsPaintLayer,
                .LockTransparentPixels = LockTransparentPixels,
                .AdjustmentsHidden = AdjustmentsHidden,
                .XPixels = XPixels,
                .YPixels = YPixels,
                .WidthPixels = WidthPixels,
                .HeightPixels = HeightPixels,
                .FillColor = FillColor,
                .StrokeColor = StrokeColor,
                .EraserFillColor = EraserFillColor,
                .StrokeWidth = StrokeWidth,
                .FontSizePixels = FontSizePixels,
                .FontFamily = FontFamily,
                .Opacity = Opacity,
                .BlendMode = BlendMode,
                .BlendIncludesStroke = BlendIncludesStroke,
                .StrokePosition = StrokePosition,
                .StrokeHardness = StrokeHardness,
                .StrokeCorners = StrokeCorners,
                .FlowPercent = FlowPercent,
                .RotationDegrees = RotationDegrees,
                .FlipHorizontal = FlipHorizontal,
                .LockAspect = LockAspect,
                .FlipVertical = FlipVertical,
                .Adjustments = If(Adjustments Is Nothing, Nothing, Adjustments.Clone()),
                .Anchor = Anchor,
                .ScaleWithImage = ScaleWithImage,
                .IsVisible = IsVisible, .IsLocked = IsLocked,
                .HardnessPercent = HardnessPercent,
                .BrushPreset = BrushPreset,
                .FillKind = FillKind,
                .TextPathKind = TextPathKind,
                .TextPathInverted = TextPathInverted,
                .TextPathBend = TextPathBend,
                .TextPathStartOffset = TextPathStartOffset,
                .TextAlignment = TextAlignment,
                .LetterSpacingPercent = LetterSpacingPercent,
                .LineSpacingPercent = LineSpacingPercent,
                .Bold = Bold,
                .Italic = Italic,
                .AllCaps = AllCaps,
                .FillColor2 = FillColor2,
                .GradientAngleDegrees = GradientAngleDegrees,
                .GradientInverted = GradientInverted,
                .GradientStops = GradientStops,
                .GradientScalePercent = GradientScalePercent,
                .GradientOffsetXPercent = GradientOffsetXPercent,
                .GradientOffsetYPercent = GradientOffsetYPercent,
                .GradientRepeat = GradientRepeat,
                .ShadowEnabled = ShadowEnabled,
                .ShadowOffsetXPercent = ShadowOffsetXPercent,
                .ShadowOffsetYPercent = ShadowOffsetYPercent,
                .ShadowBlur = ShadowBlur,
                .ShadowStrength = ShadowStrength,
                .ShadowColor = ShadowColor,
                .ShadowRounded = ShadowRounded,
                .ShadowCornerRadiusPercent = ShadowCornerRadiusPercent,
                .ShadowSizePercent = ShadowSizePercent,
                .GlowEnabled = GlowEnabled,
                .GlowBlur = GlowBlur,
                .GlowStrength = GlowStrength,
                .GlowColor = GlowColor,
                .ShadowPlacement = ShadowPlacement,
                .GlowPlacement = GlowPlacement,
                .Strokes = New List(Of BrushStroke)(Strokes)
            }
        End Function

        Private Sub SetField(Of T)(ByRef field As T, value As T, <CallerMemberName> Optional propertyName As String = Nothing)
            If EqualityComparer(Of T).Default.Equals(field, value) Then Return
            field = value
            RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(propertyName))
        End Sub
    End Class


    ''' <summary>Eine Gruppe von Objekt-Ebenen: gemeinsamer Name, gemeinsame Sichtbarkeit, gemeinsame
    ''' Auswahl. Die Mitglieder verweisen über <see cref="ImageAnnotation.GroupId"/> hierher und liegen
    ''' ZUSAMMENHÄNGEND in der Objektliste.
    '''
    ''' Die Gruppe ist BEWUSST kein eigener Renderschritt: Deckkraft und Mischmodus auf der Gruppenzeile
    ''' schreiben ihren Wert in jedes Mitglied, statt die Gruppe als Ganzes zu komponieren. Damit bleibt
    ''' der Renderer unberührt (keine zusätzliche bildgroße Ebene je Gruppe). Preis: bei überlappenden
    ''' Mitgliedern stapelt sich Deckkraft an den Überlappungen, anders als bei einer echten
    ''' Photoshop-Gruppe (Entscheidung).</summary>
    Public Class AnnotationGroup
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        ''' <summary>Sichtbarkeit der GRUPPE. Ein Mitglied wird gezeichnet, wenn sein eigenes IsVisible
        ''' UND die Gruppe sichtbar sind (siehe ImageAdjustments.IsAnnotationRenderVisible).</summary>
        Public Property IsVisible As Boolean = True
        ''' <summary>GESPERRT: sperrt die ganze Gruppe. Ein Mitglied ist geometrisch unantastbar, wenn
        ''' sein eigenes IsLocked ODER das der Gruppe gesetzt ist (siehe
        ''' ImageAdjustments.IsAnnotationGeometryLocked).</summary>
        Public Property IsLocked As Boolean = False
        ''' <summary>Reiner Panel-Zustand: Mitglieder eingeklappt. Persistiert, weil er sonst bei jedem
        ''' Öffnen verloren ginge; ohne Wirkung auf das Bild.</summary>
        Public Property IsCollapsed As Boolean = False

        ''' <summary>Deckkraft der GANZEN Gruppe in Prozent, und die Mischmethode, mit der sie als
        ''' Ganzes ins Bild kommt.
        '''
        ''' SOLANGE HIER 100 UND „Normal" STEHT, IST DIE GRUPPE EIN DURCHGRIFF: die Mitglieder werden
        ''' einzeln gezeichnet, genau wie vorher, und eine Korrektur in der Gruppe wirkt weiter auf
        ''' alles unter ihr. Erst ein anderer Wert macht sie zu einem eigenen Renderschritt - dann
        ''' kommen die Mitglieder auf eine eigene Ebene, diese Ebene bekommt Deckkraft und
        ''' Mischmethode, und eine Korrektur darin bleibt in der Gruppe.
        '''
        ''' Diese Regel ist von Photoshop übernommen und hat einen handfesten Grund: sie lässt jedes
        ''' bestehende Dokument Punkt für Punkt so aussehen wie vorher. Eine Gruppe, die immer
        ''' geklammert hätte, würde alte Bilder still verändern.</summary>
        Public Property Opacity As Double = 100
        Public Property BlendMode As String = "Normal"

        ''' <summary>Die Gruppe, in der diese Gruppe LIEGT (leer = oberste Ebene). Damit lassen sich
        ''' Gruppen verschachteln; die Kette wird über <see cref="ImageAdjustments.GroupChainOf"/>
        ''' gelesen, und die fängt auch einen Ring ab.</summary>
        Public Property ParentGroupId As String = ""

        ''' <summary>Die Maske der GANZEN Gruppe - dieselbe <c>ImageMask</c> wie an einem Objekt, nur
        ''' auf die Gruppenebene angewandt. Sie deckt damit alles ab, was die Gruppe zeichnet, statt
        ''' jedes Mitglied einzeln. Leer = keine.</summary>
        Public Property MaskId As String = ""

        ''' <summary>Nur während eines Zuges gesetzt und nie gespeichert: die bisherige Bewegung der
        ''' Gruppe im Quellraum. Der Renderer bildet die Deckung der Gruppenmaske damit live ab, die
        ''' Daten der Maske gehen erst beim Loslassen mit. Das Gegenstück zu
        ''' <see cref="ImageAnnotation.MaskAnchor"/>.</summary>
        <System.Text.Json.Serialization.JsonIgnore>
        Public Property MaskFollow As SkiaSharp.SKMatrix?

        ''' <summary>Wirkt die Gruppe als eigener Renderschritt? Die EINE Stelle, an der das
        ''' entschieden wird - Renderer, Kompositor-Grenze und Panel fragen sie alle.
        '''
        ''' Eine MASKE zwingt sie ebenfalls dazu: eine Deckung braucht eine Ebene, auf der sie wirken
        ''' kann. Ohne diese Zeile wäre eine Gruppenmaske bei voller Deckkraft wirkungslos.</summary>
        Public Function IsRenderStep() As Boolean
            If Opacity < 99.95 Then Return True
            If Not String.IsNullOrEmpty(MaskId) Then Return True
            Return Not String.Equals(If(BlendMode, "Normal").Trim(), "Normal", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Felder einer neueren Fassung (siehe RecipeUnknownFields).</summary>
        <JsonExtensionData>
        Public Property UnknownFields As Dictionary(Of String, System.Text.Json.JsonElement)

        Public Function Clone() As AnnotationGroup
            Return New AnnotationGroup With {
                .Id = Id, .Name = Name, .IsVisible = IsVisible, .IsLocked = IsLocked, .IsCollapsed = IsCollapsed,
                .Opacity = Opacity, .BlendMode = BlendMode, .MaskId = MaskId,
                .ParentGroupId = ParentGroupId,
                .MaskFollow = MaskFollow,
                .UnknownFields = RecipeUnknownFields.CopyOf(UnknownFields)
            }
        End Function
    End Class


    Friend Module AnnotationLayoutHelpers
        Friend Function NormalizeAnnotationAnchor(value As String) As String
            Select Case If(value, "").Trim()
                Case "TopLeft", "Top", "TopRight", "Left", "Center", "Right", "BottomLeft", "Bottom", "BottomRight"
                    Return value.Trim()
                Case Else
                    Return "BottomRight"
            End Select
        End Function

        Friend Function ComputeAnnotationRect(sourceWidth As Integer, sourceHeight As Integer, kind As String, annotation As ImageAnnotation) As SKRect
            Dim width = Math.Max(1.0F, annotation.WidthPixels)
            Dim height = Math.Max(1.0F, annotation.HeightPixels)
            Dim normalizedKind = If(kind, "").Trim().ToLowerInvariant()
            Dim x As Single
            Dim y As Single

            ' Der Rahmen umfasst IMMER das ganze Bild. Er traegt zwar Position und Groesse wie jedes
            ' Objekt, benutzt sie aber nicht: ein Rahmen, den man verschieben kann, ist keiner mehr,
            ' und nach einem Zuschnitt oder einer neuen Leinwandgroesse soll er ohne Zutun wieder an
            ' der Kante sitzen.
            If normalizedKind = "frame" Then
                Return New SKRect(0, 0, Math.Max(1, sourceWidth), Math.Max(1, sourceHeight))
            End If

            If normalizedKind = "watermark" Then
                Dim offsetX = annotation.XPixels
                Dim offsetY = annotation.YPixels
                Select Case NormalizeAnnotationAnchor(annotation.Anchor)
                    Case "TopLeft"
                        x = offsetX : y = offsetY
                    Case "Top"
                        x = (sourceWidth - width) / 2.0F + offsetX : y = offsetY
                    Case "TopRight"
                        x = sourceWidth - width - offsetX : y = offsetY
                    Case "Left"
                        x = offsetX : y = (sourceHeight - height) / 2.0F + offsetY
                    Case "Center"
                        x = (sourceWidth - width) / 2.0F + offsetX : y = (sourceHeight - height) / 2.0F + offsetY
                    Case "Right"
                        x = sourceWidth - width - offsetX : y = (sourceHeight - height) / 2.0F + offsetY
                    Case "BottomLeft"
                        x = offsetX : y = sourceHeight - height - offsetY
                    Case "Bottom"
                        x = (sourceWidth - width) / 2.0F + offsetX : y = sourceHeight - height - offsetY
                    Case Else
                        x = sourceWidth - width - offsetX : y = sourceHeight - height - offsetY
                End Select
            Else
                x = annotation.XPixels
                y = annotation.YPixels
            End If

            Return New SKRect(x, y, x + width, y + height)
        End Function

        ''' <summary>Gegenstück zu <see cref="ComputeAnnotationRect"/>: rechnet eine ABSOLUTE Lage
        ''' zurück in die Anker-Abstände, mit denen ein Wasserzeichen gespeichert wird. Beide
        ''' Richtungen gehören zusammen an EINE Stelle - eine gespiegelte Formel in der Oberfläche
        ''' liefe unweigerlich auseinander, und genau das ist bereits passiert: der Klickbereich lag
        ''' an den Abständen (also oben links), das Wasserzeichen selbst an seinem Anker.</summary>
        Friend Function ComputeAnnotationOffsets(sourceWidth As Double, sourceHeight As Double, anchor As String,
                                                 x As Double, y As Double, width As Double, height As Double) As (X As Double, Y As Double)
            Dim w = Math.Max(1.0, width)
            Dim h = Math.Max(1.0, height)
            Dim offsetX As Double
            Dim offsetY As Double

            Select Case NormalizeAnnotationAnchor(anchor)
                Case "TopLeft"
                    offsetX = x : offsetY = y
                Case "Top"
                    offsetX = x - (sourceWidth - w) / 2.0 : offsetY = y
                Case "TopRight"
                    offsetX = sourceWidth - w - x : offsetY = y
                Case "Left"
                    offsetX = x : offsetY = y - (sourceHeight - h) / 2.0
                Case "Center"
                    offsetX = x - (sourceWidth - w) / 2.0 : offsetY = y - (sourceHeight - h) / 2.0
                Case "Right"
                    offsetX = sourceWidth - w - x : offsetY = y - (sourceHeight - h) / 2.0
                Case "BottomLeft"
                    offsetX = x : offsetY = sourceHeight - h - y
                Case "Bottom"
                    offsetX = x - (sourceWidth - w) / 2.0 : offsetY = sourceHeight - h - y
                Case Else
                    offsetX = sourceWidth - w - x : offsetY = sourceHeight - h - y
            End Select

            Return (offsetX, offsetY)
        End Function
    End Module

End Namespace
