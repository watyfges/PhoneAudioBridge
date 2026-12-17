using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PhoneAudioBridge.Controls;
using PhoneAudioBridge.Models;
using PhoneAudioBridge.Services;

namespace PhoneAudioBridge.Pages;

public sealed partial class WiredPage : Page
{
    private bool _updating;
    private bool _subscribed;
    private DispatcherTimer? _timer;
    private int _timerTick;
    private string _deviceSignature = string.Empty;

    public WiredPage()
    {
        InitializeComponent();
        Loaded += WiredPage_Loaded;
        Unloaded += WiredPage_Unloaded;
    }

    private AppController Controller => App.Controller;

    private void WiredPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _subscribed = true;
            Controller.StateChanged += Controller_StateChanged;
        }

        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick -= Timer_Tick;
        _timer.Tick += Timer_Tick;
        _timer.Start();
        RefreshUi();
    }

    private void WiredPage_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _subscribed = false;
            Controller.StateChanged -= Controller_StateChanged;
        }

        _timer?.Stop();
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(RefreshUi);
    }

    private void Timer_Tick(object? sender, object e)
    {
        var state = Controller.WiredState;
        if (state.IsListening)
        {
            ElapsedText.Text = Controller.FormatWiredElapsed();
        }

        _timerTick++;
        if (_timerTick % 5 == 0 && !state.IsListening && !state.IsBusy)
        {
            _ = Controller.RefreshDevicesSilentlyAsync();
        }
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
            var s = Controller.WiredState;
            var settings = Controller.Settings;
            var components = Controller.Components;
            var selected = s.Devices.FirstOrDefault(d => string.Equals(d.Udid, s.SelectedUdid, StringComparison.Ordinal));

            // ---- Hero text + pill ------------------------------------------------
            string title;
            string description;
            string pillText;
            PillTone pillTone;

            if (s.IsListening)
            {
                title = "正在聆听 iPhone";
                description = selected is null
                    ? "声音正从 Windows 默认扬声器播放。"
                    : $"声音来自 {selected.Name}，正从 Windows 默认扬声器播放。";
                pillText = "聆听中";
                pillTone = PillTone.Success;
            }
            else if (!s.EngineAvailable)
            {
                title = "有线采集引擎不可用";
                description = "未能加载 QuickTime 音频核心。请检查程序目录是否完整，或重新下载便携包。";
                pillText = "不可用";
                pillTone = PillTone.Danger;
            }
            else if (!string.IsNullOrWhiteSpace(s.ErrorMessage))
            {
                title = "有线连接没有成功";
                description = "请查看下方提示，处理后点击“开始聆听”重试。";
                pillText = "遇到问题";
                pillTone = PillTone.Danger;
            }
            else if (!s.IsListening && s.DriverCheckSucceeded && !s.DriverReady && s.Devices.Count > 0 && !components.Driver.IsInstalled)
            {
                title = "还差一步：安装 USB 驱动";
                description = "首次使用有线模式需要安装一次 libusb0 过滤驱动。安装后重新插拔数据线即可。";
                pillText = "需要驱动";
                pillTone = PillTone.Warning;
            }
            else if (!s.IsListening && s.DriverCheckSucceeded && !s.DriverReady && s.Devices.Count > 0 && components.Driver.IsInstalled)
            {
                title = "iPhone 已连接，正在等待 USB 就绪";
                description = "驱动已安装；请稍等片刻再刷新，或重新插拔数据线。";
                pillText = "正在就绪";
                pillTone = PillTone.Warning;
            }
            else if (selected is not null)
            {
                title = "iPhone 已就绪";
                description = $"{selected.DisplayName} 已连接，点击“开始聆听”即可让电脑扬声器出声。";
                pillText = "已连接";
                pillTone = PillTone.Active;
            }
            else
            {
                title = "等待 iPhone 连接";
                description = s.DriverCheckSucceeded && !s.DriverReady && !components.Driver.IsInstalled
                    ? "用数据线连接 iPhone。连接后，声桥会提示安装一次 USB 驱动。"
                    : "用数据线连接 iPhone，解锁屏幕并轻点“信任此电脑”。";
                pillText = "未连接";
                pillTone = PillTone.Idle;
            }

            HeroTitle.Text = title;
            HeroDescription.Text = description;
            WiredStatusPill.Text = pillText;
            WiredStatusPill.Tone = pillTone;

            // ---- Device list ----------------------------------------------------
            var signature = string.Join("|", s.Devices.Select(d => $"{d.Udid}:{d.DisplayName}:{d.Ready}"));
            if (!string.Equals(_deviceSignature, signature, StringComparison.Ordinal))
            {
                _deviceSignature = signature;
                DeviceComboBox.Items.Clear();
                foreach (var device in s.Devices)
                {
                    DeviceComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = device.DisplayName,
                        Tag = device.Udid,
                    });
                }
            }

            var selectedIndex = -1;
            for (var i = 0; i < DeviceComboBox.Items.Count; i++)
            {
                if (DeviceComboBox.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, s.SelectedUdid, StringComparison.Ordinal))
                {
                    selectedIndex = i;
                    break;
                }
            }

            if (DeviceComboBox.SelectedIndex != selectedIndex)
            {
                DeviceComboBox.SelectedIndex = selectedIndex;
            }

            DeviceComboBox.PlaceholderText = !s.EngineAvailable
                ? "引擎不可用"
                : s.DriverCheckSucceeded && !s.DriverReady && s.Devices.Count > 0
                    ? "安装驱动后重新插拔 iPhone"
                    : "未检测到 iPhone";
            DeviceComboBox.IsEnabled = s.EngineAvailable && !s.IsListening && !s.IsBusy;

            // ---- Buttons --------------------------------------------------------
            RefreshButton.IsEnabled = s.EngineAvailable && !s.IsListening && !s.IsBusy;
            var canInstallDriver = !s.IsListening && !s.DriverReady && !components.Driver.IsInstalled
                && components.Driver.CanInstall && s.Devices.Count > 0;
            DriverButton.Visibility = canInstallDriver ? Visibility.Visible : Visibility.Collapsed;
            DriverButton.IsEnabled = canInstallDriver && !s.IsBusy && !s.IsListening;

            var canStart = s.EngineAvailable
                && selected is not null
                && selected.Ready
                && (s.DriverReady || !s.DriverCheckSucceeded || components.Driver.IsInstalled);
            ListenButton.IsEnabled = s.EngineAvailable && !s.IsBusy && (s.IsListening || canStart);
            ListenLabel.Text = s.IsBusy
                ? (s.IsListening ? "正在停止…" : "正在启动…")
                : (s.IsListening ? "停止聆听" : "开始聆听");
            ListenIcon.Glyph = s.IsBusy ? "\uE895" : (s.IsListening ? "\uE71A" : "\uE768");

            // ---- Inline messages ------------------------------------------------
            if (s.IsListening)
            {
                // A listening session is the authority; never show a driver
                // install warning on top of a healthy active stream.
                WiredInfoBar.IsOpen = false;
            }
            else if (!s.EngineAvailable)
            {
                ShowInfoBar(InfoBarSeverity.Error, "有线引擎不可用", s.EngineDetail);
            }
            else if (!string.IsNullOrWhiteSpace(s.ErrorMessage))
            {
                ShowInfoBar(InfoBarSeverity.Error, "无法继续有线聆听", s.ErrorMessage!);
            }
            else if (s.DriverCheckSucceeded && !s.DriverReady && s.Devices.Count > 0 && !components.Driver.IsInstalled)
            {
                ShowInfoBar(
                    InfoBarSeverity.Warning,
                    "需要安装一次 USB 驱动",
                    components.Driver.Detail + " 安装完成后请重新插拔 iPhone；该驱动不需要常驻服务。");
            }
            else
            {
                WiredInfoBar.IsOpen = false;
            }

            // ---- Playback strip --------------------------------------------------
            PlaybackPanel.Opacity = s.IsListening ? 1.0 : 0.55;
            HeroEqualizer.Visibility = s.IsListening ? Visibility.Visible : Visibility.Collapsed;
            HeroEqualizer.IsActive = s.IsListening && !settings.WiredMuted && settings.WiredVolume > 0;
            ElapsedText.Visibility = s.IsListening ? Visibility.Visible : Visibility.Collapsed;
            ElapsedText.Text = s.IsListening ? Controller.FormatWiredElapsed() : "00:00";

            var volume = Math.Clamp(settings.WiredVolume, 0, 100);
            if (Math.Abs(WiredVolumeSlider.Value - volume) > 0.01)
            {
                WiredVolumeSlider.Value = volume;
            }

            WiredVolumeSlider.IsEnabled = s.IsListening;
            WiredMuteButton.IsEnabled = s.IsListening;
            WiredVolumeText.Text = $"{(int)Math.Round(volume)}%";
            WiredMuteIcon.Glyph = settings.WiredMuted ? "\uE74F" : "\uE767";
            WiredMuteButton.Opacity = settings.WiredMuted ? 0.55 : 1.0;
            PlaybackOutputLabel.Text = s.IsListening ? "Windows 默认输出" : "开始聆听后可调节音量";
        }
        finally
        {
            _updating = false;
        }
    }

    private void ShowInfoBar(InfoBarSeverity severity, string title, string message)
    {
        WiredInfoBar.Severity = severity;
        WiredInfoBar.Title = title;
        WiredInfoBar.Message = message;
        WiredInfoBar.IsOpen = true;
    }

    private void DeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        var udid = (DeviceComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        Controller.SelectDevice(udid);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (Controller.WiredState.IsBusy)
        {
            return;
        }

        try
        {
            await Controller.RefreshDevicesAsync();
        }
        catch (Exception exception)
        {
            Controller.Store.TryWriteErrorLog("Refresh wired devices", exception);
            ShowInfoBar(InfoBarSeverity.Error, "刷新设备失败", exception.Message);
        }
    }

    private async void ListenButton_Click(object sender, RoutedEventArgs e)
    {
        if (Controller.WiredState.IsBusy)
        {
            return;
        }

        try
        {
            await Controller.ToggleWiredAsync();
        }
        catch (Exception exception)
        {
            Controller.Store.TryWriteErrorLog("Toggle wired listening", exception);
            ShowInfoBar(InfoBarSeverity.Error, "有线聆听出错", exception.Message);
        }
    }

    private void WiredVolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        Controller.SetWiredVolume(e.NewValue);
    }

    private void WiredMuteButton_Click(object sender, RoutedEventArgs e)
    {
        Controller.ToggleWiredMute();
    }

    private void DriverButton_Click(object sender, RoutedEventArgs e)
    {
        Controller.LaunchDriverHelper();
        RefreshUi();
    }

    private async void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var driverLine = Controller.WiredState.DriverReady
            ? "驱动：已就绪。"
            : "驱动：尚未就绪。首次使用需安装 libusb0 过滤驱动，安装完成后重新插拔数据线。";

        var message =
            "1. 用支持数据传输的数据线连接 iPhone 与电脑（不是仅充电线）。\n\n" +
            "2. 解锁 iPhone，在“要信任此电脑吗？”提示中轻点“信任”，必要时输入锁屏密码。\n\n" +
            "3. 安装并启用驱动后，点“刷新”；选中 iPhone，再点“开始聆听”。\n\n" +
            "4. 第一次启动会短暂切换 iPhone 的 USB 接口，期间可能弹出提示，这是 QuickTime 采集所必需的，属于正常现象。\n\n" +
            "5. 若仍找不到设备：换一个 USB 接口，确认 Apple Mobile Device Service 正在运行，然后重新插拔。\n\n" +
            "6. 如果卡在“正在启动…”或没有声音：先解锁 iPhone 并保持屏幕常亮，重新插拔数据线；仍失败时重启 iPhone，重启后若出现“信任”提示请重新确认。QuickTime 握手对锁屏和手机状态很敏感，这是当前有线方案最不稳定的一步。\n\n" +
            "7. 想恢复 iPhone 的原生 USB 驱动：到“设置 → USB 过滤驱动”点击“恢复原生”，按 UAC 提示执行卸载脚本，然后重新插拔 iPhone。\n\n" +
            driverLine;

        await DialogHelper.ShowMessageAsync(this, "有线连接帮助", message);
    }
}
