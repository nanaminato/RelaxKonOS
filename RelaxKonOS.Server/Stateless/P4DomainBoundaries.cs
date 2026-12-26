using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.Server.Stateless;

// --- C05 ProcessGuardian ---
internal enum GuardianOwnershipKind { NativeService = 1, IndependentAgent = 2 }
internal sealed record GuardianWorkloadSummary(string WorkloadId, GuardianOwnershipKind Ownership, string ActiveExecutorId, bool SurvivesPlatformStop);

internal static class GuardianHandoffBoundary
{
    internal static bool CanClaimExclusiveControl(GuardianWorkloadSummary workload, string candidateExecutorId, bool previousStopped) =>
        workload.Ownership == GuardianOwnershipKind.IndependentAgent &&
        !string.IsNullOrWhiteSpace(candidateExecutorId) &&
        (workload.ActiveExecutorId == candidateExecutorId || previousStopped);
}

// --- C06 ComponentCenter ---
internal enum ComponentTrustOrigin { Unknown = 0, SystemPackage = 1, ManualInstall = 2, Managed = 3 }

internal sealed record ComponentInstallReceipt(string HostId, string ComponentId, string Version, string? PreviousVersion,
    ComponentTrustOrigin Origin, string Signature);

internal sealed record ComponentObservationView(string ComponentId, string DiscoveredVersion, ComponentTrustOrigin Origin,
    bool CanAutoCleanup, bool CanRollback);

internal static class ComponentReceiptVerifier
{
    internal static string Sign(ReadOnlySpan<byte> hostKey, string hostId, string componentId, string version,
        string? previousVersion, ComponentTrustOrigin origin) =>
        Convert.ToHexString(HMACSHA256.HashData(hostKey,
            Encoding.UTF8.GetBytes($"RelaxKonOS/C06/receipt/v1|{hostId}|{componentId}|{version}|{previousVersion ?? ""}|{(int)origin}")));

    internal static ComponentObservationView Evaluate(ReadOnlySpan<byte> hostKey, string hostId,
        string componentId, string discoveredVersion, ComponentInstallReceipt? receipt)
    {
        if (receipt == null)
            return new(componentId, discoveredVersion, ComponentTrustOrigin.Unknown, CanAutoCleanup: false, CanRollback: false);

        var expected = Sign(hostKey, hostId, receipt.ComponentId, receipt.Version, receipt.PreviousVersion, receipt.Origin);
        var valid = receipt.HostId == hostId && receipt.ComponentId == componentId &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(receipt.Signature));
        if (!valid)
            return new(componentId, discoveredVersion, ComponentTrustOrigin.Unknown, CanAutoCleanup: false, CanRollback: false);

        // External version drift invalidates managed auto-cleanup until re-verified.
        var versionMatches = receipt.Version == discoveredVersion;
        var managed = receipt.Origin == ComponentTrustOrigin.Managed && versionMatches;
        return new(componentId, discoveredVersion, receipt.Origin,
            CanAutoCleanup: managed,
            CanRollback: managed && !string.IsNullOrWhiteSpace(receipt.PreviousVersion) && receipt.PreviousVersion != receipt.Version);
    }
}

// --- C03 Certificates (+ B06 WebServers) ---
internal sealed record CertificateAssetState(string Fingerprint, IReadOnlyList<string> Domains, bool HasPrivateKey,
    IReadOnlySet<string> ReferencingSites, bool ExternallyRenewed);

internal static class CertificateIndependenceBoundary
{
    internal static bool CanRenew(CertificateAssetState cert) => cert.HasPrivateKey && !cert.ExternallyRenewed;
    internal static bool CanDeleteForSiteRemoval(CertificateAssetState cert, string removingSiteId) =>
        cert.ReferencingSites.Count == 1 && cert.ReferencingSites.Contains(removingSiteId);
}

// --- C01 ProxyManager & C02 ProxyServer ---
internal sealed record ExternalMihomoView(string ActiveYamlDigest, bool ControlApiReachable, IReadOnlyList<string> Subscriptions)
{
    // Running YAML + control API must never fabricate subscription definitions.
    internal static ExternalMihomoView FromRuntimeOnly(string yamlDigest, bool apiReachable) => new(yamlDigest, apiReachable, []);
}

internal sealed record ProxyServerCredentialState(Guid CredentialId, DateTimeOffset ExpiresAtUtc, bool Revoked);

internal static class ProxyServerIndependenceBoundary
{
    // Crossing expiry while Server is stopped still denies access; old backup never revives revoked credentials.
    internal static bool IsAccessPermitted(ProxyServerCredentialState credential, DateTimeOffset nowUtc,
        IReadOnlySet<Guid> durableRevocations) =>
        !credential.Revoked && !durableRevocations.Contains(credential.CredentialId) && credential.ExpiresAtUtc > nowUtc;

    internal static bool CanSafelyUninstallPlatform(bool hasExpiringCredentials, bool independentExpiryEnforcerActive) =>
        !hasExpiringCredentials || independentExpiryEnforcerActive;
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
