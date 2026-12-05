Imports System
Imports System.Collections.Generic
Imports System.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Vorwaermen fuer den Editor aus der Galerie (Einstellung WarmEditorFromGallery, ab
    ''' Werk an). Derselbe Weg wie im Betrachter (EditorRawWarm): bleibt eine RAW allein markiert
    ''' stehen, fuellt LibRaw im Hintergrund den 16-Bit-Zwischenspeicher, und der Editor spart beim
    ''' Oeffnen den LibRaw-Lauf.
    '''
    ''' WARUM DIE MARKIERUNG und nicht das Bild unter dem Zeiger: jeder Weg aus der Galerie in den
    ''' Editor geht ueber eine Markierung (Kontextmenue, Fussmenue, ENTER, Doppelklick mit der
    ''' Einstellung "Editor"), und sie ist eine bewusste Wahl. Unter dem Zeiger steht dagegen fast
    ''' immer irgendeine Kachel, auch beim Rollen und Lesen; das hiesse staendig entwickeln und den
    ''' Zwischenspeicher (er haelt ein Bild) staendig umwerfen. Der Stift auf der Kachel markiert erst
    ''' beim Klick, dort greift der sofortige Decode beim Oeffnen.
    '''
    ''' WARUM 700 MS: laenger als ein Doppelklick, damit ein Doppelklick in den Betrachter (ab Werk)
    ''' keinen Decode anwirft, der dessen eigenem im Weg stuende, und laenger als die 300 ms, nach
    ''' denen die Info-Leiste ihr Analysebild rechnet. Kuerzer als die 1,5 s des Betrachters: dort ist
    ''' Stehenbleiben Blaettern, hier ist eine markierte RAW meist der Schritt vor dem Oeffnen.
    '''
    ''' Abgebrochen wird bei jedem Wechsel der Auswahl (auch mitten in LibRaw) und sobald ein echter
    ''' Auftrag an der Schleuse wartet, ausser dem Editor, der genau diese Datei oeffnet. Nur eine
    ''' einzelne markierte, lokal vorhandene RAW: kein Serverbild (es gibt keine Datei, und erst
    ''' herunterzuladen waere kein Vorwaermen), kein Bild auf einem nicht erreichbaren Laufwerk.
    ''' Speicher: der Zwischenspeicher ist ein einziger Platz (6 Byte je Bildpunkt), den der Editor
    ''' beim Oeffnen ohnehin fuellt; das Vorwaermen belegt keinen zweiten.</summary>
    Partial Public Class GalleryViewModel

        Friend Const EditorWarmDwellMs As Integer = 700

        ''' Jeder Wechsel der Auswahl zaehlt hoch und ueberholt damit einen laufenden Auftrag.
        Private _editorWarmToken As Integer
        ''' Steht die Galerie vorne (SetViewActive)? Nur dann beginnt ein Auftrag.
        Private _isViewActiveForWarm As Boolean = True

        ''' Die Datei des letzten Auftrags, Nothing ohne Auftrag.
        Private _editorWarmPath As String

        ''' <summary>Nach jedem Wechsel der Auswahl (UpdateInfoPanelTarget). Dieselbe Stelle laeuft
        ''' auch nach dem Schreiben von Metadaten an die markierten Bilder; bleibt die Datei dieselbe,
        ''' laeuft der Auftrag ungestoert weiter, statt abzubrechen und von vorn zu beginnen.</summary>
        Private Sub ScheduleEditorWarm(targets As IList(Of ImageItem))
            Dim path = EditorWarmPathFor(targets)
            If String.Equals(path, _editorWarmPath, PathIdentity.Comparison) Then Return
            _editorWarmPath = path
            Dim token = Interlocked.Increment(_editorWarmToken)
            If path Is Nothing Then Return
            Dim ignored = EditorRawWarm.WarmAfterDwellAsync(path, EditorWarmDwellMs,
                Function() token = Volatile.Read(_editorWarmToken),
                yieldToWaiting:=True, logSource:="Gallery.EditorWarm",
                mayStart:=Function() _isViewActiveForWarm AndAlso AppSettingsService.Load().WarmEditorFromGallery)
        End Sub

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
