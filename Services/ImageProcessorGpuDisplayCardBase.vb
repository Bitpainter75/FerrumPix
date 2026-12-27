Imports System
Imports SkiaSharp

Namespace Services

    ' DIE OERTLICHE BASIS DER KARTENANZEIGE, GANZ AUF DER KARTE.
    '
    ' Beim Zug an einem Regler vor den Tonzonen (Belichtung, Weissabgleich, Saettigung ...) aendert sich
    ' das Raster der oertlichen Basis mit jedem Schritt. Auf dem Prozessor hiess das: Raster rechnen,
    ' bis zu sieben Felder wandeln und hochladen. Das Ausgangsbild liegt aber schon als Textur in der
    ' Ablage; der Shader der Korrekturebenen (ImageProcessorGpuLayerBase.vb) mittelt daraus die Felder,
    ' schickt sie durch dieselben Stufen und glaettet sie mit denselben Kastenmitteln.
    '
    ' NUR FUER DEN ZUG. Der Shader rundet anders als der Prozessor; einzelne Bildpunkte weichen um
    ' wenige Tonstufen ab. Die Szene (Vorschau nach dem Loslassen, Export) rechnet ihr Raster deshalb
    ' weiter auf dem Prozessor.
    '
    ' Mit Mitteltoenen (ihre Fuehrungsebene braucht Median und 99-%-Wert) und bei nicht deckenden
    ' Bildern gibt es keinen Plan (PlanLayerLocalBase); dann kommt das Raster vom Prozessor.
    Partial Public Class ImageProcessor

        ''' <summary>Was der Renderfaden braucht, um die Basis eines Rahmens auf der Karte zu rechnen,
        ''' und woran er erkennt, dass die vorige noch gilt.</summary>
        Friend NotInheritable Class DisplayCardBase
            Public Property Plan As LayerLocalBasePlan
            ''' <summary>Kennung der Stufen vor den Tonzonen (DisplayToneState.CardInputsFor); eine eigene
            ''' je Ausgangsbild.</summary>
            Public Property Inputs As Object
            Public Property ReferenceEdge As Double

            ''' <summary>Dieselben Werte in denselben Bloecken? Die Lichter und Tiefen selbst stehen nicht
            ''' in der Kennung, entscheiden aber, welche Bloecke es gibt.</summary>
            Public Function SameAs(other As DisplayCardBase) As Boolean
                Return other IsNot Nothing AndAlso Object.ReferenceEquals(Inputs, other.Inputs) AndAlso
                       Plan.WithGray = other.Plan.WithGray AndAlso Plan.WithColor = other.Plan.WithColor AndAlso
                       Plan.WithRestore = other.Plan.WithRestore AndAlso Plan.RestoreSharesColor = other.Plan.RestoreSharesColor
            End Function
        End Class

        ''' <summary>Fuer den Pruefstand: die Kartenanzeige nimmt immer das Raster vom Prozessor.</summary>
        Friend Shared DisplayCardBaseOff As Boolean

        ''' <summary>Fuer den Pruefstand: das Rechnen der Basis auf der Karte scheitert.</summary>
        Friend Shared DisplayCardBaseFailsForTest As Boolean

        ''' <summary>Die Basis dieses Rahmens auf der Karte, oder Nothing, wenn der Prozessor das Raster
        ''' rechnen muss.</summary>
        Private Shared Function DisplayCardBaseFor(base As DisplayBase, chain As PointOpChain, referenceEdge As Double) As DisplayCardBase
            If DisplayCardBaseOff OrElse base.ToneState.CardBaseFailed Then Return Nothing
            Dim plan = PlanLayerLocalBase(chain, base.Bitmap.Width, base.Bitmap.Height, referenceEdge, base.IsOpaque())
            If plan Is Nothing Then Return Nothing
            Return New DisplayCardBase With {
                .Plan = plan, .ReferenceEdge = referenceEdge, .Inputs = base.ToneState.CardInputsFor(chain, referenceEdge)}
        End Function

        ''' <summary>Rechnet die Basis oder nimmt die liegende. Nothing, wenn die Karte es nicht kann; das
        ''' gilt dann fuer jeden weiteren Rahmen dieses Ausgangsbilds.</summary>
        Private Shared Function CardBaseOrNothing(gr As GRContext, frame As DisplayFrame, residency As DisplayResidency,
                                                  baseImage As SKImage, table As SKImage, dither As SKImage,
                                                  cubeA As SKImage, cubeB As SKImage, guide As SKImage) As SKImage
            Dim toneState = frame.Base.ToneState
            If toneState.CardBaseFailed Then Return Nothing
            Try
                Return residency.CardBaseFor(frame.CardBase,
                    Function()
                        If DisplayCardBaseFailsForTest Then Throw New InvalidOperationException("Basis auf der Karte fuer die Pruefung abgelehnt.")
                        Dim placeholder = DisplayTexture(gr, frame.LocalBaseImage, residency)
                        Return BuildLayerLocalBaseOnGpu(gr, baseImage, frame.Chain, frame.CardBase.Plan, table, dither, placeholder,
                                                        cubeA, cubeB, guide).Image
                    End Function)
            Catch ex As Exception
                toneState.CardBaseFailed = True
                DiagnosticLogService.LogException("GpuDragDisplay", ex)
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
