using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFilePropertiesDialog : Window
{
    public SshLabels Labels { get; }

    public SshFilePropertiesDialog(SshFileEntry entry, ISystemLanguage language)
    {
        Labels = new SshLabels(language);
        InitializeComponent();
        Title = SshFilesLocalization.Get(language, "ssh_files.properties", "Properties");
        NameText.Text = entry.Name;
        PathText.Text = entry.Path;
        TypeText.Text = entry.Kind;
        SizeText.IsVisible = SizeLabel.IsVisible = !entry.IsDirectory;
        SizeText.Text = entry.SizeText;
        ModifiedText.Text = entry.ModifiedText;
        Opened += (_, _) => CloseButton.Focus();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    private async void CopyPath_Click(object? sender, RoutedEventArgs e)
    {
        CopyPath.IsEnabled = false;
        CopyError.IsVisible = false;
        try
        {
            if (Clipboard is null) { CopyError.IsVisible = true; return; }
            await Clipboard.SetTextAsync(PathText.Text);
            CopyPath.Content = Labels.Get("ssh_files.copied");
        }
        catch (Exception)
        {
            CopyPath.Content = Labels.Get("ssh_files.copy_path");
            CopyError.IsVisible = true;
        }
        finally { CopyPath.IsEnabled = true; }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
