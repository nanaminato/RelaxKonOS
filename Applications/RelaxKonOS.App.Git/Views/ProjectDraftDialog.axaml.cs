using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.App.Git;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Git.Views;

internal sealed record ProjectDraftFile(string Path, string Name, string Folder)
{
    public bool HasFolder => Folder.Length > 0;

    public static ProjectDraftFile[] Describe(IReadOnlyList<string> paths)
    {
        var files = paths.Select(path =>
        {
            var end = path.LastIndexOfAny(['/', '\\']);
            var name = path[(end + 1)..];
            if (end < 0) return new ProjectDraftFile(path, name, string.Empty);
            var folder = end == 0 || end == 2 && path[1] == ':' ? path[..(end + 1)] : path[..end];
            return new ProjectDraftFile(path, name, folder);
        }).ToArray();

        // Prepend ancestors only while sibling labels still collide. Keep the original separators.
        var starts = files.Select(file => file.Folder.Length == 0 ? 0 :
            file.Folder.TrimEnd('/', '\\').LastIndexOfAny(['/', '\\']) + 1).ToArray();
        var candidates = Enumerable.Range(0, files.Length).Where(i => files[i].HasFolder).ToArray();
        while (candidates.Length > 0)
        {
            var collisions = candidates.GroupBy(i => (files[i].Name, Suffix: files[i].Folder[starts[i]..].Replace('\\', '/')))
                .Where(group => group.Count() > 1 && group.Any(i => starts[i] > 0))
                .SelectMany(group => group).ToArray();
            foreach (var i in collisions)
                if (starts[i] > 0) starts[i] = files[i].Folder[..(starts[i] - 1)].LastIndexOfAny(['/', '\\']) + 1;
            candidates = collisions;
        }
        for (var i = 0; i < files.Length; i++)
            files[i] = files[i] with { Folder = files[i].Folder[starts[i]..] };
        return files;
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
        DataContext = new ProjectDraftPrompt(ProjectDraftFile.Describe(paths), localize);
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
