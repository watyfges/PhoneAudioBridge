using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace PhoneAudioBridge.Services;

/// <summary>
/// Resolves the app's small palette at runtime (used by controls that change
/// semantic colours without a XAML visual-state tree).
/// </summary>
internal static class ThemeBrushes
{
    public static Brush? Get(string key)
    {
        try
        {
            return Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
        }
        catch
        {
            return null;
        }
    }
}
