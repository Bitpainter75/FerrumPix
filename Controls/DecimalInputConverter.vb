Imports System.Globalization
Imports System.Text
Imports Avalonia.Data.Converters

Namespace Controls

    ''' <summary>
    ''' Uebersetzt zwischen dem Text eines Zahlenfelds und seinem Wert. Punkt und Komma gelten beide als
    ''' Dezimalzeichen, gleich welche Region eingestellt ist: "0.5" und "0,5" sind 0,5. Mit der Region
    ''' allein gelesen waere das jeweils andere Zeichen eine Tausendertrennung, aus "0.5" wuerde 5.
    '''
    ''' Tausendertrennung ist ein Zeichen, wenn es mehrfach vorkommt, wenn danach noch das andere folgt,
    ''' oder wenn genau drei Ziffern dahinter stehen und das Feld grosse Werte, aber keine drei
    ''' Nachkommastellen kennt: "1.250" ist als Bildbreite 1250.
    ''' </summary>
    Friend NotInheritable Class DecimalInputConverter
        Implements IValueConverter

        Private ReadOnly _field As SliderValueUpDown

        Friend Sub New(field As SliderValueUpDown)
            _field = field
        End Sub

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim number As Decimal
            ' Regler einer Erweiterung koennen drei Nachkommastellen zeigen (F3); dort bleibt es eine Zahl.
            Dim decimals = 0
            Dim format = If(_field.FormatString, "")
            If format.StartsWith("F"c) Then Integer.TryParse(format.AsSpan(1), decimals)
            Dim groupsPossible = decimals < 3 AndAlso Math.Max(Math.Abs(_field.Maximum), Math.Abs(_field.Minimum)) >= 1000D
            If TryParse(TryCast(value, String), groupsPossible, _field.NumberFormat, number) Then Return number
            Throw New FormatException()
        End Function

        ''' Wie NumericUpDown ohne eigenen Umsetzer.
        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            If value Is Nothing Then Return Nothing
            Dim format = If(_field.FormatString, "")
            If format.Contains("{0") Then Return String.Format(_field.NumberFormat, format, value)
            Return DirectCast(value, Decimal).ToString(format, _field.NumberFormat)
        End Function

        ''' <param name="groupsPossible">Das Feld nimmt Werte ab 1000 an und zeigt weniger als drei
        ''' Nachkommastellen: drei Ziffern hinter dem Zeichen sind dort eine Tausendergruppe.</param>
        Friend Shared Function TryParse(text As String, groupsPossible As Boolean, numberFormat As NumberFormatInfo, ByRef number As Decimal) As Boolean
            number = 0D
            If String.IsNullOrWhiteSpace(text) Then Return False
            Dim format = If(numberFormat, NumberFormatInfo.CurrentInfo)
            ' Zeichen einer Region, die weder Punkt noch Komma benutzt, und ein eigenes Minuszeichen.
            If format.NegativeSign.Length > 0 Then text = text.Replace(format.NegativeSign, "-")
            text = text.Replace(ChrW(&H2212), "-"c)
            If format.NumberDecimalSeparator <> "." AndAlso format.NumberDecimalSeparator <> "," Then text = text.Replace(format.NumberDecimalSeparator, ".")

            Dim cleaned As New StringBuilder(text.Length)
            For Each c In text
                If Char.IsWhiteSpace(c) OrElse c = "'"c OrElse c = ChrW(&H2019) OrElse c = ChrW(&H66C) Then Continue For
                cleaned.Append(c)
            Next
            Dim compact = cleaned.ToString()

            Dim last = compact.LastIndexOfAny({"."c, ","c})
            If last >= 0 Then
                Dim separator = compact(last)
                Dim before = compact.Substring(0, last)
                Dim after = compact.Substring(last + 1)
                Dim isGroup = before.Contains(separator)
                If Not isGroup AndAlso groupsPossible AndAlso before.IndexOfAny({"."c, ","c}) < 0 Then
                    Dim whole = before.TrimStart("-"c, "+"c)
                    isGroup = after.Length = 3 AndAlso after.All(AddressOf Char.IsAsciiDigit) AndAlso
                              whole.Length >= 1 AndAlso whole.Length <= 3 AndAlso whole(0) <> "0"c
                End If
                compact = before.Replace(".", "").Replace(",", "") & If(isGroup, "", ".") & after
            End If
            Return Decimal.TryParse(compact, NumberStyles.AllowLeadingSign Or NumberStyles.AllowDecimalPoint Or NumberStyles.AllowExponent,
                                    CultureInfo.InvariantCulture, number)
        End Function

    End Class

End Namespace
