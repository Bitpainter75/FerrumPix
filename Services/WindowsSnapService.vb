Imports System
Imports System.Runtime.InteropServices
Imports Avalonia.Controls
Imports Avalonia.Threading

Namespace Services

    ''' <summary>
    ''' Andocken unter Windows: WIN mit den Pfeiltasten und das Ziehen an den Bildschirmrand.
    '''
    ''' Windows dockt nur Fenster mit WS_THICKFRAME an, und Avalonia laesst diesen Stil bei
    ''' WindowDecorations="None" weg. Er kommt hier dazu. Zu sehen ist davon nichts, denn Avalonia gibt ohne
    ''' Dekoration das ganze Fenster als Inhalt aus (WM_NCCALCSIZE).
    '''
    ''' Zwei Folgen des Stils faengt <see cref="OnMessage"/> ab, beide nachgelesen in Avalonia.Win32 12.2.2
    ''' (WindowImpl):
    ''' - MAXIMIERT stellt Avalonia das Fenster um die Rahmenbreite ueber die Arbeitsflaeche hinaus. Der Inhalt
    '''   wird deshalb auf die Arbeitsflaeche begrenzt.
    ''' - WindowImpl.Resize rechnet den Rahmen zur Groesse dazu, das Fenster wuerde also groesser als verlangt.
    '''   Das trifft nicht nur gesetzte Masse: bei krummer Skalierung (175 %) verliert die Umrechnung in
    '''   logische Einheiten und zurueck einen Punkt, und jeder Layoutdurchlauf setzt die Groesse neu.
    ''' </summary>
    Friend NotInheritable Class WindowsSnapService
        Private Const StyleIndex As Integer = -16
        Private Const ExtendedStyleIndex As Integer = -20
        Private Const WS_THICKFRAME As UInteger = &H40000UI
        Private Const WS_MAXIMIZE As UInteger = &H1000000UI
        Private Const WS_MINIMIZE As UInteger = &H20000000UI

        Private Const WM_WINDOWPOSCHANGING As UInteger = &H46UI
        Private Const WM_NCCALCSIZE As UInteger = &H83UI
        Private Const WM_ENTERSIZEMOVE As UInteger = &H231UI
        Private Const WM_EXITSIZEMOVE As UInteger = &H232UI

        Private Const SWP_NOSIZE As UInteger = &H1UI
        Private Const SWP_NOMOVE As UInteger = &H2UI
        Private Const SWP_NOZORDER As UInteger = &H4UI
        Private Const SWP_NOACTIVATE As UInteger = &H10UI
        Private Const SWP_FRAMECHANGED As UInteger = &H20UI

        Private Const MONITOR_DEFAULTTONEAREST As UInteger = 2UI
        Private Const DWMWA_BORDER_COLOR As Integer = 34
        Private Const DWMWA_COLOR_NONE As UInteger = &HFFFFFFFEUI

        Private ReadOnly _window As Window
        Private ReadOnly _handle As IntPtr
        Private _isMovingOrSizing As Boolean

        Private Sub New(window As Window, handle As IntPtr)
            _window = window
            _handle = handle
        End Sub

        ''' <summary>Macht das Fenster andockbar; ausserhalb von Windows ohne Wirkung. Erst nach dem
        ''' Wiederherstellen von Lage und Groesse aufrufen. Der Stil kommt nach dem laufenden Layout dazu.</summary>
        Public Shared Sub Enable(window As Window)
            If Not OperatingSystem.IsWindows() Then Return
            Dispatcher.UIThread.Post(
                Sub()
                    Try
                        Dim platformHandle = window.TryGetPlatformHandle()
                        If platformHandle Is Nothing OrElse platformHandle.HandleDescriptor <> "HWND" Then Return
                        Dim service As New WindowsSnapService(window, platformHandle.Handle)
                        service.Install()
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Fenster.Andocken", ex)
                    End Try
                End Sub, DispatcherPriority.Background)
        End Sub

        Private Sub Install()
            ' Windows 11 gibt Fenstern mit diesem Stil eigene Ecken und einen Randstrich; beides zeichnet
            ' die Anwendung selbst.
            If OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) Then
                Win32Properties.SetWindowCornerPreference(_window, Win32Properties.WindowCornerPreference.DoNotRound)
                Dim noColor = DWMWA_COLOR_NONE
                DwmSetWindowAttribute(_handle, DWMWA_BORDER_COLOR, noColor, 4)
            End If

            Win32Properties.AddWndProcHookCallback(_window, AddressOf OnMessage)
            ' Avalonia setzt die Stile bei jedem Zustandswechsel neu und fragt dann hier nach.
            Win32Properties.AddWindowStylesCallback(_window, Function(style, extendedStyle) (style Or WS_THICKFRAME, extendedStyle))
            ' Im Vollbild fehlt der Stil mit Absicht; beim Verlassen kommt er ueber den Rueckruf.
            If _window.WindowState = WindowState.FullScreen Then Return
            SetWindowLong(_handle, StyleIndex, GetWindowLong(_handle, StyleIndex) Or WS_THICKFRAME)
            SetWindowPos(_handle, IntPtr.Zero, 0, 0, 0, 0,
                         SWP_NOSIZE Or SWP_NOMOVE Or SWP_NOZORDER Or SWP_NOACTIVATE Or SWP_FRAMECHANGED)
        End Sub

        Private Function OnMessage(hWnd As IntPtr, msg As UInteger, wParam As IntPtr, lParam As IntPtr, ByRef handled As Boolean) As IntPtr
            Select Case msg
                Case WM_ENTERSIZEMOVE
                    _isMovingOrSizing = True
                Case WM_EXITSIZEMOVE
                    _isMovingOrSizing = False
                Case WM_NCCALCSIZE
                    If wParam <> IntPtr.Zero AndAlso HasStyle(WS_THICKFRAME Or WS_MAXIMIZE) AndAlso Not HasStyle(WS_MINIMIZE) Then
                        handled = LimitToWorkArea(lParam)
                    End If
                Case WM_WINDOWPOSCHANGING
                    ' Avalonia arbeitet mit der berichtigten Angabe weiter.
                    If Not _isMovingOrSizing AndAlso HasStyle(WS_THICKFRAME) AndAlso Not HasStyle(WS_MAXIMIZE) Then RemoveFrameFromSize(lParam)
            End Select
            Return IntPtr.Zero
        End Function

        ''' <summary>True nur, wenn alle genannten Stile gesetzt sind.</summary>
        Private Function HasStyle(flags As UInteger) As Boolean
            Return (GetWindowLong(_handle, StyleIndex) And flags) = flags
        End Function

        ''' <summary>Der Inhalt eines maximierten Fensters: das vorgeschlagene Rechteck, begrenzt auf die
        ''' Arbeitsflaeche des Bildschirms, auf dem es liegt.</summary>
        Private Shared Function LimitToWorkArea(lParam As IntPtr) As Boolean
            ' Das erste Rechteck von NCCALCSIZE_PARAMS ist das neue Fenster.
            Dim proposed = Marshal.PtrToStructure(Of NativeRect)(lParam)
            Dim info As New MonitorInfo With {.Size = Marshal.SizeOf(Of MonitorInfo)()}
            If Not GetMonitorInfo(MonitorFromRect(proposed, MONITOR_DEFAULTTONEAREST), info) Then Return False
            Dim limited As New NativeRect With {
                .Left = Math.Max(proposed.Left, info.Work.Left), .Top = Math.Max(proposed.Top, info.Work.Top),
                .Right = Math.Min(proposed.Right, info.Work.Right), .Bottom = Math.Min(proposed.Bottom, info.Work.Bottom)}
            If limited.Right <= limited.Left OrElse limited.Bottom <= limited.Top Then Return False
            Marshal.StructureToPtr(limited, lParam, False)
            Return True
        End Function

        ''' <summary>Nimmt den Rahmen wieder heraus, den WindowImpl.Resize zur Groesse dazugerechnet hat. Erkannt
        ''' wird das am Mass: genau um den Rahmen groesser als das Fenster jetzt ist oder als Width und Height
        ''' verlangen. Andere Groessen (Andocken, Wiederherstellen) bleiben, wie sie kommen.</summary>
        Private Sub RemoveFrameFromSize(lParam As IntPtr)
            Dim position = Marshal.PtrToStructure(Of WindowPosition)(lParam)
            If (position.Flags And SWP_NOSIZE) <> 0UI Then Return
            Dim current As NativeRect
            If Not GetWindowRect(_handle, current) Then Return

            Dim scaling = _window.RenderScaling
            Dim frame As NativeRect
            If Not AdjustWindowRectExForDpi(frame, GetWindowLong(_handle, StyleIndex), False,
                                            GetWindowLong(_handle, ExtendedStyleIndex), CUInt(scaling * 96.0)) Then Return
            Dim size = SizeWithoutFrame(position.Width, position.Height, frame.Right - frame.Left, frame.Bottom - frame.Top,
                                        current.Right - current.Left, current.Bottom - current.Top,
                                        _window.Width * scaling, _window.Height * scaling)
            If size.Width = position.Width AndAlso size.Height = position.Height Then Return
            position.Width = size.Width
            position.Height = size.Height
            Marshal.StructureToPtr(position, lParam, False)
        End Sub

        ''' <summary>Die Rechnung dazu, in Bildpunkten: die Groesse ohne Rahmen, wenn sie bis auf einen Punkt der
        ''' jetzigen (dann bleibt es bei der jetzigen) oder der verlangten entspricht, sonst die vorgeschlagene.</summary>
        Friend Shared Function SizeWithoutFrame(width As Integer, height As Integer, frameWidth As Integer, frameHeight As Integer,
                                                currentWidth As Integer, currentHeight As Integer,
                                                requestedWidth As Double, requestedHeight As Double) As (Width As Integer, Height As Integer)
            If frameWidth <= 0 OrElse frameHeight <= 0 Then Return (width, height)
            Dim innerWidth = width - frameWidth
            Dim innerHeight = height - frameHeight
            If Math.Abs(innerWidth - currentWidth) <= 1 AndAlso Math.Abs(innerHeight - currentHeight) <= 1 Then Return (currentWidth, currentHeight)
            ' Ohne gesetzte Masse sind Width und Height NaN, der Vergleich ist dann falsch.
            If Math.Abs(innerWidth - requestedWidth) <= 1.0 AndAlso Math.Abs(innerHeight - requestedHeight) <= 1.0 Then Return (innerWidth, innerHeight)
            Return (width, height)
        End Function

        <StructLayout(LayoutKind.Sequential)>
        Private Structure NativeRect
            Public Left As Integer
            Public Top As Integer
            Public Right As Integer
            Public Bottom As Integer
        End Structure

        <StructLayout(LayoutKind.Sequential)>
        Private Structure MonitorInfo
            Public Size As Integer
            Public Monitor As NativeRect
            Public Work As NativeRect
            Public Flags As UInteger
        End Structure

        <StructLayout(LayoutKind.Sequential)>
        Private Structure WindowPosition
            Public Window As IntPtr
            Public InsertAfter As IntPtr
            Public X As Integer
            Public Y As Integer
            Public Width As Integer
            Public Height As Integer
            Public Flags As UInteger
        End Structure

        ' Die Stile sind 32 Bit breit, auch unter 64 Bit; Avalonia liest und setzt sie ebenso.
        <DllImport("user32.dll", EntryPoint:="GetWindowLongW")>
        Private Shared Function GetWindowLong(hWnd As IntPtr, index As Integer) As UInteger
        End Function

        <DllImport("user32.dll", EntryPoint:="SetWindowLongW")>
        Private Shared Function SetWindowLong(hWnd As IntPtr, index As Integer, value As UInteger) As UInteger
        End Function

        <DllImport("user32.dll")>
        Private Shared Function SetWindowPos(hWnd As IntPtr, insertAfter As IntPtr, x As Integer, y As Integer,
                                             width As Integer, height As Integer, flags As UInteger) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("user32.dll")>
        Private Shared Function GetWindowRect(hWnd As IntPtr, ByRef rect As NativeRect) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("user32.dll")>
        Private Shared Function AdjustWindowRectExForDpi(ByRef rect As NativeRect, style As UInteger, <MarshalAs(UnmanagedType.Bool)> hasMenu As Boolean,
                                                         extendedStyle As UInteger, dpi As UInteger) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("user32.dll")>
        Private Shared Function MonitorFromRect(ByRef rect As NativeRect, flags As UInteger) As IntPtr
        End Function

        <DllImport("user32.dll", EntryPoint:="GetMonitorInfoW")>
        Private Shared Function GetMonitorInfo(monitor As IntPtr, ByRef info As MonitorInfo) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("dwmapi.dll")>
        Private Shared Function DwmSetWindowAttribute(hWnd As IntPtr, attribute As Integer, ByRef value As UInteger, size As Integer) As Integer
        End Function
    End Class

End Namespace
