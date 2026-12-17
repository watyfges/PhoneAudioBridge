using System.Text.Json;
using System.Text.Json.Serialization;
using PhoneAudioBridge.Models;

namespace PhoneAudioBridge.Services;

/// <summary>
/// Portable-first settings storage. Everything app-owned lives under
/// <c>&lt;app&gt;\data</c>; if that folder is read-only we fall back to
/// <c>%LOCALAPPDATA%\PhoneAudioBridge\data</c>.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly object _gate = new();

    public SettingsStore()
    {
        DataDirectory = ResolveDataDirectory();
        SettingsPath = Path.Combine(DataDirectory, "settings.json");
        ErrorLogPath = Path.Combine(DataDirectory, "error.log");
    }

    public string DataDirectory { get; }
    public string SettingsPath { get; }
    public string ErrorLogPath { get; }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.Sanitize();
            return settings;
        }
        catch
        {
            // A damaged settings file must never prevent the app from starting.
            var fallback = new AppSettings();
            fallback.Sanitize();
            return fallback;
        }
    }

    public bool TrySave(AppSettings settings)
    {
        lock (_gate)
        {
            try
            {
                settings.Sanitize();
                Directory.CreateDirectory(DataDirectory);
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var temporary = SettingsPath + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, SettingsPath, overwrite: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void TryWriteErrorLog(string context, Exception exception)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var block =
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {context}\r\n" +
                $"{exception}\r\n\r\n";
            File.AppendAllText(ErrorLogPath, block);
        }
        catch
        {
            // Diagnostics must never take down the app.
        }
    }

    public static string? FindLicensesDirectory()
    {
        foreach (var root in CandidateRoots())
        {
            var candidate = Path.Combine(root, "licenses");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string? FindReadme()
    {
        foreach (var root in CandidateRoots())
        {
            foreach (var relative in new[] { "使用说明.md", Path.Combine("docs", "使用说明.md"), "README.md" })
            {
                var candidate = Path.Combine(root, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateRoots()
    {
        yield return AppContext.BaseDirectory;
        var parent = Directory.GetParent(AppContext.BaseDirectory)?.FullName;
        if (parent is not null)
        {
            yield return parent;
        }
    }

    private static string ResolveDataDirectory()
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "data");
        try
        {
            Directory.CreateDirectory(portable);
            var probe = Path.Combine(portable, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return portable;
        }
        catch
        {
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PhoneAudioBridge",
                "data");
            try
            {
                Directory.CreateDirectory(fallback);
            }
            catch
            {
                // Last resort: keep paths valid even if nothing is writable.
            }

            return fallback;
        }
    }
}
