using System.Text;

namespace PhoneAudioBridge.Models;

/// <summary>User-facing settings. Persisted as small JSON beside the app.</summary>
public sealed class AppSettings
{
    public const string DefaultReceiverName = "PhoneAudio Bridge";

    public double WiredVolume { get; set; } = 70;
    public double WirelessVolume { get; set; } = 75;
    public bool WiredMuted { get; set; }
    public bool WirelessMuted { get; set; }
    public string ReceiverName { get; set; } = DefaultReceiverName;

    public const int MaxReceiverNameChars = 24;
    public const int MaxReceiverNameUtf8Bytes = 50;

    public static string NormalizeReceiverName(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || ContainsChineseOrControl(trimmed))
        {
            return DefaultReceiverName;
        }

        if (trimmed.Length > MaxReceiverNameChars)
        {
            trimmed = trimmed[..MaxReceiverNameChars];
        }

        // AirPlay's DNS-SD instance name is limited to 50 UTF-8 bytes by the
        // native engine. Trim by text elements so we never split a code point.
        while (Encoding.UTF8.GetByteCount(trimmed) > MaxReceiverNameUtf8Bytes && trimmed.Length > 1)
        {
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(trimmed);
            var lastStart = 0;
            while (elements.MoveNext())
            {
                lastStart = elements.ElementIndex;
            }

            trimmed = lastStart > 0 ? trimmed[..lastStart].TrimEnd() : trimmed[..^1];
        }

        return trimmed.Length == 0 ? DefaultReceiverName : trimmed;
    }

    public static bool IsValidReceiverName(string? value)
        => GetReceiverNameError(value) is null;

    /// <summary>
    /// Mirrors the native AirPlayCore validation. The upstream core explicitly
    /// rejects CJK ideographs (IsReceiverNameValid -> IsChineseCodePoint), which
    /// would otherwise silently advertise the default "AirPlay Receiver".
    /// </summary>
    public static string? GetReceiverNameError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "名称不能为空；离开输入框后会恢复为上一个名称。";
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxReceiverNameChars || Encoding.UTF8.GetByteCount(trimmed) > MaxReceiverNameUtf8Bytes)
        {
            return "名称过长，请缩短到 24 个字符、50 字节以内。";
        }

        if (ContainsChineseOrControl(trimmed))
        {
            return "AirPlay 接收器名称不支持中文，请改用英文、数字或符号。";
        }

        return null;
    }

    private static bool ContainsChineseOrControl(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            var codePoint = rune.Value;
            if (codePoint < 0x20 || (codePoint >= 0x7F && codePoint <= 0x9F))
            {
                return true;
            }

            if ((codePoint >= 0x3400 && codePoint <= 0x4DBF) ||
                (codePoint >= 0x4E00 && codePoint <= 0x9FFF) ||
                (codePoint >= 0xF900 && codePoint <= 0xFAFF) ||
                (codePoint >= 0x20000 && codePoint <= 0x2FA1F) ||
                (codePoint >= 0x30000 && codePoint <= 0x323AF))
            {
                return true;
            }
        }

        return false;
    }

    public void Sanitize()
    {
        WiredVolume = Math.Clamp(double.IsFinite(WiredVolume) ? WiredVolume : 70, 0, 100);
        WirelessVolume = Math.Clamp(double.IsFinite(WirelessVolume) ? WirelessVolume : 75, 0, 100);
        ReceiverName = NormalizeReceiverName(ReceiverName);
    }
}
