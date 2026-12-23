Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>Aufnahmen, die ein Lauf schon gelesen hat und gleich noch einmal braucht: die Automatik
    ''' des Entrauschens (MergeDenoise.PlanForHdr) liest die ganze Reihe voll, behaelt davon nur einen
    ''' Ausschnitt, und das Zusammenfuegen las danach dieselben Dateien ein zweites Mal.
    '''
    ''' NUR BEI REICHLICH SPEICHER: aufgehoben wird eine Aufnahme nur, wenn danach noch der volle Bedarf
    ''' des Laufs frei ist (HdrMergeService.BytesPerPixel). Sonst, und wenn der freie Speicher nicht
    ''' bekannt ist, wird sie wie ohne diese Klasse noch einmal gelesen; das Ergebnis ist in beiden
    ''' Faellen dasselbe. Gehoert genau einem Lauf, der sie am Ende freigibt.</summary>
    Public NotInheritable Class MergeFrameStore
        Implements IDisposable

        Private ReadOnly _frames As New Dictionary(Of String, LinearDngImage)(StringComparer.Ordinal)

        ''' <summary>Ersetzt fuer die Pruefung die Frage nach dem freien Speicher (Byte).</summary>
        Friend Property AvailableBytesForChecks As Long?

        ''' <summary>Wie viele Aufnahmen gerade aufgehoben sind.</summary>
        Public ReadOnly Property Count As Integer
            Get
                SyncLock _frames
                    Return _frames.Count
                End SyncLock
            End Get
        End Property

        ''' <summary>Hebt eine voll gelesene, unveraenderte Aufnahme auf, wenn der Speicher reicht. Der
        ''' Aufrufer darf ihre Werte danach nicht mehr aendern.</summary>
        Public Sub Keep(path As String, image As LinearDngImage)
            If String.IsNullOrEmpty(path) OrElse image?.Pixels Is Nothing Then Return
            Dim available = If(AvailableBytesForChecks, AvailableMemoryService.AvailableBytes())
            If available < CLng(image.Width) * image.Height * HdrMergeService.BytesPerPixel Then Return
            SyncLock _frames
                _frames(path) = image
            End SyncLock
        End Sub

        ''' <summary>Gibt eine aufgehobene Aufnahme heraus, genau einmal: sie gehoert danach dem Aufrufer,
        ''' der sie auch aendern darf (Entrauschen). Nothing, wenn sie nicht aufgehoben ist.</summary>
        Public Function Take(path As String) As LinearDngImage
            Dim image As LinearDngImage = Nothing
            SyncLock _frames
                If path IsNot Nothing AndAlso _frames.TryGetValue(path, image) Then _frames.Remove(path)
            End SyncLock
            Return image
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            SyncLock _frames
                _frames.Clear()
            End SyncLock
        End Sub

    End Class

End Namespace
