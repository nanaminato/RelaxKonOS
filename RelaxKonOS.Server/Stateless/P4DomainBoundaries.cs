using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.Server.Stateless;

// --- C03 Certificates (+ B06 WebServers) ---
internal sealed record CertificateAssetState(string Fingerprint, IReadOnlyList<string> Domains, bool HasPrivateKey,
    IReadOnlySet<string> ReferencingSites, bool ExternallyRenewed);

internal static class CertificateIndependenceBoundary
{
    internal static bool CanRenew(CertificateAssetState cert) => cert.HasPrivateKey && !cert.ExternallyRenewed;
    internal static bool CanDeleteForSiteRemoval(CertificateAssetState cert, string removingSiteId) =>
        cert.ReferencingSites.Count == 1 && cert.ReferencingSites.Contains(removingSiteId);
}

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

internal sealed record AlertEvent(string DedupKey, DateTimeOffset OccurredAtUtc, string Summary);
internal sealed record AlertCheckpoint(DateTimeOffset BaselineUtc, IReadOnlySet<string> AcknowledgedKeys, IReadOnlySet<string> SilencedKeys);

internal static class EventAlertBoundary
{
    internal static bool CanProject(DateTimeOffset occurredAt, DateTimeOffset baseline, DateTimeOffset? latest) =>
        occurredAt >= baseline && (latest is null || occurredAt >= latest);

    // On empty DB, establish a fresh baseline so historical logs never trigger a notification storm.
    internal static AlertCheckpoint EstablishBaseline(DateTimeOffset nowUtc) =>
        new(nowUtc, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

    internal static IReadOnlyList<AlertEvent> FilterNotifiable(IEnumerable<AlertEvent> incoming, AlertCheckpoint checkpoint)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<AlertEvent>();
        foreach (var ev in incoming)
        {
            if (!CanProject(ev.OccurredAtUtc, checkpoint.BaselineUtc, null)) continue;
            if (checkpoint.AcknowledgedKeys.Contains(ev.DedupKey) || checkpoint.SilencedKeys.Contains(ev.DedupKey)) continue;
            if (seen.Add(ev.DedupKey)) result.Add(ev);
        }
        return result;
    }
}
