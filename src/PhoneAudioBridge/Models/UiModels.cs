namespace PhoneAudioBridge.Models;

public sealed record WiredDevice(
    string Udid,
    string Name,
    string ProductType,
    string OsVersion,
    bool Ready,
    string Status)
{
    public string DisplayName
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(Name) ? "iPhone" : Name.Trim();
            var suffix = string.Empty;
            if (!string.IsNullOrWhiteSpace(OsVersion))
            {
                suffix = $"iOS {OsVersion}";
            }

            return string.IsNullOrEmpty(suffix) ? name : $"{name} · {suffix}";
        }
    }
}

public enum ActiveMode
{
    None,
    Wired,
    Wireless,
}

public sealed record AppNotice(string Title, string Message, NoticeSeverity Severity);

public enum NoticeSeverity
{
    Informational,
    Success,
    Warning,
    Error,
}

public sealed record DriverState(
    bool IsInstalled,
    bool CanInstall,
    string Detail,
    string ShortLabel,
    bool CheckSucceeded,
    bool CanUninstall = false);

public sealed record ComponentState(
    bool WiredEngineAvailable,
    string WiredDetail,
    bool AirPlayEngineAvailable,
    string AirPlayDetail,
    bool BonjourInstalled,
    bool BonjourRunning,
    string BonjourDetail,
    DriverState Driver);

/// <summary>Everything the pages need to draw the wired tab.</summary>
public sealed record WiredViewState(
    bool EngineAvailable,
    bool IsListening,
    bool IsBusy,
    bool DriverReady,
    bool DriverCheckSucceeded,
    IReadOnlyList<WiredDevice> Devices,
    string? SelectedUdid,
    string? ErrorMessage,
    DateTimeOffset? StartedAt,
    string EngineDetail);

/// <summary>Everything the pages need to draw the wireless tab.</summary>
public sealed record WirelessViewState(
    bool EngineAvailable,
    bool IsEnabled,
    bool IsBusy,
    bool IsConnected,
    string? ClientName,
    string? TrackTitle,
    string? TrackArtist,
    string? ErrorMessage,
    string ReceiverName,
    string EngineDetail);

public sealed record NoticeMessage(string Message, NoticeSeverity Severity);
