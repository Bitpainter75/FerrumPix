Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports FerrumPix.ViewModels

Namespace Services

    ''' <summary>
    ''' Das einzelne Umbenennen (Galerie, Betrachter, Editor, mobile Seite): Datei, Begleitdateien und
    ''' Katalogzeilen, unter demselben Journal wie das Verschieben (<see cref="FileTransferJournal"/>).
    '''
    ''' MEHRERE DATEIEN, die zusammen heissen muessen (RAW und JPEG, Bild und Film eines Live Photos): das
    ''' Journal der ersten nennt die uebrigen, und das der naechsten steht, bevor das der vorigen geleert
    ''' wird. Endet das Programm dazwischen, benennt der naechste Start den Rest um.
    ''' </summary>
    Friend NotInheritable Class FileRename

        Friend NotInheritable Class Item
            Public Property Source As String = ""
            Public Property Target As String = ""
            ''' <summary>Bleibt sie liegen, steht sie in der Rueckgabe, statt den Vorgang scheitern zu
            ''' lassen.</summary>
            Public Property MayStay As Boolean
        End Class

        Private Sub New()
        End Sub

        ''' <summary>Benennt der Reihe nach um. Das Prozessende haelt der Aufrufer auf
        ''' (<see cref="GpuShutdownService.TryEnter"/>). Zurueck kommt, was liegen blieb.</summary>
        ''' <param name="continuing">Eine Datei der Gruppe traegt ihren neuen Namen schon.</param>
        Friend Shared Function Run(items As IEnumerable(Of Item), Optional continuing As Boolean = False) As List(Of String)
            Dim left As New List(Of String)()
            Dim files = items.Where(Function(i) Not String.Equals(i.Source, i.Target, StringComparison.Ordinal)).ToList()
            Dim journal As FileTransferJournal = Nothing
            Dim started = continuing
            Try
                For index = 0 To files.Count - 1
                    Dim item = files(index)
                    Dim following = files.Skip(index + 1).ToList()
                    Try
                        If item.MayStay Then GalleryViewModel.ThrowIfTargetSidecarConflict(item.Source, item.Target, replaceConfirmed:=False)
                        If journal Is Nothing Then journal = FileTransferJournal.Begin(item.Source, item.Target, True, following, mustFinish:=started)
                        ' Bis die Ordnerregeln nachgezogen sind, gelten sie an beiden Namen.
                        Using guard = UserAccountService.GuardFolderMove(item.Source, item.Target),
                              moving = CatalogFileBatch.HoldMoving(item.Source)
                            CaseOnlyRename.Rename(item.Source, item.Target)
                            started = True
                            If Not journal.Data.IsFolder Then
                                left.AddRange(RawSidecarService.AccompanyMove(item.Source, item.Target))
                                journal.NoteCompanionsDone()
                            End If
                            ' Katalog und Kacheln haengen am Pfad.
                            LibraryService.Instance.MoveEverythingForPath(item.Source, item.Target)
                        End Using
                        Dim done = journal
                        journal = Nothing
                        If following.Count > 0 Then journal = TryBeginNext(following)
                        done.Complete()
                        done.Dispose()
                    Catch ex As Exception When item.MayStay
                        ' Die uebrigen SIND umbenannt: kein Fehlschlag, sondern ein Hinweis.
                        DiagnosticLogService.LogException("Rename.Partner", ex)
                        left.Add(item.Source)
                        journal?.Dispose()
                        journal = Nothing
                    End Try
                Next
            Finally
                journal?.Dispose()
            End Try
            Return left
        End Function

        ''' <summary>Laesst es sich jetzt nicht festhalten, versucht es die naechste Datei selbst noch einmal
        ''' und meldet den Fehler als ihren.</summary>
        Private Shared Function TryBeginNext(following As List(Of Item)) As FileTransferJournal
            Try
                Return FileTransferJournal.Begin(following(0).Source, following(0).Target, True, following.Skip(1), mustFinish:=True)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
