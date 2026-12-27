Imports System
Imports System.Collections.Generic
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Vorwaermen fuer den Editor aus der Galerie (Einstellung WarmEditorFromGallery, ab
    ''' Werk an). Derselbe Weg wie im Betrachter (EditorRawWarm): bleibt eine RAW allein markiert
    ''' stehen, entwickelt der Hintergrund sie bis zum fertigen Arbeitsbild, und der Editor findet es
    ''' beim Oeffnen vor, oder wenigstens den Teil, der bis dahin fertig ist.
    '''
    ''' WARUM DIE MARKIERUNG und nicht das Bild unter dem Zeiger: jeder Weg aus der Galerie in den
    ''' Editor geht ueber eine Markierung (Kontextmenue, Fussmenue, ENTER, Doppelklick mit der
    ''' Einstellung "Editor"), und sie ist eine bewusste Wahl. Unter dem Zeiger steht dagegen fast
    ''' immer irgendeine Kachel, auch beim Rollen und Lesen; das hiesse staendig entwickeln und den
    ''' Zwischenspeicher (er haelt ein Bild) staendig umwerfen. Der Stift auf der Kachel markiert erst
    ''' beim Klick, dort greift der sofortige Decode beim Oeffnen.
    '''
    ''' WARUM 350 MS: zwischen Markieren und Oeffnen vergeht meist weniger als eine Sekunde (im
    ''' Protokoll lagen 54 von 73 Oeffnungen vor dem Ablauf der frueheren 700 ms, das Vorentwickeln
    ''' begann dort nie). Laenger als ein ueblicher Doppelklick, damit der in den Betrachter keinen
    ''' Decode anwirft. Die Info-Leiste geht vor: solange sie das markierte Bild noch liest oder ihr
    ''' Analysebild rechnet, wartet der Beginn, hoechstens bis 700 ms. Bei Sensoren mit X-Trans-Muster
    ''' laesst sich LibRaw beim Entwickeln sonst erst nach bis zu 1,7 s abbrechen, so lange bliebe die
    ''' Leiste leer. Schnelles Durchgehen mit den Pfeiltasten beginnt nichts.
    ''' AUF NETZFREIGABEN 700 MS: dort liest jeder Beginn die ganze Datei ueber das Netz.
    '''
    ''' Abgebrochen wird bei jedem Wechsel der Auswahl (auch mitten in LibRaw) und sobald ein echter
    ''' Auftrag an der Schleuse wartet, ausser dem Editor, der genau diese Datei oeffnet. Nur eine
    ''' einzelne markierte, lokal vorhandene RAW: kein Serverbild (es gibt keine Datei, und erst
    ''' herunterzuladen waere kein Vorwaermen), kein Bild auf einem nicht erreichbaren Laufwerk.
    ''' Speicher: die Zwischenspeicher sind je ein einziger Platz, den der Editor beim Oeffnen ohnehin
    ''' fuellt; das Vorwaermen belegt keinen zweiten. Das fertige Bild entsteht nur bei reichlich
    ''' freiem Arbeitsspeicher.</summary>
    Partial Public Class GalleryViewModel

        Friend Const EditorWarmDwellMs As Integer = 350
        ''' Die Wartezeit fuer eine Datei, die nicht sicher auf einem Laufwerk dieses Rechners liegt.
        Friend Const EditorWarmNetworkDwellMs As Integer = 700

        ''' Jeder Wechsel der Auswahl zaehlt hoch und ueberholt damit einen laufenden Auftrag.
        Private _editorWarmToken As Integer
        ''' Steht die Galerie vorne (SetViewActive)? Nur dann beginnt ein Auftrag.
        Private _isViewActiveForWarm As Boolean = True

        ''' Die Datei des letzten Auftrags, Nothing ohne Auftrag.
        Private _editorWarmPath As String
        ''' Soll dieser Auftrag auch das fertige Arbeitsbild entwickeln (nur fuer das Original)?
        Private _editorWarmFinishes As Boolean

        ''' <summary>Nach jedem Wechsel der Auswahl (UpdateInfoPanelTarget). Dieselbe Stelle laeuft
        ''' auch nach dem Schreiben von Metadaten an die markierten Bilder; bleibt die Datei dieselbe,
        ''' laeuft der Auftrag ungestoert weiter, statt abzubrechen und von vorn zu beginnen.</summary>
        Private Sub ScheduleEditorWarm(targets As IList(Of ImageItem))
            Dim path = EditorWarmPathFor(targets)
            ' Original und zusaetzliche Variante teilen sich die Datei, aber nicht das Arbeitsbild.
            Dim finishPicture = path IsNot Nothing AndAlso Not VariantKey.IsVariant(targets(0).ItemPath)
            If String.Equals(path, _editorWarmPath, PathIdentity.Comparison) AndAlso finishPicture = _editorWarmFinishes Then Return
            _editorWarmPath = path
            _editorWarmFinishes = finishPicture
            Dim token = Interlocked.Increment(_editorWarmToken)
            If path Is Nothing Then Return
            Dim ignored = WarmSelectedAsync(path, token, finishPicture)
        End Sub

        Private Async Function WarmSelectedAsync(path As String, token As Integer, finishPicture As Boolean) As Task
            ' Die Art des Laufwerks im Hintergrund: die Frage geht ans Dateisystem.
            Dim dwell = Await Task.Run(Function() EditorWarmDwellFor(path))
            Await EditorRawWarm.WarmAfterDwellAsync(path, dwell,
                Function() token = Volatile.Read(_editorWarmToken),
                yieldToWaiting:=True, logSource:="Gallery.EditorWarm",
                mayStart:=Function() _isViewActiveForWarm AndAlso AppSettingsService.Load().WarmEditorFromGallery,
                waitFor:=Function() InfoPanel.IsLoadingInBackground, maxDwellMs:=EditorWarmNetworkDwellMs,
                finishPicture:=finishPicture)
        End Function

        ''' <summary>Die Wartezeit fuer diese Datei. Laesst sich die Art des Laufwerks nicht
        ''' bestimmen, gilt die lange.</summary>
        Friend Shared Function EditorWarmDwellFor(path As String) As Integer
            Try
                If path.StartsWith("\\", StringComparison.Ordinal) Then Return EditorWarmNetworkDwellMs
                Dim folder = If(OperatingSystem.IsWindows(), IO.Path.GetPathRoot(path), IO.Path.GetDirectoryName(path))
                Select Case New IO.DriveInfo(folder).DriveType
                    Case IO.DriveType.Fixed, IO.DriveType.Removable, IO.DriveType.Ram
                        Return EditorWarmDwellMs
                End Select
            Catch
            End Try
            Return EditorWarmNetworkDwellMs
        End Function

        ''' <summary>Die Datei, die fuer diese Auswahl vorgewaermt wird, oder Nothing.</summary>
        Private Shared Function EditorWarmPathFor(targets As IList(Of ImageItem)) As String
            If targets Is Nothing OrElse targets.Count <> 1 Then Return Nothing
            If Not AppSettingsService.Load().WarmEditorFromGallery Then Return Nothing
            Dim item = targets(0)
            If item Is Nothing OrElse Not item.IsImage OrElse Not item.CanEditFile OrElse
               item.IsOffline OrElse item.IsRemoteAsset Then Return Nothing
            ' Eine zusaetzliche Variante entwickelt dieselbe Datei.
            Dim path = VariantKey.FileOf(item.ItemPath)
            If String.IsNullOrEmpty(path) OrElse Not RawPreviewService.IsSupportedRaw(path) Then Return Nothing
            If OfflineVolumes.IsUnreachable(path) Then Return Nothing
            Return path
        End Function

    End Class

End Namespace
