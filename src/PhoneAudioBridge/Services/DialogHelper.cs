using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PhoneAudioBridge.Services;

internal static partial class DialogHelper
{
    public static async Task ShowMessageAsync(FrameworkElement owner, string title, string message, string closeText = "知道了")
    {
        if (owner.XamlRoot is null)
        {
            return;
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
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Close,
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // A second dialog opened concurrently is not a fatal condition.
        }
    }
}
