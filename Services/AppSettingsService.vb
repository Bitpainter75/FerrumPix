Imports System
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text.Json

Namespace Services

    Public Class SavedSearchSettings
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property TextQuery As String = ""
        Public Property RootFolder As String = ""
        Public Property IncludeSubfolders As Boolean = True
        Public Property FavoriteMode As String = "Any"
        Public Property RatingMin As Integer = -1
    End Class

    ''' <summary>Ein Eintrag im Untermenue "Öffnen mit": ein fremdes Programm, dem die ORIGINALDATEI
    ''' uebergeben wird, ohne Bearbeitungen und ohne Rueckweg. In den Parametern steht %f fuer den
    ''' Dateipfad; fehlt es, wird der Pfad hinten angehaengt.</summary>
    Public Class OpenWithProgramSettings
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property ProgramPath As String = ""
        Public Property Arguments As String = ""
    End Class

    ''' <summary>Ein Zielordner fuer den Import: Name fuer die Auswahl im Dialog und
    ''' eine Vorlage mit Platzhaltern ({pictures}, {home}, {camera}, {datetaken:FORMAT},
    ''' {date:FORMAT}), aufgeloest je Aufnahme (CardImportService.ExpandTargetTemplate).</summary>
    Public Class ImportTargetSettings
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property Template As String = ""
    End Class

    ''' <summary>Eine eigene Verlaufsvorlage der Gruppe Füllung: Name und Stoppliste in der Form von
    ''' GradientFillSpec ("#AARRGGBB@Prozent;...").</summary>
    Public Class GradientPresetSettings
        Public Property Name As String = ""
        Public Property Stops As String = ""
    End Class

    Public Class WatermarkPresetSettings
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property Text As String = ""
        Public Property ImagePath As String = ""
        Public Property OffsetXPixels As Double = 24
        Public Property OffsetYPixels As Double = 24
        Public Property WidthPixels As Double = 480
        Public Property HeightPixels As Double = 180
        Public Property Anchor As String = "BottomRight"
        ''' Seitenverhaeltnis des Wasserzeichens gesperrt (nur bei Bild-Wasserzeichen sinnvoll).
        ''' Gemerkt, damit der Stapel-Dialog die Hoehe aus der Breite ableiten kann statt zu raten.
        Public Property LockAspect As Boolean = True
        Public Property RotationDegrees As Double = 0
        Public Property Opacity As Double = 100
        Public Property FontFamily As String = "Arial"
        Public Property FontSizePixels As Double = 48
        Public Property FillColor As String = "#FFFFFFFF"
        Public Property StrokeColor As String = "#FF000000"
        Public Property StrokeWidth As Double = 0
        Public Property FillKind As String = "Solid"
        Public Property FillColor2 As String = "#FFFFFFFF"
        Public Property GradientAngleDegrees As Double = 0
        Public Property GradientInverted As Boolean = False
        Public Property GradientStops As String = ""
        Public Property GradientScalePercent As Double = 100
        Public Property GradientOffsetXPercent As Double = 0
        Public Property GradientOffsetYPercent As Double = 0
        Public Property GradientRepeat As String = ""
        Public Property BlendMode As String = "Normal"
        Public Property BlendIncludesStroke As Boolean = True
        ' Lage, Haerte und Ecken der Kontur, wie am Objekt (ImageAnnotation.StrokePosition usw.).
        Public Property StrokePosition As String = ""
        Public Property StrokeHardness As Double = 100
        Public Property StrokeCorners As String = ""
        Public Property Bold As Boolean = False
        Public Property Italic As Boolean = False
        Public Property AllCaps As Boolean = False
        Public Property LetterSpacingPercent As Double = 0
        ' Zeilenabstand in Prozent des Grads, 0 automatisch (ImageAnnotation.LineSpacingPercent).
        Public Property LineSpacingPercent As Double = 0
        Public Property FlipHorizontal As Boolean = False
        Public Property FlipVertical As Boolean = False
        Public Property ShadowEnabled As Boolean = False
        Public Property ShadowOffsetXPercent As Double = 4
        Public Property ShadowOffsetYPercent As Double = 4
        Public Property ShadowBlur As Double = 6
        Public Property ShadowStrength As Double = 100
        Public Property ShadowColor As String = "#80000000"
        Public Property ShadowRounded As Boolean = False
        Public Property ShadowCornerRadiusPercent As Double = 20
        Public Property ShadowSizePercent As Double = 100
        Public Property GlowEnabled As Boolean = False
        Public Property GlowBlur As Double = 5
        Public Property GlowStrength As Double = 100
        Public Property GlowColor As String = "#FFFFFF00"
        ' Lage von Schatten und Gluehen wie am Objekt (ImageAnnotation.ShadowPlacement).
        Public Property ShadowPlacement As String = ""
        Public Property GlowPlacement As String = ""

        ''' <summary>Eine vollstaendige Kopie. Die Vorlage traegt nur Zahlen, Texte und Schalter,
        ''' eine flache Kopie ist also eine echte. Gebraucht fuer die Lauf-Kopie der Dialoge: eine
        ''' Kopie Feld fuer Feld von Hand verlor jedes Feld, das spaeter dazukam (Mischmodus, Kontur,
        ''' Verlauf, Schatten, Schein, Schriftschnitt), und der Export sah anders aus als die
        ''' Vorlage im Editor.</summary>
        Public Function Clone() As WatermarkPresetSettings
            Return DirectCast(MemberwiseClone(), WatermarkPresetSettings)
        End Function
    End Class

    ''' <summary>Eine gespeicherte Regler-Zusammenstellung („Vorlage") aus dem Anpassen-Werkzeug.
    ''' Inhalt ist dasselbe Rezept-JSON wie bei der Kopier-Ablage - also NUR die Pixel-Anpassungen
    ''' (Anpassen, Farbe, Details, Effekte). Zuschnitt, Drehung, Objekte und Masken beschreiben ein
    ''' bestimmtes Bild und gehören bewusst nicht dazu.</summary>
    Public Class AdjustmentPresetSettings
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property RecipeJson As String = ""
        ''' <summary>Was die Vorlage enthaelt: die Feldnamen von ImageAdjustments, beim Rahmen der
        ''' Platzhalter AdjustmentEntries.FrameField. Nothing heisst ALLES, so wirken die Vorlagen
        ''' von vor dieser Liste unveraendert. Beim Anwenden ersetzt die Vorlage nur diese Felder
        ''' (AdjustmentEntries.ApplyPreset), und der Stapel liest nur sie (LoadPresetLook).</summary>
        Public Property Fields As List(Of String) = Nothing
    End Class

    ''' <summary>Eine von Hand gesetzte Objektiv-Zuordnung: der Name aus dem EXIF und der Eintrag
    ''' aus der mitgelieferten Sammlung, der dafuer gelten soll.</summary>
    Public Class LensAssignment
        Public Property ExifName As String = ""
        Public Property Modell As String = ""
    End Class

    ''' <summary>Das Kameraprofil, mit dem neue Bearbeitungen eines Kameramodells beginnen
    ''' (CameraProfileDefaults). Dieselben drei Angaben wie im Rezept, dazu der Kameraname fuer die
    ''' Anzeige.</summary>
    Public Class CameraProfileDefault
        Public Property CameraName As String = ""
        ''' <summary>Pfad unter dem Profilordner, wie ImageAdjustments.CameraProfile.</summary>
        Public Property Profile As String = ""
        Public Property ProfileName As String = ""
        Public Property Digest As String = ""
        ''' <summary>Mit der Tonkurve des Profils (ImageAdjustments.CameraProfileToneCurve). Fehlt das
        ''' Feld in einer aelteren Datei, aus.</summary>
        Public Property ToneCurve As Boolean = False
    End Class

    ''' <summary>Was sich EIN Malwerkzeug ueber Bildwechsel und Neustart merkt: Groesse und Haerte,
    ''' bei Verwischen, Reparaturpinsel und Stempel dazu die Haerte der Kante. Deckkraft, Fluss
    ''' und Farbe gehoeren nicht dazu, sie beginnen je Bild neu.</summary>
    Public Class PaintToolMemory
        ''' "Brush", "Eraser", "Dodge", "Burn", "Sponge", "ReplaceColor", "RedEye", "Blur", "Repair" oder "Clone".
        Public Property Mode As String = ""
        Public Property Size As Double = 24
        ''' Beim Pinsel und Radiergummi die Haerte, bei den Retusche-Werkzeugen die Staerke.
        Public Property Hardness As Double = 100
        Public Property EdgeHardness As Double = 55
    End Class

    ''' <summary>Was sich der RAHMEN ueber Bildwechsel und Neustart merkt: wie er aussieht, nicht wo
    ''' er liegt. Ein neuer Rahmen entsteht mit diesen Werten, weil man denselben Rahmen meist um
    ''' mehrere Bilder legen will.
    '''
    ''' <para>DIE FELDLISTE IST DIESE KLASSE. Jede Eigenschaft hier traegt Namen und Typ der
    ''' gleichnamigen Eigenschaft von <see cref="ImageAnnotation"/>, kopiert wird ueber die Reflexion
    ''' (<see cref="FromAnnotation"/>, <see cref="ApplyTo"/>). Ein neues Rahmenfeld am Objekt braucht
    ''' also nur eine Zeile hier; der Pruefstand meldet jedes Frame-Feld des Objekts, das hier fehlt.</para>
    '''
    ''' <para>Nicht dabei: Lage, Groesse und Drehung (der Rahmen umfasst immer das ganze Bild),
    ''' Sichtbarkeit und Ebenenmaske. Dazu die Kontur-Lage, -Haerte und -Ecken: der Rahmen bietet sie
    ''' nicht an.</para>
    '''
    ''' <para>Die Vorgaben kommen aus einem frischen Objekt (Konstruktor): fehlt ein Feld in der Datei
    ''' einer aelteren Fassung, gilt der Werkswert des Objekts, ohne ihn hier ein zweites Mal
    ''' hinzuschreiben.</para></summary>
    Public Class FrameStyleMemory
        Public Property FrameSizePercent As Single
        Public Property FrameCornerRadiusPercent As Single
        Public Property FrameEffect As String
        Public Property FrameSymbol As String
        Public Property FrameMarginPercent As Single
        Public Property FrameSymbolSpacingPercent As Single
        Public Property FrameSymbolRotate As Boolean
        Public Property FrameKeylineColor As String
        Public Property FrameKeylineWidthPercent As Single
        Public Property FrameKeylineInsetPercent As Single
        Public Property FrameFilmOrientation As String
        ' Fuellung samt Verlauf: die Rahmenfarbe.
        Public Property FillKind As String
        Public Property FillColor As String
        Public Property FillColor2 As String
        Public Property GradientAngleDegrees As Single
        Public Property GradientInverted As Boolean
        Public Property GradientStops As String
        Public Property GradientScalePercent As Single
        Public Property GradientOffsetXPercent As Single
        Public Property GradientOffsetYPercent As Single
        Public Property GradientRepeat As String
        ' Kontur der Rahmensymbole, Deckkraft und Mischen.
        Public Property StrokeColor As String
        Public Property StrokeWidth As Single
        Public Property Opacity As Single
        Public Property BlendMode As String
        Public Property BlendIncludesStroke As Boolean
        ' Schatten und Gluehen des Rahmens.
        Public Property ShadowEnabled As Boolean
        Public Property ShadowOffsetXPercent As Single
        Public Property ShadowOffsetYPercent As Single
        Public Property ShadowBlur As Single
        Public Property ShadowStrength As Single
        Public Property ShadowColor As String
        Public Property ShadowRounded As Boolean
        Public Property ShadowCornerRadiusPercent As Single
        Public Property ShadowSizePercent As Single
        Public Property ShadowPlacement As String
        Public Property GlowEnabled As Boolean
        Public Property GlowBlur As Single
        Public Property GlowStrength As Single
        Public Property GlowColor As String
        Public Property GlowPlacement As String

        Public Sub New()
            CopyValues(New ImageAnnotation(), Me, toMemory:=True)
        End Sub

        ''' <summary>Das Aussehen eines Rahmen-Objekts.</summary>
        Public Shared Function FromAnnotation(frame As ImageAnnotation) As FrameStyleMemory
            Dim memory As New FrameStyleMemory()
            If frame IsNot Nothing Then CopyValues(frame, memory, toMemory:=True)
            Return memory
        End Function

        ''' <summary>Legt die gemerkten Werte auf ein Rahmen-Objekt. Geht ueber die Setter des
        ''' Objekts, die damit auch einen verbogenen Wert aus der Datei klemmen.</summary>
        Public Sub ApplyTo(frame As ImageAnnotation)
            If frame Is Nothing Then Return
            CopyValues(frame, Me, toMemory:=False)
        End Sub

        Public Function Clone() As FrameStyleMemory
            Return DirectCast(MemberwiseClone(), FrameStyleMemory)
        End Function

        ''' <summary>Gleiches Aussehen? Ueber dieselbe Feldliste wie das Kopieren.</summary>
        Public Function SameAs(other As FrameStyleMemory) As Boolean
            If other Is Nothing Then Return False
            For Each pair In PropertyPairs()
                If Not Object.Equals(pair.Memory.GetValue(Me), pair.Memory.GetValue(other)) Then Return False
            Next
            Return True
        End Function

        ''' <summary>Die Paare aus Eigenschaft hier und gleichnamiger am Objekt, EINMAL ermittelt.
        ''' Ein Name ohne Gegenstueck oder mit anderem Typ faellt heraus (und der Pruefstand meldet ihn).</summary>
        Public Shared Function PropertyPairs() As IReadOnlyList(Of (Memory As Reflection.PropertyInfo, Annotation As Reflection.PropertyInfo))
            Dim cached = _propertyPairs
            If cached IsNot Nothing Then Return cached
            Dim list As New List(Of (Memory As Reflection.PropertyInfo, Annotation As Reflection.PropertyInfo))()
            For Each p In GetType(FrameStyleMemory).GetProperties(Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance)
                If Not p.CanRead OrElse Not p.CanWrite Then Continue For
                Dim target = GetType(ImageAnnotation).GetProperty(p.Name, Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance)
                If target Is Nothing OrElse Not target.CanRead OrElse Not target.CanWrite OrElse target.PropertyType IsNot p.PropertyType Then Continue For
                list.Add((p, target))
            Next
            cached = list.ToArray()
            _propertyPairs = cached
            Return cached
        End Function

        Private Shared _propertyPairs As IReadOnlyList(Of (Memory As Reflection.PropertyInfo, Annotation As Reflection.PropertyInfo)) = Nothing

        Private Shared Sub CopyValues(frame As ImageAnnotation, memory As FrameStyleMemory, toMemory As Boolean)
            For Each pair In PropertyPairs()
                If toMemory Then
                    pair.Memory.SetValue(memory, pair.Annotation.GetValue(frame))
                Else
                    pair.Annotation.SetValue(frame, pair.Memory.GetValue(memory))
                End If
            Next
        End Sub
    End Class

    ''' <summary>Welche Darstellung des Analysebildes zu EINEM Anpassungswerkzeug gehoert. Eine
    ''' Liste und keine Eigenschaft je Werkzeug: kommt ein Werkzeug dazu, ist hier nichts zu tun,
    ''' und ein Werkzeug, das es nicht mehr gibt, faellt beim Lesen einfach weg.</summary>
    Public Class ScopePanelToolMode
        ''' Der Name des Werkzeugs (EditorTool), unuebersetzt.
        Public Property Tool As String = ""
        ''' "Histogram", "Waveform" oder "Parade".
        Public Property Mode As String = ""
    End Class

    ''' <summary>Ein Skalierungsfaktor fuer EINEN Bildschirm. Der Name ist der Anzeigename, unter
    ''' dem der Bildschirm auch in der Liste der Einstellungen steht - Avalonia vergleicht genau
    ''' diesen, wenn es die Faktoren aus der Umgebung liest.</summary>
    Public Class ScreenScaleSetting
        Public Property ScreenName As String = ""
        Public Property Scale As Double = 1.0
    End Class

    Public Class XmpPresetSettings
        Implements INotifyPropertyChanged

        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property Path As String = ""

        Private _isLastApplied As Boolean
        Public Property IsLastApplied As Boolean
            Get
                Return _isLastApplied
            End Get
            Set(value As Boolean)
                If _isLastApplied = value Then Return
                _isLastApplied = value
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(IsLastApplied)))
            End Set
        End Property

        Public Event PropertyChanged As PropertyChangedEventHandler Implements INotifyPropertyChanged.PropertyChanged
    End Class

    Public Class LutPresetSettings
        Implements INotifyPropertyChanged

        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property Path As String = ""

        Private _isLastApplied As Boolean
        Public Property IsLastApplied As Boolean
            Get
                Return _isLastApplied
            End Get
            Set(value As Boolean)
                If _isLastApplied = value Then Return
                _isLastApplied = value
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(IsLastApplied)))
            End Set
        End Property

        Public Event PropertyChanged As PropertyChangedEventHandler Implements INotifyPropertyChanged.PropertyChanged
    End Class

    Public Class AppSettings

        ''' <summary>Eine flache Kopie - der Einstieg für <c>AppSettingsService.CloneSettings</c>,
        ''' das danach die Listen ersetzt. Steht hier, weil <c>MemberwiseClone</c> nur von innen
        ''' erreichbar ist.</summary>
        Public Function ShallowCopy() As AppSettings
            Return DirectCast(MemberwiseClone(), AppSettings)
        End Function

        ''' <summary>Was in der Datei steht und keiner Eigenschaft gehoert: Felder einer neueren
        ''' Fassung, die man nach einem Zurueckgehen wieder braucht, oder solche einer aelteren, die
        ''' noch niemand uebernommen hat. Ohne dieses Fach fielen sie beim naechsten Speichern still
        ''' weg. Sie werden nur mitgefuehrt und unveraendert zurueckgeschrieben.</summary>
        <Serialization.JsonExtensionData>
        Public Property ExtensionData As Dictionary(Of String, JsonElement)

        Public Property GalleryThumbnailSize As Double = 260
        Public Property GalleryViewMode As String = "Grid"
        ''' <summary>Das Analysebild im Infopanel: "Histogram", "Waveform" oder "Parade".
        ''' Gilt fuer Galerie, Betrachter und Editor gemeinsam - es ist dasselbe Panel.</summary>
        Public Property ScopeMode As String = "Histogram"
        ''' <summary>WO das Analysebild steht. Beide Orte sind unabhaengig voneinander schaltbar,
        ''' und beide duerfen auch aus sein - wer nie hinsieht, soll es auch nicht rechnen lassen.
        ''' Die Infoleiste ist der bisherige Ort und bleibt die Vorgabe.</summary>
        Public Property ScopeInInfoSidebar As Boolean = True
        ''' <summary>Das Analysebild zusaetzlich in den Anpassungspanels des Editors (Anpassen,
        ''' Farbe, Details, Effekte, Filter). Dort sitzt es neben den Reglern, auf die es antwortet -
        ''' die Infoleiste liegt auf der anderen Bildschirmseite und ist oft zugeklappt. Ab Werk an,
        ''' abschalten laesst es sich in den Einstellungen.</summary>
        Public Property ScopeInAdjustmentPanels As Boolean = True
        ''' <summary>Fassung der Vorgaben des Analysebildes. Fehlt das Feld in der Datei, stammt sie
        ''' von vor "ab Werk an", und Load schaltet ScopeInAdjustmentPanels einmal ein.</summary>
        Public Property ScopeDefaultsVersion As Integer = 1
        ''' <summary>Die Darstellung im Anpassungspanel - EIGENE Wahl neben ScopeMode. Wer das Bild
        ''' an zwei Orten sieht, will dort meist zwei verschiedene Fragen beantwortet haben.</summary>
        Public Property ScopePanelMode As String = "Parade"
        ''' <summary>Zeigt das Werkzeug Filter seine Filter als Kacheln mit einer kleinen Vorschau
        ''' des Bildes statt als Knöpfe mit Namen. Ab Werk aus: die Kacheln kosten je Änderung
        ''' einen Durchlauf pro Filter auf einer kleinen Fassung des Bildes.</summary>
        Public Property FilterPreviewTiles As Boolean = False
        ''' <summary>Die gemerkte Stärke je Filter, Schlüssel ist der interne Filtername. Gelesen und
        ''' geschrieben nur über <see cref="FilterStrengthMemory"/>; roh gehalten, damit ein
        ''' unsinniger Wert nicht das ganze Feld kostet. Ohne Eintrag gilt die Vorgabe.</summary>
        Public Property FilterStrengths As New Dictionary(Of String, JsonElement)(StringComparer.Ordinal)

        ''' <summary>Die Darstellung JE ANPASSUNGSWERKZEUG. Wer die Regler fuer Licht zieht, will
        ''' meist die Verteilung sehen, wer an der Farbe arbeitet die Kanaltrennung - und beim
        ''' Wechsel des Werkzeugs soll das Bild mitwechseln, statt von Hand umgestellt zu werden.
        ''' Was hier nicht steht, faellt auf <see cref="ScopePanelMode"/> zurueck; die Liste
        ''' entsteht also erst, wenn jemand in einem Werkzeug wirklich umschaltet.</summary>
        Public Property ScopePanelToolModes As New List(Of ScopePanelToolMode)()
        ''' Groesse und Haerte je Malwerkzeug, siehe PaintToolMemory. Ein Werkzeug, das hier fehlt,
        ''' beginnt mit den Werkswerten.
        Public Property PaintToolMemories As New List(Of PaintToolMemory)()
        ''' Das Aussehen des zuletzt bearbeiteten Rahmens, siehe FrameStyleMemory. Nothing heisst:
        ''' noch nie gemerkt oder zurueckgesetzt, ein neuer Rahmen beginnt mit den Werkswerten.
        ''' Wird nie an Ort und Stelle geaendert, nur ersetzt (SaveLastFrameStyle): die flache Kopie
        ''' der Einstellungen teilt die Instanz.
        Public Property LastFrameStyle As FrameStyleMemory = Nothing

        ' Die Aufnahmedaten hinter dem Dateinamen in der Fensterleiste (WindowTitleFacts). Ab Werk
        ' alle aus; fehlen die Felder in einer aelteren Datei, bleibt es dabei.
        Public Property WindowTitleShowCamera As Boolean = False
        Public Property WindowTitleShowLens As Boolean = False
        Public Property WindowTitleShowFocalLength As Boolean = False
        Public Property WindowTitleShowAperture As Boolean = False
        Public Property WindowTitleShowShutterSpeed As Boolean = False
        Public Property WindowTitleShowIso As Boolean = False
        Public Property WindowTitleShowExposureCompensation As Boolean = False

        ' ── Welche Zeilen der Reiter "Allgemein" im Infopanel zeigt ──────────────
        '
        ' Je Zeile ein eigener Schalter und keine Liste in einer Zeichenkette: eine leere Liste
        ' waere sonst nicht von "noch nie gespeichert" zu unterscheiden, und wer alles abwaehlt,
        ' bekaeme beim naechsten Start den Werksstand zurueck. Fehlt ein Feld in der Datei einer
        ' aelteren Fassung, gilt der Vorgabewert hier - eine neue Zeile ist damit ohne Migration
        ' beim Werksstand dabei.
        '
        ' Der Werksstand folgt dem, was beim SICHTEN zaehlt (Nutzerrueckmeldung 2026-08-27):
        ' Aufnahmedaten an, die technischen Angaben zur Datei aus. Wer sie braucht, hakt sie an.
        Public Property InfoPanelShowDateTaken As Boolean = True
        Public Property InfoPanelShowCamera As Boolean = True
        Public Property InfoPanelShowLens As Boolean = True
        Public Property InfoPanelShowAperture As Boolean = True
        Public Property InfoPanelShowShutterSpeed As Boolean = True
        Public Property InfoPanelShowIso As Boolean = True
        Public Property InfoPanelShowExposureCompensation As Boolean = True
        Public Property InfoPanelShowFocalLength As Boolean = True
        Public Property InfoPanelShowDimensions As Boolean = True
        Public Property InfoPanelShowMegapixels As Boolean = False
        Public Property InfoPanelShowAspectRatio As Boolean = False
        Public Property InfoPanelShowColorSpace As Boolean = False
        Public Property InfoPanelShowFileSize As Boolean = True
        Public Property InfoPanelShowFileCreated As Boolean = True
        Public Property InfoPanelShowFileModified As Boolean = False
        Public Property InfoPanelShowFolderPath As Boolean = True
        Public Property InfoPanelShowPlace As Boolean = True
        Public Property InfoPanelShowCopyright As Boolean = True
        ' Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe: ab Werk AUS. Sie sind lange
        ' Texte ueber die ganze Breite, und wer sie nicht pflegt, soll die Leiste nicht laenger
        ' bekommen; wer sie pflegt, schaltet sie in den Einstellungen ein.
        Public Property InfoPanelShowTitle As Boolean = False
        Public Property InfoPanelShowHeadline As Boolean = False
        Public Property InfoPanelShowDescription As Boolean = False
        Public Property InfoPanelShowCreator As Boolean = False
        Public Property InfoPanelShowCredit As Boolean = False
        ' Die drei BEREICHE unter dem Reiter. Ab Werk an, weil sie es bisher immer waren - und weil
        ' sie das einzige in der Leiste sind, mit dem man etwas TUT.
        Public Property InfoPanelShowRating As Boolean = True
        Public Property InfoPanelShowColorLabel As Boolean = True
        Public Property InfoPanelShowTags As Boolean = True
        ''' <summary>Den getrennten Bereich fuer automatisch erkannte Bildinhalte zeigen. Die
        ''' Erkennung selbst und ihre Speicherung bleiben davon unberuehrt.</summary>
        Public Property InfoPanelShowAiTags As Boolean = True
        Public Property GallerySortMode As String = AppSettingsService.DefaultGallerySortMode
        Public Property GallerySortAscending As Boolean = AppSettingsService.DefaultGallerySortAscending
        ''' <summary>Feinheit der Gruppen in der Gruppenansicht, solange nach einem Datum sortiert wird:
        ''' "Day", "Month" oder "Year".</summary>
        Public Property GalleryGroupDateStep As String = AppSettingsService.DefaultGalleryGroupDateStep
        Public Property GalleryShowFolders As Boolean = True
        ''' <summary>Zeigt auf Ordnerkacheln ein Vorschaubild aus dem Ordner statt nur des Ordnersymbols.</summary>
        Public Property GalleryShowFolderThumbnails As Boolean = False
        Public Property GalleryShowParentFolder As Boolean = True
        ' Galerie-Kachel-Badges: True = immer sichtbar, False = erst beim Mouseover. Ab Werk alle erst
        ' beim Ueberfahren (Favorit und Metadaten seit 1.0.1-2, vorher immer), die Kacheln bleiben ruhig.
        Public Property GalleryRatingBadgesAlwaysVisible As Boolean = False
        Public Property GalleryFavoriteBadgeAlwaysVisible As Boolean = False
        Public Property GalleryMetadataBadgesAlwaysVisible As Boolean = False
        Public Property GalleryFilterFavorite As String = "All"
        Public Property GalleryFilterRatings As New List(Of Integer)()
        Public Property GalleryFilterFileType As String = "All"
        ''' <summary>Serien und RAW+JPEG-Paare in der Galerie als Stapel zeigen. Ab Werk aus: es
        ''' aendert, was das Raster zeigt, und soll bewusst eingeschaltet werden.</summary>
        Public Property GalleryStacks As Boolean = False
        ''' <summary>Behalten und verworfen: "Show" (alle, verworfene gedimmt), "Hide" (verworfene
        ''' ausblenden), "Only" (nur verworfene), "Kept" (nur behaltene).</summary>
        Public Property GalleryFilterRejected As String = "Show"
        ''' <summary>Bearbeitete Bilder: "All", "Only" (nur bearbeitete), "Hide" (nur unbearbeitete).</summary>
        Public Property GalleryFilterEdited As String = "All"
        ''' <summary>Umfang von Suchfeld, Filterknopf, Personen, Orten und Stichwoertern in der
        ''' Galerie: aus heisst der gewaehlte Ordner (ohne Unterordner), an der ganze Katalog. Ab
        ''' Werk der Ordner: was man im Baum waehlt, soll die Suche auch eingrenzen.</summary>
        Public Property GalleryFilterScopeCatalog As Boolean = False
        ''' <summary>Die Galerie zeigt zu einem Ordner auch die Bilder aus allen seinen Unterordnern.
        ''' Ab Werk aus: ein Ordner zeigt, was in ihm liegt.</summary>
        Public Property GalleryIncludeSubfolders As Boolean = False
        ''' <summary>Was die Sortierung nach Ordner mit den Unterordnern vorhat (FolderSortScope):
        ''' leer, von ihr eingeschaltet, oder vorgemerkt fuer den naechsten Ordner. Steht in der
        ''' Datei, damit das selbsttaetige Einschalten auch nach einem Neustart zurueckgeht.</summary>
        Public Property GalleryFolderSortScope As String = ""
        ''' <summary>Abzeichen "bearbeitet" an der Kachel neben dem fuer verworfene Bilder. Ab Werk aus:
        ''' es ist ein weiteres Zeichen auf dem Bild und soll bewusst eingeschaltet werden.</summary>
        Public Property GalleryEditedBadge As Boolean = False
        ''' <summary>Die Zeichen fuer behalten und verworfen oben auf der Kachel (ab Werk an). Das
        ''' Dimmen verworfener Bilder haengt nicht daran.</summary>
        Public Property GalleryPickBadge As Boolean = True
        Public Property GalleryStartupFolderMode As String = "Pictures"
        Public Property GalleryStartupCustomFolder As String = ""
        Public Property LastGalleryFolder As String = ""
        Public Property LastSaveAsTargetFolder As String = ""
        ''' <summary>Welcher der beiden Ordnerknoepfe in "Speichern unter" zuletzt aktiv war:
        ''' "Current" (aktueller Ordner, ab Werk) oder "LastSaved" (letzter Ordner). Der Dialog
        ''' belegt ihn beim naechsten Oeffnen wieder vor.</summary>
        Public Property SaveAsFolderChoice As String = "Current"
        ''' <summary>War im Browser zuletzt "Herunterladen" das Ziel von "Speichern unter" und den
        ''' Stapeldialogen? Dann ist es beim naechsten Oeffnen dort wieder gewaehlt. Am Rechner gibt
        ''' es das Ziel nicht, und der Wert wirkt dort nicht.</summary>
        Public Property SaveAsTargetDownload As Boolean = False
        Public Property ViewerShowFilmstrip As Boolean = True
        ''' <summary>Seite des Filmstreifens im Betrachter: "Bottom" (ab Werk), "Top", "Left" oder
        ''' "Right" (NormalizeFilmstripPosition).</summary>
        Public Property ViewerFilmstripPosition As String = "Bottom"
        ''' Markierungen im Filmstrip kosten etwas Bildruhe und sind deshalb ab Werk aus.
        Public Property FilmstripItemBadgesVisible As Boolean = False
        ''' Die Pillen fuer behalten und verworfen oben auf den Kacheln des Filmstreifens, so wie
        ''' an der Galeriekachel. AB WERK AN: die beiden Daumen waren auf dem Streifen schon zu
        ''' sehen, nur zusammen mit Stern, Herz und Etikett in einem dunklen Kasten. Eigener
        ''' Schalter, weil ein verworfenes Bild ohne Zeichen nicht als verworfen zu erkennen ist
        ''' (das Dimmen haengt an keiner Einstellung) und weil nicht jeder dafuer gleich die ganze
        ''' Markierreihe einschalten will. Aus nimmt nur die Pillen weg.
        Public Property FilmstripPickBadge As Boolean = True
        ''' Das Zeichen "bearbeitet" der Galeriekachel auch im Filmstreifen. Ab Werk aus, aus
        ''' demselben Grund wie die Markierungen darueber.
        Public Property FilmstripEditedBadgeVisible As Boolean = False
        ''' Das gewaehlte Bild steht im Filmstreifen immer in der Mitte, und der Streifen laeuft
        ''' darunter weiter, statt dass die Auswahl ueber einen stehenden Streifen wandert. Ab Werk aus.
        Public Property FilmstripKeepSelectionCentered As Boolean = False
        ''' Runde Ecken und der ruhende Rahmen um eine Kachel. AB WERK AN, das ist das bisherige
        ''' Aussehen; aus heisst eckig und ohne Rahmen, und damit steht mehr Bild auf derselben
        ''' Flaeche. Der Akzentrahmen der AUSWAHL bleibt in beiden Stellungen - nur eckig statt rund.
        ''' Getrennt fuer Galerie und Filmstreifen: im Filmstreifen liegen die Kacheln dicht an
        ''' dicht, in der Galerie mit Abstand.
        Public Property GalleryTileFrame As Boolean = True
        Public Property FilmstripTileFrame As Boolean = True
        ''' Kacheln des Filmstreifens im Seitenverhaeltnis des Bildes statt alle gleich breit. Ab
        ''' Werk aus.
        Public Property FilmstripTilesKeepAspect As Boolean = False
        ''' Im RASTER der Galerie das ganze Bild in der Kachel, hochkant oder quer, statt es auf die
        ''' Kachelflaeche zuzuschneiden. Die Kachel selbst bleibt gleich gross. Ab Werk aus.
        Public Property GalleryTilesKeepAspect As Boolean = False
        ''' In der FOTOWAND die Aufsaetze der Kachel (Sterne, Herz, Schnellaktionen, Loeschen, Metadaten,
        ''' Auswahlkreis, Abspielknopf, Bearbeitet) erst beim Ueberfahren zeigen, auch die auf "Immer"
        ''' gestellten. Behalten und Verworfen bleiben stehen, sie sagen etwas ueber den
        ''' Zustand des Bildes.
        ''' AB WERK AN: die Fotowand soll Bild zeigen, nicht Bedienelemente.
        Public Property GalleryWallBadgesOnHover As Boolean = True
        ''' ZEICHEN UND KNOEPFE AUF DER KACHEL, je Zeichen zwei Schalter (siehe Services.TileMarks):
        ''' "Show" aus heisst "Nie", auch nicht beim Ueberfahren; "AlwaysVisible" unterscheidet "Immer"
        ''' von "Beim Ueberfahren". Fuer Sterne, Herz, Metadaten, Bearbeitet und Behalten/Verworfen steht
        ''' einer der beiden weiter oben. Die Werkswerte sind das gewohnte Verhalten jedes Zeichens.
        Public Property GalleryShowRatingStars As Boolean = True
        Public Property GalleryShowFavoriteButton As Boolean = True
        Public Property GalleryShowQuickActions As Boolean = True
        Public Property GalleryQuickActionsAlwaysVisible As Boolean = False
        Public Property GalleryShowDeleteButton As Boolean = True
        Public Property GalleryDeleteButtonAlwaysVisible As Boolean = False
        Public Property GalleryShowMetadataBadges As Boolean = True
        Public Property GalleryEditedBadgeAlwaysVisible As Boolean = True
        Public Property GalleryPickBadgeAlwaysVisible As Boolean = True
        ''' Die Angaben unter einer Galeriekachel und in der Liste: bis zu drei Zeilen, je Zeile
        ''' eine Angabe links und eine rechts, hier je Seite die drei Zeilen (siehe
        ''' Models.TileCaptionSettings). Ab Werk eine Zeile mit dem Aufnahmedatum links und der
        ''' Dateigroesse rechts. Eine leere Zeichenkette heisst "nichts auf dieser Seite".
        Public Property GalleryTileCaptionLeft As String = Models.TileCaptionSettings.DefaultLeft
        Public Property GalleryTileCaptionRight As String = Models.TileCaptionSettings.DefaultRight
        ''' Ob "Speichern unter" das GESCHRIEBENE Bild in den Editor holt. AB WERK AUS: die Arbeit
        ''' geht am Ausgangsbild weiter, die neue Datei liegt nur auf der Platte. Eingeschaltet
        ''' wechselt der Editor auf die Zieldatei und arbeitet dort weiter.
        ''' Betrifft NUR den Fall eines ANDEREN Pfades. Wer auf dieselbe Datei speichert, bekommt sie
        ''' immer neu geladen: dabei wandern die Regler in die Bildpunkte, und ohne das Neuladen
        ''' legte das naechste Speichern denselben Zuschnitt ein zweites Mal darauf.
        Public Property EditorSaveAsOpensTarget As Boolean = False
        ''' <summary>Ungespeicherte Aenderungen beim Verlassen eines Bildes ohne Rueckfrage speichern
        ''' (Standard AUS). Nur dort, wo "Speichern" ohne Dialog geht; sonst und bei einem Fehler kommt
        ''' die gewohnte Frage (EditorViewModel.ConfirmSaveBeforeLeavingAsync).</summary>
        Public Property EditorAutoSaveOnLeave As Boolean = False
        ''' <summary>"Speichern" bei JPEG, PNG und WebP legt die Bearbeitung als Rezept in die .fpxmp
        ''' neben das Bild, statt die Datei zu ueberschreiben (GitHub #157). AB WERK AUS: Speichern
        ''' schreibt in die Bilddatei wie bisher. Die uebrigen Rasterformate (TIFF, HEIC/AVIF, JPEG XL,
        ''' BMP, GIF) und RAW/PSD legen ihr Rezept unabhaengig davon immer daneben; gelesen wird ein
        ''' Rezept in jeder Stellung (RawSidecarService.HasRecipeBeside).</summary>
        Public Property SaveEditsBesideOriginal As Boolean = False
        ''' Abstand zwischen zwei Kacheln der Galerie in Bildpunkten, in ALLEN Kachelansichten. Ab
        ''' Werk 10, der Aussenrand der Kachel (zweimal 5). Die Zahl geht
        ''' NICHT nur in die Optik: aus ihr und dem Kachelmass rechnen Spaltenzahl, Zeilenhoehe und
        ''' damit der ganze Rollbereich - siehe GalleryViewModel.GridColumnPitch.
        ''' Die Liste bleibt aussen vor, eine Zeile ist keine Kachel.
        Public Property GalleryTileGap As Integer = 10
        ''' Abstand zwischen zwei Kacheln des Filmstreifens (Betrachter, Editor, Streifen der Karte),
        ''' in Bildpunkten, ab Werk 10 wie die Galerie. Nur waagerecht; die Hoehe des Streifens steht
        ''' fest.
        Public Property FilmstripTileGap As Integer = 10
        ''' Fusszeile am unteren Rand, je Bereich getrennt. AB WERK AN: sie traegt nicht nur Angaben
        ''' zum Bild, sondern auch Bedienelemente (Menue, Zoom, Bewertung, im Betrachter und im Editor
        ''' zusaetzlich den Filmstreifen). Wer die Bildflaeche maximal will, schaltet sie dort ab, wo
        ''' sie stoert - deshalb drei Schalter statt einem.
        Public Property GalleryShowFooter As Boolean = True
        Public Property ViewerShowFooter As Boolean = True
        Public Property EditorShowFooter As Boolean = True
        Public Property ViewerSlideshowIntervalSeconds As Integer = 3
        ''' <summary>Die Diashow zeigt die Bilder in zufälliger Reihenfolge, jedes einmal je Runde.</summary>
        Public Property ViewerSlideshowShuffle As Boolean = False
        ''' <summary>Der Betrachter geht nach Sternen, Behalten und Verwerfen zum naechsten Bild.</summary>
        Public Property ViewerAdvanceAfterRating As Boolean = False
        Public Property ViewerOpenFitToWindow As Boolean = True
        ''' <summary>Der Zoom bleibt im Viewer beim Blättern stehen (Vorgabe). Aus: jedes neue Bild
        ''' beginnt eingepasst.</summary>
        Public Property ViewerKeepZoom As Boolean = True
        ''' <summary>Was der Doppelklick auf das Bild im Viewer tut: "Editor" (Vorgabe), "Gallery"
        ''' oder "Zoom" (zwischen 100 Prozent und Einpassen umschalten). Der Rückweg verwendet den
        ''' normalen Galeriepfad und behält damit Auswahl, Filter und gegebenenfalls die Rückfrage zu
        ''' ungespeicherten Viewer-Änderungen bei.</summary>
        Public Property ViewerDoubleClickTarget As String = "Editor"
        ''' <summary>Ziel des Haus-Knopfs im Editor: "Back" (Vorgabe) fuehrt dorthin zurueck, woher der
        ''' Editor geoeffnet wurde (Betrachter oder Galerie), "Gallery" immer in die Galerie. Esc und
        ''' Abbrechen gehen unabhaengig davon immer einen Schritt zurueck.</summary>
        Public Property EditorHomeTarget As String = "Back"
        ''' "Always" (immer einpassen, auch kleinere Bilder hochskalieren) oder "OnlyWhenLarger"
        ''' (nur einpassen, wenn das Bild größer als die Darstellungsfläche ist, sonst 100%).
        Public Property ViewerFitBehavior As String = "Always"
        ''' Dasselbe für den Editor, aber GETRENNT einstellbar: beim Betrachten will man ein kleines
        ''' Bild oft formatfüllend sehen, beim Bearbeiten dagegen in Originalgröße.
        ''' Leer = noch nie gesetzt; dann wird beim Laden EINMALIG der Viewer-Wert übernommen, damit
        ''' die bisherige gemeinsame Einstellung nicht stillschweigend zurückspringt.
        Public Property EditorFitBehavior As String = ""
        ''' Abstand zwischen dem eingepassten Bild und dem Rand der Bearbeitungsfläche, in
        ''' Layout-Punkten (derselben Einheit, in der die Fläche selbst gemessen wird - auf einem
        ''' Bildschirm mit hoher Punktdichte sind das nicht die Geräte-Bildpunkte).
        ''' 0 = bündig, das bisherige Verhalten.
        Public Property EditorFitMargin As Integer = 0
        Public Property EditorShowFilmstrip As Boolean = True
        ''' <summary>Seite des Filmstreifens im Editor, dieselben Werte wie im Betrachter.</summary>
        Public Property EditorFilmstripPosition As String = "Bottom"
        ''' <summary>Seite des Filmstreifens im Vollbild und in der Diashow, wo er über den Rand oder
        ''' den Knopf der Bedienleiste erscheint; dieselben Werte.</summary>
        Public Property FullscreenFilmstripPosition As String = "Bottom"
        ''' Kantenlänge einer Rasterzelle im Editor, in Bildpixeln.
        Public Property EditorGridSize As Integer = 50
        Public Property EditorShowRulers As Boolean = False
        Public Property EditorShowGrid As Boolean = False
        Public Property ShowHiddenFolders As Boolean = False
        ''' Ordner, die es gerade nur im Katalog gibt (Laufwerk nicht erreichbar, ausserhalb der
        ''' Anwendung geloescht), in Ordnerbaum, Ordnerkacheln und gemischten Listen zeigen und aus
        ''' dem Katalog oeffnen (FolderListing.ShowCatalogOnlyFolders). AB WERK AN. Aus heisst: was
        ''' nicht auf der Platte liegt, steht nicht da. Die Riegel gegen Dateiarbeit auf einem
        ''' fehlenden Laufwerk und der Papierkorb gelten unabhaengig davon.
        Public Property GalleryShowCatalogOnlyFolders As Boolean = True
        ''' Ob Dateiarbeit einem Verweis folgen darf, der aus dem Benutzerordner hinausfuehrt.
        ''' Standard AUS: das ist die sichere Richtung. Wer seinen Bilderordner bewusst per Verweis
        ''' auf eine andere Platte legt, schaltet es ein.
        Public Property FollowLinkedFolders As Boolean = False
        ''' Ob Dateiarbeit auch ausserhalb des Benutzerordners erlaubt ist (zweite Platte, Laufwerke,
        ''' Netzordner). Standard AUS; Systemordner bleiben auch eingeschaltet gesperrt.
        Public Property AllowFileOperationsOutsideHome As Boolean = False
        ' Löschen: standardmäßig in den Papierkorb und mit Sicherheitsabfrage. Beide Schalter können das
        ' einzeln abschalten (True = überspringen).
        Public Property DeleteSkipTrash As Boolean = False
        Public Property DeleteSkipConfirmation As Boolean = False
        Public Property ThemeMode As String = "Dark"
        Public Property AccentColor As String = "#F08A1A"

        ''' <summary>Auf welcher Seite die Fensterknoepfe sitzen: "Right", "Left" oder "System".
        ''' Ab Werk "System" - die Anwendung zeichnet ihre Titelleiste selbst und soll sich dabei so
        ''' verhalten wie der uebrige Arbeitsplatz (siehe WindowButtonSideService).</summary>
        Public Property WindowButtonsSide As String = WindowButtonSideService.SideSystem

        ''' <summary>Wie kräftig die Akzentfarbe wirkt, in Prozent: 100 ist die Farbe selbst, 0 ein
        ''' Grau DERSELBEN HELLIGKEIT. Für alle, denen die Oberfläche zu bunt ist, ohne dass sie auf
        ''' die Hervorhebung als solche verzichten müssen - bei 0 bleibt der Kontrast erhalten, nur
        ''' die Farbigkeit ist weg. Ab Werk 75 (seit 1.0.1-2), etwas ruhiger als die reine Farbe.</summary>
        Public Property AccentStrength As Integer = 75

        Public Property StartupImageMode As String = "Viewer"
        ''' Womit ein Bild aus der Galerie geoeffnet wird: "Viewer" oder "Editor".
        Public Property GalleryOpenTarget As String = "Viewer"
        ''' <summary>Was beim Start OHNE Bildparameter erscheint. "Viewer" öffnet das erste Bild des
        ''' Startordners, "Editor" den leeren Editor mit dem Dialog „Neues Bild".</summary>
        Public Property StartupNoImageMode As String = "Gallery"
        Public Property LanguageMode As String = "System"
        ''' <summary>Wie Datum und Uhrzeit angezeigt werden, getrennt von der Sprache. Siehe
        ''' LocalizationService.DateFormatModes.</summary>
        Public Property DateFormatMode As String = "System"
        Public Property ThumbnailCacheEnabled As Boolean = True
        Public Property ThumbnailQuality As Integer = 82
        ''' Vorschaubilder im Zwischenspeicher doppelt so breit (960 statt 480 Pixel), damit die
        ''' groessten Kacheln nicht hochgerechnet werden. AB WERK AUS: kostet Platz auf der Platte
        ''' und bis zu viermal so viel Arbeitsspeicher je gehaltenem Vorschaubild.
        Public Property ThumbnailHighResolution As Boolean = False
        ''' <summary>Der gewaehlte Datenordner (AppFolders); leer heisst der ab Werk. Gesetzt wird
        ''' er nur beim Start, nachdem die Daten dort angekommen sind (AppFolders.PrepareAtStartup),
        ''' nie allein: sonst stuende die Einstellung auf einem Ort, an dem nichts liegt. Diese und
        ''' die drei folgenden Angaben gehoeren dem Rechner und bleiben beim Zurueckholen einer
        ''' Sicherung, wie sie sind.</summary>
        Public Property DataFolder As String = ""
        ''' <summary>Der Datenordner, der beim naechsten Start gelten soll; leer, wenn keiner
        ''' vorgemerkt ist. Bleibt stehen, bis der Umzug durch ist: ein abgebrochener setzt beim
        ''' naechsten Start fort.</summary>
        Public Property DataFolderPending As String = ""
        ''' <summary>True: am vorgemerkten Ort liegt schon ein Datenordner, FerrumPix arbeitet mit
        ''' ihm, statt die eigenen Daten hinueberzuziehen.</summary>
        Public Property DataFolderPendingAdopt As Boolean = False
        ''' <summary>Welche Aufteilung der Orte erreicht ist: 0 die bis 0.9.91 (Modelle,
        ''' Erweiterungen, Favoriten und Suchlisten bei den Einstellungen), 1 die ab 0.9.92 (alles
        ''' im Datenordner). Siehe FolderLayoutMigration.</summary>
        Public Property FolderLayoutVersion As Integer = 0
        ''' <summary>Hoechstgroesse des Kachelspeichers in Gigabyte, 0 = unbegrenzt. AB WERK
        ''' UNBEGRENZT: ein dauerhafter Vorschauspeicher ist fuer eine Bildverwaltung ein Vorteil,
        ''' und wer nichts einstellt, verliert keine Kachel.</summary>
        Public Property ThumbnailCacheLimitGigabytes As Integer = 0
        ''' Das Ergebnis des Entrauschens mit Modell als .fpdnz neben der RAW ablegen
        ''' (ModelDenoiseFileService), beim Speichern im Editor, bei Export und Stapel. AB WERK AUS:
        ''' die Datei ist gross, gemessen rund 2,6 Byte je Bildpunkt (24 MP: 63 MB).
        Public Property KeepModelDenoiseFiles As Boolean = False
        ''' <summary>Das Verfahren, das ein NEU eingeschaltetes Entrauschen mit Modell an einer RAW
        ''' bekommt, im Editor wie im Stapel (RawDenoiseMethod): "mosaic" oder "treenet". Nur die
        ''' Vorgabe: was fuer ein Bild gilt, steht in seinem Rezept, und ein Umstellen hier aendert
        ''' kein bearbeitetes Foto. Wo das erste nicht rechnen kann, gilt das zweite.</summary>
        Public Property PreferredRawDenoise As String = RawDenoiseMethod.MosaicName

        ''' <summary>Ordner, die der Katalogindex durchgeht - samt Unterordnern.
        '''
        ''' Leer ab Werk. Wer nichts eintraegt, bekommt den Katalog wie bisher beim Ansehen eines
        ''' Ordners; wer seinen Fotobestand eintraegt, hat Suche und Filter darauf, ohne jeden
        ''' Ordner einmal besucht zu haben.</summary>
        Public Property CatalogWatchFolders As New List(Of String)()

        ''' <summary>Den Katalogindex kurz nach dem Start von selbst laufen lassen (ab Werk AUS).
        '''
        ''' Aus, weil er ueber einen grossen Bestand Minuten laeuft und Platte und einen Kern
        ''' belegt. Wer ihn will, schaltet ihn ein; wer ihn einmalig will, nimmt "Jetzt indizieren".
        ''' Ohne eingetragene Ordner tut der Schalter ohnehin nichts.</summary>
        Public Property CatalogIndexOnStartup As Boolean = False

        ''' <summary>Den Katalogindex in festem Abstand erneut laufen lassen, in Minuten; 0 heisst
        ''' aus (ab Werk). Erlaubt sind die Stufen in <see cref="AppSettingsService.CatalogIndexIntervalChoices"/>.
        '''
        ''' Gedacht fuer Fotos auf einer Netzfreigabe, die ein anderer Rechner fuellt: einen
        ''' Dateiwaechter gibt es nicht, und ueber NFS oder SMB saehe er fremde Aenderungen ohnehin
        ''' nicht. Aus, weil jeder Lauf ueber den ganzen Bestand die Aenderungszeit jeder Datei
        ''' abfragt; wer das will, waehlt es. Eine aeltere Datei ohne das Feld ergibt 0, also das
        ''' Verhalten von davor, ohne eigene Migration.</summary>
        Public Property CatalogIndexIntervalMinutes As Integer = 0
        ''' <summary>Bildinhalte beim Katalogindex lokal erkennen. Standard AUS: ein grosser Bestand
        ''' wird dadurch merklich laenger indiziert und niemand soll Bildanalyse ungefragt erhalten.</summary>
        Public Property AiTaggingEnabled As Boolean = False
        ''' <summary>Wie viele Treffer das Tagging hoechstens je Bild behaelt. Der Wert ist zusaetzlich
        ''' zu den individuellen RAM++-Schwellen eine Schutzschranke gegen Stichwortwolken.</summary>
        Public Property AiTaggingMaximumTags As Integer = 15
        ''' <summary>Zusätzliche Mindestwahrscheinlichkeit in Prozent. Die individuelle Schwelle des
        ''' Modells bleibt immer wirksam; der Benutzer kann sie hier nur strenger machen.</summary>
        Public Property AiTaggingMinimumConfidence As Integer = 70
        ''' <summary>KI-Stichwörter zusätzlich in vorhandene bzw. erlaubte neue XMP-Sidecars schreiben.
        ''' Standard AUS: KI-Ergebnisse bleiben sonst ausschließlich in der lokalen Bibliothek.</summary>
        Public Property WriteAiTagsToXmp As Boolean = False
        ''' <summary>KI-Stichwörter zusätzlich IN die Bilddatei schreiben (Standard AUS), getrennt nach
        ''' XMP (JPEG, PNG, WebP) und IPTC (nur JPEG). Auch der Kataloglauf ändert damit die
        ''' Originaldateien (siehe KeywordFileWriter).</summary>
        Public Property WriteAiTagsToFileXmp As Boolean = False
        Public Property WriteAiTagsToFileIptc As Boolean = False
        ''' <summary>KI-Stichwörter in der Sprache der Oberfläche anzeigen (Wörterbuch
        ''' AiTagNames-&lt;code&gt;.tsv). Vorgabe AN; ältere Dateien ohne das Feld ergeben an. Aus
        ''' zeigt die englischen Begriffe; die Suche findet weiter beide Sprachen, und die Sprache in
        ''' XMP (<see cref="AiTagsXmpLanguage"/>) hängt nicht daran.</summary>
        Public Property TranslateAiTags As Boolean = True
        ''' <summary>In welcher Sprache die KI-Stichwörter in XMP gehen: "" (Vorgabe) ist Englisch,
        ''' also der kanonische Begriff, sonst das Kürzel eines Wörterbuchs (AiTagNames-&lt;code&gt;.tsv).
        ''' Eine feste Wahl, nicht an die Sprache der Oberfläche gebunden. Ältere Dateien ohne das
        ''' Feld ergeben Englisch; ein unbekanntes Kürzel ebenso
        ''' (AiTagLocalizationService.NormalizeXmpLanguage).</summary>
        Public Property AiTagsXmpLanguage As String = ""
        ''' <summary>1000, zugleich die Untergrenze (siehe NormalizeGalleryThumbnailMemoryCacheCapacity):
        ''' in einem Ordner mittlerer Groesse reicht das fuer den ganzen Bestand, und Hin- und
        ''' Herrollen loest dann keinen einzigen neuen Decode mehr aus. Die Obergrenze liegt bei
        ''' 10.000.</summary>
        Public Property GalleryThumbnailMemoryCacheCapacity As Integer = 1000
        Public Property JpgSaveQuality As Integer = 90
        ''' Vorgewähltes Zielformat in „Speichern unter", „Konvertieren nach" und „Exportieren nach".
        ''' "JPG" | "PNG" | "WEBP" | "JXL" | "TIFF" | "PDF" | "FPX" - FPX gibt es nur beim Speichern unter,
        ''' die übrigen Dialoge fallen dort auf JPG zurück.
        Public Property DefaultSaveFormat As String = "JPG"
        Public Property PreserveMetadataOnSave As Boolean = True
        ''' <summary>Stichwoerter, Bewertung und Farbetikett aus der .pp3, .arp oder .rrdata neben dem
        ''' Bild in den Katalog uebernehmen, aus der .rrdata auch die Markierung (Standard AUS). Nur
        ''' lesen; siehe Pp3SidecarService und RrdataSidecarService.</summary>
        Public Property ReadPp3Sidecars As Boolean = False
        ''' <summary>Die Aufnahmezeit eines Bildes mit bekannter Zeitzone in der Zone dieses Rechners
        ''' anzeigen (Standard AN); aus zeigt die Uhrzeit vor Ort. Gespeichert und sortiert wird immer
        ''' die Uhrzeit vor Ort; siehe ExifService.ToDisplayTime.</summary>
        Public Property ShowCaptureTimeInLocalZone As Boolean = True
        ''' <summary>Ein Katalog des Referenzprogramms (.lrcat), aus dem mit <see cref="ReadPp3Sidecars"/>
        ''' dieselben Angaben kommen, dazu die Markierung und bei RAW ohne eigene Bearbeitung die
        ''' Entwicklung. Leer heisst keiner. Nur lesen; siehe ForeignCatalogService.</summary>
        Public Property ForeignCatalogPath As String = ""
        ''' Optionaler XMP-Katalog-Sync (Standard AUS): schreibt Rating/Farb-Label/Stichworte zusätzlich
        ''' zum .fpxmp-Rezept in ein Adobe-XMP-Sidecar, damit andere Programme sie sehen. .fpxmp bleibt
        ''' die primäre Bearbeitungsquelle. Erst per Einstellung aktivierbar.
        Public Property SyncCatalogToXmp As Boolean = False
        ''' Ob der Katalog-Sync dabei auch eine FEHLENDE .xmp neu anlegen darf (Standard AUS: nur
        ''' vorhandene Sidecars aktualisieren).
        Public Property CreateXmpSidecarIfMissing As Boolean = False
        ''' Manuelle Stichwoerter zusaetzlich IN die Bilddatei schreiben (Standard AUS), getrennt nach
        ''' XMP (JPEG, PNG, WebP) und IPTC (nur JPEG). Gilt beim Vergeben und beim Speichern unter,
        ''' Exportieren und Konvertieren; KI-Stichwoerter haben eigene Schalter (WriteAiTagsToFileXmp).
        Public Property WriteKeywordsToFileXmp As Boolean = False
        Public Property WriteKeywordsToFileIptc As Boolean = False
        ''' Bewertung, Farbetikett und Markierung bei jeder bewussten Aenderung zusaetzlich IN die
        ''' Bilddatei schreiben (JPEG, PNG, WebP; Standard AUS), siehe CatalogMarkFileWriter.
        Public Property WriteMarksToFile As Boolean = False
        ''' Importieren: die zuletzt bestaetigte Wahl (CardImportService). Der Zielordner
        ''' ist nur noch ein Rueckfall: vorbelegt wird im Dialog der aktuelle Ordner der Galerie.
        Public Property ImportTargetFolder As String = ""
        ''' War das zuletzt bestaetigte Ziel der aktuelle Ordner ("Current") oder ein anderes
        ''' ("Last")? Nur dann kommt ein schlichter Ordner beim naechsten Import wieder.
        Public Property ImportTargetChoice As String = "Current"
        ''' Die in den Einstellungen definierten Zielordner, im Dialog zur Auswahl.
        Public Property ImportTargets As New List(Of ImportTargetSettings) From {
            New ImportTargetSettings With {.Name = "", .Template = "{pictures}/{datetaken:yyyy}/{datetaken:yyyy-MM-dd}"}
        }
        Public Property ImportIncludeRawPartners As Boolean = True
        Public Property ImportIncludeSubfolders As Boolean = True
        Public Property ImportUseBackup As Boolean = False
        Public Property ImportBackupFolder As String = ""
        ''' Der zuletzt eingegebene Auftrag fuer den Platzhalter {job}; der naechste Import schlaegt
        ''' ihn wieder vor, denn ein Auftrag erstreckt sich oft ueber mehrere Karten.
        Public Property ImportJobName As String = ""
        ''' Die Vorlage fuer den Dateinamen im Ziel; leer behaelt der Import den Namen der Quelle.
        Public Property ImportNameTemplate As String = ""
        ''' Zeigt die Galerie nach dem Import nur die neu angelegten Bilder ("Letzter Import")? Aus
        ''' oeffnet sie den Zielordner. Fehlt der Eintrag, gilt an.
        Public Property ImportShowOnlyImported As Boolean = True
        ''' Die Muster fuer Dateinamen, die der Import neben dem Namen der Quelle zur Wahl anbietet,
        ''' wie die Zielordner (Name und Vorlage, CardImportService.TargetFileNameFor).
        Public Property ImportNameTemplates As New List(Of ImportTargetSettings) From {
            New ImportTargetSettings With {.Name = "", .Template = "{datetaken:yyyy-MM-dd}_{job}_###"}
        }
        ''' Entwickelte RAW-Vorschau statt eingebettetem JPG (Standard AUS). Wirkt NUR, wenn eine .fpxmp
        ''' existiert - unbearbeitete RAWs bleiben beim schnellen eingebetteten JPG. Getrennt für
        ''' Galerie-Thumbnails und Viewer, weil der Viewer teurer entwickelt.
        Public Property DevelopRawThumbnails As Boolean = False
        Public Property DevelopRawInViewer As Boolean = False
        ''' Auch RAWs OHNE .fpxmp-Rezept in Viewer und Vollbild entwickeln (Standard AUS). Der
        ''' Schalter darueber haengt an der Begleitdatei, und deren blosses Vorhandensein belegt
        ''' keine Bearbeitung: der Katalog legt sie schon fuer einen Stern an. Wer immer die eigene
        ''' Entwicklung statt der Kamera-Vorschau sehen will, schaltet diesen hier ein - er wirkt
        ''' unabhaengig vom Rezept-Schalter und kostet je Bild einen vollen Decode.
        Public Property DevelopRawInViewerWithoutRecipe As Boolean = False
        ''' Solange der Betrachter ein Bild entwickelt, die Galerie-Kachel als Uebergangsbild
        ''' zeigen (Standard AUS, dann bleibt die Flaeche wie bisher leer bis zum fertigen Bild).
        Public Property ViewerTransitionTile As Boolean = False
        ''' Wie viele Felder der Bildvergleich des Betrachters zeigt, wenn er ueber die Stecknadel
        ''' beginnt: 2 nebeneinander (Standard) oder 4 als 2 mal 2. Jede Umschaltung von Hand wird
        ''' hier gemerkt; beim Oeffnen aus der Galerie bestimmt die Zahl der gewaehlten Bilder die
        ''' Feldzahl, ohne diesen Wert zu aendern. Jeder andere Wert gilt als 2.
        Public Property CompareFieldCount As Integer = 2
        ''' RAWs im Bildvergleich in voller Sensoraufloesung entwickeln (Standard AUS). Ausgeschaltet
        ''' entwickelt der Vergleich ueber half_size: halbe Kantenlaenge, rund siebenmal schneller,
        ''' und fuer eine Flaeche von halber Fensterbreite genug. Erst beim Hineinzoomen fehlt
        ''' Feinzeichnung - wer im Vergleich die Schaerfe beurteilt, schaltet das hier ein.
        Public Property CompareRawFullResolution As Boolean = False
        ''' Dasselbe fuer Betrachter und Vollbild (Standard AUS, dann half_size). Wirkt nur, wo der
        ''' Betrachter ueberhaupt entwickelt, also mit einem der beiden Schalter darueber; sonst zeigt
        ''' er die eingebettete Vorschau. Die Schnellvorschau entwickelt unabhaengig davon immer
        ''' halb, sie zoomt nicht.
        Public Property ViewerRawFullResolution As Boolean = False
        ''' Die Nachbarbilder im Betrachter im Leerlauf vorentwickeln (Standard AN): drei in
        ''' Laufrichtung, eins zurueck, jedem anderen Auftrag weichend. Wirkt nur, wo der Betrachter
        ''' RAWs ueberhaupt entwickelt (die beiden Schalter darueber); die eingebettete Vorschau ist
        ''' ohnehin schnell. Siehe ViewerNeighborPrefetch.
        Public Property PrefetchNeighborsInViewer As Boolean = True
        ''' Eine RAW, die in der Galerie allein markiert stehen bleibt, fuer den Editor vorwaermen
        ''' (Standard AN): LibRaw fuellt den 16-Bit-Zwischenspeicher wie im Betrachter, jedem
        ''' anderen Auftrag weichend, beim Wechsel der Auswahl abgebrochen, nie fuer ein Serverbild.
        ''' Siehe GalleryViewModelEditorWarm.
        Public Property WarmEditorFromGallery As Boolean = True
        ''' Fokus-Peaking im Betrachter: scharfe Kanten farbig markieren (Taste K).
        ''' Gemerkt, weil man es beim Aussortieren fuer die ganze Serie will.
        Public Property ViewerFocusPeaking As Boolean = False
        ''' Gesichtsrahmen mit Namen ueber dem Bild im Betrachter (Schalter in der Fusszeile).
        ''' Gemerkt wie das Fokus-Peaking: wer Gesichter durchsieht, will es fuer viele Bilder.
        Public Property ViewerFaceFrames As Boolean = False
        ''' Fokusfelder aus den Aufnahmedaten ueber dem Bild im Betrachter (Schalter in der
        ''' Fusszeile). Gemerkt wie die beiden darueber: wer eine Serie auf Schaerfe durchsieht,
        ''' will sie bei jedem Bild.
        Public Property ViewerFocusPoints As Boolean = False
        ''' RAWs OHNE .fpxmp-Rezept auch in den Stapelfunktionen voll entwickeln (Demosaic in
        ''' Sensoraufloesung) statt ihre eingebettete JPEG-Vorschau zu nehmen. Mit Rezept wird
        ''' IMMER entwickelt - dort waere die Vorschau schlicht das falsche Bild.
        ''' Standard an: das ist das bisherige Verhalten. Aus ist der schnelle Weg.
        Public Property DevelopRawInBatch As Boolean = True

        ''' <summary>Kamera-Referenzwerte fuer die Grundbelichtung benutzen (CameraBaselineTable).
        ''' Standard AN: an 57 Aufnahmen vieler Kameras trifft die Grundentwicklung mit Tabelle die
        ''' Helligkeitsverteilung des Referenzprogramms im Median auf 0,3 L, ohne Tabelle liegt sie
        ''' rund 6 L heller. Die Tonregler sind mit Tabelle geeicht.
        '''
        ''' WIRKT NUR AUF NEUE INSTALLATIONEN: die settings.json traegt jede Eigenschaft, vorhandene
        ''' Installationen behalten also ihren gespeicherten Wert. Das ist gewollt, denn der Schalter
        ''' wirkt auf JEDE Entwicklung, auch auf Bilder, deren Regler auf der festen Grundbelichtung
        ''' eingestellt wurden; das Rezept haelt die Grundbelichtung nicht fest.</summary>
        Public Property UseCameraBaselineTable As Boolean = True
        ''' <summary>Die Farbkalibrierung aus der Kameratabelle als Startwert der Kalibrierungsregler
        ''' einer unbearbeiteten RAW (CameraBaselineTable.ColorCalibrationFor). Getrennt von der
        ''' Grundhelligkeit, weil es ein anderer Wunsch ist: wer gleich helle Kameras will, will
        ''' nicht zwingend eine andere Farbwiedergabe. Ab Werk AN (seit 1.0.1-2, auf Entscheidung
        ''' des Projekts), auch fuer bestehende Installationen einmal (EditorLayoutDefaultsVersion).</summary>
        Public Property UseCameraColorTable As Boolean = True
        ''' <summary>Ein weiterer Ordner mit Kameraprofilen (.dcp) neben dem Ordner CameraProfiles
        ''' im Datenordner (CameraProfileLibrary), leer fuer keinen. Gelesen samt Unterordnern.</summary>
        Public Property CameraProfileFolder As String = ""
        ''' <summary>Kameraprofil als Vorgabe je Kameramodell: gefalteter Kameraname
        ''' (CameraProfileDefaults.KeyForFile) auf das Profil. Gilt nur fuer RAWs ohne Rezept
        ''' (ImageAdjustments.ForUneditedRaw); gespeicherte Bearbeitungen tragen ihr Profil selbst.
        ''' Fehlt die Eigenschaft in einer alten Datei, ist die Liste leer.</summary>
        Public Property CameraProfileDefaults As New Dictionary(Of String, CameraProfileDefault)(StringComparer.Ordinal)
        Public Property EditorInfoSidebarExpanded As Boolean = True
        ''' Ob das Ebenen-Panel im Editor zuletzt eingeblendet war - gemerkter Bedienzustand (wie die
        ''' Info-Leiste), kein Schalter in den Einstellungen. Standard aus: es ist ein Profi-Werkzeug.
        Public Property EditorLayersPanelExpanded As Boolean = False
        ''' <summary>Zeigen die Zeilen des Ebenenpanels eine Miniatur ihres Inhalts, oder das
        ''' Typsymbol des Werkzeugs? Ab Werk an - man sieht damit, WAS auf einer Ebene liegt.
        '''
        ''' Abschaltbar, weil die Miniaturen Arbeit machen: ein Bild-Objekt wird dafuer aus seiner
        ''' Datei gelesen, und bei vielen Bildebenen ist der erste Aufbau des Panels spuerbar.</summary>
        Public Property EditorLayerThumbnails As Boolean = True
        ''' Linke Werkzeugleiste des Editors eingeklappt (nur Symbole, keine Beschriftungen) -
        ''' gemerkter Bedienzustand wie die Info-Leiste, der Umschalter sitzt in der Fusszeile.
        ''' Bleibt die Grundlage der Modi "Nur Symbole" und "Mit Text" im Einstellungsdialog.
        ''' Ab Werk eingeklappt ("Nur Symbole", seit 1.0.1-2).
        Public Property EditorToolSidebarCollapsed As Boolean = True
        ''' <summary>Die Werkzeugleiste klappt automatisch auf: schmal, bis der Zeiger eine kurze Weile
        ''' auf ihr steht, dann ueber dem Bild breit. Ab Werk aus, die Leiste verhaelt sich also wie
        ''' bisher nach dem Klappknopf.
        '''
        ''' Ein eigener Wert NEBEN dem Klappzustand und kein dreistufiger Modus an seiner Stelle: der
        ''' Klappzustand ist gemerkte Bedienung, die ein Update unveraendert ueberleben muss. Der
        ''' Modus im Dialog ist nur eine Sicht auf beide Werte (SettingsViewModel.EditorToolSelectorMode),
        ''' und der Klappknopf legt die Leiste fest und schaltet die Automatik damit ab.</summary>
        Public Property EditorToolSelectorAuto As Boolean = False
        ''' <summary>Wo die Werkzeugleiste steht: immer links, immer rechts, oder auf der Seite des
        ''' Anpassungspanels. Ab Werk auf der Seite des Panels ("Mit Anpassungen", seit
        ''' EditorLayoutDefaultsVersion 1), damit Werkzeugwahl und Regler beieinander liegen.
        '''
        ''' Der Grund fuer die eigene Wahl: wer die Regler rechts bedient, faehrt fuer jeden
        ''' Werkzeugwechsel quer ueber das Bild. Ein Knopf in der Leiste selbst kann das nicht
        ''' leisten: er hat zwei Stellungen, die Wahl hier hat drei.</summary>
        Public Property EditorToolSelectorSide As String = AppSettingsService.ToolSelectorSideDefault
        ''' <summary>Breite des Anpassungspanels im Editor, in Punkten. Gemerkter Bedienzustand wie
        ''' die eingeklappte Werkzeugleiste: gezogen wird sie am Rand des Panels, nicht im
        ''' Einstellungsdialog.
        '''
        ''' Die Vorgabe gibt neuen Installationen mehr Raum fuer Regler und Zahlenfelder. Darunter
        ''' darf das Panel weiterhin bis zur Mindestbreite schrumpfen; vorhandene, bewusst schmal
        ''' gezogene Einstellungen bleiben daher unveraendert.</summary>
        Public Property EditorAdjustmentsPanelWidth As Double = ViewModels.EditorViewModel.AdjustmentsPanelDefaultWidth
        ''' <summary>Zuletzt gewaehlte Staerke fuer das Entrauschen mit Modell, 0 bis 100.
        '''
        ''' Gemerkt wird sie beim START eines Laufs und nicht bei jeder Reglerbewegung: das Speichern
        ''' schreibt die Datei, und ein Zug ueber den Regler waere sonst hundert Schreibvorgaenge.
        ''' Wer den Regler zieht und nichts entrauscht, hat auch nichts eingestellt, was zaehlt.
        '''
        ''' Die Vorgabe ist zugleich der Rueckfallwert des Doppelklicks am Regler (DefaultValue im
        ''' NoisePanel). Die Diagnose haelt die beiden Zahlen zusammen.</summary>
        Public Property EditorDenoiseStrength As Double = 100
        ''' <summary>Steht das Anpassungspanel links neben der Werkzeugleiste statt rechts neben der
        ''' Buehne? Ab Werk rechts, also wie bisher.
        '''
        ''' Der Grund fuer die Wahl: auf einem breiten Schirm liegt zwischen der Werkzeugauswahl
        ''' links und ihren Einstellungen rechts der halbe Monitor, und die Hand wandert bei jedem
        ''' Wechsel einmal quer. Links stehen beide beieinander.</summary>
        Public Property EditorAdjustmentsPanelOnLeft As Boolean = False
        ''' <summary>Steht die senkrechte Bildlaufleiste des Anpassungspanels immer da, statt sich
        ''' auszublenden, solange der Zeiger nicht darueber ist? Ab Werk automatisch, also wie
        ''' bisher. Wer viel scrollt, sieht so immer, wo im Panel er steht, und trifft die Leiste
        ''' beim ersten Griff.</summary>
        Public Property EditorAdjustmentsScrollBarAlwaysVisible As Boolean = False
        ''' <summary>Steht unten im Anpassungspanel eine Leiste, die zum vorigen und naechsten
        ''' Anpassungswerkzeug wechselt? Ab Werk an (seit 1.0.1-2). Die Tasten STRG+TAB und STRG+SHIFT+TAB gelten
        ''' unabhaengig davon immer.</summary>
        Public Property EditorToolSwitcher As Boolean = True
        ''' <summary>Regler mit Farbbedeutung zeigen ihre Wirkung als Farbverlauf (Temperatur,
        ''' Tönung, Sättigung, Farbmischer, Kalibrierung, Punktfarbe). Ab Werk an (seit 1.0.1-2); aus
        ''' sind alle Regler die gewohnten in der Akzentfarbe.</summary>
        Public Property ColoredSliders As Boolean = True
        ''' <summary>KOMPAKTMODUS der Anpassungen: statt der fuenf Werkzeuge Anpassen, Farbe, Details,
        ''' Effekte und Filter steht in der Werkzeugleiste EINES, "Anpassungen", das alle ihre
        ''' Gruppen untereinander zeigt, und darin ist immer nur eine Gruppe aufgeklappt. Ab Werk aus.</summary>
        Public Property EditorCompactAdjustments As Boolean = False
        ''' <summary>Die Gruppe, die im Kompaktwerkzeug offen ist (Schluessel wie ExpanderState.Key),
        ''' leer heisst: alle zu. EIGENS gemerkt und nicht in EditorExpanderStates: die Gruppen sind
        ''' dieselben wie in den Einzelwerkzeugen, und das Zuklappen im Kompaktmodus soll dort nichts
        ''' zuklappen.</summary>
        Public Property EditorCompactOpenGroup As String = "light"
        ''' <summary>Klappt das Aufklappen einer Gruppe im Kompaktwerkzeug die anderen zu (ab Werk)? Aus:
        ''' die Gruppen klappen nur, wenn man sie anklickt, und ihr Zustand steht in
        ''' <see cref="EditorCompactExpanderStates"/>.</summary>
        Public Property EditorCompactAutoCollapse As Boolean = True
        ''' <summary>Auf- und Zu-Zustand der Gruppen im Kompaktwerkzeug ohne automatisches Zuklappen.
        ''' Getrennt von EditorExpanderStates, das den fuenf Einzelwerkzeugen gehoert: dieselben
        ''' Gruppen, aber zwei Ansichten, und jede behaelt ihren Stand. Fehlt ein Eintrag, ist offen,
        ''' was mit automatischem Zuklappen zuletzt offen war.</summary>
        Public Property EditorCompactExpanderStates As New Dictionary(Of String, Boolean)()
        ''' <summary>Reihenfolge der Bloecke im Kompaktwerkzeug, als Kennungen aus
        ''' <see cref="AppSettingsService.CompactGroupBlocks"/> (erster Schluessel eines Blocks).
        ''' Leer heisst: wie im Panel. Die Einzelwerkzeuge behalten ihre Reihenfolge.</summary>
        Public Property EditorCompactGroupOrder As String = ""
        ''' <summary>Die Reihenfolge der Gruppen im Werkzeug Erweiterungen: Kennungen mit Komma.
        ''' Was hier nicht steht, folgt nach Name. Gesetzt in den Einstellungen, sofort gespeichert
        ''' wie Laden und Entfernen (ExtensionService.MoveInOrder).</summary>
        Public Property ExtensionOrder As String = ""
        ''' <summary>Erweiterungen, die im Werkzeug nicht erscheinen: Kennungen mit Komma. Sie
        ''' rechnen in Bildern weiter, wie ausgeblendete Anpassungsgruppen
        ''' (HiddenAdjustmentGroups); ausgeblendet ist nur das Bedienen.</summary>
        Public Property HiddenExtensions As String = ""
        ''' <summary>Mitgelieferte Erweiterungen, die der Nutzer ins Werkzeug geholt hat: Kennungen
        ''' mit Komma. Mitgelieferte sind ab Werk ausgeblendet, damit das Werkzeug nur erscheint,
        ''' wer es will (ExtensionService.IsHidden).</summary>
        Public Property ShownExtensions As String = ""
        ''' <summary>Woher jede Erweiterung geladen wurde: Kennung nach Pfad der Ursprungsdatei.
        ''' "Neu einlesen" holt sie von dort erneut (ExtensionService.RefreshFromSources).</summary>
        Public Property ExtensionSources As New Dictionary(Of String, String)()
        ''' Werkzeug, das beim Betreten des Editors aktiv ist: "Selection" (Auswahl) oder
        ''' "Adjust" (Anpassen). Ab Werk steht der Editor direkt bei den Anpassungen.
        Public Property EditorStartupTool As String = "Adjust"

        ''' <summary>Was mit den TEXTEBENEN einer fremden Photoshop-Datei geschieht: "Ask" fragt bei
        ''' jedem Öffnen, "Text" übernimmt sie als tippbaren Text, "Image" als Bildpunkte. Ab Werk
        ''' wird gefragt - beides ist vertretbar, und welche Seite man will, hängt am Vorhaben.</summary>
        Public Property PsdTextImport As String = "Ask"
        ''' Reihenfolge der drei Werkzeuggruppen in der linken Editor-Leiste, von oben nach unten.
        ''' Erlaubt sind genau "Adjust", "Transform" und "Tools", jeder Name genau einmal.
        Public Property EditorToolGroupOrder As String = "Adjust,Transform,Tools"
        ''' Anpassungsgruppen, die im Editor NICHT erscheinen sollen, als Komma-Liste ihrer
        ''' Schluessel. Leer heisst: alle sind da. Ausblenden aendert nur die Anzeige - eingestellte
        ''' Werte bleiben erhalten und wirken weiter.
        Public Property HiddenAdjustmentGroups As String = ""
        ''' Gemerkter Auf-/Zuklapp-Zustand jeder Editor-Gruppe (Expander), Schlüssel = stabiler
        ''' Gruppenname (siehe Controls.ExpanderState). Fehlt ein Schlüssel, gilt der XAML-Standard.
        Public Property EditorExpanderStates As New Dictionary(Of String, Boolean)()
        ''' „Originale überschreiben" im Filter-anwenden-Dialog - bleibt über Sitzungen erhalten
        '''.
        Public Property BatchFilterOverwriteOriginals As Boolean = False
        ''' <summary>Entrauschen im Filter-anwenden-Dialog: die feste Staerke und das Restkorn der
        ''' Automatik. Gemerkt wird nur WIE, nicht OB: das Entrauschen selbst steht bei jedem Oeffnen
        ''' auf aus, weil es je RAW Zeit kostet und ein vergessener Haken aus einem schnellen Stapel
        ''' einen langen macht. Ein Feld BatchDenoiseModel aus der Zeit der beiden Modelle wird beim
        ''' Lesen uebergangen.</summary>
        Public Property BatchDenoiseStrength As Double = 100
        Public Property BatchDenoiseGrain As Double = 50
        ''' „Originale überschreiben" im Wasserzeichen-anwenden-Dialog - bleibt über Sitzungen erhalten
        ''' (analog zu Filter anwenden).
        Public Property BatchWatermarkOverwriteOriginals As Boolean = True
        ''' „Originale überschreiben" im Bildgröße-ändern-Dialog. Standard AN = bisheriges Verhalten;
        ''' abgewählt entstehen Kopien mit Formatauswahl wie beim Filter-Dialog.
        Public Property BatchResizeOverwriteOriginals As Boolean = True

        ''' Welche Sektionen im Dialog "Exportieren nach" zuletzt aktiv waren - der Sammel-Export
        ''' wird meist mit derselben Zusammenstellung wiederholt.
        Public Property ExportToUseFilter As Boolean = False
        Public Property ExportToUseWatermark As Boolean = False
        Public Property ExportToUseResize As Boolean = False
        Public Property ExportToUseCrop As Boolean = False
        ''' Das Seitenverhaeltnis dazu, ein Name aus CropAspectRatios.
        Public Property ExportToCropAspect As String = ""
        ''' „Wasserzeichen nicht mitskalieren" im Export-Dialog: normalerweise gelten die Maße der
        ''' Vorlage für das Originalbild und schrumpfen mit der Verkleinerung mit. Ist der Schalter
        ''' an, gelten sie für das fertige Bild - das Wasserzeichen bleibt in jeder Ausgabegröße
        ''' gleich groß.
        Public Property ExportToWatermarkKeepSize As Boolean = False
        ''' Abstand der EINRAST-Linien (Sicherheitsabstand) zu den Bildrändern in Prozent - die
        ''' pinken Ziel-Linien, an denen Objekte beim Verschieben einrasten
        ''' (präzisiert: gemeint war diese Linie, nicht das Zuschneiden-Werkzeug).
        ''' 0 = deaktiviert; Ränder und Mitte rasten immer. 4 = bisheriges festes Verhalten.
        Public Property EditorSnapMarginPercent As Integer = 4
        ''' <summary>Was die kleine Anzeige neben der Pipette nennt: "Hex", "Rgb" oder "Both"
        ''' (siehe <see cref="AppSettingsService.PickerReadoutChoices"/>). Ab Werk beides.</summary>
        Public Property PickerReadout As String = AppSettingsService.PickerReadoutDefault
        ''' Ob der Vorher/Nachher-Vergleich im Editor zuletzt eingeschaltet war - gemerkter Bedienzustand
        ''' (wie die Info-Leiste), kein Schalter in den Einstellungen.
        Public Property EditorShowComparison As Boolean = True

        ''' <summary>Die beiden Leinwand-Haken des Ausrichtens, wie sie zuletzt standen. Sie sagen,
        ''' WIE gedreht wird, und nicht, wie weit - eine Gewohnheit also, keine Eigenschaft des
        ''' Bildes, und sie kehren beim naechsten Start zurueck. Bewusst so, siehe
        ''' FALLEN_UND_ENTSCHEIDUNGEN.md.
        '''
        ''' Ab Werk beide AUS: die Leinwand bleibt dann, wie sie ist. Ein GELADENES Rezept sticht
        ''' die Erinnerung aus - dort steht, was dieses Bild tatsaechlich tut; die Erinnerung gilt
        ''' fuer ein Bild ohne Drehung und fuer das Zuruecksetzen.
        '''
        ''' Sie schliessen sich aus (erweitern gegen zuschneiden). Gespeichert werden sie trotzdem
        ''' getrennt, weil "beide aus" ein eigener, gueltiger Stand ist.</summary>
        Public Property EditorStraightenExpandCanvas As Boolean = False
        Public Property EditorStraightenAutoCrop As Boolean = False
        ''' Haken "Automatisch fuellen" der Perspektive: die Groesse folgt der Verzerrung, sodass
        ''' keine leere Ecke bleibt. Eine Gewohnheit wie die beiden Haken des Begradigens, deshalb
        ''' hier und nicht im Rezept - dort steht der fertige Wert der Groesse.
        Public Property EditorPerspectiveAutoFill As Boolean = False
        Public Property ViewerInfoSidebarExpanded As Boolean = True
        ''' <summary>Die Info-Leiste im Vollbild, ab Werk aus: wer im Fenster die Leiste offen hat,
        ''' will das Vollbild trotzdem frei sehen. Knopf und I im Vollbild legen denselben Wert um.</summary>
        Public Property FullscreenInfoSidebarExpanded As Boolean = False
        ''' <summary>Der Filmstreifen im Vollbild steht dauerhaft, ab Werk aus; sein Knopf in der
        ''' Bedienleiste legt denselben Wert um. Aus, erscheint er nur ueber den Rand.</summary>
        Public Property FullscreenFilmstripPinned As Boolean = False
        ''' <summary>Der Einrichtungsassistent ist einmal durchlaufen oder uebersprungen worden. Ab
        ''' Werk False, und zwar auch fuer eine schon vorhandene Einstellungsdatei, die den Wert
        ''' noch nicht kennt: so erscheint der Assistent nach dem Update genau einmal auch bei
        ''' bestehenden Installationen, mit deren Einstellungen vorausgewaehlt.</summary>
        Public Property SetupAssistantDone As Boolean = False
        ''' <summary>Fassung der Vorgaben von 1.0.1-2. Fehlt das Feld in der Datei, stammt sie von
        ''' davor, und Load setzt EINMAL die neuen Vorgaben (Aufbau des Editors, Regler, Akzent,
        ''' Kachelzeichen, Farben nach Kameramodell) und zeigt den Einrichtungsassistenten noch
        ''' einmal. Danach bleibt jede Wahl.</summary>
        Public Property EditorLayoutDefaultsVersion As Integer = 1
        ''' <summary>Das Kennwort des Anmeldefensters AM RECHNER, nur als Hash
        ''' (AppLockService.HashPassword: Verfahren, Rundenzahl, Salz und Ergebnis in einer Zeile).
        ''' Leer heisst: das Fenster am Rechner sperrt sich nie. Mit dem Browser hat es nichts zu
        ''' tun, dort gilt <see cref="BrowserOwnerPasswordHash"/>. Das Kennwort selbst steht
        ''' nirgends. Wer es vergessen hat, loescht diesen Eintrag, solange die Anwendung nicht
        ''' laeuft.</summary>
        Public Property AppLockPasswordHash As String = ""
        ''' <summary>Das Kennwort des Eigentuemers (Administrators) fuer die Anmeldung im Browser,
        ''' nur als Hash, im selben Format. Leer heisst: der Browser zeigt die Einrichtung. Gesetzt
        ''' von der Einrichtung, "Kennwort vergessen", dem Zugang in den Einstellungen im Browser und
        ''' einmal aus <see cref="AppLockPasswordHash"/> (<see cref="OwnerPasswordMigrated"/>).</summary>
        Public Property BrowserOwnerPasswordHash As String = ""
        ''' <summary>Die einmalige Uebernahme ist gelaufen: wer vor der Trennung ein Kennwort hatte,
        ''' das zugleich die Anmeldung im Browser war, bekam es als Kennwort des Eigentuemers
        ''' (AppLockService.MigrateOwnerPassword). Ab Werk False, also auch fuer eine vorhandene
        ''' Datei, die den Wert noch nicht kennt.</summary>
        Public Property OwnerPasswordMigrated As Boolean = False
        ''' <summary>Der Benutzername des Eigentuemers fuer die Anmeldung im Browser, festgelegt in
        ''' der Ersteinrichtung zusammen mit dem Kennwort. Leer bei einer Installation, deren
        ''' Kennwort aus den Einstellungen stammt: dann legt die naechste Anmeldung im Browser ihn
        ''' einmal fest. Das Anmeldefenster am Rechner fragt nicht danach.</summary>
        Public Property AppLockUserName As String = ""
        ''' <summary>Die E-Mail-Adresse des Eigentuemers, fuer "Kennwort vergessen" im Browser. Leer
        ''' heisst: es geht keine Nachricht an ihn. Eindeutig unter allen Benutzern
        ''' (UserAccountService).</summary>
        Public Property AppLockUserEmail As String = ""
        ''' <summary>Die Sprache des Eigentuemers auf der mobilen Seite und in Nachrichten, leer heisst
        ''' automatisch (Accept-Language). Die volle Oberflaeche bleibt in der Sprache der Anwendung.</summary>
        Public Property AppLockUserLanguage As String = ""
        ''' <summary>Die weiteren Benutzer des Browsers neben dem Eigentuemer (UserAccountService).
        ''' Ohne Kennwort: die Hashes stehen getrennt in <see cref="BrowserUserPasswordHashes"/>,
        ''' damit eine Sicherung sie ohne Zustimmung weglassen kann und die Benutzer trotzdem
        ''' mitnimmt.</summary>
        Public Property BrowserUsers As New List(Of BrowserUserSettings)()
        ''' <summary>Die Rechte der Benutzer je Ordner, vererbt auf Unterordner; die naechstliegende
        ''' Regel gewinnt (UserAccountService.LevelFor).</summary>
        Public Property BrowserFolderRules As New List(Of BrowserFolderRuleSettings)()
        ''' <summary>Je Benutzerkennung der Hash seines Kennworts, im selben Format wie
        ''' <see cref="AppLockPasswordHash"/>. Gehoert zu den Zugangsdaten einer Sicherung.</summary>
        Public Property BrowserUserPasswordHashes As New Dictionary(Of String, String)()
        ''' <summary>Je Benutzerkennung (auch "owner" fuer den Eigentuemer) das Geheimnis seines
        ''' zweiten Faktors in Base32 (TwoFactorService). In der Datei verschluesselt wie
        ''' <see cref="MailSmtpPassword"/>; gehoert zu den Zugangsdaten einer Sicherung.</summary>
        Public Property TwoFactorSecrets As New Dictionary(Of String, String)()
        ''' <summary>Je Benutzerkennung die SHA-256 seiner unbenutzten Wiederherstellungscodes, mit
        ''' Komma getrennt. Gehoert zu den Zugangsdaten einer Sicherung.</summary>
        Public Property TwoFactorRecoveryHashes As New Dictionary(Of String, String)()
        ''' <summary>Je Benutzerkennung der zuletzt benutzte Zeitschritt des zweiten Faktors; ein
        ''' Code dieses oder eines frueheren Schritts gilt nicht noch einmal.</summary>
        Public Property TwoFactorLastSteps As New Dictionary(Of String, Long)()
        ''' <summary>Der Server fuer den Mailversand ("Kennwort vergessen"), leer heisst: es geht
        ''' keine Nachricht hinaus (MailService).</summary>
        Public Property MailSmtpHost As String = ""
        Public Property MailSmtpPort As Integer = 587
        ''' <summary>"StartTls", "Ssl" oder "None".</summary>
        Public Property MailSmtpSecurity As String = "StartTls"
        Public Property MailSmtpUserName As String = ""
        ''' <summary>Das Kennwort des Mailservers. In der Datei verschluesselt wie der
        ''' Immich-Schluessel (SecretProtectionService), in einer Sicherung nur mit den
        ''' Zugangsdaten.</summary>
        Public Property MailSmtpPassword As String = ""
        ''' <summary>Der Absender der Nachrichten, wie eingetragen: eine Adresse oder
        ''' "Name &lt;adresse&gt;" (MailSettings.TryParseSender zerlegt ihn). Leer gilt der
        ''' Benutzername, wenn er eine E-Mail-Adresse ist; ohne eigenen Namen heisst der Absender
        ''' FerrumPix.</summary>
        Public Property MailSenderAddress As String = ""
        ''' <summary>Die Adresse, unter der FerrumPix von aussen erreichbar ist, etwa
        ''' https://fotos.example.org. Gesetzt, bildet sie den Verweis in der Nachricht zum
        ''' Zuruecksetzen; leer gilt die Adresse, ueber die der Browser gerade kam.</summary>
        Public Property BrowserPublicAddress As String = ""
        ''' <summary>Der Notweg fuer das Kennwort des Eigentuemers (BrowserBridge.ResetAdminSwitch)
        ''' hat schon gewirkt, solange die Angabe gesetzt bleibt. Faellt sie beim Start weg, wird
        ''' der Vermerk geloescht, und ein spaeteres Setzen wirkt wieder einmal.</summary>
        Public Property AdminPasswordResetConsumed As Boolean = False
        ''' <summary>Der Hash des Startkennworts (BrowserBridge.InitialPasswordVariable), mit dem
        ''' zuletzt ein neues Kennwort des Eigentuemers festgelegt wurde. Solange die Angabe dieses
        ''' Kennwort traegt, wird es nicht mehr angenommen, auch wenn das Kennwort des Eigentuemers
        ''' von Hand geloescht wurde. Der Notweg (ResetOwnerPassword) leert ihn: danach gilt das
        ''' Startkennwort wieder, mit Pflicht zum Wechsel.</summary>
        Public Property InitialPasswordUsedHash As String = ""
        ''' <summary>Nach so vielen Minuten ohne Eingabe sperrt sich die Anwendung; 0 heisst nie.
        ''' Erlaubt sind 0, 5, 15, 30 und 60 (AppLockService.NormalizeIdleMinutes).</summary>
        Public Property AppLockIdleMinutes As Integer = 0
        ''' <summary>Die Bewertungsleiste oben im Vollbild und in der Diashow, ab Werk an. Sie kommt
        ''' und geht mit der Bedienleiste unten; aus, bleibt sie ganz weg.</summary>
        Public Property FullscreenRatingBarVisible As Boolean = True
        ''' In der Galerie ist die Info-Leiste ab Werk ZU: dort stehen links schon Ordnerbaum und
        ''' Filter, und wer die Galerie oeffnet, sucht ein Bild und liest keine Metadaten.
        Public Property GalleryInfoSidebarExpanded As Boolean = False
        ''' Die linke Leiste der Galerie (Quellen, Ordnerbaum, Suchlisten) eingeklappt: die Kacheln
        ''' bekommen die ganze Breite. Umgeschaltet ueber den Knopf in der Fusszeile, wie die
        ''' Werkzeugleiste im Editor.
        Public Property GalleryFolderSidebarCollapsed As Boolean = False
        ''' Die gezogenen Breiten der beiden Leisten der Galerie, in Punkten. Begrenzt wird beim
        ''' Lesen (GalleryViewModel), eine Hand-Aenderung der Datei kann also nichts sprengen.
        Public Property GalleryFolderSidebarWidth As Double = 288
        Public Property GalleryInfoSidebarWidth As Double = 320
        ''' Ganzzahliger Versatz auf alle Text-Schriftgrößen (siehe FontScaleService). 0 = Auslieferung.
        Public Property FontSizeOffset As Integer = 0
        ''' <summary>Die alte Fassung: EIN Faktor fuer EINEN Bildschirm. Bleibt stehen, weil eine
        ''' vorhandene Einstellung sonst beim ersten Start verschwaende - beim Laden wandert sie
        ''' nach <see cref="ApplicationScaleFactors"/> und wird danach nicht mehr gelesen.</summary>
        Public Property ApplicationScale As Double = 1.0
        Public Property ApplicationScaleScreen As String = "HDMI-A-1"

        ''' <summary>Ein Faktor je Bildschirm. Avalonias X11-Weg sieht genau das vor: die Variable
        ''' AVALONIA_SCREEN_SCALE_FACTORS nimmt mehrere Paare, durch Semikolon getrennt, und
        ''' vergleicht den Namen mit dem Anzeigenamen des Bildschirms - demselben, den die
        ''' Einstellungen auflisten. Wer zwei Bildschirme mit verschiedener Punktdichte hat, brauchte
        ''' bisher einen Kompromiss fuer beide.</summary>
        Public Property ApplicationScaleFactors As New List(Of ScreenScaleSetting)()
        Public Property MainWindowLeft As Integer = -1
        Public Property MainWindowTop As Integer = -1
        Public Property MainWindowWidth As Double = 1536
        Public Property MainWindowHeight As Double = 1024
        ''' Nur maximiert/nicht maximiert. Der Viewer-Vollbildmodus (WindowState.FullScreen mit
        ''' verstecktem Zeiger) ist ein ANSICHTS-Modus und wird bewusst nicht wiederhergestellt -
        ''' beim Start ohne Bild waere er eine Sackgasse. Wer im Vollbild beendet, kommt maximiert zurueck.
        Public Property MainWindowMaximized As Boolean = False
        Public Property SavedSearches As New List(Of SavedSearchSettings)()
        Public Property VideoHardwareAcceleration As Boolean = False

        ''' <summary>Die gelernten Modelle auf der Grafikkarte rechnen lassen. AB WERK AUS.
        '''
        ''' Nicht, weil das Ergebnis ein anderes wäre - dieselbe Datei rechnet auf der Karte
        ''' dasselbe wie auf dem Prozessor -, sondern weil es Rechner gibt, auf denen es schadet:
        ''' eine im Prozessor eingebaute Grafikeinheit teilt sich den Speicher mit allem anderen,
        ''' und wenn ein großes Modell dort nicht hineinpasst, wird nicht nur das Modell langsam,
        ''' sondern die ganze Oberfläche. Wer seine Karte kennt, schaltet es ein. Die Einzelheiten
        ''' stehen bei <c>GpuAccelerationService</c>.</summary>
        Public Property GpuAccelerationEnabled As Boolean = False

        ''' <summary>WELCHE Grafikkarte, wenn mehrere im Rechner stecken. Leer heißt: die
        ''' Anwendung sucht sich eine aus und bevorzugt dabei die eigene Karte.
        '''
        ''' Der Wert ist der Schlüssel aus <c>GpuAccelerationService.GpuDeviceInfo</c>, also
        ''' Hersteller, Modell und Steckplatz - nicht die Stelle in der Liste. Zeigt er nach einem
        ''' Umbau ins Leere, greift wieder die Vorauswahl, statt die Funktion abzuschalten.</summary>
        Public Property GpuAccelerationDevice As String = ""

        ''' <summary>Wie die Probe auf einer Karte zuletzt ausging, je Kartenschluessel (siehe
        ''' GpuAccelerationDevice): "works" oder "failed", bei einem Fehler mit dessen Text hinter
        ''' einem Doppelpunkt. Ohne das stand nach jedem Programmstart wieder "nicht geprueft" da,
        ''' obwohl dieselbe Karte schon laengst gelaufen war. Ein neuer Treiber kann das Ergebnis
        ''' aendern; deshalb ueberschreibt JEDE Probe den Eintrag, auch die beim Modelllauf.</summary>
        Public Property GpuProbeResults As New Dictionary(Of String, String)()

        ''' <summary>Der Tempovergleich der Bildbearbeitung zwischen Karte und Prozessor
        ''' (ImageProcessor.MeasureGpuSpeed), je Karte und FerrumPix-Version: "gpuMs,cpuMs". Der
        ''' Vergleich rechnet ein Probebild sechsmal und lief in jeder Sitzung genau waehrend des
        ''' ersten Decodes; sein Ergebnis aendert sich zwischen zwei Sitzungen praktisch nie. Ein
        ''' neuer Treiber geht dabei durch, eine neue Version von FerrumPix misst neu, und "Pruefen" in
        ''' den Einstellungen misst immer.</summary>
        Public Property GpuSpeedResults As New Dictionary(Of String, String)()

        ''' <summary>Farbe und Tonwerte auf der Grafikkarte rechnen, in Vorschau, Export und
        ''' Stapel. AB WERK AN auf allen Systemen (Entscheidung 2026-12-07; der Prozessorweg allein
        ''' war bei einem Nutzer spuerbar langsam; unter macOS ist der Metal-Weg am Geraet nicht
        ''' geprueft). Wirkt nur auf neue Installationen: die settings.json traegt jede Eigenschaft,
        ''' vorhandene behalten ihren Wert. Beim ersten Einsatz laeuft eine Selbstpruefung gegen den
        ''' Prozessor; faellt sie durch, rechnet die Sitzung auf dem Prozessor weiter (siehe
        ''' <c>GpuImageService</c> und <c>ImageProcessor.CheckGpuImageProcessing</c>).</summary>
        Public Property GpuImageProcessing As Boolean = True

        ''' <summary>Wie oft zuletzt eine Sitzung mitten in der Arbeit der Karte endete
        ''' (<c>GpuImageService.StartFromSettings</c>). Kein Schalter: der Schutz zaehlt hier, statt
        ''' <see cref="GpuImageProcessing"/> zu ueberschreiben.</summary>
        Public Property GpuImageCrashCount As Integer = 0

        ''' <summary>Unter welcher Programmfassung und welchem Treiber <see cref="GpuImageCrashCount"/>
        ''' gezaehlt wurde (<c>GpuCrashStamp</c>). Unter einer anderen gilt der Zaehler nicht.</summary>
        Public Property GpuImageCrashStamp As String = ""

        ''' <summary>Den Reglerzug an Licht und Farbe direkt auf der Grafikkarte des Fensters zeigen
        ''' (Controls.GpuDragDisplay). Unabhaengig von <see cref="GpuImageProcessing"/>: es rechnet
        ''' nur die Anzeige waehrend des Zugs, nie das gespeicherte Bild. Ab Werk an; wirksam nur
        ''' unter Linux, unter Windows und macOS erst nach einer Pruefung am Geraet.</summary>
        Public Property GpuDragDisplay As Boolean = True

        ''' <summary>Mit wie vielen Faeden des Prozessors die Modelle rechnen (Entrauschen,
        ''' Vergroessern, Auswahl, Tiefe). 0 heisst Vorgabe: die Haelfte der logischen Kerne, damit
        ''' die Oberflaeche neben einem laufenden Modell bedienbar bleibt. Gelesen wird die Zahl
        ''' beim Bau einer Sitzung; eine Aenderung baut die naechste neu (AiModelService).</summary>
        Public Property ModelThreadCount As Integer = 0

        ''' <summary>Gesichter im eigenen Bestand suchen und zu Personen zusammenfassen. AB WERK AUS.
        '''
        ''' Kein Standardverhalten, sondern eine Entscheidung des Benutzers: die Erkennung liest den
        ''' ganzen Bestand durch und legt biometrische Merkmale in der Bibliothek ab. Das ist etwas
        ''' anderes als ein Stichwort, auch wenn es lokal bleibt - wer es nicht ausdrücklich
        ''' einschaltet, bekommt es nicht. Ohne die beiden Modelldateien bleibt der Schalter
        ''' wirkungslos; das entscheidet <c>AiModelService</c>.</summary>
        Public Property FaceRecognitionEnabled As Boolean = False

        ''' <summary>Aufnahmeorte BENENNEN: Ort und Land aus der Ortstabelle auf diesem Gerät. AB
        ''' WERK AUS. Der Name ist älter als die Funktion und bleibt, weil er in den gespeicherten
        ''' Einstellungen steht; mit der Kartenansicht hat der Schalter nichts zu tun, die hat
        ''' ihren eigenen (MapViewEnabled).</summary>
        Public Property PhotoMapEnabled As Boolean = False

        ''' <summary>Kartenansicht in der Galerie. AB WERK AUS, und eingeschaltet wird sie nur nach
        ''' einer Rückfrage: die Kacheln kommen von einem Server im Netz, und der abgerufene
        ''' Ausschnitt verrät ihm, wo fotografiert wurde. Bei einer Anwendung, die sonst nichts
        ''' nach draußen gibt, darf das niemand ungefragt bekommen.</summary>
        Public Property MapViewEnabled As Boolean = False

        ''' <summary>Die Kacheladresse mit {z}, {x} und {y}. Die Richtlinie der OSM-Stiftung
        ''' verlangt, dass sie sich ohne neue Programmfassung ändern lässt; darüber erreicht auch
        ''' ein eigener Server die Anwendung.</summary>
        Public Property MapTileUrl As String = MapTileService.DefaultTileUrl

        ''' <summary>Wie gross ein Gesicht mindestens sein muss, um ueberhaupt aufgenommen zu werden -
        ''' in Prozent der KUERZEREN Bildkante.
        '''
        ''' Relativ und nicht in Bildpunkten: 80 Punkte sind auf einem 24-Megapixel-Foto ein Kopf in
        ''' der Menge und auf einem Handyschnappschuss ein Portraet. Die Prozentzahl meint dasselbe
        ''' auf jedem Bild.
        '''
        ''' 0 heisst: keine zusaetzliche Grenze - dann gilt allein die absolute Untergrenze der
        ''' Erkennung (FaceDetectionService.MinimumFaceSize), unter der es ohnehin keine Merkmale
        ''' gibt. Wer auf einem Stadtfest nicht die dritte Reihe im Hintergrund in seiner
        ''' Personenliste haben will, dreht hier hoch.
        '''
        ''' AB WERK 3, und der Regler geht nur bis 10. Gemessen an einem gewachsenen Bestand: bei 4
        ''' Prozent hatte das kleinste noch behaltene Gesicht rund 100 bis 130 Punkte und lag damit
        ''' klar ueber der absoluten Untergrenze - der Wert schneidet nach Geschmack und nicht vor
        ''' Unbrauchbarem. 3 laesst etwas mehr stehen und liegt auf einem ueblichen Foto (kurze Kante
        ''' 3000) immer noch bei 90 Punkten. Nach oben ist bei 10 Schluss: dort faellt schon rund die
        ''' Haelfte aller gefundenen Gesichter weg, weiter zu drehen streicht Leute, die man haben
        ''' will.</summary>
        Public Property FaceMinimumSizePercent As Double = 3

        Public Property TransparencyBackgroundMode As String = "Checkerboard"
        Public Property TransparencyBackgroundColor As String = "#FFFFFFFF"
        Public Property LastBatchRenamePattern As String = "{name}_###"
        Public Property LastBatchRenameStart As Integer = 1
        Public Property LastBatchRenameStep As Integer = 1
        ''' Muster fuer die ZIELDATEINAMEN der Stapelfunktionen (Exportieren nach, Konvertieren
        ''' nach, Bildgroesse aendern, Filter/Wasserzeichen anwenden). Leer = Originalname behalten.
        ''' Wird ueber Dialogoeffnungen hinweg gemerkt: wer einmal ein Muster festgelegt hat, will
        ''' es beim naechsten Stapel meist wieder.
        Public Property LastTargetNamePattern As String = ""
        ''' <summary>Die letzte Stellung der Schalter "Uebernehmen" in Speichern unter, Export und
        ''' den Stapeldialogen, gemerkt beim Bestaetigen. EXIF steht nicht dabei: das folgt
        ''' PreserveMetadataOnSave, der Einstellung genau dafuer.</summary>
        Public Property LastTakeOverRating As Boolean = True
        Public Property LastTakeOverFavorite As Boolean = True
        Public Property LastTakeOverColorLabel As Boolean = True
        Public Property LastTakeOverPickState As Boolean = True
        Public Property LastTakeOverKeywords As Boolean = True
        Public Property LastTakeOverDescription As Boolean = True
        Public Property LastTakeOverCopyright As Boolean = True
        Public Property LastTakeOverPlace As Boolean = True
        ''' <summary>Das zuletzt in "Speichern unter" benutzte Namensmuster, wenn es eines war (mit
        ''' Platzhalter oder Zaehler). Es kommt beim naechsten Mal als "Zuletzt benutzt" wieder und
        ''' ist gewaehlt. Ein fester Name wird nicht gemerkt, er gehoert zu genau einem Bild; dann
        ''' bleibt es leer, und der Vorschlag aus EditorSaveAsNamePattern gilt. Getrennt von
        ''' LastTargetNamePattern: dort heisst leer "Name der Quelle".</summary>
        Public Property LastSaveAsNamePattern As String = ""
        ''' <summary>Die zuletzt in einem Dialog mit Formatwahl gewaehlte Farbtiefe, 8 oder 16 Bit je
        ''' Kanal. Sie kommt beim naechsten Mal wieder; gelten tut sie nur, wo der Dialog die Zeile
        ''' anbietet (Format mit 16 Bit und eine Quelle, die sie hergibt).</summary>
        Public Property LastSaveBitDepth As Integer = 8
        ''' <summary>Die zuletzt gewaehlte Stellung des Haekchens fuer die Dateinamen in der Collage.
        ''' Der Druckdialog hat sein eigenes.</summary>
        Public Property LastCollageShowFileNames As Boolean = False
        ''' <summary>Namensvorlage fuer „Speichern unter" im Editor. Sie spricht dieselben
        ''' Platzhalter wie das Stapel-Umbenennen; die Vorgabe markiert bearbeitete Kopien klar.</summary>
        Public Property EditorSaveAsNamePattern As String = "{name}_fx"
        ''' <summary>Zielordner zur Auswahl in Speichern unter und den Stapelfunktionen (Exportieren,
        ''' Konvertieren und die uebrigen), wie die Ziele des Imports: Name und Vorlage, aufgeloest je
        ''' Bild (TargetFolderTemplate). Die Vorgabe legt neben jedem Bild einen Unterordner an.</summary>
        Public Property SaveAsFolderTemplates As New List(Of ImportTargetSettings) From {
            New ImportTargetSettings With {.Name = "", .Template = "{folder}/export"}
        }
        ''' <summary>Dateinamen zur Auswahl in denselben Dialogen, mit den Platzhaltern des
        ''' Stapel-Umbenennens; aufgeloest beim Speichern, je Bild.</summary>
        Public Property SaveAsNameTemplates As New List(Of ImportTargetSettings) From {
            New ImportTargetSettings With {.Name = "", .Template = "{name}_{datetaken:yyyy-MM-dd}"}
        }
        ''' Kopierte Bildanpassungen als Rezept-JSON (die Pixel-Anpassungen, der Rahmen und die
        ''' Schritte von Ausrichten, Perspektive und Zuschnitt, die nur "Einfügen mit Auswahl"
        ''' auf Wunsch uebertraegt; keine anderen Objekte). Liegt in den Einstellungen statt im Arbeitsspeicher, damit
        ''' "Kopieren" in der einen Sitzung und "Einfuegen" in der naechsten funktioniert - genau
        ''' dafuer ist die Funktion da. Leer = nichts kopiert.
        Public Property CopiedAdjustments As String = ""
        ''' Die Haken "Geometrie" im Dialog "Einfügen mit Auswahl": welche Teile der Geometrie aus
        ''' der Ablage mitkommen (GeometryTransfer). Ab Werk keiner; gemerkt, weil eine Serie vom
        ''' Stativ meist in mehreren Durchgaengen eingefuegt wird.
        Public Property PasteGeometryStraighten As Boolean = False
        Public Property PasteGeometryPerspective As Boolean = False
        Public Property PasteGeometryCrop As Boolean = False
        Public Property LastBatchResizeWidth As Integer = 0
        Public Property LastBatchResizeHeight As Integer = 0
        Public Property LastBatchResizeScalePercent As Integer = 0
        Public Property LastBatchResizeLockAspect As Boolean = True
        ''' "Nicht vergroessern" im Bildgroessen-/Export-Formular (Standard aus = bisheriges Verhalten).
        Public Property LastBatchResizeNoUpscale As Boolean = False
        ''' "Lange Kante": statt Breite und Hoehe wird EIN Wert eingetragen, der bei jedem Bild die
        ''' laengere Kante begrenzt - die Ausrichtung ist dann egal. Das Seitenverhaeltnis ist dabei
        ''' zwingend gehalten.
        Public Property LastBatchResizeLongEdge As Boolean = False
        ''' "Rahmen nach Bildformat drehen": Breite und Hoehe tauschen, wenn das Bild anders herum liegt.
        Public Property LastBatchResizeRotateBox As Boolean = True
        Public Property LastBatchResizeInterpolation As String = "Bilinear"
        Public Property LastWatermarkPresetName As String = ""
        Public Property EnableDiagnosticLogging As Boolean = False
        ''' Zeichentablett: alles loest beim Druecken aus statt beim Loslassen. Warum es das gibt und
        ''' was es kostet, steht in TabletInputService.
        Public Property TabletMode As Boolean = False
        ''' Stiftdruck steuert die Größe von Pinsel, Radierer und Maskenpinsel. Wirkt nur, wenn das
        ''' Gerät einen Stift meldet; die Maus malt immer in voller Größe.
        Public Property PenPressureSize As Boolean = True
        ''' Wie stark ein Pinselzug geglättet wird, 0 bis 100. 0 folgt dem Zeiger genau; höhere Werte
        ''' ziehen den Strich wie an einer Schnur hinterher. Ab Werk 100: beim Malen ist ein ruhiger
        ''' Strich der Normalfall, wer ihn genau am Zeiger will, stellt ab.
        Public Property BrushSmoothing As Integer = 100
        ''' Empfindlichkeit von "Flecken anzeigen" beim Reparaturpinsel und beim Stempel, 0 bis 100.
        ''' Der Schalter selbst wird nicht gemerkt.
        Public Property EditorDustSensitivity As Double = 50
        ''' "An Kanten halten" beim Auswahl- und beim Maskenpinsel des Editors, ein Schalter fuer beide.
        Public Property EditorBrushFollowsContent As Boolean = False
        ''' "Feine Kante" beim Rahmen des Objektwerkzeugs, ein Schalter fuer Maske und Auswahl.
        Public Property EditorFineObjectEdge As Boolean = False
        ''' Eigene Gestenbelegung für Trackpads; standardmäßig aus, damit Mauswege unverändert bleiben.
        Public Property TrackpadMode As Boolean = False
        ''' Die Knoepfe in den Fusszeilen von Betrachter und Editor: das Mausrad hat ueber dem Bild keine
        ''' Wirkung (kein Zoomen, kein Blaettern, keine Pinselgroesse). Je Ansicht ein eigener Stand,
        ''' siehe ImageWheelLock.
        Public Property ViewerWheelDisabled As Boolean = False
        Public Property EditorWheelDisabled As Boolean = False
        ''' Was das blanke Mausrad im Viewer tut: "Navigate" blaettert, "Zoom" zoomt am Zeiger. STRG
        ''' dazu tut jeweils das andere, die rechte Taste zoomt immer. Ab Werk Blaettern.
        Public Property ViewerWheelAction As String = WheelActionNavigate
        ''' Dasselbe fuer Vollbild und Diashow, getrennt einstellbar.
        Public Property FullscreenWheelAction As String = WheelActionNavigate
        Public Const WheelActionNavigate As String = "Navigate"
        Public Const WheelActionZoom As String = "Zoom"
        ''' Zieht ein Zug mit der linken Taste im Viewer einen Zuschnittrahmen auf? Ab Werk aus: dann verschiebt der Zug ein vergroessertes Bild.
        Public Property ViewerCropDrag As Boolean = False
        ''' Eigene Seitenverhaeltnisse beim Zuschneiden, in der Reihenfolge des Anlegens, als "65:24" oder
        ''' "2.39:1" (immer mit Punkt). Gelesen und geaendert ueber CropAspectRatios.
        Public Property CustomCropAspects As New List(Of String)()
        ''' <summary>Die vom Anwender zuletzt vergebenen Stichwoerter, das juengste zuerst. Sie stehen in der
        ''' Vorschlagsliste des Stichwortfelds oben (InfoPanelViewModel.ArrangeTagSuggestions). Geschrieben
        ''' nur ueber <see cref="AppSettingsService.RememberRecentKeywords"/>.</summary>
        Public Property RecentKeywords As New List(Of String)()
        Public Property WatermarkPresets As New List(Of WatermarkPresetSettings)()
        ''' <summary>Eigene Verlaufsvorlagen der Gruppe Füllung, in der Reihenfolge des Anlegens.</summary>
        Public Property GradientPresets As New List(Of GradientPresetSettings)()
        ''' <summary>Die Programme im Untermenue "Öffnen mit", in der Reihenfolge der Einstellungen.</summary>
        Public Property OpenWithPrograms As New List(Of OpenWithProgramSettings)()
        ''' <summary>Wo gmic_qt liegt. Leer heisst: im Suchpfad suchen. Unter Windows liegt es dort
        ''' nicht, weil G'MIC als Archiv kommt - dann traegt der Nutzer den Pfad hier ein.</summary>
        Public Property GmicQtPath As String = ""
        ''' Gespeicherte Regler-Zusammenstellungen aus dem Anpassen-Werkzeug (siehe
        ''' AdjustmentPresetSettings) und der Name der zuletzt benutzten.
        Public Property AdjustmentPresets As New List(Of AdjustmentPresetSettings)()
        Public Property LastAdjustmentPresetName As String = ""
        ''' Die Kennung der zuletzt benutzten Anpassung. Seit jede Anpassung eine Datei ist
        ''' (AdjustmentPresetStore), duerfen zwei in verschiedenen Ordnern gleich heissen; der Name
        ''' darueber bleibt als Rueckfall fuer Einstellungen von frueher.
        Public Property LastAdjustmentPresetId As String = ""
        ''' Der eigene Ordner der Anpassungen bis 0.9.91. Die Anwendung liest ihn nicht mehr: die
        ''' Anpassungen liegen immer unter "Presets" im Datenordner. Steht hier noch einer, kopiert
        ''' der Umzug beim Start seine Anpassungen dorthin und leert danach die Angabe
        ''' (FolderLayoutMigration); der Ordner selbst bleibt unberuehrt, er gehoert dem Nutzer.
        Public Property AdjustmentPresetFolder As String = ""
        ''' Der Ordner, in den zuletzt eine Anpassung als XMP-Preset oder LUT geschrieben wurde;
        ''' dort schlaegt der Dialog "Anpassung speichern" die naechste Datei vor. Leer heisst der
        ''' Bilderordner.
        Public Property AdjustmentExportFolder As String = ""
        ' Der Name bleibt so: er ist der Schluessel in der settings.json. Umbenennen hiesse,
        ' dass bereits gespeicherte Presets bei vorhandenen Installationen verschwinden.
        ''' <summary>Objektivkorrektur (Verzeichnung, Farbquerfehler, Vignettierung) als
        ''' VORGABE fuer neue Bilder. Standard AN: die Korrektur beruht auf Messwerten des
        ''' jeweiligen Objektivs, und ohne Messwerte passiert ohnehin nichts. Pro Bild ist
        ''' sie im Werkzeug uebersteuerbar.</summary>
        Public Property LensCorrectionEnabled As Boolean = True
        ''' <summary>Die Farbsaeume beim ersten Oeffnen einer unbearbeiteten RAW messen und die Regler
        ''' Rot/Cyan und Blau/Gelb danach stellen (ChromaticAberrationAutomatic), in Editor und
        ''' Betrachter. Ab Werk AN; das Feld ist neu, eine aeltere Datei bekommt also das An ohne
        ''' Migration. Aus heisst: es wird nicht gemessen, eine unbearbeitete RAW entwickelt wie vor
        ''' der Automatik. Was in einem gespeicherten Rezept steht, gilt weiter; das Rezept
        ''' gehoert dem Bild, nicht dieser Vorgabe.</summary>
        Public Property AutoChromaticAberrationOnOpen As Boolean = True
        ''' <summary>Startwert der Farbrauschminderung (Regler "Farbe" der Rauschreduzierung, crs:ColorNoiseReduction)
        ''' fuer eine RAW ohne Rezept, 0 bis 100, 0 heisst aus. Vorgabe 25 wie beim Referenzprogramm:
        ''' mit 0 trug eine unbearbeitete RAW am Bestand rund das Dreifache von dessen Farbrauschen,
        ''' mit 25 bleibt die Zeichnung der Helligkeit gleich (siehe UneditedRawDefaultsVersion).
        ''' Ein gespeichertes Rezept traegt seinen eigenen Wert und bleibt davon unberuehrt.</summary>
        Public Property UneditedRawColorNoise As Integer = 25
        ''' <summary>Fassung der RAW-Startwerte. Fassung 3: Farbrauschen startet bei 25. Load hebt
        ''' den Werkswert 0 der Fassung 2 und der Zeit vor Fassung 1 einmal auf 25; in Fassung 1 war
        ''' 25 der Werkswert, eine 0 dort ist gewaehlt und bleibt.</summary>
        Public Property UneditedRawDefaultsVersion As Integer = 3
        ''' <summary>Startwert des Betrags beim Schaerfen (crs:Sharpness, 0 bis 150) fuer eine RAW ohne Rezept, mit
        ''' Detail 25. Vorgabe 40 wie beim Referenzprogramm; 0 heisst aus. Das Feld ist neu, eine
        ''' aeltere Datei bekommt also die 40 ohne Migration.</summary>
        Public Property UneditedRawSharpness As Integer = 40
        ''' <summary>Startwert der Rauschminderung der Helligkeit (Regler "Luminanz" der Rauschreduzierung,
        ''' crs:LuminanceSmoothing, 0 bis 100) fuer eine RAW ohne Rezept. 0 heisst aus, die Vorgabe.</summary>
        Public Property UneditedRawNoiseReduction As Integer = 0
        Public Property LensAssignments As New List(Of LensAssignment)()

        ''' <summary>Nur macOS: der Zeichenflaeche des Fensters den Farbraum sRGB aufpraegen.
        '''
        ''' ABGELOEST durch <see cref="MacWindowColorSpaceMethod"/>, bleibt aber als Eigenschaft
        ''' stehen: in vorhandenen Installationen liegt der Wert in der settings.json, und wer den
        ''' Versuch eingeschaltet hatte, soll das Verfahren bekommen und nicht ein stilles Aus. Die
        ''' Uebernahme geschieht beim Laden, danach ist der Schalter aus.</summary>
        Public Property MacTagWindowColorSpace As Boolean = False

        ''' <summary>Nur macOS: WIE der Farbraum aufgepraegt wird. Eines der
        ''' <see cref="MacWindowColorSpaceService.Methods"/>.
        '''
        ''' AB WERK "Fenster und Ebene zusammen", also AN. Am Gerät gemessen tragen drei der sieben
        ''' Verfahren; diese Kombination ist die haltbare, weil das Kennzeichen am Fenster bleibt,
        ''' wenn die Ebene des Zeichenwegs neu entsteht. Auf einem Bildschirm mit gewoehnlichem
        ''' Farbumfang ist die Umrechnung wirkungslos, das Kennzeichen also nie falsch.
        '''
        ''' Die uebrigen Verfahren bleiben waehlbar, aber nur bei eingeschaltetem Diagnoseprotokoll
        ''' sichtbar: sie sind fuer eine Rueckfrage da. Unbekanntes faellt beim Laden auf "Off"
        ''' zurueck.</summary>
        Public Property MacWindowColorSpaceMethod As String = MacWindowColorSpaceService.MethodWindowAndLayer

        ''' <summary>Ob die Werksvorgabe schon einmal angewandt wurde. Ohne diesen Merkposten bliebe
        ''' jeder, der die Fassung mit den Auswahllisten benutzt hat, auf dem damaligen Werkswert
        ''' "Off" stehen - der war die Vorgabe eines Versuchs und keine Wahl gegen die
        ''' Farbanpassung.</summary>
        Public Property MacWindowColorSpaceDefaultApplied As Boolean = False

        ''' <summary>ICC-Profil je Bildschirm (Windows und Linux): Name des Bildschirms (unter X11 der
        ''' RandR-Name des Anschlusses, etwa "DP-1") auf den Pfad der Profildatei. Fehlt ein
        ''' Bildschirm, bleibt er unumgerechnet. Siehe <see cref="DisplayProfileService"/>.</summary>
        Public Property DisplayProfiles As New Dictionary(Of String, String)(StringComparer.Ordinal)

        ''' <summary>Nur macOS: welchen Zeichenweg Avalonia nehmen soll (siehe
        ''' <see cref="AppSettingsService.MacRenderingModeChoices"/>). Ab Werk "Auto", also die
        ''' Reihenfolge des Toolkits.
        '''
        ''' Der Weg entscheidet mit, ob ein Farbraum ueberhaupt unterzubringen ist: nur der
        ''' Metal-Weg legt eine Ebene an, die einen tragen kann. Wirkt erst beim naechsten Start,
        ''' weil die Wahl vor dem Aufbau des Toolkits gilt.</summary>
        Public Property MacRenderingMode As String = AppSettingsService.MacRenderingModeDefault

        ''' <summary>Das Verfahren, mit dem aus den Sensordaten ein Farbbild wird (Demosaic).
        ''' Gespeichert wird der NAME, nicht LibRaws Nummer: die Nummern gehoeren einer fremden
        ''' Bibliothek und koennen sich zwischen ihren Staenden verschieben, der Name nicht.
        ''' Unbekanntes faellt beim Laden auf die Vorgabe zurueck. Gilt nur fuer Sensoren mit
        ''' Bayer-Muster; X-Trans hat mit <see cref="RawXTransPasses"/> eine eigene Wahl.</summary>
        Public Property RawDemosaicAlgorithm As String = AppSettingsService.RawDemosaicDefault
        ''' <summary>Durchgaenge der X-Trans-Interpolation fuer Fujis 6x6-Muster: 3 (Vorgabe) oder 1.
        ''' Unabhaengig vom Bayer-Verfahren oben. Eine Datei ohne das Feld stammt von davor; dort
        ''' leitete LibRaw die Durchgaenge aus dem Bayer-Verfahren ab (PPG ergab einen, alles andere
        ''' drei), und genau das wird beim Laden einmal uebernommen, damit sich kein Bild aendert
        ''' (<see cref="AppSettingsService.LegacyRawXTransPasses"/>).</summary>
        Public Property RawXTransPasses As Integer = AppSettingsService.RawXTransPassesDefault
        ' Legacy compatibility only. The RAW decoder always reads highlights un-clipped; this value
        ' is deliberately ignored and is no longer exposed as an application setting.
        Public Property RawHighlightUnclip As Boolean = True
        Public Property LightroomPresets As New List(Of XmpPresetSettings)()
        Public Property LutPresets As New List(Of LutPresetSettings)()

        ' Immich-Anbindung (self-hosted Foto-Server). Der Baum blendet den Immich-Zweig nur ein,
        ' wenn Enabled=True und eine Server-URL hinterlegt ist. Der API-Key steht in settings.json im
        ' Benutzerprofil, dort aber VERSCHLUESSELT (SecretProtectionService) - das ist eine Huerde
        ' gegen versehentliches Mitlesen beim Sichern oder in einem Bildschirmfoto, keine Sicherheit
        ' gegen jemanden mit Zugriff auf das Konto. Im SPEICHER steht der Wert im Klartext, sonst
        ' muesste jede der dutzenden Abfragen entschluesseln. Die Entscheidung dazu steht in
        ' FALLEN_UND_ENTSCHEIDUNGEN.md.
        Public Property ImmichEnabled As Boolean = False
        Public Property ImmichServerUrl As String = ""
        Public Property ImmichApiKey As String = ""
        ''' <summary>Der Server, zu dem <see cref="ImmichApiKey"/> gehoert, solange ImmichServerUrl auf
        ''' einen anderen zeigt; sonst leer. Regeln in <see cref="ServerCredential"/>.</summary>
        Public Property ImmichApiKeyServer As String = ""
        Public Property ImmichStoreRatingInDescription As Boolean = False
        Public Property ImmichStoreTagsInDescription As Boolean = False
        ' Bearbeitete Immich-Bilder: Standard ist, ein neues Asset anzulegen (das Original bleibt
        ' unangetastet). Mit ImmichUpdateExistingAssets=True ersetzt eine Bearbeitung stattdessen das
        ' Quell-Asset - erst dann ist im Editor auch „Speichern" (statt nur „Speichern unter") möglich.
        Public Property ImmichUpdateExistingAssets As Boolean = False
        ' Löschen wirkt standardmäßig NICHT auf den Server: ein versehentliches Entf in der Galerie soll
        ' keine Bilder aus Immich entfernen. ImmichDeletePermanently umgeht zusätzlich den Immich-Papierkorb.
        Public Property ImmichAllowDelete As Boolean = False
        ''' Wo die Zeitleiste am rechten Galerierand erscheint: "All" (Immich UND Ordner),
        ''' "Immich" (nur Immich-Ansichten), "Folders" (nur Ordner-/Suchansichten), "Off".
        Public Property GalleryTimelineMode As String = "All"
        Public Property ImmichDeletePermanently As Boolean = False

        ''' <summary>Erkannte Personen als Stichworte zurueck auf den Immich-Server schreiben.
        '''
        ''' AB WERK AUS, und das ist keine Vorsicht ohne Grund: der Server gehoert dem Benutzer, und
        ''' wer dort etwas hinschreibt, aendert Daten ausserhalb dieses Programms. Wer wen auf einem
        ''' Foto erkannt hat, ist ausserdem eine Angabe fuer sich - sie soll nicht als Nebenwirkung
        ''' eines Suchlaufs den Rechner verlassen. Geschrieben werden nur BENANNTE Gruppen.</summary>
        Public Property ImmichWritePeopleTags As Boolean = False

        ' Nextcloud mit der Memories-App als zweite Serverquelle.
        '
        ' Angemeldet wird mit einem APP-PASSWORT, nicht mit dem Kontopasswort: Nextcloud vergibt
        ' dafuer eigene Zeichenketten, die einzeln zurueckgezogen werden koennen, und bei aktiver
        ' Zwei-Faktor-Anmeldung ist es ohnehin der einzige Weg. Es liegt wie der Immich-Schluessel
        ' verschluesselt in dieser Datei und nicht in einem Tresor des Systems - dieselbe bewusste
        ' Entscheidung wie dort und dieselbe offene Baustelle.
        Public Property NextcloudEnabled As Boolean = False
        Public Property NextcloudServerUrl As String = ""
        Public Property NextcloudUserName As String = ""
        Public Property NextcloudAppPassword As String = ""
        ''' <summary>Wie <see cref="ImmichApiKeyServer"/>, fuer das App-Passwort.</summary>
        Public Property NextcloudAppPasswordServer As String = ""
        ''' <summary>Ab Werk AUS, aus demselben Grund wie bei Immich: ohne bewussten Schalter wirft
        ''' ein Entf in der Galerie nichts vom Server. Geloescht wird in den Nextcloud-Papierkorb.</summary>
        Public Property NextcloudAllowDelete As Boolean = False

        ''' <summary>Löschen umgeht den Nextcloud-Papierkorb.
        '''
        ''' Zwei Schalter statt einem, genau wie bei Immich: erst muss das Löschen auf dem Server
        ''' überhaupt erlaubt sein, und DANN erst entscheidet dieser, ob die Datei noch im Papierkorb
        ''' landet. Anders als bei Immich ist es dabei ein zweiter Schritt: WebDAV löscht immer in den
        ''' Papierkorb, endgültig wird es erst, wenn dort auch der Eintrag entfernt wird.</summary>
        Public Property NextcloudDeletePermanently As Boolean = False

        ''' <summary>Ordner im Dateibaum, in den hochgeladene Bilder gehen. Bei Immich stellt sich die
        ''' Frage nicht, weil es dort keine Ordner gibt; hier braucht ein Upload ein Ziel, und die
        ''' Wurzel des Benutzerordners waere ein Griff in fremde Ordnung. /Photos ist der Ordner, den
        ''' Nextcloud fuer die Fotos seiner eigenen Anwendungen anlegt.</summary>
        Public Property NextcloudUploadFolder As String = "/Photos"

        ''' <summary>Speichern ersetzt das Original auf dem Server, statt nur ein Rezept danebenzulegen.
        '''
        ''' AB WERK AUS, und anders als bei Immich ist das hier eine echte Wahl: Nextcloud kann das
        ''' Original an Ort und Stelle ersetzen (dieselbe Dateikennung, dieselben Alben und Freigaben).
        ''' Es ist aber ein Schreibvorgang in den Fotobestand des Benutzers, und die Vorgabe dieser
        ''' Anwendung bleibt die Begleitdatei: das Original bleibt Byte fuer Byte liegen. RAW und PSD
        ''' sind vom Ersetzen ausgenommen - ein Render statt der Rohdatei waere kein Speichern,
        ''' sondern ein Verlust.</summary>
        Public Property NextcloudReplaceOriginal As Boolean = False

        ' Zuletzt im Druckdialog gewählte Optionen. Sie gelten auch für das Zielformat PDF in
        ' „Speichern unter"/„Konvertieren nach", damit Drucken und PDF-Export dasselbe Seitenlayout
        ' liefern. Die Strings tragen die englischen Logikschlüssel, nie den übersetzten Anzeigetext.
        Public Property PrintPageSize As String = "A4"
        Public Property PrintLandscape As Boolean = False
        Public Property PrintMarginMm As Double = 10
        Public Property PrintFitMode As String = "Fit"
        Public Property PrintImagesPerPage As Integer = 1
        Public Property PrintShowCaption As Boolean = False
        Public Property PrintBorderless As Boolean = False

        ''' <summary>Die gespeicherten Druckoptionen als PrintOptions. Kontaktabzug-Einstellungen
        ''' (Bilder pro Seite, Unterschrift) reicht WriteSinglePagePdf bewusst nicht durch.</summary>
        Public Function ToPrintOptions() As PrintOptions
            Return New PrintOptions With {
                .PageSize = PrintPageSize,
                .Landscape = PrintLandscape,
                .MarginMm = PrintMarginMm,
                .FitMode = PrintFitMode,
                .ImagesPerPage = PrintImagesPerPage,
                .ShowCaption = PrintShowCaption,
                .Borderless = PrintBorderless
            }
        End Function
    End Class

    Public NotInheritable Class AppSettingsService
        Private Sub New()
        End Sub

        ''' <summary>Der Ordner der Einstellungen (AppFolders.ConfigRoot). Ausser settings.json
        ''' liegt dort nichts; alles andere gehoert in den Datenordner.</summary>
        Private Shared ReadOnly SettingsDirectory As String = AppFolders.ConfigRoot

        Private Shared ReadOnly SettingsPath As String = AppFolders.SettingsPath

        ''' Der zuletzt bekannte, bereits normalisierte Stand als JSON. Load liest daraus statt von der
        ''' Platte: die Einstellungen werden an 148 Stellen abgefragt, unter anderem aus Vorschaubild-Threads.
        Private Shared ReadOnly _cacheLock As New Object()
        Private Shared _cachedJson As String = Nothing

        ''' <summary>Der ausgewertete Stand, nicht nur sein Text.
        '''
        ''' <para>Bis zum 2026-08-27 merkte sich der Dienst allein den JSON-TEXT und baute daraus bei
        ''' JEDEM <see cref="Load"/> ein frisches Objekt: deserialisieren plus rund fünfzig
        ''' Normalisierungen. Gemessen an einer benutzten Einstellungsdatei (25 Vorlagen) sind das
        ''' 118 Mikrosekunden - je Aufruf, und aufgerufen wird an 148 Stellen, im Zweifel hundertfach
        ''' je Bedienschritt und aus Vorschaubild-Fäden heraus. Eine laufende Anwendung hat keinen Grund,
        ''' die Einstellungen immer wieder neu einzulesen.</para>
        '''
        ''' <para>ES GIBT GENAU EINEN STAND, und <see cref="Load"/> gibt ihn heraus - ohne Kopie.
        ''' Zwischenzeitlich bekam jeder Aufrufer seine eigene Ausfertigung, weil das übliche Muster
        ''' „laden, ändern, speichern" lautete und eine geteilte Instanz aus dem Ändern ein
        ''' sofortiges, ungespeichertes Wirken für alle gemacht hätte. Es gab 22 solcher Stellen,
        ''' 17 davon im Einstellungsdialog; sie gehen alle über <see cref="Update"/>. Mehrere Instanzen
        ''' desselben Einstellungsobjekts, je Anforderer neu erzeugt, hatten keinen Zweck.</para>
        '''
        ''' <para>DAMIT GILT EINE REGEL: wer etwas ändern will, ruft <see cref="Update"/>. Eine
        ''' Zuweisung am Ergebnis von <see cref="Load"/> wirkt sofort für alle und wird nie
        ''' gespeichert - ein stiller Fehler. Die Diagnose sucht dieses Muster im Quelltext
        ''' („Einstellungen: geändert wird nur über Update").</para></summary>
        Private Shared _cachedSettings As AppSettings = Nothing

        ' ── Zwei Prozesse, eine Datei ───────────────────────────────────────────
        '
        ' Jeder Prozess haelt seinen Stand im Speicher. Schriebe er ihn ganz, setzte ein zweites
        ' Fenster alles zurueck, was das erste seit seinem Start geaendert hat. Geschrieben wird
        ' deshalb der Stand der DATEI, und nur die Felder, die dieser Prozess seit seinem letzten
        ' eigenen Stand geaendert hat, werden darin ersetzt (MergeWithDisk). Eine Liste zaehlt als
        ' EIN Feld. Der eigene Stand im Speicher uebernimmt die Aenderungen des anderen nicht: sie
        ' gelten nach dem naechsten Start.
        '
        ' Alle vier unter _cacheLock.

        ''' <summary>Die Datei im Klartext, wie dieser Prozess sie zuletzt gelesen hat, oder der zuletzt
        ''' geschriebene eigene Stand. Traegt die Datei noch genau diesen Wert, hat ihn kein anderer
        ''' geaendert, und das beim Laden Angeglichene (Normalisieren, neue Vorgaben) darf hinein.</summary>
        Private Shared _baseFileJson As String
        ''' <summary>Der eigene Stand, gegen den eine eigene Aenderung erkannt wird: nach dem Laden als
        ''' Ausfertigung, nach dem ersten Schreiben als JSON. Beides Nothing: es gibt keinen (das Laden
        ''' scheiterte), dann gelten die Vorgaben als Grundlage.</summary>
        Private Shared _baseSettings As AppSettings
        Private Shared _baseJson As String
        ''' <summary>Zaehlt jedes Vergessen: ein Schreiben, das davor begann, traegt danach keine
        ''' Grundlage mehr ein.</summary>
        Private Shared _baseEpoch As Integer

        ''' <summary>Unter _cacheLock: den eben geladenen Stand samt seiner Grundlage merken.</summary>
        Private Shared Sub RememberLoaded(settings As AppSettings, fileJson As String)
            _cachedSettings = settings
            _baseFileJson = fileJson
            _baseSettings = CloneSettings(settings)
            _baseJson = Nothing
        End Sub

        ''' <summary>Unter _cacheLock: Stand und Grundlage vergessen.</summary>
        Private Shared Sub ForgetLoaded()
            _cachedJson = Nothing
            _cachedSettings = Nothing
            _baseFileJson = Nothing
            _baseSettings = Nothing
            _baseJson = Nothing
            _baseEpoch += 1
        End Sub

        ''' <summary>Vergisst den gemerkten Stand; das naechste Load liest die Datei neu. Nur fuer den
        ''' Start nach einer Wiederherstellung (CatalogBackupService.ApplyPendingRestore): wer dort
        ''' schon gelesen hat, etwa das Protokoll, haette sonst den alten Stand festgehalten.
        ''' Ein noch nicht geschriebener Stand faellt mit weg: er ist
        ''' aelter als die neue Datei, und der Zeitgeber schriebe ihn sonst anderthalb Sekunden
        ''' spaeter ueber sie.</summary>
        Friend Shared Sub InvalidateCache()
            SyncLock _writeLock
                _pendingJson = Nothing
                _flushTimer?.Stop()
            End SyncLock
            SyncLock _cacheLock
                ForgetLoaded()
            End SyncLock
            Threading.Interlocked.Increment(_generation)
        End Sub

        ''' <summary>Liest settings.json beim naechsten Load neu, sofern dieser Prozess nichts
        ''' Ungeschriebenes hat. Fuer den Start hinter dem Riegel des Datenordners
        ''' (AppFolders.PrepareAtStartup): ein anderer Prozess kann dort eben Datenordner und
        ''' Vormerkung geaendert haben, und ein vorher gemerkter Stand schriebe beim naechsten Update
        ''' den alten Ort zurueck. Gibt False zurueck, wenn ein eigener Stand aussteht; der bleibt.</summary>
        Friend Shared Function ReloadFromDiskIfNothingPending() As Boolean
            ' _flushLock dazu: ein Schreiben, das den Stand schon entnommen, aber noch nicht auf
            ' der Platte hat, liesse sonst die aeltere Datei einlesen.
            SyncLock _updateLock
                SyncLock _flushLock
                    SyncLock _writeLock
                        If _pendingJson IsNot Nothing Then Return False
                    End SyncLock
                    SyncLock _pendingFolderLock
                        If _pendingLastGalleryFolder IsNot Nothing Then Return False
                    End SyncLock
                    SyncLock _cacheLock
                        If _cachedJson Is Nothing AndAlso _cachedSettings Is Nothing Then Return True
                        ForgetLoaded()
                    End SyncLock
                    Threading.Interlocked.Increment(_generation)
                End SyncLock
            End SyncLock
            Return True
        End Function

        Private Shared _generation As Integer

        ''' <summary>Zaehlt jeden neuen Stand der Einstellungen (Speichern, Neueinlesen). Fuer
        ''' Abnehmer, die ein fertiges Ergebnis laenger halten und wissen muessen, ob es noch zu den
        ''' Einstellungen passt (das Vorentwickeln der Nachbarbilder im Betrachter): ein anderer Wert
        ''' heisst "vielleicht veraltet", nicht "sicher veraltet".</summary>
        Friend Shared ReadOnly Property Generation As Integer
            Get
                Return Threading.Volatile.Read(_generation)
            End Get
        End Property

        ''' <summary>Schreibt einen ausstehenden Stand sofort und sagt, ob er auf der Platte steht.
        ''' Fuer Schritte, nach denen etwas geloescht wird, das nur der neue Stand noch findet.</summary>
        Public Shared Function FlushNow() As Boolean
            Flush()
            SyncLock _writeLock
                Return _pendingJson Is Nothing
            End SyncLock
        End Function

        ''' Geschrieben wird verzögert und zusammengefasst. Sonst löste jedes Häkchen im Dialog ein
        ''' vollständiges Serialisieren samt Temporärdatei und Umbenennen aus. Flush erzwingt das Schreiben -
        ''' beim Programmende und immer dann, wenn ein Verlust der letzten Sekunde nicht hinnehmbar wäre.
        Private Const WriteDebounceMs As Integer = 1500
        Private Shared ReadOnly _writeLock As New Object()
        Private Shared _pendingJson As String = Nothing
        Private Shared _flushTimer As Timers.Timer = Nothing
        ''' Klammert einen GANZEN Schreibvorgang, vom Entnehmen bis zum Umbenennen. _writeLock allein
        ''' schuetzte nur das Entnehmen: ein Zeitgeber-Flush und ein weiterer konnten sich dann
        ''' ueberholen, und ein aelterer Stand landete nach einem neueren auf der Platte.
        Private Shared ReadOnly _flushLock As New Object()

        ''' <summary>Die Einstellungen liessen sich nicht schreiben. Der Stand bleibt vorgemerkt und
        ''' wird beim naechsten Schreiben erneut versucht, spaetestens beim Programmende. Kann von
        ''' einem Hintergrundfaden kommen.</summary>
        Public Shared Event WriteFailed As EventHandler

        ''' Die Klammer um LESEN-AENDERN-SPEICHERN. Ohne sie sind das drei Schritte, und zwei Faeden
        ''' koennen sich dazwischenschieben: der Zeitgeber-Faden schreibt beim Flush den gemerkten
        ''' Galerieordner, waehrend der Anzeigefaden eine Einstellung aendert. Beide starten dann vom
        ''' SELBEN alten Stand, und wer zuletzt speichert, wirft die Aenderung des anderen weg.
        '''
        ''' Die Sperre liegt UEBER _cacheLock und _writeLock, nie darunter - sonst gaebe es zwei
        ''' Reihenfolgen und damit eine Verklemmung. Save nimmt _cacheLock nur kurz und laesst es vor
        ''' ScheduleWrite wieder los; Flush ruft CommitPendingLastGalleryFolder VOR seinem _writeLock.
        Private Shared ReadOnly _updateLock As New Object()

        ''' Der zuletzt geöffnete Galerie-Ordner wird beim Navigieren nur gemerkt, nicht geschrieben. Ein
        ''' Ordnerklick soll gar nichts serialisieren; persistiert wird der Ordner gesammelt beim nächsten
        ''' Flush (Programmende oder ohnehin fälliger Schreibvorgang). Gelesen wird er nur beim Start.
        Private Shared ReadOnly _pendingFolderLock As New Object()
        Private Shared _pendingLastGalleryFolder As String = Nothing

        Shared Sub New()
            AddHandler AppDomain.CurrentDomain.ProcessExit, Sub(sender As Object, e As EventArgs) Flush()
        End Sub

        Public Shared Function Load() As AppSettings
            Try
                ' Der eine ausgewertete Stand, falls er schon vorliegt. Dann kostet ein Laden gar
                ' nichts mehr - weder Deserialisieren noch Normalisieren noch Kopieren.
                Dim bereitsAusgewertet As AppSettings = Nothing
                SyncLock _cacheLock
                    bereitsAusgewertet = _cachedSettings
                End SyncLock
                If bereitsAusgewertet IsNot Nothing Then Return bereitsAusgewertet

                Dim json As String
                Dim readError As Exception = Nothing
                SyncLock _cacheLock
                    If _cachedJson Is Nothing Then _cachedJson = ReadSettingsJson(readError)
                    json = _cachedJson
                End SyncLock

                ' Erst protokollieren, wenn _cachedJson steht: DiagnosticLogService.LogException fragt
                ' seinerseits Load nach EnableDiagnosticLogging. Aus ReadSettingsJson heraus zu
                ' protokollieren liefe deshalb in eine Endlosrekursion - SyncLock ist reentrant und
                ' hielte sie nicht auf.
                If readError IsNot Nothing Then DiagnosticLogService.LogException("Settings.Read", readError)

                ' AUCH DER LEERE STAND WIRD GEMERKT. Ohne das baute jeder Aufruf beim ersten Start
                ' (noch keine Datei) ein frisches Objekt, und die Zusage "es gibt genau einen Stand"
                ' gälte ausgerechnet dann nicht, wenn noch nichts gespeichert wurde.
                If String.IsNullOrEmpty(json) Then
                    Dim leer As New AppSettings()
                    SyncLock _cacheLock
                        If _cachedSettings IsNot Nothing Then Return _cachedSettings
                        RememberLoaded(leer, json)
                    End SyncLock
                    Return leer
                End If

                ' FELD FUER FELD, wenn das Ganze nicht geht: ein einziges Feld, dessen Art sich
                ' zwischen zwei Fassungen geaendert hat, kostete sonst die ganze Datei.
                Dim droppedFields As New List(Of String)()
                Dim settings = DeserializeSettings(json, droppedFields)
                If settings Is Nothing Then
                    ' "null" in der Datei: nichts zu lesen, aber auch nichts, was das naechste
                    ' Speichern ohne Sicherung ersetzen darf.
                    RequestPreserveBeforeWrite("the file holds no settings object")
                    Return New AppSettings()
                End If
                If droppedFields.Count > 0 Then
                    ' Die uebrigen Felder gelten; die verworfenen stehen nur noch in der Datei, und
                    ' das naechste Speichern ersetzt sie. Vorher wird sie deshalb gesichert (Flush).
                    ' Hier wird NICHT protokolliert: das Protokoll laedt die Einstellungen.
                    RequestPreserveBeforeWrite(UnreadableFieldsReason & String.Join(", ", droppedFields))
                End If

                ' STARTWERTE EINER UNBEARBEITETEN RAW, Fassung 3: Farbrauschen startet bei 25. Die
                ' Datei sagt, welcher Wert damals der Werksstand war: ohne das Feld (vor Fassung 1)
                ' und in Fassung 2 war es 0, das wird einmal auf 25 gehoben; ein anderer Wert ist
                ' gewaehlt und bleibt. In Fassung 1 war 25 der Werksstand, dort ist eine 0 gewaehlt
                ' und bleibt ebenfalls. Eine 0, die jemand in Fassung 2 bewusst gesetzt hat, ist vom
                ' Werksstand nicht zu unterscheiden und wird mitgehoben.
                Dim hasDefaultsVersion = json.IndexOf("""UneditedRawDefaultsVersion""", StringComparison.Ordinal) >= 0
                If Not hasDefaultsVersion OrElse settings.UneditedRawDefaultsVersion < 3 Then
                    Dim factoryWasZero = Not hasDefaultsVersion OrElse settings.UneditedRawDefaultsVersion <> 1
                    If factoryWasZero AndAlso settings.UneditedRawColorNoise = 0 Then settings.UneditedRawColorNoise = 25
                    settings.UneditedRawDefaultsVersion = 3
                End If

                ' ANALYSEBILD BEI DEN REGLERN, Fassung 1 (2026-10-25): ab Werk an statt aus. Eine
                ' Datei ohne das Feld stammt von davor; dort ist ein "aus" der alte Werksstand und
                ' keine Wahl, es wird einmal eingeschaltet. Wer danach abschaltet, behaelt aus. Die
                ' je Werkzeug gemerkten Darstellungen bleiben, sie sind gewaehlt.
                If json.IndexOf("""ScopeDefaultsVersion""", StringComparison.Ordinal) < 0 Then
                    settings.ScopeInAdjustmentPanels = True
                    settings.ScopeDefaultsVersion = 1
                End If

                ' VORGABEN 1.0.1-2, Fassung 1: einmal fuer JEDE Installation, auch bestehende, auf
                ' Entscheidung des Projekts. Werkzeugleiste "Mit Anpassungen" und "Nur Symbole", Panel
                ' rechts, farbige Regler und Werkzeugwechsel an, Akzent 75 %, Favorit und Metadaten
                ' auf den Kacheln erst beim Ueberfahren, Farben nach Kameramodell an; dazu erscheint
                ' der Einrichtungsassistent noch einmal, damit jeder den neuen Aufbau sieht und ihn
                ' dort gleich aendern kann. Nur fuer Dateien ohne das Feld; wer danach etwas waehlt,
                ' behaelt es.
                If json.IndexOf("""EditorLayoutDefaultsVersion""", StringComparison.Ordinal) < 0 Then
                    settings.EditorToolSelectorSide = ToolSelectorSideWithAdjustments
                    settings.EditorAdjustmentsPanelOnLeft = False
                    settings.EditorToolSelectorAuto = False
                    settings.EditorToolSidebarCollapsed = True
                    settings.ColoredSliders = True
                    settings.EditorToolSwitcher = True
                    settings.AccentStrength = 75
                    settings.GalleryFavoriteBadgeAlwaysVisible = False
                    settings.GalleryMetadataBadgesAlwaysVisible = False
                    settings.UseCameraColorTable = True
                    settings.SetupAssistantDone = False
                    settings.EditorLayoutDefaultsVersion = 1
                End If

                ' X-TRANS-DURCHGAENGE als eigene Einstellung (2026-11-28). Vorher entschied das
                ' Bayer-Verfahren mit: PPG ergab an einer RAF einen Durchgang, alles andere drei.
                ' Eine Datei ohne das Feld behaelt genau das, damit das Update kein Bild aendert.
                If json.IndexOf("""RawXTransPasses""", StringComparison.Ordinal) < 0 Then
                    settings.RawXTransPasses = LegacyRawXTransPasses(settings.RawDemosaicAlgorithm)
                End If

                settings.GalleryThumbnailSize = NormalizeThumbnailSize(settings.GalleryThumbnailSize)
                settings.GalleryViewMode = NormalizeGalleryViewMode(settings.GalleryViewMode)
                settings.MapTileUrl = MapTileService.NormalizeTemplate(settings.MapTileUrl)
                settings.ScopeMode = NormalizeScopeMode(settings.ScopeMode)
                settings.ScopePanelMode = NormalizeScopeMode(settings.ScopePanelMode)
                settings.ScopePanelToolModes = NormalizeScopePanelToolModes(settings.ScopePanelToolModes)
                settings.GallerySortMode = NormalizeGallerySortMode(settings.GallerySortMode)
                FolderSortScope.Normalize(settings)
                settings.GalleryGroupDateStep = NormalizeGalleryGroupDateStep(settings.GalleryGroupDateStep)
                settings.GalleryTimelineMode = NormalizeGalleryTimelineMode(settings.GalleryTimelineMode)
                settings.GalleryStartupFolderMode = NormalizeGalleryStartupFolderMode(settings.GalleryStartupFolderMode)
                settings.GalleryStartupCustomFolder = NormalizeFolderPath(settings.GalleryStartupCustomFolder)
                settings.LastGalleryFolder = NormalizeFolderPath(settings.LastGalleryFolder)
                settings.LastSaveAsTargetFolder = NormalizeFolderPath(settings.LastSaveAsTargetFolder)
                settings.GalleryFilterFavorite = NormalizeGalleryFilterFavorite(settings.GalleryFilterFavorite)
                settings.GalleryFilterRatings = NormalizeGalleryFilterRatings(settings.GalleryFilterRatings)
                settings.GalleryFilterFileType = NormalizeGalleryFilterFileType(settings.GalleryFilterFileType)
                settings.ThemeMode = NormalizeThemeMode(settings.ThemeMode)
                settings.AccentColor = NormalizeAccentColor(settings.AccentColor)
                settings.WindowButtonsSide = NormalizeWindowButtonsSide(settings.WindowButtonsSide)
                settings.StartupImageMode = NormalizeStartupImageMode(settings.StartupImageMode)
                settings.GalleryOpenTarget = NormalizeGalleryOpenTarget(settings.GalleryOpenTarget)
                settings.StartupNoImageMode = NormalizeStartupNoImageMode(settings.StartupNoImageMode)
                settings.LanguageMode = LocalizationService.NormalizeLanguageMode(settings.LanguageMode)
                settings.DateFormatMode = LocalizationService.NormalizeDateFormatMode(settings.DateFormatMode)
                settings.ThumbnailQuality = NormalizeThumbnailQuality(settings.ThumbnailQuality)
                settings.GalleryThumbnailMemoryCacheCapacity = NormalizeGalleryThumbnailMemoryCacheCapacity(settings.GalleryThumbnailMemoryCacheCapacity, settings.ThumbnailHighResolution)
                settings.JpgSaveQuality = NormalizeJpgSaveQuality(settings.JpgSaveQuality)
                settings.DefaultSaveFormat = NormalizeDefaultSaveFormat(settings.DefaultSaveFormat)
                settings.RawDemosaicAlgorithm = NormalizeRawDemosaicAlgorithm(settings.RawDemosaicAlgorithm)
                settings.RawXTransPasses = NormalizeRawXTransPasses(settings.RawXTransPasses)
                settings.PreferredRawDenoise = NormalizePreferredRawDenoise(settings.PreferredRawDenoise)
                NormalizeMacGraphicsSettings(settings)
                settings.PickerReadout = NormalizePickerReadout(settings.PickerReadout)
                settings.EditorToolSelectorSide = NormalizeToolSelectorSide(settings.EditorToolSelectorSide)
                settings.ViewerSlideshowIntervalSeconds = NormalizeViewerSlideshowIntervalSeconds(settings.ViewerSlideshowIntervalSeconds)
                settings.ViewerDoubleClickTarget = NormalizeViewerDoubleClickTarget(settings.ViewerDoubleClickTarget)
                settings.EditorHomeTarget = NormalizeEditorHomeTarget(settings.EditorHomeTarget)
                settings.ViewerFilmstripPosition = NormalizeFilmstripPosition(settings.ViewerFilmstripPosition)
                settings.EditorFilmstripPosition = NormalizeFilmstripPosition(settings.EditorFilmstripPosition)
                settings.FullscreenFilmstripPosition = NormalizeFilmstripPosition(settings.FullscreenFilmstripPosition)
                settings.EditorGridSize = NormalizeEditorGridSize(settings.EditorGridSize)
                settings.ViewerFitBehavior = NormalizeViewerFitBehavior(settings.ViewerFitBehavior)
                ' Einmalige Übernahme: vor der Trennung galt der Viewer-Wert für beide Ansichten.
                If String.IsNullOrWhiteSpace(settings.EditorFitBehavior) Then settings.EditorFitBehavior = settings.ViewerFitBehavior
                settings.EditorFitBehavior = NormalizeViewerFitBehavior(settings.EditorFitBehavior)
                settings.EditorFitMargin = NormalizeEditorFitMargin(settings.EditorFitMargin)
                settings.EditorStartupTool = NormalizeEditorStartupTool(settings.EditorStartupTool)
                settings.EditorToolGroupOrder = NormalizeEditorToolGroupOrder(settings.EditorToolGroupOrder)
                settings.EditorCompactGroupOrder = NormalizeEditorCompactGroupOrder(settings.EditorCompactGroupOrder)
                settings.HiddenAdjustmentGroups = NormalizeHiddenAdjustmentGroups(settings.HiddenAdjustmentGroups)
                settings.MainWindowWidth = NormalizeWindowDimension(settings.MainWindowWidth, 1536)
                settings.MainWindowHeight = NormalizeWindowDimension(settings.MainWindowHeight, 1024)
                settings.FontSizeOffset = NormalizeFontSizeOffset(settings.FontSizeOffset)
                settings.ApplicationScale = NormalizeApplicationScale(settings.ApplicationScale)
                settings.ApplicationScaleScreen = NormalizeApplicationScaleScreen(settings.ApplicationScaleScreen)
                settings.ApplicationScaleFactors = NormalizeScreenScaleFactors(settings)
                settings.SavedSearches = NormalizeSavedSearches(settings.SavedSearches)
                settings.CatalogWatchFolders = NormalizeCatalogWatchFolders(settings.CatalogWatchFolders)
                settings.CatalogIndexIntervalMinutes = NormalizeCatalogIndexIntervalMinutes(settings.CatalogIndexIntervalMinutes)
                settings.TransparencyBackgroundMode = NormalizeTransparencyBackgroundMode(settings.TransparencyBackgroundMode)
                settings.TransparencyBackgroundColor = NormalizeHexColor(settings.TransparencyBackgroundColor, "#FFFFFFFF")
                settings.LastBatchRenamePattern = NormalizeBatchRenamePattern(settings.LastBatchRenamePattern)
                settings.EditorSaveAsNamePattern = NormalizeEditorSaveAsNamePattern(settings.EditorSaveAsNamePattern)
                settings.EditorAdjustmentsPanelWidth = ViewModels.EditorViewModel.MigrateAdjustmentsPanelWidth(settings.EditorAdjustmentsPanelWidth)
                settings.LastBatchRenameStart = NormalizeBatchRenameStart(settings.LastBatchRenameStart)
                settings.LastBatchRenameStep = NormalizeBatchRenameStep(settings.LastBatchRenameStep)
                settings.LastBatchResizeWidth = NormalizeBatchResizeDimension(settings.LastBatchResizeWidth)
                settings.LastBatchResizeHeight = NormalizeBatchResizeDimension(settings.LastBatchResizeHeight)
                settings.LastBatchResizeScalePercent = NormalizeBatchResizeScalePercent(settings.LastBatchResizeScalePercent)
                settings.LastBatchResizeInterpolation = NormalizeResizeInterpolationModeName(settings.LastBatchResizeInterpolation)
                settings.LastWatermarkPresetName = NormalizePresetName(settings.LastWatermarkPresetName)
                settings.WatermarkPresets = NormalizeWatermarkPresets(settings.WatermarkPresets)
                settings.GradientPresets = NormalizeGradientPresets(settings.GradientPresets)
                settings.AdjustmentPresets = NormalizeAdjustmentPresets(settings.AdjustmentPresets)
                settings.LightroomPresets = NormalizeXmpPresets(settings.LightroomPresets)
                settings.LutPresets = NormalizeLutPresets(settings.LutPresets)

                ' Den ausgewerteten Stand merken - und genau ihn herausgeben. War ein anderer Faden
                ' schneller, gilt seiner: darauf kann schon eine Aenderung gespeichert sein.
                SyncLock _cacheLock
                    If _cachedSettings IsNot Nothing Then Return _cachedSettings
                    RememberLoaded(settings, json)
                End SyncLock
                Return settings
            Catch ex As JsonException
                ' Kaputte Datei: der nächste Save überschriebe sie mit Standardwerten. Vorher zur
                ' Seite legen, damit Presets und gespeicherte Suchen von Hand zu retten sind.
                BackupUnreadableSettings()
                ' Der Stand IST jetzt der leere - und auch er wird gemerkt, sonst laufen alle
                ' folgenden Aufrufe erneut in dieselbe kaputte Datei.
                Dim afterBackup As New AppSettings()
                SyncLock _cacheLock
                    If _cachedSettings IsNot Nothing Then Return _cachedSettings
                    _cachedJson = ""
                    RememberLoaded(afterBackup, "")
                End SyncLock
                Return afterBackup
            Catch
                ' Unbekannter Fehler: NICHT merken. Er kann vorübergehend sein (eine Datei, die
                ' gerade geschrieben wird), und ein gemerkter Leerstand hielte bis zum Neustart.
                ' Wer mit diesem Leerstand weiterarbeitet und speichert, ersetzte die Datei durch
                ' Vorgabewerte: vorher wird sie deshalb gesichert (Flush).
                RequestPreserveBeforeWrite("loading the settings failed")
                Return New AppSettings()
            End Try
        End Function

        ''' <summary>Eine eigene Ausfertigung der Einstellungen.
        '''
        ''' <para>ÜBER REFLEXION und nicht als Liste von Hand kopierter Felder: bei 161
        ''' Eigenschaften wäre eine vergessene ein stiller Fehler, der erst auffällt, wenn eine
        ''' Einstellung sich nicht mehr merken lässt. Die flache Kopie erledigt alle Skalare und
        ''' Zeichenketten auf einen Schlag (Zeichenketten sind unveränderlich und dürfen geteilt
        ''' werden); danach bekommt jede LISTE eine eigene Instanz samt eigener Elemente.</para>
        '''
        ''' <para>Die Elemente mitzukopieren ist kein Übereifer: die Vorlagenobjekte tragen
        ''' veränderliche Felder (etwa <c>IsLastApplied</c>), und ohne eigene Elemente schlüge eine
        ''' solche Änderung sofort auf den gemerkten Stand durch - also auf jeden anderen Leser,
        ''' ohne dass je gespeichert wurde.</para></summary>
        Private Shared Function CloneSettings(source As AppSettings) As AppSettings
            If source Is Nothing Then Return New AppSettings()
            Dim copy = source.ShallowCopy()
            For Each entry In CollectionProperties()
                Dim originalList = TryCast(entry.GetValue(source), IList)
                If originalList IsNot Nothing Then
                    Dim elementType = entry.PropertyType.GetGenericArguments()(0)
                    Dim newList = DirectCast(Activator.CreateInstance(entry.PropertyType), IList)
                    For Each element In originalList
                        newList.Add(CloneElement(element, elementType))
                    Next
                    entry.SetValue(copy, newList)
                    Continue For
                End If

                ' AUCH WOERTERBUECHER, nicht nur Listen. Das wurde beim ersten Anlauf uebersehen, und
                ' der Fehler war still: die flache Kopie reicht die Instanz weiter, ein Eintrag in
                ' EditorExpanderStates aenderte damit den gemerkten Stand, noch bevor gespeichert
                ' wurde - und blieb bei einem Fehlschlag des Speicherns trotzdem wirksam.
                Dim originalMap = TryCast(entry.GetValue(source), IDictionary)
                If originalMap Is Nothing Then Continue For
                Dim valueType = entry.PropertyType.GetGenericArguments()(1)
                Dim newMap = DirectCast(Activator.CreateInstance(entry.PropertyType), IDictionary)
                For Each key In originalMap.Keys
                    newMap(key) = CloneElement(originalMap(key), valueType)
                Next
                entry.SetValue(copy, newMap)
            Next
            Return copy
        End Function

        ''' <summary>Die SAMMLUNGS-Eigenschaften von <see cref="AppSettings"/>, EINMAL ermittelt -
        ''' Listen und Woerterbuecher. Die Reflexion selbst ist der teure Teil; sie je Kopie zu
        ''' wiederholen haette den Gewinn wieder aufgezehrt.
        '''
        ''' <para>Gesucht wird ueber den TYP und nicht ueber eine gepflegte Namensliste: eine neue
        ''' Sammlung in den Einstellungen ist damit von selbst dabei. Genau daran hing der erste
        ''' Anlauf, der nur Listen kannte und das eine Woerterbuch stillschweigend teilte.</para></summary>
        Private Shared _collectionProperties As Reflection.PropertyInfo() = Nothing

        Private Shared Function CollectionProperties() As Reflection.PropertyInfo()
            Dim cached = _collectionProperties
            If cached IsNot Nothing Then Return cached
            cached = GetType(AppSettings).GetProperties(Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance).
                Where(Function(p) p.CanRead AndAlso p.CanWrite AndAlso
                                  p.PropertyType.IsGenericType AndAlso
                                  (p.PropertyType.GetGenericTypeDefinition() Is GetType(List(Of )) OrElse
                                   p.PropertyType.GetGenericTypeDefinition() Is GetType(Dictionary(Of ,)))).
                ToArray()
            _collectionProperties = cached
            Return cached
        End Function

        ''' <summary>Ein Listenelement kopieren. Unveränderliche Elemente (Zahlen, Zeichenketten)
        ''' werden weitergereicht; alles andere bekommt ein neues Objekt mit denselben Werten.</summary>
        Private Shared Function CloneElement(element As Object, elementType As Type) As Object
            If element Is Nothing Then Return Nothing
            If elementType.IsValueType OrElse elementType Is GetType(String) Then Return element

            Try
                Dim copy = Activator.CreateInstance(elementType)
                For Each p In elementType.GetProperties(Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance)
                    If Not p.CanRead OrElse Not p.CanWrite OrElse p.GetIndexParameters().Length > 0 Then Continue For
                    p.SetValue(copy, p.GetValue(element))
                Next
                Return copy
            Catch
                ' Kein parameterloser Konstruktor oder eine Eigenschaft, die sich beim Setzen wehrt:
                ' dann lieber das Element teilen als die Einstellungen verlieren.
                Return element
            End Try
        End Function

        ''' <summary>Liest die Datei roh. Protokolliert selbst nichts - siehe Load.
        '''
        ''' <para>EINE DATEI, DIE DA IST UND SICH NICHT LESEN LAESST, ist kein leerer Stand. Ein
        ''' Virenpruefer oder ein Abgleichprogramm haelt sie oft nur einen Augenblick fest; deshalb
        ''' drei Versuche. Bleibt es dabei, gilt der Werksstand, aber die Datei wird vor dem
        ''' naechsten Schreiben gesichert (<see cref="RequestPreserveBeforeWrite"/>). Frueher
        ''' ersetzte das erste Speichern danach sie still durch lauter Vorgabewerte.</para></summary>
        Private Shared Function ReadSettingsJson(ByRef readError As Exception) As String
            For attempt = 1 To ReadAttempts
                Try
                    If Not File.Exists(SettingsPath) Then Return ""
                    Return UnprotectSecrets(File.ReadAllText(SettingsPath))
                Catch ex As Exception
                    readError = ex
                    If attempt < ReadAttempts Then Threading.Thread.Sleep(ReadRetryDelayMs)
                End Try
            Next
            RequestPreserveBeforeWrite("the file could not be read: " & readError.Message)
            Return ""
        End Function

        Private Const ReadAttempts As Integer = 3
        Private Const ReadRetryDelayMs As Integer = 40

        ''' <summary>Der Grund, aus dem die Datei vor dem naechsten Schreiben gesichert wird; Nothing,
        ''' wenn sie ohne Sicherung ersetzt werden darf. Gesetzt, wenn der Stand im Speicher nicht
        ''' alles traegt, was in der Datei steht: sie liess sich nicht lesen, das Laden scheiterte,
        ''' oder einzelne Felder waren unlesbar. Eingeloest in <see cref="Flush"/>.</summary>
        Private Shared _preserveBeforeWriteReason As String

        ''' <summary>Der Anfang des Grunds, wenn nur einzelne Felder unlesbar waren. Danach richtet
        ''' sich der Hinweis an den Nutzer (<see cref="SetAsideFileNotices"/>): einige Einstellungen
        ''' auf der Vorgabe, nicht alle.</summary>
        Private Const UnreadableFieldsReason As String = "unreadable fields: "

        ''' <summary>Merkt vor, dass die Datei vor dem naechsten Schreiben als Kopie gesichert wird.
        ''' Protokolliert nicht: es wird aus Load heraus gerufen, und das Protokoll laedt die
        ''' Einstellungen. Ein schon gemerkter Grund bleibt.</summary>
        Private Shared Sub RequestPreserveBeforeWrite(reason As String)
            Threading.Interlocked.CompareExchange(_preserveBeforeWriteReason, reason, Nothing)
        End Sub

        ''' <summary>Groesse und Zeitpunkt der Datei, wie dieser Lauf sie zuletzt geschrieben hat.</summary>
        Private Shared _lastWrittenStamp As String

        Private Shared Function SettingsFileStamp() As String
            Try
                Dim info As New FileInfo(SettingsPath)
                If Not info.Exists Then Return Nothing
                Return info.Length.ToString(CultureInfo.InvariantCulture) & "@" & info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Fuer den Pruefstand: steht eine Sicherung vor dem naechsten Schreiben aus?</summary>
        Friend Shared ReadOnly Property PreserveBeforeWritePending As Boolean
            Get
                Return Threading.Volatile.Read(_preserveBeforeWriteReason) IsNot Nothing
            End Get
        End Property

        ''' <summary>Die Eigenschaften, die die Datei setzen darf, nach ihrem Namen in der Datei.
        ''' Das Fach fuer Fremdes (<see cref="AppSettings.ExtensionData"/>) gehoert nicht dazu.</summary>
        Private Shared _settableProperties As Dictionary(Of String, Reflection.PropertyInfo)

        Private Shared Function SettableProperties() As Dictionary(Of String, Reflection.PropertyInfo)
            Dim cached = Threading.Volatile.Read(_settableProperties)
            If cached IsNot Nothing Then Return cached
            cached = New Dictionary(Of String, Reflection.PropertyInfo)(StringComparer.Ordinal)
            For Each p In GetType(AppSettings).GetProperties(Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance)
                If Not p.CanRead OrElse Not p.CanWrite OrElse p.GetIndexParameters().Length > 0 Then Continue For
                If p.GetSetMethod() Is Nothing Then Continue For
                If p.Name = NameOf(AppSettings.ExtensionData) Then Continue For
                cached(p.Name) = p
            Next
            Threading.Volatile.Write(_settableProperties, cached)
            Return cached
        End Function

        ''' <summary>Liest die Einstellungen aus dem Text der Datei.
        '''
        ''' <para>Zuerst wie immer am Stueck. Scheitert das, weil ein Feld eine andere Art traegt als
        ''' erwartet (eine Zahl, wo jetzt eine Liste steht, ein Text statt einer Zahl), FELD FUER
        ''' FELD: jedes lesbare gilt, jedes unlesbare behaelt seinen Vorgabewert und steht danach in
        ''' <paramref name="droppedFields"/>. Unbekannte Felder kommen ins Fach fuer Fremdes und
        ''' werden mitgeschrieben. Frueher verwarf ein einziges solches Feld die ganze Datei.</para>
        '''
        ''' <para>Ist der Text gar kein JSON-Objekt (abgeschnitten, Muell), wirft es JsonException;
        ''' dann wird die Datei als Ganzes beiseitegelegt (Load). Liefert Nothing fuer "null".</para></summary>
        Friend Shared Function DeserializeSettings(json As String, droppedFields As List(Of String)) As AppSettings
            Try
                Return JsonSerializer.Deserialize(Of AppSettings)(json)
            Catch ex As Exception When TypeOf ex Is JsonException OrElse TypeOf ex Is NotSupportedException OrElse
                                       TypeOf ex Is InvalidOperationException
                ' Weiter unten Feld fuer Feld.
            End Try

            Dim root = TryCast(Nodes.JsonNode.Parse(json), Nodes.JsonObject)
            If root Is Nothing Then Throw New JsonException("the settings file is not a JSON object")
            Dim result As New AppSettings()
            Dim properties = SettableProperties()
            For Each pair In root
                Dim target As Reflection.PropertyInfo = Nothing
                If Not properties.TryGetValue(pair.Key, target) Then
                    If result.ExtensionData Is Nothing Then result.ExtensionData = New Dictionary(Of String, JsonElement)(StringComparer.Ordinal)
                    result.ExtensionData(pair.Key) = JsonSerializer.SerializeToElement(pair.Value)
                    Continue For
                End If
                Try
                    Dim value = If(pair.Value Is Nothing, Nothing, pair.Value.Deserialize(target.PropertyType))
                    If value Is Nothing AndAlso target.PropertyType.IsValueType Then
                        droppedFields?.Add(pair.Key)
                        Continue For
                    End If
                    target.SetValue(result, value)
                Catch ex As Exception When TypeOf ex Is JsonException OrElse TypeOf ex Is NotSupportedException OrElse
                                           TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is FormatException OrElse
                                           TypeOf ex Is ArgumentException
                    droppedFields?.Add(pair.Key)
                End Try
            Next
            Return result
        End Function

        ' ── Zugangsdaten in der Datei ───────────────────────────────────────────
        '
        ' Die Felder, die ein Geheimnis tragen. Verschluesselt wird GENAU AN DER DATEI: der Stand im
        ' Speicher bleibt Klartext, sonst muesste jede der dutzenden Abfragen entschluesseln. Beim
        ' Lesen einmal auf, beim Schreiben einmal zu.
        '
        ' Was das ist und was nicht, steht im SecretProtectionService: eine Huerde, keine Sicherheit
        ' gegen jemanden mit Zugriff auf das Benutzerkonto.

        Private Shared ReadOnly SecretFieldNames As String() = {"ImmichApiKey", "NextcloudAppPassword", "MailSmtpPassword"}

        ''' <summary>Woerterbuecher, deren Werte je ein Geheimnis sind: das des zweiten Faktors je
        ''' Benutzer (TwoFactorService).</summary>
        Private Shared ReadOnly SecretMapFieldNames As String() = {NameOf(AppSettings.TwoFactorSecrets)}

        ''' <summary>Die Geheimnisse im JSON verschluesseln. Ueber den Knotenbaum und nicht ueber
        ''' Textersetzung: ein Wert kann Anfuehrungszeichen und Zeilenumbrueche enthalten, und eine
        ''' Ersetzung am Text traefe frueher oder spaeter das Falsche.</summary>
        Private Shared Function ProtectSecrets(json As String) As String
            Return MapSecretFields(json, AddressOf SecretProtectionService.Protect)
        End Function

        Private Shared Function UnprotectSecrets(json As String) As String
            Return MapSecretFields(json, AddressOf SecretProtectionService.Unprotect)
        End Function

        Private Shared Function MapSecretFields(json As String, convert As Func(Of String, String)) As String
            If String.IsNullOrWhiteSpace(json) Then Return json
            Try
                Dim root = TryCast(Nodes.JsonNode.Parse(json), Nodes.JsonObject)
                If root Is Nothing Then Return json
                Dim changed = False
                For Each fieldName In SecretFieldNames
                    Dim node As Nodes.JsonNode = Nothing
                    If Not root.TryGetPropertyValue(fieldName, node) Then Continue For
                    Dim oldValue = TryCast(node, Nodes.JsonValue)?.GetValue(Of String)()
                    If String.IsNullOrEmpty(oldValue) Then Continue For
                    Dim newValue = convert(oldValue)
                    If String.Equals(newValue, oldValue, StringComparison.Ordinal) Then Continue For
                    root(fieldName) = newValue
                    changed = True
                Next
                ' Woerterbuecher mit einem Geheimnis je Eintrag: jeder Wert fuer sich.
                For Each fieldName In SecretMapFieldNames
                    Dim node As Nodes.JsonNode = Nothing
                    If Not root.TryGetPropertyValue(fieldName, node) Then Continue For
                    Dim map = TryCast(node, Nodes.JsonObject)
                    If map Is Nothing Then Continue For
                    For Each key In map.Select(Function(pair) pair.Key).ToList()
                        Dim oldValue = TryCast(map(key), Nodes.JsonValue)?.GetValue(Of String)()
                        If String.IsNullOrEmpty(oldValue) Then Continue For
                        Dim newValue = convert(oldValue)
                        If String.Equals(newValue, oldValue, StringComparison.Ordinal) Then Continue For
                        map(key) = newValue
                        changed = True
                    Next
                Next
                If Not changed Then Return json
                Return root.ToJsonString(New JsonSerializerOptions With {.WriteIndented = True})
            Catch ex As Exception
                ' Eine Datei, die wir nicht als Objekt lesen koennen, wird nicht angefasst - der
                ' Leseweg darueber meldet sie ohnehin als unbrauchbar.
                DiagnosticLogService.LogException("Settings.Secrets", ex)
                Return json
            End Try
        End Function

        ''' <summary>Legt eine unlesbare Datei beiseite, unter einem freien Namen: keine Sicherung
        ''' ersetzt eine aeltere (<see cref="JsonStoreService.FreeBackupPath"/>). Nur fuer den eigenen
        ''' Benutzer lesbar, darin stehen Kennwort-Hashes. Protokolliert nicht, siehe Load. Gelingt das
        ''' Verschieben nicht, wird die Datei vor dem naechsten Schreiben als Kopie gesichert.</summary>
        Private Shared Sub BackupUnreadableSettings()
            Try
                If Not File.Exists(SettingsPath) Then Return
                Dim backup = JsonStoreService.FreeBackupPath(SettingsPath)
                File.Move(SettingsPath, backup, overwrite:=False)
                PrivateFiles.TightenFile(backup)
                ' Der Hinweis mit dem Ort der Sicherung; protokolliert nicht.
                SetAsideFileNotices.Record(SetAsideFileKind.SettingsWhole, backup)
            Catch
                If File.Exists(SettingsPath) Then RequestPreserveBeforeWrite("an unreadable file could not be moved aside")
            End Try
        End Sub

        Public Shared Sub Save(settings As AppSettings)
            SaveState(settings, countsAsChange:=True)
        End Sub

        ''' <summary>Der Rumpf von <see cref="Save"/>. <paramref name="countsAsChange"/> False: der
        ''' Stand gilt nicht als neue <see cref="Generation"/>. Nur fuer Angaben, die kein Bild
        ''' veraendern koennen und die ohne Zutun des Nutzers verzoegert dazukommen (der gemerkte
        ''' Galerieordner): sonst verwirft der Betrachter vorentwickelte Nachbarbilder ohne Grund.</summary>
        Private Shared Sub SaveState(settings As AppSettings, countsAsChange As Boolean)
            Try
                Directory.CreateDirectory(SettingsDirectory)
                settings.GalleryThumbnailSize = NormalizeThumbnailSize(settings.GalleryThumbnailSize)
                settings.GalleryViewMode = NormalizeGalleryViewMode(settings.GalleryViewMode)
                settings.MapTileUrl = MapTileService.NormalizeTemplate(settings.MapTileUrl)
                settings.ScopeMode = NormalizeScopeMode(settings.ScopeMode)
                settings.ScopePanelMode = NormalizeScopeMode(settings.ScopePanelMode)
                settings.ScopePanelToolModes = NormalizeScopePanelToolModes(settings.ScopePanelToolModes)
                settings.GallerySortMode = NormalizeGallerySortMode(settings.GallerySortMode)
                FolderSortScope.Normalize(settings)
                settings.GalleryGroupDateStep = NormalizeGalleryGroupDateStep(settings.GalleryGroupDateStep)
                settings.GalleryTimelineMode = NormalizeGalleryTimelineMode(settings.GalleryTimelineMode)
                settings.GalleryStartupFolderMode = NormalizeGalleryStartupFolderMode(settings.GalleryStartupFolderMode)
                settings.GalleryStartupCustomFolder = NormalizeFolderPath(settings.GalleryStartupCustomFolder)
                settings.LastGalleryFolder = NormalizeFolderPath(settings.LastGalleryFolder)
                settings.LastSaveAsTargetFolder = NormalizeFolderPath(settings.LastSaveAsTargetFolder)
                settings.GalleryFilterFavorite = NormalizeGalleryFilterFavorite(settings.GalleryFilterFavorite)
                settings.GalleryFilterRatings = NormalizeGalleryFilterRatings(settings.GalleryFilterRatings)
                settings.GalleryFilterFileType = NormalizeGalleryFilterFileType(settings.GalleryFilterFileType)
                settings.ThemeMode = NormalizeThemeMode(settings.ThemeMode)
                settings.AccentColor = NormalizeAccentColor(settings.AccentColor)
                settings.WindowButtonsSide = NormalizeWindowButtonsSide(settings.WindowButtonsSide)
                settings.StartupImageMode = NormalizeStartupImageMode(settings.StartupImageMode)
                settings.GalleryOpenTarget = NormalizeGalleryOpenTarget(settings.GalleryOpenTarget)
                settings.StartupNoImageMode = NormalizeStartupNoImageMode(settings.StartupNoImageMode)
                settings.LanguageMode = LocalizationService.NormalizeLanguageMode(settings.LanguageMode)
                settings.DateFormatMode = LocalizationService.NormalizeDateFormatMode(settings.DateFormatMode)
                settings.ThumbnailQuality = NormalizeThumbnailQuality(settings.ThumbnailQuality)
                settings.GalleryThumbnailMemoryCacheCapacity = NormalizeGalleryThumbnailMemoryCacheCapacity(settings.GalleryThumbnailMemoryCacheCapacity, settings.ThumbnailHighResolution)
                settings.JpgSaveQuality = NormalizeJpgSaveQuality(settings.JpgSaveQuality)
                settings.DefaultSaveFormat = NormalizeDefaultSaveFormat(settings.DefaultSaveFormat)
                settings.RawDemosaicAlgorithm = NormalizeRawDemosaicAlgorithm(settings.RawDemosaicAlgorithm)
                settings.RawXTransPasses = NormalizeRawXTransPasses(settings.RawXTransPasses)
                settings.PreferredRawDenoise = NormalizePreferredRawDenoise(settings.PreferredRawDenoise)
                NormalizeMacGraphicsSettings(settings)
                settings.PickerReadout = NormalizePickerReadout(settings.PickerReadout)
                settings.EditorToolSelectorSide = NormalizeToolSelectorSide(settings.EditorToolSelectorSide)
                settings.ViewerSlideshowIntervalSeconds = NormalizeViewerSlideshowIntervalSeconds(settings.ViewerSlideshowIntervalSeconds)
                settings.ViewerDoubleClickTarget = NormalizeViewerDoubleClickTarget(settings.ViewerDoubleClickTarget)
                settings.EditorHomeTarget = NormalizeEditorHomeTarget(settings.EditorHomeTarget)
                settings.ViewerFilmstripPosition = NormalizeFilmstripPosition(settings.ViewerFilmstripPosition)
                settings.EditorFilmstripPosition = NormalizeFilmstripPosition(settings.EditorFilmstripPosition)
                settings.FullscreenFilmstripPosition = NormalizeFilmstripPosition(settings.FullscreenFilmstripPosition)
                settings.EditorGridSize = NormalizeEditorGridSize(settings.EditorGridSize)
                settings.ViewerFitBehavior = NormalizeViewerFitBehavior(settings.ViewerFitBehavior)
                ' Einmalige Übernahme: vor der Trennung galt der Viewer-Wert für beide Ansichten.
                If String.IsNullOrWhiteSpace(settings.EditorFitBehavior) Then settings.EditorFitBehavior = settings.ViewerFitBehavior
                settings.EditorFitBehavior = NormalizeViewerFitBehavior(settings.EditorFitBehavior)
                settings.EditorFitMargin = NormalizeEditorFitMargin(settings.EditorFitMargin)
                settings.EditorStartupTool = NormalizeEditorStartupTool(settings.EditorStartupTool)
                settings.EditorToolGroupOrder = NormalizeEditorToolGroupOrder(settings.EditorToolGroupOrder)
                settings.EditorCompactGroupOrder = NormalizeEditorCompactGroupOrder(settings.EditorCompactGroupOrder)
                settings.HiddenAdjustmentGroups = NormalizeHiddenAdjustmentGroups(settings.HiddenAdjustmentGroups)
                settings.MainWindowWidth = NormalizeWindowDimension(settings.MainWindowWidth, 1536)
                settings.MainWindowHeight = NormalizeWindowDimension(settings.MainWindowHeight, 1024)
                settings.FontSizeOffset = NormalizeFontSizeOffset(settings.FontSizeOffset)
                settings.ApplicationScale = NormalizeApplicationScale(settings.ApplicationScale)
                settings.ApplicationScaleScreen = NormalizeApplicationScaleScreen(settings.ApplicationScaleScreen)
                settings.ApplicationScaleFactors = NormalizeScreenScaleFactors(settings)
                settings.SavedSearches = NormalizeSavedSearches(settings.SavedSearches)
                settings.CatalogWatchFolders = NormalizeCatalogWatchFolders(settings.CatalogWatchFolders)
                settings.CatalogIndexIntervalMinutes = NormalizeCatalogIndexIntervalMinutes(settings.CatalogIndexIntervalMinutes)
                settings.TransparencyBackgroundMode = NormalizeTransparencyBackgroundMode(settings.TransparencyBackgroundMode)
                settings.TransparencyBackgroundColor = NormalizeHexColor(settings.TransparencyBackgroundColor, "#FFFFFFFF")
                settings.LastBatchRenamePattern = NormalizeBatchRenamePattern(settings.LastBatchRenamePattern)
                settings.EditorSaveAsNamePattern = NormalizeEditorSaveAsNamePattern(settings.EditorSaveAsNamePattern)
                settings.EditorAdjustmentsPanelWidth = ViewModels.EditorViewModel.MigrateAdjustmentsPanelWidth(settings.EditorAdjustmentsPanelWidth)
                settings.LastBatchRenameStart = NormalizeBatchRenameStart(settings.LastBatchRenameStart)
                settings.LastBatchRenameStep = NormalizeBatchRenameStep(settings.LastBatchRenameStep)
                settings.LastBatchResizeWidth = NormalizeBatchResizeDimension(settings.LastBatchResizeWidth)
                settings.LastBatchResizeHeight = NormalizeBatchResizeDimension(settings.LastBatchResizeHeight)
                settings.LastBatchResizeScalePercent = NormalizeBatchResizeScalePercent(settings.LastBatchResizeScalePercent)
                settings.LastBatchResizeInterpolation = NormalizeResizeInterpolationModeName(settings.LastBatchResizeInterpolation)
                settings.LastWatermarkPresetName = NormalizePresetName(settings.LastWatermarkPresetName)
                settings.WatermarkPresets = NormalizeWatermarkPresets(settings.WatermarkPresets)
                settings.GradientPresets = NormalizeGradientPresets(settings.GradientPresets)
                settings.AdjustmentPresets = NormalizeAdjustmentPresets(settings.AdjustmentPresets)
                settings.LightroomPresets = NormalizeXmpPresets(settings.LightroomPresets)
                settings.LutPresets = NormalizeLutPresets(settings.LutPresets)
                Dim json = JsonSerializer.Serialize(settings, New JsonSerializerOptions With {.WriteIndented = True})

                ' Der neue Stand gilt ab sofort für alle Leser; auf die Platte geht er gesammelt.
                ' Der ausgewertete Stand wird dabei als EIGENE Ausfertigung gemerkt: der Aufrufer
                ' hält sein Objekt weiter in der Hand und darf daran weiterarbeiten, ohne dass der
                ' gemerkte Stand sich mitändert.
                SyncLock _cacheLock
                    _cachedJson = json
                    _cachedSettings = CloneSettings(settings)
                End SyncLock
                If countsAsChange Then Threading.Interlocked.Increment(_generation)
                ThumbnailCacheService.InvalidateSettingsCache()
                ' Und der Schalter des Diagnose-Logs mit. Er liegt dort als gemerktes Feld, weil
                ' JEDE Protokollzeile ihn abfragt - nachgezogen wurde er aber bisher nur von der
                ' Einstellungsoberflaeche. Wer die Einstellung auf einem anderen Weg aenderte,
                ' bekam deshalb keine einzige Zeile: das Log blieb stumm, obwohl es eingeschaltet
                ' war. Hier steht der neue Stand ohnehin fest, also gehoert es hierher - damit
                ' stimmt der Schalter auf jedem Weg. Nur ein Volatile.Write, kein Load, keine
                ' Sperre: aus Save heraus in den Protokolldienst zu laufen waere sonst ein Kreis.
                DiagnosticLogService.RefreshEnabled(settings.EnableDiagnosticLogging)
                ScheduleWrite(json)
            Catch ex As Exception
                DiagnosticLogService.LogException("Settings.Save", ex)
            End Try
        End Sub

        Private Shared Sub ScheduleWrite(json As String)
            SyncLock _writeLock
                _pendingJson = json
                If _flushTimer Is Nothing Then
                    _flushTimer = New Timers.Timer(WriteDebounceMs) With {.AutoReset = False}
                    AddHandler _flushTimer.Elapsed, Sub(sender As Object, e As Timers.ElapsedEventArgs) Flush()
                End If
                _flushTimer.Stop()
                _flushTimer.Start()
            End SyncLock
        End Sub

        ''' <summary>Schreibt einen ausstehenden Stand sofort auf die Platte. Wird beim Programmende gerufen
        ''' (ProcessExit) und darf jederzeit zusätzlich aufgerufen werden - ohne ausstehende Änderung tut sie
        ''' nichts.</summary>
        Public Shared Sub Flush()
            ' Erst den gemerkten Ordner in einen ausstehenden Stand überführen, dann diesen wegschreiben.
            CommitPendingLastGalleryFolder()

            Dim failed = False
            SyncLock _flushLock
                Dim json As String
                SyncLock _writeLock
                    json = _pendingJson
                    _pendingJson = Nothing
                    _flushTimer?.Stop()
                End SyncLock
                If json Is Nothing Then Return

                Dim processLock As IDisposable = Nothing
                Try
                    ' Vom Lesen der Datei bis zum Ersetzen gehoert sie diesem Prozess. Erst
                    ' zusammenfuehren, dann sichern: eine Datei, die sich dabei als unlesbar
                    ' erweist, meldet sich zur Sicherung an.
                    processLock = JsonStoreService.LockAcrossProcesses(SettingsPath, "Settings")
                    Dim epoch As Integer
                    Dim fileJson = MergeWithDisk(json, epoch)
                    ' Nicht direkt in settings.json schreiben: ein Absturz mitten im Schreiben hinterließe eine
                    ' abgeschnittene Datei. Load würde die beim nächsten Start als unlesbar verwerfen - samt
                    ' Wasserzeichen-Presets, gespeicherten Suchen und Theme. Der gemeinsame Weg schreibt
                    ' vollständig in eine Nachbardatei je Vorgang und ersetzt dann; eine feste
                    ' "settings.json.tmp" teilten sich zwei Instanzen, die gleichzeitig speichern.
                    ' Erst hier werden die Zugangsdaten verschluesselt: im Speicher stehen sie im
                    ' Klartext (sonst muesste jede Abfrage entschluesseln), in der DATEI nicht.
                    ' Nur fuer den eigenen Benutzer lesbar (0600 unter Linux und macOS), schon die
                    ' Nachbardatei vor dem ersten Byte: darin stehen Kennwort-Hashes und Geheimnisse.
                    ' TRAEGT DER STAND IM SPEICHER NICHT ALLES, was in der Datei steht (sie liess sich
                    ' nicht lesen, oder einzelne Felder waren unlesbar), wird sie vorher als Kopie
                    ' gesichert. Gelingt die Kopie nicht, wird nicht geschrieben: der Stand bleibt
                    ' vorgemerkt, und die Datei bleibt, wie sie ist.
                    Dim preserveReason = Threading.Interlocked.Exchange(_preserveBeforeWriteReason, Nothing)
                    If preserveReason IsNot Nothing Then
                        Try
                            DiagnosticLogService.LogAlways("Settings.Backup", "before writing: " & preserveReason)
                            ' Dieselbe Datei nur einmal: hat dieser Lauf sie selbst geschrieben,
                            ' traegt eine weitere Kopie nichts Neues.
                            Dim stamp = SettingsFileStamp()
                            If stamp Is Nothing OrElse stamp <> _lastWrittenStamp Then
                                Dim backup = JsonStoreService.PreserveCopy(SettingsPath, "Settings", privateFile:=True)
                                ' Sichtbar beim naechsten Blick ins Fenster, auch wenn das hier
                                ' erst beim Beenden geschieht (SetAsideFileNotices).
                                SetAsideFileNotices.Record(
                                    If(preserveReason.StartsWith(UnreadableFieldsReason, StringComparison.Ordinal),
                                       SetAsideFileKind.SettingsPartial, SetAsideFileKind.SettingsWhole),
                                    backup)
                            End If
                        Catch
                            RequestPreserveBeforeWrite(preserveReason)
                            Throw
                        End Try
                    End If
                    JsonStoreService.WriteAtomicOrThrow(SettingsPath, ProtectSecrets(fileJson), privateFile:=True)
                    _lastWrittenStamp = SettingsFileStamp()
                    SyncLock _cacheLock
                        If epoch = _baseEpoch Then
                            _baseFileJson = json
                            _baseJson = json
                            _baseSettings = Nothing
                        End If
                    End SyncLock
                Catch ex As Exception
                    ' Volle Platte, fehlende Rechte: früher fiel das lautlos unter den Tisch und der Nutzer
                    ' glaubte, seine Einstellung sei gespeichert. Und der Stand war weg: er war schon
                    ' entnommen. Jetzt bleibt er vorgemerkt, es sei denn, inzwischen kam ein neuerer.
                    DiagnosticLogService.LogException("Settings.Flush", ex)
                    SyncLock _writeLock
                        If _pendingJson Is Nothing Then _pendingJson = json
                    End SyncLock
                    failed = True
                Finally
                    processLock?.Dispose()
                End Try
            End SyncLock
            If failed Then RaiseEvent WriteFailed(Nothing, EventArgs.Empty)
            ' Nachbardateien eines abgestuerzten Laufs, einmal je Prozess. Hier und nicht in Load:
            ' das Aufraeumen protokolliert, und das Protokoll laedt die Einstellungen.
            JsonStoreService.RemoveStaleTemps(SettingsPath, "Settings")
        End Sub

        ''' <summary>Der Text fuer die Datei: ihr jetziger Stand mit den eigenen Aenderungen darin, siehe
        ''' "Zwei Prozesse, eine Datei". Fehlt die Datei, der eigene Stand ganz. Ebenso, wenn sie sich
        ''' nicht lesen laesst; dann wird sie vorher gesichert, und ohne Sicherung schreibt
        ''' <see cref="Flush"/> nicht.</summary>
        Private Shared Function MergeWithDisk(ownJson As String, ByRef epoch As Integer) As String
            Dim baseFileJson As String, baseJson As String
            Dim baseSettings As AppSettings
            SyncLock _cacheLock
                epoch = _baseEpoch
                baseFileJson = _baseFileJson
                baseJson = _baseJson
                baseSettings = _baseSettings
            End SyncLock

            Dim diskText As String = Nothing
            Dim readError As Exception = Nothing
            For attempt = 1 To ReadAttempts
                Try
                    If Not File.Exists(SettingsPath) Then Return ownJson
                    diskText = File.ReadAllText(SettingsPath)
                    Exit For
                Catch ex As Exception
                    readError = ex
                    If attempt < ReadAttempts Then Threading.Thread.Sleep(ReadRetryDelayMs)
                End Try
            Next
            If diskText Is Nothing Then
                RequestPreserveBeforeWrite("the file could not be read: " & readError.Message)
                Return ownJson
            End If

            Try
                If baseJson Is Nothing Then baseJson = JsonSerializer.Serialize(If(baseSettings, New AppSettings()))
                Return MergeSettingsJson(ownJson, baseJson, baseFileJson, diskText, UnprotectSecrets(diskText))
            Catch ex As Exception When TypeOf ex Is JsonException OrElse TypeOf ex Is ArgumentException OrElse
                                       TypeOf ex Is InvalidOperationException
                ' Kein JSON-Objekt, oder ein Name steht doppelt darin.
                RequestPreserveBeforeWrite("the file could not be merged: " & ex.Message)
                Return ownJson
            End Try
        End Function

        ''' <summary>Fuehrt Feld fuer Feld zusammen. Der eigene Wert gilt, wenn dieser Prozess ihn
        ''' geaendert hat (<paramref name="ownJson"/> gegen <paramref name="baseJson"/>), wenn die Datei
        ''' das Feld nicht kennt oder wenn sie noch traegt, was beim Laden darin stand
        ''' (<paramref name="baseFileJson"/>). Sonst gilt die Datei, auch fuer Felder, die nur sie
        ''' kennt.
        '''
        ''' <paramref name="diskJson"/> ist der Text der Datei, <paramref name="diskPlainJson"/> derselbe
        ''' mit entschluesselten Zugangsdaten: verglichen wird im Klartext, uebernommen der Wert der
        ''' Datei, wie er dort steht. Ein Geheimnis, das sich hier nicht entschluesseln laesst, bleibt
        ''' so erhalten.</summary>
        Friend Shared Function MergeSettingsJson(ownJson As String, baseJson As String, baseFileJson As String,
                                                 diskJson As String, diskPlainJson As String) As String
            Dim own = ParseSettingsObject(ownJson)
            Dim base = ParseSettingsObject(baseJson)
            Dim baseFile = If(String.IsNullOrWhiteSpace(baseFileJson), New Nodes.JsonObject(), ParseSettingsObject(baseFileJson))
            Dim disk = ParseSettingsObject(diskJson)
            Dim diskPlain = ParseSettingsObject(diskPlainJson)

            Dim result As New Nodes.JsonObject()
            For Each pair In own
                Dim baseValue As Nodes.JsonNode = Nothing, diskValue As Nodes.JsonNode = Nothing, loadedValue As Nodes.JsonNode = Nothing
                Dim changedHere = Not base.TryGetPropertyValue(pair.Key, baseValue) OrElse Not Nodes.JsonNode.DeepEquals(pair.Value, baseValue)
                Dim onDisk = diskPlain.TryGetPropertyValue(pair.Key, diskValue)
                Dim takeOwn = changedHere OrElse Not onDisk OrElse
                              (baseFile.TryGetPropertyValue(pair.Key, loadedValue) AndAlso Nodes.JsonNode.DeepEquals(diskValue, loadedValue) AndAlso
                               Not Nodes.JsonNode.DeepEquals(diskValue, pair.Value))
                result(pair.Key) = If(takeOwn, pair.Value, disk(pair.Key))?.DeepClone()
            Next
            For Each pair In disk
                ' Was der eigene Stand kannte und jetzt nicht mehr hat, ist hier bewusst entfernt.
                If own.ContainsKey(pair.Key) OrElse base.ContainsKey(pair.Key) Then Continue For
                result(pair.Key) = pair.Value?.DeepClone()
            Next
            Return result.ToJsonString(New JsonSerializerOptions With {.WriteIndented = True})
        End Function

        Private Shared Function ParseSettingsObject(json As String) As Nodes.JsonObject
            Dim root = TryCast(Nodes.JsonNode.Parse(json), Nodes.JsonObject)
            If root Is Nothing Then Throw New JsonException("the settings file is not a JSON object")
            Return root
        End Function

        ''' <summary>Der EINZIGE Weg, Einstellungen zu ändern: ändert genau ein paar Felder und
        ''' speichert. Ersetzt das fünfzehnmal kopierte Load-ändern-Save-Muster.
        '''
        ''' <para>Gearbeitet wird auf einer eigenen Ausfertigung, nicht am gemerkten Stand: sonst
        ''' gälte eine halb durchgeführte Änderung schon für alle, und ein Fehler mittendrin ließe
        ''' den Stand verbogen zurück. Erst wenn <see cref="Save"/> durch ist, gilt der neue
        ''' Stand.</para>
        '''
        ''' <para>UND ES IST EIN VORGANG, kein Dreischritt: siehe <c>_updateLock</c>. Ohne die
        ''' Klammer verlieren sich gleichzeitige Aenderungen gegenseitig.</para></summary>
        Public Shared Sub Update(mutate As Action(Of AppSettings))
            If mutate Is Nothing Then Return
            SyncLock _updateLock
                Dim settings = CloneSettings(Load())
                mutate(settings)
                Save(settings)
            End SyncLock
        End Sub

        ''' <summary>Eine eigene Ausfertigung des jetzigen Stands, etwa als Grundlage fuer
        ''' <see cref="UpdateChanged"/>.</summary>
        Public Shared Function Snapshot() As AppSettings
            Return CloneSettings(Load())
        End Function

        ''' <summary>Schreibt NUR, was sich gegenueber <paramref name="baseline"/> geaendert hat.
        '''
        ''' <para>Fuer Stellen, die mehrere Felder auf einmal aus einem eigenen, laenger gehaltenen
        ''' Stand schreiben, allen voran die Einstellungen (SettingsViewModel): sie lesen ihre Werte
        ''' beim Start und schrieben bei jeder Aenderung die ganze Gruppe zurueck. Was inzwischen
        ''' woanders umgestellt worden war (eine Leiste im Editor, eine Breite, ein Schalter in der
        ''' Galerie), wurde dabei still mit dem alten Wert ueberschrieben. Hier wendet
        ''' <paramref name="mutate"/> seine Zuweisungen auf eine Kopie der Grundlage an; geschrieben
        ''' werden nur die Eigenschaften, die danach anders sind, und die Grundlage zieht genau diese
        ''' nach. Verglichen wird ueber die JSON-Form, Listen und Unterobjekte also nach Inhalt.</para></summary>
        ''' <returns>Die Namen der geschriebenen Eigenschaften.</returns>
        Public Shared Function UpdateChanged(baseline As AppSettings, mutate As Action(Of AppSettings)) As IReadOnlyList(Of String)
            If baseline Is Nothing OrElse mutate Is Nothing Then Return Array.Empty(Of String)()
            Dim changed As New List(Of Reflection.PropertyInfo)()
            Dim scratch As AppSettings
            SyncLock baseline
                scratch = CloneSettings(baseline)
                mutate(scratch)
                For Each p In SettableProperties().Values
                    If Not SameJson(p.GetValue(scratch), p.GetValue(baseline), p.PropertyType) Then changed.Add(p)
                Next
                If changed.Count = 0 Then Return Array.Empty(Of String)()
                For Each p In changed
                    p.SetValue(baseline, CopyValue(p.GetValue(scratch), p.PropertyType))
                Next
            End SyncLock
            Update(Sub(s)
                       For Each p In changed
                           p.SetValue(s, CopyValue(p.GetValue(scratch), p.PropertyType))
                       Next
                   End Sub)
            Return changed.Select(Function(p) p.Name).ToList()
        End Function

        Private Shared Function SameJson(a As Object, b As Object, type As Type) As Boolean
            If a Is Nothing OrElse b Is Nothing Then Return a Is Nothing AndAlso b Is Nothing
            If type.IsPrimitive OrElse type Is GetType(String) OrElse type Is GetType(Decimal) Then Return a.Equals(b)
            Return String.Equals(JsonSerializer.Serialize(a, type), JsonSerializer.Serialize(b, type), StringComparison.Ordinal)
        End Function

        ''' <summary>Eine eigene Ausfertigung eines Werts: unveraenderliche weitergereicht, alles
        ''' andere ueber die JSON-Form, damit sich Grundlage und gespeicherter Stand nichts teilen.</summary>
        Private Shared Function CopyValue(value As Object, type As Type) As Object
            If value Is Nothing Then Return Nothing
            If type.IsValueType OrElse type Is GetType(String) Then Return value
            Return JsonSerializer.Deserialize(JsonSerializer.Serialize(value, type), type)
        End Function

        ''' <summary>Kleinste Kachelbreite der Galerie. Darunter stossen auf der Kachel die drei
        ''' Knoepfe links (8 + 3 x 30 + 2 x 5 = 108) und Serien-Abzeichen samt Auswahlkreis rechts
        ''' (34 + 36 = 70) aneinander. Der Regler liest denselben Wert.</summary>
        Public Const MinThumbnailSize As Double = 180
        Public Const MaxThumbnailSize As Double = 640

        Public Shared Function NormalizeThumbnailSize(value As Double) As Double
            If Double.IsNaN(value) OrElse Double.IsInfinity(value) Then Return 260
            Return Math.Max(MinThumbnailSize, Math.Min(MaxThumbnailSize, value))
        End Function

        Public Shared Function NormalizeThumbnailQuality(value As Integer) As Integer
            Return Math.Max(45, Math.Min(95, value))
        End Function

        ''' <summary>Die Stufen der Hoechstgroesse des Kachelspeichers in Gigabyte; 0 ist
        ''' unbegrenzt.</summary>
        Public Shared ReadOnly ThumbnailCacheLimitChoices As Integer() = {0, 1, 2, 5, 10, 20, 50, 100, 200, 500}

        ''' <summary>0 oder weniger heisst unbegrenzt; sonst hoechstens 100000 GB.</summary>
        Public Shared Function NormalizeThumbnailCacheLimitGigabytes(value As Integer) As Integer
            If value <= 0 Then Return 0
            Return Math.Min(100000, value)
        End Function

        ''' <summary>Obergrenze 10.000 statt frueher 5.000: ein Ordner mit 7.500
        ''' Bildern passte nicht mehr hinein, und beim Zurueckrollen wurde deshalb neu geladen, was
        ''' eben noch da war. Der Preis ist Arbeitsspeicher - eine Kachel belegt je nach eingestellter
        ''' Groesse einige hundert Kilobyte, zehntausend davon also durchaus ein bis zwei Gigabyte.
        ''' Deshalb bleibt es eine WAHL und wird keine neue Vorgabe.
        '''
        ''' Untergrenze 1000 statt frueher 50: bei 500 meldeten Nutzer in grossen Ordnern Kacheln, die
        ''' dunkel blieben, und mit einem groesseren Speicher verschwand das. Ein kleinerer Wert spart
        ''' Arbeitsspeicher, den das Vorladen des ganzen Ordners ohnehin wieder umwaelzt. Ein
        ''' gemerkter kleinerer Wert wird beim Laden angehoben.
        '''
        ''' OBERGRENZE 5000 BEI HOCHAUFLOESENDEN VORSCHAUBILDERN statt 10 000: die sind 960 statt 480
        ''' Punkte breit, bei 3:2 rund 2,5 MB je Bild statt 0,6 MB. Zehntausend davon belegten bis zu
        ''' 25 GB, und ein Nutzer stand nach einer langen Sitzung damit tatsaechlich dort
        ''' (Nutzerbefund aus dem Forum). Mit 5000 bleiben es bis zu 12,5 GB.</summary>
        Public Shared Function NormalizeGalleryThumbnailMemoryCacheCapacity(value As Integer, highResolution As Boolean) As Integer
            Return Math.Max(1000, Math.Min(GalleryThumbnailMemoryCacheMaximum(highResolution), value))
        End Function

        ''' <summary>Obergrenze des Vorschau-Speichers, abhaengig von der Breite der Vorschaubilder.</summary>
        Public Shared Function GalleryThumbnailMemoryCacheMaximum(highResolution As Boolean) As Integer
            Return If(highResolution, 5000, 10000)
        End Function

        ''' <summary>Die Vorgabe der Modellfaeden: die Haelfte der logischen Kerne, mindestens einer.</summary>
        Public Shared Function DefaultModelThreadCount() As Integer
            Return Math.Max(1, Environment.ProcessorCount \ 2)
        End Function

        ''' <summary>0 bleibt 0 (Vorgabe). Eine gemerkte Zahl wird auf die Kerne DIESES Rechners
        ''' begrenzt: die Einstellungen koennen von einem groesseren Rechner stammen.</summary>
        Public Shared Function NormalizeModelThreadCount(value As Integer) As Integer
            If value <= 0 Then Return 0
            Return Math.Min(value, Math.Max(1, Environment.ProcessorCount))
        End Function

        ''' <summary>Die Zahl, mit der wirklich gerechnet wird.</summary>
        Public Shared Function EffectiveModelThreadCount(value As Integer) As Integer
            Dim normalized = NormalizeModelThreadCount(value)
            Return If(normalized = 0, DefaultModelThreadCount(), normalized)
        End Function

        Public Shared Function NormalizeJpgSaveQuality(value As Integer) As Integer
            Return Math.Max(1, Math.Min(100, value))
        End Function

        Public Shared Function NormalizeBatchRenamePattern(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return "{name}_###"
            Return value.Trim()
        End Function

        Public Shared Function NormalizeEditorSaveAsNamePattern(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return "{name}_fx"
            Return value.Trim()
        End Function

        Public Shared Function NormalizeBatchRenameStart(value As Integer) As Integer
            Return Math.Max(0, Math.Min(999999, value))
        End Function

        Public Shared Function NormalizeBatchRenameStep(value As Integer) As Integer
            Return Math.Max(1, Math.Min(999999, value))
        End Function

        Public Shared Function NormalizeBatchResizeDimension(value As Integer) As Integer
            Return Math.Max(0, Math.Min(100000, value))
        End Function

        Public Shared Function NormalizeBatchResizeScalePercent(value As Integer) As Integer
            Return Math.Max(0, Math.Min(1000, value))
        End Function

        Public Shared Function NormalizeResizeInterpolationModeName(value As String) As String
            Select Case If(value, "").Trim()
                Case "Nearest", "Bicubic"
                    Return value.Trim()
                Case Else
                    Return "Bilinear"
            End Select
        End Function

        Public Shared Function NormalizePresetName(value As String) As String
            Return If(value, "").Trim()
        End Function

        Public Shared Function NormalizeViewerSlideshowIntervalSeconds(value As Integer) As Integer
            Return Math.Max(1, Math.Min(30, value))
        End Function

        Public Shared Function NormalizeEditorGridSize(value As Integer) As Integer
            Return Math.Max(2, Math.Min(1000, value))
        End Function

        ''' <summary>Der Rand beim Einpassen im Editor. Obergrenze 200: darüber hinaus bliebe auf
        ''' einem kleinen Fenster nichts mehr übrig, und der Regler in den Einstellungen soll den
        ''' brauchbaren Bereich abdecken statt ihn nur zu enthalten.</summary>
        Public Shared Function NormalizeEditorFitMargin(value As Integer) As Integer
            Return Math.Max(0, Math.Min(200, value))
        End Function

        Public Shared Function NormalizeFilmstripPosition(value As String) As String
            Select Case If(value, "").Trim()
                Case "Top" : Return "Top"
                Case "Left" : Return "Left"
                Case "Right" : Return "Right"
                Case Else : Return "Bottom"
            End Select
        End Function

        Public Shared Function NormalizeViewerFitBehavior(value As String) As String
            Select Case If(value, "").Trim()
                Case "OnlyWhenLarger"
                    Return "OnlyWhenLarger"
                Case Else
                    Return "Always"
            End Select
        End Function

        ''' <summary>Normalisiert das Ziel des Bild-Doppelklicks im Viewer. Unbekannte und alte
        ''' Einstellungen bleiben absichtlich beim bisherigen Verhalten, also im Editor.</summary>
        Public Shared Function NormalizeViewerDoubleClickTarget(value As String) As String
            If String.Equals(If(value, "").Trim(), "Gallery", StringComparison.OrdinalIgnoreCase) Then Return "Gallery"
            If String.Equals(If(value, "").Trim(), "Zoom", StringComparison.OrdinalIgnoreCase) Then Return "Zoom"
            Return "Editor"
        End Function

        ''' <summary>Normalisiert das Ziel des Haus-Knopfs im Editor; Unbekanntes bleibt beim
        ''' bisherigen Verhalten, also "Back".</summary>
        Public Shared Function NormalizeEditorHomeTarget(value As String) As String
            If String.Equals(If(value, "").Trim(), "Gallery", StringComparison.OrdinalIgnoreCase) Then Return "Gallery"
            Return "Back"
        End Function

        Public Shared Function NormalizeDefaultSaveFormat(value As String) As String
            Select Case If(value, "").Trim().ToUpperInvariant()
                Case "PNG" : Return "PNG"
                Case "WEBP" : Return "WEBP"
                ' Bleibt gespeichert, auch wenn libjxl gerade fehlt: die Dialoge fallen dann selbst
                ' auf JPG (MainWindowViewModel.DefaultSaveFormat), und nach der Installation gilt
                ' die Wahl wieder.
                Case "JXL" : Return "JXL"
                Case "TIFF", "TIF" : Return "TIFF"
                Case "PDF" : Return "PDF"
                Case "FPX" : Return "FPX"
                Case Else : Return "JPG"
            End Select
        End Function

        Public Shared Function NormalizeEditorStartupTool(value As String) As String
            Select Case If(value, "").Trim()
                Case "Adjust"
                    Return "Adjust"
                Case Else
                    Return "Selection"
            End Select
        End Function

        ''' <summary>Unbekanntes wird zu „nachfragen": die Frage kostet einen Klick, eine falsch
        ''' geratene Übernahme dagegen die Arbeit an den Texten.</summary>
        Public Shared Function NormalizePsdTextImport(value As String) As String
            Select Case If(value, "").Trim()
                Case "Text" : Return "Text"
                Case "Image" : Return "Image"
                Case Else : Return "Ask"
            End Select
        End Function

        ''' <summary>Die drei Werkzeuggruppen der Editor-Leiste, in der Reihenfolge, die als Vorgabe
        ''' gilt.</summary>
        Public Shared ReadOnly Property EditorToolGroupNames As String()
            Get
                Return {"Adjust", "Transform", "Tools"}
            End Get
        End Property

        ''' <summary>Die Anpassungsgruppen, die sich ausblenden lassen, mit ihrer Beschriftung.
        '''
        ''' EINE Liste fuer alles: den Einstellungsdialog, die Normierung und den Waechter. Die
        ''' Schluessel sind dieselben, unter denen der Editor sich auch den Auf- und Zuklapp-Zustand
        ''' merkt - ein zweiter Satz Namen daneben waere die erste Gelegenheit, dass beide
        ''' auseinanderlaufen.
        '''
        ''' NICHT dabei sind Gruppen, die IHR Werkzeug ausmachen: Zuschneiden, Maske, Auswahl,
        ''' Objekte, Zeichnen, Drehen und Bildgroesse. Sie auszublenden liesse ein leeres Werkzeug
        ''' zurueck, und das ist kein Aufraeumen mehr, sondern ein kaputter Zustand.</summary>
        Public Shared ReadOnly Property HideableAdjustmentGroups As (Key As String, Bezeichnung As String)()
            Get
                Return {
                    ("adjust-presets", "Anpassungen"),
                    ("light", "Licht"),
                    ("color", "Farbe"),
                    ("curve", "Tonwertkurve"),
                    ("hsl", "Farbmischer"),
                    ("color-grading", "Farbgradierung"),
                    ("channel-mixer", "Kanalmixer"),
                    ("gradient-map", "Verlaufsumsetzung"),
                    ("calibration", "Kalibrierung"),
                    ("objektivkorrektur", "Objektivkorrektur"),
                    ("film-negative", "Filmnegativ"),
                    ("details", "Details"),
                    ("rauschen", "Rauschreduzierung"),
                    ("sharpen", "Schärfen"),
                    ("vignette", "Vignette"),
                    ("frame", "Rahmen"),
                    ("grain", "Körnung"),
                    ("posterize", "Tontrennung"),
                    ("threshold", "Schwellenwert"),
                    ("bokeh", "Tiefen-Unschärfe"),
                    ("fog", "Nebel nach Tiefe"),
                    ("tiltshift", "Tilt-Shift"),
                    ("extensions", "Erweiterungen"),
                    ("saved-adjustments", "Gespeicherte Anpassungen"),
                    ("variants", "Varianten"),
                    ("filter", "Filter"),
                    ("lut", "LUT (.cube)"),
                    ("xmp-preset", "XMP-Preset"),
                    ("perspektive", "Perspektive"),
                    ("gitterverzerrung", "Gitterverzerrung"),
                    ("verformen", "Verformen"),
                    ("resize-canvas", "Leinwand"),
                    ("hintergrund", "Hintergrund")}
            End Get
        End Property

        ''' <summary>Welche Anpassungsgruppen zu welchem Werkzeug gehoeren - aber nur fuer die
        ''' Werkzeuge, die AUSSCHLIESSLICH aus ausblendbaren Gruppen bestehen.
        '''
        ''' Blendet man dort alle Gruppen aus, bliebe ein Werkzeug uebrig, das man anklicken kann und
        ''' das dann ein leeres Panel zeigt. Dann verschwindet es besser mit. Drehen und Bildgroesse
        ''' stehen bewusst NICHT hier: sie tragen je eine Gruppe, die sich nicht ausblenden laesst,
        ''' und koennen deshalb nie leer werden.</summary>
        Public Shared ReadOnly Property ToolGroups As (Werkzeug As String, Gruppen As String())()
            Get
                Return {
                    ("Adjust", New String() {"adjust-presets", "light", "curve", "objektivkorrektur", "film-negative"}),
                    ("Color", New String() {"color", "hsl", "color-grading", "channel-mixer",
                                            "gradient-map", "calibration"}),
                    ("Details", New String() {"details", "rauschen", "sharpen", "vignette"}),
                    ("Effects", New String() {"frame", "grain", "posterize", "threshold", "bokeh", "fog", "tiltshift"}),
                    ("Filters", New String() {"saved-adjustments", "variants", "filter", "lut", "xmp-preset"})}
            End Get
        End Property

        ''' <summary>Nur bekannte Schluessel, jeder hoechstens einmal. Ein Schluessel, den es nicht
        ''' mehr gibt, verschwindet still - sonst bliebe eine Gruppe fuer immer versteckt, weil sie
        ''' einmal anders geheissen hat.</summary>
        Public Shared Function NormalizeHiddenAdjustmentGroups(value As String) As String
            Dim result As New List(Of String)()
            For Each part In If(value, "").Split(","c)
                Dim name = part.Trim()
                If name.Length = 0 Then Continue For
                Dim treffer = HideableAdjustmentGroups.FirstOrDefault(
                    Function(e) String.Equals(e.Key, name, StringComparison.OrdinalIgnoreCase))
                If treffer.Key IsNot Nothing AndAlso Not result.Contains(treffer.Key) Then
                    result.Add(treffer.Key)
                End If
            Next
            Return String.Join(",", result)
        End Function

        ''' <summary>Die Bloecke des Kompaktwerkzeugs, die sich sortieren lassen, in der Reihenfolge
        ''' des Panels. Ein Block ist ein direktes Kind von AdjustmentsStackPanel in EditorView.axaml
        ''' und traegt eine oder mehrere Gruppen; stehen zwei Gruppen in EINEM Panel, wandern sie
        ''' zusammen. Zur Zeit hat jede Gruppe ihr eigenes Panel. Seine Kennung ist der erste
        ''' Schluessel. Muss zum XAML passen; ein Waechter im Pruefstand vergleicht beides.</summary>
        Public Shared ReadOnly Property CompactGroupBlocks As String()()
            Get
                Return New String()() {
                    New String() {"adjust-presets"}, New String() {"light"}, New String() {"curve"},
                    New String() {"objektivkorrektur"}, New String() {"film-negative"},
                    New String() {"color"}, New String() {"hsl"}, New String() {"color-grading"}, New String() {"channel-mixer"}, New String() {"gradient-map"},
                    New String() {"calibration"},
                    New String() {"details"}, New String() {"rauschen"}, New String() {"sharpen"}, New String() {"vignette"},
                    New String() {"frame"}, New String() {"grain"}, New String() {"posterize"}, New String() {"threshold"}, New String() {"bokeh"}, New String() {"fog"}, New String() {"tiltshift"},
                    New String() {"saved-adjustments"}, New String() {"variants"},
                    New String() {"filter"}, New String() {"xmp-preset"}, New String() {"lut"},
                    New String() {"extensions"}}
            End Get
        End Property

        ''' <summary>Wie <see cref="NormalizeEditorToolGroupOrder"/>, fuer die Bloecke des
        ''' Kompaktwerkzeugs: immer eine vollstaendige Liste aller Kennungen, Unbekanntes und Doppeltes
        ''' fliegt raus, Fehlendes kommt in der Reihenfolge des Panels hinten dran. Ein Block, der
        ''' spaeter dazukommt, erscheint so am Ende, statt zu fehlen.</summary>
        Public Shared Function NormalizeEditorCompactGroupOrder(value As String) As String
            Dim ids = CompactGroupBlocks.Select(Function(b) b(0)).ToList()
            Dim result As New List(Of String)()
            For Each part In If(value, "").Split(","c)
                Dim id = part.Trim()
                If ids.Contains(id) AndAlso Not result.Contains(id) Then result.Add(id)
            Next
            For Each id In ids
                If Not result.Contains(id) Then result.Add(id)
            Next
            Return String.Join(",", result)
        End Function

        ''' <summary>Sorgt dafür, dass die gespeicherte Reihenfolge IMMER eine vollständige
        ''' Permutation der drei Gruppen ist: Unbekanntes und Doppeltes fliegt raus, Fehlendes wird
        ''' in der Vorgabereihenfolge angehängt. Eine unvollständige Liste hätte eine ganze Gruppe
        ''' aus der Leiste verschwinden lassen - und mit ihr die Werkzeuge darin.</summary>
        Public Shared Function NormalizeEditorToolGroupOrder(value As String) As String
            Dim result As New List(Of String)()
            For Each part In If(value, "").Split(","c)
                Dim name = part.Trim()
                Dim treffer = EditorToolGroupNames.FirstOrDefault(
                    Function(e) String.Equals(e, name, StringComparison.OrdinalIgnoreCase))
                If treffer IsNot Nothing AndAlso Not result.Contains(treffer) Then result.Add(treffer)
            Next
            For Each name In EditorToolGroupNames
                If Not result.Contains(name) Then result.Add(name)
            Next
            Return String.Join(",", result)
        End Function

        ' Untergrenze -1: die kleinste Schrift der Oberfläche ist 9px (FP.Font.Label), bei -2 wäre sie
        ' 7px und damit unlesbar. Nach oben ist reichlich Luft, die Layouts sind flexibel.
        Public Shared Function NormalizeFontSizeOffset(value As Integer) As Integer
            Return Math.Max(-1, Math.Min(6, value))
        End Function

        Public Shared Function NormalizeApplicationScale(value As Double) As Double
            If Double.IsNaN(value) OrElse Double.IsInfinity(value) Then Return 1.0
            Return Math.Max(1.0, Math.Min(2.5, Math.Round(value, 2)))
        End Function

        Public Shared Function NormalizeApplicationScaleScreen(value As String) As String
            value = If(value, "").Trim()
            If String.IsNullOrWhiteSpace(value) Then Return "HDMI-A-1"
            Return value.Replace(";"c, "_"c).Replace("="c, "_"c)
        End Function

        ''' <summary>Raeumt die Faktorenliste auf und uebernimmt dabei EINMALIG die alte Einstellung.
        '''
        ''' Die Uebernahme greift nur, wenn noch keine Liste da ist und der alte Faktor ueber 1,0
        ''' stand: sonst haette jemand, der frueher 125 Prozent auf einem Bildschirm eingestellt
        ''' hatte, beim ersten Start nach der Aenderung wieder die Werksgroesse - ohne zu wissen,
        ''' warum. Doppelte Namen fallen weg, der erste gewinnt.</summary>
        Public Shared Function NormalizeScreenScaleFactors(settings As AppSettings) As List(Of ScreenScaleSetting)
            Dim list = If(settings.ApplicationScaleFactors, New List(Of ScreenScaleSetting)())
            Dim cleaned = list.
                Where(Function(f) f IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(f.ScreenName)).
                GroupBy(Function(f) NormalizeApplicationScaleScreen(f.ScreenName), StringComparer.Ordinal).
                Select(Function(g) New ScreenScaleSetting With {
                    .ScreenName = g.Key,
                    .Scale = NormalizeApplicationScale(g.First().Scale)}).
                ToList()

            If cleaned.Count = 0 Then
                Dim old = NormalizeApplicationScale(settings.ApplicationScale)
                If old > 1.0001 Then
                    cleaned.Add(New ScreenScaleSetting With {
                        .ScreenName = NormalizeApplicationScaleScreen(settings.ApplicationScaleScreen),
                        .Scale = old})
                End If
            End If
            Return cleaned
        End Function

        ''' <summary>Bringt die Faktoren in die Form, die Avalonias X11-Weg erwartet:
        ''' <c>Name=Faktor</c>, mehrere durch Semikolon getrennt. Bildschirme auf 1,0 bleiben weg -
        ''' sie sind der Normalfall, und ein leerer Eintrag waere nur Ballast.</summary>
        Public Shared Function BuildScreenScaleFactors(factors As IEnumerable(Of ScreenScaleSetting)) As String
            If factors Is Nothing Then Return ""
            Dim parts = factors.
                Where(Function(f) f IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(f.ScreenName)).
                Select(Function(f) New With {
                    .Name = NormalizeApplicationScaleScreen(f.ScreenName),
                    .Scale = NormalizeApplicationScale(f.Scale)}).
                Where(Function(f) f.Scale > 1.0001).
                GroupBy(Function(f) f.Name, StringComparer.Ordinal).
                Select(Function(g) $"{g.Key}={g.First().Scale.ToString("0.##", CultureInfo.InvariantCulture)}").
                ToList()
            Return String.Join(";", parts)
        End Function

        Public Shared Sub ApplyApplicationScaleEnvironment()
            ' AVALONIA_SCREEN_SCALE_FACTORS wirkt nur auf Avalonias X11-Backend. Unter Windows und
            ' macOS skaliert Avalonia nativ pro Monitor, die Einstellung wäre dort wirkungslos.
            If Not OperatingSystem.IsLinux() Then Return

            Dim settings = Load()
            Dim value = BuildScreenScaleFactors(settings.ApplicationScaleFactors)
            ' Kein Eintrag ueber 1,0: die Variable ganz weglassen statt leer setzen. Eine leere
            ' Variable ist fuer Avalonia nicht dasselbe wie keine - sie wuerde die eigene Erkennung
            ' verdraengen und ueberall den Faktor 1 erzwingen.
            Environment.SetEnvironmentVariable("AVALONIA_SCREEN_SCALE_FACTORS",
                                               If(value.Length > 0, value, Nothing))
        End Sub

        ''' <summary>Zeitleiste am rechten Rand: nur noch AN oder AUS.
        '''
        ''' Die frueheren Werte "Immich" und "Folders" trennten nach HERKUNFT der Bilder. Das war
        ''' schon mit einer Serverquelle eine Feinheit ohne Nutzen und mit zweien vollends schief -
        ''' die Zeitleiste zeigt Zeit, nicht Herkunft. Beide wandern deshalb auf "An"; wer sie nicht
        ''' will, hat weiterhin "Off". Die Umsetzung passiert beim Laden UND beim Speichern, alte
        ''' Konfigurationen ziehen also von selbst nach.</summary>
        Public Shared Function NormalizeGalleryTimelineMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Off"
                    Return "Off"
                Case Else
                    Return "All"
            End Select
        End Function

        ''' <summary>Der Kachelabstand in einem Bereich, in dem er noch etwas taugt: VIER Bildpunkte
        ''' sind das Engste (Kante an Kante liessen sich zwei Bilder nicht mehr auseinanderhalten),
        ''' mehr als vierundzwanzig laesst die Ansicht auseinanderfallen. Eine Zahl ausserhalb wird
        ''' auf die naechste Grenze gezogen, statt die Rollrechnung zu verbiegen.</summary>
        Public Const GalleryTileGapMinimum As Integer = 4
        Public Const GalleryTileGapMaximum As Integer = 24

        Public Shared Function NormalizeGalleryTileGap(value As Integer) As Integer
            If value < GalleryTileGapMinimum Then Return GalleryTileGapMinimum
            If value > GalleryTileGapMaximum Then Return GalleryTileGapMaximum
            Return value
        End Function

        Public Const FilmstripTileGapMinimum As Integer = 0
        Public Const FilmstripTileGapMaximum As Integer = 24

        Public Shared Function NormalizeFilmstripTileGap(value As Integer) As Integer
            If value < FilmstripTileGapMinimum Then Return FilmstripTileGapMinimum
            If value > FilmstripTileGapMaximum Then Return FilmstripTileGapMaximum
            Return value
        End Function

        Public Shared Function NormalizeGalleryViewMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "List"
                    Return "List"
                Case "Group"
                    Return "Group"
                Case "Wall"
                    Return "Wall"
                Case Else
                    Return "Grid"
            End Select
        End Function

        ''' <summary>Welches Analysebild im Infopanel steht: Histogramm, Waveform oder Parade.
        ''' Unbekanntes faellt auf das Histogramm zurueck, das es immer schon gab.
        '''
        ''' Das Histogramm kann EINEN Kanal allein zeigen; der steht als Anhang im selben Wert
        ''' ("HistogramRed" und so fort, "Histogram" allein sind alle drei Farbkanaele). Ein eigener
        ''' Schalter daneben haette jeden Weg verdoppelt, den die Darstellung schon nimmt: das
        ''' Merken je Werkzeug, den Schluessel des Zwischenspeichers und die Generationen, an denen
        ''' ein Hintergrundlauf sein Ergebnis verwirft.</summary>
        Public Shared Function NormalizeScopeMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Waveform"
                    Return "Waveform"
                Case "Parade"
                    Return "Parade"
                Case "HistogramRed", "HistogramGreen", "HistogramBlue", "HistogramLuminance"
                    Return value.Trim()
                Case Else
                    Return "Histogram"
            End Select
        End Function

        Public Shared Sub SaveScopeMode(value As String)
            Update(Sub(s) s.ScopeMode = NormalizeScopeMode(value))
        End Sub

        ''' <summary>Die Darstellung im Anpassungspanel des Editors.</summary>
        Public Shared Sub SaveScopePanelMode(value As String)
            Update(Sub(s) s.ScopePanelMode = NormalizeScopeMode(value))
        End Sub

        ''' <summary>Merkt Groesse und Haerte eines Malwerkzeugs. Schreibt nur, wenn sich etwas
        ''' geaendert hat - der Aufruf kommt aus jedem Reglerschritt.</summary>
        Public Shared Sub SavePaintToolMemory(mode As String, size As Double, hardness As Double, edgeHardness As Double)
            If String.IsNullOrWhiteSpace(mode) Then Return
            Dim stored = PaintToolMemoryFor(mode)
            If stored IsNot Nothing AndAlso Math.Abs(stored.Size - size) < 0.001 AndAlso
               Math.Abs(stored.Hardness - hardness) < 0.001 AndAlso Math.Abs(stored.EdgeHardness - edgeHardness) < 0.001 Then Return
            Update(Sub(s)
                       Dim list = If(s.PaintToolMemories, New List(Of PaintToolMemory)())
                       Dim entry = list.FirstOrDefault(Function(e) e IsNot Nothing AndAlso
                           String.Equals(e.Mode, mode, StringComparison.OrdinalIgnoreCase))
                       If entry Is Nothing Then
                           entry = New PaintToolMemory With {.Mode = mode}
                           list.Add(entry)
                       End If
                       entry.Size = size
                       entry.Hardness = hardness
                       entry.EdgeHardness = edgeHardness
                       s.PaintToolMemories = list
                   End Sub)
        End Sub

        ''' <summary>Der gemerkte Stand eines Malwerkzeugs, oder Nothing.</summary>
        Public Shared Function PaintToolMemoryFor(mode As String) As PaintToolMemory
            If String.IsNullOrWhiteSpace(mode) Then Return Nothing
            Dim list = Load().PaintToolMemories
            If list Is Nothing Then Return Nothing
            Return list.FirstOrDefault(Function(e) e IsNot Nothing AndAlso
                                           String.Equals(e.Mode, mode, StringComparison.OrdinalIgnoreCase))
        End Function

        ''' <summary>Merkt das Aussehen des zuletzt bearbeiteten Rahmens; Nothing vergisst es (ein
        ''' neuer Rahmen beginnt dann wieder mit den Werkswerten). Schreibt nur, wenn sich etwas
        ''' geaendert hat - der Aufruf kommt aus jedem Reglerschritt, und auf die Platte geht der
        ''' Stand ohnehin gesammelt (ScheduleWrite). Gemerkt wird eine eigene Ausfertigung.</summary>
        Public Shared Sub SaveLastFrameStyle(style As FrameStyleMemory)
            Dim stored = Load().LastFrameStyle
            If style Is Nothing Then
                If stored Is Nothing Then Return
            ElseIf style.SameAs(stored) Then
                Return
            End If
            Dim copy = style?.Clone()
            Update(Sub(s) s.LastFrameStyle = copy)
        End Sub

        ''' <summary>Das gemerkte Aussehen des Rahmens als eigene Ausfertigung, oder Nothing.</summary>
        Public Shared Function LoadLastFrameStyle() As FrameStyleMemory
            Return Load().LastFrameStyle?.Clone()
        End Function

        ''' <summary>Die Darstellung fuer EIN Anpassungswerkzeug festhalten. Der letzte gewaehlte
        ''' Wert bleibt zusaetzlich in <see cref="AppSettings.ScopePanelMode"/> stehen: er ist die
        ''' Vorgabe fuer jedes Werkzeug, in dem noch nie umgeschaltet wurde.</summary>
        Public Shared Sub SaveScopePanelToolMode(tool As String, value As String)
            If String.IsNullOrWhiteSpace(tool) Then Return
            Dim normalized = NormalizeScopeMode(value)
            Update(Sub(s)
                       s.ScopePanelMode = normalized
                       Dim list = If(s.ScopePanelToolModes, New List(Of ScopePanelToolMode)())
                       Dim entry = list.FirstOrDefault(Function(e) e IsNot Nothing AndAlso
                           String.Equals(e.Tool, tool, StringComparison.OrdinalIgnoreCase))
                       If entry Is Nothing Then
                           list.Add(New ScopePanelToolMode With {.Tool = tool, .Mode = normalized})
                       Else
                           entry.Mode = normalized
                       End If
                       s.ScopePanelToolModes = list
                   End Sub)
        End Sub

        ''' <summary>Die gemerkte Darstellung eines Werkzeugs. Ohne Merker die Vorgabe des Werkzeugs:
        ''' an den Lichtreglern die Verteilung, an den Farbreglern die Kanaltrennung, bei Details und
        ''' Effekten die Helligkeit ueber die Bildbreite. Filter und das Kompaktwerkzeug haben keine
        ''' eigene Vorgabe und nehmen die letzte Wahl.</summary>
        Public Shared Function ScopePanelModeForTool(tool As String) As String
            Dim settings = Load()
            If Not String.IsNullOrWhiteSpace(tool) AndAlso settings.ScopePanelToolModes IsNot Nothing Then
                For Each entry In settings.ScopePanelToolModes
                    If entry IsNot Nothing AndAlso String.Equals(entry.Tool, tool, StringComparison.OrdinalIgnoreCase) Then
                        Return NormalizeScopeMode(entry.Mode)
                    End If
                Next
            End If
            Select Case If(tool, "").Trim().ToLowerInvariant()
                Case "adjust" : Return "Histogram"
                Case "color" : Return "Parade"
                Case "details", "effects" : Return "Waveform"
            End Select
            Return NormalizeScopeMode(settings.ScopePanelMode)
        End Function

        ''' <summary>Raeumt die gemerkten Darstellungen: leere Namen weg, jeden Wert normalisiert,
        ''' und je Werkzeug nur EINEN Eintrag - eine von Hand bearbeitete Datei darf die Liste nicht
        ''' zweideutig machen.</summary>
        Private Shared Function NormalizeScopePanelToolModes(
                list As List(Of ScopePanelToolMode)) As List(Of ScopePanelToolMode)
            Dim result = New List(Of ScopePanelToolMode)()
            If list Is Nothing Then Return result
            For Each entry In list
                If entry Is Nothing OrElse String.IsNullOrWhiteSpace(entry.Tool) Then Continue For
                Dim tool = entry.Tool.Trim()
                If result.Any(Function(e) String.Equals(e.Tool, tool, StringComparison.OrdinalIgnoreCase)) Then Continue For
                result.Add(New ScopePanelToolMode With {.Tool = tool, .Mode = NormalizeScopeMode(entry.Mode)})
            Next
            Return result
        End Function

        ''' <summary>Die beiden Orte des Analysebildes. Zusammen gespeichert, weil sie zusammen
        ''' gewaehlt werden - zwei Schreibvorgaenge fuer eine Entscheidung waeren zwei Gelegenheiten,
        ''' dass nur die Haelfte ankommt.</summary>
        Public Shared Sub SaveScopePlacement(inInfoSidebar As Boolean, inAdjustmentPanels As Boolean)
            Update(Sub(s)
                       s.ScopeInInfoSidebar = inInfoSidebar
                       s.ScopeInAdjustmentPanels = inAdjustmentPanels
                   End Sub)
        End Sub

        ''' <summary>Bei Datumssortierung ist der Tag der Normalfall;
        ''' Monat und Jahr sind fuer grosse Bestaende umschaltbar.</summary>
        Public Const DefaultGalleryGroupDateStep As String = "Day"

        Public Shared Function NormalizeGalleryGroupDateStep(value As String) As String
            Select Case If(value, "").Trim()
                Case "Scene"
                    Return "Scene"
                Case "Month"
                    Return "Month"
                Case "Year"
                    Return "Year"
                Case Else
                    Return DefaultGalleryGroupDateStep
            End Select
        End Function

        Public Shared Sub SaveGalleryGroupDateStep(value As String)
            Update(Sub(s) s.GalleryGroupDateStep = NormalizeGalleryGroupDateStep(value))
        End Sub

        ''' <summary>Der Standard der Galerie-Sortierung, an EINER Stelle. Er ist der Anfangswert der
        ''' Einstellung und zugleich das Ziel des Zuruecksetzens ueber den Mausradklick - stuenden
        ''' beide getrennt da, liefen sie beim naechsten Umstellen auseinander.</summary>
        Public Const DefaultGallerySortMode As String = "Name"

        Public Const DefaultGallerySortAscending As Boolean = True

        Public Shared Function NormalizeGallerySortMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Size", "Type", "Rating", "Favorite",
                     "Width", "Height", "FileCreatedAt", "FileModifiedAt", "ExifDateTaken", "ExifDateModified",
                     "Camera", "Iso", "Aperture", "Folder"
                    Return value.Trim()
                Case "Date" ' Alte Sortiereinstellung aus Versionen vor 0.4.0 - Bestandsnutzer nicht stillschweigend auf "Name" zurückfallen lassen.
                    Return "FileModifiedAt"
                Case Else
                    Return DefaultGallerySortMode
            End Select
        End Function

        ''' <summary>Die Seite der Fensterknoepfe auf einen der drei gueltigen Werte. Alles
        ''' Unbekannte wird zu "System": das ist die Wahl, die sich dem Arbeitsplatz anpasst, und
        ''' damit die harmloseste Antwort auf eine von Hand verstellte Einstellungsdatei.</summary>
        Public Shared Function NormalizeWindowButtonsSide(value As String) As String
            Select Case If(value, "").Trim()
                Case WindowButtonSideService.SideRight : Return WindowButtonSideService.SideRight
                Case WindowButtonSideService.SideLeft : Return WindowButtonSideService.SideLeft
                Case Else : Return WindowButtonSideService.SideSystem
            End Select
        End Function

        Public Shared Function NormalizeThemeMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Light", "GrayDark", "GrayLight", "BlueGray"
                    Return value.Trim()
                Case "System", "Gray"
                    Return "GrayDark"
                Case Else
                    Return "Dark"
            End Select
        End Function

        ''' <summary>Die Farbstärke auf eine der fünf angebotenen Stufen. Alles Dazwischen wird auf
        ''' die NÄCHSTGELEGENE gezogen, nicht auf die volle Stärke zurückgesetzt: eine krumme Zahl
        ''' kommt aus einer von Hand bearbeiteten Einstellungsdatei, und dort war etwas gemeint.</summary>
        Public Shared Function NormalizeAccentStrength(value As Integer) As Integer
            Dim levels = {0, 25, 50, 75, 100}
            Dim best = 100
            Dim distance = Integer.MaxValue
            For Each level In levels
                Dim d = Math.Abs(level - value)
                If d < distance Then
                    distance = d
                    best = level
                End If
            Next
            Return best
        End Function

        Public Shared Function NormalizeAccentColor(value As String) As String
            Select Case If(value, "").Trim().ToUpperInvariant()
                Case "#D97706"
                    Return "#FACC15"
                Case "#F08A1A", "#E74C3C", "#F03B88", "#8B5CF6", "#3B82F6", "#0891B2", "#0F766E", "#22C55E", "#FACC15"
                    Return value.Trim().ToUpperInvariant()
                Case Else
                    Return "#F08A1A"
            End Select
        End Function

        Public Shared Function NormalizeTransparencyBackgroundMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Solid"
                    Return "Solid"
                Case "None"
                    Return "None"
                Case Else
                    Return "Checkerboard"
            End Select
        End Function

        Public Shared Function NormalizeHexColor(value As String, fallback As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return fallback
            Dim trimmed = value.Trim()
            If Not System.Text.RegularExpressions.Regex.IsMatch(trimmed, "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$") Then
                ' Fruehere Fassungen schrieben die Farbe des Waehlers ueber Color.ToString(), fuer
                ' eine benannte Farbe also "Red" statt "#FFFF0000". Der Name wird umgeschrieben,
                ' nicht verworfen (ImageProcessor.NormalizeColorName). Ein kaputter Hexwert wie
                ' "#GG0000" kommt dort unveraendert zurueck; deshalb zaehlt nur ein Ergebnis, das
                ' selbst wieder ein gueltiger Hexwert ist.
                Dim named = ImageProcessor.NormalizeColorName(trimmed)
                If named IsNot Nothing AndAlso
                   System.Text.RegularExpressions.Regex.IsMatch(named, "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$") Then Return named.ToUpperInvariant()
                Return fallback
            End If
            Return trimmed.ToUpperInvariant()
        End Function

        ''' <summary>Womit ein Bild aus der Galerie geoeffnet wird (Doppelklick und Eingabetaste).
        ''' Videos gehen unabhaengig davon immer in den Betrachter - der Editor kann sie nicht.</summary>
        Public Shared Function NormalizeGalleryOpenTarget(value As String) As String
            Select Case If(value, "").Trim()
                Case "Editor"
                    Return "Editor"
                Case Else
                    Return "Viewer"
            End Select
        End Function

        Public Shared Function NormalizeStartupImageMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Gallery", "Editor", "Fullscreen"
                    Return value.Trim()
                Case Else
                    Return "Viewer"
            End Select
        End Function

        Public Shared Function NormalizeStartupNoImageMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Viewer", "Editor"
                    Return value.Trim()
                Case Else
                    Return "Gallery"
            End Select
        End Function

        Public Shared Function NormalizeGalleryStartupFolderMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Pictures", "Last", "Custom", "Immich", "Nextcloud"
                    Return value.Trim()
                Case Else
                    Return "Pictures"
            End Select
        End Function

        Public Shared Function NormalizeFolderPath(value As String) As String
            Return If(value, "").Trim()
        End Function

        ''' <summary>Die Stufen des regelmaessigen Katalogindex in Minuten: aus, 15 Minuten, eine
        ''' Stunde, sechs Stunden, einmal am Tag. Kuerzer als 15 Minuten nicht: ueber einer
        ''' Netzfreigabe kostet schon das Nachsehen bei einem grossen Bestand merklich.</summary>
        Public Shared ReadOnly CatalogIndexIntervalChoices As Integer() = {0, 15, 60, 360, 1440}

        ''' <summary>Ein Wert, der keine Stufe ist (von Hand in die Datei geschrieben), wird zur
        ''' naechstgelegenen Stufe; null und weniger heisst aus. Ein eingetragener Abstand schaltet
        ''' damit nie still ab.</summary>
        Public Shared Function NormalizeCatalogIndexIntervalMinutes(value As Integer) As Integer
            If value <= 0 Then Return 0
            If CatalogIndexIntervalChoices.Contains(value) Then Return value
            Return CatalogIndexIntervalChoices.Where(Function(c) c > 0).
                OrderBy(Function(c) Math.Abs(CLng(c) - value)).First()
        End Function

        ''' <summary>Die Ordner des Katalogindex aufraeumen: leere raus, Doppelte raus, und ein
        ''' Ordner, der bereits UNTER einem anderen der Liste liegt, ebenfalls.
        '''
        ''' Der letzte Punkt ist der wichtige: der Lauf geht rekursiv, ein enthaltener Ordner waere
        ''' also ein zweites Mal dran. Bei einem grossen Bestand ist das kein Schoenheitsfehler,
        ''' sondern die doppelte Laufzeit - und der Fortschritt zaehlte Dateien zweimal.
        '''
        ''' Verglichen wird ueber PathIdentity, nicht ueber Zeichenketten: Gross- und Kleinschreibung,
        ''' Schlusstrenner und "/home/x/./Fotos" meinen denselben Ordner.</summary>
        Public Shared Function NormalizeCatalogWatchFolders(value As List(Of String)) As List(Of String)
            Dim result As New List(Of String)()
            For Each entry In If(value, New List(Of String)())
                Dim folder = NormalizeFolderPath(entry)
                If folder.Length = 0 Then Continue For
                ' Gegen die BEREITS aufgenommenen pruefen, in beide Richtungen: der neue kann unter
                ' einem alten liegen, und ein alter unter dem neuen. Im zweiten Fall ersetzt der
                ' neue, weitere Ordner den engeren.
                If result.Any(Function(k) PathIdentity.IsAncestorOrSelf(k, folder)) Then Continue For
                result.RemoveAll(Function(k) PathIdentity.IsAncestorOrSelf(folder, k))
                result.Add(folder)
            Next
            Return result
        End Function

        Public Shared Function NormalizeWindowDimension(value As Double, fallback As Double) As Double
            If Double.IsNaN(value) OrElse Double.IsInfinity(value) OrElse value < 200 OrElse value > 10000 Then
                Return fallback
            End If
            Return Math.Round(value, 1)
        End Function

        Public Shared Function NormalizeSavedSearches(value As List(Of SavedSearchSettings)) As List(Of SavedSearchSettings)
            Dim result As New List(Of SavedSearchSettings)()
            For Each search In If(value, New List(Of SavedSearchSettings)())
                If search Is Nothing Then Continue For
                Dim name = If(search.Name, "").Trim()
                Dim textQuery = If(search.TextQuery, "").Trim()
                Dim rootFolder = NormalizeFolderPath(search.RootFolder)
                Dim favoriteMode = NormalizeSearchFavoriteMode(search.FavoriteMode)
                Dim ratingMin = Math.Max(-1, Math.Min(5, search.RatingMin))
                If String.IsNullOrWhiteSpace(name) Then
                    If Not String.IsNullOrWhiteSpace(textQuery) Then
                        name = textQuery
                    ElseIf favoriteMode = "Only" Then
                        name = "Favoriten"
                    ElseIf ratingMin >= 0 Then
                        name = If(ratingMin = 0, "Nicht bewertet", $"{ratingMin}+ Sterne")
                    Else
                        Continue For
                    End If
                End If
                result.Add(New SavedSearchSettings With {
                    .Id = If(String.IsNullOrWhiteSpace(search.Id), Guid.NewGuid().ToString("N"), search.Id),
                    .Name = name,
                    .TextQuery = textQuery,
                    .RootFolder = rootFolder,
                    .IncludeSubfolders = search.IncludeSubfolders,
                    .FavoriteMode = favoriteMode,
                    .RatingMin = ratingMin
                })
            Next
            Return result
        End Function

        ''' <summary>Eine Vorlage ohne Namen oder ohne Rezept ist nicht anwendbar und fliegt raus -
        ''' sonst stünde ein Eintrag in der Liste, dessen Auswahl nichts täte.</summary>
        Public Shared Function NormalizeAdjustmentPresets(value As List(Of AdjustmentPresetSettings)) As List(Of AdjustmentPresetSettings)
            Dim result As New List(Of AdjustmentPresetSettings)()
            For Each preset In If(value, New List(Of AdjustmentPresetSettings)())
                If preset Is Nothing Then Continue For
                Dim name = If(preset.Name, "").Trim()
                Dim recipe = If(preset.RecipeJson, "").Trim()
                If String.IsNullOrWhiteSpace(name) OrElse String.IsNullOrWhiteSpace(recipe) Then Continue For
                result.Add(New AdjustmentPresetSettings With {
                    .Id = If(String.IsNullOrWhiteSpace(preset.Id), Guid.NewGuid().ToString("N"), preset.Id),
                    .Name = name,
                    .RecipeJson = recipe,
                    .Fields = NormalizeAdjustmentPresetFields(preset.Fields)
                })
            Next
            Return result.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Die Feldliste einer Vorlage ohne Leeres und ohne Doppel. Nothing bleibt Nothing:
        ''' keine Liste heisst alles, und das darf beim Normieren nicht zu einer leeren Liste
        ''' werden, die nichts mehr enthielte.</summary>
        Public Shared Function NormalizeAdjustmentPresetFields(value As List(Of String)) As List(Of String)
            If value Is Nothing Then Return Nothing
            Return value.Where(Function(f) Not String.IsNullOrWhiteSpace(f)).
                Select(Function(f) f.Trim()).Distinct(StringComparer.Ordinal).ToList()
        End Function

        ''' <summary>Legt eine Vorlage an oder ERSETZT die gleichnamige - so wie bei den
        ''' Wasserzeichen-Vorlagen. Zwei Einträge mit demselben Namen wären in der Auswahlliste
        ''' nicht auseinanderzuhalten. <paramref name="fields"/> ist die Liste dessen, was die
        ''' Vorlage traegt (AdjustmentPresetSettings.Fields); ohne sie traegt sie alles.</summary>
        Public Shared Sub SaveAdjustmentPreset(name As String, recipeJson As String, Optional fields As List(Of String) = Nothing)
            Dim sauber = If(name, "").Trim()
            Dim recipe = If(recipeJson, "").Trim()
            If String.IsNullOrWhiteSpace(sauber) OrElse String.IsNullOrWhiteSpace(recipe) Then Return
            Update(Sub(s)
                       Dim items = If(s.AdjustmentPresets, New List(Of AdjustmentPresetSettings)())
                       items.RemoveAll(Function(p) p IsNot Nothing AndAlso String.Equals(p.Name, sauber, StringComparison.OrdinalIgnoreCase))
                       items.Add(New AdjustmentPresetSettings With {.Name = sauber, .RecipeJson = recipe, .Fields = fields})
                       s.AdjustmentPresets = NormalizeAdjustmentPresets(items)
                       s.LastAdjustmentPresetName = sauber
                   End Sub)
        End Sub

        Public Shared Sub DeleteAdjustmentPreset(name As String)
            Dim sauber = If(name, "").Trim()
            If String.IsNullOrWhiteSpace(sauber) Then Return
            Update(Sub(s)
                       Dim items = If(s.AdjustmentPresets, New List(Of AdjustmentPresetSettings)())
                       items.RemoveAll(Function(p) p IsNot Nothing AndAlso String.Equals(p.Name, sauber, StringComparison.OrdinalIgnoreCase))
                       s.AdjustmentPresets = NormalizeAdjustmentPresets(items)
                       If String.Equals(s.LastAdjustmentPresetName, sauber, StringComparison.OrdinalIgnoreCase) Then
                           s.LastAdjustmentPresetName = If(s.AdjustmentPresets.FirstOrDefault()?.Name, "")
                       End If
                   End Sub)
        End Sub

        Public Shared Sub SaveLastAdjustmentPresetName(value As String)
            Update(Sub(s) s.LastAdjustmentPresetName = If(value, "").Trim())
        End Sub

        ''' <summary>Merkt die zuletzt benutzte Anpassung mit Kennung und Name.</summary>
        Public Shared Sub SaveLastAdjustmentPreset(id As String, name As String)
            Dim cleanId = If(id, "").Trim()
            Dim cleanName = If(name, "").Trim()
            Dim current = Load()
            If String.Equals(current.LastAdjustmentPresetId, cleanId, StringComparison.Ordinal) AndAlso
               String.Equals(current.LastAdjustmentPresetName, cleanName, StringComparison.Ordinal) Then Return
            Update(Sub(s)
                       s.LastAdjustmentPresetId = cleanId
                       s.LastAdjustmentPresetName = cleanName
                   End Sub)
        End Sub

        ''' <summary>Nimmt die Vorlagen mit diesen Kennungen aus den Einstellungen: sie liegen
        ''' belegt als Dateien im Ordner der Anpassungen (AdjustmentPresetStore.
        ''' MigrateFromSettings).</summary>
        Public Shared Sub RemoveMigratedAdjustmentPresets(ids As IEnumerable(Of String))
            Dim gone As New HashSet(Of String)(If(ids, Enumerable.Empty(Of String)()), StringComparer.Ordinal)
            If gone.Count = 0 Then Return
            Update(Sub(s)
                       s.AdjustmentPresets = If(s.AdjustmentPresets, New List(Of AdjustmentPresetSettings)()).
                           Where(Function(p) p IsNot Nothing AndAlso Not gone.Contains(If(p.Id, ""))).ToList()
                   End Sub)
        End Sub

        Public Shared Function NormalizeWatermarkPresets(value As List(Of WatermarkPresetSettings)) As List(Of WatermarkPresetSettings)
            Dim result As New List(Of WatermarkPresetSettings)()
            For Each preset In If(value, New List(Of WatermarkPresetSettings)())
                If preset Is Nothing Then Continue For
                Dim name = If(preset.Name, "").Trim()
                If String.IsNullOrWhiteSpace(name) Then Continue For
                result.Add(New WatermarkPresetSettings With {
                    .Id = If(String.IsNullOrWhiteSpace(preset.Id), Guid.NewGuid().ToString("N"), preset.Id),
                    .Name = name,
                    .Text = If(preset.Text, "").Trim(),
                    .ImagePath = NormalizeFolderPath(preset.ImagePath),
                    .OffsetXPixels = Math.Max(-100000, Math.Min(100000, preset.OffsetXPixels)),
                    .OffsetYPixels = Math.Max(-100000, Math.Min(100000, preset.OffsetYPixels)),
                    .WidthPixels = Math.Max(1, Math.Min(100000, preset.WidthPixels)),
                    .HeightPixels = Math.Max(1, Math.Min(100000, preset.HeightPixels)),
                    .Anchor = NormalizeAnnotationAnchorName(preset.Anchor),
                    .LockAspect = preset.LockAspect,
                    .RotationDegrees = Math.Max(-180, Math.Min(180, preset.RotationDegrees)),
                    .Opacity = Math.Max(0, Math.Min(100, preset.Opacity)),
                    .FontFamily = If(preset.FontFamily, "Arial").Trim(),
                    .FontSizePixels = Math.Max(8, Math.Min(5000, preset.FontSizePixels)),
                    .FillColor = NormalizeHexColor(preset.FillColor, "#FFFFFFFF"),
                    .StrokeColor = NormalizeHexColor(preset.StrokeColor, "#FF000000"),
                    .StrokeWidth = Math.Max(0, Math.Min(200, preset.StrokeWidth)),
                    .FillKind = NormalizeWatermarkFillKind(preset.FillKind),
                    .FillColor2 = NormalizeHexColor(preset.FillColor2, "#FFFFFFFF"),
                    .GradientAngleDegrees = Math.Max(0, Math.Min(360, preset.GradientAngleDegrees)),
                    .GradientInverted = preset.GradientInverted,
                    .GradientStops = GradientFillSpec.NormalizeStops(preset.GradientStops),
                    .GradientScalePercent = GradientFillSpec.ClampScale(preset.GradientScalePercent),
                    .GradientOffsetXPercent = GradientFillSpec.ClampOffset(preset.GradientOffsetXPercent),
                    .GradientOffsetYPercent = GradientFillSpec.ClampOffset(preset.GradientOffsetYPercent),
                    .GradientRepeat = GradientFillSpec.NormalizeRepeat(preset.GradientRepeat),
                    .BlendMode = NormalizeWatermarkBlendMode(preset.BlendMode),
                    .BlendIncludesStroke = preset.BlendIncludesStroke,
                    .StrokePosition = If(preset.StrokePosition, ""),
                    .StrokeHardness = Math.Max(0, Math.Min(100, preset.StrokeHardness)),
                    .StrokeCorners = If(preset.StrokeCorners, ""),
                    .Bold = preset.Bold,
                    .Italic = preset.Italic,
                    .AllCaps = preset.AllCaps,
                    .LetterSpacingPercent = Math.Max(-100, Math.Min(500, preset.LetterSpacingPercent)),
                    .LineSpacingPercent = ImageAnnotation.NormalizeLineSpacingPercent(preset.LineSpacingPercent),
                    .FlipHorizontal = preset.FlipHorizontal,
                    .FlipVertical = preset.FlipVertical,
                    .ShadowEnabled = preset.ShadowEnabled,
                    .ShadowOffsetXPercent = Math.Max(-100, Math.Min(100, preset.ShadowOffsetXPercent)),
                    .ShadowOffsetYPercent = Math.Max(-100, Math.Min(100, preset.ShadowOffsetYPercent)),
                    .ShadowBlur = Math.Max(0, Math.Min(100, preset.ShadowBlur)),
                    .ShadowStrength = Math.Max(0, Math.Min(100, preset.ShadowStrength)),
                    .ShadowColor = NormalizeHexColor(preset.ShadowColor, "#80000000"),
                    .ShadowRounded = preset.ShadowRounded,
                    .ShadowCornerRadiusPercent = Math.Max(0, Math.Min(100, preset.ShadowCornerRadiusPercent)),
                    .ShadowSizePercent = Math.Max(0, Math.Min(200, preset.ShadowSizePercent)),
                    .GlowEnabled = preset.GlowEnabled,
                    .GlowBlur = Math.Max(0, Math.Min(100, preset.GlowBlur)),
                    .GlowStrength = Math.Max(0, Math.Min(100, preset.GlowStrength)),
                    .GlowColor = NormalizeHexColor(preset.GlowColor, "#FFFFFF00"),
                    .ShadowPlacement = ImageAnnotation.NormalizeEffectPlacement(preset.ShadowPlacement),
                    .GlowPlacement = ImageAnnotation.NormalizeEffectPlacement(preset.GlowPlacement)
                })
            Next
            Return result.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Private Shared Function NormalizeWatermarkFillKind(value As String) As String
            Return GradientFillSpec.NormalizeKind(value)
        End Function

        ''' <summary>Eigene Verlaufsvorlagen: ohne Namen oder ohne gueltige Stopps fallen sie weg,
        ''' bei gleichem Namen gilt die spaetere.</summary>
        Public Shared Function NormalizeGradientPresets(value As List(Of GradientPresetSettings)) As List(Of GradientPresetSettings)
            Dim result As New List(Of GradientPresetSettings)()
            If value Is Nothing Then Return result
            For Each preset In value
                If preset Is Nothing Then Continue For
                Dim name = If(preset.Name, "").Trim()
                Dim stops = GradientFillSpec.NormalizeStops(preset.Stops)
                If name.Length = 0 OrElse stops.Length = 0 Then Continue For
                result.RemoveAll(Function(p) String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                result.Add(New GradientPresetSettings With {.Name = name, .Stops = stops})
            Next
            Return result
        End Function

        Private Shared Function NormalizeWatermarkBlendMode(value As String) As String
            Dim candidate = If(value, "").Trim()
            Return If(String.IsNullOrWhiteSpace(candidate), "Normal", candidate)
        End Function

        Public Shared Function NormalizeAnnotationAnchorName(value As String) As String
            Select Case If(value, "").Trim()
                Case "TopLeft", "Top", "TopRight", "Left", "Center", "Right", "BottomLeft", "Bottom", "BottomRight"
                    Return value.Trim()
                Case Else
                    Return "BottomRight"
            End Select
        End Function

        Public Shared Function NormalizeXmpPresets(value As List(Of XmpPresetSettings)) As List(Of XmpPresetSettings)
            Dim result As New List(Of XmpPresetSettings)()
            Dim seenPaths As New HashSet(Of String)(PathIdentity.Comparer)
            For Each preset In If(value, New List(Of XmpPresetSettings)())
                If preset Is Nothing Then Continue For
                Dim presetPath = NormalizeFolderPath(preset.Path)
                If String.IsNullOrWhiteSpace(presetPath) OrElse Not seenPaths.Add(presetPath) Then Continue For
                Dim name = If(preset.Name, "").Trim()
                If String.IsNullOrWhiteSpace(name) Then name = IO.Path.GetFileNameWithoutExtension(presetPath)
                result.Add(New XmpPresetSettings With {
                    .Id = If(String.IsNullOrWhiteSpace(preset.Id), Guid.NewGuid().ToString("N"), preset.Id),
                    .Name = name,
                    .Path = presetPath
                })
            Next
            Return result.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Public Shared Function NormalizeLutPresets(value As List(Of LutPresetSettings)) As List(Of LutPresetSettings)
            Dim result As New List(Of LutPresetSettings)()
            Dim seenPaths As New HashSet(Of String)(PathIdentity.Comparer)
            For Each preset In If(value, New List(Of LutPresetSettings)())
                If preset Is Nothing Then Continue For
                Dim presetPath = NormalizeFolderPath(preset.Path)
                If String.IsNullOrWhiteSpace(presetPath) OrElse Not seenPaths.Add(presetPath) Then Continue For
                Dim name = If(preset.Name, "").Trim()
                If String.IsNullOrWhiteSpace(name) Then name = IO.Path.GetFileNameWithoutExtension(presetPath)
                result.Add(New LutPresetSettings With {
                    .Id = If(String.IsNullOrWhiteSpace(preset.Id), Guid.NewGuid().ToString("N"), preset.Id),
                    .Name = name,
                    .Path = presetPath
                })
            Next
            Return result.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Public Shared Function NormalizeSearchFavoriteMode(value As String) As String
            Select Case If(value, "").Trim()
                Case "Only", "Not"
                    Return value.Trim()
                Case Else
                    Return "Any"
            End Select
        End Function

        Public Shared Sub SaveGalleryThumbnailSize(value As Double)
            Update(Sub(s) s.GalleryThumbnailSize = value)
        End Sub

        Public Shared Sub SaveGalleryViewMode(value As String)
            Update(Sub(s) s.GalleryViewMode = NormalizeGalleryViewMode(value))
        End Sub

        ''' <summary>In EINEM Zug mit den Unterordnern: die Sortierung nach Ordner schaltet sie mit
        ''' um, und eine halbe Aenderung in der Datei hinge nach einem Absturz fest.</summary>
        Public Shared Sub SaveGallerySort(sortMode As String, sortAscending As Boolean,
                                          includeSubfolders As Boolean, folderSortScope As String)
            Update(Sub(s)
                       s.GallerySortMode = sortMode
                       s.GallerySortAscending = sortAscending
                       s.GalleryIncludeSubfolders = includeSubfolders
                       s.GalleryFolderSortScope = folderSortScope
                   End Sub)
        End Sub

        Public Shared Function NormalizeGalleryFilterFavorite(value As String) As String
            If String.Equals(value, "Only", StringComparison.OrdinalIgnoreCase) Then Return "Only"
            If String.Equals(value, "None", StringComparison.OrdinalIgnoreCase) Then Return "None"
            Return "All"
        End Function

        Public Shared Function NormalizeGalleryFilterFileType(value As String) As String
            If String.Equals(value, "Raw", StringComparison.OrdinalIgnoreCase) Then Return "Raw"
            If String.Equals(value, "NonRaw", StringComparison.OrdinalIgnoreCase) Then Return "NonRaw"
            Dim trimmed = If(value, "").Trim()
            Const extensionPrefix = "Extension:"
            If trimmed.StartsWith(extensionPrefix, StringComparison.OrdinalIgnoreCase) Then
                Dim extension = trimmed.Substring(extensionPrefix.Length).Trim()
                If extension.Length > 0 Then Return extensionPrefix & extension
            End If
            Return "All"
        End Function

        ''' <summary>Das voreingestellte Demosaic-Verfahren. AHD ist auch LibRaws eigene Vorgabe
        ''' (nachgemessen: ein Decode ohne gesetztes Verfahren liefert dieselben Bilddaten wie
        ''' AHD).</summary>
        Public Const RawDemosaicDefault As String = "AHD"

        ''' <summary>Die anwaehlbaren Verfahren, in der Reihenfolge der Auswahlliste.
        '''
        ''' VNG und die lineare Interpolation stehen bewusst NICHT darin. Gemessen an einer 20-MP-CR3
        ''' und einer 12-MP-NEF (Median aus drei Laeufen, ganzer Decode): PPG 652/504 ms, AHD
        ''' 792/575 ms, linear 778/573 ms, VNG 1836/1211 ms, DCB 2015/1330 ms. VNG kostet also das
        ''' 2,3-fache von AHD, ohne dafuer etwas zu bieten, und linear ist bei gleicher Zeit das
        ''' schwaechste Verfahren - beide waeren nur eine Falle in einer Auswahlliste.
        '''
        ''' DHT kam am 2026-11-28 dazu (Diagnostics/Demosaikmessung): an feinen Mustern in Rot und
        ''' Gruen weniger Falschfarbe, an gewoehnlichen Fotos kaum ein Unterschied, mit allen Kernen
        ''' gleich schnell wie AHD. Ein aelteres Programm kennt den Namen nicht und faellt beim
        ''' Laden auf die Vorgabe zurueck.</summary>
        Public Shared ReadOnly RawDemosaicChoices As String() = {"AHD", "DHT", "DCB", "PPG"}

        Public Shared Function NormalizeRawDemosaicAlgorithm(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return RawDemosaicDefault
            Dim trimmed = value.Trim()
            For Each choice In RawDemosaicChoices
                If String.Equals(choice, trimmed, StringComparison.OrdinalIgnoreCase) Then Return choice
            Next
            Return RawDemosaicDefault
        End Function

        ''' <summary>Die voreingestellten Durchgaenge der X-Trans-Interpolation. Drei sind, was
        ''' LibRaw bei AHD rechnet, also der Stand vor dieser Einstellung.</summary>
        Public Const RawXTransPassesDefault As Integer = 3

        ''' <summary>Die waehlbaren Durchgaenge, in der Reihenfolge der Auswahlliste. Mehr gibt
        ''' LibRaws X-Trans-Weg nicht her: jede hoehere Qualitaet rechnet wieder drei.</summary>
        Public Shared ReadOnly RawXTransPassesChoices As Integer() = {3, 1}

        Public Shared Function NormalizeRawXTransPasses(value As Integer) As Integer
            Return If(value = 1, 1, RawXTransPassesDefault)
        End Function

        ''' <summary>Unbekanntes faellt auf die Vorgabe, das Netz auf den Sensordaten.</summary>
        Public Shared Function NormalizePreferredRawDenoise(value As String) As String
            If String.Equals(If(value, "").Trim(), RawDenoiseMethod.TreeNetName, StringComparison.OrdinalIgnoreCase) Then Return RawDenoiseMethod.TreeNetName
            Return RawDenoiseMethod.MosaicName
        End Function

        ''' <summary>Die Durchgaenge, die ein X-Trans-Bild vor der eigenen Einstellung bekam: LibRaw
        ''' leitete sie aus dem Bayer-Verfahren ab, PPG (user_qual 2) ergab einen, jedes Verfahren
        ''' ab AHD drei. Gebraucht fuer die Uebernahme alter Einstellungen und dafuer, dass Kacheln
        ''' und Schluessel bei dieser Paarung so heissen wie vorher.</summary>
        Public Shared Function LegacyRawXTransPasses(bayerAlgorithm As String) As Integer
            Return If(NormalizeRawDemosaicAlgorithm(bayerAlgorithm) = "PPG", 1, RawXTransPassesDefault)
        End Function

        ''' <summary>Die Reihenfolge des Toolkits: Metal, dann OpenGL, dann Software.</summary>
        Public Const MacRenderingModeDefault As String = "Auto"

        ''' <summary>Die waehlbaren Zeichenwege, in der Reihenfolge der Auswahlliste. Die Namen
        ''' liegen in der settings.json und sind keine Anzeigetexte.</summary>
        Public Shared ReadOnly MacRenderingModeChoices As String() = {"Auto", "Metal", "OpenGl", "Software"}

        Public Shared Function NormalizeMacRenderingMode(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return MacRenderingModeDefault
            Dim trimmed = value.Trim()
            For Each choice In MacRenderingModeChoices
                If String.Equals(choice, trimmed, StringComparison.OrdinalIgnoreCase) Then Return choice
            Next
            Return MacRenderingModeDefault
        End Function

        ''' <summary>Die drei Modi der Werkzeugleiste, wie der Einstellungsdialog sie zeigt. Sie
        ''' werden NICHT gespeichert: gespeichert sind der Klappzustand (EditorToolSidebarCollapsed)
        ''' und die Automatik (EditorToolSelectorAuto), der Modus ist eine Sicht auf beide.</summary>
        Public Const ToolSelectorModeAuto As String = "Auto"
        Public Const ToolSelectorModeCompact As String = "Compact"
        Public Const ToolSelectorModeExpanded As String = "Expanded"

        ''' <summary>Der Modus aus den beiden gespeicherten Werten.</summary>
        Public Shared Function ToolSelectorModeOf(auto As Boolean, collapsed As Boolean) As String
            If auto Then Return ToolSelectorModeAuto
            Return If(collapsed, ToolSelectorModeCompact, ToolSelectorModeExpanded)
        End Function

        ''' <summary>Die Werkzeugleiste steht ab Werk auf der Seite des Anpassungspanels, mit dem Panel
        ''' rechts also rechts neben der Buehne. Bis EditorLayoutDefaultsVersion 1 war es links.</summary>
        Public Const ToolSelectorSideDefault As String = "WithAdjustments"

        ''' <summary>Die waehlbaren Seiten der Werkzeugleiste, in der Reihenfolge der Auswahlliste. Die
        ''' Namen liegen in der settings.json und sind keine Anzeigetexte.</summary>
        Public Shared ReadOnly ToolSelectorSideChoices As String() = {"Left", "WithAdjustments", "Right"}

        Public Const ToolSelectorSideLeft As String = "Left"
        Public Const ToolSelectorSideWithAdjustments As String = "WithAdjustments"
        Public Const ToolSelectorSideRight As String = "Right"

        ''' <summary>Macht aus jedem Wert eine der drei Seiten: leer oder unbekannt wird die Vorgabe,
        ''' damit ein verstuemmelter Bestand die Leiste nicht irgendwohin oder gar nicht stellt.</summary>
        Public Shared Function NormalizeToolSelectorSide(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return ToolSelectorSideDefault
            Dim trimmed = value.Trim()
            For Each choice In ToolSelectorSideChoices
                If String.Equals(choice, trimmed, StringComparison.OrdinalIgnoreCase) Then Return choice
            Next
            Return ToolSelectorSideDefault
        End Function

        ''' <summary>Die Anzeige neben der Pipette nennt ab Werk Hex-Wert und R G B.</summary>
        Public Const PickerReadoutDefault As String = "Both"

        ''' <summary>Die waehlbaren Inhalte der Anzeige neben der Pipette, in der Reihenfolge der
        ''' Auswahlliste. Die Namen liegen in der settings.json und sind keine Anzeigetexte.</summary>
        Public Shared ReadOnly PickerReadoutChoices As String() = {"Both", "Hex", "Rgb"}

        Public Shared Function NormalizePickerReadout(value As String) As String
            If String.IsNullOrWhiteSpace(value) Then Return PickerReadoutDefault
            Dim trimmed = value.Trim()
            For Each choice In PickerReadoutChoices
                If String.Equals(choice, trimmed, StringComparison.OrdinalIgnoreCase) Then Return choice
            Next
            Return PickerReadoutDefault
        End Function

        ''' <summary>Farbraum-Verfahren und Zeichenweg geradeziehen, samt der einmaligen Uebernahme
        ''' des alten Schalters. Sie steht hier und nicht zweimal in den Normalisierungsbloecken,
        ''' weil sie in beiden gleich lauten muss.</summary>
        Private Shared Sub NormalizeMacGraphicsSettings(settings As AppSettings)
            ' EINMALIG auf die Werksvorgabe ziehen. Der alte Schalter und der damalige Werkswert
            ' "Off" sagen beide nichts darueber, ob jemand die Farbanpassung nicht will - es gab
            ' sie damals nur als Versuch, dessen Weg nicht trug. Danach gilt, was eingestellt wird:
            ' wer abschaltet, bleibt aus.
            settings.MacTagWindowColorSpace = False
            If Not settings.MacWindowColorSpaceDefaultApplied Then
                settings.MacWindowColorSpaceDefaultApplied = True
                settings.MacWindowColorSpaceMethod = MacWindowColorSpaceService.MethodWindowAndLayer
            End If
            settings.MacWindowColorSpaceMethod = MacWindowColorSpaceService.NormalizeMethod(settings.MacWindowColorSpaceMethod)
            settings.MacRenderingMode = NormalizeMacRenderingMode(settings.MacRenderingMode)
        End Sub

        Public Shared Function NormalizeGalleryFilterRatings(value As List(Of Integer)) As List(Of Integer)
            If value Is Nothing Then Return New List(Of Integer)()
            Return value.Where(Function(r) r >= 0 AndAlso r <= 5).Distinct().OrderBy(Function(r) r).ToList()
        End Function

        Public Shared Sub SaveGalleryFilters(favorite As String, ratings As IEnumerable(Of Integer), fileType As String)
            Update(Sub(s)
                       s.GalleryFilterFavorite = NormalizeGalleryFilterFavorite(favorite)
                       s.GalleryFilterRatings = NormalizeGalleryFilterRatings(If(ratings, Enumerable.Empty(Of Integer)()).ToList())
                       s.GalleryFilterFileType = NormalizeGalleryFilterFileType(fileType)
                   End Sub)
        End Sub

        Public Shared Sub SaveGalleryStartupFolderMode(mode As String)
            Update(Sub(s) s.GalleryStartupFolderMode = mode)
        End Sub

        ''' Merkt sich den zuletzt geöffneten Galerie-Ordner nur im Speicher (kein Serialisieren, kein
        ''' Schreiben). Persistiert wird er beim nächsten Flush - siehe CommitPendingLastGalleryFolder.
        Public Shared Sub RememberLastGalleryFolder(folderPath As String)
            SyncLock _pendingFolderLock
                _pendingLastGalleryFolder = folderPath
            End SyncLock
        End Sub

        ''' Überführt den gemerkten Ordner in einen ausstehenden Schreibvorgang, falls er sich vom
        ''' gespeicherten Stand unterscheidet. Läuft vor jedem Flush; ohne gemerkten Ordner ein No-Op.
        Private Shared Sub CommitPendingLastGalleryFolder()
            Dim folder As String
            SyncLock _pendingFolderLock
                folder = _pendingLastGalleryFolder
                _pendingLastGalleryFolder = Nothing
            End SyncLock
            If folder Is Nothing Then Return

            ' Vergleich UND Aenderung unter derselben Klammer: sonst koennte zwischen beiden ein
            ' anderer Faden speichern, und die Entscheidung "steht schon so drin" waere auf einem
            ' Stand getroffen, den es nicht mehr gibt. Kein Update: das zaehlte als geaenderte
            ' Einstellung (siehe SaveState).
            SyncLock _updateLock
                If String.Equals(Load().LastGalleryFolder, NormalizeFolderPath(folder), StringComparison.Ordinal) Then Return
                Dim settings = CloneSettings(Load())
                settings.LastGalleryFolder = folder
                SaveState(settings, countsAsChange:=False)
            End SyncLock
        End Sub

        ''' <summary>So viele zuletzt vergebene Stichwoerter werden gemerkt. Mehr, als die Liste zeigt:
        ''' geloeschte Woerter und solche, die nur auf einem Server stehen, fallen beim Anzeigen heraus.</summary>
        Friend Const RecentKeywordLimit As Integer = 30

        ''' <summary>Merkt Stichwoerter, die der Anwender gerade vergeben hat, in der Reihenfolge der
        ''' Eingabe; das letzte steht danach vorn. Kein <see cref="Update"/>: das zaehlte als geaenderte
        ''' Einstellung, und der Betrachter verwuerfe nach jedem Stichwort seine vorentwickelten
        ''' Nachbarbilder (siehe SaveState).</summary>
        Public Shared Sub RememberRecentKeywords(words As IEnumerable(Of String))
            Dim given = If(words, Enumerable.Empty(Of String)()).
                Where(Function(word) Not String.IsNullOrWhiteSpace(word)).Reverse().ToList()
            If given.Count = 0 Then Return
            SyncLock _updateLock
                Dim former = If(Load().RecentKeywords, New List(Of String)())
                Dim updated = given.Concat(former).Where(Function(word) Not String.IsNullOrWhiteSpace(word)).
                    Distinct(StringComparer.OrdinalIgnoreCase).Take(RecentKeywordLimit).ToList()
                If updated.SequenceEqual(former, StringComparer.Ordinal) Then Return
                Dim settings = CloneSettings(Load())
                settings.RecentKeywords = updated
                SaveState(settings, countsAsChange:=False)
            End SyncLock
        End Sub

        Public Shared Sub SaveJpgSaveQuality(value As Integer)
            Update(Sub(s) s.JpgSaveQuality = value)
        End Sub

        Public Shared Sub SaveLastSaveAsTargetFolder(folderPath As String)
            Update(Sub(s) s.LastSaveAsTargetFolder = NormalizeFolderPath(folderPath))
        End Sub

        Public Shared Sub SaveSaveAsFolderChoice(choice As String)
            Update(Sub(s) s.SaveAsFolderChoice = NormalizeSaveAsFolderChoice(choice))
        End Sub

        Public Shared Sub SaveSaveAsTargetDownload(value As Boolean)
            If Load().SaveAsTargetDownload = value Then Return
            Update(Sub(s) s.SaveAsTargetDownload = value)
        End Sub

        ''' <summary>Alles ausser "LastSaved" ist der aktuelle Ordner, auch ein fehlender Wert aus
        ''' einer aelteren Einstellungsdatei.</summary>
        Public Shared Function NormalizeSaveAsFolderChoice(choice As String) As String
            Return If(String.Equals(choice, "LastSaved", StringComparison.Ordinal), "LastSaved", "Current")
        End Function

        ''' <summary>Merkt das Zieldateinamen-Muster. Leer ist ein gueltiger Wert (Originalname
        ''' behalten) und wird deshalb NICHT auf einen Standard zurueckgebogen - anders als beim
        ''' Stapel-Umbenennen, wo ohne Muster gar nichts passieren wuerde.</summary>
        Public Shared Sub SaveLastTargetNamePattern(pattern As String)
            Update(Sub(s) s.LastTargetNamePattern = NormalizeTargetNamePattern(pattern))
        End Sub

        ''' <summary>Merkt die Stellung der Schalter "Uebernehmen" (ohne EXIF, siehe
        ''' LastTakeOverRating).</summary>
        Public Shared Sub SaveLastTakeOver(rating As Boolean, favorite As Boolean, colorLabel As Boolean, keywords As Boolean,
                                           description As Boolean, copyright As Boolean, place As Boolean,
                                           pickState As Boolean)
            Update(Sub(s)
                       s.LastTakeOverRating = rating
                       s.LastTakeOverFavorite = favorite
                       s.LastTakeOverColorLabel = colorLabel
                       s.LastTakeOverKeywords = keywords
                       s.LastTakeOverDescription = description
                       s.LastTakeOverCopyright = copyright
                       s.LastTakeOverPlace = place
                       s.LastTakeOverPickState = pickState
                   End Sub)
        End Sub

        Public Shared Sub SaveLastSaveAsNamePattern(pattern As String)
            Update(Sub(s) s.LastSaveAsNamePattern = NormalizeTargetNamePattern(pattern))
        End Sub

        ''' <summary>Die zuletzt gewaehlte Farbtiefe der Ausgabe; alles ausser 16 gilt als 8.</summary>
        Public Shared Sub SaveLastSaveBitDepth(bitDepth As Integer)
            Dim normalized = If(bitDepth = 16, 16, 8)
            If Load().LastSaveBitDepth = normalized Then Return
            Update(Sub(s) s.LastSaveBitDepth = normalized)
        End Sub

        ''' <summary>Das Haekchen fuer die Dateinamen im Collage-Dialog.</summary>
        Public Shared Sub SaveLastCollageShowFileNames(showFileNames As Boolean)
            If Load().LastCollageShowFileNames = showFileNames Then Return
            Update(Sub(s) s.LastCollageShowFileNames = showFileNames)
        End Sub

        Public Shared Function NormalizeTargetNamePattern(value As String) As String
            Return If(value, "").Trim()
        End Function

        Public Shared Sub SaveCopiedAdjustments(recipeJson As String)
            Update(Sub(s) s.CopiedAdjustments = If(recipeJson, "").Trim())
        End Sub

        Public Shared Sub SaveLastBatchRenameSettings(pattern As String, start As Integer, stepValue As Integer)
            Update(Sub(s)
                       s.LastBatchRenamePattern = NormalizeBatchRenamePattern(pattern)
                       s.LastBatchRenameStart = NormalizeBatchRenameStart(start)
                       s.LastBatchRenameStep = NormalizeBatchRenameStep(stepValue)
                   End Sub)
        End Sub

        ''' <summary>Merkt sich die aktiven Sektionen des "Exportieren nach"-Dialogs.</summary>
        Public Shared Sub SaveExportToSections(useFilter As Boolean, useWatermark As Boolean, useResize As Boolean,
                                               watermarkKeepSize As Boolean, useCrop As Boolean, cropAspect As String)
            Update(Sub(s)
                       s.ExportToUseFilter = useFilter
                       s.ExportToUseWatermark = useWatermark
                       s.ExportToUseResize = useResize
                       s.ExportToWatermarkKeepSize = watermarkKeepSize
                       s.ExportToUseCrop = useCrop
                       s.ExportToCropAspect = If(cropAspect, "")
                   End Sub)
        End Sub

        Public Shared Sub SaveLastBatchRenamePattern(value As String)
            Dim settings = Load()
            SaveLastBatchRenameSettings(value, settings.LastBatchRenameStart, settings.LastBatchRenameStep)
        End Sub

        Public Shared Sub SaveLastBatchResizeSettings(width As Integer, height As Integer, scalePercent As Integer, lockAspect As Boolean, interpolation As ResizeInterpolationMode, noUpscale As Boolean,
                                                      longEdge As Boolean, rotateBox As Boolean)
            Update(Sub(s)
                       s.LastBatchResizeWidth = NormalizeBatchResizeDimension(width)
                       s.LastBatchResizeHeight = NormalizeBatchResizeDimension(height)
                       s.LastBatchResizeScalePercent = NormalizeBatchResizeScalePercent(scalePercent)
                       s.LastBatchResizeLockAspect = lockAspect
                       s.LastBatchResizeNoUpscale = noUpscale
                       s.LastBatchResizeInterpolation = interpolation.ToString()
                       s.LastBatchResizeLongEdge = longEdge
                       s.LastBatchResizeRotateBox = rotateBox
                   End Sub)
        End Sub

        Public Shared Sub SaveLastWatermarkPresetName(value As String)
            Update(Sub(s) s.LastWatermarkPresetName = NormalizePresetName(value))
        End Sub

        Public Shared Sub SaveViewerSlideshowIntervalSeconds(value As Integer)
            Update(Sub(s) s.ViewerSlideshowIntervalSeconds = NormalizeViewerSlideshowIntervalSeconds(value))
        End Sub

        Public Shared Sub SaveEditorInfoSidebarExpanded(value As Boolean)
            Update(Sub(s) s.EditorInfoSidebarExpanded = value)
        End Sub

        Public Shared Sub SaveBatchFilterOverwriteOriginals(value As Boolean)
            Update(Sub(s) s.BatchFilterOverwriteOriginals = value)
        End Sub

        Public Shared Sub SaveBatchDenoise(strength As Double, grain As Double)
            Update(Sub(s)
                       s.BatchDenoiseStrength = strength
                       s.BatchDenoiseGrain = grain
                   End Sub)
        End Sub

        Public Shared Sub SaveBatchWatermarkOverwriteOriginals(value As Boolean)
            Update(Sub(s) s.BatchWatermarkOverwriteOriginals = value)
        End Sub

        Public Shared Sub SaveBatchResizeOverwriteOriginals(value As Boolean)
            Update(Sub(s) s.BatchResizeOverwriteOriginals = value)
        End Sub

        ''' <summary>Die im Druckdialog zuletzt bestätigten Optionen. Sie gelten auch für das
        ''' Zielformat PDF in „Speichern unter"/„Konvertieren nach".</summary>
        Public Shared Sub SavePrintOptions(options As PrintOptions)
            If options Is Nothing Then Return
            Update(Sub(s)
                       s.PrintPageSize = options.PageSize
                       s.PrintLandscape = options.Landscape
                       s.PrintMarginMm = options.MarginMm
                       s.PrintFitMode = options.FitMode
                       s.PrintImagesPerPage = options.ImagesPerPage
                       s.PrintShowCaption = options.ShowCaption
                       s.PrintBorderless = options.Borderless
                   End Sub)
        End Sub

        Public Shared Sub SaveSetupAssistantDone(value As Boolean)
            Update(Sub(s) s.SetupAssistantDone = value)
        End Sub

        Public Shared Sub SaveEditorSnapMarginPercent(value As Integer)
            Update(Sub(s) s.EditorSnapMarginPercent = Math.Max(0, Math.Min(20, value)))
        End Sub

        Public Shared Sub SaveEditorLayersPanelExpanded(value As Boolean)
            Update(Sub(s) s.EditorLayersPanelExpanded = value)
        End Sub

        Public Shared Sub SaveEditorLayerThumbnails(value As Boolean)
            Update(Sub(s) s.EditorLayerThumbnails = value)
        End Sub

        Public Shared Sub SavePsdTextImport(value As String)
            Update(Sub(s) s.PsdTextImport = NormalizePsdTextImport(value))
        End Sub

        Public Shared Sub SaveGpuSpeedResult(key As String, value As String)
            If String.IsNullOrEmpty(key) Then Return
            Update(Sub(s)
                       If s.GpuSpeedResults Is Nothing Then s.GpuSpeedResults = New Dictionary(Of String, String)()
                       s.GpuSpeedResults(key) = If(value, "")
                   End Sub)
        End Sub

        Public Shared Sub SaveGpuProbeResult(deviceKey As String, result As String)
            If String.IsNullOrEmpty(deviceKey) Then Return
            Update(Sub(s)
                       If s.GpuProbeResults Is Nothing Then s.GpuProbeResults = New Dictionary(Of String, String)()
                       s.GpuProbeResults(deviceKey) = If(result, "")
                   End Sub)
        End Sub

        ''' <summary>Setzt das Profil eines Bildschirms; ein leerer Pfad nimmt es heraus.</summary>
        Public Shared Sub SaveDisplayProfile(screenKey As String, profilePath As String)
            If String.IsNullOrEmpty(screenKey) Then Return
            Update(Sub(s)
                       If s.DisplayProfiles Is Nothing Then s.DisplayProfiles = New Dictionary(Of String, String)(StringComparer.Ordinal)
                       If String.IsNullOrWhiteSpace(profilePath) Then
                           s.DisplayProfiles.Remove(screenKey)
                       Else
                           s.DisplayProfiles(screenKey) = profilePath
                       End If
                   End Sub)
        End Sub

        Public Shared Sub SaveHiddenExtensions(value As String)
            Update(Sub(s) s.HiddenExtensions = If(value, ""))
        End Sub

        Public Shared Sub SaveShownExtensions(value As String)
            Update(Sub(s) s.ShownExtensions = If(value, ""))
        End Sub

        Public Shared Sub SaveExtensionOrder(value As String)
            Update(Sub(s) s.ExtensionOrder = If(value, ""))
        End Sub

        ''' <summary>Setzt oder entfernt (<paramref name="sourcePath"/> leer) den Ursprung einer
        ''' Erweiterung. Immer ein NEUES Woerterbuch: das alte kann noch im Zwischenspeicher von
        ''' Load haengen, und ein Aendern an Ort und Stelle aenderte dort mit.</summary>
        Public Shared Sub SaveExtensionSource(id As String, sourcePath As String)
            If String.IsNullOrEmpty(id) Then Return
            Update(Sub(s)
                       Dim copy = New Dictionary(Of String, String)(If(s.ExtensionSources, New Dictionary(Of String, String)()), StringComparer.Ordinal)
                       If String.IsNullOrEmpty(sourcePath) Then copy.Remove(id) Else copy(id) = sourcePath
                       s.ExtensionSources = copy
                   End Sub)
        End Sub

        Public Shared Sub SaveEditorExpanderState(key As String, expanded As Boolean)
            If String.IsNullOrEmpty(key) Then Return
            Update(Sub(s)
                       If s.EditorExpanderStates Is Nothing Then s.EditorExpanderStates = New Dictionary(Of String, Boolean)()
                       s.EditorExpanderStates(key) = expanded
                   End Sub)
        End Sub

        Public Shared Sub SaveEditorCompactOpenGroup(key As String)
            Update(Sub(s) s.EditorCompactOpenGroup = If(key, ""))
        End Sub

        Public Shared Sub SaveEditorCompactExpanderState(key As String, expanded As Boolean)
            If String.IsNullOrEmpty(key) Then Return
            Update(Sub(s)
                       If s.EditorCompactExpanderStates Is Nothing Then s.EditorCompactExpanderStates = New Dictionary(Of String, Boolean)()
                       s.EditorCompactExpanderStates(key) = expanded
                   End Sub)
        End Sub

        Public Shared Sub SaveEditorShowComparison(value As Boolean)
            Update(Sub(s) s.EditorShowComparison = value)
        End Sub

        ''' <summary>Die beiden Leinwand-Haken des Ausrichtens in EINEM Zug schreiben: sie schliessen
        ''' sich aus, und zwei getrennte Schreibvorgaenge liessen zwischendurch einen Stand stehen,
        ''' den es in der Bedienung nicht gibt.</summary>
        Public Shared Sub SaveEditorStraightenCanvas(expandCanvas As Boolean, autoCrop As Boolean)
            Update(Sub(s)
                       s.EditorStraightenExpandCanvas = expandCanvas
                       s.EditorStraightenAutoCrop = autoCrop
                   End Sub)
        End Sub

        Public Shared Sub SaveEditorPerspectiveAutoFill(value As Boolean)
            Update(Sub(s) s.EditorPerspectiveAutoFill = value)
        End Sub

        Public Shared Sub SaveEditorShowRulers(value As Boolean)
            Update(Sub(s) s.EditorShowRulers = value)
        End Sub

        Public Shared Sub SaveEditorShowGrid(value As Boolean)
            Update(Sub(s) s.EditorShowGrid = value)
        End Sub

        Public Shared Sub SaveMainWindowMaximized(value As Boolean)
            ' Im Browser gehoert die Fenstergroesse dem Tab, siehe BrowserBridge.IsActive.
            If BrowserBridge.IsActive Then Return
            Update(Sub(s) s.MainWindowMaximized = value)
        End Sub

        Public Shared Sub SaveMainWindowPlacement(left As Integer, top As Integer, width As Double, height As Double)
            If BrowserBridge.IsActive Then Return
            Update(Sub(s)
                       s.MainWindowLeft = left
                       s.MainWindowTop = top
                       s.MainWindowWidth = NormalizeWindowDimension(width, s.MainWindowWidth)
                       s.MainWindowHeight = NormalizeWindowDimension(height, s.MainWindowHeight)
                   End Sub)
        End Sub
    End Class

End Namespace
