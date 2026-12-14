namespace RelaxKonOS.Client.Apps.Explorer.Models;

/// <summary>Remote paths must be parsed independently of the client operating system.</summary>
public sealed class ExplorerBreadcrumb(string label, string? path) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private string _label = label;
    public string Label { get => _label; internal set => SetProperty(ref _label, value); }
    public string? Path { get; } = path;

    public static bool IsRoot(string path) => FromPath(path).Count <= 1;

    public static IReadOnlyList<ExplorerBreadcrumb> FromPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return [];
        var windows = ExplorerPath.IsWindows(path);
        var separator = windows ? '\\' : '/';
        var normalized = windows ? path.Replace('/', '\\') : path;
        var segments = normalized.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<ExplorerBreadcrumb>();
        string current;
        int start;
        if (normalized.StartsWith("\\\\", StringComparison.Ordinal))
        {
            // A UNC share is the navigation root; do not manufacture a server-only folder.
            if (segments.Length < 2) return [new ExplorerBreadcrumb(path, path)];
            current = "\\\\" + segments[0] + "\\" + segments[1];
            start = 2;
        }
        else if (windows && normalized.Length >= 2 && normalized[1] == ':')
        {
            current = normalized[..2] + "\\";
            start = 1;
        }
        else
        {
            current = "/";
            start = 0;
        }
        result.Add(new ExplorerBreadcrumb(current, current));
        foreach (var segment in segments.Skip(start))
        {
            current = current.TrimEnd(separator) + separator + segment;
            result.Add(new ExplorerBreadcrumb(segment, current));
        }
        return result;
    }

    public static string? ParentPath(string path)
    {
        var breadcrumbs = FromPath(path);
        return breadcrumbs.Count > 1 ? breadcrumbs[^2].Path : null;
    }
}
