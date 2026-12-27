using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.Server.Stateless;

// --- C07 Browser & C08 EventAlerts ---
internal sealed record BrowserBookmark(string Title, string Url);
internal sealed record BrowserExportBundle(IReadOnlyList<BrowserBookmark> Bookmarks);

internal static class BrowserStateBoundary
{
    internal const string BookmarkDomain = "browser.bookmarks";

    internal static bool ValidBackup(BrowserExportBundle? bundle) =>
        bundle?.Bookmarks is { Count: <= BrowserBackup.MaximumBookmarks } entries &&
        SanitizeImport(bundle).Bookmarks.Count == entries.Count;

    internal static bool IsSafe(string? url) =>
        url is { Length: > 0 and <= 8192 } && !url.Any(char.IsControl) && !url.Contains('\\') &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length != 0 && uri.UserInfo.Length == 0 &&
        uri.IsWellFormedOriginalString();

    internal static BrowserExportBundle SanitizeImport(BrowserExportBundle input) =>
        new(input.Bookmarks.Where(b => b is not null && b.Title is { Length: <= 8192 } && IsSafe(b.Url))
            .DistinctBy(b => b.Url, StringComparer.Ordinal).ToArray());
}

internal static class EventAlertBoundary
{
    internal static bool CanProject(DateTimeOffset occurredAt, DateTimeOffset baseline, DateTimeOffset? latest) =>
        occurredAt >= baseline && (latest is null || occurredAt >= latest);
}
