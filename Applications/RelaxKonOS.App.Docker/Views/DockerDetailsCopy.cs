using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace RelaxKonOS.App.Docker.Views;

internal static class DockerDetailsCopy
{
    public static async Task CopyAsync(Button button, TextBlock status, DockerText labels, string content)
    {
        button.IsEnabled = false;
        var copied = false;
        try
        {
            if (content.Length > 0 && TopLevel.GetTopLevel(button)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(content);
                copied = true;
            }
        }
        catch (Exception)
        {
            // Clipboard providers can reject writes. Never include the payload in diagnostics.
        }
        finally
        {
            button.IsEnabled = true;
        }
        status.Text = labels.Get(copied ? "docker.details.copied" : "docker.details.copy_failed");
        status.IsVisible = true;
    }
}
