Imports System
Imports System.IO

Namespace Services

    ''' <summary>
    ''' Rechte fuer Ordner und Dateien, die nur dem eigenen Benutzer gehoeren: die Ordner der
    ''' Anwendung mit 0700, Dateien mit Zugangsdaten mit 0600. Nur unter Linux und macOS; unter
    ''' Windows tut nichts davon etwas, dort liegen die Ordner ohnehin im Profil des Benutzers.
    '''
    ''' <para>WARUM: ohne Angabe entsteht ein Ordner mit 0777 und eine Datei mit 0666, jeweils
    ''' weniger der umask, bei der ueblichen umask 022 also fuer jeden Benutzer des Rechners lesbar.
    ''' Auf einem geteilten Rechner oder einer NAS lesen andere Benutzer dann settings.json mit den
    ''' Kennwort-Hashes und den Geheimnissen des zweiten Faktors. Deren Verschluesselung ist nur eine
    ''' Huerde (SecretProtectionService): der Schluessel steht im Programm.</para>
    '''
    ''' <para>NIE AN FOTOORDNERN. Angefasst werden nur Ordner, die FerrumPix selbst gehoeren (der
    ''' Name endet auf AppFolders.AppFolderName), und Dateien, die FerrumPix selbst schreibt. Was der
    ''' Nutzer ablegt oder ausfuehrt, behaelt die Rechte, die sein System vergibt.</para>
    ''' </summary>
    Public NotInheritable Class PrivateFiles

        Private Sub New()
        End Sub

        ''' <summary>rwx nur fuer den eigenen Benutzer (0700).</summary>
        Friend Const OwnerFolderMode As UnixFileMode = UnixFileMode.UserRead Or UnixFileMode.UserWrite Or UnixFileMode.UserExecute

        ''' <summary>rw nur fuer den eigenen Benutzer (0600).</summary>
        Friend Const OwnerFileMode As UnixFileMode = UnixFileMode.UserRead Or UnixFileMode.UserWrite

        ''' <summary>Die Bits, die Gruppe und andere Benutzer betreffen.</summary>
        Private Const OthersMask As UnixFileMode =
            UnixFileMode.GroupRead Or UnixFileMode.GroupWrite Or UnixFileMode.GroupExecute Or
            UnixFileMode.OtherRead Or UnixFileMode.OtherWrite Or UnixFileMode.OtherExecute

        ''' <summary>Die Angaben fuer eine neue Nachbardatei beim atomaren Schreiben: CreateNew,
        ''' Schreiben, nicht geteilt; mit <paramref name="privateFile"/> unter Linux und macOS mit
        ''' 0600 beim Anlegen, also bevor ein Byte darin steht.</summary>
        Friend Shared Function CreateNewOptions(privateFile As Boolean) As FileStreamOptions
            Dim options As New FileStreamOptions With {
                .Mode = IO.FileMode.CreateNew, .Access = FileAccess.Write, .Share = FileShare.None}
            If privateFile Then
                If Not OperatingSystem.IsWindows() Then options.UnixCreateMode = OwnerFileMode
            End If
            Return options
        End Function

        ''' <summary>Legt einen Ordner an, unter Linux und macOS mit 0700. Gibt es ihn schon,
        ''' bleiben seine Rechte, wie sie sind; das Nachziehen beim Start ist
        ''' <see cref="TightenFolder"/>.</summary>
        Friend Shared Sub CreateFolder(folder As String)
            If OperatingSystem.IsWindows() Then
                Directory.CreateDirectory(folder)
                Return
            End If
            If Directory.Exists(folder) Then Return
            Directory.CreateDirectory(folder, OwnerFolderMode)
        End Sub

        ''' <summary>Zieht einen eigenen Ordner auf 0700: legt ihn so an, wenn er fehlt, und nimmt
        ''' Gruppe und anderen ihre Rechte, wenn er sie hat. Liefert eine Zeile fuer das Protokoll
        ''' des Starts, wenn etwas geaendert wurde oder scheiterte (ein Ordner eines anderen
        ''' Benutzers, ein Dateisystem ohne Rechte), sonst Nothing. Schreibt selbst nichts ins
        ''' Protokoll: beim Start steht der Datenordner noch nicht fest, und das Protokoll fragt
        ''' nach ihm. Unter Windows nichts.</summary>
        Friend Shared Function TightenFolder(folder As String) As String
            If String.IsNullOrEmpty(folder) OrElse OperatingSystem.IsWindows() Then Return Nothing
            Try
                If Not Directory.Exists(folder) Then
                    Directory.CreateDirectory(folder, OwnerFolderMode)
                    Return Nothing
                End If
                Dim mode = File.GetUnixFileMode(folder)
                If (mode And OthersMask) = 0 Then Return Nothing
                File.SetUnixFileMode(folder, OwnerFolderMode)
                Return "folder restricted to its owner (0700): " & folder
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return "folder not restricted to its owner: " & folder & ": " & ex.Message
            End Try
        End Function

        ''' <summary>Zieht eine vorhandene Datei auf 0600, wenn Gruppe oder andere Rechte daran haben.
        ''' Fehlt sie, geschieht nichts. Fuer Dateien mit Zugangsdaten, die eine fruehere Fassung mit
        ''' den Rechten der umask geschrieben hat. Die Zeile wie bei <see cref="TightenFolder"/>.</summary>
        Friend Shared Function TightenFile(file As String) As String
            If String.IsNullOrEmpty(file) OrElse OperatingSystem.IsWindows() Then Return Nothing
            Try
                If Not IO.File.Exists(file) Then Return Nothing
                Dim mode = IO.File.GetUnixFileMode(file)
                If (mode And OthersMask) = 0 Then Return Nothing
                IO.File.SetUnixFileMode(file, mode And OwnerFileMode)
                Return "file restricted to its owner (0600): " & file
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                Return "file not restricted to its owner: " & file & ": " & ex.Message
            End Try
        End Function

    End Class

End Namespace
