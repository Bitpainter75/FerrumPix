Imports System.Collections.Generic
Imports FerrumPix.Services

Namespace ViewModels

    Public Enum AppDialogKind
        Message
        Input
        Rename
        SaveAs
        FileConflict
        BatchRename
        Search
        BatchConvert
        BatchResize
        BatchFilter
        WatermarkPreset
        ExportTo
        SetPlace
        GpxTrack
        CaptureDate
        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe
        ''' (ImageDescriptionService).</summary>
        ImageDescription
        ''' <summary>"Metadaten entfernen" mit der Wahl, wie weit (Datei, Beistelldatei, Katalog).</summary>
        RemoveMetadata
        ''' <summary>Bewertung, Etikett, Markierung und Stichwoerter zwischen Datei und Katalog
        ''' uebertragen, in die eine oder die andere Richtung.</summary>
        CatalogTransfer
        ''' <summary>Datei und Katalog fuer EIN Bild nebeneinander (MetadataCompareViewModel).</summary>
        CompareMetadata
        ''' <summary>Modell herunterladen: Frage, Grafikkarte, Fortschritt und Ergebnis in einem
        ''' Dialog (MainWindowViewModelModelDownload.vb).</summary>
        ModelDownload
        ''' <summary>Importieren (MainWindowViewModelImport.vb).</summary>
        Import
        ''' <summary>Sichern und Wiederherstellen (MainWindowViewModelBackup.vb).</summary>
        Backup
        Restore
        ''' <summary>Die Liste der Tastenkuerzel hinter F1 (ShortcutsView, dieselbe wie in den
        ''' Einstellungen).</summary>
        Shortcuts
        ''' <summary>Erweiterungen aus dem Index herunterladen
        ''' (MainWindowViewModelExtensionDownload.vb).</summary>
        ExtensionDownload
        ''' <summary>Das Ende der Protokolldatei zum Markieren und Kopieren
        ''' (MainWindowViewModelDiagnosticLog.vb).</summary>
        DiagnosticLog
        ''' <summary>"Anpassung speichern" im Editor: Name und Auswahl der Regler, die die Vorlage
        ''' enthaelt (AdjustmentPresetSaveDialogViewModel).</summary>
        AdjustmentPresetSave
        ''' <summary>"Anpassungen verwalten": Ordnerbaum und Anpassungen des Ordners mit Anlegen,
        ''' Umbenennen, Verschieben, Loeschen, Import und Export
        ''' (AdjustmentPresetManagerViewModel).</summary>
        AdjustmentPresetManager
        ''' <summary>Wasserzeichen verwalten: die Vorlagen anlegen und pflegen
        ''' (WatermarkManagerViewModel).</summary>
        WatermarkManager
        ''' <summary>"Mehrere Reihen zusammenfügen" der Galerie: Art, Teilung und Vorschau der Reihen
        ''' (MainWindowViewModelMergeSeries.vb).</summary>
        MergeSeries
    End Enum

    ''' <summary>Wo "Metadaten entfernen" wirkt. Jede Stelle fuer sich waehlbar.</summary>
    <Flags>
    Public Enum RemoveMetadataScope
        None = 0
        ''' <summary>Die Bilddatei wird ohne EXIF, IPTC, XMP und Farbprofil neu geschrieben.</summary>
        File = 1
        ''' <summary>Die bekannten Felder der XMP-Beistelldatei.</summary>
        Sidecar = 2
        ''' <summary>Bewertung, Etikett, Stichwoerter und Markierung im Katalog.</summary>
        Catalog = 4
    End Enum

    ''' <summary>Was "Metadaten entfernen" herausgibt: wo und welche Angaben.</summary>
    Public Class RemoveMetadataDialogResult
        Public Property Where As RemoveMetadataScope
        Public Property What As Services.MetadataRemovalFields
    End Class

    ''' <summary>Was der Dialog "Metadaten in den Katalog uebernehmen" bzw. "Katalogdaten in die
    ''' Dateien schreiben" herausgibt.</summary>
    Public Class CatalogTransferDialogResult
        Public Property Fields As Services.CatalogField
        ''' <summary>Nur in Richtung Katalog: Stichwoerter mit den vorhandenen zusammenfuehren statt
        ''' sie zu ersetzen.</summary>
        Public Property MergeKeywords As Boolean
    End Class

    ''' <summary>Was der Dialog "Aufnahmeort setzen" herausgibt: die Koordinate und, wenn bekannt,
    ''' der Ortsname dazu. Der Name dient nur der Rueckmeldung an den Nutzer - geschrieben wird die
    ''' Koordinate, und den Ortsnamen bestimmt der Katalog danach selbst neu.</summary>
    Public Class SetPlaceDialogResult
        Public Property Latitude As Double
        Public Property Longitude As Double
        Public Property Label As String = ""
    End Class

    ''' <summary>Was der Dialog "Aufnahmeort aus Aufzeichnung" herausgibt: der Zeitversatz der
    ''' Kamerauhr gegen die Aufzeichnung und der zugelassene Abstand zum naechsten aufgezeichneten
    ''' Punkt. Die Koordinaten selbst stehen nicht darin - die rechnet der Aufrufer damit aus, Bild
    ''' fuer Bild (siehe GpxTrackService).</summary>
    Public Class GpxTrackDialogResult
        Public Property CameraOffset As TimeSpan
        Public Property ToleranceMinutes As Integer
    End Class

    ''' <summary>Was der Dialog "Aufnahmedatum setzen" herausgibt. ZWEI Wege, und sie beantworten
    ''' verschiedene Fragen:
    '''
    ''' <list type="bullet">
    ''' <item>FESTER WERT für Bilder, deren Zeit gar nicht oder ganz falsch dasteht (eingescannte
    ''' Abzüge, eine Kamera ohne Uhr). Das Inkrement ordnet dabei eine Serie.</item>
    ''' <item>VERSCHIEBEN für eine falsch gestellte Kamerauhr. Jedes Bild behält seinen Abstand zum
    ''' nächsten - genau das, was ein fester Wert samt Inkrement nicht leisten kann, weil er die
    ''' tatsächlichen Abstände der Aufnahmen durch einen erfundenen ersetzt.</item>
    ''' </list></summary>
    Public Class CaptureDateDialogResult
        Public Property UsesShift As Boolean
        ''' <summary>Nur beim festen Wert.</summary>
        Public Property CapturedAt As DateTime
        ''' <summary>Nur beim festen Wert: Sekunden Abstand von Bild zu Bild.</summary>
        Public Property IncrementSeconds As Integer
        ''' <summary>Nur beim Verschieben: vorzeichenbehaftet, negativ heisst zurueckstellen.</summary>
        Public Property Offset As TimeSpan
    End Class

    ''' <summary>Auswahl aus dem Dialog "Exportieren nach" (Galerie): ein Sammel-Export, der
    ''' Namensmuster, Look/Auto-Verbesserung, Wasserzeichen, Bildgröße, Metadaten und Format in
    ''' einem Durchgang anbietet. Originale werden NIE überschrieben - es entstehen immer neue
    ''' Dateien (die Zielpfad-Bildung weicht vorhandenen Dateien aus).</summary>
    Public Class ExportToDialogResult
        ''' <summary>Der Haken "gespeicherte Bearbeitung mitrechnen", festgehalten beim Bestaetigen.
        ''' Er steht im Auftrag und nicht nur im Dialog: zwischen Bestaetigen und Lauf kann ein
        ''' Modell geladen werden, und der Dialogwert gehoert dann womoeglich schon einem anderen.</summary>
        Public Property ApplyPendingBaked As Boolean
        ''' <summary>Automatische Bildverbesserung: pro Bild messen und die Grundregler setzen.</summary>
        Public Property AutoEnhance As Boolean
        ''' <summary>"" = kein Look; sonst BatchFilterDialogResult.SourceFilter/SourceAdjustmentPreset/
        ''' SourceXmpPreset/SourceLut. Bei einer Anpassungsvorlage bleibt LookPath leer - sie wird
        ''' über LookId im Ordner der Anpassungen gefunden, ohne Kennung über LookName.</summary>
        Public Property LookKind As String = ""
        Public Property LookName As String = ""
        ''' <summary>Die Kennung der Anpassungsvorlage; leer bei jeder anderen Quelle und bei
        ''' einem Auftrag von frueher, der nur den Namen kennt.</summary>
        Public Property LookId As String = ""
        Public Property LookPath As String = ""
        Public Property LookStrength As Integer = 100
        ''' <summary>Name der Wasserzeichen-Vorgabe; leer = kein Wasserzeichen.</summary>
        Public Property WatermarkPresetName As String = ""
        ''' <summary>Die Vorgabe MIT den Dialogwerten (Anker, Breite) - eine Kopie, die nur fuer
        ''' diesen Lauf gilt. Nothing, wenn kein Wasserzeichen gewaehlt ist.</summary>
        Public Property WatermarkPreset As WatermarkPresetSettings
        ''' <summary>True: die Maße des Wasserzeichens gelten fuer das FERTIGE Bild - es wird also
        ''' erst nach dem Verkleinern in seiner eingestellten Groesse aufgebracht und ist in jeder
        ''' Ausgabegroesse gleich gross. False (Vorgabe): die Maße gelten fuer das Originalbild und
        ''' schrumpfen mit.</summary>
        Public Property WatermarkKeepSize As Boolean
        ''' <summary>Zuschnitt auf dieses Seitenverhaeltnis, vor der Groessenaenderung; leer = keiner.</summary>
        Public Property CropAspect As String = ""
        ''' <summary>0 = Originalmaß. Wie die Bildgrößen-Stapelfunktion über ImageAdjustments.Resize*;
        ''' ist nur EINE Kante gesetzt, gilt sie als längste Kante (siehe ImageProcessor.ApplyResize).</summary>
        Public Property ResizeWidth As Integer
        Public Property ResizeHeight As Integer
        ''' <summary>&gt;0 = prozentuale Skalierung statt fester Maße (wie im Bildgrößen-Dialog).</summary>
        Public Property ResizeScalePercent As Integer
        Public Property LockAspect As Boolean = True
        ''' <summary>Den Kasten aus Breite und Hoehe je Bild nach dessen Lage drehen.</summary>
        Public Property RotateBox As Boolean
        ''' <summary>Bilder, die schon kleiner als das Ziel sind, bleiben unveraendert.</summary>
        Public Property NoUpscale As Boolean
        Public Property ResizeInterpolation As ResizeInterpolationMode = ResizeInterpolationMode.Bilinear

        ''' <summary>Vergroessern mit einem gelernten Modell: der Schluessel, leer heisst nichts tun.
        ''' Gehoert zum Bildgroessen-Teil des Dialogs und gilt nur, wenn der eingeschaltet ist.</summary>
        Public Property UpscaleModel As String = ""

        ''' <summary>Entrauschen mit Modell; Nothing heisst: die Gruppe ist aus. Gerechnet wird im
        ''' Speicherweg vor der Reglerkette, wie in "Filter anwenden".</summary>
        Public Property Denoise As Services.DenoiseModelService.DenoiseRequest = Nothing

        ''' <summary>EXIF/XMP der Quelle in die Zieldatei übernehmen.</summary>
        Public Property PreserveMetadata As Boolean = True
        ''' <summary>Was die Zieldatei selbst traegt, aus der Zeile "Uebernehmen" (SaveImage).</summary>
        Public Property MetadataParts As ImageProcessor.SavedMetadataParts = ImageProcessor.SavedMetadataParts.All
        ''' <summary>Urheberrechtshinweis fuer die geschriebenen Dateien. LEER heisst: das
        ''' Feld bleibt unangetastet - genau so ist es im Formular gemeint.</summary>
        Public Property Copyright As String = ""
        ''' <summary>Dateinamen-Muster für die Ziele (leer = Originalname), Platzhalter wie beim
        ''' Stapel-Umbenennen.</summary>
        Public Property NamePattern As String = ""
        Public Property Format As String = "JPG"
        Public Property JpgQuality As Integer = 90
        ''' Farbtiefe der Datei, 8 oder 16 Bit je Kanal (siehe SaveAsDialogResult.BitDepth).
        Public Property BitDepth As Integer = 8
        Public Property Target As String = "Local"
        Public Property TargetFolder As String = ""
        Public Property CopyRating As Boolean = True
        Public Property CopyFavorite As Boolean = True
        Public Property CopyColorLabel As Boolean = True
        Public Property CopyPickState As Boolean = True
        Public Property CopyKeywords As Boolean = True

        Public ReadOnly Property MetaCopy As CatalogMetaCopyOptions
            Get
                Return New CatalogMetaCopyOptions With {
                    .CopyRating = CopyRating, .CopyFavorite = CopyFavorite,
                    .CopyColorLabel = CopyColorLabel, .CopyPickState = CopyPickState,
                    .CopyKeywords = CopyKeywords}
            End Get
        End Property

        Public ReadOnly Property Extension As String
            Get
                Select Case If(Format, "").Trim().ToUpperInvariant()
                    Case "PNG" : Return ".png"
                    Case "WEBP" : Return ".webp"
                    Case "JXL" : Return ".jxl"
                    Case "TIFF" : Return ".tif"
                    Case "PDF" : Return ".pdf"
                    Case "FPX" : Return ".fpx"
                    Case Else : Return ".jpg"
                End Select
            End Get
        End Property

        ''' <summary>Ein Projektbündel ist eine lokale Datei - Immich führt Bild-Assets, keine
        ''' Dokumente (dieselbe Regel wie beim Speichern unter).</summary>
        Public ReadOnly Property IsFpx As Boolean
            Get
                Return String.Equals(If(Format, "").Trim(), "FPX", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
    End Class

    Public Enum FileConflictChoice
        Cancel
        Skip
        SkipAll
        Overwrite
        OverwriteAll
        Rename
    End Enum

    Public Class FileConflictDialogResult
        Public Property Choice As FileConflictChoice
        Public Property NewName As String
    End Class

    Public Class BatchRenameMapping
        Public Property SourcePath As String
        Public Property TargetPath As String
    End Class

    Public Class BatchRenameResult
        Public Property Mappings As List(Of BatchRenameMapping)
    End Class

    Public Class SearchDialogResult
        Public Property Name As String
        ''' "Local" (Dateisystem) oder "Immich" (Server-Suche).
        Public Property Source As String = "Local"
        Public Property TextQuery As String
        Public Property RootFolder As String
        Public Property IncludeSubfolders As Boolean
        Public Property FavoriteMode As String
        Public Property RatingMin As Integer
        Public Property Ratings As List(Of Integer)
        ''' <summary>Markierungen (1 behalten, -1 verworfen); leer heisst egal.</summary>
        Public Property PickStates As New List(Of Integer)()
        ''' <summary>Etiketten als Hex-Wert der Palette; leer heisst egal.</summary>
        Public Property ColorLabels As New List(Of String)()
        Public Property Conditions As List(Of SearchCondition)
        Public Property ConditionCombinator As String
    End Class

    ''' <summary>Welche Katalog-Metadaten eine neu geschriebene Datei vom Original erbt - die Zeile
    ''' „Übernehmen" gibt es in mehreren Dialogen, deshalb tragen die Ergebnisse sie einheitlich.</summary>
    Public Class CatalogMetaCopyOptions
        Public Property CopyRating As Boolean = True
        Public Property CopyFavorite As Boolean = True
        Public Property CopyColorLabel As Boolean = True
        Public Property CopyPickState As Boolean = True
        Public Property CopyKeywords As Boolean = True
    End Class

    Public Class BatchResizeResult
        ''' <summary>Der Haken "gespeicherte Bearbeitung mitrechnen", festgehalten beim Bestaetigen.
        ''' Er steht im Auftrag und nicht nur im Dialog: zwischen Bestaetigen und Lauf kann ein
        ''' Modell geladen werden, und der Dialogwert gehoert dann womoeglich schon einem anderen.</summary>
        Public Property ApplyPendingBaked As Boolean
        ''' <summary>Datei-Metadaten (EXIF/XMP) der Quelle in die Zieldatei uebernehmen -
        ''' der Knopf "EXIF" im Uebernehmen-Bereich des Dialogs.</summary>
        Public Property PreserveMetadata As Boolean = True
        ''' <summary>Was die Zieldatei selbst traegt, aus der Zeile "Uebernehmen" (SaveImage).</summary>
        Public Property MetadataParts As ImageProcessor.SavedMetadataParts = ImageProcessor.SavedMetadataParts.All
        ''' <summary>Urheberrechtshinweis fuer die geschriebenen Dateien. LEER heisst: das
        ''' Feld bleibt unangetastet - genau so ist es im Formular gemeint.</summary>
        Public Property Copyright As String = ""
        Public Property Width As Integer
        Public Property Height As Integer
        Public Property ScalePercent As Integer
        Public Property LockAspect As Boolean
        ''' <summary>Den Kasten aus Breite und Hoehe je Bild nach dessen Lage drehen.</summary>
        Public Property RotateBox As Boolean
        ''' <summary>Bilder, die schon kleiner als das Ziel sind, bleiben unveraendert.</summary>
        Public Property NoUpscale As Boolean
        Public Property Interpolation As ResizeInterpolationMode

        ''' <summary>Vergroessern mit einem gelernten Modell: der Schluessel, leer heisst nichts tun.
        ''' Es laeuft VOR der Groessenaenderung - wer viermal vergroessert und eine Zielbreite
        ''' eintraegt, bekommt genau die, gerechnet vom vergroesserten Bild herunter.</summary>
        Public Property UpscaleModel As String = ""

        ''' <summary>True: Originale werden überschrieben (bisheriges Verhalten; Format, Ziel und
        ''' Namenszusatz entfallen). False: neue Dateien mit Formatauswahl wie beim Filter-Dialog.</summary>
        Public Property Overwrite As Boolean = True

        Public Property Format As String = "JPG"
        Public Property JpgQuality As Integer = 90
        ''' Farbtiefe der Datei, 8 oder 16 Bit je Kanal (siehe SaveAsDialogResult.BitDepth).
        Public Property BitDepth As Integer = 8

        ''' <summary>Zielort für neue Dateien: "Local" (Ordner) oder "Immich" (Upload als neues Asset).</summary>
        Public Property Target As String = "Local"
        Public Property TargetFolder As String = ""

        ''' <summary>Welche Katalog-Metadaten die Kopie vom Original übernimmt (Zeile „Übernehmen" im
        ''' Dialog). Beim Überschreiben ohne Bedeutung - die Datei behält ihren Katalog-Eintrag.</summary>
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

    End Class

    Public Class WatermarkPresetDialogResult
        ''' <summary>Datei-Metadaten (EXIF/XMP) der Quelle in die Zieldatei uebernehmen -
        ''' der Knopf "EXIF" im Uebernehmen-Bereich des Dialogs.</summary>
        Public Property PreserveMetadata As Boolean = True
        ''' <summary>Was die Zieldatei selbst traegt, aus der Zeile "Uebernehmen" (SaveImage).</summary>
        Public Property MetadataParts As ImageProcessor.SavedMetadataParts = ImageProcessor.SavedMetadataParts.All
        ''' <summary>Urheberrechtshinweis fuer die geschriebenen Dateien. LEER heisst: das
        ''' Feld bleibt unangetastet - genau so ist es im Formular gemeint.</summary>
        Public Property Copyright As String = ""
        Public Property Preset As WatermarkPresetSettings
        Public Property Overwrite As Boolean = True
        ''' Muster fuer die Zieldateinamen. Der Dialog zeigt das Feld schon laenger; ohne diese
        ''' Eigenschaft lief die Eingabe ins Leere.
        Public Property NamePattern As String = ""
        Public Property Format As String = "JPG"
        Public Property JpgQuality As Integer = 90
        ''' Farbtiefe der Datei, 8 oder 16 Bit je Kanal (siehe SaveAsDialogResult.BitDepth).
        Public Property BitDepth As Integer = 8
        Public Property Target As String = "Local"
        Public Property TargetFolder As String = ""
        Public Property CopyRating As Boolean = True
        Public Property CopyFavorite As Boolean = True
        Public Property CopyColorLabel As Boolean = True
        Public Property CopyPickState As Boolean = True
        Public Property CopyKeywords As Boolean = True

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
    End Class

End Namespace
