using System.Security.Cryptography;
using System.Text;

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

// --- C04 ApplicationDeployments (+ B02 Docker / B06 WebServers) ---
internal sealed record DeploymentDescriptor(string DeploymentId, string ActiveVersion, string? PreviousVersion,
    IReadOnlyList<string> SharedDataPaths, bool VerifiedDescriptor);

internal sealed record DeploymentCapabilities(bool Observable, bool CanRollback, bool CanDelete, bool PreservesSharedData);

internal static class DeploymentCatalogRecovery
{
    internal static IReadOnlyList<DeploymentDescriptor> RebuildCatalog(IEnumerable<DeploymentDescriptor> independentDescriptors) =>
        independentDescriptors.Where(d => !string.IsNullOrWhiteSpace(d.DeploymentId))
            .DistinctBy(d => d.DeploymentId, StringComparer.Ordinal).ToArray();

    internal static DeploymentCapabilities Evaluate(DeploymentDescriptor d) =>
        d.VerifiedDescriptor
            ? new(Observable: true,
                  CanRollback: !string.IsNullOrWhiteSpace(d.PreviousVersion) && d.PreviousVersion != d.ActiveVersion,
                  CanDelete: true,
                  PreservesSharedData: true)
            // External process-only discovery must never fabricate rollback or delete authority.
            : new(Observable: true, CanRollback: false, CanDelete: false, PreservesSharedData: true);
}

// --- C07 Browser & C08 EventAlerts ---
internal sealed record BrowserBookmark(string Title, string Url);
internal sealed record BrowserExportBundle(IReadOnlyList<BrowserBookmark> Bookmarks);

internal sealed class BrowserStateBoundary
{
    private readonly List<string> history = [];
    internal bool HistoryEnabled { get; set; } = true;
    internal IReadOnlyList<string> History => history;

    internal void RecordVisit(string url)
    {
        if (HistoryEnabled && !string.IsNullOrWhiteSpace(url)) history.Add(url);
    }

    // Export/import only carries bookmarks; login sessions/cookies are never exported or restored.
    internal static BrowserExportBundle SanitizeImport(BrowserExportBundle input) =>
        new(input.Bookmarks.Where(b => !string.IsNullOrWhiteSpace(b.Url) &&
            (b.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             b.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))).ToArray());
}

internal sealed record AlertEvent(string DedupKey, DateTimeOffset OccurredAtUtc, string Summary);
internal sealed record AlertCheckpoint(DateTimeOffset BaselineUtc, IReadOnlySet<string> AcknowledgedKeys, IReadOnlySet<string> SilencedKeys);

internal static class EventAlertBoundary
{
    // On empty DB, establish a fresh baseline so historical logs never trigger a notification storm.
    internal static AlertCheckpoint EstablishBaseline(DateTimeOffset nowUtc) =>
        new(nowUtc, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

    internal static IReadOnlyList<AlertEvent> FilterNotifiable(IEnumerable<AlertEvent> incoming, AlertCheckpoint checkpoint)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<AlertEvent>();
        foreach (var ev in incoming)
        {
            if (ev.OccurredAtUtc < checkpoint.BaselineUtc) continue;
            if (checkpoint.AcknowledgedKeys.Contains(ev.DedupKey) || checkpoint.SilencedKeys.Contains(ev.DedupKey)) continue;
            if (seen.Add(ev.DedupKey)) result.Add(ev);
        }
        return result;
    }
}
