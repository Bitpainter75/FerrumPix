Imports System.IO

Namespace ViewModels

    ''' <summary>Auswahl aus dem Dialog "Filter anwenden" (Galerie, Stapelverarbeitung).</summary>
    Public Class BatchFilterDialogResult
        ''' <summary>Der Haken "gespeicherte Bearbeitung mitrechnen", festgehalten beim Bestaetigen.
        ''' Er steht im Auftrag und nicht nur im Dialog: zwischen Bestaetigen und Lauf kann ein
        ''' Modell geladen werden, und der Dialogwert gehoert dann womoeglich schon einem anderen.</summary>
        Public Property ApplyPendingBaked As Boolean
        ''' <summary>Datei-Metadaten (EXIF/XMP) der Quelle in die Zieldatei uebernehmen -
        ''' der Knopf "EXIF" im Uebernehmen-Bereich des Dialogs.</summary>
        Public Property PreserveMetadata As Boolean = True
        ''' <summary>Was die Zieldatei selbst traegt, aus der Zeile "Uebernehmen" (SaveImage).</summary>
        Public Property MetadataParts As Services.ImageProcessor.SavedMetadataParts = Services.ImageProcessor.SavedMetadataParts.All
        ''' <summary>Urheberrechtshinweis fuer die geschriebenen Dateien. LEER heisst: das
        ''' Feld bleibt unangetastet - genau so ist es im Formular gemeint.</summary>
        Public Property Copyright As String = ""

        Public Const SourceFilter As String = "Filter"
        Public Const SourceXmpPreset As String = "XmpPreset"
        Public Const SourceLut As String = "Lut"
        ''' <summary>Eine im Anpassen-Werkzeug gespeicherte Regler-Zusammenstellung. Sie liegt als
        ''' Datei im Ordner der Anpassungen (AdjustmentPresetStore) und wird über ihre KENNUNG
        ''' gefunden (<see cref="PresetId"/>), ohne Kennung über DisplayName; PresetPath bleibt
        ''' leer.</summary>
        Public Const SourceAdjustmentPreset As String = "AdjustmentPreset"
        ''' <summary>Automatische Bildverbesserung: keine Vorgabe-Datei, sondern die Messung des
        ''' Editors ("Auto") - die Reglerwerte werden PRO BILD gemessen, nicht aus einer Vorlage.</summary>
        Public Const SourceAuto As String = "Auto"
        ''' <summary>Kein Look: der Lauf besteht allein aus dem Entrauschen darunter. Nur in
        ''' "Filter anwenden" und nur mit einem Entrausch-Modell - ohne beides waere ein Lauf, der
        ''' die Bilder unveraendert neu schreibt.</summary>
        Public Const SourceNone As String = "None"

        ''' <summary>Woher der Look kommt: eingebauter Filter, Anpassungsvorlage, XMP-Preset (.xmp)
        ''' oder LUT (.cube).</summary>
        Public Property SourceKind As String = SourceFilter

        ''' <summary>Name des Filters bzw. des Presets - landet bei "Neue Dateien" auch im Dateinamen.</summary>
        Public Property DisplayName As String = ""

        ''' <summary>Pfad der .xmp-/.cube-Datei; leer bei eingebauten Filtern und bei
        ''' Anpassungsvorlagen (die stehen in den Einstellungen, nicht in einer Datei).</summary>
        Public Property PresetPath As String = ""

        ''' <summary>Die Kennung der Anpassungsvorlage. Über sie findet der Lauf die Vorlage auch
        ''' nach dem Verschieben oder Umbenennen, und zwei gleichen Namens in verschiedenen Ordnern
        ''' bleiben auseinander. Leer bei jeder anderen Quelle und bei einem Auftrag von früher;
        ''' dann gilt DisplayName.</summary>
        Public Property PresetId As String = ""

        ''' <summary>Wirkung in Prozent. Nur für Filter und LUT - ein XMP-Preset und eine
        ''' Anpassungsvorlage sind Sammlungen einzelner Regler und kennen keinen gemeinsamen
        ''' Mischregler.</summary>
        Public Property Strength As Integer = 100

        ''' <summary>Entrauschen mit Modell, zusaetzlich zum Look; Nothing heisst aus. Es gilt
        ''' unabhaengig von der Quelle oben und wird vor dem Look gerechnet.</summary>
        Public Property Denoise As Services.DenoiseModelService.DenoiseRequest = Nothing

        ''' <summary>True: Originale werden überschrieben (Format, Ziel und Namenszusatz entfallen).</summary>
        Public Property Overwrite As Boolean = False

        Public Property AppendNameToFileName As Boolean = True
        Public Property Format As String = "JPG"
        Public Property JpgQuality As Integer = 90
        ''' Farbtiefe der Datei, 8 oder 16 Bit je Kanal (siehe SaveAsDialogResult.BitDepth).
        Public Property BitDepth As Integer = 8

        ''' <summary>Zielort für neue Dateien: "Local" (Ordner) oder "Immich" (Upload als neues Asset).</summary>
        Public Property Target As String = "Local"
        Public Property TargetFolder As String = ""

        ''' <summary>Welche Katalog-Metadaten die Kopie vom Original übernimmt (Zeile „Übernehmen").
        ''' Beim Überschreiben ohne Bedeutung - die Datei behält ihren Katalog-Eintrag.</summary>
        Public Property CopyRating As Boolean = True
        Public Property CopyFavorite As Boolean = True
        Public Property CopyColorLabel As Boolean = True
        Public Property CopyPickState As Boolean = True
        Public Property CopyKeywords As Boolean = True

        ''' <summary>Dateinamen-Muster für die Zieldateien (leer = Originalname behalten).</summary>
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
                    Case Else
                        Return ".jpg"
                End Select
            End Get
        End Property

        ''' <summary>Der Namenszusatz für neue Dateien ("foto.jpg" -> "foto_Vintage.jpg"). Leer, wenn er
        ''' nicht gewünscht ist. Zeichen, die in Dateinamen nicht erlaubt sind, werden ersetzt - der
        ''' eingebaute Filter "S/W" würde sonst einen Unterordner aufmachen.</summary>
        Public ReadOnly Property FileNameSuffix As String
            Get
                If Overwrite OrElse Not AppendNameToFileName Then Return ""
                Dim name = If(DisplayName, "").Trim()
                If name.Length = 0 Then Return ""
                For Each c In Path.GetInvalidFileNameChars()
                    name = name.Replace(c, "-"c)
                Next
                name = name.Replace(" "c, "-"c)
                Return "_" & name
            End Get
        End Property

    End Class

End Namespace
