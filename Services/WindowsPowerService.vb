Imports System
Imports System.Runtime.InteropServices
Imports System.Runtime.Versioning

Namespace Services

    ''' <summary>
    ''' Windows 11 power-efficiency integration (no-op on Linux/macOS):
    ''' - Queries AC/battery and Windows Energy Saver state via <c>GetSystemPowerStatus</c>.
    ''' - Toggles Windows EcoQoS / Efficiency Mode (<c>ProcessPowerThrottling</c>) when the app is minimized.
    ''' - Scopes <c>ThreadPowerThrottling</c> onto background indexing threads so Windows 11 schedules them
    '''   on efficiency cores (E-cores) and lowers clock/voltage draw.
    ''' </summary>
    Friend NotInheritable Class WindowsPowerService

        Private Const ProcessPowerThrottlingClass As Integer = 4
        Private Const ThreadPowerThrottlingClass As Integer = 3
        Private Const PowerThrottlingCurrentVersion As UInteger = 1UI
        Private Const PowerThrottlingExecutionSpeed As UInteger = 1UI

        Private Const AcLineOffline As Byte = 0
        Private Const SystemStatusBatterySaverOn As Byte = 1

        Private Sub New()
        End Sub

        <StructLayout(LayoutKind.Sequential)>
        Private Structure SystemPowerStatus
            Public ACLineStatus As Byte
            Public BatteryFlag As Byte
            Public BatteryLifePercent As Byte
            Public SystemStatusFlag As Byte
            Public BatteryLifeTime As UInteger
            Public BatteryFullLifeTime As UInteger
        End Structure

        <StructLayout(LayoutKind.Sequential)>
        Private Structure PowerThrottlingState
            Public Version As UInteger
            Public ControlMask As UInteger
            Public StateMask As UInteger
        End Structure

        <DllImport("kernel32.dll", ExactSpelling:=True)>
        Private Shared Function GetSystemPowerStatus(ByRef status As SystemPowerStatus) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("kernel32.dll", ExactSpelling:=True)>
        Private Shared Function GetCurrentProcess() As IntPtr
        End Function

        <DllImport("kernel32.dll", ExactSpelling:=True)>
        Private Shared Function GetCurrentThread() As IntPtr
        End Function

        <DllImport("kernel32.dll", ExactSpelling:=True, SetLastError:=True)>
        Private Shared Function SetProcessInformation(
            processHandle As IntPtr,
            processInformationClass As Integer,
            ByRef processInformation As PowerThrottlingState,
            processInformationSize As UInteger) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        <DllImport("kernel32.dll", ExactSpelling:=True, SetLastError:=True)>
        Private Shared Function SetThreadInformation(
            threadHandle As IntPtr,
            threadInformationClass As Integer,
            ByRef threadInformation As PowerThrottlingState,
            threadInformationSize As UInteger) As <MarshalAs(UnmanagedType.Bool)> Boolean
        End Function

        Private Shared ReadOnly SupportsPowerThrottling As Boolean =
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)

        ''' <summary>
        ''' Returns <c>True</c> on Windows when running on battery power or when Battery Saver /
        ''' Energy Saver is active. Always returns <c>False</c> on non-Windows platforms or if unknown.
        ''' </summary>
        Public Shared Function IsOnBatteryOrSaver() As Boolean
            If Not OperatingSystem.IsWindows() Then Return False
            Try
                Dim status As SystemPowerStatus
                If Not GetSystemPowerStatus(status) Then Return False
                Return status.ACLineStatus = AcLineOffline OrElse
                       (status.SystemStatusFlag And SystemStatusBatterySaverOn) <> 0
            Catch
                Return False
            End Try
        End Function

        ''' <summary>
        ''' Enables or disables Windows EcoQoS (Efficiency Mode) for the current process.
        ''' Use only when the app is minimized/backgrounded and restore immediately when active.
        ''' </summary>
        Public Shared Sub SetProcessEcoQoS(enabled As Boolean)
            If Not SupportsPowerThrottling Then Return
            Try
                ApplyProcessEcoQoS(enabled)
            Catch ex As Exception
                DiagnosticLogService.LogException("Power.EcoQoS", ex)
            End Try
        End Sub

        <SupportedOSPlatform("windows")>
        Private Shared Sub ApplyProcessEcoQoS(enabled As Boolean)
            Dim state As New PowerThrottlingState With {
                .Version = PowerThrottlingCurrentVersion,
                .ControlMask = PowerThrottlingExecutionSpeed,
                .StateMask = If(enabled, PowerThrottlingExecutionSpeed, 0UI)
            }
            Dim size = CUInt(Marshal.SizeOf(Of PowerThrottlingState)())
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottlingClass, state, size)
        End Sub

        ''' <summary>
        ''' Temporarily enables EcoQoS (<c>ThreadPowerThrottling</c>) on the current worker thread
        ''' so Windows 11 schedules background work on efficiency cores. Safe to call on thread-pool
        ''' threads: disposing the returned scope clears the throttling override before reuse.
        ''' </summary>
        Public Shared Function BeginBackgroundEcoQoS() As IDisposable
            If Not SupportsPowerThrottling Then Return NoOpScope.Instance
            Try
                If ApplyThreadEcoQoS(True) Then Return New ThreadEcoQoSScope()
            Catch
            End Try
            Return NoOpScope.Instance
        End Function

        <SupportedOSPlatform("windows")>
        Private Shared Function ApplyThreadEcoQoS(enabled As Boolean) As Boolean
            Dim state As New PowerThrottlingState With {
                .Version = PowerThrottlingCurrentVersion,
                .ControlMask = PowerThrottlingExecutionSpeed,
                .StateMask = If(enabled, PowerThrottlingExecutionSpeed, 0UI)
            }
            Dim size = CUInt(Marshal.SizeOf(Of PowerThrottlingState)())
            Return SetThreadInformation(GetCurrentThread(), ThreadPowerThrottlingClass, state, size)
        End Function

        Private NotInheritable Class NoOpScope
            Implements IDisposable
            Public Shared ReadOnly Instance As New NoOpScope()
            Public Sub Dispose() Implements IDisposable.Dispose
            End Sub
        End Class

        Private NotInheritable Class ThreadEcoQoSScope
            Implements IDisposable
            Private _disposed As Boolean
            Public Sub Dispose() Implements IDisposable.Dispose
                If _disposed Then Return
                _disposed = True
                If Not SupportsPowerThrottling Then Return
                Try
                    ApplyThreadEcoQoS(False)
                Catch
                End Try
            End Sub
        End Class

    End Class

End Namespace
