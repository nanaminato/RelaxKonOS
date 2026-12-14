using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileNameDialog : Window
{
    public SshLabels Labels { get; }

    private readonly Func<string, Task<bool>> _create;
    private bool _saving;

    public SshFileNameDialog(string directory, ISystemLanguage language, Func<string, Task<bool>> create)
    {
        _create = create;
        Labels = new SshLabels(language);
        InitializeComponent();
        Title = Labels.Get("ssh_files.new_folder");
        CreateButton.Content = Labels.Get("ssh_files.create");
        DirectoryText.Text = directory;
        ToolTip.SetTip(DirectoryText, directory);
        NameEditor.TextChanged += (_, _) =>
        {
            var name = NameEditor.Text;
            var valid = SshFileBrowserView.ValidName(name);
            ErrorText.IsVisible = !string.IsNullOrEmpty(name) && !valid;
            if (ErrorText.IsVisible) ErrorText.Text = NameError(name!);
            CreateButton.IsEnabled = !_saving && valid;
        };
        Opened += (_, _) => NameEditor.Focus();
        Closing += (_, e) =>
        {
            if (_saving && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true;
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!_saving) Close(null);
        }, RoutingStrategies.Tunnel);
    }

    private async void Save_Click(object? sender, RoutedEventArgs e) => await SaveAsync();
    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        if (!_saving) Close(null);
    }

    private async void NameEditor_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (e.KeyModifiers == KeyModifiers.None) await SaveAsync();
    }

    private string NameError(string name) => Labels.Get(name != name.Trim()
        ? "ssh_files.name_whitespace" : "explorer.status.file_name_invalid");

    private async Task SaveAsync()
    {
        var name = NameEditor.Text;
        if (_saving || string.IsNullOrWhiteSpace(name)) return;
        if (!SshFileBrowserView.ValidName(name))
        {
            ShowError(NameError(name));
            return;
        }

        _saving = true;
        CreateButton.Content = Labels.Get("ssh_files.creating");
        ErrorText.IsVisible = false;
        CreateButton.IsEnabled = CancelButton.IsEnabled = NameEditor.IsEnabled = false;
        string? error = null;
        try
        {
            if (!await _create(name)) error = Labels.Get("ssh_files.exists");
        }
        catch (Exception ex) { error = ex.Message; }
        finally { _saving = false; }
        if (!IsVisible) return;
        if (error is null)
        {
            Close(name);
            return;
        }
        CreateButton.Content = Labels.Get("ssh_files.create");
        CreateButton.IsEnabled = CancelButton.IsEnabled = NameEditor.IsEnabled = true;
        ShowError(error);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
        NameEditor.Focus();
        NameEditor.SelectAll();
    }
}
