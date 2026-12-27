Imports System
Imports System.Collections.Concurrent
Imports SkiaSharp

Namespace Services
    ''' <summary>Mischmethoden des Referenzprogramms ohne Skia-Gegenstück. Eingabe und Ausgabe des
    ''' Blenders sind vormultipliziert; die Mischfunktion arbeitet auf geraden Farben.
    '''
    ''' WEICHES LICHT GEHOERT NICHT DAZU. Skias eingebaute Methode rechnet die W3C-Formel, die auch
    ''' das Referenzprogramm trifft (unter einem Viertel die Kubik, darueber die Wurzel), und ist
    ''' auf dem Prozessor ein Mehrfaches schneller als ein Blender hier. Der Schluessel aelterer
    ''' Dateien (PsdSoftLight) laeuft auf dieselbe Methode (ImageProcessor.ResolveAnnotationBlendMode).
    '''
    ''' DIE FORMELN STEHEN ZWEIMAL: hier als Shader und in <see cref="PsdBlendLoop"/> als schnelle
    ''' Schleife, die auf dem Prozessor den Vortritt hat. Beide muessen dasselbe Bild ergeben.</summary>
    Friend NotInheritable Class PsdBlendModes
        Private Sub New()
        End Sub

        Private Shared ReadOnly Cache As New ConcurrentDictionary(Of String, SKBlender)(StringComparer.Ordinal)

        Public Shared Function IsCustom(name As String) As Boolean
            Select Case If(name, "").Trim().ToLowerInvariant()
                Case "linearburn", "vividlight", "linearlight", "pinlight", "hardmix", "subtract", "divide",
                     "lightercolor", "darkercolor"
                    Return True
                Case Else
                    Return False
            End Select
        End Function

        Public Shared Function GetBlender(name As String) As SKBlender
            If Not IsCustom(name) Then Return Nothing
            Return Cache.GetOrAdd(name.Trim().ToLowerInvariant(), AddressOf BuildBlender)
        End Function

        ''' <summary>Der klein geschriebene Name der Methode, zu der ein Mischer aus
        ''' <see cref="GetBlender"/> gehoert, sonst Nothing. Auch die eingebauten Methoden haengen als
        ''' Mischer am Stift; sie stehen nicht hier.</summary>
        Public Shared Function NameOfBlender(blender As SKBlender) As String
            If blender Is Nothing Then Return Nothing
            For Each entry In Cache
                If entry.Value.Handle = blender.Handle Then Return entry.Key
            Next
            Return Nothing
        End Function

        Private Shared Function BuildBlender(name As String) As SKBlender
            Dim expression As String
            ' Hellere und dunklere Farbe vergleichen die ganze Farbe und nehmen eine von beiden,
            ' nicht je Kanal; sie ersetzen deshalb die Zeile, die sonst je Kanal mischt.
            Dim wholeColor = ""
            If name = "lightercolor" Then wholeColor = "luma(s) > luma(b) ? s : b"
            If name = "darkercolor" Then wholeColor = "luma(s) < luma(b) ? s : b"
            Select Case name
                Case "linearburn" : expression = "max(0.0, b + s - 1.0)"
                Case "vividlight" : expression = "vivid(b, s)"
                Case "linearlight" : expression = "clamp(b + 2.0 * s - 1.0, 0.0, 1.0)"
                Case "pinlight" : expression = "s < 0.5 ? min(b, 2.0 * s) : max(b, 2.0 * s - 1.0)"
                Case "hardmix" : expression = "b >= 1.0 ? 1.0 : (b <= 0.0 ? 0.0 : (b + s >= 1.0 ? 1.0 : 0.0))"
                Case "subtract" : expression = "max(0.0, b - s)"
                Case "divide" : expression = "s <= 0.0 ? 1.0 : min(1.0, b / s)"
                Case "lightercolor", "darkercolor" : expression = "s"
                Case Else : Throw New ArgumentException("Unknown blend mode", NameOf(name))
            End Select
            Dim source = "half vivid(half b, half s) {" & vbLf &
                "  if (s <= 0.0) return 0.0;" & vbLf &
                "  if (s >= 1.0) return 1.0;" & vbLf &
                "  if (s < 0.5) return 1.0 - min(1.0, (1.0 - b) / (2.0 * s));" & vbLf &
                "  return min(1.0, b / (2.0 * (1.0 - s)));" & vbLf &
                "}" & vbLf &
                "half luma(half3 c) { return dot(c, half3(0.3, 0.59, 0.11)); }" & vbLf &
                "half blend(half b, half s) { return " & expression & "; }" & vbLf &
                "half4 main(half4 src, half4 dst) {" & vbLf &
                "  half3 s = src.a > 0.0 ? src.rgb / src.a : half3(0.0);" & vbLf &
                "  half3 b = dst.a > 0.0 ? dst.rgb / dst.a : half3(0.0);" & vbLf &
                "  half3 c = " & If(wholeColor.Length > 0, wholeColor, "half3(blend(b.r, s.r), blend(b.g, s.g), blend(b.b, s.b))") & ";" & vbLf &
                "  return half4(src.rgb * (1.0 - dst.a) + dst.rgb * (1.0 - src.a) + c * src.a * dst.a," & vbLf &
                "               src.a + dst.a * (1.0 - src.a));" & vbLf &
                "}"
            Dim errors As String = Nothing
            Using effect = SKRuntimeEffect.CreateBlender(source, errors)
                If effect Is Nothing Then Throw New InvalidOperationException("PSD blend shader: " & errors)
                Dim blender = effect.ToBlender()
                If blender Is Nothing Then Throw New InvalidOperationException("PSD blend shader could not be instantiated")
                Return blender
            End Using
        End Function
    End Class
End Namespace
