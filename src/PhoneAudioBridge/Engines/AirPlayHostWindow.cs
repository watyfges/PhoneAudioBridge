using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PhoneAudioBridge.Engines;

/// <summary>
/// A tiny, never-shown top-level Win32 window. AirPlayCore's ap_start() needs a
/// real top-level HWND and creates its hidden video child under it. The smoke
/// harness proved a hidden WS_POPUP host keeps mirroring audio fully invisible.
/// It must live on the UI thread so the WinUI message pump services its child.
/// </summary>
internal sealed class AirPlayHostWindow : IDisposable
{
    private const string ClassName = "PhoneAudioBridge.AirPlayHiddenHost";
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    private static readonly WndProcDelegate WndProc = DefWindowProcW;
    private nint _hwnd;
    private bool _classRegistered;

    public AirPlayHostWindow()
    {
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSW
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProc),
            hInstance = instance,
            lpszClassName = ClassName,
        };

        var atom = RegisterClassW(ref wc);
        if (atom == 0)
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 1410) // ERROR_CLASS_ALREADY_EXISTS
            {
                throw new Win32Exception(error, "无法注册 AirPlay 隐藏窗口类。");
            }
        }
        else
        {
            _classRegistered = true;
        }

        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            ClassName,
            "PhoneAudioBridge.AirPlayHiddenHost",
            WS_POPUP | WS_CLIPCHILDREN,
            -32000,
            -32000,
            64,
            64,
            IntPtr.Zero,
            IntPtr.Zero,
            instance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            Dispose();
            throw new Win32Exception(error, "无法创建 AirPlay 隐藏宿主窗口。");
        }
        // Deliberately never call ShowWindow.
    }

    public nint Handle => _hwnd;

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_classRegistered)
        {
            UnregisterClassW(ClassName, GetModuleHandleW(null));
            _classRegistered = false;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WndProcDelegate(nint hwnd, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSW
    {
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WNDCLASSW windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, nint instance);
}
