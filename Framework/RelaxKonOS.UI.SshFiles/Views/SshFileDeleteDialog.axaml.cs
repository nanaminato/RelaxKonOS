using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileDeleteDialog : Window
{
    public SshLabels Labels { get; }

    public SshFileDeleteDialog(IReadOnlyList<SshFileEntry> entries, ISystemLanguage language)
    {
        Labels = new SshLabels(language);
        InitializeComponent();
        Title = SshFilesLocalization.Get(language, "ssh_files.confirm_delete", "Confirm delete");
        PromptText.Text = string.Format(SshFilesLocalization.Get(language, "ssh_files.delete_prompt",
            "Permanently delete {0} selected items and their contents?"), entries.Count);
        TargetPaths.Text = string.Join(Environment.NewLine, entries.Select(entry => entry.Path));
        Opened += (_, _) => CancelButton.Focus();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close(false);
        }, RoutingStrategies.Tunnel);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
    private void Delete_Click(object? sender, RoutedEventArgs e) => Close(true);
}
