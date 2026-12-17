using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PhoneAudioBridge.Services;

internal static partial class DialogHelper
{
    public static async Task<bool> ConfirmAsync(
        FrameworkElement owner,
        string title,
        string message,
        string primaryText,
        string closeText = "取消")
    {
        if (owner.XamlRoot is null)
        {
            return false;
        }

        var content = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 22,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            Title = title,
            Content = content,
            PrimaryButtonText = primaryText,
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Close,
        };

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
    }
}
