using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PhoneAudioBridge.Models;
using PhoneAudioBridge.Pages;
using PhoneAudioBridge.Services;
using Windows.Graphics;
using WinRT.Interop;

namespace PhoneAudioBridge;

public sealed partial class MainWindow : Window
{
    private const string WindowTitle = "声桥 — iPhone 音频投送";
    private readonly AppController _controller;
    private Type? _currentPageType;
    private bool _isClosed;

    public MainWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        Title = WindowTitle;
        ConfigureWindow();

        _controller.StateChanged += Controller_StateChanged;
        Closed += MainWindow_Closed;
        UpdateSidebar();
    }

    private void ConfigureWindow()
    {
        // Mica on Windows 11; WinUI falls back to a solid backdrop on Windows 10.
        try
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        catch
        {
            SystemBackdrop = null;
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        // AppWindow sizes are physical pixels while XAML is laid out in DIPs.
        // Scale the target DIP size by the window's DPI so the layout gets the
        // same 1240 x 840 logical canvas at 100%, 150% and 175% scaling.
        var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var logicalWorkWidth = area.Width / scale;
        var logicalWorkHeight = area.Height / scale;
        var logicalWidth = Math.Clamp(logicalWorkWidth - 48, 960, 1240);
        var logicalHeight = Math.Clamp(logicalWorkHeight - 48, 660, 840);
        var width = (int)Math.Round(logicalWidth * scale);
        var height = (int)Math.Round(logicalHeight * scale);
        AppWindow.Resize(new SizeInt32(width, height));
        AppWindow.Move(new PointInt32(
            area.X + Math.Max(0, (area.Width - width) / 2),
            area.Y + Math.Max(0, (area.Height - height) / 2)));

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        try
        {
            var titleBar = AppWindow.TitleBar;
            if (titleBar is not null)
            {
                titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBar.ButtonHoverBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                titleBar.ButtonPressedBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(40, 0, 0, 0);
            }
        }
        catch
        {
            // Caption-button tinting is cosmetic and unavailable on older builds.
        }

        NavigateTo("wired");
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            NavigateTo(tag);
        }
    }

    private void NavigateTo(string tag)
    {
        var pageType = tag switch
        {
            "wireless" => typeof(WirelessPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(WiredPage),
        };

        if (_currentPageType == pageType)
        {
            return;
        }

        _currentPageType = pageType;
        ContentFrame.Navigate(pageType, null, new SuppressNavigationTransitionInfo());
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(UpdateSidebar);
    }

    private void UpdateSidebar()
    {
        var wired = _controller.WiredState;
        var wireless = _controller.WirelessState;

        string title;
        string detail;
        string dotKey;

        if (wired.IsListening)
        {
            var device = wired.Devices.FirstOrDefault(d => string.Equals(d.Udid, wired.SelectedUdid, StringComparison.Ordinal));
            title = "有线聆听中";
            detail = device?.Name ?? "声音正从电脑扬声器播放。";
            dotKey = "SuccessBrush";
        }
        else if (wireless.IsConnected)
        {
            title = "AirPlay 已连接";
            detail = string.IsNullOrWhiteSpace(wireless.ClientName)
                ? "正在通过 AirPlay 播放 iPhone 声音。"
                : wireless.ClientName;
            dotKey = "SuccessBrush";
        }
        else if (wireless.IsEnabled)
        {
            title = wireless.IsBusy ? "AirPlay 启动中" : "AirPlay 广播中";
            detail = "等待 iPhone 在 AirPlay 列表中选择这台电脑。";
            dotKey = "BrandAccentBrush";
        }
        else if (!string.IsNullOrWhiteSpace(wired.ErrorMessage) || !string.IsNullOrWhiteSpace(wireless.ErrorMessage))
        {
            title = "需要注意";
            detail = !string.IsNullOrWhiteSpace(wired.ErrorMessage)
                ? "打开“有线连接”页查看处理提示。"
                : "打开“无线 AirPlay”页查看处理提示。";
            dotKey = "WarningBrush";
        }
        else
        {
            title = "空闲";
            detail = "选择一种方式开始聆听。";
            dotKey = "IdleBrush";
        }

        SidebarStatusText.Text = title;
        SidebarStatusDetail.Text = detail;
        if (ThemeBrushes.Get(dotKey) is { } brush)
        {
            SidebarStatusDot.Fill = brush;
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        _controller.StateChanged -= Controller_StateChanged;
        _controller.Shutdown();
        App.ReleaseInstance();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
