Imports System
Imports System.Threading
Imports System.Threading.Tasks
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
    ''' er zurueckkehrt. Es gibt eine Editor-Instanz, daher ein gemeinsames Feld.
    '''
    ''' Zum Oeffnen gehoert bei manchen RAWs vorher das Entpacken der Farbfakten
    ''' (<see cref="PrepareCaptureColorFactsAsync"/>), unter derselben Schleuse. Waehrend der Editor
    ''' darauf wartet, zaehlt die Datei fuer das Vorwaermen ebenso als "wird geoeffnet": sonst braeche
    ''' das Vorwaermen genau dieser Datei ab, weil die Farbfakten an der Schleuse warten.</summary>
    Partial Public Class EditorViewModel

        Private Shared _sourceDecodePath As String
        ''' Die Datei, deren Farbfakten der Editor beim Oeffnen gerade vorbereitet.
        Private Shared _colorFactsPath As String

        ''' <summary>Entwickelt der Editor gerade das Arbeitsbild aus <paramref name="path"/>, oder
        ''' bereitet er fuer dessen Oeffnen gerade die Farbfakten vor?</summary>
        Friend Shared Function IsDecodingSourceFor(path As String) As Boolean
            If String.IsNullOrEmpty(path) Then Return False
            Dim current = Volatile.Read(_sourceDecodePath)
            If current IsNot Nothing AndAlso String.Equals(current, path, PathIdentity.Comparison) Then Return True
            Dim facts = Volatile.Read(_colorFactsPath)
            Return facts IsNot Nothing AndAlso String.Equals(facts, path, PathIdentity.Comparison)
        End Function

        ''' <summary>Vor den Startwerten und dem Aufnahme-Anker einer RAW: wartet mit Await, bis
        ''' <see cref="CaptureWhiteBalanceService.ForRawFile"/> fuer <paramref name="path"/> ohne
        ''' Warten antwortet. Im Regelfall ist das sofort so (open_file reicht); bei den Formaten,
        ''' die dafuer entpackt werden muessen, laeuft das im Hintergrund unter der Decode-Schleuse,
        ''' und der Anzeigefaden bleibt frei. Danach treffen alle Leser am offenen Bild
        ''' (ForUneditedRaw, EnsureCaptureWhiteBalanceAnchor, Zuruecksetzen, Presets) das Gemerkte.
        ''' Gewartet wird VOR dem Decode und vor dem ersten Bild: so gibt es keine Zwischenstufe mit
        ''' fehlendem Anker.</summary>
        Private Shared Async Function PrepareCaptureColorFactsAsync(path As String) As Task
            Dim pending = CaptureWhiteBalanceService.PrepareForRawFileAsync(path)
            If pending.IsCompleted Then Return
            Volatile.Write(_colorFactsPath, path)
            Try
                Await pending
            Finally
                Interlocked.CompareExchange(_colorFactsPath, Nothing, path)
            End Try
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
