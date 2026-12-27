Imports System
Imports Avalonia.Threading
Imports FerrumPix.Services
Imports ReactiveUI

Namespace ViewModels

    ''' <summary>Das Kartensymbol in der Fusszeile des Editors: rechnet die Bildbearbeitung auf der
    ''' Grafikkarte oder auf dem Prozessor, und warum. Gezeigt wird der Stand der Sitzung (Schalter,
    ''' Sperre, Selbstpruefung, Ausfall), nicht der einzelne Durchgang: weicht nur einer auf den
    ''' Prozessor aus, flackerte das Symbol sonst. Alle Quellen lesen sich ohne Warten.</summary>
    Partial Public Class EditorViewModel

        ''' <summary>Der Eintrag im Verzeichnis der Einstellungen (SettingsCatalog), zu dem das Symbol
        ''' fuehrt.</summary>
        Friend Const GpuIndicatorSetting As String = "gpu.imaging"

        ''' <summary>Im Browser zeichnet FerrumPix immer ohne Grafikkarte, und niemand kann dort etwas
        ''' daran aendern: kein Symbol.</summary>
        Public ReadOnly Property IsGpuIndicatorVisible As Boolean
            Get
                Return Not BrowserBridge.IsActive
            End Get
        End Property

        ''' <summary>Rechnet der Prozessor? Dann ist das Symbol ausgegraut. Solange die Selbstpruefung
        ''' aussteht, bleibt es wie mit Karte; sie besteht fast immer, und das Symbol wechselte sonst bei
        ''' jedem Start.</summary>
        Public ReadOnly Property IsGpuIndicatorOff As Boolean
            Get
                Return ProcessorReason().Length > 0
            End Get
        End Property

        Public ReadOnly Property GpuIndicatorTooltip As String
            Get
                Dim reason = ProcessorReason()
                If reason.Length > 0 Then
                    Return String.Format(LocalizationService.T("Die Bildbearbeitung rechnet auf dem Prozessor: {0}."), reason)
                ElseIf ImageProcessor.LastGpuCheck.State = ImageProcessor.GpuCheckState.Untested Then
                    Return LocalizationService.T("Die Grafikkarte wird geprüft")
                End If
                Return String.Format(LocalizationService.T("Die Bildbearbeitung nutzt die Grafikkarte: {0}"), ImageProcessor.LastGpuCheck.Renderer)
            End Get
        End Property

        ''' <summary>Warum der Prozessor rechnet, als uebersetzter Satzteil; leer, wenn die Karte
        ''' rechnet oder noch geprueft wird.</summary>
        Friend Shared Function ProcessorReason() As String
            If Not GpuImageService.Enabled Then
                If GpuImageService.SwitchedOffAfterCrash Then Return LocalizationService.T("die Grafikkarte ist nach einem Absturz oder Hänger gesperrt")
                Return LocalizationService.T("die Grafikkarte ist in den Einstellungen ausgeschaltet")
            End If
            Dim check = ImageProcessor.LastGpuCheck
            Select Case check.State
                Case ImageProcessor.GpuCheckState.Slower
                    Return LocalizationService.T("der Prozessor ist hier schneller als die Grafikkarte")
                Case ImageProcessor.GpuCheckState.Deviates
                    Return SettingsViewModel.GpuFailureText(GpuImageService.GpuFailure.Unusable)
                Case ImageProcessor.GpuCheckState.Unavailable
                    Return SettingsViewModel.GpuFailureText(check.Failure)
            End Select
            ' Nach bestandener Pruefung ausgefallen (Geraet verloren, haengender Treiber).
            If GpuImageService.Failure <> GpuImageService.GpuFailure.None Then Return SettingsViewModel.GpuFailureText(GpuImageService.Failure)
            Return ""
        End Function

        ''' <summary>Meldet das Symbol neu. Nur auf dem Anzeigefaden.</summary>
        Private Sub RefreshGpuIndicator()
            Me.RaisePropertyChanged(NameOf(IsGpuIndicatorOff))
            Me.RaisePropertyChanged(NameOf(GpuIndicatorTooltip))
        End Sub

        ''' <summary>Der Tooltip entsteht hier fertig uebersetzt; nach einem Sprachwechsel also neu.</summary>
        Private Shared Sub OnLanguageChangedRefreshGpuIndicator(sender As Object, e As EventArgs)
            For Each editor In RegisteredPreviewSizeEditors()
                Dim target = editor
                Dispatcher.UIThread.Post(Sub() target.RefreshGpuIndicator())
            Next
        End Sub

    End Class

End Namespace
