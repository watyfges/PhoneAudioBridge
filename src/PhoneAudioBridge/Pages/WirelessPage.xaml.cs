using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PhoneAudioBridge.Controls;
using PhoneAudioBridge.Models;
using PhoneAudioBridge.Services;

namespace PhoneAudioBridge.Pages;

public sealed partial class WirelessPage : Page
{
    private bool _updating;
    private bool _subscribed;

    public WirelessPage()
    {
        InitializeComponent();
        Loaded += WirelessPage_Loaded;
        Unloaded += WirelessPage_Unloaded;
    }

    private AppController Controller => App.Controller;

    private void WirelessPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _subscribed = true;
            Controller.StateChanged += Controller_StateChanged;
        }

        RefreshUi();
    }

    private void WirelessPage_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _subscribed = false;
            Controller.StateChanged -= Controller_StateChanged;
        }
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(RefreshUi);
    }

    private void RefreshUi()
    {
        if (!_subscribed || _updating)
        {
            return;
        }

        _updating = true;
        try
        {
            var s = Controller.WirelessState;
            var settings = Controller.Settings;
            var components = Controller.Components;

            // ---- Receiver name ------------------------------------------------
            var nameIsValid = AppSettings.IsValidReceiverName(ReceiverNameBox.Text);
            if (ReceiverNameBox.FocusState == FocusState.Unfocused)
            {
                if (!string.Equals(ReceiverNameBox.Text, s.ReceiverName, StringComparison.Ordinal))
                {
                    ReceiverNameBox.Text = s.ReceiverName;
                }

                nameIsValid = true;
            }

            ReceiverNameBox.IsEnabled = s.EngineAvailable && !s.IsEnabled && !s.IsBusy;
            if (s.IsEnabled)
            {
                SetNameHint("接收器运行中，关闭后可修改名称。", isError: false);
            }
            else if (!nameIsValid)
            {
                SetNameHint(
                    AppSettings.GetReceiverNameError(ReceiverNameBox.Text) ?? "名称不可用。",
                    isError: true);
            }
            else
            {
                SetNameHint("显示在 iPhone 的 AirPlay 列表中，最多 24 个字符；不支持中文。", isError: false);
            }

            // ---- Switch ---------------------------------------------------------
            if (ReceiverSwitch.IsOn != s.IsEnabled)
            {
                ReceiverSwitch.IsOn = s.IsEnabled;
            }

            ReceiverSwitch.IsEnabled = s.EngineAvailable && !s.IsBusy;
            ReceiverSwitch.OnContent = s.IsBusy && !s.IsEnabled ? "启动中" : "已开启";
            ReceiverSwitch.OffContent = "已关闭";

            // ---- Hero text + pill ------------------------------------------------
            string title;
            string description;
            string pillText;
            PillTone pillTone;

            if (!s.EngineAvailable)
            {
                title = "AirPlay 接收核心不可用";
                description = "未能加载无线接收组件。请检查程序目录是否完整，或重新下载便携包。";
                pillText = "不可用";
                pillTone = PillTone.Danger;
            }
            else if (s.IsBusy)
            {
                title = s.IsEnabled ? "正在准备接收器…" : "正在停止接收器…";
                description = s.IsEnabled
                    ? "正在启动本地 AirPlay 服务并广播到局域网。若系统弹出管理员许可，请选择“是”以启动 Apple Bonjour。"
                    : "正在结束当前会话并释放 AirPlay 端口。";
                pillText = s.IsEnabled ? "启动中" : "停止中";
                pillTone = PillTone.Warning;
            }
            else if (s.IsEnabled && s.IsConnected)
            {
                title = "iPhone 已连接";
                description = string.IsNullOrWhiteSpace(s.ClientName)
                    ? "声音正在通过 AirPlay 送到电脑扬声器。"
                    : $"正在接收 {s.ClientName} 的 AirPlay 声音。";
                pillText = "已连接";
                pillTone = PillTone.Success;
            }
            else if (s.IsEnabled)
            {
                title = "等待 iPhone 连接";
                description = $"接收器「{s.ReceiverName}」已就绪。请在 iPhone 控制中心选择它。";
                pillText = "正在广播";
                pillTone = PillTone.Active;
            }
            else if (!string.IsNullOrWhiteSpace(s.ErrorMessage))
            {
                title = "未能开启 AirPlay 接收";
                description = s.ErrorMessage!;
                pillText = "启动失败";
                pillTone = PillTone.Danger;
            }
            else
            {
                title = "接收器已关闭";
                description = "开启后，这台电脑会出现在 iPhone 的 AirPlay 列表中。";
                pillText = "未开启";
                pillTone = PillTone.Idle;
            }

            HeroTitle.Text = title;
            HeroDescription.Text = description;
            WirelessStatusPill.Text = pillText;
            WirelessStatusPill.Tone = pillTone;

            // ---- Inline issues --------------------------------------------------
            if (!s.EngineAvailable)
            {
                ShowInfoBar(InfoBarSeverity.Error, "AirPlay 接收核心不可用", s.EngineDetail);
            }
            else if (!string.IsNullOrWhiteSpace(s.ErrorMessage))
            {
                ShowInfoBar(InfoBarSeverity.Error, "AirPlay 接收器没有开启", s.ErrorMessage!);
            }
            else
            {
                WirelessInfoBar.IsOpen = false;
            }

            // ---- Live panel ------------------------------------------------------
            LivePanel.Visibility = s.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (s.IsConnected)
            {
                ConnectionPill.Text = "已连接";
                ConnectionPill.Tone = PillTone.Success;
                if (!string.IsNullOrWhiteSpace(s.TrackTitle))
                {
                    NowPlayingTitle.Text = s.TrackTitle!;
                    var subtitle = string.IsNullOrWhiteSpace(s.TrackArtist) ? s.ClientName : s.TrackArtist;
                    NowPlayingSubtitle.Text = string.IsNullOrWhiteSpace(subtitle) ? "正在通过 AirPlay 播放" : subtitle!;
                }
                else
                {
                    NowPlayingTitle.Text = "正在接收 iPhone 声音";
                    NowPlayingSubtitle.Text = string.IsNullOrWhiteSpace(s.ClientName)
                        ? "通过 AirPlay 播放到电脑扬声器。"
                        : s.ClientName;
                }
            }
            else if (s.IsEnabled)
            {
                ConnectionPill.Text = s.IsBusy ? "启动中" : "等待连接";
                ConnectionPill.Tone = s.IsBusy ? PillTone.Warning : PillTone.Active;
                NowPlayingTitle.Text = s.IsBusy ? "正在准备接收器…" : "等待 iPhone 连接…";
                NowPlayingSubtitle.Text = s.IsBusy
                    ? "马上就会出现在 iPhone 的 AirPlay 列表里。"
                    : "接收器正在局域网中广播。";
            }

            HeroEqualizer.IsActive = s.IsEnabled && s.IsConnected && !settings.WirelessMuted && settings.WirelessVolume > 0;
            HeroEqualizer.Visibility = s.IsEnabled && s.IsConnected ? Visibility.Visible : Visibility.Collapsed;

            var volume = Math.Clamp(settings.WirelessVolume, 0, 100);
            if (Math.Abs(WirelessVolumeSlider.Value - volume) > 0.01)
            {
                WirelessVolumeSlider.Value = volume;
            }

            WirelessVolumeSlider.IsEnabled = s.IsEnabled;
            WirelessMuteButton.IsEnabled = s.IsEnabled;
            WirelessVolumeText.Text = $"{(int)Math.Round(volume)}%";
            WirelessMuteIcon.Glyph = settings.WirelessMuted ? "\uE74F" : "\uE767";
            WirelessMuteButton.Opacity = settings.WirelessMuted ? 0.55 : 1.0;
        }
        finally
        {
            _updating = false;
        }
    }

    private void SetNameHint(string text, bool isError)
    {
        ReceiverNameHint.Text = text;
        if (ThemeBrushes.Get(isError ? "DangerBrush" : "TextFillColorSecondaryBrush") is { } brush)
        {
            ReceiverNameHint.Foreground = brush;
        }
    }

    private void ShowInfoBar(InfoBarSeverity severity, string title, string message)
    {
        WirelessInfoBar.Severity = severity;
        WirelessInfoBar.Title = title;
        WirelessInfoBar.Message = message;
        WirelessInfoBar.IsOpen = true;
    }

    private async void ReceiverSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        if (Controller.WirelessState.IsBusy)
        {
            return;
        }

        try
        {
            await Controller.SetWirelessEnabledAsync(ReceiverSwitch.IsOn);
        }
        catch (Exception exception)
        {
            Controller.Store.TryWriteErrorLog("Toggle wireless receiver", exception);
            ShowInfoBar(InfoBarSeverity.Error, "AirPlay 接收器出错", exception.Message);
            RefreshUi();
        }
    }

    private void ReceiverNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        var text = ReceiverNameBox.Text;
        if (AppSettings.IsValidReceiverName(text))
        {
            Controller.ApplyReceiverName(text);
            SetNameHint("显示在 iPhone 的 AirPlay 列表中，最多 24 个字符；不支持中文。", isError: false);
        }
        else
        {
            SetNameHint(
                AppSettings.GetReceiverNameError(text) ?? "名称不可用。",
                isError: true);
        }
    }

    private void ReceiverNameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var current = ReceiverNameBox.Text.Trim();
        var fallback = Controller.Settings.ReceiverName;
        var target = AppSettings.IsValidReceiverName(current)
            ? AppSettings.NormalizeReceiverName(current)
            : fallback;
        Controller.ApplyReceiverName(target);
        _updating = true;
        try
        {
            if (!string.Equals(ReceiverNameBox.Text, target, StringComparison.Ordinal))
            {
                ReceiverNameBox.Text = target;
            }
        }
        finally
        {
            _updating = false;
        }

        RefreshUi();
    }

    private void WirelessVolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        Controller.SetWirelessVolume(e.NewValue);
    }

    private void WirelessMuteButton_Click(object sender, RoutedEventArgs e)
    {
        Controller.ToggleWirelessMute();
    }
}
