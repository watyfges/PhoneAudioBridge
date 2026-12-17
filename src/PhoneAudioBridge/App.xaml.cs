using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using PhoneAudioBridge.Services;

namespace PhoneAudioBridge;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\PhoneAudioBridge.SingleInstance.v1";
    private const string WindowTitle = "声桥 — iPhone 音频投送";

    private Mutex? _instanceMutex;
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    public static AppController Controller { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Tiny elevated helper mode: launched by BonjourService with Verb=runas
        // when the user enables wireless audio and the installed Bonjour service
        // is stopped. It starts the pre-existing service and exits without ever
        // creating a window or touching the single-instance mutex.
        if (Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--ensure-bonjour", StringComparison.OrdinalIgnoreCase)))
        {
            var started = BonjourService.TryStartForElevatedHelper(TimeSpan.FromSeconds(12));
            Environment.Exit(started ? 0 : 2);
            return;
        }

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;
            ActivateExistingInstance();
            Exit();
            return;
        }

        try
        {
            Controller = new AppController();
            _window = new MainWindow(Controller);
            _window.Activate();
            _ = Controller.InitializeAsync(_window.DispatcherQueue);
        }
        catch (Exception exception)
        {
            LogError("Startup failure", exception);
            MessageBoxW(
                IntPtr.Zero,
                "声桥启动失败。\n\n" + exception.Message + "\n\n错误记录已写入程序目录的 data\\error.log。",
                "声桥",
                0x10);
            Exit();
        }
    }

    public static void ReleaseInstance()
    {
        try
        {
            if (Current is App app)
            {
                app.ReleaseMutexInstance();
            }
        }
        catch
        {
            // The OS releases the mutex when the process exits anyway.
        }
    }

    private void ReleaseMutexInstance()
    {
        var mutex = _instanceMutex;
        _instanceMutex = null;
        try
        {
            mutex?.ReleaseMutex();
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    private static void ActivateExistingInstance()
    {
        var handle = FindWindowW(null, WindowTitle);
        if (handle == IntPtr.Zero)
        {
            return;
        }

        ShowWindowAsync(handle, 9); // SW_RESTORE
        SetForegroundWindow(handle);
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        LogError("Unhandled UI exception", e.Exception);
    }

    private static void LogError(string context, Exception exception)
    {
        try
        {
            new SettingsStore().TryWriteErrorLog(context, exception);
        }
        catch
        {
            // Never let diagnostics mask the original error.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
