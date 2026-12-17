using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PhoneAudioBridge.Services;

public enum BonjourServiceState
{
    NotInstalled,
    Stopped,
    StartPending,
    StopPending,
    Running,
    Paused,
    Unknown,
}

public sealed record BonjourStartResult(bool Success, bool Canceled, bool NotInstalled, string Message);

/// <summary>
/// Controls the pre-existing Apple "Bonjour Service". We never install Bonjour.
/// If the service is stopped, the app can request one elevation (UAC) to start
/// it for this Windows session; the elevated request is handled by our own exe
/// in --ensure-bonjour mode, so the main UI never runs as administrator.
/// </summary>
public static class BonjourService
{
    public const string ServiceName = "Bonjour Service";

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const int SC_STATUS_PROCESS_INFO = 0;

    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_START_PENDING = 2;
    private const uint SERVICE_STOP_PENDING = 3;
    private const uint SERVICE_RUNNING = 4;
    private const uint SERVICE_PAUSED = 7;

    private const int ErrorAccessDenied = 5;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorServiceDisabled = 1058;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorCancelled = 1223;

    public static BonjourServiceState QueryState()
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return BonjourServiceState.Unknown;
        }

        try
        {
            var service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist
                    ? BonjourServiceState.NotInstalled
                    : BonjourServiceState.Unknown;
            }

            try
            {
                return MapStatus(GetState(service));
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static bool IsRunning => QueryState() == BonjourServiceState.Running;

    /// <summary>Used by the elevated helper instance and before asking for UAC.</summary>
    public static bool TryStartForElevatedHelper(TimeSpan timeout)
    {
        var state = QueryState();
        if (state == BonjourServiceState.Running)
        {
            return true;
        }

        if (state is BonjourServiceState.NotInstalled or BonjourServiceState.Unknown)
        {
            return false;
        }

        if (!TryStartDirect() && !WaitUntilRunning(TimeSpan.FromMilliseconds(400)))
        {
            return WaitUntilRunning(timeout);
        }

        return WaitUntilRunning(timeout);
    }

    /// <summary>
    /// Ensures the service is running. Tries an in-process start first (works if
    /// the app happens to be elevated), then one UAC-elevated helper launch.
    /// </summary>
    public static async Task<BonjourStartResult> EnsureRunningAsync(TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(12);
        var state = QueryState();
        if (state == BonjourServiceState.Running)
        {
            return Success();
        }

        if (state == BonjourServiceState.NotInstalled)
        {
            return new BonjourStartResult(
                false,
                false,
                true,
                "系统中没有安装 Apple Bonjour。请先安装 Apple Devices 或 iTunes（它们自带 Bonjour），然后重试。");
        }

        if (state == BonjourServiceState.StartPending && await WaitRunningAsync(wait))
        {
            return Success();
        }

        if (await Task.Run(TryStartDirect) || await WaitRunningAsync(TimeSpan.FromMilliseconds(600)))
        {
            if (QueryState() == BonjourServiceState.Running)
            {
                return Success();
            }
        }

        if (QueryState() == BonjourServiceState.Running)
        {
            return Success();
        }

        // One elevation prompt for starting the pre-existing service. The main
        // app stays asInvoker; the --ensure-bonjour helper exits immediately.
        try
        {
            var executable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable))
            {
                return Failure("无法定位声桥程序路径，未能启动 Apple Bonjour 服务。");
            }

            using var helper = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "--ensure-bonjour",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });

            if (helper is null)
            {
                return Failure("未能请求管理员许可，Apple Bonjour 服务没有启动。");
            }

            await helper.WaitForExitAsync();
            if (QueryState() == BonjourServiceState.Running)
            {
                return Success();
            }

            if (helper.ExitCode != 0)
            {
                return Failure("Apple Bonjour 服务未能启动。请确认系统中已安装该服务且未被禁用，然后重试。");
            }
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == ErrorCancelled)
        {
            return new BonjourStartResult(
                false,
                true,
                false,
                "已取消管理员许可，Apple Bonjour 服务未启动。开启 AirPlay 接收需要该服务。");
        }
        catch (Win32Exception exception)
        {
            return Failure("无法请求管理员许可启动 Apple Bonjour 服务：" + exception.Message);
        }
        catch (Exception exception)
        {
            return Failure("启动 Apple Bonjour 服务时出错：" + exception.Message);
        }

        return Failure("Apple Bonjour 服务仍未运行。请到 Windows“服务”中手动启动“Bonjour Service”后重试。");
    }

    public static async Task<bool> WaitRunningAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        do
        {
            if (QueryState() == BonjourServiceState.Running)
            {
                return true;
            }

            await Task.Delay(200);
        }
        while (DateTime.UtcNow < until);

        return QueryState() == BonjourServiceState.Running;
    }

    private static bool WaitUntilRunning(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        do
        {
            if (QueryState() == BonjourServiceState.Running)
            {
                return true;
            }

            Thread.Sleep(200);
        }
        while (DateTime.UtcNow < until);

        return QueryState() == BonjourServiceState.Running;
    }

    private static bool TryStartDirect()
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var service = OpenServiceW(scm, ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                var state = GetState(service);
                if (state == SERVICE_RUNNING)
                {
                    return true;
                }

                if (StartServiceW(service, 0, IntPtr.Zero))
                {
                    return true;
                }

                var error = Marshal.GetLastWin32Error();
                return error == ErrorServiceAlreadyRunning;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static uint GetState(IntPtr service)
    {
        if (!QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, out var status, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
        {
            return 0;
        }

        return status.dwCurrentState;
    }

    private static BonjourServiceState MapStatus(uint state) => state switch
    {
        SERVICE_STOPPED => BonjourServiceState.Stopped,
        SERVICE_START_PENDING => BonjourServiceState.StartPending,
        SERVICE_STOP_PENDING => BonjourServiceState.StopPending,
        SERVICE_RUNNING => BonjourServiceState.Running,
        SERVICE_PAUSED => BonjourServiceState.Paused,
        _ => BonjourServiceState.Unknown,
    };

    private static BonjourStartResult Success() =>
        new(true, false, false, "Apple Bonjour 服务正在运行。");

    private static BonjourStartResult Failure(string message) =>
        new(false, false, false, message);

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scm, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(
        IntPtr service,
        int infoLevel,
        out SERVICE_STATUS_PROCESS status,
        int bufferSize,
        out int bytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(IntPtr service, int argumentCount, IntPtr arguments);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
