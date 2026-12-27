Imports SkiaSharp

Namespace Services

    ''' <summary>Schaltet die schnellen Prozessorbefehle (AVX2, FMA) der Zeichenbibliothek frei.
    '''
    ''' <para>Skia bringt seine Prozessorwege mehrfach mit und waehlt erst in
    ''' <c>SkGraphics::Init</c> den passenden. Weder das Toolkit noch SkiaSharp rufen das auf; ohne
    ''' diesen Schritt rechnet jedes Objekt mit dem kleinsten Befehlssatz. Auf ARM64 ist der Aufruf
    ''' leer. Was der Prozessor kann, fragt Skia selbst; ein aelterer bleibt bei seinem Weg.</para>
    '''
    ''' <para>EINMAL, BEVOR DAS ERSTE BILD ENTSTEHT: der Zustand gilt fuer den ganzen Prozess, und
    ''' beide Wege runden an einzelnen Punkten verschieden. Umgeschaltet im laufenden Betrieb laegen
    ''' in den Zwischenspeichern Bilder aus beiden. Nicht vor <see cref="TextShapingPreload"/>: der
    ''' Aufruf laedt die Zeichenbibliothek und mit ihr die Schriftbibliotheken des Systems.</para></summary>
    Public NotInheritable Class RasterInstructionSets
        Private Sub New()
        End Sub

        ''' <summary>Ein Fehlschlag haelt den Start nicht auf: dann bleibt es beim kleinsten
        ''' Befehlssatz, nur langsamer.</summary>
        Public Shared Sub Enable()
            Try
                SKGraphics.Init()
            Catch ex As Exception
                DiagnosticLogService.LogException("App.RasterInstructionSets", ex)
            End Try
        End Sub
    End Class
End Namespace
