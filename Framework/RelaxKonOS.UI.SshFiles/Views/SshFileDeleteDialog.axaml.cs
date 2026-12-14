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
        PromptText.Text = entries.Count == 1
            ? Labels.Get(entries[0] switch
            {
                { IsLink: true } => "ssh_files.delete_link",
                { IsDirectory: true } => "ssh_files.delete_folder",
                _ => "ssh_files.delete_file"
            })
            : string.Format(Labels.Get("ssh_files.delete_selection"), entries.Count);
        var warnings = new List<string>();
        if (entries.Any(entry => entry.IsDirectory && !entry.IsLink))
            warnings.Add(Labels.Get("ssh_files.delete_contents"));
        if (entries.Any(entry => entry.IsLink))
            warnings.Add(Labels.Get("ssh_files.delete_link_note"));
        warnings.Add(Labels.Get(entries.Count > 1 ? "ssh_files.delete_partial" : "ssh_files.delete_irreversible"));
        DeleteImpact.Text = string.Join(" ", warnings);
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
