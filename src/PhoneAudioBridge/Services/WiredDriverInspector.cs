using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PhoneAudioBridge.Services;

internal sealed record WiredDriverInspection(
    bool RuntimeServiceInstalled,
    IReadOnlyList<string> BoundAppleParents,
    bool InstallerAvailable,
    string? InstallerPath,
    bool QuerySucceeded,
    string? Error)
{
    public bool HasBoundFilter => BoundAppleParents.Count > 0;
}

/// <summary>
/// Read-only view of the libusb-win32 upper-filter state on Apple USB parents.
/// Mirrors the detection rules in engine/WiredCapture/driver/Install-WiredAudioFilter.ps1.
/// The actual per-device readiness is confirmed by the native read-only probe.
/// </summary>
internal static class WiredDriverInspector
{
    private static readonly Regex AllowedAppleParent = new(
        @"^VID_05AC&PID_(1290|1291|1292|1293|1294|1297|1299|129A|129C|129D|129E|129F|12A0|12A1|12A2|12A3|12A4|12A5|12A6|12A8|12A9|12AA|12AB|12AC)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static WiredDriverInspection Inspect()
    {
        var bound = new List<string>();
        var runtimeService = false;
        string? error = null;

        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            runtimeService = services?.OpenSubKey("libusb0") is not null;
        }
        catch (Exception exception)
        {
            error = "无法读取 libusb0 服务状态：" + exception.Message;
        }

        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb is not null)
            {
                foreach (var vendor in usb.GetSubKeyNames())
                {
                    if (!AllowedAppleParent.IsMatch(vendor))
                    {
                        continue;
                    }

                    using var vendorKey = usb.OpenSubKey(vendor);
                    if (vendorKey is null)
                    {
                        continue;
                    }

                    foreach (var instance in vendorKey.GetSubKeyNames())
                    {
                        try
                        {
                            using var instanceKey = vendorKey.OpenSubKey(instance);
                            if (instanceKey?.GetValue("UpperFilters") is not { } value)
                            {
                                continue;
                            }

                            var filters = value switch
                            {
                                string[] array => array,
                                string single => new[] { single },
                                _ => Array.Empty<string>(),
                            };

                            if (filters.Any(f => string.Equals(f, "libusb0", StringComparison.OrdinalIgnoreCase)))
                            {
                                bound.Add($@"USB\{vendor}\{instance}");
                            }
                        }
                        catch
                        {
                            // A single unreadable Enum key must not hide other bindings.
                        }
                    }
                }
            }
        }
        catch (Exception exception)
        {
            error ??= "无法读取 USB 过滤驱动状态：" + exception.Message;
        }

        var installer = FindInstaller();
        return new WiredDriverInspection(
            runtimeService,
            bound,
            installer is not null,
            installer,
            error is null,
            error);
    }

    public static string? FindInstaller()
    {
        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDirectory, "driver", "Install-WiredAudioFilter.ps1"),
            Path.Combine(baseDirectory, "engine", "WiredCapture", "driver", "Install-WiredAudioFilter.ps1"),
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string? FindUninstaller()
    {
        var installer = FindInstaller();
        if (installer is null)
        {
            return null;
        }

        var candidate = Path.Combine(Path.GetDirectoryName(installer)!, "Uninstall-WiredAudioFilter.ps1");
        return File.Exists(candidate) ? candidate : null;
    }
}
