Imports System
Imports System.IO
Imports SkiaSharp
Imports Svg
Imports Svg.Model
Imports Svg.Skia

Namespace Services

    ''' Rastert SVG-Dateien zu PNG, da SkiaSharps eigener Codec kein SVG (Vektorformat)
    ''' dekodieren kann. Liefert wie RawPreviewService einen dekodierbaren MemoryStream,
    ''' den die bestehenden Thumbnail-/Vorschau-Pfade wie ein normales Bild weiterverarbeiten.
    Public Class SvgPreviewService

        Public Shared Function IsSupportedSvg(filePath As String) As Boolean
            Return String.Equals(Path.GetExtension(filePath), ".svg", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Laedt eine SVG-Datei, ohne etwas ausserhalb von ihr zu lesen. Jede Stelle, die eine
        ''' SVG zeichnet, laedt sie hierueber oder ueber die Fassung fuer einen Datenstrom.</summary>
        Public Shared Function LoadSelfContained(svg As SKSvg, filePath As String) As SKPicture
            BlockExternalResources()
            Return svg.Load(filePath, SelfContainedParameters())
        End Function

        ''' <summary>Dasselbe fuer einen Datenstrom.</summary>
        Public Shared Function LoadSelfContained(svg As SKSvg, stream As Stream) As SKPicture
            BlockExternalResources()
            Return svg.Load(stream, SelfContainedParameters())
        End Function

        ''' <summary>Verweise im Dokument und data:-Adressen gehen, alles andere nicht. Die Regel erben
        ''' auch SVG, die als data:-Adresse in der Datei stecken.</summary>
        Private Shared Function SelfContainedParameters() As SvgParameters
            Return New SvgParameters(Nothing, Nothing, Nothing, New SvgDocumentLoadOptions With {
                .ExternalResources = SvgExternalResourcePolicy.SameDocumentAndDataOnly})
        End Function

        ''' <summary>Die zweite Sperre: diese Schalter der Bibliothek gelten fuer das ganze Programm. XML-
        ''' Entitaeten und einige Verweise (etwa an Animationen) fragen nur sie, nicht die Regel am
        ''' Dokument.</summary>
        Private Shared Sub BlockExternalResources()
            SvgDocument.ResolveExternalXmlEntites = ExternalType.None
            SvgDocument.ResolveExternalImages = ExternalType.None
            SvgDocument.ResolveExternalElements = ExternalType.None
        End Sub

        ''' Rastert die SVG auf die längere Kante = maxDimension (Vektorgrafik verliert dabei
        ''' nichts, daher wird - anders als bei Rasterbildern - auch hochskaliert).
        ''' Liefert einen MemoryStream mit PNG-Daten (Position 0) oder Nothing bei Fehler.
        Public Shared Function ExtractPreview(filePath As String, Optional maxDimension As Integer = 2048) As MemoryStream
            Try
                Using svg As New SKSvg()
                    Dim picture = LoadSelfContained(svg, filePath)
                    If picture Is Nothing Then Return Nothing

                    Dim bounds = picture.CullRect
                    If bounds.Width <= 0 OrElse bounds.Height <= 0 Then Return Nothing

                    Dim longest = Math.Max(bounds.Width, bounds.Height)
                    Dim scale = CSng(maxDimension / CDbl(longest))

                    Dim ms As New MemoryStream()
                    If Not svg.Save(ms, SKColors.Transparent, SKEncodedImageFormat.Png, 100, scale, scale) Then Return Nothing
                    ms.Position = 0
                    Return ms
                End Using
            Catch
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
