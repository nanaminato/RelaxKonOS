using System.Security.Cryptography;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Proxy;
using Snapshot = RelaxKonOS.Server.ApplicationDeployments.DeploymentStorageRoots.Snapshot;

namespace RelaxKonOS.Server.Stateless;

// Only inspect the tree that the platform installer can delete. Never resolve
// host-wide configuration via the live service when reviewing a different root.
internal sealed record ProxyPurgeEvidence(Snapshot State, Snapshot Inbound, Snapshot Config,
    Snapshot Authority, Snapshot Profiles, string? LedgerStamp, string? LedgerDigest,
    bool Pending, bool HasInbound, bool HasConfiguration)
{
    internal static ProxyPurgeEvidence Inspect(PinnedDirectoryReader reader, string root)
    {
        var proxy = OperatingSystem.IsWindows() ? "Proxy" : "proxy";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Snapshot DirectoryAt(params string[] parts) =>
            DeploymentStorageRoots.Inspect(reader, root, Path.Combine(proxy, Path.Combine(parts)));

        var state = DirectoryAt("state");
        var inbound = DirectoryAt("state", "inbound");
        var config = DirectoryAt("config");
        var authority = DirectoryAt("config", "inbound");
        var profiles = DirectoryAt("config", "profiles");
        string? stamp = null, digest = null;
        bool pending = false, hasInbound = false, hasConfiguration = profiles.Populated;

        void Scan(Snapshot snapshot, bool isState)
        {
            if (!snapshot.Populated) return;
            foreach (var path in Directory.EnumerateFileSystemEntries(snapshot.LastDirectory))
            {
                var name = Path.GetFileName(path);
                if (isState && name.Equals(ProxyOperationStore.LedgerFileName, comparison))
                {
                    if (stamp != null) throw new InvalidDataException();
                    var ledger = reader.ReadPinned(path, ProxyOperationStore.MaximumLedgerBytes);
                    stamp = ledger.PathStamp;
                    digest = Convert.ToHexString(SHA256.HashData(ledger.Bytes.Span));
                    pending |= !ProxyOperationStore.SettledForPurge(ledger.Bytes);
                }
                if (name.Equals(ProxyOperationStore.LedgerFileName + ".new", comparison)
                    || name.StartsWith("proxy-tun-recovery.json", comparison)
                    || name.Equals("mihomo-version-probe.pending", comparison)) pending = true;
                if (name.StartsWith("proxy-server.protected", comparison)
                    || name.StartsWith("proxy-server.head", comparison)) hasInbound = true;
                if (name.StartsWith("mihomo-publication.protected", comparison)
                    || name.Equals("mihomo-runtime.json", comparison)
                    || name.EndsWith(".publication", comparison)
                    || name.StartsWith("active.yaml", comparison)
                    || name.StartsWith(".apply-", comparison)
                    || name.StartsWith("backup-", comparison) && name.EndsWith(".yaml", comparison))
                    hasConfiguration = true;
            }
            if (reader.IdentifyDirectory(snapshot.LastDirectory) != snapshot.Stamp) throw new IOException();
        }

        Scan(state, true);
        Scan(inbound, false);
        Scan(config, false);
        Scan(authority, false);
        return new(state, inbound, config, authority, profiles, stamp, digest, pending, hasInbound, hasConfiguration);
    }
}
