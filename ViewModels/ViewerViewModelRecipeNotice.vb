Option Strict On
Option Explicit On

Imports System.Runtime.CompilerServices
Imports Avalonia.Media.Imaging
Imports FerrumPix.Services
Imports ReactiveUI

' Der Hinweis in der Fussleiste, wenn neben dem gezeigten Bild eine Bearbeitung liegt, die sich nicht
' lesen laesst: das Bild steht dann ohne sie da, und ohne ein Wort hielte man sie fuer verloren.
'
' DER VERMERK HAENGT AM BILD (Bitmap), nicht am Pfad. So kommt er auch mit, wenn das Bild vorab
' entwickelt wurde (Nachbarbilder, Diashow), und er geht mit ihm, sobald ein anderes gezeigt wird. Ob
' beim Rechnen ein Lesen scheiterte, sagt der Zaehler des Fadens (RawSidecarService.UnreadableReads);
' ein lesbares Bild kostet keinen Zugriff mehr.
'
' Er steht im RECHTEN Teil der Fussleiste neben FocusPointNotice und verdraengt weder Bildgroesse noch
' Meldungen (StatusInfo). Im Vergleich ist das Einzelbild ausgeblendet, dort schweigt er; Vollbild und
' Diashow verdecken die Fussleiste ganz.
Namespace ViewModels

    Partial Public Class ViewerViewModel

        Private NotInheritable Class UnreadableRecipeMark
            Public IsFromNewerVersion As Boolean
        End Class

        Private Shared ReadOnly ShownWithoutRecipe As New ConditionalWeakTable(Of Bitmap, UnreadableRecipeMark)()

        ''' <summary>Vermerkt am fertigen Bild, dass seit <paramref name="readsBefore"/> eine
        ''' Begleitdatei nicht lesbar war. Auf dem Faden des Decodes zu rufen.</summary>
        Private Shared Sub MarkIfRecipeUnreadable(shown As Bitmap, recipeKey As String, readsBefore As Integer)
            If shown Is Nothing OrElse RawSidecarService.UnreadableReads = readsBefore Then Return
            ShownWithoutRecipe.AddOrUpdate(shown, New UnreadableRecipeMark With {
                .IsFromNewerVersion = RawSidecarService.IsFromNewerVersion(recipeKey)})
        End Sub

        Private Shared Function LacksUnreadableRecipe(shown As Bitmap) As Boolean
            Dim mark As UnreadableRecipeMark = Nothing
            Return shown IsNot Nothing AndAlso ShownWithoutRecipe.TryGetValue(shown, mark)
        End Function

        ''' <summary>Der Vermerk des gezeigten Bildes, Nothing ohne. Der Grund fehlender Fokusfelder
        ''' geht vor: er ist die Antwort auf einen Druck des Nutzers und steht nur kurz da.</summary>
        Private Function CurrentRecipeMark() As UnreadableRecipeMark
            Dim mark As UnreadableRecipeMark = Nothing
            If _isCompareMode OrElse _currentImage Is Nothing OrElse Not String.IsNullOrEmpty(_focusPointNotice) Then Return Nothing
            ShownWithoutRecipe.TryGetValue(_currentImage, mark)
            Return mark
        End Function

        ''' <summary>Der kurze Satz der Fussleiste, leer ohne Anlass.</summary>
        Public ReadOnly Property RecipeNotice As String
            Get
                Dim mark = CurrentRecipeMark()
                If mark Is Nothing Then Return ""
                If mark.IsFromNewerVersion Then Return LocalizationService.T("Ohne Bearbeitung angezeigt (aus neuerer Version)")
                Return LocalizationService.T("Ohne Bearbeitung angezeigt (nicht lesbar)")
            End Get
        End Property

        ''' <summary>Die ganze Erklaerung als Kurzhinweis dazu, mit den Saetzen des Editors.</summary>
        Public ReadOnly Property RecipeNoticeTip As String
            Get
                Dim mark = CurrentRecipeMark()
                If mark Is Nothing Then Return Nothing
                Dim name = IO.Path.GetFileName(_currentImagePath)
                If mark.IsFromNewerVersion Then
                    Return String.Format(LocalizationService.T("Die gespeicherte Bearbeitung zu {0} stammt aus einer neueren Version von FerrumPix. Das Bild öffnet ohne sie; die Datei mit der Bearbeitung bleibt erhalten und wird nicht überschrieben."), name)
                End If
                Return String.Format(LocalizationService.T("Die gespeicherte Bearbeitung zu {0} ließ sich nicht lesen. Das Bild öffnet ohne sie; die Datei mit der Bearbeitung bleibt erhalten und wird nicht überschrieben."), name)
            End Get
        End Property

        Private Sub RaiseRecipeNotice()
            Me.RaisePropertyChanged(NameOf(RecipeNotice))
            Me.RaisePropertyChanged(NameOf(RecipeNoticeTip))
        End Sub

        ''' <summary>Der Beobachter meldet die Begleitdatei des gezeigten Bildes. Steht es ohne seine
        ''' Bearbeitung da, wird es neu geladen: vielleicht ist sie jetzt lesbar. Sonst geschieht
        ''' nichts, das Bild bleibt wie bisher stehen.</summary>
        Private Sub NoteDiskSidecarChanged(path As String)
            If String.IsNullOrEmpty(path) OrElse String.IsNullOrEmpty(_currentImagePath) OrElse _isCropping OrElse
               Not LacksUnreadableRecipe(_currentImage) OrElse
               Not PathIdentity.AreSame(path, RawSidecarService.SidecarPathFor(_currentImagePath)) Then Return
            ' Die Bilddatei selbst ist dieselbe; ohne ihren Stempel laedt ReloadChangedFile trotzdem.
            _shownStampPath = ""
            ScheduleDiskReload()
        End Sub
    End Class
End Namespace
