Imports System
Imports System.Globalization
Imports Avalonia.Data
Imports Avalonia.Data.Converters
Imports Avalonia.Media
Imports FerrumPix.ViewModels

Namespace Converters

    ''' <summary>Wandelt eine Avalonia.Media.Color in einen SolidColorBrush - Avalonia konvertiert
    ''' Color nicht automatisch nach IBrush, daher schlug z.B. Background="{Binding}" auf einer
    ''' Farb-Sammlung (Zuletzt-verwendete-Farben) mit einer Bindungsfehlermeldung fehl.</summary>
    Public Class ColorToBrushConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            If TypeOf value Is Color Then Return New SolidColorBrush(CType(value, Color))
            If TypeOf value Is IBrush Then Return value
            Return BindingOperations.DoNothing
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Zeigt den uebersetzten Text einer Auswahlliste, deren WERTE deutsch sind.
    '''
    ''' Die Listen der Auswahlfelder - Mischmodi, Weissabgleich, Neuberechnung, Rahmenstil - fuehren
    ''' den deutschen Text gleichzeitig als gespeicherten Wert: er steht in der Einstellungsdatei, im
    ''' Rezept und in jedem Select Case. Uebersetzt man die Liste selbst, passt der Vergleich nicht
    ''' mehr. Deshalb wird nur die ANZEIGE uebersetzt, der Wert bleibt, wie er ist.</summary>
    Public Class TranslateConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim text = TryCast(value, String)
            If String.IsNullOrEmpty(text) Then Return value
            Return Services.LocalizationService.T(text)
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Zeigt ein Seitenverhaeltnis mit dem Dezimalzeichen der Region; der Wert bleibt sein
    ''' Name (Services.CropAspectRatios).</summary>
    Public Class CropAspectNameConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Return Services.CropAspectRatios.DisplayName(TryCast(value, String))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Zeigt den uebersetzten Anzeigetext zu einem SUCHFELD-Namen.
    '''
    ''' Die Auswahlliste im Suchdialog fuehrt die Feldnamen als Wert - "Width", "Person", "Place".
    ''' Sie stehen so in jeder gespeicherten Suche und in jedem Select Case und duerfen sich nicht
    ''' aendern, standen aber bis hierher auch genau so in der Oberflaeche: englisch, mitten in einem
    ''' deutschen Dialog. Uebersetzt wird deshalb nur die ANZEIGE.</summary>
    Public Class SearchFieldLabelConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Return Services.SearchCondition.FieldLabel(TryCast(value, String))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Dasselbe fuer den Vergleich: aus "Contains" wird "enthaelt", die Zeichen bleiben.</summary>
    Public Class SearchOperatorLabelConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Return Services.SearchCondition.OperatorLabel(TryCast(value, String))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class AppModeToVisibilityConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            If value Is Nothing OrElse parameter Is Nothing Then Return False
            If Not TypeOf value Is AppMode Then Return False
            Dim mode = CType(value, AppMode)
            Dim parsed As AppMode
            If [Enum].TryParse(parameter.ToString(), parsed) Then
                Return mode = parsed
            End If
            Return False
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class EditorToolEqualsConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            If value Is Nothing OrElse parameter Is Nothing Then Return False

            Dim currentTool As EditorTool
            Dim targetTool As EditorTool
            If Not [Enum].TryParse(value.ToString(), currentTool) Then Return False
            If Not [Enum].TryParse(parameter.ToString(), targetTool) Then Return False
            Return currentTool = targetTool
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Wahr, wenn ALLE gebundenen Werte wahr sind.
    '''
    ''' Gebraucht dort, wo zwei Bedingungen dieselbe Sichtbarkeit bestimmen: das Werkzeug muss die
    ''' Gruppe zeigen, UND sie darf nicht ausgeblendet sein. Zwei IsVisible an einem Element gibt es
    ''' nicht, und die Bedingung im ViewModel zusammenzufassen hiesse, fuer jede Gruppe eine eigene
    ''' Eigenschaft anzulegen.</summary>
    Public Class AllTrueConverter
        Implements IMultiValueConverter

        Public Function Convert(values As IList(Of Object), targetType As Type, parameter As Object,
                                culture As Globalization.CultureInfo) As Object Implements IMultiValueConverter.Convert
            If values Is Nothing Then Return False
            For Each v In values
                If Not TypeOf v Is Boolean Then Return False
                If Not CBool(v) Then Return False
            Next
            Return True
        End Function
    End Class

    ''' <summary>Die Breite einer Kachel im Filmstreifen. Gebunden werden das Seitenverhaeltnis des
    ''' Bildes und der Schalter aus den Einstellungen.
    '''
    ''' Aus steht die Kachel wie immer bei 148 x 100. An behaelt sie die Hoehe, und die Breite folgt
    ''' dem Bild: 96 Punkte Bildhoehe (100 abzueglich des Rahmens von zwei mal zwei) mal Verhaeltnis,
    ''' plus der Rahmen. Bei 3:2 kommt dabei genau die alte Breite heraus. Gekappt zwischen 1:2 und
    ''' 5:2: ein Panorama soll den Streifen nicht allein fuellen, ein Streifen von einem Bild nicht
    ''' zu schmal zum Treffen werden. Was darueber hinausgeht, wird wie bisher zugeschnitten.
    ''' Unbekanntes Verhaeltnis (Ordner, noch nichts geladen) bekommt die alte Breite.</summary>
    Public Class FilmstripTileWidthConverter
        Implements IMultiValueConverter

        Public Const DefaultWidth As Double = 148
        Private Const ImageHeight As Double = 96
        Private Const FrameWidth As Double = 4
        Private Const MinAspect As Double = 0.5
        Private Const MaxAspect As Double = 2.5

        Public Function Convert(values As IList(Of Object), targetType As Type, parameter As Object,
                                culture As Globalization.CultureInfo) As Object Implements IMultiValueConverter.Convert
            If values Is Nothing OrElse values.Count < 2 Then Return DefaultWidth
            If Not TypeOf values(1) Is Boolean OrElse Not CBool(values(1)) Then Return DefaultWidth
            ' Dritter Wert, wahlweise: der Streifen steht senkrecht. Dann bleibt jede Kachel in der
            ' festen Breite, sonst ragte eine breite ueber den schmalen Streifen hinaus.
            If values.Count > 2 AndAlso TypeOf values(2) Is Boolean AndAlso CBool(values(2)) Then Return DefaultWidth
            If Not TypeOf values(0) Is Double Then Return DefaultWidth
            Return WidthFor(CDbl(values(0)))
        End Function

        Public Shared Function WidthFor(aspect As Double) As Double
            If Double.IsNaN(aspect) OrElse aspect <= 0 Then Return DefaultWidth
            Dim clamped = Math.Clamp(aspect, MinAspect, MaxAspect)
            Return Math.Round(ImageHeight * clamped) + FrameWidth
        End Function
    End Class

    ''' <summary>Wahr, wenn der Parameter NICHT in der gebundenen Komma-Liste steht.
    '''
    ''' Fuer das Ausblenden von Anpassungsgruppen: gebunden wird die Liste der versteckten
    ''' Schluessel, der Parameter ist der Schluessel dieser Gruppe. Eine Liste statt vieler
    ''' Eigenschaften - eine neue Gruppe kostet dann keine Zeile im ViewModel.</summary>
    Public Class NotInListConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object,
                                culture As Globalization.CultureInfo) As Object Implements IValueConverter.Convert
            Dim key = TryCast(parameter, String)
            If String.IsNullOrWhiteSpace(key) Then Return True
            Dim list = TryCast(value, String)
            If String.IsNullOrWhiteSpace(list) Then Return True
            For Each part In list.Split(","c)
                If String.Equals(part.Trim(), key.Trim(), StringComparison.OrdinalIgnoreCase) Then Return False
            Next
            Return True
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object,
                                    culture As Globalization.CultureInfo) As Object Implements IValueConverter.ConvertBack
            Throw New NotSupportedException()
        End Function
    End Class

    ''' <summary>Das Gegenteil von <see cref="NotInListConverter"/>: wahr, wenn der Parameter in der
    ''' gebundenen Komma-Liste steht. Fuer den Vergleichsknopf der Anpassungsgruppen
    ''' (EditorViewModel.ComparingAdjustmentGroups).</summary>
    Public Class InListConverter
        Implements IValueConverter

        Private Shared ReadOnly Inverse As New NotInListConverter()

        Public Function Convert(value As Object, targetType As Type, parameter As Object,
                                culture As Globalization.CultureInfo) As Object Implements IValueConverter.Convert
            If String.IsNullOrWhiteSpace(TryCast(parameter, String)) Then Return False
            Return Not CBool(Inverse.Convert(value, targetType, parameter, culture))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object,
                                    culture As Globalization.CultureInfo) As Object Implements IValueConverter.ConvertBack
            Throw New NotSupportedException()
        End Function
    End Class

    Public Class StringEqualsConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            If value Is Nothing OrElse parameter Is Nothing Then Return False
            Return String.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase)
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class ZoomLevelToTextConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            If TypeOf value Is Double Then
                Return $"{CInt(CDbl(value) * 100)}%"
            End If
            Return "100%"
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class SliderFillWidthConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim parts = If(parameter?.ToString(), "").Split("|"c)
            If parts.Length <> 3 Then Return 0.0

            Dim minimum, maximum, width As Double
            If Not Double.TryParse(parts(0), NumberStyles.Float, CultureInfo.InvariantCulture, minimum) Then Return 0.0
            If Not Double.TryParse(parts(1), NumberStyles.Float, CultureInfo.InvariantCulture, maximum) Then Return 0.0
            If Not Double.TryParse(parts(2), NumberStyles.Float, CultureInfo.InvariantCulture, width) Then Return 0.0
            If maximum <= minimum Then Return 0.0
            Dim current = If(TypeOf value Is Double, CDbl(value), minimum)
            Dim ratio = Math.Max(0, Math.Min(1, (current - minimum) / (maximum - minimum)))
            Return width * ratio
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class SliderThumbLeftConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim parts = If(parameter?.ToString(), "").Split("|"c)
            If parts.Length <> 4 Then Return 0.0

            Dim minimum, maximum, width, thumbSize As Double
            If Not Double.TryParse(parts(0), NumberStyles.Float, CultureInfo.InvariantCulture, minimum) Then Return 0.0
            If Not Double.TryParse(parts(1), NumberStyles.Float, CultureInfo.InvariantCulture, maximum) Then Return 0.0
            If Not Double.TryParse(parts(2), NumberStyles.Float, CultureInfo.InvariantCulture, width) Then Return 0.0
            If Not Double.TryParse(parts(3), NumberStyles.Float, CultureInfo.InvariantCulture, thumbSize) Then Return 0.0
            If maximum <= minimum Then Return 0.0
            Dim current = If(TypeOf value Is Double, CDbl(value), minimum)
            Dim ratio = Math.Max(0, Math.Min(1, (current - minimum) / (maximum - minimum)))
            Return width * ratio - thumbSize / 2.0
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class RatingThresholdConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim rating As Integer = 0
            Dim threshold As Integer = 1
            If value IsNot Nothing Then
                Integer.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, rating)
            End If
            If parameter IsNot Nothing Then
                Integer.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, threshold)
            End If
            Return rating >= threshold
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class RatingStarGlyphConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim rating As Integer = 0
            Dim threshold As Integer = 1
            If value IsNot Nothing Then
                Integer.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, rating)
            End If
            If parameter IsNot Nothing Then
                Integer.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, threshold)
            End If

            Return If(rating >= threshold, "★", "☆")
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class StringNotEmptyToBoolConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Return Not String.IsNullOrEmpty(TryCast(value, String))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Rohdatum aus ExifData ("yyyy:MM:dd HH:mm:ss") in die Anzeigeform der aktuellen Sprache.
    ''' Bewusst erst beim Rendern: ExifData wird zwischengespeichert, eine beim Einlesen formatierte
    ''' Zeichenkette bliebe nach einem Sprachwechsel im alten Format stehen.</summary>
    Public Class ExifDateConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Return Services.ExifService.FormatExifDate(TryCast(value, String))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    Public Class BoolToWidthConverter
        Implements IValueConverter

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim parts = If(parameter?.ToString(), "").Split("|"c)
            If parts.Length <> 2 Then Return 440.0
            Dim trueValue As Double
            Dim falseValue As Double
            If Not Double.TryParse(parts(0), NumberStyles.Float, CultureInfo.InvariantCulture, trueValue) Then trueValue = 760.0
            If Not Double.TryParse(parts(1), NumberStyles.Float, CultureInfo.InvariantCulture, falseValue) Then falseValue = 440.0
            Return If(TypeOf value Is Boolean AndAlso CBool(value), trueValue, falseValue)
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Die Einrueckung einer Zeile der Ordnerliste aus ihrer Tiefe.
    '''
    ''' Als Konverter und nicht als Wert im Zeilenobjekt: die Einrueckung ist eine Frage der
    ''' DARSTELLUNG, und die Tiefe ist die Angabe, die dahintersteht. Ein fertiger Rand im ViewModel
    ''' hiesse, dort ueber Bildpunkte zu entscheiden.</summary>
    Public Class FolderDepthToMarginConverter
        Implements IValueConverter

        ''' <summary>Wie weit eine Stufe einrueckt. 22 Punkte: so breit ist der Aufklapp-Knopf samt
        ''' seinem Abstand, damit ein Kind buendig unter dem Titel seiner Gruppe beginnt.</summary>
        Private Const StepWidth As Double = 22

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim depth = 0
            If value IsNot Nothing AndAlso Integer.TryParse(value.ToString(), depth) Then
                depth = Math.Max(0, Math.Min(4, depth))
            End If
            Return New Avalonia.Thickness(depth * StepWidth, 0, 0, 0)
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

    ''' <summary>Die Belichtung in BLENDENSTUFEN, fuer das Zahlenfeld neben dem Regler.
    '''
    ''' Der Regler selbst laeuft von -125 bis +125, und das ist keine willkuerliche Skala: 25 Punkte
    ''' sind genau eine Blendenstufe. Dieselbe Rechnung steht an zwei weiteren Stellen, und beide
    ''' muessen mit dieser hier uebereinstimmen - <c>XmpPresetService</c> liest crs:Exposure2012 mal
    ''' 25 ein, und <c>ImageProcessorPointOps</c> rechnet beim Anwenden Exposure / 100 * 4. Der volle
    ''' Weg sind damit plus/minus 5 Stufen, genau Adobes Bereich.
    '''
    ''' NUR DIE ANZEIGE WIRD UMGERECHNET. Der gespeicherte Wert bleibt die Punktzahl: er steht so im
    ''' Rezept, in der Beistelldatei, in den Presets und in den Zwischenspeicher-Schluesseln. Ein
    ''' Umstellen der Eigenschaft selbst hiesse, jeden dieser Staende umzurechnen.</summary>
    Public Class ExposureStopsConverter
        Implements IValueConverter

        ''' <summary>Punkte je Blendenstufe - die Zahl steht bei der Anpassung selbst, damit es sie
        ''' nicht zweimal gibt.</summary>
        Private Shared ReadOnly Property PointsPerStop As Double
            Get
                Return Services.ImageAdjustments.ExposurePointsPerStop
            End Get
        End Property

        ''' <summary>Die Zahl hinter dem gebundenen Wert. Ueber IConvertible statt ueber den Text:
        ''' das Zahlenfeld reicht ein Decimal herein und die Eigenschaft ein Double, und ein Umweg
        ''' ueber ToString haengt am Dezimaltrennzeichen der eingestellten Sprache.</summary>
        Private Shared Function AsNumber(value As Object, ByRef number As Double) As Boolean
            If value Is Nothing Then Return False
            Try
                number = System.Convert.ToDouble(value, CultureInfo.InvariantCulture)
                Return True
            Catch
                Return False
            End Try
        End Function

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim points As Double
            If Not AsNumber(value, points) Then Return BindingOperations.DoNothing
            Return CDec(points / PointsPerStop)
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Dim stops As Double
            If Not AsNumber(value, stops) Then Return BindingOperations.DoNothing
            Return stops * PointsPerStop
        End Function
    End Class


End Namespace
