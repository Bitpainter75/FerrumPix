Imports System

Namespace Services

    ''' <summary>Womit ein Bild in der RAW-Stufe entrauscht ist: das VERFAHREN und die Fassung seines
    ''' Netzes. Zwei gleichberechtigte Verfahren, keine Reihenfolge: beide bleiben, der Nutzer waehlt
    ''' in den Einstellungen (AppSettings.PreferredRawDenoise), und das Rezept haelt fest, was fuer ein Bild
    ''' gilt.
    '''
    ''' TreeNet rechnet auf den linearen Daten NACH dem Demosaic, fuer jede RAW der RAW-Stufe
    ''' (DenoiseModelService.DenoiseLinear). Die eigenen Netze rechnen auf dem Mosaik VOR dem
    ''' Demosaic (DenoiseModelServiceMosaic.vb): eines fuer gewoehnliche Bayer-Sensoren, ein zweites
    ''' fuer Fujis X-Trans-Sensoren. Beide heissen in der Oberflaeche FerrumDenoise.
    '''
    ''' WELCHES NETZ, steht im Rezept als eigener Name ("mosaic" Bayer, "mosaic-xtrans" X-Trans) samt
    ''' Netzfassung; die Fassungen zaehlen je Netz fuer sich. Ein Rezept sagt so ohne die Datei, welche
    ''' Modelldatei gilt, und eine Fassung der Anwendung, die das X-Trans-Netz nicht kennt, haelt das Modell
    ''' fuer fehlend statt still ein anderes zu nehmen. In der Einstellung steht nur "mosaic": sie meint
    ''' FerrumDenoise, und das Netz folgt aus dem Sensor (ImageAdjustments.ModelDenoiseMethodForNewRecipe).
    '''
    ''' Der leere Wert (Nothing) ist TreeNet: so liest sich ein Rezept aus der Zeit, als es nur dieses
    ''' gab.</summary>
    Public Structure RawDenoiseMethod
        Implements IEquatable(Of RawDenoiseMethod)

        ''' <summary>Der Name des Netzes auf dem Bayer-Mosaik in Rezept und Einstellung. In der
        ''' Einstellung steht er fuer FerrumDenoise ueberhaupt, auch fuer X-Trans.</summary>
        Public Const MosaicName As String = "mosaic"
        ''' <summary>Der Name des Netzes auf dem X-Trans-Mosaik im Rezept. In der Einstellung kommt er nicht
        ''' vor.</summary>
        Public Const MosaicXTransName As String = "mosaic-xtrans"
        ''' <summary>Der Name von TreeNet in der Einstellung. Im Rezept steht er als leerer Text.</summary>
        Public Const TreeNetName As String = "treenet"

        ''' <summary>Die Netzfassung, die ein neu eingeschaltetes Entrauschen auf dem Mosaik bekommt. Ein
        ''' neu trainiertes Netz mit anderem Aussehen zaehlt sie hoch und bekommt in
        ''' <see cref="ModelKey"/> einen eigenen Schluessel; gespeicherte Bilder behalten ihres.</summary>
        Public Const CurrentMosaicNetwork As Integer = 1
        ''' <summary>Dasselbe fuer das Netz auf dem X-Trans-Mosaik, unabhaengig von dem fuer Bayer.</summary>
        Public Const CurrentMosaicXTransNetwork As Integer = 1

        Private ReadOnly _name As String
        Private ReadOnly _network As Integer

        ''' <param name="name">Wie im Rezept: leer oder <see cref="TreeNetName"/> fuer TreeNet.</param>
        Public Sub New(name As String, network As Integer)
            _name = If(name, "").Trim().ToLowerInvariant()
            If String.Equals(_name, TreeNetName, StringComparison.Ordinal) Then _name = ""
            _network = If(_name.Length = 0, 0, network)
        End Sub

        ' Die Beschriftungen in der Auswahlliste der Einstellungen. Deutsche WERTE, uebersetzt erst bei der Anzeige
        ' (TranslateConverter); an ihnen haengt die Zuordnung.
        Private Const MosaicLabel As String = "FerrumDenoise (schneller, für Bayer- und X-Trans-Sensoren)"
        Private Const TreeNetLabel As String = "TreeNet"

        ''' <summary>Die Eintraege der Auswahlliste, das neuere Verfahren zuerst.</summary>
        Public Shared ReadOnly Property Labels As String() = New String() {MosaicLabel, TreeNetLabel}

        Public ReadOnly Property Label As String
            Get
                Return If(IsTreeNet, TreeNetLabel, MosaicLabel)
            End Get
        End Property

        Public Shared Function FromLabel(label As String) As RawDenoiseMethod
            Return If(String.Equals(label, TreeNetLabel, StringComparison.Ordinal), TreeNet, Mosaic)
        End Function

        Public Shared ReadOnly Property TreeNet As RawDenoiseMethod
            Get
                Return Nothing
            End Get
        End Property

        ''' <summary>Das Netz auf dem Bayer-Mosaik in der aktuellen Fassung.</summary>
        Public Shared ReadOnly Property Mosaic As RawDenoiseMethod
            Get
                Return New RawDenoiseMethod(MosaicName, CurrentMosaicNetwork)
            End Get
        End Property

        ''' <summary>Das Netz auf dem X-Trans-Mosaik in der aktuellen Fassung.</summary>
        Public Shared ReadOnly Property MosaicXTrans As RawDenoiseMethod
            Get
                Return New RawDenoiseMethod(MosaicXTransName, CurrentMosaicXTransNetwork)
            End Get
        End Property

        ''' <summary>Der Name, wie er im Rezept steht; leer fuer TreeNet.</summary>
        Public ReadOnly Property Name As String
            Get
                Return If(_name, "")
            End Get
        End Property

        Public ReadOnly Property Network As Integer
            Get
                Return _network
            End Get
        End Property

        Public ReadOnly Property IsTreeNet As Boolean
            Get
                Return Name.Length = 0
            End Get
        End Property

        ''' <summary>Rechnet ein eigenes Netz auf dem Mosaik, gleich ob Bayer oder X-Trans?</summary>
        Public ReadOnly Property IsMosaic As Boolean
            Get
                Return String.Equals(Name, MosaicName, StringComparison.Ordinal) OrElse IsXTrans
            End Get
        End Property

        ''' <summary>Das Netz auf dem X-Trans-Mosaik?</summary>
        Public ReadOnly Property IsXTrans As Boolean
            Get
                Return String.Equals(Name, MosaicXTransName, StringComparison.Ordinal)
            End Get
        End Property

        ''' <summary>Der Schluessel der Modelldatei (AiModelService.KnownEntries). Leer fuer ein
        ''' Verfahren oder eine Netzfassung aus einer neueren Version von FerrumPix: dann gilt das Modell
        ''' als fehlend, und es wird nie still ein anderes genommen.</summary>
        Public ReadOnly Property ModelKey As String
            Get
                If IsTreeNet Then Return DenoiseModelService.ModelFile
                If IsXTrans Then Return If(_network = 1, DenoiseModelService.MosaicXTransModelFile, "")
                If IsMosaic AndAlso _network = 1 Then Return DenoiseModelService.MosaicModelFile
                Return ""
            End Get
        End Property

        ''' <summary>Fuer die Schluessel der Zwischenspeicher; leer fuer TreeNet, damit dessen Schluessel
        ''' so bleiben wie vor der Wahl.</summary>
        Public ReadOnly Property KeyText As String
            Get
                If IsTreeNet Then Return ""
                Return Name & _network.ToString(Globalization.CultureInfo.InvariantCulture)
            End Get
        End Property

        Public Overloads Function Equals(other As RawDenoiseMethod) As Boolean Implements IEquatable(Of RawDenoiseMethod).Equals
            Return _network = other._network AndAlso String.Equals(Name, other.Name, StringComparison.Ordinal)
        End Function

        Public Overrides Function Equals(obj As Object) As Boolean
            Return TypeOf obj Is RawDenoiseMethod AndAlso Equals(DirectCast(obj, RawDenoiseMethod))
        End Function

        Public Overrides Function GetHashCode() As Integer
            Return HashCode.Combine(Name, _network)
        End Function

        Public Shared Operator =(left As RawDenoiseMethod, right As RawDenoiseMethod) As Boolean
            Return left.Equals(right)
        End Operator

        Public Shared Operator <>(left As RawDenoiseMethod, right As RawDenoiseMethod) As Boolean
            Return Not left.Equals(right)
        End Operator

        Public Overrides Function ToString() As String
            Return If(IsTreeNet, TreeNetName, KeyText)
        End Function

    End Structure

End Namespace
