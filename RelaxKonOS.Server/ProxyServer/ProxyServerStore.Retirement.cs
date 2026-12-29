using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Proxy;

namespace RelaxKonOS.Server.ProxyServer;

public sealed partial class ProxyServerStore
{
    // Only replay metadata survives a confirmed retirement. Never deserialize the
    // receipts file as an inbound ledger or treat it as publication authority.
    internal const string ReceiptFile = "proxy-server.receipts";
    internal static ReadOnlySpan<byte> ReceiptHeader => "RK-INBOUND-RECEIPTS-1\n"u8;
    internal const string ReceiptSeal = ReceiptFile + ".seal";
    internal const int MaxReceipts = 16 * 1024 * 1024;
    private const string Retiring = ".retiring";
    private string Journal => PathName + Retiring;
    internal static string Archive(IProxyPlatformPaths paths) => Path.Combine(StateDirectory(paths), ReceiptFile);
    internal static string Seal(IProxyPlatformPaths paths) => Path.Combine(OperatingSystem.IsWindows()
        ? AuthorityDirectory(paths)
        : Path.Combine(Path.GetDirectoryName(paths.GetStateDirectory())!, "config"), ReceiptSeal);

    internal sealed record EmptyLedger(long Revision, int Count, string Generation);
    private sealed record Files(string? Ledger, string? Head, string? Expiry);
    internal sealed record RetirementOwner(string PlanId, Guid UserId, Guid WorkspaceId);
    private sealed record ArchiveRecord(RetirementOwner Owner, long Revision, Dictionary<string, ProxyServerReceipt> Receipts, Files Source)
    {
        public ProxyExpiryClaim? LastExpiryClaim { get; init; }
        public Dictionary<Guid, ProxyServerPublicationOutcome> Completions { get; init; } = [];
    }
    private readonly IDataProtector? _archiveProtector = instanceId == Guid.Empty ? null :
        protection.CreateProtector("RelaxKonOS.ProxyServer.RetiredReceipts.v1", instanceId.ToString("N"));

    private static InvalidDataException InvalidArchive() => new("proxy_server.state_invalid");
    private static bool Exists(string path)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool HasRetirement(IProxyPlatformPaths paths) =>
        Exists(Archive(paths)) || Exists(Seal(paths)) || Exists(InboundRecordTransition.Ledger(paths) + Retiring)
        || Exists(InboundRecordTransition.Ledger(paths) + Retiring + ".new") || Exists(Seal(paths) + ".new");

    internal static string? RetiredGeneration(IProxyPlatformPaths paths)
    {
        if (!HasRetirement(paths)) return null;
        var path = Archive(paths);
        var seal = Seal(paths);
        if (HasActiveFiles(paths) || !Exists(path) || !Exists(seal) ||
            Exists(InboundRecordTransition.Ledger(paths) + Retiring) ||
            Exists(InboundRecordTransition.Ledger(paths) + Retiring + ".new") || Exists(seal + ".new"))
            throw InvalidArchive();
        var digest = SHA256.HashData(Pinned(path, MaxReceipts));
        if (!digest.AsSpan().SequenceEqual(Pinned(seal, 32))) throw InvalidArchive();
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            archive = Snapshot(path, MaxReceipts), seal = Snapshot(seal, 32)
        })));
    }

    private static string? Snapshot(string path, int maximum)
    {
        if (!Exists(path)) return null;
        var pinned = new PinnedDirectoryReader([Path.GetDirectoryName(path)!]);
        var stamp = pinned.Identify(path);
        return stamp + ":" + pinned.Digest(path, stamp, maximum);
    }

    private Files Capture() => new(Snapshot(PathName, MaxReceipts), Snapshot(HeadPath, MaximumIndexBytes),
        Snapshot(ExpiryPath, MaximumIndexBytes));

    private void RequireNoCandidates()
    {
        if (Exists(ExpiryPath + ".new") || Exists(PathName + InboundRecordTransition.Prepared) ||
            Exists(HeadPath + InboundRecordTransition.Prepared) || Exists(StagedPath) ||
            Exists(StagedPath + ".new") || Exists(HeadPath + ".new")) throw InvalidArchive();
    }

    // Completion rows are outcomes of accepted requests, not pending publications.
    // Keep them with their original operation IDs for queue recovery after reactivation.
    private static bool SettledCompletions(Dictionary<string, ProxyServerReceipt> receipts,
        Dictionary<Guid, ProxyServerPublicationOutcome> completions)
    {
        if (completions is null || completions.Count > receipts.Count) return false;
        if (completions.Count == 0) return true;
        var accepted = receipts.Values.Select(receipt => receipt.OperationId).ToHashSet();
        return completions.All(pair => pair.Key != Guid.Empty && accepted.Contains(pair.Key) &&
            pair.Value is ProxyServerPublicationOutcome.Committed or ProxyServerPublicationOutcome.Compensated
                or ProxyServerPublicationOutcome.Rejected);
    }

    private static bool SettledExpiry(ProxyExpiryClaim? claim) => claim == null ||
        claim.TaskId != Guid.Empty && claim.OperationId != Guid.Empty &&
        claim.ExecutorId is ProxyExpiryClaim.Core or ProxyExpiryClaim.Worker &&
        claim.Outcome is ProxyServerPublicationOutcome.Committed or ProxyServerPublicationOutcome.Compensated
            or ProxyServerPublicationOutcome.Rejected &&
        (claim.PreviousExecutorId == null && claim.PreviousOperationId == null ||
            claim.PreviousExecutorId is ProxyExpiryClaim.Core or ProxyExpiryClaim.Worker &&
            claim.PreviousOperationId is Guid previous && previous != Guid.Empty && previous != claim.OperationId);

    private static bool Empty(ProxyServerState state) =>
        state.Configuration is { Inbounds.Count: 0, SubscriptionBaseUrl: null, Revision: >= 0 and < long.MaxValue }
        && state.Credentials is [] && state.Keys is [] && state.Principals is [] && state.Subscriptions is []
        && state.Published == null && state.PreviousPublished == null && InboundRecordTransition.Settled(state)
        && SettledExpiry(state.LastExpiryClaim)
        && state.Receipts is { Count: <= 10000 } && state.Receipts.All(pair => pair.Value != null &&
            (pair.Value.OperationId != Guid.Empty || pair.Value.ResourceId is Guid id && id != Guid.Empty)) &&
        SettledCompletions(state.Receipts, state.QueuedPublicationCompletions);

    // Callers hold the cross-process publication gate for review, confirmation and recovery.
    private async Task<(EmptyLedger Review, ArchiveRecord Record)?> InspectEmptyAsync(CancellationToken ct)
    {
        if (HasRetirement(paths) || !HasPublicationFiles(paths)) return null;
        RequireNoCandidates();
        var before = InboundRecordTransition.Source(paths);
        var source = Capture();
        var current = await OpenCurrentAsync(ct) ?? throw InvalidArchive();
        await using var stream = current.Stream;
        using var reader = new StreamReader(stream);
        var raw = _protector.Unprotect(await reader.ReadToEndAsync(ct));
        var state = JsonSerializer.Deserialize<ProxyServerState>(raw, Json) ?? throw InvalidArchive();
        // A payload containing unknown or duplicate fields cannot be classified
        // as empty by projecting it onto today's model.
        if (!Empty(state) || raw != JsonSerializer.Serialize(state, Json)) return null;
        if (source.Expiry != null && await ReadIndexAsync(ct) != new ExpiryIndex(current.Digest, default)) return null;
        if (source != Capture() || before != InboundRecordTransition.Source(paths)) return null;
        RequireNoCandidates();
        var review = new EmptyLedger(state.Configuration.Revision, state.Receipts.Count,
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source))));
        return (review, new(new("", Guid.Empty, Guid.Empty), checked(review.Revision + 1), state.Receipts, source)
        {
            LastExpiryClaim = state.LastExpiryClaim,
            Completions = state.QueuedPublicationCompletions
        });
    }

    internal async Task<EmptyLedger?> ReviewEmptyAsync(CancellationToken ct) => (await InspectEmptyAsync(ct))?.Review;

    // The durable intent is the point of no return. After it is written,
    // recovery must be possible without the original HTTP client or its session.
    internal async Task<bool> BeginRetirementAsync(EmptyLedger expected, RetirementOwner owner, CancellationToken ct)
    {
        if (await InspectEmptyAsync(ct) is not { } inspected || inspected.Review != expected) return false;
        var payload = _archiveProtector!.Protect(JsonSerializer.SerializeToUtf8Bytes(inspected.Record with { Owner = owner }, Json));
        byte[] bytes = [.. ReceiptHeader, .. payload];
        if (bytes.Length > MaxReceipts) throw InvalidArchive();
        await WriteAtomicAsync(Journal, bytes, ct);
        return true;
    }

    internal async Task<bool> RetireAsync(EmptyLedger expected, RetirementOwner owner, CancellationToken ct)
    {
        if (!await BeginRetirementAsync(expected, owner, ct)) return false;
        await RecoverRetirementAsync(CancellationToken.None);
        return true;
    }

    internal async Task<InboundRetirementReceipt?> RetirementReceiptAsync(RetirementOwner owner, CancellationToken ct)
    {
        var archive = await ReadArchiveAsync(ct);
        return archive?.Owner == owner ? new(owner.PlanId, archive.Revision, archive.Receipts.Count) : null;
    }

    private static byte[] Pinned(string path, int maximum) =>
        new PinnedDirectoryReader([Path.GetDirectoryName(path)!]).ReadPinned(path, maximum).Bytes.ToArray();

    private ArchiveRecord Unseal(byte[] bytes)
    {
        _ = Authority;
        if (!bytes.AsSpan().StartsWith(ReceiptHeader)) throw InvalidArchive();
        var record = JsonSerializer.Deserialize<ArchiveRecord>(_archiveProtector!.Unprotect(bytes[ReceiptHeader.Length..]), Json)
            ?? throw InvalidArchive();
        if (!SettledExpiry(record.LastExpiryClaim) || !SettledCompletions(record.Receipts, record.Completions))
            throw InvalidArchive();
        return record;
    }

    private static void FlushParent(string path)
    {
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
    }

    private static void Remove(string path)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        File.Delete(path);
        FlushParent(path);
    }

    private async Task RecoverRetirementAsync(CancellationToken ct)
    {
        RequireNoCandidates();
        if (Exists(Archive(paths)) || Exists(Journal + ".new")) throw InvalidArchive();
        var bytes = Pinned(Journal, MaxReceipts);
        var record = Unseal(bytes);
        var digest = SHA256.HashData(bytes);
        var seal = Seal(paths);
        var original = record.Source;
        var now = Capture();
        // A restart can only finish a prefix of expiry -> ledger -> authority.
        // Verify every remaining file before touching any of them.
        if (now != original && now != (original with { Expiry = null }) &&
            now != new Files(null, original.Head, null) && now != new Files(null, null, null)) throw InvalidArchive();
        if (!Exists(seal))
        {
            if (now != original) throw InvalidArchive();
            if (OperatingSystem.IsLinux())
            {
                var directory = Path.GetDirectoryName(seal)!;
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                FlushParent(directory);
            }
            await WriteAtomicAsync(seal, digest, ct);
        }
        if (!digest.AsSpan().SequenceEqual(Pinned(seal, 32)) || Exists(seal + ".new")) throw InvalidArchive();
        void Finish(string path, string? expected, int maximum)
        {
            if (Snapshot(path, maximum) != expected) throw InvalidArchive();
            if (expected != null) Remove(path);
        }
        Finish(ExpiryPath, now.Expiry, MaximumIndexBytes);
        Finish(PathName, now.Ledger, MaxReceipts);
        Finish(HeadPath, now.Head, MaximumIndexBytes);
        if (Capture() != new Files(null, null, null) || !bytes.AsSpan().SequenceEqual(Pinned(Journal, MaxReceipts)))
            throw InvalidArchive();
        File.Move(Journal, Archive(paths));
        FlushParent(Journal);
    }

    private static bool Preserved(ProxyServerState state, ArchiveRecord archive) =>
        state.Configuration.Revision >= archive.Revision && state.LastExpiryClaim == archive.LastExpiryClaim &&
        archive.Receipts.All(pair => state.Receipts.TryGetValue(pair.Key, out var value) && value == pair.Value) &&
        archive.Completions.All(pair => state.QueuedPublicationCompletions.TryGetValue(pair.Key, out var outcome) &&
            outcome == pair.Value);

    private async Task<ArchiveRecord?> ReadArchiveAsync(CancellationToken ct)
    {
        if (!HasRetirement(paths)) return null;
        if (Exists(Journal)) await RecoverRetirementAsync(ct);
        if (Exists(Journal + ".new") || Exists(Seal(paths) + ".new") || !Exists(Archive(paths))) throw InvalidArchive();
        var bytes = Pinned(Archive(paths), MaxReceipts);
        var record = Unseal(bytes);
        var sealedArchive = Exists(Seal(paths));
        if (sealedArchive && !SHA256.HashData(bytes).AsSpan().SequenceEqual(Pinned(Seal(paths), 32))) throw InvalidArchive();
        if (!Exists(HeadPath))
        {
            if (!sealedArchive || HasActiveFiles(paths)) throw InvalidArchive();
            return record;
        }

        // The first new write commits at the normal authority head. A crash
        // before retiring the old receipts must never permit a revision reset.
        var current = await OpenCurrentAsync(ct) ?? throw InvalidArchive();
        await using var stream = current.Stream;
        using var reader = new StreamReader(stream);
        if (!Preserved(Decode(await reader.ReadToEndAsync(ct)), record)) throw InvalidArchive();
        if (sealedArchive) Remove(Seal(paths));
        Remove(Archive(paths));
        return null;
    }
}
