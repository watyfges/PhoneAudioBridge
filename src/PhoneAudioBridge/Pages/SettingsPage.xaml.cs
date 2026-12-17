using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhoneAudioBridge.Controls;
using PhoneAudioBridge.Models;
using PhoneAudioBridge.Services;

namespace PhoneAudioBridge.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _subscribed;
    private bool _busy;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    private AppController Controller => App.Controller;

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _subscribed = true;
            Controller.StateChanged += Controller_StateChanged;
        }

        RefreshUi();
    }

    private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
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
        if (!_subscribed)
        {
            return;
        }

        var c = Controller.Components;

        SetComponent(WiredEnginePill, c.WiredEngineAvailable, c.WiredEngineAvailable ? "已就绪" : "不可用");
        WiredEngineDetail.Text = c.WiredDetail;

        SetComponent(AirPlayEnginePill, c.AirPlayEngineAvailable, c.AirPlayEngineAvailable ? "已就绪" : "不可用");
        AirPlayEngineDetail.Text = c.AirPlayDetail;

        if (!c.BonjourInstalled)
        {
            BonjourPill.Text = "未安装";
            BonjourPill.Tone = PillTone.Danger;
        }
        else if (c.BonjourRunning)
        {
            BonjourPill.Text = "运行中";
            BonjourPill.Tone = PillTone.Success;
        }
        else
        {
            BonjourPill.Text = "未运行";
            BonjourPill.Tone = PillTone.Warning;
        }

        BonjourDetail.Text = c.BonjourDetail;
        BonjourActionButton.Visibility = c.BonjourInstalled && !c.BonjourRunning && !_busy
            ? Visibility.Visible
            : Visibility.Collapsed;
        BonjourActionButton.IsEnabled = !_busy;

        var driver = c.Driver;
        if (!driver.CheckSucceeded)
        {
            DriverPill.Text = "未检测";
            DriverPill.Tone = PillTone.Idle;
        }
        else if (driver.IsInstalled)
        {
            DriverPill.Text = "已安装";
            DriverPill.Tone = PillTone.Success;
        }
        else
        {
            DriverPill.Text = string.IsNullOrWhiteSpace(driver.ShortLabel) ? "未安装" : driver.ShortLabel;
            DriverPill.Tone = PillTone.Warning;
        }

        DriverDetail.Text = driver.Detail;
        DriverInstallButton.Visibility = !driver.IsInstalled && driver.CanInstall && Controller.WiredState.Devices.Count > 0 && !_busy
            ? Visibility.Visible
            : Visibility.Collapsed;
        DriverInstallButton.IsEnabled = !_busy;
        DriverUninstallButton.Visibility = driver.CanUninstall && !_busy
            ? Visibility.Visible
            : Visibility.Collapsed;
        DriverUninstallButton.IsEnabled = !_busy && !Controller.WiredState.IsListening;

        DataPathText.Text = Controller.Store.DataDirectory;
        AboutVersionText.Text = "版本 " + GetVersion();
        RecheckButton.IsEnabled = !_busy;
    }

    private static void SetComponent(StatusPill pill, bool ok, string text)
    {
        pill.Text = text;
        pill.Tone = ok ? PillTone.Success : PillTone.Danger;
    }

    private static string GetVersion()
    {
        var assembly = typeof(App).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    private async void RecheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        RefreshUi();
        try
        {
            await Controller.RecheckComponentsAsync();
        }
        catch (Exception exception)
        {
            Controller.Store.TryWriteErrorLog("Recheck components", exception);
            await DialogHelper.ShowMessageAsync(this, "重新检测失败", exception.Message);
        }
        finally
        {
            _busy = false;
            RefreshUi();
        }
    }

    private async void BonjourActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        RefreshUi();
        try
        {
            var running = await Controller.TryEnsureBonjourAsync();
            if (!running)
            {
                await DialogHelper.ShowMessageAsync(
                    this,
                    "无法启动 Apple Bonjour 服务",
                    "启动系统服务需要管理员许可，并且系统中必须已安装 Apple Bonjour。\n\n" +
                    "请在弹出的用户账户控制窗口中选择“是”；若未出现提示，请确认已安装 Apple Devices 或 iTunes。\n\n" +
                    "完成后点击“重新检测”。");
            }
        }
        catch (Exception exception)
        {
            Controller.Store.TryWriteErrorLog("Ensure Bonjour", exception);
            await DialogHelper.ShowMessageAsync(this, "无法启动 Apple Bonjour 服务", exception.Message);
        }
        finally
        {
            _busy = false;
            RefreshUi();
        }
    }

    private void DriverInstallButton_Click(object sender, RoutedEventArgs e)
    {
        Controller.LaunchDriverHelper();
    }

    private async void DriverUninstallButton_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = await DialogHelper.ConfirmAsync(
            this,
            "恢复 Apple 原生 USB 驱动？",
            "这会移除 Apple USB 父设备上的 libusb0 过滤绑定，让 iPhone 重新使用 Apple 原生 USB 驱动。\n\n" +
            "• 完成后需要重新插拔 iPhone；\n" +
            "• 在重新安装驱动之前，有线聆听将不可用；\n" +
            "• 不会删除系统里其他程序共用的 libusb0 运行库或服务；\n" +
            "• 需要管理员权限，会再出现一次 UAC 提示。\n\n" +
            "建议先点“停止聆听”并关闭无线接收器。确定继续吗？",
            "恢复原生驱动");
        if (!confirmed)
        {
            return;
        }

        Controller.LaunchDriverUninstaller();
    }

    private void OpenSoundSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        StartShell("ms-settings:sound");
    }

    private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
    {
        StartShell(Controller.Store.DataDirectory);
    }

    private void OpenLicensesButton_Click(object sender, RoutedEventArgs e)
    {
        var path = SettingsStore.FindLicensesDirectory();
        if (path is null)
        {
            _ = DialogHelper.ShowMessageAsync(this, "未找到许可目录", "便携包中应包含 licenses 文件夹。请重新解压完整的发行包。");
            return;
        }

        StartShell(path);
    }

    private void OpenReadmeButton_Click(object sender, RoutedEventArgs e)
    {
        var path = SettingsStore.FindReadme();
        if (path is null)
        {
            _ = DialogHelper.ShowMessageAsync(this, "未找到使用说明", "便携包中应包含 使用说明.md。请重新解压完整的发行包。");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            _ = DialogHelper.ShowMessageAsync(this, "无法打开使用说明", exception.Message + "\n\n文件位置：" + path);
        }
    }

    private void StartShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            _ = DialogHelper.ShowMessageAsync(this, "无法打开", exception.Message + "\n\n目标：" + target);
        }
    }
}
