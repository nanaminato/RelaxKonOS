using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RelaxKonOS.App.Browser.ViewModels;
using RelaxKonOS.Protocol.Browser;
using System.Text.Json;

namespace RelaxKonOS.App.Browser.Views;

public partial class BrowserSettingsView : UserControl
{
    private static readonly FilePickerFileType BackupType = new("RelaxKonOS") { Patterns = ["*.rkbookmarks"] };

    private async void ExportClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BrowserSettingsViewModel model || TopLevel.GetTopLevel(this) is not { } top) return;
        await model.TransferAsync(async data =>
        {
            using var file = await top.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = model.Text.Get("browser.settings.export"), SuggestedFileName = "bookmarks.rkbookmarks",
                FileTypeChoices = [BackupType], DefaultExtension = "rkbookmarks", ShowOverwritePrompt = true
            });
            if (file is null) return false;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(data.Data);
            return true;
        }, null);
    }

    private async void RestoreClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BrowserSettingsViewModel model || TopLevel.GetTopLevel(this) is not { } top) return;
        await model.TransferAsync(null, async () =>
        {
            using var file = (await top.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = model.Text.Get("browser.settings.restore"), FileTypeFilter = [BackupType]
            })).SingleOrDefault();
            if (file is null) return null;
            if (!file.Name.EndsWith(".rkbookmarks", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            await using var stream = await file.OpenReadAsync();
            var bytes = new byte[BrowserBackup.MaximumBytes + 1];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > BrowserBackup.MaximumBytes) throw new InvalidDataException();
            using var json = JsonDocument.Parse(bytes.AsMemory(0, length));
            if (json.RootElement.GetProperty("Manifest").GetProperty("Domain").GetString() != "browser.bookmarks")
                throw new InvalidDataException();
            return new BrowserBackup(bytes[..length]);
        });
    }

    public BrowserSettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            HomePageBox.Focus();
            HomePageBox.SelectAll();
        };
    }
}
