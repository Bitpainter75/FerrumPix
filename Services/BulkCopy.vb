Imports System
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Kopien von Bildgroesse beim Oeffnen: auf mehreren Faeden und in ein Feld, das
    ''' vorher nicht mit Nullen beschrieben wird. Ein frisches Feld von 160 bis 360 MB kostete sonst
    ''' zwei Durchgaenge auf einem Kern, erst die Nullen und dann die Kopie. Beides ergibt Byte fuer
    ''' Byte dasselbe.</summary>
    Friend NotInheritable Class BulkCopy

        Private Sub New()
        End Sub

        ''' <summary>Stueckgroesse: klein genug, dass jeder Faden mehrere bekommt, gross genug, dass
        ''' die Aufteilung nicht zaehlt.</summary>
        Private Const ChunkBytes As Integer = 4 * 1024 * 1024
        ''' <summary>Mehr Faeden bringen beim reinen Kopieren nichts, die Grenze ist der
        ''' Speicherbus.</summary>
        Private Const MaxWorkers As Integer = 8

        ''' <summary>Der Speicher ab <paramref name="source"/> als eigenes Feld. Wirft wie jede
        ''' Anforderung OutOfMemoryException, wenn der Platz fehlt.</summary>
        Friend Shared Function ToArray(source As IntPtr, length As Integer) As Byte()
            Dim target = GC.AllocateUninitializedArray(Of Byte)(length)
            Dim chunks = CInt((CLng(length) + ChunkBytes - 1) \ ChunkBytes)
            If chunks <= 1 Then
                If length > 0 Then Marshal.Copy(source, target, 0, length)
                Return target
            End If
            Dim options = New ParallelOptions With {.MaxDegreeOfParallelism = Math.Max(1, Math.Min(MaxWorkers, Environment.ProcessorCount))}
            Parallel.For(0, chunks, options,
                Sub(chunk)
                    Dim start = chunk * ChunkBytes
                    Marshal.Copy(IntPtr.Add(source, start), target, start, Math.Min(ChunkBytes, length - start))
                End Sub)
            Return target
        End Function

    End Class

End Namespace
