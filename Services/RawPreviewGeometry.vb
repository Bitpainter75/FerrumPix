Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.CompilerServices
Imports Avalonia.Media.Imaging
Imports FerrumPix.Models

Namespace Services

    ''' <summary>Der Zuschnitt eines Rezepts an der eingebetteten Vorschau einer RAW-Datei.
    '''
    ''' Der Betrachter zeigt ab Werk die Vorschau der Kamera und legt nur die gespeicherte
    ''' Vierteldrehung darauf. Ein Zuschnitt soll dort ebenso zu sehen sein. Das geht genau dann ohne
    ''' Entwicklung, wenn die Geometrie nur aus Zuschnitten, Vierteldrehungen und Spiegelungen besteht
    ''' und die Vorschau denselben Ausschnitt zeigt wie die Entwicklung (gleiches Seitenverhaeltnis);
    ''' manche Kameras betten bei 16:9 eine schon beschnittene Vorschau ein.</summary>
    Friend NotInheritable Class RawPreviewGeometry

        Private Sub New()
        End Sub

        ' Welches Anzeigebild welche Geometrie traegt. Am Bild selbst vermerkt, nicht am Pfad: es
        ' wandert durch Vorlauf, Diashow und Vergleich, und das Rezept auf der Platte kann inzwischen
        ' ein anderes sein. Der Eintrag vergeht mit dem Bild.
        Private Shared ReadOnly _applied As New ConditionalWeakTable(Of Bitmap, ImageAdjustments)()

        ''' <summary>Der Lader vermerkt, dass dieses Anzeigebild die Geometrie wirklich traegt.</summary>
        Friend Shared Sub NoteApplied(shown As Bitmap, geometry As ImageAdjustments)
            If shown IsNot Nothing AndAlso geometry IsNot Nothing Then _applied.AddOrUpdate(shown, geometry)
        End Sub

        ''' <summary>Die Geometrie, die der Lader an diesem Anzeigebild angewandt hat; Nothing, wenn es
        ''' hoechstens die Vierteldrehung traegt. Aus den Massen ist das nicht zu schliessen: eine
        ''' 16:9-Vorschau sieht so breit aus wie ein 16:9-Zuschnitt aus 3:2.</summary>
        Friend Shared Function AppliedTo(shown As Bitmap) As ImageAdjustments
            Dim geometry As ImageAdjustments = Nothing
            If shown IsNot Nothing Then _applied.TryGetValue(shown, geometry)
            Return geometry
        End Function

        ''' <summary>So weit duerfen zwei Seitenverhaeltnisse auseinanderliegen und trotzdem dasselbe
        ''' Bild meinen: Vorschau und Entwicklung unterscheiden sich um ein paar Randpunkte.</summary>
        Private Const ShapeTolerance As Double = 0.015

        Friend Shared Function SameShape(widthA As Double, heightA As Double, widthB As Double, heightB As Double) As Boolean
            If widthA <= 0 OrElse heightA <= 0 OrElse widthB <= 0 OrElse heightB <= 0 Then Return False
            Dim ratio = (widthA / heightA) / (widthB / heightB)
            Return Math.Abs(ratio - 1.0) <= ShapeTolerance
        End Function

        ''' <summary>Nur Zuschnitte, Vierteldrehungen und Spiegelungen, oder gar keine Schritte.</summary>
        Friend Shared Function IsPlain(recipe As ImageAdjustments) As Boolean
            Return Steps(recipe).All(Function(s) IsCrop(s) OrElse
                                         (IsTransform(s) AndAlso Math.Abs(s.Adjustments.StraightenDegrees) < 0.0001F))
        End Function

        Friend Shared Function HasCrop(recipe As ImageAdjustments) As Boolean
            Return Steps(recipe).Any(Function(s) IsCrop(s))
        End Function

        Friend Shared Function HasFlip(recipe As ImageAdjustments) As Boolean
            Return Steps(recipe).Any(Function(s) IsTransform(s) AndAlso (s.Adjustments.FlipHorizontal OrElse s.Adjustments.FlipVertical))
        End Function

        ''' <summary>Die Masse, auf die sich die Geometrie bezieht: die des Rezepts, sonst die der
        ''' Entwicklung, aufrecht. (0,0), wenn sie nicht zu haben sind.</summary>
        Friend Shared Function ReferenceSize(path As String, recipe As ImageAdjustments) As (Width As Integer, Height As Integer)
            If recipe IsNot Nothing AndAlso recipe.SourceWidthPixels > 0 AndAlso recipe.SourceHeightPixels > 0 Then
                Return (CInt(recipe.SourceWidthPixels), CInt(recipe.SourceHeightPixels))
            End If
            Dim size = ImageProcessor.GetOrientedImageSize(path)
            ' Sensorrand und Format der Kamera schneidet die Entwicklung vor jeder Geometrie ab; ohne
            ' Rezept stehen beide an (ImageAdjustments.ForUneditedRaw).
            Dim choice = ImageProcessor.LensChoiceFrom(If(recipe, New ImageAdjustments With {.RawSensorEdgeCrop = True, .RawCameraAspectCrop = True}))
            Dim edge = RawDecodeService.SensorEdgeCropFor(path, choice)
            If Not edge.HasValue Then Return size
            Dim width = size.Width - edge.Value.Left - edge.Value.Right
            Dim height = size.Height - edge.Value.Top - edge.Value.Bottom
            Return If(width < 16 OrElse height < 16, size, (width, height))
        End Function

        ''' <summary>Die Geometrie, die an der Vorschau dieser RAW-Datei zu sehen sein soll, mit den
        ''' Bezugsmassen; Nothing ohne Zuschnitt oder wenn sie sich an der Vorschau nicht genau
        ''' nachstellen laesst. Dann bleibt es bei der Vierteldrehung.</summary>
        ''' <param name="recipeKey">Pfad oder Schluessel der Variante.</param>
        Friend Shared Function ForFile(path As String, recipeKey As String) As ImageAdjustments
            If Not RawSidecarService.Exists(path) Then Return Nothing
            Dim recipe = RawSidecarService.TryRead(recipeKey)
            If recipe Is Nothing OrElse Not HasCrop(recipe) OrElse Not IsPlain(recipe) Then Return Nothing
            Dim reference = ReferenceSize(path, recipe)
            If reference.Width <= 0 OrElse reference.Height <= 0 Then Return Nothing
            Return New ImageAdjustments With {
                .GeometryOperations = recipe.GeometryOperations,
                .SourceWidthPixels = reference.Width,
                .SourceHeightPixels = reference.Height}
        End Function

        Private Shared Function Steps(recipe As ImageAdjustments) As IEnumerable(Of GeometryOperation)
            If recipe?.GeometryOperations Is Nothing Then Return Enumerable.Empty(Of GeometryOperation)()
            Return recipe.GeometryOperations.Where(Function(s) s?.Adjustments IsNot Nothing)
        End Function

        Private Shared Function IsCrop(operation As GeometryOperation) As Boolean
            Return String.Equals(operation.Kind, "crop", StringComparison.OrdinalIgnoreCase)
        End Function

        Private Shared Function IsTransform(operation As GeometryOperation) As Boolean
            Return String.Equals(operation.Kind, "transform", StringComparison.OrdinalIgnoreCase)
        End Function

    End Class

End Namespace
