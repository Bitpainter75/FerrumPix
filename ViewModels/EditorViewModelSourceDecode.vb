Imports System
Imports System.Threading
Imports FerrumPix.Services

Namespace ViewModels

    ''' <summary>Welche Datei der Editor gerade im Hintergrund entwickelt (PreparePreviewSourceAsync).
    '''
    ''' Zwei Stellen fragen das: das Vorwaermen fuer den Editor (EditorRawWarm) gibt die Schleuse
    ''' frei, sobald ein echter Auftrag wartet, AUSSER der Editor oeffnet gerade genau die Datei, die
    ''' es vorwaermt; dann rechnet es zu Ende, und der Editor trifft den Zwischenspeicher, statt die
    ''' halbe Arbeit noch einmal zu machen. Und das Fenster schreibt beim Vorbereiten der Ansicht ins
    ''' Protokoll, ob der Decode schon laeuft (MainWindow.PrepareEditorView).
    '''
    ''' Gesetzt unmittelbar vor dem Start des Hintergrundlaufs, auf dem Anzeigefaden; geloescht, wenn
    ''' er zurueckkehrt. Es gibt eine Editor-Instanz, daher ein gemeinsames Feld.</summary>
    Partial Public Class EditorViewModel

        Private Shared _sourceDecodePath As String

        ''' <summary>Entwickelt der Editor gerade das Arbeitsbild aus <paramref name="path"/>?</summary>
        Friend Shared Function IsDecodingSourceFor(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Dim current = Volatile.Read(_sourceDecodePath)
            Return current IsNot Nothing AndAlso String.Equals(current, path, PathIdentity.Comparison)
        End Function

        ''' <summary>Entwickelt der Editor gerade irgendein Arbeitsbild im Hintergrund?</summary>
        Friend Shared ReadOnly Property IsDecodingSource As Boolean
            Get
                Return Volatile.Read(_sourceDecodePath) IsNot Nothing
            End Get
        End Property

        Private Shared Sub BeginSourceDecode(path As String)
            Volatile.Write(_sourceDecodePath, path)
        End Sub

        ''' <summary>Nur den eigenen Eintrag loeschen: ein spaeterer Lauf hat ihn sonst schon
        ''' ueberschrieben.</summary>
        Private Shared Sub EndSourceDecode(path As String)
            Interlocked.CompareExchange(_sourceDecodePath, Nothing, path)
        End Sub

    End Class

End Namespace
