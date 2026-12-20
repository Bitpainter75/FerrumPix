Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text

Namespace Services

    ''' <summary>Welche Ablage beiseitegelegt wurde, und wie.</summary>
    Public Enum SetAsideFileKind
        ''' <summary>Die Einstellungen liessen sich gar nicht lesen; es gelten die Vorgaben.</summary>
        SettingsWhole
        ''' <summary>Einzelne Felder der Einstellungen waren unlesbar und stehen auf der Vorgabe.</summary>
        SettingsPartial
        Favorites
        SearchLists
        Shares
    End Enum

    ''' <summary>Ein Hinweis auf eine beiseitegelegte Datei; der Text entsteht erst beim Zeigen,
    ''' in der dann geltenden Sprache.</summary>
    Public NotInheritable Class SetAsideFileNotice
        Public Property Kind As SetAsideFileKind
        ''' <summary>Wo die Sicherung liegt.</summary>
        Public Property BackupPath As String = ""
    End Class

    ''' <summary>
    ''' Sagt dem Nutzer EINMAL und sichtbar, dass eine unlesbare Ablage beiseitegelegt wurde, wo
    ''' die Sicherung liegt und dass die Vorgaben gelten. Vorher stand das nur im Diagnoseprotokoll,
    ''' das Beiseitelegen der Einstellungen nicht einmal dort.
    '''
    ''' <para>VERMERKT WIRD IM SPEICHER UND IN EINER DATEI im Ordner der Einstellungen. Die
    ''' Sicherung der Einstellungen entsteht oft erst beim Schreiben, und das geschieht auch beim
    ''' Beenden; ein Hinweis nur im Speicher ginge dann mit dem Prozess verloren, und beim naechsten
    ''' Start ist die Datei wieder lesbar, es gaebe keinen Anlass mehr. Ebenso, wenn es kein Fenster
    ''' gibt, das ihn zeigen koennte. Wer die Hinweise nimmt (<see cref="TakePending"/>), zeigt sie;
    ''' danach ist der Vermerk weg und der Hinweis kommt nicht wieder. Die Sicherungen selbst
    ''' bleiben immer liegen.</para>
    '''
    ''' <para>PROTOKOLLIERT NICHTS: <see cref="Record"/> wird aus AppSettingsService.Load heraus
    ''' gerufen, und das Protokoll laedt die Einstellungen.</para>
    ''' </summary>
    Public NotInheritable Class SetAsideFileNotices

        Private Sub New()
        End Sub

        ''' <summary>Der Vermerk im Ordner der Einstellungen, eine Zeile je Hinweis: Art, Tab, Pfad.</summary>
        Public Const PendingFileName As String = "set-aside-notices.txt"

        Private Shared ReadOnly _gate As New Object()
        Private Shared ReadOnly _pending As New List(Of SetAsideFileNotice)()

        ''' <summary>Wer gerufen wird, wenn ein neuer Hinweis bereitliegt; kann auf jedem Faden
        ''' kommen. EINER, nicht ein Ereignis mit vielen Abnehmern: der Hinweis geht an genau ein
        ''' Fenster, und ein aelteres Modell, das noch angemeldet waere, naehme ihn sonst dem
        ''' sichtbaren weg (<see cref="TakePending"/> liefert jeden nur einmal).</summary>
        Private Shared _listener As Action

        ''' <summary>Meldet das Fenster an, das die Hinweise zeigt; ein spaeteres ersetzt ein frueheres.</summary>
        Public Shared Sub SetListener(listener As Action)
            Threading.Volatile.Write(_listener, listener)
        End Sub

        Friend Shared ReadOnly Property PendingFilePath As String
            Get
                Dim root = AppFolders.ConfigRoot
                Return If(String.IsNullOrEmpty(root), Nothing, Path.Combine(root, PendingFileName))
            End Get
        End Property

        ''' <summary>Merkt einen Hinweis vor. Ohne Sicherung (Nothing oder leer) geschieht nichts.</summary>
        Public Shared Sub Record(kind As SetAsideFileKind, backupPath As String)
            If String.IsNullOrEmpty(backupPath) Then Return
            SyncLock _gate
                If _pending.Any(Function(n) PathIdentity.Comparer.Equals(n.BackupPath, backupPath)) Then Return
                _pending.Add(New SetAsideFileNotice With {.Kind = kind, .BackupPath = backupPath})
                Try
                    Dim target = PendingFilePath
                    If target IsNot Nothing Then
                        Directory.CreateDirectory(Path.GetDirectoryName(target))
                        File.AppendAllText(target, kind.ToString() & ControlChars.Tab & backupPath & ControlChars.Lf, New UTF8Encoding(False))
                    End If
                Catch
                    ' Dann bleibt der Hinweis nur im Speicher; das Fenster dieses Laufs zeigt ihn trotzdem.
                End Try
            End SyncLock
            Threading.Volatile.Read(_listener)?.Invoke()
        End Sub

        ''' <summary>Die bereitliegenden Hinweise, genau einmal: wer sie nimmt, zeigt sie. Aus diesem
        ''' Lauf und aus dem Vermerk frueherer Laeufe, jede Sicherung nur einmal. Ein Hinweis, dessen
        ''' Sicherung es nicht mehr gibt, faellt weg.</summary>
        Public Shared Function TakePending() As List(Of SetAsideFileNotice)
            Dim taken As New List(Of SetAsideFileNotice)()
            SyncLock _gate
                Dim target = PendingFilePath
                Try
                    If target IsNot Nothing AndAlso File.Exists(target) Then
                        For Each line In File.ReadAllLines(target)
                            Dim parts = line.Split(ControlChars.Tab)
                            If parts.Length <> 2 OrElse parts(1).Length = 0 Then Continue For
                            Dim kind As SetAsideFileKind
                            If Not [Enum].TryParse(parts(0), kind) Then Continue For
                            taken.Add(New SetAsideFileNotice With {.Kind = kind, .BackupPath = parts(1)})
                        Next
                        File.Delete(target)
                    End If
                Catch
                    ' Unlesbarer Vermerk: was im Speicher steht, gilt trotzdem.
                End Try
                taken.AddRange(_pending)
                _pending.Clear()
            End SyncLock
            Dim seen As New HashSet(Of String)(PathIdentity.Comparer)
            Return taken.Where(Function(n) File.Exists(n.BackupPath) AndAlso seen.Add(n.BackupPath)).ToList()
        End Function

        ''' <summary>Der Text eines Hinweises in der geltenden Sprache, mit dem Ort der Sicherung.</summary>
        Public Shared Function Message(notice As SetAsideFileNotice) As String
            If notice Is Nothing Then Return ""
            Select Case notice.Kind
                Case SetAsideFileKind.SettingsPartial
                    Return String.Format(LocalizationService.T("Einige Einstellungen ließen sich nicht lesen und stehen wieder auf der Vorgabe. Die alte Datei liegt unverändert unter {0}"), notice.BackupPath)
                Case SetAsideFileKind.Favorites
                    Return String.Format(LocalizationService.T("Die Favoriten ließen sich nicht lesen und beginnen leer. Die alte Datei liegt unverändert unter {0}"), notice.BackupPath)
                Case SetAsideFileKind.SearchLists
                    Return String.Format(LocalizationService.T("Die Suchlisten ließen sich nicht lesen und beginnen leer. Die alte Datei liegt unverändert unter {0}"), notice.BackupPath)
                Case SetAsideFileKind.Shares
                    Return String.Format(LocalizationService.T("Die Freigaben ließen sich nicht lesen und beginnen leer. Die alte Datei liegt unverändert unter {0}"), notice.BackupPath)
                Case Else
                    Return String.Format(LocalizationService.T("Die Einstellungen ließen sich nicht lesen, es gelten die Vorgaben. Die alte Datei liegt unverändert unter {0}"), notice.BackupPath)
            End Select
        End Function

    End Class

End Namespace
