using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.ProxyServer;

public sealed partial class ProxyServerStore
{
    internal const string CheckpointPrefix = "RK-INBOUND-1-";

    private static async Task<byte[]> ReadCheckpointFileAsync(string path, int maximum, string? snapshot, CancellationToken ct)
    {
        if (snapshot == null) throw InvalidArchive();
        var reader = new PinnedDirectoryReader([Path.GetDirectoryName(path)!]);
        var file = await reader.ReadPinnedAsync(path, maximum, ct);
        if (snapshot != file.PathStamp + ":" + Convert.ToHexString(SHA256.HashData(file.Bytes.Span)))
            throw InvalidArchive();
        return file.Bytes.ToArray();
    }

    // Offline exact-generation comparison. Never call ReadAsync here: normal
    // reads may complete a staged promotion or a retirement after a crash.
    internal async Task<string> RecoveryCheckpointAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireNoCandidates();
        byte[] digest;
        if (HasRetirement(paths))
        {
            var generation = RetiredGeneration(paths) ?? throw InvalidArchive();
            var path = Archive(paths);
            var archive = Snapshot(path, MaxReceipts);
            var bytes = await ReadCheckpointFileAsync(path, MaxReceipts, archive, ct);
            _ = Unseal(bytes);
            digest = SHA256.HashData(bytes);
            if (!digest.AsSpan().SequenceEqual(Pinned(Seal(paths), 32)) ||
                Snapshot(path, MaxReceipts) != archive || RetiredGeneration(paths) != generation) throw InvalidArchive();
        }
        else
        {
            var before = Capture(paths);
            var ledger = await ReadCheckpointFileAsync(PathName, MaxReceipts, before.Ledger, ct);
            var head = await ReadCheckpointFileAsync(HeadPath, MaximumIndexBytes, before.Head, ct);
            var hash = SHA256.HashData(ledger);
            if (!CryptographicOperations.FixedTimeEquals(Authority.Unprotect(head), hash)) throw InvalidArchive();
            var state = Decode(Encoding.UTF8.GetString(ledger));
            if (!InboundRecordTransition.Settled(state) || !SettledExpiry(state.LastExpiryClaim) ||
                !SettledCompletions(state.Receipts, state.QueuedPublicationCompletions)) throw InvalidArchive();
            if (before.Expiry != null)
            {
                var index = await ReadCheckpointFileAsync(ExpiryPath, MaximumIndexBytes, before.Expiry, ct);
                if (DecodeIndex(index) != new ExpiryIndex(Convert.ToHexString(hash), BuildExpirySchedule(state)))
                    throw InvalidArchive();
            }
            if (HasRetirement(paths) || before != Capture(paths)) throw InvalidArchive();
            digest = SHA256.HashData([.. hash, .. SHA256.HashData(head)]);
        }
        RequireNoCandidates();
        ct.ThrowIfCancellationRequested();
        // Only ciphertext is hashed. No path or file ID: restoring the original
        // bytes onto another disk must work under the original installation.
        return CheckpointPrefix + Convert.ToHexString(digest);
    }
}
