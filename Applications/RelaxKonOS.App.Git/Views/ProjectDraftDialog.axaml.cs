using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.App.Git;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Git.Views;

internal sealed record ProjectDraftFile(string Path)
{
    private string Normalized { get; } = Path.Replace('\\', '/');
    public string Name => Normalized[(Normalized.LastIndexOf('/') + 1)..];
    public bool HasFolder => Normalized.Contains('/');
    public string Folder
    {
        get
        {
            var end = Normalized.LastIndexOf('/');
            if (end < 0) return string.Empty;
            if (end == 0 || end == 2 && Normalized[1] == ':') return Path[..(end + 1)];
            return Normalized[..end].Split('/')[^1];
        }
    }
}

internal sealed record ProjectDraftPrompt(IReadOnlyList<ProjectDraftFile> Files, Func<string, string> Labels)
{
    public string Question => string.Format(Labels("git.editor.drafts_message"), Files.Count);
}

public partial class ProjectDraftDialog : UserControl
{
    private readonly Action<EditorDraftAction> _close;
    public ProjectDraftDialog(IReadOnlyList<string> paths, Action<EditorDraftAction> close, Func<string, string> localize)
    {
        _close = close;
        InitializeComponent();
        DataContext = new ProjectDraftPrompt(paths.Select(path => new ProjectDraftFile(path)).ToArray(), localize);
        Loaded += (_, _) => CancelButton.Focus(NavigationMethod.Tab);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            _close(EditorDraftAction.Cancel);
        };
    }
    private void Save_Click(object? sender, RoutedEventArgs e) => _close(EditorDraftAction.Save);
    private void Discard_Click(object? sender, RoutedEventArgs e) => _close(EditorDraftAction.Discard);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => _close(EditorDraftAction.Cancel);
}
