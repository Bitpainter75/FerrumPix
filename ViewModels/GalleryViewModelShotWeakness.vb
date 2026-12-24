Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports Avalonia.Threading
Imports FerrumPix.Models
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Was in einer Serie gegen eine Aufnahme spricht: geschlossene Augen, sonst die
    ''' geringere Schaerfe, immer gegen die fuehrende gehalten. Gemessen wird neben der Schaerfe im
    ''' selben Hintergrundlauf (RunSharpnessWorker).</summary>
    Partial Public Class GalleryViewModel

        ''' <summary>Wird diese Serie Aufnahme gegen Aufnahme beurteilt? Eine Belichtungsreihe nicht:
        ''' ihre Stufen gehoeren zusammen, keine ist die schlechtere.</summary>
        Private Shared Function IsJudged(stack As ImageStack) As Boolean
            Return stack IsNot Nothing AndAlso stack.IsBurst AndAlso Not stack.HasExposureBracket
        End Function

        ''' <summary>Fehlt dieser Aufnahme noch die Messung der Augen? Ohne das Modell nie; dann zaehlt
        ''' allein die Schaerfe.</summary>
        Private Shared Function NeedsEyes(stack As ImageStack, item As ImageItem) As Boolean
            Return item.Eyes Is Nothing AndAlso IsJudged(stack) AndAlso EyeStateService.Available
        End Function

        ''' <summary>Je Aufnahme der Serie, ob jemand die Augen zu hat. Nothing ohne das Modell oder
        ''' solange eine Messung fehlt.</summary>
        Private Shared Function StackEyesClosed(stack As ImageStack) As Boolean()
            If Not IsJudged(stack) OrElse Not EyeStateService.Available Then Return Nothing
            If stack.Shots.Any(Function(s) s.Primary.Eyes Is Nothing) Then Return Nothing
            Return SeriesJudgementService.ClosedEyes(stack.Shots.Select(Function(s) s.Primary.Eyes).ToList())
        End Function

        ''' <summary>Die fuehrende Aufnahme: Behaltenes vor Unmarkiertem vor Verworfenem, darin die
        ''' schaerfste, auf der niemand die Augen zu hat. Fehlt noch eine Messung, steht die erste der
        ''' besten Gruppe vorn, sonst wechselte die Kachel zweimal.</summary>
        Private Shared Sub ChooseStackLead(stack As ImageStack)
            Dim waiting = stack.Shots.Any(Function(s) NeedsEyes(stack, s.Primary))
            ImageStackService.ChooseLead(stack, Function(i) If(waiting, Nothing, i.Sharpness), StackEyesClosed(stack))
        End Sub

        Private Sub OnEyesMeasured(item As ImageItem, reading As EyeReading)
            _sharpnessQueued.Remove(item)
            ' Eine Aufnahme ohne Ergebnis zaehlt als gemessen, aber unbekannt: sonst wartete die
            ' Serie ewig auf sie.
            item.Eyes = If(reading, EyeReading.Unknown)
            RefreshMeasuredStack(item.Stack)
        End Sub

        Private Shared Sub ApplyStackWeaknesses(stack As ImageStack)
            For Each file In stack.AllFiles()
                file.ShotWeakness = ShotWeakness.None
            Next
            If Not IsJudged(stack) Then Return
            If stack.Shots.Any(Function(s) Not s.Primary.Sharpness.HasValue OrElse NeedsEyes(stack, s.Primary)) Then Return
            Dim closed = If(StackEyesClosed(stack), New Boolean(stack.Shots.Count - 1) {})
            Dim weaknesses = SeriesJudgementService.Weaknesses(
                stack.Shots.Select(Function(s) s.Primary.Sharpness.Value).ToList(), closed, stack.Shots.IndexOf(stack.LeadShot))
            For i = 0 To stack.Shots.Count - 1
                For Each file In stack.Shots(i).Files
                    file.ShotWeakness = weaknesses(i)
                Next
            Next
        End Sub

        ' ── Aehnliche Bilder ────────────────────────────────────────────────────
        '
        ' Dort nur die Augen. "Weicher" gilt fuer Aufnahmen desselben Motivs kurz nacheinander; die
        ' Gruppen hier koennen Tage auseinander liegen und anders ausgeschnitten sein.

        ''' <summary>Gehoert auf einen Hintergrundfaden. Was schon gemessen ist, kommt aus der
        ''' Ablage.</summary>
        Private Shared Sub MeasureSimilarEyes(members As List(Of ImageItem), isCurrent As Func(Of Boolean))
            If Not EyeStateService.Available Then Return
            For Each item In members
                If Not isCurrent() Then Return
                If item.Eyes IsNot Nothing Then Continue For
                Dim current = item
                Dim reading = If(EyeStateService.Measure(item.FilePath), EyeReading.Unknown)
                Dispatcher.UIThread.Post(Sub() current.Eyes = reading)
            Next
        End Sub

        Private Shared Sub MarkClosedEyes(group As List(Of ImageItem))
            If group.Any(Function(i) i.Eyes Is Nothing) Then Return
            Dim closed = SeriesJudgementService.ClosedEyes(group.Select(Function(i) i.Eyes).ToList())
            For i = 0 To group.Count - 1
                group(i).ShotWeakness = If(closed(i), ShotWeakness.EyesClosed, ShotWeakness.None)
            Next
        End Sub

    End Class

End Namespace
