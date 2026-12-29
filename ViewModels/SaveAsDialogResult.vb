Namespace ViewModels

    Public Class SaveAsDialogResult
        ''' <summary>Datei-Metadaten (EXIF/XMP) der Quelle in die Zieldatei uebernehmen -
        ''' der Knopf "EXIF" im Uebernehmen-Bereich des Dialogs.</summary>
        Public Property PreserveMetadata As Boolean = True
        ''' <summary>Was die Zieldatei selbst traegt, aus der Zeile "Uebernehmen" (SaveImage).</summary>
        Public Property MetadataParts As Services.ImageProcessor.SavedMetadataParts = Services.ImageProcessor.SavedMetadataParts.All
        ''' <summary>Urheberrechtshinweis fuer die geschriebenen Dateien. LEER heisst: das
        ''' Feld bleibt unangetastet - genau so ist es im Formular gemeint.</summary>
        Public Property Copyright As String = ""
        Public Property BaseName As String
        Public Property Format As String
        Public Property JpgQuality As Integer
        ''' <summary>Farbtiefe der Datei, 8 oder 16 Bit je Kanal. 16 nur, wenn der Dialog die Wahl
        ''' angeboten hat (Format und Quelle geben es her); ImageProcessor.SaveImage schreibt sie
        ''' auch dann nur, wenn die Kette ein tiefes Bild bis ans Ende gebracht hat.</summary>
        Public Property BitDepth As Integer = 8
        ''' <summary>Nur beim Konvertieren nach JPEG XL: unbearbeitete JPEG verlustfrei umpacken,
        ''' statt sie mit der Qualitaet oben neu zu kodieren.</summary>
        Public Property LosslessJpegToJxl As Boolean = False
        ''' <summary>Nur beim Konvertieren, nicht beim Ziel DNG: Entrauschen mit Modell wie in
        ''' "Exportieren nach". Nothing heisst ohne.</summary>
        Public Property Denoise As Services.DenoiseModelService.DenoiseRequest
        ''' <summary>Nur beim Konvertieren nach "DNG linear": die Objektivkorrektur in die Datei
        ''' rechnen (LinearDngConversionService).</summary>
        Public Property LensCorrection As Boolean

        ''' <summary>Das Format "DNG linear" im Konvertieren-Dialog: eine RAW als lineare DNG
        ''' (LinearDngConversionService), ohne dnglab.</summary>
        Public Const LinearDngFormat As String = "DNG linear"

        ''' <summary>Ist das Ziel "DNG linear"?</summary>
        Public ReadOnly Property IsLinearDng As Boolean
            Get
                Return String.Equals(Format, LinearDngFormat, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
        ''' Zielort: "Local" (Ordner) oder "Immich" (Upload als neues Asset).
        Public Property Target As String = "Local"
        Public Property TargetFolder As String = ""

        ''' Einzeloptionen: welche Katalog-Metadaten auf die neue
        ''' Datei übernommen werden. Standard alles an = bisheriges Verhalten.
        Public Property CopyRating As Boolean = True
        Public Property CopyFavorite As Boolean = True
        Public Property CopyColorLabel As Boolean = True
        Public Property CopyPickState As Boolean = True
        Public Property CopyKeywords As Boolean = True

        ''' <summary>Dateinamen-Muster für Stapel-Ziele (leer = Originalname); nur von den
        ''' Stapel-Dialogen befüllt, der Einzel-Speichern-Dialog hat sein eigenes Namensfeld.</summary>
        Public Property NamePattern As String = ""

        Public ReadOnly Property MetaCopy As CatalogMetaCopyOptions
            Get
                Return New CatalogMetaCopyOptions With {
                    .CopyRating = CopyRating,
                    .CopyFavorite = CopyFavorite,
                    .CopyColorLabel = CopyColorLabel,
                    .CopyPickState = CopyPickState,
                    .CopyKeywords = CopyKeywords
                }
            End Get
        End Property

        Public ReadOnly Property Extension As String
            Get
                Select Case If(Format, "").Trim().ToUpperInvariant()
                    Case "PNG"
                        Return ".png"
                    Case "WEBP"
                        Return ".webp"
                    Case "JXL"
                        Return ".jxl"
                    Case "TIFF"
                        Return ".tif"
                    Case "FPX"
                        Return ".fpx"
                    Case "PDF"
                        Return ".pdf"
                    Case "PSD"
                        Return ".psd"
                    Case "DNG", "DNG LINEAR"
                        Return ".dng"
                    Case Else
                        Return ".jpg"
                End Select
            End Get
        End Property

        ''' <summary>True, wenn ein druckfertiges PDF geschrieben wird (eine Seite, Seitenlayout aus
        ''' den zuletzt im Druckdialog gewählten Optionen). Wie FPX kein Immich-Ziel.</summary>
        Public ReadOnly Property IsPdf As Boolean
            Get
                Return String.Equals(Format, "PDF", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>True, wenn als nicht-destruktives FerrumPix-Projekt (.fpx-Bündel) gespeichert wird.</summary>
        Public ReadOnly Property IsFpx As Boolean
            Get
                Return String.Equals(Format, "FPX", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ''' <summary>True, wenn als Photoshop-Datei mit Ebenen geschrieben wird. Wie FPX und PDF kein
        ''' Immich-Ziel: Immich führt Bild-Assets, keine Arbeitsdateien.</summary>
        Public ReadOnly Property IsPsd As Boolean
            Get
                Return String.Equals(Format, "PSD", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        Public ReadOnly Property FileName As String
            Get
                Return BaseName & Extension
            End Get
        End Property
    End Class

End Namespace
